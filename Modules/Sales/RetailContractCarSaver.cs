using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Sales;

/// <summary>Một xe của hợp đồng được sửa: chỉ đổi được quy cách, màu và ngày giao dự kiến; model lấy theo xe đã lưu.</summary>
public sealed record RetailContractCarEdit(string? CtrCarId, string? SpecCode, string? ColorCode, DateTime? DlvExpectedDate);
/// <summary><paramref name="Code"/> khác null: bị chặn, chưa ghi gì.</summary>
public sealed record RetailContractCarSaveResult(string? Code, string? Message, int StatusCode = 400, DlrContract? Contract = null, int LineCount = 0);

/// <summary>
/// Sửa chi tiết hợp đồng bán lẻ theo từng xe — port `Dlr_ContractDetail_Save_New20230306`
/// (2010.HTC `TERP.BizHTC/BizHTC.Contract.cs:9407`). CarID hợp đồng không đổi, không thêm bớt xe;
/// dòng chi tiết được đếm lại từ danh sách xe theo model + quy cách + màu. Nơi gọi phải mở transaction.
/// </summary>
public static class RetailContractCarSaver
{
    private sealed record Edit(DlrContractCar Car, string Spec, string Color, DateTime? Date, decimal? Price);

    /// <param name="edits">Các xe cần sửa; xe không gửi thì giữ nguyên.</param>
    /// <param name="lines">Dạng cũ theo dòng số lượng, chỉ dùng khi không có <paramref name="edits"/>.</param>
    public static async Task<RetailContractCarSaveResult> SaveAsync(
        AppDbContext db, Guid orgId, string contractNo, IReadOnlyList<RetailContractCarEdit>? edits,
        IReadOnlyList<W7ContractDetailLineDto>? lines, string? updateType, string actor, DateTime now)
    {
        var byCar = edits is { Count: > 0 };
        if (!byCar && lines is not { Count: > 0 })
            return new("ErrHTC.Dlr_ContractDetail_Save_TableDetailBeBlank", "Danh sách dòng chi tiết hợp đồng không được để trống.");

        var key = Norm(contractNo);
        var hdr = await db.DlrContracts.FirstOrDefaultAsync(c => c.OrgId == orgId && c.DlrContractNo.ToUpper() == key);
        if (hdr is null)
            return new("ErrHTC.CommonAppData_DlrContractNotFound", $"Không tìm thấy hợp đồng '{key}'.", 404);
        if (hdr.Status != "P" && hdr.Status != "A")
            return new("ErrHTC.Dlr_ContractDetail_Save_DlrCtrStatusNotMatch", $"Hợp đồng '{hdr.DlrContractNo}' ở trạng thái '{hdr.Status}', không thể sửa chi tiết.");

        var cars = await db.DlrContractCars.Where(c => c.OrgId == orgId && c.DlrContractNo == hdr.DlrContractNo).OrderBy(c => c.Id).ToListAsync();
        if (cars.FirstOrDefault(c => c.FlagCancel != "0" || c.FlagDelivery != "0") is { } blocked)
            return new("ErrHTC.Dlr_ContractDetail_Save_CtrCarIdisCancelorDelivery", $"Hợp đồng '{hdr.DlrContractNo}' có xe '{blocked.CtrCarId}' đã hủy hoặc đã giao (FlagCancel='{blocked.FlagCancel}', FlagDelivery='{blocked.FlagDelivery}'), không thể sửa chi tiết.");

        var plan = new List<Edit>();
        var issue = byCar ? PlanByCar(hdr, cars, edits!, plan) : PlanByLine(db, hdr, cars, lines!, plan, actor, now);
        issue ??= await CheckAsync(db, orgId, hdr, plan);
        if (issue is not null) return issue;

        var changed = false;
        foreach (var e in plan)
        {
            if (db.Entry(e.Car).State != EntityState.Added && Norm(e.Car.SpecCode) == e.Spec && Norm(e.Car.ColorCode) == e.Color
                && e.Car.DlvExpectedDate?.Date == e.Date?.Date && (e.Price is null || e.Car.UnitPrice == e.Price)) continue;
            changed = true;
            e.Car.SpecCode = e.Spec;
            e.Car.ColorCode = e.Color;
            e.Car.DlvExpectedDate = e.Date;
            e.Car.UnitPrice = e.Price ?? e.Car.UnitPrice;
            e.Car.LogLUDateTime = now;
            e.Car.LogLUBy = actor;
        }

        var details = await RebuildLinesAsync(db, hdr, cars, actor, now);
        if (!byCar)
            foreach (var r in lines!)
                foreach (var d in details.Where(x => LineKey(x.ModelCode, x.SpecCode, x.ColorCode) == LineKey(r.ModelCode, r.SpecCode, r.ColorCode)))
                {
                    changed |= d.Price != r.Price || d.VAT != r.VAT;
                    d.Price = r.Price;
                    d.UnitPrice = r.Price;
                    d.VAT = r.VAT;
                    d.AmountVAT = Math.Round(r.Price * d.Qty * r.VAT / 100m, 2);
                    d.TotalAmountAfterVAT = Math.Round(r.Price * d.Qty + d.AmountVAT, 2);
                    d.TotalMoney = d.TotalAmountAfterVAT;
                }
        // Màn cũ chặn lưu khi không có ô nào được sửa (FrmMngRetailContractHTC.cs:1673).
        if (!changed) return new("ErrHTC.Dlr_ContractDetail_Save", "Không có dữ liệu thay đổi.");

        hdr.VersionDTimeOld = hdr.VersionDTimeCurr;
        hdr.VersionDTimeCurr = now;
        hdr.VersionCount += 1;
        hdr.VersionUpdateBy = actor;
        hdr.LogLUDateTime = now;
        hdr.LogLUBy = actor;
        db.DlrContractDtlHiss.AddRange(details.Select(d => new DlrContractDtlHis
        {
            OrgId = orgId, VersionDTimeCurr = now, DlrContractNo = hdr.DlrContractNo,
            ModelCode = d.ModelCode, SpecCode = d.SpecCode, ColorCode = d.ColorCode, Qty = d.Qty,
            ContractUpdateType = string.IsNullOrWhiteSpace(updateType) ? "UPDATE" : Norm(updateType),
            UpdateBy = actor, DlvExpectedDate = d.DlvExpectedDate, LogLUDateTime = now, LogLUBy = actor
        }));
        await db.SaveChangesAsync();
        return new(null, null, 200, hdr, details.Count);
    }

    private static RetailContractCarSaveResult? PlanByCar(DlrContract hdr, List<DlrContractCar> cars, IReadOnlyList<RetailContractCarEdit> edits, List<Edit> plan)
    {
        var seen = new HashSet<string>();
        foreach (var e in edits)
        {
            var id = Norm(e.CtrCarId);
            if (!seen.Add(id)) return new("ErrHTC.Dlr_ContractDetail_Save_DuplicateKeyDetail", $"CarID hợp đồng '{id}' bị trùng trong danh sách gửi lên.");
            if (cars.FirstOrDefault(c => Norm(c.CtrCarId) == id) is not { } car)
                return new("ErrHTC.Dlr_ContractCar_CheckDB_ContractCarNotFound", $"CarID hợp đồng '{id}' không thuộc hợp đồng '{hdr.DlrContractNo}'.");
            plan.Add(new(car, Norm(e.SpecCode), Norm(e.ColorCode), e.DlvExpectedDate, null));
        }
        return null;
    }

    /// <summary>Gán từng dòng số lượng vào xe đã có: ưu tiên xe giống hệt, rồi cùng quy cách và màu, rồi cùng model.</summary>
    private static RetailContractCarSaveResult? PlanByLine(
        AppDbContext db, DlrContract hdr, List<DlrContractCar> cars, IReadOnlyList<W7ContractDetailLineDto> lines, List<Edit> plan, string actor, DateTime now)
    {
        var seen = new HashSet<string>();
        var prices = new Dictionary<string, (decimal Price, decimal VAT)>();
        foreach (var r in lines)
        {
            if (string.IsNullOrWhiteSpace(r.ModelCode) || r.Qty <= 0)
                return new("ErrHTC.Dlr_ContractDetailUpdate_InvalidQtyUpdate", "Mỗi dòng chi tiết phải có ModelCode và Qty > 0.");
            var line = LineKey(r.ModelCode, r.SpecCode, r.ColorCode);
            if (!seen.Add($"{line}|{r.DlvExpectedDate:yyyyMMdd}"))
                return new("ErrHTC.Dlr_ContractDetail_Save_DuplicateKeyDetail", $"Trùng dòng chi tiết hợp đồng ({line}|{r.DlvExpectedDate:yyyyMMdd}).");
            if (!prices.TryAdd(line, (r.Price, r.VAT)) && prices[line] != (r.Price, r.VAT))
                return new("ErrHTC.Dlr_ContractDetail_Save_DuplicateKeyDetail", $"Các dòng cùng model, quy cách và màu ({line}) phải cùng đơn giá và thuế suất.");
        }

        // Hợp đồng cũ chưa có xe nào: tạo xe theo số lượng, không có CarID nào để giữ.
        if (cars.Count == 0)
        {
            foreach (var r in lines)
                for (var i = 0; i < r.Qty; i++)
                {
                    var car = new DlrContractCar
                    {
                        OrgId = hdr.OrgId, DlrContractNo = hdr.DlrContractNo, CtrCarId = $"{hdr.DlrContractNo}.{cars.Count + 1:00}",
                        ModelCode = Norm(r.ModelCode), SpecCode = Norm(r.SpecCode), ColorCode = Norm(r.ColorCode), LogLUDateTime = now, LogLUBy = actor
                    };
                    cars.Add(car);
                    db.DlrContractCars.Add(car);
                }
        }

        var free = cars.ToList();
        var need = lines.Select(r => r.Qty).ToArray();
        var matches = new Func<DlrContractCar, W7ContractDetailLineDto, bool>[]
        {
            (c, r) => LineKey(c.ModelCode, c.SpecCode, c.ColorCode) == LineKey(r.ModelCode, r.SpecCode, r.ColorCode) && c.DlvExpectedDate?.Date == r.DlvExpectedDate?.Date,
            (c, r) => LineKey(c.ModelCode, c.SpecCode, c.ColorCode) == LineKey(r.ModelCode, r.SpecCode, r.ColorCode),
            (c, r) => Norm(c.ModelCode) == Norm(r.ModelCode)
        };
        foreach (var match in matches)
            for (var i = 0; i < lines.Count; i++)
                foreach (var car in free.Where(c => match(c, lines[i])).Take(need[i]).ToList())
                {
                    plan.Add(new(car, Norm(lines[i].SpecCode), Norm(lines[i].ColorCode), lines[i].DlvExpectedDate, lines[i].Price));
                    free.Remove(car);
                    need[i]--;
                }
        return free.Count == 0 && need.All(n => n == 0)
            ? null
            : new("ErrHTC.Dlr_ContractDetailUpdate_InvalidQtyUpdate", $"Số lượng theo từng model phải bằng số xe của hợp đồng '{hdr.DlrContractNo}' ({cars.Count} xe): không được thêm, bớt xe hay đổi model khi sửa chi tiết.");
    }

    private static async Task<RetailContractCarSaveResult?> CheckAsync(AppDbContext db, Guid orgId, DlrContract hdr, List<Edit> plan)
    {
        // Nguồn không lọc cờ hiệu lực của danh mục ở bước này (BizHTC.Common.cs:1270, :1301).
        var models = plan.Select(e => Norm(e.Car.ModelCode)).Distinct().ToList();
        var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId && s.ModelCode != null && models.Contains(s.ModelCode.ToUpper()))
            .Select(s => new { s.ModelCode, s.SpecCode }).ToListAsync()).Select(s => (Norm(s.ModelCode), Norm(s.SpecCode))).ToHashSet();
        var colors = (await db.MstCarColors.AsNoTracking().Where(c => c.OrgId == orgId && models.Contains(c.ModelCode.ToUpper()))
            .Select(c => new { c.ModelCode, c.ColorCode }).ToListAsync()).Select(c => (Norm(c.ModelCode), Norm(c.ColorCode))).ToHashSet();

        foreach (var (car, spec, color, date, _) in plan)
        {
            if (date is null)
                return new("ErrHTC.Dlr_ContractDetail_Save_InvalidDetailDlvExpectedDate", $"Xe '{car.CtrCarId}': ngày giao dự kiến không được để trống.");
            if (date.Value.Date < hdr.ContractDate.Date)
                return new("ErrHTC.Dlr_ContractDetail_Save_InvalidDetailDlvExpectedDate_ContractDate", $"Xe '{car.CtrCarId}': ngày giao dự kiến ({date:yyyy-MM-dd}) không được nhỏ hơn ngày hợp đồng ({hdr.ContractDate:yyyy-MM-dd}).");
            var model = Norm(car.ModelCode);
            if (!specs.Contains((model, spec)))
                return new("ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode", $"Xe '{car.CtrCarId}': quy cách '{spec}' không thuộc model '{model}'.");
            if (!colors.Contains((model, color)))
                return new("ErrHTC.CommonAppData_MstModelNotMatchWithColor", $"Xe '{car.CtrCarId}': màu '{color}' không thuộc model '{model}'.");
        }
        return null;
    }

    /// <summary>Đếm lại dòng chi tiết từ xe: dòng còn xe giữ nguyên giá, năm sản xuất, xuất xứ; dòng mới không có giá như nguồn.</summary>
    private static async Task<List<DlrContractDetail>> RebuildLinesAsync(AppDbContext db, DlrContract hdr, List<DlrContractCar> cars, string actor, DateTime now)
    {
        var old = await db.DlrContractDetails
            .Where(d => d.OrgId == hdr.OrgId && (d.ContractId == hdr.Id || d.DlrContractNo == hdr.DlrContractNo)).OrderBy(d => d.Id).ToListAsync();
        var result = new List<DlrContractDetail>();
        foreach (var g in cars.GroupBy(c => LineKey(c.ModelCode, c.SpecCode, c.ColorCode)))
        {
            var qty = g.Count();
            var same = old.Where(d => LineKey(d.ModelCode, d.SpecCode, d.ColorCode) == g.Key).ToList();
            if (same.Count > 0 && same.Sum(d => d.Qty) == qty)
            {
                result.AddRange(same);
                continue;
            }
            var line = same.FirstOrDefault();
            if (line is null)
            {
                var car = g.First();
                line = new DlrContractDetail
                {
                    OrgId = hdr.OrgId, ContractId = hdr.Id, DlrContractNo = hdr.DlrContractNo,
                    ModelCode = Norm(car.ModelCode), SpecCode = car.SpecCode, ColorCode = car.ColorCode,
                    DlvExpectedDate = car.DlvExpectedDate, CreatedDate = now, CreatedBy = actor
                };
                db.DlrContractDetails.Add(line);
            }
            else if (line.Qty > 0)
            {
                line.AmountVAT = Math.Round(line.AmountVAT * qty / line.Qty, 2);
                line.TotalAmountAfterVAT = Math.Round(line.TotalAmountAfterVAT * qty / line.Qty, 2);
                line.TotalMoney = line.TotalMoney is { } money ? Math.Round(money * qty / line.Qty, 2) : null;
            }
            line.Qty = qty;
            line.LogLUDateTime = now;
            line.LogLUBy = actor;
            result.Add(line);
        }
        db.DlrContractDetails.RemoveRange(old.Except(result));
        return result;
    }

    private static string LineKey(string? model, string? spec, string? color) => $"{Norm(model)}|{Norm(spec)}|{Norm(color)}";
    private static string Norm(string? s) => (s ?? "").Trim().ToUpperInvariant();
}

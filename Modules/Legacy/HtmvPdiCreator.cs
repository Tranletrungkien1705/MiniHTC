using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

public sealed record HtmvPdiIssue(string Code, string Message, string? Vin = null);

/// <summary>
/// Kiểm và tạo đề nghị nhận xe — port `HTMV_PDICreate_New20181115` (2010.HTC `TERP.BizHTC/BizHTC.HTMV.cs:1581-1960`),
/// `OrderPICheck_01` (`BizHTC.Order.cs:401`) và `OrderPICheck_QtyPDIOverPI` (`BizHTC.zzzzCode.cs:27`).
/// </summary>
public static class HtmvPdiCreator
{
    private static readonly string[] MonthFormats =
        ["yyyy-MM-dd", "yyyy-MM", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "dd/MM/yyyy", "MM/yyyy"];

    /// <summary>Trả null khi đã lưu đề nghị; có lỗi thì không ghi gì.</summary>
    public static async Task<HtmvPdiIssue?> CreateAsync(AppDbContext db, HtmvPdi pdi, IReadOnlyList<HtmvPdiDtl> cars)
    {
        try
        {
            // Serializable: hai người tạo cùng lúc không đưa một VIN vào hai đề nghị.
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            if (await CheckAsync(db, pdi.OrgId, cars) is { } issue) return issue;

            db.HtmvPdis.Add(pdi);
            await db.SaveChangesAsync();
            foreach (var car in cars)
            {
                car.OrgId = pdi.OrgId;
                car.HtmvPdiId = pdi.Id;
                car.LogLUDateTime = pdi.CreatedAt;
                car.LogLUBy = pdi.CreatedBy;
            }
            db.HtmvPdiDtls.AddRange(cars);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return null;
        }
        catch (Exception ex) when (ex.GetBaseException() is DbException { SqlState: "40001" })
        {
            db.ChangeTracker.Clear();
            return new("HTMV_PDICreate", "Có người khác vừa tạo đề nghị nhận xe cùng lúc, vui lòng thử lại.");
        }
    }

    private static async Task<HtmvPdiIssue?> CheckAsync(AppDbContext db, Guid orgId, IReadOnlyList<HtmvPdiDtl> cars)
    {
        foreach (var car in cars)
        {
            car.VIN = Code(car.VIN);
            car.RefNo = (car.RefNo ?? "").Trim();
            car.LCTemp = Code(car.LCTemp);
            car.SpecCode = Code(car.SpecCode);
            car.ColorCode = Code(car.ColorCode);
            car.EngineNo = Code(car.EngineNo);
        }

        var vins = cars.Select(c => c.VIN).ToList();
        var knownVins = (await db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == orgId && vins.Contains(c.VIN.ToUpper()))
            .Select(c => c.VIN).ToListAsync()).Select(Code).ToHashSet();
        var otherPdis = (await (from d in db.HtmvPdiDtls.AsNoTracking()
                                join h in db.HtmvPdis.AsNoTracking() on d.HtmvPdiId equals h.Id
                                where d.OrgId == orgId && h.OrgId == orgId && vins.Contains(d.VIN.ToUpper())
                                    && (d.PDIDtlStatus == "F" || d.PDIDtlStatus == "P")
                                select new { d.VIN, h.PDINo }).ToListAsync()).ToLookup(d => Code(d.VIN), d => d.PDINo);

        var refNos = cars.Select(c => Code(c.RefNo)).Where(r => r != "").Distinct().ToList();
        var piLines = await db.OrdPerformanceInvoiceDetails.AsNoTracking()
            .Where(d => d.OrgId == orgId && refNos.Contains(d.RefNo.ToUpper())).ToListAsync();
        var workOrders = piLines.Select(d => Code(d.WorkOrderNo)).Where(w => w != "").Distinct().ToList();
        var lcTemps = piLines.Select(d => Code(d.LCTemp)).Where(l => l != "").Distinct().ToList();
        var relatedLines = await db.OrdPerformanceInvoiceDetails.AsNoTracking()
            .Where(d => d.OrgId == orgId && ((d.WorkOrderNo != null && workOrders.Contains(d.WorkOrderNo.ToUpper()))
                || (d.LCTemp != null && lcTemps.Contains(d.LCTemp.ToUpper())))).ToListAsync();
        var headRefs = refNos.Union(relatedLines.Select(d => Code(d.RefNo))).ToList();
        var piMonths = (await db.OrdPerformanceInvoices.AsNoTracking().Where(p => p.OrgId == orgId && headRefs.Contains(p.RefNo.ToUpper()))
                .Select(p => new { p.RefNo, p.ProductionMonth }).ToListAsync())
            .GroupBy(p => Code(p.RefNo)).ToDictionary(g => g.Key, g => Code(g.First().ProductionMonth));

        foreach (var car in cars)
        {
            if (knownVins.Contains(car.VIN)) return new("CommonAppData_CarVINFound", $"VIN {car.VIN} đã có trong hệ thống.", car.VIN);
            if (otherPdis[car.VIN].FirstOrDefault() is { } otherNo)
                return new("HTMV_PDICreate_ExistPDIOther", $"VIN {car.VIN} đã thuộc đề nghị nhận xe {otherNo}.", car.VIN);
            if (CheckPi(Code(car.RefNo), piLines, relatedLines, piMonths) is { } piIssue) return piIssue with { Vin = car.VIN };

            if (string.IsNullOrWhiteSpace(car.ProductionMonth))
                return new("HTMV_PDICreate_InvalidProductionMonth", $"VIN {car.VIN} chưa có tháng sản xuất.", car.VIN);
            if (!DateTime.TryParseExact(car.ProductionMonth.Trim(), MonthFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)
                || month < new DateTime(1900, 1, 1) || month > new DateTime(2100, 1, 1))
                return new("HTMV_PDICreate_InvalidProductionMonth", $"VIN {car.VIN}: tháng sản xuất '{car.ProductionMonth}' không hợp lệ.", car.VIN);
            car.ProductionMonth = month.ToString("yyyy-MM-01", CultureInfo.InvariantCulture);
            if (car.EngineNo == "") return new("HTMV_PDICreate_InvalidEngineNo", $"VIN {car.VIN} chưa có số máy.", car.VIN);
        }

        // Model luôn lấy từ danh mục quy cách, không nhận từ người dùng.
        var specCodes = cars.Select(c => c.SpecCode!).Distinct().ToList();
        var models = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId && specCodes.Contains(s.SpecCode.ToUpper()))
                .Select(s => new { s.SpecCode, s.ModelCode }).ToListAsync())
            .GroupBy(s => Code(s.SpecCode)).ToDictionary(g => g.Key, g => g.First().ModelCode ?? "");
        foreach (var car in cars)
        {
            if (!models.TryGetValue(car.SpecCode!, out var model))
                return new("HTMV_PDICreate", $"VIN {car.VIN}: quy cách '{car.SpecCode}' không có trong danh mục.", car.VIN);
            car.ModelCode = model;
        }

        foreach (var group in cars.GroupBy(c => (Ref: Code(c.RefNo), c.ModelCode, c.SpecCode, c.ColorCode)))
        {
            // Nguồn chưa so LCTemp ở bước này và lấy distinct Quantity trước khi cộng: hai dòng PI cùng số lượng chỉ tính một lần.
            var ordered = piLines.Where(d => Matches(d, group.First())).Select(d => d.Quantity ?? 0).Distinct().Sum();
            if (group.Count() > ordered)
                return new("OrderPDICheck_QtyPDIOverPI",
                    $"PI '{group.First().RefNo}' đặt {ordered:0.##} xe {group.Key.SpecCode}/{group.Key.ColorCode}, đề nghị nhận {group.Count()} xe.", group.First().VIN);
        }

        // Câu kiểm lệch hợp đồng của nguồn nối CT_LC bằng chính ContractNo nên không bao giờ bắt được dòng nào;
        // điều kiện có hiệu lực là: ít nhất một xe khớp dòng PI (kể cả LCTemp) có hợp đồng đã mở L/C.
        var contracts = piLines.Where(d => Code(d.ContractNo) != "" && cars.Any(c => c.LCTemp != "" && c.LCTemp == Code(d.LCTemp) && Matches(d, c)))
            .Select(d => Code(d.ContractNo)).Distinct().ToList();
        if (!await db.CtLcs.AnyAsync(l => l.OrgId == orgId && contracts.Contains(l.ContractNo.ToUpper())))
            return new("HTMV_PDICreate_NotExistLC", "PI của các xe chưa có hợp đồng ngoại hoặc chưa mở L/C.");
        return null;
    }

    /// <summary>`OrderPICheck_01`. PI không tồn tại thì qua bước này và bị chặn ở bước so số lượng, như nguồn.</summary>
    private static HtmvPdiIssue? CheckPi(string refNo, List<OrdPerformanceInvoiceDetail> piLines,
        List<OrdPerformanceInvoiceDetail> relatedLines, Dictionary<string, string> piMonths)
    {
        var mine = piLines.Where(d => Code(d.RefNo) == refNo).ToList();
        if (mine.Count == 0 && piMonths.ContainsKey(refNo))
            return new("OrderPICheck_PIDetailBlank", $"PI '{refNo}' chưa có dòng chi tiết.");

        var others = relatedLines.Where(d => Code(d.RefNo) != refNo).ToList();
        var myWorkOrders = mine.Select(d => Code(d.WorkOrderNo)).Where(w => w != "").ToHashSet();
        if (others.FirstOrDefault(d => myWorkOrders.Contains(Code(d.WorkOrderNo))) is { } sameWo)
            return new("OrderPICheck_OtherPIButSameWorkOrderNo", $"PI '{refNo}' và PI '{sameWo.RefNo}' trùng WorkOrderNo '{sameWo.WorkOrderNo}'.");

        var myLcTemps = mine.Select(d => Code(d.LCTemp)).Where(l => l != "").ToHashSet();
        if (piMonths.TryGetValue(refNo, out var month) && month != ""
            && others.FirstOrDefault(d => myLcTemps.Contains(Code(d.LCTemp)) && piMonths.GetValueOrDefault(Code(d.RefNo)) == month) is { } sameLc)
            return new("OrderPICheck_OtherPIButSameSetPMAndLC", $"PI '{refNo}' và PI '{sameLc.RefNo}' trùng tháng sản xuất và LC tạm '{sameLc.LCTemp}'.");
        return null;
    }

    private static bool Matches(OrdPerformanceInvoiceDetail d, HtmvPdiDtl c) =>
        Code(c.ModelCode) != "" && c.SpecCode != "" && c.ColorCode != "" && Code(d.RefNo) == Code(c.RefNo)
        && Code(d.ModelCode) == Code(c.ModelCode) && Code(d.SpecCode) == c.SpecCode && Code(d.ColorCode) == c.ColorCode;

    private static string Code(string? value) => (value ?? "").Trim().ToUpperInvariant();
}

using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

public sealed record TransportPlanIssue(string Code, string Message);

/// <param name="Vin">VIN thật đang nhập trên lưới (rỗng = VIN giả).</param>
/// <param name="CarId">Mã xe đang nhập trên lưới.</param>
public sealed record TransportPlanUpdateWarningDto(string? Vin, string? CarId);

/// <summary>Dòng đang chọn trên lưới; bỏ trống đại lý/kho thì lấy theo kế hoạch đã lưu.</summary>
public sealed record TransportPlanRouteRowDto(string? VinPlan, string? DealerCode = null, string? StorageCode = null);
public sealed record TransportPlanRouteDto(List<TransportPlanRouteRowDto>? Rows);
public sealed record TransportPlanRoute(string VinPlan, string? FProvinceCode, string? FDistrictCode, string? TProvinceCode, string? TDistrictCode);

/// <summary>
/// Quy tắc của `FrmMngPlanTransport`/`FrmUpdateFVINToRVIN` (2010.HTC `Biz.HTC.WH.cs`):
/// gán VIN thật (:102293, cảnh báo :102033), cảnh báo xung đột khi sửa (:99484), gợi ý tỉnh/huyện (:103149), xóa (:103488).
/// </summary>
public static class TransportPlanVinRules
{
    private static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;

    /// <summary>`Sto_TranspPlanMapVinReal_New20181119`. Warning chỉ trả khi chưa xác nhận; có Error hoặc Warning thì chưa ghi gì.</summary>
    public static async Task<(TransportPlanIssue? Error, TransportPlanIssue? Warning)> MapRealVinAsync(
        AppDbContext db, Guid orgId, string? fvin, string? rvin, bool confirmed, string actor, DateTime now)
    {
        var vinPlan = Code(fvin);
        var vin = Code(rvin);
        if (vin.Length == 0) return (new("ErrHTC.Sto_TranspPlanMapVinReal_InvalidVinNew", "Chưa nhập VIN thật."), null);
        if (vinPlan.Length == 0) return (new("ErrHTC.Sto_TranspPlanMapVinReal_InvalidVinOld", "Chưa nhập VIN kế hoạch."), null);

        var newCar = await db.CarVinMasters.AsNoTracking().FirstOrDefaultAsync(c => c.OrgId == orgId && c.VIN == vin);
        if (newCar is null) return (new("ErrHTC.CommonAppData_CarVINNotFound", $"VIN {vin} không tồn tại."), null);

        var plan = await db.TransportPlans.FirstOrDefaultAsync(p => p.OrgId == orgId && p.VINPlan == vinPlan);
        if (plan is null) return (new("ErrHTC.Sto_TranspPlanMapVinReal_VinNotFound", $"VIN kế hoạch {vinPlan} không tồn tại."), null);
        if (!string.IsNullOrWhiteSpace(plan.Vin))
            return (new("ErrHTC.Sto_TranspPlanMapVinReal_VINExist", $"Kế hoạch {vinPlan} đã gán VIN thật {plan.Vin}."), null);
        if (plan.TPStatus != "P")
            return (new("ErrHTC.Sto_TranspPlanMapVinReal_InvalidTPStatus", $"Kế hoạch {vinPlan} đang ở trạng thái {plan.TPStatus}, chỉ gán VIN khi trạng thái P."), null);

        TransportPlanIssue? warning = null;
        if (Code(plan.CarId).Length > 0)
        {
            var (carError, car) = await FindActiveCarAsync(db, orgId, plan.CarId);
            if (car is null) return (carError, null);
            var vinOfCar = VinOfCar(car);
            // Nguồn so VIN của xe với VINPlan (mã giả) nên báo cả khi khớp; ở đây so với VIN thật theo đúng chú thích và câu hỏi của màn.
            if (vinOfCar.Length > 0 && !Cmp.Equals(vinOfCar, vin))
                warning = new("ErrHTC.Sto_TranspPlanMapVinReal_w_VIN_Not_mapCarId",
                    $"VIN mới {vin} không được map với mã xe {plan.CarId} (đang map VIN {vinOfCar}). Bạn muốn lưu KHVT này?");
        }

        if (plan.ExpectedDate is DateTime expected)
        {
            var sameDay = await db.TransportPlans.AsNoTracking()
                .Where(p => p.OrgId == orgId && p.VINPlan != vinPlan && p.Vin == vin && p.ExpectedDate >= expected.Date && p.ExpectedDate < expected.Date.AddDays(1))
                .ToListAsync();
            // Nguồn gõ nhầm cột TransporterCode ở vế tỉnh/huyện đến; so đúng cột như các hàm `Sto_TranspPlanUpdate_By…` cùng tệp.
            var dup = sameDay.FirstOrDefault(p => SameIfSet(plan.TransporterCode, p.TransporterCode)
                && SameIfSet(plan.FProvinceCode, p.FProvinceCode) && SameIfSet(plan.FDistrictCode, p.FDistrictCode)
                && SameIfSet(plan.TProvinceCode, p.TProvinceCode) && SameIfSet(plan.TDistrictCode, p.TDistrictCode));
            if (dup is not null)
                return (new("ErrHTC.Sto_TranspPlanMapVinReal_InvalidKey", $"VIN {vin} ngày {expected:yyyy-MM-dd} đã có ở kế hoạch {dup.VINPlan} cùng tuyến."), null);
        }

        // RefNo trống thì nguồn so `RefNo = ''` với NULL nên đếm ra 0, không chặn.
        if (Code(plan.RefNo).Length > 0)
        {
            var mapped = await CountMappedAsync(db, orgId, plan);
            var arrived = await CountArrivedAsync(db, orgId, plan);
            if (mapped > arrived)
                return (new("ErrHTC.Sto_TranspPlanMapVinReal_SLVinDaMap_SoLuongPIDaVe",
                    $"PI {plan.RefNo} ({plan.ModelCode}/{plan.SpecCode}/{plan.ColorCode}): số VIN đã map ({mapped}) lớn hơn số xe đã về ({arrived})."), null);
        }

        var contract = (await ResolveContractsAsync(db, orgId, new[] { (newCar.VIN, newCar.PackingListNo) })).GetValueOrDefault(newCar.VIN);
        var workOrder = Code(newCar.WorkOrderNo);
        if (contract is not null && workOrder.Length > 0)
        {
            var pis = (await db.OrdPerformanceInvoiceDetails.AsNoTracking()
                    .Where(d => d.OrgId == orgId && d.WorkOrderNo != null && d.WorkOrderNo.ToUpper() == workOrder).ToListAsync())
                .Where(d => Same(d.ContractNo, contract) && Same(d.ModelCode, newCar.ModelCode) && Same(d.SpecCode, newCar.SpecCode) && Same(d.ColorCode, newCar.ColorCode))
                .ToList();
            if (pis.Count > 0 && !pis.Any(d => Same(d.RefNo, plan.RefNo) && MatchesPlan(plan, d.LCTemp, d.ModelCode, d.SpecCode, d.ColorCode)))
                return (new("ErrHTC.Sto_TranspPlanMapVinReal_VINNew_Invalid_PIdetail",
                    $"VIN {vin} thuộc PI {pis[0].RefNo} ({pis[0].LCTemp}/{pis[0].ModelCode}/{pis[0].SpecCode}/{pis[0].ColorCode}), không khớp chi tiết PI của kế hoạch {vinPlan}."), null);
        }

        if (warning is not null && !confirmed) return (null, warning);

        plan.Vin = vin;
        plan.FlagRealVin = "1";
        plan.LogLUDateTime = now;
        plan.LogLUBy = actor;
        await db.SaveChangesAsync();
        return (null, null);
    }

    /// <summary>`Sto_TranspPlanUpdate_Warning_New20181119` — chạy trước khi lưu; Warning thì người dùng được chọn lưu tiếp.</summary>
    public static async Task<(TransportPlanIssue? Error, TransportPlanIssue? Warning)> CheckUpdateAsync(
        AppDbContext db, Guid orgId, string? vinPlanInput, string? vinInput, string? carIdInput)
    {
        var vinPlan = Code(vinPlanInput);
        var vin = Code(vinInput);
        var carId = Code(carIdInput);
        var plan = await db.TransportPlans.AsNoTracking().FirstOrDefaultAsync(p => p.OrgId == orgId && p.VINPlan == vinPlan);
        if (plan is null) return (new("ErrHTC.CommonAppData_Sto_TranspPlanNotFound", $"Không tìm thấy kế hoạch {vinPlan}."), null);
        if (plan.TPStatus != "P")
            return (new("ErrHTC.Sto_TranspPlanUpdate_w_InvalidTPStatus", $"Kế hoạch {vinPlan} đang ở trạng thái {plan.TPStatus}, chỉ sửa khi trạng thái P."), null);
        var oldVin = Code(plan.Vin);
        var oldCarId = Code(plan.CarId);

        if (oldVin.Length > 0 && vin.Length > 0 && oldVin != vin)
            return (null, new("ErrHTC.Sto_TranspPlanUpdate_w_VINExist", $"Kế hoạch {vinPlan} đã có VIN {oldVin}, khác VIN mới {vin}."));

        if (oldVin.Length == 0 && vin.Length > 0)
        {
            var newVin = await db.CarVinMasters.AsNoTracking().FirstOrDefaultAsync(c => c.OrgId == orgId && c.VIN == vin);
            if (newVin is null) return (new("ErrHTC.CommonAppData_CarVINNotFound", $"VIN {vin} không tồn tại."), null);
            if (!SameSpec(plan, newVin))
                return (null, new("ErrHTC.Sto_TranspPlanUpdate_w_Conflick_spec_model_color_vin",
                    $"Thông tin của VIN mới thêm ({newVin.ModelCode}/{newVin.SpecCode}/{newVin.ColorCode}) khác với thông tin hiện có của {vinPlan} ({plan.ModelCode}/{plan.SpecCode}/{plan.ColorCode}). Bạn muốn lưu KHVT này?"));

            // Nguồn đặt hai kiểm tra dưới sau `goto exit` nên không chạy tới; đưa ra đây theo chú thích 2.1/2.2 và câu hỏi sẵn có trên màn.
            if (oldCarId.Length > 0)
            {
                var (carError, car) = await FindActiveCarAsync(db, orgId, carId.Length == 0 ? oldCarId : carId);
                if (car is null) return (carError, null);
                if (!Cmp.Equals(VinOfCar(car), vin))
                    return (null, carId.Length == 0
                        ? new("ErrHTC.Sto_TranspPlanUpdate_w_Conflick_CaridOld_VINnew", $"Thông tin của VIN mới {vin} không khớp với mã xe đã lưu {oldCarId}. Bạn muốn lưu KHVT này?")
                        : new("ErrHTC.Sto_TranspPlanUpdate_w_Conflick_CaridNew_VINnew", $"Thông tin của VIN mới {vin} không khớp với mã xe mới {carId}. Bạn muốn lưu KHVT này?"));
            }
            return (null, null);
        }

        // Còn lại: chưa có VIN cả cũ lẫn mới, hoặc VIN giữ nguyên. Không nhập mã xe thì không có gì để so.
        if (carId.Length == 0 || oldVin != vin) return (null, null);
        var (error, newCar) = await FindActiveCarAsync(db, orgId, carId);
        if (newCar is null) return (error, null);
        if (vin.Length == 0)
            return (null, SameSpec(plan, newCar) ? null : new("ErrHTC.Sto_TranspPlanUpdate_w_Conflick_spec_model_color_car",
                $"Thông tin của mã xe mới {carId} ({newCar.ModelCode}/{newCar.SpecCode}/{newCar.ColorCode}) không khớp thông tin theo PI (FVIN = {vinPlan}, {plan.ModelCode}/{plan.SpecCode}/{plan.ColorCode}). Bạn muốn lưu KHVT này?"));
        return (null, Cmp.Equals(VinOfCar(newCar), vin) ? null : new("ErrHTC.Sto_TranspPlanUpdate_w_Conflick_VINOld_VINOfCarIdnew",
            $"VIN của mã xe mới {carId} không khớp với VIN của kế hoạch có FVIN = {vinPlan}. Bạn muốn lưu KHVT này?"));
    }

    /// <summary>
    /// `Sto_TranspPlanGenProv_Distr_New20181119`: đi = tỉnh của kho, đến = tỉnh của đại lý HTC, huyện = huyện đầu tiên của tỉnh.
    /// Chỉ gợi ý, không ghi; mã null thì màn giữ giá trị đang có.
    /// </summary>
    public static async Task<(TransportPlanIssue? Error, List<TransportPlanRoute> Routes)> SuggestRoutesAsync(
        AppDbContext db, Guid orgId, IReadOnlyCollection<TransportPlanRouteRowDto>? rows)
    {
        var routes = new List<TransportPlanRoute>();
        if (rows is null || rows.Count == 0) return (new("ErrHTC.Sto_TranspPlanCreate_TableBeBlank", "Không có KHVT được chọn."), routes);

        var picked = new List<(string VinPlan, string Dealer, string Storage)>();
        foreach (var row in rows)
        {
            var vinPlan = Code(row.VinPlan);
            var plan = await db.TransportPlans.AsNoTracking().FirstOrDefaultAsync(p => p.OrgId == orgId && p.VINPlan == vinPlan);
            if (plan is null) return (new("ErrHTC.CommonAppData_Sto_TranspPlanNotFound", $"Không tìm thấy kế hoạch {vinPlan}."), routes);
            if (plan.TPStatus != "P")
                return (new("ErrHTC.Sto_TranspPlanUpdate_InvalidTPStatus", $"Kế hoạch {vinPlan} đang ở trạng thái {plan.TPStatus}, chỉ gợi ý khi trạng thái P."), routes);
            picked.Add((vinPlan, Code(row.DealerCode ?? plan.DealerCode), Code(row.StorageCode ?? plan.StorageCode)));
        }

        var dealers = (await db.Dealers.AsNoTracking().Where(d => d.OrgId == orgId).Select(d => new { d.DealerCode, d.BUCode, d.ProvinceCode }).ToListAsync())
            .Where(d => Code(d.BUCode).StartsWith("HTC", StringComparison.Ordinal))
            .GroupBy(d => d.DealerCode, Cmp).ToDictionary(g => g.Key, g => g.First().ProvinceCode, Cmp);
        var storages = (await db.Storages.AsNoTracking().Where(s => s.OrgId == orgId).Select(s => new { s.StorageCode, s.ProvinceCode }).ToListAsync())
            .GroupBy(s => s.StorageCode, Cmp).ToDictionary(g => g.Key, g => g.First().ProvinceCode, Cmp);
        var provinces = (await db.MstProvinces.AsNoTracking().Where(p => p.OrgId == orgId).Select(p => p.ProvinceCode).ToListAsync()).ToHashSet(Cmp);
        var districts = (await db.MstDistricts.AsNoTracking().Where(d => d.OrgId == orgId).Select(d => new { d.ProvinceCode, d.DistrictCode }).ToListAsync())
            .GroupBy(d => d.ProvinceCode, Cmp).ToDictionary(g => g.Key, g => g.Min(d => d.DistrictCode), Cmp);
        // Nguồn trả chéo hai huyện (huyện đi lấy theo tỉnh đến và ngược lại); ở đây huyện luôn thuộc đúng tỉnh của nó.
        string? DistrictOf(string? province) => province is null ? null : districts.GetValueOrDefault(province);

        foreach (var (vinPlan, dealer, storage) in picked)
        {
            var origin = NullIfBlank(storages.GetValueOrDefault(storage));
            var to = NullIfBlank(dealers.GetValueOrDefault(dealer));
            if (to is not null && !provinces.Contains(to)) to = null;
            routes.Add(new(vinPlan, origin, DistrictOf(origin), to, DistrictOf(to)));
        }
        return (null, routes);
    }

    /// <summary>`Sto_TranspPlan_Del_New20181119`: xóa theo cặp VINPlan + ExpectedDate, chỉ khi trạng thái P.</summary>
    public static async Task<(TransportPlanIssue? Error, int Deleted)> DeleteAsync(AppDbContext db, Guid orgId, string? vinPlanInput, DateTime? expectedDate)
    {
        var vinPlan = Code(vinPlanInput);
        var plans = (await db.TransportPlans.Where(p => p.OrgId == orgId && p.VINPlan == vinPlan).ToListAsync())
            .Where(p => expectedDate is null || p.ExpectedDate?.Date == expectedDate.Value.Date).ToList();
        if (plans.Count == 0) return (new("ErrHTC.CommonAppData_Sto_TranspPlanNotFound", $"Không tìm thấy kế hoạch {vinPlan}."), 0);
        if (expectedDate is null && plans.Count > 1)
            return (new("ErrHTC.Sto_TranspPlan_Del", $"Có {plans.Count} kế hoạch {vinPlan}, cần chọn ngày dự kiến (expectedDate) để xóa."), 0);
        var locked = plans.FirstOrDefault(p => p.TPStatus != "P");
        if (locked is not null)
            return (new("ErrHTC.Sto_TranspPlan_Del_InvalidStatus", $"Chỉ được xóa KHVT ở trạng thái P (kế hoạch {vinPlan} đang {locked.TPStatus})."), 0);
        db.TransportPlans.RemoveRange(plans);
        await db.SaveChangesAsync();
        return (null, plans.Count);
    }

    private static async Task<int> CountMappedAsync(AppDbContext db, Guid orgId, TransportPlan plan)
    {
        var refNo = Code(plan.RefNo);
        var rows = await db.TransportPlans.AsNoTracking()
            .Where(p => p.OrgId == orgId && p.RefNo != null && p.RefNo.ToUpper() == refNo && p.Vin != null && p.Vin != "")
            .Select(p => new { p.LCTemp, p.ModelCode, p.SpecCode, p.ColorCode }).ToListAsync();
        return rows.Count(p => MatchesPlan(plan, p.LCTemp, p.ModelCode, p.SpecCode, p.ColorCode));
    }

    /// <summary>`SoLuongDaVe` = xe đã lên tàu + đã tới cảng của chi tiết PI, khớp theo hợp đồng + work order + model/spec/màu.</summary>
    private static async Task<int> CountArrivedAsync(AppDbContext db, Guid orgId, TransportPlan plan)
    {
        var refNo = Code(plan.RefNo);
        if (!await db.OrdPerformanceInvoices.AnyAsync(h => h.OrgId == orgId && h.RefNo.ToUpper() == refNo)) return 0;
        var lines = (await db.OrdPerformanceInvoiceDetails.AsNoTracking().Where(d => d.OrgId == orgId && d.RefNo.ToUpper() == refNo).ToListAsync())
            .Where(d => d.Quantity > 0 && Code(d.WorkOrderNo).Length > 0 && Code(d.ContractNo).Length > 0 && MatchesPlan(plan, d.LCTemp, d.ModelCode, d.SpecCode, d.ColorCode))
            .Select(d => (WorkOrder: Code(d.WorkOrderNo), Contract: Code(d.ContractNo), LCTemp: Code(d.LCTemp))).Distinct().ToList();
        if (lines.Count == 0) return 0;

        var workOrders = lines.Select(l => l.WorkOrder).Distinct().ToList();
        var cars = (await db.CarVinMasters.AsNoTracking()
                .Where(c => c.OrgId == orgId && c.WorkOrderNo != null && workOrders.Contains(c.WorkOrderNo.ToUpper()))
                .Select(c => new { c.VIN, c.PackingListNo, c.WorkOrderNo, c.ModelCode, c.SpecCode, c.ColorCode }).ToListAsync())
            .Where(c => Same(c.ModelCode, plan.ModelCode) && Same(c.SpecCode, plan.SpecCode) && Same(c.ColorCode, plan.ColorCode)).ToList();
        var contracts = await ResolveContractsAsync(db, orgId, cars.Select(c => (c.VIN, c.PackingListNo)).ToList());
        return lines.Sum(l => cars.Count(c => Code(c.WorkOrderNo) == l.WorkOrder && Same(contracts.GetValueOrDefault(c.VIN), l.Contract)));
    }

    /// <summary>VIN → hợp đồng ngoại qua packing list và L/C; VIN chưa lên tàu thì không có trong kết quả.</summary>
    private static async Task<Dictionary<string, string>> ResolveContractsAsync(
        AppDbContext db, Guid orgId, IReadOnlyCollection<(string Vin, string? PackingListNo)> cars)
    {
        var result = new Dictionary<string, string>(Cmp);
        var plNos = cars.Select(c => Code(c.PackingListNo)).Where(x => x.Length > 0).Distinct().ToList();
        // Màn tạo packing list của app chỉ ghi dòng PackingListVin, chưa ghi ngược CarVinMaster.PackingListNo.
        var looseVins = cars.Where(c => Code(c.PackingListNo).Length == 0).Select(c => c.Vin).ToList();
        var plIdByVin = (await db.PackingListVins.AsNoTracking().Where(v => v.OrgId == orgId && looseVins.Contains(v.Vin))
                .Select(v => new { v.Id, v.Vin, v.PLId }).ToListAsync())
            .GroupBy(v => v.Vin, Cmp).ToDictionary(g => g.Key, g => g.OrderByDescending(v => v.Id).First().PLId, Cmp);
        var plIds = plIdByVin.Values.Distinct().ToList();
        var packings = await db.PackingLists.AsNoTracking().Where(p => p.OrgId == orgId && (plNos.Contains(p.PLNo.ToUpper()) || plIds.Contains(p.Id)))
            .Select(p => new { p.Id, p.PLNo, p.LcNo }).ToListAsync();
        var lcNos = packings.Select(p => Code(p.LcNo)).Distinct().ToList();
        var lcs = await (from l in db.CtLcs.AsNoTracking().Where(l => l.OrgId == orgId && lcNos.Contains(l.LCNo.ToUpper()))
                         join c in db.CtContractOverseas.AsNoTracking().Where(c => c.OrgId == orgId) on l.ContractNo equals c.ContractNo
                         select new { l.LCNo, l.ContractNo }).ToListAsync();
        foreach (var (vin, plNo) in cars)
        {
            var pl = Code(plNo).Length > 0
                ? packings.FirstOrDefault(p => Same(p.PLNo, plNo))
                : plIdByVin.TryGetValue(vin, out var id) ? packings.FirstOrDefault(p => p.Id == id) : null;
            var lc = pl is null ? null : lcs.FirstOrDefault(l => Same(l.LCNo, pl.LcNo));
            if (lc is not null) result[vin] = lc.ContractNo;
        }
        return result;
    }

    private static async Task<(TransportPlanIssue? Error, CarVinMaster? Car)> FindActiveCarAsync(AppDbContext db, Guid orgId, string? carIdInput)
    {
        var carId = Code(carIdInput);
        // Dữ liệu cũ của app dùng VIN làm mã xe; ưu tiên dòng khớp CarId.
        var cars = await db.CarVinMasters.AsNoTracking()
            .Where(c => c.OrgId == orgId && ((c.CarId != null && c.CarId.ToUpper() == carId) || c.VIN == carId)).ToListAsync();
        var car = cars.OrderByDescending(c => Same(c.CarId, carId)).ThenBy(c => c.Id).FirstOrDefault();
        if (car is null) return (new("ErrHTC.CommonAppData_CarCarIdNotFound", $"Mã xe {carId} không tồn tại."), null);
        if ((car.FlagActive ?? "1") != "1") return (new("ErrHTC.CommonAppData_CarInvalidFlagActive", $"Mã xe {carId} không còn hoạt động."), null);
        return (null, car);
    }

    /// <summary>`Car_Car.VIN`: xe đặt hàng trỏ về VIN bằng MappedVin; chưa ghép thì cột VIN của dòng chỉ là mã xe.</summary>
    private static string VinOfCar(CarVinMaster car) =>
        !string.IsNullOrWhiteSpace(car.MappedVin) ? Code(car.MappedVin) : Same(car.VIN, car.CarId) ? "" : Code(car.VIN);

    private static bool SameSpec(TransportPlan plan, CarVinMaster car) =>
        Same(plan.SpecCode, car.SpecCode) && Same(plan.ModelCode, car.ModelCode) && Same(plan.ColorCode, car.ColorCode);

    /// <summary>Kế hoạch tạo trước khi có cột LCTemp (null) thì bỏ qua vế LCTemp.</summary>
    private static bool MatchesPlan(TransportPlan plan, string? lcTemp, string? model, string? spec, string? color) =>
        (plan.LCTemp is null || Same(plan.LCTemp, lcTemp)) && Same(plan.ModelCode, model) && Same(plan.SpecCode, spec) && Same(plan.ColorCode, color);

    private static bool SameIfSet(string? planValue, string? other) => Code(planValue).Length == 0 || Same(planValue, other);
    private static bool Same(string? a, string? b) => Code(a) == Code(b);
    private static string Code(string? s) => (s ?? "").Trim().ToUpperInvariant();
    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

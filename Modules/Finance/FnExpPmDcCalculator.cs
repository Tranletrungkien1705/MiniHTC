using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>Số liệu gốc của một xe để tính CPTC/CKTT, lấy từ hệ thống chứ không nhận từ giao diện.</summary>
public sealed record FnExpPmDcCar(
    string CarId, string Vin, string SpecCode, string SOCode, decimal UnitPriceActual, string? AssemblyStatus,
    string? SOType, string? SPCode, DateTime? TotalCompletedDate, DateTime? CarCancelDate,
    DateTime? SodApprovedDate, DateTime? DepositDutyEndDate, DateTime? DateStart, DateTime? DateEnd, int? TermActual);

public sealed record FnExpPmDcAmount(
    int FnDepositCountDate, decimal FnDepositAmount, int FnGrtCountDate, decimal FnGrtAmount, int PDCountDate, decimal PDAmount)
{
    public decimal FnTotalAmount => FnDepositAmount + FnGrtAmount;
}

/// <summary>
/// Chi phí tài chính (CPTC) và chiết khấu thanh toán (CKTT) của bảng tính DMS40 —
/// port `zzz_..._Calc_CntDate_Pmt_New20220331` và `zzz_..._Calc_GetTotalCompletedDate` (2010.HTC `DMS40/0.41.CalcFnExp.cs:216, 795`).
/// </summary>
public static class FnExpPmDcCalculator
{
    // Bản 20220331 mà hàm lưu gọi đã cho CBU giống CKD: biến mang tên @CBU_0_30/@CBU_0_70 nhưng được gán 0.15/0.85 (:998-999, :1127).
    private const decimal DepositRatio = 0.15m;
    private const decimal GuaranteeRatio = 0.85m;
    private const int MaxDiscountDays = 15;

    private static readonly string[] DetailDateColumns =
        ["CarCancelDate", "SodApprovedDate", "SodDepositDutyEndDate", "TotalCompletedDate", "DateStart", "DateEnd"];

    public static FnExpPmDcAmount Calc(FnExpPmDcCar car, DateTime termFrom, DateTime termTo, DateTime termPrevTo, decimal fnExpPercent, decimal pmtDsPercent)
    {
        var done = car.TotalCompletedDate?.Date;
        var doneInTerm = done >= termFrom.Date && done <= termTo.Date;
        var known = car.AssemblyStatus is "CKD" or "CBU";

        int FnDays(DateTime? dutyEnd)
        {
            // Trả đủ trước kỳ thì kỳ này không còn chi phí; chưa trả hoặc trả sau kỳ thì tính tới cuối kỳ.
            if (dutyEnd is null || done < termFrom.Date || dutyEnd.Value.Date > termTo.Date) return 0;
            var end = doneInTerm ? done!.Value : termTo.Date;
            var start = dutyEnd.Value.Date < termFrom.Date ? termPrevTo.Date : dutyEnd.Value.Date;
            return Math.Max(0, (end - start).Days);
        }

        decimal Amount(decimal ratio, decimal percent, int days) => known ? ratio * car.UnitPriceActual * percent / 100m * days / 360m : 0m;

        var depositDays = FnDays(car.DepositDutyEndDate);
        var grtDays = FnDays(car.DateEnd);

        var pdDays = 0;
        if (known && doneInTerm && car.CarCancelDate is null && (car.SOType == "P" || (car.SOType == "U" && car.SPCode == "CCK")))
            pdDays = car.DateEnd is null ? MaxDiscountDays : Math.Clamp((car.DateEnd.Value.Date - done!.Value).Days, 0, MaxDiscountDays);

        return new FnExpPmDcAmount(
            depositDays, Amount(DepositRatio, fnExpPercent, depositDays),
            grtDays, Amount(GuaranteeRatio, fnExpPercent, grtDays),
            pdDays, Amount(GuaranteeRatio, pmtDsPercent, pdDays));
    }

    /// <summary>
    /// Đọc và kiểm từng xe theo thứ tự đầu vào (`myCar_CheckCar`: xe tồn tại, trạng thái thanh toán P/A/F, đúng đại lý).
    /// Trả lỗi đầu tiên gặp phải; khi có lỗi thì danh sách xe không dùng được.
    /// </summary>
    public static async Task<(List<FnExpPmDcCar> Cars, string? ErrorCode, string? Error)> LoadCarsAsync(
        AppDbContext db, Guid orgId, string dealerCode, IReadOnlyList<(string CarId, string Vin)> keys)
    {
        var result = new List<FnExpPmDcCar>();
        var ids = keys.Select(k => k.CarId).Where(x => x != "").Distinct().ToList();
        // Xe chưa có CarId được màn tìm xe trả về bằng chính số VIN.
        var vins = keys.Select(k => k.Vin).Concat(ids).Where(x => x != "").Distinct().ToList();

        var rows = await db.CarVinMasters.AsNoTracking()
            .Where(c => c.OrgId == orgId && ((c.CarId != null && ids.Contains(c.CarId)) || vins.Contains(c.VIN))).ToListAsync();

        var cars = new List<CarVinMaster>();
        foreach (var (carId, vin) in keys)
        {
            var label = carId != "" ? carId : vin;
            var car = rows.FirstOrDefault(c => carId != "" && c.CarId == carId)
                ?? rows.FirstOrDefault(c => c.VIN == (carId != "" ? carId : vin));
            if (label == "" || car is null || (vin != "" && !string.Equals(car.VIN, vin, StringComparison.OrdinalIgnoreCase)))
                return (result, "ErrHTC.CommonAppData_CarCarIdNotFound", $"Không tìm thấy xe '{label}' (VIN '{vin}').");
            if (!string.IsNullOrEmpty(car.PaymentStatus) && car.PaymentStatus is not ("P" or "A" or "F"))
                return (result, "ErrHTC.CommonAppData_CarInvalidPaymentStatus", $"Xe '{label}' có trạng thái thanh toán '{car.PaymentStatus}', chỉ nhận P / A / F.");
            if (!string.Equals(car.DealerCode?.Trim(), dealerCode, StringComparison.OrdinalIgnoreCase))
                return (result, "ErrHTC.CommonAppData_CarDealerAccessDeny", $"Xe '{label}' không thuộc đại lý '{dealerCode}'.");
            if (cars.Any(c => c.Id == car.Id))
                return (result, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_Save_Input_DMS40_FnExp_Calc_FnExp_PmDcDtlTblInvalid", $"Xe '{label}' bị lặp trong bảng tính.");
            cars.Add(car);
        }

        var soCodes = cars.Where(c => c.SOCode != null).Select(c => c.SOCode!).Distinct().ToList();
        var orders = await db.SalesOrders.AsNoTracking()
            .Where(s => s.OrgId == orgId && soCodes.Contains(s.SoCode) && s.Status != "R" && s.Status != "C").ToListAsync();
        var orderIds = orders.Select(o => o.Id).ToList();
        var lines = await db.SalesOrderLines.AsNoTracking().Where(l => l.OrgId == orgId && orderIds.Contains(l.SalesOrderId)).ToListAsync();

        var carKeys = cars.Select(PayKey).ToList();
        var carVins = cars.Select(c => c.VIN).ToList();
        var paid = (await (from d in db.PmtPaymentDetails.AsNoTracking()
                           join p in db.PmtPayments.AsNoTracking() on d.PaymentNo equals p.PaymentNo
                           where d.OrgId == orgId && p.OrgId == orgId && d.CarId != null && carKeys.Contains(d.CarId) && p.PaymentStatus == "F"
                           select new { CarId = d.CarId!, d.Amount, p.PaymentEndDate }).ToListAsync())
            .GroupBy(x => x.CarId)
            .ToDictionary(g => g.Key, g => (Total: g.Sum(x => x.Amount ?? 0m), Last: g.Max(x => x.PaymentEndDate)));

        var grtLines = await db.BankGuaranteeDtls.AsNoTracking()
            .Where(d => d.OrgId == orgId && ((d.CarId != null && carKeys.Contains(d.CarId)) || carVins.Contains(d.VIN))
                        && d.GuaranteeDetailStatus != "R" && d.GuaranteeDetailStatus != "C")
            .OrderByDescending(d => d.Id).ToListAsync();
        var grtIds = grtLines.Select(d => d.GuaranteeId).Distinct().ToList();
        var grts = await db.BankGuarantees.AsNoTracking()
            .Where(g => g.OrgId == orgId && grtIds.Contains(g.Id) && g.Status != "R" && g.Status != "C").ToDictionaryAsync(g => g.Id);

        var specCodes = cars.SelectMany(c => new[] { c.ActualSpec, c.SpecCode }).Where(s => s != null).Select(s => s!).Distinct().ToList();
        var assembly = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId && specCodes.Contains(s.SpecCode))
                .Select(s => new { s.SpecCode, s.AssemblyStatus }).ToListAsync())
            .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().AssemblyStatus);

        foreach (var car in cars)
        {
            var key = PayKey(car);
            var order = orders.FirstOrDefault(o => o.SoCode == car.SOCode);
            // Nguồn `inner join` đơn bán còn hiệu lực: xe không có đơn thì không lên được lưới để tính.
            if (order is null)
                return (result, "ErrHTC.DMS40_FnExp_Calc_FnExp_PmDc_Save", $"Xe '{key}' không có đơn bán còn hiệu lực nên không tính được chi phí tài chính.");
            var line = lines.FirstOrDefault(l => l.SalesOrderId == order.Id && l.ModelCode == car.ModelCode && l.SpecCode == car.SpecCode && l.ColorCode == car.ColorCode);
            var grtLine = grtLines.FirstOrDefault(d => d.CarId == key)
                ?? grtLines.FirstOrDefault(d => string.IsNullOrEmpty(d.CarId) && car.VIN != "" && d.VIN == car.VIN);
            var grt = grtLine is null ? null : grts.GetValueOrDefault(grtLine.GuaranteeId);

            var completed = paid.TryGetValue(key, out var pay) && pay.Total >= car.UnitPriceActual ? pay.Last : car.CarCancelDate;
            var status = assembly.GetValueOrDefault(car.ActualSpec ?? "") ?? assembly.GetValueOrDefault(car.SpecCode ?? "");

            result.Add(new FnExpPmDcCar(
                key, car.VIN, car.SpecCode ?? "", order.SoCode, car.UnitPriceActual ?? 0m, status?.Trim().ToUpperInvariant(),
                SoType(order.OrderType), order.SPCode?.Trim().ToUpperInvariant(), completed, car.CarCancelDate,
                line?.ApprovedDate ?? order.ApprovedDate,
                line?.DepositDutyEndDate ?? order.DepositDutyEndDate ?? car.DepositDutyEndDate,
                grtLine?.DateStart, grtLine?.DateEnd ?? grt?.DateEnd, grt?.TermActual));
        }
        return (result, null, null);
    }

    /// <summary>Các cột kết quả của `DMS40_FnExp_Calc_FnExp_PmDcDtl` mà bảng dòng trong app còn thiếu.</summary>
    internal static async Task EnsureColumnsAsync(DbConnection conn, bool isPg, string numCol)
    {
        const string table = "Fin_DMS40_FnExp_Calc_FnExp_PmDcDtl";
        foreach (var c in new[] { "FnDepositCountDate", "FnGrtCountDate", "PDCountDate", "TermActual" })
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, table, c, "INT NULL");
        foreach (var c in new[] { "FnDepositAmount", "FnGrtAmount" })
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, table, c, $"{numCol} NULL");
        foreach (var c in DetailDateColumns)
            await FinanceModuleEndpoints.EnsureColumnAsync(conn, isPg, table, c, "TEXT NULL");
    }

    /// <summary>Ghi kết quả và các mốc ngày đã dùng để tính vào dòng xe vừa thêm.</summary>
    internal static Task<int> SaveResultAsync(DbConnection conn, DbTransaction tx, string caNo, FnExpPmDcCar car, FnExpPmDcAmount a)
    {
        static string? Day(DateTime? d) => d?.ToString("yyyy-MM-dd");
        return FinanceModuleEndpoints.ExecTxAsync(conn, tx, @"
            UPDATE Fin_DMS40_FnExp_Calc_FnExp_PmDcDtl
            SET FnDepositCountDate = @dd, FnDepositAmount = @da, FnGrtCountDate = @gd, FnGrtAmount = @ga, PDCountDate = @pd,
                TermActual = @ta, CarCancelDate = @cc, SodApprovedDate = @sa, SodDepositDutyEndDate = @sd,
                TotalCompletedDate = @tc, DateStart = @ds, DateEnd = @de
            WHERE CaNo = @ca AND CarID = @cid",
            ("@dd", a.FnDepositCountDate), ("@da", a.FnDepositAmount), ("@gd", a.FnGrtCountDate), ("@ga", a.FnGrtAmount), ("@pd", a.PDCountDate),
            ("@ta", car.TermActual), ("@cc", Day(car.CarCancelDate)), ("@sa", Day(car.SodApprovedDate)), ("@sd", Day(car.DepositDutyEndDate)),
            ("@tc", Day(car.TotalCompletedDate)), ("@ds", Day(car.DateStart)), ("@de", Day(car.DateEnd)), ("@ca", caNo), ("@cid", car.CarId));
    }

    private static string PayKey(CarVinMaster c) => string.IsNullOrEmpty(c.CarId) ? c.VIN : c.CarId;

    // App lưu cả mã gốc P/U lẫn chữ Plan/UnPlan trong OrderType.
    private static string? SoType(string? orderType) => orderType?.Trim().ToUpperInvariant() switch
    {
        "PLAN" => "P",
        "UNPLAN" => "U",
        var x => x
    };
}

using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

/// <summary>Bộ lọc còn thiếu của FrmDataTTCCK (`btnQuery_Click`); đại lý/đơn hàng/model/vùng vẫn là tham số riêng của endpoint.</summary>
public sealed record PaymentDelayFilter(
    string? Vin = null, string? GrtNo = null, string? CptcStatus = null,
    string? FlagPmtDelayDone = null, string? FlagEarlyCancel = null, string? FlagIsHtc = null,
    DateTime? DateOpenFrom = null, DateTime? DateOpenTo = null,
    DateTime? GrtDateEndFrom = null, DateTime? GrtDateEndTo = null,
    DateTime? OsodApprovedFrom = null, DateTime? OsodApprovedTo = null,
    DateTime? DealDateFrom = null, DateTime? DealDateTo = null);

/// <summary>Một lần thanh toán cho bảo lãnh (`#tbl_TTBL`); MyIdx 1..3 là nhóm cột PM1..PM3 trên lưới.
/// `DiscountValue` dương là chiết khấu, âm là phạt, null khi thiếu dữ liệu nền để tính.</summary>
public sealed record PaymentDelayLine(
    int MyIdx, string PaymentNo, string GuaranteeNo, DateTime PaymentEndDate, decimal PmtDtlAmount, decimal GrtDtlValue,
    DateTime? GrtDtlDateStart, DateTime? GrtDtlDateEnd, int? DiscountDays,
    decimal DiscountPercent, decimal PenaltyPercent, decimal? DiscountValue);

public sealed record PaymentDelayInfo(
    decimal? DebtPolicyRatio, decimal? DebtPolicyValue, DateTime? DebtPolicyPaymentEndDate, List<PaymentDelayLine> Lines)
{
    /// <summary>`Sum(f_DiscountValue)` trên mọi lần thanh toán.</summary>
    public decimal GuaranteeDiscount => Lines.Sum(l => l.DiscountValue ?? 0m);
    /// <summary>Cột "Số tiền chiết khấu" = T = PM1 + PM2 + PM3; nguồn đã bỏ bước so với D.</summary>
    public decimal DiscountValue => Lines.Take(3).Sum(l => l.DiscountValue ?? 0m);
}

/// <summary>Chiết khấu/phạt và nợ chính sách của báo cáo data TTC-CK (2010.HTC FrmDataTTCCK):
/// cửa tổng hợp `RptPayment_01_New20210601_Mst` (`BizHTC.zTemp.cs:24433`), cửa chi tiết `mySql_RptPayment_01` (`RptSQLQuery.cs:14564`).</summary>
public static class PaymentDelayDiscountReport
{
    private const decimal PercentDaysOfYear = 36000m;            // 100 * HTCConst.DayOfYear (360)
    private const int MaxDeclareWorkingDays = 2;                 // HTC_DiscountPolicy_MaxDeclare_WorkingDays
    private static readonly DateTime LateEntryRuleStart = new(2012, 10, 1);

    /// <summary>Cửa tổng hợp: số ngày được chiết khấu không vượt kỳ hạn bảo lãnh; đơn KCK không tính.</summary>
    public static decimal MstDiscountValue(decimal amount, int? days, int term, decimal discountPercent, decimal penaltyPercent, string? spCode)
    {
        if (days is not { } d || Key(spCode) == "KCK") return 0m;
        return d < 0 ? d * penaltyPercent * amount / PercentDaysOfYear
                     : Math.Min(d, term) * discountPercent * amount / PercentDaysOfYear;
    }

    /// <summary>Cửa chi tiết: `f_DiscountRate_Get_01` — trả trong hạn nhưng nhập liệu trễ quá 2 ngày làm việc thì mất chiết khấu.</summary>
    public static decimal? DetailDiscountValue(decimal amount, string? flagDtlDiscount, DateTime paymentEndDate, DateTime? grtDateEnd,
        DateTime? createdDateDayT, decimal discountPercent, decimal penaltyPercent)
    {
        if (flagDtlDiscount != "1") return 0m;
        if (grtDateEnd is null) return null;
        var days = (grtDateEnd.Value.Date - paymentEndDate.Date).Days;
        decimal percent;
        if (days < 0) percent = penaltyPercent;
        else if (paymentEndDate.Date < LateEntryRuleStart) percent = discountPercent;
        else if (createdDateDayT is null) return null;           // lịch làm việc chưa phủ ngày nhập
        else percent = createdDateDayT.Value.Date <= paymentEndDate.Date ? discountPercent : 0m;
        return days * percent * amount / PercentDaysOfYear;
    }

    private static string Key(string? s) => (s ?? "").Trim().ToUpperInvariant();

    private static bool InRange(DateTime? d, DateTime? from, DateTime? to) =>
        (from is null || d?.Date >= from.Value.Date) && (to is null || d?.Date <= to.Value.Date);

    private static bool Same(string? value, string? filter) => Key(filter) == "" || Key(value) == Key(filter);

    private static bool Like(string? value, string? filter) => Key(filter) == "" || Key(value).Contains(Key(filter));

    // Dữ liệu app lưu CarId hoặc VIN ở cột CarId của các bảng con.
    private static IEnumerable<T> OfCar<T>(ILookup<string, T> rows, CarVinMaster c) =>
        Key(c.CarId) == "" || Key(c.CarId) == Key(c.VIN) ? rows[Key(c.VIN)] : rows[Key(c.CarId)].Concat(rows[Key(c.VIN)]);

    public static async Task<List<CarVinMaster>> FilterCarsAsync(AppDbContext db, Guid orgId, List<CarVinMaster> cars, PaymentDelayFilter f)
    {
        var legal = Key(f.FlagIsHtc) switch { "HTC" => "1", "HTV" => "2", var x => x };
        cars = cars.Where(c => Like(c.VIN, f.Vin) && Same(c.CPTCStatus, f.CptcStatus)
            && Same(c.FlagEarlyCancel, f.FlagEarlyCancel) && Same(c.FlagisHTC, legal)).ToList();

        var byOsod = f.OsodApprovedFrom is not null || f.OsodApprovedTo is not null;
        if (Key(f.FlagPmtDelayDone) != "" || byOsod)
        {
            var orders = (await db.SalesOrders.AsNoTracking().Where(o => o.OrgId == orgId)
                .Select(o => new { o.Id, o.SoCode, o.FlagPmtDelayDone }).ToListAsync()).ToLookup(o => Key(o.SoCode));
            var lines = byOsod
                ? (await db.SalesOrderLines.AsNoTracking().Where(l => l.OrgId == orgId && l.ApprovedDate != null)
                    .Select(l => new { l.SalesOrderId, l.ModelCode, l.SpecCode, l.ColorCode, l.ApprovedDate }).ToListAsync()).ToLookup(l => l.SalesOrderId)
                : null;
            // Dòng đơn khớp xe theo SOCode + RootSpec + Model + Màu như phép nối Ord_SalesOrderDetail của nguồn.
            cars = cars.Where(c => orders[Key(c.SOCode)].Any(o => Same(o.FlagPmtDelayDone, f.FlagPmtDelayDone)
                && (lines is null || lines[o.Id].Any(l => Key(l.SpecCode) == Key(c.RootSpec) && Key(l.ModelCode) == Key(c.ModelCode)
                    && Key(l.ColorCode) == Key(c.ColorCode) && InRange(l.ApprovedDate, f.OsodApprovedFrom, f.OsodApprovedTo))))).ToList();
        }

        if (Key(f.GrtNo) != "" || f.DateOpenFrom is not null || f.DateOpenTo is not null || f.GrtDateEndFrom is not null || f.GrtDateEndTo is not null)
        {
            var matched = (await (from d in db.BankGuaranteeDtls.AsNoTracking()
                                  join g in db.BankGuarantees.AsNoTracking() on d.GuaranteeId equals g.Id
                                  where d.OrgId == orgId && g.OrgId == orgId
                                        && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")
                                        && (g.Status == "A" || g.Status == "F")
                                  select new { d.CarId, d.VIN, g.GuaranteeNo, g.DateOpen, g.DateEnd }).ToListAsync())
                .Where(g => Like(g.GuaranteeNo, f.GrtNo) && InRange(g.DateOpen, f.DateOpenFrom, f.DateOpenTo)
                    && InRange(g.DateEnd, f.GrtDateEndFrom, f.GrtDateEndTo))
                .ToLookup(g => Key(string.IsNullOrWhiteSpace(g.CarId) ? g.VIN : g.CarId));
            cars = cars.Where(c => OfCar(matched, c).Any()).ToList();
        }

        if (f.DealDateFrom is not null || f.DealDateTo is not null)
        {
            var deals = (await db.DealerDealDetails.AsNoTracking()
                    .Where(d => d.OrgId == orgId && d.DeliveryDate != null && d.DeliveryStatus != "R" && d.DeliveryStatus != "C")
                    .Select(d => new { d.CarId, d.DeliveryDate }).ToListAsync())
                .Where(d => InRange(d.DeliveryDate, f.DealDateFrom, f.DealDateTo)).ToLookup(d => Key(d.CarId));
            cars = cars.Where(c => OfCar(deals, c).Any()).ToList();
        }
        return cars;
    }

    /// <summary>Trả số liệu theo `CarVinMaster.Id`.</summary>
    public static async Task<Dictionary<long, PaymentDelayInfo>> BuildAsync(
        AppDbContext db, Guid orgId, List<CarVinMaster> cars, bool isMst, bool isTckt = false)
    {
        var payments = (await (from d in db.PmtPaymentDetails.AsNoTracking()
                               join p in db.PmtPayments.AsNoTracking() on d.PaymentNo equals p.PaymentNo
                               where d.OrgId == orgId && p.OrgId == orgId && d.CarId != null
                                     && p.PaymentStatus == "F" && p.PaymentEndDate != null
                               select new { d.CarId, d.GuaranteeNo, d.Amount, p.PaymentNo, p.PaymentEndDate, p.CreatedDate }).ToListAsync())
            .ToLookup(p => Key(p.CarId));
        // Nguồn nối chi tiết bảo lãnh theo số bảo lãnh của phiếu thu, không lọc trạng thái.
        var guarantees = (await (from d in db.BankGuaranteeDtls.AsNoTracking()
                                 join g in db.BankGuarantees.AsNoTracking() on d.GuaranteeId equals g.Id
                                 where d.OrgId == orgId && g.OrgId == orgId
                                 select new { d.CarId, d.VIN, d.GrtValue, d.DateStart, d.DateEnd, d.FlagDtlDiscount, g.GuaranteeNo, g.Term }).ToListAsync())
            .ToLookup(g => Key(string.IsNullOrWhiteSpace(g.CarId) ? g.VIN : g.CarId));
        var discounts = await db.Discounts.AsNoTracking().Where(d => d.OrgId == orgId)
            .OrderByDescending(d => d.EffectiveDate).ToListAsync();
        var workingDays = isMst ? [] : (await db.MstCalendars.AsNoTracking()
                .Where(c => c.OrgId == orgId && c.CalendarType == "WorkingDay" && (c.StatusValue == "0" || c.StatusValue == null))
                .Select(c => c.Date).ToListAsync())
            .Select(d => d.Date).Distinct().Order().ToList();
        var orders = (await db.SalesOrders.AsNoTracking().Where(o => o.OrgId == orgId)
            .Select(o => new { o.SoCode, o.OrderType, o.SPCode }).ToListAsync()).ToLookup(o => Key(o.SoCode));
        var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId)
            .Select(s => new { s.SpecCode, s.AssemblyStatus }).ToListAsync()).ToLookup(s => Key(s.SpecCode), s => s.AssemblyStatus);
        var policies = (await db.SalesPolicyDebtRatios.AsNoTracking().Where(p => p.OrgId == orgId).ToListAsync()).ToLookup(p => Key(p.SPCode));
        var delivered = (await db.DeliveryOrderCars.AsNoTracking()
                .Where(d => d.OrgId == orgId && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F"))
                .Select(d => new { d.CarId, d.Vin }).ToListAsync())
            .ToLookup(d => Key(string.IsNullOrWhiteSpace(d.CarId) ? d.Vin : d.CarId));

        // Ngày làm việc gần nhất từ ngày nhập trở đi, lùi 2 ngày làm việc (`#tbl_Mst_Calendar_DayT`).
        DateTime? DayT(DateTime created)
        {
            var i = workingDays.BinarySearch(created.Date);
            if (i < 0) i = ~i;
            return i < workingDays.Count && i >= MaxDeclareWorkingDays ? workingDays[i - MaxDeclareWorkingDays] : null;
        }

        var result = new Dictionary<long, PaymentDelayInfo>();
        foreach (var c in cars)
        {
            var so = orders[Key(c.SOCode)].FirstOrDefault();
            var carPayments = OfCar(payments, c).ToList();
            var carGuarantees = OfCar(guarantees, c).ToList();

            var ratio = DebitReport02Builder.Ratio(so?.OrderType, specs[Key(c.SpecCode)].FirstOrDefault(),
                OfCar(delivered, c).Any(), policies[Key(so?.SPCode)].FirstOrDefault());
            var debtValue = c.UnitPriceActual * ratio;
            DateTime? debtDate = null;
            var accum = 0m;
            foreach (var day in carPayments.GroupBy(p => p.PaymentEndDate!.Value.Date).OrderBy(g => g.Key))
            {
                accum += day.Sum(p => p.Amount ?? 0m);
                if (accum >= debtValue) { debtDate = day.Key; break; }
            }

            var lines = new List<PaymentDelayLine>();
            foreach (var p in carPayments.Where(p => Key(p.GuaranteeNo) != "")
                         .OrderBy(p => p.PaymentEndDate!.Value.Date).ThenBy(p => p.PaymentNo, StringComparer.Ordinal))
            {
                var paid = p.PaymentEndDate!.Value.Date;
                // Nguồn `inner join` Mst_Discount và Pmt_GuaranteeDetail: thiếu một bên thì không có dòng.
                var discount = discounts.FirstOrDefault(d => d.EffectiveDate.Date <= paid && (d.EffectiveDateEnd is null || d.EffectiveDateEnd.Value.Date >= paid));
                var grt = carGuarantees.FirstOrDefault(g => Key(g.GuaranteeNo) == Key(p.GuaranteeNo));
                if (discount is null || grt is null) continue;

                var amount = p.Amount ?? 0m;
                var penalty = isMst && isTckt ? discount.PenaltyPercentTCKT : discount.PenaltyPercent;
                var days = (grt.DateEnd?.Date - paid)?.Days;
                var value = isMst
                    ? MstDiscountValue(amount, days, grt.Term, discount.DiscountPercent, penalty, so?.SPCode)
                    : DetailDiscountValue(amount, grt.FlagDtlDiscount, paid, grt.DateEnd, DayT(p.CreatedDate), discount.DiscountPercent, penalty);
                lines.Add(new PaymentDelayLine(lines.Count + 1, p.PaymentNo, grt.GuaranteeNo, paid, amount, grt.GrtValue,
                    grt.DateStart, grt.DateEnd, days, discount.DiscountPercent, penalty, value));
            }
            result[c.Id] = new PaymentDelayInfo(ratio, debtValue, debtDate, lines);
        }
        return result;
    }
}

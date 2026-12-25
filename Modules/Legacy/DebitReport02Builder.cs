using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

public sealed record DebitReport02Filter(
    DateTime? InvoiceDateFrom = null, DateTime? InvoiceDateTo = null,
    DateTime? ApprovedDate2From = null, DateTime? ApprovedDate2To = null,
    DateTime? CreatedDateFrom = null, DateTime? CreatedDateTo = null, DateTime? CarCancelDateTo = null,
    DateTime? PaymentEndDateFrom = null, DateTime? PaymentEndDateTo = null,
    string? DealerCode = null, string? FlagTCG = null, string? FlagIsHTC = null);

public sealed record DebitReport02Invoice(
    string CarId, string DealerCode, string? DealerCodeInit, decimal? UnitPriceInit, decimal UnitPriceActual,
    string? DeliveryStatus, string? VIN, DateTime? CreatedDate, decimal TotalReceived, decimal FlagGuarantee, DateTime? InvoiceDate);

/// <summary>Dòng xe đã duyệt lệnh xuất (RptDlv) hoặc mới đặt (RptOrd). `PolicyRatio` null = chính sách chưa khai tỉ lệ.</summary>
public sealed record DebitReport02PolicyCar(
    string CarId, string DealerCode, string? DealerCodeInit, decimal? UnitPriceInit, decimal UnitPriceActual,
    string? DeliveryStatus, string? VIN, DateTime? CreatedDate, decimal TotalReceived,
    string? SOCode, string? SOType, string? AssemblyStatus,
    decimal DealerDebt_Policy, decimal DealerDebt_Policy_Remain, decimal? PolicyRatio, decimal FlagGuarantee);

public sealed record DebitReport02Result(
    List<Dealer> Dealers, List<DebitReport02Invoice> Invoices,
    List<DebitReport02PolicyCar> Deliveries, List<DebitReport02PolicyCar> Orders, List<string> MissingPolicyCodes);

/// <summary>Báo cáo công nợ 02 (FrmCongno) — port `RptDebitReport02_New20210521` (`BizHTC.Report.cs:2597`).</summary>
public static class DebitReport02Builder
{
    /// <summary>`mySql_GetClauseColumn_RatioDebtPolicy_V20_CoreCondition` (`BizHTC.Common.cs:2002`).
    /// Trả null khi rơi vào ô tỉ lệ chưa khai — SQL nguồn cũng ra NULL rồi `IsNull(...,0)`.</summary>
    public static decimal? Ratio(string? soType, string? assemblyStatus, bool carDlvDone, SalesPolicyDebtRatio? policy)
    {
        var type = (soType ?? "").Trim().ToUpperInvariant();
        var assembly = (assemblyStatus ?? "").Trim().ToUpperInvariant();
        // App lưu cả mã nguồn (P/U) lẫn tên (Plan/UnPlan) trong SalesOrder.OrderType.
        if (type is "U" or "UNPLAN") return policy?.SOU_P01 / 100m;
        if (type is "P" or "PLAN")
        {
            if (assembly == "CBU") return (carDlvDone ? policy?.SOP_P01 : policy?.SOP_P11) / 100m;
            if (assembly == "CKD") return (carDlvDone ? policy?.SOP_P02 : policy?.SOP_P12) / 100m;
        }
        return 1m;   // DefaultRatio = 100
    }

    // Cột ngày ở nguồn chỉ có ngày; app lưu cả giờ nên so theo ngày để không rớt ngày cuối.
    private static bool InRange(DateTime? d, DateTime? from, DateTime? to) =>
        (from is null || d?.Date >= from.Value.Date) && (to is null || d?.Date <= to.Value.Date);

    private static string Key(string? s) => (s ?? "").Trim().ToUpperInvariant();

    public static async Task<DebitReport02Result> BuildAsync(AppDbContext db, Guid orgId, DebitReport02Filter f)
    {
        var fTcg = (f.FlagTCG ?? "").Trim();
        var fIsHtc = (f.FlagIsHTC ?? "").Trim();
        var fDealer = Key(f.DealerCode);

        var dealers = await db.Dealers.AsNoTracking()
            .Where(d => d.OrgId == orgId && d.FlagDirect == "0" && (fTcg == "" || d.FlagTCG == fTcg)).ToListAsync();
        var dealerCodes = dealers.Select(d => d.DealerCode).ToHashSet();
        bool InScope(string? code) => code != null && dealerCodes.Contains(code);
        // Danh sách đại lý chỉ lọc ở bảng ra, KHÔNG lọc ở tập loại trừ (nguồn: zzzzWhereClause_tDealerCodeConditionList).
        bool Shown(string code) => fDealer == "" || Key(code) == fDealer;

        var cars = (await db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == orgId && c.CarId != null).ToListAsync())
            .GroupBy(c => c.CarId!).ToDictionary(g => g.Key, g => g.First());
        bool LegalOk(string carId) => fIsHtc == "" || (cars.TryGetValue(carId, out var c) && c.FlagisHTC == fIsHtc);

        // ── Xe đã xuất hóa đơn ──
        var invAll = (await db.InvoiceLines.AsNoTracking().Where(i => i.OrgId == orgId && i.CarId != null).ToListAsync())
            .Select(i => (CarId: i.CarId!, Dealer: i.InvoiceDealerCode ?? i.DealerCode ?? "", i.InvoiceDate, i.Vin))
            .Where(i => InScope(i.Dealer) && LegalOk(i.CarId)).ToList();
        var invoices = invAll.Where(i => InRange(i.InvoiceDate, f.InvoiceDateFrom, f.InvoiceDateTo) && Shown(i.Dealer))
            .DistinctBy(i => (i.CarId, i.Dealer, i.InvoiceDate)).ToList();
        // Loại trừ mọi xe đã có hóa đơn tính tới ngày cuối, kể cả hóa đơn trước ngày đầu kỳ.
        var invoiced = invAll.Where(i => InRange(i.InvoiceDate, null, f.InvoiceDateTo)).Select(i => i.CarId).ToHashSet();

        // ── Xe đã duyệt lệnh xuất (A2) nhưng chưa xuất hóa đơn ──
        var dlvAll = (await (from d in db.DeliveryOrderCars.AsNoTracking()
                             join h in db.DeliveryOrders.AsNoTracking() on d.DoId equals h.Id
                             where d.OrgId == orgId && h.OrgId == orgId && d.CarId != null && h.Approved2At != null
                                   && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F")
                             select new { d.CarId, d.Vin, h.DealerCode, h.Approved2At }).ToListAsync())
            .Where(d => InScope(d.DealerCode)).ToList();
        var deliveries = dlvAll.Where(d => InRange(d.Approved2At, f.ApprovedDate2From, f.ApprovedDate2To)
                                           && !invoiced.Contains(d.CarId!) && LegalOk(d.CarId!) && Shown(d.DealerCode))
            .DistinctBy(d => (d.CarId, d.DealerCode)).ToList();
        var delivered = dlvAll.Where(d => InRange(d.Approved2At, null, f.ApprovedDate2To)).Select(d => d.CarId!).ToHashSet();

        // ── Xe chưa hóa đơn và chưa có lệnh xuất ──
        var orders = cars.Values.Where(c => c.FlagActive == "1" && InScope(c.DealerCode)
                && InRange(c.CreatedDate, f.CreatedDateFrom, f.CreatedDateTo)
                && (c.CarCancelDate == null || (f.CarCancelDateTo != null && c.CarCancelDate.Value.Date > f.CarCancelDateTo.Value.Date))
                && !invoiced.Contains(c.CarId!) && !delivered.Contains(c.CarId!) && LegalOk(c.CarId!) && Shown(c.DealerCode!))
            .ToList();

        // ── Tiền đã nổi trên tài khoản ('F'), gồm cả khoản gắn bảo lãnh, theo ngày thanh toán ──
        var received = (await (from d in db.PmtPaymentDetails.AsNoTracking()
                               join p in db.PmtPayments.AsNoTracking() on d.PaymentNo equals p.PaymentNo
                               where d.OrgId == orgId && p.OrgId == orgId && d.CarId != null && p.PaymentStatus == "F"
                               select new { d.CarId, d.Amount, p.PaymentEndDate }).ToListAsync())
            .Where(x => InRange(x.PaymentEndDate, f.PaymentEndDateFrom, f.PaymentEndDateTo))
            .GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount ?? 0m));

        // Cờ bảo lãnh: chỉ tính bảo lãnh lập tới hết ngày cuối của kỳ hóa đơn (@strGrtCreatedDateTo).
        var guaranteed = (await (from d in db.BankGuaranteeDtls.AsNoTracking()
                                 join g in db.BankGuarantees.AsNoTracking() on d.GuaranteeId equals g.Id
                                 where d.OrgId == orgId && g.OrgId == orgId && d.CarId != null
                                       && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")
                                 select new { d.CarId, CreatedDate = g.CreatedDate ?? g.CreatedAt }).ToListAsync())
            .Where(x => InRange(x.CreatedDate, null, f.InvoiceDateTo)).Select(x => x.CarId!).ToHashSet();

        var orderMap = (await db.SalesOrders.AsNoTracking().Where(s => s.OrgId == orgId)
                .Select(s => new { s.SoCode, s.OrderType, s.SPCode }).ToListAsync())
            .GroupBy(s => s.SoCode).ToDictionary(g => g.Key, g => g.First());
        var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId)
                .Select(s => new { s.SpecCode, s.AssemblyStatus }).ToListAsync())
            .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().AssemblyStatus);
        var policies = await db.SalesPolicyDebtRatios.AsNoTracking().Where(p => p.OrgId == orgId).ToDictionaryAsync(p => p.SPCode);

        var missing = new SortedSet<string>(StringComparer.Ordinal);
        DebitReport02PolicyCar PolicyCar(string carId, string dealerCode, string? vin, bool carDlvDone)
        {
            cars.TryGetValue(carId, out var c);
            var so = orderMap.GetValueOrDefault(c?.SOCode ?? "");
            var hasSpec = specs.TryGetValue(c?.SpecCode ?? "", out var assembly);
            var policy = policies.GetValueOrDefault(Key(so?.SPCode));
            // Nhánh giao xe nguồn `inner join` đơn + spec + chính sách: thiếu một bảng là không có số phải thu.
            // Nhánh đơn hàng `left join` nên vẫn rơi vào mức mặc định 100%.
            var ratio = carDlvDone && (so is null || !hasSpec || policy is null) ? null : Ratio(so?.OrderType, assembly, carDlvDone, policy);
            if (ratio is null && so is not null && (policy is null || hasSpec))
                missing.Add(string.IsNullOrWhiteSpace(so.SPCode) ? "(đơn chưa gán chính sách)" : Key(so.SPCode));
            var price = c?.UnitPriceActual ?? 0m;
            var paid = received.GetValueOrDefault(carId);
            var debt = price * (ratio ?? 0m);
            return new DebitReport02PolicyCar(carId, dealerCode, c?.DealerCode, c?.UnitPriceInit, price, c?.DeliveryStatus,
                c?.VIN ?? vin, c?.CreatedDate, paid, c?.SOCode, so?.OrderType, assembly,
                debt, Math.Max(0m, debt - paid), ratio, guaranteed.Contains(carId) ? 1m : 0m);
        }

        var rptInvoice = invoices.Select(i =>
        {
            cars.TryGetValue(i.CarId, out var c);
            return new DebitReport02Invoice(i.CarId, i.Dealer, c?.DealerCode, c?.UnitPriceInit, c?.UnitPriceActual ?? 0m, c?.DeliveryStatus,
                c?.VIN ?? i.Vin, c?.CreatedDate, received.GetValueOrDefault(i.CarId), guaranteed.Contains(i.CarId) ? 1m : 0m, i.InvoiceDate);
        }).ToList();
        var rptDlv = deliveries.Select(d => PolicyCar(d.CarId!, d.DealerCode, d.Vin, true)).ToList();
        var rptOrd = orders.Select(c => PolicyCar(c.CarId!, c.DealerCode!, c.VIN, false)).ToList();

        return new DebitReport02Result(dealers.Where(d => Shown(d.DealerCode)).ToList(), rptInvoice, rptDlv, rptOrd, missing.ToList());
    }
}

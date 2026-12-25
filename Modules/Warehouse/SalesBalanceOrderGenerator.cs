using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Legacy;

namespace MiniHTC.Services;

/// <summary>Các khoảng ngày của một lượt báo cáo (`SalesBalanceOrder_SaveX`, `DMS40/zTemp.Report.cs:11220-11330`). Hai đầu đều tính, trừ <see cref="ContractNow"/>.</summary>
public sealed record SalesBalanceOrderPeriods(
    DateTime From, DateTime To, DateTime StockDate, DateTime LxxFrom, DateTime LxxTo,
    DateTime Sales12From, DateTime Sales12To, DateTime SalesNowFrom, DateTime SalesNowTo, DateTime SalesAgoFrom, DateTime SalesAgoTo,
    DateTime LxxActualFrom, DateTime LxxActualTo, DateTime OrderFrom,
    DateTime ContractBegin, DateTime ContractNow, DateTime ContractFrom, DateTime ContractTo, DateTime ContractOldFrom, DateTime ContractOldTo)
{
    public static SalesBalanceOrderPeriods For(bool isMonth, DateTime now)
    {
        var today = now.Date;
        var first = new DateTime(now.Year, now.Month, 1);
        var prev = first.AddMonths(-1);
        var period = isMonth ? first : today;
        var yesterday = today.AddDays(-1);
        return new(
            From: new DateTime(yesterday.Year - 1, 1, 1), To: yesterday, StockDate: period,
            LxxFrom: isMonth ? prev : first, LxxTo: isMonth ? first.AddDays(-1) : yesterday,
            Sales12From: first.AddMonths(-12), Sales12To: prev,
            SalesNowFrom: isMonth ? prev : first, SalesNowTo: isMonth ? yesterday : today,
            SalesAgoFrom: isMonth ? first.AddMonths(-2) : prev, SalesAgoTo: isMonth ? today.AddMonths(-1).AddDays(-1) : today.AddMonths(-1),
            LxxActualFrom: isMonth ? prev : first, LxxActualTo: isMonth ? first.AddDays(-1) : today,
            OrderFrom: period.AddYears(-2),
            ContractBegin: new DateTime(period.AddDays(-1).Year - 1, 1, 1), ContractNow: period,
            ContractFrom: isMonth ? prev : first, ContractTo: isMonth ? first.AddDays(-1) : today,
            ContractOldFrom: isMonth ? first.AddMonths(-2) : prev, ContractOldTo: isMonth ? prev.AddDays(-1) : today.AddMonths(-1));
    }
}

/// <summary>
/// Sinh báo cáo tổng hợp số liệu bán hàng, đặt hàng, sản xuất, tồn kho: `SalesBalanceOrder_Save/SaveX`
/// (2010.HTC `DMS40/zTemp.Report.cs:11178-13098`; câu con ở `TERP.BizHTC.SQLQuery/CommonSQLQuery.cs:1845-2428`).
/// Mỗi spec đang hoạt động một dòng. Các cột dự kiến do người dùng nhập ở bước cập nhật nên để 0.
/// </summary>
public static class SalesBalanceOrderGenerator
{
    // Nguồn chỉ cộng kế hoạch của xưởng này (CommonSQLQuery.cs:2383).
    private const string PlanShop = "XKTCL";

    // CarVinMaster gộp Car_Car và Car_VIN; Vin là Car_Car.VIN (trống khi chưa ghép).
    private sealed record Car(string Key, string Vin, string Dealer, string Model, string Spec, string RootSpec, string Color, string SoCode, string DeliveryStatus, bool Usable, DateTime? MapDate);
    private sealed record VinInfo(string Vin, string Model, string Spec, string ActualSpec, string Color, DateTime? CqStart);
    private sealed record DoLine(string DoNo, string Dealer, DateTime? Approved2, bool Confirmed, DateTime? OutDate);
    private sealed record Deal(string DealNo, string Seller, string Buyer, string Contract, bool IsInit, DateTime Created, DateTime? Delivered, string DeliveryStatus, bool HasPrevious);

    /// <summary>Lấy kế hoạch nhà máy tháng N, N+1 rồi lập báo cáo. Lỗi ở bất kỳ bước nào thì không lưu gì.</summary>
    public static async Task<(string SboNo, int Rows)> RunAsync(AppDbContext db, Guid orgId, string who, string? flagIsMonth, HttpClient http, IConfiguration cfg, DateTime now)
    {
        CheckFlag(flagIsMonth);
        var planNow = await LoadPlanAsync(http, cfg, who, now, now, 0);
        var planNext = await LoadPlanAsync(http, cfg, who, now, now.AddMonths(1), 1);
        return await GenerateAsync(db, orgId, who, flagIsMonth, planNow, planNext, now);
    }

    public static async Task<(string SboNo, int Rows)> GenerateAsync(AppDbContext db, Guid orgId, string who, string? flagIsMonth,
        IReadOnlyDictionary<string, double> planNow, IReadOnlyDictionary<string, double> planNext, DateTime now)
    {
        CheckFlag(flagIsMonth);
        var isMonth = flagIsMonth!.Trim() == "1";
        await using var tx = await db.Database.BeginTransactionAsync();
        var sboNo = await NextSboNoAsync(db, orgId, now);
        var rows = await ComputeAsync(db, orgId, sboNo, isMonth, planNow, planNext, now);
        if (rows.Count == 0) throw new Dms40SoAutoStop(400, "Chưa có spec nào đang hoạt động nên không lập được báo cáo.");

        var stamp = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "Rpt_SalesBalanceOrder" ("OrgId", "SBONo", "FlagIsMonth", "PeriodDate", "CreatedDate", "CreatedBy", "LogLUDateTime", "LogLUBy")
            VALUES ({0}, {1}, {2}, {3}, {4}, {5}, {4}, {5})
            """,
            orgId.ToString(), sboNo, isMonth ? "1" : "0", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), stamp, who);
        foreach (var r in rows) await InsertAsync(db, orgId, r, stamp, who);
        await tx.CommitAsync();
        return (sboNo, rows.Count);
    }

    private static void CheckFlag(string? flagIsMonth)
    {
        if (flagIsMonth?.Trim() is not ("0" or "1"))
            throw new Dms40SoAutoStop(400, "Loại báo cáo phải là '1' (tháng) hoặc '0' (tuần).");
    }

    /// <summary>`MMS_Rpt_MnfPlanSummary_ForMonth`: kế hoạch xuất kho thành phẩm theo spec của một tháng.</summary>
    private static async Task<Dictionary<string, double>> LoadPlanAsync(HttpClient http, IConfiguration cfg, string who, DateTime now, DateTime month, int seq)
    {
        string[] keys = ["NM_WS_URL", "NM_WS_USER", "NM_WS_PASSWORD"];
        var missing = keys.Where(k => string.IsNullOrWhiteSpace(cfg[k])).ToList();
        if (missing.Count > 0)
            throw new Dms40SoAutoStop(503, $"Chưa cấu hình kết nối nhà máy ({string.Join(", ", missing)}) — chưa tạo báo cáo.");
        try
        {
            var rows = await Dms40SupplyClient.CallAsync(http, cfg["NM_WS_URL"]!, "MMS_Rpt_MnfPlanSummary_ForMonth", "Rpt_MnfPlanSummary_ForMonth", "nhà máy",
                ("strGwFOSUserCode", cfg["NM_WS_USER"]!), ("strGwFOSPassword", cfg["NM_WS_PASSWORD"]!),
                ("strTid", $"{now.ToString("yyyyMMdd.HHmmss", CultureInfo.InvariantCulture)}.{seq}"), ("strProjectCode", "DMS"), ("strOSUserCode", who),
                ("strMonth", month.ToString("yyyy-MM", CultureInfo.InvariantCulture)));
            return SumPlan(rows);
        }
        catch (Dms40SoAutoStop ex)
        {
            throw new Dms40SoAutoStop(ex.Status, ex.Message.Replace("chưa duyệt đơn nào", "chưa tạo báo cáo"));
        }
    }

    public static Dictionary<string, double> SumPlan(IEnumerable<Dictionary<string, string>> rows)
    {
        var plan = new Dictionary<string, double>();
        foreach (var r in rows.Where(r => Up(r.GetValueOrDefault("SHOPCCCODE")) == PlanShop))
        {
            var raw = Up(r.GetValueOrDefault("QtyPlan"));
            var qty = 0d;
            if (raw != "" && !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out qty))
                throw new Dms40SoAutoStop(502, "Hệ thống nhà máy trả số lượng kế hoạch không đúng định dạng — chưa tạo báo cáo.");
            Add(plan, Up(r.GetValueOrDefault("SpecCode")), qty);
        }
        return plan;
    }

    // `SequenceGetForDMS40(SBO)`: yyMM + SBO + 3 số của bộ đếm. Tăng ngay trong SQL để hai lượt chạy cùng lúc không trùng số.
    private static async Task<string> NextSboNoAsync(AppDbContext db, Guid orgId, DateTime now)
    {
        var counter = db.SeqCounters.Where(x => x.OrgId == orgId && x.SeqTableName == "Seq_SBONo");
        if (await counter.ExecuteUpdateAsync(s => s.SetProperty(x => x.LastValue, x => x.LastValue + 1)) == 0)
        {
            db.SeqCounters.Add(new SeqCounter { OrgId = orgId, SeqTableName = "Seq_SBONo", LastValue = 1 });
            await db.SaveChangesAsync();
        }
        var seq = await counter.Select(x => x.LastValue).FirstAsync();
        return $"{now:yyMM}SBO{seq % 1000:000}";
    }

    private static async Task<List<WhSboRawDtlRow>> ComputeAsync(AppDbContext db, Guid orgId, string sboNo, bool isMonth,
        IReadOnlyDictionary<string, double> planNow, IReadOnlyDictionary<string, double> planNext, DateTime now)
    {
        var p = SalesBalanceOrderPeriods.For(isMonth, now);
        var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId && s.FlagActive == "1").Select(s => new { s.SpecCode, s.ModelCode }).ToListAsync())
            .Where(s => Up(s.SpecCode) != "").DistinctBy(s => Up(s.SpecCode)).ToList();
        if (specs.Count == 0) return [];

        var dealers = (await db.Dealers.AsNoTracking().Where(d => d.OrgId == orgId).Select(d => new { d.DealerCode, d.FlagActive, d.FlagDirect, d.BUCode }).ToListAsync())
            .GroupBy(d => Up(d.DealerCode)).ToDictionary(g => g.Key, g => g.First());
        bool ActiveDealer(string code) => dealers.TryGetValue(code, out var d) && d.FlagActive == "1";

        var (cars, vins) = await LoadCarsAsync(db, orgId);
        var carByCode = new Dictionary<string, Car>();
        foreach (var c in cars) carByCode.TryAdd(c.Key, c);
        foreach (var c in cars.Where(c => c.Vin != "")) carByCode.TryAdd(c.Vin, c);
        string CarKey(string? carId, string? vin) =>
            (carByCode.GetValueOrDefault(Up(carId)) ?? carByCode.GetValueOrDefault(Up(vin)))?.Key ?? "";

        var dos = (await (from l in db.DeliveryOrderCars.AsNoTracking()
                          join o in db.DeliveryOrders.AsNoTracking() on l.DoId equals o.Id
                          where l.OrgId == orgId && o.OrgId == orgId
                          select new { l.CarId, l.Vin, l.ConfirmStatus, l.DeliveryOutDate, o.DoNo, o.DealerCode, o.Approved2At }).ToListAsync())
            .ToLookup(x => CarKey(x.CarId, x.Vin), x => new DoLine(Up(x.DoNo), Up(x.DealerCode), x.Approved2At, x.ConfirmStatus is "A" or "F", x.DeliveryOutDate));
        var deals = (await (from x in db.DealerDealDetails.AsNoTracking()
                            join d in db.DealerDeals.AsNoTracking() on x.DealId equals d.Id
                            where x.OrgId == orgId && d.OrgId == orgId
                            select new { x.CarId, x.VIN, x.DeliveryDate, x.DeliveryStatus, x.DealNoPrevious, d.DealNo, d.DealerCode, d.DealerCodeBuyer, d.DlrContractNo, d.FlagInitDeal, d.CreatedDate }).ToListAsync())
            .ToLookup(x => CarKey(x.CarId, x.VIN), x => new Deal(Up(x.DealNo), Up(x.DealerCode), Up(x.DealerCodeBuyer), Up(x.DlrContractNo),
                x.FlagInitDeal == "1", x.CreatedDate, x.DeliveryDate, Up(x.DeliveryStatus), Up(x.DealNoPrevious) != ""));

        // ---- Bán lẻ: đại lý đang sở hữu xe giao cho khách tiêu dùng trong [From, To] (#tbl_F1..#tbl_Info4).
        var sales = new List<(string Spec, DateTime Day)>();
        foreach (var c in cars.Where(c => c.Vin != "" && dos[c.Key].Any(d => d.Confirmed && d.OutDate?.Date <= p.To)))
        {
            var own = deals[c.Key].ToList();
            var previous = own.Where(d => d.HasPrevious).ToList();
            if (previous.Count > 0 && !previous.Exists(d => d.Delivered is null || d.Delivered >= p.From)) continue;
            sales.AddRange(own.Where(s => s.Buyer == "" && InDays(s.Delivered, p.From, p.To)
                    && own.Exists(f => f.DealNo != s.DealNo && f.Buyer != "" && f.Buyer == s.Seller && dealers.ContainsKey(f.Buyer)))
                .Select(s => (c.Spec, s.Delivered!.Value.Date)));
        }
        var byMonth = sales.GroupBy(s => s.Spec).ToDictionary(g => g.Key,
            g => g.GroupBy(s => new DateTime(s.Day.Year, s.Day.Month, 1)).ToDictionary(m => m.Key, m => (double)m.Count()));
        Dictionary<string, double> SoldIn(DateTime from, DateTime to) => CountBySpec(sales.Where(s => InDays(s.Day, from, to)).Select(s => s.Spec));
        var soldNow = SoldIn(p.SalesNowFrom, p.SalesNowTo);
        var soldAgo = SoldIn(p.SalesAgoFrom, p.SalesAgoTo);

        // ---- Tồn kho HTC (#tbl_Balance) = VIN trong kho chưa thuộc đại lý + xe đã ghép VIN chưa xuất.
        var leftFactory = (await db.VinMyStatuses.AsNoTracking().Where(v => v.OrgId == orgId && v.DeliveryOutDate != null).Select(v => v.VIN).ToListAsync()).Select(Up).ToHashSet();
        // Nguồn viết cứng mốc xuất kho 2021-12-01; dùng ngày báo cáo theo đúng ghi chú "chưa xuất kho hoặc xuất trong tương lai".
        bool Shipped(Car c) => dos[c.Key].Any(d => d.Confirmed && d.OutDate?.Date <= p.StockDate);
        var minutes = (await (from c in db.TranspDlvConfirmCars.AsNoTracking()
                              join m in db.TranspDlvConfirms.AsNoTracking() on c.TranspDlvConfirmId equals m.Id
                              where c.OrgId == orgId && m.OrgId == orgId && m.FDlvMnStatus == "A" && (m.TDlvMnStatus == "A" || m.TDlvMnStatus == "P")
                                 && (m.TranspReqType == null || m.TranspReqType == "" || m.TranspReqType == "CARTRANSPORT")
                              select new { c.VIN, m.RefOrdNo, m.DeliveryOrderNo }).ToListAsync())
            .Select(x => (Up(x.VIN), Up(string.IsNullOrWhiteSpace(x.RefOrdNo) ? x.DeliveryOrderNo : x.RefOrdNo))).ToHashSet();
        bool NoMinutes(Car c) => !dos[c.Key].Any() || dos[c.Key].Any(d => !minutes.Contains((c.Vin, d.DoNo)));

        var stockHtc = new Dictionary<string, double>();
        foreach (var v in vins.Values.Where(v => v.CqStart?.Date <= p.StockDate && !leftFactory.Contains(v.Vin)))
        {
            var car = carByCode.GetValueOrDefault(v.Vin);
            if (car is not null && (Shipped(car) || (car.MapDate?.Date <= p.StockDate && dealers.GetValueOrDefault(car.Dealer)?.FlagDirect == "0"))) continue;
            Add(stockHtc, v.ActualSpec, 1);
        }
        foreach (var c in cars.Where(c => c.Usable && c.DeliveryStatus == "P" && vins.ContainsKey(c.Vin) && ActiveDealer(c.Dealer) && !Shipped(c) && NoMinutes(c)))
            Add(stockHtc, c.Spec, 1);
        var stockHtmv = CountBySpec((await db.StoragePdiVins.AsNoTracking().Where(x => x.OrgId == orgId && x.PDIStorageStatus == "P").Select(x => x.SpecCode).ToListAsync()).Select(Up));

        // ---- Tồn đại lý và BO (mySql_GetBalanceSpecInDealer).
        var orders = (await db.SalesOrders.AsNoTracking().Where(o => o.OrgId == orgId).Select(o => new { o.Id, o.SoCode, o.SORCode, o.DealerCode }).ToListAsync())
            .GroupBy(o => o.Id).ToDictionary(g => g.Key, g => g.First());
        var orderDealer = orders.Values.GroupBy(o => Up(o.SoCode)).ToDictionary(g => g.Key, g => Up(g.First().DealerCode));
        var orderLines = (await db.SalesOrderLines.AsNoTracking().Where(l => l.OrgId == orgId).Select(l => new { l.SalesOrderId, l.ModelCode, l.SpecCode, l.ColorCode, l.ApprovedDate, l.ApprovedQuantity }).ToListAsync())
            .Where(l => orders.ContainsKey(l.SalesOrderId)).ToList();
        var approvedDate = orderLines.GroupBy(l => (Up(orders[l.SalesOrderId].SoCode), Up(l.SpecCode), Up(l.ModelCode), Up(l.ColorCode))).ToDictionary(g => g.Key, g => g.First().ApprovedDate);
        var nextMonth = new DateTime(now.Year, now.Month, 1).AddMonths(1);
        var stockDealer = new Dictionary<string, double>();
        var backOrder = new Dictionary<string, double>();
        foreach (var c in cars)
        {
            var open = c.Usable && dealers.ContainsKey(c.Dealer) && NoMinutes(c);
            if (open && c.DeliveryStatus == "P" && (c.Vin != "" || approvedDate.GetValueOrDefault((c.SoCode, c.RootSpec, c.Model, c.Color)) < nextMonth)) Add(backOrder, c.Spec, 1);
            if ((open && c.DeliveryStatus == "A") || HeldByDealer(c)) Add(stockDealer, c.Spec, 1);
        }
        // Đại lý đang giữ xe: INSTOCK, ONWAY (giao dịch khởi tạo) hoặc BUYDEALER (mua ngang đã nhận) và chưa giao cho ai.
        bool HeldByDealer(Car c)
        {
            if (!dos[c.Key].Any(d => d.Confirmed && d.OutDate is not null && ActiveDealer(d.Dealer)) || !ActiveDealer(orderDealer.GetValueOrDefault(c.SoCode, ""))) return false;
            var own = deals[c.Key].ToList();
            return own.Exists(f =>
            {
                if (!ActiveDealer(f.Buyer) || !(f.IsInit || f.Delivered is not null)) return false;
                var sells = own.Where(s => s.DealNo != f.DealNo && s.Seller == f.Buyer).ToList();
                return sells.Count == 0 || sells.Exists(s => s.Delivered is null);
            });
        }

        // ---- Đơn gốc chưa xác nhận và xe đã có lệnh xuất (mySql_GetSpecOrder).
        var approvedQty = orderLines.Where(l => l.ApprovedQuantity is not null and not 0 && Up(orders[l.SalesOrderId].SORCode) != "")
            .GroupBy(l => (Up(orders[l.SalesOrderId].SORCode), Up(l.ModelCode), Up(l.SpecCode), Up(l.ColorCode))).ToDictionary(g => g.Key, g => g.Sum(l => l.ApprovedQuantity!.Value));
        var orderTo = p.To.AddDays(1);
        var orderOpen = new Dictionary<string, double>();
        foreach (var d in await (from d in db.Dms40SoRootDetails.AsNoTracking()
                                 join r in db.Dms40SoRoots.AsNoTracking() on d.SoRootId equals r.Id
                                 where d.OrgId == orgId && r.OrgId == orgId && r.Status != "F" && r.Status != "C" && r.CreatedAt >= p.OrderFrom && r.CreatedAt < orderTo
                                 select new { r.SORCode, d.ModelCode, d.SpecCode, d.ColorCode, d.RequestedQuantity }).ToListAsync())
        {
            var remain = d.RequestedQuantity - approvedQty.GetValueOrDefault((Up(d.SORCode), Up(d.ModelCode), Up(d.SpecCode), Up(d.ColorCode)));
            if (remain > 0) Add(orderOpen, Up(d.SpecCode), (double)remain);
        }
        var lxxActual = CountBySpec(cars.Where(c => c.Usable && vins.ContainsKey(c.Vin) && dos[c.Key].Any(d => d.Confirmed && InDays(d.Approved2, p.LxxActualFrom, p.LxxActualTo)
                && Up(dealers.GetValueOrDefault(d.Dealer)?.BUCode).StartsWith("HTC", StringComparison.Ordinal)))
            .Select(c => vins[c.Vin].Spec));
        var lxx = CountBySpec(cars.Where(c => vins.ContainsKey(c.Vin) && dos[c.Key].Any(d => InDays(d.OutDate, p.LxxFrom, p.LxxTo))).Select(c => c.Spec));

        var (ctrOpen, ctrNew, ctrOld) = await LoadContractsAsync(db, orgId, p, dealers.Keys.ToHashSet(), cars, vins, deals);

        // ---- Tổng hợp (#tbl_NoName).
        return specs.Select(s =>
        {
            var key = Up(s.SpecCode);
            var months = byMonth.GetValueOrDefault(key) ?? new();
            double[] Year(int year) => Enumerable.Range(1, 12).Select(m => months.GetValueOrDefault(new DateTime(year, m, 1))).ToArray();
            var yearNow = Year(p.To.Year);
            var yearAgo = Year(p.From.Year);
            var last12 = months.Where(m => m.Key >= p.Sales12From && m.Key <= p.Sales12To).Select(m => m.Value).ToList();
            var htc = stockHtc.GetValueOrDefault(key);
            var htmv = stockHtmv.GetValueOrDefault(key);
            var bo = backOrder.GetValueOrDefault(key);
            var sold = soldNow.GetValueOrDefault(key);
            var canShip = htc + htmv + planNow.GetValueOrDefault(key);
            var wholesale = canShip - bo > 0 ? bo : canShip;
            return new WhSboRawDtlRow(sboNo, s.ModelCode ?? "", s.SpecCode, yearAgo, yearNow,
                Total_VinForYearNow: yearNow.Sum(), Total_VinForYearAgo: yearAgo.Sum(),
                QtyBlance_HTC: htc, QtyBlance_HTMV: htmv, QtyBalance_DL: stockDealer.GetValueOrDefault(key),
                TonCuoiChuaGiao: ctrOpen.GetValueOrDefault(key), PHATSINHTRONGKY: ctrNew.GetValueOrDefault(key), PHATSINHCUNGKY: ctrOld.GetValueOrDefault(key),
                // Max/Min chỉ xét tháng có bán, còn bình quân luôn chia 12 (như nguồn).
                Avg_Sales12M: last12.Sum() / 12, Max_Sales12M: last12.DefaultIfEmpty().Max(), Min_Sales12M: last12.DefaultIfEmpty().Min(), Sum_Sales12M: last12.Sum(),
                Qty_BOBalance: bo, Total_SpecOrder: orderOpen.GetValueOrDefault(key), QTYPLAN_Now: planNow.GetValueOrDefault(key), QTYPLAN_Next: planNext.GetValueOrDefault(key),
                QtyLXX_HTC: lxx.GetValueOrDefault(key), Total_LXXActual: lxxActual.GetValueOrDefault(key), Total_QtyMN: sold, Total_QtyMAG: soldAgo.GetValueOrDefault(key),
                QtyForecastingAI: 0, QtySold: isMonth ? 0 : sold, QtySalesTarget: 0, QtyTargetWholesale: wholesale,
                QtyExpectedConfirm: 0, QtyExceptedPrm: 0, QtyPrmAppr: 0, QtyExceptedCP: 0,
                QtyFGInvFOut: canShip, QtyOrderDelivered: bo, QtyExceptedWholeSales: wholesale);
        }).ToList();
    }

    private static async Task<(List<Car> Cars, Dictionary<string, VinInfo> Vins)> LoadCarsAsync(AppDbContext db, Guid orgId)
    {
        var rows = (await db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == orgId)
                .Select(c => new { c.Id, c.CarId, c.VIN, c.MappedVin, c.DealerCode, c.SOCode, c.ModelCode, c.SpecCode, c.RootSpec, c.ActualSpec, c.ColorCode, c.DeliveryStatus, c.FlagActive, c.FlagEarlyCancel, c.MapVINDate, c.CQStartDate }).ToListAsync())
            .Select(c => new { Row = c, CarId = Up(c.CarId), Vin = Up(c.VIN) == Up(c.CarId) ? "" : Up(c.VIN), Mapped = Up(c.MappedVin) }).ToList();
        var mappedBy = rows.Where(r => r.Mapped != "").GroupBy(r => r.Mapped).ToDictionary(g => g.Key, g => g.First().Row.Id);
        var cars = new List<Car>();
        var vins = new Dictionary<string, VinInfo>();
        foreach (var r in rows)
        {
            var c = r.Row;
            var spec = Up(c.SpecCode);
            if (r.Vin != "") vins.TryAdd(r.Vin, new VinInfo(r.Vin, Up(c.ModelCode), spec, Up(c.ActualSpec) is { Length: > 0 } actual ? actual : spec, Up(c.ColorCode), c.CQStartDate));
            // Dòng VIN đã được xe đặt hàng khác trỏ tới thì chỉ là Car_VIN; dòng không có mã xe, đại lý, đơn cũng vậy.
            if (r.Vin != "" && mappedBy.TryGetValue(r.Vin, out var owner) && owner != c.Id) continue;
            if (r.CarId == "" && (r.Vin == "" || (Up(c.DealerCode) == "" && Up(c.SOCode) == ""))) continue;
            cars.Add(new Car(r.CarId != "" ? r.CarId : r.Vin, r.Mapped != "" ? r.Mapped : r.Vin, Up(c.DealerCode), Up(c.ModelCode), spec,
                Up(c.RootSpec) is { Length: > 0 } root ? root : spec, Up(c.ColorCode), Up(c.SOCode), Up(c.DeliveryStatus),
                (c.FlagActive ?? "1") == "1" && (c.FlagEarlyCancel ?? "0") == "0", c.MapVINDate));
        }
        return (cars.DistinctBy(c => c.Key).ToList(), vins);
    }

    /// <summary>Hợp đồng bán lẻ (`mySql_GetDlrContract`): chưa giao trước kỳ, ký mới trong kỳ, ký mới cùng kỳ trước.</summary>
    private static async Task<(Dictionary<string, double> Open, Dictionary<string, double> New, Dictionary<string, double> Old)> LoadContractsAsync(
        AppDbContext db, Guid orgId, SalesBalanceOrderPeriods p, HashSet<string> dealers, List<Car> cars, Dictionary<string, VinInfo> vins, ILookup<string, Deal> deals)
    {
        var contracts = (await db.DlrContracts.AsNoTracking().Where(c => c.OrgId == orgId && c.CreatedDate >= p.ContractBegin && (c.DealerCodeBuyer == null || c.DealerCodeBuyer == ""))
                .Select(c => new { c.Id, c.DlrContractNo, c.DealerCode, c.CreatedDate }).ToListAsync())
            .Where(c => dealers.Contains(Up(c.DealerCode))).DistinctBy(c => Up(c.DlrContractNo)).ToList();
        var byId = contracts.ToDictionary(c => c.Id);
        var byNo = contracts.ToDictionary(c => Up(c.DlrContractNo));

        var delivered = new Dictionary<(string No, string Spec, string Model, string Color), double>();
        foreach (var c in cars)
        {
            if (!vins.TryGetValue(c.Vin, out var v)) continue;
            foreach (var d in deals[c.Key].Where(d => d.Buyer == "" && d.Created >= p.ContractBegin && d.DeliveryStatus == "A" && d.Delivered?.Date < p.ContractNow))
                if (byNo.TryGetValue(d.Contract, out var ctr) && Up(ctr.DealerCode) == d.Seller)
                    Add(delivered, (d.Contract, v.ActualSpec, v.Model, v.Color), 1);
        }
        var cancelled = new Dictionary<(string No, string Spec, string Model, string Color), double>();
        foreach (var x in await (from d in db.DlrContractCancelDtls.AsNoTracking()
                                 join h in db.DlrContractCancels.AsNoTracking() on d.ContractCNo equals h.ContractCNo
                                 where d.OrgId == orgId && h.OrgId == orgId && h.ContractCancelStatus == "A" && h.CreatedDate >= p.ContractBegin && h.CreatedDate < p.ContractNow
                                 select new { d.DlrContractNo, d.SpecCode, d.ModelCode, d.ColorCode, d.Qty }).ToListAsync())
            Add(cancelled, (Up(x.DlrContractNo), Up(x.SpecCode), Up(x.ModelCode), Up(x.ColorCode)), (double)(x.Qty ?? 0));

        Dictionary<string, double> open = new(), fresh = new(), old = new();
        var lines = (await db.DlrContractDetails.AsNoTracking().Where(d => d.OrgId == orgId).Select(d => new { d.ContractId, d.DlrContractNo, d.SpecCode, d.ModelCode, d.ColorCode, d.Qty }).ToListAsync())
            .Select(d => new { Line = d, Contract = byNo.GetValueOrDefault(Up(d.DlrContractNo)) ?? byId.GetValueOrDefault(d.ContractId) })
            .Where(x => x.Contract is not null)
            .GroupBy(x => (No: Up(x.Contract!.DlrContractNo), Spec: Up(x.Line.SpecCode), Model: Up(x.Line.ModelCode), Color: Up(x.Line.ColorCode)));
        foreach (var g in lines)
        {
            double qty = g.Sum(x => x.Line.Qty);
            var created = g.First().Contract!.CreatedDate;
            var remain = qty - cancelled.GetValueOrDefault(g.Key) - delivered.GetValueOrDefault(g.Key);
            if (created < p.ContractNow && remain > 0) Add(open, g.Key.Spec, remain);
            if (InDays(created, p.ContractFrom, p.ContractTo)) Add(fresh, g.Key.Spec, qty);
            if (InDays(created, p.ContractOldFrom, p.ContractOldTo)) Add(old, g.Key.Spec, qty);
        }
        return (open, fresh, old);
    }

    private static async Task InsertAsync(AppDbContext db, Guid orgId, WhSboRawDtlRow r, string stamp, string who)
    {
        var values = new List<(string Column, object Value)> { ("OrgId", orgId.ToString()), ("SBONo", r.SBONo), ("ModelCode", r.ModelCode), ("SpecCode", r.SpecCode) };
        for (var i = 0; i < 12; i++) { values.Add(($"YAG_T{i + 1:00}", r.YAG[i])); values.Add(($"YN_T{i + 1:00}", r.YN[i])); }
        values.AddRange(
        [
            ("Total_VinForYearNow", r.Total_VinForYearNow), ("Total_VinForYearAgo", r.Total_VinForYearAgo),
            ("QtyBlance_HTC", r.QtyBlance_HTC), ("QtyBlance_HTMV", r.QtyBlance_HTMV), ("QtyBalance_DL", r.QtyBalance_DL),
            ("TonCuoiChuaGiao", r.TonCuoiChuaGiao), ("PHATSINHTRONGKY", r.PHATSINHTRONGKY), ("PHATSINHCUNGKY", r.PHATSINHCUNGKY),
            ("Avg_Sales12M", r.Avg_Sales12M), ("Max_Sales12M", r.Max_Sales12M), ("Min_Sales12M", r.Min_Sales12M), ("Sum_Sales12M", r.Sum_Sales12M),
            ("Qty_BOBalance", r.Qty_BOBalance), ("Total_SpecOrder", r.Total_SpecOrder), ("QTYPLAN_Now", r.QTYPLAN_Now), ("QTYPLAN_Next", r.QTYPLAN_Next),
            ("QtyLXX_HTC", r.QtyLXX_HTC), ("Total_LXXActual", r.Total_LXXActual), ("Total_QtyMN", r.Total_QtyMN), ("Total_QtyMAG", r.Total_QtyMAG),
            ("QtySold", r.QtySold), ("QtyTargetWholesale", r.QtyTargetWholesale), ("QtyFGInvFOut", r.QtyFGInvFOut),
            ("QtyOrderDelivered", r.QtyOrderDelivered), ("QtyExceptedWholeSales", r.QtyExceptedWholeSales), ("LogLUDateTime", stamp), ("LogLUBy", who),
        ]);
        var columns = string.Join(", ", values.Select(v => $"\"{v.Column}\""));
        var slots = string.Join(", ", values.Select((_, i) => $"{{{i}}}"));
        var sql = "INSERT INTO \"Rpt_SalesBalanceOrderDtl\" (" + columns + ") VALUES (" + slots + ")";
        await db.Database.ExecuteSqlRawAsync(sql, values.Select(v => v.Value).ToArray());
    }

    private static Dictionary<string, double> CountBySpec(IEnumerable<string> specs) => specs.GroupBy(s => s).ToDictionary(g => g.Key, g => (double)g.Count());

    private static void Add<TKey>(Dictionary<TKey, double> totals, TKey key, double qty) where TKey : notnull => totals[key] = totals.GetValueOrDefault(key) + qty;

    private static bool InDays(DateTime? d, DateTime from, DateTime to) => d?.Date >= from && d?.Date <= to;

    private static string Up(string? s) => (s ?? "").Trim().ToUpperInvariant();
}

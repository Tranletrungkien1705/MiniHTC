using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Services;

/// <summary>Hai cột tồn của báo cáo gợi ý đặt hàng, khoá (đại lý, model, spec, màu ngoại thất).</summary>
public sealed record OrderSuggestionStock(
    Dictionary<(string Dealer, string Model, string Spec, string Color), int> RetailContractBacklog,
    Dictionary<(string Dealer, string Model, string Spec, string Color), int> OpeningStockAndBackOrder,
    Dictionary<(string Model, string Color), string> ColorExt)
{
    /// <summary>`Mst_CarColor.ColorExtCode` của cặp (model, màu); rỗng khi danh mục chưa có.</summary>
    public string ColorExtOf(string? model, string? color) =>
        ColorExt.GetValueOrDefault((OrderSuggestionStockCalc.Up(model), OrderSuggestionStockCalc.Up(color)), "");
}

/// <summary>
/// Tính `Qty_HDBL` và `Qty_TKBODauKy` cho `Rpt_GoiYDatHangX` (`DMS40/zTemp.Report.cs:8547`) —
/// port `mySql_Rpt_GoiYDatHangX_GetDataTonHDBL` (`RptSQLQuery.cs:12546`) và `..._GetDataTKBO` (`RptSQLQuery.cs:13080`).
/// </summary>
public static class OrderSuggestionStockCalc
{
    private static readonly DateTime DateMax = new(2100, 1, 1);   // TConst.DateTimeSpecial.DateMax

    private sealed record CarRow(long Id, string? CarId, string? Vin, string? MappedVin, string? SoCode, string? DealerCode,
        string? ModelCode, string? SpecCode, string? RootSpec, string? ActualSpec, string? ColorCode, string? DeliveryStatus, string? FlagActive);

    private sealed record DealRow(string DealNo, string DealerCode, string? DealerCodeBuyer, string? DlrContractNo, string? FlagInitDeal,
        DateTime CreatedDate, string? CarId, string? Vin, DateTime? DeliveryDate, string? DeliveryStatus);

    public static async Task<OrderSuggestionStock> LoadAsync(AppDbContext db, Guid orgId, IReadOnlyCollection<string> dealerCodes, DateTime now)
    {
        var scope = dealerCodes.Select(Up).ToHashSet();
        var colorExt = (await db.MstCarColors.AsNoTracking().Where(x => x.OrgId == orgId)
                .Select(x => new { x.ModelCode, x.ColorCode, x.ColorExtCode }).ToListAsync())
            .GroupBy(x => (Up(x.ModelCode), Up(x.ColorCode)))
            .ToDictionary(g => g.Key, g => (g.First().ColorExtCode ?? "").Trim());
        var cars = new CarIndex(await db.CarVinMasters.AsNoTracking().Where(x => x.OrgId == orgId)
            .Select(x => new CarRow(x.Id, x.CarId, x.VIN, x.MappedVin, x.SOCode, x.DealerCode, x.ModelCode, x.SpecCode, x.RootSpec,
                x.ActualSpec, x.ColorCode, x.DeliveryStatus, x.FlagActive)).ToListAsync());
        var deals = await (from d in db.DealerDealDetails.AsNoTracking()
                           join h in db.DealerDeals.AsNoTracking() on d.DealId equals h.Id
                           where d.OrgId == orgId && h.OrgId == orgId
                           select new DealRow(h.DealNo, h.DealerCode, h.DealerCodeBuyer, h.DlrContractNo, h.FlagInitDeal,
                               h.CreatedDate, d.CarId, d.VIN, d.DeliveryDate, d.DeliveryStatus)).ToListAsync();

        return new OrderSuggestionStock(
            await RetailContractBacklogAsync(db, orgId, scope, colorExt, cars, deals, now),
            await OpeningStockAndBackOrderAsync(db, orgId, scope, colorExt, cars, deals, now),
            colorExt);
    }

    /// <summary>
    /// Tồn HĐ bán lẻ = SL hợp đồng − xe đã giao − SL hủy đã duyệt, chỉ giữ dòng còn &gt; 0.
    /// Kỳ báo cáo là 01/01 năm trước đến hôm nay, trùng với mốc gốc của nguồn nên "tồn đầu chưa giao" luôn bằng 0.
    /// </summary>
    private static async Task<Dictionary<(string, string, string, string), int>> RetailContractBacklogAsync(
        AppDbContext db, Guid orgId, HashSet<string> scope, Dictionary<(string, string), string> colorExt, CarIndex cars, List<DealRow> deals, DateTime now)
    {
        var begin = new DateTime(now.Year - 1, 1, 1);
        var tomorrow = now.Date.AddDays(1);

        // Không lọc trạng thái hợp đồng: nguồn chỉ loại hợp đồng bán ngang (DealerCodeBuyer có giá trị).
        var contracts = (await db.DlrContracts.AsNoTracking().Where(x => x.OrgId == orgId && x.CreatedDate >= begin)
                .Select(x => new { x.Id, x.DlrContractNo, x.DealerCode, x.DealerCodeBuyer }).ToListAsync())
            .Where(x => string.IsNullOrWhiteSpace(x.DealerCodeBuyer) && scope.Contains(Up(x.DealerCode))).ToList();
        var byNo = contracts.GroupBy(x => Up(x.DlrContractNo)).ToDictionary(g => g.Key, g => g.First());
        var byId = contracts.ToDictionary(x => x.Id);
        var ids = byId.Keys.ToList();
        var nos = contracts.Select(x => x.DlrContractNo).Distinct().ToList();
        var details = await db.DlrContractDetails.AsNoTracking()
            .Where(x => x.OrgId == orgId && (ids.Contains(x.ContractId) || (x.DlrContractNo != null && nos.Contains(x.DlrContractNo))))
            .Select(x => new { x.ContractId, x.DlrContractNo, x.ModelCode, x.SpecCode, x.ColorCode, x.Qty }).ToListAsync();

        var delivered = new Dictionary<(string, string, string, string), int>();
        foreach (var d in deals)
        {
            if (!string.IsNullOrWhiteSpace(d.DealerCodeBuyer) || d.CreatedDate < begin || d.DeliveryStatus != "A"
                || d.DeliveryDate < begin || d.DeliveryDate >= tomorrow || d.DeliveryDate == null) continue;
            if (!byNo.TryGetValue(Up(d.DlrContractNo), out var c) || Up(c.DealerCode) != Up(d.DealerCode)) continue;
            if (cars.Find(d.CarId, d.Vin) is not { } car) continue;
            var vin = cars.VinOf(car);
            var key = (Up(d.DlrContractNo), Up(vin.ModelCode), Up(SpecOf(vin)), Up(vin.ColorCode));
            delivered[key] = delivered.GetValueOrDefault(key) + 1;
        }

        var cancelled = (await (from d in db.DlrContractCancelDtls.AsNoTracking()
                                join h in db.DlrContractCancels.AsNoTracking() on d.ContractCNo equals h.ContractCNo
                                where d.OrgId == orgId && h.OrgId == orgId && h.ContractCancelStatus == "A"
                                      && h.CreatedDate >= begin && h.CreatedDate < tomorrow
                                select new { d.DlrContractNo, d.ModelCode, d.SpecCode, d.ColorCode, d.Qty }).ToListAsync())
            .GroupBy(x => (Up(x.DlrContractNo), Up(x.ModelCode), Up(x.SpecCode), Up(x.ColorCode)))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Qty ?? 0m));

        var result = new Dictionary<(string, string, string, string), int>();
        var lines = details
            .Select(x => new { Line = x, Contract = byNo.GetValueOrDefault(Up(x.DlrContractNo)) ?? byId.GetValueOrDefault(x.ContractId) })
            .Where(x => x.Contract != null)
            .GroupBy(x => (Up(x.Contract!.DlrContractNo), Up(x.Line.ModelCode), Up(x.Line.SpecCode), Up(x.Line.ColorCode)));
        foreach (var g in lines)
        {
            // Nguồn inner join Mst_CarColor: màu không có trong danh mục thì không tính.
            if (!colorExt.TryGetValue((g.Key.Item2, g.Key.Item4), out var ext)) continue;
            var left = g.Sum(x => x.Line.Qty) - delivered.GetValueOrDefault(g.Key) - cancelled.GetValueOrDefault(g.Key);
            if (left <= 0) continue;
            var first = g.First();
            var key = (first.Contract!.DealerCode.Trim(), first.Line.ModelCode.Trim(), (first.Line.SpecCode ?? "").Trim(), ext);
            result[key] = result.GetValueOrDefault(key) + (int)left;
        }
        return result;
    }

    /// <summary>
    /// Tồn đầu kỳ = back-order (kể cả xe chưa map VIN) + xe tại kho đại lý / đang trên đường / mua ngang còn tồn.
    /// Tuổi cam kết cọc (`DutyDays`) ở nguồn chỉ dùng phân nhóm hiển thị, không tham gia lọc hay đếm.
    /// </summary>
    private static async Task<Dictionary<(string, string, string, string), int>> OpeningStockAndBackOrderAsync(
        AppDbContext db, Guid orgId, HashSet<string> scope, Dictionary<(string, string), string> colorExt, CarIndex cars, List<DealRow> deals, DateTime now)
    {
        var tomorrow = now.Date.AddDays(1);
        var activeDealers = (await db.Dealers.AsNoTracking().Where(x => x.OrgId == orgId && x.FlagActive == "1")
            .Select(x => x.DealerCode).ToListAsync()).Select(Up).ToHashSet();

        var orderLines = (await (from l in db.SalesOrderLines.AsNoTracking()
                                 join o in db.SalesOrders.AsNoTracking() on l.SalesOrderId equals o.Id
                                 where l.OrgId == orgId && o.OrgId == orgId
                                 select new { o.SoCode, o.DealerCode, l.ModelCode, l.SpecCode, l.ColorCode, l.ApprovedDate }).ToListAsync())
            .ToLookup(x => (Up(x.SoCode), Up(x.ModelCode), Up(x.SpecCode), Up(x.ColorCode)));
        (string, string, string, string) OrderKey(CarRow c) =>
            (Up(c.SoCode), Up(c.ModelCode), Up(string.IsNullOrWhiteSpace(c.RootSpec) ? c.SpecCode : c.RootSpec), Up(c.ColorCode));
        string Ext(CarRow c) => colorExt.GetValueOrDefault((Up(c.ModelCode), Up(c.ColorCode)), "");

        var minutes = (await (from c in db.TranspDlvConfirmCars.AsNoTracking()
                              join h in db.TranspDlvConfirms.AsNoTracking() on c.TranspDlvConfirmId equals h.Id
                              where c.OrgId == orgId && h.OrgId == orgId && h.TranspReqType == "CARTRANSPORT"
                                    && h.FDlvMnStatus == "A" && (h.TDlvMnStatus == "A" || h.TDlvMnStatus == "P")
                              select new { c.VIN, h.RefOrdNo }).ToListAsync())
            .Where(x => !string.IsNullOrWhiteSpace(x.RefOrdNo)).Select(x => (Up(x.VIN), Up(x.RefOrdNo))).ToHashSet();
        var deliveryLines = await (from d in db.DeliveryOrderCars.AsNoTracking()
                                   join h in db.DeliveryOrders.AsNoTracking() on d.DoId equals h.Id
                                   where d.OrgId == orgId && h.OrgId == orgId
                                   select new { d.CarId, d.Vin, d.ConfirmStatus, d.DeliveryOutDate, h.DoNo, h.DealerCode }).ToListAsync();

        var leftHtc = new HashSet<long>();       // đã xuất kho hoặc đã có biên bản giao ⇒ không còn là back-order
        var atDealer = new Dictionary<long, CarRow>();   // #tbl_F1
        foreach (var d in deliveryLines)
        {
            if (cars.Find(d.CarId, d.Vin) is not { } car) continue;
            if (minutes.Contains((Up(VinNoOf(car)), Up(d.DoNo)))) leftHtc.Add(car.Id);
            if (d.ConfirmStatus is not ("A" or "F") || d.DeliveryOutDate == null) continue;
            if (d.DeliveryOutDate < tomorrow) leftHtc.Add(car.Id);
            if (d.DeliveryOutDate <= DateMax && activeDealers.Contains(Up(d.DealerCode))) atDealer[car.Id] = car;
        }

        // UNION của nguồn: mỗi (đại lý, xe, model, spec, màu, trạng thái) đếm một lần.
        var found = new HashSet<(string Dealer, string Model, string Spec, string Color, long CarId, string Status)>();

        // Phần 1: back-order. CarVinMaster gộp Car_Car với Car_VIN, chỉ dòng có mã đơn hàng mới là Car_Car.
        var thisMonth = new DateTime(now.Year, now.Month, 1);
        foreach (var c in cars.All)
        {
            if (string.IsNullOrWhiteSpace(c.CarId) || string.IsNullOrWhiteSpace(c.SoCode) || (c.FlagActive ?? "1") != "1"
                || leftHtc.Contains(c.Id) || !scope.Contains(Up(c.DealerCode))) continue;
            IEnumerable<string> statuses =
                c.DeliveryStatus == "A" ? new[] { "BOChuaXuatKho" }
                : c.DeliveryStatus != "P" ? Array.Empty<string>()
                : HasVin(c) ? new[] { "BODangMapVIN" }
                : orderLines[OrderKey(c)].Where(l => l.ApprovedDate != null).Select(l =>
                    l.ApprovedDate < thisMonth ? "BOKhongVINQuaKhu"
                    : l.ApprovedDate < thisMonth.AddMonths(1) ? "BOKhongVINHienTai" : "BOKhongVINTuongLai");
            foreach (var status in statuses)
                found.Add((c.DealerCode!.Trim(), (c.ModelCode ?? "").Trim(), (c.SpecCode ?? "").Trim(), Ext(c), c.Id, status));
        }

        // Phần 2: xe đã xuất khỏi HTC, xét từng giao dịch MUA của đại lý và giao dịch bán tiếp theo của chính đại lý đó.
        var dealsByCar = deals.Select(d => (Car: cars.Find(d.CarId, d.Vin), Deal: d)).Where(x => x.Car != null)
            .ToLookup(x => x.Car!.Id, x => x.Deal);
        foreach (var car in atDealer.Values)
        {
            if (VinNoOf(car).Length == 0 || !orderLines[OrderKey(car)].Any(l => activeDealers.Contains(Up(l.DealerCode)))) continue;
            var vin = cars.VinOf(car);
            foreach (var buy in dealsByCar[car.Id])
            {
                var owner = Up(buy.DealerCodeBuyer);
                if (!activeDealers.Contains(owner) || !scope.Contains(owner)) continue;
                var sells = dealsByCar[car.Id].Where(s => s.DealNo != buy.DealNo && Up(s.DealerCode) == owner).ToList();
                if (sells.Count > 0 && !sells.Any(s => s.DeliveryDate == null || s.DeliveryDate > DateMax)) continue;   // đã bán
                var stockIn = buy.DeliveryDate != null && buy.DeliveryDate <= DateMax;
                var status = (buy.FlagInitDeal, stockIn) switch
                {
                    ("1", true) => "INSTOCK",
                    ("1", false) => "ONWAY",
                    ("0", true) => "BUYDEALER",
                    _ => null
                };
                if (status != null)
                    found.Add((buy.DealerCodeBuyer!.Trim(), (vin.ModelCode ?? "").Trim(), (SpecOf(vin) ?? "").Trim(), Ext(car), car.Id, status));
            }
        }

        return found.GroupBy(x => (x.Dealer, x.Model, x.Spec, x.Color)).ToDictionary(g => g.Key, g => g.Count());
    }

    internal static string Up(string? s) => (s ?? "").Trim().ToUpperInvariant();

    private static string? SpecOf(CarRow vin) => string.IsNullOrWhiteSpace(vin.ActualSpec) ? vin.SpecCode : vin.ActualSpec;

    private static string VinNoOf(CarRow c) => (string.IsNullOrWhiteSpace(c.MappedVin) ? c.Vin ?? "" : c.MappedVin).Trim();

    // Xe chưa map có VIN rỗng hoặc VIN bằng chính CarId (cùng quy ước với MapVinAutoRunner).
    private static bool HasVin(CarRow c) =>
        !string.IsNullOrWhiteSpace(c.MappedVin) || (!string.IsNullOrWhiteSpace(c.Vin) && Up(c.Vin) != Up(c.CarId));

    /// <summary>Tra xe theo CarId hoặc VIN; VIN đã map trả về dòng xe của đơn hàng chứ không phải dòng VIN kho.</summary>
    private sealed class CarIndex
    {
        private readonly Dictionary<string, CarRow> _byCarId = new(), _carByVin = new(), _vinRows = new();
        public List<CarRow> All { get; }

        public CarIndex(List<CarRow> rows)
        {
            All = rows;
            foreach (var c in rows.Where(c => !string.IsNullOrWhiteSpace(c.CarId))) _byCarId.TryAdd(Up(c.CarId), c);
            foreach (var c in rows.Where(c => !string.IsNullOrWhiteSpace(c.MappedVin))) _carByVin.TryAdd(Up(c.MappedVin), c);
            foreach (var c in rows.Where(c => !string.IsNullOrWhiteSpace(c.Vin)))
            {
                _carByVin.TryAdd(Up(c.Vin), c);
                _vinRows.TryAdd(Up(c.Vin), c);
            }
        }

        public CarRow? Find(string? carId, string? vin) =>
            _byCarId.GetValueOrDefault(Up(carId)) ?? _carByVin.GetValueOrDefault(Up(carId)) ?? _carByVin.GetValueOrDefault(Up(vin));

        public CarRow VinOf(CarRow car) => _vinRows.GetValueOrDefault(Up(car.MappedVin)) ?? car;
    }
}

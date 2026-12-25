using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

public sealed record OrderPlanHtmvResult(int Status, string? Error, string OrderPlanNo, DateTime PeriodDate, int Specs);

/// <summary>
/// Tự sinh kế hoạch đặt hàng HTMV, chốt số đến hết ngày hôm trước — port `Ord_OrderPlan_HTMV_Create`
/// (2010.HTC `DMS40/zTemp.0.30.Order.cs:9460`). Địa chỉ, tài khoản nhà máy đọc từ cấu hình NM_WS_*.
/// App gộp `Car_Car` và `Car_VIN` vào <see cref="CarVinMaster"/>: dòng có SOCode hoặc MappedVin là `Car_Car`, dòng có số VIN thật là `Car_VIN`.
/// </summary>
public static class OrderPlanHtmvGenerator
{
    private const string Ckd = "CKD";
    private static readonly DateTime DateMax = new(2100, 1, 1);   // TConst.DateTimeSpecial.DateMax

    private sealed record MnfRow(string OrderNo, string Model, string Spec, string Color, decimal QtyAppr);
    private sealed record DoRow(long RowId, string DoNo, string DealerCode, bool Confirmed, DateTime? OutDate);
    private sealed record DealRow(string DealNo, string Source, string Owner, string? FlagInit, DateTime? DeliveryDate);

    public static async Task<OrderPlanHtmvResult> RunAsync(AppDbContext db, Guid orgId, string who, string flagIsMonth, HttpClient http, IConfiguration cfg, DateTime? at = null)
    {
        var now = at ?? DateTime.Now;
        var period = now.Date.AddDays(-1);
        try
        {
            var factory = await LoadFactoryAsync(http, cfg, now);
            var no = "ORP" + now.ToString("yyMMddHHmmssfff", CultureInfo.InvariantCulture);
            var lines = await BuildLinesAsync(db, orgId, now, factory);
            foreach (var l in lines) { l.OrgId = orgId; l.OrderPlanNo = no; l.LogLUDateTime = now; l.LogLUBy = who; }
            // Nguồn vẫn ghi bảng đầu khi không có dòng nào; ba cột kế hoạch/đơn thực/nhà máy duyệt để 0 chờ nhập ở màn chi tiết.
            db.OrdOrderPlanHtmvs.Add(new OrdOrderPlanHtmv
            {
                OrgId = orgId, OrderPlanNo = no, PeriodDate = period, FlagIsMonth = flagIsMonth,
                CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who
            });
            db.OrdOrderPlanHtmvDetails.AddRange(lines);
            await db.SaveChangesAsync();   // một lần ghi: bảng đầu và chi tiết cùng thành công hoặc cùng hủy
            return new(200, null, no, period, lines.Count);
        }
        catch (Dms40SoAutoStop ex)
        {
            return new(ex.Status, ex.Message.Replace("chưa duyệt đơn nào", "chưa tạo kế hoạch"), "", period, 0);
        }
    }

    /// <summary>Đơn nhà máy duyệt trong 2 năm gần nhất, đến 23:59:59 hôm trước (`MMS_Rpt_Statistic_MnfPlOrder`).</summary>
    private static async Task<List<MnfRow>> LoadFactoryAsync(HttpClient http, IConfiguration cfg, DateTime now)
    {
        string[] keys = ["NM_WS_URL", "NM_WS_USER", "NM_WS_PASSWORD"];
        var missing = keys.Where(k => string.IsNullOrWhiteSpace(cfg[k])).ToList();
        if (missing.Count > 0)
            throw new Dms40SoAutoStop(503, $"Chưa cấu hình kết nối nhà máy ({string.Join(", ", missing)}) — chưa tạo kế hoạch.");

        string Text(DateTime d, string format) => d.ToString(format, CultureInfo.InvariantCulture);
        // Các tham số lọc khác nguồn truyền null nên không có trong gói SOAP.
        var rows = await Dms40SupplyClient.CallAsync(http, cfg["NM_WS_URL"]!, "MMS_Rpt_Statistic_MnfPlOrder", "MMS_Rpt_Statistic_MnfPlOrder", "nhà máy",
            ("strGwFOSUserCode", cfg["NM_WS_USER"]!), ("strGwFOSPassword", cfg["NM_WS_PASSWORD"]!),
            ("strTid", Text(now, "yyyyMMdd.HHmmss") + ".0"), ("strProjectCode", "SALES"), ("strOSUserCode", "JobDuBaoDatHangHTMV"),
            ("strApprDTimeFrom", Text(now.Date.AddYears(-2), "yyyy-MM-dd 00:00:00")),
            ("strApprDTimeTo", Text(now.Date.AddDays(-1), "yyyy-MM-dd 23:59:59")));
        return rows.Select(r =>
        {
            string Col(string name) => Up(r.GetValueOrDefault(name));
            var qty = 0m;
            if (Col("QtyApprMonthN0") != "" && !decimal.TryParse(Col("QtyApprMonthN0"), NumberStyles.Float, CultureInfo.InvariantCulture, out qty))
                throw new Dms40SoAutoStop(502, "Hệ thống nhà máy trả số lượng duyệt không đúng định dạng — chưa tạo kế hoạch.");
            return new MnfRow(Col("OrderNo"), Col("ModelCode"), Col("SpecCode"), Col("ColorCode"), qty);
        }).ToList();
    }

    private static async Task<List<OrdOrderPlanHtmvDetail>> BuildLinesAsync(AppDbContext db, Guid orgId, DateTime now, List<MnfRow> factory)
    {
        var today = now.Date;   // nguồn so "<= hôm trước", tức là "< hôm nay"
        var lines = new Dictionary<(string Model, string Spec), OrdOrderPlanHtmvDetail>();
        void Add(string model, string spec, Action<OrdOrderPlanHtmvDetail> set)
        {
            if (spec == "") return;
            if (!lines.TryGetValue((model, spec), out var line)) lines[(model, spec)] = line = new OrdOrderPlanHtmvDetail { ModelCode = model, SpecCode = spec };
            set(line);
        }

        var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId).Select(s => new { s.ModelCode, s.SpecCode, s.AssemblyStatus }).ToListAsync())
            .GroupBy(s => (Up(s.ModelCode), Up(s.SpecCode))).ToDictionary(g => g.Key, g => Up(g.First().AssemblyStatus));
        bool IsCkd(string model, string spec) => specs.GetValueOrDefault((model, spec)) == Ckd;
        var dealers = (await db.Dealers.AsNoTracking().Where(d => d.OrgId == orgId).Select(d => new { d.DealerCode, d.FlagActive, d.FlagDirect }).ToListAsync())
            .GroupBy(d => Up(d.DealerCode)).ToDictionary(g => g.Key, g => g.First());
        bool DealerActive(string? code) => dealers.GetValueOrDefault(Up(code))?.FlagActive == "1";

        var rows = await db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == orgId).ToListAsync();
        var orders = rows.Where(c => Up(c.SOCode) != "" || Up(c.MappedVin) != "").ToList();
        var orderIds = orders.Select(o => o.Id).ToHashSet();
        var orderByVin = orders.Where(o => MappedVin(o) != "").GroupBy(MappedVin).ToDictionary(g => g.Key, g => g.First());
        var vins = rows.Where(c => Up(c.VIN) != "" && (!orderIds.Contains(c.Id) || MappedVin(c) == Up(c.VIN)))
            .GroupBy(c => Up(c.VIN)).ToDictionary(g => g.Key, g => g.First());

        // Chứng từ của app ghi CarId, dữ liệu cũ ghi VIN: tra được bằng cả hai, ưu tiên dòng xe của đơn.
        var rowByKey = new Dictionary<string, long>();
        foreach (var o in orders) if (Up(o.CarId) != "") rowByKey.TryAdd(Up(o.CarId), o.Id);
        foreach (var (vin, o) in orderByVin) rowByKey.TryAdd(vin, o.Id);
        foreach (var (vin, v) in vins)
        {
            rowByKey.TryAdd(vin, v.Id);
            if (Up(v.CarId) != "") rowByKey.TryAdd(Up(v.CarId), v.Id);
        }
        long RowId(string? carId, string? vin) => rowByKey.TryGetValue(Up(carId), out var id) || rowByKey.TryGetValue(Up(vin), out id) ? id : 0;

        var deliveries = (await (from c in db.DeliveryOrderCars.AsNoTracking()
                                 join h in db.DeliveryOrders.AsNoTracking() on c.DoId equals h.Id
                                 where c.OrgId == orgId && h.OrgId == orgId
                                 select new { c.CarId, c.Vin, h.DoNo, h.DealerCode, c.ConfirmStatus, c.DeliveryOutDate }).ToListAsync())
            .Select(x => new DoRow(RowId(x.CarId, x.Vin), Up(x.DoNo), Up(x.DealerCode), x.ConfirmStatus is "A" or "F", x.DeliveryOutDate)).ToList();
        var doByCar = deliveries.ToLookup(x => x.RowId);
        var delivered = deliveries.Where(x => x.Confirmed && x.OutDate < today).Select(x => x.RowId).ToHashSet();

        var approvedLines = (await (from l in db.SalesOrderLines.AsNoTracking()
                                    join h in db.SalesOrders.AsNoTracking() on l.SalesOrderId equals h.Id
                                    where l.OrgId == orgId && h.OrgId == orgId
                                    select new { h.SoCode, h.DealerCode, l.ModelCode, l.SpecCode, l.ColorCode, l.ApprovedDate }).ToListAsync())
            .ToLookup(x => (Up(x.SoCode), Up(x.ModelCode), Up(x.SpecCode), Up(x.ColorCode)));
        (string, string, string, string) SoKey(CarVinMaster c) => (Up(c.SOCode), Up(c.ModelCode), First(c.RootSpec, c.SpecCode), Up(c.ColorCode));

        // 1. Xe chưa xuất kho: chưa có VIN là BO đã xác nhận (chỉ CKD); đã có VIN hoặc đã có lệnh xuất tính vào tồn đại lý.
        // Ba nhãn BO quá khứ/hiện tại/tương lai của nguồn chỉ khác tháng duyệt và đều được cộng, nên chỉ cần có ngày duyệt.
        var minutes = (await (from c in db.TranspDlvConfirmCars.AsNoTracking()
                              join h in db.TranspDlvConfirms.AsNoTracking() on c.TranspDlvConfirmId equals h.Id
                              where c.OrgId == orgId && h.OrgId == orgId && h.TranspReqType == "CARTRANSPORT"
                                  && h.FDlvMnStatus == "A" && (h.TDlvMnStatus == "A" || h.TDlvMnStatus == "P")
                              select new { c.VIN, h.RefOrdNo }).ToListAsync())
            .Select(x => (Up(x.VIN), Up(x.RefOrdNo))).ToHashSet();
        foreach (var o in orders)
        {
            if ((o.FlagActive ?? "1") != "1" || (o.FlagEarlyCancel ?? "0") != "0" || !DealerActive(o.DealerCode) || delivered.Contains(o.Id)) continue;
            var vin = MappedVin(o);
            if (doByCar[o.Id].Any() && doByCar[o.Id].All(d => minutes.Contains((vin, d.DoNo)))) continue;   // mọi lệnh xuất đều đã có biên bản giao
            string model = Up(o.ModelCode), spec = Up(o.SpecCode);
            if (o.DeliveryStatus == "A" || (o.DeliveryStatus == "P" && vin != ""))
            {
                if (specs.ContainsKey((model, spec))) Add(model, spec, l => l.QtyStockDealer++);
            }
            else if (o.DeliveryStatus == "P" && IsCkd(model, spec) && approvedLines[SoKey(o)].Any(l => l.ApprovedDate != null))
                Add(model, spec, l => l.QtyBOApp++);
        }

        // 2. Xe đã xuất kho về đại lý (#tbl_F1 → #tbl_Info4): INSTOCK, ONWAY, BUYDEALER, theo spec thực tế của VIN.
        var deals = (await (from x in db.DealerDealDetails.AsNoTracking()
                            join h in db.DealerDeals.AsNoTracking() on x.DealId equals h.Id
                            where x.OrgId == orgId && h.OrgId == orgId
                            select new { x.CarId, x.VIN, x.DeliveryDate, h.DealNo, h.DealerCode, h.DealerCodeBuyer, h.FlagInitDeal }).ToListAsync())
            .ToLookup(x => RowId(x.CarId, x.VIN), x => new DealRow(x.DealNo, Up(x.DealerCode), Up(x.DealerCodeBuyer), x.FlagInitDeal, x.DeliveryDate));
        var counted = new HashSet<(long, string, string)>();   // `union` của nguồn loại dòng trùng
        foreach (var o in orders)
        {
            if (!vins.TryGetValue(MappedVin(o), out var cv) || !approvedLines[SoKey(o)].Any(l => DealerActive(l.DealerCode))) continue;
            if (!doByCar[o.Id].Any(d => d.Confirmed && d.OutDate <= DateMax && DealerActive(d.DealerCode))) continue;
            string model = Up(cv.ModelCode), spec = First(cv.ActualSpec, cv.SpecCode);
            if (!specs.ContainsKey((model, spec))) continue;
            foreach (var f in deals[o.Id].Where(f => f.Owner != "" && DealerActive(f.Owner)))
            {
                var sells = deals[o.Id].Where(s => s.DealNo != f.DealNo && s.Source == f.Owner).ToList();
                if (sells.Count > 0 && sells.All(s => s.DeliveryDate <= DateMax)) continue;   // đại lý đã bán và giao xe
                var stockIn = f.DeliveryDate <= DateMax;
                var status = f.FlagInit == "1" ? (stockIn ? "INSTOCK" : "ONWAY") : f.FlagInit == "0" && stockIn ? "BUYDEALER" : null;
                if (status is not null && counted.Add((o.Id, f.Owner, status))) Add(model, spec, l => l.QtyStockDealer++);
            }
        }

        // 3. Đơn hàng chưa xác nhận: nguồn đếm SỐ DÒNG (count(0)), không cộng số lượng đặt.
        var pending = await (from d in db.Dms40SoRootDetails.AsNoTracking()
                             join h in db.Dms40SoRoots.AsNoTracking() on d.SoRootId equals h.Id
                             where d.OrgId == orgId && h.OrgId == orgId && h.CreatedAt < today && h.Status == "P"
                                 && (d.SORStatusDtl == null || d.SORStatusDtl == "P")
                             select new { d.ModelCode, d.SpecCode }).ToListAsync();
        foreach (var p in pending) Add(Up(p.ModelCode), Up(p.SpecCode), l => l.QtySalesOrderP++);

        // 4. Tồn kho HTC: VIN CKD đã đăng ký kiểm tra chất lượng, chưa ghép cho đại lý và chưa xuất kho.
        var outVins = (await db.VinMyStatuses.AsNoTracking().Where(x => x.OrgId == orgId && x.DeliveryOutDate != null).Select(x => x.VIN).ToListAsync())
            .Select(Up).ToHashSet();
        foreach (var (vin, v) in vins)
        {
            var order = orderByVin.GetValueOrDefault(vin);
            if (!(v.CQStartDate < today) || !IsCkd(Up(v.ModelCode), Up(v.SpecCode)) || outVins.Contains(vin) || delivered.Contains(order?.Id ?? v.Id)) continue;
            if (order is not null && order.MapVINDate < today && dealers.GetValueOrDefault(Up(order.DealerCode))?.FlagDirect == "0") continue;
            Add(Up(v.ModelCode), First(v.ActualSpec, v.SpecCode), l => l.QtyStock++);
        }

        // 5. BO nhà máy = SL nhà máy duyệt − số VIN CKD của đơn MTO đã nhập kho PDI, chỉ cộng dòng còn dương.
        var received = (await db.StoragePdiVins.AsNoTracking()
                .Where(p => p.OrgId == orgId && p.OrdCategoryTypeMMSDelivery == "MTO" && p.PDIStorageStatus == "F")
                .Select(p => new { p.OrderNoMMSDelivery, p.ModelCode, p.SpecCode, p.ColorCode }).ToListAsync())
            .Select(p => (Order: Up(p.OrderNoMMSDelivery), Model: Up(p.ModelCode), Spec: Up(p.SpecCode), Color: Up(p.ColorCode)))
            .Where(p => IsCkd(p.Model, p.Spec)).GroupBy(p => p).ToDictionary(g => g.Key, g => g.Count());
        foreach (var m in factory)
        {
            var remain = m.QtyAppr - received.GetValueOrDefault((m.OrderNo, m.Model, m.Spec, m.Color));
            if (remain > 0) Add(m.Model, m.Spec, l => l.QtyBOHTMV += remain);
        }
        return lines.Values.OrderBy(l => l.SpecCode, StringComparer.Ordinal).ToList();
    }

    /// <summary>`Car_Car.VIN`: VIN đã ghép; VIN trùng CarId mà chưa đánh dấu đã ghép chỉ là mã tạm.</summary>
    private static string MappedVin(CarVinMaster c) =>
        Up(c.MappedVin) != "" ? Up(c.MappedVin) : Up(c.VIN) != Up(c.CarId) || c.VINFreeStatus == "0" ? Up(c.VIN) : "";

    private static string First(string? a, string? b) => Up(a) != "" ? Up(a) : Up(b);
    private static string Up(string? s) => (s ?? "").Trim().ToUpperInvariant();
}

using System.Data;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;

namespace MiniHTC.Modules.Legacy;

/// <summary>Kết quả một lượt: <see cref="Error"/> null là xong; ngược lại <see cref="Status"/> là mã HTTP để trả.</summary>
public sealed record SoAutoResult(int Status, string? Error, string ApprovalNo, int Affected, IReadOnlyList<string> Codes);

/// <summary>
/// Duyệt tự động đơn hàng gốc theo luật — `DMS40_Ord_SalesOrderRoot_ApprAuto_New20210522` (2010.HTC `DataWH/BizHTC.Order.cs:28`):
/// Rule1 duyệt đơn gốc trong khung rồi phân bổ 2 vòng cung; Rule2, Rule2A phân bổ 2 vòng; Rule3 chỉ theo số tối đa của
/// (đại lý, model); mỗi đơn gốc được chia xe sinh một đơn bán đã duyệt cấp 2, đủ số thì đóng đơn gốc.
/// Luật tỉ lệ (<see cref="Dms40SoRateAllocator"/>) chia theo tỉ lệ duyệt tối đa của (đại lý, model).
/// RuleCancel chuyển đơn gốc kế hoạch cũ sang Hoàn tất, KHÔNG hủy. Cả lượt nằm trong một giao dịch.
/// </summary>
public static class Dms40SoAutoApproval
{
    // shortcut: đơn gốc của Mini không có cột LUDTime, dùng CreatedAt; thêm cột khi Mini có màn sửa đơn gốc.
    private sealed record Balance(long RootId, string Model, string Spec, decimal Qty, SoDemandLine? Line);
    private sealed record Car(string Vin, string MappedVin, string CarId, string DealerCode, DateTime? MapVINDate, DateTime? CQStartDate,
        string? FlagActive, string ModelCode, string SpecCode, string ActualSpec, string ColorCode, string WorkOrderNo, string PackingListNo);

    public static async Task<SoAutoResult> RunAsync(AppDbContext db, Guid orgId, string who, string rule, HttpClient http, IConfiguration cfg, DateTime? at = null)
    {
        var now = at ?? DateTime.Now;
        try
        {
            // Gọi hệ thống ngoài trước khi mở giao dịch: lỗi kết nối thì chưa đụng tới dữ liệu. Rule3, RuleCancel và duyệt theo tỉ lệ không dùng số cung.
            var ext = rule is "Rule3" or "RuleCancel" or Dms40SoRateAllocator.Rule ? default : await Dms40SupplyClient.LoadAsync(http, cfg, who, now);

            // Serializable: hai người bấm cùng lúc không duyệt trùng một nhu cầu.
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var dealers = (await db.Dealers.AsNoTracking().Where(d => d.OrgId == orgId).ToListAsync())
                .GroupBy(d => Up(d.DealerCode)).ToDictionary(g => g.Key, g => g.First());
            var (from, to) = Dms40SoAutoAllocator.Window(rule, now);
            var roots = await db.Dms40SoRoots.Where(r => r.OrgId == orgId && (r.SOType == "P" || r.SOType == "Plan")
                && r.CreatedAt >= from && r.CreatedAt < to && r.Status != "C" && r.Status != "F").OrderBy(r => r.SORCode).ToListAsync();

            var codes = rule == "RuleCancel"
                ? FinishOld(roots, dealers, who, now)
                : await ApproveAsync(db, orgId, who, rule, now, roots, dealers, ext.Factory ?? [], ext.Kits ?? []);

            var no = "D4OSORA" + now.ToString("yyMMddHHmmss");
            db.Dms40SoRootApprovals.Add(new Dms40SoRootApproval { OrgId = orgId, ApprovalNo = no, RuleType = rule, AffectedCount = codes.Count, RunAt = now });
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return new(200, null, no, codes.Count, codes);
        }
        catch (Dms40SoAutoStop ex)
        {
            db.ChangeTracker.Clear();
            return new(ex.Status, ex.Message, "", 0, []);
        }
    }

    // `Appr_SaveFinishAutoX`: đơn nào chưa duyệt (hoặc đại lý ngừng hoạt động) thì nguồn báo lỗi và bỏ cả lượt.
    private static List<string> FinishOld(List<Dms40SoRoot> roots, Dictionary<string, Dealer> dealers, string who, DateTime now)
    {
        foreach (var r in roots)
        {
            CheckApproved(r, dealers);
            r.Status = "F"; r.FinishDTime = now; r.FinishBy = who; r.LogLUDateTime = now; r.LogLUBy = who;
        }
        return roots.Select(r => r.SORCode).ToList();
    }

    private static void CheckApproved(Dms40SoRoot r, Dictionary<string, Dealer> dealers)
    {
        if (r.Status != "A")
            throw new Dms40SoAutoStop(400, $"Đơn hàng gốc {r.SORCode} đang ở trạng thái '{r.Status}', phải là 'A' (đã duyệt) — chưa xử lý đơn nào.");
        if (dealers.GetValueOrDefault(Up(r.DealerCode))?.FlagActive != "1")
            throw new Dms40SoAutoStop(400, $"Đại lý {r.DealerCode} của đơn hàng gốc {r.SORCode} không tồn tại hoặc đã ngừng hoạt động — chưa xử lý đơn nào.");
    }

    private static async Task<List<string>> ApproveAsync(AppDbContext db, Guid orgId, string who, string rule, DateTime now,
        List<Dms40SoRoot> roots, Dictionary<string, Dealer> dealers, List<Dms40ExternalQty> factory, List<Dms40ExternalQty> kits)
    {
        // `ApproveForRuleX`: chỉ Rule1 tự duyệt đơn gốc; các luật khác cần đơn gốc đã duyệt từ trước.
        if (rule == "Rule1")
        {
            var bad = roots.Find(r => r.Status is not ("P" or "A"));
            if (bad is not null) throw new Dms40SoAutoStop(400, $"Đơn hàng gốc {bad.SORCode} đang ở trạng thái '{bad.Status}', không duyệt tự động được — chưa duyệt đơn nào.");
            foreach (var r in roots) { r.Status = "A"; r.ApprDTime = now; r.ApprBy = who; r.LogLUDateTime = now; r.LogLUBy = who; }
        }

        roots = roots.Where(r => dealers.GetValueOrDefault(Up(r.DealerCode))?.FlagAutoSOAppr == "1").ToList();
        var details = await LoadDetailsAsync(db, orgId, roots);
        var balances = await LoadBalancesAsync(db, orgId, roots, details);
        var demands = balances.Where(b => b.Line is not null).Select(b => b.Line!).ToList();
        if (demands.Count == 0) return [];

        if (rule == Dms40SoRateAllocator.Rule)
        {
            var rateMax = (await db.RateApprOrderModelMaxes.AsNoTracking().Where(x => x.OrgId == orgId).ToListAsync())
                .GroupBy(x => (Up(x.DealerCode), Up(x.ModelCode))).ToDictionary(g => g.Key, g => g.First().RateApprMax);
            var dealerByRoot = roots.ToDictionary(r => r.Id, r => Up(r.DealerCode));
            var requested = details.GroupBy(d => (Dealer: dealerByRoot[d.SoRootId], Model: Up(d.ModelCode), Spec: Up(d.SpecCode)))
                .ToDictionary(g => g.Key, g => g.Sum(d => d.RequestedQuantity));
            var open = balances.GroupBy(b => (dealerByRoot[b.RootId], b.Model, b.Spec)).ToDictionary(g => g.Key, g => g.Sum(b => b.Qty));
            Dms40SoRateAllocator.Allocate(demands, requested.ToDictionary(x => x.Key, x => (x.Value, x.Value - open[x.Key])), rateMax);
            return await SaveOrdersAsync(db, orgId, who, now, Dms40SoAutoAllocator.ApprovedDate(rule, now), roots, details, balances, dealers);
        }

        var cars = (await db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == orgId)
                .Select(c => new { c.VIN, c.MappedVin, c.CarId, c.DealerCode, c.MapVINDate, c.CQStartDate, c.FlagActive, c.ModelCode, c.SpecCode, c.ActualSpec, c.ColorCode, c.WorkOrderNo, c.PackingListNo }).ToListAsync())
            .Select(c => new Car(Up(c.VIN), Up(c.MappedVin), Up(c.CarId), Up(c.DealerCode), c.MapVINDate, c.CQStartDate, c.FlagActive,
                Up(c.ModelCode), Up(c.SpecCode), Up(c.ActualSpec), Up(c.ColorCode), Up(c.WorkOrderNo), Up(c.PackingListNo))).ToList();
        var caps = await LoadCapsAsync(db, orgId, now, demands, dealers, cars);
        var month = new DateTime(now.Year, now.Month, 1);
        var floors = (await db.Dms40SoApprFloorCaches.AsNoTracking().Where(f => f.OrgId == orgId && f.PeriodMonth == month && f.QtyFloor > 0)
            .Select(f => new { f.DealerCode, f.SpecCode }).ToListAsync()).Select(f => (f.DealerCode, f.SpecCode)).ToHashSet();

        var allocator = new Dms40SoAutoAllocator(demands, caps, floors);
        if (rule == "Rule3") allocator.AllocateByCap();
        else
        {
            var supply1 = await LoadSupply1Async(db, orgId, now, cars, dealers, factory);
            allocator.AllocateSupply1(supply1.Select(s => new SoSupplyLine(s.Key.Model, s.Key.Spec, s.Key.Color, (int)Math.Max(s.Value, 0))));
            var owed = supply1.GroupBy(s => (s.Key.Model, s.Key.Spec)).ToDictionary(g => g.Key, g => g.Sum(s => s.Value));
            allocator.AllocateSupply2(kits.GroupBy(k => (Model: k.ModelCode, Spec: k.SpecCode))
                .Select(g => new SoSupplyLine(g.Key.Model, g.Key.Spec, null, Dms40SoAutoAllocator.Supply2Qty(owed.GetValueOrDefault(g.Key), g.Sum(k => k.Qty)))).ToList());
        }
        db.Dms40SoApprFloorCaches.AddRange(allocator.NewFloors.Select(f => new Dms40SoApprFloorCache
            { OrgId = orgId, PeriodMonth = month, DealerCode = f.Dealer, SpecCode = f.Spec, LogLUDateTime = now, LogLUBy = who }));

        return await SaveOrdersAsync(db, orgId, who, now, Dms40SoAutoAllocator.ApprovedDate(rule, now), roots, details, balances, dealers);
    }

    private static async Task<List<Dms40SoRootDetail>> LoadDetailsAsync(AppDbContext db, Guid orgId, List<Dms40SoRoot> roots)
    {
        var ids = roots.Select(r => r.Id).ToList();
        return await db.Dms40SoRootDetails.Where(d => d.OrgId == orgId && ids.Contains(d.SoRootId)).ToListAsync();
    }

    /// <summary>Số chưa duyệt từng dòng = SL yêu cầu − tổng SL duyệt của mọi đơn bán sinh từ đơn gốc.</summary>
    private static async Task<List<Balance>> LoadBalancesAsync(AppDbContext db, Guid orgId, List<Dms40SoRoot> roots, List<Dms40SoRootDetail> details)
    {
        var codes = roots.Select(r => r.SORCode).ToList();
        var approved = (await (from l in db.SalesOrderLines
                               join o in db.SalesOrders on l.SalesOrderId equals o.Id
                               where l.OrgId == orgId && o.OrgId == orgId && o.SORCode != null && codes.Contains(o.SORCode)
                               select new { o.SORCode, l.ModelCode, l.SpecCode, l.ColorCode, l.ApprovedQuantity }).ToListAsync())
            .GroupBy(x => (Up(x.SORCode), Up(x.ModelCode), Up(x.SpecCode), Up(x.ColorCode)))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.ApprovedQuantity ?? 0));
        var rootById = roots.ToDictionary(r => r.Id);
        return details.GroupBy(d => (d.SoRootId, Model: Up(d.ModelCode), Spec: Up(d.SpecCode), Color: Up(d.ColorCode))).Select(g =>
        {
            var root = rootById[g.Key.SoRootId];
            var qty = g.Sum(d => d.RequestedQuantity) - approved.GetValueOrDefault((Up(root.SORCode), g.Key.Model, g.Key.Spec, g.Key.Color));
            return new Balance(root.Id, g.Key.Model, g.Key.Spec, qty, qty < 1 ? null : new SoDemandLine
            {
                SorCode = root.SORCode, DealerCode = Up(root.DealerCode), ModelCode = g.Key.Model, SpecCode = g.Key.Spec, ColorCode = g.Key.Color,
                LudTime = root.CreatedAt, QtyInit = (int)qty, Remark = g.First().Remark,
                // Nguồn: IsNull(UnitPriceInit, 1.0); cột của Mini không null nên 0 là chưa có giá.
                UnitPriceInit = g.First().UnitPriceInit == 0 ? 1m : g.First().UnitPriceInit,
            });
        }).ToList();
    }

    /// <summary>`ApprTemp`: số tối đa theo (đại lý, model). Cặp chưa có lần bán lẻ đầu tiên thì không giới hạn.</summary>
    private static async Task<Dictionary<(string Dealer, string Model), int>> LoadCapsAsync(AppDbContext db, Guid orgId, DateTime now,
        List<SoDemandLine> demands, Dictionary<string, Dealer> dealers, List<Car> cars)
    {
        var modelByCar = new Dictionary<string, string>();
        foreach (var c in cars.Where(c => c.ModelCode != ""))
        {
            if (c.CarId != "") modelByCar.TryAdd(c.CarId, c.ModelCode);
            if (c.Vin != "") modelByCar.TryAdd(c.Vin, c.ModelCode);
        }
        var retail = (await (from x in db.DealerDealDetails
                             join d in db.DealerDeals on x.DealId equals d.Id
                             where x.OrgId == orgId && d.OrgId == orgId && (d.DealerCodeBuyer == null || d.DealerCodeBuyer == "")
                             select new { d.DealerCode, d.DealDate, x.CarId, x.VIN, x.DeliveryDate }).ToListAsync())
            .Select(x => (Dealer: Up(x.DealerCode), Model: modelByCar.GetValueOrDefault(Up(x.CarId)) ?? modelByCar.GetValueOrDefault(Up(x.VIN)) ?? "", x.DealDate, x.DeliveryDate)).ToList();
        var firstByDealer = retail.GroupBy(x => x.Dealer).ToDictionary(g => g.Key, g => g.Min(x => x.DealDate));
        var firstByModel = retail.GroupBy(x => x.Model).ToDictionary(g => g.Key, g => g.Min(x => x.DealDate));
        // shortcut: bán lẻ tháng lấy từ giao dịch bán theo ngày giao, vì Mini không có bảng tổng hợp Rpt_MasterDataByDealer; đổi khi có bảng đó.
        var sales = retail.Where(x => x.DeliveryDate is not null).ToLookup(x => (x.Dealer, x.Model), x => x.DeliveryDate!.Value);

        var stockDealers = dealers.Values.Where(d => d.FlagActive == "1" && Up(d.BUCode).StartsWith("HTC", StringComparison.Ordinal))
            .ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);
        var stock = (await WarehouseWave6Endpoints.BuildDealerCarStatusesAsync(db, orgId, now.Date, stockDealers))
            .Where(c => !c.IsVirtual).GroupBy(c => (Up(c.DealerCode), Up(c.ModelCode))).ToDictionary(g => g.Key, g => g.Count());
        var thresholds = (await db.MngRateTonKhoBanHangs.AsNoTracking().Where(x => x.OrgId == orgId).ToListAsync())
            .GroupBy(x => (Up(x.DealerCode), Up(x.ModelCode))).ToDictionary(g => g.Key, g => (double)(g.First().NguongBH ?? 0m));

        var caps = new Dictionary<(string Dealer, string Model), int>();
        foreach (var key in demands.Select(d => (d.DealerCode, d.ModelCode)).Distinct())
        {
            if (!firstByDealer.TryGetValue(key.DealerCode, out var byDealer) || !firstByModel.TryGetValue(key.ModelCode, out var byModel)) continue;
            caps[key] = Dms40SoAutoAllocator.QtyCanAppr(now, byDealer > byModel ? byDealer : byModel, stock.GetValueOrDefault(key), thresholds.GetValueOrDefault(key), sales[key]);
        }
        return caps;
    }

    /// <summary>
    /// Cung vòng 1 theo (Model, Spec, Màu) = xe kho HTC + xe PDI + PI còn lại (chỉ spec CBU) + xe nhà máy + xe HTMV chưa giao
    /// − xe đã đặt chưa có VIN (`mySql_…Supply1`, `DMS40/zSqlTemplate.0.30.Order.cs:853-1600`). Có thể âm.
    /// </summary>
    private static async Task<Dictionary<(string Model, string Spec, string Color), decimal>> LoadSupply1Async(AppDbContext db, Guid orgId, DateTime now,
        List<Car> cars, Dictionary<string, Dealer> dealers, List<Dms40ExternalQty> factory)
    {
        var supply = new Dictionary<(string Model, string Spec, string Color), decimal>();
        void Add(string? model, string? spec, string? color, decimal qty)
        {
            var key = (Up(model), Up(spec), Up(color));
            supply[key] = supply.GetValueOrDefault(key) + qty;
        }
        var tomorrow = now.Date.AddDays(1);

        foreach (var c in cars.Where(c => c.Vin == "" && c.MappedVin == "" && c.FlagActive != "0")) Add(c.ModelCode, c.SpecCode, c.ColorCode, -1);

        var delivered = (await db.DeliveryOrderCars.AsNoTracking()
                .Where(x => x.OrgId == orgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F") && x.DeliveryOutDate != null && x.DeliveryOutDate < tomorrow)
                .Select(x => new { x.CarId, x.Vin }).ToListAsync())
            .SelectMany(x => new[] { Up(x.CarId), Up(x.Vin) }).Where(x => x != "").ToHashSet();
        var orderByVin = cars.Where(c => c.MappedVin != "" && c.FlagActive != "0").GroupBy(c => c.MappedVin).ToDictionary(g => g.Key, g => g.First());
        foreach (var c in cars.Where(c => c.Vin != "" && c.CQStartDate < tomorrow))
        {
            var order = orderByVin.GetValueOrDefault(c.Vin) ?? c;
            var mappedToDealer = order.MapVINDate < tomorrow && dealers.GetValueOrDefault(order.DealerCode)?.FlagDirect == "0";
            if (mappedToDealer || delivered.Contains(c.Vin) || delivered.Contains(c.CarId) || delivered.Contains(order.CarId)) continue;
            Add(c.ModelCode, c.ActualSpec == "" ? c.SpecCode : c.ActualSpec, c.ColorCode, 1);
        }

        foreach (var p in await db.StoragePdiVins.AsNoTracking().Where(p => p.OrgId == orgId && p.PDIStorageStatus == "P").Select(p => new { p.ModelCode, p.SpecCode, p.ColorCode }).ToListAsync())
            Add(p.ModelCode, p.SpecCode, p.ColorCode, 1);

        var htmv = await db.HtmvPdiDtls.AsNoTracking().Where(p => p.OrgId == orgId).Select(p => new { p.VIN, p.ModelCode, p.SpecCode, p.ColorCode, p.PDIDtlStatus }).ToListAsync();
        var finished = htmv.Where(p => p.PDIDtlStatus == "F").Select(p => Up(p.VIN)).ToHashSet();
        foreach (var p in htmv.Where(p => p.PDIDtlStatus is "P" or "C" && !finished.Contains(Up(p.VIN)))) Add(p.ModelCode, p.SpecCode, p.ColorCode, 1);

        await AddRemainingPiAsync(db, orgId, tomorrow, cars, Add);
        foreach (var f in factory) Add(f.ModelCode, f.SpecCode, f.ColorCode, f.Qty);
        return supply;
    }

    // Số PI còn lại = SL trên PI − xe đã lên tàu − xe đã tới cảng (cùng cách tính báo cáo Tồn PI), chỉ spec nhập nguyên chiếc.
    private static async Task AddRemainingPiAsync(AppDbContext db, Guid orgId, DateTime tomorrow, List<Car> cars, Action<string?, string?, string?, decimal> add)
    {
        var minCreated = new DateTime(2014, 1, 1);
        var cbu = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId && s.AssemblyStatus == "CBU").Select(s => s.SpecCode).ToListAsync()).Select(Up).ToHashSet();
        var pi = (await (from d in db.OrdPerformanceInvoiceDetails
                         join p in db.OrdPerformanceInvoices on d.RefNo equals p.RefNo
                         where d.OrgId == orgId && p.OrgId == orgId && p.CreatedDate >= minCreated && d.WorkOrderNo != null && d.WorkOrderNo != ""
                         select new { d.ContractNo, d.WorkOrderNo, d.ModelCode, d.SpecCode, d.ColorCode, d.Quantity }).ToListAsync())
            .Where(d => d.Quantity > 0 && cbu.Contains(Up(d.SpecCode))).ToList();
        foreach (var d in pi) add(d.ModelCode, d.SpecCode, d.ColorCode, d.Quantity ?? 0);
        if (pi.Count == 0) return;

        var lines = pi.Select(d => (Up(d.ContractNo), Up(d.WorkOrderNo), Up(d.ModelCode), Up(d.SpecCode), Up(d.ColorCode))).ToHashSet();
        var contractByPl = (await (from p in db.PackingLists
                                   join l in db.CtLcs on p.LcNo equals l.LCNo
                                   where p.OrgId == orgId && l.OrgId == orgId && (p.ShippingDateStart < tomorrow || p.ShippingDateEnd < tomorrow)
                                   select new { p.PLNo, l.ContractNo }).ToListAsync())
            .GroupBy(x => Up(x.PLNo)).ToDictionary(g => g.Key, g => Up(g.First().ContractNo));
        foreach (var c in cars.Where(c => c.Vin != "").DistinctBy(c => c.Vin))
            if (contractByPl.TryGetValue(c.PackingListNo, out var contract) && lines.Contains((contract, c.WorkOrderNo, c.ModelCode, c.SpecCode, c.ColorCode)))
                add(c.ModelCode, c.SpecCode, c.ColorCode, -1);
    }

    /// <summary>`ApprDemand_Save_Ord_SalesOrderX`: mỗi đơn gốc được chia xe sinh một đơn bán A2, xe đặt và giao dịch khởi tạo, rồi `FinishForRuleX`.</summary>
    private static async Task<List<string>> SaveOrdersAsync(AppDbContext db, Guid orgId, string who, DateTime now, DateTime approvedDate,
        List<Dms40SoRoot> roots, List<Dms40SoRootDetail> details, List<Balance> balances, Dictionary<string, Dealer> dealers)
    {
        var created = new List<string>();
        var specs = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == orgId).Select(s => new { s.ModelCode, s.SpecCode }).ToListAsync()).Select(s => (Up(s.ModelCode), Up(s.SpecCode))).ToHashSet();
        var colors = (await db.MstCarColors.AsNoTracking().Where(c => c.OrgId == orgId).Select(c => new { c.ModelCode, c.ColorCode }).ToListAsync()).Select(c => (Up(c.ModelCode), Up(c.ColorCode))).ToHashSet();
        var month = new DateTime(now.Year, now.Month, 1);
        SeqCounter? seq = null;

        foreach (var root in roots)
        {
            var own = balances.Where(b => b.RootId == root.Id).ToList();
            var lines = own.Where(b => b.Line?.QtyApproved > 0).Select(b => b.Line!).ToList();
            if (lines.Count == 0) continue;
            CheckApproved(root, dealers);
            foreach (var l in lines)
            {
                if (l.UnitPriceInit < 1m) throw new Dms40SoAutoStop(400, $"Đơn hàng gốc {root.SORCode}: đơn giá của {l.ModelCode}/{l.SpecCode} phải từ 1 trở lên — chưa duyệt đơn nào.");
                if (!specs.Contains((l.ModelCode, l.SpecCode))) throw new Dms40SoAutoStop(400, $"Đơn hàng gốc {root.SORCode}: spec {l.SpecCode} không thuộc model {l.ModelCode} trong danh mục — chưa duyệt đơn nào.");
                if (!colors.Contains((l.ModelCode, l.ColorCode))) throw new Dms40SoAutoStop(400, $"Đơn hàng gốc {root.SORCode}: màu {l.ColorCode} không thuộc model {l.ModelCode} trong danh mục — chưa duyệt đơn nào.");
            }

            var soCode = NextSoCode(root.SORCode, await db.SalesOrders.Where(o => o.OrgId == orgId && o.SORCode == root.SORCode && (o.OrderType == "P" || o.OrderType == "Plan"))
                .Select(o => o.SoCode).ToListAsync());
            if (await db.SalesOrders.AnyAsync(o => o.OrgId == orgId && o.SoCode == soCode))
                throw new Dms40SoAutoStop(400, $"Mã đơn bán {soCode} đã tồn tại — chưa duyệt đơn nào.");
            var so = new SalesOrder
            {
                OrgId = orgId, SoCode = soCode, SORCode = root.SORCode, OrderType = root.SOType ?? "Plan", DealerCode = root.DealerCode, SPCode = root.SPCode, Status = "A2",
                OrderMonth = month, ProductionMonth = month.AddMonths(1), ExpectedMonth = month.AddMonths(2),
                CreatedAt = now, CreatedDate = now.Date, CreatedBy = who, ApprovedDate = approvedDate,
                Approved1At = now, ApprovedDate1 = now.Date, ApprovedBy1 = who, Approved2At = now, ApprovedDate2 = now.Date, ApprovedBy2 = who,
                FlagPmtDelayDone = "0",
            };
            // Giao dịch khởi tạo HTC bán cho đại lý; đơn của chính HTC thì bên bán là HTC.PUBLIC.
            var deal = new DealerDeal
            {
                OrgId = orgId, DealNo = "0DEAL." + soCode, DealNoUser = soCode, DealerCode = Up(root.DealerCode) == "HTC" ? "HTC.PUBLIC" : "HTC",
                DealerCodeBuyer = root.DealerCode, CustomerCodeBuyer = root.DealerCode, CustomerCodeHolder = root.DealerCode, CustomerCodeDriver = root.DealerCode,
                SalesType = "F6", DealDate = now.Date, FlagInitDeal = "1", CtmCareFlag = "1", CtmCareUpdDate = now.Date, CtmCareUpdBy = who,
                CreatedAt = now, CreatedDate = now.Date, CreatedBy = who, LogLUDateTime = now, LogLUBy = who,
            };
            db.SalesOrders.Add(so);
            db.DealerDeals.Add(deal);
            await db.SaveChangesAsync();   // lấy Id cho dòng con

            if (seq is null)
            {
                seq = await db.SeqCounters.FirstOrDefaultAsync(x => x.OrgId == orgId && x.SeqTableName == "Seq_Car");
                if (seq is null) db.SeqCounters.Add(seq = new SeqCounter { OrgId = orgId, SeqTableName = "Seq_Car" });
            }
            foreach (var l in lines)
            {
                db.SalesOrderLines.Add(new SalesOrderLine
                {
                    OrgId = orgId, SalesOrderId = so.Id, ModelCode = l.ModelCode, SpecCode = l.SpecCode, ColorCode = l.ColorCode,
                    RequestedQuantity = l.QtyApproved, RequestedDate = now.Date, ApprovedQuantity = l.QtyApproved, ApprovedDate = approvedDate,
                    UnitPrice = l.UnitPriceInit, UnitPriceInit = l.UnitPriceInit, MapVINRanking = 5.0m, Remark = l.Remark, CreatedBy = who,
                });
                for (var i = 0; i < l.QtyApproved; i++)
                {
                    var carId = $"{month:yyMM}C{++seq.LastValue % 100000L:00000}{l.ModelCode}";
                    db.CarVinMasters.Add(new CarVinMaster
                    {
                        OrgId = orgId, CarId = carId, VIN = "", SOCode = soCode, DealerCode = root.DealerCode,
                        ModelCode = l.ModelCode, SpecCode = l.SpecCode, RootSpec = l.SpecCode, ColorCode = l.ColorCode,
                        UnitPriceInit = l.UnitPriceInit, UnitPriceActual = l.UnitPriceInit,
                        PaymentStatus = "P", DeliveryStatus = "P", SellStatus = "P", MapVINRanking = "5.0", MapVINType = "N", CarCancelType = "NONE",
                        FlagAllowChangeVIN = "1", FlagActive = "1", FlagMapVIN = "1", FlagCarDeliveryOrder = "1", FlagEarlyCancel = "0", FlagTestCar = "0", FlagisHTC = "2",
                        TTCStatus = "0", CPTCStatus = "0", CreatedDate = now.Date, CreatedBy = who, LogLUDateTime = now, LogLUBy = who,
                    });
                    db.DealerDealDetails.Add(new DealerDealDetail
                    {
                        OrgId = orgId, DealId = deal.Id, CarId = carId, DeliveryStatus = "P", FlagCurrent = "1",
                        CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who,
                    });
                }
            }

            // Mọi dòng đã duyệt đủ thì đóng đơn gốc; còn thiếu thì giữ 'A' để lượt sau duyệt tiếp.
            if (own.TrueForAll(b => b.Qty - (b.Line?.QtyApproved ?? 0) == 0))
            {
                root.Status = "F"; root.FinishDTime = now; root.FinishBy = who; root.LogLUDateTime = now; root.LogLUBy = who; root.GeneratedSoCode = soCode;
                foreach (var d in details.Where(d => d.SoRootId == root.Id))
                {
                    d.SORStatusDtl = "F"; d.Approved2Quantity = d.Approved1Quantity; d.Approved2Date = d.Approved1Date; d.LogLUDateTime = now; d.LogLUBy = who;
                }
            }
            created.Add(soCode);
        }
        return created;
    }

    /// <summary>`SequenceGetForSOCode` (`DMS40/0.30.Order.cs:53`): {SOR}.01, .02…; mã có "TCG" thì số thứ tự đứng giữa.</summary>
    public static string NextSoCode(string sorCode, IEnumerable<string> existing)
    {
        var last = existing.OrderByDescending(x => x, StringComparer.Ordinal).FirstOrDefault();
        var parts = (last ?? sorCode).Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (sorCode.Contains("TCG", StringComparison.OrdinalIgnoreCase) && parts.Length >= 2)
        {
            if (last is null) return $"{parts[0]}.01.{parts[1]}";
            if (parts.Length >= 3 && int.TryParse(parts[1], out var mid)) return $"{parts[0]}.{mid + 1:00}.{parts[2]}";
        }
        return $"{sorCode}.{(last is not null && int.TryParse(parts[^1], out var n) && last.Length > sorCode.Length ? n + 1 : 1):00}";
    }

    private static string Up(string? s) => (s ?? "").Trim().ToUpperInvariant();
}

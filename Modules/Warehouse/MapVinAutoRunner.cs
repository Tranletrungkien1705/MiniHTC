using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>Phần dữ liệu lượt chạy phải giữ lại cho bước sau, lưu ở `AutoMapVin.StateJson`.</summary>
public sealed class MapVinRunState
{
    /// <summary>Id xe và VIN đã chụp ở bước QuotaMain (`SUPPLYDBSUM`); các bước map chỉ dùng trong phạm vi này.</summary>
    public List<long>? Cars { get; set; }
    public List<long>? Vins { get; set; }
    public List<MapVinRegionSum>? Local { get; set; }
    public List<MapVinRegionSum>? Global { get; set; }
    public List<MapVinBoRow>? Bo { get; set; }
    /// <summary>`Auto_MapVIN_SpecialCondition` có FlagMap = '1', dạng model|spec|màu.</summary>
    public List<string>? SpecialKeys { get; set; }
}

public sealed class MapVinBoRow
{
    public string Dealer { get; set; } = "";
    public string Model { get; set; } = "";
    public decimal QtyRemain { get; set; }

    /// <summary>`Auto_MapVIN_BO_SaveX` (`0.20.MapVIN.2024.cs:802`): tồn vượt ngưỡng thì 0, còn lại được map tới ngưỡng.</summary>
    public static decimal Remain(decimal inventory, decimal threshold) => inventory > threshold ? 0 : threshold - inventory;
}

public sealed record MapVinRunResult(int QuotaProcessed, List<(CarVinMaster Car, CarVinMaster Vin)> Mapped);

/// <summary>Nạp dữ liệu MiniHTC cho <see cref="MapVinAllocator"/> và ghi kết quả; nơi gọi giữ transaction và SaveChanges.</summary>
public static class MapVinAutoRunner
{
    private const string PolicyDiplomatic = "NG";
    private const string PolicyNewDealer = "DLM";
    private static readonly string[] NormalSteps = ["main", "remain1", "remain2"];

    public static async Task<MapVinRunResult> RunAsync(AppDbContext db, Guid orgId, string step, AutoMapVin run, string actor)
    {
        var now = run.CreatedAt;
        if (Is(step, "BOSave")) return new(await SaveBoAsync(db, orgId, run, now), []);
        if (Is(step, "QuotaRemain1") || Is(step, "QuotaRemain2"))
        {
            var (root, state) = await SupplyRootAsync(db, orgId);
            MapVinRegion.MoveRemain(state.Local!, state.Global!);
            root.StateJson = JsonSerializer.Serialize(state);
            return new(state.Global!.Count, []);
        }

        var data = await LoadAsync(db, orgId, now);
        if (Is(step, "QuotaMain")) return new(await SaveSupplyAsync(db, orgId, run, data), []);
        return new(0, await MapAsync(db, orgId, KindOf(step), run, data, actor, now));
    }

    private static MapVinKind KindOf(string step) =>
        Is(step, "SONGFirst") ? MapVinKind.SongFirst
        : Is(step, "BO") ? MapVinKind.Bo
        : step.StartsWith("ForSONG", StringComparison.OrdinalIgnoreCase) ? MapVinKind.Song
        : step.StartsWith("ForNewSpec", StringComparison.OrdinalIgnoreCase) ? MapVinKind.NewSpec
        : step.StartsWith("ForNewDealer", StringComparison.OrdinalIgnoreCase) ? MapVinKind.NewDealer
        : step.StartsWith("Special", StringComparison.OrdinalIgnoreCase) ? MapVinKind.Special
        : MapVinKind.Normal;

    /// <summary>Một xe của đơn đã duyệt, kèm dòng gốc và các điều kiện lọc chung.</summary>
    private sealed record OrderCar(CarVinMaster Row, MapVinCar Car, string? Policy, bool Open);

    private sealed record Data(List<OrderCar> Cars, List<MapVinStock> Vins, Dictionary<long, CarVinMaster> Rows,
        HashSet<(string Dealer, string Storage)> Local, HashSet<(string Storage, string Model)> Global)
    {
        /// <summary>`Auto_MapVIN_Storage` (`0.20.MapVIN.cs:27`): kho chung theo model, kho riêng của đại lý thì ghi đè.</summary>
        public bool? IsLocal(string dealer, string storage, string model) =>
            Local.Contains((dealer, storage)) ? true : Global.Contains((storage, model)) ? false : (bool?)null;
    }

    private static async Task<Data> LoadAsync(AppDbContext db, Guid orgId, DateTime now)
    {
        var rows = await db.CarVinMasters.Where(x => x.OrgId == orgId).ToListAsync();
        var colors = (await db.MstCarColors.Where(x => x.OrgId == orgId).AsNoTracking().ToListAsync())
            .GroupBy(x => (Up(x.ModelCode), Up(x.ColorCode))).ToDictionary(x => x.Key, x => Up(x.First().ColorExtCode));
        string ColorExt(string? model, string? color) => colors.GetValueOrDefault((Up(model), Up(color)), "");

        var orders = (await db.SalesOrders.Where(x => x.OrgId == orgId).AsNoTracking().ToListAsync())
            .GroupBy(x => Up(x.SoCode)).ToDictionary(x => x.Key, x => x.First());
        var lines = (await db.SalesOrderLines.Where(x => x.OrgId == orgId && x.ApprovedDate != null).AsNoTracking().ToListAsync())
            .GroupBy(x => (x.SalesOrderId, Up(x.ModelCode), Up(x.SpecCode), Up(x.ColorCode)))
            .ToDictionary(x => x.Key, x => x.Min(l => l.ApprovedDate!.Value).Date);
        var roots = (await db.Set<Dms40SoRoot>().Where(x => x.OrgId == orgId).AsNoTracking().ToListAsync())
            .GroupBy(x => Up(x.SORCode)).ToDictionary(x => x.Key, x => x.First());
        var areas = (await db.Areas.Where(x => x.OrgId == orgId).AsNoTracking().ToListAsync())
            .GroupBy(x => Up(x.AreaCode)).ToDictionary(x => x.Key, x => Up(x.First().AreaRootCode));
        var provinces = (await db.MstProvinces.Where(x => x.OrgId == orgId).AsNoTracking().ToListAsync())
            .GroupBy(x => Up(x.ProvinceCode)).ToDictionary(x => x.Key, x => Up(x.First().AreaCode));
        var dealers = (await db.Dealers.Where(x => x.OrgId == orgId).AsNoTracking().ToListAsync())
            .GroupBy(x => Up(x.DealerCode)).ToDictionary(x => x.Key, x => x.First());

        var used = rows.Where(x => !string.IsNullOrWhiteSpace(x.MappedVin)).Select(x => Up(x.MappedVin)).ToHashSet();
        var cars = new List<OrderCar>();
        foreach (var x in rows)
        {
            if (!orders.TryGetValue(Up(x.SOCode), out var so)) continue;
            var spec = Up(string.IsNullOrWhiteSpace(x.RootSpec) ? x.SpecCode : x.RootSpec);
            if (!lines.TryGetValue((so.Id, Up(x.ModelCode), spec, Up(x.ColorCode)), out var approved)) continue;

            // CarVinMaster gộp Car_Car và Car_VIN: xe của đơn có số VIN riêng nghĩa là Car_Car.VIN đã có giá trị.
            var hadVin = !string.IsNullOrWhiteSpace(x.MappedVin) || x.VINFreeStatus == "0"
                || (!string.IsNullOrWhiteSpace(x.VIN) && Up(x.VIN) != Up(x.CarId));
            var dealer = Up(so.DealerCode);
            dealers.TryGetValue(dealer, out var dl);
            var area = areas.GetValueOrDefault(provinces.GetValueOrDefault(Up(dl?.ProvinceCode), ""), "");
            var age = (now.Date - approved).Days;
            var color = ColorExt(x.ModelCode, x.ColorCode);
            roots.TryGetValue(Up(so.SORCode), out var root);
            var car = new MapVinCar
            {
                Id = x.Id, CarId = x.CarId ?? "", Dealer = dealer, Model = Up(x.ModelCode), Spec = Up(x.SpecCode), Color = color, Area = area,
                OrderDate = approved, ApprovedDate = approved, CreatedDate = root?.CreatedAt ?? x.CreatedDate ?? DateTime.MaxValue,
                IsNewDealerPolicy = Up(so.SPCode) == PolicyNewDealer, Demand = age > 7 ? 1 : 2, HadVin = hadVin
            };
            var open = !hadVin && age >= 0 && area.Length > 0 && color.Length > 0 && dl?.FlagAutoMapVIN == "1"
                && (x.FlagActive ?? "1") == "1" && (x.FlagMapVIN ?? "1") == "1" && (x.FlagEarlyCancel ?? "0") == "0"
                && (x.FlagAllowChangeVIN ?? "1") == "1";
            cars.Add(new OrderCar(x, car, Up(so.SPCode), open));
        }

        var vins = rows.Where(v => !string.IsNullOrWhiteSpace(v.VIN) && string.IsNullOrWhiteSpace(v.SOCode)
                && string.IsNullOrWhiteSpace(v.MappedVin) && !used.Contains(Up(v.VIN)) && (v.VINFreeStatus ?? "1") == "1"
                && (v.FlagActive ?? "1") == "1" && (v.FlagRepair ?? "0") == "0" && !string.IsNullOrWhiteSpace(v.StorageCodeCurrent))
            .Select(v => new MapVinStock(v.Id, v.VIN, Up(v.StorageCodeCurrent), Up(v.ModelCode),
                Up(string.IsNullOrWhiteSpace(v.ActualSpec) ? v.SpecCode : v.ActualSpec), ColorExt(v.ModelCode, v.ColorCode), v.ProductionMonth, v.StoreDate))
            .Where(v => v.Color.Length > 0).ToList();

        var local = (await db.DealerStorageLocals.Where(x => x.OrgId == orgId && x.FlagActive == "1").AsNoTracking().ToListAsync())
            .Select(x => (Up(x.DealerCode), Up(x.StorageCode))).ToHashSet();
        var global = (await db.StorageGlobalMaps.Where(x => x.OrgId == orgId && x.FlagActive == "1").AsNoTracking().ToListAsync())
            .Select(x => (Up(x.StorageCode), Up(x.ModelCode))).ToHashSet();
        return new Data(cars, vins, rows.ToDictionary(x => x.Id), local, global);
    }

    private static int Age(OrderCar c, DateTime now) => (now.Date - c.Car.OrderDate).Days;

    /// <summary>Bước QuotaMain — `DMS40_Auto_MapVIN_SupplyDistributionSum` (`0.20.MapVIN.cs:34405`).</summary>
    private static async Task<int> SaveSupplyAsync(AppDbContext db, Guid orgId, AutoMapVin run, Data data)
    {
        var cars = data.Cars.Where(c => c.Open && Age(c, run.CreatedAt) <= 450).Select(c => c.Car).ToList();
        var localRates = (await db.StorageRates.Where(x => x.OrgId == orgId && x.FlagActive == "1").AsNoTracking().ToListAsync())
            .GroupBy(x => (Up(x.StorageCode), Up(x.ModelCode), Up(x.SpecCode), Up(x.ColorExtCode)))
            .ToDictionary(x => x.Key, x => new[] { x.First().MBVal, x.First().MTVal, x.First().MNVal });
        var sumRates = (await db.AutoMapVinDistSumRates.Where(x => x.OrgId == orgId).AsNoTracking().ToListAsync())
            .GroupBy(x => (Up(x.ModelCode), Up(x.SpecCode), Up(x.ColorExtCode)))
            .ToDictionary(x => x.Key, x => new[] { x.First().MBVal ?? 0, x.First().MTVal ?? 0, x.First().MNVal ?? 0 });

        MapVinRegionSum Sum(string storage, string model, string spec, string color, int total, decimal[] rate, Func<MapVinCar, bool> serves) => new()
        {
            Storage = storage, Model = model, Spec = spec, Color = color,
            Supply = MapVinRegion.CalcByRate(total, rate[0], rate[1], rate[2]),
            Demand = new[] { "MB", "MT", "MN" }.Select(a => (decimal)cars.Count(c =>
                c.Area == a && c.Model == model && c.Spec == spec && c.Color == color && serves(c))).ToArray()
        };

        var served = cars.Select(c => (c.Dealer, c.Model, c.Spec)).Distinct().ToList();
        var local = data.Vins.Where(v => served.Any(s => s.Model == v.Model && s.Spec == v.Spec && data.IsLocal(s.Dealer, v.Storage, s.Model) == true))
            .GroupBy(v => (v.Storage, v.Model, v.Spec, v.Color))
            .Select(x => Sum(x.Key.Storage, x.Key.Model, x.Key.Spec, x.Key.Color, x.Count(), localRates.GetValueOrDefault(x.Key, new decimal[3]),
                c => data.IsLocal(c.Dealer, x.Key.Storage, c.Model) == true)).ToList();
        var global = data.Vins.GroupBy(v => (v.Model, v.Spec, v.Color)).Select(x =>
        {
            var rate = sumRates.GetValueOrDefault(x.Key, new decimal[3]);
            var row = Sum("", x.Key.Model, x.Key.Spec, x.Key.Color, x.Count(), rate, _ => true);
            var mine = local.Where(l => l.Model == row.Model && l.Spec == row.Spec && l.Color == row.Color).ToList();
            row.Supply = MapVinRegion.AdjustToLocal(x.Count(), row.Supply,
                Enumerable.Range(0, 3).Select(i => mine.Sum(l => l.Supply[i])).ToArray(), rate);
            return row;
        }).ToList();

        run.StateJson = JsonSerializer.Serialize(new MapVinRunState
        {
            Cars = cars.Select(c => c.Id).ToList(), Vins = data.Vins.Select(v => v.Id).ToList(), Local = local, Global = global
        });
        return global.Count;
    }

    /// <summary>Bước BOSave — ngưỡng tồn đại lý (`Auto_MapVIN_BO_GetAndSaveX`, `0.20.MapVIN.2024.cs:237`).</summary>
    private static async Task<int> SaveBoAsync(AppDbContext db, Guid orgId, AutoMapVin run, DateTime now)
    {
        var dealers = (await db.Dealers.Where(d => d.OrgId == orgId && d.FlagActive == "1").AsNoTracking().ToListAsync())
            .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var limits = (await db.DealerInventoryThresholds.Where(x => x.OrgId == orgId && x.FlagActive == "1").AsNoTracking().ToListAsync())
            .GroupBy(x => (Up(x.DealerCode), Up(x.ModelCode))).ToDictionary(x => x.Key, x => (decimal)x.First().Qty);
        var bo = (await WarehouseWave6Endpoints.BuildDealerCarStatusesAsync(db, orgId, now.Date, dealers))
            .GroupBy(c => (Dealer: Up(c.DealerCode), Model: Up(c.ModelCode)))
            .Where(g => limits.ContainsKey(g.Key))
            .Select(g => new MapVinBoRow
            {
                Dealer = g.Key.Dealer, Model = g.Key.Model,
                QtyRemain = MapVinBoRow.Remain(g.Count(c => c.StatusChung is "INSTOCK" or "BUYDEALER" or "ONWAY" or "BOChuaXuatKho"), limits[g.Key])
            }).ToList();
        run.StateJson = JsonSerializer.Serialize(new MapVinRunState { Bo = bo });
        return bo.Count;
    }

    private static async Task<List<(CarVinMaster Car, CarVinMaster Vin)>> MapAsync(
        AppDbContext db, Guid orgId, MapVinKind kind, AutoMapVin run, Data data, string actor, DateTime now)
    {
        AutoMapVin? root = null, boRun = null;
        MapVinRunState? supply = null, bo = null;
        if (kind is not (MapVinKind.SongFirst or MapVinKind.Bo)) (root, supply) = await SupplyRootAsync(db, orgId);
        if (kind != MapVinKind.SongFirst)
        {
            (boRun, bo) = await LatestAsync(db, orgId, ["bosave"]) ?? throw new MapVinRuleException(
                "ErrHTC.DMS40_Auto_MapVIN_ProcessX_Demand1_InvalidBONotFound", "Chưa có lượt tính BO tồn đại lý. Hãy chạy bước BOSave trước.");
        }
        var flags = await db.MapVinSupplyDistSums.Where(x => x.OrgId == orgId).Select(x => x.FlagActive).ToListAsync();
        var byRegion = supply is not null && flags.Count > 0 && flags.All(f => f == "1");

        var newSpecs = new List<MstAtmvNewSpecDtl>();
        decimal? dealerMax = null;
        HashSet<string>? special = null;
        if (kind == MapVinKind.NewSpec)
        {
            var codes = await db.MstAtmvNewSpecs.Where(x => x.OrgId == orgId && x.FlagActive == "1").Select(x => x.ATMVNSCode).ToListAsync();
            newSpecs = await db.MstAtmvNewSpecDtls.Where(x => x.OrgId == orgId && codes.Contains(x.ATMVNSCode)).AsNoTracking().ToListAsync();
        }
        else if (kind == MapVinKind.NewDealer)
        {
            dealerMax = await db.MstAtmvQtyMaxForNewDealers.Where(x => x.OrgId == orgId && x.FlagActive == "1").Select(x => (decimal?)x.QtyMax).FirstOrDefaultAsync()
                ?? throw new MapVinRuleException("ErrHTC.DMS40_Auto_MapVIN_ForNewDealer", "Chưa khai báo số xe tối đa cho đại lý mới (Mst_ATMV_QtyMaxForNewDealer).");
        }
        else if (kind == MapVinKind.Special)
        {
            var normal = await LatestAsync(db, orgId, NormalSteps) ?? throw new MapVinRuleException(
                "ErrHTC.DMS40_Auto_MapVIN_Special", "Chưa có lượt Map VIN chính để xét điều kiện đặc biệt. Hãy chạy bước Main trước.");
            special = (normal.State.SpecialKeys ?? []).ToHashSet();
        }
        var inCars = supply?.Cars?.ToHashSet();
        var inVins = supply?.Vins?.ToHashSet();
        MstAtmvNewSpecDtl? NewSpecRow(DateTime date, string spec) =>
            newSpecs.FirstOrDefault(x => Up(x.SpecCode) == spec && x.EffDateStart <= date && date <= x.EffDateEnd);

        bool Fits(OrderCar c) => c.Open && (inCars is null || inCars.Contains(c.Car.Id)) && kind switch
        {
            MapVinKind.Song or MapVinKind.SongFirst => c.Policy == PolicyDiplomatic,
            MapVinKind.NewDealer => c.Policy == PolicyNewDealer,
            MapVinKind.NewSpec => NewSpecRow(c.Car.OrderDate, c.Car.Spec) is not null,
            MapVinKind.Special => special!.Contains(Key(c.Car.Model, c.Car.Spec, c.Car.Color)),
            _ => true
        };
        var (minAge, maxAge) = kind switch { MapVinKind.Bo => (180, 450), MapVinKind.Special => (0, 365), _ => (0, 450) };
        var fits = data.Cars.Where(Fits).ToList();
        var ready = await DepositReadyAsync(db, orgId, now, fits, kind == MapVinKind.Special);
        var cars = fits.Where(c => Age(c, now) >= minAge && Age(c, now) <= maxAge && ready.Contains(c.Car.Id))
            .Select(c => kind == MapVinKind.SongFirst ? Copy(c.Car, 1) : c.Car).ToList();
        var vins = data.Vins.Where(v => inVins is null || inVins.Contains(v.Id)).ToList();

        var minDate = now.Date.AddDays(-450);
        var rounds = (await db.AutoMapVinRounds.Where(x => x.OrgId == orgId && x.ApprovedDate >= minDate).AsNoTracking().ToListAsync())
            .Select(x => new MapVinRoundKey(x.ApprovedDate, x.DealerCode, x.SpecCode, x.ModelCode, x.ColorExtCode, x.Idx)).ToHashSet();
        var specs = await db.CarSpecs.Where(x => x.OrgId == orgId && x.QuotaDate != null).AsNoTracking().ToListAsync();
        var quotaDates = specs.GroupBy(x => Up(x.SpecCode)).ToDictionary(x => x.Key, x => x.First().QuotaDate!.Value);
        var quotas = await db.MngQuotas.Where(x => x.OrgId == orgId && x.FlagActive == "1").ToListAsync();

        var allocator = new MapVinAllocator
        {
            Kind = kind, Today = now.Date, Cars = cars, Vins = vins,
            Storages = data.Local.Select(x => x.Storage).Concat(data.Global.Select(x => x.Storage)).Distinct().ToList(),
            IsLocal = data.IsLocal, QuotaDates = quotaDates,
            Quota = quotas.GroupBy(x => (Up(x.DealerCode), Up(x.SpecCode))).ToDictionary(x => x.Key, x => x.First().QtyQuota),
            LocalSums = byRegion ? supply!.Local : null, GlobalSums = byRegion ? supply!.Global : null,
            BoRemain = bo?.Bo?.ToDictionary(x => (x.Dealer, x.Model), x => x.QtyRemain) ?? new(),
            Rounds = rounds, OrderCars = data.Cars.Select(c => c.Car).ToList(),
            PlanCars = fits.Where(c => Age(c, now) <= 7).Select(c => Copy(c.Car, 2)).ToList(),
            MaxPerDealer = (date, spec) => kind == MapVinKind.NewSpec ? NewSpecRow(date, spec)?.QtyMap : dealerMax
        };
        var mapped = allocator.Run();

        if (root is not null) root.StateJson = JsonSerializer.Serialize(supply);
        if (boRun is not null && bo?.Bo is not null)
        {
            foreach (var b in bo.Bo) b.QtyRemain = allocator.BoRemain[(b.Dealer, b.Model)];
            boRun.StateJson = JsonSerializer.Serialize(bo);
        }
        if (kind == MapVinKind.Normal)
        {
            // Auto_MapVIN_SpecialCondition_Gen (0.20.MapVIN.cs:45834): chỉ map đặc biệt khi cung còn lại lớn hơn cầu còn lại.
            var waiting = cars.Where(c => c.Vin is null).GroupBy(c => Key(c.Model, c.Spec, c.Color)).ToDictionary(x => x.Key, x => x.Count());
            run.StateJson = JsonSerializer.Serialize(new MapVinRunState
            {
                SpecialKeys = vins.GroupBy(v => Key(v.Model, v.Spec, v.Color))
                    .Where(x => waiting.GetValueOrDefault(x.Key) < x.Count()).Select(x => x.Key).ToList()
            });
        }
        foreach (var r in allocator.NewRounds)
            db.AutoMapVinRounds.Add(new AutoMapVinRound
            {
                OrgId = orgId, ATMVNo = run.ATMVNo, ApprovedDate = r.ApprovedDate, DealerCode = r.Dealer,
                SpecCode = r.Spec, ModelCode = r.Model, ColorExtCode = r.Color, Idx = r.Idx
            });

        // Auto_MapVIN_GetAndMapX (0.20.MapVIN.cs:38899).
        var result = new List<(CarVinMaster Car, CarVinMaster Vin)>();
        foreach (var c in mapped)
        {
            var car = data.Rows[c.Id];
            var vin = data.Rows[c.Vin!.Id];
            car.MappedVin = vin.VIN;
            car.VINFreeStatus = "0";
            car.MapVINDate = now;
            car.MapVINBy = actor;
            car.MapVINType = "A";
            car.MapVINStorage = vin.StorageCodeCurrent;
            car.ATMVType = run.ATMVType;
            car.ATMVNo = run.ATMVNo;
            car.LogLUDateTime = now;
            car.LogLUBy = actor;
            vin.VINFreeStatus = "0";
            vin.FlagisHTC = car.FlagisHTC ?? "1";
            vin.MapVINDate = now;
            vin.MapVINBy = actor;
            vin.LogLUDateTime = now;
            vin.LogLUBy = actor;
            result.Add((car, vin));
        }
        foreach (var g in mapped.Where(c => quotaDates.TryGetValue(c.Spec, out var d) && now.Date >= d.Date).GroupBy(c => (c.Dealer, c.Spec)))
            foreach (var q in quotas.Where(q => Up(q.DealerCode) == g.Key.Dealer && Up(q.SpecCode) == g.Key.Spec))
            {
                q.QtyQuota = Math.Max(0, q.QtyQuota - g.Count());
                q.LogLUDateTime = now;
                q.LogLUBy = actor;
            }
        return result;
    }

    /// <summary>
    /// Xe đủ điều kiện cọc: theo `Config_MapVINCarCarInput` (`0.20.MapVIN.cs:1122`) hoặc đã đủ 100% cọc và bảo lãnh (`:1319`).
    /// Bản Special lấy mọi xe.
    /// </summary>
    private static async Task<HashSet<long>> DepositReadyAsync(AppDbContext db, Guid orgId, DateTime now, List<OrderCar> cars, bool all)
    {
        if (all) return cars.Select(c => c.Car.Id).ToHashSet();

        var paid = (await (from d in db.PmtPaymentDetails
                           join p in db.PmtPayments on d.PaymentNo equals p.PaymentNo
                           where d.OrgId == orgId && p.OrgId == orgId && (p.PaymentStatus == "A" || p.PaymentStatus == "F")
                               && d.CarId != null && (d.GuaranteeNo == null || d.GuaranteeNo == "")
                           select new { d.CarId, d.Amount, p.PaymentEndDate }).ToListAsync())
            .GroupBy(x => Up(x.CarId)).ToDictionary(x => x.Key, x => (Amount: x.Sum(p => p.Amount ?? 0), Last: x.Max(p => p.PaymentEndDate)));
        var guarantees = (await (from d in db.BankGuaranteeDtls
                                 join h in db.BankGuarantees on d.GuaranteeId equals h.Id
                                 where d.OrgId == orgId && h.OrgId == orgId && d.CarId != null
                                     && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")
                                 select new { d.CarId, d.GrtValue, h.DateOpen }).ToListAsync())
            .GroupBy(x => Up(x.CarId)).ToDictionary(x => x.Key, x => x.First());
        var signed = (await db.DmsDealerContracts.Where(x => x.OrgId == orgId && x.DlrCtrStatus == "S").AsNoTracking().ToListAsync())
            .GroupBy(x => Up(x.DlrCtrNo)).ToDictionary(x => x.Key, x => Up(x.First().DCPType));
        var heads = (await db.ConfigMapVinCarCarInputs.Where(x => x.OrgId == orgId && x.FlagActive == "1").AsNoTracking().ToListAsync())
            .Where(x => x.EffDateStart <= now.Date && now.Date <= x.EffDateEnd).OrderByDescending(x => x.CreateDTime).ToList();
        var rules = await db.ConfigMapVinCarCarInputDtls.Where(x => x.OrgId == orgId).AsNoTracking().ToListAsync();

        var result = new HashSet<long>();
        foreach (var c in cars)
        {
            var price = c.Row.UnitPriceActual ?? 0;
            if (price <= 0) continue;
            var key = Up(c.Row.CarId);
            var deposit = paid.GetValueOrDefault(key);
            var hasGuarantee = guarantees.TryGetValue(key, out var guarantee);

            var ok = false;
            if (signed.TryGetValue(Up(c.Row.DlrCtrNo), out var type) && type.Length > 0)
            {
                bool Matches(ConfigMapVinCarCarInputDtl d, ConfigMapVinCarCarInput h) =>
                    Up(d.CfgATMVIpCode) == Up(h.CfgATMVIpCode) && Up(d.ModelCode) == Up(h.ModelCode) && Up(d.DCPType) == type;
                var head = heads.FirstOrDefault(h => Up(h.ModelCode) == c.Car.Model && rules.Any(d => Matches(d, h)));
                if (head is not null)
                    ok = rules.Where(d => Matches(d, head)).Any(d => DepositPasses(deposit.Amount / price * 100m, hasGuarantee, d));
            }
            if (!ok)
            {
                var value = guarantee?.GrtValue ?? 0;
                var total = deposit.Amount + value;
                ok = total >= price && (total == price && value == price ? guarantee!.DateOpen : deposit.Last) is not null;
            }
            if (ok) result.Add(c.Car.Id);
        }
        return result;
    }

    /// <summary>`FlagRemoveByGuarantee` và `FlagRemoveByValPmtDepositPercent` cùng bằng '0'.</summary>
    public static bool DepositPasses(decimal percent, bool hasGuarantee, ConfigMapVinCarCarInputDtl rule)
    {
        var active = rule.FlagActive == "1";
        if (active && rule.FlagIsExistGuarantee == "1" && !hasGuarantee) return false;
        return percent <= rule.ValPmtDepositPercentTo && !(active && percent < rule.ValPmtDepositPercentFrom);
    }

    private static async Task<(AutoMapVin Run, MapVinRunState State)> SupplyRootAsync(AppDbContext db, Guid orgId) =>
        await LatestAsync(db, orgId, ["quotamain"]) ?? throw new MapVinRuleException(
            "ErrHTC.DMS40_Auto_MapVIN_ProcessX_Demand1_InvalidSupplyDistributionSumNotFound",
            "Chưa có lượt tính phân phối nguồn cung. Hãy chạy bước QuotaMain trước.");

    private static async Task<(AutoMapVin Run, MapVinRunState State)?> LatestAsync(AppDbContext db, Guid orgId, string[] steps)
    {
        var run = await db.AutoMapVins
            .Where(x => x.OrgId == orgId && x.StateJson != null && x.ATMVType != null && steps.Contains(x.ATMVType.ToLower()))
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).FirstOrDefaultAsync();
        return run is null ? null : (run, JsonSerializer.Deserialize<MapVinRunState>(run.StateJson!)!);
    }

    private static MapVinCar Copy(MapVinCar c, int demand) => new()
    {
        Id = c.Id, CarId = c.CarId, Dealer = c.Dealer, Model = c.Model, Spec = c.Spec, Color = c.Color, Area = c.Area, OrderDate = c.OrderDate,
        ApprovedDate = c.OrderDate, CreatedDate = c.CreatedDate, IsNewDealerPolicy = c.IsNewDealerPolicy, Demand = demand, HadVin = c.HadVin
    };

    private static string Key(string model, string spec, string color) => $"{model}|{spec}|{color}";
    private static bool Is(string step, string name) => string.Equals(step, name, StringComparison.OrdinalIgnoreCase);
    private static string Up(string? value) => (value ?? "").Trim().ToUpperInvariant();
}

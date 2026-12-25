namespace MiniHTC.Services;

/// <summary>Lỗi chặn nghiệp vụ của job Map VIN tự động (mã lỗi giữ theo nguồn).</summary>
public sealed class MapVinRuleException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public enum MapVinKind { Normal, Song, NewDealer, NewSpec, Special, SongFirst, Bo }

/// <summary>Một xe cầu (`Auto_MapVIN_Car_Car`). `OrderDate` là ngày duyệt gốc, `ApprovedDate` có thể bị dời (đại lý mới).</summary>
public sealed class MapVinCar
{
    public long Id { get; init; }
    public string Dealer { get; init; } = "";
    public string Model { get; init; } = "";
    public string Spec { get; init; } = "";
    public string Color { get; init; } = "";
    public string Area { get; init; } = "";
    public DateTime OrderDate { get; init; }
    public DateTime ApprovedDate { get; set; }
    public DateTime CreatedDate { get; init; }
    public string CarId { get; init; } = "";
    public bool IsNewDealerPolicy { get; init; }
    /// <summary>1 = DEMAND1 (duyệt quá 7 ngày), 2 = DEMAND2 (0..7 ngày).</summary>
    public int Demand { get; init; } = 1;
    /// <summary>Xe đã có VIN từ trước lượt chạy.</summary>
    public bool HadVin { get; init; }
    public MapVinStock? Vin { get; set; }
}

public sealed record MapVinStock(long Id, string Vin, string Storage, string Model, string Spec, string Color, string? ProductionMonth, DateTime? StoreDate);

public sealed record MapVinRoundKey(DateTime ApprovedDate, string Dealer, string Spec, string Model, string Color, int Idx);

/// <summary>Nguồn cung và cầu còn lại theo ba miền, thứ tự MB, MT, MN. `Storage` rỗng ở bảng tổng.</summary>
public sealed class MapVinRegionSum
{
    public string Storage { get; set; } = "";
    public string Model { get; set; } = "";
    public string Spec { get; set; } = "";
    public string Color { get; set; } = "";
    public decimal[] Supply { get; set; } = new decimal[3];
    public decimal[] Demand { get; set; } = new decimal[3];
}

/// <summary>Chia nguồn cung theo ba miền — `0.20.MapVIN.cs:9744/10322/11986`, `0.21.PlanDelivery.cs:22081`.</summary>
public static class MapVinRegion
{
    private static readonly string[] Codes = ["MB", "MT", "MN"];

    public static int Index(string area)
    {
        var i = Array.IndexOf(Codes, area);
        return i >= 0 ? i : throw new MapVinRuleException(
            "ErrHTC.Auto_MapVIN_SupplyDistributionSumDtl_CheckDB_SupplyDistributionSumDtlNotFound",
            $"Đại lý thuộc miền '{area}' không có dòng phân phối nguồn cung (chỉ có MB, MT, MN).");
    }

    /// <summary>`DMS40_SupplyDistributionSum_CalcByRate`: miền có tỷ lệ cuối cùng nhận phần còn lại; một miền thì chỉ nhân tỷ lệ.</summary>
    public static decimal[] CalcByRate(decimal total, decimal mb, decimal mt, decimal mn)
    {
        decimal[] rate = [mb, mt, mn];
        var result = new decimal[3];
        var used = Enumerable.Range(0, 3).Where(i => rate[i] != 0).ToList();
        foreach (var i in used) result[i] = Math.Round(total * rate[i] / 100m, 0);
        if (used.Count > 1) result[used[^1]] = total - used.Take(used.Count - 1).Sum(i => result[i]);
        return result;
    }

    /// <summary>Chỉnh nguồn cung tổng khi có miền nhỏ hơn phần kho riêng: miền đó lấy bằng kho riêng, phần dư chia cho miền còn lại.</summary>
    public static decimal[] AdjustToLocal(decimal total, decimal[] global, decimal[] local, decimal[] rate)
    {
        var minus = Enumerable.Range(0, 3).Where(i => global[i] < local[i]).ToList();
        if (minus.Count is 0 or 3) return global;
        var result = new decimal[3];
        foreach (var i in minus) result[i] = local[i];
        var rest = total - result.Sum();
        var other = Enumerable.Range(0, 3).Except(minus).ToList();
        if (other.Count == 1) { result[other[0]] = rest; return result; }
        var rates = rate[other[0]] + rate[other[1]];
        if (rates == 0)
            throw new MapVinRuleException("ErrHTC.DMS40_Auto_MapVIN_SupplyDistributionSum",
                "Chưa khai báo tỷ lệ phân phối tổng cho hai miền còn lại nên không chia được nguồn cung.");
        result[other[0]] = Math.Round(rest * (rate[other[0]] / rates), 0);
        result[other[1]] = rest - result[other[0]];
        return result;
    }

    /// <summary>Job vét (`..._SupplyRemainSum_MoveOrd`): dồn phần chưa dùng sang miền hết cung còn cầu, rồi xóa phần kho riêng.</summary>
    public static void MoveRemain(List<MapVinRegionSum> local, List<MapVinRegionSum> global)
    {
        foreach (var g in global)
        {
            var mine = local.Where(l => l.Model == g.Model && l.Spec == g.Spec && l.Color == g.Color).ToList();
            var has = Enumerable.Range(0, 3).Where(i => g.Supply[i] > 0).ToList();
            var need = Enumerable.Range(0, 3).Where(i => g.Supply[i] == 0 && g.Demand[i] > 0).ToList();
            var none = Enumerable.Range(0, 3).Count(i => g.Supply[i] == 0 && g.Demand[i] == 0);
            if (has.Count > 0 && need.Count > 0 && has.Count + need.Count + none == 3)
            {
                g.Supply[need[0]] = has.Sum(i => g.Supply[i] - mine.Sum(l => l.Supply[i]));
                foreach (var i in has) { g.Supply[i] = 0; g.Demand[i] = 0; }
            }
            foreach (var l in mine) l.Supply = new decimal[3];
        }
    }
}

/// <summary>
/// Thuật toán phân bổ VIN cho xe — `DMS40_Auto_MapVIN_ProcessX_Demand1/Demand2` (`0.20.MapVIN.cs:2064`, `:26572`) và các bản
/// SONG, NewSpec, NewDealer, Special, SONGFirst, BO (`zTemp.0.20.MapVIN.cs`, `0.20.MapVIN.2024.cs`). Chạy thuần trong bộ nhớ.
/// </summary>
public sealed class MapVinAllocator
{
    /// <summary>`Default_QtyMaxQuota`: đại lý và spec không có dòng hạn mức thì coi như không giới hạn.</summary>
    private const decimal NoLimit = 10000m;

    public required MapVinKind Kind { get; init; }
    public required DateTime Today { get; init; }
    public required List<MapVinCar> Cars { get; init; }
    public required List<MapVinStock> Vins { get; init; }
    public required IReadOnlyCollection<string> Storages { get; init; }
    /// <summary>(đại lý, kho, model): true = kho riêng, false = kho chung, null = đại lý không lấy xe ở kho này.</summary>
    public required Func<string, string, string, bool?> IsLocal { get; init; }
    /// <summary>`Mst_CarSpec.QuotaDate` theo spec.</summary>
    public Dictionary<string, DateTime> QuotaDates { get; init; } = new();
    /// <summary>Hạn mức còn lại; bị trừ khi spec đã đến ngày áp hạn mức.</summary>
    public Dictionary<(string Dealer, string Spec), decimal> Quota { get; init; } = new();
    /// <summary>null khi không bật phân phối nguồn cung theo miền.</summary>
    public List<MapVinRegionSum>? LocalSums { get; init; }
    public List<MapVinRegionSum>? GlobalSums { get; init; }
    /// <summary>Số xe còn được map theo (đại lý, model); không có dòng thì không chặn.</summary>
    public Dictionary<(string Dealer, string Model), decimal> BoRemain { get; init; } = new();
    /// <summary>Vòng đã chạy, giữ qua các lượt (`Auto_MapVIN_MapRoundSpec`).</summary>
    public HashSet<MapVinRoundKey> Rounds { get; init; } = [];
    public List<MapVinRoundKey> NewRounds { get; } = [];
    /// <summary>Xe duyệt 0..7 ngày dùng để chạy thử (`Auto_MapVIN_D2Plan_Car_Car`), phải là đối tượng riêng với <see cref="Cars"/>.</summary>
    public List<MapVinCar> PlanCars { get; init; } = [];
    /// <summary>Mọi xe của các đơn, đã hoặc chưa map, để tính tỷ trọng DEMAND2 và số đã map.</summary>
    public List<MapVinCar> OrderCars { get; init; } = [];
    /// <summary>Số xe tối đa theo (ngày duyệt, spec) cho NewSpec và NewDealer; null = không có dòng khai báo.</summary>
    public Func<DateTime, string, decimal?>? MaxPerDealer { get; init; }

    private readonly HashSet<MapVinRoundKey> _planRounds = [];
    private readonly Dictionary<(DateTime Date, string Dealer, string Spec, string Model, string Color), int> _limitRank = new();

    private sealed record Group(DateTime Date, string Storage, string Spec, string Model, string Color);

    /// <summary>Gán VIN vào `Cars[].Vin`, trừ hạn mức, miền và BO; trả các xe vừa map theo thứ tự map.</summary>
    public List<MapVinCar> Run()
    {
        var mapped = new List<MapVinCar>();
        Process(1, true, mapped);
        Process(1, false, mapped);
        if (Kind is MapVinKind.SongFirst or MapVinKind.Bo) return mapped;
        RankLimits();
        Process(2, true, mapped);
        Process(2, false, mapped);
        return mapped;
    }

    private void Process(int demand, bool local, List<MapVinCar> mapped)
    {
        var sums = local ? LocalSums : GlobalSums;
        var useRegion = sums is not null && Kind is not (MapVinKind.SongFirst or MapVinKind.Bo);
        var wants = Cars.Select(c => (c.Dealer, c.Model, c.Spec)).Distinct().ToList();
        var turns = Storages.SelectMany(s => wants.Where(w => IsLocal(w.Dealer, s, w.Model) == local).Select(w => (Storage: s, w.Spec)))
            .Distinct().OrderBy(x => x.Storage, StringComparer.Ordinal).ThenBy(x => x.Spec, StringComparer.Ordinal).ToList();

        foreach (var (storage, spec) in turns)
        {
            var quotaOn = QuotaDates.TryGetValue(spec, out var quotaDate) && Today.Date >= quotaDate.Date;
            var groups = Waiting(Cars, demand, storage, spec, local)
                .Select(c => new Group(c.ApprovedDate, storage, spec, c.Model, c.Color)).Distinct()
                .OrderBy(g => g.Date).ThenBy(g => g.Model, StringComparer.Ordinal).ThenBy(g => g.Color, StringComparer.Ordinal).ToList();

            foreach (var g in groups)
            {
                MapVinRegionSum? region = null;
                if (useRegion)
                {
                    region = sums!.FirstOrDefault(r => (!local || r.Storage == storage) && r.Spec == spec && r.Model == g.Model && r.Color == g.Color);
                    if (region is null || region.Supply.Sum() <= 0) continue;
                }

                // Auto_MapVIN_Car_Car_UpdAppDateX: xe của đại lý mới (DLM) dùng ngày của nhóm đang chạy.
                if (Kind is not (MapVinKind.NewDealer or MapVinKind.SongFirst or MapVinKind.Bo))
                    foreach (var c in Cars.Concat(PlanCars).Where(c => c.IsNewDealerPolicy && c.Vin is null && c.Demand == demand
                                 && c.Model == g.Model && c.Spec == spec && c.Color == g.Color))
                        c.ApprovedDate = g.Date;

                var pool = InGroup(Cars, demand, g, local);
                var stock = Vins.Where(v => v.Storage == storage && v.Spec == spec && v.Model == g.Model && v.Color == g.Color).ToList();
                if (pool.Count == 0 || stock.Count == 0) continue;

                var plan = demand == 2 ? Simulate(g, local, region, stock) : null;
                var share = pool.GroupBy(c => c.Dealer)
                    .Select(d => (Dealer: d.Key, Count: d.Count(), Qty: Math.Min(d.Count(), Cap(g, d.Key, quotaOn, plan))))
                    .Where(d => d.Qty > 0)
                    .OrderByDescending(d => d.Count).ThenBy(d => d.Dealer, StringComparer.Ordinal)
                    .Select(d => (d.Dealer, d.Qty)).ToList();

                Share(g, pool, stock, share, region, BoRemain, Rounds, (car, vin, key) =>
                {
                    Vins.Remove(vin);
                    NewRounds.Add(key);
                    mapped.Add(car);
                    if (quotaOn && Quota.TryGetValue((car.Dealer, spec), out var q)) Quota[(car.Dealer, spec)] = q - 1;
                });
            }
        }
    }

    private decimal Cap(Group g, string dealer, bool quotaOn, Dictionary<string, int>? plan)
    {
        var cap = NoLimit;
        // Bản Normal chưa đến ngày hạn mức thì chỉ lấy theo cầu; các bản khác luôn so với hạn mức.
        if (quotaOn || Kind != MapVinKind.Normal) cap = Quota.GetValueOrDefault((dealer, g.Spec), NoLimit);
        if (Kind is MapVinKind.NewSpec or MapVinKind.NewDealer)
        {
            var done = OrderCars.Count(c => c.HadVin && c.OrderDate == g.Date && c.Dealer == dealer && c.Spec == g.Spec)
                + Cars.Count(c => c.Vin is not null && c.ApprovedDate == g.Date && c.Dealer == dealer && c.Spec == g.Spec);
            var max = MaxPerDealer?.Invoke(g.Date, g.Spec) ?? 0;
            // Đúng nguồn: đã vượt mức thì mất dòng QtyMap, NewSpec về 0 còn NewDealer về mặc định 10000 (zTemp:20499/20563, 38955/39019).
            var left = done <= max ? max - done : Kind == MapVinKind.NewSpec ? 0 : NoLimit;
            cap = Math.Min(cap, left);
        }
        if (plan is not null) cap = Math.Min(cap, plan.GetValueOrDefault(dealer));
        return cap;
    }

    /// <summary>Chia vòng: mỗi vòng mỗi đại lý một xe, bỏ qua vòng đã ghi nhận ở lượt trước.</summary>
    private static void Share(Group g, List<MapVinCar> pool, List<MapVinStock> stock, List<(string Dealer, decimal Qty)> order,
        MapVinRegionSum? region, Dictionary<(string Dealer, string Model), decimal> bo, HashSet<MapVinRoundKey> rounds,
        Action<MapVinCar, MapVinStock, MapVinRoundKey> onMap)
    {
        var left = order.ToDictionary(o => o.Dealer, o => o.Qty);
        var cars = pool.GroupBy(c => c.Dealer).ToDictionary(d => d.Key, d => new Queue<MapVinCar>(
            d.OrderBy(c => c.CreatedDate).ThenBy(c => c.CarId, StringComparer.Ordinal)));
        var vins = new Queue<MapVinStock>(stock.OrderBy(v => v.ProductionMonth, StringComparer.Ordinal)
            .ThenBy(v => v.StoreDate).ThenBy(v => v.Vin, StringComparer.Ordinal));
        var demand = pool.Count;

        for (var round = 1; demand > 0 && vins.Count > 0; round++)
        {
            var stuck = 0;
            foreach (var (dealer, _) in order)
            {
                if (demand == 0 || vins.Count == 0) break;
                var area = region is null ? -1 : MapVinRegion.Index(cars[dealer].TryPeek(out var next) ? next.Area : pool.First(c => c.Dealer == dealer).Area);
                var boKey = (dealer, g.Model);
                var hasBo = bo.TryGetValue(boKey, out var boLeft);
                if (left[dealer] < 1 || (area >= 0 && region!.Supply[area] <= 0) || (hasBo && boLeft <= 0)) { stuck++; continue; }

                var key = new MapVinRoundKey(g.Date, dealer, g.Spec, g.Model, g.Color, round);
                if (!rounds.Add(key)) continue;

                var car = cars[dealer].Dequeue();
                car.Vin = vins.Dequeue();
                left[dealer]--;
                demand--;
                if (area >= 0) { region!.Supply[area]--; region.Demand[area]--; }
                if (hasBo) bo[boKey] = boLeft - 1;
                onMap(car, car.Vin, key);
            }
            if (stuck == order.Count || left.Values.All(v => v < 1)) break;
        }
    }

    /// <summary>`..._Demand2PlanForEachByArea` (`0.20.MapVIN.cs:22522`): chạy thử trên bản sao để ra trần mỗi đại lý.</summary>
    private Dictionary<string, int> Simulate(Group g, bool local, MapVinRegionSum? region, List<MapVinStock> stock)
    {
        var used = PlanCars.Where(c => c.Vin is not null).Select(c => c.Vin!.Id).ToHashSet();
        var pool = InGroup(PlanCars, 2, g, local);
        var order = pool.GroupBy(c => c.Dealer).Select(d => (Dealer: d.Key, Qty: Math.Min(d.Count(), NoLimit)))
            .OrderBy(d => _limitRank.GetValueOrDefault((g.Date, d.Dealer, g.Spec, g.Model, g.Color)))
            .ThenBy(d => d.Dealer, StringComparer.Ordinal).ToList();
        var copy = region is null ? null : new MapVinRegionSum { Supply = [.. region.Supply], Demand = [.. region.Demand] };
        var result = new Dictionary<string, int>();
        Share(g, pool, stock.Where(v => !used.Contains(v.Id)).ToList(), order, copy, new(BoRemain), _planRounds,
            (car, _, _) => result[car.Dealer] = result.GetValueOrDefault(car.Dealer) + 1);
        return result;
    }

    /// <summary>`Auto_MapVIN_D2Limit_GetAndSaveX` (`zTemp:73609`): xếp hạng đại lý theo vòng cao nhất tăng dần rồi tỷ trọng giảm dần.</summary>
    private void RankLimits()
    {
        var dates = Cars.Where(c => c.Demand == 2).Select(c => c.OrderDate).ToHashSet();
        var top = Rounds.GroupBy(r => (r.ApprovedDate, r.Dealer, r.Spec, r.Model, r.Color)).ToDictionary(x => x.Key, x => x.Max(r => r.Idx));
        foreach (var grp in OrderCars.Where(c => dates.Contains(c.OrderDate)).GroupBy(c => (c.OrderDate, c.Spec, c.Model, c.Color)))
        {
            var (date, spec, model, color) = grp.Key;
            var rows = grp.GroupBy(c => c.Dealer).Select(d => (Dealer: d.Key, Count: d.Count(),
                Idx: top.GetValueOrDefault((date, d.Key, spec, model, color)))).ToList();
            foreach (var r in rows)
                _limitRank[(date, r.Dealer, spec, model, color)] =
                    1 + rows.Count(o => o.Idx < r.Idx || (o.Idx == r.Idx && o.Count > r.Count));
        }
    }

    private IEnumerable<MapVinCar> Waiting(List<MapVinCar> cars, int demand, string storage, string spec, bool local) =>
        cars.Where(c => c.Vin is null && c.Demand == demand && c.Spec == spec && IsLocal(c.Dealer, storage, c.Model) == local);

    private List<MapVinCar> InGroup(List<MapVinCar> cars, int demand, Group g, bool local) =>
        Waiting(cars, demand, g.Storage, g.Spec, local).Where(c => c.ApprovedDate == g.Date && c.Model == g.Model && c.Color == g.Color).ToList();
}

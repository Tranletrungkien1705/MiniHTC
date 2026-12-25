namespace MiniHTC.Modules.Legacy;

/// <summary>Một dòng nhu cầu (`DMS40_Ord_SalesOrderRoot_ApprDemand`): phần chưa duyệt của một dòng đơn gốc.</summary>
public sealed class SoDemandLine
{
    public string SorCode { get; init; } = "";
    public string DealerCode { get; init; } = "";
    public string ModelCode { get; init; } = "";
    public string SpecCode { get; init; } = "";
    public string ColorCode { get; init; } = "";
    public DateTime LudTime { get; init; }
    public decimal UnitPriceInit { get; init; }
    public string? Remark { get; init; }
    public int QtyInit { get; init; }
    public int QtyProcess1 { get; set; }
    public int QtyProcess2 { get; set; }
    public int QtyProcess3 { get; set; }
    public int QtyApproved => QtyProcess1 + QtyProcess2 + QtyProcess3;
    public int QtyRemain => QtyInit - QtyApproved;
}

/// <summary>Một dòng cung. Vòng 1 có mã màu; vòng 2 (bộ linh kiện CKD) để trống mã màu.</summary>
public sealed class SoSupplyLine(string modelCode, string specCode, string? colorCode, int qty)
{
    public string ModelCode => modelCode;
    public string SpecCode => specCode;
    public string? ColorCode => colorCode;
    public int QtyRemain { get; set; } = qty;
}

/// <summary>
/// Thuật toán phân bổ cung - cầu của `DMS40_Ord_SalesOrderRoot_ApprAuto_New20210522`
/// (2010.HTC `DMS40/0.30.Order.cs`: ApprSupply1 :357, ApprSupply2 :4539, ApprSupply3 :8824;
/// ApprTemp `DMS40/zTemp.0.30.Order.cs:7685`). Không chạm DB.
/// </summary>
/// <param name="caps">Số còn được duyệt theo (đại lý, model) — `ApprTemp.QtyRemain`; không có khóa là không giới hạn.</param>
/// <param name="floorCache">(đại lý, spec) đã được chia 1 xe tối thiểu trong tháng — `ApprCacheFloor`.</param>
public sealed class Dms40SoAutoAllocator(
    IReadOnlyList<SoDemandLine> demands,
    Dictionary<(string Dealer, string Model), int> caps,
    HashSet<(string Dealer, string Spec)> floorCache)
{
    /// <summary>Các suất tối thiểu vừa chia trong lượt này, cần lưu lại cho lượt sau cùng tháng.</summary>
    public List<(string Dealer, string Spec)> NewFloors { get; } = [];

    /// <summary>Khung giờ lưu đơn gốc [từ, đến): ngày 06 đến hết ngày 05 tháng sau; Rule2A, Rule3, RuleCancel lùi thêm một tháng.</summary>
    public static (DateTime From, DateTime To) Window(string rule, DateTime now)
    {
        var to = new DateTime(now.Year, now.Month, 6).AddMonths(rule is "Rule1" or "Rule2" ? 0 : -1);
        return (to.AddMonths(-1), to);
    }

    /// <summary>Ngày duyệt ghi trên đơn bán: Rule1 ngày 08, Rule2 ngày 18, Rule2A và Rule3 ngày 05.</summary>
    public static DateTime ApprovedDate(string rule, DateTime now) =>
        new(now.Year, now.Month, rule switch { "Rule1" => 8, "Rule2" => 18, _ => 5 });

    /// <summary>
    /// `QtyCanAppr` = phần nguyên của (ngưỡng bán hàng − tồn kho / bán bình quân tháng) × bán bình quân tháng.
    /// Bình quân tính từ sau tháng bán lẻ đầu tiên tới hết tháng trước, tối đa 12 tháng.
    /// </summary>
    public static int QtyCanAppr(DateTime now, DateTime firstDealDate, int stock, double threshold, IEnumerable<DateTime> saleDates)
    {
        var lastMonth = new DateTime(now.Year, now.Month, 1).AddMonths(-1);
        var months = Math.Min((lastMonth.Year - firstDealDate.Year) * 12 + lastMonth.Month - firstDealDate.Month, 12);
        var from = lastMonth.AddMonths(1 - months);
        var total = saleDates.Count(d => d >= from && d < lastMonth.AddMonths(1));
        var avg = months == 0 ? 0 : (double)total / months;
        var stockMonths = avg == 0 ? 0 : stock / avg;
        return (int)Math.Truncate((threshold - stockMonths) * avg);
    }

    /// <summary>Cung vòng 2: vòng 1 âm (đã nợ xe) thì trừ phần nợ vào số bộ linh kiện.</summary>
    public static int Supply2Qty(decimal supply1Total, decimal kitQty) =>
        (int)(supply1Total < 0 ? Math.Max(supply1Total + kitQty, 0) : kitQty);

    /// <summary>Vòng 1: xe thật và xe sắp về, khớp Model + Spec + Màu.</summary>
    public void AllocateSupply1(IEnumerable<SoSupplyLine> supplies) => Allocate(supplies, round1: true);

    /// <summary>Vòng 2: bộ linh kiện CKD, khớp Model + Spec (không phân biệt màu).</summary>
    public void AllocateSupply2(IEnumerable<SoSupplyLine> supplies) => Allocate(supplies, round1: false);

    /// <summary>Rule3: không xét cung, chỉ duyệt tới số tối đa theo (đại lý, model); ưu tiên màu rồi spec có nhu cầu lớn.</summary>
    public void AllocateByCap()
    {
        foreach (var ((dealer, model), cap) in caps.Where(c => c.Value > 0).OrderBy(c => c.Key.Model, StringComparer.Ordinal).ThenBy(c => c.Key.Dealer, StringComparer.Ordinal).ToList())
        {
            var can = cap;
            var lines = demands.Where(d => d.DealerCode == dealer && d.ModelCode == model && d.QtyRemain > 0).ToList();
            var byColor = lines.GroupBy(d => d.ColorCode).ToDictionary(g => g.Key, g => g.Sum(d => d.QtyRemain));
            var bySpec = lines.GroupBy(d => (d.ColorCode, d.SpecCode)).ToDictionary(g => g.Key, g => g.Sum(d => d.QtyRemain));
            foreach (var line in lines.OrderByDescending(d => byColor[d.ColorCode]).ThenByDescending(d => bySpec[(d.ColorCode, d.SpecCode)]).ThenBy(d => d.LudTime).ToList())
            {
                var qty = Math.Min(can, line.QtyRemain);
                line.QtyProcess3 += qty;
                can -= qty;
                if (can <= 0) break;
            }
        }
    }

    private void Allocate(IEnumerable<SoSupplyLine> supplies, bool round1)
    {
        foreach (var supply in supplies.Where(s => s.QtyRemain > 0).OrderByDescending(s => s.QtyRemain)
                     .ThenBy(s => s.ModelCode, StringComparer.Ordinal).ThenBy(s => s.SpecCode, StringComparer.Ordinal).ThenBy(s => s.ColorCode, StringComparer.Ordinal).ToList())
        {
            var lines = demands.Where(d => d.QtyRemain > 0 && d.ModelCode == supply.ModelCode && d.SpecCode == supply.SpecCode
                    && (!round1 || d.ColorCode == supply.ColorCode))
                .OrderBy(d => d.LudTime).ThenBy(d => d.ColorCode, StringComparer.Ordinal).ThenBy(d => d.SorCode, StringComparer.Ordinal).ToList();
            bool More() => supply.QtyRemain > 0 && lines.Exists(l => l.QtyRemain > 0);
            if (!More()) continue;

            if (lines.Sum(l => l.QtyRemain) <= supply.QtyRemain) { FillAll(supply, lines, round1); continue; }
            FillFloor(supply, lines, round1);
            if (More()) FillProportional(supply, lines, round1);
            if (More()) FillRoundRobin(supply, lines, round1);
        }
    }

    // 2.2.1.a: mỗi đại lý chưa có suất tối thiểu trong tháng được 1 xe, đại lý cần nhiều được trước.
    private void FillFloor(SoSupplyLine supply, List<SoDemandLine> lines, bool round1)
    {
        foreach (var (dealer, _) in Dealers(lines))
        {
            if (floorCache.Contains((dealer, supply.SpecCode)) || !CapOpen(dealer, supply.ModelCode)) continue;
            if (!FillOne(supply, lines.Find(l => l.DealerCode == dealer && l.QtyRemain > 0), round1)) break;
            floorCache.Add((dealer, supply.SpecCode));
            NewFloors.Add((dealer, supply.SpecCode));
        }
    }

    // 2.2.2.a: chia theo tỉ lệ nhu cầu, làm tròn xuống, không vượt số tối đa của (đại lý, model).
    private void FillProportional(SoSupplyLine supply, List<SoDemandLine> lines, bool round1)
    {
        // Vòng 2 lấy dòng có nhu cầu ban đầu lớn nhất trước, vòng 1 lấy dòng lưu sớm nhất trước.
        var order = round1 ? lines : lines.OrderByDescending(l => l.QtyInit).ToList();
        foreach (var (dealer, share) in Shares(supply, lines))
        {
            var qty = caps.TryGetValue((dealer, supply.ModelCode), out var cap) ? Math.Min(cap, share) : share;
            for (var i = 0; i < qty; i++)
                if (!FillOne(supply, order.Find(l => l.DealerCode == dealer && l.QtyRemain > 0), round1)) break;
        }
    }

    // 2.2.2.b: tính lại tỉ lệ, trả lần lượt mỗi đại lý 1 xe từ cao xuống thấp.
    private void FillRoundRobin(SoSupplyLine supply, List<SoDemandLine> lines, bool round1)
    {
        var dealers = Shares(supply, lines).Where(d => d.Qty > 0 && CapOpen(d.Dealer, supply.ModelCode)).ToList();
        var left = Math.Min(dealers.Sum(d => d.Qty), supply.QtyRemain);
        while (left > 0)
        {
            var before = left;
            foreach (var (dealer, _) in dealers)
            {
                if (CapOpen(dealer, supply.ModelCode) && FillOne(supply, lines.Find(l => l.DealerCode == dealer && l.QtyRemain > 0), round1)) left--;
                if (left <= 0) break;
            }
            // Nguồn lặp vô hạn khi mọi đại lý đã chạm số tối đa; ở đây dừng khi hết một lượt không chia được xe nào.
            if (left == before) break;
        }
    }

    // Cung đủ cho cầu: duyệt hết. Nguồn đếm theo đại lý chưa chạm số tối đa nhưng lấy dòng lưu sớm nhất của BẤT KỲ đại lý nào
    // (điều kiện DealerCode bị tắt ở `0.30.Order.cs:4132` và `:8423`); giữ đúng như vậy.
    private void FillAll(SoSupplyLine supply, List<SoDemandLine> lines, bool round1)
    {
        foreach (var (_, qty) in Dealers(lines).Where(d => CapOpen(d.Dealer, supply.ModelCode)).ToList())
            for (var i = 0; i < qty; i++)
                FillOne(supply, lines.Find(l => l.QtyRemain > 0), round1);
    }

    private bool FillOne(SoSupplyLine supply, SoDemandLine? line, bool round1)
    {
        if (line is null || supply.QtyRemain <= 0) return false;
        if (round1) line.QtyProcess1++; else line.QtyProcess2++;
        supply.QtyRemain--;
        var key = (line.DealerCode, line.ModelCode);
        if (caps.TryGetValue(key, out var cap)) caps[key] = cap - 1;
        return true;
    }

    private bool CapOpen(string dealer, string model) => !caps.TryGetValue((dealer, model), out var cap) || cap > 0;

    private static List<(string Dealer, int Qty)> Dealers(List<SoDemandLine> lines) =>
        lines.GroupBy(l => l.DealerCode).Select(g => (Dealer: g.Key, Qty: g.Sum(l => l.QtyRemain))).Where(d => d.Qty > 0)
            .OrderByDescending(d => d.Qty).ThenBy(d => d.Dealer, StringComparer.Ordinal).ToList();

    private static List<(string Dealer, int Qty)> Shares(SoSupplyLine supply, List<SoDemandLine> lines)
    {
        var ratio = (double)supply.QtyRemain / lines.Sum(l => l.QtyRemain);
        return Dealers(lines).Select(d => (d.Dealer, Qty: (int)Math.Floor(ratio * d.Qty))).ToList();
    }
}

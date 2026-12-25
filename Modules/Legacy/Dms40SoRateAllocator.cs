namespace MiniHTC.Modules.Legacy;

/// <summary>
/// Phân bổ duyệt đơn gốc theo tỉ lệ duyệt tối đa của (đại lý, model) — `DMS40_Ord_SalesOrderRoot_RateAppr_ProcessX_New20190722`
/// (2010.HTC `DataWH/Biz.HTC.WH.My.cs:24337-25367`). Không chạm DB; số chia ghi vào <see cref="SoDemandLine.QtyProcess1"/>.
/// </summary>
public static class Dms40SoRateAllocator
{
    /// <summary>`TConst.D4OSORAType` của lượt duyệt theo tỉ lệ (Const.Main.DMS40.cs:244).</summary>
    public const string Rule = "RULEAPPRRATE";

    /// <summary>
    /// Số xe cần duyệt = round((tỉ lệ tối đa − tỉ lệ đã duyệt) / 100 × tổng yêu cầu). Nhân trước rồi mới chia để số lẻ .5 không lệch.
    /// Đã đạt hoặc vượt tỉ lệ tối đa thì 0.
    /// </summary>
    public static int QtyToApprove(decimal requested, decimal approved, decimal rateMax) =>
        requested <= 0 ? 0 : (int)Math.Max(Math.Round(rateMax * requested / 100m - approved, 0, MidpointRounding.AwayFromZero), 0);

    /// <param name="totals">Tổng yêu cầu và tổng đã duyệt theo (đại lý, model, spec), tính cả dòng đã duyệt đủ.</param>
    /// <param name="rateMax">Tỉ lệ duyệt tối đa theo (đại lý, model); cặp chưa thiết lập thì không duyệt.</param>
    public static void Allocate(IReadOnlyList<SoDemandLine> demands,
        IReadOnlyDictionary<(string Dealer, string Model, string Spec), (decimal Requested, decimal Approved)> totals,
        IReadOnlyDictionary<(string Dealer, string Model), decimal> rateMax)
    {
        foreach (var g in demands.Where(d => d.QtyRemain > 0).GroupBy(d => (d.DealerCode, d.ModelCode, d.SpecCode)).ToList())
        {
            if (!rateMax.TryGetValue((g.Key.DealerCode, g.Key.ModelCode), out var max) || !totals.TryGetValue(g.Key, out var total)) continue;
            var need = QtyToApprove(total.Requested, total.Approved, max);
            if (need == 0) continue;

            // Chia cho từng màu theo tỉ trọng nhu cầu còn lại, làm tròn từng màu.
            var remain = g.Sum(d => d.QtyRemain);
            foreach (var color in g.GroupBy(d => d.ColorCode).ToList())
            {
                var share = (int)Math.Round((decimal)color.Sum(d => d.QtyRemain) * need / remain, 0, MidpointRounding.AwayFromZero);
                foreach (var line in color.OrderBy(d => d.LudTime).ToList())
                {
                    line.QtyProcess1 += Math.Min(share, line.QtyInit);
                    // Đúng nguồn (:25218-25231): chỉ trừ khi số chia LỚN HƠN nhu cầu của đơn; bằng hoặc nhỏ hơn thì đơn sau
                    // vẫn nhận lại nguyên số đó, nên nhiều đơn cùng màu có thể vượt tỉ lệ tối đa.
                    if (share > line.QtyInit) share -= line.QtyInit;
                }
            }
        }
    }
}

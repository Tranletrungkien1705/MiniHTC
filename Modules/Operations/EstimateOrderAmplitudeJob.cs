using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Services;

/// <summary>Một dòng so sánh (đại lý, model): số dự kiến, số đặt thật, tỉ lệ lệch và cờ hủy.</summary>
public sealed record EstimateAmplitudeRow(string DealerCode, string ModelCode, decimal? AmplitudeOrdMax, decimal? EstimateQty, decimal? RequestedQty, decimal RateApprCalc, bool FlagCancel);

public sealed record EstimateAmplitudeResult(IReadOnlyList<EstimateAmplitudeRow> Rows, IReadOnlyList<string> CancelledRoots);

/// <summary>
/// Job đối chiếu đặt hàng dự kiến ngày 06 — `JobAuto_Plan_EstimateOrderX` (2010.HTC `DataWH/BizHTC.zTemp.cs:48366-49010`)
/// và `DMS40_Ord_SalesOrderRoot_CancelAllX` (`Biz.HTC.WH.cs:76759`): đại lý có bất kỳ model nào đặt lệch dự kiến quá
/// biên độ thì HỦY mọi đơn gốc trong khung của đại lý đó. Job không duyệt phiếu dự kiến.
/// Chạy trong giao dịch của nơi gọi; nơi gọi lưu thay đổi.
/// </summary>
public static class EstimateOrderAmplitudeJob
{
    public static decimal RateCalc(decimal? estimate, decimal? requested) =>
        estimate is null or 0m ? 0m : Math.Round(((estimate ?? 0m) - (requested ?? 0m)) * 100m / estimate.Value, 1, MidpointRounding.AwayFromZero);

    /// <summary>Thiếu biên độ, thiếu dự kiến hoặc thiếu đơn đặt thì không hủy; dự kiến 0 mà có đặt thì hủy.</summary>
    public static bool IsCancelled(decimal? amplitudeOrdMax, decimal? estimate, decimal? requested) =>
        amplitudeOrdMax is not null && estimate is not null && requested is not null
        && ((estimate == 0m && requested != 0m) || amplitudeOrdMax < Math.Abs(RateCalc(estimate, requested)));

    public static async Task<EstimateAmplitudeResult> RunAsync(AppDbContext db, Guid orgId, string who, DateTime now)
    {
        var to = new DateTime(now.Year, now.Month, 6);
        var from = to.AddMonths(-1);
        var dealers = (await db.Dealers.AsNoTracking().Where(d => d.OrgId == orgId && d.FlagAutoSOAppr == "1" && d.FlagActive == "1")
            .Select(d => d.DealerCode).ToListAsync()).Select(Up).ToHashSet();

        // shortcut: đơn gốc của Mini không có CreateDTime riêng, dùng CreatedAt; đổi khi có cột đó.
        var roots = (await db.Dms40SoRoots.AsTracking().Where(r => r.OrgId == orgId && r.Status == "P" && (r.SOType == "P" || r.SOType == "Plan")
                && r.CreatedAt >= from && r.CreatedAt < to).OrderBy(r => r.SORCode).ToListAsync())
            .Where(r => dealers.Contains(Up(r.DealerCode))).ToList();
        var rootDealer = roots.ToDictionary(r => r.Id, r => Up(r.DealerCode));
        var ids = roots.Select(r => r.Id).ToList();
        var details = await db.Dms40SoRootDetails.AsTracking().Where(d => d.OrgId == orgId && ids.Contains(d.SoRootId)).ToListAsync();
        var requested = details.GroupBy(d => (Dealer: rootDealer[d.SoRootId], Model: Up(d.ModelCode)))
            .ToDictionary(g => g.Key, g => (decimal?)g.Sum(d => d.RequestedQuantity));

        var month = from.ToString("yyyy-MM");
        var estimate = (await (from l in db.EstimateOrderLines
                               join o in db.EstimateOrders on l.EstimateOrderId equals o.Id
                               where l.OrgId == orgId && o.OrgId == orgId && o.Status == "A2" && o.MonthEstimate != null && o.MonthEstimate.StartsWith(month)
                               select new { o.DealerCode, l.ModelCode, l.QtyEOrdN1 }).ToListAsync())
            .Where(x => dealers.Contains(Up(x.DealerCode)))
            .GroupBy(x => (Dealer: Up(x.DealerCode), Model: Up(x.ModelCode))).ToDictionary(g => g.Key, g => (decimal?)g.Sum(x => x.QtyEOrdN1));
        var amplitude = (await db.AmplitudeApprOrds.AsNoTracking().Where(a => a.OrgId == orgId).ToListAsync())
            .GroupBy(a => (Dealer: Up(a.DealerCode), Model: Up(a.ModelCode))).ToDictionary(g => g.Key, g => g.First().AmplitudeOrdMax);

        var rows = requested.Keys.Union(estimate.Keys).Union(amplitude.Keys).OrderBy(k => k.Dealer, StringComparer.Ordinal).ThenBy(k => k.Model, StringComparer.Ordinal)
            .Select(k =>
            {
                var (max, est, req) = (amplitude.GetValueOrDefault(k), estimate.GetValueOrDefault(k), requested.GetValueOrDefault(k));
                return new EstimateAmplitudeRow(k.Dealer, k.Model, max, est, req, RateCalc(est, req), IsCancelled(max, est, req));
            }).ToList();

        // Nguồn hủy theo ĐẠI LÝ, không theo model (điều kiện model trong nguồn đã bị bỏ).
        var over = rows.Where(r => r.FlagCancel).Select(r => r.DealerCode).ToHashSet();
        var cancelled = roots.Where(r => over.Contains(rootDealer[r.Id])).ToList();
        var cancelledIds = cancelled.Select(r => r.Id).ToHashSet();
        foreach (var r in cancelled) { r.Status = "C"; r.CancelDTime = now; r.CancelBy = who; r.LogLUDateTime = now; r.LogLUBy = who; }
        foreach (var d in details.Where(d => cancelledIds.Contains(d.SoRootId))) { d.SORStatusDtl = "C"; d.LogLUDateTime = now; d.LogLUBy = who; }
        return new(rows, cancelled.Select(r => r.SORCode).ToList());
    }

    private static string Up(string? s) => (s ?? "").Trim().ToUpperInvariant();
}

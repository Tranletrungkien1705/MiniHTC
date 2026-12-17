using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Services;

namespace MiniHTC.Services;

/// <summary>
/// Wave 10 — 13 báo cáo cuối trước FINAL (DMSCarSv 4 + Bảo lãnh/Ngân hàng 5 + Đặt hàng/Kế hoạch HTC 4).
/// Nguồn đối chiếu 1:1: TERP.BizCarSv &amp; TERP.BizHTC (ERP.V15.DataWH.Release.20220125), 0 dòng Program.cs.
/// </summary>
public static class ReportModuleWave10Endpoints
{
    private static readonly HashSet<string> OilPartCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "D001", "D002", "D003", "D004", "D005", "D006", "D007", "D008", "0510000441", "0520000611"
    };

    private static async Task<(bool isHtc, string? userDealer)> ResolveDealerScopeAsync(
        AppDbContext db, Guid orgId, ClaimsPrincipal user, string? explicitUserDealer)
    {
        var role = (user.FindFirstValue(ClaimTypes.Role) ?? user.FindFirstValue("role") ?? "").Trim().ToLowerInvariant();
        var claimDealer = (user.FindFirstValue("dealer")
            ?? user.FindFirstValue("DealerCode")
            ?? user.FindFirstValue("dealer_code")
            ?? user.FindFirstValue("dealerCode")
            ?? "").Trim();
        var expDealer = (explicitUserDealer ?? "").Trim();

        static bool IsHtcCode(string code) =>
            string.Equals(code, "HTC", StringComparison.OrdinalIgnoreCase)
            || string.Equals(code, "HTC.PUBLIC", StringComparison.OrdinalIgnoreCase);

        var isAdminOrHtcRole = role is "admin" or "htc" or "htc_staff" or "staff" or "manager";

        if (!string.IsNullOrEmpty(expDealer))
        {
            if (IsHtcCode(expDealer))
                return (isAdminOrHtcRole || IsHtcCode(claimDealer))
                    ? (true, null)
                    : (false, string.IsNullOrEmpty(claimDealer) ? "__NONE__" : claimDealer);

            var isDirectExp = await db.Dealers.AsNoTracking()
                .AnyAsync(d => d.OrgId == orgId && d.DealerCode == expDealer && d.FlagDirect == "1");
            if (isDirectExp && (isAdminOrHtcRole || string.Equals(claimDealer, expDealer, StringComparison.OrdinalIgnoreCase)))
                return (true, null);

            if (isAdminOrHtcRole)
                return (false, expDealer);
        }

        if (isAdminOrHtcRole)
            return (true, null);

        var eff = !string.IsNullOrEmpty(claimDealer) ? claimDealer : expDealer;
        if (string.IsNullOrEmpty(eff))
            return (false, "__NONE__");

        if (IsHtcCode(eff))
            return (true, null);

        var isDirectClaim = await db.Dealers.AsNoTracking()
            .AnyAsync(d => d.OrgId == orgId && d.DealerCode == eff && d.FlagDirect == "1");
        return isDirectClaim ? (true, null) : (false, eff);
    }

    private static IResult? GuardDealerScope(bool isHtc, string? effUserDealer, string? requestedDealer, string errNs)
    {
        if (isHtc) return null;
        var safeNs = string.Equals(errNs, "ErrCarSv_WH", StringComparison.OrdinalIgnoreCase) ? "ErrCarSv" : errNs;
        if (string.IsNullOrEmpty(effUserDealer) || effUserDealer == "__NONE__")
            return Results.Json(new { error = $"{safeNs}.CommonAppData_MstDealerCannotAccess", message = "Không xác định được phạm vi đại lý của người dùng." }, statusCode: 403);
        if (!string.IsNullOrWhiteSpace(requestedDealer) && !string.Equals(requestedDealer.Trim(), effUserDealer, StringComparison.OrdinalIgnoreCase))
            return Results.Json(new { error = $"{safeNs}.CommonAppData_MstDealerCannotAccess", message = $"Đại lý {effUserDealer} không có quyền truy cập dữ liệu của đại lý {requestedDealer}." }, statusCode: 403);
        return null;
    }

    private static IResult? GuardHtcOnly(bool isHtc, string? effUserDealer, string errNs)
    {
        if (isHtc && string.IsNullOrEmpty(effUserDealer)) return null;
        var safeNs = string.Equals(errNs, "ErrCarSv_WH", StringComparison.OrdinalIgnoreCase) ? "ErrCarSv" : errNs;
        return Results.Json(new { error = $"{safeNs}.CommonAppData_MstDealerCannotAccess", message = "Chức năng chỉ dành cho tài khoản HTC." }, statusCode: 403);
    }

    private static IResult CsvResult(string fileName, string[] headers, IEnumerable<object?[]> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", headers.Select(EscapeCsv)));
        foreach (var r in rows)
            sb.AppendLine(string.Join(",", r.Select(v => EscapeCsv(v?.ToString() ?? ""))));
        var bytes = new UTF8Encoding(true).GetBytes(sb.ToString());
        return Results.File(bytes, "text/csv; charset=utf-8", fileName);
    }

    private static string EscapeCsv(string s)
    {
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }

    private static bool TryParseDate(string? s, out DateTime dt)
    {
        dt = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        return DateTime.TryParseExact(s.Trim(), new[] { "yyyy-MM-dd", "yyyy/MM/dd", "dd/MM/yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)
            || DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out dt);
    }

    private static bool TryParseMonth(string? s, out DateTime monthStart)
    {
        monthStart = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        if (DateTime.TryParseExact(s.Trim(), new[] { "yyyy-MM", "yyyy/MM" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            monthStart = new DateTime(parsed.Year, parsed.Month, 1);
            return true;
        }
        return false;
    }

    private static List<string> EnumerateMonths(DateTime fromMonth, DateTime toMonth)
    {
        var list = new List<string>();
        var cur = new DateTime(fromMonth.Year, fromMonth.Month, 1);
        var end = new DateTime(toMonth.Year, toMonth.Month, 1);
        while (cur <= end && list.Count < 48)
        {
            list.Add(cur.ToString("yyyy-MM", CultureInfo.InvariantCulture));
            cur = cur.AddMonths(1);
        }
        return list;
    }

    private static string CleanBankParent(string? bankCode, Dictionary<string, MstBank> bankMap)
    {
        if (string.IsNullOrWhiteSpace(bankCode)) return "OTHER";
        var key = bankCode.Trim();
        if (bankMap.TryGetValue(key, out var mb) && !string.IsNullOrWhiteSpace(mb.BankCodeParent))
            return mb.BankCodeParent.Trim();
        return key;
    }

    private static bool CheckWhFlag(string? checkWH) =>
        string.Equals(checkWH, "1", StringComparison.OrdinalIgnoreCase)
        || string.Equals(checkWH, "true", StringComparison.OrdinalIgnoreCase);

    public static void MapReportWave10Endpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/mod/reports").RequireAuthorization();

        // =========================================================================
        // 1. FrmReportCamMarketingHTC — Rpt_SerCamMarketingHTC_Summary / _WH
        // =========================================================================
        static async Task<(IResult? err, object? payload, List<CamMarketingSummaryRow>? rows)> RunCamMarketingHtcAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? camMarketingNo, string? dealerCode, string? fromDate, string? toDate, string? checkWH, string? userDealerCode)
        {
            var isWh = CheckWhFlag(checkWH);
            var errCode = isWh ? "ErrCarSv_WH.Rpt_SerCamMarketingHTC_Summary_WH" : "ErrCarSv.Rpt_SerCamMarketingHTC_Summary";
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, dealerCode, "ErrCarSv") is { } denied)
                return (denied, null, null);

            if (string.IsNullOrWhiteSpace(camMarketingNo))
                return (Results.BadRequest(new { error = errCode, message = "Vui lòng chọn chương trình Marketing HTC (CamMarketingNo)." }), null, null);

            var fromDt = TryParseDate(fromDate, out var f) ? f.Date : new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
            var toDt = TryParseDate(toDate, out var td) ? td.Date.AddDays(1).AddTicks(-1) : DateTime.UtcNow.Date.AddDays(1).AddTicks(-1);
            if (fromDt > toDt)
                return (Results.BadRequest(new { error = errCode, message = "Từ ngày phải nhỏ hơn hoặc bằng đến ngày." }), null, null);

            var targetDealer = !isHtc ? effUserDealer : (string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim());
            var camNo = camMarketingNo.Trim();

            var cam = await db.CampaignMarketings.AsNoTracking()
                .FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CamMarketingNo == camNo);
            var svcCam = cam == null
                ? await db.ServiceCampaigns.AsNoTracking().FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CamNo == camNo)
                : null;
            if (cam == null && svcCam == null)
                return (Results.NotFound(new { error = errCode, message = $"Không tìm thấy chương trình Marketing '{camNo}'." }), null, null);

            var roQ = db.RepairOrders.AsNoTracking()
                .Where(r => r.OrgId == t.OrgId && (r.Status == "PAID" || r.Status == "FNS")
                    && r.CheckInDate != null && r.CheckInDate >= fromDt && r.CheckInDate <= toDt);
            if (!string.IsNullOrWhiteSpace(targetDealer))
                roQ = roQ.Where(r => r.DealerCode == targetDealer);

            var ros = await roQ.Select(r => new { r.Id, r.RONo, r.DealerCode }).ToListAsync();
            var roIds = ros.Select(r => r.Id).ToHashSet();

            var svcs = roIds.Count == 0
                ? new()
                : await db.RoServiceItems.AsNoTracking()
                    .Where(s => s.OrgId == t.OrgId && roIds.Contains(s.RoId))
                    .Select(s => new { s.RoId, s.CamMarketingNo, s.Price, s.Factor, s.Vat, s.Amount })
                    .ToListAsync();

            var parts = roIds.Count == 0
                ? new()
                : await db.RoPartItems.AsNoTracking()
                    .Where(p => p.OrgId == t.OrgId && roIds.Contains(p.RoId))
                    .Select(p => new { p.RoId, p.PartCode, p.CamMarketingNo, p.NeedQty, p.UnitPrice, p.Factor, p.Vat, p.Amount })
                    .ToListAsync();

            var spList = await db.ServiceParts.AsNoTracking()
                .Where(sp => sp.OrgId == t.OrgId)
                .Select(sp => new { sp.DealerCode, sp.PartCode, sp.PartID })
                .ToListAsync();
            var spMap = spList
                .GroupBy(sp => ((sp.DealerCode ?? "").Trim().ToUpperInvariant(), sp.PartCode.Trim().ToUpperInvariant()))
                .ToDictionary(grp => grp.Key, grp => grp.Select(x => x.PartID ?? "").FirstOrDefault() ?? "");

            var dealerMap = await db.Dealers.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId)
                .ToDictionaryAsync(d => d.DealerCode, d => d.DealerName, StringComparer.OrdinalIgnoreCase);

            var svcByRo = svcs.GroupBy(x => x.RoId).ToDictionary(k => k.Key, v => v.ToList());
            var partByRo = parts.GroupBy(x => x.RoId).ToDictionary(k => k.Key, v => v.ToList());

            var dealerStats = new Dictionary<string, CamMarketingSummaryRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var ro in ros)
            {
                var dCode = string.IsNullOrWhiteSpace(ro.DealerCode) ? "UNKNOWN" : ro.DealerCode.Trim();
                if (!dealerStats.TryGetValue(dCode, out var acc))
                {
                    dealerMap.TryGetValue(dCode, out var dName);
                    acc = new CamMarketingSummaryRow
                    {
                        DealerCode = dCode,
                        DealerName = dName ?? dCode,
                        CamMarketingNo = camNo,
                        CamMarketingName = cam?.CamMarketingName ?? svcCam?.CamName ?? camNo
                    };
                    dealerStats[dCode] = acc;
                }

                var roSvcs = svcByRo.TryGetValue(ro.Id, out var sl) ? sl : new();
                var roParts = partByRo.TryGetValue(ro.Id, out var pl) ? pl : new();

                decimal svcRev = 0m, partRev = 0m, partCamRev = 0m, oilRev = 0m, oilCamRev = 0m, giftQty = 0m;
                bool roHasCam = false;

                foreach (var s in roSvcs)
                {
                    var baseAmt = s.Price * (s.Factor == 0m ? 1m : s.Factor);
                    var amtAfterTax = baseAmt + baseAmt * (s.Vat / 100m);
                    if (amtAfterTax == 0m && s.Amount > 0m) amtAfterTax = s.Amount;
                    svcRev += amtAfterTax;
                    if (string.Equals(s.CamMarketingNo?.Trim(), camNo, StringComparison.OrdinalIgnoreCase))
                        roHasCam = true;
                }

                foreach (var p in roParts)
                {
                    var factor = p.Factor == 0m ? 1m : p.Factor;
                    var amtAfterTax = p.UnitPrice * p.NeedQty * factor * (1m + p.Vat / 100m);
                    if (amtAfterTax == 0m && p.Amount > 0m) amtAfterTax = p.Amount;
                    partRev += amtAfterTax;

                    var pCode = p.PartCode?.Trim() ?? "";
                    var pId = "";
                    if (!spMap.TryGetValue((dCode.ToUpperInvariant(), pCode.ToUpperInvariant()), out pId))
                        spMap.TryGetValue(("", pCode.ToUpperInvariant()), out pId);
                    var isOil = OilPartCodes.Contains(pCode) || (!string.IsNullOrEmpty(pId) && OilPartCodes.Contains(pId));
                    var isGift = pCode.StartsWith("QT00", StringComparison.OrdinalIgnoreCase);
                    var isItemCam = string.Equals(p.CamMarketingNo?.Trim(), camNo, StringComparison.OrdinalIgnoreCase);
                    if (isItemCam)
                    {
                        roHasCam = true;
                        partCamRev += amtAfterTax;
                    }

                    if (isOil)
                    {
                        oilRev += amtAfterTax;
                        if (isItemCam) oilCamRev += amtAfterTax;
                    }
                    if (isGift)
                        giftQty += p.NeedQty;
                }

                var roTotal = svcRev + partRev;
                acc.QtyROID += 1;
                acc.TotalRevenue += roTotal;
                acc.TotalPartRevenue += partRev;
                acc.TotalPartDauNhotRevenue += oilRev;
                acc.TotalQtyPartGift += giftQty;

                if (roHasCam)
                {
                    acc.QtyROIDCamHTC += 1;
                    acc.TotalRevenueCamHTC += roTotal;
                    acc.TotalPartRevenueCamHTC += partCamRev;
                    acc.TotalPartDauNhotRevenueCamHTC += oilCamRev;
                }
                else
                {
                    acc.QtyROIDNoCamHTC += 1;
                    acc.TotalRevenueNoCamHTC += roTotal;
                }
            }

            var list = dealerStats.Values.OrderBy(x => x.DealerCode).ToList();
            var totals = new
            {
                QtyROID = list.Sum(x => x.QtyROID),
                QtyROIDCamHTC = list.Sum(x => x.QtyROIDCamHTC),
                QtyROIDNoCamHTC = list.Sum(x => x.QtyROIDNoCamHTC),
                TotalRevenue = Math.Round(list.Sum(x => x.TotalRevenue), 2),
                TotalRevenueCamHTC = Math.Round(list.Sum(x => x.TotalRevenueCamHTC), 2),
                TotalRevenueNoCamHTC = Math.Round(list.Sum(x => x.TotalRevenueNoCamHTC), 2),
                TotalPartRevenue = Math.Round(list.Sum(x => x.TotalPartRevenue), 2),
                TotalPartRevenueCamHTC = Math.Round(list.Sum(x => x.TotalPartRevenueCamHTC), 2),
                TotalPartDauNhotRevenue = Math.Round(list.Sum(x => x.TotalPartDauNhotRevenue), 2),
                TotalPartDauNhotRevenueCamHTC = Math.Round(list.Sum(x => x.TotalPartDauNhotRevenueCamHTC), 2),
                TotalQtyPartGift = Math.Round(list.Sum(x => x.TotalQtyPartGift), 2)
            };

            return (null, new
            {
                camMarketingNo = camNo,
                camMarketingName = cam?.CamMarketingName ?? svcCam?.CamName ?? camNo,
                fromDate = fromDt.ToString("yyyy-MM-dd"),
                toDate = toDt.ToString("yyyy-MM-dd"),
                source = isWh ? "WH" : "LIVE",
                count = list.Count,
                totals,
                items = list
            }, list);
        }

        g.MapGet("/cam-marketing-htc", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? camMarketingNo, string? dealerCode, string? fromDate, string? toDate, string? checkWH, string? userDealerCode) =>
        {
            var (err, payload, _) = await RunCamMarketingHtcAsync(db, t, user, camMarketingNo, dealerCode, fromDate, toDate, checkWH, userDealerCode);
            return err ?? Results.Ok(payload);
        });

        g.MapGet("/cam-marketing-htc/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? camMarketingNo, string? dealerCode, string? fromDate, string? toDate, string? checkWH, string? userDealerCode) =>
        {
            var (err, _, rows) = await RunCamMarketingHtcAsync(db, t, user, camMarketingNo, dealerCode, fromDate, toDate, checkWH, userDealerCode);
            if (err != null) return err;
            return CsvResult("CamMarketingHTC.csv",
                new[] { "DealerCode", "DealerName", "CamMarketingNo", "QtyROID", "QtyROIDCamHTC", "QtyROIDNoCamHTC", "TotalRevenue", "TotalRevenueCamHTC", "TotalRevenueNoCamHTC", "TotalPartRevenue", "TotalPartRevenueCamHTC", "TotalPartDauNhotRevenue", "TotalPartDauNhotRevenueCamHTC", "TotalQtyPartGift" },
                rows!.Select(x => new object?[] { x.DealerCode, x.DealerName, x.CamMarketingNo, x.QtyROID, x.QtyROIDCamHTC, x.QtyROIDNoCamHTC, x.TotalRevenue, x.TotalRevenueCamHTC, x.TotalRevenueNoCamHTC, x.TotalPartRevenue, x.TotalPartRevenueCamHTC, x.TotalPartDauNhotRevenue, x.TotalPartDauNhotRevenueCamHTC, x.TotalQtyPartGift }));
        });

        // =========================================================================
        // 2. FrmReportCreate_KPI — RptKPICreate / RptKPIUpdate / Report_KPIGet_Real / Report_KPIGet
        // =========================================================================
        static async Task<(IResult? err, object? payload, RptKpiLegacy? kpi)> RunReportCreateKpiAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, int? year, int? month, string? mode, string? userDealerCode)
        {
            var m = string.IsNullOrWhiteSpace(mode) ? "SAVED" : mode.Trim().ToUpperInvariant();
            var errCode = m == "REAL" ? "ErrCarSv.Ser_RptKPI_GetReal" : "ErrCarSv.Ser_RptKPI_Get";
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, dealerCode, "ErrCarSv") is { } denied)
                return (denied, null, null);

            var targetDealer = !isHtc ? effUserDealer! : (dealerCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(targetDealer))
                return (Results.BadRequest(new { error = errCode, message = "Mã đại lý (DealerCode) bắt buộc." }), null, null);

            var now = DateTime.UtcNow;
            var yr = year ?? now.Year;
            var mo = month ?? now.Month;
            if (yr < 2000 || yr > now.Year || mo < 1 || mo > 12 || (yr == now.Year && mo > now.Month))
                return (Results.BadRequest(new { error = errCode, message = "Tháng/Năm KPI không hợp lệ hoặc vượt quá tháng hiện tại." }), null, null);

            var yrStr = yr.ToString(CultureInfo.InvariantCulture);
            var moStr = mo.ToString(CultureInfo.InvariantCulture);
            var existing = await db.RptKpiLegacies.AsNoTracking()
                .FirstOrDefaultAsync(k => k.OrgId == t.OrgId && k.DealerCode == targetDealer && k.RptYear == yrStr && k.RptMonth == moStr);

            if (m == "SAVED" && existing != null)
                return (null, new { mode = "SAVED", isNew = false, item = existing }, existing);

            // Tính thực tế (Report_KPIGet_Real) từ RepairOrders (FNS theo ActualDeliveryDate), ServiceStockOuts (SO Type=2 Status=3), Cavities, ServiceEngineers
            var mStart = new DateTime(yr, mo, 1);
            var mEnd = mStart.AddMonths(1).AddTicks(-1);
            var ymStr = $"{yrStr}-{moStr.PadLeft(2, '0')}";

            var ros = await db.RepairOrders.AsNoTracking()
                .Where(r => r.OrgId == t.OrgId && r.DealerCode == targetDealer
                    && r.Status == "FNS"
                    && r.ActualDeliveryDate != null && r.ActualDeliveryDate >= mStart && r.ActualDeliveryDate <= mEnd)
                .Select(r => new { r.Id, r.ROType, r.IsReRepair, r.TotalActHours })
                .ToListAsync();
            var roIds = ros.Select(r => r.Id).ToHashSet();

            var svcs = roIds.Count == 0
                ? new()
                : await db.RoServiceItems.AsNoTracking()
                    .Where(s => s.OrgId == t.OrgId && roIds.Contains(s.RoId))
                    .Select(s => new { s.RoId, s.ROType, s.ExpenseType, s.Price, s.Factor, s.Vat, s.Amount, s.ActManHour })
                    .ToListAsync();

            var parts = roIds.Count == 0
                ? new()
                : await db.RoPartItems.AsNoTracking()
                    .Where(p => p.OrgId == t.OrgId && roIds.Contains(p.RoId))
                    .Select(p => new { p.RoId, p.PartCode, p.ExpenseType, p.FlagAccessory, p.NeedQty, p.UnitPrice, p.Factor, p.Vat, p.Amount })
                    .ToListAsync();

            var stockOuts = await db.ServiceStockOuts.AsNoTracking()
                .Where(so => so.OrgId == t.OrgId && so.DealerCode == targetDealer
                    && so.Status == "3" && so.StockOutType == "2"
                    && ((so.StockOutDate != null && so.StockOutDate >= mStart && so.StockOutDate <= mEnd)
                        || (so.StockOutDate == null && so.CreatedAt >= mStart && so.CreatedAt <= mEnd)))
                .Select(so => so.Id)
                .ToListAsync();
            var soLines = stockOuts.Count == 0
                ? new()
                : await db.ServiceStockOutLines.AsNoTracking()
                    .Where(l => l.OrgId == t.OrgId && stockOuts.Contains(l.ServiceStockOutId))
                    .Select(l => new { l.PartCode, l.Quantity, l.Price, l.Vat, l.Amount })
                    .ToListAsync();

            var allCavities = await db.Cavities.AsNoTracking()
                .Where(c => c.OrgId == t.OrgId && c.DealerCode == targetDealer && c.FlagActive == "1")
                .Select(c => new { c.CavityType, c.CompartmentType, c.StartUseDate, c.FinishUseDate })
                .ToListAsync();
            var cavities = allCavities.Where(c =>
            {
                var su = c.StartUseDate?.Trim();
                var fu = c.FinishUseDate?.Trim();
                if (string.IsNullOrEmpty(su) && string.IsNullOrEmpty(fu)) return true;
                var suYm = su != null && su.Length >= 7 ? su[..7] : su;
                var fuYm = fu != null && fu.Length >= 7 ? fu[..7] : fu;
                return !string.IsNullOrEmpty(suYm) && string.CompareOrdinal(suYm, ymStr) <= 0
                    && (string.IsNullOrEmpty(fuYm) || string.CompareOrdinal(fuYm, ymStr) >= 0);
            }).ToList();

            var allEngineers = await db.ServiceEngineers.AsNoTracking()
                .Where(e => e.OrgId == t.OrgId && e.DealerCode == targetDealer && e.IsActive == "1")
                .Select(e => new { e.GroupRID, e.IsEngineer, e.StartWorkDate, e.FinishWorkDate })
                .ToListAsync();
            var engineers = allEngineers.Where(e =>
            {
                if (e.StartWorkDate == null && e.FinishWorkDate == null) return true;
                var swYm = e.StartWorkDate?.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                var fwYm = e.FinishWorkDate?.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                return swYm != null && string.CompareOrdinal(swYm, ymStr) <= 0
                    && (fwYm == null || string.CompareOrdinal(fwYm, ymStr) >= 0);
            }).ToList();

            static bool IsGj(string? roType) => roType is "1" or "BDD" or "SCC" or "SCD" or "SCS" or "PDI" or "GJ" or null or "";
            static bool IsBp(string? roType) => roType is "2" || string.Equals(roType, "BP", StringComparison.OrdinalIgnoreCase) || string.Equals(roType, "SON", StringComparison.OrdinalIgnoreCase);

            var roMap = ros.ToDictionary(r => r.Id);
            int cntPayGj = 0, cntWarrGj = 0, cntLocGj = 0, cntRepairedGj = 0, cntOtherGj = 0;
            int cntPayBp = 0, cntWarrBp = 0, cntInsBp = 0, cntLocBp = 0, cntRepairedBp = 0, cntOtherBp = 0;
            decimal amtGjPay = 0m, amtGjWarr = 0m, amtGjLoc = 0m;
            decimal amtBpPay = 0m, amtBpWarr = 0m, amtBpIns = 0m, amtBpLoc = 0m;
            decimal hourGj = 0m, hourBp = 0m;

            foreach (var r in ros)
            {
                if (IsBp(r.ROType)) hourBp += r.TotalActHours ?? 0m;
                else if (IsGj(r.ROType)) hourGj += r.TotalActHours ?? 0m;
            }
            var fallbackHourGj = 0m;
            var fallbackHourBp = 0m;

            var gjRoSeen = new HashSet<(long RoId, string Bucket)>();
            var bpRoSeen = new HashSet<(long RoId, string Bucket)>();

            foreach (var s in svcs)
            {
                roMap.TryGetValue(s.RoId, out var roInfo);
                var rt = !string.IsNullOrWhiteSpace(s.ROType) ? s.ROType : roInfo?.ROType ?? "";
                var isReRepair = string.Equals(roInfo?.IsReRepair, "1", StringComparison.OrdinalIgnoreCase);
                var exp = (s.ExpenseType ?? "ROREPAIR").Trim().ToUpperInvariant();
                var factor = s.Factor == 0m ? 1m : s.Factor;
                var amt = s.Price * factor * (1m + s.Vat / 100m);
                if (amt == 0m && s.Amount > 0m) amt = s.Amount;

                if (IsBp(rt))
                {
                    fallbackHourBp += s.ActManHour ?? 0m;
                    if (exp == "ROWARRANTY") { amtBpWarr += amt; if (bpRoSeen.Add((s.RoId, "WARR"))) cntWarrBp++; }
                    else if (exp == "ROINSURANCE") { amtBpIns += amt; if (bpRoSeen.Add((s.RoId, "INS"))) cntInsBp++; }
                    else if (exp == "LOCAL")
                    {
                        amtBpLoc += amt;
                        if (bpRoSeen.Add((s.RoId, isReRepair ? "LOC_REP" : "LOC_OTH")))
                        {
                            cntLocBp++;
                            if (isReRepair) cntRepairedBp++;
                            else cntOtherBp++;
                        }
                    }
                    else { amtBpPay += amt; if (bpRoSeen.Add((s.RoId, "PAY"))) cntPayBp++; }
                }
                else if (IsGj(rt))
                {
                    fallbackHourGj += s.ActManHour ?? 0m;
                    if (exp == "ROWARRANTY") { amtGjWarr += amt; if (gjRoSeen.Add((s.RoId, "WARR"))) cntWarrGj++; }
                    else if (exp == "LOCAL")
                    {
                        amtGjLoc += amt;
                        if (gjRoSeen.Add((s.RoId, isReRepair ? "LOC_REP" : "LOC_OTH")))
                        {
                            cntLocGj++;
                            if (isReRepair) cntRepairedGj++;
                            else cntOtherGj++;
                        }
                    }
                    else { amtGjPay += amt; if (gjRoSeen.Add((s.RoId, "PAY"))) cntPayGj++; }
                }
            }
            if (hourGj == 0m) hourGj = fallbackHourGj;
            if (hourBp == 0m) hourBp = fallbackHourBp;

            decimal amtPartRo = 0m, amtPartSo = 0m, amtOil = 0m;
            foreach (var p in parts)
            {
                roMap.TryGetValue(p.RoId, out var roInfo);
                var rt = roInfo?.ROType ?? "";
                var isReRepair = string.Equals(roInfo?.IsReRepair, "1", StringComparison.OrdinalIgnoreCase);
                var exp = (p.ExpenseType ?? "ROREPAIR").Trim().ToUpperInvariant();
                var factor = p.Factor == 0m ? 1m : p.Factor;
                var amt = p.UnitPrice * p.NeedQty * factor * (1m + p.Vat / 100m);
                if (amt == 0m && p.Amount > 0m) amt = p.Amount;

                if (IsBp(rt))
                {
                    if (exp == "ROWARRANTY") { amtBpWarr += amt; if (bpRoSeen.Add((p.RoId, "WARR"))) cntWarrBp++; }
                    else if (exp == "ROINSURANCE") { amtBpIns += amt; if (bpRoSeen.Add((p.RoId, "INS"))) cntInsBp++; }
                    else if (exp == "LOCAL")
                    {
                        amtBpLoc += amt;
                        if (bpRoSeen.Add((p.RoId, isReRepair ? "LOC_REP" : "LOC_OTH")))
                        {
                            cntLocBp++;
                            if (isReRepair) cntRepairedBp++;
                            else cntOtherBp++;
                        }
                    }
                    else { amtBpPay += amt; if (bpRoSeen.Add((p.RoId, "PAY"))) cntPayBp++; }
                }
                else if (IsGj(rt))
                {
                    if (exp == "ROWARRANTY") { amtGjWarr += amt; if (gjRoSeen.Add((p.RoId, "WARR"))) cntWarrGj++; }
                    else if (exp == "LOCAL")
                    {
                        amtGjLoc += amt;
                        if (gjRoSeen.Add((p.RoId, isReRepair ? "LOC_REP" : "LOC_OTH")))
                        {
                            cntLocGj++;
                            if (isReRepair) cntRepairedGj++;
                            else cntOtherGj++;
                        }
                    }
                    else { amtGjPay += amt; if (gjRoSeen.Add((p.RoId, "PAY"))) cntPayGj++; }
                }

                if (OilPartCodes.Contains((p.PartCode ?? "").Trim()))
                    amtOil += amt;
                else if (p.FlagAccessory != "1")
                    amtPartRo += amt;
            }

            foreach (var l in soLines)
            {
                var amt = l.Amount > 0m ? l.Amount : l.Quantity * l.Price * (1m + l.Vat / 100m);
                if (OilPartCodes.Contains((l.PartCode ?? "").Trim()))
                    amtOil += amt;
                else
                    amtPartSo += amt;
            }

            var realDto = new RptKpiLegacy
            {
                OrgId = t.OrgId,
                AutoID = existing?.AutoID ?? $"KPI.{targetDealer}.{yrStr}{moStr.PadLeft(2, '0')}",
                DealerCode = targetDealer,
                RptYear = yrStr,
                RptMonth = moStr,
                RptBy = existing?.RptBy ?? (user.FindFirstValue("name") ?? "system"),
                Status = existing?.Status ?? "P",
                CreatedDate = existing?.CreatedDate ?? DateTime.UtcNow,
                AdvisoryNumber = engineers.Count(e => e.IsEngineer == "1" || string.Equals(e.IsEngineer, "CVDV", StringComparison.OrdinalIgnoreCase)),
                EnginerNumber = engineers.Count(e => e.IsEngineer == "2"),
                EnginerBP = engineers.Count(e => e.IsEngineer == "3" || string.Equals(e.IsEngineer, "BP", StringComparison.OrdinalIgnoreCase) || string.Equals(e.IsEngineer, "KTVD", StringComparison.OrdinalIgnoreCase) || string.Equals(e.IsEngineer, "KTVS", StringComparison.OrdinalIgnoreCase)),
                StaffOrther = engineers.Count(e => e.IsEngineer == "4"),
                CavityRONumber = cavities.Count(c => c.CavityType == "1" || (string.IsNullOrEmpty(c.CavityType) && !string.Equals(c.CompartmentType, "BP", StringComparison.OrdinalIgnoreCase) && !string.Equals(c.CompartmentType, "PARK", StringComparison.OrdinalIgnoreCase))),
                CavityBPNumber = cavities.Count(c => c.CavityType == "2" || (string.IsNullOrEmpty(c.CavityType) && string.Equals(c.CompartmentType, "BP", StringComparison.OrdinalIgnoreCase))),
                CavityParkingNumber = cavities.Count(c => c.CavityType == "3" || (string.IsNullOrEmpty(c.CavityType) && string.Equals(c.CompartmentType, "PARK", StringComparison.OrdinalIgnoreCase))),
                CountPaymentGJ = cntPayGj,
                CountWarrantyGJ = cntWarrGj,
                CountLocalGJ = cntLocGj,
                CountRepairedGJ = cntRepairedGj,
                CountOtherGJ = cntOtherGj,
                CountPaymentBP = cntPayBp,
                CountWarrantyBP = cntWarrBp,
                CountInsurancePaymentBP = cntInsBp,
                CountLocalBP = cntLocBp,
                CountRepairedBP = cntRepairedBp,
                CountOrtherBP = cntOtherBp,
                AmountGJPayment = Math.Round(amtGjPay, 2),
                AmountGJWarranty = Math.Round(amtGjWarr, 2),
                AmountGJLocal = Math.Round(amtGjLoc, 2),
                AmountBPPayment = Math.Round(amtBpPay, 2),
                AmountBPWarranty = Math.Round(amtBpWarr, 2),
                AmountBPPaymentInsurance = Math.Round(amtBpIns, 2),
                AmountBPLocal = Math.Round(amtBpLoc, 2),
                AmountPartRO = Math.Round(amtPartRo, 2),
                AmountPartSO = Math.Round(amtPartSo, 2),
                AmountOill = Math.Round(amtOil, 2),
                AmountServiceGJ = Math.Round(amtGjPay + amtGjWarr + amtGjLoc, 2),
                AmountServiceBP = Math.Round(amtBpPay + amtBpWarr + amtBpIns + amtBpLoc, 2),
                HourGJ = Math.Round(hourGj, 2),
                HourBP = Math.Round(hourBp, 2)
            };

            return (null, new { mode = m, isNew = existing == null, item = realDto }, realDto);
        }

        g.MapGet("/report-create-kpi", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, int? year, int? month, string? mode, string? userDealerCode) =>
        {
            var (err, payload, _) = await RunReportCreateKpiAsync(db, t, user, dealerCode, year, month, mode, userDealerCode);
            return err ?? Results.Ok(payload);
        });

        g.MapPost("/report-create-kpi/save", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, RptKpiSaveDto dto) =>
        {
            var isUpdate = !string.IsNullOrWhiteSpace(dto.AutoID);
            var errCode = isUpdate ? "ErrCarSv.Ser_RptKPI_Update" : "ErrCarSv.Ser_RptKPI_Create";
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, dto.UserDealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, dto.DealerCode, "ErrCarSv") is { } denied)
                return denied;

            var targetDealer = !isHtc ? effUserDealer! : (dto.DealerCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(targetDealer))
                return Results.BadRequest(new { error = errCode, message = "Mã đại lý (DealerCode) bắt buộc nhập!" });

            var now = DateTime.UtcNow;
            if (dto.RptYear < 2000 || dto.RptYear > now.Year || dto.RptMonth < 1 || dto.RptMonth > 12 || (dto.RptYear == now.Year && dto.RptMonth > now.Month))
                return Results.BadRequest(new { error = errCode, message = "Tháng/Năm KPI không hợp lệ hoặc vượt quá tháng hiện tại." });

            if (dto.AdvisoryNumber is < 0 or > 999 || dto.EnginerNumber is < 0 or > 999 || dto.EnginerBP is < 0 or > 999
                || dto.StaffOrther is < 0 or > 999 || dto.CavityRONumber is < 0 or > 999 || dto.CavityBPNumber is < 0 or > 999
                || dto.CavityParkingNumber is < 0 or > 999)
                return Results.BadRequest(new { error = errCode, message = "Số lượng nhân sự/khoang phải nằm trong khoảng 0..999." });

            if (dto.CountPaymentGJ < 0 || dto.CountWarrantyGJ < 0 || dto.CountLocalGJ < 0 || dto.CountRepairedGJ < 0 || dto.CountOtherGJ < 0
                || dto.CountPaymentBP < 0 || dto.CountWarrantyBP < 0 || dto.CountInsurancePaymentBP < 0 || dto.CountLocalBP < 0
                || dto.CountRepairedBP < 0 || dto.CountOrtherBP < 0)
                return Results.BadRequest(new { error = errCode, message = "Số lượt sửa chữa không được âm." });

            var yrStr = dto.RptYear.ToString(CultureInfo.InvariantCulture);
            var moStr = dto.RptMonth.ToString(CultureInfo.InvariantCulture);
            var entity = await db.RptKpiLegacies
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == targetDealer && x.RptYear == yrStr && x.RptMonth == moStr);

            if (entity == null)
            {
                entity = new RptKpiLegacy
                {
                    OrgId = t.OrgId,
                    AutoID = string.IsNullOrWhiteSpace(dto.AutoID) ? $"KPI.{targetDealer}.{yrStr}{moStr.PadLeft(2, '0')}" : dto.AutoID.Trim(),
                    DealerCode = targetDealer,
                    RptYear = yrStr,
                    RptMonth = moStr,
                    Status = "P",
                    CreatedDate = DateTime.UtcNow
                };
                db.RptKpiLegacies.Add(entity);
            }

            entity.RptBy = string.IsNullOrWhiteSpace(dto.RptBy) ? (user.FindFirstValue("name") ?? entity.RptBy ?? "system") : dto.RptBy.Trim();
            entity.AdvisoryNumber = dto.AdvisoryNumber;
            entity.EnginerNumber = dto.EnginerNumber;
            entity.EnginerBP = dto.EnginerBP;
            entity.StaffOrther = dto.StaffOrther;
            entity.CavityRONumber = dto.CavityRONumber;
            entity.CavityBPNumber = dto.CavityBPNumber;
            entity.CavityParkingNumber = dto.CavityParkingNumber;
            entity.CountPaymentGJ = dto.CountPaymentGJ;
            entity.CountWarrantyGJ = dto.CountWarrantyGJ;
            entity.CountLocalGJ = dto.CountLocalGJ;
            entity.CountRepairedGJ = dto.CountRepairedGJ;
            entity.CountOtherGJ = dto.CountOtherGJ;
            entity.CountPaymentBP = dto.CountPaymentBP;
            entity.CountWarrantyBP = dto.CountWarrantyBP;
            entity.CountInsurancePaymentBP = dto.CountInsurancePaymentBP;
            entity.CountLocalBP = dto.CountLocalBP;
            entity.CountRepairedBP = dto.CountRepairedBP;
            entity.CountOrtherBP = dto.CountOrtherBP;
            entity.AmountGJPayment = dto.AmountGJPayment;
            entity.AmountGJWarranty = dto.AmountGJWarranty;
            entity.AmountGJLocal = dto.AmountGJLocal;
            entity.AmountBPPayment = dto.AmountBPPayment;
            entity.AmountBPWarranty = dto.AmountBPWarranty;
            entity.AmountBPPaymentInsurance = dto.AmountBPPaymentInsurance;
            entity.AmountBPLocal = dto.AmountBPLocal;
            entity.AmountPartRO = dto.AmountPartRO;
            entity.AmountPartSO = dto.AmountPartSO;
            entity.AmountOill = dto.AmountOill;
            entity.AmountServiceGJ = dto.AmountServiceGJ != 0m ? dto.AmountServiceGJ : (dto.AmountGJPayment + dto.AmountGJWarranty + dto.AmountGJLocal);
            entity.AmountServiceBP = dto.AmountServiceBP != 0m ? dto.AmountServiceBP : (dto.AmountBPPayment + dto.AmountBPWarranty + dto.AmountBPPaymentInsurance + dto.AmountBPLocal);
            entity.HourGJ = dto.HourGJ;
            entity.HourBP = dto.HourBP;

            await db.SaveChangesAsync();
            return Results.Ok(new { saved = true, item = entity });
        });

        g.MapGet("/report-create-kpi/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, int? year, int? month, string? mode, string? userDealerCode) =>
        {
            var (err, _, kpi) = await RunReportCreateKpiAsync(db, t, user, dealerCode, year, month, mode, userDealerCode);
            if (err != null) return err;
            return CsvResult($"KPI_{kpi!.DealerCode}_{kpi.RptYear}_{kpi.RptMonth}.csv",
                new[] { "AutoID", "DealerCode", "Year", "Month", "Advisor", "EngGJ", "EngBP", "OtherStaff", "CavRO", "CavBP", "CavPark", "CntPayGJ", "CntWarrGJ", "CntLocGJ", "CntPayBP", "CntInsBP", "CntWarrBP", "AmtServiceGJ", "AmtServiceBP", "AmtPartRO", "AmtPartSO", "AmtOil", "HourGJ", "HourBP" },
                new[] { new object?[] { kpi.AutoID, kpi.DealerCode, kpi.RptYear, kpi.RptMonth, kpi.AdvisoryNumber, kpi.EnginerNumber, kpi.EnginerBP, kpi.StaffOrther, kpi.CavityRONumber, kpi.CavityBPNumber, kpi.CavityParkingNumber, kpi.CountPaymentGJ, kpi.CountWarrantyGJ, kpi.CountLocalGJ, kpi.CountPaymentBP, kpi.CountInsurancePaymentBP, kpi.CountWarrantyBP, kpi.AmountServiceGJ, kpi.AmountServiceBP, kpi.AmountPartRO, kpi.AmountPartSO, kpi.AmountOill, kpi.HourGJ, kpi.HourBP } });
        });

        // =========================================================================
        // 3. FrmReportTotalDebit — Ser_InvReportInsuranceDebitRpt_New20210618 / _WH
        // =========================================================================
        static async Task<(IResult? err, object? payload, List<TotalInsDebitRow>? rows)> RunTotalDebitAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? fromDate, string? toDate, string? insNo, string? checkWH, string? userDealerCode)
        {
            var isWh = CheckWhFlag(checkWH);
            var errCode = isWh ? "ErrCarSv_WH.Ser_InvReportInsuranceDebitRpt_WH" : "ErrCarSv.Ser_InvReportInsuranceDebitRpt";
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, dealerCode, "ErrCarSv") is { } denied)
                return (denied, null, null);

            if (!TryParseDate(fromDate, out var fDt)) fDt = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
            if (!TryParseDate(toDate, out var tDt)) tDt = DateTime.UtcNow.Date;
            if (fDt.Date > tDt.Date)
                return (Results.BadRequest(new { error = errCode, message = "Từ ngày phải nhỏ hơn hoặc bằng đến ngày." }), null, null);
            var endBound = tDt.Date.AddDays(1).AddTicks(-1);
            var targetDealer = !isHtc ? effUserDealer : (string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim());

            var insQ = db.SerInsurances.AsNoTracking().Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(targetDealer)) insQ = insQ.Where(x => x.DealerCode == targetDealer || x.DealerCode == null);
            if (!string.IsNullOrWhiteSpace(insNo)) insQ = insQ.Where(x => x.InsNo == insNo.Trim());
            var insurers = await insQ.ToListAsync();

            var debits = await db.InsDebits.AsNoTracking().Where(x => x.OrgId == t.OrgId && x.DebitDate <= endBound).ToListAsync();
            var payments = await db.InsDebitPayments.AsNoTracking()
                .Where(x => x.OrgId == t.OrgId && x.PayDate <= endBound)
                .ToListAsync();
            if (!string.IsNullOrWhiteSpace(targetDealer))
                payments = payments.Where(x => string.Equals(x.DealerCode, targetDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            var cusDebits = await db.CusDebits.AsNoTracking()
                .Where(x => x.OrgId == t.OrgId && x.InsNo != null && x.DebitDate <= endBound)
                .ToListAsync();
            if (!string.IsNullOrWhiteSpace(targetDealer))
                cusDebits = cusDebits.Where(x => string.Equals(x.DealerCode, targetDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            var cusCdIds = cusDebits.Select(c => c.Id).ToHashSet();
            var cusPays = cusCdIds.Count == 0
                ? new()
                : await db.CusDebitPayments.AsNoTracking()
                    .Where(p => p.OrgId == t.OrgId && cusCdIds.Contains(p.CusDebitId) && p.PayDate <= endBound)
                    .ToListAsync();

            var roRaw = await db.RepairOrders.AsNoTracking()
                .Where(r => r.OrgId == t.OrgId && r.RONo != null)
                .Select(r => new { DealerCode = r.DealerCode ?? "", RONo = r.RONo! })
                .ToListAsync();
            var roDealerSet = roRaw
                .Select(r => (r.DealerCode.Trim().ToUpperInvariant(), r.RONo.Trim().ToUpperInvariant()))
                .ToHashSet();
            var roDealerByNo = roRaw
                .GroupBy(r => r.RONo.Trim().ToUpperInvariant())
                .ToDictionary(grp => grp.Key, grp => grp.Select(x => x.DealerCode.Trim()).FirstOrDefault() ?? "");

            var insByComposite = insurers
                .GroupBy(i => ((i.DealerCode ?? "").Trim().ToUpperInvariant(), i.InsNo.Trim().ToUpperInvariant()))
                .ToDictionary(grp => grp.Key, grp => grp.First());
            var insFallbackMap = insurers
                .GroupBy(i => i.InsNo.Trim().ToUpperInvariant())
                .ToDictionary(grp => grp.Key, grp => grp.First());
            var debitIdToIns = debits.ToDictionary(d => d.Id, d => d.InsNo ?? "");
            var cusIdToIns = cusDebits.ToDictionary(c => c.Id, c => c.InsNo ?? "");

            var allKeys = new HashSet<string>(insFallbackMap.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (var d in debits) if (!string.IsNullOrWhiteSpace(d.InsNo)) allKeys.Add(d.InsNo.Trim());
            foreach (var c in cusDebits) if (!string.IsNullOrWhiteSpace(c.InsNo)) allKeys.Add(c.InsNo!.Trim());

            var rows = new List<TotalInsDebitRow>();
            foreach (var key in allKeys.OrderBy(k => k))
            {
                if (!string.IsNullOrWhiteSpace(insNo) && !string.Equals(key, insNo.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;
                SerInsurance? mIns = null;
                if (!string.IsNullOrWhiteSpace(targetDealer))
                    insByComposite.TryGetValue((targetDealer.ToUpperInvariant(), key.ToUpperInvariant()), out mIns);
                if (mIns == null)
                    insFallbackMap.TryGetValue(key.ToUpperInvariant(), out mIns);

                decimal dBefore = 0m, dPeriod = 0m, pBefore = 0m, pPeriod = 0m;
                foreach (var d in debits.Where(x => string.Equals(x.InsNo?.Trim(), key, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!string.IsNullOrWhiteSpace(targetDealer) && !string.IsNullOrWhiteSpace(d.RONo))
                    {
                        var roUpper = d.RONo.Trim().ToUpperInvariant();
                        var dlUpper = targetDealer.Trim().ToUpperInvariant();
                        if (roDealerByNo.ContainsKey(roUpper) && !roDealerSet.Contains((dlUpper, roUpper)))
                            continue;
                    }
                    if (d.DebitDate < fDt.Date) dBefore += d.DebitAmount;
                    else dPeriod += d.DebitAmount;
                }
                foreach (var cd in cusDebits.Where(x => string.Equals(x.InsNo, key, StringComparison.OrdinalIgnoreCase)))
                {
                    if (cd.DebitDate < fDt.Date) dBefore += cd.DebitAmount;
                    else dPeriod += cd.DebitAmount;
                }
                foreach (var p in payments)
                {
                    if (!debitIdToIns.TryGetValue(p.InsDebitId, out var pIns) || !string.Equals(pIns, key, StringComparison.OrdinalIgnoreCase)) continue;
                    if (p.PayDate < fDt.Date) pBefore += p.PaymentAmount;
                    else pPeriod += p.PaymentAmount;
                }
                foreach (var cp in cusPays)
                {
                    if (!cusIdToIns.TryGetValue(cp.CusDebitId, out var cIns) || !string.Equals(cIns, key, StringComparison.OrdinalIgnoreCase)) continue;
                    if (cp.PayDate < fDt.Date) pBefore += cp.PaymentAmount;
                    else pPeriod += cp.PaymentAmount;
                }

                var tgd = dBefore - pBefore;
                var tgc = tgd + dPeriod - pPeriod;
                if (tgd == 0m && dPeriod == 0m && pPeriod == 0m && tgc == 0m) continue;

                rows.Add(new TotalInsDebitRow
                {
                    InsNo = key,
                    InsVieName = mIns?.InsVieName ?? debits.FirstOrDefault(x => x.InsNo == key)?.InsName ?? key,
                    Address = mIns?.Address ?? "",
                    TelePhone = mIns?.Telephone ?? "",
                    TGD = Math.Round(tgd, 2),
                    PST = Math.Round(dPeriod, 2),
                    PSG = Math.Round(pPeriod, 2),
                    TGC = Math.Round(tgc, 2)
                });
            }

            return (null, new
            {
                fromDate = fDt.ToString("yyyy-MM-dd"),
                toDate = tDt.ToString("yyyy-MM-dd"),
                source = isWh ? "WH" : "LIVE",
                count = rows.Count,
                totals = new
                {
                    TGD = Math.Round(rows.Sum(x => x.TGD), 2),
                    PST = Math.Round(rows.Sum(x => x.PST), 2),
                    PSG = Math.Round(rows.Sum(x => x.PSG), 2),
                    TGC = Math.Round(rows.Sum(x => x.TGC), 2)
                },
                items = rows
            }, rows);
        }

        g.MapGet("/total-debit", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? fromDate, string? toDate, string? insNo, string? checkWH, string? userDealerCode) =>
        {
            var (err, payload, _) = await RunTotalDebitAsync(db, t, user, dealerCode, fromDate, toDate, insNo, checkWH, userDealerCode);
            return err ?? Results.Ok(payload);
        });

        g.MapGet("/total-debit/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? fromDate, string? toDate, string? insNo, string? checkWH, string? userDealerCode) =>
        {
            var (err, _, rows) = await RunTotalDebitAsync(db, t, user, dealerCode, fromDate, toDate, insNo, checkWH, userDealerCode);
            if (err != null) return err;
            return CsvResult("TotalDebit.csv",
                new[] { "InsNo", "InsVieName", "Address", "TelePhone", "TGD", "PST", "PSG", "TGC" },
                rows!.Select(x => new object?[] { x.InsNo, x.InsVieName, x.Address, x.TelePhone, x.TGD, x.PST, x.PSG, x.TGC }));
        });

        // =========================================================================
        // 4. FrmRpt_DMSSer_Rpt_DMSClaim — Rpt_DMSSer_Rpt_DMSClaim / _WH
        // =========================================================================
        static async Task<(IResult? err, object? payload, List<DmsClaimRow>? rows)> RunDmsClaimAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? fromMonth, string? toMonth, string? checkWH, string? userDealerCode)
        {
            var isWh = CheckWhFlag(checkWH);
            var errCode = isWh ? "ErrCarSv.Rpt_DMSSer_Rpt_DMSClaim_WH" : "ErrCarSv.Rpt_DMSSer_Rpt_DMSClaim";
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);

            var reqDealers = (dealerCode ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (reqDealers.Count == 0 && !isHtc && !string.IsNullOrEmpty(effUserDealer) && effUserDealer != "__NONE__")
                reqDealers.Add(effUserDealer);
            if (!isHtc)
            {
                if (reqDealers.Count == 0 && GuardDealerScope(isHtc, effUserDealer, null, "ErrCarSv") is { } d0)
                    return (d0, null, null);
                foreach (var rd in reqDealers)
                {
                    if (GuardDealerScope(isHtc, effUserDealer, rd, "ErrCarSv") is { } denied)
                        return (denied, null, null);
                }
            }

            if (!TryParseMonth(fromMonth, out var fMo) || !TryParseMonth(toMonth, out var tMo))
                return (Results.BadRequest(new { error = errCode, message = "Từ tháng / Đến tháng phải có định dạng YYYY-MM." }), null, null);
            if (fMo > tMo)
                return (Results.BadRequest(new { error = errCode, message = "Từ tháng không được lớn hơn đến tháng." }), null, null);
            if (fMo.AddYears(1) < tMo)
                return (Results.BadRequest(new { error = errCode, message = "Khoảng thời gian tra cứu tối đa 12 tháng." }), null, null);

            if (isHtc && reqDealers.Count == 0)
                return (Results.BadRequest(new { error = errCode, message = "Vui lòng chọn Đại lý (DealerCode)." }), null, null);

            var dtFrom = fMo;
            var dtToEnd = tMo.AddMonths(1).AddTicks(-1);
            var dealerSet = reqDealers.ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Số xe bán lẻ (SELLCUSTOMER) theo nguồn WSHTC.Rpt_DMSSer_Rpt_DMSClaim
            var deals = await db.DealerDeals.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId && d.DealerCode != null && dealerSet.Contains(d.DealerCode) && d.DealerCodeBuyer == null)
                .Select(d => new { d.Id })
                .ToListAsync();
            var dealIds = deals.Select(d => d.Id).ToHashSet();

            var qtySell = dealIds.Count == 0
                ? 0
                : await db.DealerDealDetails.AsNoTracking()
                    .Where(dd => dd.OrgId == t.OrgId && dealIds.Contains(dd.DealId)
                        && dd.DeliveryDate != null && dd.DeliveryDate >= dtFrom && dd.DeliveryDate <= dtToEnd)
                    .CountAsync();

            var dealerMap = await db.Dealers.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId && dealerSet.Contains(d.DealerCode))
                .ToDictionaryAsync(d => d.DealerCode, d => d.DealerName, StringComparer.OrdinalIgnoreCase);

            var complaints = await db.ServiceComplaints.AsNoTracking()
                .Where(c => c.OrgId == t.OrgId && c.DealerCode != null && dealerSet.Contains(c.DealerCode)
                    && ((c.CreatDate != null && c.CreatDate >= dtFrom && c.CreatDate <= dtToEnd)
                        || (c.CreatDate == null && c.CreatedAt >= dtFrom && c.CreatedAt <= dtToEnd)))
                .OrderByDescending(c => c.CreatDate ?? c.CreatedAt)
                .ToListAsync();

            var plates = complaints.Select(c => c.PlateNo).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToList();
            var cars = plates.Count == 0
                ? new()
                : await db.ServiceCars.AsNoTracking()
                    .Where(sc => sc.OrgId == t.OrgId && plates.Contains(sc.PlateNo))
                    .GroupBy(sc => sc.PlateNo)
                    .Select(g1 => g1.First())
                    .ToDictionaryAsync(sc => sc.PlateNo, StringComparer.OrdinalIgnoreCase);

            var cusIds = cars.Values.Select(c => long.TryParse(c.CusID, out var cid) ? cid : 0L).Where(id => id > 0).Distinct().ToList();
            var customers = cusIds.Count == 0
                ? new Dictionary<long, ServiceCustomer>()
                : await db.ServiceCustomers.AsNoTracking()
                    .Where(cu => cu.OrgId == t.OrgId && cusIds.Contains(cu.Id))
                    .ToDictionaryAsync(cu => cu.Id);

            var rows = new List<DmsClaimRow>();
            int slKnXeMoi = 0, slKnChatLuong = 0;
            foreach (var c in complaints)
            {
                cars.TryGetValue(c.PlateNo, out var car);
                ServiceCustomer? cus = null;
                if (long.TryParse(car?.CusID, out var cusIdVal)) customers.TryGetValue(cusIdVal, out cus);

                var pd = (c.ProcessDetail ?? "") + " " + (c.CusRequest ?? "");
                var isQuality = pd.Contains("[23]") || pd.Contains("chất lượng", StringComparison.OrdinalIgnoreCase) || pd.Contains("CHATLUONG", StringComparison.OrdinalIgnoreCase);
                var claimType = isQuality ? "23" : "42";
                var claimTypeName = isQuality ? "Khiếu nại chất lượng" : "Khiếu nại xe mới";
                if (claimType == "42") slKnXeMoi++;
                else slKnChatLuong++;

                var dCode = c.DealerCode ?? reqDealers.FirstOrDefault() ?? "";
                dealerMap.TryGetValue(dCode, out var dName);
                rows.Add(new DmsClaimRow
                {
                    ClaimCode = c.ClaimNo,
                    ClaimType = claimType,
                    ClaimTypeName = claimTypeName,
                    DealerCode = dCode,
                    DealerName = dName ?? dCode,
                    PlateNo = c.PlateNo,
                    FrameNo = car?.FrameNo ?? "",
                    ModelName = car?.ModelCode ?? "",
                    CustomerName = cus?.CusName ?? car?.CusName ?? "",
                    CustomerPhone = cus?.Tel ?? cus?.Mobile ?? car?.CusMobile ?? "",
                    CreateDTime = (c.CreatDate ?? c.CreatedAt).ToString("yyyy-MM-dd HH:mm"),
                    ReceiveDate = c.ReceiveDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    ClaimStatus = string.IsNullOrWhiteSpace(c.ProcessDetail) ? "Mới tiếp nhận" : "Đang xử lý",
                    Content = c.CusRequest ?? "",
                    Remark = c.ProcessDetail ?? ""
                });
            }

            var ratePercent = qtySell > 0 ? Math.Round(slKnXeMoi * 100.0 / qtySell, 2) : 0.0;
            var rateEval = qtySell <= 0 ? "N/A" : (ratePercent <= 5.0 ? "Tốt" : (ratePercent <= 15.0 ? "Đạt" : "Chưa đạt"));
            var dealerCodeJoined = string.Join(",", reqDealers);
            var dealerNameJoined = string.Join(", ", reqDealers.Select(dc => dealerMap.TryGetValue(dc, out var dn) ? dn : dc));

            return (null, new
            {
                dealerCode = dealerCodeJoined,
                dealerName = dealerNameJoined,
                fromMonth = fMo.ToString("yyyy-MM"),
                toMonth = tMo.ToString("yyyy-MM"),
                source = isWh ? "WH" : "LIVE",
                summary = new
                {
                    TotalSell = qtySell,
                    SLKNXeMoi = slKnXeMoi,
                    SLKNChatLuong = slKnChatLuong,
                    TotalClaims = rows.Count,
                    TiLePercent = ratePercent,
                    DanhGia = rateEval
                },
                items = rows
            }, rows);
        }

        g.MapGet("/dms-claim", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? fromMonth, string? toMonth, string? checkWH, string? userDealerCode) =>
        {
            var (err, payload, _) = await RunDmsClaimAsync(db, t, user, dealerCode, fromMonth, toMonth, checkWH, userDealerCode);
            return err ?? Results.Ok(payload);
        });

        g.MapGet("/dms-claim/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? fromMonth, string? toMonth, string? checkWH, string? userDealerCode) =>
        {
            var (err, _, rows) = await RunDmsClaimAsync(db, t, user, dealerCode, fromMonth, toMonth, checkWH, userDealerCode);
            if (err != null) return err;
            return CsvResult("DMSClaim.csv",
                new[] { "ClaimCode", "ClaimType", "ClaimTypeName", "DealerCode", "PlateNo", "FrameNo", "ModelName", "CustomerName", "CustomerPhone", "CreateDTime", "ReceiveDate", "ClaimStatus", "Content", "Remark" },
                rows!.Select(x => new object?[] { x.ClaimCode, x.ClaimType, x.ClaimTypeName, x.DealerCode, x.PlateNo, x.FrameNo, x.ModelName, x.CustomerName, x.CustomerPhone, x.CreateDTime, x.ReceiveDate, x.ClaimStatus, x.Content, x.Remark }));
        });

        // =========================================================================
        // 5. FrmBCTinhTrangHoSoHieuLucBaoLanh — Rpt_ProfileGuaranteeEffect / _WH
        // =========================================================================
        static async Task<(IResult? err, object? payload, List<ProfileGuaranteeEffectRow>? rows)> RunProfileGuaranteeEffectAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? approvedDateFrom, string? approvedDateTo, string? dealerCode, string? grtBankCode,
            string? statusMortageEnd, string? typeReport, string? documentsStatus,
            string? vin, string? carId, string? dlrCtrNo, string? soCode, string? bankGuaranteeNo,
            string? mortageEndFrom, string? mortageEndTo, string? dateStartFrom, string? dateStartTo,
            string? dateEndFrom, string? dateEndTo, string? paymentEndDateTo, string? checkWH, string? userDealerCode)
        {
            var isWh = CheckWhFlag(checkWH);
            var errCode = isWh ? "Rpt_ProfileGuaranteeEffect_WH" : "Rpt_ProfileGuaranteeEffect";
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, dealerCode, "ErrHTC") is { } denied)
                return (denied, null, null);

            if (!TryParseDate(approvedDateFrom, out var apprFrom))
                return (Results.BadRequest(new { error = errCode, message = "Ngày duyệt đơn hàng từ (ApprovedDateFrom) bắt buộc nhập!" }), null, null);
            DateTime? apprTo = TryParseDate(approvedDateTo, out var at) ? at.Date.AddDays(1).AddTicks(-1) : null;
            if (apprTo != null && apprFrom.Date > apprTo.Value.Date)
                return (Results.BadRequest(new { error = errCode, message = "Ngày duyệt từ phải nhỏ hơn hoặc bằng ngày duyệt đến." }), null, null);

            var targetDealer = !isHtc ? effUserDealer : (string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim());

            var carsQ = db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(targetDealer)) carsQ = carsQ.Where(c => c.DealerCode == targetDealer);
            if (!string.IsNullOrWhiteSpace(vin)) carsQ = carsQ.Where(c => c.VIN == vin.Trim());
            if (!string.IsNullOrWhiteSpace(carId)) carsQ = carsQ.Where(c => c.CarId == carId.Trim());
            if (!string.IsNullOrWhiteSpace(dlrCtrNo)) carsQ = carsQ.Where(c => c.DlrCtrNo == dlrCtrNo.Trim());
            if (!string.IsNullOrWhiteSpace(soCode)) carsQ = carsQ.Where(c => c.SOCode == soCode.Trim());
            if (!string.IsNullOrWhiteSpace(statusMortageEnd)) carsQ = carsQ.Where(c => c.StatusMortageEnd == statusMortageEnd.Trim());
            if (!string.IsNullOrWhiteSpace(documentsStatus)) carsQ = carsQ.Where(c => c.DocumentsStatus == documentsStatus.Trim());
            var cars = await carsQ.AsNoTracking().ToListAsync();

            var sos = await db.SalesOrders.AsNoTracking()
                .Where(s => s.OrgId == t.OrgId && s.ApprovedDate != null && s.ApprovedDate >= apprFrom.Date
                    && (apprTo == null || s.ApprovedDate <= apprTo.Value))
                .ToListAsync();
            var soMap = sos.Where(s => !string.IsNullOrWhiteSpace(s.SoCode))
                .GroupBy(s => s.SoCode.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g1 => g1.Key, g1 => g1.First(), StringComparer.OrdinalIgnoreCase);

            var bgDtls = await db.BankGuaranteeDtls.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId && (d.GuaranteeDetailStatus == "P" || d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F"))
                .ToListAsync();
            var bgs = await db.BankGuarantees.AsNoTracking()
                .Where(g1 => g1.OrgId == t.OrgId && (g1.Status == "A" || g1.Status == "F"))
                .ToDictionaryAsync(g1 => g1.Id);

            var pmtsRaw = await db.PmtPayments.AsNoTracking()
                .Where(p => p.OrgId == t.OrgId && p.PaymentStatus == "F")
                .ToListAsync();
            var pmts = pmtsRaw.Where(p => !string.IsNullOrWhiteSpace(p.PaymentNo))
                .GroupBy(p => p.PaymentNo.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g1 => g1.Key, g1 => g1.First(), StringComparer.OrdinalIgnoreCase);
            var pmtDtls = await db.PmtPaymentDetails.AsNoTracking()
                .Where(pd => pd.OrgId == t.OrgId)
                .ToListAsync();

            var vatHtcs = await db.VatHtcInvoices.AsNoTracking()
                .Where(v => v.OrgId == t.OrgId && (v.SourceInvoiceCode == "INVOICEROOT" || v.SourceInvoiceCode == "INVOICEREPLACE")
                    && v.VatHTCStatus != "R" && v.VatHTCStatus != "C")
                .ToListAsync();
            var docReqs = await db.CarDocRequests.AsNoTracking().Where(r => r.OrgId == t.OrgId).ToDictionaryAsync(r => r.Id);
            var docReqCars = await db.CarDocRequestCars.AsNoTracking().Where(rc => rc.OrgId == t.OrgId && rc.DRDtlStatus != "R" && rc.DRDtlStatus != "C").ToListAsync();
            var dlvSet = await db.DlvMinutesSet.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToListAsync();
            var dealerMap = await db.Dealers.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToDictionaryAsync(d => d.DealerCode, d => d.DealerName, StringComparer.OrdinalIgnoreCase);
            var bankMap = await db.MstBanks.AsNoTracking().Where(b => b.OrgId == t.OrgId).ToDictionaryAsync(b => b.BankCode, b => b.BankName, StringComparer.OrdinalIgnoreCase);

            var pmtEndLimit = TryParseDate(paymentEndDateTo, out var peDt) ? peDt.Date.AddDays(1).AddTicks(-1) : (DateTime?)null;
            var mortFrom = TryParseDate(mortageEndFrom, out var mf) ? mf.Date : (DateTime?)null;
            var mortTo = TryParseDate(mortageEndTo, out var mt) ? mt.Date.AddDays(1).AddTicks(-1) : (DateTime?)null;
            var startFrom = TryParseDate(dateStartFrom, out var sf) ? sf.Date : (DateTime?)null;
            var startTo = TryParseDate(dateStartTo, out var st) ? st.Date.AddDays(1).AddTicks(-1) : (DateTime?)null;
            var endFrom = TryParseDate(dateEndFrom, out var ef) ? ef.Date : (DateTime?)null;
            var endTo = TryParseDate(dateEndTo, out var et) ? et.Date.AddDays(1).AddTicks(-1) : (DateTime?)null;

            var rows = new List<ProfileGuaranteeEffectRow>();
            foreach (var c in cars)
            {
                if (string.IsNullOrWhiteSpace(c.SOCode) || !soMap.TryGetValue(c.SOCode, out var so)) continue;
                if (mortFrom != null && (c.MortageEndDate == null || c.MortageEndDate < mortFrom.Value)) continue;
                if (mortTo != null && (c.MortageEndDate == null || c.MortageEndDate > mortTo.Value)) continue;

                var matchingDtl = bgDtls.FirstOrDefault(d => (!string.IsNullOrWhiteSpace(c.CarId) && d.CarId == c.CarId) || (!string.IsNullOrWhiteSpace(c.VIN) && d.VIN == c.VIN));
                BankGuarantee? bg = null;
                if (matchingDtl != null) bgs.TryGetValue(matchingDtl.GuaranteeId, out bg);

                if (!string.IsNullOrWhiteSpace(grtBankCode) && !string.Equals(bg?.BankCode, grtBankCode.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrWhiteSpace(bankGuaranteeNo) && !string.Equals(bg?.BankGuaranteeNo, bankGuaranteeNo.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (startFrom != null && (matchingDtl?.DateStart == null || matchingDtl.DateStart < startFrom.Value)) continue;
                if (startTo != null && (matchingDtl?.DateStart == null || matchingDtl.DateStart > startTo.Value)) continue;
                if (endFrom != null && (matchingDtl?.DateEnd == null || matchingDtl.DateEnd < endFrom.Value)) continue;
                if (endTo != null && (matchingDtl?.DateEnd == null || matchingDtl.DateEnd > endTo.Value)) continue;

                var drc = docReqCars.FirstOrDefault(rc => rc.CarId == c.CarId);
                var docReq = (drc != null && docReqs.TryGetValue(drc.RequestId, out var drObj)) ? drObj : null;
                var typeCrr = drc?.CarDocReqTypeCRR ?? docReq?.TypeCRR ?? "";
                var isTtDealer = string.Equals(typeCrr, "SPECIAL", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(typeCrr, "DEALER", StringComparison.OrdinalIgnoreCase);
                if (typeReport == "0" && isTtDealer) continue;
                if (typeReport == "1" && !isTtDealer) continue;

                var carAllPmtDtls = pmtDtls.Where(pd => pd.CarId == c.CarId && pmts.TryGetValue(pd.PaymentNo, out _)).ToList();
                var maxPmtDate = carAllPmtDtls
                    .Select(pd => pmts.TryGetValue(pd.PaymentNo, out var pm) ? pm.PaymentEndDate : null)
                    .Where(dt => dt != null)
                    .Max();
                if (pmtEndLimit != null && (maxPmtDate == null || maxPmtDate > pmtEndLimit.Value)) continue;

                var carPmtDtls = carAllPmtDtls.Where(pd => pmtEndLimit == null
                    || (pmts.TryGetValue(pd.PaymentNo, out var pm) && pm.PaymentEndDate != null && pm.PaymentEndDate <= pmtEndLimit.Value)).ToList();
                var grtPaidAmt = carPmtDtls.Where(pd => !string.IsNullOrWhiteSpace(pd.GuaranteeNo)).Sum(pd => pd.Amount ?? 0m);
                var lastPmtDate = maxPmtDate;

                var inv = vatHtcs.FirstOrDefault(v => string.Equals(v.RefNo, c.CarId, StringComparison.OrdinalIgnoreCase) || string.Equals(v.RefNo, c.VIN, StringComparison.OrdinalIgnoreCase));
                var dlv = dlvSet.FirstOrDefault(d => d.VIN == c.VIN);

                var grtVal = matchingDtl?.GrtValue ?? 0m;
                dealerMap.TryGetValue(c.DealerCode ?? "", out var dName);
                bankMap.TryGetValue(bg?.BankCode ?? "", out var gBankName);

                rows.Add(new ProfileGuaranteeEffectRow
                {
                    CarId = c.CarId ?? "",
                    VIN = c.VIN,
                    DealerCode = c.DealerCode ?? "",
                    DealerName = dName ?? c.DealerCode ?? "",
                    ModelCode = c.ModelCode,
                    SpecCode = c.SpecCode,
                    ColorCode = c.ColorCode ?? "",
                    SOCode = c.SOCode ?? "",
                    OSODApprovedDate = so.ApprovedDate?.ToString("yyyy-MM-dd") ?? "",
                    DlrCtrNo = c.DlrCtrNo ?? "",
                    UnitPriceActual = c.UnitPriceActual ?? 0m,
                    BankGuaranteeNo = bg?.BankGuaranteeNo ?? "",
                    GuaranteeNo = bg?.GuaranteeNo ?? "",
                    GrtBankCode = bg?.BankCode ?? "",
                    GrtBankName = gBankName ?? "",
                    GuaranteeValue = Math.Round(grtVal, 2),
                    GuarenteePmtAmount_AF = Math.Round(grtPaidAmt, 2),
                    GuaranteeValueRemain = Math.Round(grtVal - grtPaidAmt, 2),
                    DateStart = matchingDtl?.DateStart?.ToString("yyyy-MM-dd") ?? "",
                    DateEnd = matchingDtl?.DateEnd?.ToString("yyyy-MM-dd") ?? "",
                    MortageBankCode = c.MortageBankCode ?? "",
                    MortageEndDate = c.MortageEndDate?.ToString("yyyy-MM-dd") ?? "",
                    StatusMortageEnd = c.StatusMortageEnd ?? "",
                    DocumentsStatus = c.DocumentsStatus ?? "",
                    HTCInvoiceNo = inv?.HTCInvoiceNo ?? "",
                    HTCInvoiceDate = inv?.HTCInvoiceDate?.ToString("yyyy-MM-dd") ?? "",
                    DocReqNo = docReq?.RequestNo ?? "",
                    TypeCRR = typeCrr,
                    PaymentEndDate = lastPmtDate?.ToString("yyyy-MM-dd") ?? "",
                    DlvEndDate = dlv?.DlvEndDate?.ToString("yyyy-MM-dd") ?? ""
                });
            }

            return (null, new
            {
                approvedDateFrom = apprFrom.ToString("yyyy-MM-dd"),
                approvedDateTo = apprTo?.ToString("yyyy-MM-dd") ?? "",
                source = isWh ? "WH" : "LIVE",
                count = rows.Count,
                totals = new
                {
                    UnitPriceActual = Math.Round(rows.Sum(r => r.UnitPriceActual), 2),
                    GuaranteeValue = Math.Round(rows.Sum(r => r.GuaranteeValue), 2),
                    GuarenteePmtAmount_AF = Math.Round(rows.Sum(r => r.GuarenteePmtAmount_AF), 2),
                    GuaranteeValueRemain = Math.Round(rows.Sum(r => r.GuaranteeValueRemain), 2)
                },
                items = rows
            }, rows);
        }

        g.MapGet("/profile-guarantee-effect", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? approvedDateFrom, string? approvedDateTo, string? dealerCode, string? grtBankCode,
            string? statusMortageEnd, string? typeReport, string? documentsStatus,
            string? vin, string? carId, string? dlrCtrNo, string? soCode, string? bankGuaranteeNo,
            string? mortageEndFrom, string? mortageEndTo, string? dateStartFrom, string? dateStartTo,
            string? dateEndFrom, string? dateEndTo, string? paymentEndDateTo, string? checkWH, string? userDealerCode) =>
        {
            var (err, payload, _) = await RunProfileGuaranteeEffectAsync(db, t, user, approvedDateFrom, approvedDateTo, dealerCode, grtBankCode,
                statusMortageEnd, typeReport, documentsStatus, vin, carId, dlrCtrNo, soCode, bankGuaranteeNo,
                mortageEndFrom, mortageEndTo, dateStartFrom, dateStartTo, dateEndFrom, dateEndTo, paymentEndDateTo, checkWH, userDealerCode);
            return err ?? Results.Ok(payload);
        });

        g.MapGet("/profile-guarantee-effect/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? approvedDateFrom, string? approvedDateTo, string? dealerCode, string? grtBankCode,
            string? statusMortageEnd, string? typeReport, string? documentsStatus,
            string? vin, string? carId, string? dlrCtrNo, string? soCode, string? bankGuaranteeNo,
            string? mortageEndFrom, string? mortageEndTo, string? dateStartFrom, string? dateStartTo,
            string? dateEndFrom, string? dateEndTo, string? paymentEndDateTo, string? checkWH, string? userDealerCode) =>
        {
            var (err, _, rows) = await RunProfileGuaranteeEffectAsync(db, t, user, approvedDateFrom, approvedDateTo, dealerCode, grtBankCode,
                statusMortageEnd, typeReport, documentsStatus, vin, carId, dlrCtrNo, soCode, bankGuaranteeNo,
                mortageEndFrom, mortageEndTo, dateStartFrom, dateStartTo, dateEndFrom, dateEndTo, paymentEndDateTo, checkWH, userDealerCode);
            if (err != null) return err;
            return CsvResult("ProfileGuaranteeEffect.csv",
                new[] { "CarId", "VIN", "DealerCode", "DealerName", "ModelCode", "SpecCode", "SOCode", "OSODApprovedDate", "BankGuaranteeNo", "GrtBankCode", "GuaranteeValue", "GuarenteePmtAmount_AF", "GuaranteeValueRemain", "DateStart", "DateEnd", "StatusMortageEnd", "DocumentsStatus", "HTCInvoiceNo", "DocReqNo" },
                rows!.Select(x => new object?[] { x.CarId, x.VIN, x.DealerCode, x.DealerName, x.ModelCode, x.SpecCode, x.SOCode, x.OSODApprovedDate, x.BankGuaranteeNo, x.GrtBankCode, x.GuaranteeValue, x.GuarenteePmtAmount_AF, x.GuaranteeValueRemain, x.DateStart, x.DateEnd, x.StatusMortageEnd, x.DocumentsStatus, x.HTCInvoiceNo, x.DocReqNo }));
        });

        // =========================================================================
        // 6. FrmPivotBCChamTTC_BaoLanh — RptDelayguaranteePayment_RealTime_Get / _GetWH
        // =========================================================================
        static async Task<(IResult? err, object? payload, List<DelayGuaranteeRow>? rows)> RunDelayGuaranteePaymentAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? checkWH, string? userDealerCode)
        {
            var isWh = CheckWhFlag(checkWH);
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, dealerCode, "ErrHTC") is { } denied)
                return (denied, null, null);

            var targetDealer = !isHtc ? effUserDealer : (string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim());
            var today = DateTime.UtcNow.Date;
            var todayEnd = today.AddDays(1).AddTicks(-1);

            var carsQ = db.CarVinMasters.AsNoTracking()
                .Where(c => c.OrgId == t.OrgId && c.FlagActive == "1" && (c.FlagEarlyCancel == null || c.FlagEarlyCancel == "0"));
            if (!string.IsNullOrWhiteSpace(targetDealer)) carsQ = carsQ.Where(c => c.DealerCode == targetDealer);
            var cars = await carsQ.ToListAsync();

            // Loại xe đã xuất DO thực tế hoặc đã hoàn thành biên bản giao nhận
            var activeDoCars = await db.DeliveryOrderCars.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F")
                    && d.DeliveryOutDate != null && d.DeliveryOutDate <= todayEnd)
                .Select(d => new { d.Vin, d.CarId })
                .ToListAsync();
            var doVins = activeDoCars.Select(x => x.Vin).Where(v => !string.IsNullOrWhiteSpace(v)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var doCarIds = activeDoCars.Select(x => x.CarId).Where(c => !string.IsNullOrWhiteSpace(c)).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var completedDlvVins = await db.DlvMinutesSet.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId && d.Status == "A" && d.VIN != null)
                .Select(d => d.VIN!)
                .ToListAsync();
            var dlvVinSet = completedDlvVins.ToHashSet(StringComparer.OrdinalIgnoreCase);

            var pmts = await db.PmtPayments.AsNoTracking()
                .Where(p => p.OrgId == t.OrgId && (p.PaymentStatus == "A" || p.PaymentStatus == "F"))
                .ToDictionaryAsync(p => p.PaymentNo, StringComparer.OrdinalIgnoreCase);
            var pmtDtls = await db.PmtPaymentDetails.AsNoTracking().Where(pd => pd.OrgId == t.OrgId).ToListAsync();
            var bgDtls = await db.BankGuaranteeDtls.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F"))
                .ToListAsync();
            var bgs = await db.BankGuarantees.AsNoTracking()
                .Where(g1 => g1.OrgId == t.OrgId && (g1.Status == "A" || g1.Status == "F"))
                .ToDictionaryAsync(g1 => g1.Id);
            var dealerMap = await db.Dealers.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToDictionaryAsync(d => d.DealerCode, d => d.DealerName, StringComparer.OrdinalIgnoreCase);

            var rows = new List<DelayGuaranteeRow>();
            foreach (var c in cars)
            {
                if (!string.IsNullOrWhiteSpace(c.VIN) && (doVins.Contains(c.VIN) || dlvVinSet.Contains(c.VIN))) continue;
                if (!string.IsNullOrWhiteSpace(c.CarId) && doCarIds.Contains(c.CarId)) continue;

                var depPaid = pmtDtls.Where(pd => pd.CarId == c.CarId && string.IsNullOrWhiteSpace(pd.GuaranteeNo) && pmts.ContainsKey(pd.PaymentNo))
                    .Sum(pd => pd.Amount ?? 0m);
                var grtVal = bgDtls.Where(bd => (bd.CarId == c.CarId || bd.VIN == c.VIN) && bgs.ContainsKey(bd.GuaranteeId))
                    .Sum(bd => bd.GrtValue);
                var totalDutyAmt = depPaid + grtVal;
                var uPrice = c.UnitPriceActual ?? 0m;
                var pct = uPrice > 0m ? Math.Round(totalDutyAmt / uPrice * 100m, 2) : 0m;
                var pctRange = pct <= 0m ? "0%" : (pct < 100m ? "> 0% & < 100%" : "100%");

                var days = c.DepositDutyEndDate != null ? (int)(today - c.DepositDutyEndDate.Value.Date).TotalDays : 0;
                var daysRange = days <= 0 ? "<= 0"
                    : days <= 15 ? "00 - 15"
                    : days <= 30 ? "16 - 30"
                    : days <= 45 ? "31 - 45"
                    : days <= 60 ? "46 - 60"
                    : "Trên 61";

                var remainDeposit = Math.Max(0m, uPrice - totalDutyAmt);
                dealerMap.TryGetValue(c.DealerCode ?? "", out var dName);
                rows.Add(new DelayGuaranteeRow
                {
                    CarId = c.CarId ?? "",
                    VIN = c.VIN,
                    DealerCode = c.DealerCode ?? "",
                    DealerName = dName ?? c.DealerCode ?? "",
                    ModelCode = c.ModelCode,
                    SpecCode = c.SpecCode,
                    SOCode = c.SOCode ?? "",
                    UnitPriceActual = Math.Round(uPrice, 2),
                    DepositAmount = Math.Round(depPaid, 2),
                    GuaranteeValue = Math.Round(grtVal, 2),
                    PMPDAmountTotal_Deposit = Math.Round(remainDeposit, 2),
                    DutyCompletedPercent = pct,
                    DutyCompletedPercent_Range = pctRange,
                    DepositDutyEndDate = c.DepositDutyEndDate?.ToString("yyyy-MM-dd") ?? "",
                    DutyDays = days,
                    DutyDays_Range = daysRange
                });
            }

            var pivotByDealerAndRange = rows
                .GroupBy(r => new { r.DealerCode, r.DealerName, r.DutyDays_Range, r.DutyCompletedPercent_Range })
                .Select(grp => new
                {
                    grp.Key.DealerCode,
                    grp.Key.DealerName,
                    grp.Key.DutyDays_Range,
                    grp.Key.DutyCompletedPercent_Range,
                    CountCar = grp.Count(),
                    TotalUnitPrice = Math.Round(grp.Sum(x => x.UnitPriceActual), 2),
                    TotalDeposit = Math.Round(grp.Sum(x => x.DepositAmount), 2),
                    TotalGuarantee = Math.Round(grp.Sum(x => x.GuaranteeValue), 2),
                    TotalRemain = Math.Round(grp.Sum(x => x.PMPDAmountTotal_Deposit), 2)
                })
                .OrderBy(x => x.DealerCode).ThenBy(x => x.DutyDays_Range)
                .ToList();

            return (null, new
            {
                reportDate = today.ToString("yyyy-MM-dd"),
                source = isWh ? "WH" : "LIVE",
                count = rows.Count,
                pivot = pivotByDealerAndRange,
                items = rows
            }, rows);
        }

        g.MapGet("/delay-guarantee-payment", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? checkWH, string? userDealerCode) =>
        {
            var (err, payload, _) = await RunDelayGuaranteePaymentAsync(db, t, user, dealerCode, checkWH, userDealerCode);
            return err ?? Results.Ok(payload);
        });

        g.MapGet("/delay-guarantee-payment/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? checkWH, string? userDealerCode) =>
        {
            var (err, _, rows) = await RunDelayGuaranteePaymentAsync(db, t, user, dealerCode, checkWH, userDealerCode);
            if (err != null) return err;
            return CsvResult("DelayGuaranteePayment.csv",
                new[] { "CarId", "VIN", "DealerCode", "DealerName", "ModelCode", "SOCode", "UnitPriceActual", "DepositAmount", "GuaranteeValue", "PMPDAmountTotal_Deposit", "DutyCompletedPercent", "DutyCompletedPercent_Range", "DepositDutyEndDate", "DutyDays", "DutyDays_Range" },
                rows!.Select(x => new object?[] { x.CarId, x.VIN, x.DealerCode, x.DealerName, x.ModelCode, x.SOCode, x.UnitPriceActual, x.DepositAmount, x.GuaranteeValue, x.PMPDAmountTotal_Deposit, x.DutyCompletedPercent, x.DutyCompletedPercent_Range, x.DepositDutyEndDate, x.DutyDays, x.DutyDays_Range }));
        });

        // =========================================================================
        // 7. FrmBaoCaoThiPhanBaoLanh_ChoVayDaiLy_BieuDoBL — Rpt_PmtGuaranteeBankMarketSum_01_Main
        // =========================================================================
        static async Task<(IResult? err, object? payload, List<BankShareMonthRow>? rows)> RunGuaranteeMarketShareAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dateOpenFrom, string? dateOpenTo, string? dealerCode, string? bankCode,
            string? guaranteeType, string? paidStatus, string? checkWH, string? userDealerCode)
        {
            var isWh = CheckWhFlag(checkWH);
            var errCode = "ErrHTC.Rpt_PmtGuaranteeBankMarketSum_01";
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, dealerCode, "ErrHTC") is { } denied)
                return (denied, null, null);

            if (!TryParseMonth(dateOpenFrom, out var fMo) || !TryParseMonth(dateOpenTo, out var tMo))
                return (Results.BadRequest(new { error = errCode, message = "Từ tháng / Đến tháng mở BL phải có định dạng YYYY-MM." }), null, null);
            if (fMo > tMo)
                return (Results.BadRequest(new { error = errCode, message = "Từ tháng không được lớn hơn đến tháng." }), null, null);
            if (tMo >= fMo.AddMonths(24))
                return (Results.BadRequest(new { error = errCode, message = "Khoảng thời gian báo cáo tối đa 24 tháng." }), null, null);

            var targetDealer = !isHtc ? effUserDealer : (string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim());
            var endDt = tMo.AddMonths(1).AddTicks(-1);

            var bankMap = await db.MstBanks.AsNoTracking().Where(b => b.OrgId == t.OrgId).ToDictionaryAsync(b => b.BankCode, StringComparer.OrdinalIgnoreCase);
            var bgQ = db.BankGuarantees.AsNoTracking()
                .Where(g1 => g1.OrgId == t.OrgId && (g1.Status == "A" || g1.Status == "F")
                    && g1.DateOpen != null && g1.DateOpen >= fMo && g1.DateOpen <= endDt);
            if (!string.IsNullOrWhiteSpace(targetDealer)) bgQ = bgQ.Where(g1 => g1.DealerCode == targetDealer);
            if (!string.IsNullOrWhiteSpace(guaranteeType)) bgQ = bgQ.Where(g1 => g1.GuaranteeType == guaranteeType.Trim());
            if (string.Equals(paidStatus, "PAID", StringComparison.OrdinalIgnoreCase)) bgQ = bgQ.Where(g1 => g1.DateEnd != null);
            else if (string.Equals(paidStatus, "UNPAID", StringComparison.OrdinalIgnoreCase)) bgQ = bgQ.Where(g1 => g1.DateEnd == null);

            var bgs = await bgQ.AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(bankCode))
            {
                var bFilter = bankCode.Trim();
                bgs = bgs.Where(b => string.Equals(b.BankCode, bFilter, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(CleanBankParent(b.BankCode, bankMap), bFilter, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var grouped = bgs.GroupBy(b => new
            {
                BankCodeParent = CleanBankParent(b.BankCode, bankMap),
                Month = b.DateOpen!.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture)
            }).ToList();

            var monthTotals = grouped.GroupBy(x => x.Key.Month)
                .ToDictionary(k => k.Key, v => v.Sum(g2 => g2.Sum(b => b.TotalAmount)));

            var monthlyRows = new List<BankShareMonthRow>();
            foreach (var grp in grouped.OrderBy(x => x.Key.Month).ThenBy(x => x.Key.BankCodeParent))
            {
                var amt = grp.Sum(b => b.TotalAmount);
                var mTot = monthTotals.TryGetValue(grp.Key.Month, out var mt) && mt > 0m ? mt : 1m;
                var weightedFee = amt > 0m ? grp.Sum(b => b.TotalAmount * (b.Fee ?? 0m) / 100m) / amt * 100m : 0m;
                bankMap.TryGetValue(grp.Key.BankCodeParent, out var parentObj);

                monthlyRows.Add(new BankShareMonthRow
                {
                    BankCodeParent = grp.Key.BankCodeParent,
                    BankName = parentObj?.BankName ?? grp.Key.BankCodeParent,
                    Month = grp.Key.Month,
                    TotalAmount = Math.Round(amt, 2),
                    MarketPercent = Math.Round(amt / mTot * 100m, 2),
                    FeeAvg = Math.Round(weightedFee, 2)
                });
            }

            var grandTotal = monthlyRows.Sum(r => r.TotalAmount);
            var cumulative = monthlyRows.GroupBy(r => new { r.BankCodeParent, r.BankName })
                .Select(grp =>
                {
                    var tot = grp.Sum(x => x.TotalAmount);
                    return new
                    {
                        grp.Key.BankCodeParent,
                        grp.Key.BankName,
                        TotalAmount = Math.Round(tot, 2),
                        MarketPercent = grandTotal > 0m ? Math.Round(tot / grandTotal * 100m, 2) : 0m
                    };
                })
                .OrderByDescending(x => x.TotalAmount)
                .ToList();

            return (null, new
            {
                dateOpenFrom = fMo.ToString("yyyy-MM"),
                dateOpenTo = tMo.ToString("yyyy-MM"),
                months = EnumerateMonths(fMo, tMo),
                source = isWh ? "WH" : "LIVE",
                grandTotal = Math.Round(grandTotal, 2),
                cumulative,
                items = monthlyRows
            }, monthlyRows);
        }

        g.MapGet("/guarantee-market-share", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dateOpenFrom, string? dateOpenTo, string? dealerCode, string? bankCode,
            string? guaranteeType, string? paidStatus, string? checkWH, string? userDealerCode) =>
        {
            var (err, payload, _) = await RunGuaranteeMarketShareAsync(db, t, user, dateOpenFrom, dateOpenTo, dealerCode, bankCode, guaranteeType, paidStatus, checkWH, userDealerCode);
            return err ?? Results.Ok(payload);
        });

        g.MapGet("/guarantee-market-share/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dateOpenFrom, string? dateOpenTo, string? dealerCode, string? bankCode,
            string? guaranteeType, string? paidStatus, string? checkWH, string? userDealerCode) =>
        {
            var (err, _, rows) = await RunGuaranteeMarketShareAsync(db, t, user, dateOpenFrom, dateOpenTo, dealerCode, bankCode, guaranteeType, paidStatus, checkWH, userDealerCode);
            if (err != null) return err;
            return CsvResult("GuaranteeMarketShare.csv",
                new[] { "BankCodeParent", "BankName", "Month", "TotalAmount", "MarketPercent", "FeeAvg" },
                rows!.Select(x => new object?[] { x.BankCodeParent, x.BankName, x.Month, x.TotalAmount, x.MarketPercent, x.FeeAvg }));
        });

        // =========================================================================
        // 8. FrmBaoCaoThiPhanBaoLanh_ChoVayDaiLy_BieuDoVay — EU Loan & Dealer Loan Chart
        // =========================================================================
        static async Task<(IResult? err, object? payload, List<LoanChartRow>? rows)> RunLoanMarketChartAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? mode, string? fromMonth, string? toMonth, string? dealerCode, string? bankCode, string? checkWH, string? userDealerCode)
        {
            var isWh = CheckWhFlag(checkWH);
            var m = string.IsNullOrWhiteSpace(mode) ? "DEALER" : mode.Trim().ToUpperInvariant();
            var errCode = m == "EU"
                ? "ErrHTC.Rpt_DLSDealLoanEUBankMarketSum_01"
                : (isWh ? "ErrHTC.Rpt_PmtPaymentLoanBankMarketSum_01_WH" : "ErrHTC.Rpt_PmtPaymentLoanBankMarketSum_01_Main");

            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, dealerCode, "ErrHTC") is { } denied)
                return (denied, null, null);

            if (!TryParseMonth(fromMonth, out var fMo) || !TryParseMonth(toMonth, out var tMo))
                return (Results.BadRequest(new { error = errCode, message = "Từ tháng / Đến tháng phải có định dạng YYYY-MM." }), null, null);
            if (fMo > tMo)
                return (Results.BadRequest(new { error = errCode, message = "Từ tháng không được lớn hơn đến tháng." }), null, null);
            if (tMo >= fMo.AddMonths(24))
                return (Results.BadRequest(new { error = errCode, message = "Khoảng thời gian báo cáo tối đa 24 tháng." }), null, null);

            var targetDealer = !isHtc ? effUserDealer : (string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim());
            var endDt = tMo.AddMonths(1).AddTicks(-1);
            var bankMap = await db.MstBanks.AsNoTracking().Where(b => b.OrgId == t.OrgId).ToDictionaryAsync(b => b.BankCode, StringComparer.OrdinalIgnoreCase);

            var rows = new List<LoanChartRow>();
            if (m == "EU")
            {
                var dealsQ = db.DealerDeals.AsNoTracking()
                    .Where(d => d.OrgId == t.OrgId && d.SalesType != "F7" && d.BankCode != null && d.BankCode != ""
                        && d.DealDate >= fMo && d.DealDate <= endDt);
                if (!string.IsNullOrWhiteSpace(targetDealer)) dealsQ = dealsQ.Where(d => d.DealerCode == targetDealer);
                var dealList = await dealsQ.ToListAsync();
                var dIds = dealList.Select(d => d.Id).ToHashSet();
                var dMap = dealList.ToDictionary(d => d.Id);

                var dtls = dIds.Count == 0
                    ? new()
                    : await db.DealerDealDetails.AsNoTracking()
                        .Where(dd => dd.OrgId == t.OrgId && dIds.Contains(dd.DealId))
                        .ToListAsync();

                var grouped = dtls.Select(dd => new
                {
                    BankCodeParent = (dMap[dd.DealId].BankCode ?? "").Trim(),
                    Month = dMap[dd.DealId].DealDate.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    Amount = dd.PriceAFVAT > 0m ? dd.PriceAFVAT : (dd.Price ?? 0m)
                }).Where(x => string.IsNullOrWhiteSpace(bankCode) || string.Equals(x.BankCodeParent, bankCode.Trim(), StringComparison.OrdinalIgnoreCase))
                  .GroupBy(x => new { x.BankCodeParent, x.Month }).ToList();

                var monthCounts = grouped.GroupBy(x => x.Key.Month).ToDictionary(k => k.Key, v => v.Sum(g1 => g1.Count()));
                foreach (var grp in grouped.OrderBy(x => x.Key.Month).ThenBy(x => x.Key.BankCodeParent))
                {
                    var cnt = grp.Count();
                    var mCnt = monthCounts.TryGetValue(grp.Key.Month, out var mc) && mc > 0 ? mc : 1;
                    bankMap.TryGetValue(grp.Key.BankCodeParent, out var bObj);
                    rows.Add(new LoanChartRow
                    {
                        Mode = "EU",
                        BankCodeParent = grp.Key.BankCodeParent,
                        BankName = bObj?.BankName ?? grp.Key.BankCodeParent,
                        Month = grp.Key.Month,
                        QtyOrCount = cnt,
                        TotalAmount = Math.Round(grp.Sum(x => x.Amount), 2),
                        MarketPercent = Math.Round(cnt * 100m / mCnt, 2)
                    });
                }
            }
            else
            {
                var pmtQ = db.PmtPayments.AsNoTracking()
                    .Where(p => p.OrgId == t.OrgId && p.Funds == "0" && p.PaymentStatus == "F"
                        && p.PaymentEndDate != null && p.PaymentEndDate >= fMo && p.PaymentEndDate <= endDt);
                if (!string.IsNullOrWhiteSpace(targetDealer)) pmtQ = pmtQ.Where(p => p.DealerCode == targetDealer);
                var pmts = await pmtQ.ToListAsync();

                var grouped = pmts.Select(p => new
                {
                    BankCodeParent = CleanBankParent(p.BankLending ?? p.BankCodeSend, bankMap),
                    Month = p.PaymentEndDate!.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    Amount = p.TotalAmount ?? 0m
                }).Where(x => string.IsNullOrWhiteSpace(bankCode) || string.Equals(x.BankCodeParent, bankCode.Trim(), StringComparison.OrdinalIgnoreCase))
                  .GroupBy(x => new { x.BankCodeParent, x.Month }).ToList();

                var monthTotals = grouped.GroupBy(x => x.Key.Month).ToDictionary(k => k.Key, v => v.Sum(g1 => g1.Sum(p => p.Amount)));
                foreach (var grp in grouped.OrderBy(x => x.Key.Month).ThenBy(x => x.Key.BankCodeParent))
                {
                    var amt = grp.Sum(x => x.Amount);
                    var mTot = monthTotals.TryGetValue(grp.Key.Month, out var mt) && mt > 0m ? mt : 1m;
                    bankMap.TryGetValue(grp.Key.BankCodeParent, out var bObj);
                    rows.Add(new LoanChartRow
                    {
                        Mode = "DEALER",
                        BankCodeParent = grp.Key.BankCodeParent,
                        BankName = bObj?.BankName ?? grp.Key.BankCodeParent,
                        Month = grp.Key.Month,
                        QtyOrCount = grp.Count(),
                        TotalAmount = Math.Round(amt, 2),
                        MarketPercent = Math.Round(amt / mTot * 100m, 2)
                    });
                }
            }

            return (null, new
            {
                mode = m,
                fromMonth = fMo.ToString("yyyy-MM"),
                toMonth = tMo.ToString("yyyy-MM"),
                months = EnumerateMonths(fMo, tMo),
                source = isWh ? "WH" : "LIVE",
                count = rows.Count,
                items = rows
            }, rows);
        }

        g.MapGet("/loan-market-chart", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? mode, string? fromMonth, string? toMonth, string? dealerCode, string? bankCode, string? checkWH, string? userDealerCode) =>
        {
            var (err, payload, _) = await RunLoanMarketChartAsync(db, t, user, mode, fromMonth, toMonth, dealerCode, bankCode, checkWH, userDealerCode);
            return err ?? Results.Ok(payload);
        });

        g.MapGet("/loan-market-chart/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? mode, string? fromMonth, string? toMonth, string? dealerCode, string? bankCode, string? checkWH, string? userDealerCode) =>
        {
            var (err, _, rows) = await RunLoanMarketChartAsync(db, t, user, mode, fromMonth, toMonth, dealerCode, bankCode, checkWH, userDealerCode);
            if (err != null) return err;
            return CsvResult("LoanMarketChart.csv",
                new[] { "Mode", "BankCodeParent", "BankName", "Month", "QtyOrCount", "TotalAmount", "MarketPercent" },
                rows!.Select(x => new object?[] { x.Mode, x.BankCodeParent, x.BankName, x.Month, x.QtyOrCount, x.TotalAmount, x.MarketPercent }));
        });

        // =========================================================================
        // 9. FrmBaoCaoThiPhanBaoLanh_ChoVayDaiLy_ChiTietVayTheoDaiLy — Dealer Loan Market Detail
        // =========================================================================
        static async Task<(IResult? err, object? payload, List<DealerLoanDetailRow>? rows)> RunDealerLoanMarketDetailAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? paymentEndFrom, string? paymentEndTo, string? dealerCode, string? bankCode, string? checkWH, string? userDealerCode)
        {
            var isWh = CheckWhFlag(checkWH);
            var errCode = isWh ? "ErrHTC.Rpt_PmtPaymentLoanBankMarketSum_01_WH" : "ErrHTC.Rpt_PmtPaymentLoanBankMarketSum_01_Main";
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, dealerCode, "ErrHTC") is { } denied)
                return (denied, null, null);

            if (!TryParseMonth(paymentEndFrom, out var fMo) || !TryParseMonth(paymentEndTo, out var tMo))
                return (Results.BadRequest(new { error = errCode, message = "Từ tháng / Đến tháng giải ngân phải có định dạng YYYY-MM." }), null, null);
            if (fMo > tMo)
                return (Results.BadRequest(new { error = errCode, message = "Từ tháng không được lớn hơn đến tháng." }), null, null);
            if (tMo >= fMo.AddMonths(24))
                return (Results.BadRequest(new { error = errCode, message = "Khoảng thời gian báo cáo tối đa 24 tháng." }), null, null);

            var targetDealer = !isHtc ? effUserDealer : (string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim());
            var endDt = tMo.AddMonths(1).AddTicks(-1);

            var bankMap = await db.MstBanks.AsNoTracking().Where(b => b.OrgId == t.OrgId).ToDictionaryAsync(b => b.BankCode, StringComparer.OrdinalIgnoreCase);
            var dealerMap = await db.Dealers.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToDictionaryAsync(d => d.DealerCode, d => d.DealerName, StringComparer.OrdinalIgnoreCase);

            var pmtQ = db.PmtPayments.AsNoTracking()
                .Where(p => p.OrgId == t.OrgId && p.Funds == "0" && p.PaymentStatus == "F"
                    && p.PaymentEndDate != null && p.PaymentEndDate >= fMo && p.PaymentEndDate <= endDt);
            if (!string.IsNullOrWhiteSpace(targetDealer)) pmtQ = pmtQ.Where(p => p.DealerCode == targetDealer);

            var pmts = await pmtQ.ToListAsync();
            var filtered = pmts.Select(p => new
            {
                Pmt = p,
                BankCodeParent = CleanBankParent(p.BankLending ?? p.BankCodeSend, bankMap),
                Month = p.PaymentEndDate!.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture)
            }).Where(x => string.IsNullOrWhiteSpace(bankCode) || string.Equals(x.BankCodeParent, bankCode.Trim(), StringComparison.OrdinalIgnoreCase))
              .ToList();

            var grouped = filtered.GroupBy(x => new { x.BankCodeParent, x.Pmt.DealerCode, x.Month }).ToList();
            var dealerMonthTotals = grouped.GroupBy(g1 => new { g1.Key.DealerCode, g1.Key.Month })
                .ToDictionary(k => (k.Key.DealerCode, k.Key.Month), v => v.Sum(x => x.Sum(p => p.Pmt.TotalAmount ?? 0m)));

            var rows = new List<DealerLoanDetailRow>();
            foreach (var grp in grouped.OrderBy(x => x.Key.DealerCode).ThenBy(x => x.Key.Month).ThenBy(x => x.Key.BankCodeParent))
            {
                var amt = grp.Sum(x => x.Pmt.TotalAmount ?? 0m);
                var dmTot = dealerMonthTotals.TryGetValue((grp.Key.DealerCode, grp.Key.Month), out var dmt) && dmt > 0m ? dmt : 1m;
                var weightedInterest = amt > 0m ? grp.Sum(x => (x.Pmt.TotalAmount ?? 0m) * (x.Pmt.InterestRate ?? 0m) / 100m) / amt * 100m : 0m;
                bankMap.TryGetValue(grp.Key.BankCodeParent, out var bObj);
                dealerMap.TryGetValue(grp.Key.DealerCode, out var dName);

                rows.Add(new DealerLoanDetailRow
                {
                    BankCodeParent = grp.Key.BankCodeParent,
                    BankName = bObj?.BankName ?? grp.Key.BankCodeParent,
                    DealerCode = grp.Key.DealerCode,
                    DealerName = dName ?? grp.Key.DealerCode,
                    PaymentEndMonth = grp.Key.Month,
                    TotalAmount = Math.Round(amt, 2),
                    MarketPercent = Math.Round(amt / dmTot * 100m, 2),
                    InterestRateAvg = Math.Round(weightedInterest, 2)
                });
            }

            var bankTotals = filtered.GroupBy(x => x.BankCodeParent)
                .Select(grp =>
                {
                    var amt = grp.Sum(x => x.Pmt.TotalAmount ?? 0m);
                    var wInt = amt > 0m ? grp.Sum(x => (x.Pmt.TotalAmount ?? 0m) * (x.Pmt.InterestRate ?? 0m) / 100m) / amt * 100m : 0m;
                    bankMap.TryGetValue(grp.Key, out var bObj);
                    return new { BankCodeParent = grp.Key, BankName = bObj?.BankName ?? grp.Key, TotalAmount = Math.Round(amt, 2), InterestRateAvg = Math.Round(wInt, 2) };
                }).OrderByDescending(x => x.TotalAmount).ToList();

            return (null, new
            {
                paymentEndFrom = fMo.ToString("yyyy-MM"),
                paymentEndTo = tMo.ToString("yyyy-MM"),
                source = isWh ? "WH" : "LIVE",
                count = rows.Count,
                bankTotals,
                items = rows
            }, rows);
        }

        g.MapGet("/dealer-loan-market-detail", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? paymentEndFrom, string? paymentEndTo, string? dealerCode, string? bankCode, string? checkWH, string? userDealerCode) =>
        {
            var (err, payload, _) = await RunDealerLoanMarketDetailAsync(db, t, user, paymentEndFrom, paymentEndTo, dealerCode, bankCode, checkWH, userDealerCode);
            return err ?? Results.Ok(payload);
        });

        g.MapGet("/dealer-loan-market-detail/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? paymentEndFrom, string? paymentEndTo, string? dealerCode, string? bankCode, string? checkWH, string? userDealerCode) =>
        {
            var (err, _, rows) = await RunDealerLoanMarketDetailAsync(db, t, user, paymentEndFrom, paymentEndTo, dealerCode, bankCode, checkWH, userDealerCode);
            if (err != null) return err;
            return CsvResult("DealerLoanMarketDetail.csv",
                new[] { "DealerCode", "DealerName", "BankCodeParent", "BankName", "PaymentEndMonth", "TotalAmount", "MarketPercent", "InterestRateAvg" },
                rows!.Select(x => new object?[] { x.DealerCode, x.DealerName, x.BankCodeParent, x.BankName, x.PaymentEndMonth, x.TotalAmount, x.MarketPercent, x.InterestRateAvg }));
        });

        // =========================================================================
        // 10. FrmRpt_PlanRetailDtl — Rpt_PlanRetail_Get / Rpt_PlanRetail_Update
        // =========================================================================
        static async Task<(IResult? err, object? payload, List<PlanRetailDtlViewRow>? rows)> RunPlanRetailDtlAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? planMonth, string? planTimes, string? userDealerCode)
        {
            var errCode = "ErrHTC.Rpt_PlanRetail_Get";
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, dealerCode, "ErrHTC") is { } denied)
                return (denied, null, null);

            var targetDealer = !isHtc ? effUserDealer! : (dealerCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(targetDealer))
                return (Results.BadRequest(new { error = errCode, message = "Mã đại lý (DealerCode) bắt buộc nhập!" }), null, null);
            if (!TryParseMonth(planMonth, out var pMo))
                return (Results.BadRequest(new { error = errCode, message = "Tháng dự kiến (PlanMonth) phải theo định dạng YYYY-MM!" }), null, null);
            var pmStr = pMo.ToString("yyyy-MM", CultureInfo.InvariantCulture);

            var headerQ = db.PlanRetails.AsNoTracking()
                .Where(p => p.OrgId == t.OrgId && p.DealerCode == targetDealer && p.PlanMonth == pmStr);
            if (!string.IsNullOrWhiteSpace(planTimes))
                headerQ = headerQ.Where(p => p.PlanTimes == planTimes.Trim());

            var header = await headerQ.OrderByDescending(p => p.Id).FirstOrDefaultAsync();
            if (header == null)
                return (Results.NotFound(new { error = "ErrHTC.Rpt_PlanRetail_CheckDB_PlanRetailNotFound", message = $"Không tìm thấy kế hoạch bán lẻ {targetDealer} tháng {pmStr}." }), null, null);

            var dtls = await db.PlanRetailDtls.AsNoTracking().Where(d => d.OrgId == t.OrgId && d.PlanRetailId == header.Id).OrderBy(d => d.ModelCode).ThenBy(d => d.SpecCode).ToListAsync();
            var modelPlans = await db.PlanRetailModels.AsNoTracking().Where(m => m.OrgId == t.OrgId && m.PlanRetailId == header.Id).ToListAsync();
            var specMap = await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.SpecCode, s => s.SpecDesc, StringComparer.OrdinalIgnoreCase);

            var pt = int.TryParse(header.PlanTimes, out var ptNum) ? ptNum : 1;
            var dayOfMonth = Math.Max(1, Math.Min(DateTime.UtcNow.Day, DateTime.DaysInMonth(pMo.Year, pMo.Month)));

            var viewRows = dtls.Select(d =>
            {
                var qtyPlanInv = pt switch
                {
                    1 => d.QtyPlan1st,
                    2 => d.QtyPlan2nd,
                    3 => d.QtyPlan3rd,
                    4 => d.QtyPlan4th,
                    5 => d.QtyPlan5th,
                    _ => d.QtyPlan6th
                };
                var signPct = d.QtyCtrSignTarget > 0 ? Math.Round(d.QtyNewSignInMonth * 100.0 / d.QtyCtrSignTarget, 2) : 0.0;
                var retPct = qtyPlanInv > 0 ? Math.Round(d.QtyRetailed * 100.0 / qtyPlanInv, 2) : 0.0;
                var retCtrPct = qtyPlanInv > 0 ? Math.Round(d.QtyRetailAndCtr * 100.0 / qtyPlanInv, 2) : 0.0;
                specMap.TryGetValue(d.SpecCode, out var sDesc);
                return new PlanRetailDtlViewRow
                {
                    Id = d.Id,
                    ModelCode = d.ModelCode,
                    SpecCode = d.SpecCode,
                    SpecDescription = sDesc ?? d.SpecCode,
                    ColorCode = d.ColorCode ?? "",
                    Quantity = d.Quantity,
                    QtyAvailDealer = d.QtyAvailDealer,
                    QtyCtrSignTarget = d.QtyCtrSignTarget,
                    QtyPlan1st = d.QtyPlan1st,
                    QtyPlan2nd = d.QtyPlan2nd,
                    QtyPlan3rd = d.QtyPlan3rd,
                    QtyPlan4th = d.QtyPlan4th,
                    QtyPlan5th = d.QtyPlan5th,
                    QtyPlan6th = d.QtyPlan6th,
                    QtyPlanInvMonth = qtyPlanInv,
                    QtyNewSignInMonth = d.QtyNewSignInMonth,
                    QtyNewSignInDay = Math.Round((double)d.QtyNewSignInMonth / dayOfMonth, 2),
                    QtyNewSignPerTarget = signPct,
                    QtyRetailed = d.QtyRetailed,
                    QtyAvgRetailDay = Math.Round((double)d.QtyRetailed / dayOfMonth, 2),
                    QtyRetailedPerPlan = retPct,
                    QtyRetailAndCtr = d.QtyRetailAndCtr,
                    QtyRetailAndCtrPerPlan = retCtrPct
                };
            }).ToList();

            // Bảng phụ tổng hợp theo Model (setDBSub() trong FrmRpt_PlanRetailDtl.cs)
            var totalByModel = viewRows.GroupBy(r => r.ModelCode)
                .Select(grp =>
                {
                    var tgt = grp.Sum(x => x.QtyCtrSignTarget);
                    var nSign = grp.Sum(x => x.QtyNewSignInMonth);
                    var pInv = grp.Sum(x => x.QtyPlanInvMonth);
                    var ret = grp.Sum(x => x.QtyRetailed);
                    var retCtr = grp.Sum(x => x.QtyRetailAndCtr);
                    return new
                    {
                        ModelCode = grp.Key,
                        QtyAvailDealer = grp.Sum(x => x.QtyAvailDealer),
                        QtyCtrSignTarget = tgt,
                        QtyPlan1st = grp.Sum(x => x.QtyPlan1st),
                        QtyPlan2nd = grp.Sum(x => x.QtyPlan2nd),
                        QtyPlan3rd = grp.Sum(x => x.QtyPlan3rd),
                        QtyPlan4th = grp.Sum(x => x.QtyPlan4th),
                        QtyPlan5th = grp.Sum(x => x.QtyPlan5th),
                        QtyPlan6th = grp.Sum(x => x.QtyPlan6th),
                        QtyNewSignInMonth = nSign,
                        QtyNewSignPerTarget = tgt > 0 ? Math.Round(nSign * 100.0 / tgt, 2) : 0.0,
                        QtyRetailed = ret,
                        QtyRetailedPerPlan = pInv > 0 ? Math.Round(ret * 100.0 / pInv, 2) : 0.0,
                        QtyRetailAndCtr = retCtr,
                        QtyRetailAndCtrPerPlan = pInv > 0 ? Math.Round(retCtr * 100.0 / pInv, 2) : 0.0
                    };
                }).OrderBy(x => x.ModelCode).ToList();

            return (null, new { header, totalByModel, modelPlans, items = viewRows }, viewRows);
        }

        g.MapGet("/plan-retail-dtl", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? planMonth, string? planTimes, string? userDealerCode) =>
        {
            var (err, payload, _) = await RunPlanRetailDtlAsync(db, t, user, dealerCode, planMonth, planTimes, userDealerCode);
            return err ?? Results.Ok(payload);
        });

        g.MapPost("/plan-retail-dtl/save", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, PlanRetailDtlSaveDto dto) =>
        {
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, dto.UserDealerCode);
            var header = await db.PlanRetails.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.Id == dto.PlanRetailId);
            if (header == null)
                return Results.NotFound(new { error = "ErrHTC.Rpt_PlanRetail_CheckDB_PlanRetailNotFound", message = "Không tìm thấy kế hoạch bán lẻ." });
            if (GuardDealerScope(isHtc, effUserDealer, header.DealerCode, "ErrHTC") is { } denied)
                return denied;
            if (!string.Equals(header.PRStatus, "P", StringComparison.OrdinalIgnoreCase) && !string.Equals(header.PRStatus, "C", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "ErrHTC.Rpt_PlanRetail_CheckDB_PRStatusInvalid", message = "Chỉ được phép cập nhật kế hoạch bán lẻ ở trạng thái Chờ duyệt (P) hoặc Đóng (C)." });
            if (dto.Details == null || dto.Details.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Rpt_PlanRetail_Update", message = "Danh sách chi tiết kế hoạch không được trống." });

            var dtls = await db.PlanRetailDtls.Where(d => d.OrgId == t.OrgId && d.PlanRetailId == header.Id).ToListAsync();
            var dtlMap = dtls.ToDictionary(d => d.Id);
            foreach (var line in dto.Details)
            {
                if (line.QtyAvailDealer < 0 || line.QtyCtrSignTarget < 0 || line.QtyPlan1st < 0 || line.QtyPlan2nd < 0
                    || line.QtyPlan3rd < 0 || line.QtyPlan4th < 0 || line.QtyPlan5th < 0 || line.QtyPlan6th < 0)
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_PlanRetail_UpdateX_Rpt_PlanRetailDtlInvalid", message = "Các chỉ tiêu số lượng phải >= 0." });
                if (!dtlMap.TryGetValue(line.Id, out var entity))
                    return Results.NotFound(new { error = "ErrHTC.Rpt_PlanRetail_UpdateX_Rpt_PlanRetailDtlNotFound", message = $"Không tìm thấy dòng chi tiết Id={line.Id}." });

                entity.QtyAvailDealer = line.QtyAvailDealer;
                entity.QtyCtrSignTarget = line.QtyCtrSignTarget;
                entity.QtyPlan1st = line.QtyPlan1st;
                entity.QtyPlan2nd = line.QtyPlan2nd;
                entity.QtyPlan3rd = line.QtyPlan3rd;
                entity.QtyPlan4th = line.QtyPlan4th;
                entity.QtyPlan5th = line.QtyPlan5th;
                entity.QtyPlan6th = line.QtyPlan6th;
                entity.QtyNewSignPerTarget = entity.QtyCtrSignTarget > 0 ? Math.Round(entity.QtyNewSignInMonth * 100m / entity.QtyCtrSignTarget, 2) : 0m;
                entity.LogLUDateTime = DateTime.UtcNow;
                entity.LogLUBy = user.FindFirstValue("name") ?? "system";
            }

            if (dto.Remark != null) header.Remark = dto.Remark.Trim();
            header.UpdateDTime = DateTime.UtcNow;
            header.UpdateBy = user.FindFirstValue("name") ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { saved = true, planRetailId = header.Id, updatedCount = dto.Details.Count });
        });

        g.MapGet("/plan-retail-dtl/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? planMonth, string? planTimes, string? userDealerCode) =>
        {
            var (err, _, rows) = await RunPlanRetailDtlAsync(db, t, user, dealerCode, planMonth, planTimes, userDealerCode);
            if (err != null) return err;
            return CsvResult($"PlanRetailDtl_{dealerCode}_{planMonth}.csv",
                new[] { "ModelCode", "SpecCode", "ColorCode", "QtyAvailDealer", "QtyCtrSignTarget", "QtyPlan1st", "QtyPlan2nd", "QtyPlan3rd", "QtyPlan4th", "QtyPlan5th", "QtyPlan6th", "QtyNewSignInMonth", "QtyNewSignPerTarget", "QtyRetailed", "QtyRetailedPerPlan", "QtyRetailAndCtr", "QtyRetailAndCtrPerPlan" },
                rows!.Select(x => new object?[] { x.ModelCode, x.SpecCode, x.ColorCode, x.QtyAvailDealer, x.QtyCtrSignTarget, x.QtyPlan1st, x.QtyPlan2nd, x.QtyPlan3rd, x.QtyPlan4th, x.QtyPlan5th, x.QtyPlan6th, x.QtyNewSignInMonth, x.QtyNewSignPerTarget, x.QtyRetailed, x.QtyRetailedPerPlan, x.QtyRetailAndCtr, x.QtyRetailAndCtrPerPlan }));
        });

        // =========================================================================
        // 11. FrmBCTheoDoiKiemTraDatHang — Rpt_TheoDoiKiemTraDatHang / _WH + BPL_BusinessPlan_Get
        // =========================================================================
        static async Task<(IResult? err, object? payload, List<OrderTrackingSpecRow>? rows)> RunOrderTrackingCheckAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            int? yearPlan, string? dealerCode, string? checkWH, string? userDealerCode)
        {
            var isWh = CheckWhFlag(checkWH);
            var errCode = isWh ? "ErrHTC.Rpt_TheoDoiKiemTraDatHang_WH" : "ErrHTC.Rpt_TheoDoiKiemTraDatHang";
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, dealerCode, "ErrHTC") is { } denied)
                return (denied, null, null);

            var yr = yearPlan ?? DateTime.UtcNow.Year;
            if (yr < 2015 || yr > DateTime.UtcNow.Year + 2)
                return (Results.BadRequest(new { error = errCode, message = "Năm kế hoạch (YearPlan) không hợp lệ." }), null, null);

            var targetDealer = !isHtc ? effUserDealer : (string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim());
            if (string.IsNullOrWhiteSpace(targetDealer))
                return (Results.BadRequest(new { error = errCode, message = "Mã đại lý (DealerCode) bắt buộc nhập!" }), null, null);

            var yrStr = yr.ToString(CultureInfo.InvariantCulture);
            var prevDec = $"{yr - 1}-12";

            // Bảng tổng hợp 1: BPL_BusinessPlanDtl (chỉ lấy A2 + ACTUAL)
            var bphCodes = await db.BusinessPlanHeaders.AsNoTracking()
                .Where(h => h.OrgId == t.OrgId && h.DealerCode == targetDealer && h.YearPlan == yr
                    && h.Status == "A2" && h.Version == "ACTUAL")
                .Select(h => h.BusinessPlanCode)
                .ToListAsync();
            var bplDtls = bphCodes.Count == 0
                ? new()
                : await db.BusinessPlanDtls.AsNoTracking()
                    .Where(d => d.OrgId == t.OrgId && bphCodes.Contains(d.BusinessPlanCode))
                    .ToListAsync();

            // Dữ liệu đặt hàng DMS40SoRoots (SOType == "P") & Dự báo EstimateOrders (Status == "A2")
            var soRoots = await db.Dms40SoRoots.AsNoTracking()
                .Where(s => s.OrgId == t.OrgId && s.DealerCode == targetDealer && s.SOType == "P"
                    && s.OrderMonth != null && s.OrderMonth.Value.Year == yr)
                .ToListAsync();
            var srIds = soRoots.Select(s => s.Id).ToHashSet();
            var srMap = soRoots.ToDictionary(s => s.Id, s => s.OrderMonth!.Value.Month);
            var srDtls = srIds.Count == 0
                ? new()
                : await db.Dms40SoRootDetails.AsNoTracking()
                    .Where(sd => sd.OrgId == t.OrgId && srIds.Contains(sd.SoRootId))
                    .ToListAsync();

            var estOrders = await db.EstimateOrders.AsNoTracking()
                .Where(e => e.OrgId == t.OrgId && e.DealerCode == targetDealer && e.Status == "A2"
                    && (e.MonthEstimate.StartsWith(yrStr) || e.MonthEstimate == prevDec))
                .ToListAsync();
            var eoIds = estOrders.Select(e => e.Id).ToHashSet();
            var eoMap = estOrders.ToDictionary(e => e.Id, e => e.MonthEstimate);
            var eoLines = eoIds.Count == 0
                ? new()
                : await db.EstimateOrderLines.AsNoTracking()
                    .Where(el => el.OrgId == t.OrgId && eoIds.Contains(el.EstimateOrderId))
                    .ToListAsync();

            var specMap = await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.SpecCode, s => s.SpecDesc, StringComparer.OrdinalIgnoreCase);

            var ordBySpecMonth = new Dictionary<(string Model, string Spec, int M), int>();
            foreach (var sd in srDtls)
            {
                if (!srMap.TryGetValue(sd.SoRootId, out var mIdx) || mIdx < 1 || mIdx > 12) continue;
                var key = (sd.ModelCode ?? "", sd.SpecCode ?? "", mIdx);
                ordBySpecMonth[key] = ordBySpecMonth.GetValueOrDefault(key) + (int)Math.Round(sd.RequestedQuantity, 0);
            }

            var estBySpecMonth = new Dictionary<(string Model, string Spec, int M), int>();
            var estPrevDecBySpec = new Dictionary<(string Model, string Spec), int>();
            foreach (var el in eoLines)
            {
                if (!eoMap.TryGetValue(el.EstimateOrderId, out var em)) continue;
                if (em == prevDec)
                {
                    var key0 = (el.ModelCode ?? "", el.SpecCode ?? "");
                    estPrevDecBySpec[key0] = estPrevDecBySpec.GetValueOrDefault(key0) + (int)Math.Round(el.QtyEOrdN1, 0);
                }
                else if (em.Length >= 7 && int.TryParse(em.AsSpan(5, 2), out var mIdx))
                {
                    var key = (el.ModelCode ?? "", el.SpecCode ?? "", mIdx);
                    estBySpecMonth[key] = estBySpecMonth.GetValueOrDefault(key) + (int)Math.Round(el.QtyEOrdN1, 0);
                }
            }

            var allModelSpecs = ordBySpecMonth.Keys.Select(k => (k.Model, k.Spec))
                .Union(estBySpecMonth.Keys.Select(k => (k.Model, k.Spec)))
                .Union(estPrevDecBySpec.Keys)
                .OrderBy(x => x.Model).ThenBy(x => x.Spec)
                .ToList();

            var summaryByModel = bplDtls.GroupBy(b => b.ModelCode)
                .Select(grp =>
                {
                    var mArr = new int[12];
                    foreach (var d in grp)
                    {
                        mArr[0] += (int)Math.Round(d.Ord_QtyM1, 0); mArr[1] += (int)Math.Round(d.Ord_QtyM2, 0); mArr[2] += (int)Math.Round(d.Ord_QtyM3, 0); mArr[3] += (int)Math.Round(d.Ord_QtyM4, 0);
                        mArr[4] += (int)Math.Round(d.Ord_QtyM5, 0); mArr[5] += (int)Math.Round(d.Ord_QtyM6, 0); mArr[6] += (int)Math.Round(d.Ord_QtyM7, 0); mArr[7] += (int)Math.Round(d.Ord_QtyM8, 0);
                        mArr[8] += (int)Math.Round(d.Ord_QtyM9, 0); mArr[9] += (int)Math.Round(d.Ord_QtyM10, 0); mArr[10] += (int)Math.Round(d.Ord_QtyM11, 0); mArr[11] += (int)Math.Round(d.Ord_QtyM12, 0);
                    }
                    var ordYear = mArr.Sum();
                    var ordAct = (int)Math.Round(srDtls.Where(sd => sd.ModelCode == grp.Key).Sum(sd => sd.RequestedQuantity), 0);
                    return new
                    {
                        ModelCode = grp.Key,
                        Ord_QtyM1 = mArr[0], Ord_QtyM2 = mArr[1], Ord_QtyM3 = mArr[2], Ord_QtyM4 = mArr[3],
                        Ord_QtyM5 = mArr[4], Ord_QtyM6 = mArr[5], Ord_QtyM7 = mArr[6], Ord_QtyM8 = mArr[7],
                        Ord_QtyM9 = mArr[8], Ord_QtyM10 = mArr[9], Ord_QtyM11 = mArr[10], Ord_QtyM12 = mArr[11],
                        Ord_QtyYear = ordYear,
                        ActualOrderedYear = ordAct,
                        Ord_Rate = ordYear > 0 ? Math.Round(ordAct * 100.0 / ordYear, 2) : 0.0
                    };
                }).OrderBy(x => x.ModelCode).ToList();

            var detailRows = new List<OrderTrackingSpecRow>();
            foreach (var (model, spec) in allModelSpecs)
            {
                specMap.TryGetValue(spec, out var sDesc);
                var ordArr = new int[12];
                var estArr = new int[12];
                var diffOrdVsEst = new string[12];
                var estOld = estPrevDecBySpec.GetValueOrDefault((model, spec));
                for (int i = 0; i < 12; i++)
                {
                    ordArr[i] = ordBySpecMonth.GetValueOrDefault((model, spec, i + 1));
                    estArr[i] = estBySpecMonth.GetValueOrDefault((model, spec, i + 1));
                    var prevEst = i == 0 ? estOld : estArr[i - 1];
                    diffOrdVsEst[i] = (i == 0 || ordArr[i] == 0 || prevEst == 0)
                        ? "0%"
                        : $"{ordArr[i] * 100 / prevEst}%";
                }
                detailRows.Add(new OrderTrackingSpecRow
                {
                    ModelCode = model,
                    SpecCode = spec,
                    SpecDescription = sDesc ?? spec,
                    QtyEOrdN1_Old = estOld,
                    OrdByMonth = ordArr,
                    EstByMonth = estArr,
                    DiffOrdVsPrevEst = diffOrdVsEst,
                    TotalOrd = ordArr.Sum(),
                    TotalEst = estArr.Sum()
                });
            }

            return (null, new
            {
                dealerCode = targetDealer,
                yearPlan = yr,
                source = isWh ? "WH" : "LIVE",
                summaryByModel,
                items = detailRows
            }, detailRows);
        }

        g.MapGet("/order-tracking-check", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            int? yearPlan, string? dealerCode, string? checkWH, string? userDealerCode) =>
        {
            var (err, payload, _) = await RunOrderTrackingCheckAsync(db, t, user, yearPlan, dealerCode, checkWH, userDealerCode);
            return err ?? Results.Ok(payload);
        });

        g.MapGet("/order-tracking-check/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            int? yearPlan, string? dealerCode, string? checkWH, string? userDealerCode) =>
        {
            var (err, _, rows) = await RunOrderTrackingCheckAsync(db, t, user, yearPlan, dealerCode, checkWH, userDealerCode);
            if (err != null) return err;
            var headers = new List<string> { "ModelCode", "SpecCode", "SpecDescription", "QtyEOrdN1_Old", "TotalOrd", "TotalEst" };
            for (int m = 1; m <= 12; m++)
            {
                headers.Add($"OrdM{m}");
                headers.Add($"EstM{m}");
                headers.Add($"RateM{m}");
            }
            return CsvResult($"OrderTrackingCheck_{dealerCode}_{yearPlan}.csv",
                headers.ToArray(),
                rows!.Select(x =>
                {
                    var cols = new List<object?> { x.ModelCode, x.SpecCode, x.SpecDescription, x.QtyEOrdN1_Old, x.TotalOrd, x.TotalEst };
                    for (int m = 0; m < 12; m++)
                    {
                        cols.Add(x.OrdByMonth[m]);
                        cols.Add(x.EstByMonth[m]);
                        cols.Add(x.DiffOrdVsPrevEst[m]);
                    }
                    return cols.ToArray();
                }));
        });

        // =========================================================================
        // 12. FrmBCPivotQLDatHangTraHang — Rpt_Statistic_MnfPlOrder_New20181119 / _WH
        // =========================================================================
        static async Task<(IResult? err, object? payload, List<MnfPlOrderReportRow>? rows)> RunPivotMnfPlOrderAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? orderNo, string? createDTimeFrom, string? createDTimeTo, string? apprDTimeFrom, string? apprDTimeTo,
            string? modelCode, string? ordMonth, string? orderStatusQtyReturn, string? checkWH, string? userDealerCode)
        {
            var isWh = CheckWhFlag(checkWH);
            var errCode = isWh ? "ErrHTC.Rpt_MapVIN_WH" : "ErrHTC.Rpt_MapVIN";
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return (denied, null, null);

            DateTime? cFrom = TryParseDate(createDTimeFrom, out var cf) ? cf.Date : null;
            DateTime? cTo = TryParseDate(createDTimeTo, out var ct) ? ct.Date.AddDays(1).AddTicks(-1) : null;
            DateTime? aFrom = TryParseDate(apprDTimeFrom, out var af) ? af.Date : null;
            DateTime? aTo = TryParseDate(apprDTimeTo, out var at) ? at.Date.AddDays(1).AddTicks(-1) : null;
            if ((cFrom != null && cTo != null && cFrom > cTo) || (aFrom != null && aTo != null && aFrom > aTo))
                return (Results.BadRequest(new { error = errCode, message = "Từ ngày phải nhỏ hơn hoặc bằng đến ngày." }), null, null);

            var ordQ = db.MnfPlOrders.AsNoTracking().Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(orderNo)) ordQ = ordQ.Where(o => o.OrderNo == orderNo.Trim());
            if (!string.IsNullOrWhiteSpace(ordMonth)) ordQ = ordQ.Where(o => o.OrdMonth == ordMonth.Trim());
            if (cFrom != null) ordQ = ordQ.Where(o => o.CreatedAt >= cFrom.Value);
            if (cTo != null) ordQ = ordQ.Where(o => o.CreatedAt <= cTo.Value);
            if (aFrom != null) ordQ = ordQ.Where(o => o.SentAt != null && o.SentAt >= aFrom.Value);
            if (aTo != null) ordQ = ordQ.Where(o => o.SentAt != null && o.SentAt <= aTo.Value);

            var orders = await ordQ.OrderByDescending(o => o.CreatedAt).AsNoTracking().ToListAsync();
            var ordMap = orders.ToDictionary(o => o.Id);
            var ordNos = orders.Select(o => o.OrderNo).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var dtlQ = db.MnfPlOrderDtls.AsNoTracking().Where(d => d.OrgId == t.OrgId && ordMap.Keys.Contains(d.MnfPlOrderId));
            if (!string.IsNullOrWhiteSpace(modelCode)) dtlQ = dtlQ.Where(d => d.ModelCode == modelCode.Trim());
            var dtls = await dtlQ.ToListAsync();

            var vins = ordNos.Count == 0
                ? new()
                : await db.StoragePdiVins.AsNoTracking()
                    .Where(v => v.OrgId == t.OrgId && v.OrderNoMMSDelivery != null && ordNos.Contains(v.OrderNoMMSDelivery)
                        && v.OrdCategoryTypeMMSDelivery == "MTO" && v.PDIStorageStatus == "F")
                    .ToListAsync();

            var vinCountMap = vins.GroupBy(v => (v.OrderNoMMSDelivery ?? "", v.ModelCode ?? "", v.SpecCode ?? "", v.ColorCode ?? ""))
                .ToDictionary(k => k.Key, v => v.Count());

            var rows = new List<MnfPlOrderReportRow>();
            foreach (var d in dtls)
            {
                if (!ordMap.TryGetValue(d.MnfPlOrderId, out var o)) continue;
                var qtyVin = vinCountMap.GetValueOrDefault((o.OrderNo, d.ModelCode, d.SpecCode, d.ColorCode ?? ""));
                var qtyAppr = d.Quantity > 0 ? d.Quantity : d.QtyOrdMonthN0;
                var qtyRemain = qtyAppr - qtyVin;
                var tt = qtyRemain <= 0 ? "Hoàn thành" : "Chưa hoàn thành";

                if (orderStatusQtyReturn == "1" && qtyRemain != 0) continue;
                if (orderStatusQtyReturn == "0" && qtyRemain <= 0) continue;

                rows.Add(new MnfPlOrderReportRow
                {
                    OrderNo = o.OrderNo,
                    OrdType = o.OrdType ?? "",
                    OrdMonth = o.OrdMonth ?? "",
                    Status = o.Status ?? "",
                    CreatedAt = o.CreatedAt.ToString("yyyy-MM-dd"),
                    ApprDTime = o.SentAt?.ToString("yyyy-MM-dd") ?? "",
                    ModelCode = d.ModelCode,
                    SpecCode = d.SpecCode,
                    SpecDescription = d.SpecDescription ?? d.SpecCode,
                    ColorCode = d.ColorCode ?? "",
                    QtyOrdMonthN0 = d.QtyOrdMonthN0,
                    QtyApprMonthN0 = qtyAppr,
                    QtyVINPL = qtyVin,
                    QtyRemain = qtyRemain,
                    TTDonHang = tt
                });
            }

            var vinSet = vins.Select(v => v.VIN).Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var carStorageMap = vinSet.Count == 0
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : (await db.CarVinMasters.AsNoTracking()
                    .Where(c => c.OrgId == t.OrgId && vinSet.Contains(c.VIN))
                    .Select(c => new { c.VIN, c.StorageCodeCurrent })
                    .ToListAsync())
                    .GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(grp => grp.Key, grp => grp.Select(x => x.StorageCodeCurrent ?? "").FirstOrDefault() ?? "", StringComparer.OrdinalIgnoreCase);

            var vinList = vins.Select(v => new
            {
                v.OrderNoMMSDelivery,
                v.VIN,
                v.EngineNo,
                v.ModelCode,
                v.SpecCode,
                v.ColorCode,
                v.VINYear,
                v.OrdMonthMMSDelivery,
                StorageCodeCurrent = carStorageMap.TryGetValue(v.VIN, out var stc) ? stc : "",
                FinishDTime = v.FinishDTime?.ToString("yyyy-MM-dd HH:mm") ?? ""
            }).ToList();

            return (null, new
            {
                source = isWh ? "WH" : "LIVE",
                count = rows.Count,
                totals = new
                {
                    QtyOrdMonthN0 = rows.Sum(r => r.QtyOrdMonthN0),
                    QtyApprMonthN0 = rows.Sum(r => r.QtyApprMonthN0),
                    QtyVINPL = rows.Sum(r => r.QtyVINPL),
                    QtyRemain = rows.Sum(r => r.QtyRemain)
                },
                items = rows,
                vinDetails = vinList
            }, rows);
        }

        g.MapGet("/pivot-mnf-pl-order", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? orderNo, string? createDTimeFrom, string? createDTimeTo, string? apprDTimeFrom, string? apprDTimeTo,
            string? modelCode, string? ordMonth, string? orderStatusQtyReturn, string? checkWH, string? userDealerCode) =>
        {
            var (err, payload, _) = await RunPivotMnfPlOrderAsync(db, t, user, orderNo, createDTimeFrom, createDTimeTo, apprDTimeFrom, apprDTimeTo, modelCode, ordMonth, orderStatusQtyReturn, checkWH, userDealerCode);
            return err ?? Results.Ok(payload);
        });

        g.MapGet("/pivot-mnf-pl-order/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? orderNo, string? createDTimeFrom, string? createDTimeTo, string? apprDTimeFrom, string? apprDTimeTo,
            string? modelCode, string? ordMonth, string? orderStatusQtyReturn, string? checkWH, string? userDealerCode) =>
        {
            var (err, _, rows) = await RunPivotMnfPlOrderAsync(db, t, user, orderNo, createDTimeFrom, createDTimeTo, apprDTimeFrom, apprDTimeTo, modelCode, ordMonth, orderStatusQtyReturn, checkWH, userDealerCode);
            if (err != null) return err;
            return CsvResult("PivotMnfPlOrder.csv",
                new[] { "OrderNo", "OrdMonth", "Status", "CreatedAt", "ApprDTime", "ModelCode", "SpecCode", "ColorCode", "QtyOrdMonthN0", "QtyApprMonthN0", "QtyVINPL", "QtyRemain", "TTDonHang" },
                rows!.Select(x => new object?[] { x.OrderNo, x.OrdMonth, x.Status, x.CreatedAt, x.ApprDTime, x.ModelCode, x.SpecCode, x.ColorCode, x.QtyOrdMonthN0, x.QtyApprMonthN0, x.QtyVINPL, x.QtyRemain, x.TTDonHang }));
        });

        // =========================================================================
        // 13. FrmBCGoiYDatHang — Rpt_GoiYDatHang / Rpt_GoiYDatHang_HTC_Save / Rpt_GoiYDatHang_Dealer_Save
        // =========================================================================
        static async Task<(IResult? err, object? payload, List<OrderSuggestionRow>? rows)> RunOrderSuggestionAsync(
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? areaCode, string? htcStaffInCharge, string? baseMonth, string? userDealerCode)
        {
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, userDealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, dealerCode, "ErrHTC") is { } denied)
                return (denied, null, null);

            var targetDealer = !isHtc ? effUserDealer : (string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim());
            var m0Dt = TryParseMonth(baseMonth, out var bm) ? bm : new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1);
            var m0Str = m0Dt.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var m1Str = m0Dt.AddMonths(1).ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var m2Str = m0Dt.AddMonths(2).ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var yrStr = m0Dt.Year.ToString(CultureInfo.InvariantCulture);
            var retailFrom = m0Dt.AddMonths(-12);
            var retailTo = m0Dt.AddTicks(-1);

            var dealersQ = db.Dealers.AsNoTracking().Where(d => d.OrgId == t.OrgId && d.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(targetDealer)) dealersQ = dealersQ.Where(d => d.DealerCode == targetDealer);
            if (!string.IsNullOrWhiteSpace(htcStaffInCharge)) dealersQ = dealersQ.Where(d => d.HTCStaffInCharge == htcStaffInCharge.Trim());
            var dealers = await dealersQ.ToListAsync();

            var provinces = await db.MstProvinces.AsNoTracking().Where(p => p.OrgId == t.OrgId).ToDictionaryAsync(p => p.ProvinceCode, p => p.AreaCode ?? "", StringComparer.OrdinalIgnoreCase);
            var areas = await db.Areas.AsNoTracking().Where(a => a.OrgId == t.OrgId).ToDictionaryAsync(a => a.AreaCode, StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(areaCode))
            {
                var ac = areaCode.Trim();
                dealers = dealers.Where(d =>
                {
                    if (string.IsNullOrWhiteSpace(d.ProvinceCode) || !provinces.TryGetValue(d.ProvinceCode, out var pArea)) return false;
                    if (string.Equals(pArea, ac, StringComparison.OrdinalIgnoreCase)) return true;
                    return areas.TryGetValue(pArea, out var aObj) && string.Equals(aObj.AreaRootCode, ac, StringComparison.OrdinalIgnoreCase);
                }).ToList();
            }

            var dSet = dealers.Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var dMap = dealers.ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);

            var htcSuggests = await db.GoiYDatHangHtcs.AsNoTracking()
                .Where(g1 => g1.OrgId == t.OrgId && dSet.Contains(g1.DealerCode) && (g1.RptMonth == m0Str || g1.RptMonth == m1Str || g1.RptMonth == m2Str))
                .ToListAsync();
            var dlrSuggests = await db.GoiYDatHangDealers.AsNoTracking()
                .Where(g2 => g2.OrgId == t.OrgId && dSet.Contains(g2.DealerCode))
                .ToListAsync();

            // Doanh số bán lẻ 12 tháng gần nhất
            var deals = await db.DealerDeals.AsNoTracking()
                .Where(d => d.OrgId == t.OrgId && d.DealerCode != null && dSet.Contains(d.DealerCode) && d.DealerCodeBuyer == null)
                .Select(d => new { d.Id, d.DealerCode })
                .ToListAsync();
            var dealIds = deals.Select(d => d.Id).ToHashSet();
            var dealMap = deals.ToDictionary(d => d.Id, d => d.DealerCode ?? "");
            var dealDtls = dealIds.Count == 0
                ? new()
                : await db.DealerDealDetails.AsNoTracking()
                    .Where(dd => dd.OrgId == t.OrgId && dealIds.Contains(dd.DealId) && dd.DeliveryDate != null
                        && dd.DeliveryDate >= retailFrom && dd.DeliveryDate <= retailTo)
                    .ToListAsync();

            var vinMasterMap = await db.CarVinMasters.AsNoTracking()
                .Where(v => v.OrgId == t.OrgId && v.FlagActive == "1")
                .GroupBy(v => v.CarId ?? v.VIN)
                .Select(grp => grp.First())
                .ToListAsync();
            var vinByCarId = vinMasterMap.Where(v => !string.IsNullOrWhiteSpace(v.CarId)).ToDictionary(v => v.CarId!, StringComparer.OrdinalIgnoreCase);

            // Tồn kho + BO đầu kỳ từ CarVinMasters chưa bán lẻ
            var soldCarIds = dealDtls.Select(dd => dd.CarId).Where(c => !string.IsNullOrWhiteSpace(c)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var stockByKey = vinMasterMap
                .Where(v => !string.IsNullOrWhiteSpace(v.DealerCode) && dSet.Contains(v.DealerCode!)
                    && (string.IsNullOrWhiteSpace(v.CarId) || !soldCarIds.Contains(v.CarId!)))
                .GroupBy(v => (v.DealerCode!, v.ModelCode, v.SpecCode, v.ColorCode ?? ""))
                .ToDictionary(k => k.Key, v => v.Count());

            // Hợp đồng bán lẻ chưa hủy / chưa giao (HĐBL)
            var contracts = await db.DlrContracts.AsNoTracking()
                .Where(c => c.OrgId == t.OrgId && dSet.Contains(c.DealerCode) && (c.Status == "P" || c.Status == "A"))
                .ToListAsync();
            var ctrIds = contracts.Select(c => c.Id).ToHashSet();
            var ctrMap = contracts.ToDictionary(c => c.Id, c => c);
            var ctrDtls = ctrIds.Count == 0
                ? new()
                : await db.DlrContractDetails.AsNoTracking().Where(cd => cd.OrgId == t.OrgId && ctrIds.Contains(cd.ContractId)).ToListAsync();

            var hdblByKey = new Dictionary<(string D, string M, string S, string C), int>();
            foreach (var cd in ctrDtls)
            {
                if (!ctrMap.TryGetValue(cd.ContractId, out var c)) continue;
                var key = (c.DealerCode, cd.ModelCode ?? "", cd.SpecCode ?? "", cd.ColorCode ?? "");
                hdblByKey[key] = hdblByKey.GetValueOrDefault(key) + cd.Qty;
            }

            var retail12MByKey = new Dictionary<(string D, string M, string S, string C), int>();
            foreach (var dd in dealDtls)
            {
                if (!dealMap.TryGetValue(dd.DealId, out var dc) || string.IsNullOrWhiteSpace(dd.CarId)) continue;
                if (!vinByCarId.TryGetValue(dd.CarId, out var car)) continue;
                var key = (dc, car.ModelCode, car.SpecCode, car.ColorCode ?? "");
                retail12MByKey[key] = retail12MByKey.GetValueOrDefault(key) + 1;
            }

            var allKeys = new HashSet<(string D, string M, string S, string C)>();
            foreach (var h in htcSuggests) allKeys.Add((h.DealerCode, h.ModelCode, h.SpecCode, h.ColorExtCode));
            foreach (var dl in dlrSuggests) allKeys.Add((dl.DealerCode, dl.ModelCode, dl.SpecCode, dl.ColorExtCode));
            foreach (var k in stockByKey.Keys) allKeys.Add(k);
            foreach (var k in hdblByKey.Keys) allKeys.Add(k);
            foreach (var k in retail12MByKey.Keys) allKeys.Add(k);

            var rows = new List<OrderSuggestionRow>();
            foreach (var (d, m, s, c) in allKeys.OrderBy(x => x.D).ThenBy(x => x.M).ThenBy(x => x.S).ThenBy(x => x.C))
            {
                dMap.TryGetValue(d, out var dObj);
                var qtyM0 = (int)Math.Round(htcSuggests.FirstOrDefault(x => x.DealerCode == d && x.ModelCode == m && x.SpecCode == s && x.ColorExtCode == c && x.RptMonth == m0Str)?.Qty ?? 0m, 0);
                var qtyM1 = (int)Math.Round(htcSuggests.FirstOrDefault(x => x.DealerCode == d && x.ModelCode == m && x.SpecCode == s && x.ColorExtCode == c && x.RptMonth == m1Str)?.Qty ?? 0m, 0);
                var qtyM2 = (int)Math.Round(htcSuggests.FirstOrDefault(x => x.DealerCode == d && x.ModelCode == m && x.SpecCode == s && x.ColorExtCode == c && x.RptMonth == m2Str)?.Qty ?? 0m, 0);
                var qtyTotalHtc = qtyM0 + qtyM1 + qtyM2;

                var qtyTkBo = (int)Math.Round(dlrSuggests.FirstOrDefault(x => x.DealerCode == d && x.ModelCode == m && x.SpecCode == s && x.ColorExtCode == c && x.RptMonth == "TKBO")?.Qty ?? 0m, 0);
                var qtySum12M = retail12MByKey.GetValueOrDefault((d, m, s, c));
                var qtyAvgSale = (int)Math.Round(qtySum12M / 12.0, MidpointRounding.AwayFromZero);
                var qtyHdbl = hdblByKey.GetValueOrDefault((d, m, s, c));
                var qtyTkBoDau = stockByKey.GetValueOrDefault((d, m, s, c));
                var qtyTkBoCuoi = qtyTkBo * qtyAvgSale;
                var qtyGoiY = qtyTkBoCuoi + qtyTotalHtc - qtyTkBoDau;

                rows.Add(new OrderSuggestionRow
                {
                    DealerCode = d,
                    DealerName = dObj?.DealerName ?? d,
                    ModelCode = m,
                    SpecCode = s,
                    ColorExtCode = c,
                    Qty_AvgSale = qtyAvgSale,
                    Qty_SumLast12M = qtySum12M,
                    Qty_HTC_M0 = qtyM0,
                    Qty_HTC_M1 = qtyM1,
                    Qty_HTC_M2 = qtyM2,
                    QtyTotal_HTC = qtyTotalHtc,
                    Qty_TKBO = qtyTkBo,
                    Qty_HDBL = qtyHdbl,
                    Qty_TKBODauKy = qtyTkBoDau,
                    Qty_TKBOCuoiKy = qtyTkBoCuoi,
                    Qty_GoiYDatHang = qtyGoiY
                });
            }

            // Tổng hợp theo Đại lý + Model (kết hợp Rtl_Qty từ BusinessPlanDtls: Status == A2 & Version == ACTUAL)
            var bphs = await db.BusinessPlanHeaders.AsNoTracking()
                .Where(h => h.OrgId == t.OrgId && dSet.Contains(h.DealerCode) && h.YearPlan == m0Dt.Year
                    && h.Status == "A2" && h.Version == "ACTUAL")
                .ToDictionaryAsync(h => h.BusinessPlanCode, h => h.DealerCode, StringComparer.OrdinalIgnoreCase);
            var bpDtls = bphs.Count == 0
                ? new()
                : await db.BusinessPlanDtls.AsNoTracking()
                    .Where(bd => bd.OrgId == t.OrgId && bphs.Keys.Contains(bd.BusinessPlanCode))
                    .ToListAsync();

            var rtlByDealerModel = new Dictionary<(string D, string M), int>();
            foreach (var bd in bpDtls)
            {
                if (!bphs.TryGetValue(bd.BusinessPlanCode, out var dc)) continue;
                var sum3M = GetMonthQtyInt(bd, m0Dt.Month) + GetMonthQtyInt(bd, m0Dt.AddMonths(1).Month) + GetMonthQtyInt(bd, m0Dt.AddMonths(2).Month);
                rtlByDealerModel[(dc, bd.ModelCode)] = rtlByDealerModel.GetValueOrDefault((dc, bd.ModelCode)) + sum3M;
            }

            var summaryByDealerModel = rows.GroupBy(r => new { r.DealerCode, r.DealerName, r.ModelCode })
                .Select(grp => new
                {
                    grp.Key.DealerCode,
                    grp.Key.DealerName,
                    grp.Key.ModelCode,
                    Qty_AvgSale = grp.Sum(x => x.Qty_AvgSale),
                    QtyTotal_HTC = grp.Sum(x => x.QtyTotal_HTC),
                    Rtl_QtyTotal = rtlByDealerModel.GetValueOrDefault((grp.Key.DealerCode, grp.Key.ModelCode)),
                    Qty_HDBL = grp.Sum(x => x.Qty_HDBL),
                    Qty_TKBODauKy = grp.Sum(x => x.Qty_TKBODauKy),
                    Qty_TKBOCuoiKy = grp.Sum(x => x.Qty_TKBOCuoiKy),
                    Qty_GoiYDatHang = grp.Sum(x => x.Qty_GoiYDatHang)
                }).OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).ToList();

            return (null, new
            {
                months = new[] { m0Str, m1Str, m2Str },
                count = rows.Count,
                summaryByDealerModel,
                items = rows
            }, rows);
        }

        g.MapGet("/order-suggestion", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? areaCode, string? htcStaffInCharge, string? baseMonth, string? userDealerCode) =>
        {
            var (err, payload, _) = await RunOrderSuggestionAsync(db, t, user, dealerCode, areaCode, htcStaffInCharge, baseMonth, userDealerCode);
            return err ?? Results.Ok(payload);
        });

        g.MapPost("/order-suggestion/htc-save", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, OrderSuggestionSaveDto dto) =>
        {
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, dto.UserDealerCode);
            if (GuardHtcOnly(isHtc, effUserDealer, "ErrHTC") is { } denied)
                return denied;
            if (dto.Items == null || dto.Items.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Rpt_GoiYDatHang_HTC_Save_Input_Rpt_GoiYDatHang_HTCTblNotFound", message = "Danh sách gợi ý HTC không được trống." });

            foreach (var item in dto.Items)
            {
                if (string.IsNullOrWhiteSpace(item.DealerCode) || string.IsNullOrWhiteSpace(item.ModelCode) || string.IsNullOrWhiteSpace(item.SpecCode))
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_GoiYDatHang_HTC_Save_Input_Rpt_GoiYDatHang_HTCTblInvalid", message = "Thiếu DealerCode/ModelCode/SpecCode." });
                if (item.Qty < 0)
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_GoiYDatHang_HTC_Save_ỊnvalidValue", message = "Số lượng dự báo HTC phải >= 0." });

                var cExt = (item.ColorExtCode ?? "").Trim();
                var mo = (item.RptMonth ?? "").Trim();
                var existing = await db.GoiYDatHangHtcs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                    && x.DealerCode == item.DealerCode.Trim() && x.ModelCode == item.ModelCode.Trim()
                    && x.SpecCode == item.SpecCode.Trim() && x.ColorExtCode == cExt && x.RptMonth == mo);
                if (existing == null)
                {
                    existing = new GoiYDatHangHtc
                    {
                        OrgId = t.OrgId,
                        DealerCode = item.DealerCode.Trim(),
                        ModelCode = item.ModelCode.Trim(),
                        SpecCode = item.SpecCode.Trim(),
                        ColorExtCode = cExt,
                        RptMonth = mo
                    };
                    db.GoiYDatHangHtcs.Add(existing);
                }
                existing.Qty = item.Qty;
                existing.UpdatedAt = DateTime.UtcNow;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { saved = true, count = dto.Items.Count });
        });

        g.MapPost("/order-suggestion/dealer-save", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, OrderSuggestionSaveDto dto) =>
        {
            var (isHtc, effUserDealer) = await ResolveDealerScopeAsync(db, t.OrgId, user, dto.UserDealerCode);
            if (dto.Items == null || dto.Items.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Rpt_GoiYDatHang_Dealer_Save_Input_Rpt_GoiYDatHang_DealerTblNotFound", message = "Danh sách TKBO đại lý không được trống." });

            foreach (var item in dto.Items)
            {
                if (GuardDealerScope(isHtc, effUserDealer, item.DealerCode, "ErrHTC") is { } denied)
                    return denied;
                if (string.IsNullOrWhiteSpace(item.DealerCode) || string.IsNullOrWhiteSpace(item.ModelCode) || string.IsNullOrWhiteSpace(item.SpecCode))
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_GoiYDatHang_Dealer_Save_Input_Rpt_GoiYDatHang_DealerTblInvalid", message = "Thiếu DealerCode/ModelCode/SpecCode." });
                if (item.Qty < 0)
                    return Results.BadRequest(new { error = "ErrHTC.Rpt_GoiYDatHang_Dealer_Save_ỊnvalidValue", message = "Số lượng TKBO phải >= 0." });

                var dCode = !isHtc ? effUserDealer! : item.DealerCode.Trim();
                var cExt = (item.ColorExtCode ?? "").Trim();
                var mo = string.IsNullOrWhiteSpace(item.RptMonth) ? "TKBO" : item.RptMonth.Trim();
                var existing = await db.GoiYDatHangDealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                    && x.DealerCode == dCode && x.ModelCode == item.ModelCode.Trim()
                    && x.SpecCode == item.SpecCode.Trim() && x.ColorExtCode == cExt && x.RptMonth == mo);
                if (existing == null)
                {
                    existing = new GoiYDatHangDealer
                    {
                        OrgId = t.OrgId,
                        DealerCode = dCode,
                        ModelCode = item.ModelCode.Trim(),
                        SpecCode = item.SpecCode.Trim(),
                        ColorExtCode = cExt,
                        RptMonth = mo
                    };
                    db.GoiYDatHangDealers.Add(existing);
                }
                existing.Qty = item.Qty;
                existing.UpdatedAt = DateTime.UtcNow;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { saved = true, count = dto.Items.Count });
        });

        g.MapGet("/order-suggestion/export", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? areaCode, string? htcStaffInCharge, string? baseMonth, string? userDealerCode) =>
        {
            var (err, _, rows) = await RunOrderSuggestionAsync(db, t, user, dealerCode, areaCode, htcStaffInCharge, baseMonth, userDealerCode);
            if (err != null) return err;
            return CsvResult("OrderSuggestion.csv",
                new[] { "DealerCode", "DealerName", "ModelCode", "SpecCode", "ColorExtCode", "Qty_AvgSale", "Qty_SumLast12M", "Qty_HTC_M0", "Qty_HTC_M1", "Qty_HTC_M2", "QtyTotal_HTC", "Qty_TKBO", "Qty_HDBL", "Qty_TKBODauKy", "Qty_TKBOCuoiKy", "Qty_GoiYDatHang" },
                rows!.Select(x => new object?[] { x.DealerCode, x.DealerName, x.ModelCode, x.SpecCode, x.ColorExtCode, x.Qty_AvgSale, x.Qty_SumLast12M, x.Qty_HTC_M0, x.Qty_HTC_M1, x.Qty_HTC_M2, x.QtyTotal_HTC, x.Qty_TKBO, x.Qty_HDBL, x.Qty_TKBODauKy, x.Qty_TKBOCuoiKy, x.Qty_GoiYDatHang }));
        });
    }

    private static int GetMonthQtyInt(BusinessPlanDtl bd, int month) => (int)Math.Round(month switch
    {
        1 => bd.Rtl_QtyM1, 2 => bd.Rtl_QtyM2, 3 => bd.Rtl_QtyM3, 4 => bd.Rtl_QtyM4,
        5 => bd.Rtl_QtyM5, 6 => bd.Rtl_QtyM6, 7 => bd.Rtl_QtyM7, 8 => bd.Rtl_QtyM8,
        9 => bd.Rtl_QtyM9, 10 => bd.Rtl_QtyM10, 11 => bd.Rtl_QtyM11, 12 => bd.Rtl_QtyM12,
        _ => 0m
    }, 0);

    // ===== DTOs & Row Models (Wave 10) =====
    private sealed class CamMarketingSummaryRow
    {
        public string DealerCode { get; set; } = "";
        public string DealerName { get; set; } = "";
        public string CamMarketingNo { get; set; } = "";
        public string CamMarketingName { get; set; } = "";
        public int QtyROID { get; set; }
        public int QtyROIDCamHTC { get; set; }
        public int QtyROIDNoCamHTC { get; set; }
        public decimal TotalRevenue { get; set; }
        public decimal TotalRevenueCamHTC { get; set; }
        public decimal TotalRevenueNoCamHTC { get; set; }
        public decimal TotalPartRevenue { get; set; }
        public decimal TotalPartRevenueCamHTC { get; set; }
        public decimal TotalPartDauNhotRevenue { get; set; }
        public decimal TotalPartDauNhotRevenueCamHTC { get; set; }
        public decimal TotalQtyPartGift { get; set; }
    }

    private sealed class TotalInsDebitRow
    {
        public string InsNo { get; set; } = "";
        public string InsVieName { get; set; } = "";
        public string Address { get; set; } = "";
        public string TelePhone { get; set; } = "";
        public decimal TGD { get; set; }
        public decimal PST { get; set; }
        public decimal PSG { get; set; }
        public decimal TGC { get; set; }
    }

    private sealed class DmsClaimRow
    {
        public string ClaimCode { get; set; } = "";
        public string ClaimType { get; set; } = "";
        public string ClaimTypeName { get; set; } = "";
        public string DealerCode { get; set; } = "";
        public string DealerName { get; set; } = "";
        public string PlateNo { get; set; } = "";
        public string FrameNo { get; set; } = "";
        public string ModelName { get; set; } = "";
        public string CustomerName { get; set; } = "";
        public string CustomerPhone { get; set; } = "";
        public string CreateDTime { get; set; } = "";
        public string ReceiveDate { get; set; } = "";
        public string ClaimStatus { get; set; } = "";
        public string Content { get; set; } = "";
        public string Remark { get; set; } = "";
    }

    private sealed class ProfileGuaranteeEffectRow
    {
        public string CarId { get; set; } = "";
        public string VIN { get; set; } = "";
        public string DealerCode { get; set; } = "";
        public string DealerName { get; set; } = "";
        public string ModelCode { get; set; } = "";
        public string SpecCode { get; set; } = "";
        public string ColorCode { get; set; } = "";
        public string SOCode { get; set; } = "";
        public string OSODApprovedDate { get; set; } = "";
        public string DlrCtrNo { get; set; } = "";
        public decimal UnitPriceActual { get; set; }
        public string BankGuaranteeNo { get; set; } = "";
        public string GuaranteeNo { get; set; } = "";
        public string GrtBankCode { get; set; } = "";
        public string GrtBankName { get; set; } = "";
        public decimal GuaranteeValue { get; set; }
        public decimal GuarenteePmtAmount_AF { get; set; }
        public decimal GuaranteeValueRemain { get; set; }
        public string DateStart { get; set; } = "";
        public string DateEnd { get; set; } = "";
        public string MortageBankCode { get; set; } = "";
        public string MortageEndDate { get; set; } = "";
        public string StatusMortageEnd { get; set; } = "";
        public string DocumentsStatus { get; set; } = "";
        public string HTCInvoiceNo { get; set; } = "";
        public string HTCInvoiceDate { get; set; } = "";
        public string DocReqNo { get; set; } = "";
        public string TypeCRR { get; set; } = "";
        public string PaymentEndDate { get; set; } = "";
        public string DlvEndDate { get; set; } = "";
    }

    private sealed class DelayGuaranteeRow
    {
        public string CarId { get; set; } = "";
        public string VIN { get; set; } = "";
        public string DealerCode { get; set; } = "";
        public string DealerName { get; set; } = "";
        public string ModelCode { get; set; } = "";
        public string SpecCode { get; set; } = "";
        public string SOCode { get; set; } = "";
        public decimal UnitPriceActual { get; set; }
        public decimal DepositAmount { get; set; }
        public decimal GuaranteeValue { get; set; }
        public decimal PMPDAmountTotal_Deposit { get; set; }
        public decimal DutyCompletedPercent { get; set; }
        public string DutyCompletedPercent_Range { get; set; } = "";
        public string DepositDutyEndDate { get; set; } = "";
        public int DutyDays { get; set; }
        public string DutyDays_Range { get; set; } = "";
    }

    private sealed class BankShareMonthRow
    {
        public string BankCodeParent { get; set; } = "";
        public string BankName { get; set; } = "";
        public string Month { get; set; } = "";
        public decimal TotalAmount { get; set; }
        public decimal MarketPercent { get; set; }
        public decimal FeeAvg { get; set; }
    }

    private sealed class LoanChartRow
    {
        public string Mode { get; set; } = "";
        public string BankCodeParent { get; set; } = "";
        public string BankName { get; set; } = "";
        public string Month { get; set; } = "";
        public int QtyOrCount { get; set; }
        public decimal TotalAmount { get; set; }
        public decimal MarketPercent { get; set; }
    }

    private sealed class DealerLoanDetailRow
    {
        public string BankCodeParent { get; set; } = "";
        public string BankName { get; set; } = "";
        public string DealerCode { get; set; } = "";
        public string DealerName { get; set; } = "";
        public string PaymentEndMonth { get; set; } = "";
        public decimal TotalAmount { get; set; }
        public decimal MarketPercent { get; set; }
        public decimal InterestRateAvg { get; set; }
    }

    private sealed class PlanRetailDtlViewRow
    {
        public long Id { get; set; }
        public string ModelCode { get; set; } = "";
        public string SpecCode { get; set; } = "";
        public string SpecDescription { get; set; } = "";
        public string ColorCode { get; set; } = "";
        public int Quantity { get; set; }
        public int QtyAvailDealer { get; set; }
        public int QtyCtrSignTarget { get; set; }
        public int QtyPlan1st { get; set; }
        public int QtyPlan2nd { get; set; }
        public int QtyPlan3rd { get; set; }
        public int QtyPlan4th { get; set; }
        public int QtyPlan5th { get; set; }
        public int QtyPlan6th { get; set; }
        public int QtyPlanInvMonth { get; set; }
        public int QtyNewSignInMonth { get; set; }
        public double QtyNewSignInDay { get; set; }
        public double QtyNewSignPerTarget { get; set; }
        public int QtyRetailed { get; set; }
        public double QtyAvgRetailDay { get; set; }
        public double QtyRetailedPerPlan { get; set; }
        public int QtyRetailAndCtr { get; set; }
        public double QtyRetailAndCtrPerPlan { get; set; }
    }

    private sealed class OrderTrackingSpecRow
    {
        public string ModelCode { get; set; } = "";
        public string SpecCode { get; set; } = "";
        public string SpecDescription { get; set; } = "";
        public int QtyEOrdN1_Old { get; set; }
        public int[] OrdByMonth { get; set; } = new int[12];
        public int[] EstByMonth { get; set; } = new int[12];
        public string[] DiffOrdVsPrevEst { get; set; } = new string[12];
        public int TotalOrd { get; set; }
        public int TotalEst { get; set; }
    }

    private sealed class MnfPlOrderReportRow
    {
        public string OrderNo { get; set; } = "";
        public string OrdType { get; set; } = "";
        public string OrdMonth { get; set; } = "";
        public string Status { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public string ApprDTime { get; set; } = "";
        public string ModelCode { get; set; } = "";
        public string SpecCode { get; set; } = "";
        public string SpecDescription { get; set; } = "";
        public string ColorCode { get; set; } = "";
        public int QtyOrdMonthN0 { get; set; }
        public int QtyApprMonthN0 { get; set; }
        public int QtyVINPL { get; set; }
        public int QtyRemain { get; set; }
        public string TTDonHang { get; set; } = "";
    }

    private sealed class OrderSuggestionRow
    {
        public string DealerCode { get; set; } = "";
        public string DealerName { get; set; } = "";
        public string ModelCode { get; set; } = "";
        public string SpecCode { get; set; } = "";
        public string ColorExtCode { get; set; } = "";
        public int Qty_AvgSale { get; set; }
        public int Qty_SumLast12M { get; set; }
        public int Qty_HTC_M0 { get; set; }
        public int Qty_HTC_M1 { get; set; }
        public int Qty_HTC_M2 { get; set; }
        public int QtyTotal_HTC { get; set; }
        public int Qty_TKBO { get; set; }
        public int Qty_HDBL { get; set; }
        public int Qty_TKBODauKy { get; set; }
        public int Qty_TKBOCuoiKy { get; set; }
        public int Qty_GoiYDatHang { get; set; }
    }

    public sealed record RptKpiSaveDto(
        string? AutoID, string? DealerCode, int RptYear, int RptMonth, string? RptBy,
        int AdvisoryNumber, int EnginerNumber, int EnginerBP, int StaffOrther,
        int CavityRONumber, int CavityBPNumber, int CavityParkingNumber,
        int CountPaymentGJ, int CountWarrantyGJ, int CountLocalGJ, int CountRepairedGJ, int CountOtherGJ,
        int CountPaymentBP, int CountWarrantyBP, int CountInsurancePaymentBP, int CountLocalBP, int CountRepairedBP, int CountOrtherBP,
        decimal AmountGJPayment, decimal AmountGJWarranty, decimal AmountGJLocal,
        decimal AmountBPPayment, decimal AmountBPWarranty, decimal AmountBPPaymentInsurance, decimal AmountBPLocal,
        decimal AmountPartRO, decimal AmountPartSO, decimal AmountOill,
        decimal AmountServiceGJ, decimal AmountServiceBP, decimal HourGJ, decimal HourBP,
        string? UserDealerCode);

    public sealed record PlanRetailDtlLineDto(
        long Id, int QtyAvailDealer, int QtyCtrSignTarget,
        int QtyPlan1st, int QtyPlan2nd, int QtyPlan3rd, int QtyPlan4th, int QtyPlan5th, int QtyPlan6th);

    public sealed record PlanRetailDtlSaveDto(
        long PlanRetailId, string? Remark, List<PlanRetailDtlLineDto> Details, string? UserDealerCode);

    public sealed record OrderSuggestionLineDto(
        string DealerCode, string ModelCode, string SpecCode, string? ColorExtCode, string? RptMonth, int Qty);

    public sealed record OrderSuggestionSaveDto(
        List<OrderSuggestionLineDto> Items, string? UserDealerCode);
}

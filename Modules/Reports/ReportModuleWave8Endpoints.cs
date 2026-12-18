using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Module Reports Wave 8 — port 1:1 14 màn hình báo cáo lõi hoàn toàn độc lập trong Modules/Reports (0 dòng chạm Program.cs):
/// 1) FrmReportTotalStockInDetail.cs (2021.1.TCMotor) — BizCarSv.Inventory.Report.cs:5220 (Ser_InvReportTotalStockInDetailRpt / _WH)
/// 2) FrmReportTotalStockOutDetail.cs (2021.1.TCMotor) — BizCarSv.Inventory.Report.cs:1692 (Ser_InvReportTotalStockOutDetailRpt / _WH)
/// 3) FrmReportPartMinQuantity.cs (2021.1.TCMotor) — BizCarSv.Inventory.Report.cs:5370 (Ser_InvReportPartMinQuantity / _WH)
/// 4) FrmReportCardStock.cs (2021.1.TCMotor) — BizCarSv.Inventory.Report.cs:3962,4279 (Ser_InvReportCardStockRpt / _WH)
/// 5) FrmReportPartTopRevenue.cs (2021.1.TCMotor) — BizCarSv.Inventory.Report.cs:5771 (Ser_InvReportPartTopRevenue)
/// 6) FrmReportPartTopProfit.cs (2021.1.TCMotor) — BizCarSv.Inventory.Report.cs:5929 (Ser_InvReportPartTopProfit / _WH)
/// 7) FrmReportPartTopRotate.cs (2021.1.TCMotor) — BizCarSv.Inventory.Report.cs:6102 (Ser_InvReportPartTopRotate / _WH)
/// 8) FrmReportCustomerNotBack.cs (2021.1.TCMotor) — BizCarSv.Service.Report.cs:5652,5844 (Ser_ReportCustomerNotBack / _WH)
/// 9) FrmReportWarranty_MainPart.cs (2021.1.TCMotor) — BizCarSv.Report.Special.Warranty.cs:3189 (Rpt_DMSSer_Warranty_MainPart / _WH)
/// 10) FrmReportHRSalesManOfYear.cs (2010.HTC) — FrmReportHRSalesManOfYear.cs:121-360 (Rpt_HRSalesMan_TypeDealer / _TypeArea)
/// 11) FrmPivotBackOrder.cs (2010.HTC) — BizHTC.Report.cs:8428 &amp; Delete.BizHTC.Report.cs:202389 (RptStatistic_HTCBackOrder_SpecCode_01 / _WH)
/// 12) FrmPivotCarDocReq.cs (2010.HTC) — Delete.BizHTC.Report.cs:210462 (RptStatistic_HTC_CarDocReq / _WH)
/// 13) FrmPivotDeliveryPlan.cs (2010.HTC) — Delete.BizHTC.Report.cs:200268 (RptStatistic_HTCStock03 / _WH)
/// 14) FrmBaoCaoTiLeNganHangChoVayEndUser.cs (2010.HTC) — BizHTC.Report.cs:29015,29274 (Rpt_DLSDealLoanEUBankMarketSum_01_Main / _WH)
/// </summary>
public static class ReportModuleWave8Endpoints
{
    private static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

    private static (bool isHtc, string? userDealer) ResolveDealerScope(ClaimsPrincipal user, string? explicitUserDealer)
    {
        var claimDealer = Clean(explicitUserDealer)
            ?? Clean(user.FindFirst("dealer_code")?.Value)
            ?? Clean(user.FindFirst("dealerCode")?.Value)
            ?? Clean(user.FindFirst("DealerCode")?.Value);
        if (string.IsNullOrWhiteSpace(claimDealer) || string.Equals(claimDealer, "HTC", StringComparison.OrdinalIgnoreCase))
            return (true, "HTC");
        return (false, claimDealer.ToUpperInvariant());
    }

    private static IResult? GuardDealerScope(bool isHtc, string? effUserDealer, string? requestedDealer, string errNamespace)
    {
        if (!isHtc && effUserDealer is not null && !string.IsNullOrWhiteSpace(requestedDealer)
            && !string.Equals(requestedDealer.Trim(), effUserDealer, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(requestedDealer.Trim(), "All", StringComparison.OrdinalIgnoreCase))
        {
            var safeNs = string.Equals(errNamespace, "ErrCarSv_WH", StringComparison.OrdinalIgnoreCase) ? "ErrCarSv" : errNamespace;
            return Results.Json(new
            {
                error = $"{safeNs}.CommonAppData_MstDealerCannotAccess",
                message = $"Tài khoản đại lý {effUserDealer} không được phép tra cứu dữ liệu của đại lý {requestedDealer}!"
            }, statusCode: 403);
        }
        return null;
    }

    private static IResult GuardHtcOnly(string? effUserDealer, string errNamespace)
    {
        var safeNs = string.Equals(errNamespace, "ErrCarSv_WH", StringComparison.OrdinalIgnoreCase) ? "ErrCarSv" : errNamespace;
        return Results.Json(new
        {
            error = $"{safeNs}.CommonAppData_MstDealerCannotAccess",
            message = $"Tài khoản đại lý {effUserDealer} không được phép truy cập báo cáo cấp HTC!"
        }, statusCode: 403);
    }

    private static (DateTime? start, DateTime? end) NormalizeDateRange(DateTime? from, DateTime? to)
    {
        var s = from?.Date;
        var e = to?.Date.AddDays(1).AddTicks(-1);
        return (s, e);
    }

    private static string CsvEscape(object? v)
    {
        var s = Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }

    private static IResult CsvResult(string fileName, string[] headers, IEnumerable<object?[]> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", headers.Select(CsvEscape)));
        foreach (var r in rows)
            sb.AppendLine(string.Join(",", r.Select(CsvEscape)));
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return Results.File(bytes, "text/csv; charset=utf-8", fileName);
    }

    private static async Task<(Dictionary<(string dl, string code), ServicePart> byCode, Dictionary<(string dl, string pid), ServicePart> byId)>
        LoadPartMapsAsync(AppDbContext db, Guid orgId, bool activeOnly = false)
    {
        var q = db.ServiceParts.Where(p => p.OrgId == orgId);
        if (activeOnly) q = q.Where(p => p.FlagActive == "1");
        var parts = await q.AsNoTracking().ToListAsync();
        var byCode = new Dictionary<(string dl, string code), ServicePart>();
        var byId = new Dictionary<(string dl, string pid), ServicePart>();
        foreach (var p in parts)
        {
            var dl = (Clean(p.DealerCode) ?? "").ToUpperInvariant();
            byCode[(dl, p.PartCode.Trim().ToUpperInvariant())] = p;
            if (!string.IsNullOrWhiteSpace(p.PartID))
                byId[(dl, p.PartID.Trim().ToUpperInvariant())] = p;
        }
        return (byCode, byId);
    }

    private static ServicePart? FindPart(
        Dictionary<(string dl, string code), ServicePart> byCode,
        Dictionary<(string dl, string pid), ServicePart> byId,
        string dealerCode, string? partId, string? partCode)
    {
        var dlKey = (Clean(dealerCode) ?? "").ToUpperInvariant();
        if (!string.IsNullOrWhiteSpace(partId) && byId.TryGetValue((dlKey, partId.Trim().ToUpperInvariant()), out var p1))
            return p1;
        if (!string.IsNullOrWhiteSpace(partCode) && byCode.TryGetValue((dlKey, partCode.Trim().ToUpperInvariant()), out var p2))
            return p2;
        return null;
    }

    private static string DutyCompletedRange(double pct) => pct switch
    {
        <= 0.0 => "  0%",
        > 0.0 and < 100.0 => " > 0% và < 100%",
        >= 100.0 => "100%",
        _ => "X=0%"
    };

    private static string DutyDaysRange(int days) => days switch
    {
        <= 0 => "  < 0",
        > 0 and <= 15 => " 00-15",
        >= 16 and <= 30 => "16-30",
        >= 31 and <= 45 => "31-45",
        >= 46 and <= 60 => "46-60",
        >= 61 => "Trên 61"
    };

    private static string DutyDaysRangeCarDocReq(int days) => days switch
    {
        > 0 and <= 2 => " 00-02",
        >= 3 and <= 6 => "03-06",
        >= 7 and <= 15 => "07-15",
        >= 16 and <= 30 => "16-30",
        > 30 => "Trên 30",
        _ => "00-02"
    };

    private static string TransDeliveryRange(string raw) => raw switch
    {
        "DlvImmediate" => "Giao ngay",
        "DlvThisWeek" => "Trong tuần",
        "DlvNextWeek" => "Tuần tới",
        "DlvOverNextWeek" => "Chưa có KH",
        _ => ""
    };

    public static void MapReportWave8Endpoints(this WebApplication app)
    {
        // =========================================================================
        // W8-1: BÁO CÁO CHI TIẾT NHẬP KHO PHỤ TÙNG — FrmReportTotalStockInDetail.cs
        // Nguồn LIVE: BizCarSv.Inventory.Report.cs:5220 (Ser_InvReportTotalStockInDetailRpt)
        // =========================================================================

        app.MapGet("/api/mod/reports/total-stock-in-detail/dealers", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.FlagActive == null))
                .OrderBy(d => d.DealerCode)
                .AsNoTracking().ToListAsync();
            if (!isHtc && effUserDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            return Results.Ok(new
            {
                isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                dealers = dealers.Select(d => new { d.DealerCode, d.DealerName }).ToList()
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/total-stock-in-detail", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? fromDate, DateTime? toDate,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteTotalStockInDetailAsync(db, t, user, dealerCode, fromDate, toDate, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/total-stock-in-detail/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? fromDate, DateTime? toDate,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteTotalStockInDetailAsync(db, t, user, dealerCode, fromDate, toDate, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.PartID, x.PartCode, x.VieName, x.EngName, x.Unit,
                x.Quantity, x.Price, x.Vat, x.Amount
            });
            return CsvResult("TotalStockInDetail.csv",
                new[] { "STT", "Đại lý", "PartID", "Mã phụ tùng", "Tên tiếng Việt", "Tên tiếng Anh", "ĐVT", "Số lượng", "Đơn giá", "VAT (%)", "Thành tiền" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W8-2: BÁO CÁO CHI TIẾT XUẤT KHO PHỤ TÙNG — FrmReportTotalStockOutDetail.cs
        // Nguồn LIVE: BizCarSv.Inventory.Report.cs:1692 (Ser_InvReportTotalStockOutDetailRpt)
        // =========================================================================

        app.MapGet("/api/mod/reports/total-stock-out-detail", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? fromDate, DateTime? toDate,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteTotalStockOutDetailAsync(db, t, user, dealerCode, fromDate, toDate, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/total-stock-out-detail/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? fromDate, DateTime? toDate,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteTotalStockOutDetailAsync(db, t, user, dealerCode, fromDate, toDate, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.PartID, x.PartCode, x.VieName, x.EngName, x.Unit, x.Quantity, x.Amount
            });
            return CsvResult("TotalStockOutDetail.csv",
                new[] { "STT", "Đại lý", "PartID", "Mã phụ tùng", "Tên tiếng Việt", "Tên tiếng Anh", "ĐVT", "Số lượng", "Thành tiền" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W8-3: BÁO CÁO PHỤ TÙNG CHẠM TỒN TỐI THIỂU — FrmReportPartMinQuantity.cs
        // Nguồn LIVE: BizCarSv.Inventory.Report.cs:5370 (Ser_InvReportPartMinQuantity)
        // =========================================================================

        app.MapGet("/api/mod/reports/part-min-quantity", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? toDate, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePartMinQuantityAsync(db, t, user, dealerCode, toDate, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/part-min-quantity/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? toDate, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePartMinQuantityAsync(db, t, user, dealerCode, toDate, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.PartID, x.PartCode, x.VieName, x.EngName, x.Unit,
                x.Slc, x.MinQuantity, x.Price, x.Cost, x.Vat, x.Model, x.Note
            });
            return CsvResult("PartMinQuantity.csv",
                new[] { "STT", "Đại lý", "PartID", "Mã phụ tùng", "Tên phụ tùng", "Tên tiếng Anh", "ĐVT",
                    "Tồn cuối", "Tồn tối thiểu", "Giá bán", "Giá vốn", "VAT (%)", "Model", "Ghi chú" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W8-4: BÁO CÁO THẺ KHO PHỤ TÙNG — FrmReportCardStock.cs
        // Nguồn LIVE: BizCarSv.Inventory.Report.cs:3962,4279 (Ser_InvReportCardStockRpt)
        // =========================================================================

        app.MapGet("/api/mod/reports/card-stock/parts", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? dealerCode, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;
            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

            var parts = await db.ServiceParts
                .Where(p => p.OrgId == t.OrgId && p.FlagActive == "1")
                .OrderBy(p => p.PartCode)
                .AsNoTracking().ToListAsync();
            if (effDealer is not null)
                parts = parts.Where(p => string.Equals(Clean(p.DealerCode), effDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            return Results.Ok(new
            {
                isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                parts = parts.Select(p => new { p.DealerCode, p.PartID, p.PartCode, vieName = p.PartName ?? "", p.Unit }).ToList()
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/card-stock", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? partCode, DateTime? fromDate, DateTime? toDate,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteCardStockAsync(db, t, user, dealerCode, partCode, fromDate, toDate, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/card-stock/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? partCode, DateTime? fromDate, DateTime? toDate,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteCardStockAsync(db, t, user, dealerCode, partCode, fromDate, toDate, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.RefDate, x.RefNo, x.Remark, x.LocationName, x.RoNo, x.PlateNo,
                x.Price, x.Sld, x.Sln, x.Slx, x.BalanceQty, x.Tgd, x.Tgn, x.Tgx, x.BalanceValue
            });
            return CsvResult("CardStock.csv",
                new[] { "STT", "Ngày CT", "Số CT", "Diễn giải", "Vị trí", "Số BG/RO", "Biển số",
                    "Đơn giá", "SL đầu kỳ", "SL nhập", "SL xuất", "SL tồn", "TG đầu kỳ", "TG nhập", "TG xuất", "TG tồn" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W8-5: TOP PHỤ TÙNG DOANH THU CAO — FrmReportPartTopRevenue.cs
        // Nguồn LIVE: BizCarSv.Inventory.Report.cs:5771 (Ser_InvReportPartTopRevenue)
        // =========================================================================

        app.MapGet("/api/mod/reports/part-top-revenue", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, int? top, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePartTopRevenueAsync(db, t, user, dealerCode, fromDate, toDate, top ?? 10, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/part-top-revenue/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, int? top, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePartTopRevenueAsync(db, t, user, dealerCode, fromDate, toDate, top ?? 10, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.PartID, x.PartCode, x.VieName, x.Unit, x.AmountFinal
            });
            return CsvResult("PartTopRevenue.csv",
                new[] { "STT", "Đại lý", "PartID", "Mã phụ tùng", "Tên phụ tùng", "ĐVT", "Doanh thu (gồm VAT)" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W8-6: TOP PHỤ TÙNG LỢI NHUẬN CAO — FrmReportPartTopProfit.cs
        // Nguồn LIVE: BizCarSv.Inventory.Report.cs:5929 (Ser_InvReportPartTopProfit)
        // =========================================================================

        app.MapGet("/api/mod/reports/part-top-profit", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, int? top, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePartTopProfitAsync(db, t, user, dealerCode, fromDate, toDate, top ?? 10, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/part-top-profit/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, int? top, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePartTopProfitAsync(db, t, user, dealerCode, fromDate, toDate, top ?? 10, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.PartID, x.PartCode, x.VieName, x.Unit, x.TongGiaNhap, x.TongGiaBan, x.Profit
            });
            return CsvResult("PartTopProfit.csv",
                new[] { "STT", "Đại lý", "PartID", "Mã phụ tùng", "Tên phụ tùng", "ĐVT", "Tổng giá nhập", "Tổng giá bán", "Lợi nhuận" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W8-7: TOP PHỤ TÙNG LUÂN CHUYỂN NHANH — FrmReportPartTopRotate.cs
        // Nguồn LIVE: BizCarSv.Inventory.Report.cs:6102 (Ser_InvReportPartTopRotate)
        // =========================================================================

        app.MapGet("/api/mod/reports/part-top-rotate", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, int? top, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePartTopRotateAsync(db, t, user, dealerCode, fromDate, toDate, top ?? 10, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/part-top-rotate/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, int? top, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePartTopRotateAsync(db, t, user, dealerCode, fromDate, toDate, top ?? 10, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.PartID, x.PartCode, x.VieName, x.Unit, x.InQuantity, x.OutQuantity, x.SoLanNhap, x.SoLanXuat
            });
            return CsvResult("PartTopRotate.csv",
                new[] { "STT", "Đại lý", "PartID", "Mã phụ tùng", "Tên phụ tùng", "ĐVT", "SL nhập", "SL xuất", "Số lần nhập", "Số lần xuất" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W8-8: KHÁCH HÀNG KHÔNG QUAY LẠI LÀM DỊCH VỤ — FrmReportCustomerNotBack.cs
        // Nguồn LIVE: BizCarSv.Service.Report.cs:5652,5844 (Ser_ReportCustomerNotBack)
        // =========================================================================

        app.MapGet("/api/mod/reports/customer-not-back", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? dateCount, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteCustomerNotBackAsync(db, t, user, dealerCode, dateCount, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/customer-not-back/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? dateCount, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteCustomerNotBackAsync(db, t, user, dealerCode, dateCount, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.DealerName, x.CusName, x.Mobile, x.Address,
                x.DistrictName, x.ProvinceName, x.PlateNo, x.FrameNo, x.ModelName, x.ColorCode,
                x.WarrantyExpiresDate, x.CurrentKm, x.CurrentServiceDate
            });
            return CsvResult("CustomerNotBack.csv",
                new[] { "STT", "Mã ĐL", "Tên ĐL", "Khách hàng", "SĐT", "Địa chỉ", "Quận/Huyện", "Tỉnh/TP",
                    "Biển số", "Số khung", "Model", "Màu", "Hết hạn BH", "Số km", "Ngày DV gần nhất" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W8-9: BÁO CÁO PHỤ TÙNG CHÍNH BẢO HÀNH — FrmReportWarranty_MainPart.cs
        // Nguồn LIVE: BizCarSv.Report.Special.Warranty.cs:3189 (Rpt_DMSSer_Warranty_MainPart)
        // =========================================================================

        app.MapGet("/api/mod/reports/warranty-main-part", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, string? partCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteWarrantyMainPartAsync(db, t, user, fromDate, toDate, dealerCode, partCode, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/warranty-main-part/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, string? partCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteWarrantyMainPartAsync(db, t, user, fromDate, toDate, dealerCode, partCode, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.RowNo, x.DealerCode, x.DealerName, x.CreatedDate, x.FrameNo,
                x.WarrantyRegistrationDate, x.Km, x.ModelCode, x.OrginalCode, x.PartCode, x.VieName,
                x.Quantity, x.Factor, x.Price, x.Vat, x.AmountPart
            });
            return CsvResult("WarrantyMainPart.csv",
                new[] { "STT", "Số BCBH", "Mã ĐL", "Tên ĐL", "Ngày tạo", "Số khung", "Ngày ĐKBH", "Số Km", "Model", "Nguồn gốc",
                    "Mã PT chính", "Tên PT", "Số lượng", "Hệ số", "Đơn giá", "VAT (%)", "Thành tiền PT" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W8-10: BÁO CÁO NHÂN SỰ TVBH THEO NĂM — FrmReportHRSalesManOfYear.cs
        // Nguồn LIVE: FrmReportHRSalesManOfYear.cs:121-360 (Rpt_HRSalesMan_TypeDealer / _TypeArea)
        // =========================================================================

        app.MapGet("/api/mod/reports/hr-salesman-year/lookups", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .OrderBy(d => d.DealerCode)
                .AsNoTracking().ToListAsync();
            if (!isHtc && effUserDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            var areas = await db.Areas.Where(a => a.OrgId == t.OrgId).OrderBy(a => a.AreaCode).AsNoTracking().ToListAsync();
            var smTypes = await db.SalesManTypes.Where(s => s.OrgId == t.OrgId).OrderBy(s => s.SMType).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                dealers = dealers.Select(d => new { d.DealerCode, d.DealerName }).ToList(),
                areas = areas.Select(a => new { a.AreaCode, a.AreaName }).ToList(),
                smTypes = smTypes.Select(s => new { s.SMType, s.SMTypeName }).ToList()
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/hr-salesman-year", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? reportType, string? dealerCode, string? areaCode, string? smType,
            int? yearFrom, int? yearTo, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteHrSalesManYearAsync(db, t, user, reportType, dealerCode, areaCode, smType, yearFrom, yearTo, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/hr-salesman-year/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? reportType, string? dealerCode, string? areaCode, string? smType,
            int? yearFrom, int? yearTo, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteHrSalesManYearAsync(db, t, user, reportType, dealerCode, areaCode, smType, yearFrom, yearTo, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.ReportType, x.Code, x.Name, x.SmType, x.Year, x.AvgWorking, x.TotalNoWorking, x.Ratio
            });
            return CsvResult("HRSalesManOfYear.csv",
                new[] { "STT", "Chế độ", "Mã ĐL/KV", "Tên ĐL/KV", "Loại TVBH", "Năm", "TB làm việc/tháng", "Tổng nghỉ việc", "Tỷ lệ nghỉ việc (%)" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W8-11: BÁO CÁO PIVOT BACK ORDER — FrmPivotBackOrder.cs
        // Nguồn LIVE: BizHTC.Report.cs:8428 & Delete.BizHTC.Report.cs:202389
        // =========================================================================

        app.MapGet("/api/mod/reports/pivot-back-order", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, bool? isGetDetail, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePivotBackOrderAsync(db, t, user, dealerCode, isGetDetail ?? true, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/pivot-back-order/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, bool? isGetDetail, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePivotBackOrderAsync(db, t, user, dealerCode, isGetDetail ?? true, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.DetailItems.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.DealerName, x.SOCode, x.CarId, x.VIN, x.ModelCode, x.SpecDescription,
                x.ColorExtNameVN, x.LoaiThung, x.DutyCompletedPercent, x.DutyCompletedPercentRange,
                x.DutyDays, x.DutyDaysRange, x.TransDeliveryRangeType, x.Total
            });
            return CsvResult("PivotBackOrder.csv",
                new[] { "STT", "Mã ĐL", "Tên ĐL", "Số ĐH", "CarId", "VIN", "Model", "Mô tả xe", "Màu ngoại thất",
                    "Loại thùng", "% TT cọc", "Nhóm % TT", "Ngày quá hạn", "Nhóm ngày", "Kế hoạch giao", "SL" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W8-12: BÁO CÁO PIVOT ĐỀ NGHỊ GIẤY TỜ XE — FrmPivotCarDocReq.cs
        // Nguồn LIVE: Delete.BizHTC.Report.cs:210462 (RptStatistic_HTC_CarDocReq)
        // =========================================================================

        app.MapGet("/api/mod/reports/pivot-car-doc-req", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? createDateFrom, DateTime? createDateTo,
            DateTime? approvedDateFrom, DateTime? approvedDateTo,
            string? dealerCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePivotCarDocReqAsync(db, t, user, createDateFrom, createDateTo, approvedDateFrom, approvedDateTo, dealerCode, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/pivot-car-doc-req/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? createDateFrom, DateTime? createDateTo,
            DateTime? approvedDateFrom, DateTime? approvedDateTo,
            string? dealerCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePivotCarDocReqAsync(db, t, user, createDateFrom, createDateTo, approvedDateFrom, approvedDateTo, dealerCode, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.DealerName, x.DRListCode, x.DRDtlStatus, x.VIN, x.SOCode,
                x.SpecDescription, x.DeclarationNo, x.BankGuaranteeNo, x.DutyCompletedPercent,
                x.DutyCompletedPercentRange, x.DutyDays, x.DutyDaysRange, x.Total
            });
            return CsvResult("PivotCarDocReq.csv",
                new[] { "STT", "Mã ĐL", "Tên ĐL", "Mã ĐNGT", "Trạng thái dòng", "VIN", "Số ĐH", "Mô tả xe",
                    "Số TKHQ", "Số BLNH", "% TT cọc", "Nhóm % TT", "Số ngày ĐNGT", "Nhóm ngày", "SL" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W8-13: BÁO CÁO PIVOT KẾ HOẠCH GIAO XE — FrmPivotDeliveryPlan.cs
        // Nguồn LIVE: Delete.BizHTC.Report.cs:200268 (RptStatistic_HTCStock03 — HTC-only)
        // =========================================================================

        app.MapGet("/api/mod/reports/pivot-delivery-plan", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? asOfDate, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePivotDeliveryPlanAsync(db, t, user, asOfDate, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/pivot-delivery-plan/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? asOfDate, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePivotDeliveryPlanAsync(db, t, user, asOfDate, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.DealerName, x.VIN, x.ModelCode, x.SpecDesc, x.ActualSpecDesc,
                x.ColorExtNameVN, x.LoaiThung, x.RefDate, x.DeliveryRangeType, x.TransDeliveryRangeType, x.Total
            });
            return CsvResult("PivotDeliveryPlan.csv",
                new[] { "STT", "Mã ĐL", "Tên ĐL", "VIN", "Model", "Spec ĐH", "Spec thực tế",
                    "Màu ngoại thất", "Loại thùng", "Ngày tham chiếu", "Mã kỳ giao", "Kỳ giao xe", "SL" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W8-14: TỈ LỆ NGÂN HÀNG CHO VAY END USER — FrmBaoCaoTiLeNganHangChoVayEndUser.cs
        // Nguồn LIVE: BizHTC.Report.cs:29015,29274 (Rpt_DLSDealLoanEUBankMarketSum_01_Main)
        // =========================================================================

        app.MapGet("/api/mod/reports/bank-loan-eu-market/lookups", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && d.FlagActive == "1" && d.DealerCode != "HTC" && d.DealerCode != "HTC.Public")
                .OrderBy(d => d.DealerCode)
                .AsNoTracking().ToListAsync();
            if (!isHtc && effUserDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            var banks = await db.MstBanks
                .Where(b => b.OrgId == t.OrgId && b.FlagActive == "1")
                .OrderBy(b => b.BankCode)
                .AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                dealers = dealers.Select(d => new { d.DealerCode, d.DealerName }).ToList(),
                banks = banks.Select(b => new { b.BankCode, b.BankName }).ToList()
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/bank-loan-eu-market", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? dealDateFrom, DateTime? dealDateTo, string? bankCode, string? dealerCode,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteBankLoanEuMarketAsync(db, t, user, dealDateFrom, dealDateTo, bankCode, dealerCode, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/bank-loan-eu-market/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? dealDateFrom, DateTime? dealDateTo, string? bankCode, string? dealerCode,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteBankLoanEuMarketAsync(db, t, user, dealDateFrom, dealDateTo, bankCode, dealerCode, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealMonth, x.BankCode, x.BankName, x.Qty, x.QtyAll, x.BankPercent
            });
            return CsvResult("BankLoanEuMarket.csv",
                new[] { "STT", "Tháng giao dịch", "Mã ngân hàng", "Tên ngân hàng", "SL ngân hàng", "Tổng SL tháng", "Tỷ lệ (%)" },
                rows);
        }).RequireAuthorization();
    }

    // =========================================================================
    // W8-1: Chi tiết nhập kho phụ tùng
    // =========================================================================

    private sealed record StockInDetailRow(
        int Index, string DealerCode, string PartID, string PartCode, string VieName, string EngName,
        string Unit, decimal Quantity, decimal Price, decimal Vat, decimal Amount);

    private sealed record StockInDetailResponse(
        string SourceMethod, bool CheckWH, int Count, decimal TotalQuantity, decimal TotalAmount, List<StockInDetailRow> Items);

    private static async Task<(IResult? err, StockInDetailResponse? data)> ExecuteTotalStockInDetailAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, DateTime? fromDate, DateTime? toDate,
        bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var errCode = isWh ? "ErrCarSv_WH.Ser_InvReportTotalStockInDetailRpt_WH" : "ErrCarSv.Ser_InvReportTotalStockInDetailRpt";
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
            return (Results.BadRequest(new { error = errCode, message = "Từ ngày không được lớn hơn đến ngày!" }), null);

        var (dtStart, dtEnd) = NormalizeDateRange(fromDate, toDate);
        var (partByCode, partById) = await LoadPartMapsAsync(db, t.OrgId);

        var partStockIns = await db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3").AsNoTracking().ToListAsync();
        var partStockInLines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var svcStockIns = await db.ServiceStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToListAsync();
        var svcStockInLines = await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId).ToListAsync();

        var psiById = partStockIns.ToDictionary(s => s.Id);
        var ssiById = svcStockIns.ToDictionary(s => s.Id);

        var buckets = new Dictionary<(string dl, string pid, string pCode, string vie, string eng, string unit, decimal price, decimal vat), (decimal qty, decimal amt)>();

        void AddLine(string dl, string? partId, string partCode, decimal qty, decimal price, decimal vat)
        {
            var part = FindPart(partByCode, partById, dl, partId, partCode);
            if (part is null) return;
            var pid = part.PartID ?? part.PartCode;
            var pCode = part.PartCode;
            var vie = part.PartName ?? "";
            var eng = part.EngName ?? "";
            var unit = part.Unit ?? "";
            var amt = qty * price + qty * price * vat * 0.01m;
            var key = (dl.ToUpperInvariant(), pid, pCode, vie, eng, unit, price, vat);
            var cur = buckets.GetValueOrDefault(key);
            buckets[key] = (cur.qty + qty, cur.amt + amt);
        }

        foreach (var ln in partStockInLines)
        {
            if (!psiById.TryGetValue(ln.StockInId, out var hdr)) continue;
            var dl = Clean(hdr.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            if (dtStart.HasValue && hdr.StockInDate < dtStart.Value) continue;
            if (dtEnd.HasValue && hdr.StockInDate > dtEnd.Value) continue;
            AddLine(dl, ln.PartID, ln.PartCode, ln.Quantity, ln.Price, ln.VAT);
        }

        foreach (var ln in svcStockInLines)
        {
            if (!ssiById.TryGetValue(ln.ServiceStockInId, out var hdr)) continue;
            var dl = Clean(hdr.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            var dt = hdr.StockInDate ?? hdr.CreatedAt;
            if (dtStart.HasValue && dt < dtStart.Value) continue;
            if (dtEnd.HasValue && dt > dtEnd.Value) continue;
            AddLine(dl, ln.PartID, ln.PartCode, ln.Quantity, ln.Price, ln.Vat);
        }

        var items = new List<StockInDetailRow>();
        decimal totQty = 0m, totAmt = 0m;
        int idx = 0;
        foreach (var kv in buckets.OrderBy(x => x.Key.pCode).ThenBy(x => x.Key.dl).ThenBy(x => x.Key.price))
        {
            var q = Math.Round(kv.Value.qty, 2);
            var a = Math.Round(kv.Value.amt, 2);
            totQty += q;
            totAmt += a;
            items.Add(new StockInDetailRow(
                ++idx, kv.Key.dl, kv.Key.pid, kv.Key.pCode, kv.Key.vie, kv.Key.eng,
                kv.Key.unit, q, kv.Key.price, kv.Key.vat, a));
        }

        var srcMethod = isWh
            ? "Ser_InvReportTotalStockInDetailRpt_WH (BizCarSv.WH.cs)"
            : "Ser_InvReportTotalStockInDetailRpt (BizCarSv.Inventory.Report.cs:5220)";
        return (null, new StockInDetailResponse(srcMethod, isWh, items.Count, Math.Round(totQty, 2), Math.Round(totAmt, 2), items));
    }

    // =========================================================================
    // W8-2: Chi tiết xuất kho phụ tùng
    // =========================================================================

    private sealed record StockOutDetailRow(
        int Index, string DealerCode, string PartID, string PartCode, string VieName, string EngName,
        string Unit, decimal Quantity, decimal Amount);

    private sealed record StockOutDetailResponse(
        string SourceMethod, bool CheckWH, int Count, decimal TotalQuantity, decimal TotalAmount, List<StockOutDetailRow> Items);

    private static async Task<(IResult? err, StockOutDetailResponse? data)> ExecuteTotalStockOutDetailAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, DateTime? fromDate, DateTime? toDate,
        bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var errCode = isWh ? "ErrCarSv_WH.Ser_InvReportTotalStockOutDetailRpt_WH" : "ErrCarSv.Ser_InvReportTotalStockOutDetailRpt";
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
            return (Results.BadRequest(new { error = errCode, message = "Từ ngày không được lớn hơn đến ngày!" }), null);

        var (dtStart, dtEnd) = NormalizeDateRange(fromDate, toDate);
        var (partByCode, partById) = await LoadPartMapsAsync(db, t.OrgId);

        var partStockOuts = await db.PartStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3").AsNoTracking().ToListAsync();
        var partStockOutLines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var svcStockOuts = await db.ServiceStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToListAsync();
        var svcStockOutLines = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var supPayments = await db.SupplierPayments.Where(s => s.OrgId == t.OrgId && s.Status == "A").ToListAsync();
        var supPaymentLines = await db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId).ToListAsync();

        var psoById = partStockOuts.ToDictionary(s => s.Id);
        var ssoById = svcStockOuts.ToDictionary(s => s.Id);
        var supByNo = supPayments.GroupBy(s => s.PaymentNo.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var buckets = new Dictionary<(string dl, string pid, string pCode, string vie, string eng, string unit), (decimal qty, decimal amt)>();

        void AddLine(string dl, string? partId, string partCode, decimal qty, decimal price, decimal vat)
        {
            var part = FindPart(partByCode, partById, dl, partId, partCode);
            if (part is null) return;
            var pid = part.PartID ?? part.PartCode;
            var pCode = part.PartCode;
            var vie = part.PartName ?? "";
            var eng = part.EngName ?? "";
            var unit = part.Unit ?? "";
            var amt = qty * price + qty * price * vat * 0.01m;
            var key = (dl.ToUpperInvariant(), pid, pCode, vie, eng, unit);
            var cur = buckets.GetValueOrDefault(key);
            buckets[key] = (cur.qty + qty, cur.amt + amt);
        }

        foreach (var ln in partStockOutLines)
        {
            if (!psoById.TryGetValue(ln.StockOutId, out var hdr)) continue;
            var dl = Clean(hdr.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            var dt = hdr.StockOutDateTime ?? hdr.StockOutDate;
            if (dtStart.HasValue && dt < dtStart.Value) continue;
            if (dtEnd.HasValue && dt > dtEnd.Value) continue;
            AddLine(dl, ln.PartID, ln.PartCode, ln.Quantity, ln.Price ?? 0m, ln.VAT);
        }

        foreach (var ln in svcStockOutLines)
        {
            if (!ssoById.TryGetValue(ln.ServiceStockOutId, out var hdr)) continue;
            var dl = Clean(hdr.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            var dt = hdr.StockOutDate ?? hdr.CreatedAt;
            if (dtStart.HasValue && dt < dtStart.Value) continue;
            if (dtEnd.HasValue && dt > dtEnd.Value) continue;
            AddLine(dl, ln.PartID, ln.PartCode, ln.Quantity, ln.Price, ln.Vat);
        }

        foreach (var ln in supPaymentLines)
        {
            if (!supByNo.TryGetValue(ln.PaymentNo.Trim(), out var hdr)) continue;
            var dl = Clean(hdr.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            var dt = hdr.ApprovedAt ?? hdr.PaymentDate ?? hdr.CreatedAt;
            if (dtStart.HasValue && dt < dtStart.Value) continue;
            if (dtEnd.HasValue && dt > dtEnd.Value) continue;
            AddLine(dl, ln.PartID, ln.PartCode, ln.QtyPay, ln.Price, ln.Vat);
        }

        var items = new List<StockOutDetailRow>();
        decimal totQty = 0m, totAmt = 0m;
        int idx = 0;
        foreach (var kv in buckets.OrderBy(x => x.Key.pCode).ThenBy(x => x.Key.dl))
        {
            var q = Math.Round(kv.Value.qty, 2);
            var a = Math.Round(kv.Value.amt, 2);
            totQty += q;
            totAmt += a;
            items.Add(new StockOutDetailRow(++idx, kv.Key.dl, kv.Key.pid, kv.Key.pCode, kv.Key.vie, kv.Key.eng, kv.Key.unit, q, a));
        }

        var srcMethod = isWh
            ? "Ser_InvReportTotalStockOutDetailRpt_WH (BizCarSv.WH.cs)"
            : "Ser_InvReportTotalStockOutDetailRpt (BizCarSv.Inventory.Report.cs:1692)";
        return (null, new StockOutDetailResponse(srcMethod, isWh, items.Count, Math.Round(totQty, 2), Math.Round(totAmt, 2), items));
    }

    // =========================================================================
    // W8-3: Phụ tùng chạm tồn tối thiểu
    // =========================================================================

    private sealed record PartMinQtyRow(
        int Index, string DealerCode, string PartID, string PartCode, string VieName, string EngName,
        string Unit, decimal Slc, decimal MinQuantity, decimal Price, decimal Cost, decimal Vat,
        string Model, string Note, decimal Quantity, int Factor);

    private sealed record PartMinQtyResponse(
        string SourceMethod, bool CheckWH, string AsOfDate, int Count, List<PartMinQtyRow> Items);

    private static async Task<(IResult? err, PartMinQtyResponse? data)> ExecutePartMinQuantityAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, DateTime? toDate, bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        var dtTo = (toDate ?? DateTime.Today).Date;
        var dtToEnd = dtTo.AddDays(1).AddTicks(-1);

        var (partByCode, partById) = await LoadPartMapsAsync(db, t.OrgId, activeOnly: true);
        var instances = await db.PartInstances.Where(pi => pi.OrgId == t.OrgId && pi.Status != "4" && pi.Status != "5").AsNoTracking().ToListAsync();
        var svcOuts = await db.ServiceStockOuts.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.Id, s => s.Status);
        var partOuts = await db.PartStockOuts.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.Id, s => s.Status);

        var slcByPart = new Dictionary<(string dl, string pid, string pCode), (decimal slc, ServicePart part)>();

        foreach (var pi in instances)
        {
            var dl = Clean(pi.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;

            var part = FindPart(partByCode, partById, dl, pi.PartID, pi.PartCode);
            if (part is null) continue;

            if (!pi.DateIn.HasValue || pi.DateIn.Value > dtToEnd) continue;
            decimal delta = pi.Quantity;

            var outCancelled = pi.StockOutId.HasValue
                && ((svcOuts.TryGetValue(pi.StockOutId.Value, out var sSt) && sSt is "4" or "5")
                 || (partOuts.TryGetValue(pi.StockOutId.Value, out var pSt) && pSt is "4" or "5"));
            if (!outCancelled && pi.DateOut.HasValue && pi.DateOut.Value <= dtToEnd)
                delta -= pi.Quantity;

            var key = (dl.ToUpperInvariant(), part.PartID ?? part.PartCode, part.PartCode.Trim().ToUpperInvariant());
            var cur = slcByPart.TryGetValue(key, out var prev) ? prev.slc : 0m;
            slcByPart[key] = (cur + delta, part);
        }

        var items = new List<PartMinQtyRow>();
        int idx = 0;
        foreach (var kv in slcByPart.OrderBy(x => x.Value.part.PartCode).ThenBy(x => x.Key.dl))
        {
            var slc = Math.Round(kv.Value.slc, 2);
            var p = kv.Value.part;
            if (p.MinQuantity < slc) continue;
            items.Add(new PartMinQtyRow(
                ++idx, p.DealerCode ?? kv.Key.dl, p.PartID ?? p.PartCode, p.PartCode,
                p.PartName ?? "", p.EngName ?? "", p.Unit ?? "",
                slc, p.MinQuantity, p.Price, p.Cost, p.VAT ?? 0m,
                p.Model ?? "", p.Note ?? "", p.Quantity, 1));
        }

        var srcMethod = isWh
            ? "Ser_InvReportPartMinQuantity_WH (BizCarSv.WH.cs)"
            : "Ser_InvReportPartMinQuantity (BizCarSv.Inventory.Report.cs:5370)";
        return (null, new PartMinQtyResponse(srcMethod, isWh, dtTo.ToString("yyyy-MM-dd"), items.Count, items));
    }

    // =========================================================================
    // W8-4: Thẻ kho phụ tùng
    // =========================================================================

    private sealed record CardStockPartInfo(string DealerCode, string PartID, string PartCode, string VieName, string Unit, string Location);

    private sealed record CardStockRow(
        int Index, string RefDate, string RefNo, string Remark, string LocationID, string LocationName,
        string RoNo, string PlateNo, decimal Price, decimal Sld, decimal Sln, decimal Slx, decimal BalanceQty,
        decimal Tgd, decimal Tgn, decimal Tgx, decimal BalanceValue);

    private sealed record CardStockResponse(
        string SourceMethod, bool CheckWH, CardStockPartInfo PartInfo,
        decimal OpeningQty, decimal OpeningValue, decimal ClosingQty, decimal ClosingValue,
        int Count, List<CardStockRow> Items);

    private static async Task<(IResult? err, CardStockResponse? data)> ExecuteCardStockAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, string? partCode, DateTime? fromDate, DateTime? toDate,
        bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var errCode = isWh ? "ErrCarSv_WH.Ser_InvReportCardStockRpt_WH" : "ErrCarSv.Ser_InvReportCardStockRpt";
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        var reqPart = Clean(partCode);
        if (reqPart is null)
        {
            return (Results.BadRequest(new
            {
                error = "ErrCarSv.Ser_MST_Part_CheckDB_MST_PartNotFound",
                message = "Vui lòng chọn hoặc nhập mã phụ tùng cần xem thẻ kho!"
            }), null);
        }

        if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
            return (Results.BadRequest(new { error = errCode, message = "Từ ngày không được lớn hơn đến ngày!" }), null);

        var (dtStart, dtEnd) = NormalizeDateRange(fromDate, toDate);
        var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1").AsNoTracking().ToListAsync();
        var part = parts.FirstOrDefault(p =>
            (effDealer is null || string.Equals(Clean(p.DealerCode), effDealer, StringComparison.OrdinalIgnoreCase))
            && (string.Equals(p.PartCode, reqPart, StringComparison.OrdinalIgnoreCase)
                || string.Equals(p.PartID, reqPart, StringComparison.OrdinalIgnoreCase)));

        if (part is null)
        {
            return (Results.BadRequest(new
            {
                error = "ErrCarSv.Ser_MST_Part_CheckDB_MST_PartNotFound",
                message = $"Không tìm thấy phụ tùng mã {reqPart}!"
            }), null);
        }

        var partDealer = Clean(part.DealerCode) ?? effDealer ?? "";
        var locations = await db.SerMstLocations.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var locNameMap = locations
            .Where(l => !string.IsNullOrWhiteSpace(l.LocationID))
            .GroupBy(l => l.LocationID!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().LocationName ?? g.First().LocationCode ?? g.Key, StringComparer.OrdinalIgnoreCase);

        var psiMap = await db.PartStockIns.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.Id);
        var ssiMap = await db.ServiceStockIns.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.Id);
        var psiLines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var ssiLines = await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var psoMap = await db.PartStockOuts.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.Id);
        var ssoMap = await db.ServiceStockOuts.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.Id);
        var psoLines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var ssoLines = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var supPayments = await db.SupplierPayments.Where(s => s.OrgId == t.OrgId && s.Status != "P").AsNoTracking().ToListAsync();
        var supLines = await db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var supByNo = supPayments.GroupBy(s => s.PaymentNo.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var supById = supPayments.ToDictionary(s => s.Id);

        var sooLinks = await db.SerStockOutOrderStockOuts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var sooOrders = await db.SerStockOutOrders.Where(x => x.OrgId == t.OrgId).ToDictionaryAsync(x => x.Id);
        var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId).ToListAsync();
        var roByNo = ros.GroupBy(r => r.RONo.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var linkByOutId = sooLinks.GroupBy(x => x.StockOutId).ToDictionary(g => g.Key, g => g.First());

        var instances = await db.PartInstances
            .Where(pi => pi.OrgId == t.OrgId && pi.Status != "4" && pi.Status != "5")
            .AsNoTracking().ToListAsync();

        bool MatchPart(PartInstance pi) =>
            (string.IsNullOrWhiteSpace(partDealer) || string.Equals(Clean(pi.DealerCode), partDealer, StringComparison.OrdinalIgnoreCase))
            && ((!string.IsNullOrWhiteSpace(pi.PartID) && !string.IsNullOrWhiteSpace(part.PartID) && string.Equals(pi.PartID.Trim(), part.PartID.Trim(), StringComparison.OrdinalIgnoreCase))
                || string.Equals(pi.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase));

        decimal sld = 0m, tgd = 0m;
        var rawMovements = new List<(DateTime dt, string refNo, string remark, string locId, string locName, string roNo, string plateNo, decimal price, decimal sln, decimal slx, decimal tgn, decimal tgx)>();

        // Nhóm nhập kho theo (StockInId, LocationID, Price) giống SQL
        var inBuckets = new Dictionary<(long? siId, string siNo, string locId, DateTime dt, decimal price), (decimal qty, decimal amt)>();
        var outBuckets = new Dictionary<(long? soId, string soNo, string locId, DateTime dt, decimal price), (decimal qty, decimal amt)>();

        foreach (var pi in instances)
        {
            if (!MatchPart(pi)) continue;
            var locId = Clean(pi.LocationID) ?? "";

            // Xét nhập kho
            if (pi.StockInId.HasValue && pi.DateIn.HasValue)
            {
                PartStockIn? psi = null;
                ServiceStockIn? ssi = null;
                var inActive = (psiMap.TryGetValue(pi.StockInId.Value, out psi) && psi.Status is not ("4" or "5"))
                            || (ssiMap.TryGetValue(pi.StockInId.Value, out ssi) && ssi.Status is not ("4" or "5"));
                if (inActive)
                {
                    var vat = pi.SIVAT ?? 0m;
                    var inPrice = pi.SIPrice ?? 0m;
                    if (psiMap.ContainsKey(pi.StockInId.Value))
                    {
                        var ln = psiLines.FirstOrDefault(l => l.StockInId == pi.StockInId.Value && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase));
                        if (ln is not null) { vat = ln.VAT; if (inPrice == 0m) inPrice = ln.Price; }
                    }
                    else if (ssiMap.ContainsKey(pi.StockInId.Value))
                    {
                        var ln = ssiLines.FirstOrDefault(l => l.ServiceStockInId == pi.StockInId.Value && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase));
                        if (ln is not null) { vat = ln.Vat; if (inPrice == 0m) inPrice = ln.Price; }
                    }
                    var amt = pi.Quantity * inPrice * (1m + 0.01m * vat);

                    if (dtStart.HasValue && pi.DateIn.Value < dtStart.Value)
                    {
                        sld += pi.Quantity;
                        tgd += amt;
                    }
                    else if ((!dtStart.HasValue || pi.DateIn.Value >= dtStart.Value) && (!dtEnd.HasValue || pi.DateIn.Value <= dtEnd.Value))
                    {
                        var siNo = Clean(pi.StockInNo) ?? (psi?.StockInNo ?? ssi?.StockInNo ?? $"SI-{pi.StockInId}");
                        var k = (pi.StockInId, siNo, locId, pi.DateIn.Value, inPrice);
                        var cur = inBuckets.GetValueOrDefault(k);
                        inBuckets[k] = (cur.qty + pi.Quantity, cur.amt + amt);
                    }
                }
            }

            // Xét xuất kho (phiếu xuất phụ tùng / dịch vụ / xuất trả NCC)
            if (pi.Status == "2" && pi.DateOut.HasValue)
            {
                PartStockOut? pso = null;
                ServiceStockOut? sso = null;
                SupplierPayment? ssp = null;
                var outId = pi.StockOutId ?? 0;
                var soNoClean = Clean(pi.StockOutNo) ?? "";
                var isPso = pi.StockOutId.HasValue && psoMap.TryGetValue(outId, out pso) && pso.Status is not ("4" or "5");
                var isSso = !isPso && pi.StockOutId.HasValue && ssoMap.TryGetValue(outId, out sso) && sso.Status is not ("4" or "5");
                var isSsp = !isPso && !isSso && (
                    (!string.IsNullOrEmpty(soNoClean) && supByNo.TryGetValue(soNoClean, out ssp))
                    || (pi.StockOutId.HasValue && supById.TryGetValue(outId, out ssp)));

                if (isPso || isSso || isSsp)
                {
                    var outVat = 0m;
                    var outPrice = pi.SOPrice ?? 0m;
                    if (isPso)
                    {
                        var ln = psoLines.FirstOrDefault(l => l.StockOutId == outId && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase));
                        if (ln is not null) { outVat = ln.VAT; if (outPrice == 0m) outPrice = ln.Price ?? 0m; }
                    }
                    else if (isSso)
                    {
                        var ln = ssoLines.FirstOrDefault(l => l.ServiceStockOutId == outId && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase));
                        if (ln is not null) { outVat = ln.Vat; if (outPrice == 0m) outPrice = ln.Price; }
                    }
                    else if (isSsp && ssp is not null)
                    {
                        var ln = supLines.FirstOrDefault(l => string.Equals(l.PaymentNo.Trim(), ssp.PaymentNo.Trim(), StringComparison.OrdinalIgnoreCase)
                            && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase));
                        if (ln is not null) { outVat = ln.Vat; if (outPrice == 0m) outPrice = ln.Price; }
                    }
                    var inVat = pi.SIVAT ?? 0m;
                    var inVal = pi.Quantity * (pi.SIPrice ?? 0m) * (1m + 0.01m * inVat);
                    var outVal = pi.Quantity * outPrice * (1m + 0.01m * outVat);

                    if (dtStart.HasValue && pi.DateOut.Value < dtStart.Value)
                    {
                        sld -= pi.Quantity;
                        tgd -= inVal;
                    }
                    else if ((!dtStart.HasValue || pi.DateOut.Value >= dtStart.Value) && (!dtEnd.HasValue || pi.DateOut.Value <= dtEnd.Value))
                    {
                        var soNo = !string.IsNullOrEmpty(soNoClean) ? soNoClean : (pso?.StockOutNo ?? sso?.StockOutNo ?? ssp?.PaymentNo ?? $"SO-{outId}");
                        var k = (pi.StockOutId, soNo, locId, pi.DateOut.Value, outPrice);
                        var cur = outBuckets.GetValueOrDefault(k);
                        outBuckets[k] = (cur.qty + pi.Quantity, cur.amt + outVal);
                    }
                }
            }
        }

        foreach (var kv in inBuckets)
        {
            var locName = kv.Key.locId.Length > 0 && locNameMap.TryGetValue(kv.Key.locId, out var ln) ? ln : kv.Key.locId;
            rawMovements.Add((kv.Key.dt, kv.Key.siNo, "Nhập kho", kv.Key.locId, locName, "", "", kv.Key.price, kv.Value.qty, 0m, kv.Value.amt, 0m));
        }

        foreach (var kv in outBuckets)
        {
            var locName = kv.Key.locId.Length > 0 && locNameMap.TryGetValue(kv.Key.locId, out var ln) ? ln : kv.Key.locId;
            var roNo = "";
            var plateNo = "";
            if (kv.Key.soId.HasValue && linkByOutId.TryGetValue(kv.Key.soId.Value, out var lnk)
                && sooOrders.TryGetValue(lnk.StockOutOrderId, out var ord)
                && !string.IsNullOrWhiteSpace(ord.RONo))
            {
                roNo = "BG-" + ord.RONo.Trim();
                if (roByNo.TryGetValue(ord.RONo.Trim(), out var ro))
                    plateNo = ro.LicensePlate;
            }
            rawMovements.Add((kv.Key.dt, kv.Key.soNo, "Xuất kho", kv.Key.locId, locName, roNo, plateNo, kv.Key.price, 0m, kv.Value.qty, 0m, kv.Value.amt));
        }

        var items = new List<CardStockRow>();
        decimal runQty = Math.Round(sld, 2);
        decimal runVal = Math.Round(tgd, 2);
        int idx = 0;

        foreach (var m in rawMovements.OrderBy(x => x.dt).ThenBy(x => x.refNo))
        {
            runQty = Math.Round(runQty + m.sln - m.slx, 2);
            runVal = Math.Round(runVal + m.tgn - m.tgx, 2);
            items.Add(new CardStockRow(
                ++idx, m.dt.ToString("yyyy-MM-dd"), m.refNo, m.remark, m.locId, m.locName,
                m.roNo, m.plateNo, m.price, Math.Round(sld, 2), Math.Round(m.sln, 2), Math.Round(m.slx, 2), runQty,
                Math.Round(tgd, 2), Math.Round(m.tgn, 2), Math.Round(m.tgx, 2), runVal));
        }

        var info = new CardStockPartInfo(partDealer, part.PartID ?? part.PartCode, part.PartCode, part.PartName ?? "", part.Unit ?? "", part.Location ?? "");
        var srcMethod = isWh
            ? "Ser_InvReportCardStockRpt_WH (BizCarSv.WH.cs)"
            : "Ser_InvReportCardStockRpt (BizCarSv.Inventory.Report.cs:3962)";
        return (null, new CardStockResponse(srcMethod, isWh, info, Math.Round(sld, 2), Math.Round(tgd, 2), runQty, runVal, items.Count, items));
    }

    // =========================================================================
    // W8-5: Top phụ tùng doanh thu cao
    // =========================================================================

    private sealed record PartTopRevenueRow(
        int Index, string DealerCode, string PartID, string PartCode, string VieName, string Unit, decimal AmountFinal);

    private sealed record PartTopRevenueResponse(
        string SourceMethod, int Top, int Count, decimal TotalRevenue, List<PartTopRevenueRow> Items);

    private static async Task<(IResult? err, PartTopRevenueResponse? data)> ExecutePartTopRevenueAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, DateTime? fromDate, DateTime? toDate, int top, string? userDealerCode)
    {
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        if (top <= 0)
            return (Results.BadRequest(new { error = "ErrCarSv.Ser_InvReportPartTopRevenue", message = "Giá trị TOP phải lớn hơn 0!" }), null);
        if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
            return (Results.BadRequest(new { error = "ErrCarSv.Ser_InvReportPartTopRevenue", message = "Từ ngày không được lớn hơn đến ngày!" }), null);

        var (dtStart, dtEnd) = NormalizeDateRange(fromDate, toDate);
        var (partByCode, partById) = await LoadPartMapsAsync(db, t.OrgId);

        var psoMap = await db.PartStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToDictionaryAsync(s => s.Id);
        var psoLines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var ssoMap = await db.ServiceStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToDictionaryAsync(s => s.Id);
        var ssoLines = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId).ToListAsync();

        var buckets = new Dictionary<(string dl, string pid, string pCode, string vie, string unit), decimal>();

        void AddLine(string dl, string? partId, string partCode, decimal qty, decimal price, decimal vat)
        {
            var part = FindPart(partByCode, partById, dl, partId, partCode);
            if (part is null) return;
            var amt = qty * price + (qty * price) * vat * 0.01m;
            var k = (dl.ToUpperInvariant(), part.PartID ?? part.PartCode, part.PartCode, part.PartName ?? "", part.Unit ?? "");
            buckets[k] = buckets.GetValueOrDefault(k) + amt;
        }

        foreach (var ln in psoLines)
        {
            if (!psoMap.TryGetValue(ln.StockOutId, out var hdr)) continue;
            var dl = Clean(hdr.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            var dt = hdr.StockOutDateTime ?? hdr.StockOutDate;
            if (dtStart.HasValue && dt < dtStart.Value) continue;
            if (dtEnd.HasValue && dt > dtEnd.Value) continue;
            AddLine(dl, ln.PartID, ln.PartCode, ln.Quantity, ln.Price ?? 0m, ln.VAT);
        }

        foreach (var ln in ssoLines)
        {
            if (!ssoMap.TryGetValue(ln.ServiceStockOutId, out var hdr)) continue;
            var dl = Clean(hdr.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            var dt = hdr.StockOutDate ?? hdr.CreatedAt;
            if (dtStart.HasValue && dt < dtStart.Value) continue;
            if (dtEnd.HasValue && dt > dtEnd.Value) continue;
            AddLine(dl, ln.PartID, ln.PartCode, ln.Quantity, ln.Price, ln.Vat);
        }

        // Lọc AmountFinal > 0 và group TRƯỚC khi .Take(top)
        var sorted = buckets
            .Where(x => x.Value > 0m)
            .OrderByDescending(x => x.Value)
            .ThenBy(x => x.Key.pCode)
            .Take(top)
            .ToList();

        var items = new List<PartTopRevenueRow>();
        decimal totRev = 0m;
        int idx = 0;
        foreach (var kv in sorted)
        {
            var amt = Math.Round(kv.Value, 2);
            totRev += amt;
            items.Add(new PartTopRevenueRow(++idx, kv.Key.dl, kv.Key.pid, kv.Key.pCode, kv.Key.vie, kv.Key.unit, amt));
        }

        return (null, new PartTopRevenueResponse(
            "Ser_InvReportPartTopRevenue (BizCarSv.Inventory.Report.cs:5771)",
            top, items.Count, Math.Round(totRev, 2), items));
    }

    // =========================================================================
    // W8-6: Top phụ tùng lợi nhuận cao
    // =========================================================================

    private sealed record PartTopProfitRow(
        int Index, string DealerCode, string PartID, string PartCode, string VieName, string Unit,
        decimal TongGiaNhap, decimal TongGiaBan, decimal Profit);

    private sealed record PartTopProfitResponse(
        string SourceMethod, bool CheckWH, int Top, int Count, decimal TotalProfit, List<PartTopProfitRow> Items);

    private static async Task<(IResult? err, PartTopProfitResponse? data)> ExecutePartTopProfitAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, DateTime? fromDate, DateTime? toDate, int top, bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var errCode = isWh ? "ErrCarSv_WH.Ser_InvReportPartTopProfit_WH" : "ErrCarSv.Ser_InvReportPartTopProfit";
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        if (top <= 0)
            return (Results.BadRequest(new { error = errCode, message = "Giá trị TOP phải lớn hơn 0!" }), null);
        if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
            return (Results.BadRequest(new { error = errCode, message = "Từ ngày không được lớn hơn đến ngày!" }), null);

        var (dtStart, dtEnd) = NormalizeDateRange(fromDate, toDate);
        var (partByCode, partById) = await LoadPartMapsAsync(db, t.OrgId);

        var mccParams = await db.MstParams.Where(p => p.OrgId == t.OrgId && p.ParamCode == "MCC" && p.ParamType == "MCC").AsNoTracking().ToListAsync();
        var mccByDealer = mccParams.GroupBy(p => p.DealerCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (g.First().ParamValue ?? "").Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase);

        var psiFinished = await db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToListAsync();
        var ssiFinished = await db.ServiceStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToListAsync();
        var finishedInNos = new HashSet<string>(
            psiFinished.Select(s => $"{s.DealerCode}|{s.StockInNo}")
            .Concat(ssiFinished.Select(s => $"{s.DealerCode}|{s.StockInNo}")),
            StringComparer.OrdinalIgnoreCase);

        var psiLines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var ssiLines = await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var psoLines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var ssoLines = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var supPayments = await db.SupplierPayments.Where(s => s.OrgId == t.OrgId && s.Status != "P").ToListAsync();
        var supLines = await db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var supByNo = supPayments.GroupBy(s => s.PaymentNo.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var supById = supPayments.ToDictionary(s => s.Id);

        var instances = await db.PartInstances
            .Where(pi => pi.OrgId == t.OrgId && pi.Status != "4" && pi.Status != "5")
            .AsNoTracking().ToListAsync();

        var buckets = new Dictionary<(string dl, string pid, string pCode, string vie, string unit), (decimal cost, decimal rev)>();

        foreach (var pi in instances)
        {
            var dl = Clean(pi.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            if (string.IsNullOrWhiteSpace(pi.StockOutNo)) continue;
            if (!pi.DateOut.HasValue) continue;
            if (dtStart.HasValue && pi.DateOut.Value < dtStart.Value) continue;
            if (dtEnd.HasValue && (pi.DateOut.Value > dtEnd.Value || (pi.DateIn.HasValue && pi.DateIn.Value > dtEnd.Value))) continue;
            if (!string.IsNullOrWhiteSpace(pi.StockInNo) && finishedInNos.Count > 0 && !finishedInNos.Contains($"{dl}|{pi.StockInNo}")) continue;

            var part = FindPart(partByCode, partById, dl, pi.PartID, pi.PartCode);
            if (part is null) continue;

            var isFifo = !mccByDealer.TryGetValue(dl, out var mccVal) || mccVal == "FIFO";
            var inLineP = pi.StockInId.HasValue
                ? (decimal?)psiLines.FirstOrDefault(l => l.StockInId == pi.StockInId.Value && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase))?.Price
                  ?? ssiLines.FirstOrDefault(l => l.ServiceStockInId == pi.StockInId.Value && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase))?.Price
                : null;
            var inLineVat = pi.StockInId.HasValue
                ? (decimal?)psiLines.FirstOrDefault(l => l.StockInId == pi.StockInId.Value && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase))?.VAT
                  ?? ssiLines.FirstOrDefault(l => l.ServiceStockInId == pi.StockInId.Value && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase))?.Vat
                : null;
            var unitIn = inLineP ?? pi.SIPrice ?? 0m;
            var vatIn = inLineVat ?? pi.SIVAT ?? 0m;
            var cost = isFifo ? pi.Quantity * unitIn * (1m + 0.01m * vatIn) : 0m;

            var outLineP = pi.StockOutId.HasValue
                ? psoLines.FirstOrDefault(l => l.StockOutId == pi.StockOutId.Value && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase))?.Price
                  ?? ssoLines.FirstOrDefault(l => l.ServiceStockOutId == pi.StockOutId.Value && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase))?.Price
                : null;
            var outLineVat = pi.StockOutId.HasValue
                ? (decimal?)psoLines.FirstOrDefault(l => l.StockOutId == pi.StockOutId.Value && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase))?.VAT
                  ?? ssoLines.FirstOrDefault(l => l.ServiceStockOutId == pi.StockOutId.Value && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase))?.Vat
                : null;
            var unitOut = outLineP ?? pi.SOPrice ?? 0m;
            var vatOut = outLineVat ?? 0m;
            var rev = pi.Quantity * unitOut * (1m + 0.01m * vatOut);

            var k = (dl.ToUpperInvariant(), part.PartID ?? part.PartCode, part.PartCode, part.PartName ?? "", part.Unit ?? "");
            var cur = buckets.GetValueOrDefault(k);
            buckets[k] = (cur.cost + cost, cur.rev + rev);
        }

        // Order by Profit desc, PartCode asc TRƯỚC khi .Take(top)
        var sorted = buckets
            .Select(x => (x.Key, cost: Math.Round(x.Value.cost, 2), rev: Math.Round(x.Value.rev, 2), profit: Math.Round(x.Value.rev - x.Value.cost, 2)))
            .OrderByDescending(x => x.profit)
            .ThenBy(x => x.Key.pCode)
            .Take(top)
            .ToList();

        var items = new List<PartTopProfitRow>();
        decimal totProfit = 0m;
        int idx = 0;
        foreach (var r in sorted)
        {
            totProfit += r.profit;
            items.Add(new PartTopProfitRow(++idx, r.Key.dl, r.Key.pid, r.Key.pCode, r.Key.vie, r.Key.unit, r.cost, r.rev, r.profit));
        }

        var srcMethod = isWh
            ? "Ser_InvReportPartTopProfit_WH (BizCarSv.WH.cs)"
            : "Ser_InvReportPartTopProfit (BizCarSv.Inventory.Report.cs:5929)";
        return (null, new PartTopProfitResponse(srcMethod, isWh, top, items.Count, Math.Round(totProfit, 2), items));
    }

    // =========================================================================
    // W8-7: Top phụ tùng luân chuyển nhanh
    // =========================================================================

    private sealed record PartTopRotateRow(
        int Index, string DealerCode, string PartID, string PartCode, string VieName, string Unit,
        decimal InQuantity, decimal OutQuantity, int SoLanNhap, int SoLanXuat);

    private sealed record PartTopRotateResponse(
        string SourceMethod, bool CheckWH, int Top, int Count, List<PartTopRotateRow> Items);

    private static async Task<(IResult? err, PartTopRotateResponse? data)> ExecutePartTopRotateAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, DateTime? fromDate, DateTime? toDate, int top, bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var errCode = isWh ? "ErrCarSv_WH.Ser_InvReportPartTopRotate_WH" : "ErrCarSv.Ser_InvReportPartTopRotate";
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        if (top <= 0)
            return (Results.BadRequest(new { error = errCode, message = "Giá trị TOP phải lớn hơn 0!" }), null);
        if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
            return (Results.BadRequest(new { error = errCode, message = "Từ ngày không được lớn hơn đến ngày!" }), null);

        var (dtStart, dtEnd) = NormalizeDateRange(fromDate, toDate);
        var (partByCode, partById) = await LoadPartMapsAsync(db, t.OrgId);

        var psiMap = await db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToDictionaryAsync(s => s.Id);
        var ssiMap = await db.ServiceStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToDictionaryAsync(s => s.Id);
        var psoMap = await db.PartStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToDictionaryAsync(s => s.Id);
        var ssoMap = await db.ServiceStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToDictionaryAsync(s => s.Id);

        var psiLines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var ssiLines = await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var psoLines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var ssoLines = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var supPayments = await db.SupplierPayments.Where(s => s.OrgId == t.OrgId && s.Status != "P").ToListAsync();
        var supLines = await db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var supByNo = supPayments.GroupBy(s => s.PaymentNo.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var supById = supPayments.ToDictionary(s => s.Id);

        var instances = await db.PartInstances.Where(pi => pi.OrgId == t.OrgId && pi.Status != "4" && pi.Status != "5").AsNoTracking().ToListAsync();

        var inMap = new Dictionary<(string dl, string pid), (decimal qty, HashSet<long> docIds, ServicePart part)>();
        var outMap = new Dictionary<(string dl, string pid), (decimal qty, HashSet<long> docIds, ServicePart part)>();

        foreach (var pi in instances)
        {
            var dl = Clean(pi.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            var part = FindPart(partByCode, partById, dl, pi.PartID, pi.PartCode);
            if (part is null) continue;
            var pid = part.PartID ?? part.PartCode;
            var k = (dl.ToUpperInvariant(), pid);

            if (pi.StockInId.HasValue && pi.DateIn.HasValue
                && (!dtStart.HasValue || pi.DateIn.Value >= dtStart.Value)
                && (!dtEnd.HasValue || pi.DateIn.Value <= dtEnd.Value)
                && (psiMap.ContainsKey(pi.StockInId.Value) || ssiMap.ContainsKey(pi.StockInId.Value)))
            {
                if (!inMap.TryGetValue(k, out var cur)) cur = (0m, new HashSet<long>(), part);
                if (cur.docIds.Add(pi.StockInId.Value))
                {
                    var lineQty = psiMap.ContainsKey(pi.StockInId.Value)
                        ? psiLines.Where(l => l.StockInId == pi.StockInId.Value && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase)).Sum(l => l.Quantity)
                        : ssiLines.Where(l => l.ServiceStockInId == pi.StockInId.Value && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase)).Sum(l => l.Quantity);
                    cur.qty += lineQty > 0m ? lineQty : pi.Quantity;
                }
                inMap[k] = cur;
            }

            if (pi.StockOutId.HasValue && pi.DateOut.HasValue
                && (!dtStart.HasValue || pi.DateOut.Value >= dtStart.Value)
                && (!dtEnd.HasValue || pi.DateOut.Value <= dtEnd.Value)
                && (psoMap.ContainsKey(pi.StockOutId.Value) || ssoMap.ContainsKey(pi.StockOutId.Value)))
            {
                if (!outMap.TryGetValue(k, out var cur)) cur = (0m, new HashSet<long>(), part);
                if (cur.docIds.Add(pi.StockOutId.Value))
                {
                    var lineQty = psoMap.ContainsKey(pi.StockOutId.Value)
                        ? psoLines.Where(l => l.StockOutId == pi.StockOutId.Value && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase)).Sum(l => l.Quantity)
                        : ssoLines.Where(l => l.ServiceStockOutId == pi.StockOutId.Value && string.Equals(l.PartCode, part.PartCode, StringComparison.OrdinalIgnoreCase)).Sum(l => l.Quantity);
                    cur.qty += lineQty > 0m ? lineQty : pi.Quantity;
                }
                outMap[k] = cur;
            }
        }

        // Inner join #IN & #OUT, sắp xếp đúng SQL: OutQuantity desc, InQuantity asc, SoLanXuat asc, SoLanNhap desc
        var joined = new List<(string dl, ServicePart part, decimal inQty, decimal outQty, int cntIn, int cntOut)>();
        foreach (var kv in inMap)
        {
            if (!outMap.TryGetValue(kv.Key, out var oVal)) continue;
            joined.Add((kv.Key.dl, kv.Value.part, Math.Round(kv.Value.qty, 2), Math.Round(oVal.qty, 2), kv.Value.docIds.Count, oVal.docIds.Count));
        }

        var topRows = joined
            .OrderByDescending(x => x.outQty)
            .ThenBy(x => x.inQty)
            .ThenBy(x => x.cntOut)
            .ThenByDescending(x => x.cntIn)
            .Take(top)
            .Select((x, i) => new PartTopRotateRow(
                i + 1, x.dl, x.part.PartID ?? x.part.PartCode, x.part.PartCode,
                x.part.PartName ?? "", x.part.Unit ?? "", x.inQty, x.outQty, x.cntIn, x.cntOut))
            .ToList();

        var srcMethod = isWh
            ? "Ser_InvReportPartTopRotate_WH (BizCarSv.WH.cs)"
            : "Ser_InvReportPartTopRotate (BizCarSv.Inventory.Report.cs:6102)";
        return (null, new PartTopRotateResponse(srcMethod, isWh, top, topRows.Count, topRows));
    }

    // =========================================================================
    // W8-8: Khách hàng không quay lại làm dịch vụ
    // =========================================================================

    private sealed record CustomerNotBackRow(
        int Index, string DealerCode, string DealerName, string CusName, string Mobile, string Address,
        string DistrictCode, string DistrictName, string ProvinceCode, string ProvinceName,
        string PlateNo, string FrameNo, string ModelID, string ModelName, string ColorCode,
        string? WarrantyExpiresDate, decimal CurrentKm, string? CurrentServiceDate);

    private sealed record CustomerNotBackResponse(
        string SourceMethod, bool CheckWH, int DateCountMonths, string CutoffDate, int Count, List<CustomerNotBackRow> Items);

    private static async Task<(IResult? err, CustomerNotBackResponse? data)> ExecuteCustomerNotBackAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, string? dateCount, bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        var dc = Clean(dateCount) ?? "6";
        if (dc is not ("6" or "12" or "24" or "36"))
        {
            return (Results.BadRequest(new
            {
                error = "ErrCarSv.Ser_ReportCustomerNotBack_InputInvalid_DateCount",
                message = "Số tháng không quay lại (dateCount) chỉ chấp nhận: 6, 12, 24 hoặc 36 tháng!"
            }), null);
        }

        var months = int.Parse(dc, CultureInfo.InvariantCulture);
        var cutoff = DateTime.Today.AddDays(-(months * 30));

        var customers = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1").AsNoTracking().ToListAsync();
        var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).ToListAsync();
        var districts = await db.MstDistricts.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).ToListAsync();

        var cusMap = customers.GroupBy(c => $"{Clean(c.DealerCode) ?? ""}|{c.CusCode.Trim()}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var cusByCode = customers.GroupBy(c => c.CusCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var dealerMap = dealers.GroupBy(d => d.DealerCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().DealerName, StringComparer.OrdinalIgnoreCase);
        var provMap = provinces.GroupBy(p => p.ProvinceCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().ProvinceName ?? "", StringComparer.OrdinalIgnoreCase);
        var distMap = districts.GroupBy(d => $"{Clean(d.ProvinceCode) ?? ""}|{d.DistrictCode.Trim()}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().DistrictName ?? "", StringComparer.OrdinalIgnoreCase);
        var modelMap = models.GroupBy(m => m.ModelCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);

        var items = new List<CustomerNotBackRow>();
        int idx = 0;

        foreach (var sc in cars.OrderBy(x => x.CurrentServiceDate).ThenBy(x => x.FrameNo))
        {
            if (!sc.CurrentServiceDate.HasValue || sc.CurrentServiceDate.Value >= cutoff) continue;
            if (string.IsNullOrWhiteSpace(sc.CusID)) continue;

            var dl = Clean(sc.DealerCode) ?? "";
            ServiceCustomer? cus = null;
            if (!cusMap.TryGetValue($"{dl}|{sc.CusID.Trim()}", out cus))
                cusByCode.TryGetValue(sc.CusID.Trim(), out cus);
            if (cus is null) continue;

            var cusDl = Clean(cus.DealerCode) ?? dl;
            if (effDealer is not null && !string.Equals(cusDl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;

            var dName = dealerMap.GetValueOrDefault(cusDl, cusDl);
            var distCode = Clean(cus.DistrictCode) ?? "";
            var provCode = Clean(cus.ProvinceCode) ?? "";
            var distName = distCode.Length > 0 ? distMap.GetValueOrDefault($"{provCode}|{distCode}", distCode) : "";
            var provName = provCode.Length > 0 ? provMap.GetValueOrDefault(provCode, provCode) : "";
            var modCode = Clean(sc.ModelCode) ?? "";
            var modName = modCode.Length > 0 ? modelMap.GetValueOrDefault(modCode, modCode) : "";

            items.Add(new CustomerNotBackRow(
                ++idx, cusDl, dName, cus.CusName, cus.Mobile ?? cus.Tel ?? "", cus.Address ?? "",
                distCode, distName, provCode, provName,
                sc.PlateNo ?? "", sc.FrameNo, modCode, modName, sc.ColorCode ?? "",
                sc.WarrantyExpiresDate?.ToString("yyyy-MM-dd"), sc.CurrentKm, sc.CurrentServiceDate?.ToString("yyyy-MM-dd")));
        }

        var srcMethod = isWh
            ? "Ser_ReportCustomerNotBack_WH (BizCarSv.Service.Report.cs:5844)"
            : "Ser_ReportCustomerNotBack (BizCarSv.Service.Report.cs:5652)";
        return (null, new CustomerNotBackResponse(srcMethod, isWh, months, cutoff.ToString("yyyy-MM-dd"), items.Count, items));
    }

    // =========================================================================
    // W8-9: Báo cáo phụ tùng chính bảo hành
    // =========================================================================

    private sealed record WarrantyMainPartRow(
        int Index, long RowId, string RowNo, string DealerCode, string DealerName, string CreatedDate,
        string FrameNo, string WarrantyRegistrationDate, string Km,
        string PartID, string PartCode, string VieName, string ModelCode, string ModelName,
        string OrginalCode, decimal Quantity, decimal Factor, decimal Price, decimal Vat, decimal AmountPart);

    private sealed record WarrantyMainPartResponse(
        string SourceMethod, bool CheckWH, int Count, decimal TotalAmountPart, List<WarrantyMainPartRow> Items);

    private static async Task<(IResult? err, WarrantyMainPartResponse? data)> ExecuteWarrantyMainPartAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        DateTime? fromDate, DateTime? toDate, string? dealerCode, string? partCode, bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var errCode = isWh ? "ErrCarSv_WH.Rpt_DMSSer_Warranty_MainPart_WH" : "ErrCarSv.Rpt_DMSSer_Warranty_MainPart";
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        if (!fromDate.HasValue)
        {
            return (Results.BadRequest(new
            {
                error = "ErrCarSv.Rpt_DMSSer_Chart_ThongKeBaoHanh_InputReportDate",
                message = "Vui lòng nhập ngày bắt đầu báo cáo (fromDate)!"
            }), null);
        }

        var dFrom = fromDate.Value.Date;
        var dTo = (toDate ?? new DateTime(2100, 1, 1)).Date.AddDays(1).AddTicks(-1);
        if (dFrom > dTo)
            return (Results.BadRequest(new { error = errCode, message = "Từ ngày không được lớn hơn đến ngày!" }), null);

        var claims = await db.ServiceWarrantyClaims
            .Where(c => c.OrgId == t.OrgId && c.WarrantyStatus == "ACCE" && c.CreatedAt >= dFrom && c.CreatedAt <= dTo)
            .AsNoTracking().ToListAsync();
        var claimIds = claims.Select(c => c.Id).ToHashSet();

        var partItems = await db.WarrantyClaimPartItems
            .Where(p => p.OrgId == t.OrgId && claimIds.Contains(p.ClaimId)
                && (p.FlagMainPart == "1" || p.RowPartType == "PTC")
                && p.WarrantyStatus == "ACCE")
            .AsNoTracking().ToListAsync();

        var reqPartCode = Clean(partCode);
        var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var (partByCode, partById) = await LoadPartMapsAsync(db, t.OrgId);
        var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).ToListAsync();
        var vinOrgs = await db.MstVinModelOrginals.Where(v => v.OrgId == t.OrgId && v.FlagActive == "1").ToListAsync();

        var dealerMap = dealers.GroupBy(d => d.DealerCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().DealerName, StringComparer.OrdinalIgnoreCase);
        var roById = ros.ToDictionary(r => r.Id.ToString(CultureInfo.InvariantCulture));
        var roByNo = ros.GroupBy(r => $"{Clean(r.DealerCode) ?? ""}|{r.RONo.Trim()}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var carById = cars.Where(c => !string.IsNullOrWhiteSpace(c.CarID))
            .GroupBy(c => $"{Clean(c.DealerCode) ?? ""}|{c.CarID!.Trim()}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var carByFrame = cars.Where(c => !string.IsNullOrWhiteSpace(c.FrameNo))
            .GroupBy(c => c.FrameNo.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var modelMap = models.GroupBy(m => m.ModelCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().ModelName ?? "", StringComparer.OrdinalIgnoreCase);
        var vinOrgMap = vinOrgs.GroupBy(v => v.VINCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var itemsByClaim = partItems.GroupBy(p => p.ClaimId).ToDictionary(g => g.Key, g => g.ToList());
        var items = new List<WarrantyMainPartRow>();
        decimal totAmt = 0m;
        int idx = 0;

        foreach (var c in claims.OrderBy(x => x.CreatedAt).ThenBy(x => x.ROWNo))
        {
            var dl = Clean(c.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            if (!itemsByClaim.TryGetValue(c.Id, out var cParts)) continue;

            RepairOrder? ro = null;
            if (!string.IsNullOrWhiteSpace(c.ROID)) roById.TryGetValue(c.ROID.Trim(), out ro);
            if (ro is null && !string.IsNullOrWhiteSpace(c.RONo)) roByNo.TryGetValue($"{dl}|{c.RONo.Trim()}", out ro);

            ServiceCar? car = null;
            var carIdRef = Clean(c.CarID) ?? Clean(ro?.CarID);
            if (!string.IsNullOrWhiteSpace(carIdRef)) carById.TryGetValue($"{dl}|{carIdRef}", out car);
            if (car is null && !string.IsNullOrWhiteSpace(c.Vin)) carByFrame.TryGetValue(c.Vin.Trim(), out car);
            var frameNo = Clean(car?.FrameNo) ?? Clean(c.Vin) ?? Clean(ro?.Vin) ?? "";
            var modCode = Clean(car?.ModelCode) ?? Clean(c.ModelID) ?? "";
            var warRegDate = (ro?.WarrantyRegistrationDate ?? c.WarrantyRegistrationDate ?? car?.WarrantyRegistrationDate)?.ToString("yyyy-MM-dd") ?? "";
            var kmVal = Clean(c.Km) ?? Clean(ro?.Km) ?? "";

            MstVinModelOrginal? vo = null;
            if (frameNo.Length >= 5) vinOrgMap.TryGetValue(frameNo[..5], out vo);
            if (vo is null && frameNo.Length >= 4) vinOrgMap.TryGetValue(frameNo[..4], out vo);

            var groupedParts = cParts
                .Select(pi => new { pi, mst = FindPart(partByCode, partById, dl, pi.PartID, pi.PartCode) })
                .Select(x => new
                {
                    x.pi,
                    PartID = x.pi.PartID ?? x.mst?.PartID ?? x.pi.PartCode,
                    PartCode = x.mst?.PartCode ?? x.pi.PartCode,
                    VieName = x.mst?.PartName ?? x.pi.PartName ?? ""
                })
                .Where(x => reqPartCode is null
                    || x.PartCode.Contains(reqPartCode, StringComparison.OrdinalIgnoreCase)
                    || x.PartID.Contains(reqPartCode, StringComparison.OrdinalIgnoreCase))
                .GroupBy(x => (x.PartID, x.PartCode, x.VieName, x.pi.Price, x.pi.Factor, x.pi.Vat));

            foreach (var grp in groupedParts)
            {
                var qtySum = grp.Sum(x => x.pi.Quantity);
                var amt = Math.Round(grp.Key.Factor * grp.Key.Price * qtySum * (1m + grp.Key.Vat * 0.01m), 2);
                totAmt += amt;
                items.Add(new WarrantyMainPartRow(
                    ++idx, c.Id, c.ROWNo, dl, dealerMap.GetValueOrDefault(dl, dl),
                    c.CreatedAt.ToString("yyyy-MM-dd"), frameNo, warRegDate, kmVal,
                    grp.Key.PartID, grp.Key.PartCode, grp.Key.VieName,
                    vo?.ModelCode ?? modCode,
                    modCode.Length > 0 ? modelMap.GetValueOrDefault(modCode, modCode) : "",
                    vo?.OrginalCode ?? "",
                    qtySum, grp.Key.Factor, grp.Key.Price, grp.Key.Vat, amt));
            }
        }

        var srcMethod = isWh
            ? "Rpt_DMSSer_Warranty_MainPart_WH (BizCarSv.WH.cs)"
            : "Rpt_DMSSer_Warranty_MainPart (BizCarSv.Report.Special.Warranty.cs:3189)";
        return (null, new WarrantyMainPartResponse(srcMethod, isWh, items.Count, Math.Round(totAmt, 2), items));
    }

    // =========================================================================
    // W8-10: Báo cáo nhân sự TVBH theo năm
    // =========================================================================

    private sealed record HrYearRow(
        int Index, string ReportType, string Code, string Name, string SmType,
        int Year, double AvgWorking, int TotalNoWorking, double Ratio);

    private sealed record HrYearResponse(
        string SourceMethod, string ReportType, bool CheckWH, int Count, List<HrYearRow> Items);

    private static async Task<(IResult? err, HrYearResponse? data)> ExecuteHrSalesManYearAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? reportType, string? dealerCode, string? areaCode, string? smType,
        int? yearFrom, int? yearTo, bool isWh, string? userDealerCode)
    {
        var mode = (Clean(reportType) ?? "DEALER").ToUpperInvariant();
        if (mode is not ("DEALER" or "AREA")) mode = "DEALER";
        var errCode = mode == "AREA" ? "ErrHTC.Rpt_HRSalesMan_TypeArea" : "ErrHTC.Rpt_HRSalesMan_TypeDealer";

        if (!yearFrom.HasValue || !yearTo.HasValue)
            return (Results.BadRequest(new { error = errCode, message = "Chưa nhập năm bắt đầu / năm kết thúc tìm kiếm!" }), null);
        if (yearFrom.Value > yearTo.Value)
            return (Results.BadRequest(new { error = errCode, message = "Năm bắt đầu không được lớn hơn năm kết thúc!" }), null);
        if (yearTo.Value - yearFrom.Value > 12)
            return (Results.BadRequest(new { error = errCode, message = "Số năm tìm kiếm không được vượt quá 12 năm!" }), null);

        var reqArea = Clean(areaCode);
        if (mode == "AREA" && reqArea is null)
            return (Results.BadRequest(new { error = errCode, message = "Chưa chọn khu vực!" }), null);

        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        if (!isHtc)
            return (GuardHtcOnly(effUserDealer, "ErrHTC"), null);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
        var reqSmType = Clean(smType);

        var headers = await db.HrSalesManOfMonths.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var dtls = await db.HrSalesManOfMonthDtls.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").ToListAsync();
        var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).ToListAsync();
        var areas = await db.Areas.Where(a => a.OrgId == t.OrgId).ToListAsync();

        var hdrKeys = headers.Where(h => h.HRMonth.HasValue)
            .Select(h => $"{h.DealerCode.Trim().ToUpperInvariant()}|{h.HRMonth!.Value:yyyy-MM}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dealerMap = dealers.GroupBy(d => d.DealerCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var provMap = provinces.GroupBy(p => p.ProvinceCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => Clean(g.First().AreaCode) ?? "", StringComparer.OrdinalIgnoreCase);
        var areaMap = areas.GroupBy(a => a.AreaCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        HashSet<string>? allowedAreas = null;
        if (mode == "AREA" && reqArea is not null)
        {
            allowedAreas = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { reqArea };
            foreach (var a in areas)
            {
                if (string.Equals(Clean(a.AreaRootCode), reqArea, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Clean(a.AreaCode), reqArea, StringComparison.OrdinalIgnoreCase))
                    allowedAreas.Add(a.AreaCode);
            }
        }

        var yStart = new DateTime(yearFrom.Value, 1, 1);
        var yEnd = new DateTime(yearTo.Value, 12, 1);
        var noWorkStart = yStart.AddMonths(1);
        var noWorkEnd = yEnd.AddMonths(1);
        var monthBuckets = new Dictionary<DateTime, (int working, int noWorking)>();

        foreach (var d in dtls)
        {
            if (!d.HRMonth.HasValue) continue;
            var dlCode = d.DealerCode.Trim();
            if (!dealerMap.TryGetValue(dlCode, out var dlObj)) continue;
            if (!hdrKeys.Contains($"{dlCode.ToUpperInvariant()}|{d.HRMonth.Value:yyyy-MM}")) continue;

            if (mode == "DEALER" && effDealer is not null && !string.Equals(dlCode, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            var dSmType = Clean(d.SMType) ?? "";
            if (reqSmType is not null && !string.Equals(dSmType, reqSmType, StringComparison.OrdinalIgnoreCase)) continue;

            var provCode = Clean(dlObj.ProvinceCode) ?? Clean(d.ProvinceCode) ?? "";
            var dArea = provCode.Length > 0 ? provMap.GetValueOrDefault(provCode, "") : "";
            if (mode == "AREA" && allowedAreas is not null && !allowedAreas.Contains(dArea)) continue;

            var dMonth = new DateTime(d.HRMonth.Value.Year, d.HRMonth.Value.Month, 1);
            if (dMonth >= yStart && dMonth <= yEnd && d.SMStatus is "1" or "2")
            {
                var cur = monthBuckets.GetValueOrDefault(dMonth);
                cur.working++;
                monthBuckets[dMonth] = cur;
            }
            else if (dMonth >= noWorkStart && dMonth <= noWorkEnd && d.SMStatus == "0")
            {
                var repMonth = dMonth.AddMonths(-1);
                var cur = monthBuckets.GetValueOrDefault(repMonth);
                cur.noWorking++;
                monthBuckets[repMonth] = cur;
            }
        }

        var grpCode = mode == "AREA" ? reqArea! : (effDealer ?? "ALL");
        var grpName = mode == "AREA"
            ? (areaMap.GetValueOrDefault(reqArea!, null)?.AreaName ?? reqArea!)
            : (effDealer is null ? "Tất cả" : (dealerMap.GetValueOrDefault(effDealer)?.DealerName ?? effDealer));

        var items = new List<HrYearRow>();
        int idx = 0;
        for (int yr = yearFrom.Value; yr <= yearTo.Value; yr++)
        {
            double sumRatio = 0.0;
            int sumWork = 0, sumNoWork = 0;
            for (int m = 1; m <= 12; m++)
            {
                var bk = monthBuckets.GetValueOrDefault(new DateTime(yr, m, 1));
                sumWork += bk.working;
                sumNoWork += bk.noWorking;
                if (bk.working > 0)
                    sumRatio += (double)bk.noWorking / bk.working * 100.0;
            }
            items.Add(new HrYearRow(
                ++idx, mode, grpCode, grpName, reqSmType ?? "ALL",
                yr, Math.Round(sumWork / 12.0, 2), sumNoWork, Math.Round(sumRatio / 12.0, 2)));
        }

        var srcMethod = mode == "AREA"
            ? "FrmReportHRSalesManOfYear -> Rpt_HRSalesMan_TypeArea (BizHTC.zzzzCode.cs:15921)"
            : "FrmReportHRSalesManOfYear -> Rpt_HRSalesMan_TypeDealer (BizHTC.zzzzCode.cs:14509)";
        return (null, new HrYearResponse(srcMethod, mode, isWh, items.Count, items));
    }

    // =========================================================================
    // W8-11: Báo cáo Pivot Back Order
    // =========================================================================

    private sealed record BackOrderDetailRow(
        int Index, string DealerCode, string DealerName, string SOCode, string CarId, string VIN,
        string ModelCode, string SpecCode, string SpecDescription, string ColorExtNameVN, string LoaiThung,
        double DutyCompletedPercent, string DutyCompletedPercentRange, int DutyDays, string DutyDaysRange,
        string DeliveryRangeType, string TransDeliveryRangeType, int Total);

    private sealed record BackOrderSummaryRow(
        int Index, string SpecCode, string SpecDescription,
        int Pct000, int Pct099, int Pct100, int TotalAll);

    private sealed record BackOrderResponse(
        string SourceMethod, bool CheckWH, int Count, int SummaryCount,
        List<BackOrderDetailRow> DetailItems, List<BackOrderSummaryRow> SummaryItems);

    private static async Task<(IResult? err, BackOrderResponse? data)> ExecutePivotBackOrderAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, bool isGetDetail, bool isWh, string? userDealerCode)
    {
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        var today = DateTime.Today;
        var beginWeek = today.AddDays(-(int)today.DayOfWeek);
        var next1Week = beginWeek.AddDays(7);
        var next2Week = beginWeek.AddDays(14);

        var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null).AsNoTracking().ToListAsync();
        var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync();
        var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var vmsList = await db.VinMyStatuses.Where(v => v.OrgId == t.OrgId).ToListAsync();
        var doHdrs = await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId && d.Status != "R" && d.Status != "C").ToListAsync();
        var doCars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.ConfirmStatus != "R" && c.ConfirmStatus != "C").AsNoTracking().ToListAsync();
        var pmts = await db.PmtPayments.Where(p => p.OrgId == t.OrgId && (p.PaymentStatus == "A" || p.PaymentStatus == "F")).ToListAsync();
        var pmtDtls = await db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var grts = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId && (g.Status == "A" || g.Status == "F")).ToListAsync();
        var grtDtls = await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")).ToListAsync();
        var orders = await db.SalesOrders.Where(o => o.OrgId == t.OrgId).ToListAsync();
        var orderLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();

        var doIds = doHdrs.Select(d => d.Id).ToHashSet();
        var activeDoCarIds = doCars
            .Where(c => doIds.Contains(c.DoId) && !string.IsNullOrWhiteSpace(c.CarId)
                && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F")
                && c.DeliveryOutDate.HasValue && c.DeliveryOutDate.Value.Date <= today)
            .Select(c => c.CarId!.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var deliveredOutVins = vmsList.Where(v => v.DeliveryOutDate.HasValue).Select(v => v.VIN.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var dealerMap = dealers.GroupBy(d => d.DealerCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().DealerName, StringComparer.OrdinalIgnoreCase);
        var specMap = specs.GroupBy(s => s.SpecCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
        var colorMap = colors.GroupBy(c => $"{c.ModelCode.Trim()}|{c.ColorCode.Trim()}", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ColorExtNameVN ?? "", StringComparer.OrdinalIgnoreCase);
        var pmtByNo = pmts.GroupBy(p => p.PaymentNo.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var depositByCar = pmtDtls
            .Where(d => !string.IsNullOrWhiteSpace(d.CarId) && string.IsNullOrWhiteSpace(d.GuaranteeNo) && pmtByNo.ContainsKey(d.PaymentNo.Trim()))
            .GroupBy(d => d.CarId!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount ?? 0m), StringComparer.OrdinalIgnoreCase);
        var activeGrtIds = grts.Select(g => g.Id).ToHashSet();
        var grtByCar = grtDtls
            .Where(d => activeGrtIds.Contains(d.GuaranteeId) && !string.IsNullOrWhiteSpace(d.CarId))
            .GroupBy(d => d.CarId!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue), StringComparer.OrdinalIgnoreCase);
        var soByCode = orders.GroupBy(o => o.SoCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var linesBySoId = orderLines.GroupBy(l => l.SalesOrderId).ToDictionary(g => g.Key, g => g.ToList());

        var details = new List<BackOrderDetailRow>();
        int idx = 0;

        foreach (var car in cars.OrderBy(c => c.DealerCode).ThenBy(c => c.VIN))
        {
            if (car.FlagActive == "0" || (car.FlagEarlyCancel ?? "0") != "0") continue;
            var cid = Clean(car.CarId);
            if (cid is null) continue;
            if (activeDoCarIds.Contains(cid)) continue;
            if (!string.IsNullOrWhiteSpace(car.VIN) && deliveredOutVins.Contains(car.VIN.Trim())) continue;

            var dl = Clean(car.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;

            var unitPrice = car.UnitPriceActual ?? 0m;
            var depPaid = depositByCar.GetValueOrDefault(cid, 0m);
            var grtVal = grtByCar.GetValueOrDefault(cid, 0m);
            var pct = unitPrice > 0m ? Math.Round((double)((depPaid + grtVal) / unitPrice * 100m), 2) : 0.0;

            DateTime? depDutyEnd = car.DepositDutyEndDate;
            if (!depDutyEnd.HasValue && !string.IsNullOrWhiteSpace(car.SOCode) && soByCode.TryGetValue(car.SOCode.Trim(), out var soObj)
                && linesBySoId.TryGetValue(soObj.Id, out var soLines))
            {
                var line = soLines.FirstOrDefault(l =>
                    string.Equals(l.ModelCode, car.ModelCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(l.SpecCode, car.RootSpec ?? car.SpecCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(l.ColorCode, car.ColorCode, StringComparison.OrdinalIgnoreCase))
                    ?? soLines.FirstOrDefault();
                depDutyEnd = line?.DepositDutyEndDate;
            }
            var dutyDays = depDutyEnd.HasValue ? (today - depDutyEnd.Value.Date).Days : 0;

            var refDate = car.CQStartDate ?? car.CQExpectedDate ?? new DateTime(2100, 1, 1);
            var dlvType = refDate.Date <= today
                ? "DlvImmediate"
                : (refDate.Date < next1Week ? "DlvThisWeek" : (refDate.Date < next2Week ? "DlvNextWeek" : "DlvOverNextWeek"));

            var spCode = Clean(car.SpecCode) ?? Clean(car.ActualSpec) ?? "";
            var modCode = Clean(car.ModelCode) ?? "";
            var colCode = Clean(car.ColorCode) ?? "";

            details.Add(new BackOrderDetailRow(
                ++idx, dl, dealerMap.GetValueOrDefault(dl, dl), car.SOCode ?? "", cid, car.VIN,
                modCode, spCode, spCode.Length > 0 ? specMap.GetValueOrDefault(spCode, spCode) : "",
                colorMap.GetValueOrDefault($"{modCode}|{colCode}", colCode), car.LoaiThung ?? "",
                pct, DutyCompletedRange(pct), dutyDays, DutyDaysRange(dutyDays),
                dlvType, TransDeliveryRange(dlvType), 1));
        }

        var summaries = details
            .GroupBy(x => (x.SpecCode, x.SpecDescription))
            .OrderBy(g => g.Key.SpecCode)
            .Select((g, i) => new BackOrderSummaryRow(
                i + 1, g.Key.SpecCode, g.Key.SpecDescription,
                g.Count(x => x.DutyCompletedPercent <= 0.0),
                g.Count(x => x.DutyCompletedPercent > 0.0 && x.DutyCompletedPercent < 100.0),
                g.Count(x => x.DutyCompletedPercent >= 100.0),
                g.Count()))
            .ToList();

        var srcMethod = isWh
            ? "RptStatistic_HTCBackOrder_SpecCode_01_WH (BizHTC.Report.cs:8701)"
            : "RptStatistic_HTCBackOrder_SpecCode_01 (BizHTC.Report.cs:8428)";
        return (null, new BackOrderResponse(srcMethod, isWh, details.Count, summaries.Count,
            isGetDetail ? details : new List<BackOrderDetailRow>(), summaries));
    }

    // =========================================================================
    // W8-12: Báo cáo Pivot đề nghị giấy tờ xe
    // =========================================================================

    private sealed record PivotCarDocReqRow(
        int Index, string DealerCode, string DealerName, string DRListCode, string DRDtlStatus,
        string VIN, string SOCode, string SpecDescription, string DeclarationNo, string BankGuaranteeNo,
        double DutyCompletedPercent, string DutyCompletedPercentRange, int DutyDays, string DutyDaysRange, int Total);

    private sealed record PivotCarDocReqResponse(
        string SourceMethod, bool CheckWH, int Count, List<PivotCarDocReqRow> Items);

    private static async Task<(IResult? err, PivotCarDocReqResponse? data)> ExecutePivotCarDocReqAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        DateTime? createDateFrom, DateTime? createDateTo,
        DateTime? approvedDateFrom, DateTime? approvedDateTo,
        string? dealerCode, bool isWh, string? userDealerCode)
    {
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        if (createDateFrom.HasValue && createDateTo.HasValue && createDateFrom.Value.Date > createDateTo.Value.Date)
            return (Results.BadRequest(new { error = "ErrHTC.RptStatistic_HTC_CarDocReq", message = "Ngày tạo từ không được lớn hơn đến ngày!" }), null);
        if (approvedDateFrom.HasValue && approvedDateTo.HasValue && approvedDateFrom.Value.Date > approvedDateTo.Value.Date)
            return (Results.BadRequest(new { error = "ErrHTC.RptStatistic_HTC_CarDocReq", message = "Ngày duyệt từ không được lớn hơn đến ngày!" }), null);

        var (cStart, cEnd) = NormalizeDateRange(createDateFrom, createDateTo);
        var (aStart, aEnd) = NormalizeDateRange(approvedDateFrom, approvedDateTo);
        var today = DateTime.Today;

        var hdrs = await db.CarDocRequests.Where(h => h.OrgId == t.OrgId && h.Status == "A").AsNoTracking().ToListAsync();
        var dtls = await db.CarDocRequestCars.Where(d => d.OrgId == t.OrgId && d.DRDtlStatus == "A").ToListAsync();
        var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync();
        var grts = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId).ToListAsync();
        var grtDtls = await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")).AsNoTracking().ToListAsync();
        var pmts = await db.PmtPayments.Where(p => p.OrgId == t.OrgId && p.PaymentStatus == "F").ToListAsync();
        var pmtDtls = await db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId).ToListAsync();

        var hdrById = hdrs.ToDictionary(h => h.Id);
        var carByVinOrId = new Dictionary<string, CarVinMaster>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in cars)
        {
            if (!string.IsNullOrWhiteSpace(c.VIN)) carByVinOrId[c.VIN.Trim()] = c;
            if (!string.IsNullOrWhiteSpace(c.CarId)) carByVinOrId[c.CarId.Trim()] = c;
        }
        var dealerMap = dealers.GroupBy(d => d.DealerCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().DealerName, StringComparer.OrdinalIgnoreCase);
        var specMap = specs.GroupBy(s => s.SpecCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
        var grtById = grts.ToDictionary(g => g.Id);
        var grtDtlByKey = new Dictionary<string, BankGuaranteeDtl>(StringComparer.OrdinalIgnoreCase);
        foreach (var gd in grtDtls)
        {
            if (!string.IsNullOrWhiteSpace(gd.CarId)) grtDtlByKey[gd.CarId.Trim()] = gd;
            if (!string.IsNullOrWhiteSpace(gd.VIN)) grtDtlByKey[gd.VIN.Trim()] = gd;
        }
        var pmtByNo = pmts.GroupBy(p => p.PaymentNo.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var depByCar = pmtDtls
            .Where(d => !string.IsNullOrWhiteSpace(d.CarId) && string.IsNullOrWhiteSpace(d.GuaranteeNo) && pmtByNo.ContainsKey(d.PaymentNo.Trim()))
            .GroupBy(d => d.CarId!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount ?? 0m), StringComparer.OrdinalIgnoreCase);

        var items = new List<PivotCarDocReqRow>();
        int idx = 0;

        foreach (var d in dtls.OrderBy(x => x.RequestId).ThenBy(x => x.CarId))
        {
            if (!hdrById.TryGetValue(d.RequestId, out var hdr)) continue;
            if (cStart.HasValue && hdr.CreatedAt < cStart.Value) continue;
            if (cEnd.HasValue && hdr.CreatedAt > cEnd.Value) continue;
            if (aStart.HasValue && (!hdr.ApprovedDate2.HasValue || hdr.ApprovedDate2.Value < aStart.Value)) continue;
            if (aEnd.HasValue && (!hdr.ApprovedDate2.HasValue || hdr.ApprovedDate2.Value > aEnd.Value)) continue;

            if (!carByVinOrId.TryGetValue(d.CarId.Trim(), out var car)) continue;
            var dl = Clean(car.DealerCode) ?? Clean(hdr.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;

            var cid = Clean(car.CarId) ?? car.VIN;
            grtDtlByKey.TryGetValue(cid, out var pgd);
            if (pgd is null) grtDtlByKey.TryGetValue(car.VIN, out pgd);

            // SQL: AND (cv.MortageEndDate IS NULL OR pgd.DateStart IS NULL)
            if (car.MortageEndDate.HasValue && pgd?.DateStart is not null) continue;

            var grtHdr = pgd is not null ? grtById.GetValueOrDefault(pgd.GuaranteeId) : null;
            var unitPrice = car.UnitPriceActual ?? 0m;
            var depPaid = depByCar.GetValueOrDefault(cid, 0m);
            var grtVal = pgd?.GrtValue ?? 0m;
            var pct = unitPrice > 0m ? Math.Round((double)((depPaid + grtVal) / unitPrice * 100m), 2) : 0.0;
            var dutyDays = hdr.ApprovedDate2.HasValue ? (today - hdr.ApprovedDate2.Value.Date).Days : 0;
            var spCode = Clean(car.SpecCode) ?? Clean(car.ActualSpec) ?? "";

            items.Add(new PivotCarDocReqRow(
                ++idx, dl, dealerMap.GetValueOrDefault(dl, dl), hdr.RequestNo, d.DRDtlStatus ?? "A",
                car.VIN, car.SOCode ?? "", spCode.Length > 0 ? specMap.GetValueOrDefault(spCode, spCode) : "",
                car.DeclarationNo ?? "", grtHdr?.BankGuaranteeNo ?? "",
                pct, DutyCompletedRange(pct), dutyDays, DutyDaysRangeCarDocReq(dutyDays), 1));
        }

        var srcMethod = isWh
            ? "RptStatistic_HTC_CarDocReq_WH (Delete.BizHTC.Report.cs)"
            : "RptStatistic_HTC_CarDocReq (Delete.BizHTC.Report.cs:210462)";
        return (null, new PivotCarDocReqResponse(srcMethod, isWh, items.Count, items));
    }

    // =========================================================================
    // W8-13: Báo cáo Pivot kế hoạch giao xe (HTC-only)
    // =========================================================================

    private sealed record PivotDeliveryPlanRow(
        int Index, string DealerCode, string DealerName, string VIN, string ModelCode,
        string SpecDesc, string ActualSpecDesc, string ColorExtNameVN, string LoaiThung,
        string RefDate, string DeliveryRangeType, string TransDeliveryRangeType, int Total);

    private sealed record PivotDeliveryPlanResponse(
        string SourceMethod, bool CheckWH, string AsOfDate, int Count, List<PivotDeliveryPlanRow> Items);

    private static async Task<(IResult? err, PivotDeliveryPlanResponse? data)> ExecutePivotDeliveryPlanAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        DateTime? asOfDate, bool isWh, string? userDealerCode)
    {
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        if (!isHtc)
            return (GuardHtcOnly(effUserDealer, "ErrHTC"), null);

        var tDate = (asOfDate ?? DateTime.Today).Date;
        var beginWeek = tDate.AddDays(-(int)tDate.DayOfWeek);
        var next1Week = beginWeek.AddDays(7);
        var next2Week = beginWeek.AddDays(14);

        var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync();
        var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var doHdrs = await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId && d.Status != "R" && d.Status != "C").ToListAsync();
        var doCars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.ConfirmStatus != "R" && c.ConfirmStatus != "C").ToListAsync();

        var doIds = doHdrs.Select(d => d.Id).ToHashSet();
        var deliveredCarIds = doCars
            .Where(c => doIds.Contains(c.DoId) && !string.IsNullOrWhiteSpace(c.CarId) && c.DeliveryOutDate.HasValue && c.DeliveryOutDate.Value.Date <= tDate)
            .Select(c => c.CarId!.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var dealerMap = dealers.GroupBy(d => d.DealerCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().DealerName, StringComparer.OrdinalIgnoreCase);
        var specMap = specs.GroupBy(s => s.SpecCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);
        var colorMap = colors.GroupBy(c => $"{c.ModelCode.Trim()}|{c.ColorCode.Trim()}", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ColorExtNameVN ?? "", StringComparer.OrdinalIgnoreCase);

        var items = new List<PivotDeliveryPlanRow>();
        int idx = 0;

        foreach (var cv in cars.OrderBy(x => x.CQStartDate ?? x.CQExpectedDate).ThenBy(x => x.VIN))
        {
            if (!string.IsNullOrWhiteSpace(cv.CarId) && deliveredCarIds.Contains(cv.CarId.Trim())) continue;
            var refDate = (cv.CQStartDate ?? cv.CQExpectedDate ?? new DateTime(2100, 1, 1)).Date;
            if (refDate >= next2Week) continue;

            var dlvType = refDate <= tDate
                ? "DlvImmediate"
                : (refDate < next1Week ? "DlvThisWeek" : "DlvNextWeek");
            var dl = Clean(cv.DealerCode) ?? "HTC";
            var spCode = Clean(cv.SpecCode) ?? "";
            var acCode = Clean(cv.ActualSpec) ?? spCode;
            var modCode = Clean(cv.ModelCode) ?? "";
            var colCode = Clean(cv.ColorCode) ?? "";

            items.Add(new PivotDeliveryPlanRow(
                ++idx, dl, dealerMap.GetValueOrDefault(dl, dl), cv.VIN, modCode,
                spCode.Length > 0 ? specMap.GetValueOrDefault(spCode, spCode) : "",
                acCode.Length > 0 ? specMap.GetValueOrDefault(acCode, acCode) : "",
                colorMap.GetValueOrDefault($"{modCode}|{colCode}", colCode),
                cv.LoaiThung ?? "", refDate.ToString("yyyy-MM-dd"),
                dlvType, TransDeliveryRange(dlvType), 1));
        }

        var srcMethod = isWh
            ? "RptStatistic_HTCStock03_WH (Delete.BizHTC.Report.cs)"
            : "RptStatistic_HTCStock03 (Delete.BizHTC.Report.cs:200268)";
        return (null, new PivotDeliveryPlanResponse(srcMethod, isWh, tDate.ToString("yyyy-MM-dd"), items.Count, items));
    }

    // =========================================================================
    // W8-14: Tỉ lệ ngân hàng cho vay End User
    // =========================================================================

    private sealed record BankLoanEuRow(
        int Index, string DealMonth, string BankCode, string BankName, int Qty, int QtyAll, double BankPercent);

    private sealed record BankLoanEuResponse(
        string SourceMethod, bool CheckWH, int Count, int TotalCars, List<BankLoanEuRow> Items);

    private static async Task<(IResult? err, BankLoanEuResponse? data)> ExecuteBankLoanEuMarketAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        DateTime? dealDateFrom, DateTime? dealDateTo, string? bankCode, string? dealerCode,
        bool isWh, string? userDealerCode)
    {
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        if (dealDateFrom.HasValue && dealDateTo.HasValue && dealDateFrom.Value.Date > dealDateTo.Value.Date)
            return (Results.BadRequest(new { error = "ErrHTC.Rpt_DLSDealLoanEUBankMarketSum_01", message = "Ngày giao dịch từ không được lớn hơn đến ngày!" }), null);

        var (dtStart, dtEnd) = NormalizeDateRange(dealDateFrom, dealDateTo);
        var bankTokens = (bankCode ?? "").Split(new[] { '|', ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var deals = await db.DealerDeals
            .Where(d => d.OrgId == t.OrgId && d.SalesType != "F7" && d.BankCode != null && d.BankCode != "")
            .AsNoTracking().ToListAsync();
        var dealDtls = await db.DealerDealDetails.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var banks = await db.MstBanks.Where(b => b.OrgId == t.OrgId).ToListAsync();

        var bankMap = banks.GroupBy(b => b.BankCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().BankName ?? g.Key, StringComparer.OrdinalIgnoreCase);
        var dtlsByDealId = dealDtls.GroupBy(d => d.DealId).ToDictionary(g => g.Key, g => g.Count());

        var byBankMonth = new Dictionary<(string month, string bankCode), int>();
        var byMonthTotal = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var d in deals)
        {
            if (dtStart.HasValue && d.DealDate < dtStart.Value) continue;
            if (dtEnd.HasValue && d.DealDate > dtEnd.Value) continue;
            if (effDealer is not null && !string.Equals(d.DealerCode.Trim(), effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            var bc = Clean(d.BankCode);
            if (bc is null) continue;
            if (bankTokens.Count > 0 && !bankTokens.Contains(bc)) continue;

            var qty = dtlsByDealId.GetValueOrDefault(d.Id, 0);
            if (qty <= 0) continue;

            var mKey = $"{d.DealDate:yyyy-MM}-01";
            var bmKey = (mKey, bc.ToUpperInvariant());
            byBankMonth[bmKey] = byBankMonth.GetValueOrDefault(bmKey) + qty;
            byMonthTotal[mKey] = byMonthTotal.GetValueOrDefault(mKey) + qty;
        }

        var items = new List<BankLoanEuRow>();
        int idx = 0, totalCars = 0;
        foreach (var kv in byBankMonth.OrderBy(x => x.Key.month).ThenByDescending(x => x.Value).ThenBy(x => x.Key.bankCode))
        {
            var qtyAll = byMonthTotal.GetValueOrDefault(kv.Key.month, 0);
            var pct = qtyAll > 0 ? Math.Round((double)kv.Value / qtyAll * 100.0, 2) : 0.0;
            totalCars += kv.Value;
            items.Add(new BankLoanEuRow(
                ++idx, kv.Key.month, kv.Key.bankCode,
                bankMap.GetValueOrDefault(kv.Key.bankCode, kv.Key.bankCode),
                kv.Value, qtyAll, pct));
        }

        var srcMethod = isWh
            ? "Rpt_DLSDealLoanEUBankMarketSum_01_WH (BizHTC.Report.cs:29409)"
            : "Rpt_DLSDealLoanEUBankMarketSum_01_Main (BizHTC.Report.cs:29274)";
        return (null, new BankLoanEuResponse(srcMethod, isWh, items.Count, totalCars, items));
    }
}

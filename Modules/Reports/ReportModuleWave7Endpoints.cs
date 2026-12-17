using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Module Reports Wave 7 — port 1:1 12 màn hình báo cáo lõi hoàn toàn độc lập trong Modules/Reports (0 dòng chạm Program.cs):
/// 1) FrmReportTotalStockIn.cs (2021.1.TCMotor) — BizCarSv.Inventory.Report.cs:5398 / BizCarSv.WH.cs:10623 (Ser_InvReportTotalStockInRpt)
/// 2) FrmReportTotalStockOut.cs (2021.1.TCMotor) — BizCarSv.Inventory.Report.cs:1609 / BizCarSv.WH.cs:10313 (Ser_InvReportTotalStockOutRpt_New20230623)
/// 3) FrmRptPenaltyPmtDelay.cs (2010.HTC) — BizHTC.zTemp.cs:20909,21189 &amp; RptSQLQuery.cs:28048 (Rpt_PenaltyPmtDelay_New20210521)
/// 4) FrmPivotRevenueByDealer.cs (2010.HTC) — BizHTC.HDDTIntergration.cs:23648,23910 (Rpt_Revenue_HTCInvoice_New20191014 — strTypeReport=0)
/// 5) FrmPivotRevenueBySpec.cs (2010.HTC) — BizHTC.HDDTIntergration.cs:23648,23910 (Rpt_Revenue_HTCInvoice_New20191014 — strTypeReport=1)
/// 6) FrmPivotRetailContract.cs (2010.HTC) — BizHTC.Contract.cs:10584,10895 &amp; RptSQLQuery.cs:32876 (Rpt_DlrContractGet_New20190619)
/// 7) FrmPivotRetailContractInstock.cs (2010.HTC) — BizHTC.zTemp.cs:34746 &amp; RptSQLQuery.cs:33696 (Rpt_DlrContractInstock_New201900722)
/// 8) FrmPivotSumUpCarStatusAtDealer.cs (2010.HTC) — BizHTC.Report.cs:23806 &amp; RptSQLQuery.cs:38536 (RptStatistic_DealerStock_21_New20181115)
/// 9) FrmPivotSumUpCarStatusAtDealer_ForSale.cs (2010.HTC) — BizHTC.zTemp.cs:40209 (RptStatistic_DealerStock_ForSale_New20230306)
/// 10) FrmPivotTonkho.cs (2010.HTC) — BizHTC.Report.cs:5372 (RptStatistic_HTCStock02_New20230509)
/// 11) FrmPivotTranspPlan.cs (2010.HTC) — BizHTC.Storage.cs:1316 (Rpt_PivotTransPlan_New20181115)
/// 12) FrmReportHRSalesManOfQuarter.cs (2010.HTC) — FrmReportHRSalesManOfQuarter.cs:135-397 (Rpt_HRSalesMan_TypeDealer / _TypeArea)
/// </summary>
public static class ReportModuleWave7Endpoints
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
            return Results.Json(new
            {
                error = $"{errNamespace}.CommonAppData_MstDealerCannotAccess",
                message = $"Tài khoản đại lý {effUserDealer} không được phép tra cứu dữ liệu của đại lý {requestedDealer}!"
            }, statusCode: 403);
        }
        return null;
    }

    private static IResult GuardHtcOnly(string? effUserDealer, string errNamespace) =>
        Results.Json(new
        {
            error = $"{errNamespace}.CommonAppData_MstDealerCannotAccess",
            message = $"Tài khoản đại lý {effUserDealer} không được phép truy cập báo cáo cấp HTC!"
        }, statusCode: 403);

    private static (DateTime? start, DateTime? end) NormalizeDateRange(DateTime? from, DateTime? to)
    {
        var s = from?.Date;
        var e = to?.Date.AddDays(1).AddTicks(-1);
        return (s, e);
    }

    private static bool TryParseMonth(string? raw, out DateTime firstDay)
    {
        firstDay = default;
        var s = Clean(raw);
        if (s is null) return false;
        if (DateTime.TryParseExact(s, new[] { "yyyy-MM", "yyyy-MM-dd", "yyyy/MM", "yyyy/MM/dd" },
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            firstDay = new DateTime(dt.Year, dt.Month, 1);
            return true;
        }
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
        {
            firstDay = new DateTime(dt.Year, dt.Month, 1);
            return true;
        }
        return false;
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

    private static async Task<Dictionary<string, (Dealer dealer, string areaCode, string areaName)>> LoadDealerAreaMapAsync(
        AppDbContext db, Guid orgId)
    {
        var dealers = await db.Dealers.Where(d => d.OrgId == orgId).AsNoTracking().ToListAsync();
        var provinces = await db.MstProvinces.Where(p => p.OrgId == orgId).ToListAsync();
        var areas = await db.Areas.Where(a => a.OrgId == orgId).ToListAsync();

        var provMap = provinces.GroupBy(p => p.ProvinceCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var areaMap = areas.GroupBy(a => a.AreaCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var result = new Dictionary<string, (Dealer dealer, string areaCode, string areaName)>(StringComparer.OrdinalIgnoreCase);
        foreach (var dl in dealers)
        {
            var code = Clean(dl.DealerCode);
            if (code is null) continue;
            var provCode = Clean(dl.ProvinceCode);
            var areaCode = "";
            if (provCode is not null && provMap.TryGetValue(provCode, out var pr) && !string.IsNullOrWhiteSpace(pr.AreaCode))
            {
                var pArea = pr.AreaCode.Trim();
                if (areaMap.TryGetValue(pArea, out var ar))
                    areaCode = ar.Level == 3 ? (Clean(ar.AreaRootCode) ?? ar.AreaCode) : ar.AreaCode;
                else
                    areaCode = pArea;
            }
            var areaName = areaCode.Length > 0 && areaMap.TryGetValue(areaCode, out var rootAr) ? rootAr.AreaName : areaCode;
            result[code] = (dl, areaCode, areaName);
        }
        return result;
    }

    public static void MapReportWave7Endpoints(this WebApplication app)
    {
        // =========================================================================
        // W7-1: BÁO CÁO TỔNG HỢP NHẬP KHO PHỤ TÙNG — FrmReportTotalStockIn.cs
        // Nguồn LIVE: BizCarSv.Inventory.Report.cs:5398 / BizCarSv.WH.cs:10623
        // =========================================================================

        app.MapGet("/api/mod/reports/total-stock-in/suppliers", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? dealerCode, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;
            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

            var mstSuppliers = await db.SerMstSuppliers
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .AsNoTracking().ToListAsync();
            var svcSuppliers = await db.ServiceSuppliers
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .AsNoTracking().ToListAsync();

            var merged = mstSuppliers
                .Where(s => effDealer is null || string.IsNullOrWhiteSpace(s.DealerCode) || string.Equals(s.DealerCode.Trim(), effDealer, StringComparison.OrdinalIgnoreCase))
                .Select(s => new { supplierID = Clean(s.SupplierID) ?? s.SupplierCode, supplierCode = s.SupplierCode, supplierName = s.SupplierName ?? s.SupplierCode })
                .Concat(svcSuppliers
                    .Where(s => effDealer is null || string.IsNullOrWhiteSpace(s.DealerCode) || string.Equals(s.DealerCode.Trim(), effDealer, StringComparison.OrdinalIgnoreCase))
                    .Select(s => new { supplierID = s.SupplierCode, supplierCode = s.SupplierCode, supplierName = s.SupplierName ?? s.SupplierCode }))
                .GroupBy(x => x.supplierID, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(x => x.supplierID)
                .ToList();

            return Results.Ok(new { isHtc, lockedDealerCode = isHtc ? null : effUserDealer, suppliers = merged });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/total-stock-in", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? fromDate, DateTime? toDate,
            string? supplierId, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteTotalStockInAsync(db, t, user, dealerCode, fromDate, toDate, supplierId, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/total-stock-in/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? fromDate, DateTime? toDate,
            string? supplierId, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteTotalStockInAsync(db, t, user, dealerCode, fromDate, toDate, supplierId, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.StockInNo, x.SupplierID, x.SupplierName, x.DateIn, x.Remark, x.Amount, x.VatAmount, x.SumAmount
            });
            return CsvResult("TotalStockIn.csv",
                new[] { "STT", "Đại lý", "Số phiếu nhập", "Mã NCC", "Nhà cung cấp", "Ngày nhập", "Diễn giải", "Tiền hàng", "Thuế VAT", "Tổng tiền" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W7-2: BÁO CÁO TỔNG HỢP XUẤT KHO PHỤ TÙNG — FrmReportTotalStockOut.cs
        // Nguồn LIVE: BizCarSv.Inventory.Report.cs:1609 / BizCarSv.WH.cs:10313
        // =========================================================================

        app.MapGet("/api/mod/reports/total-stock-out", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? fromDate, DateTime? toDate,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteTotalStockOutAsync(db, t, user, dealerCode, fromDate, toDate, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/total-stock-out/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? fromDate, DateTime? toDate,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteTotalStockOutAsync(db, t, user, dealerCode, fromDate, toDate, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.StockOutTime, x.StockOutNo, x.Note, x.StockOutType, x.Amount
            });
            return CsvResult("TotalStockOut.csv",
                new[] { "STT", "Đại lý", "Ngày xuất", "Số phiếu xuất", "Diễn giải", "Loại xuất", "Tổng số tiền" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W7-3: BÁO CÁO TÍNH PHẠT THANH TOÁN CHẬM — FrmRptPenaltyPmtDelay.cs
        // Nguồn LIVE: BizHTC.zTemp.cs:20909,21189 & RptSQLQuery.cs:28048
        // =========================================================================

        app.MapGet("/api/mod/reports/penalty-pmt-delay/dealers", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.FlagActive == null)
                    && d.DealerCode != "HTC" && d.DealerCode != "HTC.Public")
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

        app.MapGet("/api/mod/reports/penalty-pmt-delay", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? approvedDate2From, DateTime? approvedDate2To, DateTime? paymentEndDateTo,
            string? ttcStatus, string? soCode, string? dealerCode, string? flagIsHtc,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePenaltyPmtDelayAsync(
                db, t, user, approvedDate2From, approvedDate2To, paymentEndDateTo, ttcStatus, soCode, dealerCode, flagIsHtc, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/penalty-pmt-delay/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? approvedDate2From, DateTime? approvedDate2To, DateTime? paymentEndDateTo,
            string? ttcStatus, string? soCode, string? dealerCode, string? flagIsHtc,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePenaltyPmtDelayAsync(
                db, t, user, approvedDate2From, approvedDate2To, paymentEndDateTo, ttcStatus, soCode, dealerCode, flagIsHtc, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.DealerName, x.SoCode, x.OsodMinApprovedDate, x.TotalApprovedQuantity,
                x.TotalUnitPriceActual, x.MaxQtyDateDelayPmtCoc, x.MaxQtyDateDelayOpenGrm, x.MaxQtyDateDelayPmtGrm,
                x.MaxQtyDateDelay60Pmt, x.MaxQtyDelay40PmtRemain, x.TotalDatePenalty, x.MdcPenaltyPercent,
                x.AmountPenaltyTTC, x.PenalizeActual, x.FlagEarlyCancel
            });
            return CsvResult("PenaltyPmtDelay.csv",
                new[] { "STT", "Mã ĐL", "Tên ĐL", "Số ĐH", "Ngày XN ĐH", "SL duyệt", "Giá trị ĐH thực tế",
                    "Chậm TT cọc", "Chậm PH BL", "Chậm TT BL", "Chậm TT 60%", "Chậm TT 40%", "Tổng ngày phạt",
                    "% phạt", "Số tiền phạt TTC", "Phạt thực tế", "Xe sắp hủy" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W7-4 & W7-5: DOANH THU HÓA ĐƠN HTC THEO ĐẠI LÝ / SPEC
        // FrmPivotRevenueByDealer.cs & FrmPivotRevenueBySpec.cs — BizHTC.HDDTIntergration.cs:23648,23910
        // =========================================================================

        app.MapGet("/api/mod/reports/pivot-revenue-by-dealer", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            int? year, DateTime? fromDate, DateTime? toDate, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteRevenueHtcInvoiceAsync(db, t, user, "0", year, fromDate, toDate, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/pivot-revenue-by-dealer/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            int? year, DateTime? fromDate, DateTime? toDate, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteRevenueHtcInvoiceAsync(db, t, user, "0", year, fromDate, toDate, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.DealerItems.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.DealerName, x.CompanyName,
                x.TongDoanhThu_01, x.TongDoanhThu_02, x.TongDoanhThu_03, x.TongDoanhThu_04,
                x.TongDoanhThu_05, x.TongDoanhThu_06, x.TongDoanhThu_07, x.TongDoanhThu_08,
                x.TongDoanhThu_09, x.TongDoanhThu_10, x.TongDoanhThu_11, x.TongDoanhThu_12, x.TongDoanhThu,
                x.SoLuong_01, x.SoLuong_02, x.SoLuong_03, x.SoLuong_04,
                x.SoLuong_05, x.SoLuong_06, x.SoLuong_07, x.SoLuong_08,
                x.SoLuong_09, x.SoLuong_10, x.SoLuong_11, x.SoLuong_12, x.SoLuong
            });
            return CsvResult("PivotRevenueByDealer.csv",
                new[] { "STT", "Mã ĐL", "Tên ĐL", "Công ty",
                    "DT T1", "DT T2", "DT T3", "DT T4", "DT T5", "DT T6", "DT T7", "DT T8", "DT T9", "DT T10", "DT T11", "DT T12", "Tổng DT",
                    "SL T1", "SL T2", "SL T3", "SL T4", "SL T5", "SL T6", "SL T7", "SL T8", "SL T9", "SL T10", "SL T11", "SL T12", "Tổng SL" },
                rows);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/pivot-revenue-by-spec", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            int? year, DateTime? fromDate, DateTime? toDate, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteRevenueHtcInvoiceAsync(db, t, user, "1", year, fromDate, toDate, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/pivot-revenue-by-spec/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            int? year, DateTime? fromDate, DateTime? toDate, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteRevenueHtcInvoiceAsync(db, t, user, "1", year, fromDate, toDate, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.SpecItems.Select(x => new object?[]
            {
                x.Index, x.ModelCode, x.ActualSpec, x.SpecDescription, x.AssemblyStatus,
                x.TongDoanhThu_01, x.TongDoanhThu_02, x.TongDoanhThu_03, x.TongDoanhThu_04,
                x.TongDoanhThu_05, x.TongDoanhThu_06, x.TongDoanhThu_07, x.TongDoanhThu_08,
                x.TongDoanhThu_09, x.TongDoanhThu_10, x.TongDoanhThu_11, x.TongDoanhThu_12, x.TongDoanhThu,
                x.SoLuong_01, x.SoLuong_02, x.SoLuong_03, x.SoLuong_04,
                x.SoLuong_05, x.SoLuong_06, x.SoLuong_07, x.SoLuong_08,
                x.SoLuong_09, x.SoLuong_10, x.SoLuong_11, x.SoLuong_12, x.SoLuong
            });
            return CsvResult("PivotRevenueBySpec.csv",
                new[] { "STT", "Model", "Spec thực tế", "Mô tả xe", "Loại lắp ráp",
                    "DT T1", "DT T2", "DT T3", "DT T4", "DT T5", "DT T6", "DT T7", "DT T8", "DT T9", "DT T10", "DT T11", "DT T12", "Tổng DT",
                    "SL T1", "SL T2", "SL T3", "SL T4", "SL T5", "SL T6", "SL T7", "SL T8", "SL T9", "SL T10", "SL T11", "SL T12", "Tổng SL" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W7-6: BÁO CÁO PIVOT THỐNG KÊ HỢP ĐỒNG BÁN LẺ — FrmPivotRetailContract.cs
        // Nguồn LIVE: BizHTC.Contract.cs:10584,10895 & RptSQLQuery.cs:32876
        // =========================================================================

        app.MapGet("/api/mod/reports/pivot-retail-contract/lookups", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.FlagActive == null)
                    && d.DealerCode != "HTC" && d.DealerCode != "HTC.Public")
                .OrderBy(d => d.DealerCode).AsNoTracking().ToListAsync();
            if (!isHtc && effUserDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            var areas = await db.Areas.Where(a => a.OrgId == t.OrgId && a.Level == 2 && a.Status == "1")
                .OrderBy(a => a.AreaCode).Select(a => new { a.AreaCode, a.AreaName }).ToListAsync();

            return Results.Ok(new
            {
                isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                dealers = dealers.Select(d => new { d.DealerCode, d.DealerName }).ToList(),
                areas
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/pivot-retail-contract", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            int? originYear, DateTime? createdDateFrom, DateTime? createdDateTo,
            string? dealerCode, string? areaCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePivotRetailContractAsync(
                db, t, user, originYear, createdDateFrom, createdDateTo, dealerCode, areaCode, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/pivot-retail-contract/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            int? originYear, DateTime? createdDateFrom, DateTime? createdDateTo,
            string? dealerCode, string? areaCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePivotRetailContractAsync(
                db, t, user, originYear, createdDateFrom, createdDateTo, dealerCode, areaCode, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.DetailItems.Select(x => new object?[]
            {
                x.Index, x.AreaNameDealer, x.HTCStaffInCharge, x.DCDealerCode, x.DealerName, x.DlrContractNo,
                x.ModelCode, x.SpecCode, x.SpecDescription, x.ColorCode, x.ColorExtNameVN,
                x.TondauChuaGiao, x.PhatSinhTrongKy, x.GiaoXeTrongKy, x.SoLuongHuy, x.SoLuongHuyRC, x.SoLuongHuyPS, x.TonCuoiChuaGiao,
                x.SMName, x.DDLCFullName, x.BankName, x.SalesTypeNameVN, x.UnitPrice, x.CreatedDate
            });
            return CsvResult("PivotRetailContract.csv",
                new[] { "STT", "Vùng ĐL", "NV HTC", "Mã ĐL", "Tên ĐL", "Số HĐBL",
                    "Model", "Spec", "Mô tả", "Mã màu", "Màu ngoại thất",
                    "Tồn đầu", "Phát sinh", "Giao xe", "Hủy", "Hủy RC1", "Hủy PS", "Tồn cuối",
                    "TVBH", "Khách hàng", "Ngân hàng", "Kiểu BL", "Đơn giá", "Ngày duyệt" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W7-7: BÁO CÁO PIVOT TUỔI TỒN HỢP ĐỒNG BÁN LẺ — FrmPivotRetailContractInstock.cs
        // Nguồn LIVE: BizHTC.zTemp.cs:34746 & RptSQLQuery.cs:33696
        // =========================================================================

        app.MapGet("/api/mod/reports/pivot-retail-contract-instock", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            int? originYear, string? dealerCode, string? areaCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePivotRetailContractInstockAsync(
                db, t, user, originYear, dealerCode, areaCode, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/pivot-retail-contract-instock/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            int? originYear, string? dealerCode, string? areaCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePivotRetailContractInstockAsync(
                db, t, user, originYear, dealerCode, areaCode, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.AreaNameDealer, x.HTCStaffInCharge, x.DCDealerCode, x.DealerName,
                x.DlrContractNo, x.DlrContractNoUser, x.FullName, x.ProvinceName, x.DistrictName,
                x.ModelCode, x.SpecCode, x.SpecDescription, x.ColorCode, x.ColorExtNameVN,
                x.SMName, x.SalesTypeNameVN, x.BankName, x.CreatedDate, x.DlvExpectedDate,
                x.RangeDate, x.RdInstock, x.UnitPrice, x.TotalPrice, x.TonCuoiChuaGiao
            });
            return CsvResult("PivotRetailContractInstock.csv",
                new[] { "STT", "Vùng ĐL", "NV HTC", "Mã ĐL", "Tên ĐL",
                    "Số HĐBL", "Số HĐ user", "Khách hàng", "Tỉnh", "Huyện",
                    "Model", "Spec", "Mô tả", "Mã màu", "Màu ngoại thất",
                    "TVBH", "Kiểu BL", "Hình thức/NH", "Ngày tạo", "Ngày dự kiến giao",
                    "Tuổi tồn (ngày)", "Nhóm tuổi tồn", "Đơn giá", "Thành tiền", "SL tồn cuối" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W7-8: TỔNG HỢP TRẠNG THÁI XE TẠI ĐẠI LÝ — FrmPivotSumUpCarStatusAtDealer.cs
        // Nguồn LIVE: BizHTC.Report.cs:23806 & RptSQLQuery.cs:38536
        // =========================================================================

        app.MapGet("/api/mod/reports/sumup-car-status-dealer", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteSumUpCarStatusAsync(
                db, t, user, fromDate, toDate, dealerCode, checkWH == true, forSale: false, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/sumup-car-status-dealer/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteSumUpCarStatusAsync(
                db, t, user, fromDate, toDate, dealerCode, checkWH == true, forSale: false, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.CarId, x.VIN, x.ModelCode, x.SpecDescription, x.ColorCode, x.ColorVnCombined,
                x.DealerCodeOwner, x.DealerCodeSource, x.NextDealerCodeOwner, x.NextDealNo,
                x.MyStatus, x.StatusValue, x.CustomsClearanceDate, x.CocOnlyCompletedDate,
                x.Cmp1PaymentEndDateCbu30Ckd15, x.DutyCompletedDate, x.TotalCompletedDate
            });
            return CsvResult("SumUpCarStatusAtDealer.csv",
                new[] { "STT", "CarId", "VIN", "Model", "Spec", "Mã màu", "Màu xe",
                    "ĐL sở hữu", "ĐL nguồn", "ĐL mua", "Số Deal bán",
                    "Mã trạng thái", "Trạng thái", "Ngày thông quan", "Hoàn thành cọc",
                    "TT tối thiểu 30/15%", "Hoàn thành NVGX", "TT đủ 100%" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W7-9: TỒN KHO ĐẠI LÝ ĐỂ BÁN (FOR SALE) — FrmPivotSumUpCarStatusAtDealer_ForSale.cs
        // Nguồn LIVE: BizHTC.zTemp.cs:40209
        // =========================================================================

        app.MapGet("/api/mod/reports/sumup-car-status-dealer-forsale", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteSumUpCarStatusAsync(
                db, t, user, fromDate, toDate, dealerCode, checkWH == true, forSale: true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/sumup-car-status-dealer-forsale/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteSumUpCarStatusAsync(
                db, t, user, fromDate, toDate, dealerCode, checkWH == true, forSale: true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.AreaNameDealer, x.HTCStaffInCharge, x.DealerCodeOwner, x.DealerNameOwner,
                x.CarId, x.VIN, x.ModelCode, x.SpecDescription, x.ColorVnCombined,
                x.MyStatus, x.StatusValue, x.ProductionYear, x.COYear, x.SOCode,
                x.SMName, x.SalesTypeNameVN, x.DDDDeliveryDate, x.UnitPriceActual, x.PriceNew, x.RatePrice,
                x.DistrictName, x.ProvinceBuyerName, x.OsHddtInvoiceCode
            });
            return CsvResult("SumUpCarStatusAtDealerForSale.csv",
                new[] { "STT", "Vùng ĐL", "NV HTC", "Mã ĐL", "Tên ĐL",
                    "CarId", "VIN", "Model", "Spec", "Màu xe",
                    "Mã TT", "Trạng thái", "Năm SX", "Năm XX", "Số ĐH",
                    "TVBH", "Kiểu BL", "Ngày giao KH", "Giá HTC", "Giá bán lẻ", "Tỷ lệ giá",
                    "Quận/Huyện", "Tỉnh KH", "Mã HĐĐT" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W7-10: BÁO CÁO PIVOT TỒN KHO XE HTC — FrmPivotTonkho.cs
        // Nguồn LIVE: BizHTC.Report.cs:5372 (RptStatistic_HTCStock02_New20230509)
        // =========================================================================

        app.MapGet("/api/mod/reports/pivot-tonkho", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? asOfDate, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePivotTonkhoAsync(db, t, user, asOfDate, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/pivot-tonkho/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? asOfDate, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePivotTonkhoAsync(db, t, user, asOfDate, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.DetailItems.Select(x => new object?[]
            {
                x.Index, x.VIN, x.ModelCode, x.ModelName, x.ActualSpec, x.SpecDescription, x.ColorCode, x.ColorExtNameVN,
                x.StorageCodeCurrent, x.LoaiThung, x.FlagRepair, x.ProductionYear, x.COYear,
                x.MyDays, x.RangeDate, x.UnitPrice, x.ShippingDateStart, x.ShippingDateEnd, x.StoreDate, x.CQStartDate, x.CQEndDate
            });
            return CsvResult("PivotTonkhoHTC.csv",
                new[] { "STT", "VIN", "Model", "Tên Model", "Spec thực tế", "Mô tả", "Mã màu", "Màu ngoại thất",
                    "Kho hiện tại", "Loại thùng", "Sửa chữa", "Năm SX", "Năm XX",
                    "Tuổi tồn", "Khoảng ngày", "Đơn giá", "Ngày lên tàu", "Ngày đến cảng", "Ngày nhập kho", "Ngày KTCL", "Ngày CNCL" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W7-11: BÁO CÁO PIVOT KẾ HOẠCH VẬN TẢI — FrmPivotTranspPlan.cs
        // Nguồn LIVE: BizHTC.Storage.cs:1316 (Rpt_PivotTransPlan_New20181115)
        // =========================================================================

        app.MapGet("/api/mod/reports/pivot-transp-plan/lookups", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .OrderBy(d => d.DealerCode).Select(d => new { d.DealerCode, d.DealerName }).ToListAsync();
            var transporters = await db.Transporters.Where(tr => tr.OrgId == t.OrgId && tr.FlagActive == "1")
                .OrderBy(tr => tr.TransporterCode).Select(tr => new { tr.TransporterCode, tr.TransporterName }).ToListAsync();
            return Results.Ok(new { isHtc, lockedDealerCode = isHtc ? null : effUserDealer, dealers, transporters });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/pivot-transp-plan", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate, DateTime? toDate, DateTime? dlvStartFrom, DateTime? dlvStartTo,
            string? dealerCode, string? transpStatus, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePivotTranspPlanAsync(
                db, t, user, fromDate, toDate, dlvStartFrom, dlvStartTo, dealerCode, transpStatus, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/pivot-transp-plan/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate, DateTime? toDate, DateTime? dlvStartFrom, DateTime? dlvStartTo,
            string? dealerCode, string? transpStatus, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePivotTranspPlanAsync(
                db, t, user, fromDate, toDate, dlvStartFrom, dlvStartTo, dealerCode, transpStatus, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.FlagChungChung, x.NgayChungChung, x.VIN, x.ModelCode, x.ModelName,
                x.DealerCode, x.DealerName, x.StorageCode, x.TransporterCode, x.TransporterName,
                x.TinhGiaoHuyenGiao, x.TinhNhanHuyenNhan, x.Total
            });
            return CsvResult("PivotTranspPlan.csv",
                new[] { "STT", "Loại (KH/TT)", "Ngày VT", "VIN", "Model", "Tên Model",
                    "Mã ĐL", "Tên ĐL", "Kho", "Mã ĐVVT", "Đơn vị vận tải",
                    "Tỉnh/Huyện giao", "Tỉnh/Huyện nhận", "Số lượng" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W7-12: BIẾN ĐỘNG NHÂN SỰ TVBH THEO QUÝ — FrmReportHRSalesManOfQuarter.cs
        // Nguồn LIVE: FrmReportHRSalesManOfQuarter.cs:135-397 & BizHTC.zzzzCode.cs:14509,15921
        // =========================================================================

        app.MapGet("/api/mod/reports/hr-salesman-quarter/lookups", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && d.FlagActive == "1"
                    && d.DealerCode != "HTC" && d.DealerCode != "HTCV" && d.DealerCode != "HTCVN")
                .OrderBy(d => d.DealerCode).AsNoTracking().ToListAsync();
            if (!isHtc && effUserDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            var areas = await db.Areas.Where(a => a.OrgId == t.OrgId && a.Status == "1")
                .OrderBy(a => a.AreaCode).Select(a => new { a.AreaCode, a.AreaName, a.Level }).ToListAsync();
            var smTypes = await db.SalesManTypes.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.SMType).Select(s => new { s.SMType, s.SMTypeName }).ToListAsync();

            return Results.Ok(new
            {
                isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                dealers = dealers.Select(d => new { d.DealerCode, d.DealerName }).ToList(),
                areas,
                smTypes
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/hr-salesman-quarter", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? reportType, string? dealerCode, string? areaCode, string? smType,
            string? monthFrom, string? monthTo, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteHrSalesManQuarterAsync(
                db, t, user, reportType, dealerCode, areaCode, smType, monthFrom, monthTo, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/hr-salesman-quarter/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? reportType, string? dealerCode, string? areaCode, string? smType,
            string? monthFrom, string? monthTo, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteHrSalesManQuarterAsync(
                db, t, user, reportType, dealerCode, areaCode, smType, monthFrom, monthTo, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.ReportType, x.Code, x.Name, x.SmType, x.Year, x.Quarter, x.Label,
                x.AvgWorking, x.TotalNoWorking, x.Ratio
            });
            return CsvResult("HRSalesManOfQuarter.csv",
                new[] { "STT", "Loại BC", "Mã ĐL/KV", "Tên ĐL/KV", "Loại NV", "Năm", "Quý", "Kỳ báo cáo",
                    "TB đang làm việc", "Tổng nghỉ việc", "Tỷ lệ biến động (%)" },
                rows);
        }).RequireAuthorization();
    }

    // =========================================================================
    // IMPLEMENTATIONS (1:1 CANONICAL LOGIC, client-side aggregation only)
    // =========================================================================

    private sealed record StockInRow(
        int Index, string DealerCode, long? StockInId, string StockInNo, string SupplierID, string SupplierName,
        string DateIn, string Remark, decimal Amount, decimal VatAmount, decimal SumAmount);
    private sealed record StockInResponse(
        string SourceMethod, bool CheckWH, int Count, decimal TotalAmount, decimal TotalVatAmount, decimal TotalSumAmount, List<StockInRow> Items);

    private static async Task<(IResult? err, StockInResponse? data)> ExecuteTotalStockInAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, DateTime? fromDate, DateTime? toDate,
        string? supplierId, bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var errCode = isWh ? "ErrCarSv_WH.Ser_InvReportTotalStockInRpt_WH" : "ErrCarSv.Ser_InvReportTotalStockInRpt";
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
            return (Results.BadRequest(new { error = errCode, message = "Từ ngày không được lớn hơn đến ngày!" }), null);

        var (dtStart, dtEnd) = NormalizeDateRange(fromDate, toDate);
        var supTokens = (supplierId ?? "").Split(new[] { '|', ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var instances = await db.PartInstances.Where(pi => pi.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var partStockIns = await db.PartStockIns.Where(s => s.OrgId == t.OrgId).ToListAsync();
        var partStockInLines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var svcStockIns = await db.ServiceStockIns.Where(s => s.OrgId == t.OrgId).ToListAsync();
        var svcStockInLines = await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var mstSups = await db.SerMstSuppliers.Where(s => s.OrgId == t.OrgId).ToListAsync();
        var svcSups = await db.ServiceSuppliers.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();

        var psiById = partStockIns.ToDictionary(s => s.Id);
        var ssiById = svcStockIns.ToDictionary(s => s.Id);
        var supNameById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in svcSups)
            supNameById[s.SupplierCode.Trim()] = s.SupplierName ?? s.SupplierCode;
        foreach (var s in mstSups)
        {
            var idKey = Clean(s.SupplierID) ?? s.SupplierCode;
            supNameById[idKey] = s.SupplierName ?? idKey;
            supNameById[s.SupplierCode.Trim()] = s.SupplierName ?? s.SupplierCode;
        }

        // Map (StockInId, DealerCode, PartID/PartCode) -> VAT
        var psiLinesByHeader = partStockInLines.GroupBy(l => l.StockInId).ToDictionary(g => g.Key, g => g.ToList());
        var ssiLinesByHeader = svcStockInLines.GroupBy(l => l.ServiceStockInId).ToDictionary(g => g.Key, g => g.ToList());

        var buckets = new Dictionary<(string dl, long? siId, string siNo, string supId, DateTime dt), (decimal amt, decimal vatAmt)>();

        foreach (var pi in instances)
        {
            if (pi.Status is "4" or "5") continue;
            if (!pi.StockInId.HasValue) continue;
            var dlCode = Clean(pi.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dlCode, effDealer, StringComparison.OrdinalIgnoreCase)) continue;

            var dateIn = pi.DateIn ?? DateTime.MinValue;
            if (dtStart.HasValue && (!pi.DateIn.HasValue || pi.DateIn.Value < dtStart.Value)) continue;
            if (dtEnd.HasValue && (!pi.DateIn.HasValue || pi.DateIn.Value > dtEnd.Value)) continue;

            string? supId = null;
            string? siNo = Clean(pi.StockInNo);
            decimal vatPct = pi.SIVAT ?? 0m;

            if (psiById.TryGetValue(pi.StockInId.Value, out var psi))
            {
                if (psi.Status is "4" or "5") continue;
                if (!string.IsNullOrWhiteSpace(psi.DealerCode) && !string.Equals(psi.DealerCode.Trim(), dlCode, StringComparison.OrdinalIgnoreCase))
                    continue;
                supId = Clean(psi.SupplierID);
                siNo ??= psi.StockInNo;
                if (psiLinesByHeader.TryGetValue(psi.Id, out var lines))
                {
                    var ln = lines.FirstOrDefault(l =>
                        (!string.IsNullOrWhiteSpace(l.PartID) && !string.IsNullOrWhiteSpace(pi.PartID) && string.Equals(l.PartID.Trim(), pi.PartID.Trim(), StringComparison.OrdinalIgnoreCase))
                        || string.Equals(l.PartCode, pi.PartCode, StringComparison.OrdinalIgnoreCase));
                    if (ln is not null) vatPct = ln.VAT;
                }
            }
            else if (ssiById.TryGetValue(pi.StockInId.Value, out var ssi))
            {
                if (ssi.Status is "4" or "5") continue;
                if (!string.IsNullOrWhiteSpace(ssi.DealerCode) && !string.Equals(ssi.DealerCode.Trim(), dlCode, StringComparison.OrdinalIgnoreCase))
                    continue;
                supId = Clean(ssi.SupplierCode);
                siNo ??= ssi.StockInNo;
                if (ssiLinesByHeader.TryGetValue(ssi.Id, out var lines))
                {
                    var ln = lines.FirstOrDefault(l =>
                        (!string.IsNullOrWhiteSpace(l.PartID) && !string.IsNullOrWhiteSpace(pi.PartID) && string.Equals(l.PartID.Trim(), pi.PartID.Trim(), StringComparison.OrdinalIgnoreCase))
                        || string.Equals(l.PartCode, pi.PartCode, StringComparison.OrdinalIgnoreCase));
                    if (ln is not null) vatPct = ln.Vat;
                }
            }
            else continue;

            var effSup = supId ?? "";
            if (supTokens.Count > 0 && !supTokens.Contains(effSup)) continue;

            var lineAmt = pi.Quantity * (pi.SIPrice ?? 0m);
            var lineVat = lineAmt * 0.01m * vatPct;
            var key = (dlCode.ToUpperInvariant(), pi.StockInId, siNo ?? $"SI-{pi.StockInId}", effSup, dateIn.Date);
            var cur = buckets.GetValueOrDefault(key);
            buckets[key] = (cur.amt + lineAmt, cur.vatAmt + lineVat);
        }

        var items = new List<StockInRow>();
        decimal totAmt = 0m, totVat = 0m, totSum = 0m;
        int idx = 0;
        foreach (var kv in buckets.OrderBy(x => x.Key.dt).ThenBy(x => x.Key.siNo))
        {
            var amt = Math.Round(kv.Value.amt, 2);
            var vat = Math.Round(kv.Value.vatAmt, 2);
            var sum = Math.Round(amt + vat, 2);
            totAmt += amt;
            totVat += vat;
            totSum += sum;
            var supName = kv.Key.supId.Length > 0 && supNameById.TryGetValue(kv.Key.supId, out var sn) ? sn : kv.Key.supId;
            items.Add(new StockInRow(++idx, kv.Key.dl, kv.Key.siId, kv.Key.siNo, kv.Key.supId, supName,
                kv.Key.dt.ToString("yyyy-MM-dd"), "Nhập kho", amt, vat, sum));
        }

        var srcMethod = isWh
            ? "Ser_InvReportTotalStockInRpt_WH (BizCarSv.WH.cs:10623)"
            : "Ser_InvReportTotalStockInRpt (BizCarSv.Inventory.Report.cs:5398)";
        return (null, new StockInResponse(srcMethod, isWh, items.Count, Math.Round(totAmt, 2), Math.Round(totVat, 2), Math.Round(totSum, 2), items));
    }

    private sealed record StockOutRow(
        int Index, string DealerCode, string StockOutTime, string StockOutNo, string Note, string StockOutType, decimal Amount);
    private sealed record StockOutResponse(
        string SourceMethod, bool CheckWH, int Count, decimal TotalAmount, List<StockOutRow> Items);

    private static async Task<(IResult? err, StockOutResponse? data)> ExecuteTotalStockOutAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, DateTime? fromDate, DateTime? toDate,
        bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var errCode = isWh ? "ErrCarSv_WH.Ser_InvReportTotalStockOutRpt_WH" : "ErrCarSv.Ser_InvReportTotalStockOutRpt";
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
            return (Results.BadRequest(new { error = errCode, message = "Từ ngày không được lớn hơn đến ngày!" }), null);

        var (dtStart, dtEnd) = NormalizeDateRange(fromDate, toDate);

        var svcOuts = await db.ServiceStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3").AsNoTracking().ToListAsync();
        var svcOutLines = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var partOuts = await db.PartStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToListAsync();
        var partOutLines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var supPayments = await db.SupplierPayments.Where(p => p.OrgId == t.OrgId && p.Status == "A").ToListAsync();
        var supPaymentLines = await db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId).ToListAsync();

        var svcLinesByOut = svcOutLines.GroupBy(l => l.ServiceStockOutId).ToDictionary(g => g.Key, g => g.ToList());
        var partLinesByOut = partOutLines.GroupBy(l => l.StockOutId).ToDictionary(g => g.Key, g => g.ToList());
        var spLinesByNo = supPaymentLines.GroupBy(l => l.PaymentNo.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        static string MapStockOutType(string? raw, string? text) => (raw ?? "").Trim() switch
        {
            "1" => "Xuất dịch vụ",
            "2" => "Xuất thường",
            _ => string.IsNullOrWhiteSpace(text) ? (raw ?? "") : text
        };

        var rawRows = new List<(DateTime dt, string dl, string no, string note, string type, decimal amt)>();

        foreach (var so in svcOuts)
        {
            var dl = Clean(so.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            var dt = so.StockOutDate ?? so.CreatedAt;
            if (dtStart.HasValue && dt < dtStart.Value) continue;
            if (dtEnd.HasValue && dt > dtEnd.Value) continue;
            if (!svcLinesByOut.TryGetValue(so.Id, out var lines) || lines.Count == 0) continue;

            var amt = lines.Sum(l => l.Quantity * l.Price * (1m + 0.01m * l.Vat));
            rawRows.Add((dt, dl, so.StockOutNo, "", MapStockOutType(so.StockOutType, null), amt));
        }

        foreach (var po in partOuts)
        {
            var dl = Clean(po.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            var dt = po.StockOutDateTime ?? po.StockOutDate;
            if (dtStart.HasValue && dt < dtStart.Value) continue;
            if (dtEnd.HasValue && dt > dtEnd.Value) continue;
            if (!partLinesByOut.TryGetValue(po.Id, out var lines) || lines.Count == 0) continue;

            var amt = lines.Sum(l => l.Quantity * (l.Price ?? 0m) * (1m + 0.01m * l.VAT));
            rawRows.Add((dt, dl, po.StockOutNo, po.Description ?? po.Reason ?? "", MapStockOutType(po.StockOutType, po.StockOutTypeText), amt));
        }

        foreach (var sp in supPayments)
        {
            var dl = Clean(sp.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            var appr = sp.ApprovedAt ?? sp.PaymentDate;
            if (dtStart.HasValue && (!appr.HasValue || appr.Value < dtStart.Value)) continue;
            if (dtEnd.HasValue && (!appr.HasValue || appr.Value > dtEnd.Value)) continue;
            if (!spLinesByNo.TryGetValue(sp.PaymentNo.Trim(), out var lines) || lines.Count == 0) continue;

            var amt = lines.Sum(l => l.QtyPay * l.Price * (1m + 0.01m * l.Vat));
            rawRows.Add(((appr ?? sp.CreatedAt).Date, dl, sp.PaymentNo, sp.Description ?? "", "Xuất trả nhà cung cấp", amt));
        }

        var items = new List<StockOutRow>();
        decimal totalAmt = 0m;
        int idx = 0;
        foreach (var r in rawRows.OrderBy(x => x.dt).ThenBy(x => x.no))
        {
            var rounded = Math.Round(r.amt, 2);
            totalAmt += rounded;
            items.Add(new StockOutRow(++idx, r.dl, r.dt.ToString("yyyy-MM-dd"), r.no, r.note, r.type, rounded));
        }

        var srcMethod = isWh
            ? "Ser_InvReportTotalStockOutRpt_WH_New20230623 (BizCarSv.WH.cs:10313)"
            : "Ser_InvReportTotalStockOutRpt_New20230623 (BizCarSv.Inventory.Report.cs:1609)";
        return (null, new StockOutResponse(srcMethod, isWh, items.Count, Math.Round(totalAmt, 2), items));
    }

    private sealed record PenaltyMasterRow(
        int Index, string DealerCode, string DealerName, string SoCode, string? OsoApprovedDate2, string? OsodMinApprovedDate,
        int TotalRequestedQuantity, int TotalApprovedQuantity, decimal TotalUnitPriceInit, decimal TotalUnitPriceActual,
        int MaxQtyDateDelayPmtCoc, int MaxQtyDateDelayOpenGrm, int MaxQtyDateDelayPmtGrm,
        int MaxQtyDateDelay60Pmt, int MaxQtyDelay40PmtRemain, int MaxQtyDateDelay100Pmt,
        int TotalDatePenalty, decimal MdcPenaltyPercent, decimal AmountPenaltyTTC, decimal PenalizeActual, string FlagEarlyCancel);

    private sealed record PenaltyDetailRow(
        int Index, string CarId, string DealerCode, string SoCode, string VIN, string ModelCode, string SpecCode,
        string? DepositDutyEndDate, string? GrtEndDate, string? PmgDateOpen, string? PmgdDateEnd,
        string? Cmp1Date, string? Cmp60Date, string? DutyCompletedDate, string? CarCancelDate,
        int QtyDateDelayPmtCoc, int QtyDateDelayOpenGrm, int QtyDateDelayPmtGrm,
        int QtyDateDelay60Pmt, int QtyDelay40PmtRemain, decimal TotalPs, decimal PsPayment, decimal TotalPercentDelayPmtCoc,
        decimal UnitPriceActual, string FlagEarlyCancel);

    private sealed record PenaltyResponse(
        string SourceMethod, bool CheckWH, int Count, decimal TotalPenaltyAmount,
        List<PenaltyMasterRow> Items, List<PenaltyDetailRow> DetailItems);

    private static async Task<(IResult? err, PenaltyResponse? data)> ExecutePenaltyPmtDelayAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        DateTime? approvedDate2From, DateTime? approvedDate2To, DateTime? paymentEndDateTo,
        string? ttcStatus, string? soCode, string? dealerCode, string? flagIsHtc,
        bool isWh, string? userDealerCode)
    {
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        if (!approvedDate2From.HasValue)
            return (Results.BadRequest(new { error = "ErrHTC.Rpt_PenaltyPmtDelay", message = "Vui lòng nhập Ngày xác nhận ĐH từ!" }), null);
        var dApprFrom = approvedDate2From.Value.Date;
        var dApprTo = (approvedDate2To ?? DateTime.Today).Date.AddDays(1).AddTicks(-1);
        if (dApprFrom > dApprTo)
            return (Results.BadRequest(new { error = "ErrHTC.Rpt_PenaltyPmtDelay", message = "Ngày xác nhận ĐH từ không được lớn hơn đến ngày!" }), null);

        if (!paymentEndDateTo.HasValue)
            return (Results.BadRequest(new { error = "ErrHTC.Rpt_PenaltyPmtDelay", message = "Vui lòng chọn Ngày xem báo cáo (paymentEndDateTo)!" }), null);
        var dPmtEndTo = paymentEndDateTo.Value.Date.AddDays(1).AddTicks(-1);

        var reqSo = Clean(soCode);
        var reqTtc = Clean(ttcStatus);
        var reqHtcFlag = Clean(flagIsHtc) switch { "HTC" => "1", "HTV" => "2", var x => x };

        var orders = await db.SalesOrders.Where(o => o.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var orderLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync();
        var pmts = await db.PmtPayments.Where(p => p.OrgId == t.OrgId && p.PaymentStatus == "F").ToListAsync();
        var pmtDtls = await db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var grts = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId && (g.Status == "A" || g.Status == "F")).ToListAsync();
        var grtDtls = await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")).ToListAsync();
        var doHdrs = await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId && d.Status != "R" && d.Status != "C").ToListAsync();
        var doCars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.ConfirmStatus != "R" && c.ConfirmStatus != "C").ToListAsync();
        var dmsCtrs = await db.DmsDealerContracts.Where(c => c.OrgId == t.OrgId && (c.DlrCtrStatus == "S" || c.DlrCtrStatus == "AJ")).ToListAsync();
        var dmsCtrDtls = await db.DmsDealerContractDtls.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var oldCtrs = await db.DealerContracts.Where(c => c.OrgId == t.OrgId && c.Status == "A").ToListAsync();
        var oldCtrDtls = await db.DealerContractDetails.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var discounts = await db.Discounts.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var payTerms = await db.PaymentTerms.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1").ToListAsync();

        var today = DateTime.Today;
        var activeDiscount = discounts
            .Where(d => d.EffectiveDate <= today && (!d.EffectiveDateEnd.HasValue || d.EffectiveDateEnd.Value >= today))
            .OrderByDescending(d => d.EffectiveDate)
            .FirstOrDefault();
        var penaltyPct = activeDiscount?.PenaltyPercent ?? 0m;

        var dealerMap = dealers.GroupBy(d => d.DealerCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var specMap = specs.GroupBy(s => s.SpecCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var pmtByNo = pmts.GroupBy(p => p.PaymentNo.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var grtById = grts.ToDictionary(g => g.Id);
        var doById = doHdrs.ToDictionary(d => d.Id);

        var linesBySoId = orderLines.GroupBy(l => l.SalesOrderId).ToDictionary(g => g.Key, g => g.ToList());
        var carsBySo = cars.Where(c => !string.IsNullOrWhiteSpace(c.SOCode))
            .GroupBy(c => c.SOCode!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var dmsCtrByNo = dmsCtrs.GroupBy(c => c.DlrCtrNo.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var dmsCtrByCar = dmsCtrDtls
            .Where(d => !string.IsNullOrWhiteSpace(d.CarId) && dmsCtrByNo.ContainsKey(d.DlrCtrNo.Trim()))
            .GroupBy(d => d.CarId.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.DlrCtrNo).First(), StringComparer.OrdinalIgnoreCase);
        var oldCtrById = oldCtrs.ToDictionary(c => c.Id);
        var oldCtrByCar = oldCtrDtls
            .Where(d => !string.IsNullOrWhiteSpace(d.CarId) && oldCtrById.ContainsKey(d.DealerContractId))
            .GroupBy(d => d.CarId.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var pmtDtlsByCar = pmtDtls
            .Where(d => !string.IsNullOrWhiteSpace(d.CarId) && pmtByNo.ContainsKey(d.PaymentNo.Trim()))
            .GroupBy(d => d.CarId!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(d => (d, pmtByNo[d.PaymentNo.Trim()])).ToList(), StringComparer.OrdinalIgnoreCase);

        var grtByCar = grtDtls
            .Where(d => !string.IsNullOrWhiteSpace(d.CarId))
            .GroupBy(d => d.CarId!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var doByCar = new Dictionary<string, (DeliveryOrderCar doc, DeliveryOrder hdr)>(StringComparer.OrdinalIgnoreCase);
        foreach (var doc in doCars)
        {
            if (!doById.TryGetValue(doc.DoId, out var hdr)) continue;
            var cid = Clean(doc.CarId);
            if (cid is not null && !doByCar.ContainsKey(cid)) doByCar[cid] = (doc, hdr);
        }

        var masterItems = new List<PenaltyMasterRow>();
        var detailItems = new List<PenaltyDetailRow>();
        decimal totalPenalty = 0m;
        int mIdx = 0, dIdx = 0;

        foreach (var oso in orders.OrderBy(o => o.SoCode))
        {
            if (oso.SoCode.Contains("TCG", StringComparison.OrdinalIgnoreCase)) continue;
            var appr2 = oso.ApprovedDate2 ?? oso.Approved2At;
            if (!appr2.HasValue || appr2.Value < dApprFrom || appr2.Value > dApprTo) continue;
            if (reqTtc is not null && !string.Equals(Clean(oso.FlagPmtDelayDone) ?? "0", reqTtc, StringComparison.OrdinalIgnoreCase)) continue;
            if (reqSo is not null && !string.Equals(oso.SoCode.Trim(), reqSo, StringComparison.OrdinalIgnoreCase)) continue;
            if (effDealer is not null && !string.Equals(oso.DealerCode.Trim(), effDealer, StringComparison.OrdinalIgnoreCase)) continue;

            if (!linesBySoId.TryGetValue(oso.Id, out var soLines) || soLines.Count == 0) continue;
            var totalReqQty = soLines.Sum(l => l.RequestedQuantity);
            var totalApprQty = soLines.Sum(l => l.ApprovedQuantity ?? 0);
            var totalInitPrice = soLines.Sum(l => (l.UnitPriceInit ?? l.UnitPrice) * l.RequestedQuantity);
            var osodMinAppr = soLines.Where(l => l.ApprovedDate.HasValue).Select(l => l.ApprovedDate!.Value).DefaultIfEmpty().Min();

            if (!carsBySo.TryGetValue(oso.SoCode.Trim(), out var soCars)) continue;

            var qualifyingCars = new List<(CarVinMaster car, DateTime? maxPmtEnd)>();
            foreach (var c in soCars)
            {
                if (reqHtcFlag is not null && !string.Equals(Clean(c.FlagisHTC), reqHtcFlag, StringComparison.OrdinalIgnoreCase)) continue;
                var isPaidOrCancelled = string.Equals(c.PaymentStatus, "F", StringComparison.OrdinalIgnoreCase) || c.CarCancelDate.HasValue;
                if (!isPaidOrCancelled) continue;

                var cKey = Clean(c.CarId) ?? c.VIN;
                var carPmts = pmtDtlsByCar.GetValueOrDefault(cKey) ?? new List<(PmtPaymentDetail, PmtPayment)>();
                var maxPmtEnd = carPmts.Where(x => x.Item2.PaymentEndDate.HasValue).Select(x => x.Item2.PaymentEndDate!.Value).DefaultIfEmpty().Max();
                var hasPmtEnd = carPmts.Any(x => x.Item2.PaymentEndDate.HasValue);

                if (c.CarCancelDate.HasValue || (hasPmtEnd && maxPmtEnd <= dPmtEndTo))
                    qualifyingCars.Add((c, hasPmtEnd ? maxPmtEnd : (DateTime?)null));
            }

            if (totalApprQty <= 0 || qualifyingCars.Count != totalApprQty) continue;

            var totalActualPrice = qualifyingCars.Sum(x => x.car.UnitPriceActual ?? 0m);
            int maxCoc = 0, maxOpenGrm = 0, maxPmtGrm = 0, max60 = 0, max40 = 0, max100 = 0;
            var earlyCancel = "0";

            foreach (var (car, maxPmtEnd) in qualifyingCars)
            {
                if (car.FlagEarlyCancel == "1") earlyCancel = "1";
                var cKey = Clean(car.CarId) ?? car.VIN;
                var unitActual = car.UnitPriceActual ?? 0m;
                var asm = !string.IsNullOrWhiteSpace(car.SpecCode) && specMap.TryGetValue(car.SpecCode.Trim(), out var sp)
                    ? (Clean(sp.AssemblyStatus) ?? "CKD")
                    : "CKD";

                // Line SO khớp spec/model/color
                var osod = soLines.FirstOrDefault(l =>
                    string.Equals(l.ModelCode, car.ModelCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(l.SpecCode, car.RootSpec ?? car.SpecCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(l.ColorCode, car.ColorCode, StringComparison.OrdinalIgnoreCase))
                    ?? soLines.First();

                var depositDutyEnd = osod.DepositDutyEndDate ?? car.DepositDutyEndDate;
                var grtEnd = osod.GrtEndDate;

                // Hợp đồng để lấy UnitPrice_InCtr & DepositPercent
                decimal? unitCtr = null;
                decimal? ctrDepositPct = null;
                if (car.FlagDealerContractDMS40 == "1" && !string.IsNullOrWhiteSpace(car.DlrCtrNo) && dmsCtrByCar.TryGetValue(cKey, out var dmsDtl))
                {
                    unitCtr = dmsDtl.UnitPrice;
                    ctrDepositPct = dmsCtrByNo.GetValueOrDefault(dmsDtl.DlrCtrNo.Trim())?.DepositPercent;
                }
                else if (oldCtrByCar.TryGetValue(cKey, out var oldDtl))
                {
                    unitCtr = oldDtl.UnitPrice;
                }

                var carPmts = pmtDtlsByCar.GetValueOrDefault(cKey) ?? new List<(PmtPaymentDetail, PmtPayment)>();
                var orderedPmts = carPmts
                    .Where(x => x.Item2.PaymentEndDate.HasValue)
                    .GroupBy(x => x.Item2.PaymentEndDate!.Value.Date)
                    .OrderBy(g => g.Key)
                    .ToList();

                decimal accum = 0m;
                DateTime? cmp1Date = null;
                DateTime? cmp60Date = null;
                var minThreshold = (ctrDepositPct.HasValue && unitCtr.HasValue)
                    ? (ctrDepositPct.Value / 100m) * unitCtr.Value
                    : (asm == "CBU" ? 0.30m : 0.15m) * unitActual;
                var pct60Threshold = 0.60m * unitActual;

                foreach (var pg in orderedPmts)
                {
                    accum += pg.Sum(x => x.Item1.Amount ?? 0m);
                    if (!cmp1Date.HasValue && minThreshold > 0m && accum >= minThreshold)
                        cmp1Date = pg.Key;
                    if (!cmp60Date.HasValue && pct60Threshold > 0m && accum >= pct60Threshold)
                        cmp60Date = pg.Key;
                }

                var totalPaid = carPmts.Sum(x => x.Item1.Amount ?? 0m);
                DateTime? dutyCompletedDate = (unitActual > 0m && totalPaid >= unitActual) ? maxPmtEnd : null;

                grtByCar.TryGetValue(cKey, out var grtDtl);
                var grtHdr = grtDtl is not null ? grtById.GetValueOrDefault(grtDtl.GuaranteeId) : null;
                var dateOpen = grtHdr?.DateOpen;
                var pmgdDateEnd = grtDtl?.DateEnd ?? grtHdr?.DateEnd;
                DateTime? cdoAppr2 = doByCar.TryGetValue(cKey, out var doPair) ? (doPair.hdr.Approved2At ?? doPair.hdr.ApprovedDate) : null;

                int delayCoc = 0, delayOpenGrm = 0, delayPmtGrm = 0, delay60 = 0, delay40 = 0;
                if (dateOpen.HasValue)
                {
                    var effCocDt = cmp1Date ?? car.CarCancelDate;
                    if (depositDutyEnd.HasValue && effCocDt.HasValue)
                        delayCoc = (effCocDt.Value.Date - depositDutyEnd.Value.Date).Days;

                    var effOpenDt = dateOpen ?? car.CarCancelDate;
                    if (grtEnd.HasValue && effOpenDt.HasValue)
                        delayOpenGrm = (effOpenDt.Value.Date - grtEnd.Value.Date).Days;

                    var effPmtGrmDt = dutyCompletedDate ?? car.CarCancelDate;
                    if (pmgdDateEnd.HasValue && effPmtGrmDt.HasValue)
                        delayPmtGrm = (effPmtGrmDt.Value.Date - pmgdDateEnd.Value.Date).Days;
                }
                else
                {
                    var eff60Dt = cmp60Date ?? car.CarCancelDate;
                    if (depositDutyEnd.HasValue && eff60Dt.HasValue)
                        delay60 = (eff60Dt.Value.Date - depositDutyEnd.Value.Date).Days;

                    if (cdoAppr2.HasValue && eff60Dt.HasValue)
                        delay40 = (eff60Dt.Value.Date - cdoAppr2.Value.Date).Days - 15;
                }

                var delay100 = dateOpen.HasValue ? Math.Max(0, delayPmtGrm) : Math.Max(0, Math.Max(delay60, delay40));
                maxCoc = Math.Max(maxCoc, delayCoc);
                maxOpenGrm = Math.Max(maxOpenGrm, delayOpenGrm);
                maxPmtGrm = Math.Max(maxPmtGrm, delayPmtGrm);
                max60 = Math.Max(max60, delay60);
                max40 = Math.Max(max40, delay40);
                max100 = Math.Max(max100, delay100);

                var totalPs = osod.ApprovedDate.HasValue
                    ? (payTerms.FirstOrDefault(pt => pt.EffectiveDateFrom <= osod.ApprovedDate.Value && pt.EffectiveDateTo >= osod.ApprovedDate.Value)?.DepositPercent ?? 0m)
                    : 0m;
                decimal psPayment = 0m;
                if (unitActual > 0m && depositDutyEnd.HasValue)
                {
                    var onTimeDeposit = carPmts
                        .Where(x => string.IsNullOrWhiteSpace(x.Item1.GuaranteeNo)
                            && x.Item2.PaymentEndDate.HasValue && x.Item2.PaymentEndDate.Value.Date <= depositDutyEnd.Value.Date)
                        .Sum(x => x.Item1.Amount ?? 0m);
                    psPayment = Math.Round(onTimeDeposit * 100m / unitActual, 2);
                }

                detailItems.Add(new PenaltyDetailRow(
                    ++dIdx, cKey, oso.DealerCode, oso.SoCode, car.VIN, car.ModelCode ?? "", car.SpecCode ?? "",
                    depositDutyEnd?.ToString("yyyy-MM-dd"), grtEnd?.ToString("yyyy-MM-dd"),
                    dateOpen?.ToString("yyyy-MM-dd"), pmgdDateEnd?.ToString("yyyy-MM-dd"),
                    cmp1Date?.ToString("yyyy-MM-dd"), cmp60Date?.ToString("yyyy-MM-dd"),
                    dutyCompletedDate?.ToString("yyyy-MM-dd"), car.CarCancelDate?.ToString("yyyy-MM-dd"),
                    delayCoc, delayOpenGrm, delayPmtGrm, delay60, delay40,
                    totalPs, psPayment, Math.Max(0m, totalPs - psPayment),
                    unitActual, car.FlagEarlyCancel ?? "0"));
            }

            var totalDaysPenalty = maxCoc + maxOpenGrm + maxPmtGrm + max60 + max40;
            var amtPenalty = Math.Round(totalDaysPenalty * ((penaltyPct / 100m) / 360m) * totalActualPrice, 2, MidpointRounding.AwayFromZero);
            totalPenalty += amtPenalty;

            var dlName = dealerMap.TryGetValue(oso.DealerCode.Trim(), out var dl) ? dl.DealerName : oso.DealerCode;
            masterItems.Add(new PenaltyMasterRow(
                ++mIdx, oso.DealerCode, dlName, oso.SoCode, appr2.Value.ToString("yyyy-MM-dd"),
                osodMinAppr == DateTime.MinValue ? appr2.Value.ToString("yyyy-MM-dd") : osodMinAppr.ToString("yyyy-MM-dd"),
                totalReqQty, totalApprQty, Math.Round(totalInitPrice, 2), Math.Round(totalActualPrice, 2),
                maxCoc, maxOpenGrm, maxPmtGrm, max60, max40, max100, totalDaysPenalty,
                penaltyPct, amtPenalty, oso.PenalizeActual, earlyCancel));
        }

        var srcMethod = isWh
            ? "Rpt_PenaltyPmtDelay_WH_New20210521 (BizHTC.zTemp.cs:21050)"
            : "Rpt_PenaltyPmtDelay_New20210521 (BizHTC.zTemp.cs:20909)";
        return (null, new PenaltyResponse(srcMethod, isWh, masterItems.Count, Math.Round(totalPenalty, 2), masterItems, detailItems));
    }

    private sealed record RevenueByDealerRow(
        int Index, string DealerCode, string DealerName, string CompanyName,
        decimal TongDoanhThu_01, decimal TongDoanhThu_02, decimal TongDoanhThu_03, decimal TongDoanhThu_04,
        decimal TongDoanhThu_05, decimal TongDoanhThu_06, decimal TongDoanhThu_07, decimal TongDoanhThu_08,
        decimal TongDoanhThu_09, decimal TongDoanhThu_10, decimal TongDoanhThu_11, decimal TongDoanhThu_12, decimal TongDoanhThu,
        int SoLuong_01, int SoLuong_02, int SoLuong_03, int SoLuong_04,
        int SoLuong_05, int SoLuong_06, int SoLuong_07, int SoLuong_08,
        int SoLuong_09, int SoLuong_10, int SoLuong_11, int SoLuong_12, int SoLuong);

    private sealed record RevenueBySpecRow(
        int Index, string ModelCode, string ActualSpec, string SpecDescription, string AssemblyStatus,
        decimal TongDoanhThu_01, decimal TongDoanhThu_02, decimal TongDoanhThu_03, decimal TongDoanhThu_04,
        decimal TongDoanhThu_05, decimal TongDoanhThu_06, decimal TongDoanhThu_07, decimal TongDoanhThu_08,
        decimal TongDoanhThu_09, decimal TongDoanhThu_10, decimal TongDoanhThu_11, decimal TongDoanhThu_12, decimal TongDoanhThu,
        int SoLuong_01, int SoLuong_02, int SoLuong_03, int SoLuong_04,
        int SoLuong_05, int SoLuong_06, int SoLuong_07, int SoLuong_08,
        int SoLuong_09, int SoLuong_10, int SoLuong_11, int SoLuong_12, int SoLuong);

    private sealed record RevenueHtcResponse(
        string SourceMethod, string TypeReport, bool CheckWH, int Year,
        decimal GrandTotalRevenue, int GrandTotalQty,
        List<RevenueByDealerRow> DealerItems, List<RevenueBySpecRow> SpecItems);

    private static async Task<(IResult? err, RevenueHtcResponse? data)> ExecuteRevenueHtcInvoiceAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string typeReport, int? year, DateTime? fromDate, DateTime? toDate,
        bool isWh, string? userDealerCode)
    {
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        if (!isHtc)
            return (GuardHtcOnly(effUserDealer, "ErrHTC"), null);

        DateTime dtFrom, dtTo;
        int effYear;
        if (fromDate.HasValue || toDate.HasValue)
        {
            if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
                return (Results.BadRequest(new { error = "ErrHTC.RptStatistic_DealerStock_21_InvalidInput", message = "Từ ngày không được lớn hơn đến ngày!" }), null);
            dtFrom = (fromDate ?? new DateTime((toDate ?? DateTime.Today).Year, 1, 1)).Date;
            dtTo = (toDate ?? new DateTime(dtFrom.Year, 12, 31)).Date.AddDays(1).AddTicks(-1);
            effYear = dtFrom.Year;
        }
        else
        {
            effYear = year ?? DateTime.Now.Year;
            if (effYear < 2000 || effYear > DateTime.Now.Year)
                return (Results.BadRequest(new { error = "ErrHTC.Rpt_Revenue_HTCInvoice", message = "Năm không hợp lệ!" }), null);
            dtFrom = new DateTime(effYear, 1, 1);
            dtTo = new DateTime(effYear, 12, 31, 23, 59, 59);
        }

        var invoices = await db.VatHtcInvoices.Where(v => v.OrgId == t.OrgId && v.VatHTCStatus == "F").AsNoTracking().ToListAsync();
        var details = await db.VatHtcInvoiceDetails.Where(d => d.OrgId == t.OrgId && d.HTCStatusDetail == "F").ToListAsync();
        var vins = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId).ToListAsync();
        var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync();

        var invByCode = invoices.GroupBy(v => v.HTCInvoiceCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var vinMap = vins.Where(v => !string.IsNullOrWhiteSpace(v.VIN))
            .GroupBy(v => v.VIN.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var dealerMap = dealers.GroupBy(d => d.DealerCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var specMap = specs.GroupBy(s => s.SpecCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var dealerBuckets = new Dictionary<string, (Dealer? dl, decimal[] dt, int[] sl)>(StringComparer.OrdinalIgnoreCase);
        var specBuckets = new Dictionary<(string model, string spec, string desc, string asm), (decimal[] dt, int[] sl)>();

        decimal grandRev = 0m;
        int grandQty = 0;

        foreach (var dtl in details)
        {
            if (!invByCode.TryGetValue(dtl.HTCInvoiceCode.Trim(), out var hdr)) continue;
            if (!hdr.HTCInvoiceDate.HasValue || hdr.HTCInvoiceDate.Value < dtFrom || hdr.HTCInvoiceDate.Value > dtTo) continue;

            var dlCode = Clean(hdr.DealerCode) ?? "";
            if (!isHtc && effUserDealer is not null && !string.Equals(dlCode, effUserDealer, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!vinMap.TryGetValue(dtl.VIN.Trim(), out var cv)) continue;

            var vat = dtl.HTCVAT ?? 0m;
            var unitPrc = dtl.HTCUnitPrice ?? 0m;
            var donGia = Math.Round(unitPrc / ((vat / 100m) + 1m), 0, MidpointRounding.AwayFromZero);
            if (string.Equals(hdr.InvoiceAdjType, "ADJDESCREASE", StringComparison.OrdinalIgnoreCase))
                donGia = -donGia;

            var soLuong = (hdr.SourceInvoiceCode is "INVOICEREPLACE" or "INVOICEROOT") ? 1 : 0;
            var monthIdx = hdr.HTCInvoiceDate.Value.Month - 1;
            grandRev += donGia;
            grandQty += soLuong;

            if (typeReport == "0")
            {
                dealerMap.TryGetValue(dlCode, out var dlObj);
                if (!dealerBuckets.TryGetValue(dlCode, out var cur))
                    cur = dealerBuckets[dlCode] = (dlObj, new decimal[12], new int[12]);
                cur.dt[monthIdx] += donGia;
                cur.sl[monthIdx] += soLuong;
            }
            else
            {
                var actualSpec = Clean(cv.ActualSpec) ?? Clean(dtl.ActualSpec) ?? Clean(cv.SpecCode) ?? "";
                var modelCode = Clean(cv.ModelCode) ?? "";
                specMap.TryGetValue(actualSpec, out var spObj);
                var spDesc = spObj?.SpecDesc ?? actualSpec;
                var asm = spObj?.AssemblyStatus ?? "";
                var k = (modelCode.ToUpperInvariant(), actualSpec.ToUpperInvariant(), spDesc, asm);
                if (!specBuckets.TryGetValue(k, out var cur))
                    cur = specBuckets[k] = (new decimal[12], new int[12]);
                cur.dt[monthIdx] += donGia;
                cur.sl[monthIdx] += soLuong;
            }
        }

        var dealerItems = new List<RevenueByDealerRow>();
        var specItems = new List<RevenueBySpecRow>();
        int idx = 0;

        if (typeReport == "0")
        {
            foreach (var kv in dealerBuckets.OrderBy(x => x.Key))
            {
                var dtArr = kv.Value.dt;
                var slArr = kv.Value.sl;
                dealerItems.Add(new RevenueByDealerRow(
                    ++idx, kv.Key, kv.Value.dl?.DealerName ?? kv.Key, kv.Value.dl?.CompanyName ?? "",
                    dtArr[0], dtArr[1], dtArr[2], dtArr[3], dtArr[4], dtArr[5], dtArr[6], dtArr[7], dtArr[8], dtArr[9], dtArr[10], dtArr[11], dtArr.Sum(),
                    slArr[0], slArr[1], slArr[2], slArr[3], slArr[4], slArr[5], slArr[6], slArr[7], slArr[8], slArr[9], slArr[10], slArr[11], slArr.Sum()));
            }
        }
        else
        {
            foreach (var kv in specBuckets.OrderBy(x => x.Key.model).ThenBy(x => x.Key.spec))
            {
                var dtArr = kv.Value.dt;
                var slArr = kv.Value.sl;
                specItems.Add(new RevenueBySpecRow(
                    ++idx, kv.Key.model, kv.Key.spec, kv.Key.desc, kv.Key.asm,
                    dtArr[0], dtArr[1], dtArr[2], dtArr[3], dtArr[4], dtArr[5], dtArr[6], dtArr[7], dtArr[8], dtArr[9], dtArr[10], dtArr[11], dtArr.Sum(),
                    slArr[0], slArr[1], slArr[2], slArr[3], slArr[4], slArr[5], slArr[6], slArr[7], slArr[8], slArr[9], slArr[10], slArr[11], slArr.Sum()));
            }
        }

        var srcMethod = isWh
            ? "Rpt_Revenue_HTCInvoice_WH_New20191014 (BizHTC.HDDTIntergration.cs:23779)"
            : "Rpt_Revenue_HTCInvoice_New20191014 (BizHTC.HDDTIntergration.cs:23648)";
        return (null, new RevenueHtcResponse(srcMethod, typeReport, isWh, effYear, grandRev, grandQty, dealerItems, specItems));
    }

    private sealed record PivotRetailContractDetailRow(
        int Index, string AreaCodeDealer, string AreaNameDealer, string HTCStaffInCharge,
        string DCDealerCode, string DealerName, string DlrContractNo,
        string ModelCode, string SpecCode, string SpecDescription, string ColorCode,
        string ColorExtCode, string ColorExtName, string ColorExtNameVN,
        int TondauChuaGiao, int PhatSinhTrongKy, int GiaoXeTrongKy, int SoLuongHuy, int SoLuongHuyRC, int SoLuongHuyPS, int TonCuoiChuaGiao,
        string SMName, string DDLCFullName, string DDLCAddress, string BankCode, string BankName,
        string SalesTypeNameVN, string MPProvinceName, string MDTDistrictName, decimal UnitPrice, string CreatedDate);

    private sealed record PivotRetailContractResponse(
        string SourceMethod, bool CheckWH, int OriginYear, int Count,
        int TotalFirst, int TotalNew, int TotalDelivered, int TotalCancelled, int TotalEnd,
        List<PivotRetailContractDetailRow> DetailItems);

    private static async Task<(IResult? err, PivotRetailContractResponse? data)> ExecutePivotRetailContractAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        int? originYear, DateTime? createdDateFrom, DateTime? createdDateTo,
        string? dealerCode, string? areaCode, bool isWh, string? userDealerCode)
    {
        if (!createdDateFrom.HasValue)
            return (Results.BadRequest(new { error = "ErrHTC.RptPivot_DlrContractGet_InvalidInputCreateDate", message = "Chưa chọn ngày tạo hợp đồng từ!" }), null);
        var dtCreateFrom = createdDateFrom.Value.Date;
        var dtCreateTo = (createdDateTo ?? DateTime.Today).Date.AddDays(1).AddTicks(-1);
        if (dtCreateFrom > dtCreateTo)
            return (Results.BadRequest(new { error = "ErrHTC.RptPivot_DlrContractGet_InvalidInputCreateDate", message = "Chọn ngày tạo không hợp lệ!" }), null);

        if (!originYear.HasValue || originYear.Value < 2000 || originYear.Value > 2050)
            return (Results.BadRequest(new { error = "ErrHTC.RptPivot_DlrContractGet_InvalidInputBeginDate", message = "Năm gốc không hợp lệ!" }), null);
        var dtBegin = new DateTime(originYear.Value, 1, 1);
        if (dtBegin > dtCreateFrom)
            return (Results.BadRequest(new { error = "ErrHTC.RptPivot_DlrContractGet_BeginDateAfterCreateDateFrom", message = "Năm gốc không được lớn hơn ngày bắt đầu tìm kiếm!" }), null);

        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (string.Equals(reqDealer, "All", StringComparison.OrdinalIgnoreCase)) reqDealer = null;
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
        var reqArea = Clean(areaCode);
        if (string.Equals(reqArea, "All", StringComparison.OrdinalIgnoreCase)) reqArea = null;

        var dealerAreaMap = await LoadDealerAreaMapAsync(db, t.OrgId);
        var contracts = await db.DlrContracts.Where(c => c.OrgId == t.OrgId && (c.Status == "A" || c.Status == "F") && c.DealerCodeBuyer == null).AsNoTracking().ToListAsync();
        var contractDtls = await db.DlrContractDetails.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId && d.DealerCodeBuyer == null && d.DlrContractNo != null).ToListAsync();
        var dealDtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var cancelHdrs = await db.DlrContractCancels.Where(c => c.OrgId == t.OrgId && c.ContractCancelStatus == "A").ToListAsync();
        var cancelDtls = await db.DlrContractCancelDtls.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var cancelCars = await db.DlrContractCancelCars.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync();
        var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var customers = await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var banks = await db.MstBanks.Where(b => b.OrgId == t.OrgId).ToListAsync();
        var salesTypes = await db.MstDealerSalesTypes.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var dlSalesMen = await db.DlSalesMen.Where(s => s.OrgId == t.OrgId).ToListAsync();
        var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).ToListAsync();
        var districts = await db.MstDistricts.Where(d => d.OrgId == t.OrgId).ToListAsync();

        var ctrByNo = contracts.GroupBy(c => c.DlrContractNo.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var ctrById = contracts.ToDictionary(c => c.Id);
        var dealById = deals.ToDictionary(d => d.Id);
        var carByCarId = cars.Where(c => !string.IsNullOrWhiteSpace(c.CarId)).GroupBy(c => c.CarId!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var specMap = specs.GroupBy(s => s.SpecCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var colorMap = colors.GroupBy(c => $"{c.ModelCode.Trim()}|{c.ColorCode.Trim()}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var cusMap = customers.GroupBy(c => c.CustomerCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var bankMap = banks.GroupBy(b => b.BankCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var stMap = salesTypes.GroupBy(s => s.SalesType.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var smMap = dlSalesMen.GroupBy(s => s.SMCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var provMap = provinces.GroupBy(p => p.ProvinceCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var distMap = districts.GroupBy(d => $"{d.ProvinceCode.Trim()}|{d.DistrictCode.Trim()}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var cancelByNo = cancelHdrs.GroupBy(c => c.ContractCNo.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        // Giao xe theo (ctrNo, m, s, c)
        var dlvBefore = new Dictionary<(string ctrNo, string m, string s, string c), int>();
        var dlvInPeriod = new Dictionary<(string ctrNo, string m, string s, string c), int>();
        foreach (var dd in dealDtls)
        {
            if (dd.DeliveryStatus != "A" || !dd.DeliveryDate.HasValue) continue;
            if (!dealById.TryGetValue(dd.DealId, out var deal) || string.IsNullOrWhiteSpace(deal.DlrContractNo)) continue;
            if (!ctrByNo.TryGetValue(deal.DlrContractNo.Trim(), out var ctr)) continue;
            var apprDt = ctr.ApproveDTime ?? ctr.ApprovedDate ?? ctr.CreatedDate;
            if (apprDt < dtBegin || deal.CreatedDate < dtBegin) continue;
            if (!carByCarId.TryGetValue(dd.CarId.Trim(), out var car)) continue;

            var k = (ctr.DlrContractNo.Trim().ToUpperInvariant(),
                (Clean(car.ModelCode) ?? "").ToUpperInvariant(),
                (Clean(car.ActualSpec) ?? Clean(car.SpecCode) ?? "").ToUpperInvariant(),
                (Clean(car.ColorCode) ?? "").ToUpperInvariant());
            if (dd.DeliveryDate.Value < dtCreateFrom)
                dlvBefore[k] = dlvBefore.GetValueOrDefault(k) + 1;
            else if (dd.DeliveryDate.Value <= dtCreateTo)
                dlvInPeriod[k] = dlvInPeriod.GetValueOrDefault(k) + 1;
        }

        var cancelBefore = new Dictionary<(string ctrNo, string m, string s, string c), int>();
        var cancelInPeriod = new Dictionary<(string ctrNo, string m, string s, string c), int>();
        var cancelPsInPeriod = new Dictionary<(string ctrNo, string m, string s, string c), int>();
        var cancelRcInPeriod = new Dictionary<(string ctrNo, string m, string s, string c), int>();

        var psFilteredContracts = new HashSet<(string ctrNo, string m, string s, string c)>();

        foreach (var cd in cancelDtls)
        {
            if (!cancelByNo.TryGetValue(cd.ContractCNo.Trim(), out var ch)) continue;
            if (string.IsNullOrWhiteSpace(cd.DlrContractNo)) continue;
            var k = (cd.DlrContractNo.Trim().ToUpperInvariant(),
                (Clean(cd.ModelCode) ?? "").ToUpperInvariant(),
                (Clean(cd.SpecCode) ?? "").ToUpperInvariant(),
                (Clean(cd.ColorCode) ?? "").ToUpperInvariant());
            var q = (int)(cd.Qty ?? 0m);
            if (ch.CreatedDate >= dtBegin)
            {
                if (ch.CreatedDate < dtCreateFrom)
                    cancelBefore[k] = cancelBefore.GetValueOrDefault(k) + q;
                else if (ch.CreatedDate <= dtCreateTo)
                    cancelInPeriod[k] = cancelInPeriod.GetValueOrDefault(k) + q;
            }
            if (ctrByNo.TryGetValue(cd.DlrContractNo.Trim(), out var ctr))
            {
                var apprDt = ctr.ApproveDTime ?? ctr.ApprovedDate ?? ctr.CreatedDate;
                if (apprDt >= dtCreateFrom && apprDt <= dtCreateTo)
                {
                    cancelPsInPeriod[k] = cancelPsInPeriod.GetValueOrDefault(k) + q;
                    psFilteredContracts.Add(k);
                }
            }
        }

        foreach (var cc in cancelCars)
        {
            if (!string.Equals(Clean(cc.CtrCType), "RC1", StringComparison.OrdinalIgnoreCase)) continue;
            if (!cancelByNo.TryGetValue(cc.ContractCNo.Trim(), out _)) continue;
            if (string.IsNullOrWhiteSpace(cc.DlrContractNo)) continue;
            var k = (cc.DlrContractNo.Trim().ToUpperInvariant(),
                (Clean(cc.ModelCode) ?? "").ToUpperInvariant(),
                (Clean(cc.SpecCode) ?? "").ToUpperInvariant(),
                (Clean(cc.ColorCode) ?? "").ToUpperInvariant());
            if (!psFilteredContracts.Contains(k)) continue;
            cancelRcInPeriod[k] = cancelRcInPeriod.GetValueOrDefault(k) + 1;
        }

        var detailItems = new List<PivotRetailContractDetailRow>();
        int idx = 0, totFirst = 0, totNew = 0, totDlv = 0, totCancel = 0, totEnd = 0;

        var groupedLines = contractDtls
            .Select(d =>
            {
                var hdr = !string.IsNullOrWhiteSpace(d.DlrContractNo) && ctrByNo.TryGetValue(d.DlrContractNo.Trim(), out var h1)
                    ? h1
                    : (ctrById.TryGetValue(d.ContractId, out var h2) ? h2 : null);
                return (dtl: d, hdr);
            })
            .Where(x => x.hdr is not null)
            .GroupBy(x => (
                ctrNo: x.hdr!.DlrContractNo.Trim().ToUpperInvariant(),
                m: (Clean(x.dtl.ModelCode) ?? "").ToUpperInvariant(),
                s: (Clean(x.dtl.SpecCode) ?? "").ToUpperInvariant(),
                c: (Clean(x.dtl.ColorCode) ?? "").ToUpperInvariant()), x => x);

        foreach (var g in groupedLines.OrderBy(x => x.Key.ctrNo).ThenBy(x => x.Key.m))
        {
            var first = g.First();
            var hdr = first.hdr!;
            if (!dealerAreaMap.TryGetValue(hdr.DealerCode.Trim(), out var dlInfo)) continue;
            if (effDealer is not null && !string.Equals(dlInfo.dealer.DealerCode, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            if (reqArea is not null && !string.Equals(dlInfo.areaCode, reqArea, StringComparison.OrdinalIgnoreCase)) continue;

            var apprDt = hdr.ApproveDTime ?? hdr.ApprovedDate ?? hdr.CreatedDate;
            if (apprDt < dtBegin) continue;

            var qty = g.Sum(x => x.dtl.Qty);
            var k = g.Key;

            var tonDauKy = (apprDt >= dtBegin && apprDt < dtCreateFrom) ? qty : 0;
            var huyDauKy = cancelBefore.GetValueOrDefault(k);
            var gxDauKy = dlvBefore.GetValueOrDefault(k);
            var tonDauChuaGiao = tonDauKy > 0 ? Math.Max(0, tonDauKy - huyDauKy - gxDauKy) : 0;

            var phatSinh = (apprDt >= dtCreateFrom && apprDt <= dtCreateTo) ? qty : 0;
            var giaoTrongKy = dlvInPeriod.GetValueOrDefault(k);
            var slHuy = cancelInPeriod.GetValueOrDefault(k);
            var slHuyRc = cancelRcInPeriod.GetValueOrDefault(k);
            var slHuyPs = cancelPsInPeriod.GetValueOrDefault(k);
            var tonCuoi = tonDauChuaGiao + phatSinh - giaoTrongKy - slHuy;

            if (tonDauChuaGiao == 0 && phatSinh == 0 && giaoTrongKy == 0 && slHuy == 0) continue;

            totFirst += tonDauChuaGiao;
            totNew += phatSinh;
            totDlv += giaoTrongKy;
            totCancel += slHuy;
            totEnd += tonCuoi;

            specMap.TryGetValue(k.s, out var sp);
            colorMap.TryGetValue($"{k.m}|{k.c}", out var col);
            cusMap.TryGetValue(hdr.CustomerCode.Trim(), out var cus);
            var bankName = !string.IsNullOrWhiteSpace(hdr.BankCode) && bankMap.TryGetValue(hdr.BankCode.Trim(), out var mb) ? (mb.BankName ?? hdr.BankCode) : "";
            var stName = stMap.TryGetValue(hdr.SalesType.Trim(), out var st) ? (st.SalesTypeNameVN ?? hdr.SalesType) : hdr.SalesType;
            var smCode = Clean(hdr.SMCode) ?? Clean(hdr.SalesManCode) ?? "";
            var smName = smCode.Length > 0 && smMap.TryGetValue(smCode, out var sm) ? sm.SMName : smCode;
            var provCode = Clean(cus?.ProvinceCode) ?? "";
            var distCode = Clean(cus?.DistrictCode) ?? "";
            var provName = provCode.Length > 0 && provMap.TryGetValue(provCode, out var pr) ? pr.ProvinceName : "";
            var distName = (provCode.Length > 0 && distCode.Length > 0 && distMap.TryGetValue($"{provCode}|{distCode}", out var di)) ? (di.DistrictName ?? "") : "";

            detailItems.Add(new PivotRetailContractDetailRow(
                ++idx, dlInfo.areaCode, dlInfo.areaName, dlInfo.dealer.HTCStaffInCharge ?? "",
                dlInfo.dealer.DealerCode, dlInfo.dealer.DealerName, hdr.DlrContractNo,
                k.m, k.s, sp?.SpecDesc ?? k.s, k.c,
                col?.ColorExtCode ?? k.c, col?.ColorExtName ?? "", col?.ColorExtNameVN ?? "",
                tonDauChuaGiao, phatSinh, giaoTrongKy, slHuy, slHuyRc, slHuyPs, tonCuoi,
                smName, cus?.FullName ?? hdr.CustomerName, cus?.Address ?? "", hdr.BankCode ?? "", bankName,
                stName, provName, distName, first.dtl.UnitPrice ?? first.dtl.Price, apprDt.ToString("yyyy-MM-dd")));
        }

        var srcMethod = isWh
            ? "Rpt_DlrContractGet_WH_New20190619 (BizHTC.Contract.cs:10732)"
            : "Rpt_DlrContractGet_New20190619 (BizHTC.Contract.cs:10584)";
        return (null, new PivotRetailContractResponse(srcMethod, isWh, originYear.Value, detailItems.Count,
            totFirst, totNew, totDlv, totCancel, totEnd, detailItems));
    }

    private sealed record PivotRetailContractInstockRow(
        int Index, string AreaCodeDealer, string AreaNameDealer, string AreaCodeCus, string AreaNameCus, string HTCStaffInCharge,
        string DCDealerCode, string DealerName, string DlrContractNo, string DlrContractNoUser,
        string CustomerCode, string FullName, string Address, string ProvinceName, string DistrictName,
        string ModelCode, string SpecCode, string SpecDescription, string ColorCode, string ColorExtNameVN,
        string SMName, string SalesTypeNameVN, string BankCode, string BankName,
        string CreatedDate, string? DlvExpectedDate, int RangeDate, string RdInstock,
        decimal UnitPrice, decimal TotalPrice, int TonCuoiChuaGiao);

    private sealed record PivotRetailContractInstockResponse(
        string SourceMethod, bool CheckWH, int OriginYear, int Count, int TotalInstockQty,
        List<PivotRetailContractInstockRow> Items);

    private static async Task<(IResult? err, PivotRetailContractInstockResponse? data)> ExecutePivotRetailContractInstockAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        int? originYear, string? dealerCode, string? areaCode, bool isWh, string? userDealerCode)
    {
        if (!originYear.HasValue || originYear.Value < 2000 || originYear.Value > 2050)
            return (Results.BadRequest(new { error = "ErrHTC.RptPivot_DlrContractGet_InvalidInputBeginDate", message = "Năm gốc không hợp lệ!" }), null);
        var dtBegin = new DateTime(originYear.Value, 1, 1);

        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (string.Equals(reqDealer, "All", StringComparison.OrdinalIgnoreCase)) reqDealer = null;
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;
        var reqArea = Clean(areaCode);
        if (string.Equals(reqArea, "All", StringComparison.OrdinalIgnoreCase)) reqArea = null;

        var dealerAreaMap = await LoadDealerAreaMapAsync(db, t.OrgId);
        var contracts = await db.DlrContracts.Where(c => c.OrgId == t.OrgId && c.Status == "A" && c.DealerCodeBuyer == null).AsNoTracking().ToListAsync();
        var contractDtls = await db.DlrContractDetails.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId && d.DealerCodeBuyer == null && d.DlrContractNo != null).ToListAsync();
        var dealDtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var cancelHdrs = await db.DlrContractCancels.Where(c => c.OrgId == t.OrgId && c.ContractCancelStatus == "A").ToListAsync();
        var cancelDtls = await db.DlrContractCancelDtls.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync();
        var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var customers = await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var banks = await db.MstBanks.Where(b => b.OrgId == t.OrgId).ToListAsync();
        var salesTypes = await db.MstDealerSalesTypes.Where(s => s.OrgId == t.OrgId).ToListAsync();
        var dlSalesMen = await db.DlSalesMen.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).ToListAsync();
        var districts = await db.MstDistricts.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var areas = await db.Areas.Where(a => a.OrgId == t.OrgId).ToListAsync();

        var ctrByNo = contracts.GroupBy(c => c.DlrContractNo.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var ctrById = contracts.ToDictionary(c => c.Id);
        var dealById = deals.ToDictionary(d => d.Id);
        var carByCarId = cars.Where(c => !string.IsNullOrWhiteSpace(c.CarId)).GroupBy(c => c.CarId!.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var specMap = specs.GroupBy(s => s.SpecCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var colorMap = colors.GroupBy(c => $"{c.ModelCode.Trim()}|{c.ColorCode.Trim()}", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var cusMap = customers.GroupBy(c => c.CustomerCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var bankMap = banks.GroupBy(b => b.BankCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var stMap = salesTypes.GroupBy(s => s.SalesType.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var smMap = dlSalesMen.GroupBy(s => s.SMCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var provMap = provinces.GroupBy(p => p.ProvinceCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var distMap = districts.GroupBy(d => $"{d.ProvinceCode.Trim()}|{d.DistrictCode.Trim()}", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var areaMap = areas.GroupBy(a => a.AreaCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var cancelByNo = cancelHdrs.GroupBy(c => c.ContractCNo.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var dlvCount = new Dictionary<(string ctrNo, string m, string s, string c), int>();
        foreach (var dd in dealDtls)
        {
            if (dd.DeliveryStatus != "A" || !dd.DeliveryDate.HasValue) continue;
            if (!dealById.TryGetValue(dd.DealId, out var deal) || string.IsNullOrWhiteSpace(deal.DlrContractNo)) continue;
            if (!carByCarId.TryGetValue(dd.CarId.Trim(), out var car)) continue;
            var k = (deal.DlrContractNo.Trim().ToUpperInvariant(),
                (Clean(car.ModelCode) ?? "").ToUpperInvariant(),
                (Clean(car.ActualSpec) ?? Clean(car.SpecCode) ?? "").ToUpperInvariant(),
                (Clean(car.ColorCode) ?? "").ToUpperInvariant());
            dlvCount[k] = dlvCount.GetValueOrDefault(k) + 1;
        }

        var cancelCount = new Dictionary<(string ctrNo, string m, string s, string c), int>();
        foreach (var cd in cancelDtls)
        {
            if (!cancelByNo.TryGetValue(cd.ContractCNo.Trim(), out var ch) || ch.CreatedDate < dtBegin || string.IsNullOrWhiteSpace(cd.DlrContractNo)) continue;
            var k = (cd.DlrContractNo.Trim().ToUpperInvariant(),
                (Clean(cd.ModelCode) ?? "").ToUpperInvariant(),
                (Clean(cd.SpecCode) ?? "").ToUpperInvariant(),
                (Clean(cd.ColorCode) ?? "").ToUpperInvariant());
            cancelCount[k] = cancelCount.GetValueOrDefault(k) + (int)(cd.Qty ?? 0m);
        }

        var today = DateTime.Today;
        var items = new List<PivotRetailContractInstockRow>();
        int idx = 0, totalQty = 0;

        var groupedLines = contractDtls
            .Select(d =>
            {
                var hdr = !string.IsNullOrWhiteSpace(d.DlrContractNo) && ctrByNo.TryGetValue(d.DlrContractNo.Trim(), out var h1)
                    ? h1
                    : (ctrById.TryGetValue(d.ContractId, out var h2) ? h2 : null);
                return (dtl: d, hdr);
            })
            .Where(x => x.hdr is not null)
            .GroupBy(x => (
                ctrNo: x.hdr!.DlrContractNo.Trim().ToUpperInvariant(),
                m: (Clean(x.dtl.ModelCode) ?? "").ToUpperInvariant(),
                s: (Clean(x.dtl.SpecCode) ?? "").ToUpperInvariant(),
                c: (Clean(x.dtl.ColorCode) ?? "").ToUpperInvariant()), x => x);

        foreach (var g in groupedLines.OrderBy(x => x.Key.ctrNo).ThenBy(x => x.Key.m))
        {
            var first = g.First();
            var hdr = first.hdr!;
            if (hdr.CreatedDate < dtBegin) continue;
            if (!dealerAreaMap.TryGetValue(hdr.DealerCode.Trim(), out var dlInfo)) continue;
            if (effDealer is not null && !string.Equals(dlInfo.dealer.DealerCode, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            if (reqArea is not null && !string.Equals(dlInfo.areaCode, reqArea, StringComparison.OrdinalIgnoreCase)) continue;

            var qty = g.Sum(x => x.dtl.Qty);
            var remain = qty - dlvCount.GetValueOrDefault(g.Key) - cancelCount.GetValueOrDefault(g.Key);
            if (remain <= 0) continue;

            totalQty += remain;
            var rangeDate = Math.Max(0, (today - hdr.CreatedDate.Date).Days);
            var rdInstock = rangeDate switch
            {
                <= 14 => "0-14 Ngày",
                <= 30 => "15-30 Ngày",
                <= 60 => "31-60 Ngày",
                <= 90 => "61-90 Ngày",
                _ => ">90 Ngày"
            };

            specMap.TryGetValue(g.Key.s, out var sp);
            colorMap.TryGetValue($"{g.Key.m}|{g.Key.c}", out var col);
            cusMap.TryGetValue(hdr.CustomerCode.Trim(), out var cus);
            var bankCode = Clean(hdr.BankCode) ?? "";
            var bankName = bankCode.Length == 0 ? "Trả thẳng" : (bankMap.TryGetValue(bankCode, out var mb) ? (mb.BankName ?? bankCode) : bankCode);
            var stName = stMap.TryGetValue(hdr.SalesType.Trim(), out var st) ? (st.SalesTypeNameVN ?? hdr.SalesType) : hdr.SalesType;
            var smCode = Clean(hdr.SMCode) ?? Clean(hdr.SalesManCode) ?? "";
            var smName = smCode.Length > 0 && smMap.TryGetValue(smCode, out var sm) ? sm.SMName : smCode;
            var provCode = Clean(cus?.ProvinceCode) ?? "";
            var distCode = Clean(cus?.DistrictCode) ?? "";
            provMap.TryGetValue(provCode, out var pr);
            var areaCusCode = Clean(pr?.AreaCode) ?? "";
            var areaCusName = areaCusCode.Length > 0 && areaMap.TryGetValue(areaCusCode, out var ac) ? ac.AreaName : areaCusCode;
            var distName = (provCode.Length > 0 && distCode.Length > 0 && distMap.TryGetValue($"{provCode}|{distCode}", out var di)) ? (di.DistrictName ?? "") : "";
            var unitPrc = first.dtl.UnitPrice ?? first.dtl.Price;

            items.Add(new PivotRetailContractInstockRow(
                ++idx, dlInfo.areaCode, dlInfo.areaName, areaCusCode, areaCusName, dlInfo.dealer.HTCStaffInCharge ?? "",
                dlInfo.dealer.DealerCode, dlInfo.dealer.DealerName, hdr.DlrContractNo, hdr.DlrContractNoUser,
                hdr.CustomerCode, cus?.FullName ?? hdr.CustomerName, cus?.Address ?? "", pr?.ProvinceName ?? "", distName,
                g.Key.m, g.Key.s, sp?.SpecDesc ?? g.Key.s, g.Key.c, col?.ColorExtNameVN ?? "",
                smName, stName, bankCode, bankName,
                hdr.CreatedDate.ToString("yyyy-MM-dd"), first.dtl.DlvExpectedDate?.ToString("yyyy-MM-dd"),
                rangeDate, rdInstock, unitPrc, Math.Round(remain * unitPrc, 2), remain));
        }

        var srcMethod = isWh
            ? "Rpt_DlrContractInstock_WH_New20190722 (BizHTC.zTemp.cs:34887)"
            : "Rpt_DlrContractInstock_New201900722 (BizHTC.zTemp.cs:34746)";
        return (null, new PivotRetailContractInstockResponse(srcMethod, isWh, originYear.Value, items.Count, totalQty, items));
    }

    private sealed record SumUpCarStatusRow(
        int Index, string CarId, string VIN, string ModelCode, string SpecDescription, string ColorCode, string ColorVnCombined,
        string DealerCodeOwner, string DealerNameOwner, string DealerCodeSource, string NextDealerCodeOwner, string NextDealNo,
        string MyStatus, string StatusValue, string? CustomsClearanceDate,
        string? CocOnlyCompletedDate, string? Cmp1PaymentEndDateCbu30Ckd15, string? DutyCompletedDate, string? TotalCompletedDate,
        string AreaNameDealer, string AreaNameCus, string HTCStaffInCharge,
        string ProductionYear, string ProductionYearActual, string COYear, string SOCode, string? OSODApprovedDate,
        string SMCode, string SMName, string SMHyundaiCode, string SalesTypeNameVN, string? DDDDeliveryDate,
        decimal UnitPriceActual, decimal PriceNew, decimal RatePrice, string DistrictName, string ProvinceBuyerName,
        string OsHddtInvoiceCode, string OsHddtInvoiceLink);

    private sealed record SumUpCarStatusResponse(
        string SourceMethod, bool CheckWH, bool ForSale, int Count,
        Dictionary<string, int> StatusCounts, List<SumUpCarStatusRow> Items);

    private static async Task<(IResult? err, SumUpCarStatusResponse? data)> ExecuteSumUpCarStatusAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        DateTime? fromDate, DateTime? toDate, string? dealerCode, bool isWh, bool forSale, string? userDealerCode)
    {
        var errCode = forSale ? "ErrHTC.RptStatistic_DealerStock_ForSale" : "ErrHTC.RptStatistic_DealerStock_21";
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        if (!fromDate.HasValue)
            return (Results.BadRequest(new { error = "ErrHTC.RptStatistic_DealerStock_21_InvalidInput", message = "Hãy nhập ngày bắt đầu!" }), null);
        var dtFrom = fromDate.Value.Date;
        var dtTo = (toDate ?? DateTime.MaxValue.Date).Date;
        if (dtFrom > dtTo)
            return (Results.BadRequest(new { error = "ErrHTC.RptStatistic_DealerStock_21_InvalidInput", message = "Từ ngày không được lớn hơn đến ngày!" }), null);
        var dtToEnd = dtTo == DateTime.MaxValue.Date ? DateTime.MaxValue : dtTo.AddDays(1).AddTicks(-1);

        var dealerAreaMap = await LoadDealerAreaMapAsync(db, t.OrgId);
        var doHdrs = await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var doCars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F")).ToListAsync();
        var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var dealDtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync();
        var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var pmts = await db.PmtPayments.Where(p => p.OrgId == t.OrgId && p.PaymentStatus == "F").ToListAsync();
        var pmtDtls = await db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var grts = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId && (g.Status == "A" || g.Status == "F")).ToListAsync();
        var grtDtls = await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")).ToListAsync();
        var orders = await db.SalesOrders.Where(o => o.OrgId == t.OrgId).ToListAsync();
        var orderLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var ctrs = await db.DlrContracts.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var dlSalesMen = await db.DlSalesMen.Where(s => s.OrgId == t.OrgId).ToListAsync();
        var customers = await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).ToListAsync();
        var districts = await db.MstDistricts.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var areas = await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var salesTypes = await db.MstDealerSalesTypes.Where(s => s.OrgId == t.OrgId).ToListAsync();

        var doById = doHdrs.ToDictionary(d => d.Id);
        var dealById = deals.ToDictionary(d => d.Id);
        var carByCarId = cars.Where(c => !string.IsNullOrWhiteSpace(c.CarId)).GroupBy(c => c.CarId!.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var specMap = specs.GroupBy(s => s.SpecCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var colorMap = colors.GroupBy(c => $"{c.ModelCode.Trim()}|{c.ColorCode.Trim()}", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var pmtByNo = pmts.GroupBy(p => p.PaymentNo.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var grtById = grts.ToDictionary(g => g.Id);
        var soByCode = orders.GroupBy(o => o.SoCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var linesBySoId = orderLines.GroupBy(l => l.SalesOrderId).ToDictionary(g => g.Key, g => g.ToList());
        var ctrByNo = ctrs.GroupBy(c => c.DlrContractNo.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var smMap = dlSalesMen.GroupBy(s => s.SMCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var cusMap = customers.GroupBy(c => c.CustomerCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var provMap = provinces.GroupBy(p => p.ProvinceCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var distMap = districts.GroupBy(d => $"{d.ProvinceCode.Trim()}|{d.DistrictCode.Trim()}", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var areaMap = areas.GroupBy(a => a.AreaCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var stMap = salesTypes.GroupBy(s => s.SalesType.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var pmtDtlsByCar = pmtDtls
            .Where(d => !string.IsNullOrWhiteSpace(d.CarId) && pmtByNo.ContainsKey(d.PaymentNo.Trim()))
            .GroupBy(d => d.CarId!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(d => (d, pmtByNo[d.PaymentNo.Trim()])).ToList(), StringComparer.OrdinalIgnoreCase);
        var grtByCar = grtDtls.Where(d => !string.IsNullOrWhiteSpace(d.CarId)).GroupBy(d => d.CarId!.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        // #tbl_F1: CarId có DeliveryOutDate <= toDate và không phải đã bán lẻ trước fromDate
        var retailByCar = new Dictionary<string, DealerDealDetail>(StringComparer.OrdinalIgnoreCase);
        foreach (var dd in dealDtls)
        {
            if (string.IsNullOrWhiteSpace(dd.DealNoPrevious)) continue;
            if (forSale && dd.FlagCurrent != "1") continue;
            if (!dealById.TryGetValue(dd.DealId, out var dl) || !string.IsNullOrWhiteSpace(dl.DealerCodeBuyer)) continue;
            retailByCar[dd.CarId.Trim()] = dd;
        }

        var f1Cars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var doc in doCars)
        {
            if (!doc.DeliveryOutDate.HasValue || doc.DeliveryOutDate.Value > dtToEnd) continue;
            var cId = Clean(doc.CarId);
            if (cId is null) continue;
            if (retailByCar.TryGetValue(cId, out var rDtl) && rDtl.DeliveryDate.HasValue && rDtl.DeliveryDate.Value < dtFrom)
                continue;
            f1Cars.Add(cId);
        }

        var dtlByCar = dealDtls
            .Where(d => !string.IsNullOrWhiteSpace(d.CarId) && dealById.ContainsKey(d.DealId))
            .GroupBy(d => d.CarId.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(d => (dtl: d, deal: dealById[d.DealId])).ToList(), StringComparer.OrdinalIgnoreCase);

        var items = new List<SumUpCarStatusRow>();
        var statusCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int idx = 0;

        foreach (var cId in f1Cars.OrderBy(x => x))
        {
            if (!carByCarId.TryGetValue(cId, out var car)) continue;
            if (!dtlByCar.TryGetValue(cId, out var carDeals)) continue;

            foreach (var (dtl, deal) in carDeals)
            {
                var owner = Clean(deal.DealerCodeBuyer);
                if (owner is null) continue;
                if (effDealer is not null && !string.Equals(owner, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                if (!dealerAreaMap.TryGetValue(owner, out var ownerInfo)) continue;

                // Bán tiếp theo từ đại lý owner này
                var nextPair = carDeals.FirstOrDefault(x =>
                    !string.Equals(x.deal.DealNo, deal.DealNo, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(Clean(x.deal.DealerCode), owner, StringComparison.OrdinalIgnoreCase));

                var nextDlvDt = nextPair.dtl?.DeliveryDate;
                var mySttSell = (!nextDlvDt.HasValue || nextDlvDt.Value > dtToEnd)
                    ? "SELLINFUTURE"
                    : (nextDlvDt.Value < dtFrom ? "SELLINPAST" : "SELLINRANGE");
                var mySttStockIn = (!dtl.DeliveryDate.HasValue || dtl.DeliveryDate.Value > dtToEnd) ? "0" : "1";

                var myStatus = (mySttSell, Clean(nextPair.deal?.DealerCodeBuyer), deal.FlagInitDeal, mySttStockIn) switch
                {
                    ("SELLINRANGE", null, _, _) => "SELLCUSTOMER",
                    ("SELLINRANGE", not null, _, _) => "SELLDEALER",
                    ("SELLINFUTURE", _, "1", "1") => "INSTOCK",
                    ("SELLINFUTURE", _, "1", "0") => "ONWAY",
                    ("SELLINFUTURE", _, "0", "1") => "BUYDEALER",
                    _ => "UNKNOWN"
                };
                if (myStatus == "UNKNOWN") continue;

                var statusVie = myStatus switch
                {
                    "SELLCUSTOMER" => "Bán lẻ",
                    "SELLDEALER" => "Bán ngang",
                    "INSTOCK" => "Tại kho đại lý",
                    "ONWAY" => "Đang trên đường",
                    "BUYDEALER" => "Mua ngang",
                    _ => "Ngoại lệ"
                };
                statusCounts[myStatus] = statusCounts.GetValueOrDefault(myStatus) + 1;

                // Milestones
                var carPmts = pmtDtlsByCar.GetValueOrDefault(cId) ?? new List<(PmtPaymentDetail, PmtPayment)>();
                var depAmt = carPmts.Where(x => string.IsNullOrWhiteSpace(x.Item1.GuaranteeNo)).Sum(x => x.Item1.Amount ?? 0m);
                var depEndMax = carPmts.Where(x => string.IsNullOrWhiteSpace(x.Item1.GuaranteeNo) && x.Item2.PaymentEndDate.HasValue)
                    .Select(x => x.Item2.PaymentEndDate!.Value).DefaultIfEmpty().Max();
                var totAmt = carPmts.Sum(x => x.Item1.Amount ?? 0m);
                var totEndMax = carPmts.Where(x => x.Item2.PaymentEndDate.HasValue)
                    .Select(x => x.Item2.PaymentEndDate!.Value).DefaultIfEmpty().Max();
                var unitActual = car.UnitPriceActual ?? 0m;
                grtByCar.TryGetValue(cId, out var grtDtl);
                var grtHdr = grtDtl is not null ? grtById.GetValueOrDefault(grtDtl.GuaranteeId) : null;
                var grtVal = grtDtl?.GrtValue ?? 0m;

                DateTime? cocOnlyDt = (depAmt + grtVal >= unitActual && depEndMax != DateTime.MinValue) ? depEndMax : null;
                DateTime? totalCompDt = (unitActual > 0m && totAmt >= unitActual && totEndMax != DateTime.MinValue) ? totEndMax : null;
                DateTime? dutyCompDt = null;
                if (depAmt + grtVal >= unitActual)
                {
                    if (grtHdr?.DateOpen is null) dutyCompDt = depEndMax == DateTime.MinValue ? null : depEndMax;
                    else if (depEndMax == DateTime.MinValue) dutyCompDt = grtHdr.DateOpen;
                    else dutyCompDt = grtHdr.DateOpen < depEndMax ? depEndMax : grtHdr.DateOpen;
                }

                var spCode = Clean(car.ActualSpec) ?? Clean(car.SpecCode) ?? "";
                specMap.TryGetValue(spCode, out var sp);
                var asm = sp?.AssemblyStatus ?? "CKD";
                var minPct = asm == "CBU" ? 0.30m : 0.15m;
                decimal accum = 0m;
                DateTime? cmp1Dt = null;
                foreach (var pg in carPmts.Where(x => x.Item2.PaymentEndDate.HasValue).GroupBy(x => x.Item2.PaymentEndDate!.Value.Date).OrderBy(g => g.Key))
                {
                    accum += pg.Sum(x => x.Item1.Amount ?? 0m);
                    if (unitActual > 0m && accum >= minPct * unitActual) { cmp1Dt = pg.Key; break; }
                }

                colorMap.TryGetValue($"{Clean(car.ModelCode) ?? ""}|{Clean(car.ColorCode) ?? ""}", out var col);
                var colorVn = col is not null ? $"{col.ColorExtNameVN}/{col.ColorIntNameVN}" : (car.ColorCode ?? "");

                // ForSale fields
                var nextDeal = nextPair.deal;
                var ctrNo = Clean(nextDeal?.DlrContractNo) ?? Clean(deal.DlrContractNo);
                var ctr = ctrNo is not null ? ctrByNo.GetValueOrDefault(ctrNo) : null;
                var smCode = Clean(ctr?.SMCode) ?? Clean(ctr?.SalesManCode) ?? "";
                var smObj = smCode.Length > 0 ? smMap.GetValueOrDefault(smCode) : null;
                var buyerCus = !string.IsNullOrWhiteSpace(nextDeal?.CustomerCodeBuyer) ? cusMap.GetValueOrDefault(nextDeal.CustomerCodeBuyer.Trim()) : null;
                var buyerProv = !string.IsNullOrWhiteSpace(buyerCus?.ProvinceCode) ? provMap.GetValueOrDefault(buyerCus.ProvinceCode.Trim()) : null;
                var buyerArea = !string.IsNullOrWhiteSpace(buyerProv?.AreaCode) ? areaMap.GetValueOrDefault(buyerProv.AreaCode.Trim()) : null;
                var buyerDist = (!string.IsNullOrWhiteSpace(buyerCus?.ProvinceCode) && !string.IsNullOrWhiteSpace(buyerCus?.DistrictCode))
                    ? distMap.GetValueOrDefault($"{buyerCus.ProvinceCode.Trim()}|{buyerCus.DistrictCode.Trim()}") : null;
                var stObj = !string.IsNullOrWhiteSpace(nextDeal?.SalesType) ? stMap.GetValueOrDefault(nextDeal.SalesType.Trim()) : null;
                var soObj = !string.IsNullOrWhiteSpace(car.SOCode) ? soByCode.GetValueOrDefault(car.SOCode.Trim()) : null;
                var osod = soObj is not null && linesBySoId.TryGetValue(soObj.Id, out var sLines) ? sLines.FirstOrDefault() : null;
                var curRetailDtl = retailByCar.GetValueOrDefault(cId);
                var priceNew = curRetailDtl?.Price ?? 0m;
                var ratePrice = unitActual > 0m ? Math.Round(priceNew / unitActual, 2) : 0m;
                var prodYr = (!string.IsNullOrWhiteSpace(car.VINYear) && car.VINYear.Length >= 4) ? car.VINYear[..4] : "";
                var coYr = car.CODate.HasValue ? car.CODate.Value.ToString("yyyy") : "";

                items.Add(new SumUpCarStatusRow(
                    ++idx, cId, car.VIN, car.ModelCode ?? "", sp?.SpecDesc ?? spCode, car.ColorCode ?? "", colorVn,
                    owner, ownerInfo.dealer.DealerName, deal.DealerCode, nextDeal?.DealerCodeBuyer ?? "", nextDeal?.DealNo ?? "",
                    myStatus, statusVie, car.CustomsClearanceDate?.ToString("yyyy-MM-dd"),
                    cocOnlyDt?.ToString("yyyy-MM-dd"), cmp1Dt?.ToString("yyyy-MM-dd"), dutyCompDt?.ToString("yyyy-MM-dd"), totalCompDt?.ToString("yyyy-MM-dd"),
                    ownerInfo.areaName, buyerArea?.AreaName ?? "", ownerInfo.dealer.HTCStaffInCharge ?? "",
                    prodYr, car.ProductionYearActual ?? "", coYr, car.SOCode ?? "", osod?.ApprovedDate?.ToString("yyyy-MM-dd"),
                    smCode, smObj?.SMName ?? smCode, smObj?.SMHyundaiCode ?? "", stObj?.SalesTypeNameVN ?? "",
                    curRetailDtl?.DeliveryDate?.ToString("yyyy-MM-dd"), unitActual, priceNew, ratePrice,
                    buyerDist?.DistrictName ?? "", buyerProv?.ProvinceName ?? "",
                    curRetailDtl?.OS_HDDT_InvoiceCode ?? "", curRetailDtl?.OS_HDDT_InvoiceLink ?? ""));
            }
        }

        var srcMethod = forSale
            ? "RptStatistic_DealerStock_ForSale_New20230306 (BizHTC.zTemp.cs:40209)"
            : "RptStatistic_DealerStock_21_New20181115 (BizHTC.Report.cs:23806)";
        return (null, new SumUpCarStatusResponse(srcMethod, isWh, forSale, items.Count, statusCounts, items));
    }

    private sealed record TonkhoDetailRow(
        int Index, string VIN, string ModelCode, string ModelName, string ActualSpec, string SpecDescription,
        string ColorCode, string ColorExtNameVN, string StorageCodeCurrent, string LoaiThung, string FlagRepair,
        string ProductionYear, string COYear, int? MyDays, string RangeDate, decimal UnitPrice,
        string? ShippingDateStart, string? ShippingDateEnd, string? StoreDate, string? CQStartDate, string? CQEndDate);

    private sealed record TonkhoSummaryRow(
        int Index, string ModelCode, string ModelName, string ActualSpec, string SpecDescription,
        string ColorCode, string ColorName, string RangeDate, decimal TotalPrice, int Total);

    private sealed record TonkhoResponse(
        string SourceMethod, bool CheckWH, string AsOfDate, int Count, int TotalCars, decimal TotalPrice, string OfflineNote,
        List<TonkhoDetailRow> DetailItems, List<TonkhoSummaryRow> SummaryItems);

    private static async Task<(IResult? err, TonkhoResponse? data)> ExecutePivotTonkhoAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        DateTime? asOfDate, bool isWh, string? userDealerCode)
    {
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        if (!isHtc)
            return (GuardHtcOnly(effUserDealer, "ErrHTC"), null);

        var dtAsOf = (asOfDate ?? DateTime.Today).Date;
        var vins = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).ToListAsync();
        var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync();
        var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var prices = await db.CarPrices.Where(p => p.OrgId == t.OrgId && p.SoType == "P").ToListAsync();
        var packLists = await db.PackingLists.Where(p => p.OrgId == t.OrgId).ToListAsync();
        var pdiVins = await db.StoragePdiVins.Where(p => p.OrgId == t.OrgId && p.PDIStorageStatus == "P").AsNoTracking().ToListAsync();
        var htmvPdiDtls = await db.HtmvPdiDtls.Where(p => p.OrgId == t.OrgId && p.PDIStorageStatus == "P").ToListAsync();

        var modelMap = models.GroupBy(m => m.ModelCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var specMap = specs.GroupBy(s => s.SpecCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var colorMap = colors.GroupBy(c => $"{c.ModelCode.Trim()}|{c.ColorCode.Trim()}", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var plMap = packLists.GroupBy(p => p.PLNo.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        static string GetRangeDate(int? days) => days switch
        {
            null => "",
            >= 0 and <= 14 => "0-14",
            >= 15 and <= 30 => "15-30",
            >= 31 and <= 90 => "31-90",
            >= 91 and <= 180 => "91-180",
            >= 181 and <= 360 => "181-360",
            > 360 => "361-365000",
            _ => ""
        };

        decimal LookupPrice(string m, string s, string c) => prices
            .Where(p => string.Equals(p.ModelCode, m, StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.SpecCode, s, StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.ColorCode, c, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.EffectiveDate)
            .Select(p => p.Price)
            .FirstOrDefault();

        var detailItems = new List<TonkhoDetailRow>();
        var seenVins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int idx = 0;

        // 1. Car_VIN chưa map CarId (CarId is null && PackingListNo != null)
        foreach (var cv in vins.OrderBy(v => v.VIN))
        {
            if (!string.IsNullOrWhiteSpace(cv.CarId) || string.IsNullOrWhiteSpace(cv.PackingListNo)) continue;
            seenVins.Add(cv.VIN.Trim());
            var m = Clean(cv.ModelCode) ?? "";
            var s = Clean(cv.ActualSpec) ?? Clean(cv.SpecCode) ?? "";
            var c = Clean(cv.ColorCode) ?? "";
            var myDays = cv.CQStartDate.HasValue ? (int?)(dtAsOf - cv.CQStartDate.Value.Date).Days : null;
            var range = GetRangeDate(myDays);
            var price = LookupPrice(m, s, c);
            modelMap.TryGetValue(m, out var mod);
            specMap.TryGetValue(s, out var sp);
            colorMap.TryGetValue($"{m}|{c}", out var col);
            PackingList? pl = !string.IsNullOrWhiteSpace(cv.PackingListNo) ? plMap.GetValueOrDefault(cv.PackingListNo.Trim()) : null;

            detailItems.Add(new TonkhoDetailRow(
                ++idx, cv.VIN, m, mod?.ModelName ?? m, s, sp?.SpecDesc ?? s,
                c, col?.ColorExtNameVN ?? c, cv.StorageCodeCurrent ?? "", cv.LoaiThung ?? "", cv.FlagRepair ?? "0",
                cv.ProductionYearActual ?? cv.VINYear ?? "", cv.CODate?.ToString("yyyy") ?? "",
                myDays, range, price,
                pl?.ShippingDateStart.ToString("yyyy-MM-dd"), pl?.ShippingDateEnd?.ToString("yyyy-MM-dd"),
                cv.StoreDate?.ToString("yyyy-MM-dd"), cv.CQStartDate?.ToString("yyyy-MM-dd"), cv.CQEndDate?.ToString("yyyy-MM-dd")));
        }

        // 2. StoragePdiVins (PDI_VIN PDIStorageStatus='P' && ModelCode != 'HR-CKD')
        foreach (var pv in pdiVins.OrderBy(p => p.VIN))
        {
            if (string.Equals(Clean(pv.ModelCode), "HR-CKD", StringComparison.OrdinalIgnoreCase)) continue;
            if (!seenVins.Add(pv.VIN.Trim())) continue;
            var m = Clean(pv.ModelCode) ?? "";
            var s = Clean(pv.SpecCode) ?? "";
            var c = Clean(pv.ColorCode) ?? "";
            var myDays = pv.FinishDTime.HasValue ? (int?)(dtAsOf - pv.FinishDTime.Value.Date).Days : null;
            var range = GetRangeDate(myDays);
            var price = LookupPrice(m, s, c);
            modelMap.TryGetValue(m, out var mod);
            specMap.TryGetValue(s, out var sp);
            colorMap.TryGetValue($"{m}|{c}", out var col);

            detailItems.Add(new TonkhoDetailRow(
                ++idx, pv.VIN, m, mod?.ModelName ?? m, s, sp?.SpecDesc ?? s,
                c, col?.ColorExtNameVN ?? c, "PDI", "", "0",
                pv.VINYear ?? "", "", myDays, range, price,
                null, null, null, null, pv.FinishDTime?.ToString("yyyy-MM-dd")));
        }

        // 3. HtmvPdiDtls offline fallback cho WSNM.MMS_Mnf_VIN_GetBeforePDI ("Xe sau KTCL")
        foreach (var hp in htmvPdiDtls.OrderBy(p => p.VIN))
        {
            if (!seenVins.Add(hp.VIN.Trim())) continue;
            var m = Clean(hp.ModelCode) ?? "";
            var s = Clean(hp.SpecCode) ?? "";
            var c = Clean(hp.ColorCode) ?? "";
            modelMap.TryGetValue(m, out var mod);
            specMap.TryGetValue(s, out var sp);
            colorMap.TryGetValue($"{m}|{c}", out var col);

            detailItems.Add(new TonkhoDetailRow(
                ++idx, hp.VIN, m, mod?.ModelName ?? m, s, sp?.SpecDesc ?? s,
                c, col?.ColorExtNameVN ?? c, "Xe sau KTCL", "", hp.FlagRepair ?? "0",
                hp.ProductionMonth ?? "", "", null, "", 0m,
                null, null, null, null, null));
        }

        var summaryItems = detailItems
            .GroupBy(x => (x.ModelCode, x.ModelName, x.ActualSpec, x.SpecDescription, x.ColorCode, x.ColorExtNameVN, x.RangeDate))
            .OrderBy(g => g.Key.ModelCode).ThenBy(g => g.Key.ActualSpec).ThenBy(g => g.Key.RangeDate)
            .Select((g, i) => new TonkhoSummaryRow(
                i + 1, g.Key.ModelCode, g.Key.ModelName, g.Key.ActualSpec, g.Key.SpecDescription,
                g.Key.ColorCode, g.Key.ColorExtNameVN, g.Key.RangeDate, g.Sum(x => x.UnitPrice), g.Count()))
            .ToList();

        var srcMethod = isWh
            ? "RptStatistic_HTCStock02_WH_New20230509 (BizHTC.Report.cs)"
            : "RptStatistic_HTCStock02_New20230509 (BizHTC.Report.cs:5372)";
        return (null, new TonkhoResponse(srcMethod, isWh, dtAsOf.ToString("yyyy-MM-dd"),
            detailItems.Count, detailItems.Count, detailItems.Sum(x => x.UnitPrice),
            "Offline lab: WSNM.MMS_Mnf_VIN_GetBeforePDI đọc từ bảng cục bộ HtmvPdiDtls (StorageCodeCurrent = 'Xe sau KTCL').",
            detailItems, summaryItems));
    }

    private sealed record PivotTranspPlanRow(
        int Index, string FlagChungChung, string NgayChungChung, string VIN, string ModelCode, string ModelName,
        string DealerCode, string DealerName, string StorageCode, string TransporterCode, string TransporterName,
        string TinhGiaoHuyenGiao, string TinhNhanHuyenNhan, int Total);

    private sealed record PivotTranspPlanResponse(
        string SourceMethod, bool CheckWH, int Count, int PlanCount, int ActualCount, List<PivotTranspPlanRow> Items);

    private static async Task<(IResult? err, PivotTranspPlanResponse? data)> ExecutePivotTranspPlanAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        DateTime? fromDate, DateTime? toDate, DateTime? dlvStartFrom, DateTime? dlvStartTo,
        string? dealerCode, string? transpStatus, bool isWh, string? userDealerCode)
    {
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        if (!isHtc)
            return (GuardHtcOnly(effUserDealer, "ErrHTC"), null);

        if (!fromDate.HasValue)
            return (Results.BadRequest(new { error = "ErrHTC.Rpt_PivotTransPlan_InvalidInputTPExpectedDate", message = "Hãy nhập ngày từ!" }), null);
        var expFrom = fromDate.Value.Date;
        var expTo = (toDate ?? DateTime.MaxValue.Date).Date;
        if (expFrom > expTo)
            return (Results.BadRequest(new { error = "ErrHTC.Rpt_PivotTransPlan_InvalidInputTPExpectedDate", message = "Ngày vận tải dự kiến từ không được lớn hơn đến ngày!" }), null);
        var expToEnd = expTo == DateTime.MaxValue.Date ? DateTime.MaxValue : expTo.AddDays(1).AddTicks(-1);

        var actFrom = (dlvStartFrom ?? fromDate.Value).Date;
        var actTo = (dlvStartTo ?? toDate ?? DateTime.MaxValue.Date).Date;
        if (actFrom > actTo)
            return (Results.BadRequest(new { error = "ErrHTC.Rpt_PivotTransPlan_InvalidInputDlvStartDate", message = "Ngày xuất kho thực tế từ không được lớn hơn đến ngày!" }), null);
        var actToEnd = actTo == DateTime.MaxValue.Date ? DateTime.MaxValue : actTo.AddDays(1).AddTicks(-1);

        var reqDealer = Clean(dealerCode);
        var reqStt = Clean(transpStatus);

        var plans = await db.TransportPlans.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var dlvConfirms = await db.TranspDlvConfirms.Where(m => m.OrgId == t.OrgId && m.FDlvMnStatus != "R" && m.FDlvMnStatus != "C" && m.TDlvMnStatus != "R" && m.TDlvMnStatus != "C").ToListAsync();
        var dlvConfirmCars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).ToListAsync();
        var transporters = await db.Transporters.Where(tr => tr.OrgId == t.OrgId).ToListAsync();
        var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var districts = await db.MstDistricts.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var vins = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId).ToListAsync();

        var dealerMap = dealers.GroupBy(d => d.DealerCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var modelMap = models.GroupBy(m => m.ModelCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var transpMap = transporters.GroupBy(tr => tr.TransporterCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var provMap = provinces.GroupBy(p => p.ProvinceCode.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ProvinceName, StringComparer.OrdinalIgnoreCase);
        var distMap = districts.GroupBy(d => $"{d.ProvinceCode.Trim()}|{d.DistrictCode.Trim()}", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().DistrictName ?? "", StringComparer.OrdinalIgnoreCase);
        var vinMap = vins.Where(v => !string.IsNullOrWhiteSpace(v.VIN)).GroupBy(v => v.VIN.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var dlvCarsById = dlvConfirmCars.GroupBy(c => c.TranspDlvConfirmId).ToDictionary(g => g.Key, g => g.ToList());

        string JoinLoc(string? pCode, string? dCode)
        {
            var pName = !string.IsNullOrWhiteSpace(pCode) && provMap.TryGetValue(pCode.Trim(), out var pn) ? pn : (pCode ?? "");
            var dName = (!string.IsNullOrWhiteSpace(pCode) && !string.IsNullOrWhiteSpace(dCode) && distMap.TryGetValue($"{pCode.Trim()}|{dCode.Trim()}", out var dn)) ? dn : (dCode ?? "");
            return string.Join(" - ", new[] { pName, dName }.Where(x => !string.IsNullOrWhiteSpace(x)));
        }

        var items = new List<PivotTranspPlanRow>();
        int idx = 0, planCnt = 0, actCnt = 0;

        foreach (var tp in plans.OrderBy(p => p.ExpectedDate).ThenBy(p => p.Vin ?? p.VINPlan))
        {
            if (!tp.ExpectedDate.HasValue || tp.ExpectedDate.Value < expFrom || tp.ExpectedDate.Value > expToEnd) continue;
            if (reqDealer is not null && !string.Equals(tp.DealerCode, reqDealer, StringComparison.OrdinalIgnoreCase)) continue;
            if (reqStt is not null && !string.Equals(tp.TransporterStatus, reqStt, StringComparison.OrdinalIgnoreCase)) continue;

            planCnt++;
            var vin = Clean(tp.Vin) ?? tp.VINPlan;
            var modCode = Clean(tp.ModelCode) ?? "";
            var trCode = Clean(tp.TransporterCode) ?? "";
            items.Add(new PivotTranspPlanRow(
                ++idx, "KH", tp.ExpectedDate.Value.ToString("yyyy-MM-dd"), vin, modCode,
                modelMap.TryGetValue(modCode, out var mod) ? (mod.ModelName ?? modCode) : modCode,
                tp.DealerCode, dealerMap.TryGetValue(tp.DealerCode.Trim(), out var dl) ? dl.DealerName : tp.DealerCode,
                tp.StorageCode ?? "", trCode, trCode.Length > 0 && transpMap.TryGetValue(trCode, out var tr) ? (tr.TransporterName ?? trCode) : trCode,
                JoinLoc(tp.FProvinceCode, tp.FDistrictCode), JoinLoc(tp.TProvinceCode, tp.TDistrictCode), 1));
        }

        foreach (var m in dlvConfirms.OrderBy(x => x.DlvStartDate).ThenBy(x => x.DlvMinutesNo))
        {
            if (!m.DlvStartDate.HasValue || m.DlvStartDate.Value < actFrom || m.DlvStartDate.Value > actToEnd) continue;
            if (reqDealer is not null && !string.Equals(m.DealerCode, reqDealer, StringComparison.OrdinalIgnoreCase)) continue;

            var carRows = dlvCarsById.GetValueOrDefault(m.Id);
            if (carRows is null || carRows.Count == 0)
            {
                actCnt++;
                items.Add(new PivotTranspPlanRow(
                    ++idx, "TT", m.DlvStartDate.Value.ToString("yyyy-MM-dd"), m.DlvMinutesNo, "", "",
                    m.DealerCode, dealerMap.TryGetValue(m.DealerCode.Trim(), out var dl) ? dl.DealerName : m.DealerCode,
                    m.FStorageCode ?? "", m.TransporterCode, transpMap.TryGetValue(m.TransporterCode.Trim(), out var tr) ? (tr.TransporterName ?? m.TransporterCode) : m.TransporterCode,
                    JoinLoc(m.FProvinceCode, m.FDistrictCode), JoinLoc(m.TProvinceCode, m.TDistrictCode), 1));
            }
            else
            {
                foreach (var c in carRows)
                {
                    actCnt++;
                    var modCode = Clean(c.ModelCode) ?? (vinMap.TryGetValue(c.VIN.Trim(), out var cv) ? (cv.ModelCode ?? "") : "");
                    items.Add(new PivotTranspPlanRow(
                        ++idx, "TT", m.DlvStartDate.Value.ToString("yyyy-MM-dd"), c.VIN, modCode,
                        modCode.Length > 0 && modelMap.TryGetValue(modCode, out var mod) ? (mod.ModelName ?? modCode) : modCode,
                        m.DealerCode, dealerMap.TryGetValue(m.DealerCode.Trim(), out var dl) ? dl.DealerName : m.DealerCode,
                        m.FStorageCode ?? "", m.TransporterCode, transpMap.TryGetValue(m.TransporterCode.Trim(), out var tr) ? (tr.TransporterName ?? m.TransporterCode) : m.TransporterCode,
                        JoinLoc(c.FProvinceCode ?? m.FProvinceCode, c.FDistrictCode ?? m.FDistrictCode),
                        JoinLoc(c.TProvinceCode ?? m.TProvinceCode, c.TDistrictCode ?? m.TDistrictCode), 1));
                }
            }
        }

        var srcMethod = isWh
            ? "Rpt_PivotTransPlan_WH (BizHTC.Storage.cs)"
            : "Rpt_PivotTransPlan_New20181115 (BizHTC.Storage.cs:1316)";
        return (null, new PivotTranspPlanResponse(srcMethod, isWh, items.Count, planCnt, actCnt, items));
    }

    private sealed record HrQuarterRow(
        int Index, string ReportType, string Code, string Name, string SmType,
        int Year, int Quarter, string Label, double AvgWorking, int TotalNoWorking, double Ratio);

    private sealed record HrQuarterResponse(
        string SourceMethod, string ReportType, bool CheckWH, int Count, List<HrQuarterRow> Items);

    private static async Task<(IResult? err, HrQuarterResponse? data)> ExecuteHrSalesManQuarterAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? reportType, string? dealerCode, string? areaCode, string? smType,
        string? monthFrom, string? monthTo, bool isWh, string? userDealerCode)
    {
        var mode = (Clean(reportType) ?? "DEALER").ToUpperInvariant();
        if (mode is not ("DEALER" or "AREA")) mode = "DEALER";
        var errCode = mode == "AREA" ? "ErrHTC.Rpt_HRSalesMan_TypeArea" : "ErrHTC.Rpt_HRSalesMan_TypeDealer";

        if (!TryParseMonth(monthFrom, out var mFromRaw) || !TryParseMonth(monthTo, out var mToRaw))
        {
            return (Results.BadRequest(new
            {
                error = errCode,
                message = "Chưa nhập quý bắt đầu / quý kết thúc tìm kiếm (yyyy-MM)!"
            }), null);
        }

        static DateTime GetQuarterFirstDay(DateTime dt) => new DateTime(dt.Year, ((dt.Month - 1) / 3) * 3 + 1, 1);

        var qFrom = GetQuarterFirstDay(mFromRaw);
        var qToEnd = GetQuarterFirstDay(mToRaw).AddMonths(3).AddDays(-1);
        var qToMonthStart = new DateTime(qToEnd.Year, qToEnd.Month, 1);
        var monthDiff = (qToEnd.Month - qFrom.Month) + 12 * (qToEnd.Year - qFrom.Year);
        if (monthDiff < 0)
            return (Results.BadRequest(new { error = errCode, message = "Quý bắt đầu không được lớn hơn quý kết thúc!" }), null);
        if (monthDiff > 38)
            return (Results.BadRequest(new { error = errCode, message = "Số quý tìm kiếm không được vượt quá 12 quý!" }), null);

        var reqArea = Clean(areaCode);
        if (mode == "AREA" && reqArea is null)
            return (Results.BadRequest(new { error = errCode, message = "Chưa chọn khu vực!" }), null);

        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        if (mode == "AREA" && !isHtc)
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

        var noWorkFrom = qFrom.AddMonths(1);
        var noWorkTo = qToMonthStart.AddMonths(1);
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
            if (dMonth >= qFrom && dMonth <= qToMonthStart && d.SMStatus is "1" or "2")
            {
                var cur = monthBuckets.GetValueOrDefault(dMonth);
                cur.working++;
                monthBuckets[dMonth] = cur;
            }
            else if (dMonth >= noWorkFrom && dMonth <= noWorkTo && d.SMStatus == "0")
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

        var items = new List<HrQuarterRow>();
        int idx = 0;
        for (var qStart = qFrom; qStart <= qToEnd; qStart = qStart.AddMonths(3))
        {
            var yr = qStart.Year;
            var quy = (qStart.Month - 1) / 3 + 1;
            double sumRatio = 0.0;
            int sumWork = 0, sumNoWork = 0;
            for (int i = 0; i < 3; i++)
            {
                var mDt = qStart.AddMonths(i);
                var bk = monthBuckets.GetValueOrDefault(mDt);
                sumWork += bk.working;
                sumNoWork += bk.noWorking;
                var mRatio = bk.working > 0 ? Math.Round((double)bk.noWorking / bk.working * 100.0, 2) : 0.0;
                sumRatio += mRatio;
            }
            var qRatio = Math.Round(sumRatio / 3.0, 2);
            var avgWork = Math.Round(sumWork / 3.0, 2);
            items.Add(new HrQuarterRow(
                ++idx, mode, grpCode, grpName, reqSmType ?? "ALL",
                yr, quy, $"Quý {quy}/{yr}", avgWork, sumNoWork, qRatio));
        }

        var srcMethod = mode == "AREA"
            ? "FrmReportHRSalesManOfQuarter -> Rpt_HRSalesMan_TypeArea (BizHTC.zzzzCode.cs:15921)"
            : "FrmReportHRSalesManOfQuarter -> Rpt_HRSalesMan_TypeDealer (BizHTC.zzzzCode.cs:14509)";
        return (null, new HrQuarterResponse(srcMethod, mode, isWh, items.Count, items));
    }
}

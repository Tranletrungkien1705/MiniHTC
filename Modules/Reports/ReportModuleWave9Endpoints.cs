using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Module Reports Wave 9 — port 1:1 14 màn hình báo cáo lõi hoàn toàn độc lập trong Modules/Reports (0 dòng chạm Program.cs):
/// 1) FrmReportHistoryCost.cs (2021.1.TCMotor) — BizCarSv.Service.Report.cs:5460 (Ser_ReportHistoryCost / _WH)
/// 2) FrmReportInvPartOrder.cs (2021.1.TCMotor) — BizCarSv.Inventory.Report.cs:5080 (SerInventoryPartOrderNeed)
/// 3) FrmReportPartVariationPrice.cs (2021.1.TCMotor) — BizCarSv.Inventory.Report.cs:6325 (Ser_InvReportPartTopVariationPrice / _WH)
/// 4) FrmRpt_AbilitySupplyParts.cs (2021.1.TCMotor) — BizCarSv.Inventory.Report.cs:7503,8183 (Rpt_AbilitySupplyParts / _WH)
/// 5) FrmRpt_SlowRotationParts.cs (2021.1.TCMotor) — BizCarSv.Inventory.Report.cs:9431,9721 (Rpt_SlowRotationParts / _WH)
/// 6) FrmReportTotalCusDebit.cs (2021.1.TCMotor) — BizCarSv.Service.Report.cs:1923 (Ser_InvReportCusDebitRpt / _WH)
/// 7) FrmReportROVarianceCost.cs (2021.1.TCMotor) — BizCarSv.Service.Report.cs:5041,5279 (Ser_ReportRoVarianceCost / Ser_Inv_StockOutOrderStockOut / _WH)
/// 8) FrmRpt_Vehicle_Service_Frequency.cs (2021.1.TCMotor) — BizCarSv.Service.Report.cs:6617,6852 (Rpt_Vehicle_Service_Frequency / _WH)
/// 9) FrmReportKPI.cs (2021.1.TCMotor) — BizCarSv.zzzzCode.cs:1777,2844,4220 (Report_KPIGet / Report_KPIGet_Real / _WH)
/// 10) FrmPivotDriverTest.cs (2010.HTC) — Biz.HTC.WH.cs:151104 (RptPivot_DlrDriveTest / _WH)
/// 11) FrmBaocaoBaolanh.cs (2010.HTC) — Biz.HTC.WH.cs:163838 (RptGuarantee_Debit_01 / _WH)
/// 12) FrmBaocaoGT.cs (2010.HTC) — BizHTC.Report.cs:17442 (Rpt_ReportCarDocReq / _WH)
/// 13) FrmRptQuotaForDealer.cs (2010.HTC) — 0.01.Master.cs:5845,5970 (Mng_Quota_Get)
/// 14) FrmRptUpdSalesManByDealer.cs (2010.HTC) — BizHTC.zzzzCode.cs:16448 (Rpt_UpdSalesManByDelear)
/// </summary>
public static class ReportModuleWave9Endpoints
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

    public static void MapReportWave9Endpoints(this WebApplication app)
    {
        // =========================================================================
        // W9-1: BÁO CÁO LỊCH SỬ GIÁ NHẬP PHỤ TÙNG — FrmReportHistoryCost.cs
        // Nguồn LIVE: BizCarSv.Service.Report.cs:5460 (Ser_ReportHistoryCost / _WH)
        // =========================================================================

        app.MapGet("/api/mod/reports/history-cost/parts", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? dealerCode, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var reqDealer = Clean(dealerCode);
            if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
                return denied;
            var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.FlagActive == null))
                .OrderBy(d => d.DealerCode)
                .AsNoTracking().ToListAsync();
            if (!isHtc && effUserDealer is not null)
                dealers = dealers.Where(d => string.Equals(d.DealerCode, effUserDealer, StringComparison.OrdinalIgnoreCase)).ToList();

            var partsQuery = db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1");
            if (effDealer is not null)
                partsQuery = partsQuery.Where(p => p.DealerCode == effDealer);
            var parts = await partsQuery.OrderBy(p => p.PartCode).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                isHtc,
                lockedDealerCode = isHtc ? null : effUserDealer,
                dealers = dealers.Select(d => new { d.DealerCode, d.DealerName }).ToList(),
                parts = parts.Select(p => new
                {
                    p.DealerCode,
                    partID = p.PartID ?? p.PartCode,
                    p.PartCode,
                    vieName = p.PartName ?? "",
                    p.Unit
                }).ToList()
            });
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/history-cost", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? partCode, DateTime? fromDate, DateTime? toDate,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteHistoryCostAsync(db, t, user, dealerCode, partCode, fromDate, toDate, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/history-cost/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? partCode, DateTime? fromDate, DateTime? toDate,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteHistoryCostAsync(db, t, user, dealerCode, partCode, fromDate, toDate, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.PartID, x.RefID, x.RefNo, x.RefDate, x.Remark, x.LocationID, x.Sln, x.Price, x.Tgn
            });
            return CsvResult("HistoryCost.csv",
                new[] { "STT", "PartID", "RefID", "Số phiếu nhập", "Ngày nhập", "Diễn giải", "Vị trí", "SL nhập", "Đơn giá", "Thành tiền" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W9-2: BÁO CÁO PHỤ TÙNG CẦN ĐẶT HÀNG — FrmReportInvPartOrder.cs
        // Nguồn LIVE: BizCarSv.Inventory.Report.cs:5080 (SerInventoryPartOrderNeed)
        // =========================================================================

        app.MapGet("/api/mod/reports/inv-part-order/dealers", async (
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

        app.MapGet("/api/mod/reports/inv-part-order", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteInvPartOrderAsync(db, t, user, dealerCode, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/inv-part-order/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteInvPartOrderAsync(db, t, user, dealerCode, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.PartID, x.PartCode, x.VieName, x.Unit, x.MinQuantity, x.InstockQuantity, x.MinQty
            });
            return CsvResult("InvPartOrderNeed.csv",
                new[] { "STT", "Đại lý", "PartID", "Mã phụ tùng", "Tên hàng", "ĐVT", "Tồn tối thiểu", "Tồn thực tế", "Chênh lệch (Tồn - Min)" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W9-3: TOP PHỤ TÙNG BIẾN ĐỘNG GIÁ NHẬP — FrmReportPartVariationPrice.cs
        // Nguồn LIVE: BizCarSv.Inventory.Report.cs:6325 (Ser_InvReportPartTopVariationPrice / _WH)
        // =========================================================================

        app.MapGet("/api/mod/reports/part-variation-price", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, int? top,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePartVariationPriceAsync(db, t, user, dealerCode, fromDate, toDate, top ?? 20, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/part-variation-price/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, int? top,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePartVariationPriceAsync(db, t, user, dealerCode, fromDate, toDate, top ?? 20, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.PartID, x.PartCode, x.VieName, x.Location, x.Unit, x.MinPrice, x.MaxPrice, x.CountPrice
            });
            return CsvResult("PartVariationPrice.csv",
                new[] { "STT", "Đại lý", "PartID", "Mã phụ tùng", "Tên phụ tùng", "Vị trí", "ĐVT", "Giá thấp nhất", "Giá cao nhất", "Số lần biến động" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W9-4: KHẢ NĂNG ĐÁP ỨNG PHỤ TÙNG — FrmRpt_AbilitySupplyParts.cs
        // Nguồn LIVE: BizCarSv.Inventory.Report.cs:7503,8183 (Rpt_AbilitySupplyParts / _WH)
        // =========================================================================

        app.MapGet("/api/mod/reports/ability-supply-parts", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? periodMonth, string? partCode, string? vieName, string? respondType,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteAbilitySupplyPartsAsync(db, t, user, dealerCode, periodMonth, partCode, vieName, respondType, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/ability-supply-parts/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? periodMonth, string? partCode, string? vieName, string? respondType,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteAbilitySupplyPartsAsync(db, t, user, dealerCode, periodMonth, partCode, vieName, respondType, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.StockOutTime, x.RoNo, x.PlateNo, x.PartID, x.PartCode, x.VieName, x.Unit,
                x.RequestQuantity, x.ResponseQuantity, x.NotResponseQuantity
            });
            return CsvResult("AbilitySupplyParts.csv",
                new[] { "STT", "Ngày xuất kho", "Số RO", "Biển số", "PartID", "Mã phụ tùng", "Tên phụ tùng", "ĐVT", "SL yêu cầu", "SL đáp ứng", "SL chưa đáp ứng" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W9-5: BÁO CÁO PHỤ TÙNG CHẬM LUÂN CHUYỂN — FrmRpt_SlowRotationParts.cs
        // Nguồn LIVE: BizCarSv.Inventory.Report.cs:9431,9721 (Rpt_SlowRotationParts / _WH)
        // =========================================================================

        app.MapGet("/api/mod/reports/slow-rotation-parts", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? partCode, string? vieName,
            int? rotationTimeFrom, int? rotationTimeTo,
            DateTime? tradingDateFrom, DateTime? tradingDateTo,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteSlowRotationPartsAsync(
                db, t, user, dealerCode, partCode, vieName, rotationTimeFrom, rotationTimeTo,
                tradingDateFrom, tradingDateTo, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/slow-rotation-parts/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? partCode, string? vieName,
            int? rotationTimeFrom, int? rotationTimeTo,
            DateTime? tradingDateFrom, DateTime? tradingDateTo,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteSlowRotationPartsAsync(
                db, t, user, dealerCode, partCode, vieName, rotationTimeFrom, rotationTimeTo,
                tradingDateFrom, tradingDateTo, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.PartID, x.PartCode, x.VieName, x.Unit, x.StockInDate, x.StockOutDate, x.TransactionDate, x.RotationTime
            });
            return CsvResult("SlowRotationParts.csv",
                new[] { "STT", "Đại lý", "PartID", "Mã phụ tùng", "Tên phụ tùng", "ĐVT", "Ngày nhập gần nhất", "Ngày xuất gần nhất", "Ngày giao dịch gần nhất", "Số ngày chậm luân chuyển" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W9-6: BÁO CÁO TỔNG HỢP CÔNG NỢ KHÁCH HÀNG — FrmReportTotalCusDebit.cs
        // Nguồn LIVE: BizCarSv.Service.Report.cs:1923 (Ser_InvReportCusDebitRpt / _WH)
        // =========================================================================

        app.MapGet("/api/mod/reports/total-cus-debit", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate, DateTime? toDate, string? dealerCode,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteTotalCusDebitAsync(db, t, user, fromDate, toDate, dealerCode, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/total-cus-debit/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate, DateTime? toDate, string? dealerCode,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteTotalCusDebitAsync(db, t, user, fromDate, toDate, dealerCode, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.GroupNo, x.GroupName, x.GroupAddress, x.CusID, x.CusName, x.Phone, x.Tgd, x.Pst, x.Psg, x.Tgc
            });
            return CsvResult("TotalCusDebit.csv",
                new[] { "STT", "Đại lý", "Mã nhóm KH", "Tên nhóm KH", "Địa chỉ nhóm KH", "Mã KH", "Tên khách hàng", "Điện thoại", "Nợ đầu kỳ", "Phát sinh tăng", "Phát sinh giảm", "Nợ cuối kỳ" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W9-7: BÁO CÁO CHÊNH LỆCH GIÁ TRÊN BÁO GIÁ / XUẤT KHO — FrmReportROVarianceCost.cs
        // Nguồn LIVE: BizCarSv.Service.Report.cs:5041,5279 (Ser_ReportRoVarianceCost / Ser_Inv_StockOutOrderStockOut)
        // =========================================================================

        app.MapGet("/api/mod/reports/ro-variance-cost", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, string? plateNo, string? roNo,
            bool? checkStockOut, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteRoVarianceCostAsync(
                db, t, user, fromDate, toDate, dealerCode, plateNo, roNo, checkStockOut == true, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/ro-variance-cost/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, string? plateNo, string? roNo,
            bool? checkStockOut, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteRoVarianceCostAsync(
                db, t, user, fromDate, toDate, dealerCode, plateNo, roNo, checkStockOut == true, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.RoNo, x.CheckInDate, x.ActualDeliveryDate, x.PlateNo, x.ModelName,
                x.SpIndexName, x.PaSeCode, x.PaSeName, x.Quantity, x.Factor, x.GiaBan, x.VatBan,
                x.GiaChuan, x.VatChuan, x.TriGia01, x.ChenhLech, x.Creator
            });
            return CsvResult("RoVarianceCost.csv",
                new[] { "STT", "Đại lý", "Số phiếu", "Ngày vào", "Ngày giao", "Biển số", "Model", "Loại", "Mã VT/CV", "Tên VT/CV", "SL", "Hệ số", "Giá bán", "VAT bán", "Giá chuẩn", "VAT chuẩn", "Trị giá", "Chênh lệch", "Người lập" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W9-8: TẦN SUẤT XE VÀO LÀM DỊCH VỤ — FrmRpt_Vehicle_Service_Frequency.cs
        // Nguồn LIVE: BizCarSv.Service.Report.cs:6617,6852 (Rpt_Vehicle_Service_Frequency / _WH)
        // =========================================================================

        app.MapGet("/api/mod/reports/vehicle-service-frequency", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate, DateTime? toDate, string? dealerCode,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteVehicleServiceFrequencyAsync(db, t, user, fromDate, toDate, dealerCode, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/vehicle-service-frequency/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate, DateTime? toDate, string? dealerCode,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteVehicleServiceFrequencyAsync(db, t, user, fromDate, toDate, dealerCode, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Details.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.RoNo, x.CusName, x.PlateNo, x.FrameNo, x.ModelName, x.Km,
                x.Creator, x.CheckInDate, x.ActualDeliveryDate, x.CusRequest
            });
            return CsvResult("VehicleServiceFrequency.csv",
                new[] { "STT", "Đại lý", "Số RO", "Khách hàng", "Biển số", "Số khung", "Model", "Km", "Người lập", "Ngày vào", "Ngày giao", "Yêu cầu KH" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W9-9: BÁO CÁO KPI XƯỞNG DỊCH VỤ — FrmReportKPI.cs
        // Nguồn LIVE: BizCarSv.zzzzCode.cs:1777,2844,4220 (Report_KPIGet / Report_KPIGet_Real / _WH)
        // =========================================================================

        app.MapGet("/api/mod/reports/report-kpi/dealers", async (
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

        app.MapGet("/api/mod/reports/report-kpi", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, int? year, int? month, string? mode, string? status,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteReportKpiAsync(db, t, user, dealerCode, year, month, mode, status, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/report-kpi/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, int? year, int? month, string? mode, string? status,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteReportKpiAsync(db, t, user, dealerCode, year, month, mode, status, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.DateReport, x.RptMonthText, x.Status,
                x.EmployeeNumber, x.CavityNumber, x.UnitPrice, x.WorkHourKTV,
                x.CountCarService, x.CountBDD, x.CountSCC, x.CountSCD, x.CountSCS, x.CountPDI, x.CountSPK,
                x.ServiceAmount, x.AllPartAmount, x.CarPerAdviserDay, x.LaborProductivity, x.ServiceProductivity, x.EmploymentRate
            });
            return CsvResult("ReportKPI.csv",
                new[] { "STT", "Đại lý", "Ngày báo cáo", "Tháng", "Trạng thái", "Tổng nhân sự", "Tổng khoang", "Đơn giá công", "Tổng giờ công", "Tổng lượt xe", "BDD", "SCC", "SCĐ", "SCS", "PDI", "SPK", "Doanh thu công", "Doanh thu PT", "Xe/CVDV/Ngày", "Hiệu suất LĐ (%)", "Năng suất xưởng (%)", "Sử dụng LĐ (%)" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W9-10: BÁO CÁO PIVOT LÁI THỬ — FrmPivotDriverTest.cs
        // Nguồn LIVE: Biz.HTC.WH.cs:151104 (RptPivot_DlrDriveTest / _WH)
        // =========================================================================

        app.MapGet("/api/mod/reports/pivot-driver-test", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate, DateTime? toDate, string? dealerCode,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePivotDriverTestAsync(db, t, user, fromDate, toDate, dealerCode, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/pivot-driver-test/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            DateTime? fromDate, DateTime? toDate, string? dealerCode,
            bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecutePivotDriverTestAsync(db, t, user, fromDate, toDate, dealerCode, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.DealerName, x.DriveTestCode, x.DriverTestType, x.DriveDate, x.DriverLicenseNo,
                x.CustomerName, x.DDCIDCardNo, x.DDCIDCardType, x.DDCEmail, x.DDCPhoneNo, x.DDCAddress,
                x.GenderName, x.RangeAgeName, x.ModelCode, x.ModelName, x.DrvTestPlateNo, x.Total
            });
            return CsvResult("PivotDriverTest.csv",
                new[] { "STT", "Mã ĐL", "Tên ĐL", "Mã lái thử", "Loại lái thử", "Ngày lái thử", "Số GPLX", "Khách hàng", "Số CMND/CCCD", "Loại CMND", "Email", "SĐT", "Địa chỉ", "Giới tính", "Độ tuổi", "Mã Model", "Tên Model", "Biển số xe thử", "SL" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W9-11: BÁO CÁO BẢO LÃNH — FrmBaocaoBaolanh.cs
        // Nguồn LIVE: Biz.HTC.WH.cs:163838 (RptGuarantee_Debit_01 / _WH)
        // =========================================================================

        app.MapGet("/api/mod/reports/baocao-baolanh", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? grtNo, DateTime? dateOpenFrom, DateTime? dateOpenTo,
            DateTime? startDateTo, DateTime? paymentEndDateTo,
            string? dealerCode, bool? includeDetail, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteBaocaoBaolanhAsync(
                db, t, user, grtNo, dateOpenFrom, dateOpenTo, startDateTo, paymentEndDateTo,
                dealerCode, includeDetail == true, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/baocao-baolanh/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? grtNo, DateTime? dateOpenFrom, DateTime? dateOpenTo,
            DateTime? startDateTo, DateTime? paymentEndDateTo,
            string? dealerCode, bool? includeDetail, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteBaocaoBaolanhAsync(
                db, t, user, grtNo, dateOpenFrom, dateOpenTo, startDateTo, paymentEndDateTo,
                dealerCode, includeDetail == true, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.GuaranteeNo, x.BankGuaranteeNo, x.DealerCode, x.BankCode, x.BankName,
                x.DateOpen, x.DateEnd, x.DateExpired, x.TtAllCount, x.TtAllValue,
                x.TtEffCount, x.TtEffValue, x.TtEffReceived, x.TtEffRemain, x.TtDiscountValue
            });
            return CsvResult("BaocaoBaolanh.csv",
                new[] { "STT", "Số bảo lãnh", "Số BL ngân hàng", "Đại lý", "Mã NH", "Tên ngân hàng", "Ngày mở", "Ngày hết hạn TT", "Ngày hết hạn BL", "Tổng SL xe", "Tổng giá trị", "SL hiệu lực", "GT hiệu lực", "Đã thu", "Còn phải thu", "Chiết khấu" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W9-12: BÁO CÁO TÌNH TRẠNG GIAO GIẤY TỜ XE — FrmBaocaoGT.cs
        // Nguồn LIVE: BizHTC.Report.cs:17442 (Rpt_ReportCarDocReq / _WH)
        // =========================================================================

        app.MapGet("/api/mod/reports/baocao-gt", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? vin, DateTime? dateFrom, DateTime? dateTo, string? statusMortageEnd,
            string? dealerCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteBaocaoGtAsync(db, t, user, vin, dateFrom, dateTo, statusMortageEnd, dealerCode, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/baocao-gt/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? vin, DateTime? dateFrom, DateTime? dateTo, string? statusMortageEnd,
            string? dealerCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteBaocaoGtAsync(db, t, user, vin, dateFrom, dateTo, statusMortageEnd, dealerCode, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.ModelCode, x.SpecDescription, x.VIN, x.EngineNo,
                x.StatusMortageEnd, x.DRFullDocDate, x.DRDtlStatus, x.DRCreatedDate,
                x.GuaranteeNo, x.BankName, x.PGDDateStart, x.MortageEndDate, x.BillNo
            });
            return CsvResult("BaocaoGiaoGiayTo.csv",
                new[] { "STT", "Đại lý", "Model", "Mô tả Spec", "Số khung (VIN)", "Số máy", "Trạng thái hồ sơ", "Ngày đủ HS", "Trạng thái ĐN", "Ngày đề nghị", "Số bảo lãnh", "Ngân hàng BL", "Ngày hiệu lực BL", "Ngày giao GT", "Số vận đơn" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W9-13: BÁO CÁO QUOTA ĐẠI LÝ — FrmRptQuotaForDealer.cs
        // Nguồn LIVE: 0.01.Master.cs:5845,5970 (Mng_Quota_Get)
        // =========================================================================

        app.MapGet("/api/mod/reports/quota-for-dealer/dealers", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? userDealerCode) =>
        {
            var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && d.FlagActive == "1" && d.DealerCode != "HTC" && d.DealerCode != "HTC.Public")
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

        app.MapGet("/api/mod/reports/quota-for-dealer", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteQuotaForDealerAsync(db, t, user, dealerCode, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/quota-for-dealer/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteQuotaForDealerAsync(db, t, user, dealerCode, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.DealerName, x.ModelCode, x.ModelName, x.SpecCode, x.SpecDescription, x.QtyQuota
            });
            return CsvResult("QuotaForDealer.csv",
                new[] { "STT", "Mã ĐL", "Tên đại lý", "Mã Model", "Tên Model", "Mã Spec", "Mô tả Spec", "Quota" },
                rows);
        }).RequireAuthorization();

        // =========================================================================
        // W9-14: BÁO CÁO CẬP NHẬT NHÂN SỰ TVBH THEO ĐẠI LÝ — FrmRptUpdSalesManByDealer.cs
        // Nguồn LIVE: BizHTC.zzzzCode.cs:16448 (Rpt_UpdSalesManByDelear)
        // =========================================================================

        app.MapGet("/api/mod/reports/upd-salesman-by-dealer", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteUpdSalesManByDealerAsync(db, t, user, dealerCode, checkWH == true, userDealerCode);
            return err ?? Results.Ok(data);
        }).RequireAuthorization();

        app.MapGet("/api/mod/reports/upd-salesman-by-dealer/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, bool? checkWH, string? userDealerCode) =>
        {
            var (err, data) = await ExecuteUpdSalesManByDealerAsync(db, t, user, dealerCode, checkWH == true, userDealerCode);
            if (err is not null) return err;
            var rows = data!.Items.Select(x => new object?[]
            {
                x.Index, x.DealerCode, x.DealerName, x.SmCode, x.SmName, x.LastestUpdDateTime
            });
            return CsvResult("UpdSalesManByDealer.csv",
                new[] { "STT", "Mã ĐL", "Tên đại lý", "Mã NVBH gần nhất", "Tên NVBH", "Ngày cập nhật gần nhất" },
                rows);
        }).RequireAuthorization();
    }

    // =========================================================================
    // W9-1: Lịch sử giá nhập phụ tùng
    // =========================================================================

    private sealed record HistoryCostPartInfo(string DealerCode, string PartID, string PartCode, string VieName, string Unit, string Location);

    private sealed record HistoryCostRow(
        int Index, string PartID, string RefID, string RefNo, string RefDate, string Remark,
        string LocationID, decimal Sln, decimal Price, decimal Tgn);

    private sealed record HistoryCostResponse(
        string SourceMethod, bool CheckWH, HistoryCostPartInfo PartInfo,
        decimal TotalQuantity, decimal TotalAmount, int Count, List<HistoryCostRow> Items);

    private static async Task<(IResult? err, HistoryCostResponse? data)> ExecuteHistoryCostAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, string? partCode, DateTime? fromDate, DateTime? toDate,
        bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var errCode = isWh ? "ErrCarSv_WH.Ser_ReportHistoryCost_WH" : "ErrCarSv.Ser_ReportHistoryCost";
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
            return (Results.BadRequest(new { error = errCode, message = "Từ ngày không được lớn hơn đến ngày!" }), null);

        var pCodeClean = Clean(partCode);
        if (string.IsNullOrWhiteSpace(pCodeClean))
            return (Results.BadRequest(new { error = "ErrCarSv.Ser_MST_Part_CheckDB_MST_PartNotFound", message = "Chưa nhập mã phụ tùng cần tra cứu!" }), null);

        var allParts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var part = allParts.FirstOrDefault(p =>
            (effDealer is null || string.Equals(Clean(p.DealerCode), effDealer, StringComparison.OrdinalIgnoreCase))
            && (string.Equals(p.PartCode.Trim(), pCodeClean, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Clean(p.PartID), pCodeClean, StringComparison.OrdinalIgnoreCase)));
        if (part is null)
            return (Results.BadRequest(new { error = "ErrCarSv.Ser_MST_Part_CheckDB_MST_PartNotFound", message = $"Không tìm thấy phụ tùng '{pCodeClean}'!" }), null);

        var targetDealer = Clean(part.DealerCode) ?? effDealer ?? "";
        var targetPartId = Clean(part.PartID) ?? part.PartCode;
        var (dtStart, dtEnd) = NormalizeDateRange(fromDate, toDate);

        var instances = await db.PartInstances
            .Where(pi => pi.OrgId == t.OrgId && pi.Status != "4" && pi.Status != "5")
            .AsNoTracking().ToListAsync();
        var svcStockIns = await db.ServiceStockIns.Where(s => s.OrgId == t.OrgId && s.Status != "4" && s.Status != "5").ToListAsync();
        var svcStockInLines = await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var partStockIns = await db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.Status != "4" && s.Status != "5").ToListAsync();
        var partStockInLines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).ToListAsync();

        var ssiById = svcStockIns.ToDictionary(s => s.Id);
        var psiById = partStockIns.ToDictionary(s => s.Id);
        var ssiByNo = svcStockIns.GroupBy(s => s.StockInNo.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var psiByNo = partStockIns.GroupBy(s => s.StockInNo.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var vatByInPart = new Dictionary<(string dl, string siNo, string pKey), decimal>();
        foreach (var ln in svcStockInLines)
        {
            if (ssiById.TryGetValue(ln.ServiceStockInId, out var hdr))
            {
                var hdl = (Clean(hdr.DealerCode) ?? "").ToUpperInvariant();
                var k1 = Clean(ln.PartID) ?? ln.PartCode;
                vatByInPart[(hdl, hdr.StockInNo.Trim().ToUpperInvariant(), k1.Trim().ToUpperInvariant())] = ln.Vat;
                vatByInPart[(hdl, hdr.StockInNo.Trim().ToUpperInvariant(), ln.PartCode.Trim().ToUpperInvariant())] = ln.Vat;
            }
        }
        foreach (var ln in partStockInLines)
        {
            if (psiById.TryGetValue(ln.StockInId, out var hdr))
            {
                var hdl = (Clean(hdr.DealerCode) ?? "").ToUpperInvariant();
                var k1 = Clean(ln.PartID) ?? ln.PartCode;
                vatByInPart[(hdl, hdr.StockInNo.Trim().ToUpperInvariant(), k1.Trim().ToUpperInvariant())] = ln.VAT;
                vatByInPart[(hdl, hdr.StockInNo.Trim().ToUpperInvariant(), ln.PartCode.Trim().ToUpperInvariant())] = ln.VAT;
            }
        }

        var buckets = new Dictionary<(string refId, string refNo, DateTime dateIn, string locId, decimal price), (decimal qty, decimal amt)>();

        foreach (var pi in instances)
        {
            var dl = Clean(pi.DealerCode) ?? "";
            if (!string.IsNullOrWhiteSpace(targetDealer) && !string.Equals(dl, targetDealer, StringComparison.OrdinalIgnoreCase))
                continue;
            var matchPart = string.Equals(Clean(pi.PartID), targetPartId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(pi.PartCode.Trim(), part.PartCode.Trim(), StringComparison.OrdinalIgnoreCase);
            if (!matchPart) continue;
            if (!pi.DateIn.HasValue) continue;
            if (dtStart.HasValue && pi.DateIn.Value < dtStart.Value) continue;
            if (dtEnd.HasValue && pi.DateIn.Value > dtEnd.Value) continue;

            var siNo = Clean(pi.StockInNo) ?? "";
            var validHeader = (pi.StockInId.HasValue
                    && ((ssiById.TryGetValue(pi.StockInId.Value, out var sh) && string.Equals(Clean(sh.DealerCode) ?? "", dl, StringComparison.OrdinalIgnoreCase))
                        || (psiById.TryGetValue(pi.StockInId.Value, out var ph) && string.Equals(Clean(ph.DealerCode) ?? "", dl, StringComparison.OrdinalIgnoreCase))))
                || (!string.IsNullOrEmpty(siNo)
                    && ((ssiByNo.TryGetValue(siNo, out var sh2) && string.Equals(Clean(sh2.DealerCode) ?? "", dl, StringComparison.OrdinalIgnoreCase))
                        || (psiByNo.TryGetValue(siNo, out var ph2) && string.Equals(Clean(ph2.DealerCode) ?? "", dl, StringComparison.OrdinalIgnoreCase))));
            if (!validHeader) continue;

            var dlUp = dl.ToUpperInvariant();
            var vat = pi.SIVAT
                ?? (vatByInPart.TryGetValue((dlUp, siNo.ToUpperInvariant(), targetPartId.ToUpperInvariant()), out var v1) ? v1
                    : (vatByInPart.TryGetValue((dlUp, siNo.ToUpperInvariant(), part.PartCode.Trim().ToUpperInvariant()), out var v2) ? v2 : 0m));
            var price = pi.SIPrice ?? 0m;
            var amt = pi.Quantity * price + pi.Quantity * price * 0.01m * vat;
            var refId = pi.StockInId?.ToString(CultureInfo.InvariantCulture) ?? siNo;
            var loc = Clean(pi.LocationID) ?? "";
            var key = (refId, siNo, pi.DateIn.Value.Date, loc, price);
            var cur = buckets.GetValueOrDefault(key);
            buckets[key] = (cur.qty + pi.Quantity, cur.amt + amt);
        }

        // Dự phòng nếu chứng từ nhập đã Confirmed ("3") nhưng chưa tách sang PartInstances
        if (buckets.Count == 0)
        {
            foreach (var ln in svcStockInLines)
            {
                if (!ssiById.TryGetValue(ln.ServiceStockInId, out var hdr)) continue;
                var dl = Clean(hdr.DealerCode) ?? "";
                if (!string.IsNullOrWhiteSpace(targetDealer) && !string.Equals(dl, targetDealer, StringComparison.OrdinalIgnoreCase)) continue;
                var matchPart = string.Equals(Clean(ln.PartID), targetPartId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ln.PartCode.Trim(), part.PartCode.Trim(), StringComparison.OrdinalIgnoreCase);
                if (!matchPart) continue;
                var d = hdr.StockInDate ?? hdr.CreatedAt;
                if (dtStart.HasValue && d < dtStart.Value) continue;
                if (dtEnd.HasValue && d > dtEnd.Value) continue;
                var amt = ln.Quantity * ln.Price + ln.Quantity * ln.Price * 0.01m * ln.Vat;
                var key = (hdr.Id.ToString(CultureInfo.InvariantCulture), hdr.StockInNo, d.Date, Clean(ln.ActualLocationCode) ?? "", ln.Price);
                var cur = buckets.GetValueOrDefault(key);
                buckets[key] = (cur.qty + ln.Quantity, cur.amt + amt);
            }
            foreach (var ln in partStockInLines)
            {
                if (!psiById.TryGetValue(ln.StockInId, out var hdr)) continue;
                var dl = Clean(hdr.DealerCode) ?? "";
                if (!string.IsNullOrWhiteSpace(targetDealer) && !string.Equals(dl, targetDealer, StringComparison.OrdinalIgnoreCase)) continue;
                var matchPart = string.Equals(Clean(ln.PartID), targetPartId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ln.PartCode.Trim(), part.PartCode.Trim(), StringComparison.OrdinalIgnoreCase);
                if (!matchPart) continue;
                var d = hdr.StockInDate;
                if (dtStart.HasValue && d < dtStart.Value) continue;
                if (dtEnd.HasValue && d > dtEnd.Value) continue;
                var amt = ln.Quantity * ln.Price + ln.Quantity * ln.Price * 0.01m * ln.VAT;
                var key = (hdr.Id.ToString(CultureInfo.InvariantCulture), hdr.StockInNo, d.Date, "", ln.Price);
                var cur = buckets.GetValueOrDefault(key);
                buckets[key] = (cur.qty + ln.Quantity, cur.amt + amt);
            }
        }

        var items = new List<HistoryCostRow>();
        decimal totQty = 0m, totAmt = 0m;
        int idx = 0;
        foreach (var kv in buckets.OrderBy(x => x.Key.dateIn).ThenBy(x => x.Key.refNo))
        {
            var q = Math.Round(kv.Value.qty, 2);
            var a = Math.Round(kv.Value.amt, 2);
            totQty += q;
            totAmt += a;
            items.Add(new HistoryCostRow(
                ++idx, targetPartId, kv.Key.refId, kv.Key.refNo,
                kv.Key.dateIn.ToString("yyyy-MM-dd"), "Nhập kho", kv.Key.locId,
                q, kv.Key.price, a));
        }

        var partInfo = new HistoryCostPartInfo(
            targetDealer, targetPartId, part.PartCode, part.PartName ?? "", part.Unit ?? "", part.Location ?? "");
        var srcMethod = isWh
            ? "Ser_ReportHistoryCost_WH (BizCarSv.WH.cs:5911)"
            : "Ser_ReportHistoryCost (BizCarSv.Service.Report.cs:5460)";
        return (null, new HistoryCostResponse(srcMethod, isWh, partInfo, Math.Round(totQty, 2), Math.Round(totAmt, 2), items.Count, items));
    }

    // =========================================================================
    // W9-2: Phụ tùng cần đặt hàng
    // =========================================================================

    private sealed record InvPartOrderRow(
        int Index, string DealerCode, string PartID, string PartCode, string VieName,
        string Unit, decimal MinQuantity, decimal InstockQuantity, decimal MinQty);

    private sealed record InvPartOrderResponse(string SourceMethod, int Count, List<InvPartOrderRow> Items);

    private static async Task<(IResult? err, InvPartOrderResponse? data)> ExecuteInvPartOrderAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, string? userDealerCode)
    {
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrCarSv") is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var balances = await db.SerInvStockBalances.Where(sb => sb.OrgId == t.OrgId).ToListAsync();

        var balByPart = new Dictionary<(string dl, string pid), decimal>();
        foreach (var sb in balances)
        {
            if (string.IsNullOrWhiteSpace(sb.PartID)) continue;
            var dl = (Clean(sb.DealerCode) ?? "").ToUpperInvariant();
            var pid = sb.PartID.Trim().ToUpperInvariant();
            balByPart[(dl, pid)] = balByPart.GetValueOrDefault((dl, pid)) + sb.InStockQuantity;
        }

        var items = new List<InvPartOrderRow>();
        int idx = 0;
        foreach (var p in parts.OrderBy(x => x.PartCode).ThenBy(x => x.DealerCode))
        {
            var dl = Clean(p.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            var pid = Clean(p.PartID) ?? p.PartCode;
            var instock = balByPart.TryGetValue((dl.ToUpperInvariant(), pid.ToUpperInvariant()), out var bVal)
                ? bVal
                : 0m;
            var diff = instock - p.MinQuantity;
            if (diff > 0m) continue;
            items.Add(new InvPartOrderRow(
                ++idx, dl, pid, p.PartCode, p.PartName ?? "", p.Unit ?? "",
                Math.Round(p.MinQuantity, 2), Math.Round(instock, 2), Math.Round(diff, 2)));
        }

        return (null, new InvPartOrderResponse("SerInventoryPartOrderNeed (BizCarSv.Inventory.Report.cs:5080)", items.Count, items));
    }

    // =========================================================================
    // W9-3: Top phụ tùng biến động giá nhập
    // =========================================================================

    private sealed record PartVariationPriceRow(
        int Index, string DealerCode, string PartID, string PartCode, string VieName, string Location,
        string Unit, decimal MinPrice, decimal MaxPrice, int CountPrice);

    private sealed record PartVariationPriceResponse(
        string SourceMethod, bool CheckWH, int Top, int Count, List<PartVariationPriceRow> Items);

    private static async Task<(IResult? err, PartVariationPriceResponse? data)> ExecutePartVariationPriceAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, DateTime? fromDate, DateTime? toDate, int top,
        bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var errCode = isWh ? "ErrCarSv_WH.Ser_InvReportPartTopVariationPrice_WH" : "ErrCarSv.Ser_InvReportPartTopVariationPrice";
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

        var partStockIns = await db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3").AsNoTracking().ToListAsync();
        var partStockInLines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var svcStockIns = await db.ServiceStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToListAsync();
        var svcStockInLines = await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId).ToListAsync();

        var psiById = partStockIns.ToDictionary(s => s.Id);
        var ssiById = svcStockIns.ToDictionary(s => s.Id);

        var pricesByPart = new Dictionary<(string dl, string pid, string pCode, string vie, string loc, string unit), HashSet<decimal>>();

        void Collect(string dl, string? partId, string partCode, decimal price)
        {
            var part = FindPart(partByCode, partById, dl, partId, partCode);
            if (part is null) return;
            var key = (dl.ToUpperInvariant(), part.PartID ?? part.PartCode, part.PartCode, part.PartName ?? "", part.Location ?? "", part.Unit ?? "");
            if (!pricesByPart.TryGetValue(key, out var set))
            {
                set = new HashSet<decimal>();
                pricesByPart[key] = set;
            }
            set.Add(price);
        }

        foreach (var ln in partStockInLines)
        {
            if (!psiById.TryGetValue(ln.StockInId, out var hdr)) continue;
            var dl = Clean(hdr.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            if (dtStart.HasValue && hdr.StockInDate < dtStart.Value) continue;
            if (dtEnd.HasValue && hdr.StockInDate > dtEnd.Value) continue;
            Collect(dl, ln.PartID, ln.PartCode, ln.Price);
        }

        foreach (var ln in svcStockInLines)
        {
            if (!ssiById.TryGetValue(ln.ServiceStockInId, out var hdr)) continue;
            var dl = Clean(hdr.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            var d = hdr.StockInDate ?? hdr.CreatedAt;
            if (dtStart.HasValue && d < dtStart.Value) continue;
            if (dtEnd.HasValue && d > dtEnd.Value) continue;
            Collect(dl, ln.PartID, ln.PartCode, ln.Price);
        }

        // Group và Order trước khi Take(top)
        var ranked = pricesByPart
            .Where(kv => kv.Value.Count > 0)
            .Select(kv => new
            {
                kv.Key,
                MinPrice = kv.Value.Min(),
                MaxPrice = kv.Value.Max(),
                CountPrice = kv.Value.Count
            })
            .OrderByDescending(x => x.CountPrice)
            .ThenByDescending(x => x.MaxPrice - x.MinPrice)
            .ThenBy(x => x.Key.pCode)
            .Take(top)
            .Select((x, i) => new PartVariationPriceRow(
                i + 1, x.Key.dl, x.Key.pid, x.Key.pCode, x.Key.vie, x.Key.loc, x.Key.unit,
                Math.Round(x.MinPrice, 2), Math.Round(x.MaxPrice, 2), x.CountPrice))
            .ToList();

        var srcMethod = isWh
            ? "Ser_InvReportPartTopVariationPrice_WH (BizCarSv.WH.cs:6489)"
            : "Ser_InvReportPartTopVariationPrice (BizCarSv.Inventory.Report.cs:6325)";
        return (null, new PartVariationPriceResponse(srcMethod, isWh, top, ranked.Count, ranked));
    }

    // =========================================================================
    // W9-4: Khả năng đáp ứng phụ tùng
    // =========================================================================

    private sealed record AbilitySupplyRow(
        int Index, string StockOutTime, long RoId, string RoNo, string PlateNo,
        string PartID, string PartCode, string VieName, string Unit,
        decimal RequestQuantity, decimal ResponseQuantity, decimal NotResponseQuantity);

    private sealed record AbilitySupplyResponse(
        string SourceMethod, bool CheckWH, string PeriodMonth, string RespondType,
        int RoPartTotal, int RoPartResponseTotal, string ResponseRateByPartCode,
        int RoTotal, int RoResponseTotal, string ResponseRateByRO,
        int Count, List<AbilitySupplyRow> Items);

    private static async Task<(IResult? err, AbilitySupplyResponse? data)> ExecuteAbilitySupplyPartsAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, string? periodMonth, string? partCode, string? vieName, string? respondType,
        bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var errCode = isWh ? "ErrCarSv_WH.Rpt_AbilitySupplyParts_WH" : "ErrCarSv.Rpt_AbilitySupplyParts";
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        var pmClean = Clean(periodMonth);
        if (string.IsNullOrWhiteSpace(pmClean))
            return (Results.BadRequest(new { error = errCode, message = "Phải chọn tháng báo cáo!" }), null);
        if (pmClean.Length == 7) pmClean += "-01";
        if (!DateTime.TryParseExact(pmClean, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var pmDate))
            return (Results.BadRequest(new { error = errCode, message = $"Tháng báo cáo '{periodMonth}' không đúng định dạng yyyy-MM!" }), null);

        var respRaw = (Clean(respondType) ?? "ALL").ToUpperInvariant();
        var respNorm = respRaw switch
        {
            "RESPONSE" => "YES",
            "NOTRESPONSE" => "NO",
            _ => respRaw
        };
        if (respNorm is not ("ALL" or "YES" or "NO"))
            return (Results.BadRequest(new { error = errCode, message = $"Loại phản hồi '{respondType}' không hợp lệ (ALL/YES/NO/Response/NotResponse)!" }), null);

        var mStart = new DateTime(pmDate.Year, pmDate.Month, 1);
        var mEnd = mStart.AddMonths(1).AddTicks(-1);
        var pCodeFilter = Clean(partCode);
        var vieFilter = Clean(vieName);

        var excludedStatuses = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "W4P", "HPA", "NORE", "REJ" };
        var allowedTypeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Phụ tùng thông thường",
            "Phụ tùng đặc biệt (động cơ, lốc máy)"
        };

        var ros = await db.RepairOrders
            .Where(r => r.OrgId == t.OrgId && r.CreatedAt >= mStart && r.CreatedAt <= mEnd)
            .AsNoTracking().ToListAsync();
        ros = ros.Where(r => !excludedStatuses.Contains((r.Status ?? "").Trim())
            && (effDealer is null || string.Equals(Clean(r.DealerCode), effDealer, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var roIds = ros.Select(r => r.Id).ToHashSet();
        var roById = ros.ToDictionary(r => r.Id);
        var roParts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && roIds.Contains(p.RoId)).ToListAsync();
        var (partByCode, partById) = await LoadPartMapsAsync(db, t.OrgId);
        var partTypes = await db.SerPartTypes.Where(pt => pt.OrgId == t.OrgId).ToDictionaryAsync(pt => pt.Id, pt => pt.TypeName);

        var soos = await db.SerStockOutOrders.Where(o => o.OrgId == t.OrgId && o.RONo != null).AsNoTracking().ToListAsync();
        var sooLinks = await db.SerStockOutOrderStockOuts.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var svcOuts = await db.ServiceStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToListAsync();
        var svcOutLines = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var partOuts = await db.PartStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToListAsync();
        var partOutLines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId).ToListAsync();

        var sooByRoNo = soos.Where(o => !string.IsNullOrWhiteSpace(o.RONo))
            .GroupBy(o => ((Clean(o.DealerCode) ?? "").ToUpperInvariant(), o.RONo!.Trim().ToUpperInvariant()))
            .ToDictionary(g => g.Key, g => g.Select(x => x.Id).ToList());
        var linkBySooId = sooLinks.GroupBy(l => l.StockOutOrderId).ToDictionary(g => g.Key, g => g.Select(x => x.StockOutId).ToList());
        var svcOutById = svcOuts.ToDictionary(s => s.Id);
        var partOutById = partOuts.ToDictionary(s => s.Id);
        var svcLinesByOut = svcOutLines.GroupBy(l => l.ServiceStockOutId).ToDictionary(g => g.Key, g => g.ToList());
        var partLinesByOut = partOutLines.GroupBy(l => l.StockOutId).ToDictionary(g => g.Key, g => g.ToList());

        var allEvaluated = new List<AbilitySupplyRow>();
        var distinctRoIds = new HashSet<long>();
        var respondedRoIds = new HashSet<long>();
        int respPartCount = 0;

        var totalFilteredReqParts = 0;

        foreach (var rp in roParts)
        {
            if (!roById.TryGetValue(rp.RoId, out var ro)) continue;
            var dl = Clean(ro.DealerCode) ?? "";
            var part = FindPart(partByCode, partById, dl, null, rp.PartCode);
            if (part is null || !part.PartTypeID.HasValue || !partTypes.TryGetValue(part.PartTypeID.Value, out var tName)
                || !allowedTypeNames.Contains(tName.Trim()))
                continue;
            if (pCodeFilter is not null && !string.Equals(rp.PartCode.Trim(), pCodeFilter, StringComparison.OrdinalIgnoreCase)) continue;
            var pVie = part.PartName ?? rp.PartName ?? "";
            if (vieFilter is not null && !string.Equals(pVie.Trim(), vieFilter, StringComparison.OrdinalIgnoreCase)) continue;

            distinctRoIds.Add(ro.Id);
            totalFilteredReqParts++;
            decimal respQty = 0m;
            string outTimeStr = "";

            if (sooByRoNo.TryGetValue((dl.ToUpperInvariant(), ro.RONo.Trim().ToUpperInvariant()), out var sooIds))
            {
                foreach (var sooId in sooIds)
                {
                    if (!linkBySooId.TryGetValue(sooId, out var outIds)) continue;
                    foreach (var outId in outIds)
                    {
                        if (svcOutById.TryGetValue(outId, out var sOut) && svcLinesByOut.TryGetValue(outId, out var sLines))
                        {
                            var match = sLines.Where(l => string.Equals(l.PartCode.Trim(), rp.PartCode.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                            if (match.Count > 0)
                            {
                                respQty += match.Sum(m => m.Quantity);
                                if (string.IsNullOrEmpty(outTimeStr))
                                    outTimeStr = (sOut.StockOutDate ?? sOut.CreatedAt).ToString("yyyy-MM-dd");
                            }
                        }
                        if (partOutById.TryGetValue(outId, out var pOut) && partLinesByOut.TryGetValue(outId, out var pLines))
                        {
                            var match = pLines.Where(l => string.Equals(l.PartCode.Trim(), rp.PartCode.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                            if (match.Count > 0)
                            {
                                respQty += match.Sum(m => m.Quantity);
                                if (string.IsNullOrEmpty(outTimeStr))
                                    outTimeStr = pOut.StockOutDate.ToString("yyyy-MM-dd");
                            }
                        }
                    }
                }
            }

            var reqQty = rp.NeedQty;
            var notRespQty = Math.Max(0m, reqQty - respQty);
            if (notRespQty == 0m && reqQty > 0m)
            {
                respPartCount++;
                respondedRoIds.Add(ro.Id);
            }

            if (respNorm == "YES" && notRespQty != 0m) continue;
            if (respNorm == "NO" && notRespQty <= 0m) continue;

            allEvaluated.Add(new AbilitySupplyRow(
                allEvaluated.Count + 1, outTimeStr, ro.Id, ro.RONo, ro.LicensePlate,
                part?.PartID ?? rp.PartCode, rp.PartCode, pVie, part?.Unit ?? rp.Unit ?? "",
                Math.Round(reqQty, 2), Math.Round(respQty, 2), Math.Round(notRespQty, 2)));
        }

        var totalReqParts = totalFilteredReqParts;
        var rateByPart = $"{respPartCount}/{totalReqParts}";
        var rateByRo = $"{respondedRoIds.Count}/{distinctRoIds.Count}";

        var srcMethod = isWh
            ? "Rpt_AbilitySupplyParts_WH (BizCarSv.Inventory.Report.cs:8183)"
            : "Rpt_AbilitySupplyParts (BizCarSv.Inventory.Report.cs:7503)";
        return (null, new AbilitySupplyResponse(
            srcMethod, isWh, mStart.ToString("yyyy-MM"), respNorm,
            totalReqParts, respPartCount, rateByPart,
            distinctRoIds.Count, respondedRoIds.Count, rateByRo,
            allEvaluated.Count, allEvaluated));
    }

    // =========================================================================
    // W9-5: Phụ tùng chậm luân chuyển
    // =========================================================================

    private sealed record SlowRotationPartRow(
        int Index, string DealerCode, string PartID, string PartCode, string VieName,
        string Unit, string StockInDate, string StockOutDate, string TransactionDate, int RotationTime);

    private sealed record SlowRotationPartResponse(
        string SourceMethod, bool CheckWH, int Count, List<SlowRotationPartRow> Items);

    private static async Task<(IResult? err, SlowRotationPartResponse? data)> ExecuteSlowRotationPartsAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, string? partCode, string? vieName,
        int? rotationTimeFrom, int? rotationTimeTo,
        DateTime? tradingDateFrom, DateTime? tradingDateTo,
        bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var errCode = isWh ? "ErrCarSv_WH.Rpt_SlowRotationParts_WH" : "ErrCarSv.Rpt_SlowRotationParts";
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        if (tradingDateFrom.HasValue && tradingDateTo.HasValue && tradingDateFrom.Value.Date > tradingDateTo.Value.Date)
            return (Results.BadRequest(new { error = errCode, message = "Ngày giao dịch từ không được lớn hơn đến ngày!" }), null);
        if (rotationTimeFrom.HasValue && rotationTimeTo.HasValue && rotationTimeFrom.Value > rotationTimeTo.Value)
            return (Results.BadRequest(new { error = errCode, message = "Số ngày chậm luân chuyển từ không được lớn hơn đến!" }), null);

        var pCodeClean = Clean(partCode);
        var vieClean = Clean(vieName);
        var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1").AsNoTracking().ToListAsync();

        var svcIns = await db.ServiceStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToListAsync();
        var svcInLines = await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var partIns = await db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToListAsync();
        var partInLines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).ToListAsync();

        var svcOuts = await db.ServiceStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3").AsNoTracking().ToListAsync();
        var svcOutLines = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId).ToListAsync();
        var partOuts = await db.PartStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3").ToListAsync();
        var partOutLines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId).ToListAsync();

        var ssiById = svcIns.ToDictionary(s => s.Id);
        var psiById = partIns.ToDictionary(s => s.Id);
        var ssoById = svcOuts.ToDictionary(s => s.Id);
        var psoById = partOuts.ToDictionary(s => s.Id);

        var maxInByPart = new Dictionary<(string dl, string key), DateTime>();
        var maxOutByPart = new Dictionary<(string dl, string key), DateTime>();

        void SetMax(Dictionary<(string dl, string key), DateTime> map, string dl, string? pid, string pCode, DateTime dt)
        {
            var d = dl.Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(pid))
            {
                var k1 = (d, pid.Trim().ToUpperInvariant());
                if (!map.TryGetValue(k1, out var cur) || dt > cur) map[k1] = dt;
            }
            var k2 = (d, pCode.Trim().ToUpperInvariant());
            if (!map.TryGetValue(k2, out var cur2) || dt > cur2) map[k2] = dt;
        }

        foreach (var ln in svcInLines)
            if (ssiById.TryGetValue(ln.ServiceStockInId, out var h))
                SetMax(maxInByPart, Clean(h.DealerCode) ?? "", ln.PartID, ln.PartCode, h.StockInDate ?? h.CreatedAt);
        foreach (var ln in partInLines)
            if (psiById.TryGetValue(ln.StockInId, out var h))
                SetMax(maxInByPart, Clean(h.DealerCode) ?? "", ln.PartID, ln.PartCode, h.StockInDate);
        foreach (var ln in svcOutLines)
            if (ssoById.TryGetValue(ln.ServiceStockOutId, out var h))
                SetMax(maxOutByPart, Clean(h.DealerCode) ?? "", ln.PartID, ln.PartCode, h.StockOutDate ?? h.CreatedAt);
        foreach (var ln in partOutLines)
            if (psoById.TryGetValue(ln.StockOutId, out var h))
                SetMax(maxOutByPart, Clean(h.DealerCode) ?? "", ln.PartID, ln.PartCode, h.StockOutDate);

        var today = DateTime.Today;
        var items = new List<SlowRotationPartRow>();

        foreach (var p in parts.OrderBy(x => x.PartCode).ThenBy(x => x.DealerCode))
        {
            var dl = Clean(p.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            if (pCodeClean is not null && !string.Equals(p.PartCode.Trim(), pCodeClean, StringComparison.OrdinalIgnoreCase)) continue;
            if (vieClean is not null && !string.Equals((p.PartName ?? "").Trim(), vieClean, StringComparison.OrdinalIgnoreCase)) continue;

            var dlKey = dl.ToUpperInvariant();
            var pid = Clean(p.PartID) ?? p.PartCode;
            DateTime? lastIn = maxInByPart.TryGetValue((dlKey, pid.ToUpperInvariant()), out var i1) ? i1
                : (maxInByPart.TryGetValue((dlKey, p.PartCode.Trim().ToUpperInvariant()), out var i2) ? i2 : null);
            DateTime? lastOut = maxOutByPart.TryGetValue((dlKey, pid.ToUpperInvariant()), out var o1) ? o1
                : (maxOutByPart.TryGetValue((dlKey, p.PartCode.Trim().ToUpperInvariant()), out var o2) ? o2 : null);

            DateTime? txDate = (lastIn, lastOut) switch
            {
                (not null, not null) => lastOut.Value > lastIn.Value ? lastOut : lastIn,
                (not null, null) => lastIn,
                (null, not null) => lastOut,
                _ => null
            };
            if (!txDate.HasValue) continue;

            if (tradingDateFrom.HasValue && txDate.Value.Date < tradingDateFrom.Value.Date) continue;
            if (tradingDateTo.HasValue && txDate.Value.Date > tradingDateTo.Value.Date) continue;

            var rotDays = Math.Max(0, (today - txDate.Value.Date).Days);
            if (rotationTimeFrom.HasValue && rotDays < rotationTimeFrom.Value) continue;
            if (rotationTimeTo.HasValue && rotDays > rotationTimeTo.Value) continue;

            items.Add(new SlowRotationPartRow(
                items.Count + 1, dl, pid, p.PartCode, p.PartName ?? "", p.Unit ?? "",
                lastIn?.ToString("yyyy-MM-dd") ?? "", lastOut?.ToString("yyyy-MM-dd") ?? "",
                txDate.Value.ToString("yyyy-MM-dd"), rotDays));
        }

        items = items.OrderByDescending(x => x.RotationTime).ThenBy(x => x.PartCode)
            .Select((x, i) => x with { Index = i + 1 }).ToList();

        var srcMethod = isWh
            ? "Rpt_SlowRotationParts_WH (BizCarSv.Inventory.Report.cs:9721)"
            : "Rpt_SlowRotationParts (BizCarSv.Inventory.Report.cs:9431)";
        return (null, new SlowRotationPartResponse(srcMethod, isWh, items.Count, items));
    }

    // =========================================================================
    // W9-6: Tổng hợp công nợ khách hàng
    // =========================================================================

    private sealed record TotalCusDebitRow(
        int Index, string DealerCode, string CusID, string CusName, string Phone,
        string GroupName, string GroupNo, string GroupAddress,
        decimal Tgd, decimal Pst, decimal Psg, decimal Tgc);

    private sealed record TotalCusDebitResponse(
        string SourceMethod, bool CheckWH, int Count,
        decimal TotalTgd, decimal TotalPst, decimal TotalPsg, decimal TotalTgc,
        List<TotalCusDebitRow> Items);

    private static async Task<(IResult? err, TotalCusDebitResponse? data)> ExecuteTotalCusDebitAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        DateTime? fromDate, DateTime? toDate, string? dealerCode,
        bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var errCode = isWh ? "ErrCarSv_WH.Ser_InvReportCusDebitRpt_WH" : "ErrCarSv.Ser_InvReportCusDebitRpt";
        if (!fromDate.HasValue || !toDate.HasValue)
            return (Results.BadRequest(new { error = errCode, message = "Ngày xem báo cáo không hợp lệ (chưa nhập từ/đến ngày)!" }), null);
        if (toDate.Value.Date < fromDate.Value.Date)
            return (Results.BadRequest(new { error = errCode, message = "Từ ngày không được lớn hơn đến ngày!" }), null);

        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (string.Equals(reqDealer, "All", StringComparison.OrdinalIgnoreCase)) reqDealer = null;
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        var dtFrom = fromDate.Value.Date;
        var dtTo = toDate.Value.Date.AddDays(1).AddTicks(-1);

        var customers = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var groups = await db.CustomerGroups.Where(g => g.OrgId == t.OrgId).ToListAsync();
        var groupMembers = await db.CustomerGroupMembers.Where(m => m.OrgId == t.OrgId).ToListAsync();
        var debits = await db.CusDebits.Where(d => d.OrgId == t.OrgId && d.DebitType == "1").ToListAsync();
        var pays = await db.CusDebitPayments.Where(p => p.OrgId == t.OrgId).ToListAsync();

        var groupById = groups.ToDictionary(g => g.Id);
        var groupByCus = new Dictionary<(string dl, string cus), CustomerGroup>();
        foreach (var gm in groupMembers)
        {
            if (groupById.TryGetValue(gm.CustomerGroupId, out var grp) && !string.IsNullOrWhiteSpace(gm.CusId))
            {
                var gdl = (Clean(grp.DealerCode) ?? "").ToUpperInvariant();
                groupByCus[(gdl, gm.CusId.Trim().ToUpperInvariant())] = grp;
            }
        }

        var debById = debits.ToDictionary(d => d.Id);
        var cusByCode = customers
            .Where(c => effDealer is null || string.Equals(Clean(c.DealerCode), effDealer, StringComparison.OrdinalIgnoreCase))
            .GroupBy(c => $"{(Clean(c.DealerCode) ?? "").ToUpperInvariant()}|{c.CusCode.Trim().ToUpperInvariant()}")
            .ToDictionary(g => g.Key, g => g.First());

        var debBefore = new Dictionary<(string dl, string cus), decimal>();
        var debInPeriod = new Dictionary<(string dl, string cus), decimal>();
        var payBefore = new Dictionary<(string dl, string cus), decimal>();
        var payInPeriod = new Dictionary<(string dl, string cus), decimal>();
        var fallbackName = new Dictionary<(string dl, string cus), string>();

        foreach (var d in debits)
        {
            var dl = (Clean(d.DealerCode) ?? "").ToUpperInvariant();
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            var cus = (Clean(d.CusId) ?? Clean(d.CusName) ?? "").ToUpperInvariant();
            if (string.IsNullOrEmpty(cus)) continue;
            if (!string.IsNullOrWhiteSpace(d.CusName)) fallbackName[(dl, cus)] = d.CusName!;
            var dt = d.DebitDate ?? d.CreatedAt;
            if (dt < dtFrom)
                debBefore[(dl, cus)] = debBefore.GetValueOrDefault((dl, cus)) + d.DebitAmount;
            else if (dt <= dtTo)
                debInPeriod[(dl, cus)] = debInPeriod.GetValueOrDefault((dl, cus)) + d.DebitAmount;
        }

        foreach (var p in pays)
        {
            if (!debById.TryGetValue(p.CusDebitId, out var deb)) continue;
            var dl = (Clean(p.DealerCode) ?? Clean(deb.DealerCode) ?? "").ToUpperInvariant();
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            var cus = (Clean(deb.CusId) ?? Clean(deb.CusName) ?? "").ToUpperInvariant();
            if (string.IsNullOrEmpty(cus)) continue;
            var dt = p.PayDate ?? p.CreatedAt;
            if (dt < dtFrom)
                payBefore[(dl, cus)] = payBefore.GetValueOrDefault((dl, cus)) + p.PaymentAmount;
            else if (dt <= dtTo)
                payInPeriod[(dl, cus)] = payInPeriod.GetValueOrDefault((dl, cus)) + p.PaymentAmount;
        }

        var allKeys = new HashSet<(string dl, string cus)>();
        foreach (var k in debBefore.Keys) allKeys.Add(k);
        foreach (var k in debInPeriod.Keys) allKeys.Add(k);
        foreach (var k in payBefore.Keys) allKeys.Add(k);
        foreach (var k in payInPeriod.Keys) allKeys.Add(k);

        var items = new List<TotalCusDebitRow>();
        decimal totTgd = 0m, totPst = 0m, totPsg = 0m, totTgc = 0m;

        foreach (var k in allKeys.OrderBy(x => x.dl).ThenBy(x => x.cus))
        {
            var tgd = debBefore.GetValueOrDefault(k) - payBefore.GetValueOrDefault(k);
            var pst = debInPeriod.GetValueOrDefault(k);
            var psg = payInPeriod.GetValueOrDefault(k);
            var tgc = tgd + pst - psg;

            cusByCode.TryGetValue($"{k.dl}|{k.cus}", out var cObj);
            var cCodeKey = (cObj?.CusCode ?? k.cus).Trim().ToUpperInvariant();
            if (!groupByCus.TryGetValue((k.dl, cCodeKey), out var grp))
                groupByCus.TryGetValue(("", cCodeKey), out grp);

            var cName = cObj?.CusName ?? fallbackName.GetValueOrDefault(k, k.cus);
            var phone = cObj?.Tel ?? cObj?.Mobile ?? "";
            var gName = grp?.GroupName ?? cName;
            var gNo = grp?.GroupNo ?? "";
            var gAddr = grp?.Address ?? cObj?.Address ?? "";

            totTgd += tgd; totPst += pst; totPsg += psg; totTgc += tgc;
            items.Add(new TotalCusDebitRow(
                items.Count + 1, k.dl, cObj?.CusCode ?? k.cus, cName, phone, gName, gNo, gAddr,
                Math.Round(tgd, 2), Math.Round(pst, 2), Math.Round(psg, 2), Math.Round(tgc, 2)));
        }

        var srcMethod = isWh
            ? "Ser_InvReportCusDebitRpt_WH (BizCarSv.WH.cs:9916)"
            : "Ser_InvReportCusDebitRpt (BizCarSv.Service.Report.cs:1923)";
        return (null, new TotalCusDebitResponse(
            srcMethod, isWh, items.Count,
            Math.Round(totTgd, 2), Math.Round(totPst, 2), Math.Round(totPsg, 2), Math.Round(totTgc, 2),
            items));
    }

    // =========================================================================
    // W9-7: Chênh lệch giá trên báo giá / xuất kho
    // =========================================================================

    private sealed record RoVarianceCostRow(
        int Index, string DealerCode, string RoNo, string CheckInDate, string ActualDeliveryDate,
        string PlateNo, string ModelName, string SpIndex, string SpIndexName,
        string PaSeCode, string PaSeName, decimal? Quantity, decimal Factor,
        decimal GiaBan, decimal VatBan, decimal GiaChuan, decimal VatChuan,
        decimal TriGia01, decimal ChenhLech, string Creator);

    private sealed record RoVarianceCostResponse(
        string SourceMethod, bool CheckWH, bool CheckStockOut, int Count,
        decimal TotalTriGia, decimal TotalChenhLech, List<RoVarianceCostRow> Items);

    private static async Task<(IResult? err, RoVarianceCostResponse? data)> ExecuteRoVarianceCostAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        DateTime? fromDate, DateTime? toDate, string? dealerCode, string? plateNo, string? roNo,
        bool checkStockOut, bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var errCode = isWh ? "ErrCarSv_WH.Ser_ReportRoVarianceCost_WH" : "ErrCarSv.Ser_ReportRoVarianceCost";
        if (!fromDate.HasValue || !toDate.HasValue)
            return (Results.BadRequest(new { error = errCode, message = "Phải nhập khoảng ngày báo cáo!" }), null);
        if (toDate.Value.Date < fromDate.Value.Date)
            return (Results.BadRequest(new { error = errCode, message = "Từ ngày không được lớn hơn đến ngày!" }), null);

        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        var dtFrom = fromDate.Value.Date;
        var dtTo = toDate.Value.Date.AddDays(1).AddTicks(-1);
        var plateFilter = Clean(plateNo);
        var roFilter = Clean(roNo);

        var (partByCode, partById) = await LoadPartMapsAsync(db, t.OrgId);
        var items = new List<RoVarianceCostRow>();

        if (!checkStockOut)
        {
            var ros = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId && r.Status == "FNS")
                .AsNoTracking().ToListAsync();
            ros = ros.Where(r =>
            {
                if (effDealer is not null && !string.Equals(Clean(r.DealerCode), effDealer, StringComparison.OrdinalIgnoreCase)) return false;
                if (!r.CheckInDate.HasValue || r.CheckInDate.Value < dtFrom || r.CheckInDate.Value > dtTo) return false;
                if (!r.ActualDeliveryDate.HasValue || r.ActualDeliveryDate.Value < dtFrom || r.ActualDeliveryDate.Value > dtTo) return false;
                if (plateFilter is not null && !(r.LicensePlate ?? "").Contains(plateFilter, StringComparison.OrdinalIgnoreCase)) return false;
                var bgRo = "BG-" + r.RONo;
                if (roFilter is not null && !bgRo.Contains(roFilter, StringComparison.OrdinalIgnoreCase) && !r.RONo.Contains(roFilter, StringComparison.OrdinalIgnoreCase)) return false;
                return true;
            }).ToList();

            var roIds = ros.Select(r => r.Id).ToHashSet();
            var roById = ros.ToDictionary(r => r.Id);
            var roSvcs = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && roIds.Contains(s.RoId)).ToListAsync();
            var roParts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && roIds.Contains(p.RoId)).ToListAsync();
            var mstSvcs = await db.ServiceMstServices.Where(s => s.OrgId == t.OrgId).ToListAsync();
            var svcCars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).ToListAsync();
            var svcModels = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var svcByKey = mstSvcs.GroupBy(s => $"{(Clean(s.DealerCode) ?? "").ToUpperInvariant()}|{s.SerCode.Trim().ToUpperInvariant()}")
                .ToDictionary(g => g.Key, g => g.First());
            var carByPlate = svcCars.Where(c => !string.IsNullOrWhiteSpace(c.PlateNo))
                .GroupBy(c => $"{(Clean(c.DealerCode) ?? "").ToUpperInvariant()}|{c.PlateNo!.Trim().ToUpperInvariant()}")
                .ToDictionary(g => g.Key, g => g.First());
            var modelByCode = svcModels.GroupBy(m => m.ModelCode.Trim().ToUpperInvariant())
                .ToDictionary(g => g.Key, g => g.First().ModelName ?? "");

            foreach (var sv in roSvcs)
            {
                if (!roById.TryGetValue(sv.RoId, out var ro)) continue;
                var dl = Clean(ro.DealerCode) ?? "";
                svcByKey.TryGetValue($"{dl.ToUpperInvariant()}|{sv.SerCode.Trim().ToUpperInvariant()}", out var std);
                std ??= svcByKey.GetValueOrDefault($"|{sv.SerCode.Trim().ToUpperInvariant()}");
                var giaChuan = std?.Price ?? sv.Price;
                var vatChuan = std?.Vat ?? sv.Vat;
                var triGia = sv.Price * sv.Factor * (1m + sv.Vat * 0.01m);
                var stdTotal = giaChuan * (1m + vatChuan * 0.01m);
                var diff = triGia - stdTotal;

                carByPlate.TryGetValue($"{dl.ToUpperInvariant()}|{(ro.LicensePlate ?? "").Trim().ToUpperInvariant()}", out var car);
                var mName = car?.ModelCode is not null ? modelByCode.GetValueOrDefault(car.ModelCode.Trim().ToUpperInvariant(), car.ModelCode) : "";

                items.Add(new RoVarianceCostRow(
                    0, dl, "BG-" + ro.RONo, ro.CheckInDate?.ToString("yyyy-MM-dd") ?? "",
                    ro.ActualDeliveryDate?.ToString("yyyy-MM-dd") ?? "", ro.LicensePlate, mName,
                    "1", "Công lao động", sv.SerCode, sv.SerName ?? std?.SerName ?? "",
                    null, sv.Factor, sv.Price, sv.Vat, giaChuan, vatChuan,
                    Math.Round(triGia, 0), Math.Round(diff, 0), ro.Creator ?? ""));
            }

            foreach (var pt in roParts)
            {
                if (!roById.TryGetValue(pt.RoId, out var ro)) continue;
                var dl = Clean(ro.DealerCode) ?? "";
                var std = FindPart(partByCode, partById, dl, null, pt.PartCode);
                var giaChuan = std?.Price ?? pt.UnitPrice;
                var vatChuan = std?.VAT ?? pt.Vat;
                var triGia = pt.UnitPrice * pt.NeedQty * pt.Factor * (1m + pt.Vat * 0.01m);
                var stdTotal = giaChuan * pt.NeedQty * (1m + vatChuan * 0.01m);
                var diff = triGia - stdTotal;

                carByPlate.TryGetValue($"{dl.ToUpperInvariant()}|{(ro.LicensePlate ?? "").Trim().ToUpperInvariant()}", out var car);
                var mName = car?.ModelCode is not null ? modelByCode.GetValueOrDefault(car.ModelCode.Trim().ToUpperInvariant(), car.ModelCode) : "";

                items.Add(new RoVarianceCostRow(
                    0, dl, "BG-" + ro.RONo, ro.CheckInDate?.ToString("yyyy-MM-dd") ?? "",
                    ro.ActualDeliveryDate?.ToString("yyyy-MM-dd") ?? "", ro.LicensePlate, mName,
                    "2", "Phụ tùng", pt.PartCode, pt.PartName ?? std?.PartName ?? "",
                    pt.NeedQty == 0m ? null : pt.NeedQty, pt.Factor, pt.UnitPrice, pt.Vat, giaChuan, vatChuan,
                    Math.Round(triGia, 0), Math.Round(diff, 0), ro.Creator ?? ""));
            }
        }
        else
        {
            var sOuts = await db.ServiceStockOuts
                .Where(s => s.OrgId == t.OrgId && s.StockOutType == "2")
                .AsNoTracking().ToListAsync();
            sOuts = sOuts.Where(s =>
            {
                if (effDealer is not null && !string.Equals(Clean(s.DealerCode), effDealer, StringComparison.OrdinalIgnoreCase)) return false;
                var d = s.StockOutDate ?? s.CreatedAt;
                return d >= dtFrom && d <= dtTo;
            }).ToList();
            var soById = sOuts.ToDictionary(s => s.Id);
            var soIds = soById.Keys.ToHashSet();
            var soLines = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId && soIds.Contains(l.ServiceStockOutId)).AsNoTracking().ToListAsync();

            foreach (var ln in soLines)
            {
                if (!soById.TryGetValue(ln.ServiceStockOutId, out var hdr)) continue;
                var dl = Clean(hdr.DealerCode) ?? "";
                var std = FindPart(partByCode, partById, dl, ln.PartID, ln.PartCode);
                var giaChuan = ln.PartPrice ?? std?.Price ?? ln.Price;
                var vatChuan = ln.PartVAT ?? std?.VAT ?? ln.Vat;
                var triGia = ln.Price * ln.Quantity * (1m + ln.Vat * 0.01m);
                var stdTotal = giaChuan * ln.Quantity * (1m + vatChuan * 0.01m);
                var diff = triGia - stdTotal;

                items.Add(new RoVarianceCostRow(
                    0, dl, hdr.StockOutNo, (hdr.StockOutDate ?? hdr.CreatedAt).ToString("yyyy-MM-dd"),
                    "", "", "", "1", "Xuất kho", ln.PartCode, ln.PartName ?? std?.PartName ?? "",
                    ln.Quantity == 0m ? null : ln.Quantity, 1m, ln.Price, ln.Vat, giaChuan, vatChuan,
                    Math.Round(triGia, 0), Math.Round(diff, 0), Clean(ln.LogLUBy) ?? hdr.UserCode ?? ""));
            }
        }

        items = items.OrderBy(x => x.RoNo).ThenBy(x => x.SpIndex).Select((x, i) => x with { Index = i + 1 }).ToList();
        var totTriGia = items.Sum(x => x.TriGia01);
        var totDiff = items.Sum(x => x.ChenhLech);
        var srcMethod = checkStockOut
            ? (isWh ? "Ser_Inv_StockOutOrderStockOut_WH (BizCarSv.WH.cs)" : "Ser_Inv_StockOutOrderStockOut (BizCarSv.Service.Report.cs:5279)")
            : (isWh ? "Ser_ReportRoVarianceCost_WH (BizCarSv.WH.cs:6088)" : "Ser_ReportRoVarianceCost (BizCarSv.Service.Report.cs:5041)");

        return (null, new RoVarianceCostResponse(srcMethod, isWh, checkStockOut, items.Count, totTriGia, totDiff, items));
    }

    // =========================================================================
    // W9-8: Tần suất xe vào làm dịch vụ
    // =========================================================================

    private sealed record VehicleFreqSummaryRow(
        int Index, string DealerCode, string PlateNo, string FrameNo, string CusName, int CheckInCount);

    private sealed record VehicleFreqDetailRow(
        int Index, string DealerCode, string RoNo, string CusName, string PlateNo, string FrameNo,
        string ModelName, string Km, string Creator, string CheckInDate, string ActualDeliveryDate, string CusRequest);

    private sealed record VehicleFreqResponse(
        string SourceMethod, bool CheckWH, int TotalRo, int TotalCar, int RepeatCarCount,
        List<VehicleFreqSummaryRow> Summary, List<VehicleFreqDetailRow> Details);

    private static async Task<(IResult? err, VehicleFreqResponse? data)> ExecuteVehicleServiceFrequencyAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        DateTime? fromDate, DateTime? toDate, string? dealerCode,
        bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var errDateCode = isWh
            ? "ErrCarSv.Rpt_Vehicle_Service_Frequency_WH_InvalidCheckInDateConditionList"
            : "ErrCarSv.Rpt_Vehicle_Service_Frequency_InvalidCheckInDateConditionList";
        if (!fromDate.HasValue || !toDate.HasValue)
            return (Results.BadRequest(new { error = errDateCode, message = "Phải nhập khoảng ngày Check-in!" }), null);
        if (toDate.Value.Date < fromDate.Value.Date)
            return (Results.BadRequest(new { error = errDateCode, message = "Từ ngày Check-in không được lớn hơn đến ngày!" }), null);

        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        var dtFrom = fromDate.Value.Date;
        var dtTo = toDate.Value.Date.AddDays(1).AddTicks(-1);

        var ros = await db.RepairOrders
            .Where(r => r.OrgId == t.OrgId && r.Status == "FNS" && r.CheckInDate != null && r.CheckInDate >= dtFrom && r.CheckInDate <= dtTo)
            .AsNoTracking().ToListAsync();
        if (effDealer is not null)
            ros = ros.Where(r => string.Equals(Clean(r.DealerCode), effDealer, StringComparison.OrdinalIgnoreCase)).ToList();

        var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).ToListAsync();
        var carByPlate = cars.Where(c => !string.IsNullOrWhiteSpace(c.PlateNo))
            .GroupBy(c => $"{(Clean(c.DealerCode) ?? "").ToUpperInvariant()}|{c.PlateNo!.Trim().ToUpperInvariant()}")
            .ToDictionary(g => g.Key, g => g.First());
        var modelByCode = models.GroupBy(m => m.ModelCode.Trim().ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.First().ModelName ?? "");

        var roPlates = ros.Where(r => !string.IsNullOrWhiteSpace(r.LicensePlate)).ToList();
        var totalRo = ros.Count;
        var totalCar = roPlates.Select(r => $"{(Clean(r.DealerCode) ?? "").ToUpperInvariant()}|{r.LicensePlate.Trim().ToUpperInvariant()}").Distinct().Count();

        var grouped = roPlates
            .GroupBy(r => (dl: (Clean(r.DealerCode) ?? "").ToUpperInvariant(), plate: r.LicensePlate.Trim().ToUpperInvariant()))
            .Where(g => g.Count() >= 2)
            .OrderBy(g => g.Key.dl)
            .ThenByDescending(g => g.Count())
            .ToList();

        var repeatKeys = grouped.Select(g => g.Key).ToHashSet();
        var summary = grouped.Select((g, i) =>
        {
            var first = g.OrderBy(r => r.CheckInDate).First();
            carByPlate.TryGetValue($"{g.Key.dl}|{g.Key.plate}", out var c);
            return new VehicleFreqSummaryRow(
                i + 1, first.DealerCode ?? "", first.LicensePlate,
                c?.FrameNo ?? first.Vin ?? "", first.CusName ?? "", g.Count());
        }).ToList();

        var details = roPlates
            .Where(r => repeatKeys.Contains(((Clean(r.DealerCode) ?? "").ToUpperInvariant(), r.LicensePlate.Trim().ToUpperInvariant())))
            .OrderBy(r => r.DealerCode).ThenBy(r => r.LicensePlate).ThenBy(r => r.CheckInDate)
            .Select((r, i) =>
            {
                var rdl = (Clean(r.DealerCode) ?? "").ToUpperInvariant();
                carByPlate.TryGetValue($"{rdl}|{r.LicensePlate.Trim().ToUpperInvariant()}", out var c);
                var mName = c?.ModelCode is not null ? modelByCode.GetValueOrDefault(c.ModelCode.Trim().ToUpperInvariant(), c.ModelCode) : "";
                return new VehicleFreqDetailRow(
                    i + 1, r.DealerCode ?? "", "BG-" + r.RONo, r.CusName ?? "", r.LicensePlate,
                    c?.FrameNo ?? r.Vin ?? "", mName, r.Km ?? "", r.Creator ?? "",
                    r.CheckInDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    r.ActualDeliveryDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    r.CusRequest ?? "");
            }).ToList();

        var srcMethod = isWh
            ? "Rpt_Vehicle_Service_Frequency_WH (BizCarSv.Service.Report.cs:6852)"
            : "Rpt_Vehicle_Service_Frequency (BizCarSv.Service.Report.cs:6617)";
        return (null, new VehicleFreqResponse(srcMethod, isWh, totalRo, totalCar, summary.Count, summary, details));
    }

    // =========================================================================
    // W9-9: Báo cáo KPI xưởng dịch vụ
    // =========================================================================

    private sealed record ReportKpiRow(
        int Index, string DealerCode, string DealerName, string DateReport, int RptMonth, string RptMonthText, string Status,
        decimal EmployeeNumber, decimal CavityNumber, decimal UnitPrice, decimal WorkHourKTV,
        decimal CountCarService, decimal CountBDD, decimal CountSCC, decimal CountSCD, decimal CountSCS, decimal CountPDI, decimal CountSPK,
        decimal ServiceAmount, decimal AllPartAmount,
        decimal CarPerAdviserDay, decimal LaborProductivity, decimal ServiceProductivity, decimal EmploymentRate);

    private sealed record ReportKpiResponse(string SourceMethod, bool CheckWH, string Mode, int Count, List<ReportKpiRow> Items);

    private static async Task<(IResult? err, ReportKpiResponse? data)> ExecuteReportKpiAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, int? year, int? month, string? mode, string? status,
        bool isWh, string? userDealerCode)
    {
        var errNs = isWh ? "ErrCarSv_WH" : "ErrCarSv";
        var modeNorm = (Clean(mode) ?? "KPI").ToUpperInvariant();
        var errCode = modeNorm == "REAL"
            ? (isWh ? "ErrCarSv_WH.Report_KPIGet_Real_WH" : "ErrCarSv.Report_KPIGet_Real")
            : (isWh ? "ErrCarSv_WH.Report_KPIGet_WH" : "ErrCarSv.Report_KPIGet");

        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, errNs) is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        if (modeNorm == "REAL" && isHtc && string.IsNullOrWhiteSpace(effDealer))
            return (Results.BadRequest(new { error = errCode, message = "Chế độ lấy số liệu thực tế (REAL) tại HTC phải chọn đại lý!" }), null);
        if (month.HasValue && (month.Value < 1 || month.Value > 12))
            return (Results.BadRequest(new { error = errCode, message = "Tháng báo cáo phải nằm trong khoảng 1..12!" }), null);

        var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToDictionaryAsync(d => d.DealerCode.ToUpperInvariant(), d => d.DealerName);
        var stFilter = Clean(status);
        var items = new List<ReportKpiRow>();

        if (modeNorm == "REAL")
        {
            var targetDl = effDealer!;
            var targetDlUp = targetDl.ToUpperInvariant();
            var targetYr = year ?? DateTime.UtcNow.Year;
            var targetMonths = month.HasValue ? new List<int> { month.Value } : Enumerable.Range(1, 12).ToList();

            var mstParams = await db.MstParams.Where(p => p.OrgId == t.OrgId && (p.DealerCode == targetDl || p.DealerCode == null)).AsNoTracking().ToListAsync();
            decimal GetParam(string code) => decimal.TryParse(
                mstParams.Where(p => string.Equals(p.ParamCode, code, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(p => !string.IsNullOrWhiteSpace(p.DealerCode)).FirstOrDefault()?.ParamValue,
                NumberStyles.Any, CultureInfo.InvariantCulture, out var pv) ? pv : 0m;
            var unitPrice = GetParam("UnitPriceBDN") + GetParam("UnitPriceSCC") + GetParam("UnitPriceSCD") + GetParam("UnitPriceSCS");

            var allEngineers = await db.ServiceEngineers.Where(e => e.OrgId == t.OrgId && e.DealerCode == targetDl && e.IsActive == "1").AsNoTracking().ToListAsync();
            var allCavities = await db.Cavities.Where(c => c.OrgId == t.OrgId && c.DealerCode == targetDl && (c.FlagActive == "1" || c.FlagActive == null)).ToListAsync();
            var allRos = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.DealerCode == targetDl && r.Status == "FNS" && r.ActualDeliveryDate != null).ToListAsync();
            var roIdsAll = allRos.Select(r => r.Id).ToHashSet();
            var allSvcs = roIdsAll.Count == 0 ? new() : await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && roIdsAll.Contains(s.RoId)).ToListAsync();
            var allParts = roIdsAll.Count == 0 ? new() : await db.RoPartItems.Where(p => p.OrgId == t.OrgId && roIdsAll.Contains(p.RoId)).ToListAsync();
            var sOuts = await db.ServiceStockOuts.Where(s => s.OrgId == t.OrgId && s.DealerCode == targetDl && s.Status == "3" && s.StockOutType == "2").ToListAsync();
            var soIdsAll = sOuts.Select(s => s.Id).ToHashSet();
            var soLines = soIdsAll.Count == 0 ? new() : await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId && soIdsAll.Contains(l.ServiceStockOutId)).ToListAsync();

            foreach (var mo in targetMonths)
            {
                var pStart = new DateTime(targetYr, mo, 1);
                var pEnd = pStart.AddMonths(1).AddTicks(-1);

                var mRos = allRos.Where(r => r.ActualDeliveryDate!.Value >= pStart && r.ActualDeliveryDate.Value <= pEnd).ToList();
                var mSoIds = sOuts.Where(s => { var d = s.StockOutDate ?? s.CreatedAt; return d >= pStart && d <= pEnd; }).Select(s => s.Id).ToHashSet();
                if (!month.HasValue && mRos.Count == 0 && mSoIds.Count == 0) continue;

                var engs = allEngineers.Where(e =>
                    (!e.StartWorkDate.HasValue && !e.FinishWorkDate.HasValue)
                    || (e.StartWorkDate <= pStart && (!e.FinishWorkDate.HasValue || e.FinishWorkDate >= pEnd))).ToList();
                var cavs = allCavities.Where(c =>
                {
                    DateTime? sd = DateTime.TryParse(c.StartUseDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var sdv) ? sdv : null;
                    DateTime? fd = DateTime.TryParse(c.FinishUseDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var fdv) ? fdv : null;
                    return (!sd.HasValue && !fd.HasValue) || (sd <= pStart && (!fd.HasValue || fd >= pEnd));
                }).ToList();

                var mRoIds = mRos.Select(r => r.Id).ToHashSet();
                var mRoById = mRos.ToDictionary(r => r.Id);
                var mSvcs = allSvcs.Where(s => mRoIds.Contains(s.RoId)).ToList();
                var mParts = allParts.Where(p => mRoIds.Contains(p.RoId)).ToList();
                var mSoLines = soLines.Where(l => mSoIds.Contains(l.ServiceStockOutId)).ToList();

                string NormRoType(RoServiceItem s) => (Clean(s.ROType) ?? Clean(mRoById[s.RoId].ROType) ?? "").ToUpperInvariant();
                int CountType(string rt) => mSvcs.Where(s => NormRoType(s) == rt).Select(s => s.RoId).Distinct().Count();

                var cBdd = CountType("BDD"); var cScc = CountType("SCC"); var cScd = CountType("SCD");
                var cScs = CountType("SCS"); var cPdi = CountType("PDI"); var cSpk = CountType("SPK");

                var svcAmt = mSvcs.Where(s => NormRoType(s) is "BDD" or "SCC" or "SCD" or "SCS" or "PDI" or "SPK")
                    .Sum(s => s.Factor * s.Price * (1m + s.Vat * 0.01m));
                var partAmt = mParts.Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1m + p.Vat * 0.01m))
                    + mSoLines.Sum(l => l.Quantity * l.Price * (1m + l.Vat * 0.01m));
                var workHours = mRos.Sum(r => r.TotalActHours ?? 0m);
                if (workHours == 0m) workHours = mSvcs.Sum(s => s.ActManHour ?? 0m);
                var workDays = Math.Max(1, mRos.Select(r => r.ActualDeliveryDate!.Value.Date).Distinct().Count());
                decimal advCnt = engs.Count(e => e.IsEngineer == "0" || string.Equals(e.IsEngineer, "CVDV", StringComparison.OrdinalIgnoreCase));
                decimal ktvCnt = Math.Max(0, engs.Count - advCnt);
                var workHourAvail = Math.Max(1m, ktvCnt * workDays * 8m);

                var carPerAdvDay = advCnt > 0 ? Math.Round(mRos.Count / (advCnt * workDays), 2) : 0m;
                var empRate = ktvCnt > 0 ? Math.Round(workHours / workHourAvail * 100m, 2) : 0m;

                items.Add(new ReportKpiRow(
                    items.Count + 1, targetDl, dealers.GetValueOrDefault(targetDlUp, targetDl),
                    pStart.ToString("yyyy-MM-dd"), mo, $"Tháng {mo}", "REAL",
                    engs.Count, cavs.Count, Math.Round(unitPrice, 2), Math.Round(workHours, 2),
                    mRos.Count, cBdd, cScc, cScd, cScs, cPdi, cSpk,
                    Math.Round(svcAmt, 0), Math.Round(partAmt, 0),
                    carPerAdvDay, empRate, empRate, empRate));
            }
        }
        else
        {
            var kpis = await db.ReportKpis.Where(k => k.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            foreach (var rk in kpis.OrderBy(x => x.DealerCode).ThenBy(x => x.DateReport))
            {
                var dl = Clean(rk.DealerCode) ?? "";
                if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
                if (stFilter is not null && !string.Equals(Clean(rk.Status), stFilter, StringComparison.OrdinalIgnoreCase)) continue;

                var dt = rk.DateReport;
                var rYear = dt?.Year ?? (int.TryParse(rk.RptYear, out var py) ? py : 0);
                var rMonth = dt?.Month ?? (int.TryParse(rk.RptMonth, out var pm) ? pm : 0);
                if (year.HasValue && rYear != year.Value) continue;
                if (month.HasValue && rMonth != month.Value) continue;

                var empNum = (rk.AdvisoryNumber ?? 0m) + (rk.EnginerNumber ?? 0m) + (rk.EnginerBP ?? 0m) + (rk.StaffOrther ?? 0m)
                    + (rk.ServiceTechnicianQty ?? 0m) + (rk.PaintingTechnicianQty ?? 0m) + (rk.SparePartsStaff ?? 0m);
                var cavNum = (rk.CavityRONumber ?? 0m) + (rk.CavityBPNumber ?? 0m) + (rk.CavityParkingNumber ?? 0m)
                    + (rk.CavityMaintainNumber ?? 0m) + (rk.CavityOtherNumber ?? 0m) + (rk.CavityCopperNumber ?? 0m) + (rk.CabinetPaintNumber ?? 0m);
                var unitPrice = (rk.UnitPriceBDN ?? 0m) + (rk.UnitPriceSCC ?? 0m) + (rk.UnitPriceSCD ?? 0m) + (rk.UnitPriceSCS ?? 0m);
                var workHour = (rk.WorkDayQty ?? 0m) + (rk.WorkHourQty ?? 0m) + (rk.WorkHourFeeQty ?? 0m) + (rk.WorkHourActualQty ?? 0m);

                var svcAmt = (rk.ServiceAmountBDDRoRepair ?? 0m) + (rk.ServiceAmountBDDLocal ?? 0m)
                    + (rk.ServiceAmountSCCRoRepair ?? 0m) + (rk.ServiceAmountSCCRoWarranty ?? 0m) + (rk.ServiceAmountSCCRoInsurance ?? 0m) + (rk.ServiceAmountSCCLocal ?? 0m)
                    + (rk.ServiceAmountSCDRoRepair ?? 0m) + (rk.ServiceAmountSCDRoWarranty ?? 0m) + (rk.ServiceAmountSCDRoInsurance ?? 0m) + (rk.ServiceAmountSCDLocal ?? 0m)
                    + (rk.ServiceAmountSCSRoRepair ?? 0m) + (rk.ServiceAmountSCSRoWarranty ?? 0m) + (rk.ServiceAmountSCSRoInsurance ?? 0m) + (rk.ServiceAmountSCSLocal ?? 0m)
                    + (rk.ServiceAmountPDIRoRepair ?? 0m) + (rk.ServiceAmountPDILocal ?? 0m)
                    + (rk.ServiceAmountSPKRoRepair ?? 0m) + (rk.ServiceAmountSPKLocal ?? 0m);

                var partAmt = (rk.PartAmountRoRepair ?? 0m) + (rk.PartAmountRoWarranty ?? 0m) + (rk.PartAmountRoInsurance ?? 0m)
                    + (rk.PartAmountLocal ?? 0m) + (rk.PartAmountShell ?? 0m) + (rk.PartAmountOut ?? 0m) + (rk.ShellAmountOut ?? 0m)
                    + (rk.AccessoryAmountAfterVAT ?? 0m) + (rk.AccessoryAmountOut ?? 0m);

                items.Add(new ReportKpiRow(
                    items.Count + 1, dl, dealers.GetValueOrDefault(dl.ToUpperInvariant(), dl),
                    dt?.ToString("yyyy-MM-dd") ?? $"{rYear:D4}-{rMonth:D2}-01",
                    rMonth, rMonth > 0 ? $"Tháng {rMonth}" : "", rk.Status ?? "",
                    Math.Round(empNum, 2), Math.Round(cavNum, 2), Math.Round(unitPrice, 2), Math.Round(workHour, 2),
                    rk.CountCarService ?? 0m, rk.CountBDD ?? 0m, rk.CountSCC ?? 0m, rk.CountSCD ?? 0m, rk.CountSCS ?? 0m, rk.CountPDI ?? 0m, rk.CountSPK ?? 0m,
                    Math.Round(svcAmt, 2), Math.Round(partAmt, 2),
                    rk.CarPerAdviserDay ?? 0m, rk.LaborProductivity ?? 0m, rk.ServiceProductivity ?? 0m, rk.EmploymentRate ?? 0m));
            }
        }

        var srcMethod = modeNorm == "REAL"
            ? (isWh ? "Report_KPIGet_Real_WH (BizCarSv.WH.cs:17377)" : "Report_KPIGet_Real (BizCarSv.zzzzCode.cs:1777)")
            : (isWh ? "Report_KPIGet_WH (BizCarSv.WH.cs:20029)" : "Report_KPIGet (BizCarSv.zzzzCode.cs:2844)");
        return (null, new ReportKpiResponse(srcMethod, isWh, modeNorm, items.Count, items));
    }

    // =========================================================================
    // W9-10: Pivot lái thử
    // =========================================================================

    private sealed record PivotDriverTestRow(
        int Index, string DealerCode, string DealerName, string DriveTestCode, string DriverTestType, string DriveDate,
        string DriverLicenseNo, string CustomerCode, string CustomerName,
        string DDCIDCardNo, string DDCIDCardType, string DDCEmail, string DDCPhoneNo, string DDCAddress,
        string GenderName, string RangeAgeCode, string RangeAgeName, string ModelCode, string ModelName, string DrvTestPlateNo, int Total);

    private sealed record PivotDriverTestResponse(
        string SourceMethod, bool CheckWH, int Count, List<PivotDriverTestRow> Items);

    private static async Task<(IResult? err, PivotDriverTestResponse? data)> ExecutePivotDriverTestAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        DateTime? fromDate, DateTime? toDate, string? dealerCode,
        bool isWh, string? userDealerCode)
    {
        var errCode = isWh ? "ErrHTC.RptPivot_DlrDriveTest_WH" : "ErrHTC.RptPivot_DlrDriveTest";
        if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
            return (Results.BadRequest(new { error = errCode, message = "Ngày thống kê không hợp lệ (Từ ngày lớn hơn Đến ngày)!" }), null);

        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        var (dtStart, dtEnd) = NormalizeDateRange(fromDate, toDate);
        var drives = await db.DriveTests.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").AsNoTracking().ToListAsync();
        var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").ToDictionaryAsync(d => d.DealerCode.Trim().ToUpperInvariant(), d => d.DealerName);
        var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).ToDictionaryAsync(m => m.ModelCode.Trim().ToUpperInvariant(), m => m.ModelName ?? "");
        var ages = await db.CtmRangeAgeMsts.Where(a => a.OrgId == t.OrgId).ToDictionaryAsync(a => a.RangeAgeCode.Trim().ToUpperInvariant(), a => a.RangeAgeName);
        var custs = await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).ToListAsync();
        var custByCode = custs
            .GroupBy(c => $"{(Clean(c.DealerCode) ?? "").ToUpperInvariant()}|{c.CustomerCode.Trim().ToUpperInvariant()}")
            .ToDictionary(g => g.Key, g => g.First());

        var items = new List<PivotDriverTestRow>();
        foreach (var dt in drives.OrderBy(x => x.DealerCode).ThenBy(x => x.DriveDate))
        {
            var dl = Clean(dt.DealerCode) ?? "";
            if (!dealers.TryGetValue(dl.ToUpperInvariant(), out var dName)) continue;
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            if (dtStart.HasValue && dt.DriveDate < dtStart.Value) continue;
            if (dtEnd.HasValue && dt.DriveDate > dtEnd.Value) continue;

            var cCode = Clean(dt.CustomerCode) ?? "";
            custByCode.TryGetValue($"{dl.ToUpperInvariant()}|{cCode.ToUpperInvariant()}", out var cus);
            var gender = (cus?.Gender ?? "").Trim() switch { "0" => "Nam", "1" => "Nữ", _ => "" };
            var ageCode = Clean(dt.RangeAge) ?? "";
            var ageName = ageCode.Length > 0 ? ages.GetValueOrDefault(ageCode.ToUpperInvariant(), ageCode) : "";
            var modCode = Clean(dt.TestModelCode) ?? "";
            var modName = modCode.Length > 0 ? models.GetValueOrDefault(modCode.ToUpperInvariant(), modCode) : "";

            items.Add(new PivotDriverTestRow(
                items.Count + 1, dl, dName, dt.DriveTestCode, dt.DriverTestType ?? "", dt.DriveDate.ToString("yyyy-MM-dd"),
                dt.DriverLicenseNo, cCode, cus?.FullName ?? dt.CustomerName,
                cus?.IDCardNo ?? "", cus?.IDCardType ?? "", cus?.Email ?? dt.Email ?? "", cus?.PhoneNo ?? dt.PhoneNo ?? "", cus?.Address ?? dt.Address ?? "",
                gender, ageCode, ageName, modCode, modName, dt.DrvTestPlateNo ?? "", 1));
        }

        var srcMethod = isWh
            ? "RptPivot_DlrDriveTest_WH (Biz.HTC.WH.cs:151104)"
            : "RptPivot_DlrDriveTest (FrmPivotDriverTest.cs:67)";
        return (null, new PivotDriverTestResponse(srcMethod, isWh, items.Count, items));
    }

    // =========================================================================
    // W9-11: Báo cáo bảo lãnh
    // =========================================================================

    private sealed record BaocaoBaolanhRow(
        int Index, string GuaranteeNo, string BankGuaranteeNo, string DealerCode, string BankCode, string BankName,
        string DateOpen, string DateEnd, string DateExpired, string GuaranteeStatus,
        int TtAllCount, decimal TtAllValue, int TtActCount, decimal TtActValue,
        int TtEffCount, decimal TtEffValue, decimal TtEffReceived, decimal TtEffRemain, decimal TtDiscountValue);

    private sealed record BaocaoBaolanhDetailRow(
        int Index, string GuaranteeNo, string DealerCode, string CarId, string VIN,
        decimal GrtValue, string DateStart, string DateEnd, string GuaranteeDetailStatus,
        string PaymentNo, decimal PaymentAmount, string PaymentEndDate);

    private sealed record BaocaoBaolanhResponse(
        string SourceMethod, bool CheckWH, int Count,
        decimal TotalAllValue, decimal TotalEffValue, decimal TotalEffReceived, decimal TotalEffRemain, decimal TotalDiscountValue,
        List<BaocaoBaolanhRow> Items, List<BaocaoBaolanhDetailRow> Details);

    private static async Task<(IResult? err, BaocaoBaolanhResponse? data)> ExecuteBaocaoBaolanhAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? grtNo, DateTime? dateOpenFrom, DateTime? dateOpenTo,
        DateTime? startDateTo, DateTime? paymentEndDateTo,
        string? dealerCode, bool includeDetail, bool isWh, string? userDealerCode)
    {
        var errCode = isWh ? "ErrHTC.RptGuarantee_Debit_01_WH" : "ErrHTC.RptGuarantee_Debit_01";
        if (dateOpenFrom.HasValue && dateOpenTo.HasValue && dateOpenFrom.Value.Date > dateOpenTo.Value.Date)
            return (Results.BadRequest(new { error = errCode, message = "Ngày mở bảo lãnh từ không được lớn hơn đến ngày!" }), null);

        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        var grtFilter = Clean(grtNo);
        var (openStart, openEnd) = NormalizeDateRange(dateOpenFrom, dateOpenTo);
        var effStartCutoff = startDateTo?.Date.AddDays(1).AddTicks(-1) ?? new DateTime(9999, 12, 31);
        var effPmtCutoff = paymentEndDateTo?.Date.AddDays(1).AddTicks(-1) ?? new DateTime(9999, 12, 31);

        var grts = await db.BankGuarantees
            .Where(g => g.OrgId == t.OrgId && (g.Status == "A" || g.Status == "F"))
            .AsNoTracking().ToListAsync();
        var grtDtls = await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var pmts = await db.PmtPayments.Where(p => p.OrgId == t.OrgId && p.PaymentStatus == "F").ToListAsync();
        var pmtDtls = await db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var banks = await db.MstBanks.Where(b => b.OrgId == t.OrgId).ToDictionaryAsync(b => b.BankCode.Trim().ToUpperInvariant(), b => b.BankName ?? "");
        var discounts = await db.Discounts.Where(d => d.OrgId == t.OrgId).ToListAsync();
        var workingDays = await db.MstCalendars
            .Where(c => c.OrgId == t.OrgId && c.CalendarType == "WORKINGDAY" && c.StatusValue == "0")
            .OrderBy(c => c.Date)
            .Select(c => c.Date.Date)
            .ToListAsync();

        var dtlByGrtId = grtDtls.GroupBy(d => d.GuaranteeId).ToDictionary(g => g.Key, g => g.ToList());
        var pmtByNo = pmts.GroupBy(p => p.PaymentNo.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        decimal CalcDiscountRate(DateTime pmtEndDate, DateTime grtDateEnd, DateTime createdDayT)
        {
            var days = (grtDateEnd.Date - pmtEndDate.Date).Days;
            var disc = discounts.FirstOrDefault(x => x.EffectiveDate.Date <= pmtEndDate.Date && (x.EffectiveDateEnd == null || x.EffectiveDateEnd.Value.Date >= pmtEndDate.Date));
            if (disc is null) return 0m;
            decimal pct;
            if (pmtEndDate.Date <= grtDateEnd.Date && pmtEndDate.Date < new DateTime(2012, 10, 1))
                pct = disc.DiscountPercent;
            else if (pmtEndDate.Date <= grtDateEnd.Date && createdDayT.Date <= pmtEndDate.Date)
                pct = disc.DiscountPercent;
            else if (pmtEndDate.Date <= grtDateEnd.Date)
                pct = 0m;
            else
                pct = disc.PenaltyPercent;
            return days * pct / 36000m;
        }

        DateTime ResolveCreatedDayT(DateTime pmtCreated)
        {
            if (workingDays.Count == 0) return pmtCreated.Date;
            var idx = workingDays.FindIndex(d => d >= pmtCreated.Date);
            if (idx < 0) return pmtCreated.Date;
            var targetIdx = Math.Max(0, idx - 2); // HTC_DiscountPolicy_MaxDeclare_WorkingDays = -2
            return workingDays[targetIdx];
        }

        var items = new List<BaocaoBaolanhRow>();
        var details = new List<BaocaoBaolanhDetailRow>();
        decimal totAll = 0m, totEff = 0m, totRec = 0m, totRem = 0m, totDisc = 0m;

        foreach (var g in grts.OrderBy(x => x.GuaranteeNo))
        {
            var dl = Clean(g.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            if (grtFilter is not null && !g.GuaranteeNo.Contains(grtFilter, StringComparison.OrdinalIgnoreCase)) continue;
            if (openStart.HasValue && (!g.DateOpen.HasValue || g.DateOpen.Value < openStart.Value)) continue;
            if (openEnd.HasValue && (!g.DateOpen.HasValue || g.DateOpen.Value > openEnd.Value)) continue;

            var dtls = dtlByGrtId.GetValueOrDefault(g.Id, new List<BankGuaranteeDtl>());
            var allCnt = dtls.Count;
            var allVal = dtls.Sum(x => x.GrtValue);
            var actDtls = dtls.Where(x => x.GuaranteeDetailStatus is "A" or "F").ToList();
            var actCnt = actDtls.Count;
            var actVal = actDtls.Sum(x => x.GrtValue);
            var effDtls = actDtls.Where(x => x.DateStart.HasValue && x.DateStart.Value <= effStartCutoff).ToList();
            var effCnt = effDtls.Count;
            var effVal = effDtls.Sum(x => x.GrtValue);

            decimal effReceived = 0m;
            decimal discVal = 0m;
            var effCarSet = effDtls.Select(x => (Clean(x.CarId) ?? x.VIN).ToUpperInvariant()).ToHashSet();
            var dtlByCar = actDtls.GroupBy(x => (Clean(x.CarId) ?? x.VIN).ToUpperInvariant()).ToDictionary(x => x.Key, x => x.First());

            foreach (var pd in pmtDtls)
            {
                if (!string.Equals(Clean(pd.GuaranteeNo), g.GuaranteeNo.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (!pmtByNo.TryGetValue(pd.PaymentNo.Trim(), out var ph)) continue;
                var cKey = (Clean(pd.CarId) ?? "").ToUpperInvariant();
                if (!dtlByCar.TryGetValue(cKey, out var dtl)) continue;
                var amt = pd.Amount ?? 0m;

                if (effCarSet.Contains(cKey) && ph.PaymentEndDate.HasValue && ph.PaymentEndDate.Value <= effPmtCutoff)
                    effReceived += amt;

                if (dtl.FlagDtlDiscount == "1" && ph.PaymentEndDate.HasValue && dtl.DateEnd.HasValue)
                {
                    var rate = CalcDiscountRate(ph.PaymentEndDate.Value, dtl.DateEnd.Value, ResolveCreatedDayT(ph.CreatedDate));
                    discVal += amt * rate;
                }

                var passPmtCutoff = paymentEndDateTo.HasValue
                    ? (ph.PaymentEndDate.HasValue && ph.PaymentEndDate.Value <= effPmtCutoff)
                    : (!ph.PaymentEndDate.HasValue || ph.PaymentEndDate.Value <= effPmtCutoff);
                if (includeDetail && effCarSet.Contains(cKey) && passPmtCutoff)
                {
                    details.Add(new BaocaoBaolanhDetailRow(
                        details.Count + 1, g.GuaranteeNo, dl, dtl.CarId ?? "", dtl.VIN, dtl.GrtValue,
                        dtl.DateStart?.ToString("yyyy-MM-dd") ?? "", dtl.DateEnd?.ToString("yyyy-MM-dd") ?? "",
                        dtl.GuaranteeDetailStatus, pd.PaymentNo, amt, ph.PaymentEndDate?.ToString("yyyy-MM-dd") ?? ""));
                }
            }

            var effRemain = effVal - effReceived;
            totAll += allVal; totEff += effVal; totRec += effReceived; totRem += effRemain; totDisc += discVal;

            items.Add(new BaocaoBaolanhRow(
                items.Count + 1, g.GuaranteeNo, g.BankGuaranteeNo, dl, g.BankCode,
                banks.GetValueOrDefault(g.BankCode.Trim().ToUpperInvariant(), g.BankCode),
                g.DateOpen?.ToString("yyyy-MM-dd") ?? "", g.DateEnd?.ToString("yyyy-MM-dd") ?? "",
                g.DateExpired?.ToString("yyyy-MM-dd") ?? "", g.Status,
                allCnt, Math.Round(allVal, 2), actCnt, Math.Round(actVal, 2),
                effCnt, Math.Round(effVal, 2), Math.Round(effReceived, 2), Math.Round(effRemain, 2), Math.Round(discVal, 2)));
        }

        var srcMethod = isWh
            ? "RptGuarantee_Debit_01_WH (Biz.HTC.WH.cs:163838)"
            : "RptGuarantee_Debit_01 (FrmBaocaoBaolanh.cs:129)";
        return (null, new BaocaoBaolanhResponse(
            srcMethod, isWh, items.Count,
            Math.Round(totAll, 2), Math.Round(totEff, 2), Math.Round(totRec, 2), Math.Round(totRem, 2), Math.Round(totDisc, 2),
            items, details));
    }

    // =========================================================================
    // W9-12: Báo cáo tình trạng giao giấy tờ xe
    // =========================================================================

    private sealed record BaocaoGtRow(
        int Index, string DealerCode, string ModelCode, string SpecDescription, string VIN, string EngineNo,
        string StatusMortageEnd, string DRFullDocDate, string DRDtlStatus, string DRCreatedDate,
        string GuaranteeNo, string BankName, string PGDDateStart, string MortageEndDate, string BillNo);

    private sealed record BaocaoGtResponse(string SourceMethod, bool CheckWH, int Count, List<BaocaoGtRow> Items);

    private static async Task<(IResult? err, BaocaoGtResponse? data)> ExecuteBaocaoGtAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? vin, DateTime? dateFrom, DateTime? dateTo, string? statusMortageEnd,
        string? dealerCode, bool isWh, string? userDealerCode)
    {
        var errBase = isWh ? "ErrHTC.Rpt_ReportCarDocReq_WH" : "ErrHTC.Rpt_ReportCarDocReq";
        var vinClean = Clean(vin);
        var stClean = Clean(statusMortageEnd);

        if (vinClean is null && !dateFrom.HasValue && !dateTo.HasValue && stClean is null)
            return (Results.BadRequest(new { error = errBase, message = "Phải nhập ít nhất một điều kiện tìm kiếm (VIN, khoảng ngày hoặc trạng thái hồ sơ)!" }), null);
        if (dateFrom.HasValue && dateTo.HasValue && dateFrom.Value.Date > dateTo.Value.Date)
            return (Results.BadRequest(new { error = "ErrHTC.Rpt_ReportCarDocReq_InvalidInput_CVMortageEndDate", message = "Ngày giao hồ sơ từ không được lớn hơn đến ngày!" }), null);

        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        var (dtStart, dtEnd) = NormalizeDateRange(dateFrom, dateTo);
        var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
        var docReqs = await db.CarDocRequests.Where(h => h.OrgId == t.OrgId).ToDictionaryAsync(h => h.Id);
        var docCars = await db.CarDocRequestCars.Where(d => d.OrgId == t.OrgId && d.DRDtlStatus != "R" && d.DRDtlStatus != "C").ToListAsync();
        var grts = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId).ToDictionaryAsync(g => g.Id);
        var grtDtls = await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId && d.GuaranteeDetailStatus != "R" && d.GuaranteeDetailStatus != "C").ToListAsync();
        var banks = await db.MstBanks.Where(b => b.OrgId == t.OrgId).ToDictionaryAsync(b => b.BankCode.Trim().ToUpperInvariant(), b => b.BankName ?? "");
        var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.SpecCode.Trim().ToUpperInvariant(), s => s.SpecDesc ?? "");

        var docCarByVin = docCars.GroupBy(d => d.CarId.Trim().ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First());
        var grtDtlByKey = new Dictionary<string, BankGuaranteeDtl>(StringComparer.OrdinalIgnoreCase);
        foreach (var gd in grtDtls)
        {
            if (!string.IsNullOrWhiteSpace(gd.CarId)) grtDtlByKey[gd.CarId.Trim()] = gd;
            if (!string.IsNullOrWhiteSpace(gd.VIN)) grtDtlByKey[gd.VIN.Trim()] = gd;
        }

        var items = new List<BaocaoGtRow>();
        foreach (var cv in cars.OrderBy(x => x.VIN))
        {
            var dl = Clean(cv.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            if (vinClean is not null && !cv.VIN.Contains(vinClean, StringComparison.OrdinalIgnoreCase)) continue;
            if (stClean is not null && !string.Equals(Clean(cv.StatusMortageEnd), stClean, StringComparison.OrdinalIgnoreCase)) continue;
            if (dtStart.HasValue && (!cv.MortageEndDate.HasValue || cv.MortageEndDate.Value < dtStart.Value)) continue;
            if (dtEnd.HasValue && (!cv.MortageEndDate.HasValue || cv.MortageEndDate.Value > dtEnd.Value)) continue;

            if (!docCarByVin.TryGetValue(cv.VIN.Trim().ToUpperInvariant(), out var drc) && !string.IsNullOrWhiteSpace(cv.CarId))
                docCarByVin.TryGetValue(cv.CarId.Trim().ToUpperInvariant(), out drc);
            CarDocRequest? hdr = (drc is not null && docReqs.TryGetValue(drc.RequestId, out var dh)) ? dh : null;

            BankGuaranteeDtl? gd = null;
            if (!string.IsNullOrWhiteSpace(cv.CarId)) grtDtlByKey.TryGetValue(cv.CarId.Trim(), out gd);
            gd ??= grtDtlByKey.GetValueOrDefault(cv.VIN.Trim());
            BankGuarantee? g = (gd is not null && grts.TryGetValue(gd.GuaranteeId, out var gr)) ? gr : null;
            var bankName = g is not null ? banks.GetValueOrDefault(g.BankCode.Trim().ToUpperInvariant(), g.BankCode) : "";
            var spCode = Clean(cv.SpecCode) ?? Clean(cv.ActualSpec) ?? "";
            var specDesc = spCode.Length > 0 ? specs.GetValueOrDefault(spCode.ToUpperInvariant(), spCode) : "";

            items.Add(new BaocaoGtRow(
                items.Count + 1, dl, cv.ModelCode ?? "", specDesc, cv.VIN, cv.EngineNo ?? "",
                cv.StatusMortageEnd ?? "", cv.DRFullDocDate?.ToString("yyyy-MM-dd") ?? "",
                drc?.DRDtlStatus ?? "", hdr?.CreatedAt.ToString("yyyy-MM-dd") ?? "",
                g?.GuaranteeNo ?? "", bankName, gd?.DateStart?.ToString("yyyy-MM-dd") ?? "",
                cv.MortageEndDate?.ToString("yyyy-MM-dd") ?? "", cv.BillNo ?? ""));
        }

        var srcMethod = isWh
            ? "Rpt_ReportCarDocReq_WH (Biz.HTC.WH.cs)"
            : "Rpt_ReportCarDocReq (BizHTC.Report.cs:17442)";
        return (null, new BaocaoGtResponse(srcMethod, isWh, items.Count, items));
    }

    // =========================================================================
    // W9-13: Báo cáo Quota đại lý
    // =========================================================================

    private sealed record QuotaForDealerRow(
        int Index, string DealerCode, string DealerName, string ModelCode, string ModelName,
        string SpecCode, string SpecDescription, decimal QtyQuota);

    private sealed record QuotaForDealerResponse(
        string SourceMethod, bool CheckWH, int Count, decimal TotalQtyQuota, List<QuotaForDealerRow> Items);

    private static async Task<(IResult? err, QuotaForDealerResponse? data)> ExecuteQuotaForDealerAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, bool isWh, string? userDealerCode)
    {
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        var quotas = await db.MngQuotas.Where(q => q.OrgId == t.OrgId && q.FlagActive == "1").AsNoTracking().ToListAsync();
        var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToDictionaryAsync(d => d.DealerCode.Trim().ToUpperInvariant(), d => d.DealerName);
        var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.SpecCode.Trim().ToUpperInvariant());
        var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).ToDictionaryAsync(m => m.ModelCode.Trim().ToUpperInvariant(), m => m.ModelName ?? "");

        var items = new List<QuotaForDealerRow>();
        decimal totQuota = 0m;
        foreach (var q in quotas.OrderBy(x => x.DealerCode).ThenBy(x => x.SpecCode))
        {
            var dl = Clean(q.DealerCode) ?? "";
            if (!dealers.TryGetValue(dl.ToUpperInvariant(), out var dName)) continue;
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;

            specs.TryGetValue(q.SpecCode.Trim().ToUpperInvariant(), out var sp);
            var modCode = Clean(sp?.ModelCode) ?? "";
            var modName = modCode.Length > 0 ? models.GetValueOrDefault(modCode.ToUpperInvariant(), modCode) : "";
            totQuota += q.QtyQuota;
            items.Add(new QuotaForDealerRow(
                items.Count + 1, dl, dName, modCode, modName, q.SpecCode, sp?.SpecDesc ?? "", Math.Round(q.QtyQuota, 0)));
        }

        return (null, new QuotaForDealerResponse("Mng_Quota_Get (0.01.Master.cs:5970)", isWh, items.Count, Math.Round(totQuota, 0), items));
    }

    // =========================================================================
    // W9-14: Báo cáo cập nhật nhân sự TVBH theo đại lý
    // =========================================================================

    private sealed record UpdSalesManRow(
        int Index, string DealerCode, string DealerName, string SmCode, string SmName, string LastestUpdDateTime);

    private sealed record UpdSalesManResponse(string SourceMethod, bool CheckWH, int Count, List<UpdSalesManRow> Items);

    private static async Task<(IResult? err, UpdSalesManResponse? data)> ExecuteUpdSalesManByDealerAsync(
        AppDbContext db, ITenantContext t, ClaimsPrincipal user,
        string? dealerCode, bool isWh, string? userDealerCode)
    {
        var (isHtc, effUserDealer) = ResolveDealerScope(user, userDealerCode);
        var reqDealer = Clean(dealerCode);
        if (GuardDealerScope(isHtc, effUserDealer, reqDealer, "ErrHTC") is { } denied)
            return (denied, null);
        var effDealer = (!isHtc && effUserDealer is not null) ? effUserDealer : reqDealer;

        var dealers = await db.Dealers
            .Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
            .OrderBy(d => d.DealerCode)
            .AsNoTracking().ToListAsync();
        var salesmen = await db.SalesMen.Where(s => s.OrgId == t.OrgId).ToListAsync();

        var latestByDealer = salesmen
            .Where(s => !string.IsNullOrWhiteSpace(s.DealerCode))
            .GroupBy(s => s.DealerCode!.Trim().ToUpperInvariant())
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(x => x.LastestUpdDateTime ?? DateTime.MinValue).ThenByDescending(x => x.CreatedAt).First());

        var items = new List<UpdSalesManRow>();
        foreach (var d in dealers)
        {
            var dl = Clean(d.DealerCode) ?? "";
            if (effDealer is not null && !string.Equals(dl, effDealer, StringComparison.OrdinalIgnoreCase)) continue;
            if (!latestByDealer.TryGetValue(dl.ToUpperInvariant(), out var sm)) continue;

            var updDt = sm.LastestUpdDateTime ?? sm.CreatedAt;
            items.Add(new UpdSalesManRow(
                items.Count + 1, dl, d.DealerName, sm.SalesManCode, sm.SalesManName,
                updDt.ToString("yyyy-MM-dd HH:mm:ss")));
        }

        return (null, new UpdSalesManResponse("Rpt_UpdSalesManByDelear (BizHTC.zzzzCode.cs:16448)", isWh, items.Count, items));
    }
}

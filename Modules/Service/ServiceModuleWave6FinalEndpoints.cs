using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Wave 6 FINAL của Module Service (tách độc lập hoàn toàn, KHÔNG chạm Program.cs) —
/// hoàn tất 6 màn hình Service cuối cùng của TERP.HTCServiceClient:
/// 13. FrmInvReportListReport.cs         → /ser_inv_report_list.html             + /api/mod-service/inv-reports*
/// 14. FrmReportCountCus_OnlyHTC.cs      → /ser_report_count_cus_only_htc.html   + /api/mod-service/report-count-cus-only-htc*
/// 15. FrmReportCountCus_ToHTC.cs        → /ser_report_count_cus_to_htc.html     + /api/mod-service/report-count-cus-to-htc*
/// 16. FrmReportROStatistic_Part.cs      → /ser_report_ro_statistic_part.html    + /api/mod-service/report-ro-statistic-part*
/// 17. FrmReportWarranty_XeLuuKho.cs     → /ser_report_warranty_xe_luu_kho.html  + /api/mod-service/report-warranty-xe-luu-kho*
/// 18. FrmRptCarWarrantyInformation.cs   → /ser_rpt_car_warranty_info.html       + /api/mod-service/rpt-car-warranty-info*
/// </summary>
public static class ServiceModuleWave6FinalEndpoints
{
    public static void MapServiceWave6FinalEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/mod-service").RequireAuthorization();

        // =========================================================================
        // 0. DANH MỤC TRA CỨU BỔ SUNG WAVE 6 FINAL
        // =========================================================================
        g.MapGet("/wave6-final-lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.Status == "1" || d.FlagActive == "1"))
                .OrderBy(d => d.DealerCode)
                .Select(d => new { dealerCode = d.DealerCode, dealerName = d.DealerName, flagDealerHTC = d.FlagDealerHTC })
                .ToListAsync();

            var suppliers = await db.SerMstSuppliers
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.SupplierCode)
                .Select(s => new
                {
                    supplierID = string.IsNullOrWhiteSpace(s.SupplierID) ? s.SupplierCode : s.SupplierID,
                    supplierCode = s.SupplierCode,
                    supplierName = s.SupplierName ?? s.SupplierCode
                })
                .ToListAsync();

            var models = await db.MstVinModelOrginals
                .Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .Select(m => m.ModelCode)
                .Distinct()
                .OrderBy(m => m)
                .ToListAsync();

            if (models.Count == 0)
            {
                models = await db.ServiceModels
                    .Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                    .Select(m => m.ModelCode)
                    .Distinct()
                    .OrderBy(m => m)
                    .ToListAsync();
            }

            return Results.Ok(new
            {
                dealers,
                suppliers,
                models,
                invReports = new[]
                {
                    new { key = "RPTVIEW_TOTAL_STOCKIN", name = "Tổng hợp nhập kho (Ser_InventoryReport_In)" },
                    new { key = "RPTVIEW_TOTAL_STOCKINOUTBALANCE", name = "Tổng hợp nhập - xuất - tồn (Ser_InventoryReport_InOutBalance)" },
                    new { key = "RPTVIEW_TOTAL_INOUTDATE", name = "Tổng hợp nhập xuất theo ngày (Ser_InventoryReport_InOut)" }
                }
            });
        });

        // =========================================================================
        // MÀN 13: FrmInvReportListReport.cs — Báo cáo kho phụ tùng
        // =========================================================================
        g.MapGet("/inv-reports", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? reportKey, string? fromDate, string? toDate, string? supplierId, string? dealerCode) =>
        {
            var key = (reportKey ?? "").Trim().ToUpperInvariant();
            if (key is not ("RPTVIEW_TOTAL_STOCKIN" or "RPTVIEW_TOTAL_STOCKINOUTBALANCE" or "RPTVIEW_TOTAL_INOUTDATE"))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_InventoryReport_InOutBalance",
                    message = $"Loại báo cáo kho '{key}' không hợp lệ!"
                });
            }

            if (!TryParseDate(fromDate, out var dFrom) || !TryParseDate(toDate, out var dTo) || dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = GetInvReportErr(key),
                    message = "Khoảng ngày thống kê không hợp lệ (Từ ngày phải <= Đến ngày)!"
                });
            }

            var scope = await ServiceModuleWave6Endpoints.ResolveDealerScopeAsync(db, t.OrgId, user);
            var effectiveDealer = scope is not null ? scope : (dealerCode ?? "").Trim();

            var payload = await BuildInvReportAsync(db, t.OrgId, key, dFrom.Date, dTo.Date, supplierId, effectiveDealer);
            return Results.Ok(payload);
        });

        g.MapGet("/inv-reports/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? reportKey, string? fromDate, string? toDate, string? supplierId, string? dealerCode) =>
        {
            var key = (reportKey ?? "").Trim().ToUpperInvariant();
            if (key is not ("RPTVIEW_TOTAL_STOCKIN" or "RPTVIEW_TOTAL_STOCKINOUTBALANCE" or "RPTVIEW_TOTAL_INOUTDATE"))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_InventoryReport_InOutBalance",
                    message = $"Loại báo cáo kho '{key}' không hợp lệ!"
                });
            }

            if (!TryParseDate(fromDate, out var dFrom) || !TryParseDate(toDate, out var dTo) || dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = GetInvReportErr(key),
                    message = "Khoảng ngày thống kê không hợp lệ (Từ ngày phải <= Đến ngày)!"
                });
            }

            var scope = await ServiceModuleWave6Endpoints.ResolveDealerScopeAsync(db, t.OrgId, user);
            var effectiveDealer = scope is not null ? scope : (dealerCode ?? "").Trim();
            var payload = await BuildInvReportAsync(db, t.OrgId, key, dFrom.Date, dTo.Date, supplierId, effectiveDealer);

            var sb = new StringBuilder();
            sb.AppendLine(string.Join(",", payload.Columns.Select(c => CsvEsc(c.Label))));
            foreach (var row in payload.Rows)
            {
                sb.AppendLine(string.Join(",", payload.Columns.Select(c =>
                    CsvEsc(row.TryGetValue(c.Key, out var v) ? Convert.ToString(v, CultureInfo.InvariantCulture) : ""))));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", $"{key}.csv");
        });

        // =========================================================================
        // MÀN 14: FrmReportCountCus_OnlyHTC.cs — Báo cáo dịch vụ bảo dưỡng/sửa chữa
        // =========================================================================
        g.MapGet("/report-count-cus-only-htc", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? fromDate, string? toDate,
            string? vin, string? plateNo, string? model, bool? queryFullHistory) =>
        {
            var scope = await ServiceModuleWave6Endpoints.ResolveDealerScopeAsync(db, t.OrgId, user);
            var dl = (dealerCode ?? "").Trim();
            if (dl.Length == 0 && scope is not null) dl = scope;
            if (dl.Length == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Count_Customer_OnlyHTC",
                    message = "Phải chọn đại lý!"
                });
            }
            if (scope is not null && !string.Equals(dl, scope, StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Count_Customer_OnlyHTC",
                    message = $"Không có quyền xem báo cáo của đại lý '{dl}'!"
                });
            }
            if (!TryParseDate(fromDate, out var dFrom) || !TryParseDate(toDate, out var dTo) || dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = queryFullHistory == true ? "ErrCarSv_WH.Ser_Count_Customer_OnlyHTC_WH" : "ErrCarSv.Ser_Count_Customer_OnlyHTC",
                    message = "Khoảng ngày báo cáo không hợp lệ (Từ ngày phải <= Đến ngày)!"
                });
            }

            var items = await BuildCountCusOnlyHtcAsync(db, t.OrgId, dl, dFrom.Date, dTo.Date, vin, plateNo, model, queryFullHistory);
            return Results.Ok(new { total = items.Count, queryFullHistory = queryFullHistory == true, items });
        });

        g.MapGet("/report-count-cus-only-htc/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? fromDate, string? toDate,
            string? vin, string? plateNo, string? model, bool? queryFullHistory) =>
        {
            var scope = await ServiceModuleWave6Endpoints.ResolveDealerScopeAsync(db, t.OrgId, user);
            var dl = (dealerCode ?? "").Trim();
            if (dl.Length == 0 && scope is not null) dl = scope;
            if (dl.Length == 0 || (scope is not null && !string.Equals(dl, scope, StringComparison.OrdinalIgnoreCase)))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Count_Customer_OnlyHTC",
                    message = "Đại lý không hợp lệ hoặc ngoài phạm vi!"
                });
            }
            if (!TryParseDate(fromDate, out var dFrom) || !TryParseDate(toDate, out var dTo) || dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = queryFullHistory == true ? "ErrCarSv_WH.Ser_Count_Customer_OnlyHTC_WH" : "ErrCarSv.Ser_Count_Customer_OnlyHTC",
                    message = "Khoảng ngày báo cáo không hợp lệ!"
                });
            }

            var items = await BuildCountCusOnlyHtcAsync(db, t.OrgId, dl, dFrom.Date, dTo.Date, vin, plateNo, model, queryFullHistory);
            var sb = new StringBuilder();
            sb.AppendLine("Ma KH,CarID,Bien so xe,So RO,Model,Ho ten KH,Dien thoai,So VIN,Ngay sua chua,Dia chi,Noi dung BD/SC,Ngay hoan thanh");
            foreach (var r in items)
            {
                sb.AppendLine(string.Join(",",
                    CsvEsc(r.CusId),
                    CsvEsc(r.CarId),
                    CsvEsc(r.PlateNo),
                    CsvEsc(r.RONo),
                    CsvEsc(r.TradeMarkNameModel),
                    CsvEsc(r.CusName),
                    CsvEsc(r.Phone),
                    CsvEsc(r.FrameNo),
                    CsvEsc(r.CheckInDate),
                    CsvEsc(r.Address),
                    CsvEsc(r.CusRequest),
                    CsvEsc(r.FinishedDate)));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", "CountCustomer_OnlyHTC.csv");
        });

        // =========================================================================
        // MÀN 15: FrmReportCountCus_ToHTC.cs — Báo cáo thống kê dịch vụ KH gửi HTC
        // =========================================================================
        g.MapGet("/report-count-cus-to-htc", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? fromDate, string? toDate,
            bool? isHyundai, bool? queryFullHistory) =>
        {
            if (!TryParseDate(fromDate, out var dFrom) || !TryParseDate(toDate, out var dTo) || dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = queryFullHistory == true ? "ErrCarSv_WH.Ser_Count_Customer_ToHTC_WH" : "ErrCarSv.Ser_Count_Customer_ToHTC",
                    message = "Khoảng ngày báo cáo không hợp lệ (Từ ngày phải <= Đến ngày)!"
                });
            }

            var scope = await ServiceModuleWave6Endpoints.ResolveDealerScopeAsync(db, t.OrgId, user);
            var effectiveDealer = scope is not null ? scope : (dealerCode ?? "").Trim();
            var items = await BuildCountCusToHtcAsync(db, t.OrgId, effectiveDealer, dFrom.Date, dTo.Date, isHyundai ?? true, queryFullHistory);
            return Results.Ok(new { total = items.Count, queryFullHistory = queryFullHistory == true, items });
        });

        g.MapGet("/report-count-cus-to-htc/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? fromDate, string? toDate,
            bool? isHyundai, bool? queryFullHistory) =>
        {
            if (!TryParseDate(fromDate, out var dFrom) || !TryParseDate(toDate, out var dTo) || dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = queryFullHistory == true ? "ErrCarSv_WH.Ser_Count_Customer_ToHTC_WH" : "ErrCarSv.Ser_Count_Customer_ToHTC",
                    message = "Khoảng ngày báo cáo không hợp lệ!"
                });
            }

            var scope = await ServiceModuleWave6Endpoints.ResolveDealerScopeAsync(db, t.OrgId, user);
            var effectiveDealer = scope is not null ? scope : (dealerCode ?? "").Trim();
            var items = await BuildCountCusToHtcAsync(db, t.OrgId, effectiveDealer, dFrom.Date, dTo.Date, isHyundai ?? true, queryFullHistory);

            var sb = new StringBuilder();
            sb.AppendLine("CusID,CarID,Dai ly,Bien so xe,So RO,Model,Ho ten KH,Dien thoai,So VIN,Ngay sua chua,Dia chi,Noi dung BD/SC,Nhan hieu");
            foreach (var r in items)
            {
                sb.AppendLine(string.Join(",",
                    CsvEsc(r.CusId),
                    CsvEsc(r.CarId),
                    CsvEsc(r.DealerCode),
                    CsvEsc(r.PlateNo),
                    CsvEsc(r.RONo),
                    CsvEsc(r.TradeMarkNameModel),
                    CsvEsc(r.CusName),
                    CsvEsc(r.Phone),
                    CsvEsc(r.FrameNo),
                    CsvEsc(r.CheckInDate),
                    CsvEsc(r.Address),
                    CsvEsc(r.CusRequest),
                    CsvEsc(r.TradeMarkName)));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", "CountCustomer_ToHTC.csv");
        });

        // =========================================================================
        // MÀN 16: FrmReportROStatistic_Part.cs — Báo cáo hiệu quả doanh thu PT theo RO
        // =========================================================================
        g.MapGet("/report-ro-statistic-part", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? fromDate, string? toDate) =>
        {
            if (!TryParseDate(fromDate, out var dFrom) || !TryParseDate(toDate, out var dTo) || dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_RO_Statistic_Part",
                    message = "Ngày xem báo cáo không hợp lệ (Từ ngày phải <= Đến ngày)!"
                });
            }

            var scope = await ServiceModuleWave6Endpoints.ResolveDealerScopeAsync(db, t.OrgId, user);
            var effectiveDealer = scope is not null ? scope : (dealerCode ?? "").Trim();
            var items = await BuildRoStatisticPartAsync(db, t.OrgId, effectiveDealer, dFrom.Date, dTo.Date);
            return Results.Ok(new
            {
                total = items.Count,
                sumFactor = items.Sum(x => x.Factor),
                sumVat = items.Sum(x => x.VAT),
                sumAmount = items.Sum(x => x.Amount),
                items
            });
        });

        g.MapGet("/report-ro-statistic-part/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? fromDate, string? toDate) =>
        {
            if (!TryParseDate(fromDate, out var dFrom) || !TryParseDate(toDate, out var dTo) || dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_RO_Statistic_Part",
                    message = "Ngày xem báo cáo không hợp lệ!"
                });
            }

            var scope = await ServiceModuleWave6Endpoints.ResolveDealerScopeAsync(db, t.OrgId, user);
            var effectiveDealer = scope is not null ? scope : (dealerCode ?? "").Trim();
            var items = await BuildRoStatisticPartAsync(db, t.OrgId, effectiveDealer, dFrom.Date, dTo.Date);

            var sb = new StringBuilder();
            sb.AppendLine("RoId,So RO,Ngay vao,PartID,Ma phu tung,Ten phu tung,He so,So luong,Don gia,VAT %,Bien so,Ten khach,Tong so");
            foreach (var r in items)
            {
                sb.AppendLine(string.Join(",",
                    r.RoId.ToString(CultureInfo.InvariantCulture),
                    CsvEsc(r.RONo),
                    CsvEsc(r.CheckInDate),
                    CsvEsc(r.PartId),
                    CsvEsc(r.PartCode),
                    CsvEsc(r.VieName),
                    r.Factor.ToString("0.##", CultureInfo.InvariantCulture),
                    r.Quantity.ToString("0.##", CultureInfo.InvariantCulture),
                    r.Price.ToString("0.##", CultureInfo.InvariantCulture),
                    r.VAT.ToString("0.##", CultureInfo.InvariantCulture),
                    CsvEsc(r.PlateNo),
                    CsvEsc(r.CusName),
                    r.Amount.ToString("0.##", CultureInfo.InvariantCulture)));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", "ROStatistic_Part.csv");
        });

        // =========================================================================
        // MÀN 17: FrmReportWarranty_XeLuuKho.cs — Báo cáo xe lưu kho Đại lý - HTC
        // =========================================================================
        g.MapGet("/report-warranty-xe-luu-kho", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? modelCode, string? vin,
            string? storeDateFrom, string? storeDateTo,
            string? deliveryDateFrom, string? deliveryDateTo,
            bool? queryFullHistory) =>
        {
            var errCode = queryFullHistory == true ? "ErrCarSv_WH.Rpt_DMSSer_XeLuuKho_WH" : "ErrCarSv.Rpt_DMSSer_XeLuuKho";
            if (string.IsNullOrWhiteSpace(storeDateFrom) && string.IsNullOrWhiteSpace(storeDateTo)
                && string.IsNullOrWhiteSpace(deliveryDateFrom) && string.IsNullOrWhiteSpace(deliveryDateTo)
                && string.IsNullOrWhiteSpace(vin))
            {
                return Results.BadRequest(new
                {
                    errorCode = errCode,
                    message = "Phải nhập ngày nhập kho, ngày đại lý nhận xe hoặc số VIN!"
                });
            }

            DateTime? sFrom = TryParseDate(storeDateFrom, out var dsf) ? dsf.Date : null;
            DateTime? sTo = TryParseDate(storeDateTo, out var dst) ? dst.Date : null;
            DateTime? dFrom = TryParseDate(deliveryDateFrom, out var ddf) ? ddf.Date : null;
            DateTime? dTo = TryParseDate(deliveryDateTo, out var ddt) ? ddt.Date : null;

            if ((sFrom.HasValue && sTo.HasValue && sFrom.Value > sTo.Value)
                || (dFrom.HasValue && dTo.HasValue && dFrom.Value > dTo.Value))
            {
                return Results.BadRequest(new
                {
                    errorCode = errCode,
                    message = "Khoảng ngày lọc không hợp lệ (Từ ngày > Đến ngày)!"
                });
            }

            var scope = await ServiceModuleWave6Endpoints.ResolveDealerScopeAsync(db, t.OrgId, user);
            var effectiveDealer = scope is not null ? scope : (dealerCode ?? "").Trim();
            var items = await BuildXeLuuKhoAsync(db, t.OrgId, effectiveDealer, modelCode, vin, sFrom, sTo, dFrom, dTo, queryFullHistory);
            return Results.Ok(new { total = items.Count, queryFullHistory = queryFullHistory == true, items });
        });

        g.MapGet("/report-warranty-xe-luu-kho/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? modelCode, string? vin,
            string? storeDateFrom, string? storeDateTo,
            string? deliveryDateFrom, string? deliveryDateTo,
            bool? queryFullHistory) =>
        {
            var errCode = queryFullHistory == true ? "ErrCarSv_WH.Rpt_DMSSer_XeLuuKho_WH" : "ErrCarSv.Rpt_DMSSer_XeLuuKho";
            DateTime? sFrom = TryParseDate(storeDateFrom, out var dsf) ? dsf.Date : null;
            DateTime? sTo = TryParseDate(storeDateTo, out var dst) ? dst.Date : null;
            DateTime? dFrom = TryParseDate(deliveryDateFrom, out var ddf) ? ddf.Date : null;
            DateTime? dTo = TryParseDate(deliveryDateTo, out var ddt) ? ddt.Date : null;
            if ((sFrom.HasValue && sTo.HasValue && sFrom.Value > sTo.Value)
                || (dFrom.HasValue && dTo.HasValue && dFrom.Value > dTo.Value))
            {
                return Results.BadRequest(new { errorCode = errCode, message = "Khoảng ngày lọc không hợp lệ!" });
            }

            var scope = await ServiceModuleWave6Endpoints.ResolveDealerScopeAsync(db, t.OrgId, user);
            var effectiveDealer = scope is not null ? scope : (dealerCode ?? "").Trim();
            var items = await BuildXeLuuKhoAsync(db, t.OrgId, effectiveDealer, modelCode, vin, sFrom, sTo, dFrom, dTo, queryFullHistory);

            var sb = new StringBuilder();
            sb.AppendLine("DealerCode,DealerName,ModelCode,ModelName,VIN,Ngay ve kho HTC,Ngay DL nhan xe,Nguon goc");
            foreach (var r in items)
            {
                sb.AppendLine(string.Join(",",
                    CsvEsc(r.DealerCode),
                    CsvEsc(r.DealerName),
                    CsvEsc(r.ModelCode),
                    CsvEsc(r.ModelCarSv),
                    CsvEsc(r.VIN),
                    CsvEsc(r.StoreDate),
                    CsvEsc(r.DeliveryEndDate),
                    CsvEsc(r.OrginalCode)));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", "ReportWarranty_XeLuuKho.csv");
        });

        // =========================================================================
        // MÀN 18: FrmRptCarWarrantyInformation.cs — Thông tin bảo hành xe & Gia hạn BH
        // =========================================================================
        g.MapGet("/rpt-car-warranty-info", async (
            AppDbContext db, ITenantContext t,
            string? plateNo, string? vin, bool? queryFullHistory) =>
        {
            var pl = (plateNo ?? "").Trim().ToUpperInvariant();
            var vn = (vin ?? "").Trim().ToUpperInvariant();
            if (pl.Length == 0 && vn.Length == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = queryFullHistory == true ? "ErrCarSv.Rpt_DMSSer_Car_Warranty_Information_WH" : "ErrCarSv.Rpt_DMSSer_Car_Warranty_Information",
                    message = "Vui lòng nhập Biển số hoặc VIN!"
                });
            }

            var payload = await BuildCarWarrantyInfoAsync(db, t.OrgId, pl, vn);
            if (payload is null)
            {
                return Results.NotFound(new
                {
                    errorCode = queryFullHistory == true ? "ErrCarSv.Rpt_DMSSer_Car_Warranty_Information_WH" : "ErrCarSv.Rpt_DMSSer_Car_Warranty_Information",
                    message = "Không có dữ liệu bảo hành xe phù hợp!"
                });
            }
            return Results.Ok(payload);
        });

        g.MapGet("/rpt-car-warranty-info/export", async (
            AppDbContext db, ITenantContext t,
            string? plateNo, string? vin, bool? queryFullHistory) =>
        {
            var pl = (plateNo ?? "").Trim().ToUpperInvariant();
            var vn = (vin ?? "").Trim().ToUpperInvariant();
            if (pl.Length == 0 && vn.Length == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = queryFullHistory == true ? "ErrCarSv.Rpt_DMSSer_Car_Warranty_Information_WH" : "ErrCarSv.Rpt_DMSSer_Car_Warranty_Information",
                    message = "Vui lòng nhập Biển số hoặc VIN!"
                });
            }

            var payload = await BuildCarWarrantyInfoAsync(db, t.OrgId, pl, vn);
            if (payload is null)
            {
                return Results.NotFound(new
                {
                    errorCode = queryFullHistory == true ? "ErrCarSv.Rpt_DMSSer_Car_Warranty_Information_WH" : "ErrCarSv.Rpt_DMSSer_Car_Warranty_Information",
                    message = "Không có dữ liệu bảo hành xe phù hợp!"
                });
            }

            var sb = new StringBuilder();
            sb.AppendLine("VIN,Bien so,Chu xe,Dien thoai,Model,Mau,Ngay giao xe,Ngay het han BH,Ngay KH xac nhan BH,So binh ac quy,So seri AVN,KM bao hanh");
            sb.AppendLine(string.Join(",",
                CsvEsc(payload.VIN),
                CsvEsc(payload.PlateNo),
                CsvEsc(payload.FullName),
                CsvEsc(payload.PhoneNo),
                CsvEsc(payload.ModelName),
                CsvEsc(payload.ColorName),
                CsvEsc(payload.DeliveryDate),
                CsvEsc(payload.WarrantyExpiresDate),
                CsvEsc(payload.CusConfirmedWarrantyDate),
                CsvEsc(payload.BatteryNo),
                CsvEsc(payload.SerialNo),
                CsvEsc(payload.WarrantyKM)));
            sb.AppendLine();
            sb.AppendLine("STT,Ma loai gia han,Noi dung gia han bao hanh,Ngay gia han BH,Ghi chu,Ngay cap nhat cuoi");
            foreach (var ext in payload.Extensions)
            {
                sb.AppendLine(string.Join(",",
                    ext.Index.ToString(CultureInfo.InvariantCulture),
                    CsvEsc(ext.WrtReneCateCode),
                    CsvEsc(ext.WrtReneCateName),
                    CsvEsc(ext.WrtReneDate),
                    CsvEsc(ext.Remark),
                    CsvEsc(ext.LogLUDateTime)));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", $"CarWarrantyInfo_{payload.VIN}.csv");
        });
    }

    // =========================================================================
    // HELPERS WAVE 6 FINAL
    // =========================================================================

    private sealed record InvReportCol(string Key, string Label, bool IsNum = false);
    private sealed record InvReportPayload(
        string ReportKey,
        string Title,
        List<InvReportCol> Columns,
        List<Dictionary<string, object?>> Rows,
        Dictionary<string, decimal> Totals
    );

    private static string GetInvReportErr(string key) => key switch
    {
        "RPTVIEW_TOTAL_STOCKIN" => "ErrCarSv.Ser_InventoryReport_In",
        "RPTVIEW_TOTAL_INOUTDATE" => "ErrCarSv.Ser_InventoryReport_InOut",
        _ => "ErrCarSv.Ser_InventoryReport_InOutBalance"
    };

    private static async Task<InvReportPayload> BuildInvReportAsync(
        AppDbContext db, Guid orgId, string key, DateTime fromDate, DateTime toDate, string? supplierId, string? dealerCode)
    {
        var endBound = toDate.Date.AddDays(1).AddSeconds(-1);
        var dlF = (dealerCode ?? "").Trim();
        var supF = (supplierId ?? "").Trim();

        var parts = await db.ServiceParts.Where(p => p.OrgId == orgId).AsNoTracking().ToListAsync();
        var partByCode = parts.GroupBy(p => p.PartCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First(), StringComparer.OrdinalIgnoreCase);

        if (key == "RPTVIEW_TOTAL_STOCKIN")
        {
            var siHeaders = await db.PartStockIns
                .Where(si => si.OrgId == orgId && si.Status == "3" && si.StockInDate >= fromDate && si.StockInDate <= endBound)
                .AsNoTracking().ToListAsync();
            if (dlF.Length > 0)
                siHeaders = siHeaders.Where(si => string.Equals(si.DealerCode, dlF, StringComparison.OrdinalIgnoreCase)).ToList();
            if (supF.Length > 0 && supF != "0")
                siHeaders = siHeaders.Where(si => string.Equals(si.SupplierID, supF, StringComparison.OrdinalIgnoreCase)).ToList();

            var siMap = siHeaders.ToDictionary(x => x.Id);
            var siIds = siMap.Keys.ToList();
            var lines = siIds.Count == 0
                ? new List<PartStockInLine>()
                : await db.PartStockInLines.Where(l => l.OrgId == orgId && siIds.Contains(l.StockInId)).AsNoTracking().ToListAsync();

            var rows = lines.Select(l =>
            {
                var h = siMap[l.StockInId];
                partByCode.TryGetValue(l.PartCode, out var mp);
                var total = Math.Round(l.Quantity * l.Price, 2, MidpointRounding.AwayFromZero);
                var vatAmt = Math.Round(l.VAT * l.Price * l.Quantity * 0.01m, 2, MidpointRounding.AwayFromZero);
                return new Dictionary<string, object?>
                {
                    ["partCode"] = l.PartCode,
                    ["date"] = h.StockInDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["stockInNo"] = h.StockInNo,
                    ["partId"] = mp?.PartID ?? mp?.Id.ToString(CultureInfo.InvariantCulture) ?? "",
                    ["vieName"] = l.PartName ?? mp?.PartName ?? l.PartCode,
                    ["unit"] = l.Unit ?? mp?.Unit ?? "",
                    ["quantity"] = l.Quantity,
                    ["price"] = l.Price,
                    ["total"] = total,
                    ["vat"] = l.VAT,
                    ["vatAmount"] = vatAmt,
                    ["location"] = l.Location ?? ""
                };
            }).OrderBy(r => r["date"]).ThenBy(r => r["stockInNo"]).ToList();

            var cols = new List<InvReportCol>
            {
                new("partCode", "Mã PT"),
                new("date", "Ngày nhập"),
                new("stockInNo", "Số phiếu nhập"),
                new("vieName", "Tên phụ tùng"),
                new("unit", "ĐVT"),
                new("quantity", "Số lượng", true),
                new("price", "Đơn giá", true),
                new("total", "Thành tiền", true),
                new("vat", "VAT %", true),
                new("vatAmount", "Tiền VAT", true),
                new("location", "Vị trí")
            };
            var totals = new Dictionary<string, decimal>
            {
                ["quantity"] = rows.Sum(r => Convert.ToDecimal(r["quantity"] ?? 0m)),
                ["total"] = rows.Sum(r => Convert.ToDecimal(r["total"] ?? 0m)),
                ["vatAmount"] = rows.Sum(r => Convert.ToDecimal(r["vatAmount"] ?? 0m))
            };
            return new InvReportPayload(key, "Tổng hợp nhập kho (Ser_InventoryReport_In)", cols, rows, totals);
        }

        if (key == "RPTVIEW_TOTAL_INOUTDATE")
        {
            var rows = new List<Dictionary<string, object?>>();

            // Xuất kho theo ngày (Status == "3")
            var soHeaders = await db.PartStockOuts
                .Where(so => so.OrgId == orgId && so.Status == "3" && so.StockOutDate >= fromDate && so.StockOutDate <= endBound)
                .AsNoTracking().ToListAsync();
            if (dlF.Length > 0)
                soHeaders = soHeaders.Where(so => string.Equals(so.DealerCode, dlF, StringComparison.OrdinalIgnoreCase)).ToList();
            var soMap = soHeaders.ToDictionary(x => x.Id);
            var soIds = soMap.Keys.ToList();
            var soLines = soIds.Count == 0
                ? new List<PartStockOutLine>()
                : await db.PartStockOutLines.Where(l => l.OrgId == orgId && soIds.Contains(l.StockOutId)).AsNoTracking().ToListAsync();

            var soLinks = soIds.Count == 0
                ? new List<SerStockOutOrderStockOut>()
                : await db.SerStockOutOrderStockOuts.Where(l => l.OrgId == orgId && soIds.Contains(l.StockOutId)).ToListAsync();
            var orderIds = soLinks.Select(l => l.StockOutOrderId).Distinct().ToList();
            var orders = orderIds.Count == 0
                ? new Dictionary<long, string>()
                : (await db.SerStockOutOrders.Where(o => o.OrgId == orgId && orderIds.Contains(o.Id)).ToListAsync())
                    .ToDictionary(o => o.Id, o => o.RONo ?? o.StockOutOrderNo);
            var soToRo = soLinks.GroupBy(l => l.StockOutId)
                .ToDictionary(g => g.Key, g => orders.TryGetValue(g.First().StockOutOrderId, out var rn) ? rn : "");

            foreach (var l in soLines)
            {
                var h = soMap[l.StockOutId];
                partByCode.TryGetValue(l.PartCode, out var mp);
                var price = l.Price ?? mp?.Price ?? 0m;
                var amt = Math.Round(l.Quantity * price, 2, MidpointRounding.AwayFromZero);
                rows.Add(new Dictionary<string, object?>
                {
                    ["date"] = h.StockOutDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["partName"] = l.PartName ?? mp?.PartName ?? l.PartCode,
                    ["partCode"] = l.PartCode,
                    ["partUnit"] = l.UnitCode ?? mp?.Unit ?? "",
                    ["inQuantity"] = "-",
                    ["outQuantity"] = l.Quantity,
                    ["inPrice"] = price,
                    ["amount"] = amt,
                    ["roSupplierNo"] = soToRo.TryGetValue(h.Id, out var rn) && rn.Length > 0 ? rn : h.StockOutNo
                });
            }

            // Nhập kho theo ngày (Status == "3")
            var siHeaders = await db.PartStockIns
                .Where(si => si.OrgId == orgId && si.Status == "3" && si.StockInDate >= fromDate && si.StockInDate <= endBound)
                .AsNoTracking().ToListAsync();
            if (dlF.Length > 0)
                siHeaders = siHeaders.Where(si => string.Equals(si.DealerCode, dlF, StringComparison.OrdinalIgnoreCase)).ToList();
            var supMap = (await db.SerMstSuppliers.Where(s => s.OrgId == orgId).ToListAsync())
                .GroupBy(s => s.SupplierID ?? s.SupplierCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(gg => gg.Key, gg => gg.First().SupplierCode, StringComparer.OrdinalIgnoreCase);
            var siMap = siHeaders.ToDictionary(x => x.Id);
            var siIds = siMap.Keys.ToList();
            var siLines = siIds.Count == 0
                ? new List<PartStockInLine>()
                : await db.PartStockInLines.Where(l => l.OrgId == orgId && siIds.Contains(l.StockInId)).AsNoTracking().ToListAsync();

            foreach (var l in siLines)
            {
                var h = siMap[l.StockInId];
                partByCode.TryGetValue(l.PartCode, out var mp);
                var supCode = !string.IsNullOrWhiteSpace(h.SupplierID) && supMap.TryGetValue(h.SupplierID, out var sc) ? sc : h.StockInNo;
                rows.Add(new Dictionary<string, object?>
                {
                    ["date"] = h.StockInDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["partName"] = l.PartName ?? mp?.PartName ?? l.PartCode,
                    ["partCode"] = l.PartCode,
                    ["partUnit"] = l.Unit ?? mp?.Unit ?? "",
                    ["inQuantity"] = l.Quantity,
                    ["outQuantity"] = "-",
                    ["inPrice"] = 0m,
                    ["amount"] = 0m,
                    ["roSupplierNo"] = supCode
                });
            }

            rows = rows.OrderBy(r => r["date"]).ThenBy(r => r["partCode"]).ToList();
            var cols = new List<InvReportCol>
            {
                new("date", "Ngày"),
                new("partCode", "Mã PT"),
                new("partName", "Tên phụ tùng"),
                new("partUnit", "ĐVT"),
                new("inQuantity", "SL nhập", true),
                new("outQuantity", "SL xuất", true),
                new("inPrice", "Đơn giá", true),
                new("amount", "Thành tiền", true),
                new("roSupplierNo", "Số RO / NCC")
            };
            var totals = new Dictionary<string, decimal>
            {
                ["amount"] = rows.Sum(r => Convert.ToDecimal(r["amount"] ?? 0m))
            };
            return new InvReportPayload(key, "Tổng hợp nhập xuất theo ngày (Ser_InventoryReport_InOut)", cols, rows, totals);
        }

        // RPTVIEW_TOTAL_STOCKINOUTBALANCE — dùng lại logic nhập xuất tồn qua PartInstance + SerInvStockBalance
        var instQuery = db.PartInstances.Where(pi => pi.OrgId == orgId && pi.Status != "4" && pi.Status != "5");
        if (dlF.Length > 0)
            instQuery = instQuery.Where(pi => pi.DealerCode != null && pi.DealerCode.ToUpper() == dlF.ToUpper());
        var instances = await instQuery.AsNoTracking().ToListAsync();
        var balances = await db.SerInvStockBalances
            .Where(sb => sb.OrgId == orgId && (dlF.Length == 0 || (sb.DealerCode != null && sb.DealerCode.ToUpper() == dlF.ToUpper())))
            .ToListAsync();
        var soCancelledIds = (await db.PartStockOuts
            .Where(so => so.OrgId == orgId && (so.Status == "4" || so.Status == "5"))
            .Select(so => so.Id)
            .ToListAsync()).ToHashSet();

        var partKeys = instances.Select(pi => pi.PartCode.ToUpperInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var sb in balances)
        {
            var mp = parts.FirstOrDefault(p => string.Equals(p.PartID, sb.PartID, StringComparison.OrdinalIgnoreCase) || string.Equals(p.PartCode, sb.PartID, StringComparison.OrdinalIgnoreCase));
            if (mp is not null) partKeys.Add(mp.PartCode.ToUpperInvariant());
        }

        var balRows = new List<Dictionary<string, object?>>();
        foreach (var pc in partKeys.OrderBy(x => x))
        {
            partByCode.TryGetValue(pc, out var mp);
            var list = instances.Where(pi => string.Equals(pi.PartCode, pc, StringComparison.OrdinalIgnoreCase)).ToList();
            decimal sld, tgd, sln = 0m, tgn = 0m, slx = 0m, tgx = 0m, tgson = 0m;
            if (list.Count > 0)
            {
                decimal CalcInCost(PartInstance x) =>
                    (x.SIPrice ?? mp?.Cost ?? 0m) * x.Quantity * (1m + (x.SIVAT ?? 0m) * 0.01m);

                var inBef = list.Where(pi => pi.DateIn.HasValue && pi.DateIn.Value < fromDate).ToList();
                var outBef = list.Where(pi =>
                    (pi.Status == "2" || string.Equals(pi.Status, "OUTSTOCK", StringComparison.OrdinalIgnoreCase))
                    && pi.DateOut.HasValue && pi.DateOut.Value < fromDate
                    && (!pi.StockOutId.HasValue || !soCancelledIds.Contains(pi.StockOutId.Value))).ToList();
                sld = inBef.Sum(x => x.Quantity) - outBef.Sum(x => x.Quantity);
                tgd = inBef.Sum(CalcInCost) - outBef.Sum(CalcInCost);

                var inPer = list.Where(pi => pi.DateIn.HasValue && pi.DateIn.Value >= fromDate && pi.DateIn.Value <= endBound).ToList();
                sln = inPer.Sum(x => x.Quantity);
                tgn = inPer.Sum(CalcInCost);

                var outPer = list.Where(pi =>
                    (pi.Status == "2" || string.Equals(pi.Status, "OUTSTOCK", StringComparison.OrdinalIgnoreCase))
                    && pi.DateOut.HasValue && pi.DateOut.Value >= fromDate && pi.DateOut.Value <= endBound
                    && (!pi.StockOutId.HasValue || !soCancelledIds.Contains(pi.StockOutId.Value))).ToList();
                slx = outPer.Sum(x => x.Quantity);
                tgx = outPer.Sum(x => (x.SOPrice ?? mp?.Price ?? 0m) * x.Quantity);
                tgson = outPer.Sum(CalcInCost);
            }
            else
            {
                sld = balances.Where(sb => mp is not null && (string.Equals(sb.PartID, mp.PartID, StringComparison.OrdinalIgnoreCase) || string.Equals(sb.PartID, pc, StringComparison.OrdinalIgnoreCase)))
                    .Sum(sb => sb.InStockQuantity);
                tgd = sld * (mp?.Cost ?? 0m);
            }
            var slc = sld + sln - slx;
            var tgc = tgd + tgn - tgson;
            balRows.Add(new Dictionary<string, object?>
            {
                ["partCode"] = pc,
                ["vieName"] = mp?.PartName ?? pc,
                ["unit"] = mp?.Unit ?? "",
                ["sld"] = Math.Round(sld, 2, MidpointRounding.AwayFromZero),
                ["tgd"] = Math.Round(tgd, 0, MidpointRounding.AwayFromZero),
                ["sln"] = Math.Round(sln, 2, MidpointRounding.AwayFromZero),
                ["tgn"] = Math.Round(tgn, 0, MidpointRounding.AwayFromZero),
                ["slx"] = Math.Round(slx, 2, MidpointRounding.AwayFromZero),
                ["tgx"] = Math.Round(tgx, 0, MidpointRounding.AwayFromZero),
                ["slc"] = Math.Round(slc, 2, MidpointRounding.AwayFromZero),
                ["tgc"] = Math.Round(tgc, 0, MidpointRounding.AwayFromZero)
            });
        }

        var balCols = new List<InvReportCol>
        {
            new("partCode", "Mã PT"),
            new("vieName", "Tên phụ tùng"),
            new("unit", "ĐVT"),
            new("sld", "SL đầu", true),
            new("tgd", "TG đầu", true),
            new("sln", "SL nhập", true),
            new("tgn", "TG nhập", true),
            new("slx", "SL xuất", true),
            new("tgx", "TG xuất", true),
            new("slc", "SL cuối", true),
            new("tgc", "TG cuối", true)
        };
        var balTotals = new Dictionary<string, decimal>
        {
            ["tgd"] = balRows.Sum(r => Convert.ToDecimal(r["tgd"] ?? 0m)),
            ["tgn"] = balRows.Sum(r => Convert.ToDecimal(r["tgn"] ?? 0m)),
            ["tgx"] = balRows.Sum(r => Convert.ToDecimal(r["tgx"] ?? 0m)),
            ["tgc"] = balRows.Sum(r => Convert.ToDecimal(r["tgc"] ?? 0m))
        };
        return new InvReportPayload(key, "Tổng hợp nhập - xuất - tồn (Ser_InventoryReport_InOutBalance)", balCols, balRows, balTotals);
    }

    private sealed record CountCusOnlyHtcRow(
        string CusId,
        string CarId,
        string PlateNo,
        string RONo,
        string TradeMarkNameModel,
        string CusName,
        string Phone,
        string FrameNo,
        string CheckInDate,
        string Address,
        string CusRequest,
        string FinishedDate
    );

    private static async Task<List<CountCusOnlyHtcRow>> BuildCountCusOnlyHtcAsync(
        AppDbContext db, Guid orgId, string dealerCode, DateTime fromDate, DateTime toDate,
        string? vin, string? plateNo, string? model, bool? queryFullHistory)
    {
        var dl = dealerCode.Trim().ToUpperInvariant();
        var endBound = toDate.Date.AddDays(1).AddSeconds(-1);
        var q = db.RepairOrders.Where(r => r.OrgId == orgId
            && (r.Status == "PAID" || r.Status == "FNS")
            && r.DealerCode != null && r.DealerCode.ToUpper() == dl
            && (r.CheckInDate ?? r.CreatedAt) >= fromDate
            && (r.CheckInDate ?? r.CreatedAt) <= endBound);

        if (queryFullHistory == false)
        {
            var cutoff = DateTime.Today.AddYears(-1);
            q = q.Where(r => (r.CheckInDate ?? r.CreatedAt) >= cutoff);
        }

        var ros = await q.OrderBy(r => r.CusName ?? "").ThenByDescending(r => r.CheckInDate ?? r.CreatedAt).AsNoTracking().ToListAsync();
        var cars = (await db.ServiceCars.Where(c => c.OrgId == orgId).ToListAsync())
            .GroupBy(c => c.FrameNo, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First(), StringComparer.OrdinalIgnoreCase);
        var customers = (await db.ServiceCustomers.Where(c => c.OrgId == orgId).ToListAsync())
            .GroupBy(c => c.CusCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First(), StringComparer.OrdinalIgnoreCase);
        var models = (await db.ServiceModels.Where(m => m.OrgId == orgId).AsNoTracking().ToListAsync())
            .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First().ModelName ?? gg.Key, StringComparer.OrdinalIgnoreCase);
        var tms = (await db.ServiceTradeMarks.Where(tm => tm.OrgId == orgId).ToListAsync())
            .GroupBy(tm => tm.TradeMarkCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First().TradeMarkName ?? gg.Key, StringComparer.OrdinalIgnoreCase);

        var vinF = (vin ?? "").Trim();
        var plateF = (plateNo ?? "").Trim().Replace(" ", "");
        var modelF = (model ?? "").Trim();

        var result = new List<CountCusOnlyHtcRow>();
        foreach (var r in ros)
        {
            ServiceCar? car = null;
            if (!string.IsNullOrWhiteSpace(r.Vin)) cars.TryGetValue(r.Vin, out car);
            ServiceCustomer? cus = null;
            var cusId = FirstNonEmpty(r.CusID, car?.CusID);
            if (cusId.Length > 0) customers.TryGetValue(cusId, out cus);

            var effPlate = FirstNonEmpty(r.LicensePlate, car?.PlateNo).Replace(" ", "");
            var effVin = FirstNonEmpty(r.Vin, car?.FrameNo);
            var tmCode = FirstNonEmpty(r.TradeMarkCode, car?.TradeMark);
            var tmName = tmCode.Length > 0 && tms.TryGetValue(tmCode, out var tn) ? tn : tmCode;
            var mdCode = FirstNonEmpty(r.ModelID, car?.ModelCode);
            var mdName = mdCode.Length > 0 && models.TryGetValue(mdCode, out var mn) ? mn : mdCode;
            var tmModel = FirstNonEmpty(r.TrademarkNameModel, string.IsNullOrEmpty(tmName) ? mdName : $"{tmName} - {mdName}");

            if (vinF.Length > 0 && !effVin.Contains(vinF, StringComparison.OrdinalIgnoreCase)) continue;
            if (plateF.Length > 0 && !effPlate.Contains(plateF, StringComparison.OrdinalIgnoreCase)) continue;
            if (modelF.Length > 0 && !tmModel.Contains(modelF, StringComparison.OrdinalIgnoreCase)) continue;

            var phone = FirstNonEmpty(ServiceModuleConst.CombineCusPhone(r.CusTel, r.CusMobile), cus?.Tel, cus?.Mobile).Replace(" ", "");
            result.Add(new CountCusOnlyHtcRow(
                cusId,
                car?.Id.ToString(CultureInfo.InvariantCulture) ?? "",
                effPlate,
                "LS-" + r.RONo,
                tmModel,
                FirstNonEmpty(r.CusName, cus?.CusName),
                phone,
                effVin,
                (r.CheckInDate ?? r.CreatedAt).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                FirstNonEmpty(r.CusAddress, cus?.Address),
                r.CusRequest ?? "",
                r.FinishedDate?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? ""
            ));
        }

        return result.OrderBy(x => x.CusName).ToList();
    }

    private sealed record CountCusToHtcRow(
        string CusId,
        string CarId,
        string DealerCode,
        string PlateNo,
        string RONo,
        string TradeMarkNameModel,
        string CusName,
        string Phone,
        string FrameNo,
        string CheckInDate,
        string Address,
        string CusRequest,
        string TradeMarkName
    );

    private static async Task<List<CountCusToHtcRow>> BuildCountCusToHtcAsync(
        AppDbContext db, Guid orgId, string? dealerCode, DateTime fromDate, DateTime toDate,
        bool isHyundai, bool? queryFullHistory)
    {
        var endBound = toDate.Date.AddDays(1).AddSeconds(-1);
        var dlF = (dealerCode ?? "").Trim();
        var q = db.RepairOrders.Where(r => r.OrgId == orgId
            && (r.Status == "PAID" || r.Status == "FNS")
            && (r.CheckInDate ?? r.CreatedAt) >= fromDate
            && (r.CheckInDate ?? r.CreatedAt) <= endBound);
        if (dlF.Length > 0)
            q = q.Where(r => r.DealerCode != null && r.DealerCode.ToUpper() == dlF.ToUpper());
        if (queryFullHistory == false)
        {
            var cutoff = DateTime.Today.AddYears(-1);
            q = q.Where(r => (r.CheckInDate ?? r.CreatedAt) >= cutoff);
        }

        var ros = await q.OrderBy(r => r.CusName ?? "").AsNoTracking().ToListAsync();
        var cars = (await db.ServiceCars.Where(c => c.OrgId == orgId).ToListAsync())
            .GroupBy(c => c.FrameNo, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First(), StringComparer.OrdinalIgnoreCase);
        var customers = (await db.ServiceCustomers.Where(c => c.OrgId == orgId).ToListAsync())
            .GroupBy(c => c.CusCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First(), StringComparer.OrdinalIgnoreCase);
        var models = (await db.ServiceModels.Where(m => m.OrgId == orgId).AsNoTracking().ToListAsync())
            .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First().ModelName ?? gg.Key, StringComparer.OrdinalIgnoreCase);
        var tms = (await db.ServiceTradeMarks.Where(tm => tm.OrgId == orgId).ToListAsync())
            .GroupBy(tm => tm.TradeMarkCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First().TradeMarkName ?? gg.Key, StringComparer.OrdinalIgnoreCase);

        var result = new List<CountCusToHtcRow>();
        foreach (var r in ros)
        {
            ServiceCar? car = null;
            if (!string.IsNullOrWhiteSpace(r.Vin)) cars.TryGetValue(r.Vin, out car);
            ServiceCustomer? cus = null;
            var cusId = FirstNonEmpty(r.CusID, car?.CusID);
            if (cusId.Length > 0) customers.TryGetValue(cusId, out cus);

            var tmCode = FirstNonEmpty(r.TradeMarkCode, car?.TradeMark);
            var tmName = tmCode.Length > 0 && tms.TryGetValue(tmCode, out var tn) ? tn : tmCode;
            if (isHyundai)
            {
                var isHy = tmCode.Contains("HYUNDAI", StringComparison.OrdinalIgnoreCase)
                    || tmName.Contains("HYUNDAI", StringComparison.OrdinalIgnoreCase)
                    || (r.TrademarkNameModel ?? "").Contains("HYUNDAI", StringComparison.OrdinalIgnoreCase);
                if (!isHy) continue;
            }

            var mdCode = FirstNonEmpty(r.ModelID, car?.ModelCode);
            var mdName = mdCode.Length > 0 && models.TryGetValue(mdCode, out var mn) ? mn : mdCode;
            var tmModel = FirstNonEmpty(r.TrademarkNameModel, string.IsNullOrEmpty(tmName) ? mdName : $"{tmName} - {mdName}");

            result.Add(new CountCusToHtcRow(
                cusId,
                car?.Id.ToString(CultureInfo.InvariantCulture) ?? "",
                r.DealerCode ?? "",
                FirstNonEmpty(r.LicensePlate, car?.PlateNo),
                "LS-" + r.RONo,
                tmModel,
                FirstNonEmpty(r.CusName, cus?.CusName),
                FirstNonEmpty(ServiceModuleConst.CombineCusPhone(r.CusTel, r.CusMobile), cus?.Tel, cus?.Mobile),
                FirstNonEmpty(r.Vin, car?.FrameNo),
                (r.CheckInDate ?? r.CreatedAt).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                FirstNonEmpty(r.CusAddress, cus?.Address),
                r.CusRequest ?? "",
                tmName
            ));
        }

        return result.OrderBy(x => x.CusName).ToList();
    }

    private sealed record RoStatisticPartRow(
        long RoId,
        string RONo,
        string CheckInDate,
        string PartId,
        string PartCode,
        string VieName,
        decimal Factor,
        decimal Quantity,
        decimal Price,
        decimal VAT,
        string PlateNo,
        string CusName,
        decimal Amount
    );

    private static async Task<List<RoStatisticPartRow>> BuildRoStatisticPartAsync(
        AppDbContext db, Guid orgId, string? dealerCode, DateTime fromDate, DateTime toDate)
    {
        var endBound = toDate.Date.AddDays(1).AddSeconds(-1);
        var dlF = (dealerCode ?? "").Trim();
        var qRo = db.RepairOrders.Where(r => r.OrgId == orgId
            && (r.CheckInDate ?? r.CreatedAt) >= fromDate
            && (r.CheckInDate ?? r.CreatedAt) <= endBound);
        if (dlF.Length > 0)
            qRo = qRo.Where(r => r.DealerCode != null && r.DealerCode.ToUpper() == dlF.ToUpper());

        var ros = await qRo.OrderBy(r => r.RONo).AsNoTracking().ToListAsync();
        if (ros.Count == 0) return new List<RoStatisticPartRow>();

        var roMap = ros.ToDictionary(r => r.Id);
        var roIds = roMap.Keys.ToList();
        var ptItems = await db.RoPartItems.Where(p => p.OrgId == orgId && roIds.Contains(p.RoId)).ToListAsync();
        var parts = (await db.ServiceParts.Where(p => p.OrgId == orgId).AsNoTracking().ToListAsync())
            .GroupBy(p => p.PartCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First(), StringComparer.OrdinalIgnoreCase);

        var rows = new List<RoStatisticPartRow>();
        foreach (var p in ptItems)
        {
            if (!roMap.TryGetValue(p.RoId, out var ro)) continue;
            parts.TryGetValue(p.PartCode, out var mp);
            var factor = p.Factor;
            var qty = p.NeedQty;
            var price = p.UnitPrice;
            var vat = p.Vat;
            var amt = Math.Round(factor * price * qty * (1m + vat * 0.01m), 2, MidpointRounding.AwayFromZero);

            rows.Add(new RoStatisticPartRow(
                ro.Id,
                "LS-" + ro.RONo,
                (ro.CheckInDate ?? ro.CreatedAt).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                mp?.PartID ?? mp?.Id.ToString(CultureInfo.InvariantCulture) ?? p.PartCode,
                p.PartCode,
                FirstNonEmpty(p.PartName, mp?.PartName, p.PartCode),
                factor,
                qty,
                price,
                vat,
                ro.LicensePlate,
                ro.CusName ?? "",
                amt
            ));
        }

        return rows.OrderBy(r => r.RONo).ThenBy(r => r.PartCode).ToList();
    }

    private sealed record XeLuuKhoRow(
        string DealerCode,
        string DealerName,
        string ModelCode,
        string ModelCarSv,
        string VIN,
        string StoreDate,
        string DeliveryEndDate,
        string OrginalCode
    );

    private static async Task<List<XeLuuKhoRow>> BuildXeLuuKhoAsync(
        AppDbContext db, Guid orgId, string? dealerCode, string? modelCode, string? vin,
        DateTime? storeFrom, DateTime? storeTo, DateTime? deliveryFrom, DateTime? deliveryTo,
        bool? queryFullHistory)
    {
        var dlF = (dealerCode ?? "").Trim();
        var mdF = (modelCode ?? "").Trim();
        var vnF = (vin ?? "").Trim();

        var q = db.InvCarWarranties.Where(x => x.OrgId == orgId);
        if (dlF.Length > 0)
            q = q.Where(x => x.DealerCode != null && x.DealerCode.ToUpper() == dlF.ToUpper());
        if (vnF.Length > 0)
        {
            var pat = "%" + EscapeLike(vnF) + "%";
            q = q.Where(x => EF.Functions.Like(x.VIN, pat, "\\"));
        }
        if (storeFrom.HasValue)
            q = q.Where(x => x.ReceiveDate.HasValue && x.ReceiveDate.Value >= storeFrom.Value);
        if (storeTo.HasValue)
        {
            var end = storeTo.Value.AddDays(1);
            q = q.Where(x => x.ReceiveDate.HasValue && x.ReceiveDate.Value < end);
        }
        if (deliveryFrom.HasValue)
            q = q.Where(x => x.DeliveryDate.HasValue && x.DeliveryDate.Value >= deliveryFrom.Value);
        if (deliveryTo.HasValue)
        {
            var end = deliveryTo.Value.AddDays(1);
            q = q.Where(x => x.DeliveryDate.HasValue && x.DeliveryDate.Value < end);
        }
        if (queryFullHistory == false)
        {
            var cutoff = DateTime.Today.AddYears(-1);
            q = q.Where(x => (x.ReceiveDate ?? x.DeliveryDate ?? x.CreateDTime ?? DateTime.Today) >= cutoff);
        }

        var list = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.VIN).AsNoTracking().ToListAsync();
        var dealers = (await db.Dealers.Where(d => d.OrgId == orgId).ToListAsync())
            .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First().DealerName ?? gg.Key, StringComparer.OrdinalIgnoreCase);
        var vinModels = (await db.MstVinModelOrginals.Where(v => v.OrgId == orgId && v.FlagActive == "1").ToListAsync())
            .GroupBy(v => v.VINCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First(), StringComparer.OrdinalIgnoreCase);

        var rows = new List<XeLuuKhoRow>();
        foreach (var x in list)
        {
            var vUp = (x.VIN ?? "").Trim().ToUpperInvariant();
            MstVinModelOrginal? match = null;
            if (vUp.Length >= 5 && vinModels.TryGetValue(vUp[..5], out var m5)) match = m5;
            else if (vUp.Length >= 4 && vinModels.TryGetValue(vUp[..4], out var m4)) match = m4;

            var modelCarSv = FirstNonEmpty(match?.ModelCode, x.ModelCode);
            if (mdF.Length > 0 && !string.Equals(modelCarSv, mdF, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(x.ModelCode, mdF, StringComparison.OrdinalIgnoreCase))
                continue;

            var dl = x.DealerCode ?? "";
            rows.Add(new XeLuuKhoRow(
                dl,
                dl.Length > 0 && dealers.TryGetValue(dl, out var dn) ? dn : dl,
                x.ModelCode ?? modelCarSv,
                modelCarSv,
                x.VIN ?? "",
                x.ReceiveDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                x.DeliveryDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                match?.OrginalCode ?? ""
            ));
        }

        return rows;
    }

    private sealed record CarWarrantyExtRow(
        int Index,
        string WrtReneCateCode,
        string WrtReneCateName,
        string WrtReneDate,
        string Remark,
        string LogLUDateTime
    );

    private sealed record CarWarrantyInfoPayload(
        string FullName,
        string PhoneNo,
        string IDCardNo,
        string ProvinceName,
        string DistrictName,
        string Address,
        string PlateNo,
        string VIN,
        string EngineNo,
        string TradeMarkCode,
        string ModelName,
        string ColorName,
        string DeliveryDate,
        string WarrantyExpiresDate,
        string CusConfirmedWarrantyDate,
        string BatteryNo,
        string SerialNo,
        string WarrantyKM,
        List<CarWarrantyExtRow> Extensions
    );

    private static async Task<CarWarrantyInfoPayload?> BuildCarWarrantyInfoAsync(
        AppDbContext db, Guid orgId, string plateNoUpper, string vinUpper)
    {
        var qCar = db.ServiceCars.Where(c => c.OrgId == orgId);
        if (plateNoUpper.Length > 0)
            qCar = qCar.Where(c => c.PlateNo != null && c.PlateNo.ToUpper() == plateNoUpper);
        if (vinUpper.Length > 0)
            qCar = qCar.Where(c => c.FrameNo.ToUpper() == vinUpper);

        var car = await qCar.FirstOrDefaultAsync();
        InvCarWarranty? invCar = null;
        if (vinUpper.Length > 0)
            invCar = await db.InvCarWarranties.FirstOrDefaultAsync(w => w.OrgId == orgId && w.VIN.ToUpper() == vinUpper);
        else if (plateNoUpper.Length > 0)
            invCar = await db.InvCarWarranties.FirstOrDefaultAsync(w => w.OrgId == orgId && w.PlateNo != null && w.PlateNo.ToUpper() == plateNoUpper);

        var effVin = FirstNonEmpty(car?.FrameNo, invCar?.VIN, vinUpper);
        if (car is null && invCar is null) return null;

        ServiceCustomer? cus = null;
        if (!string.IsNullOrWhiteSpace(car?.CusID))
            cus = await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == orgId && c.CusCode == car.CusID);

        var ro = await db.RepairOrders
            .Where(r => r.OrgId == orgId && ((effVin.Length > 0 && r.Vin != null && r.Vin.ToUpper() == effVin.ToUpper())
                || (plateNoUpper.Length > 0 && r.LicensePlate.ToUpper() == plateNoUpper)))
            .OrderByDescending(r => r.CheckInDate ?? r.CreatedAt)
            .FirstOrDefaultAsync();

        var modelCode = FirstNonEmpty(car?.ModelCode, invCar?.ModelCode, ro?.ModelID);
        var modelName = modelCode.Length > 0
            ? (await db.ServiceModels.Where(m => m.OrgId == orgId && m.ModelCode == modelCode).Select(m => m.ModelName).FirstOrDefaultAsync() ?? modelCode)
            : "";

        var exts = effVin.Length == 0
            ? new List<WarrantyExtensionDateLog>()
            : await db.WarrantyExtensionDateLogs
                .Where(e => e.OrgId == orgId && e.VIN.ToUpper() == effVin.ToUpper() && e.FlagActive == "1")
                .OrderByDescending(e => e.ExtensionDate ?? e.UpdatedAt)
                .AsNoTracking().ToListAsync();

        var extRows = exts.Select((e, idx) => new CarWarrantyExtRow(
            idx + 1,
            e.ExtCategoryCode ?? "",
            e.ExtCategoryName ?? "",
            e.ExtensionDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
            e.Remark ?? "",
            e.UpdatedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        )).ToList();

        var provinceName = "";
        if (!string.IsNullOrWhiteSpace(cus?.ProvinceCode))
        {
            var provCode = cus.ProvinceCode.Trim().ToUpperInvariant();
            provinceName = (await db.MstProvinces
                .Where(p => p.OrgId == orgId && p.ProvinceCode.ToUpper() == provCode)
                .Select(p => p.ProvinceName)
                .FirstOrDefaultAsync()) ?? cus.ProvinceCode;
        }
        var districtName = "";
        if (!string.IsNullOrWhiteSpace(cus?.DistrictCode))
        {
            var distCode = cus.DistrictCode.Trim().ToUpperInvariant();
            var provCode = (cus.ProvinceCode ?? "").Trim().ToUpperInvariant();
            districtName = (await db.MstDistricts
                .Where(d => d.OrgId == orgId
                    && d.DistrictCode.ToUpper() == distCode
                    && (provCode.Length == 0 || d.ProvinceCode.ToUpper() == provCode))
                .Select(d => d.DistrictName)
                .FirstOrDefaultAsync()) ?? cus.DistrictCode;
        }

        return new CarWarrantyInfoPayload(
            FirstNonEmpty(cus?.CusName, car?.CusName, invCar?.CustomerName, ro?.CusName),
            FirstNonEmpty(cus?.Mobile, cus?.Tel, car?.CusMobile, invCar?.CustomerPhoneNo, ro?.CusMobile),
            cus?.IDCardNo ?? "",
            provinceName,
            districtName,
            FirstNonEmpty(cus?.Address, ro?.CusAddress),
            FirstNonEmpty(car?.PlateNo, invCar?.PlateNo, ro?.LicensePlate),
            effVin,
            FirstNonEmpty(car?.EngineNo, invCar?.EngineNo, ro?.EngineNo),
            FirstNonEmpty(car?.TradeMark, ro?.TradeMarkCode),
            modelName,
            FirstNonEmpty(car?.ColorCode, invCar?.ColorCode, ro?.ColorCode),
            (invCar?.DeliveryDate ?? car?.WarrantyRegistrationDate)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
            (car?.WarrantyExpiresDate ?? ro?.WarrantyExpiresDate)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
            (car?.CusConfirmedWarrantyDate ?? invCar?.CustomerConfirmDate)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
            FirstNonEmpty(car?.BatteryNo, ro?.BatteryNo),
            FirstNonEmpty(car?.SerialNo, ro?.SerialNo),
            FirstNonEmpty(ro?.WarrantyKM?.ToString("0", CultureInfo.InvariantCulture), invCar?.WarrantyKm),
            extRows
        );
    }

    private static bool TryParseDate(string? s, out DateTime dt)
    {
        dt = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        return DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)
            || DateTime.TryParse(s.Trim(), out dt);
    }

    private static string EscapeLike(string input)
        => input.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static string FirstNonEmpty(params string?[] vals)
        => vals.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "";

    private static string CsvEsc(string? val)
    {
        var s = val ?? "";
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }
}

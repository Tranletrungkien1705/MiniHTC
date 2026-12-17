using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Wave 4 của Module Service (tách độc lập hoàn toàn, KHÔNG chạm Program.cs) — port 1:1 10 màn hình FrmSer* CHUA_CO / UNG_VIEN:
/// 1. FrmSer_OrderComplainMng.cs            → /ser_order_complain_mng.html            + /api/mod-service/order-complains/mng*
/// 2. FrmSer_CampaignMarketingMng.cs        → /ser_campaign_marketing_mng.html        + /api/mod-service/campaign-marketing*
/// 3. FrmSer_CampaignMarketingDetail.cs     → /ser_campaign_marketing_detail.html     + /api/mod-service/campaign-marketing/{no}*
/// 4. FrmSer_CampaignMarketingDealerMng.cs  → /ser_campaign_marketing_dealer_mng.html + /api/mod-service/campaign-marketing?isDealerView=true
/// 5. FrmSer_CampaignMarketingDealerDetail.cs → /ser_campaign_marketing_dealer_detail.html + /api/mod-service/campaign-marketing/dealer/{no}*
/// 6. FrmSerInventoryAccStockIn.cs          → /ser_inventory_acc_stock_in.html        + /api/mod-service/inventory-acc/stock-in*
/// 7. FrmSerInventoryAccStockOut01.cs       → /ser_inventory_acc_stock_out_01.html    + /api/mod-service/inventory-acc/stock-out-01*
/// 8. FrmSerMstFilePathVideoSearch.cs       → /ser_mst_file_path_video_search.html    + /api/mod-service/mst-file-path-videos*
/// 9. FrmSerMstModelAudImageSearch.cs       → /ser_mst_model_aud_image_search.html    + /api/mod-service/mst-model-aud-images*
/// 10. FrmServiceReportListReport.cs        → /ser_service_report_list.html           + /api/mod-service/service-reports*
/// </summary>
public static class ServiceModuleWave4Endpoints
{
    private static readonly Regex VideoCodeInvalidRegex = new(@"[^A-Za-z0-9\-_.]", RegexOptions.Compiled);

    public static void MapModuleServiceWave4(this WebApplication app)
    {
        var g = app.MapGroup("/api/mod-service").RequireAuthorization();

        // =========================================================================
        // 0. DANH MỤC TRA CỨU WAVE 4
        // =========================================================================
        g.MapGet("/wave4-lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.Status == "1" || d.FlagActive == "1"))
                .OrderBy(d => d.DealerCode)
                .Select(d => new { dealerCode = d.DealerCode, dealerName = d.DealerName })
                .ToListAsync();

            var complainTypes = await db.MstOrderComplainTypes
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.OrderComplainType)
                .Select(x => new
                {
                    orderComplainType = x.OrderComplainType,
                    orderComplainTypeName = x.OrderComplainTypeName ?? x.OrderComplainType
                })
                .ToListAsync();

            var carModels = await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .OrderBy(m => m.ModelCode)
                .Select(m => new { modelCode = m.ModelCode, modelName = m.ModelName ?? m.ModelCode })
                .ToListAsync();

            var audTypes = await db.ReceptionFAudTypeMsts
                .Where(a => a.OrgId == t.OrgId && a.FlagActive == "1")
                .OrderBy(a => a.ReceptionFAudType)
                .Select(a => new
                {
                    receptionFAudType = a.ReceptionFAudType,
                    receptionFAudTypeName = a.ReceptionFAudTypeName ?? a.ReceptionFAudType
                })
                .ToListAsync();

            var parts = await db.ServiceParts
                .Where(p => p.OrgId == t.OrgId && p.FlagActive == "1")
                .OrderBy(p => p.PartCode)
                .Take(300)
                .Select(p => new { partCode = p.PartCode, partName = p.PartName ?? p.PartCode, unit = p.Unit ?? "Cái" })
                .ToListAsync();

            var suppliers = await db.SerMstSuppliers
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.SupplierCode)
                .Select(s => new { supplierCode = s.SupplierCode, supplierName = s.SupplierName ?? s.SupplierCode })
                .ToListAsync();

            return Results.Ok(new
            {
                dealers,
                complainTypes,
                carModels,
                audTypes,
                parts,
                suppliers,
                dmsOrderComplainStatuses = ServiceModuleConst.DMSOrderComplainStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
                tstOrderComplainStatuses = new[]
                {
                    new { code = "1", name = "Chờ duyệt" },
                    new { code = "15", name = "Đang xử lý" },
                    new { code = "21", name = "Không chấp thuận khiếu nại" },
                    new { code = "31", name = "Chấp thuận khiếu nại" }
                },
                campaignStatuses = new[]
                {
                    new { code = "P", name = "Chờ duyệt" },
                    new { code = "A", name = "Đã duyệt" }
                },
                reportCatalog = new[]
                {
                    new { key = "RO_SUMARY_DATE", name = "Tổng hợp lệnh theo ngày" },
                    new { key = "SERVICE_SUMARY", name = "Thống kê dịch vụ" },
                    new { key = "SER_RO_SUMARY_NOTRESPONDING", name = "Thống kê lệnh hủy" },
                    new { key = "SER_RO_SUMARY_REVENUE", name = "Tổng hợp doanh thu" },
                    new { key = "SER_RO_REPORTRESULT_REVENUE", name = "Báo cáo kết quả kinh doanh" }
                }
            });
        });

        // =========================================================================
        // MÀN 1: FrmSer_OrderComplainMng.cs — Quản lý khiếu nại đơn phụ tùng
        // =========================================================================
        g.MapGet("/order-complains/mng", async (
            AppDbContext db, ITenantContext t,
            string? orderComplainNo, string? createDTimeFrom, string? createDTimeTo,
            string? dmsStatus, string? tstStatus, string? partCode, string? dealerCode) =>
        {
            if (TryParseDate(createDTimeFrom, out var dtFrom) && TryParseDate(createDTimeTo, out var dtTo) && dtFrom.Date > dtTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_OrderComplain_Get",
                    message = "Từ ngày không được lớn hơn đến ngày!"
                });
            }

            var items = await BuildOrderComplainMngQuery(db, t.OrgId, orderComplainNo, createDTimeFrom, createDTimeTo, dmsStatus, tstStatus, partCode, dealerCode);
            return Results.Ok(new { total = items.Count, items });
        });

        g.MapGet("/order-complains/mng/export", async (
            AppDbContext db, ITenantContext t,
            string? orderComplainNo, string? createDTimeFrom, string? createDTimeTo,
            string? dmsStatus, string? tstStatus, string? partCode, string? dealerCode) =>
        {
            if (TryParseDate(createDTimeFrom, out var dtFrom) && TryParseDate(createDTimeTo, out var dtTo) && dtFrom.Date > dtTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_OrderComplain_Get",
                    message = "Từ ngày không được lớn hơn đến ngày!"
                });
            }
            var rows = await BuildOrderComplainMngQuery(db, t.OrgId, orderComplainNo, createDTimeFrom, createDTimeTo, dmsStatus, tstStatus, partCode, dealerCode);
            var sb = new StringBuilder();
            // Đúng 13 cột InitTableExport() trong FrmSer_OrderComplainMng.cs:248-270
            sb.AppendLine("So khieu nai,So khieu nai NCC,Phan loai khieu nai,Ma vat tu,Ten vat tu,So luong,Tinh trang hong va NN ban dau,So YC giao hang,So don dat hang,Ngay tao,Nguoi tao,Trang thai khieu nai DMS,Trang thai khieu nai NCC");
            foreach (var r in rows)
            {
                sb.AppendLine(string.Join(",",
                    CsvEsc(r.OrderComplainNo),
                    CsvEsc(r.TSTOrderComplainNo),
                    CsvEsc(r.OrderComplainTypeName),
                    CsvEsc(r.PartCode),
                    CsvEsc(r.VieName),
                    r.Quantity.ToString("0.##", CultureInfo.InvariantCulture),
                    CsvEsc(r.Description),
                    CsvEsc(r.RequestOrderNo),
                    CsvEsc(r.OrderNo),
                    CsvEsc(r.CreateDate),
                    CsvEsc(r.CreateBy),
                    CsvEsc(r.DMSOrderComplainStatusName),
                    CsvEsc(r.TSTOrderComplainStatusName)));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", "Ser_OrderComplain.csv");
        });

        g.MapPost("/order-complains/mng/{no}/send-tst", async (string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = (no ?? "").Trim().ToUpperInvariant();
            var oc = await db.OrderComplains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainNo == key);
            if (oc is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_OrderComplain_CheckDB_OrderComplainNotFound",
                    message = $"Không tìm thấy phiếu khiếu nại '{key}'!"
                });
            }
            if (!string.Equals(oc.DMSStatus, "P", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_OrderComplain_CheckDB_DMSOrderComplainStatusNotMatch",
                    message = $"Phiếu '{key}' đang ở trạng thái '{oc.DMSStatus}', chỉ gửi NCC khi đang ở Mới tạo (P)!"
                });
            }
            if (!string.IsNullOrWhiteSpace(oc.TSTStatus) && !string.Equals(oc.TSTStatus, "1", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_OrderComplain_CheckDB_TSTOrderComplainStatusNotMatch",
                    message = $"Phiếu '{key}' có trạng thái NCC '{oc.TSTStatus}', chỉ gửi NCC khi đang ở Chờ gửi / Khởi tạo (1)!"
                });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var who = GetActor(user);
                var now = DateTime.Now;
                oc.DMSStatus = "A";
                if (string.IsNullOrWhiteSpace(oc.TSTStatus)) oc.TSTStatus = "1";
                oc.LogLUDTime = now;
                oc.LogLUBy = who;
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new
                {
                    orderComplainNo = oc.OrderComplainNo,
                    dmsStatus = oc.DMSStatus,
                    dmsStatusName = ServiceModuleConst.GetDMSOrderComplainStatusName(oc.DMSStatus),
                    tstStatus = oc.TSTStatus,
                    tstStatusName = ServiceModuleConst.GetTSTOrderComplainStatusName(oc.TSTStatus)
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        g.MapPost("/order-complains/{no}/upd-tst", async (string no, ModOrderComplainUpdTstDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = (no ?? "").Trim().ToUpperInvariant();
            var oc = await db.OrderComplains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainNo == key);
            if (oc is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_OrderComplain_CheckDB_OrderComplainNotFound",
                    message = $"Không tìm thấy phiếu khiếu nại '{key}'!"
                });
            }
            if (!string.Equals(oc.DMSStatus, "A", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_OrderComplain_CheckDB_DMSOrderComplainStatusNotMatch",
                    message = $"Chỉ cập nhật kết quả NCC khi phiếu '{key}' đã gửi (DMSStatus = A)!"
                });
            }
            var targetTst = (dto.TSTOrderComplainStatus ?? "").Trim();
            if (targetTst.Length > 0 && targetTst is not ("1" or "15" or "21" or "31"))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_OrderComplain_CheckDB_TSTOrderComplainStatusNotMatch",
                    message = $"Trạng thái NCC '{targetTst}' không hợp lệ (chỉ nhận 1 / 15 / 21 / 31)!"
                });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                // Anti-wipe: trường null giữ nguyên giá trị cũ
                if (dto.TSTOrderComplainNo is not null) oc.TSTOrderComplainNo = dto.TSTOrderComplainNo.Trim();
                if (targetTst.Length > 0) oc.TSTStatus = targetTst;
                if (dto.TSTEmployeeCode is not null) oc.TSTEmployeeCode = dto.TSTEmployeeCode.Trim();
                if (dto.Resolution is not null) oc.Resolution = dto.Resolution.Trim();
                oc.LogLUDTime = DateTime.Now;
                oc.LogLUBy = GetActor(user);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new
                {
                    orderComplainNo = oc.OrderComplainNo,
                    tstOrderComplainNo = oc.TSTOrderComplainNo ?? "",
                    tstStatus = oc.TSTStatus,
                    tstStatusName = ServiceModuleConst.GetTSTOrderComplainStatusName(oc.TSTStatus),
                    tstEmployeeCode = oc.TSTEmployeeCode ?? "",
                    resolution = oc.Resolution ?? ""
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        // =========================================================================
        // MÀN 2..5: FrmSer_CampaignMarketing* (Mng / Detail / DealerMng / DealerDetail)
        // =========================================================================
        g.MapGet("/campaign-marketing", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? camMarketingNo, string? camMarketingName,
            string? effDateFrom, string? effDateTo, string? status, bool? isDealerView, bool? queryFullHistory) =>
        {
            if (TryParseDate(effDateFrom, out var dFrom) && TryParseDate(effDateTo, out var dTo) && dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Get",
                    message = "Từ ngày hiệu lực không được lớn hơn đến ngày!"
                });
            }

            var items = await BuildCampaignListAsync(db, t.OrgId, dealerCode, camMarketingNo, camMarketingName, effDateFrom, effDateTo, status, isDealerView == true, queryFullHistory);
            return Results.Ok(new { total = items.Count, queryFullHistory = queryFullHistory == true, items });
        });

        g.MapGet("/campaign-marketing/export", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? camMarketingNo, string? camMarketingName,
            string? effDateFrom, string? effDateTo, string? status, bool? isDealerView, bool? queryFullHistory) =>
        {
            if (TryParseDate(effDateFrom, out var dFrom) && TryParseDate(effDateTo, out var dTo) && dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Get",
                    message = "Từ ngày hiệu lực không được lớn hơn đến ngày!"
                });
            }
            var rows = await BuildCampaignListAsync(db, t.OrgId, dealerCode, camMarketingNo, camMarketingName, effDateFrom, effDateTo, status, isDealerView == true, queryFullHistory);
            var sb = new StringBuilder();
            sb.AppendLine("Ma chien dich,Ten chien dich,Ngay tao,Noi dung chien dich,Ngay bat dau,Ngay ket thuc,Trang thai,So FullVIN,So phu tung");
            foreach (var r in rows)
            {
                sb.AppendLine(string.Join(",",
                    CsvEsc(r.CamMarketingNo),
                    CsvEsc(r.CamMarketingName),
                    CsvEsc(r.CreateDate),
                    CsvEsc(r.CamMarketingDesc),
                    CsvEsc(r.EffDateStart),
                    CsvEsc(r.EffDateEnd),
                    CsvEsc(r.CamMarketingStatusName),
                    r.FullVinCount.ToString(CultureInfo.InvariantCulture),
                    r.PartCount.ToString(CultureInfo.InvariantCulture)));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", "Ser_CampaignMarketing.csv");
        });

        g.MapGet("/campaign-marketing/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var key = (no ?? "").Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == key);
            if (c is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingNoNotFound",
                    message = $"Không tìm thấy chiến dịch '{key}'!"
                });
            }

            var detail = await BuildCampaignDetailPayloadAsync(db, t.OrgId, c);
            return Results.Ok(detail);
        });

        g.MapGet("/campaign-marketing/dealer/{no}", async (string no, string? dealerCode, AppDbContext db, ITenantContext t) =>
        {
            var key = (no ?? "").Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == key);
            if (c is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingNoNotFound",
                    message = $"Không tìm thấy chiến dịch '{key}'!"
                });
            }
            if (!string.Equals(c.CamMarketingStatus, "A", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingSatusNotMatched",
                    message = $"Chiến dịch '{key}' chưa được duyệt (CamMarketingStatus = '{c.CamMarketingStatus}'), đại lý chỉ xem được chiến dịch đã duyệt (A)!"
                });
            }
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();
            if (dl.Length > 0 && dl != "HTC" && dl != "FL001")
            {
                var dealerRows = await db.CampaignMarketingDealers.Where(d => d.OrgId == t.OrgId && d.CamNo == c.CamMarketingNo).AsNoTracking().ToListAsync();
                if (!MatchesDealerScope(c.ConditionDealer, dealerRows, dl))
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "ErrCarSv.CommonAppData_MstDealerCannotAccess",
                        message = $"Đại lý '{dl}' không nằm trong phạm vi áp dụng của chiến dịch '{key}'!"
                    });
                }
            }

            var detail = await BuildCampaignDetailPayloadAsync(db, t.OrgId, c);
            return Results.Ok(detail);
        });

        g.MapGet("/campaign-marketing/dealer/{no}/check-vehicle", async (string no, string? vin, string? plateNo, string? dealerCode, AppDbContext db, ITenantContext t) =>
        {
            var key = (no ?? "").Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == key);
            if (c is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingNoNotFound",
                    message = $"Không tìm thấy chiến dịch '{key}'!"
                });
            }
            if (!string.Equals(c.CamMarketingStatus, "A", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingSatusNotMatched",
                    message = $"Chiến dịch '{key}' chưa được duyệt (A)!"
                });
            }

            var v = (vin ?? "").Trim().ToUpperInvariant();
            var p = (plateNo ?? "").Trim().ToUpperInvariant();
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();

            var fullVins = await db.CampaignMarketingFullVins.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).Select(x => x.VinNo).ToListAsync();
            var vins = await db.CampaignMarketingVins.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).Select(x => x.VIN).ToListAsync();
            var plates = await db.CampaignMarketingPlateNos.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).Select(x => x.StartPlateNo).ToListAsync();
            var dealers = await db.CampaignMarketingDealers.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).AsNoTracking().ToListAsync();

            var dealerMatched = dl.Length == 0 || dl == "HTC" || dl == "FL001" || MatchesDealerScope(c.ConditionDealer, dealers, dl);
            var vinMatched = true;
            if (fullVins.Count > 0 || vins.Count > 0)
            {
                vinMatched = v.Length > 0 && (
                    fullVins.Any(fv => string.Equals(fv, v, StringComparison.OrdinalIgnoreCase)) ||
                    vins.Any(pv => v.StartsWith(pv, StringComparison.OrdinalIgnoreCase)));
            }
            var plateMatched = true;
            if (plates.Count > 0)
            {
                plateMatched = p.Length > 0 && plates.Any(sp => p.StartsWith(sp, StringComparison.OrdinalIgnoreCase));
            }

            return Results.Ok(new
            {
                camMarketingNo = c.CamMarketingNo,
                vin = v,
                plateNo = p,
                dealerCode = dl,
                dealerMatched,
                vinMatched,
                plateMatched,
                eligible = dealerMatched && vinMatched && plateMatched
            });
        });

        g.MapPost("/campaign-marketing/save", async (ModCampaignMarketingSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var who = GetActor(user);
            var now = DateTime.Now;
            var no = (dto.CamMarketingNo ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(no))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Create_InvalidCamMarketingNo",
                    message = "Mã chiến dịch không được để trống!"
                });
            }

            var existing = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == no);
            if (dto.IsUpdate == true && existing is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingNoNotFound",
                    message = $"Không tìm thấy chiến dịch '{no}' để cập nhật!"
                });
            }
            if (dto.IsUpdate != true && existing is not null)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingIDExist",
                    message = $"Mã chiến dịch '{no}' đã tồn tại!"
                });
            }
            var isUpdate = existing is not null;

            if (isUpdate && !string.Equals(existing!.CamMarketingStatus, "P", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingSatusNotMatched",
                    message = $"Chiến dịch '{no}' đang ở trạng thái '{existing.CamMarketingStatus}', chỉ được sửa khi Chờ duyệt (P)!"
                });
            }

            var name = dto.CamMarketingName is null ? (existing?.CamMarketingName ?? "") : dto.CamMarketingName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                return Results.BadRequest(new
                {
                    errorCode = isUpdate ? "ErrCarSv.Ser_CampaignMarketing_Update_InvalidCamMarketingName" : "ErrCarSv.Ser_CampaignMarketing_Create_InvalidCamMarketingName",
                    message = "Tên chiến dịch không được để trống!"
                });
            }

            var desc = dto.CamMarketingDesc is null ? existing?.CamMarketingDesc : dto.CamMarketingDesc.Trim();
            if (string.IsNullOrWhiteSpace(desc))
            {
                return Results.BadRequest(new
                {
                    errorCode = isUpdate ? "ErrCarSv.Ser_CampaignMarketing_Update" : "ErrCarSv.Ser_CampaignMarketing_Create",
                    message = "Nội dung chiến dịch không được để trống!"
                });
            }

            var effStart = dto.EffDateStart ?? existing?.EffDateStart;
            var effEnd = dto.EffDateEnd ?? existing?.EffDateEnd;
            if (effStart is null || effEnd is null)
            {
                return Results.BadRequest(new
                {
                    errorCode = isUpdate ? "ErrCarSv.Ser_CampaignMarketing_Update" : "ErrCarSv.Ser_CampaignMarketing_Create",
                    message = "Ngày chiến dịch từ / đến không được để trống!"
                });
            }
            if (effEnd.Value.Date < effStart.Value.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = isUpdate ? "ErrCarSv.Ser_CampaignMarketing_Update_EffDateEndAftereEffDateStart" : "ErrCarSv.Ser_CampaignMarketing_Create_EffDateEndAftereEffDateStart",
                    message = "Ngày kết thúc chiến dịch không được trước ngày bắt đầu!"
                });
            }

            var wStart = dto.WarrantyDateStart ?? existing?.WarrantyDateStart;
            var wEnd = dto.WarrantyDateEnd ?? existing?.WarrantyDateEnd;
            if (wStart is not null && wEnd is not null && wEnd.Value.Date < wStart.Value.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = isUpdate ? "ErrCarSv.Ser_CampaignMarketing_Update_WarrantyDateEndAftereWarrantyDateStart" : "ErrCarSv.Ser_CampaignMarketing_Create_WarrantyDateEndAftereWarrantyDateStart",
                    message = "Ngày kết thúc bảo hành không được trước ngày bắt đầu bảo hành!"
                });
            }

            // Kiểm tra danh sách FullVIN nếu được truyền lên
            List<string>? cleanedFullVins = null;
            if (dto.FullVins is not null)
            {
                cleanedFullVins = new List<string>();
                var seenFv = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var rawFv in dto.FullVins)
                {
                    var fv = (rawFv ?? "").Trim().ToUpperInvariant();
                    if (fv.Length == 0) continue;
                    if (!seenFv.Add(fv))
                    {
                        return Results.BadRequest(new
                        {
                            errorCode = isUpdate ? "ErrCarSv.Ser_CampaignMarketing_Update_Input_CampaignMarketingFullVINTbl_DuplicateKeyDetail" : "ErrCarSv.Ser_CampaignMarketing_Create_Input_CampaignMarketingFullVINTbl_DuplicateKeyDetail",
                            message = $"VIN '{fv}' bị lặp trên lưới Full VIN!"
                        });
                    }
                    cleanedFullVins.Add(fv);
                }
            }

            // Kiểm tra trùng lặp trên ConditionVIN / ConditionPlateNo / ConditionDealer và tồn tại DealerCode
            List<string>? parsedCondVins = null;
            if (dto.ConditionVIN is not null)
            {
                if (!TrySplitCsvNoDup(dto.ConditionVIN, out parsedCondVins, out var dupVin))
                {
                    return Results.BadRequest(new
                    {
                        errorCode = isUpdate ? "ErrCarSv.Ser_CampaignMarketing_Update_Input_CampaignMarketingVINTbl_DuplicateKeyDetail" : "ErrCarSv.Ser_CampaignMarketing_Create_Input_CampaignMarketingVINTbl_DuplicateKeyDetail",
                        message = $"Đầu VIN '{dupVin}' bị lặp trong điều kiện VIN!"
                    });
                }
            }
            List<string>? parsedCondPlates = null;
            if (dto.ConditionPlateNo is not null)
            {
                if (!TrySplitCsvNoDup(dto.ConditionPlateNo, out parsedCondPlates, out var dupPlate))
                {
                    return Results.BadRequest(new
                    {
                        errorCode = isUpdate ? "ErrCarSv.Ser_CampaignMarketing_Update_Input_CampaignMarketingPlateNoTbl_DuplicateKeyDetail" : "ErrCarSv.Ser_CampaignMarketing_Create_Input_CampaignMarketingPlateNoTbl_DuplicateKeyDetail",
                        message = $"Đầu biển số '{dupPlate}' bị lặp trong điều kiện biển số!"
                    });
                }
            }
            List<string>? parsedCondDealers = null;
            if (dto.ConditionDealer is not null)
            {
                if (!TrySplitCsvNoDup(dto.ConditionDealer, out parsedCondDealers, out var dupDl))
                {
                    return Results.BadRequest(new
                    {
                        errorCode = isUpdate ? "ErrCarSv.Ser_CampaignMarketing_Update_Input_CampaignMarketingDealerTbl_DuplicateKeyDetail" : "ErrCarSv.Ser_CampaignMarketing_Create_Input_CampaignMarketingDealerTbl_DuplicateKeyDetail",
                        message = $"Mã đại lý '{dupDl}' bị lặp trong danh sách đại lý!"
                    });
                }
                if (parsedCondDealers.Count > 0)
                {
                    var knownDealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => d.DealerCode).ToListAsync())
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var badDl = parsedCondDealers.FirstOrDefault(dl => !knownDealers.Contains(dl));
                    if (badDl is not null)
                    {
                        return Results.BadRequest(new
                        {
                            errorCode = "ErrCarSv.CommonAppData_MstDealerNotFound",
                            message = $"Không tìm thấy mã đại lý '{badDl}' trong danh mục!"
                        });
                    }
                }
            }

            // Kiểm tra danh sách Parts nếu được truyền lên
            List<(string PartCode, decimal PercentDiscount)>? cleanedParts = null;
            if (dto.Parts is not null)
            {
                var knownParts = (await db.ServiceParts.Where(sp => sp.OrgId == t.OrgId).Select(sp => sp.PartCode).ToListAsync())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                cleanedParts = new List<(string, decimal)>();
                var seenPart = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in dto.Parts)
                {
                    var pc = (p.PartCode ?? "").Trim().ToUpperInvariant();
                    if (pc.Length == 0) continue;
                    if (!seenPart.Add(pc))
                    {
                        return Results.BadRequest(new
                        {
                            errorCode = isUpdate ? "ErrCarSv.Ser_CampaignMarketing_Update_Input_CampaignMarketingPartTbl_DuplicateKeyDetail" : "ErrCarSv.Ser_CampaignMarketing_Create_Input_CampaignMarketingPartTbl_DuplicateKeyDetail",
                            message = $"Mã phụ tùng '{pc}' bị lặp trên lưới!"
                        });
                    }
                    if (knownParts.Count > 0 && !knownParts.Contains(pc))
                    {
                        return Results.BadRequest(new
                        {
                            errorCode = "ErrCarSv.Ser_MST_Part_CheckDB_MST_PartNotFound",
                            message = $"Không tìm thấy mã phụ tùng '{pc}' trong danh mục!"
                        });
                    }
                    if (p.PercentDiscount < 0m || p.PercentDiscount > 100m)
                    {
                        return Results.BadRequest(new
                        {
                            errorCode = isUpdate ? "ErrCarSv.Ser_CampaignMarketing_Update_Input_CampaignMarketingPartTbl_InvalidPercentDiscount" : "ErrCarSv.Ser_CampaignMarketing_Create_Input_CampaignMarketingPartTbl_InvalidPercentDiscount",
                            message = $"Hệ số giảm(%) của '{pc}' phải >= 0 và <= 100!"
                        });
                    }
                    cleanedParts.Add((pc, Math.Round(p.PercentDiscount, 2, MidpointRounding.AwayFromZero)));
                }
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                CampaignMarketing entity;
                if (!isUpdate)
                {
                    entity = new CampaignMarketing
                    {
                        OrgId = t.OrgId,
                        CamMarketingNo = no,
                        CamMarketingStatus = "P",
                        CreateDTime = now,
                        CreateBy = who
                    };
                    db.CampaignMarketings.Add(entity);
                }
                else
                {
                    entity = existing!;
                }

                // Anti-wipe: giữ nguyên giá trị cũ nếu field không được gửi
                entity.CamMarketingName = name;
                entity.CamMarketingDesc = desc;
                entity.EffDateStart = effStart.Value;
                entity.EffDateEnd = effEnd.Value;
                entity.WarrantyDateStart = wStart;
                entity.WarrantyDateEnd = wEnd;
                if (dto.ConditionVIN is not null) entity.ConditionVIN = dto.ConditionVIN.Trim();
                if (dto.ConditionPlateNo is not null) entity.ConditionPlateNo = dto.ConditionPlateNo.Trim();
                if (dto.ConditionDealer is not null) entity.ConditionDealer = dto.ConditionDealer.Trim();
                if (cleanedFullVins is not null)
                    entity.ConditionFullVIN = cleanedFullVins.Count > 0 ? "X" : (string.IsNullOrWhiteSpace(dto.ConditionFullVIN) ? null : dto.ConditionFullVIN.Trim());
                else if (dto.ConditionFullVIN is not null)
                    entity.ConditionFullVIN = dto.ConditionFullVIN.Trim();
                if (dto.Remark is not null) entity.Remark = dto.Remark.Trim();
                entity.LogLUDateTime = now;
                entity.LogLUBy = who;

                await db.SaveChangesAsync();

                // Đồng bộ 3 bảng CSV điều kiện (VIN / PlateNo / Dealer) khi field tương ứng được truyền
                if (parsedCondVins is not null)
                {
                    var oldVins = await db.CampaignMarketingVins.Where(x => x.OrgId == t.OrgId && x.CamNo == entity.CamMarketingNo).ToListAsync();
                    db.CampaignMarketingVins.RemoveRange(oldVins);
                    foreach (var v in parsedCondVins)
                    {
                        db.CampaignMarketingVins.Add(new CampaignMarketingVin
                        {
                            OrgId = t.OrgId,
                            CamNo = entity.CamMarketingNo,
                            VIN = v,
                            CamMarketingVinStatus = entity.CamMarketingStatus,
                            LogLUDateTime = now,
                            LogLUBy = who
                        });
                    }
                }

                if (parsedCondPlates is not null)
                {
                    var oldPlates = await db.CampaignMarketingPlateNos.Where(x => x.OrgId == t.OrgId && x.CamNo == entity.CamMarketingNo).ToListAsync();
                    db.CampaignMarketingPlateNos.RemoveRange(oldPlates);
                    foreach (var pl in parsedCondPlates)
                    {
                        db.CampaignMarketingPlateNos.Add(new CampaignMarketingPlateNo
                        {
                            OrgId = t.OrgId,
                            CamNo = entity.CamMarketingNo,
                            StartPlateNo = pl,
                            CamMarketingPlateNoStatus = entity.CamMarketingStatus
                        });
                    }
                }

                if (parsedCondDealers is not null)
                {
                    var oldDealers = await db.CampaignMarketingDealers.Where(x => x.OrgId == t.OrgId && x.CamNo == entity.CamMarketingNo).ToListAsync();
                    db.CampaignMarketingDealers.RemoveRange(oldDealers);
                    foreach (var dl in parsedCondDealers)
                    {
                        db.CampaignMarketingDealers.Add(new CampaignMarketingDealer
                        {
                            OrgId = t.OrgId,
                            CamNo = entity.CamMarketingNo,
                            DealerCode = dl,
                            CamMarketingDealerStatus = entity.CamMarketingStatus
                        });
                    }
                }

                if (cleanedFullVins is not null)
                {
                    var oldFv = await db.CampaignMarketingFullVins.Where(x => x.OrgId == t.OrgId && x.CamNo == entity.CamMarketingNo).ToListAsync();
                    db.CampaignMarketingFullVins.RemoveRange(oldFv);
                    for (var i = 0; i < cleanedFullVins.Count; i++)
                    {
                        db.CampaignMarketingFullVins.Add(new CampaignMarketingFullVin
                        {
                            OrgId = t.OrgId,
                            CamNo = entity.CamMarketingNo,
                            VinNo = cleanedFullVins[i],
                            CamMarketingFullVinStatus = entity.CamMarketingStatus,
                            MyIdxSeq = i
                        });
                    }
                }

                if (cleanedParts is not null)
                {
                    var oldParts = await db.CampaignMarketingParts.Where(x => x.OrgId == t.OrgId && x.CampaignId == entity.Id).ToListAsync();
                    db.CampaignMarketingParts.RemoveRange(oldParts);
                    foreach (var (partCode, discount) in cleanedParts)
                    {
                        db.CampaignMarketingParts.Add(new CampaignMarketingPart
                        {
                            OrgId = t.OrgId,
                            CampaignId = entity.Id,
                            PartCode = partCode,
                            PercentDiscount = discount,
                            CamMarketingPartStatus = entity.CamMarketingStatus
                        });
                    }
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();

                return Results.Ok(await BuildCampaignDetailPayloadAsync(db, t.OrgId, entity));
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        g.MapPost("/campaign-marketing/{no}/approve", async (string no, ModCampaignMarketingApproveDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = (no ?? "").Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == key);
            if (c is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingNoNotFound",
                    message = $"Không tìm thấy chiến dịch '{key}'!"
                });
            }
            if (!string.Equals(c.CamMarketingStatus, "P", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingSatusNotMatched",
                    message = $"Chiến dịch '{key}' đang ở trạng thái '{c.CamMarketingStatus}', chỉ được duyệt khi Chờ duyệt (P)!"
                });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var who = string.IsNullOrWhiteSpace(dto?.ApprBy) ? GetActor(user) : dto!.ApprBy!.Trim();
                var now = DateTime.Now;
                c.CamMarketingStatus = "A";
                c.ApprDTime = now;
                c.ApprBy = who;
                c.LogLUDateTime = now;
                c.LogLUBy = who;

                // Lan trạng thái xuống đủ 5 bảng con như Ser_CampaignMarketing_Approve
                var parts = await db.CampaignMarketingParts.Where(x => x.OrgId == t.OrgId && x.CampaignId == c.Id).ToListAsync();
                foreach (var p in parts) p.CamMarketingPartStatus = "A";
                var vins = await db.CampaignMarketingVins.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).ToListAsync();
                foreach (var v in vins) { v.CamMarketingVinStatus = "A"; v.LogLUDateTime = now; v.LogLUBy = who; }
                var plates = await db.CampaignMarketingPlateNos.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).ToListAsync();
                foreach (var pl in plates) pl.CamMarketingPlateNoStatus = "A";
                var dealers = await db.CampaignMarketingDealers.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).ToListAsync();
                foreach (var dl in dealers) dl.CamMarketingDealerStatus = "A";
                var fullVins = await db.CampaignMarketingFullVins.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).ToListAsync();
                foreach (var fv in fullVins) fv.CamMarketingFullVinStatus = "A";

                await db.SaveChangesAsync();
                await tx.CommitAsync();

                return Results.Ok(new
                {
                    camMarketingNo = c.CamMarketingNo,
                    camMarketingStatus = c.CamMarketingStatus,
                    camMarketingStatusName = "Đã duyệt",
                    apprDTime = c.ApprDTime,
                    apprBy = c.ApprBy,
                    cascadedParts = parts.Count,
                    cascadedVins = vins.Count,
                    cascadedPlateNos = plates.Count,
                    cascadedDealers = dealers.Count,
                    cascadedFullVins = fullVins.Count
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        g.MapDelete("/campaign-marketing/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var key = (no ?? "").Trim().ToUpperInvariant();
            var c = await db.CampaignMarketings.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == key);
            if (c is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingNoNotFound",
                    message = $"Không tìm thấy chiến dịch '{key}'!"
                });
            }
            if (!string.Equals(c.CamMarketingStatus, "P", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingSatusNotMatched",
                    message = $"Chiến dịch '{key}' đang ở trạng thái '{c.CamMarketingStatus}', chỉ được xóa khi Chờ duyệt (P)!"
                });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var parts = await db.CampaignMarketingParts.Where(x => x.OrgId == t.OrgId && x.CampaignId == c.Id).ToListAsync();
                var vins = await db.CampaignMarketingVins.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).ToListAsync();
                var plates = await db.CampaignMarketingPlateNos.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).ToListAsync();
                var dealers = await db.CampaignMarketingDealers.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).ToListAsync();
                var fullVins = await db.CampaignMarketingFullVins.Where(x => x.OrgId == t.OrgId && x.CamNo == c.CamMarketingNo).ToListAsync();

                db.CampaignMarketingParts.RemoveRange(parts);
                db.CampaignMarketingVins.RemoveRange(vins);
                db.CampaignMarketingPlateNos.RemoveRange(plates);
                db.CampaignMarketingDealers.RemoveRange(dealers);
                db.CampaignMarketingFullVins.RemoveRange(fullVins);
                db.CampaignMarketings.Remove(c);

                await db.SaveChangesAsync();
                await tx.CommitAsync();

                return Results.Ok(new { deleted = true, camMarketingNo = c.CamMarketingNo });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        // =========================================================================
        // MÀN 6: FrmSerInventoryAccStockIn.cs — Báo cáo kế toán nhập kho phụ tùng
        // =========================================================================
        g.MapGet("/inventory-acc/stock-in", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? fromDate, string? toDate,
            string? partCode, string? stockInNo, string? supplierCode) =>
        {
            if (TryParseDate(fromDate, out var dFrom) && TryParseDate(toDate, out var dTo) && dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.SerInventoryAccStockIn",
                    message = "Từ ngày không được lớn hơn đến ngày!"
                });
            }

            var items = await BuildInventoryAccStockInAsync(db, t.OrgId, dealerCode, fromDate, toDate, partCode, stockInNo, supplierCode);
            var sumQty = items.Sum(x => x.Quantity);
            var sumTotal = items.Sum(x => x.Total);
            var sumVatAmount = items.Sum(x => x.VatAmount);
            var sumAfterTax = items.Sum(x => x.AfterTax);
            return Results.Ok(new
            {
                total = items.Count,
                sumQuantity = sumQty,
                sumTotal,
                sumVatAmount,
                sumAfterTax,
                items
            });
        });

        g.MapGet("/inventory-acc/stock-in/export", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? fromDate, string? toDate,
            string? partCode, string? stockInNo, string? supplierCode) =>
        {
            if (TryParseDate(fromDate, out var dFrom) && TryParseDate(toDate, out var dTo) && dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.SerInventoryAccStockIn",
                    message = "Từ ngày không được lớn hơn đến ngày!"
                });
            }
            var rows = await BuildInventoryAccStockInAsync(db, t.OrgId, dealerCode, fromDate, toDate, partCode, stockInNo, supplierCode);
            var sb = new StringBuilder();
            sb.AppendLine("Ngay nhap,So phieu nhap,Ma hang,Ten hang,DVT,So luong,Don gia,Tien truoc thue,VAT %,Tien thue VAT,Thanh tien sau VAT,Vi tri,Ma NCC,Ten NCC,Dai ly");
            foreach (var r in rows)
            {
                sb.AppendLine(string.Join(",",
                    CsvEsc(r.Date),
                    CsvEsc(r.StockInNo),
                    CsvEsc(r.PartCode),
                    CsvEsc(r.VieName),
                    CsvEsc(r.Unit),
                    r.Quantity.ToString("0.##", CultureInfo.InvariantCulture),
                    r.Price.ToString("0.##", CultureInfo.InvariantCulture),
                    r.Total.ToString("0.##", CultureInfo.InvariantCulture),
                    r.Vat.ToString("0.##", CultureInfo.InvariantCulture),
                    r.VatAmount.ToString("0.##", CultureInfo.InvariantCulture),
                    r.AfterTax.ToString("0.##", CultureInfo.InvariantCulture),
                    CsvEsc(r.Location),
                    CsvEsc(r.SupplierCode),
                    CsvEsc(r.SupplierName),
                    CsvEsc(r.DealerCode)));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", "TotalStockIn.csv");
        });

        // =========================================================================
        // MÀN 7: FrmSerInventoryAccStockOut01.cs — Báo cáo kế toán xuất kho phụ tùng 01
        // =========================================================================
        g.MapGet("/inventory-acc/stock-out-01", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? fromDate, string? toDate,
            string? partCode, string? stockOutNo, string? roNo) =>
        {
            if (TryParseDate(fromDate, out var dFrom) && TryParseDate(toDate, out var dTo) && dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.SerInventoryAccStockOut01",
                    message = "Từ ngày không được lớn hơn đến ngày!"
                });
            }

            var items = await BuildInventoryAccStockOutAsync(db, t.OrgId, dealerCode, fromDate, toDate, partCode, stockOutNo, roNo);
            var sumQty = items.Sum(x => x.Quantity);
            var sumAmount = items.Sum(x => x.Amount);
            return Results.Ok(new
            {
                total = items.Count,
                sumQuantity = sumQty,
                sumAmount,
                items
            });
        });

        g.MapGet("/inventory-acc/stock-out-01/export", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? fromDate, string? toDate,
            string? partCode, string? stockOutNo, string? roNo) =>
        {
            if (TryParseDate(fromDate, out var dFrom) && TryParseDate(toDate, out var dTo) && dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.SerInventoryAccStockOut01",
                    message = "Từ ngày không được lớn hơn đến ngày!"
                });
            }
            var rows = await BuildInventoryAccStockOutAsync(db, t.OrgId, dealerCode, fromDate, toDate, partCode, stockOutNo, roNo);
            var sb = new StringBuilder();
            sb.AppendLine("Ngay xuat,So phieu xuat,So yeu cau xuat,So lenh SC,Ma hang,Ten hang,Ten tieng Anh,DVT,So luong,Don gia,VAT %,Thanh tien,Dai ly");
            foreach (var r in rows)
            {
                sb.AppendLine(string.Join(",",
                    CsvEsc(r.Date),
                    CsvEsc(r.StockOutNo),
                    CsvEsc(r.StockOutOrderNo),
                    CsvEsc(r.RONo),
                    CsvEsc(r.PartCode),
                    CsvEsc(r.VieName),
                    CsvEsc(r.EngName),
                    CsvEsc(r.Unit),
                    r.Quantity.ToString("0.##", CultureInfo.InvariantCulture),
                    r.Price.ToString("0.##", CultureInfo.InvariantCulture),
                    r.Vat.ToString("0.##", CultureInfo.InvariantCulture),
                    r.Amount.ToString("0.##", CultureInfo.InvariantCulture),
                    CsvEsc(r.DealerCode)));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", "TotalStockOut.csv");
        });

        // =========================================================================
        // MÀN 8: FrmSerMstFilePathVideoSearch.cs — Danh mục Video tư vấn dịch vụ
        // =========================================================================
        g.MapGet("/mst-file-path-videos", async (AppDbContext db, ITenantContext t, string? code, string? name, string? flagActive) =>
        {
            var cFilter = (code ?? "").Trim();
            var nFilter = (name ?? "").Trim();
            var fFilter = (flagActive ?? "").Trim();

            var rows = await db.SerFilePathVideos
                .Where(x => x.OrgId == t.OrgId)
                .OrderBy(x => x.IdxView).ThenBy(x => x.FilePathVideoCode)
                .AsNoTracking().ToListAsync();

            var items = rows
                .Where(x => (cFilter.Length == 0 || string.Equals(x.FilePathVideoCode, cFilter, StringComparison.OrdinalIgnoreCase))
                    && (nFilter.Length == 0 || (x.FilePathVideoName ?? "").Contains(nFilter, StringComparison.OrdinalIgnoreCase))
                    && (fFilter.Length == 0 || string.Equals(x.FlagActive, fFilter, StringComparison.OrdinalIgnoreCase)))
                .Select(x => new
                {
                    x.Id,
                    filePathVideoCode = x.FilePathVideoCode,
                    filePathVideoName = x.FilePathVideoName ?? "",
                    filePathVideo = x.FilePathVideo ?? "",
                    filePathAvatar = x.FilePathAvatar ?? "",
                    idxView = x.IdxView,
                    flagActive = x.FlagActive,
                    remark = x.Remark ?? "",
                    logLUDateTime = x.LogLUDateTime,
                    logLUBy = x.LogLUBy ?? ""
                })
                .ToList();

            return Results.Ok(new { total = items.Count, items });
        });

        g.MapPost("/mst-file-path-videos", async (ModFilePathVideoSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = (dto.FilePathVideoCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code) || VideoCodeInvalidRegex.IsMatch(code))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_FilePathVideo_Add_InvalidFilePathVideoCode",
                    message = "Mã video không hợp lệ (không được trống và không chứa ký tự đặc biệt)!"
                });
            }
            if (string.IsNullOrWhiteSpace(dto.FilePathVideoName) || string.IsNullOrWhiteSpace(dto.FilePathVideo))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_FilePathVideo_Add_FilePathVideoTblInvalid",
                    message = "Tên video và Link video không được để trống!"
                });
            }
            if (await db.SerFilePathVideos.AnyAsync(x => x.OrgId == t.OrgId && x.FilePathVideoCode == code))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_FilePathVideo_CheckDB_FilePathVideExist",
                    message = $"Mã video '{code}' đã tồn tại!"
                });
            }

            var now = DateTime.Now;
            var who = GetActor(user);
            var item = new SerFilePathVideo
            {
                OrgId = t.OrgId,
                FilePathVideoCode = code,
                FilePathVideoName = dto.FilePathVideoName.Trim(),
                FilePathVideo = dto.FilePathVideo.Trim(),
                FilePathAvatar = dto.FilePathAvatar?.Trim(),
                IdxView = dto.IdxView ?? 1,
                Remark = dto.Remark?.Trim(),
                FlagActive = "1",
                LogLUDateTime = now,
                LogLUBy = who,
                UpdatedAt = now
            };
            db.SerFilePathVideos.Add(item);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                item.Id,
                filePathVideoCode = item.FilePathVideoCode,
                filePathVideoName = item.FilePathVideoName,
                filePathVideo = item.FilePathVideo,
                filePathAvatar = item.FilePathAvatar ?? "",
                idxView = item.IdxView,
                flagActive = item.FlagActive,
                remark = item.Remark ?? ""
            });
        });

        g.MapPut("/mst-file-path-videos/{code}", async (string code, ModFilePathVideoSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = (code ?? "").Trim().ToUpperInvariant();
            var item = await db.SerFilePathVideos.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FilePathVideoCode == key);
            if (item is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_FilePathVideo_CheckDB_FilePathVideNotFound",
                    message = $"Không tìm thấy video '{key}'!"
                });
            }
            if (dto.FilePathVideoName is not null && string.IsNullOrWhiteSpace(dto.FilePathVideoName))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_FilePathVideo_Update_InvalidFilePathVideo",
                    message = "Tên video không được để trống!"
                });
            }
            if (dto.FilePathVideo is not null && string.IsNullOrWhiteSpace(dto.FilePathVideo))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_FilePathVideo_Update_InvalidFilePathVideo",
                    message = "Link video không được để trống!"
                });
            }

            // Anti-wipe: chỉ cập nhật các trường không null
            if (dto.FilePathVideoName is not null) item.FilePathVideoName = dto.FilePathVideoName.Trim();
            if (dto.FilePathVideo is not null) item.FilePathVideo = dto.FilePathVideo.Trim();
            if (dto.FilePathAvatar is not null) item.FilePathAvatar = dto.FilePathAvatar.Trim();
            if (dto.IdxView is not null) item.IdxView = dto.IdxView.Value;
            if (dto.Remark is not null) item.Remark = dto.Remark.Trim();
            if (dto.FlagActive is not null) item.FlagActive = ServiceModuleConst.StandardizeFlag(dto.FlagActive);
            var now = DateTime.Now;
            item.LogLUDateTime = now;
            item.LogLUBy = GetActor(user);
            item.UpdatedAt = now;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                item.Id,
                filePathVideoCode = item.FilePathVideoCode,
                filePathVideoName = item.FilePathVideoName ?? "",
                filePathVideo = item.FilePathVideo ?? "",
                filePathAvatar = item.FilePathAvatar ?? "",
                idxView = item.IdxView,
                flagActive = item.FlagActive,
                remark = item.Remark ?? ""
            });
        });

        g.MapDelete("/mst-file-path-videos/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var key = (code ?? "").Trim().ToUpperInvariant();
            var item = await db.SerFilePathVideos.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FilePathVideoCode == key);
            if (item is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_FilePathVideo_CheckDB_FilePathVideNotFound",
                    message = $"Không tìm thấy video '{key}'!"
                });
            }
            db.SerFilePathVideos.Remove(item);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, filePathVideoCode = key });
        });

        // =========================================================================
        // MÀN 9: FrmSerMstModelAudImageSearch.cs — Ảnh kiểm tra xe theo Model & Đầu mục
        // =========================================================================
        g.MapGet("/mst-model-aud-images", async (AppDbContext db, ITenantContext t, string? receptionFAudType, string? modelCode, string? flagActive) =>
        {
            var audFilter = (receptionFAudType ?? "").Trim();
            var modFilter = (modelCode ?? "").Trim();
            if (string.Equals(modFilter, "Tất cả", StringComparison.OrdinalIgnoreCase)) modFilter = "";
            var actFilter = (flagActive ?? "").Trim();

            var audNames = await db.ReceptionFAudTypeMsts
                .Where(a => a.OrgId == t.OrgId)
                .ToDictionaryAsync(a => a.ReceptionFAudType, a => a.ReceptionFAudTypeName ?? a.ReceptionFAudType, StringComparer.OrdinalIgnoreCase);

            var rows = await db.SerModelAudImages
                .Where(x => x.OrgId == t.OrgId)
                .OrderBy(x => x.ModelCode).ThenBy(x => x.ReceptionFAudType)
                .AsNoTracking().ToListAsync();

            var items = rows
                .Where(x => (audFilter.Length == 0 || string.Equals(x.ReceptionFAudType, audFilter, StringComparison.OrdinalIgnoreCase))
                    && (modFilter.Length == 0 || string.Equals(x.ModelCode, modFilter, StringComparison.OrdinalIgnoreCase))
                    && (actFilter.Length == 0 || string.Equals(x.FlagActive, actFilter, StringComparison.OrdinalIgnoreCase)))
                .Select(x => new
                {
                    x.Id,
                    modelCode = x.ModelCode,
                    receptionFAudType = x.ReceptionFAudType,
                    receptionFAudTypeName = audNames.TryGetValue(x.ReceptionFAudType, out var nm) ? nm : x.ReceptionFAudType,
                    filePath = x.FilePath ?? "",
                    remark = x.Remark ?? "",
                    flagActive = x.FlagActive,
                    logLUDateTime = x.LogLUDateTime,
                    logLUBy = x.LogLUBy ?? ""
                })
                .ToList();

            return Results.Ok(new { total = items.Count, items });
        });

        g.MapPost("/mst-model-aud-images", async (ModModelAudImageSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var modelCode = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(modelCode) || string.Equals(modelCode, "TẤT CẢ", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_ModelAudImage_Add_InvalidModelCode",
                    message = "Chưa chọn Model xe!"
                });
            }
            var audType = (dto.ReceptionFAudType ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(audType))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_ModelAudImage_Add_InvalidReceptionFAudType",
                    message = "Chưa chọn đầu mục kiểm tra!"
                });
            }
            var audExists = await db.ReceptionFAudTypeMsts.AnyAsync(a => a.OrgId == t.OrgId && a.ReceptionFAudType == audType);
            if (!audExists)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_ReceptionFAudType_CheckDB_ReceptionFAudTypeNotFound",
                    message = $"Đầu mục kiểm tra '{audType}' không tồn tại!"
                });
            }
            var filePath = (dto.FilePath ?? "").Trim();
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_ModelAudImage_Add_InvalidFilePath",
                    message = "Đường dẫn ảnh không được để trống!"
                });
            }
            if (await db.SerModelAudImages.AnyAsync(x => x.OrgId == t.OrgId && x.ModelCode == modelCode && x.ReceptionFAudType == audType))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_ModelAudImage_CheckDB_ModelAudImageExist",
                    message = $"Ảnh mẫu cho Model '{modelCode}' và đầu mục '{audType}' đã tồn tại!"
                });
            }

            var now = DateTime.Now;
            var who = GetActor(user);
            var item = new SerModelAudImage
            {
                OrgId = t.OrgId,
                ModelCode = modelCode,
                ReceptionFAudType = audType,
                FilePath = filePath,
                Remark = dto.Remark?.Trim(),
                FlagActive = "1",
                LogLUDateTime = now,
                LogLUBy = who,
                UpdatedAt = now
            };
            db.SerModelAudImages.Add(item);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                item.Id,
                modelCode = item.ModelCode,
                receptionFAudType = item.ReceptionFAudType,
                filePath = item.FilePath ?? "",
                remark = item.Remark ?? "",
                flagActive = item.FlagActive
            });
        });

        g.MapPut("/mst-model-aud-images/{id:long}", async (long id, ModModelAudImageSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var item = await db.SerModelAudImages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (item is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_ModelAudImage_CheckDB_ModelAudImageNotFound",
                    message = $"Không tìm thấy ảnh mẫu Id={id}!"
                });
            }
            if (dto.FilePath is not null && string.IsNullOrWhiteSpace(dto.FilePath))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_ModelAudImage_Update_InvalidFilePath",
                    message = "Đường dẫn ảnh không được để trống!"
                });
            }

            // Anti-wipe: chỉ cập nhật field được gửi
            if (dto.FilePath is not null) item.FilePath = dto.FilePath.Trim();
            if (dto.Remark is not null) item.Remark = dto.Remark.Trim();
            if (dto.FlagActive is not null) item.FlagActive = ServiceModuleConst.StandardizeFlag(dto.FlagActive);
            var now = DateTime.Now;
            item.LogLUDateTime = now;
            item.LogLUBy = GetActor(user);
            item.UpdatedAt = now;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                item.Id,
                modelCode = item.ModelCode,
                receptionFAudType = item.ReceptionFAudType,
                filePath = item.FilePath ?? "",
                remark = item.Remark ?? "",
                flagActive = item.FlagActive
            });
        });

        g.MapDelete("/mst-model-aud-images/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var item = await db.SerModelAudImages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (item is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_ModelAudImage_CheckDB_ModelAudImageNotFound",
                    message = $"Không tìm thấy ảnh mẫu Id={id}!"
                });
            }
            db.SerModelAudImages.Remove(item);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, id });
        });

        // =========================================================================
        // MÀN 10: FrmServiceReportListReport.cs — 5 Báo cáo thống kê dịch vụ RO
        // =========================================================================
        g.MapGet("/service-reports", async (
            AppDbContext db, ITenantContext t,
            string? reportKey, string? fromDate, string? toDate, string? dealerCode, string? status) =>
        {
            var key = (reportKey ?? "").Trim().ToUpperInvariant();
            var errCode = GetReportErrorCode(key);
            if (key is not ("RO_SUMARY_DATE" or "SERVICE_SUMARY" or "SER_RO_SUMARY_NOTRESPONDING" or "SER_RO_SUMARY_REVENUE" or "SER_RO_REPORTRESULT_REVENUE"))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_RO_Sumary",
                    message = $"Loại báo cáo '{key}' không hợp lệ!"
                });
            }
            if (TryParseDate(fromDate, out var dFrom) && TryParseDate(toDate, out var dTo) && dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = errCode,
                    message = "Từ ngày không được lớn hơn đến ngày!"
                });
            }

            var data = await BuildServiceReportAsync(db, t.OrgId, key, fromDate, toDate, dealerCode, status);
            return Results.Ok(data);
        });

        g.MapGet("/service-reports/export", async (
            AppDbContext db, ITenantContext t,
            string? reportKey, string? fromDate, string? toDate, string? dealerCode, string? status) =>
        {
            var key = (reportKey ?? "").Trim().ToUpperInvariant();
            if (key is not ("RO_SUMARY_DATE" or "SERVICE_SUMARY" or "SER_RO_SUMARY_NOTRESPONDING" or "SER_RO_SUMARY_REVENUE" or "SER_RO_REPORTRESULT_REVENUE"))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_RO_Sumary",
                    message = $"Loại báo cáo '{key}' không hợp lệ!"
                });
            }
            if (TryParseDate(fromDate, out var dFrom) && TryParseDate(toDate, out var dTo) && dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = GetReportErrorCode(key),
                    message = "Từ ngày không được lớn hơn đến ngày!"
                });
            }
            var payload = await BuildServiceReportAsync(db, t.OrgId, key, fromDate, toDate, dealerCode, status);
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(",", payload.Columns.Select(c => CsvEsc(c.Label))));
            foreach (var row in payload.Rows)
            {
                sb.AppendLine(string.Join(",", payload.Columns.Select(c =>
                {
                    row.TryGetValue(c.Key, out var val);
                    return CsvEsc(Convert.ToString(val, CultureInfo.InvariantCulture));
                })));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", $"{key}.csv");
        });
    }

    // =========================================================================
    // HELPERS CHI TIẾT WAVE 4
    // =========================================================================

    private sealed record OrderComplainMngRow(
        long Id,
        string DealerCode,
        string OrderComplainNo,
        string TSTOrderComplainNo,
        string OrderComplainType,
        string OrderComplainTypeName,
        string PartCode,
        string VieName,
        decimal Quantity,
        string Description,
        string RequestOrderNo,
        string OrderNo,
        string VINCode,
        DateTime CreateDTime,
        string CreateDate,
        string CreateBy,
        string DMSOrderComplainStatus,
        string DMSOrderComplainStatusName,
        string TSTOrderComplainStatus,
        string TSTOrderComplainStatusName,
        string TSTEmployeeCode,
        string Resolution,
        DateTime? DeliveryDateTime,
        string DeliveryBy,
        string TransportUnit
    );

    private static async Task<List<OrderComplainMngRow>> BuildOrderComplainMngQuery(
        AppDbContext db, Guid orgId,
        string? orderComplainNo, string? createDTimeFrom, string? createDTimeTo,
        string? dmsStatus, string? tstStatus, string? partCode, string? dealerCode)
    {
        var typeNames = await db.MstOrderComplainTypes
            .Where(x => x.OrgId == orgId)
            .ToDictionaryAsync(x => x.OrderComplainType, x => x.OrderComplainTypeName ?? x.OrderComplainType, StringComparer.OrdinalIgnoreCase);

        var rows = await db.OrderComplains
            .Where(x => x.OrgId == orgId)
            .OrderByDescending(x => x.CreateDTime).ThenBy(x => x.OrderComplainNo)
            .AsNoTracking().ToListAsync();

        var noF = (orderComplainNo ?? "").Trim();
        var partF = (partCode ?? "").Trim();
        var dlF = (dealerCode ?? "").Trim();
        var dmsF = (dmsStatus ?? "").Trim();
        var tstF = (tstStatus ?? "").Trim();
        var hasFrom = TryParseDate(createDTimeFrom, out var dtFrom);
        var hasTo = TryParseDate(createDTimeTo, out var dtTo);

        return rows
            .Where(x => (noF.Length == 0 || x.OrderComplainNo.Contains(noF, StringComparison.OrdinalIgnoreCase))
                && (partF.Length == 0 || (x.PartCode ?? "").Contains(partF, StringComparison.OrdinalIgnoreCase))
                && (dlF.Length == 0 || string.Equals(x.DealerCode, dlF, StringComparison.OrdinalIgnoreCase))
                && (dmsF.Length == 0 || string.Equals(x.DMSStatus, dmsF, StringComparison.OrdinalIgnoreCase))
                && (tstF.Length == 0 || string.Equals(x.TSTStatus, tstF, StringComparison.OrdinalIgnoreCase))
                && (!hasFrom || x.CreateDTime >= dtFrom.Date)
                && (!hasTo || x.CreateDTime <= dtTo.Date.AddDays(1).AddSeconds(-1)))
            .Select(x =>
            {
                var cType = x.ComplainType ?? "";
                var tName = typeNames.TryGetValue(cType, out var nm) ? nm : cType;
                return new OrderComplainMngRow(
                    x.Id,
                    x.DealerCode ?? "",
                    x.OrderComplainNo,
                    x.TSTOrderComplainNo ?? "",
                    cType,
                    tName,
                    x.PartCode ?? "",
                    x.VieName ?? "",
                    x.Quantity ?? 0m,
                    x.Content ?? "",
                    x.RequestOrderNo ?? "",
                    x.OrderPartNo,
                    x.VINCode ?? "",
                    x.CreateDTime,
                    x.CreateDTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    x.CreateBy ?? "",
                    x.DMSStatus,
                    ServiceModuleConst.GetDMSOrderComplainStatusName(x.DMSStatus),
                    x.TSTStatus,
                    ServiceModuleConst.GetTSTOrderComplainStatusName(x.TSTStatus),
                    x.TSTEmployeeCode ?? "",
                    x.Resolution ?? "",
                    x.DeliveryDateTime,
                    x.DeliveryBy ?? "",
                    x.TransportUnit ?? ""
                );
            })
            .ToList();
    }

    private sealed record CampaignListRow(
        long Id,
        string CamMarketingNo,
        string CamMarketingName,
        string CamMarketingDesc,
        DateTime CreateDTime,
        string CreateDate,
        string EffDateStart,
        string EffDateEnd,
        string WarrantyDateStart,
        string WarrantyDateEnd,
        string ConditionVIN,
        string ConditionPlateNo,
        string ConditionDealer,
        string ConditionFullVIN,
        string CamMarketingStatus,
        string CamMarketingStatusName,
        DateTime? ApprDTime,
        string ApprBy,
        string Remark,
        int FullVinCount,
        int PartCount,
        int DealerCount
    );

    private static async Task<List<CampaignListRow>> BuildCampaignListAsync(
        AppDbContext db, Guid orgId,
        string? dealerCode, string? camMarketingNo, string? camMarketingName,
        string? effDateFrom, string? effDateTo, string? status, bool isDealerView, bool? queryFullHistory = null)
    {
        var campaigns = await db.CampaignMarketings
            .Where(x => x.OrgId == orgId)
            .OrderByDescending(x => x.CreateDTime).ThenBy(x => x.CamMarketingNo)
            .AsNoTracking().ToListAsync();

        var fullVinCounts = (await db.CampaignMarketingFullVins.Where(x => x.OrgId == orgId).Select(x => x.CamNo).ToListAsync())
            .GroupBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var partCounts = (await db.CampaignMarketingParts.Where(x => x.OrgId == orgId).Select(x => x.CampaignId).ToListAsync())
            .GroupBy(x => x)
            .ToDictionary(g => g.Key, g => g.Count());

        var dealerMap = (await db.CampaignMarketingDealers.Where(x => x.OrgId == orgId).ToListAsync())
            .GroupBy(x => x.CamNo, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var dlF = (dealerCode ?? "").Trim().ToUpperInvariant();
        var noF = (camMarketingNo ?? "").Trim();
        var nameF = (camMarketingName ?? "").Trim();
        var stF = isDealerView ? "A" : (status ?? "").Trim();
        var hasFrom = TryParseDate(effDateFrom, out var dtFrom);
        var hasTo = TryParseDate(effDateTo, out var dtTo);
        var whCutoff = DateTime.Today.AddYears(-1);

        return campaigns
            .Where(c =>
            {
                if (stF.Length > 0 && !string.Equals(c.CamMarketingStatus, stF, StringComparison.OrdinalIgnoreCase)) return false;
                if (isDealerView && queryFullHistory == false && c.EffDateEnd.Date < whCutoff) return false;
                if (noF.Length > 0 && !c.CamMarketingNo.Contains(noF, StringComparison.OrdinalIgnoreCase)) return false;
                if (nameF.Length > 0 && !c.CamMarketingName.Contains(nameF, StringComparison.OrdinalIgnoreCase)) return false;
                if (hasFrom && c.EffDateEnd.Date < dtFrom.Date) return false;
                if (hasTo && c.EffDateStart.Date > dtTo.Date) return false;
                if (dlF.Length > 0 && dlF != "HTC" && dlF != "FL001")
                {
                    dealerMap.TryGetValue(c.CamMarketingNo, out var dlRows);
                    if (!MatchesDealerScope(c.ConditionDealer, dlRows ?? new List<CampaignMarketingDealer>(), dlF)) return false;
                }
                return true;
            })
            .Select(c => new CampaignListRow(
                c.Id,
                c.CamMarketingNo,
                c.CamMarketingName,
                c.CamMarketingDesc ?? "",
                c.CreateDTime,
                c.CreateDTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                c.EffDateStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                c.EffDateEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                c.WarrantyDateStart?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                c.WarrantyDateEnd?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                c.ConditionVIN ?? "",
                c.ConditionPlateNo ?? "",
                c.ConditionDealer ?? "",
                c.ConditionFullVIN ?? "",
                c.CamMarketingStatus,
                string.Equals(c.CamMarketingStatus, "A", StringComparison.OrdinalIgnoreCase) ? "Đã duyệt" : "Chờ duyệt",
                c.ApprDTime,
                c.ApprBy ?? "",
                c.Remark ?? "",
                fullVinCounts.TryGetValue(c.CamMarketingNo, out var fvCnt) ? fvCnt : 0,
                partCounts.TryGetValue(c.Id, out var pCnt) ? pCnt : 0,
                dealerMap.TryGetValue(c.CamMarketingNo, out var dlList) ? dlList.Count : SplitCsvUnique(c.ConditionDealer).Count
            ))
            .ToList();
    }

    private static async Task<object> BuildCampaignDetailPayloadAsync(AppDbContext db, Guid orgId, CampaignMarketing c)
    {
        var fullVins = await db.CampaignMarketingFullVins
            .Where(x => x.OrgId == orgId && x.CamNo == c.CamMarketingNo)
            .OrderBy(x => x.MyIdxSeq).ThenBy(x => x.VinNo)
            .Select(x => new { fullVIN = x.VinNo, camMarketingFullVinStatus = x.CamMarketingFullVinStatus ?? c.CamMarketingStatus })
            .ToListAsync();

        var parts = await db.CampaignMarketingParts
            .Where(x => x.OrgId == orgId && x.CampaignId == c.Id)
            .OrderBy(x => x.PartCode)
            .Select(x => new { partCode = x.PartCode, percentDiscount = x.PercentDiscount, camMarketingPartStatus = x.CamMarketingPartStatus ?? c.CamMarketingStatus })
            .ToListAsync();

        var vins = await db.CampaignMarketingVins
            .Where(x => x.OrgId == orgId && x.CamNo == c.CamMarketingNo)
            .Select(x => x.VIN).ToListAsync();
        var plateNos = await db.CampaignMarketingPlateNos
            .Where(x => x.OrgId == orgId && x.CamNo == c.CamMarketingNo)
            .Select(x => x.StartPlateNo).ToListAsync();
        var dealers = await db.CampaignMarketingDealers
            .Where(x => x.OrgId == orgId && x.CamNo == c.CamMarketingNo)
            .Select(x => x.DealerCode).ToListAsync();

        return new
        {
            c.Id,
            camMarketingNo = c.CamMarketingNo,
            camMarketingName = c.CamMarketingName,
            camMarketingDesc = c.CamMarketingDesc ?? "",
            createDTime = c.CreateDTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            effDateStart = c.EffDateStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            effDateEnd = c.EffDateEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            warrantyDateStart = c.WarrantyDateStart?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
            warrantyDateEnd = c.WarrantyDateEnd?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
            conditionVIN = c.ConditionVIN ?? "",
            conditionPlateNo = c.ConditionPlateNo ?? "",
            conditionDealer = c.ConditionDealer ?? "",
            conditionFullVIN = c.ConditionFullVIN ?? "",
            camMarketingStatus = c.CamMarketingStatus,
            camMarketingStatusName = string.Equals(c.CamMarketingStatus, "A", StringComparison.OrdinalIgnoreCase) ? "Đã duyệt" : "Chờ duyệt",
            apprDTime = c.ApprDTime,
            apprBy = c.ApprBy ?? "",
            remark = c.Remark ?? "",
            createBy = c.CreateBy ?? "",
            logLUDateTime = c.LogLUDateTime,
            logLUBy = c.LogLUBy ?? "",
            canEdit = string.Equals(c.CamMarketingStatus, "P", StringComparison.OrdinalIgnoreCase),
            vins,
            plateNos,
            dealers,
            fullVins,
            parts
        };
    }

    private static bool MatchesDealerScope(string? conditionDealerCsv, List<CampaignMarketingDealer> dealerRows, string dealerCode)
    {
        var csvList = SplitCsvUnique(conditionDealerCsv);
        if (csvList.Count == 0 && dealerRows.Count == 0) return true; // không giới hạn đại lý
        if (csvList.Any(x => string.Equals(x, dealerCode, StringComparison.OrdinalIgnoreCase))) return true;
        return dealerRows.Any(x => string.Equals(x.DealerCode, dealerCode, StringComparison.OrdinalIgnoreCase));
    }

    private static bool TrySplitCsvNoDup(string? csv, out List<string> items, out string dupValue)
    {
        items = new List<string>();
        dupValue = "";
        if (string.IsNullOrWhiteSpace(csv)) return true;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var val = raw.ToUpperInvariant();
            if (val.Length == 0) continue;
            if (!seen.Add(val)) { dupValue = val; return false; }
            items.Add(val);
        }
        return true;
    }

    private static List<string> SplitCsvUnique(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv)) return new List<string>();
        var res = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var val = raw.ToUpperInvariant();
            if (val.Length > 0 && seen.Add(val)) res.Add(val);
        }
        return res;
    }

    private sealed record AccStockInRow(
        string PartCode,
        string Date,
        string StockInNo,
        string PartID,
        string VieName,
        string Unit,
        decimal Quantity,
        decimal Price,
        decimal Total,
        decimal Vat,
        decimal VatAmount,
        decimal AfterTax,
        string Location,
        string SupplierCode,
        string SupplierName,
        string DealerCode
    );

    private static async Task<List<AccStockInRow>> BuildInventoryAccStockInAsync(
        AppDbContext db, Guid orgId,
        string? dealerCode, string? fromDate, string? toDate,
        string? partCode, string? stockInNo, string? supplierCode)
    {
        var dlF = (dealerCode ?? "").Trim();
        var pcF = (partCode ?? "").Trim();
        var noF = (stockInNo ?? "").Trim();
        var spF = (supplierCode ?? "").Trim();
        var hasFrom = TryParseDate(fromDate, out var dtFrom);
        var hasTo = TryParseDate(toDate, out var dtTo);

        // Nguồn SerInventoryAccStockIn (BizCarSv.Inventory.Report.cs:4826): lọc Status = '3' (Kết thúc)
        var headers = await db.PartStockIns
            .Where(si => si.OrgId == orgId && si.Status == "3")
            .OrderBy(si => si.StockInNo).ThenBy(si => si.StockInDate)
            .AsNoTracking().ToListAsync();

        var filteredHeaders = headers
            .Where(h => (dlF.Length == 0 || string.Equals(h.DealerCode, dlF, StringComparison.OrdinalIgnoreCase))
                && (noF.Length == 0 || h.StockInNo.Contains(noF, StringComparison.OrdinalIgnoreCase))
                && (!hasFrom || h.StockInDate.Date >= dtFrom.Date)
                && (!hasTo || h.StockInDate.Date <= dtTo.Date))
            .ToList();

        if (filteredHeaders.Count == 0) return new List<AccStockInRow>();

        var headerMap = filteredHeaders.ToDictionary(h => h.Id);
        var headerIds = headerMap.Keys.ToList();
        var lines = await db.PartStockInLines
            .Where(l => l.OrgId == orgId && headerIds.Contains(l.StockInId))
            .AsNoTracking().ToListAsync();

        var suppliers = await db.SerMstSuppliers.Where(s => s.OrgId == orgId).ToListAsync();
        var parts = await db.ServiceParts.Where(p => p.OrgId == orgId).ToListAsync();

        var result = new List<AccStockInRow>();
        foreach (var l in lines)
        {
            if (!headerMap.TryGetValue(l.StockInId, out var h)) continue;
            if (pcF.Length > 0 && !l.PartCode.Contains(pcF, StringComparison.OrdinalIgnoreCase)) continue;

            var sup = suppliers.FirstOrDefault(s =>
                (!string.IsNullOrWhiteSpace(h.SupplierID) && (string.Equals(s.SupplierID, h.SupplierID, StringComparison.OrdinalIgnoreCase) || string.Equals(s.SupplierCode, h.SupplierID, StringComparison.OrdinalIgnoreCase))));
            var supCode = sup?.SupplierCode ?? h.SupplierID ?? "";
            var supName = sup?.SupplierName ?? supCode;

            if (spF.Length > 0 && !supCode.Contains(spF, StringComparison.OrdinalIgnoreCase) && !supName.Contains(spF, StringComparison.OrdinalIgnoreCase))
                continue;

            var mp = parts.FirstOrDefault(p => string.Equals(p.PartCode, l.PartCode, StringComparison.OrdinalIgnoreCase));
            var total = l.BeforeTax > 0 ? l.BeforeTax : Math.Round(l.Quantity * l.Price, 2, MidpointRounding.AwayFromZero);
            var vatAmt = Math.Round(l.VAT * l.Price * l.Quantity * 0.01m, 2, MidpointRounding.AwayFromZero);
            var afterTax = l.AfterTax > 0 ? l.AfterTax : total + vatAmt;

            result.Add(new AccStockInRow(
                l.PartCode,
                h.StockInDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                h.StockInNo,
                FirstNonEmpty(l.PartID, mp?.PartID, l.PartCode),
                FirstNonEmpty(l.PartName, mp?.PartName, l.PartCode),
                FirstNonEmpty(l.Unit, mp?.Unit, "Cái"),
                l.Quantity,
                l.Price,
                total,
                l.VAT,
                vatAmt,
                afterTax,
                FirstNonEmpty(l.Location, l.ActualLocationID, mp?.Location),
                supCode,
                supName,
                h.DealerCode ?? l.DealerCode ?? ""
            ));
        }
        return result;
    }

    private sealed record AccStockOutRow(
        string PartID,
        string StockOutNo,
        string Date,
        string StockOutOrderNo,
        string RONo,
        string PartCode,
        string VieName,
        string EngName,
        string Unit,
        decimal Quantity,
        decimal Price,
        decimal Vat,
        decimal Amount,
        string DealerCode
    );

    private static async Task<List<AccStockOutRow>> BuildInventoryAccStockOutAsync(
        AppDbContext db, Guid orgId,
        string? dealerCode, string? fromDate, string? toDate,
        string? partCode, string? stockOutNo, string? roNo)
    {
        var dlF = (dealerCode ?? "").Trim();
        var pcF = (partCode ?? "").Trim();
        var noF = (stockOutNo ?? "").Trim();
        var roF = (roNo ?? "").Trim();
        var hasFrom = TryParseDate(fromDate, out var dtFrom);
        var hasTo = TryParseDate(toDate, out var dtTo);

        // Nguồn SerInventoryAccStockOut01 (BizCarSv.Inventory.Report.cs:4963): lọc Status = '3' (Kết thúc)
        var headers = await db.PartStockOuts
            .Where(so => so.OrgId == orgId && so.Status == "3")
            .OrderBy(so => so.StockOutNo).ThenBy(so => so.StockOutDate)
            .AsNoTracking().ToListAsync();

        var filteredHeaders = headers
            .Where(h =>
            {
                var effDate = (h.StockOutDateTime ?? h.StockOutDate).Date;
                return (dlF.Length == 0 || string.Equals(h.DealerCode, dlF, StringComparison.OrdinalIgnoreCase))
                    && (noF.Length == 0 || h.StockOutNo.Contains(noF, StringComparison.OrdinalIgnoreCase))
                    && (!hasFrom || effDate >= dtFrom.Date)
                    && (!hasTo || effDate <= dtTo.Date);
            })
            .ToList();

        if (filteredHeaders.Count == 0) return new List<AccStockOutRow>();

        var headerMap = filteredHeaders.ToDictionary(h => h.Id);
        var headerIds = headerMap.Keys.ToList();
        var lines = await db.PartStockOutLines
            .Where(l => l.OrgId == orgId && headerIds.Contains(l.StockOutId))
            .OrderBy(l => l.PartCode)
            .AsNoTracking().ToListAsync();

        var stockOutOrders = await db.SerStockOutOrders.Where(x => x.OrgId == orgId).ToListAsync();
        var parts = await db.ServiceParts.Where(p => p.OrgId == orgId).ToListAsync();

        var result = new List<AccStockOutRow>();
        foreach (var l in lines)
        {
            if (!headerMap.TryGetValue(l.StockOutId, out var h)) continue;
            if (pcF.Length > 0 && !l.PartCode.Contains(pcF, StringComparison.OrdinalIgnoreCase)) continue;

            var soo = stockOutOrders.FirstOrDefault(o =>
                (l.StockOutOrderID.HasValue && o.Id == l.StockOutOrderID.Value)
                || (!string.IsNullOrWhiteSpace(l.StockOutOrderNo) && string.Equals(o.StockOutOrderNo, l.StockOutOrderNo, StringComparison.OrdinalIgnoreCase)));
            var resolvedOrderNo = FirstNonEmpty(l.StockOutOrderNo, soo?.StockOutOrderNo);
            var resolvedRoNo = soo?.RONo ?? "";
            if (roF.Length > 0 && !resolvedRoNo.Contains(roF, StringComparison.OrdinalIgnoreCase)) continue;

            var mp = parts.FirstOrDefault(p => string.Equals(p.PartCode, l.PartCode, StringComparison.OrdinalIgnoreCase));
            var price = l.Price ?? mp?.Price ?? 0m;
            var vat = l.VAT;
            var amount = l.TotalPrice > 0
                ? l.TotalPrice
                : Math.Round((l.Quantity * price) + (l.Quantity * price * vat * 0.01m), 2, MidpointRounding.AwayFromZero);

            result.Add(new AccStockOutRow(
                FirstNonEmpty(l.PartID, mp?.PartID, l.PartCode),
                h.StockOutNo,
                (h.StockOutDateTime ?? h.StockOutDate).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                resolvedOrderNo,
                resolvedRoNo,
                l.PartCode,
                FirstNonEmpty(l.PartName, mp?.PartName, l.PartCode),
                mp?.EngName ?? "",
                FirstNonEmpty(l.UnitCode, mp?.Unit, "Cái"),
                l.Quantity,
                price,
                vat,
                amount,
                h.DealerCode ?? l.DealerCode ?? ""
            ));
        }
        return result;
    }

    private sealed record ReportColumnDef(string Key, string Label, string Align = "l");
    private sealed record ServiceReportPayload(
        string ReportKey,
        string ReportName,
        List<ReportColumnDef> Columns,
        List<Dictionary<string, object?>> Rows,
        Dictionary<string, object?> Summary
    );

    private static async Task<ServiceReportPayload> BuildServiceReportAsync(
        AppDbContext db, Guid orgId, string reportKey,
        string? fromDate, string? toDate, string? dealerCode, string? status)
    {
        var dlF = (dealerCode ?? "").Trim();
        var stF = (status ?? "").Trim();
        var hasFrom = TryParseDate(fromDate, out var dtFrom);
        var hasTo = TryParseDate(toDate, out var dtTo);

        var ros = await db.RepairOrders
            .Where(r => r.OrgId == orgId)
            .OrderByDescending(r => r.CheckInDate ?? r.CreatedAt)
            .AsNoTracking().ToListAsync();

        var filteredRos = ros.Where(r =>
        {
            if (dlF.Length > 0 && !string.Equals(r.DealerCode, dlF, StringComparison.OrdinalIgnoreCase)) return false;
            if (stF.Length > 0 && !string.Equals(r.Status, stF, StringComparison.OrdinalIgnoreCase)) return false;
            if (reportKey == "SER_RO_REPORTRESULT_REVENUE")
            {
                if (hasFrom || hasTo)
                {
                    if (!r.PaidCreatedDate.HasValue) return false;
                    var paidDt = r.PaidCreatedDate.Value.Date;
                    if (hasFrom && paidDt < dtFrom.Date) return false;
                    if (hasTo && paidDt > dtTo.Date) return false;
                }
            }
            else
            {
                var checkIn = (r.CheckInDate ?? r.CreatedAt).Date;
                if (hasFrom && checkIn < dtFrom.Date) return false;
                if (hasTo && checkIn > dtTo.Date) return false;
            }
            return true;
        }).ToList();

        var roIds = filteredRos.Select(r => r.Id).ToList();
        var svcItems = roIds.Count == 0
            ? new List<RoServiceItem>()
            : await db.RoServiceItems.Where(s => s.OrgId == orgId && roIds.Contains(s.RoId)).AsNoTracking().ToListAsync();
        var partItems = roIds.Count == 0
            ? new List<RoPartItem>()
            : await db.RoPartItems.Where(p => p.OrgId == orgId && roIds.Contains(p.RoId)).AsNoTracking().ToListAsync();

        if (reportKey == "RO_SUMARY_DATE")
        {
            var cols = new List<ReportColumnDef>
            {
                new("roNo", "Số lệnh"),
                new("plateNo", "Biển số"),
                new("cusRequest", "Yêu cầu KH"),
                new("checkInDate", "Ngày vào xưởng"),
                new("assistant", "CVDV"),
                new("km", "Số Km", "r"),
                new("statusName", "Trạng thái"),
                new("modelName", "Model"),
                new("revenue", "Doanh thu (VAT)", "r")
            };
            var rows = filteredRos.Select(r =>
            {
                var pSum = partItems.Where(p => p.RoId == r.Id).Sum(p => p.Amount > 0 ? p.Amount : p.UnitPrice * p.NeedQty * p.Factor * (1m + p.Vat / 100m));
                var sSum = svcItems.Where(s => s.RoId == r.Id).Sum(s => s.Amount > 0 ? s.Amount : s.Price * s.Factor * (1m + s.Vat / 100m));
                var rev = Math.Round(pSum + sSum, 2, MidpointRounding.AwayFromZero);
                return new Dictionary<string, object?>
                {
                    ["roNo"] = "LS-" + r.RONo,
                    ["plateNo"] = r.LicensePlate,
                    ["cusRequest"] = r.CusRequest ?? "",
                    ["checkInDate"] = (r.CheckInDate ?? r.CreatedAt).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                    ["assistant"] = r.Assistant ?? r.Creator ?? "",
                    ["km"] = r.Km ?? "",
                    ["statusName"] = GetRoStatusName(r.Status),
                    ["modelName"] = r.TrademarkNameModel ?? r.ModelID ?? "",
                    ["revenue"] = rev
                };
            }).ToList();
            var totalRev = rows.Sum(r => Convert.ToDecimal(r["revenue"] ?? 0m, CultureInfo.InvariantCulture));
            return new ServiceReportPayload(reportKey, "Tổng hợp lệnh theo ngày", cols, rows,
                new Dictionary<string, object?> { ["count"] = rows.Count, ["totalRevenue"] = totalRev });
        }

        if (reportKey == "SERVICE_SUMARY")
        {
            var cols = new List<ReportColumnDef>
            {
                new("roNo", "Số lệnh"),
                new("checkInDate", "Ngày vào xưởng"),
                new("plateNo", "Biển số"),
                new("serCode", "Mã công việc"),
                new("serName", "Tên công việc"),
                new("factor", "Hệ số", "r"),
                new("price", "Đơn giá", "r"),
                new("vat", "VAT %", "r"),
                new("amount", "Thành tiền", "r"),
                new("statusName", "Trạng thái")
            };
            var roMap = filteredRos.ToDictionary(r => r.Id);
            var rows = new List<Dictionary<string, object?>>();
            foreach (var s in svcItems)
            {
                if (!roMap.TryGetValue(s.RoId, out var r)) continue;
                var amt = s.Amount > 0 ? s.Amount : Math.Round(s.Factor * s.Price * (1m + s.Vat / 100m), 2, MidpointRounding.AwayFromZero);
                rows.Add(new Dictionary<string, object?>
                {
                    ["roNo"] = "LS-" + r.RONo,
                    ["checkInDate"] = (r.CheckInDate ?? r.CreatedAt).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["plateNo"] = r.LicensePlate,
                    ["serCode"] = s.SerCode,
                    ["serName"] = s.SerName ?? s.SerCode,
                    ["factor"] = s.Factor,
                    ["price"] = s.Price,
                    ["vat"] = s.Vat,
                    ["amount"] = amt,
                    ["statusName"] = GetRoStatusName(r.Status)
                });
            }
            var totalAmt = rows.Sum(r => Convert.ToDecimal(r["amount"] ?? 0m, CultureInfo.InvariantCulture));
            return new ServiceReportPayload(reportKey, "Thống kê dịch vụ", cols, rows,
                new Dictionary<string, object?> { ["count"] = rows.Count, ["totalAmount"] = totalAmt });
        }

        if (reportKey == "SER_RO_SUMARY_NOTRESPONDING")
        {
            var cols = new List<ReportColumnDef>
            {
                new("roId", "ROID"),
                new("roNo", "Số lệnh"),
                new("plateNo", "Biển số"),
                new("checkInDate", "Ngày vào xưởng"),
                new("creator", "Người tạo"),
                new("cusRequest", "Yêu cầu KH / Lý do")
            };
            var rows = filteredRos
                .Where(r => string.Equals(r.Status, "NORE", StringComparison.OrdinalIgnoreCase))
                .Select(r => new Dictionary<string, object?>
                {
                    ["roId"] = r.Id,
                    ["roNo"] = "LS-" + r.RONo,
                    ["plateNo"] = r.LicensePlate,
                    ["checkInDate"] = (r.CheckInDate ?? r.CreatedAt).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                    ["creator"] = r.Creator ?? r.CreatedBy ?? "",
                    ["cusRequest"] = r.CusRequest ?? ""
                }).ToList();
            return new ServiceReportPayload(reportKey, "Thống kê lệnh hủy (NORE)", cols, rows,
                new Dictionary<string, object?> { ["count"] = rows.Count });
        }

        if (reportKey == "SER_RO_SUMARY_REVENUE")
        {
            var cols = new List<ReportColumnDef>
            {
                new("roNo", "Số lệnh"),
                new("plateNo", "Biển số"),
                new("cusName", "Khách hàng"),
                new("cusRequest", "Yêu cầu KH"),
                new("checkInDate", "Ngày vào xưởng"),
                new("createdDate", "Ngày lập"),
                new("revenue", "Doanh thu (FNS)", "r")
            };
            var rows = filteredRos
                .Where(r => string.Equals(r.Status, "FNS", StringComparison.OrdinalIgnoreCase))
                .Select(r =>
                {
                    var pSum = partItems.Where(p => p.RoId == r.Id).Sum(p => p.Amount > 0 ? p.Amount : p.UnitPrice * p.NeedQty * p.Factor * (1m + p.Vat / 100m));
                    var sSum = svcItems.Where(s => s.RoId == r.Id).Sum(s => s.Amount > 0 ? s.Amount : s.Price * s.Factor * (1m + s.Vat / 100m));
                    var rev = Math.Round(pSum + sSum, 2, MidpointRounding.AwayFromZero);
                    return new Dictionary<string, object?>
                    {
                        ["roNo"] = "LS-" + r.RONo,
                        ["plateNo"] = r.LicensePlate,
                        ["cusName"] = r.CusName ?? "",
                        ["cusRequest"] = r.CusRequest ?? "",
                        ["checkInDate"] = (r.CheckInDate ?? r.CreatedAt).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        ["createdDate"] = (r.CreatedDate ?? r.CreatedAt).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        ["revenue"] = rev
                    };
                }).ToList();
            var totalRev = rows.Sum(r => Convert.ToDecimal(r["revenue"] ?? 0m, CultureInfo.InvariantCulture));
            return new ServiceReportPayload(reportKey, "Tổng hợp doanh thu", cols, rows,
                new Dictionary<string, object?> { ["count"] = rows.Count, ["totalRevenue"] = totalRev });
        }

        // SER_RO_REPORTRESULT_REVENUE — Báo cáo kết quả kinh doanh (Status in ('FNS','PAID'))
        var resCols = new List<ReportColumnDef>
        {
            new("roNo", "Số lệnh"),
            new("plateNo", "Biển số"),
            new("cusName", "Khách hàng"),
            new("checkInDate", "Ngày vào xưởng"),
            new("paidCreatedDate", "Ngày thanh toán"),
            new("serPrice", "Doanh thu công", "r"),
            new("partOut", "Doanh thu PT", "r"),
            new("partIn", "Giá vốn PT", "r"),
            new("profit", "Lợi nhuận", "r")
        };
        var allParts = await db.ServiceParts.Where(p => p.OrgId == orgId).AsNoTracking().ToListAsync();
        var costMap = allParts.GroupBy(p => p.PartCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Cost, StringComparer.OrdinalIgnoreCase);

        // Tính giá vốn PT FIFO từ Ser_Inv_StockInDetail qua PartInstance + Ser_Inv_StockOutOrder (BizCarSv.Service.Report.cs:1389-1430)
        var paidRoNos = filteredRos
            .Where(r => string.Equals(r.Status, "FNS", StringComparison.OrdinalIgnoreCase) || string.Equals(r.Status, "PAID", StringComparison.OrdinalIgnoreCase))
            .Select(r => r.RONo)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var roFifoCostMap = new Dictionary<(string RoNo, string PartCode), (decimal TotalCost, decimal TotalQty)>();
        if (paidRoNos.Count > 0)
        {
            var soOrders = await db.SerStockOutOrders
                .Where(o => o.OrgId == orgId && o.RONo != null && paidRoNos.Contains(o.RONo))
                .AsNoTracking().ToListAsync();
            if (soOrders.Count > 0)
            {
                var orderIds = soOrders.Select(o => o.Id).ToHashSet();
                var orderLinks = await db.SerStockOutOrderStockOuts
                    .Where(l => l.OrgId == orgId && orderIds.Contains(l.StockOutOrderId))
                    .AsNoTracking().ToListAsync();
                var soIds = orderLinks.Select(l => l.StockOutId).ToHashSet();
                if (soIds.Count > 0)
                {
                    var finishedSoIds = (await db.PartStockOuts
                            .Where(so => so.OrgId == orgId && soIds.Contains(so.Id) && so.Status == "3")
                            .Select(so => so.Id)
                            .ToListAsync())
                        .ToHashSet();
                    var soToRoMap = orderLinks
                        .Where(l => finishedSoIds.Contains(l.StockOutId))
                        .Join(soOrders, l => l.StockOutOrderId, o => o.Id, (l, o) => new { l.StockOutId, RoNo = o.RONo ?? "" })
                        .GroupBy(x => x.StockOutId)
                        .ToDictionary(g => g.Key, g => g.First().RoNo);
                    if (soToRoMap.Count > 0)
                    {
                        var finishedKeys = soToRoMap.Keys.ToList();
                        var insts = await db.PartInstances
                            .Where(pi => pi.OrgId == orgId && pi.StockOutId.HasValue && finishedKeys.Contains(pi.StockOutId.Value) && pi.StockInId.HasValue)
                            .AsNoTracking().ToListAsync();
                        var siIds = insts.Select(pi => pi.StockInId!.Value).Distinct().ToList();
                        var siLines = siIds.Count == 0
                            ? new List<PartStockInLine>()
                            : await db.PartStockInLines.Where(l => l.OrgId == orgId && siIds.Contains(l.StockInId)).AsNoTracking().ToListAsync();
                        var siPriceMap = siLines
                            .GroupBy(l => (l.StockInId, l.PartCode.ToUpperInvariant()))
                            .ToDictionary(g => g.Key, g => g.First().Price);

                        foreach (var pi in insts)
                        {
                            if (!pi.StockOutId.HasValue || !soToRoMap.TryGetValue(pi.StockOutId.Value, out var roNo)) continue;
                            var pcKey = (pi.PartCode ?? "").Trim().ToUpperInvariant();
                            if (pcKey.Length == 0) continue;
                            var unitCost = pi.SIPrice ?? (pi.StockInId.HasValue && siPriceMap.TryGetValue((pi.StockInId.Value, pcKey), out var sp) ? sp : (costMap.TryGetValue(pcKey, out var mc) ? mc : 0m));
                            var key = (roNo.ToUpperInvariant(), pcKey);
                            var cur = roFifoCostMap.TryGetValue(key, out var prev) ? prev : (TotalCost: 0m, TotalQty: 0m);
                            roFifoCostMap[key] = (cur.TotalCost + unitCost * pi.Quantity, cur.TotalQty + pi.Quantity);
                        }
                    }
                }
            }
        }

        var resRows = filteredRos
            .Where(r => string.Equals(r.Status, "FNS", StringComparison.OrdinalIgnoreCase) || string.Equals(r.Status, "PAID", StringComparison.OrdinalIgnoreCase))
            .Select(r =>
            {
                var serPrice = Math.Round(svcItems.Where(s => s.RoId == r.Id)
                    .Sum(s => s.Amount > 0 ? s.Amount : s.Price * s.Factor * (1m + s.Vat / 100m)), 2, MidpointRounding.AwayFromZero);
                var rParts = partItems.Where(p => p.RoId == r.Id).ToList();
                var partOut = Math.Round(rParts.Sum(p => p.Amount > 0 ? p.Amount : p.UnitPrice * p.NeedQty * p.Factor * (1m + p.Vat / 100m)), 2, MidpointRounding.AwayFromZero);
                var roKey = (r.RONo ?? "").Trim().ToUpperInvariant();
                var partIn = Math.Round(rParts.Sum(p =>
                {
                    var pk = (p.PartCode ?? "").Trim().ToUpperInvariant();
                    if (roFifoCostMap.TryGetValue((roKey, pk), out var fifo) && fifo.TotalQty > 0m)
                        return (fifo.TotalCost / fifo.TotalQty) * p.NeedQty;
                    return (costMap.TryGetValue(p.PartCode, out var c) ? c : 0m) * p.NeedQty;
                }), 2, MidpointRounding.AwayFromZero);
                var profit = Math.Round(serPrice + partOut - partIn, 2, MidpointRounding.AwayFromZero);
                return new Dictionary<string, object?>
                {
                    ["roNo"] = "LS-" + r.RONo,
                    ["plateNo"] = r.LicensePlate,
                    ["cusName"] = r.CusName ?? "",
                    ["checkInDate"] = (r.CheckInDate ?? r.CreatedAt).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["paidCreatedDate"] = r.PaidCreatedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                    ["serPrice"] = serPrice,
                    ["partOut"] = partOut,
                    ["partIn"] = partIn,
                    ["profit"] = profit
                };
            }).ToList();

        return new ServiceReportPayload(
            "SER_RO_REPORTRESULT_REVENUE",
            "Báo cáo kết quả kinh doanh",
            resCols,
            resRows,
            new Dictionary<string, object?>
            {
                ["count"] = resRows.Count,
                ["totalSerPrice"] = resRows.Sum(r => Convert.ToDecimal(r["serPrice"] ?? 0m, CultureInfo.InvariantCulture)),
                ["totalPartOut"] = resRows.Sum(r => Convert.ToDecimal(r["partOut"] ?? 0m, CultureInfo.InvariantCulture)),
                ["totalPartIn"] = resRows.Sum(r => Convert.ToDecimal(r["partIn"] ?? 0m, CultureInfo.InvariantCulture)),
                ["totalProfit"] = resRows.Sum(r => Convert.ToDecimal(r["profit"] ?? 0m, CultureInfo.InvariantCulture))
            });
    }

    private static string GetReportErrorCode(string reportKey) => reportKey switch
    {
        "RO_SUMARY_DATE" => "ErrCarSv.Ser_RO_Sumary",
        "SERVICE_SUMARY" => "ErrCarSv.Ser_RO_Statistic_Service",
        "SER_RO_SUMARY_NOTRESPONDING" => "ErrCarSv.Ser_RO_Sumary_NotResponding",
        "SER_RO_SUMARY_REVENUE" => "ErrCarSv.Ser_RO_Sumary_Revenue",
        "SER_RO_REPORTRESULT_REVENUE" => "ErrCarSv.Ser_RO_ReportResult_Revenue",
        _ => "ErrCarSv.Ser_RO_Sumary"
    };

    private static string GetActor(ClaimsPrincipal user)
        => user.Identity?.Name ?? user.FindFirst("sub")?.Value ?? "admin";

    private static bool TryParseDate(string? s, out DateTime dt)
    {
        dt = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        return DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out dt);
    }

    private static string FirstNonEmpty(params string?[] vals)
    {
        foreach (var v in vals)
        {
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
        }
        return "";
    }

    private static string CsvEsc(string? val)
    {
        var s = val ?? "";
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return $"\"{s.Replace("\"", "\"\"")}\"";
        return s;
    }

    private static string GetRoStatusName(string? status) => (status ?? "").Trim().ToUpperInvariant() switch
    {
        "CRE" or "PRT" or "HRO" => "Chờ sửa",
        "INGA" => "Đang sửa",
        "RPRD" => "Sửa xong",
        "CEND" => "Kiểm tra cuối cùng",
        "PAID" => "Thanh toán xong",
        "FNS" => "Đã giao xe",
        "REJ" => "Lệnh hủy",
        "W4P" or "HPA" or "NORE" => "Hủy, Hẹn lại",
        _ => "Không xác định"
    };
}

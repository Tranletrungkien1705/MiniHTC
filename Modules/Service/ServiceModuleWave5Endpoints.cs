using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Wave 5 của Module Service (tách độc lập hoàn toàn, KHÔNG chạm Program.cs) — port 1:1 10 màn hình Service:
/// 1. FrmSer_Technical_LibraryDetail.cs             → /ser_technical_library_detail.html     + /api/mod-service/technical-library*
/// 2. FrmStatusService.cs                           → /ser_status_service.html               + /api/mod-service/status-service
/// 3. FrmStatusServiceAdmin.cs                      → /ser_status_service_admin.html         + /api/mod-service/status-service/admin*
/// 4. FrmROSearchInfo.cs                            → /ser_ro_search_info.html               + /api/mod-service/ro-search-info*
/// 5. FrmStockOutOrder_SerROSearch.cs               → /ser_stock_out_order_ro_search.html    + /api/mod-service/stock-out-order/ro-search*
/// 6. FrmSupport_Ser_App.cs                         → /ser_support_app.html                  + /api/mod-service/support-appointments*
/// 7. FrmPartSearchInfo_HTC.cs                      → /ser_part_search_info_htc.html         + /api/mod-service/part-search-info-htc*
/// 8. FrmRpt_InventoryBalance_StationInvQtyMin.cs   → /ser_rpt_inventory_min.html            + /api/mod-service/rpt-inventory-min*
/// 9. FrmReport_KPI.cs                              → /ser_report_kpi.html                   + /api/mod-service/report-kpi*
/// 10. FrmReport_KPI_RealHTC.cs                     → /ser_report_kpi_real_htc.html          + /api/mod-service/report-kpi-real-htc*
/// </summary>
public static class ServiceModuleWave5Endpoints
{
    public static void MapServiceWave5Endpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/mod-service").RequireAuthorization();

        // =========================================================================
        // 0. DANH MỤC TRA CỨU DÙNG CHUNG WAVE 5
        // =========================================================================
        g.MapGet("/wave5-lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.Status == "1" || d.FlagActive == "1"))
                .OrderBy(d => d.DealerCode)
                .Select(d => new
                {
                    dealerCode = d.DealerCode,
                    dealerName = d.DealerName,
                    flagDealerHTC = d.FlagDealerHTC
                })
                .ToListAsync();

            var htcDealers = dealers
                .Where(d => !string.Equals(d.dealerCode, "HTC", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(d.dealerCode, "FL001", StringComparison.OrdinalIgnoreCase)
                    && (d.flagDealerHTC == "1" || dealers.All(x => string.IsNullOrWhiteSpace(x.flagDealerHTC))))
                .ToList();

            var boms = await db.Boms
                .Where(b => b.OrgId == t.OrgId && b.FlagActive == "1")
                .OrderBy(b => b.BomCode)
                .Select(b => new
                {
                    bomCode = b.BomCode,
                    bomDesc = b.BOMDesc ?? b.ModelCode,
                    modelCode = b.ModelCode
                })
                .ToListAsync();

            var users = await db.SysUsers
                .Where(u => u.OrgId == t.OrgId && u.FlagActive == "1")
                .OrderBy(u => u.UserCode)
                .Select(u => new
                {
                    userCode = u.UserCode,
                    userName = u.UserName ?? u.UserCode,
                    dealerCode = u.DealerCode ?? ""
                })
                .ToListAsync();

            return Results.Ok(new
            {
                dealers,
                htcDealers,
                boms,
                users,
                appStatuses = ServiceModuleConst.AppStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
                roStages = new[]
                {
                    new { code = "CRE,PRT,HRO", name = "Chờ sửa" },
                    new { code = "INGA", name = "Đang sửa" },
                    new { code = "RPRD", name = "Sửa xong" },
                    new { code = "CEND", name = "Kiểm tra cuối cùng" },
                    new { code = "PAID", name = "Thanh toán xong" },
                    new { code = "FNS", name = "Đã giao xe" },
                    new { code = "W4P,HPA,NORE", name = "Không dùng / Hẹn lại" },
                    new { code = "REJ", name = "Lệnh hủy" }
                }
            });
        });

        // =========================================================================
        // MÀN 1: FrmSer_Technical_LibraryDetail.cs — Chi tiết thư viện kỹ thuật
        // =========================================================================
        g.MapGet("/technical-library", async (
            AppDbContext db,
            ITenantContext t,
            string? code,
            string? plateNo,
            string? model,
            string? type,
            string? isActive) =>
        {
            var q = db.TechnicalLibraries.Where(x => x.OrgId == t.OrgId);

            if (!string.IsNullOrWhiteSpace(code))
            {
                var c = code.Trim().ToUpperInvariant();
                q = q.Where(x => x.TechnicalLibraryCode.ToUpper().Contains(c));
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var p = plateNo.Trim().ToUpperInvariant();
                q = q.Where(x => x.PlateNo != null && x.PlateNo.ToUpper().Contains(p));
            }
            if (!string.IsNullOrWhiteSpace(model))
            {
                var m = model.Trim().ToUpperInvariant();
                q = q.Where(x => x.Model != null && x.Model.ToUpper().Contains(m));
            }
            if (!string.IsNullOrWhiteSpace(type))
            {
                var tp = type.Trim();
                q = q.Where(x => x.Type == tp);
            }
            if (!string.IsNullOrWhiteSpace(isActive))
            {
                var act = isActive.Trim();
                q = q.Where(x => x.IsActive == act);
            }

            // Lọc trước .Take(500)
            var list = await q
                .OrderByDescending(x => x.CreatedDate ?? x.CreatedAt)
                .ThenByDescending(x => x.Id)
                .Take(500)
                .Select(x => new
                {
                    x.Id,
                    technicalLibraryCode = x.TechnicalLibraryCode,
                    type = x.Type ?? "0",
                    typeName = x.Type == "1" ? "Phản tu" : "Thông thường",
                    dealerCode = x.DealerCode ?? "",
                    plateNo = x.PlateNo ?? "",
                    version = x.Version ?? "",
                    gear = x.Gear ?? "",
                    engine = x.Engine ?? "",
                    model = x.Model ?? "",
                    reRepairType = x.ReRepairType ?? "",
                    reRepairRemark = x.ReRepairRemark ?? "",
                    reRepairReason = x.ReRepairReason ?? "",
                    reRepairFeedback = x.ReRepairFeedback ?? "",
                    reRepairSolution = x.ReRepairSolution ?? "",
                    exclusionTest = x.ExclusionTest ?? "",
                    x.IsActive,
                    createdBy = x.CreatedBy ?? "",
                    createdDate = (x.CreatedDate ?? x.CreatedAt).ToString("yyyy-MM-dd HH:mm")
                })
                .AsNoTracking().ToListAsync();

            return Results.Ok(new { total = list.Count, items = list });
        });

        g.MapGet("/technical-library/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var key = code.Trim();
            if (string.IsNullOrWhiteSpace(key))
            {
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_Technical_Library_Get",
                    message = "Mã thư viện kỹ thuật không được để trống."
                });
            }

            var item = await db.TechnicalLibraries
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TechnicalLibraryCode.ToUpper() == key.ToUpper());

            if (item is null)
            {
                return Results.NotFound(new
                {
                    error = "ErrCarSv.Ser_Technical_Library_CheckDB_TechnicalLibraryCodeNotFound",
                    message = $"Không tìm thấy bài viết thư viện kỹ thuật '{key}'."
                });
            }

            return Results.Ok(new
            {
                item.Id,
                technicalLibraryCode = item.TechnicalLibraryCode,
                type = item.Type ?? "0",
                typeName = item.Type == "1" ? "Phản tu" : "Thông thường",
                dealerCode = item.DealerCode ?? "",
                plateNo = item.PlateNo ?? "",
                version = item.Version ?? "",
                gear = item.Gear ?? "",
                engine = item.Engine ?? "",
                model = item.Model ?? "",
                reRepairType = item.ReRepairType ?? "",
                reRepairRemark = item.ReRepairRemark ?? "",
                reRepairReason = item.ReRepairReason ?? "",
                reRepairFeedback = item.ReRepairFeedback ?? "",
                reRepairSolution = item.ReRepairSolution ?? "",
                exclusionTest = item.ExclusionTest ?? "",
                item.IsActive,
                createdBy = item.CreatedBy ?? "",
                createdDate = (item.CreatedDate ?? item.CreatedAt).ToString("yyyy-MM-dd HH:mm"),
                logLUBy = item.LogLUBy ?? "",
                logLUDateTime = item.LogLUDateTime?.ToString("yyyy-MM-dd HH:mm") ?? ""
            });
        });

        // =========================================================================
        // MÀN 2: FrmStatusService.cs — Bảng tiến độ dịch vụ thời gian thực
        // =========================================================================
        g.MapGet("/status-service", async (
            AppDbContext db,
            ITenantContext t,
            string? dealerCode,
            string? isDangSuaChua,
            string? isChoGiaoXe,
            string? isTamDung,
            string? dateCurrent,
            bool? allDates,
            int? page,
            int? pageSize) =>
        {
            var dl = (dealerCode ?? "").Trim();
            var paramFlags = await LoadStatusDisplayParamsAsync(db, t.OrgId, dl);

            var flagDangSua = string.IsNullOrWhiteSpace(isDangSuaChua) ? paramFlags.FlagDangSua : NormalizeFlag(isDangSuaChua);
            var flagChoGiao = string.IsNullOrWhiteSpace(isChoGiaoXe) ? paramFlags.FlagChoGiaoXe : NormalizeFlag(isChoGiaoXe);
            var flagTamDung = string.IsNullOrWhiteSpace(isTamDung) ? paramFlags.FlagTamDung : NormalizeFlag(isTamDung);

            if (!string.IsNullOrWhiteSpace(dateCurrent) && !TryParseDate(dateCurrent, out _))
            {
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_RO_GetStatusList_ForStatusRealTime",
                    message = "Ngày hiển thị không hợp lệ."
                });
            }

            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 20, 1, 500);

            var data = await QueryRealTimeServiceStatusAsync(
                db, t.OrgId, dl, flagDangSua, flagChoGiao, flagTamDung,
                dateCurrent, allDates ?? true, pg, ps);

            return Results.Ok(new
            {
                serverTime = DateTime.Now.ToString("HH:mm:ss"),
                defaultFlags = paramFlags,
                activeFlags = new { isDangSuaChua = flagDangSua, isChoGiaoXe = flagChoGiao, isTamDung = flagTamDung },
                page = pg,
                pageSize = ps,
                total = data.Total,
                totalPages = Math.Max(1, (int)Math.Ceiling(data.Total / (double)ps)),
                items = data.Items
            });
        });

        // =========================================================================
        // MÀN 3: FrmStatusServiceAdmin.cs — Quản trị bảng hiển thị trạng thái dịch vụ
        // =========================================================================
        g.MapGet("/status-service/admin", async (
            AppDbContext db,
            ITenantContext t,
            string? dealerCode,
            string? dateCurrent,
            bool? allDates,
            int? page,
            int? pageSize) =>
        {
            var dl = (dealerCode ?? "").Trim();
            var paramFlags = await LoadStatusDisplayParamsAsync(db, t.OrgId, dl);
            var pg = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 20, 1, 500);

            var data = await QueryRealTimeServiceStatusAsync(
                db, t.OrgId, dl, paramFlags.FlagDangSua, paramFlags.FlagChoGiaoXe, paramFlags.FlagTamDung,
                dateCurrent, allDates ?? true, pg, ps);

            return Results.Ok(new
            {
                serverTime = DateTime.Now.ToString("HH:mm:ss"),
                paramsConfig = paramFlags,
                page = pg,
                pageSize = ps,
                total = data.Total,
                totalPages = Math.Max(1, (int)Math.Ceiling(data.Total / (double)ps)),
                items = data.Items
            });
        });

        g.MapPut("/status-service/admin/params", async (
            ModStatusServiceParamsDto dto,
            AppDbContext db,
            ITenantContext t,
            ClaimsPrincipal user) =>
        {
            var actor = GetActor(user);
            var dealerCode = (dto.DealerCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(dealerCode))
            {
                dealerCode = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => d.DealerCode).FirstOrDefaultAsync() ?? "HTC01";
            }

            // Kiểm tra giá trị cờ hợp lệ ('0' hoặc '1') nếu có truyền
            foreach (var (name, val) in new[]
            {
                ("FlagDangSua", dto.FlagDangSua),
                ("FlagChoGiaoXe", dto.FlagChoGiaoXe),
                ("FlagTamDung", dto.FlagTamDung)
            })
            {
                if (val is not null && val.Trim() != "0" && val.Trim() != "1")
                {
                    return Results.BadRequest(new
                    {
                        error = "ErrCarSv.Mst_Param_Save",
                        message = $"Giá trị tham số '{name}' chỉ nhận '0' hoặc '1'."
                    });
                }
            }

            if (dto.RefreshIntervalSec is not null && (!int.TryParse(dto.RefreshIntervalSec.Trim(), out var sec) || sec < 5 || sec > 3600))
            {
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Mst_Param_Save",
                    message = "Chu kỳ làm mới màn hình (giây) phải trong khoảng [5..3600]."
                });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                async Task UpsertParamAsync(string code, string? newValue, string desc)
                {
                    if (newValue is null) return; // partial update anti-wipe: không ghi đè khi không gửi
                    var existing = await db.MstParams.FirstOrDefaultAsync(x =>
                        x.OrgId == t.OrgId
                        && x.ParamType == "Optional"
                        && x.ParamCode.ToUpper() == code.ToUpper()
                        && x.DealerCode.ToUpper() == dealerCode.ToUpper())
                        ?? await db.MstParams.FirstOrDefaultAsync(x =>
                        x.OrgId == t.OrgId
                        && x.ParamType == "Optional"
                        && x.ParamCode.ToUpper() == code.ToUpper()
                        && x.DealerCode == "");

                    if (existing is null)
                    {
                        db.MstParams.Add(new MstParam
                        {
                            OrgId = t.OrgId,
                            DealerCode = dealerCode,
                            ParamCode = code,
                            ParamType = "Optional",
                            ParamValue = newValue.Trim(),
                            Description = desc,
                            LogLUDateTime = DateTime.Now,
                            LogLUBy = actor
                        });
                    }
                    else
                    {
                        existing.ParamValue = newValue.Trim();
                        existing.LogLUDateTime = DateTime.Now;
                        existing.LogLUBy = actor;
                    }
                }

                await UpsertParamAsync("FlagDangSua", dto.FlagDangSua, "Hiển thị nhóm Đang sửa chữa");
                await UpsertParamAsync("FlagChoGiaoXe", dto.FlagChoGiaoXe, "Hiển thị nhóm Chờ giao xe");
                await UpsertParamAsync("FlagTamDung", dto.FlagTamDung, "Hiển thị nhóm Tạm dừng");
                await UpsertParamAsync("RefreshIntervalSec", dto.RefreshIntervalSec, "Chu kỳ tự động làm mới (giây)");
                await UpsertParamAsync("AdsBannerUrl", dto.AdsBannerUrl, "Đường dẫn ảnh quảng cáo màn hình chờ");

                await db.SaveChangesAsync();
                await tx.CommitAsync();

                var updated = await LoadStatusDisplayParamsAsync(db, t.OrgId, dealerCode);
                return Results.Ok(new { saved = true, dealerCode, paramsConfig = updated });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Mst_Param_Update",
                    message = "Không thể lưu cấu hình tham số bảng trạng thái."
                });
            }
        });

        // =========================================================================
        // MÀN 4: FrmROSearchInfo.cs — Tra cứu thông tin lệnh sửa chữa RO mở rộng
        // =========================================================================
        g.MapGet("/ro-search-info", async (
            AppDbContext db,
            ITenantContext t,
            string? dealerCode,
            string? fromDate,
            string? toDate,
            string? statuses,
            string? plateNo,
            string? frameNo,
            string? cusName,
            bool? isHistory) =>
        {
            var hasFrom = TryParseDate(fromDate, out var dtFrom);
            var hasTo = TryParseDate(toDate, out var dtTo);
            if (!string.IsNullOrWhiteSpace(fromDate) && !hasFrom)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_GetStatusList02", message = "Ngày bắt đầu không hợp lệ." });
            if (!string.IsNullOrWhiteSpace(toDate) && !hasTo)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_GetStatusList02", message = "Ngày kết thúc không hợp lệ." });
            if (hasFrom && hasTo && dtFrom.Date > dtTo.Date)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_GetStatusList02", message = "Từ ngày phải nhỏ hơn hoặc bằng Đến ngày." });

            var items = await QueryRoStatus02Async(db, t.OrgId, dealerCode, hasFrom ? dtFrom : null, hasTo ? dtTo : null,
                null, null, statuses, plateNo, frameNo, cusName, isHistory ?? false);

            return Results.Ok(new { total = items.Count, items });
        });

        g.MapGet("/ro-search-info/{roId:long}", async (long roId, AppDbContext db, ITenantContext t) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id == roId);
            if (ro is null)
            {
                return Results.NotFound(new
                {
                    error = "ErrCarSv.Ser_RO_Get",
                    message = $"Không tìm thấy lệnh sửa chữa Id={roId}."
                });
            }

            var services = await db.RoServiceItems
                .Where(s => s.OrgId == t.OrgId && s.RoId == ro.Id)
                .OrderBy(s => s.Id)
                .AsNoTracking().ToListAsync();

            var parts = await db.RoPartItems
                .Where(p => p.OrgId == t.OrgId && p.RoId == ro.Id)
                .OrderBy(p => p.Id)
                .AsNoTracking().ToListAsync();

            // Tính tổng trên bộ nhớ (không dùng SumAsync decimal)
            var totalService = services.Sum(s => Math.Round(s.Factor * s.Price * (1m + s.Vat / 100m), 2, MidpointRounding.AwayFromZero));
            var totalPart = parts.Sum(p => Math.Round(p.NeedQty * p.Factor * p.UnitPrice * (1m + p.Vat / 100m), 2, MidpointRounding.AwayFromZero));

            return Results.Ok(new
            {
                roId = ro.Id,
                roNo = ro.RONo,
                roroNo = "BG-" + ro.RONo,
                dealerCode = ro.DealerCode ?? "",
                plateNo = ro.LicensePlate,
                frameNo = ro.Vin ?? "",
                cusName = ro.CusName ?? "",
                cusAddress = ro.CusAddress ?? "",
                cusMobile = ro.CusMobile ?? ro.CusTel ?? "",
                km = ro.Km ?? "",
                status = ro.Status,
                statusName = ServiceModuleConst.GetRoStageName(ro.Status),
                checkInDate = (ro.CheckInDate ?? ro.CreatedAt).ToString("yyyy-MM-dd HH:mm"),
                planedDeliveryDate = ro.PlanedDeliveryDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                paidCreatedDate = ro.PaidCreatedDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                actualDeliveryDate = ro.ActualDeliveryDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                cusRequest = ro.CusRequest ?? "",
                creator = ro.Creator ?? ro.CreatedBy ?? "",
                totalService,
                totalPart,
                grandTotal = totalService + totalPart,
                serviceItems = services.Select(s => new
                {
                    s.Id,
                    s.SerCode,
                    s.SerName,
                    s.ROType,
                    s.Factor,
                    s.Price,
                    s.Vat,
                    s.Engineer,
                    amount = Math.Round(s.Factor * s.Price * (1m + s.Vat / 100m), 2, MidpointRounding.AwayFromZero)
                }),
                partItems = parts.Select(p => new
                {
                    p.Id,
                    p.PartCode,
                    p.PartName,
                    p.Unit,
                    p.NeedQty,
                    p.Factor,
                    p.UnitPrice,
                    p.Vat,
                    amount = Math.Round(p.NeedQty * p.Factor * p.UnitPrice * (1m + p.Vat / 100m), 2, MidpointRounding.AwayFromZero)
                })
            });
        });

        g.MapGet("/ro-search-info/export", async (
            AppDbContext db,
            ITenantContext t,
            string? dealerCode,
            string? fromDate,
            string? toDate,
            string? statuses,
            string? plateNo,
            string? frameNo,
            string? cusName,
            bool? isHistory) =>
        {
            var hasFrom = TryParseDate(fromDate, out var dtFrom);
            var hasTo = TryParseDate(toDate, out var dtTo);
            if (!string.IsNullOrWhiteSpace(fromDate) && !hasFrom)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_GetStatusList02", message = "Ngày bắt đầu không hợp lệ." });
            if (!string.IsNullOrWhiteSpace(toDate) && !hasTo)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_GetStatusList02", message = "Ngày kết thúc không hợp lệ." });
            if (hasFrom && hasTo && dtFrom.Date > dtTo.Date)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_GetStatusList02", message = "Từ ngày phải nhỏ hơn hoặc bằng Đến ngày." });

            var items = await QueryRoStatus02Async(
                db, t.OrgId, dealerCode,
                hasFrom ? dtFrom : null,
                hasTo ? dtTo : null,
                null, null, statuses, plateNo, frameNo, cusName, isHistory ?? false, isExport: true);

            var sb = new StringBuilder();
            sb.AppendLine("STT,Biển số,Số khung VIN,Số BG/RO,Khách hàng,Model/Nhãn hiệu,Màu,Người tạo,Ngày vào xưởng,Dự kiến giao,Thanh toán xong,Trạng thái,Yêu cầu KH");
            for (var i = 0; i < items.Count; i++)
            {
                var x = items[i];
                sb.AppendLine(string.Join(",",
                    i + 1,
                    CsvCell(x.PlateNo),
                    CsvCell(x.FrameNo),
                    CsvCell(x.RoroNo),
                    CsvCell(x.CusName),
                    CsvCell(x.TrademarkNameModel),
                    CsvCell(x.ColorCode),
                    CsvCell(x.Creator),
                    CsvCell(x.CheckInDate),
                    CsvCell(x.PlanedDeliveryDate),
                    CsvCell(x.PaidCreatedDate),
                    CsvCell(x.StatusName),
                    CsvCell(x.CusRequest)));
            }
            return CsvUtf8("Ser_ROSearchInfo.csv", sb.ToString());
        });

        // =========================================================================
        // MÀN 5: FrmStockOutOrder_SerROSearch.cs — Tìm RO tạo lệnh xuất kho PT
        // =========================================================================
        g.MapGet("/stock-out-order/ro-search", async (
            AppDbContext db,
            ITenantContext t,
            string? dealerCode,
            string? dateFrom,
            string? dateTo,
            string? plateNo,
            string? roNo,
            string? cusName) =>
        {
            var hasFrom = TryParseDate(dateFrom, out var dtFrom);
            var hasTo = TryParseDate(dateTo, out var dtTo);
            if (!string.IsNullOrWhiteSpace(dateFrom) && !hasFrom)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_GetForStockOutOrder", message = "Từ ngày không hợp lệ." });
            if (!string.IsNullOrWhiteSpace(dateTo) && !hasTo)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_GetForStockOutOrder", message = "Đến ngày không hợp lệ." });
            if (hasFrom && hasTo && dtFrom.Date > dtTo.Date)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_GetForStockOutOrder", message = "Từ ngày phải nhỏ hơn hoặc bằng Đến ngày." });

            // Nguồn BizCarSv.Service.RO.cs:7291 — loại trừ trạng thái ('CRE','W4P','REJ','NORE')
            var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CRE", "W4P", "REJ", "NORE" };
            var q = db.RepairOrders.Where(r => r.OrgId == t.OrgId && !excluded.Contains(r.Status));

            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(r => r.DealerCode != null && r.DealerCode.ToUpper() == dl);
            }
            if (!string.IsNullOrWhiteSpace(roNo))
            {
                // FrmStockOutOrder_SerROSearch.cs:81 — strip "BG-"
                var cleanRo = roNo.Trim().Replace("BG-", "", StringComparison.OrdinalIgnoreCase).ToUpperInvariant();
                q = q.Where(r => r.RONo.ToUpper().Contains(cleanRo));
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var pl = plateNo.Trim().ToUpperInvariant();
                q = q.Where(r => r.LicensePlate.ToUpper().Contains(pl));
            }
            if (!string.IsNullOrWhiteSpace(cusName))
            {
                var cn = cusName.Trim().ToUpperInvariant();
                q = q.Where(r => r.CusName != null && r.CusName.ToUpper().Contains(cn));
            }
            if (hasFrom)
            {
                var d0 = dtFrom.Date;
                q = q.Where(r => (r.CheckInDate ?? r.CreatedAt) >= d0);
            }
            if (hasTo)
            {
                var d1 = dtTo.Date.AddDays(1);
                q = q.Where(r => (r.CheckInDate ?? r.CreatedAt) < d1);
            }

            // Lọc trước .Take(500)
            var ros = await q
                .OrderByDescending(r => r.CheckInDate ?? r.CreatedAt)
                .Take(500)
                .AsNoTracking().ToListAsync();

            var roIds = ros.Select(r => r.Id).ToList();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var partCounts = await db.RoPartItems
                .Where(p => p.OrgId == t.OrgId && roIds.Contains(p.RoId))
                .GroupBy(p => p.RoId)
                .Select(g2 => new { g2.Key, Count = g2.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count);

            var items = ros.Select(r =>
            {
                var mdl = models.FirstOrDefault(m =>
                    (!string.IsNullOrWhiteSpace(r.ModelID) && (string.Equals(m.ModelID, r.ModelID, StringComparison.OrdinalIgnoreCase) || string.Equals(m.ModelCode, r.ModelID, StringComparison.OrdinalIgnoreCase))));
                return new
                {
                    roId = r.Id,
                    roNo = r.RONo,
                    dealerCode = r.DealerCode ?? "",
                    cusID = r.CusID ?? "",
                    cusName = r.CusName ?? "",
                    cusAddress = r.CusAddress ?? "",
                    modelID = r.ModelID ?? "",
                    modelCode = mdl?.ModelCode ?? r.ModelID ?? "",
                    creator = r.Creator ?? r.CreatedBy ?? "",
                    checkInDate = (r.CheckInDate ?? r.CreatedAt).ToString("yyyy-MM-dd HH:mm"),
                    frameNo = r.Vin ?? "",
                    plateNo = r.LicensePlate,
                    createdDate = (r.CreatedDate ?? r.CreatedAt).ToString("yyyy-MM-dd HH:mm"),
                    status = r.Status,
                    statusName = ServiceModuleConst.GetRoStageName(r.Status),
                    partLineCount = partCounts.GetValueOrDefault(r.Id, 0)
                };
            }).ToList();

            return Results.Ok(new { total = items.Count, items });
        });

        g.MapGet("/stock-out-order/ro-search/{roId:long}/parts", async (long roId, AppDbContext db, ITenantContext t) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id == roId);
            if (ro is null)
                return Results.NotFound(new { error = "ErrCarSv.Ser_RO_Get", message = $"Không tìm thấy RO Id={roId}." });

            var parts = await db.RoPartItems
                .Where(p => p.OrgId == t.OrgId && p.RoId == ro.Id)
                .OrderBy(p => p.Id)
                .Select(p => new
                {
                    p.Id,
                    p.PartCode,
                    p.PartName,
                    p.Unit,
                    p.NeedQty,
                    p.Factor,
                    p.UnitPrice,
                    p.Vat,
                    amount = Math.Round(p.NeedQty * p.Factor * p.UnitPrice * (1m + p.Vat / 100m), 2, MidpointRounding.AwayFromZero)
                })
                .AsNoTracking().ToListAsync();

            return Results.Ok(new { roId = ro.Id, roNo = ro.RONo, plateNo = ro.LicensePlate, cusName = ro.CusName ?? "", parts });
        });

        // =========================================================================
        // MÀN 6: FrmSupport_Ser_App.cs — Hỗ trợ tra cứu & xử lý lịch hẹn
        // =========================================================================
        g.MapGet("/support-appointments", async (
            AppDbContext db,
            ITenantContext t,
            string? appId,
            string? appNo,
            string? appDateFrom,
            string? appDateTo,
            string? createdDateFrom,
            string? createdDateTo,
            string? statuses,
            string? dealerCode,
            string? creator,
            string? plateNo,
            string? cusName,
            bool? queryFullHistory) =>
        {
            var hasAppFrom = TryParseDate(appDateFrom, out var dtAppFrom);
            var hasAppTo = TryParseDate(appDateTo, out var dtAppTo);
            var hasCreFrom = TryParseDate(createdDateFrom, out var dtCreFrom);
            var hasCreTo = TryParseDate(createdDateTo, out var dtCreTo);

            if ((hasAppFrom && hasAppTo && dtAppFrom.Date > dtAppTo.Date)
                || (hasCreFrom && hasCreTo && dtCreFrom.Date > dtCreTo.Date))
            {
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.idocNet_Support_Ser_App_Get",
                    message = "Khoảng ngày lọc lịch hẹn không hợp lệ (Từ ngày > Đến ngày)."
                });
            }

            var items = await QuerySupportAppointmentsAsync(
                db, t.OrgId, appId, appNo,
                hasAppFrom ? dtAppFrom : null, hasAppTo ? dtAppTo : null,
                hasCreFrom ? dtCreFrom : null, hasCreTo ? dtCreTo : null,
                statuses, dealerCode, creator, plateNo, cusName, queryFullHistory);

            return Results.Ok(new { total = items.Count, queryFullHistory = queryFullHistory == true, items });
        });

        g.MapPost("/support-appointments/bulk-update-status", async (
            ModSupportAppBulkStatusDto dto,
            AppDbContext db,
            ITenantContext t,
            ClaimsPrincipal user) =>
        {
            if (dto.AppIds is null || dto.AppIds.Count == 0)
            {
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_App_UpdateStatus",
                    message = "Vui lòng chọn ít nhất một lịch hẹn."
                });
            }

            var nextStatus = (dto.AppStatus ?? "").Trim();
            if (!ServiceModuleConst.AppStatusNames.ContainsKey(nextStatus))
            {
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_App_UpdateStatus",
                    message = $"Trạng thái lịch hẹn '{nextStatus}' không hợp lệ (chỉ nhận 1..5)."
                });
            }

            var actor = GetActor(user);
            var ids = dto.AppIds.Distinct().ToList();

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var rows = await db.ServiceAppointments
                    .Where(a => a.OrgId == t.OrgId && ids.Contains(a.Id))
                    .ToListAsync();

                if (rows.Count == 0)
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.NotFound(new
                    {
                        error = "ErrCarSv.Ser_App_UpdateStatus",
                        message = "Không tìm thấy lịch hẹn phù hợp."
                    });
                }

                // Guard: lịch hẹn đã Tiếp nhận ('3') không thể chuyển sang Hủy ('4')
                if (nextStatus == "4" && rows.Any(r => string.Equals(r.AppStatus, "3", StringComparison.OrdinalIgnoreCase)))
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.BadRequest(new
                    {
                        error = "ErrCarSv.Ser_App_UpdateStatus_StatusReceptionNotCancel",
                        message = "Lịch hẹn đã ở trạng thái Tiếp nhận, không được phép Hủy."
                    });
                }

                var now = DateTime.Now;
                foreach (var r in rows)
                {
                    r.AppStatus = nextStatus;
                    if (!string.IsNullOrWhiteSpace(dto.Note))
                    {
                        r.Note = dto.Note.Trim();
                    }
                    if (nextStatus == "5")
                    {
                        r.FirstContactDateTime ??= now;
                        r.LastContactDateTime = now;
                    }
                    r.LogLUDateTime = now;
                    r.LogLUBy = actor;
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();

                return Results.Ok(new
                {
                    updatedCount = rows.Count,
                    appStatus = nextStatus,
                    statusName = ServiceModuleConst.GetAppStatusName(nextStatus),
                    appIds = rows.Select(r => r.Id).ToList()
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_App_UpdateStatus",
                    message = "Không thể cập nhật trạng thái lịch hẹn."
                });
            }
        });

        g.MapGet("/support-appointments/export", async (
            AppDbContext db,
            ITenantContext t,
            string? appId,
            string? appNo,
            string? appDateFrom,
            string? appDateTo,
            string? createdDateFrom,
            string? createdDateTo,
            string? statuses,
            string? dealerCode,
            string? creator,
            string? plateNo,
            string? cusName,
            bool? queryFullHistory) =>
        {
            var hasAppFrom = TryParseDate(appDateFrom, out var dtAppFrom);
            var hasAppTo = TryParseDate(appDateTo, out var dtAppTo);
            var hasCreFrom = TryParseDate(createdDateFrom, out var dtCreFrom);
            var hasCreTo = TryParseDate(createdDateTo, out var dtCreTo);
            if ((hasAppFrom && hasAppTo && dtAppFrom.Date > dtAppTo.Date)
                || (hasCreFrom && hasCreTo && dtCreFrom.Date > dtCreTo.Date))
            {
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.idocNet_Support_Ser_App_Get",
                    message = "Khoảng ngày lọc lịch hẹn không hợp lệ (Từ ngày > Đến ngày)."
                });
            }

            var items = await QuerySupportAppointmentsAsync(
                db, t.OrgId, appId, appNo,
                hasAppFrom ? dtAppFrom : null,
                hasAppTo ? dtAppTo : null,
                hasCreFrom ? dtCreFrom : null,
                hasCreTo ? dtCreTo : null,
                statuses, dealerCode, creator, plateNo, cusName, queryFullHistory, isExport: true);

            var sb = new StringBuilder();
            sb.AppendLine("STT,AppID,Số lịch hẹn,Đại lý,Biển số,Số khung VIN,Khách hàng,Điện thoại,Model,Ngày hẹn,Giờ hẹn,Trạng thái,CVDV,Người tạo,Ngày tạo,Phiếu tiếp nhận,Nguồn,Liên hệ đầu,Liên hệ cuối,Ghi chú");
            for (var i = 0; i < items.Count; i++)
            {
                var x = items[i];
                sb.AppendLine(string.Join(",",
                    i + 1,
                    x.AppId,
                    CsvCell(x.AppNo),
                    CsvCell(x.DealerCode),
                    CsvCell(x.PlateNo),
                    CsvCell(x.FrameNo),
                    CsvCell(x.CusName),
                    CsvCell(x.CusTel),
                    CsvCell(x.ModelName),
                    CsvCell(x.AppDate),
                    CsvCell(x.AppTime),
                    CsvCell(x.StatusName),
                    CsvCell(x.CvdvCode),
                    CsvCell(x.Creator),
                    CsvCell(x.CreatedDate),
                    CsvCell(x.ReceptionFNo),
                    CsvCell(x.Source),
                    CsvCell(x.FirstContactDateTime),
                    CsvCell(x.LastContactDateTime),
                    CsvCell(x.Note)));
            }
            return CsvUtf8("Ser_SupportApp.csv", sb.ToString());
        });

        // =========================================================================
        // MÀN 7: FrmPartSearchInfo_HTC.cs — Tra cứu RO/Phụ tùng cấp HTC đa đại lý
        // =========================================================================
        g.MapGet("/part-search-info-htc", async (
            AppDbContext db,
            ITenantContext t,
            string? dealerCode,
            string? checkInDateFrom,
            string? checkInDateTo,
            string? deliveryDateFrom,
            string? deliveryDateTo,
            string? statuses,
            string? plateNo,
            string? frameNo,
            bool? isHistory) =>
        {
            var hasInFrom = TryParseDate(checkInDateFrom, out var dtInFrom);
            var hasInTo = TryParseDate(checkInDateTo, out var dtInTo);
            var hasOutFrom = TryParseDate(deliveryDateFrom, out var dtOutFrom);
            var hasOutTo = TryParseDate(deliveryDateTo, out var dtOutTo);

            if ((hasInFrom && hasInTo && dtInFrom.Date > dtInTo.Date)
                || (hasOutFrom && hasOutTo && dtOutFrom.Date > dtOutTo.Date))
            {
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_RO_GetStatusList02_ForHTC_FromiCIC",
                    message = "Khoảng ngày kiểm tra hoặc ngày giao xe không hợp lệ (Từ ngày > Đến ngày)."
                });
            }

            var items = await QueryRoStatus02Async(
                db, t.OrgId, dealerCode,
                hasInFrom ? dtInFrom : null, hasInTo ? dtInTo : null,
                hasOutFrom ? dtOutFrom : null, hasOutTo ? dtOutTo : null,
                statuses, plateNo, frameNo, null, isHistory ?? false);

            return Results.Ok(new { total = items.Count, items });
        });

        g.MapGet("/part-search-info-htc/export", async (
            AppDbContext db,
            ITenantContext t,
            string? dealerCode,
            string? checkInDateFrom,
            string? checkInDateTo,
            string? deliveryDateFrom,
            string? deliveryDateTo,
            string? statuses,
            string? plateNo,
            string? frameNo,
            bool? isHistory) =>
        {
            var hasInFrom = TryParseDate(checkInDateFrom, out var dtInFrom);
            var hasInTo = TryParseDate(checkInDateTo, out var dtInTo);
            var hasOutFrom = TryParseDate(deliveryDateFrom, out var dtOutFrom);
            var hasOutTo = TryParseDate(deliveryDateTo, out var dtOutTo);
            if ((hasInFrom && hasInTo && dtInFrom.Date > dtInTo.Date)
                || (hasOutFrom && hasOutTo && dtOutFrom.Date > dtOutTo.Date))
            {
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_RO_GetStatusList02_ForHTC_FromiCIC",
                    message = "Khoảng ngày kiểm tra hoặc ngày giao xe không hợp lệ (Từ ngày > Đến ngày)."
                });
            }

            var items = await QueryRoStatus02Async(
                db, t.OrgId, dealerCode,
                hasInFrom ? dtInFrom : null,
                hasInTo ? dtInTo : null,
                hasOutFrom ? dtOutFrom : null,
                hasOutTo ? dtOutTo : null,
                statuses, plateNo, frameNo, null, isHistory ?? false, isExport: true);

            var sb = new StringBuilder();
            sb.AppendLine("STT,Đại lý,Biển số,Số khung VIN,Số BG/RO,Khách hàng,Màu,Model/Nhãn hiệu,Người tạo,Ngày vào xưởng,Dự kiến giao,Thanh toán xong,Giao xe thực tế,Trạng thái,Yêu cầu KH");
            for (var i = 0; i < items.Count; i++)
            {
                var x = items[i];
                sb.AppendLine(string.Join(",",
                    i + 1,
                    CsvCell(x.DealerCode),
                    CsvCell(x.PlateNo),
                    CsvCell(x.FrameNo),
                    CsvCell(x.RoroNo),
                    CsvCell(x.CusName),
                    CsvCell(x.ColorCode),
                    CsvCell(x.TrademarkNameModel),
                    CsvCell(x.Creator),
                    CsvCell(x.CheckInDate),
                    CsvCell(x.PlanedDeliveryDate),
                    CsvCell(x.PaidCreatedDate),
                    CsvCell(x.ActualDeliveryDate),
                    CsvCell(x.StatusName),
                    CsvCell(x.CusRequest)));
            }
            return CsvUtf8("Ser_PartSearchInfo_HTC.csv", sb.ToString());
        });

        // =========================================================================
        // MÀN 8: FrmRpt_InventoryBalance_StationInvQtyMin.cs — Tồn kho chạm tối thiểu
        // =========================================================================
        g.MapGet("/rpt-inventory-min", async (AppDbContext db, ITenantContext t, string? dealerCode, string? bomCode) =>
        {
            var bc = (bomCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(bc))
            {
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Rpt_InventoryBalance_StationInvQtyMin",
                    message = "Chưa chọn mã BOM!"
                });
            }

            var bom = await db.Boms.FirstOrDefaultAsync(b => b.OrgId == t.OrgId && b.BomCode.ToUpper() == bc.ToUpper());
            if (bom is null)
            {
                return Results.NotFound(new
                {
                    error = "ErrCarSv.Rpt_InventoryBalance_StationInvQtyMin",
                    message = $"Không tìm thấy mã BOM '{bc}'."
                });
            }

            var data = await QueryInventoryMinByBomAsync(db, t.OrgId, dealerCode, bom);
            return Results.Ok(new { bomCode = bom.BomCode, bomDesc = bom.BOMDesc ?? bom.ModelCode, total = data.Count, items = data });
        });

        g.MapGet("/rpt-inventory-min/export", async (AppDbContext db, ITenantContext t, string? dealerCode, string? bomCode) =>
        {
            var bc = (bomCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(bc))
            {
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Rpt_InventoryBalance_StationInvQtyMin",
                    message = "Chưa chọn mã BOM!"
                });
            }

            var bom = await db.Boms.FirstOrDefaultAsync(b => b.OrgId == t.OrgId && b.BomCode.ToUpper() == bc.ToUpper());
            if (bom is null)
            {
                return Results.NotFound(new
                {
                    error = "ErrCarSv.Rpt_InventoryBalance_StationInvQtyMin",
                    message = $"Không tìm thấy mã BOM '{bc}'."
                });
            }

            var data = await QueryInventoryMinByBomAsync(db, t.OrgId, dealerCode, bom, isExport: true);
            var sb = new StringBuilder();
            sb.AppendLine("STT,Mã đại lý,Tên đại lý,Mã phụ tùng,Tên phụ tùng,ĐVT,Tồn kho hiện tại,Định mức tối thiểu,Thiếu hụt,Cảnh báo");
            for (var i = 0; i < data.Count; i++)
            {
                var x = data[i];
                sb.AppendLine(string.Join(",",
                    i + 1,
                    CsvCell(x.DealerCode),
                    CsvCell(x.DealerName),
                    CsvCell(x.PartCode),
                    CsvCell(x.PartName),
                    CsvCell(x.Unit),
                    x.TotalInStockQuantity.ToString("0.##", CultureInfo.InvariantCulture),
                    x.QtyMin.ToString("0.##", CultureInfo.InvariantCulture),
                    x.ShortageQty.ToString("0.##", CultureInfo.InvariantCulture),
                    CsvCell(x.IsBelowMin ? "Chạm tồn tối thiểu" : "Đạt định mức")));
            }
            return CsvUtf8($"Bao_cao_ton_toi_thieu_{bom.BomCode}.csv", sb.ToString());
        });

        // =========================================================================
        // MÀN 9: FrmReport_KPI.cs — Báo cáo KPI dịch vụ đại lý (Rpt_KPI)
        // =========================================================================
        g.MapGet("/report-kpi", async (
            AppDbContext db,
            ITenantContext t,
            string? dealerCode,
            string? rptYear,
            string? rptMonth,
            string? status) =>
        {
            var q = db.RptKpiLegacies.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.DealerCode != null && x.DealerCode.ToUpper() == dl);
            }
            if (!string.IsNullOrWhiteSpace(rptYear))
            {
                var yr = rptYear.Trim();
                q = q.Where(x => x.RptYear == yr);
            }
            if (!string.IsNullOrWhiteSpace(rptMonth))
            {
                var mo = NormalizeMonth(rptMonth);
                q = q.Where(x => x.RptMonth == mo);
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim();
                q = q.Where(x => x.Status == st);
            }

            // Lọc trước .Take(500)
            var list = await q
                .OrderByDescending(x => x.RptYear)
                .ThenByDescending(x => x.RptMonth)
                .ThenByDescending(x => x.Id)
                .Take(500)
                .AsNoTracking().ToListAsync();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var items = list.Select(k => ProjectRptKpi(k, dealers)).ToList();

            return Results.Ok(new { total = items.Count, items });
        });

        g.MapGet("/report-kpi/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var k = await db.RptKpiLegacies.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (k is null)
                return Results.NotFound(new { error = "ErrCarSv.Ser_RptKPI_NotFound", message = $"Không tìm thấy báo cáo KPI Id={id}." });

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            return Results.Ok(ProjectRptKpi(k, dealers));
        });

        g.MapPost("/report-kpi/save", async (ModRptKpiSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
            await SaveRptKpiCoreAsync(dto, db, t, user, requireHtcDealer: false));

        g.MapGet("/report-kpi/export", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? rptYear, string? rptMonth, string? status) =>
        {
            var q = db.RptKpiLegacies.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.DealerCode != null && x.DealerCode.ToUpper() == dl);
            }
            if (!string.IsNullOrWhiteSpace(rptYear)) { var yr = rptYear.Trim(); q = q.Where(x => x.RptYear == yr); }
            if (!string.IsNullOrWhiteSpace(rptMonth)) { var mo = NormalizeMonth(rptMonth); q = q.Where(x => x.RptMonth == mo); }
            if (!string.IsNullOrWhiteSpace(status)) { var st = status.Trim(); q = q.Where(x => x.Status == st); }

            var list = await q.OrderByDescending(x => x.RptYear).ThenByDescending(x => x.RptMonth).ThenByDescending(x => x.Id).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var sb = new StringBuilder();
            sb.AppendLine("STT,AutoID,Dai ly,Ten dai ly,Nam,Thang,Nguoi lap,Ngay tao,Tong NS,Tong khoang,Luot GJ,Luot BP,DT Cong GJ,DT Cong BP,DT PT RO,DT PT SO,DT Dau nhot,Gio GJ,Gio BP");
            for (var i = 0; i < list.Count; i++)
            {
                var k = list[i];
                var dl = dealers.FirstOrDefault(d => string.Equals(d.DealerCode, k.DealerCode, StringComparison.OrdinalIgnoreCase));
                var emp = (k.AdvisoryNumber ?? 0m) + (k.EnginerNumber ?? 0m) + (k.EnginerBP ?? 0m) + (k.StaffOrther ?? 0m);
                var cav = (k.CavityRONumber ?? 0m) + (k.CavityBPNumber ?? 0m) + (k.CavityParkingNumber ?? 0m);
                var gj = (k.CountPaymentGJ ?? 0m) + (k.CountWarrantyGJ ?? 0m) + (k.CountLocalGJ ?? 0m);
                var bp = (k.CountPaymentBP ?? 0m) + (k.CountWarrantyBP ?? 0m) + (k.CountLocalBP ?? 0m) + (k.CountInsurancePaymentBP ?? 0m);
                sb.AppendLine(string.Join(",",
                    i + 1,
                    CsvCell(k.AutoID ?? k.Id.ToString(CultureInfo.InvariantCulture)),
                    CsvCell(k.DealerCode),
                    CsvCell(dl?.DealerName ?? k.DealerCode),
                    CsvCell(k.RptYear),
                    CsvCell(k.RptMonth),
                    CsvCell(k.RptBy),
                    CsvCell(k.CreatedDate?.ToString("yyyy-MM-dd HH:mm") ?? ""),
                    emp.ToString("0.##", CultureInfo.InvariantCulture),
                    cav.ToString("0.##", CultureInfo.InvariantCulture),
                    gj.ToString("0.##", CultureInfo.InvariantCulture),
                    bp.ToString("0.##", CultureInfo.InvariantCulture),
                    (k.AmountServiceGJ ?? 0m).ToString("0.##", CultureInfo.InvariantCulture),
                    (k.AmountServiceBP ?? 0m).ToString("0.##", CultureInfo.InvariantCulture),
                    (k.AmountPartRO ?? 0m).ToString("0.##", CultureInfo.InvariantCulture),
                    (k.AmountPartSO ?? 0m).ToString("0.##", CultureInfo.InvariantCulture),
                    (k.AmountOill ?? 0m).ToString("0.##", CultureInfo.InvariantCulture),
                    (k.HourGJ ?? 0m).ToString("0.##", CultureInfo.InvariantCulture),
                    (k.HourBP ?? 0m).ToString("0.##", CultureInfo.InvariantCulture)));
            }
            return CsvUtf8("Rpt_KPI.csv", sb.ToString());
        });

        // =========================================================================
        // MÀN 10: FrmReport_KPI_RealHTC.cs — Báo cáo KPI thực tế cấp HTC
        // =========================================================================
        g.MapGet("/report-kpi-real-htc", async (
            AppDbContext db,
            ITenantContext t,
            string? dealerCode,
            string? rptYear,
            string? rptMonth) =>
        {
            var allDealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var htcCodes = allDealers
                .Where(d => !string.Equals(d.DealerCode, "HTC", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(d.DealerCode, "FL001", StringComparison.OrdinalIgnoreCase)
                    && (d.FlagDealerHTC == "1" || allDealers.All(x => string.IsNullOrWhiteSpace(x.FlagDealerHTC))))
                .Select(d => d.DealerCode.ToUpperInvariant())
                .ToHashSet();

            var q = db.RptKpiLegacies.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.DealerCode != null && x.DealerCode.ToUpper() == dl);
            }
            if (!string.IsNullOrWhiteSpace(rptYear))
            {
                var yr = rptYear.Trim();
                q = q.Where(x => x.RptYear == yr);
            }
            if (!string.IsNullOrWhiteSpace(rptMonth))
            {
                var mo = NormalizeMonth(rptMonth);
                q = q.Where(x => x.RptMonth == mo);
            }

            var rawList = await q
                .OrderByDescending(x => x.RptYear)
                .ThenByDescending(x => x.RptMonth)
                .ThenByDescending(x => x.Id)
                .AsNoTracking().ToListAsync();

            var items = rawList
                .Where(x => string.IsNullOrWhiteSpace(x.DealerCode) || htcCodes.Count == 0 || htcCodes.Contains(x.DealerCode.ToUpperInvariant()))
                .Take(500)
                .Select(k => ProjectRptKpi(k, allDealers))
                .ToList();

            // Nếu truyền đủ (dealerCode, rptYear, rptMonth) → tính số thực tế từ RO (RptKPIGetReal)
            object? realMetrics = null;
            if (!string.IsNullOrWhiteSpace(dealerCode) && !string.IsNullOrWhiteSpace(rptYear) && !string.IsNullOrWhiteSpace(rptMonth))
            {
                var yrStr = rptYear.Trim();
                var moStr = NormalizeMonth(rptMonth);
                if (!int.TryParse(yrStr, out var yrNum) || yrNum < 2000 || yrNum > 2100
                    || !int.TryParse(moStr, out var moNum) || moNum < 1 || moNum > 12)
                {
                    return Results.BadRequest(new
                    {
                        error = "ErrCarSv.Ser_RptKPI_GetReal",
                        message = "Năm hoặc tháng tính số thực tế không hợp lệ."
                    });
                }

                var dl = dealerCode.Trim().ToUpperInvariant();
                var monthStart = new DateTime(yrNum, moNum, 1);
                var monthEnd = monthStart.AddMonths(1);
                var ymCode = yrStr.Length >= 4 ? "-" + yrStr.Substring(2, 2) + moStr : "";
                var ymKey = $"{yrStr}-{moStr}";

                // Nguồn CampaignMarketing/BizCarSv.ZTemp.cs:2533-2855 (RptKPIGetReal_New20160602)
                var ros = await db.RepairOrders
                    .Where(r => r.OrgId == t.OrgId
                        && r.DealerCode != null && r.DealerCode.ToUpper() == dl
                        && (r.Status == "FNS" || r.Status == "PAID")
                        && ((r.CheckInDate ?? r.CreatedAt) >= monthStart && (r.CheckInDate ?? r.CreatedAt) < monthEnd
                            || (ymCode.Length > 0 && r.RONo.Contains(ymCode))))
                    .AsNoTracking().ToListAsync();

                var roIds = ros.Select(r => r.Id).ToList();
                var roMap = ros.ToDictionary(r => r.Id);
                var svItems = roIds.Count == 0
                    ? new List<RoServiceItem>()
                    : await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && roIds.Contains(s.RoId)).AsNoTracking().ToListAsync();
                var ptItems = roIds.Count == 0
                    ? new List<RoPartItem>()
                    : await db.RoPartItems.Where(p => p.OrgId == t.OrgId && roIds.Contains(p.RoId)).AsNoTracking().ToListAsync();

                // Nhân sự (Ser_Engineer.IsEngineer 1..4) & Khoang (Ser_Cavity.CavityType 1..3)
                var engs = await db.ServiceEngineers
                    .Where(e => e.OrgId == t.OrgId && e.IsActive == "1" && (e.DealerCode == null || e.DealerCode == "" || e.DealerCode.ToUpper() == dl))
                    .AsNoTracking().ToListAsync();
                bool InMonth(DateTime? start, DateTime? finish)
                {
                    var sYm = start?.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                    var fYm = finish?.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                    if (sYm is null && fYm is null) return true;
                    if (sYm is not null && string.CompareOrdinal(sYm, ymKey) <= 0 && fYm is null) return true;
                    if (sYm is not null && fYm is not null && string.CompareOrdinal(sYm, ymKey) <= 0 && string.CompareOrdinal(fYm, ymKey) >= 0) return true;
                    return false;
                }
                var activeEngs = engs.Where(e => InMonth(e.StartWorkDate, e.FinishWorkDate)).ToList();
                var advisoryNumber = activeEngs.Count(e => e.IsEngineer == "1");
                var enginerNumber = activeEngs.Count(e => e.IsEngineer == "2");
                var enginerBP = activeEngs.Count(e => e.IsEngineer == "3");
                var staffOrther = activeEngs.Count(e => e.IsEngineer == "4");

                var cavs = await db.Cavities
                    .Where(c => c.OrgId == t.OrgId && c.FlagActive == "1" && (c.DealerCode == null || c.DealerCode == "" || c.DealerCode.ToUpper() == dl))
                    .AsNoTracking().ToListAsync();
                var activeCavs = cavs.Where(c =>
                {
                    var sYm = string.IsNullOrWhiteSpace(c.StartUseDate) ? null : c.StartUseDate.Trim()[..Math.Min(7, c.StartUseDate.Trim().Length)];
                    var fYm = string.IsNullOrWhiteSpace(c.FinishUseDate) ? null : c.FinishUseDate.Trim()[..Math.Min(7, c.FinishUseDate.Trim().Length)];
                    if (sYm is null && fYm is null) return true;
                    if (sYm is not null && string.CompareOrdinal(sYm, ymKey) <= 0 && fYm is null) return true;
                    if (sYm is not null && fYm is not null && string.CompareOrdinal(sYm, ymKey) <= 0 && string.CompareOrdinal(fYm, ymKey) >= 0) return true;
                    return false;
                }).ToList();
                var cavityRONumber = activeCavs.Count(c => c.CavityType == "1");
                var cavityBPNumber = activeCavs.Count(c => c.CavityType == "2");
                var cavityParkingNumber = activeCavs.Count(c => c.CavityType == "3");

                // #tblCountService: DISTINCT (DealerCode, RoId, ROType, ExpenseType, IsReRepair) từ RoPartItems UNION RoServiceItems
                var countTuples = new HashSet<(long RoId, string RoType, string ExpenseType, string IsReRepair)>();
                foreach (var p in ptItems)
                {
                    if (!roMap.TryGetValue(p.RoId, out var ro)) continue;
                    countTuples.Add((ro.Id, (ro.ROType ?? "1").Trim(), (p.ExpenseType ?? "").Trim().ToUpperInvariant(), (ro.IsReRepair ?? "0").Trim()));
                }
                foreach (var s in svItems)
                {
                    if (!roMap.TryGetValue(s.RoId, out var ro)) continue;
                    countTuples.Add((ro.Id, (ro.ROType ?? "1").Trim(), (s.ExpenseType ?? "").Trim().ToUpperInvariant(), (ro.IsReRepair ?? "0").Trim()));
                }

                var countPaymentGJ = countTuples.Count(x => x.RoType == "1" && x.ExpenseType is "ROREPAIR" or "ROINSURANCE");
                var countWarrantyGJ = countTuples.Count(x => x.RoType == "1" && x.ExpenseType == "ROWARRANTY");
                var countRepairedGJ = countTuples.Count(x => x.RoType == "1" && x.ExpenseType == "LOCAL" && x.IsReRepair == "1");
                var countOtherGJ = countTuples.Count(x => x.RoType == "1" && x.ExpenseType == "LOCAL" && x.IsReRepair != "1");
                var countLocalGJ = countRepairedGJ + countOtherGJ;

                var countPaymentBP = countTuples.Count(x => x.RoType == "2" && x.ExpenseType == "ROREPAIR");
                var countWarrantyBP = countTuples.Count(x => x.RoType == "2" && x.ExpenseType == "ROWARRANTY");
                var countInsurancePaymentBP = countTuples.Count(x => x.RoType == "2" && x.ExpenseType == "ROINSURANCE");
                var countRepairedBP = countTuples.Count(x => x.RoType == "2" && x.ExpenseType == "LOCAL" && x.IsReRepair == "1");
                var countOrtherBP = countTuples.Count(x => x.RoType == "2" && x.ExpenseType == "LOCAL" && x.IsReRepair != "1");
                var countLocalBP = countRepairedBP + countOrtherBP;

                decimal SumPt(Func<RoPartItem, RepairOrder, bool> pred) => Math.Round(ptItems
                    .Where(p => roMap.TryGetValue(p.RoId, out var ro) && pred(p, ro))
                    .Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1m + p.Vat * 0.01m)), 2, MidpointRounding.AwayFromZero);

                decimal SumSv(Func<RoServiceItem, RepairOrder, bool> pred) => Math.Round(svItems
                    .Where(s => roMap.TryGetValue(s.RoId, out var ro) && pred(s, ro))
                    .Sum(s => s.Factor * s.Price * (1m + s.Vat * 0.01m)), 2, MidpointRounding.AwayFromZero);

                var amountGJPayment = SumPt((p, ro) => (ro.ROType ?? "1") == "1" && p.ExpenseType is "ROREPAIR" or "ROINSURANCE")
                    + SumSv((s, ro) => (ro.ROType ?? "1") == "1" && s.ExpenseType is "ROREPAIR" or "ROINSURANCE");
                var amountGJWarranty = SumPt((p, ro) => (ro.ROType ?? "1") == "1" && p.ExpenseType == "ROWARRANTY")
                    + SumSv((s, ro) => (ro.ROType ?? "1") == "1" && s.ExpenseType == "ROWARRANTY");
                var amountGJLocal = SumPt((p, ro) => (ro.ROType ?? "1") == "1" && p.ExpenseType == "LOCAL")
                    + SumSv((s, ro) => (ro.ROType ?? "1") == "1" && s.ExpenseType == "LOCAL");

                var amountBPPayment = SumPt((p, ro) => ro.ROType == "2" && p.ExpenseType == "ROREPAIR")
                    + SumSv((s, ro) => ro.ROType == "2" && s.ExpenseType == "ROREPAIR");
                var amountBPWarranty = SumPt((p, ro) => ro.ROType == "2" && p.ExpenseType == "ROWARRANTY")
                    + SumSv((s, ro) => ro.ROType == "2" && s.ExpenseType == "ROWARRANTY");
                var amountBPLocal = SumPt((p, ro) => ro.ROType == "2" && p.ExpenseType == "LOCAL")
                    + SumSv((s, ro) => ro.ROType == "2" && s.ExpenseType == "LOCAL");
                var amountBPPaymentInsurance = SumPt((p, ro) => ro.ROType == "2" && p.ExpenseType == "ROINSURANCE")
                    + SumSv((s, ro) => ro.ROType == "2" && s.ExpenseType == "ROINSURANCE");

                var oilExcludeCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "D001", "D002", "D003", "D004", "D005", "D006", "D007", "D008" };
                var oilIncludeCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "D001", "D002", "D003", "D004", "D005", "D006", "D007", "D008", "0510000441", "0520000611" };

                var amountPartRO = SumPt((p, _) => !oilExcludeCodes.Contains(p.PartCode));
                var amountOillRO = SumPt((p, _) => oilIncludeCodes.Contains(p.PartCode));

                var soHeaders = await db.PartStockOuts
                    .Where(so => so.OrgId == t.OrgId && so.DealerCode != null && so.DealerCode.ToUpper() == dl
                        && so.StockOutType == "2" && so.Status == "3"
                        && ((so.StockOutDate >= monthStart && so.StockOutDate < monthEnd) || (ymCode.Length > 0 && so.StockOutNo.Contains(ymCode))))
                    .AsNoTracking().ToListAsync();
                var soIds = soHeaders.Select(x => x.Id).ToList();
                var soLines = soIds.Count == 0
                    ? new List<PartStockOutLine>()
                    : await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && soIds.Contains(l.StockOutId)).AsNoTracking().ToListAsync();
                var amountPartSO = Math.Round(soLines.Where(l => !oilExcludeCodes.Contains(l.PartCode))
                    .Sum(l => l.Quantity * (l.Price ?? 0m) * (1m + l.VAT * 0.01m)), 2, MidpointRounding.AwayFromZero);
                var amountOillSO = Math.Round(soLines.Where(l => oilIncludeCodes.Contains(l.PartCode))
                    .Sum(l => l.Quantity * (l.Price ?? 0m) * (1m + l.VAT * 0.01m)), 2, MidpointRounding.AwayFromZero);

                var amountServiceGJ = SumSv((_, ro) => (ro.ROType ?? "1") == "1");
                var amountServiceBP = SumSv((_, ro) => ro.ROType == "2");
                var hourGJ = Math.Round(ros.Where(r => (r.ROType ?? "1") == "1").Sum(r => r.TotalActHours ?? 0m), 2, MidpointRounding.AwayFromZero);
                var hourBP = Math.Round(ros.Where(r => r.ROType == "2").Sum(r => r.TotalActHours ?? 0m), 2, MidpointRounding.AwayFromZero);

                var countCarGJ = countPaymentGJ + countWarrantyGJ + countLocalGJ;
                var countCarBP = countPaymentBP + countWarrantyBP + countLocalBP + countInsurancePaymentBP;

                realMetrics = new
                {
                    dealerCode = dealerCode.Trim(),
                    rptYear = yrStr,
                    rptMonth = moStr,
                    roCount = ros.Count,
                    realCountCarGJ = countCarGJ,
                    realCountCarBP = countCarBP,
                    realAdvisoryNumber = advisoryNumber,
                    realEnginerNumber = enginerNumber,
                    realEnginerBP = enginerBP,
                    realStaffOrther = staffOrther,
                    realCavityRONumber = cavityRONumber,
                    realCavityBPNumber = cavityBPNumber,
                    realCavityParkingNumber = cavityParkingNumber,
                    realCountPaymentGJ = countPaymentGJ,
                    realCountWarrantyGJ = countWarrantyGJ,
                    realCountLocalGJ = countLocalGJ,
                    realCountRepairedGJ = countRepairedGJ,
                    realCountOtherGJ = countOtherGJ,
                    realCountPaymentBP = countPaymentBP,
                    realCountWarrantyBP = countWarrantyBP,
                    realCountLocalBP = countLocalBP,
                    realCountRepairedBP = countRepairedBP,
                    realCountOrtherBP = countOrtherBP,
                    realCountInsurancePaymentBP = countInsurancePaymentBP,
                    realAmountGJPayment = amountGJPayment,
                    realAmountGJWarranty = amountGJWarranty,
                    realAmountGJLocal = amountGJLocal,
                    realAmountBPPayment = amountBPPayment,
                    realAmountBPWarranty = amountBPWarranty,
                    realAmountBPLocal = amountBPLocal,
                    realAmountBPPaymentInsurance = amountBPPaymentInsurance,
                    realAmountPartRO = amountPartRO,
                    realAmountPartSO = amountPartSO,
                    realAmountOill = amountOillRO + amountOillSO,
                    realAmountServiceGJ = amountServiceGJ,
                    realAmountServiceBP = amountServiceBP,
                    realHourGJ = hourGJ,
                    realHourBP = hourBP
                };
            }

            return Results.Ok(new { total = items.Count, items, realMetrics });
        });

        g.MapPost("/report-kpi-real-htc/save", async (ModRptKpiSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
            await SaveRptKpiCoreAsync(dto, db, t, user, requireHtcDealer: true));
    }

    // =========================================================================
    // HELPERS NỘI BỘ WAVE 5
    // =========================================================================

    private sealed record StatusDisplayParams(
        string FlagDangSua,
        string FlagChoGiaoXe,
        string FlagTamDung,
        int RefreshIntervalSec,
        string AdsBannerUrl);

    private static async Task<StatusDisplayParams> LoadStatusDisplayParamsAsync(AppDbContext db, Guid orgId, string dealerCode)
    {
        var list = await db.MstParams
            .Where(x => x.OrgId == orgId && x.ParamType == "Optional")
            .AsNoTracking().ToListAsync();

        string GetVal(string code, string def)
        {
            var matched = list.FirstOrDefault(x =>
                string.Equals(x.ParamCode, code, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(dealerCode)
                && string.Equals(x.DealerCode, dealerCode, StringComparison.OrdinalIgnoreCase))
                ?? list.FirstOrDefault(x => string.Equals(x.ParamCode, code, StringComparison.OrdinalIgnoreCase));
            return string.IsNullOrWhiteSpace(matched?.ParamValue) ? def : matched!.ParamValue!.Trim();
        }

        var sec = int.TryParse(GetVal("RefreshIntervalSec", "30"), out var s) && s >= 5 ? s : 30;
        return new StatusDisplayParams(
            NormalizeFlag(GetVal("FlagDangSua", "1")),
            NormalizeFlag(GetVal("FlagChoGiaoXe", "1")),
            NormalizeFlag(GetVal("FlagTamDung", "1")),
            sec,
            GetVal("AdsBannerUrl", ""));
    }

    private sealed record RealTimeStatusQueryResult(int Total, List<object> Items);

    private static async Task<RealTimeStatusQueryResult> QueryRealTimeServiceStatusAsync(
        AppDbContext db, Guid orgId, string dealerCode,
        string isDangSuaChua, string isChoGiaoXe, string isTamDung,
        string? dateCurrent, bool allDates, int page, int pageSize)
    {
        if (isDangSuaChua == "0" && isChoGiaoXe == "0" && isTamDung == "0")
            return new RealTimeStatusQueryResult(0, new List<object>());

        var q = db.RepairOrders.Where(r => r.OrgId == orgId);
        if (!string.IsNullOrWhiteSpace(dealerCode))
        {
            var dl = dealerCode.Trim().ToUpperInvariant();
            q = q.Where(r => r.DealerCode != null && r.DealerCode.ToUpper() == dl);
        }

        // 7 nhánh lọc trạng thái + FlagPause 1:1 BizCarSv.Service01.cs:1433-1489
        var waitDelivery = new[] { "CEND", "RPRD", "PAID" };
        q = (isDangSuaChua, isChoGiaoXe, isTamDung) switch
        {
            ("1", "0", "0") => q.Where(r => r.Status == "INGA" && (r.FlagPause == "1" || r.FlagPause == null || r.FlagPause == "")),
            ("0", "1", "0") => q.Where(r => waitDelivery.Contains(r.Status)),
            ("0", "0", "1") => q.Where(r => r.Status == "INGA" && r.FlagPause == "0"),
            ("1", "1", "0") => q.Where(r => (r.Status == "INGA" && (r.FlagPause == "1" || r.FlagPause == null || r.FlagPause == "")) || waitDelivery.Contains(r.Status)),
            ("1", "0", "1") => q.Where(r => r.Status == "INGA"),
            ("0", "1", "1") => q.Where(r => waitDelivery.Contains(r.Status) || (r.Status == "INGA" && r.FlagPause == "0")),
            _ => q.Where(r => r.Status == "INGA" || waitDelivery.Contains(r.Status))
        };

        if (!allDates)
        {
            var targetDate = TryParseDate(dateCurrent, out var parsed) ? parsed.Date : DateTime.Today;
            var nextDate = targetDate.AddDays(1);
            q = q.Where(r => (r.PlanedDeliveryDate ?? r.CheckInDate ?? r.CreatedAt) >= targetDate
                && (r.PlanedDeliveryDate ?? r.CheckInDate ?? r.CreatedAt) < nextDate);
        }

        // Lọc trước .Take(500)
        var matched = await q
            .OrderByDescending(r => r.PlanedDeliveryDate ?? r.CheckInDate ?? r.CreatedAt)
            .Take(500)
            .AsNoTracking().ToListAsync();

        var total = matched.Count;
        var paged = matched.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        var cars = await db.ServiceCars.Where(c => c.OrgId == orgId).ToListAsync();
        var models = await db.ServiceModels.Where(m => m.OrgId == orgId).AsNoTracking().ToListAsync();
        var trademarks = await db.ServiceTradeMarks.Where(tm => tm.OrgId == orgId).ToListAsync();
        var now = DateTime.Now;

        var items = new List<object>();
        for (var i = 0; i < paged.Count; i++)
        {
            var r = paged[i];
            var car = cars.FirstOrDefault(c =>
                (!string.IsNullOrWhiteSpace(r.CarID) && c.CarID == r.CarID)
                || (!string.IsNullOrWhiteSpace(r.Vin) && string.Equals(c.FrameNo, r.Vin, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(r.LicensePlate) && string.Equals(c.PlateNo, r.LicensePlate, StringComparison.OrdinalIgnoreCase)));

            var mdlCode = FirstNonEmpty(r.ModelID, car?.ModelCode);
            var mdl = models.FirstOrDefault(m => string.Equals(m.ModelID, mdlCode, StringComparison.OrdinalIgnoreCase)
                || string.Equals(m.ModelCode, mdlCode, StringComparison.OrdinalIgnoreCase));
            var tmCode = FirstNonEmpty(r.TradeMarkCode, car?.TradeMark, mdl?.TradeMarkCode);
            var tm = trademarks.FirstOrDefault(x => string.Equals(x.TradeMarkCode, tmCode, StringComparison.OrdinalIgnoreCase));
            var tmModel = FirstNonEmpty(
                r.TrademarkNameModel,
                string.Join(" - ", new[] { tm?.TradeMarkName ?? tmCode, mdl?.ModelName ?? mdlCode }.Where(s => !string.IsNullOrWhiteSpace(s))));

            var isPaused = string.Equals(r.FlagPause, "0", StringComparison.OrdinalIgnoreCase);
            var statusNew = isPaused
                ? "Tạm dừng"
                : (r.Status == "INGA" ? "Đang sửa chữa" : "Chờ giao xe");

            var remainText = "";
            var isOverdue = false;
            var processPercent = r.Status switch
            {
                "INGA" => isPaused ? 35 : 60,
                "RPRD" => 85,
                "CEND" => 95,
                "PAID" => 100,
                _ => 20
            };

            if (r.PlanedDeliveryDate.HasValue)
            {
                var diff = r.PlanedDeliveryDate.Value - now;
                if (diff.TotalMinutes < 0)
                {
                    isOverdue = true;
                    remainText = $"Trễ {Math.Abs((int)diff.TotalMinutes)} phút";
                }
                else
                {
                    remainText = $"Còn {(int)diff.TotalHours}g {diff.Minutes}p";
                }
            }

            items.Add(new
            {
                stt = (page - 1) * pageSize + i + 1,
                roId = r.Id,
                roNo = r.RONo,
                roroNo = "BG-" + r.RONo,
                dealerCode = r.DealerCode ?? "",
                plateNo = FirstNonEmpty(r.LicensePlate, car?.PlateNo),
                frameNo = FirstNonEmpty(r.Vin, car?.FrameNo),
                trademarkNameModel = tmModel,
                colorCode = FirstNonEmpty(r.ColorCode, car?.ColorCode),
                cusName = r.CusName ?? "",
                status = r.Status,
                statusName = ServiceModuleConst.GetRoStageName(r.Status),
                flagPause = isPaused ? "0" : "1",
                statusNew,
                checkInDate = (r.CheckInDate ?? r.CreatedAt).ToString("yyyy-MM-dd HH:mm"),
                planedDeliveryDate = r.PlanedDeliveryDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                timeRemain = remainText,
                isOverdue,
                processPercent,
                processColor = isPaused ? "red" : (r.Status == "INGA" ? "yellow" : "white")
            });
        }

        return new RealTimeStatusQueryResult(total, items);
    }

    private sealed record RoStatus02Projection(
        long RoId,
        string RoNo,
        string RoroNo,
        string DealerCode,
        string DealerName,
        string PlateNo,
        string FrameNo,
        string CusName,
        string ColorCode,
        string TrademarkNameModel,
        string Creator,
        string CheckInDate,
        string PlanedDeliveryDate,
        string PaidCreatedDate,
        string ActualDeliveryDate,
        string Status,
        string StatusName,
        string CusRequest);

    private static async Task<List<RoStatus02Projection>> QueryRoStatus02Async(
        AppDbContext db, Guid orgId, string? dealerCode,
        DateTime? checkInFrom, DateTime? checkInTo,
        DateTime? deliveryFrom, DateTime? deliveryTo,
        string? statuses, string? plateNo, string? frameNo, string? cusName, bool isHistory, bool isExport = false)
    {
        var q = db.RepairOrders.Where(r => r.OrgId == orgId);

        if (!string.IsNullOrWhiteSpace(dealerCode))
        {
            var dl = dealerCode.Trim().ToUpperInvariant();
            q = q.Where(r => r.DealerCode != null && r.DealerCode.ToUpper() == dl);
        }

        var statusSet = (statuses ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToUpperInvariant())
            .ToHashSet();
        if (statusSet.Count > 0)
            q = q.Where(r => statusSet.Contains(r.Status.ToUpper()));

        if (checkInFrom.HasValue)
        {
            var d0 = checkInFrom.Value.Date;
            q = q.Where(r => (r.CheckInDate ?? r.CreatedAt) >= d0);
        }
        if (checkInTo.HasValue)
        {
            var d1 = checkInTo.Value.Date.AddDays(1);
            q = q.Where(r => (r.CheckInDate ?? r.CreatedAt) < d1);
        }
        if (deliveryFrom.HasValue)
        {
            var d0 = deliveryFrom.Value.Date;
            q = q.Where(r => r.ActualDeliveryDate != null && r.ActualDeliveryDate >= d0);
        }
        if (deliveryTo.HasValue)
        {
            var d1 = deliveryTo.Value.Date.AddDays(1);
            q = q.Where(r => r.ActualDeliveryDate != null && r.ActualDeliveryDate < d1);
        }

        if (!string.IsNullOrWhiteSpace(cusName))
        {
            var cn = cusName.Trim().ToUpperInvariant();
            q = q.Where(r => r.CusName != null && r.CusName.ToUpper().Contains(cn));
        }

        var ros = await q.OrderByDescending(r => r.CheckInDate ?? r.CreatedAt).AsNoTracking().ToListAsync();
        var cars = await db.ServiceCars.Where(c => c.OrgId == orgId).ToListAsync();
        var models = await db.ServiceModels.Where(m => m.OrgId == orgId).ToListAsync();
        var trademarks = await db.ServiceTradeMarks.Where(tm => tm.OrgId == orgId).ToListAsync();
        var dealers = await db.Dealers.Where(d => d.OrgId == orgId).ToListAsync();

        var result = new List<RoStatus02Projection>();
        foreach (var r in ros)
        {
            var car = cars.FirstOrDefault(c =>
                (!string.IsNullOrWhiteSpace(r.CarID) && c.CarID == r.CarID)
                || (!string.IsNullOrWhiteSpace(r.Vin) && string.Equals(c.FrameNo, r.Vin, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(r.LicensePlate) && string.Equals(c.PlateNo, r.LicensePlate, StringComparison.OrdinalIgnoreCase)));

            var effPlate = FirstNonEmpty(r.LicensePlate, car?.PlateNo);
            var effVin = FirstNonEmpty(r.Vin, car?.FrameNo);

            // Lọc trước .Take(500) — chuẩn hóa biển số bỏ ' ', '.', '-', '_' khớp BizCarSv.Service.RO.cs:756-762
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var normNeedle = NormalizePlate(plateNo);
                var normPlate = NormalizePlate(effPlate);
                if (!normPlate.Contains(normNeedle, StringComparison.OrdinalIgnoreCase))
                    continue;
            }
            if (!string.IsNullOrWhiteSpace(frameNo) && !effVin.Contains(frameNo.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;

            if (!isExport && result.Count >= 500) break;

            var mdlCode = FirstNonEmpty(r.ModelID, car?.ModelCode);
            var mdl = models.FirstOrDefault(m => string.Equals(m.ModelID, mdlCode, StringComparison.OrdinalIgnoreCase)
                || string.Equals(m.ModelCode, mdlCode, StringComparison.OrdinalIgnoreCase));
            var tmCode = FirstNonEmpty(r.TradeMarkCode, car?.TradeMark, mdl?.TradeMarkCode);
            var tm = trademarks.FirstOrDefault(x => string.Equals(x.TradeMarkCode, tmCode, StringComparison.OrdinalIgnoreCase));
            var tmModel = FirstNonEmpty(
                r.TrademarkNameModel,
                string.Join(" - ", new[] { tm?.TradeMarkName ?? tmCode, mdl?.ModelName ?? mdlCode }.Where(s => !string.IsNullOrWhiteSpace(s))));
            var dl = dealers.FirstOrDefault(d => string.Equals(d.DealerCode, r.DealerCode, StringComparison.OrdinalIgnoreCase));

            result.Add(new RoStatus02Projection(
                r.Id,
                r.RONo,
                "BG-" + r.RONo,
                r.DealerCode ?? "",
                dl?.DealerName ?? r.DealerCode ?? "",
                effPlate,
                effVin,
                r.CusName ?? "",
                FirstNonEmpty(r.ColorCode, car?.ColorCode),
                tmModel,
                r.Creator ?? r.CreatedBy ?? "",
                (r.CheckInDate ?? r.CreatedAt).ToString("yyyy-MM-dd HH:mm"),
                r.PlanedDeliveryDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                r.PaidCreatedDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                r.ActualDeliveryDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                r.Status,
                ServiceModuleConst.GetRoStageName(r.Status),
                r.CusRequest ?? ""));
        }

        return result;
    }

    private sealed record SupportAppProjection(
        long AppId,
        string AppNo,
        string DealerCode,
        string CavityID,
        string PlateNo,
        string FrameNo,
        string CusName,
        string CusTel,
        string ModelName,
        string AppTypeCode,
        string AppDate,
        string AppTime,
        string AppStatus,
        string StatusName,
        string CvdvCode,
        string Creator,
        string UserName,
        string CreatedDate,
        string ReceptionFNo,
        string Source,
        string FirstContactDateTime,
        string LastContactDateTime,
        string Note,
        string CusRequest);

    private static async Task<List<SupportAppProjection>> QuerySupportAppointmentsAsync(
        AppDbContext db, Guid orgId,
        string? appId, string? appNo,
        DateTime? appDateFrom, DateTime? appDateTo,
        DateTime? createdDateFrom, DateTime? createdDateTo,
        string? statuses, string? dealerCode, string? creator, string? plateNo, string? cusName,
        bool? queryFullHistory = null,
        bool isExport = false)
    {
        var q = db.ServiceAppointments.Where(a => a.OrgId == orgId);

        if (!string.IsNullOrWhiteSpace(appId))
        {
            var idSet = appId.Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => long.TryParse(s, out var v) ? v : -1)
                .Where(v => v > 0)
                .ToHashSet();
            if (idSet.Count > 0) q = q.Where(a => idSet.Contains(a.Id));
            else q = q.Where(a => false);
        }
        if (!string.IsNullOrWhiteSpace(appNo))
        {
            var no = appNo.Trim().ToUpperInvariant();
            q = q.Where(a => a.AppNo.ToUpper() == no);
        }
        if (!string.IsNullOrWhiteSpace(dealerCode))
        {
            var dl = dealerCode.Trim().ToUpperInvariant();
            q = q.Where(a => a.DealerCode != null && a.DealerCode.ToUpper() == dl);
        }
        if (!string.IsNullOrWhiteSpace(creator))
        {
            var cr = creator.Trim().ToUpperInvariant();
            q = q.Where(a => (a.Creator != null && a.Creator.ToUpper() == cr)
                || (a.CVDVCode != null && a.CVDVCode.ToUpper() == cr));
        }
        if (!string.IsNullOrWhiteSpace(plateNo))
        {
            var pl = plateNo.Trim().ToUpperInvariant();
            q = q.Where(a => a.PlateNo != null && a.PlateNo.ToUpper().Contains(pl));
        }
        if (!string.IsNullOrWhiteSpace(cusName))
        {
            var cn = cusName.Trim().ToUpperInvariant();
            q = q.Where(a => a.CusName != null && a.CusName.ToUpper().Contains(cn));
        }

        var statusSet = (statuses ?? "")
            .Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (statusSet.Count > 0)
            q = q.Where(a => statusSet.Contains(a.AppStatus));

        if (appDateFrom.HasValue)
        {
            var d0 = appDateFrom.Value.Date;
            q = q.Where(a => a.AppFrom >= d0);
        }
        if (appDateTo.HasValue)
        {
            var d1 = appDateTo.Value.Date.AddDays(1);
            q = q.Where(a => a.AppFrom < d1);
        }
        if (createdDateFrom.HasValue)
        {
            var d0 = createdDateFrom.Value.Date;
            q = q.Where(a => (a.CreatedDate ?? a.CreatedAt) >= d0);
        }
        if (createdDateTo.HasValue)
        {
            var d1 = createdDateTo.Value.Date.AddDays(1);
            q = q.Where(a => (a.CreatedDate ?? a.CreatedAt) < d1);
        }
        if (queryFullHistory == false)
        {
            var whCutoff = DateTime.Today.AddYears(-1);
            q = q.Where(a => a.AppFrom >= whCutoff);
        }

        // Lọc trước .Take(500) khi xem màn hình; bỏ giới hạn khi xuất CSV
        var ordered = q
            .OrderByDescending(a => a.AppFrom)
            .ThenByDescending(a => a.Id);
        var list = isExport
            ? await ordered.AsNoTracking().ToListAsync()
            : await ordered.Take(500).ToListAsync();

        var users = await db.SysUsers.Where(u => u.OrgId == orgId).ToListAsync();
        var ros = await db.RepairOrders.Where(r => r.OrgId == orgId && r.AppId.HasValue && r.ReceptionFNo != null).ToListAsync();
        var roRecMap = ros.GroupBy(r => r.AppId!.Value).ToDictionary(g => g.Key, g => g.First().ReceptionFNo ?? "");

        return list.Select(a =>
        {
            var u = users.FirstOrDefault(x => string.Equals(x.UserCode, a.Creator, StringComparison.OrdinalIgnoreCase));
            var appDate = !string.IsNullOrWhiteSpace(a.AppDateTimeFrom)
                ? a.AppDateTimeFrom!
                : a.AppFrom.ToString("yyyy-MM-dd");
            var appTime = !string.IsNullOrWhiteSpace(a.AppTimeFrom)
                ? a.AppTimeFrom!
                : a.AppFrom.ToString("HH:mm");
            roRecMap.TryGetValue(a.Id, out var recNo);

            return new SupportAppProjection(
                a.Id,
                a.AppNo,
                a.DealerCode ?? "",
                a.CavityID ?? "",
                a.PlateNo ?? "",
                a.Vin ?? "",
                a.CusName ?? "",
                FirstNonEmpty(a.CusTel, a.Mobile),
                a.ModelName ?? "",
                a.AppTypeCode ?? "",
                appDate,
                appTime,
                a.AppStatus,
                ServiceModuleConst.GetAppStatusName(a.AppStatus),
                a.CVDVCode ?? "",
                a.Creator ?? "",
                u?.UserName ?? a.Creator ?? "",
                (a.CreatedDate ?? a.CreatedAt).ToString("yyyy-MM-dd HH:mm"),
                recNo ?? "",
                a.Source ?? "",
                a.FirstContactDateTime?.ToString("yyyy-MM-dd HH:mm") ?? "",
                a.LastContactDateTime?.ToString("yyyy-MM-dd HH:mm") ?? "",
                a.Note ?? "",
                a.CusRequest ?? "");
        }).ToList();
    }

    private sealed record InventoryMinRow(
        string DealerCode,
        string DealerName,
        string PartCode,
        string PartName,
        string Unit,
        decimal QtyMin,
        decimal TotalInStockQuantity,
        decimal ShortageQty,
        bool IsBelowMin);

    private static async Task<List<InventoryMinRow>> QueryInventoryMinByBomAsync(AppDbContext db, Guid orgId, string? dealerCode, Bom bom, bool isExport = false)
    {
        var linesQ = db.BomLines
            .Where(l => l.OrgId == orgId && (l.BomId == bom.Id || (l.BOMCode != null && l.BOMCode.ToUpper() == bom.BomCode.ToUpper())))
            .OrderBy(l => l.PartCode);
        var lines = isExport
            ? await linesQ.AsNoTracking().ToListAsync()
            : await linesQ.Take(500).ToListAsync();

        var dealersQ = db.Dealers.Where(d => d.OrgId == orgId && (d.Status == "1" || d.FlagActive == "1"));
        if (!string.IsNullOrWhiteSpace(dealerCode))
        {
            var dl = dealerCode.Trim().ToUpperInvariant();
            dealersQ = dealersQ.Where(d => d.DealerCode.ToUpper() == dl);
        }
        var dealers = await dealersQ.OrderBy(d => d.DealerCode).AsNoTracking().ToListAsync();

        var partCodes = lines.Select(l => (l.PartCode ?? "").ToUpperInvariant()).Where(c => c.Length > 0).ToHashSet();
        var parts = await db.ServiceParts
            .Where(p => p.OrgId == orgId && partCodes.Contains(p.PartCode.ToUpper()))
            .ToListAsync();

        var balances = await db.SerInvStockBalances.Where(b => b.OrgId == orgId).ToListAsync();

        var rows = new List<InventoryMinRow>();
        foreach (var d in dealers)
        {
            foreach (var line in lines)
            {
                var pCode = line.PartCode ?? "";
                var exactDealerPart = parts.FirstOrDefault(p =>
                    string.Equals(p.PartCode, pCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(p.DealerCode, d.DealerCode, StringComparison.OrdinalIgnoreCase));
                var metaPart = exactDealerPart ?? parts.FirstOrDefault(p => string.Equals(p.PartCode, pCode, StringComparison.OrdinalIgnoreCase));

                // Tuyệt đối không lấy fallback Quantity của đại lý khác (1:1 BizCarSv.ZTemp.cs:1432-1468)
                decimal stockQty = 0m;
                var partBalances = balances.Where(b =>
                    string.Equals(b.DealerCode, d.DealerCode, StringComparison.OrdinalIgnoreCase)
                    && ((exactDealerPart != null && !string.IsNullOrWhiteSpace(exactDealerPart.PartID) && string.Equals(b.PartID, exactDealerPart.PartID, StringComparison.OrdinalIgnoreCase))
                        || string.Equals(b.PartID, pCode, StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                if (partBalances.Count > 0)
                    stockQty = partBalances.Sum(b => b.InStockQuantity);
                else if (exactDealerPart is not null)
                    stockQty = exactDealerPart.Quantity;

                var qtyMin = line.QtyMin;
                var shortage = Math.Max(0m, qtyMin - stockQty);
                rows.Add(new InventoryMinRow(
                    d.DealerCode,
                    d.DealerName,
                    pCode,
                    FirstNonEmpty(line.PartName, metaPart?.PartName),
                    FirstNonEmpty(line.Unit, metaPart?.Unit, "Cái"),
                    qtyMin,
                    stockQty,
                    shortage,
                    stockQty < qtyMin));

                if (!isExport && rows.Count >= 500) return rows;
            }
        }
        return rows;
    }

    private static async Task<IResult> SaveRptKpiCoreAsync(
        ModRptKpiSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user, bool requireHtcDealer)
    {
        var actor = GetActor(user);
        var year = (dto.RptYear ?? "").Trim();
        var monthRaw = (dto.RptMonth ?? "").Trim();
        var month = NormalizeMonth(monthRaw);

        if (year.Length != 4 || !int.TryParse(year, out var yrNum) || yrNum < 2000 || yrNum > 2100)
        {
            return Results.BadRequest(new
            {
                error = dto.Id.HasValue ? "ErrCarSv.Ser_RptKPI_Update" : "ErrCarSv.Ser_RptKPI_Create",
                message = "Năm không đúng định dạng (4 chữ số)."
            });
        }
        if (!int.TryParse(month, out var moNum) || moNum < 1 || moNum > 12)
        {
            return Results.BadRequest(new
            {
                error = dto.Id.HasValue ? "ErrCarSv.Ser_RptKPI_Update" : "ErrCarSv.Ser_RptKPI_Create",
                message = "Tháng không đúng định dạng (01..12)."
            });
        }

        // FrmReport_KPI.cs:157 — không cho phép lập báo cáo cho tháng tương lai
        var dtTarget = new DateTime(yrNum, moNum, 1);
        var dtNowMonth = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
        if (dtTarget > dtNowMonth)
        {
            return Results.BadRequest(new
            {
                error = dto.Id.HasValue ? "ErrCarSv.Ser_RptKPI_Update" : "ErrCarSv.Ser_RptKPI_Create",
                message = "Không thể lập báo cáo KPI cho tháng tương lai."
            });
        }

        var dealerCode = (dto.DealerCode ?? "").Trim();
        if (string.IsNullOrWhiteSpace(dealerCode))
        {
            dealerCode = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => d.DealerCode).FirstOrDefaultAsync() ?? "HTC01";
        }

        if (requireHtcDealer)
        {
            var allDealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToListAsync();
            var anyHtcFlag = allDealers.Any(x => !string.IsNullOrWhiteSpace(x.FlagDealerHTC));
            var dealer = allDealers.FirstOrDefault(d => string.Equals(d.DealerCode, dealerCode, StringComparison.OrdinalIgnoreCase));
            if (dealer is null
                || string.Equals(dealer.DealerCode, "HTC", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dealer.DealerCode, "FL001", StringComparison.OrdinalIgnoreCase)
                || (anyHtcFlag && dealer.FlagDealerHTC != "1"))
            {
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_RptKPI_Create",
                    message = $"Đại lý '{dealerCode}' không thuộc danh sách đại lý HTC hợp lệ."
                });
            }
        }

        // Chặn số âm
        var nums = new[]
        {
            dto.AdvisoryNumber, dto.EnginerNumber, dto.EnginerBP, dto.StaffOrther,
            dto.CavityRONumber, dto.CavityBPNumber, dto.CavityParkingNumber,
            dto.CountPaymentGJ, dto.CountWarrantyGJ, dto.CountLocalGJ, dto.CountRepairedGJ, dto.CountOtherGJ,
            dto.CountPaymentBP, dto.CountWarrantyBP, dto.CountLocalBP, dto.CountRepairedBP, dto.CountOrtherBP, dto.CountInsurancePaymentBP,
            dto.AmountGJPayment, dto.AmountGJWarranty, dto.AmountGJLocal,
            dto.AmountBPPayment, dto.AmountBPWarranty, dto.AmountBPLocal, dto.AmountBPPaymentInsurance,
            dto.AmountPartRO, dto.AmountPartSO, dto.AmountOill, dto.AmountServiceGJ, dto.AmountServiceBP,
            dto.HourGJ, dto.HourBP
        };
        if (nums.Any(v => v.HasValue && v.Value < 0m))
        {
            return Results.BadRequest(new
            {
                error = dto.Id.HasValue ? "ErrCarSv.Ser_RptKPI_Update" : "ErrCarSv.Ser_RptKPI_Create",
                message = "Các chỉ tiêu số lượng / doanh thu / giờ công KPI không được âm."
            });
        }

        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            RptKpiLegacy entity;
            var isUpdate = dto.Id.HasValue && dto.Id.Value > 0;
            if (isUpdate)
            {
                var found = await db.RptKpiLegacies.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == dto.Id!.Value);
                if (found is null)
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.NotFound(new
                    {
                        error = "ErrCarSv.Ser_RptKPI_NotFound",
                        message = $"Không tìm thấy báo cáo KPI Id={dto.Id}."
                    });
                }
                entity = found;
            }
            else
            {
                // Nguồn BizCarSv.Service.Report.cs:3664 CheckExistRptKPIYearMonth → Ser_RptKPI_Exits
                var dup = await db.RptKpiLegacies.AnyAsync(x =>
                    x.OrgId == t.OrgId
                    && x.DealerCode != null && x.DealerCode.ToUpper() == dealerCode.ToUpper()
                    && x.RptYear == year
                    && x.RptMonth == month);
                if (dup)
                {
                    await tx.RollbackAsync();
                    db.ChangeTracker.Clear();
                    return Results.BadRequest(new
                    {
                        error = "ErrCarSv.Ser_RptKPI_Exits",
                        message = $"Báo cáo KPI tháng {month}/{year} của đại lý {dealerCode} đã tồn tại."
                    });
                }

                entity = new RptKpiLegacy
                {
                    OrgId = t.OrgId,
                    DealerCode = dealerCode,
                    RptYear = year,
                    RptMonth = month,
                    Status = string.IsNullOrWhiteSpace(dto.Status) ? "1" : dto.Status.Trim(),
                    CreatedDate = dto.CreatedDate ?? DateTime.Now
                };
                db.RptKpiLegacies.Add(entity);
            }

            // Partial anti-wipe: chỉ cập nhật khi field được gửi (non-null) hoặc khi tạo mới mặc định 0
            decimal Pick(decimal? incoming, decimal? current) => incoming ?? (isUpdate ? (current ?? 0m) : 0m);

            entity.RptBy = !string.IsNullOrWhiteSpace(dto.RptBy) ? dto.RptBy.Trim() : (entity.RptBy ?? actor);
            if (!string.IsNullOrWhiteSpace(dto.Status)) entity.Status = dto.Status.Trim();
            if (dto.CreatedDate.HasValue) entity.CreatedDate = dto.CreatedDate.Value;

            entity.AdvisoryNumber = Pick(dto.AdvisoryNumber, entity.AdvisoryNumber);
            entity.EnginerNumber = Pick(dto.EnginerNumber, entity.EnginerNumber);
            entity.EnginerBP = Pick(dto.EnginerBP, entity.EnginerBP);
            entity.StaffOrther = Pick(dto.StaffOrther, entity.StaffOrther);
            entity.CavityRONumber = Pick(dto.CavityRONumber, entity.CavityRONumber);
            entity.CavityBPNumber = Pick(dto.CavityBPNumber, entity.CavityBPNumber);
            entity.CavityParkingNumber = Pick(dto.CavityParkingNumber, entity.CavityParkingNumber);

            entity.CountPaymentGJ = Pick(dto.CountPaymentGJ, entity.CountPaymentGJ);
            entity.CountWarrantyGJ = Pick(dto.CountWarrantyGJ, entity.CountWarrantyGJ);
            entity.CountLocalGJ = Pick(dto.CountLocalGJ, entity.CountLocalGJ);
            entity.CountRepairedGJ = Pick(dto.CountRepairedGJ, entity.CountRepairedGJ);
            entity.CountOtherGJ = Pick(dto.CountOtherGJ, entity.CountOtherGJ);

            entity.CountPaymentBP = Pick(dto.CountPaymentBP, entity.CountPaymentBP);
            entity.CountWarrantyBP = Pick(dto.CountWarrantyBP, entity.CountWarrantyBP);
            entity.CountLocalBP = Pick(dto.CountLocalBP, entity.CountLocalBP);
            entity.CountRepairedBP = Pick(dto.CountRepairedBP, entity.CountRepairedBP);
            entity.CountOrtherBP = Pick(dto.CountOrtherBP, entity.CountOrtherBP);
            entity.CountInsurancePaymentBP = Pick(dto.CountInsurancePaymentBP, entity.CountInsurancePaymentBP);

            entity.AmountGJPayment = Pick(dto.AmountGJPayment, entity.AmountGJPayment);
            entity.AmountGJWarranty = Pick(dto.AmountGJWarranty, entity.AmountGJWarranty);
            entity.AmountGJLocal = Pick(dto.AmountGJLocal, entity.AmountGJLocal);

            entity.AmountBPPayment = Pick(dto.AmountBPPayment, entity.AmountBPPayment);
            entity.AmountBPWarranty = Pick(dto.AmountBPWarranty, entity.AmountBPWarranty);
            entity.AmountBPLocal = Pick(dto.AmountBPLocal, entity.AmountBPLocal);
            entity.AmountBPPaymentInsurance = Pick(dto.AmountBPPaymentInsurance, entity.AmountBPPaymentInsurance);

            entity.AmountPartRO = Pick(dto.AmountPartRO, entity.AmountPartRO);
            entity.AmountPartSO = Pick(dto.AmountPartSO, entity.AmountPartSO);
            entity.AmountOill = Pick(dto.AmountOill, entity.AmountOill);
            entity.AmountServiceGJ = Pick(dto.AmountServiceGJ, entity.AmountServiceGJ);
            entity.AmountServiceBP = Pick(dto.AmountServiceBP, entity.AmountServiceBP);
            entity.HourGJ = Pick(dto.HourGJ, entity.HourGJ);
            entity.HourBP = Pick(dto.HourBP, entity.HourBP);

            await db.SaveChangesAsync();

            if (string.IsNullOrWhiteSpace(entity.AutoID))
            {
                entity.AutoID = string.IsNullOrWhiteSpace(dto.AutoID) ? entity.Id.ToString(CultureInfo.InvariantCulture) : dto.AutoID.Trim();
                await db.SaveChangesAsync();
            }

            await tx.CommitAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            return Results.Ok(new { saved = true, isUpdate, item = ProjectRptKpi(entity, dealers) });
        }
        catch
        {
            await tx.RollbackAsync();
            db.ChangeTracker.Clear();
            return Results.BadRequest(new
            {
                error = dto.Id.HasValue ? "ErrCarSv.Ser_RptKPI_Update" : "ErrCarSv.Ser_RptKPI_Create",
                message = "Không thể lưu báo cáo KPI."
            });
        }
    }

    private static object ProjectRptKpi(RptKpiLegacy k, List<Dealer> dealers)
    {
        var dl = dealers.FirstOrDefault(d => string.Equals(d.DealerCode, k.DealerCode, StringComparison.OrdinalIgnoreCase));
        var empNum = (k.EnginerNumber ?? 0m) + (k.AdvisoryNumber ?? 0m) + (k.EnginerBP ?? 0m) + (k.StaffOrther ?? 0m);
        var cavNum = (k.CavityRONumber ?? 0m) + (k.CavityBPNumber ?? 0m) + (k.CavityParkingNumber ?? 0m);
        var carGJ = (k.CountPaymentGJ ?? 0m) + (k.CountWarrantyGJ ?? 0m) + (k.CountLocalGJ ?? 0m);
        var carBP = (k.CountPaymentBP ?? 0m) + (k.CountWarrantyBP ?? 0m) + (k.CountLocalBP ?? 0m) + (k.CountInsurancePaymentBP ?? 0m);
        var amtGJ = (k.AmountGJPayment ?? 0m) + (k.AmountGJWarranty ?? 0m) + (k.AmountGJLocal ?? 0m);
        var amtBP = (k.AmountBPPayment ?? 0m) + (k.AmountBPWarranty ?? 0m) + (k.AmountBPLocal ?? 0m) + (k.AmountBPPaymentInsurance ?? 0m);
        var amtPart = (k.AmountPartRO ?? 0m) + (k.AmountPartSO ?? 0m) + (k.AmountOill ?? 0m);
        var amtWork = (k.AmountServiceGJ ?? 0m) + (k.AmountServiceBP ?? 0m);
        var hrWork = (k.HourGJ ?? 0m) + (k.HourBP ?? 0m);

        return new
        {
            k.Id,
            autoID = k.AutoID ?? k.Id.ToString(CultureInfo.InvariantCulture),
            dealerCode = k.DealerCode ?? "",
            dealerName = dl?.DealerName ?? k.DealerCode ?? "",
            rptYear = k.RptYear ?? "",
            rptMonth = k.RptMonth ?? "",
            rptMonthText = $"Tháng {k.RptMonth}",
            rptBy = k.RptBy ?? "",
            status = k.Status ?? "1",
            createdDate = k.CreatedDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
            advisoryNumber = k.AdvisoryNumber ?? 0m,
            enginerNumber = k.EnginerNumber ?? 0m,
            enginerBP = k.EnginerBP ?? 0m,
            staffOrther = k.StaffOrther ?? 0m,
            cavityRONumber = k.CavityRONumber ?? 0m,
            cavityBPNumber = k.CavityBPNumber ?? 0m,
            cavityParkingNumber = k.CavityParkingNumber ?? 0m,
            countPaymentGJ = k.CountPaymentGJ ?? 0m,
            countWarrantyGJ = k.CountWarrantyGJ ?? 0m,
            countLocalGJ = k.CountLocalGJ ?? 0m,
            countRepairedGJ = k.CountRepairedGJ ?? 0m,
            countOtherGJ = k.CountOtherGJ ?? 0m,
            countPaymentBP = k.CountPaymentBP ?? 0m,
            countWarrantyBP = k.CountWarrantyBP ?? 0m,
            countLocalBP = k.CountLocalBP ?? 0m,
            countRepairedBP = k.CountRepairedBP ?? 0m,
            countOrtherBP = k.CountOrtherBP ?? 0m,
            countInsurancePaymentBP = k.CountInsurancePaymentBP ?? 0m,
            amountGJPayment = k.AmountGJPayment ?? 0m,
            amountGJWarranty = k.AmountGJWarranty ?? 0m,
            amountGJLocal = k.AmountGJLocal ?? 0m,
            amountBPPayment = k.AmountBPPayment ?? 0m,
            amountBPWarranty = k.AmountBPWarranty ?? 0m,
            amountBPLocal = k.AmountBPLocal ?? 0m,
            amountBPPaymentInsurance = k.AmountBPPaymentInsurance ?? 0m,
            amountPartRO = k.AmountPartRO ?? 0m,
            amountPartSO = k.AmountPartSO ?? 0m,
            amountOill = k.AmountOill ?? 0m,
            amountServiceGJ = k.AmountServiceGJ ?? 0m,
            amountServiceBP = k.AmountServiceBP ?? 0m,
            hourGJ = k.HourGJ ?? 0m,
            hourBP = k.HourBP ?? 0m,
            // Các cột tổng hợp tương đương SQL RptKPIGetWithParams
            employeeNumber = empNum,
            cavityNumber = cavNum,
            countCarGJ = carGJ,
            countCarBP = carBP,
            countCarService = carGJ + carBP,
            amountGJ = amtGJ,
            amountBP = amtBP,
            amountService = amtGJ + amtBP,
            amountPart = amtPart,
            amountWork = amtWork,
            hourWork = hrWork
        };
    }

    private static string NormalizeFlag(string? value)
        => string.Equals(value?.Trim(), "0", StringComparison.OrdinalIgnoreCase) ? "0" : "1";

    private static string NormalizePlate(string? s)
        => string.IsNullOrWhiteSpace(s) ? "" : s.Trim().Replace(" ", "").Replace(".", "").Replace("-", "").Replace("_", "");

    private static string NormalizeMonth(string? month)
    {
        var m = (month ?? "").Trim();
        return m.Length == 1 ? "0" + m : m;
    }

    private static string FirstNonEmpty(params string?[] vals)
    {
        foreach (var v in vals)
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
        return "";
    }

    private static bool TryParseDate(string? s, out DateTime dt)
    {
        dt = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        return DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)
            || DateTime.TryParse(s.Trim(), out dt);
    }

    private static string GetActor(ClaimsPrincipal user)
        => user.FindFirst("name")?.Value
        ?? user.FindFirst(ClaimTypes.Name)?.Value
        ?? user.FindFirst("sub")?.Value
        ?? user.FindFirst(ClaimTypes.NameIdentifier)?.Value
        ?? "system";

    private static string CsvCell(string? s)
    {
        var v = s ?? "";
        return (v.Contains(',') || v.Contains('"') || v.Contains('\n') || v.Contains('\r'))
            ? "\"" + v.Replace("\"", "\"\"") + "\""
            : v;
    }

    private static IResult CsvUtf8(string fileName, string content)
    {
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(content)).ToArray();
        return Results.File(bytes, "text/csv; charset=utf-8", fileName);
    }
}

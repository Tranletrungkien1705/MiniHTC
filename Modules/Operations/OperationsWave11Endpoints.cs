using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// MiniHTC Wave 11 Turbo — Cụm 14 màn hình Operations / Common / Utility / Popup / Support còn lại trên master (0 dòng sửa Program.cs):
/// 1. 2010.HTC TERP.HTCClient/Views/Sales/FrmPopupSelectedModel.cs (Popup chọn nhiều Model & preset)
/// 2. 2010.HTC TERP.HTCClient/Views/Sales/FrmPopupSelectedInvoice.cs (Popup chọn xuất Excel Hóa đơn nhà máy / chuyển tiếp)
/// 3. 2010.HTC TERP.HTCClient/Views/Support/FrmSearchForUpdateDlvStartDate.cs (Tìm & cập nhật Ngày bắt đầu giao BBGN)
/// 4. 2010.HTC TERP.HTCClient/Views/Support/FrmSupportDlr_Contract_UpdateSalesType.cs (Hỗ trợ cập nhật Kiểu bán lẻ Hợp đồng ĐL)
/// 5. 2010.HTC TERP.HTCClient/Views/Sales/Redeem/FrmSearchVinForRDInvoice.cs (Popup tìm VIN đề nghị giao hóa đơn thu hồi)
/// 6. 2010.HTC TERP.HTCClient/Views/SalesDealer/FrmUpdateDeal.cs (Popup điều hướng sửa nhanh Giao dịch bán lẻ)
/// 7. 2010.HTC TERP.HTCClientCommon/Views/Common/FrmErrorMessage.cs + FrmProgress.cs (Chẩn đoán lỗi & tiến trình tác vụ)
/// 8. 2021.1.TCMotor V20/TERP.HTCServiceClient/Views/PartOrder/FrmShareDealer.cs (Chia sẻ phụ tùng tồn kho giữa đại lý)
/// 9. 2021.1.TCMotor V20/TERP.HTCServiceClient/Views/SendEmail/FrmSendEmailSetAutoSend.cs (Đặt lịch giờ gửi Email tự động)
/// 10. 2021.1.TCMotor V20/TERP.HTCServiceClient/Views/Services/FrmUpdateImage.cs (Chuẩn hóa đường dẫn ảnh đính kèm RO)
/// 11. 2021.1.TCMotor V20/TERP.HTCServiceClient/Views/Services/FrmMessageBoxUpdateStatusRO.cs (Popup xác nhận cập nhật trạng thái RO)
/// 12. 2021.1.TCMotor V20/TERP.HTCServiceClient/Views/ExcelUtil/FrmImportExcel.cs (Tiện ích Import Excel/CSV danh mục & phụ tùng)
/// 13. 2021.1.TCMotor V20/TERP.HTCServiceClient/Views/Services/FrmPrint_RepairRO.cs + FrmPrintQuotationReport.cs (Chọn mẫu in RO & Báo giá)
/// 14. 2021.1.TCMotor V20/TERP.HTCServiceClient/Views/Warranty/FrmWRptPrintOption.cs + FrmTimeFinishTrackingProgress.cs (Tùy chọn in BH & theo dõi TG sửa)
/// </summary>
public static class OperationsWave11Endpoints
{
    private static string Actor(ClaimsPrincipal user) =>
        user.Identity?.Name ?? user.FindFirst("email")?.Value ?? user.FindFirst("sub")?.Value ?? "system";

    private static string EscapeLikePattern(string raw)
    {
        var escaped = (raw ?? "").Trim()
            .Replace("\\", "\\\\")
            .Replace("%", "\\%")
            .Replace("_", "\\_");
        return "%" + escaped + "%";
    }

    private static DateTime? TryParseDate(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var raw = s.Trim();
        string[] fmts = { "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "dd/MM/yyyy", "dd/MM/yyyy HH:mm:ss", "yyyy-MM" };
        if (DateTime.TryParseExact(raw, fmts, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return d;
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
            return d;
        return null;
    }

    private static string CsvEscape(object? v)
    {
        var s = v?.ToString() ?? "";
        if (s.Contains('"') || s.Contains(',') || s.Contains('\n') || s.Contains('\r'))
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }

    internal static async Task<(string? DealerCode, bool IsHtc)> ResolveHtcScopeAsync(AppDbContext db, Guid orgId, ClaimsPrincipal principal)
    {
        var candidates = new[]
            {
                principal.FindFirst("sub")?.Value,
                principal.FindFirst(ClaimTypes.NameIdentifier)?.Value,
                principal.FindFirst("preferred_username")?.Value,
                principal.FindFirst("email")?.Value,
                principal.FindFirst(ClaimTypes.Email)?.Value,
                principal.Identity?.Name
            }
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!.Trim().ToUpperInvariant())
            .Distinct()
            .ToList();

        if (candidates.Count == 0) return (null, true);
        var user = await db.SysUsers.AsNoTracking()
            .FirstOrDefaultAsync(u => u.OrgId == orgId && candidates.Contains(u.UserCode.ToUpper()));
        if (user is null)
        {
            var claimDealer = (principal.FindFirst("dealerCode")?.Value
                ?? principal.FindFirst("dealer_code")?.Value
                ?? principal.FindFirst("DealerCode")?.Value
                ?? "").Trim();
            if (claimDealer.Length > 0 && !string.Equals(claimDealer, "HTC", StringComparison.OrdinalIgnoreCase) && !string.Equals(claimDealer, "HTC.PUBLIC", StringComparison.OrdinalIgnoreCase))
                return (claimDealer.ToUpperInvariant(), false);
            return (null, true);
        }
        if (string.Equals(user.FlagSysAdmin, "1", StringComparison.OrdinalIgnoreCase))
            return (null, true);
        var dc = (user.DealerCode ?? "").Trim();
        if (dc.Length == 0 || string.Equals(dc, "HTC", StringComparison.OrdinalIgnoreCase) || string.Equals(dc, "HTC.PUBLIC", StringComparison.OrdinalIgnoreCase))
            return (null, true);
        var dealer = await db.Dealers.AsNoTracking()
            .FirstOrDefaultAsync(d => d.OrgId == orgId && d.DealerCode.ToUpper() == dc.ToUpperInvariant());
        if (dealer is not null && string.Equals(dealer.FlagDirect, "1", StringComparison.OrdinalIgnoreCase))
            return (null, true);
        return (dc.ToUpperInvariant(), false);
    }

    private static IResult ForbiddenDealer(
        string error = "ErrHTC.CommonAppData_MstDealerCannotUpdate",
        string message = "Không được phép thao tác dữ liệu của đại lý khác.") =>
        Results.Json(new { error, message }, statusCode: StatusCodes.Status403Forbidden);

    private static async Task UpsertConfigAsync(AppDbContext db, Guid orgId, string key, string value, string? desc)
    {
        var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == orgId && c.ConfigKey == key);
        if (row is null)
        {
            db.Configs.Add(new SysConfig
            {
                OrgId = orgId,
                ConfigKey = key,
                ConfigValue = value,
                Description = desc,
                UpdatedAt = DateTime.Now
            });
        }
        else
        {
            row.ConfigValue = value;
            if (desc is not null) row.Description = desc;
            row.UpdatedAt = DateTime.Now;
        }
    }

    private static void LogSessionAction(AppDbContext db, Guid orgId, string prefix, string svc, string fn, string info, ClaimsPrincipal principal)
    {
        var now = DateTime.Now;
        db.SysSessionHists.Add(new SysSessionHist
        {
            OrgId = orgId,
            SessionId = $"{prefix}-{now:yyyyMMdd.HHmmss.ffffff}",
            RootSvCode = svc,
            RootUserCode = Actor(principal),
            ServiceCode = svc,
            UserCode = Actor(principal),
            FunctionName = fn,
            LanguageCode = "vi",
            DateTimeLogin = now,
            InfoInternal = info,
            CreatedDateTime = now,
            CreatedBy = Actor(principal),
            LogLUDateTime = now,
            LogLUBy = Actor(principal)
        });
    }

    public static WebApplication MapOperationsWave11Endpoints(this WebApplication app)
    {
        // =====================================================================
        // 1. FrmPopupSelectedModel — Popup chọn nhiều Model & lưu preset
        // =====================================================================
        app.MapGet("/api/ops/w11/popup-selected-model", async (
            string? q, string? flagActive, AppDbContext db, ITenantContext t) =>
        {
            var query = db.CarModelStds.AsNoTracking().Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                query = query.Where(m => m.FlagActive == fa);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(m =>
                    EF.Functions.Like(m.ModelCode, pat, "\\") ||
                    EF.Functions.Like(m.ModelName, pat, "\\"));
            }

            var models = await query.OrderBy(m => m.ModelCode)
                .Select(m => new
                {
                    m.ModelCode,
                    m.ModelName,
                    m.SegmentType,
                    m.FlagActive,
                    m.Remark
                }).ToListAsync();

            var cfg = await db.Configs.AsNoTracking()
                .FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == "OPS_W11_SELECTED_MODELS");
            var selectedCodes = new List<string>();
            if (cfg is not null && !string.IsNullOrWhiteSpace(cfg.ConfigValue))
            {
                try { selectedCodes = JsonSerializer.Deserialize<List<string>>(cfg.ConfigValue) ?? new(); }
                catch { selectedCodes = cfg.ConfigValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(); }
            }

            return Results.Ok(new
            {
                count = models.Count,
                selectedCodes,
                description = cfg?.Description ?? "Preset chọn nhiều Model (FrmPopupSelectedModel)",
                items = models
            });
        }).RequireAuthorization();

        app.MapPut("/api/ops/w11/popup-selected-model/preset", async (
            W11SelectedModelPresetDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var cfg = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == "OPS_W11_SELECTED_MODELS");
            List<string> nextCodes;
            if (dto.ModelCodes is not null)
            {
                nextCodes = dto.ModelCodes
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Select(x => x.Trim().ToUpperInvariant())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (nextCodes.Count > 0)
                {
                    var validCodes = await db.CarModelStds.AsNoTracking()
                        .Where(m => m.OrgId == t.OrgId && nextCodes.Contains(m.ModelCode.ToUpper()))
                        .Select(m => m.ModelCode.ToUpper())
                        .ToListAsync();
                    var missing = nextCodes.Where(c => !validCodes.Contains(c, StringComparer.OrdinalIgnoreCase)).ToList();
                    if (missing.Count > 0)
                        return Results.BadRequest(new
                        {
                            error = "ErrHTC.CommonSaveMasterData_SpecialRecheck",
                            missingModels = missing,
                            message = $"Không tìm thấy mã Model: {string.Join(", ", missing)}"
                        });
                }
            }
            else if (cfg is not null && !string.IsNullOrWhiteSpace(cfg.ConfigValue))
            {
                try { nextCodes = JsonSerializer.Deserialize<List<string>>(cfg.ConfigValue) ?? new(); }
                catch { nextCodes = new(); }
            }
            else
            {
                nextCodes = new();
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var desc = dto.Description ?? cfg?.Description ?? "Preset chọn nhiều Model (FrmPopupSelectedModel)";
                await UpsertConfigAsync(db, t.OrgId, "OPS_W11_SELECTED_MODELS", JsonSerializer.Serialize(nextCodes), desc);
                LogSessionAction(db, t.OrgId, "W11-MDL", "WS_HTC", "FrmPopupSelectedModel", $"Count={nextCodes.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { selectedCodes = nextCodes, count = nextCodes.Count, description = desc });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w11/popup-selected-model/preset", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var cfg = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == "OPS_W11_SELECTED_MODELS");
                if (cfg is not null) db.Configs.Remove(cfg);
                LogSessionAction(db, t.OrgId, "W11-MDL-DEL", "WS_HTC", "FrmPopupSelectedModel", "Cleared", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { cleared = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 2. FrmPopupSelectedInvoice — Popup chọn nguồn xuất Excel hóa đơn
        // =====================================================================
        app.MapGet("/api/ops/w11/popup-selected-invoice", async (
            int? flagInvoice, string? vin, string? dealerCode, string? export,
            int? page, int? pageSize, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var mode = flagInvoice ?? 1;
            if (mode is not (1 or 2))
                return Results.BadRequest(new
                {
                    error = "ErrHTC.CommonSaveMasterData_SpecialRecheck",
                    message = "Loại xuất hóa đơn chỉ nhận 1 (Hóa đơn nhà máy) hoặc 2 (Hóa đơn chuyển tiếp)."
                });

            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var q = db.CarVinMasters.AsNoTracking().Where(c => c.OrgId == t.OrgId);
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
                q = q.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == userDealer);
            else if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == dc);
            }

            if (mode == 1)
                q = q.Where(c => c.InvoiceNoFactory != null && c.InvoiceNoFactory != "");
            else
                q = q.Where(c => c.InvoiceNoTransferred != null && c.InvoiceNoTransferred != "");

            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = EscapeLikePattern(vin.ToUpperInvariant());
                q = q.Where(c => EF.Functions.Like(c.VIN, pat, "\\"));
            }

            var ordered = q.OrderByDescending(c => c.CreatedDate).ThenBy(c => c.VIN)
                .Select(c => new
                {
                    c.CarId,
                    c.VIN,
                    c.ModelCode,
                    c.SpecCode,
                    c.ColorCode,
                    c.DealerCode,
                    c.InvoiceNoFactory,
                    c.InvoiceFactoryDate,
                    c.InvoiceNoTransferred,
                    c.InvoiceTransferredDate,
                    c.FlagInvoiceAdj,
                    invoiceType = mode == 1 ? "FACTORY" : "TRANSFERRED"
                });

            if (string.Equals(export, "csv", StringComparison.OrdinalIgnoreCase))
            {
                var allRows = await ordered.AsNoTracking().ToListAsync();
                var sb = new StringBuilder();
                sb.AppendLine("CarId,VIN,ModelCode,SpecCode,ColorCode,DealerCode,InvoiceNoFactory,InvoiceFactoryDate,InvoiceNoTransferred,InvoiceTransferredDate,InvoiceType");
                foreach (var r in allRows)
                {
                    sb.AppendLine(string.Join(",",
                        CsvEscape(r.CarId), CsvEscape(r.VIN), CsvEscape(r.ModelCode), CsvEscape(r.SpecCode),
                        CsvEscape(r.ColorCode), CsvEscape(r.DealerCode), CsvEscape(r.InvoiceNoFactory),
                        CsvEscape(r.InvoiceFactoryDate?.ToString("yyyy-MM-dd")),
                        CsvEscape(r.InvoiceNoTransferred),
                        CsvEscape(r.InvoiceTransferredDate?.ToString("yyyy-MM-dd")),
                        CsvEscape(r.invoiceType)));
                }
                var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
                return Results.File(bytes, "text/csv; charset=utf-8", $"selected_invoice_mode_{mode}.csv");
            }

            var total = await ordered.CountAsync();
            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = await ordered.Skip((p - 1) * ps).Take(ps).AsNoTracking().ToListAsync();
            return Results.Ok(new { flagInvoice = mode, total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w11/popup-selected-invoice/select", async (
            W11SelectInvoiceDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            if (dto.FlagExcelGet is not (1 or 2))
                return Results.BadRequest(new
                {
                    error = "ErrHTC.CommonSaveMasterData_SpecialRecheck",
                    message = "FlagExcelGet phải là 1 (Hóa đơn nhà máy) hoặc 2 (Hóa đơn chuyển tiếp)."
                });
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var label = dto.FlagExcelGet == 1 ? "Hóa đơn nhà máy" : "Hóa đơn chuyển tiếp";
                await UpsertConfigAsync(db, t.OrgId, "OPS_W11_LAST_INVOICE_EXPORT", dto.FlagExcelGet.ToString(CultureInfo.InvariantCulture), label);
                LogSessionAction(db, t.OrgId, "W11-INV", "WS_HTC", "FrmPopupSelectedInvoice", $"FlagExcelGet={dto.FlagExcelGet}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { flagExcelGet = dto.FlagExcelGet, label });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 3. FrmSearchForUpdateDlvStartDate — Tìm & cập nhật ngày xuất BBGN
        // =====================================================================
        app.MapGet("/api/ops/w11/search-update-dlv-startdate", async (
            string? dlvMnNo, string? vin, string? carId, string? deliveryOrderNo,
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            if (string.IsNullOrWhiteSpace(dlvMnNo))
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Support_Sto_DlvMinutes_UpdateDlvStartDateAndDeliveryOutDate_DlvMnNoNotExist",
                    message = "Chưa nhập Số BBGN!"
                });

            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var keyMn = dlvMnNo.Trim().ToUpperInvariant();
            var mQuery = db.TranspDlvConfirms.AsNoTracking()
                .Where(m => m.OrgId == t.OrgId && m.DlvMinutesNo.ToUpper() == keyMn);
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
                mQuery = mQuery.Where(m => m.DealerCode != null && m.DealerCode.ToUpper() == userDealer);
            if (!string.IsNullOrWhiteSpace(deliveryOrderNo))
            {
                var doPat = EscapeLikePattern(deliveryOrderNo.ToUpperInvariant());
                mQuery = mQuery.Where(m => m.DeliveryOrderNo != null && EF.Functions.Like(m.DeliveryOrderNo.ToUpper(), doPat, "\\"));
            }

            var headers = await mQuery.AsNoTracking().ToListAsync();
            if (headers.Count == 0)
                return Results.Ok(new { count = 0, items = Array.Empty<object>(), history = Array.Empty<object>() });

            var headerIds = headers.Select(h => h.Id).ToList();
            var cars = await db.TranspDlvConfirmCars.AsNoTracking()
                .Where(c => c.OrgId == t.OrgId && headerIds.Contains(c.TranspDlvConfirmId))
                .ToListAsync();

            var vins = cars.Select(c => c.VIN).Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var vinMap = (await db.CarVinMasters.AsNoTracking()
                .Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN))
                .Select(v => new { v.VIN, v.CarId, v.ModelCode })
                .ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var doCarRows = await (from d in db.DeliveryOrderCars.AsNoTracking().Where(d => d.OrgId == t.OrgId)
                                 join o in db.DeliveryOrders.AsNoTracking().Where(o => o.OrgId == t.OrgId) on d.DoId equals o.Id
                                 where (d.DeliveryVIN != null && vins.Contains(d.DeliveryVIN)) || vins.Contains(d.Vin)
                                 select new { d, o.DoNo }).ToListAsync();
            var doCarByOrderVin = doCarRows
                .GroupBy(x => $"{(x.DoNo ?? "").Trim().ToUpperInvariant()}|{(x.d.DeliveryVIN ?? x.d.Vin).Trim().ToUpperInvariant()}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().d, StringComparer.OrdinalIgnoreCase);

            var vinFilter = (vin ?? "").Trim().ToUpperInvariant();
            var carIdFilter = (carId ?? "").Trim().ToUpperInvariant();

            var items = new List<object>();
            foreach (var h in headers)
            {
                var hCars = cars.Where(c => c.TranspDlvConfirmId == h.Id).ToList();
                foreach (var c in hCars)
                {
                    vinMap.TryGetValue(c.VIN, out var vm);
                    doCarByOrderVin.TryGetValue($"{(h.DeliveryOrderNo ?? "").Trim().ToUpperInvariant()}|{c.VIN.Trim().ToUpperInvariant()}", out var doc);
                    var resolvedCarId = vm?.CarId ?? doc?.CarId ?? "";
                    if (vinFilter.Length > 0 && !c.VIN.Contains(vinFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    if (carIdFilter.Length > 0 && !resolvedCarId.Contains(carIdFilter, StringComparison.OrdinalIgnoreCase)) continue;

                    items.Add(new
                    {
                        dlvMnNo = h.DlvMinutesNo,
                        carId = resolvedCarId,
                        vin = c.VIN,
                        modelCode = c.ModelCode ?? vm?.ModelCode ?? "",
                        dealerCode = h.DealerCode,
                        deliveryOrderNo = h.DeliveryOrderNo ?? "",
                        fDlvMnStatus = h.FDlvMnStatus,
                        tDlvMnStatus = h.TDlvMnStatus,
                        dlvStartDate = c.DlvStartDate ?? h.DlvStartDate,
                        deliveryOutDate = doc?.DeliveryOutDate
                    });
                }
            }

            var histQuery = db.DlvMinutesUpdDateHiss.AsNoTracking()
                .Where(x => x.OrgId == t.OrgId && x.DlvMnNo != null && x.DlvMnNo.ToUpper() == keyMn);
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.Trim().ToUpperInvariant();
                histQuery = histQuery.Where(x => db.TranspDlvConfirms.Any(m =>
                    m.OrgId == t.OrgId && m.DlvMinutesNo.ToUpper() == (x.DlvMnNo ?? "").ToUpper() && m.DealerCode.ToUpper() == udc));
            }
            var history = await histQuery
                .OrderByDescending(x => x.UpdDTime)
                .Take(50)
                .AsNoTracking().ToListAsync();

            return Results.Ok(new { count = items.Count, items, history });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w11/search-update-dlv-startdate/apply", async (
            W11UpdateDlvStartDateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DlvMnNo) && !string.IsNullOrWhiteSpace(r.Vin)).ToList();
            if (rows.Count == 0)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Support_Sto_DlvMinutes_UpdateDlvStartDateAndDeliveryOutDate",
                    message = "Chưa chọn xe cần cập nhật ngày bắt đầu giao!"
                });

            var newDate = TryParseDate(dto.NewDlvStartDate);
            if (newDate is null)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Sto_DlvMinutes_Create_InvalidDlvStartDate",
                    message = "Ngày bắt đầu giao mới không hợp lệ."
                });

            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var who = Actor(principal);
                var now = DateTime.Now;
                var updated = 0;

                foreach (var r in rows)
                {
                    var mnNo = r.DlvMnNo!.Trim().ToUpperInvariant();
                    var vinKey = r.Vin!.Trim().ToUpperInvariant();
                    var mn = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo.ToUpper() == mnNo);
                    if (mn is null)
                    {
                        await tx.RollbackAsync();
                        return Results.BadRequest(new
                        {
                            error = "ErrHTC.Support_Sto_DlvMinutes_UpdateDlvStartDateAndDeliveryOutDate_DlvMnNoNotExist",
                            dlvMnNo = mnNo
                        });
                    }

                    if (!isHtc && !string.Equals(mn.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase))
                    {
                        await tx.RollbackAsync();
                        return ForbiddenDealer();
                    }

                    if (!string.Equals(mn.FDlvMnStatus, "A", StringComparison.OrdinalIgnoreCase))
                    {
                        await tx.RollbackAsync();
                        return Results.BadRequest(new
                        {
                            error = "ErrHTC.Support_Sto_DlvMinutes_UpdateDlvStartDateAndDeliveryOutDate_FDlvMnStatusInvalid",
                            dlvMnNo = mn.DlvMinutesNo,
                            fDlvMnStatus = mn.FDlvMnStatus,
                            message = $"Biên bản {mn.DlvMinutesNo} chưa duyệt phía giao (FDlvMnStatus phải là 'A')."
                        });
                    }

                    if (mn.TDlvMnStatus is not ("A" or "P"))
                    {
                        await tx.RollbackAsync();
                        return Results.BadRequest(new
                        {
                            error = "ErrHTC.Support_Sto_DlvMinutes_UpdateDlvStartDateAndDeliveryOutDate_TDlvMnStatusInvalid",
                            dlvMnNo = mn.DlvMinutesNo,
                            tDlvMnStatus = mn.TDlvMnStatus,
                            message = $"Trạng thái phía nhận của biên bản {mn.DlvMinutesNo} không hợp lệ (chỉ nhận 'A' hoặc 'P')."
                        });
                    }

                    var mnDoNo = (mn.DeliveryOrderNo ?? "").Trim().ToUpperInvariant();
                    if (mnDoNo.Length == 0)
                    {
                        await tx.RollbackAsync();
                        return Results.BadRequest(new
                        {
                            error = "ErrHTC.Support_Sto_DlvMinutes_UpdateDlvStartDateAndDeliveryOutDate_DeliveryOrderNoNotExist",
                            dlvMnNo = mn.DlvMinutesNo,
                            message = $"Biên bản {mn.DlvMinutesNo} chưa gắn số lệnh xuất xe (DeliveryOrderNo)."
                        });
                    }

                    var doCar = await (from d in db.DeliveryOrderCars
                                       join o in db.DeliveryOrders on d.DoId equals o.Id
                                       where d.OrgId == t.OrgId && o.OrgId == t.OrgId
                                           && o.DoNo.ToUpper() == mnDoNo
                                           && ((d.DeliveryVIN != null && d.DeliveryVIN.ToUpper() == vinKey) || d.Vin.ToUpper() == vinKey)
                                       select d).FirstOrDefaultAsync();
                    if (doCar is null)
                    {
                        await tx.RollbackAsync();
                        return Results.BadRequest(new
                        {
                            error = "ErrHTC.Support_Sto_DlvMinutes_UpdateDlvStartDateAndDeliveryOutDate_DeliveryOrderNoNotExist",
                            dlvMnNo = mn.DlvMinutesNo,
                            deliveryOrderNo = mn.DeliveryOrderNo,
                            vin = vinKey,
                            message = $"Không tìm thấy xe {vinKey} thuộc lệnh xuất xe {mn.DeliveryOrderNo}."
                        });
                    }

                    var carRow = await db.TranspDlvConfirmCars.FirstOrDefaultAsync(x =>
                        x.OrgId == t.OrgId && x.TranspDlvConfirmId == mn.Id && x.VIN.ToUpper() == vinKey);
                    var oldStart = carRow?.DlvStartDate ?? mn.DlvStartDate;
                    if (carRow is not null) carRow.DlvStartDate = newDate;
                    mn.DlvStartDate = newDate;
                    mn.LogLUDateTime = now;
                    mn.LogLUBy = who;

                    var oldOut = doCar.DeliveryOutDate;
                    doCar.DeliveryOutDate = newDate;
                    doCar.LogLUDateTime = now;
                    doCar.LogLUBy = who;

                    db.DlvMinutesUpdDateHiss.Add(new DlvMinutesUpdDateHis
                    {
                        OrgId = t.OrgId,
                        DlvMnNo = mn.DlvMinutesNo,
                        DeliveryOrderNo = mn.DeliveryOrderNo,
                        VIN = vinKey,
                        DlvStartDateOld = oldStart,
                        DlvStartDateNew = newDate,
                        DeliveryOutDateOld = oldOut,
                        DeliveryOutDateNew = newDate,
                        UpdDTime = now,
                        UpdBy = who
                    });
                    updated++;
                }

                LogSessionAction(db, t.OrgId, "W11-DLVDT", "WS_HTC", "FrmSearchForUpdateDlvStartDate", $"Updated={updated};Date={newDate:yyyy-MM-dd}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { updated, newDlvStartDate = newDate.Value.ToString("yyyy-MM-dd") });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 4. FrmSupportDlr_Contract_UpdateSalesType — Cập nhật kiểu bán lẻ HĐ
        // =====================================================================
        app.MapGet("/api/ops/w11/support-dlr-contract-salestype", async (
            string? dlrContractNo, string? dealerCode, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);

            var salesTypes = await db.MstDealerSalesTypes.AsNoTracking()
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.SalesType)
                .Select(s => new { s.SalesType, s.SalesTypeName, s.SalesTypeNameVN })
                .ToListAsync();

            var stNameMap = salesTypes.ToDictionary(s => s.SalesType, s => s.SalesTypeNameVN ?? s.SalesTypeName ?? s.SalesType, StringComparer.OrdinalIgnoreCase);

            var cQuery = db.DlrContracts.AsNoTracking().Where(c => c.OrgId == t.OrgId);
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
                cQuery = cQuery.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == userDealer);
            else if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                cQuery = cQuery.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(dlrContractNo))
            {
                var pat = EscapeLikePattern(dlrContractNo.ToUpperInvariant());
                cQuery = cQuery.Where(c => EF.Functions.Like(c.DlrContractNo.ToUpper(), pat, "\\"));
            }

            var contracts = (await cQuery.OrderByDescending(c => c.CreatedDate).Take(200).AsNoTracking().ToListAsync())
                .Select(c => new
                {
                    c.DlrContractNo,
                    c.DealerCode,
                    c.CustomerName,
                    c.SalesType,
                    salesTypeNameVN = stNameMap.TryGetValue(c.SalesType ?? "", out var n) ? n : c.SalesType,
                    c.Status,
                    c.ContractDate
                }).ToList();

            var histQuery = from h in db.DlrContractUpdSalesTypeHiss.AsNoTracking().Where(h => h.OrgId == t.OrgId)
                            join c in db.DlrContracts.AsNoTracking().Where(c => c.OrgId == t.OrgId)
                                on h.DlrContractNo.ToUpper() equals c.DlrContractNo.ToUpper()
                            select new { h, c.DealerCode };
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.Trim().ToUpperInvariant();
                histQuery = histQuery.Where(x => x.DealerCode != null && x.DealerCode.ToUpper() == udc);
            }
            else if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                histQuery = histQuery.Where(x => x.DealerCode != null && x.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(dlrContractNo))
            {
                var pat = EscapeLikePattern(dlrContractNo.ToUpperInvariant());
                histQuery = histQuery.Where(x => EF.Functions.Like(x.h.DlrContractNo.ToUpper(), pat, "\\"));
            }

            var history = await histQuery
                .OrderByDescending(x => x.h.UpdDTime)
                .Select(x => x.h)
                .Take(30)
                .ToListAsync();

            return Results.Ok(new { salesTypes, count = contracts.Count, items = contracts, history });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w11/support-dlr-contract-salestype/apply", async (
            W11UpdateContractSalesTypeDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DlrContractNo)).ToList();
            if (rows.Count == 0)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Support_Dlr_Contract_UpdateSalesType_TableBlank",
                    message = "Không có dữ liệu được thay đổi"
                });

            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var who = Actor(principal);
                var now = DateTime.Now;
                var updated = 0;

                foreach (var r in rows)
                {
                    var no = r.DlrContractNo!.Trim().ToUpperInvariant();
                    var newSt = (r.SalesTypeNew ?? "").Trim().ToUpperInvariant();
                    if (newSt.Length == 0)
                    {
                        await tx.RollbackAsync();
                        return Results.BadRequest(new
                        {
                            error = "ErrHTC.Support_Dlr_Contract_UpdateSalesType_SalesTypeNotExist",
                            dlrContractNo = no,
                            message = "Kiểu bán lẻ mới không được rỗng."
                        });
                    }

                    var contract = await db.DlrContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DlrContractNo.ToUpper() == no);
                    if (contract is null)
                    {
                        await tx.RollbackAsync();
                        return Results.BadRequest(new
                        {
                            error = "ErrHTC.Support_Dlr_Contract_UpdateSalesType_DlrContractNoNotExist",
                            dlrContractNo = no,
                            message = $"Không tìm thấy hợp đồng đại lý {no}."
                        });
                    }

                    if (!isHtc && !string.Equals(contract.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase))
                    {
                        await tx.RollbackAsync();
                        return ForbiddenDealer();
                    }

                    // Nguồn Support_Dlr_Contract_UpdateSalesType kiểm tồn tại SalesType trong Mst_DealerSalesType
                    var stExists = await db.MstDealerSalesTypes.AnyAsync(s => s.OrgId == t.OrgId && s.SalesType.ToUpper() == newSt);
                    if (!stExists)
                    {
                        await tx.RollbackAsync();
                        return Results.BadRequest(new
                        {
                            error = "ErrHTC.Support_Dlr_Contract_UpdateSalesType_SalesTypeNotExist",
                            salesType = newSt,
                            message = $"Kiểu bán lẻ {newSt} không tồn tại."
                        });
                    }

                    var oldSt = contract.SalesType ?? "";
                    contract.SalesType = newSt;
                    contract.LogLUDateTime = now;
                    contract.LogLUBy = who;

                    db.DlrContractUpdSalesTypeHiss.Add(new DlrContractUpdSalesTypeHis
                    {
                        OrgId = t.OrgId,
                        DlrContractNo = contract.DlrContractNo,
                        SalesTypeOld = oldSt,
                        SalesTypeNew = newSt,
                        UpdDTime = now,
                        UpdBy = who
                    });
                    updated++;
                }

                LogSessionAction(db, t.OrgId, "W11-ST", "WS_HTC", "FrmSupportDlr_Contract_UpdateSalesType", $"Updated={updated}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { updated, message = "Lưu Thành công!" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 5. FrmSearchVinForRDInvoice — Popup tìm VIN đề nghị giao hóa đơn thu hồi
        // =====================================================================
        app.MapGet("/api/ops/w11/search-vin-rd-invoice", async (
            string? vin, string? docReqDateFrom, string? docReqDateTo, string? typeRDReqIv,
            string? export, int? page, int? pageSize,
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var dFrom = TryParseDate(docReqDateFrom);
            var dTo = TryParseDate(docReqDateTo);

            var vinQuery = db.CarVinMasters.AsNoTracking().Where(c =>
                c.OrgId == t.OrgId &&
                c.FlagActive == "1" &&
                c.MortageBankCode == "HTC.HO" &&
                c.RedeemDate != null &&
                c.MortageEndDate == null &&
                c.DocumentsStatus == "A");
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.Trim().ToUpperInvariant();
                vinQuery = vinQuery.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == udc);
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = EscapeLikePattern(vin.ToUpperInvariant());
                vinQuery = vinQuery.Where(c => EF.Functions.Like(c.VIN, pat, "\\"));
            }

            var vins = await vinQuery.OrderByDescending(c => c.CreatedDate).AsNoTracking().ToListAsync();

            // INNER JOIN DocReqCars (DRDtlStatus == "A2") + DocReqs (Status not in ("R","C"))
            var docPairs = await (from dc in db.DocReqCars.AsNoTracking()
                                  join dh in db.DocReqs.AsNoTracking() on dc.DocReqId equals dh.Id
                                  where dc.OrgId == t.OrgId && dh.OrgId == t.OrgId
                                      && dc.DRDtlStatus == "A2"
                                      && dh.Status != "R" && dh.Status != "C"
                                  select new { dc, dh }).ToListAsync();

            // Loại ngược VIN đã nằm trong ReqInvoiceDtls (RDReqIvDtlStatus not in ("R","C"))
            var excludedVinList = await db.ReqInvoiceDtls.AsNoTracking()
                .Where(x => x.OrgId == t.OrgId && x.RDReqIvDtlStatus != "R" && x.RDReqIvDtlStatus != "C")
                .Select(x => x.VIN)
                .ToListAsync();
            var excludedVins = new HashSet<string>(
                excludedVinList.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()),
                StringComparer.OrdinalIgnoreCase);

            var modelMap = (await db.CarModelStds.AsNoTracking().Where(m => m.OrgId == t.OrgId).ToListAsync())
                .Where(m => !string.IsNullOrEmpty(m.ModelCode))
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().ModelName, StringComparer.OrdinalIgnoreCase);

            var specMap = (await db.CarSpecs.AsNoTracking().Where(s => s.OrgId == t.OrgId).ToListAsync())
                .Where(s => !string.IsNullOrEmpty(s.SpecCode))
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SpecDesc, StringComparer.OrdinalIgnoreCase);

            var grtDtlMap = (await db.BankGuaranteeDtls.AsNoTracking()
                .Where(g => g.OrgId == t.OrgId && g.GuaranteeDetailStatus != "C" && g.GuaranteeDetailStatus != "R")
                .ToListAsync())
                .Where(g => !string.IsNullOrEmpty(g.VIN))
                .GroupBy(g => g.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var grtHeaderMap = (await db.BankGuarantees.AsNoTracking().Where(g => g.OrgId == t.OrgId).ToListAsync())
                .ToDictionary(g => g.Id);

            var docByVin = docPairs.Where(p => !string.IsNullOrWhiteSpace(p.dc.Vin))
                .GroupBy(p => p.dc.Vin!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var filtered = new List<W11RdInvoiceRow>();
            foreach (var c in vins)
            {
                var vinKey = c.VIN ?? "";
                if (vinKey.Length == 0 || excludedVins.Contains(vinKey)) continue;
                if (!docByVin.TryGetValue(vinKey, out var docPair)) continue;
                var dc = docPair.dc;
                var dh = docPair.dh;

                var docDate = c.DocDeliveryReqDate;
                if (dFrom.HasValue && (!docDate.HasValue || docDate.Value.Date < dFrom.Value.Date)) continue;
                if (dTo.HasValue && (!docDate.HasValue || docDate.Value.Date > dTo.Value.Date)) continue;
                if (!string.IsNullOrWhiteSpace(typeRDReqIv))
                {
                    var tp = typeRDReqIv.Trim().ToUpperInvariant();
                    if (tp == "BANK" && string.IsNullOrWhiteSpace(c.MortageBankCode)) continue;
                    if (tp == "DEALER" && string.IsNullOrWhiteSpace(dc.DealerCode ?? c.DealerCode)) continue;
                }

                grtDtlMap.TryGetValue(vinKey, out var gd);
                BankGuarantee? gh = null;
                if (gd is not null) grtHeaderMap.TryGetValue(gd.GuaranteeId, out gh);

                filtered.Add(new W11RdInvoiceRow(
                    c.CarId,
                    vinKey,
                    c.EngineNo,
                    c.ModelCode ?? "",
                    modelMap.TryGetValue(c.ModelCode ?? "", out var mn) ? (mn ?? c.ModelCode ?? "") : (c.ModelCode ?? ""),
                    c.SpecCode ?? "",
                    specMap.TryGetValue(c.SpecCode ?? "", out var sd) ? (sd ?? c.SpecCode ?? "") : (c.SpecCode ?? ""),
                    c.ActualSpec,
                    c.ColorCode,
                    dc.DealerCode ?? c.DealerCode,
                    c.CONo,
                    c.CQNo,
                    c.DeclarationNo,
                    c.MortageBankCode,
                    gh?.GuaranteeNo,
                    gh?.BankCode,
                    gh?.BankCodeMonitor,
                    gd?.DateExpired ?? gh?.DateExpired,
                    dc.HTCInvoiceNo,
                    dc.TCGInvoiceNo ?? c.InvoiceNoTransferred,
                    c.InvoiceNoFactory,
                    c.DlrCtrNo,
                    docDate,
                    dc.DRListCode ?? dh.DocReqNo
                ));
            }

            if (string.Equals(export, "csv", StringComparison.OrdinalIgnoreCase))
            {
                var sb = new StringBuilder();
                sb.AppendLine("CarId,VIN,EngineNo,ModelCode,SpecCode,DealerCode,CONo,CQNo,DeclarationNo,MortageBankCode,GuaranteeNo,PGBankCode,PGDDateExpired,HTCInvoiceNo,TCGInvoiceNo,InvoiceNoFactory,DealerContractNo,DRListCode");
                foreach (var r in filtered)
                {
                    sb.AppendLine(string.Join(",",
                        CsvEscape(r.carId), CsvEscape(r.vin), CsvEscape(r.engineNo),
                        CsvEscape(r.modelCode), CsvEscape(r.specCode), CsvEscape(r.dealerCode),
                        CsvEscape(r.coNo), CsvEscape(r.cqNo), CsvEscape(r.declarationNo),
                        CsvEscape(r.mortageBankCode), CsvEscape(r.guaranteeNo), CsvEscape(r.pgBankCode),
                        CsvEscape(r.pgdDateExpired?.ToString("yyyy-MM-dd")),
                        CsvEscape(r.htcInvoiceNo), CsvEscape(r.tcgInvoiceNo),
                        CsvEscape(r.invoiceNoFactory), CsvEscape(r.dealerContractNo), CsvEscape(r.drListCode)));
                }
                var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
                return Results.File(bytes, "text/csv; charset=utf-8", "search_vin_rd_invoice.csv");
            }

            var total = filtered.Count;
            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = filtered.Skip((p - 1) * ps).Take(ps).ToList();
            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w11/search-vin-rd-invoice/select", async (
            W11VinListDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var vins = (dto.Vins ?? new()).Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim().ToUpperInvariant()).Distinct().ToList();
            if (vins.Count == 0)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.RD_ReqInvoiceCreate_TableDetailBeBlank",
                    message = "Chưa chọn VIN nào để lập đề nghị giao hóa đơn thu hồi."
                });

            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var foundRows = await db.CarVinMasters.AsNoTracking()
                .Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN.ToUpper()))
                .Select(c => new { Vin = c.VIN.ToUpper(), c.DealerCode })
                .ToListAsync();
            var found = foundRows.Select(x => x.Vin).ToList();
            var missing = vins.Where(v => !found.Contains(v, StringComparer.OrdinalIgnoreCase)).ToList();
            if (missing.Count > 0)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.CommonAppData_CarVINNotFound",
                    missingVins = missing,
                    message = $"Không tìm thấy VIN: {string.Join(", ", missing)}"
                });
            if (!isHtc && foundRows.Any(x => !string.Equals(x.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase)))
                return ForbiddenDealer();

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W11-RDIV", "WS_HTC", "FrmSearchVinForRDInvoice", $"Selected={vins.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { selectedVins = vins, count = vins.Count });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 6. FrmUpdateDeal — Popup điều hướng sửa nhanh Giao dịch bán lẻ
        // =====================================================================
        app.MapGet("/api/ops/w11/popup-update-deal", async (
            string? dealNo, string? vin, string? dealerCode,
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var q = db.DealerDeals.AsNoTracking().Where(d => d.OrgId == t.OrgId);
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
                q = q.Where(d => d.DealerCode != null && d.DealerCode.ToUpper() == userDealer);
            else if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(d => d.DealerCode != null && d.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(dealNo))
            {
                var pat = EscapeLikePattern(dealNo.ToUpperInvariant());
                q = q.Where(d => EF.Functions.Like(d.DealNo.ToUpper(), pat, "\\"));
            }

            var deals = await q.OrderByDescending(d => d.CreatedAt).Take(100).AsNoTracking().ToListAsync();
            var dealIds = deals.Select(d => d.Id).ToList();
            var dealNos = deals.Select(d => d.DealNo.ToUpper()).Distinct().ToList();
            var dtls = await db.DealerDealDetails.AsNoTracking()
                .Where(x => x.OrgId == t.OrgId && dealIds.Contains(x.DealId))
                .ToListAsync();
            var insMap = (await db.DlsDealAttachFiles.AsNoTracking()
                .Where(f => f.OrgId == t.OrgId && f.DlsFileType == "INSURRANCE" && dealNos.Contains(f.DealNo.ToUpper()))
                .ToListAsync())
                .GroupBy(f => f.DealNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.FileIndex).First(), StringComparer.OrdinalIgnoreCase);

            var vinFilter = (vin ?? "").Trim().ToUpperInvariant();
            var items = new List<object>();
            foreach (var d in deals)
            {
                insMap.TryGetValue(d.DealNo, out var ins);
                var dRows = dtls.Where(x => x.DealId == d.Id).ToList();
                if (dRows.Count == 0 && vinFilter.Length == 0)
                {
                    items.Add(new
                    {
                        d.DealNo,
                        d.DealerCode,
                        d.SalesType,
                        d.DealDate,
                        d.CtmCareFlag,
                        d.CustomerCodeBuyer,
                        vin = "",
                        carId = "",
                        plateNo = "",
                        warrantyExpiresDate = (DateTime?)null,
                        insurranceFileIndex = ins?.FileIndex,
                        insurranceFileName = ins?.DlsFileName ?? "",
                        insurranceFilePath = ins?.DlsFilePath ?? ""
                    });
                }
                else
                {
                    foreach (var x in dRows)
                    {
                        if (vinFilter.Length > 0 && !(x.VIN ?? "").Contains(vinFilter, StringComparison.OrdinalIgnoreCase)) continue;
                        items.Add(new
                        {
                            d.DealNo,
                            d.DealerCode,
                            d.SalesType,
                            d.DealDate,
                            d.CtmCareFlag,
                            d.CustomerCodeBuyer,
                            vin = x.VIN ?? "",
                            carId = x.CarId ?? "",
                            plateNo = x.PlateNo ?? "",
                            warrantyExpiresDate = x.WarrantyExpiresDate,
                            insurranceFileIndex = ins?.FileIndex,
                            insurranceFileName = ins?.DlsFileName ?? "",
                            insurranceFilePath = ins?.DlsFilePath ?? ""
                        });
                    }
                }
            }

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w11/popup-update-deal/action", async (
            W11UpdateDealActionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var dealNo = (dto.DealNo ?? "").Trim().ToUpperInvariant();
            var action = (dto.Action ?? "").Trim().ToLowerInvariant();
            if (dealNo.Length == 0)
                return Results.BadRequest(new { error = "ErrHTC.DealerSalesDealUpdate_InvalidDealNo", message = "Số giao dịch không được rỗng." });

            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var deal = await db.DealerDeals.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealNo.ToUpper() == dealNo);
            if (deal is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_DealerSalesDealNotFound", dealNo });
            if (!isHtc && !string.Equals(deal.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase))
                return ForbiddenDealer("ErrHTC.DealerSalesDealUpdate_CannotUpdateDealWithAnotherDealer", "Không được phép sửa giao dịch của đại lý khác.");

            var validActions = new[] { "mo_kiem_chung", "sua_khgd", "sua_salestype", "sua_dealdate", "sua_plateno", "sua_so_baohanh" };
            if (!validActions.Contains(action))
                return Results.BadRequest(new { error = "ErrHTC.DealerSalesDealUpdate", action, message = "Thao tác không hợp lệ." });
            if (action == "sua_dealdate" && !isHtc)
                return ForbiddenDealer("ErrHTC.CommonAppData_MstDealerInvalidFlagDirect", "Chỉ tài khoản trực thuộc HTC mới được sửa ngày giao dịch.");

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var who = Actor(principal);
                var now = DateTime.Now;
                var dtl = !string.IsNullOrWhiteSpace(dto.Vin)
                    ? await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealId == deal.Id && x.VIN != null && x.VIN.ToUpper() == dto.Vin.Trim().ToUpperInvariant())
                    : await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealId == deal.Id);

                DlsDealAttachFile? updatedAttach = null;
                switch (action)
                {
                    case "mo_kiem_chung":
                        deal.CtmCareFlag = "0";
                        deal.CtmCareUpdDate = now;
                        deal.CtmCareUpdBy = who;
                        deal.CtmCareRemark = dto.Value ?? "Mở lại kiểm chứng (FrmUpdateDeal)";
                        break;
                    case "sua_khgd":
                        if (string.IsNullOrWhiteSpace(dto.Value))
                        {
                            await tx.RollbackAsync();
                            return Results.BadRequest(new { error = "ErrHTC.DealerSalesDealUpdate_CustomerNotFound", message = "Chưa nhập mã khách hàng mới." });
                        }
                        var custCode = dto.Value.Trim().ToUpperInvariant();
                        var dealDealer = (deal.DealerCode ?? "").Trim().ToUpperInvariant();
                        var custExists = await db.DealerCustomers.AsNoTracking()
                            .AnyAsync(c => c.OrgId == t.OrgId
                                && c.CustomerCode.ToUpper() == custCode
                                && (dealDealer.Length == 0 || c.DealerCode.ToUpper() == dealDealer));
                        if (!custExists)
                        {
                            await tx.RollbackAsync();
                            return Results.BadRequest(new { error = "ErrHTC.DealerSalesDealUpdate_CustomerNotFound", customerCode = custCode, message = $"Không tìm thấy khách hàng {custCode}." });
                        }
                        deal.CustomerCodeBuyer = custCode;
                        break;
                    case "sua_salestype":
                        var st = (dto.Value ?? "").Trim().ToUpperInvariant();
                        if (st.Length == 0 || !await db.MstDealerSalesTypes.AnyAsync(s => s.OrgId == t.OrgId && s.SalesType.ToUpper() == st))
                        {
                            await tx.RollbackAsync();
                            return Results.BadRequest(new { error = "ErrHTC.Support_Dlr_Contract_UpdateSalesType_SalesTypeNotExist", salesType = st });
                        }
                        deal.SalesType = st;
                        break;
                    case "sua_dealdate":
                        var nd = TryParseDate(dto.Value);
                        if (nd is null)
                        {
                            await tx.RollbackAsync();
                            return Results.BadRequest(new { error = "ErrHTC.DealerSalesDealUpdate", message = "Ngày giao dịch không hợp lệ." });
                        }
                        var dateFail = await MiniHTC.Modules.Legacy.DealDateUpdater.ApplyAsync(db, t.OrgId, deal, dto.Vin, nd.Value, now, who);
                        if (dateFail is not null)
                        {
                            await tx.RollbackAsync();
                            return Results.Json(new { error = dateFail.Code, dealNo, message = dateFail.Message }, statusCode: dateFail.Status);
                        }
                        break;
                    case "sua_plateno":
                        if (dtl is null)
                        {
                            await tx.RollbackAsync();
                            return Results.NotFound(new { error = "ErrHTC.CommonAppData_DealerSalesDealDetailNotFound", dealNo });
                        }
                        if (string.IsNullOrWhiteSpace(dto.Value))
                        {
                            await tx.RollbackAsync();
                            return Results.BadRequest(new { error = "ErrHTC.DealerSalesDealUpdate", message = "Chưa nhập biển số mới." });
                        }
                        dtl.PlateNo = dto.Value.Trim().ToUpperInvariant();
                        dtl.LogLUDateTime = now;
                        dtl.LogLUBy = who;
                        break;
                    case "sua_so_baohanh":
                        var fileName = (dto.FileName ?? dto.Value ?? "").Trim();
                        if (fileName.Length == 0)
                        {
                            await tx.RollbackAsync();
                            return Results.BadRequest(new { error = "ErrHTC.DealerSalesDealUpdateFile_TableAttachNotBlank", message = "Chưa nhập tên hoặc đường dẫn file sổ bảo hành (INSURRANCE)." });
                        }
                        var filePath = string.IsNullOrWhiteSpace(dto.FilePath)
                            ? (fileName.Contains('/') || fileName.Contains('\\') ? fileName : $"UploadedFiles/INSURRANCE_{deal.DealNo}_{fileName}")
                            : dto.FilePath.Trim();
                        var insQuery = db.DlsDealAttachFiles.Where(f =>
                            f.OrgId == t.OrgId && f.DealNo.ToUpper() == deal.DealNo.ToUpper() && f.DlsFileType == "INSURRANCE");
                        if (dto.FileIndex.HasValue)
                            insQuery = insQuery.Where(f => f.FileIndex == dto.FileIndex.Value);
                        updatedAttach = await insQuery.OrderByDescending(f => f.FileIndex).FirstOrDefaultAsync();
                        if (updatedAttach is null)
                        {
                            var maxIdx = (await db.DlsDealAttachFiles
                                .Where(f => f.OrgId == t.OrgId && f.DealNo.ToUpper() == deal.DealNo.ToUpper())
                                .Select(f => (int?)f.FileIndex)
                                .MaxAsync()) ?? 0;
                            updatedAttach = new DlsDealAttachFile
                            {
                                OrgId = t.OrgId,
                                DealNo = deal.DealNo,
                                FileIndex = dto.FileIndex ?? (maxIdx + 1),
                                DlsFileType = "INSURRANCE"
                            };
                            db.DlsDealAttachFiles.Add(updatedAttach);
                        }
                        updatedAttach.DlsFileName = Path.GetFileName(fileName);
                        updatedAttach.DlsFilePath = filePath;
                        if (dto.Remark is not null) updatedAttach.DlsRemark = dto.Remark.Trim();
                        updatedAttach.LogLUDateTime = now;
                        updatedAttach.LogLUBy = who;
                        break;
                }

                deal.LogLUDateTime = now;
                deal.LogLUBy = who;
                db.CarSvLogs.Add(new CarSvLog
                {
                    OrgId = t.OrgId,
                    DealNo = deal.DealNo,
                    DealerCode = deal.DealerCode,
                    CarId = dtl?.CarId,
                    VIN = dtl?.VIN ?? dto.Vin,
                    FuncCode = "W11_UPDATE_DEAL_" + action.ToUpperInvariant(),
                    ErrCode = "OK",
                    CreatedDateTime = now,
                    CreatedBy = who
                });

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new
                {
                    dealNo = deal.DealNo,
                    action,
                    value = dto.Value,
                    attachId = updatedAttach?.Id,
                    dlsFileType = updatedAttach?.DlsFileType,
                    dlsFileName = updatedAttach?.DlsFileName,
                    dlsFilePath = updatedAttach?.DlsFilePath,
                    updatedAt = now
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 7. FrmErrorMessage + FrmProgress — Chẩn đoán lỗi & tiến trình tác vụ
        // =====================================================================
        app.MapGet("/api/ops/w11/common-error-diagnostics", async (
            string? q, string? funcCode, string? export, int? page, int? pageSize,
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var query = db.CarSvLogs.AsNoTracking().Where(l => l.OrgId == t.OrgId);
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.Trim().ToUpperInvariant();
                query = query.Where(l => l.DealerCode == null || l.DealerCode.ToUpper() == udc);
            }
            if (!string.IsNullOrWhiteSpace(funcCode))
            {
                var fc = funcCode.Trim().ToUpperInvariant();
                query = query.Where(l => l.FuncCode != null && l.FuncCode.ToUpper() == fc);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(l =>
                    (l.ErrCode != null && EF.Functions.Like(l.ErrCode, pat, "\\")) ||
                    (l.FuncCode != null && EF.Functions.Like(l.FuncCode, pat, "\\")) ||
                    (l.DealNo != null && EF.Functions.Like(l.DealNo, pat, "\\")) ||
                    (l.VIN != null && EF.Functions.Like(l.VIN, pat, "\\")));
            }

            var ordered = query.OrderByDescending(l => l.CreatedDateTime).ThenByDescending(l => l.Id);
            if (string.Equals(export, "csv", StringComparison.OrdinalIgnoreCase))
            {
                var all = await ordered.AsNoTracking().ToListAsync();
                var sb = new StringBuilder();
                sb.AppendLine("Id,FuncCode,ErrCode,DealNo,DealerCode,CarId,VIN,CreatedDateTime,CreatedBy");
                foreach (var r in all)
                {
                    sb.AppendLine(string.Join(",",
                        r.Id, CsvEscape(r.FuncCode), CsvEscape(r.ErrCode), CsvEscape(r.DealNo),
                        CsvEscape(r.DealerCode), CsvEscape(r.CarId), CsvEscape(r.VIN),
                        CsvEscape(r.CreatedDateTime.ToString("yyyy-MM-dd HH:mm:ss")), CsvEscape(r.CreatedBy)));
                }
                var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
                return Results.File(bytes, "text/csv; charset=utf-8", "common_error_diagnostics.csv");
            }

            var total = await ordered.CountAsync();
            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var items = await ordered.Skip((p - 1) * ps).Take(ps).AsNoTracking().ToListAsync();

            var progressRows = await db.Configs.AsNoTracking()
                .Where(c => c.OrgId == t.OrgId && EF.Functions.Like(c.ConfigKey, "OPS\\_W11\\_PROGRESS\\_%", "\\"))
                .OrderByDescending(c => c.UpdatedAt)
                .Take(20)
                .Select(c => new { c.ConfigKey, c.ConfigValue, c.Description, c.UpdatedAt })
                .ToListAsync();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items, progressTasks = progressRows });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w11/common-error-diagnostics/log", async (
            W11ErrorLogDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ErrCode) && string.IsNullOrWhiteSpace(dto.FuncCode))
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = "Phải nhập FuncCode hoặc ErrCode." });

            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            if (!isHtc && !string.IsNullOrWhiteSpace(dto.DealerCode) && !string.Equals(dto.DealerCode.Trim(), userDealer, StringComparison.OrdinalIgnoreCase))
                return ForbiddenDealer();

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var now = DateTime.Now;
                var row = new CarSvLog
                {
                    OrgId = t.OrgId,
                    FuncCode = (dto.FuncCode ?? "OPS_DIAG").Trim().ToUpperInvariant(),
                    ErrCode = (dto.ErrCode ?? "ErrHTC.CommonSaveMasterData").Trim(),
                    DealNo = dto.DealNo?.Trim(),
                    DealerCode = !isHtc && !string.IsNullOrWhiteSpace(userDealer) ? userDealer.Trim().ToUpperInvariant() : dto.DealerCode?.Trim(),
                    CarId = dto.CarId?.Trim(),
                    VIN = dto.Vin?.Trim().ToUpperInvariant(),
                    CreatedDateTime = now,
                    CreatedBy = Actor(principal)
                };
                db.CarSvLogs.Add(row);

                if (!string.IsNullOrWhiteSpace(dto.TaskName))
                {
                    var taskKey = "OPS_W11_PROGRESS_" + dto.TaskName.Trim().ToUpperInvariant();
                    var pct = Math.Clamp(dto.ProgressPercent ?? 100, 0, 100);
                    await UpsertConfigAsync(db, t.OrgId, taskKey, pct.ToString(CultureInfo.InvariantCulture), dto.TaskStatus ?? $"Progress {pct}%");
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(row);
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w11/common-error-diagnostics/{id:long}", async (
            long id, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var row = await db.CarSvLogs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null)
                return Results.NotFound(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", id });
            if (!isHtc && !string.Equals(row.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase))
                return ForbiddenDealer();

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.CarSvLogs.Remove(row);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { deleted = id });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 8. FrmShareDealer — Chia sẻ phụ tùng tồn kho giữa đại lý
        // =====================================================================
        app.MapGet("/api/ops/w11/part-share-dealer", async (
            string? partCode, string? partName, string? dealerCode,
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var scopedDealer = !isHtc && !string.IsNullOrWhiteSpace(userDealer)
                ? userDealer.Trim().ToUpperInvariant()
                : (!string.IsNullOrWhiteSpace(dealerCode) ? dealerCode.Trim().ToUpperInvariant() : null);

            var pQuery = db.ServiceParts.AsNoTracking().Where(p => p.OrgId == t.OrgId && p.FlagActive != "0");
            if (!isHtc && !string.IsNullOrWhiteSpace(scopedDealer))
                pQuery = pQuery.Where(p => p.DealerCode == null || p.DealerCode.ToUpper() == scopedDealer);
            else if (!string.IsNullOrWhiteSpace(scopedDealer))
                pQuery = pQuery.Where(p => p.DealerCode != null && p.DealerCode.ToUpper() == scopedDealer);

            if (!string.IsNullOrWhiteSpace(partCode))
            {
                var pat = EscapeLikePattern(partCode.ToUpperInvariant());
                pQuery = pQuery.Where(p => EF.Functions.Like(p.PartCode.ToUpper(), pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(partName))
            {
                var pat = EscapeLikePattern(partName);
                pQuery = pQuery.Where(p => EF.Functions.Like(p.PartName, pat, "\\"));
            }

            var parts = await pQuery.OrderBy(p => p.PartCode).Take(200).AsNoTracking().ToListAsync();
            var sQuery = db.ShareParts.AsNoTracking().Where(s => s.OrgId == t.OrgId && s.FlagLatest == "1");
            var rQuery = db.ShareParts.AsNoTracking().Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(scopedDealer))
            {
                sQuery = sQuery.Where(s => s.DealerCode.ToUpper() == scopedDealer);
                rQuery = rQuery.Where(s => s.DealerCode.ToUpper() == scopedDealer);
            }

            var shares = await sQuery.AsNoTracking().ToListAsync();
            var shareMap = shares.GroupBy(s => $"{s.PartCode.ToUpperInvariant()}|{s.DealerCode.ToUpperInvariant()}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Id).First(), StringComparer.OrdinalIgnoreCase);

            var items = parts.Select(p =>
            {
                var rowDealer = (p.DealerCode ?? scopedDealer ?? "HTC").Trim().ToUpperInvariant();
                if (!shareMap.TryGetValue($"{p.PartCode.ToUpperInvariant()}|{rowDealer}", out var sh))
                    sh = shares.Where(x => string.Equals(x.PartCode, p.PartCode, StringComparison.OrdinalIgnoreCase))
                               .OrderByDescending(x => x.Id).FirstOrDefault();
                var inStock = p.InventoryQuantity ?? p.Quantity;
                var minQty = p.MinQuantity;
                var maxShare = Math.Max(0m, inStock - minQty);
                return new
                {
                    p.PartCode,
                    p.PartName,
                    p.Unit,
                    dealerCode = rowDealer,
                    inStockQuantity = inStock,
                    minQuantity = minQty,
                    maxShareQuantity = maxShare,
                    quantityShare = sh?.QuantityShare ?? 0m,
                    shareNo = sh?.ShareNo ?? "",
                    remark = sh?.Remark ?? ""
                };
            }).ToList();

            var recentShares = await rQuery
                .OrderByDescending(s => s.Id)
                .Take(50)
                .AsNoTracking().ToListAsync();

            return Results.Ok(new { count = items.Count, items, recentShares });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w11/part-share-dealer/save", async (
            W11ShareDealerSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.PartCode) && (r.QuantityShare ?? 0m) > 0m).ToList();
            if (rows.Count == 0)
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.SP_SharePart_Create_DetailEmpty",
                    message = "Chưa có phụ tùng nào có số lượng chia sẻ > 0."
                });

            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            if (!isHtc && !string.IsNullOrWhiteSpace(dto.DealerCode) && !string.Equals(dto.DealerCode.Trim(), userDealer, StringComparison.OrdinalIgnoreCase))
                return ForbiddenDealer();

            var dealer = (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
                ? userDealer.Trim().ToUpperInvariant()
                : (dto.DealerCode ?? userDealer ?? "HTC").Trim().ToUpperInvariant();

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var who = Actor(principal);
                var now = DateTime.Now;
                var shareNo = $"SH-{now:yyyyMMddHHmmss}";
                var saved = 0;

                foreach (var r in rows)
                {
                    var code = r.PartCode!.Trim().ToUpperInvariant();
                    var qtyShare = r.QuantityShare!.Value;
                    var part = await db.ServiceParts.FirstOrDefaultAsync(p =>
                        p.OrgId == t.OrgId && p.PartCode.ToUpper() == code && p.DealerCode != null && p.DealerCode.ToUpper() == dealer)
                        ?? await db.ServiceParts.FirstOrDefaultAsync(p =>
                        p.OrgId == t.OrgId && p.PartCode.ToUpper() == code && p.DealerCode == null);
                    if (part is null)
                    {
                        var existsOtherDealer = !isHtc && await db.ServiceParts.AsNoTracking()
                            .AnyAsync(p => p.OrgId == t.OrgId && p.PartCode.ToUpper() == code);
                        await tx.RollbackAsync();
                        if (existsOtherDealer) return ForbiddenDealer();
                        return Results.BadRequest(new
                        {
                            error = "ErrHTC.SP_OrderSharePart_Create_PartNotFound",
                            partCode = code,
                            message = $"Không tìm thấy phụ tùng {code}."
                        });
                    }

                    var inStock = part.InventoryQuantity ?? part.Quantity;
                    var minQty = part.MinQuantity;
                    if (qtyShare > inStock - minQty)
                    {
                        await tx.RollbackAsync();
                        return Results.BadRequest(new
                        {
                            error = "ErrCarSv.SP_SharePart_Update",
                            partCode = code,
                            inStock,
                            minQty,
                            qtyShare,
                            message = $"Số lượng chia sẻ vượt quá quy định! ({code}: {qtyShare} > {inStock - minQty})"
                        });
                    }

                    var prevs = await db.ShareParts.Where(s =>
                        s.OrgId == t.OrgId && s.PartCode.ToUpper() == code && s.DealerCode.ToUpper() == dealer && s.FlagLatest == "1").ToListAsync();
                    foreach (var pv in prevs)
                    {
                        pv.FlagLatest = "0";
                        pv.LogLUDateTime = now;
                        pv.LogLUBy = who;
                    }

                    db.ShareParts.Add(new SharePart
                    {
                        OrgId = t.OrgId,
                        ShareNo = shareNo,
                        DealerCode = dealer,
                        PartCode = part.PartCode,
                        PartName = part.PartName,
                        Unit = part.Unit,
                        InStock = inStock,
                        MinQuantity = minQty,
                        QuantityShare = qtyShare,
                        QuantityShareRequested = qtyShare,
                        Remark = r.Remark ?? "",
                        Note = dto.Note ?? "",
                        Status = "A",
                        FlagLatest = "1",
                        CreatedAt = now,
                        CreatedDate = now,
                        CreatedBy = who,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                    saved++;
                }

                LogSessionAction(db, t.OrgId, "W11-SHP", "WS_SVC", "FrmShareDealer", $"Dealer={dealer};ShareNo={shareNo};Saved={saved}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { shareNo, dealerCode = dealer, saved, message = "Bạn đã chia sẻ phụ tùng thành công!" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 9. FrmSendEmailSetAutoSend — Đặt lịch giờ gửi Email tự động
        // =====================================================================
        app.MapGet("/api/ops/w11/email-set-autosend", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var autoConfigs = await db.EmailAutoConfigs.AsNoTracking()
                .Where(c => c.OrgId == t.OrgId)
                .OrderBy(c => c.EmailType)
                .ToListAsync();

            var saQuery = db.EmailConfigSendAutos.AsNoTracking().Where(c => c.OrgId == t.OrgId);
            var batchQuery = db.EmailBatches.AsNoTracking().Where(b => b.OrgId == t.OrgId);
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.Trim().ToUpperInvariant();
                saQuery = saQuery.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == udc);
                batchQuery = batchQuery.Where(b => b.DealerCode != null && b.DealerCode.ToUpper() == udc);
            }

            var sendAutos = await saQuery.OrderByDescending(c => c.Id).Take(50).AsNoTracking().ToListAsync();
            var batches = await batchQuery.OrderByDescending(b => b.Id).Take(50)
                .Select(b => new { b.Id, b.BatchNo, b.DealerCode, b.EffectDate, b.BatchStatus, b.TEmailCode, b.SendBy, b.CreatedAt })
                .ToListAsync();

            var scheduleCfg = await db.Configs.AsNoTracking()
                .FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == "OPS_W11_EMAIL_AUTOSEND_AT");

            return Results.Ok(new
            {
                scheduledAt = scheduleCfg?.ConfigValue ?? "",
                scheduledDesc = scheduleCfg?.Description ?? "",
                sendModes = new[] { new { code = "1", name = "Gửi một lần" }, new { code = "2", name = "Gửi hàng ngày" }, new { code = "3", name = "Gửi hàng tuần" } },
                autoConfigs,
                sendAutos,
                batches
            });
        }).RequireAuthorization();

        app.MapPut("/api/ops/w11/email-set-autosend/{emailType}", async (
            string emailType, W11EmailAutoSendDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var key = (emailType ?? "").Trim().ToUpperInvariant();
            if (key.Length == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Email_SendEmail_Update", message = "EmailType không được rỗng." });

            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            if (!isHtc && !string.IsNullOrWhiteSpace(dto.DealerCode) && !string.Equals(dto.DealerCode.Trim(), userDealer, StringComparison.OrdinalIgnoreCase))
                return ForbiddenDealer();

            var parsedDate = !string.IsNullOrWhiteSpace(dto.AutoDate) ? TryParseDate(dto.AutoDate) : null;
            if (!string.IsNullOrWhiteSpace(dto.AutoDate) && parsedDate is null)
                return Results.BadRequest(new { error = "ErrCarSv.Email_SendEmail_Update", message = "Nhập thời điểm gửi Email hợp lệ!" });

            string? normalizedTime = null;
            if (!string.IsNullOrWhiteSpace(dto.AutoTime))
            {
                var rawTime = dto.AutoTime.Trim();
                if (!DateTime.TryParseExact(rawTime, new[] { "HH:mm", "HH:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTime))
                    return Results.BadRequest(new { error = "ErrCarSv.Email_SendEmail_Update", autoTime = rawTime, message = "Giờ gửi phải theo định dạng HH:mm hoặc HH:mm:ss." });
                normalizedTime = parsedTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            }

            string? normalizedMode = null;
            if (dto.SendMode is not null)
            {
                normalizedMode = dto.SendMode.Trim();
                if (normalizedMode is not ("1" or "2" or "3"))
                    return Results.BadRequest(new { error = "ErrCarSv.Email_SendEmail_Update", sendMode = normalizedMode, message = "SendMode chỉ nhận '1' (Gửi 1 lần), '2' (Hàng ngày) hoặc '3' (Hàng tuần)." });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var who = Actor(principal);
                var now = DateTime.Now;
                var targetDealer = (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
                    ? userDealer.Trim().ToUpperInvariant()
                    : (dto.DealerCode ?? userDealer ?? "HTC").Trim().ToUpperInvariant();

                var row = await db.EmailAutoConfigs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.EmailType.ToUpper() == key);
                var hhmmss = normalizedTime ?? (row?.AutoTime ?? "08:00:00");

                if (row is null)
                {
                    row = new EmailAutoConfig
                    {
                        OrgId = t.OrgId,
                        EmailType = key,
                        AutoTime = hhmmss,
                        StartDate = parsedDate ?? now.Date,
                        SendMode = normalizedMode ?? "1",
                        Description = dto.Description ?? $"Lịch gửi tự động {key}",
                        FlagActive = dto.FlagActive ?? "1",
                        AutoDate = parsedDate ?? now.Date,
                        AutoDay = dto.AutoDay,
                        UpdatedAt = now
                    };
                    db.EmailAutoConfigs.Add(row);
                }
                else
                {
                    if (normalizedTime is not null) row.AutoTime = hhmmss;
                    if (parsedDate.HasValue)
                    {
                        row.StartDate = parsedDate.Value;
                        row.AutoDate = parsedDate.Value;
                    }
                    if (normalizedMode is not null) row.SendMode = normalizedMode;
                    if (dto.Description is not null) row.Description = dto.Description;
                    if (dto.FlagActive is not null) row.FlagActive = dto.FlagActive;
                    if (dto.AutoDay is not null) row.AutoDay = dto.AutoDay;
                    row.UpdatedAt = now;
                }

                var cfgSendAuto = await db.EmailConfigSendAutos.FirstOrDefaultAsync(c =>
                    c.OrgId == t.OrgId && c.DealerCode != null && c.DealerCode.ToUpper() == targetDealer && c.TypeEmail != null && c.TypeEmail.ToUpper() == key);
                if (cfgSendAuto is null)
                {
                    db.EmailConfigSendAutos.Add(new EmailConfigSendAuto
                    {
                        OrgId = t.OrgId,
                        DealerCode = targetDealer,
                        TypeEmail = key,
                        AutoTime = hhmmss,
                        StartDate = row.StartDate,
                        SendMode = row.SendMode ?? "1",
                        IsActive = row.FlagActive,
                        Description = row.Description,
                        ConfigDate = now,
                        AutoDate = (row.AutoDate ?? row.StartDate)?.ToString("yyyy-MM-dd"),
                        AutoDay = row.AutoDay,
                        CreatedAt = now
                    });
                }
                else
                {
                    cfgSendAuto.AutoTime = hhmmss;
                    if (parsedDate.HasValue)
                    {
                        cfgSendAuto.StartDate = parsedDate.Value;
                        cfgSendAuto.AutoDate = parsedDate.Value.ToString("yyyy-MM-dd");
                    }
                    if (normalizedMode is not null) cfgSendAuto.SendMode = normalizedMode;
                    if (dto.Description is not null) cfgSendAuto.Description = dto.Description;
                    if (dto.FlagActive is not null) cfgSendAuto.IsActive = dto.FlagActive;
                    if (dto.AutoDay is not null) cfgSendAuto.AutoDay = dto.AutoDay;
                }

                var baseDate = (parsedDate ?? row.StartDate ?? now).Date;
                var effectDt = TimeSpan.TryParseExact(hhmmss, new[] { @"hh\:mm\:ss", @"hh\:mm" }, CultureInfo.InvariantCulture, out var ts)
                    ? baseDate.Add(ts)
                    : baseDate;
                var effectStr = effectDt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

                var updatedAutoTempCount = 0;
                string? updatedBatchNo = null;
                if (!string.IsNullOrWhiteSpace(dto.BatchNo))
                {
                    var bNo = dto.BatchNo.Trim().ToUpperInvariant();
                    var batch = await db.EmailBatches.FirstOrDefaultAsync(b => b.OrgId == t.OrgId && b.BatchNo.ToUpper() == bNo);
                    if (batch is null)
                    {
                        await tx.RollbackAsync();
                        return Results.NotFound(new { error = "ErrCarSv.Email_BatchSendEmailCreate", batchNo = bNo, message = $"Không tìm thấy lô email {bNo}." });
                    }
                    if (!isHtc && !string.Equals(batch.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase))
                    {
                        await tx.RollbackAsync();
                        return ForbiddenDealer();
                    }
                    batch.EffectDate = effectDt;
                    batch.LogLUDateTime = now;
                    batch.LogLUBy = who;
                    updatedBatchNo = batch.BatchNo;

                    var temps = await db.EmailSendAutoTemps
                        .Where(x => x.OrgId == t.OrgId && x.BatchId != null && x.BatchId.ToUpper() == batch.BatchNo.ToUpper())
                        .ToListAsync();
                    foreach (var tmp in temps)
                    {
                        if (!isHtc && !string.IsNullOrWhiteSpace(tmp.DealerCode) && !string.Equals(tmp.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase))
                        {
                            await tx.RollbackAsync();
                            return ForbiddenDealer();
                        }
                        tmp.CurrentDate = effectStr;
                        if (string.IsNullOrWhiteSpace(tmp.TypeEmail)) tmp.TypeEmail = key;
                        updatedAutoTempCount++;
                    }
                }

                await UpsertConfigAsync(db, t.OrgId, "OPS_W11_EMAIL_AUTOSEND_AT", effectStr, $"EmailType={key}");
                LogSessionAction(db, t.OrgId, "W11-MAIL", "WS_SVC", "FrmSendEmailSetAutoSend", $"Type={key};At={effectStr};Batch={updatedBatchNo ?? ""}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { emailType = key, effectDate = effectStr, batchNo = updatedBatchNo, updatedAutoTempCount, row });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 10. FrmUpdateImage — Chuẩn hóa đường dẫn ảnh đính kèm RO
        // =====================================================================
        app.MapGet("/api/ops/w11/ro-attachment-migrate", async (
            string? roNo, string? onlyPending, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var baseQ = db.RoAttachments.AsNoTracking().Where(a => a.OrgId == t.OrgId);
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.Trim().ToUpperInvariant();
                baseQ = baseQ.Where(a => db.RepairOrders.Any(r =>
                    r.OrgId == t.OrgId && r.RONo.ToUpper() == a.RONo.ToUpper() && r.DealerCode != null && r.DealerCode.ToUpper() == udc));
            }
            var q = baseQ;
            if (!string.IsNullOrWhiteSpace(roNo))
            {
                var pat = EscapeLikePattern(roNo.ToUpperInvariant());
                q = q.Where(a => EF.Functions.Like(a.RONo.ToUpper(), pat, "\\"));
            }
            if (string.Equals(onlyPending, "true", StringComparison.OrdinalIgnoreCase))
                q = q.Where(a => a.ImagePath == null || a.ImagePath == "" || !a.ImagePath.StartsWith("UploadedFiles/"));

            var items = await q.OrderByDescending(a => a.Id).Take(200).AsNoTracking().ToListAsync();
            var allCount = await baseQ.CountAsync();
            var pendingCount = await baseQ.CountAsync(a =>
                a.ImagePath == null || a.ImagePath == "" || !a.ImagePath.StartsWith("UploadedFiles/"));

            return Results.Ok(new { total = allCount, pendingCount, migratedCount = allCount - pendingCount, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w11/ro-attachment-migrate/run", async (
            W11AttachmentMigrateDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            if (!isHtc && !string.IsNullOrWhiteSpace(dto?.RoNo))
            {
                var rKeyCheck = dto.RoNo.Trim().ToUpperInvariant();
                var roCheck = await db.RepairOrders.AsNoTracking().FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo.ToUpper() == rKeyCheck);
                if (roCheck is not null && !string.Equals(roCheck.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase))
                    return ForbiddenDealer();
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var q = db.RoAttachments.Where(a =>
                    a.OrgId == t.OrgId && (a.ImagePath == null || a.ImagePath == "" || !a.ImagePath.StartsWith("UploadedFiles/")));
                if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
                {
                    var udc = userDealer.Trim().ToUpperInvariant();
                    q = q.Where(a => db.RepairOrders.Any(r =>
                        r.OrgId == t.OrgId && r.RONo.ToUpper() == a.RONo.ToUpper() && r.DealerCode != null && r.DealerCode.ToUpper() == udc));
                }
                if (!string.IsNullOrWhiteSpace(dto?.RoNo))
                {
                    var rKey = dto.RoNo.Trim().ToUpperInvariant();
                    q = q.Where(a => a.RONo.ToUpper() == rKey);
                }

                var targets = await q.Take(200).ToListAsync();
                foreach (var a in targets)
                {
                    var fn = !string.IsNullOrWhiteSpace(a.ImageName) ? a.ImageName.Trim() : $"ro_{a.RONo}_{a.Id}.jpg";
                    a.ImagePath = "UploadedFiles/" + fn;
                }

                await UpsertConfigAsync(db, t.OrgId, "OPS_W11_PROGRESS_RO_IMG", "100", $"Migrated {targets.Count} attachments");
                LogSessionAction(db, t.OrgId, "W11-IMG", "WS_SVC", "FrmUpdateImage", $"Migrated={targets.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new
                {
                    migrated = targets.Count,
                    message = targets.Count == 0 ? "Đã hết dữ liệu cần cập nhật!" : $"Đã chuẩn hóa {targets.Count} ảnh đính kèm."
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 11. FrmMessageBoxUpdateStatusRO — Popup xác nhận cập nhật trạng thái RO
        // =====================================================================
        app.MapGet("/api/ops/w11/ro-status-confirm", async (
            string? roNo, string? status, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var q = db.RepairOrders.AsNoTracking().Where(r => r.OrgId == t.OrgId);
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
                q = q.Where(r => r.DealerCode != null && r.DealerCode.ToUpper() == userDealer);
            if (!string.IsNullOrWhiteSpace(roNo))
            {
                var pat = EscapeLikePattern(roNo.ToUpperInvariant());
                q = q.Where(r => EF.Functions.Like(r.RONo.ToUpper(), pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim().ToUpperInvariant();
                q = q.Where(r => r.Status.ToUpper() == st);
            }

            var items = await q.OrderByDescending(r => r.CreatedAt).Take(100)
                .Select(r => new
                {
                    r.Id,
                    r.RONo,
                    r.DealerCode,
                    r.LicensePlate,
                    r.Vin,
                    r.CusName,
                    r.Status,
                    r.CheckInDate,
                    r.PlanedDeliveryDate,
                    r.FinishedDate
                }).ToListAsync();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w11/ro-status-confirm/update", async (
            W11RoStatusConfirmDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var roNo = (dto.RoNo ?? "").Trim().ToUpperInvariant();
            if (roNo.Length == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_CheckDB_RONotFound", message = "Số RO không được rỗng." });

            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo.ToUpper() == roNo);
            if (ro is null)
                return Results.NotFound(new { error = "ErrCarSv.Ser_RO_CheckDB_RONotFound", roNo });
            if (!isHtc && !string.Equals(ro.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase))
                return ForbiddenDealer();

            // Chuẩn Const.Main.cs:174-185 (TConst.Ser_RO_Stage)
            var allowedStages = new[] { "CRE", "PRT", "W4P", "HPA", "HRO", "REJ", "INGA", "CEND", "RPRD", "PAID", "FNS", "NORE" };
            var keep = dto.KeepStatus ?? true;
            var nextStatus = keep
                ? (ro.Status ?? "").Trim().ToUpperInvariant()
                : (string.IsNullOrWhiteSpace(dto.TargetStatus) ? "HRO" : dto.TargetStatus.Trim().ToUpperInvariant());

            if (!allowedStages.Contains(nextStatus, StringComparer.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_CheckDB_StatusNotMatch", status = nextStatus, message = $"Trạng thái RO '{nextStatus}' không thuộc Ser_RO_Stage chuẩn." });

            if (!keep && nextStatus == "HRO")
            {
                var cur = (ro.Status ?? "").Trim().ToUpperInvariant();
                if (cur is "FNS" or "PAID" or "REJ")
                    return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_CheckDB_StatusNotMatch", currentStatus = cur, targetStatus = nextStatus, message = $"Không thể cho sửa về HRO từ trạng thái '{cur}'." });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var who = Actor(principal);
                var now = DateTime.Now;
                var prevStatus = ro.Status;
                ro.Status = nextStatus;
                ro.ModifyBy = who;
                ro.ModifyDate = now;
                ro.LogLUBy = who;
                ro.LogLUDateTime = now;
                if (nextStatus == "FNS" && ro.FinishedDate is null) ro.FinishedDate = now;

                db.RoHistories.Add(new RoHistory
                {
                    OrgId = t.OrgId,
                    ROHID = $"ROH-{now:yyyyMMddHHmmssfff}",
                    ROID = ro.Id.ToString(CultureInfo.InvariantCulture),
                    Status = nextStatus,
                    Reason = keep
                        ? $"Giữ nguyên trạng thái {prevStatus}: {dto.Reason ?? ""}"
                        : $"Cho sửa / chuyển {prevStatus} -> {nextStatus}: {dto.Reason ?? ""}",
                    LogLUDateTime = now,
                    LogLUBy = who
                });

                LogSessionAction(db, t.OrgId, "W11-ROST", "WS_SVC", "FrmMessageBoxUpdateStatusRO", $"RO={ro.RONo};Keep={keep};Next={nextStatus}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { roNo = ro.RONo, previousStatus = prevStatus, currentStatus = nextStatus, keepStatus = keep });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 12. FrmImportExcel — Tiện ích Import Excel/CSV danh mục & phụ tùng
        // =====================================================================
        app.MapGet("/api/ops/w11/excel-import-util/types", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var types = new[]
            {
                new { key = "SERVICE", name = "Danh mục Công việc sửa chữa (Ser_Mst_Service)", columns = new[] { "SerCode", "SerName", "Price", "Vat", "StdManHour", "DealerCode" } },
                new { key = "PART", name = "Danh mục Phụ tùng (Ser_Mst_Part)", columns = new[] { "PartCode", "PartName", "Unit", "Price", "Cost", "MinQuantity", "Vat", "DealerCode" } },
                new { key = "MODEL", name = "Danh mục Model xe dịch vụ (Ser_Mst_Model)", columns = new[] { "ModelCode", "ModelName", "TradeMarkCode", "DealerCode" } },
                new { key = "STOCKIN", name = "Nhập kho phụ tùng ảo (SerImpPartInstance)", columns = new[] { "PartCode", "PartName", "Quantity", "Price", "Vat", "Location", "DealerCode" } }
            };
            var logQ = db.CarSvLogs.AsNoTracking()
                .Where(l => l.OrgId == t.OrgId && l.FuncCode != null && l.FuncCode.StartsWith("W11_IMPORT_"));
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.Trim().ToUpperInvariant();
                logQ = logQ.Where(l => l.DealerCode == null || l.DealerCode.ToUpper() == udc);
            }
            var recentLogs = await logQ
                .OrderByDescending(l => l.CreatedDateTime)
                .Take(20)
                .AsNoTracking().ToListAsync();

            return Results.Ok(new { types, recentLogs });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w11/excel-import-util/validate", (W11ExcelImportDto dto) =>
        {
            var importType = (dto.ImportType ?? "").Trim().ToUpperInvariant();
            if (importType is not ("SERVICE" or "PART" or "MODEL" or "STOCKIN"))
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotSupported", importType });

            var rows = dto.Rows ?? new();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = "Chưa có dòng dữ liệu để kiểm tra Import." });

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var validated = new List<object>();
            var invalidCount = 0;

            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var code = (r.Code ?? "").Trim().ToUpperInvariant();
                var name = (r.Name ?? "").Trim();
                var qty = r.Quantity ?? 0m;
                var err = "";
                if (code.Length == 0) err = "Thiếu mã định danh";
                else if (importType != "STOCKIN" && name.Length == 0) err = "Thiếu tên mô tả";
                else if (importType == "STOCKIN" && qty <= 0m) err = "Số lượng nhập kho (Quantity) phải > 0";
                else if (!seen.Add(code)) err = $"Trùng mã trong file ({code})";
                if (err.Length > 0) invalidCount++;
                validated.Add(new
                {
                    line = i + 1,
                    code,
                    name,
                    unit = r.Unit ?? "",
                    price = r.Price ?? 0m,
                    vat = r.Vat ?? 10m,
                    stdManHour = r.StdManHour,
                    cost = r.Cost,
                    minQuantity = r.MinQuantity,
                    quantity = r.Quantity,
                    tradeMarkCode = r.TradeMarkCode ?? r.Extra ?? "",
                    location = r.Location ?? "",
                    dealerCode = r.DealerCode ?? dto.DealerCode ?? "",
                    extra = r.Extra ?? "",
                    valid = err.Length == 0,
                    error = err
                });
            }

            return Results.Ok(new { importType, total = rows.Count, invalidCount, validCount = rows.Count - invalidCount, rows = validated });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w11/excel-import-util/commit", async (
            W11ExcelImportDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var importType = (dto.ImportType ?? "").Trim().ToUpperInvariant();
            if (importType is not ("SERVICE" or "PART" or "MODEL" or "STOCKIN"))
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_TableNotSupported", importType });

            var rows = dto.Rows ?? new();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = "Chưa có dòng dữ liệu để Import." });

            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            if (!isHtc && !string.IsNullOrWhiteSpace(dto.DealerCode) && !string.Equals(dto.DealerCode.Trim(), userDealer, StringComparison.OrdinalIgnoreCase))
                return ForbiddenDealer();

            var defaultDealer = (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
                ? userDealer.Trim().ToUpperInvariant()
                : (string.IsNullOrWhiteSpace(dto.DealerCode) ? (userDealer ?? "HTC") : dto.DealerCode.Trim()).ToUpperInvariant();

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var who = Actor(principal);
                var now = DateTime.Now;
                var inserted = 0;
                var updated = 0;
                PartStockIn? stockInHeader = null;

                foreach (var r in rows)
                {
                    var code = (r.Code ?? "").Trim().ToUpperInvariant();
                    var name = (r.Name ?? "").Trim();
                    if (code.Length == 0 || (importType != "STOCKIN" && name.Length == 0))
                    {
                        await tx.RollbackAsync();
                        return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", message = "Dòng import thiếu mã hoặc tên." });
                    }

                    if (!isHtc && !string.IsNullOrWhiteSpace(r.DealerCode) && !string.Equals(r.DealerCode.Trim(), userDealer, StringComparison.OrdinalIgnoreCase))
                    {
                        await tx.RollbackAsync();
                        return ForbiddenDealer();
                    }
                    var rowDealer = (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
                        ? userDealer.Trim().ToUpperInvariant()
                        : (string.IsNullOrWhiteSpace(r.DealerCode) ? defaultDealer : r.DealerCode.Trim().ToUpperInvariant());

                    if (importType == "SERVICE")
                    {
                        var ex = await db.ServiceMstServices.FirstOrDefaultAsync(x =>
                            x.OrgId == t.OrgId && x.SerCode.ToUpper() == code && x.DealerCode != null && x.DealerCode.ToUpper() == rowDealer);
                        if (ex is null)
                        {
                            db.ServiceMstServices.Add(new ServiceMstService
                            {
                                OrgId = t.OrgId,
                                SerID = code,
                                SerCode = code,
                                SerName = name,
                                Price = r.Price ?? 0m,
                                Vat = r.Vat ?? 10m,
                                StdManHour = r.StdManHour,
                                DealerCode = rowDealer,
                                FlagActive = "1",
                                CreatedAt = now
                            });
                            inserted++;
                        }
                        else
                        {
                            ex.SerName = name;
                            if (r.Price.HasValue) ex.Price = r.Price.Value;
                            if (r.Vat.HasValue) ex.Vat = r.Vat.Value;
                            if (r.StdManHour.HasValue) ex.StdManHour = r.StdManHour.Value;
                            updated++;
                        }
                    }
                    else if (importType == "PART")
                    {
                        var ex = await db.ServiceParts.FirstOrDefaultAsync(x =>
                            x.OrgId == t.OrgId && x.PartCode.ToUpper() == code && x.DealerCode != null && x.DealerCode.ToUpper() == rowDealer);
                        if (ex is null)
                        {
                            db.ServiceParts.Add(new ServicePart
                            {
                                OrgId = t.OrgId,
                                PartID = code,
                                DealerCode = rowDealer,
                                PartCode = code,
                                PartName = name,
                                Unit = string.IsNullOrWhiteSpace(r.Unit) ? "Cái" : r.Unit.Trim(),
                                Price = r.Price ?? 0m,
                                Cost = r.Cost ?? 0m,
                                MinQuantity = r.MinQuantity ?? 0m,
                                VAT = r.Vat ?? 10m,
                                FlagActive = "1",
                                CreatedAt = now,
                                CreatedDate = now,
                                CreatedBy = who
                            });
                            inserted++;
                        }
                        else
                        {
                            ex.PartName = name;
                            if (!string.IsNullOrWhiteSpace(r.Unit)) ex.Unit = r.Unit.Trim();
                            if (r.Price.HasValue) ex.Price = r.Price.Value;
                            if (r.Cost.HasValue) ex.Cost = r.Cost.Value;
                            if (r.MinQuantity.HasValue) ex.MinQuantity = r.MinQuantity.Value;
                            if (r.Vat.HasValue) ex.VAT = r.Vat.Value;
                            ex.LogLUDateTime = now;
                            ex.LogLUBy = who;
                            updated++;
                        }
                    }
                    else if (importType == "MODEL")
                    {
                        var tm = !string.IsNullOrWhiteSpace(r.TradeMarkCode)
                            ? r.TradeMarkCode.Trim().ToUpperInvariant()
                            : (string.IsNullOrWhiteSpace(r.Extra) ? "HYUNDAI" : r.Extra.Trim().ToUpperInvariant());
                        var ex = await db.ServiceModels.FirstOrDefaultAsync(x =>
                            x.OrgId == t.OrgId && x.ModelCode.ToUpper() == code && x.DealerCode != null && x.DealerCode.ToUpper() == rowDealer);
                        if (ex is null)
                        {
                            db.ServiceModels.Add(new ServiceModel
                            {
                                OrgId = t.OrgId,
                                ModelCode = code,
                                ModelName = name,
                                TradeMarkCode = tm,
                                DealerCode = rowDealer,
                                FlagActive = "1",
                                IsActive = "1",
                                CreatedAt = now,
                                CreatedDate = now,
                                CreatedBy = who
                            });
                            inserted++;
                        }
                        else
                        {
                            ex.ModelName = name;
                            if (!string.IsNullOrWhiteSpace(r.TradeMarkCode) || !string.IsNullOrWhiteSpace(r.Extra))
                                ex.TradeMarkCode = tm;
                            ex.LogLUDateTime = now;
                            ex.LogLUBy = who;
                            updated++;
                        }
                    }
                    else
                    {
                        var qty = r.Quantity ?? 0m;
                        if (qty <= 0m)
                        {
                            await tx.RollbackAsync();
                            return Results.BadRequest(new { error = "ErrHTC.CommonSaveMasterData_SpecialRecheck", partCode = code, message = $"Số lượng nhập kho của phụ tùng {code} phải > 0." });
                        }
                        var part = await db.ServiceParts.FirstOrDefaultAsync(x =>
                            x.OrgId == t.OrgId && x.PartCode.ToUpper() == code && x.DealerCode != null && x.DealerCode.ToUpper() == rowDealer)
                            ?? await db.ServiceParts.FirstOrDefaultAsync(x =>
                            x.OrgId == t.OrgId && x.PartCode.ToUpper() == code && x.DealerCode == null);
                        if (part is null)
                        {
                            await tx.RollbackAsync();
                            return Results.BadRequest(new { error = "ErrHTC.SP_OrderSharePart_Create_PartNotFound", partCode = code, message = $"Không tìm thấy phụ tùng {code} cho đại lý {rowDealer}." });
                        }

                        if (stockInHeader is null)
                        {
                            stockInHeader = new PartStockIn
                            {
                                OrgId = t.OrgId,
                                StockInNo = $"PN-{now:yyyyMMddHHmmss}",
                                StockInDate = now,
                                StockInType = "1",
                                WarehouseCode = "MAIN",
                                DealerCode = rowDealer,
                                Status = "3",
                                PostedAt = now,
                                Description = "Import StockIn (FrmImportExcel - SerImpPartInstance)",
                                CreatedAt = now,
                                CreatedDate = now,
                                CreatedBy = who,
                                LogLUDateTime = now,
                                LogLUBy = who
                            };
                            db.PartStockIns.Add(stockInHeader);
                            await db.SaveChangesAsync();
                        }

                        var price = r.Price ?? part.Cost;
                        var vat = r.Vat ?? part.VAT ?? 10m;
                        var beforeTax = Math.Round(qty * price, 2, MidpointRounding.AwayFromZero);
                        var afterTax = Math.Round(beforeTax * (1m + vat / 100m), 2, MidpointRounding.AwayFromZero);
                        var loc = string.IsNullOrWhiteSpace(r.Location) ? (string.IsNullOrWhiteSpace(r.Extra) ? part.Location : r.Extra.Trim()) : r.Location.Trim();

                        db.PartStockInLines.Add(new PartStockInLine
                        {
                            OrgId = t.OrgId,
                            StockInId = stockInHeader.Id,
                            StockInNo = stockInHeader.StockInNo,
                            DealerCode = rowDealer,
                            PartID = part.PartID,
                            PartCode = part.PartCode,
                            PartName = name.Length > 0 ? name : part.PartName,
                            Unit = string.IsNullOrWhiteSpace(r.Unit) ? part.Unit : r.Unit.Trim(),
                            Location = loc,
                            ActualLocationID = loc,
                            Quantity = qty,
                            Price = price,
                            VAT = vat,
                            BeforeTax = beforeTax,
                            AfterTax = afterTax,
                            LogLUDateTime = now,
                            LogLUBy = who
                        });

                        // Tạo thêm lô tồn kho PartInstance tương ứng phiếu nhập (SerImpPartInstance)
                        db.PartInstances.Add(new PartInstance
                        {
                            OrgId = t.OrgId,
                            DealerCode = rowDealer,
                            PartCode = part.PartCode,
                            PartID = part.PartID,
                            Status = "1",
                            StockInNo = stockInHeader.StockInNo,
                            StockInId = stockInHeader.Id,
                            LocationID = loc,
                            Quantity = qty,
                            SIPrice = price,
                            SIVAT = vat,
                            DateIn = now,
                            CreatedAt = now,
                            CreatedDate = now,
                            CreatedBy = who,
                            LogLUDateTime = now,
                            LogLUBy = who
                        });

                        part.Quantity += qty;
                        if (part.InventoryQuantity.HasValue) part.InventoryQuantity = part.InventoryQuantity.Value + qty;
                        part.LogLUDateTime = now;
                        part.LogLUBy = who;
                        inserted++;
                    }
                }

                db.CarSvLogs.Add(new CarSvLog
                {
                    OrgId = t.OrgId,
                    DealerCode = defaultDealer,
                    FuncCode = "W11_IMPORT_" + importType,
                    ErrCode = "OK",
                    DealNo = stockInHeader is not null ? $"{stockInHeader.StockInNo};INS:{inserted}" : $"INS:{inserted};UPD:{updated}",
                    CreatedDateTime = now,
                    CreatedBy = who
                });

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { importType, dealerCode = defaultDealer, stockInNo = stockInHeader?.StockInNo, inserted, updated, total = inserted + updated });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 13. FrmPrint_RepairRO + FrmPrintQuotationReport — Mẫu in RO & Báo giá
        // =====================================================================
        app.MapGet("/api/ops/w11/print-ro-quotation", async (
            string? roNo, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var roQuery = db.RepairOrders.AsNoTracking().Where(r => r.OrgId == t.OrgId);
            var qQuery = db.ServiceQuotations.AsNoTracking().Where(q => q.OrgId == t.OrgId);
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.Trim().ToUpperInvariant();
                roQuery = roQuery.Where(r => r.DealerCode != null && r.DealerCode.ToUpper() == udc);
                qQuery = qQuery.Where(q => q.RONo != null && db.RepairOrders.Any(r =>
                    r.OrgId == t.OrgId && r.RONo.ToUpper() == q.RONo.ToUpper() && r.DealerCode != null && r.DealerCode.ToUpper() == udc));
            }
            if (!string.IsNullOrWhiteSpace(roNo))
            {
                var pat = EscapeLikePattern(roNo.ToUpperInvariant());
                roQuery = roQuery.Where(r => EF.Functions.Like(r.RONo.ToUpper(), pat, "\\"));
                qQuery = qQuery.Where(q => (q.RONo != null && EF.Functions.Like(q.RONo.ToUpper(), pat, "\\")) || EF.Functions.Like(q.QuoteNo.ToUpper(), pat, "\\"));
            }

            var repairOrders = await roQuery.OrderByDescending(r => r.CreatedAt).Take(50)
                .Select(r => new { r.RONo, r.DealerCode, r.LicensePlate, r.Vin, r.CusName, r.Status, r.ROType, r.CheckInDate }).ToListAsync();
            var quotations = await qQuery.OrderByDescending(q => q.CreatedAt).Take(50)
                .Select(q => new { q.QuoteNo, q.RONo, q.PlateNo, q.CusName, q.GrandTotal, q.Status }).ToListAsync();

            var templates = new[]
            {
                new { code = "IN_RO", name = "In RO (Lệnh sửa chữa)" },
                new { code = "PDI_FONT", name = "In Phiếu PDI" },
                new { code = "TIEN_CHAN_DOAN", name = "Phiếu điều tra tiền chuẩn đoán" },
                new { code = "CHECKSHEET_BD", name = "CheckSheet Bảo Dưỡng" },
                new { code = "KTCL_DONG_CO", name = "Phiếu KT chất lượng đại tu động cơ" },
                new { code = "KTCL_HOP_SO", name = "Kiểm tra chất lượng đại tu hộp số" },
                new { code = "KTCBD_SCC", name = "Phiếu kiểm tra cuối bảo dưỡng/SCC" },
                new { code = "KTCL_BODY", name = "Phiếu KT chất lượng sửa chữa đồng sơn" },
                new { code = "KTCLXX_BM01", name = "Bảng KTCLXX (BM.01)" },
                new { code = "KTCLXX_BM02", name = "Bảng KTCLXX (BM.02)" }
            };
            // Chuẩn Ser_ROType (Const.Main.cs:308-315) + FrmPrintQuotationReport.cs:94-146
            var expenseTypes = new[] { "GENERAL", "ROREPAIR", "LOCAL", "ROINSURANCE", "ROWARRANTY" };
            var invoiceTypes = new[] { "ROTOTAL", "ROREPAIR", "ROLOCAL", "ROINSURANCE" };
            var cfg = await db.Configs.AsNoTracking().FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == "OPS_W11_PRINT_RO_OPT");

            return Results.Ok(new { templates, expenseTypes, invoiceTypes, lastOption = cfg?.ConfigValue ?? "", repairOrders, quotations });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w11/print-ro-quotation/preview", async (
            W11PrintRoDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var docNo = (dto.DocNo ?? "").Trim().ToUpperInvariant();
            if (docNo.Length == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_CheckDB_RONotFound", message = "Chưa chọn số RO hoặc số Báo giá." });

            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var ro = await db.RepairOrders.AsNoTracking().FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo.ToUpper() == docNo);
            var quote = await db.ServiceQuotations.AsNoTracking().FirstOrDefaultAsync(q => q.OrgId == t.OrgId && q.QuoteNo.ToUpper() == docNo);
            if (ro is null && quote is null)
                return Results.NotFound(new { error = "ErrCarSv.Ser_RO_CheckDB_RONotFound", docNo });

            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var ownerRo = ro;
                if (ownerRo is null && quote is not null && !string.IsNullOrWhiteSpace(quote.RONo))
                    ownerRo = await db.RepairOrders.AsNoTracking().FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo.ToUpper() == quote.RONo.ToUpper());
                if (ownerRo is null || !string.Equals(ownerRo.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase))
                    return ForbiddenDealer();
            }

            var allowedTemplates = new[]
            {
                "IN_RO", "PDI_FONT", "TIEN_CHAN_DOAN", "CHECKSHEET_BD", "KTCL_DONG_CO",
                "KTCL_HOP_SO", "KTCBD_SCC", "KTCL_BODY", "KTCLXX_BM01", "KTCLXX_BM02"
            };
            var templateCode = string.IsNullOrWhiteSpace(dto.TemplateCode) ? "IN_RO" : dto.TemplateCode.Trim().ToUpperInvariant();
            if (!allowedTemplates.Contains(templateCode, StringComparer.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_Get", templateCode, message = $"Mẫu in '{templateCode}' không hợp lệ." });

            var allowedExpenseTypes = new[] { "GENERAL", "LOCAL", "ROREPAIR", "ROINSURANCE", "ROWARRANTY", "ROTOTAL", "ROLOCAL" };
            var expenseType = string.IsNullOrWhiteSpace(dto.ExpenseType) ? "GENERAL" : dto.ExpenseType.Trim().ToUpperInvariant();
            if (!allowedExpenseTypes.Contains(expenseType, StringComparer.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_Update_New20160514_ExpenseType", expenseType, message = $"Loại chi phí '{expenseType}' không hợp lệ theo chuẩn Ser_ROType." });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                await UpsertConfigAsync(db, t.OrgId, "OPS_W11_PRINT_RO_OPT", $"{templateCode}|{expenseType}", $"Doc={docNo}");
                LogSessionAction(db, t.OrgId, "W11-PRT", "WS_SVC", "FrmPrint_RepairRO", $"Doc={docNo};Tpl={templateCode};Exp={expenseType}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new
                {
                    docNo,
                    templateCode,
                    expenseType,
                    printedAt = DateTime.Now,
                    printedBy = Actor(principal),
                    ro,
                    quotation = quote
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 14. FrmWRptPrintOption + FrmTimeFinishTrackingProgress — In BH & TG sửa
        // =====================================================================
        app.MapGet("/api/ops/w11/print-warranty-option", async (
            string? roNo, string? vatOption, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            var opt = string.IsNullOrWhiteSpace(vatOption) ? "ALL" : vatOption.Trim().ToUpperInvariant();
            var wQuery = db.ServiceWarrantyClaims.AsNoTracking().Where(w => w.OrgId == t.OrgId);
            var trQuery = db.RepairOrders.AsNoTracking().Where(r => r.OrgId == t.OrgId);
            if (!isHtc && !string.IsNullOrWhiteSpace(userDealer))
            {
                var udc = userDealer.Trim().ToUpperInvariant();
                wQuery = wQuery.Where(w => w.DealerCode != null && w.DealerCode.ToUpper() == udc);
                trQuery = trQuery.Where(r => r.DealerCode != null && r.DealerCode.ToUpper() == udc);
            }
            if (!string.IsNullOrWhiteSpace(roNo))
            {
                var pat = EscapeLikePattern(roNo.ToUpperInvariant());
                wQuery = wQuery.Where(w => (w.RONo != null && EF.Functions.Like(w.RONo.ToUpper(), pat, "\\")) || EF.Functions.Like(w.ROWNo.ToUpper(), pat, "\\"));
                trQuery = trQuery.Where(r => EF.Functions.Like(r.RONo.ToUpper(), pat, "\\"));
            }
            var claims = await wQuery.OrderByDescending(w => w.CreatedAt).Take(50)
                .Select(w => new { w.ROWNo, w.RONo, w.DealerCode, w.Vin, w.PlateNo, w.WarrantyType, w.Amount, w.WarrantyStatus, w.CreatedAt })
                .ToListAsync();

            var cfg = await db.Configs.AsNoTracking().FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == "OPS_W11_WARRANTY_PRINT_OPT");
            var tracking = await trQuery
                .OrderByDescending(r => r.CreatedAt)
                .Take(30)
                .Select(r => new { r.RONo, r.DealerCode, r.LicensePlate, r.Status, r.PlanedDeliveryDate, r.ActualDeliveryDate, r.TotalActHours })
                .ToListAsync();

            return Results.Ok(new
            {
                options = new[] { "ALL", "VAT 8%", "VAT 10%" },
                currentOption = cfg?.ConfigValue ?? opt,
                claims,
                tracking
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w11/print-warranty-option/apply", async (
            W11WarrantyPrintTrackDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var vatOpt = string.IsNullOrWhiteSpace(dto.VatOption) ? "ALL" : dto.VatOption.Trim().ToUpperInvariant();
            if (vatOpt is not ("ALL" or "VAT 8%" or "VAT 10%"))
                return Results.BadRequest(new { error = "ErrCarSv.Ser_WarrantyReport_Update", message = "Tùy chọn in phải là ALL, VAT 8% hoặc VAT 10%." });

            var (userDealer, isHtc) = await ResolveHtcScopeAsync(db, t.OrgId, principal);
            RepairOrder? ro = null;
            if (!string.IsNullOrWhiteSpace(dto.RoNo))
            {
                var key = dto.RoNo.Trim().ToUpperInvariant();
                ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo.ToUpper() == key);
                if (ro is null)
                    return Results.NotFound(new { error = "ErrCarSv.Ser_RO_CheckDB_RONotFound", roNo = key });
                if (!isHtc && !string.Equals(ro.DealerCode, userDealer, StringComparison.OrdinalIgnoreCase))
                    return ForbiddenDealer();
                if (!dto.TotalActHours.HasValue || dto.TotalActHours.Value <= 0m)
                    return Results.BadRequest(new { error = "ErrCarSv.Ser_WarrantyReport_Update", roNo = ro.RONo, message = "Phải nhập tổng giờ công thực tế (TotalActHours > 0) khi cập nhật giờ giao xe thực tế." });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                await UpsertConfigAsync(db, t.OrgId, "OPS_W11_WARRANTY_PRINT_OPT", vatOpt, "FrmWRptPrintOption");

                string? updatedRo = null;
                if (ro is not null)
                {
                    ro.TotalActHours = dto.TotalActHours!.Value;
                    ro.ActualDeliveryDate ??= DateTime.Now;
                    ro.LogLUBy = Actor(principal);
                    ro.LogLUDateTime = DateTime.Now;
                    updatedRo = ro.RONo;
                }

                LogSessionAction(db, t.OrgId, "W11-WRPT", "WS_SVC", "FrmWRptPrintOption", $"Opt={vatOpt};RO={updatedRo ?? ""}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { vatOption = vatOpt, updatedRo, totalActHours = dto.TotalActHours });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        return app;
    }
}

public sealed record W11SelectedModelPresetDto(List<string>? ModelCodes = null, string? Description = null);
public sealed record W11SelectInvoiceDto(int FlagExcelGet);
public sealed record W11UpdateDlvStartDateRowDto(string? DlvMnNo, string? Vin);
public sealed record W11UpdateDlvStartDateDto(string? NewDlvStartDate, List<W11UpdateDlvStartDateRowDto>? Rows);
public sealed record W11UpdateContractSalesTypeRowDto(string? DlrContractNo, string? SalesTypeNew);
public sealed record W11UpdateContractSalesTypeDto(List<W11UpdateContractSalesTypeRowDto>? Rows);
public sealed record W11VinListDto(List<string>? Vins);
public sealed record W11UpdateDealActionDto(string? DealNo, string? Vin, string? Action, string? Value, string? FileName = null, string? FilePath = null, string? Remark = null, int? FileIndex = null);
public sealed record W11ErrorLogDto(string? FuncCode, string? ErrCode, string? DealNo = null, string? DealerCode = null, string? CarId = null, string? Vin = null, string? TaskName = null, int? ProgressPercent = null, string? TaskStatus = null);
public sealed record W11ShareDealerRowDto(string? PartCode, decimal? QuantityShare, string? Remark = null);
public sealed record W11ShareDealerSaveDto(string? DealerCode, string? Note, List<W11ShareDealerRowDto>? Rows);
public sealed record W11EmailAutoSendDto(string? AutoDate = null, string? AutoTime = null, string? SendMode = null, string? Description = null, string? FlagActive = null, string? DealerCode = null, string? BatchNo = null, string? AutoDay = null);
public sealed record W11AttachmentMigrateDto(string? RoNo = null);
public sealed record W11RoStatusConfirmDto(string? RoNo, bool? KeepStatus = true, string? TargetStatus = null, string? Reason = null);
public sealed record W11ExcelImportRowDto(string? Code, string? Name, string? Unit = null, decimal? Price = null, string? Extra = null, decimal? Vat = null, decimal? StdManHour = null, decimal? Cost = null, decimal? MinQuantity = null, decimal? Quantity = null, string? TradeMarkCode = null, string? Location = null, string? DealerCode = null);
public sealed record W11ExcelImportDto(string? ImportType, List<W11ExcelImportRowDto>? Rows, string? DealerCode = null);
public sealed record W11PrintRoDto(string? DocNo, string? TemplateCode = null, string? ExpenseType = null);
public sealed record W11WarrantyPrintTrackDto(string? VatOption, string? RoNo = null, decimal? TotalActHours = null);
public sealed record W11RdInvoiceRow(
    string? carId, string vin, string? engineNo, string modelCode, string modelName,
    string specCode, string specDesc, string? actualSpec, string? colorCode, string? dealerCode,
    string? coNo, string? cqNo, string? declarationNo, string? mortageBankCode,
    string? guaranteeNo, string? pgBankCode, string? pgBankCodeMonitor, DateTime? pgdDateExpired,
    string? htcInvoiceNo, string? tcgInvoiceNo, string? invoiceNoFactory, string? dealerContractNo,
    DateTime? docReqDate, string? drListCode);

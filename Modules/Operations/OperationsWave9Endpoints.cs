using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// MiniHTC Wave 9 — Cụm 12 màn hình Operations / Common / Utility / Bank / DMS40 / ServiceClient (0 dòng sửa Program.cs):
/// 1. TERP.HTCClient/Views/Common/FrmSearchVinForCBreq.cs (Tìm VIN cho Yêu cầu đóng thùng CBReq)
/// 2. TERP.HTCClient/Views/Common/FrmSearchVinForHTCInvoice.cs (Tìm VIN xuất Hóa đơn HTC)
/// 3. TERP.HTCClient/Views/Common/FrmSearchVinForPL.cs (Tìm VIN cho Packing List / PDI_VIN_Get)
/// 4. TERP.HTCClient/Views/Common/FrmSearchVinForTCGInvoice.cs (Tìm VIN xuất Hóa đơn TCG)
/// 5. TERP.HTCClient/Views/Common/FrmSearchVinRearCBTransReqDT.cs (Tìm VIN điều chuyển lệnh đóng thùng)
/// 6. TERP.HTCClient/Views/Common/FrmSearchVinRearTransReq.cs (Tìm VIN điều chuyển kho)
/// 7. TERP.HTCClient/Views/Sales/DMS40/FrmSearchCarVin.cs (Tìm kiếm xe SO cho Hợp đồng đại lý DMS40)
/// 8. TERP.HTCClient/Views/Sales/DMS40/FrmDMS40_AutoFill.cs (Tiện ích điền nhanh giá trị DMS40)
/// 9. V20/TERP.HTCServiceClient/Views/Common/FrmAutoFillMulti.cs (Tiện ích điền nhanh đa trường HTCServiceClient)
/// 10. TERP.HTCClient/Views/Admin/Product/FrmShowPopupModel.cs (Popup chọn nhiều Model hoạt động)
/// 11. TERP.HTCClient/Views/Sales/Payment/FrmSearchGuarantee.cs (Tra cứu Bảo lãnh/LC cho Giao dịch ngân hàng)
/// 12. TERP.HTCClient/Views/Sales/Payment/FrmPopupChonMauNHInHoiPhieu.cs (Chọn mẫu Ngân hàng in hối phiếu)
/// </summary>
public static class OperationsWave9Endpoints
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
        string[] fmts = { "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "dd/MM/yyyy", "yyyy-MM" };
        if (DateTime.TryParseExact(raw, fmts, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return d;
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
            return d;
        return null;
    }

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

    private static Dictionary<string, string> ParseJsonDict(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new(StringComparer.OrdinalIgnoreCase);
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static readonly (string Code, string Name)[] BankBillTemplates =
    {
        ("BIDV", "Ngân hàng TMCP Đầu tư và Phát triển Việt Nam"),
        ("EXIMBANK", "Ngân hàng TMCP Xuất Nhập Khẩu Việt Nam"),
        ("MBBANK", "Ngân hàng TMCP Quân Đội"),
        ("VIETINBANK", "Ngân hàng TMCP Công Thương Việt Nam"),
        ("VIETCOMBANK", "Ngân hàng TMCP Ngoại Thương Việt Nam"),
        ("VPBANK", "Ngân hàng TMCP Việt Nam Thịnh Vượng")
    };

    private static readonly (string Code, string Name)[] ServiceRoTypes =
    {
        ("BDD", "Bảo dưỡng định kỳ (BDD)"),
        ("SCC", "Sửa chữa chung (SCC)"),
        ("SCD", "Sửa chữa đồng (SCD)"),
        ("SCS", "Sửa chữa sơn (SCS)")
    };

    private static async Task<string?> ResolveDealerScopeAsync(AppDbContext db, Guid orgId, ClaimsPrincipal principal)
    {
        var actor = Actor(principal);
        if (string.IsNullOrWhiteSpace(actor)) return null;
        var norm = actor.Trim().ToUpperInvariant();
        var user = await db.SysUsers.AsNoTracking()
            .FirstOrDefaultAsync(u => u.OrgId == orgId && u.UserCode.ToUpper() == norm);
        if (user is null || string.Equals(user.FlagSysAdmin, "1", StringComparison.OrdinalIgnoreCase))
            return null;
        if (string.IsNullOrWhiteSpace(user.DealerCode)) return null;
        var dc = user.DealerCode.Trim();
        if (string.Equals(dc, "HTC", StringComparison.OrdinalIgnoreCase) || string.Equals(dc, "HTC.PUBLIC", StringComparison.OrdinalIgnoreCase))
            return null;
        var dealer = await db.Dealers.AsNoTracking()
            .FirstOrDefaultAsync(d => d.OrgId == orgId && d.DealerCode.ToUpper() == dc.ToUpperInvariant());
        if (dealer is not null && string.Equals(dealer.FlagDirect, "1", StringComparison.OrdinalIgnoreCase))
            return null;
        return dc;
    }

    private static readonly (string Code, string Name)[] ServiceExpenseTypes =
    {
        ("ROREPAIR", "Khách hàng sửa chữa (ROREPAIR)"),
        ("ROINSURANCE", "Bảo hiểm thanh toán (ROINSURANCE)"),
        ("ROWARRANTY", "Bảo hành (ROWARRANTY)"),
        ("LOCAL", "Nội bộ đại lý (LOCAL)")
    };

    public static WebApplication MapOperationsWave9Endpoints(this WebApplication app)
    {
        // =====================================================================
        // 1. FrmSearchVinForCBreq.cs — Tìm VIN cho Yêu cầu đóng thùng (CBReq)
        // Nguồn: TERP.HTCClient/Views/Common/FrmSearchVinForCBreq.cs:40-375
        // =====================================================================
        app.MapGet("/api/ops/w9/search-vin-cbreq", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? modelCode, string? specCode, string? colorCode,
            string? plNo, string? storageCode, string? cbReqNo,
            bool? isNotYcdt, bool? chuaTaoLenhDongThung, bool? isVinCdt,
            int? page, int? pageSize) =>
        {
            var onlyNotYcdt = isNotYcdt ?? true;
            var onlyNotRearCb = chuaTaoLenhDongThung ?? false;
            var onlyCdt = isVinCdt ?? true;

            var q = db.CarVinMasters.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = EscapeLikePattern(vin);
                q = q.Where(c => EF.Functions.Like(c.VIN, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.ModelCode != null && c.ModelCode.ToUpper() == mc);
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sp = specCode.Trim().ToUpperInvariant();
                q = q.Where(c => (c.SpecCode != null && c.SpecCode.ToUpper() == sp) || (c.ActualSpec != null && c.ActualSpec.ToUpper() == sp));
            }
            if (!string.IsNullOrWhiteSpace(colorCode))
            {
                var cc = colorCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.ColorCode != null && c.ColorCode.ToUpper() == cc);
            }
            if (!string.IsNullOrWhiteSpace(plNo))
            {
                var pat = EscapeLikePattern(plNo);
                q = q.Where(c => c.PackingListNo != null && EF.Functions.Like(c.PackingListNo, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(storageCode))
            {
                var st = storageCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.StorageCodeCurrent != null && c.StorageCodeCurrent.ToUpper() == st);
            }
            if (onlyCdt)
            {
                // Nguồn CVTypeCB.ChuaDongThung = "N" (Const.Main.cs:671), đồng thời giữ tương thích bản cũ ("CHUA_DONG_THUNG"/"CDT"/null)
                q = q.Where(c => c.TypeCB == "N" || c.TypeCB == null || c.TypeCB == "" || c.TypeCB == "CHUA_DONG_THUNG" || c.TypeCB == "CDT");
            }

            var cars = await q.OrderBy(c => c.VIN).AsNoTracking().ToListAsync();
            var vins = cars.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            // Đọc các dòng Sto_CBReqDetail & CBReqDetail đang hiệu lực (Status != R, C)
            var activeStoCb = await (from d in db.StoCBReqDtls.Where(x => x.OrgId == t.OrgId && x.CBReqDtlStatus != "R" && x.CBReqDtlStatus != "C")
                                     join h in db.StoCBReqs.Where(x => x.OrgId == t.OrgId) on d.StoCBReqId equals h.Id
                                     select new { d.VIN, h.CBReqNo, d.CBReqDtlStatus, d.StorageCodeTo }).ToListAsync();
            var activeCb = await (from d in db.CBReqDetails.Where(x => x.OrgId == t.OrgId && x.CBReqDtlStatus != "R" && x.CBReqDtlStatus != "C")
                                  join h in db.CBReqs.Where(x => x.OrgId == t.OrgId) on d.CBReqId equals h.Id
                                  select new { d.VIN, h.CBReqNo, CBReqDtlStatus = d.CBReqDtlStatus ?? h.Status, d.StorageCodeTo }).ToListAsync();

            var cbByVin = activeStoCb.Concat(activeCb)
                .Where(x => vins.Contains(x.VIN, StringComparer.OrdinalIgnoreCase))
                .GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var activeRearCb = await (from d in db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && x.RearCBDtlStatus != "R" && x.RearCBDtlStatus != "C")
                                      join h in db.StoRearCBs.Where(x => x.OrgId == t.OrgId) on d.StoRearCBId equals h.Id
                                      select new { d.VIN, h.StoRearCBNo, d.RearCBDtlStatus, d.CBReqNo }).ToListAsync();
            var rearByVinCb = activeRearCb
                .Where(x => vins.Contains(x.VIN, StringComparer.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(x.CBReqNo))
                .GroupBy(x => $"{x.VIN}|{x.CBReqNo}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var rearByVinFallback = activeRearCb
                .Where(x => vins.Contains(x.VIN, StringComparer.OrdinalIgnoreCase))
                .GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var cbNoFilter = (cbReqNo ?? "").Trim();
            var filtered = cars.Where(c =>
            {
                cbByVin.TryGetValue(c.VIN, out var cb);
                if (onlyNotYcdt && cb is not null) return false;
                if (!onlyNotYcdt && cb is null) return false;
                if (cbNoFilter.Length > 0 && (cb is null || !cb.CBReqNo.StartsWith(cbNoFilter, StringComparison.OrdinalIgnoreCase)))
                    return false;

                var rear = cb is not null && rearByVinCb.TryGetValue($"{c.VIN}|{cb.CBReqNo}", out var rPair)
                    ? rPair
                    : (cb is null && rearByVinFallback.TryGetValue(c.VIN, out var rOnly) ? rOnly : null);
                if (onlyNotRearCb && rear is not null) return false;
                return true;
            }).ToList();

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = filtered.Count;
            var pageRows = filtered.Skip((p - 1) * ps).Take(ps).ToList();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var items = pageRows.Select((c, idx) =>
            {
                specs.TryGetValue(c.SpecCode ?? "", out var specDesc);
                specs.TryGetValue(c.ActualSpec ?? "", out var actualSpecDesc);
                colors.TryGetValue($"{c.ModelCode}|{c.ColorCode}", out var co);
                cbByVin.TryGetValue(c.VIN, out var cb);
                var rear = cb is not null && rearByVinCb.TryGetValue($"{c.VIN}|{cb.CBReqNo}", out var rPair)
                    ? rPair
                    : (cb is null && rearByVinFallback.TryGetValue(c.VIN, out var rOnly) ? rOnly : null);
                var colorNameVn = co is null ? null : $"{co.ColorExtNameVN ?? co.ColorCode}/{co.ColorIntNameVN ?? ""}".TrimEnd('/');
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    c.VIN,
                    c.ModelCode,
                    c.SpecCode,
                    specDesc,
                    c.ActualSpec,
                    actualSpecDesc,
                    c.EngineNo,
                    c.SerialNo,
                    c.ColorCode,
                    colorNameVn,
                    storageCodeCurrent = c.StorageCodeCurrent ?? c.StorageCodeInit,
                    c.PackingListNo,
                    c.TypeCB,
                    cbReqNo = cb?.CBReqNo,
                    cbReqDtlStatus = cb?.CBReqDtlStatus,
                    storageCodeTo = cb?.StorageCodeTo,
                    stoRearCBNo = rear?.StoRearCBNo,
                    rearCBDtlStatus = rear?.RearCBDtlStatus
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w9/search-vin-cbreq/select", async (
            W9VinSelectionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var vins = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
            if (vins.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_Get", message = "Chưa chọn VIN nào cho Yêu cầu đóng thùng!" });

            var found = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN.ToUpper()))
                .Select(c => new { c.VIN, c.ModelCode, c.SpecCode, c.ActualSpec, c.ColorCode, c.EngineNo, c.StorageCodeCurrent, c.SerialNo })
                .ToListAsync();
            if (found.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_Get", message = "Không tìm thấy VIN hợp lệ trong hệ thống!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W9-CB", "WSHTC", "FrmSearchVinForCBreq", $"SelectedVins={found.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = found.Count, items = found });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 2. FrmSearchVinForHTCInvoice.cs — Tìm VIN cho Hóa đơn HTC
        // Nguồn: TERP.HTCClient/Views/Common/FrmSearchVinForHTCInvoice.cs:44-466
        // =====================================================================
        app.MapGet("/api/ops/w9/search-vin-htcinvoice", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? drListNo, string? drCreateDateFrom, string? drCreateDateTo,
            string? tcgInvDateFrom, string? tcgInvDateTo, string? tlxxDateFrom, string? tlxxDateTo,
            string? docRequestType, string? dealerCode, string? flagIsHtc,
            string? flagInvoice, bool? getForAdj,
            int? page, int? pageSize) =>
        {
            var isAdj = getForAdj ?? false;
            var invFlag = (flagInvoice ?? "NORMAL").Trim().ToUpperInvariant();
            if (invFlag != "NORMAL" && invFlag != "SPECIAL")
                return Results.BadRequest(new { error = "VAT_HTCInvoice_ImportX", message = "flagInvoice chỉ nhận NORMAL hoặc SPECIAL!" });

            var q = db.CarVinMasters.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = EscapeLikePattern(vin);
                q = q.Where(c => EF.Functions.Like(c.VIN, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(flagIsHtc))
            {
                var fh = flagIsHtc.Trim();
                q = q.Where(c => c.FlagisHTC == fh);
            }
            if (!isAdj)
            {
                q = q.Where(c => c.SellStatus == null || c.SellStatus != "OS_HTC");
            }

            var cars = await q.OrderBy(c => c.VIN).AsNoTracking().ToListAsync();
            var carIds = cars.Where(c => !string.IsNullOrWhiteSpace(c.CarId)).Select(c => c.CarId!).Distinct().ToList();
            var vins = cars.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var docJoinA = await (from dc in db.DocReqCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.Vin))
                                  join dh in db.DocReqs.Where(x => x.OrgId == t.OrgId) on dc.DocReqId equals dh.Id
                                  select new
                                  {
                                      Key = dc.Vin,
                                      DRListCode = dc.DRListCode ?? dh.DocReqNo,
                                      TypeCRR = dh.TypeCRR,
                                      DRDtlStatus = dc.DRDtlStatus,
                                      dh.CreatedAt
                                  }).ToListAsync();
            var docJoinB = await (from dc in db.CarDocRequestCars.Where(x => x.OrgId == t.OrgId && (carIds.Contains(x.CarId) || vins.Contains(x.CarId)))
                                  join dh in db.CarDocRequests.Where(x => x.OrgId == t.OrgId) on dc.RequestId equals dh.Id
                                  select new
                                  {
                                      Key = dc.CarId,
                                      DRListCode = dc.DRListCode ?? dh.RequestNo,
                                      TypeCRR = dc.CarDocReqTypeCRR ?? dh.TypeCRR,
                                      DRDtlStatus = dc.DRDtlStatus ?? dh.Status,
                                      dh.CreatedAt
                                  }).ToListAsync();
            var docByKey = docJoinA.Concat(docJoinB)
                .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var doRows = await (from d in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.Vin))
                                join h in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId) on d.DoId equals h.Id
                                select new
                                {
                                    d.Vin,
                                    DeliveryOrderStatus = h.Status,
                                    d.ConfirmStatus,
                                    TlxxDate = h.Approved2At ?? h.CreatedAt,
                                    FinishDTime = d.DeliveryEndDate ?? h.DeliveredAt
                                }).ToListAsync();
            var doByVin = doRows.GroupBy(x => x.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var htcDetails = await (from d in db.VatHtcInvoiceDetails.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN))
                                    join h in db.VatHtcInvoices.Where(x => x.OrgId == t.OrgId) on d.HTCInvoiceCode equals h.HTCInvoiceCode
                                    select new { d.VIN, d.HTCInvoiceCode, d.HTCStatusDetail, h.VatHTCStatus, h.InvoiceAdjType, h.SourceInvoiceCode }).ToListAsync();
            var htcByVin = htcDetails.GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var tcgDetails = await (from d in db.VatTcgInvoiceDetails.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN))
                                    join h in db.VatTcgInvoices.Where(x => x.OrgId == t.OrgId) on d.TCGInvoiceCode equals h.TCGInvoiceCode
                                    select new { d.VIN, d.TCGInvoiceCode, d.InvoiceNoFactory, d.TCGStatusDetail, h.VatTCGStatus, h.TCGInvoiceDate }).ToListAsync();
            var tcgByVin = tcgDetails.GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.FirstOrDefault(x => x.VatTCGStatus != "R" && x.VatTCGStatus != "C") ?? g.First(), StringComparer.OrdinalIgnoreCase);

            var setups = (await db.InvoiceSetups.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1").AsNoTracking().ToListAsync())
                .GroupBy(s => s.ModelCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var drPat = (drListNo ?? "").Trim();
            var wantTypeCrr = (docRequestType ?? "").Trim().ToUpperInvariant();
            var dtFrom = TryParseDate(drCreateDateFrom);
            var dtTo = TryParseDate(drCreateDateTo);
            var invDtFrom = TryParseDate(tcgInvDateFrom);
            var invDtTo = TryParseDate(tcgInvDateTo);
            var tlxxFrom = TryParseDate(tlxxDateFrom);
            var tlxxTo = TryParseDate(tlxxDateTo);

            var filtered = cars.Where(c =>
            {
                docByKey.TryGetValue(c.VIN, out var drByVin);
                docByKey.TryGetValue(c.CarId ?? "", out var drByCar);
                var dr = drByVin ?? drByCar;
                doByVin.TryGetValue(c.VIN, out var doInfo);
                tcgByVin.TryGetValue(c.VIN, out var tcg);
                htcByVin.TryGetValue(c.VIN, out var htcList);

                if (drPat.Length > 0 && (dr is null || !dr.DRListCode.Contains(drPat, StringComparison.OrdinalIgnoreCase)))
                    return false;
                if (dtFrom.HasValue && dr is not null && dr.CreatedAt < dtFrom.Value) return false;
                if (dtTo.HasValue && dr is not null && dr.CreatedAt >= dtTo.Value.AddDays(1)) return false;
                if (invDtFrom.HasValue && (tcg?.TCGInvoiceDate is null || tcg.TCGInvoiceDate < invDtFrom.Value)) return false;
                if (invDtTo.HasValue && (tcg?.TCGInvoiceDate is null || tcg.TCGInvoiceDate >= invDtTo.Value.AddDays(1))) return false;
                if (tlxxFrom.HasValue && (doInfo is null || doInfo.TlxxDate < tlxxFrom.Value)) return false;
                if (tlxxTo.HasValue && (doInfo is null || doInfo.TlxxDate >= tlxxTo.Value.AddDays(1))) return false;

                if (tcg is not null && (string.Equals(tcg.VatTCGStatus, "R", StringComparison.OrdinalIgnoreCase) || string.Equals(tcg.VatTCGStatus, "C", StringComparison.OrdinalIgnoreCase)))
                    return false;

                if (isAdj)
                {
                    if (htcList is null || htcList.Count == 0) return false;
                    var hasRootF = htcList.Any(x => string.Equals(x.HTCStatusDetail, "F", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(x.VatHTCStatus, "R", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(x.VatHTCStatus, "C", StringComparison.OrdinalIgnoreCase));
                    if (!hasRootF) return false;
                    if (htcList.Any(x => string.Equals(x.HTCStatusDetail, "P", StringComparison.OrdinalIgnoreCase)))
                        return false;
                    if (Math.Abs((c.UnitPriceActual ?? 0m) - (c.TInvoicePrice ?? 0m)) == 0m)
                        return false;
                    if (c.FlagInvoiceAdj is not null && !string.Equals(c.FlagInvoiceAdj, "1", StringComparison.OrdinalIgnoreCase))
                        return false;
                    if (dr is not null && dr.DRDtlStatus is not ("A1" or "A2" or "F"))
                        return false;
                    return true;
                }

                // Normal: loại VIN đã có VAT_HTCInvoiceDetail ở trạng thái A/F/P
                if (htcList is not null && htcList.Any(x => x.HTCStatusDetail is "A" or "F" or "P"))
                    return false;

                if (invFlag != "SPECIAL")
                {
                    var allowedTypes = wantTypeCrr.Length > 0 ? new[] { wantTypeCrr } : new[] { "NORMAL", "DEALER" };
                    if (dr is not null)
                    {
                        if (!allowedTypes.Contains(dr.TypeCRR, StringComparer.OrdinalIgnoreCase))
                            return false;
                        if (dr.DRDtlStatus is not ("A1" or "A2"))
                            return false;
                    }
                    else if (wantTypeCrr.Length > 0)
                    {
                        return false;
                    }
                    if (doInfo is not null && (doInfo.DeliveryOrderStatus is not ("A2" or "F") || doInfo.ConfirmStatus is not ("A" or "F")))
                        return false;
                }

                if (setups.TryGetValue(c.ModelCode ?? "", out var setup))
                {
                    if (setup.FlagInvoiceHTMV == "1" && string.IsNullOrWhiteSpace(c.InvoiceNoFactory) && string.IsNullOrWhiteSpace(tcg?.InvoiceNoFactory))
                        return false;
                    if (setup.FlagInvoiceTCG == "1" && (tcg is null || !string.Equals(tcg.VatTCGStatus, "F", StringComparison.OrdinalIgnoreCase)))
                        return false;
                }
                return true;
            }).ToList();

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = filtered.Count;
            var pageRows = filtered.Skip((p - 1) * ps).Take(ps).ToList();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var items = pageRows.Select((c, idx) =>
            {
                specs.TryGetValue(c.SpecCode ?? "", out var specDesc);
                specs.TryGetValue(c.ActualSpec ?? "", out var actualSpecDesc);
                colors.TryGetValue($"{c.ModelCode}|{c.ColorCode}", out var co);
                docByKey.TryGetValue(c.VIN, out var drByVin);
                docByKey.TryGetValue(c.CarId ?? "", out var drByCar);
                var dr = drByVin ?? drByCar;
                doByVin.TryGetValue(c.VIN, out var doInfo);
                tcgByVin.TryGetValue(c.VIN, out var tcg);
                var colorNameVn = co is null ? null : $"{co.ColorExtNameVN ?? co.ColorCode}/{co.ColorIntNameVN ?? ""}".TrimEnd('/');
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    c.VIN,
                    c.ModelCode,
                    c.SpecCode,
                    specDesc,
                    c.ActualSpec,
                    actualSpecDesc,
                    c.EngineNo,
                    c.SerialNo,
                    c.ColorCode,
                    colorNameVn,
                    storageCodeCurrent = c.StorageCodeCurrent ?? c.StorageCodeInit,
                    c.DealerCode,
                    c.FlagisHTC,
                    drListCode = dr?.DRListCode,
                    typeCRR = dr?.TypeCRR,
                    finishDTime = doInfo?.FinishDTime,
                    c.CabinCONo,
                    c.CabinInvoiceNo,
                    c.CabinInvoiceDate,
                    c.InvoiceNoFactory,
                    tcgInvoiceCode = tcg?.TCGInvoiceCode
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w9/search-vin-htcinvoice/select", async (
            W9VinSelectionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var vins = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
            if (vins.Count == 0)
                return Results.BadRequest(new { error = "VAT_HTCInvoice_ImportX", message = "Chưa chọn VIN nào để xuất hóa đơn HTC!" });

            var found = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN.ToUpper()))
                .Select(c => new { c.VIN, c.ModelCode, c.SpecCode, c.ActualSpec, c.ColorCode, c.DealerCode, c.CabinInvoiceNo, c.FlagisHTC })
                .ToListAsync();
            if (found.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_Get", message = "Không tìm thấy VIN hợp lệ!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W9-HTCI", "WSHTC", "FrmSearchVinForHTCInvoice", $"SelectedVins={found.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = found.Count, items = found });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 3. FrmSearchVinForPL.cs — Tìm VIN cho Packing List (PDI_VIN_Get)
        // Nguồn: TERP.HTCClient/Views/Common/FrmSearchVinForPL.cs:34-180
        // =====================================================================
        app.MapGet("/api/ops/w9/search-vin-pl", async (
            AppDbContext db, ITenantContext t,
            string? orderNoMmsDelivery, string? ordMonthMmsDelivery,
            string? vin, string? specCode, string? ordCategoryTypeDelivery, string? pdiStorageStatus, string? flagActive,
            int? page, int? pageSize) =>
        {
            var cat = string.IsNullOrWhiteSpace(ordCategoryTypeDelivery) ? "MTO" : ordCategoryTypeDelivery.Trim().ToUpperInvariant();
            var stoStatus = string.IsNullOrWhiteSpace(pdiStorageStatus) ? "P" : pdiStorageStatus.Trim().ToUpperInvariant();

            var q = db.StoragePdiVins.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagActive))
            {
                var fa = flagActive.Trim();
                q = q.Where(x => x.FlagActive == fa);
            }
            if (!string.IsNullOrWhiteSpace(orderNoMmsDelivery))
            {
                var pat = EscapeLikePattern(orderNoMmsDelivery);
                q = q.Where(x => x.OrderNoMMSDelivery != null && EF.Functions.Like(x.OrderNoMMSDelivery, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(ordMonthMmsDelivery))
            {
                var ym = ordMonthMmsDelivery.Trim();
                if (ym.Length >= 7) ym = ym[..7];
                var pat = EscapeLikePattern(ym);
                q = q.Where(x => x.OrdMonthMMSDelivery != null && EF.Functions.Like(x.OrdMonthMMSDelivery, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = EscapeLikePattern(vin);
                q = q.Where(x => EF.Functions.Like(x.VIN, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sp = specCode.Trim().ToUpperInvariant();
                q = q.Where(x => x.SpecCode != null && x.SpecCode.ToUpper() == sp);
            }
            if (!string.Equals(cat, "ALL", StringComparison.OrdinalIgnoreCase))
            {
                q = q.Where(x => x.OrdCategoryTypeMMSDelivery != null && x.OrdCategoryTypeMMSDelivery.ToUpper() == cat);
            }
            if (!string.Equals(stoStatus, "ALL", StringComparison.OrdinalIgnoreCase))
            {
                q = q.Where(x => x.PDIStorageStatus != null && x.PDIStorageStatus.ToUpper() == stoStatus);
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await q.CountAsync();
            var rows = await q.OrderBy(x => x.VIN).Skip((p - 1) * ps).Take(ps).AsNoTracking().ToListAsync();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc, StringComparer.OrdinalIgnoreCase);

            var items = rows.Select((x, idx) =>
            {
                specs.TryGetValue(x.SpecCode ?? "", out var specDesc);
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    x.VIN,
                    x.OrderNoMMSDelivery,
                    x.OrdMonthMMSDelivery,
                    x.SpecCode,
                    specDescription = specDesc,
                    x.ColorCode,
                    x.OrderMonthActual,
                    x.EngineNo,
                    x.KeyNo,
                    x.FlagActive,
                    x.Remark,
                    x.VINYear,
                    ordCategoryTypeDelivery = x.OrdCategoryTypeMMSDelivery,
                    x.PDIStorageStatus
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w9/search-vin-pl/select", async (
            W9VinSelectionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var vins = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
            if (vins.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_Get", message = "Chưa chọn VIN nào cho Packing List!" });

            var found = await db.StoragePdiVins
                .Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN.ToUpper()))
                .Select(x => new { x.VIN, x.OrderNoMMSDelivery, x.OrdMonthMMSDelivery, x.SpecCode, x.ColorCode, x.EngineNo, x.KeyNo, x.VINYear })
                .ToListAsync();
            if (found.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_Get", message = "Không tìm thấy VIN hợp lệ trong kho PDI!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W9-PL", "WSHTC", "FrmSearchVinForPL", $"SelectedVins={found.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = found.Count, items = found });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 4. FrmSearchVinForTCGInvoice.cs — Tìm VIN cho Hóa đơn TCG
        // Nguồn: TERP.HTCClient/Views/Common/FrmSearchVinForTCGInvoice.cs:50-585
        // =====================================================================
        app.MapGet("/api/ops/w9/search-vin-tcginvoice", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? drListNo, string? drCreateDateFrom, string? drCreateDateTo,
            string? docRequestType, string? dealerCode, string? flagIsHtc,
            int? type, string? flagInvoice,
            int? page, int? pageSize) =>
        {
            var modeType = type ?? 0; // 0: Root, 1: Adj
            if (modeType != 0 && modeType != 1)
                return Results.BadRequest(new { error = "VAT_TCGInvoice_ImportX_Input_Car_CarTblInvalid", message = "Tham số type chỉ nhận 0 (Hóa đơn gốc) hoặc 1 (Điều chỉnh)!" });

            var invFlag = (flagInvoice ?? "NORMAL").Trim().ToUpperInvariant();
            if (invFlag != "NORMAL" && invFlag != "SPECIAL")
                return Results.BadRequest(new { error = "VAT_TCGInvoice_ImportX_Input_FlagisHTCInvalid", message = "flagInvoice chỉ nhận NORMAL hoặc SPECIAL!" });

            var q = db.CarVinMasters.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = EscapeLikePattern(vin);
                q = q.Where(c => EF.Functions.Like(c.VIN, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(flagIsHtc))
            {
                var fh = flagIsHtc.Trim();
                q = q.Where(c => c.FlagisHTC == fh);
            }

            var cars = await q.OrderBy(c => c.VIN).AsNoTracking().ToListAsync();
            var carIds = cars.Where(c => !string.IsNullOrWhiteSpace(c.CarId)).Select(c => c.CarId!).Distinct().ToList();
            var vins = cars.Select(c => c.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var docJoinA = await (from dc in db.DocReqCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.Vin))
                                  join dh in db.DocReqs.Where(x => x.OrgId == t.OrgId) on dc.DocReqId equals dh.Id
                                  select new
                                  {
                                      Key = dc.Vin,
                                      DRListCode = dc.DRListCode ?? dh.DocReqNo,
                                      TypeCRR = dh.TypeCRR,
                                      DRDtlStatus = dc.DRDtlStatus,
                                      dh.CreatedAt
                                  }).ToListAsync();
            var docJoinB = await (from dc in db.CarDocRequestCars.Where(x => x.OrgId == t.OrgId && (carIds.Contains(x.CarId) || vins.Contains(x.CarId)))
                                  join dh in db.CarDocRequests.Where(x => x.OrgId == t.OrgId) on dc.RequestId equals dh.Id
                                  select new
                                  {
                                      Key = dc.CarId,
                                      DRListCode = dc.DRListCode ?? dh.RequestNo,
                                      TypeCRR = dc.CarDocReqTypeCRR ?? dh.TypeCRR,
                                      DRDtlStatus = dc.DRDtlStatus ?? dh.Status,
                                      dh.CreatedAt
                                  }).ToListAsync();
            var docByKey = docJoinA.Concat(docJoinB)
                .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var doRows = await (from d in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.Vin))
                                join h in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId) on d.DoId equals h.Id
                                select new { d.Vin, DeliveryOrderStatus = h.Status, d.ConfirmStatus }).ToListAsync();
            var doByVin = doRows.GroupBy(x => x.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var tcgDetails = await (from d in db.VatTcgInvoiceDetails.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN))
                                    join h in db.VatTcgInvoices.Where(x => x.OrgId == t.OrgId) on d.TCGInvoiceCode equals h.TCGInvoiceCode
                                    select new
                                    {
                                        d.VIN,
                                        d.TCGInvoiceCode,
                                        d.TInvoicePrice,
                                        d.TCGUnitPrice,
                                        d.CustomsClearanceDate,
                                        d.InvoiceNoFactory,
                                        d.TCGStatusDetail,
                                        h.VatTCGStatus,
                                        h.TCGInvoiceDate,
                                        h.SourceInvoiceCode,
                                        h.InvoiceAdjType
                                    }).ToListAsync();
            var tcgByVin = tcgDetails.GroupBy(x => x.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc, s.AssemblyStatus }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var setups = (await db.InvoiceSetups.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1").AsNoTracking().ToListAsync())
                .GroupBy(s => s.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var excludedTcgModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "HR-CKD", "EU-CKD", "K47-CKD", "TM HEV-CKD" };
            var drPat = (drListNo ?? "").Trim();
            var wantTypeCrr = (docRequestType ?? "").Trim().ToUpperInvariant();
            var dtFrom = TryParseDate(drCreateDateFrom);
            var dtTo = TryParseDate(drCreateDateTo);

            var filtered = cars.Where(c =>
            {
                docByKey.TryGetValue(c.VIN, out var drByVin);
                docByKey.TryGetValue(c.CarId ?? "", out var drByCar);
                var dr = drByVin ?? drByCar;
                doByVin.TryGetValue(c.VIN, out var doInfo);
                tcgByVin.TryGetValue(c.VIN, out var tcgList);
                var tcg = tcgList?.FirstOrDefault(x => x.VatTCGStatus != "R" && x.VatTCGStatus != "C") ?? tcgList?.FirstOrDefault();

                if (drPat.Length > 0 && (dr is null || !dr.DRListCode.Contains(drPat, StringComparison.OrdinalIgnoreCase)))
                    return false;
                if (invFlag != "SPECIAL" && wantTypeCrr.Length > 0 && (dr is null || !string.Equals(dr.TypeCRR, wantTypeCrr, StringComparison.OrdinalIgnoreCase)))
                    return false;
                if (dtFrom.HasValue && dr is not null && dr.CreatedAt < dtFrom.Value) return false;
                if (dtTo.HasValue && dr is not null && dr.CreatedAt >= dtTo.Value.AddDays(1)) return false;

                if (modeType == 1)
                {
                    if (tcgList is null || tcgList.Count == 0) return false;
                    var rootOk = tcgList.FirstOrDefault(x =>
                        string.Equals(x.TCGStatusDetail, "F", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(x.VatTCGStatus, "R", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(x.VatTCGStatus, "C", StringComparison.OrdinalIgnoreCase)
                        && (string.Equals(x.InvoiceAdjType, "INVOICEROOT", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(x.InvoiceAdjType, "INVOICEREPLACE", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(x.SourceInvoiceCode, "INVOICEROOT", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(x.SourceInvoiceCode, "INVOICEREPLACE", StringComparison.OrdinalIgnoreCase)
                            || string.IsNullOrWhiteSpace(x.InvoiceAdjType)));
                    if (rootOk is null) return false;
                    if (tcgList.Any(x => string.Equals(x.InvoiceAdjType, "INVOICEADJ", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(x.TCGStatusDetail, "P", StringComparison.OrdinalIgnoreCase)))
                        return false;
                    var diff = Math.Abs(rootOk.TInvoicePrice - (rootOk.TCGUnitPrice ?? c.UnitPriceActual ?? 0m));
                    return diff != 0m;
                }

                // Mode Root (type == 0): loại VIN đã có VAT_TCGInvoiceDetail A/F/P, loại 4 model CKD loại trừ, kiểm CBU/CKD & DO/DR
                if (tcgList is not null && tcgList.Any(x => x.TCGStatusDetail is "A" or "F" or "P"))
                    return false;
                if (!string.IsNullOrWhiteSpace(c.ModelCode) && excludedTcgModels.Contains(c.ModelCode))
                    return false;

                if (setups.TryGetValue(c.ModelCode ?? "", out var setup) && setup.FlagInvoiceTCG == "0")
                    return false;

                if (invFlag != "SPECIAL")
                {
                    if (doInfo is not null && (doInfo.DeliveryOrderStatus is not ("A2" or "F") || doInfo.ConfirmStatus is not ("A" or "F")))
                        return false;
                    if (dr is not null && dr.DRDtlStatus is not ("A1" or "A2"))
                        return false;
                }

                specs.TryGetValue(c.SpecCode ?? "", out var sp);
                if (string.Equals(sp?.AssemblyStatus, "CBU", StringComparison.OrdinalIgnoreCase))
                {
                    if (!c.CustomsClearanceDate.HasValue && (tcg is null || !tcg.CustomsClearanceDate.HasValue))
                        return false;
                }
                else if (string.Equals(sp?.AssemblyStatus, "CKD", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrWhiteSpace(c.InvoiceNoFactory) && string.IsNullOrWhiteSpace(tcg?.InvoiceNoFactory))
                        return false;
                }
                return true;
            }).ToList();

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = filtered.Count;
            var pageRows = filtered.Skip((p - 1) * ps).Take(ps).ToList();

            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var items = pageRows.Select((c, idx) =>
            {
                specs.TryGetValue(c.SpecCode ?? "", out var sp);
                specs.TryGetValue(c.ActualSpec ?? "", out var asp);
                colors.TryGetValue($"{c.ModelCode}|{c.ColorCode}", out var co);
                docByKey.TryGetValue(c.VIN, out var drByVin);
                docByKey.TryGetValue(c.CarId ?? "", out var drByCar);
                var dr = drByVin ?? drByCar;
                tcgByVin.TryGetValue(c.VIN, out var tcgList);
                var tcg = tcgList?.FirstOrDefault();
                var tPrice = tcg?.TInvoicePrice ?? c.TInvoicePrice ?? 0m;
                var tcgUnit = tcg?.TCGUnitPrice ?? c.UnitPriceActual ?? 0m;
                var colorNameVn = co is null ? null : $"{co.ColorExtNameVN ?? co.ColorCode}/{co.ColorIntNameVN ?? ""}".TrimEnd('/');
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    c.VIN,
                    c.ModelCode,
                    c.SpecCode,
                    specDesc = sp?.SpecDesc,
                    assemblyStatus = sp?.AssemblyStatus,
                    actualSpec = c.ActualSpec,
                    actualSpecDesc = asp?.SpecDesc,
                    c.EngineNo,
                    c.SerialNo,
                    c.ColorCode,
                    colorNameVn,
                    storageCodeCurrent = c.StorageCodeCurrent ?? c.StorageCodeInit,
                    c.DealerCode,
                    c.FlagisHTC,
                    drListCode = dr?.DRListCode,
                    typeCRR = dr?.TypeCRR,
                    tcgInvoiceCode = tcg?.TCGInvoiceCode,
                    tInvoicePrice = tPrice,
                    tcgUnitPrice = tcgUnit,
                    diffPriceSub = Math.Abs(tPrice - tcgUnit)
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, type = modeType, flagInvoice = invFlag, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w9/search-vin-tcginvoice/select", async (
            W9VinSelectionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var vins = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
            if (vins.Count == 0)
                return Results.BadRequest(new { error = "VAT_TCGInvoice_ImportX_Car_Car_VINInvalid", message = "Chưa chọn VIN nào cho Hóa đơn TCG!" });

            var found = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN.ToUpper()))
                .Select(c => new { c.VIN, c.ModelCode, c.SpecCode, c.ColorCode, c.DealerCode, c.FlagisHTC, c.TInvoicePrice })
                .ToListAsync();
            if (found.Count == 0)
                return Results.BadRequest(new { error = "VAT_TCGInvoice_ImportX_Car_Car_VINInvalid", message = "Không tìm thấy VIN hợp lệ trong hệ thống!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W9-TCGI", "WSHTC", "FrmSearchVinForTCGInvoice", $"SelectedVins={found.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = found.Count, items = found });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 5. FrmSearchVinRearCBTransReqDT.cs — Tìm VIN điều chuyển lệnh đóng thùng
        // Nguồn: TERP.HTCClient/Views/Common/FrmSearchVinRearCBTransReqDT.cs:26-205
        // =====================================================================
        app.MapGet("/api/ops/w9/search-vin-rearcb-trans", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? modelCode, string? specCode, string? colorCode,
            string? storageCode, string? stoRearCbNo,
            int? page, int? pageSize) =>
        {
            var baseQuery = from d in db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && x.RearCBDtlStatus == "A")
                            join h in db.StoRearCBs.Where(x => x.OrgId == t.OrgId) on d.StoRearCBId equals h.Id
                            join c in db.CarVinMasters.Where(x => x.OrgId == t.OrgId) on d.VIN equals c.VIN into cg
                            from car in cg.DefaultIfEmpty()
                            select new { d, h.StoRearCBNo, car };

            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = EscapeLikePattern(vin);
                baseQuery = baseQuery.Where(x => EF.Functions.Like(x.d.VIN, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(stoRearCbNo))
            {
                var pat = EscapeLikePattern(stoRearCbNo);
                baseQuery = baseQuery.Where(x => EF.Functions.Like(x.StoRearCBNo, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                baseQuery = baseQuery.Where(x => x.car != null && x.car.ModelCode != null && x.car.ModelCode.ToUpper() == mc);
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sp = specCode.Trim().ToUpperInvariant();
                baseQuery = baseQuery.Where(x =>
                    (x.d.SpecCode != null && x.d.SpecCode.ToUpper() == sp)
                    || (x.car != null && x.car.SpecCode != null && x.car.SpecCode.ToUpper() == sp));
            }
            if (!string.IsNullOrWhiteSpace(colorCode))
            {
                var cc = colorCode.Trim().ToUpperInvariant();
                baseQuery = baseQuery.Where(x =>
                    (x.d.ColorCode != null && x.d.ColorCode.ToUpper() == cc)
                    || (x.car != null && x.car.ColorCode != null && x.car.ColorCode.ToUpper() == cc));
            }
            if (!string.IsNullOrWhiteSpace(storageCode))
            {
                var st = storageCode.Trim().ToUpperInvariant();
                baseQuery = baseQuery.Where(x =>
                    (x.car != null && x.car.StorageCodeCurrent != null && x.car.StorageCodeCurrent.ToUpper() == st)
                    || (x.d.StorageCodeFrom != null && x.d.StorageCodeFrom.ToUpper() == st));
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await baseQuery.CountAsync();
            var rows = await baseQuery.OrderBy(x => x.d.VIN).ThenBy(x => x.StoRearCBNo).Skip((p - 1) * ps).Take(ps).AsNoTracking().ToListAsync();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var items = rows.Select((r, idx) =>
            {
                var sp = r.d.SpecCode ?? r.car?.SpecCode;
                var mc = r.car?.ModelCode;
                var cc = r.d.ColorCode ?? r.car?.ColorCode;
                specs.TryGetValue(sp ?? "", out var specDesc);
                colors.TryGetValue($"{mc}|{cc}", out var co);
                var colorNameVn = co is null ? null : $"{co.ColorExtNameVN ?? co.ColorCode}/{co.ColorIntNameVN ?? ""}".TrimEnd('/');
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    vin = r.d.VIN,
                    modelCode = mc,
                    specCode = sp,
                    specDesc,
                    engineNo = r.d.EngineNo ?? r.car?.EngineNo,
                    colorCode = cc,
                    colorNameVn,
                    storageCodeCurrent = r.car?.StorageCodeCurrent ?? r.d.StorageCodeFrom,
                    storageCodeTo = r.d.StorageCodeTo,
                    stoRearCBNo = r.StoRearCBNo,
                    rearCBDtlStatus = r.d.RearCBDtlStatus,
                    cbReqNo = r.d.CBReqNo
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w9/search-vin-rearcb-trans/select", async (
            W9VinSelectionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var vins = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
            if (vins.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_Get_RearCBTransReqDT", message = "Chưa chọn VIN nào cho lệnh điều chuyển đóng thùng!" });

            var found = await db.StoRearCBDtls
                .Where(d => d.OrgId == t.OrgId && d.RearCBDtlStatus == "A" && vins.Contains(d.VIN.ToUpper()))
                .Select(d => new { d.VIN, d.SpecCode, d.ColorCode, d.StorageCodeFrom, d.StorageCodeTo, d.CBReqNo, d.RearCBDtlStatus })
                .ToListAsync();
            if (found.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_Get_RearCBTransReqDT", message = "Không tìm thấy VIN hợp lệ trong lệnh đóng thùng!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W9-RCB", "WSHTC", "FrmSearchVinRearCBTransReqDT", $"SelectedVins={found.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = found.Count, items = found });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 6. FrmSearchVinRearTransReq.cs — Tìm VIN yêu cầu vận chuyển điều chuyển kho
        // Nguồn: TERP.HTCClient/Views/Common/FrmSearchVinRearTransReq.cs:26-205
        // =====================================================================
        app.MapGet("/api/ops/w9/search-vin-reartrans", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? modelCode, string? specCode, string? colorCode,
            string? storageCode, string? storageRearrangeNo,
            int? page, int? pageSize) =>
        {
            var baseQuery = from d in db.StorageRearrangeDetails.Where(x => x.OrgId == t.OrgId && x.RearrangeDtlStatus == "A2")
                            join h in db.StorageRearranges.Where(x => x.OrgId == t.OrgId) on d.StorageRearrangeId equals h.Id
                            join c in db.CarVinMasters.Where(x => x.OrgId == t.OrgId) on d.VIN equals c.VIN into cg
                            from car in cg.DefaultIfEmpty()
                            select new { d, StorageRearrangeNo = h.SCNo, car };

            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = EscapeLikePattern(vin);
                baseQuery = baseQuery.Where(x => EF.Functions.Like(x.d.VIN, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(storageRearrangeNo))
            {
                var pat = EscapeLikePattern(storageRearrangeNo);
                baseQuery = baseQuery.Where(x => EF.Functions.Like(x.StorageRearrangeNo, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim().ToUpperInvariant();
                baseQuery = baseQuery.Where(x => x.car != null && x.car.ModelCode != null && x.car.ModelCode.ToUpper() == mc);
            }
            if (!string.IsNullOrWhiteSpace(specCode))
            {
                var sp = specCode.Trim().ToUpperInvariant();
                baseQuery = baseQuery.Where(x => x.car != null && ((x.car.SpecCode != null && x.car.SpecCode.ToUpper() == sp) || (x.car.ActualSpec != null && x.car.ActualSpec.ToUpper() == sp)));
            }
            if (!string.IsNullOrWhiteSpace(colorCode))
            {
                var cc = colorCode.Trim().ToUpperInvariant();
                baseQuery = baseQuery.Where(x => x.car != null && x.car.ColorCode != null && x.car.ColorCode.ToUpper() == cc);
            }
            if (!string.IsNullOrWhiteSpace(storageCode))
            {
                var st = storageCode.Trim().ToUpperInvariant();
                baseQuery = baseQuery.Where(x =>
                    (x.car != null && x.car.StorageCodeCurrent != null && x.car.StorageCodeCurrent.ToUpper() == st)
                    || (x.d.StorageCodeFrom != null && x.d.StorageCodeFrom.ToUpper() == st));
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = await baseQuery.CountAsync();
            var rows = await baseQuery.OrderBy(x => x.d.VIN).ThenBy(x => x.StorageRearrangeNo).Skip((p - 1) * ps).Take(ps).AsNoTracking().ToListAsync();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().SpecDesc, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var items = rows.Select((r, idx) =>
            {
                var mc = r.car?.ModelCode;
                var sp = r.car?.SpecCode;
                var asp = r.car?.ActualSpec;
                var cc = r.car?.ColorCode;
                specs.TryGetValue(sp ?? "", out var specDesc);
                specs.TryGetValue(asp ?? "", out var actualSpecDesc);
                colors.TryGetValue($"{mc}|{cc}", out var co);
                var colorNameVn = co is null ? null : $"{co.ColorExtNameVN ?? co.ColorCode}/{co.ColorIntNameVN ?? ""}".TrimEnd('/');
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    vin = r.d.VIN,
                    modelCode = mc,
                    specCode = sp,
                    specDesc,
                    actualSpec = asp,
                    actualSpecDesc,
                    engineNo = r.car?.EngineNo,
                    colorCode = cc,
                    colorNameVn,
                    storageCodeCurrent = r.car?.StorageCodeCurrent ?? r.d.StorageCodeFrom,
                    storageCodeTo = r.d.StorageCodeTo,
                    storageRearrangeNo = r.StorageRearrangeNo,
                    rearrangeDtlStatus = r.d.RearrangeDtlStatus
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w9/search-vin-reartrans/select", async (
            W9VinSelectionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var vins = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
            if (vins.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_Get_RearTransReq", message = "Chưa chọn VIN nào cho yêu cầu điều chuyển kho!" });

            var found = await db.StorageRearrangeDetails
                .Where(d => d.OrgId == t.OrgId && d.RearrangeDtlStatus == "A2" && vins.Contains(d.VIN.ToUpper()))
                .Select(d => new { d.VIN, d.StorageCodeFrom, d.StorageCodeTo, d.RearrangeDtlStatus, d.ExpectedStartDate })
                .ToListAsync();
            if (found.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_Get_RearTransReq", message = "Không tìm thấy VIN hợp lệ trong lệnh điều chuyển!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W9-RT", "WSHTC", "FrmSearchVinRearTransReq", $"SelectedVins={found.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = found.Count, items = found });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 7. FrmSearchCarVin.cs — Tìm kiếm xe cho Hợp đồng đại lý DMS40
        // Nguồn: TERP.HTCClient/Views/Sales/DMS40/FrmSearchCarVin.cs:66-395
        // =====================================================================
        app.MapGet("/api/ops/w9/search-car-vin", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal,
            string? soCode, string? soType, string? assemblyStatus,
            string? fromDate, string? toDate, bool? excludeContracted,
            int? page, int? pageSize) =>
        {
            var dtFrom = TryParseDate(fromDate);
            var dtTo = TryParseDate(toDate);
            var exclCtr = excludeContracted ?? true;
            var dealerScope = await ResolveDealerScopeAsync(db, t.OrgId, principal);

            // Truy vấn thật từ CarVinMasters (FlagActive=='1', chưa gắn DlrCtrNo)
            var q = from c in db.CarVinMasters.Where(x => x.OrgId == t.OrgId
                        && x.FlagActive == "1"
                        && (x.DlrCtrNo == null || x.DlrCtrNo == ""))
                    join h in db.SalesOrders.Where(x => x.OrgId == t.OrgId && x.Status != "R" && x.Status != "C")
                        on c.SOCode equals h.SoCode into hg
                    from so in hg.DefaultIfEmpty()
                    select new { c, so };

            if (!string.IsNullOrWhiteSpace(dealerScope))
            {
                var ds = dealerScope.ToUpperInvariant();
                q = q.Where(x => (x.c.DealerCode != null && x.c.DealerCode.ToUpper() == ds)
                    || (x.so != null && x.so.DealerCode.ToUpper() == ds));
            }
            if (!string.IsNullOrWhiteSpace(soCode))
            {
                var pat = EscapeLikePattern(soCode);
                q = q.Where(x => x.c.SOCode != null && EF.Functions.Like(x.c.SOCode, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(soType))
            {
                var st = soType.Trim().ToUpperInvariant();
                q = q.Where(x => x.so != null && x.so.OrderType.ToUpper() == st);
            }
            if (dtFrom.HasValue)
            {
                q = q.Where(x => (x.so != null ? (x.so.ApprovedDate ?? x.so.CreatedAt) : (x.c.CreatedDate ?? x.c.LogLUDateTime)) >= dtFrom.Value);
            }
            if (dtTo.HasValue)
            {
                var end = dtTo.Value.AddDays(1);
                q = q.Where(x => (x.so != null ? (x.so.ApprovedDate ?? x.so.CreatedAt) : (x.c.CreatedDate ?? x.c.LogLUDateTime)) < end);
            }

            var joined = await q.OrderByDescending(x => x.so != null ? (x.so.ApprovedDate ?? x.so.CreatedAt) : (x.c.CreatedDate ?? x.c.LogLUDateTime))
                .ThenBy(x => x.c.CarId ?? x.c.VIN).AsNoTracking().ToListAsync();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc, s.AssemblyStatus }).ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            HashSet<string> contractedCars = new(StringComparer.OrdinalIgnoreCase);
            if (exclCtr)
            {
                var usedDms = await (from cd in db.DmsDealerContractDtls.Where(x => x.OrgId == t.OrgId && x.DlrCtrStatusDtl != "R" && x.DlrCtrStatusDtl != "C")
                                     join ch in db.DmsDealerContracts.Where(x => x.OrgId == t.OrgId && (x.DlrCtrStatus == "NS" || x.DlrCtrStatus == "S" || x.DlrCtrStatus == "AJ")) on cd.DlrCtrNo equals ch.DlrCtrNo
                                     select cd.CarId).AsNoTracking().ToListAsync();
                var usedDlr = await (from cd in db.DealerContractDetails.Where(x => x.OrgId == t.OrgId && (x.ContractDetailStatus == "P" || x.ContractDetailStatus == "A"))
                                     join ch in db.DealerContracts.Where(x => x.OrgId == t.OrgId && (x.Status == "P" || x.Status == "A")) on cd.DealerContractId equals ch.Id
                                     select cd.CarId).AsNoTracking().ToListAsync();
                contractedCars = usedDms.Concat(usedDlr).Where(x => !string.IsNullOrWhiteSpace(x)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }

            var wantAsm = (assemblyStatus ?? "").Trim().ToUpperInvariant();
            if (wantAsm is "100" or "TCG.BL" or "BLLC") wantAsm = "";

            var filtered = joined.Where(x =>
            {
                var cid = x.c.CarId ?? x.c.VIN;
                if (exclCtr && (contractedCars.Contains(cid) || contractedCars.Contains(x.c.VIN)))
                    return false;
                if (wantAsm.Length > 0)
                {
                    specs.TryGetValue(x.c.SpecCode ?? "", out var sp);
                    if (!string.Equals(sp?.AssemblyStatus, wantAsm, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                return true;
            }).ToList();

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = filtered.Count;
            var pageRows = filtered.Skip((p - 1) * ps).Take(ps).ToList();

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ModelName, StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN, c.ColorExtName, c.ColorIntName }).ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var soTypes = await db.SalesOrderTypeMsts.Where(s => s.OrgId == t.OrgId && s.Status == "1")
                .Select(s => new { s.SOType, s.SOTypeName }).OrderBy(s => s.SOType).ToListAsync();

            var items = pageRows.Select((r, idx) =>
            {
                var mc = r.c.ModelCode ?? "";
                models.TryGetValue(mc, out var modelName);
                specs.TryGetValue(r.c.SpecCode ?? "", out var sp);
                colors.TryGetValue($"{mc}|{r.c.ColorCode}", out var co);
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    soCode = r.c.SOCode ?? r.so?.SoCode ?? "",
                    soRootCode = r.so?.SORCode,
                    approvedDate = r.so?.ApprovedDate ?? r.so?.CreatedAt ?? r.c.CreatedDate,
                    carId = r.c.CarId ?? r.c.VIN,
                    vin = r.c.VIN,
                    modelCode = mc,
                    modelName,
                    specCode = r.c.SpecCode,
                    specDesc = sp?.SpecDesc,
                    colorCode = r.c.ColorCode,
                    colorIntExtVn = co is null ? null : $"{co.ColorExtNameVN ?? co.ColorCode}/{co.ColorIntNameVN ?? ""}".TrimEnd('/'),
                    colorCodeNameEN = co is null ? null : $"{co.ColorExtName ?? co.ColorCode}/{co.ColorIntName ?? ""}".TrimEnd('/'),
                    unitPriceActual = r.c.UnitPriceActual ?? r.c.UnitPriceInit ?? 0m,
                    soType = r.so?.OrderType,
                    assemblyStatus = sp?.AssemblyStatus,
                    dealerCode = r.c.DealerCode ?? r.so?.DealerCode
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, soTypes, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w9/search-car-vin/select", async (
            W9CarSelectionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var carIds = (dto.CarIds ?? new()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (carIds.Count == 0)
                return Results.BadRequest(new { error = "CarCarGet", message = "Chưa chọn xe nào!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W9-CV", "WSHTC", "FrmSearchCarVin", $"SelectedCars={carIds.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = carIds.Count, carIds });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 8. FrmDMS40_AutoFill.cs — Tiện ích điền giá trị nhanh DMS40 (Text / Ngày tháng)
        // Nguồn: TERP.HTCClient/Views/Sales/DMS40/FrmDMS40_AutoFill.cs:16-168
        // =====================================================================
        const string Dms40AutoFillPrefix = "W9_DMS40_AUTOFILL:";

        app.MapGet("/api/ops/w9/dms40-autofill/presets", async (AppDbContext db, ITenantContext t) =>
        {
            var rows = await db.Configs
                .Where(c => c.OrgId == t.OrgId && c.ConfigKey.StartsWith(Dms40AutoFillPrefix))
                .OrderBy(c => c.ConfigKey)
                .AsNoTracking().ToListAsync();
            var items = rows.Select(c =>
            {
                var d = ParseJsonDict(c.ConfigValue);
                return new
                {
                    code = c.ConfigKey[Dms40AutoFillPrefix.Length..],
                    dataMode = int.TryParse(d.GetValueOrDefault("dataMode"), out var dm) ? dm : 0,
                    dataModeLabel = d.GetValueOrDefault("dataMode") == "1" ? "Ngày tháng" : "Text",
                    value = d.GetValueOrDefault("value") ?? "",
                    targetField = d.GetValueOrDefault("targetField") ?? "Remark",
                    description = c.Description,
                    updatedAt = c.UpdatedAt
                };
            }).ToList();

            return Results.Ok(new
            {
                modes = new[] { new { id = 0, name = "Text" }, new { id = 1, name = "Ngày tháng" } },
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w9/dms40-autofill/presets", async (
            W9Dms40AutoFillPresetDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.Code ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0 || code.Contains(':'))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Mã preset không hợp lệ!" });

            var mode = dto.DataMode ?? 0;
            if (mode is not (0 or 1))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "DataMode DMS40 chỉ nhận 0 (Text) hoặc 1 (Ngày tháng)!" });

            var val = (dto.Value ?? "").Trim();
            if (mode == 1 && val.Length > 0 && TryParseDate(val) is null)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Giá trị Ngày tháng phải đúng định dạng yyyy-MM-dd hoặc dd/MM/yyyy!" });

            var key = Dms40AutoFillPrefix + code;
            var payload = JsonSerializer.Serialize(new
            {
                dataMode = mode.ToString(CultureInfo.InvariantCulture),
                value = val,
                targetField = string.IsNullOrWhiteSpace(dto.TargetField) ? "Remark" : dto.TargetField.Trim()
            });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                await UpsertConfigAsync(db, t.OrgId, key, payload, dto.Description?.Trim());
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { code, dataMode = mode, value = val, targetField = dto.TargetField ?? "Remark", saved = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/ops/w9/dms40-autofill/presets/{code}", async (
            string code, W9Dms40AutoFillPatchDto dto, AppDbContext db, ITenantContext t) =>
        {
            var norm = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == Dms40AutoFillPrefix + norm);
            if (row is null)
                return Results.NotFound(new { error = "CommonSaveMasterData", code = norm });

            var cur = ParseJsonDict(row.ConfigValue);
            var mode = dto.DataMode ?? (int.TryParse(cur.GetValueOrDefault("dataMode"), out var cm) ? cm : 0);
            if (mode is not (0 or 1))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "DataMode DMS40 chỉ nhận 0 hoặc 1!" });

            var val = dto.Value is not null ? dto.Value.Trim() : (cur.GetValueOrDefault("value") ?? "");
            if (mode == 1 && val.Length > 0 && TryParseDate(val) is null)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Giá trị Ngày tháng không hợp lệ!" });

            var targetField = !string.IsNullOrWhiteSpace(dto.TargetField) ? dto.TargetField.Trim() : (cur.GetValueOrDefault("targetField") ?? "Remark");
            row.ConfigValue = JsonSerializer.Serialize(new
            {
                dataMode = mode.ToString(CultureInfo.InvariantCulture),
                value = val,
                targetField
            });
            if (dto.Description is not null) row.Description = dto.Description.Trim();
            row.UpdatedAt = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { code = norm, dataMode = mode, value = val, targetField, description = row.Description, updated = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w9/dms40-autofill/presets/{code}", async (
            string code, AppDbContext db, ITenantContext t) =>
        {
            var norm = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == Dms40AutoFillPrefix + norm);
            if (row is null)
                return Results.NotFound(new { error = "CommonSaveMasterData", code = norm });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.Configs.Remove(row);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { code = norm, deleted = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPost("/api/ops/w9/dms40-autofill/apply", async (
            W9Dms40AutoFillApplyDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var mode = dto.DataMode ?? 0;
            if (mode is not (0 or 1))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "DataMode DMS40 chỉ nhận 0 (Text) hoặc 1 (Ngày tháng)!" });

            var keys = (dto.RowKeys ?? new()).Select(k => (k ?? "").Trim()).Where(k => k.Length > 0).Distinct().ToList();
            if (keys.Count == 0)
                return Results.BadRequest(new { error = "CommonSaveMasterData", message = "Chưa chọn dòng nào để điền giá trị!" });

            var rawVal = (dto.Value ?? "").Trim();
            string? appliedVal = rawVal;
            if (mode == 1)
            {
                if (rawVal.Length == 0) appliedVal = null;
                else
                {
                    var dt = TryParseDate(rawVal);
                    if (dt is null)
                        return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Ngày tháng không hợp lệ!" });
                    appliedVal = dt.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                }
            }

            var targetField = string.IsNullOrWhiteSpace(dto.TargetField) ? "Remark" : dto.TargetField.Trim();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W9-D40AF", "WSHTC", "FrmDMS40_AutoFill", $"Mode={mode};Field={targetField};Rows={keys.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new
                {
                    applied = keys.Count,
                    dataMode = mode,
                    targetField,
                    value = appliedVal,
                    rows = keys.Select(k => new { rowKey = k, field = targetField, value = appliedVal }).ToList()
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
        // 9. FrmAutoFillMulti.cs — Tiện ích điền nhanh đa trường HTCServiceClient
        // Nguồn: V20/TERP.HTCServiceClient/Views/Common/FrmAutoFillMulti.cs:19-200
        // =====================================================================
        const string SvcAutoFillPrefix = "W9_SVC_AUTOFILL:";

        app.MapGet("/api/ops/w9/service-autofill-multi/presets", async (AppDbContext db, ITenantContext t) =>
        {
            var rows = await db.Configs
                .Where(c => c.OrgId == t.OrgId && c.ConfigKey.StartsWith(SvcAutoFillPrefix))
                .OrderBy(c => c.ConfigKey)
                .AsNoTracking().ToListAsync();
            var items = rows.Select(c =>
            {
                var d = ParseJsonDict(c.ConfigValue);
                var dm = int.TryParse(d.GetValueOrDefault("dataMode"), out var parsed) ? parsed : 0;
                return new
                {
                    code = c.ConfigKey[SvcAutoFillPrefix.Length..],
                    dataMode = dm,
                    dataModeLabel = dm switch { 1 => "Ngày tháng", 2 => "Loại công việc", 3 => "Đối tượng thanh toán", _ => "Text" },
                    value = d.GetValueOrDefault("value") ?? "",
                    targetField = d.GetValueOrDefault("targetField") ?? "Remark",
                    description = c.Description,
                    updatedAt = c.UpdatedAt
                };
            }).ToList();

            return Results.Ok(new
            {
                modes = new[]
                {
                    new { id = 0, name = "Text" },
                    new { id = 1, name = "Ngày tháng" },
                    new { id = 2, name = "Loại công việc" },
                    new { id = 3, name = "Đối tượng thanh toán" }
                },
                roTypes = ServiceRoTypes.Select(x => new { code = x.Code, name = x.Name }).ToList(),
                expenseTypes = ServiceExpenseTypes.Select(x => new { code = x.Code, name = x.Name }).ToList(),
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w9/service-autofill-multi/presets", async (
            W9SvcAutoFillPresetDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.Code ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0 || code.Contains(':'))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Mã preset không hợp lệ!" });

            var mode = dto.DataMode ?? 0;
            if (mode is < 0 or > 3)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "DataMode chỉ nhận 0..3!" });

            var val = (dto.Value ?? "").Trim();
            if (mode == 1 && val.Length > 0 && TryParseDate(val) is null)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Ngày tháng không hợp lệ!" });
            if (mode == 2 && !ServiceRoTypes.Any(x => string.Equals(x.Code, val, StringComparison.OrdinalIgnoreCase)))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "ROType chỉ nhận BDD / SCC / SCD / SCS!" });
            if (mode == 3 && !ServiceExpenseTypes.Any(x => string.Equals(x.Code, val, StringComparison.OrdinalIgnoreCase)))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "ExpenseType chỉ nhận ROREPAIR / ROINSURANCE / ROWARRANTY / LOCAL!" });

            var key = SvcAutoFillPrefix + code;
            var normVal = mode is 2 or 3 ? val.ToUpperInvariant() : val;
            var payload = JsonSerializer.Serialize(new
            {
                dataMode = mode.ToString(CultureInfo.InvariantCulture),
                value = normVal,
                targetField = string.IsNullOrWhiteSpace(dto.TargetField) ? (mode == 2 ? "ROType" : mode == 3 ? "ExpenseType" : "Remark") : dto.TargetField.Trim()
            });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                await UpsertConfigAsync(db, t.OrgId, key, payload, dto.Description?.Trim());
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { code, dataMode = mode, value = normVal, saved = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/ops/w9/service-autofill-multi/presets/{code}", async (
            string code, W9SvcAutoFillPatchDto dto, AppDbContext db, ITenantContext t) =>
        {
            var norm = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == SvcAutoFillPrefix + norm);
            if (row is null)
                return Results.NotFound(new { error = "CommonSaveMasterData", code = norm });

            var cur = ParseJsonDict(row.ConfigValue);
            var mode = dto.DataMode ?? (int.TryParse(cur.GetValueOrDefault("dataMode"), out var cm) ? cm : 0);
            if (mode is < 0 or > 3)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "DataMode chỉ nhận 0..3!" });

            var val = dto.Value is not null ? dto.Value.Trim() : (cur.GetValueOrDefault("value") ?? "");
            if (mode == 1 && val.Length > 0 && TryParseDate(val) is null)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Ngày tháng không hợp lệ!" });
            if (mode == 2 && !ServiceRoTypes.Any(x => string.Equals(x.Code, val, StringComparison.OrdinalIgnoreCase)))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "ROType chỉ nhận BDD / SCC / SCD / SCS!" });
            if (mode == 3 && !ServiceExpenseTypes.Any(x => string.Equals(x.Code, val, StringComparison.OrdinalIgnoreCase)))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "ExpenseType chỉ nhận ROREPAIR / ROINSURANCE / ROWARRANTY / LOCAL!" });

            var normVal = mode is 2 or 3 ? val.ToUpperInvariant() : val;
            var targetField = !string.IsNullOrWhiteSpace(dto.TargetField) ? dto.TargetField.Trim() : (cur.GetValueOrDefault("targetField") ?? "Remark");
            row.ConfigValue = JsonSerializer.Serialize(new
            {
                dataMode = mode.ToString(CultureInfo.InvariantCulture),
                value = normVal,
                targetField
            });
            if (dto.Description is not null) row.Description = dto.Description.Trim();
            row.UpdatedAt = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { code = norm, dataMode = mode, value = normVal, targetField, description = row.Description, updated = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w9/service-autofill-multi/presets/{code}", async (
            string code, AppDbContext db, ITenantContext t) =>
        {
            var norm = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == SvcAutoFillPrefix + norm);
            if (row is null)
                return Results.NotFound(new { error = "CommonSaveMasterData", code = norm });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.Configs.Remove(row);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { code = norm, deleted = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPost("/api/ops/w9/service-autofill-multi/apply", async (
            W9SvcAutoFillApplyDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var mode = dto.DataMode ?? 0;
            if (mode is < 0 or > 3)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "DataMode chỉ nhận 0..3!" });

            var keys = (dto.RowKeys ?? new()).Select(k => (k ?? "").Trim()).Where(k => k.Length > 0).Distinct().ToList();
            if (keys.Count == 0)
                return Results.BadRequest(new { error = "CommonSaveMasterData", message = "Chưa chọn dòng công việc/phụ tùng nào!" });

            var val = (dto.Value ?? "").Trim();
            if (mode == 1 && val.Length > 0 && TryParseDate(val) is null)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "Ngày tháng không hợp lệ!" });
            if (mode == 2 && !ServiceRoTypes.Any(x => string.Equals(x.Code, val, StringComparison.OrdinalIgnoreCase)))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "ROType chỉ nhận BDD / SCC / SCD / SCS!" });
            if (mode == 3 && !ServiceExpenseTypes.Any(x => string.Equals(x.Code, val, StringComparison.OrdinalIgnoreCase)))
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "ExpenseType chỉ nhận ROREPAIR / ROINSURANCE / ROWARRANTY / LOCAL!" });

            string? normVal = mode == 1
                ? (val.Length > 0 ? TryParseDate(val)!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null)
                : (mode is 2 or 3 ? val.ToUpperInvariant() : val);
            var targetField = string.IsNullOrWhiteSpace(dto.TargetField)
                ? (mode == 2 ? "ROType" : mode == 3 ? "ExpenseType" : "Remark")
                : dto.TargetField.Trim();

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W9-SVCAF", "WS_SVC", "FrmAutoFillMulti", $"Mode={mode};Field={targetField};Rows={keys.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new
                {
                    applied = keys.Count,
                    dataMode = mode,
                    targetField,
                    value = normVal,
                    rows = keys.Select(k => new { rowKey = k, field = targetField, value = normVal }).ToList()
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
        // 10. FrmShowPopupModel.cs — Popup chọn danh sách Model xe hoạt động
        // Nguồn: TERP.HTCClient/Views/Admin/Product/FrmShowPopupModel.cs:21-275
        // =====================================================================
        const string PopupModelSelKey = "W9_POPUP_MODEL_SEL";

        app.MapGet("/api/ops/w9/popup-models", async (
            AppDbContext db, ITenantContext t, string? q, string? preselected, int? page, int? pageSize) =>
        {
            var query = db.CarModelStds.Where(m => m.OrgId == t.OrgId && m.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pat = EscapeLikePattern(q);
                query = query.Where(m => EF.Functions.Like(m.ModelCode, pat, "\\")
                    || (m.ModelName != null && EF.Functions.Like(m.ModelName, pat, "\\")));
            }

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 100, 1, 500);
            var total = await query.CountAsync();
            var rows = await query.OrderBy(m => m.ModelCode).Skip((p - 1) * ps).Take(ps).AsNoTracking().ToListAsync();

            var selCfg = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == PopupModelSelKey);
            var savedDict = ParseJsonDict(selCfg?.ConfigValue);
            var activeCsv = !string.IsNullOrWhiteSpace(preselected) ? preselected : (savedDict.GetValueOrDefault("arrModelCode") ?? "");
            var selectedSet = activeCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var items = rows.Select((m, idx) => new
            {
                stt = (p - 1) * ps + idx + 1,
                m.ModelCode,
                m.ModelName,
                displayLabel = $"{m.ModelCode}: {m.ModelName ?? m.ModelCode}",
                m.SegmentType,
                m.FlagBusinessPlan,
                selected = selectedSet.Contains(m.ModelCode)
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, arrModelCode = activeCsv, count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/ops/w9/popup-models/selection", async (AppDbContext db, ITenantContext t) =>
        {
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == PopupModelSelKey);
            var d = ParseJsonDict(row?.ConfigValue);
            var csv = d.GetValueOrDefault("arrModelCode") ?? "";
            var codes = csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            return Results.Ok(new { arrModelCode = csv, modelCodes = codes, description = row?.Description, updatedAt = row?.UpdatedAt });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w9/popup-models/selection", async (
            W9PopupModelSelectionDto dto, AppDbContext db, ITenantContext t) =>
        {
            var codes = (dto.ModelCodes ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (codes.Count == 0)
                return Results.BadRequest(new { error = "Mst_CarModelStd_Get", message = "Chưa chọn model nào!" });

            var activeCodes = (await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && m.FlagActive == "1" && codes.Contains(m.ModelCode.ToUpper()))
                .Select(m => m.ModelCode)
                .ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var missing = codes.FirstOrDefault(c => !activeCodes.Contains(c));
            if (missing is not null)
                return Results.BadRequest(new { error = "Mst_CarModelStd_CheckDB_ModelCodeNotFound", modelCode = missing, message = $"Model {missing} không tồn tại hoặc đã khóa!" });

            var arrModelCode = string.Join(", ", codes);
            var payload = JsonSerializer.Serialize(new { arrModelCode });
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                await UpsertConfigAsync(db, t.OrgId, PopupModelSelKey, payload, dto.Description?.Trim());
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { arrModelCode, modelCodes = codes, saved = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/ops/w9/popup-models/selection", async (
            W9PopupModelPatchDto dto, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == PopupModelSelKey);
            if (row is null)
                return Results.NotFound(new { error = "Mst_CarModelStd_Get", message = "Chưa có bộ chọn Model đã lưu!" });

            var cur = ParseJsonDict(row.ConfigValue);
            var arrModelCode = cur.GetValueOrDefault("arrModelCode") ?? "";
            if (dto.ModelCodes is not null)
            {
                var codes = dto.ModelCodes.Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
                if (codes.Count == 0)
                    return Results.BadRequest(new { error = "Mst_CarModelStd_Get", message = "Danh sách model chọn không được rỗng!" });
                var activeCodes = (await db.CarModelStds
                    .Where(m => m.OrgId == t.OrgId && m.FlagActive == "1" && codes.Contains(m.ModelCode.ToUpper()))
                    .Select(m => m.ModelCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var missing = codes.FirstOrDefault(c => !activeCodes.Contains(c));
                if (missing is not null)
                    return Results.BadRequest(new { error = "Mst_CarModelStd_CheckDB_ModelCodeNotFound", modelCode = missing });
                arrModelCode = string.Join(", ", codes);
            }

            row.ConfigValue = JsonSerializer.Serialize(new { arrModelCode });
            if (dto.Description is not null) row.Description = dto.Description.Trim();
            row.UpdatedAt = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { arrModelCode, description = row.Description, updated = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w9/popup-models/selection", async (AppDbContext db, ITenantContext t) =>
        {
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == PopupModelSelKey);
            if (row is null)
                return Results.NotFound(new { error = "Mst_CarModelStd_Get" });
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.Configs.Remove(row);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { deleted = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 11. FrmSearchGuarantee.cs — Tra cứu Bảo lãnh/LC cho Giao dịch ngân hàng
        // Nguồn: TERP.HTCClient/Views/Sales/Payment/FrmSearchGuarantee.cs:29-225
        // =====================================================================
        app.MapGet("/api/ops/w9/search-guarantee/banks", async (AppDbContext db, ITenantContext t, bool? includeAll) =>
        {
            var allBanks = includeAll ?? false;
            var activeBanks = await db.MstBanks
                .Where(b => b.OrgId == t.OrgId && b.FlagActive == "1")
                .OrderBy(b => b.BankCode)
                .Select(b => new { b.BankCode, b.BankName })
                .ToListAsync();

            var items = allBanks
                ? activeBanks
                : activeBanks.Where(b => b.BankCode.StartsWith("VPBANK", StringComparison.OrdinalIgnoreCase)).ToList();
            if (items.Count == 0 && !allBanks)
                items = activeBanks;

            return Results.Ok(new
            {
                guaranteeTypes = new[]
                {
                    new { code = "LCTC", name = "LC trả chậm" },
                    new { code = "LCUP", name = "LC Upas" }
                },
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        app.MapGet("/api/ops/w9/search-guarantee", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal principal,
            string? bankGuaranteeNo, string? bankCode, string? guaranteeType,
            string? dateOpenFrom, string? dateOpenTo, string? dateExpiredFrom, string? dateExpiredTo,
            int? page, int? pageSize) =>
        {
            var dealerScope = await ResolveDealerScopeAsync(db, t.OrgId, principal);
            var activeBankCodes = (await db.MstBanks.Where(b => b.OrgId == t.OrgId && b.FlagActive == "1")
                .Select(b => b.BankCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var q = db.BankGuarantees.Where(g => g.OrgId == t.OrgId && g.Status == "A");
            if (!string.IsNullOrWhiteSpace(dealerScope))
            {
                var ds = dealerScope.ToUpperInvariant();
                q = q.Where(g => g.DealerCode.ToUpper() == ds);
            }
            if (!string.IsNullOrWhiteSpace(bankGuaranteeNo))
            {
                var pat = EscapeLikePattern(bankGuaranteeNo);
                q = q.Where(g => EF.Functions.Like(g.BankGuaranteeNo, pat, "\\") || EF.Functions.Like(g.GuaranteeNo, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(bankCode))
            {
                var bc = bankCode.Trim().ToUpperInvariant();
                q = q.Where(g => g.BankCode.ToUpper() == bc);
            }
            if (!string.IsNullOrWhiteSpace(guaranteeType))
            {
                var gt = guaranteeType.Trim().ToUpperInvariant();
                q = q.Where(g => g.GuaranteeType.ToUpper() == gt);
            }
            else
            {
                // Mặc định chỉ lấy LC (LCTC/LCUP), loại trừ BL thông thường
                q = q.Where(g => g.GuaranteeType.ToUpper().Contains("LC"));
            }
            var openFrom = TryParseDate(dateOpenFrom);
            var openTo = TryParseDate(dateOpenTo);
            var expFrom = TryParseDate(dateExpiredFrom);
            var expTo = TryParseDate(dateExpiredTo);
            if (openFrom.HasValue) q = q.Where(g => g.DateOpen != null && g.DateOpen >= openFrom.Value);
            if (openTo.HasValue) q = q.Where(g => g.DateOpen != null && g.DateOpen < openTo.Value.AddDays(1));
            if (expFrom.HasValue) q = q.Where(g => g.DateExpired != null && g.DateExpired >= expFrom.Value);
            if (expTo.HasValue) q = q.Where(g => g.DateExpired != null && g.DateExpired < expTo.Value.AddDays(1));

            var allMatched = await q.OrderByDescending(g => g.DateOpen ?? g.CreatedAt).ThenBy(g => g.GuaranteeNo).AsNoTracking().ToListAsync();
            if (activeBankCodes.Count > 0)
                allMatched = allMatched.Where(g => activeBankCodes.Contains(g.BankCode)).ToList();

            var p = Math.Max(1, page ?? 1);
            var ps = Math.Clamp(pageSize ?? 50, 1, 500);
            var total = allMatched.Count;
            var rows = allMatched.Skip((p - 1) * ps).Take(ps).ToList();

            // Tính tổng đã thanh toán trên bộ nhớ CHỈ từ PmtPayments có PaymentStatus == "F" (tránh SumAsync decimal trên SQLite)
            var grtNos = rows.Select(r => r.GuaranteeNo).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var pmtRows = await (from d in db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId && d.GuaranteeNo != null && grtNos.Contains(d.GuaranteeNo))
                                 join pm in db.PmtPayments.Where(x => x.OrgId == t.OrgId && x.PaymentStatus == "F") on d.PaymentNo equals pm.PaymentNo
                                 select new { d.GuaranteeNo, d.Amount }).ToListAsync();
            var paidByGrt = pmtRows
                .GroupBy(x => x.GuaranteeNo!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount ?? 0m), StringComparer.OrdinalIgnoreCase);

            var items = rows.Select((g, idx) =>
            {
                paidByGrt.TryGetValue(g.GuaranteeNo, out var paid);
                return new
                {
                    stt = (p - 1) * ps + idx + 1,
                    g.GuaranteeNo,
                    g.BankGuaranteeNo,
                    g.DealerCode,
                    g.BankCode,
                    g.GuaranteeType,
                    g.DateOpen,
                    g.DateExpired,
                    amount = g.TotalAmount,
                    amountPmt = paid,
                    g.Status,
                    g.FlagSettled
                };
            }).ToList();

            return Results.Ok(new { total, page = p, pageSize = ps, count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w9/search-guarantee/select", async (
            W9GuaranteeSelectDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var nos = (dto.GuaranteeNos ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (nos.Count == 0)
                return Results.BadRequest(new { error = "Pmt_Guarantee_Get", message = "Chưa chọn bảo lãnh/LC nào!" });

            var found = await db.BankGuarantees
                .Where(g => g.OrgId == t.OrgId && (nos.Contains(g.GuaranteeNo.ToUpper()) || nos.Contains(g.BankGuaranteeNo.ToUpper())))
                .Select(g => new { g.GuaranteeNo, g.BankGuaranteeNo, g.DealerCode, g.BankCode, g.GuaranteeType, g.TotalAmount, g.DateOpen, g.DateExpired })
                .ToListAsync();
            if (found.Count == 0)
                return Results.BadRequest(new { error = "Pmt_Guarantee_Get", message = "Không tìm thấy bảo lãnh/LC hợp lệ!" });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                LogSessionAction(db, t.OrgId, "W9-GRT", "WSHTC", "FrmSearchGuarantee", $"SelectedGrt={found.Count}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { count = found.Count, items = found });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        // =====================================================================
        // 12. FrmPopupChonMauNHInHoiPhieu.cs — Chọn mẫu Ngân hàng in hối phiếu
        // Nguồn: TERP.HTCClient/Views/Sales/Payment/FrmPopupChonMauNHInHoiPhieu.cs:21-120
        // =====================================================================
        const string BankBillTplPrefix = "W9_BANK_BILL_TPL:";

        app.MapGet("/api/ops/w9/bank-bill-templates", async (AppDbContext db, ITenantContext t) =>
        {
            var configs = await db.Configs
                .Where(c => c.OrgId == t.OrgId && c.ConfigKey.StartsWith(BankBillTplPrefix))
                .OrderBy(c => c.ConfigKey)
                .AsNoTracking().ToListAsync();

            var savedItems = configs.Select(c =>
            {
                var d = ParseJsonDict(c.ConfigValue);
                return new
                {
                    bankCodeTemp = c.ConfigKey[BankBillTplPrefix.Length..],
                    bankNameTemp = d.GetValueOrDefault("bankNameTemp") ?? "",
                    isPrintMulti = d.GetValueOrDefault("isPrintMulti") == "1",
                    bankBillMnNo = d.GetValueOrDefault("bankBillMnNo") ?? "",
                    description = c.Description,
                    updatedAt = c.UpdatedAt
                };
            }).ToList();

            return Results.Ok(new
            {
                templates = BankBillTemplates.Select(x => new { bankCode = x.Code, bankName = x.Name }).ToList(),
                count = savedItems.Count,
                items = savedItems
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/w9/bank-bill-templates/print-config", async (
            W9BankBillTemplateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal principal) =>
        {
            var bankCode = (dto.BankCodeTemp ?? "").Trim().ToUpperInvariant();
            var tpl = BankBillTemplates.FirstOrDefault(x => string.Equals(x.Code, bankCode, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(tpl.Code))
                return Results.BadRequest(new { error = "CmApp_Mst_Bank_BankCodeNotFound", bankCode, message = "Chưa chọn mẫu ngân hàng hợp lệ (BIDV/EXIMBANK/MBBANK/VIETINBANK/VIETCOMBANK/VPBANK)!" });

            var isMulti = dto.IsPrintMulti ?? false;
            var billNo = isMulti ? "" : (dto.BankBillMnNo ?? "").Trim();
            if (!isMulti && billNo.Length == 0)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "In đơn lẻ yêu cầu nhập Số hối phiếu (BankBillMnNo)!" });

            var payload = JsonSerializer.Serialize(new
            {
                bankNameTemp = tpl.Name,
                isPrintMulti = isMulti ? "1" : "0",
                bankBillMnNo = billNo
            });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                await UpsertConfigAsync(db, t.OrgId, BankBillTplPrefix + tpl.Code, payload, dto.Description?.Trim());
                LogSessionAction(db, t.OrgId, "W9-BILL", "WSHTC", "FrmPopupChonMauNHInHoiPhieu", $"Bank={tpl.Code};Multi={isMulti};BillNo={billNo}", principal);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new
                {
                    bankCodeTemp = tpl.Code,
                    bankNameTemp = tpl.Name,
                    isPrintMulti = isMulti,
                    bankBillMnNo = billNo,
                    saved = true
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapPut("/api/ops/w9/bank-bill-templates/print-config/{bankCode}", async (
            string bankCode, W9BankBillTemplatePatchDto dto, AppDbContext db, ITenantContext t) =>
        {
            var norm = (bankCode ?? "").Trim().ToUpperInvariant();
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == BankBillTplPrefix + norm);
            if (row is null)
                return Results.NotFound(new { error = "CmApp_Mst_Bank_BankCodeNotFound", bankCode = norm });

            var cur = ParseJsonDict(row.ConfigValue);
            var isMulti = dto.IsPrintMulti ?? (cur.GetValueOrDefault("isPrintMulti") == "1");
            var billNo = isMulti ? "" : (dto.BankBillMnNo is not null ? dto.BankBillMnNo.Trim() : (cur.GetValueOrDefault("bankBillMnNo") ?? ""));
            if (!isMulti && billNo.Length == 0)
                return Results.BadRequest(new { error = "CommonSaveMasterData_SpecialRecheck", message = "In đơn lẻ yêu cầu nhập Số hối phiếu (BankBillMnNo)!" });

            var bankName = cur.GetValueOrDefault("bankNameTemp")
                ?? BankBillTemplates.FirstOrDefault(x => x.Code == norm).Name
                ?? norm;
            row.ConfigValue = JsonSerializer.Serialize(new
            {
                bankNameTemp = bankName,
                isPrintMulti = isMulti ? "1" : "0",
                bankBillMnNo = billNo
            });
            if (dto.Description is not null) row.Description = dto.Description.Trim();
            row.UpdatedAt = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { bankCodeTemp = norm, bankNameTemp = bankName, isPrintMulti = isMulti, bankBillMnNo = billNo, description = row.Description, updated = true });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        }).RequireAuthorization();

        app.MapDelete("/api/ops/w9/bank-bill-templates/print-config/{bankCode}", async (
            string bankCode, AppDbContext db, ITenantContext t) =>
        {
            var norm = (bankCode ?? "").Trim().ToUpperInvariant();
            var row = await db.Configs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ConfigKey == BankBillTplPrefix + norm);
            if (row is null)
                return Results.NotFound(new { error = "CmApp_Mst_Bank_BankCodeNotFound", bankCode = norm });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.Configs.Remove(row);
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { bankCodeTemp = norm, deleted = true });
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

public sealed record W9VinSelectionDto(List<string>? Vins);
public sealed record W9CarSelectionDto(List<string>? CarIds);
public sealed record W9Dms40AutoFillPresetDto(string? Code, int? DataMode, string? Value, string? TargetField = null, string? Description = null);
public sealed record W9Dms40AutoFillPatchDto(int? DataMode, string? Value, string? TargetField = null, string? Description = null);
public sealed record W9Dms40AutoFillApplyDto(int? DataMode, string? Value, string? TargetField, List<string>? RowKeys);
public sealed record W9SvcAutoFillPresetDto(string? Code, int? DataMode, string? Value, string? TargetField = null, string? Description = null);
public sealed record W9SvcAutoFillPatchDto(int? DataMode, string? Value, string? TargetField = null, string? Description = null);
public sealed record W9SvcAutoFillApplyDto(int? DataMode, string? Value, string? TargetField, List<string>? RowKeys);
public sealed record W9PopupModelSelectionDto(List<string>? ModelCodes, string? Description = null);
public sealed record W9PopupModelPatchDto(List<string>? ModelCodes = null, string? Description = null);
public sealed record W9GuaranteeSelectDto(List<string>? GuaranteeNos);
public sealed record W9BankBillTemplateDto(string? BankCodeTemp, bool? IsPrintMulti, string? BankBillMnNo = null, string? Description = null);
public sealed record W9BankBillTemplatePatchDto(bool? IsPrintMulti = null, string? BankBillMnNo = null, string? Description = null);

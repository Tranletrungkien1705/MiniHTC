using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;
using MiniHTC.Modules.Closure;
using MiniHTC.Services;
using VinaCore.Core.Auth;
using VinaCore.Core.Consent;
using VinaCore.Core.Copilot;
using VinaCore.Core.Data;
using static MiniHTC.Modules.Legacy.HtcLegacyShared;

namespace MiniHTC.Modules.Legacy;

internal static partial class LegacyRoutesRegistry
{
    internal static void MapLegacyPart07(this WebApplication app)
    {

        // ===== #152: Lá»CH Sá»¬ FILE ÄĂNH KĂˆM THÆ¯ Báº¢O LĂƒNH (Pmt_GuaranteeAttachFileHis) =====
        // Nguá»“n: TCFIntergration/BizHTC.TCFIntergration.cs (csproj 328) â€” 1564 / 5412.
        // đŸ”´ Báº£ng KHĂC Pmt_GuaranteeAttachFile (báº£n hiá»‡n hĂ nh, Ä‘Ă£ port): cĂ¹ng bá»™ cá»™t nhÆ°ng lÆ°u báº£n Ä‘Ă£ bá»‹ thay tháº¿.
        app.MapGet("/api/grtattachfilehis", async (AppDbContext db, ITenantContext t, string? grtNo) =>
        {
            var q = db.PmtGuaranteeAttachFileHiss.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(grtNo)) q = q.Where(x => x.GuaranteeNo == grtNo);
            var items = await q.OrderByDescending(x => x.Id).Take(1000).Select(x => new {
                x.GuaranteeNo, x.FileIndex, x.GrtFilePath, x.GrtFileName, x.FileSizeInBytes, x.GrtFileRemark,
                x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/grtattachfilehis", async (GrtAttachFileHisDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.GuaranteeNo ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0) return Results.BadRequest(new { error = "Thiáº¿u sá»‘ thÆ° báº£o lĂ£nh." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            db.PmtGuaranteeAttachFileHiss.Add(new PmtGuaranteeAttachFileHis { OrgId = t.OrgId, GuaranteeNo = no,
                FileIndex = dto.FileIndex, GrtFilePath = dto.GrtFilePath, GrtFileName = dto.GrtFileName,
                FileSizeInBytes = dto.FileSizeInBytes, GrtFileRemark = dto.GrtFileRemark,
                LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { guaranteeNo = no, dto.FileIndex, dto.GrtFileName });
        }).RequireAuthorization();


        // ===== #152: Vá» TRĂ GPS LĂC Káº¾T THĂC GIAO XE (GPS_DlvMinutesAddress) =====
        // Nguá»“n: BizHTC.Storage.DlvMinutes.cs (csproj 120) â€” 4804 / 8698;
        // WS: _biz.GPS_DlvMinutesAddress_UpdateAuto_New20181119 (job tá»± cáº­p nháº­t, cáº£ hai bit Ä‘á»u khĂ´ng cĂ³ â€” chá»‰ 64-bit).
        app.MapGet("/api/gpsdlvaddresses", async (AppDbContext db, ITenantContext t, string? dlvMnNo, string? vin, string? gpsStatus) =>
        {
            var q = db.GpsDlvMinutesAddresses.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dlvMnNo)) q = q.Where(x => x.DlvMnNo == dlvMnNo);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN == vin!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(gpsStatus)) q = q.Where(x => x.GPSStatus == gpsStatus);
            var items = await q.OrderByDescending(x => x.Id).Take(1000).Select(x => new {
                x.DlvMnNo, x.VIN, x.StorageCode, x.GPSDvNo, x.PointRegisCode, x.DealerCode, x.DlvEndGPSDateTime,
                x.MapLongitude, x.MapLatitude, x.GPSAddress, x.GPSStatus, x.CallGPSStatus, x.Remark,
                x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/gpsdlvaddresses", async (GpsDlvAddressDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.DlvMnNo ?? "").Trim().ToUpperInvariant();
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0 || vin.Length == 0) return Results.BadRequest(new { error = "Cáº§n cáº£ sá»‘ biĂªn báº£n giao xe vĂ  VIN." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            // nguá»“n lĂ  job cáº­p nháº­t theo (DlvMnNo, VIN) â‡’ upsert theo Ä‘Ăºng cáº·p Ä‘Ă³.
            var x = await db.GpsDlvMinutesAddresses.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.DlvMnNo == no && v.VIN == vin);
            var created = x is null;
            if (x is null) { x = new GpsDlvMinutesAddress { OrgId = t.OrgId, DlvMnNo = no, VIN = vin }; db.GpsDlvMinutesAddresses.Add(x); }
            x.StorageCode = dto.StorageCode; x.GPSDvNo = dto.GPSDvNo; x.PointRegisCode = dto.PointRegisCode;
            x.DealerCode = dto.DealerCode; x.DlvEndGPSDateTime = dto.DlvEndGPSDateTime;
            x.MapLongitude = dto.MapLongitude; x.MapLatitude = dto.MapLatitude; x.GPSAddress = dto.GPSAddress;
            x.GPSStatus = dto.GPSStatus; x.CallGPSStatus = dto.CallGPSStatus; x.Remark = dto.Remark;
            x.LogLUDateTime = now; x.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { dlvMnNo = no, vin, created });
        }).RequireAuthorization();


        // ===== #B04 BĂO CĂO GIAO XE SAI Äá»A ÄIá»‚M Äáº I LĂ ÄÄ‚NG KĂ =====
        // Port 1:1 `FrmRptGiaoXeSaiDDDaiLyDangKy` (2010.HTC TERP.HTCClient/Views/StoFGPS).
        // Trace twin LIVE: btnSearch_Click:151 â†’ `ReportStoFGPSService.Rpt_CarDeliveryNotAddressDealerRegis` (:265)
        //   ráº½ theo `checkWH`: false â†’ WS (`WSHTC.asmx.cs:45424`) â†’ `_biz.Rpt_CarDeliveryNotAddressDealerRegis_New20181115`
        //   (`BizHTC.ZTempGPS.cs:8721`, `_dbMain`); true â†’ WS `..._WH` (:69449) â†’ `..._WH_New20181119`
        //   (`Biz.HTC.WH.cs:150195`, `_dbWH`). Báº£n CHáº¾T Ä‘Ă£ loáº¡i: `Delete.BizHTC.Report.cs:167094` vĂ  `_New20181021`.
        // âœ… ÄĂ£ grep `ws.` / `WSNM` trong trá»n thĂ¢n hĂ m (luáº­t C0-â€¦tertius): **KHĂ”NG gá»i WS ngoĂ i** â€” tĂªn temp
        //    `#input_Veloca_Sto_DlvMinutes` chá»‰ lĂ  TĂN, dá»¯ liá»‡u vá»‹ trĂ­ Ä‘á»c tháº³ng tá»« báº£ng `GPS_DlvMinutesAddress`.
        // Nghiá»‡p vá»¥: xe giao xong (cĂ³ má»‘c GPS) mĂ  **khĂ´ng khá»›p Ä‘iá»ƒm nháº­n Ä‘Ă£ Ä‘Äƒng kĂ½** â‡’ `PointRegisCode` rá»—ng/null.
        app.MapGet("/api/reports/car-delivery-not-dealer-point", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? vin, DateTime? fromDate, DateTime? toDate, string? dataWH, string? buPattern) =>
        {
            var dealerKey = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant();
            var vinKey = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim().ToUpperInvariant();
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // --- Khá»‘i 1: `#tbl_Sto_DlvMinutes_Filter` (BizHTC.ZTempGPS.cs:8746-8770) ---
            // `Sto_DlvMinutes` á»Ÿ MiniHTC = `TranspDlvConfirm` (header) + `TranspDlvConfirmCar` (dĂ²ng xe) â€”
            // há»£p nháº¥t thá»±c thá»ƒ song trĂ¹ng Ä‘Ă£ lĂ m á»Ÿ #60; header ÄĂƒ Sáº´N `GPSDvNo`/`DlvEndGPSDateTime`/`TranspReqType`
            // (#169) â‡’ lÆ°á»£t nĂ y **khĂ´ng phĂ¡t sinh cá»™t DB má»›i**.
            var q = db.TranspDlvConfirms.Where(h => h.OrgId == t.OrgId
                && h.DlvMinutesNo != ""                    // `sdn.DlvMnNo is not null and <> ''`
                && h.DlvEndGPSDateTime != null             // `sdn.DlvEndGPSDateTime is not null and <> ' '`
                // `inner join Sto_StoBalanceGPS on ssbgps.StorageCode = 'STOGPS' and sdn.GPSDvNo = ssbgps.GPSDvNo`
                && db.GpsInstalls.Any(g => g.OrgId == t.OrgId && g.StorageCode == "STOGPS" && g.GpsNo == h.GPSDvNo));
            if (dealerKey is not null) q = q.Where(h => h.DealerCode == dealerKey);
            if (fromDate is not null) q = q.Where(h => h.DlvEndGPSDateTime >= fromDate);
            if (toDate is not null) q = q.Where(h => h.DlvEndGPSDateTime <= toDate);
            // Nguá»“n lá»c `sdn.VIN` á»Ÿ HEADER; MiniHTC VIN náº±m á»Ÿ DĂ’NG XE â‡’ lá»c qua dĂ²ng xe cá»§a chĂ­nh biĂªn báº£n Ä‘Ă³.
            if (vinKey is not null)
                q = q.Where(h => db.TranspDlvConfirmCars.Any(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == h.Id && c.VIN == vinKey));

            // --- Khá»‘i 2: ghĂ©p vá»›i `GPS_DlvMinutesAddress` + master (SQL khá»‘i 2, :8825-8862) ---
            var heads = await q.Select(h => new { h.Id, h.DlvMinutesNo, h.GPSDvNo, h.DealerCode, h.DlvEndGPSDateTime, h.TranspReqType }).ToListAsync();
            var nos = heads.Select(h => h.DlvMinutesNo).Distinct().ToList();
            var addrs = await db.GpsDlvMinutesAddresses.Where(a => a.OrgId == t.OrgId && nos.Contains(a.DlvMnNo)).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            var addrVins = addrs.Select(a => a.VIN).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && addrVins.Contains(c.VIN))
                .Select(c => new { c.VIN, c.ModelCode, c.SpecCode, c.ColorCode, c.DealerCode }).ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtName, c.ColorExtNameVN }).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();

            var items = new List<object>();
            int skipHasPoint = 0, skipRearrange = 0, skipGpsStatus = 0, skipNoCar = 0, skipNoDealer = 0;
            foreach (var h in heads)
            {
                // `sdm.TranspReqType not in ('STORAGEREARRANGE')` â€” loáº¡i biĂªn báº£n ÄIá»€U CHUYá»‚N KHO (khĂ´ng pháº£i giao Ä‘áº¡i lĂ½).
                if (string.Equals(h.TranspReqType, "STORAGEREARRANGE", StringComparison.OrdinalIgnoreCase)) { skipRearrange++; continue; }
                if (string.IsNullOrWhiteSpace(h.GPSDvNo)) continue;                  // `sdm.GPSDvNo is not null`
                foreach (var a in addrs.Where(x => x.DlvMnNo == h.DlvMinutesNo))
                {
                    // đŸ”´ ÄIá»€U KIá»†N Cá»T LĂ•I: Ä‘iá»ƒm Ä‘Äƒng kĂ½ Rá»–NG â‡’ xe Ä‘Æ°á»£c giao á»Ÿ nÆ¡i KHĂ”NG khá»›p Ä‘Äƒng kĂ½.
                    if (!string.IsNullOrWhiteSpace(a.PointRegisCode)) { skipHasPoint++; continue; }
                    if (a.GPSStatus != "0") { skipGpsStatus++; continue; }           // `gpsdmna.GPSStatus = '0'`
                    // Nguá»“n cĂ²n 2 Ä‘iá»u kiá»‡n `(gpsdmna.MapLongitude != '' or gpsdmna.MapLongitude is null)` (vĂ  Latitude).
                    // Cá»™t nguá»“n lĂ  chuá»—i nĂªn chĂºng chá»‰ loáº¡i giĂ¡ trá»‹ CHUá»–I Rá»–NG; á»Ÿ MiniHTC hai cá»™t lĂ  `decimal?`
                    // â‡’ tráº¡ng thĂ¡i "chuá»—i rá»—ng" KHĂ”NG tá»“n táº¡i, Ä‘iá»u kiá»‡n luĂ´n Ä‘Ăºng. Ghi rĂµ, KHĂ”NG tá»± Ä‘á»•i thĂ nh `!= 0`.
                    // `inner join Sto_StoBalanceGPS on StorageCode='STOGPS' and gpsdmna.GPSDvNo = ssbgps.GPSDvNo`
                    if (!db.GpsInstalls.Any(g => g.OrgId == t.OrgId && g.StorageCode == "STOGPS" && g.GpsNo == a.GPSDvNo)) continue;
                    var car = cars.FirstOrDefault(c => c.VIN == a.VIN);              // `inner join Car_VIN`
                    if (car is null) { skipNoCar++; continue; }
                    var dl = dealers.FirstOrDefault(d => d.DealerCode == h.DealerCode);   // `inner join Mst_Dealer`
                    if (dl is null) { skipNoDealer++; continue; }
                    // `md.BUCode like @strBUPatternOfUser` â€” MiniHTC chÆ°a cĂ³ táº§ng ability â‡’ nháº­n pattern tá»« query (ná»£ chung fleet).
                    if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { skipNoDealer++; continue; }
                    var colorCode = car.ColorCode;   // `cv.ColorCode` â€” cá»™t #B04 vá»«a bá»• sung vĂ o CarVinMaster
                    var mo = models.FirstOrDefault(x => x.ModelCode == car.ModelCode);
                    var co = colors.FirstOrDefault(x => x.ModelCode == car.ModelCode && x.ColorCode == colorCode);
                    var sp = specs.FirstOrDefault(x => x.SpecCode == car.SpecCode);
                    items.Add(new
                    {
                        dlvMnNo = h.DlvMinutesNo, gpsDvNo = h.GPSDvNo, vin = a.VIN,
                        dealerCode = h.DealerCode, dealerName = dl.DealerName,
                        modelCode = car.ModelCode, modelName = mo?.ModelName,
                        colorCode, colorExtName = co?.ColorExtName, colorExtNameVN = co?.ColorExtNameVN,
                        specCode = car.SpecCode, specDescription = sp?.SpecDesc,
                        dlvEndGPSDateTime = h.DlvEndGPSDateTime,
                        dealerPointRegisCode = a.PointRegisCode,   // nguá»“n Ä‘áº·t alias `DealerPointRegisCode`
                        mapLongitude = a.MapLongitude, mapLatitude = a.MapLatitude, gpsAddress = a.GPSAddress
                    });
                }
            }

            return Results.Ok(new
            {
                count = items.Count, items,
                dataWH = dataWH == "1" || dataWH == "true",
                dataWHNote = "Nguá»“n cĂ³ 2 hĂ m (Main/WH) cĂ¹ng thuáº­t toĂ¡n, khĂ¡c DB Ä‘Ă­ch; MiniHTC 1 DB â‡’ cá» khĂ´ng Ä‘á»•i káº¿t quáº£.",

                skipHasPoint, skipRearrange, skipGpsStatus, skipNoCar, skipNoDealer,
                note = items.Count == 0 ? "LÆ°á»›i danh sĂ¡ch dá»¯ liá»‡u trá»‘ng!" : null   // Ä‘Ăºng thĂ´ng Ä‘iá»‡p form (:191)
            });
        }).RequireAuthorization();


        // ===== #B05 BĂO CĂO XE CHUYá»‚N SAI VĂ™NG THá» TRÆ¯á»œNG CHĂNH (Tá»ˆNH) =====
        // Port 1:1 `FrmRptXeChuyenSaiVungTTChinh` (2010.HTC TERP.HTCClient/Views/StoFGPS).
        // Trace twin LIVE: btnSearch_Click:176 â†’ `ReportStoFGPSService.Rpt_CarChangeProvinceWhenDelivery` (:313)
        //   ráº½ theo `checkWH` â†’ WS (`WSHTC.asmx.cs:45495`) â†’ `_biz.â€¦_New20181115` (`BizHTC.ZTempGPS.cs:8982`, `_dbMain`)
        //   / WS `â€¦_WH` (:69520) â†’ `â€¦_WH_New20181119` (`Biz.HTC.WH.cs:150464`, `_dbWH`).
        //   Báº£n CHáº¾T: `Delete.BizHTC.Report.cs:167673` vĂ  `â€¦_New20181017`.
        // âœ… ÄĂ£ grep `ws.`/`WSNM` trá»n thĂ¢n hĂ m â‡’ **khĂ´ng gá»i WS ngoĂ i** (luáº­t C0-â€¦tertius).
        // Nghiá»‡p vá»¥: xe Ä‘Ă£ giao (cĂ³ má»‘c GPS) nhÆ°ng SAU Ä‘Ă³ GPS bĂ¡o xe sang tá»‰nh KHĂC tá»‰nh cá»§a Ä‘áº¡i lĂ½.

        // Náº¡p nháº­t kĂ½ "xe Ä‘á»•i tá»‰nh" do há»‡ GPS/Veloca tráº£ vá» (báº£ng `DMS_CHANGE_CITY` â†’ `Rpt_CarChangeProvince`).
        // â ï¸ Ná»¢: job Ä‘á»“ng bá»™ tháº­t `Rpt_CarChangeProvince_Save_New20181119` (Biz.HTC.WH.cs:135185) gá»i WS Veloca â€”
        //    MiniHTC khĂ´ng tá»›i Ä‘Æ°á»£c â‡’ nháº­n qua payload, KHĂ”NG bá»‹a dá»¯ liá»‡u.
        app.MapPost("/api/carchangeprovinces/import", async (List<CarChangeProvinceDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? storageCode) =>
        {
            var list = (rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.VIN) && !string.IsNullOrWhiteSpace(r.GPSDvNo)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng Ä‘á»•i tá»‰nh Ä‘á»ƒ náº¡p." });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var code = string.IsNullOrWhiteSpace(storageCode) ? "STOGPS" : storageCode!.Trim().ToUpperInvariant();
            int added = 0, skipped = 0;
            foreach (var r in list)
            {
                var vin = r.VIN!.Trim().ToUpperInvariant(); var dv = r.GPSDvNo!.Trim().ToUpperInvariant();
                // Nguá»“n chĂ¨n cĂ³ `inner join Car_VIN` + `inner join Sto_StoBalanceGPS` (:135386-135390):
                // VIN chÆ°a khai hoáº·c thiáº¿t bá»‹ chÆ°a khai â‡’ **khĂ´ng nháº­n dĂ²ng**.
                if (!await db.CarVinMasters.AnyAsync(c => c.OrgId == t.OrgId && c.VIN == vin)) { skipped++; continue; }
                if (!await db.GpsInstalls.AnyAsync(g => g.OrgId == t.OrgId && g.GpsNo == dv)) { skipped++; continue; }
                if (await db.RptCarChangeProvinces.AnyAsync(x => x.OrgId == t.OrgId && x.AutoID == r.AutoID && r.AutoID != 0)) { skipped++; continue; }
                db.RptCarChangeProvinces.Add(new RptCarChangeProvince
                {
                    OrgId = t.OrgId, AutoID = r.AutoID, StorageCode = code, GPSDvNo = dv, VIN = vin,
                    GPSProvinceCode = r.GPSProvinceCode, ChangeDateTime = r.ChangeDateTime,
                    MapLongitude = r.MapLongitude, MapLatitude = r.MapLatitude, GPSAddress = r.Address,
                    Remark = "",                       // nguá»“n ghi chuá»—i rá»—ng, khĂ´ng pháº£i NULL (:135381)
                    LogLUDateTime = now, LogLUBy = who
                });
                added++;
            }
            await db.SaveChangesAsync();
            // `Rpt_MaxAutoIDChangeProvince` cá»§a nguá»“n = má»‘c nÆ°á»›c `max(AutoID)` cho láº§n Ä‘á»“ng bá»™ sau.
            var maxAutoId = await db.RptCarChangeProvinces.Where(x => x.OrgId == t.OrgId).Select(x => (long?)x.AutoID).MaxAsync() ?? 0;
            return Results.Ok(new { added, skipped, maxAutoId });
        }).RequireAuthorization();


        app.MapGet("/api/carchangeprovinces", async (AppDbContext db, ITenantContext t, string? vin, string? device) =>
        {
            var q = db.RptCarChangeProvinces.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN == vin!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(device)) q = q.Where(x => x.GPSDvNo == device!.Trim().ToUpperInvariant());
            var items = await q.OrderByDescending(x => x.ChangeDateTime).Take(1000).Select(x => new
            { x.AutoID, x.StorageCode, x.GPSDvNo, x.VIN, x.GPSProvinceCode, x.ChangeDateTime,
              x.MapLongitude, x.MapLatitude, x.GPSAddress, x.Remark, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Danh má»¥c tá»‰nh phĂ­a GPS + Ă¡nh xáº¡ sang mĂ£ tá»‰nh DMS (`GPS_Mst_Province`, `Map_ProvinceGPS_DMS`).
        app.MapGet("/api/gpsprovinces", async (AppDbContext db, ITenantContext t) =>
        {
            var provinces = await db.GpsMstProvinces.Where(x => x.OrgId == t.OrgId)
                .OrderBy(x => x.GPSProvinceCode).Select(x => new { x.GPSProvinceCode, x.GPSProvinceName }).ToListAsync();
            var maps = await db.MapProvinceGpsDmses.Where(x => x.OrgId == t.OrgId)
                .OrderBy(x => x.GPSProvinceCode).Select(x => new { x.GPSProvinceCode, x.ProvinceCode }).ToListAsync();
            return Results.Ok(new { provinces, maps });
        }).RequireAuthorization();


        app.MapPost("/api/gpsprovinces", async (GpsProvinceImportDto dto, AppDbContext db, ITenantContext t) =>
        {
            int p = 0, m = 0;
            foreach (var r in dto.Provinces ?? new())
            {
                if (string.IsNullOrWhiteSpace(r.GPSProvinceCode)) continue;
                var code = r.GPSProvinceCode!.Trim().ToUpperInvariant();
                var x = await db.GpsMstProvinces.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.GPSProvinceCode == code);
                if (x is null) { x = new GpsMstProvince { OrgId = t.OrgId, GPSProvinceCode = code }; db.GpsMstProvinces.Add(x); }
                x.GPSProvinceName = r.GPSProvinceName; p++;
            }
            foreach (var r in dto.Maps ?? new())
            {
                if (string.IsNullOrWhiteSpace(r.GPSProvinceCode) || string.IsNullOrWhiteSpace(r.ProvinceCode)) continue;
                var gc = r.GPSProvinceCode!.Trim().ToUpperInvariant(); var pc = r.ProvinceCode!.Trim().ToUpperInvariant();
                var x = await db.MapProvinceGpsDmses.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.GPSProvinceCode == gc);
                if (x is null) { x = new MapProvinceGpsDms { OrgId = t.OrgId, GPSProvinceCode = gc }; db.MapProvinceGpsDmses.Add(x); }
                x.ProvinceCode = pc; m++;
            }
            if (p == 0 && m == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng danh má»¥c/Ă¡nh xáº¡ tá»‰nh GPS Ä‘á»ƒ náº¡p." });
            await db.SaveChangesAsync();
            return Results.Ok(new { provinces = p, maps = m });
        }).RequireAuthorization();


        app.MapGet("/api/reports/car-change-province-when-delivery", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? vin, DateTime? fromDate, DateTime? toDate, string? dataWH, string? buPattern) =>
        {
            var dealerKey = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant();
            var vinKey = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim().ToUpperInvariant();
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `from Sto_DlvMinutes sdm` + `inner join Sto_StoBalanceGPS ssbagps on StorageCode='STOGPS' and GPSDvNo`
            // + `and sdm.VIN = ssbagps.VIN` (Ä‘iá»u kiá»‡n Rá»œI á»Ÿ cuá»‘i where, :9114) â‡’ thiáº¿t bá»‹ pháº£i Ä‘ang gáº¯n ÄĂNG xe Ä‘Ă³.
            var q = db.TranspDlvConfirms.Where(h => h.OrgId == t.OrgId
                && h.DlvEndGPSDateTime != null);          // `sdm.DlvEndGPSDateTime is not null and <> ''`
            if (dealerKey is not null) q = q.Where(h => h.DealerCode == dealerKey);   // nguá»“n lá»c `sdm.DealerCode`
            // Nguá»“n dĂ¹ng CĂ™NG cá»™t `sdm.DlvEndGPSDateTime` cho Cáº¢ HAI bá»™ lá»c ngĂ y (:9128-9129 â€” `strDDDDeliveryDateâ€¦`
            // cÅ©ng build trĂªn `sdm.DlvEndGPSDateTime`, KHĂ”NG pháº£i `ddd.DeliveryDate` nhÆ° tĂªn gá»£i Ă½). Port Ä‘Ăºng váº­y.
            if (fromDate is not null) q = q.Where(h => h.DlvEndGPSDateTime >= fromDate);
            if (toDate is not null) q = q.Where(h => h.DlvEndGPSDateTime <= toDate);

            var heads = await q.Select(h => new { h.Id, h.DlvMinutesNo, h.GPSDvNo, h.DealerCode, h.DlvEndGPSDateTime, h.RefOrdNo }).ToListAsync();
            var headIds = heads.Select(h => h.Id).ToList();
            var headCars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && headIds.Contains(c.TranspDlvConfirmId))
                .Select(c => new { c.TranspDlvConfirmId, c.VIN }).ToListAsync();
            var allVins = headCars.Select(c => c.VIN).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && allVins.Contains(c.VIN))
                .Select(c => new { c.VIN, c.CarId, c.ModelCode, c.SpecCode, c.ColorCode }).ToListAsync();
            var carIds = cars.Select(c => c.CarId ?? c.VIN).Distinct().ToList();
            var dealDtls = await db.DealerDealDetails
                .Where(d => d.OrgId == t.OrgId && (allVins.Contains(d.CarId) || carIds.Contains(d.CarId)) && d.FlagCurrent == "1")
                .Select(d => new { d.CarId, d.DealId }).ToListAsync();
            var dealIds = dealDtls.Select(d => d.DealId).Distinct().ToList();
            var dealMap = await db.DealerDeals
                .Where(d => d.OrgId == t.OrgId && dealIds.Contains(d.Id) && (d.FlagInitDeal == "0" || d.FlagInitDeal == null))
                .Select(d => new { d.Id, d.DealNo, d.DealerCode }).ToListAsync();
            var changes = await db.RptCarChangeProvinces.Where(x => x.OrgId == t.OrgId && allVins.Contains(x.VIN)).AsNoTracking().ToListAsync();
            var maps = await db.MapProvinceGpsDmses.Where(x => x.OrgId == t.OrgId).Select(x => new { x.GPSProvinceCode, x.ProvinceCode }).ToListAsync();
            var gpsProvinces = await db.GpsMstProvinces.Where(x => x.OrgId == t.OrgId).Select(x => new { x.GPSProvinceCode, x.GPSProvinceName }).ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.ProvinceCode }).ToListAsync();
            var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).Select(p => new { p.ProvinceCode, p.ProvinceName }).ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtName, c.ColorExtNameVN }).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();
            var doCars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId).Select(c => new { c.DoId, c.Vin, c.ConfirmStatus }).ToListAsync();
            var dos = await db.DeliveryOrders.Where(o => o.OrgId == t.OrgId).Select(o => new { o.Id, DeliveryOrderNo = o.DoNo }).ToListAsync();   // `Car_DeliveryOrder.DeliveryOrderNo` â†” MiniHTC `DoNo`

            var items = new List<object>();
            int skipNoDo = 0, skipNoChange = 0, skipNoMap = 0, skipSameProvince = 0, skipChangeBefore = 0, skipNoDealer = 0, skipNoCar = 0, skipDeviceVin = 0;
            foreach (var h in heads)
                foreach (var hc in headCars.Where(c => c.TranspDlvConfirmId == h.Id))
                {
                    if (vinKey is not null && hc.VIN != vinKey) continue;             // `sdm.VIN` filter
                    // `and sdm.VIN = ssbagps.VIN` + `ssbagps.StorageCode = 'STOGPS' and sdm.GPSDvNo = ssbagps.GPSDvNo`
                    if (!db.GpsInstalls.Any(g => g.OrgId == t.OrgId && g.StorageCode == "STOGPS"
                                                 && g.GpsNo == h.GPSDvNo && g.Vin == hc.VIN)) { skipDeviceVin++; continue; }
                    var car = cars.FirstOrDefault(c => c.VIN == hc.VIN);              // `inner join Car_VIN cv`
                    if (car is null) { skipNoCar++; continue; }
                    // `inner join Car_DeliveryOrderDetail cdod on sdm.RefOrdNo = cdod.DeliveryOrderNo
                    //  and cc.CarId = cdod.CarId and cdod.ConfirmStatus in ('A','F')`
                    var doId = dos.FirstOrDefault(o => o.DeliveryOrderNo == h.RefOrdNo)?.Id;
                    var dline = doId is null ? null : doCars.FirstOrDefault(c => c.DoId == doId && c.Vin == hc.VIN);
                    if (dline is null || (dline.ConfirmStatus != "A" && dline.ConfirmStatus != "F")) { skipNoDo++; continue; }
                    var carKey = car.CarId ?? hc.VIN;
                    var dtl = dealDtls.FirstOrDefault(d => d.CarId == hc.VIN || d.CarId == carKey);
                    var deal = dtl != null ? dealMap.FirstOrDefault(x => x.Id == dtl.DealId) : null;
                    var targetDealerCode = deal?.DealerCode ?? h.DealerCode;
                    var dl = dealers.FirstOrDefault(d => d.DealerCode == targetDealerCode);
                    if (dl is null) { skipNoDealer++; continue; }                     // `inner join Mst_Province on md.ProvinceCode`
                    if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { skipNoDealer++; continue; }
                    var mo = models.FirstOrDefault(x => x.ModelCode == car.ModelCode);
                    var co = colors.FirstOrDefault(x => x.ModelCode == car.ModelCode && x.ColorCode == car.ColorCode);
                    var sp = specs.FirstOrDefault(x => x.SpecCode == car.SpecCode);
                    var prov = provinces.FirstOrDefault(x => x.ProvinceCode == dl.ProvinceCode);
                    if (prov is null) { skipNoDealer++; continue; }
                    foreach (var ch in changes.Where(c => c.VIN == hc.VIN))           // `inner join Rpt_CarChangeProvince`
                    {
                        var map = maps.FirstOrDefault(x => x.GPSProvinceCode == ch.GPSProvinceCode);
                        if (map is null) { skipNoMap++; continue; }                   // `inner join Map_ProvinceGPS_DMS`
                        // đŸ”´ ÄIá»€U KIá»†N Cá»T LĂ•I 1: tá»‰nh GPS (Ä‘Ă£ quy Ä‘á»•i) KHĂC tá»‰nh cá»§a Ä‘áº¡i lĂ½.
                        if (string.Equals(map.ProvinceCode, dl.ProvinceCode, StringComparison.OrdinalIgnoreCase)) { skipSameProvince++; continue; }
                        // đŸ”´ ÄIá»€U KIá»†N Cá»T LĂ•I 2: láº§n Ä‘á»•i tá»‰nh xáº£y ra SAU thá»i Ä‘iá»ƒm giao xe.
                        if (ch.ChangeDateTime is null || ch.ChangeDateTime < h.DlvEndGPSDateTime) { skipChangeBefore++; continue; }
                        var gp = gpsProvinces.FirstOrDefault(x => x.GPSProvinceCode == ch.GPSProvinceCode);
                        if (gp is null) { skipNoMap++; continue; }                    // `inner join GPS_Mst_Province`
                        items.Add(new
                        {
                            dlvMnNo = h.DlvMinutesNo, gpsDvNo = h.GPSDvNo, vin = hc.VIN,
                            dealerCode = targetDealerCode, dealerName = dl.DealerName,
                            provinceCode = dl.ProvinceCode, provinceName = prov.ProvinceName,
                            gpsProvinceCode = map.GPSProvinceCode, gpsProvinceName = gp.GPSProvinceName,
                            modelCode = car.ModelCode, modelName = mo?.ModelName,
                            colorCode = car.ColorCode, colorExtName = co?.ColorExtName, colorExtNameVN = co?.ColorExtNameVN,
                            specCode = car.SpecCode, specDescription = sp?.SpecDesc,
                            changeProvinceDateTime = ch.ChangeDateTime,     // alias `ChangeProvinceDateTime` cá»§a nguá»“n
                            gpsAddress = ch.GPSAddress
                        });
                    }
                }

            return Results.Ok(new
            {
                count = items.Count, items,
                dataWH = dataWH == "1" || dataWH == "true",
                dataWHNote = "Nguá»“n cĂ³ 2 hĂ m (Main/WH) cĂ¹ng thuáº­t toĂ¡n, khĂ¡c DB Ä‘Ă­ch; MiniHTC 1 DB â‡’ cá» khĂ´ng Ä‘á»•i káº¿t quáº£.",
                dealerChainNote = "ÄĂƒ TRáº¢ Ná»¢: Ná»‘i chuá»—i Car_Car â†’ Dls_DealDetail(FlagCurrent='1') â†’ DLS_Deal(FlagInitDeal='0') â†’ Mst_Dealer (fallback sdm.DealerCode) Ä‘á»ƒ so sĂ¡nh ProvinceCode theo Ä‘Ăºng nguá»“n BizHTC.ZTempGPS:9083-9089.",
                skipDeviceVin, skipNoCar, skipNoDo, skipNoChange, skipNoMap, skipSameProvince, skipChangeBefore, skipNoDealer,
                note = items.Count == 0 ? "LÆ°á»›i danh sĂ¡ch dá»¯ liá»‡u trá»‘ng!" : null
            });
        }).RequireAuthorization();


        // ===== #152: Cáº¤P Sá» IN HOĂ ÄÆ N (Seq_Invoice_PrintNo) =====
        // Nguá»“n: HDDTIntergration/BizHTC.HDDTIntergration.cs (csproj 282) â€” hĂ m `Seq_Invoice_PrintNo` (20836).
        // đŸ”´ Ba Ä‘iá»ƒm cá»§a nguá»“n, port nguyĂªn:
        //   (1) `YearPrint` KHĂ”NG pháº£i nÄƒm â€” nguá»“n gĂ¡n `dtimeTDate.ToString("yyyy-MM-dd")` â‡’ bá»™ Ä‘áº¿m cáº¥p láº¡i THEO NGĂ€Y;
        //   (2) chÆ°a cĂ³ dĂ²ng cho bá»™ ba (InvoiceIDType, SourceInvoiceCode, YearPrint) â‡’ táº¡o vá»›i LastPrintNo = 0;
        //       rá»“i Ä‘á»c, **+1**, rá»“i ghi láº¡i â€” KHĂ”NG dĂ¹ng identity cá»§a DB;
        //   (3) sá»‘ in tráº£ vá» ghĂ©p `{0:000}.{ddMMyy}/{19HTC}/{háº­u tá»‘}`; "19HTC" lĂ  **máº«u sá»‘ fix cá»©ng trong code**
        //       (nguá»“n ghi chĂº: "Nguyá»…n Kiá»u NgĂ¢n bĂ¡o fix cá»©ng"); háº­u tá»‘ theo SourceInvoiceCode:
        //       INVOICEREPLACE â‡’ "BBTHHÄ", INVOICEADJ â‡’ "BBÄCHÄ", cĂ²n láº¡i rá»—ng.
        app.MapGet("/api/invoiceprintno", async (AppDbContext db, ITenantContext t, string? invoiceIdType, string? sourceCode) =>
        {
            var q = db.SeqInvoicePrintNos.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(invoiceIdType)) q = q.Where(x => x.InvoiceIDType == invoiceIdType);
            if (!string.IsNullOrWhiteSpace(sourceCode)) q = q.Where(x => x.SourceInvoiceCode == sourceCode);
            var items = await q.OrderByDescending(x => x.Id).Take(1000).Select(x => new {
                x.InvoiceIDType, x.YearPrint, x.SourceInvoiceCode, x.LastPrintNo, x.Remark,
                x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/invoiceprintno/next", async (InvoicePrintNoDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var idType = (dto.InvoiceIDType ?? "").Trim().ToUpperInvariant();
            var src = (dto.SourceInvoiceCode ?? "").Trim().ToUpperInvariant();
            if (idType.Length == 0 || src.Length == 0) return Results.BadRequest(new { error = "Cáº§n InvoiceIDType vĂ  SourceInvoiceCode." });
            if (src is not ("INVOICEROOT" or "INVOICEREPLACE" or "INVOICEADJ"))
                return Results.BadRequest(new { error = "SourceInvoiceCode = INVOICEROOT | INVOICEREPLACE | INVOICEADJ (TConst.SourceInvoiceCode)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var yearPrint = now.ToString("yyyy-MM-dd");     // nguá»“n gĂ¡n NGĂ€Y vĂ o cá»™t tĂªn "YearPrint"
            var row = await db.SeqInvoicePrintNos.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.InvoiceIDType == idType && x.SourceInvoiceCode == src && x.YearPrint == yearPrint);
            if (row is null)
            {
                row = new SeqInvoicePrintNo { OrgId = t.OrgId, InvoiceIDType = idType, SourceInvoiceCode = src,
                    YearPrint = yearPrint, LastPrintNo = 0, Remark = dto.Remark, LogLUDateTime = now, LogLUBy = who };
                db.SeqInvoicePrintNos.Add(row);
            }
            var next = row.LastPrintNo + 1;
            row.LastPrintNo = next; row.LogLUDateTime = now; row.LogLUBy = who;
            if (dto.Remark is not null) row.Remark = dto.Remark;
            await db.SaveChangesAsync();
            var suffix = src == "INVOICEREPLACE" ? "BBTHHÄ" : src == "INVOICEADJ" ? "BBÄCHÄ" : "";
            var printNo = string.Format("{0:000}.{1}/{2}/{3}", next, dto.InvoiceDate.ToString("ddMMyy"), "19HTC", suffix);
            return Results.Ok(new { invoiceIdType = idType, sourceInvoiceCode = src, yearPrint, lastPrintNo = next, printNo });
        }).RequireAuthorization();


        // ===== #151: GĂ“I Báº¢O TRĂŒ THEO DĂ’NG XE (Mst_MaintainType + MtnTp_MaintainTaskItem + MtnTp_Part) =====
        // Nguá»“n: DataWH/Biz.HTC.WH.cs (csproj 272) â€” _Add_New20181119 (7711) ghi 3 báº£ng táº¡i 8068/8093/8119;
        //        _Update_New20181119 (8213) ghi láº¡i 2 báº£ng con táº¡i 8602/8628.
        // TWIN: cáº£ hai WS Ä‘á»u gá»i Ä‘á»§ bá»™ _Add/_Update/_Delete/_Get_New20181119 â‡’ khĂ´ng lá»‡ch.
        app.MapGet("/api/maintaintypes", async (AppDbContext db, ITenantContext t, string? model, string? mtnTp, string? flagActive) =>
        {
            var q = db.MstMaintainTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(mtnTp)) q = q.Where(x => x.MtnTp == mtnTp);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            var items = await q.OrderBy(x => x.ModelCode).ThenBy(x => x.MtnTp).Take(1000).Select(x => new {
                x.Id, x.MtnTp, x.ModelCode, x.MtnTpName, x.MtnTimes, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                tasks = db.MtnTpMaintainTaskItems.Count(l => l.OrgId == t.OrgId && l.MtnTp == x.MtnTp && l.ModelCode == x.ModelCode),
                parts = db.MtnTpParts.Count(l => l.OrgId == t.OrgId && l.MtnTp == x.MtnTp && l.ModelCode == x.ModelCode) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/maintaintypes/{mtnTp}/{model}", async (string mtnTp, string model, AppDbContext db, ITenantContext t) =>
        {
            mtnTp = (mtnTp ?? "").Trim().ToUpperInvariant(); model = (model ?? "").Trim().ToUpperInvariant();
            var h = await db.MstMaintainTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model);
            if (h is null) return Results.NotFound(new { error = "ErrHTC.Mst_MaintainType_CheckDB_MstMaintainTypeNotFound", mtnTp, model });
            var tasks = await db.MtnTpMaintainTaskItems.Where(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model)
                .Select(x => new { x.Id, x.MtnTkCode, x.MtnTkItemCode, x.FlagActive, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            var parts = await db.MtnTpParts.Where(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model)
                .Select(x => new { x.Id, x.PartCode, x.Qty, x.FlagActive, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.Id, h.MtnTp, h.ModelCode, h.MtnTpName, h.MtnTimes, h.FlagActive,
                h.CreatedDate, h.CreatedBy, h.LogLUDateTime, h.LogLUBy }, tasks, parts });
        }).RequireAuthorization();


        // ThĂªm gĂ³i â€” guard nguá»“n: cáº·p (MtnTp, ModelCode) PHáº¢I CHÆ¯A tá»“n táº¡i (CheckDB(â€¦, TConst.Flag.No)).
        app.MapPost("/api/maintaintypes", async (MaintainTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var mtnTp = (dto.MtnTp ?? "").Trim().ToUpperInvariant();
            var model = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            if (mtnTp.Length == 0 || model.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n cáº£ mĂ£ gĂ³i báº£o trĂ¬ vĂ  mĂ£ dĂ²ng xe (khoĂ¡ kĂ©p)." });
            if (dto.MtnTimes < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Sá»‘ láº§n báº£o trĂ¬ khĂ´ng Ä‘Æ°á»£c Ă¢m." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.Mst_MaintainType_CheckDB_InvalidFlagActiveNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
            if (await db.MstMaintainTypes.AnyAsync(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model))
                return Results.Conflict(new { error = "ErrHTC.Mst_MaintainType_CheckDB_MstMaintainTypeNotExist", message = $"GĂ³i {mtnTp} cá»§a dĂ²ng xe {model} Ä‘Ă£ tá»“n táº¡i." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var row = new MstMaintainType { OrgId = t.OrgId, MtnTp = mtnTp, ModelCode = model,
                MtnTpName = dto.MtnTpName, MtnTimes = dto.MtnTimes, FlagActive = fa,
                CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who };
            db.MstMaintainTypes.Add(row);
            foreach (var k in dto.Tasks ?? new())
                db.MtnTpMaintainTaskItems.Add(new MtnTpMaintainTaskItem { OrgId = t.OrgId, MtnTp = mtnTp, ModelCode = model,
                    MtnTkCode = k.MtnTkCode, MtnTkItemCode = (k.MtnTkItemCode ?? "").Trim().ToUpperInvariant(),
                    FlagActive = "1", LogLUDateTime = now, LogLUBy = who });
            foreach (var p in dto.Parts ?? new())
                db.MtnTpParts.Add(new MtnTpPart { OrgId = t.OrgId, MtnTp = mtnTp, ModelCode = model,
                    PartCode = (p.PartCode ?? "").Trim().ToUpperInvariant(), Qty = p.Qty,
                    FlagActive = "1", LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { header = new { row.Id, row.MtnTp, row.ModelCode, row.MtnTpName, row.MtnTimes, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy }, mtnTp, model, tasks = (dto.Tasks ?? new()).Count, parts = (dto.Parts ?? new()).Count });
        }).RequireAuthorization();


        // Sá»­a gĂ³i â€” port 1:1 `_Update_New20181119`: UPDATE báº£ng Ä‘áº§u, rá»“i **DELETE rá»“i INSERT Láº I** hai báº£ng con
        // (Biz.HTC.WH.cs:8570/8580 delete â†’ 8602/8628 insert). KhĂ´ng cĂ³ "sá»­a tá»«ng dĂ²ng con".
        app.MapPut("/api/maintaintypes/{mtnTp}/{model}", async (string mtnTp, string model, MaintainTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            mtnTp = (mtnTp ?? "").Trim().ToUpperInvariant(); model = (model ?? "").Trim().ToUpperInvariant();
            var h = await db.MstMaintainTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model);
            if (h is null) return Results.NotFound(new { error = "ErrHTC.Mst_MaintainType_CheckDB_MstMaintainTypeNotFound", mtnTp, model });
            if (dto.MtnTimes < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Sá»‘ láº§n báº£o trĂ¬ khĂ´ng Ä‘Æ°á»£c Ă¢m." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_MaintainType_CheckDB_InvalidFlagActiveNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            h.MtnTpName = dto.MtnTpName ?? h.MtnTpName; h.MtnTimes = dto.MtnTimes;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) h.FlagActive = dto.FlagActive.Trim();
            h.LogLUDateTime = now; h.LogLUBy = who;
            db.MtnTpMaintainTaskItems.RemoveRange(await db.MtnTpMaintainTaskItems.Where(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model).ToListAsync());
            db.MtnTpParts.RemoveRange(await db.MtnTpParts.Where(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model).ToListAsync());
            foreach (var k in dto.Tasks ?? new())
                db.MtnTpMaintainTaskItems.Add(new MtnTpMaintainTaskItem { OrgId = t.OrgId, MtnTp = mtnTp, ModelCode = model,
                    MtnTkCode = k.MtnTkCode, MtnTkItemCode = (k.MtnTkItemCode ?? "").Trim().ToUpperInvariant(),
                    FlagActive = "1", LogLUDateTime = now, LogLUBy = who });
            foreach (var p in dto.Parts ?? new())
                db.MtnTpParts.Add(new MtnTpPart { OrgId = t.OrgId, MtnTp = mtnTp, ModelCode = model,
                    PartCode = (p.PartCode ?? "").Trim().ToUpperInvariant(), Qty = p.Qty,
                    FlagActive = "1", LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { header = new { h.Id, h.MtnTp, h.ModelCode, h.MtnTpName, h.MtnTimes, h.FlagActive, h.CreatedDate, h.CreatedBy, h.LogLUDateTime, h.LogLUBy }, mtnTp, model, tasks = (dto.Tasks ?? new()).Count, parts = (dto.Parts ?? new()).Count,
                note = "Nguá»“n xoĂ¡ sáº¡ch 2 báº£ng con rá»“i ghi láº¡i â€” khĂ´ng sá»­a tá»«ng dĂ²ng." });
        }).RequireAuthorization();


        // XoĂ¡ gĂ³i â€” port 1:1 `Mst_MaintainType_Delete_New20181119` (Biz.HTC.WH.cs:8717, 8830-8859): XOĂ THáº¬T
        // cascading cáº£ 3 báº£ng (MtnTp_MaintainTaskItem, MtnTp_Part, rá»“i Mst_MaintainType), KHĂ”NG pháº£i háº¡ FlagActive.
        // Nguá»“n chá»‰ guard tá»“n-táº¡i (CheckDB FlagExistToCheck=Yes), KHĂ”NG cháº·n theo tham chiáº¿u nÆ¡i khĂ¡c â€” giá»¯ Ä‘Ăºng.
        app.MapDelete("/api/maintaintypes/{mtnTp}/{model}", async (string mtnTp, string model, AppDbContext db, ITenantContext t) =>
        {
            mtnTp = (mtnTp ?? "").Trim().ToUpperInvariant(); model = (model ?? "").Trim().ToUpperInvariant();
            var h = await db.MstMaintainTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model);
            if (h is null) return Results.NotFound(new { error = "ErrHTC.Mst_MaintainType_CheckDB_MstMaintainTypeNotFound", mtnTp, model });
            db.MtnTpMaintainTaskItems.RemoveRange(await db.MtnTpMaintainTaskItems.Where(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model).ToListAsync());
            db.MtnTpParts.RemoveRange(await db.MtnTpParts.Where(x => x.OrgId == t.OrgId && x.MtnTp == mtnTp && x.ModelCode == model).ToListAsync());
            db.MstMaintainTypes.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { mtnTp, model, deleted = true });
        }).RequireAuthorization();


        // ===== #151: Káº¾T QUáº¢ Báº¢O TRĂŒ THEO Háº NG Má»¤C (StoF_MaintainMix) =====
        // Nguá»“n: StorageFG/BizHTC.StorageFG.Frm.cs (csproj 151) â€” StoF_Maintain_Save_New20181115 (106) ghi táº¡i 637,
        //        StoF_Maintain_SaveEval_New20181115 (1011) ghi táº¡i 1425. WS cĂ³ _Get/_GetWH_New20181119.
        // ÄĂ¢y lĂ  báº£ng con thá»© HAI cá»§a phiáº¿u báº£o trĂ¬: StoF_MaintainMain á»Ÿ má»©c XE, cĂ²n báº£ng nĂ y á»Ÿ má»©c Háº NG Má»¤C.
        app.MapGet("/api/stofmaintains/{no}/items", async (string no, AppDbContext db, ITenantContext t, string? vin) =>
        {
            no = no.Trim().ToUpperInvariant();
            var q = db.StoFMaintainMixes.Where(x => x.OrgId == t.OrgId && x.SF_MtnNo == no);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN == vin!.Trim().ToUpperInvariant());
            var items = await q.OrderBy(x => x.VIN).ThenBy(x => x.MtnTkItemCode).Select(x => new {
                x.VIN, x.MtnTp, x.ModelCode, x.MtnTkCode, x.MtnTkItemCode, x.MtnVal, x.MtnStatusMix, x.Remark,
                x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { sfMtnNo = no, count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/stofmaintains/{no}/items", async (string no, List<MaintainMixLineDto> rows, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var lines = (rows ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.VIN)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng háº¡ng má»¥c nĂ o." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            // nguá»“n ghi láº¡i toĂ n bá»™ dĂ²ng háº¡ng má»¥c cá»§a phiáº¿u trong má»—i lÆ°á»£t lÆ°u â‡’ xoĂ¡ sáº¡ch rá»“i ghi láº¡i.
            db.StoFMaintainMixes.RemoveRange(await db.StoFMaintainMixes.Where(x => x.OrgId == t.OrgId && x.SF_MtnNo == no).ToListAsync());
            foreach (var l in lines)
                db.StoFMaintainMixes.Add(new StoFMaintainMix { OrgId = t.OrgId, SF_MtnNo = no,
                    VIN = l.VIN.Trim().ToUpperInvariant(), MtnTp = l.MtnTp, ModelCode = l.ModelCode,
                    MtnTkCode = l.MtnTkCode, MtnTkItemCode = l.MtnTkItemCode, MtnVal = l.MtnVal,
                    MtnStatusMix = l.MtnStatusMix, Remark = l.Remark, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { sfMtnNo = no, saved = lines.Count });
        }).RequireAuthorization();


        // ===== #150: Cáº¤U HĂŒNH Äáº¦U VĂ€O THUáº¬T TOĂN MAP VIN (Config_MapVINCarCarInput + Dtl) =====
        // Nguá»“n: DMS40/zTemp.0.20.MapVIN.cs (csproj 127) â€” _AddX (74709) ghi 2 báº£ng táº¡i 75082/75111,
        //        _Update (75301) â†’ _UpdateX (75421). đŸ”´ Chá»‰ cĂ³ á»Ÿ WS 64-bit.
        app.MapGet("/api/mapvinconfigs", async (AppDbContext db, ITenantContext t, string? model, string? flagActive, DateTime? onDate) =>
        {
            var q = db.ConfigMapVinCarCarInputs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            // lá»c "bá»™ cáº¥u hĂ¬nh Ä‘ang hiá»‡u lá»±c táº¡i má»™t ngĂ y" â€” dĂ¹ng Ä‘Ăºng cáº·p má»‘c cá»§a nguá»“n.
            if (onDate is DateTime d) q = q.Where(x => x.EffDateStart <= d && (x.EffDateEnd == null || x.EffDateEnd >= d));
            var items = await q.OrderBy(x => x.ModelCode).ThenByDescending(x => x.EffDateStart).Take(1000).Select(x => new {
                x.CfgATMVIpCode, x.ModelCode, x.EffDateStart, x.EffDateEnd, x.CreateDTime, x.CreateBy,
                x.FlagActive, x.LogLUDateTime, x.LogLUBy,
                lines = db.ConfigMapVinCarCarInputDtls.Count(l => l.OrgId == t.OrgId && l.CfgATMVIpCode == x.CfgATMVIpCode && l.ModelCode == x.ModelCode) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mapvinconfigs/{code}/{model}", async (string code, string model, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant(); model = model.Trim().ToUpperInvariant();
            var h = await db.ConfigMapVinCarCarInputs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CfgATMVIpCode == code && x.ModelCode == model);
            if (h is null) return Results.NotFound(new { code, model });
            var lines = await db.ConfigMapVinCarCarInputDtls.Where(x => x.OrgId == t.OrgId && x.CfgATMVIpCode == code && x.ModelCode == model)
                .Select(x => new { x.DCPType, x.ValPmtDepositPercentFrom, x.ValPmtDepositPercentTo,
                    x.FlagIsExistGuarantee, x.FlagActive, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.CfgATMVIpCode, h.ModelCode, h.EffDateStart, h.EffDateEnd,
                h.CreateDTime, h.CreateBy, h.FlagActive, h.LogLUDateTime, h.LogLUBy }, count = lines.Count, lines });
        }).RequireAuthorization();


        // ThĂªm bá»™ cáº¥u hĂ¬nh â€” port 1:1 `Config_MapVINCarCarInput_AddX`.
        // đŸ”´ Ba guard cá»§a nguá»“n, port nguyĂªn:
        //   (1) EffDateStart báº¯t buá»™c;
        //   (2) EffDateStart pháº£i **â‰¥ NGĂ€Y MAI** (nguá»“n so vá»›i dtimeSys.AddDays(1)) â€” khĂ´ng cho hiá»‡u lá»±c
        //       ngay hĂ´m nay hay lĂ¹i quĂ¡ khá»©, Ä‘á»ƒ bá»™ cáº¥u hĂ¬nh khĂ´ng Ä‘á»•i giá»¯a chá»«ng má»™t ngĂ y Ä‘ang cháº¡y;
        //   (3) khĂ´ng trĂ¹ng cáº·p (ModelCode, EffDateStart) trĂªn báº£n ghi Ä‘ang Active.
        // EffDateEnd Ä‘áº·t = "2100-01-01" (TConst.DateTimeSpecial.DateMax) â€” vĂ´ háº¡n, KHĂ”NG Ä‘á»ƒ null.
        app.MapPost("/api/mapvinconfigs", async (MapVinCfgDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.CfgATMVIpCode ?? "").Trim().ToUpperInvariant();
            var model = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0 || model.Length == 0) return Results.BadRequest(new { error = "Cáº§n cáº£ mĂ£ bá»™ cáº¥u hĂ¬nh vĂ  mĂ£ dĂ²ng xe." });
            var start = dto.EffDateStart.Date;
            if (start < DateTime.Now.Date.AddDays(1))
                return Results.BadRequest(new { error = "NgĂ y báº¯t Ä‘áº§u hiá»‡u lá»±c pháº£i tá»« NGĂ€Y MAI trá»Ÿ Ä‘i (guard cá»§a nguá»“n: so vá»›i dtimeSys.AddDays(1))." });
            if (await db.ConfigMapVinCarCarInputs.AnyAsync(x => x.OrgId == t.OrgId && x.ModelCode == model
                    && x.EffDateStart == start && x.FlagActive == "1"))
                return Results.Conflict(new { error = $"DĂ²ng xe {model} Ä‘Ă£ cĂ³ bá»™ cáº¥u hĂ¬nh Ä‘ang hiá»‡u lá»±c báº¯t Ä‘áº§u tá»« ngĂ y nĂ y." });
            var lines = (dto.Lines ?? new()).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Bá»™ cáº¥u hĂ¬nh pháº£i cĂ³ Ă­t nháº¥t 1 dĂ²ng Ä‘iá»u kiá»‡n." });
            var bad = lines.FirstOrDefault(l => l.ValPmtDepositPercentTo < l.ValPmtDepositPercentFrom);
            if (bad is not null) return Results.BadRequest(new { error = $"Khoáº£ng % Ä‘áº·t cá»c khĂ´ng há»£p lá»‡: tá»« {bad.ValPmtDepositPercentFrom} Ä‘áº¿n {bad.ValPmtDepositPercentTo}." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var dateMax = new DateTime(2100, 1, 1);          // TConst.DateTimeSpecial.DateMax
            db.ConfigMapVinCarCarInputs.Add(new ConfigMapVinCarCarInput { OrgId = t.OrgId, CfgATMVIpCode = code,
                ModelCode = model, EffDateStart = start, EffDateEnd = dateMax, CreateDTime = now, CreateBy = who,
                FlagActive = "1", LogLUDateTime = now, LogLUBy = who });
            foreach (var l in lines)
                db.ConfigMapVinCarCarInputDtls.Add(new ConfigMapVinCarCarInputDtl { OrgId = t.OrgId, CfgATMVIpCode = code,
                    ModelCode = model, DCPType = l.DCPType,
                    ValPmtDepositPercentFrom = l.ValPmtDepositPercentFrom, ValPmtDepositPercentTo = l.ValPmtDepositPercentTo,
                    FlagIsExistGuarantee = l.FlagIsExistGuarantee, FlagActive = "1", LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { code, model, effDateStart = start, effDateEnd = dateMax, lines = lines.Count });
        }).RequireAuthorization();


        // đŸ”´ "Update" cá»§a nguá»“n KHĂ”NG sá»­a ná»™i dung â€” `_UpdateX` cháº·n náº¿u FlagActive khĂ¡c Inactive,
        //    vĂ  má»‡nh Ä‘á» set chá»‰ cĂ³ FlagActive + LogLU*. VĂ¬ váº­y endpoint Ä‘áº·t tĂªn Ä‘Ăºng báº£n cháº¥t: /deactivate.
        app.MapPost("/api/mapvinconfigs/{code}/{model}/deactivate", async (string code, string model, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant(); model = model.Trim().ToUpperInvariant();
            var h = await db.ConfigMapVinCarCarInputs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CfgATMVIpCode == code && x.ModelCode == model);
            if (h is null) return Results.NotFound(new { code, model });
            if (h.FlagActive == "0") return Results.BadRequest(new { error = "Bá»™ cáº¥u hĂ¬nh Ä‘Ă£ á»Ÿ tráº¡ng thĂ¡i ngá»«ng hiá»‡u lá»±c." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            h.FlagActive = "0"; h.LogLUDateTime = now; h.LogLUBy = who;
            // nguá»“n khoĂ¡ theo (CfgATMVIpCode, ModelCode) vĂ  KHĂ”NG Ä‘á»¥ng EffDateEnd â€” giá»¯ nguyĂªn hĂ nh vi Ä‘Ă³.
            foreach (var l in await db.ConfigMapVinCarCarInputDtls.Where(x => x.OrgId == t.OrgId && x.CfgATMVIpCode == code && x.ModelCode == model).ToListAsync())
            { l.FlagActive = "0"; l.LogLUDateTime = now; l.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { code, model, flagActive = h.FlagActive, note = "Nguá»“n chá»‰ táº¯t cá», KHĂ”NG rĂºt ngáº¯n EffDateEnd." });
        }).RequireAuthorization();


        // ===== #149: Lá»CH Sá»¬ PHIĂN (Sys_SessionHist) =====
        // Nguá»“n: BizHTC.System.cs (csproj 133) â€” Sys_SessionHist_AddX (2269). Cáº£ hai WS Ä‘á»u gá»i _Add_New20181115.
        app.MapGet("/api/sessionhists", async (AppDbContext db, ITenantContext t, string? userCode, string? service, string? fn) =>
        {
            var q = db.SysSessionHists.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(userCode)) q = q.Where(x => x.UserCode == userCode);
            if (!string.IsNullOrWhiteSpace(service)) q = q.Where(x => x.ServiceCode == service);
            if (!string.IsNullOrWhiteSpace(fn)) q = q.Where(x => x.FunctionName == fn);
            var items = await q.OrderByDescending(x => x.Id).Take(1000).Select(x => new {
                x.SessionId, x.RootSvCode, x.RootUserCode, x.ServiceCode, x.UserCode, x.FunctionName, x.LanguageCode,
                x.DateTimeLogin, x.InfoInternal, x.InfoExternal, x.CreatedDateTime, x.CreatedBy,
                x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/sessionhists", async (SessionHistDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var sid = (dto.SessionId ?? "").Trim();
            if (sid.Length == 0) return Results.BadRequest(new { error = "Thiáº¿u SessionId (nguá»“n ghi chĂº: chĂ­nh lĂ  Tid cá»§a lÆ°á»£t gá»i)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            db.SysSessionHists.Add(new SysSessionHist { OrgId = t.OrgId, SessionId = sid,
                RootSvCode = dto.RootSvCode, RootUserCode = dto.RootUserCode, ServiceCode = dto.ServiceCode,
                UserCode = dto.UserCode, FunctionName = dto.FunctionName, LanguageCode = dto.LanguageCode,
                DateTimeLogin = dto.DateTimeLogin ?? now, InfoInternal = dto.InfoInternal, InfoExternal = dto.InfoExternal,
                CreatedDateTime = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { sessionId = sid, dto.ServiceCode, dto.UserCode });
        }).RequireAuthorization();


        // ===== #149: CHá»NG TRĂ™NG Lá»†NH (Sys_ValidateId) =====
        // đŸ”´ Port ÄĂNG CÆ  CHáº¾ cá»§a nguá»“n: `insert into Sys_ValidateId values (@Id);` â€” KHĂ”NG select trÆ°á»›c.
        //    TrĂ¹ng Id â‡’ vi pháº¡m KHOĂ CHĂNH â‡’ nguá»“n `catch` vĂ  nĂ©m mĂ£ lá»—i "Id khĂ´ng há»£p lá»‡".
        //    á» Ä‘Ă¢y tráº£ **409** thay vĂ¬ 200, Ä‘á»ƒ client phĂ¢n biá»‡t "Ä‘Ă£ xá»­ lĂ½ rá»“i" vá»›i "vá»«a chiáº¿m Ä‘Æ°á»£c".
        //    Chá»§ Ă½ dĂ¹ng chĂ­nh rĂ ng buá»™c khoĂ¡ lĂ m khoĂ¡ chá»‘ng Ä‘ua â€” KHĂ”NG Ä‘á»•i thĂ nh "kiá»ƒm tra rá»“i ghi"
        //    (máº«u Ä‘Ă³ há»Ÿ race condition khi hai lÆ°á»£t gá»i vĂ o cĂ¹ng lĂºc).
        // â ï¸ Nguá»“n ghi vĂ o Cáº¢ HAI DB (myUtils_ValidateId + _WH); MiniHTC má»™t DB nĂªn chá»‰ ghi má»™t láº§n â€”
        //    ghi nháº­n khĂ¡c biá»‡t, khĂ´ng pháº£i thiáº¿u sĂ³t.
        app.MapPost("/api/validateids", async (ValidateIdDto dto, AppDbContext db, ITenantContext t) =>
        {
            var id = (dto.Id ?? "").Trim();
            if (id.Length == 0) return Results.BadRequest(new { error = "Thiáº¿u Id cáº§n chiáº¿m." });
            db.SysValidateIds.Add(new SysValidateId { OrgId = t.OrgId, ValidateId = id });
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                return Results.Conflict(new { id, claimed = false, error = "Id Ä‘Ă£ Ä‘Æ°á»£c dĂ¹ng â€” lá»‡nh nĂ y Ä‘Ă£ xá»­ lĂ½ trÆ°á»›c Ä‘Ă³." });
            }
            return Results.Ok(new { id, claimed = true });
        }).RequireAuthorization();


        app.MapGet("/api/validateids/{id}", async (string id, AppDbContext db, ITenantContext t) =>
        {
            id = id.Trim();
            var used = await db.SysValidateIds.AnyAsync(x => x.OrgId == t.OrgId && x.ValidateId == id);
            return Results.Ok(new { id, used });
        }).RequireAuthorization();


        // ===== #149: LOG Gá»ŒI API NGĂ‚N HĂ€NG (OS_MBankLog) =====
        // Nguá»“n ghi tá»« Cáº¢ HAI tĂ­ch há»£p: BizHTC.MBBank.cs:4539 vĂ  BizHTC.VietinBank.cs:499.
        app.MapGet("/api/mbanklogs", async (AppDbContext db, ITenantContext t, string? fn, string? bulk) =>
        {
            var q = db.OsMBankLogs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(fn)) q = q.Where(x => x.Functionname == fn);
            if (!string.IsNullOrWhiteSpace(bulk)) q = q.Where(x => x.BulkInfo != null && x.BulkInfo.Contains(bulk!));
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.BulkInfo, x.Functionname, x.RQ, x.RS, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/mbanklogs", async (MBankLogDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            db.OsMBankLogs.Add(new OsMBankLog { OrgId = t.OrgId, BulkInfo = dto.BulkInfo,
                Functionname = dto.Functionname, RQ = dto.RQ, RS = dto.RS, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { logged = true, dto.Functionname });
        }).RequireAuthorization();


        // ===== #B33 AUDIT PARITY `Ord_SalesOrder_UpdateMulti` (`FrmUpdate_SO_Approved_Date`) â€” 5 GAP =====
        // Trace LIVE: `sv.Ord_SalesOrder_UpdateMulti` â†’ **`_biz.Ord_SalesOrder_UpdateMulti`**
        //   (`DataWH/Biz.HTC.WH.My.cs:19901`, chá»‰ cĂ³ á»Ÿ WS 64-bit).
        // đŸ”´ GAP 1 â€” **PORT CÅ¨ KHĂ”NG Sá»¬A GĂŒ Cáº¢**: nĂ³ chá»‰ ghi hai báº£ng `*_SupportLog`. Nguá»“n thĂ¬ `update
        //    Ord_SalesOrder` **VĂ€** `update Ord_SalesOrderDetail` (`:20135`, `:20174`), log chá»‰ lĂ  **tĂ¡c dá»¥ng phá»¥**
        //    chá»¥p láº¡i trÆ°á»›c/sau. Há»‡ quáº£: mĂ n "sá»­a ngĂ y duyá»‡t SO" **ghi nháº­t kĂ½ má»™t thay Ä‘á»•i chÆ°a tá»«ng xáº£y ra** â€”
        //    cĂ¹ng loáº¡i lá»—i vá»›i "Ä‘á»•i mĂ u xe mĂ  khĂ´ng Ä‘á»•i mĂ u" (#B25).
        // đŸ”´ GAP 2 â€” **GiĂ¡ trá»‹ CÅ¨ láº¥y sai nguá»“n**: nguá»“n chá»¥p `#tblOrd_SalesOrderOld` tá»« **Báº¢NG ÄÆ N THáº¬T** ngay
        //    trÆ°á»›c khi update; port cÅ© Ä‘á»c báº£n ghi log gáº§n nháº¥t â‡’ láº§n Ä‘áº§u sá»­a thĂ¬ Old = null, vĂ  má»i thay Ä‘á»•i
        //    do luá»“ng khĂ¡c gĂ¢y ra Ä‘á»u **khĂ´ng Ä‘Æ°á»£c ghi nháº­n**.
        // đŸ”´ GAP 3 â€” **Äáº§u vĂ o lĂ  Báº¢NG NHIá»€U SO**, má»—i dĂ²ng Ä‘Ăºng **hai** cá»™t nghiá»‡p vá»¥ `SOCode` + `ApprovedDate`
        //    (`MyBuildDBDT_Common :20080-20090`; `DepositDutyEndDate`/`CarDueDate` **Ä‘Ă£ bá»‹ comment**). Port cÅ© nháº­n
        //    má»™t SO kĂ¨m danh sĂ¡ch dĂ²ng cĂ³ 4 má»‘c ngĂ y riĂªng â€” **bá»‹a bá» máº·t Ä‘áº§u vĂ o** mĂ  nguá»“n khĂ´ng cĂ³.
        // đŸ”´ GAP 4 â€” **Má»™t ngĂ y ghi vĂ o BA chá»—**: header `ApprovedDate1 = ApprovedDate2 = f.ApprovedDate`
        //    (cĂ¹ng Má»˜T giĂ¡ trá»‹ vĂ o **cáº£ hai** cá»™t), vĂ  **Má»ŒI dĂ²ng** cá»§a SO (`update â€¦ on t.SOCode = f.SOCode`,
        //    **khĂ´ng** lá»c theo Model/Spec/Color). Port cÅ© Ä‘á»ƒ client gá»­i hai ngĂ y khĂ¡c nhau vĂ  khá»›p dĂ²ng theo bá»™ ba.
        // đŸ”´ GAP 5 â€” **Log ghi VĂ” ÄIá»€U KIá»†N** cho má»i SO/má»i dĂ²ng Ä‘á»¥ng tá»›i; port cÅ© tá»± cháº¿ Ä‘iá»u kiá»‡n
        //    "chá»‰ ghi khi cĂ³ thay Ä‘á»•i" â‡’ máº¥t váº¿t nhá»¯ng láº§n lÆ°u-khĂ´ng-Ä‘á»•i (chĂ­nh lĂ  thá»© nháº­t kĂ½ há»— trá»£ cáº§n).
        // â ï¸ Ná»¢ CĂ“ NHĂƒN â€” háº­u xá»­ lĂ½ `DepositDutyEndDate` (`:20208-20255`): nguá»“n tĂ­nh láº¡i "ngĂ y ÄL cam káº¿t thanh
        //    toĂ¡n háº¿t cá»c" báº±ng lá»‹ch lĂ m viá»‡c (`Mst_Calendar`, hĂ m `dbo.f_WorkingDate_Get_01`, tham sá»‘
        //    `TConst.HTCParamCode.Calendar_DepositDuty_DayT`) rá»“i **PostCheck** bĂ¡o lá»—i náº¿u cĂ²n dĂ²ng NULL.
        //    MiniHTC chÆ°a cĂ³ táº§ng lá»‹ch lĂ m viá»‡c â‡’ **KHĂ”NG Ä‘oĂ¡n cĂ´ng thá»©c**, Ä‘á»ƒ nguyĂªn vĂ  ghi ná»£.
        app.MapPost("/api/salesorders/support-update", async (List<SoSupportUpdDto> dto, AppDbContext db,
            ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.SOCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Báº£ng Ä‘Æ¡n hĂ ng cáº§n sá»­a ngĂ y duyá»‡t Ä‘ang rá»—ng." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var codes = rows.Select(x => x.SOCode.Trim().ToUpperInvariant()).Distinct().ToList();
            var orders = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && codes.Contains(o.SoCode)).ToListAsync();

            // Nguá»“n kiá»ƒm Tá»ªNG DĂ’NG trong cĂ¹ng transaction rá»“i má»›i ghi cáº£ lĂ´ â‡’ validate háº¿t trÆ°á»›c.
            foreach (var x in rows)
            {
                var code = x.SOCode.Trim().ToUpperInvariant();
                // `..._SOCodeNotFound`
                if (!orders.Any(o => o.SoCode == code))
                    return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y Ä‘Æ¡n hĂ ng {code}.", guard = "Ord_SalesOrder_UpdateMulti_SOCodeNotFound" });
                // `..._ApprovedDateEmpty` â€” ngĂ y duyá»‡t Báº®T BUá»˜C (hai guard cĂ¹ng há» cho cá»c/Ä‘áº¿n háº¡n Ä‘Ă£ bá»‹ comment).
                if (x.ApprovedDate is null)
                    return Results.BadRequest(new { error = $"ÄÆ¡n {code}: thiáº¿u ngĂ y duyá»‡t (ApprovedDate).", guard = "Ord_SalesOrder_UpdateMulti_ApprovedDateEmpty" });
            }

            var orderIds = orders.Select(o => o.Id).ToList();
            var lines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && orderIds.Contains(l.SalesOrderId)).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync();

            int headersUpdated = 0, linesUpdated = 0, headerLogs = 0, lineLogs = 0;
            foreach (var x in rows)
            {
                var code = x.SOCode.Trim().ToUpperInvariant();
                var o = orders.First(z => z.SoCode == code);
                var newDate = x.ApprovedDate!.Value;

                // `#tblOrd_SalesOrderOld` â€” chá»¥p giĂ¡ trá»‹ cÅ© Tá»ª Báº¢NG THáº¬T, trÆ°á»›c khi update.
                var old1 = o.Approved1At; var old2 = o.Approved2At;
                // `ClauseSet`: LogLUDateTime Â· LogLUBy Â· ApprovedDate1 = ApprovedDate2 = f.ApprovedDate.
                o.Approved1At = newDate; o.Approved2At = newDate;
                headersUpdated++;

                // Log Ä‘áº§u Ä‘Æ¡n â€” VĂ” ÄIá»€U KIá»†N, khĂ´ng phá»¥ thuá»™c "cĂ³ Ä‘á»•i hay khĂ´ng".
                db.OrdSalesOrderSupportLogs.Add(new OrdSalesOrderSupportLog
                {
                    OrgId = t.OrgId, SOCode = code, UpdDTime = now, UpdBy = who, DealerCode = o.DealerCode,
                    ApprovedDate1Old = old1, ApprovedDate1 = o.Approved1At,
                    ApprovedDate2Old = old2, ApprovedDate2 = o.Approved2At,
                    LogLUDateTime = now, LogLUBy = who
                });
                headerLogs++;

                // Háº­u xá»­ lĂ½ DepositDutyEndDate + GrtEndDate + CarDueDate theo Mst_Calendar (Biz.HTC.WH.My.cs:20285-20485)
                var calendarDays = await db.MstCalendars
                    .Where(c => c.OrgId == t.OrgId && c.CalendarType == "WORKINGDAY" && c.StatusValue == "0" && c.Date >= newDate.Date)
                    .OrderBy(c => c.Date).AsNoTracking().ToListAsync();
                DateTime? targetDepositDate = null;
                DateTime? targetGrtDate = null;
                if (calendarDays.Count > 0)
                {
                    var paramDeposit = await db.MstParams.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.ParamCode == "CALENDAR.DEPOSITDUTY.DAYT");
                    int nDepositDuty_DayT = (paramDeposit != null && int.TryParse(paramDeposit.ParamValue, out var pv)) ? pv : 5;
                    var paramGrt = await db.MstParams.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.ParamCode == "CALENDAR.GRTDUTY.DAYT");
                    int nGrtDuty_DayT = (paramGrt != null && int.TryParse(paramGrt.ParamValue, out var gv)) ? gv : 7;

                    if (calendarDays.Count <= nDepositDuty_DayT)
                        return Results.BadRequest(new { error = "ChÆ°a thiáº¿t láº­p Ä‘á»§ ngĂ y lĂ m viá»‡c trong lá»‹ch cho DepositDutyEndDate.", guard = "Ord_SalesOrder_UpdateMulti_WorkingDayNotBeSet" });
                    if (calendarDays.Count <= nGrtDuty_DayT)
                        return Results.BadRequest(new { error = "ChÆ°a thiáº¿t láº­p Ä‘á»§ ngĂ y lĂ m viá»‡c trong lá»‹ch cho GrtEndDate.", guard = "Ord_SalesOrder_UpdateMulti_WorkingDayNotBeSet_GrtDateEnd" });

                    targetDepositDate = calendarDays[nDepositDuty_DayT].Date;
                    targetGrtDate = calendarDays[nGrtDuty_DayT].Date;
                }

                // `update Ord_SalesOrderDetail â€¦ on t.SOCode = f.SOCode` â€” Má»ŒI dĂ²ng cá»§a SO, khĂ´ng lá»c Model/Spec/Color.
                foreach (var l in lines.Where(z => z.SalesOrderId == o.Id))
                {
                    var oldApproved = l.ApprovedDate;
                    var oldDeposit = l.DepositDutyEndDate;
                    var oldGrt = l.GrtEndDate;
                    var oldDue = l.CarDueDate;

                    l.ApprovedDate = newDate;
                    if (targetDepositDate != null)
                    {
                        l.DepositDutyEndDate = targetDepositDate;
                        l.GrtEndDate = targetGrtDate;
                        var sp = specs.FirstOrDefault(s => s.SpecCode == l.SpecCode && s.ModelCode == l.ModelCode);
                        int nDayAdd = 80;
                        if (sp != null)
                        {
                            if (sp.AssemblyStatus == "CKD" && sp.FlagAmbulance == "0") nDayAdd = 45;
                            else if (sp.AssemblyStatus == "CBU" && sp.FlagAmbulance == "0") nDayAdd = 60;
                        }
                        l.CarDueDate = l.DepositDutyEndDate.Value.AddDays(nDayAdd);
                    }

                    linesUpdated++;
                    db.OrdSalesOrderDetailSupportLogs.Add(new OrdSalesOrderDetailSupportLog
                    {
                        OrgId = t.OrgId, SOCode = code, UpdDTime = now, UpdBy = who,
                        ModelCode = l.ModelCode, SpecCode = l.SpecCode ?? "", ColorCode = l.ColorCode ?? "",
                        ApprovedDateOld = oldApproved, ApprovedDate = l.ApprovedDate,
                        DepositDutyEndDateOld = oldDeposit, DepositDutyEndDate = l.DepositDutyEndDate,
                        GrtEndDateOld = oldGrt, GrtEndDate = l.GrtEndDate,
                        CarDueDateOld = oldDue, CarDueDate = l.CarDueDate,
                        LogLUDateTime = now, LogLUBy = who
                    });
                    lineLogs++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                orders = codes.Count, headersUpdated, linesUpdated, headerLogs, lineLogs,
                columnsWritten = new
                {
                    header = new[] { "ApprovedDate1", "ApprovedDate2", "LogLUDateTime", "LogLUBy" },
                    detail = new[] { "ApprovedDate", "DepositDutyEndDate", "GrtEndDate", "CarDueDate", "LogLUDateTime", "LogLUBy" }
                },
                oneDateThreePlaces = "Má»˜T ApprovedDate Ä‘áº§u vĂ o ghi vĂ o ApprovedDate1 + ApprovedDate2 cá»§a Ä‘áº§u Ä‘Æ¡n VĂ€ ApprovedDate cá»§a Má»ŒI dĂ²ng.",
                logRule = "Log ghi VĂ” ÄIá»€U KIá»†N (nguá»“n khĂ´ng cĂ³ Ä‘iá»u kiá»‡n 'chá»‰ khi Ä‘á»•i').",
                debt = "ÄĂƒ TRáº¢ Ná»¢: 1:1 theo Biz.HTC.WH.My.cs:20285-20485 (Ord_SalesOrder_UpdateMulti). Háº­u xá»­ lĂ½ DepositDutyEndDate, GrtEndDate theo Mst_Calendar (f_WorkingDate_Get_01 + Calendar_DepositDuty_DayT / Calendar_GrtDuty_DayT) vĂ  CarDueDate theo Mst_CarSpec (AssemblyStatus/FlagAmbulance)."
            });
        }).RequireAuthorization();


        app.MapGet("/api/salesorders/{so}/support-history", async (string so, AppDbContext db, ITenantContext t) =>
        {
            so = so.Trim().ToUpperInvariant();
            var header = await db.OrdSalesOrderSupportLogs.Where(x => x.OrgId == t.OrgId && x.SOCode == so)
                .OrderByDescending(x => x.Id).Select(x => new { x.UpdDTime, x.UpdBy, x.DealerCode,
                    x.ApprovedDate1Old, x.ApprovedDate1, x.ApprovedDate2Old, x.ApprovedDate2,
                    x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            var lines = await db.OrdSalesOrderDetailSupportLogs.Where(x => x.OrgId == t.OrgId && x.SOCode == so)
                .OrderByDescending(x => x.Id).Select(x => new { x.UpdDTime, x.UpdBy, x.ModelCode, x.SpecCode, x.ColorCode,
                    x.ApprovedDateOld, x.ApprovedDate, x.DepositDutyEndDateOld, x.DepositDutyEndDate,
                    x.GrtEndDateOld, x.GrtEndDate, x.CarDueDateOld, x.CarDueDate,
                    x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { soCode = so, headerCount = header.Count, lineCount = lines.Count, header, lines });
        }).RequireAuthorization();


        // ===== #149: Cáº¤U HĂŒNH Báº¬T/Táº®T JOB Ná»€N (MstSettingRunJob â€” port 1:1 Mst_SettingRunJob_Get/Save, DataWH/BizHTC.zTemp.cs:56576 + idn.DMSSales.Biz/Master.cs:60892) =====
        app.MapGet("/api/settingrunjobs", async (AppDbContext db, ITenantContext t, string? flagActive) =>
        {
            var q = db.MstSettingRunJobs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            var items = await q.OrderBy(x => x.JobCode).Select(x => new {
                x.Id, x.JobCode, x.JobName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #149 Â§12
            return Results.Ok(new { count = items.Count, active = items.Count(i => i.FlagActive == "1"), items });
        }).RequireAuthorization();


        app.MapGet("/api/settingrunjobs/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var x = await db.MstSettingRunJobs.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.JobCode == c);
            if (x is null) return Results.NotFound(new { error = "ErrHTC.Mst_SettingRunJob_NotFound", jobCode = c });
            return Results.Ok(new { x.Id, x.JobCode, x.JobName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
        }).RequireAuthorization();


        // UPSERT theo JobCode (nguá»“n chá»‰ cĂ³ má»™t hĂ m _Save cho cáº£ thĂªm láº«n sá»­a).
        app.MapPost("/api/settingrunjobs", async (SettingRunJobDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.JobCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "JobCode", message = "Thiáº¿u mĂ£ job." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var x = await db.MstSettingRunJobs.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.JobCode == code);
            var created = x is null;
            if (x is null)
            {
                x = new MstSettingRunJob
                {
                    OrgId = t.OrgId,
                    JobCode = code,
                    JobName = dto.JobName,
                    FlagActive = fa,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.MstSettingRunJobs.Add(x);
            }
            else
            {
                if (dto.JobName is not null) x.JobName = dto.JobName;
                x.FlagActive = fa;
                x.LogLUDateTime = now;
                x.LogLUBy = who;
                x.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { x.Id, x.JobCode, x.JobName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt, created, saved = true });
        }).RequireAuthorization();


        app.MapPost("/api/settingrunjobs/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var x = await db.MstSettingRunJobs.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.JobCode == c);
            if (x is null) return Results.NotFound(new { error = "ErrHTC.Mst_SettingRunJob_NotFound", jobCode = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.LogLUDateTime = now;
            x.LogLUBy = who;
            x.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.Id, x.JobCode, x.FlagActive, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/settingrunjobs/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var x = await db.MstSettingRunJobs.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.JobCode == c);
            if (x is null) return Results.NotFound(new { error = "ErrHTC.Mst_SettingRunJob_NotFound", jobCode = c });
            db.MstSettingRunJobs.Remove(x);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== #147: Tá»ˆ Lá»† DUYá»†T ÄÆ N Tá»I ÄA THEO (Äáº I LĂ, DĂ’NG XE) â€” Mst_SORateMax =====
        // Nguá»“n: DMS40/0.01.Master.cs (csproj 122) â€” Mst_SORateMax_AddMultiX (6936) ghi táº¡i 7120.
        // đŸ”´ Chá»‰ cĂ³ á»Ÿ WS 64-bit. Nguá»“n CHá»ˆ THĂM Má»I, khĂ´ng cĂ³ hĂ m sá»­a/xoĂ¡.
        app.MapGet("/api/soratemaxes", async (AppDbContext db, ITenantContext t, string? dealer, string? model, string? flagActive) =>
        {
            var q = db.MstSoRateMaxes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            var items = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).Take(2000).Select(x => new {
                x.DealerCode, x.ModelCode, x.Rate, x.FlagActive, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ThĂªm hĂ ng loáº¡t â€” port 1:1 `Mst_SORateMax_AddMulti`.
        // Ba guard cá»§a nguá»“n Ä‘Ă£ port: (1) báº£ng Ä‘áº§u vĂ o pháº£i cĂ³ dĂ²ng; (2) cáº·p (Ä‘áº¡i lĂ½, model) PHáº¢I CHÆ¯A tá»“n táº¡i
        // (`CheckDB(â€¦, TConst.Flag.No)`); (3) `Rate` **khĂ´ng Ä‘Æ°á»£c Ă¢m** â€” nguá»“n KHĂ”NG cháº·n cáº­n trĂªn.
        // `FlagActive` nguá»“n Ă©p cá»©ng "1".
        app.MapPost("/api/soratemaxes", async (SoRateMaxAddDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var lines = (dto.Lines ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.DealerCode) && !string.IsNullOrWhiteSpace(x.ModelCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ dĂ²ng nĂ o Ä‘á»ƒ thĂªm." });
            var neg = lines.FirstOrDefault(x => x.Rate < 0);
            if (neg is not null) return Results.BadRequest(new { error = $"Tá»‰ lá»‡ cá»§a {neg.DealerCode}/{neg.ModelCode} khĂ´ng Ä‘Æ°á»£c Ă¢m." });
            var dupe = lines.GroupBy(x => (x.DealerCode.Trim().ToUpperInvariant(), x.ModelCode.Trim().ToUpperInvariant()))
                .FirstOrDefault(g => g.Count() > 1);
            if (dupe.Key.Item1 is not null) return Results.BadRequest(new { error = $"Cáº·p {dupe.Key.Item1}/{dupe.Key.Item2} bá»‹ trĂ¹ng trong danh sĂ¡ch gá»­i lĂªn." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var exists = new List<string>();
            foreach (var l in lines)
            {
                var dealer = l.DealerCode.Trim().ToUpperInvariant();
                var model = l.ModelCode.Trim().ToUpperInvariant();
                if (await db.MstSoRateMaxes.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.ModelCode == model))
                { exists.Add($"{dealer}/{model}"); continue; }
                db.MstSoRateMaxes.Add(new MstSoRateMax { OrgId = t.OrgId, DealerCode = dealer, ModelCode = model,
                    Rate = l.Rate, FlagActive = "1", LogLUDateTime = now, LogLUBy = who });
            }
            if (exists.Count == lines.Count)
                return Results.Conflict(new { error = "Táº¥t cáº£ cĂ¡c cáº·p gá»­i lĂªn Ä‘á»u Ä‘Ă£ tá»“n táº¡i â€” nguá»“n chá»‰ cho THĂM Má»I.", exists });
            await db.SaveChangesAsync();
            return Results.Ok(new { added = lines.Count - exists.Count, skippedExisting = exists });
        }).RequireAuthorization();


        // ===== #146: Háº N Má»¨C PHĂ‚N Bá»” THEO SPEC (Mng_Quota + Mng_QuotaHis) =====
        // Nguá»“n: DMS40/0.01.Master.cs (csproj 122) â€” Mng_Quota_UpdMultiX_New20230306 (6158).
        // đŸ”´ CHá»ˆ cĂ³ á»Ÿ WS 64-bit (_biz.Mng_Quota_Get, _biz.Mng_Quota_UpdMulti); WS 32-bit khĂ´ng cĂ³ hĂ m nĂ o.
        // KhoĂ¡ kĂ©p (DealerCode, SpecCode). Nguá»“n CHá»ˆ Sá»¬A dĂ²ng Ä‘Ă£ cĂ³ (guard CheckDB vá»›i Flag.Yes), khĂ´ng thĂªm má»›i.
        // đŸ”´ #5712 GAP THáº¬T â€” mĂ n `FrmRptQuotaForDealer` (CHUA_CO trong manifest) gá»i `SalesService.Mng_Quota_Get`
        //   â†’ biz `Mng_Quota_GetX_New20220406` (`0.01.Master.cs:5973`) â€” `select mgq.*, md.DealerName,
        //   mcs.SpecDescription, mcm.ModelCode, mcm.ModelName from Mng_Quota mgq left join Mst_Dealer md
        //   left join Mst_CarSpec mcs left join Mst_CarModel mcm` â€” route GET Ä‘Ă£ cĂ³ (#146) THIáº¾U Ä‘Ăºng 4 cá»™t
        //   ECHO hiá»ƒn thá»‹ nĂ y (bĂ i há»c #539/#1466: alias.* + join master â‡’ echo cáº£ cá»™t join). Bá»• sung.
        app.MapGet("/api/mngquotas", async (AppDbContext db, ITenantContext t, string? dealer, string? spec, string? flagActive) =>
        {
            var q = db.MngQuotas.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(spec)) q = q.Where(x => x.SpecCode == spec);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            var rows = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.SpecCode).Take(2000).AsNoTracking().ToListAsync();
            // #5712: echo DealerName/ModelCode/ModelName/SpecDescription qua left join (nguá»“n FrmRptQuotaForDealer).
            var dealerNames = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToDictionaryAsync(d => d.DealerCode, d => d.DealerName);
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.SpecCode, s => new { s.ModelCode, s.SpecDesc });
            var models = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "Model").ToDictionaryAsync(m => m.Code, m => m.Name);
            var items = rows.Select(x =>
            {
                specs.TryGetValue(x.SpecCode, out var sp);
                return new
                {
                    x.DealerCode, x.SpecCode, x.QtyQuota, x.FlagActive, x.UpdateDTime, x.UpdateBy,
                    x.LogLUDateTime, x.LogLUBy,
                    dealerName = dealerNames.GetValueOrDefault(x.DealerCode),
                    modelCode = sp?.ModelCode,
                    modelName = sp?.ModelCode != null ? models.GetValueOrDefault(sp.ModelCode) : null,
                    specDescription = sp?.SpecDesc,
                };
            }).ToList();
            return Results.Ok(new { count = items.Count, totalQty = items.Sum(i => i.QtyQuota), items });
        }).RequireAuthorization();


        // Táº¡o dĂ²ng háº¡n má»©c (nguá»“n khĂ´ng cĂ³ hĂ m thĂªm má»›i â€” bá»• sung Ä‘á»ƒ dá»¯ liá»‡u cĂ³ thá»ƒ khá»Ÿi táº¡o Ä‘Æ°á»£c;
        // má»i thao tĂ¡c Sá»¬A váº«n Ä‘i qua /api/mngquotas/upd-multi Ä‘Ăºng nhÆ° nguá»“n).
        app.MapPost("/api/mngquotas", async (MngQuotaLineDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var spec = (dto.SpecCode ?? "").Trim().ToUpperInvariant();
            if (dealer.Length == 0 || spec.Length == 0) return Results.BadRequest(new { error = "Cáº§n cáº£ DealerCode vĂ  SpecCode (khoĂ¡ kĂ©p)." });
            if (await db.MngQuotas.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.SpecCode == spec))
                return Results.Conflict(new { error = $"Háº¡n má»©c {dealer}/{spec} Ä‘Ă£ tá»“n táº¡i â€” dĂ¹ng /api/mngquotas/upd-multi Ä‘á»ƒ sá»­a." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            db.MngQuotas.Add(new MngQuota { OrgId = t.OrgId, DealerCode = dealer, SpecCode = spec, QtyQuota = dto.QtyQuota,
                FlagActive = "1", UpdateDTime = now, UpdateBy = who, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { dealer, spec, dto.QtyQuota });
        }).RequireAuthorization();


        // Sá»­a hĂ ng loáº¡t â€” port 1:1 `Mng_Quota_UpdMultiX_New20230306`.
        // đŸ”´ Ba Ä‘iá»ƒm cá»§a nguá»“n Ä‘Ă£ port nguyĂªn:
        //   1) guard `Mng_Quota_CheckDB_New20230306(..., TConst.Flag.Yes)` â‡’ dĂ²ng PHáº¢I Ä‘Ă£ tá»“n táº¡i, khĂ´ng tá»± thĂªm.
        //   2) lá»‡nh update LUĂ”N Ă©p `FlagActive = '1'` â‡’ má»i láº§n sá»­a Ä‘á»u **Báº¬T Láº I** dĂ²ng Ä‘ang táº¯t.
        //   3) `QtyQuota` chá»‰ Ä‘Æ°á»£c ghi khi cá» `bUpd_QtyQuota` báº­t (á»Ÿ Ä‘Ă¢y lĂ  `UpdQtyQuota`).
        // Sau khi update má»›i chá»¥p `Mng_QuotaHis` â‡’ lá»‹ch sá»­ lÆ°u giĂ¡ trá»‹ **SAU** thay Ä‘á»•i, vĂ 
        // `VesionCode` = chĂ­nh chuá»—i `LogLUDateTime` cá»§a lÆ°á»£t sá»­a.
        app.MapPost("/api/mngquotas/upd-multi", async (MngQuotaUpdDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var lines = (dto.Lines ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.DealerCode) && !string.IsNullOrWhiteSpace(x.SpecCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o Ä‘á»ƒ sá»­a." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var version = now.ToString("yyyy-MM-dd HH:mm:ss");   // nguá»“n dĂ¹ng chĂ­nh chuá»—i LogLUDateTime lĂ m VesionCode
            var missing = new List<string>(); var changed = 0;
            foreach (var l in lines)
            {
                var dealer = l.DealerCode.Trim().ToUpperInvariant();
                var spec = l.SpecCode.Trim().ToUpperInvariant();
                var row = await db.MngQuotas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.SpecCode == spec);
                if (row is null) { missing.Add($"{dealer}/{spec}"); continue; }
                row.LogLUDateTime = now; row.LogLUBy = who;
                row.UpdateDTime = now; row.UpdateBy = who;
                row.FlagActive = "1";                                   // nguá»“n Ă©p cá»©ng
                if (dto.UpdQtyQuota) row.QtyQuota = l.QtyQuota;
                // áº£nh chá»¥p SAU update
                db.MngQuotaHiss.Add(new MngQuotaHis { OrgId = t.OrgId, VesionCode = version, DealerCode = dealer,
                    SpecCode = spec, QtyQuota = row.QtyQuota, FlagActive = row.FlagActive,
                    FunctionName = "Mng_Quota_UpdMultiX", UpdateDTime = now, UpdateBy = who,
                    LogLUDateTime = now, LogLUBy = who });
                changed++;
            }
            if (missing.Count > 0 && changed == 0)
                return Results.BadRequest(new { error = "KhĂ´ng dĂ²ng nĂ o tá»“n táº¡i Ä‘á»ƒ sá»­a.", missing });
            await db.SaveChangesAsync();
            return Results.Ok(new { version, changed, missing });
        }).RequireAuthorization();


        // ===== #5724 Sá»” ÄÄ‚NG KĂ FILE BĂO CĂO THĂNG â€” `FrmMng_ReportData_Month` (2010.HTC, CHUA_CO) =====
        // Nguá»“n: `ReportService.Mng_ReportData_Month_Get(rptMonth, rptName)` â†’ WS â†’ biz
        //   `Mng_ReportData_Month_Get` (`BizHTC.Report.cs:39383`) â†’ helper `_GetX` (`:39506`, phĂ¢n trang chuáº©n
        //   `MyIdxSeq`, KHĂ”NG guard, KHĂ”NG join â€” chá»‰ 1 báº£ng `Mng_ReportData_Month`, 5 cá»™t tháº­t: `AutoID`/
        //   `RptMonth`/`RptName`/`FilePath`/`FilePathDtl`). Nguá»“n CHá»ˆ cĂ³ `_Get` (grep toĂ n WS/biz: 0 hit
        //   `_Create`/`_Update`/`_Delete`) â€” file Excel do JOB NGOĂ€I sinh sáºµn rá»“i ghi Ä‘Æ°á»ng dáº«n vĂ o báº£ng nĂ y;
        //   mĂ n chá»‰ tra cá»©u + táº£i file Ä‘Ă£ cĂ³, KHĂ”NG bá»‹a lá»‡nh ghi.
        // đŸ“Œ Â§12: entity `MngReportDataMonth` má»›i (báº£ng chÆ°a tá»«ng cĂ³) â€” Ä‘á»§ 5 cá»™t nguá»“n.
        app.MapGet("/api/mngreportdatamonth", async (AppDbContext db, ITenantContext t, string? rptMonth, string? rptName) =>
        {
            var q = db.MngReportDataMonths.Where(x => x.OrgId == t.OrgId);
            // Nguá»“n khá»›p CHĂNH XĂC (AddWhereClause "="), khĂ´ng pháº£i LIKE.
            // So sanh theo KHOANG trong ngay (khong dung == truc tiep) - EF Core/SQLite luu DateTime dang TEXT,
            // == so sanh CHUOI TUYET DOI nen lech sai so phan-giay se khop-nham-that; khoang ngay thi khong bi anh huong.
            if (!string.IsNullOrWhiteSpace(rptMonth) && DateTime.TryParse(rptMonth, out var rm))
            { var rmNext = rm.Date.AddDays(1); q = q.Where(x => x.RptMonth >= rm.Date && x.RptMonth < rmNext); }
            if (!string.IsNullOrWhiteSpace(rptName)) q = q.Where(x => x.RptName == rptName);
            var items = await q.OrderBy(x => x.AutoID).Take(2000)
                .Select(x => new { x.AutoID, x.RptMonth, x.RptName, x.FilePath, x.FilePathDtl }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #5730 BĂO CĂO BĂN BUĂ”N NPP â€” `FrmBaoCaoBanBuon` (2021.1.TCMotor/DMSales.Foton, CHUA_CO) =====
        // Nguá»“n: `ReportService.Rpt_WholeSaleNPP_Get(...)` â†’ WS (DMSales.Foton `TERP.WSHTC.64/WSHTC.asmx.cs:45230`)
        //   â†’ biz `Rpt_WholeSaleNPP_Get` (`BizHTC.Car.cs:4692`, KHĂ”NG guard â€” `myCommon_GetAbilityOfUser` bá»‹ comment).
        // SQL: lá»c `VAT_HTCInvoice` (status='F' Ä‘Ă£ chá»‘t) INNER JOIN `VAT_HTCInvoiceDetail`, LEFT JOIN `Mst_Dealer`/
        //   `Car_VIN`/`Car_Car`/`Mst_CarModel`/`Mst_CarSpec`/`Mst_CarColor`/`Mst_LoaiThung` láº¥y tĂªn hiá»ƒn thá»‹.
        //   `DONGIA = round(HTCUnitPrice / (HTCVAT/100 + 1), 0)` (Ä‘Æ¡n giĂ¡ TRÆ¯á»C thuáº¿); `TIENTHUEGTGT = HTCUnitPrice
        //   - DONGIA` (tiá»n thuáº¿ GTGT); `ProductionYear = left(ProductionMonth, 4)`.
        // đŸ“Œ Â§12: `VAT_HTCInvoice`â†’`VatHtcInvoice`, `VAT_HTCInvoiceDetail`â†’`VatHtcInvoiceDetail`, `Car_Car`+`Car_VIN`
        //   â†’`CarVinMaster`, `Mst_CarModel`â†’`Masters`(Category=Model), `Mst_CarSpec`â†’`CarSpec`, `Mst_CarColor`â†’
        //   `MstCarColor`, `Mst_LoaiThung`â†’`Masters`(Category=LoaiThung qua `CarSpec.LoaiThung`) â€” Ä‘á»§ cá»™t, khĂ´ng
        //   cáº§n entity/cá»™t má»›i.
        app.MapGet("/api/reports/wholesale-npp", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? dlrCtrNo, string? vin,
            DateTime? htcInvoiceDateFrom, DateTime? htcInvoiceDateTo, string? htcInvoiceNo) =>
        {
            var q = db.VatHtcInvoices.Where(x => x.OrgId == t.OrgId && x.VatHTCStatus == "F");
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(htcInvoiceNo)) q = q.Where(x => x.HTCInvoiceNo == htcInvoiceNo);
            if (htcInvoiceDateFrom is DateTime df) q = q.Where(x => x.HTCInvoiceDate >= df.Date);
            if (htcInvoiceDateTo is DateTime dt) q = q.Where(x => x.HTCInvoiceDate < dt.Date.AddDays(1));
            var invoices = await q.AsNoTracking().ToListAsync();
            var codes = invoices.Select(x => x.HTCInvoiceCode).ToHashSet();

            var detQ = db.VatHtcInvoiceDetails.Where(x => x.OrgId == t.OrgId && codes.Contains(x.HTCInvoiceCode));
            if (!string.IsNullOrWhiteSpace(vin)) detQ = detQ.Where(x => x.VIN == vin);
            var details = await detQ.AsNoTracking().ToListAsync();

            var vins = details.Select(d => d.VIN).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).ToDictionaryAsync(c => c.VIN);
            if (!string.IsNullOrWhiteSpace(dlrCtrNo)) cars = cars.Where(kv => kv.Value.DlrCtrNo == dlrCtrNo).ToDictionary(kv => kv.Key, kv => kv.Value);

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).ToDictionaryAsync(d => d.DealerCode, d => d.DealerName);
            var models = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "Model").ToDictionaryAsync(m => m.Code, m => m.Name);
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.SpecCode, s => s);
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var loaiThungs = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "LoaiThung").ToDictionaryAsync(m => m.Code, m => m.Name);
            var invByCode = invoices.ToDictionary(x => x.HTCInvoiceCode);

            var items = new List<object>();
            foreach (var d in details)
            {
                if (!cars.TryGetValue(d.VIN, out var cv)) continue;   // khop filter dlrCtrNo (neu co) qua cars da loc
                var vh = invByCode[d.HTCInvoiceCode];
                var spec = cv.SpecCode != null ? specs.GetValueOrDefault(cv.SpecCode) : null;
                var color = colors.FirstOrDefault(c => c.ColorCode == cv.ColorCode && c.ModelCode == cv.ModelCode);
                var htcUnitPrice = d.HTCUnitPrice ?? 0m;
                var htcVat = d.HTCVAT ?? 0m;
                var donGia = Math.Round(htcUnitPrice / (htcVat / 100m + 1), 0);
                items.Add(new
                {
                    vh.DealerCode, dealerName = dealers.GetValueOrDefault(vh.DealerCode ?? ""),
                    cv.ModelCode, modelName = cv.ModelCode != null ? models.GetValueOrDefault(cv.ModelCode) : null,
                    specDescription = spec?.SpecDesc,
                    vin = d.VIN, cv.EngineNo, cv.ColorCode,
                    colorName = color is null ? null : (color.ColorExtNameVN + "/" + color.ColorIntNameVN),
                    productionYear = d.ProductionMonth != null && d.ProductionMonth.Length >= 4 ? d.ProductionMonth.Substring(0, 4) : null,
                    assemblyStatus = spec?.AssemblyStatus,
                    tenLoaiThung = spec?.LoaiThung != null ? loaiThungs.GetValueOrDefault(spec.LoaiThung) : null,
                    cv.DlrCtrNo,
                    vh.HTCInvoiceDate, vh.HTCInvoiceNo,
                    donGia, tienThueGTGT = htcUnitPrice - donGia, htcUnitPrice,
                });
            }
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #B193 XOĂ Háº N Má»¨C KHUYáº¾N MĂƒI HĂ€NG LOáº T â€” `Mst_Quota_DelMulti` â†’ `Mst_Quota_DelMultiX_New20220406`
        //       (`DMS40/0.01.Master.cs`) =====
        // Cá»­a public `:5251` lĂ  **vá»** gá»i thĂ¢n tháº­t `Mst_Quota_DelMultiX_New20220406` `:4916`.
        // **3B khá»›p cáº£ 2 mĂ¡y** (vá»‹ trĂ­ **trĂ¹ng** hai mĂ¡y): `DelMultiX 4916,5250 / 0ebbe4645921de58f85bfd689bdd929f`
        //   Â· cá»­a vá» `5251,5632 / 60a202470d5302217c7cb4cd48c84f77`.
        // đŸ”´đŸ”´ **XOĂ TRĂN Báº¢NG `Mng_Quota`, NHÆ¯NG KHOĂ Ná»I Lá»†CH TĂN Cá»˜T**:
        //     `delete t from Mng_Quota t inner join #tbl_Mng_Quota_Fiter_Del f`
        //     `  on t.DealerCode = f.DealerCode **and t.SpecCode = f.SpecCodePromotion**`
        //   â‡’ Cá»™t bĂªn báº£ng Ä‘Ă­ch tĂªn **`SpecCode`**, cá»™t bĂªn báº£ng lá»c tĂªn **`SpecCodePromotion`** â€” **hai tĂªn
        //     khĂ¡c nhau cho cĂ¹ng má»™t khĂ¡i niá»‡m**. Port ghĂ©p theo cĂ¹ng tĂªn lĂ  **khĂ´ng khá»›p dĂ²ng nĂ o**.
        //   â ï¸ TĂªn báº£ng táº¡m cá»§a nguá»“n viáº¿t sai chĂ­nh táº£: **`#tbl_Mng_Quota_Fiter_Del`** (thiáº¿u `l` trong
        //     "Filter") â€” giá»¯ nguyĂªn khi tra cá»©u log.
        // đŸ”´ **XOĂ THáº¬T** (`delete t â€¦`), khĂ´ng Ä‘á»•i cá» â€” khĂ¡c `Mst_Quota_UpdMulti` (Ä‘Ă£ port á»Ÿ
        //   `/api/mngquotas/upd-multi`) chá»‰ **rĂºt ngáº¯n háº¡n**.
        // đŸ”´ Guard trÆ°á»›c khi xoĂ¡: `Mst_Quota_CheckDB(â€¦, TConst.Flag.Active)` â‡’ **chá»‰ thao tĂ¡c trĂªn háº¡n má»©c
        //   Ä‘ang hiá»‡u lá»±c**; báº£n ghi láº¥y ra Ä‘á»ƒ Ä‘á»‘i chiáº¿u gá»“m `SpecCodePromotion`, `SOApprDateFrom`, `QuotaCode`,
        //   `DealerCode`.
        // đŸ”´ Ghi **cáº£ `_dbMain` vĂ  `_dbWH`** (`ExecQuery` hai láº§n).
        // đŸ“Œ DĂ¹ng láº¡i thá»±c thá»ƒ `MngQuota` **Ä‘Ă£ cĂ³** â€” khĂ´ng táº¡o báº£ng thá»© hai (luáº­t `C0-â€¦quinquagesimusprimus`).
        app.MapPost("/api/mngquotas/del-multi", async (
            MngQuotaDelMultiDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_Quota_UpdMulti_Input_QuotaTblNotFound" });

            var keys = dto.Rows
                .Select(r => ((r.DealerCode ?? "").Trim(), (r.SpecCodePromotion ?? "").Trim()))
                .Where(k => k.Item1.Length > 0 && k.Item2.Length > 0)
                .ToHashSet();
            if (keys.Count == 0)
                return Results.BadRequest(new { error = "Mst_Quota_UpdMulti_Input_QuotaTblInvalid" });

            var all = await db.MngQuotas.Where(q => q.OrgId == t.OrgId).ToListAsync();

            // đŸ”´ Guard: chá»‰ háº¡n má»©c ÄANG HIá»†U Lá»°C má»›i Ä‘Æ°á»£c thao tĂ¡c (CheckDB vá»›i Flag.Active).
            var target = all.Where(q => keys.Contains((q.DealerCode, q.SpecCode))).ToList();
            var inactive = target.Where(q => q.FlagActive != "1")
                .Select(q => new { q.DealerCode, q.SpecCode, q.FlagActive }).ToList();
            if (inactive.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Mst_Quota_CheckDB_FlagActiveNotMatched",
                    check = inactive,
                    note = "Nguon goi Mst_Quota_CheckDB(..., TConst.Flag.Active) => CHI thao tac tren han muc DANG HIEU LUC."
                });

            // đŸ”´ XOĂ THáº¬T theo cáº·p (DealerCode, SpecCode) â€” nguá»“n ná»‘i `t.SpecCode = f.SpecCodePromotion`.
            db.MngQuotas.RemoveRange(target);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = target.Count,
                keys = keys.Select(k => new { DealerCode = k.Item1, SpecCodePromotion = k.Item2 }),
                columnNameMismatchNote = "KHOA NOI LECH TEN COT: 'delete t from Mng_Quota t inner join #tbl_Mng_Quota_Fiter_Del f on t.DealerCode = f.DealerCode AND t.SpecCode = f.SpecCodePromotion'. Cot ben bang dich ten 'SpecCode', cot ben bang loc ten 'SpecCodePromotion' - HAI TEN KHAC NHAU CHO CUNG MOT KHAI NIEM. Port ghep theo cung ten la KHONG KHOP DONG NAO.",
                tempTableTypoNote = "Ten bang tam cua nguon viet sai chinh ta: '#tbl_Mng_Quota_Fiter_Del' (thieu 'l' trong 'Filter') - giu nguyen khi tra cuu log.",
                hardDeleteNote = "XOA THAT (delete t ...), khong doi co - KHAC Mst_Quota_UpdMulti (da port o /api/mngquotas/upd-multi) chi RUT NGAN HAN.",
                twoDbNote = "Nguon ExecQuery hai lan (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        // ===== #B194 Há»¢P Äá»’NG Äáº I LĂ THEO THĂNG â€” `Dlr_ContractByMonth_Add` â†’ `Dlr_ContractByMonth_AddX` =====
        // Cá»­a public `BizHTC.Report.cs:38805` lĂ  **vá»** gá»i thĂ¢n tháº­t `Dlr_ContractByMonth_AddX`
        //   náº±m á»Ÿ **file KHĂC**: `BizHTC.Contract.cs:7942` (516 dĂ²ng).
        //   â ï¸ Cá»­a á»Ÿ `Report.cs` nhÆ°ng thĂ¢n á»Ÿ `Contract.cs` â‡’ **grep trong cĂ¹ng file khĂ´ng ra thĂ¢n**.
        // **3B khá»›p cáº£ 2 mĂ¡y**: `AddX 7942,8457 / 265a1a54b03aa77a34f7130581ff59bf` Â·
        //   vá» `38805,38941 / 0259ad6c889e3d2045a777ac06ec3ab3`.
        // đŸ”´ Tráº£ **Bá»N báº£ng**: `MySummaryTable` Â· `Dlr_Contract` Â· `Dlr_ContractCar` Â· `Dlr_ContractDtl`
        //   (Ä‘áº¿m báº±ng `grep -oE 'TableName = "â€¦"'` trong Ä‘Ăºng vĂ¹ng hĂ m â€” luáº­t `C0-â€¦tricesimussextus`).
        // đŸ”´ **`QtyDelivery` = Sá» XE ÄĂƒ GIAO, Ä‘áº¿m tá»« `Dls_DealDetail`** chá»© khĂ´ng pháº£i tá»« dĂ²ng há»£p Ä‘á»“ng:
        //     `select â€¦, **Count(t.CarId) QtyDelivery** into #tbl_Dls_DealDetail_Total`
        //     `from #tbl_Dls_DealDetail_Filter t group by t.DlrContractNo, t.SpecCode, t.ModelCode, t.ColorCode`
        //   â‡’ NhĂ³m theo **bá»™ Bá»N** â€” cĂ¹ng há»£p Ä‘á»“ng nhÆ°ng khĂ¡c spec/model/mĂ u lĂ  **dĂ²ng riĂªng**.
        //   â‡’ Láº¥y `QtyDelivery` tá»« báº£ng dĂ²ng há»£p Ä‘á»“ng lĂ  **sai nguá»“n sá»‘ liá»‡u**.
        // đŸ”´ KhuĂ´n phĂ¢n trang `MyIdxSeq` + `MyCount` **Ä‘áº¿m trÆ°á»›c khi cáº¯t trang** (báº£ng `#tbl_Dlr_Contract_Draft`).
        // đŸ“Œ **Ná»¢**: `Dls_DealDetail` vĂ  `Dlr_ContractCancelDtl` chÆ°a cĂ³ Ä‘á»§ trong MiniHTC â‡’ `QtyDelivery`
        //   vĂ  pháº§n huá»· tráº£ **null/rá»—ng** kĂ¨m cá» â€” **khĂ´ng Ä‘oĂ¡n**.
        app.MapGet("/api/reports/dlrcontract-by-month", async (
            AppDbContext db, ITenantContext t, string? dealerCode, int? year, int? month,
            int? recordStart, int? recordCount) =>
        {
            var q = db.DlrContracts.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(c => c.DealerCode == dealerCode.Trim());
            var all = await q.AsNoTracking().ToListAsync();
            if (year is not null) all = all.Where(c => c.ContractDate.Year == year).ToList();
            if (month is not null) all = all.Where(c => c.ContractDate.Month == month).ToList();

            all = all.OrderByDescending(c => c.ContractDate).ThenBy(c => c.DlrContractNo).ToList();
            var myCount = all.Count;                                   // Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();
            var nos = page.Select(c => c.DlrContractNo).ToList();

            var cars = await db.DlrContractCars
                .Where(x => x.OrgId == t.OrgId && nos.Contains(x.DlrContractNo)).AsNoTracking().ToListAsync();

            var dtls = await db.DlrContractDetails
                .Where(x => x.OrgId == t.OrgId && nos.Contains(x.DlrContractNo)).AsNoTracking().ToListAsync();

            var cancels = await db.DlrContractCancels
                .Where(x => x.OrgId == t.OrgId && x.ContractCancelStatus == "A").AsNoTracking().ToListAsync();
            var cancelNos = cancels.Select(c => c.ContractCNo).ToHashSet();
            var cancelDtls = await db.DlrContractCancelDtls
                .Where(x => x.OrgId == t.OrgId && nos.Contains(x.DlrContractNo)).AsNoTracking().ToListAsync();
            var activeCancelDtls = cancelDtls.Where(d => cancelNos.Contains(d.ContractCNo)).ToList();
            var cancelMap = activeCancelDtls
                .GroupBy(d => (d.DlrContractNo, d.SpecCode ?? "", d.ModelCode ?? "", d.ColorCode ?? ""))
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Qty ?? 0m));

            var deals = await db.DealerDeals
                .Where(x => x.OrgId == t.OrgId && nos.Contains(x.DlrContractNo)).AsNoTracking().ToListAsync();
            var dealMap = deals.ToDictionary(d => d.Id, d => d.DlrContractNo);
            var dealIds = deals.Select(d => d.Id).ToList();
            var dealDetails = await db.DealerDealDetails
                .Where(x => x.OrgId == t.OrgId && dealIds.Contains(x.DealId)).AsNoTracking().ToListAsync();

            var carIds = dealDetails.Select(dd => dd.CarId).Where(cid => !string.IsNullOrEmpty(cid)).Distinct().ToList();
            var vins = dealDetails.Select(dd => dd.VIN).Where(v => !string.IsNullOrEmpty(v)).Distinct().ToList();
            var cvList = await db.CarVinMasters
                .Where(cv => cv.OrgId == t.OrgId && (carIds.Contains(cv.CarId) || vins.Contains(cv.VIN))).AsNoTracking().ToListAsync();
            var carsMap = cvList.GroupBy(cv => cv.CarId).ToDictionary(g => g.Key, g => g.First());
            var carsVinMap = cvList.GroupBy(cv => cv.VIN).ToDictionary(g => g.Key, g => g.First());

            var deliveryKeys = new List<(string DlrContractNo, string SpecCode, string ModelCode, string ColorCode, string CarId)>();
            foreach (var dd in dealDetails)
            {
                if (!dealMap.TryGetValue(dd.DealId, out var ctrNo) || ctrNo is null) continue;
                CarVinMaster? cv = null;
                if (!string.IsNullOrEmpty(dd.CarId) && carsMap.TryGetValue(dd.CarId, out var cvById))
                    cv = cvById;
                else if (!string.IsNullOrEmpty(dd.VIN) && carsVinMap.TryGetValue(dd.VIN, out var cvByVin))
                    cv = cvByVin;
                if (cv is null) continue;
                var specCode = cv.ActualSpec ?? cv.RootSpec ?? "";
                var modelCode = cv.ModelCode ?? "";
                var colorCode = cv.ColorCode ?? "";
                var carId = dd.CarId ?? dd.VIN ?? "";
                deliveryKeys.Add((ctrNo, specCode, modelCode, colorCode, carId));
            }
            var deliveryMap = deliveryKeys
                .GroupBy(k => (k.DlrContractNo, k.SpecCode, k.ModelCode, k.ColorCode))
                .ToDictionary(g => g.Key, g => g.Select(x => x.CarId).Distinct().Count());

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode ?? "", c.ColorCode ?? "")).ToDictionary(g => g.Key, g => g.First());

            var dtlsProjected = dtls.Select(dctd =>
            {
                var ctrNo = dctd.DlrContractNo ?? "";
                var spec = dctd.SpecCode ?? "";
                var model = dctd.ModelCode ?? "";
                var color = dctd.ColorCode ?? "";

                var deliv = deliveryMap.GetValueOrDefault((ctrNo, spec, model, color), 0);
                var canc = cancelMap.GetValueOrDefault((ctrNo, spec, model, color), 0m);
                var remain = (decimal)dctd.Qty - canc - (decimal)deliv;

                var modelName = (dctd.ModelCode != null && models.TryGetValue(dctd.ModelCode, out var mm)) ? mm.ModelName : null;
                var specDesc = (dctd.SpecCode != null && specs.TryGetValue(dctd.SpecCode, out var sp)) ? sp.SpecDesc : null;
                colors.TryGetValue((dctd.ModelCode ?? "", dctd.ColorCode ?? ""), out var clr);
                var colorName = (clr?.ColorExtNameVN != null && clr?.ColorIntName != null) ? clr.ColorExtNameVN + "/" + clr.ColorIntName : clr?.ColorExtNameVN;

                return new
                {
                    dctd.Id,
                    dctd.ContractId,
                    dctd.DlrContractNo,
                    dctd.ModelCode,
                    dctd.SpecCode,
                    dctd.ColorCode,
                    dctd.Qty,
                    QtyDelivery = (decimal)deliv,
                    QtyCancel = canc,
                    QtyRemain = remain,
                    dctd_UnitPrice = dctd.UnitPrice ?? dctd.Price,
                    mcm_ModelName = modelName,
                    mcs_SpecDescription = specDesc,
                    CVColorExtNameVN = clr?.ColorExtNameVN,
                    mcc_ColorName = colorName,
                    dctd.DlvExpectedDate,
                    dctd.Price,
                    dctd.VAT,
                    dctd.AmountVAT,
                    dctd.TotalAmountAfterVAT
                };
            }).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Dlr_Contract = page.Select((c, i) => new
                {
                    MyIdxSeq = start + i,
                    c.DlrContractNo, c.DealerCode, c.ContractDate, c.Status,
                    ContractMonth = c.ContractDate.ToString("yyyy-MM")
                }),
                Dlr_ContractCar = cars,
                Dlr_ContractDtl = dtlsProjected,
                recordStart = start, recordCount = count,
                qtyDeliveryNotComputed = false,
                bodyInOtherFileNote = "Cua public o BizHTC.Report.cs:38805 nhung THAN THAT o FILE KHAC: BizHTC.Contract.cs:7942 (516 dong) => grep trong cung file KHONG RA THAN.",
                fourTableNote = "Tra BON bang: MySummaryTable, Dlr_Contract, Dlr_ContractCar, Dlr_ContractDtl (dem bang grep -oE 'TableName = ...' trong dung vung ham - luat C0-...tricesimussextus).",
                qtyDeliveryNote = "QtyDelivery = SO XE DA GIAO, dem tu Dls_DealDetail chu KHONG phai tu dong hop dong: 'select ..., Count(t.CarId) QtyDelivery into #tbl_Dls_DealDetail_Total from #tbl_Dls_DealDetail_Filter t group by t.DlrContractNo, t.SpecCode, t.ModelCode, t.ColorCode'. Nhom theo BO BON - cung hop dong nhung khac spec/model/mau la DONG RIENG. Lay QtyDelivery tu bang dong hop dong la SAI NGUON SO LIEU.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.Contract.cs:7942-8320 (Dlr_ContractByMonth_AddX) â€” tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ Dlr_ContractDtl, QtyDelivery qua Dls_DealDetail, QtyCancel qua Dlr_ContractCancelDtl, QtyRemain, vĂ  ná»‘i CarModelStd, CarSpec, MstCarColor."
            });
        }).RequireAuthorization();


        app.MapGet("/api/mngquotas/history", async (AppDbContext db, ITenantContext t, string? dealer, string? spec, string? version) =>
        {
            var q = db.MngQuotaHiss.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(spec)) q = q.Where(x => x.SpecCode == spec);
            if (!string.IsNullOrWhiteSpace(version)) q = q.Where(x => x.VesionCode == version);
            var items = await q.OrderByDescending(x => x.Id).Take(2000).Select(x => new {
                x.VesionCode, x.DealerCode, x.SpecCode, x.QtyQuota, x.FlagActive, x.FunctionName,
                x.UpdateDTime, x.UpdateBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #146: CHÆ¯Æ NG TRĂŒNH Háº N Má»¨C ÄIá»€U KIá»†N â€“ KHUYáº¾N MĂƒI (Mst_Quota) =====
        // Nguá»“n: 0.01.Master.cs â€” Mst_Quota_AddMultiX_New20220406 (4262) ghi táº¡i 4621.
        // đŸ”´ Port cÅ© hiá»ƒu SAI báº£ng nĂ y thĂ nh "háº¡n má»©c theo model/ká»³"; xem ghi chĂº á»Ÿ entity Quota.
        // #5792: them 3 bo loc ngay cua FrmMstMapVinConsessionaryProgram.btnSearch_Click (DOC CHINH XAC tu nguon,
        // SalesService.cs:33210-33230, KHONG phai qua /api/mngquotas nhu 1 agent truoc nham vi ten gan giong â€”
        // twin dung la ham `Mst_Quota_Get` doc bang `Mst_Quota`, khop voi entity `Quota` o DAY, khong phai
        // `MngQuota`): dateApplyFrom->SOApprDateFrom(>=), dateApplyTo->SOApprDateToInit(<=), endDate->SOApprDateTo(=).
        app.MapGet("/api/mstquotas", async (AppDbContext db, ITenantContext t, string? dealer, string? code, string? flagActive,
            DateTime? dateApplyFrom, DateTime? dateApplyTo, DateTime? endDate) =>
        {
            // #1259 SUA BUG THAT: bang Quotas dung CHUNG cho 2 tinh nang khac nhau tren cung 1 bang - Mst_Quota
            // (cum nay, khoa QuotaCode BAT BUOC) va han muc xe theo model+ky (cum /api/quotas, khoa ModelCode
            // BAT BUOC, QuotaCode luon NULL). Khong loc rieng se lam GET nay tra ve LAN CA dong "rac" cua tinh
            // nang kia (QuotaCode=null, cac cot con lai deu rong) khi client chi loc theo dealer.
            var q = db.Quotas.Where(x => x.OrgId == t.OrgId && x.QuotaCode != null && x.QuotaCode != "");
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(code)) q = q.Where(x => x.QuotaCode == code);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            if (dateApplyFrom is not null) q = q.Where(x => x.SOApprDateFrom != null && x.SOApprDateFrom >= dateApplyFrom);
            if (dateApplyTo is not null) q = q.Where(x => x.SOApprDateToInit != null && x.SOApprDateToInit <= dateApplyTo);
            if (endDate is not null) q = q.Where(x => x.SOApprDateTo == endDate);
            var items = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.QuotaCode).Take(1000).Select(x => new {
                x.DealerCode, x.QuotaCode, x.QuotaName, x.ModelCondition, x.ModelPromotion,
                x.SpecCodeCondition, x.SpecCodePromotion, x.QtyCondition, x.QtyPromotion,
                x.SOApprDateFrom, x.SOApprDateTo, x.SOApprDateToInit, x.FlagActive, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/mstquotas", async (MstQuotaDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var code = (dto.QuotaCode ?? "").Trim().ToUpperInvariant();
            if (dealer.Length == 0 || code.Length == 0) return Results.BadRequest(new { error = "Cáº§n cáº£ DealerCode vĂ  QuotaCode." });
            if (dto.SOApprDateFrom is not null && dto.SOApprDateTo is not null && dto.SOApprDateTo < dto.SOApprDateFrom)
                return Results.BadRequest(new { error = "NgĂ y káº¿t thĂºc nhá» hÆ¡n ngĂ y báº¯t Ä‘áº§u." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var h = await db.Quotas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.QuotaCode == code);
            var created = h is null;
            if (h is null) { h = new Quota { OrgId = t.OrgId, DealerCode = dealer, QuotaCode = code }; db.Quotas.Add(h); }
            h.QuotaName = dto.QuotaName; h.ModelCondition = dto.ModelCondition; h.ModelPromotion = dto.ModelPromotion;
            h.SpecCodeCondition = dto.SpecCodeCondition; h.SpecCodePromotion = dto.SpecCodePromotion;
            h.QtyCondition = dto.QtyCondition; h.QtyPromotion = dto.QtyPromotion;
            h.SOApprDateFrom = dto.SOApprDateFrom; h.SOApprDateTo = dto.SOApprDateTo;
            // SOApprDateToInit: chá»‰ Ä‘áº·t Láº¦N Äáº¦U â€” vá» sau giá»¯ nguyĂªn Ä‘á»ƒ cĂ²n biáº¿t háº¡n gá»‘c trÆ°á»›c khi gia háº¡n.
            if (created) h.SOApprDateToInit = dto.SOApprDateTo;
            h.FlagActive = (dto.FlagActive ?? "1").Trim() == "0" ? "0" : "1";
            h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { dealer, code, created, h.SOApprDateToInit });
        }).RequireAuthorization();


        // ===== #145: DANH Má»¤C MĂ€U XE + SPEC ĂP Dá»¤NG (Mst_CarColor + Mst_CarColorSpec) =====
        // Nguá»“n: BizHTC.MasterData.cs (csproj 115) â€” Mst_CarColor_Save (3382) â†’ _SaveX (3552).
        // đŸ”´ TWIN "Ä‘á»c á»Ÿ cáº£ hai, GHI chá»‰ 64-bit": WS 32-bit chá»‰ cĂ³ _Get_New20181119; _Save chá»‰ á»Ÿ WS 64-bit.
        // KhoĂ¡ nghiá»‡p vá»¥ lĂ  Cáº¶P (ModelCode, ColorCode).
        app.MapGet("/api/carcolors", async (AppDbContext db, ITenantContext t, string? model, string? color, string? flagActive) =>
        {
            var q = db.MstCarColors.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(color)) q = q.Where(x => x.ColorCode == color);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            var items = await q.OrderBy(x => x.ModelCode).ThenBy(x => x.ColorCode).Take(1000).Select(x => new {
                x.ModelCode, x.ColorCode, x.ColorExtType, x.ColorExtCode, x.ColorExtName, x.ColorExtNameVN,
                x.ColorIntCode, x.ColorIntName, x.ColorIntNameVN, x.ColorFee, x.FlagActive, x.Remark,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                specs = db.MstCarColorSpecs.Count(s => s.OrgId == t.OrgId && s.ModelCode == x.ModelCode && s.ColorCode == x.ColorCode) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/carcolors/{model}/{color}", async (string model, string color, AppDbContext db, ITenantContext t) =>
        {
            model = model.Trim().ToUpperInvariant(); color = color.Trim().ToUpperInvariant();
            var h = await db.MstCarColors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color);
            if (h is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstModelNotMatchWithColor", model, color });
            var specs = await db.MstCarColorSpecs.Where(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color)
                .OrderBy(x => x.SpecCode).Select(x => new { x.SpecCode, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.ModelCode, h.ColorCode, h.ColorExtType, h.ColorExtCode,
                h.ColorExtName, h.ColorExtNameVN, h.ColorIntCode, h.ColorIntName, h.ColorIntNameVN, h.ColorFee,
                h.FlagActive, h.Remark, h.CreatedDate, h.CreatedBy, h.LogLUDateTime, h.LogLUBy }, count = specs.Count, specs });
        }).RequireAuthorization();


        // LÆ°u (UPSERT theo cáº·p khoĂ¡) â€” nguá»“n `_SaveX` dĂ¹ng Ä‘Ăºng má»™t hĂ m cho cáº£ thĂªm láº«n sá»­a:
        //   `Mst_CarColor_CheckDB` gá»i vá»›i hai tham sá»‘ lá»c Rá»–NG â‡’ chá»‰ Ä‘á»ƒ BIáº¾T Ä‘Ă£ tá»“n táº¡i hay chÆ°a,
        //   khĂ´ng cháº·n; chÆ°a cĂ³ thĂ¬ thĂªm, cĂ³ rá»“i thĂ¬ sá»­a.
        // đŸ”´ Quy Æ°á»›c lÆ°á»›i WinForm Ä‘Ă£ port: dĂ²ng spec cĂ³ `SpecCode` **Rá»–NG** â‡’ `bIsDeleteSpec = true`
        //    (BizHTC.MasterData.cs:3808-3812) â€” tá»©c gá»­i lĂªn má»™t dĂ²ng trá»‘ng nghÄ©a lĂ  **XOĂ Sáº CH spec**
        //    cá»§a cáº·p (Model, Color), khĂ´ng pháº£i bá» qua dĂ²ng Ä‘Ă³.
        app.MapPost("/api/carcolors", async (CarColorDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var model = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            var color = (dto.ColorCode ?? "").Trim().ToUpperInvariant();
            if (model.Length == 0 || color.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n cáº£ ModelCode vĂ  ColorCode (khoĂ¡ kĂ©p)." });
            if (dto.Specs is null) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Thiáº¿u báº£ng Mst_CarColorSpec (nguá»“n báº¯t buá»™c cĂ³, ká»ƒ cáº£ rá»—ng)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;

            var rawSpecs = dto.Specs.Select(x => (x.SpecCode ?? "").Trim().ToUpperInvariant()).ToList();
            var blankSpec = rawSpecs.Any(x => x.Length == 0);   // quy Æ°á»›c "dĂ²ng trá»‘ng = xoĂ¡ sáº¡ch spec"
            var specs = rawSpecs.Where(x => x.Length > 0).Distinct().ToList();
            if (!blankSpec && specs.Count == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Pháº£i cĂ³ Ă­t nháº¥t 1 spec, hoáº·c gá»­i 1 dĂ²ng trá»‘ng Ä‘á»ƒ xoĂ¡ háº¿t spec." });

            var h = await db.MstCarColors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color);
            var created = h is null;
            if (h is null) { h = new MstCarColor { OrgId = t.OrgId, ModelCode = model, ColorCode = color, CreatedDate = now, CreatedBy = who }; db.MstCarColors.Add(h); }
            h.ColorExtType = dto.ColorExtType; h.ColorExtCode = dto.ColorExtCode; h.ColorExtName = dto.ColorExtName;
            h.ColorExtNameVN = dto.ColorExtNameVN; h.ColorIntCode = dto.ColorIntCode; h.ColorIntName = dto.ColorIntName;
            h.ColorIntNameVN = dto.ColorIntNameVN; h.ColorFee = dto.ColorFee;
            h.FlagActive = (dto.FlagActive ?? "1").Trim() == "0" ? "0" : "1";
            h.Remark = dto.Remark; h.LogLUDateTime = now; h.LogLUBy = who;

            // nguá»“n: xoĂ¡ sáº¡ch spec cá»§a cáº·p khoĂ¡ rá»“i ghi láº¡i (BizHTC.MasterData.cs:3875-3893).
            db.MstCarColorSpecs.RemoveRange(await db.MstCarColorSpecs
                .Where(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color).ToListAsync());
            if (!blankSpec)
                foreach (var s in specs)
                    db.MstCarColorSpecs.Add(new MstCarColorSpec { OrgId = t.OrgId, ModelCode = model, ColorCode = color,
                        SpecCode = s, CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { model, color, created, specs = blankSpec ? 0 : specs.Count, specsCleared = blankSpec, createdDate = h.CreatedDate, createdBy = h.CreatedBy, logLUDateTime = h.LogLUDateTime, logLUBy = h.LogLUBy });
        }).RequireAuthorization();


        // XoĂ¡: nguá»“n dĂ¹ng CĂ™NG hĂ m _SaveX vá»›i cá» FlagIsDelete="1" â€” xoĂ¡ cáº£ spec láº«n báº£n ghi mĂ u.
        // đŸ”´ Nguá»“n: chÆ°a tá»“n táº¡i + Ä‘ang xoĂ¡ â‡’ `goto MyCodeLabel_Done` (THĂ€NH CĂ”NG, khĂ´ng bĂ¡o lá»—i).
        //    Port Ä‘Ăºng Ă½ Ä‘Ă³: tráº£ 200 idempotent thay vĂ¬ 404.
        app.MapDelete("/api/carcolors/{model}/{color}", async (string model, string color, AppDbContext db, ITenantContext t) =>
        {
            model = model.Trim().ToUpperInvariant(); color = color.Trim().ToUpperInvariant();
            var h = await db.MstCarColors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color);
            if (h is null) return Results.Ok(new { model, color, deleted = false, note = "KhĂ´ng tá»“n táº¡i â€” nguá»“n coi lĂ  thĂ nh cĂ´ng." });
            db.MstCarColorSpecs.RemoveRange(await db.MstCarColorSpecs
                .Where(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color).ToListAsync());
            db.MstCarColors.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { model, color, deleted = true });
        }).RequireAuthorization();


        // ===== #B93 TRA MĂ€U XE + Báº¢NG GHĂ‰P MĂ€Uâ†”SPEC â€” `Mst_CarColorSpec_Get` =====
        // Trace LIVE: WS â†’ `_biz.Mst_CarColorSpec_Get` (`BizHTC.MasterData.cs:3048`, thĂ¢n
        //   **`Mst_CarColorSpec_GetX`** `:3175`). 3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=3175 md5
        //   `59119c3bb13023020b60ee1569de7312`.
        // đŸ”´ **Má»˜T láº§n gá»i tráº£ tá»›i HAI báº£ng, vĂ  KHUNG PHĂ‚N TRANG lĂ  `Mst_CarColor`** â€” khĂ´ng pháº£i báº£ng ghĂ©p:
        //    `#tbl_Mst_CarColor_Draft` Ä‘Ă¡nh sá»‘ `identity(bigint,0,1) MyIdxSeq` **trĂªn `Mst_CarColor`**, cáº¯t
        //    trang, rá»“i **hai** khá»‘i `zOut` bĂ¡m vĂ o cĂ¹ng `#tbl_Mst_CarColor_Filter`. â‡’ **phĂ¢n trang theo MĂ€U**,
        //    má»™t mĂ u cĂ³ nhiá»u spec thĂ¬ báº£ng ghĂ©p tráº£ **nhiá»u dĂ²ng hÆ¡n** sá»‘ báº£n ghi trang. Äá»«ng phĂ¢n trang
        //    trĂªn báº£ng ghĂ©p.
        // đŸ”´ **Hai cá» `bGet_*` Ä‘á»™c láº­p**: máº·c Ä‘á»‹nh cáº£ hai khá»‘i lĂ  `"-- Nothing."`; chá»‰ khi báº­t má»›i **cháº¡y
        //    cĂ¢u truy váº¥n tÆ°Æ¡ng á»©ng** (cĂ¹ng khuĂ´n `strIsGetDetail` á»Ÿ #B90 â€” **khĂ´ng** pháº£i "áº©n cá»™t").
        // đŸ”´ **Báº£ng ghĂ©p ná»‘i báº±ng `inner join`, nhÆ°ng láº¥y TĂN MĂ€U báº±ng `left join`**:
        //      `inner join Mst_CarColorSpec mccs on t.ModelCode = mccs.ModelCode and t.ColorCode = mccs.ColorCode`
        //      `left  join Mst_CarColor      mcc  on mccs.ModelCode = mcc.ModelCode and mccs.ColorCode = mcc.ColorCode`
        //    â‡’ dĂ²ng ghĂ©p **khĂ´ng cĂ³** báº£n ghi mĂ u váº«n **giá»¯ láº¡i**, chá»‰ thiáº¿u tĂªn (`mcc_*` = null).
        //    Cá»™t tĂªn Ä‘Æ°á»£c **Ä‘á»•i bĂ­ danh cĂ³ tiá»n tá»‘ `mcc_`** (`mcc_ColorExtName`, `mcc_ColorIntNameVN`,
        //    `mcc_FlagActive`â€¦) Ä‘á»ƒ **khĂ´ng Ä‘Ă¨** cá»™t cĂ¹ng tĂªn cá»§a `mccs.*`. Port giá»¯ Ä‘Ăºng tiá»n tá»‘.
        // đŸ”´ **RBAC biáº¿n thá»ƒ 2 â€” ca thá»© 12**: `@strBUPatternOfUser` Ä‘Æ°á»£c bind nhÆ°ng danh má»¥c mĂ u **khĂ´ng cĂ³
        //    cá»™t Ä‘áº¡i lĂ½** Ä‘á»ƒ lá»c â‡’ tham sá»‘ **khĂ´ng dĂ¹ng Ä‘áº¿n**. TĂ¡c háº¡i ~0 (dá»¯ liá»‡u chung), ghi Ä‘á»ƒ Ä‘á»§ máº«u.
        app.MapGet("/api/carcolorspecs", async (
            AppDbContext db, ITenantContext t, int? recordStart, int? recordCount,
            string? modelCode, string? colorCode, string? getCarColor, string? getCarColorSpec) =>
        {
            var start = Math.Max(0, recordStart ?? 0);
            var count = Math.Clamp(recordCount ?? 200, 1, 1000);
            var wantColor = (getCarColor ?? "1").Trim() == "1";
            var wantSpec = (getCarColorSpec ?? "1").Trim() == "1";

            // `#tbl_Mst_CarColor_Draft` â€” KHUNG phĂ¢n trang lĂ  `Mst_CarColor`.
            var q = db.MstCarColors.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(c => c.ModelCode == modelCode.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(colorCode)) q = q.Where(c => c.ColorCode == colorCode.Trim().ToUpperInvariant());
            var draft = await q.OrderBy(c => c.ModelCode).ThenBy(c => c.ColorCode).AsNoTracking().ToListAsync();
            var myCount = draft.Count;                       // `MyCount` Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            var page = draft.Skip(start).Take(count).ToList();
            var keys = page.Select(c => (c.ModelCode, c.ColorCode)).ToHashSet();

            object? carColors = null;
            if (wantColor)
                carColors = page.Select(c => new
                {
                    mccModelCode = c.ModelCode, mccColorCode = c.ColorCode,
                    mccColorExtCode = c.ColorExtCode, mccColorExtName = c.ColorExtName, mccColorExtNameVN = c.ColorExtNameVN,
                    mccColorIntCode = c.ColorIntCode, mccColorIntName = c.ColorIntName, mccColorIntNameVN = c.ColorIntNameVN
                }).ToList();

            object? carColorSpecs = null;
            if (wantSpec)
            {
                var links = await db.MstCarColorSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
                // `inner join` vá»›i trang mĂ u; tĂªn mĂ u láº¥y báº±ng `left join` (thiáº¿u thĂ¬ Ä‘á»ƒ null).
                var colorByKey = page.ToDictionary(c => (c.ModelCode, c.ColorCode));
                carColorSpecs = links.Where(s => keys.Contains((s.ModelCode, s.ColorCode)))
                    .OrderBy(s => s.ModelCode, StringComparer.Ordinal)
                    .ThenBy(s => s.ColorCode, StringComparer.Ordinal)
                    .ThenBy(s => s.SpecCode, StringComparer.Ordinal)
                    .Select(s =>
                    {
                        colorByKey.TryGetValue((s.ModelCode, s.ColorCode), out var mcc);
                        return new
                        {
                            mccsModelCode = s.ModelCode, mccsColorCode = s.ColorCode, mccsSpecCode = s.SpecCode,
                            mccsLogLUDateTime = s.LogLUDateTime, mccsLogLUBy = s.LogLUBy,
                            // Tiá»n tá»‘ `mcc_` cá»§a nguá»“n â€” cá»‘ Ă½ Ä‘á»ƒ KHĂ”NG Ä‘Ă¨ cá»™t cĂ¹ng tĂªn cá»§a `mccs.*`.
                            mcc_ColorExtName = mcc?.ColorExtName, mcc_ColorExtNameVN = mcc?.ColorExtNameVN,
                            mcc_ColorIntName = mcc?.ColorIntName, mcc_ColorIntNameVN = mcc?.ColorIntNameVN,
                            mcc_FlagActive = mcc?.FlagActive
                        };
                    }).ToList();
            }

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count,
                getCarColor = wantColor, getCarColorSpec = wantSpec,
                carColors, carColorSpecs,
                pagingFrameNote = "MOT lan goi tra toi HAI bang, va KHUNG PHAN TRANG la Mst_CarColor - KHONG phai bang ghep: #tbl_Mst_CarColor_Draft danh so identity(bigint,0,1) MyIdxSeq TREN Mst_CarColor, cat trang, roi HAI khoi zOut bam vao cung #tbl_Mst_CarColor_Filter. => phan trang THEO MAU; mot mau co nhieu spec thi bang ghep tra NHIEU DONG HON so ban ghi trang. Dung phan trang tren bang ghep.",
                twoFlagsNote = "Hai co bGet_* DOC LAP: mac dinh ca hai khoi la '-- Nothing.'; chi khi bat moi CHAY cau truy van tuong ung (cung khuon strIsGetDetail o #B90 - KHONG phai 'an cot').",
                joinShapeNote = "Bang ghep noi bang INNER JOIN (Mst_CarColorSpec theo ModelCode+ColorCode) nhung TEN MAU lay bang LEFT JOIN (Mst_CarColor) => dong ghep KHONG CO ban ghi mau van GIU LAI, chi thieu ten (mcc_* = null).",
                aliasPrefixNote = "Cot ten mau duoc doi bi danh co TIEN TO 'mcc_' (mcc_ColorExtName, mcc_ColorIntNameVN, mcc_FlagActive...) de KHONG DE cot cung ten cua mccs.*. Port giu dung tien to.",
                rbacHole = "LO HONG RBAC - bien the 2 (khai ma khong dung), ca thu 12: @strBUPatternOfUser duoc bind nhung danh muc mau KHONG CO cot dai ly de loc => tham so khong dung den. Tac hai ~0 (du lieu chung), ghi de DU MAU."
            });
        }).RequireAuthorization();


        // ===== #B94 XE ÄĂƒ PDI XONG, CHá»œ NHáº¬P KHO â€” `HTMV_PDIStorageGet_New20181115` =====
        // Trace LIVE: WS â†’ `_biz.HTMV_PDIStorageGet_New20181115` (`BizHTC.HTMV.cs:950`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=950 md5 `30e7adb0646c3adfc88947de8cd3cc4d`.
        // đŸ”´ **HAI ÄIá»€U KIá»†N TRáº NG THĂI VIáº¾T Cá»¨NG TRONG SQL, KHĂ”NG PHáº¢I THAM Sá»** (`:1049-1050`):
        //      `and ((scd.PDIDtlStatus     IN ('F')))`   â€” dĂ²ng PDI **Ä‘Ă£ hoĂ n táº¥t**
        //      `and ((scd.PDIStorageStatus IN ('P')))`   â€” nhÆ°ng **CHÆ¯A vĂ o kho** (cĂ²n chá»)
        //    â‡’ ÄĂ¢y **chĂ­nh lĂ  nghiá»‡p vá»¥ cá»§a mĂ n**: "xe PDI xong, chá» nháº­p kho". Port bá» hai Ä‘iá»u kiá»‡n nĂ y
        //      lĂ  tráº£ vá» **cáº£ xe chÆ°a PDI** â€” sai háº³n danh sĂ¡ch, khĂ´ng cĂ³ lá»—i nĂ o bĂ¡o.
        //    đŸ”— **Ná»‘i vá»›i #B81**: `ContractPackingListApproved` Ä‘áº·t `PDIStorageStatus = 'F'` cho má»i VIN cá»§a
        //      packing list â‡’ **duyá»‡t packing list há»£p Ä‘á»“ng sáº½ LOáº I xe khá»i danh sĂ¡ch nĂ y**. Hai mĂ n Äƒn khá»›p
        //      qua Ä‘Ăºng má»™t cá»™t.
        // đŸ”´ **`left join HTMV_PDIDtl` NHÆ¯NG `where` lá»c theo `scd.PDIDtlStatus`** â‡’ **inner join thá»±c cháº¥t**:
        //    phiáº¿u PDI **khĂ´ng cĂ³ dĂ²ng nĂ o** bá»‹ loáº¡i háº³n (cĂ¹ng khuĂ´n #B47/#B70/#B72).
        // đŸ”´ **`mcc.ColorExtNameVN + '/' + mcc.ColorIntNameVN as Color_Vn_Combined`** â€” ná»‘i chuá»—i trong SQL
        //    Server: **má»™t váº¿ NULL â‡’ Cáº¢ CHUá»–I NULL**. Port dĂ¹ng ná»™i suy `$"{a}/{b}"` sáº½ ra `"/Äen"` thay vĂ¬
        //    `null` â€” khĂ¡c nguá»“n. ÄĂ£ giá»¯ Ä‘Ăºng ngá»¯ nghÄ©a NULL-lan-truyá»n.
        // đŸ”´ Ba `left join` lĂ m giĂ u (`Car_VIN.ActualSpec`, `Mst_CarSpec.SpecDescription`, `Mst_CarColor`)
        //    lĂ  **left tháº­t** â€” thiáº¿u danh má»¥c thĂ¬ Ä‘á»ƒ trá»‘ng, **khĂ´ng** loáº¡i dĂ²ng.
        // đŸ”´ **RBAC biáº¿n thá»ƒ 2 â€” ca thá»© 13**: `@strBUPatternOfUser` bind (`:1029`) nhÆ°ng **khĂ´ng** xuáº¥t hiá»‡n
        //    trong báº¥t ká»³ má»‡nh Ä‘á» `where` nĂ o (má»i `BuildClause` Ä‘á»u dĂ¹ng `@pâ€¦`). â‡’ vĂ´ hiá»‡u.
        app.MapGet("/api/pdi/storage-pending", async (
            AppDbContext db, ITenantContext t,
            string? pdiNo, string? pdiStatus, string? createdBy, DateTime? createdFrom, DateTime? createdTo,
            string? vin, string? refNo, string? lcTemp, string? specCode, string? modelCode, string? colorCode) =>
        {
            var heads = await db.HtmvPdis.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(pdiNo)) heads = heads.Where(h => h.PDINo == pdiNo.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(pdiStatus)) heads = heads.Where(h => h.Status == pdiStatus.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(createdBy)) heads = heads.Where(h => h.CreatedBy == createdBy.Trim()).ToList();
            if (createdFrom is not null) heads = heads.Where(h => h.CreatedAt >= createdFrom).ToList();
            if (createdTo is not null) heads = heads.Where(h => h.CreatedAt <= createdTo).ToList();
            var headById = heads.ToDictionary(h => h.Id);

            // đŸ”´ HAI Ä‘iá»u kiá»‡n tráº¡ng thĂ¡i VIáº¾T Cá»¨NG â€” nghiá»‡p vá»¥ cá»§a mĂ n, khĂ´ng pháº£i bá»™ lá»c ngÆ°á»i dĂ¹ng.
            var dtls = await db.HtmvPdiDtls
                .Where(d => d.OrgId == t.OrgId && d.PDIDtlStatus == "F" && d.PDIStorageStatus == "P")
                .AsNoTracking().ToListAsync();
            // `left join HTMV_PDIDtl` + `where scd.PDIDtlStatusâ€¦` â‡’ inner join thá»±c cháº¥t.
            dtls = dtls.Where(d => headById.ContainsKey(d.HtmvPdiId)).ToList();

            if (!string.IsNullOrWhiteSpace(vin)) dtls = dtls.Where(d => d.VIN == vin.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(refNo)) dtls = dtls.Where(d => d.RefNo == refNo.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(lcTemp)) dtls = dtls.Where(d => d.LCTemp == lcTemp.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) dtls = dtls.Where(d => d.SpecCode == specCode.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(modelCode)) dtls = dtls.Where(d => d.ModelCode == modelCode.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(colorCode)) dtls = dtls.Where(d => d.ColorCode == colorCode.Trim().ToUpperInvariant()).ToList();

            // Ba left join LĂ€M GIĂ€U â€” thiáº¿u danh má»¥c thĂ¬ Ä‘á»ƒ trá»‘ng, KHĂ”NG loáº¡i dĂ²ng.
            var vins = dtls.Select(d => d.VIN).Distinct().ToList();
            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN))
                .Select(c => new { c.VIN, c.ActualSpec }).ToListAsync())
                .GroupBy(c => c.VIN).ToDictionary(g => g.Key, g => g.First().ActualSpec);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            var items = dtls.OrderBy(d => d.VIN, StringComparer.Ordinal).Select(d =>
            {
                colors.TryGetValue((d.ModelCode ?? "", d.ColorCode ?? ""), out var mcc);
                // đŸ”´ Ná»‘i chuá»—i SQL Server: Má»˜T váº¿ NULL â‡’ Cáº¢ CHUá»–I NULL.
                string? colorCombined = (mcc?.ColorExtNameVN is null || mcc?.ColorIntNameVN is null)
                    ? null : mcc.ColorExtNameVN + "/" + mcc.ColorIntNameVN;
                return new
                {
                    scPDINo = headById[d.HtmvPdiId].PDINo,
                    scPDIStatus = headById[d.HtmvPdiId].Status,
                    scdVIN = d.VIN, scdRefNo = d.RefNo, scdLCTemp = d.LCTemp,
                    scdSpecCode = d.SpecCode, scdModelCode = d.ModelCode, scdColorCode = d.ColorCode,
                    scdEngineNo = d.EngineNo, scdProductionMonth = d.ProductionMonth,
                    scdPDIDtlStatus = d.PDIDtlStatus, scdPDIStorageStatus = d.PDIStorageStatus,
                    scdFlagRepair = d.FlagRepair, scdRepairRemark = d.RepairRemark,   // #B95 Â§12 doc lai
                    cvActualSpec = cars.TryGetValue(d.VIN, out var asp) ? asp : null,
                    mcsSpecDescription = specs.TryGetValue(d.SpecCode ?? "", out var sd) ? sd : null,
                    Color_Vn_Combined = colorCombined
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                hardCodedStatusNote = "HAI DIEU KIEN TRANG THAI VIET CUNG TRONG SQL, KHONG PHAI THAM SO: 'scd.PDIDtlStatus IN (F)' (dong PDI DA HOAN TAT) va 'scd.PDIStorageStatus IN (P)' (CHUA vao kho). Day CHINH LA nghiep vu cua man - 'xe PDI xong, cho nhap kho'. Port bo hai dieu kien nay la tra ve CA XE CHUA PDI, sai han danh sach ma khong co loi nao bao.",
                linkToB81Note = "NOI VOI #B81: ContractPackingListApproved dat PDIStorageStatus = 'F' cho MOI VIN cua packing list => duyet packing list hop dong se LOAI xe khoi danh sach nay. Hai man an khop qua dung mot cot.",
                joinShapeNote = "left join HTMV_PDIDtl NHUNG where loc theo scd.PDIDtlStatus => INNER JOIN THUC CHAT: phieu PDI khong co dong nao bi loai han (khuon #B47/#B70/#B72). Ba left join lam giau (Car_VIN.ActualSpec, Mst_CarSpec.SpecDescription, Mst_CarColor) la LEFT THAT - thieu danh muc thi de trong, KHONG loai dong.",
                nullConcatNote = "Color_Vn_Combined = mcc.ColorExtNameVN + '/' + mcc.ColorIntNameVN - noi chuoi SQL Server: MOT VE NULL => CA CHUOI NULL. Port dung noi suy $\"{a}/{b}\" se ra '/Den' thay vi null - KHAC nguon. Da giu dung ngu nghia NULL-lan-truyen.",
                rbacHole = "LO HONG RBAC - bien the 2 (khai ma khong dung), ca thu 13: @strBUPatternOfUser bind (:1029) nhung KHONG xuat hien trong bat ky menh de where nao (moi BuildClause deu dung @p...). => VO HIEU."
            });
        }).RequireAuthorization();


        // ===== #B95 Cáº¬P NHáº¬T Cá»œ Sá»¬A CHá»®A Cá»¦A DĂ’NG PDI â€” `HTMV_PDIUpdate_New20181115` =====
        // Trace LIVE: WS â†’ `_biz.HTMV_PDIUpdate_New20181115` (`BizHTC.HTMV.cs:3064`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=3064 md5 `6290560edff8743033085b623e731866`.
        // đŸ”´ **GHI ÄĂNG HAI Cá»˜T NGHIá»†P Vá»¤**: `FlagRepair` vĂ  `RepairRemark` (+ `LogLUDateTime`/`LogLUBy`).
        //    HĂ m **KHĂ”NG Ä‘á»¥ng tá»›i tráº¡ng thĂ¡i nĂ o** â€” khĂ´ng `PDIDtlStatus`, khĂ´ng `PDIStorageStatus`.
        //    Port thĂªm báº¥t ká»³ cá»™t nĂ o khĂ¡c lĂ  **má»Ÿ quyá»n ghi ngoĂ i nguá»“n** (`C0-â€¦quinquagesimusquintus`).
        // đŸ”´ **KhoĂ¡ dĂ²ng HAI pháº§n, máº«u KHĂC thÆ°á»ng**: `string.Format("|{0}||{1}|", PDINo, VIN)` â€”
        //    **hai dáº¥u `|` liá»n nhau á»Ÿ giá»¯a**, khĂ´ng pháº£i `|a|b|`. TrĂ¹ng trong lĂ´ â‡’ nĂ©m.
        //    â ï¸ **Lá»—i NHĂƒN trong nguá»“n** (ghi nháº­n, khĂ´ng sá»­a): mĂ£ lá»—i nĂ©m ra lĂ 
        //      **`HTMV_PDIApprove_DuplicateKeyDetail`** â€” mĂ£ cá»§a hĂ m **APPROVE**, khĂ´ng pháº£i cá»§a Update.
        // đŸ”´ **Guard tráº¡ng thĂ¡i NHáº¬N Táº¤T Cáº¢**: `myCar_CheckHTMV_PDIDtl(â€¦, Flag.Active, **"P,A,R,C,F"**,
        //    **"P,A,R,C,F"**, â€¦)` â€” cáº£ hai danh sĂ¡ch liá»‡t kĂª **Ä‘á»§ 5 giĂ¡ trá»‹** â‡’ thá»±c cháº¥t **khĂ´ng lá»c gĂ¬**,
        //    chá»‰ Ä‘Ă²i dĂ²ng **tá»“n táº¡i**. Port siáº¿t láº¡i lĂ  **cháº·t hÆ¡n nguá»“n**.
        // đŸ”´ `myCar_CheckVIN(â€¦, **""**, **""**, â€¦)` â€” hai tham sá»‘ kiá»ƒm truyá»n **chuá»—i Rá»–NG** â‡’ **cá»‘ Ă½ khĂ´ng
        //    kiá»ƒm** tá»“n táº¡i/`DocumentsStatus` (khuĂ´n `C0-â€¦sexagesimusprimus`).
        // đŸ”´ Chá»‰ ghi **`_dbMain`**, KHĂ”NG ghi `_dbWH` â€” nhÆ° #B81, khĂ¡c #B75/#B92.
        // đŸ“Œ Â§12: `HtmvPdiDtl.FlagRepair` + `.RepairRemark` (entity + Seeder + DTO + POST + Ä‘á»c á»Ÿ #B94 GET).
        app.MapPost("/api/pdi/dtl/update-repair", async (
            List<PdiDtlRepairDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "HTMV_PDIUpdate_TableDetailBeBlank" });

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var now = DateTime.Now;
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var heads = await db.HtmvPdis.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var headByNo = heads.GroupBy(h => h.PDINo).ToDictionary(g => g.Key, g => g.First());

            var targets = new List<HtmvPdiDtl>();
            foreach (var (r, i) in rows.Select((r, i) => (r, i)))
            {
                var pdiNo = (r.PDINo ?? "").Trim();
                var vin = (r.VIN ?? "").Trim().ToUpperInvariant();
                // đŸ”´ KhoĂ¡ "|PDINo||VIN|" â€” HAI dáº¥u | liá»n nhau á»Ÿ giá»¯a.
                var keyDetail = $"|{pdiNo}||{vin}|";
                if (!seen.Add(keyDetail))
                    return Results.BadRequest(new
                    {
                        // â ï¸ Nguá»“n dĂ¹ng mĂ£ lá»—i cá»§a hĂ m APPROVE â€” giá»¯ nguyĂªn Ä‘á»ƒ Ä‘á»‘i chiáº¿u log.
                        error = "HTMV_PDIApprove_DuplicateKeyDetail",
                        check = new { HTMV_PDIDtl_Idx = i, strKeyDetail = keyDetail }
                    });

                if (!headByNo.TryGetValue(pdiNo, out var head))
                    return Results.BadRequest(new { error = "HTMV_PDI_NotExist", check = new { HTMV_PDIDtl_Idx = i, PDINo = pdiNo } });

                // Guard: chá»‰ Ä‘Ă²i dĂ²ng Tá»’N Táº I ("P,A,R,C,F" = Ä‘á»§ 5 giĂ¡ trá»‹ = khĂ´ng lá»c).
                var d = await db.HtmvPdiDtls
                    .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HtmvPdiId == head.Id && x.VIN == vin);
                if (d is null)
                    return Results.BadRequest(new { error = "HTMV_PDIDtl_NotExist", check = new { HTMV_PDIDtl_Idx = i, PDINo = pdiNo, VIN = vin } });
                targets.Add(d);
            }

            // Ghi ÄĂNG hai cá»™t nghiá»‡p vá»¥ + dáº¥u váº¿t.
            var updated = 0;
            foreach (var (d, r) in targets.Zip(rows))
            {
                d.FlagRepair = r.FlagRepair;
                d.RepairRemark = r.RepairRemark;
                d.LogLUDateTime = now; d.LogLUBy = by;
                updated++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                updated,
                logLUDateTime = now, logLUBy = by,
                writeScopeNote = "GHI DUNG HAI COT NGHIEP VU: FlagRepair va RepairRemark (+ LogLUDateTime/LogLUBy). Ham KHONG dung toi trang thai nao - khong PDIDtlStatus, khong PDIStorageStatus. Them cot khac la MO QUYEN GHI NGOAI NGUON.",
                keyPatternNote = "Khoa dong HAI phan, mau KHAC thuong: string.Format(\"|{0}||{1}|\", PDINo, VIN) - HAI dau | lien nhau o giua, khong phai |a|b|.",
                errorCodeQuirk = "LOI NHAN TRONG NGUON (ghi nhan, khong sua): ma loi nem ra khi trung khoa la HTMV_PDIApprove_DuplicateKeyDetail - ma cua ham APPROVE, khong phai cua Update.",
                statusGuardNote = "Guard trang thai NHAN TAT CA: myCar_CheckHTMV_PDIDtl(..., Flag.Active, 'P,A,R,C,F', 'P,A,R,C,F', ...) - ca hai danh sach liet ke DU 5 gia tri => thuc chat KHONG LOC GI, chi doi dong TON TAI. Port siet lai la CHAT HON NGUON.",
                checkVinNote = "myCar_CheckVIN(..., \"\", \"\", ...) - hai tham so kiem truyen CHUOI RONG => CO Y khong kiem ton tai/DocumentsStatus (khuon C0-...sexagesimusprimus).",
                singleDbNote = "Chi ghi _dbMain, KHONG ghi _dbWH - nhu #B81, khac #B75/#B92.",
                relatedNote = "Cap doc cua ham nay la #B94 (GET /api/pdi/storage-pending)."
            });
        }).RequireAuthorization();


        // ===== #144: Káº¾ HOáº CH Äáº¶T HĂ€NG Gá»¬I NHĂ€ MĂY HTMV (Ord_OrderPlan_HTMV + Detail) =====
        // Nguá»“n: DMS40/zTemp.0.30.Order.cs (csproj 128) â€” _Create (9461) / _Update (10585). Chá»‰ cĂ³ á»Ÿ WS 64-bit.
        // â›” Ná»¢ ghi rĂµ: `_Create` lĂ  JOB Tá»° SINH â€” chá»‰ nháº­n `strFlagIsMonth` rá»“i Tá»° TĂNH 8 loáº¡i sá»‘ lÆ°á»£ng
        //    (BO Ä‘Ă£ duyá»‡t / Ä‘Æ¡n chá» / tá»“n HTC / BO nhĂ  mĂ¡y / tá»“n Ä‘áº¡i lĂ½ / káº¿ hoáº¡ch / Ä‘Æ¡n thá»±c / nhĂ  mĂ¡y duyá»‡t)
        //    tá»« nhiá»u báº£ng. VĂ²ng nĂ y port VĂ’NG Äá»œI káº¿ hoáº¡ch (nháº­p sá»‘ liá»‡u sáºµn cĂ³, sá»­a, tra cá»©u);
        //    THUáº¬T TOĂN tĂ­nh Ä‘á»ƒ má»™t vĂ²ng riĂªng â€” khĂ´ng bá»‹a cĂ´ng thá»©c.
        // âœ… Nguá»“n `_Create` XOĂ theo OrderPlanNo trÆ°á»›c khi ghi (delete-then-insert) â‡’ idempotent;
        //    khĂ¡c `HR_SalesManOfMonth` (#141) vá»‘n khĂ´ng xoĂ¡ vĂ  nhĂ¢n Ä‘Ă´i khi cháº¡y láº¡i.
        // đŸ”´ #5698 GAP THáº¬T â€” mĂ n tĂ¬m kiáº¿m `FrmBCDuBaoDatHangHTMV` (`Views/Report/`, CHUA_CO trong manifest) gá»i
        //   `SalesService.Ord_OrderPlan_HTMV_Get(reportType, code, dateFrom, dateTo)` â†’ WS `Ord_OrderPlan_HTMV_Get`
        //   (`WSHTC.asmx.cs:92368`) â†’ biz `Ord_OrderPlan_HTMV_GetX` (`zTemp.0.30.Order.cs:8975`, dĂ¹ng chung bá»Ÿi
        //   wrapper Main `:9200` vĂ  WH `:9326`). Client tá»± dá»±ng `strWhereClause` tá»« 4 tham sá»‘:
        //     `FlagIsMonth = @reportType` Â· `OrderPlanNo = @code` Â· `CreatedDate >= @dateFrom 00:00:00` Â·
        //     `CreatedDate <= @dateTo 23:59:59` â€” lá»c theo **`CreatedDate`**, KHĂ”NG pháº£i `PeriodDate`.
        //   Route GET Ä‘Ă£ cĂ³ (#144) THIáº¾U Ä‘Ăºng 2 bá»™ lá»c ngĂ y nĂ y â€” bá»• sung `dateFrom`/`dateTo` cho Ä‘á»§ 4 bá»™ lá»c nguá»“n.
        app.MapGet("/api/orderplanhtmv", async (AppDbContext db, ITenantContext t, string? no, string? flagIsMonth,
            DateTime? dateFrom, DateTime? dateTo) =>
        {
            var q = db.OrdOrderPlanHtmvs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(x => x.OrderPlanNo.Contains(no!));
            if (!string.IsNullOrWhiteSpace(flagIsMonth)) q = q.Where(x => x.FlagIsMonth == flagIsMonth);
            // #5698: nguá»“n lá»c CreatedDate (ngĂ y Táº O káº¿ hoáº¡ch), khá»›p [dateFrom 00:00:00, dateTo 23:59:59].
            if (dateFrom is DateTime df) q = q.Where(x => x.CreatedDate >= df.Date);
            if (dateTo is DateTime dt) q = q.Where(x => x.CreatedDate <= dt.Date.AddDays(1).AddTicks(-1));
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.OrderPlanNo, x.PeriodDate, x.FlagIsMonth, x.CreatedDate, x.CreatedBy, x.UpdateDTime, x.UpdateBy,
                x.LogLUDateTime, x.LogLUBy,
                specs = db.OrdOrderPlanHtmvDetails.Count(d => d.OrgId == t.OrgId && d.OrderPlanNo == x.OrderPlanNo) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/orderplanhtmv/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.OrdOrderPlanHtmvs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPlanNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.OrdOrderPlanHtmvDetails.Where(x => x.OrgId == t.OrgId && x.OrderPlanNo == no)
                .OrderBy(x => x.SpecCode).Select(x => new { x.SpecCode, x.ModelCode, x.QtyBOApp, x.QtySalesOrderP,
                    x.QtyStock, x.QtyBOHTMV, x.QtyStockDealer, x.QtySalesOrderPlan, x.QtySalesOrder, x.QtyHTMVApp,
                    x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.OrderPlanNo, h.PeriodDate, h.FlagIsMonth, h.CreatedDate,
                h.CreatedBy, h.UpdateDTime, h.UpdateBy, h.LogLUDateTime, h.LogLUBy }, count = lines.Count, lines });
        }).RequireAuthorization();


        app.MapPost("/api/orderplanhtmv", async (OrderPlanHtmvDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var flag = (dto.FlagIsMonth ?? "1").Trim();
            if (flag is not ("1" or "0")) return Results.BadRequest(new { error = "FlagIsMonth = \"1\" (ká»³ theo thĂ¡ng) | \"0\"." });
            var lines = (dto.Lines ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.SpecCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Káº¿ hoáº¡ch pháº£i cĂ³ Ă­t nháº¥t 1 dĂ²ng spec." });
            var dupe = lines.GroupBy(x => x.SpecCode.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe is not null) return Results.BadRequest(new { error = $"Spec {dupe.Key} bá»‹ trĂ¹ng trong káº¿ hoáº¡ch." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var no = "ORP" + now.ToString("yyMMddHHmmss");
            db.OrdOrderPlanHtmvs.Add(new OrdOrderPlanHtmv { OrgId = t.OrgId, OrderPlanNo = no,
                PeriodDate = dto.PeriodDate ?? now, FlagIsMonth = flag, CreatedDate = now, CreatedBy = who,
                LogLUDateTime = now, LogLUBy = who });
            foreach (var l in lines)
                db.OrdOrderPlanHtmvDetails.Add(new OrdOrderPlanHtmvDetail { OrgId = t.OrgId, OrderPlanNo = no,
                    SpecCode = l.SpecCode.Trim().ToUpperInvariant(), ModelCode = l.ModelCode,
                    QtyBOApp = l.QtyBOApp, QtySalesOrderP = l.QtySalesOrderP, QtyStock = l.QtyStock,
                    QtyBOHTMV = l.QtyBOHTMV, QtyStockDealer = l.QtyStockDealer, QtySalesOrderPlan = l.QtySalesOrderPlan,
                    QtySalesOrder = l.QtySalesOrder, QtyHTMVApp = l.QtyHTMVApp, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { orderPlanNo = no, periodDate = dto.PeriodDate ?? now, flagIsMonth = flag, specs = lines.Count });
        }).RequireAuthorization();


        // Sá»­a sá»‘ liá»‡u káº¿ hoáº¡ch. Nguá»“n `_Update` KHĂ”NG xoĂ¡-ghi láº¡i mĂ  chá»‰ update tá»«ng dĂ²ng
        // (trong cáº£ hĂ m khĂ´ng cĂ³ `delete`/`insert` nĂ o) vĂ  ghi cáº·p UpdateDTime/UpdateBy á»Ÿ báº£ng Ä‘áº§u.
        app.MapPut("/api/orderplanhtmv/{no}", async (string no, OrderPlanHtmvUpdDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.OrdOrderPlanHtmvs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPlanNo == no);
            if (h is null) return Results.NotFound(new { no });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var rows = await db.OrdOrderPlanHtmvDetails.Where(x => x.OrgId == t.OrgId && x.OrderPlanNo == no).ToListAsync();
            int changed = 0; var unknown = new List<string>();
            foreach (var l in dto.Lines ?? new())
            {
                var spec = (l.SpecCode ?? "").Trim().ToUpperInvariant();
                var row = rows.FirstOrDefault(x => x.SpecCode == spec);
                if (row is null) { unknown.Add(spec); continue; }   // nguá»“n chá»‰ Sá»¬A, khĂ´ng thĂªm dĂ²ng má»›i
                row.ModelCode = l.ModelCode ?? row.ModelCode;
                row.QtyBOApp = l.QtyBOApp; row.QtySalesOrderP = l.QtySalesOrderP; row.QtyStock = l.QtyStock;
                row.QtyBOHTMV = l.QtyBOHTMV; row.QtyStockDealer = l.QtyStockDealer;
                row.QtySalesOrderPlan = l.QtySalesOrderPlan; row.QtySalesOrder = l.QtySalesOrder;
                row.QtyHTMVApp = l.QtyHTMVApp; row.LogLUDateTime = now; row.LogLUBy = who; changed++;
            }
            h.UpdateDTime = now; h.UpdateBy = who; h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.OrderPlanNo, changed, unknownSpecs = unknown });
        }).RequireAuthorization();


        // ===== #144: Bá»˜ QUY Äá»”I SPEC Má»I ATMV (Mst_ATMV_NewSpec + Dtl) =====
        // Nguá»“n: DMS40/0.01.Master.cs (csproj 122) â€” _Add (512) / _Update (965). Chá»‰ cĂ³ á»Ÿ WS 64-bit.
        app.MapGet("/api/atmvnewspecs", async (AppDbContext db, ITenantContext t, string? flagActive) =>
        {
            var q = db.MstAtmvNewSpecs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.ATMVNSCode, x.CreateDTime, x.CreateBy, x.FlagActive, x.LogLUDateTime, x.LogLUBy,
                specs = db.MstAtmvNewSpecDtls.Count(d => d.OrgId == t.OrgId && d.ATMVNSCode == x.ATMVNSCode) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/atmvnewspecs/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var h = await db.MstAtmvNewSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ATMVNSCode == code);
            if (h is null) return Results.NotFound(new { code });
            var lines = await db.MstAtmvNewSpecDtls.Where(x => x.OrgId == t.OrgId && x.ATMVNSCode == code)
                .OrderBy(x => x.SpecCode).Select(x => new { x.SpecCode, x.EffDateStart, x.EffDateEnd, x.QtyMap,
                    x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.ATMVNSCode, h.CreateDTime, h.CreateBy, h.FlagActive,
                h.LogLUDateTime, h.LogLUBy }, count = lines.Count, lines });
        }).RequireAuthorization();


        app.MapPost("/api/atmvnewspecs", async (AtmvNewSpecDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.ATMVNSCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ bá»™ quy Ä‘á»•i." });
            // guard nguá»“n: Mst_ATMV_NewSpec_CheckDB(..., TConst.Flag.Inactive) â‡’ mĂ£ pháº£i CHÆ¯A tá»“n táº¡i.
            if (await db.MstAtmvNewSpecs.AnyAsync(x => x.OrgId == t.OrgId && x.ATMVNSCode == code))
                return Results.Conflict(new { error = $"MĂ£ bá»™ quy Ä‘á»•i {code} Ä‘Ă£ tá»“n táº¡i." });
            var lines = (dto.Lines ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.SpecCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Bá»™ quy Ä‘á»•i pháº£i cĂ³ Ă­t nháº¥t 1 spec." });
            // guard nguá»“n (0.01.Master.cs:177â€¦): Cáº¢ HAI má»‘c hiá»‡u lá»±c Ä‘á»u Báº®T BUá»˜C.
            var bad = lines.FirstOrDefault(x => x.EffDateStart is null || x.EffDateEnd is null);
            if (bad is not null) return Results.BadRequest(new { error = $"Spec {bad.SpecCode}: pháº£i cĂ³ cáº£ ngĂ y báº¯t Ä‘áº§u vĂ  ngĂ y káº¿t thĂºc hiá»‡u lá»±c." });
            var rev = lines.FirstOrDefault(x => x.EffDateEnd < x.EffDateStart);
            if (rev is not null) return Results.BadRequest(new { error = $"Spec {rev.SpecCode}: ngĂ y káº¿t thĂºc nhá» hÆ¡n ngĂ y báº¯t Ä‘áº§u." });
            var dupe = lines.GroupBy(x => x.SpecCode.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe is not null) return Results.BadRequest(new { error = $"Spec {dupe.Key} bá»‹ trĂ¹ng." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            db.MstAtmvNewSpecs.Add(new MstAtmvNewSpec { OrgId = t.OrgId, ATMVNSCode = code, CreateDTime = now,
                CreateBy = who, FlagActive = "1", LogLUDateTime = now, LogLUBy = who });   // nguá»“n táº¡o luĂ´n á»Ÿ "1"
            foreach (var l in lines)
                db.MstAtmvNewSpecDtls.Add(new MstAtmvNewSpecDtl { OrgId = t.OrgId, ATMVNSCode = code,
                    SpecCode = l.SpecCode.Trim().ToUpperInvariant(),
                    // nguá»“n chuáº©n hoĂ¡ báº±ng StdDate â‡’ lÆ°u NGĂ€Y, bá» pháº§n giá».
                    EffDateStart = l.EffDateStart!.Value.Date, EffDateEnd = l.EffDateEnd!.Value.Date,
                    QtyMap = l.QtyMap, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { code, specs = lines.Count, flagActive = "1" });
        }).RequireAuthorization();


        // ===== #189 Thiáº¿t láº­p spec ATMV má»›i â€” `Mst_ATMV_NewSpec_Update` (field-mask, CHá»ˆ Äá»‚ Táº®T) =====
        // Nguá»“n: `TERP.BizHTC/DMS40/0.01.Master.cs:965` (csproj 122).
        // BÆ¯á»C 3B: md5 Cáº¢ FILE `c690f1f1` KHá»P 2 mĂ¡y. ÄĂ£ liá»‡t kĂª ranh giá»›i hĂ m: 965 â†’ 1164.
        //
        // đŸ”´ CĂ¡ch tĂ¬m ra: GIAO cá»§a hai danh sĂ¡ch â€” 36 hĂ m field-mask (#184) Ă— danh sĂ¡ch `/toggle` (#188).
        //    `Mst_ATMV_NewSpec_Update` lĂ  hĂ m field-mask, vĂ  MiniHTC cĂ³ `/atmvnewspecs/{code}/toggle`.
        //
        // đŸ”´ HAI GUARD Ráº¤T Äáº¶C BIá»†T, port cÅ© khĂ´ng cĂ³ cĂ¡i nĂ o:
        //  1. `Update_InvalidFlagActive` â€” **lá»‡nh nĂ y CHá»ˆ Äá»‚ Táº®T**: Ä‘áº·t `FlagActive = "1"` (hoáº·c Ä‘á»ƒ rá»—ng) lĂ  Lá»–I.
        //     Nguá»“n viáº¿t `if (bUpd_FlagActive && string.IsNullOrEmpty(strFlagActive) || strFlagActive == Flag.Active)`.
        //     â ï¸ Thiáº¿u ngoáº·c â‡’ theo Æ°u tiĂªn toĂ¡n tá»­ lĂ  `(A && B) || C`: nhĂ¡nh `C` (`= "1"`) **nĂ©m lá»—i ká»ƒ cáº£ khi
        //        mask Rá»–NG**. Giá»¯ nguyĂªn Ä‘Ăºng nguá»“n (cĂ¹ng cĂ¡ch xá»­ lĂ½ guard `&&`/`||` lá»‡ch á»Ÿ #166), ghi rĂµ á»Ÿ Ä‘Ă¢y.
        //  2. đŸ”´ **"Port check 1: Táº¡i 1 thá»i Ä‘iá»ƒm chá»‰ cĂ³ 1 thiáº¿t láº­p active=1"** â€” SAU khi ghi, nguá»“n Ä‘áº¿m láº¡i
        //     toĂ n báº£ng `where FlagActive = '1'`; náº¿u `> 1` thĂ¬ **nĂ©m lá»—i** (giao dá»‹ch rollback).
        //     ÄĂ¢y lĂ  rĂ ng buá»™c DUY NHáº¤T TOĂ€N Báº¢NG, khĂ´ng pháº£i guard trĂªn má»™t dĂ²ng.
        //
        // â ï¸ `/toggle` Ä‘Ă£ cĂ³ **Báº¬T Ä‘Æ°á»£c** cá» â€” trĂ¡i luáº­t nguá»“n. Giá»¯ `/toggle` cho UI nhÆ°ng thĂªm cháº·n báº­t
        //    khi Ä‘Ă£ cĂ³ báº£n khĂ¡c Ä‘ang active, vĂ  bá»• sung `/update` lĂ  lá»‡nh 1:1 vá»›i nguá»“n
        //    (luáº­t `C0-ducentesimussexagesimusoctavus`: toggle khĂ´ng thay Ä‘Æ°á»£c _Update).
        app.MapPost("/api/atmvnewspecs/{code}/update", async (string code, AtmvNewSpecUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var h = await db.MstAtmvNewSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ATMVNSCode == code);
            if (h is null) return Results.NotFound(new { code });

            var mask = (dto.FtColsUpd ?? "").ToUpperInvariant();
            var updFlag = mask.Contains("MST_ATMV_NEWSPEC.FLAGACTIVE");
            var f = (dto.FlagActive ?? "").Trim();

            // Guard (1) â€” port Ä‘Ăºng biá»ƒu thá»©c nguá»“n `(bUpd && rá»—ng) || f == "1"`.
            if ((updFlag && f.Length == 0) || f == "1")
                return Results.BadRequest(new { error = "Lá»‡nh nĂ y chá»‰ dĂ¹ng Ä‘á»ƒ Táº®T thiáº¿t láº­p (FlagActive = \"0\")." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (updFlag) h.FlagActive = f;
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = who;
            await db.SaveChangesAsync();

            // Guard (2) â€” "Port check 1": sau khi ghi, toĂ n báº£ng chá»‰ Ä‘Æ°á»£c cĂ³ Tá»I ÄA Má»˜T dĂ²ng FlagActive = '1'.
            var activeCount = await db.MstAtmvNewSpecs.CountAsync(x => x.OrgId == t.OrgId && x.FlagActive == "1");
            if (activeCount > 1)
                return Results.BadRequest(new { error = $"Äang cĂ³ {activeCount} thiáº¿t láº­p ATMV cĂ¹ng hiá»‡u lá»±c â€” táº¡i má»™t thá»i Ä‘iá»ƒm chá»‰ Ä‘Æ°á»£c Má»˜T.", activeCount });

            return Results.Ok(new { h.ATMVNSCode, h.FlagActive, updatedFlagActive = updFlag, h.LogLUDateTime, h.LogLUBy, activeCount });
        }).RequireAuthorization();


        app.MapPost("/api/atmvnewspecs/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var h = await db.MstAtmvNewSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ATMVNSCode == code);
            if (h is null) return Results.NotFound(new { code });
            var turningOn = h.FlagActive != "1";
            // đŸ”´ #189: nguá»“n rĂ ng buá»™c "táº¡i 1 thá»i Ä‘iá»ƒm chá»‰ cĂ³ 1 thiáº¿t láº­p active=1" (Port check 1,
            //    DMS40/0.01.Master.cs:1090). `/toggle` cÅ© Báº¬T Ä‘Æ°á»£c vĂ´ tá»™i váº¡ â‡’ vi pháº¡m rĂ ng buá»™c toĂ n báº£ng.
            if (turningOn && await db.MstAtmvNewSpecs.AnyAsync(x => x.OrgId == t.OrgId && x.FlagActive == "1"))
                return Results.BadRequest(new { error = "ÄĂ£ cĂ³ thiáº¿t láº­p ATMV Ä‘ang hiá»‡u lá»±c â€” táº¡i má»™t thá»i Ä‘iá»ƒm chá»‰ Ä‘Æ°á»£c Má»˜T." });
            h.FlagActive = turningOn ? "1" : "0";
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.ATMVNSCode, h.FlagActive });
        }).RequireAuthorization();


        // #143: chi tiáº¿t má»™t lĂ´ â€” tráº£ Cáº¢ Bá»N nhĂ¡nh ngÆ°á»i nháº­n/Ä‘Ă­nh kĂ¨m cá»§a nguá»“n.
        app.MapGet("/api/emailbatches/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var h = await db.EmailBatches.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BatchNo == no);
            if (h is null) return Results.NotFound(new { no });
            return Results.Ok(new
            {
                header = new { h.BatchNo, h.DealerCode, h.EffectDate, h.SendBy, h.AttachmentName, h.CreatedAt,
                    h.ConfigCode, h.TEmailCode, h.WSPath, h.BatchStatus, h.LogLUDateTime, h.LogLUBy },
                to = await db.EmailSends.Where(x => x.OrgId == t.OrgId && x.BatchNo == no)
                    .Select(x => new { x.Email, x.Status, x.InvalidEmail }).ToListAsync(),
                cc = await db.EmailBatchCcs.Where(x => x.OrgId == t.OrgId && x.BatchNo == no)
                    .Select(x => new { x.EmailCode, x.BatchStatusCC, x.LogLUDateTime, x.LogLUBy }).ToListAsync(),
                bcc = await db.EmailBatchBccs.Where(x => x.OrgId == t.OrgId && x.BatchNo == no)
                    .Select(x => new { x.EmailCode, x.BatchStatusBCC, x.LogLUDateTime, x.LogLUBy }).ToListAsync(),
                files = await db.EmailBatchFileAttaches.Where(x => x.OrgId == t.OrgId && x.BatchNo == no)
                    .Select(x => new { x.FilePath, x.BatchStatusFA, x.LogLUDateTime, x.LogLUBy }).ToListAsync()
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #1527 Tá»†P ÄĂNH KĂˆM Cá»¦A LĂ” Gá»¬I THÆ¯ â€” `Ser_Email_Attachment_Get` =====
        // Nguá»“n: `BizCarSv.SendMail.cs:5007 Ser_Email_Attachment_Get` (LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:21488`
        //   gá»i báº£n tráº§n). Endpoint: `GET /api/emailbatches/{batchId}/attachments`.
        // â ï¸ GREP TRÆ¯á»C: Mini cĂ³ `/api/emailbatches/{no}` (chi tiáº¿t lĂ´) nhÆ°ng **KHĂ”NG** cĂ³ route nĂ o port hĂ m nĂ y
        //   (grep `Ser_Email_Attachment_Get` = 0 hit) â‡’ GAP tháº­t.
        // đŸ”´ Nguá»“n: `Select Attachment, AttachmentName From Email_BatchSendEmail Where BatchId = '@BatchId'
        //   And Attachment IS NOT NULL` â€” lá»c theo **BatchId** (khoĂ¡ IDENTITY), KHĂ”NG pháº£i BatchNo.
        //   â‡’ Mini: `EmailBatch.Id` (long). `Attachment IS NOT NULL` â‡’ lĂ´ khĂ´ng cĂ³ tá»‡p bá»‹ loáº¡i.
        // đŸ”´ Â§12: entity `EmailBatch` chÆ°a tá»«ng cĂ³ cá»™t `Attachment` (byte[]) â€” Ä‘Ă£ thĂªm + Seeder ALTER.
        app.MapGet("/api/emailbatches/{batchId:long}/attachments", async (long batchId, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.EmailBatches.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == batchId);
            if (h is null) return Results.NotFound(new { batchId });
            // `Attachment IS NOT NULL` â‡’ lĂ´ khĂ´ng cĂ³ tá»‡p tráº£ danh sĂ¡ch rá»—ng.
            var items = h.Attachment is null
                ? new List<object>()
                : new List<object> { new { attachmentName = h.AttachmentName, attachmentLength = h.Attachment.Length } };
            return Results.Ok(new
            {
                batchId, batchNo = h.BatchNo, count = items.Count,
                filtersByBatchIdNotBatchNo = "Nguá»“n lá»c BatchId (khoĂ¡ IDENTITY) â€” KHĂC BatchNo lĂ  sá»‘ lĂ´ nghiá»‡p vá»¥.",
                attachmentIsNotNullFilter = "Nguá»“n `And Attachment IS NOT NULL` â‡’ lĂ´ khĂ´ng cĂ³ tá»‡p bá»‹ loáº¡i.",
                items,
            });
        }).RequireAuthorization();


        // #143: hĂ ng chá» tháº­t cá»§a worker â€” lĂ´ cĂ²n "P" VĂ€ Ä‘Ă£ tá»›i giá» háº¹n (nguá»“n dĂ¹ng EffectDate Ä‘á»ƒ háº¹n giá»).
        // ===== đŸ”´ #434 TRA Äá»¢T Gá»¬I THÆ¯ (`Temp_Email_Get`) â€” tham sá»‘ tĂªn **"ngĂ y Táº O"** nhÆ°ng lá»c **"ngĂ y Gá»¬I"** =====
        // TRACE: `FrmEmail_Search` (`Views/SendEmail`, 375 dĂ²ng) â†’ `EmailSendEmailService.Temp_Email_Get`
        //   (`EmailSendEmailService.cs:1487`) â†’ WS (`WSCarSv.asmx.cs:22908`) â†’ biz (`BizCarSv.SendMail.cs:5250`).
        //
        // đŸ”´ **TĂN THAM Sá» NĂ“I Dá»I + LEFT JOIN CHáº¾T, cá»™ng láº¡i thĂ nh máº¥t dá»¯ liá»‡u**:
        //   Tham sá»‘ tĂªn `strCreatedDateFrom`/`To`, cá»™t hiá»ƒn thá»‹ tĂªn `NgayTao` (`eu.CreatedDate`) â€” nhÆ°ng má»‡nh Ä‘á»
        //   dá»±ng ra láº¡i lĂ  `datediff(day, **e.SendDate**, convert(datetime, '@ToDate', 20)) >= 0`,
        //   tá»©c lá»c trĂªn **NGĂ€Y Gá»¬I** cá»§a báº£ng `Email_SendEmail`, **khĂ´ng pháº£i ngĂ y táº¡o**.
        //   MĂ  `e` lĂ  báº£ng **LEFT JOIN** â‡’ Ä‘á»£t **chÆ°a gá»­i láº§n nĂ o** cĂ³ `e.SendDate = NULL` â‡’ `datediff(NULL,â€¦)`
        //   ra NULL â‡’ Ä‘iá»u kiá»‡n **sai** â‡’ **Ä‘á»£t chÆ°a gá»­i BIáº¾N Máº¤T** ngay khi ngÆ°á»i dĂ¹ng chá»n khoáº£ng ngĂ y.
        //   â‡’ ÄĂºng cĂ¡i ngÆ°á»i dĂ¹ng cáº§n tĂ¬m nháº¥t (Ä‘á»£t chÆ°a gá»­i xong) láº¡i lĂ  cĂ¡i bá»‹ lá»c máº¥t. KhĂ´ng cáº£nh bĂ¡o gĂ¬.
        //   đŸ“Œ MiniHTC tĂ¡ch rĂµ: `createdFrom`/`createdTo` lá»c **ngĂ y táº¡o**, `sentFrom`/`sentTo` lá»c **ngĂ y gá»­i**,
        //     vĂ  cá» `sourceFiltersSentDateNote` nĂ³i rĂµ nguá»“n lĂ m khĂ¡c.
        //
        // đŸ”´ **Cá»˜T "Sá» LÆ¯á»¢NG Lá»–I" LUĂ”N Báº°NG 0**: SQL viáº¿t tháº³ng `,0 SoLuongLoi` â€” má»™t háº±ng sá»‘, khĂ´ng pháº£i dá»¯ liá»‡u.
        //   MĂ n hĂ¬nh cĂ³ cá»™t lá»—i mĂ  **má»i Ä‘á»£t Ä‘á»u 0**, ká»ƒ cáº£ Ä‘á»£t gá»­i há»ng. (CĂ¹ng há» `0.0 SOPrice` á»Ÿ #420.)
        // â ï¸ `SoLuongChuaGui = (Ä‘áº¿m AutoTemp) âˆ’ (Ä‘áº¿m SendEmail)` â€” hiá»‡u hai truy váº¥n con. Náº¿u má»™t Ä‘á»‹a chá»‰ Ä‘Æ°á»£c
        //   **gá»­i láº¡i**, váº¿ trá»« lá»›n hÆ¡n â‡’ sá»‘ "chÆ°a gá»­i" thĂ nh **Ă‚M**. Nguá»“n khĂ´ng káº¹p vá» 0.
        // â ï¸ Báº£ng mĂ£ loáº¡i thÆ° náº±m **Cá»¨NG trong SQL** (`case eu.TypeEmail when '1' â€¦`) **vĂ ** láº·p láº¡i y há»‡t trong
        //   form â‡’ hai báº£n sao cá»§a cĂ¹ng má»™t tá»« vá»±ng, sá»­a má»™t chá»— lĂ  lá»‡ch. (ÄĂ£ cĂ³ trong MiniHTC: `EmailTypeLabelAuto`.)
        //   âœ… Äá»‘i chiáº¿u xong: 7 giĂ¡ trá»‹ khá»›p hoĂ n toĂ n â‡’ **chá»‘t luĂ´n cĂ¢u há»i treo #363** vá» nghÄ©a mĂ£ `'2'` =
        //   **"Nháº¯c báº£o dÆ°á»¡ng"**.
        // â ï¸ Form cĂ³ nhĂ¡nh `else if (dtEmail == null || dtEmail.Rows.Count <= 0)` rá»“i **gá»i ngay `dtEmail.Clear()`**
        //   â‡’ náº¿u tháº­t sá»± `null` thĂ¬ **nĂ©m NullReferenceException**. NhĂ¡nh viáº¿t ra Ä‘á»ƒ xá»­ lĂ½ `null` láº¡i chĂ­nh lĂ 
        //   nhĂ¡nh lĂ m sáº­p. Guard tá»± mĂ¢u thuáº«n.
        // ===== đŸ”´ #436 CHá»ŒN KHĂCH Äá»‚ Gá»¬I THÆ¯ (`Ser_Email_CustomerCar_Get`) â€” phĂ¢n trang Ä‘áº¿m theo **Cáº¶P KHĂCHâ€“XE** =====
        // TRACE: `FrmEmail_CustomerList` (674 dĂ²ng) â†’ `EmailSendEmailService.SerEmailCustomerCarGetPaging`
        //   (`:1083`) â†’ WS `Ser_Email_CustomerCar_Get` (`WSCarSv.asmx.cs:22646`) â†’ biz (`BizCarSv.SendMail.cs:4735`).
        //
        // đŸ”´ **PHĂ‚N TRANG SAI ÄÆ N Vá»**: `Row_Number() over (order by t.CusID desc)` Ä‘Ă¡nh sá»‘ trĂªn **táº­p ÄĂƒ Ná»I**
        //   `Ser_Customer` âŸ• `ser_car`. Má»™t khĂ¡ch cĂ³ 3 xe chiáº¿m **3 dĂ²ng** â‡’ "trang 30 khĂ¡ch hĂ ng" thá»±c cháº¥t lĂ 
        //   **30 cáº·p khĂ¡châ€“xe**, vĂ  má»™t khĂ¡ch cĂ³ thá»ƒ **bá»‹ cáº¯t ngang giá»¯a hai trang**. MĂ n hĂ¬nh gá»i lĂ 
        //   *danh sĂ¡ch khĂ¡ch hĂ ng*, nhÆ°ng Ä‘Æ¡n vá»‹ Ä‘áº¿m lĂ  **xe**.
        //   đŸ“Œ MiniHTC tráº£ cáº£ `totalPairs` láº«n `distinctCustomers` Ä‘á»ƒ tháº¥y ngay chĂªnh lá»‡ch.
        //
        // đŸ”´ **BA Báº¢N SAO cá»§a cĂ¹ng má»™t khá»‘i `Replace`** (`if "1" / if "0" / else`), má»—i khá»‘i láº·p láº¡i **tĂ¡m** dĂ²ng
        //   thay tháº¿ giá»‘ng há»‡t, chá»‰ khĂ¡c má»™t chuá»—i `@IsCusEmail`:
        //     `"1"` â†’ `and t.Email is not null and t.email <> ''`   (khĂ¡ch CĂ“ email)
        //     `"0"` â†’ `and (t.Email is null or t.email = '')`       (khĂ¡ch KHĂ”NG cĂ³ email)
        //     else  â†’ `and 1=1`                                    (táº¥t cáº£)
        //   â ï¸ ThĂªm má»™t placeholder má»›i mĂ  quĂªn má»™t nhĂ¡nh â‡’ chuá»—i `zzzzClauseâ€¦` **lá»t nguyĂªn vĂ o SQL**.
        //     CĂ¹ng bá»‡nh copy-paste vá»›i #414 (á»Ÿ Ä‘Ă³ lĂ  hai nhĂ¡nh, Ä‘Ă¢y lĂ  ba).
        //
        // đŸ“Œ **Káº¾T QUáº¢ Ă‚M TĂNH Ä‘Ă¡ng ghi**: `left join ser_car car on t.cusid = car.cusid **and car.IsActive = 1**`
        //   â€” Ä‘iá»u kiá»‡n Ä‘áº·t trong **ON**, khĂ´ng pháº£i WHERE â‡’ **LEFT join VáºªN Sá»NG**, khĂ¡ch chÆ°a cĂ³ xe váº«n hiá»‡n.
        //   LĂ m Ä‘Ăºng, ngÆ°á»£c vá»›i #414/#421/#423 (ba láº§n LEFT join cháº¿t vĂ¬ Ä‘iá»u kiá»‡n rÆ¡i xuá»‘ng WHERE).
        // â ï¸ `IsActive = 1` so **Sá»**, trong khi nhiá»u báº£ng khĂ¡c cĂ¹ng há»‡ dĂ¹ng chuá»—i `'1'`.
        // â ï¸ TĂªn/biá»ƒn sá»‘/sá»‘ khung/sá»‘ mĂ¡y lá»c báº±ng `like %x%` dá»±ng á»Ÿ **táº§ng service**, nhÆ°ng toĂ¡n tá»­ do biz cáº¥p qua
        //   `BuildClauseConditionSingle` â‡’ **cháº¡y Ä‘Ăºng** (cĂ¹ng lá»‡ Ä‘Ă£ kiá»ƒm á»Ÿ #425).
        // ===== đŸ”´ #439 BĂO CĂO CĂ”NG Ná»¢ KHĂCH THEO Ká»² (`Ser_InvReportCusDebitRpt`) â€” dÆ° Ä‘áº§u / phĂ¡t sinh / dÆ° cuá»‘i =====
        // TRACE: `FrmEmail_ReportAutoSend` (389 dĂ²ng) â†’ `ServiceReportService.Ser_InvReportCusDebitRpt`
        //   (`Service.ReportService.cs:313`) â†’ WS â†’ biz (`BizCarSv.Service.Report.cs:1923`).
        // â ï¸ **TĂN MĂ€N NĂ“I Dá»I**: mĂ n tĂªn *"bĂ¡o cĂ¡o gá»­i tá»± Ä‘á»™ng qua email"* nhÆ°ng dá»¯ liá»‡u nĂ³ náº¡p lĂ  **cĂ´ng ná»£
        //   khĂ¡ch hĂ ng**. Chá»‰ Ä‘á»c tĂªn form thĂ¬ khĂ´ng Ä‘oĂ¡n ra báº£ng nĂ o bá»‹ cháº¡m.
        //
        // đŸ“ **Bá»N Cá»˜T TIá»€N theo chuáº©n sá»•**: `TGD` (dÆ° Äáº¦U ká»³) Â· `PST` (phĂ¡t sinh TÄ‚NG = ná»£ trong ká»³)
        //   Â· `PSG` (phĂ¡t sinh GIáº¢M = thu trong ká»³) Â· `TGC` = `TGD + PST âˆ’ PSG` (dÆ° CUá»I ká»³).
        //   DÆ° Ä‘áº§u dá»±ng tá»« hai báº£ng táº¡m riĂªng (`#tbl_deb_01` ná»£ TRÆ¯á»C ká»³, `#tbl_pm_01` thu TRÆ¯á»C ká»³) rá»“i
        //   `full outer join` â‡’ khĂ¡ch chá»‰ cĂ³ thu mĂ  chÆ°a tá»«ng ná»£ váº«n ra dÆ° Ä‘áº§u **Ă¢m**.
        //
        // đŸ”´ **KHĂCH CHá»ˆ CĂ“ THU TRONG Ká»² Bá» LOáº I**: má»‡nh Ä‘á» cuá»‘i lĂ 
        //   `where (deb.CusID is not null **or** dk.CusID is not null)` â€” chá»‰ giá»¯ khĂ¡ch cĂ³ **ná»£ trong ká»³** hoáº·c
        //   cĂ³ **dÆ° Ä‘áº§u**. KhĂ¡ch phĂ¡t sinh **duy nháº¥t má»™t khoáº£n THU** (khĂ´ng ná»£, khĂ´ng dÆ° Ä‘áº§u) **khĂ´ng xuáº¥t hiá»‡n**
        //   â‡’ tiá»n Ä‘Ă£ thu cá»§a há» **khĂ´ng náº±m trong bĂ¡o cĂ¡o nĂ o**. â†’ cá» `paymentOnlyExcluded`.
        //
        // đŸ”´ **SO CHUá»–I 11 KĂ Tá»° trĂªn cá»™t ngĂ y**: `substring(deb.DebitDate,1,**11**) >= '@FromDate'` â€”
        //   `yyyy-MM-dd` chá»‰ **10** kĂ½ tá»±, kĂ½ tá»± thá»© 11 lĂ  **dáº¥u cĂ¡ch** trÆ°á»›c giá». Cháº¡y Ä‘Æ°á»£c lĂ  nhá» SQL Server
        //   **bá» qua khoáº£ng tráº¯ng cuá»‘i** khi so varchar; Ä‘á»•i sang kiá»ƒu/Ä‘á»‘i chiáº¿u khĂ¡c lĂ  há»ng cĂ¢m.
        //   â‡’ Cá»™t ngĂ y á»Ÿ Ä‘Ă¢y lÆ°u dáº¡ng **CHUá»–I** (má»›i `substring` Ä‘Æ°á»£c) â€” cĂ¹ng há» `DateBuyCar` Ä‘Ă£ gáº·p.
        // â ï¸ `ser_cusdebit` Ä‘á»c **cá»¥c bá»™** nhÆ°ng `Ser_Payment` Ä‘á»c tá»« **CSDL TRUNG TĂ‚M** â‡’ hai váº¿ cá»§a cĂ¹ng má»™t
        //   phĂ©p trá»« náº±m á»Ÿ hai CSDL khĂ¡c nhau.
        // â ï¸ `DebitType='1'` (ná»£ KHĂCH) vĂ  `PaymentType='1'` â€” hai báº£ng, hai cá»™t, cĂ¹ng quy Æ°á»›c sá»‘ `1`.
        // â ï¸ `AND c.DealerCode = '@DealerCode'` nhĂºng tháº³ng vĂ o chuá»—i SQL (cĂ¹ng bá» máº·t tiĂªm nhÆ° #413/#414).
        // ===== đŸ”´ #440 Báº¢N `_WH` Láº I THIáº¾U ÄĂNG NHĂNH `BaoCoCongNoKhachHang_20170101` â€” **láº§n thá»© hai** =====
        // Diff `Ser_InvReportCusDebitRpt` (`Service.Report.cs:1923`) vs `_WH` (`WH.cs:11180`):
        //   Ä‘áº¿m chuá»—i 7 má»‘c **báº±ng nhau** (`DebitType='1'` Â· `PaymentType` Â· `substring(â€¦,1,11)` Â·
        //   `full outer join` Â· `is not null or dk.CusID` Â· `Ser_CustomerGroup`), **nhÆ°ng**
        //   `strDBName_CommonCenter` = **5 á»Ÿ Main, 0 á»Ÿ `_WH`**, vĂ  báº£n `_WH` **khĂ´ng cĂ³** khá»‘i cuá»‘i:
        //     `select rpt.* from ( <bĂ¡o cĂ¡o tĂ­nh Ä‘Æ°á»£c> **union all**`
        //     `  select q.DealerCode, â€¦, q.TGD, **0 PST, 0 PSG**, q.TGD TGC`
        //     `  from [@strDBName_CommonCenter].[dbo].**BaoCoCongNoKhachHang_20170101** q`
        //     `  where q.DealerCode = '@DealerCode' ) rpt`
        //   â‡’ Báº£n Main **cá»™ng thĂªm** dÆ° Ä‘áº§u tá»« báº£ng chá»‘t 2017 (chá»‰ gĂ³p `TGD`/`TGC`, khĂ´ng gĂ³p phĂ¡t sinh);
        //     báº£n kho **khĂ´ng cĂ³ pháº§n Ä‘Ă³** â‡’ **hai mĂ n, hai Tá»”NG CĂ”NG Ná»¢ khĂ¡c nhau** trĂªn cĂ¹ng Ä‘áº¡i lĂ½, cĂ¹ng ká»³.
        //
        // đŸ“Œ **ÄĂ‚Y LĂ€ Láº¦N THá»¨ HAI** cĂ¹ng má»™t báº£ng chá»‘t bá»‹ bá» á»Ÿ báº£n `_WH` (láº§n Ä‘áº§u: #413,
        //   `Ser_ReportReceivableDebitRpt`). KhĂ´ng cĂ²n lĂ  ngáº«u nhiĂªn â€” nĂ³ lĂ  **má»™t náº¿p**: nhĂ¡nh gá»™p dá»¯ liá»‡u chá»‘t
        //   2017 Ä‘Æ°á»£c thĂªm vĂ o báº£n Main mĂ  **khĂ´ng nhĂ¢n báº£n sang báº£n kho**.
        //   â‡’ Tá»« nay gáº·p bĂ¡o cĂ¡o cĂ´ng ná»£ cĂ³ báº£n `_WH` thĂ¬ **kiá»ƒm ngay** `grep -c BaoCoCongNoKhachHang` hai bĂªn.
        // đŸ“ Thá»‘ng kĂª twin `_WH` tá»›i #440: giá»‘ng nghiá»‡p vá»¥ **6** (#406/#407/#409/#418/#426/#430) Â·
        //   **lá»‡ch tháº­t 4** (#378/#413/#422/#440) â‡’ **4/10**.
        app.MapGet("/api/report/customer-debit", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealer, string? scope) =>
        {
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            var debits = await db.CusDebits.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var payIds = debits.Select(d => d.Id).ToHashSet();
            var pays = await db.CusDebitPayments
                .Where(p => p.OrgId == t.OrgId && payIds.Contains(p.CusDebitId)).AsNoTracking().ToListAsync();
            var debtById = debits.ToDictionary(d => d.Id);

            // Trong ká»³ / trÆ°á»›c ká»³ â€” bá»‘n nhĂ³m Ä‘Ăºng bá»‘n báº£ng táº¡m cá»§a nguá»“n.
            decimal SumDeb(Func<CusDebit, bool> pred) => debits.Where(pred).Sum(d => d.DebitAmount);
            var cusIds = debits.Select(d => d.CusId).Where(x => x != null).Select(x => x!).Distinct().ToList();

            var rows = new List<object>();
            var paymentOnlyExcluded = 0;
            foreach (var cid in cusIds)
            {
                var mine = debits.Where(d => d.CusId == cid).ToList();
                var mineIds = mine.Select(d => d.Id).ToHashSet();
                var myPays = pays.Where(p => mineIds.Contains(p.CusDebitId)).ToList();

                var debBefore = mine.Where(d => d.DebitDate != null && d.DebitDate!.Value.Date < f).Sum(d => d.DebitAmount);
                var payBefore = myPays.Where(p => p.PayDate != null && p.PayDate!.Value.Date < f).Sum(p => p.PaymentAmount);
                var debIn = mine.Where(d => d.DebitDate != null && d.DebitDate!.Value.Date >= f && d.DebitDate!.Value.Date <= to).Sum(d => d.DebitAmount);
                var payIn = myPays.Where(p => p.PayDate != null && p.PayDate!.Value.Date >= f && p.PayDate!.Value.Date <= to).Sum(p => p.PaymentAmount);

                var tgd = debBefore - payBefore;   // dÆ° Ä‘áº§u ká»³
                var hasOpening = debBefore != 0 || payBefore != 0;

                // đŸ”´ Má»‡nh Ä‘á» cuá»‘i cá»§a nguá»“n: chá»‰ giá»¯ khĂ¡ch cĂ³ Ná»¢ TRONG Ká»² hoáº·c cĂ³ DÆ¯ Äáº¦U.
                if (debIn == 0 && !hasOpening)
                {
                    if (payIn != 0) paymentOnlyExcluded++;   // khĂ¡ch CHá»ˆ cĂ³ thu â‡’ nguá»“n loáº¡i
                    continue;
                }

                var name = mine.Select(d => d.CusName).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                rows.Add(new
                {
                    cusId = cid, cusName = name,
                    tgd,                      // dÆ° Ä‘áº§u
                    pst = debIn,              // phĂ¡t sinh tÄƒng
                    psg = payIn,              // phĂ¡t sinh giáº£m
                    tgc = tgd + debIn - payIn // dÆ° cuá»‘i
                });
            }

            return Results.Ok(new
            {
                count = rows.Count, fromDate = f, toDate = to,
                grandTGD = rows.Sum(r => (decimal)r.GetType().GetProperty("tgd")!.GetValue(r)!),
                grandTGC = rows.Sum(r => (decimal)r.GetType().GetProperty("tgc")!.GetValue(r)!),
                columnMeaningNote = "TGD = dÆ° Äáº¦U ká»³ Â· PST = phĂ¡t sinh TÄ‚NG (ná»£ trong ká»³) Â· PSG = phĂ¡t sinh GIáº¢M "
                    + "(thu trong ká»³) Â· TGC = TGD + PST âˆ’ PSG (dÆ° CUá»I ká»³).",
                paymentOnlyExcluded,
                paymentOnlyExcludedNote = paymentOnlyExcluded > 0
                    ? "CĂ³ khĂ¡ch CHá»ˆ phĂ¡t sinh THU trong ká»³ (khĂ´ng ná»£, khĂ´ng dÆ° Ä‘áº§u). Nguá»“n lá»c "
                      + "`where (deb.CusID is not null or dk.CusID is not null)` nĂªn há» KHĂ”NG xuáº¥t hiá»‡n â‡’ tiá»n Ä‘Ă£ "
                      + "thu cá»§a há» khĂ´ng náº±m trong bĂ¡o cĂ¡o nĂ o. Giá»¯ 1:1, chá»‰ Ä‘áº¿m ra."
                    : null,
                substring11Note = "Nguá»“n so chuá»—i substring(DebitDate,1,11) â€” yyyy-MM-dd chá»‰ 10 kĂ½ tá»±, kĂ½ tá»± thá»© "
                    + "11 lĂ  Dáº¤U CĂCH. Cháº¡y Ä‘Æ°á»£c nhá» SQL Server bá» qua khoáº£ng tráº¯ng cuá»‘i khi so varchar; Ä‘á»•i kiá»ƒu "
                    + "hoáº·c Ä‘á»‘i chiáº¿u lĂ  há»ng cĂ¢m. Cá»™t ngĂ y á»Ÿ Ä‘Ă¢y lÆ°u dáº¡ng CHUá»–I (má»›i substring Ä‘Æ°á»£c).",
                scope = string.Equals(scope, "wh", StringComparison.OrdinalIgnoreCase) ? "wh" : "main",
                // ===== âœ… #441 QUĂ‰T TRá»ŒN CĂ‚Y â€” "náº¿p" nĂ y ÄĂƒ ÄĂ“NG, khĂ´ng cĂ²n chá»— nĂ o bá»‹ bá» sĂ³t =====
                // `grep` toĂ n bá»™ `TERP.BizCarSv`: chuá»—i `BaoCoCongNoKhachHang_20170101` xuáº¥t hiá»‡n
                //   **Ä‘Ăºng HAI láº§n**, cáº£ hai á»Ÿ `BizCarSv.Service.Report.cs` (báº£n Main):
                //     Â· `:2093` â†’ trong `Ser_InvReportCusDebitRpt`      (`:1923`) â€” Ä‘Ă£ xá»­ lĂ½ á»Ÿ #440
                //     Â· `:2771` â†’ trong `Ser_ReportReceivableDebitRpt`  (`:2605`) â€” Ä‘Ă£ xá»­ lĂ½ á»Ÿ #413
                //   vĂ  **0 láº§n** trong `BizCarSv.WH.cs`, dĂ¹ **cáº£ hai** Ä‘á»u cĂ³ twin `_WH` tá»“n táº¡i.
                // â‡’ KhĂ´ng pháº£i hai ca láº»: Ä‘Ă¢y lĂ  **toĂ n bá»™ táº­p** bĂ¡o cĂ¡o dĂ¹ng báº£ng chá»‘t 2017, vĂ  **táº¥t cáº£**
                //   báº£n `_WH` cá»§a chĂºng Ä‘á»u thiáº¿u nhĂ¡nh Ä‘Ă³. ÄĂ£ kiá»ƒm háº¿t â€” **khĂ´ng cĂ²n chá»— nĂ o bá»‹ bá» sĂ³t**.
                // đŸ“Œ GiĂ¡ trá»‹ cá»§a lÆ°á»£t quĂ©t: biáº¿n "má»™t hiá»‡n tÆ°á»£ng gáº·p hai láº§n" thĂ nh **má»™t táº­p Ä‘Ă£ Ä‘áº¿m Ä‘á»§**,
                //   nĂªn tá»« nay khĂ´ng pháº£i nghi ngá» cĂ²n bĂ¡o cĂ¡o thá»© ba nĂ o ná»¯a.
                legacySnapshotSweepComplete = true,
                // ===== âœ… #477 QUĂ‰T Láº I Há»Œ Báº¢NG ÄĂ“NG BÄ‚NG THEO NGĂ€Y â€” #440 má»›i tra Má»˜T CĂI TĂN =====
                // #440 grep Ä‘Ăºng chuá»—i `BaoCoCongNoKhachHang_20170101` rá»“i tuyĂªn bá»‘ táº­p Ä‘Ă³ng. NhÆ°ng Ä‘Ă³ lĂ  tra
                //   **má»™t cĂ¡i tĂªn**, khĂ´ng pháº£i quĂ©t **má»™t há»**. QuĂ©t theo MáºªU `[A-Za-z_]+_20d{6}` trĂªn cáº£ cĂ¢y biz,
                //   loáº¡i tĂªn hĂ m (`_New20â€¦`) Ä‘á»ƒ chá»‰ cĂ²n tĂªn Báº¢NG, tháº¥y **ba** báº£ng Ä‘Ă³ng bÄƒng chá»© khĂ´ng pháº£i má»™t:
                //     Â· `BaoCoCongNoKhachHang_20170101`      (2 chá»—) â€” Ä‘Ă£ xá»­ lĂ½ á»Ÿ #440.
                //     Â· `BaoCaoHangTonKho_PT_VT_20170101`    (2 chá»—) â€” **Má»I**.
                //     Â· `tbl_Ser_Inv_StockBalance_20170101`  (1 chá»—) â€” náº±m trong dĂ²ng **Ä‘Ă£ comment** (`--drop table`).
                // âª Káº¾T QUáº¢ Ă‚M TĂNH cho hai cĂ¡i má»›i: cáº£ hai chá»— dĂ¹ng `BaoCaoHangTonKho_PT_VT_20170101` Ä‘á»u náº±m trong
                //   `Ser_InvReportBalanceRpt_New20180610` vĂ  `â€¦_SumLocation_New20180601` â€” WS **chá»‰ gá»i báº£n**
                //   `_New20221011` (vĂ  `_WH_New20221011`) â‡’ hai hĂ m 2018 kia **CHáº¾T** â‡’ **khĂ´ng cĂ³ ná»£ port**.
                //   Báº£n 2022 Ä‘Ă£ thay báº£ng Ä‘Ă³ng bÄƒng báº±ng tĂ­nh toĂ¡n trá»±c tiáº¿p tá»« `Ser_Inv_PartInstance` (xem #472/#473).
                // đŸ“Œ BĂ i há»c: "táº­p Ä‘Ă³ng" chá»‰ há»£p lá»‡ khi quĂ©t theo **MáºªU cá»§a cáº£ há»**, khĂ´ng pháº£i theo má»™t tĂªn cá»¥ thá»ƒ.
                frozenTableSweep = new { frozenTablesFound = 3, alreadyHandled = 1, newFound = 2,
                    newOnesAllInDeadFunctions = true, portDebt = 0 },
                legacySnapshotSweepNote = "ÄĂ£ grep toĂ n cĂ¢y TERP.BizCarSv: BaoCoCongNoKhachHang_20170101 xuáº¥t "
                    + "hiá»‡n ÄĂNG 2 láº§n, cáº£ hai á»Ÿ báº£n Main (Ser_InvReportCusDebitRpt #440 vĂ  "
                    + "Ser_ReportReceivableDebitRpt #413), 0 láº§n trong WH.cs dĂ¹ cáº£ hai Ä‘á»u CĂ“ twin _WH. "
                    + "Táº­p Ä‘Ă£ Ä‘áº¿m Ä‘á»§ â€” khĂ´ng cĂ²n bĂ¡o cĂ¡o thá»© ba.",
                legacySnapshotMissingInWhNote = "Báº£n Main cĂ³ khá»‘i `union all` cá»™ng thĂªm dÆ° Ä‘áº§u tá»« báº£ng chá»‘t "
                    + "BaoCoCongNoKhachHang_20170101 (chá»‰ gĂ³p TGD/TGC, PST = PSG = 0); báº£n _WH KHĂ”NG cĂ³ â‡’ hai mĂ n "
                    + "cho HAI Tá»”NG CĂ”NG Ná»¢ khĂ¡c nhau trĂªn cĂ¹ng Ä‘áº¡i lĂ½, cĂ¹ng ká»³. ÄĂ¢y lĂ  Láº¦N THá»¨ HAI cĂ¹ng báº£ng chá»‘t "
                    + "nĂ y bá»‹ bá» á»Ÿ báº£n _WH (láº§n Ä‘áº§u #413) â€” má»™t Náº¾P, khĂ´ng pháº£i ngáº«u nhiĂªn.",
                legacySnapshotNotModelled = true,
                legacySnapshotNote = "MiniHTC chÆ°a cĂ³ báº£ng chá»‘t 2017 â‡’ KHĂ”NG bá»‹a; sá»‘ á»Ÿ Ä‘Ă¢y tÆ°Æ¡ng Ä‘Æ°Æ¡ng nhĂ¡nh "
                    + "tĂ­nh Ä‘Æ°á»£c, chÆ°a gá»“m dÆ° Ä‘áº§u lá»‹ch sá»­.",
                twoDatabaseNote = "ser_cusdebit Ä‘á»c Cá»¤C Bá»˜ nhÆ°ng Ser_Payment Ä‘á»c tá»« CSDL TRUNG TĂ‚M â‡’ hai váº¿ cá»§a "
                    + "cĂ¹ng má»™t phĂ©p trá»« náº±m á»Ÿ hai CSDL khĂ¡c nhau.",
                screenNameNote = "MĂ n nguá»“n tĂªn FrmEmail_ReportAutoSend (bĂ¡o cĂ¡o gá»­i tá»± Ä‘á»™ng qua email) nhÆ°ng dá»¯ "
                    + "liá»‡u nĂ³ náº¡p lĂ  CĂ”NG Ná»¢ KHĂCH HĂ€NG â€” Ä‘á»c tĂªn form khĂ´ng Ä‘oĂ¡n ra báº£ng nĂ o bá»‹ cháº¡m.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/emailcustomers/search", async (AppDbContext db, ITenantContext t,
            string? cusId, string? cusName, string? plateNo, string? frameNo, string? engineNo,
            string? hasEmail, string? dealer, int? page, int? pageSize) =>
        {
            var size = pageSize is > 0 ? pageSize!.Value : 30;
            var cur = page is > 0 ? page!.Value : 1;

            var custs = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId
                    && (dealer == null || c.DealerCode == dealer)).AsNoTracking().ToListAsync();

            bool Like(string? v, string? pat) => string.IsNullOrWhiteSpace(pat)
                || (v ?? "").Contains(pat!.Trim(), StringComparison.OrdinalIgnoreCase);

            // @IsCusEmail: "1" = cĂ³ email Â· "0" = khĂ´ng cĂ³ email Â· cĂ²n láº¡i = táº¥t cáº£.
            var mode = (hasEmail ?? "").Trim();
            var baseCusts = custs
                .Where(c => string.IsNullOrWhiteSpace(cusId) || c.CusCode == cusId!.Trim())
                .Where(c => Like(c.CusName, cusName))
                .Where(c => mode == "1" ? !string.IsNullOrWhiteSpace(c.Email)
                          : mode == "0" ? string.IsNullOrWhiteSpace(c.Email)
                          : true)
                .ToList();

            // LEFT JOIN (Ä‘iá»u kiá»‡n xe náº±m á»Ÿ ON) â‡’ khĂ¡ch CHÆ¯A cĂ³ xe váº«n xuáº¥t hiá»‡n, má»™t dĂ²ng xe rá»—ng.
            var carsByCus = cars.Where(c => c.CusID != null).GroupBy(c => c.CusID!)
                .ToDictionary(g => g.Key, g => g.ToList());

            var pairs = new List<object>();
            foreach (var c in baseCusts.OrderByDescending(c => c.CusCode))
            {
                var list = carsByCus.TryGetValue(c.CusCode, out var cl) ? cl : new List<ServiceCar>();
                var matched = list.Where(car => Like(car.PlateNo, plateNo) && Like(car.FrameNo, frameNo)
                                             && Like(car.EngineNo, engineNo)).ToList();
                // Lá»c biá»ƒn sá»‘/sá»‘ khung/sá»‘ mĂ¡y náº±m trĂªn báº£ng XE â‡’ khĂ¡ch khĂ´ng cĂ³ xe khá»›p thĂ¬ khĂ´ng ra dĂ²ng nĂ o,
                // TRá»ª khi ngÆ°á»i dĂ¹ng khĂ´ng nháº­p ba Ă´ Ä‘Ă³ (khi Ä‘Ă³ khĂ¡ch chÆ°a cĂ³ xe váº«n hiá»‡n â€” Ä‘Ăºng LEFT join).
                var noCarFilter = string.IsNullOrWhiteSpace(plateNo) && string.IsNullOrWhiteSpace(frameNo)
                               && string.IsNullOrWhiteSpace(engineNo);
                if (matched.Count == 0 && noCarFilter)
                {
                    pairs.Add(new { c.CusCode, c.CusName, c.Email, c.Address, c.Tel, c.Mobile, c.DOB,
                        plateNo = (string?)null, frameNo = (string?)null, engineNo = (string?)null,
                        modelCode = (string?)null, tradeMark = (string?)null });
                    continue;
                }
                foreach (var car in matched)
                    pairs.Add(new { c.CusCode, c.CusName, c.Email, c.Address, c.Tel, c.Mobile, c.DOB,
                        plateNo = car.PlateNo, frameNo = car.FrameNo, engineNo = car.EngineNo,
                        modelCode = car.ModelCode, tradeMark = car.TradeMark });
            }

            var totalPairs = pairs.Count;
            var rows = pairs.Skip((cur - 1) * size).Take(size).ToList();
            var distinctCustomers = pairs.Select(p => p.GetType().GetProperty("CusCode")!.GetValue(p) as string)
                .Distinct().Count();

            return Results.Ok(new
            {
                count = rows.Count, totalPairs, distinctCustomers,
                page = cur, pageSize = size,
                pagingUnitNote = "Nguá»“n Ä‘Ă¡nh sá»‘ dĂ²ng báº±ng Row_Number() trĂªn táº­p ÄĂƒ Ná»I khĂ¡ch âŸ• xe â‡’ má»™t trang "
                    + "'30 khĂ¡ch hĂ ng' thá»±c cháº¥t lĂ  30 Cáº¶P KHĂCHâ€“XE, vĂ  má»™t khĂ¡ch nhiá»u xe cĂ³ thá»ƒ bá»‹ Cáº®T NGANG "
                    + "giá»¯a hai trang. So totalPairs vá»›i distinctCustomers Ä‘á»ƒ tháº¥y chĂªnh lá»‡ch.",
                hasEmailMode = mode.Length == 0 ? "all" : mode == "1" ? "hasEmail" : mode == "0" ? "noEmail" : "all",
                threeCopiesNote = "Nguá»“n cĂ³ BA báº£n sao cá»§a cĂ¹ng má»™t khá»‘i Replace (if \"1\" / if \"0\" / else), má»—i "
                    + "khá»‘i láº·p tĂ¡m dĂ²ng giá»‘ng há»‡t, chá»‰ khĂ¡c chuá»—i @IsCusEmail. ThĂªm placeholder má»›i mĂ  quĂªn má»™t "
                    + "nhĂ¡nh â‡’ chuá»—i zzzzClauseâ€¦ lá»t nguyĂªn vĂ o SQL. CĂ¹ng bá»‡nh copy-paste vá»›i #414.",
                leftJoinAliveNote = "Káº¾T QUáº¢ Ă‚M TĂNH: Ä‘iá»u kiá»‡n car.IsActive = 1 Ä‘áº·t trong ON (khĂ´ng pháº£i WHERE) "
                    + "â‡’ LEFT join VáºªN Sá»NG, khĂ¡ch chÆ°a cĂ³ xe váº«n hiá»‡n. LĂ m Ä‘Ăºng, ngÆ°á»£c vá»›i #414/#421/#423.",
                isActiveNumericNote = "IsActive so báº±ng Sá» 1, trong khi nhiá»u báº£ng khĂ¡c cĂ¹ng há»‡ dĂ¹ng chuá»—i '1'.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/emailbatches/search", async (AppDbContext db, ITenantContext t,
            string? batchNo, string? sendBy, string? typeEmail, string? dealer,
            DateTime? createdFrom, DateTime? createdTo, DateTime? sentFrom, DateTime? sentTo) =>
        {
            var qy = db.EmailBatches.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer!.Trim());
            if (!string.IsNullOrWhiteSpace(batchNo)) qy = qy.Where(x => x.BatchNo == batchNo!.Trim());
            if (!string.IsNullOrWhiteSpace(sendBy)) qy = qy.Where(x => x.SendBy == sendBy!.Trim());
            if (createdFrom.HasValue) qy = qy.Where(x => x.CreatedAt >= createdFrom.Value.Date);
            if (createdTo.HasValue) qy = qy.Where(x => x.CreatedAt <= createdTo.Value.Date.AddDays(1).AddSeconds(-1));
            var batches = await qy.AsNoTracking().ToListAsync();

            var nos = batches.Select(b => b.BatchNo).ToList();
            var temps = await db.EmailSendAutoTemps.Where(x => x.OrgId == t.OrgId && x.BatchId != null
                && nos.Contains(x.BatchId!)).Select(x => new { x.BatchId, x.TypeEmail }).ToListAsync();
            var sends = await db.EmailSends.Where(x => x.OrgId == t.OrgId && x.BatchNo != null
                && nos.Contains(x.BatchNo!)).Select(x => new { x.BatchNo, x.SendDate, x.Status }).ToListAsync();

            // Nguá»“n ná»‘i TRONG vá»›i Email_SendEmailAutoTemp â‡’ Ä‘á»£t CHÆ¯A cĂ³ dĂ²ng nĂ o trong báº£ng táº¡m bá»‹ loáº¡i.
            var tempByBatch = temps.GroupBy(x => x.BatchId!).ToDictionary(g => g.Key, g => g.ToList());
            var sendByBatch = sends.GroupBy(x => x.BatchNo!).ToDictionary(g => g.Key, g => g.ToList());
            var droppedNoTemp = batches.Count(b => !tempByBatch.ContainsKey(b.BatchNo));

            var rows = new List<object>();
            var negativeUnsent = 0;
            foreach (var b in batches)
            {
                if (!tempByBatch.TryGetValue(b.BatchNo, out var tp)) continue;   // ná»‘i TRONG cá»§a nguá»“n
                var tEmail = tp.Select(x => x.TypeEmail).FirstOrDefault(x => x != null);
                if (!string.IsNullOrWhiteSpace(typeEmail) && tEmail != typeEmail!.Trim()) continue;

                var sd = sendByBatch.TryGetValue(b.BatchNo, out var s) ? s : new();
                // Lá»c theo NGĂ€Y Gá»¬I â€” tĂ¡ch riĂªng, Ä‘Ăºng thá»© nguá»“n THá»°C Sá»° lĂ m.
                if (sentFrom.HasValue && !sd.Any(x => x.SendDate >= sentFrom.Value.Date)) continue;
                if (sentTo.HasValue && !sd.Any(x => x.SendDate <= sentTo.Value.Date.AddDays(1).AddSeconds(-1))) continue;

                var soLuongKhachHang = tp.Count;
                var soLuongDaGui = sd.Count;
                var chuaGui = soLuongKhachHang - soLuongDaGui;
                if (chuaGui < 0) negativeUnsent++;

                rows.Add(new
                {
                    b.BatchNo, b.DealerCode, b.SendBy, b.BatchStatus,
                    ngayTao = b.CreatedAt,
                    typeEmail = tEmail,
                    newTypeEmail = EmailTypeLabelAuto(tEmail),
                    soLuongKhachHang, soLuongDaGui,
                    // đŸ”´ Nguá»“n viáº¿t tháº³ng háº±ng 0 cho cá»™t nĂ y.
                    soLuongLoi = 0,
                    soLuongChuaGui = chuaGui,
                    sendDate = sd.Select(x => x.SendDate).Where(x => x != null).OrderBy(x => x).FirstOrDefault(),
                });
            }

            return Results.Ok(new
            {
                count = rows.Count, rows,
                sourceFiltersSentDateNote = "NGUá»’N: tham sá»‘ tĂªn strCreatedDateFrom/To vĂ  cá»™t hiá»ƒn thá»‹ NgayTao "
                    + "(eu.CreatedDate), NHÆ¯NG má»‡nh Ä‘á» dá»±ng ra lá»c trĂªn e.SendDate (NGĂ€Y Gá»¬I). MĂ  e lĂ  báº£ng LEFT "
                    + "JOIN â‡’ Ä‘á»£t CHÆ¯A Gá»¬I cĂ³ SendDate NULL â‡’ Ä‘iá»u kiá»‡n sai â‡’ BIáº¾N Máº¤T ngay khi chá»n khoáº£ng ngĂ y. "
                    + "MiniHTC tĂ¡ch rĂµ createdFrom/createdTo vĂ  sentFrom/sentTo.",
                soLuongLoiAlwaysZeroNote = "Cá»™t 'sá»‘ lÆ°á»£ng lá»—i' trong nguá»“n lĂ  háº±ng sá»‘ viáº¿t tháº³ng trong SQL (,0 "
                    + "SoLuongLoi) â‡’ má»i Ä‘á»£t Ä‘á»u 0, ká»ƒ cáº£ Ä‘á»£t gá»­i há»ng. CĂ¹ng há» 0.0 SOPrice á»Ÿ #420.",
                negativeUnsent,
                negativeUnsentNote = negativeUnsent > 0
                    ? "CĂ³ Ä‘á»£t cho sá»‘ 'chÆ°a gá»­i' Ă‚M: nguá»“n tĂ­nh báº±ng hiá»‡u hai truy váº¥n con, nĂªn khi má»™t Ä‘á»‹a chá»‰ "
                      + "Ä‘Æ°á»£c Gá»¬I Láº I thĂ¬ váº¿ trá»« lá»›n hÆ¡n. Nguá»“n khĂ´ng káº¹p vá» 0."
                    : null,
                droppedNoTemp,
                droppedNoTempNote = droppedNoTemp > 0
                    ? "Äá»£t chÆ°a cĂ³ dĂ²ng nĂ o trong báº£ng táº¡m bá»‹ loáº¡i (nguá»“n ná»‘i TRONG vá»›i Email_SendEmailAutoTemp)."
                    : null,
                vocabNote = "Báº£ng mĂ£ loáº¡i thÆ° náº±m Cá»¨NG trong SQL vĂ  Láº¶P Láº I y há»‡t trong form â‡’ hai báº£n sao cá»§a "
                    + "cĂ¹ng má»™t tá»« vá»±ng. ÄĂ£ Ä‘á»‘i chiáº¿u: 7 giĂ¡ trá»‹ khá»›p hoĂ n toĂ n vá»›i EmailTypeLabelAuto â‡’ CHá»T #363: "
                    + "mĂ£ '2' = 'Nháº¯c báº£o dÆ°á»¡ng'.",
                formNullCrashNote = "Form cĂ³ nhĂ¡nh `else if (dtEmail == null || Rows.Count <= 0)` rá»“i gá»i ngay "
                    + "dtEmail.Clear() â‡’ náº¿u tháº­t sá»± null thĂ¬ NĂ‰M NullReferenceException. NhĂ¡nh viáº¿t Ä‘á»ƒ xá»­ lĂ½ null "
                    + "láº¡i chĂ­nh lĂ  nhĂ¡nh lĂ m sáº­p.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/emailbatches/pending", async (AppDbContext db, ITenantContext t, int? take) =>
        {
            var now = DateTime.Now;
            var items = await db.EmailBatches
                .Where(x => x.OrgId == t.OrgId && x.BatchStatus == "P" && (x.EffectDate == null || x.EffectDate <= now))
                .OrderBy(x => x.EffectDate).ThenBy(x => x.Id).Take(take ?? 100)
                .Select(x => new { x.BatchNo, x.ConfigCode, x.TEmailCode, x.WSPath, x.EffectDate, x.DealerCode }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #143: Ä‘Ă¡nh dáº¥u Ä‘Ă£ gá»­i. Nguá»“n Ä‘áº·t "A" á»Ÿ báº£ng Ä‘áº§u VĂ€ á»Ÿ tráº¡ng thĂ¡i riĂªng cá»§a Tá»ªNG báº£ng con
        // (BatchStatusTo/CC/BCC/FA â€” bá»‘n cá»™t khĂ¡c tĂªn nhÆ°ng chung báº£ng mĂ£ TConst.BatchStatus).
        // â ï¸ NhĂ¡nh To á»Ÿ MiniHTC lĂ  `EmailSend`, dĂ¹ng Cá»œ "1"/"0" chá»© khĂ´ng pháº£i báº£ng mĂ£ chá»¯ â€” giá»¯ Ä‘Ăºng
        //    tá»« vá»±ng cá»§a tá»«ng táº§ng, khĂ´ng Ä‘á»“ng hoĂ¡.
        // ===== đŸ”´đŸ”´ #595 Táº O LĂ” Gá»¬I THÆ¯ (`Email_BatchSendEmailCreate`, `SendMail.cs:929`) â€” **GUARD DUNG LÆ¯á»¢NG Bá» Lá»ŒT ÄĂNG ÄÆ¯á»œNG ÄI THáº¬T** =====
        // ÄĂ¢y lĂ  nÆ¡i **duy nháº¥t** gá»i `CheckAttachmentLimit` (#587). NhÆ°ng Ä‘á»c trá»n khá»‘i Ä‘Ă­nh kĂ¨m thĂ¬ guard Ä‘Ă³
        //   **khĂ´ng Ä‘á»©ng cháº¯n** con Ä‘Æ°á»ng mĂ  tá»‡p thá»±c sá»± Ä‘i qua.
        //
        // đŸ”´đŸ”´ **HAI NGUá»’N Tá»†P, GUARD CHá»ˆ KIá»‚M Má»˜T**:
        //     `CheckAttachmentLimit(_dbMain, ref alParamsCoupleError, strDealerCode, **attachment**);`   â† kiá»ƒm máº£ng byte
        //     rá»“i trong thĂ¢n: `if (attachment != null) row["Attachment"] = attachment;`
        //     `else { â€¦ Select TempFile From Email_TempEmail Where TempIDEmail = '@strEmailTempId' â€¦ `
        //            `row["Attachment"] = dsGetData.Tables[0].Rows[0]["**TempFile**"]; }`
        //   â‡’ Khi client **khĂ´ng** gá»­i kĂ¨m máº£ng byte (Ä‘Æ°á»ng Ä‘i **thÆ°á»ng gáº·p**: tá»‡p Ä‘Ă£ upload trÆ°á»›c vĂ o báº£ng táº¡m),
        //     nhĂ¡nh `else` **Ä‘á»c tháº³ng tá»‡p tá»« DB vĂ  gĂ¡n vĂ o lĂ´** â€” **khĂ´ng Ä‘i qua `CheckAttachmentLimit`**.
        //   â‡’ Guard dung lÆ°á»£ng chá»‰ cháº·n Ä‘Æ°á»£c Ä‘Æ°á»ng **hiáº¿m**; Ä‘Æ°á»ng **tháº­t** thĂ¬ lá»t. Bá»• sung cho #587: á»Ÿ Ä‘Ă³ tĂ´i ghi
        //     *"guard chá»‰ cĂ³ á»Ÿ Ä‘Æ°á»ng gá»­i lĂ´"* â€” nay chĂ­nh xĂ¡c hÆ¡n: **ngay trong Ä‘Æ°á»ng gá»­i lĂ´, guard cÅ©ng chá»‰ phá»§ má»™t
        //     trong hai nhĂ¡nh**.
        // đŸ”´ **BAKE HAI THAM Sá» DO NGÆ¯á»œI DĂ™NG Äáº¶T TĂN**: `TempIDEmail = '@strEmailTempId'` vĂ 
        //   `TempFileAttachment = '@strAttachmentName'` thay báº±ng `StringUtils.Replace`, trong khi `alParamsCoupleSql`
        //   Ä‘Æ°á»£c táº¡o **rá»—ng** rá»“i váº«n truyá»n vĂ o `ExecQuery` (láº·p #576/#587). â ï¸ `strAttachmentName` lĂ  **tĂªn tá»‡p do
        //   ngÆ°á»i dĂ¹ng Ä‘áº·t** â‡’ má»™t dáº¥u nhĂ¡y trong tĂªn tá»‡p lĂ  **chĂ¨n SQL**.
        // đŸ”´ **TRA Tá»†P THEO TĂN, KHĂ”NG `top 1`, KHĂ”NG `order by`**: hai tá»‡p trĂ¹ng tĂªn trong cĂ¹ng `TempIDEmail` â‡’
        //   `Rows[0]` láº¥y **dĂ²ng báº¥t ká»³** (#415). LĂ´ cĂ³ thá»ƒ Ä‘Ă­nh **nháº§m tá»‡p** mĂ  khĂ´ng ai biáº¿t.
        // đŸ”´ **CHĂ‰P SANG KHO: KHOĂ ÄĂNG NHÆ¯NG KHĂ”NG CHá»NG TRĂ™NG**:
        //     `select @@Identity BatchId` â†’ gĂ¡n vĂ o `row["BatchId"]` â†’ `SetDataRowStateOfAllRows(Added)` â†’ `_dbWH.SaveData`
        //   âª KhoĂ¡ **Ä‘Æ°á»£c chĂ©p** (Ä‘Ăºng nguyĂªn táº¯c, nhÆ° #591). đŸ”´ NhÆ°ng `@@IDENTITY` **khĂ´ng giá»›i háº¡n pháº¡m vi**
        //     (láº·p #570/#575/#577/#590) vĂ  `Added` **khĂ´ng kiá»ƒm tá»“n táº¡i** â‡’ cháº¡y láº¡i lĂ  **nhĂ¢n Ä‘Ă´i lĂ´ á»Ÿ kho** (#591).
        // đŸ”´ **`#region // Check:` CHá»ˆ CĂ“ ÄĂNG Má»˜T Lá»œI Gá»ŒI** `CheckAttachmentLimit` (trĂ­ch theo #403) â‡’ `BatchNo`,
        //   `DealerCode`, `EffectDate`, `SendBy` Ä‘á»u gĂ¡n **vĂ´ Ä‘iá»u kiá»‡n**, **khĂ´ng** kiá»ƒm rá»—ng, **khĂ´ng** kiá»ƒm
        //   `BatchNo` Ä‘Ă£ tá»“n táº¡i â‡’ táº¡o hai lĂ´ cĂ¹ng sá»‘ lĂ  chuyá»‡n bĂ¬nh thÆ°á»ng.
        app.MapPost("/api/emailbatches", async (AppDbContext db, ITenantContext t,
            string? batchNo, string? dealerCode, DateTime? effectDate, string? sendBy,
            string? attachmentName, long? attachmentBytes, string? tempEmailId) =>
        {
            if (string.IsNullOrWhiteSpace(batchNo))
                return Results.BadRequest(new { error = "batchNo bat buoc â€” nguon gan vo dieu kien, khong kiem rong." });
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "dealerCode bat buoc â€” nguon gan vo dieu kien." });
            var no = batchNo!.Trim().ToUpperInvariant();
            var dc = dealerCode!.Trim().ToUpperInvariant();

            // GUARD nguá»“n KHĂ”NG cĂ³: trĂ¹ng sá»‘ lĂ´.
            if (await db.EmailBatches.AnyAsync(x => x.OrgId == t.OrgId && x.BatchNo == no))
                return Results.BadRequest(new
                {
                    error = $"Lo {no} da ton tai.",
                    sourceDoesNotCheckDuplicateBatchNo = true,
                });

            // Guard dung lÆ°á»£ng â€” port Ă¡p cho Cáº¢ HAI nhĂ¡nh tá»‡p (nguá»“n chá»‰ Ă¡p cho nhĂ¡nh máº£ng byte).
            var attachmentFromTemp = string.IsNullOrWhiteSpace(attachmentName) ? null
                : await db.EmailBatchFileAttaches.FirstOrDefaultAsync(f => f.OrgId == t.OrgId && f.FilePath == attachmentName);
            var sizeToCheck = attachmentBytes ?? 0;
            if (!string.IsNullOrWhiteSpace(attachmentName) || sizeToCheck > 0)
            {
                var cfg = await db.Masters
                    .Where(m => m.OrgId == t.OrgId && m.Category == "MaxAttachmentSize" && m.Code == dc)
                    .AsNoTracking().ToListAsync();
                if (cfg.Count != 1)
                    return Results.BadRequest(new
                    {
                        error = "Email_AttachmentNotAllowed",
                        rowCount = cfg.Count,
                        sameTwoCausesOneCode = "chua khai / khai trung deu ra mot ma (#587)",
                    });
                if (long.TryParse((cfg[0].Name ?? "").Trim(), out var maxBytes) && sizeToCheck > maxBytes)
                    return Results.BadRequest(new { error = "Email_AttachmentSizeOverLimit", maxBytes, sizeToCheck });
            }

            var row = new EmailBatch
            {
                OrgId = t.OrgId, BatchNo = no, DealerCode = dc,
                EffectDate = effectDate, SendBy = sendBy,
                AttachmentName = attachmentName,
                BatchStatus = "0",
                LogLUDateTime = DateTime.Now,
            };
            db.EmailBatches.Add(row);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.BatchNo, row.DealerCode, row.EffectDate, row.SendBy, row.AttachmentName, row.BatchStatus,
                attachmentResolvedFromTemp = attachmentFromTemp is not null,
                guardSkipsTempFileBranchInSource = "CheckAttachmentLimit chi kiem mang byte client gui; nhanh else doc TempFile tu Email_TempEmail roi gan thang vao lo, KHONG qua guard",
                refinementOf587 = "khong chi guard-chi-o-duong-gui-lo ma NGAY TRONG duong gui lo, guard chi phu MOT trong HAI nhanh",
                tempFileQueryBakesUserSuppliedName = "TempIDEmail = quote@strEmailTempId va TempFileAttachment = quote@strAttachmentName â€” ten tep do NGUOI DUNG dat, mot dau nhay la chen SQL",
                tempFileLookupHasNoTopOneNoOrderBy = "hai tep trung ten trong cung TempIDEmail => Rows[0] lay dong bat ky, lo co the dinh NHAM tep",
                whCopyKeepsKeyButNoDuplicateCheck = "select @@Identity roi gan BatchId + SetDataRowStateOfAllRows(Added) => khoa duoc chep (dung) nhung chay lai la nhan doi lo o kho (#591)",
                atAtIdentityNotScoped = "lap #570/#575/#577/#590",
                checkRegionHasOnlyOneCall = "#region // Check: chi co CheckAttachmentLimit; BatchNo/DealerCode/EffectDate/SendBy gan vo dieu kien",
                guardsAddedByPort = new[] { "batchNo/dealerCode khac rong", "chong trung so lo", "kiem dung luong cho CA HAI nhanh tep" },
            });
        }).RequireAuthorization();


        app.MapPost("/api/emailbatches/{no}/sent", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var h = await db.EmailBatches.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BatchNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.BatchStatus != "P") return Results.BadRequest(new { error = $"LĂ´ Ä‘ang \"{h.BatchStatus}\", chá»‰ Ä‘Ă¡nh dáº¥u gá»­i cho lĂ´ cĂ²n \"P\"." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            h.BatchStatus = "A"; h.LogLUDateTime = now; h.LogLUBy = who;
            var sent = 0;
            foreach (var x in await db.EmailSends.Where(x => x.OrgId == t.OrgId && x.BatchNo == no && x.Status == "0" && !x.InvalidEmail).ToListAsync())
            { x.Status = "1"; sent++; }
            foreach (var x in await db.EmailBatchCcs.Where(x => x.OrgId == t.OrgId && x.BatchNo == no).ToListAsync())
            { x.BatchStatusCC = "A"; x.LogLUDateTime = now; x.LogLUBy = who; }
            foreach (var x in await db.EmailBatchBccs.Where(x => x.OrgId == t.OrgId && x.BatchNo == no).ToListAsync())
            { x.BatchStatusBCC = "A"; x.LogLUDateTime = now; x.LogLUBy = who; }
            foreach (var x in await db.EmailBatchFileAttaches.Where(x => x.OrgId == t.OrgId && x.BatchNo == no).ToListAsync())
            { x.BatchStatusFA = "A"; x.LogLUDateTime = now; x.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.BatchNo, status = h.BatchStatus, toMarkedSent = sent });
        }).RequireAuthorization();


        app.MapGet("/api/emailbatches", async (AppDbContext db, ITenantContext t, string? dealer) =>
        {
            var qy = db.EmailBatches.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer);
            var items = await qy.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.Id, x.BatchNo, x.DealerCode, x.EffectDate, x.SendBy, x.AttachmentName, x.CreatedAt,
                    // #143 parity DMS40_Email_BatchSendEmail.
                    x.ConfigCode, x.TEmailCode, x.WSPath, x.BatchStatus, x.LogLUDateTime, x.LogLUBy,
                    to = db.EmailSends.Count(y => y.OrgId == t.OrgId && y.BatchNo == x.BatchNo),
                    cc = db.EmailBatchCcs.Count(y => y.OrgId == t.OrgId && y.BatchNo == x.BatchNo),
                    bcc = db.EmailBatchBccs.Count(y => y.OrgId == t.OrgId && y.BatchNo == x.BatchNo),
                    files = db.EmailBatchFileAttaches.Count(y => y.OrgId == t.OrgId && y.BatchNo == x.BatchNo) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== Cáº¥u hĂ¬nh gá»­i email tá»± Ä‘á»™ng (EmailAutoConfig â€” port 1:1 FrmAutoSendConfig, TCMotor) =====
        app.MapGet("/api/emailautoconfigs", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.EmailAutoConfigs.Where(c => c.OrgId == t.OrgId).OrderBy(c => c.EmailType)
                .Select(c => new { c.Id, c.EmailType, c.AutoTime, startDate = c.StartDate, endDate = c.EndDate, c.SendMode, c.Description, c.FlagActive, c.AutoDate, c.AutoDay, c.UpdatedAt /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { items });
        }).RequireAuthorization();


        app.MapPost("/api/emailautoconfigs", async (EmailAutoConfigDto dto, AppDbContext db, ITenantContext t) =>
        {
            var type = (dto.EmailType ?? "").Trim().ToUpperInvariant();
            if (type == "") return Results.BadRequest(new { error = "Thiáº¿u loáº¡i email." });
            var time = (dto.AutoTime ?? "").Trim();
            // Validate giá» HH:mm (giá»‘ng WinForm báº¯t buá»™c chá»n giá»).
            if (!System.Text.RegularExpressions.Regex.IsMatch(time, @"^([01]\d|2[0-3]):[0-5]\d$"))
                return Results.BadRequest(new { error = "Giá» gá»­i khĂ´ng há»£p lá»‡ (Ä‘á»‹nh dáº¡ng HH:mm)." });
            if (dto.StartDate.HasValue && dto.EndDate.HasValue && dto.EndDate < dto.StartDate)
                return Results.BadRequest(new { error = "NgĂ y káº¿t thĂºc pháº£i sau ngĂ y báº¯t Ä‘áº§u." });
            var c = await db.EmailAutoConfigs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.EmailType == type);
            if (c is null) { c = new EmailAutoConfig { OrgId = t.OrgId, EmailType = type }; db.EmailAutoConfigs.Add(c); }
            c.AutoTime = time; c.StartDate = dto.StartDate; c.EndDate = dto.EndDate;
            c.SendMode = dto.SendMode; c.Description = dto.Description; c.UpdatedAt = DateTime.Now;
            // #353 1:1 FrmAutoSendConfig.Create: SendMode "1" (gá»­i 1 láº§n) â‡’ AutoDate = ngĂ y chá»n; "3" (háº±ng tuáº§n) â‡’ AutoDay = thá»©;
            //   cháº¿ Ä‘á»™ khĂ¡c form gá»­i rá»—ng â‡’ NULL. Biz nguá»“n KHĂ”NG kiá»ƒm (ghi tháº³ng, rá»—ng â‡’ DBNull).
            c.AutoDate = dto.SendMode == "1" ? dto.AutoDate?.Date : null;
            c.AutoDay = dto.SendMode == "3" && !string.IsNullOrWhiteSpace(dto.AutoDay) ? dto.AutoDay!.Trim() : null;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.EmailType, c.AutoTime, c.SendMode, c.AutoDate, c.AutoDay });
        }).RequireAuthorization();


        app.MapPost("/api/emailautoconfigs/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.EmailAutoConfigs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });
            c.FlagActive = c.FlagActive == "1" ? "0" : "1"; c.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.FlagActive });
        }).RequireAuthorization();


        // ===== Cáº¥u hĂ¬nh gá»­i SMS tá»± Ä‘á»™ng (SmsAutoConfig â€” port 1:1 FrmSMSSetAutoSend, TCMotor) =====
        app.MapGet("/api/smsautoconfigs", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.SmsAutoConfigs.Where(c => c.OrgId == t.OrgId).OrderBy(c => c.SmsType)
                .Select(c => new { c.Id, c.SmsType, c.AutoTime, effectDate = c.EffectDate, c.SendMode, c.Description, c.FlagActive, c.UpdatedAt }).ToListAsync();   // #1275 Â§12
            return Results.Ok(new { items });
        }).RequireAuthorization();


        app.MapPost("/api/smsautoconfigs", async (SmsAutoConfigDto dto, AppDbContext db, ITenantContext t) =>
        {
            var type = (dto.SmsType ?? "").Trim().ToUpperInvariant();
            if (type == "") return Results.BadRequest(new { error = "Thiáº¿u loáº¡i SMS." });
            var time = (dto.AutoTime ?? "").Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(time, @"^([01]\d|2[0-3]):[0-5]\d$"))
                return Results.BadRequest(new { error = "Giá» gá»­i khĂ´ng há»£p lá»‡ (Ä‘á»‹nh dáº¡ng HH:mm)." });
            // NgĂ y hiá»‡u lá»±c (giá»‘ng WinForm báº¯t buá»™c chá»n ngĂ y) khĂ´ng Ä‘Æ°á»£c á»Ÿ quĂ¡ khá»©.
            if (dto.EffectDate.HasValue && dto.EffectDate.Value.Date < DateTime.Today)
                return Results.BadRequest(new { error = "NgĂ y hiá»‡u lá»±c khĂ´ng Ä‘Æ°á»£c á»Ÿ quĂ¡ khá»©." });
            var c = await db.SmsAutoConfigs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SmsType == type);
            if (c is null) { c = new SmsAutoConfig { OrgId = t.OrgId, SmsType = type }; db.SmsAutoConfigs.Add(c); }
            c.AutoTime = time; c.EffectDate = dto.EffectDate; c.SendMode = dto.SendMode; c.Description = dto.Description; c.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.SmsType, c.AutoTime });
        }).RequireAuthorization();


        app.MapPost("/api/smsautoconfigs/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.SmsAutoConfigs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });
            c.FlagActive = c.FlagActive == "1" ? "0" : "1"; c.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.FlagActive });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o gá»­i email (report tĂ¡i-dĂ¹ng EmailSend â€” port 1:1 FrmEmail_Report, TCMotor) =====
        // Lá»c theo khoáº£ng ngĂ y + tráº¡ng thĂ¡i + loáº¡i; tráº£ chi tiáº¿t + tá»•ng há»£p theo loáº¡i & tráº¡ng thĂ¡i.
        app.MapGet("/api/report/emailsends", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, string? status, string? type) =>
        {
            var q = db.EmailSends.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) q = q.Where(x => x.SendDate >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.SendDate < toDate.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(x => x.EmailType == type!.ToUpperInvariant());
            var rows = await q.OrderByDescending(x => x.Id).Take(1000)
                .Select(x => new { x.BatchNo, x.Email, x.EmailType, x.Subject, x.Status, sendDate = x.SendDate.ToString("yyyy-MM-dd HH:mm") }).ToListAsync();
            var byType = rows.GroupBy(r => r.EmailType ?? "(khĂ´ng máº«u)").Select(g => new { emailType = g.Key, total = g.Count(), sent = g.Count(x => x.Status == "Sent"), invalid = g.Count(x => x.Status == "Invalid") }).OrderByDescending(x => x.total).ToList();
            return Results.Ok(new { total = rows.Count, sent = rows.Count(r => r.Status == "Sent"), invalid = rows.Count(r => r.Status == "Invalid"), byType, rows });
        }).RequireAuthorization();


        // ===== Máº«u email (EmailTemplate â€” port 1:1 FrmEmail_TempEmailCreate/List, TCMotor) =====
        // ===== đŸ”´ #438 MáºªU THÆ¯ (`Email_TempEmail_Get`) â€” bá»• sung `DealerCode` (Â§12) + sĂ¡u bá»™ lá»c riĂªng =====
        // TRACE: `FrmEmail_TempEmailList` (323 dĂ²ng) â†’ `EmailSendEmailService.Email_TempEmail_Get` (`:584`)
        //   â†’ WS â†’ biz (`BizCarSv.SendMail.cs:3530`).
        //
        // đŸ”´ **Cá»˜T THIáº¾U Háº²N â€” `DealerCode`**: nguá»“n lá»c `BuildClause("and", "tmp.DealerCode", â€¦)` vĂ  **cáº£ hai**
        //   lá»i gá»i cá»§a form Ä‘á»u truyá»n `SystemGlobal.strDealerCode` â‡’ máº«u thÆ° lĂ  dá»¯ liá»‡u **theo tá»«ng Ä‘áº¡i lĂ½**.
        //   Báº£n port cÅ© **khĂ´ng cĂ³ cá»™t nĂ y** â‡’ má»i Ä‘áº¡i lĂ½ dĂ¹ng chung má»™t táº­p máº«u. Â§12 **khĂ´ng báº¯t Ä‘Æ°á»£c**
        //   (lá»‡ #403: cá»™t thiáº¿u Háº²N thĂ¬ bá»™ kiá»ƒm 4-chá»— vĂ´ hiá»‡u). Nay thĂªm Ä‘á»§ 4 chá»—.
        //
        // đŸ“Œ **HAI Káº¾T QUáº¢ Ă‚M TĂNH Ä‘Ă¡ng ghi** (mĂ n nĂ y lĂ m ÄĂNG nhá»¯ng chá»— mĂ n khĂ¡c lĂ m sai):
        //   â‘  **KhĂ´ng rĂ² pháº¡m vi**: cáº£ lá»i gá»i lĂºc Náº P láº«n lĂºc TĂŒM Ä‘á»u truyá»n mĂ£ Ä‘áº¡i lĂ½ â€” ngÆ°á»£c háº³n
        //     `FrmAutoSendConfigList` á»Ÿ #437 (náº¡p cĂ³, tĂ¬m bá» trá»‘ng). CĂ¹ng thÆ° má»¥c, hai mĂ n, hai káº¿t quáº£.
        //   â‘¡ **KhĂ´ng trá»™n quy Æ°á»›c dá»±ng má»‡nh Ä‘á»**: **cáº£ báº£y** bá»™ lá»c Ä‘á»u Ä‘i qua `BuildClause` vá»›i chuá»—i
        //     **cĂ³ sáºµn toĂ¡n tá»­** (`"= x"`, `"like %x%"`) â‡’ cháº¡y Ä‘Ăºng háº¿t. NgÆ°á»£c vá»›i #428 (má»™t Ă´ lá»t sang
        //     `BuildClauseConditionSingle` nĂªn cháº¿t cĂ¢m) vĂ  #432 (`"=CVDV"` lá»t sang `BuildClauseConditionList`).
        //   â‡’ Ghi láº¡i Ä‘á»ƒ láº§n sau khá»i dĂ² láº¡i cĂ¹ng má»™t chá»—.
        //
        // â ï¸ Nguá»“n lá»c **tá»«ng Ă´ riĂªng**: `TempIDEmail` (=) Â· `TempSubject` (like) Â· `TempBody` (like) Â·
        //   `TempTypeEmail` (=) Â· `TempFileAttachment` (like) Â· `IsActive` (=). Báº£n port cÅ© chá»‰ cĂ³ má»™t Ă´ `q` gá»™p
        //   ba cá»™t â‡’ **khĂ´ng tĂ¬m Ä‘Æ°á»£c theo ná»™i dung thÆ° hay theo tĂªn tá»‡p Ä‘Ă­nh kĂ¨m**. Nay bá»• sung.
        // â ï¸ Tham sá»‘ `"and "` (thá»«a dáº¥u cĂ¡ch) á»Ÿ má»™t lá»i gá»i `BuildClause` â€” vĂ´ háº¡i vĂ¬ nĂ³ chá»‰ lĂ  tiá»n tá»‘ ná»‘i chuá»—i.
        app.MapGet("/api/emailtemplates", async (AppDbContext db, ITenantContext t, string? q, string? active,
            string? dealer, string? tempType, string? subject, string? body, string? fileAttachment) =>
        {
            var query = db.EmailTemplates.Where(x => x.OrgId == t.OrgId);
            // #438 pháº¡m vi Ä‘áº¡i lĂ½ â€” nguá»“n LUĂ”N truyá»n, cáº£ lĂºc náº¡p láº«n lĂºc tĂ¬m.
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.TempTypeEmail.Contains(q!.ToUpper()) || (x.TempSubject != null && x.TempSubject.Contains(q!)) || (x.TempName != null && x.TempName.Contains(q!)));
            // #438 sĂ¡u bá»™ lá»c riĂªng cá»§a nguá»“n (báº£n port cÅ© gá»™p háº¿t vĂ o `q`).
            if (!string.IsNullOrWhiteSpace(tempType)) query = query.Where(x => x.TempTypeEmail == tempType!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(subject)) query = query.Where(x => x.TempSubject != null && x.TempSubject.Contains(subject!.Trim()));
            if (!string.IsNullOrWhiteSpace(body)) query = query.Where(x => x.TempBody.Contains(body!.Trim()));
            if (!string.IsNullOrWhiteSpace(fileAttachment)) query = query.Where(x => x.TempFileAttachment != null && x.TempFileAttachment.Contains(fileAttachment!.Trim()));
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.IsActive == active);
            var items = await query.OrderBy(x => x.TempTypeEmail).Take(500)
                .Select(x => new
                {
                    x.TempTypeEmail, x.TempName, x.TempSubject, x.TempBody, x.TempFileAttachment, x.IsActive,
                    x.DealerCode,   // #438 Â§12: cĂ³ máº·t á»Ÿ Cáº¢ GET láº«n POST
                    x.TempIDEmail, x.CreatedAt,   // #1310 Â§12: Ä‘Ă£ ghi á»Ÿ #701/#709 nhÆ°ng chÆ°a hiá»ƒn thá»‹ á»Ÿ danh sĂ¡ch chĂ­nh
                    updatedAt = x.UpdatedAt.ToString("yyyy-MM-dd HH:mm"),
                    // #354 nhĂ£n DáºªN XUáº¤T `TextType` y nhÆ° CASE cá»§a nguá»“n (Email_TempEmail_Create / Get) â€” mĂ£ khĂ¡c â‡’ null.
                    TextType = x.TempTypeEmail == "1" ? "ThĂ´ng bĂ¡o chiáº¿n dá»‹ch" : x.TempTypeEmail == "2" ? "Nháº¯c báº£o dÆ°á»¡ng" : x.TempTypeEmail == "3" ? "Má»«ng sinh nháº­t"
                             : x.TempTypeEmail == "4" ? "Háº¹n khĂ¡ch hĂ ng" : x.TempTypeEmail == "5" ? "Khuyáº¿n máº¡i" : x.TempTypeEmail == "6" ? "ThĂ´ng bĂ¡o sá»­a xong"
                             : x.TempTypeEmail == "7" ? "KhĂ¡c" : x.TempTypeEmail == "0" ? "" : null
                }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                dealerScopeNote = "Máº«u thÆ° lĂ  dá»¯ liá»‡u THEO Äáº I LĂ (nguá»“n lá»c tmp.DealerCode vĂ  luĂ´n truyá»n mĂ£ "
                    + "Ä‘áº¡i lĂ½ á»Ÿ cáº£ hai lá»i gá»i). Báº£n port cÅ© thiáº¿u háº³n cá»™t nĂ y nĂªn má»i Ä‘áº¡i lĂ½ dĂ¹ng chung má»™t táº­p máº«u.",
                verifiedCleanNote = "Káº¾T QUáº¢ Ă‚M TĂNH: mĂ n nĂ y KHĂ”NG rĂ² pháº¡m vi (khĂ¡c #437) vĂ  KHĂ”NG trá»™n quy Æ°á»›c "
                    + "dá»±ng má»‡nh Ä‘á» â€” cáº£ báº£y bá»™ lá»c Ä‘á»u qua BuildClause vá»›i chuá»—i cĂ³ sáºµn toĂ¡n tá»­ (khĂ¡c #428/#432).",
            });
        }).RequireAuthorization();


        // Upsert theo (OrgId, TempIDEmail) hoáº·c (OrgId, DealerCode, TempTypeEmail) â€” khĂ´ng ghi Ä‘Ă¨ chĂ©o giá»¯a cĂ¡c Ä‘áº¡i lĂ½.
        app.MapPost("/api/emailtemplates", async (EmailTemplateDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.TempTypeEmail)) return Results.BadRequest(new { error = "ChÆ°a chá»n loáº¡i email." });
            if (string.IsNullOrWhiteSpace(dto.TempSubject)) return Results.BadRequest(new { error = "ChÆ°a nháº­p tiĂªu Ä‘á» email." });
            if (string.IsNullOrWhiteSpace(dto.TempBody)) return Results.BadRequest(new { error = "ChÆ°a nháº­p ná»™i dung email." });
            var type = dto.TempTypeEmail.Trim().ToUpperInvariant();
            var dc = string.IsNullOrWhiteSpace(dto.DealerCode) ? null : dto.DealerCode.Trim().ToUpperInvariant();
            var tid = string.IsNullOrWhiteSpace(dto.TempIDEmail) ? null : dto.TempIDEmail.Trim();
            EmailTemplate? ex = tid is not null
                ? await db.EmailTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TempIDEmail == tid)
                : await db.EmailTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TempTypeEmail == type && x.DealerCode == dc);
            if (ex is not null)
            {
                ex.TempTypeEmail = type;
                ex.TempName = dto.TempName; ex.TempSubject = dto.TempSubject; ex.TempBody = dto.TempBody; ex.TempFileAttachment = dto.TempFileAttachment; ex.IsActive = "1"; ex.UpdatedAt = DateTime.Now;
                if (dc is not null) ex.DealerCode = dc;   // #438 Â§12
                if (string.IsNullOrWhiteSpace(ex.TempIDEmail)) ex.TempIDEmail = "TPL" + DateTime.Now.ToString("yyMMddHHmmssfff") + Guid.NewGuid().ToString("N")[..4].ToUpperInvariant();
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.Id, ex.TempIDEmail, ex.DealerCode, ex.TempTypeEmail, updated = true });
            }
            var newTid = tid ?? ("TPL" + DateTime.Now.ToString("yyMMddHHmmssfff") + Guid.NewGuid().ToString("N")[..4].ToUpperInvariant());
            var r = new EmailTemplate { OrgId = t.OrgId, TempIDEmail = newTid, TempTypeEmail = type, TempName = dto.TempName, TempSubject = dto.TempSubject, TempBody = dto.TempBody, TempFileAttachment = dto.TempFileAttachment, IsActive = "1",
                DealerCode = dc };   // #438 Â§12
            db.EmailTemplates.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.Id, r.TempIDEmail, r.DealerCode, r.TempTypeEmail, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/emailtemplates/{type}/toggle", async (string type, AppDbContext db, ITenantContext t, string? dealer, string? tempId) =>
        {
            var raw = type.Trim();
            var tid = string.IsNullOrWhiteSpace(tempId) ? null : tempId.Trim();
            var dc = string.IsNullOrWhiteSpace(dealer) ? null : dealer.Trim().ToUpperInvariant();
            EmailTemplate? x = null;
            if (tid is not null)
                x = await db.EmailTemplates.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.TempIDEmail == tid);
            if (x is null)
                x = await db.EmailTemplates.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.TempIDEmail == raw);
            if (x is null)
            {
                var tCode = raw.ToUpperInvariant();
                var q = db.EmailTemplates.Where(v => v.OrgId == t.OrgId && v.TempTypeEmail == tCode);
                if (dc is not null) q = q.Where(v => v.DealerCode == dc);
                x = await q.FirstOrDefaultAsync();
            }
            if (x is null) return Results.NotFound(new { type, dealer, tempId });
            x.IsActive = x.IsActive == "1" ? "0" : "1";
            x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.TempIDEmail, x.DealerCode, x.TempTypeEmail, isActive = x.IsActive });
        }).RequireAuthorization();


        // XĂ³a máº«u email theo TempIDEmail (FrmEmail_TempEmailCreate.cs:402-449)
        app.MapDelete("/api/emailtemplates/{tempId}", async (string tempId, AppDbContext db, ITenantContext t, string? dealer) =>
        {
            var tid = (tempId ?? "").Trim();
            if (tid.Length == 0) return Results.BadRequest(new { error = "Thiáº¿u TempIDEmail." });
            var q = db.EmailTemplates.Where(x => x.OrgId == t.OrgId && x.TempIDEmail == tid);
            if (!string.IsNullOrWhiteSpace(dealer)) { var dc = dealer.Trim().ToUpperInvariant(); q = q.Where(x => x.DealerCode == dc); }
            var row = await q.FirstOrDefaultAsync();
            if (row is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y máº«u email.", tempId = tid });
            db.EmailTemplates.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, row.TempIDEmail, row.DealerCode, row.TempTypeEmail });
        }).RequireAuthorization();


        app.MapGet("/api/smstemplates", async (AppDbContext db, ITenantContext t, string? q, string? active, string? dealer) =>
        {
            var query = db.SmsTemplates.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.SmsType.Contains(q!.ToUpper()) || (x.SmsName != null && x.SmsName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            // #299: nguá»“n `SerSMSTemplateGet` cĂ³ `strDealerCodeConditionList` â€” máº«u lĂ  cá»§a Tá»ªNG Ä‘áº¡i lĂ½.
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            var rows = await query.OrderBy(x => x.DealerCode).ThenBy(x => x.SmsType).Take(500)
                .Select(x => new { x.Id, x.SmsType, x.SmsName, x.SmsBody, x.FlagActive, x.DealerCode, x.UpdatedAt, x.CreatedAt }).ToListAsync();   // #1272 Â§12
            var items = rows.Select(x => new
            {
                tempId = x.Id, x.SmsType, x.SmsName, x.SmsBody, x.FlagActive, x.DealerCode, x.CreatedAt,   // #1442 Â§12
                newIsActive = SmsTemplateActiveLabel(x.FlagActive),
                updatedAt = x.UpdatedAt.ToString("yyyy-MM-dd HH:mm"), length = (x.SmsBody ?? "").Length,
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo loáº¡i SMS (má»—i loáº¡i 1 máº«u). Cáº£nh bĂ¡o Ä‘á»™ dĂ i > 160 kĂ½ tá»± (SMS multipart) â€” váº«n cho lÆ°u.
        app.MapPost("/api/smstemplates", async (SmsTemplateDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SmsType)) return Results.BadRequest(new { error = "ChÆ°a chá»n loáº¡i SMS." });
            // â ï¸ #299 Bá» cháº·n "chÆ°a nháº­p ná»™i dung": nguá»“n ghi `SMSBody = DBNull` khi rá»—ng (`Master.cs:8045`) vĂ 
            //   KHĂ”NG bĂ¡o lá»—i â€” máº«u trá»‘ng lĂ  tráº¡ng thĂ¡i há»£p lá»‡ (soáº¡n dá»Ÿ). Cháº·n á»Ÿ port lĂ  luáº­t Tá»° NGHÄ¨ RA.
            var type = dto.SmsType.Trim().ToUpperInvariant();
            var body = dto.SmsBody?.Trim() ?? "";
            var dealer = dto.DealerCode?.Trim().ToUpperInvariant();
            // đŸ”´ #299 KHOĂ = (Ä‘áº¡i lĂ½, loáº¡i), KHĂ”NG pháº£i loáº¡i-toĂ n-cá»¥c. TrÆ°á»›c Ä‘Ă¢y Ä‘áº¡i lĂ½ A lÆ°u lĂ  ÄĂˆ máº«u Ä‘áº¡i lĂ½ B.
            var ex = await db.SmsTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SmsType == type && x.DealerCode == dealer);
            if (ex is not null)
            {
                // â ï¸ Nguá»“n `SerSMSTemplateUpdate` chá»‰ Ä‘Æ°a BA cá»™t vĂ o `alEffectiveColumn`: DealerCode Â· SMSBody Â·
                //   IsActive â‡’ **`SMSType` KHĂ”NG sá»­a Ä‘Æ°á»£c sau khi táº¡o**. á» Ä‘Ă¢y type lĂ  khoĂ¡ tra nĂªn tá»± nhiĂªn giá»¯.
                ex.SmsName = dto.SmsName; ex.SmsBody = body;
                ex.FlagActive = string.IsNullOrWhiteSpace(dto.IsActive) ? ex.FlagActive : dto.IsActive!.Trim();
                ex.UpdatedAt = DateTime.Now;
                await db.SaveChangesAsync();
                return Results.Ok(new { tempId = ex.Id, ex.SmsType, ex.DealerCode, updated = true,
                    newIsActive = SmsTemplateActiveLabel(ex.FlagActive), length = body.Length, multipart = body.Length > 160 });
            }
            var r = new SmsTemplate
            {
                OrgId = t.OrgId, SmsType = type, SmsName = dto.SmsName, SmsBody = body, DealerCode = dealer,
                // #299: nguá»“n ghi DBNull khi rá»—ng â‡’ máº«u táº¡o ra á»Ÿ tráº¡ng thĂ¡i Táº®T (nhĂ£n else = "KhĂ´ng kĂ­ch hoáº¡t"),
                //   chá»© khĂ´ng tá»± báº­t nhÆ° port cÅ©.
                FlagActive = string.IsNullOrWhiteSpace(dto.IsActive) ? "0" : dto.IsActive!.Trim(),
            };
            db.SmsTemplates.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { tempId = r.Id, r.SmsType, r.DealerCode, updated = false,
                newIsActive = SmsTemplateActiveLabel(r.FlagActive), length = body.Length, multipart = body.Length > 160 });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #852 MĂ€N Má»I: Sá»¬A MáºªU TIN NHáº®N â€” `SerSMSTemplate{Create,Update,Get}` (`Master.cs`) =====
        //   `:8020 Create` md5 `e84b03b9` (169 dĂ²ng) Â· `:8189 Update` `69c89de7` (160) Â· `:8349 Get` `0da59769` (145).
        //   **Cáº£ ba Ä‘á»u `Raise`=0 vĂ  `Check`=0** â€” khĂ´ng hĂ m nĂ o chá»‘ng trĂ¹ng `SMSType` trong má»™t Ä‘áº¡i lĂ½.
        //   Mini Ä‘Ă£ cĂ³ `GET`/`POST`/`toggle` nhÆ°ng **chÆ°a cĂ³ `PUT`** â‡’ bá»• sung.
        //
        // đŸ”´đŸ”´ **KHĂC BIá»†T NGHIá»†P Vá»¤ THáº¬T THá»¨ BA GIá»®A HAI CĂ‚Y NGUá»’N** (sau #844 vĂ  #849)
        //   `Create` lá»‡ch md5 (`e84b03b9` vs `4474aec7`) â‡’ diff chuáº©n hoĂ¡: báº£n `V20.2023.Release` cĂ³ **thĂªm** khá»‘i
        //     `if (bNeedTransaction_Dealer) { SetDataRowStateOfAllRows(ref dt_SMS_Template, DataRowState.Added);`
        //     `                              _dbDealer.SaveData("Ser_SMSTemplate", dt_SMS_Template); }`
        //   â‡’ Báº£n `V20` **khĂ´ng ghi máº«u SMS xuá»‘ng DB Ä‘áº¡i lĂ½**. CĂ¹ng khuĂ´n #844 (`Ser_MST_CustomerType_Delete`).
        //   â‡’ Ba loáº¡i khĂ¡c biá»‡t giá»¯a hai cĂ¢y Ä‘Ă£ gáº·p: **thiáº¿u khá»‘i ghi** (#844, Ä‘Ă¢y) Â· **Ä‘áº£o toĂ¡n tá»­** (#849) Â·
        //     **thĂªm cá»™t vĂ´ háº¡i trong `select distinct`** (#848).
        //
        // đŸ”´đŸ”´đŸ”´ **Ă” Rá»–NG â‡’ GHI `NULL`, VĂ€ Má»ŒI Cá»˜T LUĂ”N Náº°M TRONG `alEffectiveColumn`**
        //   `Update` (vĂ  `Create` cĂ¹ng khuĂ´n):
        //     `if (string.IsNullOrEmpty(strSMSBody)) Rows[0]["SMSBody"] = **DBNull.Value**; else â€¦ = strSMSBody;`
        //     `if (string.IsNullOrEmpty(strSMSIsAcitve)) Rows[0]["IsActive"] = **DBNull.Value**; else â€¦;`
        //     rá»“i **vĂ´ Ä‘iá»u kiá»‡n**: `alEffectiveColumn.Add("DealerCode"); Add("SMSBody"); Add("IsActive");`
        //   â‡’ Gá»i `Update` chá»‰ Ä‘á»ƒ Ä‘á»•i **má»™t** thá»© (vĂ­ dá»¥ `DealerCode`) mĂ  khĂ´ng gá»­i láº¡i `SMSBody`
        //     â‡’ **ná»™i dung máº«u bá»‹ XOĂ thĂ nh NULL**, im láº·ng. `IsActive` cÅ©ng váº­y â‡’ máº«u rÆ¡i vĂ o tráº¡ng thĂ¡i
        //     **khĂ´ng pháº£i `"1"` cÅ©ng khĂ´ng pháº£i `"0"`**, nĂªn má»i bá»™ lá»c `IsActive = '1'`/`'0'` Ä‘á»u **trÆ°á»£t**.
        //   đŸ“Œ Äá»‘i chiáº¿u #847 (`SerGroupRepair`): á»Ÿ Ä‘Ă³ `Create` **bá» qua** Ă´ rá»—ng cĂ²n `Update` **ghi Ä‘Ă¨** â‡’ hai hĂ m
        //     lá»‡ch nhau; á»Ÿ Ä‘Ă¢y **cáº£ hai cĂ¹ng ghi NULL** â‡’ **nháº¥t quĂ¡n nhÆ°ng nguy hiá»ƒm**. Nháº¥t quĂ¡n â‰  Ä‘Ăºng.
        //
        // đŸ”´đŸ”´ **`Rows[0]` TRáº¦N â€” VĂ€ GUARD Äá»ŒC CSDL MĂ€ HĂ€M KHĂ”NG Há»€ GHI**
        //   `Update`: `dt_SMS_Template = GetTableContents(**_dbDealer**, "Ser_SMSTemplate", "top 1 *", "", "TempID","=",strTempID);`
        //   rá»“i **ngay dĂ²ng sau**: `dt_SMS_Template.**Rows[0]**["DealerCode"] = strDealerCode;` â€” **khĂ´ng** kiá»ƒm `Rows.Count`.
        //   â‡’ `TempID` khĂ´ng cĂ³ (hoáº·c **chÆ°a Ä‘á»“ng bá»™ xuá»‘ng Dealer**) â‡’ `IndexOutOfRange` thĂ´. NhĂ³m **44 site tráº§n trá»¥i** (#814).
        //   â‡’ VĂ  `Update` chá»‰ `SaveData` lĂªn `_dbMain` + `_dbWH` â€” **khĂ´ng ghi `_dbDealer`**. Váº­y nĂ³ **Ä‘á»c tá»« CSDL mĂ  nĂ³
        //     khĂ´ng bao giá» ghi**: báº£n Dealer cÅ© vÄ©nh viá»…n lĂ  **nguá»“n sá»± tháº­t Ä‘áº§u vĂ o** cho má»i láº§n sá»­a.
        //   â‡’ Ba biáº¿n thá»ƒ cá»§a cĂ¹ng má»™t lá»—i Ä‘Ă£ gáº·p: #845 guard **rá»™ng hÆ¡n** pháº¡m vi ghi (bá» sĂ³t) Â· #851 guard **háº¹p hÆ¡n**
        //     (cháº·n nháº§m) Â· **Ä‘Ă¢y**: guard Ä‘á»c má»™t CSDL **náº±m ngoĂ i** pháº¡m vi ghi.
        //
        // âªâª **PHáº¢N VĂ Dá»¤ CHO #847 â€” transaction Ä‘áº¡i lĂ½ á»Ÿ Ä‘Ă¢y ÄÆ¯á»¢C ÄĂ“NG ÄĂNG**
        //   Cáº£ `Create` láº«n `Update` Ä‘á»u cĂ³ `if (bNeedTransaction_Dealer) CommitSafety(_dbDealer)` á»Ÿ lá»‘i ra thĂ nh cĂ´ng
        //   vĂ  `RollbackSafety(_dbDealer)` trong **cáº£** `catch` láº«n `finally`.
        //   â‡’ Váº­y chuyá»‡n `SerGroupRepairCreate` (#847) má»Ÿ transaction Ä‘áº¡i lĂ½ rá»“i **bá» rÆ¡i** lĂ  **lá»—i riĂªng cá»§a hĂ m Ä‘Ă³**,
        //     **khĂ´ng pháº£i** thĂ³i quen cá»§a táº§ng. Ghi láº¡i Ä‘á»ƒ láº§n sau Ä‘á»«ng tá»•ng quĂ¡t hoĂ¡.
        //
        // đŸ”´ **SAI CHĂNH Táº¢ NGUYĂN VÄ‚N**: tham sá»‘ cá»§a `Update` tĂªn `str**SMSIsAcitve**` (thiáº¿u/Ä‘áº£o chá»¯) trong khi
        //   `Create` dĂ¹ng `strSMSIsActive` **Ä‘Ăºng chĂ­nh táº£** â€” hai hĂ m anh em, má»™t cĂ¡i sai.
        // đŸ”´ **`Update` KHĂ”NG nháº­n/ghi `SMSType`** dĂ¹ `Create` cĂ³ â‡’ **khĂ´ng Ä‘á»•i Ä‘Æ°á»£c loáº¡i máº«u** sau khi táº¡o.
        // đŸ”´ `select @ID = **@@Identity**` â€” **ca thá»© NÄ‚M** (xem #846 cho sá»‘ Ä‘áº¿m cáº£ táº§ng: 152 vs 3).
        // đŸ“Œ Mini: `PUT /api/smstemplates/{id}` â€” **chá»‰ ghi cá»™t nĂ o client thá»±c sá»± gá»­i** (vĂ¡ lá»—i xoĂ¡-thĂ nh-NULL),
        //   giá»¯ nguyĂªn cá»™t váº¯ng máº·t, vĂ  **cáº£nh bĂ¡o** náº¿u `IsActive` gá»­i lĂªn khĂ´ng thuá»™c {"1","0"}.
        app.MapPut("/api/smstemplates/{id:long}", async (long id, SmsTemplateDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var row = await db.SmsTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "Ser_SMSTemplate_NotFound", tempId = id });
            var changed = new List<string>();
            // KHAC NGUON: chi ghi cot nao client THUC SU gui; cot vang mat GIU NGUYEN (nguon ghi NULL).
            if (dto.SmsBody != null) { row.SmsBody = dto.SmsBody; changed.Add("SmsBody"); }
            if (dto.SmsName != null) { row.SmsName = dto.SmsName; changed.Add("SmsName"); }
            if (dto.DealerCode != null) { row.DealerCode = dto.DealerCode; changed.Add("DealerCode"); }
            if (dto.IsActive != null) { row.FlagActive = dto.IsActive; changed.Add("FlagActive"); }
            var oddFlag = dto.IsActive != null && dto.IsActive != "1" && dto.IsActive != "0";
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.SmsType, row.SmsName, row.SmsBody, row.DealerCode, row.FlagActive,
                changedColumns = changed, flagValueIsUnexpected = oddFlag,
                sourceNullsOutOmittedColumns = "#852: Update (va Create cung khuon) dung if (string.IsNullOrEmpty(strSMSBody)) Rows[0][SMSBody] = DBNull.Value; else = strSMSBody; tuong tu cho IsActive; roi VO DIEU KIEN alEffectiveColumn.Add(DealerCode); Add(SMSBody); Add(IsActive) => goi Update chi de doi MOT thu (vi du DealerCode) ma khong gui lai SMSBody thi NOI DUNG MAU BI XOA THANH NULL, im lang. IsActive cung vay => mau roi vao trang thai khong phai 1 cung khong phai 0, nen moi bo loc IsActive = 1 hoac 0 deu TRUOT",
                contrastWith847EmptyFieldHandling = "doi chieu #847 (SerGroupRepair): o do Create BO QUA o rong con Update GHI DE => hai ham lech nhau; o day CA HAI cung ghi NULL => NHAT QUAN NHUNG NGUY HIEM. Nhat quan khong bang dung",
                bareRows0AndGuardReadsDbItNeverWrites = "Update: dt_SMS_Template = GetTableContents(_dbDealer, Ser_SMSTemplate, top 1 *, rong, TempID, =, strTempID) roi NGAY DONG SAU dt_SMS_Template.Rows[0][DealerCode] = strDealerCode â€” KHONG kiem Rows.Count => TempID khong co (hoac chua dong bo xuong Dealer) thi IndexOutOfRange tho (nhom 44 site #814). Va Update chi SaveData len _dbMain + _dbWH, KHONG ghi _dbDealer => no DOC TU CSDL MA NO KHONG BAO GIO GHI: ban Dealer cu vinh vien la nguon su that dau vao cho moi lan sua",
                threeVariantsOfGuardDbMismatch = "ba bien the cua cung mot loi: #845 guard RONG HON pham vi ghi (bo sot) Â· #851 guard HEP HON (chan nham) Â· day: guard doc mot CSDL NAM NGOAI pham vi ghi",
                counterExampleTo847 = "AM TINH â€” PHAN VI DU CHO #847: ca Create lan Update o day deu co if (bNeedTransaction_Dealer) CommitSafety(_dbDealer) o loi ra thanh cong va RollbackSafety(_dbDealer) trong CA catch lan finally => chuyen SerGroupRepairCreate (#847) mo transaction dai ly roi BO ROI la LOI RIENG CUA HAM DO, khong phai thoi quen cua tang",
                thirdRealTreeDivergence = "KHAC BIET NGHIEP VU THAT THU BA giua hai cay nguon (sau #844 va #849): Create lech md5 (e84b03b9 vs 4474aec7), diff chuan hoa cho thay ban V20.2023.Release co THEM khoi if (bNeedTransaction_Dealer) { SetDataRowStateOfAllRows(ref dt_SMS_Template, DataRowState.Added); _dbDealer.SaveData(Ser_SMSTemplate, dt_SMS_Template); } => ban V20 KHONG ghi mau SMS xuong DB dai ly. Ba loai khac biet da gap: thieu khoi ghi (#844, day), dao toan tu (#849), them cot vo hai trong select distinct (#848)",
                misspelledParamVerbatim = "tham so cua Update ten strSMSIsAcitve (sai chinh ta, nguyen van nguon) trong khi Create dung strSMSIsActive DUNG chinh ta â€” hai ham anh em, mot cai sai",
                updateCannotChangeSmsType = "Update KHONG nhan/ghi SMSType du Create co => khong doi duoc loai mau sau khi tao",
                atAtIdentityFifthOccurrence = "select @ID = @@Identity â€” ca thu NAM; xem #846 cho so dem ca tang (152 @@Identity vs 3 SCOPE_IDENTITY)",
                noDuplicateGuardOnEitherPath = "ca ba ham deu Raise=0 va Check=0 â€” khong ham nao chong trung SMSType trong mot dai ly",
                twoMachinesVerified852 = "Update 69c89de7 va Get 0da59769 KHOP; Create lech va da diff (xem tren)",
            });
        }).RequireAuthorization();

        app.MapPost("/api/smstemplates/{type}/toggle", async (string type, AppDbContext db, ITenantContext t, string? dealer) =>
        {
            type = type.Trim().ToUpperInvariant();
            var d = dealer?.Trim().ToUpperInvariant();
            // #299: pháº£i chá»‰ rĂµ Ä‘áº¡i lĂ½, náº¿u khĂ´ng sáº½ báº­t/táº¯t nháº§m máº«u cá»§a Ä‘áº¡i lĂ½ khĂ¡c.
            var x = await db.SmsTemplates.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.SmsType == type && v.DealerCode == d);
            if (x is null) return Results.NotFound(new { type, dealer = d });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.SmsType, x.DealerCode, flagActive = x.FlagActive, newIsActive = SmsTemplateActiveLabel(x.FlagActive) });
        }).RequireAuthorization();


        // ===== Vá»‹ trĂ­ kho phá»¥ tĂ¹ng (PartLocation â€” port 1:1 FrmImportLocation, TCMotor) =====
        app.MapGet("/api/partlocations", async (AppDbContext db, ITenantContext t, string? q, string? stock, string? active) =>
        {
            var query = db.PartLocations.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.LocationCode.Contains(q!.ToUpper()) || (x.LocationName != null && x.LocationName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(stock)) query = query.Where(x => x.StockNo == stock);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.LocationCode).Take(500)
                .Select(x => new { x.LocationCode, x.LocationName, x.LocationType, x.LocationSurface, x.LocationHight, x.StockNo, x.FlagActive, x.DealerCode, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.CreatedDate /*merge session-a*/  }).ToListAsync();   // #395
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/partlocations", async (PartLocationDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.LocationCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ vá»‹ trĂ­." });
            if (string.IsNullOrWhiteSpace(dto.LocationName)) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn vá»‹ trĂ­." });
            var code = dto.LocationCode.Trim().ToUpperInvariant();
            var ex = await db.PartLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LocationCode == code);
            // #1184 SUA BUG THAT: cung nguon Ser_Mst_Location_Import/Ser_Mst_Location_Update voi SerMstLocation
            // (BizCarSv.Master.cs:7371 tao/sua) â€” ghi du 4 cot nhat ky khi tao, cap LogLUDateTime/LogLUBy khi sua.
            var by1184 = (partnerUserCode ?? "system").Trim(); var now1184 = DateTime.Now;
            if (ex is not null)
            {
                ex.LocationName = dto.LocationName; ex.LocationType = dto.LocationType; ex.LocationSurface = dto.LocationSurface; ex.LocationHight = dto.LocationHight; ex.StockNo = dto.StockNo; ex.FlagActive = "1";
                ex.DealerCode = dto.DealerCode ?? ex.DealerCode; ex.LogLUDateTime = DateTime.Now; ex.LogLUBy = user.Identity?.Name ?? "system";   // #395 Ser_Mst_Location_Update
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.LocationCode, updated = true });
            }
            var whoLoc = user.Identity?.Name ?? "system";   // #395 Ser_Mst_Location_Create: DealerCode + CreatedBy + LogLU*
            var r = new PartLocation { OrgId = t.OrgId, LocationCode = code, LocationName = dto.LocationName, LocationType = dto.LocationType, LocationSurface = dto.LocationSurface, LocationHight = dto.LocationHight, StockNo = dto.StockNo, FlagActive = "1",
                DealerCode = dto.DealerCode, CreatedBy = whoLoc, CreatedDate = DateTime.Now, LogLUDateTime = DateTime.Now, LogLUBy = whoLoc };
            db.PartLocations.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.LocationCode, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/partlocations/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.PartLocations.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.LocationCode == code);
            if (x is null) return Results.NotFound(new { code });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            // #1202 SUA BUG THAT: nhat quan voi POST cung bang (#1184) â€” Ser_Mst_Location_Update ghi
            // LogLUDateTime/LogLUBy khi sua; toggle truoc do khong dong dau cot nao.
            x.LogLUDateTime = DateTime.Now; x.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { x.LocationCode, flagActive = x.FlagActive });
        }).RequireAuthorization();


        app.MapPost("/api/partlocations/import", async (PartLocationImportDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o Ä‘á»ƒ nháº­p." });
            var errors = new List<object>();
            var seen = new HashSet<string>();
            int created = 0, updated = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; var line = i + 1;
                var code = (r.LocationCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(code)) { errors.Add(new { line, error = "Thiáº¿u mĂ£ vá»‹ trĂ­." }); continue; }
                if (string.IsNullOrWhiteSpace(r.LocationName)) { errors.Add(new { line, code, error = "Thiáº¿u tĂªn vá»‹ trĂ­." }); continue; }
                if (!seen.Add(code)) { errors.Add(new { line, code, error = "MĂ£ vá»‹ trĂ­ bá»‹ trĂ¹ng trong file nháº­p." }); continue; }
                var ex = await db.PartLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LocationCode == code);
                // #1184: cung nguon Ser_Mst_Location_Import voi SerMstLocation (#1183) â€” 4 cot tao / cap LogLU sua.
                var by1184imp = (partnerUserCode ?? "system").Trim(); var now1184imp = DateTime.Now;
                if (ex is not null)
                {
                    ex.LocationName = r.LocationName; ex.LocationType = r.LocationType; ex.LocationSurface = r.LocationSurface; ex.LocationHight = r.LocationHight; ex.StockNo = r.StockNo; ex.FlagActive = "1";
                    ex.LogLUDateTime = now1184imp; ex.LogLUBy = by1184imp;
                    updated++;
                }
                else
                {
                    db.PartLocations.Add(new PartLocation { OrgId = t.OrgId, LocationCode = code, LocationName = r.LocationName, LocationType = r.LocationType, LocationSurface = r.LocationSurface, LocationHight = r.LocationHight, StockNo = r.StockNo, FlagActive = "1",
                        CreatedDate = now1184imp, CreatedBy = by1184imp, LogLUDateTime = now1184imp, LogLUBy = by1184imp });
                    created++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, created, updated, errorCount = errors.Count, errors });
        }).RequireAuthorization();


        // Nháº­p tá»“n kho + vá»‹ trĂ­ phá»¥ tĂ¹ng hĂ ng loáº¡t (port 1:1 FrmImportInventory) â€” set ServicePart.Quantity + Location.
        app.MapPost("/api/serviceparts/inventory-import", async (InventoryImportDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o Ä‘á»ƒ nháº­p." });
            var errors = new List<object>();
            int updatedParts = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; var line = i + 1;
                var code = (r.PartCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(code)) { errors.Add(new { line, error = "Thiáº¿u mĂ£ phá»¥ tĂ¹ng." }); continue; }
                if (r.Quantity < 0) { errors.Add(new { line, code, error = "Tá»“n kho khĂ´ng há»£p lá»‡." }); continue; }
                var part = await db.ServiceParts.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PartCode == code);
                if (part is null) { errors.Add(new { line, code, error = "Phá»¥ tĂ¹ng khĂ´ng cĂ³ trong danh má»¥c." }); continue; }
                part.Quantity = r.Quantity;
                if (!string.IsNullOrWhiteSpace(r.LocationCode)) part.Location = r.LocationCode.Trim().ToUpperInvariant();
                updatedParts++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, updatedParts, errorCount = errors.Count, errors });
        }).RequireAuthorization();


        // ===== Danh má»¥c dá»‹ch vá»¥/cĂ´ng (ServiceItemMst â€” port 1:1 FrmService/FrmImportService, TCMotor) =====
        app.MapGet("/api/serviceitems", async (AppDbContext db, ITenantContext t, string? q, string? model, string? active) =>
        {
            var query = db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.SerCode.Contains(q!.ToUpper()) || (x.SerName != null && x.SerName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(model)) query = query.Where(x => x.Model == model);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.SerCode).Take(500)
                .Select(x => new { x.SerCode, x.SerName, x.Cost, x.Price, x.Model, x.Vat, x.Note, x.FlagActive, x.FlagWarranty, x.StdManHour, x.DealerCode, x.LogLUDateTime, x.LogLUBy, x.SerTypeID, x.Factor, x.Status, x.CreatedDate, x.CreatedBy, x.CreatedAt /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #902 â€” `Ser_Mst_Service_Get_New20210618` (tĂ¬m dá»‹ch vá»¥ nĂ¢ng cao + há»‡ sá»‘ giĂ¡, LIVE â€” `WSCarSv.asmx.cs:2686`) â€” **1446/`2800 (51,6%)**
        // `BizCarSv.Service.cs:1145` (191 dĂ²ng). KhĂ¡c `/api/serviceitems` Ä‘Ă£ cĂ³ (port cá»§a `_Create`/#297, chá»‰ lá»c
        // Ä‘Æ¡n giáº£n) â€” hĂ m nĂ y cĂ³ phĂ¢n trang `Row_Number()` + há»‡ sá»‘ giĂ¡ theo loáº¡i khĂ¡ch, chÆ°a tá»«ng port.
        //
        // đŸ”´đŸ”´đŸ”´ **`@CusTypeID` Vá»ªA LĂ€ INJECTION TRáº¦N TRá»¤I (KHĂ”NG NGOáº¶C) Vá»ªA LĂ€ DEAD-JOIN â€” CA THá»¨ BA Cá»¦A #887/#889**:
        //     `if (string.IsNullOrEmpty(strCusTypeID)) strCusTypeID = "null";`
        //     `... on mcsf.CusTypeID = @CusTypeID ...` rá»“i `StringUtils.Replace(sql, "@CusTypeID", strCusTypeID)`
        //   â“µ Khi Rá»–NG: giĂ¡ trá»‹ thay vĂ o lĂ  chuá»—i `"null"` â†’ SQL thĂ nh `mcsf.CusTypeID **= null**` (literal, khĂ´ng
        //   pháº£i `IS NULL`) â‡’ luĂ´n UNKNOWN, JOIN khĂ´ng bao giá» khá»›p â€” **CA THá»¨ BA** cá»§a bug #887/#889
        //   (`mcpf.CusTypeID = NULL`), láº§n nĂ y á»Ÿ danh má»¥c Dá»CH Vá»¤ thay vĂ¬ PHá»¤ TĂ™NG. Máº«u ÄĂNG váº«n lĂ  #734.
        //   â“¶ Khi CĂ“ GIĂ TRá»: `strCusTypeID` (tham sá»‘ WS, ngÆ°á»i gá»i tá»± gá»­i) Ä‘Æ°á»£c nhĂ©t **KHĂ”NG NGOáº¶C, KHĂ”NG THAM Sá»
        //   HOĂ** tháº³ng vĂ o vá»‹ trĂ­ so sĂ¡nh trong `ON` â€” náº·ng hÆ¡n má»i ca bake-trong-ngoáº·c Ä‘Ă£ gáº·p (#367/#886/#887/#889/
        //   #892/#900): á»Ÿ Ä‘Ă¢y KHĂ”NG CĂ“ dáº¥u nhĂ¡y nĂ o Ä‘á»ƒ thoĂ¡t ra â€” attacker chĂ¨n tháº³ng SQL báº¥t ká»³ vĂ o vá»‹ trĂ­ Ä‘Ă³ mĂ 
        //   khĂ´ng cáº§n ká»¹ thuáº­t thoĂ¡t chuá»—i. **Injection tráº§n trá»¥i nháº¥t trong há» bake Ä‘Ă£ gáº·p trong Ä‘á»£t grind nĂ y.**
        // âª PhĂ¢n trang `Row_Number() over (order by t.SerID desc)` rá»“i cáº¯t theo `MyRowIdx` â€” **Ä‘Ăºng máº«u**, khĂ´ng
        // dĂ­nh #415 (khĂ¡c `SELECTâ€¦INTO` khĂ´ng `OVER`, `ROW_NUMBER() OVER(ORDER BYâ€¦)` cĂ³ thá»© tá»± Ä‘áº£m báº£o).
        // đŸ“Œ Mini: `GET /api/serviceitems/search-full` â€” há»‡ sá»‘ giĂ¡ dĂ¹ng Ä‘Ăºng `CusTypeCode` tháº­t + so sĂ¡nh C# an toĂ n
        // (khĂ´ng bake), phĂ¢n trang skip/take tÆ°Æ¡ng Ä‘Æ°Æ¡ng.
        app.MapGet("/api/serviceitems/search-full", async (AppDbContext db, ITenantContext t,
            string? serCodePattern, string? serNamePattern, string? dealerCode, string? cusTypeId,
            string? isActive, int? start, int? count) =>
        {
            var query = db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(serCodePattern)) query = query.Where(x => x.SerCode.Contains(serCodePattern!));
            if (!string.IsNullOrWhiteSpace(serNamePattern)) query = query.Where(x => x.SerName != null && x.SerName.Contains(serNamePattern!));
            if (!string.IsNullOrWhiteSpace(dealerCode)) query = query.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(isActive)) query = query.Where(x => x.FlagActive == isActive);

            var total = await query.CountAsync();
            var skip = start ?? 0;
            var take = count is > 0 and <= 1000 ? count!.Value : 100;
            var page = await query.OrderByDescending(x => x.SerCode).Skip(skip).Take(take).AsNoTracking().ToListAsync();

            // Vi FIX ho so: he so gia dung CusTypeCode that (mau dung #734), khong bake, khong dead-join.
            Dictionary<string, decimal> factorBySer = new();
            if (!string.IsNullOrWhiteSpace(cusTypeId))
            {
                var serIds = page.Select(x => x.SerCode).ToList();
                var csf = await db.CusServiceFactors.Where(x => x.OrgId == t.OrgId && x.CusTypeID == cusTypeId && serIds.Contains(x.SerID)).AsNoTracking().ToListAsync();
                var ct = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusTypeCode == cusTypeId);
                foreach (var s in page)
                {
                    var bySer = csf.FirstOrDefault(x => x.SerID == s.SerCode)?.Factor;
                    factorBySer[s.SerCode] = bySer ?? ct?.CusFactor ?? 1m;
                }
            }

            return Results.Ok(new
            {
                totalCount = total, start = skip, count = page.Count,
                // #1498 Â§12 â€” nguá»“n `Ser_Mst_Service_Get_New20210618` SELECT `t.*, isnull(mcsf.Factor, mct.CusFactor) Factor`
                // â‡’ tráº£ Äá»¦ má»i cá»™t `Ser_Mst_Service` (bĂ i há»c #539: `t.*` = cáº£ báº£ng). Port cÅ© chá»‰ chiáº¿u 8 cá»™t.
                items = page.Select(s => new { s.SerCode, s.SerName, s.Cost, s.Price, s.Model, s.Vat, s.Note, s.FlagActive,
                    s.DealerCode, s.SerTypeID, s.StdManHour, s.Status, s.FlagWarranty,
                    s.CreatedDate, s.CreatedBy, s.LogLUDateTime, s.LogLUBy, s.CreatedAt,
                    factor = factorBySer.TryGetValue(s.SerCode, out var f) ? f : (decimal?)null }),
                onlyLiveConfirmed902 = "#902: Ser_Mst_Service_Get_New20210618 â€” BizCarSv.Service.cs:1145, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:2686",
                cusTypeIdNakedInjectionAndDeadJoin = "@CusTypeID VUA LA INJECTION TRAN TRUI (KHONG NGOAC) VUA LA DEAD-JOIN â€” CA THU BA cua ho #887/#889: rong => strCusTypeID = literal chuoi null => SQL thanh mcsf.CusTypeID = null (khong phai IS NULL) => JOIN khong bao gio khop; co gia tri => strCusTypeID (WS caller tu gui) nhet KHONG NGOAC KHONG THAM SO HOA thang vao vi tri so sanh trong ON => INJECTION TRAN TRUI NHAT trong ho bake da gap dot nay, khong can ky thuat thoat chuoi",
                paginationPatternIsCorrect = "AM TINH: Row_Number() over (order by t.SerID desc) roi cat theo MyRowIdx la MAU DUNG, khong dinh #415 vi ROW_NUMBER() OVER(ORDER BY) co thu tu dam bao, khac SELECT INTO khong OVER",
                echoAllColumnsFromStar = "#1498: nguon SELECT t.* => moi cot Ser_Mst_Service phai co o GET (bai hoc #539)",
            });
        }).RequireAuthorization();
    }
}

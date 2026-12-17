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
    internal static void MapLegacyPart06(this WebApplication app)
    {

        // Äáº©y hĂ ng loáº¡t VIN Ä‘Ă£ chá»n.
        app.MapPost("/api/sbhonline/pushbatch", async (SbhBatchDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var vins = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v != "").Distinct().ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n VIN Ä‘á»ƒ Ä‘áº©y." });
            var rows = await db.SbhOnlines.Where(s => s.OrgId == t.OrgId && vins.Contains(s.VIN)).ToListAsync();
            // đŸ”´ CĂ¹ng guard vá»›i Ä‘áº©y Ä‘Æ¡n láº»: xe chÆ°a cĂ³ ngĂ y háº¿t háº¡n báº£o hĂ nh thĂ¬ nguá»“n cháº·n Ä‘áº©y.
            var blocked = rows.Where(x => x.WarrantyExpiresDate is null).Select(x => x.VIN).ToList();
            if (blocked.Count > 0)
                return Results.BadRequest(new { error = $"CĂ¡c xe sau chÆ°a cĂ³ ngĂ y háº¿t háº¡n báº£o hĂ nh: {string.Join(", ", blocked.Take(10))}" });
            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            foreach (var s in rows)
            {
                s.PostStatus = "Posted"; s.PushCount += 1; s.LastPushAt = now;
                // Má»—i VIN Ä‘Æ°á»£c Ä‘áº©y Ä‘á»u ghi má»™t dĂ²ng lá»‹ch sá»­, Ä‘Ăºng nhÆ° nguá»“n gá»i `SBHOnline_HistoryCreate` theo tá»«ng xe.
                db.SbhOnlinePushHistories.Add(new SbhOnlinePushHistory
                {
                    OrgId = t.OrgId, DealNo = s.DealNo, CarId = s.CarId, VIN = s.VIN,
                    PushDate = now, PushBy = who, PushTo = "SBHOnline", PushStatus = s.PostStatus, FlagSucsess = "1",
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { pushed = rows.Count, message = "Äáº©y thĂ nh cĂ´ng!" });
        }).RequireAuthorization();


        // #5512 â€” Äá»“ng bá»™ VINâ†”GPS tá»« file (GpsVinSync â€” port 1:1 FrmDongBoVIN, StoFGPS). ÄĂ£ audit ká»¹: nguá»“n
        // tháº­t (FrmDongBoVIN.cs) KHĂ”NG cĂ³ báº¥t ká»³ WS/biz nĂ o â€” `btnDongBoVin_Click` gá»i THáº²NG API bĂªn thá»© 3
        // Veloca (`Util.APIVeloca + "/DMSUpdateVIN"` qua `GPSService.VelocaMethodGet`, DbServices/StoFGPS/
        // GPSService.cs) vĂ  KHĂ”NG LÆ¯U GĂŒ á»Ÿ server HTC â€” khĂ´ng `_dbService`, khĂ´ng báº£ng DB nĂ o cho mĂ n nĂ y.
        // Giá»¯ báº£ng `GpsVinSyncs` (log lá»‹ch sá»­ tra cá»©u Ä‘Æ°á»£c) lĂ  Ä‘Ăºng Ä‘áº¯n â€” thay tháº¿ há»£p lĂ½ cho vendor ngoĂ i
        // Mini khĂ´ng gá»i Ä‘Æ°á»£c, khĂ´ng pháº£i gap. Cáº£ 5 validate Ä‘Ă£ khá»›p 1:1 nguá»“n (`btnImportExcel_Click`):
        // VIN/GPS/TIMEMAP rá»—ng, TIMEMAP sai kiá»ƒu ngĂ y, VIN+GPSNO láº·p TRONG FILE (Ä‘á»‘i chiáº¿u tá»«ng cáº·p â€” Mini
        // dĂ¹ng HashSet, cĂ¹ng ngá»¯ nghÄ©a O(nÂ²) gá»‘c). `btnClose_Click` nguá»“n gá»i GetAddressByGPSNo thay vĂ¬ Ä‘Ă³ng
        // form (This.Close() bá»‹ comment) â€” code cháº¿t/vestigial phĂ­a nguá»“n, khĂ´ng port.
        app.MapGet("/api/gpsvinsync", async (AppDbContext db, ITenantContext t, string? vin, string? gpsId, string? batch) =>
        {
            var q = db.GpsVinSyncs.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(s => s.VIN.Contains(vin!.ToUpper()));
            if (!string.IsNullOrWhiteSpace(gpsId)) q = q.Where(s => s.GpsId.Contains(gpsId!));
            if (!string.IsNullOrWhiteSpace(batch)) q = q.Where(s => s.BatchNo == batch);
            var items = await q.OrderByDescending(s => s.Id).Take(500)
                .Select(s => new { s.BatchNo, s.VIN, s.GpsId, s.MapTime, s.CreatedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Äá»“ng bá»™ 1 lĂ´ VIN-GPS (validate tá»«ng dĂ²ng + phĂ¡t hiá»‡n trĂ¹ng trong file).
        app.MapPost("/api/gpsvinsync", async (GpsVinSyncDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "File Excel import khĂ´ng cĂ³ dá»¯ liá»‡u!" });
            var seen = new HashSet<string>();
            var parsed = new List<(string vin, string gps, DateTime mt)>();
            foreach (var r in rows)
            {
                if (string.IsNullOrWhiteSpace(r.VIN)) return Results.BadRequest(new { error = "VIN khĂ´ng Ä‘Æ°á»£c trá»‘ng!" });
                if (string.IsNullOrWhiteSpace(r.GpsId)) return Results.BadRequest(new { error = "GPS ID khĂ´ng Ä‘Æ°á»£c trá»‘ng!" });
                if (string.IsNullOrWhiteSpace(r.MapTime)) return Results.BadRequest(new { error = "Thá»i Ä‘iá»ƒm map khĂ´ng Ä‘Æ°á»£c trá»‘ng!" });
                if (!DateTime.TryParse(r.MapTime, out var mt)) return Results.BadRequest(new { error = "Thá»i Ä‘iá»ƒm map khĂ´ng pháº£i kiá»ƒu ngĂ y thĂ¡ng!" });
                var vin = r.VIN.Trim().ToUpperInvariant(); var gps = r.GpsId.Trim();
                var key = vin + "|" + gps;
                if (!seen.Add(key)) return Results.BadRequest(new { error = $"VIN: '{vin}' - GPS ID: '{gps}' bá»‹ láº·p trong file excel!" });
                parsed.Add((vin, gps, mt));
            }
            var batchNo = "SYNC" + DateTime.Now.ToString("yyMMddHHmmss");
            foreach (var (vin, gps, mt) in parsed)
                db.GpsVinSyncs.Add(new GpsVinSync { OrgId = t.OrgId, BatchNo = batchNo, VIN = vin, GpsId = gps, MapTime = mt });
            await db.SaveChangesAsync();
            return Results.Ok(new { batchNo, synced = parsed.Count, message = "Äá»“ng bá»™ thĂ nh cĂ´ng!" });
        }).RequireAuthorization();


        // ===== NhĂ  váº­n chuyá»ƒn xĂ¡c nháº­n biĂªn báº£n giao nháº­n (TranspDlvConfirm â€” port 1:1 FrmMngDlvMinutes, TERP.TranspClient) =====
        app.MapGet("/api/transpdlv", async (AppDbContext db, ITenantContext t, string? transporter, string? no, string? status) =>
        {
            var q = db.TranspDlvConfirms.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(transporter)) q = q.Where(m => m.TransporterCode == transporter);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(m => m.DlvMinutesNo.Contains(no!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(m => m.ConfirmStatus == status);
            var items = await q.OrderByDescending(m => m.Id).Take(500).Select(m => new
            {
                m.DlvMinutesNo, m.TransporterCode, m.DealerCode, m.ConfirmStatus, m.Remark, m.ConfirmDate, m.CreatedAt,
                m.FDlvMnStatus, m.TDlvMnStatus, m.FApprovedDate, m.FApprovedBy, m.TApprovedDate, m.TApprovedBy,
                m.TranspReqNo, m.TranspReqType, m.RefOrdNo, m.FStorageCode, m.TStorageCode, m.DlvStartDate, m.DlvEndDate,
                m.GPSDvNo, m.DlvEndGPSDateTime,
                // #1460 Â§12: nguá»“n `Sto_DlvMinutes_Get` (LIVE, BizHTC.Storage.DlvMinutes.cs:212) header SELECT lĂ 
                //   `sdm.*` â€” TOĂ€N Bá»˜ cá»™t `Sto_DlvMinutes`, cĂ¹ng lá»›p gap vá»›i #1458/#1459 (DealerDeal). Danh sĂ¡ch
                //   trÆ°á»›c Ä‘Ă¢y chá»‰ tráº£ 22 cá»™t; bá»• sung ná»‘t cĂ¡c cá»™t cĂ²n láº¡i cá»§a entity Ä‘á»ƒ khá»›p `sdm.*`.
                m.FAddress, m.TAddress, m.FProvinceCode, m.FDistrictCode, m.TProvinceCode, m.TDistrictCode,
                m.PlateNo, m.DriverId, m.TPlateNo, m.TDriverId, m.TDriverName,
                m.FRemark, m.TRemark, m.FStatusIaKm, m.TStatusIaKm, m.FStatusIaRemark, m.TStatusIaRemark,
                m.CorrectDate, m.CorrectBy, m.TFValReal, m.TPValReal, m.TFRemark, m.TFInputDate, m.TFInputBy,
                m.TGPSDvStatus, m.TFVCode, m.TPValSys, m.TPVCode, m.DlvEndGPSBy, m.GPSDvAddress, m.GPSDvResponse,
                m.DlvEndDateTime, m.DlvEndBy, m.LogLUDateTime, m.LogLUBy,
                cars = db.TranspDlvConfirmCars.Count(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/transpdlv", async (TranspDlvDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.TransporterCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘Æ¡n vá»‹ váº­n táº£i." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ xe trĂªn biĂªn báº£n giao nháº­n." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bá»‹ trĂ¹ng!" });
            var no = "BBGN" + DateTime.Now.ToString("yyMMddHHmmss");
            var m2 = new TranspDlvConfirm
            {
                OrgId = t.OrgId, DlvMinutesNo = no, TransporterCode = dto.TransporterCode.Trim(),
                DealerCode = dto.DealerCode ?? "", ConfirmStatus = "Pending",
                // Hai phĂ­a duyá»‡t Ä‘á»™c láº­p, Ä‘á»u báº¯t Ä‘áº§u á»Ÿ P (TConst.Stage.Pending).
                FDlvMnStatus = "P", TDlvMnStatus = "P",
                TranspReqNo = dto.TranspReqNo, TranspReqType = dto.TranspReqType, RefOrdNo = dto.RefOrdNo,
                FStorageCode = dto.FStorageCode, TStorageCode = dto.TStorageCode,
                FAddress = dto.FAddress, TAddress = dto.TAddress,
                DlvStartDate = dto.DlvStartDate, PlateNo = dto.PlateNo, DriverId = dto.DriverId
            };
            db.TranspDlvConfirms.Add(m2); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.TranspDlvConfirmCars.Add(new TranspDlvConfirmCar { OrgId = t.OrgId, TranspDlvConfirmId = m2.Id, VIN = c.VIN.Trim().ToUpperInvariant(), ModelCode = c.ModelCode ?? "" });
            await db.SaveChangesAsync();
            return Results.Ok(new { m2.DlvMinutesNo, cars = cars.Count });
        }).RequireAuthorization();


        app.MapGet("/api/transpdlv/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo == no);
            if (m is null) return Results.NotFound(new { no });
            var cars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id)
                .Select(c => new { c.VIN, c.ModelCode, c.FProvinceCode, c.TProvinceCode, c.FDistrictCode, c.TDistrictCode,
                    c.DriverCode, c.DlvStartDate, c.DlvEndDate }).ToListAsync();   // #1473 Â§12 â€” echo Ä‘á»§ 9 cá»™t entity (route twin /api/dlvminutes/{no} Ä‘Ă£ Ä‘á»§; bĂ i há»c #533/#539/#1461)
            return Results.Ok(new { m.DlvMinutesNo, m.TransporterCode, m.DealerCode, m.ConfirmStatus, m.Remark, m.ConfirmDate, m.CreatedAt,
                m.FDlvMnStatus, m.TDlvMnStatus, m.FApprovedDate, m.FApprovedBy, m.TApprovedDate, m.TApprovedBy,
                m.TranspReqNo, m.TranspReqType, m.RefOrdNo, m.FStorageCode, m.TStorageCode, m.DlvStartDate, m.DlvEndDate,
                m.GPSDvNo, m.DlvEndGPSDateTime,   // #1382 Â§12
                m.FAddress, m.TAddress, m.FProvinceCode, m.FDistrictCode, m.TProvinceCode, m.TDistrictCode,
                m.PlateNo, m.DriverId, m.TPlateNo, m.TDriverId, m.TDriverName, m.TGPSDvStatus,
                m.FRemark, m.TRemark, m.FStatusIaKm, m.TStatusIaKm, m.FStatusIaRemark, m.TStatusIaRemark,
                m.CorrectDate, m.CorrectBy, m.TFValReal, m.TPValReal, m.TFRemark, m.TFInputDate, m.TFInputBy,
                m.TFVCode, m.TPValSys, m.TPVCode, m.DlvEndGPSBy, m.GPSDvAddress, m.GPSDvResponse, m.DlvEndDateTime, m.DlvEndBy,   // #1439 Â§12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // Danh má»¥c má»¥c kiá»ƒm tra Ä‘á»ƒ client dá»±ng form (nguá»“n lĂ  cĂ¡c nhĂ£n cá»‘ Ä‘á»‹nh trĂªn FrmHTCNewDlvMinutes).
        app.MapGet("/api/transpdlv/checkitems", () => Results.Ok(new
        {
            count = dlvCheckItemCatalog.Length,
            groups = dlvCheckItemCatalog.GroupBy(i => i.Group)
                .Select(g => new { group = g.Key, items = g.Select(i => i.Code).ToArray() })
        })).RequireAuthorization();


        // Báº£ng kiá»ƒm tra tĂ¬nh tráº¡ng xe cá»§a má»™t biĂªn báº£n, kĂ¨m tráº¡ng thĂ¡i duyá»‡t hai phĂ­a.
        app.MapGet("/api/transpdlv/{no}/checkitems", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo == no);
            if (m is null) return Results.NotFound(new { no });
            var items = await db.DlvMinutesCheckItems
                .Where(i => i.OrgId == t.OrgId && i.TranspDlvConfirmId == m.Id)
                .Select(i => new { i.ItemGroup, i.ItemCode, i.FStatus, i.TStatus }).ToListAsync();
            return Results.Ok(new
            {
                m.DlvMinutesNo, m.TranspReqNo, m.TranspReqType,
                m.FDlvMnStatus, m.TDlvMnStatus, m.FApprovedDate, m.FApprovedBy, m.TApprovedDate, m.TApprovedBy,
                m.FStorageCode, m.TStorageCode, m.FAddress, m.TAddress, m.DlvStartDate, m.DlvEndDate,
                m.PlateNo, m.DriverId, m.TPlateNo, m.TDriverId, m.FRemark, m.TRemark,
                m.FStatusIaKm, m.TStatusIaKm, m.FStatusIaRemark, m.TStatusIaRemark,
                count = items.Count, items
            });
        }).RequireAuthorization();


        // Ghi báº£ng kiá»ƒm tra + thĂ´ng tin tuyáº¿n cá»§a Má»˜T phĂ­a (side = F bĂªn giao, T bĂªn nháº­n).
        // Nguá»“n chá»‰ cho sá»­a khi biĂªn báº£n CHÆ¯A duyá»‡t phĂ­a F (btnUpdate_Click).
        app.MapPost("/api/transpdlv/{no}/checkitems", async (
            string no, DlvCheckSheetDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo == no);
            if (m is null) return Results.NotFound(new { no });

            var side = (dto.Side ?? "").Trim().ToUpperInvariant();
            if (side is not ("F" or "T")) return Results.BadRequest(new { error = "Side = F (bĂªn giao) | T (bĂªn nháº­n)" });

            // Giá»¯ nguyĂªn cĂ¢u thĂ´ng bĂ¡o cá»§a form gá»‘c.
            if (m.FDlvMnStatus == "A")
                return Results.BadRequest(new { error = "BiĂªn báº£n giao nháº­n Ä‘Ă£ Ä‘Æ°á»£c phĂª duyá»‡t, khĂ´ng Ä‘Æ°á»£c phĂ©p sá»­a" });

            var lines = dto.Items ?? new();
            var unknown = lines.FirstOrDefault(l => !dlvCheckItemCodes.Contains((l.ItemCode ?? "").Trim()));
            if (unknown is not null)
                return Results.BadRequest(new { error = $"Má»¥c kiá»ƒm tra khĂ´ng há»£p lá»‡: {unknown.ItemCode}" });
            var duplicated = lines.GroupBy(l => l.ItemCode!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (duplicated is not null)
                return Results.BadRequest(new { error = $"Má»¥c kiá»ƒm tra {duplicated.Key} bá»‹ trĂ¹ng!" });

            var existing = await db.DlvMinutesCheckItems
                .Where(i => i.OrgId == t.OrgId && i.TranspDlvConfirmId == m.Id).ToListAsync();
            foreach (var line in lines)
            {
                var code = line.ItemCode!.Trim();
                var row = existing.FirstOrDefault(i => string.Equals(i.ItemCode, code, StringComparison.OrdinalIgnoreCase));
                if (row is null)
                {
                    row = new DlvMinutesCheckItem
                    {
                        OrgId = t.OrgId, TranspDlvConfirmId = m.Id, ItemCode = code,
                        ItemGroup = dlvCheckItemCatalog.First(i => string.Equals(i.Code, code, StringComparison.OrdinalIgnoreCase)).Group
                    };
                    db.DlvMinutesCheckItems.Add(row);
                    existing.Add(row);
                }
                // Chá»‰ ghi Ä‘Ă¨ cá»™t cá»§a Ä‘Ăºng phĂ­a Ä‘ang nháº­p â€” phĂ­a kia giá»¯ nguyĂªn káº¿t quáº£ Ä‘Ă£ cháº¥m.
                if (side == "F") row.FStatus = line.Status; else row.TStatus = line.Status;
            }

            if (side == "F")
            {
                m.FStorageCode = dto.StorageCode ?? m.FStorageCode;
                m.FAddress = dto.Address ?? m.FAddress;
                m.PlateNo = dto.PlateNo ?? m.PlateNo;
                m.DriverId = dto.DriverId ?? m.DriverId;
                m.FRemark = dto.Remark ?? m.FRemark;
                m.FStatusIaKm = dto.StatusIaKm ?? m.FStatusIaKm;
                m.FStatusIaRemark = dto.StatusIaRemark ?? m.FStatusIaRemark;
                m.DlvStartDate = dto.DlvDate ?? m.DlvStartDate;
            }
            else
            {
                m.TStorageCode = dto.StorageCode ?? m.TStorageCode;
                m.TAddress = dto.Address ?? m.TAddress;
                m.TPlateNo = dto.PlateNo ?? m.TPlateNo;
                m.TDriverId = dto.DriverId ?? m.TDriverId;
                m.TRemark = dto.Remark ?? m.TRemark;
                m.TStatusIaKm = dto.StatusIaKm ?? m.TStatusIaKm;
                m.TStatusIaRemark = dto.StatusIaRemark ?? m.TStatusIaRemark;
                m.DlvEndDate = dto.DlvDate ?? m.DlvEndDate;
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { m.DlvMinutesNo, side, saved = lines.Count });
        }).RequireAuthorization();


        // â ï¸ #200 Há»¢P NHáº¤T â€” ÄĂƒ Bá» `POST /api/transpdlv/{no}/approve`: **trĂ¹ng láº·p** vá»›i
        //    `POST /api/dlvminutes/{no}/approve` (#159). Hai route cĂ¹ng ghi Má»˜T báº£ng (`TranspDlvConfirms`) vĂ  cĂ¹ng
        //    port Má»˜T hĂ m nguá»“n `Sto_DlvMinutes_Approve_New20190416` â€” vi pháº¡m Â§1, chá»‰ lá»™ ra khi audit ná»£ sweep #194.
        //    Â· Báº£n #159 cĂ³ **side-effect ghi ngÆ°á»£c ngĂ y xuáº¥t kho lĂªn 4 chá»©ng tá»« nguá»“n**; báº£n nĂ y KHĂ”NG cĂ³ â‡’ gá»i nháº§m
        //      route sáº½ duyá»‡t biĂªn báº£n mĂ  bá» tráº¯ng toĂ n bá»™ side-effect.
        //    Â· Äá»•i láº¡i, báº£n nĂ y cĂ³ guard `FDlvMnStatus == "P"` mĂ  #159 thiáº¿u â‡’ Ä‘Ă£ **mang guard sang báº£n #159**
        //      trÆ°á»›c khi gá»¡ (Ä‘Ăºng luáº­t `C0-ducentesimusnonagesimusprimus`: khĂ´ng Ä‘Æ°á»£c gá»¡ máº¥t thá»© chá»‰ báº£n kia cĂ³).
        //    Â· `side=T` lĂ  **Bá»A**: chá»¯ kĂ½ nguá»“n chá»‰ cĂ³ `strDlvMnNo` + `strFromFlagUnapprove`, khĂ´ng cĂ³ tham sá»‘ phĂ­a;
        //      dĂ²ng ghi `TDlvMnStatus` trong nguá»“n bá»‹ comment cá»‘ Ă½ (--20131126). KhĂ´ng lá»‡nh nĂ o cá»§a WS duyá»‡t phĂ­a T.
        //    đŸ”´ TWIN FILE: `Sto_DlvMinutes_Approve_New20190416` cĂ³ á»Ÿ Cáº¢ `DataWH/Biz.HTC.WH.cs:138340` LáºªN
        //      `DataWH/Biz.HTC.WH.Rel.20230823.cs:130768`; file `.Rel.20230823.cs` **khĂ´ng cĂ³ trong csproj** â‡’ FILE CHáº¾T.
        //      Báº£n LIVE lĂ  `Biz.HTC.WH.cs` (csproj dĂ²ng 272) â€” Ä‘Ăºng báº£n #159 Ä‘Ă£ dĂ¹ng.

        // Sá»­a thĂ´ng tin bĂ n giao cho Ä‘áº¡i lĂ½ â€” chá»‰ má»Ÿ khi Cáº¢ HAI phĂ­a Ä‘Ă£ duyá»‡t (btnUpdateDealer_Click).
        app.MapPost("/api/transpdlv/{no}/updatedealer", async (
            string no, DlvUpdateDealerDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo == no);
            if (m is null) return Results.NotFound(new { no });

            if (m.FDlvMnStatus != "A" || m.TDlvMnStatus != "A")
                return Results.BadRequest(new { error = "BiĂªn báº£n bĂ n gian chÆ°a phĂª duyá»‡t, khĂ´ng Ä‘Æ°á»£c phĂ©p sá»­a cho Ä‘áº¡i lĂ½" });

            if (!string.IsNullOrWhiteSpace(dto.DealerCode)) m.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            m.TAddress = dto.TAddress ?? m.TAddress;
            m.DlvEndDate = dto.DlvEndDate ?? m.DlvEndDate;
            m.TRemark = dto.TRemark ?? m.TRemark;

            await db.SaveChangesAsync();
            return Results.Ok(new { m.DlvMinutesNo, m.DealerCode, m.TAddress, m.DlvEndDate });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o bĂ¡n hĂ ng HMC (HmcSalesRecord â€” port 1:1 FrmHMCReport, SalesDealer) =====
        app.MapPost("/api/hmcsales", async (HmcSalesDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.VIN)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ khung (VIN)." });
            if (dto.TransactionDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y giao dá»‹ch." });
            var r = new HmcSalesRecord { OrgId = t.OrgId, VIN = dto.VIN.Trim().ToUpperInvariant(), DealerCode = dto.DealerCode ?? "", ModelCode = dto.ModelCode ?? "", TransactionDate = dto.TransactionDate.Value, DeliveryType = dto.DeliveryType ?? "", SalesType = dto.SalesType ?? "" };
            db.HmcSalesRecords.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.VIN });
        }).RequireAuthorization();


        // BĂ¡o cĂ¡o HMC theo khoáº£ng ngĂ y: dĂ²ng theo VIN (ngĂ y yyyyMMdd, loáº¡i giao, loáº¡i bĂ¡n tĂ¡ch N/O) + tá»•ng há»£p.
        app.MapGet("/api/hmcreport", async (AppDbContext db, ITenantContext t, DateTime? from, DateTime? to, string? dealer) =>
        {
            var q = db.HmcSalesRecords.Where(r => r.OrgId == t.OrgId);
            if (from is not null) q = q.Where(r => r.TransactionDate >= from.Value.Date);
            if (to is not null) q = q.Where(r => r.TransactionDate < to.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            var recs = await q.OrderBy(r => r.TransactionDate).Take(2000).AsNoTracking().ToListAsync();
            var rows = recs.Select(r => new
            {
                transactionDate = r.TransactionDate.ToString("yyyyMMdd"),
                r.VIN, r.DealerCode, r.ModelCode, r.DeliveryType, r.SalesType,
                n = r.SalesType.Length >= 1 ? r.SalesType.Substring(0, 1) : "",   // kĂ½ tá»± 1 (field N)
                o = r.SalesType.Length >= 2 ? r.SalesType.Substring(1, 1) : "",   // kĂ½ tá»± 2 (field O)
                r.CreatedAt   // #1275 Â§12
            }).ToList();
            var byDelivery = recs.GroupBy(r => string.IsNullOrEmpty(r.DeliveryType) ? "(chÆ°a rĂµ)" : r.DeliveryType)
                .Select(g => new { deliveryType = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var bySalesType = recs.GroupBy(r => string.IsNullOrEmpty(r.SalesType) ? "(chÆ°a rĂµ)" : r.SalesType)
                .Select(g => new { salesType = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            return Results.Ok(new { total = rows.Count, byDelivery, bySalesType, rows });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o back-order / Ä‘Æ¡n hĂ ng chÆ°a giao (BackOrder â€” port 1:1 FrmBackOrderByModel + FrmBackOrderByDealer) =====
        app.MapPost("/api/backorder", async (BackOrderDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p model." });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Ä‘áº¡i lĂ½." });
            if (dto.QtyOrder <= 0) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng Ä‘áº·t pháº£i > 0." });
            var deliv = Math.Max(0, Math.Min(dto.QtyDelivered, dto.QtyOrder));
            var b = new BackOrder { OrgId = t.OrgId, DealerCode = dto.DealerCode.Trim(), DealerName = dto.DealerName ?? "", ModelCode = dto.ModelCode.Trim(), SpecDesc = dto.SpecDesc ?? "", QtyOrder = dto.QtyOrder, QtyDelivered = deliv };
            db.BackOrders.Add(b); await db.SaveChangesAsync();
            return Results.Ok(new { b.ModelCode, b.DealerCode, backOrder = b.QtyOrder - b.QtyDelivered });
        }).RequireAuthorization();


        // BĂ¡o cĂ¡o back-order theo MODEL (gom theo model/spec).
        app.MapGet("/api/backorder/bymodel", async (AppDbContext db, ITenantContext t, string? dealer) =>
        {
            var q = db.BackOrders.Where(b => b.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(b => b.DealerCode == dealer);
            var recs = await q.AsNoTracking().ToListAsync();
            var rows = recs.GroupBy(b => new { b.ModelCode, b.SpecDesc })
                .Select(g => new { modelCode = g.Key.ModelCode, specDesc = g.Key.SpecDesc, qtyOrder = g.Sum(x => x.QtyOrder), qtyDelivered = g.Sum(x => x.QtyDelivered), backOrder = g.Sum(x => x.QtyOrder - x.QtyDelivered) })
                .Where(x => true).OrderByDescending(x => x.backOrder).ToList();
            return Results.Ok(new { totalBackOrder = rows.Sum(x => x.backOrder), rows });
        }).RequireAuthorization();


        // BĂ¡o cĂ¡o back-order theo Äáº I LĂ (gom theo Ä‘áº¡i lĂ½).
        app.MapGet("/api/backorder/bydealer", async (AppDbContext db, ITenantContext t, string? model) =>
        {
            var q = db.BackOrders.Where(b => b.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(b => b.ModelCode == model);
            var recs = await q.AsNoTracking().ToListAsync();
            var rows = recs.GroupBy(b => new { b.DealerCode, b.DealerName })
                .Select(g => new { dealerCode = g.Key.DealerCode, dealerName = g.Key.DealerName, qtyOrder = g.Sum(x => x.QtyOrder), qtyDelivered = g.Sum(x => x.QtyDelivered), backOrder = g.Sum(x => x.QtyOrder - x.QtyDelivered) })
                .OrderByDescending(x => x.backOrder).ToList();
            return Results.Ok(new { totalBackOrder = rows.Sum(x => x.backOrder), rows });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o báº£o lĂ£nh Ä‘áº¿n háº¡n thanh toĂ¡n (port 1:1 FrmBLDenHanThanhToan) â€” tĂ¡i dĂ¹ng BankGuarantee =====
        app.MapGet("/api/report/bldenhan", async (AppDbContext db, ITenantContext t, DateTime? from, DateTime? to) =>
        {
            if (from is null) return Results.BadRequest(new { error = "Pháº£i chá»n ngĂ y bĂ¡o cĂ¡o tá»«" });
            var toDate = to ?? DateTime.Today;
            if (toDate.Date > DateTime.Today) return Results.BadRequest(new { error = "NgĂ y káº¿t thĂºc báº£o lĂ£nh Ä‘áº¿n khĂ´ng Ä‘Æ°á»£c lá»›n hÆ¡n ngĂ y hiá»‡n táº¡i!" });
            var f = from.Value.Date; var e = toDate.Date.AddDays(1);
            // BL Ä‘áº¿n háº¡n = ngĂ y háº¿t háº¡n (DateExpired) rÆ¡i vĂ o [from, to], Ä‘Ă£ duyá»‡t, chÆ°a táº¥t toĂ¡n.
            var recs = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId && g.Status == "Approved" && g.FlagSettled != "1"
                            && g.DateExpired != null && g.DateExpired >= f && g.DateExpired < e).AsNoTracking().ToListAsync();
            var detail = recs.OrderBy(g => g.DateExpired).Select(g => new
            {
                g.GuaranteeNo, g.DealerCode, g.BankCode, g.BankGuaranteeNo, g.TotalAmount,
                dateExpired = g.DateExpired!.Value.ToString("yyyy-MM-dd"),
                daysLeft = (int)(g.DateExpired!.Value.Date - DateTime.Today).TotalDays
            }).ToList();
            var byBank = recs.GroupBy(g => string.IsNullOrEmpty(g.BankCode) ? "(chÆ°a rĂµ)" : g.BankCode)
                .Select(g => new { bankCode = g.Key, count = g.Count(), totalAmount = g.Sum(x => x.TotalAmount) })
                .OrderByDescending(x => x.totalAmount).ToList();
            return Results.Ok(new { total = detail.Count, totalAmount = recs.Sum(g => g.TotalAmount), byBank, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o dÆ° ná»£ báº£o lĂ£nh (port 1:1 FrmBaocaoBaolanh) â€” tĂ¡i dĂ¹ng BankGuarantee, gom theo NH + tráº¡ng thĂ¡i =====
        app.MapGet("/api/report/guarantee", async (AppDbContext db, ITenantContext t, string? grtNo, DateTime? openFrom, DateTime? openTo, string? bank) =>
        {
            var q = db.BankGuarantees.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(grtNo)) q = q.Where(g => g.GuaranteeNo.Contains(grtNo!) || g.BankGuaranteeNo.Contains(grtNo!));
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(g => g.BankCode == bank);
            if (openFrom is not null) q = q.Where(g => g.DateOpen != null && g.DateOpen >= openFrom.Value.Date);
            if (openTo is not null) q = q.Where(g => g.DateOpen != null && g.DateOpen < openTo.Value.Date.AddDays(1));
            var recs = await q.AsNoTracking().ToListAsync();
            // DÆ° ná»£ BL = tá»•ng giĂ¡ trá»‹ BL Ä‘Ă£ duyá»‡t, CHÆ¯A táº¥t toĂ¡n.
            decimal Debit(BankGuarantee g) => g.Status == "Approved" && g.FlagSettled != "1" ? g.TotalAmount : 0;
            var byBank = recs.GroupBy(g => string.IsNullOrEmpty(g.BankCode) ? "(chÆ°a rĂµ)" : g.BankCode)
                .Select(g => new { bankCode = g.Key, count = g.Count(), totalAmount = g.Sum(x => x.TotalAmount), debit = g.Sum(Debit), settled = g.Count(x => x.FlagSettled == "1") })
                .OrderByDescending(x => x.debit).ToList();
            var byStatus = recs.GroupBy(g => g.Status)
                .Select(g => new { status = g.Key, count = g.Count(), totalAmount = g.Sum(x => x.TotalAmount) })
                .OrderByDescending(x => x.count).ToList();
            var detail = recs.OrderByDescending(g => g.DateOpen).Take(500).Select(g => new
            {
                g.GuaranteeNo, g.DealerCode, g.BankCode, g.BankGuaranteeNo, g.TotalAmount, g.Status, g.FlagSettled,
                dateOpen = g.DateOpen != null ? g.DateOpen.Value.ToString("yyyy-MM-dd") : "",
                debit = Debit(g),
                g.TermActual, g.TermWarning, g.RemarkReject, g.ApprovedBy, g.BankCodeMonitor, g.BankBUCode
            }).ToList();
            return Results.Ok(new { total = recs.Count, totalDebit = recs.Sum(Debit), totalAmount = recs.Sum(g => g.TotalAmount), byBank, byStatus, detail });
        }).RequireAuthorization();


        // Cáº­p nháº­t ngĂ y má»‘c SO theo lĂ´ (port 1:1 FrmMng_SO_Approved_Date, 2010.HTC): ngĂ y duyá»‡t / háº¿t háº¡n nghÄ©a vá»¥ cá»c / háº¿t háº¡n BL / Ä‘áº¿n háº¡n giao xe.
        app.MapGet("/api/salesorders/sodates", async (AppDbContext db, ITenantContext t, string? dealer, string? so) =>
        {
            var q = db.SalesOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(o => o.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(so)) q = q.Where(o => o.SoCode.Contains(so!));
            var items = await q.OrderByDescending(o => o.Id).Take(500).Select(o => new {
                o.SoCode, o.DealerCode, o.Status, o.ApprovedDate, o.DepositDutyEndDate, o.GrtEndDate, o.CarDueDate, o.PenalizeActual
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalPenalize = items.Sum(x => x.PenalizeActual), items });
        }).RequireAuthorization();


        app.MapPost("/api/salesorders/edit-dates", async (SoEditDatesDto dto, AppDbContext db, ITenantContext t) =>
        {
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.SOCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ SO thay Ä‘á»•i." });
            foreach (var l in lines)
                if (l.DepositDutyEndDate.HasValue && l.CarDueDate.HasValue && l.CarDueDate < l.DepositDutyEndDate)
                    return Results.BadRequest(new { error = $"SO {l.SOCode}: ngĂ y Ä‘áº¿n háº¡n giao xe pháº£i >= ngĂ y háº¿t háº¡n nghÄ©a vá»¥ cá»c." });
            var codes = lines.Select(l => l.SOCode!.Trim()).ToHashSet();
            var orders = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && codes.Contains(o.SoCode)).ToListAsync();
            var byCode = orders.ToDictionary(o => o.SoCode, o => o);
            int updated = 0; var notFound = new List<string>();
            foreach (var l in lines)
            {
                var code = l.SOCode!.Trim();
                if (!byCode.TryGetValue(code, out var o)) { notFound.Add(code); continue; }
                if (l.ApprovedDate.HasValue) o.ApprovedDate = l.ApprovedDate;
                if (l.ApprovedDate2.HasValue) o.ApprovedDate2 = l.ApprovedDate2;   // Â§12 #B365
                if (l.DepositDutyEndDate.HasValue) o.DepositDutyEndDate = l.DepositDutyEndDate;
                if (l.GrtEndDate.HasValue) o.GrtEndDate = l.GrtEndDate;
                if (l.CarDueDate.HasValue) o.CarDueDate = l.CarDueDate;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // Cáº­p nháº­t tiá»n pháº¡t tráº£ cháº­m thá»±c táº¿ theo SO (port 1:1 FrmUpdatePenaltyPmtDelayReal, 2010.HTC).
        app.MapPost("/api/salesorders/edit-penalty", async (SoEditPenaltyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.SOCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ SO thay Ä‘á»•i." });
            if (lines.Any(l => l.PenalizeActual < 0)) return Results.BadRequest(new { error = "Tiá»n pháº¡t khĂ´ng Ä‘Æ°á»£c Ă¢m." });
            var codes = lines.Select(l => l.SOCode!.Trim()).ToHashSet();
            var orders = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && codes.Contains(o.SoCode)).ToListAsync();
            var byCode = orders.ToDictionary(o => o.SoCode, o => o);
            int updated = 0; var notFound = new List<string>();
            foreach (var l in lines)
            {
                var code = l.SOCode!.Trim();
                if (!byCode.TryGetValue(code, out var o)) { notFound.Add(code); continue; }
                o.PenalizeActual = l.PenalizeActual; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, totalPenalize = orders.Sum(o => o.PenalizeActual), notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o bĂ¡n hĂ ng Ä‘áº¡i lĂ½ (port 1:1 FrmBanHangDL) â€” tĂ¡i dĂ¹ng SalesOrder + SalesOrderLine =====
        app.MapGet("/api/report/salesbydealer", async (AppDbContext db, ITenantContext t, string? dealer, string? status, string? orderType, DateTime? from, DateTime? to) =>
        {
            var q = db.SalesOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(o => o.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status);
            if (!string.IsNullOrWhiteSpace(orderType)) q = q.Where(o => o.OrderType == orderType);
            if (from is not null) q = q.Where(o => o.CreatedAt >= from.Value.Date);
            if (to is not null) q = q.Where(o => o.CreatedAt < to.Value.Date.AddDays(1));
            var orders = await q.AsNoTracking().ToListAsync();
            var ids = orders.Select(o => o.Id).ToHashSet();
            var lines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.SalesOrderId)).AsNoTracking().ToListAsync();
            var lineByOrder = lines.GroupBy(l => l.SalesOrderId).ToDictionary(g => g.Key, g => g.ToList());
            int ReqQty(long oid) => lineByOrder.TryGetValue(oid, out var ls) ? ls.Sum(x => x.RequestedQuantity) : 0;
            int AppQty(long oid) => lineByOrder.TryGetValue(oid, out var ls) ? ls.Sum(x => x.ApprovedQuantity ?? 0) : 0;
            decimal Amount(long oid) => lineByOrder.TryGetValue(oid, out var ls) ? ls.Sum(x => x.UnitPrice * x.RequestedQuantity) : 0;
            var byDealer = orders.GroupBy(o => string.IsNullOrEmpty(o.DealerCode) ? "(chÆ°a rĂµ)" : o.DealerCode)
                .Select(g => new { dealerCode = g.Key, orders = g.Count(), reqQty = g.Sum(o => ReqQty(o.Id)), appQty = g.Sum(o => AppQty(o.Id)), amount = g.Sum(o => Amount(o.Id)) })
                .OrderByDescending(x => x.amount).ToList();
            var byStatus = orders.GroupBy(o => o.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var detail = orders.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.SoCode, o.DealerCode, o.OrderType, o.PayType, o.Status, createdAt = o.CreatedAt.ToString("yyyy-MM-dd"),
                reqQty = ReqQty(o.Id), appQty = AppQty(o.Id), amount = Amount(o.Id)
            }).ToList();
            return Results.Ok(new { totalOrders = orders.Count, totalReqQty = orders.Sum(o => ReqQty(o.Id)), totalAmount = orders.Sum(o => Amount(o.Id)), byDealer, byStatus, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o tá»•ng há»£p (port 1:1 FrmBaoCaoTongHop) â€” dashboard gá»™p cĂ¡c entity chĂ­nh, tĂ¡i dĂ¹ng =====
        app.MapGet("/api/report/summary", async (AppDbContext db, ITenantContext t) =>
        {
            var org = t.OrgId;
            // ÄÆ¡n hĂ ng bĂ¡n
            var so = await db.SalesOrders.Where(o => o.OrgId == org).Select(o => o.Status).ToListAsync();
            var soLineAmt = await db.SalesOrderLines.Where(l => l.OrgId == org).SumAsync(l => (decimal?)(l.UnitPrice * l.RequestedQuantity)) ?? 0;
            // BĂ¡n buĂ´n ÄL->ÄL
            // #B09: sau há»£p nháº¥t song trĂ¹ng #5, bĂ¡n buĂ´n ÄLâ†’ÄL náº±m trong `DealerDeal` (DLS_Deal) â€” nháº­n diá»‡n báº±ng
            // `DealerCodeBuyer` khĂ¡c rá»—ng; tiá»n láº¥y tá»« Î£ `PriceAFVAT` cá»§a dĂ²ng (Ä‘áº§u giao dá»‹ch khĂ´ng cĂ³ cá»™t tá»•ng).
            var wsDeals = await db.DealerDeals.Where(w => w.OrgId == org && w.DealerCodeBuyer != null && w.DealerCodeBuyer != "").Select(w => w.Id).ToListAsync();
            var wsAmount = await db.DealerDealDetails.Where(c => c.OrgId == org && wsDeals.Contains(c.DealId)).SumAsync(c => (decimal?)c.PriceAFVAT) ?? 0m;
            // Báº£o lĂ£nh ngĂ¢n hĂ ng
            var grt = await db.BankGuarantees.Where(g => g.OrgId == org).Select(g => new { g.Status, g.FlagSettled, g.TotalAmount }).ToListAsync();
            // Phiáº¿u thanh toĂ¡n
            var pm = await db.PmtPayments.Where(p => p.OrgId == org).Select(p => new { p.PaymentStatus, p.TotalAmount }).ToListAsync();
            // Há»£p Ä‘á»“ng Ä‘áº¡i lĂ½ bĂ¡n láº»
            var dc = await db.DlrContracts.Where(c => c.OrgId == org).CountAsync();
            // Back-order
            var bo = await db.BackOrders.Where(b => b.OrgId == org).Select(b => new { b.QtyOrder, b.QtyDelivered }).ToListAsync();

            var summary = new
            {
                salesOrders = new { count = so.Count, byStatus = so.GroupBy(s => s).Select(g => new { status = g.Key, count = g.Count() }).ToList(), totalAmount = soLineAmt },
                // #B09: bá» `confirmed` â€” `DLS_Deal` khĂ´ng cĂ³ cá»™t tráº¡ng thĂ¡i (Draft/Confirmed/Cancelled lĂ  Bá»A).
                wholesaleDeals = new { count = wsDeals.Count, totalAmount = wsAmount },
                guarantees = new { count = grt.Count, approved = grt.Count(g => g.Status == "Approved"), debit = grt.Where(g => g.Status == "Approved" && g.FlagSettled != "1").Sum(g => g.TotalAmount), settled = grt.Count(g => g.FlagSettled == "1") },
                payments = new { count = pm.Count, approved = pm.Count(p => p.PaymentStatus == "A" /* #351: tá»« vá»±ng Stage (migration #202 Approvedâ†’A) */), totalAmount = pm.Sum(p => p.TotalAmount) },
                dealerContracts = new { count = dc },
                backOrder = new { totalOrder = bo.Sum(b => b.QtyOrder), totalDelivered = bo.Sum(b => b.QtyDelivered), backOrder = bo.Sum(b => b.QtyOrder - b.QtyDelivered) }
            };
            return Results.Ok(summary);
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o tĂ¬nh tráº¡ng hiá»‡u lá»±c báº£o lĂ£nh (port 1:1 FrmBCTinhTrangHoSoHieuLucBaoLanh) â€” tĂ¡i dĂ¹ng BankGuarantee =====
        app.MapGet("/api/report/grtvalidity", async (AppDbContext db, ITenantContext t, string? bank, int? soonDays) =>
        {
            var soon = soonDays is > 0 ? soonDays.Value : 30;   // ngÆ°á»¡ng "sáº¯p háº¿t háº¡n" (máº·c Ä‘á»‹nh 30 ngĂ y)
            var q = db.BankGuarantees.Where(g => g.OrgId == t.OrgId && g.Status == "Approved" && g.FlagSettled != "1");
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(g => g.BankCode == bank);
            var recs = await q.AsNoTracking().ToListAsync();
            var today = DateTime.Today;
            string Classify(BankGuarantee g)
            {
                if (g.DateExpired is null) return "NoDate";
                var days = (g.DateExpired.Value.Date - today).Days;
                if (days < 0) return "Expired";
                if (days <= soon) return "ExpiringSoon";
                return "Valid";
            }
            var detail = recs.OrderBy(g => g.DateExpired ?? DateTime.MaxValue).Take(500).Select(g => new
            {
                g.GuaranteeNo, g.DealerCode, g.BankCode, g.BankGuaranteeNo, g.TotalAmount,
                dateExpired = g.DateExpired != null ? g.DateExpired.Value.ToString("yyyy-MM-dd") : "",
                daysLeft = g.DateExpired != null ? (int)(g.DateExpired.Value.Date - today).TotalDays : (int?)null,
                validity = Classify(g)
            }).ToList();
            var byValidity = recs.GroupBy(Classify)
                .Select(g => new { validity = g.Key, count = g.Count(), totalAmount = g.Sum(x => x.TotalAmount) }).ToList();
            return Results.Ok(new
            {
                soonDays = soon,
                total = recs.Count,
                valid = recs.Count(g => Classify(g) == "Valid"),
                expiringSoon = recs.Count(g => Classify(g) == "ExpiringSoon"),
                expired = recs.Count(g => Classify(g) == "Expired"),
                byValidity, detail
            });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o phiáº¿u thanh toĂ¡n ngĂ¢n hĂ ng (port 1:1 bĂ¡o cĂ¡o Pmt_PM) â€” tĂ¡i dĂ¹ng BankPayment =====
        app.MapGet("/api/report/payment", async (AppDbContext db, ITenantContext t, string? bank, string? status, string? dealer, DateTime? from, DateTime? to) =>
        {
            var q = db.PmtPayments.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(p => p.BankCodeReceive == bank || p.BankCodeSend == bank);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.PaymentStatus == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            if (from is not null) q = q.Where(p => p.CreatedDate >= from.Value.Date);
            if (to is not null) q = q.Where(p => p.CreatedDate < to.Value.Date.AddDays(1));
            var recs = await q.AsNoTracking().ToListAsync();
            var byBank = recs.GroupBy(p => string.IsNullOrEmpty(p.BankCodeReceive) ? "(chÆ°a rĂµ)" : p.BankCodeReceive)
                .Select(g => new { bankCode = g.Key, count = g.Count(), totalAmount = g.Sum(x => x.TotalAmount), approved = g.Count(x => x.PaymentStatus == "A" /* #351: tá»« vá»±ng Stage (migration #202 Approvedâ†’A) */) })
                .OrderByDescending(x => x.totalAmount).ToList();
            var byStatus = recs.GroupBy(p => p.PaymentStatus).Select(g => new { status = g.Key, count = g.Count(), totalAmount = g.Sum(x => x.TotalAmount) }).OrderByDescending(x => x.count).ToList();
            var byFunds = recs.GroupBy(p => string.IsNullOrEmpty(p.Funds) ? "(chÆ°a rĂµ)" : p.Funds).Select(g => new { funds = g.Key, count = g.Count(), totalAmount = g.Sum(x => x.TotalAmount) }).OrderByDescending(x => x.totalAmount).ToList();
            var detail = recs.OrderByDescending(p => p.Id).Take(500).Select(p => new
            {
                p.PaymentNo, p.BankPaymentNo, p.DealerCode, p.BankCodeSend, p.BankCodeReceive, p.Funds, p.TotalAmount, p.PaymentStatus, p.AccountingRecordNo,
                createdAt = p.CreatedDate.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = recs.Count, totalAmount = recs.Sum(p => p.TotalAmount), approvedAmount = recs.Where(p => p.PaymentStatus == "A" /* #351: tá»« vá»±ng Stage (migration #202 Approvedâ†’A) */).Sum(p => p.TotalAmount), byBank, byStatus, byFunds, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o hĂ³a Ä‘Æ¡n VAT HTC (port 1:1 bĂ¡o cĂ¡o VAT_HTCInvoice) â€” tĂ¡i dĂ¹ng VatInvoice + VatInvoiceCar =====
        app.MapGet("/api/report/vatinvoice", async (AppDbContext db, ITenantContext t, string? dealer, string? status, string? adjType, DateTime? from, DateTime? to) =>
        {
            var q = db.VatInvoices.Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(v => v.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(v => v.VatHTCStatus == status);
            if (adjType == "adj") q = q.Where(v => v.InvoiceAdjType != "");
            else if (adjType == "root") q = q.Where(v => v.InvoiceAdjType == "");
            if (from is not null) q = q.Where(v => v.CreatedAt >= from.Value.Date);
            if (to is not null) q = q.Where(v => v.CreatedAt < to.Value.Date.AddDays(1));
            var invs = await q.AsNoTracking().ToListAsync();
            var ids = invs.Select(v => v.Id).ToHashSet();
            var carAgg = await db.VatInvoiceCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.VatInvoiceId))
                .GroupBy(c => c.VatInvoiceId).Select(g => new { g.Key, cars = g.Count(), amount = g.Sum(x => x.HTCUnitPrice) }).ToListAsync();
            var carMap = carAgg.ToDictionary(x => x.Key, x => (x.cars, x.amount));
            int Cars(long id) => carMap.TryGetValue(id, out var v) ? v.cars : 0;
            decimal Amt(long id) => carMap.TryGetValue(id, out var v) ? v.amount : 0;
            var byDealer = invs.GroupBy(v => string.IsNullOrEmpty(v.DealerCode) ? "(chÆ°a rĂµ)" : v.DealerCode)
                .Select(g => new { dealerCode = g.Key, count = g.Count(), cars = g.Sum(v => Cars(v.Id)), amount = g.Sum(v => Amt(v.Id)) }).OrderByDescending(x => x.amount).ToList();
            var byStatus = invs.GroupBy(v => v.VatHTCStatus).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var detail = invs.OrderByDescending(v => v.Id).Take(500).Select(v => new
            {
                v.HTCInvoiceCode, v.HTCInvoiceNo, v.InvoiceIDCode, v.DealerCode, v.VAT, v.InvoiceAdjType, v.VatHTCStatus, v.OS_HDDT_InvoiceCode,
                cars = Cars(v.Id), amount = Amt(v.Id), createdAt = v.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = invs.Count, totalCars = invs.Sum(v => Cars(v.Id)), totalAmount = invs.Sum(v => Amt(v.Id)),
                pending = invs.Count(v => v.VatHTCStatus == "P"), issued = invs.Count(v => v.VatHTCStatus == "F"),
                cancelled = invs.Count(v => v.VatHTCStatus == "C"), rejected = invs.Count(v => v.VatHTCStatus == "R"), byDealer, byStatus, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o bĂ¡n buĂ´n ÄLâ†’ÄL (port 1:1 bĂ¡o cĂ¡o Deal To Dealer) =====
        // #B09: Ä‘á»c tháº³ng báº£ng CHUáº¨N `DealerDeal`/`DealerDealDetail` (`DLS_Deal`/`DLS_DealDetail`) sau khi há»£p nháº¥t
        //       song trĂ¹ng #5. TrÆ°á»›c Ä‘Ă³ bĂ¡o cĂ¡o Ä‘á»c `WholesaleDeal` nĂªn **khĂ´ng tháº¥y** giao dá»‹ch nĂ o ghi qua
        //       `/api/dealerdeals/todealer` â€” vĂ  ngÆ°á»£c láº¡i. Tiá»n tá»‡ láº¥y tá»« Î£ `PriceAFVAT` cá»§a dĂ²ng, Ä‘Ăºng nguá»“n
        //       (Ä‘áº§u `DLS_Deal` KHĂ”NG cĂ³ cá»™t tá»•ng tiá»n).
        // đŸ”´ Bá» bá»™ lá»c/nhĂ³m theo `status`: `DLS_Deal` khĂ´ng cĂ³ cá»™t tráº¡ng thĂ¡i nĂ o (Draft/Confirmed/Cancelled lĂ  Bá»A).
        app.MapGet("/api/report/wholesale", async (AppDbContext db, ITenantContext t, string? buyer, string? salesman, DateTime? from, DateTime? to) =>
        {
            var q = db.DealerDeals.Where(w => w.OrgId == t.OrgId && w.DealerCodeBuyer != null && w.DealerCodeBuyer != "");
            if (!string.IsNullOrWhiteSpace(buyer)) q = q.Where(w => w.DealerCodeBuyer == buyer);
            if (!string.IsNullOrWhiteSpace(salesman)) q = q.Where(w => w.SalesManCode == salesman);
            if (from is not null) q = q.Where(w => w.CreatedAt >= from.Value.Date);
            if (to is not null) q = q.Where(w => w.CreatedAt < to.Value.Date.AddDays(1));
            var deals = await q.AsNoTracking().ToListAsync();
            var ids = deals.Select(d => d.Id).ToHashSet();
            var lines = await db.DealerDealDetails.Where(c => c.OrgId == t.OrgId && ids.Contains(c.DealId))
                .GroupBy(c => c.DealId).Select(g => new { g.Key, cars = g.Count(), amount = g.Sum(x => x.PriceAFVAT) }).ToListAsync();
            var carMap = lines.ToDictionary(x => x.Key, x => x.cars);
            var amtMap = lines.ToDictionary(x => x.Key, x => x.amount);
            int Cars(long id) => carMap.TryGetValue(id, out var v) ? v : 0;
            decimal Amt(long id) => amtMap.TryGetValue(id, out var v) ? v : 0m;
            var byBuyer = deals.GroupBy(d => string.IsNullOrEmpty(d.DealerCodeBuyer) ? "(chÆ°a rĂµ)" : d.DealerCodeBuyer!)
                .Select(g => new { buyerDealerCode = g.Key, count = g.Count(), cars = g.Sum(d => Cars(d.Id)), amount = g.Sum(d => Amt(d.Id)) })
                .OrderByDescending(x => x.amount).ToList();
            var bySalesType = deals.GroupBy(d => string.IsNullOrEmpty(d.SalesType) ? "(chÆ°a rĂµ)" : d.SalesType)
                .Select(g => new { salesType = g.Key, count = g.Count(), amount = g.Sum(x => Amt(x.Id)) }).OrderByDescending(x => x.count).ToList();
            var bySalesman = deals.Where(d => !string.IsNullOrEmpty(d.SalesManCode)).GroupBy(d => d.SalesManCode!)
                .Select(g => new { salesManCode = g.Key, count = g.Count(), amount = g.Sum(x => Amt(x.Id)) }).OrderByDescending(x => x.amount).ToList();
            var detail = deals.OrderByDescending(d => d.Id).Take(500).Select(d => new
            {
                d.DealNo, d.DealNoUser, buyerDealerCode = d.DealerCodeBuyer, d.SalesManCode, d.SalesType, d.DlrContractNo,
                totalAmount = Amt(d.Id), cars = Cars(d.Id), createdAt = d.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = deals.Count, totalAmount = deals.Sum(d => Amt(d.Id)),
                totalCars = deals.Sum(d => Cars(d.Id)), byBuyer, bySalesType, bySalesman, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o yĂªu cáº§u báº£o hiá»ƒm (port 1:1 bĂ¡o cĂ¡o Ins_InsuranceReq) â€” tĂ¡i dĂ¹ng InsuranceReq + Dtl =====
        app.MapGet("/api/report/insurance", async (AppDbContext db, ITenantContext t, string? company, string? status, string? insType, DateTime? from, DateTime? to, string? insCompanyPattern) =>
        {
            var q = db.InsuranceReqs.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(company)) q = q.Where(r => r.InsCompanyCode == company);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            // đŸ”´ RBAC cá»§a nguá»“n (TERP.BizInsurance/InsReq.cs): ngÆ°á»i dĂ¹ng cĂ´ng ty báº£o hiá»ƒm CHá»ˆ tháº¥y dá»¯ liá»‡u
            // cá»§a cĂ´ng ty mĂ¬nh â€” nguá»“n lá»c báº±ng PATTERN `InsCompanyCode like @strAbilityOfUser`.
            // Port cÅ© KHĂ”NG cĂ³ táº§ng lá»c nĂ y á»Ÿ Báº¤T Ká»² Ä‘Æ°á»ng Ä‘á»c nĂ o.
            if (!string.IsNullOrWhiteSpace(insCompanyPattern)) { var _p = insCompanyPattern!.Trim().Replace("%", ""); q = q.Where(r => r.InsCompanyCode.Contains(_p)); }
            if (!string.IsNullOrWhiteSpace(insType)) q = q.Where(r => r.InsTypeCode == insType);
            if (from is not null) q = q.Where(r => r.CreatedAt >= from.Value.Date);
            if (to is not null) q = q.Where(r => r.CreatedAt < to.Value.Date.AddDays(1));
            var reqs = await q.AsNoTracking().ToListAsync();
            var ids = reqs.Select(r => r.Id).ToHashSet();
            var dtlAgg = await db.InsuranceReqDtls.Where(c => c.OrgId == t.OrgId && ids.Contains(c.InsuranceReqId))
                .GroupBy(c => c.InsuranceReqId).Select(g => new { g.Key, cars = g.Count(), insAmount = g.Sum(x => x.InsAmount), fee = g.Sum(x => x.Price) }).ToListAsync();
            var m = dtlAgg.ToDictionary(x => x.Key, x => (x.cars, x.insAmount, x.fee));
            int Cars(long id) => m.TryGetValue(id, out var v) ? v.cars : 0;
            decimal InsAmt(long id) => m.TryGetValue(id, out var v) ? v.insAmount : 0;
            decimal Fee(long id) => m.TryGetValue(id, out var v) ? v.fee : 0;
            var byCompany = reqs.GroupBy(r => string.IsNullOrEmpty(r.InsCompanyCode) ? "(chÆ°a rĂµ)" : r.InsCompanyCode)
                .Select(g => new { company = g.Key, count = g.Count(), cars = g.Sum(r => Cars(r.Id)), insAmount = g.Sum(r => InsAmt(r.Id)), fee = g.Sum(r => Fee(r.Id)) }).OrderByDescending(x => x.insAmount).ToList();
            var byStatus = reqs.GroupBy(r => r.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var byType = reqs.GroupBy(r => string.IsNullOrEmpty(r.InsTypeCode) ? "(chÆ°a rĂµ)" : r.InsTypeCode).Select(g => new { insType = g.Key, count = g.Count(), cars = g.Sum(r => Cars(r.Id)) }).OrderByDescending(x => x.count).ToList();
            var detail = reqs.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.InsReqNo, r.InsCompanyCode, r.InsTypeCode, r.Status, cars = Cars(r.Id), insAmount = InsAmt(r.Id), fee = Fee(r.Id), createdAt = r.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = reqs.Count, totalCars = reqs.Sum(r => Cars(r.Id)), totalInsAmount = reqs.Sum(r => InsAmt(r.Id)), totalFee = reqs.Sum(r => Fee(r.Id)), byCompany, byStatus, byType, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o cĂ´ng vÄƒn báº£o lĂ£nh/claim Ä‘áº¡i lĂ½ (port 1:1 bĂ¡o cĂ¡o GrtClaim) â€” tĂ¡i dĂ¹ng GrtClaim + GrtClaimDetail =====
        app.MapGet("/api/report/grtclaim", async (AppDbContext db, ITenantContext t, string? dealer, string? status, string? flag, DateTime? from, DateTime? to) =>
        {
            var q = db.GrtClaims.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(g => g.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(g => g.Status == status);
            if (!string.IsNullOrWhiteSpace(flag)) q = q.Where(g => g.FlagisHTC == flag);
            if (from is not null) q = q.Where(g => g.CreatedAt >= from.Value.Date);
            if (to is not null) q = q.Where(g => g.CreatedAt < to.Value.Date.AddDays(1));
            var claims = await q.AsNoTracking().ToListAsync();
            var ids = claims.Select(c => c.Id).ToHashSet();
            var dtlAgg = await db.GrtClaimDetails.Where(c => c.OrgId == t.OrgId && ids.Contains(c.GrtClaimId))
                .GroupBy(c => c.GrtClaimId).Select(g => new { g.Key, cars = g.Count(), amount = g.Sum(x => x.UnitPrice) }).ToListAsync();
            var m = dtlAgg.ToDictionary(x => x.Key, x => (x.cars, x.amount));
            int Cars(long id) => m.TryGetValue(id, out var v) ? v.cars : 0;
            decimal Amt(long id) => m.TryGetValue(id, out var v) ? v.amount : 0;
            var byDealer = claims.GroupBy(g => string.IsNullOrEmpty(g.DealerCode) ? "(chÆ°a rĂµ)" : g.DealerCode)
                .Select(g => new { dealerCode = g.Key, count = g.Count(), cars = g.Sum(c => Cars(c.Id)), amount = g.Sum(c => Amt(c.Id)), issued = g.Count(c => c.Status == "Issued") }).OrderByDescending(x => x.amount).ToList();
            var byStatus = claims.GroupBy(g => g.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var byFlag = claims.GroupBy(g => string.IsNullOrEmpty(g.FlagisHTC) ? "(chÆ°a rĂµ)" : g.FlagisHTC).Select(g => new { flag = g.Key, count = g.Count(), cars = g.Sum(c => Cars(c.Id)) }).OrderByDescending(x => x.count).ToList();
            var detail = claims.OrderByDescending(g => g.Id).Take(500).Select(g => new
            {
                g.GrtClaimNo, g.DealerCode, g.FlagisHTC, g.Status, cars = Cars(g.Id), amount = Amt(g.Id), createdAt = g.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = claims.Count, totalCars = claims.Sum(g => Cars(g.Id)), totalAmount = claims.Sum(g => Amt(g.Id)),
                issued = claims.Count(g => g.Status == "Issued"), byDealer, byStatus, byFlag, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o há»£p Ä‘á»“ng bĂ¡n láº» (port 1:1 bĂ¡o cĂ¡o Dlr_Contract) â€” tĂ¡i dĂ¹ng DlrContract + DlrContractDetail =====
        app.MapGet("/api/report/dlrcontract", async (AppDbContext db, ITenantContext t, string? dealer, string? salesType, string? status, string? salesman, DateTime? from, DateTime? to) =>
        {
            var q = db.DlrContracts.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(c => c.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(salesType)) q = q.Where(c => c.SalesType == salesType);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
            if (!string.IsNullOrWhiteSpace(salesman)) q = q.Where(c => c.SalesManCode == salesman);
            if (from is not null) q = q.Where(c => c.SignDate >= from.Value.Date);
            if (to is not null) q = q.Where(c => c.SignDate < to.Value.Date.AddDays(1));
            var cons = await q.AsNoTracking().ToListAsync();
            var ids = cons.Select(c => c.Id).ToHashSet();
            var dtlAgg = await db.DlrContractDetails.Where(l => l.OrgId == t.OrgId && ids.Contains(l.ContractId))
                .GroupBy(l => l.ContractId).Select(g => new { g.Key, qty = g.Sum(x => x.Qty), total = g.Sum(x => x.TotalAmountAfterVAT) }).ToListAsync();
            var m = dtlAgg.ToDictionary(x => x.Key, x => (x.qty, x.total));
            int Qty(long id) => m.TryGetValue(id, out var v) ? v.qty : 0;
            decimal Total(long id) => m.TryGetValue(id, out var v) ? v.total : 0;
            var byDealer = cons.GroupBy(c => string.IsNullOrEmpty(c.DealerCode) ? "(chÆ°a rĂµ)" : c.DealerCode)
                .Select(g => new { dealerCode = g.Key, count = g.Count(), qty = g.Sum(c => Qty(c.Id)), amount = g.Sum(c => Total(c.Id)), active = g.Count(c => c.Status == "Active") }).OrderByDescending(x => x.amount).ToList();
            var bySalesType = cons.GroupBy(c => string.IsNullOrEmpty(c.SalesType) ? "(chÆ°a rĂµ)" : c.SalesType).Select(g => new { salesType = g.Key, count = g.Count(), qty = g.Sum(c => Qty(c.Id)), amount = g.Sum(c => Total(c.Id)) }).OrderByDescending(x => x.amount).ToList();
            var bySalesman = cons.Where(c => !string.IsNullOrEmpty(c.SalesManCode)).GroupBy(c => c.SalesManCode).Select(g => new { salesManCode = g.Key, count = g.Count(), amount = g.Sum(c => Total(c.Id)) }).OrderByDescending(x => x.amount).ToList();
            var detail = cons.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                c.DlrContractNo, c.DlrContractNoUser, c.DealerCode, c.SalesManCode, c.SalesType, c.CustomerName, c.Status,
                qty = Qty(c.Id), amount = Total(c.Id), signDate = c.SignDate.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = cons.Count, totalQty = cons.Sum(c => Qty(c.Id)), totalAmount = cons.Sum(c => Total(c.Id)),
                active = cons.Count(c => c.Status == "Active"), byDealer, bySalesType, bySalesman, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o CRM: lÆ°á»£t khĂ¡ch thÄƒm & lĂ¡i thá»­ (port 1:1 bĂ¡o cĂ¡o CtmVisit/DriveTest) â€” tĂ¡i dĂ¹ng CtmVisit + DriveTest =====
        app.MapGet("/api/report/crm", async (AppDbContext db, ITenantContext t, string? dealer, string? model, DateTime? from, DateTime? to) =>
        {
            var vq = db.CustomerVisits.Where(v => v.OrgId == t.OrgId);   // #B62 tro chung bang (song trung da hop nhat)
            var dq = db.DriveTests.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) { vq = vq.Where(v => v.DealerCode == dealer); dq = dq.Where(d => d.DealerCode == dealer); }
            if (!string.IsNullOrWhiteSpace(model)) { vq = vq.Where(v => v.ModelCode == model); dq = dq.Where(d => d.TestModelCode == model); }
            if (from is not null) dq = dq.Where(d => d.DriveDate >= from.Value.Date);
            if (to is not null) dq = dq.Where(d => d.DriveDate < to.Value.Date.AddDays(1));
            var visits = await vq.AsNoTracking().ToListAsync();
            var drives = await dq.AsNoTracking().ToListAsync();
            string GenderLabel(string g) => g == "1" ? "Ná»¯" : g == "0" ? "Nam" : "(chÆ°a rĂµ)";
            var visitByDealer = visits.GroupBy(v => string.IsNullOrEmpty(v.DealerCode) ? "(chÆ°a rĂµ)" : v.DealerCode).Select(g => new { dealerCode = g.Key, visits = g.Count() }).OrderByDescending(x => x.visits).ToList();
            var visitByGender = visits.GroupBy(v => GenderLabel(v.Gender)).Select(g => new { gender = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var visitByAge = visits.GroupBy(v => string.IsNullOrEmpty(v.RangeAgeCode) ? "(chÆ°a rĂµ)" : v.RangeAgeCode).Select(g => new { rangeAge = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var visitByModel = visits.GroupBy(v => string.IsNullOrEmpty(v.ModelCode) ? "(chÆ°a rĂµ)" : v.ModelCode).Select(g => new { modelCode = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var driveByModel = drives.GroupBy(d => string.IsNullOrEmpty(d.TestModelCode) ? "(chÆ°a rĂµ)" : d.TestModelCode).Select(g => new { modelCode = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var driveByType = drives.GroupBy(d => string.IsNullOrEmpty(d.DriverTestType) ? "(chÆ°a rĂµ)" : d.DriverTestType).Select(g => new { driveType = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            // Tá»‰ lá»‡ chuyá»ƒn Ä‘á»•i thÄƒm -> lĂ¡i thá»­
            var convRate = visits.Count > 0 ? Math.Round(drives.Count * 100.0 / visits.Count, 1) : 0;
            return Results.Ok(new { totalVisits = visits.Count, totalDrives = drives.Count, conversionRatePct = convRate,
                visitByDealer, visitByGender, visitByAge, visitByModel, driveByModel, driveByType });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o xe Ä‘ang tháº¿ cháº¥p (port 1:1 bĂ¡o cĂ¡o BankCarMortage) â€” tĂ¡i dĂ¹ng BankCarMortage =====
        app.MapGet("/api/report/mortgage", async (AppDbContext db, ITenantContext t, string? mortageBank, string? dealer, string? guaranteeType, string? active) =>
        {
            var q = db.BankCarMortages.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(mortageBank)) q = q.Where(m => m.MortageBankCode == mortageBank);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(m => m.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(guaranteeType)) q = q.Where(m => m.GuaranteeType == guaranteeType);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(m => m.FlagActive == active);
            var recs = await q.AsNoTracking().ToListAsync();
            var byBank = recs.GroupBy(m => string.IsNullOrEmpty(m.MortageBankCode) ? "(chÆ°a rĂµ)" : m.MortageBankCode)
                .Select(g => new { mortageBank = g.Key, count = g.Count(), active = g.Count(x => x.FlagActive == "1"), released = g.Count(x => x.FlagActive != "1") }).OrderByDescending(x => x.count).ToList();
            var byDealer = recs.GroupBy(m => string.IsNullOrEmpty(m.DealerCode) ? "(chÆ°a rĂµ)" : m.DealerCode).Select(g => new { dealerCode = g.Key, count = g.Count(), active = g.Count(x => x.FlagActive == "1") }).OrderByDescending(x => x.count).ToList();
            string GtLabel(string g) => g == "1" ? "NH phĂ¡t hĂ nh" : "NH giĂ¡m sĂ¡t";
            var byGrtType = recs.GroupBy(m => GtLabel(m.GuaranteeType)).Select(g => new { guaranteeType = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            string RangeLabel(string r) => r switch { "DlvThisWeek" => "Trong tuáº§n", "DlvNextWeek" => "Tuáº§n tá»›i", _ => "Giao ngay" };
            var byRange = recs.Where(m => m.FlagActive == "1").GroupBy(m => RangeLabel(m.DeliveryRangeType)).Select(g => new { range = g.Key, count = g.Count() }).ToList();
            var detail = recs.OrderByDescending(m => m.Id).Take(500).Select(m => new
            {
                m.VIN, m.DealerCode, m.MortageBankCode, m.BankCode, m.ModelCode, guaranteeType = GtLabel(m.GuaranteeType), deliveryRange = RangeLabel(m.DeliveryRangeType), m.FlagActive
            }).ToList();
            return Results.Ok(new { total = recs.Count, active = recs.Count(m => m.FlagActive == "1"), released = recs.Count(m => m.FlagActive != "1"), byBank, byDealer, byGrtType, byRange, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o Ä‘Æ¡n hĂ ng nĂ¢ng cáº¥p (port 1:1 bĂ¡o cĂ¡o Upgrade Order) â€” tĂ¡i dĂ¹ng UpgradeOrder =====
        app.MapGet("/api/report/upgradeorder", async (AppDbContext db, ITenantContext t, string? dealer, string? month, string? type, string? status) =>
        {
            var q = db.UpgradeOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(o => o.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(month)) q = q.Where(o => o.OrderMonth == month);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(o => o.OrderType == type);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status);
            var recs = await q.AsNoTracking().ToListAsync();
            var byDealer = recs.GroupBy(o => string.IsNullOrEmpty(o.DealerCode) ? "(chÆ°a rĂµ)" : o.DealerCode)
                .Select(g => new { dealerCode = g.Key, orders = g.Count(), qty = g.Sum(x => x.TotalQty), approved = g.Count(x => x.Status == "Approved") }).OrderByDescending(x => x.qty).ToList();
            var byMonth = recs.GroupBy(o => string.IsNullOrEmpty(o.OrderMonth) ? "(chÆ°a rĂµ)" : o.OrderMonth)
                .Select(g => new { month = g.Key, orders = g.Count(), qty = g.Sum(x => x.TotalQty) }).OrderBy(x => x.month).ToList();
            var byType = recs.GroupBy(o => string.IsNullOrEmpty(o.OrderType) ? "(chÆ°a rĂµ)" : o.OrderType).Select(g => new { orderType = g.Key, orders = g.Count(), qty = g.Sum(x => x.TotalQty) }).OrderByDescending(x => x.qty).ToList();
            var byPolicy = recs.GroupBy(o => string.IsNullOrEmpty(o.OrderPolicy) ? "(chÆ°a rĂµ)" : o.OrderPolicy).Select(g => new { policy = g.Key, orders = g.Count(), qty = g.Sum(x => x.TotalQty) }).OrderByDescending(x => x.qty).ToList();
            var byStatus = recs.GroupBy(o => o.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var detail = recs.OrderByDescending(o => o.Id).Take(500).Select(o => new { o.OrderNo, o.DealerCode, o.OrderMonth, o.OrderType, o.OrderPolicy, o.TotalQty, o.Status }).ToList();
            return Results.Ok(new { total = recs.Count, totalQty = recs.Sum(o => o.TotalQty), approved = recs.Count(o => o.Status == "Approved"), byDealer, byMonth, byType, byPolicy, byStatus, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o tiáº¿n Ä‘á»™ sáº£n xuáº¥t (port 1:1 bĂ¡o cĂ¡o WO_Schedule) â€” tĂ¡i dĂ¹ng WoSchedule + WoScheduleLine =====
        app.MapGet("/api/report/production", async (AppDbContext db, ITenantContext t, string? model, string? status) =>
        {
            var sq = db.WoSchedules.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) sq = sq.Where(s => s.Status == status);
            var schedules = await sq.AsNoTracking().ToListAsync();
            var ids = schedules.Select(s => s.Id).ToHashSet();
            var lq = db.WoScheduleLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.WoScheduleId));
            if (!string.IsNullOrWhiteSpace(model)) lq = lq.Where(l => l.ModelCode == model);
            var lines = await lq.AsNoTracking().ToListAsync();
            int Pct(int prod, int ord) => ord > 0 ? (int)Math.Round(prod * 100.0 / ord) : 0;
            var byModel = lines.GroupBy(l => string.IsNullOrEmpty(l.ModelCode) ? "(chÆ°a rĂµ)" : l.ModelCode)
                .Select(g => { int ord = g.Sum(x => x.QtyOrder); int prod = g.Sum(x => x.QtyProduct); int rem = g.Sum(x => x.QtyRemain);
                    return new { modelCode = g.Key, qtyOrder = ord, qtyProduct = prod, qtyRemain = rem, completePct = Pct(prod, ord) }; })
                .OrderByDescending(x => x.qtyRemain).ToList();
            var totOrder = lines.Sum(l => l.QtyOrder); var totProduct = lines.Sum(l => l.QtyProduct); var totRemain = lines.Sum(l => l.QtyRemain);
            var byStatus = schedules.GroupBy(s => s.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var detail = lines.OrderByDescending(l => l.QtyRemain).Take(500).Select(l => new
            {
                l.WorkOrderNo, l.ModelCode, l.SpecCode, l.ColorCode, l.QtyOrder, l.QtyProduct, l.QtyRemain, completePct = Pct(l.QtyProduct, l.QtyOrder)
            }).ToList();
            return Results.Ok(new { schedules = schedules.Count, lines = lines.Count, totalOrder = totOrder, totalProduct = totProduct, totalRemain = totRemain,
                overallPct = Pct(totProduct, totOrder), byModel, byStatus, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o chi phĂ­ tĂ i chĂ­nh (port 1:1 bĂ¡o cĂ¡o DMS40_FnExp_Calc) â€” tĂ¡i dĂ¹ng FnExpCalc + FnExpCalcLine =====
        app.MapGet("/api/report/fnexp", async (AppDbContext db, ITenantContext t, string? dealer, string? status, DateTime? from, DateTime? to) =>
        {
            var q = db.FnExpCalcs.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(c => c.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
            if (from is not null) q = q.Where(c => c.CreatedAt >= from.Value.Date);
            if (to is not null) q = q.Where(c => c.CreatedAt < to.Value.Date.AddDays(1));
            var recs = await q.AsNoTracking().ToListAsync();
            var ids = recs.Select(c => c.Id).ToHashSet();
            var lineCount = await db.FnExpCalcLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.FnExpCalcId))
                .GroupBy(l => l.FnExpCalcId).Select(g => new { g.Key, cars = g.Count(), pd = g.Sum(x => x.PDAmount) }).ToListAsync();
            var m = lineCount.ToDictionary(x => x.Key, x => (x.cars, x.pd));
            int Cars(long id) => m.TryGetValue(id, out var v) ? v.cars : 0;
            decimal Pd(long id) => m.TryGetValue(id, out var v) ? v.pd : 0;
            var byDealer = recs.GroupBy(c => string.IsNullOrEmpty(c.DealerCode) ? "(chÆ°a rĂµ)" : c.DealerCode)
                .Select(g => new { dealerCode = g.Key, count = g.Count(), cars = g.Sum(c => Cars(c.Id)), fnExp = g.Sum(c => c.TotalFnExp), pd = g.Sum(c => Pd(c.Id)),
                    avgRate = g.Any() ? Math.Round(g.Average(c => c.FnExpPercent), 2) : 0 }).OrderByDescending(x => x.fnExp).ToList();
            var byStatus = recs.GroupBy(c => c.Status).Select(g => new { status = g.Key, count = g.Count(), fnExp = g.Sum(x => x.TotalFnExp) }).OrderByDescending(x => x.count).ToList();
            var detail = recs.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                c.CaNo, c.DealerCode, c.FnExpPercent, c.TotalFnExp, cars = Cars(c.Id), pd = Pd(c.Id), c.Status, createdAt = c.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = recs.Count, totalFnExp = recs.Sum(c => c.TotalFnExp), totalPd = recs.Sum(c => Pd(c.Id)),
                approved = recs.Count(c => c.Status == "Approved"), byDealer, byStatus, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o tiáº¿n Ä‘á»™ nháº­n xe trĂªn lá»‡nh xuáº¥t (port 1:1 bĂ¡o cĂ¡o BankDO) â€” tĂ¡i dĂ¹ng BankDeliveryOrder + BankDoCar =====
        app.MapGet("/api/report/bankdo", async (AppDbContext db, ITenantContext t, string? dealer, string? status) =>
        {
            var q = db.BankDeliveryOrders.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(d => d.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(d => d.Status == status);
            var dos = await q.AsNoTracking().ToListAsync();
            var ids = dos.Select(d => d.Id).ToHashSet();
            var carAgg = await db.BankDoCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.DeliveryOrderId))
                .GroupBy(c => c.DeliveryOrderId).Select(g => new { g.Key, cars = g.Count(), confirmed = g.Count(x => x.ConfirmStatus == "1") }).ToListAsync();
            var m = carAgg.ToDictionary(x => x.Key, x => (x.cars, x.confirmed));
            int Cars(long id) => m.TryGetValue(id, out var v) ? v.cars : 0;
            int Confirmed(long id) => m.TryGetValue(id, out var v) ? v.confirmed : 0;
            int Pct(int c, int tot) => tot > 0 ? (int)Math.Round(c * 100.0 / tot) : 0;
            var byDealer = dos.GroupBy(d => string.IsNullOrEmpty(d.DealerCode) ? "(chÆ°a rĂµ)" : d.DealerCode)
                .Select(g => { int cars = g.Sum(d => Cars(d.Id)); int conf = g.Sum(d => Confirmed(d.Id));
                    return new { dealerCode = g.Key, orders = g.Count(), cars, confirmed = conf, remain = cars - conf, confirmedPct = Pct(conf, cars) }; })
                .OrderByDescending(x => x.remain).ToList();
            var byStatus = dos.GroupBy(d => d.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var totCars = dos.Sum(d => Cars(d.Id)); var totConf = dos.Sum(d => Confirmed(d.Id));
            var detail = dos.OrderByDescending(d => d.Id).Take(500).Select(d => new
            {
                d.DONo, d.DealerCode, d.SOCode, d.Status, cars = Cars(d.Id), confirmed = Confirmed(d.Id), remain = Cars(d.Id) - Confirmed(d.Id), confirmedPct = Pct(Confirmed(d.Id), Cars(d.Id))
            }).ToList();
            return Results.Ok(new { total = dos.Count, totalCars = totCars, totalConfirmed = totConf, totalRemain = totCars - totConf, overallPct = Pct(totConf, totCars), byDealer, byStatus, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o yĂªu cáº§u váº­n chuyá»ƒn (port 1:1 bĂ¡o cĂ¡o TransportRequest) â€” tĂ¡i dĂ¹ng TransportRequest + TransportReqCar =====
        app.MapGet("/api/report/transport", async (AppDbContext db, ITenantContext t, string? transporter, string? dealer, string? status, DateTime? from, DateTime? to) =>
        {
            var q = db.TransportRequests.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(transporter)) q = q.Where(r => r.TransporterCode == transporter);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            if (from is not null) q = q.Where(r => r.CreatedAt >= from.Value.Date);
            if (to is not null) q = q.Where(r => r.CreatedAt < to.Value.Date.AddDays(1));
            var reqs = await q.AsNoTracking().ToListAsync();
            var ids = reqs.Select(r => r.Id).ToHashSet();
            var carAgg = await db.TransportReqCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.ReqId))
                .GroupBy(c => c.ReqId).Select(g => new { g.Key, cars = g.Count() }).ToListAsync();
            var m = carAgg.ToDictionary(x => x.Key, x => x.cars);
            int Cars(long id) => m.TryGetValue(id, out var v) ? v : 0;
            var byTransporter = reqs.GroupBy(r => string.IsNullOrEmpty(r.TransporterCode) ? "(chÆ°a rĂµ)" : r.TransporterCode)
                .Select(g => new { transporterCode = g.Key, count = g.Count(), cars = g.Sum(r => Cars(r.Id)), approved = g.Count(r => r.Status == "Approved") }).OrderByDescending(x => x.cars).ToList();
            var byDealer = reqs.GroupBy(r => string.IsNullOrEmpty(r.DealerCode) ? "(chÆ°a rĂµ)" : r.DealerCode).Select(g => new { dealerCode = g.Key, count = g.Count(), cars = g.Sum(r => Cars(r.Id)) }).OrderByDescending(x => x.cars).ToList();
            var byStatus = reqs.GroupBy(r => r.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var detail = reqs.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.TranspReqNo, r.DealerCode, r.TransporterCode, r.TransContractNo, cars = Cars(r.Id), r.Status, createdAt = r.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = reqs.Count, totalCars = reqs.Sum(r => Cars(r.Id)), approved = reqs.Count(r => r.Status == "Approved"), byTransporter, byDealer, byStatus, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o Ä‘Æ¡n Ä‘áº·t hĂ ng sáº£n xuáº¥t (port 1:1 bĂ¡o cĂ¡o MnfPl_Order) â€” tĂ¡i dĂ¹ng MnfPlOrder + MnfPlOrderDtl =====
        app.MapGet("/api/report/mnfplorder", async (AppDbContext db, ITenantContext t, string? ordType, string? model, string? status) =>
        {
            var oq = db.MnfPlOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(ordType)) oq = oq.Where(o => o.OrdType == ordType);
            if (!string.IsNullOrWhiteSpace(status)) oq = oq.Where(o => o.Status == status);
            var orders = await oq.AsNoTracking().ToListAsync();
            var ids = orders.Select(o => o.Id).ToHashSet();
            var lq = db.MnfPlOrderDtls.Where(l => l.OrgId == t.OrgId && ids.Contains(l.MnfPlOrderId));
            if (!string.IsNullOrWhiteSpace(model)) lq = lq.Where(l => l.ModelCode == model);
            var lines = await lq.AsNoTracking().ToListAsync();
            var byModel = lines.GroupBy(l => string.IsNullOrEmpty(l.ModelCode) ? "(chÆ°a rĂµ)" : l.ModelCode)
                .Select(g => new { modelCode = g.Key, lines = g.Count(), qty = g.Sum(x => x.Quantity) }).OrderByDescending(x => x.qty).ToList();
            var byType = orders.GroupBy(o => string.IsNullOrEmpty(o.OrdType) ? "(chÆ°a rĂµ)" : o.OrdType).Select(g => new { ordType = g.Key, orders = g.Count() }).OrderByDescending(x => x.orders).ToList();
            var byStatus = orders.GroupBy(o => o.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            // group line qty per order
            var qtyByOrder = lines.GroupBy(l => l.MnfPlOrderId).ToDictionary(g => g.Key, g => (lines: g.Count(), qty: g.Sum(x => x.Quantity)));
            var detail = orders.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.OrderNo, o.OrdType, o.Status,
                lines = qtyByOrder.TryGetValue(o.Id, out var v) ? v.lines : 0,
                qty = qtyByOrder.TryGetValue(o.Id, out var v2) ? v2.qty : 0
            }).ToList();
            return Results.Ok(new { orders = orders.Count, lines = lines.Count, totalQty = lines.Sum(l => l.Quantity), sent = orders.Count(o => o.Status == "Sent"), byModel, byType, byStatus, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o Ä‘á» nghá»‹ giao tĂ i liá»‡u (ÄNGT) (port 1:1 bĂ¡o cĂ¡o CarDocRequest) â€” tĂ¡i dĂ¹ng CarDocRequest + CarDocRequestCar =====
        app.MapGet("/api/report/cardocreq", async (AppDbContext db, ITenantContext t, string? dealer, string? status, DateTime? from, DateTime? to) =>
        {
            var q = db.CarDocRequests.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) { var stR = status.Trim() switch { "Draft" => "P", "Done" => "F", "Rejected" => "R", var x => x }; q = q.Where(r => r.Status == stR); }   // #374
            if (from is not null) q = q.Where(r => r.CreatedAt >= from.Value.Date);
            if (to is not null) q = q.Where(r => r.CreatedAt < to.Value.Date.AddDays(1));
            var reqs = await q.AsNoTracking().ToListAsync();
            var ids = reqs.Select(r => r.Id).ToHashSet();
            var carAgg = await db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.RequestId))
                .GroupBy(c => c.RequestId).Select(g => new { g.Key, cars = g.Count() }).ToListAsync();
            var m = carAgg.ToDictionary(x => x.Key, x => x.cars);
            int Cars(long id) => m.TryGetValue(id, out var v) ? v : 0;
            var byDealer = reqs.GroupBy(r => string.IsNullOrEmpty(r.DealerCode) ? "(chÆ°a rĂµ)" : r.DealerCode)
                .Select(g => new { dealerCode = g.Key, count = g.Count(), cars = g.Sum(r => Cars(r.Id)), done = g.Count(r => r.Status == "F"), rejected = g.Count(r => r.Status == "R") }).OrderByDescending(x => x.cars).ToList();
            var byStatus = reqs.GroupBy(r => r.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var detail = reqs.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.RequestNo, r.DealerCode, r.ReceivedPerson, cars = Cars(r.Id), r.Status, r.RejectReason, createdAt = r.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = reqs.Count, totalCars = reqs.Sum(r => Cars(r.Id)), done = reqs.Count(r => r.Status == "F"), rejected = reqs.Count(r => r.Status == "R"), byDealer, byStatus, detail });
        }).RequireAuthorization();


        // #5612 â€” ÄĂƒ XOĂ `/api/report/support` cĂ¹ng lĂºc vá»›i `SupportRecord`. BĂ¡o cĂ¡o nĂ y khĂ´ng cĂ³ nguá»“n tháº­t
        // tÆ°Æ¡ng á»©ng (khĂ´ng tĂ¬m tháº¥y report nĂ o trong BizHTC gá»™p Price+BankCode+SalesManCode theo VIN) â€” tá»± dá»±ng
        // Ä‘á»ƒ hiá»ƒn thá»‹ dá»¯ liá»‡u cá»§a báº£ng giáº£ `SupportRecord`, cÅ©ng ghĂ©p nháº§m `DealerDeal` vá»›i `Dlr_Contract` y há»‡t
        // báº£ng gá»‘c. `wwwroot/supportreport.html` (UI duy nháº¥t gá»i route nĂ y, khĂ´ng ai trá» tá»›i) Ä‘Ă£ viáº¿t láº¡i thĂ nh
        // trang ghi chĂº.

        // #5420 â€” BĂ¡o cĂ¡o giao dá»‹ch bĂ¡n xe: Ä‘á»•i nguá»“n tá»« DealRecord (Ä‘Ă£ xoĂ¡, xem docstring entity) sang
        // DealerDeal/DealerDealDetail (báº£ng tháº­t Ä‘ang dĂ¹ng). CtmCareFlag lĂ  cá» "0"/"1" (khĂ´ng pháº£i chuá»—i tá»± do
        // "Verified" nhÆ° DealRecord.VerifyStatus cÅ© â€” chuá»—i Ä‘Ă³ chÆ°a tá»«ng khá»›p giĂ¡ trá»‹ tháº­t nĂ o, bĂ¡o cĂ¡o cÅ© coi
        // nhÆ° luĂ´n 0 báº£n ghi "verified"). `verify` param nay nháº­n "0"/"1".
        app.MapGet("/api/report/deal", async (AppDbContext db, ITenantContext t, string? dealer, string? salesType, string? verify) =>
        {
            var q = db.DealerDeals.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(salesType)) q = q.Where(r => r.SalesType == salesType);
            if (!string.IsNullOrWhiteSpace(verify)) q = q.Where(r => (r.CtmCareFlag ?? "0") == verify);
            var rows = await q.AsNoTracking().ToListAsync();
            var byDealer = rows.GroupBy(r => string.IsNullOrEmpty(r.DealerCode) ? "(chÆ°a rĂµ)" : r.DealerCode)
                .Select(g => new { dealerCode = g.Key, deals = g.Count(), verified = g.Count(x => x.CtmCareFlag == "1") }).OrderByDescending(x => x.deals).ToList();
            var bySalesType = rows.GroupBy(r => string.IsNullOrEmpty(r.SalesType) ? "(chÆ°a rĂµ)" : r.SalesType)
                .Select(g => new { salesType = g.Key, deals = g.Count() }).OrderByDescending(x => x.deals).ToList();
            var byVerify = rows.GroupBy(r => (r.CtmCareFlag ?? "0") == "1" ? "ÄĂ£ kiá»ƒm chá»©ng" : "ChÆ°a KC")
                .Select(g => new { verify = g.Key, deals = g.Count() }).OrderByDescending(x => x.deals).ToList();
            var detail = rows.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.DealNo, r.DealerCode, r.CustomerCodeBuyer, r.SalesType, verifyStatus = r.CtmCareFlag ?? "0",
                dealDate = r.DealDate.ToString("yyyy-MM-dd"),
                cars = db.DealerDealDetails.Count(x => x.OrgId == t.OrgId && x.DealId == r.Id)
            }).ToList();
            return Results.Ok(new { total = rows.Count, verified = rows.Count(r => r.CtmCareFlag == "1"), byDealer, bySalesType, byVerify, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o Ä‘áº©y sá»• báº£o hĂ nh online (port 1:1 bĂ¡o cĂ¡o SbhOnline) â€” tĂ¡i dĂ¹ng SbhOnline =====
        app.MapGet("/api/report/sbhonline", async (AppDbContext db, ITenantContext t, string? dealer, string? status) =>
        {
            var q = db.SbhOnlines.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.PostStatus == status);
            var rows = await q.AsNoTracking().ToListAsync();
            var byDealer = rows.GroupBy(r => string.IsNullOrEmpty(r.DealerCode) ? "(chÆ°a rĂµ)" : r.DealerCode)
                .Select(g => new { dealerCode = g.Key, cars = g.Count(), posted = g.Count(x => x.PostStatus == "Posted"), pending = g.Count(x => x.PostStatus != "Posted"), pushes = g.Sum(x => x.PushCount) })
                .OrderByDescending(x => x.cars).ToList();
            var byStatus = rows.GroupBy(r => r.PostStatus).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var retry = rows.Count(r => r.PushCount > 1);
            var detail = rows.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.VIN, r.DealNo, r.DealerCode, r.PostStatus, r.PushCount,
                deliveryDate = r.DeliveryDate.HasValue ? r.DeliveryDate.Value.ToString("yyyy-MM-dd") : "",
                lastPushAt = r.LastPushAt.HasValue ? r.LastPushAt.Value.ToString("yyyy-MM-dd HH:mm") : ""
            }).ToList();
            return Results.Ok(new { total = rows.Count, posted = rows.Count(r => r.PostStatus == "Posted"), pending = rows.Count(r => r.PostStatus != "Posted"), totalPushes = rows.Sum(r => r.PushCount), retry, byDealer, byStatus, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o yĂªu cáº§u tháº¿ cháº¥p xe (port 1:1 bĂ¡o cĂ¡o ReqMortgage) â€” tĂ¡i dĂ¹ng ReqMortgage + ReqMortgageCar =====
        app.MapGet("/api/report/reqmortgage", async (AppDbContext db, ITenantContext t, string? mortageBank, string? dealer, string? status) =>
        {
            var q = db.ReqMortgages.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(mortageBank)) q = q.Where(r => r.MortageBankCode == mortageBank);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            var reqs = await q.AsNoTracking().ToListAsync();
            var ids = reqs.Select(r => r.Id).ToHashSet();
            var cars = await db.ReqMortgageCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.ReqMortgageId)).AsNoTracking().ToListAsync();
            var carByReq = cars.GroupBy(c => c.ReqMortgageId).ToDictionary(g => g.Key, g => g.Count());
            var byBank = reqs.GroupBy(r => string.IsNullOrEmpty(r.MortageBankCode) ? "(chÆ°a rĂµ)" : r.MortageBankCode)
                .Select(g => new { mortageBank = g.Key, reqs = g.Count(), approved = g.Count(x => x.Status == "Approved"), cars = g.Sum(x => carByReq.TryGetValue(x.Id, out var c) ? c : 0) })
                .OrderByDescending(x => x.cars).ToList();
            var byDealer = reqs.GroupBy(r => string.IsNullOrEmpty(r.DealerCode) ? "(chÆ°a rĂµ)" : r.DealerCode)
                .Select(g => new { dealerCode = g.Key, reqs = g.Count(), cars = g.Sum(x => carByReq.TryGetValue(x.Id, out var c) ? c : 0) })
                .OrderByDescending(x => x.cars).ToList();
            var byStatus = reqs.GroupBy(r => r.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var detail = reqs.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.ReqRMNo, r.MortageBankCode, r.DealerCode, r.Status,
                cars = carByReq.TryGetValue(r.Id, out var c) ? c : 0,
                mortageDate = r.MortageDate.HasValue ? r.MortageDate.Value.ToString("yyyy-MM-dd") : "",
                createdAt = r.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = reqs.Count, totalCars = cars.Count, approved = reqs.Count(r => r.Status == "Approved"), byBank, byDealer, byStatus, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o xĂ¡c nháº­n giao xe váº­n chuyá»ƒn (port 1:1 bĂ¡o cĂ¡o TranspDlvConfirm) â€” tĂ¡i dĂ¹ng TranspDlvConfirm + Car =====
        app.MapGet("/api/report/transpdlv", async (AppDbContext db, ITenantContext t, string? transporter, string? dealer, string? status) =>
        {
            var q = db.TranspDlvConfirms.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(transporter)) q = q.Where(r => r.TransporterCode == transporter);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(r => r.DealerCode == dealer);
            // #199: lá»c theo tráº¡ng thĂ¡i phĂ­a GIAO (FDlvMnStatus) â€” cá»™t `ConfirmStatus` khĂ´ng cĂ³ á»Ÿ nguá»“n.
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.FDlvMnStatus == status);
            var reqs = await q.AsNoTracking().ToListAsync();
            var ids = reqs.Select(r => r.Id).ToHashSet();
            var cars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.TranspDlvConfirmId)).AsNoTracking().ToListAsync();
            var carByReq = cars.GroupBy(c => c.TranspDlvConfirmId).ToDictionary(g => g.Key, g => g.Count());
            var byTransporter = reqs.GroupBy(r => string.IsNullOrEmpty(r.TransporterCode) ? "(chÆ°a rĂµ)" : r.TransporterCode)
                .Select(g => new { transporter = g.Key, minutes = g.Count(),
                                   // #199: Ä‘áº¿m theo TRá»¤C THáº¬T cá»§a nguá»“n (FDlvMnStatus = "A"), khĂ´ng theo cá»™t bá»‹a ConfirmStatus.
                                   confirmed = g.Count(x => x.FDlvMnStatus == "A"), cars = g.Sum(x => carByReq.TryGetValue(x.Id, out var c) ? c : 0) })
                .OrderByDescending(x => x.cars).ToList();
            var byDealer = reqs.GroupBy(r => string.IsNullOrEmpty(r.DealerCode) ? "(chÆ°a rĂµ)" : r.DealerCode)
                .Select(g => new { dealerCode = g.Key, minutes = g.Count(), cars = g.Sum(x => carByReq.TryGetValue(x.Id, out var c) ? c : 0) })
                .OrderByDescending(x => x.cars).ToList();
            // #199: nhĂ³m theo Cáº¶P hai phĂ­a duyá»‡t â€” Ä‘Ăºng mĂ´ hĂ¬nh nguá»“n (biĂªn báº£n cĂ³ HAI trá»¥c Ä‘á»™c láº­p).
            var byStatus = reqs.GroupBy(r => r.FDlvMnStatus + "/" + r.TDlvMnStatus)
                .Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var detail = reqs.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.DlvMinutesNo, r.TransporterCode, r.DealerCode, r.FDlvMnStatus, r.TDlvMnStatus,   // #199 trá»¥c tháº­t
                cars = carByReq.TryGetValue(r.Id, out var c) ? c : 0,
                confirmDate = r.ConfirmDate.HasValue ? r.ConfirmDate.Value.ToString("yyyy-MM-dd") : "",
                createdAt = r.CreatedAt.ToString("yyyy-MM-dd")
            }).ToList();
            return Results.Ok(new { total = reqs.Count, totalCars = cars.Count,
                confirmed = reqs.Count(r => r.FDlvMnStatus == "A"),   // #199 trá»¥c tháº­t
                confirmedBothSides = reqs.Count(r => r.FDlvMnStatus == "A" && r.TDlvMnStatus == "A"),
                byTransporter, byDealer, byStatus, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o yĂªu cáº§u QC/giao há»“ sÆ¡ xe (port 1:1 bĂ¡o cĂ¡o QcDocReq) â€” tĂ¡i dĂ¹ng QcDocReq + QcDocReqCar =====
        app.MapGet("/api/report/qcdocreq", async (AppDbContext db, ITenantContext t, string? model, string? deliverType, string? status) =>
        {
            var q = db.QcDocReqs.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.DocReqStatus == status);
            var reqs = await q.AsNoTracking().ToListAsync();
            var ids = reqs.Select(r => r.Id).ToHashSet();
            var cq = db.QcDocReqCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.QcDocReqId));
            if (!string.IsNullOrWhiteSpace(model)) cq = cq.Where(c => c.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(deliverType)) cq = cq.Where(c => c.DocDeliverTypeCode == deliverType);
            var cars = await cq.AsNoTracking().ToListAsync();
            var byModel = cars.GroupBy(c => string.IsNullOrEmpty(c.ModelCode) ? "(chÆ°a rĂµ)" : c.ModelCode)
                .Select(g => new { modelCode = g.Key, cars = g.Count() }).OrderByDescending(x => x.cars).ToList();
            var byDeliver = cars.GroupBy(c => string.IsNullOrEmpty(c.DocDeliverTypeCode) ? "(chÆ°a rĂµ)" : c.DocDeliverTypeCode)
                .Select(g => new { deliverType = g.Key, cars = g.Count() }).OrderByDescending(x => x.cars).ToList();
            var byStatus = reqs.GroupBy(r => r.DocReqStatus).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var carByReq = cars.GroupBy(c => c.QcDocReqId).ToDictionary(g => g.Key, g => g.Count());
            var detail = reqs.Where(r => carByReq.ContainsKey(r.Id) || string.IsNullOrEmpty(model + deliverType))
                .OrderByDescending(r => r.Id).Take(500).Select(r => new
                {
                    r.DocReqNo, r.CreateBy, r.DocReqStatus, cars = carByReq.TryGetValue(r.Id, out var c) ? c : 0, createdAt = r.CreateDTime.ToString("yyyy-MM-dd")
                }).ToList();
            return Results.Ok(new { total = reqs.Count, totalCars = cars.Count, approved = reqs.Count(r => r.DocReqStatus == "APPROVE"), byModel, byDeliver, byStatus, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o sáº¯p xáº¿p kho (port 1:1 bĂ¡o cĂ¡o StorageRearrange/SC) â€” tĂ¡i dĂ¹ng StorageRearrange + Detail =====
        app.MapGet("/api/report/storagerearrange", async (AppDbContext db, ITenantContext t, string? storageFrom, string? storageTo, string? status) =>
        {
            var q = db.StorageRearranges.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            var reqs = await q.AsNoTracking().ToListAsync();
            var ids = reqs.Select(r => r.Id).ToHashSet();
            var lq = db.StorageRearrangeDetails.Where(l => l.OrgId == t.OrgId && ids.Contains(l.StorageRearrangeId));
            if (!string.IsNullOrWhiteSpace(storageFrom)) lq = lq.Where(l => l.StorageCodeFrom == storageFrom);
            if (!string.IsNullOrWhiteSpace(storageTo)) lq = lq.Where(l => l.StorageCodeTo == storageTo);
            var lines = await lq.AsNoTracking().ToListAsync();
            var byRoute = lines.GroupBy(l => new { From = string.IsNullOrEmpty(l.StorageCodeFrom) ? "(chÆ°a rĂµ)" : l.StorageCodeFrom, To = string.IsNullOrEmpty(l.StorageCodeTo) ? "(chÆ°a rĂµ)" : l.StorageCodeTo })
                .Select(g => new { route = g.Key.From + " â†’ " + g.Key.To, cars = g.Count() }).OrderByDescending(x => x.cars).ToList();
            var byStatus = reqs.GroupBy(r => r.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var byDay = reqs.GroupBy(r => r.CreatedAt.ToString("yyyy-MM-dd")).Select(g => new { day = g.Key, count = g.Count() }).OrderByDescending(x => x.day).Take(30).ToList();
            var carByReq = lines.GroupBy(l => l.StorageRearrangeId).ToDictionary(g => g.Key, g => g.Count());
            var detail = reqs.Where(r => carByReq.ContainsKey(r.Id) || string.IsNullOrEmpty(storageFrom + storageTo))
                .OrderByDescending(r => r.Id).Take(500).Select(r => new
                {
                    r.SCNo, r.Status, cars = carByReq.TryGetValue(r.Id, out var c) ? c : 0, createdAt = r.CreatedAt.ToString("yyyy-MM-dd")
                }).ToList();
            return Results.Ok(new { total = reqs.Count, totalCars = lines.Count, confirmed = reqs.Count(r => r.Status == "Confirmed"), byRoute, byStatus, byDay, detail });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o chuyá»ƒn kho xe (port 1:1 bĂ¡o cĂ¡o CBReq) â€” tĂ¡i dĂ¹ng CBReq + CBReqDetail =====
        app.MapGet("/api/report/cbreq", async (AppDbContext db, ITenantContext t, string? storageFrom, string? storageTo, string? typeCB, string? status) =>
        {
            var q = db.StoCBReqs.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.CBReqStatus == status);
            var reqs = await q.AsNoTracking().ToListAsync();
            var ids = reqs.Select(r => r.Id).ToHashSet();
            var lq = db.StoCBReqDtls.Where(l => l.OrgId == t.OrgId && ids.Contains(l.StoCBReqId));
            if (!string.IsNullOrWhiteSpace(storageFrom)) lq = lq.Where(l => l.StorageCodeFrom == storageFrom);
            if (!string.IsNullOrWhiteSpace(storageTo)) lq = lq.Where(l => l.StorageCodeTo == storageTo);
            if (!string.IsNullOrWhiteSpace(typeCB)) lq = lq.Where(l => l.TypeCB == typeCB);
            var lines = await lq.AsNoTracking().ToListAsync();
            var byRoute = lines.GroupBy(l => new { From = string.IsNullOrEmpty(l.StorageCodeFrom) ? "(chÆ°a rĂµ)" : l.StorageCodeFrom, To = string.IsNullOrEmpty(l.StorageCodeTo) ? "(chÆ°a rĂµ)" : l.StorageCodeTo })
                .Select(g => new { route = g.Key.From + " â†’ " + g.Key.To, cars = g.Count() }).OrderByDescending(x => x.cars).ToList();
            var byType = lines.GroupBy(l => string.IsNullOrEmpty(l.TypeCB) ? "(chÆ°a rĂµ)" : l.TypeCB).Select(g => new { typeCB = g.Key, cars = g.Count() }).OrderByDescending(x => x.cars).ToList();
            var byStatus = reqs.GroupBy(r => r.CBReqStatus).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            // cars per req
            var carByReq = lines.GroupBy(l => l.StoCBReqId).ToDictionary(g => g.Key, g => g.Count());
            var detail = reqs.Where(r => carByReq.ContainsKey(r.Id) || string.IsNullOrEmpty(storageFrom + storageTo + typeCB))
                .OrderByDescending(r => r.Id).Take(500).Select(r => new
                {
                    r.CBReqNo, r.CBReqStatus, cars = carByReq.TryGetValue(r.Id, out var c) ? c : 0, createdAt = r.CreatedDate.ToString("yyyy-MM-dd")
                }).ToList();
            return Results.Ok(new { total = reqs.Count, totalCars = lines.Count, confirmed = reqs.Count(r => r.CBReqStatus == "A"), byRoute, byType, byStatus, detail });
        }).RequireAuthorization();


        // ===== #5706 BĂO CĂO PIVOT TĂŒNH TRáº NG ÄĂ“NG THĂ™NG â€” `FrmPivotRearrangeCB` (2010.HTC, CHUA_CO) =====
        // KHĂC route `/api/report/cbreq` á»Ÿ trĂªn (Ä‘Ă³ lĂ  bĂ¡o cĂ¡o Äá»€ NGHá» cĂ¢n báº±ng kho `Sto_CBReq`; Ä‘Ă¢y lĂ  bĂ¡o cĂ¡o
        // Lá»†NH Ä‘iá»u chuyá»ƒn Ä‘Ă£ duyá»‡t `Sto_RearrangeCB`, lá»c xe CHÆ¯A Ä‘Ă³ng thĂ¹ng, theo dĂµi sá»‘ ngĂ y tá»“n).
        // Nguá»“n: `ReportService.ReportPivotRearrangeCB(strDateReport, dataWH)` â†’ WS `RptPivot_RearrangeCB`/`_WH`
        //   â†’ biz LIVE `RptPivot_RearrangeCB_New20181115` (`BizHTC.ReportCar.cs:1143`, `_dbMain`; báº£n `_WH` cĂ¹ng SQL
        //   cháº¡y `_dbWH` â€” Mini 1 CSDL nĂªn gá»™p 1 route, máº«u #5684/#296/#1544). Guard nguá»“n `myCommon_CheckHTCDirect`
        //   ACTIVE â‡’ port giá»¯ `flagDirect`.
        // SQL: lá»c `Sto_RearrangeCBDetail` (status='A') + `Sto_RearrangeCB` (status='A') + `Car_VIN.TypeCB='N'`
        //   (xe CHÆ¯A Ä‘Ă³ng thĂ¹ng), rá»“i LEFT JOIN `Sto_CBReqDetail` (qua `CBReqNo`â†’`CBReqNo`+VIN) láº¥y `LoaiThung`,
        //   `Mst_CarModel`/`Mst_CarSpec`/`Mst_CarColor` láº¥y tĂªn hiá»ƒn thá»‹, tĂ­nh `RangeDate = DATEDIFF(day,
        //   ApprovedDate, strTDate)` rá»“i bucket thĂ nh nhĂ£n (dáº£i ngĂ y tá»“n kho), `TOTAL=1.0` (pivot dá»±ng á»Ÿ UI).
        // đŸ“Œ Â§12 Ä‘Ă£ xĂ¡c nháº­n: cá»™t nguá»“n `Sto_CBReqDetail.LoaiThung` (mĂ£) ÄĂƒ port thĂ nh `StoCBReqDtl.TypeCB`
        //   (Ä‘á»•i tĂªn theo quy Æ°á»›c `CarVinMaster.TypeCB`, xem chĂº thĂ­ch há»£p nháº¥t song trĂ¹ng `#B63`) â€” KHĂ”NG cáº§n
        //   cá»™t má»›i. `Mst_CarModel` â†’ `Masters` (Category="Model"); `Mst_CarSpec.SpecDescription` â†’ `CarSpec.SpecDesc`;
        //   `Mst_CarColor.Color{Ext,Int}NameVN` â†’ `MstCarColor.Color{Ext,Int}NameVN` â€” Ä‘á»§ cá»™t, khĂ´ng cáº§n Â§12 má»›i.
        app.MapGet("/api/reports/pivot-rearrangecb", async (AppDbContext db, ITenantContext t, string? flagDirect, DateTime? tDate) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "CommonAppData_HTCDirectInvalid" });
            var reportDate = (tDate ?? DateTime.Now).Date;

            var cbs = await db.StoRearCBs.Where(x => x.OrgId == t.OrgId && x.RearCBStatus == "A").AsNoTracking().ToListAsync();
            var cbMap = cbs.ToDictionary(x => x.Id);
            var cbIds = cbs.Select(x => x.Id).ToHashSet();
            var details = await db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && x.RearCBDtlStatus == "A" && cbIds.Contains(x.StoRearCBId)).AsNoTracking().ToListAsync();

            var vins = details.Select(d => d.VIN).Distinct().ToList();
            // #tbl_..._Filter: inner join Car_VIN cv ... where cv.TypeCB = 'N' (xe CHUA dong thung).
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN) && c.TypeCB == "N")
                .ToDictionaryAsync(c => c.VIN);

            var cbReqNos = details.Select(d => d.CBReqNo).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            var cbReqByNo = (await db.StoCBReqs.Where(x => x.OrgId == t.OrgId && cbReqNos.Contains(x.CBReqNo)).AsNoTracking().ToListAsync())
                .ToDictionary(x => x.CBReqNo);
            var cbReqIds = cbReqByNo.Values.Select(x => x.Id).ToHashSet();
            var cbReqDtls = await db.StoCBReqDtls.Where(x => x.OrgId == t.OrgId && cbReqIds.Contains(x.StoCBReqId)).AsNoTracking().ToListAsync();

            var models = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "Model").ToDictionaryAsync(m => m.Code, m => m.Name);
            var specDescs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.SpecCode, s => s.SpecDesc);
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            // CĂ´ng thá»©c bucket ÄĂNG 1:1 nguá»“n (BizHTC.ReportCar.cs:1266-1275), ká»ƒ cáº£ nhĂ¡nh `else` CHáº¾T
            // (má»i RangeDate nguyĂªn Ä‘á»u rÆ¡i vĂ o 1 trong 7 nhĂ¡nh `when` phĂ­a trĂªn).
            static string RangeLabel(int d)
            {
                if (d < 0) return "      < 0";
                if (d >= 0 && d <= 5) return "     0-5";
                if (d >= 6 && d <= 10) return "    6-10";
                if (d >= 11 && d <= 15) return "   11-15";
                if (d >= 16 && d <= 20) return "  16-20";
                if (d >= 21 && d <= 25) return " 21-25";
                if (d >= 25) return "TrĂªn 25";
                return "00-15";   // nhanh else CHET o nguon (moi so nguyen da roi vao 1 trong 7 nhanh tren) - giu dung 1:1
            }

            var items = new List<object>();
            foreach (var d in details)
            {
                if (!cars.TryGetValue(d.VIN, out var cv)) continue;   // inner join Car_VIN + TypeCB='N'
                var cb = cbMap[d.StoRearCBId];
                var approvedDate = (cb.ApprovedDate ?? reportDate).Date;
                var rangeDate = (reportDate - approvedDate).Days;
                string? scdLoaiThung = null;
                if (!string.IsNullOrEmpty(d.CBReqNo) && cbReqByNo.TryGetValue(d.CBReqNo, out var cbReq))
                    scdLoaiThung = cbReqDtls.FirstOrDefault(x => x.StoCBReqId == cbReq.Id && x.VIN == d.VIN)?.TypeCB;
                var color = colors.FirstOrDefault(c => c.ModelCode == cv.ModelCode && c.ColorCode == cv.ColorCode);
                items.Add(new
                {
                    d.VIN, cb.StoRearCBNo, d.StorageCodeTo,
                    colorExtNameVN = color?.ColorExtNameVN, colorIntNameVN = color?.ColorIntNameVN,
                    scdLoaiThung,   // #5706: Sto_CBReqDetail.LoaiThung -> StoCBReqDtl.TypeCB
                    cv.ModelCode, modelName = models.GetValueOrDefault(cv.ModelCode ?? ""),
                    specDesc = cv.ActualSpec != null ? specDescs.GetValueOrDefault(cv.ActualSpec) : null,
                    approvedDate = cb.ApprovedDate, rangeDate, rangeDateLabel = RangeLabel(rangeDate),
                    total = 1.0,
                });
            }
            return Results.Ok(new
            {
                count = items.Count, items, reportDate = reportDate.ToString("yyyy-MM-dd"),
                pivotNote = "#5706: TOTAL=1.0 moi dong - pivot that (theo StorageCodeTo x RangeDateLabel) dung o UI, giong nguon (PivotGridControl client).",
            });
        }).RequireAuthorization();


        // ===== TĂ i khoáº£n ngĂ¢n hĂ ng (BankAccount â€” port 1:1 FrmMstAccountBank, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/bankaccounts", async (AppDbContext db, ITenantContext t, string? bank, string? dealer, string? active) =>
        {
            var q = db.BankAccounts.Where(a => a.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(a => a.BankCode == bank);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(a => a.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(a => a.FlagActive == active);
            var items = await q.OrderByDescending(a => a.Id).Take(500).Select(a => new
            {
                a.AccountNo, a.AccountNoHTC, a.AccountName, a.BankCode, a.DealerCode,
                a.FlagAccGrtClaim, a.FlagActive, a.FlagisHTC, a.CreatedDate, a.CreatedBy,
                a.LogLUDateTime, a.LogLUBy, a.CreatedAt
            }).ToListAsync();   // #1254 Â§12, Round 139
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/bankaccounts/{acc}", async (string acc, AppDbContext db, ITenantContext t) =>
        {
            var a = (acc ?? "").Trim();
            var row = await db.BankAccounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AccountNo == a);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_BankAccount_CheckDB_BankAccountNotFound", accountNo = a });
            return Results.Ok(new
            {
                row.AccountNo, row.AccountNoHTC, row.AccountName, row.BankCode, row.DealerCode,
                row.FlagAccGrtClaim, row.FlagActive, row.FlagisHTC, row.CreatedDate, row.CreatedBy,
                row.LogLUDateTime, row.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/bankaccounts", async (BankAccountDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // audit 2026-09-03, 2026-10-11: nguá»“n (btnSave_Click, Excel-row validate, Biz.HTC.WH.My.cs:9070-9140)
            // báº¯t buá»™c AccountNo/AccountName/BankCode/DealerCode/FlagAccGrtClaim. Chuáº©n hoĂ¡ 1:1 error codes & guards.
            if (string.IsNullOrWhiteSpace(dto.AccountNo)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Sá»‘ tĂ i khoáº£n khĂ´ng Ä‘Æ°á»£c trá»‘ng!" });
            if (string.IsNullOrWhiteSpace(dto.AccountName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "TĂªn tĂ i khoáº£n khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng" });
            if (string.IsNullOrWhiteSpace(dto.BankCode)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "MĂ£ ngĂ¢n hĂ ng khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng" });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "MĂ£ Ä‘áº¡i lĂ½ khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng" });
            if (string.IsNullOrWhiteSpace(dto.FlagAccGrtClaim) || (dto.FlagAccGrtClaim != "0" && dto.FlagAccGrtClaim != "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankAccount_Save_InvalidFlagAccGrtClaim", message = "Cá» TK CĂ´ng vÄƒn khĂ´ng há»£p lá»‡!" });

            var acc = dto.AccountNo.Trim();
            var bankCode = dto.BankCode.Trim().ToUpperInvariant();
            var dealerCode = dto.DealerCode.Trim().ToUpperInvariant();

            // Guard: kiá»ƒm tra BankCode tá»“n táº¡i trong MstBank (Biz.HTC.WH.My.cs:9114-9136)
            var bankExists = await db.MstBanks.AnyAsync(b => b.OrgId == t.OrgId && b.BankCode == bankCode);
            if (!bankExists)
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankAccount_Save_InValidBankCode", message = $"NgĂ¢n hĂ ng '{bankCode}' khĂ´ng tá»“n táº¡i!" });

            // Guard: kiá»ƒm tra DealerCode tá»“n táº¡i trong Dealer (Biz.HTC.WH.My.cs:9093-9099)
            var dealerExists = await db.Dealers.AnyAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealerCode);
            if (!dealerExists)
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstDealerNotFound", message = $"Äáº¡i lĂ½ '{dealerCode}' khĂ´ng tá»“n táº¡i!" });

            // Guard: kiá»ƒm tra duplicate AccountNo + BankCode (nguá»“n dĂ¹ng khĂ³a há»—n há»£p AccountNo+BankCode)
            if (await db.BankAccounts.AnyAsync(a => a.OrgId == t.OrgId && a.AccountNo == acc && a.BankCode == bankCode))
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankAccount_Save_DuplicateAccountNo", message = $"TĂ i khoáº£n import '{acc}' thuá»™c ngĂ¢n hĂ ng '{bankCode}' Ä‘Ă£ tá»“n táº¡i!" });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var flagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();

            var a2 = new BankAccount
            {
                OrgId = t.OrgId,
                AccountNo = acc,
                AccountNoHTC = dto.AccountNoHTC?.Trim(),
                AccountName = dto.AccountName.Trim(),
                BankCode = bankCode,
                DealerCode = dealerCode,
                FlagAccGrtClaim = dto.FlagAccGrtClaim,
                FlagActive = flagActive,
                FlagisHTC = dto.FlagisHTC?.Trim(),
                CreatedDate = dto.CreatedDate ?? now,
                CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = dto.LogLUDateTime ?? now,
                LogLUBy = dto.LogLUBy ?? who
            };
            db.BankAccounts.Add(a2);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                a2.AccountNo, a2.AccountNoHTC, a2.AccountName, a2.BankCode, a2.DealerCode,
                a2.FlagAccGrtClaim, a2.FlagActive, a2.FlagisHTC, a2.CreatedDate, a2.CreatedBy,
                a2.LogLUDateTime, a2.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/bankaccounts/{acc}/toggle", async (string acc, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var a = (acc ?? "").Trim();
            var row = await db.BankAccounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AccountNo == a);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_BankAccount_CheckDB_BankAccountNotFound", accountNo = a });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.AccountNo, flagActive = row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // ===== đŸ”´ #228 Báº¢NG GIĂ Gá»¬I TIN â€” `Mst_PriceSend_Get` (SMS.V10/SMS.Biz/BizSMS.MasterData.cs:851) =====
        // MĂ n gá»‘c: `Views/SMS/FrmSMSPriceDealer.cs` (194 dĂ²ng, TCMotor DMSCarSv) â€” Ä‘áº¡i lĂ½ XEM báº£ng giĂ¡ gá»­i tin.
        // â ï¸ MĂ n **CHá»ˆ Äá»ŒC**: `FrmParam_Load` Ä‘áº·t `btnLuu/btnThem/btnEdit/btnReload/btnDelete.Visible = false` vĂ 
        //    thĂ¢n `btnLuu_Click` **rá»—ng** â‡’ khĂ´ng cĂ³ lá»‡nh ghi nĂ o Ä‘á»ƒ port. ÄĂ£ quĂ©t Cáº¢ gateway `SMS.WS/App_Code/WSSMS.cs`:
        //    chá»‰ cĂ³ `Mst_PriceSend_Get` + `Mst_PriceSend_GetEx01`, **khĂ´ng tá»“n táº¡i lá»‡nh Create/Update/Delete** trong
        //    toĂ n bá»™ SMS.V10 (báº£ng giĂ¡ do NCC/DBA náº¡p tháº³ng vĂ o DB) â‡’ Cá» Ă khĂ´ng thĂªm POST (khĂ´ng bá»‹a lá»‡nh ghi).
        //
        // BÆ¯á»C 3B: há»‡ `SMS.V10` **CHá»ˆ tá»“n táº¡i trĂªn mĂ¡y 150**, laptop KHĂ”NG cĂ³ â‡’ Ä‘Ă£ Ä‘á»c báº£n 150.
        //    `BizSMS.MasterData.cs` md5 `1bf83667` (1258 dĂ²ng).
        //
        // đŸ”´ Cá»™t tháº­t láº¥y tá»« `SqlUtils.BuildColumns` cá»§a biz (KHĂ”NG láº¥y tá»« lá»›p háº±ng `TblMst_PriceSend` phĂ­a client â€”
        //    lá»›p Ä‘Ă³ chá»‰ liá»‡t kĂª 5/8 cá»™t, THIáº¾U `BATCHTYPE`/`LUDTIME`/`LUBY`):
        //    COSTTYPE Â· SUPPLIERCODE Â· TELCOCODE Â· BATCHTYPE Â· EFFECTDATE Â· UNITPRICE Â· LUDTIME Â· LUBY
        //    + 3 cá»™t enrich qua left join: MCTCOSTTYPENAME Â· MSSUPPLIERNAME Â· MTCTELCONAME.
        // Client truyá»n cáº£ 5 bá»™ lá»c = chuá»—i Rá»–NG vĂ  `strLimitColList = "*"` â‡’ **láº¥y TOĂ€N Bá»˜ báº£ng, Ä‘á»§ cá»™t**.
        // Nguá»“n `order by mps.CostType asc`.
        app.MapGet("/api/smspricesends", async (AppDbContext db, ITenantContext t,
            string? costType, string? supplierCode, string? telCoCode, string? batchType) =>
        {
            var qy = db.SmsPriceSends.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(costType)) qy = qy.Where(x => x.CostType == costType!.Trim());
            if (!string.IsNullOrWhiteSpace(supplierCode)) qy = qy.Where(x => x.SupplierCode == supplierCode!.Trim());
            if (!string.IsNullOrWhiteSpace(telCoCode)) qy = qy.Where(x => x.TelCoCode == telCoCode!.Trim());
            if (!string.IsNullOrWhiteSpace(batchType)) qy = qy.Where(x => x.BatchType == batchType!.Trim());

            var items = await qy.OrderBy(x => x.CostType).ThenBy(x => x.SupplierCode).ThenBy(x => x.TelCoCode)
                .ThenByDescending(x => x.EffectDate)
                .Select(x => new { x.Id, x.CostType, x.SupplierCode, x.TelCoCode, x.BatchType, x.EffectDate,
                                   x.UnitPrice, x.LuDTime, x.LuBy, x.CostTypeName, x.SupplierName, x.TelCoName })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // đŸ”´ GIĂ ÄANG HIá»†U Lá»°C â€” port 1:1 khá»‘i `#tbl_Mst_PriceSend_Effect` (BizSMS.SMS.cs:279-295), lĂ  chá»— DUY NHáº¤T
        //    trong nguá»“n thá»±c sá»± CHá»ŒN giĂ¡ Ä‘á»ƒ tĂ­nh tiá»n lĂ´ tin:
        //      `inner join (select CostType, SupplierCode, TelCoCode, Max(EffectDate) â€¦`
        //       `where EffectDate <= @strDateEffect group by CostType, SupplierCode, TelCoCode)`
        //    â‡’ giĂ¡ hiá»‡u lá»±c = dĂ²ng cĂ³ `EffectDate` Lá»N NHáº¤T nhÆ°ng **â‰¤ ngĂ y má»‘c**, nhĂ³m theo Bá»˜ BA
        //      (CostType, SupplierCode, TelCoCode).
        // đŸ”´ HAI BáºªY cá»§a quy táº¯c nĂ y:
        //  1. NgĂ y má»‘c lĂ  `Sms_Batch.EffectDTime` â€” **ngĂ y hiá»‡u lá»±c cá»§a LĂ” TIN**, KHĂ”NG pháº£i ngĂ y hiá»‡n táº¡i.
        //     â‡’ tham sá»‘ `effectDate` báº¯t buá»™c do gá»i truyá»n vĂ o; máº·c Ä‘á»‹nh `DateTime.Now` chá»‰ lĂ  tiá»‡n dá»¥ng.
        //  2. `BatchType` **KHĂ”NG** náº±m trong `group by` láº«n Ä‘iá»u kiá»‡n join â‡’ giĂ¡ **khĂ´ng** Ä‘á»•i theo loáº¡i lĂ´
        //     (CSKH/QC), dĂ¹ báº£ng cĂ³ cá»™t Ä‘Ă³. Äá»«ng "sá»­a cho há»£p lĂ½" thĂ nh lá»c theo BatchType.
        app.MapGet("/api/smspricesends/effective", async (AppDbContext db, ITenantContext t,
            string? costType, string? supplierCode, string? telCoCode, DateTime? effectDate) =>
        {
            var mark = effectDate ?? DateTime.Now;
            var qy = db.SmsPriceSends.Where(x => x.OrgId == t.OrgId && x.EffectDate <= mark);
            if (!string.IsNullOrWhiteSpace(costType)) qy = qy.Where(x => x.CostType == costType!.Trim());
            if (!string.IsNullOrWhiteSpace(supplierCode)) qy = qy.Where(x => x.SupplierCode == supplierCode!.Trim());
            if (!string.IsNullOrWhiteSpace(telCoCode)) qy = qy.Where(x => x.TelCoCode == telCoCode!.Trim());

            var rows = await qy.AsNoTracking().ToListAsync();
            var items = rows
                .GroupBy(x => new { x.CostType, x.SupplierCode, x.TelCoCode })   // Ä‘Ăºng group by cá»§a nguá»“n
                .Select(g => g.OrderByDescending(x => x.EffectDate).First())     // Max(EffectDate)
                .OrderBy(x => x.CostType).ThenBy(x => x.SupplierCode).ThenBy(x => x.TelCoCode)
                .Select(x => new { x.CostType, x.SupplierCode, x.TelCoCode, x.BatchType, x.EffectDate,
                                   x.UnitPrice, x.CostTypeName, x.SupplierName, x.TelCoName })
                .ToList();
            return Results.Ok(new
            {
                markDate = mark, count = items.Count, items,
                note = "NgĂ y má»‘c pháº£i lĂ  ngĂ y hiá»‡u lá»±c cá»§a LĂ” TIN (Sms_Batch.EffectDTime), khĂ´ng pháº£i ngĂ y gá»­i.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #230 BRANDNAME Cá»¦A TĂ€I KHOáº¢N â€” `Acc_BrandName_Get` (BizSMS.Account.cs:1729) =====
        // MĂ n dĂ¹ng: `Views/SMS/FrmSendSMSAdvertisement.cs` (:238) vĂ  `FrmSendSMSOther.cs` (:238) Ä‘á»• combo ngÆ°á»i gá»­i;
        //   `SMS_Batch_Send` (SmsOutService.cs:133) láº¥y dĂ²ng Äáº¦U TIĂN Ä‘á»ƒ ghi vĂ o `Sms_Send.BranchName`.
        // BÆ¯á»C 3B: há»‡ `SMS.V10` CHá»ˆ cĂ³ trĂªn mĂ¡y 150 â‡’ Ä‘á»c báº£n 150; `BizSMS.Account.cs` md5 `0135096b` (2753 dĂ²ng).
        // Cá»™t: BRANDNAME (khoĂ¡ â€” nguá»“n `select distinct abn.BrandName`) Â· ACCOUNTCODE Â· LUDTIME Â· LUBY.
        //
        // đŸ”´ HĂ€NG RĂ€O Dá»® LIá»†U THEO TĂ€I KHOáº¢N (khĂ¡c háº³n #228): nguá»“n thay
        //    `zzzzClauseWhere_FilterAbilityOfUser` = `(abn.AccountCode = @strAccountCode) and` khi **KHĂ”NG** pháº£i SA,
        //    `-- Nothing.` khi LĂ€ SA. Trong khi `Mst_PriceSend_Get` Ä‘á»ƒ `-- Nothing.` á»Ÿ **cáº£ hai** nhĂ¡nh (báº£ng giĂ¡
        //    ai cÅ©ng xem Ä‘Æ°á»£c). â‡’ CĂ¹ng má»™t khuĂ´n hĂ m sinh mĂ£ nhÆ°ng hĂ ng rĂ o quyá»n KHĂC NHAU, pháº£i Ä‘á»c tá»«ng hĂ m.
        app.MapGet("/api/smsbrandnames", async (AppDbContext db, ITenantContext t, string? accountCode, string? brandName) =>
        {
            var qy = db.SmsBrandNames.Where(x => x.OrgId == t.OrgId);

            // Ăp Ä‘Ăºng hĂ ng rĂ o cá»§a nguá»“n: tĂ i khoáº£n KHĂ”NG pháº£i SysAdmin thĂ¬ chá»‰ tháº¥y brandname cá»§a chĂ­nh nĂ³.
            var code = accountCode?.Trim();
            if (!string.IsNullOrWhiteSpace(code))
            {
                var acc = await db.SmsAccounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AccountCode == code);
                var isSa = acc != null && acc.FlagSysAdmin == "1";
                if (!isSa) qy = qy.Where(x => x.AccountCode == code);
            }
            if (!string.IsNullOrWhiteSpace(brandName)) qy = qy.Where(x => x.BrandName == brandName!.Trim());

            var items = await qy.OrderBy(x => x.BrandName)      // nguá»“n: order by abn.BrandName asc
                .Select(x => new { x.Id, x.BrandName, x.AccountCode, x.LuDTime, x.LuBy })
                .ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                note = "KhĂ´ng truyá»n accountCode = xem táº¥t cáº£ (tÆ°Æ¡ng á»©ng tĂ i khoáº£n SysAdmin cá»§a nguá»“n).",
            });
        }).RequireAuthorization();


        // â ï¸ Cá» Ă khĂ´ng cĂ³ POST: gateway `SMS.WS/App_Code/WSSMS.cs` chá»‰ khai `Acc_BrandName_Get` (dĂ²ng 621) vĂ 
        //    `Acc_Balance_Get` (dĂ²ng 551) â€” khĂ´ng cĂ³ lá»‡nh ghi nĂ o cho hai báº£ng nĂ y. Sá»‘ dÆ° chá»‰ Ä‘á»•i qua
        //    `Acc_Transaction` (Ä‘Ă£ cĂ³ `POST /api/smsaccounts/{name}/tx`).

        // ===== đŸ”´đŸ”´đŸ”´ #782 `Ser_MST_ROWarrantyRenewal_Get` / `_Save` / `_Delete` â€” GIA Háº N Báº¢O HĂ€NH THEO VIN =====
        // `BizCarSv.AssignmentOfWork.cs`: `_Get` `:8426-8562` md5 `4ebaae7e` (122 dĂ²ng) Â· `_Save` `:8563-8865` md5 `c223bd03`
        // (263 dĂ²ng) Â· `_Delete` `:8866-9010` md5 `ccfd9887` (134 dĂ²ng). #541 Ä‘Ă£ port cá»¥m `â€¦RenewalCategory_*`.
        //
        // đŸ”´đŸ”´đŸ”´ **CHUá»–I NHĂ‚N-QUáº¢ KHĂ‰P KĂN Vá»I #541: XOĂ Má»˜T LOáº I GIA Háº N LĂ€ CĂC Báº¢N GHI DĂ™NG NĂ“ BIáº¾N Máº¤T**
        //   `_Get` dá»±ng báº£ng táº¡m báº±ng:
        //     `from [â€¦].Ser_MST_ROWarrantyRenewal smrowr **inner join** [â€¦].Ser_MST_ROWarrantyRenewalCategory smrowrc`
        //     `on smrowr.WrtReneCateCode = smrowrc.WrtReneCateCode`
        //   â‡’ báº£n ghi gia háº¡n trá» tá»›i **loáº¡i Ä‘Ă£ bá»‹ xoĂ¡ khá»i danh má»¥c** thĂ¬ **rÆ¡i khá»i káº¿t quáº£** (#410).
        //   VĂ  #541 Ä‘Ă£ ghi cho `â€¦RenewalCategory_Delete`: **KHĂ”NG cháº·n xoĂ¡ loáº¡i Ä‘ang Ä‘Æ°á»£c dĂ¹ng**.
        //   â‡’ GhĂ©p hai vĂ²ng: **xoĂ¡ loáº¡i â‡’ má»i báº£n gia háº¡n dĂ¹ng loáº¡i Ä‘Ă³ biáº¿n máº¥t khá»i mĂ n**, dá»¯ liá»‡u váº«n náº±m trong báº£ng
        //     nhÆ°ng **khĂ´ng Ä‘Æ°á»ng nĂ o nhĂ¬n tháº¥y** â€” khĂ´ng cáº£nh bĂ¡o á»Ÿ bÆ°á»›c xoĂ¡, khĂ´ng thĂ´ng bĂ¡o á»Ÿ bÆ°á»›c xem.
        //   đŸ“Œ CĂ¹ng lá»‘i láº­p luáº­n Ä‘Ă£ dĂ¹ng á»Ÿ #750â†”#752 vĂ  #760â†”#763: má»™t mĂ¬nh má»—i hĂ m Ä‘á»u "há»£p lĂ½", ghĂ©p láº¡i má»›i thĂ nh lá»— há»•ng.
        //
        // đŸ”´đŸ”´ **`_Save` KHĂ”NG CĂ“ GUARD NĂ€O â€” Äáº¾M Äá»¦ BA NGUá»’N (#747 + #760)**: `CMyException.Raise` = **0** Â·
        //   `this.Check*` = **0** Â· `my*_Check*` = **0**. TrĂ­ch trá»n `#region // Check Input Detail:` (luáº­t #403) ra **4 dĂ²ng**:
        //     `// Refine :` / `ds_ListROWarrantyRenewal.AcceptChanges();` /
        //     `DataTable dt_â€¦ = ds_ListROWarrantyRenewal.Tables["Ser_MST_ROWarrantyRenewal"];` / `#endregion`
        //   â‡’ **Dáº¡ng thá»© TĂM láº·p láº¡i** (#774): region tĂªn "Check" nhÆ°ng chá»©a **mĂ£ láº¥y dá»¯ liá»‡u**, khĂ´ng kiá»ƒm gĂ¬.
        //   â‡’ Há»‡ quáº£ cá»¥ thá»ƒ: `Tables["â€¦"]` **khĂ´ng kiá»ƒm null** â‡’ client gá»­i DataSet thiáº¿u báº£ng lĂ  **NullReference** ngay
        //     vĂ²ng `for` bĂªn dÆ°á»›i. Trong khi `_Delete` cĂ¹ng cá»¥m **cĂ³** `Raise` = 1 vĂ  `this.Check*` = 1 â‡’ **save má»Ÿ, delete cháº·t**.
        //
        // đŸ”´đŸ”´ **`select @@Identity ROWRID` + `Rows[0][0]` â€” Láº¦N THá»¨ TÆ¯** (sau #744 Â· #745 Â· #747).
        //   Máº«u Ä‘Ăºng Ä‘Ă£ tĂ¬m Ä‘Æ°á»£c á»Ÿ #747 (`Ser_Inv_QuoteStockOutOrderUpdate` dĂ¹ng `SCOPE_IDENTITY()` **cĂ¹ng batch**),
        //   nĂªn láº§n nĂ y **khĂ´ng cáº§n tĂ¬m láº¡i** â€” chá»‰ ghi nháº­n táº§n suáº¥t: bá»‘n láº§n, á»Ÿ bá»‘n file khĂ¡c nhau.
        // đŸ”´ **Tá»ª Vá»°NG Láº **: khá»‘i láº¥y `@@Identity` náº±m trong `#region // **dt_Ser_RO_WH**` â€” tĂªn cháº³ng liĂªn quan gĂ¬ tá»›i
        //   `ROWarrantyRenewal` â‡’ khá»‘i chĂ©p tá»« hĂ m xá»­ lĂ½ `Ser_RO` (há» #744/#745/#754/#772).
        // đŸ”´ **HAI Lá»I GHI WH TRONG CĂ™NG Má»˜T HĂ€M**: nhĂ¡nh cáº­p nháº­t dĂ¹ng `_dbWH.SaveData("Ser_MST_ROWarrantyRenewal", â€¦)`
        //   cĂ²n nhĂ¡nh thĂªm má»›i dĂ¹ng `_dbWH.ExecQuery("insert into Ser_MST_ROWarrantyRenewal â€¦")` â‡’ hai cÆ¡ cháº¿ khĂ¡c nhau
        //   cho cĂ¹ng má»™t báº£ng, cĂ¹ng má»™t hĂ m (khuĂ´n "hai DataTable song song" Ä‘Ă£ báº¯t á»Ÿ #715).
        // đŸ“Œ Â§12: Mini chÆ°a cĂ³ báº£ng nĂ y â‡’ Ä‘Ă£ thĂªm **entity + DbSet + Seeder CREATE TABLE** vĂ  ba endpoint dÆ°á»›i Ä‘Ă¢y,
        //   trong Ä‘Ă³ `GET` **Ä‘áº¿m** sá»‘ dĂ²ng sáº½ bá»‹ `inner join` nuá»‘t thay vĂ¬ láº·ng láº½ bá».
        // ===== đŸ”´đŸ”´đŸ”´ #784 `Ser_MST_ROComplaintDiagnosticError_Get` / `_Save` â€” DANH Má»¤C Lá»–I KHIáº¾U Náº I/CHáº¨N ÄOĂN =====
        // `BizCarSv.AssignmentOfWork.cs`: `_Get` `:7774-7909` md5 `97280bf1` (124 dĂ²ng) Â· `_Save` `:7910-8228` md5 `674f24fb`
        // (272 dĂ²ng). #538 Ä‘Ă£ port `_Delete` (`:8229`).
        //
        // đŸ”´đŸ”´đŸ”´ **MĂƒ Lá»–I MANG CHá»® "SAVE" NHÆ¯NG CHá»ˆ ÄÆ¯á»¢C NĂ‰M TRONG HĂ€M `_Delete`**
        //   `grep -rn "ROComplaintDiagnosticError**Save**_ROCDEIDNotExistInList"` toĂ n `TERP.BizCarSv` â‡’ **2 chá»—**, á»Ÿ
        //   `:8289` vĂ  `:8321` â€” **cáº£ hai náº±m NGOĂ€I `_Save`** (`:7910-8228`), tá»©c náº±m trong `_Delete`.
        //   â‡’ NgÆ°á»i tra log tháº¥y mĂ£ lá»—i cĂ³ chá»¯ `Save` sáº½ Ä‘i tĂ¬m luá»“ng **lÆ°u**, trong khi sá»± cá»‘ xáº£y ra á»Ÿ luá»“ng **xoĂ¡**.
        //     CĂ¹ng há» nhĂ£n-nĂ³i-dá»‘i #741/#755/#775, nhÆ°ng Ä‘Ă¢y lĂ  dáº¡ng **mĂ£ lá»—i bá»‹ Ä‘áº·t sai há» hĂ m ngay tá»« tĂªn háº±ng**.
        //   â‡’ VĂ  há»‡ quáº£ thá»© hai: `_Save` **tháº­t sá»± khĂ´ng cĂ³ guard nĂ o** â€” Ä‘áº¿m Ä‘á»§ ba nguá»“n (#747 + #760):
        //     `CMyException.Raise` = **0** Â· `this.Check*` = **0** Â· `my*_Check*` = **0**; mĂ£ lá»—i máº·c Ä‘á»‹nh cá»§a nĂ³
        //     (`â€¦_Save`) **khĂ´ng Ä‘Æ°á»£c nĂ©m á»Ÿ Ä‘Ă¢u cáº£**.
        //
        // đŸ”´đŸ”´ **Tá»ª Vá»°NG Láº  â€” Láº¦N NĂ€Y LĂ€ CHĂ‰P KHá»I THáº¬T** (Ă¡p bĂ i há»c vá»«a rĂºt á»Ÿ #783: xĂ¡c Ä‘á»‹nh Báº¢NG ÄĂCH trÆ°á»›c)
        //   Trong `_Save`, biáº¿n chá»©a cĂ¢u SQL tĂªn lĂ  `strSql_Get_Ser_MST_**ROWorkArising**_Row`, cĂ²n báº£ng Ä‘Ă­ch thĂ¬ Ä‘Ăºng lĂ 
        //   `from **Ser_MST_ROComplaintDiagnosticError** t`. â‡’ Báº£ng Ä‘Ă­ch **khá»›p tĂªn hĂ m**, chá»‰ **tĂªn biáº¿n** láº¡c â‡’ khĂ¡c #783
        //   (á»Ÿ Ä‘Ă³ báº£ng Ä‘Ă­ch má»›i lĂ  thá»© khá»›p cĂ²n tĂªn hĂ m sai) â‡’ **láº§n nĂ y Ä‘Ăºng lĂ  khá»‘i chĂ©p tá»« `Ser_MST_ROWorkArising_Save`**.
        //   Báº£n `_Get` cÅ©ng dĂ­nh: alias báº£ng lĂ  `smro**ww**` (viáº¿t táº¯t cá»§a `ROWarrantyWork`) trong má»™t cĂ¢u Ä‘á»c
        //   `Ser_MST_ROComplaintDiagnosticError`.
        //
        // đŸ”´ **N+1 TRUY Váº¤N**: `_Save` cháº¡y `for (int i = 0; i < dt_â€¦_Input.Rows.Count; i++)` vĂ  **bĂªn trong vĂ²ng láº·p** gá»i
        //   `_dbMain.ExecQuery(strSql_Get_â€¦_Row, "@strErrorCode", â€¦Rows[i]["ErrorCode"])` â‡’ nháº­p N dĂ²ng lĂ  **N láº§n round-trip**
        //   chá»‰ Ä‘á»ƒ há»i "mĂ£ nĂ y Ä‘Ă£ cĂ³ chÆ°a". Vá»›i mĂ n nháº­p danh má»¥c hĂ ng loáº¡t thĂ¬ Ä‘Ă¢y lĂ  chi phĂ­ tháº¥y rĂµ.
        // âª **`_Get` KHĂ”NG join báº£ng nĂ o** (`select smroww.* into #tmpsmroww from [â€¦].Ser_MST_ROComplaintDiagnosticError`)
        //   â‡’ **khĂ´ng nuá»‘t dĂ²ng** â€” khĂ¡c háº³n `_Get` cá»§a cá»¥m gia háº¡n á»Ÿ #782 vá»‘n `inner join` sang danh má»¥c loáº¡i.
        //   Bá»‘n bá»™ lá»c (`ErrorCode`/`ErrorName`/`ErrorTypeCode`/`FlagActive`) Ä‘á»u qua `BuildClause`, **khĂ´ng guard**
        //   `StartsWith("and")` â‡’ rá»—ng lĂ  tráº£ trá»n danh má»¥c â€” bĂ¬nh thÆ°á»ng vá»›i danh má»¥c (láº­p luáº­n #765).
        // đŸ“Œ Â§12: Mini chÆ°a cĂ³ báº£ng nĂ y â‡’ thĂªm **entity + DbSet + Seeder CREATE TABLE** + hai endpoint dÆ°á»›i Ä‘Ă¢y;
        //   `POST` **gom má»™t truy váº¥n** thay vĂ¬ N+1, vĂ  **cĂ³** guard mĂ£ rá»—ng (khĂ¡c nguá»“n CĂ“ CHá»¦ Ă).
        app.MapGet("/api/complaintdiagerrors", async (AppDbContext db, ITenantContext t,
            string? errorCode, string? errorName, string? errorTypeCode, string? flagActive) =>
        {
            var qy = db.RoComplaintDiagnosticErrors.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(errorCode)) qy = qy.Where(x => x.ErrorCode == errorCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(errorName)) qy = qy.Where(x => x.ErrorName!.Contains(errorName!.Trim()));
            if (!string.IsNullOrWhiteSpace(errorTypeCode)) qy = qy.Where(x => x.ErrorTypeCode == errorTypeCode!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var items = await qy.OrderBy(x => x.ErrorCode).Take(500)
                .Select(x => new { x.ErrorCode, x.ErrorName, x.ErrorTypeCode, x.ErrorDesc, x.Remark, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1227 Â§12 + #1550 ErrorDesc/Remark
            return Results.Ok(new
            {
                count = items.Count, items,
                sourceGetJoinsNothing = "AM TINH: _Get chi select ... into #tmpsmroww tu mot bang, KHONG join => khong nuot dong (khac _Get cua cum gia han o #782)",
                sourceAliasIsFromAnotherTable = "alias trong _Get la smroww (viet tat ROWarrantyWork) tren cau doc Ser_MST_ROComplaintDiagnosticError",
            });
        }).RequireAuthorization();


        app.MapPost("/api/complaintdiagerrors", async (List<ComplaintDiagErrorDto> rows, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Danh sĂ¡ch rá»—ng." });
            // đŸ“Œ KHĂC NGUá»’N CĂ“ CHá»¦ Ă: nguá»“n _Save khĂ´ng guard gĂ¬ (ba nguá»“n Ä‘áº¿m Ä‘á»u = 0).
            for (var i = 0; i < rows.Count; i++)
                if (string.IsNullOrWhiteSpace(rows[i].ErrorCode))
                    return Results.BadRequest(new { error = "ErrorCode rá»—ng.", line = i + 1 });
            var codes = rows.Select(r => r.ErrorCode!.Trim().ToUpperInvariant()).Distinct().ToList();
            // Nguá»“n há»i tá»«ng dĂ²ng má»™t (N+1). Mini gom Má»˜T truy váº¥n.
            var existing = await db.RoComplaintDiagnosticErrors
                .Where(x => x.OrgId == t.OrgId && codes.Contains(x.ErrorCode)).ToListAsync();
            var byCode = existing.GroupBy(x => x.ErrorCode).ToDictionary(g => g.Key, g => g.First());
            var created = 0; var updated = 0;
            var by1096 = (partnerUserCode ?? "system").Trim();
            foreach (var r in rows)
            {
                var code = r.ErrorCode!.Trim().ToUpperInvariant();
                var isNew1096 = !byCode.TryGetValue(code, out var row);
                if (isNew1096)
                {
                    row = new RoComplaintDiagnosticError { OrgId = t.OrgId, ErrorCode = code };
                    db.RoComplaintDiagnosticErrors.Add(row); byCode[code] = row; created++;
                }
                else updated++;
                row!.ErrorName = r.ErrorName; row.ErrorTypeCode = r.ErrorTypeCode; row.ErrorDesc = r.ErrorDesc; row.Remark = r.Remark;   // #1550
                if (!string.IsNullOrWhiteSpace(r.FlagActive)) row.FlagActive = r.FlagActive!;
                // #1096: nhanh TAO nguon ghi du 4 cot nhat ky; nhanh SUA chi ghi LogLUDateTime/LogLUBy.
                var now1096 = DateTime.Now;
                if (isNew1096) { row.CreatedDate = now1096; row.CreatedBy = by1096; }
                row.LogLUDateTime = now1096; row.LogLUBy = by1096;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                created, updated,
                sourceSaveHasNoGuard = "_Save: Raise=0, this.Check*=0, my*_Check*=0; ma loi mac dinh cua no (..._Save) KHONG duoc nem o dau ca",
                sourceErrorCodeNamedSaveButThrownInDelete = "ROComplaintDiagnosticErrorSave_ROCDEIDNotExistInList chi xuat hien o :8289 va :8321 â€” CA HAI nam trong _Delete, khong phai _Save => tra log se di nham luong",
                sourceSqlVarNamedAfterAnotherTable = "bien SQL trong _Save ten la strSql_Get_Ser_MST_ROWorkArising_Row nhung bang dich dung la Ser_MST_ROComplaintDiagnosticError => chep khoi tu Ser_MST_ROWorkArising_Save (ap bai hoc #783: bang dich khop ten ham thi CAI TEN BIEN moi la thu lac)",
                sourceDoesNPlusOneQueries = "_Save goi _dbMain.ExecQuery BEN TRONG vong for tren tung dong => nhap N dong la N round-trip; Mini gom MOT truy van",
            });
        }).RequireAuthorization();

        app.MapGet("/api/rowarrantyrenewals", async (AppDbContext db, ITenantContext t, string? vin) =>
        {
            var qy = db.RoWarrantyRenewals.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(x => x.VIN == vin!.Trim().ToUpperInvariant());
            var rows = await qy.OrderBy(x => x.VIN).Take(500).AsNoTracking().ToListAsync();
            var cateCodes = rows.Select(x => x.WrtReneCateCode ?? "").Distinct().ToList();
            var known = await db.WarrantyRenewalCategoryMsts
                .Where(c => c.OrgId == t.OrgId && cateCodes.Contains(c.WrtReneCateCode))
                .Select(c => c.WrtReneCateCode).ToListAsync();
            var droppedByInnerJoin = rows.Count(x => !known.Contains(x.WrtReneCateCode ?? ""));
            return Results.Ok(new
            {
                count = rows.Count, items = rows, droppedByInnerJoin,
                sourceInnerJoinsCategory = "nguon _Get: inner join Ser_MST_ROWarrantyRenewalCategory on WrtReneCateCode => ban ghi tro toi loai da xoa se BIEN MAT",
                chainWithCategoryDelete = "#541 da ghi: ...RenewalCategory_Delete KHONG chan xoa loai dang duoc dung => xoa loai la moi ban gia han dung no bien mat khoi man, du lieu van con trong bang",
            });
        }).RequireAuthorization();


        app.MapPost("/api/rowarrantyrenewals", async (List<RoWarrantyRenewalDto> rows, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // đŸ“Œ KHĂC NGUá»’N CĂ“ CHá»¦ Ă: nguá»“n _Save khĂ´ng guard gĂ¬ (Raise/this.Check/my*_Check Ä‘á»u 0).
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Danh sĂ¡ch rá»—ng.", sourceWouldThrowNullReference = "nguon lay Tables[\"Ser_MST_ROWarrantyRenewal\"] khong kiem null => thieu bang la NullReference o vong for" });
            for (var i = 0; i < rows.Count; i++)
                if (string.IsNullOrWhiteSpace(rows[i].VIN))
                    return Results.BadRequest(new { error = "ChÆ°a nháº­p VIN.", line = i + 1 });
            var saved = 0;
            foreach (var r in rows)
            {
                var vin = r.VIN!.Trim().ToUpperInvariant();
                var cate = r.WrtReneCateCode?.Trim();
                var row = await db.RoWarrantyRenewals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin && x.WrtReneCateCode == cate);
                var isNew1097 = row is null;
                if (row is null) { row = new RoWarrantyRenewal { OrgId = t.OrgId, VIN = vin, WrtReneCateCode = cate }; db.RoWarrantyRenewals.Add(row); }
                row.Remark = r.Remark;
                row.WrtReneDate = r.WrtReneDate;   // #1551: nguon ghi WrtReneDate o CA hai nhanh
                // #1097: nhanh TAO nguon ghi du 4 cot nhat ky; nhanh SUA chi ghi LogLUDateTime/LogLUBy.
                var by1097 = (partnerUserCode ?? "system").Trim(); var now1097 = DateTime.Now;
                if (isNew1097) { row.CreatedDate = now1097; row.CreatedBy = by1097; row.FlagActive = "1"; }   // #1551: nguon hardcode FlagActive=1 khi TAO
                row.LogLUDateTime = now1097; row.LogLUBy = by1097;
                saved++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                saved,
                sourceSaveHasNoGuard = "nguon _Save: Raise=0, this.Check*=0, my*_Check*=0; region // Check Input Detail chi co AcceptChanges + lay Tables[...] => DANG THU TAM (#774) lap lai",
                sourceUsesAtAtIdentityFourthTime = "select @@Identity ROWRID + Rows[0][0] â€” lan thu TU sau #744/#745/#747; mau dung la SCOPE_IDENTITY cung batch (#747)",
                sourceTwoWriteMechanismsForWh = "nhanh cap nhat dung _dbWH.SaveData con nhanh them moi dung _dbWH.ExecQuery(insert into ...) => hai co che cho cung mot bang trong cung mot ham",
            });
        }).RequireAuthorization();


        app.MapDelete("/api/rowarrantyrenewals/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.RoWarrantyRenewals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            // Nguá»“n _Delete CĂ“ guard (Raise=1 + this.Check*=1) â€” ngÆ°á»£c vá»›i _Save.
            if (row is null) return Results.NotFound(new { id, sourceDeleteHasGuardUnlikeSave = true });
            db.RoWarrantyRenewals.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        }).RequireAuthorization();

        // ===== đŸ”´đŸ”´đŸ”´ #781 `SmsAccountPassword_ResetCache` + `Cm_GetDTime` â€” TĂN HĂ€M NĂ“I Dá»I, VĂ€ NGUá»’N THá»œI GIAN THá»¨ TÆ¯ =====
        // `SmsAccountPassword_ResetCache` (`BizCarSv.Master.cs:8461-8587` md5 `8836730b`, 115 dĂ²ng, `Raise` = **0**) Â·
        // `Cm_GetDTime` (`BizCarSv.Common.cs:1631-1645` md5 `1308bcf8`, **13 dĂ²ng**). Cáº£ hai Ä‘á»u Ä‘Æ°á»£c WS gá»i.
        // đŸ”´ BÆ¯á»C 3B (`Common.cs` **khĂ¡c nhau giá»¯a hai mĂ¡y**, +666 dĂ²ng á»Ÿ 150): `Cm_GetDTime` á»Ÿ laptop `:1631`, á»Ÿ 150
        //   `:2297` â€” lá»‡ch 666 Ä‘Ăºng báº±ng chĂªnh lá»‡ch file, vĂ  md5 **chuáº©n hoĂ¡** hai bĂªn Ä‘á»u `d3a2c2efâ€¦` â‡’ **giá»‘ng há»‡t**.
        //
        // đŸ”´đŸ”´đŸ”´ **`SmsAccountPassword_ResetCache` KHĂ”NG Äá»˜NG Äáº¾N CACHE â€” NĂ“ Äá»”I Máº¬T KHáº¨U TRONG CSDL**
        //   ToĂ n bá»™ pháº§n viá»‡c cá»§a hĂ m lĂ  má»™t cĂ¢u:
        //     `update t set **SmsAccountPassword = @strPasswordNew** from **Sms_Account** t where (1=1) and SmsAccountCode = @strAccountCode;`
        //   â‡’ TĂªn hĂ m nĂ³i "Ä‘áº·t láº¡i **bá»™ nhá»› Ä‘á»‡m**" â€” má»™t thao tĂ¡c nghe vĂ´ háº¡i, thÆ°á»ng Ä‘Æ°á»£c cáº¥p quyá»n rá»™ng rĂ£i â€” trong khi
        //     viá»‡c tháº­t lĂ  **Ä‘á»•i máº­t kháº©u tĂ i khoáº£n gá»­i SMS**. CĂ¹ng há» #751 (`SerGetToCCare` tĂªn Get nhÆ°ng lĂ  hĂ m ghi),
        //     nhÆ°ng náº·ng hÆ¡n vĂ¬ **cĂ¡i tĂªn trá»±c tiáº¿p lĂ m sai lá»‡ch Ä‘Ă¡nh giĂ¡ rá»§i ro khi phĂ¢n quyá»n**.
        //   đŸ”´ **Máº­t kháº©u ghi tháº³ng chá»¯ rĂµ** vĂ o cá»™t `SmsAccountPassword` â€” láº·p láº¡i Ä‘Ăºng bá»‡nh Ä‘Ă£ chá»©ng minh á»Ÿ #760
        //     (`Sys_User.UserPassword`). Hai há»‡ tĂ i khoáº£n khĂ¡c nhau, cĂ¹ng má»™t cĂ¡ch lÆ°u.
        //   đŸ”´ **`#region // Check:` Rá»–NG HOĂ€N TOĂ€N** (trĂ­ch trá»n Ä‘Ăºng 2 dĂ²ng `#region`/`#endregion` â€” Ä‘á»§ Ä‘iá»u kiá»‡n #403)
        //     â‡’ khĂ´ng kiá»ƒm tĂ i khoáº£n tá»“n táº¡i, khĂ´ng kiá»ƒm Ä‘á»™ máº¡nh máº­t kháº©u. MĂ£ tĂ i khoáº£n sai â‡’ `nResult = 0`, **khĂ´ng lá»—i**.
        //   đŸ”´ **`myUtils_ValidateId(...)` bá»‹ comment trá»n** ngay phĂ­a trĂªn â‡’ **khĂ´ng chá»‘ng gá»i láº·p** (khĂ¡c Ä‘áº¡i Ä‘a sá»‘ hĂ m khĂ¡c).
        //   âªâª **HAI ÄIá»‚M LĂ€M ÄĂNG, pháº£i ghi cho cĂ¢n**: (1) cĂ¢u lá»‡nh **tham sá»‘ hoĂ¡ Ä‘áº§y Ä‘á»§** (`@strPasswordNew`,
        //     `@strAccountCode`) â€” **khĂ´ng** bake chuá»—i nhÆ° #768; (2) `int nResult = _dbMain.ExecNonQuery(...)` rá»“i
        //     `CMyDataSet.SetRemark(ref mdsFinal, nResult)` â‡’ **sá»‘ dĂ²ng áº£nh hÆ°á»Ÿng Ä‘Æ°á»£c tráº£ vá» cho client**, nĂªn bĂªn gá»i
        //     **cĂ³ thá»ƒ** tá»± phĂ¡t hiá»‡n "Ä‘á»•i 0 dĂ²ng" â€” thá»© mĂ  ráº¥t nhiá»u hĂ m xoĂ¡/sá»­a khĂ¡c trong há»‡ khĂ´ng lĂ m (#710/#736/#742).
        //
        // đŸ”´đŸ”´ **`Cm_GetDTime` LĂ€ NGUá»’N THá»œI GIAN THá»¨ TÆ¯ Cá»¦A Há»†**
        //   ThĂ¢n Ä‘Ăºng má»™t dĂ²ng cĂ³ nghÄ©a: `SetRemark(ref mdsFinal, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.**ffffff**"))`.
        //   #752 Ä‘Ă£ liá»‡t kĂª ba nguá»“n trong `CommonGetMixItem`: `GetTDate` (tham sá»‘ cáº¥u hĂ¬nh) Â· `GetTDateTime` (giá» **app**,
        //     Ä‘á»‹nh dáº¡ng `yyyy-MM-dd HH:mm:ss`) Â· `GetDateTimeDB` (giá» **CSDL**). `Cm_GetDTime` lĂ  nguá»“n **thá»© tÆ°**:
        //     váº«n giá» app **nhÆ°ng cĂ³ 6 chá»¯ sá»‘ pháº§n giĂ¢y**.
        //   â‡’ Client láº¥y má»‘c tá»« `Cm_GetDTime` rá»“i Ä‘em so/ghĂ©p vá»›i má»‘c láº¥y tá»« `GetTDateTime` sáº½ **lá»‡ch Ä‘á»‹nh dáº¡ng**
        //     (má»™t bĂªn cĂ³ `.ffffff`, má»™t bĂªn khĂ´ng) â‡’ so chuá»—i thĂ¬ sai, vĂ  cáº¯t chuá»—i thĂ¬ máº¥t pháº§n giĂ¢y.
        //   âª KhĂ´ng cĂ³ guard, khĂ´ng transaction, khĂ´ng cháº¡m CSDL â‡’ Ä‘Ăºng báº£n cháº¥t má»™t hĂ m tiá»‡n Ă­ch.
        // âªâª **`ProcessBizReturn_LogFile` ÄĂƒ CHáº¾T**: Ä‘áº¿m toĂ n solution `grep -rho "ProcessBizReturn_LogFile("` = **1**
        //   â‡’ Ä‘Ăºng dĂ²ng khai bĂ¡o, **khĂ´ng ai gá»i** (Ă¡p luáº­t #758 â€” vĂ  á»Ÿ Ä‘Ă¢y chá»‰ 1 hit nĂªn khĂ´ng dĂ­nh báº«y `Web References/`).
        // đŸ“Œ Mini: `POST /api/smsaccounts/{accountCode}/reset-password` â€” **Ä‘áº·t Ä‘Ăºng tĂªn theo viá»‡c tháº­t**, lÆ°u **bÄƒm**,
        //   tráº£ `affectedRows` nhÆ° nguá»“n, vĂ  **thĂªm** guard tĂ i khoáº£n tá»“n táº¡i (khĂ¡c nguá»“n CĂ“ CHá»¦ Ă).
        app.MapPost("/api/smsaccounts/{accountCode}/reset-password", async (string accountCode, SmsResetPwdDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = accountCode.Trim();
            var pwd = dto.PasswordNew ?? "";
            if (pwd.Length < 1) return Results.BadRequest(new { error = "Máº­t kháº©u má»›i rá»—ng." });
            var acc = await db.SmsAccounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AccountCode == code);
            // đŸ“Œ KHĂC NGUá»’N CĂ“ CHá»¦ Ă: nguá»“n cĂ³ #region Check Rá»–NG â‡’ mĂ£ sai chá»‰ cho affectedRows = 0, khĂ´ng bĂ¡o lá»—i.
            if (acc is null)
                return Results.NotFound(new
                {
                    accountCode = code, affectedRows = 0,
                    sourceWouldReturnZeroSilently = "nguon khong kiem tai khoan ton tai; ma sai chi cho nResult = 0 va KHONG bao loi",
                });
            acc.SmsAccountPasswordHash = HashPwd(pwd);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                accountCode = code, affectedRows = 1,
                sourceFunctionNameLies = "ten nguon la SmsAccountPassword_ResetCache (dat lai bo nho dem) nhung than la update Sms_Account set SmsAccountPassword = ... => DOI MAT KHAU trong CSDL; ten lam sai lech danh gia rui ro khi phan quyen",
                sourceStoresPlaintext = "nguon ghi thang chuoi ro vao cot SmsAccountPassword â€” cung benh #760 (Sys_User.UserPassword); Mini luu bam",
                sourceCheckRegionEmpty = "#region // Check: rong hoan toan (dang d cua #728) va myUtils_ValidateId bi comment tron => khong chong goi lap",
                sourceDoesTwoThingsRight = "AM TINH: cau lenh THAM SO HOA day du (khac #768) va tra ve so dong anh huong qua SetRemark(nResult) nen ben goi CO THE tu phat hien doi 0 dong",
            });
        }).RequireAuthorization();


        // #781 `Cm_GetDTime` â€” nguá»“n thá»i gian THá»¨ TÆ¯ cá»§a há»‡ (giá» app, 6 chá»¯ sá»‘ pháº§n giĂ¢y).
        // ===== đŸ”´đŸ”´đŸ”´ #787 QUĂ‰T TOĂ€N NHĂ“M `Ser_MST_*_Save` TRONG `AssignmentOfWork.cs` â€” 3/6 KHĂ”NG CĂ“ GUARD NĂ€O =====
        // Thá»±c hiá»‡n Ä‘Ăºng "nÆ¡i cáº§n soi tiáº¿p" Ä‘Ă£ ghi á»Ÿ #786. CĂ¡ch lĂ m: `grep -oE "TError\.ErrCarSv\.[A-Za-z0-9_]*Save_[A-Za-z0-9_]*NotExistInList"`
        // Ä‘á»ƒ láº¥y danh sĂ¡ch mĂ£ lá»—i cĂ¹ng khuĂ´n, rá»“i **Ä‘á»‹nh vá»‹ sá»‘ dĂ²ng cá»§a tá»«ng mĂ£** vĂ  so vá»›i **ranh giá»›i hĂ m** (`grep -nE`
        // máº«u khai bĂ¡o), cuá»‘i cĂ¹ng Ä‘áº¿m guard theo **ba nguá»“n** (#747 + #760) cho tá»«ng `_Save`.
        //
        // **Báº¢NG Äá»I CHIáº¾U 6 Cá»¤M** (sá»‘ dĂ²ng theo `BizCarSv.AssignmentOfWork.cs`):
        //   | cá»¥m                            | `_Save`      | `_Delete`    | mĂ£ `â€¦Save_â€¦NotExistInList` náº±m á»Ÿ | guard cá»§a `_Save`        |
        //   |--------------------------------|--------------|--------------|----------------------------------|--------------------------|
        //   | `ROWarrantyWork`               | `:4111-5453` | `:5454-â€¦`    | **cáº£ hai** (4173 Â· 5514)         | âœ… `Raise` = 2           |
        //   | `ROWorkArising`                | `:6024-6349` | `:6350-6495` | **cáº£ hai** (6084 Â· 6409)         | âœ… `Raise` = 1           |
        //   | `ROWorkArisingQuota`           | `:7242-7593` | `:7594-7909` | **chá»‰ `_Delete`** (7653)         | âœ… `Raise` = 1 + `Check` = 1 |
        //   | `PartExtra`                    | `:6616-6944` | `:6971-7120` | **chá»‰ `_Delete`**                | âŒ **0 / 0 / 0**         |
        //   | `ROComplaintDiagnosticError`   | `:7910-8228` | `:8229-â€¦`    | **chá»‰ `_Delete`** (8289 Â· 8321)  | âŒ **0 / 0 / 0**         |
        //   | `ROWarrantyRenewal`            | `:8563-8865` | `:8866-9010` | **chá»‰ `_Delete`** (8925)         | âŒ **0 / 0 / 0**         |
        //
        // đŸ”´đŸ”´đŸ”´ **Káº¾T QUáº¢: 3/6 hĂ m lÆ°u danh má»¥c cá»§a file nĂ y KHĂ”NG kiá»ƒm gĂ¬ cáº£.** Ba cá»¥m Ä‘Ă³ (`PartExtra` #786,
        //   `ROComplaintDiagnosticError` #784, `ROWarrantyRenewal` #782) Ä‘á»u lĂ  nhá»¯ng cá»¥m tĂ´i Ä‘á»c **theo hĂ ng Ä‘á»£i**,
        //   khĂ´ng pháº£i chá»n vĂ¬ nghi cĂ³ lá»—i â‡’ tá»‰ lá»‡ 50% nĂ y **khĂ´ng pháº£i do cĂ¡ch chá»n máº«u**.
        //
        // â ï¸â ï¸ **VĂ€ ÄĂ‚Y LĂ€ CHá»– TĂ”I SUĂT Káº¾T LUáº¬N SAI**: nhĂ¬n ba dĂ²ng Ä‘áº§u báº£ng ráº¥t dá»… rĂºt ra "mĂ£ lá»—i cĂ³ máº·t trong `_Save`
        //   âŸº `_Save` cĂ³ guard" â€” má»™t tÆ°Æ¡ng quan gá»n vĂ  cĂ³ váº» giáº£i thĂ­ch Ä‘Æ°á»£c má»i thá»©. **`ROWorkArisingQuota` bĂ¡c bá» nĂ³**:
        //   mĂ£ `â€¦QuotaSave_ROWTIDNotExistInList` **chá»‰** xuáº¥t hiá»‡n á»Ÿ `_Delete` (7653), **nhÆ°ng `_Save` váº«n cĂ³ guard Ä‘áº§y Ä‘á»§**
        //   (`Raise` = 1 **vĂ ** `this.Check*` = 1) â€” nĂ³ **dĂ¹ng mĂ£ lá»—i khĂ¡c**.
        //   â‡’ **Vá»‹ trĂ­ cá»§a má»™t mĂ£ lá»—i KHĂ”NG pháº£i proxy cho sá»± tá»“n táº¡i cá»§a guard.** Muá»‘n biáº¿t cĂ³ guard hay khĂ´ng thĂ¬
        //     **pháº£i Ä‘áº¿m guard**, khĂ´ng Ä‘Æ°á»£c suy tá»« tĂªn/vá»‹ trĂ­ háº±ng mĂ£ lá»—i. (CĂ¹ng há» vá»›i luáº­t "Háº°NG â‰  GIĂ TRá»".)
        //   đŸ“Œ Náº¿u dá»«ng á»Ÿ tÆ°Æ¡ng quan Ä‘Ă³, tĂ´i Ä‘Ă£ xáº¿p nháº§m `ROWorkArisingQuota` vĂ o nhĂ³m há»ng vĂ  bĂ¡o **4/6** thay vĂ¬ 3/6.
        //
        // đŸ“Œ Mini: endpoint dÆ°á»›i Ä‘Ă¢y cĂ´ng bá»‘ báº£ng trĂªn Ä‘á»ƒ cĂ¡c lÆ°á»£t sau khá»i quĂ©t láº¡i, vĂ  Ä‘á»ƒ khi port thĂªm má»™t cá»¥m
        //   `Ser_MST_*` thĂ¬ biáº¿t ngay pháº£i kiá»ƒm gĂ¬.
        // ===== đŸ”´đŸ”´đŸ”´ #788 `Ser_RO_Statistic_Service_ByGroup` â†” `_WH` â€” THá»NG KĂ Dá»CH Vá»¤ THEO NHĂ“M Sá»¬A CHá»®A =====
        // `BizCarSv.Service.Report.cs:663-841` md5 `29ae9ae8` (169 dĂ²ng) â†” `BizCarSv.WH.cs:12134-12309` md5 `c5dd6e24` (166 dĂ²ng).
        // DIFF trá»n hĂ m: khĂ¡c **handle** (`_dbDealer` vs `_dbWH`), **nguá»“n `Ser_groupRepair`** (CommonCenter vs cá»¥c bá»™),
        // **hoa/thÆ°á»ng cá»§a tá»« khoĂ¡ SQL** (`SELECT/FROM/INNER JOIN` vs `select/from/inner join`) vĂ  **lá»›p mĂ£ lá»—i**
        // â‡’ **cáº·p LĂ€NH vá» nghiá»‡p vá»¥** (nhÆ° #779, khĂ¡c #771).
        //
        // đŸ”´ **Báº¢N `_WH` DĂ™NG Lá»P Háº°NG MĂƒ Lá»–I KHĂC**: `TError.ErrCarSv**_WH**.Ser_RO_Statistic_Service_ByGroup_WH`
        //   trong khi báº£n Ä‘áº¡i lĂ½ dĂ¹ng `TError.**ErrCarSv**.â€¦`. Äáº¿m toĂ n `TERP.BizCarSv`: `TError.ErrCarSv_WH.` xuáº¥t hiá»‡n
        //   **128** láº§n â‡’ Ä‘Ă¢y lĂ  **lá»›p mĂ£ lá»—i riĂªng cho nhĂ¡nh kho**, khĂ´ng pháº£i cĂ¡ biá»‡t cá»§a cáº·p nĂ y.
        //   â‡’ Há»‡ quáº£ khi tra sá»± cá»‘: cĂ¹ng má»™t nghiá»‡p vá»¥ nhÆ°ng **hai khĂ´ng gian mĂ£ lá»—i**; grep má»™t tĂªn mĂ£ sáº½ **bá» sĂ³t nhĂ¡nh kia**.
        //
        // đŸ”´đŸ”´đŸ”´ **Bá»N PHĂ‰P Ná»I TRONG â€” VĂ€ Má»˜T TRONG Sá» ÄĂ“ LĂ€M THIáº¾U Sá» LIá»†U THá»NG KĂ**
        //   Báº£ng táº¡m: `from Ser_RO ro **inner join** Ser_Customer cus â€¦ **JOIN** Ser_Car car on ro.CarID = car.CarID
        //   **and ro.CusID = car.CusID** and ro.DealerCode = car.DealerCode`
        //   â ï¸ `JOIN` viáº¿t tráº§n **chĂ­nh lĂ  INNER JOIN** â€” dá»… Ä‘á»c lÆ°á»›t thĂ nh "join thÆ°á»ng, cháº¯c khĂ´ng sao".
        //   â‡’ (a) khĂ¡ch bá»‹ xoĂ¡ â‡’ máº¥t RO; (b) **xe Ä‘á»•i chá»§** â‡’ `ro.CusID` (chá»§ lĂºc láº­p lá»‡nh) â‰  `car.CusID` (chá»§ hiá»‡n táº¡i)
        //     â‡’ **RO cÅ© rÆ¡i khá»i thá»‘ng kĂª** â€” **Ä‘Ăºng bá»‡nh Ä‘Ă£ báº¯t á»Ÿ #752** (`DMSWROGet`), nay gáº·p láº§n thá»© hai á»Ÿ má»™t bĂ¡o cĂ¡o.
        //   CĂ¢u tráº£ vá» cĂ²n `**inner join** Ser_Mst_Service ss` â‡’ (c) **dá»‹ch vá»¥ Ä‘Ă£ xoĂ¡ khá»i danh má»¥c thĂ¬ dĂ²ng dá»‹ch vá»¥ biáº¿n máº¥t**
        //     â‡’ **tá»•ng thá»‘ng kĂª thiáº¿u**, vĂ  thiáº¿u **im láº·ng** vĂ¬ bĂ¡o cĂ¡o váº«n ra sá»‘.
        //   âª `left join Ser_groupRepair r` â‡’ dá»‹ch vá»¥ **chÆ°a gáº¯n nhĂ³m** váº«n Ä‘Æ°á»£c Ä‘áº¿m â€” Ä‘Ăºng Ă½ (nhĂ³m lĂ  thĂ´ng tin phá»¥).
        // đŸ“Œ Mini: `GET /api/report/service-statistic-by-group` â€” **Ä‘áº¿m riĂªng** ba nguyĂªn nhĂ¢n máº¥t dĂ²ng thay vĂ¬ Ä‘á»ƒ im láº·ng.
        // ===== đŸ”´ #5892 THIáº¾U Háº²N THAM Sá» `status` â€” `FrmReportROTotalServiceByGroup` dĂ¹ng nhiá»u checkbox =====
        // Biz nháº­n `strStatusList` (`BizCarSv.Service.Report.cs:673`) lá»c `zzzzClauseWhereStatusList` =
        // `SqlUtils.BuildClauseConditionList("and","ro.Status",strStatusList,"|")` â‡’ `ro.Status IN (...)`, mĂ n
        // nguá»“n dá»±ng danh sĂ¡ch nĂ y tá»« NHIá»€U checkbox cĂ¹ng lĂºc (`Util.StretchListString`, cĂ¹ng khuĂ´n #5890). Route
        // Mini trÆ°á»›c Ä‘Ă¢y KHĂ”NG CĂ“ tham sá»‘ `status` NĂ€O Cáº¢ â€” bá» sĂ³t hoĂ n toĂ n bá»™ lá»c tráº¡ng thĂ¡i. ThĂªm `status` CSV.
        app.MapGet("/api/report/service-statistic-by-group", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, string? scope, string? status) =>
        {
            var isWh = string.Equals(scope?.Trim(), "wh", StringComparison.OrdinalIgnoreCase);
            var statusList = (status ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var roQ = db.RepairOrders.Where(r => r.OrgId == t.OrgId);
            if (fromDate.HasValue) roQ = roQ.Where(r => r.CheckInDate >= fromDate.Value);
            if (toDate.HasValue) roQ = roQ.Where(r => r.CheckInDate <= toDate.Value);
            if (!string.IsNullOrWhiteSpace(dealerCode)) roQ = roQ.Where(r => r.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (statusList.Count > 0) roQ = roQ.Where(r => statusList.Contains(r.Status));
            var ros = await roQ.Take(5000).AsNoTracking().ToListAsync();
            var roIds = ros.Select(r => r.Id).ToList();
            var items = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId)).AsNoTracking().ToListAsync();
            // Ba nguyĂªn nhĂ¢n nuá»‘t dĂ²ng cá»§a nguá»“n â€” Mini Äáº¾M thay vĂ¬ bá» im láº·ng.
            var cusCodes = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).Select(c => c.CusCode).ToListAsync();
            var droppedNoCustomer = ros.Count(r => r.CusID == null || !cusCodes.Contains(r.CusID));
            var carPairs = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.CarID, c.CusID }).ToListAsync();
            var carSet = carPairs.Where(c => c.CarID != null).Select(c => c.CarID + "|" + (c.CusID ?? "")).ToHashSet();
            var droppedCarOwnerChanged = ros.Count(r => r.CarID != null && !carSet.Contains(r.CarID + "|" + (r.CusID ?? "")));
            var serCodes = await db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId).Select(x => x.SerCode).ToListAsync();
            var droppedServiceNotInCatalog = items.Count(i => !serCodes.Contains(i.SerCode));
            var groups = items.Where(i => serCodes.Contains(i.SerCode))
                .GroupBy(i => i.SerCode)
                .Select(g => new { serCode = g.Key, lines = g.Count(), amount = g.Sum(x => x.Amount) })
                .OrderByDescending(x => x.amount).ToList();
            return Results.Ok(new
            {
                scope = isWh ? "wh" : "dealer", roCount = ros.Count, itemCount = items.Count,
                groupCount = groups.Count, groups,
                droppedNoCustomer, droppedCarOwnerChanged, droppedServiceNotInCatalog,
                sourceJoinKeywordIsInnerJoin = "nguon viet JOIN Ser_Car car (tran) â€” JOIN tran CHINH LA INNER JOIN, de doc luot thanh join thuong",
                sourceDropsRoWhenCarOwnerChanged = "join theo ro.CarID = car.CarID AND ro.CusID = car.CusID => xe doi chu thi RO cu roi khoi thong ke (benh da bat o #752, nay lan thu hai o mot BAO CAO)",
                sourceDropsLinesWhenServiceDeleted = "cau tra ve inner join Ser_Mst_Service => dich vu da xoa khoi danh muc thi dong bien mat => TONG THONG KE THIEU, va thieu IM LANG vi bao cao van ra so",
                sourceLeftJoinsGroupRepair = "AM TINH: left join Ser_groupRepair => dich vu chua gan nhom VAN duoc dem â€” dung y",
                sourceWhUsesSeparateErrorClass = "ban _WH dung TError.ErrCarSv_WH.* (128 lan toan tang) trong khi ban dai ly dung TError.ErrCarSv.* => HAI khong gian ma loi cho cung mot nghiep vu, grep mot ten se bo sot nhanh kia",
                pairIsCleanOtherwise = "DIFF tron ham chi khac handle, nguon Ser_groupRepair (CommonCenter vs cuc bo), hoa/thuong tu khoa SQL va lop ma loi => LANH ve nghiep vu",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/assignmentofwork-guard-audit", () => Results.Ok(new
        {
            file = "TERP.BizCarSv/BizCarSv.AssignmentOfWork.cs",
            method = "grep ma loi ...Save_...NotExistInList -> dinh vi so dong -> so voi ranh gioi ham -> dem guard theo BA nguon (Raise / this.Check* / my*_Check*)",
            clusters = new[]
            {
                new { cluster = "ROWarrantyWork",             save = "4111-5453", del = "5454-",     errorCodeIn = "save+delete", saveGuard = "Raise=2",            ok = true  },
                new { cluster = "ROWorkArising",              save = "6024-6349", del = "6350-6495", errorCodeIn = "save+delete", saveGuard = "Raise=1",            ok = true  },
                new { cluster = "ROWorkArisingQuota",         save = "7242-7593", del = "7594-7909", errorCodeIn = "delete",      saveGuard = "Raise=1+Check=1",    ok = true  },
                new { cluster = "PartExtra",                  save = "6616-6944", del = "6971-7120", errorCodeIn = "delete",      saveGuard = "0/0/0",              ok = false },
                new { cluster = "ROComplaintDiagnosticError", save = "7910-8228", del = "8229-",     errorCodeIn = "delete",      saveGuard = "0/0/0",              ok = false },
                new { cluster = "ROWarrantyRenewal",          save = "8563-8865", del = "8866-9010", errorCodeIn = "delete",      saveGuard = "0/0/0",              ok = false },
            },
            headline = "3/6 ham Ser_MST_*_Save cua file nay KHONG co guard nao (dem du ba nguon)",
            samplingNote = "ba cum hong deu duoc doc theo HANG DOI, khong phai chon vi nghi co loi => ti le 50% khong do cach chon mau",
            nearMissWarning = "SUYT KET LUAN SAI: ba dong dau goi y tuong quan (ma loi co trong _Save tuong duong _Save co guard). ROWorkArisingQuota BAC BO: ma loi chi o _Delete nhung _Save VAN co guard day du (dung ma loi KHAC) => vi tri ma loi KHONG phai proxy cho guard, phai DEM guard",
            relatedRounds = new[] { "#782 ROWarrantyRenewal", "#784 ROComplaintDiagnosticError", "#785 ROWorkArising (ban goc)", "#786 PartExtra" },
        })).RequireAuthorization();

        app.MapGet("/api/_meta/dtime", () => Results.Ok(new
        {
            value = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.ffffff"),
            sourceIsFourthTimeSource = "#752 da liet ke 3 nguon trong CommonGetMixItem (GetTDate = tham so cau hinh, GetTDateTime = gio app dinh dang yyyy-MM-dd HH:mm:ss, GetDateTimeDB = gio CSDL); Cm_GetDTime la nguon THU TU: gio app nhung co 6 chu so phan giay",
            formatMismatchRisk = "moc tu Cm_GetDTime co .ffffff con moc tu GetTDateTime thi khong => so chuoi se sai, cat chuoi thi mat phan giay",
            twoMachinesVerified = "Common.cs lech 666 dong giua hai may nhung Cm_GetDTime md5 chuan hoa deu d3a2c2ef => giong het",
        })).RequireAuthorization();

        // ===== TĂ i khoáº£n SMS tráº£ trÆ°á»›c + sá»• giao dá»‹ch (SmsAccount â€” port 1:1 FrmSMSAccountMng, TCMotor) =====
        app.MapGet("/api/smsaccounts", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.SmsAccounts.Where(a => a.OrgId == t.OrgId).OrderBy(a => a.AccountName)
                .Select(a => new { a.AccountCode, a.AccountName, a.Balance,
                                   // #230: háº¡n má»©c tháº¥u chi + hai cá» cá»§a Acc_Account (nguá»“n Acc_Balance_Get).
                                   a.OverdraftThreshold,
                                   availableBalance = a.Balance + a.OverdraftThreshold,
                                   a.FlagActive, a.FlagSysAdmin, a.CreatedAt,   // #1309 Â§12
                                   txCount = db.SmsAccountTxs.Count(x => x.OrgId == t.OrgId && x.SmsAccountId == a.Id) }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalBalance = items.Sum(i => i.Balance), items });
        }).RequireAuthorization();


        // Táº¡o tĂ i khoáº£n SMS (sá»‘ dÆ° khá»Ÿi táº¡o tĂ¹y chá»n, ghi giao dá»‹ch náº¡p náº¿u >0).
        app.MapPost("/api/smsaccounts", async (SmsAccountDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.AccountName)) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn tĂ i khoáº£n." });
            var name = dto.AccountName.Trim();
            if (await db.SmsAccounts.AnyAsync(a => a.OrgId == t.OrgId && a.AccountName == name))
                return Results.BadRequest(new { error = $"TĂ i khoáº£n {name} Ä‘Ă£ tá»“n táº¡i." });
            var init = dto.InitBalance < 0 ? 0 : dto.InitBalance;
            var a2 = new SmsAccount
            {
                OrgId = t.OrgId, AccountName = name, Balance = init,
                // #230: AccountCode lĂ  KHOĂ tháº­t cá»§a nguá»“n; khĂ´ng truyá»n thĂ¬ láº¥y tĂªn lĂ m mĂ£ (giá»¯ tÆ°Æ¡ng thĂ­ch dá»¯ liá»‡u cÅ©).
                AccountCode = string.IsNullOrWhiteSpace(dto.AccountCode) ? name : dto.AccountCode!.Trim(),
                OverdraftThreshold = dto.OverdraftThreshold < 0 ? 0 : dto.OverdraftThreshold,
                FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!.Trim(),
                FlagSysAdmin = string.IsNullOrWhiteSpace(dto.FlagSysAdmin) ? "0" : dto.FlagSysAdmin!.Trim(),
            };
            db.SmsAccounts.Add(a2); await db.SaveChangesAsync();
            if (init > 0) db.SmsAccountTxs.Add(new SmsAccountTx { OrgId = t.OrgId, SmsAccountId = a2.Id, TRefType = "Topup", Value = init, BalanceAfter = init, Note = "Sá»‘ dÆ° khá»Ÿi táº¡o" });
            await db.SaveChangesAsync();
            return Results.Ok(new { a2.AccountCode, a2.AccountName, a2.Balance, a2.OverdraftThreshold, a2.FlagActive, a2.FlagSysAdmin });
        }).RequireAuthorization();


        // Náº¡p/trá»« sá»‘ dÆ° â€” port `myAcc_Transaction_Exec` (SMS.V10/SMS.Biz/BizSMS.Account.cs:180).
        app.MapPost("/api/smsaccounts/{name}/tx", async (string name, SmsAccountTxDto dto, AppDbContext db, ITenantContext t) =>
        {
            name = name.Trim();
            var a = await db.SmsAccounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AccountName == name);
            if (a is null) return Results.NotFound(new { name });
            // Nguá»“n cháº·n Ä‘Ăºng má»™t giĂ¡ trá»‹: `dblValue == 0` â‡’ CmApp_Acc_Transaction_Exec_InvalidValue.
            if (dto.Value <= 0) return Results.BadRequest(new { error = "GiĂ¡ trá»‹ pháº£i lá»›n hÆ¡n 0." });
            var type = dto.TRefType == "Deduct" ? "Deduct" : "Topup";

            // ===== đŸ”´ #230 Háº N Má»¨C THáº¤U CHI â€” GAP Ä‘Ă£ vĂ¡ =====
            // Nguá»“n KHĂ”NG cháº·n á»Ÿ sá»‘ dÆ° 0: nĂ³ tĂ­nh `MyCheck = Balance_sau + OverdraftThreshold` vĂ  chá»‰ bĂ¡o lá»—i
            // `CmApp_Acc_Transaction_Exec_OverOverdraft` khi `MyCheck < 0` (BizSMS.Account.cs:212 vĂ  :282).
            // â‡’ tĂ i khoáº£n cĂ³ háº¡n má»©c ná»£ váº«n Ä‘Æ°á»£c trá»« xuá»‘ng Ă‚M tá»›i ngÆ°á»¡ng. Guard cÅ© (`Value > Balance`) cháº·n nháº§m.
            // â ï¸ Nguá»“n cĂ²n kiá»ƒm CHá»ˆ khi `bCheckDebitOverdraft && dblValue < 0` â€” tá»©c chá»‰ khi TRá»ª, khĂ´ng kiá»ƒm lĂºc náº¡p.
            // â ï¸ KhĂ¡c biá»‡t Cá» Ă vá» thá»© tá»±: nguá»“n GHI TRÆ¯á»C rá»“i má»›i kiá»ƒm vĂ  dá»±a vĂ o transaction rollback
            //    (mĂ´-tĂ­p Ä‘Ă£ gĂ¢y sá»± cá»‘ RefType/TopUp). á» Ä‘Ă¢y kiá»ƒm TRÆ¯á»C khi ghi â€” an toĂ n hÆ¡n, káº¿t quáº£ nghiá»‡p vá»¥ y há»‡t.
            if (type == "Deduct" && (a.Balance - dto.Value) + a.OverdraftThreshold < 0)
                return Results.BadRequest(new
                {
                    error = $"VÆ°á»£t háº¡n má»©c tháº¥u chi (sá»‘ dÆ° {a.Balance}, háº¡n má»©c {a.OverdraftThreshold}, Ä‘Æ°á»£c trá»« tá»‘i Ä‘a {a.Balance + a.OverdraftThreshold}).",
                    balance = a.Balance, overdraftThreshold = a.OverdraftThreshold,
                });
            a.Balance += type == "Topup" ? dto.Value : -dto.Value;
            db.SmsAccountTxs.Add(new SmsAccountTx { OrgId = t.OrgId, SmsAccountId = a.Id, TRefType = type, Value = dto.Value, BalanceAfter = a.Balance, Note = dto.Note });
            await db.SaveChangesAsync();
            return Results.Ok(new { a.AccountName, type, a.Balance, a.OverdraftThreshold, availableBalance = a.Balance + a.OverdraftThreshold });
        }).RequireAuthorization();


        app.MapGet("/api/smsaccounts/{name}/transactions", async (string name, AppDbContext db, ITenantContext t) =>
        {
            name = name.Trim();
            var a = await db.SmsAccounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AccountName == name);
            if (a is null) return Results.NotFound(new { name });
            var txs = await db.SmsAccountTxs.Where(x => x.OrgId == t.OrgId && x.SmsAccountId == a.Id).OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.TRefType, x.Value, x.BalanceAfter, x.Note, createdDTime = x.CreatedDTime.ToString("yyyy-MM-dd HH:mm") }).ToListAsync();
            return Results.Ok(new { a.AccountName, a.Balance, count = txs.Count, transactions = txs });
        }).RequireAuthorization();


        // ===== Chiáº¿n dá»‹ch marketing dá»‹ch vá»¥ (ServiceCampaign â€” port 1:1 FrmSer_CampaignMarketing, TCMotor) =====
        // Header (tĂªn/mĂ´ táº£/Ä‘iá»u kiá»‡n Ä‘áº¡i lĂ½) + phá»¥ tĂ¹ng giáº£m giĂ¡ (%). Workflow: Draft -> Active -> Closed.
        app.MapGet("/api/servicecampaigns", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.ServiceCampaigns.Where(c => c.OrgId == t.OrgId).OrderByDescending(c => c.Id)
                .Select(c => new { c.Id, c.CamNo, c.CamName, c.CamDesc, c.ConditionDealer, startDate = c.StartDate, endDate = c.EndDate, c.Status, c.CreatedAt,   // #1254 Â§12
                    partCount = db.ServiceCampaignParts.Count(p => p.OrgId == t.OrgId && p.ServiceCampaignId == c.Id) }).ToListAsync();
            return Results.Ok(new { items });
        }).RequireAuthorization();


        app.MapPost("/api/servicecampaigns", async (ServiceCampaignDto dto, AppDbContext db, ITenantContext t) =>
        {
            var no = (dto.CamNo ?? "").Trim();
            if (no == "") return Results.BadRequest(new { error = "Thiáº¿u sá»‘ chiáº¿n dá»‹ch (CamNo)." });
            if (await db.ServiceCampaigns.AnyAsync(c => c.OrgId == t.OrgId && c.CamNo == no))
                return Results.BadRequest(new { error = "Sá»‘ chiáº¿n dá»‹ch Ä‘Ă£ tá»“n táº¡i: " + no });
            var parts = (dto.Parts ?? new List<ServiceCampaignPartDto>());
            // Guard: mĂ£ PT trĂ¹ng trong 1 chiáº¿n dá»‹ch + % há»£p lá»‡ (0..100).
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in parts)
            {
                var pc = (p.PartCode ?? "").Trim();
                if (pc == "") return Results.BadRequest(new { error = "CĂ³ dĂ²ng phá»¥ tĂ¹ng thiáº¿u mĂ£." });
                if (!seen.Add(pc)) return Results.BadRequest(new { error = "MĂ£ phá»¥ tĂ¹ng trĂ¹ng trong chiáº¿n dá»‹ch: " + pc });
                if (p.PercentDiscount < 0 || p.PercentDiscount > 100) return Results.BadRequest(new { error = "% giáº£m khĂ´ng há»£p lá»‡ cho " + pc });
            }
            var c2 = new ServiceCampaign { OrgId = t.OrgId, CamNo = no, CamName = dto.CamName, CamDesc = dto.CamDesc,
                ConditionDealer = dto.ConditionDealer, StartDate = dto.StartDate, EndDate = dto.EndDate, Status = "Draft" };
            db.ServiceCampaigns.Add(c2); await db.SaveChangesAsync();
            foreach (var p in parts)
                db.ServiceCampaignParts.Add(new ServiceCampaignPart { OrgId = t.OrgId, ServiceCampaignId = c2.Id,
                    PartCode = (p.PartCode ?? "").Trim(), PartName = p.PartName, PercentDiscount = p.PercentDiscount });
            await db.SaveChangesAsync();
            return Results.Ok(new { c2.Id, c2.CamNo, c2.Status, partCount = parts.Count });
        }).RequireAuthorization();


        app.MapGet("/api/servicecampaigns/{id}/parts", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceCampaigns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });
            var parts = await db.ServiceCampaignParts.Where(p => p.OrgId == t.OrgId && p.ServiceCampaignId == id)
                .OrderBy(p => p.PartCode).Select(p => new { p.PartCode, p.PartName, p.PercentDiscount }).ToListAsync();
            return Results.Ok(new { c.CamNo, c.CamName, c.Status, parts });
        }).RequireAuthorization();


        app.MapPost("/api/servicecampaigns/{id}/status", async (long id, ServiceCampaignStatusDto dto, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceCampaigns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });
            var s = (dto.Status ?? "").Trim();
            if (s != "Draft" && s != "Active" && s != "Closed") return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i khĂ´ng há»£p lá»‡." });
            if (s == "Active" && !await db.ServiceCampaignParts.AnyAsync(p => p.OrgId == t.OrgId && p.ServiceCampaignId == id))
                return Results.BadRequest(new { error = "Chiáº¿n dá»‹ch chÆ°a cĂ³ phá»¥ tĂ¹ng, khĂ´ng thá»ƒ kĂ­ch hoáº¡t." });
            c.Status = s; await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.Status });
        }).RequireAuthorization();


        // ===== đŸ”´ LUáº¬T TĂNH TIá»€N TIN NHáº®N â€” port tá»« há»‡ SMS.V10 (chá»‰ cĂ³ trĂªn mĂ¡y 150), SMS.Utils/Utils.cs =====
        // Port cÅ© chá»‰ Ä‘áº¿m "sá»‘ tin" = sá»‘ Ä‘iá»‡n thoáº¡i. Nguá»“n tĂ­nh tiá»n theo Sá» PHáº¦N tin: ná»™i dung dĂ i bá»‹ chia
        // thĂ nh nhiá»u pháº§n vĂ  TĂNH TIá»€N Tá»ªNG PHáº¦N; tin CĂ“ Dáº¤U (Unicode) chá»‰ Ä‘Æ°á»£c 70 kĂ½ tá»±/pháº§n thay vĂ¬ 160.
        app.MapGet("/api/smssends/costinfo", () => Results.Ok(new
        {
            ansi = new { maxPartFull = SmsCost.AnsiMaxPartFull, maxPartSplit = SmsCost.AnsiMaxPartSplit, maxLength = SmsCost.AnsiMax },
            unicodeText = new { maxPartFull = SmsCost.UnicodeMaxPartFull, maxPartSplit = SmsCost.UnicodeMaxPartSplit, maxLength = SmsCost.UnicodeMax },
            maxPart = SmsCost.MaxPart,
            tryCountMax = SmsCost.TryCountMax,
            batchTypes = new[] { new { code = "CSKH", name = "ChÄƒm sĂ³c khĂ¡ch hĂ ng" }, new { code = "QC", name = "Quáº£ng cĂ¡o" } },
            costTypes = new[] { new { code = "NM", name = "ThÆ°á»ng" }, new { code = "BN", name = "Brandname" } },
            telCos = new[] { "VIETTEL", "MOBIFONE", "VINAPHONE", "VIETNAMOBILE" },
            projectCodes = new[] { "DMS", "IDEALER", "LOYALTY" },
            note = "Tin QC chá»‰ Ă¡p báº­c thang 122/268/421/574 cho VIETNAMOBILE â€” báº£n biz LIVE Ä‘Ă£ bá» 3 máº¡ng cĂ²n láº¡i.",
        })).RequireAuthorization();


        // Æ¯á»›c tĂ­nh tiá»n TRÆ¯á»C khi gá»­i (khĂ´ng ghi gĂ¬).
        app.MapPost("/api/smssends/estimate", (SmsEstimateDto dto) =>
        {
            var content = dto.Content?.Trim() ?? "";
            if (content.Length == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ ná»™i dung SMS." });
            var isAnsi = dto.FlagANSI ?? SmsCost.DetectAnsi(content);
            var pieces = SmsCost.Split(content, isAnsi);
            var perPiece = pieces.Select(x => SmsCost.Parts(x.Length, isAnsi, dto.BatchType, dto.TelCo)).ToList();
            var parts = perPiece.Sum();
            var recipients = Math.Max(1, dto.RecipientCount ?? 1);
            return Results.Ok(new
            {
                contentLength = content.Length, isAnsi, messages = pieces.Count, partsPerRecipient = parts,
                partsPerMessage = perPiece, recipients,
                unitPrice = dto.UnitPrice, totalParts = parts * recipients, totalCost = dto.UnitPrice * parts * recipients,
            });
        }).RequireAuthorization();


        app.MapGet("/api/smssends", async (AppDbContext db, ITenantContext t, string? mobile, string? status, string? batch) =>
        {
            var q = db.SmsSends.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(mobile)) q = q.Where(x => x.CustomerPhoneNo.Contains(mobile!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.SendStatus == status);
            if (!string.IsNullOrWhiteSpace(batch)) q = q.Where(x => x.BatchId == batch);
            var items = await q.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.BatchId, x.CustomerPhoneNo, x.SmsType, x.Contents, x.SendStatus, x.InvalidMobile,
                    // #357 cáº·p ngá»¯ cáº£nh A10..A16 (tĂªn nguá»“n)
                    x.SendId, x.SupplierPhoneNo, x.BranchName, x.FlagReply,
                    x.A10Name, x.A10Value, x.A11Name, x.A11Value, x.A12Name, x.A12Value, x.A13Name, x.A13Value,
                    x.A14Name, x.A14Value, x.A15Name, x.A15Value, x.A16Name, x.A16Value,
                    x.FlagANSI, x.TelCo, x.BatchType, x.CostType, x.ProjectCode, x.UnitPrice, x.MsgParts, x.Cost, x.TryCount,
                       
                    // merge: SmsSend (master) khĂ´ng cĂ³ CusID â€” #1435 bá»
                    sendDate = x.SendDate.ToString("yyyy-MM-dd HH:mm") }).ToListAsync();
            return Results.Ok(new { count = items.Count, sent = items.Count(i => i.SendStatus == "F"), invalid = items.Count(i => i.InvalidMobile),
                totalParts = items.Sum(i => i.MsgParts), totalCost = items.Sum(i => i.Cost), items });
        }).RequireAuthorization();


        // Gá»­i SMS: ná»™i dung = smsType (máº«u) hoáº·c content trá»±c tiáº¿p; SÄT = danh sĂ¡ch mobiles vĂ /hoáº·c toAllCustomers.
        app.MapPost("/api/smssends", async (SmsSendDto dto, AppDbContext db, ITenantContext t) =>
        {
            var content = dto.Content?.Trim() ?? "";
            string? smsType = null;
            if (!string.IsNullOrWhiteSpace(dto.SmsType))
            {
                smsType = dto.SmsType.Trim().ToUpperInvariant();
                // #299: máº«u lĂ  cá»§a Tá»ªNG Ä‘áº¡i lĂ½ â‡’ Æ°u tiĂªn máº«u cá»§a Ä‘áº¡i lĂ½ gá»­i, khĂ´ng cĂ³ thĂ¬ láº¥y máº«u khĂ´ng gĂ¡n Ä‘áº¡i lĂ½.
                var dealerSend = dto.DealerCode?.Trim().ToUpperInvariant();
                var tpl = await db.SmsTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SmsType == smsType
                              && x.FlagActive == "1" && x.DealerCode == dealerSend)
                          ?? await db.SmsTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SmsType == smsType
                              && x.FlagActive == "1" && x.DealerCode == null);
                if (tpl is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y máº«u SMS Ä‘ang báº­t cho loáº¡i {smsType}." });
                content = tpl.SmsBody;
            }
            if (string.IsNullOrWhiteSpace(content)) return Results.BadRequest(new { error = "ChÆ°a cĂ³ ná»™i dung SMS (chá»n máº«u hoáº·c nháº­p ná»™i dung)." });
            var mobiles = new List<string>(dto.Mobiles ?? new());
            if (dto.ToAllCustomers == true)
            {
                var custMobiles = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && c.Mobile != null && c.Mobile != "").Select(c => c.Mobile!).ToListAsync();
                mobiles.AddRange(custMobiles);
            }
            if (mobiles.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ sá»‘ Ä‘iá»‡n thoáº¡i nháº­n." });
            // đŸ”´ Luáº­t tiá»n cá»§a nguá»“n: ná»™i dung dĂ i bá»‹ CHIA thĂ nh nhiá»u tin (tá»‘i Ä‘a 6 pháº§n/tin),
            // vĂ  má»—i tin tĂ­nh tiá»n theo Sá» PHáº¦N chá»© khĂ´ng pháº£i 1 tin = 1 tiá»n.
            var batchType = string.IsNullOrWhiteSpace(dto.BatchType) ? "CSKH" : dto.BatchType!.Trim().ToUpperInvariant();
            if (batchType != "CSKH" && batchType != "QC")
                return Results.BadRequest(new { error = "Loáº¡i lĂ´ khĂ´ng há»£p lá»‡ (chá»‰ CSKH hoáº·c QC)." });
            var costType = string.IsNullOrWhiteSpace(dto.CostType) ? "NM" : dto.CostType!.Trim().ToUpperInvariant();
            if (costType != "NM" && costType != "BN")
                return Results.BadRequest(new { error = "Loáº¡i chi phĂ­ khĂ´ng há»£p lá»‡ (chá»‰ NM hoáº·c BN)." });
            var telCo = string.IsNullOrWhiteSpace(dto.TelCo) ? null : dto.TelCo!.Trim().ToUpperInvariant();
            if (telCo != null && telCo != "VIETTEL" && telCo != "MOBIFONE" && telCo != "VINAPHONE" && telCo != "VIETNAMOBILE")
                return Results.BadRequest(new { error = "NhĂ  máº¡ng khĂ´ng há»£p lá»‡." });
            if (dto.UnitPrice < 0) return Results.BadRequest(new { error = "ÄÆ¡n giĂ¡ khĂ´ng Ä‘Æ°á»£c Ă¢m." });
            var isAnsi = dto.FlagANSI ?? SmsCost.DetectAnsi(content);
            var no = "SMS" + DateTime.Now.ToString("yyMMddHHmmss");

            // đŸ”´ #229 Ngá»¯ cáº£nh ngÆ°á»i nháº­n: nguá»“n lÆ°u 7 cáº·p (A10..A16) vĂ  thay biáº¿n ná»™i dung THEO Tá»ªNG NGÆ¯á»œI
            //    (`SmsUtil.RefineContentSmsSend(content, CusName, PlateNo)` â€” SmsOutService.cs:146).
            //    â‡’ tra khĂ¡ch theo sá»‘ ÄT má»™t láº§n, rá»“i láº¥y xe Ä‘áº§u tiĂªn cá»§a khĂ¡ch Ä‘á»ƒ cĂ³ biá»ƒn sá»‘.
            var ctxRows = await (from c in db.ServiceCustomers.Where(x => x.OrgId == t.OrgId && x.Mobile != null && x.Mobile != "")
                                 join car in db.ServiceCars.Where(x => x.OrgId == t.OrgId) on c.CusCode equals car.CusID into gj
                                 from car in gj.DefaultIfEmpty()
                                 select new { c.Mobile, c.CusCode, c.CusName, c.Address,
                                              carId = car != null ? car.CarID : null,   // #357 A13Value = TblSerCar.CarID (SmsOutService.cs:169), khĂ´ng pháº£i FrameNo
                                              plateNo = car != null ? car.PlateNo : null,
                                              tradeMark = car != null ? car.TradeMark : null,
                                              modelCode = car != null ? car.ModelCode : null }).ToListAsync();
            var ctx = new Dictionary<string, SmsCtx>();
            foreach (var r in ctxRows)
            {
                var key = StdPhoneVn(r.Mobile);
                if (key is not null && !ctx.ContainsKey(key))
                    ctx[key] = new SmsCtx(r.CusCode, r.CusName, r.Address, r.carId, r.plateNo, r.tradeMark, r.modelCode);
            }

            // đŸ”´ #229 Äáº¦U LĂ”: nguá»“n LUĂ”N táº¡o 1 dĂ²ng `Sms_Batch` cĂ¹ng lĂºc vá»›i cĂ¡c dĂ²ng gá»­i (RefineSave).
            //    `EffectStatus` = "P"; `Remark` bá»‹ SMS_Batch_Send ghi Ä‘Ă¨ báº±ng háº±ng "BrandName" (SmsOutService.cs:99).
            //    `ContentsTemplate` ghĂ©p báº±ng "|": <loáº¡i ngÆ°á»i gá»­i>[|<loáº¡i bĂ¡o giĂ¡>|<ná»™i dung>].
            var senderKind = string.IsNullOrWhiteSpace(dto.SenderKind) ? "BrandName" : dto.SenderKind!.Trim();
            var batch = new SmsBatch
            {
                OrgId = t.OrgId, BatchId = no, AccountCode = dto.AccountCode, BatchType = batchType,
                ContentsTemplate = string.IsNullOrWhiteSpace(dto.SmsType) ? senderKind : $"{senderKind}|{smsType}|{content}",
                EffectDTime = dto.EffectDTime ?? DateTime.Now,   // má»‘c chá»n giĂ¡ hiá»‡u lá»±c (#228), KHĂ”NG pháº£i ngĂ y gá»­i
                EffectStatus = "P",
                Remark = "BrandName",
                CreatedBy = dto.CreatedBy,
            };
            db.SmsBatches.Add(batch);

            int queued = 0, invalid = 0, seqSend = 0;
            var invalids = new List<string>();
            var seen = new HashSet<string>();
            var msgPerRecipient = new List<int>();
            foreach (var m in mobiles)
            {
                var std = StdPhoneVn(m);
                if (std is null)
                {
                    // Sá»‘ sai Ä‘á»‹nh dáº¡ng: nguá»“n coi lĂ  lĂ´ lá»—i (Reject), kĂ¨m cá» riĂªng Ä‘á»ƒ biáº¿t lá»—i do Sá» chá»© khĂ´ng do gá»­i.
                    invalid++; invalids.Add(m);
                    db.SmsSends.Add(new SmsSend { OrgId = t.OrgId, BatchId = no, CustomerPhoneNo = m ?? "", SmsType = smsType, Contents = content, SendStatus = "R", InvalidMobile = true,
                        FlagANSI = isAnsi, TelCo = telCo, BatchType = batchType, CostType = costType, ProjectCode = dto.ProjectCode });
                    continue;
                }
                if (!seen.Add(std)) continue; // bá» trĂ¹ng sá»‘ trong lĂ´

                ctx.TryGetValue(std, out var who);
                // đŸ”´ THAY BIáº¾N TRÆ¯á»C, CHIA PHáº¦N SAU: thay {@FullName}/{@PlateNo} lĂ m Äá»”I Äá»˜ DĂ€I ná»™i dung,
                //    mĂ  Ä‘á»™ dĂ i má»›i lĂ  thá»© quyáº¿t Ä‘á»‹nh sá»‘ pháº§n tin â‡’ quyáº¿t Ä‘á»‹nh TIá»€N. Port cÅ© chia pháº§n trĂªn
                //    ná»™i dung MáºªU (cĂ²n nguyĂªn biáº¿n) nĂªn tĂ­nh sai tiá»n khi tĂªn/biá»ƒn sá»‘ dĂ i.
                var body = RefineSmsContent(content, who?.CusName, who?.PlateNo);
                var pieces = SmsCost.Split(body, isAnsi);
                msgPerRecipient.Add(pieces.Count);

                // â ï¸ Nguá»“n táº¡o lĂ´ á»Ÿ tráº¡ng thĂ¡i "P" (chá» gá»­i) rá»“i má»›i gá»­i báº¥t Ä‘á»“ng bá»™ â€” KHĂ”NG Ä‘Ă¡nh dáº¥u Ä‘Ă£ gá»­i ngay.
                foreach (var piece in pieces)
                {
                    var parts = SmsCost.Parts(piece.Length, isAnsi, batchType, telCo);
                    db.SmsSends.Add(new SmsSend
                    {
                        OrgId = t.OrgId, BatchId = no, CustomerPhoneNo = std, SmsType = smsType, Contents = piece, SendStatus = "P",
                        FlagANSI = isAnsi, TelCo = telCo, BatchType = batchType, CostType = costType,
                        ProjectCode = dto.ProjectCode, UnitPrice = dto.UnitPrice,
                        MsgParts = parts, Cost = dto.UnitPrice * parts,
                        // SendId tuáº§n tá»± trong lĂ´ â€” nguá»“n dĂ¹ng CUtils.TidNext(batchId, ref seq).
                        SendId = $"{no}-{++seqSend:D5}",
                        SupplierPhoneNo = dto.SupplierPhoneNo,
                        // Gá»­i báº±ng Ä‘áº§u sá»‘ â‡’ nguá»“n ghi chuá»—i Rá»–NG (khĂ´ng pháº£i null) cho BranchName.
                        BranchName = senderKind == "BrandName" ? dto.BrandName : "",
                        FlagReply = "0",
                        // #357 tĂªn cá»™t nguá»“n: AxxName = háº±ng tĂªn trÆ°á»ng, AxxValue = giĂ¡ trá»‹ (SmsOutService.cs:160-177).
                        A10Name = "CUSID", A10Value = who?.CusCode,
                        A11Name = "CUSNAME", A11Value = who?.CusName,
                        A12Name = "ADDRESS", A12Value = who?.Address,
                        A13Name = "CARID", A13Value = who?.CarId,
                        A14Name = "PLATENO", A14Value = who?.PlateNo,
                        // A15 cá»§a nguá»“n ghĂ©p "TradeMarkCode|ModelName"; chá»‰ ghi khi cĂ³ Ă­t nháº¥t má»™t váº¿.
                        A15Name = "TRADEMODEL",
                        A15Value = who is null || (who.TradeMark is null && who.ModelCode is null)
                                         ? null : $"{who.TradeMark}|{who.ModelCode}",
                        A16Name = "SENDTYPE", A16Value = smsType,
                    });
                    queued++;
                }
            }
            // Tiá»n Æ°á»›c tĂ­nh cá»§a lĂ´ = tá»•ng tiá»n cĂ¡c dĂ²ng chá» gá»­i (nguá»“n: Sum(UnitPrice * MyPartCount)).
            await db.SaveChangesAsync();
            var totalParts = await db.SmsSends.Where(x => x.OrgId == t.OrgId && x.BatchId == no && !x.InvalidMobile).SumAsync(x => x.MsgParts);
            batch.CostInit = dto.UnitPrice * totalParts;
            await db.SaveChangesAsync();
            return Results.Ok(new { batchId = no, queued, invalid, invalids, contentLength = content.Length,
                isAnsi, messagesPerRecipient = msgPerRecipient.Count == 0 ? 0 : msgPerRecipient.Max(),
                totalParts, totalCost = batch.CostInit,
                batch = new { batch.BatchId, batch.BatchType, batch.ContentsTemplate, batch.EffectDTime, batch.EffectStatus, batch.CostInit } });
        }).RequireAuthorization();


        app.MapGet("/api/smssends/statuses", () => Results.Ok(new
        {
            statuses = smsStageNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            legacyMap = smsLegacyStatusMap.Select(kv => new { legacy = kv.Key, code = kv.Value }),
            note = "Nguá»“n táº¡o lĂ´ á»Ÿ P (chá» gá»­i) rá»“i gá»­i báº¥t Ä‘á»“ng bá»™; káº¿t thĂºc F (xong) hoáº·c R (lá»—i)."
        })).RequireAuthorization();


        // Danh sĂ¡ch Äáº¦U LĂ” (Sms_Batch) â€” kĂ¨m tiá»n thá»±c táº¿ tĂ­nh láº¡i tá»« cĂ¡c dĂ²ng Ä‘Ă£ gá»­i xong.
        app.MapGet("/api/smsbatches", async (AppDbContext db, ITenantContext t, string? effectStatus, string? batchType) =>
        {
            var qy = db.SmsBatches.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(effectStatus)) qy = qy.Where(x => x.EffectStatus == effectStatus!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(batchType)) qy = qy.Where(x => x.BatchType == batchType!.Trim().ToUpperInvariant());

            var items = await qy.OrderByDescending(x => x.CreatedDTime).Take(500)
                .Select(x => new { x.BatchId, x.AccountCode, x.BatchType, x.ContentsTemplate, x.EffectDTime,
                                   x.EffectStatus, x.Remark, x.CostInit, x.CostActual, x.CreatedDTime, x.CreatedBy,
                                   x.CancelDTime, x.CancelBy,
                                   // MYCOUNT_* cá»§a nguá»“n lĂ  cá»™t TĂNH, khĂ´ng lÆ°u â€” Ä‘áº¿m táº¡i chá»—.
                                   countPending = db.SmsSends.Count(s => s.OrgId == t.OrgId && s.BatchId == x.BatchId && s.SendStatus == "P"),
                                   countProgress = db.SmsSends.Count(s => s.OrgId == t.OrgId && s.BatchId == x.BatchId && s.SendStatus == "G"),
                                   countFinish = db.SmsSends.Count(s => s.OrgId == t.OrgId && s.BatchId == x.BatchId && s.SendStatus == "F"),
                                   countReject = db.SmsSends.Count(s => s.OrgId == t.OrgId && s.BatchId == x.BatchId && s.SendStatus == "R") })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Cáº­p nháº­t káº¿t quáº£ gá»­i cá»§a cáº£ lĂ´ (bá»™ gá»­i SMS gá»i láº¡i sau khi xá»­ lĂ½ xong).
        app.MapPost("/api/smssends/{batchNo}/status", async (
            string batchNo, SmsBatchStatusDto dto, AppDbContext db, ITenantContext t) =>
        {
            batchNo = batchNo.Trim().ToUpperInvariant();
            var target = (dto.ToStatus ?? "").Trim().ToUpperInvariant();
            if (!smsStageNames.ContainsKey(target))
                return Results.BadRequest(new { error = $"Tráº¡ng thĂ¡i há»£p lá»‡: {string.Join(", ", smsStageNames.Keys)}" });

            var rows = await db.SmsSends.Where(x => x.OrgId == t.OrgId && x.BatchId == batchNo).ToListAsync();
            if (rows.Count == 0) return Results.NotFound(new { batchNo });

            var updated = 0;
            var exceededTry = 0;   // #353: sá»‘ dĂ²ng bá»‹ bá» qua vĂ¬ vÆ°á»£t háº¡n má»©c thá»­ láº¡i
            foreach (var row in rows)
            {
                var current = smsLegacyStatusMap.TryGetValue(row.SendStatus, out var mapped) ? mapped : row.SendStatus;
                // Sá»‘ sai Ä‘á»‹nh dáº¡ng Ä‘Ă£ chá»‘t lá»—i tá»« Ä‘áº§u â€” khĂ´ng Ä‘á»•i theo káº¿t quáº£ gá»­i cá»§a lĂ´.
                if (row.InvalidMobile) continue;
                // ÄĂ£ káº¿t thĂºc (F/C) thĂ¬ khĂ´ng Ä‘á»•i ná»¯a.
                if (current is "F" or "C") continue;

                // ===== đŸ”´ #353 Bá»˜ Äáº¾M Sá» Láº¦N THá»¬ Gá»¬I â€” khai mĂ  chÆ°a ná»‘i =====
                // Nguá»“n `BizSMS.SMSBackground.cs` (há»‡ `SMS.V10`, **CHá»ˆ cĂ³ trĂªn mĂ¡y 150** â€” Ä‘Ăºng cáº£nh bĂ¡o 3B):
                //   chá»n tin Ä‘á»ƒ gá»­i:  `and (t.TryCount <= @nTryCountMax)`  (`:450`, `:470`, `:538`)
                //   má»—i láº§n thá»­:      `, (t.TryCount + 1) TryCount`        (`:829`, `:1019`, `:1337`, `:1528`)
                // â ï¸ á» nguá»“n bá»™ Ä‘áº¿m náº±m trĂªn báº£ng **`Tmp_SupplierSmsStatus`** (tráº¡ng thĂ¡i phĂ­a NHĂ€ CUNG Cáº¤P),
                //   KHĂ”NG pháº£i `Sms_Send`. MiniHTC gá»™p hai báº£ng lĂ m má»™t â‡’ cá»™t `TryCount` náº±m trĂªn `SmsSend`.
                //   Gá»™p thĂ¬ Ä‘Æ°á»£c, nhÆ°ng bá»™ Ä‘áº¿m **chÆ°a bao giá» Ä‘Æ°á»£c tÄƒng** vĂ  `TryCountMax` (Ä‘Ă£ lá»™ ra á»Ÿ
                //   `/api/smssends/costinfo`) **chÆ°a bao giá» Ä‘Æ°á»£c dĂ¹ng lĂ m cháº·n** â‡’ tin lá»—i cĂ³ thá»ƒ thá»­ láº¡i vĂ´ háº¡n
                //   mĂ  sá»• váº«n ghi 0 láº§n. CĂ¹ng loáº¡i "cÆ¡ cháº¿ khai mĂ  khĂ´ng ná»‘i" vá»›i váº¿ Ä‘Ă³ng HCC á»Ÿ #351.
                //
                // đŸ”´ Chá»‰ Ä‘áº¿m láº§n thá»­ THáº¬T Sá»° Gá»¬I: chuyá»ƒn sang `G` (Ä‘ang gá»­i) hoáº·c `F` (xong) lĂ  má»™t lÆ°á»£t thá»­;
                //   `C` (huá»·) / `R` (tá»« chá»‘i) lĂ  quyáº¿t Ä‘á»‹nh hĂ nh chĂ­nh, khĂ´ng pháº£i má»™t láº§n gá»­i.
                if (target is "G" or "F")
                {
                    if (row.TryCount > SmsCost.TryCountMax)
                    {
                        exceededTry++;
                        continue;   // vÆ°á»£t háº¡n má»©c thá»­ â‡’ bá»™ gá»­i cá»§a nguá»“n KHĂ”NG chá»n ná»¯a
                    }
                    row.TryCount += 1;
                }

                row.SendStatus = target; updated++;

                // đŸ”´ #231 CHá»T TIá»€N THá»°C khi lĂ´ gá»­i xong: nguá»“n Ä‘áº·t `ss.CostActual = t.UnitPrice * t.MyPartCount`
                //    (BizSMS.SMS.cs:262) â€” trÆ°á»›c Ä‘Ă³ `CostActual` váº«n lĂ  0, chá»‰ cĂ³ `CostInit` (á»Ÿ Ä‘Ă¢y lĂ  `Cost`).
                //    LĂ´ bá»‹ tá»« chá»‘i/huá»· thĂ¬ KHĂ”NG chá»‘t tiá»n.
                if (target == "F") row.CostActual = row.UnitPrice * row.MsgParts;
                else if (target is "C" or "R") row.CostActual = 0m;
            }

            // Äáº§u lĂ´: EffectStatus Ä‘i theo káº¿t quáº£, vĂ  CostActual cá»§a lĂ´ = tá»•ng tiá»n thá»±c cĂ¡c dĂ²ng.
            var hdr = await db.SmsBatches.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BatchId == batchNo);
            if (hdr is not null)
            {
                hdr.EffectStatus = target;
                hdr.CostActual = rows.Sum(x => x.CostActual);
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { batchNo, status = target, statusName = smsStageNames[target], updated, total = rows.Count,
                                    costActual = hdr?.CostActual,
                                    // #353: so dong bi bo qua vi vuot han muc thu lai (TryCountMax).
                                    exceededTry,
                                    tryCountMax = SmsCost.TryCountMax });
        }).RequireAuthorization();


        // ===== đŸ”´ #231 HUá»¶ LĂ” TIN NHáº®N â€” `Sms_Batch_Cancel` (SMS.V10/SMS.Biz/BizSMS.SMS.cs:1464 â†’
        //        `mySms_Batch_Cancel_Exec` :101). MĂ n gá»‘c: `Views/SMS/FrmSMSMng.cs:388` `btnCancelSMS_Click`
        //        â†’ `SmsOutService.SMS_Batch_Cancel(batchId, userCode)` (SmsOutService.cs:45).
        // BÆ¯á»C 3B: há»‡ `SMS.V10` CHá»ˆ cĂ³ trĂªn mĂ¡y 150; `BizSMS.SMS.cs` md5 `1d5bc4b2` (2717 dĂ²ng).
        //
        // NÄ‚M luáº­t cá»§a nguá»“n, port Ä‘á»§:
        //  1. đŸ”´ GUARD TRáº NG THĂI: `mySms_Batch_Check(..., strEffectStatusListToCheck = TConst.Stage.Pending)`
        //     â‡’ **chá»‰ huá»· Ä‘Æ°á»£c lĂ´ Ä‘ang "P" (chá» gá»­i)**. LĂ´ Ä‘ang gá»­i/Ä‘Ă£ xong/Ä‘Ă£ huá»· Ä‘á»u bá»‹ cháº·n.
        //  2. đŸ”´ GUARD QUYá»€N: khĂ´ng pháº£i SysAdmin thĂ¬ `AccountCode` cá»§a LĂ” pháº£i trĂ¹ng tĂ i khoáº£n gá»i,
        //     khĂ¡c â‡’ `Sms_Batch_Cancel_AccessDeny`.
        //  3. Äáº§u lĂ´: `EffectStatus = 'C'` + `CancelDTime` + `CancelBy`.
        //  4. đŸ”´ TIá»€N HOĂ€N = `Sum(ss.CostActual)` â€” tiá»n **THá»°C Ä‘Ă£ trá»«**, KHĂ”NG pháº£i `CostInit`; sau Ä‘Ă³ cĂ¡c dĂ²ng gá»­i
        //     bá»‹ Ä‘áº·t `SendStatus = 'C'` vĂ  `CostActual = 0.0`. LĂ´ cĂ²n á»Ÿ "P" thĂ¬ thÆ°á»ng CostActual = 0 â‡’ hoĂ n 0.
        //  5. đŸ”´ Chá»‰ ghi giao dá»‹ch hoĂ n khi `dblCostRefund > 0`, vĂ  gá»i `myAcc_Transaction_Exec` vá»›i
        //     `bCheckDebitOverdraft = false` (náº¡p tiá»n thĂ¬ KHĂ”NG kiá»ƒm tháº¥u chi â€” xem #230),
        //     `TRefType = TConst.TransactionRefType.SmsCancel`, `TRefCode = BatchId`, `Remark = "BatchId={id}"`.
        app.MapPost("/api/smsbatches/{batchId}/cancel", async (
            string batchId, SmsBatchCancelDto dto, AppDbContext db, ITenantContext t) =>
        {
            batchId = batchId.Trim();
            var hdr = await db.SmsBatches.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BatchId == batchId);
            if (hdr is null) return Results.NotFound(new { batchId });

            // (1) chá»‰ huá»· Ä‘Æ°á»£c lĂ´ Ä‘ang chá» gá»­i
            if (hdr.EffectStatus != "P")
                return Results.BadRequest(new { error = $"Chá»‰ huá»· Ä‘Æ°á»£c lĂ´ Ä‘ang chá» gá»­i (lĂ´ nĂ y Ä‘ang \"{hdr.EffectStatus}\").",
                                                effectStatus = hdr.EffectStatus });

            // (2) hĂ ng rĂ o quyá»n theo tĂ i khoáº£n sá»Ÿ há»¯u lĂ´
            var caller = dto.AccountCode?.Trim();
            if (!string.IsNullOrWhiteSpace(caller))
            {
                var acc = await db.SmsAccounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AccountCode == caller);
                var isSa = acc != null && acc.FlagSysAdmin == "1";
                if (!isSa && !string.Equals(hdr.AccountCode, caller, StringComparison.OrdinalIgnoreCase))
                    return Results.Json(new { error = "KhĂ´ng cĂ³ quyá»n huá»· lĂ´ cá»§a tĂ i khoáº£n khĂ¡c.",
                                              accountCodeOwner = hdr.AccountCode }, statusCode: 403);
            }

            var sends = await db.SmsSends.Where(x => x.OrgId == t.OrgId && x.BatchId == batchId).ToListAsync();

            // (4) tiá»n hoĂ n láº¥y tá»« CostActual (tiá»n THá»°C), tĂ­nh TRÆ¯á»C khi Ä‘Æ°a vá» 0
            var refund = sends.Sum(x => x.CostActual);
            foreach (var s in sends) { s.SendStatus = "C"; s.CostActual = 0m; }

            // (3) Ä‘áº§u lĂ´
            hdr.EffectStatus = "C";
            hdr.CancelDTime = DateTime.Now;
            hdr.CancelBy = dto.PerformBy;
            hdr.CostActual = 0m;

            // (5) hoĂ n tiá»n â€” chá»‰ khi > 0, vĂ  KHĂ”NG kiá»ƒm tháº¥u chi vĂ¬ Ä‘Ă¢y lĂ  chiá»u Náº P
            decimal? balanceAfter = null;
            if (refund > 0 && !string.IsNullOrWhiteSpace(hdr.AccountCode))
            {
                var owner = await db.SmsAccounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AccountCode == hdr.AccountCode);
                if (owner is not null)
                {
                    owner.Balance += refund;
                    balanceAfter = owner.Balance;
                    db.SmsAccountTxs.Add(new SmsAccountTx
                    {
                        OrgId = t.OrgId, SmsAccountId = owner.Id,
                        TRefType = "SmsCancel",          // TConst.TransactionRefType.SmsCancel
                        Value = refund, BalanceAfter = owner.Balance,
                        Note = $"BatchId={batchId}",     // Ä‘Ăºng Remark cá»§a nguá»“n
                    });
                }
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                batchId, effectStatus = hdr.EffectStatus, cancelDTime = hdr.CancelDTime, cancelBy = hdr.CancelBy,
                cancelledSends = sends.Count, refund, balanceAfter,
                note = "Tiá»n hoĂ n láº¥y tá»« CostActual cá»§a cĂ¡c dĂ²ng gá»­i; lĂ´ cĂ²n á»Ÿ \"P\" thĂ¬ CostActual thÆ°á»ng = 0.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/emailsends", async (AppDbContext db, ITenantContext t, string? email, string? status, string? batch) =>
        {
            var q = db.EmailSends.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(email)) q = q.Where(x => x.Email.Contains(email!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(batch)) q = q.Where(x => x.BatchNo == batch);
            var items = await q.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.BatchNo, x.Email, x.EmailType, x.Subject, x.Status, x.InvalidEmail,
                    x.FromAddress, x.CusId, x.IsAuto, x.DealerCode, x.FileAttachment, x.UserName, x.Note, x.Body,   // #1356 Â§12
                    x.AutoTempId,   // #1474: nguá»“n Email_SendEmail_Get SELECT t.* â‡’ pháº£i echo (bĂ i há»c #539)
                    sendDate = x.SendDate.ToString("yyyy-MM-dd HH:mm") }).ToListAsync();
            return Results.Ok(new { count = items.Count, sent = items.Count(i => i.Status == "1"), pending = items.Count(i => i.Status == "0" && !i.InvalidEmail), invalid = items.Count(i => i.InvalidEmail), items });
        }).RequireAuthorization();


        // Gá»­i email: tiĂªu Ä‘á»/ná»™i dung = emailType (máº«u) hoáº·c subject+body trá»±c tiáº¿p; ngÆ°á»i nháº­n = emails vĂ /hoáº·c toAllCustomers.
        app.MapPost("/api/emailsends", async (EmailSendDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var subject = dto.Subject?.Trim() ?? "";
            var body = dto.Body?.Trim() ?? "";
            string? emailType = null;
            if (!string.IsNullOrWhiteSpace(dto.EmailType))
            {
                emailType = dto.EmailType.Trim().ToUpperInvariant();
                var tpl = await db.EmailTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TempTypeEmail == emailType && x.IsActive == "1");
                if (tpl is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y máº«u email Ä‘ang báº­t cho loáº¡i {emailType}." });
                subject = tpl.TempSubject ?? ""; body = tpl.TempBody;
            }
            if (string.IsNullOrWhiteSpace(subject)) return Results.BadRequest(new { error = "ChÆ°a cĂ³ tiĂªu Ä‘á» email (chá»n máº«u hoáº·c nháº­p tiĂªu Ä‘á»)." });
            if (string.IsNullOrWhiteSpace(body)) return Results.BadRequest(new { error = "ChÆ°a cĂ³ ná»™i dung email." });
            var emails = new List<string>(dto.Emails ?? new());
            if (dto.ToAllCustomers == true)
            {
                var custEmails = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && c.Email != null && c.Email != "").Select(c => c.Email!).ToListAsync();
                emails.AddRange(custEmails);
            }
            if (emails.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ Ä‘á»‹a chá»‰ email nháº­n." });
            var no = "EML" + DateTime.Now.ToString("yyMMddHHmmss");
            // đŸ”´ Nguá»“n ghi HEADER LĂ” (Email_BatchSendEmail) trÆ°á»›c, mang ngĂ y hiá»‡u lá»±c / ngÆ°á»i gá»­i / file Ä‘Ă­nh kĂ¨m cáº£ lĂ´.
            var whoEB = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var nowEB = DateTime.Now;
            db.EmailBatches.Add(new EmailBatch
            {
                OrgId = t.OrgId, BatchNo = no, DealerCode = dto.DealerCode,
                EffectDate = dto.EffectDate ?? DateTime.Now, SendBy = dto.SendBy, AttachmentName = dto.AttachmentName,
                // #143 parity DMS40_Email_BatchSendEmail: 6 cá»™t nguá»“n ghi mĂ  port cÅ© thiáº¿u.
                ConfigCode = dto.ConfigCode, TEmailCode = dto.TEmailCode, WSPath = dto.WSPath,
                BatchStatus = "P", LogLUDateTime = nowEB, LogLUBy = whoEB,
            });
            // #143: CC / BCC / file Ä‘Ă­nh kĂ¨m â€” ba báº£ng con nguá»“n cĂ³ mĂ  port cÅ© THIáº¾U Háº²N.
            // â ï¸ CC ghi vĂ o Báº¢NG CC. Nguá»“n cĂ³ má»™t biáº¿n Há»NG `zzzzClauseInsertDMS40_Email_BatchSendEmailCC_zSave`
            //    (thiáº¿u dáº¥u gáº¡ch dÆ°á»›i sau "Insert") ghi CC vĂ o báº£ng **To**; biáº¿n Ä‘Ă³ KHĂ”NG Ä‘Æ°á»£c ghĂ©p vĂ o cĂ¢u lá»‡nh
            //    cuá»‘i nĂªn lĂ  BIáº¾N CHáº¾T â€” bá»™ cá»™t á»Ÿ Ä‘Ă¢y láº¥y theo `_Job_SaveX` (báº£n sáº¡ch).
            foreach (var e in (dto.Cc ?? new List<string>()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct())
                db.EmailBatchCcs.Add(new EmailBatchCc { OrgId = t.OrgId, BatchNo = no, EmailCode = e, BatchStatusCC = "P", LogLUDateTime = nowEB, LogLUBy = whoEB });
            foreach (var e in (dto.Bcc ?? new List<string>()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct())
                db.EmailBatchBccs.Add(new EmailBatchBcc { OrgId = t.OrgId, BatchNo = no, EmailCode = e, BatchStatusBCC = "P", LogLUDateTime = nowEB, LogLUBy = whoEB });
            foreach (var f in (dto.Files ?? new List<string>()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct())
                db.EmailBatchFileAttaches.Add(new EmailBatchFileAttach { OrgId = t.OrgId, BatchNo = no, FilePath = f, BatchStatusFA = "P", LogLUDateTime = nowEB, LogLUBy = whoEB });
            int queued = 0, invalid = 0;
            var invalids = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in emails)
            {
                // #251: thĂ´ng Ä‘iá»‡p cá»§a nguá»“n khi cĂ³ dĂ²ng email sai â€” "Äá»‹a chá»‰ mail khĂ´ng há»£p lá»‡. Äá» nghá»‹ kiá»ƒm tra láº¡i."
                //   (nguá»“n Äáº¾M sá»‘ dĂ²ng sai rá»“i bĂ¡o Má»˜T láº§n; port váº«n ghi tá»«ng dĂ²ng lá»—i Ä‘á»ƒ tra Ä‘Æ°á»£c dĂ²ng nĂ o).
                if (!IsValidEmail(e)) { invalid++; invalids.Add(e); db.EmailSends.Add(new EmailSend { OrgId = t.OrgId, BatchNo = no, Email = e ?? "", EmailType = emailType,
                    Subject = subject, Body = body, Status = "0", InvalidEmail = true,
                    FromAddress = dto.FromAddress, DealerCode = dto.DealerCode, UserName = dto.SendBy,
                    IsAuto = dto.IsAuto == true ? "1" : "0", Note = "Äá»‹a chá»‰ email sai Ä‘á»‹nh dáº¡ng." }); continue; }
                var std = e.Trim();
                if (!seen.Add(std)) continue; // bá» trĂ¹ng email trong lĂ´
                // â ï¸ Xáº¿p vĂ o hĂ ng Ä‘á»£i á»Ÿ "0" (chÆ°a gá»­i) â€” nguá»“n chá»‰ cáº­p nháº­t "1" SAU KHI gá»­i xong.
                db.EmailSends.Add(new EmailSend { OrgId = t.OrgId, BatchNo = no, Email = std, EmailType = emailType,
                    Subject = subject, Body = body, Status = "0",
                    FromAddress = dto.FromAddress, CusId = null, DealerCode = dto.DealerCode, UserName = dto.SendBy,
                    IsAuto = dto.IsAuto == true ? "1" : "0", FileAttachment = dto.AttachmentName });
                queued++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { batchNo = no, queued, invalid, invalids, subject, status = "0",
                note = "LĂ´ má»›i á»Ÿ tráº¡ng thĂ¡i chá» gá»­i â€” gá»i POST /api/emailsends/{batchNo}/status khi gá»­i xong." });
        }).RequireAuthorization();


        // đŸ”´ Bá»™ gá»­i cáº­p nháº­t káº¿t quáº£ lĂ´ email â€” port cÅ© KHĂ”NG cĂ³ bÆ°á»›c nĂ y (Ä‘Ă¡nh dáº¥u "Ä‘Ă£ gá»­i" ngay lĂºc táº¡o).
        // Nguá»“n cáº­p nháº­t cá» "1" sau khi gá»­i xong (BizCarSv.SendMail.cs:616).
        app.MapPost("/api/emailsends/{batchNo}/status", async (
            string batchNo, EmailBatchStatusDto dto, AppDbContext db, ITenantContext t) =>
        {
            var no = batchNo.Trim();
            var rows = await db.EmailSends.Where(x => x.OrgId == t.OrgId && x.BatchNo == no && !x.InvalidEmail).ToListAsync();
            if (rows.Count == 0) return Results.NotFound(new { batchNo = no });
            var to = (dto.Status ?? "").Trim();
            if (to != "0" && to != "1")
                return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i chá»‰ nháº­n '0' (chÆ°a gá»­i) hoáº·c '1' (Ä‘Ă£ gá»­i)." });

            var changed = 0;
            foreach (var r in rows)
            {
                // KhĂ´ng Ä‘á»¥ng dĂ²ng Ä‘Ă£ chá»‘t "Ä‘Ă£ gá»­i" â€” trĂ¡nh ghi Ä‘Ă¨ káº¿t quáº£.
                if (r.Status == "1") continue;
                r.Status = to;
                if (!string.IsNullOrWhiteSpace(dto.Note)) r.Note = dto.Note;
                if (to == "1") r.SendDate = DateTime.Now;
                changed++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { batchNo = no, status = to, changed, skippedAlreadySent = rows.Count - changed });
        }).RequireAuthorization();


        app.MapGet("/api/emailsends/statuses", () => Results.Ok(new
        {
            statuses = emailSendStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            note = "Ba tráº¡ng thĂ¡i theo bĂ¡o cĂ¡o LIVE. MĂ£ láº¡/NULL â‡’ nhĂ£n rá»—ng (nguá»“n KHĂ”NG cĂ³ nhĂ¡nh else). "
                 + "Äá»‹a chá»‰ sai Ä‘á»‹nh dáº¡ng náº±m á»Ÿ cá» riĂªng invalidEmail.",
            autoTempStatuses = emailAutoTempStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            autoTempNote = "Báº£ng Email_SendEmailAutoTemp dĂ¹ng Sá» (cĂ³ mĂ£ -1) vĂ  CĂ“ nhĂ¡nh else â‡’ mĂ£ láº¡/NULL hiá»‡n \"Lá»—i\".",
        })).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #594 TRA Cá»¨U EMAIL (`Email_SendEmail_Get`, `SendMail.cs:623`) â€” **API TRáº¢ Máº¬T KHáº¨U SMTP** =====
        // ToĂ n bá»™ cĂ¢u truy váº¥n (trĂ­ch nguyĂªn vÄƒn pháº§n `select`):
        //     `select t.*, c.SMTP, c.Port, c.mailServerAddress, c.mailServerUser, **c.mailServerPassword**`
        //     `from Email_SendEmail t with(nolock) join Email_Config c with(nolock) on t.DealerCode = c.DealerCode`
        //
        // đŸ”´đŸ”´ **Máº¬T KHáº¨U MĂY CHá»¦ THÆ¯ Náº°M TRONG Káº¾T QUáº¢ Cá»¦A Má»˜T HĂ€M TRA Cá»¨U CĂ“ WEBMETHOD.**
        //   á» #587 tĂ´i Ä‘Ă£ ghi `mailServerPassword` bá»‹ chá»n ra trong `Email_SendEmailCreate` â€” nhÆ°ng hĂ m Ä‘Ă³ lĂ  **job
        //   ná»™i bá»™**, káº¿t quáº£ khĂ´ng Ä‘i ra ngoĂ i. HĂ m nĂ y thĂ¬ **khĂ¡c háº³n**: nĂ³ lĂ  cá»­a **tra cá»©u**, ai gá»i Ä‘Æ°á»£c
        //   WebMethod lĂ  **nháº­n tháº³ng máº­t kháº©u SMTP cá»§a Ä‘áº¡i lĂ½** trong `DataSet` tráº£ vá».
        //   â‡’ ÄĂ¢y lĂ  má»©c nghiĂªm trá»ng cao nháº¥t trong cá»¥m email: khĂ´ng pháº£i "sai sá»‘ liá»‡u" mĂ  lĂ  **lá»™ thĂ´ng tin xĂ¡c thá»±c**.
        //   đŸ“Œ Port **KHĂ”NG** tráº£ cá»™t nĂ y; muá»‘n xem cáº¥u hĂ¬nh thÆ° thĂ¬ cĂ³ endpoint riĂªng (`EmailServerConfigs`, #433).
        // đŸ”´ **BA `BuildClause` KHĂ”NG TOĂN Tá»¬** (#410) â€” cáº£ ba bá»™ lá»c Ä‘á»u cĂ³ thá»ƒ **cháº¿t im láº·ng**:
        //     `BuildClause("and", "t.DealerCode", strDealerCode, "@p", â€¦)`
        //     `BuildClause("and", "t.IdSendEmail", strIdSendMail, "@p", â€¦)`
        //     `BuildClause("and", "t.Status", strStatus, "@p", â€¦)`
        //   â‡’ Client gá»­i giĂ¡ trá»‹ tráº§n â‡’ cĂ¢u cĂ²n `where (1=1)` â‡’ **tráº£ TOĂ€N Bá»˜ email cá»§a má»i Ä‘áº¡i lĂ½** â€” **kĂ¨m máº­t
        //     kháº©u SMTP cá»§a tá»«ng Ä‘áº¡i lĂ½** á»Ÿ má»—i dĂ²ng. Hai lá»—i cá»™ng láº¡i thĂ nh má»™t lá»— rĂ² dá»¯ liá»‡u diá»‡n rá»™ng.
        // đŸ”´ **`join` LĂ€ INNER** (viáº¿t táº¯t `join`, khĂ´ng `left join`) sang `Email_Config` theo `DealerCode`
        //   â‡’ Ä‘áº¡i lĂ½ **chÆ°a cáº¥u hĂ¬nh SMTP** thĂ¬ **má»i email cá»§a há» khĂ´ng tra Ä‘Æ°á»£c** â€” mĂ n hiá»‡n *"khĂ´ng cĂ³ dá»¯ liá»‡u"*
        //   trong khi báº£n ghi váº«n náº±m trong báº£ng. CĂ¹ng cĂ¡i join Ä‘Ă£ lĂ m thÆ° **khĂ´ng Ä‘i** á»Ÿ #587; á»Ÿ Ä‘Ă¢y nĂ³ lĂ m thÆ°
        //   **khĂ´ng tháº¥y**.
        // đŸ”´ **KHĂ”NG `ORDER BY`, KHĂ”NG PHĂ‚N TRANG, `select t.*`** â‡’ tráº£ vá» **táº¥t cáº£** vá»›i thá»© tá»± tuá»³ engine,
        //   há»£p Ä‘á»“ng cá»™t khĂ´ng xĂ¡c Ä‘á»‹nh. â ï¸ `with(nolock)` trĂªn **cáº£ hai** báº£ng â‡’ Ä‘á»c báº©n.
        app.MapGet("/api/emails/search", async (AppDbContext db, ITenantContext t,
            string? dealerCode, long? id, string? status, int? take) =>
        {
            var qy = db.EmailSends.Where(x => x.OrgId == t.OrgId);
            var applied = new List<string>();
            if (!string.IsNullOrWhiteSpace(dealerCode)) { qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant()); applied.Add("dealerCode"); }
            if (id.HasValue) { qy = qy.Where(x => x.Id == id!.Value); applied.Add("id"); }
            if (!string.IsNullOrWhiteSpace(status)) { qy = qy.Where(x => x.Status == status!.Trim()); applied.Add("status"); }

            // Nguá»“n KHĂ”NG cĂ³ ORDER BY vĂ  KHĂ”NG phĂ¢n trang â‡’ port sáº¯p xáº¿p vĂ  cáº¯t, nĂªu cá».
            var n = take is > 0 ? Math.Min(take!.Value, 500) : 200;
            var rows = await qy.OrderByDescending(x => x.Id).Take(n)
                .Select(x => new
                {
                    x.Id, x.BatchNo, toAddress = x.Email, x.FromAddress, x.Subject,
                    x.Status, emailType = x.EmailType, x.DealerCode, x.CusId, x.IsAuto,
                    x.SendDate, x.UserName, x.Note, x.InvalidEmail, x.Body, x.FileAttachment,   // #1250 Â§12
                })
                .ToListAsync();

            // INNER JOIN Email_Config cá»§a nguá»“n â‡’ Ä‘áº¿m sá»‘ Ä‘áº¡i lĂ½ chÆ°a cáº¥u hĂ¬nh SMTP (email cá»§a há» sáº½ KHĂ”NG tra Ä‘Æ°á»£c).
            var dealerCodes = rows.Select(x => x.DealerCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var configured = await db.EmailServerConfigs.Where(c => c.OrgId == t.OrgId && dealerCodes.Contains(c.DealerCode!))
                .Select(c => c.DealerCode!).Distinct().ToListAsync();
            var hiddenBySourceJoin = rows.Count(x => x.DealerCode != null && !configured.Contains(x.DealerCode));

            return Results.Ok(new
            {
                count = rows.Count, rows, filtersApplied = applied, take = n,
                smtpPasswordReturnedBySource = "cau select cua nguon co c.mailServerPassword â€” ham TRA CUU co WebMethod tra thang mat khau SMTP cua dai ly trong DataSet",
                portOmitsSmtpPassword = "port KHONG tra cot nay; cau hinh thu xem o endpoint rieng (#433)",
                escalationOver587 = "o #587 cot nay bi chon trong mot JOB noi bo; o day la cua tra cuu ra ngoai â€” nghiem trong hon han",
                threeFiltersWithoutOperator = new[] { "t.DealerCode", "t.IdSendEmail", "t.Status" },
                emptyFilterWouldReturnEverythingWithPasswords = "BuildClause bo im lang => where (1=1) => tra TOAN BO email moi dai ly kem mat khau SMTP tung dong",
                innerJoinHidesUnconfiguredDealers = "join Email_Config (INNER) on DealerCode => dai ly chua cau hinh SMTP thi email cua ho KHONG TRA DUOC, man hien khong-co-du-lieu",
                hiddenBySourceJoin,
                sameJoinBlockedSendingIn587 = "cung cai join do lam thu KHONG DI o #587; o day lam thu KHONG THAY",
                noOrderByNoPagingSelectStar = "nguon: select t.* khong ORDER BY, khong phan trang",
                nolockOnBothTables = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #593 Sá»¬A EMAIL (`Email_SendEmail_Update`, `SendMail.cs:189`) â€” **XOĂ TRáº®NG Äá»A CHá»ˆ NGÆ¯á»œI NHáº¬N** =====
        // Cáº·p #404 cuá»‘i cá»§a `SendMail.cs`. NhÆ°ng Ä‘Ă¢y **khĂ´ng pháº£i cáº·p create/update tháº­t**: "create" (#592) lĂ  **job**
        //   quĂ©t hĂ ng Ä‘á»£i, khĂ´ng nháº­n tham sá»‘; "update" thĂ¬ nháº­n **14 tham sá»‘ nghiá»‡p vá»¥**. Hai cá»­a **khĂ´ng Ä‘á»‘i xá»©ng**,
        //   nĂªn khĂ´ng cĂ³ "quy Æ°á»›c rá»—ng" nĂ o Ä‘á»ƒ so â€” chá»‰ cĂ³ **má»™t chiá»u**: cá»­a sá»­a ghi Ä‘Ă¨ má»i thá»©.
        //
        // đŸ”´đŸ”´ **`ToAddress` Rá»–NG â‡’ `DBNull`** â€” Ä‘á»‹a chá»‰ **ngÆ°á»i nháº­n** bá»‹ **xoĂ¡ tráº¯ng**:
        //     `if (string.IsNullOrEmpty(strToAddress)) row["ToAddress"] = DBNull.Value; else row["ToAddress"] = strToAddress;`
        //     `alEffectiveColumn.Add("ToAddress");`   â† thĂªm **vĂ´ Ä‘iá»u kiá»‡n** â‡’ cá»™t **luĂ´n Ä‘Æ°á»£c ghi**
        //   â‡’ Client sá»­a má»™t email mĂ  quĂªn gá»­i ngÆ°á»i nháº­n â‡’ báº£n ghi **cĂ²n nguyĂªn trong hĂ ng Ä‘á»£i** nhÆ°ng **khĂ´ng cĂ²n
        //     Ä‘á»‹a chá»‰ Ä‘á»ƒ gá»­i tá»›i**. KhĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o.
        // đŸ”´đŸ”´ **`Status` CÅ¨NG XOĂ TRáº®NG** â‡’ **máº¯t xĂ­ch thá»© NÄ‚M** cá»§a cĂ¹ng má»™t chuá»—i:
        //   #575 (`DebitType`) Â· #579 (`IsActive`) Â· #588 (tráº¡ng thĂ¡i tuá»³ Ă½) Â· #591 (lĂºc Náº P) Â· vĂ  nay lĂ  **lĂºc Sá»¬A**.
        //   Tráº¡ng thĂ¡i NULL â‡’ rÆ¡i khá»i bá»™ lá»c `status = '0'` cá»§a job (#592) â‡’ **khĂ´ng bao giá» Ä‘Æ°á»£c gá»­i**.
        // đŸ”´ **`DealerCode` GĂN VĂ” ÄIá»€U KIá»†N**: `row["DealerCode"] = strDealerCode;` â€” **khĂ´ng** cĂ³ nhĂ¡nh guard rá»—ng
        //   nhÆ° 12 cá»™t cĂ²n láº¡i. â‡’ Gá»­i rá»—ng lĂ  **máº¥t pháº¡m vi Ä‘áº¡i lĂ½** cá»§a báº£n ghi. Má»™t cá»™t **khĂ´ng theo khuĂ´n** cá»§a
        //   chĂ­nh khá»‘i lá»‡nh Ä‘Ă³ â€” dáº¥u hiá»‡u sá»­a tay tá»«ng dĂ²ng.
        // đŸ”´ **KHĂ”NG KIá»‚M `Rows.Count` TRÆ¯á»C `Rows[0]`** â€” **láº§n thá»© TÆ¯** trong cĂ¹ng `SendMail.cs`
        //   (#588 `EmailSendEmailUpdateStatus`, #589 `Email_ConfigSendAuto_Update`, #592 `ProcessSaveSendEmail`).
        //   â‡’ KhĂ´ng cĂ²n lĂ  sÆ¡ suáº¥t: **cáº£ file** viáº¿t theo khuĂ´n "Ä‘á»c rá»“i dĂ¹ng ngay `Rows[0]`".
        // đŸ”´ **KHĂ”NG RĂ€NG BUá»˜C Äáº I LĂ KHI TRA**: chá»‰ `"IdSendEmail", "=", strIdSendEmail` (láº·p #588/#589).
        // đŸ”´ **KHĂ”NG KIá»‚M Äá»NH Dáº NG EMAIL** á»Ÿ báº¥t ká»³ Ä‘Ă¢u: `strToAddress`/`strFromAddress` ghi tháº³ng. Báº£ng cĂ³ cá»™t
        //   `InvalidEmail` nhÆ°ng **khĂ´ng hĂ m nĂ o trong file nĂ y gĂ¡n nĂ³** â‡’ cá»™t Ä‘Ă¡nh dáº¥u email há»ng **chÆ°a bao giá»
        //   Ä‘Æ°á»£c ghi** tá»« Ä‘Æ°á»ng nĂ y.
        // â ï¸ Nhiá»u khá»‘i `else { â€¦ };` cĂ³ **dáº¥u `;` thá»«a** sau dáº¥u ngoáº·c nhá»n â€” vĂ´ háº¡i, nhÆ°ng lĂ  dáº¥u váº¿t chĂ©p tay
        //   láº·p láº¡i 12 láº§n (cĂ¹ng loáº¡i váº¿t vá»›i `int nTidSeq = 0;` thá»«a á»Ÿ #574/#577/#579).
        app.MapPost("/api/emails/{id:long}/update", async (long id, AppDbContext db, ITenantContext t,
            string? dealerCode, string? toAddress, string? fromAddress, string? subject, string? body,
            string? status, string? typeEmail, string? note, string? userName, string? cusId) =>
        {
            var qy = db.EmailSends.Where(x => x.OrgId == t.OrgId && x.Id == id);
            // GUARD nguá»“n KHĂ”NG cĂ³: rĂ ng buá»™c Ä‘áº¡i lĂ½ khi tra.
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var row = await qy.FirstOrDefaultAsync();
            // GUARD nguá»“n KHĂ”NG cĂ³: kiá»ƒm tá»“n táº¡i (láº§n thá»© tÆ° trong cĂ¹ng file nguá»“n).
            if (row is null)
                return Results.NotFound(new
                {
                    id,
                    sourceReadsRowsZeroWithoutCountCheck = "lan thu TU trong SendMail.cs (#588, #589, #592)",
                });

            // GUARD nguá»“n KHĂ”NG cĂ³: ngÆ°á»i nháº­n lĂ  thá»© KHĂ”NG Ä‘Æ°á»£c phĂ©p xoĂ¡ tráº¯ng.
            if (toAddress is not null && string.IsNullOrWhiteSpace(toAddress))
                return Results.BadRequest(new
                {
                    error = "toAddress rong â€” nguon se ghi DBNull va email mat nguoi nhan nhung van nam trong hang doi.",
                    sourceClearsRecipientAddress = true,
                });
            // GUARD nguá»“n KHĂ”NG cĂ³: Ä‘á»‹nh dáº¡ng email.
            if (!string.IsNullOrWhiteSpace(toAddress) && !toAddress!.Contains((char)64))
                return Results.BadRequest(new
                {
                    error = "toAddress khong phai dia chi email hop le.",
                    sourceNeverValidatesEmailFormat = "ca file khong ham nao kiem dinh dang, va cot InvalidEmail khong duoc gan tu duong nay",
                });
            // GUARD nguá»“n KHĂ”NG cĂ³: tráº¡ng thĂ¡i rá»—ng â‡’ rÆ¡i khá»i hĂ ng Ä‘á»£i gá»­i.
            if (status is not null && string.IsNullOrWhiteSpace(status))
                return Results.BadRequest(new
                {
                    error = "status rong â€” nguon ghi DBNull va email roi khoi bo loc status=0 cua job (#592).",
                    fifthLinkOfSameChain = "#575 DebitType, #579 IsActive, #588 trang thai tuy y, #591 luc NAP, #593 luc SUA",
                });

            // Cá»™t nĂ o client KHĂ”NG gá»­i thĂ¬ giá»¯ nguyĂªn (nguá»“n: gá»­i rá»—ng = xoĂ¡ tráº¯ng).
            if (dealerCode is not null) row.DealerCode = dealerCode.Trim().ToUpperInvariant();
            if (toAddress is not null) row.Email = toAddress.Trim();
            if (fromAddress is not null) row.FromAddress = fromAddress;
            if (subject is not null) row.Subject = subject;
            if (body is not null) row.Body = body;
            if (status is not null) row.Status = status.Trim();
            if (typeEmail is not null) row.EmailType = typeEmail;
            if (note is not null) row.Note = note;
            if (userName is not null) row.UserName = userName;
            if (cusId is not null) row.CusId = cusId;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.DealerCode, toAddress = row.Email, row.FromAddress, row.Subject,
                row.Status, emailType = row.EmailType, row.Note, row.UserName, row.CusId,
                pairIsNotSymmetric = "create (#592) la JOB khong nhan tham so; update nhan 14 tham so nghiep vu => khong co quy uoc rong de so",
                sourceClearsToAddressWhenEmpty = "row[ToAddress] = DBNull + alEffectiveColumn.Add(ToAddress) vo dieu kien",
                sourceClearsStatusWhenEmpty = true,
                dealerCodeAssignedUnconditionally = "row[DealerCode] = strDealerCode â€” cot DUY NHAT khong theo khuon guard cua 12 cot con lai",
                noEmailFormatValidationAnywhere = "InvalidEmail la cot co that nhung khong ham nao trong SendMail.cs gan no",
                guardsAddedByPort = new[] { "kiem ton tai", "rang buoc DealerCode", "cam xoa trang toAddress", "kiem dinh dang email", "cam xoa trang status", "khong gui thi giu nguyen" },
                strayCommentSemicolonsInSource = "12 khoi else { â€¦ }; co dau cham phay thua",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #592 `Email_SendEmailCreate` â€” **TĂN LĂ€ "CREATE" NHÆ¯NG THá»°C RA LĂ€ JOB QUĂ‰T HĂ€NG Äá»¢I** =====
        // Nguá»“n: `SendMail.cs:25` + hĂ m con `ProcessSaveSendEmail` (`:570`).
        //
        // đŸ”´ **CHá»® KĂ HĂ€M KHĂ”NG CĂ“ Má»˜T THAM Sá» NGHIá»†P Vá»¤ NĂ€O** â€” chá»‰ sĂ¡u tham sá»‘ háº¡ táº§ng
        //   (`strGWUserCode`, `strGWPassword`, `strTid`, `strPartnerCode`, `strPartnerUserCode`, `strLanguageCode`).
        //   â‡’ NĂ³ **khĂ´ng** táº¡o email theo dá»¯ liá»‡u client gá»­i; nĂ³ **quĂ©t** `Email_SendEmailAutoTemp` (`status='0'`
        //     vĂ  `EffectDate <= GETDATE()`), rá»“i vá»›i má»—i dĂ²ng gá»i `ProcessSaveSendEmail(...)` Ä‘á»ƒ sinh má»™t email.
        //   â‡’ TĂªn nĂ³i dá»‘i **láº§n thá»© ba** (sau #576 `..._OnlyByBulletinID` vĂ  #579 `..._Delete` dĂ¹ng Ä‘á»ƒ kĂ­ch hoáº¡t láº¡i).
        //   đŸ“Œ **ÄĂ­nh chĂ­nh #587**: á»Ÿ Ä‘Ă³ tĂ´i ghi *"`Email_SendEmailCreate` khĂ´ng kiá»ƒm dung lÆ°á»£ng Ä‘Ă­nh kĂ¨m"* â€” Ä‘Ăºng
        //     vá» hiá»‡n tÆ°á»£ng, nhÆ°ng lĂ½ do sĂ¢u hÆ¡n: hĂ m nĂ y **khĂ´ng nháº­n tá»‡p tá»« client**, nĂªn **khĂ´ng cĂ³ gĂ¬ Ä‘á»ƒ kiá»ƒm**.
        //     Káº¿t luáº­n "guard chá»‰ cĂ³ á»Ÿ Ä‘Æ°á»ng gá»­i lĂ´" váº«n Ä‘á»©ng, nhÆ°ng cĂ¡ch diá»…n Ä‘áº¡t cÅ© dá»… khiáº¿n ngÆ°á»i Ä‘á»c tÆ°á»Ÿng Ä‘Ă¢y lĂ 
        //     má»™t cá»­a nháº­p liá»‡u bá»‹ bá» sĂ³t guard.
        //
        // âª **KIá»‚M TRA Ă‚M TĂNH QUAN TRá»ŒNG â€” SUĂT Káº¾T LUáº¬N SAI**: vĂ²ng láº·p trong `Email_SendEmailCreate` **khĂ´ng**
        //   cáº­p nháº­t tráº¡ng thĂ¡i dĂ²ng táº¡m, nĂªn thoáº¡t nhĂ¬n tÆ°á»Ÿng job cháº¡y láº¡i sáº½ **láº¥y láº¡i Ä‘Ăºng nhá»¯ng dĂ²ng Ä‘Ă³ vĂ  sinh
        //   email trĂ¹ng vĂ´ háº¡n**. Äá»c tiáº¿p hĂ m con thĂ¬ tháº¥y `ProcessSaveSendEmail` **CĂ“** khá»‘i
        //   `#region //Update Status Email Temp` Ä‘áº·t `dt_Temp.Rows[0]["status"] = Constants.Flag.Active` â‡’ **khĂ´ng láº·p**.
        //   â‡’ Báº±ng chá»©ng sá»‘ng cho luáº­t *"Ä‘á»c tá»›i khi THáº¤Y"*: dá»«ng á»Ÿ hĂ m ngoĂ i lĂ  bĂ¡o nháº§m má»™t lá»—i nghiĂªm trá»ng.
        //
        // đŸ”´đŸ”´ **Háº°NG â‰  GIĂ TRá», VĂ€ TĂN Háº°NG NĂ“I NGÆ¯á»¢C NGHÄ¨A**: dĂ²ng táº¡m **Ä‘Ă£ xá»­ lĂ½** Ä‘Æ°á»£c Ä‘Ă¡nh dáº¥u báº±ng
        //   `Constants.Flag.**Active**` â€” má»Ÿ Ä‘á»‹nh nghÄ©a (`Const.Main.cs:28`) thĂ¬ **giĂ¡ trá»‹ lĂ  `"1"`**.
        //   CĂ¢u quĂ©t lá»c `t.status = '0'`. Váº­y trong báº£ng nĂ y `'1'` nghÄ©a lĂ  **ÄĂƒ Xá»¬ LĂ**, cĂ²n tĂªn háº±ng Ä‘á»c lĂªn lĂ 
        //   *"Ä‘ang hoáº¡t Ä‘á»™ng"*. Ai sá»­a code theo **tĂªn** háº±ng sáº½ hiá»ƒu ngÆ°á»£c hoĂ n toĂ n.
        // đŸ”´ **EMAIL SINH Tá»ª JOB KHĂ”NG BAO GIá»œ CĂ“ Tá»†P ÄĂNH KĂˆM**: lá»i gá»i truyá»n **chuá»—i rá»—ng** cho cáº£
        //   `strFileAttachtment` (chĂº Ă½ **sai chĂ­nh táº£ trong nguá»“n**: `Attachtment`) láº«n `strUserName` vĂ  `strNote`;
        //   `strStatus` truyá»n cá»©ng `"0"`. â‡’ DĂ¹ cáº¥u hĂ¬nh lĂ´ cĂ³ tá»‡p, nhĂ¡nh tá»± Ä‘á»™ng **bá» háº¿t**.
        // đŸ”´ `dt_Email_Detail.Rows[0]["**SendDate**"] = DateTime.Now` â€” Ä‘Ă¢y lĂ  lĂºc **Táº O**, chÆ°a gá»­i gĂ¬ cáº£; cá»™t tĂªn
        //   *"ngĂ y gá»­i"* thá»±c ra lĂ  **ngĂ y táº¡o báº£n ghi** â‡’ má»i bĂ¡o cĂ¡o theo ngĂ y gá»­i Ä‘á»u lá»‡ch (há» #567: `GETDATE()`
        //   lĂ m ngĂ y chá»©ng tá»«). Láº¡i lĂ  **giá» mĂ¡y á»©ng dá»¥ng**, lÆ°u dáº¡ng chuá»—i (#573/#591).
        // đŸ”´ `dt_Temp.Rows[0]` **khĂ´ng kiá»ƒm `Rows.Count`** â€” **láº§n thá»© BA** trong cĂ¹ng `SendMail.cs` (#588, #589).
        // â ï¸ `_dbMain.SaveData("Email_SendEmail", dt_Email_Detail)` **khĂ´ng** truyá»n danh sĂ¡ch cá»™t â‡’ ghi **má»i** cá»™t
        //   (khuĂ´n Ä‘Ă£ gáº·p á»Ÿ #589 nhĂ¡nh Create).
        app.MapPost("/api/emails/run-auto-job", async (AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var now = DateTime.Now;
            var nowStr = now.ToString("yyyy-MM-dd HH:mm:ss");

            // Nguá»“n quĂ©t: status = 0 vĂ  EffectDate <= GETDATE(). MiniHTC lÆ°u CurrentDate dáº¡ng chuá»—i (#591).
            var qy = db.EmailSendAutoTemps.Where(x => x.OrgId == t.OrgId && x.Status == "0");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var pending = await qy.OrderBy(x => x.Id).Take(500).ToListAsync();

            var created = 0;
            var skippedNoEmail = 0;
            foreach (var row in pending)
            {
                // Nguá»“n KHĂ”NG kiá»ƒm gĂ¬ á»Ÿ vĂ²ng láº·p nĂ y (guard rá»—ng tá»« #591 Ä‘á»ƒ lá»t email trá»‘ng tá»›i táº­n Ä‘Ă¢y).
                if (string.IsNullOrWhiteSpace(row.CusEmail)) { skippedNoEmail++; continue; }

                db.EmailSends.Add(new EmailSend
                {
                    OrgId = t.OrgId,
                    BatchNo = row.BatchId,
                    Email = row.CusEmail,
                    EmailType = row.TypeEmail,
                    Subject = row.Subject,
                    Body = row.Body,
                    Status = "0",                       // nguá»“n truyá»n cá»©ng "0"
                    CusId = row.CusID,
                    DealerCode = row.DealerCode,
                    FileAttachment = null,              // nguá»“n truyá»n chuá»—i rá»—ng â€” job KHĂ”NG Ä‘Ă­nh kĂ¨m
                    UserName = null,                    // nguá»“n truyá»n chuá»—i rá»—ng
                    Note = null,
                    AutoTempId = row.AutoTempID,        // #1474: nguá»“n ProcessSaveSendEmail ghi row["AutoTempId"] (SendMail.cs:599)
                    IsAuto = "1",
                    SendDate = now,                     // nguá»“n: DateTime.Now lĂºc Táº O, khĂ´ng pháº£i lĂºc gá»­i
                });

                // ProcessSaveSendEmail Ä‘Ă¡nh dáº¥u dĂ²ng táº¡m ÄĂƒ Xá»¬ LĂ báº±ng Constants.Flag.Active = "1".
                row.Status = "1";
                created++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                scanned = pending.Count, created, skippedNoEmail,
                functionNameSaysCreateButIsAJob = "Email_SendEmailCreate khong co mot tham so nghiep vu nao â€” no QUET Email_SendEmailAutoTemp roi sinh email",
                correctionTo587 = "ham nay khong nhan tep tu client nen khong co gi de kiem dung luong; ket luan guard-chi-o-duong-lo van dung",
                wouldNotLoopForeverNegativeCheck = "vong lap ngoai khong danh dau, nhung ProcessSaveSendEmail CO cap nhat status dong tam => khong sinh email trung vo han",
                processedFlagUsesActiveConstant = "danh dau DA XU LY bang Constants.Flag.Active = 1 (Const.Main.cs:28) trong khi cau quet loc status=0 => ten hang noi NGUOC nghia",
                autoJobNeverAttachesFiles = "loi goi truyen chuoi rong cho strFileAttachtment (sai chinh ta trong nguon), strUserName, strNote",
                sendDateIsCreationTime = "Rows[0][SendDate] = DateTime.Now luc TAO, chua gui gi ca â€” moi bao cao theo ngay gui deu lech (ho #567)",
                appClockAsString = true,
                rowsZeroWithoutCountCheckThirdTime = "dt_Temp.Rows[0] khong kiem Rows.Count â€” lan thu BA trong SendMail.cs (#588, #589)",
                saveDataWritesAllColumns = "_dbMain.SaveData(Email_SendEmail, dt) khong truyen danh sach cot",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #591 Náº P HĂ€NG Äá»¢I NGÆ¯á»œI NHáº¬N (`ProcessSaveSendEmailAutoTemp`, `SendMail.cs:775`) =====
        // HĂ m ná»™i bá»™, **má»™t** nÆ¡i gá»i: `SendMail.cs:1066` (trong `Email_BatchSendEmailCreate`). Nháº­n `DataSet` tá»«
        //   client, lá»c tá»«ng dĂ²ng ngÆ°á»i nháº­n rá»“i ghi xuá»‘ng `Email_SendEmailAutoTemp`, sau Ä‘Ă³ **chĂ©p sang DB kho**.
        //
        // đŸ”´đŸ”´ **`#region //Check` Náº°M NGAY TRONG VĂ’NG Láº¶P VĂ€ HOĂ€N TOĂ€N Rá»–NG** â€” trĂ­ch nguyĂªn vÄƒn (luáº­t #403):
        //     `foreach (DataRow row in dtEmailItem.Rows)`
        //     `{`
        //     `    #region //Check`
        //     `    #endregion`          â† **khĂ´ng má»™t dĂ²ng lá»‡nh nĂ o**
        //   â‡’ Má»—i dĂ²ng ngÆ°á»i nháº­n **khĂ´ng Ä‘Æ°á»£c kiá»ƒm gĂ¬**: `CusEmail` rá»—ng váº«n Ä‘Æ°á»£c thĂªm vĂ o hĂ ng Ä‘á»£i â‡’ há»‡ thá»‘ng
        //     xáº¿p lá»‹ch gá»­i thÆ° **cho má»™t Ä‘á»‹a chá»‰ trá»‘ng**. TĂ¡c giáº£ **Ä‘Ă£ dá»±ng sáºµn chá»— Ä‘á»ƒ kiá»ƒm** rá»“i bá» trá»‘ng.
        // đŸ”´đŸ”´ **`Status` VĂ€ `SendType` Rá»–NG THĂŒ KHĂ”NG GĂN** â‡’ láº¥y máº·c Ä‘á»‹nh cá»§a schema; khĂ´ng cĂ³ default thĂ¬ **NULL**
        //   â‡’ dĂ²ng Ä‘Ă³ **rÆ¡i khá»i bá»™ lá»c `status='0'`** cá»§a hĂ ng Ä‘á»£i gá»­i (xem #587) â‡’ **khĂ´ng bao giá» Ä‘Æ°á»£c gá»­i, cÅ©ng**
        //   **khĂ´ng náº±m trong nhĂ³m lá»—i**. ÄĂ¢y lĂ  **máº¯t xĂ­ch thá»© tÆ°** cá»§a cĂ¹ng má»™t chuá»—i: #575 (`DebitType`),
        //   #579 (`IsActive`), #588 (tráº¡ng thĂ¡i email tuá»³ Ă½), vĂ  nay lĂ  **lĂºc Náº P** â€” há»ng ngay tá»« khi vĂ o hĂ ng Ä‘á»£i.
        // đŸ”´ `newRow["CreatedDate"] = **DateTime.Now**.ToString("yyyy-MM-dd HH:mm:ss")` â€” giá» **mĂ¡y á»©ng dá»¥ng**, ghi
        //   dÆ°á»›i dáº¡ng **chuá»—i** (láº·p láº¡i #573). Hai mĂ¡y lá»‡ch giá» lĂ  thá»© tá»± hĂ ng Ä‘á»£i lá»‡ch theo.
        // đŸ”´ **CHĂ‰P SANG KHO Báº°NG `DataRowState.Added` â‡’ CHáº Y Láº I LĂ€ NHĂ‚N ÄĂ”I**:
        //     `dtDBâ€¦ = _dbMain.ExecQuery(sql, "@BatchId", iBatchId).Tables[0];`
        //     `DataTableUtils.SetDataRowStateOfAllRows(ref dtDBâ€¦, DataRowState.**Added**);`
        //     `_dbWH.SaveData("Email_SendEmailAutoTemp", dtDBâ€¦);`
        //   â‡’ Má»i dĂ²ng bá»‹ Ä‘Ă¡nh dáº¥u **thĂªm má»›i**, **khĂ´ng** kiá»ƒm Ä‘Ă£ tá»“n táº¡i á»Ÿ kho chÆ°a. Gá»i láº¡i cĂ¹ng má»™t `BatchId`
        //     (retry, báº¥m hai láº§n) â‡’ kho cĂ³ **hai báº£n** cĂ¹ng lĂ´ â‡’ **gá»­i trĂ¹ng thÆ° cho khĂ¡ch**.
        // âª **Kiá»ƒm tra Ă¢m tĂ­nh (Ä‘iá»u lĂ m ÄĂNG):** báº£n chĂ©p sang kho **Ä‘á»c láº¡i tá»« Main theo `@BatchId`** nĂªn **giá»¯
        //   nguyĂªn khoĂ¡** cá»§a báº£n ghi gá»‘c â€” khĂ¡c `Blt_BulletinCreate` (#577) vá»‘n **chĂ©p tay tá»«ng cá»™t** vĂ o má»™t
        //   `DataTable` dá»±ng tá»« schema kho. CĂ¹ng má»™t há»‡, hai cĂ¡ch Ä‘á»“ng bá»™; cĂ¡ch á»Ÿ Ä‘Ă¢y lĂ  cĂ¡ch Ä‘Ăºng.
        // âª Ă‚m tĂ­nh: tham sá»‘ `@BatchId` á»Ÿ cĂ¢u Ä‘á»c láº¡i lĂ  **tham sá»‘ tháº­t**, khĂ´ng bake.
        // đŸ“Œ Port: endpoint dÆ°á»›i náº¡p hĂ ng Ä‘á»£i **cĂ³** ba guard nguá»“n thiáº¿u (email rá»—ng, tráº¡ng thĂ¡i máº·c Ä‘á»‹nh, chá»‘ng
        //   náº¡p trĂ¹ng lĂ´) vĂ  tráº£ cá» Ä‘áº¿m sá»‘ dĂ²ng nguá»“n sáº½ nháº­n mĂ  port tá»« chá»‘i.
        app.MapPost("/api/emailautotemps/load-batch/{batchId}", async (string batchId, List<EmailAutoTempLineDto> lines,
            AppDbContext db, ITenantContext t) =>
        {
            var bid = batchId.Trim();
            if (lines is null || lines.Count == 0)
                return Results.BadRequest(new { error = "Danh sach nguoi nhan rong." });

            // GUARD nguá»“n KHĂ”NG cĂ³: chá»‘ng náº¡p trĂ¹ng lĂ´ (nguá»“n Ä‘Ă¡nh dáº¥u Added nĂªn cháº¡y láº¡i lĂ  nhĂ¢n Ä‘Ă´i á»Ÿ kho).
            var already = await db.EmailSendAutoTemps.CountAsync(x => x.OrgId == t.OrgId && x.BatchId == bid);
            if (already > 0)
                return Results.BadRequest(new
                {
                    error = $"Lo {bid} da nap {already} dong â€” nap lai se nhan doi.",
                    sourceWouldDuplicate = "SetDataRowStateOfAllRows(Added) roi SaveData sang WH, khong kiem ton tai",
                });

            // GUARD nguá»“n KHĂ”NG cĂ³: #region //Check trong vĂ²ng láº·p cá»§a nguá»“n Rá»–NG.
            var rejectedNoEmail = lines.Count(l => string.IsNullOrWhiteSpace(l.CusEmail));
            var good = lines.Where(l => !string.IsNullOrWhiteSpace(l.CusEmail)).ToList();
            if (good.Count == 0)
                return Results.BadRequest(new
                {
                    error = "Khong dong nao co dia chi email.",
                    rejectedNoEmail,
                    sourceWouldQueueThemAnyway = "#region //Check trong vong lap cua nguon hoan toan RONG",
                });

            var now = DateTime.Now;
            foreach (var l in good)
            {
                db.EmailSendAutoTemps.Add(new EmailSendAutoTemp
                {
                    OrgId = t.OrgId, BatchId = bid,
                    DealerCode = l.DealerCode?.Trim().ToUpperInvariant(),
                    CusID = l.CusID, CusEmail = l.CusEmail!.Trim(),
                    Subject = l.Subject, Body = l.Body,
                    TypeEmail = l.TypeEmail,
                    // GUARD nguá»“n KHĂ”NG cĂ³: rá»—ng thĂ¬ máº·c Ä‘á»‹nh "0" (chá» gá»­i) thay vĂ¬ Ä‘á»ƒ NULL rá»“i rÆ¡i khá»i hĂ ng Ä‘á»£i.
                    Status = string.IsNullOrWhiteSpace(l.Status) ? "0" : l.Status!.Trim(),
                    CurrentDate = now.ToString("yyyy-MM-dd HH:mm:ss"),   // #591 nguá»“n ghi CHUá»–I, Ä‘Ăºng kiá»ƒu cá»™t
                });
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                batchId = bid, loaded = good.Count, rejectedNoEmail,
                checkRegionInsideLoopIsEmpty = "foreach { #region //Check #endregion } â€” tac gia dung san cho de kiem roi bo trong",
                emptyStatusWouldBecomeNull = "Status/SendType rong thi KHONG gan => lay mac dinh schema, khong co default la NULL => roi khoi bo loc status=0 (#587)",
                fourthLinkOfSameChain = "chuoi he qua: #575 DebitType, #579 IsActive, #588 trang thai email tuy y, va nay la luc NAP",
                createdDateUsesAppClockAsString = "DateTime.Now.ToString(yyyy-MM-dd HH:mm:ss) â€” gio may ung dung, luu dang chuoi",
                whCopyMarksAllRowsAdded = "SetDataRowStateOfAllRows(Added) => chay lai cung BatchId la kho co hai ban => gui trung thu cho khach",
                whCopyPreservesKeys = "ban chep doc lai tu Main theo @BatchId nen GIU NGUYEN khoa â€” khac #577 von chep tay tung cot (day la cach DUNG)",
                batchIdIsRealParameter = true,
                guardsAddedByPort = new[] { "chong nap trung lo", "bat buoc co email", "Status mac dinh 0" },
            });
        }).RequireAuthorization();


        // ===== #300 HĂ€NG Äá»¢I NGÆ¯á»œI NHáº¬N cá»§a lĂ´ gá»­i tá»± Ä‘á»™ng (Email_SendEmailAutoTemp) =====
        // ===== đŸ”´đŸ”´ #744 Bá»N HĂ€M `Email_SendEmailAutoTemp_*` (`BizCarSv.SendMail.cs`) â€” VĂ’NG Äá»I CHIáº¾U =====
        // `_Create` :3829-4051 md5 `6b6c8668` Â· `_Update` :4052-4276 md5 `db5db4ed` Â·
        // `_Delete` :4277-4400 md5 `beae4d8c` Â· `_Get` :4401-4561 md5 `b91d27b6`.
        // BÆ¯á»C 3B: `md5sum BizCarSv.SendMail.cs` = `820f15d7â€¦`, 5631 dĂ²ng â€” **giá»‘ng há»‡t trĂªn mĂ¡y 150**.
        // Endpoint `/api/emailautotemps` Ä‘Ă£ cĂ³ GET/POST/PUT â‡’ vĂ²ng nĂ y vĂ¡ + bá»• sung DELETE, KHĂ”NG tĂ­nh mĂ n má»›i.
        //
        // đŸ”´đŸ”´ **NHĂƒN LOG MANG GIĂ TRá» Cá»¦A THAM Sá» KHĂC â€” `_Get` CHĂ‰P NHĂƒN Tá»ª `Email_TempEmail_Get`**:
        //   `alParamsCoupleError` cá»§a `_Get` ghĂ©p cáº·p (nhĂ£n, giĂ¡ trá»‹) nhÆ° sau:
        //     `"strTempIDEmailConditionList"` â† `strAutoTempIDConditionList`
        //     `"strTempSubjectConditionList"` â† **`strCusIDConditionList`**  â† lá»‡ch Háº²N sang tham sá»‘ khĂ¡c
        //     `"strTempBodyConditionList"`    â† `strBodyConditionList`
        //   Ba nhĂ£n `strTemp*` lĂ  tá»« vá»±ng cá»§a **`Email_TempEmail_*`** (báº£ng máº«u email, cĂ³ `TempIDEmail`/`TempSubject`/`TempBody`),
        //   **khĂ´ng tá»“n táº¡i** trong hĂ ng Ä‘á»£i `Email_SendEmailAutoTemp`. â‡’ Ä‘Ăºng luáº­t "Tá»ª Vá»°NG Láº  = khá»‘i chĂ©p tá»« hĂ m khĂ¡c".
        //   â ï¸ Náº·ng hÆ¡n #741 (á»Ÿ Ä‘Ă³ chá»‰ **thiáº¿u** má»™t nhĂ£n): á»Ÿ Ä‘Ă¢y nhĂ£n **nĂ³i sai** â€” ngÆ°á»i Ä‘á»c log tháº¥y
        //   `strTempSubjectConditionList = "KH0001"` sáº½ tÆ°á»Ÿng Ä‘ang lá»c theo TIĂU Äá»€ trong khi thá»±c táº¿ lá»c theo **MĂƒ KHĂCH**.
        //
        // đŸ”´đŸ”´ **Báº¤T Äá»I Xá»¨NG PHáº M VI Äá»ŒC vs XOĂ** (má»Ÿ rá»™ng luáº­t #404 sang cáº·p Get/Delete):
        //   `_Delete` báº¯t buá»™c **cáº£ hai** khoĂ¡: `where (1=1) and DealerCode = @DealerCode and AutoTempID = @AutoTempID`.
        //   `_Get` thĂ¬ `DealerCode` Ä‘i qua `BuildClause` â‡’ client **bá» trá»‘ng lĂ  Ä‘iá»u kiá»‡n biáº¿n máº¥t** (#410) â‡’ tráº£
        //   hĂ ng Ä‘á»£i email cá»§a **má»i Ä‘áº¡i lĂ½**, kĂ¨m nguyĂªn `Body` + `CusEmail`. â‡’ **xoĂ¡ thĂ¬ khoĂ¡ cháº·t, Ä‘á»c thĂ¬ má»Ÿ toang**.
        // đŸ”´ **`_Get` = `select *` KHĂ”NG `TOP`, KHĂ”NG `ORDER BY`, KHĂ”NG THAM Sá» PHĂ‚N TRANG** (chá»¯ kĂ½ khĂ´ng há» cĂ³
        //   `strFt_RecordStart`/`strFt_RecordCount`) â‡’ tráº£ **trá»n báº£ng hĂ ng Ä‘á»£i**. ÄĂ¢y lĂ  báº£ng sinh **má»™t dĂ²ng cho má»—i
        //   khĂ¡ch má»—i Ä‘á»£t gá»­i** nĂªn nĂ³ lĂ  báº£ng lá»›n nháº¥t cá»¥m email (#415: khĂ´ng ORDER BY â‡’ thá»© tá»± khĂ´ng xĂ¡c Ä‘á»‹nh).
        // đŸ”´ **CĂ³ bá»™ lá»c theo `Body`** â€” cá»™t Ná»˜I DUNG email â€” nhÆ°ng **khĂ´ng cĂ³ bá»™ lá»c theo `Status`**: lá»c Ä‘Æ°á»£c thá»©
        //   vĂ´ nghÄ©a nghiá»‡p vá»¥ (vĂ  quĂ©t toĂ n báº£ng trĂªn cá»™t dĂ i), cĂ²n thá»© cáº§n nháº¥t (hĂ ng chá» gá»­i `Status`) thĂ¬ khĂ´ng.
        // đŸ”´ **`_Create` láº¥y ID vá»«a táº¡o báº±ng `select @ID = @@Identity`** (khĂ´ng pháº£i `SCOPE_IDENTITY()`), láº¡i náº±m á»Ÿ
        //   **láº§n gá»i DAL THá»¨ HAI** (`SaveData` rá»“i má»›i `ExecQuery`). Hai rá»§i ro: (a) `@@IDENTITY` lĂ  pháº¡m vi **phiĂªn**,
        //   nĂªn má»™t trigger insert sang báº£ng khĂ¡c sáº½ khiáº¿n nĂ³ tráº£ identity cá»§a **báº£ng trigger** â‡’ `where AutoTempID = @ID`
        //   trá» nháº§m báº£n ghi; (b) náº¿u DAL khĂ´ng giá»¯ nguyĂªn connection giá»¯a hai láº§n gá»i thĂ¬ `@ID` lĂ  NULL â‡’ tráº£ **0 dĂ²ng**
        //   â‡’ client tÆ°á»Ÿng táº¡o há»ng. Mini dĂ¹ng khoĂ¡ tá»± sinh cá»§a EF nĂªn khĂ´ng tĂ¡i hiá»‡n.
        // đŸ”´ **Cáº¢ Bá»N HĂ€M `CMyException.Raise` = 0** â‡’ khĂ´ng guard nĂ o: táº¡o trĂ¹ng thoáº£i mĂ¡i, xoĂ¡ mĂ£ khĂ´ng tá»“n táº¡i váº«n
        //   bĂ¡o thĂ nh cĂ´ng (há» #710/#712/#736/#742).
        // đŸ”´ **CRUD ghi Main, cĂ²n job gá»­i mail chĂ©p sang WH**: bá»‘n hĂ m nĂ y `_dbWH` = **0**, trong khi #300 Ä‘Ă£ ghi
        //   `Email_SendEmailCreate` cĂ³ `_dbWH.SaveData("Email_SendEmailAutoTemp", â€¦)` â‡’ sá»­a/xoĂ¡ **khĂ´ng lan sang kho**
        //   (cĂ¹ng bá»‡nh #726/#742 nhÆ°ng báº¯t Ä‘Æ°á»£c tá»« hÆ°á»›ng ngÆ°á»£c: tá»« hĂ m GHI WH tĂ¬m ra cá»¥m CRUD khĂ´ng ghi WH).
        // âª **Ă‚M TĂNH 1 â€” `alEffectiveColumn` cá»§a `_Update` KHĂ”NG thiáº¿u cá»™t**: thoáº¡t Ä‘áº¿m tĂ´i tháº¥y 9 má»¥c vs 10 cá»™t Ä‘Æ°á»£c
        //   gĂ¡n vĂ  suĂ½t bĂ¡o "sá»­a `SendType` khĂ´ng lÆ°u". Äáº¿m láº¡i báº±ng `grep -c` cho **10** â€” má»¥c thá»© 10 lĂ  `SendType`,
        //   nĂ³ bá»‹ `| head` cáº¯t máº¥t. Create/Update **khá»›p Ä‘á»§ 10 cá»™t**. (BĂ i há»c ghi á»Ÿ sá»•: `head` khi Ä‘á»‘i chiáº¿u danh sĂ¡ch
        //   lĂ  cĂ¡ch tá»± táº¡o ra gap giáº£.)
        // âª **Ă‚M TĂNH 2 â€” `BuildClause("and ", â€¦)` cho `Subject` thá»«a dáº¥u cĂ¡ch**: Ä‘Ă£ chá»©ng minh á»Ÿ #461 ráº±ng `BuildClause`
        //   `Trim()` toĂ¡n tá»­ trÆ°á»›c khi so â‡’ **Ä‘iá»u kiá»‡n khĂ´ng cháº¿t**. KhĂ´ng bĂ¡o láº¡i.
        // đŸ“Œ Mini bá»• sung `DELETE /api/emailautotemps/{id}` **giá»¯ Ä‘Ăºng pháº¡m vi hai khoĂ¡ cá»§a nguá»“n** (báº¯t buá»™c `dealer`),
        //   vĂ  tráº£ cá» trĂªn GET Ä‘á»ƒ khĂ´ng ai tÆ°á»Ÿng nguá»“n cĂ³ phĂ¢n trang.
        app.MapGet("/api/emailautotemps", async (AppDbContext db, ITenantContext t,
            string? batchId, string? dealer, string? typeEmail, string? status) =>
        {
            var qy = db.EmailSendAutoTemps.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(batchId)) qy = qy.Where(x => x.BatchId == batchId);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(typeEmail)) qy = qy.Where(x => x.TypeEmail == typeEmail);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status);
            var rows = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var items = rows.Select(x => new
            {
                // `id` = khĂ³a phá»¥ cá»§a Mini (dĂ¹ng cho PUT/DELETE theo id). TrÆ°á»›c Ä‘Ă¢y Ä‘áº·t tĂªn `autoTempId` â‡’ TRĂ™NG JSON vá»›i cá»™t nguá»“n `AutoTempID`
                // â‡’ GET nĂ y luĂ´n tráº£ 500 (JsonException: property name collides). Cá»™t nguá»“n `AutoTempID` giá»¯ nguyĂªn.
                id = x.Id, x.AutoTempID, x.BatchId, x.DealerCode, x.CusID, x.CusEmail, x.Subject,   // #1357 Â§12
                x.TypeEmail, newTypeEmail = EmailTypeLabelAuto(x.TypeEmail),
                x.ConfigAutoID, x.SendType, x.Remark, x.CurrentDate, x.Status,
                statusText = EmailAutoTempStatusLabel(emailAutoTempStatusNames, x.Status),
                createdDate = x.CreatedDate, x.Body,   // #1251 Â§12
            }).ToList();
            return Results.Ok(new
            {
                count = items.Count, items,
                sourceHasNoPaging = "nguon Email_SendEmailAutoTemp_Get la select * khong TOP/ORDER BY va chu ky khong co RecordStart/RecordCount => tra tron bang",
                sourceFiltersBodyNotStatus = "nguon co bo loc theo Body (noi dung email) nhung KHONG co bo loc theo Status",
                sourceReadScopeWiderThanDelete = "nguon: _Delete bat buoc DealerCode + AutoTempID, con _Get de DealerCode qua BuildClause => bo trong la doc het moi dai ly",
            });
        }).RequireAuthorization();


        // #744 Nguá»“n `Email_SendEmailAutoTemp_Delete` xoĂ¡ theo **hai** khoĂ¡ `DealerCode` + `AutoTempID`.
        // Mini giá»¯ nguyĂªn pháº¡m vi Ä‘Ă³: thiáº¿u `dealer` lĂ  tá»« chá»‘i, KHĂ”NG cho xoĂ¡ theo má»—i id.
        app.MapDelete("/api/emailautotemps/{id:long}", async (long id, AppDbContext db, ITenantContext t, string? dealer) =>
        {
            if (string.IsNullOrWhiteSpace(dealer)) return Results.BadRequest(new { error = "Cáº§n mĂ£ Ä‘áº¡i lĂ½ (nguá»“n xoĂ¡ theo DealerCode + AutoTempID)." });
            var dlr = dealer!.Trim().ToUpperInvariant();
            var row = await db.EmailSendAutoTemps.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id && x.DealerCode == dlr);
            // Nguá»“n `Raise` = 0 â‡’ xoĂ¡ mĂ£ khĂ´ng tá»“n táº¡i váº«n bĂ¡o thĂ nh cĂ´ng. Mini tráº£ 404 â€” khĂ¡c biá»‡t CĂ“ CHá»¦ Ă.
            if (row is null) return Results.NotFound(new { id, dealer = dlr, sourceWouldReportSuccess = true });
            db.EmailSendAutoTemps.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id, dealer = dlr, notPropagatedToWarehouse = "nguon: 4 ham CRUD deu khong ghi _dbWH trong khi job Email_SendEmailCreate co chep sang WH" });
        }).RequireAuthorization();


        app.MapPost("/api/emailautotemps", async (EmailAutoTempDto dto, AppDbContext db, ITenantContext t) =>
        {
            // â ï¸ Nguá»“n `_Create` KHĂ”NG báº¯t buá»™c trÆ°á»ng nĂ o â€” rá»—ng thĂ¬ ghi DBNull. KhĂ´ng tá»± thĂªm cháº·n (luáº­t #299).
            var r = new EmailSendAutoTemp
            {
                OrgId = t.OrgId, BatchId = dto.BatchId,
                DealerCode = dto.DealerCode?.Trim().ToUpperInvariant(),
                CusID = dto.CusID, CusEmail = dto.CusEmail, Subject = dto.Subject, Body = dto.Body,
                CurrentDate = dto.CurrentDate, TypeEmail = dto.TypeEmail, ConfigAutoID = dto.ConfigAutoID,
                Status = dto.Status, SendType = dto.SendType, Remark = dto.Remark,
            };
            db.EmailSendAutoTemps.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { autoTempId = r.Id, r.BatchId, r.Status,
                statusText = EmailAutoTempStatusLabel(emailAutoTempStatusNames, r.Status) });
        }).RequireAuthorization();


        // #300 `_Update`: nguá»“n Ä‘Æ°a ÄĂNG 10 cá»™t vĂ o `alEffectiveColumn` (:4214-4223) â€” **`BatchId` vĂ  `Remark`
        //   KHĂ”NG náº±m trong Ä‘Ă³** â‡’ sá»­a dĂ²ng KHĂ”NG Ä‘á»•i Ä‘Æ°á»£c lĂ´, cÅ©ng khĂ´ng ghi Ä‘Ă¨ Ä‘Æ°á»£c ghi chĂº.
        app.MapPut("/api/emailautotemps/{id:long}", async (long id, EmailAutoTempDto dto, AppDbContext db, ITenantContext t) =>
        {
            var r = await db.EmailSendAutoTemps.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (r is null) return Results.NotFound(new { autoTempId = id });
            r.DealerCode = dto.DealerCode?.Trim().ToUpperInvariant();
            r.CusID = dto.CusID; r.Body = dto.Body; r.Subject = dto.Subject;
            r.CurrentDate = dto.CurrentDate; r.TypeEmail = dto.TypeEmail; r.ConfigAutoID = dto.ConfigAutoID;
            r.Status = dto.Status; r.CusEmail = dto.CusEmail; r.SendType = dto.SendType;
            await db.SaveChangesAsync();
            return Results.Ok(new { autoTempId = r.Id, r.Status,
                statusText = EmailAutoTempStatusLabel(emailAutoTempStatusNames, r.Status),
                note = "BatchId vĂ  Remark KHĂ”NG sá»­a Ä‘Æ°á»£c â€” Ä‘Ăºng alEffectiveColumn cá»§a nguá»“n." });
        }).RequireAuthorization();


        // ===== #300 Tá»”NG Há»¢P Má»˜T LĂ” â€” nguá»“n `Temp_Email_Get` (`SendMail.cs:5307-5327`) =====
        // đŸ”´ Nguá»“n tráº£ `0 SoLuongLoi` â€” **háº±ng sá»‘ 0 gĂµ tháº³ng vĂ o SQL**, nĂªn cá»™t "sá»‘ lÆ°á»£ng lá»—i" trĂªn mĂ n
        //   **luĂ´n báº±ng 0** dĂ¹ cĂ³ bao nhiĂªu mail há»ng. TĂ¡c giáº£ **khĂ´ng giáº£i thĂ­ch** â‡’ theo lá»‡ #272/#275 KHĂ”NG báº¯t
        //   chÆ°á»›c cĂ¡i sai cĂ¢m: á»Ÿ Ä‘Ă¢y Ä‘áº¿m THáº¬T tá»« `EmailSend.Status == "2"` vĂ  tráº£ kĂ¨m `errorCountSourceAlwaysZero`
        //   Ä‘á»ƒ ai Ä‘á»‘i chiáº¿u vá»›i WinForm biáº¿t vĂ¬ sao hai bĂªn lá»‡ch.
        app.MapGet("/api/emailbatches/{batchId}/summary", async (string batchId, AppDbContext db, ITenantContext t) =>
        {
            var recipients = await db.EmailSendAutoTemps.CountAsync(x => x.OrgId == t.OrgId && x.BatchId == batchId);
            var sends = await db.EmailSends.Where(x => x.OrgId == t.OrgId && x.BatchNo == batchId).AsNoTracking().ToListAsync();
            var failed = sends.Count(x => x.Status == "2");
            return Results.Ok(new
            {
                batchId,
                soLuongKhachHang = recipients,
                soLuongDaGui = sends.Count,
                // Nguá»“n: recipients âˆ’ sends (KHĂ”NG xĂ©t tráº¡ng thĂ¡i) â‡’ giá»¯ Ä‘Ăºng phĂ©p trá»« Ä‘Ă³.
                soLuongChuaGui = recipients - sends.Count,
                soLuongLoi = failed,
                errorCountSourceAlwaysZero = true,
                note = "Nguá»“n gĂµ cá»©ng SoLuongLoi = 0; á»Ÿ Ä‘Ă¢y Ä‘áº¿m tháº­t theo EmailSend.Status = '2' (Tháº¥t báº¡i).",
            });
        }).RequireAuthorization();


        // ===== #153 parity: Äá»NH Má»¨C Tá»’N Tá»I THIá»‚U â€” báº£ng Ä‘áº§u + HAI Báº¢NG CON THáº¬T =====
        // Nguá»“n: DMS40/0.01.Master.cs (csproj 122) â€” St_MinInvBalance_AddX (10130) ghi 3 báº£ng táº¡i
        //        10468 / 10501 / 10520; _UpdateX (11686) XOĂ rá»“i GHI Láº I cáº£ hai báº£ng con.
        // đŸ”´ Chá»‰ cĂ³ á»Ÿ WS 64-bit (_Add / _Get / _Update / _DeleteMulti).
        // đŸ”´ GAP Ä‘Ă£ vĂ¡: port cÅ© gá»™p danh sĂ¡ch spec/Ä‘áº¡i lĂ½ thĂ nh CHUá»–I (ModelList/SpecMix/DealerList) trong khi
        //    nguá»“n dĂ¹ng hai Báº¢NG CON â€” nĂªn khĂ´ng lá»c/join Ä‘Æ°á»£c theo spec hay Ä‘áº¡i lĂ½. Nay cĂ³ báº£ng tháº­t;
        //    ba cá»™t chuá»—i giá»¯ láº¡i Ä‘á»ƒ Ä‘á»c dá»¯ liá»‡u cÅ©, KHĂ”NG ghi má»›i.
        app.MapGet("/api/mininvbalances/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.MinInvBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == no);
            if (h is null) return Results.NotFound(new { no });
            var specs = await db.StMinInvBalanceSpecs.Where(x => x.OrgId == t.OrgId && x.StMinInvNo == no)
                .OrderBy(x => x.SpecCode).Select(x => new { x.SpecCode, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            var dealers = await db.StMinInvBalanceDealers.Where(x => x.OrgId == t.OrgId && x.StMinInvNo == no)
                .OrderBy(x => x.DealerCode).Select(x => new { x.DealerCode, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = new { h.StMinInvNo, h.TotalQty, h.FlagAllDealer, h.CreateDTime, h.CreateBy,
                h.InactiveDTime, h.InactiveBy, h.Remark, h.FlagActive, h.LogLUDateTime, h.LogLUBy },
                specs, dealers,
                note = h.FlagAllDealer == "1" ? "FlagAllDealer='1' â‡’ Ă¡p cho Táº¤T Cáº¢ Ä‘áº¡i lĂ½, báº£ng Ä‘áº¡i lĂ½ Ä‘á»ƒ rá»—ng." : null });
        }).RequireAuthorization();


        // Táº¡o Ä‘á»‹nh má»©c â€” port 1:1 `St_MinInvBalance_AddX`.
        // Ba guard cá»§a nguá»“n:
        //   (1) `TotalQty` pháº£i **> 0** (nguá»“n: `if (nTotalQty <= 0) throw`), Ä‘á»c báº±ng Convert.ToInt32;
        //   (2) mĂ£ Ä‘á»‹nh má»©c pháº£i CHÆ¯A tá»“n táº¡i â€” `St_MinInvBalance_CheckDB(â€¦, TConst.Flag.Inactive)`;
        //   (3) đŸ”´ `FlagAllDealer = "0"` â‡’ báº£ng Ä‘áº¡i lĂ½ PHáº¢I cĂ³ Ă­t nháº¥t 1 dĂ²ng (0.01.Master.cs:11767);
        //       `= "1"` â‡’ Ă¡p cho táº¥t cáº£, báº£ng con Ä‘á»ƒ rá»—ng.
        app.MapPost("/api/mininvbalances/full", async (MinInvBalanceFullDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.TotalQty <= 0) return Results.BadRequest(new { error = "Tá»•ng sá»‘ lÆ°á»£ng Ä‘á»‹nh má»©c pháº£i > 0." });
            var allDealer = (dto.FlagAllDealer ?? "0").Trim() == "1" ? "1" : "0";
            var specs = (dto.Specs ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            var dealers = (dto.Dealers ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (specs.Count == 0) return Results.BadRequest(new { error = "Äá»‹nh má»©c pháº£i cĂ³ Ă­t nháº¥t 1 spec." });
            if (allDealer == "0" && dealers.Count == 0)
                return Results.BadRequest(new { error = "FlagAllDealer='0' thĂ¬ pháº£i chá»n Ă­t nháº¥t 1 Ä‘áº¡i lĂ½ (guard nguá»“n)." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var no = "MIN" + now.ToString("yyMMddHHmmss");
            db.MinInvBalances.Add(new MinInvBalance { OrgId = t.OrgId, StMinInvNo = no, TotalQty = dto.TotalQty,
                FlagAllDealer = allDealer, CreateDTime = now, CreateBy = who, Remark = dto.Remark,
                FlagActive = "1", LogLUDateTime = now, LogLUBy = who });
            foreach (var s in specs)
                db.StMinInvBalanceSpecs.Add(new StMinInvBalanceSpec { OrgId = t.OrgId, StMinInvNo = no, SpecCode = s,
                    LogLUDateTime = now, LogLUBy = who });
            if (allDealer == "0")
                foreach (var d in dealers)
                    db.StMinInvBalanceDealers.Add(new StMinInvBalanceDealer { OrgId = t.OrgId, StMinInvNo = no, DealerCode = d,
                        LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { stMinInvNo = no, dto.TotalQty, flagAllDealer = allDealer,
                specs = specs.Count, dealers = allDealer == "1" ? 0 : dealers.Count });
        }).RequireAuthorization();


        // Sá»­a â€” port 1:1 `_UpdateX`: XOĂ rá»“i GHI Láº I cáº£ hai báº£ng con (0.01.Master.cs:11851/11894), khĂ´ng sá»­a tá»«ng dĂ²ng.
        app.MapPut("/api/mininvbalances/{no}/full", async (string no, MinInvBalanceFullDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.MinInvBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (dto.TotalQty <= 0) return Results.BadRequest(new { error = "Tá»•ng sá»‘ lÆ°á»£ng Ä‘á»‹nh má»©c pháº£i > 0." });
            var allDealer = (dto.FlagAllDealer ?? h.FlagAllDealer).Trim() == "1" ? "1" : "0";
            var specs = (dto.Specs ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            var dealers = (dto.Dealers ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (specs.Count == 0) return Results.BadRequest(new { error = "Äá»‹nh má»©c pháº£i cĂ³ Ă­t nháº¥t 1 spec." });
            if (allDealer == "0" && dealers.Count == 0)
                return Results.BadRequest(new { error = "FlagAllDealer='0' thĂ¬ pháº£i chá»n Ă­t nháº¥t 1 Ä‘áº¡i lĂ½ (guard nguá»“n)." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            h.TotalQty = dto.TotalQty; h.FlagAllDealer = allDealer;
            if (dto.Remark is not null) h.Remark = dto.Remark;
            h.LogLUDateTime = now; h.LogLUBy = who;
            db.StMinInvBalanceSpecs.RemoveRange(await db.StMinInvBalanceSpecs.Where(x => x.OrgId == t.OrgId && x.StMinInvNo == no).ToListAsync());
            db.StMinInvBalanceDealers.RemoveRange(await db.StMinInvBalanceDealers.Where(x => x.OrgId == t.OrgId && x.StMinInvNo == no).ToListAsync());
            foreach (var s in specs)
                db.StMinInvBalanceSpecs.Add(new StMinInvBalanceSpec { OrgId = t.OrgId, StMinInvNo = no, SpecCode = s,
                    LogLUDateTime = now, LogLUBy = who });
            if (allDealer == "0")
                foreach (var d in dealers)
                    db.StMinInvBalanceDealers.Add(new StMinInvBalanceDealer { OrgId = t.OrgId, StMinInvNo = no, DealerCode = d,
                        LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { stMinInvNo = no, specs = specs.Count, dealers = allDealer == "1" ? 0 : dealers.Count,
                note = "Nguá»“n xoĂ¡ sáº¡ch 2 báº£ng con rá»“i ghi láº¡i â€” khĂ´ng sá»­a tá»«ng dĂ²ng." });
        }).RequireAuthorization();


        // Ngá»«ng hiá»‡u lá»±c â€” nguá»“n cĂ³ cáº·p InactiveDTime/InactiveBy TĂCH RIĂNG khá»i LogLU*.
        app.MapPost("/api/mininvbalances/{no}/inactivate", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.MinInvBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.FlagActive == "0") return Results.BadRequest(new { error = "Äá»‹nh má»©c Ä‘Ă£ ngá»«ng hiá»‡u lá»±c." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            h.FlagActive = "0"; h.InactiveDTime = now; h.InactiveBy = who;
            h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StMinInvNo, h.FlagActive, h.InactiveDTime, h.InactiveBy });
        }).RequireAuthorization();
    }
}

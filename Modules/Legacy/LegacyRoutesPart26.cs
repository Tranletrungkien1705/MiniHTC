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
    internal static void MapLegacyPart26(this WebApplication app)
    {

        // ===== đŸ”´ #934 `Ser_Mst_PartPrice_Delete` (LIVE, `BizCarSv.Inventory.cs:1507`) â€” CHÆ¯A Tá»ªNG cĂ³ Ä‘Æ°á»ng xoĂ¡ =====
        // Nguá»“n xoĂ¡ Má»€M (`IsActive` â†’ Inactive, khĂ´ng xoĂ¡ cá»©ng) theo `PartPriceID`, vá»›i HAI guard:
        //   1) Má»‘c giĂ¡ pháº£i tá»“n táº¡i vĂ  Ä‘ang Active (`Ser_PartPrice_NotActive`).
        //   2) CHáº¶N xoĂ¡ náº¿u phá»¥ tĂ¹ng tÆ°Æ¡ng á»©ng Ä‘ang `FlagInTST = Active` **vĂ ** `IsActive = Active` trong `Ser_Mst_Part`
        //      (`Ser_Mst_Part_PartCode_Is_FlagInTST`) â€” má»‘c giĂ¡ cá»§a phá»¥ tĂ¹ng Ä‘ang trong danh má»¥c TST khĂ´ng Ä‘Æ°á»£c xoĂ¡.
        // Mini khĂ´ng cĂ³ `PartPriceID` ká»¹ thuáº­t lá»™ ra client (khoĂ¡ tá»± nhiĂªn `PartCode`+`EffectiveDate`) â€” dĂ¹ng `Id` (vá»«a
        // thĂªm vĂ o GET á»Ÿ trĂªn) lĂ m khoĂ¡ route, giá»¯ Ä‘Ăºng cáº£ hai guard.
        app.MapDelete("/api/partprices/{id:long}", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var p = await db.PartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (p is null || p.IsActive != "1")
                return Results.BadRequest(new { error = "Ser_PartPrice_NotActive" });
            var part = await db.ServiceParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == p.PartCode);
            if (part is not null && part.FlagInTST == "1" && part.FlagActive == "1")
                return Results.BadRequest(new { error = "Ser_Mst_Part_PartCode_Is_FlagInTST" });
            p.IsActive = "0";
            // #1136: nguá»“n `Ser_Mst_PartPrice_Delete` (Inventory.cs:1507) ghi `IsActive`/`LogLUDateTime`/`LogLUBy`
            // trong CĂ™NG má»™t `alEffectiveColumn`/`SaveData` (xoĂ¡ Má»€M) â€” port cÅ© bá» sĂ³t 2 cá»™t nháº­t kĂ½.
            p.LogLUDateTime = DateTime.Now; p.LogLUBy = (partnerUserCode ?? "system").Trim();
            p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.PartCode, p.EffectiveDate, p.IsActive });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #935 `Ser_Mst_PartPrice_Import` (LIVE, `BizCarSv.Inventory.cs:891`) â€” NHáº¬P HĂ€NG LOáº T Tá»ª EXCEL, CHÆ¯A CĂ“ =====
        // Nguá»“n nháº­n DataSet Excel (cá»™t `PARTCODE`/`VIENAME`/`PRICE`/`PARTID`/`DATEEFFECT`/`REMARK`), láº·p tá»«ng dĂ²ng:
        //   1) `VieName` rá»—ng â‡’ `Ser_Mst_Part_Import_VieNameNotEmty`; `Price` rá»—ng â‡’ `..._PriceNotEmty`.
        //   2) đŸ”´ GUARD Ă‚M THáº¦M: náº¿u `PartCode` tá»“n táº¡i trong `TST_Mst_Part` (phá»¥ tĂ¹ng TST) thĂ¬ SKIP Háº²N dĂ²ng Ä‘Ă³ â€” comment
        //      nguá»“n "Náº¿u mĂ£ pt lĂ  TST thĂ¬ khĂ´ng cho phĂ©p sá»­a giĂ¡ bĂ¡n vĂ  ngĂ y hiá»‡u lá»±c" nhÆ°ng nhĂ¡nh `if` Rá»–NG, KHĂ”NG nĂ©m
        //      lá»—i, KHĂ”NG bĂ¡o cho ngÆ°á»i dĂ¹ng biáº¿t dĂ²ng nĂ o bá»‹ bá» qua â€” import "thĂ nh cĂ´ng" nhÆ°ng thiáº¿u dĂ²ng khĂ´ng dáº¥u váº¿t.
        //   3) CĂ²n láº¡i upsert theo `(PartID, DateEffect)` â€” khá»›p Ä‘Ăºng khoĂ¡ `(PartCode, EffectiveDate)` mĂ  Mini Ä‘Ă£ dĂ¹ng
        //      tá»« #295/#256 cho `POST /api/partprices` Ä‘Æ¡n láº».
        // Fix: Mini tráº£ vá» danh sĂ¡ch dĂ²ng bá»‹ SKIP (kĂ¨m lĂ½ do) Ä‘á»ƒ khĂ´ng láº·p láº¡i lá»—i "im láº·ng" cá»§a nguá»“n.
        app.MapPost("/api/partprices/import", async (List<PartPriceImportRowDto> rows, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var skipped = new List<object>();
            var saved = new List<object>();
            foreach (var row in rows)
            {
                var code = (row.PartCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(row.PartName)) { skipped.Add(new { row.PartCode, reason = "Ser_Mst_Part_Import_VieNameNotEmty" }); continue; }
                if (row.Price is null) { skipped.Add(new { row.PartCode, reason = "Ser_Mst_Part_Import_PriceNotEmty" }); continue; }
                if (string.IsNullOrWhiteSpace(code) || row.EffectiveDate is null)
                { skipped.Add(new { row.PartCode, reason = "Thieu PartCode hoac EffectiveDate" }); continue; }
                var isTst = await db.TstParts.AnyAsync(x => x.OrgId == t.OrgId && x.TSTPartCode == code);
                if (isTst) { skipped.Add(new { row.PartCode, reason = "TST_Mst_Part_HasCode (nguon bo qua am tham, khong sua gia PT TST qua import)" }); continue; }
                var ed = row.EffectiveDate.Value.Date;
                var p = await db.PartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code && x.EffectiveDate == ed);
                var by1179 = (partnerUserCode ?? "system").Trim(); var now1179 = DateTime.Now;
                var isNewPrice1179 = p is null;
                if (p is null) { p = new PartPrice { OrgId = t.OrgId, PartCode = code, EffectiveDate = ed }; db.PartPrices.Add(p); }
                // #1179 SUA BUG THAT: nguon Ser_Mst_PartPrice_Import (BizCarSv.Inventory.cs:891+133-141 tao,
                // +174-177 sua) ghi du 4 cot nhat ky khi tao / IsActive+LogLUDateTime+LogLUBy khi sua â€” port cu
                // chua tung dong cot nao.
                if (isNewPrice1179) { p.CreatedDate = now1179; p.CreatedBy = by1179; }
                p.LogLUDateTime = now1179; p.LogLUBy = by1179;
                p.Price = row.Price.Value; p.Remark = row.Remark; p.IsActive = "1"; p.UpdatedAt = DateTime.Now;
                saved.Add(new { p.PartCode, p.EffectiveDate, p.Price });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { savedCount = saved.Count, skippedCount = skipped.Count, saved, skipped,
                sourceSilentlySkipsTstParts = "Nguon bo qua PHU TUNG TST khong bao loi/khong bao danh sach â€” Mini tra ro skipped[] de khong lap lai" });
        }).RequireAuthorization();


        app.MapGet("/api/stockouts/statusnames", (string? screen) =>
        {
            var key = string.IsNullOrWhiteSpace(screen) ? "stockout" : screen!.Trim().ToLowerInvariant();
            if (!stockOutStatusNamesByScreen.TryGetValue(key, out var map))
                return Results.BadRequest(new { error = "screen pháº£i lĂ  stockout | quote.", screen = key });
            return Results.Ok(new
            {
                screen = key,
                names = map.Select(kv => new { code = kv.Key, name = kv.Value }),
                screens = stockOutStatusNamesByScreen.Keys,
                note = "CĂ¹ng cá»™t Ser_Inv_StockOut.Status, hai mĂ n hai báº£ng nhĂ£n. MĂ n quote diá»…n giáº£i NULL = \"Má»›i táº¡o\" (chÆ°a láº­p phiáº¿u xuáº¥t) vĂ  KHĂ”NG cĂ³ nhĂ£n cho mĂ£ 2.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/stockouts/vocab", () => Results.Ok(new
        {
            stockOutTypes = stockOutTypeNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            statuses = stockOutStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            note = "MĂ£ loáº¡i xuáº¥t NGÆ¯á»¢C trá»±c giĂ¡c: 1 = Xuáº¥t dá»‹ch vá»¥, 2 = Xuáº¥t thÆ°á»ng. MĂ£ tráº¡ng thĂ¡i 0 cĂ³ Value nhÆ°ng khĂ´ng cĂ³ Text á»Ÿ nguá»“n.",
        })).RequireAuthorization();


        // ===== Tá»“n kho theo vá»‹ trĂ­ khi chá»n vá»‹ trĂ­ xuáº¥t kho (FrmStockBalanceQuantity, TCMotor DMSCarSv/Inventory) =====
        // Nguá»“n: `SerStockBalanceQuantityGet` (`BizCarSv.Inventory.Stock.cs:3367`, LIVE qua cáº£ hai cá»•ng WS HTCWSCarSv/
        // TERP.WSCarSv) â€” join `Ser_Inv_StockBalance` + `Ser_Mst_Location` (LocationCode/LocationName) + `Ser_Mst_Part`
        // (PartCode/VieName/Unit/Price/VAT), lá»c `IsActive='1'` + `AvailableQuantity(=InStock-InShipment) > 0`, optional
        // PartID/LocationID. Dialog `FrmStockBalanceQuantity` gá»i hĂ m nĂ y khi táº¡o phiáº¿u xuáº¥t Ä‘á»ƒ ngÆ°á»i dĂ¹ng chá»n vá»‹ trĂ­
        // cá»¥ thá»ƒ láº¥y hĂ ng. Mini CHÆ¯A mĂ´ hĂ¬nh hoĂ¡ `IsActive` trĂªn SerInvStockBalance (báº£ng chá»‰ cĂ³ cá»™t sá»‘ lÆ°á»£ng) â€” bá»
        // filter Ä‘Ă³ lĂ  ÄÆ¡n-giáº£n-hoĂ¡-cĂ³-chá»§-Ä‘Ă­ch (khĂ´ng áº£nh hÆ°á»Ÿng: má»i dĂ²ng seed hiá»‡n táº¡i coi nhÆ° active).
        app.MapGet("/api/stockbalance/available", async (AppDbContext db, ITenantContext t, string? partId, string? locationId) =>
        {
            var q = db.SerInvStockBalances.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(partId)) q = q.Where(x => x.PartID == partId);
            if (!string.IsNullOrWhiteSpace(locationId)) q = q.Where(x => x.LocationID == locationId);
            var rows = await q.AsNoTracking().ToListAsync();
            var partIds = rows.Select(x => x.PartID).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var locCodes = rows.Select(x => x.LocationCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var parts = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && partIds.Contains(x.PartID)).AsNoTracking().ToListAsync();
            var locs = await db.PartLocations.Where(x => x.OrgId == t.OrgId && locCodes.Contains(x.LocationCode)).AsNoTracking().ToListAsync();
            var items = rows.Select(x =>
            {
                var p = parts.FirstOrDefault(pp => pp.PartID == x.PartID);
                var l = locs.FirstOrDefault(ll => ll.LocationCode == x.LocationCode);
                var available = x.InStockQuantity - x.InShipmentQuantity;
                return new
                {
                    x.PartID, x.LocationID, x.LocationCode, LocationName = l?.LocationName,
                    x.InStockQuantity, x.InShipmentQuantity, AvailableQuantity = available,
                    p?.PartCode, PartName = p?.PartName, p?.Unit, p?.Price, p?.VAT,
                };
            }).Where(x => x.AvailableQuantity > 0).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #5905 trace `FrmStockOutSearch` (Views/Services, 448 dĂ²ng) â†’ `InvStockOutService.SerStockOutSearch` (client) â†’
        // biz LIVE `SerStockOutSearch_New20180623` (web, `BizCarSv.Inventory.StockOut.cs:3083`). Bá»™ lá»c nguá»“n: StockOutNo
        // (LIKE, control Ä‘áº·t tĂªn sai `txtRoID` nhÆ°ng gĂ¡n vĂ o tham sá»‘ StockOutNo â€” KHĂ”NG pháº£i lá»c theo RO), StockOutOrderNo
        // (LIKE, qua báº£ng ná»‘i SerStockOutOrderStockOuts), khoáº£ng ngĂ y StockOutTime, 5 checkbox tráº¡ng thĂ¡i gá»™p OR
        // (Pending=1/Executing=2/Finished=3/Adjustment=4/Reject=5 â€” cĂ¹ng bá»™ mĂ£ TConst.Ser_Inv_StockOut Ä‘Ă£ dĂ¹ng á»Ÿ
        // /execute|/post|/reject|/adjust), StockOutType (bá» qua náº¿u ="3"=[Táº¥t cáº£]). Thiáº¿u hoĂ n toĂ n á»Ÿ route cÅ© (chá»‰ cĂ³
        // 1 status Ä‘Æ¡n + warehouse) â€” Ä‘Ă£ vĂ¡ thĂªm, khĂ´ng cáº§n sá»­a entity/Seeder/DTO (chá»‰ Ä‘á»c).
        app.MapGet("/api/stockouts", async (AppDbContext db, ITenantContext t, string? status, string? warehouse,
            string? statuses, string? stockOutNo, string? stockOutOrderNo, string? stockOutType, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.PartStockOuts.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(s => s.Status == status);
            if (!string.IsNullOrWhiteSpace(statuses))
            {
                var list = statuses.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                if (list.Count > 0) q = q.Where(s => list.Contains(s.Status));
            }
            if (!string.IsNullOrWhiteSpace(warehouse)) q = q.Where(s => s.WarehouseCode == warehouse);
            if (!string.IsNullOrWhiteSpace(stockOutNo)) q = q.Where(s => s.StockOutNo.Contains(stockOutNo));
            if (!string.IsNullOrWhiteSpace(stockOutType) && stockOutType != "3") q = q.Where(s => s.StockOutType == stockOutType);
            if (fromDate.HasValue) q = q.Where(s => s.StockOutDate >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(s => s.StockOutDate < toDate.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(stockOutOrderNo))
            {
                var ids = await db.SerStockOutOrderStockOuts.Where(lk => lk.OrgId == t.OrgId
                    && lk.StockOutOrderNo != null && lk.StockOutOrderNo.Contains(stockOutOrderNo))
                    .Select(lk => lk.StockOutId).ToListAsync();
                q = q.Where(s => ids.Contains(s.Id));
            }
            var items = await q.OrderByDescending(s => s.Id).Take(500).Select(s => new
            {
                s.StockOutNo, s.StockOutDate, s.StockOutType, s.WarehouseCode, s.Reason, s.Status, s.PostedAt, s.DealerCode, s.CusID, s.Description, s.TwinSrcId,   // #377
                // #264: cá»™t bá»• sung (Â§12)
                s.StockOutTypeText, s.StatusText, s.UserCode,      // #292 Â§12
                s.TruckNo, s.DriverName, s.DriverID, s.DrivingLicense,
                s.AdjustmentBy, s.AdjustmentDate, s.AdjustmentNote, s.OldStockOutID, s.OldStockOutNo,
                s.LogLUDateTime, s.LogLUBy,
                s.RejectReason, s.RejectedBy, s.RejectedAt, s.FlagSyncVeloca, s.SyncVelocaDTime, s.StockOutDateTime,
                s.CreatedAt, s.CreatedDate, s.CreatedBy,   // #1433 Â§12
                lines = db.PartStockOutLines.Count(l => l.OrgId == t.OrgId && l.StockOutId == s.Id),
                totalPrice = db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && l.StockOutId == s.Id).Sum(l => (decimal?)l.TotalPrice) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/stockouts", async (StockOutDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.WarehouseCode)) return Results.BadRequest(new { error = "Cáº§n WarehouseCode." });
            // `CheckStockOutFieldEmpty` (BizCarSv.Inventory.StockOut.cs, gá»i tá»« SerStockOutCreate :615), theo thá»© tá»± nguá»“n:
            // StockOutNo (Mini tá»± sinh) â†’ StockOutType â†’ DealerCode â†’ StockOutDate â†’ StaffID (= UserCode). TrÆ°á»›c Ä‘Ă¢y thiáº¿u cáº£ 4 guard
            // (dealer rá»—ng cĂ²n sinh sá»‘ phiáº¿u "PX--yymmdd-001").
            if (string.IsNullOrWhiteSpace(dto.StockOutType)) return Results.BadRequest(new { error = "ChÆ°a chá»n loáº¡i phiáº¿u xuáº¥t.", code = "Ser_Inv_StockOut_StockOutTypeEmpty" });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½.", code = "Ser_Inv_StockOut_DealerEmpty" });
            if (dto.StockOutDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y xuáº¥t kho.", code = "Ser_Inv_StockOut_StockOutDateEmpty" });
            if (string.IsNullOrWhiteSpace(dto.UserCode)) return Results.BadRequest(new { error = "ChÆ°a cĂ³ nhĂ¢n viĂªn xuáº¥t kho.", code = "Ser_Inv_StockOut_StaffIDEmpty" });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode) && l.Quantity > 0).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 dĂ²ng phá»¥ tĂ¹ng (PartCode + Quantity > 0).", code = "Ser_Inv_StockOut_StockOutDetailEmpty" });
            // #415 sá»‘ phiáº¿u xuáº¥t theo nguá»“n InvStockOutService.GenerateStockOutNo: "PX-" + DealerCode + "-" + yyMMdd + "-" + NNN (Ä‘áº¿m theo ngĂ y,
            //   theo Ä‘áº¡i lĂ½). Port cÅ© "SO"+yyMMddHHmmss TRĂ™NG khi táº¡o 2 phiáº¿u cĂ¹ng giĂ¢y â‡’ /post|/reject theo sá»‘ chá»n nháº§m phiáº¿u.
            var soDealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var soPat = CmSeq.Pattern("PX-", soDealer);
            var no = CmSeq.Next(await db.PartStockOuts.Where(x => x.OrgId == t.OrgId && x.StockOutNo.StartsWith(soPat)).Select(x => x.StockOutNo).ToListAsync(), soPat);
            var h = new PartStockOut
            {
                OrgId = t.OrgId, StockOutNo = no, StockOutDate = dto.StockOutDate ?? DateTime.Now,
                StockOutType = dto.StockOutType, WarehouseCode = dto.WarehouseCode.Trim().ToUpperInvariant(),
                Reason = dto.Reason, Status = "1",
                // #264: nhĂ£n lÆ°u kĂ¨m mĂ£, Ä‘Ăºng nhÆ° nguá»“n (StatusText / StockOutTypeText).
                StatusText = stockOutStatusNames.TryGetValue("1", out var st1) ? st1 : null,
                StockOutTypeText = dto.StockOutType is not null && stockOutTypeNames.TryGetValue(dto.StockOutType, out var tn) ? tn : null,
                UserCode = dto.UserCode, CusID = dto.CusID, DealerCode = dto.DealerCode,
                TruckNo = dto.TruckNo, DriverName = dto.DriverName, DriverID = dto.DriverID,
                DrivingLicense = dto.DrivingLicense, Description = dto.Description,   // #377 (master)
                // #1112 ÄĂNH CHĂNH #1087 (SAI): #1087 tuyĂªn bá»‘ CreatedBy/LogLUBy "cĂ¹ng actor vá»›i UserCode" â€” SAI, Ä‘Ă£
                // KHĂ”NG verify ká»¹. Äá»c láº¡i nguá»“n SerStockOutCreate (StockOut.cs:520) xĂ¡c nháº­n `UserCode = strStaffID`
                // (tham sá»‘ RIĂNG) trong khi `CreatedBy`/`LogLUBy` = `strPartnerUserCode` (actor server) â€” HAI biáº¿n
                // khĂ¡c nhau hoĂ n toĂ n, khĂ´ng pháº£i "cĂ¹ng actor".
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                CreatedDate = DateTime.Now, CreatedBy = (partnerUserCode ?? "system").Trim(),
            };
            // đŸ”´ #304: nguá»“n Ä‘áº·t `FlagSyncVeloca = Flag.Inactive` **ngay khi táº¡o** (4 chá»—, cáº£ DB Ä‘áº¡i lĂ½ láº«n DB kho)
            //   â‡’ phiáº¿u má»›i luĂ´n á»Ÿ tráº¡ng thĂ¡i "chÆ°a Ä‘á»“ng bá»™ Veloca". Máº·c Ä‘á»‹nh entity Ä‘Ă£ lĂ  "0", ghi rĂµ cho khá»i lá»‡ch.
            h.FlagSyncVeloca = "0";
            // đŸ”´ #304 LUáº¬T GIá»œ XUáº¤T KHO (`StockOut.cs:2207-2216`): `StockOutDateTime` = ngĂ y xuáº¥t + **giá» hiá»‡n táº¡i**
            //   Náº¾U ngĂ y xuáº¥t lĂ  HĂ”M NAY; ngÆ°á»£c láº¡i lĂ  **00:00:00**. Phiáº¿u lĂ¹i ngĂ y khĂ´ng Ä‘Æ°á»£c mang giá» cá»§a lĂºc nháº­p.
            //   â ï¸ Luáº­t nĂ y chá»‰ cĂ²n trong `SerStockOutUpdate_New20240115` â€” báº£n **CHáº¾T** (WS gá»i báº£n tráº§n).
            //     Port vĂ o Ä‘Ă¢y vĂ¬ nĂ³ lĂ  quy táº¯c dá»¯ liá»‡u há»£p lĂ½ vĂ  `StockOutDateTime` Ä‘Æ°á»£c dĂ¹ng Ä‘á»ƒ tĂ­nh giĂ¡ vá»‘n
            //     bĂ¬nh quĂ¢n (`GetAverageCost(..., StockOutDateTime)`) láº«n Ä‘á»ƒ Ä‘áº©y Veloca. **Khai rĂµ lĂ  má»Ÿ rá»™ng**,
            //     khĂ´ng pháº£i trĂ­ch tá»« Ä‘Æ°á»ng cháº¡y LIVE.
            h.StockOutDateTime = h.StockOutDate.Date == DateTime.Now.Date
                ? DateTime.Now
                : h.StockOutDate.Date;
            db.PartStockOuts.Add(h); await db.SaveChangesAsync();

            // đŸ”´ #294: nguá»“n `SerStockOutCreate` (`StockOut.cs:540`) gá»i `SerStockOutOrderStockOutCreate` â‡’ khi phiáº¿u
            //   xuáº¥t Ä‘Æ°á»£c táº¡o **Tá»ª Má»˜T Lá»†NH XUáº¤T**, ghi má»™t dĂ²ng vĂ o báº£ng ná»‘i. Quan há»‡ NHIá»€U-NHIá»€U: má»™t lá»‡nh cĂ³ thá»ƒ
            //   sinh nhiá»u phiáº¿u (giao nhiá»u Ä‘á»£t). Nguá»“n lÆ°u Cáº¢ khoĂ¡ láº«n Sá» cá»§a hai phĂ­a.
            long? stockOutOrderId428 = null; string? stockOutOrderNo428 = null;
            if (!string.IsNullOrWhiteSpace(dto.StockOutOrderNo))
            {
                var soNo = dto.StockOutOrderNo!.Trim().ToUpperInvariant();
                var soo = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutOrderNo == soNo);
                if (soo is null) return Results.BadRequest(new { error = "KhĂ´ng tĂ¬m tháº¥y lá»‡nh xuáº¥t kho: " + soNo });
                db.SerStockOutOrderStockOuts.Add(new SerStockOutOrderStockOut
                {
                    OrgId = t.OrgId,
                    StockOutOrderId = soo.Id, StockOutOrderNo = soo.StockOutOrderNo,
                    StockOutId = h.Id, StockOutNo = h.StockOutNo,
                    // #1112: SerStockOutOrderStockOutCreate (StockOut.cs:6386) ghi LogLUBy = strPartnerUserCode.
                    LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                });
                await db.SaveChangesAsync();
                stockOutOrderId428 = soo.Id; stockOutOrderNo428 = soo.StockOutOrderNo;   // #428 ghi xuá»‘ng Tá»ªNG dĂ²ng, khĂ´ng chá»‰ báº£ng ná»‘i
            }
            // #428: `SerStockOutDetailCreate` (StockOut.cs:5375) chá»¥p Price/VAT tá»« `Ser_MST_Part` táº¡i lĂºc táº¡o â€”
            //   KHĂC `Price`/`VAT` client gá»­i cho tá»«ng dĂ²ng (xem chĂº thĂ­ch entity `PartPrice`/`PartVAT`).
            var partCodes428 = lines.Select(l => l.PartCode.Trim().ToUpperInvariant()).Distinct().ToList();
            var partSnap428 = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId && partCodes428.Contains(p.PartCode))
                .Select(p => new { p.PartCode, p.PartID, p.Price, p.VAT }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());
            var nowLine428 = DateTime.Now; var whoLine428 = (partnerUserCode ?? "system").Trim();
            foreach (var l in lines)
            {
                var code428 = l.PartCode.Trim().ToUpperInvariant();
                partSnap428.TryGetValue(code428, out var snap428);
                // #377 TotalPrice = Quantity * Price * (1 + VAT*0.01) â€” thĂ nh tiá»n dĂ²ng xuáº¥t theo nguá»“n.
                db.PartStockOutLines.Add(new PartStockOutLine { OrgId = t.OrgId, StockOutId = h.Id, PartCode = l.PartCode.Trim().ToUpperInvariant(), PartName = l.PartName, Location = l.Location, Quantity = l.Quantity,
                    // #428 Â§12: PartID/DealerCode (#1541) + 7 cá»™t `Ser_Inv_StockOutDetail` chÆ°a tá»«ng ghi.
                    PartID = snap428?.PartID, DealerCode = h.DealerCode,
                    StockOutOrderID = stockOutOrderId428, StockOutOrderNo = stockOutOrderNo428,
                    PlanLocationID = l.PlanLocationID, ActualLocationID = l.ActualLocationID, PartPriceId = l.PartPriceId,
                    PartPrice = snap428?.Price ?? 0, PartVAT = snap428?.VAT ?? 0,
                    LogLUDateTime = nowLine428, LogLUBy = whoLine428,
                    Price = l.Price, VAT = l.VAT, UnitCode = l.UnitCode, RoFactor = l.RoFactor, RoPrice = l.RoPrice, TotalPrice = l.Quantity * l.Price * (1 + l.VAT / 100m) });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockOutNo, h.WarehouseCode, lines = lines.Count, status = h.Status });
        }).RequireAuthorization();


        // #294 Tra cĂ¡c phiáº¿u xuáº¥t Ä‘Ă£ sinh ra tá»« Má»˜T lá»‡nh xuáº¥t (quan há»‡ NHIá»€U-NHIá»€U qua báº£ng ná»‘i).
        app.MapGet("/api/stockoutorders/{id:long}/stockouts", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var items = await (from lk in db.SerStockOutOrderStockOuts
                               join so in db.PartStockOuts on lk.StockOutId equals so.Id
                               where lk.OrgId == t.OrgId && so.OrgId == t.OrgId && lk.StockOutOrderId == id
                               orderby lk.Id
                               select new
                               {
                                   lk.StockOutNo, so.Status,
                                   statusName = stockOutStatusNames.ContainsKey(so.Status) ? stockOutStatusNames[so.Status] : null,
                                   so.StockOutDate, lk.LogLUDateTime, lk.LogLUBy,
                               }).ToListAsync();
            return Results.Ok(new { stockOutOrderId = id, orderNo = h.StockOutOrderNo, count = items.Count, items,
                blocksEdit = items.Any(x => x.Status == "1" || x.Status == "2" || x.Status == "3") });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #1529 `SerStockOutOrderStockOutGet` (LIVE, `BizCarSv.Inventory.StockOut.cs:6497`) =====
        // WS: `HTCWSCarSv/WSCarSv.asmx.cs:15327`. Báº£ng ná»‘i `Ser_Inv_StockOutOrderStockOut` (lá»‡nh xuáº¥t â†” phiáº¿u xuáº¥t).
        // 3B: hai cĂ¢y nguá»“n Lá»†CH â€” V20.2023.Release THĂM má»™t dĂ²ng `and soo.StockOutType='1'` trong WHERE.
        //   Port theo cĂ¢y CHUáº¨N V20 (KHĂ”NG cĂ³ dĂ²ng Ä‘Ă³) vĂ  ghi cá» twoTreesDiffer.
        //
        // Nguá»“n: `Ser_Inv_StockOutOrderStockOut sooso` JOIN `Ser_Inv_StockOutOrder soo` on StockOutOrderID
        //   LEFT JOIN `Ser_Inv_StockOut so` on StockOutID; tráº£ `sooso.*` vá»›i 7 bá»™ lá»c BuildClause (list `|`):
        //   soo.DealerCode Â· sooso.StockOutOrderID (Ă—2, hai tham sá»‘ khĂ¡c nhau cĂ¹ng cá»™t) Â· sooso.StockOutOrderNo
        //   Â· soo.ROID Â· sooso.StockOutID Â· sooso.StockOutNo.
        // đŸ”´ Báº¤T Äá»I Xá»¨NG NGUá»’N: hai tham sá»‘ `strStockOutOrderStockOutIDConditionList` vĂ  `strStockOutOrderIDConditionList`
        //   Ä‘á»u lá»c CĂ™NG cá»™t `sooso.StockOutOrderID` â€” dáº¥u váº¿t chĂ©p dĂ²ng. Giá»¯ Ä‘Ăºng (hai tham sá»‘, cĂ¹ng cá»™t).
        // đŸ”´ `LEFT JOIN Ser_Inv_StockOut so` KHĂ”NG cĂ³ Ä‘iá»u kiá»‡n WHERE nĂ o trĂªn `so` â‡’ LEFT cĂ²n sá»‘ng (khĂ´ng dĂ¹ng cá»™t `so`).
        // đŸ“Œ Â§12: entity `SerStockOutOrderStockOut`/`SerStockOutOrder` Ä‘Ă£ Ä‘á»§ cá»™t â€” khĂ´ng thĂªm field má»›i.
        app.MapGet("/api/stockoutorderstockouts", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? stockOutOrderStockOutIdList, string? stockOutOrderIdList,
            string? stockOutOrderNoList, string? roIdList, string? stockOutIdList, string? stockOutNoList) =>
        {
            var qry = from lk in db.SerStockOutOrderStockOuts
                      join soo in db.SerStockOutOrders on lk.StockOutOrderId equals soo.Id
                      where lk.OrgId == t.OrgId && soo.OrgId == t.OrgId
                      select new { lk, soo };
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var v = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.soo.DealerCode != null && v.Contains(x.soo.DealerCode));
            }
            // Hai tham sá»‘ nguá»“n cĂ¹ng lá»c cá»™t sooso.StockOutOrderID (báº¥t Ä‘á»‘i xá»©ng nguá»“n).
            if (!string.IsNullOrWhiteSpace(stockOutOrderStockOutIdList))
            {
                var v = stockOutOrderStockOutIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.lk.StockOutOrderId.ToString()));
            }
            if (!string.IsNullOrWhiteSpace(stockOutOrderIdList))
            {
                var v = stockOutOrderIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.lk.StockOutOrderId.ToString()));
            }
            if (!string.IsNullOrWhiteSpace(stockOutOrderNoList))
            {
                var v = stockOutOrderNoList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.lk.StockOutOrderNo != null && v.Contains(x.lk.StockOutOrderNo));
            }
            if (!string.IsNullOrWhiteSpace(roIdList))
            {
                var v = roIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.soo.RONo != null && v.Contains(x.soo.RONo));
            }
            if (!string.IsNullOrWhiteSpace(stockOutIdList))
            {
                var v = stockOutIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.lk.StockOutId.ToString()));
            }
            if (!string.IsNullOrWhiteSpace(stockOutNoList))
            {
                var v = stockOutNoList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.lk.StockOutNo != null && v.Contains(x.lk.StockOutNo));
            }
            var items = await qry.OrderBy(x => x.lk.Id).Select(x => new
            {
                x.lk.Id, x.lk.StockOutOrderId, x.lk.StockOutOrderNo, x.lk.StockOutId, x.lk.StockOutNo,
                x.lk.LogLUDateTime, x.lk.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1529 = "#1529: SerStockOutOrderStockOutGet â€” BizCarSv.Inventory.StockOut.cs:6497, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:15327",
                twoTreesDiffer = "3B: V20.2023.Release THEM mot dong and soo.StockOutType='1' trong WHERE; port theo cay CHUAN V20 (khong co dong do)",
                twoParamsSameColumn = "strStockOutOrderStockOutIDConditionList va strStockOutOrderIDConditionList deu loc CUNG cot sooso.StockOutOrderID â€” dau vet chep dong, giu dung",
                leftJoinStockOutIsAlive = "LEFT JOIN Ser_Inv_StockOut so KHONG co dieu kien WHERE nao tren so => LEFT con song (khong dung cot so)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #1530 `SerStockOutOrderStockOutGetWH` (LIVE, `BizCarSv.Inventory.StockOut.cs:6653`) =====
        // WS: `HTCWSCarSv/WSCarSv.asmx.cs:15414`. ThĂ¢n SQL GIá»NG Há»†T `SerStockOutOrderStockOutGet` (#1529) â€”
        //   chá»‰ khĂ¡c cháº¡y trĂªn `_dbWH` thay vĂ¬ `_dbDealer`. MiniHTC má»™t CSDL â‡’ cĂ¹ng káº¿t quáº£; giá»¯ hai route riĂªng
        //   Ä‘á»ƒ phá»§ Ä‘á»§ hai WebMethod (bĂ i há»c #560: hai WebMethod riĂªng dĂ¹ thĂ¢n giá»‘ng).
        // 3B: hai cĂ¢y nguá»“n â€” thĂ¢n hĂ m md5 KHá»P sau chuáº©n hoĂ¡ (bebcdd551c6a0822ab5ced58d0ad0d8c).
        app.MapGet("/api/stockoutorderstockouts/wh", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? stockOutOrderStockOutIdList, string? stockOutOrderIdList,
            string? stockOutOrderNoList, string? roIdList, string? stockOutIdList, string? stockOutNoList) =>
        {
            var qry = from lk in db.SerStockOutOrderStockOuts
                      join soo in db.SerStockOutOrders on lk.StockOutOrderId equals soo.Id
                      where lk.OrgId == t.OrgId && soo.OrgId == t.OrgId
                      select new { lk, soo };
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var v = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.soo.DealerCode != null && v.Contains(x.soo.DealerCode));
            }
            if (!string.IsNullOrWhiteSpace(stockOutOrderStockOutIdList))
            {
                var v = stockOutOrderStockOutIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.lk.StockOutOrderId.ToString()));
            }
            if (!string.IsNullOrWhiteSpace(stockOutOrderIdList))
            {
                var v = stockOutOrderIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.lk.StockOutOrderId.ToString()));
            }
            if (!string.IsNullOrWhiteSpace(stockOutOrderNoList))
            {
                var v = stockOutOrderNoList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.lk.StockOutOrderNo != null && v.Contains(x.lk.StockOutOrderNo));
            }
            if (!string.IsNullOrWhiteSpace(roIdList))
            {
                var v = roIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.soo.RONo != null && v.Contains(x.soo.RONo));
            }
            if (!string.IsNullOrWhiteSpace(stockOutIdList))
            {
                var v = stockOutIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.lk.StockOutId.ToString()));
            }
            if (!string.IsNullOrWhiteSpace(stockOutNoList))
            {
                var v = stockOutNoList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.lk.StockOutNo != null && v.Contains(x.lk.StockOutNo));
            }
            var items = await qry.OrderBy(x => x.lk.Id).Select(x => new
            {
                x.lk.Id, x.lk.StockOutOrderId, x.lk.StockOutOrderNo, x.lk.StockOutId, x.lk.StockOutNo,
                x.lk.LogLUDateTime, x.lk.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1530 = "#1530: SerStockOutOrderStockOutGetWH â€” BizCarSv.Inventory.StockOut.cs:6653, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:15414",
                twoTreesMatch = "3B: than ham SerStockOutOrderStockOutGetWH md5 KHOP giua V20 va V20.2023.Release (bebcdd551c6a0822ab5ced58d0ad0d8c)",
                identicalToNonWhTwin = "#560: than SQL GIONG HET SerStockOutOrderStockOutGet (#1529) â€” chi khac chay tren _dbWH; MiniHTC mot CSDL => cung ket qua, giu hai route rieng de phu du hai WebMethod",
            });
        }).RequireAuthorization();


        // #304 Danh sĂ¡ch phiáº¿u xuáº¥t theo tráº¡ng thĂ¡i Ä‘á»“ng bá»™ Veloca.
        // â ï¸ `flagSync` rá»—ng = **Láº¤Y Cáº¢ HAI** (Ä‘Ăºng nguá»“n: `'' = @strFlagSyncVeloca or siso.FlagSyncVeloca = @â€¦`),
        //   KHĂ”NG pháº£i "khĂ´ng lá»c gĂ¬" má»™t cĂ¡ch tĂ¬nh cá» â€” Ä‘Ă³ lĂ  giĂ¡ trá»‹ thá»© ba cĂ³ nghÄ©a.
        app.MapGet("/api/stockouts/veloca-pending", async (AppDbContext db, ITenantContext t,
            string? flagSync, string? dealer) =>
        {
            var qy = db.PartStockOuts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrEmpty(flagSync)) qy = qy.Where(x => x.FlagSyncVeloca == flagSync);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            var rows = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                count = rows.Count,
                note = "flagSync rá»—ng â‡’ láº¥y Cáº¢ Ä‘Ă£ vĂ  chÆ°a Ä‘á»“ng bá»™ (giĂ¡ trá»‹ thá»© ba cĂ³ nghÄ©a cá»§a nguá»“n).",
                items = rows.Select(x => new
                {
                    x.Id, x.StockOutNo, x.DealerCode, x.WarehouseCode, x.Status,
                    x.StockOutDate, x.StockOutDateTime, x.FlagSyncVeloca, x.SyncVelocaDTime,
                    velocaInvCode = VelocaInvCode(velocaDealerInv, x.DealerCode),
                }),
            });
        }).RequireAuthorization();


        // #304 Payload Ä‘áº©y Má»˜T phiáº¿u xuáº¥t sang Veloca (`..._GetByStockOutID_New20240606`).
        app.MapGet("/api/stockouts/{id:long}/veloca-payload", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { stockOutId = id });
            var inv = VelocaInvCode(velocaDealerInv, h.DealerCode);
            var lines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && l.StockOutId == h.Id).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                // ---- Mst_Inventory (Table0) â€” dá»±ng tá»« báº£n Ä‘á»“ gĂµ cá»©ng á»Ÿ trĂªn ----
                inventory = new
                {
                    h.DealerCode,
                    InvCode = inv,
                    InvCodeParent = "I",
                    InvBUCode = "I." + inv,
                    InvBUPattern = "I." + inv + "%",
                    InvLevel = "2",
                    InvName = inv,
                    InvAddress = (string?)null, InvContactName = (string?)null,
                    InvContactPhone = (string?)null, InvContactEmail = (string?)null, Remark = (string?)null,
                    FlagIn_Out = "1", FlagActive = "1",
                },
                // ---- phiáº¿u xuáº¥t ----
                stockOut = new
                {
                    h.Id, h.StockOutNo, h.DealerCode, h.WarehouseCode, h.Status, h.CusID,
                    CreateBy = h.UserCode, ApprBy = h.UserCode,
                    // đŸ”´ hai trÆ°á»ng UTC = giá» Ä‘á»‹a phÆ°Æ¡ng âˆ’ 7 (chá»‰ trá»¥c Veloca/OS)
                    CreateDTimeUTC = VelocaUtc(h.CreatedAt),
                    ApprDTimeUTC = VelocaUtc(h.StockOutDateTime ?? h.StockOutDate),
                    h.FlagSyncVeloca,
                },
                lineCount = lines.Count,
                note = "InvCode gĂµ Cá»¨NG theo Ä‘áº¡i lĂ½ (giáº£i phĂ¡p táº¡m 20240401 cá»§a nguá»“n); Ä‘áº¡i lĂ½ ngoĂ i danh sĂ¡ch â‡’ PTDL.",
            });
        }).RequireAuthorization();


        // #304 ÄĂ¡nh dáº¥u ÄĂƒ Ä‘á»“ng bá»™ (`OSVeloca_Ser_Inv_StockOut_UpdFlagSyncVeloca`).
        app.MapPost("/api/stockouts/{id:long}/veloca-synced", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { stockOutId = id });
            h.FlagSyncVeloca = "1";
            h.SyncVelocaDTime = DateTime.Now;   // #305: #304 quĂªn má»‘c thá»i gian Ä‘i kĂ¨m cá»
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.StockOutNo, h.FlagSyncVeloca, h.SyncVelocaDTime });
        }).RequireAuthorization();


        // ===== đŸ”´ #368 BĂO CĂO Tá»”NG Há»¢P PHIáº¾U XUáº¤T (`#tbl_InvF_InventoryOutCover_*`, 3 táº§ng báº£ng táº¡m) =====
        // Nguá»“n: `BizCarSv.Inventory.StockOut.cs` â€” `_Filter` (tĂ­nh tá»«ng dĂ²ng) â†’ `_GrpBy` (gá»™p) â†’ `_Return`.
        //
        // đŸ”´ Má»˜T DĂ’NG XUáº¤T ÄÆ¯á»¢C Äá»NH GIĂ THEO **HAI CĂCH**, tuá»³ nĂ³ cĂ³ gáº¯n vá»›i lá»‡nh sá»­a chá»¯a hay khĂ´ng:
        //   `case when sisodro.PartID is not null then (sisodro.Factor * sisodro.Price) else sisod.Price end`
        //   â‡’ DĂ²ng gáº¯n RO láº¥y **giĂ¡ tĂ­nh cho KHĂCH** (há»‡ sá»‘ Ă— Ä‘Æ¡n giĂ¡ cá»§a dĂ²ng RO); dĂ²ng khĂ´ng gáº¯n láº¥y
        //     **giĂ¡ trĂªn phiáº¿u kho**. Port thiáº¿u nhĂ¡nh RO â‡’ toĂ n bá»™ pháº§n xuáº¥t cho sá»­a chá»¯a bá»‹ Ä‘á»‹nh giĂ¡ SAI.
        // đŸ”´ `ValVAT` **trá»™n nguá»“n**: lÆ°á»£ng vĂ  giĂ¡ láº¥y tá»« dĂ²ng RO, nhÆ°ng **thuáº¿ suáº¥t váº«n láº¥y `sisod.VAT` cá»§a
        //   dĂ²ng PHIáº¾U KHO** á»Ÿ Cáº¢ HAI nhĂ¡nh. ÄĂ¢y lĂ  chá»§ Ă½ cá»§a nguá»“n, khĂ´ng pháº£i sĂ³t â€” giá»¯ nguyĂªn.
        // đŸ”´ Gá»™p theo `(IF_InvOutNo, ProductCodeRoot)` chá»‰ `Sum` ba cá»™t lÆ°á»£ng/tiá»n; cĂ²n `VAT`, `UPOut`,
        //   `UnitCode` Ä‘Æ°á»£c láº¥y báº±ng **BA `top 1` Äá»˜C Láº¬P, KHĂ”NG `order by`** trĂªn cĂ¹ng khoĂ¡.
        //   â‡’ Náº¿u má»™t mĂ£ hĂ ng trong cĂ¹ng phiáº¿u cĂ³ nhiá»u dĂ²ng khĂ¡c giĂ¡ (Ä‘iá»ƒn hĂ¬nh: má»™t dĂ²ng gáº¯n RO, má»™t dĂ²ng
        //     khĂ´ng), thĂ¬ **`UPOut Ă— Qty` KHĂ”NG báº±ng `ValOutAfterDesc`** â€” vĂ  ba Ă´ Ä‘Ă³ cĂ²n cĂ³ thá»ƒ Ä‘áº¿n tá»« ba
        //     dĂ²ng KHĂC NHAU. KhĂ´ng tá»± "sá»­a cho Ä‘Ăºng": tráº£ kĂ¨m cá» Ä‘á»ƒ ngÆ°á»i Ä‘á»c biáº¿t con sá»‘ nĂ o khĂ´ng táº¥t Ä‘á»‹nh.
        // â ï¸ `ValOutAfterDesc` nghÄ©a lĂ  "sau chiáº¿t kháº¥u" nhÆ°ng **khĂ´ng cĂ³ sá»‘ háº¡ng chiáº¿t kháº¥u nĂ o** trong cĂ´ng
        //   thá»©c, vĂ  `UPOutDesc` = `UPInv` = `0` Ä‘Ă³ng cá»©ng â‡’ tĂªn cá»™t cá»§a má»™t tĂ­nh nÄƒng KHĂ”NG tá»“n táº¡i á»Ÿ Ä‘Ă¢y.
        // â ï¸ `ProductCodeRoot` láº¥y `smp.PartCode` qua **`left join`** master phá»¥ tĂ¹ng: mĂ£ khĂ´ng cĂ³ trong master
        //   â‡’ `NULL`, vĂ  má»i dĂ²ng nhÆ° váº­y **dá»“n chung Má»˜T nhĂ³m NULL**.
        // đŸ“Œ Äá»‘i chiáº¿u 2 mĂ¡y: file md5 `8e73ba77` giá»‘ng há»‡t laptop/150; thÆ° má»¥c `V20` (chá»‰ cĂ³ á»Ÿ laptop)
        //   **khĂ´ng há» cĂ³** bĂ¡o cĂ¡o nĂ y â‡’ tĂ­nh nÄƒng thĂªm vá» sau, khĂ´ng pháº£i báº£n bá»‹ cáº¯t.
        app.MapGet("/api/stockouts/cover", async (AppDbContext db, ITenantContext t, string? nos, DateTime? from, DateTime? to) =>
        {
            var hq = db.PartStockOuts.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(nos))
            {
                var list = nos.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim().ToUpperInvariant()).ToList();
                hq = hq.Where(s => list.Contains(s.StockOutNo));
            }
            if (from is not null) hq = hq.Where(s => s.StockOutDate >= from);
            if (to is not null) hq = hq.Where(s => s.StockOutDate <= to);

            var heads = await hq.Select(s => new { s.Id, s.StockOutNo }).ToListAsync();
            var ids = heads.Select(h => h.Id).ToList();
            var noOf = heads.ToDictionary(h => h.Id, h => h.StockOutNo);

            var raw = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.StockOutId)).AsNoTracking().ToListAsync();

            // --- Táº§ng _Filter: tĂ­nh tá»«ng dĂ²ng, hai cĂ¡ch Ä‘á»‹nh giĂ¡.
            var filt = raw.Select(l =>
            {
                var roLinked = l.RoPrice is not null;                     // tÆ°Æ¡ng á»©ng sisodro.PartID is not null
                var up = roLinked ? (l.RoFactor ?? 0m) * (l.RoPrice ?? 0m) : (l.Price ?? 0m);
                var val = l.Quantity * up;
                var vat = l.VAT;                                    // LUĂ”N láº¥y VAT cá»§a dĂ²ng phiáº¿u kho
                return new
                {
                    ifInvOutNo = noOf[l.StockOutId],
                    productCodeRoot = l.PartCode,
                    qty = l.Quantity, vat, upOut = up,
                    valOutAfterDesc = val, valVAT = val * vat / 100m,
                    unitCode = l.UnitCode, roLinked,
                };
            }).ToList();

            // --- Táº§ng _GrpBy + _Return: gá»™p rá»“i láº¥y VAT/UPOut/UnitCode theo "top 1" (khĂ´ng order by).
            var rows = filt.GroupBy(x => new { x.ifInvOutNo, x.productCodeRoot }).Select(g =>
            {
                var first = g.First();                                    // Ä‘Ăºng nghÄ©a "top 1 khĂ´ng order by"
                var qtySum = g.Sum(x => x.qty);
                var valSum = g.Sum(x => x.valOutAfterDesc);
                var vatSum = g.Sum(x => x.valVAT);
                // Cá»: ba Ă´ "top 1" chá»‰ táº¥t Ä‘á»‹nh khi cáº£ nhĂ³m cĂ¹ng má»™t giĂ¡ trá»‹.
                var upAmbiguous = g.Select(x => x.upOut).Distinct().Count() > 1;
                var vatAmbiguous = g.Select(x => x.vat).Distinct().Count() > 1;
                var unitAmbiguous = g.Select(x => x.unitCode).Distinct().Count() > 1;
                return new
                {
                    g.Key.ifInvOutNo, g.Key.productCodeRoot,
                    qty = qtySum,
                    vat = first.vat,
                    upOut = first.upOut,
                    upOutDesc = 0m,                                       // nguá»“n Ä‘Ă³ng cá»©ng 0
                    valOutAfterDesc = valSum,
                    valVAT = vatSum,
                    valOutAfterVAT = valSum + vatSum,
                    unitCode = first.unitCode,
                    upInv = 0m,                                           // nguá»“n Ä‘Ă³ng cá»©ng 0
                    lineCount = g.Count(),
                    // GiĂ¡ trá»™n hai nguá»“n trong CĂ™NG má»™t nhĂ³m â‡’ upOut khĂ´ng Ä‘áº¡i diá»‡n cho cáº£ nhĂ³m.
                    mixedPriceSource = g.Select(x => x.roLinked).Distinct().Count() > 1,
                    ambiguousTop1 = upAmbiguous || vatAmbiguous || unitAmbiguous,
                    unitPriceTimesQty = first.upOut * qtySum,
                };
            }).OrderBy(x => x.ifInvOutNo).ThenBy(x => x.productCodeRoot).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                // Sá»‘ nhĂ³m mĂ  upOut Ă— Qty KHĂ”NG khá»›p tá»•ng tiá»n â€” há»‡ quáº£ trá»±c tiáº¿p cá»§a "top 1" trĂªn nhĂ³m nhiá»u giĂ¡.
                inconsistentUnitPriceRows = rows.Count(x => x.unitPriceTimesQty != x.valOutAfterDesc),
                nullProductCodeRootRows = rows.Count(x => x.productCodeRoot == null),
                top1Note = "VAT / UPOut / UnitCode láº¥y báº±ng ba `top 1` Äá»˜C Láº¬P khĂ´ng `order by` â€” cĂ³ thá»ƒ Ä‘áº¿n tá»« ba dĂ²ng khĂ¡c nhau.",
                valVatNote = "ValVAT trá»™n nguá»“n: lÆ°á»£ng-giĂ¡ theo dĂ²ng RO nhÆ°ng thuáº¿ suáº¥t luĂ´n theo dĂ²ng phiáº¿u kho (Ä‘Ăºng nguá»“n).",
                afterDescNote = "TĂªn `ValOutAfterDesc` nĂ³i \"sau chiáº¿t kháº¥u\" nhÆ°ng cĂ´ng thá»©c KHĂ”NG cĂ³ sá»‘ háº¡ng chiáº¿t kháº¥u; UPOutDesc/UPInv Ä‘Ă³ng cá»©ng 0.",
                nullGroupNote = "ProductCodeRoot láº¥y qua left join master phá»¥ tĂ¹ng â€” mĂ£ láº¡ thĂ nh NULL vĂ  dá»“n chung má»™t nhĂ³m.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/stockouts/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && l.StockOutId == h.Id)
                .Select(l => new { l.PartCode, l.PartName, l.Location, l.Quantity, l.Price, Vat = l.VAT, l.UnitCode, l.RoFactor, l.RoPrice,
                    l.TotalPrice, l.PartID, l.DealerCode,   // #1541 Â§12 â€” cĂ³ trĂªn entity, chÆ°a tá»«ng echo
                    // #428 Â§12 â€” 7 cá»™t `Ser_Inv_StockOutDetail` do `SerStockOutDetailCreate` ghi (StockOut.cs:5375).
                    l.StockOutOrderID, l.StockOutOrderNo, l.PlanLocationID, l.ActualLocationID, l.PartPriceId,
                    l.PartPrice, l.PartVAT, l.LogLUDateTime, l.LogLUBy }).ToListAsync();   // #368 Â§12
            return Results.Ok(new { h.StockOutNo, h.StockOutDate, h.StockOutType, h.WarehouseCode, h.Reason, h.Status, h.PostedAt,
                h.StockOutTypeText, h.StatusText, h.UserCode, h.CusID, h.DealerCode, h.Description,
                h.TruckNo, h.DriverName, h.DriverID, h.DrivingLicense,
                h.AdjustmentBy, h.AdjustmentDate, h.AdjustmentNote, h.OldStockOutID, h.OldStockOutNo,
                h.LogLUDateTime, h.LogLUBy,   // #1394 Â§12
                h.RejectReason, h.RejectedBy, h.RejectedAt, h.FlagSyncVeloca, h.SyncVelocaDTime, h.StockOutDateTime,
                h.CreatedAt, h.CreatedDate, h.CreatedBy,   // #1433 Â§12
                count = lines.Count, lines });
        }).RequireAuthorization();


        // Ghi sá»•: TRá»ª tá»“n PartStock; guard tá»“n khĂ´ng Ä‘á»§ (kiá»ƒm Táº¤T Cáº¢ dĂ²ng trÆ°á»›c khi trá»«)
        // đŸ”´ TIáº¾N HĂ€NH "1"â†’"2" cho phiáº¿u xuáº¥t (`CheckStockOutNotPendingExecuting`, StockOut.cs:5269-5295).
        // ===== đŸ”´ #387 ÄIá»€U CHá»ˆNH PHIáº¾U XUáº¤T theo lá»‡nh xuáº¥t (`FrmStockOutCreateByOrder`) =====
        // TRACE TWIN 4 táº§ng: `FrmStockOutCreateByOrder.cs:1285` â†’ `InvStockOutService.cs:737`
        //   â†’ `WSCarSv.asmx.cs:17468` â†’ `BizCarSv.Inventory.StockOut.cs:7741`
        //   (tĂªn hĂ m sai chĂ­nh táº£ **`Adjusmnet`** thay vĂ¬ `Adjustment` â€” giá»¯ nguyĂªn xuyĂªn suá»‘t cáº£ bá»‘n táº§ng,
        //    grep theo tĂªn Ä‘Ăºng sáº½ KHĂ”NG ra gĂ¬).
        //
        // Äiá»u chá»‰nh **KHĂ”NG sá»­a táº¡i chá»—** mĂ  lĂ  **hai phiáº¿u**:
        //   1. Phiáº¿u CÅ¨ â†’ `Status = '4'` (Äiá»u chá»‰nh) + ghi `AdjustmentBy` / `AdjustmentDate` / `AdjustmentNote`.
        //      Ghi vĂ o **Main + WH**, cĂ²n **Dealer chá»‰ khi cĂ³ giao dá»‹ch** (`bNeedTransaction_Dealer`).
        //   2. Phiáº¿u Má»I Ä‘i qua **HAI bÆ°á»›c tráº¡ng thĂ¡i trong CĂ™NG má»™t lá»i gá»i**:
        //      `Executing ('2')` â†’ `ProcessExecuteStockOut(..., strOldStockOutID, ...)` â†’ `Finished ('3')`
        //      â†’ `ProcessFinishStockOut(...)`.
        //      đŸ”´ Trá»« tá»“n xáº£y ra á»Ÿ bÆ°á»›c **Executing**, vĂ  hĂ m Ä‘Ă³ **nháº­n cáº£ mĂ£ phiáº¿u CÅ¨** â‡’ pháº§n Ä‘Ă£ xuáº¥t cá»§a
        //        phiáº¿u cÅ© Ä‘Æ°á»£c tĂ­nh bĂ¹, khĂ´ng trá»« tá»“n hai láº§n.
        //   3. Ghi báº£ng ná»‘i `Ser_Inv_StockOutOrderStockOut` Ä‘á»ƒ phiáº¿u má»›i gáº¯n vĂ o **cĂ¹ng lá»‡nh xuáº¥t** (#294).
        // â ï¸ BÆ°á»›c 1 `UpdateStockOut` chá»‰ cháº¡y khi `strIsUpdate = '1'`; náº¿u khĂ´ng, phiáº¿u má»›i giá»¯ nguyĂªn ná»™i dung
        //   Ä‘Ă£ táº¡o trÆ°á»›c Ä‘Ă³ â€” tham sá»‘ nĂ y quyáº¿t Ä‘á»‹nh cĂ³ ghi Ä‘Ă¨ Ä‘áº§u + dĂ²ng hay khĂ´ng.
        // ===== đŸ”´ #388 ÄIá»€U CHá»ˆNH PHIáº¾U XUáº¤T **KHĂ”NG theo lá»‡nh** (`FrmStockOutCreateSvAdj`) =====
        // Anh em vá»›i #387 nhÆ°ng lĂ  hĂ m KHĂC: `SerStockOutStatusUpdateToFinishedAdjusmnet` (`:7541`)
        // so vá»›i `â€¦AdjusmnetOrder` (`:7741`). Diff tá»«ng dĂ²ng cho **NÄ‚M** khĂ¡c biá»‡t tháº­t:
        //
        // đŸ”´ 1. **PHáº M VI GHI KHĂC Háº²N**: báº£n nĂ y chá»‰ má»Ÿ giao dá»‹ch trĂªn `_dbMain` vĂ  cĂ³ **Ä‘Ăºng Má»˜T** lá»‡nh
        //      ghi `_dbMain.SaveData("Ser_Inv_StockOut")`. Báº£n #387 ghi **Main + WH + Dealer** (+ báº£ng ná»‘i).
        //      â‡’ Äiá»u chá»‰nh kiá»ƒu nĂ y **DB kho vĂ  DB Ä‘áº¡i lĂ½ KHĂ”NG há» biáº¿t** phiáº¿u Ä‘Ă£ bá»‹ Ä‘iá»u chá»‰nh.
        // đŸ”´ 2. **Bá» Háº²N BÆ¯á»C 'Tiáº¿n hĂ nh'**: Ä‘i tháº³ng `Finished ('3')`, khĂ´ng gá»i `ProcessExecuteStockOut`
        //      â‡’ **khĂ´ng cĂ³ bÆ°á»›c trá»« tá»“n cĂ³ bĂ¹ trá»«** nhÆ° #387; thay vĂ o Ä‘Ă³ gá»i hĂ m háº­u xá»­ lĂ½ RIĂNG
        //      `ProcessFinishStockOutAdjustment` (khĂ¡c `ProcessFinishStockOut` cá»§a báº£n Order).
        // đŸ”´ 3. `UpdateStockOut` gá»i **VĂ” ÄIá»€U KIá»†N** â€” khĂ´ng cĂ³ cá» `strIsUpdate` nhÆ° #387 â‡’ Ä‘áº§u + dĂ²ng
        //      **luĂ´n bá»‹ ghi Ä‘Ă¨** theo dá»¯ liá»‡u gá»­i lĂªn.
        // đŸ”´ 4. **KHĂ”NG ghi báº£ng ná»‘i** `Ser_Inv_StockOutOrderStockOut` (báº£n Order cĂ³).
        // đŸ”´ 5. **SINH ÄÆ N BĂ™**: `ProcessGenerateBackOrder(_dbDealer, â€¦)` â€” ghi vĂ o **DB Ä‘áº¡i lĂ½** trong khi
        //      giao dá»‹ch **chá»‰ má»Ÿ trĂªn `_dbMain`** â‡’ rollback Main **khĂ´ng cuá»‘n theo** Ä‘Æ¡n bĂ¹ Ä‘Ă£ sinh.
        //      â ï¸ Ngay táº¡i dĂ²ng Ä‘Ă³ nguá»“n tá»± ghi chĂº `// check láº¡i` â€” chĂ­nh tĂ¡c giáº£ cÅ©ng nghi ngá».
        //      Sau Ä‘Ă³ `ProcessFinishOrderByStockOut` Ä‘Ă³ng lá»‡nh.
        //
        // MiniHTC má»™t CSDL â‡’ khĂ´ng tĂ¡i hiá»‡n Ä‘Æ°á»£c (1) vĂ  (5); tráº£ cá» Ä‘á»ƒ khĂ´ng ai tÆ°á»Ÿng port thiáº¿u.
        app.MapPost("/api/stockouts/{no}/adjust-svc", async (string no, StockOutAdjustDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var old = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (old is null) return Results.NotFound(new { no });
            if (old.Status == "4") return Results.BadRequest(new { error = "Phiáº¿u nĂ y Ä‘Ă£ Ä‘Æ°á»£c Ä‘iá»u chá»‰nh trÆ°á»›c Ä‘Ă³." });
            if (old.Status == "5") return Results.BadRequest(new { error = "Phiáº¿u Ä‘Ă£ huá»·, khĂ´ng Ä‘iá»u chá»‰nh Ä‘Æ°á»£c." });

            old.Status = "4";
            old.StatusText = stockOutStatusNames.TryGetValue("4", out var a4) ? a4 : null;
            old.AdjustmentBy = dto.AdjustmentBy;
            old.AdjustmentDate = dto.AdjustmentDate ?? DateTime.Now;
            old.AdjustmentNote = dto.AdjustmentNote;

            var newNo = "PX" + DateTime.Now.ToString("yyMMddHHmmss");
            var neu = new PartStockOut
            {
                OrgId = t.OrgId, StockOutNo = newNo,
                StockOutDate = dto.StockOutDate ?? DateTime.Now,
                StockOutDateTime = dto.StockOutDate ?? DateTime.Now,
                StockOutType = old.StockOutType, WarehouseCode = old.WarehouseCode,
                Reason = dto.Reason ?? old.Reason,
                DealerCode = old.DealerCode, CusID = old.CusID, UserCode = dto.AdjustmentBy ?? old.UserCode,
                Description = dto.Description ?? old.Description,
                DriverName = dto.DriverName ?? old.DriverName, DriverID = dto.DriverID ?? old.DriverID,
                DrivingLicense = dto.DrivingLicense ?? old.DrivingLicense, TruckNo = dto.TruckNo ?? old.TruckNo,
                OldStockOutID = old.Id.ToString(), OldStockOutNo = old.StockOutNo,
                // Äi THáº²NG sang Káº¿t thĂºc â€” báº£n nĂ y khĂ´ng qua "Tiáº¿n hĂ nh".
                Status = "3",
                StatusText = stockOutStatusNames.TryGetValue("3", out var a3) ? a3 : null,
                PostedAt = DateTime.Now,
                // #1111 Sá»¬A BUG THáº¬T: nguá»“n UpdateStockOut (StockOut.cs:1653, gá»i tá»«
                // SerStockOutStatusUpdateToFinishedAdjusmnet) ghi LogLUBy = strPartnerUserCode â€” KHĂC AdjustmentBy
                // (cá»™t nghiá»‡p vá»¥ riĂªng, ghi á»Ÿ dĂ²ng trĂªn cho báº£n ghi CÅ¨). Port cÅ© tĂ¡i dĂ¹ng dto.AdjustmentBy.
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.PartStockOuts.Add(neu);
            await db.SaveChangesAsync();

            // Ghi Ä‘Ă¨ dĂ²ng VĂ” ÄIá»€U KIá»†N (khĂ´ng cĂ³ cá» strIsUpdate nhÆ° #387); thiáº¿u Lines thĂ¬ chĂ©p phiáº¿u cÅ©.
            var srcLines = dto.Lines is { Count: > 0 }
                ? dto.Lines!.Select(l => new PartStockOutLine
                  {
                      OrgId = t.OrgId, StockOutId = neu.Id,
                      PartCode = l.PartCode.Trim().ToUpperInvariant(), PartName = l.PartName,
                      Location = l.Location, Quantity = l.Quantity,
                      Price = l.Price, VAT = l.VAT, UnitCode = l.UnitCode,
                      RoFactor = l.RoFactor, RoPrice = l.RoPrice,
                  }).ToList()
                : (await db.PartStockOutLines.Where(x => x.OrgId == t.OrgId && x.StockOutId == old.Id).AsNoTracking().ToListAsync())
                  .Select(l => new PartStockOutLine
                  {
                      OrgId = t.OrgId, StockOutId = neu.Id,
                      PartCode = l.PartCode, PartName = l.PartName, Location = l.Location, Quantity = l.Quantity,
                      Price = l.Price, VAT = l.VAT, UnitCode = l.UnitCode, RoFactor = l.RoFactor, RoPrice = l.RoPrice,
                  }).ToList();
            db.PartStockOutLines.AddRange(srcLines);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                oldStockOutNo = old.StockOutNo, oldStatus = old.Status,
                newStockOutNo = neu.StockOutNo, newStatus = neu.Status,
                lines = srcLines.Count,
                junctionNotWritten = true,
                junctionNote = "Báº£n KHĂ”NG theo lá»‡nh khĂ´ng ghi báº£ng ná»‘i Ser_Inv_StockOutOrderStockOut (khĂ¡c #387).",
                noExecutingStepNote = "Äi tháº³ng Káº¿t thĂºc (3), khĂ´ng qua Tiáº¿n hĂ nh (2) â‡’ KHĂ”NG cĂ³ bÆ°á»›c trá»« tá»“n cĂ³ bĂ¹ trá»«; "
                    + "nguá»“n dĂ¹ng hĂ m háº­u xá»­ lĂ½ riĂªng ProcessFinishStockOutAdjustment.",
                mainOnlyWriteNote = "Nguá»“n chá»‰ ghi _dbMain (1 lá»‡nh SaveData) â‡’ DB kho vĂ  DB Ä‘áº¡i lĂ½ KHĂ”NG biáº¿t phiáº¿u Ä‘Ă£ Ä‘iá»u chá»‰nh. "
                    + "MiniHTC má»™t CSDL nĂªn khĂ´ng tĂ¡i hiá»‡n Ä‘Æ°á»£c.",
                backOrderNotModelled = true,
                backOrderNote = "Nguá»“n gá»i ProcessGenerateBackOrder(_dbDealer, â€¦) sinh ÄÆ N BĂ™ ghi vĂ o DB Ä‘áº¡i lĂ½ trong khi "
                    + "giao dá»‹ch chá»‰ má»Ÿ trĂªn _dbMain â‡’ rollback Main KHĂ”NG cuá»‘n theo. Nguá»“n tá»± chĂº `// check láº¡i`.",
                unconditionalOverwriteNote = "UpdateStockOut gá»i vĂ´ Ä‘iá»u kiá»‡n â€” Ä‘áº§u + dĂ²ng LUĂ”N bá»‹ ghi Ä‘Ă¨ (khĂ¡c #387).",
            });
        }).RequireAuthorization();


        app.MapPost("/api/stockouts/{no}/adjust", async (string no, StockOutAdjustDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var old = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (old is null) return Results.NotFound(new { no });
            if (old.Status == "4") return Results.BadRequest(new { error = "Phiáº¿u nĂ y Ä‘Ă£ Ä‘Æ°á»£c Ä‘iá»u chá»‰nh trÆ°á»›c Ä‘Ă³." });
            if (old.Status == "5") return Results.BadRequest(new { error = "Phiáº¿u Ä‘Ă£ huá»·, khĂ´ng Ä‘iá»u chá»‰nh Ä‘Æ°á»£c." });

            // --- BÆ°á»›c 1: khoĂ¡ phiáº¿u CÅ¨ á»Ÿ tráº¡ng thĂ¡i Äiá»u chá»‰nh.
            old.Status = "4";
            old.StatusText = stockOutStatusNames.TryGetValue("4", out var s4) ? s4 : null;
            old.AdjustmentBy = dto.AdjustmentBy;
            old.AdjustmentDate = dto.AdjustmentDate ?? DateTime.Now;
            old.AdjustmentNote = dto.AdjustmentNote;

            // --- BÆ°á»›c 2: phiáº¿u Má»I, trá» ngÆ°á»£c vá» phiáº¿u cÅ©.
            var newNo = "PX" + DateTime.Now.ToString("yyMMddHHmmss");
            var neu = new PartStockOut
            {
                OrgId = t.OrgId, StockOutNo = newNo,
                StockOutDate = dto.StockOutDate ?? DateTime.Now,
                StockOutDateTime = dto.StockOutDate ?? DateTime.Now,
                StockOutType = old.StockOutType, WarehouseCode = old.WarehouseCode,
                Reason = dto.Reason ?? old.Reason,
                DealerCode = old.DealerCode, CusID = old.CusID, UserCode = dto.AdjustmentBy ?? old.UserCode,
                Description = dto.Description ?? old.Description,
                DriverName = dto.DriverName ?? old.DriverName, DriverID = dto.DriverID ?? old.DriverID,
                DrivingLicense = dto.DrivingLicense ?? old.DrivingLicense, TruckNo = dto.TruckNo ?? old.TruckNo,
                OldStockOutID = old.Id.ToString(), OldStockOutNo = old.StockOutNo,
                Status = "1",
                // #1112: UpdateStockOut (StockOut.cs:1653) ghi LogLUBy = strPartnerUserCode, KHAC AdjustmentBy.
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.PartStockOuts.Add(neu);
            await db.SaveChangesAsync();

            // DĂ²ng: nháº­n tá»« DTO náº¿u cĂ³ (tÆ°Æ¡ng á»©ng strIsUpdate = 1), khĂ´ng thĂ¬ CHĂ‰P tá»« phiáº¿u cÅ©.
            var overwriteLines = dto.Lines is { Count: > 0 };
            if (overwriteLines)
            {
                foreach (var l in dto.Lines!)
                    db.PartStockOutLines.Add(new PartStockOutLine
                    {
                        OrgId = t.OrgId, StockOutId = neu.Id,
                        PartCode = l.PartCode.Trim().ToUpperInvariant(), PartName = l.PartName,
                        Location = l.Location, Quantity = l.Quantity,
                        Price = l.Price, VAT = l.VAT, UnitCode = l.UnitCode,
                        RoFactor = l.RoFactor, RoPrice = l.RoPrice,
                    });
            }
            else
            {
                var oldLines = await db.PartStockOutLines.Where(x => x.OrgId == t.OrgId && x.StockOutId == old.Id).AsNoTracking().ToListAsync();
                foreach (var l in oldLines)
                    db.PartStockOutLines.Add(new PartStockOutLine
                    {
                        OrgId = t.OrgId, StockOutId = neu.Id,
                        PartCode = l.PartCode, PartName = l.PartName, Location = l.Location, Quantity = l.Quantity,
                        Price = l.Price, VAT = l.VAT, UnitCode = l.UnitCode, RoFactor = l.RoFactor, RoPrice = l.RoPrice,
                    });
            }

            // --- BÆ°á»›c 3: báº£ng ná»‘i â€” phiáº¿u má»›i gáº¯n vĂ o ÄĂNG cĂ¡c lá»‡nh xuáº¥t cá»§a phiáº¿u cÅ© (#294).
            var links = await db.SerStockOutOrderStockOuts
                .Where(x => x.OrgId == t.OrgId && x.StockOutId == old.Id).AsNoTracking().ToListAsync();
            foreach (var lk in links)
                db.SerStockOutOrderStockOuts.Add(new SerStockOutOrderStockOut
                {
                    OrgId = t.OrgId,
                    StockOutOrderId = lk.StockOutOrderId, StockOutOrderNo = lk.StockOutOrderNo,
                    StockOutId = neu.Id, StockOutNo = neu.StockOutNo,
                    // #1112: SerStockOutOrderStockOutCreate (StockOut.cs:6386) ghi LogLUBy = strPartnerUserCode.
                    LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                });

            // --- Hai bÆ°á»›c tráº¡ng thĂ¡i trong CĂ™NG má»™t lá»i gá»i, Ä‘Ăºng nguá»“n.
            // Nguá»“n Ä‘i QUA "Tiáº¿n hĂ nh" (2) â€” nÆ¡i nĂ³ TRá»ª Tá»’N vĂ  truyá»n mĂ£ phiáº¿u CÅ¨ Ä‘á»ƒ bĂ¹ trá»« â€” rá»“i má»›i
            //   sang "Káº¿t thĂºc" (3). MiniHTC chÆ°a cĂ³ bÆ°á»›c trá»« tá»“n á»Ÿ Ä‘Ă¢y nĂªn chá»‰ Ä‘áº·t tráº¡ng thĂ¡i cuá»‘i;
            //   KHĂ”NG viáº¿t gĂ¡n "2" rá»“i "3" liá»n nhau vĂ¬ Ä‘Ă³ lĂ  dĂ²ng cháº¿t, dá»… khiáº¿n ngÆ°á»i Ä‘á»c tÆ°á»Ÿng cĂ³ hai bÆ°á»›c tháº­t.
            neu.Status = "3";
            neu.StatusText = stockOutStatusNames.TryGetValue("3", out var s3) ? s3 : null;
            neu.PostedAt = DateTime.Now;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                oldStockOutNo = old.StockOutNo, oldStatus = old.Status,
                newStockOutNo = neu.StockOutNo, newStatus = neu.Status,
                linkedOrders = links.Count,
                linesOverwritten = overwriteLines,
                twoStepNote = "Phiáº¿u má»›i Ä‘i qua Tiáº¿n hĂ nh (2) rá»“i Káº¿t thĂºc (3) trong CĂ™NG má»™t lá»i gá»i â€” Ä‘Ăºng nguá»“n.",
                offsetNote = "Nguá»“n trá»« tá»“n á»Ÿ bÆ°á»›c Tiáº¿n hĂ nh vĂ  truyá»n cáº£ mĂ£ phiáº¿u CÅ¨ Ä‘á»ƒ bĂ¹ trá»«, trĂ¡nh trá»« tá»“n hai láº§n.",
                dualWriteNote = "Nguá»“n ghi phiáº¿u cÅ© vĂ o Main + WH, cĂ²n Dealer chá»‰ khi cĂ³ giao dá»‹ch; MiniHTC má»™t CSDL.",
                misspellingNote = "HĂ m nguá»“n tĂªn SerStockOutStatusUpdateToFinishedAdjusmnetOrder â€” sai chĂ­nh táº£ Adjusmnet á»Ÿ Cáº¢ Bá»N táº§ng.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/stockouts/{no}/execute", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            // MĂ£ lá»—i theo SerStockOutStatusUpdate (StockOut.cs:3992-4020): ngoĂ i {1,2} â‡’ NotPendingExecuting; Ä‘ang Tiáº¿n hĂ nh mĂ  Ä‘i tiáº¿p sang "2" â‡’ NotFinished.
            if (h.Status != "1") return Results.BadRequest(new { error = "Chá»‰ chuyá»ƒn Tiáº¿n hĂ nh tá»« phiáº¿u Má»›i táº¡o (1).", code = h.Status == "2" ? "Ser_Inv_StockOut_NotFinished" : "Ser_Inv_StockOut_NotPendingExecuting", status = h.Status });
            h.Status = "2";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockOutNo, status = h.Status, statusName = "Tiáº¿n hĂ nh" });
        }).RequireAuthorization();


        app.MapPost("/api/stockouts/{no}/revert", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "2") return Results.BadRequest(new { error = "Chá»‰ lĂ¹i Ä‘Æ°á»£c phiáº¿u Ä‘ang Tiáº¿n hĂ nh (2).", code = h.Status == "1" ? "Ser_Inv_StockOut_NotExecuting" : "Ser_Inv_StockOut_NotPendingExecuting", status = h.Status });
            h.Status = "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockOutNo, status = h.Status, statusName = "Má»›i táº¡o" });
        }).RequireAuthorization();


        app.MapPost("/api/stockouts/{no}/post", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "2") return Results.BadRequest(new { error = "Chá»‰ káº¿t thĂºc Ä‘Æ°á»£c phiáº¿u Ä‘ang á»Ÿ tráº¡ng thĂ¡i Tiáº¿n hĂ nh (2).", code = h.Status == "1" ? "Ser_Inv_StockOut_NotExecuting" : "Ser_Inv_StockOut_NotPendingExecuting", status = h.Status });
            var lines = await db.PartStockOutLines.AsNoTracking().Where(l => l.OrgId == t.OrgId && l.StockOutId == h.Id).ToListAsync();
            // kiá»ƒm tá»“n Ä‘á»§ trÆ°á»›c
            foreach (var l in lines)
            {
                var loc = l.Location ?? "";
                var stock = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == h.WarehouseCode && x.PartCode == l.PartCode && (x.Location ?? "") == loc);
                var onhand = stock?.OnHand ?? 0;
                if (onhand < l.Quantity)
                    return Results.BadRequest(new { error = $"Tá»“n khĂ´ng Ä‘á»§ cho {l.PartCode}@{loc}: cáº§n {l.Quantity}, cĂ²n {onhand}." });
            }
            // trá»« tá»“n
            foreach (var l in lines)
            {
                var loc = l.Location ?? "";
                var stock = await db.PartStocks.FirstAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == h.WarehouseCode && x.PartCode == l.PartCode && (x.Location ?? "") == loc);
                stock.OnHand -= l.Quantity; stock.UpdatedAt = DateTime.Now;
            }
            // ===== đŸ†đŸ”´đŸ”´đŸ”´ #929 ná»‘i #928 â€” TIĂU THá»¤ lĂ´ `PartInstance` theo FIFO khi phiáº¿u XUáº¤T káº¿t thĂºc =====
            // Nguá»“n: má»—i láº§n xuáº¥t khá»›p má»™t/nhiá»u lĂ´ NHáº¬P theo thá»© tá»± ngĂ y nháº­p cÅ© nháº¥t trÆ°á»›c (FIFO), ghi StockOutID/
            // StockOutNo/DateOut/SOPrice lĂªn Ä‘Ăºng lĂ´ Ä‘Ă³; náº¿u SL xuáº¥t < SL cĂ²n láº¡i cá»§a lĂ´ thĂ¬ lĂ´ bá»‹ TĂCH â€” pháº§n Ä‘Ă£
            // xuáº¥t trá»Ÿ thĂ nh lĂ´ má»›i Ä‘Ă£ tiĂªu thá»¥, pháº§n cĂ²n láº¡i giá»¯ nguyĂªn StockInNo, giáº£m Quantity.
            foreach (var l in lines)
            {
                var need = l.Quantity;
                var lots = await db.PartInstances.AsTracking().Where(x => x.OrgId == t.OrgId && x.PartCode == l.PartCode // vinacore:tracked-write
                    && x.StockOutId == null && x.Quantity > 0)
                    .OrderBy(x => x.DateIn).ToListAsync();
                foreach (var lot in lots)
                {
                    if (need <= 0) break;
                    var take = Math.Min(need, lot.Quantity);
                    if (take == lot.Quantity)
                    {
                        lot.StockOutId = h.Id; lot.StockOutNo = h.StockOutNo; lot.DateOut = DateTime.Now; lot.SOPrice = l.Price;
                    }
                    else
                    {
                        lot.Quantity -= take;   // pháº§n cĂ²n láº¡i váº«n tá»“n kho, chÆ°a xuáº¥t
                        db.PartInstances.Add(new PartInstance
                        {
                            OrgId = t.OrgId, DealerCode = lot.DealerCode, PartCode = lot.PartCode,
                            StockInNo = lot.StockInNo, StockInId = lot.StockInId, LocationID = lot.LocationID,
                            SIPrice = lot.SIPrice, SIVAT = lot.SIVAT, DateIn = lot.DateIn,
                            Quantity = take, StockOutId = h.Id, StockOutNo = h.StockOutNo, DateOut = DateTime.Now, SOPrice = l.Price,
                        });
                    }
                    need -= take;
                }
                // Ná»¢: náº¿u `need > 0` sau vĂ²ng láº·p (khĂ´ng Ä‘á»§ lĂ´ Ä‘á»ƒ khá»›p â€” dá»¯ liá»‡u PartInstance lá»‹ch sá»­ thiáº¿u trÆ°á»›c
                // #928), KHĂ”NG cháº·n phiáº¿u xuáº¥t (nguá»“n khĂ´ng cháº·n theo lĂ´, chá»‰ cháº·n theo tá»•ng tá»“n á»Ÿ vĂ²ng trĂªn).
            }
            // â ï¸ KHĂ”NG gĂ¡n láº¡i StockOutDate: luáº­t "ngĂ y = thá»i Ä‘iá»ƒm duyá»‡t" chá»‰ cĂ³ á»Ÿ phiáº¿u NHáº¬P, nguá»“n phiáº¿u XUáº¤T khĂ´ng cĂ³.
            h.Status = "3"; h.PostedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockOutNo, status = h.Status, statusName = "Káº¿t thĂºc", postedLines = lines.Count });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´đŸ”´đŸ”´ #936 `MigratePartInstance` (LIVE, `StockOut.cs:4602`) â€” NGUá»’N Tá»° VIáº¾T JOB BĂ™ Dá»® LIá»†U CHO ÄĂNG =====
        // Ná»¢ Cá»¦A `Ser_Inv_PartInstance` khĂ´ng ÄĂƒ tá»± nguá»“n thá»«a nháº­n: nguá»“n cĂ³ sáºµn má»™t WS Má»˜T-Láº¦N
        // (`strFunctionName = "SerImpPartInstance"`) quĂ©t phiáº¿u XUáº¤T `Status='3'` chÆ°a cĂ³ `PartInstance` khá»›p
        // (`left join ... where sip.PartInstanceID is null`), rá»“i TIĂU THá»¤ FIFO giá»‘ng há»‡t logic #929 Ä‘á»ƒ láº¥p ngÆ°á»£c.
        // â‡’ XĂ¡c nháº­n: NGUá»’N CÅ¨NG COI ÄĂ‚Y LĂ€ Ná»¢ Cáº¦N BĂ™, khĂ´ng pháº£i "chá»‰ Ă¡p dá»¥ng tá»« nay vá» sau" nhÆ° #928/#929 tá»«ng
        // táº¡m cháº¥p nháº­n (thiáº¿u cÆ¡ sá»Ÿ nguá»“n lĂºc Ä‘Ă³). Giá» cĂ³ cÆ¡ sá»Ÿ â€” cá»•ng bĂ¹ cho Ä‘Ăºng, tĂ¡i dĂ¹ng NGUYĂN logic FIFO/tĂ¡ch
        // lĂ´ cá»§a #929, chá»‰ khĂ¡c pháº¡m vi: quĂ©t NGÆ¯á»¢C toĂ n bá»™ phiáº¿u Káº¿t thĂºc cÅ© thay vĂ¬ Ă¡p cho phiáº¿u má»›i.
        app.MapPost("/api/reports/partinstance-backfill", async (AppDbContext db, ITenantContext t) =>
        {
            var doneOuts = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.StockOutId != null)
                .Select(x => x.StockOutId!.Value).Distinct().ToListAsync();
            var headers = await db.PartStockOuts.Where(h => h.OrgId == t.OrgId && h.Status == "3" && !doneOuts.Contains(h.Id)).ToListAsync();
            var processed = new List<object>();
            var stillShort = new List<object>();
            foreach (var h in headers)
            {
                var lines = await db.PartStockOutLines.AsNoTracking().Where(l => l.OrgId == t.OrgId && l.StockOutId == h.Id).ToListAsync();
                foreach (var l in lines)
                {
                    var need = l.Quantity;
                    var lots = await db.PartInstances.AsTracking().Where(x => x.OrgId == t.OrgId && x.PartCode == l.PartCode // vinacore:tracked-write
                        && x.StockOutId == null && x.Quantity > 0).OrderBy(x => x.DateIn).ToListAsync();
                    foreach (var lot in lots)
                    {
                        if (need <= 0) break;
                        var take = Math.Min(need, lot.Quantity);
                        if (take == lot.Quantity)
                        { lot.StockOutId = h.Id; lot.StockOutNo = h.StockOutNo; lot.DateOut = h.PostedAt ?? h.CreatedAt; lot.SOPrice = l.Price; }
                        else
                        {
                            lot.Quantity -= take;
                            db.PartInstances.Add(new PartInstance
                            {
                                OrgId = t.OrgId, DealerCode = lot.DealerCode, PartCode = lot.PartCode,
                                StockInNo = lot.StockInNo, StockInId = lot.StockInId, LocationID = lot.LocationID,
                                SIPrice = lot.SIPrice, SIVAT = lot.SIVAT, DateIn = lot.DateIn,
                                Quantity = take, StockOutId = h.Id, StockOutNo = h.StockOutNo, DateOut = h.PostedAt ?? h.CreatedAt, SOPrice = l.Price,
                            });
                        }
                        need -= take;
                    }
                    if (need > 0) stillShort.Add(new { h.StockOutNo, l.PartCode, shortBy = need });
                }
                processed.Add(new { h.StockOutNo, lines = lines.Count });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { backfilledCount = processed.Count, processed, stillShort,
                sourcePrecedent = "MigratePartInstance/SerImpPartInstance (StockOut.cs:4602) â€” nguon tu viet job bu du lieu tuong tu, xac nhan day la NO can bu chu khong phai chi ap dung tu nay ve sau" });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #946 `SerImpPartInstance` (LIVE, `BizCarSv.Inventory.Stock.cs:1038`) â€” KĂNH THá»¨ BA GHI TAY VĂ€O LĂ”, CHÆ¯A CĂ“ =====
        // â ï¸ **ÄĂNH CHĂNH #936**: chuá»—i `"SerImpPartInstance"` trong comment #936 chá»‰ lĂ  NHĂƒN LOG ná»™i bá»™ cá»§a
        // `MigratePartInstance` (`StockOut.cs:4602`) â€” nhÆ°ng cĂ³ má»™t `[WebMethod]` THáº¬T tĂªn `SerImpPartInstance`
        // (`Inventory.Stock.cs:1038`) HOĂ€N TOĂ€N KHĂC, LIVE riĂªng (`WSCarSv.asmx.cs:16386`), chÆ°a tá»«ng Ä‘á»™ng tá»›i.
        // Nguá»“n nháº­n DataSet Excel/Ä‘á»‘i tĂ¡c gá»­i báº£ng `Ser_Inv_StockInDetail` â€” GHI TAY TRá»°C TIáº¾P má»™t lĂ´ tá»“n kho,
        // KHĂ”NG qua luá»“ng "táº¡o phiáº¿u Nháº­p rá»“i Tiáº¿n hĂ nh/Káº¿t thĂºc" nhÆ° #928. Guard: `PartCode` pháº£i ACTIVE trong
        // `Ser_Mst_Part` theo ÄĂNG Ä‘áº¡i lĂ½ (`CheckExistPart` â†’ `Ser_Part_NotFound`); `LocationCode` pháº£i ACTIVE trong
        // `Ser_Mst_Location` theo ÄĂNG Ä‘áº¡i lĂ½ (`CheckExistLocation` â†’ `Ser_Location_NotFound`); `Quantity` khĂ´ng Ă¢m
        // (`Ser_Inv_PartInstance_NegativeQuantity`). Ghi tháº³ng má»™t dĂ²ng `Ser_Inv_PartInstance` (RefType=INSTOCK).
        app.MapPost("/api/partinstances/import", async (List<PartInstanceImportRowDto> rows, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var saved = new List<object>();
            var errors = new List<object>();
            foreach (var row in rows)
            {
                var dl = (row.DealerCode ?? "").Trim().ToUpperInvariant();
                var partCode = (row.PartCode ?? "").Trim().ToUpperInvariant();
                var locCode = (row.LocationCode ?? "").Trim().ToUpperInvariant();
                if (row.Quantity < 0) { errors.Add(new { row.PartCode, error = "Ser_Inv_PartInstance_NegativeQuantity" }); continue; }
                var partOk = await db.ServiceParts.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == partCode && x.DealerCode == dl && x.FlagActive == "1");
                if (!partOk) { errors.Add(new { row.PartCode, error = "Ser_Part_NotFound" }); continue; }
                var loc = await db.SerMstLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LocationCode == locCode && x.DealerCode == dl && x.IsActive == "1");
                if (loc is null) { errors.Add(new { row.PartCode, row.LocationCode, error = "Ser_Location_NotFound" }); continue; }
                // #1180 SUA BUG THAT: nguon SerImpPartInstance (BizCarSv.Inventory.Stock.cs:1038+353-356) ghi du 4
                // cot nhat ky khi ghi tay lo ton kho â€” port cu bo sot ca 4 (entity chua tung co cot, da them Â§12).
                var r = new PartInstance
                {
                    OrgId = t.OrgId, DealerCode = dl, PartCode = partCode, LocationID = locCode,
                    StockInNo = row.StockInNo, Status = row.Status, Quantity = row.Quantity, DateIn = row.DateIn,
                    SIPrice = row.SIPrice, SOPrice = row.SOPrice, SIVAT = row.SIVAT,
                    CreatedDate = DateTime.Now, CreatedBy = (partnerUserCode ?? "system").Trim(),
                    LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                };
                db.PartInstances.Add(r);
                // #1186 SUA GAP THAT (khong chi audit-trail): nguon con dong bo dtStockBalance (tang InStockQuantity
                // theo DealerCode+LocationCode+PartID, BizCarSv.Inventory.Stock.cs:1038+445-460) â€” port cu chua tung
                // cham PartStock. Dung StockNo cua vi tri lam WarehouseCode (dung khuon /api/stockins/{no}/post).
                var wh = (loc.StockNo ?? "").Trim().ToUpperInvariant();
                if (wh.Length > 0)
                {
                    var stock = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == wh && x.PartCode == partCode && (x.Location ?? "") == locCode);
                    if (stock is null) { stock = new PartStock { OrgId = t.OrgId, WarehouseCode = wh, PartCode = partCode, Location = locCode, OnHand = 0 }; db.PartStocks.Add(stock); }
                    stock.OnHand += row.Quantity; stock.UpdatedAt = DateTime.Now;
                }
                saved.Add(new { r.PartCode, r.LocationID, r.Quantity, r.StockInNo });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { savedCount = saved.Count, errorCount = errors.Count, saved, errors,
                note = "Ghi tay truc tiep mot lo ton kho (Ser_Inv_StockInDetail -> Ser_Inv_PartInstance), khac han luong tao phieu Nhap roi Tien hanh/Ket thuc cua #928." });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´ #919 `SerStockOutStatusUpdateToFinished02` â€” XUáº¤T ÄIá»€U CHUYá»‚N KHO (LIVE, `StockOut.cs:6475`) =====
        // "Xuáº¥t Ä‘iá»u chuyá»ƒn kho: 1. xuáº¥t kho 2. nháº­p kho" (nguyĂªn vÄƒn comment nguá»“n). Khi káº¿t thĂºc phiáº¿u xuáº¥t LOáº I
        // Ä‘iá»u chuyá»ƒn, nguá»“n tá»± Ä‘á»™ng gá»i `ProcessFinishStockInAdj` (`Stock.cs:3116`) táº¡o NGAY má»™t phiáº¿u NHáº¬P á»
        // TRáº NG THĂI "Káº¿t thĂºc" (khĂ´ng qua bÆ°á»›c Tiáº¿n hĂ nh thá»§ cĂ´ng), `StockInType = StockInAdj ("2")`, copy nguyĂªn
        // cĂ¡c dĂ²ng chi tiáº¿t, ná»‘i láº¡i báº±ng cá»™t `StockOutNo` (Ä‘Ă£ cĂ³ sáºµn trĂªn `PartStockIn` tá»« #264). Port cÅ© (`/post`)
        // chá»‰ trá»« tá»“n kho nguá»“n, chÆ°a tá»«ng táº¡o phiáº¿u nháº­p Ä‘Ă­ch â€” hĂ ng "biáº¿n máº¥t" khá»i há»‡ thá»‘ng thay vĂ¬ sang kho khĂ¡c.
        app.MapPost("/api/stockouts/{no}/finish-transfer", async (string no, StockOutFinishTransferDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "2") return Results.BadRequest(new { error = "Chá»‰ káº¿t thĂºc Ä‘Æ°á»£c phiáº¿u Ä‘ang á»Ÿ tráº¡ng thĂ¡i Tiáº¿n hĂ nh (2)." });
            var destWarehouse = (dto.DestWarehouseCode ?? "").Trim().ToUpperInvariant();
            if (destWarehouse.Length == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n kho Ä‘Ă­ch nháº­n hĂ ng Ä‘iá»u chuyá»ƒn." });
            var lines = await db.PartStockOutLines.AsNoTracking().Where(l => l.OrgId == t.OrgId && l.StockOutId == h.Id).ToListAsync();
            foreach (var l in lines)
            {
                var loc = l.Location ?? "";
                var stock = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == h.WarehouseCode && x.PartCode == l.PartCode && (x.Location ?? "") == loc);
                var onhand = stock?.OnHand ?? 0;
                if (onhand < l.Quantity) return Results.BadRequest(new { error = $"Tá»“n khĂ´ng Ä‘á»§ cho {l.PartCode}@{loc}: cáº§n {l.Quantity}, cĂ²n {onhand}." });
            }
            foreach (var l in lines)
            {
                var loc = l.Location ?? "";
                var stock = await db.PartStocks.FirstAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == h.WarehouseCode && x.PartCode == l.PartCode && (x.Location ?? "") == loc);
                stock.OnHand -= l.Quantity; stock.UpdatedAt = DateTime.Now;
            }
            h.Status = "3"; h.PostedAt = DateTime.Now;

            var now = DateTime.Now;
            // #430 ÄĂNH CHĂNH #919: `ProcessFinishStockInAdj` (Stock.cs:3085) gá»i `CreateStockIn` (StockIn.cs:1618)
            //   vá»›i `strDealerCode` = CHĂNH dealer cá»§a phiáº¿u xuáº¥t nguá»“n (Ä‘iá»u chuyá»ƒn á»Ÿ láº¡i trong cĂ¹ng Ä‘áº¡i lĂ½, chá»‰
            //   Ä‘á»•i kho) + `strDescription` = literal Cá» Äá»NH "Nháº­p cho xuáº¥t Ä‘iá»u chuyá»ƒn:" â€” cáº£ hai bá»‹ bá» sĂ³t.
            var stockIn = new PartStockIn
            {
                OrgId = t.OrgId, StockInNo = "SIADJ" + now.ToString("yyMMddHHmmss"),
                WarehouseCode = destWarehouse, StockInType = "2" /* StockInAdj */, Status = "3" /* Finished ngay, Ä‘Ăºng nguá»“n */,
                StockInDate = now, PostedAt = now, StockOutNo = no,
                DealerCode = h.DealerCode, Description = "Nháº­p cho xuáº¥t Ä‘iá»u chuyá»ƒn:",
            };
            db.PartStockIns.Add(stockIn);
            // #430 Sá»¬A BUG THáº¬T: `stockIn.Id` Ä‘á»c TRÆ¯á»C khi SaveChangesAsync gĂ¡n khoĂ¡ â‡’ luĂ´n báº±ng 0 â‡’ Má»ŒI dĂ²ng nháº­p
            //   táº¡o ra á»Ÿ Ä‘Ă¢y KHĂ”NG BAO GIá»œ ná»‘i Ä‘Æ°á»£c vá»›i header (StockInId=0 â‰  Id tháº­t) â€” phiáº¿u nháº­p Ä‘Ă­ch hiá»‡n ra
            //   nhÆ°ng GET .../lines luĂ´n rá»—ng. Pháº£i lÆ°u header trÆ°á»›c Ä‘á»ƒ cĂ³ ID tháº­t rá»“i má»›i dá»±ng dĂ²ng.
            await db.SaveChangesAsync();
            foreach (var l in lines)
                // #430: `CreateStockIn` â†’ `SerStockInDetailCreate` (StockIn.cs:4535) ghi PartID VĂ” ÄIá»€U KIá»†N cho
                //   má»—i dĂ²ng â€” copy tá»« dĂ²ng xuáº¥t nguá»“n (Ä‘Ă£ cĂ³ `PartID` tá»« #428), trÆ°á»›c Ä‘Ă¢y bá»‹ bá» sĂ³t.
                db.PartStockInLines.Add(new PartStockInLine
                {
                    OrgId = t.OrgId, StockInId = stockIn.Id, PartCode = l.PartCode, PartName = l.PartName,
                    Location = l.Location, Quantity = l.Quantity, Price = l.Price ?? 0, VAT = l.VAT, Unit = l.UnitCode,
                    PartID = l.PartID, DealerCode = h.DealerCode, StockInNo = stockIn.StockInNo,
                });
            foreach (var l in lines)
            {
                var destStock = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == destWarehouse && x.PartCode == l.PartCode && (x.Location ?? "") == (l.Location ?? ""));
                if (destStock is null) { destStock = new PartStock { OrgId = t.OrgId, WarehouseCode = destWarehouse, PartCode = l.PartCode, PartName = l.PartName, Location = l.Location }; db.PartStocks.Add(destStock); }
                destStock.OnHand += l.Quantity; destStock.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockOutNo, status = h.Status, createdStockIn = stockIn.StockInNo, destWarehouse, lines = lines.Count });
        }).RequireAuthorization();


        // Há»§y phiáº¿u xuáº¥t kho (port 1:1 FrmSOReject, TCMotor DMSCarSv/Inventory). Chá»‰ há»§y khi cĂ²n Draft.
        // #291 XOĂ phiáº¿u XUáº¤T â€” cĂ¹ng luáº­t vá»›i phiáº¿u nháº­p (xem chĂº thĂ­ch á»Ÿ `DELETE /api/stockins/{no}`).
        // Guard nguá»“n: `CheckStockOutForDelete` (`StockOut.cs:184`) â€” chá»‰ `Status` âˆˆ { "1", "5" }.
        // #292 Sá»¬A phiáº¿u XUáº¤T â€” thiáº¿t káº¿ guard KHĂC mĂ n nháº­p (xem chĂº thĂ­ch á»Ÿ `PUT /api/stockins/{no}`).
        app.MapPut("/api/stockouts/{no}", async (string no, StockOutUpdateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });

            if (string.IsNullOrWhiteSpace(dto.StockOutNo)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ phiáº¿u xuáº¥t.", code = "Ser_Inv_StockOut_StockOutNoEmpty" });
            if (string.IsNullOrWhiteSpace(dto.WarehouseCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n kho." });
            // `CheckStockOutFieldEmpty` cÅ©ng Ä‘Æ°á»£c gá»i trong SerStockOutUpdate (BizCarSv.Inventory.StockOut.cs:1516/1702): Type â†’ Dealer â†’ Date â†’ StaffID.
            // TrÆ°á»›c Ä‘Ă¢y thiáº¿u â‡’ gá»­i thiáº¿u sáº½ GHI ÄĂˆ StockOutType/UserCode thĂ nh null.
            if (string.IsNullOrWhiteSpace(dto.StockOutType)) return Results.BadRequest(new { error = "ChÆ°a chá»n loáº¡i phiáº¿u xuáº¥t.", code = "Ser_Inv_StockOut_StockOutTypeEmpty" });
            if (string.IsNullOrWhiteSpace(dto.DealerCode ?? h.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½.", code = "Ser_Inv_StockOut_DealerEmpty" });
            if (dto.StockOutDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y xuáº¥t kho.", code = "Ser_Inv_StockOut_StockOutDateEmpty" });
            if (string.IsNullOrWhiteSpace(dto.StaffID)) return Results.BadRequest(new { error = "ChÆ°a cĂ³ nhĂ¢n viĂªn xuáº¥t kho.", code = "Ser_Inv_StockOut_StaffIDEmpty" });

            // #1009: guard THáº¬T nhÆ°ng CHá»ˆ cĂ³ á»Ÿ báº£n 150 (V20.2023.Release, má»›i hÆ¡n laptop) â€” Ä‘á»c trá»n
            // `UpdateStockOut` (dbAction-first overload, xĂ¡c nháº­n LIVE qua `SerStockOutUpdate` gá»i `_dbDealer` Ä‘áº§u
            // tiĂªn) trĂªn cáº£ hai mĂ¡y, diff chuáº©n hoĂ¡ lĂ²i ra mĂ¡y 150 CĂ“ THĂM khá»‘i cháº·n sá»­a khi Status hiá»‡n táº¡i lĂ 
            // Finished("3")/Reject("5") â€” laptop KHĂ”NG cĂ³. MĂ¡y 150 lĂ  mĂ¡y dev chĂ­nh â‡’ port theo báº£n má»›i hÆ¡n.
            var cur = (h.Status ?? "").Trim();
            if (cur == "3" || cur == "5")
                return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i phiáº¿u xuáº¥t khĂ´ng há»£p lá»‡ Ä‘á»ƒ sá»­a (Ä‘Ă£ Káº¿t thĂºc/Huá»·).", currentStatus = cur });

            // đŸ”´ KHĂ”NG guard theo Status Má»I. Chá»‰ khi client Gá»¬I Status thĂ¬ má»›i kiá»ƒm â€” vĂ  chá»‰ nháº­n "1"/"5".
            var newStatus = (dto.Status ?? "").Trim();
            // Äá»c láº¡i nguá»“n (V20 :1525 & :1711; V20.2023.Release.V2 :2237): `if (!IsEmpty(strStatus)) CheckStockOutNotPending(strStatus)`, mĂ 
            // `CheckStockOutNotPending` (:167) CHá»ˆ cháº¥p nháº­n `Pending = "1"` (Const.Main.cs:235) â‡’ gá»­i "5" nĂ©m `Ser_Inv_StockOut_NotPending`.
            // Port cÅ© nháº­n cáº£ "5" (nháº§m vá»›i CheckStockOutForDelete) â€” Ä‘Æ°á»ng Huá»· lĂ  POST /reject, khĂ´ng Ä‘i qua PUT.
            if (newStatus.Length > 0 && newStatus != "1")
                return Results.BadRequest(new { error = "Status gá»­i lĂªn chá»‰ Ä‘Æ°á»£c lĂ  Má»›i táº¡o (1).", code = "Ser_Inv_StockOut_NotPending", status = newStatus });

            h.StockOutNo = dto.StockOutNo!.Trim().ToUpperInvariant();
            h.WarehouseCode = dto.WarehouseCode!.Trim().ToUpperInvariant();
            h.StockOutType = dto.StockOutType;
            if (dto.StockOutDate.HasValue) h.StockOutDate = dto.StockOutDate.Value;
            if (newStatus.Length > 0) h.Status = newStatus;      // khĂ´ng gá»­i â‡’ KHĂ”NG Ä‘á»¥ng
            h.Description = dto.Description; h.UserCode = dto.StaffID;
            h.DriverName = dto.DriverName; h.DrivingLicense = dto.DrivingLicense;
            h.DriverID = dto.DriverID; h.TruckNo = dto.TruckNo; h.CusID = dto.CusID;
            // #1009: nguá»“n (`UpdateStockOut`) GHI + ÄÆ¯A VĂ€O `alColumnEffective` cáº£ `DealerCode` â€” port cÅ© (PUT)
            // chÆ°a tá»«ng Ä‘á»c trÆ°á»ng nĂ y dĂ¹ POST Ä‘Ă£ ghi lĂºc táº¡o (#264) vĂ  entity Ä‘Ă£ cĂ³ sáºµn cá»™t.
            if (dto.DealerCode != null) h.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            h.AdjustmentBy = dto.AdjustmentBy; h.AdjustmentDate = dto.AdjustmentDate; h.AdjustmentNote = dto.AdjustmentNote;
            h.OldStockOutID = string.IsNullOrWhiteSpace(dto.OldStockOutID) ? null : dto.OldStockOutID!.Trim();
            // #1152: UpdateStockOut (StockOut.cs:1653, overload dbAction-first, LIVE qua SerStockOutUpdate) ghi
            // LogLUDateTime/LogLUBy = strPartnerUserCode trong CUNG alColumnEffective â€” port cu bo sot 2 cot nay.
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = (partnerUserCode ?? "system").Trim();

            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockOutNo, status = h.Status, statusChanged = newStatus.Length > 0 });
        }).RequireAuthorization();


        app.MapDelete("/api/stockouts/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });

            if (h.Status != "1" && h.Status != "5")
                return Results.BadRequest(new { error = "Chá»‰ xoĂ¡ Ä‘Æ°á»£c phiáº¿u xuáº¥t á»Ÿ tráº¡ng thĂ¡i Má»›i táº¡o (1) hoáº·c Huá»· (5).",
                    code = "Ser_Inv_StockOut_NotDelete",   // CheckStockOutForDelete (StockOut.cs:184)
                    status = h.Status, statusName = stockOutStatusNames.TryGetValue(h.Status ?? "", out var sn) ? sn : null });

            string? warn = null;
            if (!string.IsNullOrWhiteSpace(h.OldStockOutID))
            {
                var oldExists = await db.PartStockOuts.AnyAsync(x => x.OrgId == t.OrgId && x.StockOutNo == h.OldStockOutID);
                if (!oldExists) warn = "KhĂ´ng tĂ¬m tháº¥y phiáº¿u xuáº¥t gá»‘c " + h.OldStockOutID + " mĂ  phiáº¿u nĂ y Ä‘iá»u chá»‰nh.";
            }

            var lines = await db.PartStockOutLines.Where(x => x.OrgId == t.OrgId && x.StockOutId == h.Id).ToListAsync();
            db.PartStockOutLines.RemoveRange(lines);
            db.PartStockOuts.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { stockOutNo = no, deletedLines = lines.Count, warning = warn });
        }).RequireAuthorization();


        app.MapPost("/api/stockouts/{no}/reject", async (string no, StockRejectDto dto, AppDbContext db, ITenantContext t, HttpContext http) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(dto.Reason)) return Results.BadRequest(new { error = "Báº¡n chÆ°a nháº­p lĂ½ do há»§y phiáº¿u xuáº¥t." });
            // `SerStockOutReject` (StockOut.cs:5688): phiáº¿u Ä‘Ă£ Huá»· ("5") â‡’ `Ser_Inv_StockOut_RejectCurrent`. ÄĂ¢y lĂ  guard DUY NHáº¤T cá»§a nguá»“n (má»i tráº¡ng thĂ¡i khĂ¡c Ä‘á»u huá»· Ä‘Æ°á»£c).
            if (h.Status == "5")
                return Results.BadRequest(new { error = "Phiáº¿u xuáº¥t Ä‘Ă£ á»Ÿ tráº¡ng thĂ¡i Huá»·.", code = "Ser_Inv_StockOut_RejectCurrent", stockOutNo = h.StockOutNo, status = h.Status });
            var who = http.User.Identity?.Name ?? http.User.FindFirst("email")?.Value ?? "system";
            // HoĂ n tá»“n/lĂ´ â€” nguá»“n StockOut.cs:5731-5877. Má»—i dĂ²ng chi tiáº¿t: láº¥y cĂ¡c lĂ´ PartInstance Ä‘Ă£ gĂ¡n cho phiáº¿u nĂ y (OUTSTOCK â‰™ StockOutId = h.Id).
            //  â€¢ Náº¿u cĂ²n máº£nh lĂ´ cĂ¹ng (Part, StockIn, Location) chÆ°a xuáº¥t (INSTOCK) â‡’ lĂ´ Ä‘Ă£ xuáº¥t bá»‹ Ä‘Ă¡nh REJECT ("5") vĂ  SL cá»§a nĂ³ cá»™ng ngÆ°á»£c vĂ o máº£nh INSTOCK (gá»™p láº¡i lĂ´ Ä‘Ă£ tĂ¡ch).
            //  â€¢ NgÆ°á»£c láº¡i â‡’ tráº£ lĂ´ vá» INSTOCK: xoĂ¡ StockOutId/StockOutNo/DateOut, SOPrice = 0.
            //  â€¢ CĂ³ Ă­t nháº¥t má»™t lĂ´ Ä‘Æ°á»£c xá»­ lĂ½ â‡’ tá»“n (kho, mĂ£, vá»‹ trĂ­) += SL cáº£ dĂ²ng (dQtyTotal). Phiáº¿u chÆ°a Káº¿t thĂºc khĂ´ng cĂ³ lĂ´ â‡’ KHĂ”NG hoĂ n tá»“n (Ä‘Ăºng nguá»“n).
            // â ï¸ Mini khá»›p lĂ´ theo PartCode + StockOutId (khĂ´ng theo vá»‹ trĂ­) vĂ¬ /post cÅ©ng FIFO khĂ´ng lá»c vá»‹ trĂ­; nguá»“n lá»c thĂªm LocationID/DealerCode.
            var rejNow = DateTime.Now;
            var rejLines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && l.StockOutId == h.Id).ToListAsync();
            var restored = new List<object>();
            foreach (var l in rejLines)
            {
                var outLots = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.StockOutId == h.Id && x.PartCode == l.PartCode && x.Status != "5").ToListAsync();
                if (outLots.Count == 0) continue;
                foreach (var lot in outLots)
                {
                    var back = await db.PartInstances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id != lot.Id && x.PartCode == lot.PartCode
                        && x.StockInId == lot.StockInId && x.LocationID == lot.LocationID && x.StockOutId == null && x.Status != "5");
                    if (back is not null)
                    {
                        back.Quantity += lot.Quantity; back.LogLUDateTime = rejNow; back.LogLUBy = who;
                        lot.Status = "5";
                    }
                    else
                    {
                        lot.StockOutId = null; lot.StockOutNo = null; lot.DateOut = null; lot.SOPrice = 0;
                    }
                }
                var rLoc = l.Location ?? "";
                var rStock = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == h.WarehouseCode && x.PartCode == l.PartCode && (x.Location ?? "") == rLoc);
                if (rStock is null) { rStock = new PartStock { OrgId = t.OrgId, WarehouseCode = h.WarehouseCode, PartCode = l.PartCode, Location = rLoc, OnHand = 0 }; db.PartStocks.Add(rStock); }
                rStock.OnHand += l.Quantity; rStock.UpdatedAt = rejNow;
                restored.Add(new { l.PartCode, location = rLoc, qty = l.Quantity, lots = outLots.Count });
            }
            h.Status = "5"; h.RejectReason = dto.Reason!.Trim(); h.RejectedBy = who; h.RejectedAt = DateTime.Now;
            // #1151: nguá»“n SerStockOutReject (StockOut.cs:5619-5719) ghi LogLUDateTime/LogLUBy = strPartnerUserCode
            // trong CĂ™NG alColumnEffective vá»›i Status/RejectBy â€” port cÅ© hoĂ n toĂ n bá» sĂ³t 2 cá»™t nháº­t kĂ½.
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockOutNo, status = h.Status, restored });
        }).RequireAuthorization();


        app.MapGet("/api/stockins/vocab", () => Results.Ok(new
        {
            statuses = stockInStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            note = "Phiáº¿u NHáº¬P khĂ´ng cĂ³ mĂ£ \"0\" (phiáº¿u XUáº¤T thĂ¬ cĂ³, xem /api/stockouts/vocab).",
        })).RequireAuthorization();


        // #5906 trace `FrmStockInSearch` (Views/Inventory, 311 dĂ²ng) â†’ `InvStockInService.StockInSearch` (client) â†’
        // biz LIVE (web). Bá»™ lá»c nguá»“n: StockInNo (LIKE), SupplierID (=), khoáº£ng ngĂ y StockInTime, OrderPartNo (LIKE),
        // 5 checkbox tráº¡ng thĂ¡i gá»™p OR (cĂ¹ng bá»™ mĂ£ 1..5 nhÆ° `/api/stockouts`, #5905). Route cÅ© chá»‰ cĂ³ status Ä‘Æ¡n +
        // warehouse â€” vĂ¡ thĂªm cĂ¹ng cĂ¡ch, khĂ´ng cáº§n sá»­a entity/Seeder/DTO (chá»‰ Ä‘á»c).
        app.MapGet("/api/stockins", async (AppDbContext db, ITenantContext t, string? status, string? warehouse,
            string? statuses, string? stockInNo, string? supplierId, string? orderPartNo, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.PartStockIns.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(s => s.Status == status);
            if (!string.IsNullOrWhiteSpace(statuses))
            {
                var list = statuses.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                if (list.Count > 0) q = q.Where(s => list.Contains(s.Status));
            }
            if (!string.IsNullOrWhiteSpace(warehouse)) q = q.Where(s => s.WarehouseCode == warehouse);
            if (!string.IsNullOrWhiteSpace(stockInNo)) q = q.Where(s => s.StockInNo.Contains(stockInNo));
            if (!string.IsNullOrWhiteSpace(supplierId)) q = q.Where(s => s.SupplierID == supplierId);
            if (!string.IsNullOrWhiteSpace(orderPartNo)) q = q.Where(s => s.OrderPartNo != null && s.OrderPartNo.Contains(orderPartNo));
            if (fromDate.HasValue) q = q.Where(s => s.StockInDate >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(s => s.StockInDate < toDate.Value.Date.AddDays(1));
            var items = await q.OrderByDescending(s => s.Id).Take(500).Select(s => new
            {
                s.StockInNo, s.StockInDate, s.StockInType, s.WarehouseCode, s.Staff, s.Status, s.PostedAt, s.DealerCode, s.SupplierID, s.Description, s.TwinSrcId,   // #377
                s.OrderPartId,   // #411
                // #265 Â§12: cá»™t bá»• sung cĂ³ máº·t á»Ÿ Cáº¢ GET láº«n POST
                s.StockInID, s.StatusText, s.UserCode,
                s.DriverName, s.DrivingLicense, s.DriverID, s.TruckNo, s.StockOutNo,
                s.IsAdjustment, s.AdjustmentBy, s.AdjustmentDate, s.AdjustmentNote, s.OldStockInID,
                s.OrderPartNo, s.FlagOrderNCC,
                s.TSTRequestNo, s.BillNo,
                s.CreatedAt, s.RejectReason, s.RejectedBy, s.RejectedAt, s.FlagSyncVeloca, s.SyncVelocaDTime,
                s.CreatedDate, s.CreatedBy, s.LogLUDateTime, s.LogLUBy,   // #1432 Â§12
                lines = db.PartStockInLines.Count(l => l.OrgId == t.OrgId && l.StockInId == s.Id),
                afterTax = db.PartStockInLines.Where(l => l.OrgId == t.OrgId && l.StockInId == s.Id).Sum(l => (decimal?)l.AfterTax) ?? 0,
                beforeTax = db.PartStockInLines.Where(l => l.OrgId == t.OrgId && l.StockInId == s.Id).Sum(l => (decimal?)l.BeforeTax) ?? 0,
                total = db.PartStockInLines.Where(l => l.OrgId == t.OrgId && l.StockInId == s.Id).Sum(l => (decimal?)(l.Quantity * l.Price)) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/stockins", async (StockInDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // #411 phiáº¿u nháº­p theo Ä‘Æ¡n Ä‘áº·t PT Ä‘áº¡i lĂ½: Ä‘Æ¡n pháº£i tá»“n táº¡i.
            if (dto.OrderPartId is { } opIdIn && !await db.SerPartOrders.AnyAsync(x => x.OrgId == t.OrgId && x.Id == opIdIn))
                return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y Ä‘Æ¡n Ä‘áº·t phá»¥ tĂ¹ng {opIdIn}." });
            if (string.IsNullOrWhiteSpace(dto.WarehouseCode)) return Results.BadRequest(new { error = "Cáº§n WarehouseCode." });
            // `CheckStockInFieldEmpty` (BizCarSv.Inventory.StockIn.cs, gá»i tá»« SerStockInCreate :735), theo thá»© tá»± nguá»“n:
            // StockInNo (Mini tá»± sinh) â†’ SupplierID â†’ StockInType â†’ DealerCode â†’ StockInDate â†’ StaffID (= UserCode, :806 `UserCode = strStaffID`).
            // TrÆ°á»›c Ä‘Ă¢y thiáº¿u cáº£ 5 guard (dealer rá»—ng cĂ²n sinh sá»‘ phiáº¿u "PN--yymmdd-001").
            if (string.IsNullOrWhiteSpace(dto.SupplierID)) return Results.BadRequest(new { error = "ChÆ°a chá»n nhĂ  cung cáº¥p.", code = "Ser_Inv_StockIn_SupplierIDEmpty" });
            if (string.IsNullOrWhiteSpace(dto.StockInType)) return Results.BadRequest(new { error = "ChÆ°a chá»n loáº¡i phiáº¿u nháº­p.", code = "Ser_Inv_StockIn_StockInTypeEmpty" });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½.", code = "Ser_Inv_StockIn_DealerEmpty" });
            if (dto.StockInDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y nháº­p kho.", code = "Ser_Inv_StockIn_StockInDateEmpty" });
            if (string.IsNullOrWhiteSpace(dto.UserCode)) return Results.BadRequest(new { error = "ChÆ°a cĂ³ nhĂ¢n viĂªn nháº­p kho.", code = "Ser_Inv_StockIn_StaffIDEmpty" });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode) && l.Quantity > 0).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 dĂ²ng phá»¥ tĂ¹ng (PartCode + Quantity > 0)." });
            // #415 sá»‘ phiáº¿u nháº­p theo nguá»“n InvStockInService.GenerateStockInNo: "PN-" + DealerCode + "-" + yyMMdd + "-" + NNN.
            //   Port cÅ© "SI"+yyMMddHHmmss TRĂ™NG cĂ¹ng giĂ¢y (phĂ¡t hiá»‡n á»Ÿ #411).
            var siDealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var siPat = CmSeq.Pattern("PN-", siDealer);
            var no = CmSeq.Next(await db.PartStockIns.Where(x => x.OrgId == t.OrgId && x.StockInNo.StartsWith(siPat)).Select(x => x.StockInNo).ToListAsync(), siPat);
            var h = new PartStockIn
            {
                OrgId = t.OrgId, StockInNo = no, StockInDate = dto.StockInDate ?? DateTime.Now,
                StockInType = dto.StockInType, WarehouseCode = dto.WarehouseCode.Trim().ToUpperInvariant(),
                Staff = dto.Staff, Status = "1",
                // #265: nhĂ£n lÆ°u kĂ¨m mĂ£, Ä‘Ăºng nhÆ° nguá»“n (StatusText).
                StatusText = stockInStatusNames.TryGetValue("1", out var si1) ? si1 : null,
                Description = dto.Description, UserCode = dto.UserCode,
                DriverName = dto.DriverName, DrivingLicense = dto.DrivingLicense,
                DriverID = dto.DriverID, TruckNo = dto.TruckNo, StockOutNo = dto.StockOutNo,
                // máº¯t xĂ­ch vá» Ä‘Æ¡n Ä‘áº·t phá»¥ tĂ¹ng (cá»¥m TST)
                OrderPartId = dto.OrderPartId, OrderPartNo = dto.OrderPartNo,
                // đŸ”´ #386 `FlagOrderNCC` lĂ  **Cá»œ DáºªN XUáº¤T**, khĂ´ng nháº­n tá»« client.
                //   Nguá»“n (`BizCarSv.Inventory.StockIn.cs:3540`): `case when sop.OrderPartNo is null then 0 else 1 end`
                //   â‡’ nĂ³ CHá»ˆ tráº£ lá»i 'phiáº¿u nháº­p nĂ y cĂ³ gáº¯n vá»›i Ä‘Æ¡n Ä‘áº·t NCC hay khĂ´ng', suy tháº³ng tá»«
                //     `OrderPartNo`. Nháº­n tá»« DTO cho phĂ©p táº¡o phiáº¿u **khĂ´ng cĂ³ Ä‘Æ¡n Ä‘áº·t mĂ  cá» váº«n báº±ng 1**
                //     (hoáº·c ngÆ°á»£c láº¡i), khiáº¿n cĂ¡c bĂ¡o cĂ¡o lá»c theo cá» nĂ y Ä‘áº¿m sai.
                FlagOrderNCC = string.IsNullOrWhiteSpace(dto.OrderPartNo) ? "0" : "1",
                DealerCode = dto.DealerCode, SupplierID = dto.SupplierID,
                TSTRequestNo = dto.TSTRequestNo, BillNo = dto.BillNo,
            };
            // #305: phiáº¿u nháº­p má»›i luĂ´n á»Ÿ tráº¡ng thĂ¡i CHÆ¯A Ä‘á»“ng bá»™ Veloca (Ä‘á»‘i xá»©ng chiá»u xuáº¥t, #304).
            h.FlagSyncVeloca = "0"; h.SyncVelocaDTime = null;
            // #1086: SerStockInCreate (StockIn.cs:635) ghi du 4 cot nhat ky khi TAO.
            var by1086 = (partnerUserCode ?? "system").Trim(); var now1086 = DateTime.Now;
            h.CreatedDate = now1086; h.CreatedBy = by1086; h.LogLUDateTime = now1086; h.LogLUBy = by1086;
            db.PartStockIns.Add(h); await db.SaveChangesAsync();
            foreach (var l in lines)
                // #429 ÄĂNH CHĂNH #1488: chĂº thĂ­ch nĂ³i ghi StockInNo/DealerCode/PartID/Description nhÆ°ng thĂ¢n hĂ m
                //   CHá»ˆ gĂ¡n PlanLocationID/ActualLocationID/LogLU* â€” bá»‘n cá»™t Ä‘áº§u bá»‹ Bá»A vĂ o chĂº thĂ­ch rá»“i quĂªn ghi.
                //   Nguá»“n `SerStockInDetailCreate` (StockIn.cs:4535) ghi VĂ” ÄIá»€U KIá»†N StockInNo/DealerCode/PartID/
                //   Quantity; Description CHá»ˆ khi khĂ¡c rá»—ng (nhÆ° PlanLocationID/ActualLocationID/Price/VAT).
                db.PartStockInLines.Add(new PartStockInLine { OrgId = t.OrgId, StockInId = h.Id, PartCode = l.PartCode.Trim().ToUpperInvariant(), PartName = l.PartName, Location = l.Location, Quantity = l.Quantity, Price = l.Price, VAT = l.VAT,
                    BeforeTax = l.Quantity * l.Price, AfterTax = l.Quantity * l.Price + l.VAT * l.Price * l.Quantity * 0.01m,
                    StockInNo = h.StockInNo, DealerCode = h.DealerCode, PartID = l.PartID, Description = l.Description,
                    PlanLocationID = l.PlanLocationID, ActualLocationID = l.ActualLocationID, LogLUDateTime = now1086, LogLUBy = by1086 });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockInNo, h.WarehouseCode, lines = lines.Count, status = h.Status });
        }).RequireAuthorization();


        // ===== đŸ”´ #305 Äá»’NG Bá»˜ PHIáº¾U NHáº¬P SANG VELOCA (`OSVeloca_Ser_Inv_StockIn_*`) â€” chÆ°a tá»«ng port =====
        // ÄĂ³ng ná»‘t trá»¥c Veloca má»Ÿ á»Ÿ #304 (chiá»u XUáº¤T). TRACE TWIN: WS `:15286` gá»i
        //   `..._GetByStockInID_**New20240606**` â‡’ báº£n `_GetByStockInID` (`StockIn.cs:8691`) CHáº¾T.
        //
        // đŸ”´ ÄIá»€U KIá»†N Lá»ŒC Cá»¨NG cá»§a nguá»“n (`StockIn.cs:8586`): **`and sisi.Status = '3'`** â€” CHá»ˆ phiáº¿u nháº­p á»Ÿ
        //   tráº¡ng thĂ¡i **Káº¿t thĂºc** má»›i Ä‘Æ°á»£c Ä‘áº©y sang Veloca. ÄĂ¢y lĂ  Ä‘iá»u kiá»‡n KHĂ”NG THAM Sá» HOĂ, luĂ´n Ă¡p.
        // â ï¸ Ngay trĂªn nĂ³ cĂ³ `--and sisi.StockInType = '1'` **Ä‘Ă£ bá»‹ comment**, kĂ¨m chĂº thĂ­ch cá»§a tĂ¡c giáº£:
        //   *"20240203. HuongTTT: Chá»‹ ÄĂ´ng khĂ´ng quan tĂ¢m Ä‘áº¿n Loáº¡i nháº­p kho ná»¯a."* â‡’ **Äá»ªNG khĂ´i phá»¥c** bá»™ lá»c
        //   loáº¡i nháº­p kho; Ä‘Ă¢y lĂ  quyáº¿t Ä‘á»‹nh nghiá»‡p vá»¥ cĂ³ ghi lĂ½ do (lá»‡ #275).
        //
        // â ï¸ Má»i bá»™ lá»c dĂ¹ng thĂ nh ngá»¯ `( '' = @p or col = @p )` â‡’ **rá»—ng nghÄ©a lĂ  Láº¤Y Táº¤T**, khĂ´ng pháº£i bá» lá»c
        //   má»™t cĂ¡ch tĂ¬nh cá». RiĂªng `FlagSyncVeloca` vĂ¬ tháº¿ cĂ³ **ba** tráº¡ng thĂ¡i Ä‘áº§u vĂ o: "0" Â· "1" Â· "" (cáº£ hai).
        //
        // đŸ“Œ ÄĂ£ kiá»ƒm vĂ  KHĂ”NG pháº£i lá»—i: khá»‘i `//, "@strFlagSyncVeloca", â€¦` bá»‹ comment chá»‰ lĂ  danh sĂ¡ch thay tháº¿
        //   lĂºc Dá»°NG cĂ¢u (`StringUtils.Replace`); tham sá»‘ tháº­t váº«n Ä‘Æ°á»£c bind á»Ÿ `ExecQuery` (`StockIn.cs:8636`).
        //   (Náº¿u khĂ´ng Ä‘á»c tiáº¿p sáº½ tÆ°á»Ÿng lĂ  báº«y [BAKE-PARAM-MIX] guard-cháº¿t-cĂ¢m.)
        app.MapGet("/api/stockins/veloca-pending", async (AppDbContext db, ITenantContext t,
            string? flagSync, string? stockInNo, string? supplier, string? userCode,
            DateTime? stockInDateFrom, DateTime? stockInDateTo,
            DateTime? syncFrom, DateTime? syncTo) =>
        {
            // Äiá»u kiá»‡n Cá»¨NG: chá»‰ phiáº¿u Ä‘Ă£ Káº¿t thĂºc.
            var qy = db.PartStockIns.Where(x => x.OrgId == t.OrgId && x.Status == "3");
            if (!string.IsNullOrEmpty(flagSync)) qy = qy.Where(x => x.FlagSyncVeloca == flagSync);
            if (!string.IsNullOrWhiteSpace(stockInNo)) qy = qy.Where(x => x.StockInNo == stockInNo);
            if (!string.IsNullOrWhiteSpace(supplier)) qy = qy.Where(x => x.SupplierID == supplier);
            if (!string.IsNullOrWhiteSpace(userCode)) qy = qy.Where(x => x.UserCode == userCode);
            if (stockInDateFrom.HasValue) qy = qy.Where(x => x.StockInDate >= stockInDateFrom);
            if (stockInDateTo.HasValue) qy = qy.Where(x => x.StockInDate <= stockInDateTo);
            if (syncFrom.HasValue) qy = qy.Where(x => x.SyncVelocaDTime >= syncFrom);
            if (syncTo.HasValue) qy = qy.Where(x => x.SyncVelocaDTime <= syncTo);

            var rows = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                count = rows.Count,
                note = "CHá»ˆ phiáº¿u Status=3 (Káº¿t thĂºc) má»›i Ä‘á»§ Ä‘iá»u kiá»‡n Ä‘áº©y Veloca â€” Ä‘iá»u kiá»‡n cá»©ng cá»§a nguá»“n. "
                     + "flagSync rá»—ng â‡’ láº¥y Cáº¢ Ä‘Ă£ vĂ  chÆ°a Ä‘á»“ng bá»™.",
                items = rows.Select(x => new
                {
                    x.Id, x.StockInNo, x.DealerCode, x.WarehouseCode, x.SupplierID, x.UserCode,
                    x.StockInDate, x.Status, x.FlagSyncVeloca, x.SyncVelocaDTime,
                    velocaInvCode = VelocaInvCode(velocaDealerInv, x.DealerCode),
                }),
            });
        }).RequireAuthorization();


        // #305 Payload Ä‘áº©y Má»˜T phiáº¿u nháº­p sang Veloca (`..._GetByStockInID_New20240606`).
        // â ï¸ CĂ¹ng báº£n Ä‘á»“ Ä‘áº¡i lĂ½ â†’ kho gĂµ Cá»¨NG nhÆ° chiá»u XUáº¤T (#304) â€” **dĂ¹ng láº¡i**, khĂ´ng chĂ©p Ä‘Ă´i.
        //   Nguá»“n pháº£i láº·p khá»‘i `case` tá»›i **6 láº§n** trong má»™t cĂ¢u (SQL khĂ´ng cĂ³ biáº¿n); port gom má»™t `Dictionary`.
        // đŸ”´ Nguá»“n dá»±ng **BA cáº¥p** kho: cáº¥p 2 = KHO (`InvCode` = mĂ£ kho Ă¡nh xáº¡), cáº¥p 3 = Vá» TRĂ
        //   (`InvCode` = `LocationCode`, `InvCodeParent` = kho Ă¡nh xáº¡, `InvBUCode` = `I.<kho>.<vá»‹ trĂ­>`).
        // đŸ”´ `InvCodeIn` (thĂªm 20240606) = kho ÄĂCH cá»§a phiáº¿u nháº­p.
        app.MapGet("/api/stockins/{id:long}/veloca-payload", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { stockInId = id });
            var inv = VelocaInvCode(velocaDealerInv, h.DealerCode);
            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId && l.StockInId == h.Id).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                // cáº¥p 2 â€” KHO
                inventory = new
                {
                    h.DealerCode, InvCode = inv, InvCodeParent = "I",
                    InvBUCode = "I." + inv, InvBUPattern = "I." + inv + "%",
                    InvLevel = "2", InvName = inv,
                    InvAddress = (string?)null, InvContactName = (string?)null,
                    InvContactPhone = (string?)null, InvContactEmail = (string?)null, Remark = (string?)null,
                    FlagIn_Out = "1", FlagActive = "1",
                },
                // cáº¥p 3 â€” Vá» TRĂ trong kho (nguá»“n láº¥y tá»« Ser_Mst_Location cá»§a tá»«ng dĂ²ng)
                locations = lines.Where(l => !string.IsNullOrWhiteSpace(l.Location))
                    .Select(l => l.Location!).Distinct().Select(loc => new
                    {
                        InvCode = loc, InvCodeParent = inv,
                        InvBUCode = "I." + inv + "." + loc, InvBUPattern = "I." + inv + "." + loc + "%",
                        InvLevel = "3", InvName = loc,
                    }),
                stockIn = new
                {
                    h.Id, h.StockInNo, h.DealerCode, h.WarehouseCode, h.SupplierID, h.Status,
                    InvCodeIn = inv,                    // 20240606: kho ÄĂCH
                    CreateBy = h.UserCode, ApprBy = h.UserCode,
                    // đŸ”´ giá» UTC cá»§a trá»¥c Veloca = giá» Ä‘á»‹a phÆ°Æ¡ng âˆ’ 7 (xem #304; trá»¥c HCC KHĂ”NG trá»«)
                    CreateDTimeUTC = VelocaUtc(h.CreatedAt),
                    ApprDTimeUTC = VelocaUtc(h.PostedAt ?? h.CreatedAt),
                    h.FlagSyncVeloca, h.SyncVelocaDTime,
                },
                lineCount = lines.Count,
            });
        }).RequireAuthorization();


        // #305 ÄĂ¡nh dáº¥u ÄĂƒ Ä‘á»“ng bá»™ (`OSVeloca_Ser_Inv_StockIn_UpdFlagSyncVeloca`).
        // â ï¸ Nguá»“n ghi Cá»œ **vĂ ** Má»C THá»œI GIAN, nhÆ°ng **cá»‘ Ă½ KHĂ”NG** Ä‘á»¥ng `LogLUDateTime`/`LogLUBy`
        //   (hai dĂ²ng Ä‘Ă³ bá»‹ comment ngay trong cĂ¢u `update`) â‡’ Ä‘áº©y sang Ä‘á»‘i tĂ¡c **khĂ´ng tĂ­nh lĂ  ngÆ°á»i dĂ¹ng sá»­a**.
        app.MapPost("/api/stockins/{id:long}/veloca-synced", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { stockInId = id });
            h.FlagSyncVeloca = "1";
            h.SyncVelocaDTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.StockInNo, h.FlagSyncVeloca, h.SyncVelocaDTime });
        }).RequireAuthorization();


        app.MapGet("/api/stockins/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId && l.StockInId == h.Id)
                // #1469 Â§12: nguá»“n SerStockInGet (LIVE, WS asmx:14162) detail SELECT `sid.*` + `p.Unit`
                // (Ser_Mst_Part) â€” entity PartStockInLine Ä‘Ă£ cĂ³ Unit (#244) nhÆ°ng route chÆ°a echo ra.
                // #1488 Â§12: `sid.*` cĂ²n gá»“m StockInNo/DealerCode/PartID/Description/PlanLocationID/ActualLocationID/LogLU*.
                .Select(l => new { l.PartCode, l.PartName, l.Location, l.Quantity, l.Price, l.VAT, l.Unit,
                    l.StockInNo, l.DealerCode, l.PartID, l.Description, l.PlanLocationID, l.ActualLocationID, l.LogLUDateTime, l.LogLUBy,
                    lineTotal = l.Quantity * l.Price }).ToListAsync();
            return Results.Ok(new { h.StockInNo, h.StockInDate, h.StockInType, h.WarehouseCode, h.Staff, h.Status, h.PostedAt,
                h.StockInID, h.StatusText, h.Description, h.UserCode,
                h.DriverName, h.DrivingLicense, h.DriverID, h.TruckNo, h.StockOutNo,
                h.IsAdjustment, h.AdjustmentBy, h.AdjustmentDate, h.AdjustmentNote, h.OldStockInID,
                h.OrderPartId, h.OrderPartNo, h.FlagOrderNCC,
                h.DealerCode, h.SupplierID, h.TSTRequestNo, h.BillNo,   // #1393 Â§12
                h.CreatedAt, h.RejectReason, h.RejectedBy, h.RejectedAt, h.FlagSyncVeloca, h.SyncVelocaDTime,
                h.CreatedDate, h.CreatedBy, h.LogLUDateTime, h.LogLUBy,   // #1432 Â§12
                count = lines.Count, lines });
        }).RequireAuthorization();


        // Ghi sá»•: tÄƒng tá»“n PartStock (integration tháº­t)
        // đŸ”´ TIáº¾N HĂ€NH "1"â†’"2" â€” bÆ°á»›c trung gian Báº®T BUá»˜C cá»§a nguá»“n, port cÅ© THIáº¾U Háº²N.
        app.MapPost("/api/stockins/{no}/execute", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == no);
            if (h is null) return Results.NotFound(new { no });
            // MĂ£ lá»—i theo SerStockInStatusUpdate (StockIn.cs:3293-3320): ngoĂ i {1,2} â‡’ NotPendingExecuting; Ä‘ang Tiáº¿n hĂ nh mĂ  Ä‘i tiáº¿p sang "2" â‡’ NotFinished.
            if (h.Status != "1") return Results.BadRequest(new { error = "Chá»‰ chuyá»ƒn Tiáº¿n hĂ nh tá»« phiáº¿u Má»›i táº¡o (1).", code = h.Status == "2" ? "Ser_Inv_StockIn_NotFinished" : "Ser_Inv_StockIn_NotPendingExecuting", status = h.Status });
            h.Status = "2";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockInNo, status = h.Status, statusName = "Tiáº¿n hĂ nh" });
        }).RequireAuthorization();


        // đŸ”´ LĂ™I tráº¡ng thĂ¡i "2"â†’"1" (nhĂ¡nh `strIsRevert == Flag.Active` cá»§a nguá»“n) â€” port cÅ© THIáº¾U.
        // â ï¸ Nguá»“n phiáº¿u NHáº¬P dĂ¹ng `CheckStockInNotPending` vá»‘n cháº¥p nháº­n **cáº£ "1" LáºªN "5" (Há»§y)** â‡’ lĂ¹i Ä‘Æ°á»£c sang Há»§y.
        //    Phiáº¿u XUáº¤T thĂ¬ KHĂ”NG (`CheckStockOutNotPending` chá»‰ nháº­n "1") â€” luáº­t Lá»†CH giá»¯a 2 mĂ n, giá»¯ nguyĂªn.
        // ===== đŸ”´ #451 NHĂNH LĂ™I: ghi chĂº Ä‘Ă£ nĂ³i Ä‘Ăºng luáº­t nhÆ°ng **CODE CHá»ˆ LĂ€M Má»˜T Ná»¬A** =====
        // Ghi chĂº ngay trĂªn Ä‘Ă£ ghi: `CheckStockInNotPending` cháº¥p nháº­n **cáº£ hai** Ä‘Ă­ch. Nay Ä‘á»c Ä‘Ăºng thĂ¢n guard
        //   (`BizCarSv.Inventory.StockIn.cs:348`):
        //     `if (!strStatus.Equals(Pending) **&** !strStatus.Equals(Reject)) throw â€¦`
        //   vá»›i `Pending = "1"` vĂ  `Reject = "5"` (`Const.Main.cs:205,209`).
        //   â‡’ Nguá»“n cho lĂ¹i sang **"1" HOáº¶C "5"**, nhÆ°ng endpoint cÅ© **gĂ¡n cá»©ng `h.Status = "1"`** â‡’ Ä‘Ă­ch "5"
        //     **khĂ´ng Ä‘i tá»›i Ä‘Æ°á»£c**. Ghi chĂº mĂ´ táº£ Ä‘Ăºng luáº­t, code thĂ¬ bá» máº¥t má»™t ná»­a â€” dáº¡ng lá»‡ch khĂ³ tháº¥y nháº¥t
        //     vĂ¬ ngÆ°á»i Ä‘á»c tin vĂ o ghi chĂº.
        //
        // â ï¸ **Háº°NG VĂ€ CHĂ THĂCH Cá»¦A NĂ“ MĂ‚U THUáºªN**: `public const string Reject = "5"; // Káº¿t thĂºc` â€”
        //   **tĂªn** lĂ  *Reject* (tá»« chá»‘i/huá»·) nhÆ°ng **chĂº thĂ­ch** láº¡i lĂ  *"Káº¿t thĂºc"*, **trĂ¹ng y há»‡t** chĂº thĂ­ch cá»§a
        //   `Finished = "3"` ngay phĂ­a trĂªn (dáº¥u hiá»‡u chĂ©p dĂ²ng). â‡’ KhĂ´ng thá»ƒ suy nhĂ£n hiá»ƒn thá»‹ tá»« háº±ng nĂ y.
        //   Ghi chĂº cÅ© á»Ÿ Ä‘Ă¢y gá»i "5" lĂ  **Há»§y** â€” Ä‘Ă³ lĂ  suy tá»« TĂN, khĂ´ng pháº£i tá»« chĂº thĂ­ch. Nay **khĂ´ng kháº³ng Ä‘á»‹nh**
        //   nhĂ£n nĂ o, chá»‰ tráº£ cáº£ mĂ£ láº«n hai cĂ¡ch Ä‘á»c Ä‘á»ƒ nghiá»‡p vá»¥ chá»‘t.
        // â ï¸ Nguá»“n viáº¿t `&` (toĂ¡n tá»­ bit) thay vĂ¬ `&&` â€” vá»›i hai giĂ¡ trá»‹ bool thĂ¬ káº¿t quáº£ nhÆ° nhau, chá»‰ máº¥t
        //   short-circuit; ghi láº¡i vĂ¬ Ä‘Ă¢y lĂ  dáº¥u hiá»‡u code Ä‘Æ°á»£c gĂµ vá»™i, thÆ°á»ng Ä‘i kĂ¨m chá»— khĂ¡c cáº©u tháº£ hÆ¡n.
        app.MapPost("/api/stockins/{no}/revert", async (string no, AppDbContext db, ITenantContext t,
            string? toStatus) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "2") return Results.BadRequest(new { error = "Chá»‰ lĂ¹i Ä‘Æ°á»£c phiáº¿u Ä‘ang Tiáº¿n hĂ nh (2).", code = h.Status == "1" ? "Ser_Inv_StockIn_NotExecuting" : "Ser_Inv_StockIn_NotPendingExecuting", status = h.Status });
            // ÄĂ­ch máº·c Ä‘á»‹nh giá»¯ nhÆ° cÅ© ("1"); nguá»“n cĂ²n cho "5" (háº±ng Reject).
            var target = string.IsNullOrWhiteSpace(toStatus) ? "1" : toStatus!.Trim();
            if (target != "1" && target != "5")
                return Results.BadRequest(new
                {
                    error = "Ser_Inv_StockIn_NotPending",
                    message = "ÄĂ­ch lĂ¹i chá»‰ Ä‘Æ°á»£c lĂ  \"1\" (Pending) hoáº·c \"5\" (háº±ng Reject) â€” Ä‘Ăºng guard "
                        + "CheckStockInNotPending cá»§a nguá»“n.",
                });
            h.Status = target;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockInNo, status = h.Status, statusName = "Má»›i táº¡o" });
        }).RequireAuthorization();


        // ===== đŸ”´ #390 GIĂ Vá»N BĂŒNH QUĂ‚N TĂNH Láº I **NGAY LĂC CHá»T PHIáº¾U NHáº¬P** =====
        // TRACE TWIN: `FrmStockInModify` â†’ `stockInService.UpdateStockInStatusToFinished`
        //   â†’ WS `SerStockInStatusUpdateToFinished` â†’ biz **`SerStockInStatusUpdateToFinished_New20230721`**
        //   (`StockIn.cs:5736`). CĂ³ **Bá»N** báº£n cĂ¹ng tĂªn gá»‘c â€” báº£n tráº§n (`:4949`), `_New20200118` (`:5349`),
        //   `_New20230721` (**LIVE**) vĂ  `â€¦Adjustment` (`:6857`); WS chá»‰ gá»i báº£n `_New20230721`.
        //
        // đŸ”´ **KHĂC vá»›i `/api/partcosts/calculate` Ä‘Ă£ cĂ³**: cĂ¡i Ä‘Ă³ tĂ­nh bĂ¬nh quĂ¢n **THEO Ká»²**
        //   (`(TGD+TGN)/(SLD+SLN)`). CĂ²n á»Ÿ Ä‘Ă¢y lĂ  bĂ¬nh quĂ¢n **TÄ‚NG Dáº¦N, ngay lĂºc chá»‘t tá»«ng phiáº¿u nháº­p**:
        //     `ave = (aveCÅ© Ă— (tá»“nSauNháº­p âˆ’ SLnháº­p) + giĂ¡Nháº­p Ă— SLnháº­p) / tá»“nSauNháº­p`
        //   Hai cÆ¡ cháº¿ cĂ¹ng tá»“n táº¡i trong nguá»“n, **khĂ´ng thay tháº¿ nhau**.
        // đŸ”´ **HAI THAM Sá» Cáº¤U HĂŒNH pháº£i CĂ™NG báº­t** thĂ¬ má»›i tĂ­nh (hai `if` lá»“ng nhau):
        //     `Mst_Param` `ParamType='MCC'` vĂ  `ParamValue = SerMethodCostCapital.Average`  (phÆ°Æ¡ng phĂ¡p bĂ¬nh quĂ¢n)
        //     `Mst_Param` `ParamValue = SerDateCC.ByInputStock`                       (má»‘c tĂ­nh theo lĂºc NHáº¬P)
        //   Thiáº¿u **má»™t trong hai** â‡’ **khĂ´ng tĂ­nh gĂ¬ cáº£**, im láº·ng. (NhĂ¡nh thá»© hai `SerDateCC.ByManual` lĂ 
        //   Ä‘Æ°á»ng tĂ­nh tay, náº±m cĂ¹ng cáº¥p bĂªn dÆ°á»›i.)
        // đŸ”´ **GiĂ¡ gá»‘c ÄĂƒ Gá»’M VAT**: `Price Ă— (1 + 0.01 Ă— VAT)` â€” khĂ´ng pháº£i giĂ¡ net.
        // â ï¸ Nguá»“n **chia cho `InStockQuantity` mĂ  KHĂ”NG cháº·n 0** â‡’ tá»“n sau nháº­p báº±ng 0 lĂ  **chia cho 0**.
        //   Port cĂ³ cháº·n vĂ  tráº£ cá» `skippedZeroStock` thay vĂ¬ nĂ©m lá»—i.
        // â ï¸ Káº¿t quáº£ `Math.Round(ave, 2)` ghi vĂ o `Ser_PartCost` kĂ¨m `StockInID` â‡’ má»—i phiáº¿u nháº­p Ä‘á»ƒ láº¡i
        //   **má»™t má»‘c giĂ¡ vá»‘n**, khĂ´ng ghi Ä‘Ă¨ cá»™t trĂªn master phá»¥ tĂ¹ng.
        app.MapPost("/api/stockins/{no}/post", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == no);
            if (h is null) return Results.NotFound(new { no });
            // đŸ”´ Nguá»“n CHá»ˆ cho Káº¿t thĂºc tá»« "2" Tiáº¿n hĂ nh (`CheckStockInNotPendingExecuting` + nhĂ¡nh
            //    `strCurrentStatus == Executing` â‡’ `CheckStockInNotFinished`) â€” KHĂ”NG cĂ³ Ä‘Æ°á»ng 1â†’3 tháº³ng.
            //    MĂ£ lá»—i: Ä‘ang Má»›i táº¡o (1) mĂ  Ä‘Ă²i sang "3" â‡’ nhĂ¡nh Pending â‡’ `CheckStockInNotExecuting`; ngoĂ i {1,2} â‡’ `NotPendingExecuting`.
            if (h.Status != "2") return Results.BadRequest(new { error = "Chá»‰ káº¿t thĂºc Ä‘Æ°á»£c phiáº¿u Ä‘ang á»Ÿ tráº¡ng thĂ¡i Tiáº¿n hĂ nh (2).", code = h.Status == "1" ? "Ser_Inv_StockIn_NotExecuting" : "Ser_Inv_StockIn_NotPendingExecuting", status = h.Status });
            var lines = await db.PartStockInLines.AsNoTracking().Where(l => l.OrgId == t.OrgId && l.StockInId == h.Id).ToListAsync();
            foreach (var l in lines)
            {
                var loc = l.Location ?? "";
                var stock = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == h.WarehouseCode && x.PartCode == l.PartCode && (x.Location ?? "") == loc);
                if (stock is null) { stock = new PartStock { OrgId = t.OrgId, WarehouseCode = h.WarehouseCode, PartCode = l.PartCode, PartName = l.PartName, Location = l.Location, OnHand = 0 }; db.PartStocks.Add(stock); }
                stock.OnHand += l.Quantity; stock.PartName = l.PartName ?? stock.PartName; stock.UpdatedAt = DateTime.Now;
            }
            // ===== đŸ†đŸ”´đŸ”´đŸ”´ #928 `Ser_Inv_PartInstance` â€” CHÆ¯A Tá»ªNG Ä‘Æ°á»£c ghi á»Ÿ Báº¤T Ká»² Ä‘Ă¢u (Lá»† #398) =====
            // 14 chá»— trong Program.cs Äá»ŒC `db.PartInstances` (bĂ¡o cĂ¡o lĂ£i/lá»— theo lĂ´ â€” #416) nhÆ°ng KHĂ”NG má»™t dĂ²ng
            // nĂ o tá»«ng `.Add()` vĂ o báº£ng nĂ y â‡’ toĂ n bá»™ 14 bĂ¡o cĂ¡o/tra cá»©u Ä‘Ă³ LUĂ”N Rá»–NG ká»ƒ tá»« khi táº¡o. Nguá»“n táº¡o má»™t
            // dĂ²ng `Ser_Inv_PartInstance` (Status=INSTOCK) cho Má»–I dĂ²ng chi tiáº¿t má»—i khi phiáº¿u NHáº¬P hoĂ n táº¥t.
            // #1197 SUA BUG THAT: nguon (cung khoi ghi Ser_Inv_PartInstance da xac nhan o #1180,
            // BizCarSv.Inventory.Stock.cs:1038+353-356) ghi du 4 cot nhat ky khi tao lo ton kho â€” day la duong
            // ghi CHINH (#928, phieu Nhap Ket thuc), truoc gio chua tung dong dau (khac #1180 chi vĂ¡ kenh import tay).
            var by1197 = (partnerUserCode ?? "system").Trim(); var now1197 = DateTime.Now;
            foreach (var l in lines)
                db.PartInstances.Add(new PartInstance
                {
                    OrgId = t.OrgId, DealerCode = h.DealerCode, PartCode = l.PartCode,
                    Status = "1", StockInNo = h.StockInNo, StockInId = h.Id, LocationID = l.Location,
                    Quantity = l.Quantity, SIPrice = l.Price, SIVAT = l.VAT, DateIn = DateTime.Now,
                    CreatedDate = now1197, CreatedBy = by1197, LogLUDateTime = now1197, LogLUBy = by1197,
                });
            // --- #390 GIĂ Vá»N BĂŒNH QUĂ‚N TÄ‚NG Dáº¦N (chá»‰ khi HAI tham sá»‘ cĂ¹ng báº­t).
            var pMcc = await db.Masters.AnyAsync(m => m.OrgId == t.OrgId && m.Category == "Mst_Param"
                && m.Code == "MCC" && m.Name == "Average");
            var pByInput = await db.Masters.AnyAsync(m => m.OrgId == t.OrgId && m.Category == "Mst_Param"
                && m.Name == "ByInputStock");
            var avgApplied = new List<object>();
            var skippedZeroStock = new List<string>();
            // #391: nhĂ¡nh thá»© hai â€” má»‘c tĂ­nh giĂ¡ vá»‘n = ByManual.
            var pByManual = await db.Masters.AnyAsync(m => m.OrgId == t.OrgId && m.Category == "Mst_Param"
                && m.Name == "ByManual");
            var avgSeeded = new List<object>();
            if (pMcc && pByInput)
            {
                foreach (var l in lines)
                {
                    // GiĂ¡ nháº­p ÄĂƒ Gá»’M VAT â€” Ä‘Ăºng nguá»“n.
                    var inCost = l.Price * (1m + 0.01m * l.VAT);
                    var onHand = await db.PartStocks.Where(x => x.OrgId == t.OrgId && x.PartCode == l.PartCode)
                        .SumAsync(x => (decimal?)x.OnHand) ?? 0m;   // tá»“n SAU khi Ä‘Ă£ cá»™ng á»Ÿ vĂ²ng trĂªn
                    if (onHand == 0m) { skippedZeroStock.Add(l.PartCode); continue; }   // nguá»“n KHĂ”NG cháº·n 0

                    var prev = await db.PartCostSnapshots
                        .Where(x => x.OrgId == t.OrgId && x.PartCode == l.PartCode)
                        .OrderByDescending(x => x.CalculatedAt).FirstOrDefaultAsync();
                    var prevAvg = prev?.AverageCost ?? 0m;

                    var ave = (prevAvg * (onHand - l.Quantity) + inCost * l.Quantity) / onHand;
                    ave = Math.Round(ave, 2);

                    db.PartCostSnapshots.Add(new PartCostSnapshot
                    {
                        OrgId = t.OrgId, PartCode = l.PartCode, PartName = l.PartName,
                        AverageCost = ave, InQty = l.Quantity, InValue = inCost * l.Quantity,
                        TotalQty = onHand, Method = "Average/ByInputStock (stock-in)",
                        CalculatedAt = DateTime.Now,
                    });
                    avgApplied.Add(new { l.PartCode, previousAverage = prevAvg, inCostWithVat = inCost, newAverage = ave, onHand });
                }
            }

            // --- đŸ”´ #391 NHĂNH THá»¨ HAI: má»‘c tĂ­nh giĂ¡ vá»‘n = `ByManual` (`StockIn.cs:6036`).
            //   CĂ¹ng náº±m trong guard `MCC = Average` nhÆ° nhĂ¡nh `ByInputStock`, nhÆ°ng hĂ nh vi **khĂ¡c háº³n**:
            //     Â· **KHĂ”NG cĂ³ phĂ©p bĂ¬nh quĂ¢n gia quyá»n nĂ o** â€” giĂ¡ vá»‘n = tháº³ng `Price Ă— (1 + 0.01Ă—VAT)`.
            //     Â· đŸ”´ **CHá»ˆ ghi khi CHÆ¯A cĂ³ báº£n ghi giĂ¡ vá»‘n nĂ o** cho phá»¥ tĂ¹ng Ä‘Ă³ (`// Is New` cá»§a nguá»“n:
            //       `if (dt_BM == null || dt_BM.Rows.Count == 0)`) â‡’ chá»‰ **KHá»I Táº O má»™t láº§n**, cĂ¡c láº§n nháº­p
            //       sau **khĂ´ng Ä‘á»¥ng tá»›i** â€” Ä‘Ăºng tĂªn gá»i 'ByManual': sau Ä‘Ă³ ngÆ°á»i dĂ¹ng tá»± sá»­a tay.
            //     Â· đŸ”´ Má»‘c thá»i gian Ä‘Ă³ng vá» **0 giá» cá»§a NGĂ€Y nháº­p**: `strStockInDate + " 00:00:00"`, kĂ¨m chĂº
            //       thĂ­ch nguá»“n *"Does not consider exact stock in time"* â‡’ **cá»‘ Ă½ bá» giá»**. Hai phiáº¿u nháº­p
            //       cĂ¹ng ngĂ y sáº½ cĂ³ cĂ¹ng má»‘c, khĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c thá»© tá»±.
            if (pMcc && pByManual)
            {
                foreach (var l in lines)
                {
                    var seedCost = Math.Round(l.Price * (1m + 0.01m * l.VAT), 2);
                    var exists = await db.PartCostSnapshots.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == l.PartCode);
                    if (exists) continue;   // Ä‘Ă£ cĂ³ â‡’ KHĂ”NG tĂ­nh láº¡i, Ä‘Ăºng nguá»“n

                    db.PartCostSnapshots.Add(new PartCostSnapshot
                    {
                        OrgId = t.OrgId, PartCode = l.PartCode, PartName = l.PartName,
                        AverageCost = seedCost, InQty = l.Quantity, InValue = seedCost * l.Quantity,
                        Method = "Average/ByManual (seed once)",
                        // Cá»‘ Ă½ bá» GIá»œ, chá»‰ giá»¯ NGĂ€Y â€” Ä‘Ăºng chĂº thĂ­ch cá»§a nguá»“n.
                        CalculatedAt = h.StockInDate.Date,
                    });
                    avgSeeded.Add(new { l.PartCode, seedCostWithVat = seedCost });
                }
            }

            // đŸ”´ Luáº­t nguá»“n 2025-01-24 (dongnt, StockIn.cs:4605-4609): khi Káº¿t thĂºc thĂ¬ **StockInDate láº¥y theo
            //    THá»œI ÄIá»‚M DUYá»†T**, khĂ´ng giá»¯ ngĂ y nháº­p lĂºc láº­p phiáº¿u. Chá»‰ phiáº¿u NHáº¬P cĂ³ luáº­t nĂ y, phiáº¿u XUáº¤T khĂ´ng.
            h.Status = "3"; h.StockInDate = DateTime.Now; h.PostedAt = DateTime.Now;
            var orderEffect = await SerPartOrderApplyStockIn(db, t.OrgId, h, lines, reject: false, who: user.Identity?.Name ?? "system");   // #411 cá»™ng DeliveryQuantity
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockInNo, status = h.Status, statusName = "Káº¿t thĂºc", postedLines = lines.Count, h.OrderPartId, orderEffect, avgCostEnabled = pMcc && pByInput, avgCostApplied = avgApplied, skippedZeroStock, avgCostSeedEnabled = pMcc && pByManual, avgCostSeeded = avgSeeded, avgCostByManualNote = "NhĂ¡nh ByManual: KHĂ”NG bĂ¬nh quĂ¢n gia quyá»n, giĂ¡ vá»‘n = Price Ă— (1+VAT%), vĂ  " + "CHá»ˆ ghi khi phá»¥ tĂ¹ng CHÆ¯A cĂ³ báº£n ghi giĂ¡ vá»‘n nĂ o (khá»Ÿi táº¡o má»™t láº§n, sau Ä‘Ă³ sá»­a tay).", avgCostByManualTimeNote = "Má»‘c thá»i gian Ä‘Ă³ng vá» 0h cá»§a NGĂ€Y nháº­p â€” nguá»“n cá»‘ Ă½ bá» giá» " + "(\"Does not consider exact stock in time\"), nĂªn hai phiáº¿u cĂ¹ng ngĂ y khĂ´ng phĂ¢n biá»‡t thá»© tá»±.", avgCostNote = "Chá»‰ tĂ­nh khi Cáº¢ HAI tham sá»‘ cĂ¹ng báº­t: MCC = Average vĂ  má»‘c tĂ­nh = ByInputStock. " + "Thiáº¿u má»™t trong hai thĂ¬ nguá»“n KHĂ”NG tĂ­nh gĂ¬ cáº£, im láº·ng.", avgCostFormulaNote = "ave = (aveCÅ© Ă— (tá»“nSauNháº­p âˆ’ SLnháº­p) + giĂ¡Nháº­pGá»“mVAT Ă— SLnháº­p) / tá»“nSauNháº­p; " + "giĂ¡ gá»‘c ÄĂƒ Gá»’M VAT, lĂ m trĂ²n 2 sá»‘.", avgCostVsPeriodNote = "KHĂC /api/partcosts/calculate (bĂ¬nh quĂ¢n THEO Ká»²) â€” hai cÆ¡ cháº¿ cĂ¹ng tá»“n táº¡i, " + "khĂ´ng thay tháº¿ nhau.", zeroDivisionNote = "Nguá»“n chia cho tá»“n-sau-nháº­p mĂ  KHĂ”NG cháº·n 0; port cĂ³ cháº·n vĂ  tráº£ skippedZeroStock." /*merge session-a*/  });
        }).RequireAuthorization();


        // Há»§y phiáº¿u nháº­p kho (port 1:1 FrmSIReject, TCMotor DMSCarSv/Inventory). Chá»‰ há»§y khi cĂ²n Draft.
        // ===== đŸ”´ #291 XOĂ phiáº¿u kho â€” `SerStockInDelete` / `SerStockOutDelete` =====
        // đŸ†• TĂ¬m ra báº±ng sweep `_audit/sweep_verb_pair.js` (sinh tá»« #290): quĂ©t **747 hĂ m WS sá»‘ng** cá»§a
        //   `WSCarSv.asmx.cs`, tĂ¬m cĂ¹ng má»™t Gá»C mĂ n mĂ  cĂ³ **Cáº¶P Äá»˜NG Tá»ª Gáº¦N NGHÄ¨A** â‡’ Ä‘Ăºng **4 cáº·p**:
        //     `Email_ConfigSendAuto_Cancel + _Delete` (Ä‘Ă£ xá»­ lĂ½ #290) Â· `Email_TempEmail_Cancel + _Delete` (ná»£) Â·
        //     **`SerStockInReject + SerStockInDelete`** Â· **`SerStockOutReject + SerStockOutDelete`**
        //   â‡’ hai mĂ n kho ÄĂƒ PORT nhÆ°ng **chá»‰ cĂ³ `reject`, THIáº¾U háº³n `delete`**. Hai viá»‡c khĂ¡c nhau:
        //     `reject` = Ä‘á»•i tráº¡ng thĂ¡i sang "5" (huá»·, **giá»¯ phiáº¿u**) Â· `delete` = **XOĂ Háº²N** cáº£ dĂ²ng chi tiáº¿t.
        //
        // đŸ”´ GUARD XOĂ (giá»‘ng nhau á»Ÿ cáº£ hai mĂ n): chá»‰ xoĂ¡ Ä‘Æ°á»£c khi `Status` âˆˆ { `"1"` Má»›i táº¡o, `"5"` Huá»· }.
        //   Nguá»“n: `CheckStockInNotPending` (`StockIn.cs:348`) vĂ  `CheckStockOutForDelete` (`StockOut.cs:184`).
        //   â ï¸ TĂN GUARD ÄĂNH Lá»ªA: `CheckStockInNotPending` nghe nhÆ° "kiá»ƒm tra KHĂ”NG pháº£i Pending", thá»±c táº¿ nĂ³ nĂ©m
        //     khi **khĂ´ng pháº£i Pending VĂ€ khĂ´ng pháº£i Reject** â€” tá»©c **Báº®T BUá»˜C** pháº£i lĂ  má»™t trong hai.
        //   â‡’ phiáº¿u Ä‘ang Tiáº¿n hĂ nh/Káº¿t thĂºc/Äiá»u chá»‰nh (2/3/4) **KHĂ”NG xoĂ¡ Ä‘Æ°á»£c** â€” pháº£i huá»· (`reject`) trÆ°á»›c.
        //
        // â ï¸ Nguá»“n xoĂ¡ **DĂ’NG CHI TIáº¾T TRÆ¯á»C** rá»“i má»›i xoĂ¡ Ä‘áº§u phiáº¿u (`SerStockInDetailDelete` â†’ `delete from`
        //   `Ser_Inv_StockIn`), vĂ  ghi vĂ o **BA** DB (`_dbMain`, `_dbWH`, `_dbDealer` khi khĂ´ng pháº£i WS Main).
        //   MiniHTC má»™t DB â‡’ xoĂ¡ má»™t láº§n, giá»¯ Ä‘Ăºng THá»¨ Tá»° chi tiáº¿t â†’ Ä‘áº§u phiáº¿u.
        // đŸ“Œ Nguá»“n cĂ²n kiá»ƒm `OldStockInID`/`OldStockOutID` cĂ³ tá»“n táº¡i khĂ´ng (phiáº¿u Ä‘iá»u chá»‰nh trá» vá» phiáº¿u gá»‘c) â€”
        //   chá»‰ Ä‘á»ƒ **bĂ¡o lá»—i náº¿u phiáº¿u gá»‘c biáº¿n máº¥t**, khĂ´ng cháº·n xoĂ¡; port giá»¯ Ä‘Ăºng: cáº£nh bĂ¡o, khĂ´ng cháº·n.
        // ===== đŸ”´ #292 Sá»¬A phiáº¿u kho â€” `SerStockInUpdate` / `SerStockOutUpdate` (port cÅ© THIáº¾U Háº²N) =====
        // đŸ†• TĂ¬m ra báº±ng cĂ¡ch **Ä‘áº¿m WebMethod cĂ¹ng gá»‘c** (má»Ÿ rá»™ng sweep #291): gá»‘c `SerStockIn*`/`SerStockOut*` cĂ³
        //   43 hĂ m WS sá»‘ng, MiniHTC má»›i cĂ³ 9+9 endpoint â‡’ soĂ¡t ra `Update` **chÆ°a port**: mĂ n chá»‰ Táº O Ä‘Æ°á»£c,
        //   khĂ´ng Sá»¬A Ä‘Æ°á»£c.
        //
        // â˜ ï¸ TRACE TWIN â€” báº«y "báº£n má»›i nháº¥t": cĂ³ `SerStockInUpdate_New20240115` (**2024-01-15**, má»›i nháº¥t theo tĂªn)
        //   nhÆ°ng WS `WSCarSv.asmx.cs:14562` gá»i **báº£n TRáº¦N** `SerStockInUpdate` â‡’ báº£n 2024 **CHáº¾T**.
        //   (TÆ°Æ¡ng tá»± `SerStockOutUpdate_New20240115` á»Ÿ `:16350`.) NgĂ y trong tĂªn má»›i tá»›i Ä‘Ă¢u cÅ©ng khĂ´ng thay Ä‘Æ°á»£c
        //   viá»‡c trace lá»i gá»i.
        //
        // đŸ”´ HAI MĂ€N, HAI THIáº¾T Káº¾ GUARD KHĂC Háº²N â€” Ä‘á»c ká»¹ káº»o Ă¡p nháº§m:
        //   â€¢ **NHáº¬P** (`UpdateStockIn`): guard trĂªn **TRáº NG THĂI HIá»†N Táº I** â€” `CheckStockInNotPendingExecuting`
        //     â‡’ chá»‰ sá»­a Ä‘Æ°á»£c khi phiáº¿u Ä‘ang `"1"` Má»›i táº¡o hoáº·c `"2"` Tiáº¿n hĂ nh. VĂ  **KHĂ”NG ghi cá»™t `Status`**:
        //     sá»­a phiáº¿u khĂ´ng Ä‘á»•i tráº¡ng thĂ¡i.
        //   â€¢ **XUáº¤T** (`UpdateStockOut`): **KHĂ”NG** guard tráº¡ng thĂ¡i hiá»‡n táº¡i. Thay vĂ o Ä‘Ă³, náº¿u client **cĂ³ gá»­i**
        //     `Status` thĂ¬ má»›i kiá»ƒm â€” vĂ  kiá»ƒm báº±ng `CheckStockOutNotPending` (Pending `"1"` / Reject `"5"`) â€”
        //     rá»“i **GHI** cá»™t `Status`. KhĂ´ng gá»­i â‡’ khĂ´ng kiá»ƒm, khĂ´ng ghi.
        //     â‡’ á»Ÿ mĂ n xuáº¥t, `Status` gá»­i lĂªn chá»‰ Ä‘Æ°á»£c Ä‘áº·t vá» `"1"` hoáº·c `"5"`.
        //
        // â ï¸ `OldStockInID`: nguá»“n ghi giĂ¡ trá»‹ khi khĂ¡c rá»—ng, **ngÆ°á»£c láº¡i ghi DBNull** â‡’ gá»­i rá»—ng lĂ  **XOĂ** liĂªn káº¿t
        //   phiáº¿u gá»‘c, khĂ´ng pháº£i "bá» qua". Port giá»¯ Ä‘Ăºng.
        app.MapPut("/api/stockins/{no}", async (string no, StockInUpdateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == no);
            if (h is null) return Results.NotFound(new { no });

            // Guard TRáº NG THĂI HIá»†N Táº I: chá»‰ "1" Má»›i táº¡o hoáº·c "2" Tiáº¿n hĂ nh.
            if (h.Status != "1" && h.Status != "2")
                return Results.BadRequest(new { error = "Chá»‰ sá»­a Ä‘Æ°á»£c phiáº¿u nháº­p á»Ÿ tráº¡ng thĂ¡i Má»›i táº¡o (1) hoáº·c Tiáº¿n hĂ nh (2).",
                    code = "Ser_Inv_StockIn_NotPendingExecuting",   // CheckStockInNotPendingExecuting â€” SerStockInUpdate (StockIn.cs:1808)
                    status = h.Status });

            // CheckStockInFieldEmpty â€” nguá»“n báº¯t buá»™c cĂ¡c trÆ°á»ng nĂ y.
            if (string.IsNullOrWhiteSpace(dto.StockInNo)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ phiáº¿u nháº­p.", code = "Ser_Inv_StockIn_StockInNoEmpty" });
            if (string.IsNullOrWhiteSpace(dto.SupplierID)) return Results.BadRequest(new { error = "ChÆ°a chá»n nhĂ  cung cáº¥p.", code = "Ser_Inv_StockIn_SupplierIDEmpty" });
            if (string.IsNullOrWhiteSpace(dto.WarehouseCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n kho." });
            // Pháº§n cĂ²n láº¡i cá»§a CheckStockInFieldEmpty (SerStockInUpdate :1651/:1798/:1968): Type â†’ Dealer (láº¥y tá»« phiáº¿u Ä‘Ă£ lÆ°u) â†’ Date â†’ StaffID.
            // TrÆ°á»›c Ä‘Ă¢y thiáº¿u â‡’ gá»­i thiáº¿u sáº½ GHI ÄĂˆ StockInType/UserCode thĂ nh null.
            if (string.IsNullOrWhiteSpace(dto.StockInType)) return Results.BadRequest(new { error = "ChÆ°a chá»n loáº¡i phiáº¿u nháº­p.", code = "Ser_Inv_StockIn_StockInTypeEmpty" });
            if (string.IsNullOrWhiteSpace(h.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½.", code = "Ser_Inv_StockIn_DealerEmpty" });
            if (dto.StockInDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y nháº­p kho.", code = "Ser_Inv_StockIn_StockInDateEmpty" });
            if (string.IsNullOrWhiteSpace(dto.StaffID)) return Results.BadRequest(new { error = "ChÆ°a cĂ³ nhĂ¢n viĂªn nháº­p kho.", code = "Ser_Inv_StockIn_StaffIDEmpty" });

            h.StockInNo = dto.StockInNo!.Trim().ToUpperInvariant();   // nguá»“n ToUpper
            h.SupplierID = dto.SupplierID; h.WarehouseCode = dto.WarehouseCode!.Trim().ToUpperInvariant();
            h.StockInType = dto.StockInType;
            if (dto.StockInDate.HasValue) h.StockInDate = dto.StockInDate.Value;
            h.Description = dto.Description; h.UserCode = dto.StaffID;
            h.DriverName = dto.DriverName; h.DrivingLicense = dto.DrivingLicense;
            h.DriverID = dto.DriverID; h.TruckNo = dto.TruckNo; h.BillNo = dto.BillNo;
            h.AdjustmentBy = dto.AdjustmentBy; h.AdjustmentDate = dto.AdjustmentDate; h.AdjustmentNote = dto.AdjustmentNote;
            // Rá»—ng â‡’ XOĂ liĂªn káº¿t phiáº¿u gá»‘c (nguá»“n ghi DBNull), khĂ´ng pháº£i bá» qua.
            h.OldStockInID = string.IsNullOrWhiteSpace(dto.OldStockInID) ? null : dto.OldStockInID!.Trim();
            // â ï¸ KHĂ”NG ghi Status â€” nguá»“n khĂ´ng Ä‘á»¥ng tá»›i.
            // #1086: SerStockInUpdate (StockIn.cs:1463) chi ghi LogLUDateTime/LogLUBy khi SUA.
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = (partnerUserCode ?? "system").Trim();

            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockInNo, status = h.Status, note = "Sá»­a phiáº¿u KHĂ”NG Ä‘á»•i tráº¡ng thĂ¡i (Ä‘Ăºng nguá»“n)." });
        }).RequireAuthorization();


        app.MapDelete("/api/stockins/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == no);
            if (h is null) return Results.NotFound(new { no });

            if (h.Status != "1" && h.Status != "5")
                return Results.BadRequest(new { error = "Chá»‰ xoĂ¡ Ä‘Æ°á»£c phiáº¿u nháº­p á»Ÿ tráº¡ng thĂ¡i Má»›i táº¡o (1) hoáº·c Huá»· (5).",
                    code = "Ser_Inv_StockIn_NotPending",   // CheckStockInNotPending (nháº­n Pending HOáº¶C Reject) â€” SerStockInDelete (StockIn.cs:2163)
                    status = h.Status, statusName = stockInStatusNames.TryGetValue(h.Status ?? "", out var sn) ? sn : null });

            // Phiáº¿u Ä‘iá»u chá»‰nh trá» vá» phiáº¿u gá»‘c: nguá»“n CHá»ˆ kiá»ƒm tra phiáº¿u gá»‘c cĂ²n khĂ´ng, KHĂ”NG cháº·n xoĂ¡.
            string? warn = null;
            if (!string.IsNullOrWhiteSpace(h.OldStockInID))
            {
                var oldExists = await db.PartStockIns.AnyAsync(x => x.OrgId == t.OrgId && x.StockInNo == h.OldStockInID);
                if (!oldExists) warn = "KhĂ´ng tĂ¬m tháº¥y phiáº¿u nháº­p gá»‘c " + h.OldStockInID + " mĂ  phiáº¿u nĂ y Ä‘iá»u chá»‰nh.";
            }

            // Nguá»“n xoĂ¡ DĂ’NG CHI TIáº¾T trÆ°á»›c, rá»“i má»›i xoĂ¡ Ä‘áº§u phiáº¿u.
            var lines = await db.PartStockInLines.Where(x => x.OrgId == t.OrgId && x.StockInId == h.Id).ToListAsync();
            db.PartStockInLines.RemoveRange(lines);
            db.PartStockIns.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { stockInNo = no, deletedLines = lines.Count, warning = warn });
        }).RequireAuthorization();


        app.MapPost("/api/stockins/{no}/reject", async (string no, StockRejectDto dto, AppDbContext db, ITenantContext t, HttpContext http) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(dto.Reason)) return Results.BadRequest(new { error = "Báº¡n chÆ°a nháº­p lĂ½ do há»§y phiáº¿u nháº­p." });
            // #417 HUá»¶ = `SerStockInReject` (StockIn.cs:4689 â€” hĂ m WS LIVE; ghi chĂº cÅ© trá» :6476 lĂ  báº£n KHĂC, Ä‘Ă£ lá»—i thá»i):
            //   (a) FrmStockInModify chá»‰ Báº¬T btnReject khi phiáº¿u Finished (:415-422) vĂ  biz cáº§n PartInstance INSTOCK cá»§a phiáº¿u (chá»‰ sinh lĂºc
            //       Káº¿t thĂºc â€” phiáº¿u chÆ°a káº¿t thĂºc â‡’ Rows[0] vÄƒng) â‡’ chá»‰ huá»· phiáº¿u "3".
            //   (b) Má»—i dĂ²ng: CheckStockInPartInstanceReject â€” phá»¥ tĂ¹ng cá»§a phiáº¿u Ä‘Ă£ XUáº¤T (OUTSTOCK) â‡’ Ser_Inv_PartInstancePartOutNotReject;
            //       rá»“i PartInstance â†’ REJECT vĂ  Ser_Inv_StockBalance.InStockQuantity âˆ’= SL (HOĂ€N Tá»’N). MiniHTC khĂ´ng theo dĂµi tá»«ng chiáº¿c
            //       â‡’ tÆ°Æ¡ng Ä‘Æ°Æ¡ng: tá»“n (kho, mĂ£, vá»‹ trĂ­) < SL nháº­p = Ä‘Ă£ xuáº¥t má»™t pháº§n â‡’ cháº·n; ngÆ°á»£c láº¡i OnHand âˆ’= SL.
            //   (c) Issue 968 tráº£ DeliveryQuantity Ä‘Æ¡n Ä‘áº·t PT (#411). đŸ“Œ Ná»¢: SP_SharePart_Detail, xoĂ¡ giĂ¡ vá»‘n (DeletePartCost).
            if (h.Status != "3")
                return Results.BadRequest(new { error = "Chá»‰ huá»· Ä‘Æ°á»£c phiáº¿u nháº­p Ä‘Ă£ Káº¿t thĂºc (3).", code = "SerStockInReject", h.Status });
            var who = http.User.Identity?.Name ?? http.User.FindFirst("email")?.Value ?? "system";
            var siLines = await db.PartStockInLines.AsNoTracking().Where(l => l.OrgId == t.OrgId && l.StockInId == h.Id).ToListAsync();
            var stocks = new List<(PartStock S, decimal Q)>();
            foreach (var l in siLines)
            {
                var loc = l.Location ?? "";
                var st = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == h.WarehouseCode && x.PartCode == l.PartCode && (x.Location ?? "") == loc);
                if (st is null || st.OnHand < l.Quantity)
                    return Results.BadRequest(new { error = $"Phá»¥ tĂ¹ng {l.PartCode} cá»§a phiáº¿u Ä‘Ă£ xuáº¥t kho, khĂ´ng huá»· Ä‘Æ°á»£c phiáº¿u nháº­p.", code = "Ser_Inv_PartInstancePartOutNotReject", l.PartCode, onHand = st?.OnHand ?? 0, l.Quantity });
                stocks.Add((st, l.Quantity));
            }
            foreach (var (st, q) in stocks) { st.OnHand -= q; st.UpdatedAt = DateTime.Now; }
            h.Status = "5";
            object? orderEffect = await SerPartOrderApplyStockIn(db, t.OrgId, h, siLines, reject: true, who: who);
            h.Status = "5"; h.RejectReason = dto.Reason!.Trim(); h.RejectedBy = who; h.RejectedAt = DateTime.Now;
            // #1151: nguá»“n SerStockInReject (StockIn.cs:4689-4780) ghi LogLUDateTime/LogLUBy = strPartnerUserCode
            // trong CĂ™NG alColumnEffective vá»›i Status/RejectBy â€” port cÅ© hoĂ n toĂ n bá» sĂ³t 2 cá»™t nháº­t kĂ½.
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockInNo, status = h.Status, h.OrderPartId, orderEffect });
        }).RequireAuthorization();


        // Tá»“n kho phá»¥ tĂ¹ng (Ser_Inv_PartStock â€” bĂ¡o cĂ¡o tá»“n, Ä‘á»c bá»Ÿi FrmPartStockSearch/ReportStockBalance)
        app.MapGet("/api/partstock", async (AppDbContext db, ITenantContext t, string? warehouse, string? part) =>
        {
            var q = db.PartStocks.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(warehouse)) q = q.Where(s => s.WarehouseCode == warehouse);
            if (!string.IsNullOrWhiteSpace(part)) q = q.Where(s => s.PartCode.Contains(part.ToUpper()));
            var items = await q.OrderBy(s => s.PartCode).Take(1000).Select(s => new { s.WarehouseCode, s.PartCode, s.PartName, s.Location, s.OnHand, s.UpdatedAt }).ToListAsync();   // #1297 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== đŸ”´ #271 LSC CHá»œ Äá»’NG Bá»˜ SANG VELOCA =====
        // Nguá»“n: `BizCarSv.ZTemp.cs:17199` (tĂ¬m danh sĂ¡ch) vĂ  `:17556` (láº¥y má»™t LSC).
        // đŸ”´ **THAY Äá»”I 20260323 CHá»ˆ CĂ“ TRĂN MĂY 150** â€” báº£n laptop váº«n lĂ  dĂ²ng cÅ©, dĂ²ng cÅ© nay bá»‹ comment láº¡i:
        //     cÅ© : `Status not in ('CRE', 'REJ', 'NORE', 'PAID', 'FNS')`
        //     má»›i: `Status not in ('CRE', 'REJ', 'NORE',         'FNS')`   // 20260323
        //   â‡’ **LSC ÄĂƒ THANH TOĂN (`PAID`) NAY ÄÆ¯á»¢C Äá»’NG Bá»˜**, trÆ°á»›c Ä‘Ă¢y bá»‹ loáº¡i. ÄĂ¢y lĂ  ná»›i Ä‘iá»u kiá»‡n nghiá»‡p vá»¥,
        //     khĂ´ng pháº£i sá»­a lá»—i cĂº phĂ¡p â€” port theo báº£n 150 (canonical, xem #269).
        // â ï¸ Bá»‘n mĂ£ bá»‹ loáº¡i KHĂ”NG pháº£i "tráº¡ng thĂ¡i xáº¥u": `FNS` (Ä‘Ă£ giao xe) bá»‹ loáº¡i vĂ¬ Ä‘Ă£ xong háº³n, cĂ²n `CRE`
        //   (má»›i táº¡o) vĂ¬ chÆ°a cĂ³ gĂ¬ Ä‘á»ƒ Ä‘á»“ng bá»™. Äá»«ng suy tá»« tĂªn tráº¡ng thĂ¡i.
        // â ï¸ Cá» `SyncVelocaFlag` CHá»ˆ Ä‘Æ°á»£c lá»c á»Ÿ nhĂ¡nh Láº¤Y Má»˜T LSC (chá»‘ng Ä‘á»“ng bá»™ láº·p), nhĂ¡nh tĂ¬m danh sĂ¡ch
        //   **khĂ´ng** lá»c â€” giá»¯ Ä‘Ăºng sá»± báº¥t Ä‘á»‘i xá»©ng Ä‘Ă³, tham sá»‘ `unsynced` Ä‘á»ƒ chá»n.
        app.MapGet("/api/repairorders/veloca-pending", async (AppDbContext db, ITenantContext t,
            string? ro, DateTime? checkInFrom, DateTime? checkInTo, bool? unsynced) =>
        {
            // Bá»‘n mĂ£ bá»‹ loáº¡i â€” nguyĂªn vÄƒn nguá»“n báº£n 150 (KHĂ”NG cĂ²n PAID).
            var excluded = new[] { "Created", "Rejected", "NotResponding", "Finished" };
            var qy = db.RepairOrders.Where(x => x.OrgId == t.OrgId && !excluded.Contains(x.Status));
            if (!string.IsNullOrWhiteSpace(ro)) qy = qy.Where(x => x.RONo == ro!.Trim().ToUpperInvariant());
            if (checkInFrom.HasValue) qy = qy.Where(x => x.CheckInDate >= checkInFrom.Value);
            if (checkInTo.HasValue) qy = qy.Where(x => x.CheckInDate <= checkInTo.Value);
            // Chá»‘ng Ä‘á»“ng bá»™ láº·p: chá»‰ nhĂ¡nh láº¥y má»™t LSC cá»§a nguá»“n má»›i cĂ³ Ä‘iá»u kiá»‡n nĂ y.
            if (unsynced == true) qy = qy.Where(x => x.SyncVelocaFlag == null || x.SyncVelocaFlag == "0");

            var items = await qy.OrderBy(x => x.Id).Take(500).Select(x => new
            {
                x.Id, x.RONo, x.LicensePlate, x.Vin, x.CusName, x.Status, x.CheckInDate, x.SyncVelocaFlag,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, excludedStatuses = excluded, items });
        }).RequireAuthorization();


        // #271 ÄĂ¡nh dáº¥u Ä‘Ă£ Ä‘á»“ng bá»™ Veloca (bá»™ Ä‘á»“ng bá»™ gá»i láº¡i). Nguá»“n khĂ´ng cĂ³ hĂ m riĂªng â€” cá» Ä‘Æ°á»£c ghi trong
        //   chĂ­nh luá»“ng Ä‘á»“ng bá»™; MiniHTC chÆ°a port táº§ng gá»i Veloca (Ä‘Ă£ ghi ná»£) nĂªn tĂ¡ch ra má»™t endpoint.
        app.MapPost("/api/repairorders/{no}/veloca-synced", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no.Trim().ToUpperInvariant());
            if (r is null) return Results.NotFound(new { no });
            r.SyncVelocaFlag = "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, r.SyncVelocaFlag });
        }).RequireAuthorization();

        app.MapGet("/api/receptions", async (AppDbContext db, ITenantContext t, string? status, string? plate, string? dealerCode) =>
        {
            var q = db.Receptions.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.ReceptionFStatus == status);
            if (!string.IsNullOrWhiteSpace(plate)) q = q.Where(r => r.PlateNo.Contains(plate.ToUpper()));
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(r => r.DealerCode == dealerCode);
            var rows = await q.OrderByDescending(r => r.Id).Take(500).AsNoTracking().ToListAsync();

            // ===== đŸ”´ #310 Má»˜T PHIáº¾U TIáº¾P NHáº¬N cĂ³ thá»ƒ sinh NHIá»€U Lá»†NH Sá»¬A CHá»®A =====
            // Nguá»“n `Ser_ReceptionF_Delivery` (`Tab.cs:8487`) KHĂ”NG Ä‘á»c má»™t cá»™t lá»‡nh Ä‘Ă£ lÆ°u; nĂ³ TĂNH:
            //   `select top 1 t_ro.RONo from Ser_RO t_ro where t.ReceptionFNo = t_ro.ReceptionFNo`
            //   `order by t_ro.CreatedDate desc`
            // â‡’ mĂ n giao xe luĂ´n hiá»‡n **lá»‡nh Táº O Gáº¦N NHáº¤T** cá»§a phiáº¿u, khĂ´ng pháº£i lá»‡nh Ä‘Æ°á»£c gáº¯n tay láº§n cuá»‘i.
            // â ï¸ DĂ²ng Ä‘á»c tháº³ng `--, ro.RONo` náº±m ngay trĂªn vĂ  **Ä‘Ă£ bá»‹ comment** â€” luáº­t B: port dĂ²ng ÄANG CHáº Y.
            // đŸ†• TĂ¬m ra nhá» sweep `top 1` lá»‡ch trá»¥c (#308) sau khi **sá»­a regex báº¯t `order by` xuá»‘ng dĂ²ng** (#310).
            // â ï¸ `RONO` (cá»™t cÅ©, gáº¯n tay qua `/linkro`) GIá»® Láº I Ä‘á»ƒ khĂ´ng vá»¡ client; `roNoLatest` má»›i lĂ  sá»‘ nguá»“n hiá»‡n.
            var recNos = rows.Select(r => r.ReceptionFNo).ToList();
            var roByReception = (await db.RepairOrders
                    .Where(x => x.OrgId == t.OrgId && x.ReceptionFNo != null && recNos.Contains(x.ReceptionFNo))
                    .Select(x => new { x.ReceptionFNo, x.RONo, x.CreatedAt })
                    .ToListAsync())
                .GroupBy(x => x.ReceptionFNo!)
                // #310d: giá»¯ Cáº¢ NHĂ“M, khĂ´ng chá»‰ dĂ²ng Ä‘áº§u â€” vĂ¬ quan há»‡ lĂ  1-NHIá»€U thĂ¬ sá»‘ lÆ°á»£ng cÅ©ng lĂ  thĂ´ng tin.
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CreatedAt).ToList());

            var items = rows.Select(r => new
            {
                r.ReceptionFNo, r.PlateNo, r.ModelName, r.CusName, r.CusAddress, r.CusPhoneNo, r.CusRequest,
                r.RONO, r.AppNo, r.ReceptionFStatus, r.CreatedDateTime, r.DeliveryDateTime,
                r.AppStatus, r.CreatedBy, r.LUDateTime, r.LUBy, r.LogLUDateTime, r.LogLUBy,   // master #355
                r.Km, r.FuelLevel, r.LevelOfInspection, r.BackRepairStatus, r.WarrantlyStatus, r.InsuaranceStatus, r.RemarkErrOrther,
                r.CusID, r.CarID, r.DealerCode, r.BodyPaintFilePath, r.CardNo, r.MemberNo, r.CardType,
                r.DeliveryBy, r.Remark,   // #1444 Â§12
                // â ï¸ #310d: `roCount` pháº£i lĂ  Sá» THáº¬T. Báº£n Ä‘áº§u tĂ´i tráº£ 0/1 theo "cĂ³ máº·t trong Dictionary" â€”
                //   tĂªn trÆ°á»ng há»©a má»™t phĂ©p Äáº¾M mĂ  giĂ¡ trá»‹ chá»‰ lĂ  cá» tá»“n táº¡i (Ä‘Ăºng lá»›p lá»—i C0-â€¦tricesimusoctavus).
                roNoLatest = roByReception.TryGetValue(r.ReceptionFNo, out var lr) ? lr[0].RONo : null,
                roCount = roByReception.TryGetValue(r.ReceptionFNo, out var all) ? all.Count : 0,
            }).ToList();
            return Results.Ok(new { count = items.Count, pending = items.Count(x => x.ReceptionFStatus == "P"),
                note = "roNoLatest = lá»‡nh Táº O Gáº¦N NHáº¤T cá»§a phiáº¿u (Ä‘Ăºng nguá»“n); RONO lĂ  cá»™t gáº¯n tay cÅ©, giá»¯ cho client cÅ©.",
                items });
        }).RequireAuthorization();


        app.MapGet("/api/receptions/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == no);
            if (r is null) return Results.NotFound(new { no });
            var dtl = await db.ReceptionFDtls.Where(x => x.OrgId == t.OrgId && x.ReceptionFNo == no).OrderBy(x => x.Id)
                .Select(x => new { x.ReceptionFAudCode, x.ReceptionFAudType, x.ReceptionAudStatus, x.DeliveryAudStatus, x.ReceptionFStatusDtl, x.Remark, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            var files = await db.ReceptionFAttachFiles.Where(x => x.OrgId == t.OrgId && x.ReceptionFNo == no).OrderBy(x => x.Id)
                .Select(x => new { x.FileIndex, x.ReceptionFileType, x.ReceptionFilePath, x.ReceptionFileName, x.Remark, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { header = r, Ser_ReceptionFDtl = dtl, Ser_ReceptionFAttachFile = files });
        }).RequireAuthorization();


        app.MapPost("/api/receptions", async (ReceptionDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            var no = string.IsNullOrWhiteSpace(dto.ReceptionFNo) ? "RCP" + now.ToString("yyMMddHHmmss") : dto.ReceptionFNo.Trim().ToUpperInvariant();
            if (await db.Receptions.AnyAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == no))
                return Results.BadRequest(new { error = $"Phiáº¿u {no} Ä‘Ă£ tá»“n táº¡i.", ReceptionFNo = no });
            // Mst_Dealer_CheckDB(strDealerCode, FlagExist = Yes, FlagActive = Active)
            var dealer = (dto.DealerCode ?? "").Trim();
            if (!await db.Dealers.AnyAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealer && d.Status == "1"))
                return Results.BadRequest(new { error = $"Äáº¡i lĂ½ '{dealer}' khĂ´ng tá»“n táº¡i hoáº·c ngá»«ng hoáº¡t Ä‘á»™ng.", code = "Mst_Dealer_CheckDB", DealerCode = dealer });
            // CheckExistCarID (Ser_Car)
            var carId = (dto.CarID ?? "").Trim();
            var car = carId.Length == 0 ? null : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarID == carId);
            if (car is null) return Results.BadRequest(new { error = $"Xe '{carId}' khĂ´ng tá»“n táº¡i (Ser_Car).", code = "CheckExistCarID", CarID = carId });

            // ===== đŸ”´ #522 Bá»N GUARD Cá»¦A Báº¢N LIVE 2021 MĂ€ Báº¢N PORT CÅ¨ THIáº¾U Háº²N =====
            // Nguá»“n: `Ser_ReceptionF_ReceptionX_New20210727` (`BizCarSv.ZTemp.cs:21199`), khá»‘i `#region // Check Input`
            //   (Ä‘á»c Ä‘Æ°á»£c nguyĂªn vÄƒn â€” Ä‘Ăºng luáº­t #403, khĂ´ng suy Ä‘oĂ¡n):
            //     `Mst_Dealer_CheckDB(â€¦ TConst.Flag.Yes, TConst.Flag.Active â€¦)` â‡’ Ä‘áº¡i lĂ½ pháº£i **tá»“n táº¡i VĂ€ Ä‘ang hoáº¡t Ä‘á»™ng**
            //     `this.CheckExistCarID(â€¦ strCarID â€¦)`                        â‡’ xe pháº£i **cĂ³ tháº­t**
            //     `Ser_App_CheckDB(â€¦ TConst.Flag.Yes, "1, 2" â€¦)`              â‡’ lá»‹ch háº¹n pháº£i á»Ÿ **tráº¡ng thĂ¡i 1 hoáº·c 2**
            //     `if (!(strLevelOfInspection.Equals("1") || â€¦("2") || â€¦("3"))) throw`
            //         `Ser_ReceptionF_CheckInput_InvalidLevelOfInspection`
            // đŸ”´ Báº£n port cÅ© chá»‰ kiá»ƒm **lá»‹ch háº¹n cĂ³ tá»“n táº¡i**, khĂ´ng kiá»ƒm **tráº¡ng thĂ¡i** â‡’ nháº­n Ä‘Æ°á»£c lá»‹ch háº¹n
            //   **Ä‘Ă£ huá»· (4)** hoáº·c **Ä‘Ă£ tiáº¿p nháº­n rá»“i (3)** â‡’ tiáº¿p nháº­n trĂ¹ng/tiáº¿p nháº­n trĂªn lá»‹ch Ä‘Ă£ huá»·.
            // â ï¸ Guard má»©c kiá»ƒm tra lĂ  **danh sĂ¡ch Ä‘Ă³ng "1"/"2"/"3"** vĂ  **khĂ´ng cho rá»—ng** â€” nguá»“n nĂ©m lá»—i ngay.
            //   MiniHTC chá»‰ Ă©p khi client cĂ³ gá»­i (giá»¯ tÆ°Æ¡ng thĂ­ch), vĂ  nĂªu cá» `levelOfInspectionRequiredInSource`.
            const string kAppStatusAllowForReception = "1, 2";   // háº±ng literal cá»§a nguá»“n, chĂ©p nguyĂªn vÄƒn
            if (!string.IsNullOrWhiteSpace(dto.LevelOfInspection)
                && dto.LevelOfInspection!.Trim() is not ("1" or "2" or "3"))
                return Results.BadRequest(new { error = "Ser_ReceptionF_CheckInput_InvalidLevelOfInspection" });
            if (!string.IsNullOrWhiteSpace(dto.DealerCode))
            {
                var dl = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dto.DealerCode!.Trim());
                if (dl is null) return Results.BadRequest(new { error = "Mst_Dealer_CheckDB: khĂ´ng tĂ¬m tháº¥y Ä‘áº¡i lĂ½ " + dto.DealerCode });
                if (dl.FlagActive != "1") return Results.BadRequest(new { error = "Mst_Dealer_CheckDB: Ä‘áº¡i lĂ½ ngá»«ng hoáº¡t Ä‘á»™ng " + dto.DealerCode });
            }
            if (!string.IsNullOrWhiteSpace(dto.CarID))
            {
                var carOk = await db.ServiceCars.AnyAsync(x => x.OrgId == t.OrgId && x.CarID == dto.CarID!.Trim());
                if (!carOk) return Results.BadRequest(new { error = "CheckExistCarID: khĂ´ng tĂ¬m tháº¥y xe " + dto.CarID });
            }

            var lvl = (dto.LevelOfInspection ?? "").Trim();
            if (lvl is not ("1" or "2" or "3"))
                return Results.BadRequest(new { error = "Cáº¥p kiá»ƒm tra pháº£i lĂ  1, 2 hoáº·c 3.", code = "Ser_ReceptionF_CheckInput_InvalidLevelOfInspection", LevelOfInspection = lvl });
            decimal km = decimal.TryParse((dto.Km ?? "").Trim(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var k) ? k : 0m;
            var r = new Reception
            {
                OrgId = t.OrgId, ReceptionFNo = no,
                PlateNo = (string.IsNullOrWhiteSpace(dto.PlateNo) ? car.PlateNo ?? "" : dto.PlateNo).Trim().ToUpperInvariant(),
                ModelName = dto.ModelName ?? car.ModelCode, CusName = dto.CusName ?? car.CusName, CusAddress = dto.CusAddress, CusPhoneNo = dto.CusPhoneNo ?? car.CusMobile,
                DealerCode = dealer, CusID = string.IsNullOrWhiteSpace(dto.CusID) ? null : dto.CusID.Trim(), CarID = carId, Km = km,
                FuelLevel = (dto.FuelLevel ?? "").Trim(), LevelOfInspection = lvl,
                AppStatus = RcpFlag(dto.AppStatus), BackRepairStatus = RcpFlag(dto.BackRepairStatus),
                WarrantlyStatus = RcpFlag(dto.WarrantlyStatus), InsuaranceStatus = RcpFlag(dto.InsuaranceStatus),
                CusRequest = (dto.CusRequest ?? "").Trim(), BodyPaintFilePath = (dto.BodyPaintFilePath ?? "").Trim(), Remark = (dto.Remark ?? "").Trim(),
                CreatedDateTime = now, CreatedBy = who, DeliveryDateTime = null, DeliveryBy = null,
                LUDateTime = now, LUBy = who, ReceptionFStatus = "P", LogLUDateTime = now, LogLUBy = who,
                // merge session-a #271/#522/#1039
                AppNo = string.IsNullOrWhiteSpace(dto.AppNo) ? null : dto.AppNo!.Trim(), RemarkErrOrther = dto.RemarkErrOrther,
                CardNo = dto.CardNo, MemberNo = dto.MemberNo, CardType = dto.CardType
            };
            db.Receptions.Add(r);
            foreach (var d in dto.Ser_ReceptionFDtl ?? new())
                db.ReceptionFDtls.Add(new ReceptionFDtl
                {
                    OrgId = t.OrgId, ReceptionFNo = no, ReceptionFAudCode = (d.ReceptionFAudCode ?? "").Trim().ToUpperInvariant(),
                    ReceptionFAudType = (d.ReceptionFAudType ?? "").Trim().ToUpperInvariant(), ReceptionAudStatus = RcpFlag(d.ReceptionAudStatus),
                    DeliveryAudStatus = null, ReceptionFStatusDtl = "P", Remark = d.Remark, LogLUDateTime = now, LogLUBy = who
                });
            foreach (var f in dto.Ser_ReceptionFAttachFile ?? new())
                db.ReceptionFAttachFiles.Add(new ReceptionFAttachFile
                {
                    OrgId = t.OrgId, ReceptionFNo = no, FileIndex = (f.FileIndex ?? "").Trim().ToUpperInvariant(), ReceptionFilePath = f.ReceptionFilePath,
                    ReceptionFileName = f.ReceptionFileName, ReceptionFileType = (f.ReceptionFileType ?? "").Trim().ToUpperInvariant(), Remark = f.Remark,
                    LogLUDateTime = now, LogLUBy = who
                });

            // đŸ”´ #271 ÄĂ“NG Lá»CH Háº¸N á» HCC â€” nguá»“n gá»i `HCC_Appointment_FinishOSX` ngay trong hĂ m tiáº¿p nháº­n,
            //   **cĂ³ Ä‘iá»u kiá»‡n `if (!IsNullOrEmpty(strAppId))`** â‡’ khĂ¡ch vĂ£ng lai (khĂ´ng háº¹n trÆ°á»›c) khĂ´ng Ä‘áº©y gĂ¬.
            //   ÄĂ¢y lĂ  váº¿ ÄĂ“NG cá»§a cáº·p má»Ÿ/Ä‘Ă³ng: má»Ÿ khi táº¡o lá»‹ch háº¹n (#270), Ä‘Ă³ng khi xe tháº­t sá»± tá»›i.
            string? appPush = null;
            if (r.AppNo is not null)
            {
                var app = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == r.AppNo);
                if (app is null) return Results.BadRequest(new { error = "KhĂ´ng tĂ¬m tháº¥y lá»‹ch háº¹n: " + r.AppNo });
                // #522: nguá»“n cĂ²n cháº·n theo TRáº NG THĂI lá»‹ch háº¹n â€” thiáº¿u guard nĂ y thĂ¬ tiáº¿p nháº­n Ä‘Æ°á»£c cáº£ lá»‹ch Ä‘Ă£ huá»·.
                if (!kAppStatusAllowForReception.Split(',').Select(x => x.Trim()).Contains(app.AppStatus))
                    return Results.BadRequest(new
                    {
                        error = "Ser_App_CheckDB: lá»‹ch háº¹n khĂ´ng á»Ÿ tráº¡ng thĂ¡i cho phĂ©p tiáº¿p nháº­n.",
                        appStatus = app.AppStatus, allowed = kAppStatusAllowForReception,
                    });
                app.HCCFinishStatus = "P";      // chá» Ä‘áº©y lá»‡nh Ä‘Ă³ng sang HCC
                appPush = app.HCCFinishStatus;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReceptionFNo, r.PlateNo, r.ReceptionFStatus, r.LevelOfInspection, r.Km,
                r.AppNo, hccFinishStatus = appPush, r.RemarkErrOrther, r.CardNo, r.MemberNo, r.CardType });   // merge session-a #271/#1039
        }).RequireAuthorization();


        // Gáº¯n RO (kiá»ƒm tra RO tá»“n táº¡i â€” tĂ­ch há»£p RepairOrder)
        // ===== đŸ”´đŸ”´đŸ”´ #772 `Ser_ReceptionF_Delete_New20180921` â€” XOĂ PHIáº¾U TIáº¾P NHáº¬N =====
        // Vá» bá»c `BizCarSv.ZTemp.cs:22960-23077` md5 `994a7f63` â†’ thĂ¢n tháº­t **`Ser_ReceptionF_DeleteX_New20180921`**
        // (`:22748-22959` md5 `086997a4`, 193 dĂ²ng active). XoĂ¡ trĂªn **cáº£ ba** CSDL: `_dbMain` Â· `_dbWH` Â· `_dbDealer`.
        //
        // đŸ”´đŸ”´đŸ”´ **XOĂ TRÆ¯á»C â€” Há»I "CĂ“ ÄÆ¯á»¢C XOĂ KHĂ”NG" SAU**
        //   Thá»© tá»± tháº­t trong hĂ m X: ba cĂ¢u `delete t â€¦` cháº¡y qua `_dbMain.ExecQuery` (`:147`), `_dbWH.ExecQuery` (`:151`),
        //   `_dbDealer.ExecQuery` (`:157`) â€” **rá»“i má»›i** tá»›i khá»‘i cuá»‘i:
        //     `#region // Chá»‰ Ä‘Æ°á»£c xĂ³a phiáº¿u tiáº¿p nháº­n khi phiáº¿u tiáº¿p nháº­n chÆ°a lĂ m bĂ¡o giĂ¡:`
        //     `select top 1 * from Ser_RO t where 1=1 and t.ReceptionFNo = @strReceptionFNo;`
        //     `if (dtDB_Ser_RO.Rows.Count > 0) throw â€¦Ser_ReceptionF_DeleteX_ExistRONotDeleter;`
        //   â‡’ **Náº·ng hÆ¡n #754**: á»Ÿ Ä‘Ă³ guard kiá»ƒm *dá»¯ liá»‡u Ä‘áº§u vĂ o*; á»Ÿ Ä‘Ă¢y guard tráº£ lá»i Ä‘Ăºng cĂ¢u há»i **"cĂ³ Ä‘Æ°á»£c phĂ©p xoĂ¡
        //     hay khĂ´ng"** â€” vĂ  nĂ³ Ä‘Æ°á»£c há»i **sau khi Ä‘Ă£ xoĂ¡ xong á»Ÿ ba CSDL**.
        //   âª **Transaction cá»©u Ä‘Æ°á»£c**: vá» bá»c khai `bNeedTransaction_Main/_WH/_Dealer` **Ä‘á»u `= true`**, vĂ  `catch` gá»i
        //     `RollbackSafety` cho cáº£ ba â‡’ trong váº­n hĂ nh hiá»‡n táº¡i dá»¯ liá»‡u Ä‘Æ°á»£c huá»· sáº¡ch.
        //   đŸ•“ **Vá»¡ khi nĂ o**: Ä‘Ăºng lĂºc má»™t cá» bá»‹ Ä‘áº·t `false` â€” chĂ­nh lĂ  nhá»¯ng gĂ¬ Ä‘Ă£ xáº£y ra á»Ÿ `JDPowerTerm_Update` (#742).
        //     Ghi Ä‘Ăºng má»©c: **rá»§i ro cĂ³ Ä‘iá»u kiá»‡n**, khĂ´ng pháº£i bug Ä‘ang xáº£y ra.
        //
        // đŸ”´đŸ”´ **GUARD Äá»ŒC Má»˜T CSDL NHÆ¯NG XOĂ BA**: cĂ¢u kiá»ƒm cháº¡y trĂªn `_dbDealer` (dĂ²ng active), trong khi lá»‡nh xoĂ¡ Ä‘Ă¡nh
        //   vĂ o cáº£ ba. â‡’ Phiáº¿u cĂ³ bĂ¡o giĂ¡ **á»Ÿ Main hoáº·c WH** nhÆ°ng **khĂ´ng cĂ³ á»Ÿ Dealer** thĂ¬ guard **khĂ´ng tháº¥y** â‡’ **váº«n xoĂ¡**.
        //   đŸ“Œ DĂ²ng ngay trĂªn lĂ  báº£n cÅ© **bá»‹ comment kĂ¨m ngĂ y**: `//DataTable dtDB_Ser_RO = _dbMain.ExecQuery(â€¦); //**2021-06-24**`
        //     â‡’ trÆ°á»›c Ä‘Ă¢y guard Ä‘á»c **Main**, ngĂ y 2021-06-24 Ä‘á»•i sang **Dealer**. Port dĂ²ng ACTIVE (Dealer), nhÆ°ng pháº£i
        //     ghi láº¡i: viá»‡c Ä‘á»•i nĂ y **thu háº¹p pháº¡m vi guard** tá»« CSDL trung tĂ¢m xuá»‘ng CSDL Ä‘áº¡i lĂ½.
        //
        // đŸ”´ **`select top 1 * from Ser_RO` KHĂ”NG `ORDER BY`** (#415): chá»‰ dĂ¹ng Ä‘á»ƒ kiá»ƒm tá»“n táº¡i thĂ¬ vĂ´ háº¡i, **nhÆ°ng**
        //   thĂ´ng bĂ¡o lá»—i láº¡i nhĂ©t `dtDB_Ser_RO.Rows[0]["**RONo**"]` vĂ o `alParamsCoupleError` â‡’ ngÆ°á»i dĂ¹ng tháº¥y **má»™t sá»‘ RO
        //   báº¥t ká»³** trong nhĂ³m vĂ  dá»… tÆ°á»Ÿng Ä‘Ă³ lĂ  RO duy nháº¥t cháº·n viá»‡c xoĂ¡.
        // đŸ”´ **TĂN HĂ€M TRONG LOG Rá»¤NG Háº¬U Tá»**: `strFunctionName = "Ser_ReceptionF_Delete"` (thiáº¿u `_New20180921`).
        //   âª Nháº¹ hÆ¡n #755: grep toĂ n `TERP.BizCarSv` cho tháº¥y báº£n khĂ´ng háº­u tá»‘ **chá»‰ tá»“n táº¡i trong `Web References/`**
        //     (proxy cá»§a há»‡ khĂ¡c) â‡’ **khĂ´ng trĂ¹ng hĂ m tháº­t nĂ o trong CarSv**, nĂªn log chá»‰ má» chá»© khĂ´ng láº«n.
        // đŸ”´ **Tá»ª Vá»°NG Láº  á» TĂN REGION**: `#region // Se**D**_ReceptionF_**Delivery**X:` bá»c lá»i gá»i `Ser_ReceptionF_**Delete**X_â€¦`
        //   â‡’ sai cáº£ tiá»n tá»‘ (`SeD`) láº«n Ä‘á»™ng tá»« (`Delivery` vs `Delete`) â‡’ khá»‘i chĂ©p tá»« hĂ m **giao xe** (há» #744/#745/#754).
        // âªâª **KIá»‚M TRA Ă‚M TĂNH KĂˆM THEO â€” cáº·p `SpSharePartGet` â†” `SpSharePartGet_WH` thĂ¬ LĂ€NH**:
        //   `PartOrder.cs:5554-5772` md5 `522a4b74` â†” `WH.cs:30177-30390` md5 `45bfdc50`; DIFF trá»n hĂ m chá»‰ ra **handle**
        //   (`_dbMain` vs `_dbWH`) vĂ  **má»™t dĂ²ng comment**: `// láº¥y trĂªn main. vĂ¬ lĂ  nghiá»‡p vá»¥ chia sáº»`.
        //   â‡’ Báº£n thÆ°á»ng **cá»‘ Ă½** Ä‘á»c `_dbMain` (khĂ´ng pháº£i `_dbDealer`) vĂ¬ chia sáº» phá»¥ tĂ¹ng lĂ  **nghiá»‡p vá»¥ liĂªn Ä‘áº¡i lĂ½**.
        //     KhĂ´ng cĂ³ báº£n `_Dealer` â‡’ Ä‘áº¡i lĂ½ muá»‘n xem danh sĂ¡ch chia sáº» **pháº£i Ä‘i qua báº£n Main**. KhĂ¡c háº³n cáº·p á»Ÿ #771.
        // đŸ“Œ Mini: `DELETE /api/receptions/{no}` â€” **kiá»ƒm TRÆ¯á»C, xoĂ¡ SAU** (khĂ¡c nguá»“n CĂ“ CHá»¦ Ă) vĂ  **Ä‘áº¿m** sá»‘ RO cháº·n.
        app.MapDelete("/api/receptions/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var code = no.Trim();
            var rec = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == code);
            if (rec is null) return Results.NotFound(new { receptionNo = code });
            // đŸ“Œ KHĂC NGUá»’N CĂ“ CHá»¦ Ă: nguá»“n xoĂ¡ á»Ÿ ba CSDL rá»“i má»›i há»i "Ä‘Ă£ cĂ³ bĂ¡o giĂ¡ chÆ°a". Mini há»i trÆ°á»›c.
            var blockingRos = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.ReceptionFNo == code)
                .Select(r => r.RONo).ToListAsync();
            if (blockingRos.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Ser_ReceptionF_DeleteX_ExistRONotDeleter",
                    message = "Phiáº¿u tiáº¿p nháº­n Ä‘Ă£ cĂ³ lá»‡nh sá»­a chá»¯a/bĂ¡o giĂ¡, khĂ´ng Ä‘Æ°á»£c xoĂ¡.",
                    blockingCount = blockingRos.Count, blockingRos,
                    sourceShowsOnlyOneRo = "nguon dung select top 1 * roi lay Rows[0][RONo] => nguoi dung chi thay MOT so RO bat ky",
                });
            db.Receptions.Remove(rec);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                deleted = code,
                sourceDeletesBeforeChecking = "nguon chay 3 cau delete tren _dbMain + _dbWH + _dbDealer ROI MOI hoi da co bao gia chua; nang hon #754 vi day la guard tra loi CO DUOC XOA HAY KHONG",
                sourceSafeOnlyBecauseTransaction = "ba co bNeedTransaction_Main/_WH/_Dealer deu = true va catch RollbackSafety ca ba => rui ro CO DIEU KIEN, vo khi ai do dat false (nhu #742)",
                sourceGuardReadsDealerButDeletesThree = "cau kiem chay tren _dbDealer (dong active; ban cu doc _dbMain bi comment kem ngay 2021-06-24) trong khi xoa ca ba CSDL => bao gia chi co o Main/WH thi guard KHONG THAY",
                sourceLogsNameWithoutSuffix = "strFunctionName = Ser_ReceptionF_Delete (rung _New20180921); ban khong hau to chi ton tai trong Web References/ nen log chi MO chu khong lan (nhe hon #755)",
                sourceRegionVocabularyMismatch = "region ten SeD_ReceptionF_DeliveryX boc loi goi Ser_ReceptionF_DeleteX => khoi chep tu ham giao xe",
            });
        }).RequireAuthorization();

        app.MapPost("/api/receptions/{no}/linkro", async (string no, ReceptionLinkDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(dto.RONO)) return Results.BadRequest(new { error = "Cáº§n RONO." });
            var roNo = dto.RONO.Trim().ToUpperInvariant();
            var roExists = await db.RepairOrders.AnyAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (!roExists) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y RO {roNo}." });
            r.RONO = roNo;
            // #310: ghi Cáº¢ CHIá»€U NGÆ¯á»¢C lĂªn lá»‡nh â€” nguá»“n tra theo `Ser_RO.ReceptionFNo`, khĂ´ng theo cá»™t trĂªn phiáº¿u.
            //   Thiáº¿u bÆ°á»›c nĂ y thĂ¬ `roNoLatest` luĂ´n rá»—ng dĂ¹ Ä‘Ă£ gáº¯n lá»‡nh.
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is not null) ro.ReceptionFNo = r.ReceptionFNo;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReceptionFNo, r.RONO, linkedOnRo = ro is not null });
        }).RequireAuthorization();


        // Giao xe â€” Ser_ReceptionF_DeliveryX_New20180921
        app.MapPost("/api/receptions/{no}/deliver", async (string no, ReceptionDeliveryDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.ReceptionFStatus != "P")
                return Results.BadRequest(new { error = "Chá»‰ giao xe cho phiáº¿u Ä‘ang Tiáº¿p nháº­n (P).", code = "Ser_ReceptionF_CheckDB_StatusNotMatched", ReceptionFStatus = r.ReceptionFStatus });
            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            r.ReceptionFStatus = "A"; r.DeliveryDateTime = now; r.DeliveryBy = who;
            r.BodyPaintFilePath = (dto?.BodyPaintFilePath ?? "").Trim(); r.Remark = (dto?.Remark ?? "").Trim();
            r.LUDateTime = now; r.LUBy = who; r.LogLUDateTime = now; r.LogLUBy = who;
            var dtls = await db.ReceptionFDtls.Where(x => x.OrgId == t.OrgId && x.ReceptionFNo == no).ToListAsync();
            var updated = 0;
            foreach (var d in dto?.Ser_ReceptionFDtl ?? new())
            {
                var code = (d.ReceptionFAudCode ?? "").Trim().ToUpperInvariant(); var type = (d.ReceptionFAudType ?? "").Trim().ToUpperInvariant();
                foreach (var x in dtls.Where(x => x.ReceptionFAudCode == code && x.ReceptionFAudType == type))   // update â€¦ inner join theo 3 khoĂ¡
                {
                    x.DeliveryAudStatus = RcpFlag(d.DeliveryAudStatus); x.ReceptionFStatusDtl = "A"; x.Remark = d.Remark;
                    x.LogLUDateTime = now; x.LogLUBy = who; updated++;
                }
            }
            foreach (var f in dto?.Ser_ReceptionFAttachFile ?? new())
                db.ReceptionFAttachFiles.Add(new ReceptionFAttachFile
                {
                    OrgId = t.OrgId, ReceptionFNo = no, FileIndex = (f.FileIndex ?? "").Trim().ToUpperInvariant(), ReceptionFilePath = f.ReceptionFilePath,
                    ReceptionFileName = f.ReceptionFileName, ReceptionFileType = (f.ReceptionFileType ?? "").Trim().ToUpperInvariant(), Remark = f.Remark,
                    LogLUDateTime = now, LogLUBy = who
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReceptionFNo, r.ReceptionFStatus, r.DeliveryDateTime, r.DeliveryBy, dtlUpdated = updated });
        }).RequireAuthorization();


        // XoĂ¡ â€” Ser_ReceptionF_DeleteX_New20180921
        app.MapPost("/api/receptions/{no}/delete", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == no);
            if (r is null) return Results.NotFound(new { no });
            if (!string.IsNullOrWhiteSpace(r.RONO))
                return Results.BadRequest(new { error = "KhĂ´ng thá»ƒ xĂ³a phiáº¿u tiáº¿p nháº­n/giao xe Ä‘Ă£ táº¡o bĂ¡o giĂ¡!", code = "Ser_ReceptionF_DeleteX_ExistRONotDeleter", r.RONO });
            db.ReceptionFAttachFiles.RemoveRange(db.ReceptionFAttachFiles.Where(x => x.OrgId == t.OrgId && x.ReceptionFNo == no));
            db.ReceptionFDtls.RemoveRange(db.ReceptionFDtls.Where(x => x.OrgId == t.OrgId && x.ReceptionFNo == no));
            db.Receptions.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();


        // ===== Phiáº¿u xuáº¥t kho phá»¥ tĂ¹ng cho RO (Ser_RO_StockRequisition â€” port 1:1 FrmROStockRequisition) =====
        // GAP parity Ä‘Ă£ vĂ¡ (Ä‘á»‘i chiáº¿u BizCarSv.Inventory.cs Ser_ROStockRequisition_Get + FrmROStockRequisition.txtNo_KeyDown):
        // nguá»“n Bá» TIá»€N Tá» "LS-" (sá»‘ LSC) / "PX-" (sá»‘ phiáº¿u xuáº¥t) / "BG-" (sá»‘ bĂ¡o giĂ¡) TRÆ¯á»C khi khá»›p theo RONo.
        // TrÆ°á»›c khi vĂ¡, tĂ¬m báº±ng "LS-VNN054-..." hoáº·c "PX-..." luĂ´n ra rá»—ng vĂ¬ so tháº³ng chuá»—i cĂ³ tiá»n tá»‘.
        app.MapGet("/api/stockreqs", async (AppDbContext db, ITenantContext t, string? status, string? ro) =>
        {
            var q = db.StockReqs.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(s => s.Status == status);
            if (!string.IsNullOrWhiteSpace(ro))
            {
                var key = ro.Trim().ToUpperInvariant().Replace("LS-", "").Replace("PX-", "").Replace("BG-", "").Trim();
                q = q.Where(s => s.RONo.Contains(key));
            }
            var items = await q.OrderByDescending(s => s.Id).Take(500).Select(s => new
            {
                s.ReqNo, s.RONo, s.Status, s.CreatedAt, s.IssuedAt,
                lsNo = "LS-" + s.RONo,                                  // Ă´ txtLSNo cá»§a form gá»‘c
                roReStockRequisition = "PX-" + s.RONo,                  // FrmROStockRequisitionList column (SerROStockRequisition)
                statusName = s.Status == "ISSUED" ? "ÄĂ£ xuáº¥t" : "Chá» xuáº¥t", stkReqId = s.Id, roId = s.RONo,
                s.DealerCode, s.Assistant, s.PlateNo, s.FrameNo, s.Note, // GAP Ä‘Ă£ vĂ¡: 5 cá»™t form gá»‘c bá»‹ bá» sĂ³t
                lines = db.StockReqLines.Count(l => l.OrgId == t.OrgId && l.ReqId == s.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Táº¡o phiáº¿u; náº¿u FromRO=true tá»± kĂ©o phá»¥ tĂ¹ng cá»§a RO (tĂ­ch há»£p tháº­t vá»›i RepairOrder)
        app.MapPost("/api/stockreqs", async (StockReqDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.RONo)) return Results.BadRequest(new { error = "Cáº§n RONo." });
            var roNo = dto.RONo.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y RO {roNo}." });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            List<StockReqLine> pulled = new();
            if (dto.FromRO)
            {
                var roParts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == ro.Id).AsNoTracking().ToListAsync();
                pulled = roParts.Select(p => new StockReqLine { OrgId = t.OrgId, PartCode = p.PartCode, PartName = p.PartName, Quantity = p.NeedQty, Unit = p.Unit }).ToList();
            }
            if (lines.Count == 0 && pulled.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng phá»¥ tĂ¹ng (Ä‘áº·t fromRO=true Ä‘á»ƒ kĂ©o tá»« RO, hoáº·c gá»­i lines)." });
            var no = "PX-" + roNo;
            var h = new StockReq
            {
                OrgId = t.OrgId, ReqNo = no, RONo = roNo, Status = "Draft",
                // GAP Ä‘Ă£ vĂ¡: nháº­n 5 trÆ°á»ng form gá»‘c; khĂ´ng gá»­i thĂ¬ káº¿ thá»«a tá»« RO (Ä‘Ăºng nguá»“n: join Ser_RO/Ser_Customer)
                DealerCode = dto.DealerCode,
                Assistant = dto.Assistant,
                PlateNo = dto.PlateNo ?? ro.LicensePlate,   // Ser_Customer.PlateNo â†” RepairOrder.LicensePlate
                FrameNo = dto.FrameNo ?? ro.Vin,            // Ser_Customer.FrameNo â†” sá»‘ khung/VIN
                Note = dto.Note
            };
            db.StockReqs.Add(h); await db.SaveChangesAsync();
            foreach (var l in pulled) { l.ReqId = h.Id; db.StockReqLines.Add(l); }
            foreach (var l in lines)
                db.StockReqLines.Add(new StockReqLine { OrgId = t.OrgId, ReqId = h.Id, PartCode = l.PartCode.Trim(), PartName = l.PartName, Location = l.Location, Quantity = l.Quantity <= 0 ? 1 : l.Quantity, Unit = l.Unit });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.ReqNo, h.RONo, lines = pulled.Count + lines.Count, status = h.Status });
        }).RequireAuthorization();


        app.MapGet("/api/stockreqs/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.StockReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo.ToUpper() == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.StockReqLines.Where(l => l.OrgId == t.OrgId && l.ReqId == h.Id)
                .Select(l => new { l.PartCode, l.PartName, l.Location, l.Quantity, l.Unit }).ToListAsync();
            return Results.Ok(new { h.ReqNo, h.RONo, h.Status, h.CreatedAt, h.IssuedAt, h.DealerCode, h.Assistant, h.PlateNo, h.FrameNo, h.Note, count = lines.Count, lines });   // #1395 Â§12
        }).RequireAuthorization();


        app.MapPost("/api/stockreqs/{no}/issue", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.StockReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqNo.ToUpper() == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "Draft") return Results.BadRequest(new { error = "Chá»‰ xuáº¥t Ä‘Æ°á»£c phiáº¿u Draft." });
            h.Status = "Issued"; h.IssuedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.ReqNo, status = h.Status });
        }).RequireAuthorization();


        // #306b: khá»‘i endpoint Ä‘áº·t SAU pháº§n khai bĂ¡o báº£ng nhĂ£n â€” hĂ m cá»¥c bá»™ chá»‰ gá»i Ä‘Æ°á»£c khi biáº¿n bá»‹ báº¯t
        //   Ä‘Ă£ Ä‘Æ°á»£c gĂ¡n (C# top-level statement: thá»© tá»± dĂ²ng = thá»© tá»± thá»±c thi).
        // ===== đŸ”´ #306 TRA PHIáº¾U XUáº¤T THEO Sá» BĂO GIĂ (`OSVeloca_Ser_Inv_StockOut_GetByRONo`) =====
        // WebMethod **cuá»‘i cĂ¹ng** cá»§a trá»¥c Veloca (StockIn 3 á»Ÿ #305 Â· StockOut 4: #304 ba + cĂ¡i nĂ y) â‡’ trá»¥c ÄĂ“NG.
        //
        // đŸ”´ CĂ¹ng Ä‘iá»u kiá»‡n Cá»¨NG nhÆ° chiá»u nháº­p: `and siso.Status = '3'` (chá»‰ phiáº¿u **Káº¿t thĂºc**).
        //   Báº£y bá»™ lá»c khĂ¡c (`StockOutDateFrom/To`, `SyncVelocaDTime*`, `StockOutNo`, `PlateNo`, `StockOutType`,
        //   `FlagSyncVeloca`) **Ä‘á»u Ä‘Ă£ bá»‹ comment** â€” hĂ m nĂ y chá»‰ cĂ²n nháº­n **`RONo`**. Port Ä‘Ăºng bá» máº·t Ä‘Ă³,
        //   khĂ´ng "khĂ´i phá»¥c cho Ä‘áº§y Ä‘á»§" (luáº­t B: port dĂ²ng ÄANG CHáº Y).
        //
        // â ï¸ `select distinct` kĂ¨m chĂº thĂ­ch **thĂº nháº­n khĂ´ng hiá»ƒu** cá»§a tĂ¡c giáº£:
        //   *"20240404. Them distinct boi vi khong ro nguyen nhan tai sao 1 PX lai dk gan voi nhieu lenh xuat"*
        //   â‡’ báº£ng ná»‘i `Ser_Inv_StockOutOrderStockOut` (Ä‘Ă£ port á»Ÿ #294, quan há»‡ NHIá»€U-NHIá»€U) sinh dĂ²ng trĂ¹ng vĂ 
        //   tĂ¡c giáº£ **dĂ¡n `distinct` Ä‘Ă¨ lĂªn thay vĂ¬ tĂ¬m nguyĂªn nhĂ¢n**. Giá»¯ `distinct` (Ä‘Ăºng nguá»“n) vĂ  ghi láº¡i Ä‘Ă¢y:
        //   náº¿u sau nĂ y tháº¥y sá»‘ liá»‡u lá»‡ch á»Ÿ mĂ n dĂ¹ng báº£ng ná»‘i, Ä‘Ă¢y lĂ  Ä‘iá»ƒm kháº£ nghi Äáº¦U TIĂN.
        //
        // â ï¸ `StockOutTypeName`: "1" Xuáº¥t dá»‹ch vá»¥ Â· "2" Xuáº¥t thÆ°á»ng â€” **KHĂ”NG cĂ³ `else`** â‡’ mĂ£ láº¡ ra NULL.
        // â ï¸ `ROStatusName` dĂ¹ng báº£ng nhĂ£n cá»§a mĂ n **`stockout`**, vĂ  nhĂ¡nh `else` cá»§a mĂ n Ä‘Ă³ lĂ  **chuá»—i Rá»–NG**
        //   (xem khá»‘i `roStatusFallbackByScreen` á»Ÿ trĂªn) â€” KHĂ”NG pháº£i "KhĂ´ng xĂ¡c Ä‘á»‹nh".
        app.MapGet("/api/stockouts/veloca-by-rono", async (string rono, AppDbContext db, ITenantContext t) =>
        {
            var no = (rono ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0) return Results.BadRequest(new { error = "Thiáº¿u sá»‘ bĂ¡o giĂ¡ (rono)." });

            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo == no);
            if (ro is null) return Results.Ok(new { rono = no, count = 0, items = Array.Empty<object>() });

            // ÄÆ°á»ng Ä‘i cá»§a nguá»“n: RO â†’ lá»‡nh xuáº¥t (ROID) â†’ báº£ng ná»‘i (#294) â†’ phiáº¿u xuáº¥t.
            var stockOutIds = await (from soo in db.SerStockOutOrders
                                     join lk in db.SerStockOutOrderStockOuts on soo.Id equals lk.StockOutOrderId
                                     where soo.OrgId == t.OrgId && lk.OrgId == t.OrgId && soo.RONo == no
                                     select lk.StockOutId).Distinct().ToListAsync();

            // Äiá»u kiá»‡n Cá»¨NG Status = "3" (Káº¿t thĂºc).
            var rows = await db.PartStockOuts
                .Where(x => x.OrgId == t.OrgId && stockOutIds.Contains(x.Id) && x.Status == "3")
                .AsNoTracking().ToListAsync();

            var orderNoById = await (from soo in db.SerStockOutOrders
                                     join lk in db.SerStockOutOrderStockOuts on soo.Id equals lk.StockOutOrderId
                                     where soo.OrgId == t.OrgId && lk.OrgId == t.OrgId && soo.RONo == no
                                     select new { lk.StockOutId, soo.StockOutOrderNo }).ToListAsync();
            var firstOrderNo = orderNoById.GroupBy(x => x.StockOutId)
                .ToDictionary(g => g.Key, g => g.First().StockOutOrderNo);

            var items = rows.Select(x => new
            {
                stockOutID = x.Id, x.StockOutNo,
                stockOutTime = x.StockOutDateTime ?? x.StockOutDate,
                roNo = ro.RONo, x.CusID, cusName = ro.CusName,
                stockOutOrderNo = firstOrderNo.TryGetValue(x.Id, out var on) ? on : null,
                plateNo = ro.LicensePlate,
                stockNo = x.WarehouseCode, x.UserCode, x.Description, x.StockOutType,
                // whitelist, KHĂ”NG else â‡’ mĂ£ láº¡ ra null
                stockOutTypeName = x.StockOutType is not null && stockOutTypeNames.TryGetValue(x.StockOutType, out var tn) ? tn : null,
                x.FlagSyncVeloca, x.SyncVelocaDTime,
                roStatus = ro.Status,
                // nhĂ£n cá»§a mĂ n "stockout" â€” else lĂ  CHUá»–I Rá»–NG
                roStatusName = RoStatusDisplayNameFor("stockout", ro.Status),
            }).ToList();

            return Results.Ok(new
            {
                rono = no, count = items.Count, items,
                note = "Chá»‰ phiáº¿u xuáº¥t Status=3 (Káº¿t thĂºc). distinct theo nguá»“n â€” báº£ng ná»‘i lá»‡nhâ†”phiáº¿u cĂ³ thá»ƒ sinh "
                     + "dĂ²ng trĂ¹ng (nguá»“n thá»«a nháº­n khĂ´ng rĂµ nguyĂªn nhĂ¢n, 20240404).",
            });
        }).RequireAuthorization();


        // Káº¿t quáº£ xĂ©t quyá»n Ä‘Äƒng nháº­p APP theo Ä‘Ăºng nguá»“n.
        // ===== đŸ”´ #324 Bá»€ Máº¶T Lá»CH Háº¸N CHO Äá»I TĂC (`OS_Ser_App_*`) â€” MiniHTC CHÆ¯A CĂ“ GĂŒ =====
        // WS cĂ³ **5** WebMethod `OS_Ser_App_*`; trace tá»«ng cĂ¡i xem gá»i biz nĂ o (KHĂ”NG suy theo tĂªn):
        //   `OS_Ser_App_Create`        â†’ `_biz.Ser_App_Create_ForTab`   â‡ **dĂ¹ng Láº I Ä‘Æ°á»ng táº¡o cá»§a mĂ¡y tĂ­nh báº£ng**
        //   `OS_Ser_App_Create_ForHCC` â†’ `_biz.OS_Ser_App_Create_ForHCC`
        //   `OS_Ser_App_Delete`        â†’ `_biz.Ser_App_Delete`
        //   `OS_Ser_App_UpdateStatus`  â†’ `_biz.Ser_App_UpdateStatus_New20190710`
        //   `OS_Ser_App_Update`        â†’ `_biz.OS_Ser_App_Update`       â‡ **biz RIĂNG, khĂ´ng dĂ¹ng chung**
        // â‡’ 4/5 tĂ¡i sá»­ dá»¥ng hĂ m ná»™i bá»™; chá»‰ `Update` cĂ³ Ä‘Æ°á»ng riĂªng. VĂ¬ váº­y sá»­a hĂ m ná»™i bá»™ lĂ  **Ä‘á»•i luĂ´n hĂ nh vi
        //   API Ä‘á»‘i tĂ¡c** â€” Ä‘iá»u Ä‘Ă£ xáº£y ra á»Ÿ #319 khi vĂ¡ `Ser_App_Create_ForTab`.
        //
        // đŸ”´ KHĂC BIá»†T DUY NHáº¤T NHÆ¯NG QUAN TRá»ŒNG cá»§a `OS_Ser_App_Update` so vá»›i báº£n ná»™i bá»™
        //   (`Ser_App_Update_New20201230`) â€” cáº£ hai cĂ¹ng gá»i helper `Function_UtilsSerApp`, nhÆ°ng:
        //     ná»™i bá»™: `â€¦, strAppTypeCode, **null, null**, out dt_Ser_App, â€¦`
        //     Ä‘á»‘i tĂ¡c: `â€¦, strAppTypeCode, **strFirstContactDateTime, strLastContactDateTime**, out â€¦`
        //   â‡’ **Chá»‰ API Äá»I TĂC má»›i Ä‘áº·t Ä‘Æ°á»£c hai má»‘c liĂªn há»‡ khĂ¡ch**; Ä‘Æ°á»ng ná»™i bá»™ luĂ´n truyá»n `null`.
        //   â ï¸ Äiá»u nĂ y **Ä‘i vĂ²ng qua** luáº­t cá»§a `/api/appointments/{no}/contact` (#282: láº§n liĂªn há»‡ Äáº¦U khĂ´ng bao
        //     giá» bá»‹ ghi Ä‘Ă¨). Äá»‘i tĂ¡c gá»­i tháº³ng giĂ¡ trá»‹ nĂ o lĂ  ghi giĂ¡ trá»‹ Ä‘Ă³. Giá»¯ Ä‘Ăºng nguá»“n, vĂ  tráº£ cá» Ä‘á»ƒ lá»™ ra.
        // â ï¸ `OS_Ser_App_Update` **KHĂ”NG** Ä‘á»¥ng báº£ng con (dá»‹ch vá»¥/phá»¥ tĂ¹ng) â€” chá»‰ cáº­p nháº­t HEADER.
        app.MapPut("/api/os/appointments/{no}", async (string no, OsAppointmentUpdateDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var appNo = no.Trim().ToUpperInvariant();
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == appNo);
            if (a is null) return Results.NotFound(new { no = appNo });

            // Helper `Function_UtilsSerApp` ghi theo luáº­t "rá»—ng = GIá»® NGUYĂN" (má»—i cá»™t má»™t guard) â€” xem #323.
            static string? Keep(string? v, string? cur) => string.IsNullOrWhiteSpace(v) ? cur : v!.Trim();

            a.DealerCode = Keep(dto.DealerCode, a.DealerCode);
            a.CusID = Keep(dto.CusID, a.CusID);
            a.CusRequest = Keep(dto.CusRequest, a.CusRequest);
            a.Creator = Keep(dto.Creator, a.Creator);
            a.InsNo = Keep(dto.InsNo, a.InsNo);
            a.CarID = Keep(dto.CarID, a.CarID);
            a.Note = Keep(dto.Note, a.Note);
            a.CVDVCode = Keep(dto.CVDVCode, a.CVDVCode);
            a.CavityID = Keep(dto.CavityID, a.CavityID);
            a.AppTypeCode = Keep(dto.AppTypeCode, a.AppTypeCode);
            // 4 cá»™t NGĂ€Y/GIá»œ THĂ” tĂ¡ch rá»i (#323) â€” nguá»“n ghi ngĂ y qua Convert, giá» giá»¯ CHUá»–I THĂ”.
            a.AppDateTime = Keep(dto.AppDateTime, a.AppDateTime);
            a.AppTime = Keep(dto.AppTime, a.AppTime);
            a.AppDateTimeFrom = Keep(dto.AppDateTimeFrom, a.AppDateTimeFrom);
            a.AppTimeFrom = Keep(dto.AppTimeFrom, a.AppTimeFrom);

            // đŸ”´ HAI Má»C LIĂN Há»† â€” chá»‰ Ä‘Æ°á»ng Äá»I TĂC má»›i Ä‘áº·t Ä‘Æ°á»£c.
            var overroteFirst = dto.FirstContactDateTime.HasValue && a.FirstContactDateTime.HasValue
                                && dto.FirstContactDateTime != a.FirstContactDateTime;
            if (dto.FirstContactDateTime.HasValue) a.FirstContactDateTime = dto.FirstContactDateTime;
            if (dto.LastContactDateTime.HasValue) a.LastContactDateTime = dto.LastContactDateTime;

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                a.AppNo, a.DealerCode, a.CusID, a.CarID, a.CVDVCode, a.CavityID, a.AppTypeCode,
                a.AppDateTime, a.AppTime, a.AppDateTimeFrom, a.AppTimeFrom,
                a.FirstContactDateTime, a.LastContactDateTime,
                // Lá»™ ra viá»‡c Ä‘á»‘i tĂ¡c GHI ÄĂˆ má»‘c liĂªn há»‡ Ä‘áº§u tiĂªn â€” Ä‘Æ°á»ng ná»™i bá»™ (#282) khĂ´ng cho phĂ©p.
                overwroteFirstContact = overroteFirst,
                note = "Chá»‰ API Ä‘á»‘i tĂ¡c Ä‘áº·t Ä‘Æ°á»£c FirstContactDateTime/LastContactDateTime (Ä‘Æ°á»ng ná»™i bá»™ truyá»n null). "
                     + "Endpoint nĂ y KHĂ”NG Ä‘á»¥ng báº£ng con dá»‹ch vá»¥/phá»¥ tĂ¹ng, Ä‘Ăºng nhÆ° OS_Ser_App_Update.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #325 Táº O Lá»CH Háº¸N Tá»ª HCC (`OS_Ser_App_Create_ForHCC`, `BizCarSv.Tab.cs:4836`) =====
        // ÄĂ¢y lĂ  WebMethod Ä‘á»‘i tĂ¡c **DUY NHáº¤T cĂ²n láº¡i** cĂ³ biz riĂªng (4/5 kia dĂ¹ng chung hĂ m ná»™i bá»™ â€” #324).
        //
        // đŸ”´ KHĂC báº£n ná»™i bá»™ á»Ÿ cĂ¡ch ghi `AppDateTime` â€” CĂ™NG Má»˜T Cá»˜T, HAI CĂCH GHI:
        //   `Function_UtilsSerApp` (ná»™i bá»™/OS-Update): `Convert.ToDateTime(str).ToString("yyyy-MM-dd")` â‡’ chuáº©n hoĂ¡
        //   `OS_Ser_App_Create_ForHCC` (Ä‘Ă¢y):          `= strAppDateTime` **THĂ”**, khĂ´ng convert, khĂ´ng kiá»ƒm
        //   â‡’ CĂ¹ng cá»™t `AppDateTime` cĂ³ thá»ƒ chá»©a "2024-03-05" (Ä‘Æ°á»ng ná»™i bá»™) hoáº·c báº¥t ká»³ chuá»—i gĂ¬ HCC gá»­i.
        //     Giá»¯ Ä‘Ăºng nguá»“n; Ä‘á»c cá»™t nĂ y pháº£i cháº¥p nháº­n cáº£ hai dáº¡ng.
        // â ï¸ `CreatedDate` thĂ¬ NGÆ¯á»¢C láº¡i: cĂ³ guard rá»—ng **vĂ ** `Convertâ€¦ToString("yyyy-MM-dd HH:mm")` â‡’ cáº¯t GIĂ‚Y.
        // â ï¸ Guard trĂ¹ng sá»‘ lá»‹ch háº¹n: nguá»“n gá»i `CheckExistAppNo` trÆ°á»›c khi ghi.
        // â ï¸ Chá»‘ng chá»“ng giá»: gá»i `MyCheck_DateTime_Cavity` â€” cĂ¹ng guard vá»›i Ä‘Æ°á»ng ná»™i bá»™ (xem chĂº thĂ­ch á»Ÿ POST).
        app.MapPost("/api/os/appointments/for-hcc", async (OsAppointmentForHccDto dto, AppDbContext db, ITenantContext t) =>
        {
            var appNo = (dto.AppNo ?? "").Trim().ToUpperInvariant();
            if (appNo.Length == 0) return Results.BadRequest(new { error = "Thiáº¿u sá»‘ lá»‹ch háº¹n (AppNo)." });
            // CheckExistAppNo cá»§a nguá»“n.
            if (await db.ServiceAppointments.AnyAsync(x => x.OrgId == t.OrgId && x.AppNo == appNo))
                return Results.BadRequest(new { error = "Sá»‘ lá»‹ch háº¹n Ä‘Ă£ tá»“n táº¡i: " + appNo });

            var cavityId = (dto.CavityID ?? "").Trim();
            if (cavityId.Length > 0 && dto.AppFrom.HasValue && dto.AppTo.HasValue)
            {
                var busy = await db.ServiceAppointments.AnyAsync(x => x.OrgId == t.OrgId && x.CavityID == cavityId
                    && x.AppStatus != "Cancelled" && x.AppFrom < dto.AppTo!.Value && dto.AppFrom!.Value < x.AppTo);
                if (busy) return Results.BadRequest(new { error = "Khoang " + cavityId + " Ä‘Ă£ cĂ³ lá»‹ch trĂ¹ng khung giá»." });
            }

            var a = new ServiceAppointment
            {
                OrgId = t.OrgId, AppNo = appNo,
                DealerCode = dto.DealerCode?.Trim().ToUpperInvariant(),
                Creator = dto.Creator, CusID = dto.CusID, CusRequest = dto.CusRequest,
                CarID = dto.CarID, InsNo = dto.InsNo, Note = dto.Note,
                CVDVCode = dto.CVDVCode, CavityID = cavityId.Length == 0 ? null : cavityId,
                AppTypeCode = dto.AppTypeCode, Source = dto.Source?.Trim().ToUpperInvariant(),
                // â ï¸ AppDateTime ghi THĂ” (khĂ´ng convert) â€” Ä‘Ăºng nhĂ¡nh ForHCC.
                AppDateTime = dto.AppDateTime, AppTime = dto.AppTime,
                AppDateTimeFrom = dto.AppDateTimeFrom, AppTimeFrom = dto.AppTimeFrom,
                AppStatus = string.IsNullOrWhiteSpace(dto.AppStatus) ? "1" : dto.AppStatus!.Trim(),
                AppFrom = dto.AppFrom ?? DateTime.Now, AppTo = dto.AppTo ?? DateTime.Now,
                // CreatedDate cá»§a nguá»“n: cĂ³ guard + cáº¯t tá»›i PHĂT.
                CreatedAt = dto.CreatedDate.HasValue
                    ? new DateTime(dto.CreatedDate.Value.Year, dto.CreatedDate.Value.Month, dto.CreatedDate.Value.Day,
                                   dto.CreatedDate.Value.Hour, dto.CreatedDate.Value.Minute, 0)
                    : DateTime.Now,
            };
            db.ServiceAppointments.Add(a);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                a.AppNo, a.DealerCode, a.CavityID, a.CarID, a.AppStatus, a.CreatedAt,
                a.AppDateTime, a.AppTime, a.AppDateTimeFrom, a.AppTimeFrom,
                note = "AppDateTime ghi THĂ” (nhĂ¡nh ForHCC khĂ´ng convert) â€” khĂ¡c Ä‘Æ°á»ng ná»™i bá»™ vá»‘n chuáº©n hoĂ¡ "
                     + "vá» \"yyyy-MM-dd\". CreatedDate cáº¯t tá»›i PHĂT nhÆ° nguá»“n.",
            });
        }).RequireAuthorization();


        // #324 Báº£n Ä‘á»“ 5 WebMethod Ä‘á»‘i tĂ¡c â†’ hĂ m biz tháº­t, Ä‘á»ƒ client biáº¿t cĂ¡i nĂ o dĂ¹ng chung Ä‘Æ°á»ng ná»™i bá»™.
        app.MapGet("/api/os/appointments/surface", () => Results.Ok(new
        {
            methods = new[]
            {
                new { os = "OS_Ser_App_Create", biz = "Ser_App_Create_ForTab", sharedWithInternal = true },
                new { os = "OS_Ser_App_Create_ForHCC", biz = "OS_Ser_App_Create_ForHCC", sharedWithInternal = false },
                new { os = "OS_Ser_App_Delete", biz = "Ser_App_Delete", sharedWithInternal = true },
                new { os = "OS_Ser_App_Update", biz = "OS_Ser_App_Update", sharedWithInternal = false },
                new { os = "OS_Ser_App_UpdateStatus", biz = "Ser_App_UpdateStatus_New20190710", sharedWithInternal = true },
            },
            note = "4/5 dĂ¹ng láº¡i hĂ m ná»™i bá»™ â‡’ sá»­a hĂ m ná»™i bá»™ lĂ  Ä‘á»•i luĂ´n hĂ nh vi API Ä‘á»‘i tĂ¡c (Ä‘Ă£ xáº£y ra á»Ÿ #319).",
        })).RequireAuthorization();


        app.MapGet("/api/auth/app-login-eligibility", (string dealerCode, string userCode, string? versionApp) =>
        {
            var d = (dealerCode ?? "").Trim();
            var u = (userCode ?? "").Trim();
            var isWa = string.Equals(versionApp, "WAVersion_App_idocNet2024", StringComparison.Ordinal);

            string? blockedBy = null, reason = null;
            if (!isWa)   // danh sĂ¡ch cháº·n CHá»ˆ Ă¡p khi khĂ´ng Ä‘Äƒng nháº­p tá»« WA
            {
                if (appLoginBlockedWithException.TryGetValue(d, out var allowed))
                {
                    // â ï¸ nguá»“n so báº±ng `StringUtils.StringEqual`; riĂªng VS065 liá»‡t kĂª cáº£ hai dáº¡ng chá»¯.
                    if (!allowed.Contains(u, StringComparer.Ordinal))
                    { blockedBy = "exception-list"; reason = "Äáº¡i lĂ½ Ä‘Ă£ triá»ƒn khai web â€” chá»‰ tĂ i khoáº£n ngoáº¡i lá»‡ Ä‘Æ°á»£c dĂ¹ng app."; }
                }
                else if (appLoginBlockedAll.Contains(d))
                { blockedBy = "blanket-list"; reason = "Äáº¡i lĂ½ Ä‘Ă£ triá»ƒn khai web â€” app bá»‹ dá»«ng cho toĂ n bá»™ tĂ i khoáº£n."; }
            }

            return Results.Ok(new
            {
                dealerCode = d, userCode = u,
                versionApp, isWaLogin = isWa,
                allowed = blockedBy is null,
                blockedBy, reason,
                // CĂ¡ch XĂC THá»°C tÆ°Æ¡ng á»©ng â€” hai Ä‘Æ°á»ng khĂ¡c háº³n nhau.
                authMode = isWa ? "HCC token (HCCService.Login, kiá»ƒm AccessToken)" : "so máº­t kháº©u local vá»›i Sys_User.UserPassword",
                // Tráº¡ng thĂ¡i Ä‘áº¡i lĂ½ cĂ³ bá»‹ báº¯t buá»™c Active khĂ´ng.
                dealerActiveRequired = !appLoginDealerActiveExempt.Contains(d),
                note = "Nguá»“n nĂ©m mĂ£ lá»—i CommonAppData_SysUserInvalidFlagActive (nghÄ©a gá»‘c: user bá»‹ khoĂ¡) cho cáº£ "
                     + "trÆ°á»ng há»£p Ä‘áº¡i lĂ½ Ä‘Ă£ lĂªn web â‡’ thĂ´ng Ä‘iá»‡p lá»‡ch nghiá»‡p vá»¥. á» Ä‘Ă¢y tráº£ reason Ä‘Ăºng lĂ½ do.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #321 Sá»¬A Lá»†NH Sá»¬A CHá»®A (`Ser_RO_Update_New20230220`) â€” nhĂ¡nh TĂCH khá»i Create =====
        // đŸ†• Cá»¥m nĂ y do sweep `sweep_twin_column_delta.js` (#320) chá»‰ ra: **8 báº£n**, chĂªnh **23 cá»™t**.
        //   TRACE TWIN: WS `:10794` gá»i `_New20230220` â‡’ 7 báº£n cĂ²n láº¡i CHáº¾T.
        //   So táº­p cá»™t: Update ghi **57**, trong Ä‘Ă³ **7 cá»™t KHĂ”NG cĂ³ á»Ÿ Create** â€” cĂ¡c trÆ°á»ng phĂ¡t sinh
        //   TRONG QUĂ TRĂŒNH sá»­a chá»¯a (vai trĂ² ká»¹ thuáº­t + má»‘c thá»i gian).
        //
        // đŸ”´ HAI LUáº¬T GHI KHĂC NHAU trong CĂ™NG má»™t hĂ m â€” Ä‘Ă¢y lĂ  Ä‘iá»ƒm dá»… port sai nháº¥t:
        //   (a) **VĂ” ÄIá»€U KIá»†N** â€” `Assistant` Â· `Engineer` Â· `QA` Â· `Operator` Â· `QuanDoc` Â·
        //       `ScheduleDate` Â· `CheckInDate` Â· `PlanedDuration` Â· `CusRequest` Â· `CarStatus` â€¦
        //       â‡’ truyá»n rá»—ng lĂ  **XOĂ** giĂ¡ trá»‹ Ä‘ang cĂ³, KHĂ”NG pháº£i "giá»¯ nguyĂªn".
        //   (b) **CĂ“ GUARD Rá»–NG** â€” chá»‰ `StartDate` vĂ  `FinishedDate`:
        //       `if (String.IsNullOrEmpty(strStartDate)) { } else { â€¦ }` â‡’ rá»—ng thĂ¬ **giá»¯ nguyĂªn**.
        //   â ï¸ VĂ¬ váº­y KHĂ”NG Ä‘Æ°á»£c viáº¿t má»™t vĂ²ng láº·p "chá»‰ gĂ¡n khi khĂ¡c rá»—ng" cho táº¥t cáº£ â€” sáº½ máº¥t kháº£ nÄƒng
        //     **gá»¡ ngÆ°á»i phá»¥ trĂ¡ch** (Ä‘áº·t láº¡i rá»—ng) mĂ  nguá»“n cho phĂ©p.
        //
        // â ï¸ `Convert.ToDateTime(strScheduleDate)` vĂ  `â€¦(strCheckInDate)` **khĂ´ng cĂ³ guard** â‡’ nguá»“n **nĂ©m
        //   FormatException** khi tham sá»‘ rá»—ng. ÄĂ¢y Ä‘Ăºng lá»›p lá»—i Ä‘Ă£ ghi trong hook (`Convert.To*` trĂªn Ă´ rá»—ng).
        //   Port KHĂ”NG báº¯t chÆ°á»›c crash: thiáº¿u ngĂ y â‡’ tráº£ `400` cĂ³ thĂ´ng Ä‘iá»‡p, vĂ  ghi rĂµ chá»— lá»‡ch nĂ y.
        // â ï¸ Nguá»“n lÆ°u ngĂ y dáº¡ng `"yyyy-MM-dd HH:mm"` â‡’ **cáº¯t máº¥t GIĂ‚Y**. Port cáº¯t giĂ¢y y há»‡t Ä‘á»ƒ Ä‘á»‘i chiáº¿u khá»›p.
        app.MapPut("/api/repairorders/{no}", async (string no, RepairOrderUpdateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var roNo = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (r is null) return Results.NotFound(new { no = roNo });

            // Nguá»“n Convert.ToDateTime KHĂ”NG guard â‡’ crash. á» Ä‘Ă¢y bĂ¡o lá»—i rĂµ thay vĂ¬ crash (khai bĂ¡o lá»‡ch).
            if (dto.ScheduleDate is null) return Results.BadRequest(new { error = "Thiáº¿u ScheduleDate (nguá»“n nĂ©m FormatException khi rá»—ng)." });
            if (dto.CheckInDate is null) return Results.BadRequest(new { error = "Thiáº¿u CheckInDate (nguá»“n nĂ©m FormatException khi rá»—ng)." });

            // Cáº¯t GIĂ‚Y Ä‘Ăºng nhÆ° nguá»“n ("yyyy-MM-dd HH:mm").
            static DateTime ToMinute(DateTime v) => new DateTime(v.Year, v.Month, v.Day, v.Hour, v.Minute, 0);

            // (a) nhĂ³m VĂ” ÄIá»€U KIá»†N â€” rá»—ng = XOĂ.
            r.Assistant = dto.Assistant;
            r.Engineer = dto.Engineer;
            r.QA = dto.QA;
            r.Operator = dto.Operator;
            r.QuanDoc = dto.QuanDoc;
            r.ScheduleDate = ToMinute(dto.ScheduleDate!.Value);
            r.CheckInDate = ToMinute(dto.CheckInDate!.Value);
            r.PlanedDuration = dto.PlanedDuration?.ToString();
            r.CusRequest = dto.CusRequest;
            r.CarStatus = dto.CarStatus;

            // (b) nhĂ³m CĂ“ GUARD â€” rá»—ng = GIá»® NGUYĂN.
            if (dto.StartDate.HasValue) r.StartDate = ToMinute(dto.StartDate.Value);
            if (dto.FinishedDate.HasValue) r.FinishedDate = ToMinute(dto.FinishedDate.Value);

            // #923 Â§12 (Ser_RORepair_Update, Service01.cs:6762): TotalActHours CHá»ˆ ghi khi lá»‡nh Ä‘Ă£ á»Ÿ Paid/Repaired/
            // Finished â€” nguá»“n khĂ´ng ghi á»Ÿ cĂ¡c tráº¡ng thĂ¡i khĂ¡c dĂ¹ client gá»­i lĂªn.
            if (dto.TotalActHours.HasValue && (r.Status == "Paid" || r.Status == "Repaired" || r.Status == "Finished"))
                r.TotalActHours = dto.TotalActHours;

            // #923: LevelOfInspection sá»­a GIá»®A lĂºc sá»­a xe (khĂ¡c lĂºc tiáº¿p nháº­n) â€” nguá»“n ghi Cáº¢ Ser_RO LáºªN Ser_ReceptionF
            // liĂªn káº¿t, cĂ¹ng guard "chá»‰ nháº­n 1/2/3" nhÆ° lĂºc tiáº¿p nháº­n (Ser_ReceptionF_CheckInput_InvalidLevelOfInspection).
            Reception? linkedReception = null;
            if (!string.IsNullOrWhiteSpace(dto.LevelOfInspection))
            {
                if (dto.LevelOfInspection!.Trim() is not ("1" or "2" or "3"))
                    return Results.BadRequest(new { error = "Ser_ReceptionF_CheckInput_InvalidLevelOfInspection" });
                r.LevelOfInspection = dto.LevelOfInspection;
                if (!string.IsNullOrWhiteSpace(r.ReceptionFNo))
                {
                    linkedReception = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == r.ReceptionFNo);
                    if (linkedReception is not null) linkedReception.LevelOfInspection = dto.LevelOfInspection;
                }
            }

            // #1037: pháº§n header cĂ²n láº¡i cá»§a `Ser_RO_Update_New20220926` â€” CĂ™NG nhĂ³m (a) VĂ” ÄIá»€U KIá»†N, rá»—ng = XOĂ.
            r.CusID = dto.CusID; r.CusName = dto.CusName; r.CusAddress = dto.CusAddress; r.CusTel = dto.CusTel;
            if (dto.CusWaiting.HasValue) r.CusWaiting = dto.CusWaiting.Value;
            r.CarWashRequested = dto.CarWashRequested; r.UseSHPart = dto.UseSHPart; r.PayByCard = dto.PayByCard;
            r.Km = dto.Km;
            // Nguá»“n: rá»—ng â‡’ ghi CHUá»–I Rá»–NG (váº«n náº±m trong alEffectiveColumn) â€” khĂ´ng pháº£i "giá»¯ nguyĂªn".
            r.ReminderMaintanceDate = dto.ReminderMaintanceDate;
            r.ReminderMaintanceKm = dto.ReminderMaintanceKm?.ToString();
            r.WorkDoneSoon = dto.WorkDoneSoon; r.ROType = dto.ROType; r.TermsOfRepair = dto.TermsOfRepair;
            r.CarID = dto.CarID; r.InsNo = dto.InsNo; r.InvoiceBy = dto.InvoiceBy;
            r.AdvisoryCode = dto.AdvisoryCode; r.AdvisoryPhone = dto.AdvisoryPhone;
            r.CardNo = dto.CardNo;   // #1037 Â§12
            r.FlagOnlyPoint = dto.FlagOnlyPoint; r.InsuranceDeductible = dto.InsuranceDeductible;
            // Nguá»“n: CHá»ˆ ghi khi khĂ¡c rá»—ng (khĂ´ng náº±m trong nhĂ³m rá»—ng=xoĂ¡).
            if (!string.IsNullOrWhiteSpace(dto.IsReRepair)) r.IsReRepair = dto.IsReRepair;

            // #1037: `bFlagBackLSC` â€” tráº£ lá»‡nh vá» "Má»›i táº¡o" (HasRO) khi Ä‘ang á»Ÿ Repaired/CheckEnd/InGarage, dĂ¹ng Ä‘á»ƒ
            //   Sá»¬A Láº I bĂ¡o giĂ¡ Ä‘Ă£ Ä‘i quĂ¡ xa mĂ  chÆ°a cho phĂ©p (nguá»“n cĂ²n Ä‘áº·t cá» Ä‘áº©y HyundaiMe â€” MiniHTC khĂ´ng cĂ³
            //   táº§ng Ä‘Ă³, khĂ´ng mĂ´ phá»ng).
            var backToHasRO = false;
            if (string.Equals(dto.FlagBackLSC, "1") && r.Status is "Repaired" or "CheckEnd" or "InGarage")
            {
                r.Status = "HasRO";
                backToHasRO = true;
            }

            // #1110 Sá»¬A BUG THáº¬T: nguá»“n Ser_RO_Update_New20220926 (ZTemp.cs:13209) ghi `ModifyBy` tá»« tham sá»‘ client
            // strModifyBy (ÄĂNG, giá»¯ nguyĂªn) nhÆ°ng `LogLUBy` = strPartnerUserCode (actor server, KHĂC ModifyBy) â€”
            // port cÅ© tĂ¡i dĂ¹ng dto.ModifyBy cho cáº£ hai cá»™t.
            r.ModifyBy = dto.ModifyBy; r.ModifyDate = DateTime.Now;
            r.LogLUBy = (partnerUserCode ?? "system").Trim(); r.LogLUDateTime = DateTime.Now;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                r.RONo, r.Assistant, r.Engineer, r.QA, r.Operator, r.QuanDoc,
                r.ScheduleDate, r.CheckInDate, r.StartDate, r.FinishedDate,
                r.PlanedDuration, r.CusRequest, r.CarStatus, r.ModifyBy, r.ModifyDate,
                r.TotalActHours, r.LevelOfInspection, syncedReceptionF = linkedReception?.ReceptionFNo,
                // ===== #1037 =====
                r.CusID, r.CusName, r.CusAddress, r.CusTel, r.CusWaiting, r.CarWashRequested, r.UseSHPart, r.PayByCard,
                r.Km, r.ReminderMaintanceDate, r.ReminderMaintanceKm, r.WorkDoneSoon, r.ROType, r.TermsOfRepair,
                r.CarID, r.InsNo, r.InvoiceBy, r.AdvisoryCode, r.AdvisoryPhone, r.CardNo, r.IsReRepair, r.FlagOnlyPoint,
                r.InsuranceDeductible, backToHasRO, r.Status,
                note = "NÄƒm vai trĂ² ká»¹ thuáº­t + ScheduleDate/CheckInDate ghi VĂ” ÄIá»€U KIá»†N (rá»—ng = XOĂ); "
                     + "StartDate/FinishedDate cĂ³ guard (rá»—ng = GIá»® NGUYĂN). NgĂ y cáº¯t tá»›i PHĂT nhÆ° nguá»“n.",
                pushToHyundaiMeNotDone = "Nguon dat co day RO ve HyundaiMe khi backToHasRO â€” MiniHTC chua co tang goi ngoai, khong mo phong.",
                serviceAndPartReplaceSeeEndpoint = "Nguon con XOA-ROI-GHI-LAI toan bo Ser_ROServiceItems/Ser_ROPartItems trong CUNG ham nay â€” port TACH thanh POST /api/repairorders/{no}/lines (#1038), khong dung chung transaction.",
            });
        }).RequireAuthorization();


        // merge: bá» /api/repairorders/{no}/appid (#1139 session-a) â€” trĂ¹ng route vá»›i #409 cá»§a master.

        // ===== đŸ”´đŸ”´đŸ”´ #1038 THAY TOĂ€N Bá»˜ DĂ’NG CĂ”NG/PHá»¤ TĂ™NG Cá»¦A RO â€” pháº§n "REPLACE ALL" cá»§a `Ser_RO_Update_New20220926`
        //   (`BizCarSv.ZTemp.cs:13209`, Ä‘oáº¡n `#region // Ser_ROServiceItems`/`Ser_ROPartItems`), TĂCH KHá»I PUT header =====
        // Nguá»“n XOĂ Sáº CH `Ser_ROServiceItems`/`Ser_ROPartItems` cá»§a RO rá»“i GHI Láº I TOĂ€N Bá»˜ theo danh sĂ¡ch client gá»­i â€”
        // cĂ¹ng khuĂ´n REPLACE-ALL Ä‘Ă£ tháº¥y á»Ÿ #924 (ROServiceItemsEngineer). Ăp láº¡i NGUYĂN 6 guard tá»«ng dĂ²ng cá»§a #1034
        // (SerCode/ExpenseType/ROType báº¯t buá»™c cho dĂ²ng cĂ´ng; PartCode/ExpenseType + 4 giĂ¡ trá»‹ há»£p lá»‡ cho dĂ²ng phá»¥
        // tĂ¹ng) vĂ  guard chĂ©o `NotFound_ROService_FlagWarranty` (#1035) â€” CĂ™NG Má»˜T Bá»˜ GUARD, khĂ¡c hĂ m gá»i.
        // đŸ”´ Cá»™t `Status` cá»§a dĂ²ng CĂ”NG: náº¿u `Ser_RO.ServiceStatus = Active` thĂ¬ Má»ŒI dĂ²ng bá»‹ Ă©p `Status = Active`,
        //   ngÆ°á»£c láº¡i giá»¯ `Status` client gá»­i (rá»—ng thĂ¬ `Inactive`) â€” port giá»¯ Ä‘Ăºng, khĂ´ng tá»± suy diá»…n Ă½ nghÄ©a.
        // â ï¸ DĂ²ng PHá»¤ TĂ™NG KHĂ”NG ghi `Remark` (nguá»“n comment nguyĂªn dĂ²ng `//dr["Remark"] = ...`) dĂ¹ entity cĂ³ cá»™t â€”
        //   port dĂ²ng ACTIVE, khĂ´ng bá»‹a thĂªm.
        // đŸ“Œ CHÆ¯A port: `ProcessCreateAdditionalStockOutOrder`/`ProcessDeleteSOOSOByROID` (táº¡o/xoĂ¡ phiáº¿u xuáº¥t kho phá»¥
        //   trá»£ theo dĂ²ng phá»¥ tĂ¹ng cĂ²n láº¡i) â€” cá»¥m StockOutOrder riĂªng, nhiá»u overload lá»›n (`Inventory.StockOut.cs`),
        //   Ä‘á»ƒ dĂ nh fire chuyĂªn biá»‡t; ghi cá» rĂµ trong response, khĂ´ng mĂ´ phá»ng.
        app.MapPost("/api/repairorders/{no}/lines", async (string no, RoLinesDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var services = dto.Services; var parts = dto.Parts;
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });

            var svcInput = services ?? new();
            var partInput = parts ?? new();
            var checkCVBH = false;
            foreach (var s in svcInput)
            {
                if (string.IsNullOrWhiteSpace(s.SerCode))
                    return Results.BadRequest(new { error = "Ser_RO_Check_ServiceNotInList", message = "Dá»‹ch vá»¥ khĂ´ng cĂ³ trong danh má»¥c." });
                if (string.IsNullOrWhiteSpace(s.ExpenseType))
                    return Results.BadRequest(new { error = "Ser_RO_Update_New20160514_ExpenseType", serCode = s.SerCode });
                if (string.Equals(s.ExpenseType, "ROWARRANTY", StringComparison.OrdinalIgnoreCase)) checkCVBH = true;
                if (string.IsNullOrWhiteSpace(s.ROType))
                    return Results.BadRequest(new { error = "Ser_RO_Update_New20160514_ROType", serCode = s.SerCode });
            }
            var validPartExpenseTypes = new[] { "ROREPAIR", "LOCAL", "ROINSURANCE", "ROWARRANTY" };
            foreach (var p in partInput)
            {
                if (string.IsNullOrWhiteSpace(p.PartCode))
                    return Results.BadRequest(new { error = "Ser_RO_Check_PartNotInStock", message = "Phá»¥ tĂ¹ng khĂ´ng cĂ³ trong danh má»¥c." });
                if (string.IsNullOrWhiteSpace(p.ExpenseType))
                    return Results.BadRequest(new { error = "Ser_RO_Update_New20160514_ExpenseTypeNotNull", partCode = p.PartCode });
                if (!validPartExpenseTypes.Contains(p.ExpenseType.Trim().ToUpperInvariant()))
                    return Results.BadRequest(new { error = "Ser_RO_Create_InvalidPart_ExpenseType", partCode = p.PartCode, expenseType = p.ExpenseType });
            }
            if (checkCVBH)
            {
                var warrantySerCodes = svcInput.Where(s => string.Equals(s.ExpenseType, "ROWARRANTY", StringComparison.OrdinalIgnoreCase))
                    .Select(s => s.SerCode.Trim().ToUpperInvariant()).Distinct().ToList();
                var hasFlagWarrantyService = await db.ServiceItemMsts.AnyAsync(x => x.OrgId == t.OrgId
                    && warrantySerCodes.Contains(x.SerCode) && x.FlagWarranty == "1");
                if (!hasFlagWarrantyService)
                    return Results.BadRequest(new { error = "Ser_RO_Update_NotFound_ROService_FlagWarranty",
                        message = "BĂ¡o giĂ¡ chÆ°a cĂ³ cĂ´ng viá»‡c báº£o hĂ nh chĂ­nh." });
            }

            // XoĂ¡ sáº¡ch rá»“i ghi láº¡i toĂ n bá»™ â€” Ä‘Ăºng khuĂ´n REPLACE-ALL cá»§a nguá»“n.
            var oldServices = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).ToListAsync();
            db.RoServiceItems.RemoveRange(oldServices);
            var oldParts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).ToListAsync();
            db.RoPartItems.RemoveRange(oldParts);
            await db.SaveChangesAsync();

            // Status dĂ²ng cĂ´ng: ServiceStatus="1" (Active) Ă©p Táº¤T Cáº¢ dĂ²ng "1"; ngÆ°á»£c láº¡i giá»¯ status client gá»­i.
            var forceActive = r.ServiceStatus == "1";
            // #1051: Ser_RO_Create_New20220926 ghi LogLUDateTime/LogLUBy cho Má»–I dĂ²ng cĂ´ng/phá»¥ tĂ¹ng lĂºc táº¡o.
            var lineNow = DateTime.Now;
            var lineBy = (partnerUserCode ?? "system").Trim();
            foreach (var s in svcInput)
            {
                var serviceAmount = s.Price > 0 ? s.Factor * s.Price * (1 + s.Vat / 100m) : s.Amount;
                db.RoServiceItems.Add(new RoServiceItem
                {
                    OrgId = t.OrgId, RoId = r.Id, SerCode = s.SerCode.Trim(), SerName = s.SerName, Cause = s.Cause,
                    Engineer = s.Engineer, Amount = serviceAmount, ROType = s.ROType, Factor = s.Factor, Price = s.Price,
                    Vat = s.Vat, ActManHour = s.ActManHour, ExpenseType = s.ExpenseType, InsurancePrice = s.InsurancePrice,
                    CamID = s.CamID, CamMarketingNo = s.CamMarketingNo, FlagAccrual = s.FlagAccrual, Note = s.Note,
                    Remark = s.Remark, Status = forceActive ? "1" : (string.IsNullOrWhiteSpace(s.Status) ? "0" : s.Status),
                    LogLUDateTime = lineNow, LogLUBy = lineBy,
                });
            }
            foreach (var p in partInput)
            {
                var partQty = p.NeedQty <= 0 ? 1 : p.NeedQty;
                var partAmount = p.Factor * partQty * p.UnitPrice * (1 + p.Vat / 100m);
                db.RoPartItems.Add(new RoPartItem
                {
                    OrgId = t.OrgId, RoId = r.Id, PartCode = p.PartCode.Trim(), PartName = p.PartName, Unit = p.Unit,
                    NeedQty = partQty, UnitPrice = p.UnitPrice, Factor = p.Factor, Vat = p.Vat, Amount = partAmount,
                    Note = p.Note, ExpenseType = p.ExpenseType, FlagAccessory = p.FlagAccessory ?? "0",
                    InsurancePrice = p.InsurancePrice, CamID = p.CamID, CamMarketingNo = p.CamMarketingNo,
                    FlagAccrual = p.FlagAccrual,   // KHĂ”NG gĂ¡n Remark â€” nguá»“n comment dĂ²ng Ä‘Ă³ cho phá»¥ tĂ¹ng.
                    LogLUDateTime = lineNow, LogLUBy = lineBy,
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.RONo, services = svcInput.Count, parts = partInput.Count,
                stockOutOrderSideEffectNotDone = "Nguon con goi ProcessCreateAdditionalStockOutOrder/ProcessDeleteSOOSOByROID (Inventory.StockOut.cs) de dong bo phieu xuat kho phu â€” CHUA port, danh cho fire rieng.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #942 `Ser_RO_UpdateStatus` (LIVE, `BizCarSv.Service01.cs:8453`) â€” GHI ÄĂˆ TRáº NG THĂI THĂ”, KHĂ”NG GUARD =====
        // Ăp #403: trĂ­ch TRá»ŒN danh sĂ¡ch region â€” `#region // Temp:` Â· `#region // Init:` Â· `#region // Check Input
        // Detail:` (chá»‰ cĂ³ `strTDate = ...`, Rá»–NG vá» nghiá»‡p vá»¥) Â· `#region // Update:` Â· catch Â· finally. `Raise=0`,
        // `this.Check*=0`, `my*_Check*=0` â‡’ KHĂ”NG cĂ³ guard nĂ o â€” nháº­n `strStatus` tá»« client rá»“i ghi THáº²NG vĂ o
        // `Ser_RO.Status`, khĂ´ng Ä‘á»‘i chiáº¿u danh sĂ¡ch tráº¡ng thĂ¡i há»£p lá»‡, khĂ´ng kiá»ƒm luá»“ng chuyá»ƒn tráº¡ng thĂ¡i.
        // đŸ”´đŸ”´đŸ”´ ÄĂ¢y lĂ  hĂ m THĂ” khĂ¡c háº³n cĂ¡c endpoint chuyá»ƒn tráº¡ng thĂ¡i CĂ“ GUARD Ä‘Ă£ port (#321/#922/#933â€¦) â€” khĂ´ng cĂ³
        // caller ná»™i bá»™ nĂ o khĂ¡c trong `TERP.BizCarSv` gá»i hĂ m nĂ y (chá»‰ cĂ³ Ä‘Ăºng Má»˜T `[WebMethod]` gá»i tháº³ng), nĂªn
        // khĂ´ng pháº£i helper dĂ¹ng chung â€” lĂ  má»™t Cá»”NG GHI ÄĂˆ THĂ” Ä‘á»™c láº­p, kĂªnh admin/Ä‘á»‘i tĂ¡c Ä‘áº·c biá»‡t.
        // Port ÄĂNG hĂ nh vi nguá»“n (khĂ´ng tá»± thĂªm validate danh sĂ¡ch tráº¡ng thĂ¡i mĂ  nguá»“n khĂ´ng cĂ³), NHÆ¯NG cáº£nh bĂ¡o rĂµ
        // rá»§i ro trong response Ä‘á»ƒ client hiá»ƒu Ä‘Ă¢y lĂ  Ä‘Æ°á»ng Táº®T khĂ´ng qua state machine.
        app.MapPost("/api/repairorders/{no}/status-raw", async (string no, RoStatusRawDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(dto.Status)) return Results.BadRequest(new { error = "Cáº§n Status." });
            var oldStatus = r.Status;
            r.Status = dto.Status.Trim();
            // #1107 Sá»¬A BUG THáº¬T: nguá»“n Ser_RO_UpdateStatus (Service01.cs:8453) ghi LogLUBy = strPartnerUserCode â€”
            // port cÅ© nháº­n dto.LogLUBy tá»± client gá»­i.
            r.LogLUBy = (partnerUserCode ?? "system").Trim(); r.LogLUDateTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.RONo, oldStatus, newStatus = r.Status,
                sourceHasNoGuardAtAll = "Ser_RO_UpdateStatus (Service01.cs:8453): #region Check RONG (chi strTDate), Raise=0 â€” nguon ghi THANG khong doi chieu danh sach trang thai hop le. Port dung hanh vi, KHONG tu them validate ma nguon khong co â€” dung API nay bo qua het cac guard chuyen trang thai o endpoint khac (#321/#922/#933).",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #960 `Ser_RO_CreateInvoice` (LIVE, `BizCarSv.Service01.cs:8337`) â€” Cá»”NG RIĂNG, CHá»ˆ SET `Repaired` =====
        // PhĂ¡t hiá»‡n qua #408 (liá»‡t kĂª trá»n `Service01.cs`, Ä‘áº¿m 0-hit). ThĂ¢n hĂ m CHá»ˆ Ä‘á»c `top 1 *` tá»« `Ser_RO` theo
        //   ROID rá»“i ghi `Status = TERP.Constants.Ser_RO_Stage.Repaired` ("RPRD") â€” KHĂ”NG guard (`#region Check
        //   Input Detail` rá»—ng, `Raise` = 0) â€” giá»‘ng há»‡t báº£n cháº¥t "cá»•ng ghi Ä‘Ă¨ thĂ´" cá»§a `#942`, nhÆ°ng Cá» Äá»NH Ä‘Ăºng
        //   má»™t giĂ¡ trá»‹ Ä‘Ă­ch (`Repaired`) thay vĂ¬ nháº­n `strStatus` tuá»³ Ă½ tá»« client. XĂ¡c nháº­n LIVE qua
        //   `_biz.Ser_RO_CreateInvoice(` á»Ÿ `HTCWSCarSv/WSCarSv.asmx.cs:11227`, cĂ³ DbService wrapper
        //   `SerROService.cs:1001` (khĂ´ng tháº¥y caller WinForm â€” cá»•ng gateway Ä‘á»‘i tĂ¡c, cĂ¹ng khuĂ´n #956/#957).
        // âª TĂªn hĂ m "CreateInvoice" GĂ‚Y HIá»‚U Láº¦M: khĂ´ng cĂ³ logic táº¡o hoĂ¡ Ä‘Æ¡n nĂ o trong thĂ¢n â€” chá»‰ Ä‘á»•i tráº¡ng thĂ¡i.
        //   Giá»¯ tĂªn endpoint theo Ă NGHÄ¨A THáº¬T (chuyá»ƒn RO sang "Ä‘Ă£ sá»­a xong"), ghi rĂµ tĂªn hĂ m nguá»“n trong response.
        app.MapPost("/api/repairorders/{no}/mark-repaired", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            var oldStatus = r.Status;
            r.Status = "Repaired";
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.RONo, oldStatus, newStatus = r.Status,
                sourceFunctionName = "Ser_RO_CreateInvoice",
                misleadingNameNote = "Ten ham nguon la CreateInvoice nhung than ham KHONG tao hoa don nao â€” chi ghi Status='RPRD' (Repaired), khong guard, giong ban chat cong tho cua #942 nhung co dinh mot dich duy nhat.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/repairorders/statusnames", (string? screen) =>
        {
            var key = string.IsNullOrWhiteSpace(screen) ? "rosearch" : screen!.Trim().ToLowerInvariant();
            if (!roStatusDisplayNamesByScreen.TryGetValue(key, out var map))
                return Results.BadRequest(new { error = "screen pháº£i lĂ  má»™t trong: "
                    + string.Join(" | ", roStatusDisplayNamesByScreen.Keys), screen = key });
            return Results.Ok(new
            {
                screen = key,
                names = map.Select(kv => new { code = kv.Key, name = kv.Value }),
                // #307: #306 cĂ³ chĂº thĂ­ch "tráº£ kĂ¨m nhĂ¡nh else" nhÆ°ng THá»°C RA CHÆ¯A tráº£ â€” nay tráº£ tháº­t.
                //   Ba mĂ n ba káº¿t cá»¥c cho mĂ£ láº¡: "KhĂ´ng xĂ¡c Ä‘á»‹nh" Â· "" (chuá»—i rá»—ng) Â· null (khĂ´ng cĂ³ else).
                fallback = roStatusFallbackByScreen.TryGetValue(key, out var fb) ? fb : "KhĂ´ng xĂ¡c Ä‘á»‹nh",
                screens = roStatusDisplayNamesByScreen.Keys,
                fallbackByScreen = roStatusFallbackByScreen.Select(kv => new { screen = kv.Key, elseValue = kv.Value }),
                note = "#286: nhĂ£n hiá»ƒn thá»‹ KHĂC NHAU theo mĂ n (cĂ¹ng mĂ£ W4P: rosearch=\"Há»§y, Háº¹n láº¡i\" Â· tabhome=\"Äá»£i phá»¥ tĂ¹ng\" Â· stockout=\"KhĂ´ng dĂ¹ng\"). "
                     + "KhĂ¡c ná»¯a vá»›i báº£ng NHĂ“M TĂŒM KIáº¾M (/api/repairorders?stage=...) vá»‘n gá»™p Paid vĂ o Sá»­a xong.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #283 TRA Lá»†NH Sá»¬A CHá»®A CHĂ‰O Äáº I LĂ (tá»•ng Ä‘Ă i iCIC) â€” `Ser_RO_GetStatusHistoryList_New20180622` =====
        // Nguá»“n: `ERP.ICIC/TERP.BizCarSv/BizCarSv.Customer.cs:2869` (há»‡ **CHá»ˆ CĂ“ TRĂN LAPTOP**).
        // TRACE TWIN: ba báº£n â€” báº£n tráº§n (:2362) Â· `_Old` (:2611) Â· `_New20180622` (:2869);
        //   WS `WSCarSv_ICIC.cs:2399` gá»i báº£n `_New20180622` â‡’ hai báº£n kia CHáº¾T.
        // đŸ†• SWEEP vá» rá»—ng (sinh tá»« #282): WS iCIC cĂ³ **51 `[WebMethod]` / 50 lá»i gá»i `_biz.` sá»‘ng / 1 bá»‹ comment**
        //   â‡’ Ä‘Ăºng Má»˜T endpoint vá» rá»—ng lĂ  `Ser_App_Create_ForWeb`; 50 cĂ¡i cĂ²n láº¡i Ä‘á»u cĂ³ ruá»™t.
        //
        // â ï¸ TĂN HĂ€M ÄĂNH Lá»ªA: "GetStatusHistoryList" **KHĂ”NG pháº£i nháº­t kĂ½ Ä‘á»•i tráº¡ng thĂ¡i cá»§a má»™t lá»‡nh** â€” nĂ³ lĂ 
        //   **TĂŒM lá»‡nh sá»­a chá»¯a CHĂ‰O Äáº I LĂ** kĂ¨m tráº¡ng thĂ¡i hiá»‡n táº¡i. Nháº­t kĂ½ tháº­t cá»§a LSC lĂ  chuyá»‡n khĂ¡c.
        //
        // đŸ”´ LUáº¬T CHE Dá»® LIá»†U CHĂ‰O Äáº I LĂ (thá»© dá»… máº¥t nháº¥t khi port):
        //     `CASE tpro.DealerCode WHEN '@strCallerDealerCode' THEN ('LS-'+RONo) ELSE '******' END NormalizedRONo`
        //     `CASE tpro.DealerCode WHEN '@strCallerDealerCode' THEN tpro.Creator ELSE '******' END NormalizedCreator`
        //   â‡’ Ä‘áº¡i lĂ½ gá»i API **chá»‰ tháº¥y sá»‘ lá»‡nh vĂ  ngÆ°á»i láº­p cá»§a CHĂNH MĂŒNH**; cá»§a Ä‘áº¡i lĂ½ khĂ¡c bá»‹ che `******`.
        //   Port bá» qua luáº­t nĂ y = **lá»™ sá»‘ lá»‡nh + ngÆ°á»i láº­p cá»§a má»i Ä‘áº¡i lĂ½** cho báº¥t ká»³ ai gá»i Ä‘Æ°á»£c API.
        //   â ï¸ DĂ²ng `RORONo = 'BG-' + RONo` thĂ¬ **KHĂ”NG che** â€” tiá»n tá»‘ `BG-` (bĂ¡o giĂ¡) hiá»‡n vá»›i má»i Ä‘áº¡i lĂ½.
        //
        // â ï¸ HAI TIá»€N Tá» khĂ¡c nhau trĂªn cĂ¹ng má»™t `RONo`: `BG-` (bĂ¡o giĂ¡) vĂ  `LS-` (lá»‡nh sá»­a chá»¯a) â€” khá»›p Ä‘Ăºng luáº­t
        //   bĂ³c tiá»n tá»‘ Ä‘Ă£ port á»Ÿ `/api/stockreqs`.
        // â ï¸ `TOP 500` + `ORDER BY ro.CheckInDate DESC` Ä‘áº·t á»Ÿ **truy váº¥n Lá»ŒC Äáº¦U TIĂN**, trÆ°á»›c má»i join â‡’ cáº¯t theo
        //   ngĂ y tiáº¿p nháº­n, khĂ´ng pháº£i cáº¯t sau khi ghĂ©p dá»¯ liá»‡u.
        // #284: báº£n DMSCarSv cá»§a CĂ™NG mĂ n nĂ y (`Ser_RO_GetStatusList02_New20230220`) cĂ³ thĂªm bá»™ lá»c
        //   `strActualDeliveryDate` (ngĂ y GIAO XE thá»±c táº¿) vĂ  tráº£ kĂ¨m `plateNoList` â€” báº£n iCIC khĂ´ng cĂ³.
        //   Gá»™p vĂ o Ä‘Ă¢y thay vĂ¬ dá»±ng endpoint thá»© hai: **cĂ¹ng má»™t mĂ n, hai há»‡ gá»i**.
        // ===== đŸ”´đŸ”´đŸ”´ #690 DANH Má»¤C THAM Sá» `Mst_Param_Get/Create/Save/Update/Delete` (`BizCarSv.Master.cs`) =====
        // md5: `Get` `cae5db76` Â· `Create` `de09de97` Â· `Save` `cf8c4a99` Â· `Update` `c82f51c9` Â· `Delete` `ffeb5dae`
        // â€” **cáº£ nÄƒm KHá»P** mĂ¡y 150, vĂ  **md5 cáº£ file** `90585079` cÅ©ng khá»›p. WS `WSCarSv.asmx.cs:6143â€¦6448`.
        // Báº£ng `Mst_Param` Ä‘Ă£ Ä‘Æ°á»£c **Ä‘á»c** á»Ÿ #675 (phÆ°Æ¡ng phĂ¡p tĂ­nh giĂ¡ vá»‘n `MCC`) nhÆ°ng **mĂ n quáº£n trá»‹ nĂ³ thĂ¬ chÆ°a port**.
        //
        // đŸ”´đŸ”´đŸ”´ **KHĂ‰P VĂ’NG Vá»I #675: KHĂ”NG CĂ“ GĂŒ NGÄ‚N HAI DĂ’NG THAM Sá» TRĂ™NG KHOĂ.**
        //   á» #675 tĂ´i ghi rá»§i ro *"`(select paramvalue from mst_param where dealercode=â€¦ and paramcode='MCC' and
        //   paramtype='MCC')` **khĂ´ng cĂ³ `top 1`** â‡’ hai dĂ²ng lĂ  SQL Ä‘á»•"*. Nay Ä‘á»c **cáº£ bá»‘n hĂ m ghi** vĂ  xĂ¡c nháº­n
        //   (luáº­t #403 â€” Ä‘Ă£ má»Ÿ vĂ  liá»‡t kĂª **toĂ n bá»™** `#region` cá»§a tá»«ng hĂ m):
        //     `Mst_Param_Create` Â· `_Save` Â· `_Update` Â· `_Delete` cĂ³ cĂ¡c region `temp / Init / Save data / Return /
        //     Catch of try / Finally of try` â€” **KHĂ”NG hĂ m nĂ o cĂ³ `#region // Check`**, cÅ©ng khĂ´ng cĂ³ lá»i gá»i `â€¦_CheckDB`.
        //   â‡’ **Táº¡o trĂ¹ng `(DealerCode, ParamCode, ParamType)` khĂ´ng bá»‹ cháº·n á»Ÿ táº§ng biz.** Rá»§i ro á»Ÿ #675 lĂ  **cĂ³ tháº­t**,
        //     khĂ´ng cĂ²n lĂ  giáº£ Ä‘á»‹nh. (Chá»‰ rĂ ng buá»™c khoĂ¡ trong DB má»›i cá»©u Ä‘Æ°á»£c â€” nguá»“n khĂ´ng dá»±a vĂ o cĂ¡i Ä‘Ă³.)
        // đŸ”´đŸ”´đŸ”´ **`Mst_Param_Save` XOĂ THEO `(DealerCode, ParamType)` â€” Tá»¨C THAY Cáº¢ NHĂ“M, KHĂ”NG PHáº¢I Sá»¬A Má»˜T THAM Sá»**:
        //     `delete from Mst_Param where (1=1) and DealerCode = @DealerCode **-- PK** and ParamType = @ParamType`
        //   **KhĂ´ng cĂ³ `ParamCode`** trong Ä‘iá»u kiá»‡n xoĂ¡ â‡’ client gá»­i thiáº¿u má»™t dĂ²ng thĂ¬ **tham sá»‘ Ä‘Ă³ biáº¿n máº¥t**.
        //   â ï¸ ChĂº thĂ­ch `-- PK` gáº¯n vĂ o `DealerCode` cĂ ng gĂ¢y hiá»ƒu nháº§m ráº±ng Ä‘Ă¢y lĂ  xoĂ¡ theo khoĂ¡ chĂ­nh.
        // đŸ”´đŸ”´đŸ”´ **CA THá»¨ MÆ¯á»œI HAI Cá»¦A Lá»P "GHI NHIá»€U CSDL"** â€” vĂ  láº§n nĂ y **hai hĂ m ghi sá»‘ CSDL KHĂC NHAU**:
        //     `Mst_Param_Create` : `_dbMain.SaveData("Mst_Param", â€¦)` **rá»“i** `_dbWH.SaveData(â€¦)`            â‡’ **2 DB**
        //     `Mst_Param_Update` : `_dbMain.SaveData(â€¦, alColumnEffective)` **rá»“i** `_dbWH.SaveData(â€¦)`      â‡’ **2 DB**
        //     `Mst_Param_Save`   : `_dbMain` **+** `_dbWH` **+** `_dbDealer`                                  â‡’ **3 DB**
        //   â‡’ Táº¡o má»™t tham sá»‘ Ä‘i vĂ o **2** CSDL, lÆ°u hĂ ng loáº¡t Ä‘i vĂ o **3** â‡’ **`_dbDealer` lá»‡ch dá»¯ liá»‡u** vá»›i hai kia
        //     náº¿u ngÆ°á»i dĂ¹ng dĂ¹ng `Create` thay vĂ¬ `Save`.
        // đŸ”´đŸ”´ **ÄIá»€U KIá»†N GHI CSDL THá»¨ BA LĂ€ Cá»œ TRANSACTION, KHĂ”NG PHáº¢I Cá»œ NGHIá»†P Vá»¤**:
        //     `if (bNeedTransaction_Dealer) { _dbDealer.ExecQuery(strSqlDelete, â€¦); }`
        //   â‡’ CĂ³ ghi sang DB Ä‘áº¡i lĂ½ hay khĂ´ng phá»¥ thuá»™c **biáº¿n Ä‘iá»u khiá»ƒn transaction**. Äá»•i cá» Ä‘Ă³ vĂ¬ lĂ½ do ká»¹ thuáº­t lĂ 
        //     **Ă¢m tháº§m Ä‘á»•i pháº¡m vi dá»¯ liá»‡u**.
        // âª **Ă‚M TĂNH â€” lá»‡nh xoĂ¡ cá»§a `Save` THAM Sá» HOĂ ÄĂNG** (`ExecQuery(sql, "@DealerCode", â€¦, "@ParamType", â€¦)`).
        // âª **Ă‚M TĂNH â€” `Mst_Param_Update` dĂ¹ng `alColumnEffective`** (chá»‰ ghi Ä‘Ăºng cĂ¡c cá»™t liá»‡t kĂª) â‡’ khĂ´ng Ä‘Ă¨ cá»™t láº¡;
        //   khĂ¡c `Create` gá»i `SaveData` **khĂ´ng** truyá»n danh sĂ¡ch cá»™t.
        // ===== đŸ”´đŸ”´đŸ”´ #692 Tá»’N KHO THEO PHá»¤ TĂ™NG / THEO Äá»NH Má»¨C BOM =====
        // `Rpt_InventoryBalance_GroupByPart` (`ZTemp.cs:1204-1342`, md5 `87eb4421`) vĂ 
        // `Rpt_InventoryBalance_StationInvQtyMin` (`:1344-1532`, md5 `b8e5c12a`) â€” **cáº£ hai KHá»P** mĂ¡y 150.
        // WS `WSCarSv.asmx.cs:33544` / `:33572`. DIFF hai hĂ m trÆ°á»›c (luáº­t #414) â€” khĂ¡c biá»‡t á»Ÿ **nguá»“n dĂ²ng**, khĂ´ng á»Ÿ WHERE.
        //
        // đŸ”´đŸ”´đŸ”´ **Bá»˜ Lá»ŒC Äáº I LĂ LUĂ”N ÄĂNG VĂŒ HAI Váº¾ LĂ€ CĂ™NG Má»˜T TOKEN** (`GroupByPart`):
        //     `and (N'@strDealerCode' **= '@strDealerCode'** or smp.DealerCode = N'@strDealerCode')`
        //   Cáº£ hai váº¿ Ä‘á»u lĂ  token `@strDealerCode`, vĂ  `Replace` thay **má»i** láº§n xuáº¥t hiá»‡n báº±ng **cĂ¹ng má»™t giĂ¡ trá»‹**
        //   â‡’ sau khi thay thĂ nh `N'VC048' = 'VC048'` â‡’ **luĂ´n TRUE** â‡’ **váº¿ thá»© hai khĂ´ng bao giá» Ä‘Æ°á»£c xĂ©t**
        //   â‡’ **bá»™ lá»c Ä‘áº¡i lĂ½ bá»‹ vĂ´ hiá»‡u hoĂ n toĂ n**: bĂ¡o cĂ¡o tá»“n kho theo mĂ£ phá»¥ tĂ¹ng tráº£ vá» **má»i Ä‘áº¡i lĂ½**.
        //   â ï¸ **Äá»‘i chiáº¿u ngay hĂ m anh em**: `StationInvQtyMin` viáº¿t `and (N'@strDealerCode' **= ''** or t.DealerCode =`
        //     `N'@strDealerCode')` â€” **Ä‘Ăºng cĂ¡ch**: rá»—ng â‡’ `N'' = ''` TRUE â‡’ má»i Ä‘áº¡i lĂ½; cĂ³ giĂ¡ trá»‹ â‡’ lá»c tháº­t.
        //   â‡’ Hai hĂ m cáº¡nh nhau, **má»™t Ä‘Ăºng má»™t sai**, khĂ¡c nhau **Ä‘Ăºng hai kĂ½ tá»±** (`''` vs `'@strDealerCode'`).
        //   đŸ“Œ KhĂ¡c #488 (á»Ÿ Ä‘Ă³ váº¿ Ä‘áº§u lĂ  `'@DealerCode' is null` â‡’ **luĂ´n FALSE** â‡’ lá»c quĂ¡ cháº·t); á»Ÿ Ä‘Ă¢y **luĂ´n TRUE**
        //     â‡’ lá»c quĂ¡ lá»ng. CĂ¹ng má»™t khuĂ´n "(máº·c Ä‘á»‹nh = táº¥t cáº£)" nhÆ°ng **há»ng theo hai hÆ°á»›ng ngÆ°á»£c nhau**.
        // đŸ”´đŸ”´đŸ”´ **Ná»I Báº¢NG Vá»I CHĂNH NĂ“ â‡’ Bá»˜ Lá»ŒC BOM Bá» VĂ” HIá»†U** (`StationInvQtyMin`):
        //     `from [@strDBName_CommonCenter].[dbo].Mst_BOM mb`
        //     `inner join #tbl_Mst_BOM_Filter t on **t.BOMCode = t.BOMCode**`   â† láº½ ra `mb.BOMCode = t.BOMCode`
        //   Äiá»u kiá»‡n ná»‘i lĂ  `t.BOMCode = t.BOMCode` â‡’ **luĂ´n TRUE** (trá»« NULL) â‡’ `mb` **khĂ´ng bá»‹ rĂ ng buá»™c gĂ¬**
        //   â‡’ láº¥y **Má»ŒI `Mst_BOM`**, rá»“i `inner join Mst_BOMDtl on mb.BOMCode = mbdt.BOMCode` â‡’ **toĂ n bá»™ Ä‘á»‹nh má»©c cá»§a
        //     má»i BOM**. Báº£ng `#tbl_Mst_BOM_Filter` Ä‘Æ°á»£c dá»±ng cĂ´ng phu (lá»c `mb.BOMCode = '@strBOMCode'`) rá»“i **vá»©t Ä‘i**.
        //   â‡’ MĂ n "tá»“n tá»‘i thiá»ƒu theo Ä‘á»‹nh má»©c BOM" **khĂ´ng lá»c theo BOM Ä‘Ă£ chá»n**.
        // đŸ”´đŸ”´ **MĂƒ Äáº I LĂ THáº¬T Bá» Bá» QUĂN TRONG MĂƒ NGUá»’N**: `--and (N'VC048' = '' or t.DealerCode = N'VC048')`
        //   â€” dĂ²ng test hardcode `VC048` **bá»‹ comment** ngay trĂªn dĂ²ng Ä‘ang cháº¡y. Port dĂ²ng ACTIVE; ghi láº¡i nhÆ° mĂ¹i.
        // đŸ”´ **Tham sá»‘ Bá» BAKE háº¿t** (`@strPartCode`, `@strDealerCode`, `@strBOMCode`) qua `StringUtils.Replace`
        //   â‡’ bá» máº·t tiĂªm SQL; `alParamsCoupleSql` **rá»—ng** â‡’ khĂ´ng dĂ­nh `[BAKE-PARAM-MIX]`.
        // đŸ”´ `GroupByPart` **báº¯t buá»™c** `and smp.PartCode = '@strPartCode'` (khĂ´ng cĂ³ nhĂ¡nh rá»—ng) â‡’ luĂ´n Ä‘Ăºng **má»™t** mĂ£.
        // đŸ”´ `and t.TotalInStockQuantity != 0.0` â‡’ phá»¥ tĂ¹ng **tá»“n báº±ng 0 bá»‹ loáº¡i** khá»i bĂ¡o cĂ¡o tá»“n kho.
        // âª **Ă‚M TĂNH â€” `Replace("@strDBName_CommonCenter", _strConfig_DBName_Main)` cháº¡y TRÆ¯á»C khi chĂ¨n template**,
        //   nhÆ°ng template `zzB_tbl_Inv_StockBalance_QtyInStock_zzE` **khĂ´ng chá»©a** token Ä‘Ă³ (Ä‘áº¿m = **0** trong
        //   `BizCarSv.zSqlTemplate.Inv.cs`) vĂ  nháº­n sáºµn tiá»n tá»‘ qua Ä‘á»‘i sá»‘ â‡’ **khĂ´ng** sĂ³t token. Kiá»ƒm rá»“i má»›i ghi.
        app.MapGet("/api/report/inventory-balance-by-part", async (AppDbContext db, ITenantContext t,
            string? partCode, string? dealerCode) =>
        {
            // Nguá»“n Báº®T BUá»˜C má»™t mĂ£ phá»¥ tĂ¹ng (khĂ´ng cĂ³ nhĂ¡nh rá»—ng) â‡’ port giá»¯ Ä‘Ăºng rĂ ng buá»™c Ä‘Ă³.
            if (string.IsNullOrWhiteSpace(partCode))
                return Results.BadRequest(new { error = "Can partCode â€” nguon viet and smp.PartCode = @strPartCode, khong co nhanh rong." });
            var code = partCode!.Trim().ToUpperInvariant();

            var parts = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.PartCode == code)
                .Select(x => new { x.PartCode, x.PartName, x.Unit, x.Quantity, x.Cost, x.FlagActive }).ToListAsync();

            // Nguá»“n LOáº I dĂ²ng tá»“n = 0 (and t.TotalInStockQuantity != 0.0).
            var rows = parts.Where(x => x.Quantity != 0m).ToList();

            return Results.Ok(new
            {
                partCode = code,
                dealerFilterRequested = dealerCode,
                count = rows.Count, rows,
                zeroStockRowsDropped = parts.Count - rows.Count,
                // ===== #692 =====
                dealerFilterAlwaysTrueBecauseBothSidesAreTheSameToken = "BO LOC DAI LY LUON DUNG VI HAI VE LA CUNG MOT TOKEN: and (N@strDealerCode = @strDealerCode or smp.DealerCode = N@strDealerCode). Ca hai ve deu la token @strDealerCode va Replace thay MOI lan xuat hien bang CUNG MOT gia tri => sau khi thay thanh N VC048 = VC048 => LUON TRUE => ve thu hai khong bao gio duoc xet => BO LOC DAI LY BI VO HIEU HOAN TOAN: bao cao ton kho theo ma phu tung tra ve MOI DAI LY",
                siblingWritesItCorrectly = "DOI CHIEU NGAY HAM ANH EM: Rpt_InventoryBalance_StationInvQtyMin viet and (N@strDealerCode = '' or t.DealerCode = N@strDealerCode) â€” DUNG CACH: rong => N'' = '' TRUE => moi dai ly; co gia tri => loc that. Hai ham canh nhau, MOT DUNG MOT SAI, khac nhau DUNG HAI KY TU",
                oppositeFailureModeToIssue488 = "Khac #488: o do ve dau la @DealerCode is null => LUON FALSE => loc qua chat; o day LUON TRUE => loc qua long. Cung mot khuon (mac dinh = tat ca) nhung HONG THEO HAI HUONG NGUOC NHAU",
                selfJoinDisablesBomFilter = "NOI BANG VOI CHINH NO => BO LOC BOM BI VO HIEU (StationInvQtyMin): from Mst_BOM mb inner join #tbl_Mst_BOM_Filter t on t.BOMCode = t.BOMCode â€” le ra mb.BOMCode = t.BOMCode. Dieu kien noi la t.BOMCode = t.BOMCode => LUON TRUE (tru NULL) => mb khong bi rang buoc gi => lay MOI Mst_BOM, roi inner join Mst_BOMDtl on mb.BOMCode = mbdt.BOMCode => TOAN BO dinh muc cua moi BOM. Bang #tbl_Mst_BOM_Filter duoc dung cong phu (loc mb.BOMCode = @strBOMCode) roi VUT DI => man ton toi thieu theo dinh muc BOM KHONG loc theo BOM da chon",
                hardcodedDealerLeftInSource = "MA DAI LY THAT BI BO QUEN TRONG MA NGUON: --and (N VC048 = '' or t.DealerCode = N VC048) â€” dong test hardcode VC048 BI COMMENT ngay tren dong dang chay; port dong ACTIVE, ghi lai nhu mui",
                allParamsAreBaked = "tham so BI BAKE het (@strPartCode, @strDealerCode, @strBOMCode) qua StringUtils.Replace => be mat tiem SQL; alParamsCoupleSql RONG => khong dinh [BAKE-PARAM-MIX]",
                partCodeIsMandatory = "GroupByPart BAT BUOC and smp.PartCode = @strPartCode (khong co nhanh rong) => luon dung MOT ma",
                zeroStockExcluded = "and t.TotalInStockQuantity != 0.0 => phu tung ton bang 0 BI LOAI khoi bao cao ton kho",
                negativeTemplateHasNoLeftoverToken = "AM TINH: Replace(@strDBName_CommonCenter, _strConfig_DBName_Main) chay TRUOC khi chen template, nhung template zzB_tbl_Inv_StockBalance_QtyInStock_zzE KHONG chua token do (dem = 0 trong BizCarSv.zSqlTemplate.Inv.cs) va nhan san tien to qua doi so => KHONG sot token. Kiem roi moi ghi",
                miniModelGapPaidAt720 = "#990: GHI CHU NO NAY DA STALE â€” nhanh StationInvQtyMin duoc port DAY DU rieng o #720 (`GET /api/report/station-inv-qtymin-bom`, Program.cs ~55813), dung BomLine.BOMCode/PartCode (Â§12 them o do) thay Mst_BOMDtl. ServicePart cung DA CO DealerCode tu truoc #720 xac nhan. Diem nay (endpoint GroupByPart) khong can port lai StationInvQtyMin â€” trung endpoint rieng da co.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #691 DANH Má»¤C Äáº¦U VIN â†’ MODEL `Mst_VINModelOrginal_*` (`BizCarSv.Master.cs:9113-9866`) =====
        // md5: `Get` `3235b1dc` Â· `Create` `bf247fb3` Â· `Update` `5289191d` Â· `Delete` `429708dc` Â· `Import` `62e8c2df`
        // â€” **cáº£ nÄƒm KHá»P** mĂ¡y 150. WS `WSCarSv.asmx.cs:28717â€¦28844`. **Tráº£ ná»£ #651** (báº£ng nĂ y Ä‘Ă£ bá»‹ Äá»ŒC á»Ÿ nhiá»u bĂ¡o
        // cĂ¡o nhÆ°ng **mĂ n quáº£n trá»‹ chÆ°a tá»«ng port**).
        // đŸ”´ **TĂN Báº¢NG/Cá»˜T SAI CHĂNH Táº¢**: `Mst_VIN_Model_**Orginal**` vĂ  cá»™t `**Orginal**Code` â€” thiáº¿u chá»¯ `i`.
        //   Giá»¯ **nguyĂªn vÄƒn** (luáº­t Háº°NG â‰  GIĂ TRá»); "sá»­a cho Ä‘Ăºng" lĂ  trá» sai báº£ng/cá»™t.
        //
        // đŸ”´đŸ”´đŸ”´ **DANH Má»¤C CHá»ˆ ÄÆ¯á»¢C GHI TRĂN `_dbMain`, NHÆ¯NG BĂO CĂO KHO Äá»ŒC Báº¢N TRĂN `_dbWH`**:
        //   đŸ“Œ Grep toĂ n `TERP.BizCarSv`: **khĂ´ng má»™t hĂ m nĂ o** ghi `Mst_VINModelOrginal` vĂ o `_dbWH` hay `_dbDealer`
        //     (0 hit). Cáº£ nÄƒm hĂ m CRUD Ä‘á»u `_dbMain.SaveData(...)` / `_dbMain.ExecQuery(...)`.
        //   đŸ“Œ NhÆ°ng trong `BizCarSv.WH.cs` (cĂ¡c hĂ m cháº¡y trĂªn `_dbWH`) báº£ng Ä‘Æ°á»£c ná»‘i **KHĂ”NG cĂ³ tiá»n tá»‘**:
        //     `left join Mst_VINModelOrginal mvo --//[mylock]` (5 chá»—) â‡’ Ä‘á»c **báº£n trĂªn chĂ­nh DB kho**.
        //   đŸ“Œ Äáº¿m hai cĂ¡ch viáº¿t toĂ n táº§ng biz: **cĂ³** tiá»n tá»‘ `[@strDBName_CommonCenter].[dbo].` = **3** chá»— Â·
        //     **khĂ´ng** tiá»n tá»‘ = **11** chá»— â‡’ má»™t sá»‘ bĂ¡o cĂ¡o Ä‘á»c báº£n **Main**, sá»‘ khĂ¡c Ä‘á»c báº£n **WH**.
        //   â‡’ Náº¿u hai báº£n lá»‡ch nhau thĂ¬ **cĂ¹ng má»™t xe ra hai model khĂ¡c nhau tuá»³ bĂ¡o cĂ¡o**. Viá»‡c Ä‘á»“ng bá»™ hai báº£n
        //     **khĂ´ng náº±m trong táº§ng biz** â€” pháº£i do job/replication bĂªn ngoĂ i; **khĂ´ng kiá»ƒm chá»©ng Ä‘Æ°á»£c tá»« source**
        //     â‡’ ghi lĂ  **rá»§i ro cáº§n Ä‘o trĂªn DB tháº­t**, khĂ´ng káº¿t luáº­n lĂ  bug.
        //
        // đŸ”´đŸ”´đŸ”´ **GUARD CREATE/UPDATE/DELETE Báº¤T Äá»I Xá»¨NG BA KIá»‚U** (luáº­t #404 â€” Ä‘á»‘i chiáº¿u **cáº£ ba**):
        //   Â· `_Create` : kiá»ƒm `strVINCode.Length != 4 && != 5` â‡’ `â€¦_InvalidVINCode_Length`; rá»“i `regex.IsMatch(...)`
        //     vá»›i `pattern = "[^a-zA-Z0-9]"` â‡’ `â€¦_InvalidVINCode` (cháº·n kĂ½ tá»± khĂ´ng pháº£i chá»¯-sá»‘).
        //     đŸ”´ **KHĂ”NG kiá»ƒm trĂ¹ng `VINCode`** â‡’ táº¡o hai dĂ²ng cĂ¹ng Ä‘áº§u VIN **khĂ´ng bá»‹ cháº·n**.
        //   Â· `_Update` : **chá»‰** kiá»ƒm báº£n ghi **tá»“n táº¡i** (`â€¦_TableNotFound`). **KHĂ”NG** kiá»ƒm Ä‘á»™ dĂ i, **KHĂ”NG** regex
        //     â‡’ dá»¯ liá»‡u vĂ o báº±ng Ä‘Æ°á»ng sá»­a **khĂ´ng chá»‹u rĂ ng buá»™c nĂ o** mĂ  Ä‘Æ°á»ng táº¡o pháº£i chá»‹u.
        //   Â· `_Delete` : kiá»ƒm tá»“n táº¡i (`â€¦_VINNotFound`) â€” khá»‘i nĂ y náº±m trong `#region // Temp`, **khĂ´ng** tĂªn `Check`
        //     â‡’ Ä‘á»c theo **tĂªn region** sáº½ tÆ°á»Ÿng "khĂ´ng cĂ³ guard"; pháº£i Ä‘á»c **thĂ¢n**.
        // đŸ”´đŸ”´ **TRĂ™NG `VINCode` LĂ€ NGUá»’N Gá»C Cá»¦A BáºªY Ná» DĂ’NG ÄĂƒ GHI á» #651/#655**: vĂ¬ `VINCode` cĂ³ **hai Ä‘á»™ dĂ i** (4 vĂ 
        //   5), bĂ¡o cĂ¡o pháº£i ná»‘i `on (left(VIN,4) = VINCode or left(VIN,5) = VINCode)` â‡’ má»™t xe khá»›p **cáº£ hai** dĂ²ng
        //   danh má»¥c thĂ¬ ra **hai dĂ²ng**. Nay biáº¿t thĂªm: **khĂ´ng cĂ³ guard trĂ¹ng** nĂªn danh má»¥c **cĂ³ thá»ƒ** chá»©a cáº£ `1AB2`
        //   láº«n `1AB23` cĂ¹ng lĂºc. Port thĂªm guard trĂ¹ng + Ä‘áº¿m `prefixCollisions`.
        // âª **Ă‚M TĂNH â€” cáº£ nÄƒm hĂ m CHá»ˆ ghi `_dbMain`** â‡’ **khĂ´ng** pháº£i ca "ghi nhiá»u CSDL" (khĂ¡c #690).
        // âª **Ă‚M TĂNH â€” `_Get` tham sá»‘ hoĂ¡ Ä‘Ăºng** (4 `BuildClause` + `ref alParamsCoupleSql`); nhÆ°ng cáº£ bá»‘n Ä‘á»u Ä‘Ă²i
        //   **toĂ¡n tá»­** â‡’ gá»­i tráº§n lĂ  `where (1=1)` â‡’ tráº£ **cáº£ danh má»¥c** (#410). Port Ă©p phĂ¢n trang.
        app.MapGet("/api/mstvinmodelorginals", async (AppDbContext db, ITenantContext t,
            string? vinCode, string? modelCode, string? orginalCode, string? flagActive,
            int? recordStart, int? recordCount) =>
        {
            var qy = db.MstVinModelOrginals.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vinCode)) qy = qy.Where(x => x.VINCode == vinCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(modelCode)) qy = qy.Where(x => x.ModelCode == modelCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(orginalCode)) qy = qy.Where(x => x.OrginalCode == orginalCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive!.Trim());

            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var items = await qy.OrderBy(x => x.VINCode).Skip(skip).Take(take)
                .Select(x => new { x.VINCode, x.ModelCode, x.OrginalCode, x.FlagActive, x.Remark, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })   // #1340 Â§12
                .ToListAsync();

            // Äo trá»±c tiáº¿p báº«y ná»Ÿ dĂ²ng cá»§a #651/#655: Ä‘áº§u VIN 4 kĂ½ tá»± nĂ o lĂ  TIá»€N Tá» cá»§a má»™t Ä‘áº§u VIN 5 kĂ½ tá»±?
            var all = await qy.Select(x => x.VINCode).ToListAsync();
            var four = all.Where(x => x.Length == 4).ToHashSet();
            var collisions = all.Where(x => x.Length == 5 && four.Contains(x.Substring(0, 4)))
                .Select(x => new { five = x, four = x.Substring(0, 4) }).ToList();

            return Results.Ok(new
            {
                count = items.Count, total, skip, take, items,
                prefixCollisions = collisions,
                // ===== #691 =====
                sourceNameIsMisspelled = "TEN BANG/COT SAI CHINH TA: Mst_VINModel_Orginal va cot OrginalCode â€” thieu chu i (dung phai la Original). Giu NGUYEN VAN theo luat HANG KHAC GIA TRI; sua cho dung la tro sai bang/cot",
                masterWritesOnlyMainButWhReportsReadWhCopy = "DANH MUC CHI DUOC GHI TREN _dbMain NHUNG BAO CAO KHO DOC BAN TREN _dbWH: grep toan TERP.BizCarSv â€” KHONG mot ham nao ghi Mst_VINModelOrginal vao _dbWH hay _dbDealer (0 hit); ca nam ham CRUD deu _dbMain.SaveData/_dbMain.ExecQuery. Nhung trong BizCarSv.WH.cs (cac ham chay tren _dbWH) bang duoc noi KHONG co tien to: left join Mst_VINModelOrginal mvo (5 cho) => doc ban tren chinh DB kho. Dem hai cach viet toan tang biz: CO tien to [@strDBName_CommonCenter].[dbo]. = 3 cho, KHONG tien to = 11 cho => mot so bao cao doc ban Main, so khac doc ban WH => neu hai ban lech thi CUNG MOT XE RA HAI MODEL KHAC NHAU TUY BAO CAO. Viec dong bo KHONG nam trong tang biz, phai do job/replication ben ngoai; khong kiem chung duoc tu source => RUI RO CAN DO TREN DB THAT, khong ket luan la bug",
                threeWayAsymmetricGuards = "GUARD CREATE/UPDATE/DELETE BAT DOI XUNG BA KIEU (luat #404): _Create kiem strVINCode.Length != 4 && != 5 => â€¦_InvalidVINCode_Length, roi regex.IsMatch voi pattern [^a-zA-Z0-9] => â€¦_InvalidVINCode; NHUNG KHONG kiem trung VINCode. _Update CHI kiem ban ghi ton tai (â€¦_TableNotFound), KHONG kiem do dai, KHONG regex => du lieu vao bang duong sua KHONG chiu rang buoc nao ma duong tao phai chiu. _Delete kiem ton tai (â€¦_VINNotFound) nhung khoi do nam trong #region // Temp chu KHONG ten Check => doc theo TEN REGION se tuong khong co guard, phai doc THAN",
                duplicateVinCodeExplainsRowFanOut = "TRUNG VINCode LA NGUON GOC CUA BAY NO DONG DA GHI O #651/#655: vi VINCode co HAI DO DAI (4 va 5), bao cao phai noi on (left(VIN,4) = VINCode or left(VIN,5) = VINCode) => mot xe khop CA HAI dong danh muc thi ra HAI DONG. Nay biet them: KHONG co guard trung nen danh muc CO THE chua ca 1AB2 lan 1AB23 cung luc",
                vinCodeRules = "VINCode: do dai 4 hoac 5, chi chu-so (regex chan [^a-zA-Z0-9]); guard nay CHI co o _Create",
                negativeSingleDatabaseWrite = "AM TINH: ca nam ham CHI ghi _dbMain => KHONG phai ca ghi-nhieu-CSDL (khac #690)",
                negativeGetIsParameterisedButReturnsAll = "AM TINH: _Get tham so hoa dung (4 BuildClause + ref alParamsCoupleSql); nhung ca bon deu doi TOAN TU => gui tran la where (1=1) => tra CA DANH MUC (#410). Port ep phan trang",
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstvinmodelorginals", async (MstVinModelOrginalDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (dto.VINCode ?? "").Trim().ToUpperInvariant();
            // Guard 1 cá»§a nguá»“n (_Create): Ä‘á»™ dĂ i PHáº¢I lĂ  4 hoáº·c 5.
            if (code.Length != 4 && code.Length != 5)
                return Results.BadRequest(new { error = "Mst_VINModelOrginal_Create_InvalidVINCode_Length", vinCode = code, allowed = "4,5" });
            // Guard 2 cá»§a nguá»“n: regex [^a-zA-Z0-9] khá»›p lĂ  Lá»–I (chá»‰ cho chá»¯ vĂ  sá»‘).
            if (System.Text.RegularExpressions.Regex.IsMatch(code, "[^a-zA-Z0-9]"))
                return Results.BadRequest(new { error = "Mst_VINModelOrginal_Create_InvalidVINCode", vinCode = code });
            var existed = await db.MstVinModelOrginals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINCode == code);
            if (existed is not null)
                return Results.Conflict(new
                {
                    error = "Mst_VINModelOrginal_DuplicateVINCode",
                    sourceHasNoSuchGuard = "nguon _Create KHONG kiem trung VINCode â€” guard nay do PORT them, vi trung dau VIN chinh la nguon go bay no dong o #651/#655",
                    vinCode = code,
                });
            // #1191 SUA BUG THAT: nguon Mst_VINModelOrginal_Create (BizCarSv.Master.cs:9340+92-96) ghi du 4 cot
            // nhat ky khi tao â€” cong don le nay chi co CreatedDate, thieu CreatedBy/LogLUDateTime/LogLUBy.
            var by1191 = (partnerUserCode ?? "system").Trim(); var now1191 = DateTime.Now;
            db.MstVinModelOrginals.Add(new MstVinModelOrginal
            {
                OrgId = t.OrgId, VINCode = code,
                ModelCode = dto.ModelCode?.Trim().ToUpperInvariant(),
                OrginalCode = dto.OrginalCode?.Trim().ToUpperInvariant(),
                FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!.Trim(),
                Remark = dto.Remark, CreatedDate = now1191,
                CreatedBy = by1191, LogLUDateTime = now1191, LogLUBy = by1191,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { vinCode = code, dto.ModelCode, dto.OrginalCode });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´đŸ”´ #735 Há»† Sá» GIĂ Dá»CH Vá»¤ `Ser_Mst_CusServiceFactor_Get` + `_Update` =====
        // `BizCarSv.Service.cs` â€” `_Get` :6026-6201 md5 `1185c7b3` Â· `_Update` :6203-6382 md5 `c99110b3`.
        // â†’ `GET|PUT /api/cusservicefactors`. **Anh em NGAY Cáº NH #734** trong cĂ¹ng file â‡’ DIFF CHĂ‰O hai hĂ m `_Get`
        // theo luáº­t #414 (chá»© khĂ´ng Ä‘á»c láº¡i tá»« Ä‘áº§u).
        //
        // đŸ”´đŸ”´đŸ”´đŸ”´ **XOĂ Má»˜T NÆ I, CHĂˆN HAI NÆ I â‡’ CSDL KHO TĂCH LUá»¸ DĂ’NG CÅ¨ VÄ¨NH VIá»„N**:
        //   Äáº¿m ghi tá»«ng handle (luáº­t `C0-ducentesimustricesimusquartus`):
        //     `_dbMain`  : `SaveData` = **1** Â· `ExecNonQuery` = **1** (cĂ¢u `delete`)
        //     `_dbWH`    : `SaveData` = **1** Â· `ExecNonQuery` = **0**   â† **CHĂˆN mĂ  KHĂ”NG XOĂ**
        //     `_dbDealer`: `SaveData` = **0** Â· `ExecNonQuery` = **0**   â† má»Ÿ + commit transaction, **ghi 0 láº§n**
        //   â‡’ Má»—i láº§n sá»­a há»‡ sá»‘: Main **xoĂ¡-rá»“i-chĂ¨n**, cĂ²n WH **chá»‰ chĂ¨n** â‡’ **WH nhĂ¢n báº£n dĂ²ng theo má»—i láº§n sá»­a**,
        //     vĂ  há»‡ sá»‘ **cÅ© khĂ´ng bao giá» bá»‹ xoĂ¡** á»Ÿ WH â‡’ bĂ¡o cĂ¡o cháº¡y trĂªn WH sáº½ tháº¥y **nhiá»u há»‡ sá»‘ cho cĂ¹ng má»™t cáº·p**
        //     `(SerID, CusTypeID, DealerCode)`.
        //   đŸ“Œ **Náº¶NG HÆ N #726**: á»Ÿ #726 WH bá»‹ **bá» quĂªn hoĂ n toĂ n** (dá»… tháº¥y khi Ä‘á»‘i chiáº¿u); á»Ÿ Ä‘Ă¢y WH Ä‘Æ°á»£c ghi **má»™t
        //     ná»­a**, nĂªn nhĂ¬n qua **tÆ°á»Ÿng Ä‘Ă£ Ä‘á»“ng bá»™**. Chá»‰ Ä‘áº¿m **riĂªng `ExecNonQuery`** má»›i lá»™.
        // đŸ”´đŸ”´đŸ”´ **BA HĂ€M ANH EM Cáº NH NHAU, BA MĂ” HĂŒNH GHI KHĂC NHAU** â€” trong **cĂ¹ng má»™t file**, cĂ¹ng vai trĂ²
        //   "há»‡ sá»‘ giĂ¡ theo loáº¡i khĂ¡ch":
        //     Â· **#734** `CusPartFactor_Update`   : xoĂ¡ **3** CSDL (`_dbDealer` bá»c `if (bNeedTransaction_Dealer)`),
        //       chĂ¨n **3** â‡’ **cĂ¢n**.
        //     Â· **#735** `CusServiceFactor_Update`: xoĂ¡ **1** (`_dbMain`), chĂ¨n **2** (`_dbMain` + `_dbWH`) â‡’ **lá»‡ch**.
        //     Â· **#732** `CampaignMarketing_Create`: `_dbDealer` má»Ÿ transaction, ghi **0**, rollback á»Ÿ lá»‘i ra thĂ nh cĂ´ng.
        //   â‡’ KhĂ´ng cĂ³ quy Æ°á»›c chung; **má»—i hĂ m má»™t kiá»ƒu**. ÄĂ¢y lĂ  lĂ½ do luáº­t "Ä‘áº¿m ghi cho Tá»ªNG handle" pháº£i cháº¡y
        //     **á»Ÿ má»i mĂ n ghi**, khĂ´ng suy tá»« mĂ n trÆ°á»›c.
        // đŸ”´đŸ”´đŸ”´ **HAI Báº¢NG Há»† Sá» Náº°M á» HAI CSDL KHĂC NHAU**:
        //     há»‡ sá»‘ **phá»¥ tĂ¹ng** (#734): `left join **Ser_Mst_CusPartFactor** cpf`            â† CSDL hiá»‡n hĂ nh
        //     há»‡ sá»‘ **dá»‹ch vá»¥** (Ä‘Ă¢y)  : `left join **[@strDBName_CommonCenter].[dbo]**.Ser_Mst_CusServiceFactor csf`
        //   â‡’ CĂ¹ng vai trĂ² nghiá»‡p vá»¥ nhÆ°ng **má»™t báº£ng á»Ÿ CSDL Ä‘á»‹a phÆ°Æ¡ng, má»™t báº£ng á»Ÿ CSDL trung tĂ¢m**.
        //     Äiá»u Ä‘Ă³ giáº£i thĂ­ch vĂ¬ sao `_Update` cá»§a hai hĂ m ghi khĂ¡c nhau â€” nhÆ°ng **khĂ´ng** giáº£i thĂ­ch Ä‘Æ°á»£c vĂ¬ sao
        //     WH bá»‹ chĂ¨n-mĂ -khĂ´ng-xoĂ¡. **Ghi cá», khĂ´ng káº¿t luáº­n.**
        // đŸ”´đŸ”´ **NHĂƒN LOG GĂN Lá»†CH â€” Tá»ª Vá»°NG Láº **: `alParamsCoupleError` cá»§a báº£n dá»‹ch vá»¥ ghi
        //     `, "**strPlateNo**", strIsActiveList`
        //   â€” nhĂ£n nĂ³i **"biá»ƒn sá»‘ xe"** nhÆ°ng giĂ¡ trá»‹ lĂ  **danh sĂ¡ch cá» hoáº¡t Ä‘á»™ng**; báº£n phá»¥ tĂ¹ng (#734) ghi **Ä‘Ăºng**
        //   `"strIsActiveList"`. â‡’ Log sá»± cá»‘ sáº½ chá»‰ sai tĂªn tham sá»‘ (há» #709), vĂ  "biá»ƒn sá»‘ xe" lĂ  **tá»« vá»±ng cá»§a mĂ n xe**
        //   lá»t vĂ o hĂ m há»‡ sá»‘ giĂ¡ dá»‹ch vá»¥.
        // đŸ”´ **Máº¤T TIá»€N Tá» `N` TRĂN CHUá»–I**: báº£n dá»‹ch vá»¥ `and (s.DealerCode = 'zzzzHTCDealerCode')` trong khi báº£n phá»¥
        //   tĂ¹ng `= N'zzzzHTCDealerCode'` â‡’ so **varchar** thay vĂ¬ **nvarchar** â‡’ Ă©p kiá»ƒu ngáº§m. MĂ£ `"HTC"` toĂ n ASCII
        //   nĂªn **vĂ´ háº¡i**, nhÆ°ng lĂ  báº¥t nháº¥t trong cáº·p hĂ m sinh Ä‘Ă´i.
        // âª **Ă‚M TĂNH â€” cĂ¹ng cĂ´ng thá»©c `COALESCE(csf.Factor, ct.CusFactor, 1)`** vĂ  cĂ¹ng báº«y `in (N'zzzzâ€¦')` nhÆ° #734
        //   â‡’ **khĂ´ng** láº·p láº¡i phĂ¢n tĂ­ch, chá»‰ trá» vá» #734.
        // âª **Ă‚M TĂNH â€” thá»© tá»± má»‡nh Ä‘á» `WHERE` khĂ¡c nhau** giá»¯a hai báº£n (`SerID`â†’`CusTypeID`â†’`IsActive` vs
        //   `PartID`â†’`IsActive`â†’`CusTypeID`) â‡’ **khĂ´ng Ä‘á»•i káº¿t quáº£**, chá»‰ lĂ  dáº¥u váº¿t chĂ©p tay.
        app.MapGet("/api/cusservicefactors", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? serIdList, string? cusTypeId) =>
        {
            const string HTCDealerCode = "HTC";
            var dealerRaw = (dealerCodeList ?? "").Trim();
            var callerSentCommaList = dealerRaw.Contains(',') && !dealerRaw.Contains('\'');
            var dealers = dealerRaw.Length == 0 ? new List<string>()
                : dealerRaw.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();

            var types = await db.CustomerTypes.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1"
                    && c.DealerCode != null && dealers.Contains(c.DealerCode))
                .Select(c => new { c.CusTypeCode, c.CusTypeName, c.CusFactor }).ToListAsync();

            // #925: doi nguon tu ServiceMstService (KHONG co duong ghi nao, du lieu luon RONG) sang ServiceItemMst
            // (nguon that cua Ser_Mst_Service, duoc ghi qua POST /api/serviceitems â€” xem #925 o entity ServiceMstService).
            var svcQ = db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(serIdList)) svcQ = svcQ.Where(x => x.SerCode == serIdList!.Trim());
            var services = await svcQ.Select(x => new { x.SerCode, x.SerName, x.Price, x.DealerCode }).ToListAsync();
            services = services.Where(x => x.DealerCode == HTCDealerCode
                || (x.DealerCode != null && dealers.Contains(x.DealerCode))).ToList();

            var factors = await db.CusServiceFactors.Where(f => f.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var factorFellBackToOne = 0;
            var rows = new List<object>();
            foreach (var s in services)
                foreach (var ct in types)
                {
                    if (!string.IsNullOrWhiteSpace(cusTypeId) && ct.CusTypeCode != cusTypeId!.Trim()) continue;
                    var own = factors.FirstOrDefault(f => f.SerID == s.SerCode && f.CusTypeID == ct.CusTypeCode
                        && f.DealerCode != null && dealers.Contains(f.DealerCode));
                    decimal factor;
                    if (own?.Factor is not null) factor = own.Factor!.Value;
                    else if (ct.CusFactor != 0) factor = ct.CusFactor;
                    else { factor = 1m; factorFellBackToOne++; }
                    rows.Add(new
                    {
                        SerID = s.SerCode, s.SerName, CusTypeID = ct.CusTypeCode, ct.CusTypeName,
                        Factor = factor, Price = s.Price * factor, BasePrice = s.Price,
                    });
                }

            return Results.Ok(new
            {
                count = rows.Count, rows, factorFellBackToOne, callerSentCommaList,
                // ===== #735 =====
                twoFactorTablesLiveInTwoDifferentDatabases = "HAI BANG HE SO NAM O HAI CSDL KHAC NHAU: he so PHU TUNG (#734) dung left join Ser_Mst_CusPartFactor cpf (CSDL hien hanh); he so DICH VU (day) dung left join [@strDBName_CommonCenter].[dbo].Ser_Mst_CusServiceFactor csf (CSDL TRUNG TAM) => cung vai tro nghiep vu nhung MOT BANG O CSDL DIA PHUONG, MOT BANG O CSDL TRUNG TAM. Dieu do giai thich vi sao _Update cua hai ham ghi khac nhau â€” nhung KHONG giai thich duoc vi sao WH bi chen-ma-khong-xoa. GHI CO, KHONG KET LUAN",
                logLabelSaysPlateNoButValueIsActiveFlagList = "NHAN LOG GAN LECH â€” TU VUNG LA: alParamsCoupleError cua ban dich vu ghi (strPlateNo, strIsActiveList) â€” nhan noi BIEN SO XE nhung gia tri la DANH SACH CO HOAT DONG; ban phu tung (#734) ghi DUNG strIsActiveList => log su co se chi sai ten tham so (ho #709), va bien-so-xe la TU VUNG CUA MAN XE lot vao ham he so gia dich vu",
                missingNPrefixOnStringLiteral = "MAT TIEN TO N TREN CHUOI: ban dich vu and (s.DealerCode = zzzzHTCDealerCode) trong khi ban phu tung = N zzzzHTCDealerCode => so varchar thay vi nvarchar => ep kieu ngam. Ma HTC toan ASCII nen VO HAI, nhung la bat nhat trong cap ham sinh doi",
                sameCoalesceAndInListTrapAsIssue734 = "AM TINH: cung cong thuc COALESCE(csf.Factor, ct.CusFactor, 1) va cung bay in (N zzzzâ€¦) nhu #734 => khong lap lai phan tich, tro ve #734",
            });
        }).RequireAuthorization();


        // #735 `Ser_Mst_CusServiceFactor_Update` (`:6203`) â€” xoĂ¡ 1 CSDL, chĂ¨n 2 CSDL.
        app.MapPut("/api/cusservicefactors", async (CusServiceFactorUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_CusServiceFactor_Update_WithoutService" });

            var serId = (dto.SerID ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            var filterIsEmpty = serId.Length == 0 && dealer.Length == 0;

            var qy = db.CusServiceFactors.Where(f => f.OrgId == t.OrgId);
            if (serId.Length > 0) qy = qy.Where(f => f.SerID == serId);
            if (dealer.Length > 0) qy = qy.Where(f => f.DealerCode == dealer);
            var old = await qy.ToListAsync();
            var deleted = old.Count;
            db.CusServiceFactors.RemoveRange(old);

            foreach (var r in dto.Rows)
                db.CusServiceFactors.Add(new CusServiceFactor
                {
                    OrgId = t.OrgId, SerID = r.SerID, CusTypeID = r.CusTypeID,
                    DealerCode = r.DealerCode ?? dealer, Factor = r.Factor,
                });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted, inserted = dto.Rows.Count, filterIsEmpty,
                deletesInOnePlaceButInsertsInTwo = "XOA MOT NOI, CHEN HAI NOI => CSDL KHO TICH LUY DONG CU VINH VIEN. Dem ghi tung handle: _dbMain SaveData=1 ExecNonQuery=1 (cau delete); _dbWH SaveData=1 ExecNonQuery=0 (CHEN MA KHONG XOA); _dbDealer SaveData=0 ExecNonQuery=0 (mo + commit transaction, GHI 0 LAN). => Moi lan sua he so: Main xoa-roi-chen, con WH CHI CHEN => WH NHAN BAN DONG theo moi lan sua, he so CU KHONG BAO GIO BI XOA o WH => bao cao chay tren WH se thay NHIEU HE SO cho cung mot cap (SerID, CusTypeID, DealerCode). NANG HON #726: o do WH bi BO QUEN HOAN TOAN (de thay khi doi chieu); o day WH duoc ghi MOT NUA nen nhin qua TUONG DA DONG BO. Chi dem RIENG ExecNonQuery moi lo",
                threeSiblingsThreeWriteModels = "BA HAM ANH EM CANH NHAU, BA MO HINH GHI KHAC NHAU trong CUNG MOT FILE, cung vai tro he-so-gia-theo-loai-khach: #734 CusPartFactor_Update xoa 3 CSDL (_dbDealer boc if (bNeedTransaction_Dealer)), chen 3 => CAN; #735 CusServiceFactor_Update xoa 1 (_dbMain), chen 2 (_dbMain + _dbWH) => LECH; #732 CampaignMarketing_Create _dbDealer mo transaction, ghi 0, rollback o loi ra thanh cong. KHONG CO QUY UOC CHUNG, moi ham mot kieu => luat dem-ghi-cho-TUNG-handle phai chay O MOI MAN GHI, khong suy tu man truoc",
                emptyFilterRiskSameAs734 = "Bo loc rong van dung BuildClauseConditionList nhu #734 => menh de rong => delete â€¦ where (1=1) tren _dbMain. Guard duy nhat cung chi kiem DataSet co dong => cung lo hong nhu #734, KHONG co gi chan",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´đŸ”´ #734 Há»† Sá» GIĂ PHá»¤ TĂ™NG THEO LOáº I KHĂCH `Ser_Mst_CusPartFactor_Get` + `_Update` =====
        // `BizCarSv.Service.cs` â€” `_Get` :6384-6562 md5 `78b9da54` Â· `_Update` :6564-6792 md5 `b65fbede`
        // (file 19588 dĂ²ng). â†’ `GET /api/cuspartfactors`, `PUT /api/cuspartfactors`.
        // Äá»‘i chiáº¿u cáº·p theo #404. **Ăp ngay káº¿t luáº­n #733** Ä‘á»ƒ Ä‘á»c Ä‘Ăºng pháº§n `_dbDealer`.
        //
        // đŸ”´đŸ”´đŸ”´đŸ”´ **Bá»˜ Lá»ŒC Rá»–NG â‡’ XOĂ Sáº CH Báº¢NG Há»† Sá» â€” VĂ€ á» ÄĂ‚Y KHĂ”NG CĂ“ GUARD NĂ€O CHáº¶N**:
        //     `select t.CusTypeID, t.DealerCode, t.PartID **into #tblSer_Mst_CusPartFactor_Filter**`
        //     `from Ser_Mst_CusPartFactor t where (1=1) zzzzClauseWherePartID zzzzClauseWhereDealerCode;`
        //     `delete t from Ser_Mst_CusPartFactor t inner join #tblâ€¦_Filter f on â€¦;`
        //   Hai má»‡nh Ä‘á» Ä‘á»u do `SqlUtils.BuildClauseConditionList(â€¦, strPartID/strDealerCode, "|")` sinh, mĂ  helper Ä‘Ă³
        //   **tráº£ chuá»—i Rá»–NG** khi tham sá»‘ rá»—ng â‡’ báº£ng lá»c chá»©a **TOĂ€N Bá»˜** báº£ng â‡’ `delete` **xoĂ¡ sáº¡ch báº£ng há»‡ sá»‘**.
        //   đŸ”´ **KHĂC #731 á» CHá»– QUYáº¾T Äá»NH**: á»Ÿ #731 `CheckExistCam` cháº·n há»™ trÆ°á»›c khi tá»›i cĂ¢u `delete`. á» Ä‘Ă¢y guard
        //     duy nháº¥t lĂ  `#region // Check Input Detail` â€” vĂ  nĂ³ **chá»‰ kiá»ƒm `ds_CusPartFactor` cĂ³ dĂ²ng khĂ´ng**
        //     (`if (Tables.Count < 1 || Tables[0].Rows.Count < 1) throw â€¦_WithoutService`), **KHĂ”NG** kiá»ƒm `strPartID`
        //     hay `strDealerCode` rá»—ng.
        //   â‡’ Gá»i vá»›i `PartID=""`, `DealerCode=""` **nhÆ°ng DataSet cĂ³ dĂ²ng** â‡’ **xoĂ¡ sáº¡ch toĂ n bá»™ há»‡ sá»‘ giĂ¡ cá»§a má»i Ä‘áº¡i
        //     lĂ½, má»i phá»¥ tĂ¹ng**, rá»“i chĂ¨n láº¡i vĂ i dĂ²ng. **KhĂ´ng cĂ³ gĂ¬ cháº·n.**
        // âªâª **DÆ¯Æ NG TĂNH â€” ĂP Dá»¤NG ÄĂNG Káº¾T LUáº¬N #733**: cĂ¢u xoĂ¡ á»Ÿ CSDL Ä‘áº¡i lĂ½ Ä‘Æ°á»£c bá»c
        //     `if (bNeedTransaction_Dealer) { _dbDealer.ExecNonQuery(strSQLDelete); }`
        //   â‡’ khi `bIsWSMain` (lĂºc `_dbDealer` **chĂ­nh lĂ ** `_dbMain`) thĂ¬ **khĂ´ng** xoĂ¡ láº§n hai trĂªn cĂ¹ng CSDL.
        //   â‡’ **ÄĂ¢y lĂ  cĂ¡ch viáº¿t ÄĂNG**, vĂ  lĂ  **Ä‘á»‘i láº­p trá»±c tiáº¿p** vá»›i #732 (`_dbDealer` má»Ÿ transaction rá»“i rollback,
        //     ghi 0 láº§n). CĂ¹ng má»™t cáº¥u hĂ¬nh háº¡ táº§ng, **hai cĂ¡ch xá»­ lĂ½ khĂ¡c háº³n nhau**.
        //   đŸ“Œ Äáº¿m ghi tá»«ng handle: `_dbMain.SaveData`=**1** Â· `_dbWH.SaveData`=**1** Â· `_dbDealer.SaveData`=**1**
        //     â‡’ **máº«u ngÆ°á»£c thá»© TÆ¯** cho #726 (sau #728/#730/#731).
        // đŸ”´đŸ”´đŸ”´ **`in (N'zzzzDealerCodeList')` â€” DANH SĂCH PHáº¢I Tá»° MANG Dáº¤U NHĂY**:
        //     `on (ct.DealerCode in (N'zzzzDealerCodeList'))` vĂ  `zzzzDealerCodeList` â† `strDealerCodeList` **bake**
        //     tháº³ng qua `StringUtils.Replace`.
        //   â‡’ Gá»­i **má»™t** mĂ£ (`VN029`) thĂ¬ thĂ nh `in (N'VN029')` â€” Ä‘Ăºng. Gá»­i **danh sĂ¡ch** `VN029,VN030` thĂ¬ thĂ nh
        //     `in (N'VN029,VN030')` = **Má»˜T chuá»—i** â‡’ **khĂ´ng khá»›p gĂ¬, tráº£ rá»—ng im láº·ng**.
        //   â‡’ Muá»‘n nhiá»u mĂ£ thĂ¬ client pháº£i tá»± gá»­i `VN029',N'VN030` â€” **há»£p Ä‘á»“ng API ngáº§m**, vĂ  Ä‘á»“ng thá»i lĂ  **bá» máº·t
        //     tiĂªm SQL**. CĂ¹ng há» "tĂªn tham sá»‘ nĂ³i dá»‘i vá» hĂ¬nh dáº¡ng dá»¯ liá»‡u" (#713) nhÆ°ng á»Ÿ dáº¡ng `in (â€¦)`.
        // đŸ”´đŸ”´ **`join Ser_Mst_CustomerType ct on (ct.DealerCode in (â€¦))` â€” ÄIá»€U KIá»†N Ná»I CHá»ˆ Lá»ŒC Má»˜T Báº¢NG**
        //   â‡’ **tĂ­ch Descartes trĂ¡ hĂ¬nh** (há» #698/#659): má»—i phá»¥ tĂ¹ng nhĂ¢n vá»›i **má»i** loáº¡i khĂ¡ch cá»§a Ä‘áº¡i lĂ½.
        //   â ï¸ á» Ä‘Ă¢y **ráº¥t cĂ³ thá»ƒ lĂ  chá»§ Ă½** (sinh ma tráº­n giĂ¡ theo loáº¡i khĂ¡ch) â€” **ghi cá», khĂ´ng káº¿t luáº­n**; nhÆ°ng nĂ³
        //     giáº£i thĂ­ch vĂ¬ sao pháº£i cĂ³ `select **distinct**` á»Ÿ Ä‘áº§u.
        // đŸ”´đŸ”´ **`COALESCE(cpf.Factor, ct.CusFactor, **1**)` â€” BA Táº¦NG Dá»° PHĂ’NG, Táº¦NG CUá»I LĂ€ `1`**, vĂ  giĂ¡ bĂ¡n tĂ­nh
        //   ngay trong SQL: `p.Price * COALESCE(cpf.Factor, ct.CusFactor, 1) Price`.
        //   â‡’ Thiáº¿u **cáº£** há»‡ sá»‘ riĂªng láº«n há»‡ sá»‘ loáº¡i khĂ¡ch â‡’ nhĂ¢n `1` â‡’ **bĂ¡n Ä‘Ăºng giĂ¡ gá»‘c, im láº·ng**.
        //   â‡’ KhĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c *"cá»‘ Ă½ há»‡ sá»‘ 1"* vá»›i *"quĂªn khai há»‡ sá»‘"* â€” port tráº£ cá» `factorFellBackToOne`.
        // đŸ”´ **Háº°NG â‰  GIĂ TRá» (Ä‘Ă£ má»Ÿ)**: `Constants.HTCConst.HTCDealerCode` = **`"HTC"`** (`Const.Main.cs:124`);
        //   `ct.IsActive = **1**` so **sá»‘** (khĂ´ng nhĂ¡y), khĂ¡c cĂ¡c cá» chuá»—i `'1'` á»Ÿ mĂ n khĂ¡c.
        // đŸ”´ **Khá»‘i `--delete Ser_Mst_CusPartFactor where â€¦` Bá» COMMENT** ngay trĂªn, thay báº±ng `select into #tbl` +
        //   `delete â€¦ inner join`, kĂ¨m chĂº thĂ­ch `-- 20210527.ToanNH: KhĂ´ng nĂªn Index â€¦`. Port **dĂ²ng ACTIVE**.
        // âª **Ă‚M TĂNH â€” hai region `SerInsuranceAttachment`/`DeleteInsuranceAttachment` KHĂ”NG thuá»™c hĂ m nĂ y**: chĂºng á»Ÿ
        //   **dĂ²ng 205-206** trong khi vĂ¹ng trĂ­ch dĂ i **206** dĂ²ng â‡’ Ä‘Ă³ lĂ  region **má»Ÿ Ä‘áº§u hĂ m Káº¾ TIáº¾P**. SuĂ½t bĂ¡o
        //   "tá»« vá»±ng láº¡" (há» #703/#709/#731) â€” **so sá»‘ dĂ²ng má»›i cháº·n Ä‘Æ°á»£c**.
        app.MapGet("/api/cuspartfactors", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? partIdList, string? cusTypeId, string? isActiveList) =>
        {
            const string HTCDealerCode = "HTC";        // Constants.HTCConst.HTCDealerCode
            var dealerRaw = (dealerCodeList ?? "").Trim();
            // đŸ”´ Nguá»“n bake tháº³ng vĂ o `in (N'â€¦')` â‡’ danh sĂ¡ch nhiá»u mĂ£ pháº£i Tá»° mang nhĂ¡y.
            var callerSentCommaList = dealerRaw.Contains(',') && !dealerRaw.Contains('\'');
            var dealers = dealerRaw.Length == 0 ? new List<string>()
                : dealerRaw.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();

            var types = await db.CustomerTypes.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1"
                    && c.DealerCode != null && dealers.Contains(c.DealerCode))
                .Select(c => new { c.CusTypeCode, c.CusTypeName, c.CusFactor, c.DealerCode }).ToListAsync();

            var partsQ = db.ServiceParts.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(partIdList)) partsQ = partsQ.Where(p => p.PartID == partIdList!.Trim());
            // NhĂ¡nh 1 cá»§a `union`: phá»¥ tĂ¹ng Cá»¦A HTC; nhĂ¡nh 2: phá»¥ tĂ¹ng cá»§a chĂ­nh Ä‘áº¡i lĂ½.
            var parts = await partsQ.Where(p => p.DealerCode == HTCDealerCode || (p.DealerCode != null && dealers.Contains(p.DealerCode)))
                .Select(p => new { p.PartID, p.PartCode, p.Price, p.DealerCode }).ToListAsync();

            var factors = await db.CusPartFactors.Where(f => f.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var factorFellBackToOne = 0;
            var rows = new List<object>();
            foreach (var p in parts)
                foreach (var ct in types)
                {
                    if (!string.IsNullOrWhiteSpace(cusTypeId) && ct.CusTypeCode != cusTypeId!.Trim()) continue;
                    var own = factors.FirstOrDefault(f => f.PartID == p.PartID && f.CusTypeID == ct.CusTypeCode
                        && f.DealerCode != null && dealers.Contains(f.DealerCode));
                    // COALESCE(cpf.Factor, ct.CusFactor, 1)
                    decimal factor;
                    if (own?.Factor is not null) factor = own.Factor!.Value;
                    else if (ct.CusFactor != 0) factor = ct.CusFactor;
                    else { factor = 1m; factorFellBackToOne++; }
                    rows.Add(new
                    {
                        p.PartID, p.PartCode, CusTypeID = ct.CusTypeCode, ct.CusTypeName,
                        Factor = factor, Price = p.Price * factor, BasePrice = p.Price,
                    });
                }

            return Results.Ok(new
            {
                count = rows.Count, rows, factorFellBackToOne, callerSentCommaList,
                // ===== #734 =====
                inListMustCarryItsOwnQuotes = "in (N zzzzDealerCodeList) â€” DANH SACH PHAI TU MANG DAU NHAY: on (ct.DealerCode in (N zzzzDealerCodeList)) va zzzzDealerCodeList <- strDealerCodeList BAKE thang qua StringUtils.Replace => gui MOT ma (VN029) thi thanh in (N VN029) â€” dung; gui DANH SACH VN029,VN030 thi thanh in (N VN029,VN030) = MOT CHUOI => KHONG KHOP GI, TRA RONG IM LANG. Muon nhieu ma thi client phai tu gui VN029 ,N VN030 â€” HOP DONG API NGAM, va dong thoi la BE MAT TIEM SQL. Cung ho ten-tham-so-noi-doi (#713) nhung o dang in (â€¦). Da do bang callerSentCommaList",
                joinConditionFiltersOnlyOneTable = "join Ser_Mst_CustomerType ct on (ct.DealerCode in (â€¦)) â€” DIEU KIEN NOI CHI LOC MOT BANG => TICH DESCARTES TRA HINH (ho #698/#659): moi phu tung nhan voi MOI loai khach cua dai ly. RAT CO THE LA CHU Y (sinh ma tran gia theo loai khach) â€” GHI CO, KHONG KET LUAN; nhung no giai thich vi sao phai co select distinct o dau",
                coalesceFallsBackToOne = "COALESCE(cpf.Factor, ct.CusFactor, 1) â€” BA TANG DU PHONG, TANG CUOI LA 1, va gia ban tinh ngay trong SQL: p.Price * COALESCE(cpf.Factor, ct.CusFactor, 1) Price => thieu CA hai he so => nhan 1 => BAN DUNG GIA GOC, IM LANG => khong phan biet duoc co-y-he-so-1 voi quen-khai-he-so. Da do bang factorFellBackToOne",
                constantsOpened = "HANG KHAC GIA TRI (da mo): Constants.HTCConst.HTCDealerCode = HTC (Const.Main.cs:124); ct.IsActive = 1 so SO (khong nhay), khac cac co chuoi 1 o man khac",
                negativeStrangeRegionsBelongToNextFunction = "AM TINH: hai region SerInsuranceAttachment/DeleteInsuranceAttachment KHONG thuoc ham nay â€” chung o DONG 205-206 trong khi vung trich dai 206 dong => do la region MO DAU HAM KE TIEP. Suyt bao tu-vung-la (ho #703/#709/#731) â€” SO SO DONG moi chan duoc",
            });
        }).RequireAuthorization();


        // #734 `Ser_Mst_CusPartFactor_Update` (`:6564`) â€” XOĂ theo bá»™ lá»c rá»“i CHĂˆN Láº I.
        app.MapPut("/api/cuspartfactors", async (CusPartFactorUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            // đŸ”´ Guard DUY NHáº¤T cá»§a nguá»“n: DataSet Ä‘áº§u vĂ o pháº£i cĂ³ dĂ²ng. KHĂ”NG kiá»ƒm PartID/DealerCode rá»—ng.
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_CusPartFactor_Update_WithoutService" });

            var partId = (dto.PartID ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            var filterIsEmpty = partId.Length == 0 && dealer.Length == 0;

            var q = db.CusPartFactors.Where(f => f.OrgId == t.OrgId);
            if (partId.Length > 0) q = q.Where(f => f.PartID == partId);
            if (dealer.Length > 0) q = q.Where(f => f.DealerCode == dealer);
            var old = await q.ToListAsync();
            var deleted = old.Count;
            db.CusPartFactors.RemoveRange(old);

            foreach (var r in dto.Rows)
                db.CusPartFactors.Add(new CusPartFactor
                {
                    OrgId = t.OrgId, PartID = r.PartID, CusTypeID = r.CusTypeID,
                    DealerCode = r.DealerCode ?? dealer, Factor = r.Factor,
                });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted, inserted = dto.Rows.Count, filterIsEmpty,
                emptyFilterWouldWipeTheWholeFactorTable = "BO LOC RONG => XOA SACH BANG HE SO â€” VA O DAY KHONG CO GUARD NAO CHAN: select â€¦ into #tblSer_Mst_CusPartFactor_Filter from Ser_Mst_CusPartFactor t where (1=1) zzzzClauseWherePartID zzzzClauseWhereDealerCode; roi delete t from Ser_Mst_CusPartFactor t inner join #tblâ€¦_Filter f. Hai menh de deu do SqlUtils.BuildClauseConditionList sinh, ma helper do TRA CHUOI RONG khi tham so rong => bang loc chua TOAN BO bang => delete XOA SACH. KHAC #731 O CHO QUYET DINH: o #731 CheckExistCam chan ho truoc khi toi cau delete; o day guard duy nhat la #region // Check Input Detail va no CHI kiem ds_CusPartFactor co dong khong, KHONG kiem strPartID hay strDealerCode rong => goi voi PartID='', DealerCode='' nhung DataSet co dong => XOA SACH TOAN BO HE SO GIA CUA MOI DAI LY, MOI PHU TUNG roi chen lai vai dong. KHONG CO GI CHAN",
                dealerDeleteIsCorrectlyGuardedHere = "DUONG TINH â€” AP DUNG DUNG KET LUAN #733: cau xoa o CSDL dai ly duoc boc if (bNeedTransaction_Dealer) { _dbDealer.ExecNonQuery(strSQLDelete); } => khi bIsWSMain (luc _dbDealer CHINH LA _dbMain) thi KHONG xoa lan hai tren cung CSDL. DAY LA CACH VIET DUNG, va la DOI LAP TRUC TIEP voi #732 (_dbDealer mo transaction roi rollback, ghi 0 lan). Dem ghi tung handle: _dbMain.SaveData=1, _dbWH.SaveData=1, _dbDealer.SaveData=1 => MAU NGUOC THU TU cho #726 (sau #728/#730/#731)",
                commentedDeleteReplacedByJoinDelete = "Khoi --delete Ser_Mst_CusPartFactor where â€¦ BI COMMENT ngay tren, thay bang select into #tbl + delete â€¦ inner join, kem chu thich -- 20210527.ToanNH: Khong nen Index â€¦. Port dong ACTIVE",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´đŸ”´ #733 TRáº¢ Ná»¢ â€” Bá»˜ HANDLE CSDL Cá»¦A `TERP.BizCarSv` (giáº£i thĂ­ch Ä‘Æ°á»£c Cáº¢ Má»˜T Há»Œ QUAN SĂT) =====
        // Ná»£ má»Ÿ á»Ÿ **#728** (`_dbWH_Sys` â€” "handle thá»© ba, chÆ°a truy") vĂ  **#732** (`_dbCarSv` â€” "handle thá»© tÆ°").
        // Äá»c `BizCarSv.Common.cs:45-59` (khai bĂ¡o) + `:285-326` (khá»Ÿi táº¡o). **VĂ²ng tráº£ ná»£, KHĂ”NG tĂ­nh mĂ n má»›i.**
        //
        // âœ… **KHĂ”NG CĂ“ CSDL THá»¨ BA HAY THá»¨ TÆ¯. Chá»‰ cĂ³ BA CSDL, má»—i CSDL HAI handle**:
        //     `private TDAL.IEzDAL _dbMain;    _dbMain_Sys;`
        //     `private TDAL.IEzDAL _dbWH;      _dbWH_Sys;`
        //     `private TDAL.IEzDAL _dbDealer;  _dbDealer_Sys;`
        //   vĂ  khá»Ÿi táº¡o: `_dbWH = s_dbCache_WH.Clone();   _dbWH_Sys = s_dbCache_WH.Clone(); **//???? Bá»**`
        //   â‡’ `_dbWH_Sys` lĂ  **clone cá»§a CĂ™NG má»™t cache** vá»›i `_dbWH` â€” **cĂ¹ng chuá»—i káº¿t ná»‘i**
        //     `_strConfig_DBConnStr_CarSv_WH`, chá»‰ lĂ  **hai káº¿t ná»‘i/transaction Ä‘á»™c láº­p tá»›i CĂ™NG má»™t CSDL**.
        //   đŸ“Œ ChĂ­nh tĂ¡c giáº£ ghi `//???? Bá»` vĂ  `//????` (á»Ÿ `_dbDealer_Sys`) â‡’ **thá»«a nháº­n chĂºng nĂªn bá»‹ bá»**.
        //   â‡’ **ÄĂNH CHĂNH #728**: `ReleaseAllSemaphore(_dbWH_Sys, true)` **khĂ´ng** Ä‘á»¥ng tá»›i CSDL nĂ o khĂ¡c â€” nĂ³ giáº£i
        //     phĂ³ng semaphore trĂªn má»™t handle **thá»«a** cá»§a chĂ­nh CSDL kho.
        // âœ… **ÄĂNH CHĂNH #732**: `_dbCarSv` **khĂ´ng Ä‘Æ°á»£c khai bĂ¡o á»Ÿ Ä‘Ă¢u cáº£** trong `TERP.BizCarSv`. NĂ³ chá»‰ xuáº¥t hiá»‡n
        //   trong **ba** file cá»§a thÆ° má»¥c `BizCarSv.CampaignMarketing/` â€” vĂ  **báº±ng chá»©ng dá»©t Ä‘iá»ƒm**: `.csproj` chá»‰
        //   `Include` thÆ° má»¥c `**CampaignMarketing\**` (báº£n LIVE), **khĂ´ng** cĂ³ `BizCarSv.CampaignMarketing\`.
        //   â‡’ **Cáº£ thÆ° má»¥c Ä‘Ă³ KHĂ”NG ÄÆ¯á»¢C BIĂN Dá»CH** â€” Ä‘Ă³ lĂ  lĂ½ do `_dbCarSv` khĂ´ng cáº§n khai bĂ¡o mĂ  váº«n "há»£p lá»‡",
        //     vĂ  lĂ  **báº±ng chá»©ng máº¡nh nháº¥t** cho viá»‡c báº£n khĂ´ng háº­u tá»‘ ngĂ y á»Ÿ #732 lĂ  **mĂ£ cháº¿t tháº­t sá»±**.
        //   đŸ“Œ ÄĂ¢y lĂ  má»™t cĂ¡ch kiá»ƒm "hĂ m nĂ y cĂ²n sá»‘ng khĂ´ng?" **ráº» vĂ  cháº¯c hÆ¡n** Ä‘á»c WS: **grep `.csproj`**.
        //
        // đŸ”´đŸ”´đŸ”´đŸ”´ **`_dbDealer` CHĂNH LĂ€ `_dbMain` KHI `bIsWSMain` â€” GIáº¢I THĂCH ÄÆ¯á»¢C Cáº¢ Má»˜T Há»Œ QUAN SĂT**:
        //     `if (bIsWSMain) { if (s_dbCache_Dealer == null) { s_dbCache_Dealer = **s_dbCache_Main**; } }`
        //     `_dbDealer = (TDAL.IEzDAL)s_dbCache_Dealer.Clone();`
        //   â‡’ Khi cháº¡y á»Ÿ **WS Main**, "CSDL Ä‘áº¡i lĂ½" **lĂ  chĂ­nh CSDL Main**, chá»‰ khĂ¡c handle.
        //   Tá»« Ä‘Ă³ ba Ä‘iá»u tĂ´i Ä‘Ă£ ghi ráº£i rĂ¡c nay cĂ³ **má»™t lá»i giáº£i chung**:
        //   Â· `if (bIsWSMain) bNeedTransaction_Dealer = false;` (#697/#701) â€” **khĂ´ng pháº£i tuá»³ tiá»‡n**: má»Ÿ transaction
        //     thá»© hai trĂªn **cĂ¹ng má»™t CSDL** lĂ  **tá»± khoĂ¡ chĂ­nh mĂ¬nh** (deadlock/blocking), nĂªn pháº£i táº¯t.
        //   Â· `RollbackSafety(_dbDealer)` á»Ÿ **lá»‘i ra THĂ€NH CĂ”NG** (#710/#711/#732) â€” **khĂ´ng** lĂ m máº¥t dá»¯ liá»‡u khi
        //     `bIsWSMain`, vĂ¬ dá»¯ liá»‡u Ä‘Ă£ Ä‘i qua `_dbMain` vĂ  **Ä‘Ă£ commit** á»Ÿ Ä‘Ă³.
        //   Â· CĂ¡c hĂ m "ghi ba CSDL" thá»±c cháº¥t chá»‰ ghi **hai CSDL váº­t lĂ½** khi cháº¡y á»Ÿ Main.
        //   â ï¸ **NHÆ¯NG khi `bIsWSMain = false`** (báº£n cháº¡y táº¡i Ä‘áº¡i lĂ½) thĂ¬ `_dbDealer` **lĂ  CSDL riĂªng tháº­t**,
        //     vĂ  lĂºc Ä‘Ă³ nhá»¯ng chá»— `RollbackSafety(_dbDealer)` á»Ÿ lá»‘i ra thĂ nh cĂ´ng **má»›i** Ä‘Ă¡ng ngá».
        //   â‡’ **Má»©c nghiĂªm trá»ng cá»§a #710/#711/#732 phá»¥ thuá»™c `bIsWSMain` â€” chÆ°a xĂ¡c minh cáº¥u hĂ¬nh tháº­t â‡’ giá»¯ nguyĂªn
        //     má»©c "ghi cá»", KHĂ”NG háº¡ xuá»‘ng "vĂ´ háº¡i".**
        // đŸ“Œ Ba ná»£ liĂªn quan **Ä‘Ă£ Ä‘Ă³ng**: `_dbWH_Sys` (#728) Â· `_dbCarSv` (#732) Â· vĂ  má»™t pháº§n ná»£ "ghi nhiá»u CSDL"
        //   (13 ca) â€” nay Ä‘Ă£ biáº¿t **cĂ¡ch Ä‘á»c Ä‘Ăºng** thay vĂ¬ Ä‘áº¿m mĂ¹.
        // ===== đŸ”´ #758 Cá»¤M TIá»†N ĂCH `Cm_GetCarSvWSUrl*` + XĂC MINH Bá»N HĂ€M CHáº¾T =====
        // `Cm_GetCarSvWSUrl` (`BizCarSv.Tab.cs:15295-15307` md5 `9bcfc7b9`, **11 dĂ²ng**) Â·
        // `Cm_GetCarSvWSUrl_Desktop` (`:15308-15323` md5 `9954b879`, 14 dĂ²ng). DIFF trá»n hĂ m = **Ä‘Ăºng hai cá»¥m**:
        // tĂªn hĂ m vĂ  tĂªn háº±ng config (`_strConfig_DMS_CarSv_WSUrl` vs `â€¦_WSUrl_**Desktop**`). ThĂ¢n cĂ²n láº¡i y há»‡t.
        // Cáº£ hai chá»‰ `SetRemark(ref mdsFinal, <config>)` â€” **khĂ´ng CSDL, khĂ´ng transaction, khĂ´ng log, khĂ´ng guard**.
        //
        // âªâª **KIá»‚M TRA Ă‚M TĂNH â€” "endpoint tráº§n tráº£ URL ná»™i bá»™" KHĂ”NG pháº£i lá»— há»•ng**
        //   HĂ m biz nháº­n **duy nháº¥t** `string strTid` â€” khĂ´ng `strGwUserCode`/`strGwPassword`, khĂ´ng `ProcessBizReq`,
        //   khĂ´ng `myUtils_ValidateId`. Äá»c riĂªng nĂ³ thĂ¬ giá»‘ng má»™t cá»•ng cĂ´ng khai phĂ¡t tĂ¡n URL háº¡ táº§ng.
        //   NhÆ°ng Ä‘á»c táº§ng WS (`HTCWSCarSvTab/WSCarSvTab.asmx.cs:404`) thĂ¬ **trÆ°á»›c** lá»i gá»i cĂ³:
        //     `TBiz.CConfig.s_cmManager.**CheckGatewayAuthentication_OS**(ref alParamsCoupleError, strGwUserCode, strGwPassword);`
        //   â‡’ **cĂ³ gĂ¡c cá»•ng**, chá»‰ lĂ  gĂ¡c á»Ÿ táº§ng trĂªn. ÄĂ¢y lĂ  láº§n thá»© tÆ° trong lÆ°á»£t nĂ y má»™t "phĂ¡t hiá»‡n" tan khi Ä‘á»c
        //     thĂªm má»™t táº§ng â€” nháº¯c láº¡i luáº­t: **Ä‘á»c thĂ¢n WS trÆ°á»›c khi káº¿t luáº­n vá» hĂ m biz**.
        //   đŸ”´ KhĂ¡c biá»‡t cĂ²n láº¡i **cĂ³ tháº­t nhÆ°ng nháº¹**: WS nĂ y chá»‰ kiá»ƒm **gateway**, **khĂ´ng** gá»i `myUtils_ValidateId(strTid)`
        //     nhÆ° Ä‘áº¡i Ä‘a sá»‘ hĂ m khĂ¡c â‡’ khĂ´ng cĂ³ báº£n ghi `Sys_ValidateId` â‡’ **khĂ´ng chá»‘ng gá»i láº·p (replay)**. Vá»›i má»™t hĂ m
        //     chá»‰ Ä‘á»c config thĂ¬ cháº¥p nháº­n Ä‘Æ°á»£c, nhÆ°ng nĂ³ lĂ½ giáº£i vĂ¬ sao hĂ m nĂ y **khĂ´ng** cĂ³ `ProcessBizReq`: cáº£ cá»¥m
        //     Ä‘Æ°á»£c cá»‘ tĂ¬nh Ä‘á»ƒ "nháº¹", khĂ´ng pháº£i bá» sĂ³t.
        // đŸ”´ **GIĂ TRá» CONFIG TRONG REPO ÄANG TRá» MĂ”I TRÆ¯á»œNG TEST**: `HTCWSCarSv/Web.config:111` vĂ 
        //   `HTCWSCarSvTab/Web.config:76` Ä‘á»u lĂ 
        //   `https://devsyscm.inos.vn:12189/idocNet.**Test**.HTC.Service.Tab.WS/WSCarSvTab.asmx`.
        //   HĂ m nĂ y lĂ  thá»© **mĂ¡y tĂ­nh báº£ng há»i Ä‘á»ƒ biáº¿t gá»i WS á»Ÿ Ä‘Ă¢u** â‡’ deploy nháº§m Web.config lĂ  **toĂ n bá»™ tablet
        //   trá» vá» há»‡ TEST** mĂ  khĂ´ng bĂ¡o lá»—i gĂ¬. CĂ¹ng há» vá»›i URL test bá»‹ comment á»Ÿ #746, nhÆ°ng á»Ÿ Ä‘Ă¢y nĂ³ **Ä‘ang cháº¡y**.
        //
        // âªâªâª **XĂC MINH CODE CHáº¾T â€” Bá»N HĂ€M, VĂ€ Má»˜T BáºªY GREP SUĂT LĂ€M SAI Káº¾T QUáº¢**
        //   Äáº¿m sá»‘ láº§n tĂªn hĂ m xuáº¥t hiá»‡n **trĂªn toĂ n solution** (`grep -rho "<Ten>(" --include=*.cs .`):
        //     `CheckFileExist` = **1** Â· `MoveFileNew_New20190529` = **1** Â· `SequenceGetForService` = **1**
        //     â‡’ Ä‘Ăºng má»™t láº§n = **chĂ­nh dĂ²ng khai bĂ¡o** â‡’ **khĂ´ng ai gá»i â‡’ CODE CHáº¾T** (váº«n biĂªn dá»‹ch vĂ o DLL).
        //     Ba hĂ m nĂ y cÅ©ng **khĂ´ng** cĂ³ máº·t trong báº¥t ká»³ `_biz.<Ten>(` nĂ o cá»§a WS.
        //     đŸ”´ `SequenceGetForService` cháº¿t lĂ  Ä‘Ă¡ng chĂº Ă½: cáº¥p sá»‘ cho dá»‹ch vá»¥ lĂ  chá»©c nÄƒng cá»‘t lĂµi â‡’ nĂ³ Ä‘Ă£ bá»‹ thay
        //       báº±ng Ä‘Æ°á»ng khĂ¡c (`myCommon_GetNewId` á»Ÿ #752) mĂ  **khĂ´ng ai xoĂ¡ báº£n cÅ©**.
        //     đŸ”´ `MoveFileNew_New20190529` mang **háº­u tá»‘ ngĂ y** (#413) vĂ  cháº¿t â‡’ ná»£ Ä‘Ă³ng bÄƒng cá»§a má»™t ná»£ Ä‘Ă³ng bÄƒng.
        //   â ï¸ **`DeleteFolderCurrent` = 2 hit â€” VĂ€ ÄĂ‚Y LĂ€ BáºªY**: thoáº¡t nhĂ¬n lĂ  "khai bĂ¡o + má»™t lá»i gá»i â‡’ cĂ²n sá»‘ng".
        //     Má»Ÿ ra thĂ¬ hit thá»© hai lĂ  `./TERP.BizCarSv/**Web References/WSDMSSale/Reference.cs**:25061` â€”
        //     **hĂ m proxy CĂ™NG TĂN cá»§a má»™t há»‡ khĂ¡c** (DMS Sale), khĂ´ng pháº£i lá»i gá»i hĂ m nĂ y.
        //     â‡’ `DeleteFolderCurrent` trong CarSv **cÅ©ng cháº¿t**. ÄĂºng cáº£nh bĂ¡o "grep trĂºng lá»i gá»i chá»© khĂ´ng pháº£i khai bĂ¡o",
        //     nhÆ°ng theo chiá»u ngÆ°á»£c: á»Ÿ Ä‘Ă¢y grep trĂºng **má»™t khai bĂ¡o khĂ¡c** vĂ  suĂ½t cá»©u nháº§m má»™t hĂ m cháº¿t.
        //   đŸ“Œ Luáº­t rĂºt ra: Ä‘áº¿m hit xong pháº£i **má»Ÿ tá»«ng hit ra xem nĂ³ lĂ  khai bĂ¡o, lá»i gá»i, hay proxy cá»§a há»‡ khĂ¡c** â€”
        //     Ä‘áº·c biá»‡t cáº£nh giĂ¡c má»i Ä‘Æ°á»ng dáº«n chá»©a `Web References/`, vĂ¬ Ä‘Ă³ lĂ  mĂ£ sinh tá»± Ä‘á»™ng cho WS **bĂªn ngoĂ i**.
        // đŸ“Œ Mini: `GET /api/_meta/carsv-ws-url` tráº£ Ä‘Ăºng hĂ¬nh dáº¡ng cá»§a cáº·p hĂ m (má»™t giĂ¡ trá»‹ cáº¥u hĂ¬nh + biáº¿n thá»ƒ Desktop).
        app.MapGet("/api/_meta/carsv-ws-url", (string? target) =>
        {
            var isDesktop = string.Equals(target, "desktop", StringComparison.OrdinalIgnoreCase);
            return Results.Ok(new
            {
                target = isDesktop ? "desktop" : "tab",
                configKey = isDesktop ? "_strConfig_DMS_CarSv_WSUrl_Desktop" : "_strConfig_DMS_CarSv_WSUrl",
                value = (string?)null,
                notConfiguredInMini = "Mini khong co WS CarSv de tro toi; endpoint giu dung hinh dang hop dong cua cap ham nguon",
                sourceRepoConfigPointsToTestEnv = "Web.config trong repo: https://devsyscm.inos.vn:12189/idocNet.Test.HTC.Service.Tab.WS/WSCarSvTab.asmx => deploy nham config la toan bo tablet tro ve he TEST",
                sourceHasNoTidValidation = "ham biz chi nhan strTid; tang WS co CheckGatewayAuthentication_OS nhung KHONG goi myUtils_ValidateId => khong chong goi lap",
                deadFunctionsVerified = "CheckFileExist / MoveFileNew_New20190529 / SequenceGetForService moi cai chi 1 hit toan solution (= dong khai bao) => CHET; DeleteFolderCurrent 2 hit nhung hit thu hai la proxy cung ten trong Web References/WSDMSSale/Reference.cs => CUNG CHET",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/db-handles", (ITenantContext t) => Results.Ok(new
        {
            note = "#733 â€” tai lieu hoa bo handle CSDL cua TERP.BizCarSv (khong truy van gi; endpoint tra hang so).",
            physicalDatabases = new[] { "Main", "WH", "Dealer" },
            handlesPerDatabase = new[] { "_dbMain / _dbMain_Sys", "_dbWH / _dbWH_Sys", "_dbDealer / _dbDealer_Sys" },
            thereIsNoThirdOrFourthDatabase = "KHONG CO CSDL THU BA HAY THU TU. Chi co BA CSDL, moi CSDL HAI handle: _dbMain/_dbMain_Sys, _dbWH/_dbWH_Sys, _dbDealer/_dbDealer_Sys. Khoi tao: _dbWH = s_dbCache_WH.Clone(); _dbWH_Sys = s_dbCache_WH.Clone(); //???? Bo => _dbWH_Sys la CLONE CUA CUNG MOT CACHE voi _dbWH â€” CUNG CHUOI KET NOI _strConfig_DBConnStr_CarSv_WH, chi la HAI KET NOI/TRANSACTION DOC LAP toi CUNG MOT CSDL. Chinh tac gia ghi //???? Bo va //???? (o _dbDealer_Sys) => THUA NHAN chung nen bi bo",
            retracted728ThirdHandle = "DINH CHINH #728: ReleaseAllSemaphore(_dbWH_Sys, true) KHONG dung toi CSDL nao khac â€” no giai phong semaphore tren mot handle THUA cua chinh CSDL kho. Ghi chu no-moi o #728 la SAI, nay dong",
            retracted732FourthHandle = "DINH CHINH #732: _dbCarSv KHONG duoc khai bao o dau ca trong TERP.BizCarSv. No chi xuat hien trong BA file cua thu muc BizCarSv.CampaignMarketing/ â€” va BANG CHUNG DUT DIEM: .csproj chi Include thu muc CampaignMarketing (ban LIVE), KHONG co BizCarSv.CampaignMarketing => CA THU MUC DO KHONG DUOC BIEN DICH. Do la ly do _dbCarSv khong can khai bao ma van hop le, va la BANG CHUNG MANH NHAT cho viec ban khong hau to ngay o #732 la MA CHET THAT SU",
            grepCsprojIsTheCheapestLivenessTest = "Grep .csproj la cach kiem ham-nay-con-song-khong RE VA CHAC HON doc WS: neu file khong duoc Include thi moi ham trong do deu chet, khong can truy tung loi goi",
            dbDealerIsLiterallyDbMainWhenWsIsMain = "_dbDealer CHINH LA _dbMain KHI bIsWSMain â€” GIAI THICH DUOC CA MOT HO QUAN SAT: if (bIsWSMain) { if (s_dbCache_Dealer == null) { s_dbCache_Dealer = s_dbCache_Main; } } roi _dbDealer = s_dbCache_Dealer.Clone(). Tu do: (1) if (bIsWSMain) bNeedTransaction_Dealer = false (#697/#701) KHONG PHAI TUY TIEN â€” mo transaction thu hai tren CUNG MOT CSDL la TU KHOA CHINH MINH nen phai tat; (2) RollbackSafety(_dbDealer) o LOI RA THANH CONG (#710/#711/#732) KHONG lam mat du lieu khi bIsWSMain vi du lieu da di qua _dbMain va DA COMMIT o do; (3) cac ham ghi-ba-CSDL thuc chat chi ghi HAI CSDL VAT LY khi chay o Main",
            severityStillDependsOnConfig = "NHUNG khi bIsWSMain = false (ban chay tai dai ly) thi _dbDealer LA CSDL RIENG THAT, va luc do nhung cho RollbackSafety(_dbDealer) o loi ra thanh cong MOI dang ngo => MUC NGHIEM TRONG cua #710/#711/#732 PHU THUOC bIsWSMain. CHUA XAC MINH cau hinh that => GIU NGUYEN muc ghi-co, KHONG ha xuong vo-hai",
        })).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #732 Táº O CHIáº¾N Dá»CH MARKETING `Ser_CampaignMarketing_Create_20220926` =====
        // **LIVE** `CampaignMarketing/BizCarSv.CampaignMarketing.cs:3697-4582` (md5 `116046c1`) â€” WS `:1945` gá»i
        // **Ä‘Ăºng báº£n cĂ³ háº­u tá»‘ ngĂ y** â‡’ báº£n khĂ´ng háº­u tá»‘ (`BizCarSv.CampaignMarketing/â€¦:607-1284`, md5 `3dca9b20`)
        // lĂ  **báº£n CHáº¾T** (#413). â†’ `POST /api/campaignmarketings/create-full`.
        //
        // â ï¸ **BáºªY Má»I â€” HAI FILE TRĂ™NG TĂN á» HAI THÆ¯ Má»¤C KHĂC NHAU**:
        //     báº£n CHáº¾T: `./**BizCarSv.CampaignMarketing**/BizCarSv.CampaignMarketing.cs`
        //     báº£n LIVE: `./**CampaignMarketing**/BizCarSv.CampaignMarketing.cs`
        //   CĂ¹ng **tĂªn file**, khĂ¡c **thÆ° má»¥c** â‡’ `grep -rl â€¦ | head -1` cĂ³ thá»ƒ láº¥y **nháº§m file**, vĂ  md5 sáº½ lĂ  cá»§a
        //   artefact sai mĂ  **khĂ´ng** cĂ³ dáº¥u hiá»‡u nĂ o (khĂ¡c `d41d8cd9` vá»‘n lá»™ ngay). Pháº£i in **Ä‘Æ°á»ng dáº«n Ä‘áº§y Ä‘á»§** cáº¡nh md5.
        //
        // đŸ”´đŸ”´đŸ”´ **`EffDateStart`/`EffDateEnd` Gá»ŒI `StandardizeDate` MĂ€ KHĂ”NG GUARD Rá»–NG â€” `WarrantyDate*` THĂŒ CĂ“**:
        //     dĂ²ng 88-89: `strEffDateStart = TUtils.CUtils.StandardizeDate(strEffDateStart);`  â† **gá»i tháº³ng**
        //     dĂ²ng 144-146: `if (!StringUtils.IsEmpty(strWarrantyDateStart)) { strWarrantyDateStart = â€¦Standardizeâ€¦ }`
        //   Má»Ÿ `StandardizeDate` (`TERP.Utils/Utils.cs`): `DateTime dtime = Convert.ToDateTime(strDate);`
        //   â‡’ **chuá»—i rá»—ng â‡’ `FormatException`**. Váº­y client **khĂ´ng gá»­i ngĂ y hiá»‡u lá»±c** â‡’ **ngoáº¡i lá»‡ há»‡ thá»‘ng**,
        //     khĂ´ng pháº£i lá»—i nghiá»‡p vá»¥; cĂ²n **khĂ´ng gá»­i ngĂ y báº£o hĂ nh** thĂ¬ **an toĂ n**.
        //   â‡’ **Báº¥t Ä‘á»‘i xá»©ng NGAY TRONG CĂ™NG Má»˜T HĂ€M, vĂ  bĂªn thiáº¿u guard láº¡i lĂ  bĂªn Báº®T BUá»˜C.**
        //   đŸ“Œ VĂ  `TERP.Utils` **Ä‘Ă£ cĂ³ sáºµn** `StandardizeDateOrDBNull` â€” Ä‘Ăºng hĂ m cho ngĂ y tuá»³ chá»n â€” **khĂ´ng Ä‘Æ°á»£c dĂ¹ng**.
        // đŸ”´đŸ”´ **`StandardizeDate` NĂ‰M `Exception` TRáº¦N, KHĂ”NG PHáº¢I `CMyException`**:
        //     `if (dtime < "1900-01-01" || dtime > "2100-01-01") throw new **Exception**("DateTime out of MyBizRange");`
        //   â‡’ Táº§ng trĂªn báº¯t báº±ng `catch (Exception)` rá»“i `CProcessException.Process(â€¦, **strErrorCodeDefault**)`
        //     â‡’ tráº£ vá» **mĂ£ lá»—i máº·c Ä‘á»‹nh cá»§a hĂ m**, **khĂ´ng** nĂ³i gĂ¬ vá» viá»‡c ngĂ y náº±m ngoĂ i pháº¡m vi.
        //   â‡’ NgÆ°á»i dĂ¹ng nháº­p nháº§m nÄƒm `1899` sáº½ tháº¥y *"lá»—i táº¡o chiáº¿n dá»‹ch"*, khĂ´ng tháº¥y *"ngĂ y khĂ´ng há»£p lá»‡"*.
        // đŸ”´đŸ”´đŸ”´ **`_dbDealer`: Má» TRANSACTION, GHI 0 Láº¦N, ROLLBACK á» Lá»I RA THĂ€NH CĂ”NG** â€” Ä‘áº¿m chĂ­nh xĂ¡c theo luáº­t
        //   `C0-ducentesimustricesimusquartus`: `_dbMain.SaveData` = **6** Â· `_dbWH.SaveData` = **6** Â·
        //   `_dbDealer.SaveData` = **0**; lá»‘i ra thĂ nh cĂ´ng lĂ  `CommitSafety(_dbMain)` + `CommitSafety(_dbWH)` +
        //   `**RollbackSafety(_dbDealer)**`. ÄĂºng há» #710/#711 â€” transaction má»Ÿ rá»“i bá».
        //   âª NhÆ°ng **Main vĂ  WH thĂ¬ cĂ¢n nhau tuyá»‡t Ä‘á»‘i (6/6)** â‡’ **khĂ´ng** dĂ­nh bá»‡nh bá» quĂªn WH cá»§a #726.
        // â ï¸ **ÄĂNH CHĂNH Dá»° ÄOĂN Cá»¦A CHĂNH TĂ”I (láº§n thá»© hai luáº­t #719 cá»©u)**: dĂ²ng 123-128 cĂ³
        //   `//strEffDateStart = TUtils.CUtils.StandardizeDate(strEffDateStart);` **bá»‹ comment**, tĂ´i suĂ½t káº¿t luáº­n
        //   *"chuáº©n hoĂ¡ ngĂ y hiá»‡u lá»±c Ä‘Ă£ bá»‹ táº¯t â€” thoĂ¡i lui so vá»›i báº£n cháº¿t"*. Grep toĂ n hĂ m thĂ¬ báº£n **Ä‘ang cháº¡y** náº±m á»Ÿ
        //   **dĂ²ng 88-89**, trÆ°á»›c khá»‘i comment. â‡’ Khá»‘i comment lĂ  **báº£n trĂ¹ng cÅ©**. **Cáº£ Bá»N** ngĂ y Ä‘á»u Ä‘Æ°á»£c chuáº©n hoĂ¡.
        // đŸ”´ **NÄ‚M Báº¢NG CON, Má»–I Báº¢NG Má»˜T Cáº¶P `Refine and Check` + `Check`**: `â€¦VIN` Â· `â€¦PlateNo` Â· `â€¦Dealer` Â·
        //   `â€¦FullVIN` Â· `â€¦Part`; tá»•ng **16** `CMyException.Raise`. Báº£n LIVE nháº­n thĂªm `ds_Ser_CampaignMarketingPart`
        //   mĂ  báº£n cháº¿t **khĂ´ng cĂ³** â‡’ thay Ä‘á»•i nghiá»‡p vá»¥ tháº­t giá»¯a hai báº£n, khĂ´ng chá»‰ Ä‘á»•i handle CSDL.
        // đŸ“Œ Báº£n CHáº¾T dĂ¹ng handle `_dbCarSv` â€” **handle thá»© TÆ¯** (sau `_dbMain`/`_dbWH`/`_dbDealer`, vĂ  `_dbWH_Sys`
        //   tháº¥y á»Ÿ #728). Báº£n LIVE Ä‘Ă£ chuyá»ƒn sang bá»™ ba chuáº©n. Ghi nháº­n, **chÆ°a** truy `_dbCarSv` trá» vĂ o Ä‘Ă¢u.
        app.MapPost("/api/campaignmarketings/create-full", async (CampaignMarketingCreateDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // Nguá»“n: StandardizeDate(x) = Convert.ToDateTime(x) + kiá»ƒm pháº¡m vi 1900-01-01 .. 2100-01-01.
            static (DateTime? val, string? err) StandardizeDate(string? v, bool guardEmpty)
            {
                if (string.IsNullOrWhiteSpace(v))
                    // đŸ”´ Nguá»“n: EffDate* KHĂ”NG guard â‡’ Convert.ToDateTime("") nĂ©m FormatException.
                    return guardEmpty ? (null, null) : (null, "FORMAT_EXCEPTION_ON_EMPTY");
                if (!DateTime.TryParse(v, out var d)) return (null, "FORMAT_EXCEPTION");
                if (d < new DateTime(1900, 1, 1) || d > new DateTime(2100, 1, 1))
                    return (null, "DateTime out of MyBizRange");   // nguá»“n nĂ©m Exception TRáº¦N
                return (d.Date, null);
            }

            var (effStart, e1) = StandardizeDate(dto.EffDateStart, guardEmpty: false);   // nhÆ° nguá»“n: KHĂ”NG guard
            var (effEnd, e2) = StandardizeDate(dto.EffDateEnd, guardEmpty: false);       // nhÆ° nguá»“n: KHĂ”NG guard
            var (warStart, e3) = StandardizeDate(dto.WarrantyDateStart, guardEmpty: true);  // nhÆ° nguá»“n: CĂ“ guard
            var (warEnd, e4) = StandardizeDate(dto.WarrantyDateEnd, guardEmpty: true);      // nhÆ° nguá»“n: CĂ“ guard
            var dateErr = e1 ?? e2 ?? e3 ?? e4;
            if (dateErr is not null)
                return Results.BadRequest(new
                {
                    error = dateErr,
                    effDatesLackTheIsEmptyGuardThatWarrantyDatesHave = e1 == "FORMAT_EXCEPTION_ON_EMPTY" || e2 == "FORMAT_EXCEPTION_ON_EMPTY",
                    sourceWouldThrowRawException = dateErr == "DateTime out of MyBizRange",
                });

            var camNo = (dto.CamMarketingNo ?? "").Trim();
            if (camNo.Length == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_CampaignMarketing_Create_InvalidCamMarketingNo" });

            // Ser_CampaignMarketing_CheckDB(â€¦, Flag.No, â€¦) = KHĂ”NG Ä‘Æ°á»£c tá»“n táº¡i.
            if (await db.CampaignMarketings.AnyAsync(x => x.OrgId == t.OrgId && x.CamMarketingNo == camNo))
                return Results.BadRequest(new { error = "ErrCarSv.Ser_CampaignMarketing_Found", camNo });

            var row = new CampaignMarketing
            {
                OrgId = t.OrgId, CamMarketingNo = camNo, CamMarketingName = dto.CamName ?? "", CamMarketingDesc = dto.CamDesc,
                EffDateStart = effStart!.Value, EffDateEnd = effEnd!.Value,
                WarrantyDateStart = warStart, WarrantyDateEnd = warEnd,
                ConditionVIN = dto.ConditionVin, ConditionPlateNo = dto.ConditionPlateNo,
                ConditionDealer = dto.ConditionDealer,
                CamMarketingStatus = dto.CamMarketingStatus ?? "",
                // #1165: cung nguon Ser_CampaignMarketing_Create_20220926 da xac nhan o #1117 (khuon 2-cot,
                // KHONG co CreatedDate/CreatedBy) â€” endpoint /create-full la duong ghi THU HAI toi cung bang,
                // chua tung wire LogLUDateTime/LogLUBy.
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.CampaignMarketings.Add(row);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.CamMarketingNo, row.EffDateStart, row.EffDateEnd, row.WarrantyDateStart, row.WarrantyDateEnd,
                // ===== #732 =====
                twoFilesSameNameDifferentFolders = "BAY MOI â€” HAI FILE TRUNG TEN O HAI THU MUC KHAC NHAU: ban CHET o ./BizCarSv.CampaignMarketing/BizCarSv.CampaignMarketing.cs, ban LIVE o ./CampaignMarketing/BizCarSv.CampaignMarketing.cs. Cung TEN FILE, khac THU MUC => grep -rl â€¦ | head -1 co the lay NHAM FILE, va md5 se la cua artefact sai ma KHONG co dau hieu nao (khac d41d8cd9 von lo ngay). Phai in DUONG DAN DAY DU canh md5",
                effDatesLackTheIsEmptyGuardThatWarrantyDatesHave = "EffDateStart/EffDateEnd GOI StandardizeDate MA KHONG GUARD RONG â€” WarrantyDate* THI CO: dong 88-89 goi thang strEffDateStart = StandardizeDate(strEffDateStart); dong 144-146 co if (!StringUtils.IsEmpty(strWarrantyDateStart)) boc ngoai. Mo StandardizeDate (TERP.Utils/Utils.cs): DateTime dtime = Convert.ToDateTime(strDate) => CHUOI RONG => FormatException. Vay client KHONG GUI ngay hieu luc => NGOAI LE HE THONG, khong phai loi nghiep vu; con khong gui ngay bao hanh thi AN TOAN. BAT DOI XUNG NGAY TRONG CUNG MOT HAM, va ben thieu guard lai la ben BAT BUOC. Va TERP.Utils DA CO SAN StandardizeDateOrDBNull â€” dung ham cho ngay tuy chon â€” KHONG DUOC DUNG",
                standardizeDateThrowsRawException = "StandardizeDate NEM Exception TRAN, KHONG PHAI CMyException: if (dtime < 1900-01-01 || dtime > 2100-01-01) throw new Exception(DateTime out of MyBizRange) => tang tren bat bang catch (Exception) roi CProcessException.Process(â€¦, strErrorCodeDefault) => tra ve MA LOI MAC DINH CUA HAM, KHONG noi gi ve viec ngay nam ngoai pham vi => nguoi dung nhap nham nam 1899 se thay loi-tao-chien-dich, khong thay ngay-khong-hop-le",
                dealerHandleOpenedNeverWrittenRolledBack = "_dbDealer: MO TRANSACTION, GHI 0 LAN, ROLLBACK O LOI RA THANH CONG â€” dem chinh xac: _dbMain.SaveData = 6, _dbWH.SaveData = 6, _dbDealer.SaveData = 0; loi ra thanh cong la CommitSafety(_dbMain) + CommitSafety(_dbWH) + RollbackSafety(_dbDealer). Dung ho #710/#711. NHUNG Main va WH CAN NHAU TUYET DOI (6/6) => KHONG dinh benh bo quen WH cua #726",
                retractedCommentedBlockWasNotADisabledFeature = "DINH CHINH DU DOAN CUA CHINH TOI (lan thu hai luat #719 cuu): dong 123-128 co //strEffDateStart = StandardizeDate(strEffDateStart) BI COMMENT, toi suyt ket luan chuan-hoa-ngay-hieu-luc-da-bi-tat, thoai lui so voi ban chet. Grep toan ham thi ban DANG CHAY nam o DONG 88-89, TRUOC khoi comment => khoi comment la BAN TRUNG CU. CA BON ngay deu duoc chuan hoa",
                fiveChildTablesSixteenGuards = "NAM BANG CON, MOI BANG MOT CAP Refine-and-Check + Check: â€¦VIN, â€¦PlateNo, â€¦Dealer, â€¦FullVIN, â€¦Part; tong 16 CMyException.Raise. Ban LIVE nhan THEM ds_Ser_CampaignMarketingPart ma ban chet KHONG CO => thay doi nghiep vu that giua hai ban, khong chi doi handle CSDL",
                deadVersionUsedAFourthDbHandle = "Ban CHET dung handle _dbCarSv â€” handle THU TU (sau _dbMain/_dbWH/_dbDealer, va _dbWH_Sys thay o #728). Ban LIVE da chuyen sang bo ba chuan. Ghi nhan, CHUA truy _dbCarSv tro vao dau",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´đŸ”´ #731 LIĂN Há»† CHIáº¾N Dá»CH `Ser_CamContactCreate` + `Ser_CamContactUpdate` =====
        // `BizCarSv.Service.cs` â€” `Create` :9917-10173 md5 `972250b6` Â· `Update` :10175-10458 md5 `209ac296`.
        // WS LIVE `WSCarSv.asmx.cs:25600` / `:25630`. â†’ `POST /api/campaigns/{camId}/contacts`,
        // `PUT /api/campaigns/{camId}/contacts`. Äá»‘i chiáº¿u cáº·p theo luáº­t #404 â€” lá»‡ch á»Ÿ **nÄƒm** Ä‘iá»ƒm.
        //
        // đŸ”´đŸ”´đŸ”´ **#404 NGÆ¯á»¢C Äá»œI â€” `Create` KHĂ”NG kiá»ƒm chiáº¿n dá»‹ch tá»“n táº¡i, `Update` thĂ¬ CĂ“**:
        //   `Update` má»Ÿ báº±ng `#region //Check` gá»i `this.CheckExistCam(_dbMain, â€¦, strCamID, out dtCam)`;
        //   `Create` **khĂ´ng cĂ³** khá»‘i Ä‘Ă³ (Ä‘Ă£ diff trá»n hĂ m, khĂ´ng pháº£i suy Ä‘oĂ¡n).
        //   â‡’ **Táº¡o liĂªn há»‡ cho má»™t `CamID` KHĂ”NG Tá»’N Táº I thĂ¬ lá»t** â€” sinh dá»¯ liá»‡u má»“ cĂ´i; cĂ²n sá»­a thĂ¬ bá»‹ cháº·n.
        //   đŸ“Œ ThÆ°á»ng guard "pháº£i tá»“n táº¡i" náº±m á»Ÿ Update lĂ  Ä‘Ăºng; nhÆ°ng á»Ÿ Ä‘Ă¢y `CamID` lĂ  **chiáº¿n dá»‹ch CHA**, nĂªn
        //     `Create` má»›i lĂ  chá»— cáº§n nĂ³ nháº¥t. Guard cĂ³ máº·t á»Ÿ **Ä‘Ăºng má»™t ná»­a** sá»‘ Ä‘Æ°á»ng ghi.
        // đŸ”´đŸ”´đŸ”´đŸ”´ **`Update` = XOĂ Sáº CH Rá»’I CHĂˆN Láº I, VĂ€ CĂ‚U XOĂ KHĂ”NG THAM Sá» HOĂ**:
        //     `delete Ser_CamContact where (1=1) zzzzClauseWhereCamIDList`
        //     `zzzzClauseWhereCamIDList = SqlUtils.BuildClauseConditionList("and", "CamID", strCamID, "|");`
        //     `_dbMain.ExecNonQuery(strSQLDelete);   _dbWH.ExecNonQuery(strSQLDelete);`
        //   Â· **XoĂ¡ toĂ n bá»™ liĂªn há»‡ cá»§a chiáº¿n dá»‹ch** rá»“i insert láº¡i theo `DataSet` client gá»­i â‡’ client gá»­i **thiáº¿u**
        //     dĂ²ng nĂ o lĂ  **máº¥t vÄ©nh viá»…n** dĂ²ng Ä‘Ă³, khĂ´ng cĂ³ báº£n ghi lá»‹ch sá»­.
        //   Â· `ExecNonQuery` gá»i **khĂ´ng kĂ¨m tham sá»‘ nĂ o** â‡’ giĂ¡ trá»‹ **bake tháº³ng** vĂ o cĂ¢u SQL.
        //   â ï¸ **ÄĂNH CHĂNH Dá»° ÄOĂN Cá»¦A CHĂNH TĂ”I**: thoáº¡t nhĂ¬n Ä‘Ă¢y lĂ  **tiĂªm SQL toĂ n pháº§n trĂªn má»™t cĂ¢u DELETE**.
        //     Má»Ÿ `BuildClauseConditionList` (`CommonUtils/DataUtils.cs:1015`) thĂ¬ nĂ³ **CĂ“** gá»i
        //     `SqlUtils.ProtectInjection(strParamList)` â‡’ **cĂ³ phĂ²ng vá»‡**, chá»‰ lĂ  khuĂ´n **lá»c chuá»—i** (yáº¿u hÆ¡n
        //     `SqlParameter`), **khĂ´ng** pháº£i há»Ÿ toang. Ghi Ä‘Ăºng má»©c Ä‘Ă³ â€” suĂ½t over-claim.
        // đŸ”´đŸ”´đŸ”´ **Náº¾U Má»†NH Äá»€ Rá»–NG â‡’ `delete â€¦ where (1=1)` â‡’ XOĂ TRáº®NG Cáº¢ Báº¢NG**: `BuildClauseConditionList` tráº£
        //   **chuá»—i rá»—ng** khi `strParamList` null hoáº·c rá»—ng (`if (strParamList.Length < 1) return "";`).
        //   âª á» Ä‘Ă¢y **tĂ¬nh cá» an toĂ n** vĂ¬ `CheckExistCam` cháº¡y **trÆ°á»›c** vĂ  nĂ©m `Ser_CamNo_NotFound` khi khĂ´ng tĂ¬m
        //     tháº¥y â€” vá»›i `CamID` rá»—ng thĂ¬ `GetTableContents(â€¦, "CamID", "=", "")` cÅ©ng khĂ´ng tháº¥y â‡’ cháº·n Ä‘Æ°á»£c.
        //   đŸ”´ NhÆ°ng an toĂ n áº¥y **hoĂ n toĂ n phá»¥ thuá»™c guard Ä‘á»©ng trÆ°á»›c**: bá» `CheckExistCam` Ä‘i lĂ  cĂ¢u `delete` thĂ nh
        //     **"xoĂ¡ sáº¡ch báº£ng"**. VĂ  `Create` â€” hĂ m **khĂ´ng cĂ³** guard Ä‘Ă³ â€” may lĂ  **khĂ´ng** cĂ³ cĂ¢u delete.
        // đŸ”´đŸ”´đŸ”´ **HAI PHĂ‰P TRA CĂ™NG Má»˜T KHOĂ DĂ™NG HAI Dáº NG CHá»® KHĂC NHAU**:
        //   Â· `CheckExistCam` tra `"CamID", "=", strCamID` â€” **nguyĂªn vÄƒn**.
        //   Â· `BuildClauseConditionList` lĂ m `strParamList.Trim().**ToUpper()**` trÆ°á»›c khi dá»±ng má»‡nh Ä‘á» `delete`.
        //   â‡’ `CamID` = `"cam001"`: guard **tĂ¬m tháº¥y** (khá»›p nguyĂªn vÄƒn) â‡’ qua; cĂ¢u `delete` tra `"CAM001"` â‡’ náº¿u
        //     collation **phĂ¢n biá»‡t hoa/thÆ°á»ng** thĂ¬ **xoĂ¡ 0 dĂ²ng**, rá»“i insert láº¡i â‡’ **LIĂN Há»† Bá» NHĂ‚N ÄĂ”I**.
        //   đŸ“Œ Ná»£ collation (#681) nay cĂ³ **háº­u quáº£ cá»¥ thá»ƒ thá»© ba**, sau #719 (`SYSADMIN`/`sysadmin`) vĂ  #724
        //     (ba biáº¿n thá»ƒ `HYUNDAI` gĂµ tay). ChÆ°a xĂ¡c minh collation â‡’ **ghi cá», khĂ´ng káº¿t luáº­n**.
        // đŸ”´đŸ”´ **MĂƒ Lá»–I CHĂ‰P Tá»ª HĂ€M KHĂC**: cĂ¹ng má»™t guard "thiáº¿u `CarID`", `Create` nĂ©m
        //   `Ser_CamContactCreate_ServiceNotInList` (Ä‘Ăºng hĂ m) cĂ²n `Update` nĂ©m **`Ser_RO_Check_ServiceNotInList`**
        //   â€” mĂ£ lá»—i cá»§a **Lá»†NH Sá»¬A CHá»®A**, khĂ´ng pháº£i chiáº¿n dá»‹ch. ÄĂºng há» #711.
        // đŸ”´ **TĂN BIáº¾N CHĂ‰P Tá»ª HĂ€M KHĂC**: `Update` dĂ¹ng `dt_Ser_**CustomerCar**_Input` / `dt_Ser_**CustomerCar**`
        //   trong khi báº£ng lĂ  `Ser_CamContact` (`Create` Ä‘áº·t Ä‘Ăºng `dt_Ser_CamContact`) â‡’ "tá»« vá»±ng láº¡", há»
        //   #703/#707/#709/#714. VĂ´ háº¡i khi cháº¡y, nhÆ°ng lĂ  dáº¥u váº¿t `Update` **chĂ©p tá»« mĂ n khĂ¡ch-hĂ ng/xe**.
        // âª **Ă‚M TĂNH â€” `Update` xoĂ¡ á»Ÿ Cáº¢ HAI CSDL**: `_dbMain.ExecNonQuery` **vĂ ** `_dbWH.ExecNonQuery`
        //   â‡’ **máº«u ngÆ°á»£c thá»© BA** cho #726 (sau #728, #730).
        app.MapPost("/api/campaigns/{camId}/contacts", async (string camId, List<CamContactRowDto> rows,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var cam = (camId ?? "").Trim();
            // đŸ”´ Nguá»“n `Create` KHĂ”NG kiá»ƒm chiáº¿n dá»‹ch tá»“n táº¡i. Giá»¯ 1:1 nhÆ°ng TRáº¢ Cá»œ Ä‘á»ƒ lá»™ dá»¯ liá»‡u má»“ cĂ´i.
            var campaign = await db.Campaigns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamNo == cam);
            var wouldBeOrphan = campaign is null;

            for (var i = 0; i < rows.Count; i++)
            {
                if (string.IsNullOrEmpty(rows[i].CarID))
                    return Results.BadRequest(new { error = "ErrCarSv.Ser_CamContactCreate_ServiceNotInList", rowIndex = i });
                if (string.IsNullOrEmpty(rows[i].CusID))
                    return Results.BadRequest(new { error = "ErrCarSv.Ser_CamContactCreate_CusIDNotInList", rowIndex = i });
            }

            // #1076: Ser_CamContactCreate ghi VĂ” ÄIá»€U KIá»†N cáº£ 4 cá»™t nháº­t kĂ½ cho Má»–I dĂ²ng lĂºc táº¡o.
            var by1076 = (partnerUserCode ?? "system").Trim(); var now1076 = DateTime.Now;
            foreach (var r in rows)
            {
                db.CampaignContacts.Add(new CampaignContact
                {
                    OrgId = t.OrgId, CampaignId = campaign?.Id ?? 0,
                    CusID = r.CusID, CarID = r.CarID,
                    ContactStatus = r.Status ?? "", ContactDate = r.ContactDate, Remark = r.Remark,
                    CreatedDate = now1076, CreatedBy = by1076, LogLUDateTime = now1076, LogLUBy = by1076,
                });
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                camId = cam, created = rows.Count, wouldBeOrphan,
                createHasNoCheckExistCamButUpdateDoes = "#404 NGUOC DOI â€” Create KHONG kiem chien dich ton tai, Update thi CO: Update mo bang #region //Check goi this.CheckExistCam(_dbMain, â€¦, strCamID, out dtCam); Create KHONG CO khoi do (da diff tron ham, khong phai suy doan) => TAO lien he cho mot CamID KHONG TON TAI THI LOT â€” sinh du lieu mo coi; con SUA thi bi chan. Thuong guard phai-ton-tai nam o Update la dung, nhung o day CamID la CHIEN DICH CHA nen Create moi la cho can no nhat. Guard co mat o DUNG MOT NUA so duong ghi",
            });
        }).RequireAuthorization();


        // #731 `Ser_CamContactUpdate` (`:10175`) â€” XOĂ Sáº CH theo `CamID` rá»“i CHĂˆN Láº I.
        app.MapPut("/api/campaigns/{camId}/contacts", async (string camId, List<CamContactRowDto> rows,
            AppDbContext db, ITenantContext t) =>
        {
            var cam = (camId ?? "").Trim();
            // Nguá»“n: CheckExistCam TRÆ¯á»C (tra nguyĂªn vÄƒn) â€” chĂ­nh guard nĂ y cháº·n ca `where (1=1)` xoĂ¡ tráº¯ng báº£ng.
            var campaign = await db.Campaigns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CamNo == cam);
            if (campaign is null)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_CamNo_NotFound", camId = cam });

            for (var i = 0; i < rows.Count; i++)
                if (string.IsNullOrEmpty(rows[i].CarID))
                    // đŸ”´ Nguá»“n nĂ©m mĂ£ lá»—i Cá»¦A HĂ€M KHĂC á»Ÿ Ä‘Ăºng chá»— nĂ y. Giá»¯ nguyĂªn vÄƒn.
                    return Results.BadRequest(new { error = "ErrCarSv.Ser_RO_Check_ServiceNotInList", rowIndex = i });

            // đŸ”´ Nguá»“n `.ToUpper()` mĂ£ chiáº¿n dá»‹ch TRÆ¯á»C khi dá»±ng má»‡nh Ä‘á» delete, trong khi guard tra NGUYĂN VÄ‚N.
            var camUpper = cam.ToUpperInvariant();
            var casingWouldDiffer = !string.Equals(cam, camUpper, StringComparison.Ordinal);

            var old = await db.CampaignContacts.Where(x => x.OrgId == t.OrgId && x.CampaignId == campaign.Id).ToListAsync();
            var deleted = old.Count;
            db.CampaignContacts.RemoveRange(old);
            foreach (var r in rows)
            {
                db.CampaignContacts.Add(new CampaignContact
                {
                    OrgId = t.OrgId, CampaignId = campaign.Id,
                    CusID = r.CusID, CarID = r.CarID,
                    ContactStatus = r.Status ?? "", ContactDate = r.ContactDate, Remark = r.Remark,
                });
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                camId = cam, deleted, inserted = rows.Count,
                rowsLostIfClientSentFewer = Math.Max(0, deleted - rows.Count),
                casingWouldDiffer,
                // ===== #731 =====
                updateIsDeleteAllThenReinsert = "Update = XOA SACH ROI CHEN LAI: delete Ser_CamContact where (1=1) zzzzClauseWhereCamIDList roi insert lai theo DataSet client gui => client gui THIEU dong nao la MAT VINH VIEN dong do, khong co ban ghi lich su. Da do bang rowsLostIfClientSentFewer",
                deleteIsBakedButProtectInjectionIsPresent = "DINH CHINH DU DOAN CUA CHINH TOI: cau delete goi _dbMain.ExecNonQuery(strSQLDelete) KHONG KEM THAM SO NAO => gia tri BAKE thang vao SQL, thoat nhin la TIEM SQL TOAN PHAN TREN MOT CAU DELETE. Nhung mo BuildClauseConditionList (CommonUtils/DataUtils.cs:1015) thi no CO goi SqlUtils.ProtectInjection(strParamList) => CO PHONG VE, chi la khuon LOC CHUOI (yeu hon SqlParameter), KHONG phai ho toang. Ghi dung muc do â€” suyt over-claim",
                emptyClauseWouldWipeTheTable = "NEU MENH DE RONG => delete â€¦ where (1=1) => XOA TRANG CA BANG: BuildClauseConditionList tra CHUOI RONG khi strParamList null hoac rong (if (strParamList.Length < 1) return ''). O day TINH CO AN TOAN vi CheckExistCam chay TRUOC va nem Ser_CamNo_NotFound khi khong tim thay â€” voi CamID rong thi GetTableContents cung khong thay => chan duoc. NHUNG an toan ay HOAN TOAN PHU THUOC GUARD DUNG TRUOC: bo CheckExistCam di la cau delete thanh xoa-sach-bang",
                guardAndDeleteUseDifferentCasing = "HAI PHEP TRA CUNG MOT KHOA DUNG HAI DANG CHU KHAC NHAU: CheckExistCam tra CamID, =, strCamID NGUYEN VAN; BuildClauseConditionList lam strParamList.Trim().ToUpper() truoc khi dung menh de delete => CamID = cam001: guard TIM THAY (khop nguyen van) => qua; cau delete tra CAM001 => neu collation PHAN BIET HOA/THUONG thi XOA 0 DONG, roi insert lai => LIEN HE BI NHAN DOI. No collation (#681) nay co hau qua cu the THU BA, sau #719 (SYSADMIN/sysadmin) va #724 (ba bien the HYUNDAI go tay). Chua xac minh collation => GHI CO, KHONG KET LUAN. Da do bang casingWouldDiffer",
                errorCodeCopiedFromAnotherFunction = "MA LOI CHEP TU HAM KHAC: cung mot guard thieu CarID, Create nem Ser_CamContactCreate_ServiceNotInList (dung ham) con Update nem Ser_RO_Check_ServiceNotInList â€” ma loi cua LENH SUA CHUA, khong phai chien dich. Dung ho #711",
                variableNamesCopiedFromAnotherFunction = "TEN BIEN CHEP TU HAM KHAC: Update dung dt_Ser_CustomerCar_Input / dt_Ser_CustomerCar trong khi bang la Ser_CamContact (Create dat dung dt_Ser_CamContact) => tu vung la, ho #703/#707/#709/#714. Vo hai khi chay nhung la dau vet Update CHEP TU MAN KHACH-HANG/XE",
                negativeDeletesBothDatabases = "AM TINH: Update xoa o CA HAI CSDL â€” _dbMain.ExecNonQuery VA _dbWH.ExecNonQuery => MAU NGUOC THU BA cho #726 (sau #728, #730)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #730 SINH DASHBOARD HĂ€NG NGĂ€Y CHO Má»ŒI Äáº I LĂ `Report_DashboardCreate_AutoDealer` =====
        // `BizCarSv.ZTemp.cs:33738-34082` (md5 `a993e684` â€” **hĂ m CUá»I file**, Ä‘Ă£ dĂ¹ng fallback `E = wc -l + 1`
        // theo luáº­t `C0-ducentesimustricesimus`). â†’ `POST /api/report/dashboard/auto-create`.
        //
        // âªâª **DÆ¯Æ NG TĂNH Lá»N â€” ANTI-JOIN VIáº¾T ÄĂNG, MáºªU NGÆ¯á»¢C QUĂ CHO LUáº¬T #414**:
        //     `from Mst_Dealer t left join Report_Dashboard f on t.DealerCode = f.DealerCode`
        //     `   **and f.DateReport = '@strDateReport'**`          â† Ä‘iá»u kiá»‡n náº±m trong **`ON`**
        //     `where (1=1) and t.FlagActive = '1' and t.FlagDealerHTC = '1' **and f.DealerCode is null**`
        //   â‡’ ÄĂ¢y lĂ  **anti-join** Ä‘Ăºng chuáº©n: tĂ¬m Ä‘áº¡i lĂ½ **chÆ°a cĂ³** dashboard cho ngĂ y Ä‘Ă³.
        //   đŸ”´ Náº¿u ai "dá»n dáº¹p" báº±ng cĂ¡ch Ä‘áº©y `f.DateReport = â€¦` xuá»‘ng `WHERE` thĂ¬ `left join` **cháº¿t** (#414) vĂ 
        //     anti-join **há»ng hoĂ n toĂ n** â€” `f.DealerCode is null` sáº½ luĂ´n Ä‘Ăºng â‡’ **táº¡o trĂ¹ng dashboard má»—i láº§n cháº¡y**.
        //   đŸ“Œ Ghi âª nĂ y Ä‘á»ƒ láº§n sau gáº·p cáº·p `left join` + `is null` thĂ¬ biáº¿t **vá»‹ trĂ­ cá»§a Ä‘iá»u kiá»‡n lĂ  pháº§n cá»§a thuáº­t
        //     toĂ¡n**, khĂ´ng pháº£i tuá»³ chá»n. CĂ¹ng tinh tháº§n #721 (`ORDER BY` chá»‘ng lÆ°ng cho logic C#).
        // âª **DÆ¯Æ NG TĂNH â€” GHI Cáº¢ HAI CSDL THáº¬T**: `_dbMain.SaveData("Report_Dashboard", dt_Report_Dashboard);` vĂ 
        //   `_dbWH.SaveData("Report_Dashboard", dt_Report_Dashboard);` â‡’ **máº«u ngÆ°á»£c thá»© hai** cho #726
        //   (sau #728 `Mst_Param_Delete`) â‡’ cĂ ng cháº¯c ráº±ng #726 lĂ  **thiáº¿u sĂ³t cá»§a riĂªng hĂ m Ä‘Ă³**.
        // âª **DÆ¯Æ NG TĂNH â€” IDEMPOTENT theo `(DealerCode, DateReport)`**: nhá» anti-join, cháº¡y láº¡i cĂ¹ng ngĂ y **khĂ´ng**
        //   sinh báº£n ghi trĂ¹ng. KhĂ¡c háº³n loáº¡t hĂ m ghi khĂ´ng guard Ä‘Ă£ gáº·p (#709/#710/#728).
        // đŸ”´đŸ”´ **BAKE NGĂ€Y BĂO CĂO VĂ€O NHĂY**: `and f.DateReport = '@strDateReport'` thay báº±ng `StringUtils.Replace`
        //   â‡’ **bá» máº·t tiĂªm SQL** (há» #712/#713/#699). `alParamsCoupleSql` khĂ´ng Ä‘Æ°á»£c dĂ¹ng cho giĂ¡ trá»‹ nĂ y.
        // đŸ”´ **HAI Cá»œ Äáº I LĂ GĂ• Cá»¨NG**: `t.FlagActive = '1'` vĂ  `t.FlagDealerHTC = '1'` â‡’ Ä‘áº¡i lĂ½ **khĂ´ng pháº£i HTC**
        //   **khĂ´ng bao giá»** cĂ³ dashboard â€” cĂ¹ng bá»™ lá»c Ä‘Ă£ tháº¥y á»Ÿ #721 (`--20160126`).
        // đŸ”´ **`Rows[idx]` TRONG VĂ’NG Láº¶P `for`** trĂªn `dtDB_Report_Dashboard_Get` â€” âª **an toĂ n** á»Ÿ Ä‘Ă¢y vĂ¬ cĂ³
        //   `if (dtDB_â€¦ != null && dtDB_â€¦.Rows.Count > 0)` bá»c ngoĂ i **vĂ ** dĂ¹ng `idx` chá»© khĂ´ng pháº£i `Rows[0]`.
        //   đŸ“Œ Ghi Ä‘á»ƒ Ä‘á»‘i láº­p vá»›i #712 (`Rows[0]` **bĂªn trong** vĂ²ng láº·p trĂªn chĂ­nh táº­p dĂ²ng Ä‘Ă³ = lá»—i sao chĂ©p).
        // Â§12: Mini **chÆ°a mĂ´ hĂ¬nh hoĂ¡** báº£ng `Report_Dashboard` â‡’ táº¡o entity má»›i vá»›i **Ä‘Ăºng 14 cá»™t** nguá»“n gĂ¡n:
        //   `DealerCode` Â· `DateReport` Â· `QtyROCreated` Â· `QtyROFinished` Â· `TotalAmountService` Â·
        //   `TotalAmountServiceVAT` Â· `TotalAmountPart` Â· `TotalAmountPartVAT` Â· `TotalAmountPartQuote` Â·
        //   `TotalAmountPartQuoteVAT` Â· `CreatedDate` Â· `CreatedBy` Â· `LogLUDateTime` Â· `LogLUBy`.
        app.MapPost("/api/report/dashboard/auto-create", async (AppDbContext db, ITenantContext t,
            string? dateReport, string? partnerUserCode) =>
        {
            var dr = (dateReport ?? "").Trim();
            if (dr.Length == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Report_DashboardCreate_AutoDealer_InvalidDateReport" });

            // Nguá»“n: Mst_Dealer vá»›i FlagActive = 1 AND FlagDealerHTC = 1 (hai cá» gĂµ cá»©ng).
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => d.DealerCode).ToListAsync();

            // ANTI-JOIN: chá»‰ láº¥y Ä‘áº¡i lĂ½ CHÆ¯A cĂ³ dashboard cho Ä‘Ăºng ngĂ y Ä‘Ă³.
            var already = await db.ReportDashboards.Where(x => x.OrgId == t.OrgId && x.DateReport == dr)
                .Select(x => x.DealerCode).ToListAsync();
            var missing = dealers.Where(d => !already.Contains(d)).ToList();

            var stamp = DateTime.Now;
            var by = (partnerUserCode ?? "system").Trim();
            foreach (var d in missing)
            {
                db.ReportDashboards.Add(new ReportDashboard
                {
                    OrgId = t.OrgId, DealerCode = d, DateReport = dr,
                    CreatedDate = stamp, CreatedBy = by, LogLUDateTime = stamp, LogLUBy = by,
                });
            }
            if (missing.Count > 0) await db.SaveChangesAsync();

            return Results.Ok(new
            {
                dateReport = dr, dealersTotal = dealers.Count,
                alreadyHadDashboard = already.Count, created = missing.Count, createdFor = missing,
                // ===== #730 =====
                antiJoinIsWrittenCorrectlyHere = "DUONG TINH LON â€” ANTI-JOIN VIET DUNG, MAU NGUOC QUY CHO LUAT #414: from Mst_Dealer t left join Report_Dashboard f on t.DealerCode = f.DealerCode AND f.DateReport = @strDateReport (dieu kien nam trong ON) roi where â€¦ and f.DealerCode is null => tim dai ly CHUA CO dashboard cho ngay do. Neu ai don dep bang cach day f.DateReport xuong WHERE thi left join CHET (#414) va anti-join HONG HOAN TOAN â€” f.DealerCode is null se luon dung => TAO TRUNG DASHBOARD MOI LAN CHAY. VI TRI CUA DIEU KIEN LA PHAN CUA THUAT TOAN, khong phai tuy chon (cung tinh than #721: ORDER BY chong lung cho logic C#)",
                writesBothDatabasesForReal = "DUONG TINH: _dbMain.SaveData(Report_Dashboard, â€¦) VA _dbWH.SaveData(Report_Dashboard, â€¦) => MAU NGUOC THU HAI cho #726 (sau #728 Mst_Param_Delete) => cang chac rang #726 la THIEU SOT CUA RIENG HAM DO, khong phai quy uoc cua tang",
                idempotentByDealerAndDate = "DUONG TINH: nho anti-join, chay lai cung ngay KHONG sinh ban ghi trung â€” khac han loat ham ghi khong guard da gap (#709/#710/#728)",
                dateReportBakedIntoQuotes = "BAKE NGAY BAO CAO VAO NHAY: and f.DateReport = @strDateReport thay bang StringUtils.Replace => BE MAT TIEM SQL (ho #712/#713/#699); alParamsCoupleSql khong duoc dung cho gia tri nay",
                twoDealerFlagsHardcoded = "HAI CO DAI LY GO CUNG: t.FlagActive = 1 va t.FlagDealerHTC = 1 => dai ly KHONG PHAI HTC KHONG BAO GIO co dashboard â€” cung bo loc da thay o #721 (--20160126)",
                rowsIndexInLoopIsSafeHere = "Rows[idx] TRONG VONG LAP for tren dtDB_Report_Dashboard_Get â€” AN TOAN o day vi co if (dtDB_â€¦ != null && dtDB_â€¦.Rows.Count > 0) boc ngoai VA dung idx chu khong phai Rows[0]. Ghi de doi lap voi #712 (Rows[0] BEN TRONG vong lap tren chinh tap dong do = loi sao chep)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #729 XUáº¤T CHI TIáº¾T LSC CHO HTC `Report_HTC_SerRO` =====
        // `BizCarSv.Inventory.Report.cs:8072-8301` (md5 `7c05195b`) â†’ `GET /api/report/htc-serro`.
        // Hai nhĂ¡nh SQL gáº§n nhÆ° y há»‡t (phá»¥ tĂ¹ng / cĂ´ng viá»‡c) â‡’ **DIFF HAI NHĂNH Vá»I NHAU** theo luáº­t #414.
        //
        // đŸ”´đŸ”´đŸ”´ **`select top 100000` + `order by` CHá»ˆ THEO `DealerCode` â‡’ Cáº®T TRáº¦N KHĂ”NG XĂC Äá»NH** (#415):
        //   `ORDER BY sr.DealerCode` **khĂ´ng** Ä‘á»§ xĂ¡c Ä‘á»‹nh thá»© tá»± **bĂªn trong** má»™t Ä‘áº¡i lĂ½ â‡’ khi ká»³ bĂ¡o cĂ¡o vÆ°á»£t
        //   **100.000** dĂ²ng, **dĂ²ng nĂ o bá»‹ cáº¯t lĂ  ngáº«u nhiĂªn**, vĂ  **khĂ´ng cĂ³ cáº£nh bĂ¡o nĂ o** khi cháº¡m tráº§n.
        //   â‡’ BĂ¡o cĂ¡o Ă¢m tháº§m **máº¥t dá»¯ liá»‡u** Ä‘Ăºng lĂºc dá»¯ liá»‡u nhiá»u nháº¥t. Port sáº¯p xĂ¡c Ä‘á»‹nh + tráº£ cá» `hitRowCap`.
        // đŸ”´đŸ”´đŸ”´ **XOĂ Dáº¤U NHĂY ÄÆ N KHá»I CHĂNH Dá»® LIá»†U TRáº¢ Vá»€** â€” `replace(<cá»™t>, N'''', '')` Ă¡p cho **SĂU** cá»™t:
        //   `CusRequest` Â· `CusName` Â· `CusAddress` Â· `CusTel` Â· `FrameNo` Â· `VieName` (tĂªn phá»¥ tĂ¹ng).
        //   â‡’ ÄĂ¢y lĂ  cĂ¡ch **nĂ© tiĂªm SQL báº±ng cĂ¡ch cáº¯t kĂ½ tá»± khá»i Dá»® LIá»†U** (vĂ¬ káº¿t quáº£ nhiá»u kháº£ nÄƒng Ä‘Æ°á»£c ghĂ©p chuá»—i á»Ÿ
        //     táº§ng trĂªn). Há»‡ quáº£: tĂªn khĂ¡ch *"Nguyá»…n VÄƒn A's"* vĂ  Ä‘á»‹a chá»‰ cĂ³ dáº¥u nhĂ¡y **bá»‹ biáº¿n dáº¡ng khi xuáº¥t**.
        //   đŸ“Œ CĂ¹ng há» #727 (`StandardizeParam` viáº¿t hoa dá»¯ liá»‡u khi GHI) nhÆ°ng á»Ÿ **chiá»u Äá»ŒC**: **dá»¯ liá»‡u bá»‹ biáº¿n Ä‘á»•i
        //     trĂªn Ä‘Æ°á»ng ra**, khĂ´ng ai Ä‘Ă¡nh dáº¥u lĂ  máº¥t mĂ¡t.
        // đŸ”´đŸ”´đŸ”´ **HAI `join` DĂ™NG HAI NGUá»’N `DealerCode` KHĂC NHAU TRONG CĂ™NG Má»˜T CĂ‚U**:
        //   Â· model: `left join Ser_MST_Model smm on sc.ModelID = smm.ModelID and **sc**.DealerCode = smm.DealerCode`
        //     â€” `sc` lĂ  **XE**, tá»©c Ä‘áº¡i lĂ½ **sá»Ÿ há»¯u xe**.
        //   Â· phá»¥ tĂ¹ng: `left join Ser_MST_Part smp on smp.PartID = sri.PartID and smp.DealerCode = **sr**.DealerCode`
        //     â€” `sr` lĂ  **Lá»†NH**, tá»©c Ä‘áº¡i lĂ½ **thá»±c hiá»‡n sá»­a**.
        //   â‡’ Xe cá»§a Ä‘áº¡i lĂ½ A Ä‘em sá»­a á»Ÿ Ä‘áº¡i lĂ½ B: `ModelName` tra theo A, tĂªn phá»¥ tĂ¹ng tra theo B.
        //     Náº¿u danh má»¥c model cá»§a A khĂ´ng cĂ³ dĂ²ng tÆ°Æ¡ng á»©ng â‡’ **`ModelName` NULL trong khi tĂªn phá»¥ tĂ¹ng váº«n cĂ³**.
        //   đŸ“Œ KhĂ´ng cĂ³ gĂ¬ trong mĂ£ cho biáº¿t Ä‘Ă¢y lĂ  chá»§ Ă½; **ghi cá», khĂ´ng káº¿t luáº­n**.
        // đŸ”´đŸ”´ **`strROType` NGOĂ€I HAI GIĂ TRá» Há»¢P Lá»† â‡’ TRáº¢ Rá»–NG, KHĂ”NG Lá»–I**: hai biáº¿n khá»Ÿi táº¡o
        //   `string zzzzzSqlSerROParts = "----Nothing-----";` vĂ  `â€¦Services` tÆ°Æ¡ng tá»±; chá»‰ Ä‘Æ°á»£c thay khi
        //   `strROType` khá»›p `"PART"` hoáº·c `"SERVICE"` â€” **khĂ´ng cĂ³ nhĂ¡nh `else`** â‡’ giĂ¡ trá»‹ láº¡ â‡’ cĂ¢u SQL cĂ²n nguyĂªn
        //   hai chuá»—i placeholder â‡’ **khĂ´ng cĂ¢u nĂ o cháº¡y** â‡’ tráº£ **0 báº£ng, khĂ´ng thĂ´ng bĂ¡o**.
        //   **Háº°NG â‰  GIĂ TRá» (Ä‘Ă£ má»Ÿ)**: `TERP.Constants.Ser_ROTypeDetail.Part` = **`"PART"`**, `.Service` = **`"SERVICE"`**
        //   (`Const.Main.cs:451-452`). âª So sĂ¡nh dĂ¹ng `StringEqualIgnoreCase` â‡’ **khĂ´ng** dĂ­nh báº«y hoa/thÆ°á»ng cá»§a #724/#719.
        // đŸ”´ **`isnull(Price,0) * isnull(Factor,0) * isnull(Quantity,0)`** â‡’ dĂ²ng **thiáº¿u giĂ¡** ra **thĂ nh tiá»n 0**, khĂ´ng
        //   pháº£i NULL â‡’ tá»•ng **há»¥t im láº·ng** thay vĂ¬ lá»™ ra lĂ  thiáº¿u dá»¯ liá»‡u (Ä‘á»‘i láº­p #705, nÆ¡i `Sum` khĂ´ng `isnull` ra NULL).
        // âª **Ă‚M TĂNH â€” bá»‘n `left join` Ä‘á»u CĂ’N Sá»NG**: `WHERE` chá»‰ Ä‘á»¥ng `sr` (`CheckInDate`, `DealerCode`) â‡’ lá»‡nh cĂ³
        //   xe/model/phá»¥ tĂ¹ng **khĂ´ng cĂ³ trong danh má»¥c váº«n hiá»‡n** (chá»‰ trá»‘ng tĂªn). Tráº£ lá»i Ä‘á»§ ba cĂ¢u cá»§a #414.
        // âª **Ă‚M TĂNH â€” hai `BuildClause` truyá»n `ref alParamsCoupleSql`** â‡’ SqlParameter tháº­t, **khĂ´ng bake**.
        app.MapGet("/api/report/htc-serro", async (AppDbContext db, ITenantContext t,
            string? roType, string? dealerCode, DateTime? checkInFrom, DateTime? checkInTo) =>
        {
            const int RowCap = 100000;                      // nguá»“n: select top 100000
            var rt = (roType ?? "").Trim();
            var isPart = string.Equals(rt, "PART", StringComparison.OrdinalIgnoreCase);
            var isService = string.Equals(rt, "SERVICE", StringComparison.OrdinalIgnoreCase);
            if (!isPart && !isService)
                // đŸ”´ Nguá»“n KHĂ”NG cĂ³ nhĂ¡nh else â‡’ tráº£ rá»—ng khĂ´ng lá»—i. Port tráº£ rá»—ng NHÆ¯NG nĂ³i rĂµ lĂ½ do.
                return Results.Ok(new
                {
                    count = 0, rows = Array.Empty<object>(),
                    unknownRoTypeReturnsEmptySilently = "strROType NGOAI HAI GIA TRI HOP LE => TRA RONG, KHONG LOI: hai bien khoi tao la ----Nothing----- va chi duoc thay khi strROType khop PART hoac SERVICE â€” KHONG CO NHANH else => gia tri la => cau SQL con nguyen hai chuoi placeholder => KHONG CAU NAO CHAY => tra 0 BANG, KHONG THONG BAO. HANG: Ser_ROTypeDetail.Part = PART, .Service = SERVICE (Const.Main.cs:451-452)",
                    roType = rt,
                });

            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qr = qr.Where(x => x.DealerCode == dealerCode!.Trim());
            if (checkInFrom is not null) qr = qr.Where(x => x.CheckInDate >= checkInFrom!.Value);
            if (checkInTo is not null) qr = qr.Where(x => x.CheckInDate <= checkInTo!.Value);
            var ros = await qr.Select(x => new { x.Id, x.RONo, x.DealerCode, x.CheckInDate, x.StartDate,
                x.FinishedDate, x.ActualDeliveryDate, x.CusRequest, x.Status, x.CusName, x.CusAddress,
                x.CusTel, x.CarID, x.Km }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.CarID, c.DealerCode, c.PlateNo, c.ModelCode, c.FrameNo }).ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync();

            // đŸ”´ Nguá»“n xoĂ¡ dáº¥u nhĂ¡y Ä‘Æ¡n khá»i SĂU cá»™t. Giá»¯ 1:1 vĂ  Äáº¾M sá»‘ Ă´ bá»‹ biáº¿n Ä‘á»•i.
            var quotesStripped = 0;
            string? Strip(string? v)
            {
                if (v is null || !v.Contains('\'')) return v;
                quotesStripped++;
                return v.Replace("'", "");
            }

            var rows = new List<object>();
            if (isPart)
            {
                var lines = await db.RoPartItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                    .Select(i => new { i.RoId, i.PartCode, i.PartName, i.UnitPrice, i.Factor, i.NeedQty }).ToListAsync();
                foreach (var l in lines)
                {
                    var r = ros.First(x => x.Id == l.RoId);
                    var car = cars.FirstOrDefault(c => c.CarID == r.CarID);
                    rows.Add(new
                    {
                        r.DealerCode,
                        DealerName = dealers.FirstOrDefault(d => d.DealerCode == r.DealerCode)?.DealerName,
                        r.RONo, r.CheckInDate, r.StartDate, r.FinishedDate, r.ActualDeliveryDate,
                        CusRequest = Strip(r.CusRequest), r.Status, CusName = Strip(r.CusName),
                        CusAddress = Strip(r.CusAddress), CusTel = Strip(r.CusTel),
                        r.CarID, car?.PlateNo, ModelID = car?.ModelCode, FrameNo = Strip(car?.FrameNo), r.Km,
                        l.PartCode, VieName = Strip(l.PartName),
                        Price = l.UnitPrice, l.Factor,
                        // isnull(...,0) ba lá»›p â‡’ thiáº¿u giĂ¡ thĂ nh 0, khĂ´ng pháº£i NULL.
                        ThanhTien = l.UnitPrice * l.Factor * l.NeedQty,
                    });
                }
            }
            else
            {
                var lines = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                    .Select(i => new { i.RoId, i.SerCode, i.SerName, i.Price, i.Factor }).ToListAsync();
                foreach (var l in lines)
                {
                    var r = ros.First(x => x.Id == l.RoId);
                    var car = cars.FirstOrDefault(c => c.CarID == r.CarID);
                    rows.Add(new
                    {
                        r.DealerCode,
                        DealerName = dealers.FirstOrDefault(d => d.DealerCode == r.DealerCode)?.DealerName,
                        r.RONo, r.CheckInDate, r.StartDate, r.FinishedDate, r.ActualDeliveryDate,
                        CusRequest = Strip(r.CusRequest), r.Status, CusName = Strip(r.CusName),
                        CusAddress = Strip(r.CusAddress), CusTel = Strip(r.CusTel),
                        r.CarID, car?.PlateNo, ModelID = car?.ModelCode, FrameNo = Strip(car?.FrameNo), r.Km,
                        SerCode = l.SerCode, VieName = Strip(l.SerName),
                        Price = l.Price, l.Factor,
                        ThanhTien = l.Price * l.Factor,
                    });
                }
            }

            var total = rows.Count;
            var capped = rows.Take(RowCap).ToList();

            return Results.Ok(new
            {
                count = capped.Count, total, rowCap = RowCap, hitRowCap = total > RowCap,
                droppedByRowCap = Math.Max(0, total - RowCap),
                quotesStripped, roType = rt, rows = capped,
                // ===== #729 =====
                topCapWithWeakOrderBy = "select top 100000 + order by CHI THEO DealerCode => CAT TRAN KHONG XAC DINH (#415): ORDER BY sr.DealerCode KHONG du xac dinh thu tu BEN TRONG mot dai ly => khi ky bao cao vuot 100.000 dong, DONG NAO BI CAT LA NGAU NHIEN, va KHONG CO CANH BAO NAO khi cham tran => bao cao am tham MAT DU LIEU dung luc du lieu nhieu nhat. Da do bang hitRowCap/droppedByRowCap",
                singleQuotesStrippedFromDataOnRead = "XOA DAU NHAY DON KHOI CHINH DU LIEU TRA VE â€” replace(<cot>, N'''', '') ap cho SAU cot: CusRequest, CusName, CusAddress, CusTel, FrameNo, VieName => ne tiem SQL bang cach CAT KY TU KHOI DU LIEU (vi ket qua nhieu kha nang duoc ghep chuoi o tang tren). He qua: ten khach Nguyen Van As va dia chi co dau nhay BI BIEN DANG KHI XUAT. Cung ho #727 (StandardizeParam viet hoa du lieu khi GHI) nhung o CHIEU DOC: DU LIEU BI BIEN DOI TREN DUONG RA. Da dem bang quotesStripped",
                twoJoinsUseTwoDifferentDealerCodeSources = "HAI join DUNG HAI NGUON DealerCode KHAC NHAU TRONG CUNG MOT CAU: model dung left join Ser_MST_Model smm on sc.ModelID = smm.ModelID and sc.DealerCode = smm.DealerCode (sc = XE, dai ly SO HUU XE); phu tung dung left join Ser_MST_Part smp on smp.PartID = sri.PartID and smp.DealerCode = sr.DealerCode (sr = LENH, dai ly THUC HIEN SUA) => xe cua dai ly A dem sua o dai ly B: ModelName tra theo A, ten phu tung tra theo B; neu danh muc model cua A khong co dong tuong ung => ModelName NULL trong khi ten phu tung van co. Khong co gi trong ma cho biet day la chu y; GHI CO, KHONG KET LUAN",
                isnullTripleMakesMissingPriceZero = "isnull(Price,0) * isnull(Factor,0) * isnull(Quantity,0) => dong THIEU GIA ra THANH TIEN 0, khong phai NULL => tong HUT IM LANG thay vi lo ra la thieu du lieu (doi lap #705, noi Sum khong isnull ra NULL)",
                negativeAllFourLeftJoinsAlive = "AM TINH: bon left join deu CON SONG â€” WHERE chi dung sr (CheckInDate, DealerCode) => lenh co xe/model/phu tung khong co trong danh muc VAN HIEN (chi trong ten). Tra loi du ba cau cua #414",
                negativeProperlyParameterised = "AM TINH: hai BuildClause truyen ref alParamsCoupleSql => SqlParameter that, KHONG bake",
                negativeCaseInsensitiveCompare = "AM TINH: so strROType bang StringEqualIgnoreCase => KHONG dinh bay hoa/thuong cua #724/#719",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #728 THAM Sá» Há»† THá»NG `Mst_Param_Delete` + `Mst_Param_GetParamType` =====
        // `BizCarSv.Master.cs` â€” `_Delete` :1367-1513 md5 `ffeb5dae` Â· `_GetParamType` :768-897 md5 `854d5d23`.
        // â†’ `DELETE /api/mstparams/{dealerCode}/{paramCode}`, `GET /api/mstparams/paramtypes`.
        // BÆ¯á»C 2: `GET|POST /api/mstparams` **Ä‘Ă£ cĂ³**, nhÆ°ng **hai hĂ m nĂ y chÆ°a port** (grep tĂªn Ä‘á»u **0 hit**).
        //
        // đŸ”´đŸ”´đŸ”´ **`#region //Check` Tá»’N Táº I NHÆ¯NG HOĂ€N TOĂ€N Rá»–NG** â€” trĂ­ch nguyĂªn vÄƒn, Ä‘Ăºng luáº­t #403:
        //     `#region //Check`
        //     `#endregion`
        //   KhĂ´ng má»™t dĂ²ng nĂ o bĂªn trong; `CMyException.Raise` trong toĂ n hĂ m = **0**.
        //   â‡’ TĂ¡c giáº£ **Ä‘Ă£ táº¡o chá»— cho guard rá»“i khĂ´ng viáº¿t**. ÄĂ¢y lĂ  **dáº¡ng thá»© TÆ¯** cá»§a "guard váº¯ng máº·t" trong sá»•:
        //     (a) **khĂ´ng cĂ³** region (#709/#710) Â· (b) region cĂ³ nhÆ°ng **guard cháº¿t** vĂ¬ toĂ¡n tá»­ (#725) Â·
        //     (c) guard **bá»‹ guard Ä‘á»©ng trÆ°á»›c nuá»‘t** (#726) Â· (d) **region rá»—ng hoĂ n toĂ n** (Ä‘Ă¢y).
        // đŸ”´đŸ”´đŸ”´ **XOĂ THAM Sá» Há»† THá»NG MĂ€ KHĂ”NG KIá»‚M GĂŒ**: `delete from Mst_Param where DealerCode = @ and ParamCode = @`
        //   â€” khĂ´ng kiá»ƒm tá»“n táº¡i, khĂ´ng kiá»ƒm quyá»n, **khĂ´ng Ä‘á»c sá»‘ dĂ²ng áº£nh hÆ°á»Ÿng** â‡’ xoĂ¡ mĂ£ khĂ´ng tá»“n táº¡i váº«n **bĂ¡o
        //   thĂ nh cĂ´ng** (há» #710/#712).
        //   đŸ”´ **Háº¬U QUáº¢ Cá»¤ THá»‚, Ná»I THáº²NG Vá»I #712**: `Mst_Param` chĂ­nh lĂ  báº£ng chá»©a `MaxAttachmentSize` vĂ 
        //     `MaxAttachmentNumber`. Guard `CheckTempAttachmentLimit` (#712) Ä‘Ă²i **Ä‘Ăºng 2 dĂ²ng** (`Rows.Count != 2`)
        //     â‡’ xoĂ¡ **má»™t** trong hai tham sá»‘ Ä‘Ă³ â‡’ **toĂ n bá»™ tĂ­nh nÄƒng Ä‘Ă­nh kĂ¨m email bá»‹ cháº·n** vá»›i mĂ£
        //     `Email_AttachmentNotAllowed`, vĂ  ngÆ°á»i quáº£n trá»‹ sáº½ Ä‘i tĂ¬m **quyá»n** chá»© khĂ´ng tĂ¬m **danh má»¥c bá»‹ xoĂ¡**.
        //   đŸ“Œ VĂ  `Mst_Param` lĂ  báº£ng **Ä‘Ă£ bá»‹ comment khá»i whitelist** cá»§a API chung (#718) â€” tá»©c ngÆ°á»i ta **Ä‘Ă£** tháº¥y nĂ³
        //     nháº¡y cáº£m á»Ÿ Ä‘Æ°á»ng Ä‘á»c/ghi chung, **nhÆ°ng váº«n Ä‘á»ƒ má»™t API xoĂ¡ riĂªng khĂ´ng guard**.
        // âªâª **DÆ¯Æ NG TĂNH Lá»N â€” `_dbWH` ÄÆ¯á»¢C GHI THáº¬T, Äá»I Láº¬P TRá»°C TIáº¾P Vá»I #726**:
        //     `_dbMain.ExecQuery(strSqlDelete, "@DealerCode", â€¦, "@ParamCode", â€¦);`
        //     `_dbWH.ExecQuery(strSqlDelete, "@DealerCode", â€¦, "@ParamCode", â€¦);`
        //   â‡’ XoĂ¡ **cáº£ hai** CSDL. Trong khi `Mst_VINModelOrginal_Delete` (#726) â€” **cĂ¹ng file `BizCarSv.Master.cs`**,
        //     cĂ¹ng lĂ  xoĂ¡ danh má»¥c â€” chá»‰ ghi Main dĂ¹ váº«n commit `_dbWH`.
        //   đŸ“Œ ÄĂ¢y Ä‘Ăºng lĂ  **"Ä‘i tĂ¬m má»™t hĂ m lĂ m ÄĂNG"** mĂ  luáº­t yĂªu cáº§u khi ghi anti-pattern láº§n thá»© N:
        //     nĂ³ chá»©ng minh #726 lĂ  **THIáº¾U SĂ“T cá»§a riĂªng hĂ m Ä‘Ă³**, **khĂ´ng** pháº£i quy Æ°á»›c cá»§a táº§ng.
        // đŸ”´ **CHĂ THĂCH `-- PK` SAI**: SQL ghi `and ParamCode = @ParamCode **-- PK**` nhÆ°ng `where` dĂ¹ng **Cáº¶P**
        //   `(DealerCode, ParamCode)` â‡’ khoĂ¡ tháº­t lĂ  **cáº·p**, chĂº thĂ­ch chá»‰ ghi má»™t ná»­a. Ai tin chĂº thĂ­ch mĂ  tra theo
        //   má»™t mĂ¬nh `ParamCode` sáº½ Ä‘á»¥ng nháº§m tham sá»‘ cá»§a **Ä‘áº¡i lĂ½ khĂ¡c**.
        // đŸ”´ **`_GetParamType`: Má»˜T `BuildClause` DUY NHáº¤T, ÄĂ’I TOĂN Tá»¬** (#410) trĂªn `t.DealerCode`, **khĂ´ng** phĂ¢n trang,
        //   **khĂ´ng** `ORDER BY`: `select distinct t.ParamType from Mst_Param t where (1=1) zzzzâ€¦`
        //   â‡’ gá»­i tráº§n â‡’ má»‡nh Ä‘á» **bá»‹ bá» im láº·ng** â‡’ **tráº£ má»i loáº¡i tham sá»‘ cá»§a Má»ŒI Ä‘áº¡i lĂ½**.
        // đŸ“Œ HĂ m `_Delete` cĂ²n giáº£i phĂ³ng `ReleaseAllSemaphore(**_dbWH_Sys**, true)` â€” má»™t handle CSDL **thá»© ba** ngoĂ i
        //   `_dbMain`/`_dbWH`, chÆ°a gáº·p á»Ÿ cĂ¡c mĂ n trÆ°á»›c. Ghi nháº­n, **chÆ°a** truy nĂ³ ghi gĂ¬.
        app.MapGet("/api/mstparams", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? paramType, string? paramCode) =>
        {
            var qy = db.MstParams.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(paramType)) qy = qy.Where(x => x.ParamType == paramType!.Trim());
            if (!string.IsNullOrWhiteSpace(paramCode)) qy = qy.Where(x => x.ParamCode == paramCode!.Trim());
            var items = await qy.OrderBy(x => x.DealerCode).ThenBy(x => x.ParamType).ThenBy(x => x.ParamCode)
                .Select(x => new { x.DealerCode, x.ParamType, x.ParamCode, x.ParamValue, x.Description, x.LogLUDateTime, x.LogLUBy, x.CreatedAt }).ToListAsync();   // #1249 Â§12 + #1295 Â§12

            // Äo trá»±c tiáº¿p rá»§i ro Ä‘Ă£ nĂªu á»Ÿ #675: cĂ³ bá»™ khoĂ¡ nĂ o Ä‘ang cĂ³ NHIá»€U HÆ N má»™t dĂ²ng khĂ´ng?
            var dupKeys = items.GroupBy(x => new { x.DealerCode, x.ParamType, x.ParamCode })
                .Where(g => g.Count() > 1)
                .Select(g => new { g.Key.DealerCode, g.Key.ParamType, g.Key.ParamCode, rows = g.Count() }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                duplicateKeyGroups = dupKeys,
                // ===== #690 =====
                noCheckRegionInAnyOfTheFourWriteFunctions = "KHEP VONG VOI #675: o #675 toi ghi rui ro (select paramvalue from mst_param where dealercode=â€¦ and paramcode=MCC and paramtype=MCC) KHONG co top 1 => hai dong la SQL do. Nay doc CA BON ham ghi va xac nhan (luat #403 â€” da mo va liet ke TOAN BO #region cua tung ham): Mst_Param_Create/_Save/_Update/_Delete co cac region temp/Init/Save data/Return/Catch of try/Finally of try â€” KHONG ham nao co #region // Check, cung khong co loi goi â€¦_CheckDB => TAO TRUNG (DealerCode, ParamCode, ParamType) KHONG BI CHAN o tang biz. Rui ro o #675 la CO THAT, khong con la gia dinh",
                saveDeletesWholeParamTypeGroup = "Mst_Param_Save XOA THEO (DealerCode, ParamType) â€” tuc THAY CA NHOM khong phai sua mot tham so: delete from Mst_Param where (1=1) and DealerCode = @DealerCode -- PK and ParamType = @ParamType. KHONG co ParamCode trong dieu kien xoa => client gui thieu mot dong thi tham so do BIEN MAT. Chu thich -- PK gan vao DealerCode cang gay hieu nham rang day la xoa theo khoa chinh",
                twelfthMultiDbWriteCaseAndCountDiffers = "CA THU MUOI HAI CUA LOP GHI NHIEU CSDL â€” va lan nay HAI HAM GHI SO CSDL KHAC NHAU: Mst_Param_Create ghi _dbMain roi _dbWH (2 DB); Mst_Param_Update ghi _dbMain roi _dbWH (2 DB); Mst_Param_Save ghi _dbMain + _dbWH + _dbDealer (3 DB) => tao mot tham so di vao 2 CSDL, luu hang loat di vao 3 => _dbDealer LECH DU LIEU voi hai kia neu nguoi dung dung Create thay vi Save",
                thirdDbWriteGatedByTransactionFlag = "DIEU KIEN GHI CSDL THU BA LA CO TRANSACTION KHONG PHAI CO NGHIEP VU: if (bNeedTransaction_Dealer) { _dbDealer.ExecQuery(strSqlDelete, â€¦); } => co ghi sang DB dai ly hay khong phu thuoc BIEN DIEU KHIEN TRANSACTION; doi co do vi ly do ky thuat la AM THAM DOI PHAM VI DU LIEU",
                negativeDeleteIsParameterised = "AM TINH: lenh xoa cua Save tham so hoa dung (ExecQuery(sql, @DealerCode, â€¦, @ParamType, â€¦))",
                negativeUpdateUsesEffectiveColumns = "AM TINH: Mst_Param_Update dung alColumnEffective (chi ghi dung cac cot liet ke) => khong de cot la; khac Create goi SaveData KHONG truyen danh sach cot",
                threeWriteFunctionsForOneMaster = "nguon co BA ham ghi cho mot danh muc (Create / Save / Update) cong Delete â€” Save la thay-ca-nhom, Create la them-mot-dong, Update la sua-mot-dong; ba duong ghi voi ba pham vi CSDL/khoa khac nhau tren cung mot bang",
            });
        }).RequireAuthorization();


        // #728 `Mst_Param_GetParamType` (`:768`) â€” `select distinct t.ParamType`, má»™t bá»™ lá»c, khĂ´ng `ORDER BY`.
        app.MapGet("/api/mstparams/paramtypes", async (AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var qy = db.MstParams.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            var types = await qy.Select(x => x.ParamType).Distinct().OrderBy(x => x).ToListAsync();
            return Results.Ok(new
            {
                count = types.Count, paramTypes = types,
                dealerFilterOmittedReturnsEveryDealer = string.IsNullOrWhiteSpace(dealerCode),
                singleClauseNeedsOperator = "MOT BuildClause DUY NHAT, DOI TOAN TU (#410) tren t.DealerCode, KHONG phan trang, KHONG ORDER BY: select distinct t.ParamType from Mst_Param t where (1=1) zzzzâ€¦ => gui tran => menh de BI BO IM LANG => TRA MOI LOAI THAM SO CUA MOI DAI LY",
            });
        }).RequireAuthorization();


        // #728 `Mst_Param_Delete` (`:1367`) â€” `#region //Check` Rá»–NG HOĂ€N TOĂ€N; xoĂ¡ cáº£ `_dbMain` láº«n `_dbWH`.
        app.MapDelete("/api/mstparams/{dealerCode}/{paramCode}", async (string dealerCode, string paramCode,
            AppDbContext db, ITenantContext t) =>
        {
            var dlr = (dealerCode ?? "").Trim();
            var code = (paramCode ?? "").Trim();
            // Nguá»“n tra theo Cáº¶P (DealerCode, ParamCode) â€” dĂ¹ chĂº thĂ­ch `-- PK` chá»‰ ghi ParamCode.
            var rows = await db.MstParams.Where(x => x.OrgId == t.OrgId && x.DealerCode == dlr && x.ParamCode == code)
                .ToListAsync();

            // đŸ”´ Nguá»“n KHĂ”NG kiá»ƒm tá»“n táº¡i vĂ  KHĂ”NG Ä‘á»c sá»‘ dĂ²ng â‡’ luĂ´n bĂ¡o thĂ nh cĂ´ng. Port giá»¯ hĂ nh vi, tráº£ sá»‘ tháº­t.
            var deleted = rows.Count;
            if (deleted > 0) { db.MstParams.RemoveRange(rows); await db.SaveChangesAsync(); }

            // Äo Ä‘Ăºng háº­u quáº£ Ä‘Ă£ mĂ´ táº£ á»Ÿ #712: guard Ä‘Ă­nh kĂ¨m Ä‘Ă²i ÄĂNG hai tham sá»‘.
            var attachmentParamsLeft = await db.MstParams.CountAsync(x => x.OrgId == t.OrgId && x.DealerCode == dlr
                && (x.ParamCode == "MaxAttachmentSize" || x.ParamCode == "MaxAttachmentNumber"));

            return Results.Ok(new
            {
                dealerCode = dlr, paramCode = code, deleted,
                deletedNothingButSourceWouldStillReportSuccess = deleted == 0,
                attachmentParamsLeft,
                wouldBreakEmailAttachment = attachmentParamsLeft != 2,
                // ===== #728 =====
                checkRegionExistsButIsCompletelyEmpty = "#region //Check TON TAI NHUNG HOAN TOAN RONG â€” trich nguyen van (luat #403): #region //Check roi #endregion, khong mot dong nao ben trong; CMyException.Raise trong toan ham = 0. Tac gia DA TAO CHO CHO GUARD ROI KHONG VIET. Day la DANG THU TU cua guard-vang-mat trong so: (a) khong co region (#709/#710), (b) region co nhung guard chet vi toan tu (#725), (c) guard bi guard dung truoc nuot (#726), (d) region RONG HOAN TOAN (day)",
                deletesSystemParamWithNoCheckAtAll = "XOA THAM SO HE THONG MA KHONG KIEM GI: delete from Mst_Param where DealerCode = @ and ParamCode = @ â€” khong kiem ton tai, khong kiem quyen, KHONG doc so dong anh huong => xoa ma khong ton tai van BAO THANH CONG (ho #710/#712). HAU QUA CU THE, NOI THANG VOI #712: Mst_Param chinh la bang chua MaxAttachmentSize va MaxAttachmentNumber; guard CheckTempAttachmentLimit doi DUNG 2 DONG (Rows.Count != 2) => xoa MOT trong hai tham so do => TOAN BO TINH NANG DINH KEM EMAIL BI CHAN voi ma Email_AttachmentNotAllowed, va nguoi quan tri se di tim QUYEN chu khong tim DANH MUC BI XOA. Va Mst_Param la bang DA BI COMMENT khoi whitelist cua API chung (#718) â€” tuc nguoi ta DA thay no nhay cam o duong doc/ghi chung, NHUNG VAN de mot API xoa rieng khong guard",
                whIsActuallyWrittenHereUnlikeIssue726 = "DUONG TINH LON â€” _dbWH DUOC GHI THAT, DOI LAP TRUC TIEP VOI #726: _dbMain.ExecQuery(strSqlDelete, â€¦) VA _dbWH.ExecQuery(strSqlDelete, â€¦) => xoa CA HAI CSDL. Trong khi Mst_VINModelOrginal_Delete (#726) â€” CUNG FILE BizCarSv.Master.cs, cung la xoa danh muc â€” chi ghi Main du van commit _dbWH. Day dung la di-tim-mot-ham-lam-DUNG ma luat yeu cau: no chung minh #726 la THIEU SOT CUA RIENG HAM DO, KHONG phai quy uoc cua tang",
                pkCommentIsHalfWrong = "CHU THICH -- PK SAI: SQL ghi and ParamCode = @ParamCode -- PK nhung where dung CAP (DealerCode, ParamCode) => khoa that la CAP, chu thich chi ghi mot nua. Ai tin chu thich ma tra theo mot minh ParamCode se dung nham tham so cua DAI LY KHAC",
                thirdDbHandleSeen = "Ham _Delete con giai phong ReleaseAllSemaphore(_dbWH_Sys, true) â€” mot handle CSDL THU BA ngoai _dbMain/_dbWH, chua gap o cac man truoc. Ghi nhan, CHUA truy no ghi gi",
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstparams", async (MstParamDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.ParamType)
                || string.IsNullOrWhiteSpace(dto.ParamCode))
                return Results.BadRequest(new
                {
                    error = "Can DealerCode, ParamType va ParamCode.",
                    guardsAddedByPort = "nguon Mst_Param_Create KHONG co #region // Check nao â€” khong kiem rong, khong kiem trung khoa; port them guard va neu co",
                });
            var dealer = dto.DealerCode!.Trim(); var ptype = dto.ParamType!.Trim(); var pcode = dto.ParamCode!.Trim();
            var existed = await db.MstParams.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DealerCode == dealer && x.ParamType == ptype && x.ParamCode == pcode);
            if (existed is not null)
                return Results.Conflict(new
                {
                    error = "Mst_Param_DuplicateKey",
                    sourceHasNoSuchGuard = "nguon KHONG chan trung khoa â€” day la guard do PORT them, de bao ve chinh cac truy van khong co top 1 da neu o #675",
                    dealerCode = dealer, paramType = ptype, paramCode = pcode,
                });
            // #1072: Mst_Param_Create ghi LogLUDateTime/LogLUBy vĂ´ Ä‘iá»u kiá»‡n lĂºc táº¡o.
            db.MstParams.Add(new MstParam
            {
                OrgId = t.OrgId, DealerCode = dealer, ParamType = ptype, ParamCode = pcode,
                ParamValue = dto.ParamValue, Description = dto.Description,
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { dealerCode = dealer, paramType = ptype, paramCode = pcode, dto.ParamValue });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #688 Äá»ŒC Cáº¶P Vá» Bá»ŒC `Ser_RO_GetStatusList02_GetClaim(_WH)_New20190710` (`ZTemp.cs:2418` / `:2549`) =====
        // md5 `96baf919` (Main) Â· `21801fd8` (kho) â€” **cáº£ hai KHá»P** mĂ¡y 150, cĂ¹ng offset.
        // WS `WSCarSv.asmx.cs:10196` / `:10246` gá»i tháº³ng hai vá» bá»c nĂ y.
        // âª **HAI Báº¢N SINH ÄĂ”I KHĂC NHAU ÄĂNG á» CSDL ÄĂCH**: diff chuáº©n hoĂ¡ khoáº£ng tráº¯ng (122â†”122 dĂ²ng) chá»‰ ra
        //   tĂªn hĂ m Â· `strFunctionName` Â· `strErrorCodeDefault` Â· vĂ  `_dbMain` â†” `_dbWH`. **KhĂ´ng** khĂ¡c nghiá»‡p vá»¥.
        // đŸ“Œ Báº£n Main cĂ²n kĂ¨m **lĂ½ do nghiá»‡p vá»¥ viáº¿t ngay táº¡i chá»—**: `#region // Init: // chia sáº» lá»‹ch sá»­ sá»­a chá»¯a nĂªn`
        //   `sáº½ Ä‘á»ƒ request trĂªn Main` â‡’ giáº£i thĂ­ch vĂ¬ sao báº£n "Ä‘áº¡i lĂ½" láº¡i cháº¡y trĂªn `_dbMain` chá»© khĂ´ng `_dbDealer`.
        //   Ghi láº¡i vĂ¬ Ä‘Ă¢y lĂ  má»™t trong sá»‘ Ă­t chá»— nguá»“n **tá»± nĂ³i ra** lĂ½ do chá»n CSDL.
        //
        // đŸ”´đŸ”´ **Háº¬U Tá» PHIĂN Báº¢N Cá»¦A Vá» Bá»ŒC Lá»†CH 4 NÄ‚M SO Vá»I THĂ‚N**: vá» bá»c tĂªn `â€¦_GetClaim_WH_**New20190710**`
        //   nhÆ°ng bĂªn trong gá»i `Ser_RO_GetStatusList02_GetClaimX_**New20230220**(â€¦)`.
        //   â‡’ Äá»c tĂªn vá» bá»c mĂ  suy "Ä‘Ă¢y lĂ  báº£n 2019" lĂ  **sai 4 nÄƒm**. CĂ¹ng há» vá»›i #683/#684/#687 (tĂªn nĂ³i dá»‘i),
        //     nhÆ°ng Ä‘Ă¢y lĂ  **háº­u tá»‘ NGĂ€Y** â€” thá»© mĂ  cáº£ tĂ´i láº«n ngÆ°á»i báº£o trĂ¬ Ä‘á»u dĂ¹ng Ä‘á»ƒ Ä‘oĂ¡n báº£n nĂ o má»›i.
        // đŸ”´đŸ”´ **MĂƒ Lá»–I LĂ€ CHUá»–I THĂ”, KHĂ”NG PHáº¢I Háº°NG â€” VĂ€ 9/12 MĂƒ NHÆ¯ Váº¬Y KHĂ”NG CĂ“ TRONG DANH Má»¤C Lá»–I**:
        //     `string strErrorCodeDefault = "Ser_RO_GetStatusList02_GetClaim_WH";`  (chuá»—i thĂ´, khĂ´ng `TError.ErrCarSv.â€¦`)
        //   đŸ“Œ Äáº¿m trong `TERP.BizCarSv`: `strErrorCodeDefault = "` (chuá»—i thĂ´) = **15** site Â· `= TErrorâ€¦` = **1055** site.
        //   đŸ“Œ Láº¥y **12 mĂ£** phĂ¢n biá»‡t cá»§a 15 site Ä‘Ă³ rá»“i tra `TERP.Constants/Error.CarSv.cs`: **9 mĂ£ cĂ³ 0 hit**
        //     (`CarService_GetNetworkID` Â· `GetFileFromPathForTab` Â· `GetServerFilePath` Â·
        //      `HTCMobileTVO_GetCustomersUsedService` Â· `HTCMobileTVO_GetSerRoService` Â· `HTCMobileTVO_GetServiceReminders` Â·
        //      `Ser_RO_GetStatusList02_GetClaim` Â· `Ser_RO_GetStatusList02_GetClaim_WH` Â· `SoBaoHanhOnline_GetSerRoService`);
        //     chá»‰ **3 mĂ£** cĂ³ máº·t (`DeleteFile`, `iCIC_DmsClaimReportByTypeAndDate`, `iCIC_ListClaimByPlateNo`).
        //   â‡’ Khi hĂ m lá»—i, client nháº­n má»™t mĂ£ **khĂ´ng tra Ä‘Æ°á»£c ra thĂ´ng Ä‘iá»‡p**. VĂ  9 mĂ£ Ä‘Ă³ tá»¥ á»Ÿ Ä‘Ăºng cĂ¡c kĂªnh **má»›i/ngoáº¡i
        //     vi**: `HTCMobileTVO` (app di Ä‘á»™ng), `SoBaoHanhOnline` (sá»• báº£o hĂ nh online), helper file, `CarService`
        //     â‡’ ná»£ nĂ y **khĂ´ng ráº£i Ä‘á»u**, nĂ³ náº±m á»Ÿ pháº§n Ä‘Æ°á»£c thĂªm sau.
        app.MapGet("/api/repairorders/status-history", async (AppDbContext db, ITenantContext t,
            string? callerDealerCode, string? dealers, string? status, string? plateNo, string? frameNo,
            string? cusName, DateTime? checkInDate, DateTime? actualDeliveryDate, string? quotationNo) =>
        {
            // ===== #5864 =====
            // `FrmPartSearchInfo` (DMSCarSv, menu-live `FrmMain.cs:1082`) gá»i `SerROGetStatus02` â†’ WS
            // `Ser_RO_GetStatusList02` (`WSCarSv.asmx.cs:10124`) â†’ biz LIVE `Ser_RO_GetStatusList02_New20230220`
            // (`Service.RO.cs:498`) â€” THĂ‚N TRáº¦N, cĂ¹ng mĂ n tĂ¬m lá»‡nh sá»­a chá»¯a vá»›i `_GetClaimX` (Ä‘Ă£ port á»Ÿ #688),
            // cĂ¹ng báº£ng nhĂ£n tráº¡ng thĂ¡i `rosearch` (so khá»›p 8/8 nhĂ£n), nhÆ°ng cĂ³ Má»˜T bá»™ lá»c mĂ  `_GetClaimX` khĂ´ng
            // dĂ¹ng: `strQuotationNoList` â€” tĂ¬m theo Sá» BĂO GIĂ (chuá»—i `"=" + strQuationNo`, tá»©c khá»›p CHĂNH XĂC,
            // khĂ´ng pháº£i LIKE). Nguá»“n tá»± chuáº©n hoĂ¡: `strQuotationNoList.Replace("BG-", "")` trÆ°á»›c khi so khá»›p
            // (biá»ƒu máº«u "BG-xxxx" ngÆ°á»i dĂ¹ng gĂµ vĂ o Ă´ sá»‘ bĂ¡o giĂ¡), vĂ¬ cá»™t lÆ°u lĂ  `RONo` tráº§n, khĂ´ng cĂ³ tiá»n tá»‘.
            var normalizedQuotationNo = string.IsNullOrWhiteSpace(quotationNo) ? null : quotationNo!.Trim().Replace("BG-", "");
            // ===== #688 =====
            const string twinsDifferOnlyInTargetDatabase = "HAI BAN SINH DOI KHAC NHAU DUNG O CSDL DICH: diff chuan hoa khoang trang (122 vs 122 dong) chi ra ten ham, strFunctionName, strErrorCodeDefault va _dbMain vs _dbWH. KHONG khac nghiep vu. Ban Main con kem ly do nghiep vu viet ngay tai cho: #region // Init: // chia se lich su sua chua nen se de request tren Main => giai thich vi sao ban dai ly lai chay tren _dbMain chu khong _dbDealer";
            const string wrapperVersionSuffixIsFourYearsStale = "HAU TO PHIEN BAN CUA VO BOC LECH 4 NAM SO VOI THAN: vo boc ten â€¦_GetClaim_WH_New20190710 nhung ben trong goi Ser_RO_GetStatusList02_GetClaimX_New20230220(â€¦) => doc ten vo boc ma suy day la ban 2019 la SAI 4 NAM. Cung ho voi #683/#684/#687 (ten noi doi) nhung day la HAU TO NGAY â€” thu ma ca toi lan nguoi bao tri deu dung de doan ban nao moi";
            const string nineErrorCodesMissingFromCatalogue = "MA LOI LA CHUOI THO KHONG PHAI HANG â€” VA 9/12 MA NHU VAY KHONG CO TRONG DANH MUC LOI: strErrorCodeDefault = \"Ser_RO_GetStatusList02_GetClaim_WH\" (chuoi tho, khong TError.ErrCarSv.â€¦). Dem trong TERP.BizCarSv: strErrorCodeDefault = \" (chuoi tho) = 15 site, = TErrorâ€¦ = 1055 site. Lay 12 ma phan biet cua 15 site do roi tra TERP.Constants/Error.CarSv.cs: 9 MA CO 0 HIT (CarService_GetNetworkID, GetFileFromPathForTab, GetServerFilePath, HTCMobileTVO_GetCustomersUsedService, HTCMobileTVO_GetSerRoService, HTCMobileTVO_GetServiceReminders, Ser_RO_GetStatusList02_GetClaim, Ser_RO_GetStatusList02_GetClaim_WH, SoBaoHanhOnline_GetSerRoService); chi 3 ma co mat (DeleteFile, iCIC_DmsClaimReportByTypeAndDate, iCIC_ListClaimByPlateNo) => khi ham loi, client nhan mot ma KHONG TRA DUOC RA THONG DIEP. Va 9 ma do tu o dung cac kenh MOI/NGOAI VI (HTCMobileTVO app di dong, SoBaoHanhOnline, helper file, CarService) => no nay KHONG RAI DEU, no nam o phan duoc them sau";
            // ===== đŸ”´đŸ”´đŸ”´ #804 (TRáº¢ Ná»¢ #800) HAI Báº¢N LIVE `â€¦_GetClaimX_New20230220` KHĂC NHAU Vá»€ **PHáº M VI XE** =====
            const string measured804 = "#804 do lai bang cong thuc dung (#800): ban dai ly Service.RO.cs:1174-1718 md5 7c604765 (522 dong, 2 Raise) | ban kho :1719-2248 md5 b31b896c (509 dong, 2 Raise). Vong cu KHONG ghi md5/so dong cho ham nay nen khong co so sai can sua â€” am tinh";
            const string twoMachinesVerified804 = "BUOC 3B: Service.RO.cs 7395 dong tren CA HAI may; md5 chuan hoa vung ham tren may 150 = 7c604765 KHOP laptop";
            const string perfFixAppliedToDealerBranchOnly = "TOI UU 2024 CHI AP CHO NHANH DAI LY: ban dai ly da COMMENT tron khoi dung #tbl_car voi ghi chu nguyen van (giu ca loi chinh ta) -- 20240509. ToanNH. Bo bang #tbl_car do cac thong tin dda duoc chup theo bao gia. Cache #tbl_car gay cham -- va chuyen sang inner join Ser_Car car. Ban KHO VAN dung #tbl_car va INNER JOIN #tbl_car => man tra lenh sua chua phia kho VAN CHAM";
            const string scopeChangedNotJustPerformance = "KHONG CHI LA HIEU NANG (#410 dieu kien chuyen tu WHERE sang JOIN = DOI NGHIEP VU): #tbl_car loc sc.DealerCode theo DANH SACH dai ly nguoi dung duoc xem (zzzzClauseWhere_sc_strDealerCodeList); ban moi thay bang dieu kien tren JOIN on ro.CarID=car.CarID and ro.CusID=car.CusID and ro.DealerCode=car.DealerCode => XE PHAI CUNG DAI LY VOI LENH SUA CHUA. Xe cua dai ly A ma RO lap o dai ly B (xe vang lai sua noi khac) thi ban DAI LY ROI MAT DONG, con ban KHO van giu neu ca hai nam trong danh sach";
            const string scopeClaimIsBounded = "DA KIEM TRUOC KHI KET LUAN: bo loc dai ly KHONG bien mat â€” no chuyen tu #tbl_car sang dieu kien JOIN. Vi the day la DOI NGU NGHIA pham vi, KHONG phai mat loc hoan toan";
            const string eightVariantsInFamily = "ho nay co TAM ban: 2 than LIVE (X_New20230220 + X_WH_New20230220, Service.RO.cs) + 2 vo boc LIVE (_GetClaim_New20190710, _GetClaim_WH_New20190710) + 4 ban CHET (_GetClaim, _GetClaim_WH, _GetClaimX, _GetClaimX_New20210622)";
            const string liveWrappersLiveInZTemp = "CA HAI vo boc LIVE nam trong BizCarSv.ZTemp.cs (:2418 va :2549) â€” ke ca duong WEB. Lan thu BA cua khuon code-live-trong-ZTemp (sau #794 Ser_RO_Create tablet, #796 Ser_ReceptionF_Reception tablet+ClientService) va la lan DAU khuon nay cham duong WEB => khuon RONG HON gia thiet ban dau (khong chi tablet)";
            const string dealerBranchOnlyHasWsMainFlag = "ban dai ly co bool bIsWSMain = string.Equals(_strConfig_FlagIsWSMain, TConst.Flag.Yes); ban kho KHONG co dong nay";
            var caller = (callerDealerCode ?? "").Trim().ToUpperInvariant();

            _ = (twinsDifferOnlyInTargetDatabase, wrapperVersionSuffixIsFourYearsStale, nineErrorCodesMissingFromCatalogue,
                 measured804, twoMachinesVerified804, perfFixAppliedToDealerBranchOnly, scopeChangedNotJustPerformance,
                 scopeClaimIsBounded, eightVariantsInFamily, liveWrappersLiveInZTemp, dealerBranchOnlyHasWsMainFlag);
            var qy = db.RepairOrders.Where(r => r.OrgId == t.OrgId);
            var dealerList = (dealers ?? "").Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).ToList();
            if (dealerList.Count > 0) qy = qy.Where(r => r.DealerCode != null && dealerList.Contains(r.DealerCode));
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(r => r.Status == status);
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(r => r.LicensePlate.Contains(plateNo!.ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(frameNo)) qy = qy.Where(r => r.Vin != null && r.Vin.Contains(frameNo!.ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(cusName)) qy = qy.Where(r => r.CusName != null && r.CusName.Contains(cusName!));
            if (normalizedQuotationNo is not null) qy = qy.Where(r => r.RONo == normalizedQuotationNo);   // #5864
            if (checkInDate.HasValue)
            {
                var d0 = checkInDate.Value.Date; var d1 = d0.AddDays(1);
                qy = qy.Where(r => r.CheckInDate != null && r.CheckInDate >= d0 && r.CheckInDate < d1);
            }

            if (actualDeliveryDate.HasValue)
            {
                var a0 = actualDeliveryDate.Value.Date; var a1 = a0.AddDays(1);
                qy = qy.Where(r => r.ActualDeliveryDate != null && r.ActualDeliveryDate >= a0 && r.ActualDeliveryDate < a1);
            }

            // TOP 500 + sáº¯p theo ngĂ y tiáº¿p nháº­n GIáº¢M Dáº¦N â€” Ä‘Ăºng vá»‹ trĂ­ cá»§a nguá»“n: cáº¯t TRÆ¯á»C khi ghĂ©p dá»¯ liá»‡u.
            var rows = await qy.OrderByDescending(r => r.CheckInDate).Take(500).AsNoTracking().ToListAsync();

            // ===== đŸ”´ #301 Báº¢N CHá»¤P TRĂN Lá»†NH, MASTER CHá»ˆ LĂ€ Dá»° PHĂ’NG =====
            // Nguá»“n tráº£ **má»i** cá»™t khĂ¡ch/xe qua `isnull(ro.X, <master>.X)` â‡’ lá»‡nh giá»¯ dá»¯ liá»‡u **táº¡i thá»i Ä‘iá»ƒm
            //   tiáº¿p nháº­n**; sá»­a há»“ sÆ¡ khĂ¡ch/xe hĂ´m nay KHĂ”NG Ä‘Æ°á»£c lĂ m Ä‘á»•i lá»‡nh cÅ©. Port cÅ© Ä‘á»c tháº³ng cá»™t lá»‡nh
            //   â‡’ lá»‡nh nĂ o chÆ°a chá»¥p thĂ¬ ra rá»—ng, vĂ  khĂ´ng cĂ³ Ä‘Æ°á»ng láº¥y dá»± phĂ²ng.
            // â ï¸ Thá»© tá»± dá»± phĂ²ng cá»§a nguá»“n **KHĂ”NG Ä‘á»‘i xá»©ng** â€” pháº£i chĂ©p Ä‘Ăºng, Ä‘á»«ng "chuáº©n hoĂ¡":
            //     CusName   : ro.CusName   â†’ cus.**ContName** â†’ cus.CusName      (ngÆ°á»i liĂªn há»‡ Äá»¨NG TRÆ¯á»C)
            //     CusAddress: ro.CusAddressâ†’ cus.**Address**  â†’ cus.ContAddress  (Ä‘á»‹a chá»‰ KH Ä‘á»©ng trÆ°á»›c â€” NGÆ¯á»¢C Láº I)
            //     CusTel    : ro.CusTel    â†’ cus.Tel          â†’ cus.ContTel
            //     CusMobile : ro.CusMobile â†’ cus.Mobile       â†’ cus.ContMobile
            //     CusTaxCode: ro.CusTaxCodeâ†’ cus.TaxCode                          (chá»‰ HAI cáº¥p)
            // â ï¸ `OwnerName = cus.CusName` láº¥y THáº²NG, khĂ´ng dá»± phĂ²ng: Ä‘Ă³ lĂ  **chá»§ xe**, khĂ¡c `CusName` (ngÆ°á»i mang xe Ä‘áº¿n).
            var cusIds = rows.Select(r => r.CusID).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            var vins = rows.Select(r => r.Vin).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            var cusMap = cusIds.Count == 0 ? new Dictionary<string, ServiceCustomer>()
                : (await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && cusIds.Contains(c.CusCode)).AsNoTracking().ToListAsync())
                    .GroupBy(c => c.CusCode).ToDictionary(g => g.Key, g => g.First());
            // â ï¸ Xáº¤P Xá»ˆ ÄĂƒ KHAI: nguá»“n ghĂ©p xe theo `ro.CarID = car.CarID`; MiniHTC chÆ°a cĂ³ `CarID` trĂªn lá»‡nh nĂªn
            //   ghĂ©p theo sá»‘ khung. TrĂ¹ng khung trong cĂ¹ng Ä‘áº¡i lĂ½ lĂ  báº¥t thÆ°á»ng â‡’ cháº¥p nháº­n Ä‘Æ°á»£c, nhÆ°ng ghi rĂµ.
            var carMap = vins.Count == 0 ? new Dictionary<string, ServiceCar>()
                : (await db.ServiceCars.Where(c => c.OrgId == t.OrgId && vins.Contains(c.FrameNo)).AsNoTracking().ToListAsync())
                    .GroupBy(c => c.FrameNo).ToDictionary(g => g.Key, g => g.First());

            static string? Co(params string?[] vs) { foreach (var v in vs) if (!string.IsNullOrWhiteSpace(v)) return v; return null; }

            const string MASK = "******";
            var items = rows.Select(r =>
            {
                var own = caller.Length > 0 && string.Equals(r.DealerCode, caller, StringComparison.OrdinalIgnoreCase);
                var cus = r.CusID is not null && cusMap.TryGetValue(r.CusID, out var c0) ? c0 : null;
                var car = r.Vin is not null && carMap.TryGetValue(r.Vin, out var v0) ? v0 : null;
                return new
                {
                    r.RONo,
                    roRONo = "BG-" + r.RONo,                                  // tiá»n tá»‘ BĂO GIĂ â€” KHĂ”NG che
                    normalizedRONo = own ? "LS-" + r.RONo : MASK,             // tiá»n tá»‘ Lá»†NH Sá»¬A CHá»®A â€” CHE náº¿u khĂ¡c Ä‘áº¡i lĂ½
                    normalizedCreator = own ? r.Creator : MASK,
                    r.DealerCode, r.Status,
                    statusName = RoStatusDisplayName(r.Status),   // #284 nhĂ£n hiá»ƒn thá»‹ cá»§a nguá»“n
                    r.CheckInDate, r.ActualDeliveryDate,
                    isOwnDealer = own,
                    // #320 Â§12: 27 cá»™t má»›i cĂ³ máº·t á»Ÿ Cáº¢ GET láº«n POST
                    r.AdvisoryCode, r.AdvisoryPhone, r.CarID, r.CarWashRequested, r.CusTypeID, r.DlrPDIReqNo,
                    r.EngineerID, r.FlagOnlyPoint, r.FlagPause, r.IDCardNo, r.InsNo, r.InsuranceDeductible,
                    r.InvoiceBy, r.LevelOfInspection, r.ModifyBy, r.ModifyDate, r.PayByCard, r.PlanedDuration,
                    r.ReminderMaintanceDate, r.ReminderMaintanceKm, r.ServiceStatus, r.TermsOfRepair,
                    r.UseSHPart, r.WorkDoneSoon, r.CreatedBy, r.LogLUBy, r.LogLUDateTime,

                    // --- #301: chuá»—i dá»± phĂ²ng ÄĂNG THá»¨ Tá»° NGUá»’N ---
                    r.CusID,
                    ownerName = cus?.CusName,                                        // CHá»¦ XE (khĂ´ng dá»± phĂ²ng)
                    cusName = Co(r.CusName, cus?.ContName, cus?.CusName),            // ngÆ°á»i MANG XE Äáº¾N
                    cusAddress = Co(r.CusAddress, cus?.Address, cus?.ContAddress),
                    cusTel = Co(r.CusTel, cus?.Tel, cus?.ContTel),
                    cusMobile = Co(r.CusMobile, cus?.Mobile, cus?.ContMobile),
                    cusTaxCode = Co(r.CusTaxCode, cus?.TaxCode),
                    modelID = Co(r.ModelID, car?.ModelCode),
                    licensePlate = Co(r.LicensePlate, car?.PlateNo),
                    frameNo = Co(r.Vin, car?.FrameNo),
                    vin = Co(r.Vin, car?.FrameNo),
                    engineNo = Co(r.EngineNo, car?.EngineNo),
                    colorCode = Co(r.ColorCode, car?.ColorCode),
                    tradeMarkCode = Co(r.TradeMarkCode, car?.TradeMark),
                    r.BatteryNo, r.SerialNo,
                    warrantyRegistrationDate = r.WarrantyRegistrationDate ?? car?.WarrantyRegistrationDate,
                    warrantyExpiresDate = r.WarrantyExpiresDate,
                    r.WarrantyKM,

                    // đŸ”´ #301 KHĂ”NG NHáº¤T QUĂN Cá»¦A NGUá»’N, giá»¯ nguyĂªn + khai bĂ¡o:
                    //   `TradeMarkNameModel = tm.TradeMarkName + ' - ' + mdl.ModelName` ghĂ©p tá»« **hiá»‡u/dĂ²ng cá»§a XE**
                    //   (`tm`/`mdl` join theo `car`), **bá» qua** báº£n chá»¥p `ro.TradeMarkCode`/`ro.ModelID` mĂ  chĂ­nh
                    //   truy váº¥n Ä‘Ă³ vá»«a Æ°u tiĂªn á»Ÿ cĂ¡c cá»™t `isnull(...)` bĂªn trĂªn. NĂªn cá»™t ghĂ©p cĂ³ thá»ƒ mĂ¢u thuáº«n vá»›i
                    //   hai cá»™t thĂ nh pháº§n. ThĂªm ná»¯a: nguá»“n ná»‘i báº±ng `+` nĂªn **má»™t váº¿ NULL â‡’ Cáº¢ CHUá»–I NULL**.
                    r.TrademarkNameModel,
                    trademarkNameModelNote = "Nguá»“n ghĂ©p tá»« hiá»‡u/dĂ²ng cá»§a XE, bá» qua báº£n chá»¥p trĂªn lá»‡nh; + vá»›i NULL â‡’ NULL.",
                };
            }).ToList();

            return Results.Ok(new
            {
                callerDealerCode = caller.Length == 0 ? null : caller,
                note = "Sá»‘ lá»‡nh (LS-) vĂ  ngÆ°á»i láº­p bá»‹ che ****** khi lá»‡nh thuá»™c Ä‘áº¡i lĂ½ KHĂC Ä‘áº¡i lĂ½ gá»i; tiá»n tá»‘ BG- khĂ´ng che.",
                quotationNoFilterNote = "#5864: quotationNo khop CHINH XAC (khong LIKE) voi RONo sau khi tu dong bo 'BG-' - dung cho FrmPartSearchInfo (SerROGetStatus02).",
                // #284: nguá»“n DMSCarSv gá»™p biá»ƒn sá»‘ thĂ nh Má»˜T chuá»—i ngÄƒn báº±ng dáº¥u pháº©y (STUFF â€¦ FOR XML PATH).
                // #301: biá»ƒn sá»‘ cÅ©ng pháº£i qua dá»± phĂ²ng, náº¿u khĂ´ng lá»‡nh chÆ°a chá»¥p sáº½ máº¥t khá»i danh sĂ¡ch nĂ y.
                plateNoList = string.Join(",", rows
                    .Select(r => Co(r.LicensePlate, r.Vin is not null && carMap.TryGetValue(r.Vin, out var cc) ? cc.PlateNo : null))
                    .Where(p => !string.IsNullOrWhiteSpace(p)).Distinct()),
                count = items.Count, items,
            });
        }).RequireAuthorization();


        // ===== #5902 TĂ¬m lá»‡nh sá»­a chá»¯a theo tráº¡ng thĂ¡i (Ser_RO_GetStatusList â€” port 1:1 FrmServiceStatus) =====
        // KHĂC `Ser_RO_GetStatusList02` (#688/#5864, Ä‘Ă£ port á»Ÿ /status-history phĂ­a trĂªn) â€” hai hĂ m sinh Ä‘Ă´i tĂªn
        // gáº§n giá»‘ng nhÆ°ng KHĂ”NG CĂ™NG MĂ€N: Nguá»“n `SerROService.SerROGetStatus` (DbServices/SerROService.cs:336)
        // â†’ WS `Ser_RO_GetStatusList` (LIVE: HTCWSCarSv/WSCarSv.asmx.cs:10189 (web) +
        // TERP.WSCarSv/App_Code/WSCarSv.cs:15295 (Ä‘áº¡i lĂ½); 0 hit á»Ÿ WSCarSvTab.asmx.cs â€” KHĂ”NG cĂ³ trĂªn tablet)
        // â†’ biz `BizCarSv.Service01.cs:579`.
        // đŸ”´đŸ”´ GIá»® NGUYĂN BUG NGUá»’N (luáº­t port 1:1, khĂ´ng tá»± sá»­a hĂ nh vi): `FrmServiceStatus.GetStringStatus()`
        //   ná»‘i nhiá»u mĂ£ tráº¡ng thĂ¡i Ä‘Ă£ tick báº±ng `Util.StretchListString` â€” ná»‘i báº±ng Dáº¤U PHáº¨Y (","). NhÆ°ng biz lá»c
        //   báº±ng `SqlUtils.BuildClauseConditionList("and", "ro.Status", strStatusList, "|")` â€” SPLIT theo Dáº¤U Gáº CH
        //   Äá»¨NG ("|"), KHĂ”NG PHáº¢I PHáº¨Y. Tick ÄĂNG 1 Ă´ â‡’ chuá»—i khĂ´ng cĂ³ pháº©y â‡’ lá»c Ä‘Ăºng 1 mĂ£, cháº¡y Ä‘Ăºng. Tick
        //   NHIá»€U Ă´ (vĂ­ dá»¥ "Chá» sá»­a"+"Äang sá»­a" â‡’ "CRE,PRT,HRO,INGA") â‡’ KHĂ”NG cĂ³ "|" â‡’ Split tráº£ nguyĂªn chuá»—i lĂ m
        //   Má»˜T pháº§n tá»­ â‡’ SQL sinh `ro.Status in (N'CRE,PRT,HRO,INGA')` â€” so khá»›p literal khĂ´ng tá»“n táº¡i â‡’ **Káº¾T QUáº¢
        //   LUĂ”N Rá»–NG khi tick â‰¥2 Ă´**. Port giá»¯ Ä‘Ăºng hĂ nh vi nĂ y.
        // INNER JOIN Ä‘Ăºng nguá»“n (KHĂC #301 fallback cá»§a /status-history): nguá»“n `inner join ser_Customer`/`ser_car`
        // â‡’ loáº¡i RO mĂ  khĂ¡ch hoáº·c xe khĂ´ng cĂ²n tá»“n táº¡i, khĂ´ng cĂ³ Ä‘Æ°á»ng dá»± phĂ²ng `isnull(...)`.
        app.MapGet("/api/repairorders/status-list", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? statusList, string? plateNoPattern, string? frameNoPattern, string? quotationNo,
            DateTime? checkInDateFrom, DateTime? checkInDateTo) =>
        {
            var dealers = (dealerCodeList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).ToList();
            var qy = db.RepairOrders.Where(r => r.OrgId == t.OrgId);
            if (dealers.Count > 0) qy = qy.Where(r => r.DealerCode != null && dealers.Contains(r.DealerCode));

            // #5902 giá»¯ bug nguá»“n: statusList chá»‰ lá»c ÄĂNG khi pháº§n tá»­ phĂ¢n tĂ¡ch báº±ng "|"; chuá»—i ná»‘i báº±ng pháº©y mĂ 
            // khĂ´ng cĂ³ "|" bá»‹ coi lĂ  Má»˜T literal duy nháº¥t â‡’ khĂ´ng khá»›p hĂ ng nĂ o (xem chĂº thĂ­ch phĂ­a trĂªn).
            if (!string.IsNullOrWhiteSpace(statusList))
            {
                var codes = statusList.Split('|').Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).ToList();
                if (codes.Count > 0) qy = qy.Where(r => codes.Contains(r.Status));
            }
            if (!string.IsNullOrWhiteSpace(plateNoPattern)) qy = qy.Where(r => r.LicensePlate.Contains(plateNoPattern!.ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(frameNoPattern)) qy = qy.Where(r => r.Vin != null && r.Vin.Contains(frameNoPattern!.ToUpperInvariant()));
            var normalizedQuotationNo = string.IsNullOrWhiteSpace(quotationNo) ? null : quotationNo!.Trim().Replace("BG-", "");
            if (normalizedQuotationNo is not null) qy = qy.Where(r => r.RONo == normalizedQuotationNo);
            if (checkInDateFrom.HasValue) { var d0 = checkInDateFrom.Value.Date; qy = qy.Where(r => r.CheckInDate != null && r.CheckInDate >= d0); }
            if (checkInDateTo.HasValue) { var d1 = checkInDateTo.Value.Date.AddDays(1); qy = qy.Where(r => r.CheckInDate != null && r.CheckInDate < d1); }

            // Nguá»“n: TOP 500 + order by CheckInDate desc (k1), rá»“i order láº¡i láº§n cuá»‘i (k3) theo cĂ¹ng chiá»u.
            var rows = await qy.OrderByDescending(r => r.CheckInDate).Take(500).AsNoTracking().ToListAsync();

            var cusIds = rows.Select(r => r.CusID).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            var vins = rows.Select(r => r.Vin).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            var cusMap = cusIds.Count == 0 ? new Dictionary<string, ServiceCustomer>()
                : (await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && cusIds.Contains(c.CusCode)).AsNoTracking().ToListAsync())
                    .GroupBy(c => c.CusCode).ToDictionary(g => g.Key, g => g.First());
            var carMap = vins.Count == 0 ? new Dictionary<string, ServiceCar>()
                : (await db.ServiceCars.Where(c => c.OrgId == t.OrgId && vins.Contains(c.FrameNo)).AsNoTracking().ToListAsync())
                    .GroupBy(c => c.FrameNo).ToDictionary(g => g.Key, g => g.First());

            var items = rows
                .Where(r => r.CusID is not null && cusMap.ContainsKey(r.CusID) && r.Vin is not null && carMap.ContainsKey(r.Vin))
                .Select(r =>
                {
                    var cus = cusMap[r.CusID!];
                    var car = carMap[r.Vin!];
                    return new
                    {
                        r.RONo,
                        roRONo = "BG-" + r.RONo,
                        r.DealerCode, r.Status,
                        statusName = RoStatusDisplayName(r.Status),
                        r.CheckInDate,
                        cusName = cus.CusName, plateNo = car.PlateNo, frameNo = car.FrameNo,
                        modelID = car.ModelCode, colorCode = car.ColorCode, tradeMarkCode = car.TradeMark,
                        // #5902 ÄÆ¡n-giáº£n-hoĂ¡-cĂ³-chá»§-Ä‘Ă­ch: nguá»“n ghĂ©p `TradeMarkName + ' - ' + ModelName` tá»« báº£ng
                        // danh má»¥c hiá»‡u xe/dĂ²ng xe; Mini chÆ°a cĂ³ báº£ng tĂªn Ä‘áº§y Ä‘á»§ cho hai danh má»¥c nĂ y á»Ÿ ServiceCar,
                        // tráº£ tháº³ng mĂ£ hiá»‡u xe thay cho chuá»—i ghĂ©p tĂªn.
                        tradeMarkNameModel = car.TradeMark,
                    };
                }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                statusListBugNote = "#5902: FrmServiceStatus noi nhieu ma da tick bang PHAY (Util.StretchListString) nhung bien SqlUtils.BuildClauseConditionList split theo '|' => tick >=2 o luon ra RONG. Giu nguyen bug nguon, khong tu sua.",
                innerJoinNote = "Nguon inner join ser_Customer + ser_car (khong fallback nhu #301 cua /status-history) => RO thieu khach hoac xe trong Mini se bi loai khoi ket qua.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/repairorders/statuses", () => Results.Ok(new
        {
            flow = _roFlow,
            statuses = roStatusSourceCodes.Select(kv => new { status = kv.Key, sourceCode = kv.Value }),
            stage4Search = roStage4Search.Select(kv => new { group = kv.Key, statuses = kv.Value }),
            completed = roCompletedStatuses
        })).RequireAuthorization();


        // #933 Â§12: Ser_RO_Search (LIVE, Service01.cs:1772) co 3 bo loc port cu THIEU: DealerCode (danh sach), khoang
        // CheckInDate (From/To), va FrameNo (VIN) â€” chi co Status/PlateNo/stage-nhom o day truoc lan vien nay.
        app.MapGet("/api/repairorders", async (AppDbContext db, ITenantContext t, string? status, string? plate, string? stage,
            string? dealerCode, DateTime? checkInDateFrom, DateTime? checkInDateTo, string? frameNo) =>
        {
            var q = db.RepairOrders.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) { var stRo = RoCode(status); q = q.Where(r => r.Status == stRo); }
            // Lá»c theo NHĂ“M tráº¡ng thĂ¡i tĂ¬m kiáº¿m cá»§a nguá»“n (Wait4Repair/Repairing/Repaired/Finished/Cancel).
            if (!string.IsNullOrWhiteSpace(stage) && roStage4Search.TryGetValue(stage, out var stageStatuses))
                q = q.Where(r => stageStatuses.Contains(r.Status));
            if (!string.IsNullOrWhiteSpace(plate)) q = q.Where(r => r.LicensePlate.Contains(plate.ToUpper()));
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(r => r.DealerCode == dealerCode);
            if (checkInDateFrom.HasValue) q = q.Where(r => r.CheckInDate >= checkInDateFrom.Value);
            if (checkInDateTo.HasValue) q = q.Where(r => r.CheckInDate <= checkInDateTo.Value);
            if (!string.IsNullOrWhiteSpace(frameNo)) q = q.Where(r => r.Vin != null && r.Vin.Contains(frameNo.Trim().ToUpper()));
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.RONo, r.LicensePlate, r.Vin, r.CusName, r.Km, r.CheckInDate, r.PlanedDeliveryDate, r.CusWaiting, r.Status, r.RejectNote,
                r.CusAddress, r.CusTel, r.CusTaxCode, r.ModelID, r.IsReRepair, r.ROType,   // #343 Â§12
                // #266 Â§12: 10 cá»™t tháº» há»™i viĂªn / Ä‘iá»ƒm
                r.FlagCardExist, r.FlagIsDLQuery, r.Creator,   // #283 Â§12
                r.CardNoInv, r.CardTypeInv, r.CardTypeExpectInv,
                r.PointEndInv, r.PointRankTotalInv, r.PointConsumptionPrm,
                r.MemberNo, r.PointVoucher,
                services = db.RoServiceItems.Count(s => s.OrgId == t.OrgId && s.RoId == r.Id),
                parts = db.RoPartItems.Count(p => p.OrgId == t.OrgId && p.RoId == r.Id),
                total = db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == r.Id).Sum(s => (decimal?)s.Amount) ?? 0
                      + (db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == r.Id).Sum(p => (decimal?)(p.NeedQty * p.UnitPrice)) ?? 0)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #967 `Ser_RO_GetForTab` (LIVE qua `WSCarSvTab`, `BizCarSv.Tab.cs:27`, thĂ¢n tháº­t `Ser_RO_GetX`
        //   `:575-1090`) â€” TRA Cá»¨U Lá»†NH Sá»¬A NHIá»€U TIĂU CHĂ + PHĂ‚N TRANG KIá»‚U TABLET, CHÆ¯A CĂ“ =====
        // PhĂ¡t hiá»‡n qua #408 trĂªn `BizCarSv.Tab.cs`. KHĂC háº³n `GET /api/repairorders` á»Ÿ trĂªn (lá»c Ä‘Æ¡n giáº£n, khĂ´ng
        //   phĂ¢n trang kiá»ƒu chá»‰ sá»‘ dĂ²ng): hĂ m nĂ y dá»±ng báº£ng táº¡m `#tbl_Ser_RO_Filter_Draft` (Lá»ŒC trÆ°á»›c, Ä‘Ă¡nh sá»‘ thá»©
        //   tá»± `MyIdxSeq`), tráº£ `MyCount` (tá»•ng sá»‘ dĂ²ng khá»›p) rá»“i Cáº®T TRANG theo `[RecordStart, RecordStart+
        //   RecordCount-1]` â€” Ä‘Ăºng kiá»ƒu phĂ¢n trang "cuá»™n thĂªm" cá»§a app di Ä‘á»™ng.
        // đŸ”´ `strQuotationNoList` lĂ  THAM Sá» CHáº¾T: má»‡nh Ä‘á» lá»c theo nĂ³ bá»‹ comment á»Ÿ Cáº¢ HAI chá»— (khai bĂ¡o láº«n
        //   `Replace`) â€” nháº­n vĂ o cho cĂ³, khĂ´ng lá»c Ä‘Æ°á»£c gĂ¬. Giá»¯ tham sá»‘ trong DTO cho tÆ°Æ¡ng thĂ­ch, khĂ´ng lá»c.
        // đŸ”´ `strFlagHasAW`: `"0"` = CHá»ˆ láº¥y RO CHÆ¯A cĂ³ phĂ¢n cĂ´ng viá»‡c (`Ser_AssignmentWork`); `"1"` = CHá»ˆ láº¥y RO
        //   ÄĂƒ cĂ³; giĂ¡ trá»‹ khĂ¡c/rá»—ng = khĂ´ng lá»c theo trá»¥c nĂ y.
        // âª Nguá»“n tráº£ thĂªm nhiá»u cá»™t phá»¥ (tĂªn NV/SÄT ngÆ°á»i táº¡o, tĂªn khoang/KTV phĂ¢n cĂ´ng, báº£o hiá»ƒm xe, lá»‹ch sá»­
        //   ngĂ y giao dá»± kiáº¿n, StockOutOrderID) â€” MiniHTC chÆ°a mĂ´ hĂ¬nh hoĂ¡ Ä‘á»§ cĂ¡c báº£ng phá»¥ Ä‘Ă³ á»Ÿ táº§ng RO-search; giá»¯
        //   ná»£, tráº£ cá» `extraColumnsNotModelledYet` Ä‘á»ƒ khĂ´ng ai tÆ°á»Ÿng Ä‘Ă£ Ä‘á»§ ngang nguá»“n.
        app.MapGet("/api/repairorders/search-tab", async (AppDbContext db, ITenantContext t,
            int? recordStart, int? recordCount,
            string? dealerCodes, string? frameNos, string? plateNos, string? cusIds, string? cusNames,
            string? creators, string? roNos, string? quotationNos, string? statuses, string? flagHasAW,
            bool? includeServices, bool? includeParts) =>
        {
            static List<string> ParseList(string? s) => (s ?? "").Split(new[] { ',', '|' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.ToUpperInvariant()).Distinct().ToList();

            var dealerList = ParseList(dealerCodes);
            var frameList = ParseList(frameNos);
            var plateList = ParseList(plateNos);
            var cusIdList = ParseList(cusIds);
            var cusNameList = ParseList(cusNames);
            var creatorList = ParseList(creators);
            var roNoList = ParseList(roNos);
            var statusList = ParseList(statuses);

            var start = recordStart is >= 0 ? recordStart.Value : 0;
            var count = recordCount is > 0 and <= 500 ? recordCount!.Value : 100;

            var q = db.RepairOrders.Where(r => r.OrgId == t.OrgId
                && (dealerList.Count == 0 || dealerList.Contains(r.DealerCode!))
                && (frameList.Count == 0 || (r.Vin != null && frameList.Contains(r.Vin)))
                && (plateList.Count == 0 || plateList.Contains(r.LicensePlate))
                && (cusIdList.Count == 0 || (r.CusID != null && cusIdList.Contains(r.CusID)))
                && (creatorList.Count == 0 || (r.Creator != null && creatorList.Contains(r.Creator)))
                && (roNoList.Count == 0 || roNoList.Contains(r.RONo))
                && (statusList.Count == 0 || statusList.Contains(r.Status)));
            // CusName lá»c trĂªn báº£ng khĂ¡ch (cus.CusName cá»§a nguá»“n), khĂ´ng pháº£i báº£n chá»¥p trĂªn RO â€” cáº§n join riĂªng.
            if (cusNameList.Count > 0)
            {
                var cusCodesMatchingName = await db.ServiceCustomers.Where(c => t.OrgId == c.OrgId && cusNameList.Any(n => c.CusName.ToUpper().Contains(n))).Select(c => c.CusCode).ToListAsync();
                q = q.Where(r => r.CusID != null && cusCodesMatchingName.Contains(r.CusID));
            }
            if (flagHasAW == "0") q = q.Where(r => !db.SerAssignmentWorks.Any(a => a.OrgId == t.OrgId && a.RONo == r.RONo));
            else if (flagHasAW == "1") q = q.Where(r => db.SerAssignmentWorks.Any(a => a.OrgId == t.OrgId && a.RONo == r.RONo));

            var totalCount = await q.CountAsync();
            var page = await q.OrderBy(r => r.RONo).Skip(start).Take(count).AsNoTracking().ToListAsync();

            var cusCodes = page.Where(r => r.CusID != null).Select(r => r.CusID!).Distinct().ToList();
            var cusById = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && cusCodes.Contains(c.CusCode)).ToDictionaryAsync(c => c.CusCode);
            var carIds = page.Where(r => r.CarID != null).Select(r => r.CarID!).Distinct().ToList();
            var carsByCarId = (await db.ServiceCars.Where(c => c.OrgId == t.OrgId && c.CarID != null && carIds.Contains(c.CarID!)).AsNoTracking().ToListAsync())
                .GroupBy(c => c.CarID!).ToDictionary(g => g.Key, g => g.First());
            var modelCodes = carsByCarId.Values.Where(c => c.ModelCode != null).Select(c => c.ModelCode!).Distinct().ToList();
            var modelsByCode = await db.ServiceModels.Where(m => m.OrgId == t.OrgId && modelCodes.Contains(m.ModelCode)).ToDictionaryAsync(m => m.ModelCode);
            var tmCodes = carsByCarId.Values.Where(c => c.TradeMark != null).Select(c => c.TradeMark!).Distinct().ToList();
            var tmByCode = await db.ServiceTradeMarks.Where(tm => tm.OrgId == t.OrgId && tmCodes.Contains(tm.TradeMarkCode)).ToDictionaryAsync(tm => tm.TradeMarkCode);
            // #970c: nguá»“n ná»‘i sys_user theo Creator Ä‘á»ƒ láº¥y tĂªn NV láº­p lá»‡nh â€” dĂ¹ng láº¡i cá»™t UserName Ä‘Ă£ cĂ³, khĂ´ng cáº§n Â§12.
            var creatorCodes = page.Where(r => r.Creator != null).Select(r => r.Creator!).Distinct().ToList();
            var creatorByCode = await db.SysUsers.Where(u => u.OrgId == t.OrgId && creatorCodes.Contains(u.UserCode)).ToDictionaryAsync(u => u.UserCode);

            var roIds = page.Select(r => r.Id).ToList();
            List<RoServiceItem>? svcRows = null;
            Dictionary<long, string?>? firstEngineerBySvcId = null;
            Dictionary<string, ServiceEngineer>? engineersByNo = null;
            Dictionary<string, GroupRepair>? groupsByCode = null;
            if (includeServices == true)
            {
                svcRows = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && roIds.Contains(s.RoId)).AsNoTracking().ToListAsync();
                var svcIds = svcRows.Select(s => s.Id).ToList();
                // #970: nguá»“n láº¥y `min(EngineerID)` má»—i háº¡ng má»¥c qua Ser_ROServiceItemsEngineer â€” KTV "Ä‘áº¡i diá»‡n" Ä‘áº§u tiĂªn.
                firstEngineerBySvcId = (await db.RoServiceItemEngineers.Where(e => e.OrgId == t.OrgId && svcIds.Contains(e.RoServiceItemId)).AsNoTracking().ToListAsync())
                    .GroupBy(e => e.RoServiceItemId).ToDictionary(g => g.Key, g => (string?)g.Select(e => e.EngineerNo).OrderBy(x => x).First());
                var engNos = firstEngineerBySvcId.Values.Where(x => x != null).Select(x => x!).Distinct().ToList();
                engineersByNo = await db.ServiceEngineers.Where(e => e.OrgId == t.OrgId && engNos.Contains(e.EngineerNo)).ToDictionaryAsync(e => e.EngineerNo);
                var grpCodes = engineersByNo.Values.Where(e => e.GroupRID != null).Select(e => e.GroupRID!.Value).Distinct().ToList();
                groupsByCode = await db.GroupRepairs.Where(g => g.OrgId == t.OrgId && grpCodes.Contains(g.Id)).ToDictionaryAsync(g => g.GroupRNo);
            }
            var servicesByRo = includeServices == true
                ? svcRows!.GroupBy(s => s.RoId).ToDictionary(g => g.Key, g => (object)g.Select(s =>
                {
                    var engNo = firstEngineerBySvcId!.TryGetValue(s.Id, out var e0) ? e0 : null;
                    var eng = engNo != null && engineersByNo!.TryGetValue(engNo, out var e1) ? e1 : null;
                    var grp = eng?.GroupRID != null ? groupsByCode!.Values.FirstOrDefault(g1 => g1.Id == eng.GroupRID) : null;
                    return new
                    {
                        s.SerCode, s.SerName, s.ActManHour, s.Factor, s.Price, s.Vat, s.ExpenseType, s.InsurancePrice,
                        s.CamID, s.CamMarketingNo, s.FlagAccrual, s.Status,   // #969
                        s.Note, s.Remark,   // #972
                        engineerNo = eng?.EngineerNo, engineerName = eng?.EngineerName, groupRName = grp?.GroupRName,   // #970
                    };
                }).ToList())
                : null;
            var partsByRo = includeParts == true
                ? (await db.RoPartItems.Where(p => p.OrgId == t.OrgId && roIds.Contains(p.RoId)).AsNoTracking().ToListAsync())
                    .GroupBy(p => p.RoId).ToDictionary(g => g.Key, g => (object)g.Select(p => new
                    { p.PartCode, p.PartName, p.NeedQty, p.UnitPrice, p.Factor, p.Vat, p.Note, p.Remark,   // #972
                      p.CamID, p.CamMarketingNo, p.FlagAccrual }).ToList())   // #969
                : null;

            // #970: bá»• sung ba báº£ng phá»¥ Cáº¤P Lá»†NH mĂ  nguá»“n cĂ³ nhÆ°ng #967 Ä‘á»ƒ trá»‘ng â€” báº£o hiá»ƒm xe, tĂªn khoang, tĂªn KTV Ä‘iá»u phá»‘i.
            var insNos = page.Where(r => r.InsNo != null).Select(r => r.InsNo!).Distinct().ToList();
            var insByNo = await db.SerInsurances.Where(i => t.OrgId == i.OrgId && insNos.Contains(i.InsNo)).ToDictionaryAsync(i => i.InsNo);
            var cavityIds = page.Where(r => r.CavityID != null).Select(r => r.CavityID!).Distinct().ToList();
            var cavityByNo = await db.Cavities.Where(c => c.OrgId == t.OrgId && cavityIds.Contains(c.CavityNo)).ToDictionaryAsync(c => c.CavityNo);
            var roEngineerIds = page.Where(r => r.EngineerID != null).Select(r => r.EngineerID!).Distinct().ToList();
            var roEngineerByNo = await db.ServiceEngineers.Where(e => e.OrgId == t.OrgId && roEngineerIds.Contains(e.EngineerNo)).ToDictionaryAsync(e => e.EngineerNo);

            var items = page.Select(r =>
            {
                var cus = r.CusID != null && cusById.TryGetValue(r.CusID, out var cc) ? cc : null;
                var car = r.CarID != null && carsByCarId.TryGetValue(r.CarID, out var cr) ? cr : null;
                var model = car?.ModelCode != null && modelsByCode.TryGetValue(car.ModelCode, out var m) ? m : null;
                var tm = car?.TradeMark != null && tmByCode.TryGetValue(car.TradeMark, out var t2) ? t2 : null;
                var ins = r.InsNo != null && insByNo.TryGetValue(r.InsNo, out var i0) ? i0 : null;
                var cavity = r.CavityID != null && cavityByNo.TryGetValue(r.CavityID, out var cv0) ? cv0 : null;
                var roEngineer = r.EngineerID != null && roEngineerByNo.TryGetValue(r.EngineerID, out var re0) ? re0 : null;
                var creator = r.Creator != null && creatorByCode.TryGetValue(r.Creator, out var cu0) ? cu0 : null;
                return new
                {
                    r.RONo, r.DealerCode, r.CusRequest, r.CarStatus, r.CheckInDate, r.Assistant, r.StartDate, r.FinishedDate,
                    r.PlanedDeliveryDate, r.ActualDeliveryDate, r.PlanedDuration, r.CusWaiting, r.CarWashRequested,
                    r.UseSHPart, r.PayByCard, r.Km, r.Status, r.Creator,
                    r.ReminderMaintanceDate, r.ReminderMaintanceKm, r.WorkDoneSoon, r.TermsOfRepair, r.InsNo, r.InvoiceBy,
                    r.AdvisoryCode, r.AdvisoryPhone, r.TotalActHours, r.ModifyDate, r.ModifyBy, r.CheckEndDate, r.FlagPause,
                    r.EngineerID, r.CavityID, r.ReceptionFNo, r.LevelOfInspection, r.InsuranceDeductible,
                    cusId = cus?.CusCode, ownerName = cus?.CusName,
                    cusName = r.CusName ?? cus?.ContName ?? cus?.CusName,
                    cusAddress = r.CusName != null ? r.CusAddress : (cus?.ContName != null ? cus.ContAddress : cus?.Address),
                    cusTel = r.CusName != null ? cus?.Tel : (cus?.ContName != null ? cus.ContTel : cus?.Tel),
                    cusMobile = r.CusName != null ? cus?.Mobile : (cus?.ContName != null ? cus.ContMobile : cus?.Mobile),
                    taxCode = cus?.TaxCode,
                    carId = car?.CarID, r.LicensePlate, tradeMarkCode = car?.TradeMark, tradeMarkName = tm?.TradeMarkName,
                    modelId = car?.ModelCode, modelName = model?.ModelName, colorCode = car?.ColorCode, frameNo = r.Vin,
                    engineNo = car?.EngineNo, car?.ProductYear, car?.MemberCarID, car?.CurrentServiceDate, car?.CurrentKm,
                    // #970: insurance/khoang/KTV Ä‘iá»u phá»‘i cáº¥p Lá»†NH (khĂ¡c KTV theo háº¡ng má»¥c dá»‹ch vá»¥ á»Ÿ servicesByRo).
                    insName = ins?.InsVieName, insPhone = ins?.Telephone, insAddress = ins?.Address, insTaxCode = ins?.Taxcode,
                    cavityName = cavity?.CavityName, roEngineerName = roEngineer?.EngineerName,
                    creatorUserName = creator?.UserName,   // #970c
                };
            }).ToList();

            return Results.Ok(new
            {
                totalCount, recordStart = start, recordCount = count, count = items.Count, items,
                services = servicesByRo, parts = partsByRo,
                deadFilterNote = "quotationNos khong loc duoc gi (menh de bi comment o nguon, giu tham so cho tuong thich).",
                flagHasAWNote = "'0' = chua co Ser_AssignmentWork; '1' = da co; khac/rong = khong loc.",
                extraColumnsNotModelledYet = "Nguon con tra SDT nguoi tao (sys_user.UserPhone â€” SysUser Mini chua co cot nay) + lich su ngay giao du kien (Ser_Ro_PlanedDeliveryDate_His) + StockOutOrderID â€” con lai (bao hiem/khoang/KTV dieu phoi/ten nguoi tao) da bo sung o #970/#970c.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #968 `Ser_RO_Get_From_ReceptionFNo_ForTab` (LIVE qua `WSCarSvTab`, `BizCarSv.Tab.cs:186`, thĂ¢n
        //   tháº­t `Ser_RO_Get_From_ReceptionFNoX` `:1093-1221`) â€” TRA RO THEO PHIáº¾U TIáº¾P NHáº¬N + PHĂ‚N TRANG, CHÆ¯A CĂ“ =====
        // PhĂ¡t hiá»‡n qua #408. Ráº¥t Ä‘Æ¡n giáº£n so vá»›i `Ser_RO_GetX` (#967): CHá»ˆ lá»c theo `ReceptionFNo` (Ä‘Ăºng danh sĂ¡ch
        //   `|`-delimited), phĂ¢n trang kiá»ƒu `[RecordStart, RecordStart+RecordCount-1]` nhÆ° #967, tráº£ `ROID`/`RONo`/
        //   `ReceptionFNo`. Khá»›p #310 (má»™t phiáº¿u tiáº¿p nháº­n CĂ“ THá»‚ sinh NHIá»€U lá»‡nh sá»­a chá»¯a).
        app.MapGet("/api/repairorders/by-receptionfno", async (AppDbContext db, ITenantContext t,
            string? receptionFNos, int? recordStart, int? recordCount) =>
        {
            var list = (receptionFNos ?? "").Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant()).Distinct().ToList();
            var start = recordStart is >= 0 ? recordStart.Value : 0;
            var count = recordCount is > 0 and <= 500 ? recordCount!.Value : 100;

            var q = db.RepairOrders.Where(r => r.OrgId == t.OrgId
                && (list.Count == 0 || (r.ReceptionFNo != null && list.Contains(r.ReceptionFNo))));
            var totalCount = await q.CountAsync();
            var items = await q.OrderBy(r => r.RONo).Skip(start).Take(count)
                .Select(r => new { r.RONo, r.ReceptionFNo }).ToListAsync();
            return Results.Ok(new { totalCount, recordStart = start, recordCount = count, count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/repairorders", async (RepairOrderDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.LicensePlate)) return Results.BadRequest(new { error = "Cáº§n biá»ƒn sá»‘ (LicensePlate)." });
            // #367 Check Input Master cá»§a `Ser_RO_Create_New20220926` (BizCarSv.ZTemp.cs:6258 â€” dĂ²ng 135-160 thĂ¢n hĂ m):
            //   ReceptionFNo (StandardizeParam) cĂ³ â‡’ pháº£i tá»“n táº¡i Â· Assistant báº¯t buá»™c Â· LevelOfInspection âˆˆ {1,2,3}.
            var recNo = string.IsNullOrWhiteSpace(dto.ReceptionFNo) ? null : dto.ReceptionFNo.Trim().ToUpperInvariant();
            Reception? recRo = null;
            if (recNo is not null)
            {
                recRo = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == recNo);
                if (recRo is null) return Results.BadRequest(new { error = $"Phiáº¿u tiáº¿p nháº­n {recNo} khĂ´ng tá»“n táº¡i.", code = "Ser_ReceptionF_CheckDB_NotExist", ReceptionFNo = recNo });
            }
            if (string.IsNullOrWhiteSpace(dto.Assistant)) return Results.BadRequest(new { error = "ChÆ°a chá»n cá»‘ váº¥n dá»‹ch vá»¥ (Assistant).", code = "Ser_RO_Check_Assistant_IsNull" });
            var lvlRo = (dto.LevelOfInspection ?? "").Trim();
            if (lvlRo is not ("1" or "2" or "3")) return Results.BadRequest(new { error = "Cáº¥p kiá»ƒm tra pháº£i lĂ  1, 2 hoáº·c 3.", code = "Ser_RO_CheckInput_InvalidLevelOfInspection", LevelOfInspection = lvlRo });
            // #369 Check Input Detail (thĂ¢n hĂ m dĂ²ng 163-320) â€” cháº¡y TRÆ¯á»C khi sinh sá»‘ RO nhÆ° nguá»“n.
            static string RoFlag(string? v) { var x = (v ?? "").Trim(); return x == "" || x == "0" ? "0" : "1"; }   // StandardizeFlag
            var svcIn = dto.Services ?? new();
            if (svcIn.Count == 0) return Results.BadRequest(new { error = "Báº£ng dá»‹ch vá»¥ khĂ´ng Ä‘Æ°á»£c rá»—ng.", code = "Ser_RO_Create_ServiceTableNotBlank" });
            var camNos = svcIn.Select(s => s.CamMarketingNo).Concat((dto.Parts ?? new()).Select(p => p.CamMarketingNo))
                .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()).Distinct().ToList();
            var camOk = await db.CampaignMarketings.Where(c => c.OrgId == t.OrgId && camNos.Contains(c.CamMarketingNo) && c.CamMarketingStatus == "A")
                .Select(c => c.CamMarketingNo).ToListAsync();
            foreach (var s in svcIn)
            {
                if (string.IsNullOrEmpty(s.SerCode)) return Results.BadRequest(new { error = "Dá»‹ch vá»¥ khĂ´ng cĂ³ trong danh má»¥c.", code = "Ser_RO_Check_ServiceNotInList" });
                if (string.IsNullOrEmpty(s.ExpenseType)) return Results.BadRequest(new { error = $"Dá»‹ch vá»¥ {s.SerCode}: chÆ°a chá»n Ä‘á»‘i tÆ°á»£ng thanh toĂ¡n.", code = "Ser_RO_Create_Check_Service_Invalid_ExpenseType" });
                if (string.IsNullOrEmpty(s.ROType)) return Results.BadRequest(new { error = $"Dá»‹ch vá»¥ {s.SerCode}: chÆ°a chá»n loáº¡i cĂ´ng viá»‡c.", code = "Ser_RO_Create_Check_Service_Invalid_ROType" });
                if (!string.IsNullOrWhiteSpace(s.CamMarketingNo) && !camOk.Contains(s.CamMarketingNo.Trim()))
                    return Results.BadRequest(new { error = $"Chiáº¿n dá»‹ch {s.CamMarketingNo} khĂ´ng tá»“n táº¡i hoáº·c chÆ°a duyá»‡t.", code = "Ser_CampaignMarketing_CheckDB", CamMarketingNo = s.CamMarketingNo });
                if (string.Equals(s.ROType, "BDD", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(s.ExpenseType, "ROREPAIR", StringComparison.OrdinalIgnoreCase) && !string.Equals(s.ExpenseType, "LOCAL", StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = $"Dá»‹ch vá»¥ {s.SerCode}: báº£o dÆ°á»¡ng Ä‘á»‹nh ká»³ (BDD) chá»‰ cho thanh toĂ¡n ROREPAIR/LOCAL.", code = "Ser_RO_Create_InvalidService_ExpenseType", s.ROType, s.ExpenseType });
            }
            foreach (var p in dto.Parts ?? new())
            {
                if (string.IsNullOrEmpty(p.PartCode)) return Results.BadRequest(new { error = "Phá»¥ tĂ¹ng khĂ´ng cĂ³ trong kho.", code = "Ser_RO_Check_PartNotInStock" });
                if (!string.IsNullOrWhiteSpace(p.CamMarketingNo) && !camOk.Contains(p.CamMarketingNo.Trim()))
                    return Results.BadRequest(new { error = $"Chiáº¿n dá»‹ch {p.CamMarketingNo} khĂ´ng tá»“n táº¡i hoáº·c chÆ°a duyá»‡t.", code = "Ser_CampaignMarketing_CheckDB", CamMarketingNo = p.CamMarketingNo });
                if (string.IsNullOrEmpty(p.ExpenseType)) return Results.BadRequest(new { error = $"Phá»¥ tĂ¹ng {p.PartCode}: chÆ°a chá»n Ä‘á»‘i tÆ°á»£ng thanh toĂ¡n.", code = "Ser_RO_Create_Check_Part_InvalidExpenseType" });
                if (p.ExpenseType.ToUpperInvariant() is not ("ROREPAIR" or "LOCAL" or "ROINSURANCE" or "ROWARRANTY"))
                    return Results.BadRequest(new { error = $"Phá»¥ tĂ¹ng {p.PartCode}: Ä‘á»‘i tÆ°á»£ng thanh toĂ¡n khĂ´ng há»£p lá»‡.", code = "Ser_RO_Create_InvalidPart_ExpenseType", p.ExpenseType });
            }
            // CĂ³ dĂ²ng báº£o hiá»ƒm â‡’ CheckExistInsNoInCar(CarID, DealerCode): xe tĂ¬m tháº¥y mĂ  InsNo rá»—ng â‡’ Ser_Insurance_NotExist (BizCarSv.Service01.cs:359).
            var anyIns = svcIn.Any(s => s.ExpenseType == "ROINSURANCE") || (dto.Parts ?? new()).Any(p => p.ExpenseType == "ROINSURANCE");
            if (anyIns)
            {
                var carIns = await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CarID == dto.CarID && c.DealerCode == dto.DealerCode);
                if (carIns is not null && string.IsNullOrEmpty(carIns.InsNo))
                    return Results.BadRequest(new { error = "Xe chÆ°a cĂ³ thĂ´ng tin báº£o hiá»ƒm.", code = "Ser_Insurance_NotExist", dto.CarID });
            }
            // #337 Sá»‘ RO port 1:1 `Ser_RO_Create_New20220926` (BizCarSv.ZTemp.cs:6258 â€” file <Compile> trong csproj; WS
            //   WSCarSv.asmx.cs:10782): `myUtil_GetCmSeqCode(_dbDealer, "Ser_RO", "RONo", "", strDealerCode)` â‡’
            //   **DealerCode-yyMMdd-NNN** (reset theo ngĂ y, pháº¡m vi Ä‘áº¡i lĂ½) rá»“i `CheckExistRONo`. Báº£n cÅ© "RO"+yyMMddHHmmss
            //   trĂ¹ng khi táº¡o cĂ¹ng giĂ¢y. DealerCode nguá»“n láº¥y tá»« phiĂªn â‡’ á»Ÿ Ä‘Ă¢y Báº®T BUá»˜C qua DTO.
            // merge session-a: Ser_RO_Create_OneReceptionOneRONo + Ser_RO_Create_NotFound_ROService_FlagWarranty.
            if (recNo is not null && await db.RepairOrders.AnyAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == recNo))
                return Results.BadRequest(new { error = "Phiáº¿u tiáº¿p nháº­n nĂ y Ä‘Ă£ cĂ³ lá»‡nh sá»­a chá»¯a.", code = "Ser_RO_Create_OneReceptionOneRONo", receptionFNo = recNo });
            var warrantySerCodes = svcIn.Where(s => string.Equals(s.ExpenseType, "ROWARRANTY", StringComparison.OrdinalIgnoreCase))
                .Select(s => (s.SerCode ?? "").Trim().ToUpperInvariant()).Distinct().ToList();
            if (warrantySerCodes.Count > 0 && !await db.ServiceItemMsts.AnyAsync(x => x.OrgId == t.OrgId && warrantySerCodes.Contains(x.SerCode) && x.FlagWarranty == "1"))
                return Results.BadRequest(new { error = "BĂ¡o giĂ¡ chÆ°a cĂ³ cĂ´ng viá»‡c báº£o hĂ nh chĂ­nh.", code = "Ser_RO_Create_NotFound_ROService_FlagWarranty" });
            var dealerRo = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealerRo == "") return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½ (xÆ°á»Ÿng) cá»§a lá»‡nh sá»­a chá»¯a." });
            var roPrefix = CmSeq.Pattern("", dealerRo);
            var no = CmSeq.Next(await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealerRo && x.RONo.StartsWith(roPrefix))
                .Select(x => x.RONo).ToListAsync(), roPrefix);
            if (await db.RepairOrders.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealerRo && x.RONo == no))
                return Results.BadRequest(new { error = $"Sá»‘ lá»‡nh sá»­a chá»¯a {no} Ä‘Ă£ tá»“n táº¡i.", code = "Ser_RO_CheckExistRONo" });
            // #409 FrmQuotation táº¡o bĂ¡o giĂ¡ Tá»ª lá»‹ch háº¹n (IsApp): sau SerROCreate gá»i `Ser_RO_UpdateAppId` + `Ser_App_UpdateStatus(app, "3")`
            //   (Tiáº¿p nháº­n). Nguá»“n tra `Ser_App ... AppId = @` rá»“i Rows[0] â‡’ lá»‹ch háº¹n khĂ´ng cĂ³ thĂ¬ vÄƒng â‡’ á»Ÿ Ä‘Ă¢y cháº·n TRÆ¯á»C khi táº¡o.
            ServiceAppointment? appRo = null;
            if (dto.AppId is { } appIdRo)
            {
                appRo = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == appIdRo);
                if (appRo is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y lá»‹ch háº¹n {appIdRo}.", code = "Ser_App_UpdateStatus", dto.AppId });
            }
            var r = new RepairOrder
            {
                OrgId = t.OrgId, RONo = no, LicensePlate = dto.LicensePlate.Trim().ToUpperInvariant(), Vin = dto.Vin, CusName = dto.CusName, Km = dto.Km,
                AppId = dto.AppId,   // #409
                CheckInDate = dto.CheckInDate ?? DateTime.Now, PlanedDeliveryDate = dto.PlanedDeliveryDate, CusRequest = dto.CusRequest,
                // đŸ”´ #392 Ser_RO_Create_New20220926 (BizCarSv.ZTemp.cs:6258, thĂ¢n :489) ghi Status = Ser_RO_Stage.Create = "CRE" â€” báº£n ghi Ser_RO lĂºc nĂ y
                //   CHĂNH LĂ€ BĂO GIĂ (FrmQuotation). Chá»‰ khi báº¥m "Táº¡o RO" (Ser_RO_CreateRO) má»›i sang HRO â‡’ POST /api/repairorders/{no}/create-ro.
                CarStatus = dto.CarStatus, CusWaiting = dto.CusWaiting, Status = "CRE",
                // 4 cá»™t phá»¥c vá»¥ mĂ n Lá»‹ch sá»­ dá»‹ch vá»¥ (FrmServiceHistory); DealerCode lĂ  khoĂ¡ cá»§a luáº­t CanShowDetail
                DealerCode = dealerRo,
                TrademarkNameModel = dto.TrademarkNameModel, ColorCode = dto.ColorCode, Assistant = dto.Assistant
            };
            // #367 gĂ¡n cá»™t header Ä‘Ăºng thá»© tá»±/luáº­t nguá»“n (dt_Ser_RO.Rows[0][â€¦] â€” thĂ¢n hĂ m dĂ²ng 344-424).
            var whoRo = user.Identity?.Name ?? "system"; var nowRo = DateTime.Now;
            static string? NE(string? v) => string.IsNullOrEmpty(v) ? null : v;   // "if (!IsEmpty(x)) gĂ¡n" â‡’ rá»—ng giá»¯ NULL
            r.Creator = dto.Creator; r.CusID = dto.CusID; r.CusAddress = dto.CusAddress; r.CusTel = dto.CusTel; r.PlanedDuration = dto.PlanedDuration;
            r.CarWashRequested = dto.CarWashRequested; r.UseSHPart = dto.UseSHPart; r.PayByCard = dto.PayByCard;
            r.ReceptionFNo = recNo;
            r.ReminderMaintanceDate = dto.ReminderMaintanceDate?.Date; r.ReminderMaintanceKm = dto.ReminderMaintanceKm; r.WorkDoneSoon = dto.WorkDoneSoon;
            r.TermsOfRepair = NE(dto.TermsOfRepair); r.CarID = NE(dto.CarID); r.InsNo = NE(dto.InsNo); r.InvoiceBy = NE(dto.InvoiceBy);
            r.AdvisoryCode = NE(dto.AdvisoryCode); r.AdvisoryPhone = NE(dto.AdvisoryPhone); r.IsReRepair = NE(dto.IsReRepair);
            r.ModifyDate = dto.ModifyDate?.Date; r.ModifyBy = NE(dto.ModifyBy);
            r.EngineerID = null; r.FlagPause = "1"; r.CardNo = NE(dto.CardNo);
            r.FlagOnlyPoint = string.IsNullOrEmpty(dto.FlagOnlyPoint) ? "0" : (dto.FlagOnlyPoint.Trim() is "" or "0" ? "0" : "1");
            r.ROType = dto.ROType; r.DlrPDIReqNo = dto.ROType == "PDI" ? dto.DlrPDIReqNo : "";
            r.ServiceStatus = "0"; r.LogLUDateTime = nowRo; r.LogLUBy = whoRo; r.CreatedDate = nowRo; r.CreatedBy = whoRo;
            r.LevelOfInspection = lvlRo;
            r.InsuranceDeductible = decimal.TryParse((dto.InsuranceDeductible ?? "").Trim(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var dedRo) ? dedRo : 0m;
            // #393 luáº­t checkInsuranceDeductible() cá»§a FrmQuotation (mang tá»« báº£n song sinh ServiceQuotation): Ă´ "Má»©c kháº¥u trá»« báº£o hiá»ƒm" CHá»ˆ hiá»‡n khi cĂ³
            //   Ă­t nháº¥t 1 dĂ²ng (cĂ´ng hoáº·c phá»¥ tĂ¹ng) ExpenseType = ROINSURANCE â‡’ khĂ´ng cĂ³ dĂ²ng báº£o hiá»ƒm mĂ  nháº­p kháº¥u trá»« > 0 â‡’ tá»« chá»‘i.
            if (!anyIns && r.InsuranceDeductible > 0)
                return Results.BadRequest(new { error = "Lá»‡nh khĂ´ng cĂ³ dĂ²ng báº£o hiá»ƒm, khĂ´ng nháº­p Ä‘Æ°á»£c má»©c kháº¥u trá»« báº£o hiá»ƒm.", code = "checkInsuranceDeductible" });
            db.RepairOrders.Add(r); await db.SaveChangesAsync();
            if (appRo is not null) { appRo.AppStatus = "3"; appRo.LogLUDateTime = DateTime.Now; appRo.LogLUBy = user.Identity?.Name ?? "system"; }   // #409 Ser_App_UpdateStatus "3"
            // Nguá»“n ná»‘i phiáº¿u tiáº¿p nháº­n â†” RO qua Ser_RO.ReceptionFNo; MiniHTC giá»¯ thĂªm Reception.RONO (#355 guard xoĂ¡) â‡’ Ä‘á»“ng bá»™.
            if (recRo is not null && string.IsNullOrWhiteSpace(recRo.RONO)) { recRo.RONO = r.RONo; await db.SaveChangesAsync(); }
            foreach (var s in dto.Services ?? new())
            {
                if (string.IsNullOrWhiteSpace(s.SerCode)) continue;
                // Tiá»n háº¡ng má»¥c Dá»CH Vá»¤ theo nguá»“n: Factor * Price * (1 + VAT*0.01) â€” KHĂ”NG cĂ³ cá»™t Quantity riĂªng.
                // Client cÅ© váº«n truyá»n tháº³ng Amount; cĂ³ Price thĂ¬ tĂ­nh láº¡i cho Ä‘Ăºng cĂ´ng thá»©c nguá»“n.
                var serviceAmount = s.Price > 0 ? s.Factor * s.Price * (1 + s.Vat / 100m) : s.Amount;
                db.RoServiceItems.Add(new RoServiceItem { ExpenseType = s.ExpenseType, CamMarketingNo = string.IsNullOrWhiteSpace(s.CamMarketingNo) ? null : s.CamMarketingNo.Trim(), FlagAccrual = RoFlag(s.FlagAccrual), Remark = (s.Remark ?? "").Trim(),   // #369
                    OrgId = t.OrgId, RoId = r.Id, SerCode = s.SerCode.Trim(), SerName = s.SerName, Cause = s.Cause, Engineer = s.Engineer, Amount = serviceAmount, ROType = s.ROType, Factor = s.Factor, Price = s.Price, Vat = s.Vat, ActManHour = s.ActManHour });
            }
            foreach (var p in dto.Parts ?? new())
            {
                if (string.IsNullOrWhiteSpace(p.PartCode)) continue;
                // Tiá»n dĂ²ng PHá»¤ TĂ™NG theo nguá»“n: Factor * Quantity * Price * (1 + VAT*0.01).
                var partQty = p.NeedQty <= 0 ? 1 : p.NeedQty;
                var partAmount = p.Factor * partQty * p.UnitPrice * (1 + p.Vat / 100m);
                db.RoPartItems.Add(new RoPartItem { ExpenseType = p.ExpenseType, CamMarketingNo = string.IsNullOrWhiteSpace(p.CamMarketingNo) ? null : p.CamMarketingNo.Trim(), FlagAccrual = RoFlag(p.FlagAccrual),   // #369
                    OrgId = t.OrgId, RoId = r.Id, PartCode = p.PartCode.Trim(), PartName = p.PartName, Unit = p.Unit, NeedQty = partQty, UnitPrice = p.UnitPrice, Factor = p.Factor, Vat = p.Vat, Amount = partAmount, Note = p.Note });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, r.LicensePlate, status = r.Status, r.AppId, appStatus = appRo?.AppStatus });
        }).RequireAuthorization();


        // Báº£ng theo dĂµi tiáº¿n Ä‘á»™ RO (Ser_RO_Stage â€” port 1:1 FrmTrackingProcess): kanban theo tráº¡ng thĂ¡i
        app.MapGet("/api/repairorders/board", async (AppDbContext db, ITenantContext t) =>
        {
            var flow = new[] { "HRO", "INGA", "RPRD", "CEND", "PAID", "FNS" };
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId).OrderByDescending(r => r.Id).Take(1000)
                .Select(r => new { r.RONo, r.LicensePlate, r.CusName, r.Km, r.PlanedDeliveryDate, r.CusWaiting, r.Status }).ToListAsync();
            var columns = flow.Select(st => new
            {
                status = st,
                count = ros.Count(r => r.Status == st),
                items = ros.Where(r => r.Status == st).Select(r => new { r.RONo, r.LicensePlate, r.CusName, r.Km, r.PlanedDeliveryDate, r.CusWaiting }).ToList()
            }).ToList();
            return Results.Ok(new { total = ros.Count, columns });
        }).RequireAuthorization();


        // ===== đŸ”´ #955 `Ser_ROPart_Get` (LIVE, `BizCarSv.Service01.cs:2998`) â€” GHĂ‰P THĂM Tá»’N KHO VĂ€O DĂ’NG PHá»¤ TĂ™NG =====
        // Nguá»“n `left join Ser_Mst_Part` (KHĂ”NG inner â€” dĂ²ng RO part váº«n hiá»‡n dĂ¹ master thiáº¿u) chá»‰ Ä‘á»ƒ láº¥y thĂªm Má»˜T
        // cá»™t: `mp.Quantity` (tá»“n kho HIá»†N Táº I cá»§a phá»¥ tĂ¹ng), Ä‘áº·t cáº¡nh `rp.Quantity` (SL Cáº¦N) â€” cho ngÆ°á»i dĂ¹ng tháº¥y
        // "cáº§n X, cĂ²n Y trong kho" ngay trĂªn mĂ n chi tiáº¿t lá»‡nh, khĂ´ng cáº§n má»Ÿ riĂªng mĂ n tá»“n kho.
        // #975: endpoint nĂ y lĂ  mĂ n Tá»”NG Há»¢P chi tiáº¿t RO (gá»™p nhiá»u Ä‘á»£t vĂ¡ #280/#342/#367/#955), khĂ´ng map 1:1 má»™t
        // hĂ m nguá»“n duy nháº¥t â€” bá»• sung `Note`/`Remark` (RoServiceItem) vĂ  `Remark` (RoPartItem, Ä‘Ă£ cĂ³ `Note`) cho
        // nháº¥t quĂ¡n vá»›i cĂ¡c endpoint RO khĂ¡c (#949/#956/#967) sau khi hai cá»™t nĂ y Ä‘Æ°á»£c thĂªm vĂ o entity á»Ÿ #972.
        app.MapGet("/api/repairorders/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            var services = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == r.Id)
                .Select(s => new { s.SerCode, s.SerName, s.Cause, s.Result, s.Engineer, s.ROType, s.Factor, s.Price, s.Vat, s.ActManHour, s.Amount, s.ExpenseType, s.CamMarketingNo, s.FlagAccrual, s.Remark, s.InsurancePrice, s.CamID, s.Note }).ToListAsync();
            var partRows = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == r.Id).AsNoTracking().ToListAsync();
            // #955 (session-a) tá»“n kho theo mĂ£ PT â€” nguá»“n left join; GroupBy trĂ¡nh crash khi trĂ¹ng mĂ£ giá»¯a cĂ¡c Ä‘áº¡i lĂ½.
            var stockByCode = (await db.ServiceParts.Where(x => x.OrgId == t.OrgId).Select(x => new { x.PartCode, x.Quantity }).ToListAsync())
                .GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.First().Quantity);
            var parts = partRows.Select(p => new
            {
                p.PartCode, p.PartName, p.Unit, p.NeedQty, p.UnitPrice, p.Factor, p.Vat, lineTotal = p.Amount, p.Note, p.ExpenseType, p.CamMarketingNo, p.FlagAccrual,
                p.Remark, p.CamID,   // #975
                inStock = stockByCode.TryGetValue(p.PartCode, out var q) ? q : (decimal?)null,   // #955
            }).ToList();
            return Results.Ok(new
            {
                r.RONo, r.LicensePlate, r.Vin, r.CusName, r.Km, r.CheckInDate, r.PlanedDeliveryDate, r.CusRequest, r.CarStatus, r.CusWaiting, r.Status,
                // #367 header Ser_RO
                r.DealerCode, r.Assistant, r.Creator, r.CusID, r.CusAddress, r.CusTel, r.PlanedDuration, r.CarWashRequested, r.UseSHPart, r.PayByCard,
                r.ReceptionFNo, r.ReminderMaintanceDate, r.ReminderMaintanceKm, r.WorkDoneSoon, r.TermsOfRepair, r.CarID, r.InsNo, r.InvoiceBy,
                r.AdvisoryCode, r.AdvisoryPhone, r.IsReRepair, r.ModifyDate, r.ModifyBy, r.EngineerID, r.FlagPause, r.CardNo, r.FlagOnlyPoint,
                r.ROType, r.DlrPDIReqNo, r.ServiceStatus, r.LevelOfInspection, r.InsuranceDeductible, r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy,
                r.Engineer, r.QA, r.Operator, r.QuanDoc, r.ScheduleDate, r.StartDate, r.FinishedDate,   // #368
                r.CheckEndDate, r.PaidCreatedDate, r.IsCusPaymentAll, r.ActualDeliveryDate,   // #407
                r.AppId,   // #409
                r.TotalActHours,   // #418
                r.RejectNote, r.RejectedAt, r.ROCreateBy, r.ROCreateDate,
                r.CusTaxCode, r.ModelID,   // #1264 Â§12
                r.FlagCardExist, r.FlagIsDLQuery, r.CardNoInv, r.CardTypeInv, r.CardTypeExpectInv,
                r.PointEndInv, r.PointRankTotalInv, r.PointConsumptionPrm, r.MemberNo, r.PointVoucher,   // #1427 Â§12
                services, parts,
                total = services.Sum(s => s.Amount) + parts.Sum(p => p.lineTotal)
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #953 `Ser_RO_Delete` (LIVE, `BizCarSv.Service01.cs:5149`) â€” XOĂ Lá»†NH Sá»¬A CHá»®A, CHÆ¯A CĂ“ =====
        // Ba guard Ä‘Ăºng nguá»“n (`CheckStatusROForDelete`/kiá»ƒm StockOut tháº­t/`CheckIsCreatedROWarrantyReport`):
        //   1) Chá»‰ xoĂ¡ Ä‘Æ°á»£c RO á»Ÿ tráº¡ng thĂ¡i Ráº¤T Sá»M: nguá»“n cho phĂ©p `Print`/`Create`/`NotResponding`/`RejectRO` â€”
        //      MiniHTC khĂ´ng cĂ³ hai tráº¡ng thĂ¡i Ä‘áº§u (RO luĂ´n táº¡o tháº³ng á»Ÿ `HasRO`, xem #952), nĂªn Ă¡p dá»¥ng cho
        //      `HasRO`/`NotResponding`/`Rejected` (ba tráº¡ng thĂ¡i Mini THá»°C Sá»° cĂ³ thá»ƒ Ä‘áº¡t tá»›i trÆ°á»›c khi sá»­a chá»¯a tháº­t
        //      báº¯t Ä‘áº§u) â€” cĂ²n láº¡i (`InGarage`trá»Ÿ Ä‘i) cháº·n nhÆ° nguá»“n.
        //   2) CHáº¶N náº¿u Ä‘Ă£ cĂ³ xuáº¥t kho THáº¬T (ná»‘i `SerStockOutOrder` â†’ `SerStockOutOrderStockOut`) â€” nguá»“n dĂ¹ng
        //      `Ser_RO_Delete_ExistStockOut`.
        //   3) CHáº¶N náº¿u RO Ä‘Ă£ cĂ³ há»“ sÆ¡ báº£o hĂ nh (`Ser_ROWarrantyReport` â†’ Mini `ServiceWarrantyClaim`).
        // XoĂ¡ theo ÄĂNG THá»¨ Tá»° nguá»“n: `RoHistory` â†’ `RoServiceItemEngineer` (theo háº¡ng má»¥c cá»§a RO) â†’
        // `InsuranceAttachment` (theo RONo) â†’ `SerStockOutOrder` nguá»“n RO (+ dĂ²ng chi tiáº¿t, xem #952) â†’
        // `RoServiceItems`/`RoPartItems` â†’ cuá»‘i cĂ¹ng chĂ­nh `RepairOrder`.
        // âª Nguá»“n cĂ²n Ä‘á»“ng bá»™ xoĂ¡ sang DMS Sales (`DlrPDIRequestDtl_SyncRO`) â€” MiniHTC khĂ´ng cĂ³ cá»•ng sang há»‡ Ä‘Ă³
        // (Ä‘Ăºng #680 "chá»‰ mĂ´ phá»ng há»£p Ä‘á»“ng"), KHĂ”NG bá»‹a, ghi ná»£ trong response.
        app.MapDelete("/api/repairorders/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            var allowedStatuses = new[] { "HasRO", "NotResponding", "Rejected" };
            if (!allowedStatuses.Contains(r.Status))
                return Results.BadRequest(new { error = "Ser_RO_Not_Delete", status = r.Status, allowedStatuses });

            var hasRealStockOut = await db.SerStockOutOrders.Where(o => o.OrgId == t.OrgId && o.SourceType == "RO" && o.RONo == no)
                .Join(db.SerStockOutOrderStockOuts.Where(x => x.OrgId == t.OrgId), o => o.Id, l => l.StockOutOrderId, (o, l) => l)
                .AnyAsync();
            if (hasRealStockOut) return Results.BadRequest(new { error = "Ser_RO_Delete_ExistStockOut" });

            var hasWarrantyReport = await db.ServiceWarrantyClaims.AnyAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (hasWarrantyReport) return Results.BadRequest(new { error = "Ser_RO_IsCreatedROWarrantyReport_Delete" });

            var svcItemIds = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).Select(x => x.Id).ToListAsync();
            var engineers = await db.RoServiceItemEngineers.Where(x => x.OrgId == t.OrgId && svcItemIds.Contains(x.RoServiceItemId)).ToListAsync();
            db.RoServiceItemEngineers.RemoveRange(engineers);

            var histories = await db.RoHistories.Where(x => x.OrgId == t.OrgId && x.ROID == no).ToListAsync();
            db.RoHistories.RemoveRange(histories);

            var attachments = await db.InsuranceAttachments.Where(x => x.OrgId == t.OrgId && x.RONo == no).ToListAsync();
            db.InsuranceAttachments.RemoveRange(attachments);

            var orders = await db.SerStockOutOrders.Where(x => x.OrgId == t.OrgId && x.SourceType == "RO" && x.RONo == no).ToListAsync();
            foreach (var o in orders)
            {
                var lines = await db.SerStockOutOrderLines.Where(x => x.OrgId == t.OrgId && x.OrderId == o.Id).ToListAsync();
                db.SerStockOutOrderLines.RemoveRange(lines);
            }
            db.SerStockOutOrders.RemoveRange(orders);

            var services = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).ToListAsync();
            db.RoServiceItems.RemoveRange(services);
            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).ToListAsync();
            db.RoPartItems.RemoveRange(parts);

            db.RepairOrders.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no,
                dmsSalesSyncNotDone = "Nguon dong bo xoa sang DMS Sales (DlrPDIRequestDtl_SyncRO) â€” MiniHTC khong co cong sang he do, khong mo phong." });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #949 `Ser_ROInvoice_Get_New20220926` (LIVE, `BizCarSv.Service01.cs:4177`) â€” CHI TIáº¾T IN HOĂ ÄÆ N/BĂO GIĂ, CHÆ¯A CĂ“ =====
        // â ï¸ Sá»­a láº¡i tham chiáº¿u SAI cá»§a lÆ°á»£t trÆ°á»›c: manifest cÅ© ghi "Ser_ROInvoice_Get_New20230220" â€” TĂN NĂ€Y KHĂ”NG
        // Tá»’N Táº I trong nguá»“n (chá»‰ cĂ³ `_New20181105`/`_New20200118`/`_New20220926`, LIVE = `_New20220926`, cáº£ báº£n
        // Main láº«n `_WH`). CĂ³ láº½ do gĂµ nháº§m vá»›i cá»¥m `Ser_RO_Get*_New20230220` khĂ¡c trong cĂ¹ng file â€” chÆ°a hĂ m nĂ o
        // trong cá»¥m `Ser_ROInvoice_Get*` thá»±c sá»± Ä‘Æ°á»£c port trÆ°á»›c lÆ°á»£t nĂ y.
        // Nguá»“n tráº£ BA báº£ng cho má»™t ROID: (1) RO + khĂ¡ch + xe + báº£o hiá»ƒm (join, khĂ´ng pháº£i ba lá»‡nh riĂªng nhÆ° GET
        // thÆ°á»ng cá»§a Mini), (2) danh sĂ¡ch dĂ²ng CĂ”NG, (3) danh sĂ¡ch dĂ²ng PHá»¤ TĂ™NG â€” dĂ¹ng Ä‘á»ƒ in hoĂ¡ Ä‘Æ¡n/bĂ¡o giĂ¡.
        // đŸ”´đŸ”´ **BA Cá»˜T SUY DIá»„N Äá»A CHá»ˆ/SÄT KHĂCH â€” Æ¯U TIĂN BA Táº¦NG**: `CusAddress`/`CusTel`/`CusMobile` khĂ´ng láº¥y
        // tháº³ng tá»« khĂ¡ch hĂ ng â€” thá»© tá»± Æ°u tiĂªn: (a) náº¿u RO cĂ³ `CusName` RIĂNG (khĂ¡ch vĂ£ng lai ghi tay trĂªn RO, khĂ¡c
        // khĂ¡ch hĂ ng gá»‘c) â†’ dĂ¹ng `ro.CusAddress` (RO tá»± cĂ³ sáºµn) nhÆ°ng Tel/Mobile váº«n láº¥y cá»§a KHĂCH Gá»C; (b) náº¿u
        // khĂ¡ch hĂ ng gá»‘c cĂ³ `ContName` (lĂ  tá»• chá»©c, cĂ³ ngÆ°á»i liĂªn há»‡) â†’ dĂ¹ng bá»™ ba cá»§a NGÆ¯á»œI LIĂN Há»†; (c) máº·c Ä‘á»‹nh
        // â†’ dĂ¹ng bá»™ ba Gá»C cá»§a khĂ¡ch hĂ ng. `OwnerName` (chá»§ sá»Ÿ há»¯u gá»‘c) LUĂ”N lĂ  `cus.CusName`, tĂ¡ch biá»‡t khá»i
        // `CusName` hiá»ƒn thá»‹ (cĂ³ thá»ƒ lĂ  RO tá»± ghi Ä‘Ă¨).
        app.MapGet("/api/repairorders/{no}/invoice-detail", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            var cus = string.IsNullOrWhiteSpace(r.CusID) ? null
                : await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == r.CusID);
            var car = string.IsNullOrWhiteSpace(r.CarID) ? null
                : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarID == r.CarID);
            var ins = (car?.InsNo is not null)
                ? await db.SerInsurances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsNo == car.InsNo) : null;
            var model = (car?.ModelCode is not null)
                ? await db.ServiceModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == car.ModelCode) : null;
            // #971: sys_user theo Creator â€” nguá»“n ná»‘i Ä‘á»ƒ láº¥y SUUserName/SUUserPhone (giá»‘ng #970c).
            var creator = string.IsNullOrWhiteSpace(r.Creator) ? null
                : await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode == r.Creator);
            // #971: nguá»“n CĂ“ join tm.TradeMarkName riĂªng (khĂ¡c car.TradeMarkCode) mĂ  báº£n port cÅ© chÆ°a tra.
            var tm = (car?.TradeMark is not null)
                ? await db.ServiceTradeMarks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TradeMarkCode == car.TradeMark) : null;

            // Ba cá»™t suy diá»…n theo Ä‘Ăºng thá»© tá»± Æ°u tiĂªn nguá»“n (case-when ba nhĂ¡nh).
            string? cusAddress, cusTel, cusMobile;
            if (!string.IsNullOrWhiteSpace(r.CusName)) { cusAddress = r.CusAddress; cusTel = cus?.Tel; cusMobile = cus?.Mobile; }
            else if (!string.IsNullOrWhiteSpace(cus?.ContName)) { cusAddress = cus.ContAddress; cusTel = cus.ContTel; cusMobile = cus.ContMobile; }
            else { cusAddress = cus?.Address; cusTel = cus?.Tel; cusMobile = cus?.Mobile; }

            // #972: RĂT Láº I ghi chĂº cÅ© â€” `Note` vĂ  `Remark` lĂ  HAI Cá»˜T THáº¬T KHĂC NHAU trĂªn `Ser_ROServiceItems`
            // (khĂ´ng pháº£i má»™t cá»™t bá»‹ Ä‘áº·t tĂªn nháº§m), cáº£ hai nay Ä‘Ă£ cĂ³ trĂªn entity.
            var services = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == r.Id)
                .OrderBy(s => s.Id)
                .Select(s => new { s.SerCode, s.SerName, s.Factor, s.Price, s.Vat, s.ExpenseType, s.InsurancePrice, s.Note, s.Remark }).ToListAsync();
            var parts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == r.Id)
                .OrderBy(p => p.Id)
                .Select(p => new { p.PartCode, p.PartName, p.NeedQty, p.UnitPrice, p.Factor, p.Vat, p.Note, p.Remark }).ToListAsync();

            return Results.Ok(new
            {
                // #971: so cá»™t SELECT cá»§a nguá»“n (`Ser_ROInvoice_Get_New20220926`, `Service01.cs:4260-4351`) vá»›i
                // entity `RepairOrder` hiá»‡n cĂ³ â€” bá»• sung 21 cá»™t nguá»“n CĂ“ mĂ  báº£n port cÅ© CHÆ¯A tráº£ (má»i cá»™t Ä‘Ă£ cĂ³
                // sáºµn trĂªn entity, khĂ´ng cáº§n Â§12). `SUUserPhone`/`FullNamePhoneNoCreator` KHĂ”NG bá»• sung Ä‘Æ°á»£c:
                // `SysUser` (Mini) chÆ°a cĂ³ cá»™t sá»‘ Ä‘iá»‡n thoáº¡i â€” ghi ná»£, khĂ´ng bá»‹a.
                ro = new { r.RONo, r.DealerCode, r.CusRequest, r.CarStatus, r.CheckInDate, r.AdvisoryCode, r.AdvisoryPhone,
                    r.ReminderMaintanceDate, r.ReminderMaintanceKm, r.TermsOfRepair, r.InsNo, r.InvoiceBy, r.Status,
                    r.Assistant, r.StartDate, r.FinishedDate, r.PlanedDeliveryDate, r.PlanedDuration, r.CusWaiting,
                    r.CarWashRequested, r.UseSHPart, r.PayByCard, r.Km, r.Creator, creatorUserName = creator?.UserName,
                    r.WorkDoneSoon, r.ROType, r.ActualDeliveryDate, r.IsReRepair, r.TotalActHours, r.ModifyDate, r.ModifyBy,
                    r.IsCusPaymentAll, r.CheckEndDate, r.FlagPause, r.AmountFromMC, r.PointTotal, r.ReceptionFNo,
                    r.FlagOnlyPoint, r.DlrPDIReqNo, r.InsuranceDeductible, r.AmountDiscountOther, r.LevelOfInspection },
                customer = new { ownerName = cus?.CusName, cusName = r.CusName ?? (cus?.ContName ?? cus?.CusName),
                    cusAddress, cusTel, cusMobile, taxCode = cus?.TaxCode },
                car = car is null ? null : new { car.CarID, car.PlateNo, car.TradeMark, tradeMarkName = tm?.TradeMarkName,
                    modelName = model?.ModelName, car.ColorCode, car.FrameNo, car.EngineNo, car.MemberCarID, car.ProductYear },
                insurance = ins is null ? null : new { ins.InsVieName, ins.Telephone, ins.Address, ins.Taxcode },
                services, parts,
                columnFallbackNote = "CusAddress/CusTel/CusMobile: (1) RO co CusName rieng -> dia chi tu RO, SDT tu KHACH GOC; (2) khach la to chuc (co ContName) -> dung bo ba nguoi lien he; (3) mac dinh -> bo ba goc cua khach.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #951 `SerROInvoiceBill_New20180624` (LIVE, `BizCarSv.Service01.cs:12980`) â€” Tá»”NG Há»¢P HOĂ ÄÆ N HĂ€NG LOáº T, CHÆ¯A CĂ“ =====
        // KHĂC `#949` (chi tiáº¿t Má»˜T lá»‡nh, Ä‘á»§ dĂ²ng cĂ´ng/phá»¥ tĂ¹ng): Ä‘Ă¢y lĂ  bĂ¡o cĂ¡o Tá»”NG Há»¢P nhiá»u lá»‡nh cĂ¹ng lĂºc (theo
        // danh sĂ¡ch RONo/Ä‘áº¡i lĂ½/ngÆ°á»i táº¡o), tráº£ `TotalAmount`/`DebitAmount`/`PaymentAmount` má»—i lá»‡nh â€” dĂ¹ng cho mĂ n
        // "Báº£ng kĂª hoĂ¡ Ä‘Æ¡n" xem nhanh nhiá»u lá»‡nh khĂ´ng cáº§n má»Ÿ tá»«ng lá»‡nh.
        // đŸ”´đŸ”´ **CĂ”NG THá»¨C VAT KHĂC NHAU GIá»®A PHá»¤ TĂ™NG VĂ€ CĂ”NG**: cáº£ hai gá»™p theo `(ROID, VAT)` rá»“i `sum(...)`, nhÆ°ng
        // Ä‘iá»u kiá»‡n y há»‡t (`VAT=0` â†’ khĂ´ng nhĂ¢n há»‡ sá»‘; `VAT!=0` â†’ nhĂ¢n `(1+VAT/100)`) â€” port ÄĂNG cĂ¹ng cĂ´ng thá»©c
        // cho cáº£ hai loáº¡i dĂ²ng, khĂ´ng tá»•ng quĂ¡t hoĂ¡ khĂ¡c Ä‘i.
        // đŸ”´ `TotalAmount` = tá»•ng phá»¥ tĂ¹ng + tá»•ng cĂ´ng (nguá»“n `full outer join` hai báº£ng táº¡m â€” RO cĂ³ TOĂ€N phá»¥ tĂ¹ng
        // hoáº·c TOĂ€N cĂ´ng váº«n tĂ­nh Ä‘á»§, khĂ´ng rÆ¡i máº¥t bĂªn thiáº¿u). `DebitAmount` gá»™p TOĂ€N Bá»˜ `Ser_CusDebit` cá»§a RO Ä‘Ă³
        // (khĂ´ng lá»c `DebitType` â€” cáº£ ba loáº¡i cĂ´ng ná»£ cá»™ng dá»“n). `PaymentAmount = TotalAmount - DebitAmount`.
        app.MapGet("/api/repairorders/invoice-bill-summary", async (AppDbContext db, ITenantContext t, string? roNos) =>
        {
            var list = (roNos ?? "").Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant()).Distinct().ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "Cáº§n roNos (danh sĂ¡ch RONo, phĂ¢n cĂ¡ch bá»Ÿi , hoáº·c |)." });
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && list.Contains(x.RONo)).AsNoTracking().ToListAsync();
            var ids = ros.Select(x => x.Id).ToList();

            static decimal VatAdjustedSum(IEnumerable<(decimal vat, decimal raw)> lines) =>
                lines.GroupBy(l => l.vat).Sum(g => g.Key == 0 ? g.Sum(x => x.raw) : g.Sum(x => x.raw) * (1 + g.Key / 100m));

            var partLines = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Vat, raw = x.NeedQty * x.Factor * x.UnitPrice }).ToListAsync();
            var serviceLines = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Vat, raw = x.Factor * x.Price }).ToListAsync();
            var debits = await db.CusDebits.Where(x => x.OrgId == t.OrgId && x.RONo != null && list.Contains(x.RONo!))
                .GroupBy(x => x.RONo!).Select(g => new { RONo = g.Key, sum = g.Sum(x => x.DebitAmount) }).ToListAsync();
            var debitByRoNo = debits.ToDictionary(x => x.RONo, x => x.sum);

            var custByCode = (await db.ServiceCustomers.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(c => c.CusCode, c => c);
            var provinces = (await db.MstProvinces.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(p => p.ProvinceCode, p => p.ProvinceName);
            var districts = await db.MstDistricts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var rows = ros.Select(r =>
            {
                var partAmount = VatAdjustedSum(partLines.Where(x => x.RoId == r.Id).Select(x => (x.Vat, x.raw)));
                var serviceAmount = VatAdjustedSum(serviceLines.Where(x => x.RoId == r.Id).Select(x => (x.Vat, x.raw)));
                var totalAmount = partAmount + serviceAmount;
                var debitAmount = debitByRoNo.TryGetValue(r.RONo, out var d) ? d : 0m;
                ServiceCustomer? cus = r.CusID is not null && custByCode.TryGetValue(r.CusID, out var c) ? c : null;
                var districtName = cus?.ProvinceCode is not null && cus?.DistrictCode is not null
                    ? districts.FirstOrDefault(x => x.ProvinceCode == cus.ProvinceCode && x.DistrictCode == cus.DistrictCode)?.DistrictName : null;
                return new
                {
                    r.RONo, r.DealerCode, r.CusID, cusName = cus?.CusName,
                    provinceName = cus?.ProvinceCode is not null && provinces.TryGetValue(cus.ProvinceCode, out var pn) ? pn : null,
                    districtName,
                    totalAmount, debitAmount, paymentAmount = totalAmount - debitAmount,
                };
            }).ToList();

            return Results.Ok(new { count = rows.Count, rows,
                vatFormulaNote = "VAT=0: cong nguyen; VAT!=0: nhan (1+VAT/100) â€” ap dung rieng cho tung nhom (ROID,VAT) roi cong lai, dung cong thuc nguon cho ca phu tung lan cong.",
                debitIncludesAllTypes = "DebitAmount gop CA BA loai cong no (khach hang/bao hiem/nha cung cap) cua RO do, dung nguon (khong loc DebitType)." });
        }).RequireAuthorization();


        // GĂ¡n ká»¹ thuáº­t viĂªn cho 1 dĂ²ng cĂ´ng viá»‡c trong RO (port 1:1 FrmSerItemEngineerList â€” picker 2 lÆ°á»›i chuyá»ƒn qua láº¡i,
        // TCMotor DMSCarSv/Services): lÆ°u danh sĂ¡ch KTV Ä‘Ă£ chá»n thĂ nh chuá»—i "no1,no2,..." vĂ o RoServiceItem.Engineer.
        app.MapPost("/api/repairorders/{no}/services/{serCode}/engineers", async (string no, string serCode, RoEngineersDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            var item = await db.RoServiceItems.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.RoId == r.Id && s.SerCode == serCode);
            if (item is null) return Results.NotFound(new { serCode });
            var codes = (dto.EngineerNos ?? new List<string>()).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
            item.Engineer = codes.Count == 0 ? null : string.Join(",", codes);
            await db.SaveChangesAsync();
            return Results.Ok(new { no, serCode, engineers = codes });
        }).RequireAuthorization();


        // ===== đŸ”´ #460 MĂ€N Báº¢O HĂ€NH Cá»¦A BĂO GIĂ â€” `Ser_RO_GetWarranty_V2_New20230417` =====
        // TRACE 4 Táº¦NG: `Views/Services/FrmQuotation.cs` â†’ `SerROService.Ser_RO_GetWarranty_V2` (`:235`)
        //   â†’ WS `Ser_RO_GetWarranty_V2` â†’ biz **`Ser_RO_GetWarranty_V2_New20230417`** (`Service01.cs:3216`).
        //   â ï¸ CĂ¹ng file cĂ²n `Ser_RO_GetWarranty_V2` (`:2735`) vĂ  `Ser_RO_GetWarranty` (`:2378`).
        //     WS chá»‰ gá»i `_New20230417` vĂ  báº£n tráº§n `Ser_RO_GetWarranty` â‡’ **báº£n `_V2` khĂ´ng háº­u tá»‘ lĂ  CHáº¾T**.
        //
        // đŸ”´ DIFF HAI NHĂNH SQL TRÆ¯á»C (luáº­t #414): hai hĂ m dĂ i **455 dĂ²ng báº±ng nhau**, khĂ¡c biá»‡t **Náº°M TRá»ŒN TRONG
        //   DANH SĂCH Cá»˜T**, WHERE y há»‡t. Báº£n 2023-04-17 Ä‘á»•i nguá»“n dá»¯ liá»‡u khĂ¡châ€“xe:
        //     cÅ© : `cus.CusID` Â· `cus.CusName` Â· `car.PlateNo` Â· `car.Frameno` Â· `car.WarrantyExpiresDate` â€¦
        //     má»›i: `ro.CusID` Â· `ro.CusName` Â· `ro.PlateNo` Â· `ro.Frameno` Â· `ro.WarrantyExpiresDate` â€¦
        //   â‡’ **áº¢NH CHá»¤P táº¡i thá»i Ä‘iá»ƒm sá»­a chá»¯a**, khĂ´ng pháº£i dá»¯ liá»‡u danh má»¥c HIá»†N Táº I. Äá»•i tĂªn khĂ¡ch hay
        //     sang tĂªn xe **khĂ´ng cĂ²n viáº¿t láº¡i lá»‹ch sá»­** Ä‘á» nghá»‹ báº£o hĂ nh. ÄĂ¢y lĂ  Ă½ nghÄ©a tháº­t cá»§a báº£n má»›i.
        //   â ï¸ NhÆ°ng **HAI cá»™t váº«n láº¥y tá»« danh má»¥c**: `car.ProductYear` vĂ  `car.CusConfirmedWarrantyDate`
        //     â‡’ nguá»“n dá»¯ liá»‡u **TRá»˜N**. KhĂ´ng pháº£i quĂªn â€” nhÆ°ng cÅ©ng khĂ´ng nháº¥t quĂ¡n; ghi cá» `mixedSnapshotAndMaster`.
        //   â ï¸ Báº£n CÅ¨ cĂ³ `case when not ro.CusName is null then **cus.Tel**` â€” nhĂ¡nh nĂ³i "láº¥y theo RO" nhÆ°ng láº¡i Ä‘á»c
        //     cá»™t cá»§a `cus`; lá»—i Ä‘Ă³ **cháº¿t theo báº£n cÅ©**, ghi láº¡i Ä‘á»ƒ khĂ´ng ai port ngÆ°á»£c.
        //
        // đŸ”´ HAI `inner join` Ná»I HAI Cá»˜T (luáº­t #410 â€” máº¥t dĂ²ng lĂºc Äá»ŒC):
        //     `inner join ser_Customer on ro.CusID=cus.CusID **and** ro.DealerCode=cus.DealerCode`
        //     `inner join ser_car      on ro.CarID=car.CarID **and** ro.cusid=car.cusid`
        //   â‡’ xe Ä‘Ă£ **sang tĂªn** thĂ¬ váº¿ thá»© hai gĂ£y â‡’ **cáº£ mĂ n báº£o hĂ nh tráº£ Vá»€ Rá»–NG**, khĂ´ng bĂ¡o lá»—i gĂ¬.
        //   Tráº£ cá» `headerDroppedByMasterJoin` khi rÆ¡i vĂ o Ä‘Ăºng tĂ¬nh huá»‘ng Ä‘Ă³, thay vĂ¬ im láº·ng.
        // âª `left join Ser_ROWarrantyReport` ná»‘i `ROID` + `DealerCode`, WHERE khĂ´ng Ä‘á»¥ng tá»›i â‡’ **LEFT cĂ²n Sá»NG**
        //   (lá»‡nh chÆ°a cĂ³ Ä‘á» nghá»‹ báº£o hĂ nh váº«n ra header). Kiá»ƒm tra Ă¢m tĂ­nh, ghi Ä‘á»ƒ khá»i soi láº¡i.
        // đŸ”´ **HAI khá»‘i `union all` bá»‹ COMMENT** á»Ÿ cáº£ hai báº£n: chĂºng láº¥y dĂ²ng dá»‹ch vá»¥ / phá»¥ tĂ¹ng **chá»‰ cĂ³ trĂªn Ä‘á»
        //   nghá»‹ báº£o hĂ nh mĂ  KHĂ”NG cĂ³ trĂªn lá»‡nh sá»­a chá»¯a** (`rs.ROID is null` / `rp.ROID is null`), gáº¯n `FlagAdd=1`.
        //   Port dĂ²ng ACTIVE â‡’ **dĂ²ng phĂ¡t sinh thĂªm á»Ÿ Ä‘á» nghá»‹ báº£o hĂ nh KHĂ”NG hiá»‡n**; má»i dĂ²ng Ä‘á»u `FlagAdd = "0"`.
        //   Cá» `warrantyOnlyLinesHiddenByCommentedUnion` â€” Ä‘Ă¢y lĂ  dá»¯ liá»‡u bá»‹ giáº¥u, khĂ´ng pháº£i dá»¯ liá»‡u khĂ´ng cĂ³.
        // â ï¸ Thá»© tá»± dá»‹ch vá»¥ theo `odrby`: `CVC`â†’1, `CVPSN`â†’2, cĂ²n láº¡iâ†’100 (ORDER BY náº±m á»Ÿ cĂ¢u SELECT cuá»‘i, há»£p lá»‡).
        // â ï¸ Báº£ng dá»‹ch nhĂ£n tráº¡ng thĂ¡i báº£o hĂ nh cĂ³ **6 mĂ£, KHĂ”NG cĂ³ ELSE** â‡’ mĂ£ láº¡ cho ra nhĂ£n **NULL**, khĂ´ng pháº£i "".
        app.MapGet("/api/repairorders/{no}/warranty", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });

            // Hai INNER join hai-cá»™t cá»§a nguá»“n â€” kiá»ƒm ÄĂNG hĂ¬nh dáº¡ng Ä‘Ă³ rá»“i má»›i dá»±ng header.
            var cus = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.CusCode == r.CusID && x.DealerCode == r.DealerCode);
            var car = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.CarID == r.CarID && x.CusID == r.CusID);
            if (cus is null || car is null)
                return Results.Ok(new
                {
                    no, header = (object?)null, services = Array.Empty<object>(), parts = Array.Empty<object>(),
                    headerDroppedByMasterJoin = true,
                    reason = cus is null
                        ? "KhĂ¡ch cá»§a lá»‡nh khĂ´ng khá»›p (CusID, DealerCode) trong Ser_Customer."
                        : "Xe cá»§a lá»‡nh khĂ´ng khá»›p (CarID, CusID) trong Ser_Car â€” thÆ°á»ng do xe Ä‘Ă£ sang tĂªn.",
                });

            var claim = await db.ServiceWarrantyClaims
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == r.RONo && x.DealerCode == r.DealerCode);

            // 6 mĂ£, KHĂ”NG cĂ³ ELSE â‡’ mĂ£ láº¡ ra null.
            var warrantyStatusText = claim?.WarrantyStatus switch
            {
                "SENT" => "Chá» xem xĂ©t",
                "PEND" => "ChÆ°a gá»­i",
                "CONF" => "Chá» duyá»‡t",
                "ACCE" => "Cháº¥p thuáº­n B.H",
                "REJ" => "KhĂ´ng duyá»‡t",
                "REVERT" => "HTC HoĂ n tráº£",
                _ => (string?)null,
            };

            var header = new
            {
                r.RONo,
                // isnull(rowr.X, ro.X) â€” Æ°u tiĂªn giĂ¡ trá»‹ trĂªn Äá»€ NGHá» Báº¢O HĂ€NH, thiáº¿u thĂ¬ láº¥y cá»§a lá»‡nh.
                CusRequest = claim?.CusRequest ?? r.CusRequest,
                CarStatus = claim?.CarStatus ?? r.CarStatus,
                r.CheckInDate, r.Assistant,
                StartDate = claim?.StartDate ?? r.StartDate,
                FinishedDate = claim?.FinishedDate ?? r.FinishedDate,
                r.Km, r.Status,
                // áº¢NH CHá»¤P trĂªn lá»‡nh (Ä‘á»•i cá»§a báº£n 2023-04-17)
                r.CusID,
                OwnerName = r.CusName,
                // isnull(ro.CusName, isnull(cus.ContName, cus.CusName)) â€” ba má»©c, khĂ´ng pháº£i hai.
                CusName = r.CusName ?? cus.ContName ?? cus.CusName,
                r.CusAddress, r.CusTel, r.CusMobile,
                TaxCode = r.CusTaxCode,
                WarrantyRegistrationDate = r.WarrantyRegistrationDate.HasValue
                    ? r.WarrantyRegistrationDate.Value.ToString("yyyy-MM-dd") : null,
                r.CarID, PlateNo = r.LicensePlate, r.TradeMarkCode, r.ColorCode,
                FrameNo = r.Vin, r.EngineNo, r.BatteryNo, r.SerialNo,
                // HAI cá»™t duy nháº¥t váº«n láº¥y tá»« DANH Má»¤C xe (nguá»“n trá»™n hai lá»‘i)
                car.ProductYear, car.CusConfirmedWarrantyDate,
                r.WarrantyExpiresDate,
                WRROID = claim?.ROID, ROWID = claim?.Id, claim?.ROWNo,
                claim?.NaturalCode, claim?.CauseCode,
                WarrantyStatus = claim?.WarrantyStatus, warrantyStatusText,
                claim?.ErrorCodeCD, claim?.ErrorCodePN, claim?.ROWTID,
                claim?.ROWTypeCode, claim?.ROWTypeDtlCode,
                claim?.FlagReadySend, claim?.PartIDError,
            };

            // DĂ²ng dá»‹ch vá»¥: sáº¯p theo odrby CVC=1 Â· CVPSN=2 Â· cĂ²n láº¡i=100.
            static int OdrBy(string? rowSerType) => rowSerType switch { "CVC" => 1, "CVPSN" => 2, _ => 100 };
            var svcRows = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).AsNoTracking().ToListAsync();
            var services = svcRows.Select(x => new
            {
                x.SerCode, x.SerName, x.ActManHour, x.Factor, x.Price, x.Vat,
                Amount = x.Factor * x.Price * (1 + x.Vat / 100),
                x.ExpenseType, x.InsurancePrice,
                WarrantyStatus = claim?.WarrantyStatus ?? "PEND",   // Isnull(rsw.WarrantyStatus, PEND)
                odrby = OdrBy(x.ROType),
                FlagAdd = "0",   // union bá»• sung FlagAdd=1 Ä‘Ă£ bá»‹ COMMENT á»Ÿ nguá»“n
            }).OrderBy(x => x.odrby).ToList();

            var partRows = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                no, header, services, partCount = partRows.Count,
                mixedSnapshotAndMaster = true,
                warrantyOnlyLinesHiddenByCommentedUnion = true,
                headerDroppedByMasterJoin = false,
                deadTwinNote = "Ser_RO_GetWarranty_V2 (Service01.cs:2735) KHĂ”NG cĂ³ WebMethod nĂ o gá»i â€” báº£n sá»‘ng lĂ  _New20230417.",
            });
        }).RequireAuthorization();
    }
}

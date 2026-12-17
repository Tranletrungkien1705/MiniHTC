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
    internal static void MapLegacyPart18(this WebApplication app)
    {

        // ===== Khoang sá»­a chá»¯a (Cavity â€” port 1:1 FrmCavityCreate/Search, TCMotor) =====
        // ===== đŸ”´ #296 KHOANG ÄANG / KHĂ”NG CĂ’N Sá»¬ Dá»¤NG â€” `Ser_CavityGetStatus` (`BizCarSv.Service.cs:13360`) =====
        // Tráº¡ng thĂ¡i sá»­ dá»¥ng **KHĂ”NG lÆ°u thĂ nh cá»™t** â€” nguá»“n TĂNH tá»« cáº·p `StartUseDate`/`FinishUseDate` so vá»›i
        //   `GetDate()`, vĂ  so cáº£ `is null` LáºªN `= ''` (cá»™t lÆ°u kiá»ƒu CHUá»–I):
        //
        //   ÄANG dĂ¹ng  â‡”  `StartUseDate` rá»—ng/null
        //                 HOáº¶C (`StartUseDate <= nay` VĂ€ `FinishUseDate` rá»—ng/null)
        //                 HOáº¶C (`StartUseDate <= nay` VĂ€ `FinishUseDate >= nay`)
        //   KHĂ”NG dĂ¹ng â‡”  `StartUseDate > nay`   HOáº¶C   (`FinishUseDate` khĂ¡c rá»—ng VĂ€ `< nay`)
        //
        // đŸ”´ ÄIá»‚M Dá»„ PORT SAI: **"chÆ°a tá»›i ngĂ y báº¯t Ä‘áº§u" (`StartUseDate > nay`) bá»‹ xáº¿p vĂ o nhĂ³m KHĂ”NG CĂ’N Sá»¬ Dá»¤NG**,
        //   chung vá»›i "Ä‘Ă£ háº¿t háº¡n". Nguá»“n chá»‰ cĂ³ HAI nhĂ³m, khĂ´ng tĂ¡ch "chÆ°a hiá»‡u lá»±c" thĂ nh nhĂ³m thá»© ba.
        app.MapGet("/api/cavities/usestatus", async (AppDbContext db, ITenantContext t, string? inUse) =>
        {
            var rows = await db.Cavities.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var now = DateTime.Now;
            static bool Empty(string? v) => string.IsNullOrWhiteSpace(v);
            static DateTime? D(string? v) => DateTime.TryParse(v, out var d) ? d : null;

            bool InUse(Cavity c)
            {
                if (Empty(c.StartUseDate)) return true;
                var s = D(c.StartUseDate);
                if (s is null || s > now) return false;          // chÆ°a tá»›i ngĂ y báº¯t Ä‘áº§u â‡’ KHĂ”NG dĂ¹ng
                if (Empty(c.FinishUseDate)) return true;
                var f = D(c.FinishUseDate);
                return f is not null && f >= now;
            }

            var items = rows.Select(c => new
            {
                c.CavityNo, c.CavityName, c.CavityType, c.DealerCode, c.Status, c.FlagActive,
                c.StartUseDate, c.FinishUseDate,
                inUse = InUse(c),
            }).ToList();
            if (inUse == "1") items = items.Where(x => x.inUse).ToList();
            else if (inUse == "0") items = items.Where(x => !x.inUse).ToList();

            return Results.Ok(new { count = items.Count, items,
                note = "ChÆ°a tá»›i ngĂ y báº¯t Ä‘áº§u Ä‘Æ°á»£c xáº¿p vĂ o nhĂ³m KHĂ”NG CĂ’N sá»­ dá»¥ng (Ä‘Ăºng nguá»“n â€” chá»‰ cĂ³ 2 nhĂ³m)." });
        }).RequireAuthorization();


        // #296 Sá»¬A khoang â€” nguá»“n cĂ³ `Ser_CavityUpdate` riĂªng (`Service.cs:12971`), port cÅ© chá»‰ cĂ³ upsert + toggle.
        // #945: nguá»“n khoĂ¡ tháº­t lĂ  `CavityID` (PK sá»‘) + `(CavityNo, DealerCode)` â€” route dĂ¹ng `CavityNo` lĂ m khoĂ¡ nĂªn
        // thĂªm `dealerCode` (tuá»³ chá»n) Ä‘á»ƒ phĂ¢n biá»‡t khi hai Ä‘áº¡i lĂ½ cĂ¹ng dĂ¹ng má»™t mĂ£ khoang (nay Create Ä‘Ă£ cho phĂ©p).
        app.MapPut("/api/cavities/{code}", async (string code, CavityUpdateDto dto, AppDbContext db, ITenantContext t, string? dealerCode, string? partnerUserCode) =>
        {
            var no = code.Trim().ToUpperInvariant();
            var dl = dealerCode?.Trim().ToUpperInvariant();
            var c = await db.Cavities.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CavityNo == no && (dl == null || x.DealerCode == dl));
            if (c is null) return Results.NotFound(new { error = "ErrCarSv.Ser_CavityNo_NotFound", cavityNo = no });

            if (dto.CavityName != null) c.CavityName = dto.CavityName;
            if (dto.CavityType != null) c.CavityType = dto.CavityType;
            if (!string.IsNullOrWhiteSpace(dto.DealerCode)) c.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            // Nguá»“n chá»‰ ghi Note/IsActive/Status khi tham sá»‘ KHĂC Rá»–NG (xem Ser_CavityCreate:12813-12827).
            if (!string.IsNullOrWhiteSpace(dto.Note)) c.Note = dto.Note;
            if (!string.IsNullOrWhiteSpace(dto.IsActive)) c.FlagActive = dto.IsActive!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.Status)) c.Status = dto.Status!.Trim();
            if (dto.StartUseDate != null) c.StartUseDate = dto.StartUseDate;
            if (dto.FinishUseDate != null) c.FinishUseDate = dto.FinishUseDate;
            // #1102 Sá»¬A BUG THáº¬T: nguá»“n `Ser_CavityUpdate` (Service.cs:13672) ghi LogLUBy = strPartnerUserCode
            // (actor server) â€” port cÅ© nháº­n tháº³ng dto.LogLUBy tá»± client gá»­i. Äá»•i sang partnerUserCode Ä‘Ăºng quy Æ°á»›c.
            var now = DateTime.Now;
            c.LogLUDateTime = now;
            c.LogLUBy = (partnerUserCode ?? "system").Trim();
            c.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                c.Id, c.CavityNo, c.DealerCode, c.CavityName, c.CavityType, c.CompartmentType, c.Status,
                c.StartUseDate, c.FinishUseDate, c.Note, c.FlagActive,
                c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy, c.CreatedAt, c.UpdatedAt,
                updated = true
            });
        }).RequireAuthorization();


        app.MapGet("/api/cavities", async (AppDbContext db, ITenantContext t, string? q, string? compartment, string? active) =>
        {
            var query = db.Cavities.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.CavityNo.Contains(q!) || (x.CavityName != null && x.CavityName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(compartment)) query = query.Where(x => x.CompartmentType == compartment);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.CavityNo).Take(500)
                // #296 Â§12: cá»™t bá»• sung cĂ³ máº·t á»Ÿ Cáº¢ GET láº«n POST
                .Select(x => new { x.Id, x.CavityNo, x.CavityName, x.CompartmentType, x.StartUseDate, x.FinishUseDate, x.Note, x.FlagActive,
                    x.DealerCode, x.CavityType, x.Status,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt }).ToListAsync();   // #1476: nguá»“n Ser_CavityGet SELECT ca.* â‡’ echo Ä‘á»§ cá»™t (POST Ä‘Ă£ ghi #1047, GET chÆ°a echo)
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/cavities/{code}", async (string code, AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var no = code.Trim().ToUpperInvariant();
            var dl = dealerCode?.Trim().ToUpperInvariant();
            var x = await db.Cavities.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CavityNo == no && (dl == null || c.DealerCode == dl));
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_CavityNo_NotFound", cavityNo = no });
            return Results.Ok(new
            {
                x.Id, x.CavityNo, x.CavityName, x.CompartmentType, x.StartUseDate, x.FinishUseDate, x.Note, x.FlagActive,
                x.DealerCode, x.CavityType, x.Status,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapGet("/api/cavities/{dealerCode}/{code}", async (string dealerCode, string code, AppDbContext db, ITenantContext t) =>
        {
            var no = code.Trim().ToUpperInvariant();
            var dl = dealerCode.Trim().ToUpperInvariant();
            var x = await db.Cavities.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CavityNo == no && c.DealerCode == dl);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_CavityNo_NotFound", dealerCode = dl, cavityNo = no });
            return Results.Ok(new
            {
                x.Id, x.CavityNo, x.CavityName, x.CompartmentType, x.StartUseDate, x.FinishUseDate, x.Note, x.FlagActive,
                x.DealerCode, x.CavityType, x.Status,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #945 companion-scan (#400/#401 má»Ÿ rá»™ng CheckExist*): `CheckCavityFieldEmpty`/`CheckExistCavityNo`
        // (`BizCarSv.Service.cs:13275/:13304`) â€” #296 ÄĂƒ thĂªm cá»™t `DealerCode` vĂ o entity/DTO, nhÆ°ng Create KHĂ”NG
        // dĂ¹ng Ä‘Ăºng nĂ³ =====
        // Nguá»“n báº¯t buá»™c `strDealerCode` khĂ´ng rá»—ng (`CheckCavityFieldEmpty`, nĂ©m `Ser_Engineer_DealerEmpty` â€” mĂ£ lá»—i
        // VAY tá»« cá»¥m Engineer, giá»¯ nguyĂªn vĂ¬ Ä‘Ă¢y lĂ  1:1) vĂ  khoĂ¡ trĂ¹ng mĂ£ lĂ  Cáº¶P `(CavityNo, DealerCode)`
        // (`CheckExistCavityNo`), KHĂ”NG PHáº¢I riĂªng `CavityNo`. Create cÅ© (Mini) khĂ´ng set `DealerCode` khi táº¡o má»›i VĂ€
        // tra trĂ¹ng chá»‰ theo `CavityNo` â€” hai Ä‘áº¡i lĂ½ khĂ´ng thá»ƒ cĂ¹ng dĂ¹ng má»™t mĂ£ khoang dĂ¹ nguá»“n cho phĂ©p, trong khi PUT
        // (Update, Ä‘Ă£ port Ä‘Ăºng á»Ÿ #296) Ä‘Ă£ set `DealerCode` â€” báº¥t Ä‘á»‘i xá»©ng Create/Update (luáº­t #404).
        app.MapPost("/api/cavities", async (CavityDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CavityNo)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Cavity_CavityNoEmpty", message = "ChÆ°a nháº­p mĂ£ khoang." });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Cavity_DealerEmpty", message = "ChÆ°a cĂ³ mĂ£ Ä‘áº¡i lĂ½." });
            if (string.IsNullOrWhiteSpace(dto.CavityName)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Cavity_CavityNameEmpty", message = "ChÆ°a nháº­p tĂªn khoang." });
            if (!string.IsNullOrWhiteSpace(dto.IsActive) && dto.IsActive != "0" && dto.IsActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Cá» hoáº¡t Ä‘á»™ng khĂ´ng há»£p lá»‡." });
            // #249: `FrmCavityCreate.cs:93` `regex.IsMatch(txtCavityNo.Text)`
            if (HasSpecialChar(dto.CavityNo!.Trim()))
                return Results.BadRequest(new { error = "MĂ£ khoang khĂ´ng Ä‘Æ°á»£c phĂ©p chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t" });
            var code = dto.CavityNo.Trim().ToUpperInvariant();
            var dl = dto.DealerCode!.Trim().ToUpperInvariant();
            var ex = await db.Cavities.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CavityNo == code && x.DealerCode == dl);
            var now = DateTime.Now;
            var by = (partnerUserCode ?? "system").Trim();
            // `CheckExistCavityNo` (BizCarSv.Service.cs:13275) â€” Ser_CavityCreate nĂ©m `Ser_CavityNo_Exist` khi cáº·p
            // (CavityNo, DealerCode) Ä‘Ă£ cĂ³. TrÆ°á»›c Ä‘Ă¢y nhĂ¡nh nĂ y lĂ  UPSERT (nuá»‘t guard); muá»‘n sá»­a dĂ¹ng PUT /api/cavities/{code}.
            if (ex is not null)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_CavityNo_Exist", message = "MĂ£ khoang Ä‘Ă£ tá»“n táº¡i.", cavityNo = code, dealerCode = dl });
            // #1047: nguá»“n `Ser_CavityCreate` ghi VĂ” ÄIá»€U KIá»†N CreatedDate/CreatedBy/LogLUDateTime/LogLUBy
            // cĂ¹ng giĂ¡ trá»‹ strTDate/strPartnerUserCode lĂºc Táº O â€” thiáº¿u háº³n á»Ÿ port cÅ©.
            var r = new Cavity
            {
                OrgId = t.OrgId, CavityNo = code, DealerCode = dl, CavityName = dto.CavityName, CompartmentType = dto.CompartmentType,
                StartUseDate = dto.StartUseDate, FinishUseDate = dto.FinishUseDate, Note = dto.Note, FlagActive = dto.IsActive ?? "1",
                CavityType = dto.CavityType, Status = dto.Status,   // #1005
                CreatedDate = now, CreatedBy = by, LogLUDateTime = now, LogLUBy = by,
                CreatedAt = now, UpdatedAt = now
            };   // #1047
            db.Cavities.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.Id, r.CavityNo, r.DealerCode, r.CavityName, r.CavityType, r.CompartmentType, r.Status,
                r.StartUseDate, r.FinishUseDate, r.Note, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.CreatedAt, r.UpdatedAt,
                updated = false
            });
        }).RequireAuthorization();


        app.MapPost("/api/cavities/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.Cavities.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.CavityNo == code);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_CavityNo_NotFound", cavityNo = code });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            // #1206 SUA BUG THAT: nhat quan voi POST cung bang (#1102/#1124, Ser_CavityUpdate luon ghi
            // LogLUDateTime/LogLUBy khi sua khoang) â€” toggle truoc do khong dong dau cot nao.
            var now = DateTime.Now;
            var by = (partnerUserCode ?? "system").Trim();
            x.LogLUDateTime = now; x.LogLUBy = by; x.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.CavityNo, flagActive = x.FlagActive, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/cavities/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var no = code.Trim().ToUpperInvariant();
            var c = await db.Cavities.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CavityNo == no);
            if (c is null) return Results.NotFound(new { error = "ErrCarSv.Ser_CavityNo_NotFound", cavityNo = no });
            db.Cavities.Remove(c);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();


        // ===== #145 Cáº¥p báº£o dÆ°á»¡ng theo má»‘c km (MaintenanceLevelMst â€” port 1:1 FrmMstMaintenanceLevelMng, TCMotor) =====
        app.MapGet("/api/maintenancelevels", async (AppDbContext db, ITenantContext t, string? active) =>
        {
            var query = db.MaintenanceLevelMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.Km).Take(500)
                .Select(x => new { x.Id, x.Km, x.MaintenanceCount, x.Note, x.FlagActive, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #145 #Round160 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/maintenancelevels/{km:int}", async (int km, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.MaintenanceLevelMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Km == km);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROMaintanceSetting_NotFound", km });
            return Results.Ok(new { row.Id, row.Km, row.MaintenanceCount, row.Note, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        // Upsert theo má»‘c km (má»—i má»‘c km 1 cáº¥p báº£o dÆ°á»¡ng).
        app.MapPost("/api/maintenancelevels", async (MaintenanceLevelDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Km <= 0 || dto.MaintenanceCount <= 0)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_ROMaintanceSetting_Save_InvalidValue", message = "Má»‘c km vĂ  sá»‘ láº§n báº£o dÆ°á»¡ng pháº£i lá»›n hÆ¡n 0." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var ex = await db.MaintenanceLevelMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Km == dto.Km);
            if (ex is not null)
            {
                ex.MaintenanceCount = dto.MaintenanceCount;
                ex.Note = dto.Note;
                ex.FlagActive = fa;
                ex.LogLUDateTime = now;
                ex.LogLUBy = who;
                ex.UpdatedAt = now;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.Id, ex.Km, ex.MaintenanceCount, ex.Note, ex.FlagActive, ex.CreatedAt, ex.CreatedDate, ex.CreatedBy, ex.LogLUDateTime, ex.LogLUBy, ex.UpdatedAt, updated = true });
            }
            var r = new MaintenanceLevelMst
            {
                OrgId = t.OrgId,
                Km = dto.Km,
                MaintenanceCount = dto.MaintenanceCount,
                Note = dto.Note,
                FlagActive = fa,
                CreatedDate = dto.CreatedDate ?? now,
                CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = now,
                LogLUBy = who,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.MaintenanceLevelMsts.Add(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { r.Id, r.Km, r.MaintenanceCount, r.Note, r.FlagActive, r.CreatedAt, r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt, updated = false });
        }).RequireAuthorization();


        app.MapPut("/api/maintenancelevels/{km:int}", async (int km, MaintenanceLevelDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (km <= 0 || dto.MaintenanceCount <= 0)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_ROMaintanceSetting_Save_InvalidValue", message = "Má»‘c km vĂ  sá»‘ láº§n báº£o dÆ°á»¡ng pháº£i lá»›n hÆ¡n 0." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });
            var ex = await db.MaintenanceLevelMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Km == km);
            if (ex is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROMaintanceSetting_NotFound", km });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            ex.MaintenanceCount = dto.MaintenanceCount;
            ex.Note = dto.Note;
            ex.FlagActive = fa;
            ex.LogLUDateTime = now;
            ex.LogLUBy = who;
            ex.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { ex.Id, ex.Km, ex.MaintenanceCount, ex.Note, ex.FlagActive, ex.CreatedAt, ex.CreatedDate, ex.CreatedBy, ex.LogLUDateTime, ex.LogLUBy, ex.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/maintenancelevels/{km:int}/toggle", async (int km, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var x = await db.MaintenanceLevelMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.Km == km);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROMaintanceSetting_NotFound", km });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.LogLUDateTime = DateTime.Now;
            x.LogLUBy = who;
            x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.Km, flagActive = x.FlagActive, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/maintenancelevels/{km:int}", async (int km, AppDbContext db, ITenantContext t) =>
        {
            var x = await db.MaintenanceLevelMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.Km == km);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROMaintanceSetting_NotFound", km });
            db.MaintenanceLevelMsts.Remove(x);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = km });
        }).RequireAuthorization();


        // ===== #145 Phá»¥ tĂ¹ng phĂ¡t sinh (ExtraPartMst â€” port 1:1 FrmMstExtraPartsMng, TCMotor) =====
        app.MapGet("/api/extraparts", async (AppDbContext db, ITenantContext t, string? q, string? active) =>
        {
            var query = db.ExtraPartMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.PartCode.Contains(q!) || (x.PartName != null && x.PartName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.PartCode).Take(500)
                .Select(x => new { x.Id, x.PartCode, x.PartName, x.Unit, x.Price, x.MaxQuantity, x.FlagActive, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #145 #Round160 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/extraparts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.ExtraPartMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartExtra_NotFound", code = c });
            return Results.Ok(new { row.Id, row.PartCode, row.PartName, row.Unit, row.Price, row.MaxQuantity, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        // Upsert theo mĂ£ phá»¥ tĂ¹ng phĂ¡t sinh.
        app.MapPost("/api/extraparts", async (ExtraPartDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PartCode)) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_PartExtraSave_PartExIDNotExistInList", message = "ChÆ°a nháº­p mĂ£ phá»¥ tĂ¹ng." });
            if (string.IsNullOrWhiteSpace(dto.PartName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a nháº­p tĂªn phá»¥ tĂ¹ng." });
            if (dto.Price < 0 || dto.MaxQuantity < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_NOT_NUMERIC", message = "GiĂ¡/SL tá»‘i Ä‘a khĂ´ng há»£p lá»‡." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });
            var code = dto.PartCode.Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var ex = await db.ExtraPartMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code);
            if (ex is not null)
            {
                ex.PartName = dto.PartName;
                ex.Unit = dto.Unit;
                ex.Price = dto.Price;
                ex.MaxQuantity = dto.MaxQuantity;
                ex.FlagActive = fa;
                ex.LogLUDateTime = now;
                ex.LogLUBy = who;
                ex.UpdatedAt = now;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.Id, ex.PartCode, ex.PartName, ex.Unit, ex.Price, ex.MaxQuantity, ex.FlagActive, ex.CreatedAt, ex.CreatedDate, ex.CreatedBy, ex.LogLUDateTime, ex.LogLUBy, ex.UpdatedAt, updated = true });
            }
            var r = new ExtraPartMst
            {
                OrgId = t.OrgId,
                PartCode = code,
                PartName = dto.PartName,
                Unit = dto.Unit,
                Price = dto.Price,
                MaxQuantity = dto.MaxQuantity,
                FlagActive = fa,
                CreatedDate = dto.CreatedDate ?? now,
                CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = now,
                LogLUBy = who,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.ExtraPartMsts.Add(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { r.Id, r.PartCode, r.PartName, r.Unit, r.Price, r.MaxQuantity, r.FlagActive, r.CreatedAt, r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt, updated = false });
        }).RequireAuthorization();


        app.MapPut("/api/extraparts/{code}", async (string code, ExtraPartDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(c)) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_PartExtraSave_PartExIDNotExistInList", message = "ChÆ°a nháº­p mĂ£ phá»¥ tĂ¹ng." });
            if (string.IsNullOrWhiteSpace(dto.PartName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a nháº­p tĂªn phá»¥ tĂ¹ng." });
            if (dto.Price < 0 || dto.MaxQuantity < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_NOT_NUMERIC", message = "GiĂ¡/SL tá»‘i Ä‘a khĂ´ng há»£p lá»‡." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });
            var ex = await db.ExtraPartMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == c);
            if (ex is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartExtra_NotFound", code = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            ex.PartName = dto.PartName;
            ex.Unit = dto.Unit;
            ex.Price = dto.Price;
            ex.MaxQuantity = dto.MaxQuantity;
            ex.FlagActive = fa;
            ex.LogLUDateTime = now;
            ex.LogLUBy = who;
            ex.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { ex.Id, ex.PartCode, ex.PartName, ex.Unit, ex.Price, ex.MaxQuantity, ex.FlagActive, ex.CreatedAt, ex.CreatedDate, ex.CreatedBy, ex.LogLUDateTime, ex.LogLUBy, ex.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/extraparts/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.ExtraPartMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.PartCode == code);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartExtra_NotFound", code });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.LogLUDateTime = DateTime.Now;
            x.LogLUBy = who;
            x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.PartCode, flagActive = x.FlagActive, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/extraparts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = code.Trim().ToUpperInvariant();
            var x = await db.ExtraPartMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.PartCode == c);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartExtra_NotFound", code = c });
            db.ExtraPartMsts.Remove(x);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== CĂ´ng viá»‡c phĂ¡t sinh (ExtraWorkMst â€” port 1:1 FrmMstExtraWorkMng, TCMotor) =====
        app.MapGet("/api/extraworks", async (AppDbContext db, ITenantContext t, string? q, string? active) =>
        {
            var query = db.ExtraWorkMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.ExtraWorkCode.Contains(q!) || (x.ExtraWorkName != null && x.ExtraWorkName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.ExtraWorkCode).Take(500)
                .Select(x => new { x.Id, x.ExtraWorkCode, x.ExtraWorkName, x.MaxPrice, x.Vat, x.Remark, x.FlagActive,
                    x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1328 #Round160 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/extraworks/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.ExtraWorkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ExtraWorkCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWorkArising_NotFound", code = c });
            return Results.Ok(new { row.Id, row.ExtraWorkCode, row.ExtraWorkName, row.MaxPrice, row.Vat, row.Remark, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        // Upsert theo mĂ£ cĂ´ng viá»‡c phĂ¡t sinh.
        app.MapPost("/api/extraworks", async (ExtraWorkDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ExtraWorkCode)) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_ROWorkArisingSave_ROWArisCodeNotExistInList", message = "ChÆ°a nháº­p mĂ£ cĂ´ng viá»‡c." });
            if (string.IsNullOrWhiteSpace(dto.ExtraWorkName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a nháº­p tĂªn cĂ´ng viá»‡c." });
            if (dto.MaxPrice < 0 || dto.Vat < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_NOT_NUMERIC", message = "GiĂ¡ tá»‘i Ä‘a/VAT khĂ´ng há»£p lá»‡." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });
            var code = dto.ExtraWorkCode.Trim().ToUpperInvariant();
            var by1092 = (partnerUserCode ?? "system").Trim(); var now1092 = DateTime.Now;
            var ex = await db.ExtraWorkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ExtraWorkCode == code);
            if (ex is not null)
            {
                ex.ExtraWorkName = dto.ExtraWorkName; ex.MaxPrice = dto.MaxPrice; ex.Vat = dto.Vat; ex.Remark = dto.Remark; ex.FlagActive = fa;
                // #1092: nhanh SUA nguon CHá»ˆ ghi LogLUDateTime/LogLUBy (CreatedDate/CreatedBy bi COMMENT trong nguon).
                ex.LogLUDateTime = now1092; ex.LogLUBy = by1092; ex.UpdatedAt = now1092;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.Id, ex.ExtraWorkCode, ex.ExtraWorkName, ex.MaxPrice, ex.Vat, ex.Remark, ex.FlagActive, ex.CreatedAt, ex.CreatedDate, ex.CreatedBy, ex.LogLUDateTime, ex.LogLUBy, ex.UpdatedAt, updated = true });
            }
            // #1092: nhanh TAO nguon ghi du 4 cot nhat ky.
            var r = new ExtraWorkMst { OrgId = t.OrgId, ExtraWorkCode = code, ExtraWorkName = dto.ExtraWorkName, MaxPrice = dto.MaxPrice, Vat = dto.Vat, Remark = dto.Remark, FlagActive = fa,
                CreatedDate = dto.CreatedDate ?? now1092, CreatedBy = dto.CreatedBy ?? by1092, LogLUDateTime = now1092, LogLUBy = by1092, CreatedAt = now1092, UpdatedAt = now1092 };
            db.ExtraWorkMsts.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.Id, r.ExtraWorkCode, r.ExtraWorkName, r.MaxPrice, r.Vat, r.Remark, r.FlagActive, r.CreatedAt, r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt,
                updated = false,
                // ===== #785: hai hĂ m ghi cá»§a `Ser_MST_ROWorkArising` =====
                sourceSaveAndDeleteShareOneErrorCode = "#785: ca _Save lan _Delete deu nem Ser_MST_ROWorkArisingSave_ROWArisCodeNotExistInList => khuon dat ten ma loi gan cung chu Save cho CA HO ham",
                sourceIsTheOriginalOfPatternIn784 = "#785: o cum ROComplaintDiagnosticError (#784) ma ...Save_... CHI duoc nem trong _Delete vi _Save ben do KHONG guard; ban goc nay thi CA HAI deu nem => thu bi danh roi khi chep la CAI GUARD, khong phai cai ten",
                sourceParamNameIsFromAnotherCluster = "#785: _Save lay ds_ListROWarrantyWork.Tables[Ser_MST_ROWorkArising] â€” bang KHOP ten ham, ten THAM SO lac => chuoi chep: ROWarrantyWork_Save -> ROWorkArising_Save -> ROComplaintDiagnosticError_Save",
                sourceNPlusOneStartsHere = "#785: _Save goi ExecQuery BEN TRONG vong for tung dong; #784 ghi cung hien tuong o ban chep => N+1 duoc nhan ban CUNG KHOI",
                sourceWritesBothMainAndWh = "AM TINH: _Save ghi ca _dbMain lan _dbWH bang SaveData(..., alColumnEffective) => CAN, khong dinh #726",
                sourceDeleteIsStricterThanSave = "_Delete co CA Raise lan this.Check* => chat hon _Save â€” cung hinh dang save mo, delete chat da ghi o #782",
            });
        }).RequireAuthorization();


        app.MapPut("/api/extraworks/{code}", async (string code, ExtraWorkDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(c)) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_ROWorkArisingSave_ROWArisCodeNotExistInList", message = "ChÆ°a nháº­p mĂ£ cĂ´ng viá»‡c." });
            if (string.IsNullOrWhiteSpace(dto.ExtraWorkName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a nháº­p tĂªn cĂ´ng viá»‡c." });
            if (dto.MaxPrice < 0 || dto.Vat < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_NOT_NUMERIC", message = "GiĂ¡ tá»‘i Ä‘a/VAT khĂ´ng há»£p lá»‡." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });
            var ex = await db.ExtraWorkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ExtraWorkCode == c);
            if (ex is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWorkArising_NotFound", code = c });
            var by = (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            ex.ExtraWorkName = dto.ExtraWorkName;
            ex.MaxPrice = dto.MaxPrice;
            ex.Vat = dto.Vat;
            ex.Remark = dto.Remark;
            ex.FlagActive = fa;
            ex.LogLUDateTime = now;
            ex.LogLUBy = by;
            ex.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { ex.Id, ex.ExtraWorkCode, ex.ExtraWorkName, ex.MaxPrice, ex.Vat, ex.Remark, ex.FlagActive, ex.CreatedAt, ex.CreatedDate, ex.CreatedBy, ex.LogLUDateTime, ex.LogLUBy, ex.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/extraworks/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.ExtraWorkMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ExtraWorkCode == code);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWorkArising_NotFound", code });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            // #1131 cĂ¹ng luáº­t #1092: toggle = gá»i Ser_MST_ROWorkArising_Save nhĂ¡nh Sá»¬A â€” luĂ´n ghi LogLUDateTime/LogLUBy
            // (CreatedDate/CreatedBy bá»‹ comment trong nguá»“n nĂªn KHĂ”NG Ä‘á»¥ng á»Ÿ Ä‘Ă¢y, Ä‘Ăºng khuĂ´n #1092).
            x.LogLUDateTime = DateTime.Now;
            x.LogLUBy = (partnerUserCode ?? "system").Trim();
            x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.ExtraWorkCode, flagActive = x.FlagActive, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/extraworks/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = code.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(c)) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_ROWorkArisingSave_ROWArisCodeNotExistInList" });
            var x = await db.ExtraWorkMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ExtraWorkCode == c);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWorkArising_NotFound", code = c });
            db.ExtraWorkMsts.Remove(x);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #1505 `Ser_MST_ROWorkArising_Delete` (LIVE, `BizCarSv.AssignmentOfWork.cs:6350-6495`) â€” ÄÆ¯á»œNG XOĂ CĂ’N THIáº¾U =====
        // Master `Ser_MST_ROWorkArising` Ä‘Ă£ port dÆ°á»›i tĂªn `ExtraWorkMst` (`/api/extraworks` + `/toggle`), nhÆ°ng `_Delete`
        // CHÆ¯A Tá»ªNG cĂ³ Ä‘Æ°á»ng xoĂ¡. Nguá»“n lĂ  hĂ m **CmCenter** nháº­n `DataSet ds_ListROWorkArising` (báº£ng `Ser_MST_ROWorkArising`):
        //   Â· Vá»›i Tá»ªNG dĂ²ng: `ROWArisCode` rá»—ng â‡’ nĂ©m `Ser_MST_ROWorkArisingSave_ROWArisCodeNotExistInList`;
        //     ngÆ°á»£c láº¡i gá»i `CheckExistROWorkArising` (4 tham sá»‘) â‡’ mĂ£ KHĂ”NG tá»“n táº¡i â‡’ nĂ©m `Ser_MST_ROWorkArising_NotFound`.
        //   Â· Rá»“i `delete Ser_MST_ROWorkArising where ROWArisCode = <mĂ£>` cháº¡y trĂªn **Cáº¢ HAI** CSDL (`_dbMain` + `_dbWH`).
        // â ï¸ Nguá»“n dĂ¹ng `BuildClauseConditionList("and", "ROWArisCode", <mĂ£>, "|")` â€” mĂ£ lĂ  má»™t pháº§n tá»­ Ä‘Æ¡n nĂªn thĂ nh
        //   `and ROWArisCode = '<mĂ£>'`; Mini xoĂ¡ theo Ä‘Ăºng mĂ£ (khĂ´ng tĂ¡ch `|`).
        // â ï¸ Nguá»“n KHĂ”NG guard rĂ ng buá»™c tham chiáº¿u (khĂ¡c `Ser_MST_PartGroup_Delete` #839) â€” xoĂ¡ tháº³ng sau khi kiá»ƒm tá»“n táº¡i.
        // â ï¸ Nguá»“n xoĂ¡ Cá»¨NG (khĂ´ng pháº£i xoĂ¡ má»m `FlagActive`).
        app.MapPost("/api/extraworks/delete", async (List<string> codes, AppDbContext db, ITenantContext t) =>
        {
            var wanted = (codes ?? new()).Select(c => (c ?? "").Trim().ToUpperInvariant()).Where(c => c.Length > 0).Distinct().ToList();
            if (wanted.Count == 0) return Results.BadRequest(new { error = "Ser_MST_ROWorkArisingSave_ROWArisCodeNotExistInList" });
            var rows = await db.ExtraWorkMsts.Where(x => x.OrgId == t.OrgId && wanted.Contains(x.ExtraWorkCode)).ToListAsync();
            // Guard nguá»“n: má»i mĂ£ gá»­i lĂªn PHáº¢I tá»“n táº¡i (CheckExistROWorkArising) â€” thiáº¿u mĂ£ nĂ o â‡’ nĂ©m Ser_MST_ROWorkArising_NotFound.
            var found = rows.Select(x => x.ExtraWorkCode).ToHashSet();
            var missing = wanted.Where(c => !found.Contains(c)).ToList();
            if (missing.Count > 0)
                return Results.BadRequest(new { error = "Ser_MST_ROWorkArising_NotFound", missing });
            db.ExtraWorkMsts.RemoveRange(rows);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = rows.Count, codes = wanted });
        }).RequireAuthorization();


        // ===== đŸ”´ #1506 DANH Má»¤C KHO PHá»¤ TĂ™NG Dá»CH Vá»¤ (`Ser_Inv_Stock`) â€” Báº¢NG MASTER CHÆ¯A Tá»ªNG CĂ“ TRONG MINI =====
        // Nguá»“n `BizCarSv.Inventory.Master.cs`: `SerStockGet` `:1483` (LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:5157`),
        // `SerStockCreate` `:1779`, `SerStockUpdate` `:1620`. grep `Ser_Inv_Stock` trong Mini = **0** â‡’ cáº£ báº£ng láº«n route Ä‘á»u thiáº¿u.
        // `SerStockGet`: `SELECT * FROM Ser_Inv_Stock` vá»›i 4 lá»c (StockNo/DealerCode/StockName/Address) â€” má»—i lá»c chá»‰ Ă¡p khi
        // tham sá»‘ khĂ¡c rá»—ng; KHĂ”NG ORDER BY trong nguá»“n (Mini sáº¯p theo StockNo cho á»•n Ä‘á»‹nh káº¿t quáº£).
        app.MapGet("/api/servicestocks", async (AppDbContext db, ITenantContext t, string? stockNo, string? dealer, string? stockName, string? address) =>
        {
            var q = db.ServiceStocks.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(stockNo)) q = q.Where(x => x.StockNo == stockNo);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(stockName)) q = q.Where(x => x.StockName != null && x.StockName.Contains(stockName!));
            if (!string.IsNullOrWhiteSpace(address)) q = q.Where(x => x.Address != null && x.Address.Contains(address!));
            var items = await q.OrderBy(x => x.StockNo).Take(500)
                .Select(x => new { x.StockNo, x.StockName, x.Contact, x.Address, x.Email, x.TelePhone, x.Fax, x.Mobi, x.Manager, x.Description, x.DealerCode, x.FlagActive,
                    x.CreatedAt, x.UpdatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1506 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo mĂ£ kho â€” `SerStockCreate` ghi Ä‘á»§ 4 cá»™t nháº­t kĂ½ khi Táº O; `SerStockUpdate` chá»‰ ghi LogLUDateTime/LogLUBy.
        app.MapPost("/api/servicestocks", async (ServiceStockDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.StockNo)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ kho.", code = "ErrCarSv.Ser_Inv_Stock_NotExist" });
            var code = dto.StockNo.Trim().ToUpperInvariant();
            var by = (partnerUserCode ?? "system").Trim(); var now = DateTime.Now;
            var ex = await db.ServiceStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockNo == code);
            if (ex is not null)
            {
                ex.StockName = dto.StockName; ex.Contact = dto.Contact; ex.Address = dto.Address; ex.Email = dto.Email;
                ex.TelePhone = dto.TelePhone; ex.Fax = dto.Fax; ex.Mobi = dto.Mobi; ex.Manager = dto.Manager;
                ex.Description = dto.Description; ex.DealerCode = dto.DealerCode;
                ex.FlagActive = string.IsNullOrWhiteSpace(dto.IsActive) ? "1" : dto.IsActive!.Trim();
                ex.LogLUDateTime = now; ex.LogLUBy = by;   // #1506: nhĂ¡nh Sá»¬A chá»‰ ghi LogLUDateTime/LogLUBy
                ex.UpdatedAt = now;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.StockNo, updated = true, ex.CreatedAt, ex.UpdatedAt });
            }
            var r = new ServiceStock { OrgId = t.OrgId, StockNo = code, StockName = dto.StockName, Contact = dto.Contact, Address = dto.Address, Email = dto.Email,
                TelePhone = dto.TelePhone, Fax = dto.Fax, Mobi = dto.Mobi, Manager = dto.Manager, Description = dto.Description, DealerCode = dto.DealerCode,
                FlagActive = string.IsNullOrWhiteSpace(dto.IsActive) ? "1" : dto.IsActive!.Trim(),
                CreatedAt = dto.CreatedAt ?? now, UpdatedAt = now,
                CreatedDate = now, CreatedBy = by, LogLUDateTime = now, LogLUBy = by };   // #1506: nhĂ¡nh Táº O ghi Ä‘á»§ 4 cá»™t
            db.ServiceStocks.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.StockNo, updated = false, r.CreatedAt, r.UpdatedAt });
        }).RequireAuthorization();


        // ===== NhĂ  cung cáº¥p phá»¥ tĂ¹ng dá»‹ch vá»¥ â€” â›” #380 Há»¢P NHáº¤T SONG SINH: ServiceSupplier â‰¡ SerMstSupplier (cĂ¹ng Ser_MST_Supplier,
        // cĂ¹ng FrmMstSupplierCreate). Báº£n chuáº©n = SerMstSupplier. Route cÅ© giá»¯ tham sá»‘/hĂ¬nh JSON nhÆ°ng Äá»ŒC/GHI báº£ng chuáº©n (cĂ¹ng mĂ n â‡’ bĂ­ danh).
        app.MapGet("/api/servicesuppliers", async (AppDbContext db, ITenantContext t, string? q, string? dealer, string? active) =>
        {
            var query = db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.SupplierCode.Contains(q!) || (x.SupplierName != null && x.SupplierName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.SupplierCode).Take(500)
                .Select(x => new { x.SupplierCode, x.SupplierName, x.Phone, x.Fax, x.ContactName, x.ContactPhone, x.Address, x.DealerCode, x.FlagActive,
                    x.CreatedDate,  x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt }).ToListAsync();   // #1329 Â§12
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/sersuppliers" });
        }).RequireAuthorization();


        // Upsert theo mĂ£ nhĂ  cung cáº¥p â€” cĂ¹ng luáº­t nguá»“n vá»›i /api/sersuppliers (MĂ£ + TĂªn + Äá»‹a chá»‰ báº¯t buá»™c).
        app.MapPost("/api/servicesuppliers", async (ServiceSupplierDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SupplierCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ nhĂ  cung cáº¥p.", code = "ErrCarSv.Ser_Mst_Supplier_CodeEmpty" });
            if (string.IsNullOrWhiteSpace(dto.SupplierName)) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn nhĂ  cung cáº¥p.", code = "ErrCarSv.Ser_Mst_Supplier_NameEmpty" });
            if (string.IsNullOrWhiteSpace(dto.Address)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Ä‘á»‹a chá»‰.", code = "ErrCarSv.Ser_Mst_Supplier_AddressEmpty" });
            var code = dto.SupplierCode.Trim().ToUpperInvariant();
            var ex = await db.SerMstSuppliers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SupplierCode.ToUpper() == code);
            var updated = ex is not null;
            var by1189 = (partnerUserCode ?? "system").Trim(); var now1189 = DateTime.Now;
            if (ex is null) { ex = new SerMstSupplier { OrgId = t.OrgId, SupplierCode = code, CreatedAt = dto.CreatedAt ?? now1189, CreatedDate = now1189, CreatedBy = by1189 }; db.SerMstSuppliers.Add(ex); }
            ex.SupplierName = dto.SupplierName; ex.Phone = dto.Phone; ex.Fax = dto.Fax; ex.ContactName = dto.ContactName; ex.ContactPhone = dto.ContactPhone;
            // #1189 (session-a): Create ghi Ä‘á»§ 4 cá»™t nháº­t kĂ½, Update chá»‰ LogLU*.
            if (!updated) { ex.CreatedDate = now1189; ex.CreatedBy = by1189; ex.CreatedAt = dto.CreatedAt ?? now1189; }
            ex.LogLUDateTime = now1189; ex.LogLUBy = by1189; ex.Address = dto.Address; ex.DealerCode = dto.DealerCode; ex.FlagActive = "1"; ex.UpdatedAt = now1189;
            await db.SaveChangesAsync();
            return Results.Ok(new { ex.SupplierCode, updated, ex.CreatedAt, ex.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/servicesuppliers/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.SerMstSuppliers.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.SupplierCode.ToUpper() == code);
            if (x is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y nhĂ  cung cáº¥p.", code = "ErrCarSv.Ser_Mst_Supplier_NotFound", supplierCode = code });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1"; x.UpdatedAt = DateTime.Now;
            // #1189: toggle = SerSupplierUpdate nhĂ¡nh strIsActive Ä‘á»•i â€” luĂ´n ghi LogLUDateTime/LogLUBy.
            x.LogLUDateTime = DateTime.Now; x.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { x.SupplierCode, flagActive = x.FlagActive, x.UpdatedAt, x.LogLUDateTime, x.LogLUBy });
        }).RequireAuthorization();


        // ===== Thá»i háº¡n báº£o hĂ nh theo model (WarrantyPeriodMst â€” port 1:1 FrmMngMst_WarrantyPeriod, TCMotor/Admin/Product) =====
        app.MapGet("/api/warrantyperiods", async (AppDbContext db, ITenantContext t, string? model, string? active) =>
        {
            var q = db.WarrantyPeriodMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode.Contains(model!.ToUpper()));
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(x => x.FlagActive == active);
            var items = await q.OrderBy(x => x.ModelCode).Take(500)
                .Select(x => new
                {
                    x.Id,
                    x.ModelCode,
                    x.ModelName,
                    x.DealerWarrantyPeriod,
                    x.HtcvWarrantyPeriod,
                    x.LimitedWarrantyKM,
                    x.StoragePeriod,
                    x.FlagActive,
                    x.CreatedDate,
                    x.CreatedBy,
                    x.LogLUDateTime,
                    x.LogLUBy,
                    x.CreatedAt,
                    x.UpdatedAt
                }).ToListAsync();   // #1260 #Round153 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo model (má»—i model 1 cáº¥u hĂ¬nh thá»i háº¡n báº£o hĂ nh).
        app.MapPost("/api/warrantyperiods", async (WarrantyPeriodDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ModelCode))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a chá»n model." });
            if (dto.DealerWarrantyPeriod < 0 || dto.HtcvWarrantyPeriod < 0 || dto.LimitedWarrantyKM < 0 || dto.StoragePeriod < 0)
                return Results.BadRequest(new { error = "ErrHTC.Mst_WarrantyPeriodCreate_InvalidValue", message = "GiĂ¡ trá»‹ thá»i háº¡n/sá»‘ km khĂ´ng há»£p lá»‡." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_Mst_WarrantyPeriodInvalidFlagActive", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });

            var user = (partnerUserCode ?? "system").Trim();
            var md = dto.ModelCode.Trim().ToUpperInvariant();
            var ex = await db.WarrantyPeriodMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == md);
            if (ex is not null)
            {
                ex.ModelName = dto.ModelName;
                ex.DealerWarrantyPeriod = dto.DealerWarrantyPeriod;
                ex.HtcvWarrantyPeriod = dto.HtcvWarrantyPeriod;
                ex.LimitedWarrantyKM = dto.LimitedWarrantyKM;
                ex.StoragePeriod = dto.StoragePeriod;
                ex.FlagActive = dto.FlagActive ?? "1";
                ex.LogLUDateTime = DateTime.Now;
                ex.LogLUBy = user;
                ex.UpdatedAt = DateTime.Now;
                await db.SaveChangesAsync();
                return Results.Ok(new
                {
                    ex.Id,
                    ex.ModelCode,
                    ex.ModelName,
                    ex.DealerWarrantyPeriod,
                    ex.HtcvWarrantyPeriod,
                    ex.LimitedWarrantyKM,
                    ex.StoragePeriod,
                    ex.FlagActive,
                    ex.CreatedDate,
                    ex.CreatedBy,
                    ex.LogLUDateTime,
                    ex.LogLUBy,
                    ex.CreatedAt,
                    ex.UpdatedAt,
                    updated = true
                });
            }
            var r = new WarrantyPeriodMst
            {
                OrgId = t.OrgId,
                ModelCode = md,
                ModelName = dto.ModelName,
                DealerWarrantyPeriod = dto.DealerWarrantyPeriod,
                HtcvWarrantyPeriod = dto.HtcvWarrantyPeriod,
                LimitedWarrantyKM = dto.LimitedWarrantyKM,
                StoragePeriod = dto.StoragePeriod,
                FlagActive = dto.FlagActive ?? "1",
                CreatedDate = DateTime.Now,
                CreatedBy = user,
                LogLUDateTime = DateTime.Now,
                LogLUBy = user,
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            };
            db.WarrantyPeriodMsts.Add(r);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.Id,
                r.ModelCode,
                r.ModelName,
                r.DealerWarrantyPeriod,
                r.HtcvWarrantyPeriod,
                r.LimitedWarrantyKM,
                r.StoragePeriod,
                r.FlagActive,
                r.CreatedDate,
                r.CreatedBy,
                r.LogLUDateTime,
                r.LogLUBy,
                r.CreatedAt,
                r.UpdatedAt,
                updated = false
            });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyperiods/{model}/toggle", async (string model, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            model = model.Trim().ToUpperInvariant();
            var x = await db.WarrantyPeriodMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ModelCode == model);
            if (x is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_Mst_WarrantyPeriodNotFound", model });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.LogLUDateTime = DateTime.Now;
            x.LogLUBy = (partnerUserCode ?? "system").Trim();
            x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                x.Id,
                x.ModelCode,
                flagActive = x.FlagActive,
                x.LogLUDateTime,
                x.LogLUBy,
                x.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapDelete("/api/warrantyperiods/{model}", async (string model, AppDbContext db, ITenantContext t) =>
        {
            model = model.Trim().ToUpperInvariant();
            var x = await db.WarrantyPeriodMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ModelCode == model);
            if (x is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_Mst_WarrantyPeriodNotFound", model });
            db.WarrantyPeriodMsts.Remove(x);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = model });
        }).RequireAuthorization();


        // ===== Kho áº£o â†” model Ä‘Æ°á»£c phĂ©p chá»©a (StorageGlobalMap â€” port 1:1 FrmMst_StorageGlobal, Admin/Dealer) =====
        app.MapGet("/api/storageglobalmaps", async (AppDbContext db, ITenantContext t, string? storage, string? model, string? active) =>
        {
            var q = db.StorageGlobalMaps.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(storage)) q = q.Where(x => x.StorageCode == storage);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(x => x.FlagActive == active);
            var items = await q.OrderBy(x => x.StorageCode).ThenBy(x => x.ModelCode).Take(500)
                .Select(x => new
                {
                    x.Id,
                    x.StorageCode,
                    x.ModelCode,
                    x.FlagActive,
                    x.CreatedDate,
                    x.CreatedBy,
                    x.LogLUDateTime,
                    x.LogLUBy,
                    x.CreatedAt,
                    x.UpdatedAt
                }).ToListAsync();   // #1260 #Round153 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // GĂ¡n 1 model vĂ o kho áº£o (má»—i cáº·p kho+model 1 dĂ²ng; Ä‘Ă£ cĂ³ = kĂ­ch hoáº¡t láº¡i).
        app.MapPost("/api/storageglobalmaps", async (StorageGlobalMapDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.StorageCode))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a chá»n kho áº£o." });
            if (string.IsNullOrWhiteSpace(dto.ModelCode))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a chá»n model." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.Mst_StorageGlobal_CheckDB_InvalidFlagActiveNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });

            var user = (partnerUserCode ?? "system").Trim();
            var st = dto.StorageCode.Trim().ToUpperInvariant();
            var md = dto.ModelCode.Trim().ToUpperInvariant();
            var ex = await db.StorageGlobalMaps.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StorageCode == st && x.ModelCode == md);
            if (ex is not null)
            {
                ex.FlagActive = dto.FlagActive ?? "1";
                ex.LogLUDateTime = DateTime.Now;
                ex.LogLUBy = user;
                ex.UpdatedAt = DateTime.Now;
                await db.SaveChangesAsync();
                return Results.Ok(new
                {
                    ex.Id,
                    ex.StorageCode,
                    ex.ModelCode,
                    ex.FlagActive,
                    ex.CreatedDate,
                    ex.CreatedBy,
                    ex.LogLUDateTime,
                    ex.LogLUBy,
                    ex.CreatedAt,
                    ex.UpdatedAt,
                    updated = true
                });
            }
            var r = new StorageGlobalMap
            {
                OrgId = t.OrgId,
                StorageCode = st,
                ModelCode = md,
                FlagActive = dto.FlagActive ?? "1",
                CreatedDate = DateTime.Now,
                CreatedBy = user,
                LogLUDateTime = DateTime.Now,
                LogLUBy = user,
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            };
            db.StorageGlobalMaps.Add(r);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.Id,
                r.StorageCode,
                r.ModelCode,
                r.FlagActive,
                r.CreatedDate,
                r.CreatedBy,
                r.LogLUDateTime,
                r.LogLUBy,
                r.CreatedAt,
                r.UpdatedAt,
                updated = false
            });
        }).RequireAuthorization();


        app.MapPost("/api/storageglobalmaps/{storage}/{model}/toggle", async (string storage, string model, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            storage = storage.Trim().ToUpperInvariant();
            model = model.Trim().ToUpperInvariant();
            var x = await db.StorageGlobalMaps.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.StorageCode == storage && v.ModelCode == model);
            if (x is null)
                return Results.NotFound(new { error = "ErrHTC.Mst_StorageGlobal_CheckDB_MstStorageGlobalNotFound", storage, model });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.LogLUDateTime = DateTime.Now;
            x.LogLUBy = (partnerUserCode ?? "system").Trim();
            x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                x.Id,
                x.StorageCode,
                x.ModelCode,
                flagActive = x.FlagActive,
                x.LogLUDateTime,
                x.LogLUBy,
                x.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapDelete("/api/storageglobalmaps/{storage}/{model}", async (string storage, string model, AppDbContext db, ITenantContext t) =>
        {
            storage = storage.Trim().ToUpperInvariant();
            model = model.Trim().ToUpperInvariant();
            var x = await db.StorageGlobalMaps.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.StorageCode == storage && v.ModelCode == model);
            if (x is null)
                return Results.NotFound(new { error = "ErrHTC.Mst_StorageGlobal_CheckDB_MstStorageGlobalNotFound", storage, model });
            db.StorageGlobalMaps.Remove(x);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = storage + "/" + model });
        }).RequireAuthorization();


        // ===== KĂ½ tá»± VIN â†’ nÄƒm sáº£n xuáº¥t (VinProductionYear â€” port 1:1 FrmMst_VINProductionYear_Actual, Admin/Product) =====
        app.MapGet("/api/vinproductionyears", async (AppDbContext db, ITenantContext t, string? vinChar, string? year, string? active) =>
        {
            var q = db.VinProductionYears.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vinChar)) q = q.Where(x => x.VinChar == vinChar!.ToUpper());
            if (!string.IsNullOrWhiteSpace(year)) q = q.Where(x => x.ProductionYear == year);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(x => x.FlagActive == active);
            var items = await q.OrderBy(x => x.VinChar).Take(500)
                .Select(x => new
                {
                    x.Id,
                    x.VinChar,
                    x.ProductionYear,
                    x.AssemblyStatus,
                    x.FlagActive,
                    x.CreatedDate,
                    x.CreatedBy,
                    x.LogLUDateTime,
                    x.LogLUBy,
                    x.CreatedAt,
                    x.UpdatedAt
                }).ToListAsync();   // #1261 #Round153 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo kĂ½ tá»± VIN + tráº¡ng thĂ¡i láº¯p rĂ¡p (cĂ¹ng 1 kĂ½ tá»± cĂ³ thá»ƒ khĂ¡c nÄƒm theo CKD/CBU).
        app.MapPost("/api/vinproductionyears", async (VinProductionYearDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.VinChar))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a nháº­p kĂ½ tá»± VIN." });
            if (dto.VinChar.Trim().Length > 1)
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "KĂ½ tá»± VIN chá»‰ Ä‘Æ°á»£c nháº­p 1 kĂ½ tá»±." });
            if (string.IsNullOrWhiteSpace(dto.ProductionYear))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a nháº­p nÄƒm sáº£n xuáº¥t." });
            if (!int.TryParse(dto.ProductionYear.Trim(), out _))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "NÄƒm sáº£n xuáº¥t pháº£i lĂ  sá»‘ nguyĂªn." });

            var asm = (dto.AssemblyStatus ?? "").Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(asm) && asm != "CBU" && asm != "CKD")
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Loáº¡i xe chá»‰ Ä‘Æ°á»£c nháº­p lĂ  CBU hoáº·c CKD." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });

            var user = (partnerUserCode ?? "system").Trim();
            var vc = dto.VinChar.Trim().ToUpperInvariant();
            var ex = await db.VinProductionYears.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VinChar == vc && (x.AssemblyStatus ?? "") == asm);
            if (ex is not null)
            {
                ex.ProductionYear = dto.ProductionYear.Trim();
                ex.FlagActive = dto.FlagActive ?? "1";
                ex.LogLUDateTime = DateTime.Now;
                ex.LogLUBy = user;
                ex.UpdatedAt = DateTime.Now;
                await db.SaveChangesAsync();
                return Results.Ok(new
                {
                    ex.Id,
                    ex.VinChar,
                    ex.ProductionYear,
                    ex.AssemblyStatus,
                    ex.FlagActive,
                    ex.CreatedDate,
                    ex.CreatedBy,
                    ex.LogLUDateTime,
                    ex.LogLUBy,
                    ex.CreatedAt,
                    ex.UpdatedAt,
                    updated = true
                });
            }
            var r = new VinProductionYear
            {
                OrgId = t.OrgId,
                VinChar = vc,
                ProductionYear = dto.ProductionYear.Trim(),
                AssemblyStatus = asm,
                FlagActive = dto.FlagActive ?? "1",
                CreatedDate = DateTime.Now,
                CreatedBy = user,
                LogLUDateTime = DateTime.Now,
                LogLUBy = user,
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            };
            db.VinProductionYears.Add(r);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.Id,
                r.VinChar,
                r.ProductionYear,
                r.AssemblyStatus,
                r.FlagActive,
                r.CreatedDate,
                r.CreatedBy,
                r.LogLUDateTime,
                r.LogLUBy,
                r.CreatedAt,
                r.UpdatedAt,
                updated = false
            });
        }).RequireAuthorization();


        app.MapPost("/api/vinproductionyears/{vinChar}/{asm}/toggle", async (string vinChar, string asm, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            vinChar = vinChar.Trim().ToUpperInvariant();
            asm = asm.Trim().ToUpperInvariant();
            if (asm == "-") asm = "";
            var x = await db.VinProductionYears.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.VinChar == vinChar && (v.AssemblyStatus ?? "") == asm);
            if (x is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstVINProductionYearNotFound", vinChar, asm });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.LogLUDateTime = DateTime.Now;
            x.LogLUBy = (partnerUserCode ?? "system").Trim();
            x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                x.Id,
                x.VinChar,
                x.AssemblyStatus,
                flagActive = x.FlagActive,
                x.LogLUDateTime,
                x.LogLUBy,
                x.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapDelete("/api/vinproductionyears/{vinChar}/{asm}", async (string vinChar, string asm, AppDbContext db, ITenantContext t) =>
        {
            vinChar = vinChar.Trim().ToUpperInvariant();
            asm = asm.Trim().ToUpperInvariant();
            if (asm == "-") asm = "";
            var x = await db.VinProductionYears.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.VinChar == vinChar && (v.AssemblyStatus ?? "") == asm);
            if (x is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstVINProductionYearNotFound", vinChar, asm });
            db.VinProductionYears.Remove(x);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = vinChar });
        }).RequireAuthorization();


        // ===== BiĂªn Ä‘á»™ tá»‰ lá»‡ Ä‘áº·t hĂ ng/káº¿ hoáº¡ch â€” â›” #389 Há»¢P NHáº¤T SONG SINH Mst_AmplitudeApprOrd: OrderAmplitude â‰¡ AmplitudeApprOrd (FrmMstTiLeDatHangKeHoach).
        // Báº£n chuáº©n port Ä‘Ăºng `_Get`/`_Save` (/api/dms40/amplitude-appr-ord). Route nĂ y lĂ  BĂ DANH: GET Ä‘á»c chuáº©n + tĂªn ÄL/model báº±ng join (nguá»“n chá»‰ lÆ°u MĂƒ);
        // POST = _Save má»™t dĂ²ng (guard ModelCode); /toggle â‡’ 400 (nguá»“n khĂ´ng cĂ³ cá» hiá»‡u lá»±c).
        app.MapGet("/api/orderamplitudes", async (AppDbContext db, ITenantContext t, string? dealer, string? model, string? active) =>
        {
            var q = db.AmplitudeApprOrds.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (active == "0") q = q.Where(x => false);
            var items = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).Take(500)
                .Select(x => new { x.DealerCode,
                    DealerName = db.Dealers.Where(d => d.OrgId == t.OrgId && d.DealerCode == x.DealerCode).Select(d => d.DealerName).FirstOrDefault(),
                    x.ModelCode,
                    ModelName = db.CarModelStds.Where(m => m.OrgId == t.OrgId && m.ModelCode == x.ModelCode).Select(m => m.ModelName).FirstOrDefault(),
                    x.AmplitudeOrdMax, x.AmplitudePlanMax, FlagActive = "1", x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1261 Â§12
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/dms40/amplitude-appr-ord" });
        }).RequireAuthorization();


        app.MapPost("/api/orderamplitudes", async (OrderAmplitudeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n model." });
            if (dto.AmplitudeOrdMax < 0 || dto.AmplitudePlanMax < 0) return Results.BadRequest(new { error = "BiĂªn Ä‘á»™ khĂ´ng há»£p lá»‡." });
            var dl = dto.DealerCode.Trim().ToUpperInvariant(); var md = dto.ModelCode.Trim().ToUpperInvariant();
            if (!await db.CarModelStds.AnyAsync(m => m.OrgId == t.OrgId && m.ModelCode == md))
                return Results.BadRequest(new { error = "Mst_AmplitudeApprOrd_Save_InvalidModelCode", check = new { ModelCode = md } });
            var ex = await db.AmplitudeApprOrds.Where(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.ModelCode == md).ToListAsync();
            db.AmplitudeApprOrds.RemoveRange(ex);   // _Save: xoĂ¡ theo khoĂ¡ Ä‘Ă´i rá»“i chĂ¨n láº¡i
            db.AmplitudeApprOrds.Add(new AmplitudeApprOrd { OrgId = t.OrgId, DealerCode = dl, ModelCode = md, AmplitudeOrdMax = dto.AmplitudeOrdMax, AmplitudePlanMax = dto.AmplitudePlanMax,
                LogLUDateTime = DateTime.Now, LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system" });
            await db.SaveChangesAsync();
            return Results.Ok(new { DealerCode = dl, ModelCode = md, updated = ex.Count > 0 });
        }).RequireAuthorization();


        app.MapPost("/api/orderamplitudes/{dealer}/{model}/toggle", (string dealer, string model) =>
            Results.BadRequest(new { error = "Mst_AmplitudeApprOrd khĂ´ng cĂ³ cá» hiá»‡u lá»±c â€” muá»‘n bá» thĂ¬ XOĂ (_Save FlagIsDelete=1).", route = "/api/dms40/amplitude-appr-ord/save" })).RequireAuthorization();


        // ===== Tham sá»‘ há»‡ thá»‘ng PDI (ParamPdi â€” port 1:1 FrmMst_ParamPDI, Admin/Dealer) =====
        app.MapGet("/api/parampdis", async (AppDbContext db, ITenantContext t, string? code) =>
        {
            var q = db.ParamPdis.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(code)) q = q.Where(x => x.ParamCode.Contains(code!.ToUpper()));
            var items = await q.OrderBy(x => x.ParamCode).Take(500)
                .Select(x => new { x.ParamCode, x.ParamName, x.ParamValue, updatedAt = x.UpdatedAt.ToString("yyyy-MM-dd HH:mm"), x.CreatedAt }).ToListAsync();   // #1261 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo mĂ£ tham sá»‘. RiĂªng DEAL.PDIHOUR: giĂ¡ trá»‹ PHáº¢I lĂ  sá»‘ nguyĂªn (giá»‘ng guard WinForm).
        app.MapPost("/api/parampdis", async (ParamPdiDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ParamCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ tham sá»‘." });
            var code = dto.ParamCode.Trim().ToUpperInvariant();
            var val = (dto.ParamValue ?? "").Trim();
            if (code == "DEAL.PDIHOUR" && (string.IsNullOrEmpty(val) || !int.TryParse(val, out _)))
                return Results.BadRequest(new { error = "Sá»‘ giá» PDI pháº£i lĂ  sá»‘ nguyĂªn!" });
            var ex = await db.ParamPdis.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ParamCode == code);
            if (ex is not null)
            {
                ex.ParamName = dto.ParamName; ex.ParamValue = val; ex.UpdatedAt = DateTime.Now;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.ParamCode, updated = true });
            }
            var r = new ParamPdi { OrgId = t.OrgId, ParamCode = code, ParamName = dto.ParamName, ParamValue = val };
            db.ParamPdis.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.ParamCode, updated = false });
        }).RequireAuthorization();


        app.MapDelete("/api/parampdis/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.ParamPdis.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ParamCode == code);
            if (x is null) return Results.NotFound(new { code });
            db.ParamPdis.Remove(x); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // ===== Danh sĂ¡ch email nháº­n cáº£nh bĂ¡o (WarningEmail â€” port 1:1 FrmMst_Warning_Email, Admin/Product) =====
        app.MapGet("/api/warningemails", async (AppDbContext db, ITenantContext t, string? type, string? active) =>
        {
            var q = db.WarningEmails.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(x => x.WarningType.Contains(type!.ToUpper()));
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(x => x.FlagActive == active);
            var items = await q.OrderBy(x => x.WarningType).Take(500)
                .Select(x => new { x.WarningType, x.WarningName, x.EmailList, x.FlagActive, updatedAt = x.UpdatedAt.ToString("yyyy-MM-dd HH:mm"), x.CreatedAt }).ToListAsync();   // #1261 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo loáº¡i cáº£nh bĂ¡o (Mst_EmailStaffWarning_Update): má»—i loáº¡i 1 danh sĂ¡ch email; nháº­p láº¡i = cáº­p nháº­t.
        app.MapPost("/api/warningemails", async (WarningEmailDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.WarningType)) return Results.BadRequest(new { error = "ChÆ°a chá»n loáº¡i cáº£nh bĂ¡o." });
            if (string.IsNullOrWhiteSpace(dto.EmailList)) return Results.BadRequest(new { error = "Vui lĂ²ng nháº­p danh sĂ¡ch email!" });
            var type = dto.WarningType.Trim().ToUpperInvariant();
            var ex = await db.WarningEmails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarningType == type);
            if (ex is not null)
            {
                ex.WarningName = dto.WarningName; ex.EmailList = dto.EmailList.Trim(); ex.FlagActive = "1"; ex.UpdatedAt = DateTime.Now;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.WarningType, updated = true });
            }
            var r = new WarningEmail { OrgId = t.OrgId, WarningType = type, WarningName = dto.WarningName, EmailList = dto.EmailList.Trim(), FlagActive = "1" };
            db.WarningEmails.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.WarningType, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/warningemails/{type}/toggle", async (string type, AppDbContext db, ITenantContext t) =>
        {
            type = type.Trim().ToUpperInvariant();
            var x = await db.WarningEmails.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.WarningType == type);
            if (x is null) return Results.NotFound(new { type });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { x.WarningType, flagActive = x.FlagActive });
        }).RequireAuthorization();


        // ===== Háº¡n má»©c sá»‘ ngĂ y trá»… váº­n táº£i (DelayTransport â€” port 1:1 FrmMst_QuanLyHanMucDoTreVanTai, Admin/Product) =====
        app.MapGet("/api/delaytransports", async (AppDbContext db, ITenantContext t, string? dealer, string? storage, string? active) =>
        {
            var q = db.DelayTransports.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(storage)) q = q.Where(x => x.StorageCode == storage);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(x => x.FlagActive == active);
            var items = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.StorageCode).Take(500)
                .Select(x => new { x.DealerCode, x.DealerName, x.StorageCode, x.StorageName, x.DelayDays, x.FlagActive, x.CreatedAt }).ToListAsync();   // #1294 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo (Ä‘áº¡i lĂ½ + kho): má»—i cáº·p 1 háº¡n má»©c sá»‘ ngĂ y trá»…; nháº­p láº¡i = cáº­p nháº­t.
        app.MapPost("/api/delaytransports", async (DelayTransportDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });
            if (string.IsNullOrWhiteSpace(dto.StorageCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n kho." });
            if (dto.DelayDays < 0) return Results.BadRequest(new { error = "Sá»‘ ngĂ y trá»… khĂ´ng há»£p lá»‡." });
            var dl = dto.DealerCode.Trim().ToUpperInvariant(); var st = dto.StorageCode.Trim().ToUpperInvariant();
            var ex = await db.DelayTransports.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.StorageCode == st);
            if (ex is not null)
            {
                ex.DealerName = dto.DealerName; ex.StorageName = dto.StorageName; ex.DelayDays = dto.DelayDays; ex.FlagActive = "1";
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.DealerCode, ex.StorageCode, updated = true });
            }
            var r = new DelayTransport { OrgId = t.OrgId, DealerCode = dl, DealerName = dto.DealerName, StorageCode = st, StorageName = dto.StorageName, DelayDays = dto.DelayDays, FlagActive = "1" };
            db.DelayTransports.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.DealerCode, r.StorageCode, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/delaytransports/{dealer}/{storage}/toggle", async (string dealer, string storage, AppDbContext db, ITenantContext t) =>
        {
            dealer = dealer.Trim().ToUpperInvariant(); storage = storage.Trim().ToUpperInvariant();
            var x = await db.DelayTransports.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.DealerCode == dealer && v.StorageCode == storage);
            if (x is null) return Results.NotFound(new { dealer, storage });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { x.DealerCode, x.StorageCode, flagActive = x.FlagActive });
        }).RequireAuthorization();


        // ===== Chi phĂ­ lÆ°u kho theo kho + loáº¡i chi phĂ­ (InventoryCost â€” port 1:1 FrmMst_QuanLyChiPhiLuuKho, Admin/Product) =====
        app.MapGet("/api/inventorycosts", async (AppDbContext db, ITenantContext t, string? storage, string? costType, string? active) =>
        {
            var q = db.InventoryCosts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(storage)) q = q.Where(x => x.StorageCode == storage);
            if (!string.IsNullOrWhiteSpace(costType)) q = q.Where(x => x.CostTypeCode == costType);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(x => x.FlagActive == active);
            var items = await q.OrderBy(x => x.StorageCode).ThenBy(x => x.CostTypeCode).Take(500)
                .Select(x => new { x.StorageCode, x.StorageName, x.CostTypeCode, x.CostTypeName, x.UnitPrice, x.FlagActive, x.CreatedAt }).ToListAsync();   // #1294 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo (kho + loáº¡i chi phĂ­): má»—i cáº·p 1 Ä‘Æ¡n giĂ¡; nháº­p láº¡i = cáº­p nháº­t.
        app.MapPost("/api/inventorycosts", async (InventoryCostDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.StorageCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n kho." });
            if (string.IsNullOrWhiteSpace(dto.CostTypeCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n loáº¡i chi phĂ­." });
            if (dto.UnitPrice < 0) return Results.BadRequest(new { error = "ÄÆ¡n giĂ¡ khĂ´ng há»£p lá»‡." });
            var st = dto.StorageCode.Trim().ToUpperInvariant(); var ct = dto.CostTypeCode.Trim().ToUpperInvariant();
            var ex = await db.InventoryCosts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StorageCode == st && x.CostTypeCode == ct);
            if (ex is not null)
            {
                ex.StorageName = dto.StorageName; ex.CostTypeName = dto.CostTypeName; ex.UnitPrice = dto.UnitPrice; ex.FlagActive = "1";
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.StorageCode, ex.CostTypeCode, updated = true });
            }
            var r = new InventoryCost { OrgId = t.OrgId, StorageCode = st, StorageName = dto.StorageName, CostTypeCode = ct, CostTypeName = dto.CostTypeName, UnitPrice = dto.UnitPrice, FlagActive = "1" };
            db.InventoryCosts.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.StorageCode, r.CostTypeCode, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/inventorycosts/{storage}/{costType}/toggle", async (string storage, string costType, AppDbContext db, ITenantContext t) =>
        {
            storage = storage.Trim().ToUpperInvariant(); costType = costType.Trim().ToUpperInvariant();
            var x = await db.InventoryCosts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.StorageCode == storage && v.CostTypeCode == costType);
            if (x is null) return Results.NotFound(new { storage, costType });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { x.StorageCode, x.CostTypeCode, flagActive = x.FlagActive });
        }).RequireAuthorization();


        // ===== ÄÆ¡n giĂ¡ thiáº¿t bá»‹ GPS theo há»£p Ä‘á»“ng (GpsUnitPrice â€” port 1:1 FrmMst_UnitPriceGPS, Admin/Product) =====
        // â›” Há»¢P NHáº¤T THá»°C THá»‚ SONG TRĂ™NG (ca thá»© 6 â€” CUá»I cá»§a sweep, #59): khá»‘i nĂ y trÆ°á»›c Ä‘Ă¢y ghi vĂ o
        // `GpsUnitPrice` RIĂNG, trong khi `/api/unitpricegps` ghi vĂ o `MstUnitPriceGPS` â€”
        // **cĂ¹ng báº£ng nguá»“n `Mst_UnitPriceGPS`**, cá»™t gáº§n nhÆ° y há»‡t. Nay dĂ¹ng CHUNG má»™t báº£ng.
        app.MapGet("/api/gpsunitprices", async (AppDbContext db, ITenantContext t, string? contract, string? active) =>
        {
            var qy = db.MstUnitPriceGpsItems.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(contract)) qy = qy.Where(x => x.ContractNo.Contains(contract!));
            if (!string.IsNullOrWhiteSpace(active)) qy = qy.Where(x => x.FlagActive == active);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.Id, x.ContractNo, x.UnitPrice, x.FlagActive,
                effStartDate = x.EffStartDate.HasValue ? x.EffStartDate.Value.ToString("yyyy-MM-dd") : "",
                x.UpdatedAt, x.LogLUDateTime, x.LogLUBy   // #1422 Â§12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo sá»‘ há»£p Ä‘á»“ng. Guard cá»§a nguá»“n (Mst_UnitPriceGPS_Save): sá»‘ HÄ + **ngĂ y hiá»‡u lá»±c** + Ä‘Æ¡n giĂ¡
        // Ä‘á»u Báº®T BUá»˜C, Ä‘Æ¡n giĂ¡ khĂ´ng Ă¢m; lÆ°u xong nguá»“n set FlagActive = "1".
        app.MapPost("/api/gpsunitprices", async (GpsUnitPriceDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ContractNo)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ há»£p Ä‘á»“ng." });
            if (dto.UnitPrice < 0) return Results.BadRequest(new { error = "ÄÆ¡n giĂ¡ khĂ´ng há»£p lá»‡." });
            if (dto.EffStartDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y hiá»‡u lá»±c." });
            var no = dto.ContractNo.Trim();
            var ex = await db.MstUnitPriceGpsItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractNo == no);
            var updated = ex is not null;
            if (ex is null) { ex = new MstUnitPriceGPS { OrgId = t.OrgId, ContractNo = no }; db.MstUnitPriceGpsItems.Add(ex); }
            ex.UnitPrice = dto.UnitPrice; ex.EffStartDate = dto.EffStartDate;
            ex.FlagActive = "1";                       // nguá»“n luĂ´n set Flag.Active khi lÆ°u
            ex.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { ex.ContractNo, updated });
        }).RequireAuthorization();


        app.MapPost("/api/gpsunitprices/{contract}/toggle", async (string contract, AppDbContext db, ITenantContext t) =>
        {
            contract = contract.Trim();
            var x = await db.MstUnitPriceGpsItems.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ContractNo == contract);
            if (x is null) return Results.NotFound(new { contract });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1"; x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.ContractNo, flagActive = x.FlagActive });
        }).RequireAuthorization();

        app.MapGet("/api/invoiceids", async (AppDbContext db, ITenantContext t, string? type, string? active) =>
        {
            var q = db.InvoiceIDs.Where(i => i.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(i => i.InvoiceIDType == type);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(i => i.FlagActive == active);
            var items = await q.OrderByDescending(i => i.Id).Take(500).Select(i => new { i.InvoiceIDCode, i.InvoiceIDType, i.EffectiveDate, i.FlagActive, i.CreatedAt }).ToListAsync();   // #1294 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/invoiceids", async (InvoiceIDDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.InvoiceIDType) || !_invIdTypes.Contains(dto.InvoiceIDType))
                return Results.BadRequest(new { error = "Loáº¡i HÄ = HTC | HTCLD | TCG." });
            if (string.IsNullOrWhiteSpace(dto.InvoiceIDCode)) return Results.BadRequest(new { error = $"Sá»‘ hiá»‡u hĂ³a Ä‘Æ¡n {dto.InvoiceIDType} báº¯t buá»™c nháº­p" });
            if (dto.EffectiveDate is null) return Results.BadRequest(new { error = "NgĂ y hiá»‡u lá»±c báº¯t buá»™c nháº­p" });
            if (dto.EffectiveDate.Value.Date < DateTime.Now.Date) return Results.BadRequest(new { error = "NgĂ y hiá»‡u lá»±c khĂ´ng há»£p lá»‡ (khĂ´ng Ä‘Æ°á»£c trong quĂ¡ khá»©)." });
            var code = dto.InvoiceIDCode.Trim();
            if (await db.InvoiceIDs.AnyAsync(i => i.OrgId == t.OrgId && i.InvoiceIDType == dto.InvoiceIDType && i.InvoiceIDCode == code))
                return Results.BadRequest(new { error = $"Sá»‘ hiá»‡u {code} loáº¡i {dto.InvoiceIDType} Ä‘Ă£ tá»“n táº¡i!" });
            var i2 = new InvoiceID { OrgId = t.OrgId, InvoiceIDCode = code, InvoiceIDType = dto.InvoiceIDType, EffectiveDate = dto.EffectiveDate.Value, FlagActive = "1", CreatedDate = DateTime.Now, CreatedBy = "system", LogLUDateTime = DateTime.Now, LogLUBy = "system" };   // #B188 nguon ghi du 4 cot vet sua
            db.InvoiceIDs.Add(i2); await db.SaveChangesAsync();
            return Results.Ok(new { i2.InvoiceIDCode, i2.InvoiceIDType, message = "ÄĂ£ thĂªm má»›i thĂ nh cĂ´ng" });
        }).RequireAuthorization();


        app.MapPost("/api/invoiceids/{type}/{code}/toggle", async (string type, string code, AppDbContext db, ITenantContext t) =>
        {
            type = type.Trim().ToUpperInvariant(); code = code.Trim();
            var i = await db.InvoiceIDs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InvoiceIDType == type && x.InvoiceIDCode == code);
            if (i is null) return Results.NotFound(new { type, code });
            i.FlagActive = i.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { i.InvoiceIDCode, i.InvoiceIDType, flagActive = i.FlagActive });
        }).RequireAuthorization();


        // ===== PhĂ¢n bá»• xe theo vĂ¹ng (CarAllocationByArea â€” port 1:1 FrmMst_CarAllocationByArea, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/carallocations", async (AppDbContext db, ITenantContext t, string? model, string? active) =>
        {
            var q = db.CarAllocationByAreas.Where(a => a.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(a => a.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(a => a.FlagActive == active);
            var items = await q.OrderByDescending(a => a.Id).Take(500).Select(a => new { a.ModelCode, a.SpecCode, a.MBPercent, a.MTPercent, a.MNPercent, a.FlagActive, a.CreatedAt }).ToListAsync();   // #1262 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/carallocations", async (CarAllocationDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "MĂ£ Model khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" });
            if (string.IsNullOrWhiteSpace(dto.SpecCode)) return Results.BadRequest(new { error = "MĂ£ Spec khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" });
            if (dto.MBPercent < 0 || dto.MTPercent < 0 || dto.MNPercent < 0) return Results.BadRequest(new { error = "Tá»· lá»‡ khĂ´ng há»£p lá»‡." });
            if (dto.MBPercent + dto.MTPercent + dto.MNPercent != 100) return Results.BadRequest(new { error = "Tá»•ng tá»· lá»‡ 3 miá»n pháº£i = 100%!" });
            var md = dto.ModelCode.Trim().ToUpperInvariant(); var sp = dto.SpecCode.Trim().ToUpperInvariant();
            var ex = await db.CarAllocationByAreas.FirstOrDefaultAsync(a => a.OrgId == t.OrgId && a.ModelCode == md && a.SpecCode == sp);
            if (ex is not null) { ex.MBPercent = dto.MBPercent; ex.MTPercent = dto.MTPercent; ex.MNPercent = dto.MNPercent; ex.FlagActive = "1"; await db.SaveChangesAsync(); return Results.Ok(new { ex.ModelCode, ex.SpecCode, updated = true }); }
            var a2 = new CarAllocationByArea { OrgId = t.OrgId, ModelCode = md, SpecCode = sp, MBPercent = dto.MBPercent, MTPercent = dto.MTPercent, MNPercent = dto.MNPercent, FlagActive = "1" };
            db.CarAllocationByAreas.Add(a2); await db.SaveChangesAsync();
            return Results.Ok(new { a2.ModelCode, a2.SpecCode, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/carallocations/{model}/{spec}/toggle", async (string model, string spec, AppDbContext db, ITenantContext t) =>
        {
            model = model.Trim().ToUpperInvariant(); spec = spec.Trim().ToUpperInvariant();
            var a = await db.CarAllocationByAreas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && x.SpecCode == spec);
            if (a is null) return Results.NotFound(new { model, spec });
            a.FlagActive = a.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { a.ModelCode, a.SpecCode, flagActive = a.FlagActive });
        }).RequireAuthorization();


        // ===== MĂ£ OCN xe (CarOCN â€” port 1:1 FrmCarOCN, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/carocns", async (AppDbContext db, ITenantContext t, string? model, string? active, string? q) =>
        {
            var query = db.CarOCNs.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) query = query.Where(c => c.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(c => c.FlagActive == active);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(c => c.OCNCode.Contains(q) || (c.OCNDesc != null && c.OCNDesc.Contains(q)));
            var items = await query.OrderByDescending(c => c.Id).Take(500).Select(c => new { c.OCNCode, c.ModelCode, c.OCNDesc, c.FlagActive, c.CreatedAt }).ToListAsync();   // #1262 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/carocns", async (CarOCNDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.OCNCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ OCN." });
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p model." });
            // audit 2026-09-03: nguá»“n (gviewDbAdvancedOption_ValidatingEditor/gviewExcel_ValidatingEditor) báº¯t buá»™c
            // Má»ŒI cá»™t editable khĂ´ng rá»—ng, ká»ƒ cáº£ OCN_Desc â€” port trÆ°á»›c Ä‘á»ƒ OCNDesc optional.
            if (string.IsNullOrWhiteSpace(dto.OCNDesc)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ´ táº£ OCN." });
            var oc = dto.OCNCode.Trim().ToUpperInvariant(); var md = dto.ModelCode.Trim().ToUpperInvariant();
            if (await db.CarOCNs.AnyAsync(c => c.OrgId == t.OrgId && c.OCNCode == oc && c.ModelCode == md))
                return Results.BadRequest(new { error = $"OCN {oc} cá»§a model {md} Ä‘Ă£ tá»“n táº¡i!" });
            var c = new CarOCN { OrgId = t.OrgId, OCNCode = oc, ModelCode = md, OCNDesc = dto.OCNDesc, FlagActive = "1" };
            db.CarOCNs.Add(c); await db.SaveChangesAsync();
            return Results.Ok(new { c.OCNCode, c.ModelCode });
        }).RequireAuthorization();


        app.MapPost("/api/carocns/{model}/{code}/toggle", async (string model, string code, AppDbContext db, ITenantContext t) =>
        {
            model = model.Trim().ToUpperInvariant(); code = code.Trim().ToUpperInvariant();
            var c = await db.CarOCNs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && x.OCNCode == code);
            if (c is null) return Results.NotFound(new { model, code });
            c.FlagActive = c.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { c.OCNCode, c.ModelCode, flagActive = c.FlagActive });
        }).RequireAuthorization();



        // ===== NgĂ¢n hĂ ng Ä‘áº¡i lĂ½ (DealerBank â€” port 1:1 FrmDealerBank, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/dealerbanks", async (AppDbContext db, ITenantContext t, string? dealer, string? bank, string? active) =>
        {
            var q = db.DealerBanks.Where(b => b.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(b => b.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(b => b.BankCode == bank);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(b => b.FlagActive == active);
            var items = await q.OrderByDescending(b => b.Id).Take(500)
                .Select(b => new { b.BankCode, b.DealerCode, b.BankBranchCode, b.BankBranchName,
                    b.CreditContractNo, b.CreditContractDate, b.CreditAmount,
                    b.FlagBankGrt, b.FlagBankPmt, b.FlagActive,
                    b.Remark, b.LogLUDateTime, b.LogLUBy, b.CreatedAt }).ToListAsync();   // #1263 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealerbanks", async (DealerBankDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // audit 2026-09-03: bá»• sung guard Ä‘Ăºng nguá»“n FrmDealerBank.btnImport_Click/gviewDb_ValidateRow
            if (string.IsNullOrWhiteSpace(dto.BankCode)) return Results.BadRequest(new { error = "MĂ£ ngĂ¢n hĂ ng khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "MĂ£ Ä‘áº¡i lĂ½ khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng!" });
            var bk = dto.BankCode.Trim().ToUpperInvariant(); var dl = dto.DealerCode.Trim().ToUpperInvariant();
            // #324 Ä‘á»c danh má»¥c ngĂ¢n hĂ ng tá»« báº£ng riĂªng MstBanks (trÆ°á»›c Ä‘á»c báº£ng chung Masters.Category="Bank" â‡’ 2 nguá»“n sá»± tháº­t).
            if (!await db.MstBanks.AnyAsync(m => m.OrgId == t.OrgId && m.BankCode == bk && m.FlagActive == "1"))
                return Results.BadRequest(new { error = $"MĂ£ ngĂ¢n hĂ ng {bk} khĂ´ng há»£p lá»‡!" });
            if (!await db.Dealers.AnyAsync(d => d.OrgId == t.OrgId && d.DealerCode == dl && d.Status == "1"))
                return Results.BadRequest(new { error = $"MĂ£ Ä‘áº¡i lĂ½ {dl} khĂ´ng há»£p lá»‡!" });
            if (dto.CreditAmount < 0) return Results.BadRequest(new { error = "Pháº£i >= 0!" });
            if (!string.IsNullOrWhiteSpace(dto.FlagBankGrt) && dto.FlagBankGrt != "0" && dto.FlagBankGrt != "1")
                return Results.BadRequest(new { error = "Kiá»ƒu dá»¯ liá»‡u khĂ´ng chĂ­nh xĂ¡c" });
            if (!string.IsNullOrWhiteSpace(dto.FlagBankPmt) && dto.FlagBankPmt != "0" && dto.FlagBankPmt != "1")
                return Results.BadRequest(new { error = "Kiá»ƒu dá»¯ liá»‡u khĂ´ng chĂ­nh xĂ¡c" });
            if (await db.DealerBanks.AnyAsync(b => b.OrgId == t.OrgId && b.BankCode == bk && b.DealerCode == dl))
                return Results.BadRequest(new { error = $"NgĂ¢n hĂ ng {bk} cá»§a Ä‘áº¡i lĂ½ {dl} Ä‘Ă£ tá»“n táº¡i!" });
            var b = new DealerBank
            {
                OrgId = t.OrgId, BankCode = bk, DealerCode = dl, BankBranchCode = dto.BankBranchCode, BankBranchName = dto.BankBranchName,
                CreditContractNo = dto.CreditContractNo, CreditContractDate = dto.CreditContractDate,
                CreditAmount = dto.CreditAmount, FlagBankGrt = dto.FlagBankGrt ?? "0", FlagBankPmt = dto.FlagBankPmt ?? "0", FlagActive = "1",
                // đŸ”´ #133 parity Mst_BankDealer (KHĂ”NG pháº£i Mst_DealerBank â€” báº£ng tĂªn Ä‘Ă³ khĂ´ng tá»“n táº¡i):
                //    nguá»“n ghi thĂªm Remark + dáº¥u váº¿t sá»­a (Biz.HTC.WH.cs:4966-4968).
                Remark = dto.Remark,
                LogLUDateTime = DateTime.Now,
                LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"
            };
            db.DealerBanks.Add(b); await db.SaveChangesAsync();
            return Results.Ok(new { b.BankCode, b.DealerCode });
        }).RequireAuthorization();


        app.MapPost("/api/dealerbanks/{dealer}/{bank}/toggle", async (string dealer, string bank, AppDbContext db, ITenantContext t) =>
        {
            dealer = dealer.Trim().ToUpperInvariant(); bank = bank.Trim().ToUpperInvariant();
            var b = await db.DealerBanks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.BankCode == bank);
            if (b is null) return Results.NotFound(new { dealer, bank });
            b.FlagActive = b.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { b.BankCode, b.DealerCode, flagActive = b.FlagActive });
        }).RequireAuthorization();


        // ===== NgÆ°á»¡ng tá»“n kho Ä‘áº¡i lĂ½ (DealerInventoryThreshold â€” port 1:1 FrmMst_DealerInventoryThreshold, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/dealerinvthresholds", async (AppDbContext db, ITenantContext t, string? dealer, string? model, string? active) =>
        {
            var q = db.DealerInventoryThresholds.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(x => x.FlagActive == active);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new { x.DealerCode, x.ModelCode, x.Qty, x.FlagActive, x.CreatedAt }).ToListAsync();   // #1263 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealerinvthresholds", async (DealerInvThresholdDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ Ä‘áº¡i lĂ½." });
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p model." });
            if (dto.Qty < 0) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng ngÆ°á»¡ng khĂ´ng há»£p lá»‡." });
            var dl = dto.DealerCode.Trim().ToUpperInvariant(); var md = dto.ModelCode.Trim().ToUpperInvariant();
            var ex = await db.DealerInventoryThresholds.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.ModelCode == md);
            if (ex is not null) { ex.Qty = dto.Qty; ex.FlagActive = "1"; await db.SaveChangesAsync(); return Results.Ok(new { ex.DealerCode, ex.ModelCode, ex.Qty, updated = true }); }
            var x2 = new DealerInventoryThreshold { OrgId = t.OrgId, DealerCode = dl, ModelCode = md, Qty = dto.Qty, FlagActive = "1" };
            db.DealerInventoryThresholds.Add(x2); await db.SaveChangesAsync();
            return Results.Ok(new { x2.DealerCode, x2.ModelCode, x2.Qty, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/dealerinvthresholds/{dealer}/{model}/toggle", async (string dealer, string model, AppDbContext db, ITenantContext t) =>
        {
            dealer = dealer.Trim().ToUpperInvariant(); model = model.Trim().ToUpperInvariant();
            var x = await db.DealerInventoryThresholds.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.DealerCode == dealer && v.ModelCode == model);
            if (x is null) return Results.NotFound(new { dealer, model });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { x.DealerCode, x.ModelCode, flagActive = x.FlagActive });
        }).RequireAuthorization();


        // ===== #B148/#B149/#B150 Äá»I CHIáº¾U PARITY + VĂ Cá»¤M NGÆ¯á» NG Tá»’N Äáº I LĂ =====
        //       nguá»“n `Mst_DealerInventoryThreshold_GetX` / `_Update` / `_Delete` (`DMS40/0.01.Master.cs`)
        // Trace LIVE: WS64 `:97481` (Get) Â· `:97622` (Update) Â· `:97695` (Delete) Â· `:97551` (CreateMulti).
        // **3B Ä‘o theo dáº£i dĂ²ng tÆ°á»ng minh, khá»›p cáº£ 2 mĂ¡y**:
        //   `12674,12833 / 7496ac4ee9c1118a035b7157a7183992`  (`GetX` â€” thĂ¢n tháº­t, dĂ¹ng chung cho `_Get` vĂ  `_GetWH`)
        //   `12834,13003 / b87aecb2843bfa5d03deb7356f8c993c`  (`_Update`)
        //   `13004,13143 / 9fec5d8d166100e3885d46c3c1660043`  (`_Delete`)
        // đŸ“Œ MĂ n nĂ y **Ä‘Ă£ port tá»« trÆ°á»›c** (`/api/dealerinvthresholds` â€¦). LÆ°á»£t nĂ y **Ä‘á»c nguá»“n rá»“i Ä‘á»‘i chiáº¿u**
        //   vĂ  tĂ¬m ra **Bá»N gap tháº­t** â€” vĂ¡ ba, ghi ná»£ má»™t:
        // đŸ”´ **GAP 1 â€” `_Update` cá»§a nguá»“n lĂ  Cáº¬P NHáº¬T Tá»ªNG PHáº¦N, port cÅ© ghi Ä‘Ă¨ cáº£ cá»¥m**:
        //     nguá»“n dá»±ng `alColumnEffective` theo cá» `strFt_Cols_Upd.Contains("â€¦DealerCode"/"â€¦ModelCode"/
        //     "â€¦Qty"/"â€¦FlagActive")` â‡’ **chá»‰ cá»™t Ä‘Æ°á»£c yĂªu cáº§u má»›i bá»‹ ghi**.
        //     Port cÅ© (`POST /api/dealerinvthresholds`) lĂ  upsert Ä‘áº·t luĂ´n `FlagActive = "1"` â‡’ **sá»­a sá»‘ lÆ°á»£ng
        //     cÅ©ng Báº¬T Láº I báº£n Ä‘Ă£ táº¯t** â€” hĂ nh vi nguá»“n khĂ´ng cĂ³. â‡’ thĂªm `PUT` cáº­p nháº­t tá»«ng pháº§n (#B149).
        // đŸ”´ **GAP 2 â€” thiáº¿u háº³n Ä‘Æ°á»ng XOĂ**: nguá»“n `_Delete` **xoĂ¡ THáº¬T** (`dt.Rows[0].Delete()` rá»“i
        //     `SaveData`), khĂ´ng pháº£i Ä‘á»•i cá». Port cÅ© chá»‰ cĂ³ `/toggle`. â‡’ thĂªm `DELETE` (#B150).
        //     â ï¸ Äá»‘i chiáº¿u **#B117**: hĂ m tĂªn `â€¦_Deleted` bĂªn hoĂ¡ Ä‘Æ¡n **KHĂ”NG xoĂ¡** mĂ  Ä‘á»•i tráº¡ng thĂ¡i.
        //       â‡’ **TĂªn khĂ´ng quyáº¿t Ä‘á»‹nh hĂ nh vi** â€” pháº£i Ä‘á»c thĂ¢n (luáº­t `C0-â€¦sextusdecimus`).
        // đŸ”´ **GAP 3 â€” thiáº¿u cá»™t váº¿t sá»­a**: nguá»“n thĂªm `LogLUDateTime` + `LogLUBy` vĂ o `alColumnEffective`
        //     **vĂ´ Ä‘iá»u kiá»‡n** á»Ÿ cáº£ `_Update` láº«n `_Delete`. â‡’ Â§12 bá»• sung hai cá»™t (entity + Seeder + response).
        //     â ï¸ **Lá»—i Ä‘á»‹nh dáº¡ng CĂ“ THáº¬T trong nguá»“n**: `DateTime.Now.ToString(**"yyyyMMddHH:mm:ss"**)` â€”
        //       **thiáº¿u dáº¥u phĂ¢n cĂ¡ch ngĂ y vĂ  khoáº£ng tráº¯ng** â‡’ chuá»—i kiá»ƒu `2026090814:23:11`.
        //       CĂ¹ng file cĂ³ **77** chá»— dĂ¹ng Ä‘Ăºng `"yyyy-MM-dd HH:mm:ss"`, chá»‰ **1** chá»— nĂ y sai;
        //       `Biz.HTC.WH.cs` cĂ³ thĂªm **10** chá»— cĂ¹ng lá»—i. **KHĂ”NG port lá»—i nĂ y** â€” MiniHTC ghi
        //       `DateTime` tháº­t; ghi nháº­n Ä‘á»ƒ nghiá»‡p vá»¥ sá»­a nguá»“n.
        // đŸ”´ **GAP 4 (ghi ná»£, chÆ°a vĂ¡)** â€” `_Get` cá»§a nguá»“n cĂ³ **phĂ¢n trang `MyIdxSeq` + báº£ng `MySummaryTable`
        //     vá»›i `MyCount` Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang**; port cÅ© `Take(500)` cá»©ng vĂ  **khĂ´ng tráº£ tá»•ng sá»‘**
        //     â‡’ giao diá»‡n khĂ´ng biáº¿t cĂ²n bao nhiĂªu dĂ²ng. VĂ¡ ngay á»Ÿ #B148 báº±ng `recordStart/recordCount`.
        // âœ… Guard nguá»“n giá»¯ nguyĂªn: `_Update`/`_Delete` gá»i `Mst_DealerInventoryThreshold_CheckDB(â€¦,
        //    TConst.Flag.Active)` â‡’ **chá»‰ thao tĂ¡c Ä‘Æ°á»£c trĂªn báº£n Ä‘ang hiá»‡u lá»±c**.
        // âœ… Nguá»“n ghi **cáº£ `_dbMain` vĂ  `_dbWH`** (`SaveData` hai láº§n) â€” MiniHTC má»™t CSDL.
        app.MapGet("/api/dealerinvthresholds/paged", async (
            AppDbContext db, ITenantContext t, string? dealer, string? model, string? active,
            int? recordStart, int? recordCount) =>
        {
            var q = db.DealerInventoryThresholds.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer.Trim());
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model.Trim());
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(x => x.FlagActive == active.Trim());

            // đŸ”´ Nguá»“n sáº¯p `order by mmi.DealerCode, mmi.ModelCode` (tÄƒng dáº§n) â€” KHĂ”NG pháº£i theo Id giáº£m dáº§n.
            var all = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;                                   // Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_DealerInventoryThreshold = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.DealerCode, x.ModelCode, x.Qty, x.FlagActive, x.LogLUDateTime, x.LogLUBy
                }),
                recordStart = start, recordCount = count,
                gap4Note = "GAP 4 (da va o day): _Get cua nguon co phan trang MyIdxSeq + bang MySummaryTable voi MyCount DEM TRUOC KHI CAT TRANG; port cu Take(500) cung va KHONG tra tong so => giao dien khong biet con bao nhieu dong.",
                orderNote = "Nguon sap 'order by mmi.DealerCode, mmi.ModelCode' (TANG DAN) - port cu sap theo Id GIAM DAN."
            });
        }).RequireAuthorization();


        app.MapPut("/api/dealerinvthresholds/{dealer}/{model}", async (
            string dealer, string model, DealerInvThresholdUpdDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dl = (dealer ?? "").Trim().ToUpperInvariant();
            var md = (model ?? "").Trim().ToUpperInvariant();
            var x = await db.DealerInventoryThresholds
                .FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.DealerCode == dl && v.ModelCode == md);
            if (x is null) return Results.NotFound(new { dealer = dl, model = md });

            // âœ… Guard nguá»“n: CheckDB(..., TConst.Flag.Active) â‡’ chá»‰ sá»­a Ä‘Æ°á»£c báº£n ÄANG HIá»†U Lá»°C.
            if (x.FlagActive != "1")
                return Results.BadRequest(new
                {
                    error = "Mst_DealerInventoryThreshold_Update",
                    check = new { x.DealerCode, x.ModelCode, x.FlagActive },
                    note = "Nguon goi Mst_DealerInventoryThreshold_CheckDB(..., TConst.Flag.Active) => CHI thao tac duoc tren ban dang hieu luc."
                });

            // đŸ”´ Cáº¬P NHáº¬T Tá»ªNG PHáº¦N â€” chá»‰ cá»™t Ä‘Æ°á»£c gá»­i má»›i ghi (Ä‘Ăºng `alColumnEffective` cá»§a nguá»“n).
            var written = new List<string>();
            if (dto.Qty is not null) { x.Qty = dto.Qty.Value; written.Add("Qty"); }
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) { x.FlagActive = dto.FlagActive.Trim(); written.Add("FlagActive"); }
            // LogLU* luĂ´n ghi (vĂ´ Ä‘iá»u kiá»‡n, Ä‘Ăºng nguá»“n).
            x.LogLUDateTime = DateTime.Now; written.Add("LogLUDateTime");
            x.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; written.Add("LogLUBy");
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                x.DealerCode, x.ModelCode, x.Qty, x.FlagActive, x.LogLUDateTime, x.LogLUBy,
                columnsWritten = written,
                partialUpdateNote = "CAP NHAT TUNG PHAN: nguon dung alColumnEffective theo co strFt_Cols_Upd.Contains('...DealerCode'/'...ModelCode'/'...Qty'/'...FlagActive') => CHI cot duoc yeu cau moi bi ghi. Port cu (POST /api/dealerinvthresholds) la upsert dat luon FlagActive = '1' => SUA SO LUONG CUNG BAT LAI ban da tat - hanh vi nguon KHONG CO.",
                logLuNote = "Nguon them LogLUDateTime + LogLUBy vao alColumnEffective VO DIEU KIEN. LOI DINH DANG CO THAT trong nguon: DateTime.Now.ToString('yyyyMMddHH:mm:ss') - THIEU dau phan cach ngay va khoang trang => chuoi kieu '2026090814:23:11'. Cung file co 77 cho dung dung 'yyyy-MM-dd HH:mm:ss', chi 1 cho nay sai; Biz.HTC.WH.cs co them 10 cho cung loi. KHONG port loi nay.",
                twoDbNote = "Nguon SaveData HAI LAN (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        app.MapDelete("/api/dealerinvthresholds/{dealer}/{model}", async (
            string dealer, string model, AppDbContext db, ITenantContext t) =>
        {
            var dl = (dealer ?? "").Trim().ToUpperInvariant();
            var md = (model ?? "").Trim().ToUpperInvariant();
            var x = await db.DealerInventoryThresholds
                .FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.DealerCode == dl && v.ModelCode == md);
            if (x is null) return Results.NotFound(new { dealer = dl, model = md });

            if (x.FlagActive != "1")
                return Results.BadRequest(new
                {
                    error = "Mst_DealerInventoryThreshold_Delete",
                    check = new { x.DealerCode, x.ModelCode, x.FlagActive },
                    note = "Nguon goi CheckDB(..., TConst.Flag.Active) truoc khi xoa."
                });

            // đŸ”´ XOĂ THáº¬T â€” nguá»“n `dt.Rows[0].Delete()` rá»“i SaveData, KHĂ”NG pháº£i Ä‘á»•i cá».
            db.DealerInventoryThresholds.Remove(x);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = true, dealerCode = dl, modelCode = md,
                hardDeleteNote = "XOA THAT: nguon chay dt_Mst_DealerInventoryThreshold.Rows[0].Delete() roi SaveData - KHONG phai doi co. Doi chieu #B117: ham ten '..._Deleted' ben hoa don thi KHONG xoa ma doi trang thai => TEN KHONG QUYET DINH HANH VI, phai doc than (luat C0-...sextusdecimus).",
                twoDbNote = "Nguon SaveData HAI LAN (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        // ===== #B151/#B152 NGÆ¯á» NG BĂN HĂ€NG THEO Äáº I LĂ Ă— MODEL â€” `Mst_MngRateTonKhoBanHang_Get` / `_Save`
        //       (`DMS40/0.01.Master.cs`) =====
        // Trace LIVE: WS64 chá»‰ cĂ³ **HAI cá»­a** cho cá»¥m nĂ y â€” `_Get` vĂ  `_Save` (khĂ´ng cĂ³ `_Update`/`_Delete`
        //   riĂªng; xoĂ¡ Ä‘i kĂ¨m `_Save` qua cá»). **3B Ä‘o theo dáº£i dĂ²ng tÆ°á»ng minh, khá»›p cáº£ 2 mĂ¡y**:
        //   `7288,7524 / 9e9962fa54f8350ea064e4fecb7874d1`  (`_Get`)
        //   `7525,7838 / 01366eb32abda53d25e3a73b08a83a9b`  (`_Save`)
        //   â ï¸ BiĂªn `_Save` pháº£i cháº·n á»Ÿ `#endregion` + `#region // Auto_MapVIN_MapRound:` (dĂ²ng 7839);
        //     náº¿u cháº·n theo "hĂ m `public` káº¿ tiáº¿p" sáº½ ra **2400 dĂ²ng** â€” trĂ¹m sang cá»¥m khĂ¡c
        //     (Ä‘Ăºng cáº£nh bĂ¡o `C0-â€¦tricesimustertius`: **Ä‘á»™ dĂ i dáº£i báº¥t thÆ°á»ng = dáº¥u hiá»‡u trĂ¹m lá»‘**).
        // đŸ”´ **Äá»ªNG NHáº¦M Vá»I `Mst_DealerInventoryThreshold` (#B148â€“#B150)** â€” hai báº£ng **ráº¥t giá»‘ng nhau**:
        //     cĂ¹ng khoĂ¡ `(DealerCode, ModelCode)`, cĂ¹ng mĂ n kiá»ƒu master, cĂ¹ng `left join Mst_Dealer` +
        //     `Mst_CarModel`. KhĂ¡c biá»‡t tháº­t:
        //       Â· báº£ng kia lĂ  **ngÆ°á»¡ng Tá»’N** (`Qty`, cĂ³ `FlagActive`, cĂ³ `_Update`/`_Delete` riĂªng);
        //       Â· báº£ng nĂ y lĂ  **ngÆ°á»¡ng BĂN** (`NguongBH`, cĂ³ `Remark`, **KHĂ”NG cĂ³ `FlagActive`**,
        //         chá»‰ cĂ³ `_Save` gá»™p cáº£ thĂªm/sá»­a/xoĂ¡).
        //     â‡’ KhĂ´ng cĂ³ cá» hiá»‡u lá»±c nghÄ©a lĂ  **khĂ´ng cĂ³ khĂ¡i niá»‡m "táº¯t táº¡m"** â€” muá»‘n bá» thĂ¬ **xoĂ¡ háº³n**.
        // đŸ”´ Cá»™t ghi (`MyBuildDBDT_Common`): `DealerCode` Â· `ModelCode` Â· **`NguongBH`** Â· `Remark` Â·
        //   `LogLUDateTime` Â· `LogLUBy`.
        // đŸ”´ **`_Save` = xoĂ¡ theo khoĂ¡ rá»“i chĂ¨n láº¡i**, `FlagIsDelete = "1"` (`TConst.Flag.Yes`) â‡’ **chá»‰ xoĂ¡**
        //   â€” **cĂ¹ng khuĂ´n #B138/#B141**, nhÆ°ng á»Ÿ Ä‘Ă¢y khoĂ¡ chá»‰ **hai** cá»™t (kia bá»‘n/ba cá»™t).
        // đŸ”´ Guard: báº£ng Ä‘áº§u vĂ o thiáº¿u â‡’ `â€¦_Save_Input_Mst_MngRateTonKhoBanHangTblNotFound`;
        //   `ModelCode` khĂ´ng tá»“n táº¡i â‡’ `â€¦_Save_InvalidModelCode`.
        //   â ï¸ **KHĂ”NG cĂ³ guard cho `DealerCode`** dĂ¹ nĂ³ cÅ©ng lĂ  ná»­a khoĂ¡ â€” nguá»“n chá»‰ kiá»ƒm model.
        //     Ghi láº¡i, **khĂ´ng tá»± thĂªm** (thĂªm guard = tá»« chá»‘i dá»¯ liá»‡u mĂ  há»‡ cÅ© váº«n nháº­n).
        // đŸ”´ `_Get`: phĂ¢n trang `MyIdxSeq` + `MyCount` **Ä‘áº¿m trÆ°á»›c khi cáº¯t trang**; sáº¯p
        //   **`DealerCode asc, ModelCode asc`**; tráº£ **hai báº£ng** `MySummaryTable` + `Mst_MngRateTonKhoBanHang`.
        // đŸ“Œ Â§12: thá»±c thá»ƒ `MngRateTonKhoBanHang` + Seeder + DbSet + DTO + cĂ³ á»Ÿ **cáº£ POST vĂ  GET**.
        app.MapGet("/api/dms40/mngrate-tonkho-banhang", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? modelCode,
            int? recordStart, int? recordCount) =>
        {
            var q = db.MngRateTonKhoBanHangs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(x => x.ModelCode == modelCode.Trim());

            var all = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;                                   // Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId)
                .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_MngRateTonKhoBanHang = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.DealerCode, x.ModelCode, x.NguongBH, x.Remark, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                    md_DealerName = dealers.TryGetValue(x.DealerCode, out var dn) ? dn : null,
                    mcm_ModelName = models.TryGetValue(x.ModelCode, out var mn) ? mn : null
                }),
                recordStart = start, recordCount = count,
                notSameAsInventoryThresholdNote = "DUNG NHAM VOI Mst_DealerInventoryThreshold (#B148-#B150): hai bang RAT GIONG NHAU (cung khoa DealerCode+ModelCode, cung left join Mst_Dealer + Mst_CarModel). Khac that: bang kia la NGUONG TON (Qty, CO FlagActive, co _Update/_Delete rieng); bang nay la NGUONG BAN (NguongBH, co Remark, KHONG co FlagActive, chi co _Save gop ca them/sua/xoa). Khong co co hieu luc nghia la KHONG CO khai niem 'tat tam' - muon bo thi XOA HAN.",
                pagingNote = "Phan trang MyIdxSeq + MyCount DEM TRUOC KHI CAT TRANG; sap DealerCode asc, ModelCode asc; tra HAI bang MySummaryTable + Mst_MngRateTonKhoBanHang."
            });
        }).RequireAuthorization();


        app.MapPost("/api/dms40/mngrate-tonkho-banhang/save", async (
            MngRateTonKhoBanHangSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null)
                return Results.BadRequest(new { error = "Mst_MngRateTonKhoBanHang_Save_Input_Mst_MngRateTonKhoBanHangTblNotFound" });

            var isDelete = (dto.FlagIsDelete ?? "0").Trim() == "1";
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => m.ModelCode).ToListAsync()).ToHashSet();

            // đŸ”´ CHá»ˆ kiá»ƒm ModelCode â€” nguá»“n KHĂ”NG cĂ³ guard cho DealerCode. KhĂ´ng tá»± thĂªm.
            foreach (var r in dto.Rows)
            {
                var mc = (r.ModelCode ?? "").Trim();
                if (!models.Contains(mc))
                    return Results.BadRequest(new { error = "Mst_MngRateTonKhoBanHang_Save_InvalidModelCode", check = new { ModelCode = mc } });
            }

            var keys = dto.Rows.Select(r => ((r.DealerCode ?? "").Trim(), (r.ModelCode ?? "").Trim())).ToHashSet();
            var existing = await db.MngRateTonKhoBanHangs.Where(x => x.OrgId == t.OrgId).ToListAsync();
            var toDelete = existing.Where(x => keys.Contains((x.DealerCode, x.ModelCode))).ToList();
            db.MngRateTonKhoBanHangs.RemoveRange(toDelete);

            var inserted = 0;
            if (!isDelete)
                foreach (var r in dto.Rows)
                {
                    db.MngRateTonKhoBanHangs.Add(new MngRateTonKhoBanHang
                    {
                        OrgId = t.OrgId,
                        DealerCode = (r.DealerCode ?? "").Trim(),
                        ModelCode = (r.ModelCode ?? "").Trim(),
                        NguongBH = r.NguongBH,
                        Remark = r.Remark,
                        CreatedDate = r.CreatedDate ?? now,
                        CreatedBy = r.CreatedBy ?? by,
                        LogLUDateTime = now, LogLUBy = by
                    });
                    inserted++;
                }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                flagIsDelete = isDelete ? "1" : "0",
                deleted = toDelete.Count, inserted,
                deleteInsertNote = "_Save = xoa theo khoa roi chen lai; FlagIsDelete = '1' (TConst.Flag.Yes) => CHI XOA - cung khuon #B138/#B141, nhung o day khoa chi HAI cot (kia bon/ba cot).",
                guardNote = "Guard: bang dau vao thieu => _Save_Input_..._TblNotFound; ModelCode khong ton tai => _Save_InvalidModelCode. KHONG co guard cho DealerCode du no cung la nua khoa - nguon chi kiem model. Ghi lai, KHONG tu them (them guard = tu choi du lieu ma he cu van nhan).",
                columnsNote = "Cot ghi (MyBuildDBDT_Common): DealerCode, ModelCode, NguongBH, Remark, LogLUDateTime, LogLUBy.",
                twoDbNote = "Nguon ghi ca _dbMain va _dbWH."
            });
        }).RequireAuthorization();


        // ===== #B153/#B154 BIĂN Äá»˜ DUYá»†T ÄÆ N HĂ€NG â€” `Mst_AmplitudeApprOrd_Get` / `_Save`
        //       (`DataWH/BizHTC.zTemp.cs`) =====
        // **3B Ä‘o theo dáº£i dĂ²ng tÆ°á»ng minh, khá»›p cáº£ 2 mĂ¡y**:
        //   `55872,56111 / 49d47ffd4f4d139c8330cc68af1d9c35`  (`_Get`)
        //   `55560,55871 / 6b00596d22dd5dfdedb8e82ab0f1f5fa`  (`_Save`)
        //   â ï¸ `_Save` náº±m **TRÆ¯á»C** `_Get` trong file (55560 < 55872) â€” thá»© tá»± khai bĂ¡o **khĂ´ng** theo
        //     thá»© tá»± nghiá»‡p vá»¥; Ä‘á»«ng giáº£ Ä‘á»‹nh "Get Ä‘á»©ng trÆ°á»›c Save" khi dĂ² biĂªn.
        // đŸ”´ **HAI NGÆ¯á» NG RIĂNG BIá»†T, KHĂ”NG PHáº¢I Má»˜T**: `AmplitudeOrdMax` (biĂªn Ä‘á»™ **Ä‘Æ¡n hĂ ng**) vĂ 
        //   `AmplitudePlanMax` (biĂªn Ä‘á»™ **káº¿ hoáº¡ch**). DĂ¹ng láº«n â‡’ **duyá»‡t sai háº¡n má»©c**. KhoĂ¡ `(DealerCode, ModelCode)`.
        // đŸ”´ **Cá»¥m thá»© BA cĂ¹ng khuĂ´n trong má»™t lÆ°á»£t** â€” ba báº£ng master khĂ¡c nhau, **cĂ¹ng khoĂ¡ Ä‘Ă´i**
        //   `(DealerCode, ModelCode)`, cĂ¹ng `left join Mst_Dealer` + `Mst_CarModel`, cĂ¹ng phĂ¢n trang:
        //     Â· `Mst_DealerInventoryThreshold` (#B148â€“#B150) â€” ngÆ°á»¡ng **tá»“n**, cĂ³ `FlagActive`, cĂ³ `_Delete` riĂªng;
        //     Â· `Mst_MngRateTonKhoBanHang`     (#B151â€“#B152) â€” ngÆ°á»¡ng **bĂ¡n**, cĂ³ `Remark`, chá»‰ `_Get`/`_Save`;
        //     Â· `Mst_AmplitudeApprOrd`         (#B153â€“#B154) â€” **biĂªn Ä‘á»™ duyá»‡t**, hai cá»™t ngÆ°á»¡ng, chá»‰ `_Get`/`_Save`.
        //   â‡’ Ba báº£ng **khĂ´ng thay tháº¿ Ä‘Æ°á»£c cho nhau**; nhĂ¬n lÆ°á»›t ráº¥t dá»… nháº§m.
        // đŸ”´ `_Save`: **xoĂ¡ theo khoĂ¡ Ä‘Ă´i rá»“i chĂ¨n láº¡i**, `FlagIsDelete = "1"` â‡’ **chá»‰ xoĂ¡** (khuĂ´n #B152).
        //   Guard: báº£ng Ä‘áº§u vĂ o thiáº¿u â‡’ `â€¦_Save_Input_Mst_AmplitudeApprOrdTblNotFound`;
        //   `ModelCode` sai â‡’ `â€¦_Save_InvalidModelCode`. **KhĂ´ng cĂ³ guard `DealerCode`** â€” **y há»‡t #B152**,
        //   â‡’ Ä‘Ă¢y lĂ  **thĂ³i quen cá»§a cáº£ cá»¥m**, khĂ´ng pháº£i sÆ¡ suáº¥t má»™t chá»—. Váº«n **khĂ´ng tá»± thĂªm**.
        // đŸ”´ `_Get`: sáº¯p **`DealerCode asc, ModelCode asc`**, `MyCount` **Ä‘áº¿m trÆ°á»›c khi cáº¯t trang**,
        //   tráº£ **hai báº£ng** `MySummaryTable` + `Mst_AmplitudeApprOrd`.
        // đŸ“Œ Â§12: thá»±c thá»ƒ `AmplitudeApprOrd` + Seeder + DbSet + DTO + cĂ³ á»Ÿ **cáº£ POST vĂ  GET**.
        app.MapGet("/api/dms40/amplitude-appr-ord", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? modelCode,
            int? recordStart, int? recordCount) =>
        {
            var q = db.AmplitudeApprOrds.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(x => x.ModelCode == modelCode.Trim());

            var all = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;                                   // Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId)
                .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_AmplitudeApprOrd = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.DealerCode, x.ModelCode, x.AmplitudeOrdMax, x.AmplitudePlanMax, x.LogLUDateTime, x.LogLUBy,
                    md_DealerName = dealers.TryGetValue(x.DealerCode, out var dn) ? dn : null,
                    mcm_ModelName = models.TryGetValue(x.ModelCode, out var mn) ? mn : null
                }),
                recordStart = start, recordCount = count,
                twoThresholdNote = "HAI NGUONG RIENG BIET, KHONG PHAI MOT: AmplitudeOrdMax (bien do DON HANG) va AmplitudePlanMax (bien do KE HOACH). Dung lan => DUYET SAI HAN MUC.",
                threeSiblingTablesNote = "CUM THU BA CUNG KHUON: ba bang master khac nhau, CUNG KHOA DOI (DealerCode, ModelCode), cung left join Mst_Dealer + Mst_CarModel, cung phan trang: Mst_DealerInventoryThreshold (#B148-#B150, nguong TON, co FlagActive, co _Delete rieng); Mst_MngRateTonKhoBanHang (#B151-#B152, nguong BAN, co Remark); Mst_AmplitudeApprOrd (#B153-#B154, BIEN DO DUYET, hai cot nguong). Ba bang KHONG thay the duoc cho nhau.",
                declOrderNote = "_Save nam TRUOC _Get trong file (55560 < 55872) - thu tu khai bao KHONG theo thu tu nghiep vu; dung gia dinh 'Get dung truoc Save' khi do bien."
            });
        }).RequireAuthorization();


        app.MapPost("/api/dms40/amplitude-appr-ord/save", async (
            AmplitudeApprOrdSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null)
                return Results.BadRequest(new { error = "Mst_AmplitudeApprOrd_Save_Input_Mst_AmplitudeApprOrdTblNotFound" });

            var isDelete = (dto.FlagIsDelete ?? "0").Trim() == "1";
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => m.ModelCode).ToListAsync()).ToHashSet();
            foreach (var r in dto.Rows)
            {
                var mc = (r.ModelCode ?? "").Trim();
                if (!models.Contains(mc))
                    return Results.BadRequest(new { error = "Mst_AmplitudeApprOrd_Save_InvalidModelCode", check = new { ModelCode = mc } });
            }

            var keys = dto.Rows.Select(r => ((r.DealerCode ?? "").Trim(), (r.ModelCode ?? "").Trim())).ToHashSet();
            var existing = await db.AmplitudeApprOrds.Where(x => x.OrgId == t.OrgId).ToListAsync();
            var toDelete = existing.Where(x => keys.Contains((x.DealerCode, x.ModelCode))).ToList();
            db.AmplitudeApprOrds.RemoveRange(toDelete);

            var inserted = 0;
            if (!isDelete)
                foreach (var r in dto.Rows)
                {
                    db.AmplitudeApprOrds.Add(new AmplitudeApprOrd
                    {
                        OrgId = t.OrgId,
                        DealerCode = (r.DealerCode ?? "").Trim(),
                        ModelCode = (r.ModelCode ?? "").Trim(),
                        AmplitudeOrdMax = r.AmplitudeOrdMax,
                        AmplitudePlanMax = r.AmplitudePlanMax,
                        LogLUDateTime = now, LogLUBy = by
                    });
                    inserted++;
                }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                flagIsDelete = isDelete ? "1" : "0",
                deleted = toDelete.Count, inserted,
                deleteInsertNote = "_Save = xoa theo KHOA DOI roi chen lai; FlagIsDelete = '1' => CHI XOA (khuon #B152).",
                noDealerGuardNote = "Guard chi kiem ModelCode - KHONG co guard DealerCode, y het #B152 => day la THOI QUEN CUA CA CUM, khong phai so suat mot cho. Van KHONG tu them.",
                columnsNote = "Cot ghi: DealerCode, ModelCode, AmplitudeOrdMax, AmplitudePlanMax, LogLUDateTime, LogLUBy.",
                twoDbNote = "Nguon ghi ca _dbMain va _dbWH."
            });
        }).RequireAuthorization();


        // ===== #B155 CHI TIáº¾T LOáº I HUá»¶ Há»¢P Äá»’NG â€” `Mst_CtrCancelTypeDtl_Get` (`DMS40/0.01.Master.cs`) =====
        // Cá»­a public `:13144` lĂ  **vá» má»ng (122 dĂ²ng)** gá»i thĂ¢n tháº­t `Mst_CtrCancelTypeDtl_GetX` `:13267`.
        // **3B Ä‘o TRĂN THĂ‚N THáº¬T, khá»›p cáº£ 2 mĂ¡y**: `13267,13438 / a1a7696ab6646ab1732d6836b17cc849`.
        // đŸ”´ KhoĂ¡ **Má»˜T cá»™t** `CtrCTDNo`; sáº¯p `mcctd.CtrCTDNo asc`; `MyCount` Ä‘áº¿m **trÆ°á»›c** khi cáº¯t trang;
        //   tráº£ **hai báº£ng** `MySummaryTable` + `Mst_CtrCancelTypeDtl`.
        // đŸ”´ WS64 **chá»‰ cĂ³ cá»­a `_Get`** cho báº£ng nĂ y â€” **khĂ´ng** cĂ³ `_Add`/`_Update`/`_Delete`.
        //   â‡’ ÄĂ¢y lĂ  **danh má»¥c chá»‰ Ä‘á»c tá»« phĂ­a á»©ng dá»¥ng**; dá»¯ liá»‡u náº¡p báº±ng Ä‘Æ°á»ng khĂ¡c (script/DB).
        //     **KhĂ´ng tá»± sinh** endpoint ghi â€” lĂ m váº­y lĂ  **má»Ÿ má»™t cá»­a nguá»“n khĂ´ng cĂ³**.
        app.MapGet("/api/dms40/ctr-cancel-type-dtls", async (
            AppDbContext db, ITenantContext t, string? ctrCTDNo, string? flagActive,
            int? recordStart, int? recordCount) =>
        {
            var q = db.CtrCancelTypeDtls.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(ctrCTDNo)) q = q.Where(x => x.CtrCTDNo == ctrCTDNo.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());

            var all = await q.OrderBy(x => x.CtrCTDNo).AsNoTracking().ToListAsync();
            var myCount = all.Count;                                   // Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_CtrCancelTypeDtl = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.CtrCTDNo, x.CtrCancelTypeCode, x.CtrCTDName, x.FlagActive, x.LogLUDateTime, x.LogLUBy
                }),
                recordStart = start, recordCount = count,
                readOnlyNote = "WS64 CHI CO cua _Get cho bang nay - KHONG co _Add/_Update/_Delete => day la DANH MUC CHI DOC tu phia ung dung; du lieu nap bang duong khac (script/DB). KHONG tu sinh endpoint ghi - lam vay la MO MOT CUA NGUON KHONG CO.",
                wrapperNote = "Cua public :13144 la VO MONG (122 dong) goi than that Mst_CtrCancelTypeDtl_GetX :13267 - 3B do tren THAN THAT."
            });
        }).RequireAuthorization();


        // ===== #B156/#B157 NHĂ“M PHĂ‚N Bá»” NGUá»’N CUNG â€” `Mst_MapVINSupplyDistributionSum_Get` / `_Update`
        //       (`DMS40/0.01.Master.cs`) =====
        // Cá»­a `_Get` `:13504` lĂ  vá» má»ng gá»i `â€¦_GetX` `:13627`.
        // **3B Ä‘o theo dáº£i dĂ²ng tÆ°á»ng minh, khá»›p cáº£ 2 mĂ¡y**:
        //   `13627,13776 / 5488c244749ee62992b8a94d2b0e5e8d`  (`_GetX`)
        //   `13777,13920 / ac0bd12064259fbc6366719f8a489114`  (`_Update`)
        //   â ï¸ BiĂªn `_Update` cháº·n á»Ÿ `#endregion` dĂ²ng **13921**, khĂ´ng pháº£i á»Ÿ "hĂ m `public` káº¿ tiáº¿p".
        // đŸ”´ **Chá»‰ HAI cá»™t sá»­a Ä‘Æ°á»£c**: `SPDBSName` vĂ  `FlagActive` (`bUpd_SPDBSName` / `bUpd_FlagActive`).
        //   **`SPDBSCode` KHĂ”NG náº±m trong danh sĂ¡ch sá»­a** â‡’ mĂ£ nhĂ³m lĂ  **báº¥t biáº¿n**; muá»‘n Ä‘á»•i mĂ£ pháº£i táº¡o báº£n
        //   má»›i. Port cho sá»­a `SPDBSCode` lĂ  **má»Ÿ má»™t kháº£ nÄƒng nguá»“n cá»‘ Ă½ cháº·n**.
        // đŸ”´ **Cáº­p nháº­t Tá»ªNG PHáº¦N** Ä‘Ăºng khuĂ´n #B149: chá»‰ cá»™t Ä‘Æ°á»£c yĂªu cáº§u má»›i ghi; `LogLUDateTime`/`LogLUBy`
        //   ghi **vĂ´ Ä‘iá»u kiá»‡n**.
        //   âœ… á» hĂ m nĂ y nguá»“n dĂ¹ng **Ä‘Ăºng** Ä‘á»‹nh dáº¡ng `"yyyy-MM-dd HH:mm:ss"` â€” **khĂ¡c** `Mst_DealerInventoryThreshold`
        //     (#B148) dĂ¹ng nháº§m `"yyyyMMddHH:mm:ss"`. â‡’ XĂ¡c nháº­n lá»—i kia lĂ  **lá»—i gĂµ Ä‘Æ¡n láº»**, khĂ´ng pháº£i quy Æ°á»›c.
        // đŸ”´ `_Update` gá»i `Mst_MapVINSupplyDistributionSum_CheckDB` trÆ°á»›c khi ghi (báº£n pháº£i tá»“n táº¡i).
        // đŸ”´ `_Get`: sáº¯p **`mmi.SPDBSCode`**, `MyCount` Ä‘áº¿m trÆ°á»›c khi cáº¯t trang, hai báº£ng ra.
        // đŸ“Œ Â§12: `CtrCancelTypeDtl` + `MapVinSupplyDistSum` + Seeder + DbSet + DTO + cĂ³ á»Ÿ cáº£ POST vĂ  GET.
        app.MapGet("/api/dms40/mapvin-supply-distsum", async (
            AppDbContext db, ITenantContext t, string? spdbsCode, string? flagActive,
            int? recordStart, int? recordCount) =>
        {
            var q = db.MapVinSupplyDistSums.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(spdbsCode)) q = q.Where(x => x.SPDBSCode == spdbsCode.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());

            var all = await q.OrderBy(x => x.SPDBSCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_MapVINSupplyDistributionSum = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.SPDBSCode, x.SPDBSName, x.FlagActive, x.LogLUDateTime, x.LogLUBy
                }),
                recordStart = start, recordCount = count,
                orderNote = "Sap theo mmi.SPDBSCode; MyCount dem TRUOC khi cat trang; hai bang ra."
            });
        }).RequireAuthorization();


        app.MapPut("/api/dms40/mapvin-supply-distsum/{spdbsCode}", async (
            string spdbsCode, MapVinSupplyDistSumUpdDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (spdbsCode ?? "").Trim();
            var x = await db.MapVinSupplyDistSums.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.SPDBSCode == code);
            if (x is null)
                return Results.NotFound(new
                {
                    error = "Mst_MapVINSupplyDistributionSum_Update",
                    check = new { SPDBSCode = code },
                    note = "Nguon goi Mst_MapVINSupplyDistributionSum_CheckDB truoc khi ghi - ban phai ton tai."
                });

            // đŸ”´ CHá»ˆ HAI cá»™t sá»­a Ä‘Æ°á»£c; SPDBSCode lĂ  Báº¤T BIáº¾N (khĂ´ng cĂ³ trong danh sĂ¡ch bUpd_*).
            var written = new List<string>();
            if (dto.SPDBSName is not null) { x.SPDBSName = dto.SPDBSName; written.Add("SPDBSName"); }
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) { x.FlagActive = dto.FlagActive.Trim(); written.Add("FlagActive"); }
            x.LogLUDateTime = DateTime.Now; written.Add("LogLUDateTime");
            x.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; written.Add("LogLUBy");
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                x.SPDBSCode, x.SPDBSName, x.FlagActive, x.LogLUDateTime, x.LogLUBy,
                columnsWritten = written,
                immutableKeyNote = "CHI HAI cot sua duoc: SPDBSName va FlagActive (bUpd_SPDBSName / bUpd_FlagActive). SPDBSCode KHONG nam trong danh sach sua => ma nhom la BAT BIEN; muon doi ma phai tao ban moi. Port cho sua SPDBSCode la MO MOT KHA NANG NGUON CO Y CHAN.",
                partialUpdateNote = "Cap nhat TUNG PHAN dung khuon #B149: chi cot duoc yeu cau moi ghi; LogLUDateTime/LogLUBy ghi VO DIEU KIEN.",
                dateFormatNote = "O ham nay nguon dung DUNG dinh dang 'yyyy-MM-dd HH:mm:ss' - KHAC Mst_DealerInventoryThreshold (#B148) dung nham 'yyyyMMddHH:mm:ss'. Xac nhan loi kia la LOI GO DON LE, khong phai quy uoc.",
                twoDbNote = "Nguon SaveData hai lan (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        // ===== #B158/#B159/#B160 BA DANH Má»¤C CHá»ˆ Äá»ŒC â€” `Mst_GPSErrorType_Get` Â· `Mst_Marriage_Get` Â·
        //       `Mst_DisbursementType_Get` =====
        // đŸ”´ **Cáº£ ba chá»‰ cĂ³ ÄĂNG Má»˜T cá»­a `_Get` á»Ÿ WS64** (Ä‘áº¿m báº±ng `grep -o "_biz.<TĂªn>_[A-Za-z]*" | sort -u`)
        //   â‡’ **danh má»¥c chá»‰ Ä‘á»c**, khĂ´ng sinh endpoint ghi (luáº­t `C0-â€¦undequadragesimus`).
        // **3B Ä‘o theo dáº£i dĂ²ng tÆ°á»ng minh, khá»›p cáº£ 2 mĂ¡y**:
        //   `StorageFG/BizHTC.ZTempGPS.cs        4507,4727      / 249d94ac3b160908a4e79dc20a30fc14`
        //   `DataWH/Biz.HTC.WH.cs                <xem dÆ°á»›i>     / 57d5f68938a5eb74287150a81b5d7b30`
        //   `BankIntergration/BizHTC.VietinBank.cs 27131,27303  / 8017e36267ede43bfbae7c8bda0dde0b`
        // đŸ”´đŸ”´ **CA 3B Lá»†CH Äáº¦U TIĂN â€” file khĂ¡c nhau giá»¯a hai mĂ¡y**: `Biz.HTC.WH.cs` cĂ³
        //   **212978 dĂ²ng á»Ÿ laptop** vĂ  **212983 dĂ²ng á»Ÿ mĂ¡y 150**; `Mst_Marriage_GetX` báº¯t Ä‘áº§u á»Ÿ
        //   **191826** (laptop) vĂ  **191831** (mĂ¡y 150) â€” **lá»‡ch Ä‘Ăºng 5 dĂ²ng**.
        //   Äo theo cĂ¹ng má»™t dáº£i sá»‘ â‡’ **md5 khĂ¡c nhau** (`57d5f689â€¦` vs `db534bebâ€¦`) â€” dá»… bá»‹ hiá»ƒu nháº§m lĂ 
        //   "hai mĂ¡y cĂ³ mĂ£ khĂ¡c nhau". Äá»‹nh vá»‹ **theo TĂN trĂªn tá»«ng mĂ¡y** rá»“i Ä‘o `157` dĂ²ng â‡’ **md5 khá»›p**.
        //   â‡’ ÄĂ¢y Ä‘Ăºng lĂ  ca mĂ  luáº­t 3B ("tĂ¬m hĂ m theo TĂN trĂªn má»—i mĂ¡y vĂ¬ offset khĂ¡c nhau") viáº¿t ra Ä‘á»ƒ báº¯t.
        // đŸ”´ **`Mst_Marriage` KHĂ”NG Sáº®P Xáº¾P**: dĂ²ng `--order by mm.MarriageCode` **bá»‹ comment**, trong khi
        //   hai danh má»¥c kia sáº¯p rĂµ rĂ ng (`GPSErrorType`, `mdt.DisbursementType asc`).
        //   MĂ  báº£ng Draft váº«n Ä‘Ă¡nh `identity(bigint,0,1) MyIdxSeq` â‡’ **sá»‘ thá»© tá»± phá»¥ thuá»™c thá»© tá»± SQL Server
        //   tráº£ vá»**, khĂ´ng á»•n Ä‘á»‹nh giá»¯a cĂ¡c láº§n cháº¡y â‡’ **phĂ¢n trang cĂ³ thá»ƒ trĂ¹ng/sĂ³t dĂ²ng** khi ngÆ°á»i dĂ¹ng
        //   láº­t trang. Ghi láº¡i, **khĂ´ng tá»± thĂªm `order by`** (thĂªm lĂ  Ä‘á»•i thá»© tá»± dá»¯ liá»‡u ngÆ°á»i dĂ¹ng Ä‘ang tháº¥y).
        //   đŸ“Œ Port MiniHTC sáº¯p theo `MarriageCode` Ä‘á»ƒ **á»•n Ä‘á»‹nh**, vĂ  **gáº¯n cá» `sourceHasNoOrderBy`** nĂ³i rĂµ
        //     Ä‘Ă¢y lĂ  **khĂ¡c biá»‡t cĂ³ chá»§ Ă½** so vá»›i nguá»“n.
        // đŸ”´ `Mst_GPSErrorType_Get` nháº­n **BA danh sĂ¡ch Ä‘iá»u kiá»‡n rá»i** (`â€¦GPSErrorTypeConditionList`,
        //   `â€¦GPSGPSErrorTypeNameConditionList` â ï¸ **tĂªn cĂ³ `GPSGPS` láº·p** â€” giá»¯ nguyĂªn, `â€¦FlagActiveConditionList`)
        //   thay vĂ¬ má»™t `strFt_WhereClause` chung nhÆ° hai mĂ n kia.
        // đŸ”´ Cáº£ ba: `MyCount` Ä‘áº¿m **trÆ°á»›c** khi cáº¯t trang, tráº£ **hai báº£ng** `MySummaryTable` + báº£ng dá»¯ liá»‡u.
        // đŸ“Œ Â§12: `GpsErrorType` Â· `MstMarriage` Â· `DisbursementType` + Seeder + DbSet + response.
        app.MapGet("/api/masters/gps-error-types", async (
            AppDbContext db, ITenantContext t, string? gpsErrorType, string? gpsErrorTypeName,
            string? flagActive, int? recordStart, int? recordCount) =>
        {
            var q = db.GpsErrorTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(gpsErrorType)) q = q.Where(x => x.GPSErrorType == gpsErrorType.Trim());
            if (!string.IsNullOrWhiteSpace(gpsErrorTypeName)) q = q.Where(x => x.GPSErrorTypeName == gpsErrorTypeName.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());

            var all = await q.OrderBy(x => x.GPSErrorType).AsNoTracking().ToListAsync();
            var myCount = all.Count;
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_GPSErrorType = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.GPSErrorType,
                    x.GPSErrorTypeName,
                    x.FlagActive,
                    x.CreatedDate,
                    x.CreatedBy,
                    x.LogLUDateTime,
                    x.LogLUBy
                }),
                recordStart = start, recordCount = count,
                readOnlyNote = "Chi co DUNG MOT cua _Get o WS64 => danh muc CHI DOC, khong sinh endpoint ghi (luat C0-...undequadragesimus).",
                threeFilterNote = "Nhan BA danh sach dieu kien roi (...GPSErrorTypeConditionList, ...GPSGPSErrorTypeNameConditionList - TEN CO 'GPSGPS' LAP, giu nguyen -, ...FlagActiveConditionList) thay vi mot strFt_WhereClause chung nhu hai man kia."
            });
        }).RequireAuthorization();


        app.MapGet("/api/masters/gps-error-types/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.GpsErrorTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GPSErrorType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_GPSErrorType_CheckDB_GPSErrorTypeNotFound", gpsErrorType = c });
            return Results.Ok(new
            {
                row.Id, row.GPSErrorType, row.GPSErrorTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/gps-error-types", async (GpsErrorTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.GPSErrorType ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n GPSErrorType." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.Mst_GPSErrorType_CheckDB_InvalidFlagActiveNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.GpsErrorTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GPSErrorType == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new GpsErrorType
                {
                    OrgId = t.OrgId,
                    GPSErrorType = code,
                    CreatedDate = DateTime.Now,
                    CreatedBy = who
                };
                db.GpsErrorTypes.Add(row);
            }
            row.GPSErrorTypeName = dto.GPSErrorTypeName?.Trim();
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.GPSErrorType, row.GPSErrorTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy,
                updated
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/gps-error-types/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.GpsErrorTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GPSErrorType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_GPSErrorType_CheckDB_GPSErrorTypeNotFound", gpsErrorType = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.GPSErrorType, row.FlagActive, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // #5660 â€” Mst_Marriage (`Biz.HTC.WH.cs:191522/191826` â€” xĂ¡c nháº­n láº¡i Ä‘Ăºng sá»‘ dĂ²ng Ä‘Ă£ ghi, `--order by
        // mm.MarriageCode` quáº£ tháº­t bá»‹ comment). Nguá»“n chá»‰ cĂ³ `_Get`+`_CheckDB`, khĂ´ng Save â€” master DBA náº¡p.
        app.MapGet("/api/masters/marriages", async (
            AppDbContext db, ITenantContext t, string? marriageCode, string? flagActive,
            int? recordStart, int? recordCount) =>
        {
            var q = db.MstMarriages.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(marriageCode)) q = q.Where(x => x.MarriageCode == marriageCode.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());

            // đŸ“Œ KHĂC NGUá»’N CĂ“ CHá»¦ Ă: nguá»“n KHĂ”NG sáº¯p (dĂ²ng order by bá»‹ comment) â‡’ MyIdxSeq khĂ´ng á»•n Ä‘á»‹nh.
            var all = await q.OrderBy(x => x.MarriageCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_Marriage = page.Select((x, i) => new { MyIdxSeq = start + i, x.MarriageCode, x.MarriageName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }),
                recordStart = start, recordCount = count,
                sourceHasNoOrderBy = true,
                noOrderByNote = "Mst_Marriage KHONG SAP XEP: dong '--order by mm.MarriageCode' BI COMMENT, trong khi hai danh muc kia sap ro rang. Bang Draft van danh identity(bigint,0,1) MyIdxSeq => SO THU TU PHU THUOC THU TU SQL SERVER TRA VE, khong on dinh giua cac lan chay => phan trang co the TRUNG/SOT DONG khi lat trang. Port MiniHTC sap theo MarriageCode de ON DINH - day la KHAC BIET CO CHU Y so voi nguon, khong tu them order by vao nguon.",
                machineDiffNote = "CA 3B LECH DAU TIEN: Biz.HTC.WH.cs co 212978 dong o laptop va 212983 dong o may 150; Mst_Marriage_GetX bat dau o 191826 (laptop) va 191831 (may 150) - lech dung 5 dong. Do theo cung mot dai so => md5 KHAC NHAU; dinh vi THEO TEN tren tung may roi do 157 dong => md5 KHOP (57d5f68938a5eb74287150a81b5d7b30)."
            });
        }).RequireAuthorization();


        app.MapGet("/api/masters/marriages/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var r = await db.MstMarriages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MarriageCode == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMarriageNotFound", marriageCode = c });
            return Results.Ok(new
            {
                r.Id, r.MarriageCode, r.MarriageName, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/marriages", async (MstMarriageDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.MarriageCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n MarriageCode." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.MstMarriages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MarriageCode == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new MstMarriage
                {
                    OrgId = t.OrgId,
                    MarriageCode = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? who
                };
                db.MstMarriages.Add(row);
            }
            row.MarriageName = dto.MarriageName;
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.MarriageCode, row.MarriageName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, updated
            });
        }).RequireAuthorization();


        app.MapPost("/api/masters/marriages/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.MstMarriages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MarriageCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMarriageNotFound", marriageCode = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.MarriageCode, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();
    }
}

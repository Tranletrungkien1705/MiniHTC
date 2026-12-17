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
    internal static void MapLegacyPart01(this WebApplication app)
    {

        // ===== MĂ n "Quáº£n lĂ½ Khu vá»±c" (port 1:1 FrmArea) â€” CRUD Mst_Area =====
        app.MapGet("/api/areas", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var query = db.Areas.Where(a => a.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(a => a.AreaCode.Contains(q) || a.AreaName.Contains(q));
            var items = await query.OrderBy(a => a.AreaCode)
                .Select(a => new { a.AreaCode, a.AreaName, a.AreaRootCode, a.Level, a.Status, a.AreaBUPattern, a.CreatedDate, a.CreatedBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Khá»›p btnApply_Click gá»‘c: Level tá»± tĂ­nh = Level(cha theo AreaRootCode)+1; root (khĂ´ng cĂ³ cha, hoáº·c cha khĂ´ng tá»“n táº¡i)=1.
        app.MapPost("/api/areas", async (AreaDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.AreaCode))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ khu vá»±c.", code = "Mst_Area_Add_InvalidAreaCode" });
            if (string.IsNullOrWhiteSpace(dto.AreaName))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn khu vá»±c.", code = "Mst_Area_Add_InvalidAreaName" });
            var code = dto.AreaCode.Trim().ToUpperInvariant();
            var rootCode = string.IsNullOrWhiteSpace(dto.AreaRootCode) ? null : dto.AreaRootCode.Trim().ToUpperInvariant();
            int level = 1;
            if (rootCode is not null)
            {
                var parent = await db.Areas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AreaCode == rootCode);
                if (parent is null) return Results.BadRequest(new { error = $"Khu vá»±c cha '{rootCode}' khĂ´ng tá»“n táº¡i.", code = "Mst_Area_Add_AreaRootNotExist" });
                if (parent.AreaCode == code) return Results.BadRequest(new { error = "Khu vá»±c khĂ´ng thá»ƒ lĂ  cha cá»§a chĂ­nh nĂ³.", code = "Mst_Area_Add_AreaRootCannotBeSelf" });
                level = parent.Level + 1;
            }
            var a = await db.Areas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AreaCode == code);
            if (a is null) { a = new Area { OrgId = t.OrgId, AreaCode = code, AreaName = dto.AreaName.Trim(), AreaRootCode = rootCode, Level = level, Status = dto.Status ?? "1", AreaBUPattern = dto.AreaBUPattern, CreatedDate = dto.CreatedDate ?? DateTime.Now, CreatedBy = dto.CreatedBy ?? (user.Identity?.Name ?? "system") }; db.Areas.Add(a); }
            else { a.AreaName = dto.AreaName.Trim(); a.AreaRootCode = rootCode; a.Level = level; a.Status = dto.Status ?? a.Status; if (dto.AreaBUPattern is not null) a.AreaBUPattern = dto.AreaBUPattern; if (dto.CreatedBy is not null) a.CreatedBy = dto.CreatedBy; }   // btnApply: upsert
            await db.SaveChangesAsync();
            return Results.Ok(new { a.AreaCode, a.AreaName, a.AreaRootCode, a.Level, a.Status, a.AreaBUPattern, a.CreatedDate, a.CreatedBy });
        }).RequireAuthorization();


        app.MapDelete("/api/areas/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var a = await db.Areas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AreaCode == code);
            if (a is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y khu vá»±c.", code = "Mst_Area_CheckDB_AreaNotFound", areaCode = code });
            db.Areas.Remove(a); await db.SaveChangesAsync();   // btnDelDb
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        app.MapGet("/api/master-categories", () => Results.Ok(new
        {
            count = MasterCatalog.Length,
            items = MasterCatalog.Select(c => new { cat = c.Cat, label = c.Label })
        })).RequireAuthorization();


        app.MapGet("/api/master/{cat}", async (string cat, AppDbContext db, ITenantContext t, string? q) =>
        {
            var query = db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == cat);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(m => m.Code.Contains(q) || m.Name.Contains(q));
            var items = await query.OrderBy(m => m.Code).Select(m => new { m.Code, m.Name, m.ParentCode, m.Status }).ToListAsync();
            return Results.Ok(new { category = cat, count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/master/{cat}", async (string cat, MasterDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (MasterMovedCategories.TryGetValue(cat, out var movedTo))
                return Results.BadRequest(new { error = $"Danh má»¥c '{cat}' Ä‘Ă£ chuyá»ƒn sang báº£ng riĂªng â€” dĂ¹ng {movedTo}." });
            if (string.IsNullOrWhiteSpace(dto.Code) || string.IsNullOrWhiteSpace(dto.Name))
                return Results.BadRequest(new { error = "Cáº§n Code vĂ  Name." });
            var code = dto.Code.Trim().ToUpperInvariant();
            string? parentCode = string.IsNullOrWhiteSpace(dto.ParentCode) ? null : dto.ParentCode.Trim().ToUpperInvariant();
            if (MasterParentRule.TryGetValue(cat, out var parentCat))
            {
                if (parentCode is null) return Results.BadRequest(new { error = $"Category '{cat}' cáº§n ParentCode." });
                bool parentExists = parentCat == "__Area__"
                    ? await db.Areas.AnyAsync(a => a.OrgId == t.OrgId && a.AreaCode == parentCode)
                    : parentCat == "__SalesManType__"
                    ? await db.SalesManTypes.AnyAsync(s => s.OrgId == t.OrgId && s.SMType == parentCode)
                    : await db.Masters.AnyAsync(m => m.OrgId == t.OrgId && m.Category == parentCat && m.Code == parentCode);
                if (!parentExists) return Results.BadRequest(new { error = $"ParentCode '{parentCode}' khĂ´ng tá»“n táº¡i." });
            }
            var m = await db.Masters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Category == cat && x.Code == code);
            if (m is null) { m = new MasterItem { OrgId = t.OrgId, Category = cat, Code = code, Name = dto.Name.Trim(), ParentCode = parentCode, Status = dto.Status ?? "1" }; db.Masters.Add(m); }
            else { m.Name = dto.Name.Trim(); m.ParentCode = parentCode; m.Status = dto.Status ?? m.Status; }
            await db.SaveChangesAsync();
            return Results.Ok(new { category = cat, m.Code, m.Name, m.ParentCode, m.Status });
        }).RequireAuthorization();


        app.MapDelete("/api/master/{cat}/{code}", async (string cat, string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var m = await db.Masters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Category == cat && x.Code == code);
            if (m is null) return Results.NotFound(new { cat, code });
            db.Masters.Remove(m); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // ===== đŸ”´ #232 Äá»A ÄIá»‚M GIAO HĂ€NG â€” `Mst_DeliveryLocation` (TCMotor DMSCarSv/TST) =====
        // MĂ n: `Views/TST/FrmMst_DeliveryLocationMng.cs` (525 dĂ²ng, tra cá»©u + má»Ÿ mĂ n táº¡o) vĂ 
        //      `FrmMst_DeliveryLocation.cs` (278 dĂ²ng, nháº­p liá»‡u). Táº§ng service `Mst_DeliveryLocationService.cs`
        //      (Get/Add/Update/Delete) â†’ WS `WSCarSv.asmx.cs:39369` â†’ biz `BizCarSv.Master.cs:11256`
        //      (hĂ m lĂ m viá»‡c tháº­t lĂ  `Mst_DeliveryLocation_GetX` :11108).
        // BÆ¯á»C 3B: `BizCarSv.Master.cs` md5 `90585079` (12871 dĂ²ng) â€” KHá»P laptop vĂ  mĂ¡y 150 (Ä‘Ă£ Ä‘o á»Ÿ #227).
        //
        // đŸ”´ KHOĂ LĂ€ Cáº¶P (DeliveryLocationCode, DealerCode) â€” xem chĂº thĂ­ch entity.
        // đŸ”´ Bá»N bá»™ lá»c cá»§a nguá»“n (`SqlUtils.BuildClause`, :11202-11205): DeliveryLocationCode Â· DealerCode Â·
        //    DeliveryLocationName Â· FlagActive. Táº§ng service bá»c `%â€¦%` cho **mĂ£** vĂ  **tĂªn**
        //    (`GenLikeCondition2Percent`) nhÆ°ng Ä‘á»ƒ `=` cho DealerCode vĂ  FlagActive (`GenEqualCondition2`)
        //    â‡’ mĂ£ vĂ  tĂªn khá»›p CHá»¨A, hai cĂ¡i kia khá»›p CHĂNH XĂC. Giá»¯ Ä‘Ăºng báº¥t Ä‘á»‘i xá»©ng nĂ y.
        // â ï¸ Nguá»“n ná»‘i `inner join Mst_Dealer` Ä‘á»ƒ láº¥y `DealerName` â‡’ Ä‘á»‹a Ä‘iá»ƒm trá» tá»›i Ä‘áº¡i lĂ½ KHĂ”NG tá»“n táº¡i sáº½
        //    **bá»‹ loáº¡i khá»i káº¿t quáº£** (khĂ´ng pháº£i left join). Giá»¯ Ä‘Ăºng.
        //
        // đŸ”´ Lá»–I Cá»¦A NGUá»’N â€” ÄĂƒ Sá»¬A, cĂ³ ghi láº¡i: `#tbl_..._Filter_Draft` chá»‰ `select distinct DeliveryLocationCode`
        //    (thiáº¿u DealerCode) rá»“i bÆ°á»›c cuá»‘i join láº¡i `on t.DeliveryLocationCode = mdl.DeliveryLocationCode` â€”
        //    cÅ©ng thiáº¿u DealerCode. VĂ¬ khoĂ¡ lĂ  Cáº¶P, hai Ä‘áº¡i lĂ½ trĂ¹ng mĂ£ sáº½ lĂ m káº¿t quáº£ **Ná» DĂ’NG**, vĂ  lá»c theo
        //    `DealerCode` (chá»‰ Ă¡p á»Ÿ bÆ°á»›c Draft) **khĂ´ng cá»©u Ä‘Æ°á»£c** vĂ¬ join cuá»‘i Ä‘Ă£ kĂ©o láº¡i má»i Ä‘áº¡i lĂ½.
        //    Báº£n port lá»c vĂ  khá»›p theo Äá»¦ Cáº¶P. ÄĂ¢y lĂ  sai lá»‡ch Cá» Ă so vá»›i nguá»“n, dá»±a trĂªn chĂ­nh khoĂ¡ mĂ 
        //    `_Update`/`_Delete`/`CheckDB` cá»§a nguá»“n dĂ¹ng.
        // ===== đŸ”´đŸ”´đŸ”´ #635 PARITY `Mst_DeliveryLocation_GetX` (`Master.cs:11108`) â€” **RĂ’ Rá»ˆ CHĂ‰O Äáº I LĂ á» MĂ€N DANH Má»¤C** =====
        // 3B: laptop `:11108` md5 `1b913afd` **KHá»P** mĂ¡y 150 `:11108`.
        // â ï¸ **HAI Cá»”NG CHO CĂ™NG Má»˜T DANH Má»¤C**: endpoint dÆ°á»›i Ä‘Ă¢y port tá»« Ä‘Æ°á»ng **WinForm/DMS** (`%â€¦%` +
        //   `GenEqualCondition2`); cĂ²n WS `Mst_DeliveryLocation_Get` (`:11256`) gá»i `â€¦_GetX` dĂ¹ng **`BuildClause`**
        //   (Ä‘Ă²i toĂ¡n tá»­ á»Ÿ Ä‘áº§u chuá»—i, thiáº¿u lĂ  **rÆ¡i im láº·ng** â€” #410) â‡’ **cĂ¹ng má»™t danh má»¥c, hai ngá»¯ nghÄ©a lá»c**:
        //   Ä‘Æ°á»ng WinForm khá»›p **CHá»¨A**, Ä‘Æ°á»ng WS khá»›p theo **toĂ¡n tá»­ ngÆ°á»i gá»i tá»± truyá»n**.
        //
        // đŸ”´đŸ”´đŸ”´ **`DISTINCT` VĂ€ JOIN-NGÆ¯á»¢C CHá»ˆ THEO **Má»˜T Ná»¬A** KHOĂ â‡’ Bá»˜ Lá»ŒC Äáº I LĂ Bá» RĂ’**:
        //   KhoĂ¡ tháº­t cá»§a báº£ng lĂ  **Cáº¶P** (`DeliveryLocationCode`, `DealerCode`) â€” chá»©ng minh báº±ng hai hĂ m ghi:
        //     `Mst_DeliveryLocation_CheckDB`: `where t.DeliveryLocationCode = @â€¦ **and t.DealerCode = @â€¦**`
        //     `Mst_DeliveryLocation_Delete` : `delete â€¦ where DeliveryLocationCode = @â€¦ **and DealerCode = @â€¦**`
        //   NhÆ°ng `â€¦_GetX` thĂ¬:
        //     báº£ng lá»c  : `select **distinct** identity(...) MyIdxSeq, mdl.DeliveryLocationCode into #tbl_â€¦_Filter_Draft`
        //                 (WHERE **cĂ³** lá»c `mdl.DealerCode`)
        //     báº£ng káº¿t quáº£: `inner join Mst_DeliveryLocation mdl **on t.DeliveryLocationCode = mdl.DeliveryLocationCode**`
        //                 â€” **KHĂ”NG** ná»‘i láº¡i `DealerCode`.
        //   â‡’ Hai há»‡ quáº£ **cĂ¹ng lĂºc**:
        //     â‘  `Count(0)` Ä‘áº¿m **sá»‘ MĂƒ** chá»© khĂ´ng pháº£i sá»‘ báº£n ghi (há» #631 â€” tá»•ng bá»‹ co láº¡i);
        //     â‘¡ Lá»c theo Ä‘áº¡i lĂ½ **A** chá»n ra cĂ¡c *mĂ£* cá»§a A, rá»“i cĂ¢u káº¿t quáº£ **ná»Ÿ láº¡i sang Má»ŒI Ä‘áº¡i lĂ½** dĂ¹ng chung mĂ£
        //        Ä‘Ă³ â‡’ **Ä‘á»‹a Ä‘iá»ƒm giao xe cá»§a Ä‘áº¡i lĂ½ B lá»t vĂ o danh sĂ¡ch cá»§a A**. ÄĂ¢y lĂ  **rĂ² rá»‰ dá»¯ liá»‡u chĂ©o Ä‘áº¡i lĂ½**,
        //        khĂ´ng chá»‰ lĂ  lá»‡ch sá»‘.
        //   đŸ“Œ Kháº³ng Ä‘á»‹nh nĂ y dá»±a trĂªn **khoĂ¡ do chĂ­nh nguá»“n Ä‘á»‹nh nghÄ©a** (hai hĂ m ghi á»Ÿ trĂªn), khĂ´ng pháº£i suy Ä‘oĂ¡n.
        // đŸ”´đŸ”´ **`inner join Mst_Dealer` CHá»ˆ CĂ“ á» KHá»I Káº¾T QUáº¢**: `inner join Mst_Dealer md on mdl.DealerCode = md.DealerCode`
        //   (Ä‘á»ƒ láº¥y `md.DealerName`) â€” báº£ng lá»c/Ä‘áº¿m **khĂ´ng** cĂ³ join nĂ y â‡’ Ä‘á»‹a Ä‘iá»ƒm thuá»™c Ä‘áº¡i lĂ½ Ä‘Ă£ bá»‹ xoĂ¡ khá»i
        //   `Mst_Dealer` **váº«n Ä‘Æ°á»£c Ä‘áº¿m** nhÆ°ng **khĂ´ng hiá»‡n** (há» #628 â€” tá»•ng lá»›n hÆ¡n danh sĂ¡ch).
        //   â‡’ Má»™t hĂ m chá»©a **cáº£ hai chiá»u lá»‡ch**: â‘  co tá»•ng láº¡i, â‘¡ láº¡i lĂ m rÆ¡i dĂ²ng. Äá»«ng káº¿t luáº­n "net" chiá»u nĂ o.
        // âª Äá»‘i chá»©ng #634: báº£ng anh em `Mst_DeliveryForm` khoĂ¡ **má»™t cá»™t**, `distinct` má»™t cá»™t â‡’ **an toĂ n**. CĂ¹ng
        //   má»™t khuĂ´n, khĂ¡c khoĂ¡ â‡’ khĂ¡c háº­u quáº£. ÄĂ¢y chĂ­nh lĂ  tiĂªu chĂ­ Ä‘Ă£ chá»‘t á»Ÿ #632.
        // đŸ“Œ LÆ°á»£t PARITY â€” vĂ¡ endpoint Ä‘Ă£ cĂ³, **khĂ´ng** tÄƒng bá»™ Ä‘áº¿m mĂ n. Port **giá»¯ Ä‘Ăºng cáº·p khoĂ¡**.
        app.MapGet("/api/deliverylocations", async (AppDbContext db, ITenantContext t,
            string? deliveryLocationCode, string? dealerCode, string? deliveryLocationName, string? flagActive) =>
        {
            var qy = from d in db.DeliveryLocations.Where(x => x.OrgId == t.OrgId)
                     join dl in db.Dealers.Where(x => x.OrgId == t.OrgId) on d.DealerCode equals dl.DealerCode
                     select new { d, dealerName = dl.DealerName };

            // khá»›p CHá»¨A (nguá»“n bá»c %â€¦%)
            if (!string.IsNullOrWhiteSpace(deliveryLocationCode))
                qy = qy.Where(x => x.d.DeliveryLocationCode.ToLower().Contains(deliveryLocationCode!.Trim().ToLower()));
            if (!string.IsNullOrWhiteSpace(deliveryLocationName))
                qy = qy.Where(x => x.d.DeliveryLocationName.ToLower().Contains(deliveryLocationName!.Trim().ToLower()));
            // khá»›p CHĂNH XĂC (nguá»“n dĂ¹ng GenEqualCondition2)
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.d.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.d.FlagActive == flagActive!.Trim());

            var items = await qy.OrderBy(x => x.d.DeliveryLocationCode).ThenBy(x => x.d.DealerCode)
                .Select(x => new { x.d.DeliveryLocationCode, x.d.DealerCode, x.dealerName,
                                   x.d.DeliveryLocationName, x.d.FlagActive, x.d.LogLUDateTime, x.d.LogLUBy,
                                   x.d.CreatedDate, x.d.CreatedBy, x.d.CreatedAt, x.d.UpdatedAt })
                .ToListAsync();

            // ===== #635: Ä‘o tháº­t hai háº­u quáº£ cá»§a nguá»“n trĂªn chĂ­nh dá»¯ liá»‡u Ä‘ang cĂ³ =====
            var allLocs = await db.DeliveryLocations.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.DeliveryLocationCode, x.DealerCode }).ToListAsync();
            var dealerCodes = await db.Dealers.Where(x => x.OrgId == t.OrgId).Select(x => x.DealerCode).ToListAsync();
            // â‘  distinct theo Má»˜T cá»™t â‡’ tá»•ng cá»§a nguá»“n = sá»‘ MĂƒ, khĂ´ng pháº£i sá»‘ báº£n ghi
            var sourceMyCountWouldBe = allLocs.Select(x => x.DeliveryLocationCode).Distinct().Count();
            // â‘¡ mĂ£ dĂ¹ng chung bá»Ÿi >1 Ä‘áº¡i lĂ½ â‡’ chĂ­nh lĂ  sá»‘ mĂ£ lĂ m rĂ² bá»™ lá»c Ä‘áº¡i lĂ½
            var codesSharedAcrossDealers = allLocs.GroupBy(x => x.DeliveryLocationCode)
                .Count(g => g.Select(x => x.DealerCode).Distinct().Count() > 1);
            // â‘¢ inner join Mst_Dealer chá»‰ á»Ÿ khá»‘i káº¿t quáº£ â‡’ dĂ²ng bá»‹ nuá»‘t khá»i danh sĂ¡ch nhÆ°ng váº«n Ä‘Æ°á»£c Ä‘áº¿m
            var droppedByDealerJoin = allLocs.Count(x => !dealerCodes.Contains(x.DealerCode));

            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #635 =====
                realKeyIsThePair = "khoa that la CAP (DeliveryLocationCode, DealerCode) â€” chung minh bang Mst_DeliveryLocation_CheckDB (where code = @â€¦ AND DealerCode = @â€¦) va _Delete (delete â€¦ where code = @â€¦ AND DealerCode = @â€¦)",
                getxDistinctsAndJoinsOnHalfTheKey = "nhung _GetX distinct chi tren DeliveryLocationCode va cau ket qua noi nguoc lai CHI theo cot do, KHONG noi lai DealerCode",
                consequenceOneCountIsCodes = "Count(0) dem SO MA chu khong phai so ban ghi (ho #631 â€” tong bi co lai)",
                sourceMyCountWouldBe,
                consequenceTwoDealerFilterLeaks = "loc theo dai ly A chon ra cac MA cua A roi cau ket qua NO LAI sang MOI dai ly dung chung ma do => dia diem giao xe cua dai ly B lot vao danh sach cua A â€” RO RI DU LIEU CHEO DAI LY, khong chi lech so",
                codesSharedAcrossDealers,
                consequenceThreeDealerJoinDropsRows = "inner join Mst_Dealer CHI co o khoi ket qua (de lay DealerName); bang loc/dem KHONG co join nay => dia diem thuoc dai ly da bi xoa khoi Mst_Dealer VAN duoc dem nhung KHONG hien (ho #628)",
                droppedByDealerJoin,
                bothMismatchDirectionsInOneFunction = "mot ham chua CA HAI chieu lech: co tong lai VA lam roi dong â€” dung ket luan net chieu nao",
                portKeepsFullKey = "port loc va sap theo DU CAP (DeliveryLocationCode, DealerCode) nen khong ro ri",
                twoGatewaysTwoFilterSemantics = "endpoint nay port tu duong WinForm/DMS (%â€¦% + GenEqualCondition2); WS Mst_DeliveryLocation_Get goi _GetX dung BuildClause (doi toan tu o dau chuoi, thieu la roi im lang #410) => cung mot danh muc, HAI ngu nghia loc",
                siblingTableIsSafe = "AM TINH doi chung #634: Mst_DeliveryForm khoa MOT cot nen distinct mot cot la dung; cung mot khuon, khac khoa => khac hau qua",
            });
        }).RequireAuthorization();


        // Chi tiáº¿t 1 Ä‘á»‹a Ä‘iá»ƒm theo cáº·p khoĂ¡ (dealerCode, code)
        app.MapGet("/api/deliverylocations/{dealerCode}/{code}", async (
            string dealerCode, string code, AppDbContext db, ITenantContext t) =>
        {
            dealerCode = dealerCode.Trim(); code = code.Trim();
            var d = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealerCode);
            var row = await db.DeliveryLocations.FirstOrDefaultAsync(
                x => x.OrgId == t.OrgId && x.DeliveryLocationCode == code && x.DealerCode == dealerCode);
            if (row is null) return Results.NotFound(new { dealerCode, deliveryLocationCode = code, error = "KhĂ´ng tĂ¬m tháº¥y Ä‘á»‹a Ä‘iá»ƒm giao hĂ ng.", code = "Mst_DeliveryLocation_CheckDB_DeliveryLocationNotFound" });
            return Results.Ok(new
            {
                row.Id, row.DeliveryLocationCode, row.DealerCode, dealerName = d?.DealerName,
                row.DeliveryLocationName, row.FlagActive, row.LogLUDateTime, row.LogLUBy,
                row.CreatedDate, row.CreatedBy, row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();


        // ThĂªm/sá»­a â€” port `Mst_DeliveryLocation_Add` (BizCarSv.Master.cs:11386) vĂ  `_Update`.
        // NÄ‚M guard cá»§a `_Add`, port Ä‘á»§:
        //  1. `DeliveryLocationCode` rá»—ng â‡’ `Add_InvalidDeliveryLocationCode`
        //  2. `DealerCode` rá»—ng â‡’ `Add_InvalidDealerCode`
        //  3. `Mst_Dealer_CheckDB(FlagExist=Yes, FlagActiveList=Active)` â‡’ Ä‘áº¡i lĂ½ pháº£i Tá»’N Táº I **vĂ  ÄANG HOáº T Äá»˜NG**
        //  4. `Mst_DeliveryLocation_CheckDB(code, dealerCode, FlagExistToCheck = **No**)` â‡’ cáº·p khoĂ¡ **khĂ´ng Ä‘Æ°á»£c trĂ¹ng**
        //  5. TĂªn rá»—ng â‡’ lá»—i; tĂªn **> 200 kĂ½ tá»±** â‡’ lá»—i ("TĂªn Ä‘á»‹a Ä‘iá»ƒm khĂ´ng Ä‘Æ°á»£c nháº­p quĂ¡ dĂ i!")
        // â ï¸ `_Add` Ä‘áº·t `FlagActive = Active` Cá»¨NG (khĂ´ng nháº­n tá»« client); chá»‰ `_Update` má»›i Ä‘á»•i Ä‘Æ°á»£c cá».
        app.MapPost("/api/deliverylocations", async (DeliveryLocationDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.DeliveryLocationCode ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            var name = (dto.DeliveryLocationName ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ Ä‘á»‹a Ä‘iá»ƒm giao hĂ ng.", code = "Mst_DeliveryLocation_Add_InvalidDeliveryLocationCode" });
            // đŸ”´ #249 GUARD KĂ Tá»° Äáº¶C BIá»†T â€” `FrmMst_DeliveryLocation.cs` kiá»ƒm `regex.IsMatch(deliveryLocationCode)`.
            //    #232 port mĂ n nĂ y mĂ  Bá» SĂ“T guard; sweep "mĂ n nĂ o dĂ¹ng regex cá»§a lá»›p cha" má»›i lá»™ ra.
            // #257: dĂ¹ng ÄĂNG háº±ng cá»§a nguá»“n `MSG_WARNING_KEYSPE_DELIVERYLOCATIONCODE` (Constants.cs:40) =
            //   "MĂ£ **Ä‘á»‹a Ä‘iá»ƒm** khĂ´ng Ä‘Æ°á»£c phĂ©p chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t" â€” #249 tĂ´i tá»± cháº¿ thĂ nh
            //   "MĂ£ Ä‘á»‹a Ä‘iá»ƒm **giao hĂ ng**â€¦", sai chá»¯ so vá»›i nguá»“n.
            if (HasSpecialChar(code))
                return Results.BadRequest(new { error = "MĂ£ Ä‘á»‹a Ä‘iá»ƒm khĂ´ng Ä‘Æ°á»£c phĂ©p chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t", code = "MSG_WARNING_KEYSPE_DELIVERYLOCATIONCODE", val = code });
            if (dealer.Length == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½.", code = "Mst_DeliveryLocation_Add_InvalidDealerCode" });
            if (name.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn Ä‘á»‹a Ä‘iá»ƒm giao hĂ ng.", code = "Mst_DeliveryLocation_Add_InvalidDeliveryLocationName" });
            if (name.Length > 200) return Results.BadRequest(new { error = "TĂªn Ä‘á»‹a Ä‘iá»ƒm khĂ´ng Ä‘Æ°á»£c nháº­p quĂ¡ dĂ i!", code = "Mst_DeliveryLocation_Add_InvalidDeliveryLocationName" });

            var d = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer);
            if (d is null) return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {dealer} khĂ´ng tá»“n táº¡i.", code = "CommonAppData_DealerNotFound" });
            if (d.FlagActive != "1") return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {dealer} Ä‘ang ngá»«ng hoáº¡t Ä‘á»™ng.", code = "Mst_DeliveryLocation_CheckDB_FlagActiveNotMatched" });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.DeliveryLocations.FirstOrDefaultAsync(
                x => x.OrgId == t.OrgId && x.DeliveryLocationCode == code && x.DealerCode == dealer);
            // Guard 4 cá»§a `_Add` (BizCarSv.Master.cs:11186): CheckDB(FlagExistToCheck = No) â‡’ cáº·p khĂ³a ÄĂƒ Tá»’N Táº I thĂ¬ lá»—i.
            // TrÆ°á»›c Ä‘Ă¢y route nĂ y lĂ  upsert nĂªn guard bá»‹ bá» qua dĂ¹ chĂº thĂ­ch ghi "port Ä‘á»§"; muá»‘n sá»­a thĂ¬ dĂ¹ng PUT /{dealerCode}/{code}.
            if (row is not null)
                return Results.BadRequest(new { error = "MĂ£ Ä‘á»‹a Ä‘iá»ƒm Ä‘Ă£ tá»“n táº¡i trong há»‡ thá»‘ng!", code = "Mst_DeliveryLocation_CheckDB_DeliveryLocationExist", dealerCode = dealer, deliveryLocationCode = code });
            var isNew = true;
            var now = DateTime.Now;
            row = new DeliveryLocation { OrgId = t.OrgId, DeliveryLocationCode = code, DealerCode = dealer, CreatedDate = dto.CreatedDate ?? now, CreatedBy = dto.CreatedBy ?? who, CreatedAt = now, UpdatedAt = now };
            db.DeliveryLocations.Add(row);
            row.FlagActive = "1";   // _Add Ä‘áº·t cá»©ng Active; client khĂ´ng Ä‘á»•i Ä‘Æ°á»£c lĂºc táº¡o
            row.DeliveryLocationName = name;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.DeliveryLocationCode, row.DealerCode, row.DeliveryLocationName,
                                    row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.CreatedDate, row.CreatedBy,
                                    row.CreatedAt, row.UpdatedAt, created = isNew });
        }).RequireAuthorization();


        // Báº­t/táº¯t tráº¡ng thĂ¡i Ä‘á»‹a Ä‘iá»ƒm giao hĂ ng theo cáº·p khoĂ¡ (dealerCode, code)
        app.MapPost("/api/deliverylocations/{dealerCode}/{code}/toggle", async (
            string dealerCode, string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            dealerCode = dealerCode.Trim(); code = code.Trim();
            var row = await db.DeliveryLocations.FirstOrDefaultAsync(
                x => x.OrgId == t.OrgId && x.DeliveryLocationCode == code && x.DealerCode == dealerCode);
            if (row is null) return Results.NotFound(new { dealerCode, deliveryLocationCode = code, error = "KhĂ´ng tĂ¬m tháº¥y Ä‘á»‹a Ä‘iá»ƒm giao hĂ ng.", code = "Mst_DeliveryLocation_CheckDB_DeliveryLocationNotFound" });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.DeliveryLocationCode, row.DealerCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        // XoĂ¡ â€” nguá»“n `Mst_DeliveryLocation_Delete` truyá»n Äá»¦ Cáº¶P (code, dealerCode).
        app.MapDelete("/api/deliverylocations/{dealerCode}/{code}", async (
            string dealerCode, string code, AppDbContext db, ITenantContext t) =>
        {
            dealerCode = dealerCode.Trim(); code = code.Trim();
            var row = await db.DeliveryLocations.FirstOrDefaultAsync(
                x => x.OrgId == t.OrgId && x.DeliveryLocationCode == code && x.DealerCode == dealerCode);
            if (row is null) return Results.NotFound(new { dealerCode, deliveryLocationCode = code, error = "KhĂ´ng tĂ¬m tháº¥y Ä‘á»‹a Ä‘iá»ƒm giao hĂ ng.", code = "Mst_DeliveryLocation_CheckDB_DeliveryLocationNotFound" });
            db.DeliveryLocations.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code, dealerCode });
        }).RequireAuthorization();


        // ===== Äáº¡i lĂ½ (Mst_Dealer) â€” port 1:1 FrmDealer =====
        // ===== #545 VĂ Bá»˜ Lá»ŒC Cá»¦A `SerDealerGet` (kĂªnh ClientService) =====
        // Nguá»“n: `BizCarSv.Master.cs:7623 SerDealerGet` â€” chá»‰ `select * from Mst_Dealer` vá»›i **hai** bá»™ lá»c
        //   `BuildClause("and", "d.DealerCode", â€¦)` vĂ  `BuildClause("and", "d.FlagActive", â€¦)`, **khĂ´ng `order by`**.
        // Báº£n port Ä‘Ă£ cĂ³ Ä‘á»§ cá»™t (#349 Â§12) nhÆ°ng chá»‰ cĂ³ Ă´ tĂ¬m chung `q` â‡’ bĂ¹ hai bá»™ lá»c **theo Ä‘Ăºng cá»™t nguá»“n**.
        // â ï¸ Hai bá»™ lá»c nĂ y dĂ­nh báº«y #410 á»Ÿ nguá»“n (thiáº¿u toĂ¡n tá»­ lĂ  **bá» im láº·ng**) â€” cĂ¹ng lá»›p vá»›i #520.
        // âª Kiá»ƒm tra Ă¢m tĂ­nh: hĂ m **khĂ´ng cĂ³** join nĂ o â‡’ khĂ´ng cĂ³ dĂ²ng bá»‹ nuá»‘t; `select *` nĂªn hĂ¬nh dáº¡ng
        //   káº¿t quáº£ bĂ¡m lÆ°á»£c Ä‘á»“ báº£ng (MiniHTC liá»‡t kĂª tÆ°á»ng minh â€” khĂ¡c **cá»‘ Ă½**, Ä‘Ă£ ghi á»Ÿ #349).
        app.MapGet("/api/dealers", async (AppDbContext db, ITenantContext t, string? q,
            string? dealerCode, string? flagActive) =>
        {
            var query = db.Dealers.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(d => d.DealerCode.Contains(q) || d.DealerName.Contains(q));
            // #545 hai bá»™ lá»c cá»§a nguá»“n.
            if (!string.IsNullOrWhiteSpace(dealerCode)) query = query.Where(d => d.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) query = query.Where(d => d.FlagActive == flagActive!.Trim());
            var items = await query.OrderBy(d => d.DealerCode).Select(d => new
            { d.DealerCode, d.DealerName, d.DealerType, d.BUCode, d.BuPattern, d.ProvinceCode, d.Address, d.Phone, d.Fax, d.Email, d.TaxCode,
              d.FlagDirect, d.FlagActive, d.FlagDealerHTC, d.OrgHCCID, d.NetworkHCCID, d.DealerScale, d.MRKAMCode, d.DealerPhoneNo, d.DealerFaxNo, d.CompanyName, d.CompanyAddress, d.ShowroomAddress,   // #349 Â§12 (merge: sá»­a comment chĂ¨n giá»¯a dĂ²ng)
              d.GarageAddress, d.GarageManagerPhoneNo, d.GaragePhoneNo, d.GarageFaxNo, d.DirectorName, d.DirectorPhoneNo, d.DirectorEmail,
              d.SalesManagerName, d.SalesManagerPhoneNo, d.SalesManagerEmail, d.GarageManagerName, d.GarageManagerEmail,
              d.ContactName, d.Signer, d.SignerPosition, d.CtrNoSigner, d.CtrNoSignerPosition, d.Remark, d.HTCStaffInCharge, d.WarrantyStaffInCharge,   // #977
              d.DealerAddress01, d.DealerAddress02, d.DealerAddress03, d.DealerAddress04, d.DealerAddress05,
              d.FlagTCG, d.FlagOrdTCG, d.FlagAutoLXX, d.FlagAutoMapVIN, d.FlagAutoSOAppr, d.Status,
              d.FlagDoiTac, d.TCKTEmail, d.WsUrlAddr, d.CreatedAt, d.CreatedDate, d.CreatedBy, d.LogLUDateTime, d.LogLUBy }).ToListAsync();   // #362 #1223 #1271 Â§12 #Round131 Â§12
            return Results.Ok(new
            {
                count = items.Count, items,
                // #545 nguá»“n (SerDealerGet) chá»‰ cĂ³ Ä‘Ăºng hai bá»™ lá»c nĂ y vĂ  KHĂ”NG sáº¯p xáº¿p.
                sourceFilters = new[] { "d.DealerCode", "d.FlagActive" },
                sourceHasNoOrderBy = true,
                sourceHasNoJoin = true,
            });
        }).RequireAuthorization();


        // Khá»›p gviewDb_ValidatingEditor gá»‘c: ProvinceCode/BUCode/BuPattern/DealerName báº¯t buá»™c.
        app.MapPost("/api/dealers", async (DealerDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ Ä‘áº¡i lĂ½.", code = "CommonAppData_DealerCodeBeBlank" });
            if (string.IsNullOrWhiteSpace(dto.DealerName))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn Ä‘áº¡i lĂ½.", code = "CommonAppData_DealerNameBeBlank" });
            if (string.IsNullOrWhiteSpace(dto.ProvinceCode))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ tá»‰nh thĂ nh.", code = "Mst_Dealer_InvalidProvinceCode" });
            if (string.IsNullOrWhiteSpace(dto.BUCode))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ Ä‘Æ¡n vá»‹ kinh doanh (BUCode).", code = "Mst_Dealer_InvalidBUCode" });
            if (string.IsNullOrWhiteSpace(dto.BuPattern))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p phĂ¢n loáº¡i BU (BuPattern).", code = "Mst_Dealer_InvalidBuPattern" });
            var code = dto.DealerCode.Trim().ToUpperInvariant();
            var d = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == code);
            if (d is null) { d = new Dealer { OrgId = t.OrgId, DealerCode = code, CreatedDate = dto.CreatedDate ?? DateTime.Now, CreatedBy = dto.CreatedBy ?? (user.Identity?.Name ?? "system") }; db.Dealers.Add(d); }
            d.DealerName = dto.DealerName.Trim(); d.DealerType = dto.DealerType; d.BUCode = dto.BUCode; d.BuPattern = dto.BuPattern; d.ProvinceCode = dto.ProvinceCode;
            d.Address = dto.Address; d.Phone = dto.Phone; d.Fax = dto.Fax; d.Email = dto.Email; d.TaxCode = dto.TaxCode;
            d.FlagDirect = dto.FlagDirect; d.FlagActive = dto.FlagActive; d.DealerScale = dto.DealerScale;
            d.FlagDealerHTC = dto.FlagDealerHTC;   // #335 Â§12
            // ===== đŸ”´ #349 HAI MĂƒ Äá»NH DANH HCC cá»§a Ä‘áº¡i lĂ½ =====
            // Trong **má»i** cĂ¢y nguá»“n, `OrgHCCID`/`NetworkHCCID` chá»‰ xuáº¥t hiá»‡n á»Ÿ má»‡nh Ä‘á» Äá»ŒC
            //   (`md.OrgHCCID OrgID`, `md.NetworkHCCID NetworkID` â€” `BizCarSv.HCC.cs:76`, `BizHTC.HCC.cs:367`â€¦)
            //   Ä‘á»ƒ dá»±ng payload gá»­i HCC; **khĂ´ng cĂ³ cĂ¢u GHI nĂ o**. ChĂºng lĂ  **dá»¯ liá»‡u master** cá»§a Ä‘áº¡i lĂ½,
            //   nháº­p qua mĂ n danh má»¥c chá»© khĂ´ng do nghiá»‡p vá»¥ sinh ra.
            // â‡’ Thiáº¿u Ä‘Æ°á»ng ghi thĂ¬ payload HCC **vÄ©nh viá»…n rá»—ng hai trÆ°á»ng Ä‘á»‹nh danh** â€” tĂ­ch há»£p khĂ´ng cháº¡y Ä‘Æ°á»£c.
            //   ÄÆ°a vĂ o chĂ­nh cá»•ng master Ä‘áº¡i lĂ½ (cĂ¹ng cĂ¡ch Ä‘Ă£ lĂ m vá»›i `FlagDealerHTC` á»Ÿ #335), KHĂ”NG pháº£i
            //   tá»± cháº¿ luáº­t nghiá»‡p vá»¥: Ä‘Ă¢y lĂ  Ă´ nháº­p danh má»¥c nhÆ° `50` trÆ°á»ng master khĂ¡c cá»§a endpoint nĂ y.
            d.OrgHCCID = dto.OrgHCCID; d.NetworkHCCID = dto.NetworkHCCID;
            d.DealerPhoneNo = dto.DealerPhoneNo; d.DealerFaxNo = dto.DealerFaxNo; d.CompanyName = dto.CompanyName; d.CompanyAddress = dto.CompanyAddress;
            d.ShowroomAddress = dto.ShowroomAddress; d.GarageAddress = dto.GarageAddress; d.GarageManagerPhoneNo = dto.GarageManagerPhoneNo; d.GaragePhoneNo = dto.GaragePhoneNo; d.GarageFaxNo = dto.GarageFaxNo;
            d.DirectorName = dto.DirectorName; d.DirectorPhoneNo = dto.DirectorPhoneNo; d.DirectorEmail = dto.DirectorEmail;
            d.SalesManagerName = dto.SalesManagerName; d.SalesManagerPhoneNo = dto.SalesManagerPhoneNo; d.SalesManagerEmail = dto.SalesManagerEmail;
            d.GarageManagerName = dto.GarageManagerName; d.GarageManagerEmail = dto.GarageManagerEmail;
            d.ContactName = dto.ContactName; d.Signer = dto.Signer; d.SignerPosition = dto.SignerPosition; d.CtrNoSigner = dto.CtrNoSigner; d.CtrNoSignerPosition = dto.CtrNoSignerPosition;
            d.Remark = dto.Remark; d.HTCStaffInCharge = dto.HTCStaffInCharge; d.WarrantyStaffInCharge = dto.WarrantyStaffInCharge;   // #977
            d.WsUrlAddr = dto.WsUrlAddr;   // #1223
            d.DealerAddress01 = dto.DealerAddress01; d.DealerAddress02 = dto.DealerAddress02; d.DealerAddress03 = dto.DealerAddress03; d.DealerAddress04 = dto.DealerAddress04; d.DealerAddress05 = dto.DealerAddress05;
            d.FlagTCG = dto.FlagTCG; d.FlagOrdTCG = dto.FlagOrdTCG; d.FlagAutoLXX = dto.FlagAutoLXX; d.FlagAutoMapVIN = dto.FlagAutoMapVIN; d.FlagAutoSOAppr = dto.FlagAutoSOAppr;
            d.Status = dto.Status ?? "1";
            d.FlagDoiTac = dto.FlagDoiTac == "1" ? "1" : "0"; d.TCKTEmail = string.IsNullOrWhiteSpace(dto.TCKTEmail) ? null : dto.TCKTEmail.Trim();   // #362
            d.LogLUDateTime = DateTime.Now; d.LogLUBy = dto.LogLUBy ?? (user.Identity?.Name ?? "system");
            await db.SaveChangesAsync();
            return Results.Ok(new { d.DealerCode, d.DealerName, d.Status, d.FlagDoiTac, d.TCKTEmail, d.CreatedDate, d.CreatedBy, d.LogLUDateTime, d.LogLUBy });
        }).RequireAuthorization();


        // Import hĂ ng loáº¡t data tháº­t tá»« Mst_Dealer (SQL nguá»“n 2010.HTC) â€” dedupe theo DealerCode.
        app.MapPost("/api/import/dealers", async (List<ImportDealerRowDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u import." });
            int added = 0, updated = 0;
            foreach (var r in rows)
            {
                if (string.IsNullOrWhiteSpace(r.DealerCode)) continue;
                var code = r.DealerCode.Trim().ToUpperInvariant();
                var d = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == code);
                if (d is null) { d = new Dealer { OrgId = t.OrgId, DealerCode = code }; db.Dealers.Add(d); added++; } else updated++;
                d.DealerName = r.DealerName ?? d.DealerName; d.DealerType = r.DealerType; d.BUCode = r.BUCode; d.BuPattern = r.BuPattern; d.ProvinceCode = r.ProvinceCode;
                d.DealerPhoneNo = r.DealerPhoneNo; d.DealerFaxNo = r.DealerFaxNo; d.CompanyName = r.CompanyName; d.CompanyAddress = r.CompanyAddress; d.ShowroomAddress = r.ShowroomAddress;
                d.TaxCode = r.TaxCode; d.DirectorName = r.DirectorName; d.DirectorPhoneNo = r.DirectorPhoneNo; d.DirectorEmail = r.DirectorEmail;
                d.ContactName = r.ContactName; d.FlagDirect = r.FlagDirect; d.FlagActive = r.FlagActive; d.DealerScale = r.DealerScale; d.Remark = r.Remark;
                d.Status = r.FlagActive == "0" ? "0" : "1";
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, updated, total = rows.Count });
        }).RequireAuthorization();


        app.MapDelete("/api/dealers/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var d = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == code);
            if (d is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y Ä‘áº¡i lĂ½.", code = "CommonAppData_MstDealerNotFound", dealerCode = code });
            db.Dealers.Remove(d); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // ===== Báº£ng giĂ¡ xe (Mst_CarPrice) â€” port 1:1 FrmCarPrice =====
        app.MapGet("/api/carprices", async (AppDbContext db, ITenantContext t, string? model) =>
        {
            var query = db.CarPrices.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) query = query.Where(c => c.ModelCode.Contains(model));
            var items = await query.OrderBy(c => c.ModelCode).ThenByDescending(c => c.EffectiveDate).Select(c => new
            { c.Id, c.ModelCode, c.SpecCode, c.ColorCode, c.EffectiveDate, c.SoType, c.Price, c.Vat, priceVat = c.Price * (1 + c.Vat / 100), c.Status, c.CreatedAt, c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy }).ToListAsync();   // #1254 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Khá»›p gviewDbPrice_ValidatingEditor gá»‘c: khoĂ¡ há»—n há»£p Model+Spec+Color+EffectiveDate+SoType (1 model/spec/color cĂ³ NHIá»€U giĂ¡ theo thá»i Ä‘iá»ƒm+loáº¡i Ä‘Æ¡n) â€” trÆ°á»›c audit chá»‰ khoĂ¡ theo Model+Spec+Color (máº¥t hoĂ n toĂ n tĂ­nh nÄƒng lá»‹ch sá»­ giĂ¡).
        app.MapPost("/api/carprices", async (CarPriceDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n ModelCode." });
            if (dto.Price < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_NOT_NUMERIC", message = "Price khĂ´ng há»£p lá»‡." });
            if (dto.EffectiveDate is null) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n EffectiveDate." });
            var model = dto.ModelCode.Trim().ToUpperInvariant();
            var spec = dto.SpecCode?.Trim().ToUpperInvariant() ?? "";
            var color = dto.ColorCode?.Trim().ToUpperInvariant() ?? "";
            var soType = dto.SoType?.Trim().ToUpperInvariant() ?? "";
            if (!string.IsNullOrEmpty(spec) && !await db.CarSpecs.AnyAsync(s => s.OrgId == t.OrgId && s.ModelCode == model && s.SpecCode == spec && s.FlagActive == "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode", message = $"MĂ£ spec '{spec}' cá»§a MĂ£ model '{model}' khĂ´ng há»£p lá»‡!" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var c = await db.CarPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && (x.SpecCode ?? "") == spec && (x.ColorCode ?? "") == color && x.EffectiveDate == dto.EffectiveDate && x.SoType == soType);
            if (c is null)
            {
                c = new CarPrice { OrgId = t.OrgId, ModelCode = model, SpecCode = spec, ColorCode = color, EffectiveDate = dto.EffectiveDate.Value, SoType = soType, CreatedDate = now, CreatedBy = who };
                db.CarPrices.Add(c);
            }
            c.Price = dto.Price; c.Vat = dto.Vat ?? 10; c.Status = dto.Status ?? "1";
            c.LogLUDateTime = now; c.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.ModelCode, c.SpecCode, c.ColorCode, c.EffectiveDate, c.SoType, c.Price, c.Vat, c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        app.MapDelete("/api/carprices/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.CarPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstCarPriceNotFound", id });
            db.CarPrices.Remove(c); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        }).RequireAuthorization();


        // audit 2026-09-03: cá»¥m "/api/customers" (Customer entity, twin trace sai FrmCustomerBase) Ä‘Ă£ XOĂ â€”
        // xem chĂº thĂ­ch trong Entities.cs. DĂ¹ng /api/dealercustomers (DealerCustomer, port Ä‘Ăºng FrmNewCustomer)
        // cho nghiá»‡p vá»¥ khĂ¡ch hĂ ng, vĂ  /api/master/CustomerBase cho danh má»¥c "Nguá»“n khĂ¡ch hĂ ng".

        // ===== NhĂ¢n viĂªn bĂ¡n hĂ ng (Mst_SalesMan) â€” port 1:1 FrmCreateSalesMan =====
        // #5766: them 4 bo loc ngay + FlagActive dung nguyen SearchSalesMan (DealerService.cs:3064,
        // FrmSalesMan.btnSearch_Click) â€” man NAY (FrmSalesMan, Mst_SalesMan) KHAC FrmMngSalesManApproved/
        // FrmMngSalesManHTC (Mst_DlSalesMan, da port #119). Doc toan van Mst_SalesMan_GetX_New20210415
        // (Biz.HTC.WH.cs:18014 vo -> SQL CommonSQLQuery.cs:1230, 12 bang tam) xac nhan CAC COT DAN XUAT
        // (DayDealerCur/DayWorkOld tinh luy ke qua Mst_SalesManHistoryInactive, tong CC/Training, danh sach
        // Certificate, so Violation qua HR_SalesManViolate) KHONG bounded â€” can dau tu rieng, GHI NO rieng
        // (xem debtNote). Phan CO THE port ngay: 4 bo loc (StartDate/EndDate tu-den, FlagActive) tren route
        // /api/salesmen DA CO san (chi thieu filter, khong thieu entity/route).
        app.MapGet("/api/salesmen", async (AppDbContext db, ITenantContext t, string? q, string? dealer,
            DateTime? startedDateFrom, DateTime? startedDateTo, DateTime? endDateFrom, DateTime? endDateTo, string? flagActive) =>
        {
            var query = db.SalesMen.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(s => s.SalesManCode.Contains(q) || s.SalesManName.Contains(q));
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(s => s.DealerCode == dealer);
            // #5766: SearchSalesMan dung ">="/"<=" tren SMStartDate/SMEndDate (khong phai khoang "StdDTime" chuan
            // #B57/#dmssales-stddate-vs-stddtime) â€” port giu dung nguyen ">="/"<=" vi nguon khong chuan hoa gio.
            if (startedDateFrom != null) query = query.Where(s => s.StartDate != null && s.StartDate >= startedDateFrom);
            if (startedDateTo != null) query = query.Where(s => s.StartDate != null && s.StartDate <= startedDateTo);
            if (endDateFrom != null) query = query.Where(s => s.EndDate != null && s.EndDate >= endDateFrom);
            if (endDateTo != null) query = query.Where(s => s.EndDate != null && s.EndDate <= endDateTo);
            // #5766: nguon "strFlagActive" khi CO (chkActive.Checked) loc "SMStatus notin '0'" (tuc DANG LAM VIEC:
            // chinh thuc/thu viec/CTV), KHONG phai so FlagActive â€” giu dung ten tham so client (de khop UI cu) nhung
            // ap dung dung cot/dieu kien nguon.
            if (!string.IsNullOrWhiteSpace(flagActive)) query = query.Where(s => s.SMStatus != "0");
            var items = await query.OrderBy(s => s.SalesManCode).Take(500).Select(s => new
            { s.SalesManCode, s.SalesManName, s.DealerCode, s.DepartmentCode, s.SalesType, s.Phone, s.Email, s.Status,
              s.Gender, s.DateOfBirth, s.Address, s.ProvinceCode, s.QualificationCode, s.Specialized, s.YearExperience,
              s.StartDate, s.EndDate, s.Position, s.PositionCode, s.CertificateCode, s.SMHyundaiCode, s.IdentityCardNo,
              s.WebsiteLink, s.FacebookLink, s.FanpageLink, s.GroupLink, s.ZaloLink, s.AccountHTA, s.LastestUpdDateTime, s.SMStatus }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                debtNote538 = "NO - KHONG DOAN: FrmSalesMan con can cot dan xuat tu Mst_SalesMan_GetX_New20210415 (12 bang tam, CommonSQLQuery.cs:1230) - DayDealerCur/DayWorkOld (so ngay lam viec LUY KE qua Mst_SalesManHistoryInactive, tinh ca cac lan nghi-lam-lai), tong CC (cham soc khach hang), tong Training, danh sach Certificate, so Violation (HR_SalesManViolate). KHONG co entity/bang tuong duong nao trong Mini cho Mst_SalesManHistoryInactive/HR_SalesManViolate - can dau tu rieng (schema moi + doc sau tung bang), KHONG doan cong thuc.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/salesmen", async (SalesManDto dto, AppDbContext db, ITenantContext t) =>
        {
            // audit 2026-09-03: bá»• sung guard Ä‘Ăºng nguá»“n FrmCreateSalesMan.btnSave_Click (trÆ°á»›c chá»‰ check SalesManName)
            if (string.IsNullOrWhiteSpace(dto.SMHyundaiCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p MĂ£ nhĂ¢n viĂªn Hyundai!" });
            if (string.IsNullOrWhiteSpace(dto.IdentityCardNo)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Sá»‘ CMND/ tháº» CCCD!" });
            if (string.IsNullOrWhiteSpace(dto.DepartmentCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n MĂ£ phĂ²ng ban!" });
            if (string.IsNullOrWhiteSpace(dto.SalesType)) return Results.BadRequest(new { error = "ChÆ°a chá»n MĂ£ loáº¡i nhĂ¢n viĂªn!" });
            if (string.IsNullOrWhiteSpace(dto.SalesManName)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Há» vĂ  tĂªn nhĂ¢n viĂªn!" });
            if (string.IsNullOrWhiteSpace(dto.Gender)) return Results.BadRequest(new { error = "ChÆ°a chá»n Giá»›i tĂ­nh!" });
            if (dto.DateOfBirth is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p NgĂ y sinh!" });
            if (string.IsNullOrWhiteSpace(dto.Phone)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Sá»‘ Ä‘iá»‡n thoáº¡i nhĂ¢n viĂªn!" });
            if (!System.Text.RegularExpressions.Regex.IsMatch(dto.Phone.Trim(), @"^0\d{9,10}$")) return Results.BadRequest(new { error = "Sá»‘ Ä‘iá»‡n thoáº¡i khĂ´ng há»£p lá»‡!" });
            if (string.IsNullOrWhiteSpace(dto.Status) || dto.Status == "0") return Results.BadRequest(new { error = "ChÆ°a chá»n Tráº¡ng thĂ¡i!" });
            if (string.IsNullOrWhiteSpace(dto.PositionCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Chá»©c vá»¥!" });
            if (!string.IsNullOrWhiteSpace(dto.Email) && !System.Text.RegularExpressions.Regex.IsMatch(dto.Email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
                return Results.BadRequest(new { error = "Email khĂ´ng há»£p lá»‡!" });
            // #315 Mst_SalesManType_CheckDB_New20180619(dept, SMType, exist=1, FlagActive=1) + luáº­t FlagEmail cá»§a nguá»“n
            // (Mst_SalesMan_Update_New20230306 / CreateMulti_New20230306, Biz.HTC.WH.cs:18684-18712 / 20901):
            // "Äá»‘i vá»›i loáº¡i nhĂ¢n viĂªn cĂ³ FlagEmail = 1 then báº¯t buá»™c nháº­p Email" â‡’ Mst_SalesMan_Update_InvalidSMEmail.
            var smTypeRow = await db.SalesManTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DepartmentCode == dto.DepartmentCode.Trim() && x.SMType == dto.SalesType.Trim());
            if (smTypeRow is null || smTypeRow.FlagActive != "1")
                return Results.BadRequest(new { error = $"Loáº¡i nhĂ¢n viĂªn {dto.SalesType}/{dto.DepartmentCode} khĂ´ng tá»“n táº¡i hoáº·c ngá»«ng hoáº¡t Ä‘á»™ng (Mst_SalesManType)." });
            if (smTypeRow.FlagEmail == "1" && string.IsNullOrWhiteSpace(dto.Email))
                return Results.BadRequest(new { error = $"Loáº¡i nhĂ¢n viĂªn {smTypeRow.SMType} báº¯t buá»™c nháº­p Email (Mst_SalesMan_Update_InvalidSMEmail)." });
            if (string.IsNullOrWhiteSpace(dto.Address)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Äá»‹a chá»‰!" });
            if (string.IsNullOrWhiteSpace(dto.ProvinceCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n QuĂª quĂ¡n!" });
            // #319 Mst_Qualification_CheckDB(exist=1, active=1) â€” cáº£ Update_New20230306 láº«n CreateMulti_New20230306.
            var qualCode = (dto.QualificationCode ?? "").Trim();
            if (!await db.MstQualifications.AnyAsync(x => x.OrgId == t.OrgId && x.QualificationCode == qualCode && x.FlagActive == "1"))
                return Results.BadRequest(new { error = $"TrĂ¬nh Ä‘á»™ chuyĂªn mĂ´n {qualCode} khĂ´ng tá»“n táº¡i hoáº·c ngá»«ng hoáº¡t Ä‘á»™ng (Mst_Qualification)." });
            // #319 Update_New20230306 báº¯t buá»™c SMPosition (InvalidSMPosition).
            if (string.IsNullOrWhiteSpace(dto.Position)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Chá»©c vá»¥ (Mst_SalesMan_Update_InvalidSMPosition)." });

            if (string.IsNullOrWhiteSpace(dto.Specialized)) return Results.BadRequest(new { error = "ChÆ°a nháº­p ChuyĂªn ngĂ nh!" });
            if (string.IsNullOrWhiteSpace(dto.QualificationCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n TrĂ¬nh Ä‘á»™ chuyĂªn mĂ´n!" });
            if (string.IsNullOrWhiteSpace(dto.CertificateCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n Chá»©ng chá»‰!" });
            if (dto.StartDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p NgĂ y báº¯t Ä‘áº§u!" });
            if (dto.SalesType.Trim().Equals("TVBH", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(dto.WebsiteLink)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Website!" });
                if (string.IsNullOrWhiteSpace(dto.FacebookLink)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Facebook cĂ¡ nhĂ¢n!" });
                if (string.IsNullOrWhiteSpace(dto.FanpageLink)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Fanpage!" });
                if (string.IsNullOrWhiteSpace(dto.GroupLink)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Group!" });
                if (string.IsNullOrWhiteSpace(dto.ZaloLink)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Zalo!" });
            }
            var code = string.IsNullOrWhiteSpace(dto.SalesManCode) ? "NV" + DateTime.Now.ToString("yyMMddHHmmss") : dto.SalesManCode.Trim().ToUpperInvariant();
            var s = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == code);
            // #319 Táº O Má»I (CreateMulti_New20230306) Ä‘á»‘i chiáº¿u Cáº¢ SMPosition láº«n SMPostionCode vá»›i Mst_Position (exist + active);
            //      Sá»¬A (Update_New20230306) KHĂ”NG Ä‘á»‘i chiáº¿u danh má»¥c chá»©c vá»¥ â€” giá»¯ Ä‘Ăºng khĂ¡c biá»‡t cá»§a nguá»“n.
            if (s is null)
            {
                foreach (var pc in new[] { dto.Position!.Trim(), dto.PositionCode!.Trim() }.Distinct())
                    if (!await db.MstPositions.AnyAsync(x => x.OrgId == t.OrgId && x.PositionCode == pc && x.FlagActive == "1"))
                        return Results.BadRequest(new { error = $"Chá»©c vá»¥ {pc} khĂ´ng tá»“n táº¡i hoáº·c ngá»«ng hoáº¡t Ä‘á»™ng (Mst_Position)." });
            }
            if (s is null) { s = new SalesMan { OrgId = t.OrgId, SalesManCode = code }; db.SalesMen.Add(s); }
            s.SalesManName = dto.SalesManName.Trim(); s.DealerCode = dto.DealerCode; s.DepartmentCode = dto.DepartmentCode; s.SalesType = dto.SalesType;
            s.Phone = dto.Phone; s.Email = dto.Email; s.Status = dto.Status ?? "1";
            s.Gender = dto.Gender; s.DateOfBirth = dto.DateOfBirth; s.Address = dto.Address; s.ProvinceCode = dto.ProvinceCode;
            s.QualificationCode = dto.QualificationCode; s.Specialized = dto.Specialized; s.YearExperience = dto.YearExperience;
            s.StartDate = dto.StartDate; s.EndDate = dto.EndDate; s.Position = dto.Position; s.PositionCode = dto.PositionCode;
            s.CertificateCode = dto.CertificateCode; s.SMHyundaiCode = dto.SMHyundaiCode; s.IdentityCardNo = dto.IdentityCardNo;
            s.WebsiteLink = dto.WebsiteLink; s.FacebookLink = dto.FacebookLink; s.FanpageLink = dto.FanpageLink;
            s.GroupLink = dto.GroupLink; s.ZaloLink = dto.ZaloLink; s.AccountHTA = dto.AccountHTA;
            // #B269 - nguon ghi moc cap nhat ho so NVBH gan nhat (Mst_SalesMan.LastestUpdDateTime);
            // bao cao Rpt_UpdSalesManByDelear chon "top 1 ... order by LastestUpdDateTime desc" theo cot nay.
            s.LastestUpdDateTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { s.SalesManCode, s.SalesManName, s.Status });
        }).RequireAuthorization();


        // ===== #5692 BĂO CĂO THEO DĂ•I Cáº¬P NHáº¬T NVBH THEO Äáº I LĂ â€” `FrmRptUpdSalesManByDealer` (2010.HTC, CHUA_CO) =====
        // Nguá»“n: `ReportService.Rpt_UpdSalesManByDelear(bool dataWH)` â†’ WS `Rpt_UpdSalesManByDelear`/`_WH`
        //   (`WSHTC.asmx.cs:31901`) â†’ biz LIVE `Rpt_UpdSalesManByDelear_New20181115` (`BizHTC.zzzzCode.cs:16448`,
        //   `_dbMain` â€” báº£n `_WH` cĂ¹ng SQL cháº¡y `_dbWH`, Mini 1 CSDL nĂªn gá»™p 1 route nhÆ° #5684/#296/#1544).
        // SQL: vá»›i má»—i Ä‘áº¡i lĂ½ ACTIVE, láº¥y NVBH cĂ³ `LastestUpdDateTime` Má»I NHáº¤T (`top 1 â€¦ order by â€¦ desc`,
        //   KHĂ”NG lá»c SMStatus/SalesType), rá»“i `inner join Mst_SalesMan` theo SMCode â‡’ Ä‘áº¡i lĂ½ KHĂ”NG cĂ³ báº¥t ká»³
        //   NVBH nĂ o bá»‹ LOáº I khá»i káº¿t quáº£ (inner join rá»›t NULL SMCode).
        // đŸ”´ Guard nguá»“n: `myCommon_CheckHTCDirect` bá»‹ COMMENT TRá»ŒN (dĂ²ng 16499-16503) â‡’ KHĂ”NG guard â€” giá»¯ Ä‘Ăºng,
        //   khĂ´ng tá»± thĂªm `flagDirect`. `@strBUPatternOfUser` náº¡p nhÆ°ng SQL khĂ´ng dĂ¹ng (ca thá»© 11 cá»§a há» lá»—i Ä‘Ă£
        //   ghi á»Ÿ #B45-#B53/#B269...) â‡’ scope BU VĂ” HIá»†U á»Ÿ nguá»“n â€” port KHĂ”NG tá»± thĂªm lá»c theo ngÆ°á»i gá»i.
        // đŸ“Œ Â§12: `Mst_Dealer`â†’`Dealer` (BUCode/Status/DealerName Ä‘á»§), `Mst_SalesMan`â†’`SalesMan`
        //   (`LastestUpdDateTime` Ä‘Ă£ cĂ³ tá»« #B269, SalesManCode=SMCode) â€” KHĂ”NG cáº§n entity má»›i.
        app.MapGet("/api/reports/upd-salesman-by-dealer", async (AppDbContext db, ITenantContext t) =>
        {
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.Status == "1").AsNoTracking().ToListAsync();
            var salesMen = await db.SalesMen.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var items = dealers
                .Select(d => new { d.DealerCode, d.DealerName,
                    latest = salesMen.Where(s => s.DealerCode == d.DealerCode)
                        .OrderByDescending(s => s.LastestUpdDateTime).FirstOrDefault() })
                .Where(x => x.latest != null)   // inner join Mst_SalesMan theo SMCode => dai ly khong co NVBH nao bi roi
                .Select(x => new { x.DealerCode, x.DealerName, SMCode = x.latest!.SalesManCode, x.latest.LastestUpdDateTime })
                .OrderBy(x => x.DealerCode, StringComparer.Ordinal)
                .ToList();
            return Results.Ok(new
            {
                count = items.Count, items,
                singleDbNote = "#5692: nguon co 2 ham (Main/WH) chay CUNG SQL tren 2 DB khac nhau qua dataWH; Mini 1 DB nen gop 1 route.",
                sourceNoGuardNote = "#5692: myCommon_CheckHTCDirect bi comment tron o nguon => KHONG co guard, port giu dung khong tu them flagDirect.",
                buScopeDeadNote = "#5692: @strBUPatternOfUser nap nhung SQL khong dung mot lan nao (ca thu 11 cua ho loi nay, sau #B45-#B53/#B269) => scope theo nguoi goi VO HIEU o nguon, port khong tu them loc.",
            });
        }).RequireAuthorization();


        // #5589 â€” Sá»­a PHĂ’NG BAN / LOáº I NVBH theo lĂ´ (Support_Mst_SalesMan_UpdateDepartmentAndSMType â€”
        // 2010.HTC Biz.HTC.WH.hkt.cs:7470). TWIN: chá»‰ `TERP.WSHTC.64` (99643). =====
        // đŸ”´ Nguá»“n cĂ³ **BA nhĂ¡nh update** tuá»³ trÆ°á»ng nĂ o thá»±c sá»± Ä‘á»•i (cáº£ hai / chá»‰ phĂ²ng ban / chá»‰ loáº¡i) â€”
        //    chá»‰ ghi Ä‘Ăºng cá»™t Ä‘Ă£ Ä‘á»•i, khĂ´ng Ä‘á»¥ng cá»™t kia. GiĂ¡ trá»‹ má»›i Ä‘á»ƒ trá»‘ng â‡’ **giá»¯ giĂ¡ trá»‹ hiá»‡n táº¡i**.
        // đŸ”´ Guard nguá»“n: cáº·p (`DepartmentCode`, `SMType`) má»›i pháº£i tá»“n táº¡i trong `Mst_SalesManType`
        //    (master khoĂ¡ kĂ©p) â€” MiniHTC CĂ“ master nĂ y nĂªn guard Ä‘Ă£ port Ä‘á»§.
        // đŸ”´ 2 guard THIáº¾U, phĂ¡t hiá»‡n khi Ä‘á»c láº¡i Ä‘áº§y Ä‘á»§ `:7620-7651`: (1) `SMStatus` KHĂ”NG Ä‘Æ°á»£c = "0" â€”
        //    nhĂ¢n viĂªn "Ä‘Ă£ nghá»‰ viá»‡c á»Ÿ Ä‘áº¡i lĂ½ nĂ y" bá»‹ cháº·n sá»­a (`SaleManOffThisDealer`); (2) cáº£ hai trÆ°á»ng má»›i
        //    (`DepartmentCodeNew`+`SMTypeNew`) Rá»–NG CĂ™NG LĂC lĂ  lá»—i input (`DepartmentCodeAndSalesTypeIsNotNull`,
        //    nguá»“n tá»« chá»‘i 400 dĂ¹ "khĂ´ng Ä‘á»•i gĂ¬" â€” khĂ´ng pháº£i chá»‰ bá» qua láº·ng láº½). ÄĂ£ thĂªm cáº£ hai.
        app.MapGet("/api/salesmen/dept-smtype-history", async (AppDbContext db, ITenantContext t, string? smCode) =>
        {
            var qy = db.SalesManUpdDeptSMTypeHiss.Where(h => h.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(smCode)) qy = qy.Where(h => h.SMCode == smCode.Trim().ToUpperInvariant());
            var items = await qy.OrderByDescending(h => h.Id).Take(500)
                .Select(h => new { h.SMCode, h.DepartmentCodeOld, h.DepartmentCodeNew, h.SMTypeOld, h.SMTypeNew, h.UpdDTime, h.UpdBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/salesmen/update-dept-smtype", async (SalesManUpdDeptDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // #5589
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.SMCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n nhĂ¢n viĂªn nĂ o." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            int changedDept = 0, changedType = 0, skipped = 0;
            foreach (var r in rows)
            {
                var code = r.SMCode!.Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(r.DepartmentCodeNew) && string.IsNullOrWhiteSpace(r.SMTypeNew))
                    return Results.BadRequest(new { error = $"{code}: mĂ£ phĂ²ng ban + loáº¡i NVBH khĂ´ng Ä‘Æ°á»£c cĂ¹ng rá»—ng." });
                var sm = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == code);
                if (sm is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y nhĂ¢n viĂªn {code}." });
                if (sm.Status == "0") return Results.BadRequest(new { error = $"NhĂ¢n viĂªn {code} Ä‘Ă£ nghá»‰ viá»‡c á»Ÿ Ä‘áº¡i lĂ½ nĂ y." });

                var deptOld = sm.DepartmentCode ?? "";
                var typeOld = sm.SalesType ?? "";
                // GiĂ¡ trá»‹ má»›i Ä‘á»ƒ trá»‘ng â‡’ giá»¯ nguyĂªn giĂ¡ trá»‹ hiá»‡n táº¡i (nguá»“n gĂ¡n láº¡i tá»« DB).
                var deptNew = string.IsNullOrWhiteSpace(r.DepartmentCodeNew) ? deptOld : r.DepartmentCodeNew!.Trim().ToUpperInvariant();
                var typeNew = string.IsNullOrWhiteSpace(r.SMTypeNew) ? typeOld : r.SMTypeNew!.Trim().ToUpperInvariant();

                var deptChanged = !string.Equals(deptOld, deptNew, StringComparison.OrdinalIgnoreCase);
                var typeChanged = !string.Equals(typeOld, typeNew, StringComparison.OrdinalIgnoreCase);
                if (!deptChanged && !typeChanged) { skipped++; continue; }

                // Guard: cáº·p (phĂ²ng ban, loáº¡i NVBH) pháº£i cĂ³ trong master khoĂ¡ kĂ©p.
                var okPair = await db.SalesManTypes.AnyAsync(x => x.OrgId == t.OrgId && x.DepartmentCode == deptNew && x.SMType == typeNew);
                if (!okPair) return Results.BadRequest(new { error = $"Cáº·p phĂ²ng ban/loáº¡i NVBH ({deptNew}/{typeNew}) khĂ´ng cĂ³ trong danh má»¥c." });

                db.SalesManUpdDeptSMTypeHiss.Add(new SalesManUpdDeptSMTypeHis
                {
                    OrgId = t.OrgId, SMCode = code,
                    DepartmentCodeOld = deptOld, DepartmentCodeNew = deptNew,
                    SMTypeOld = typeOld, SMTypeNew = typeNew,
                    UpdDTime = now, UpdBy = who,
                });
                // Ba nhĂ¡nh cá»§a nguá»“n: chá»‰ ghi Ä‘Ăºng cá»™t Ä‘Ă£ Ä‘á»•i.
                if (deptChanged) { sm.DepartmentCode = deptNew; changedDept++; }
                if (typeChanged) { sm.SalesType = typeNew; changedType++; }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { rows = rows.Count, changedDept, changedType, skipped });
        }).RequireAuthorization();


        app.MapDelete("/api/salesmen/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var s = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == code);
            if (s is null) return Results.NotFound(new { code });
            db.SalesMen.Remove(s); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // Import hĂ ng loáº¡t NVBH tháº­t tá»« Mst_SalesMan (SQL nguá»“n 2010.HTC, 18490 dĂ²ng tháº­t). Dedupe theo SalesManCode.
        app.MapPost("/api/import/salesmen", async (List<ImportSalesManDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u import." });
            int added = 0, skipped = 0;
            foreach (var r in rows)
            {
                if (string.IsNullOrWhiteSpace(r.SMCode) || string.IsNullOrWhiteSpace(r.SMName)) { skipped++; continue; }
                var code = r.SMCode.Trim().ToUpperInvariant();
                if (await db.SalesMen.AnyAsync(x => x.OrgId == t.OrgId && x.SalesManCode == code)) { skipped++; continue; }
                db.SalesMen.Add(new SalesMan
                {
                    OrgId = t.OrgId, SalesManCode = code, SalesManName = r.SMName.Trim(), DealerCode = r.DealerCode, DepartmentCode = r.DepartmentCode,
                    SalesType = r.SMType, Phone = r.SMPhoneNo, Email = r.SMEmail, Status = r.SMStatus == "0" ? "0" : "1",
                    Gender = r.SMGender, DateOfBirth = DateTime.TryParse(r.SMDateOfBirth, out var dob) ? dob : null, Address = r.SMAddress,
                    ProvinceCode = r.ProvinceCode, QualificationCode = r.QualificationCode, Specialized = r.SMSpecialized,
                    StartDate = DateTime.TryParse(r.SMStartDate, out var sd) ? sd : null, PositionCode = r.SMPostionCode,
                    SMHyundaiCode = r.SMHyundaiCode, IdentityCardNo = r.IdentityCardNo,
                    WebsiteLink = r.WebsiteLink, FacebookLink = r.FacebookLink, FanpageLink = r.FanpageLink, GroupLink = r.GroupLink, ZaloLink = r.ZaloLink, AccountHTA = r.AccountHTA
                });
                added++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, skipped, total = rows.Count });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o Ä‘áº¡i lĂ½ (port 1:1 kiá»ƒu FrmBC*/Rpt â€” read-only + lá»c + tá»•ng há»£p) =====
        app.MapGet("/api/reports/dealers", async (AppDbContext db, ITenantContext t, string? province, string? status) =>
        {
            var q = db.Dealers.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(province)) q = q.Where(d => d.ProvinceCode == province);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(d => d.Status == status);
            var rows = await q.OrderBy(d => d.ProvinceCode).ThenBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName, d.ProvinceCode, d.Phone, d.Status }).ToListAsync();
            var byProvince = rows.GroupBy(r => r.ProvinceCode ?? "(chÆ°a cĂ³)")
                .Select(g => new { province = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            return Results.Ok(new
            {
                total = rows.Count,
                active = rows.Count(r => r.Status == "1"),
                inactive = rows.Count(r => r.Status != "1"),
                byProvince,
                rows
            });
        }).RequireAuthorization();


        // ===== PDI - Kiá»ƒm tra trÆ°á»›c giao xe (port 1:1 FrmMngDlr_PDIRequest) =====
        // #5780: PdiRequest la QUY TRINH KIEM TRA RIENG cua Mini (tu sinh ma PDI+timestamp, trang thai
        // Requested->Inspecting->Passed/Failed), KHONG phai ban port cua luong nguon Dlr_PDIRequest+
        // Dlr_PDIRequestDtl (proxy WS cheo sang DMS Sales, BizCarSv.DMSSales.cs:19/178) â€” nguon do da ghi
        // no cau truc o #743 ("Mini khong co ket noi DMS Sales thuc => ghi NO, khong bia"), KHONG DOI.
        // Bo loc duoi day CHI them vao QUY TRINH RIENG cua Mini (dealerCode/dateCreated da co san tren
        // entity, code la bien the cua dlrPDIReqNo) â€” khong lien quan nhanh DMS Sales proxy noi tren.
        // `dlrContractNo` (man nguon) KHONG co cot tuong duong trong PdiRequest â€” CHUA them (can quyet dinh
        // co nen mo rong entity hay khong), ghi no rieng ben duoi. Toggle Main/WH khong ap dung (Mini
        // khong mo hinh hoa 2 CSDL).
        app.MapGet("/api/pdi", async (AppDbContext db, ITenantContext t, string? status, string? vin,
            string? code, string? dealerCode, DateTime? dateCreatedFrom, DateTime? dateCreatedTo, string? dlrContractNo) =>
        {
            var q = db.PdiRequests.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.Status == status);
            if (!string.IsNullOrWhiteSpace(vin)) { var v = vin.Trim().ToUpperInvariant(); q = q.Where(p => p.Vin == v); }
            if (!string.IsNullOrWhiteSpace(code)) q = q.Where(p => p.Code.StartsWith(code!.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(p => p.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(dlrContractNo)) { var c = dlrContractNo.Trim().ToUpperInvariant(); q = q.Where(p => p.DlrContractNo == c); }
            if (dateCreatedFrom is not null) q = q.Where(p => p.CreatedAt >= dateCreatedFrom.Value.Date);
            if (dateCreatedTo is not null) q = q.Where(p => p.CreatedAt < dateCreatedTo.Value.Date.AddDays(1));
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            { p.Code, p.Vin, p.DealerCode, p.Status, p.Inspector, p.Result, p.CreatedAt, p.InspectedAt, p.DlrContractNo }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items
            });
        }).RequireAuthorization();


        app.MapPost("/api/pdi", async (PdiDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Vin)) return Results.BadRequest(new { error = "Cáº§n Vin." });
            var code = "PDI" + DateTime.Now.ToString("yyMMddHHmmss");
            var p = new PdiRequest
            {
                OrgId = t.OrgId,
                Code = code,
                Vin = dto.Vin.Trim().ToUpperInvariant(),
                DealerCode = dto.DealerCode ?? "",
                DlrContractNo = string.IsNullOrWhiteSpace(dto.DlrContractNo) ? null : dto.DlrContractNo.Trim().ToUpperInvariant(),
                Status = "Requested"
            };
            db.PdiRequests.Add(p); await db.SaveChangesAsync();
            return Results.Ok(new { p.Code, p.Vin, status = p.Status, p.DlrContractNo });
        }).RequireAuthorization();


        app.MapPost("/api/pdi/{code}/{action}", async (string code, string action, PdiResultDto? dto, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("start" or "pass" or "fail")) return Results.BadRequest(new { error = "action = start|pass|fail" });
            code = code.Trim().ToUpperInvariant();
            var p = await db.PdiRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == code);
            if (p is null) return Results.NotFound(new { code });
            if (action == "start") { if (p.Status != "Requested") return Results.BadRequest(new { error = "Sai tráº¡ng thĂ¡i." }); p.Status = "Inspecting"; p.Inspector = dto?.Inspector; }
            else { if (p.Status != "Inspecting") return Results.BadRequest(new { error = "ChÆ°a báº¯t Ä‘áº§u kiá»ƒm tra." }); p.Status = action == "pass" ? "Passed" : "Failed"; p.Result = dto?.Result; p.InspectedAt = DateTime.Now; }
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Code, p.Vin, status = p.Status, p.Inspector, p.Result });
        }).RequireAuthorization();


        // ===== Thu há»“i xe (port 1:1 FrmMngCarRetrieve / FrmNewCarRetrieve) =====
        // Audit #17: thĂªm StorageCode/ExpectedStartDate/ExpectedEndDate/FlagEarlyCancel/RetrieveRemark.
        // đŸ”´ #117 parity vá»›i biz nguá»“n `StorageCarRetrieveCreate/Approve/DetailUpdate/DetailDel_New20181119`
        //    (Biz.HTC.WH.cs 69175 / 69828 / 70205 / 70418), báº£ng nguá»“n lĂ  Cáº¶P Sto_CarRetrieve + â€¦Detail.
        //    GAP Ä‘Ă£ vĂ¡: (a) mĂ£ tráº¡ng thĂ¡i "Pending/Approved/Rejected" â†’ **"P"/"A"/"R"** theo `TConst.Stage`;
        //    (b) thĂªm `RetrieveOrderNo` (sá»‘ lá»‡nh, nhiá»u xe chung má»™t lá»‡nh á»Ÿ nguá»“n), `RetrieveDtlStatus`,
        //    `DeliveryOrderNo`, `CreatedBy`, `ApprovedBy`; (c) thĂªm guard xe cá»§a nguá»“n (`myCar_CheckCar`)
        //    vĂ  guard `SPL_SPSupportRetail`; (d) thĂªm endpoint sá»­a/xoĂ¡ dĂ²ng.
        // â ï¸ Nguá»“n ghi song song `_dbMain` + `_dbWH` â€” MiniHTC má»™t DB, ná»£ `_dbWH` chung fleet.
        app.MapGet("/api/retrieves", async (AppDbContext db, ITenantContext t, string? status, string? orderNo) =>
        {
            var q = db.CarRetrieves.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.RetrieveStatus == status);
            if (!string.IsNullOrWhiteSpace(orderNo)) q = q.Where(r => r.RetrieveOrderNo == orderNo);
            var rows = await q.OrderByDescending(r => r.Id).Take(500).AsNoTracking().ToListAsync();
            // #313 LastDeliveryOrderNo / LastStorageCode / LastDeliveryOutDate KHĂ”NG pháº£i cá»™t DB: nguá»“n
            // (SalesService.SearchCarRetrieve:9354 â† BaseService.SearchCarAndJoinInfo â† CarCarGetList) ghĂ©p tá»« Lá»†NH GIAO
            // hiá»‡n táº¡i cá»§a xe (Delivery_Order_No, CDOD.StorageCode, CDOD.DeliveryOutDate). Mini: dĂ²ng DO má»›i nháº¥t theo VIN.
            var vins = rows.Select(r => r.Vin).Distinct().ToList();
            var lastDo = (await (from c in db.DeliveryOrderCars
                                 join d in db.DeliveryOrders on c.DoId equals d.Id
                                 where c.OrgId == t.OrgId && vins.Contains(c.Vin)
                                 select new { c.Id, c.Vin, d.DoNo, c.StorageCode, c.DeliveryOutDate }).ToListAsync())
                .GroupBy(x => x.Vin).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Id).First());
            var items = rows.Select(r =>
            {
                lastDo.TryGetValue(r.Vin, out var ld);
                return new
                { r.Code, r.RetrieveOrderNo, r.Vin, r.DealerCode, r.StorageCode, r.ExpectedStartDate, r.ExpectedEndDate,
                  r.FlagEarlyCancel, r.RetrieveRemark, r.DeliveryOrderNo, r.RetrieveStatus, r.RetrieveDtlStatus,
                  r.CreatedDate, r.CreatedBy, r.ApprovedDate, r.ApprovedBy,
                  r.RetrieveOutDate, r.RetrieveEndDate, r.LogLUDateTime, r.LogLUBy,
                  r.CarId, r.RetrieveStartDate, r.Remark,   // #Round 125 Â§12
                  LastDeliveryOrderNo = ld?.DoNo, LastStorageCode = ld?.StorageCode, LastDeliveryOutDate = ld?.DeliveryOutDate };
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/retrieves", async (RetrieveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Vin)) return Results.BadRequest(new { error = "CommonAppData_VINIsEmpty" });
            if (string.IsNullOrWhiteSpace(dto.StorageCode)) return Results.BadRequest(new { error = "StorageCarRetrieveCreate_InvalidStorageType" });
            if (dto.ExpectedStartDate is null || dto.ExpectedEndDate is null) return Results.BadRequest(new { error = "StorageCarRetrieveCreate_InvalidDetailExpectedEndDate" });
            var vin = dto.Vin.Trim().ToUpperInvariant();
            // đŸ”´ #Round 110 ÄĂƒ TRáº¢ Ná»¢ 1:1 guard `myCar_CheckCar` cá»§a nguá»“n (Biz.HTC.WH.cs:69303-69315) trĂªn CarVinMaster:
            //    tá»“n táº¡i + Active Â· `DeliveryStatus = "F"` (ÄĂƒ GIAO tá»›i Ä‘áº¡i lĂ½) Â· `FlagAllowChangeVIN = "0"` Â·
            //    `VINFreeStatus = "0"` (Ä‘Ă£ map VIN).
            var car = await db.CarVinMasters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
            if (car is null || car.FlagActive != "1")
                return Results.BadRequest(new { error = "StorageCarRetrieveCreate_TableDetailBeBlank", vin });
            if (car.DeliveryStatus != "F")
                return Results.BadRequest(new { error = "StorageCarRetrieveCreate_CarBelongToAnotherDealer", vin });
            if (car.FlagAllowChangeVIN != "0" || car.VINFreeStatus != "0")
                return Results.BadRequest(new { error = "StorageCarRetrieveCreate_InvalidDetailRetrieveEndDate", vin });

            // đŸ”´ Guard nguá»“n (69448-69466) ÄĂƒ port Ä‘Æ°á»£c vĂ¬ cĂ³ sáºµn entity: xe Ä‘ang cĂ³ há»— trá»£ bĂ¡n láº»
            //    (`SPL_SPSupportRetail`) thĂ¬ KHĂ”NG Ä‘Æ°á»£c thu há»“i.
            if (await db.SPSupportRetails.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin))
                return Results.BadRequest(new { error = "StorageCarRetrieveCreate_ExistCar_DocReqDtl", vin });

            var code = "TH" + DateTime.Now.ToString("yyMMddHHmmss");
            var r = new CarRetrieve
            {
                OrgId = t.OrgId, Code = code,
                // Sá»‘ Lá»†NH cá»§a nguá»“n: nhiá»u xe cĂ³ thá»ƒ dĂ¹ng chung má»™t lá»‡nh; khĂ´ng truyá»n thĂ¬ dĂ¹ng chĂ­nh mĂ£ phiáº¿u.
                RetrieveOrderNo = string.IsNullOrWhiteSpace(dto.RetrieveOrderNo) ? code : dto.RetrieveOrderNo!.Trim(),
                Vin = vin,
                DealerCode = dto.DealerCode ?? "", StorageCode = dto.StorageCode.Trim().ToUpperInvariant(),
                ExpectedStartDate = dto.ExpectedStartDate, ExpectedEndDate = dto.ExpectedEndDate,
                FlagEarlyCancel = dto.FlagEarlyCancel, RetrieveRemark = dto.RetrieveRemark,
                DeliveryOrderNo = "", // nguá»“n luĂ´n ghi rá»—ng khi táº¡o
                RetrieveStatus = "P", RetrieveDtlStatus = "P",
                CreatedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system",
                CarId = dto.CarId, RetrieveStartDate = dto.RetrieveStartDate, Remark = dto.Remark,   // #Round 125 Â§12
            };
            db.CarRetrieves.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.Code, r.RetrieveOrderNo, r.Vin, r.StorageCode, r.RetrieveStatus,
                r.CarId, r.RetrieveStartDate, r.Remark,   // #Round 125 Â§12
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 guard myCar_CheckCar (Biz.HTC.WH.cs:69303-69315) trĂªn CarVinMaster: FlagActive='1', DeliveryStatus='F', FlagAllowChangeVIN='0', VINFreeStatus='0'."
            });
        }).RequireAuthorization();


        app.MapPost("/api/retrieves/{code}/{action}", async (string code, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "StorageCarRetrieveApprove_InvalidFlagUnapprove" });
            code = code.Trim().ToUpperInvariant();
            var r = await db.CarRetrieves.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == code);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_StorageStorageRetrieveNotFound", code });
            // đŸ”´ MĂ£ tráº¡ng thĂ¡i theo `TConst.Stage` cá»§a nguá»“n: "P" â†’ "A" / "R" (sá»­a á»Ÿ #117).
            if (r.RetrieveStatus != "P") return Results.BadRequest(new { error = "StorageCarRetrieveApprove_InvalidFlagUnapprove", status = r.RetrieveStatus });
            r.RetrieveStatus = action == "approve" ? "A" : "R";
            r.RetrieveDtlStatus = r.RetrieveStatus; // báº£n pháº³ng: Ä‘áº§u vĂ  dĂ²ng lĂ  má»™t, Ä‘á»“ng bá»™ luĂ´n
            r.ApprovedDate = DateTime.Now;
            r.ApprovedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { r.Code, r.Vin, r.RetrieveStatus });
        }).RequireAuthorization();


        // Sá»­a dĂ²ng thu há»“i â€” nguá»“n `StorageCarRetrieveDetailUpdate` (Biz.HTC.WH.cs:70205) ghi
        // StorageCode / ExpectedStartDate / ExpectedEndDate / Remark, vĂ  `DeliveryOrderNo` (chá»‰ á»Ÿ Ä‘Ă¢y má»›i cĂ³ giĂ¡ trá»‹).
        app.MapPost("/api/retrieves/{code}/detail", async (string code, RetrieveDetailDto dto, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var r = await db.CarRetrieves.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == code);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_StorageStorageRetrieveNotFound", code });
            if (r.RetrieveStatus != "P") return Results.BadRequest(new { error = "StorageCarRetrieveDetailUpdate", status = r.RetrieveStatus });
            if (!string.IsNullOrWhiteSpace(dto.StorageCode)) r.StorageCode = dto.StorageCode!.Trim().ToUpperInvariant();
            if (dto.ExpectedStartDate is not null) r.ExpectedStartDate = dto.ExpectedStartDate;
            if (dto.ExpectedEndDate is not null) r.ExpectedEndDate = dto.ExpectedEndDate;
            r.DeliveryOrderNo = dto.DeliveryOrderNo;
            r.RetrieveRemark = dto.RetrieveRemark;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.Code, r.StorageCode, r.ExpectedStartDate, r.ExpectedEndDate, r.DeliveryOrderNo });
        }).RequireAuthorization();


        // XoĂ¡ dĂ²ng thu há»“i â€” nguá»“n `StorageCarRetrieveDetailDel` (Biz.HTC.WH.cs:70418).
        app.MapPost("/api/retrieves/{code}/detail-delete", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var r = await db.CarRetrieves.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == code);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_StorageStorageRetrieveNotFound", code });
            if (r.RetrieveStatus != "P") return Results.BadRequest(new { error = "StorageCarRetrieve_Del", status = r.RetrieveStatus });
            db.CarRetrieves.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // ===== Há»§y xe (port 1:1 FrmCarCancel / FrmMngCarCancel) =====
        // Audit #18: rename Reasonâ†’CarCancelRemark; thĂªm FlagEarlyCancel/FlagMapVIN; guard CancelTypeCode báº¯t buá»™c
        app.MapGet("/api/cancels", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.CarCancels.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            { c.Code, c.Vin, c.CancelTypeCode, c.CarCancelRemark, c.FlagEarlyCancel, c.FlagMapVIN, c.Status, c.CreatedAt, c.ApprovedAt,
              c.CreatedBy, c.LogLUDateTime, c.LogLUBy,   // Â§12
              // #201 Â§12: tráº¡ng thĂ¡i THáº¬T cá»§a xe náº±m á»Ÿ `Car_Car.FlagActive`, khĂ´ng pháº£i cá»™t Status cá»§a nháº­t kĂ½.
              flagActive = db.CarVinMasters.Where(m => m.OrgId == t.OrgId && m.VIN == c.Vin).Select(m => m.FlagActive).FirstOrDefault(),
              carCancelDate = db.CarVinMasters.Where(m => m.OrgId == t.OrgId && m.VIN == c.Vin).Select(m => m.CarCancelDate).FirstOrDefault(),
              // check_cot_1to1.py bĂ¡o FrmMngCarCancel/RejectCar thiáº¿u `CarCancelTypeView` â€” Ä‘Ă¢y lĂ  tĂªn hiá»ƒn thá»‹
              // cá»§a `CancelTypeCode`, láº¥y qua combo category generic "CarCancelType" (MasterCatalog, dĂ²ng ~164)
              // Ä‘Ă£ cĂ³ sáºµn, khĂ´ng pháº£i cá»™t lÆ°u riĂªng â€” join MasterItem theo Category+Code Ä‘á»ƒ tráº£ displayName.
              carCancelTypeView = db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "CarCancelType" && m.Code == c.CancelTypeCode).Select(m => m.Name).FirstOrDefault()
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== đŸ”´ #201 HUá»¶ XE â€” `CarCarCancel_New20181119` (DataWH/Biz.HTC.WH.cs:59995) =====
        // BÆ¯á»C 3B: md5 **vĂ¹ng hĂ m** 59995-60400 = `38788ac1` KHá»P 2 mĂ¡y (file nĂ y cĂ³ lá»‡ch á»Ÿ chá»— khĂ¡c â€” xem #196/#197).
        // TWIN: **cáº£ hai bit** WSHTC 32 vĂ  64 cĂ¹ng gá»i `_New20181119` â‡’ khĂ´ng lá»‡ch. Cáº·p lá»‡nh cá»§a nguá»“n Ä‘Ăºng HAI cĂ¡i:
        //   `CarCarCancel_New20181119` (huá»·) vĂ  `CarCarReActive_New20181119` (60200, kĂ­ch hoáº¡t láº¡i) â€” KHĂ”NG cĂ³
        //   lá»‡nh duyá»‡t/tá»« chá»‘i nĂ o â‡’ `/api/cancels/{code}/{action}` cÅ© lĂ  Bá»A (Ä‘Ă£ gá»¡, xem ghi chĂº bĂªn dÆ°á»›i).
        //
        // đŸ”´ Nguá»“n KHĂ”NG cĂ³ báº£ng huá»· riĂªng: ghi tháº³ng **5 cá»™t cá»§a `Car_Car`** â€”
        //   huá»·: `FlagActive="0"`, `CarCancelType`, `CarCancelRemark`, `CarCancelDate=hĂ´m nay`, `CarCancelBy`;
        //   kĂ­ch hoáº¡t láº¡i: `FlagActive="1"`, `CarCancelType="NONE"`, `CarCancelRemark`, hai cá»™t má»‘c vá» **NULL**.
        //   Báº£ng `CarCancels` cá»§a port cÅ© giá»¯ láº¡i lĂ m NHáº¬T KĂ, nhÆ°ng nay pháº£i ghi kĂ¨m 5 cá»™t tháº­t.
        //
        // Bá»N GUARD cá»§a nguá»“n (60064-60140), port Ä‘á»§:
        //  1. `CarCancelType` rá»—ng â‡’ `CarCarCancel_InvalidCarCancelType`;
        //  2. xe pháº£i tá»“n táº¡i vĂ  Ä‘ang `FlagActive = Active`;
        //  3. đŸ”´ **tá»•ng thanh toĂ¡n pháº£i báº±ng 0** â€” cĂ²n dĂ²ng `Pmt_PaymentDetail` â‡’ `CarCarCancel_PaymentMustBeZero`;
        //  4. đŸ”´ **khĂ´ng Ä‘Æ°á»£c cĂ³ lá»‡nh giao xe** â€” cĂ²n dĂ²ng `Car_DeliveryOrderDetail` â‡’ `CarCarCancel_CarDeliveryOrderExisting`.
        app.MapPost("/api/cancels", async (CancelDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Vin))
                return Results.BadRequest(new { error = "Cáº§n Vin.", code = "CommonAppData_VINIsEmpty" });
            if (string.IsNullOrWhiteSpace(dto.CancelTypeCode) || dto.CancelTypeCode.Trim().ToUpperInvariant() == "NONE")
                return Results.BadRequest(new { error = "Cáº§n loáº¡i há»§y (CancelTypeCode) há»£p lá»‡.", code = "CarCarCancel_InvalidCarCancelType" });

            var vinC = dto.Vin.Trim().ToUpperInvariant();
            var cvmC = await db.CarVinMasters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vinC);
            // guard 2 â€” xe pháº£i tá»“n táº¡i vĂ  Ä‘ang hoáº¡t Ä‘á»™ng (nguá»“n: strFlagActiveListToCheck = Flag.Active).
            if (cvmC is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y xe {vinC}.", code = "CommonAppData_CarCarNotFound", vin = vinC });
            if ((cvmC.FlagActive ?? "1") != "1")
                return Results.BadRequest(new { error = $"Xe {vinC} Ä‘ang khĂ´ng hoáº¡t Ä‘á»™ng â€” khĂ´ng huá»· láº¡i Ä‘Æ°á»£c.", code = "CommonAppData_CarCarStatusNotMatched" });
            // guard 3 â€” cĂ²n phĂ¡t sinh thanh toĂ¡n thĂ¬ KHĂ”NG huá»·.
            // #350 port 1:1 `CarCarCancel_New20181119` (Biz.HTC.WH.cs:58290-58309) + `mySql_GetClauseSelect_ForGetCarPaymentTotal`:
            //   Î£ Pmt_PaymentDetail.Amount theo **CarId**, chá»‰ phiáº¿u PaymentStatus âˆˆ {A,F}; khĂ¡c 0 â‡’ `CarCarCancel_PaymentMustBeZero`.
            //   Báº£n cÅ© Ä‘á»c báº£ng SONG SINH `PmtLines` (RefNo = VIN) â‡’ bá» sĂ³t má»i thanh toĂ¡n tháº­t á»Ÿ PmtPaymentDetails.
            var carIdC = string.IsNullOrWhiteSpace(cvmC.CarId) ? vinC : cvmC.CarId!;
            var paidC = (await (from d in db.PmtPaymentDetails join p in db.PmtPayments on d.PaymentNo equals p.PaymentNo
                                where d.OrgId == t.OrgId && p.OrgId == t.OrgId && d.CarId == carIdC && (p.PaymentStatus == "A" || p.PaymentStatus == "F")
                                select d.Amount).ToListAsync()).Sum(a => a ?? 0m);
            if (paidC != 0m)
                return Results.BadRequest(new { error = $"Xe {vinC} Ä‘Ă£ phĂ¡t sinh thanh toĂ¡n â€” tá»•ng thanh toĂ¡n pháº£i báº±ng 0.", code = "CarCarCancel_PaymentMustBeZero", AmountTotal = paidC });
            // guard 4 â€” Ä‘Ă£ náº±m trong lá»‡nh giao xe thĂ¬ KHĂ”NG huá»·.
            if (await db.DeliveryOrderCars.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vinC))
                return Results.BadRequest(new { error = $"Xe {vinC} Ä‘ang náº±m trong lá»‡nh giao xe â€” khĂ´ng huá»· Ä‘Æ°á»£c.", code = "CarCarCancel_CarDeliveryOrderExisting" });
            var code = "HX" + DateTime.Now.ToString("yyMMddHHmmss");
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var c = new CarCancel
            {
                OrgId = t.OrgId, Code = code, Vin = dto.Vin.Trim().ToUpperInvariant(),
                CancelTypeCode = dto.CancelTypeCode.Trim(), CarCancelRemark = dto.CarCancelRemark,
                FlagEarlyCancel = dto.FlagEarlyCancel, FlagMapVIN = dto.FlagMapVIN,
                Status = "Requested",
                CreatedBy = who,
                LogLUDateTime = DateTime.Now,
                LogLUBy = who
            };
            db.CarCancels.Add(c);
            // #201: ghi 5 cá»™t THáº¬T cá»§a `Car_Car` â€” Ä‘Ă¢y má»›i lĂ  chá»— nguá»“n lÆ°u tráº¡ng thĂ¡i huá»·.
            cvmC.FlagActive = "0";
            cvmC.CarCancelType = dto.CancelTypeCode.Trim();
            cvmC.CarCancelRemark = dto.CarCancelRemark;
            cvmC.CarCancelDate = DateTime.Now;
            cvmC.CarCancelBy = who;
            cvmC.LogLUDateTime = DateTime.Now; cvmC.LogLUBy = cvmC.CarCancelBy;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Code, c.Vin, status = c.Status, flagActive = cvmC.FlagActive,
                                    cvmC.CarCancelType, cvmC.CarCancelDate, cvmC.CarCancelBy,
                                    c.CreatedBy, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        // ===== KĂCH HOáº T Láº I XE ÄĂƒ HUá»¶ â€” `CarCarReActive_New20181119` (DataWH/Biz.HTC.WH.cs:58408) =====
        // Lá»‡nh thá»© hai cá»§a cáº·p huá»·/kĂ­ch hoáº¡t láº¡i (xem chĂº thĂ­ch #201 ngay trĂªn). Guard: xe pháº£i tá»“n táº¡i vĂ  Ä‘ang `FlagActive = Inactive`
        // (`myCar_CheckCar(Exist=Active, FlagActiveListToCheck=Inactive)`); ghi 5 cá»™t `Car_Car`: FlagActive="1", CarCancelType="NONE",
        // CarCancelRemark = tham sá»‘, CarCancelDate = NULL, CarCancelBy = NULL (nguá»“n KHĂ”NG ghi LogLU* á»Ÿ lá»‡nh nĂ y).
        app.MapPost("/api/cancels/{vin}/reactivate", async (string vin, CancelReactiveDto? dto, AppDbContext db, ITenantContext t) =>
        {
            var v = (vin ?? "").Trim().ToUpperInvariant();
            var cvm = await db.CarVinMasters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == v);
            if (cvm is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y xe {v}.", code = "CommonAppData_CarCarNotFound", vin = v });
            if ((cvm.FlagActive ?? "1") != "0")
                return Results.BadRequest(new { error = $"Xe {v} Ä‘ang hoáº¡t Ä‘á»™ng â€” khĂ´ng cáº§n kĂ­ch hoáº¡t láº¡i.", code = "CommonAppData_CarCarStatusNotMatched", vin = v, flagActive = cvm.FlagActive });
            cvm.FlagActive = "1";
            cvm.CarCancelType = "NONE";
            cvm.CarCancelRemark = dto?.CarCancelRemark;
            cvm.CarCancelDate = null;
            cvm.CarCancelBy = null;
            await db.SaveChangesAsync();
            return Results.Ok(new { vin = v, flagActive = cvm.FlagActive, cvm.CarCancelType, cvm.CarCancelRemark, cvm.CarCancelDate, cvm.CarCancelBy });
        }).RequireAuthorization();


        // â ï¸ #201 ÄĂƒ Bá» `POST /api/cancels/{code}/{action}` (approve|reject) â€” **nguá»“n KHĂ”NG cĂ³ lá»‡nh duyá»‡t huá»· xe**.
        //    ÄĂ£ quĂ©t Cáº¢ HAI cá»•ng `TERP.WSHTC` (32-bit) vĂ  `TERP.WSHTC.64` (Ä‘Ăºng luáº­t `C0-ducentesimusnonagesimusquartus`):
        //    toĂ n há»‡ chá»‰ cĂ³ **hai** lá»‡nh cho viá»‡c nĂ y â€” `CarCarCancel_New20181119` vĂ  `CarCarReActive_New20181119`.
        //    Huá»· xe cĂ³ hiá»‡u lá»±c NGAY khi gá»i lá»‡nh (ghi `Car_Car.FlagActive="0"`), khĂ´ng qua bÆ°á»›c duyá»‡t nĂ o;
        //    "kĂ­ch hoáº¡t láº¡i" lĂ  lá»‡nh RIĂNG, khĂ´ng pháº£i tráº¡ng thĂ¡i cá»§a phiáº¿u huá»·.
        //    â‡’ Tá»« vá»±ng `Requested/Approved/Rejected` cá»§a port cÅ© cÅ©ng khĂ´ng cĂ³ á»Ÿ nguá»“n; cá»™t `CarCancel.Status`
        //    nay chá»‰ cĂ²n lĂ  nhĂ£n nháº­t kĂ½ ná»™i bá»™, tráº¡ng thĂ¡i tháº­t náº±m á»Ÿ `CarVinMaster.FlagActive`.

        // ===== Cáº¥u hĂ¬nh há»‡ thá»‘ng (port 1:1 FrmMngConfig*/Setup) =====
        app.MapGet("/api/configs", async (AppDbContext db, ITenantContext t, string? q) =>
        {
            var query = db.Configs.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(c => c.ConfigKey.Contains(q));
            var items = await query.OrderBy(c => c.ConfigKey).Select(c => new { c.ConfigKey, c.ConfigValue, c.Description, c.UpdatedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/configs", async (ConfigDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ConfigKey)) return Results.BadRequest(new { error = "Cáº§n ConfigKey." });
            var key = dto.ConfigKey.Trim();
            var c = await db.Configs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ConfigKey == key);
            if (c is null) { c = new SysConfig { OrgId = t.OrgId, ConfigKey = key }; db.Configs.Add(c); }
            c.ConfigValue = dto.ConfigValue ?? ""; c.Description = dto.Description; c.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.ConfigKey, c.ConfigValue });
        }).RequireAuthorization();


        app.MapDelete("/api/configs/{key}", async (string key, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.Configs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ConfigKey == key);
            if (c is null) return Results.NotFound(new { key });
            db.Configs.Remove(c); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = key });
        }).RequireAuthorization();


        // ===== Káº¿ hoáº¡ch/chá»‰ tiĂªu KD (port 1:1 FrmMngBusinessPlan) =====
        app.MapGet("/api/plans", async (AppDbContext db, ITenantContext t, string? month, string? dealer) =>
        {
            var q = db.BusinessPlans.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(month)) q = q.Where(p => p.Month == month);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            var rows = await q.OrderBy(p => p.Month).ThenBy(p => p.DealerCode).Take(500).Select(p => new
            { p.DealerCode, p.ModelCode, p.Month, p.TargetQty, p.ActualQty, achieve = p.TargetQty == 0 ? 0 : Math.Round(p.ActualQty * 100.0 / p.TargetQty, 1), p.UpdatedAt }).ToListAsync();   // #1271 Â§12
            return Results.Ok(new { count = rows.Count, totalTarget = rows.Sum(r => r.TargetQty), totalActual = rows.Sum(r => r.ActualQty), rows });
        }).RequireAuthorization();


        app.MapPost("/api/plans", async (PlanDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.ModelCode) || string.IsNullOrWhiteSpace(dto.Month))
                return Results.BadRequest(new { error = "Cáº§n DealerCode, ModelCode, Month (YYYYMM)." });
            var dealer = dto.DealerCode.Trim().ToUpperInvariant(); var model = dto.ModelCode.Trim().ToUpperInvariant(); var month = dto.Month.Trim();
            var p = await db.BusinessPlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.ModelCode == model && x.Month == month);
            if (p is null) { p = new BusinessPlan { OrgId = t.OrgId, DealerCode = dealer, ModelCode = model, Month = month }; db.BusinessPlans.Add(p); }
            p.TargetQty = dto.TargetQty; if (dto.ActualQty.HasValue) p.ActualQty = dto.ActualQty.Value; p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.DealerCode, p.ModelCode, p.Month, p.TargetQty, p.ActualQty });
        }).RequireAuthorization();


        // audit 2026-09-03: vĂ²ng Ä‘á»i duyá»‡t káº¿ hoáº¡ch KD (FrmMngBusinessPlan) â€” Pendingâ†’Approved1â†’Approved2(â†’Cancelled náº¿u ACTUAL).
        app.MapGet("/api/planheaders", async (AppDbContext db, ITenantContext t, string? dealer, string? status, int? year) =>
        {
            var q = db.BusinessPlanHeaders.Where(h => h.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(h => h.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(h => h.Status == status);
            if (year.HasValue) q = q.Where(h => h.YearPlan == year.Value);
            var items = await q.OrderByDescending(h => h.Id).Take(500)
                .Select(h => new { h.BusinessPlanCode, h.DealerCode, h.YearPlan, h.Version, h.Status, h.HTCStaffInCharge, h.CreatedAt, h.Approve1At, h.Approve2At, h.CancelledAt,
                    h.Approve1By, h.Approve2By, h.TimesPlan, h.LogLUDateTime, h.LogLUBy,
                    h.CreatedDate, h.CreatedBy, h.AreaCodeDealer, h.AreaNameDealer, h.PlanType, h.FlagActive, h.MonthPlan }).ToListAsync();   // #1226 & Round 123 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/planheaders", async (PlanHeaderDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode))
                return Results.BadRequest(new { error = "Cáº§n DealerCode.", code = "CommonAppData_InvalidDealerCode" });
            if (dto.YearPlan <= 0)
                return Results.BadRequest(new { error = "Cáº§n YearPlan.", code = "BPL_BusinessPlan_Create_InvalidYearPlan" });
            var dealer = dto.DealerCode.Trim().ToUpperInvariant();
            var ver = dto.Version == "ACTUAL" ? "ACTUAL" : "INIT";
            if (await db.BusinessPlanHeaders.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.YearPlan == dto.YearPlan && x.Version == ver))
                return Results.BadRequest(new { error = $"Káº¿ hoáº¡ch nÄƒm {dto.YearPlan} cá»§a Ä‘áº¡i lĂ½ {dealer} phiĂªn báº£n {ver} Ä‘Ă£ tá»“n táº¡i.", code = "BPL_BusinessPlan_Create_ExistBusinessPlanDealer" });

            var code = $"BPL{dto.YearPlan}-{dealer}-{(await db.BusinessPlanHeaders.CountAsync(h => h.OrgId == t.OrgId) + 1):D4}";
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var h = new BusinessPlanHeader
            {
                OrgId = t.OrgId, BusinessPlanCode = code, DealerCode = dealer, YearPlan = dto.YearPlan,
                Version = ver,
                Status = "P",   // TConst.BusinessPlanStatus.Pending (BizHTC.zTemp.cs:48481)
                HTCStaffInCharge = dto.HTCStaffInCharge,
                CreatedDate = dto.CreatedDate ?? DateTime.Now,
                CreatedBy = dto.CreatedBy ?? who,
                AreaCodeDealer = dto.AreaCodeDealer,
                AreaNameDealer = dto.AreaNameDealer,
                PlanType = dto.PlanType,
                FlagActive = dto.FlagActive ?? "1",
                MonthPlan = dto.MonthPlan,
                LogLUDateTime = DateTime.Now,
                LogLUBy = who
            };
            db.BusinessPlanHeaders.Add(h); await db.SaveChangesAsync();
            return Results.Ok(new { h.BusinessPlanCode, h.Status, h.CreatedDate, h.CreatedBy, h.AreaCodeDealer, h.AreaNameDealer, h.PlanType, h.FlagActive, h.MonthPlan, h.LogLUDateTime, h.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/planheaders/{code}/approve1", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var h = await db.BusinessPlanHeaders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BusinessPlanCode == code);
            if (h is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y káº¿ hoáº¡ch {code}.", code = "CommonAppData_BusinessPlanNotFound" });
            if (h.Status != "P") return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i káº¿ hoáº¡ch kinh doanh khĂ´ng há»£p lá»‡!", code = "BPL_BusinessPlan_Save_InvalidBusinessPlanStatus" });
            h.Status = "A1"; h.Approve1At = DateTime.Now; h.Approve1By = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.BusinessPlanCode, h.Status });
        }).RequireAuthorization();


        app.MapPost("/api/planheaders/{code}/approve2", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var h = await db.BusinessPlanHeaders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BusinessPlanCode == code);
            if (h is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y káº¿ hoáº¡ch {code}.", code = "CommonAppData_BusinessPlanNotFound" });
            if (h.Status != "A1") return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i káº¿ hoáº¡ch kinh doanh khĂ´ng há»£p lá»‡!", code = "CommonAppData_BusinessPlanStatusNotMatched" });
            h.Status = "A2"; h.Approve2At = DateTime.Now; h.Approve2By = user.Identity?.Name ?? "system";
            // đŸ”´ Nguá»“n ghi tráº¡ng thĂ¡i DĂ’NG lĂ  "A" (KHĂ”NG pháº£i "A2" nhÆ° header) â€” BizHTC.zTemp.cs:50221.
            var dtls = await db.BusinessPlanDtls.Where(x => x.OrgId == t.OrgId && x.BusinessPlanCode == code).ToListAsync();
            foreach (var dl in dtls) dl.BusinessPlanDtlStatus = "A";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.BusinessPlanCode, h.Status });
        }).RequireAuthorization();


        // ===== #177 Bá» DUYá»†T Cáº¤P 2 káº¿ hoáº¡ch kinh doanh â€” `BPL_BusinessPlan_UnApprove2` =====
        // Nguá»“n: `TERP.BizHTC/DataWH/BizHTC.zTemp.cs:50378` (csproj 276). BÆ¯á»C 3B: md5 cáº£ file `dbb71f7d` KHá»P 2 mĂ¡y.
        //
        // đŸ”´ TWIN Lá»†CH BIT â€” hai bá» máº·t KHĂC Háº²N NHAU vá» sá»‘ cáº¥p duyá»‡t:
        //    Â· WS **32-bit**: `BPL_BusinessPlan_Approve` + `_UnApprove`          (duyá»‡t Má»˜T cáº¥p)
        //    Â· WS **64-bit**: `_Approve1` + `_Approve2` + `_UnApprove2`          (duyá»‡t HAI cáº¥p)
        //    Canonical = 64-bit (hai cáº¥p) â€” Ä‘Ăºng nhÆ° port Ä‘ang lĂ m.
        //
        // đŸ”´ Sá»¬A Má»˜T HIá»‚U SAI HĂ€NH Äá»˜NG (cĂ¹ng lá»›p #167 `PRD_..._Cancel` vĂ  #172 `_RejectGrtClaim`):
        //    Port cÅ© Ä‘áº·t endpoint nĂ y lĂ  `/cancel` vĂ  **chá»‰ ghi `CancelledAt`, giá»¯ nguyĂªn `Status = "A2"`**,
        //    kĂ¨m ghi chĂº "nguá»“n khĂ´ng cĂ³ mĂ£ huá»· nĂªn giá»¯ A2". Guard thĂ¬ trace ÄĂNG (`A2` + `ACTUAL`),
        //    nhÆ°ng **hĂ nh Ä‘á»™ng thĂ¬ sai**: nguá»“n khĂ´ng huá»· gĂ¬ cáº£ â€” nĂ³ **Bá» DUYá»†T**, Ä‘Æ°a káº¿ hoáº¡ch **vá» "P"**
        //    vĂ  **XOĂ Sáº CH** `Appr1DTime`/`Appr1By`/`Appr2DTime`/`Appr2By`/`TimesPlan` (nguá»“n gĂ¡n `DBNull.Value`).
        //    Há»‡ quáº£ cá»§a port cÅ©: káº¿ hoáº¡ch **káº¹t vÄ©nh viá»…n á»Ÿ "A2"**, khĂ´ng bao giá» sá»­a/duyá»‡t láº¡i Ä‘Æ°á»£c.
        //    â‡’ Äá»•i tĂªn endpoint theo NGHÄ¨A THáº¬T: `/unapprove2`.
        //
        // Guard nguá»“n (`BPL_BusinessPlan_CheckDB`): `BusinessPlanStatus = "A2"` **vĂ ** `Version = "ACTUAL"`
        //   â‡’ chá»‰ bá» duyá»‡t Ä‘Æ°á»£c báº£n káº¿ hoáº¡ch THá»°C Táº¾ Ä‘Ă£ duyá»‡t cáº¥p 2, khĂ´ng Ä‘á»¥ng báº£n "INIT".
        // RBAC: nguá»“n gá»i `myCommon_CheckHTCDirect` â€” ná»£ chung fleet.
        app.MapPost("/api/planheaders/{code}/unapprove2", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var h = await db.BusinessPlanHeaders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BusinessPlanCode == code);
            if (h is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y káº¿ hoáº¡ch {code}.", code = "CommonAppData_BusinessPlanNotFound" });
            if (h.Status != "A2")
                return Results.BadRequest(new { error = $"Káº¿ hoáº¡ch Ä‘ang á»Ÿ '{h.Status}' â€” chá»‰ bá» duyá»‡t Ä‘Æ°á»£c báº£n Ä‘Ă£ duyá»‡t cáº¥p 2 (A2).", code = "CommonAppData_BusinessPlanStatusNotMatched" });
            if (h.Version != "ACTUAL")
                return Results.BadRequest(new { error = $"PhiĂªn báº£n '{h.Version}' â€” chá»‰ bá» duyá»‡t Ä‘Æ°á»£c báº£n THá»°C Táº¾ (ACTUAL).", code = "BPL_BusinessPlan_UnApprove2_InvalidVersion" });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            // Nguá»“n ghi láº¡i Ä‘Ăºng bá»™ nĂ y: tráº¡ng thĂ¡i vá» "P", Version giá»¯ "ACTUAL", nÄƒm cá»™t má»‘c duyá»‡t vá» NULL.
            h.Status = "P";
            h.Version = "ACTUAL";
            h.Approve1At = null; h.Approve1By = null;
            h.Approve2At = null; h.Approve2By = null;
            h.TimesPlan = null;
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.BusinessPlanCode, h.Status, h.Version,
                h.Approve1At, h.Approve1By, h.Approve2At, h.Approve2By, h.TimesPlan, h.LogLUDateTime, h.LogLUBy });
        }).RequireAuthorization();



        app.MapGet("/api/planheaders/statuses", () => Results.Ok(new
        {
            statuses = new[] {
                new { code = "P", name = "Chá» duyá»‡t" },
                new { code = "A1", name = "ÄĂ£ duyá»‡t cáº¥p 1" },
                new { code = "A2", name = "ÄĂ£ duyá»‡t cáº¥p 2" },
                new { code = "A", name = "ÄĂ£ duyá»‡t (dĂ¹ng cho dĂ²ng chi tiáº¿t)" } },
            versions = new[] { "INIT", "ACTUAL" },
            note = "Nguá»“n KHĂ”NG cĂ³ mĂ£ huá»·. Thao tĂ¡c duy nháº¥t lĂ¹i tráº¡ng thĂ¡i lĂ  Bá» DUYá»†T Cáº¤P 2 (`/unapprove2`): A2 â†’ P vĂ  xoĂ¡ sáº¡ch má»‘c duyá»‡t.",
        })).RequireAuthorization();


        // đŸ”´ DĂ’NG chi tiáº¿t káº¿ hoáº¡ch KD (BPL_BusinessPlanDtl) â€” 3 loáº¡i Ă— 12 thĂ¡ng theo tá»«ng Model.
        app.MapGet("/api/planheaders/{code}/lines", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.BusinessPlanHeaders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BusinessPlanCode == code);
            if (h is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y káº¿ hoáº¡ch {code}.", code = "CommonAppData_BusinessPlanNotFound" });
            var lines = await db.BusinessPlanDtls.Where(l => l.OrgId == t.OrgId && l.BusinessPlanCode == code)
                .OrderBy(l => l.ModelCode).Select(l => new
                {
                    l.Id, l.ModelCode, l.BusinessPlanDtlStatus, l.VersionDtl, l.Rtl_TotalQtyDeal, l.BO_TotalQtyBO,
                    l.Rtl_QtyM, l.Ord_QtyM, l.BO_QtyM,
                    l.Rtl_QtyM1, l.Rtl_QtyM2, l.Rtl_QtyM3, l.Rtl_QtyM4, l.Rtl_QtyM5, l.Rtl_QtyM6, l.Rtl_QtyM7, l.Rtl_QtyM8, l.Rtl_QtyM9, l.Rtl_QtyM10, l.Rtl_QtyM11, l.Rtl_QtyM12, l.Ord_QtyM1, l.Ord_QtyM2, l.Ord_QtyM3, l.Ord_QtyM4, l.Ord_QtyM5, l.Ord_QtyM6, l.Ord_QtyM7, l.Ord_QtyM8, l.Ord_QtyM9, l.Ord_QtyM10, l.Ord_QtyM11, l.Ord_QtyM12, l.BO_QtyM1, l.BO_QtyM2, l.BO_QtyM3, l.BO_QtyM4, l.BO_QtyM5, l.BO_QtyM6, l.BO_QtyM7, l.BO_QtyM8, l.BO_QtyM9, l.BO_QtyM10, l.BO_QtyM11, l.BO_QtyM12,
                }).ToListAsync();
            return Results.Ok(new { h.BusinessPlanCode, h.DealerCode, h.YearPlan, h.Version, h.Status, h.HTCStaffInCharge, h.CreatedAt, h.Approve1At, h.Approve2At, h.CancelledAt,
                h.Approve1By, h.Approve2By, h.TimesPlan, h.LogLUDateTime, h.LogLUBy,   // #1401 Â§12
                h.CreatedDate, h.CreatedBy, h.AreaCodeDealer, h.AreaNameDealer, h.PlanType, h.FlagActive, h.MonthPlan,   // Round 123 Â§12
                count = lines.Count, lines });
        }).RequireAuthorization();


        app.MapPost("/api/planheaders/{code}/lines", async (
            string code, BusinessPlanDtlDto dto, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.BusinessPlanHeaders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BusinessPlanCode == code);
            if (h is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y káº¿ hoáº¡ch {code}.", code = "CommonAppData_BusinessPlanNotFound" });
            // Nguá»“n chá»‰ cho sá»­a chi tiáº¿t khi káº¿ hoáº¡ch cĂ²n chá» duyá»‡t (BizHTC.zTemp.cs:48742).
            if (h.Status != "P")
                return Results.BadRequest(new { error = $"Chá»‰ sá»­a chi tiáº¿t khi káº¿ hoáº¡ch Ä‘ang chá» duyá»‡t (Ä‘ang: {h.Status}).", code = "BPL_BusinessPlan_Save_InvalidBusinessPlanStatus" });
            var model = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            if (model.Length == 0)
                return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ model.", code = "BPL_BusinessPlan_Create_ModelCodeInvalid" });

            var row = await db.BusinessPlanDtls.FirstOrDefaultAsync(l => l.OrgId == t.OrgId && l.BusinessPlanCode == code && l.ModelCode == model);
            if (row is null)
            {
                row = new BusinessPlanDtl { OrgId = t.OrgId, BusinessPlanCode = code, ModelCode = model };
                db.BusinessPlanDtls.Add(row);
            }
            row.YearPlan = h.YearPlan;
            row.VersionDtl = h.Version;              // dĂ²ng theo phiĂªn báº£n cá»§a header lĂºc láº­p
            row.BusinessPlanDtlStatus = "P";
            row.Rtl_TotalQtyDeal = dto.Rtl_TotalQtyDeal;
            row.BO_TotalQtyBO = dto.BO_TotalQtyBO;
            row.Rtl_QtyM = dto.Rtl_QtyM;
            row.Ord_QtyM = dto.Ord_QtyM;
            row.BO_QtyM = dto.BO_QtyM;
            row.Rtl_QtyM1 = dto.Rtl_QtyM1;
            row.Rtl_QtyM2 = dto.Rtl_QtyM2;
            row.Rtl_QtyM3 = dto.Rtl_QtyM3;
            row.Rtl_QtyM4 = dto.Rtl_QtyM4;
            row.Rtl_QtyM5 = dto.Rtl_QtyM5;
            row.Rtl_QtyM6 = dto.Rtl_QtyM6;
            row.Rtl_QtyM7 = dto.Rtl_QtyM7;
            row.Rtl_QtyM8 = dto.Rtl_QtyM8;
            row.Rtl_QtyM9 = dto.Rtl_QtyM9;
            row.Rtl_QtyM10 = dto.Rtl_QtyM10;
            row.Rtl_QtyM11 = dto.Rtl_QtyM11;
            row.Rtl_QtyM12 = dto.Rtl_QtyM12;
            row.Ord_QtyM1 = dto.Ord_QtyM1;
            row.Ord_QtyM2 = dto.Ord_QtyM2;
            row.Ord_QtyM3 = dto.Ord_QtyM3;
            row.Ord_QtyM4 = dto.Ord_QtyM4;
            row.Ord_QtyM5 = dto.Ord_QtyM5;
            row.Ord_QtyM6 = dto.Ord_QtyM6;
            row.Ord_QtyM7 = dto.Ord_QtyM7;
            row.Ord_QtyM8 = dto.Ord_QtyM8;
            row.Ord_QtyM9 = dto.Ord_QtyM9;
            row.Ord_QtyM10 = dto.Ord_QtyM10;
            row.Ord_QtyM11 = dto.Ord_QtyM11;
            row.Ord_QtyM12 = dto.Ord_QtyM12;
            row.BO_QtyM1 = dto.BO_QtyM1;
            row.BO_QtyM2 = dto.BO_QtyM2;
            row.BO_QtyM3 = dto.BO_QtyM3;
            row.BO_QtyM4 = dto.BO_QtyM4;
            row.BO_QtyM5 = dto.BO_QtyM5;
            row.BO_QtyM6 = dto.BO_QtyM6;
            row.BO_QtyM7 = dto.BO_QtyM7;
            row.BO_QtyM8 = dto.BO_QtyM8;
            row.BO_QtyM9 = dto.BO_QtyM9;
            row.BO_QtyM10 = dto.BO_QtyM10;
            row.BO_QtyM11 = dto.BO_QtyM11;
            row.BO_QtyM12 = dto.BO_QtyM12;
            await db.SaveChangesAsync();
            return Results.Ok(new { code, row.ModelCode, row.BusinessPlanDtlStatus, row.VersionDtl, row.Rtl_QtyM, row.Ord_QtyM, row.BO_QtyM });
        }).RequireAuthorization();


        // ===== LĂ¡i thá»­ xe (port 1:1 FrmMstCarDriverTest â€” TCMotor) =====
        app.MapGet("/api/testdrives", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.TestDrives.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { x.Code, x.CustomerName, x.Phone, x.ModelCode, x.DealerCode, x.ScheduledAt, x.Status, x.Note, x.CreatedAt }).ToListAsync();   // #1253 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/testdrives", async (TestDriveDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CustomerName) || string.IsNullOrWhiteSpace(dto.ModelCode))
                return Results.BadRequest(new { error = "Cáº§n CustomerName vĂ  ModelCode." });
            if (dto.ScheduledAt == default) return Results.BadRequest(new { error = "Cáº§n ScheduledAt." });
            var code = "TD" + DateTime.Now.ToString("yyMMddHHmmss");
            var x = new TestDrive { OrgId = t.OrgId, Code = code, CustomerName = dto.CustomerName.Trim(), Phone = dto.Phone ?? "", ModelCode = dto.ModelCode.Trim().ToUpperInvariant(), DealerCode = dto.DealerCode, ScheduledAt = dto.ScheduledAt, Status = "Booked", Note = dto.Note };   // #1253 Â§12
            db.TestDrives.Add(x); await db.SaveChangesAsync();
            return Results.Ok(new { x.Code, x.CustomerName, x.ModelCode, status = x.Status });
        }).RequireAuthorization();


        app.MapPost("/api/testdrives/{code}/{action}", async (string code, string action, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("done" or "cancel")) return Results.BadRequest(new { error = "action = done|cancel" });
            code = code.Trim().ToUpperInvariant();
            var x = await db.TestDrives.FirstOrDefaultAsync(y => y.OrgId == t.OrgId && y.Code == code);
            if (x is null) return Results.NotFound(new { code });
            if (x.Status != "Booked") return Results.BadRequest(new { error = "ÄĂ£ xá»­ lĂ½." });
            x.Status = action == "done" ? "Done" : "Cancelled";
            await db.SaveChangesAsync();
            return Results.Ok(new { x.Code, status = x.Status });
        }).RequireAuthorization();


        // ===== YĂªu cáº§u báº£o hĂ nh dá»‹ch vá»¥ TCMotor (port 1:1 Warranty Claim) ===== #4512
        // đŸ”´ ÄĂ£ audit: KHĂ”NG tĂ¬m tháº¥y mĂ n WinForm/biz nguá»“n cá»¥ thá»ƒ nĂ o khá»›p tĂªn/entity nĂ y á»Ÿ cáº£
        //    2010.HTC/50.Source láº«n 2021.1.TCMotor â€” comment nguá»“n mÆ¡ há»“, khĂ´ng trĂ­ch hĂ m/dĂ²ng.
        //    Káº¿t luáº­n: tĂ­nh nÄƒng tá»± phĂ¡t sinh cá»§a MiniHTC (khĂ´ng pháº£i port 1:1), ngoĂ i pháº¡m vi audit source.
        app.MapGet("/api/wclaims", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.WarrantyClaims.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            { c.ClaimNo, c.Vin, c.DealerCode, c.ErrorCode, c.PartsCost, c.LaborCost, total = c.PartsCost + c.LaborCost, c.Status }).ToListAsync();
            return Results.Ok(new { count = items.Count, approvedValue = items.Where(i => i.Status is "Approved" or "Paid").Sum(i => i.total), items });
        }).RequireAuthorization();


        app.MapPost("/api/wclaims", async (WClaimDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Vin)) return Results.BadRequest(new { error = "Cáº§n Vin." });
            var no = "WC" + DateTime.Now.ToString("yyMMddHHmmss");
            var c = new WarrantyClaimTC { OrgId = t.OrgId, ClaimNo = no, Vin = dto.Vin.Trim().ToUpperInvariant(), DealerCode = dto.DealerCode ?? "", ErrorCode = dto.ErrorCode, PartsCost = dto.PartsCost, LaborCost = dto.LaborCost, Status = "Submitted" };
            db.WarrantyClaims.Add(c); await db.SaveChangesAsync();
            return Results.Ok(new { c.ClaimNo, c.Vin, total = c.PartsCost + c.LaborCost, status = c.Status });
        }).RequireAuthorization();


        app.MapPost("/api/wclaims/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("approve" or "reject" or "pay")) return Results.BadRequest(new { error = "action = approve|reject|pay" });
            no = no.Trim().ToUpperInvariant();
            var c = await db.WarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ClaimNo == no);
            if (c is null) return Results.NotFound(new { no });
            if (action == "approve") { if (c.Status != "Submitted") return Results.BadRequest(new { error = "Sai tráº¡ng thĂ¡i." }); c.Status = "Approved"; c.DecidedAt = DateTime.Now; }
            else if (action == "reject") { if (c.Status != "Submitted") return Results.BadRequest(new { error = "Sai tráº¡ng thĂ¡i." }); c.Status = "Rejected"; c.DecidedAt = DateTime.Now; }
            else { if (c.Status != "Approved") return Results.BadRequest(new { error = "ChÆ°a duyá»‡t." }); c.Status = "Paid"; }
            await db.SaveChangesAsync();
            return Results.Ok(new { c.ClaimNo, status = c.Status });
        }).RequireAuthorization();


        // Tra áº¢NH CHá»¤P biĂªn báº£n giao xe Ä‘Ă£ xoĂ¡ (`Sto_DlvMinutes_HisDel`).
        app.MapGet("/api/dlvminutes/deleted-history", async (AppDbContext db, ITenantContext t, string? no) =>
        {
            var qy = db.DlvMinutesHisDels.Where(h => h.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(no)) qy = qy.Where(h => h.DlvMinutesNo == no.Trim().ToUpperInvariant());
            var items = await qy.OrderByDescending(h => h.Id).Take(500).Select(h => new
            {
                h.DlvMinutesNo, h.DealerCode, h.TransporterCode, h.FDlvMnStatus, h.TDlvMnStatus, h.ConfirmStatus,
                h.DlvStartDate, h.DlvEndDate, h.FProvinceCode, h.FDistrictCode, h.TProvinceCode, h.TDistrictCode,
                h.Remark, h.CarCount, h.DelDTime, h.DelBy
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Tra Lá»CH Sá»¬ sá»­a HÄ bĂ¡n láº» theo tá»«ng trÆ°á»ng (3 báº£ng `Dlr_Contract_Update*_His` cá»§a nguá»“n).
        app.MapGet("/api/dlrcontracts/{no}/change-history", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var bank = await db.DlrContractUpdBankCodeHiss.Where(h => h.OrgId == t.OrgId && h.DlrContractNo == no)
                .OrderByDescending(h => h.Id).Select(h => new { h.BankCodeOld, h.BankCodeNew, h.UpdDTime, h.UpdBy }).ToListAsync();
            var salesType = await db.DlrContractUpdSalesTypeHiss.Where(h => h.OrgId == t.OrgId && h.DlrContractNo == no)
                .OrderByDescending(h => h.Id).Select(h => new { h.SalesTypeOld, h.SalesTypeNew, h.UpdDTime, h.UpdBy }).ToListAsync();
            var smCode = await db.DlrContractUpdSMCodeHiss.Where(h => h.OrgId == t.OrgId && h.DlrContractNo == no)
                .OrderByDescending(h => h.Id).Select(h => new { h.SMCodeOld, h.SMCodeNew, h.UpdDTime, h.UpdBy }).ToListAsync();
            return Results.Ok(new { no, bankCode = bank, salesType, salesManCode = smCode });
        }).RequireAuthorization();


        // ===== Sá»­a NGĂ‚N HĂ€NG tĂ i trá»£ cá»§a giao dá»‹ch bĂ¡n láº» (Support_DLS_Deal_UpdateBankCode â€”
        // 2010.HTC Biz.HTC.WH.hkt.cs:7848). TWIN: chá»‰ `TERP.WSHTC.64` (99643). =====
        // đŸ”´ Guard Ä‘áº·c thĂ¹: `DealerCodeBuyer` **pháº£i Rá»–NG** â€” giao dá»‹ch bĂ¡n cho Äáº I LĂ khĂ¡c thĂ¬ KHĂ”NG sá»­a Ä‘Æ°á»£c
        //    ngĂ¢n hĂ ng (nguá»“n nĂ©m `..._DealerCodeBuyerInvalid`). Chá»‰ Ă¡p dá»¥ng cho giao dá»‹ch bĂ¡n khĂ¡ch láº».
        // âœ… Guard `Mst_Bank` ÄĂƒ PORT: Kiá»ƒm tra tá»“n táº¡i vĂ  FlagActive = 1.
        app.MapGet("/api/deals/bankcode-history", async (AppDbContext db, ITenantContext t, string? dealNo) =>
        {
            var qy = db.DealUpdBankCodeHiss.Where(h => h.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) qy = qy.Where(h => h.DealNo == dealNo);
            var items = await qy.OrderByDescending(h => h.Id).Take(500)
                .Select(h => new { h.DealNo, h.BankCodeOld, h.BankCodeNew, h.UpdDTime, h.UpdBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/deals/update-bankcode", async (DealUpdBankCodeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealNo) && !string.IsNullOrWhiteSpace(r.BankCodeNew)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ dĂ²ng nĂ o Ä‘á»ƒ sá»­a ngĂ¢n hĂ ng." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            int updated = 0, skipped = 0;
            foreach (var r in rows)
            {
                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == r.DealNo);
                if (d is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y giao dá»‹ch {r.DealNo}." });
                // đŸ”´ Guard nguá»“n: bĂ¡n cho Ä‘áº¡i lĂ½ khĂ¡c â‡’ khĂ´ng Ä‘Æ°á»£c sá»­a ngĂ¢n hĂ ng.
                if (!string.IsNullOrWhiteSpace(d.DealerCodeBuyer))
                    return Results.BadRequest(new { error = $"Giao dá»‹ch {r.DealNo} bĂ¡n cho Ä‘áº¡i lĂ½ {d.DealerCodeBuyer} â€” khĂ´ng sá»­a Ä‘Æ°á»£c ngĂ¢n hĂ ng tĂ i trá»£." });

                var newVal = r.BankCodeNew!.Trim().ToUpperInvariant();
                // âœ… Guard Mst_Bank ÄĂƒ PORT: nguá»“n Support_DLS_Deal_UpdateBankCode (Biz.HTC.WH.hkt.cs:7997) gá»i Mst_Bank_CheckDB kiá»ƒm tra BankCodeNew tá»“n táº¡i vĂ  FlagActive = '1'.
                var bankExists = await db.MstBanks.AnyAsync(b => b.OrgId == t.OrgId && b.BankCode == newVal && b.FlagActive == "1");
                if (!bankExists)
                    return Results.BadRequest(new { error = $"NgĂ¢n hĂ ng tĂ i trá»£ '{newVal}' khĂ´ng tá»“n táº¡i hoáº·c Ä‘Ă£ ngá»«ng hoáº¡t Ä‘á»™ng." });

                var oldVal = d.BankCode;
                if (string.Equals(oldVal ?? "", newVal, StringComparison.OrdinalIgnoreCase)) { skipped++; continue; }

                db.DealUpdBankCodeHiss.Add(new DealUpdBankCodeHis
                {
                    OrgId = t.OrgId, DealNo = r.DealNo!, BankCodeOld = oldVal, BankCodeNew = newVal,
                    UpdDTime = now, UpdBy = who,
                });
                d.BankCode = newVal;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { rows = rows.Count, updated, skipped });
        }).RequireAuthorization();


        // ===== Sá»­a Sá»/NGĂ€Y HOĂ ÄÆ N KHĂCH cá»§a dĂ²ng bĂ¡n láº» (Dls_DealDetailCusInvoice_Update â€”
        // 2010.HTC Biz.HTC.WH.hkt.cs:7116). TWIN: chá»‰ `TERP.WSHTC.64` (27587). =====
        // đŸ”´ Ba nhĂ¡nh update theo trÆ°á»ng **thá»±c sá»± Ä‘á»•i**; giĂ¡ trá»‹ má»›i trá»‘ng â‡’ giá»¯ nguyĂªn giĂ¡ trá»‹ hiá»‡n táº¡i;
        //    **cáº£ hai trá»‘ng â‡’ bá» qua dĂ²ng** (nguá»“n khĂ´ng ghi gĂ¬ cho dĂ²ng Ä‘Ă³).
        app.MapGet("/api/dealdetail/cusinvoice-history", async (AppDbContext db, ITenantContext t, string? dealNo, string? carId) =>
        {
            var qy = db.DealDetailCusInvoiceHisUpds.Where(h => h.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) qy = qy.Where(h => h.DealNo == dealNo);
            if (!string.IsNullOrWhiteSpace(carId)) qy = qy.Where(h => h.CarId == carId.Trim().ToUpperInvariant());
            var items = await qy.OrderByDescending(h => h.Id).Take(500).Select(h => new
            {
                h.DealNo, h.CarId, h.CusInvoiceNoOld, h.CusInvoiceNoNew,
                h.CusInvoiceDateOld, h.CusInvoiceDateNew, h.UpdDTime, h.UpdBy
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealdetail/update-cusinvoice", async (DealDetailCusInvoiceDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealNo) && !string.IsNullOrWhiteSpace(r.CarId)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n dĂ²ng nĂ o." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            int changedNo = 0, changedDate = 0, skipped = 0;
            foreach (var r in rows)
            {
                var carId = r.CarId!.Trim().ToUpperInvariant();
                // Cáº£ hai giĂ¡ trá»‹ má»›i Ä‘á»u trá»‘ng â‡’ nguá»“n bá» qua dĂ²ng nĂ y.
                if (string.IsNullOrWhiteSpace(r.CusInvoiceNoNew) && r.CusInvoiceDateNew is null) { skipped++; continue; }

                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == r.DealNo);
                if (d is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y giao dá»‹ch {r.DealNo}." });
                var line = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealId == d.Id && x.CarId == carId);
                if (line is null) return Results.BadRequest(new { error = $"Giao dá»‹ch {r.DealNo} khĂ´ng cĂ³ xe {carId}." });

                var noOld = line.CusInvoiceNo;
                var dateOld = line.CusInvoiceDate;
                // Trá»‘ng â‡’ giá»¯ nguyĂªn giĂ¡ trá»‹ hiá»‡n táº¡i (nguá»“n gĂ¡n láº¡i tá»« báº£n ghi DB).
                var noNew = string.IsNullOrWhiteSpace(r.CusInvoiceNoNew) ? noOld : r.CusInvoiceNoNew!.Trim();
                var dateNew = r.CusInvoiceDateNew ?? dateOld;

                var noChanged = !string.Equals(noOld ?? "", noNew ?? "", StringComparison.OrdinalIgnoreCase);
                var dateChanged = dateOld != dateNew;
                if (!noChanged && !dateChanged) { skipped++; continue; }

                db.DealDetailCusInvoiceHisUpds.Add(new DealDetailCusInvoiceHisUpd
                {
                    OrgId = t.OrgId, DealNo = r.DealNo!, CarId = carId,
                    CusInvoiceNoOld = noOld, CusInvoiceNoNew = noNew,
                    CusInvoiceDateOld = dateOld, CusInvoiceDateNew = dateNew,
                    UpdDTime = now, UpdBy = who,
                });
                if (noChanged) { line.CusInvoiceNo = noNew; changedNo++; }
                if (dateChanged) { line.CusInvoiceDate = dateNew; changedDate++; }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { rows = rows.Count, changedNo, changedDate, skipped });
        }).RequireAuthorization();


        // ===== Sá»­a GIĂ dĂ²ng giao dá»‹ch bĂ¡n láº» (Dls_DealDetail_UpdatePrice â€” 2010.HTC Biz.HTC.WH.hkt.cs:6771) =====
        // đŸ”´ Luáº­t nguá»“n: tra báº£ng xe theo **VIN** Ä‘á»ƒ láº¥y `CarId` rá»“i má»›i update â€” **KHĂ”NG láº¥y CarId tá»« input**;
        //    khĂ´ng tĂ¬m tháº¥y xe thĂ¬ bĂ¡o lá»—i. Update `DLS_DealDetail.Price = PriceNew` theo `DealNo` + `CarId`,
        //    vĂ  ghi lá»‹ch sá»­ `Dls_DealDetail_HisUpdPrice` (giĂ¡ cÅ© + giĂ¡ má»›i).
        // â ï¸ Trong MiniHTC `DealerDealDetail.CarId` chĂ­nh lĂ  VIN, nĂªn bÆ°á»›c tra xe quy vá» **kiá»ƒm VIN tá»“n táº¡i**
        //    trong master VIN (`CarVinMasters`).
        // TWIN: chá»‰ `TERP.WSHTC.64` (27520).
        app.MapGet("/api/dealdetail/price-history", async (AppDbContext db, ITenantContext t, string? dealNo, string? carId) =>
        {
            var qy = db.DlsDealDetailHisUpdPrices.Where(h => h.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) qy = qy.Where(h => h.DealNo == dealNo);
            if (!string.IsNullOrWhiteSpace(carId)) qy = qy.Where(h => h.CarId == carId.Trim().ToUpperInvariant());
            var items = await qy.OrderByDescending(h => h.Id).Take(500)
                .Select(h => new { h.DealNo, h.CarId, h.PriceOld, h.PriceNew, h.UpdDTime, h.UpdBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealdetail/update-price", async (DealDetailPriceDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealNo) && !string.IsNullOrWhiteSpace(r.VIN) && r.PriceNew is not null).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ dĂ²ng nĂ o Ä‘á»ƒ sá»­a giĂ¡." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var updated = 0;
            foreach (var r in rows)
            {
                var vin = r.VIN!.Trim().ToUpperInvariant();
                // Guard nguá»“n: xe pháº£i tá»“n táº¡i (nguá»“n tra Car_Car theo VIN Ä‘á»ƒ láº¥y CarId).
                var carExists = await db.CarVinMasters.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
                if (!carExists) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y xe VIN {vin}." });

                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == r.DealNo);
                if (d is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y giao dá»‹ch {r.DealNo}." });
                var line = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealId == d.Id && x.CarId == vin);
                if (line is null) return Results.BadRequest(new { error = $"Giao dá»‹ch {r.DealNo} khĂ´ng cĂ³ xe {vin}." });

                db.DlsDealDetailHisUpdPrices.Add(new DlsDealDetailHisUpdPrice
                {
                    OrgId = t.OrgId, DealNo = r.DealNo!, CarId = vin,
                    PriceOld = line.Price, PriceNew = r.PriceNew, UpdDTime = now, UpdBy = who,
                });
                line.Price = r.PriceNew;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { rows = rows.Count, updated });
        }).RequireAuthorization();


        // ===== Sá»­a BIĂN Báº¢N GIAO XE: ngĂ y xuáº¥t kho & tá»‰nh/huyá»‡n tuyáº¿n =====
        // Port 1:1 `Support_Sto_DlvMinutes_UpdateDlvStartDateAndDeliveryOutDate` (Biz.HTC.WH.hkt.cs:8155)
        // vĂ  `Support_Sto_DlvMinutes_UpdateProvinceAndDistrict` (8856). TWIN: **chá»‰ `TERP.WSHTC.64`** (99709/99842).
        // đŸ”´ HĂ m 1 cĂ¹ng lá»›p vá»›i CarDeliveryDate: **má»™t giĂ¡ trá»‹ `DateNew` ghi vĂ o HAI báº£ng, HAI tĂªn cá»™t**
        //    (`Sto_DlvMinutes.DlvStartDate` join DlvMnNo+VIN Â· `Car_DeliveryOrderDetail.DeliveryOutDate`
        //     join DeliveryOrderNo+DeliveryVIN), kĂ¨m lá»‹ch sá»­ lÆ°u giĂ¡ trá»‹ cÅ© cá»§a cáº£ hai.
        app.MapPost("/api/dlvminutes/update-dates", async (DlvUpdDatesDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.VIN) && r.DateNew is not null).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ dĂ²ng nĂ o Ä‘á»ƒ sá»­a ngĂ y xuáº¥t kho." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            int nDlv = 0, nDo = 0;
            foreach (var r in rows)
            {
                var vin = r.VIN!.Trim().ToUpperInvariant();
                var newDate = r.DateNew!.Value;
                var his = new DlvMinutesUpdDateHis
                {
                    OrgId = t.OrgId, DlvMnNo = r.DlvMnNo, DeliveryOrderNo = r.DeliveryOrderNo, VIN = vin,
                    DlvStartDateNew = newDate, DeliveryOutDateNew = newDate, UpdDTime = now, UpdBy = who,
                };
                if (!string.IsNullOrWhiteSpace(r.DlvMnNo))
                {
                    // đŸ”´ #B36 GAP: nguá»“n khoĂ¡ **Cáº¶P (`DlvMnNo`, `VIN`)** â€” cáº£ á»Ÿ guard tá»“n táº¡i
                    //    (`Biz.HTC.WH.hkt.cs:8257-8261`: `and t.DlvMnNo = @strDlvMnNo and t.VIN = @strVIN`)
                    //    láº«n á»Ÿ cĂ¢u update (`:8464-8466`: `on t.DlvMnNo = f.DlvMnNo and t.VIN = f.VIN`).
                    //    Port cÅ© khá»›p **chá»‰ sá»‘ biĂªn báº£n** rá»“i ghi vĂ o **HEADER** â‡’ má»™t biĂªn báº£n chá»Ÿ nhiá»u xe thĂ¬
                    //    sá»­a ngĂ y xuáº¥t kho cá»§a Má»˜T xe **Ä‘á»•i luĂ´n cho cáº£ lĂ´**. DĂ²ng xe (`TranspDlvConfirmCar`)
                    //    Ä‘Ă£ cĂ³ sáºµn cá»™t `DlvStartDate` Ä‘Ăºng khuĂ´n nguá»“n â€” port cÅ© khĂ´ng dĂ¹ng tá»›i.
                    var m = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo == r.DlvMnNo);
                    if (m is null)
                        return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y biĂªn báº£n {r.DlvMnNo}.", vin });
                    var mc = await db.TranspDlvConfirmCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspDlvConfirmId == m.Id && x.VIN == vin);
                    if (mc is null)
                        return Results.BadRequest(new { error = $"Xe {vin} khĂ´ng náº±m trong biĂªn báº£n {r.DlvMnNo}.", rowKey = "(DlvMnNo, VIN)" });
                    his.DlvStartDateOld = mc.DlvStartDate; mc.DlvStartDate = newDate; nDlv++;
                }
                if (!string.IsNullOrWhiteSpace(r.DeliveryOrderNo))
                {
                    var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == r.DeliveryOrderNo);
                    if (o is not null)
                    {
                        var c = await db.DeliveryOrderCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoId == o.Id && x.Vin == vin);
                        if (c is not null) { his.DeliveryOutDateOld = c.DeliveryOutDate; c.DeliveryOutDate = newDate; nDo++; }
                    }
                }
                db.DlvMinutesUpdDateHiss.Add(his);
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { rows = rows.Count, dlvMinutesUpdated = nDlv, deliveryOrderCarsUpdated = nDo });
        }).RequireAuthorization();


        // #1438 Â§12 â€” lá»‹ch sá»­ sá»­a ngĂ y xuáº¥t kho/tuyáº¿n cá»§a biĂªn báº£n giao xe (ghi á»Ÿ update-dates/update-province)
        // chÆ°a cĂ³ Ä‘Æ°á»ng Ä‘á»c láº¡i nĂ o, cĂ¹ng khuĂ´n /api/dlrcontracts/{no}/change-history.
        app.MapGet("/api/dlvminutes/{no}/change-history", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var dates = await db.DlvMinutesUpdDateHiss.Where(h => h.OrgId == t.OrgId && h.DlvMnNo == no)
                .OrderByDescending(h => h.Id)
                .Select(h => new { h.DeliveryOrderNo, h.VIN, h.DlvStartDateOld, h.DlvStartDateNew, h.DeliveryOutDateOld, h.DeliveryOutDateNew, h.UpdDTime, h.UpdBy }).ToListAsync();
            var provinces = await db.DlvMinutesUpdProvinceHiss.Where(h => h.OrgId == t.OrgId && h.DlvMnNo == no)
                .OrderByDescending(h => h.Id)
                .Select(h => new { h.VIN, h.FProvinceCodeOld, h.FProvinceCodeNew, h.FDistrictCodeOld, h.FDistrictCodeNew,
                    h.TProvinceCodeOld, h.TProvinceCodeNew, h.TDistrictCodeOld, h.TDistrictCodeNew, h.UpdDTime, h.UpdBy }).ToListAsync();
            return Results.Ok(new { no, dates, provinces });
        }).RequireAuthorization();


        // đŸ”´ Sá»­a Tá»ˆNH/HUYá»†N tuyáº¿n giao â€” nguá»“n **kiá»ƒm cáº·p tá»‰nhâ€“huyá»‡n má»›i cĂ³ tá»“n táº¡i trong `Mst_District`**
        //    cho Cáº¢ hai Ä‘áº§u tuyáº¿n (F: nÆ¡i Ä‘i, T: nÆ¡i Ä‘áº¿n) trÆ°á»›c khi cáº­p nháº­t.
        app.MapPost("/api/dlvminutes/update-province", async (DlvUpdProvinceDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DlvMnNo) && !string.IsNullOrWhiteSpace(r.VIN)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ dĂ²ng nĂ o Ä‘á»ƒ sá»­a tá»‰nh/huyá»‡n." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var updated = 0;
            foreach (var r in rows)
            {
                var hdr = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo == r.DlvMnNo);
                if (hdr is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y biĂªn báº£n {r.DlvMnNo}.", guard = "â€¦_DlvMnNoNotExist" });
                // đŸ”´ #B36 GAP (cĂ¹ng loáº¡i vá»›i hĂ m sá»­a ngĂ y): nguá»“n khoĂ¡ **Cáº¶P (`DlvMnNo`, `VIN`)** â€” má»—i xe trong
                //    biĂªn báº£n cĂ³ **tuyáº¿n riĂªng** (`Biz.HTC.WH.hkt.cs:9022`: `and t.VIN = @strVIN`; vĂ  cáº£ sĂ¡u báº£ng
                //    táº¡m cáº­p nháº­t Ä‘á»u mang `drInput["VIN"]` lĂ m khoĂ¡, `:9150-9250`). Port cÅ© khá»›p **chá»‰ sá»‘ biĂªn
                //    báº£n** rá»“i ghi vĂ o **HEADER** â‡’ Ä‘á»•i tuyáº¿n cá»§a Má»˜T xe **Ä‘á»•i luĂ´n cho cáº£ lĂ´**.
                var m = await db.TranspDlvConfirmCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                    && x.TranspDlvConfirmId == hdr.Id && x.VIN == r.VIN!.Trim().ToUpperInvariant());
                if (m is null) return Results.BadRequest(new { error = $"Xe {r.VIN} khĂ´ng náº±m trong biĂªn báº£n {r.DlvMnNo}.", rowKey = "(DlvMnNo, VIN)" });
                // âœ… GUARD ÄĂƒ PORT (ná»£ #92 Ä‘Ă³ng á»Ÿ #116, sau khi cĂ³ master `Mst_District` tá»« #115).
                // Nguá»“n (`Biz.HTC.WH.hkt.cs:9072-9140`) kiá»ƒm Cáº¶P (ProvinceCode, DistrictCode) pháº£i tá»“n táº¡i
                // trong `Mst_District`, lĂ m RIĂNG cho tá»«ng Ä‘áº§u tuyáº¿n: F (nÆ¡i Ä‘i) vĂ  T (nÆ¡i Ä‘áº¿n).
                // đŸ”´ Guard chá»‰ cháº¡y khi giĂ¡ trá»‹ THá»°C Sá»° Äá»”I â€” nguá»“n bá»c trong
                //    `if (!drInput["FProvinceCodeNew"].Equals(...) || !drInput["FDistrictCodeNew"].Equals(...))`.
                var fProvNew = string.IsNullOrWhiteSpace(r.FProvinceCodeNew) ? m.FProvinceCode : r.FProvinceCodeNew;
                var fDistNew = string.IsNullOrWhiteSpace(r.FDistrictCodeNew) ? m.FDistrictCode : r.FDistrictCodeNew;
                if (fProvNew != m.FProvinceCode || fDistNew != m.FDistrictCode)
                {
                    var okF = await db.MstDistricts.AnyAsync(x => x.OrgId == t.OrgId
                        && x.ProvinceCode == fProvNew && x.DistrictCode == fDistNew);
                    if (!okF) return Results.BadRequest(new { error = $"Tá»‰nh + xĂ£ giao (nÆ¡i Ä‘i) khĂ´ng há»£p lá»‡: {fProvNew}/{fDistNew}." });
                }
                var tProvNew = string.IsNullOrWhiteSpace(r.TProvinceCodeNew) ? m.TProvinceCode : r.TProvinceCodeNew;
                var tDistNew = string.IsNullOrWhiteSpace(r.TDistrictCodeNew) ? m.TDistrictCode : r.TDistrictCodeNew;
                if (tProvNew != m.TProvinceCode || tDistNew != m.TDistrictCode)
                {
                    var okT = await db.MstDistricts.AnyAsync(x => x.OrgId == t.OrgId
                        && x.ProvinceCode == tProvNew && x.DistrictCode == tDistNew);
                    if (!okT) return Results.BadRequest(new { error = $"Tá»‰nh + xĂ£ giao (nÆ¡i Ä‘áº¿n) khĂ´ng há»£p lá»‡: {tProvNew}/{tDistNew}." });
                }
                var his = new DlvMinutesUpdProvinceHis
                {
                    OrgId = t.OrgId, DlvMnNo = r.DlvMnNo, VIN = r.VIN!.Trim().ToUpperInvariant(), UpdDTime = now, UpdBy = who,
                    FProvinceCodeOld = m.FProvinceCode, FDistrictCodeOld = m.FDistrictCode,
                    TProvinceCodeOld = m.TProvinceCode, TDistrictCodeOld = m.TDistrictCode,
                    FProvinceCodeNew = r.FProvinceCodeNew, FDistrictCodeNew = r.FDistrictCodeNew,
                    TProvinceCodeNew = r.TProvinceCodeNew, TDistrictCodeNew = r.TDistrictCodeNew,
                };
                if (!string.IsNullOrWhiteSpace(r.FProvinceCodeNew)) m.FProvinceCode = r.FProvinceCodeNew;
                if (!string.IsNullOrWhiteSpace(r.FDistrictCodeNew)) m.FDistrictCode = r.FDistrictCodeNew;
                if (!string.IsNullOrWhiteSpace(r.TProvinceCodeNew)) m.TProvinceCode = r.TProvinceCodeNew;
                if (!string.IsNullOrWhiteSpace(r.TDistrictCodeNew)) m.TDistrictCode = r.TDistrictCodeNew;
                db.DlvMinutesUpdProvinceHiss.Add(his);
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { rows = rows.Count, updated });
        }).RequireAuthorization();


        // ===== Cáº­p nháº­t NGĂ€Y GIAO XE (CarDeliveryDate_Update â€” port 1:1 2010.HTC Biz.HTC.WH.cs:139603) ===== #5042
        // đŸ”´ Má»˜T hĂ nh Ä‘á»™ng ghi vĂ o **BA báº£ng** vá»›i **ba tĂªn cá»™t khĂ¡c nhau** nhÆ°ng cĂ¹ng má»™t giĂ¡ trá»‹:
        //   Â· `Sto_DlvMinutes.DlvEndDate`            join `DlvMnNo` + `VIN`, **guard `FDlvMnStatus = 'A'`**
        //   Â· `Car_DeliveryOrderDetail.DeliveryEndDate` join `DeliveryOrderNo` + `CarId`
        //   Â· `DLS_DealDetail.DeliveryDate`          join `DealNo` + `CarId`
        // vĂ  ghi lá»‹ch sá»­ `CarDeliveryDate_HisUpd` lÆ°u **giĂ¡ trá»‹ CÅ¨ cá»§a cáº£ ba cá»™t** + giĂ¡ trá»‹ má»›i.
        // TWIN: chá»‰ `TERP.WSHTC.64` (36429) cĂ³ hĂ m nĂ y; md5 thĂ¢n hĂ m khá»›p 2 mĂ¡y.
        // đŸ”´ #5042 Re-verify nguá»“n (`:139698-139814`) phĂ¡t hiá»‡n kiáº¿n trĂºc SAI á»Ÿ port cÅ©:
        //   (a) `DeliveryOrderNo`/`CarId`/`DealNo` KHĂ”NG pháº£i input Ä‘á»™c láº­p â€” nguá»“n DáºªN XUáº¤T tuáº§n tá»± tá»«
        //       (`DlvMnNo`,`VIN`): `Sto_DlvMinutes` (where DlvMnNo+VIN+FDlvMnStatus='A') â†’ cá»™t `RefOrdNo` cá»§a
        //       dĂ²ng Ä‘Ă³ chĂ­nh lĂ  `DeliveryOrderNo` â†’ `Car_DeliveryOrderDetail` (where DeliveryOrderNo+VIN) â†’ cá»™t
        //       `CarId` cá»§a dĂ²ng Ä‘Ă³ â†’ `DLS_DealDetail` join `DLS_Deal` (where CarId + `FlagInitDeal='1'`).
        //   (b) Cáº¢ BA bÆ°á»›c Ä‘á»u Báº®T BUá»˜C tá»“n táº¡i (nĂ©m lá»—i `..._DlvMnNoNotExist`/`..._DeliveryOrderNoVsVINNotExist`/
        //       `..._DealNoNotExist` náº¿u thiáº¿u) â€” port cÅ© coi cĂ¡c bÆ°á»›c lĂ  tuá»³ chá»n, Ă‚M THáº¦M bá» qua náº¿u khĂ´ng tháº¥y.
        //   (c) `Sto_DlvMinutes.DlvEndDate` port cÅ© ghi nháº§m vĂ o HEADER `TranspDlvConfirm.DlvEndDate` (model cÅ©,
        //       1 VIN/biĂªn báº£n) â€” PHáº¢I ghi vĂ o `TranspDlvConfirmCar.DlvEndDate` (model ÄĂNG, khoĂ¡ theo Cáº¶P
        //       (biĂªn báº£n, VIN), xem docstring `TranspDlvConfirmCar`).
        app.MapGet("/api/cardeliverydate/history", async (AppDbContext db, ITenantContext t, string? vin) =>
        {
            var qy = db.CarDeliveryDateHisUpds.Where(h => h.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(h => h.VIN == vin.Trim().ToUpperInvariant());
            var items = await qy.OrderByDescending(h => h.Id).Take(500).Select(h => new
            {
                h.VIN, h.DlvMnNo, h.DeliveryOrderNo, h.CarId, h.DealNo,
                h.DlvEndDateOld, h.DeliveryEndDateOld, h.DeliveryDateOld,
                h.DlvEndDateNew, h.DeliveryEndDateNew, h.DeliveryDateNew, h.UpdDTime, h.UpdBy
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/cardeliverydate/update", async (CarDeliveryDateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.VIN) && !string.IsNullOrWhiteSpace(r.DlvMnNo) && r.CarDeliveryDate is not null).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ dĂ²ng nĂ o Ä‘á»ƒ cáº­p nháº­t ngĂ y giao xe (cáº§n VIN + DlvMnNo + ngĂ y giao)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var hisRows = new List<CarDeliveryDateHisUpd>();
            foreach (var r in rows)
            {
                var vin = r.VIN!.Trim().ToUpperInvariant();
                var dlvMnNo = r.DlvMnNo!.Trim();
                var newDate = r.CarDeliveryDate!.Value;

                // BÆ°á»›c 1: Sto_DlvMinutes where DlvMnNo+VIN+FDlvMnStatus='A' â€” Báº®T BUá»˜C, ghi vĂ o TranspDlvConfirmCar (model Ä‘Ăºng).
                var confirm = await db.TranspDlvConfirms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlvMinutesNo == dlvMnNo && x.FDlvMnStatus == "A");
                var confirmCar = confirm is null ? null : await db.TranspDlvConfirmCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspDlvConfirmId == confirm.Id && x.VIN == vin);
                if (confirm is null || confirmCar is null)
                    return Results.BadRequest(new { error = $"VIN {vin}: sá»‘ BBGN {dlvMnNo} khĂ´ng tá»“n táº¡i dá»¯ liá»‡u (Ä‘Ă£ duyá»‡t phĂ­a F) cho xe nĂ y." });

                // BÆ°á»›c 2: Car_DeliveryOrderDetail where DeliveryOrderNo(=RefOrdNo cá»§a BBGN)+VIN â€” Báº®T BUá»˜C.
                var deliveryOrderNo = confirm.RefOrdNo;
                var order = string.IsNullOrWhiteSpace(deliveryOrderNo) ? null : await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == deliveryOrderNo);
                var orderCar = order is null ? null : await db.DeliveryOrderCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoId == order.Id && x.Vin == vin);
                if (order is null || orderCar is null)
                    return Results.BadRequest(new { error = $"VIN {vin}: sá»‘ Ä‘Æ¡n hĂ ng {deliveryOrderNo} + VIN khĂ´ng tá»“n táº¡i dá»¯ liá»‡u." });

                // BÆ°á»›c 3: DLS_DealDetail join DLS_Deal where CarId(=cá»§a dĂ²ng trĂªn)+FlagInitDeal='1' â€” Báº®T BUá»˜C.
                var carId = orderCar.CarId;
                var dealMatch = await (from dd in db.DealerDealDetails
                                        join d in db.DealerDeals on dd.DealId equals d.Id
                                        where dd.OrgId == t.OrgId && d.OrgId == t.OrgId && dd.CarId == carId && d.FlagInitDeal == "1"
                                        select new { dd, d.DealNo }).FirstOrDefaultAsync();
                if (dealMatch is null)
                    return Results.BadRequest(new { error = $"VIN {vin}: khĂ´ng tá»“n táº¡i giao dá»‹ch (CarId {carId}, FlagInitDeal='1')." });
                var dealDetail = dealMatch.dd;

                hisRows.Add(new CarDeliveryDateHisUpd
                {
                    OrgId = t.OrgId, VIN = vin, DlvMnNo = dlvMnNo, DeliveryOrderNo = deliveryOrderNo, CarId = carId, DealNo = dealMatch.DealNo,
                    DlvEndDateOld = confirmCar.DlvEndDate, DeliveryEndDateOld = orderCar.DeliveryEndDate, DeliveryDateOld = dealDetail.DeliveryDate,
                    DlvEndDateNew = newDate, DeliveryEndDateNew = newDate, DeliveryDateNew = newDate,
                    UpdDTime = now, UpdBy = who,
                });
                confirmCar.DlvEndDate = newDate; orderCar.DeliveryEndDate = newDate; dealDetail.DeliveryDate = newDate;
            }
            db.CarDeliveryDateHisUpds.AddRange(hisRows);
            await db.SaveChangesAsync();
            return Results.Ok(new { rows = rows.Count, updated = hisRows.Count });
        }).RequireAuthorization();


        // ===== ÄÆ¡n mua xe tá»« hĂ£ng (Ord_PurchaseOrder â€” port 1:1 OrderPOCreate_New2018119 /
        // OrderPOCancel_New20181119, 2010.HTC Biz.HTC.WH.cs:27908/28160) =====
        // â ï¸ Nguá»“n KHĂ”NG cĂ³ cá»™t tráº¡ng thĂ¡i: vĂ²ng Ä‘á»i chá»‰ báº±ng cá» `FlagActive` ("1"â†’"0"), giá»‘ng `Ord_POCommand`.
        app.MapGet("/api/purchaseorders", async (AppDbContext db, ITenantContext t, string? month, string? flagActive) =>
        {
            var qy = db.PurchaseOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(month)) qy = qy.Where(o => o.OrderMonth == month);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(o => o.FlagActive == flagActive);
            var items = await qy.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.POCode, o.OrderMonth, o.ProductionMonth, o.ExpectedMonth, o.FlagActive, o.CreatedBy, o.CreatedAt,
                o.CreatedDate, o.LogLUDateTime, o.LogLUBy,   // Round 123 Â§12
                lines = db.PurchaseOrderLines.Count(l => l.OrgId == t.OrgId && l.PurchaseOrderId == o.Id),
                totalQty = db.PurchaseOrderLines.Where(l => l.OrgId == t.OrgId && l.PurchaseOrderId == o.Id).Sum(l => (int?)l.Quantity) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/purchaseorders", async (PurchaseOrderDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            // ===== #B34 Äá»I CHIáº¾U THĂM Vá»I TWIN **2010.HTC** `OrderPOCreate_New2018119` =====
            //   (`DataWH/Biz.HTC.WH.cs:27908`; WS 64-bit `WSHTC.asmx.cs:7103` â†’ tĂªn biz cĂ³ **lá»—i chĂ­nh táº£
            //   `_New2018119`** thiáº¿u má»™t chá»¯ sá»‘ â€” giá»¯ nguyĂªn khi tra cá»©u). Báº£n cháº¿t cĂ¹ng há»:
            //   `Delete.BizHTC.Report.cs:69144` (`_New2018115`) vĂ  `Biz.HTC.WH.Rel.20230823.cs:25814` (file
            //   khĂ´ng náº±m trong `TERP.BizHTC.csproj`).
            // #174 trÆ°á»›c Ä‘Ă¢y Ä‘á»‘i chiáº¿u twin **TCMotor DMSCarSv** (`BizHTC.Order.cs:2780`). Báº£n 2010.HTC lá»‡ch 2 chá»—:
            // đŸ”´ GAP A â€” **RBAC**: `myCommon_CheckHTCDirect(â€¦, TConst.Flag.Active)` (`:27972-27976`) lĂ  **DĂ’NG
            //    ACTIVE** á»Ÿ báº£n 2010.HTC â‡’ chá»‰ ngÆ°á»i dĂ¹ng HTC trá»±c tiáº¿p Ä‘Æ°á»£c táº¡o Ä‘Æ¡n mua. Port thiáº¿u háº³n.
            // đŸ”´ GAP B â€” **Äá»NH Dáº NG THĂNG**: `TUtils.CUtils.StandardizeMonth` (`TERP.Utils/Utils.cs:382-389`)
            //    tráº£ **`"yyyy-MM-01"`** (`return string.Format("{0}-01", dtime.ToString("yyyy-MM"))`), KHĂ”NG
            //    pháº£i `"yyyyMM"`. Port ghi `"202609"` â‡’ lá»‡ch háº³n dá»¯ liá»‡u há»‡ nguá»“n vĂ  bá»™ lá»c `?month=` cá»§a GET
            //    khĂ´ng bao giá» khá»›p. ÄĂ£ sá»­a á»Ÿ **Cáº¢ HAI** site cĂ¹ng khuĂ´n (Ä‘Æ¡n mua + lá»‡nh Ä‘áº·t xe).
            if (flagDirect == "0")
                return Results.BadRequest(new { error = "Chá»‰ ngÆ°á»i dĂ¹ng HTC trá»±c tiáº¿p (FlagDirect='1') Ä‘Æ°á»£c táº¡o Ä‘Æ¡n mua xe.", guard = "myCommon_CheckHTCDirect(Flag.Active)" });
            // ===== #174 port TRá»ŒN `OrderPOCreate` (TCMotor DMSCarSv, TERP.BizHTC/BizHTC.Order.cs:2780) =====
            // BÆ¯á»C 3B â€” ca "TĂN THÆ¯ Má»¤C KHĂC, Ná»˜I DUNG GIá»NG": laptop cĂ³ `DMSCarSv/V20.2023.Release.**V2**`,
            //   mĂ¡y 150 cĂ³ `DMSCarSv/V20.2023.Release` (khĂ´ng háº­u tá»‘ V2) â€” **md5 `b1c089a3` GIá»NG Há»†T**.
            //   Laptop cĂ²n cĂ³ `DMSCarSv/V20` md5 y há»‡t; `DMSales.Foton` lĂ  báº£n KHĂC (`d841d5fb`).
            // TWIN: `TERP.WSHTC/App_Code/WSHTC.cs` gá»i tháº³ng `_biz.OrderPOCreate` (cá»¥m nĂ y chá»‰ cĂ³ WS 32-bit).
            //
            // đŸ”´ CĂ¹ng khuĂ´n vá»›i `OrderPOCommandCreate` Ä‘Ă£ vĂ¡ á»Ÿ #173 â€” vĂ  port cÅ© máº¯c **Ä‘Ăºng bá»‘n lá»—i áº¥y**:
            //   1. **Sá»‘ Ä‘Æ¡n do NGÆ¯á»œI DĂ™NG nháº­p** (`strPOCode`), guard `Length >= TConst.HTCConst.MinLengthCode` (=5).
            //      Port cÅ©: rá»—ng thĂ¬ tá»± sinh `"PO"+timestamp` â‡’ mĂ£ khĂ´ng tra Ä‘Æ°á»£c á»Ÿ há»‡ nguá»“n.
            //   2. **Ba cá»™t thĂ¡ng SERVER Tá»° TĂNH**: `OrderMonth` = thĂ¡ng hiá»‡n táº¡i Â· `+1` Â· `+2`. Port cÅ© láº¥y tá»« DTO.
            //   3. Nguá»“n cháº·n `Quantity < 0` â‡’ **dĂ²ng 0 xe Há»¢P Lá»†**; port cÅ© lá»c `> 0` â‡’ vá»©t Ă¢m tháº§m.
            //   4. Thiáº¿u `DuplicateKeyDetail` (khoĂ¡ cá»§a nguá»“n) vĂ  hai guard master.
            // â ï¸ KHĂC #173 má»™t Ä‘iá»ƒm: á»Ÿ Ä‘Ă¢y nguá»“n nháº­n **Cáº¢ `ModelCode` láº«n `SpecCode`** rá»“i kiá»ƒm KHá»P nhau
            //    (`myCommon_CheckMatchingModelAndSpecCode`) â€” khĂ´ng suy `ModelCode` ra tá»« spec nhÆ° bĂªn POCommand.
            var code = (dto.POCode ?? "").Trim().ToUpperInvariant();
            if (code.Length < 5)
                return Results.BadRequest(new { error = "Sá»‘ Ä‘Æ¡n mua pháº£i cĂ³ Ă­t nháº¥t 5 kĂ½ tá»±.", code = "OrderPOCreate_InvalidPOCode" });
            if (await db.PurchaseOrders.AnyAsync(x => x.OrgId == t.OrgId && x.POCode == code))
                return Results.BadRequest(new { error = $"Sá»‘ Ä‘Æ¡n mua {code} Ä‘Ă£ tá»“n táº¡i!", code = "CommonAppData_OrdPOCodeFound" });

            // `OrderPOCreate_TableDetailBeBlank`
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.SpecCode)).ToList();
            if (lines.Count == 0)
                return Results.BadRequest(new { error = "ChÆ°a cĂ³ dĂ²ng chi tiáº¿t nĂ o.", code = "OrderPOCreate_TableDetailBeBlank" });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            // #B34 StandardizeMonth (Utils.cs:382-389) tra "yyyy-MM-01", KHONG phai "yyyyMM".
            var orderMonth = now.ToString("yyyy-MM") + "-01";
            var productionMonth = now.AddMonths(1).ToString("yyyy-MM") + "-01";
            var expectedMonth = now.AddMonths(2).ToString("yyyy-MM") + "-01";

            var seen = new HashSet<string>();
            var built = new List<PurchaseOrderLine>();
            foreach (var l in lines)
            {
                var spec = l.SpecCode.Trim().ToUpperInvariant();
                var model = (l.ModelCode ?? "").Trim().ToUpperInvariant();
                var color = (l.ColorCode ?? "").Trim().ToUpperInvariant();

                // `OrderPOCreate_InvalidDetailQuantity`: cháº·n Ă‚M, cho phĂ©p 0.
                if (l.Quantity < 0)
                    return Results.BadRequest(new { error = $"Spec {spec}: sá»‘ lÆ°á»£ng khĂ´ng há»£p lá»‡.", code = "OrderPOCreate_InvalidDetailQuantity", specCode = spec });

                // `myCommon_CheckMatchingModelAndSpecCode` â€” spec pháº£i tá»“n táº¡i VĂ€ thuá»™c Ä‘Ăºng model Ä‘Ă£ khai.
                var sp = await db.CarSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec && x.FlagActive == "1");
                if (sp is null)
                    return Results.BadRequest(new { error = $"Spec {spec} khĂ´ng tá»“n táº¡i hoáº·c Ä‘Ă£ ngá»«ng hoáº¡t Ä‘á»™ng.", code = "CommonAppData_SpecCodeNotFound", specCode = spec });
                if (model.Length > 0 && sp.ModelCode != model)
                    return Results.BadRequest(new { error = $"Spec {spec} thuá»™c model {sp.ModelCode}, khĂ´ng pháº£i {model}.", code = "OrderPOCreate_InvalidDetailModelCode", specCode = spec });
                if (model.Length == 0) model = sp.ModelCode;

                // `myCommon_CheckMatchingModelAndColor`
                if (color.Length > 0)
                {
                    var okColor = await db.MstCarColors.AnyAsync(x => x.OrgId == t.OrgId && x.ModelCode == model && x.ColorCode == color && x.FlagActive == "1");
                    if (!okColor)
                        return Results.BadRequest(new { error = $"MĂ u {color} khĂ´ng thuá»™c model {model}.", code = "CommonAppData_ColorCodeNotFound", specCode = spec, colorCode = color });
                }

                // `OrderPOCreate_DuplicateKeyDetail`
                var key = $"|{code}||{spec}||{model}||{color}|";
                if (!seen.Add(key))
                    return Results.BadRequest(new { error = $"DĂ²ng trĂ¹ng khoĂ¡ (Spec/Model/MĂ u): {spec}/{model}/{color}.", code = "OrderPOCreate_DuplicateKeyDetail", key });

                built.Add(new PurchaseOrderLine
                {
                    OrgId = t.OrgId, POCode = code, SpecCode = spec, ModelCode = model, ColorCode = color, Quantity = l.Quantity,
                    ColorName = l.ColorName, ColorNameVN = l.ColorNameVN, LogLUDateTime = l.LogLUDateTime ?? now, LogLUBy = l.LogLUBy ?? who
                });
            }

            var o = new PurchaseOrder
            {
                OrgId = t.OrgId, POCode = code,
                OrderMonth = orderMonth, ProductionMonth = productionMonth, ExpectedMonth = expectedMonth,
                FlagActive = "1",
                CreatedBy = who,
                CreatedAt = now,
                CreatedDate = dto.CreatedDate ?? now,
                LogLUDateTime = dto.LogLUDateTime ?? now,
                LogLUBy = dto.LogLUBy ?? who
            };
            db.PurchaseOrders.Add(o); await db.SaveChangesAsync();
            foreach (var b in built) { b.PurchaseOrderId = o.Id; db.PurchaseOrderLines.Add(b); }
            await db.SaveChangesAsync();
            return Results.Ok(new { o.POCode, o.OrderMonth, o.ProductionMonth, o.ExpectedMonth, o.FlagActive, o.CreatedBy,
                o.CreatedDate, o.LogLUDateTime, o.LogLUBy,   // Round 123 Â§12
                lines = built.Count, totalQty = built.Sum(l => l.Quantity) });
        }).RequireAuthorization();


        app.MapGet("/api/purchaseorders/{code}/lines", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var o = await db.PurchaseOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.POCode == code);
            if (o is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y Ä‘Æ¡n mua {code}.", code = "CommonAppData_OrdPOCodeNotFound" });
            var lines = await db.PurchaseOrderLines.Where(l => l.OrgId == t.OrgId && l.PurchaseOrderId == o.Id)
                .Select(l => new { l.POCode, l.SpecCode, l.ModelCode, l.ColorCode, l.Quantity,
                    l.ColorName, l.ColorNameVN, l.LogLUDateTime, l.LogLUBy }).ToListAsync();
            return Results.Ok(new { o.POCode, o.OrderMonth, o.ProductionMonth, o.ExpectedMonth, o.FlagActive,
                o.CreatedDate, o.LogLUDateTime, o.LogLUBy,   // Round 123 Â§12
                count = lines.Count, lines, totalQty = lines.Sum(x => x.Quantity) });
        }).RequireAuthorization();


        // đŸ”´ HUá»¶ â€” `OrderPOCancel_New20181119`: guard `myOrder_CheckPO(..., Flag.Active)` rá»“i gĂ¡n
        // `FlagActive = Flag.Inactive`. Nguá»“n **KHĂ”NG xoĂ¡ dĂ²ng chi tiáº¿t** khi huá»·.
        app.MapPost("/api/purchaseorders/{code}/cancel", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var o = await db.PurchaseOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.POCode == code);
            if (o is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y Ä‘Æ¡n mua {code}.", code = "CommonAppData_OrdPOCodeNotFound" });
            if (o.FlagActive != "1")
                return Results.BadRequest(new { error = "ÄÆ¡n mua Ä‘Ă£ huá»·.", code = "CommonAppData_OrdPOStatusNotMatched" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            o.FlagActive = "0";
            o.LogLUDateTime = DateTime.Now;
            o.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { o.POCode, o.FlagActive, o.LogLUDateTime, o.LogLUBy });
        }).RequireAuthorization();


        // ===== ÄÆ¡n Ä‘áº·t hĂ ng NCC (port 1:1 Supplier PO â€” TCMotor) =====
        app.MapGet("/api/pos", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.SupplierPOs.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.Status == status);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            { p.PoNo, p.SupplierCode, p.Note, p.Total, p.Status, p.CreatedAt, p.SentAt, p.ReceivedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/pos", async (PODto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SupplierCode)) return Results.BadRequest(new { error = "Cáº§n SupplierCode." });
            var no = "PO" + DateTime.Now.ToString("yyMMddHHmmss");
            var p = new SupplierPO { OrgId = t.OrgId, PoNo = no, SupplierCode = dto.SupplierCode.Trim().ToUpperInvariant(), Note = dto.Note, Total = dto.Total, Status = "Draft" };
            db.SupplierPOs.Add(p); await db.SaveChangesAsync();
            return Results.Ok(new { p.PoNo, p.SupplierCode, p.Total, status = p.Status });
        }).RequireAuthorization();


        app.MapPost("/api/pos/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("send" or "receive" or "cancel")) return Results.BadRequest(new { error = "action = send|receive|cancel" });
            no = no.Trim().ToUpperInvariant();
            var p = await db.SupplierPOs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PoNo == no);
            if (p is null) return Results.NotFound(new { no });
            var now = DateTime.Now;
            if (action == "send") { if (p.Status != "Draft") return Results.BadRequest(new { error = "Sai tráº¡ng thĂ¡i." }); p.Status = "Sent"; p.SentAt = now; }
            else if (action == "receive") { if (p.Status != "Sent") return Results.BadRequest(new { error = "ChÆ°a gá»­i." }); p.Status = "Received"; p.ReceivedAt = now; }
            else { if (p.Status == "Received") return Results.BadRequest(new { error = "ÄĂ£ nháº­n." }); p.Status = "Cancelled"; }
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PoNo, status = p.Status });
        }).RequireAuthorization();


        // ===== BOM Ä‘á»‹nh má»©c báº£o dÆ°á»¡ng (header-detail, port 1:1 FrmMstBOMMng â€” TCMotor) =====
        // #394 parity Mst_BOM_Add / Mst_BOM_Update (BizCarSv.ZTemp.cs:22637 / 22999; WS WSCarSv.asmx.cs:32599): nguá»“n CHá»ˆ cĂ³ 2 lá»‡nh ghi â€”
        //   Add = Ä‘áº§u + â‰¥1 dĂ²ng trong Má»˜T lá»‡nh; Update = sá»­a tá»«ng pháº§n Ä‘áº§u (Ft_Cols_Upd: BOMDesc/Remark/FlagActive) + XOĂ dĂ²ng cÅ©, chĂ¨n láº¡i â‰¥1 dĂ²ng.
        //   ThĂªm/xoĂ¡ Tá»ªNG dĂ²ng láº» lĂ  lá»‘i tá»± Ä‘áº·t â‡’ 400 + route. ModelCode/MaintLevel lĂ  cá»™t RIĂNG MiniHTC (nguá»“n khĂ´ng cĂ³) â€” giá»¯, khĂ´ng báº¯t buá»™c.
        app.MapGet("/api/boms", async (AppDbContext db, ITenantContext t, string? model) =>
        {
            var q = db.Boms.Where(b => b.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(b => b.ModelCode.Contains(model));
            var items = await q.OrderBy(b => b.BomCode).Select(b => new
            { b.BomCode, b.BOMDesc, b.Remark, b.FlagActive, b.ModelCode, b.MaintLevel, b.LogLUDateTime, b.LogLUBy, b.CreatedAt,     // #1226 Â§12
              lines = db.BomLines.Count(l => l.OrgId == t.OrgId && l.BomId == b.Id) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #689 Äá»ŒC NGUá»’N THáº¬T Cá»¦A BOM â€” `Mst_BOM_Get/Add/Update/Delete` (`ZTemp.cs`) =====
        // md5: `Get` `e2b2c34d` Â· `Add` `b0525661` Â· `Update` `10229f4e` Â· `Delete` `17590415` Â·
        // `Mst_BOM_CheckDB` `51c4bb8d` â€” **cáº£ nÄƒm KHá»P** mĂ¡y 150 (offset lá»‡ch **+19** Ä‘Ăºng nhÆ° `ZTemp.cs` Ä‘Ă£ biáº¿t).
        // WS `WSCarSv.asmx.cs:33400/33440/33478/33512`. **Bá»‘n hĂ m nĂ y chÆ°a tá»«ng Ä‘Æ°á»£c Ä‘á»c** trong cĂ¡c lÆ°á»£t trÆ°á»›c â€”
        // port BOM cÅ© viáº¿t theo mĂ n WinForm, khĂ´ng theo biz.
        //
        // đŸ”´đŸ”´đŸ”´ **MĂƒ Lá»–I NĂ“I NGÆ¯á»¢C Sá»° THáº¬T** (`Mst_BOM_CheckDB`): khi `strFlagExistToCheck = Flag.Inactive` **vĂ  báº£ng
        //   CĂ“ dĂ²ng** (tá»©c **mĂ£ BOM Ä‘Ă£ tá»“n táº¡i**), hĂ m nĂ©m `TError.ErrCarSv.Mst_BOM_CheckDB_BOMCode**NotExist**`.
        //   ÄĂºng ra pháº£i lĂ  "Ä‘Ă£ tá»“n táº¡i/trĂ¹ng mĂ£". â‡’ ThĂªm BOM **trĂ¹ng mĂ£** thĂ¬ client nháº­n thĂ´ng Ä‘iá»‡p **"khĂ´ng tá»“n táº¡i"**.
        //   NhĂ¡nh cĂ²n láº¡i thĂ¬ Ä‘Ăºng: `Flag.Active` + **0 dĂ²ng** â‡’ `â€¦BOMCodeNotFound`.
        //   ÄĂ¢y Ä‘Ăºng lá»›p "message lá»‡ch code condition" Ä‘Ă£ ghi á»Ÿ luáº­t port-guard (sá»± cá»‘ StoragePayment).
        // đŸ”´đŸ”´đŸ”´ **GUARD CREATE/UPDATE Báº¤T Äá»I Xá»¨NG** (luáº­t #404 â€” pháº£i Ä‘á»‘i chiáº¿u Cáº¢ HAI):
        //   Â· `Mst_BOM_Add`   : `if (string.IsNullOrEmpty(strBOMCode)) throw â€¦Mst_BOM_Add_InvalidBOMCode`
        //                       rá»“i `Mst_BOM_CheckDB(â€¦, TConst.Flag.**No**, â€¦)` â‡’ **khĂ´ng Ä‘Æ°á»£c tá»“n táº¡i**.
        //   Â· `Mst_BOM_Update`: **KHĂ”NG cĂ³** kiá»ƒm rá»—ng; chá»‰ `CheckDB(â€¦, TConst.Flag.**Yes**, â€¦)` â‡’ **pháº£i tá»“n táº¡i**.
        //   Â· `Mst_BOM_Delete`: **KHĂ”NG cĂ³** kiá»ƒm rá»—ng; giá»‘ng Update.
        //   âª MĂ£ rá»—ng á»Ÿ Update/Delete **khĂ´ng gĂ¢y háº¡i** vĂ¬ `CheckDB` tra `where t.BOMCode = @strBOMCode` khĂ´ng tháº¥y
        //     â‡’ nĂ©m `â€¦BOMCodeNotFound`. NhÆ°ng thĂ´ng Ä‘iá»‡p sáº½ lĂ  "khĂ´ng tĂ¬m tháº¥y", khĂ´ng pháº£i "thiáº¿u mĂ£".
        //   đŸ“Œ GiĂ¡ trá»‹ háº±ng Ä‘Ă£ má»Ÿ: `Flag.Yes = Active = "1"`, `Flag.No = Inactive = "0"` (`Const.Main.cs:26-33`)
        //     â‡’ hai cĂ¡ch gá»i tĂªn khĂ¡c nhau nhÆ°ng **giĂ¡ trá»‹ khá»›p** vá»›i so sĂ¡nh trong `CheckDB` âª (kiá»ƒm rá»“i má»›i ghi).
        // đŸ”´đŸ”´ **KHá»I KIá»‚M THá»¨ HAI Cá»¦A `CheckDB` Äá»ŒC Cá»˜T KHĂ”NG THUá»˜C Báº¢NG `Mst_BOM`**:
        //     `if (strFlagActiveListToCheck.Length > 0 && !strFlagActiveListToCheck.Contains(`
        //     `    Convert.ToString(dtDB_Mst_BOM.Rows[0]["**ReceptionFStatus**"])))` â€¦ vĂ  `Rows[0]["**AppStatus**"]`
        //   Hai cá»™t Ä‘Ă³ thuá»™c mĂ n **tiáº¿p nháº­n/cuá»™c háº¹n** â€” rĂµ rĂ ng **sao chĂ©p tá»« má»™t `â€¦_CheckDB` khĂ¡c** mĂ  quĂªn Ä‘á»•i.
        //   đŸ•“ **Hiá»‡n KHĂ”NG cháº¡y**: cáº£ ba caller Ä‘á»u truyá»n `""` â‡’ `.Length > 0` false. Báº­t lĂªn lĂ 
        //     `ArgumentException: Column 'ReceptionFStatus' does not belong to table` â€” **vĂ  cÅ©ng sáº½ ná»• `Rows[0]` náº¿u**
        //     **báº£ng rá»—ng**. Ghi theo háº¡ng má»¥c đŸ•“ "há»ng khi báº­t láº¡i", khĂ´ng pháº£i "Ä‘ang há»ng".
        // đŸ”´đŸ”´ **Cáº¬P NHáº¬T THEO DANH SĂCH Cá»˜T Báº°NG `Contains` (SO CHUá»–I CON)**: `Mst_BOM_Update` quyáº¿t Ä‘á»‹nh cáº­p nháº­t cá»™t nĂ o
        //   báº±ng `strFt_Cols_Upd.Contains("Mst_BOM.BOMDesc".ToUpper())` Â· `â€¦Remark` Â· `â€¦FlagActive`.
        //   âª á» Ä‘Ă¢y **an toĂ n** vĂ¬ khĂ´ng tĂªn nĂ o lĂ  **tiá»n tá»‘** cá»§a tĂªn khĂ¡c â€” nhÆ°ng cÆ¡ cháº¿ thĂ¬ mong manh: thĂªm má»™t cá»™t
        //     tĂªn `Mst_BOM.Remark2` lĂ  `Contains("MST_BOM.REMARK")` **báº­t nháº§m** cáº£ hai.
        // đŸ”´ `select **top 1** * from Mst_BOM t where t.BOMCode = @strBOMCode` â€” `top 1` **khĂ´ng `ORDER BY`** (#415);
        //   vĂ´ háº¡i náº¿u `BOMCode` lĂ  khoĂ¡, nhÆ°ng nguá»“n **khĂ´ng** dá»±a vĂ o rĂ ng buá»™c khoĂ¡ nĂ o Ä‘á»ƒ báº£o Ä‘áº£m Ä‘iá»u Ä‘Ă³.
        // âª **Ă‚M TĂNH â€” `CheckDB` tham sá»‘ hoĂ¡ Ä‘Ăºng**: `ExecQuery(strSqlCheck, "@strBOMCode", strBOMCode)` â‡’ SqlParameter
        //   tháº­t. VĂ  `CheckDB` **luĂ´n cháº¡y trĂªn `_dbMain`** báº¥t ká»ƒ hĂ m gá»i nĂ³ nháº¯m CSDL nĂ o.
        //
        // Mst_BOM_Add: BOMCode rá»—ng â‡’ InvalidBOMCode; Ä‘Ă£ cĂ³ â‡’ Mst_BOM_CheckDB (FlagExist=No); thiáº¿u báº£ng dĂ²ng â‡’ BOMDtlTblNotFound; 0 dĂ²ng â‡’ BOMDtlTblInvalid.
        app.MapPost("/api/boms", async (BomDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.BomCode ?? "").Trim().ToUpperInvariant();
            if (code == "") return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ BOM.", code = "Mst_BOM_Add_InvalidBOMCode" });
            if (await db.Boms.AnyAsync(x => x.OrgId == t.OrgId && x.BomCode == code)) return Results.BadRequest(new { error = $"BOM {code} Ä‘Ă£ tá»“n táº¡i.", code = "Mst_BOM_CheckDB_Exist" });
            if (dto.Lines is null) return Results.BadRequest(new { error = "Thiáº¿u báº£ng dĂ²ng phá»¥ tĂ¹ng.", code = "Mst_BOM_Add_BOMDtlTblNotFound" });
            if (dto.Lines.Count < 1) return Results.BadRequest(new { error = "BOM pháº£i cĂ³ Ă­t nháº¥t 1 dĂ²ng phá»¥ tĂ¹ng.", code = "Mst_BOM_Add_BOMDtlTblInvalid" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var b = new Bom { OrgId = t.OrgId, BomCode = code, BOMDesc = (dto.BOMDesc ?? "").Trim(), Remark = (dto.Remark ?? "").Trim(), FlagActive = "1",
                ModelCode = (dto.ModelCode ?? "").Trim().ToUpperInvariant(), MaintLevel = dto.MaintLevel, LogLUDateTime = now, LogLUBy = who };
            db.Boms.Add(b); await db.SaveChangesAsync();
            foreach (var l in dto.Lines)
                db.BomLines.Add(new BomLine { OrgId = t.OrgId, BomId = b.Id, PartCode = (l.PartCode ?? "").Trim().ToUpperInvariant(), PartName = l.PartName, Unit = l.Unit, QtyMin = l.QtyMin, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { b.BomCode, b.BOMDesc, b.FlagActive, lines = dto.Lines.Count });
        }).RequireAuthorization();


        // Mst_BOM_Update: BOM pháº£i tá»“n táº¡i; Ä‘áº§u sá»­a Tá»ªNG PHáº¦N (null = khĂ´ng sá»­a â‡” khĂ´ng cĂ³ trong Ft_Cols_Upd); báº£ng dĂ²ng báº¯t buá»™c â‰¥1 â‡’ xoĂ¡ háº¿t rá»“i chĂ¨n láº¡i.
        app.MapPost("/api/boms/{code}/update", async (string code, BomUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = code.Trim().ToUpperInvariant();
            var b = await db.Boms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BomCode == code);
            if (b is null) return Results.NotFound(new { error = $"BOM {code} khĂ´ng tá»“n táº¡i.", code = "Mst_BOM_CheckDB_NotExist" });
            if (dto.Lines is null) return Results.BadRequest(new { error = "Thiáº¿u báº£ng dĂ²ng phá»¥ tĂ¹ng.", code = "Mst_BOM_Update_BOMDtlTblNotFound" });
            if (dto.Lines.Count < 1) return Results.BadRequest(new { error = "BOM pháº£i cĂ³ Ă­t nháº¥t 1 dĂ²ng phá»¥ tĂ¹ng.", code = "Mst_BOM_Update_BOMDtlTblInvalid" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            if (dto.BOMDesc is not null) b.BOMDesc = dto.BOMDesc.Trim();
            if (dto.Remark is not null) b.Remark = dto.Remark.Trim();
            if (dto.FlagActive is not null) b.FlagActive = dto.FlagActive.Trim();
            b.LogLUDateTime = now; b.LogLUBy = who;
            db.BomLines.RemoveRange(await db.BomLines.Where(l => l.OrgId == t.OrgId && l.BomId == b.Id).ToListAsync());
            foreach (var l in dto.Lines)
                db.BomLines.Add(new BomLine { OrgId = t.OrgId, BomId = b.Id, PartCode = (l.PartCode ?? "").Trim().ToUpperInvariant(), PartName = l.PartName, Unit = l.Unit, QtyMin = l.QtyMin, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { b.BomCode, b.BOMDesc, b.FlagActive, lines = dto.Lines.Count });
        }).RequireAuthorization();


        app.MapGet("/api/boms/{code}/lines", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var b = await db.Boms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BomCode == code);
            if (b is null) return Results.NotFound(new { code });
            var lines = await db.BomLines.Where(l => l.OrgId == t.OrgId && l.BomId == b.Id).Select(l => new { l.Id, l.PartCode, l.PartName, l.Unit, l.QtyMin }).ToListAsync();
            return Results.Ok(new { bom = b.BomCode, b.BOMDesc, b.Remark, b.FlagActive, count = lines.Count, lines });
        }).RequireAuthorization();


        app.MapPost("/api/boms/{code}/lines", (string code) =>
            Results.BadRequest(new { error = "Nguá»“n khĂ´ng thĂªm dĂ²ng láº» â€” sá»­a BOM báº±ng Mst_BOM_Update (gá»­i láº¡i toĂ n bá»™ dĂ²ng).", route = $"/api/boms/{code}/update" })).RequireAuthorization();


        app.MapDelete("/api/boms/lines/{id:long}", (long id) =>
            Results.BadRequest(new { error = "Nguá»“n khĂ´ng xoĂ¡ dĂ²ng láº» â€” sá»­a BOM báº±ng Mst_BOM_Update (gá»­i láº¡i toĂ n bá»™ dĂ²ng).", route = "/api/boms/{code}/update" })).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #943 `Mst_BOM_Delete` (LIVE, `BizCarSv.ZTemp.cs:23390`) â€” CHÆ¯A Tá»ªNG cĂ³ Ä‘Æ°á»ng xoĂ¡ HEADER =====
        // #689 Ä‘Ă£ Ä‘á»c trá»n cá»¥m `Mst_BOM_*`, Mini Ä‘Ă£ cĂ³ Get/Create/Update (`POST /api/boms` gá»™p cáº£ hai qua `allowUpdate`)
        // vĂ  `DELETE /api/boms/lines/{id}` (xoĂ¡ Tá»ªNG dĂ²ng chi tiáº¿t) nhÆ°ng CHÆ¯A cĂ³ Ä‘Æ°á»ng xoĂ¡ Cáº¢ BOM (header + má»i dĂ²ng).
        // Guard nguá»“n: `Mst_BOM_CheckDB(strBOMCode, FlagExistToCheck=Yes, "")` â€” BOM pháº£i tá»“n táº¡i (khĂ´ng lá»c tráº¡ng
        // thĂ¡i). ThĂ¢n: XOĂ Cá»¨NG `Mst_BOMDtl` (má»i dĂ²ng chi tiáº¿t cá»§a BOM) rá»“i `Mst_BOM` (header) â€” cĂ¹ng má»™t giao dá»‹ch.
        app.MapDelete("/api/boms/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var b = await db.Boms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BomCode == c);
            if (b is null) return Results.NotFound(new { error = "Mst_BOM_CheckDB_BOMCodeNotFound", bomCode = c });
            var lines = await db.BomLines.Where(x => x.OrgId == t.OrgId && x.BomId == b.Id).ToListAsync();
            db.BomLines.RemoveRange(lines);
            db.Boms.Remove(b);
            await db.SaveChangesAsync();
            return Results.Ok(new { bomCode = c, deletedLines = lines.Count });
        }).RequireAuthorization();


        // ===== HĂ£ng báº£o hiá»ƒm + khĂ¡ch hĂ ng thuá»™c hĂ£ng (port 1:1 FrmInsuranceCreate/Modify â€” TCMotor DMSCarSv/Admin) =====
        // Nguá»“n: ValidateInput() + checkInsuranceExist() + gviewPart_ValidateRow() + mst.SerInsuranceCreate.
        // â›” #381 Há»¢P NHáº¤T SONG SINH Ser_Insurance: báº£n chuáº©n = SerInsurance (master /api/serinsurances). Route nĂ y giá»¯ hĂ¬nh JSON cÅ©
        //   (Status = FlagActive) nhÆ°ng Ä‘á»c/ghi báº£n chuáº©n; khĂ¡ch hĂ ng thuá»™c hĂ£ng ná»‘i qua ServiceInsuranceCustomer.SerInsuranceId.
        app.MapGet("/api/insurances", async (AppDbContext database, ITenantContext tenant, string? keyword) =>
        {
            var insuranceQuery = database.SerInsurances.Where(insurance => insurance.OrgId == tenant.OrgId);
            if (!string.IsNullOrWhiteSpace(keyword))
            {
                var searchKeyword = keyword.Trim();
                insuranceQuery = insuranceQuery.Where(insurance =>
                    insurance.InsNo.Contains(searchKeyword) || (insurance.InsVieName != null && insurance.InsVieName.Contains(searchKeyword)));
            }
            var items = await insuranceQuery.OrderBy(insurance => insurance.InsNo)
                .Select(insurance => new
                {
                    insurance.Id, insurance.InsNo, insurance.InsVieName, insurance.InsEngName, insurance.Address,
                    insurance.Email, insurance.Telephone, insurance.Fax, insurance.Website, insurance.Taxcode,
                    insurance.Description, Status = insurance.FlagActive, insurance.DealerCode,
                    customers = database.ServiceInsuranceCustomers
                        .Count(customer => customer.OrgId == tenant.OrgId && customer.SerInsuranceId == insurance.Id)
                })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/serinsurances" });
        }).RequireAuthorization();


        // ===== đŸ”´ #1524 `SerInsuranceGet` (LIVE, `BizCarSv.Service.cs:8956`, WS `HTCWSCarSv/WSCarSv.asmx.cs:5477`) =====
        // Nguá»“n `SELECT * INTO #Ser_Insurance FROM Ser_Insurance sin` vá»›i **Bá»N** bá»™ lá»c dáº¡ng DANH SĂCH `|` (`BuildClause`):
        //   `sin.InsNo` Â· `sin.DealerCode` Â· `sin.InsVieName` Â· `sin.Address`.
        // Náº¿u `strIsGetDetail == Active` (TConst.Flag.Active = "1") thĂ¬ tráº£ THĂM báº£ng `Ser_InsuranceCustomer`:
        //   `select cgc.*, cus.CusName, cus.Address, cus.Tel, tg.INSVIENAME, tg.ADDRESS INSADDRESS, tg.TELEPHONE, tg.TAXCODE`
        //   `from Ser_InsuranceCustomer cgc inner join #Ser_Insurance tg ON cgc.InsNo=tg.InsNo and cgc.DealerCode=tg.DealerCode`
        //   `left join ser_customer cus ON cgc.CusID=cus.CusID` lá»c theo `cus.CusID` (strCusIDConditionList).
        // â ï¸ KHĂC `GET /api/insurances` á»Ÿ trĂªn (port WinForm FrmInsuranceCreate/Modify, lá»c `keyword` trĂªn InsNo/InsVieName):
        //   hĂ m nĂ y lá»c theo 4 DANH SĂCH `|` + tráº£ báº£ng con tuá»³ chá»n. ÄĂ¢y lĂ  GAP tháº­t (grep tĂªn = 0 hit).
        // đŸ“Œ Mini: entity `ServiceInsurance` (báº£ng `ServiceInsurances`) lĂ  báº£n port cá»§a `Ser_Insurance`; báº£ng con
        //   `ServiceInsuranceCustomer` (FK `ServiceInsuranceId`) thay cho cáº·p khoĂ¡ `(InsNo, DealerCode)` cá»§a nguá»“n.
        // 3B: hai cĂ¢y nguá»“n (V20 vs V20.2023.Release) â€” thĂ¢n hĂ m md5 KHá»P (4b274485).
        app.MapGet("/api/insurances/get", async (AppDbContext db, ITenantContext t,
            string? insNoList, string? dealerCodeList, string? insVieNameList, string? addressList,
            string? cusIdList, string? isGetDetail) =>
        {
            var qry = db.ServiceInsurances.Where(x => x.OrgId == t.OrgId);
            // BuildClause("and", "sin.<col>", <list>, "@p") â€” má»i bá»™ lá»c Ä‘á»u lĂ  danh sĂ¡ch phĂ¢n tĂ¡ch báº±ng '|'.
            if (!string.IsNullOrWhiteSpace(insNoList))
            {
                var v = insNoList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.InsNo));
            }
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var v = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.DealerCode != null && v.Contains(x.DealerCode));
            }
            if (!string.IsNullOrWhiteSpace(insVieNameList))
            {
                var v = insVieNameList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.InsVieName));
            }
            if (!string.IsNullOrWhiteSpace(addressList))
            {
                var v = addressList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.Address));
            }
            var heads = await qry.OrderBy(x => x.InsNo).Select(x => new
            {
                x.Id, x.InsNo, x.InsVieName, x.InsEngName, x.Address, x.Email, x.Telephone, x.Fax, x.Website,
                x.Taxcode, x.Description, x.Status, x.DealerCode, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            // `strIsGetDetail == TConst.Flag.Active` ("1") â‡’ tráº£ thĂªm báº£ng con.
            var getDetail = string.Equals(isGetDetail, "1", StringComparison.OrdinalIgnoreCase);
            List<object>? customers = null;
            if (getDetail)
            {
                var headIds = heads.Select(h => h.Id).ToList();
                var cq = db.ServiceInsuranceCustomers.Where(c => c.OrgId == t.OrgId && headIds.Contains(c.ServiceInsuranceId));
                if (!string.IsNullOrWhiteSpace(cusIdList))
                {
                    var v = cusIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                    cq = cq.Where(c => v.Contains(c.CusId));
                }
                var crows = await cq.AsNoTracking().ToListAsync();
                // `left join ser_customer cus ON cgc.CusID=cus.CusID` â€” tra CusName/Address/Tel.
                var cusIds = crows.Select(c => c.CusId).Distinct().ToList();
                var cusMap = (await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && cusIds.Contains(c.CusCode))
                    .Select(c => new { c.CusCode, c.CusName, c.Address, c.Tel }).ToListAsync())
                    .GroupBy(c => c.CusCode).ToDictionary(g => g.Key, g => g.First());
                var headMap = heads.ToDictionary(h => h.Id);
                customers = crows.Select(c =>
                {
                    cusMap.TryGetValue(c.CusId, out var cu);
                    headMap.TryGetValue(c.ServiceInsuranceId, out var hd);
                    return (object)new
                    {
                        c.Id, c.ServiceInsuranceId, c.CusId, c.CusName, c.Address, c.Mobile, c.Description,
                        // `cus.CusName, cus.Address, cus.Tel` (left join ser_customer)
                        CusNameFromCustomer = cu?.CusName, AddressFromCustomer = cu?.Address, TelFromCustomer = cu?.Tel,
                        // `tg.INSVIENAME, tg.ADDRESS INSADDRESS, tg.TELEPHONE, tg.TAXCODE` (join #Ser_Insurance)
                        INSVIENAME = hd?.InsVieName, INSADDRESS = hd?.Address, TELEPHONE = hd?.Telephone, TAXCODE = hd?.Taxcode,
                    };
                }).ToList();
            }
            return Results.Ok(new { count = heads.Count, items = heads, customers,
                onlyLiveConfirmed1524 = "#1524: SerInsuranceGet â€” BizCarSv.Service.cs:8956, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:5477",
                detailGatedByFlag = "#1524: bang con Ser_InsuranceCustomer CHI tra khi strIsGetDetail == TConst.Flag.Active (\"1\")",
                twoTreesMatch = "3B: than ham SerInsuranceGet md5 KHOP giua V20 va V20.2023.Release (4b274485)" });
        }).RequireAuthorization();


        app.MapPost("/api/insurances", async (ServiceInsuranceDto request, AppDbContext database, ITenantContext tenant, string? partnerUserCode) =>
        {
            // LUáº¬T 1-3 (ValidateInput): 3 trÆ°á»ng báº¯t buá»™c, giá»¯ nguyĂªn vÄƒn thĂ´ng bĂ¡o form gá»‘c.
            if (string.IsNullOrWhiteSpace(request.InsNo))
                return Results.BadRequest(new { error = "Pháº£i nháº­p vĂ o mĂ£ hĂ£ng báº£o hiá»ƒm" });
            if (string.IsNullOrWhiteSpace(request.InsVieName))
                return Results.BadRequest(new { error = "Pháº£i nháº­p vĂ o tĂªn tiáº¿ng viá»‡t" });
            if (string.IsNullOrWhiteSpace(request.Address))
                return Results.BadRequest(new { error = "Pháº£i nháº­p vĂ o Ä‘á»‹a chá»‰" });

            var insuranceNo = request.InsNo.Trim().ToUpperInvariant();
            var dealerCode = request.DealerCode?.Trim().ToUpperInvariant();   // #1008

            // LUáº¬T 4 (checkInsuranceExist): mĂ£ hĂ£ng BH Ä‘Ă£ tá»“n táº¡i thĂ¬ KHĂ”NG cho táº¡o má»›i.
            // #1008 SUA BUG THAT: nguon checkCreateExistSerIns khoa theo BO DOI (InsNo, DealerCode) â€” port cu
            // khoa InsNo TOAN CUC, khien mot ma hang BH bi chan trung o MOI dai ly thay vi chi trong cung dai ly.
            var alreadyExists = await database.SerInsurances
                .AnyAsync(insurance => insurance.OrgId == tenant.OrgId && insurance.InsNo.ToUpper() == insuranceNo && insurance.DealerCode == dealerCode);
            if (alreadyExists)
                return Results.BadRequest(new { error = "HĂ£ng báº£o hiá»ƒm Ä‘Ă£ tá»“n táº¡i!" });

            // LUáº¬T 5 (gviewPart_ValidateRow): má»—i dĂ²ng khĂ¡ch hĂ ng pháº£i cĂ³ CusId, vĂ  CusId KHĂ”NG trĂ¹ng nhau.
            var customerRows = request.Customers ?? new List<InsuranceCustomerDto>();
            var validationError = ValidateInsuranceCustomerRows(customerRows);
            if (validationError is not null) return Results.BadRequest(new { error = validationError });

            // #1078: SerInsuranceCreate (Service.cs:9308) ghi ca 4 cot nhat ky khi TAO; port cu chi co CreatedAt chung.
            var by1078 = (partnerUserCode ?? "system").Trim(); var now1078 = DateTime.Now;
            var insuranceCompany = new SerInsurance
            {
                OrgId = tenant.OrgId,
                InsNo = insuranceNo,
                InsVieName = request.InsVieName.Trim(),
                InsEngName = request.InsEngName,
                Address = request.Address.Trim(),
                Email = request.Email, Telephone = request.Telephone, Fax = request.Fax,
                Website = request.Website, Taxcode = request.Taxcode, Description = request.Description,
                DealerCode = dealerCode,   // #1008
                CreatedDate = now1078, CreatedBy = by1078, LogLUDateTime = now1078, LogLUBy = by1078,
            };
            database.SerInsurances.Add(insuranceCompany);
            await database.SaveChangesAsync();

            foreach (var customerRow in customerRows)
                database.ServiceInsuranceCustomers.Add(new ServiceInsuranceCustomer
                {
                    OrgId = tenant.OrgId,
                    SerInsuranceId = insuranceCompany.Id,
                    CusId = customerRow.CusId.Trim().ToUpperInvariant(),
                    CusName = customerRow.CusName,
                    Address = customerRow.Address,
                    Mobile = customerRow.Mobile,
                    Description = customerRow.Description
                });
            await database.SaveChangesAsync();

            return Results.Ok(new { insuranceCompany.Id, insuranceCompany.InsNo, insuranceCompany.InsVieName, customers = customerRows.Count });
        }).RequireAuthorization();


        app.MapGet("/api/insurances/{insNo}/customers", async (string insNo, AppDbContext database, ITenantContext tenant) =>
        {
            var insuranceNo = insNo.Trim().ToUpperInvariant();
            var insuranceCompany = await database.SerInsurances
                .FirstOrDefaultAsync(insurance => insurance.OrgId == tenant.OrgId && insurance.InsNo.ToUpper() == insuranceNo);
            if (insuranceCompany is null) return Results.NotFound(new { error = "KhĂ´ng tá»“n táº¡i." });

            var customers = await database.ServiceInsuranceCustomers
                .Where(customer => customer.OrgId == tenant.OrgId && customer.SerInsuranceId == insuranceCompany.Id)
                .Select(customer => new { customer.CusId, customer.CusName, customer.Address, customer.Mobile, customer.Description })
                .ToListAsync();
            // #1514: nguá»“n `Ser_InsuranceGet` (BizCarSv.Service.cs:8956) khi `strIsGetDetail=Active` cháº¡y khá»‘i Detail:
            //   `select cgc.*, cus.CusName, cus.Address, cus.Tel, tg.INSVIENAME, tg.ADDRESS INSADDRESS, tg.TELEPHONE, tg.TAXCODE`
            //   (inner join #Ser_Insurance tg ON cgc.InsNo=tg.InsNo AND cgc.DealerCode=tg.DealerCode;
            //    left join ser_customer cus ON cgc.CusID=cus.CusID).
            //   â‡’ cá»™t ECHO `CusName`/`Address` (tá»« ser_customer, ÄĂˆ lĂªn cá»™t cĂ¹ng tĂªn cá»§a cgc) + `Tel` + 4 cá»™t header
            //     (`INSVIENAME`/`INSADDRESS`/`TELEPHONE`/`TAXCODE`). Port cÅ© bá» sĂ³t toĂ n bá»™ (bĂ i há»c #542/#552).
            var cusIds = customers.Where(x => !string.IsNullOrWhiteSpace(x.CusId)).Select(x => x.CusId).Distinct().ToList();
            var cusMap = (await database.ServiceCustomers.Where(x => x.OrgId == tenant.OrgId && cusIds.Contains(x.CusCode))
                    .Select(x => new { x.CusCode, x.CusName, x.Address, x.Tel }).ToListAsync())
                .GroupBy(x => x.CusCode).ToDictionary(g => g.Key, g => g.First());
            var customersEcho = customers.Select(x =>
            {
                cusMap.TryGetValue(x.CusId, out var cus);
                return new
                {
                    x.CusId,
                    CusName = cus?.CusName ?? x.CusName,   // ECHO Ä‘Ă¨ lĂªn cá»™t cĂ¹ng tĂªn cá»§a cgc (nguá»“n: cus.CusName)
                    Address = cus?.Address ?? x.Address,   // ECHO Ä‘Ă¨ lĂªn cá»™t cĂ¹ng tĂªn cá»§a cgc (nguá»“n: cus.Address)
                    Tel = cus?.Tel,                        // ECHO má»›i (nguá»“n: cus.Tel)
                    x.Mobile, x.Description,
                    INSVIENAME = insuranceCompany.InsVieName,
                    INSADDRESS = insuranceCompany.Address,
                    TELEPHONE = insuranceCompany.Telephone,
                    TAXCODE = insuranceCompany.Taxcode,
                };
            }).ToList();
            return Results.Ok(new { insNo = insuranceCompany.InsNo, count = customersEcho.Count, customers = customersEcho });
        }).RequireAuthorization();


        // ===== Truy váº¥n há»™i viĂªn Hyundai theo Ä‘áº¡i lĂ½ (port 1:1 FrmQuery_LoyaltyMember â€” TCMotor DMSCarSv/Services) =====
        // Nguá»“n: btnQuery_Click â†’ LoyaltyService.Map_QueryDealer_Member_Create(dealerCode, memberNo, phone);
        // tra Crd_Member bĂªn Loyalty (WA_Crd_Member_Get) lá»c MemberNo + PhoneNo + tráº¡ng thĂ¡i "APPROVE".
        app.MapPost("/api/loyalty/member-queries", async (
            QueryLoyaltyMemberDto request,
            AppDbContext database,
            ITenantContext tenant) =>
        {
            // LUáº¬T 1: mĂ£ há»™i viĂªn báº¯t buá»™c.
            if (string.IsNullOrWhiteSpace(request.MemberNo))
                return Results.BadRequest(new { error = "MĂ£ há»™i viĂªn trá»‘ng!" });

            // LUáº¬T 2: sá»‘ Ä‘iá»‡n thoáº¡i báº¯t buá»™c.
            if (string.IsNullOrWhiteSpace(request.PhoneNo))
                return Results.BadRequest(new { error = "Sá»‘ Ä‘iá»‡n thoáº¡i trá»‘ng!" });

            // LUáº¬T 3: form gá»‘c cháº·n táº¡i txtPhone_KeyPress â€” Ă´ Ä‘iá»‡n thoáº¡i CHá»ˆ nháº­n chá»¯ sá»‘.
            // API khĂ´ng cĂ³ sá»± kiá»‡n gĂµ phĂ­m nĂªn pháº£i kiá»ƒm láº¡i á»Ÿ server, náº¿u khĂ´ng sáº½ lá»t dá»¯ liá»‡u báº©n.
            var phoneNo = request.PhoneNo.Trim();
            if (!phoneNo.All(char.IsDigit))
                return Results.BadRequest(new { error = "Sá»‘ Ä‘iá»‡n thoáº¡i chá»‰ Ä‘Æ°á»£c nháº­p chá»¯ sá»‘!" });

            if (string.IsNullOrWhiteSpace(request.DealerCode))
                return Results.BadRequest(new { error = "Cáº§n mĂ£ Ä‘áº¡i lĂ½ (dealerCode)." });

            var memberNo = request.MemberNo.Trim().ToUpperInvariant();
            var dealerCode = request.DealerCode.Trim().ToUpperInvariant();

            // Nguá»“n chá»‰ cháº¥p nháº­n há»™i viĂªn Ä‘Ă£ duyá»‡t (BuidWhereClause(..., "APPROVE")).
            // Báº£n fleet khĂ´ng ná»‘i Ä‘Æ°á»£c Loyalty tháº­t nĂªn Ä‘á»‘i chiáº¿u dá»¯ liá»‡u há»™i viĂªn cá»¥c bá»™.
            var memberExistsLocally = await database.MemberVouchers
                .AnyAsync(voucher => voucher.OrgId == tenant.OrgId && voucher.MemberNo == memberNo);

            // Ghi nháº­n map Äáº¡i lĂ½ â†” Há»™i viĂªn (Map_QueryDealer_Member_Create); truy váº¥n láº¡i thĂ¬ cáº­p nháº­t báº£n cÅ©.
            var existingQuery = await database.DealerMemberQueries.FirstOrDefaultAsync(query =>
                query.OrgId == tenant.OrgId && query.DealerCode == dealerCode && query.MemberNo == memberNo);
            if (existingQuery is null)
            {
                existingQuery = new DealerMemberQuery { OrgId = tenant.OrgId, DealerCode = dealerCode, MemberNo = memberNo };
                database.DealerMemberQueries.Add(existingQuery);
            }
            existingQuery.PhoneNo = phoneNo;
            existingQuery.CardNo = request.CardNo;
            existingQuery.MemberStatus = "APPROVE";
            existingQuery.QueriedAt = DateTime.Now;

            await database.SaveChangesAsync();
            return Results.Ok(new
            {
                existingQuery.DealerCode,
                existingQuery.MemberNo,
                existingQuery.PhoneNo,
                existingQuery.CardNo,
                foundInLoyalty = memberExistsLocally,
                message = "Truy váº¥n thĂ nh cĂ´ng!"   // Ä‘Ăºng thĂ´ng bĂ¡o form gá»‘c
            });
        }).RequireAuthorization();


        app.MapGet("/api/loyalty/member-queries", async (
            AppDbContext database, ITenantContext tenant, string? dealerCode, string? memberNo) =>
        {
            var memberQueries = database.DealerMemberQueries.Where(query => query.OrgId == tenant.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
                memberQueries = memberQueries.Where(query => query.DealerCode == dealerCode.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(memberNo))
                memberQueries = memberQueries.Where(query => query.MemberNo == memberNo.Trim().ToUpperInvariant());

            var items = await memberQueries.OrderByDescending(query => query.QueriedAt)
                .Select(query => new { query.DealerCode, query.MemberNo, query.PhoneNo, query.CardNo, query.MemberStatus, query.QueriedAt })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== Lá»‹ch sá»­ thá»i gian GXDK / dá»± kiáº¿n giao xe (port 1:1 FrmHistoryGXDK â€” TCMotor DMSCarSv/Services) =====
        // Nguá»“n: Ser_Ro_PlanedDeliveryDate_HisGet / _HisDelete (báº£ng Ser_Ro_PlanedDeliveryDate_His).
        // Má»—i láº§n Ä‘á»•i ngĂ y dá»± kiáº¿n giao â†’ ghi 1 dĂ²ng lá»‹ch sá»­; dĂ²ng má»›i nháº¥t mang FlagCurrent="1".
        app.MapGet("/api/gxdk", async (
            AppDbContext database,
            ITenantContext tenant,
            string? roNo,
            string? plateNo,
            string? cusName,
            DateTime? fromDate,
            DateTime? toDate) =>
        {
            var historyQuery = database.RoDeliveryDateHistories.Where(history => history.OrgId == tenant.OrgId);

            // Nguá»“n: txtRONo.Text.Replace("BG-","") â€” bá» tiá»n tá»‘ sá»‘ bĂ¡o giĂ¡ trÆ°á»›c khi khá»›p sá»‘ LSC.
            if (!string.IsNullOrWhiteSpace(roNo))
            {
                var searchRoNo = roNo.Trim().ToUpperInvariant().Replace("BG-", "").Trim();
                historyQuery = historyQuery.Where(history => history.RoNo.Contains(searchRoNo));
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var searchPlateNo = plateNo.Trim().ToUpperInvariant();
                historyQuery = historyQuery.Where(history => (history.PlateNo ?? "").ToUpper().Contains(searchPlateNo));
            }
            if (!string.IsNullOrWhiteSpace(cusName))
                historyQuery = historyQuery.Where(history => (history.CusName ?? "").Contains(cusName.Trim()));
            // Khoáº£ng thá»i gian GXDK (txtPlanedDeliveryDateFrom / txPlanedDeliveryDateTo)
            if (fromDate.HasValue) historyQuery = historyQuery.Where(history => history.PlanedDeliveryDate >= fromDate.Value);
            if (toDate.HasValue) historyQuery = historyQuery.Where(history => history.PlanedDeliveryDate <= toDate.Value);

            var historyRows = await historyQuery
                .OrderByDescending(history => history.PlanedDeliveryDate)
                .Select(history => new
                {
                    history.Id, history.RoNo, history.PlateNo, history.CusName,
                    history.PlanedDeliveryDate, history.Remark, history.FlagCurrent,
                    isLatest = history.FlagCurrent == "1"   // báº£n má»›i nháº¥t â†’ UI nĂªn khoĂ¡ nĂºt xoĂ¡
                })
                .ToListAsync();

            return Results.Ok(new { count = historyRows.Count, items = historyRows });
        }).RequireAuthorization();


        // Ghi nháº­n 1 láº§n Ä‘á»•i thá»i gian GXDK: báº£n cÅ© bá»‹ háº¡ FlagCurrent="0", báº£n má»›i thĂ nh "1".
        app.MapPost("/api/gxdk", async (DeliveryDateHistoryDto request, AppDbContext database, ITenantContext tenant) =>
        {
            if (string.IsNullOrWhiteSpace(request.RoNo))
                return Results.BadRequest(new { error = "Cáº§n sá»‘ lá»‡nh sá»­a chá»¯a (roNo)." });

            var repairOrderNo = request.RoNo.Trim().ToUpperInvariant().Replace("BG-", "").Trim();
            var repairOrder = await database.RepairOrders
                .FirstOrDefaultAsync(order => order.OrgId == tenant.OrgId && order.RONo == repairOrderNo);
            if (repairOrder is null)
                return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y RO {repairOrderNo}." });
            // #916 Â§12: nguá»“n Ser_RO_UpdatePlanedDeliveryDate (BizCarSv.Service01.cs:15137) cĂ³ 2 guard port cÅ© THIáº¾U:
            if (repairOrder.Status == "Finished")
                return Results.BadRequest(new { error = "Ser_RO_UpdatePlanedDeliveryDate_InvalidStatus", detail = "RO Ä‘Ă£ hoĂ n thĂ nh (Finished), khĂ´ng Ä‘Æ°á»£c Ä‘á»•i ngĂ y giao dá»± kiáº¿n." });
            if (repairOrder.PlanedDeliveryDate.HasValue
                && repairOrder.PlanedDeliveryDate.Value.ToString("yyyy-MM-dd HH:mm") == request.PlanedDeliveryDate.ToString("yyyy-MM-dd HH:mm"))
                return Results.BadRequest(new { error = "Ser_RO_UpdatePlanedDeliveryDate_EqualPlanedDeliveryDateOld", detail = "NgĂ y giao dá»± kiáº¿n má»›i trĂ¹ng ngĂ y cÅ©." });

            // Háº¡ cá» má»i báº£n lá»‹ch sá»­ trÆ°á»›c Ä‘Ă³ cá»§a RO nĂ y (chá»‰ Ä‘Æ°á»£c tá»“n táº¡i DUY NHáº¤T 1 báº£n FlagCurrent="1").
            var previousHistories = await database.RoDeliveryDateHistories
                .Where(history => history.OrgId == tenant.OrgId
                               && history.RepairOrderId == repairOrder.Id
                               && history.FlagCurrent == "1")
                .ToListAsync();
            foreach (var previousHistory in previousHistories) previousHistory.FlagCurrent = "0";

            var newHistory = new RoDeliveryDateHistory
            {
                OrgId = tenant.OrgId,
                RepairOrderId = repairOrder.Id,
                RoNo = repairOrder.RONo,
                PlateNo = request.PlateNo ?? repairOrder.LicensePlate,
                CusName = request.CusName ?? repairOrder.CusName,
                PlanedDeliveryDate = request.PlanedDeliveryDate,
                Remark = request.Remark,
                FlagCurrent = "1"
            };
            database.RoDeliveryDateHistories.Add(newHistory);

            // Äá»“ng bá»™ luĂ´n ngĂ y dá»± kiáº¿n giao trĂªn chĂ­nh lá»‡nh sá»­a chá»¯a.
            repairOrder.PlanedDeliveryDate = request.PlanedDeliveryDate;

            await database.SaveChangesAsync();
            return Results.Ok(new { newHistory.Id, newHistory.RoNo, newHistory.PlanedDeliveryDate, newHistory.FlagCurrent });
        }).RequireAuthorization();


        // XoĂ¡ 1 dĂ²ng lá»‹ch sá»­ â€” đŸ”´ GUARD Gá»C: cáº¥m xoĂ¡ báº£n má»›i nháº¥t (FlagCurrent="1").
        app.MapDelete("/api/gxdk/{historyId:long}", async (long historyId, AppDbContext database, ITenantContext tenant) =>
        {
            var history = await database.RoDeliveryDateHistories
                .FirstOrDefaultAsync(row => row.OrgId == tenant.OrgId && row.Id == historyId);
            if (history is null) return Results.NotFound(new { error = "KhĂ´ng tá»“n táº¡i." });

            // Nguá»“n btnDel_Click: chá»‰ xoĂ¡ khi FLAGCURRENT == "0"; ngÆ°á»£c láº¡i bĂ¡o lá»—i vĂ  KHĂ”NG xoĂ¡.
            if (history.FlagCurrent != "0")
                return Results.BadRequest(new { error = "KhĂ´ng Ä‘Æ°á»£c xĂ³a Thá»i gian GXDK má»›i nháº¥t." });

            database.RoDeliveryDateHistories.Remove(history);
            await database.SaveChangesAsync();
            return Results.Ok(new { deleted = historyId });
        }).RequireAuthorization();


        // ===== Voucher Ä‘iá»ƒm há»™i viĂªn Ă¡p vĂ o LSC (port 1:1 FrmMember_Voucher â€” TCMotor DMSCarSv/Services) =====
        // Nguá»“n: LoyaltyService.WA_OSCarSv_Crd_MemberVoucher_Get(memberNo) + serROService.Ser_RO_UpdateMemberVoucher.
        // ===== đŸ”´ #463 TRA THáºº Há»˜I VIĂN â€” `LoyaltyService.Crd_Card_Get` (`LoyaltyService.cs:103`) =====
        // TRACE: `Views/Services/FrmQuotation.cs` â†’ `loyaltyService.Crd_Card_Get(cardNo, memberNo, "*", "*")`.
        //   â ï¸ **KHĂ”NG Ä‘i qua WS/biz cá»§a DMSCarSv**: gá»i tháº³ng REST sang há»‡ Loyalty
        //   `Loyalty_URL + "CrdCard/WA_OSCarSv_Crd_Card_Get"` â‡’ grep trong `TERP.BizCarSv` ra **0 dĂ²ng**;
        //   ai chá»‰ tra biz sáº½ káº¿t luáº­n nháº§m "mĂ n nĂ y khĂ´ng cĂ³ nguá»“n".
        //
        // đŸ”´ **Äáº I LĂ `V3601` Bá» LOáº I Ă‚M THáº¦M**: `if (!SystemGlobal.strDealerCode.Equals("V3601"))` má»›i gá»i API.
        //   Vá»›i Ä‘áº¡i lĂ½ Ä‘Ă³, `objReturn` giá»¯ nguyĂªn Ä‘á»‘i tÆ°á»£ng Rá»–NG â‡’ mĂ n hiá»‡n **khĂ´ng tháº», khĂ´ng khuyáº¿n mĂ£i**,
        //   **khĂ´ng thĂ´ng bĂ¡o gĂ¬**. NhĂ¢n viĂªn sáº½ tÆ°á»Ÿng khĂ¡ch chÆ°a lĂ  há»™i viĂªn. Cá» `dealerExcludedSilently`.
        //   đŸ“Œ CĂ¹ng mĂ£ `V3601` Ä‘Ă£ tháº¥y á»Ÿ danh sĂ¡ch cháº·n Ä‘Äƒng nháº­p (#318/#455) â€” má»™t Ä‘áº¡i lĂ½ bá»‹ vĂ´ hiá»‡u nhiá»u nÆ¡i.
        // đŸ”´ **XIN Cá»˜T Láºº = KHĂ”NG CĂ“ Dá»® LIá»†U**: báº£ng chá»‰ Ä‘Æ°á»£c náº¡p khi `strGetCrd_Card.Equals("*")` /
        //   `strGetPromotion.Equals("*")`. Truyá»n danh sĂ¡ch cá»™t cá»¥ thá»ƒ thĂ¬ nguá»“n váº«n `Tables.Add` má»™t
        //   `DataTable` **rá»—ng** â‡’ Ä‘Ăºng hĂ¬nh dáº¡ng, sai ná»™i dung, khĂ´ng lá»—i. Cá» `onlyStarReturnsRows`.
        // â ï¸ Bá»™ lá»c (`Crd_Card_Get_BuidWhereClause` â€” nguá»“n viáº¿t THIáº¾U chá»¯ "l": **Buid**, giá»¯ nguyĂªn khi tra cá»©u):
        //   `Crd_Member.MemberNo = @memberNo` Â· `Crd_Member.**MemberStatus** = "APPROVE"` Â· `Crd_Card.CardNo = @cardNo`.
        //   â ï¸ "APPROVE" lĂ  tráº¡ng thĂ¡i **Há»˜I VIĂN**, KHĂ”NG pháº£i tráº¡ng thĂ¡i THáºº (`Crd_Card.CardStatus`) â€” hai cá»™t
        //     khĂ¡c nhau, ráº¥t dá»… port nháº§m sang lá»c tháº».
        // â ï¸ `Ft_RecordCount = "123456000"` â€” con sá»‘ "vĂ´ háº¡n" gĂµ tay, khĂ´ng pháº£i giá»›i háº¡n nghiá»‡p vá»¥.
        // â ï¸ Káº¿t quáº£ lĂ  **HAI báº£ng**: `Crd_Card` vĂ  `Crd_DealUsePromotionDtl`; báº£ng thá»© hai luĂ´n Ä‘Æ°á»£c thĂªm vĂ o
        //   dataset ká»ƒ cáº£ khi rá»—ng â‡’ Ä‘áº¿m sá»‘ báº£ng khĂ´ng nĂ³i lĂªn cĂ³ dá»¯ liá»‡u hay khĂ´ng.
        app.MapGet("/api/loyalty/cards", async (AppDbContext db, ITenantContext t,
            string? cardNo, string? memberNo, string? getCard, string? getPromotion, string? dealerCode) =>
        {
            // Äáº¡i lĂ½ bá»‹ loáº¡i Ă¢m tháº§m á»Ÿ nguá»“n â€” port giá»¯ hĂ nh vi nhÆ°ng NĂ“I RA.
            if (string.Equals(dealerCode?.Trim(), "V3601", StringComparison.OrdinalIgnoreCase))
                return Results.Ok(new
                {
                    count = 0, items = Array.Empty<object>(), promotions = Array.Empty<object>(),
                    dealerExcludedSilently = true,
                    note = "Nguá»“n KHĂ”NG gá»i API Loyalty cho Ä‘áº¡i lĂ½ V3601 vĂ  tráº£ dataset rá»—ng, khĂ´ng bĂ¡o lá»—i.",
                });

            var wantCard = (getCard ?? "*").Trim();
            var wantPromotion = (getPromotion ?? "*").Trim();

            var qy = db.LoyaltyCards.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(memberNo)) qy = qy.Where(x => x.MemberNo == memberNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(cardNo)) qy = qy.Where(x => x.CardNo == cardNo!.Trim().ToUpperInvariant());

            var rows = wantCard == "*"
                ? await qy.OrderBy(x => x.CardNo).Select(x => new
                  {
                      x.CardNo, x.MemberNo, x.NetworkID, x.RankPolicyCode,
                      x.CardTypeUse, x.CardTypeInit, x.CardTypeUsePrev, x.CardNoPrev, x.CardStatus,
                      x.EffDateStart, x.EffDateEnd, x.CardActiveDate,
                      x.PointTotal, x.PointBlock, x.PointAvail,
                      x.AmountTotal, x.AmountBlock, x.AmountAvail,
                      x.QtyVisitTotal, x.QtyVisitBlock, x.QtyVisitAvail,
                      x.PointBonus, x.PointCardRank, x.TotalAmountPeriod,
                      x.FlagExceptionally, x.DLCodeExceptionally, x.Remark,
                  }).ToListAsync()
                : null;

            return Results.Ok(new
            {
                count = rows?.Count ?? 0,
                items = (object?)rows ?? Array.Empty<object>(),
                promotions = Array.Empty<object>(),   // Crd_DealUsePromotionDtl â€” chÆ°a cĂ³ nguá»“n dá»¯ liá»‡u cá»¥c bá»™
                onlyStarReturnsRows = wantCard != "*" || wantPromotion != "*",
                memberStatusFilter = "APPROVE",
                memberStatusIsMemberNotCard = true,
                recordCountMagicNumber = "123456000",
                dealerExcludedSilently = false,
            });
        }).RequireAuthorization();


        app.MapPost("/api/loyalty/cards", async (LoyaltyCardDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CardNo) || string.IsNullOrWhiteSpace(dto.MemberNo))
                return Results.BadRequest(new { error = "Cáº§n CardNo vĂ  MemberNo." });
            var no = dto.CardNo.Trim().ToUpperInvariant();
            var mem = dto.MemberNo.Trim().ToUpperInvariant();
            var c = await db.LoyaltyCards.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CardNo == no);
            if (c is null) { c = new LoyaltyCard { OrgId = t.OrgId, CardNo = no }; db.LoyaltyCards.Add(c); }
            c.MemberNo = mem;
            c.NetworkID = dto.NetworkID; c.RankPolicyCode = dto.RankPolicyCode;
            c.CardTypeUse = dto.CardTypeUse; c.CardTypeInit = dto.CardTypeInit;
            c.CardTypeUsePrev = dto.CardTypeUsePrev; c.CardNoPrev = dto.CardNoPrev;
            c.CardStatus = dto.CardStatus;
            c.EffDateStart = dto.EffDateStart; c.EffDateEnd = dto.EffDateEnd; c.CardActiveDate = dto.CardActiveDate;
            c.PointTotal = dto.PointTotal; c.PointBlock = dto.PointBlock; c.PointAvail = dto.PointAvail;
            c.AmountTotal = dto.AmountTotal; c.AmountBlock = dto.AmountBlock; c.AmountAvail = dto.AmountAvail;
            c.QtyVisitTotal = dto.QtyVisitTotal; c.QtyVisitBlock = dto.QtyVisitBlock; c.QtyVisitAvail = dto.QtyVisitAvail;
            c.PointBonus = dto.PointBonus; c.PointCardRank = dto.PointCardRank;
            c.TotalAmountPeriod = dto.TotalAmountPeriod;
            c.FlagExceptionally = dto.FlagExceptionally; c.DLCodeExceptionally = dto.DLCodeExceptionally;
            c.Remark = dto.Remark;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.CardNo, c.MemberNo, c.CardTypeUse, c.CardStatus, c.PointAvail });
        }).RequireAuthorization();
    }
}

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
    internal static void MapLegacyPart08(this WebApplication app)
    {

        // ===== đŸ”´ #1517 `Ser_Mst_Service_Get` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:2549`) â€” DANH Má»¤C Dá»CH Vá»¤ PHĂ‚N TRANG =====
        // Nguá»“n `BizCarSv.Service.cs:966` â€” KHĂC `_New20210618` (#902, Ä‘Ă£ port á»Ÿ `/api/serviceitems/search-full`):
        //   hĂ m nĂ y lĂ  báº£n CÅ¨, lá»c theo `t.SerID` (list `|`) Â· `t.DealerCode` (list `|`) Â· `t.SerCode` **LIKE** Â·
        //   `t.SerName` **LIKE** Â· `t.IsActive` (list `|`), phĂ¢n trang `Row_Number() over (order by t.SerID desc)`
        //   cáº¯t theo `MyRowIdx` [start+1 .. start+count], tráº£ 2 báº£ng: `Ser_Service_Summary` (Count) + `Ser_Mst_Service`.
        //   Má»—i dĂ²ng kĂ¨m `isnull(mcsf.Factor, mct.CusFactor) Factor` tá»« left join `Ser_Mst_CusServiceFactor`
        //   (theo CusTypeID+SerID+DealerCode) vĂ  `Ser_Mst_CustomerType` (theo CusTypeID+DealerCode).
        // đŸ”´ HĂ€NG khĂ¡c GIĂ TRá»: `strIsActiveList = strIsActiveList.ToUpper().Replace("TRUE","1").Replace("FALSE","0")`
        //   â€” nguá»“n tá»± Ä‘á»•i TRUE/FALSE thĂ nh 1/0 TRÆ¯á»C khi build clause â‡’ GIá»® NGUYĂN hĂ nh vi nĂ y.
        // đŸ”´ `if (string.IsNullOrEmpty(strCusTypeID)) strCusTypeID = "null";` rá»“i bake vĂ o `ON mcsf.CusTypeID = @CusTypeID`
        //   â‡’ khi rá»—ng, SQL thĂ nh `= null` (literal, KHĂ”NG pháº£i IS NULL) â‡’ join KHĂ”NG bao giá» khá»›p (dead-join, há» #887/#889).
        //   Mini: khi cusTypeId rá»—ng thĂ¬ KHĂ”NG join (Factor = null) â€” tÆ°Æ¡ng Ä‘Æ°Æ¡ng káº¿t quáº£ dead-join, khĂ´ng bake SQL.
        // đŸ“Œ MiniHTC chÆ°a cĂ³ cá»™t `SerID` riĂªng (bĂ i há»c #30072): dĂ¹ng `SerCode` lĂ m khoĂ¡ dá»‹ch vá»¥, `Id` lĂ m thá»© tá»±
        //   (tÆ°Æ¡ng Ä‘Æ°Æ¡ng `order by t.SerID desc`). `CusServiceFactor.SerID` cá»§a Mini lÆ°u `SerCode` (xem #902).
        app.MapGet("/api/serviceitems/get", async (AppDbContext db, ITenantContext t,
            string? serIdList, string? dealerCodeList, string? serCodePattern, string? serNamePattern,
            string? cusTypeId, string? isActiveList, int? resultRecordStart, int? resultRecordCount) =>
        {
            var qry = db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(serIdList))
            {
                var ids = serIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => ids.Contains(x.SerCode));
            }
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var dlrs = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.DealerCode != null && dlrs.Contains(x.DealerCode));
            }
            if (!string.IsNullOrWhiteSpace(serCodePattern)) qry = qry.Where(x => x.SerCode.Contains(serCodePattern!));
            if (!string.IsNullOrWhiteSpace(serNamePattern)) qry = qry.Where(x => x.SerName != null && x.SerName.Contains(serNamePattern!));
            // HĂ€NG khĂ¡c GIĂ TRá»: nguá»“n Ä‘á»•i TRUE/FALSE -> 1/0 trÆ°á»›c khi lá»c IsActive.
            if (!string.IsNullOrWhiteSpace(isActiveList))
            {
                var act = isActiveList!.ToUpper().Replace("TRUE", "1").Replace("FALSE", "0")
                    .Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => act.Contains(x.FlagActive));
            }

            var total = await qry.CountAsync();
            var start = resultRecordStart ?? 0;
            var count = resultRecordCount is > 0 ? resultRecordCount!.Value : 100;
            var page = await qry.OrderByDescending(x => x.Id).Skip(start).Take(count).AsNoTracking().ToListAsync();

            // Factor: isnull(mcsf.Factor, mct.CusFactor). Nguá»“n dead-join khi CusTypeID rá»—ng â‡’ Mini bá» join (Factor null).
            Dictionary<string, decimal?> factorBySer = new();
            if (!string.IsNullOrWhiteSpace(cusTypeId))
            {
                var serCodes = page.Select(x => x.SerCode).ToList();
                var csf = await db.CusServiceFactors.Where(x => x.OrgId == t.OrgId && x.CusTypeID == cusTypeId && serCodes.Contains(x.SerID)).AsNoTracking().ToListAsync();
                var ct = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusTypeCode == cusTypeId);
                foreach (var s in page)
                    factorBySer[s.SerCode] = csf.FirstOrDefault(x => x.SerID == s.SerCode)?.Factor ?? ct?.CusFactor;
            }

            return Results.Ok(new
            {
                summary = new { myCount = total },
                start, count = page.Count,
                items = page.Select(s => new { s.SerCode, s.SerName, s.Cost, s.Price, s.Model, s.Vat, s.Note, s.FlagActive,
                    s.DealerCode, s.SerTypeID, s.StdManHour, s.Status, s.FlagWarranty,
                    s.CreatedDate, s.CreatedBy, s.LogLUDateTime, s.LogLUBy, s.CreatedAt,
                    factor = factorBySer.TryGetValue(s.SerCode, out var f) ? f : (decimal?)null }),
                onlyLiveConfirmed1517 = "#1517: Ser_Mst_Service_Get â€” BizCarSv.Service.cs:966, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:2549",
                isActiveTrueFalseRewrite = "HANG khac GIA TRI: nguon strIsActiveList.ToUpper().Replace(TRUE,1).Replace(FALSE,0) truoc khi build clause â€” Mini giu nguyen",
                cusTypeIdEmptyIsDeadJoin = "nguon: if rong strCusTypeID = chuoi 'null' roi bake vao ON mcsf.CusTypeID = @CusTypeID => '= null' literal (khong phai IS NULL) => join khong bao gio khop (ho #887/#889). Mini: cusTypeId rong => khong join, Factor = null",
                echoAllColumnsFromStar = "#1517: nguon SELECT t.* => moi cot Ser_Mst_Service phai co o GET (bai hoc #539)",
            });
        }).RequireAuthorization();

        app.MapPost("/api/serviceitems", async (ServiceItemDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SerCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ dá»‹ch vá»¥." });
            if (string.IsNullOrWhiteSpace(dto.SerName)) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn dá»‹ch vá»¥." });
            // ===== đŸ”´ #252 txtMaDV â€” Má»˜T tĂªn control, HAI nghÄ©a á»Ÿ hai mĂ n =====
            // `Views/Services/FrmServices.cs:409` vĂ  `:645` kiá»ƒm `this.regex.IsMatch(txtMaDV.Text)`
            //   â‡’ á»Ÿ mĂ n nĂ y `txtMaDV` bind vĂ o **`SerCode`** (mĂ£ Dá»CH Vá»¤) â€” xem :169, :227, :281.
            // â ï¸ ThĂ´ng Ä‘iá»‡p cá»§a nguá»“n á»Ÿ Ä‘Ă¢y lĂ  `MSG_WARNING_KEYSPE_PARTCODE` = "MĂ£ **phá»¥ tĂ¹ng** khĂ´ng Ä‘Æ°á»£c phĂ©p
            //    chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t" â€” **SAI nghÄ©a** (chĂ©p tá»« mĂ n phá»¥ tĂ¹ng), nhÆ°ng Ä‘Ă¢y lĂ  1:1 nĂªn GIá»® NGUYĂN.
            if (HasSpecialChar(dto.SerCode.Trim()))
                return Results.BadRequest(new { error = "MĂ£ phá»¥ tĂ¹ng khĂ´ng Ä‘Æ°á»£c phĂ©p chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t" });
            if (dto.Price < 0 || dto.Cost < 0 || dto.Vat < 0) return Results.BadRequest(new { error = "GiĂ¡/vá»‘n/VAT khĂ´ng há»£p lá»‡." });
            var code = dto.SerCode.Trim().ToUpperInvariant();

            var ex = await db.ServiceItemMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SerCode == code);

            // ===== đŸ”´ #297 LUáº¬T GHI ÄĂˆ Tá»ª DANH Má»¤C CĂ”NG Báº¢O HĂ€NH Cá»¦A HĂƒNG â€” CHá»ˆ ĂP Dá»¤NG KHI Táº O Má»I =====
            // Nguá»“n `Ser_Mst_Service_Create` (`BizCarSv.Service.cs`), chĂº thĂ­ch **cá»§a chĂ­nh tĂ¡c giáº£**:
            //   *"Táº¡o má»›i náº¿u mĂ£ CV trĂ¹ng má»›i mĂ£ CV báº£o hĂ nh cá»§a HTV thĂ¬ láº¥y tá»« master CV báº£o hĂ ng xuá»‘ng,
            //     Äáº¡i lĂ½ ko dc táº¡o má»›i"*
            // â‡’ náº¿u `SerCode` trĂ¹ng má»™t cĂ´ng báº£o hĂ nh **Ä‘ang hiá»‡u lá»±c** trong `Ser_MST_ROWarrantyWork` thĂ¬ **Má»ŒI**
            //   trÆ°á»ng ngÆ°á»i dĂ¹ng nháº­p bá»‹ **GHI ÄĂˆ** báº±ng giĂ¡ trá»‹ cá»§a danh má»¥c hĂ£ng, kĂ¨m `SerTypeID = "1"` vĂ 
            //   `FlagWarranty` báº­t. NgÆ°á»i dĂ¹ng nháº­p gĂ¬ cÅ©ng khĂ´ng cĂ³ tĂ¡c dá»¥ng â€” Ä‘Ă¢y lĂ  **dá»¯ liá»‡u cá»§a HĂƒNG**.
            // â ï¸ Ănh xáº¡ cá»™t: `ROWWorkName`â†’SerName Â· `RateHour`â†’StdManHour Â· `RatePrice`â†’Cost Â· `Price`â†’Price Â·
            //   `VAT`â†’Vat Â· `Model`â†’Model Â· `Remark`â†’Note. `FlagWarranty` máº·c Ä‘á»‹nh Táº®T, chá»‰ báº­t á»Ÿ nhĂ¡nh nĂ y.
            // đŸ”´ #1032 Sá»¬A GAP: `Ser_Mst_Service_Update` (`BizCarSv.Service.cs:1823`, endpoint dĂ¹ng chung nĂ y CÅ¨NG
            //   Ä‘á»©ng cho Update vĂ¬ Mini khĂ´ng cĂ³ route Update riĂªng) KHĂ”NG há» tra `Ser_MST_ROWarrantyWork` â€” Update
            //   ghi THáº²NG giĂ¡ trá»‹ client gá»­i, khĂ´ng override. Port cÅ© Ă¡p override cho Cáº¢ HAI nhĂ¡nh (create láº«n update)
            //   â‡’ sá»­a má»™t dá»‹ch vá»¥ trĂ¹ng mĂ£ cĂ´ng báº£o hĂ nh thĂ¬ input bá»‹ ghi Ä‘Ă¨ Ă¢m tháº§m má»—i láº§n sá»­a, nguá»“n khĂ´ng váº­y.
            //   Thu háº¹p: chá»‰ tra/Ă¡p override khi Táº O Má»I (`ex is null`), Ä‘Ăºng pháº¡m vi nguá»“n.
            var ww = ex is null
                ? await db.WarrantyWorkMsts.FirstOrDefaultAsync(w => w.OrgId == t.OrgId
                    && w.ROWWorkCode == code && w.FlagActive == "1")
                : null;

            var serName = dto.SerName; var cost = dto.Cost; var price = dto.Price;
            var vat = dto.Vat; var model = dto.Model; var note = dto.Note;
            var serTypeId = dto.SerTypeID; var stdManHour = dto.StdManHour;
            var flagWarranty = "0";                       // nguá»“n: Constants.Flag.Inactive
            if (ww is not null)
            {
                serName = ww.ROWWorkName; serTypeId = "1";
                stdManHour = ww.RateHour; cost = ww.RatePrice; price = ww.Price;
                vat = ww.VAT; model = ww.ModelCode; note = ww.Remark;
                flagWarranty = "1";                       // Constants.Flag.Active
            }

            if (ex is not null)
            {
                ex.SerName = serName; ex.Cost = cost; ex.Price = price; ex.Model = model; ex.Vat = vat; ex.Note = note; ex.FlagActive = "1";
                ex.DealerCode = dto.DealerCode?.Trim().ToUpperInvariant();
                // Nguá»“n ghi **DBNull khi rá»—ng** cho SerTypeID, khĂ´ng ghi chuá»—i rá»—ng.
                ex.SerTypeID = string.IsNullOrWhiteSpace(serTypeId) ? null : serTypeId;
                ex.StdManHour = stdManHour; ex.Factor = dto.Factor;
                ex.Status = dto.Status;
                // #1032: Update nguá»“n KHĂ”NG Ä‘á»¥ng FlagWarranty â€” giá»¯ nguyĂªn giĂ¡ trá»‹ cÅ©, khĂ´ng reset vá» "0".
                // #1130 Â§12: `Ser_Mst_Service_Update` (cĂ³ strIsActive) LUĂ”N ghi LogLUDateTime/LogLUBy â€” entity
                // chÆ°a tá»«ng cĂ³ cá»™t, nhĂ¡nh Sá»¬A-QUA-UPSERT bá» sĂ³t hoĂ n toĂ n.
                ex.LogLUDateTime = DateTime.Now; ex.LogLUBy = (partnerUserCode ?? "system").Trim();
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.SerCode, updated = true, fromWarrantyWork = false });
            }
            var by1130 = (partnerUserCode ?? "system").Trim(); var now1130 = DateTime.Now;
            var r = new ServiceItemMst
            {
                OrgId = t.OrgId, SerCode = code, SerName = serName, Cost = cost, Price = price,
                Model = model, Vat = vat, Note = note, FlagActive = "1",
                DealerCode = dto.DealerCode?.Trim().ToUpperInvariant(),
                SerTypeID = string.IsNullOrWhiteSpace(serTypeId) ? null : serTypeId,
                StdManHour = stdManHour, Factor = dto.Factor, Status = dto.Status, FlagWarranty = flagWarranty,
                // #1130 Â§12: Ser_Mst_Service_Create ghi Ä‘á»§ 4 cá»™t nháº­t kĂ½ lĂºc táº¡o.
                CreatedDate = now1130, CreatedBy = by1130, LogLUDateTime = now1130, LogLUBy = by1130,
            };
            db.ServiceItemMsts.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.SerCode, updated = false, fromWarrantyWork = ww is not null,
                note = ww is not null ? "MĂ£ trĂ¹ng cĂ´ng báº£o hĂ nh cá»§a hĂ£ng â€” toĂ n bá»™ thĂ´ng tin láº¥y tá»« danh má»¥c hĂ£ng." : null });
        }).RequireAuthorization();


        app.MapPost("/api/serviceitems/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.ServiceItemMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.SerCode == code);
            if (x is null) return Results.NotFound(new { code });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            // #1130: toggle = gá»i Ser_Mst_Service_Update Ä‘á»•i strIsActive â€” hĂ m nguá»“n luĂ´n ghi 2 cá»™t nháº­t kĂ½.
            x.LogLUDateTime = DateTime.Now; x.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { x.SerCode, flagActive = x.FlagActive });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #944 `Ser_Mst_Service_Delete` (LIVE, `BizCarSv.Service.cs:1613-1814`) â€” ÄĂƒ PHĂ‚N TĂCH á» #825 NHÆ¯NG CHÆ¯A Tá»ªNG PORT =====
        // #825 Ä‘Ă£ Ä‘á»c trá»n hĂ m vĂ  xĂ¡c Ä‘á»‹nh Ä‘Ă¢y lĂ  **"guard im láº·ng"**: hĂ m CĂ“ tra tham chiáº¿u tháº­t (`Ser_ROServiceItems`
        // vĂ  `Ser_ServicePackageServiceItems`) trÆ°á»›c khi xoĂ¡, nhÆ°ng náº¿u CĂ“ dĂ²ng tham chiáº¿u thĂ¬ chá»‰ Ă‚M THáº¦M KHĂ”NG XOĂ â€”
        // khĂ´ng `Raise`, khĂ´ng tráº£ mĂ£ lá»—i, khĂ´ng bĂ¡o gĂ¬. NgÆ°á»i dĂ¹ng báº¥m XoĂ¡ tÆ°á»Ÿng Ä‘Ă£ xong, má»Ÿ láº¡i váº«n cĂ²n.
        // PhĂ¢n tĂ­ch Ä‘Ă£ xong nhÆ°ng CHÆ¯A CĂ“ endpoint nĂ o tháº­t sá»± port hĂ nh vi nĂ y â€” vĂ¡ ngay bĂ¢y giá».
        // đŸ”´đŸ”´ **Cá» Ă PORT Tá»T HÆ N NGUá»’N á» Má»˜T ÄIá»‚M**: giá»¯ Ä‘Ăºng LOGIC cháº·n (khĂ´ng xoĂ¡ khi cĂ²n tham chiáº¿u), nhÆ°ng tráº£
        // vá» **rĂµ rĂ ng** `blocked=true` + sá»‘ dĂ²ng tham chiáº¿u thay vĂ¬ im láº·ng â€” trĂ¡nh láº·p láº¡i Ä‘Ăºng cĂ¡i báº«y UX mĂ  #825
        // vá»«a váº¡ch ra (ngÆ°á»i dĂ¹ng khĂ´ng biáº¿t vĂ¬ sao "xoĂ¡" khĂ´ng cĂ³ tĂ¡c dá»¥ng).
        app.MapDelete("/api/serviceitems/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.ServiceItemMsts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.SerCode == code);
            if (x is null) return Results.NotFound(new { code });
            var roRefs = await db.RoServiceItems.CountAsync(r => r.OrgId == t.OrgId && r.SerCode == code);
            var pkgRefs = await db.ServicePackageServices.CountAsync(p => p.OrgId == t.OrgId && p.SerCode == code);
            if (roRefs > 0 || pkgRefs > 0)
                return Results.Conflict(new
                {
                    error = "Ser_Mst_Service_Delete_InUse", serCode = code, blocked = true, roServiceItemRefs = roRefs, servicePackageRefs = pkgRefs,
                    sourceIsSilentAboutThis = "Ser_Mst_Service_Delete (Service.cs:1613-1814): nguon KHONG bao loi khi chan, chi AM THAM khong xoa (#825 'guard im lang'). Mini tra ro ly do thay vi im lang.",
                });
            db.ServiceItemMsts.Remove(x);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // Nháº­p dá»‹ch vá»¥ hĂ ng loáº¡t tá»« Excel (port 1:1 FrmImportService).
        // #1177 SUA SAI PHAN LOAI #941 (cung ho #938/#1176): FrmImportService.cs (CA HAI ban WinForm) goi THANG
        // _mstService.Ser_Mst_Service_Import(...) â€” CUNG MOT ham nguon voi kenh WS "import-catalog" (BizCarSv.
        // Service.cs:1990), khong phai "hai kenh doc lap" nhu #941 tung ket luan. Ham nguon AP DUNG VO DIEU KIEN
        // cho MOI caller: neu SERCODE trung cong bao hanh dang hieu luc trong Ser_MST_ROWarrantyWork thi GHI DE
        // MOI truong bang danh muc hang (ca nhanh TAO lan SUA â€” khac han cap doi Create/Update rieng le cua
        // POST /api/serviceitems, noi #1032 da xac nhan override CHI ap dung luc TAO) + audit-trail day du.
        // Port cu bo qua ca override lan audit.
        app.MapPost("/api/serviceitems/import", async (ServiceItemImportDto dto, string? dealerCode,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o Ä‘á»ƒ nháº­p." });
            var dl = (dealerCode ?? "").Trim();
            var errors = new List<object>();
            var seen = new HashSet<string>();
            int created = 0, updated = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; var line = i + 1;
                var code = (r.SerCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(code)) { errors.Add(new { line, error = "Thiáº¿u mĂ£ dá»‹ch vá»¥." }); continue; }
                if (string.IsNullOrWhiteSpace(r.SerName)) { errors.Add(new { line, code, error = "Thiáº¿u tĂªn dá»‹ch vá»¥." }); continue; }
                if (r.Price < 0 || r.Cost < 0) { errors.Add(new { line, code, error = "GiĂ¡/vá»‘n khĂ´ng há»£p lá»‡." }); continue; }

                // ===== đŸ”´ #256 GUARD Sá»NG á»Ÿ nguá»“n â€” `FrmImportService.cs:97` (md5 `2c16d21b`, KHá»P 2 mĂ¡y) =====
                // `if (this.regex.IsMatch(strSerCode)) ShowWarningMsgBox(MSG_WARNING_KEYSPE_SERCODE)`
                //   â‡’ "MĂ£ cĂ´ng viá»‡c khĂ´ng Ä‘Æ°á»£c phĂ©p chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t".
                // â ï¸ Äá»I CHIáº¾U vá»›i `FrmImportPart.cs:110-114`: guard y há»‡t nhÆ°ng **Bá» COMMENT TOĂ€N Bá»˜**
                //    â‡’ import PHá»¤ TĂ™NG **cá»‘ Ă½ KHĂ”NG kiá»ƒm** kĂ½ tá»± Ä‘áº·c biá»‡t. Xem chĂº thĂ­ch á»Ÿ /api/serviceparts/import.
                if (HasSpecialChar(code))
                { errors.Add(new { line, code, error = "MĂ£ cĂ´ng viá»‡c khĂ´ng Ä‘Æ°á»£c phĂ©p chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t" }); continue; }

                // ThĂ´ng Ä‘iá»‡p trĂ¹ng mĂ£ Ä‘á»•i vá» ÄĂNG nguá»“n: `MSG_WARNING_DUPLICATE_SERCODE` = "MĂ£ cĂ´ng viá»‡c trĂ¹ng nhau".
                if (!seen.Add(code)) { errors.Add(new { line, code, error = "MĂ£ cĂ´ng viá»‡c trĂ¹ng nhau" }); continue; }
                // #1177: override VĂ” ÄIá»€U KIá»†N (Cáº¢ táº¡o láº«n sá»­a) theo Ser_MST_ROWarrantyWork â€” khĂ¡c `POST /api/serviceitems`.
                var ww = await db.WarrantyWorkMsts.FirstOrDefaultAsync(w => w.OrgId == t.OrgId && w.ROWWorkCode == code && w.FlagActive == "1");
                var serName = r.SerName; var cost = r.Cost; var price = r.Price; var vat = r.Vat; var model = r.Model; var note = r.Note;
                var stdManHour = 1m; var flagWarranty = "0";
                if (ww is not null)
                {
                    serName = ww.ROWWorkName; stdManHour = ww.RateHour; cost = ww.RatePrice; price = ww.Price;
                    vat = ww.VAT; model = ww.ModelCode; note = ww.Remark; flagWarranty = "1";
                }
                var ex = await db.ServiceItemMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SerCode == code && x.DealerCode == dl);
                var by1177 = (partnerUserCode ?? "system").Trim(); var now1177 = DateTime.Now;
                var isNewItem1177 = ex is null;
                if (ex is null) { ex = new ServiceItemMst { OrgId = t.OrgId, SerCode = code, DealerCode = dl }; db.ServiceItemMsts.Add(ex); created++; }
                else updated++;
                if (isNewItem1177) { ex.CreatedDate = now1177; ex.CreatedBy = by1177; ex.StdManHour = stdManHour; }
                ex.LogLUDateTime = now1177; ex.LogLUBy = by1177;
                ex.SerName = serName; ex.Cost = cost; ex.Price = price; ex.Model = model; ex.Vat = vat; ex.Note = note;
                ex.FlagActive = "1"; ex.FlagWarranty = flagWarranty;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, created, updated, errorCount = errors.Count, errors,
                warrantyOverrideNote = "SerCode trung cong bao hanh dang hieu luc (Ser_MST_ROWarrantyWork) thi MOI truong bi ghi de bang danh muc hang, ca luc tao lan luc sua." });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #941 `Ser_Mst_Service_Import` (LIVE, `BizCarSv.Service.cs:1990`) â€” KĂNH WS RIĂNG, CHÆ¯A CĂ“ =====
        // â ï¸ Route KHĂC `/api/serviceitems/import` á»Ÿ trĂªn (port `FrmImportService` â€” kĂªnh WinForm, guard kĂ½ tá»± Ä‘áº·c
        // biá»‡t sá»‘ng). ÄĂºng há» #397/#938/#939: kĂªnh WS riĂªng cho há»‡ ngoĂ i/Ä‘á»‘i tĂ¡c.
        // đŸ”´đŸ”´đŸ”´ **ĂP Dá»¤NG Láº I ÄĂNG LUáº¬T #297** (Ä‘Ă£ port á»Ÿ `POST /api/serviceitems` cho Ä‘Æ°á»ng táº¡o/sá»­a Ä‘Æ¡n láº») VĂ€O
        // ÄÆ¯á»œNG IMPORT â€” nguá»“n Láº¶P Láº I y há»‡t logic ghi Ä‘Ă¨: náº¿u `SERCODE` trĂ¹ng cĂ´ng báº£o hĂ nh ÄANG HIá»†U Lá»°C trong
        // `Ser_MST_ROWarrantyWork`, Má»ŒI trÆ°á»ng Excel gá»­i lĂªn bá»‹ GHI ÄĂˆ báº±ng giĂ¡ trá»‹ danh má»¥c hĂ£ng
        // (`ROWWorkName`â†’SerName Â· `RateHour`â†’StdManHour Â· `RatePrice`â†’Cost Â· `Price`â†’Price Â· `VAT`â†’Vat Â·
        // `Model`â†’Model Â· `Remark`â†’Note), kĂ¨m báº­t `FlagWarranty`. `.../import` (WinForm) KHĂ”NG cĂ³ nhĂ¡nh nĂ y â€”
        // Ä‘Ăºng vĂ¬ `FrmImportService` khĂ´ng pháº£i kĂªnh Ä‘á»‘i tĂ¡c, khĂ´ng cáº§n Ä‘á»‘i chiáº¿u danh má»¥c hĂ£ng.
        app.MapPost("/api/serviceitems/import-catalog", async (ServiceItemImportDto dto, string? dealerCode,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o Ä‘á»ƒ nháº­p." });
            var errors = new List<object>();
            var saved = new List<object>();
            foreach (var r in rows)
            {
                var code = (r.SerCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(r.SerName)) { errors.Add(new { r.SerCode, error = "Ser_Mst_Service_Import_SerNameNotEmty" }); continue; }
                if (r.Price < 0) { errors.Add(new { r.SerCode, error = "Ser_Mst_Service_Import_PriceNotEmty" }); continue; }
                var serName = r.SerName; var cost = r.Cost; var price = r.Price; var vat = r.Vat; var model = r.Model; var note = r.Note;
                decimal stdManHour = 1; var flagWarranty = "0";
                var ww = await db.WarrantyWorkMsts.FirstOrDefaultAsync(w => w.OrgId == t.OrgId && w.ROWWorkCode == code && w.FlagActive == "1");
                if (ww is not null)
                {
                    serName = ww.ROWWorkName; stdManHour = ww.RateHour; cost = ww.RatePrice; price = ww.Price;
                    vat = ww.VAT; model = ww.ModelCode; note = ww.Remark; flagWarranty = "1";
                }
                var ex = await db.ServiceItemMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SerCode == code && x.DealerCode == dl);
                // #1198 SUA BUG THAT: nguon Ser_Mst_Service_Import (BizCarSv.Service.cs:1990+2135-2136 tao,
                // +2212-2213 sua) ghi du 4 cot nhat ky khi tao va cap LogLUDateTime/LogLUBy khi sua â€” cung ho
                // #1177 (kenh WinForm) nhung kenh WS rieng nay (#941) tu truoc chua tung dong cot nao.
                var by1198 = (partnerUserCode ?? "system").Trim(); var now1198 = DateTime.Now;
                var isNewItem1198 = ex is null;
                if (ex is null) { ex = new ServiceItemMst { OrgId = t.OrgId, SerCode = code, DealerCode = dl }; db.ServiceItemMsts.Add(ex); }
                if (isNewItem1198) { ex.CreatedDate = now1198; ex.CreatedBy = by1198; }
                ex.LogLUDateTime = now1198; ex.LogLUBy = by1198;
                ex.SerName = serName; ex.Cost = cost; ex.Price = price; ex.Vat = vat; ex.Model = model; ex.Note = note;
                ex.StdManHour = stdManHour; ex.FlagWarranty = flagWarranty; ex.FlagActive = "1";
                saved.Add(new { ex.SerCode, ex.SerName, fromWarrantyWork = ww is not null });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { savedCount = saved.Count, errorCount = errors.Count, saved, errors,
                warrantyWorkOverrideNote = "SERCODE trung cong bao hanh HTC (Ser_MST_ROWarrantyWork, Active) thi TOAN BO truong Excel gui bi ghi de bang du lieu hang (#297 ap lai cho duong import)." });
        }).RequireAuthorization();


        // ===== Danh má»¥c model xe dá»‹ch vá»¥ (ServiceModel â€” port 1:1 FrmModel/FrmImportModel, TCMotor) =====
        app.MapGet("/api/servicemodels", async (AppDbContext db, ITenantContext t, string? q, string? trade, string? active) =>
        {
            var query = db.ServiceModels.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.ModelCode.Contains(q!.ToUpper()) || (x.ModelName != null && x.ModelName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(trade)) query = query.Where(x => x.TradeMarkCode == trade);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var page = await query.OrderBy(x => x.ModelCode).Take(500).AsNoTracking().ToListAsync();
            // #1499 Â§12 â€” nguá»“n `Ser_Mst_Model_Get_New20200203` (LIVE, WS :2285) SELECT
            // `t.*, mcmstd.ModelCode mcmstd_ModelCode, mcmstd.ModelName mcmstd_ModelName` â€” 2 cá»™t ECHO tá»«
            // `LEFT JOIN Mst_CarModelStd mcmstd ON t.ModelCode = mcmstd.ModelCode` (bĂ i há»c #542/#543).
            var modelCodes = page.Select(x => x.ModelCode).Distinct().ToList();
            var stdByCode = await db.CarModelStds.Where(m => m.OrgId == t.OrgId && modelCodes.Contains(m.ModelCode))
                .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var items = page.Select(x => new { x.ModelCode, x.ModelName, x.TradeMarkCode, x.ProductionCode, x.ModelID, x.DealerCode, x.FlagActive, x.IsActive,   // #1549 ECHO cot nguon IsActive
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt,   // #1313 #Round156 Â§12
                mcmstd_ModelCode = stdByCode.FirstOrDefault(m => m.ModelCode == x.ModelCode)?.ModelCode,   // #1499 ECHO
                mcmstd_ModelName = stdByCode.FirstOrDefault(m => m.ModelCode == x.ModelCode)?.ModelName }).ToList();   // #1499 ECHO
            return Results.Ok(new { count = items.Count, items,
                echoColumnsFromJoin = "#1499: mcmstd_ModelCode/mcmstd_ModelName (join Mst_CarModelStd theo ModelCode) â€” 2 cot ECHO nguon tra ra (bai hoc #542/#543)" });
        }).RequireAuthorization();


        app.MapGet("/api/servicemodels/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var x = await db.ServiceModels.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ModelCode == c);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_Model_NotFound", code = c });
            var std = await db.CarModelStds.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.ModelCode == c);
            return Results.Ok(new
            {
                x.ModelCode, x.ModelName, x.TradeMarkCode, x.ProductionCode, x.ModelID, x.DealerCode, x.FlagActive, x.IsActive,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt,
                mcmstd_ModelCode = std?.ModelCode,
                mcmstd_ModelName = std?.ModelName
            });
        }).RequireAuthorization();


        app.MapPost("/api/servicemodels", async (ServiceModelDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_Model_Create_ModelCodeNotEmty", message = "ChÆ°a nháº­p mĂ£ model." });
            if (string.IsNullOrWhiteSpace(dto.ModelName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a nháº­p tĂªn model." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ Ä‘Æ°á»£c lĂ  0 hoáº·c 1." });
            var code = dto.ModelCode.Trim().ToUpperInvariant();
            // `Ser_Mst_Model_Create_New20200203` (BizCarSv.Master.cs:2602) vĂ  `_Update_New20200203` (:3063) Ä‘á»u gá»i `Mst_CarModelStd_CheckDB(Yes, Active)`
            // (BizCarSv.Tab.cs:2902): model pháº£i cĂ³ trong danh má»¥c chuáº©n `Mst_CarModelStd` (â‡’ `..._ModelCodeNotFound`) vĂ  Ä‘ang FlagActive=1 (â‡’ `..._ModelCodeNotMatched`).
            var stdModel = await db.CarModelStds.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.ModelCode == code);
            if (stdModel is null)
                return Results.BadRequest(new { error = "ErrCarSv.Mst_CarModelStd_CheckDB_ModelCodeNotFound", message = "Model chÆ°a cĂ³ trong danh má»¥c chuáº©n (Mst_CarModelStd).", modelCode = code });
            if (stdModel.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrCarSv.Mst_CarModelStd_CheckDB_ModelCodeNotMatched", message = "Model trong danh má»¥c chuáº©n Ä‘ang ngÆ°ng hoáº¡t Ä‘á»™ng.", modelCode = code });
            var now = DateTime.Now;
            var who = (partnerUserCode ?? "system").Trim();
            var ex = await db.ServiceModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == code);
            if (ex is not null)
            {
                ex.ModelName = dto.ModelName; ex.TradeMarkCode = dto.TradeMarkCode; ex.ProductionCode = dto.ProductionCode; ex.ModelID = dto.ModelID; ex.DealerCode = dto.DealerCode;
                if (!string.IsNullOrWhiteSpace(dto.FlagActive)) ex.FlagActive = dto.FlagActive!;
                ex.IsActive = dto.IsActive ?? ex.FlagActive;
                // #1129 Â§12: nguá»“n `_Update_New20200203` (cĂ³ tham sá»‘ strIsActive) LUĂ”N ghi LogLUDateTime/LogLUBy â€”
                ex.LogLUDateTime = dto.LogLUDateTime ?? now; ex.LogLUBy = dto.LogLUBy ?? who;
                ex.UpdatedAt = now;
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.ModelCode, ex.ModelName, ex.TradeMarkCode, ex.ProductionCode, ex.ModelID, ex.DealerCode, ex.FlagActive, ex.IsActive, ex.CreatedDate, ex.CreatedBy, ex.LogLUDateTime, ex.LogLUBy, ex.CreatedAt, ex.UpdatedAt, updated = true });
            }
            // #1049: Ser_Mst_Model_Create_New20200203 ghi CreatedDate/CreatedBy VĂ” ÄIá»€U KIá»†N lĂºc táº¡o.
            var r = new ServiceModel
            {
                OrgId = t.OrgId, ModelCode = code, ModelName = dto.ModelName, TradeMarkCode = dto.TradeMarkCode, ProductionCode = dto.ProductionCode, ModelID = dto.ModelID, DealerCode = dto.DealerCode,
                FlagActive = dto.FlagActive ?? "1", IsActive = dto.IsActive ?? (dto.FlagActive ?? "1"),
                CreatedDate = dto.CreatedDate ?? now, CreatedBy = dto.CreatedBy ?? who,
                // #1129 Â§12: nguá»“n Create cÅ©ng ghi LogLUDateTime/LogLUBy cĂ¹ng lĂºc vá»›i Created*.
                LogLUDateTime = dto.LogLUDateTime ?? now, LogLUBy = dto.LogLUBy ?? who,
                CreatedAt = now, UpdatedAt = now
            };
            db.ServiceModels.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.ModelCode, r.ModelName, r.TradeMarkCode, r.ProductionCode, r.ModelID, r.DealerCode, r.FlagActive, r.IsActive, r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.CreatedAt, r.UpdatedAt, updated = false });
        }).RequireAuthorization();


        app.MapPost("/api/servicemodels/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.ServiceModels.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ModelCode == code);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_Model_NotFound", code });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.IsActive = x.FlagActive;
            x.UpdatedAt = DateTime.Now;
            // #1129: toggle = gá»i _Update_New20200203 Ä‘á»•i strIsActive â€” hĂ m nguá»“n luĂ´n ghi 2 cá»™t nháº­t kĂ½.
            x.LogLUDateTime = DateTime.Now; x.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { x.ModelCode, flagActive = x.FlagActive, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
        }).RequireAuthorization();


        // Nháº­p model hĂ ng loáº¡t tá»« Excel (port 1:1 FrmImportModel) â€” cĂ¹ng entity.
        // ===== đŸ”´đŸ”´đŸ”´ #845 MĂ€N Má»I: XOĂ MODEL XE Dá»CH Vá»¤ â€” `Ser_Mst_Model_*` (`Master.cs`), HAI THáº¾ Há»† CĂ™NG Sá»NG =====
        // Báº£y hĂ m, Ä‘o báº±ng cĂ´ng thá»©c **Ä‘Ă£ sá»­a** cá»§a #844 (`sed 's/[[:space:]]//g'`):
        //   `:2349 Create` `29a74da8` (169 dĂ²ng, Raise=0, Save=2) Â· `:2518 Create_New20200203` `02259bf8` (199, Raise=1, Save=3)
        //   `:2843 Update` `37a53945` (151, Raise=0)            Â· `:2994 Update_New20200203` `7e2bb432` (188, Raise=1, Save=3)
        //   `:3182 Import` `cb5f2746` (246, Raise=3, Save=4)    Â· `:3428 Import_New20200203` `bff67677` (285, Raise=5, Save=6)
        //   `:2717 Delete` `b8730c17` (126) â†’ `this.CheckModelForDelete(â€¦)`
        //   **3B**: `Delete` vĂ  `CheckModelForDelete` (`7f421dc0`) **KHá»P**; `Create`/`Create_New` cho md5 khĂ¡c nhÆ°ng
        //   **diff chuáº©n hoĂ¡ = 0 dĂ²ng** â‡’ váº«n lĂ  **lá»‡ch cĂ¡ch Ä‘o**, xem má»¥c â›” bĂªn dÆ°á»›i.
        //
        // đŸ”´đŸ”´đŸ”´ **HAI WEB SERVICE CĂ™NG TĂN `[WebMethod]`, TRá» VĂ€O HAI THĂ‚N HĂ€M KHĂC NHAU**
        //   `HTCWSCarSv/WSCarSv.asmx.cs:2419` â†’ `_biz.Ser_Mst_Model_Create**_New20200203**`
        //   `HTCWSCarSv/WSCarSv.asmx.cs:2495` â†’ `_biz.Ser_Mst_Model_Update**_New20200203**`
        //   `HTCWSCarSv/WSCarSv.asmx.cs:2533` â†’ `_biz.Ser_Mst_Model_Import**_New20200203**`
        //   `TERP.WSCarSv/App_Code/WSCarSv.cs:2882 / :3136 / :3265` â†’ `_biz.Ser_Mst_Model_{Create,Update,Import}` **báº£n thÆ°á»ng**
        //   â‡’ **CĂ¹ng má»™t tĂªn dá»‹ch vá»¥, hai mĂ¡y chá»§ WS, hai hĂ nh vi khĂ¡c nhau.** ÄĂ¢y **khĂ´ng** pháº£i "báº£n cÅ© cháº¿t":
        //     cáº£ hai Ä‘á»u LIVE, chá»‰ khĂ¡c **cá»•ng vĂ o**. â‡’ Client gá»i vĂ o `TERP.WSCarSv` nháº­n tháº¿ há»‡ **cÅ©**.
        //   đŸ“Œ KhĂ¡c háº³n khuĂ´n Ä‘Ă£ biáº¿t á»Ÿ TVAN ("nĂ¢ng version = clone hĂ m má»›i + repoint controller"): á»Ÿ Ä‘Ă³ **má»™t** vá» bá»c
        //     Ä‘Æ°á»£c trá» láº¡i; á»Ÿ Ä‘Ă¢y **hai vá» bá»c song song** vĂ  chá»‰ **má»™t** Ä‘Æ°á»£c trá» láº¡i â‡’ báº£n cÅ© **khĂ´ng há» cháº¿t**.
        //
        // đŸ”´đŸ”´ **Báº¢N THÆ¯á»œNG THIáº¾U Má»˜T Cá»˜T VĂ€ Má»˜T GUARD SO Vá»I Báº¢N Má»I**
        //   `Create_New20200203` ghi thĂªm `dt_Ser_Mst_Model.Rows[0]["**ModelCode**"] = strModelCode` vĂ  cĂ³ cáº£
        //     `throw CMyException.Raise(â€¦)` khi thiáº¿u `strModelCode`, cá»™ng `Mst_CarModelStd_CheckDB(â€¦, Flag.Yes, Flag.Active)`
        //     (model pháº£i cĂ³ trong **danh má»¥c chuáº©n**).
        //   `Create` báº£n thÆ°á»ng **khĂ´ng ghi `ModelCode`** vĂ  **khĂ´ng cĂ³ guard nĂ o** â‡’ model táº¡o qua `TERP.WSCarSv`
        //     náº±m trong báº£ng vá»›i **`ModelCode` rá»—ng/NULL** vĂ  **khĂ´ng Ä‘Æ°á»£c Ä‘á»‘i chiáº¿u danh má»¥c chuáº©n**.
        //   Báº£n má»›i cĂ²n má»Ÿ `_dbDealer` (3 CSDL); báº£n thÆ°á»ng chá»‰ `_dbMain` + `_dbWH`.
        //
        // đŸ”´ **`#region // Check:` Cá»¦A Báº¢N THÆ¯á»œNG CHá»ˆ CHá»¨A `strTDate`** â‡’ rá»—ng vá» nghiá»‡p vá»¥.
        //   â‡’ ÄĂ¢y lĂ  **láº§n thá»© BA** liĂªn tiáº¿p gáº·p khuĂ´n nĂ y (#841 `Ser_CustomerCareBth`, #843 `Mst_Param_Create`, nay
        //     `Ser_Mst_Model_Create`). Theo luáº­t "láº§n thá»© ba thĂ¬ Ä‘i tĂ¬m hĂ m lĂ m ÄĂNG" â€” **Ä‘Ă£ tĂ¬m Ä‘Æ°á»£c á»Ÿ #844**
        //     (`Ser_MST_CustomerType_*`: cáº£ ba hĂ m Ä‘á»u cĂ³ guard tháº­t, vĂ  guard xoĂ¡ tra báº£ng tham chiáº¿u).
        //     â‡’ Tá»« nay so cá»¥m master má»›i vá»›i **#844**, khĂ´ng so vá»›i cá»¥m rá»—ng.
        //
        // đŸ”´đŸ”´ **GUARD Äá»ŒC Má»˜T CSDL, Lá»†NH XOĂ CHáº Y TRĂN HAI CSDL KHĂC** â€” dáº¡ng má»›i, chÆ°a gáº·p
        //   `Ser_Mst_Model_Delete` gá»i `this.CheckModelForDelete(**_dbDealer**, ref â€¦, strModelID, strDealerCode)`
        //   â€” helper tra `Ser_Car` theo `(ModelID, DealerCode)` **trĂªn DB Äáº I LĂ** rá»“i nĂ©m `Ser_Mst_Model_Delete_UserAnother`.
        //   NhÆ°ng thĂ¢n xoĂ¡ cháº¡y `_dbMain.ExecQuery(â€¦)` vĂ  `_dbWH.ExecQuery(â€¦)` â€” **khĂ´ng há» Ä‘á»¥ng `_dbDealer`**.
        //   â‡’ Náº¿u DB Ä‘áº¡i lĂ½ **rá»—ng / chÆ°a Ä‘á»“ng bá»™ / lĂ  Ä‘áº¡i lĂ½ khĂ¡c**, guard **Ä‘i qua**, cĂ²n xe Ä‘ang tham chiáº¿u model
        //     á»Ÿ Main vĂ  WH thĂ nh **má»“ cĂ´i**. Guard vĂ  hĂ nh Ä‘á»™ng **nhĂ¬n hai nguá»“n dá»¯ liá»‡u khĂ¡c nhau**.
        //   â‡’ KhĂ¡c #819 (`SerEngineerDelete` **khĂ´ng cĂ³** guard) vĂ  khĂ¡c #844 (`CheckCustomerTypeForDelete` cÅ©ng nháº­n
        //     `dbAction` nhÆ°ng **Ä‘Æ°á»£c truyá»n Ä‘Ăºng DB**) â€” á»Ÿ Ä‘Ă¢y guard **cĂ³ máº·t nhÆ°ng trá» sai nguá»“n**.
        // đŸ”´ **`select @@Identity ModelID`** â€” **ca thá»© HAI** sau #844, cĂ¹ng khuĂ´n: id láº¥y xong Ä‘Æ°á»£c gĂ¡n tháº³ng vĂ o
        //   `dt_Ser_Mst_Model_WH.Rows[0]["ModelID"]` â‡’ trigger báº¥t ká»³ lĂ  báº£n WH lá»‡ch id.
        // đŸ”´ **Tá»« vá»±ng láº¡**: trong `CheckModelForDelete`, biáº¿n giá»¯ káº¿t quáº£ `Ser_Car` láº¡i tĂªn `**dtCusType**` â€”
        //   chĂ©p nguyĂªn tá»« `CheckCustomerTypeForDelete` (#844), quĂªn Ä‘á»•i tĂªn.
        //
        // â›” **Tinh chá»‰nh luáº­t Ä‘o cá»§a #331**: láº§n nĂ y cáº£ hai phĂ­a Ä‘á»u dĂ¹ng `sed 's/[[:space:]]//g'` mĂ  md5 váº«n khĂ¡c
        //   (`29a74da8` vs `4c74c50d`) trong khi diff **rá»—ng**. NguyĂªn nhĂ¢n: phĂ­a laptop tĂ´i cháº¡y `echo "$B" | sed | md5sum`
        //   (command substitution **cáº¯t newline cuá»‘i**), phĂ­a 150 cháº¡y `sed -n â€¦ | sed | md5sum` (**giá»¯**).
        //   â‡’ KhĂ´ng chá»‰ cáº§n **cĂ´ng thá»©c chuáº©n hoĂ¡ Ä‘Ăºng**, mĂ  pháº£i lĂ  **Ä‘Ăºng cĂ¹ng Má»˜T Ä‘Æ°á»ng á»‘ng** á»Ÿ cáº£ hai mĂ¡y.
        // đŸ“Œ Mini: `DELETE /api/servicemodels/{code}` â€” guard tham chiáº¿u cháº¡y trĂªn **cĂ¹ng** nguá»“n dá»¯ liá»‡u vá»›i lá»‡nh xoĂ¡
        //   (vĂ¡ lá»—i trá» sai DB cá»§a nguá»“n), vĂ  **báº¯t buá»™c** `ModelCode` nhÆ° tháº¿ há»‡ `_New20200203`.
        // ===== đŸ”´đŸ”´ #848 MĂ€N Má»I: Vá» TRĂ KHO â€” `Ser_Mst_Location_{Get,Create,Update,Delete,Import}` =====
        // `BizCarSv.Master.cs`, **cáº£ nÄƒm LIVE** (má»—i hĂ m 4 vá» bá»c). Mini Ä‘Ă£ cĂ³ entity `SerMstLocation` (#738)
        // nhÆ°ng **chÆ°a cĂ³ endpoint nĂ o** â‡’ mĂ n má»›i.
        //   `:6630 Get` `a035214a` Â· `:6764 Create` `b9707928` (3 SaveData, 1 guard) Â· `:6955 Delete` `7d061b40`
        //   (**3 Raise, 5 ExecQuery**) Â· `:7198 Update` `ad4d8c4e` (3 SaveData, 2 guard) Â· `:7371 Import` `86a07532`
        //   (**6 SaveData**).
        //   **3B**: bá»‘n hĂ m **KHá»P**; `Delete` lá»‡ch (`7d061b40` vs `b3370ddd`) â‡’ **diff chuáº©n hoĂ¡** theo luáº­t má»›i:
        //     khĂ¡c **Ä‘Ăºng má»™t dĂ²ng** â€” báº£n `V20.2023.Release` cĂ³ thĂªm `, siso.StockOutNo` trong `select distinct`
        //     cá»§a guard phiáº¿u xuáº¥t. Cá»™t áº¥y chá»‰ náº±m trong cĂ¢u dĂ¹ng Ä‘á»ƒ **Ä‘áº¿m sá»± tá»“n táº¡i** (`Rows.Count > 0`)
        //     â‡’ **khĂ´ng Ä‘á»•i hĂ nh vi**. Ghi Ä‘Ăºng má»©c Ä‘Ă³, khĂ´ng phĂ³ng Ä‘áº¡i.
        //
        // âªâª **`_Delete` á» ÄĂ‚Y LĂ€ XOĂ Má»€M â€” TĂN HĂ€M NĂ“I KHĂ”NG ÄĂNG VIá»†C NĂ“ LĂ€M**
        //     `update Ser_MST_Location set IsActive = 0 where (1=1) and LocationID = @LocationID`
        //   â‡’ **KhĂ´ng** cĂ³ `delete` nĂ o. Suá»‘t cĂ¡c vĂ²ng trÆ°á»›c, má»i `â€¦_Delete` Ä‘á»c Ä‘Æ°á»£c (#819, #821, #824, #825, #839,
        //     #841, #843, #847) Ä‘á»u lĂ  **xoĂ¡ cá»©ng**; Ä‘Ă¢y lĂ  ca **xoĂ¡ má»m** Ä‘áº§u tiĂªn. â‡’ Äá»«ng suy nghÄ©a tá»« háº­u tá»‘ tĂªn.
        //   đŸ”´ VĂ  háº±ng bá»‹ viáº¿t thĂ nh **literal**: `set IsActive = **0**` (sá»‘, khĂ´ng nhĂ¡y) trong khi cáº£ táº§ng dĂ¹ng
        //     `TConst.Flag.Inactive = **"0"**` (chuá»—i). Cá»™t lĂ  kiá»ƒu chuá»—i â‡’ SQL Server Ă©p ngáº§m; Ä‘Ăºng luáº­t Háº°NG â‰  GIĂ TRá».
        //
        // đŸ”´đŸ”´ **THAM Sá» `@DealerCode` ÄÆ¯á»¢C TRUYá»€N NHÆ¯NG CĂ‚U Lá»†NH KHĂ”NG Há»€ DĂ™NG**
        //   Cáº£ ba lá»i gá»i (`_dbMain`, `_dbWH`, `_dbDealer`) Ä‘á»u truyá»n `"@DealerCode", strDealerCode` trong khi
        //   `strSqlDelete` chá»‰ cĂ³ `and LocationID = @LocationID`.
        //   â‡’ Tham sá»‘ **cháº¿t** (há» #828), **vĂ ** lá»‡nh ghi **khĂ´ng cĂ³ chiá»u Ä‘áº¡i lĂ½** â€” y nhÆ° #847 (`SerGroupRepair`).
        //     KhĂ¡c #847 á»Ÿ chá»—: á»Ÿ Ä‘Ă¢y ngÆ°á»i viáº¿t **cĂ³ Ă½ Ä‘á»‹nh** lá»c Ä‘áº¡i lĂ½ (Ä‘Ă£ truyá»n tham sá»‘) nhÆ°ng **quĂªn viáº¿t má»‡nh Ä‘á»**;
        //     á»Ÿ #847 thĂ¬ cáº£ guard láº«n lá»‡nh Ä‘á»u khĂ´ng nháº¯c tá»›i Ä‘áº¡i lĂ½.
        //
        // đŸ”´đŸ”´đŸ”´ **GUARD Tá»’N KHO CHá»ˆ KIá»‚M ÄĂNG Má»˜T DĂ’NG** â€” `top 1` + `Rows[0]`
        //     `GetTableContents(_dbDealer, "Ser_Inv_StockBalance", "**top 1 ***", "", "LocationID","=",â€¦, "DealerCode","=",â€¦)`
        //     `if (â€¦ Rows.Count > 0) { â€¦ Convert(dtStockBalance.**Rows[0]**["InStockQuantity"]) â€¦ if (> 0) throw }`
        //   â‡’ `Ser_Inv_StockBalance` lĂ  tá»“n kho **theo tá»«ng phá»¥ tĂ¹ng táº¡i tá»«ng vá»‹ trĂ­** â‡’ má»™t `LocationID` cĂ³ **nhiá»u**
        //     dĂ²ng. CĂ¢u láº¥y `top 1` **khĂ´ng `ORDER BY`** (#415) rá»“i chá»‰ Ä‘á»c `Rows[0]`.
        //   â‡’ Náº¿u dĂ²ng Ä‘áº§u tiĂªn tĂ¬nh cá» cĂ³ `InStockQuantity = 0` cĂ²n cĂ¡c phá»¥ tĂ¹ng khĂ¡c **váº«n cĂ²n tá»“n**, guard **Ä‘i qua**
        //     vĂ  vá»‹ trĂ­ bá»‹ vĂ´ hiá»‡u hoĂ¡ **dĂ¹ Ä‘ang chá»©a hĂ ng**. ÄĂºng ra pháº£i lĂ  `sum(InStockQuantity) > 0` hoáº·c
        //     `exists (â€¦ where InStockQuantity > 0)`.
        //   â‡’ KhĂ¡c háº³n hai guard anh em ngay bĂªn dÆ°á»›i (phiáº¿u nháº­p / phiáº¿u xuáº¥t) â€” chĂºng dĂ¹ng `select distinct â€¦ where`
        //     rá»“i chá»‰ xĂ©t `Rows.Count > 0` nĂªn **Ä‘Ăºng**. â‡’ Trong **cĂ¹ng má»™t hĂ m**, hai guard Ä‘Ăºng vĂ  má»™t guard há»ng.
        //
        // âª **Guard vĂ  lá»‡nh ghi NHĂŒN CĂ™NG Táº¬P CSDL**: cáº£ ba guard cháº¡y trĂªn `_dbDealer` (nÆ¡i tháº­t sá»± giá»¯ tá»“n kho vĂ 
        //   phiáº¿u nháº­p/xuáº¥t), cĂ²n lá»‡nh `update` cháº¡y trĂªn `_dbMain` + `_dbWH` + `_dbDealer` â‡’ **bao trĂ¹m**.
        //   â‡’ TrĂ¡i vá»›i #845 (`Ser_Mst_Model_Delete` guard Ä‘á»c `_dbDealer` nhÆ°ng xoĂ¡ á»Ÿ Main+WH, **khĂ´ng** cháº¡m Dealer).
        // đŸ“Œ Mini: `GET`/`POST`/`PUT`/`DELETE /api/sermstlocations` â€” `DELETE` lĂ  **xoĂ¡ má»m** Ä‘Ăºng nhÆ° nguá»“n, cĂ³ **lá»c**
        //   `DealerCode` (vĂ¡ tham sá»‘ cháº¿t), vĂ  guard tá»“n kho **cá»™ng gá»™p má»i dĂ²ng** thay vĂ¬ chá»‰ Ä‘á»c dĂ²ng Ä‘áº§u.
        // ===== đŸ”´đŸ”´đŸ”´ #850 MĂ€N Má»I: DANH Má»¤C LOáº I áº¢NH Báº¢O HĂ€NH â€” `Ser_MST_ROWarrantyPhotoType_{Get, PhotoType_Get}` =====
        // `BizCarSv.Master.cs:10554 _Get` md5 `85d4a7e1` (118 dĂ²ng) Â· `:10672 _PhotoType_Get` md5 `745ba88b` (127).
        // Má»—i hĂ m **Ä‘Ăºng má»™t** vá» bá»c â‡’ LIVE nhÆ°ng háº¹p. **3B**: cáº£ hai md5 **KHá»P** mĂ¡y 150.
        // MiniHTC trÆ°á»›c Ä‘Ă¢y chá»‰ cĂ³ báº£ng **chi tiáº¿t** `ROWarrantyTypePhoto`, **thiáº¿u háº³n danh má»¥c gá»‘c** â‡’ Â§12 Ä‘á»§ bá»‘n chá»—.
        //
        // đŸ”´đŸ”´đŸ”´ **`BuildClause` Lá»ŒC SAI Cá»˜T â€” VĂ€ HĂ€M ANH EM CHá»¨NG MINH ÄIá»€U ÄĂ“**
        //   `Ser_MST_ROWarrantyPhotoType_Get`:
        //     `BuildClause("and", "t.**ROMSID**", str**ROWPTCode**List, "@p", ref alParamsCoupleSql)`
        //   `Ser_MST_ROWarrantyPhotoType_PhotoType_Get` (ngay dÆ°á»›i, **cĂ¹ng tĂªn biáº¿n**):
        //     `BuildClause("and", "t.**ROWPTCode**", str**ROWPTCode**List, "@p", ref alParamsCoupleSql)`
        //   â‡’ Tham sá»‘ tĂªn `strROWPTCodeList` (danh sĂ¡ch **mĂ£ loáº¡i áº£nh**) nhÆ°ng hĂ m thá»© nháº¥t Ä‘em lá»c cá»™t `ROMSID` â€”
        //     **`ROMSID` lĂ  khoĂ¡ cá»§a `Ser_MST_ROMaintanceSetting`** (báº£ng má»‘c báº£o dÆ°á»¡ng, chĂ­nh lĂ  mĂ n #846),
        //     **khĂ´ng** thuá»™c nghiá»‡p vá»¥ loáº¡i áº£nh. ÄĂ¢y lĂ  **tĂªn cá»™t chĂ©p tá»« hĂ m khĂ¡c**.
        //   â‡’ Hai káº¿t cá»¥c, **khĂ´ng cĂ³ káº¿t cá»¥c nĂ o lĂ  hĂ nh vi mong muá»‘n**:
        //     Â· caller truyá»n danh sĂ¡ch **rá»—ng** â‡’ `BuildClause` tráº£ `""` (Ä‘Ăºng ngá»¯ nghÄ©a Ä‘Ă£ chá»©ng minh á»Ÿ #832) â‡’
        //       **bá»™ lá»c biáº¿n máº¥t**, cĂ¢u tráº£ vá» **toĂ n bá»™ danh má»¥c**;
        //     Â· caller truyá»n danh sĂ¡ch **khĂ¡c rá»—ng** â‡’ SQL tham chiáº¿u cá»™t `ROMSID` trĂªn báº£ng loáº¡i áº£nh â‡’ **lá»—i thĂ´**
        //       `Invalid column name` (náº¿u báº£ng khĂ´ng cĂ³ cá»™t Ä‘Ă³), hoáº·c lá»c theo **má»™t cá»™t hoĂ n toĂ n khĂ¡c nghÄ©a**.
        //   â‡’ CĂ¹ng há» #410 (`BuildClause` nuá»‘t Ä‘iá»u kiá»‡n) nhÆ°ng **náº·ng hÆ¡n**: á»Ÿ #410 Ä‘iá»u kiá»‡n **máº¥t**; á»Ÿ Ä‘Ă¢y nĂ³ **trá» nháº§m báº£ng**.
        //
        // đŸ”´đŸ”´ **`inner join` VĂ€O DANH Má»¤C + Lá»ŒC `FlagActive` â‡’ Máº¤T DĂ’NG KHI Äá»ŒC** (#410)
        //   `_PhotoType_Get` gom `Ser_MST_ROWarrantyType_PhotoType` vĂ o `#tmpsmrowpt` rá»“i:
        //     `inner join Ser_MST_ROWarrantyPhotoType f on tmpsmrowpt.ROWPTCode = f.ROWPTCode`
        //     `where (1=1) and f.FlagActive = '1'`
        //   â‡’ Má»™t loáº¡i áº£nh **báº¯t buá»™c** Ä‘Ă£ cáº¥u hĂ¬nh cho loáº¡i báº£o hĂ nh sáº½ **biáº¿n máº¥t khá»i checklist** náº¿u mĂ£ cá»§a nĂ³
        //     bá»‹ **vĂ´ hiá»‡u hoĂ¡** (hoáº·c bá»‹ xoĂ¡) trong danh má»¥c. Danh sĂ¡ch yĂªu cáº§u **tá»± ngáº¯n láº¡i, im láº·ng** â€”
        //     ká»¹ thuáº­t viĂªn khĂ´ng bá»‹ Ä‘Ă²i táº¥m áº£nh Ä‘Ă³ ná»¯a, vĂ  há»“ sÆ¡ báº£o hĂ nh váº«n "Ä‘á»§".
        //   â‡’ ÄĂºng luáº­t "`join` vĂ o báº£ng danh má»¥c = máº¥t dá»¯ liá»‡u khi Äá»ŒC"; Ä‘Ăºng ra lĂ  `left join` + hiá»ƒn thá»‹ mĂ£ tráº§n.
        //
        // đŸ”´ **Báº¢NG Táº M VĂ’NG VO KHĂ”NG LĂ€M GĂŒ** (giá»‘ng #842): `select t.* into #tmpsmrowpt â€¦ ; select tmpsmrowpt.*`
        //   `from #tmpsmrowpt where (1=1);` á»Ÿ hĂ m `_Get` â€” báº£ng táº¡m Ä‘Æ°á»£c táº¡o rá»“i Ä‘á»c láº¡i **nguyĂªn váº¹n, khĂ´ng lá»c thĂªm**,
        //   tÆ°Æ¡ng Ä‘Æ°Æ¡ng má»™t cĂ¢u `select` duy nháº¥t.
        // đŸ”´ **Ká»¶ LUáº¬T KHOĂ TRá»˜N LáºªN TRONG CĂ™NG Má»˜T LĂ” Lá»†NH**: cĂ¢u Ä‘á»c báº£ng gá»‘c dĂ¹ng `with (nolock)` (**Ä‘á»c báº©n**),
        //   cĂ¢u Ä‘á»c báº£ng táº¡m láº¡i mang dáº¥u `--//[mylock]`. Hai cháº¿ Ä‘á»™ khoĂ¡ Ä‘á»‘i láº­p cĂ¡ch nhau bá»‘n dĂ²ng.
        // đŸ”´ `and f.FlagActive = '1'` â€” **literal**, trong khi táº§ng cĂ³ `TConst.Flag.Active` (Háº°NG â‰  GIĂ TRá»).
        // đŸ“Œ Mini: `GET`/`POST /api/rowarrantyphototypes` (danh má»¥c gá»‘c) vĂ  `GET /api/rowarrantytypes/{id}/phototypes`
        //   dĂ¹ng **`left join`** Ä‘á»ƒ **khĂ´ng nuá»‘t** loáº¡i áº£nh váº¯ng danh má»¥c, vĂ  lá»c **Ä‘Ăºng cá»™t** `ROWPTCode`.
        app.MapGet("/api/rowarrantyphototypes", async (AppDbContext db, ITenantContext t, string? code, bool? all) =>
        {
            var c = (code ?? "").Trim();
            var items = await db.RoWarrantyPhotoTypes.Where(x => x.OrgId == t.OrgId)
                .Where(x => c.Length == 0 || x.ROWPTCode == c)
                .Where(x => all == true || x.FlagActive == "1")
                .OrderBy(x => x.ROWPTCode)
                .Select(x => new { x.Id, x.ROWPTCode, x.ROWPTName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                sourceFiltersWrongColumn = "#850: Ser_MST_ROWarrantyPhotoType_Get goi BuildClause(and, t.ROMSID, strROWPTCodeList, @p, ref alParamsCoupleSql) â€” tham so ten strROWPTCodeList (danh sach MA LOAI ANH) nhung dem loc cot ROMSID, von la khoa cua Ser_MST_ROMaintanceSetting (bang moc bao duong, chinh la man #846). Ham ANH EM ngay duoi dung CUNG TEN BIEN nhung loc t.ROWPTCode => chung minh day la TEN COT CHEP TU HAM KHAC",
                twoOutcomesNeitherIsIntended = "hai ket cuc, KHONG co ket cuc nao la hanh vi mong muon: (1) caller truyen danh sach RONG => BuildClause tra chuoi rong (ngu nghia da chung minh o #832) => BO LOC BIEN MAT, cau tra ve TOAN BO danh muc; (2) caller truyen danh sach khac rong => SQL tham chieu cot ROMSID tren bang loai anh => loi tho Invalid column name, hoac loc theo MOT COT HOAN TOAN KHAC NGHIA. Cung ho #410 nhung NANG HON: o #410 dieu kien MAT, o day no TRO NHAM BANG",
                pointlessTempTable850 = "select t.* into #tmpsmrowpt ... ; select tmpsmrowpt.* from #tmpsmrowpt where (1=1); â€” bang tam duoc tao roi doc lai NGUYEN VEN, khong loc them, tuong duong mot cau select duy nhat (giong #842)",
                mixedLockingDiscipline = "KY LUAT KHOA TRON LAN TRONG CUNG MOT LO LENH: cau doc bang goc dung with (nolock) (DOC BAN) con cau doc bang tam lai mang dau --//[mylock]. Hai che do khoa doi lap cach nhau bon dong",
                twoMachinesVerified850 = "md5 chuan hoa KHOP may 150: _Get 85d4a7e1, _PhotoType_Get 745ba88b",
            });
        }).RequireAuthorization();


        app.MapPost("/api/rowarrantyphototypes", async (RoWarrantyPhotoTypeDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var c = (dto.ROWPTCode ?? "").Trim().ToUpperInvariant();
            if (c.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Thiáº¿u mĂ£ loáº¡i áº£nh báº£o hĂ nh (ROWPTCode)." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ Ä‘Æ°á»£c lĂ  0 hoáº·c 1." });
            var row = await db.RoWarrantyPhotoTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWPTCode == c);
            var now = DateTime.Now;
            var by = (partnerUserCode ?? "system").Trim();
            var isNew = row is null;
            if (row is null) { row = new RoWarrantyPhotoType { OrgId = t.OrgId, ROWPTCode = c, FlagActive = "1" }; db.RoWarrantyPhotoTypes.Add(row); }
            if (isNew) { row.CreatedDate = now; row.CreatedBy = by; }
            row.LogLUDateTime = now; row.LogLUBy = by; row.UpdatedAt = now;
            if (dto.ROWPTName != null) row.ROWPTName = dto.ROWPTName;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ROWPTCode, row.ROWPTName, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/rowarrantyphototypes/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.RoWarrantyPhotoTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWPTCode == c);
            if (row is null) return Results.NotFound(new { code = c, error = "ErrCarSv.Ser_MST_ROWarrantyPhotoType_NotFound" });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            var now = DateTime.Now;
            row.UpdatedAt = now;
            row.LogLUDateTime = now;
            row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ROWPTCode, row.ROWPTName, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/rowarrantyphototypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.RoWarrantyPhotoTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWPTCode == c);
            if (row is null) return Results.NotFound(new { code = c, error = "ErrCarSv.Ser_MST_ROWarrantyPhotoType_NotFound" });
            db.RoWarrantyPhotoTypes.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        app.MapGet("/api/rowarrantytypes/{id:long}/phototypes", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var links = await db.ROWarrantyTypePhotos
                .Where(x => x.OrgId == t.OrgId && x.ROWarrantyTypeId == id)
                .Select(x => new { x.Id, x.ROWPTCode, x.ROWPTName }).ToListAsync();
            var codes = links.Select(x => x.ROWPTCode).Distinct().ToList();
            var cat = await db.RoWarrantyPhotoTypes
                .Where(x => x.OrgId == t.OrgId && codes.Contains(x.ROWPTCode))
                .Select(x => new { x.ROWPTCode, x.ROWPTName, x.FlagActive }).ToListAsync();
            var map = cat.GroupBy(x => x.ROWPTCode).ToDictionary(g => g.Key, g => g.First());
            // LEFT JOIN: khong nuot loai anh vang danh muc hoac da vo hieu hoa (nguon dung inner join + FlagActive = 1).
            var items = links.Select(l =>
            {
                map.TryGetValue(l.ROWPTCode, out var m);
                return new
                {
                    l.Id, l.ROWPTCode,
                    name = m?.ROWPTName ?? l.ROWPTName,
                    inCatalog = m != null,
                    catalogFlagActive = m?.FlagActive,
                    sourceWouldDrop = m == null || m.FlagActive != "1",
                };
            }).ToList();
            return Results.Ok(new
            {
                roWarrantyTypeId = id, count = items.Count, items,
                rowsSourceWouldDrop = items.Count(x => x.sourceWouldDrop),
                sourceInnerJoinsCatalogAndFiltersActive = "#850: _PhotoType_Get gom Ser_MST_ROWarrantyType_PhotoType vao #tmpsmrowpt roi inner join Ser_MST_ROWarrantyPhotoType f on tmpsmrowpt.ROWPTCode = f.ROWPTCode where (1=1) and f.FlagActive = 1 => mot loai anh BAT BUOC da cau hinh cho loai bao hanh se BIEN MAT khoi checklist neu ma cua no bi vo hieu hoa (hoac bi xoa) trong danh muc. Danh sach yeu cau TU NGAN LAI, IM LANG â€” ky thuat vien khong bi doi tam anh do nua va ho so bao hanh van du. Dung luat join vao bang danh muc = mat du lieu khi DOC (#410); dung ra la left join + hien thi ma tran",
                literalInsteadOfConstant850 = "and f.FlagActive = 1 la LITERAL trong khi tang co TConst.Flag.Active (HANG khac GIA TRI)",
            });
        }).RequireAuthorization();

        app.MapGet("/api/sermstlocations", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? stockNo, bool? all) =>
        {
            var dl = (dealerCode ?? "").Trim();
            var sn = (stockNo ?? "").Trim();
            var items = await db.SerMstLocations.Where(x => x.OrgId == t.OrgId)
                .Where(x => dl.Length == 0 || x.DealerCode == dl)
                .Where(x => sn.Length == 0 || x.StockNo == sn)
                .Where(x => all == true || x.IsActive == "1")
                .OrderBy(x => x.LocationCode)
                .Select(x => new { x.Id, x.LocationID, x.LocationCode, x.LocationName, x.StockNo, x.DealerCode, x.IsActive,
                    x.LocationHight, x.LocationSurface, x.LocationType,   // #937
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                    x.CreatedAt, x.UpdatedAt })   // #1315 #Round156 Â§12
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/sermstlocations/{locationId}", async (string locationId, AppDbContext db, ITenantContext t) =>
        {
            var id = (locationId ?? "").Trim();
            var row = await db.SerMstLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LocationID == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_Location_NotExist", locationId = id });
            return Results.Ok(new
            {
                row.Id, row.LocationID, row.LocationCode, row.LocationName, row.StockNo, row.DealerCode, row.IsActive,
                row.LocationHight, row.LocationSurface, row.LocationType,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #1516 `Ser_Mst_Location_Get` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:4843`) â€” GET DANH Má»¤C Vá» TRĂ KHO =====
        // Nguá»“n `BizCarSv.Master.cs:6630` â€” `select t.* from Ser_Mst_Location t` vá»›i 6 bá»™ lá»c:
        //   `t.LocationID` (list `|`) Â· `t.LocationCode` (list `|`) Â· `t.DealerCode` (list `|`) Â·
        //   `t.LocationName` **LIKE** Â· `t.LocationType` (list `|`) Â· `t.IsActive` (list `|`).
        // â ï¸ Route `/api/sermstlocations` (port tá»« WinForm `FrmLocationCreate`) chá»‰ lá»c dealerCode/stockNo/all â€”
        //   KHĂ”NG cĂ³ LocationIDList/LocationCodeList/LocationNamePattern(LIKE)/LocationTypeList â‡’ Ä‘Ă¢y lĂ  GAP tháº­t.
        // đŸ“Œ Â§12: entity `SerMstLocation` Ä‘Ă£ Ä‘á»§ cá»™t (t.* = cáº£ báº£ng) â€” khĂ´ng thĂªm field má»›i.
        app.MapGet("/api/serlocations/get", async (AppDbContext db, ITenantContext t,
            string? locationIdList, string? locationCodeList, string? dealerCodeList,
            string? locationNamePattern, string? locationTypeList, string? isActiveList) =>
        {
            var qry = db.SerMstLocations.Where(x => x.OrgId == t.OrgId);
            // BuildClauseConditionList("and", "t.LocationID", strLocationIDList, "|") â€” danh sĂ¡ch phĂ¢n tĂ¡ch báº±ng '|'.
            if (!string.IsNullOrWhiteSpace(locationIdList))
            {
                var ids = locationIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationID != null && ids.Contains(x.LocationID));
            }
            if (!string.IsNullOrWhiteSpace(locationCodeList))
            {
                var codes = locationCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationCode != null && codes.Contains(x.LocationCode));
            }
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var dlrs = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.DealerCode != null && dlrs.Contains(x.DealerCode));
            }
            // BuildClauseConditionSingle("and", "t.LocationName", "like", â€¦) â€” LIKE, khĂ´ng pháº£i khá»›p chĂ­nh xĂ¡c.
            if (!string.IsNullOrWhiteSpace(locationNamePattern)) qry = qry.Where(x => x.LocationName != null && x.LocationName.Contains(locationNamePattern!));
            if (!string.IsNullOrWhiteSpace(locationTypeList))
            {
                var types = locationTypeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationType != null && types.Contains(x.LocationType));
            }
            if (!string.IsNullOrWhiteSpace(isActiveList))
            {
                var act = isActiveList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => act.Contains(x.IsActive));
            }
            var items = await qry.OrderBy(x => x.LocationCode)
                .Select(x => new { x.Id, x.LocationID, x.LocationCode, x.LocationName, x.StockNo, x.DealerCode, x.IsActive,
                    x.LocationHight, x.LocationSurface, x.LocationType,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1516 = "#1516: Ser_Mst_Location_Get â€” BizCarSv.Master.cs:6630, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:4843",
                echoAllColumnsFromStar = "#1516: nguon SELECT t.* => moi cot Ser_Mst_Location phai co o GET (bai hoc #539)" });
        }).RequireAuthorization();


        // ===== đŸ”´ #1523 `SerLocationGet` (LIVE, `BizCarSv.Inventory.Master.cs:1065`, WS `HTCWSCarSv/WSCarSv.asmx.cs:13935`) =====
        // Nguá»“n `SELECT loc.* FROM Ser_Mst_Location loc` vá»›i **TĂM** bá»™ lá»c dáº¡ng DANH SĂCH `|` (`BuildClause`):
        //   `loc.LocationID` Â· `loc.LocationCode` Â· `loc.DealerCode` Â· `loc.LocationName` Â· `loc.LocationType` Â·
        //   `loc.LocationSurface` Â· `loc.LocationHight` Â· `loc.IsActive`.
        // â ï¸ KHĂC `Ser_Mst_Location_Get` (route `/api/serlocations/get` á»Ÿ trĂªn, Master.cs:6630): hĂ m Ä‘Ă³ chá»‰ cĂ³ 6 bá»™ lá»c
        //   (LocationID/Code/DealerCode/Name LIKE/Type/IsActive) vĂ  `LocationName` lĂ  **LIKE**; hĂ m NĂ€Y cĂ³ thĂªm
        //   `LocationSurface` + `LocationHight` vĂ  `LocationName` lĂ  **khá»›p danh sĂ¡ch** (khĂ´ng LIKE). ÄĂ¢y lĂ  GAP tháº­t.
        // 3B: hai cĂ¢y nguá»“n (V20 vs V20.2023.Release) â€” thĂ¢n hĂ m md5 KHá»P (1865e6c5).
        app.MapGet("/api/serlocations/getbyfilter", async (AppDbContext db, ITenantContext t,
            string? locationIdList, string? locationCodeList, string? dealerCodeList, string? locationNameList,
            string? locationTypeList, string? locationSurfaceList, string? locationHightList, string? isActiveList) =>
        {
            var qry = db.SerMstLocations.Where(x => x.OrgId == t.OrgId);
            // BuildClause("and", "loc.<col>", <list>, "@p") â€” má»i bá»™ lá»c Ä‘á»u lĂ  danh sĂ¡ch phĂ¢n tĂ¡ch báº±ng '|'.
            if (!string.IsNullOrWhiteSpace(locationIdList))
            {
                var v = locationIdList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationID != null && v.Contains(x.LocationID));
            }
            if (!string.IsNullOrWhiteSpace(locationCodeList))
            {
                var v = locationCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationCode != null && v.Contains(x.LocationCode));
            }
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var v = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.DealerCode != null && v.Contains(x.DealerCode));
            }
            if (!string.IsNullOrWhiteSpace(locationNameList))
            {
                var v = locationNameList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationName != null && v.Contains(x.LocationName));
            }
            if (!string.IsNullOrWhiteSpace(locationTypeList))
            {
                var v = locationTypeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationType != null && v.Contains(x.LocationType));
            }
            if (!string.IsNullOrWhiteSpace(locationSurfaceList))
            {
                var v = locationSurfaceList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationSurface != null && v.Contains(x.LocationSurface));
            }
            if (!string.IsNullOrWhiteSpace(locationHightList))
            {
                var v = locationHightList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.LocationHight != null && v.Contains(x.LocationHight));
            }
            if (!string.IsNullOrWhiteSpace(isActiveList))
            {
                var v = isActiveList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => v.Contains(x.IsActive));
            }
            var items = await qry.OrderBy(x => x.LocationCode)
                .Select(x => new { x.Id, x.LocationID, x.LocationCode, x.LocationName, x.StockNo, x.DealerCode, x.IsActive,
                    x.LocationHight, x.LocationSurface, x.LocationType,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1523 = "#1523: SerLocationGet â€” BizCarSv.Inventory.Master.cs:1065, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:13935",
                differsFromSerMstLocationGet = "#1523: KHAC Ser_Mst_Location_Get (Master.cs:6630, route /api/serlocations/get): ham nay co THEM LocationSurface + LocationHight va LocationName khop DANH SACH (khong LIKE)",
                twoTreesMatch = "3B: than ham SerLocationGet md5 KHOP giua V20 va V20.2023.Release (1865e6c5)" });
        }).RequireAuthorization();


        app.MapPost("/api/sermstlocations", async (SerMstLocationDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var lc = (dto.LocationCode ?? "").Trim().ToUpperInvariant();
            if (lc.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a nháº­p mĂ£ vá»‹ trĂ­ kho." });
            var dl = (dto.DealerCode ?? "").Trim();
            if (dl.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });
            if (!string.IsNullOrWhiteSpace(dto.IsActive) && dto.IsActive != "0" && dto.IsActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "IsActive chá»‰ Ä‘Æ°á»£c lĂ  0 hoáº·c 1." });
            var dup = await db.SerMstLocations.AnyAsync(x => x.OrgId == t.OrgId && x.LocationCode == lc && x.DealerCode == dl);
            if (dup) return Results.Conflict(new { error = "ErrCarSv.Ser_Mst_LocationCodeExist", locationCode = lc, dealerCode = dl });
            // #1070: Ser_Mst_Location_Create ghi VĂ” ÄIá»€U KIá»†N CreatedDate/CreatedBy/LogLUDateTime/LogLUBy.
            var by1070 = (partnerUserCode ?? "system").Trim(); var now1070 = DateTime.Now;
            var row = new SerMstLocation
            {
                OrgId = t.OrgId, LocationCode = lc, LocationName = dto.LocationName,
                StockNo = dto.StockNo, DealerCode = dl, IsActive = dto.IsActive ?? "1",
                LocationID = (dto.LocationID ?? lc),
                // #937 Â§12: Ser_Mst_Location_Create ghi ca ba cot nay, port cu bo sot.
                LocationHight = dto.LocationHight, LocationSurface = dto.LocationSurface, LocationType = dto.LocationType,
                CreatedDate = dto.CreatedDate ?? now1070, CreatedBy = dto.CreatedBy ?? by1070,
                LogLUDateTime = dto.LogLUDateTime ?? now1070, LogLUBy = dto.LogLUBy ?? by1070,
                CreatedAt = now1070, UpdatedAt = now1070
            };
            db.SerMstLocations.Add(row); await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.LocationID, row.LocationCode, row.LocationName, row.StockNo, row.DealerCode, row.IsActive,
                row.LocationHight, row.LocationSurface, row.LocationType,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPut("/api/sermstlocations/{locationId}", async (string locationId, SerMstLocationDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var id = (locationId ?? "").Trim();
            var row = await db.SerMstLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LocationID == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_Location_NotExist", locationId = id });
            if (!string.IsNullOrWhiteSpace(dto.IsActive) && dto.IsActive != "0" && dto.IsActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "IsActive chá»‰ Ä‘Æ°á»£c lĂ  0 hoáº·c 1." });
            if (!string.IsNullOrWhiteSpace(dto.LocationName)) row.LocationName = dto.LocationName;
            if (!string.IsNullOrWhiteSpace(dto.StockNo)) row.StockNo = dto.StockNo;
            if (!string.IsNullOrWhiteSpace(dto.IsActive)) row.IsActive = dto.IsActive!;
            // #937 Â§12: Ser_Mst_Location_Update ghi ca ba cot nay (moi cot dung dung bien cua no, KHONG co bug), port cu bo sot.
            if (dto.LocationHight is not null) row.LocationHight = dto.LocationHight;
            if (dto.LocationSurface is not null) row.LocationSurface = dto.LocationSurface;
            if (dto.LocationType is not null) row.LocationType = dto.LocationType;
            // #1070: Ser_Mst_Location_Update ghi LogLUDateTime/LogLUBy (KHĂ”NG ghi láº¡i CreatedDate/CreatedBy).
            row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now; row.LogLUBy = dto.LogLUBy ?? (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.LocationID, row.LocationCode, row.LocationName, row.StockNo, row.DealerCode, row.IsActive,
                row.LocationHight, row.LocationSurface, row.LocationType,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/sermstlocations/{locationId}/toggle", async (string locationId, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var id = (locationId ?? "").Trim();
            var row = await db.SerMstLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LocationID == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_Location_NotExist", locationId = id });
            row.IsActive = row.IsActive == "1" ? "0" : "1";
            row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.LocationID, isActive = row.IsActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #937b `Ser_Mst_Location_Import` (LIVE, `BizCarSv.Master.cs:7371`) â€” NHáº¬P HĂ€NG LOáº T, CHÆ¯A CĂ“ =====
        // Nguá»“n nháº­n DataSet Excel (`LOCATIONCODE`/`LOCATIONNAME`/`LOCATIONHIGHT`/`LOCATIONSURFACE`/`LOCATIONTYPE`/
        // `STOCKNO`), upsert theo `(LocationCode, DealerCode)`.
        // đŸ”´đŸ”´ **BUG COPY-PASTE Cá»¦A NGUá»’N â€” CHá»ˆ á» `_Import`, KHĂ”NG cĂ³ á»Ÿ `_Create`/`_Update` tráº§n**: cáº£ ba nhĂ¡nh
        // `if (!StringUtils.IsEmpty(strLocationHight))` Ä‘á»u dĂ¹ng CHUNG biáº¿n `strLocationHight` Ä‘á»ƒ quyáº¿t Ä‘á»‹nh cĂ³ ghi
        // `LOCATIONHIGHT` **vĂ ** `LOCATIONSURFACE` **vĂ ** `LOCATIONTYPE` hay khĂ´ng â€” hai cá»™t sau láº½ ra pháº£i tá»± kiá»ƒm tra
        // biáº¿n cá»§a CHĂNH NĂ“ (`strLocationSuface`/`strLocationType`). Háº­u quáº£: náº¿u dĂ²ng Excel cĂ³ `LOCATIONHIGHT` rá»—ng
        // nhÆ°ng `LOCATIONSURFACE`/`LOCATIONTYPE` cĂ³ giĂ¡ trá»‹, Cáº¢ HAI váº«n bá»‹ ghi `NULL` theo nhĂ¡nh else cá»§a Height.
        // Ăp luáº­t "port dĂ²ng ACTIVE": giá»¯ NGUYĂN lá»—i nĂ y (khĂ´ng tá»± sá»­a), ghi rĂµ trong response Ä‘á»ƒ khĂ´ng ai tÆ°á»Ÿng nháº§m.
        app.MapPost("/api/sermstlocations/import", async (List<SerMstLocationImportRowDto> rows, string? dealerCode,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // Nguá»“n `Ser_Mst_Location_Import` (BizCarSv.Master.cs:7425): `ds_Location == null || Tables.Count == 0` â‡’ `Ser_MST_Location_Import_TableNotFound`.
            // JSON khĂ´ng cĂ³ "DataSet khĂ´ng báº£ng": coi body null/máº£ng rá»—ng lĂ  tÆ°Æ¡ng Ä‘Æ°Æ¡ng (diá»…n giáº£i cá»§a Mini, khĂ´ng pháº£i dĂ²ng nguá»“n).
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_Location_Import_TableNotFound", message = "KhĂ´ng cĂ³ dá»¯ liá»‡u import vá»‹ trĂ­ kho." });
            var dl = (dealerCode ?? "").Trim();
            var saved = new List<object>();
            foreach (var row in rows)
            {
                var lc = (row.LocationCode ?? "").Trim().ToUpperInvariant();
                if (lc.Length == 0) continue;
                var heightEmpty = string.IsNullOrEmpty(row.LocationHight);   // biáº¿n DUY NHáº¤T quyáº¿t Ä‘á»‹nh cáº£ ba cá»™t â€” Ä‘Ăºng bug nguá»“n
                var r = await db.SerMstLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LocationCode == lc && x.DealerCode == dl);
                // #1183 SUA BUG THAT: nguon Ser_Mst_Location_Import (BizCarSv.Master.cs:7371+127-131 tao,
                // +213-215 sua) ghi du 4 cot nhat ky khi tao va cap LogLUDateTime/LogLUBy khi sua â€” port cu
                // chua tung dong cot nao.
                var by1183 = (partnerUserCode ?? "system").Trim(); var now1183 = DateTime.Now;
                var isNewLoc1183 = r is null;
                if (r is null) { r = new SerMstLocation { OrgId = t.OrgId, LocationCode = lc, DealerCode = dl, LocationID = lc, CreatedAt = now1183, UpdatedAt = now1183 }; db.SerMstLocations.Add(r); }
                if (isNewLoc1183) { r.CreatedDate = now1183; r.CreatedBy = by1183; }
                r.LogLUDateTime = now1183; r.LogLUBy = by1183;
                r.UpdatedAt = now1183;
                r.LocationName = row.LocationName;
                r.LocationHight = heightEmpty ? null : row.LocationHight;
                r.LocationSurface = heightEmpty ? null : row.LocationSurface;      // bug nguá»“n: gate theo Height, khĂ´ng theo Surface
                r.LocationType = heightEmpty ? null : row.LocationType;            // bug nguá»“n: gate theo Height, khĂ´ng theo Type
                r.StockNo = string.IsNullOrEmpty(row.StockNo) ? null : row.StockNo;
                r.IsActive = "1";
                saved.Add(new { r.LocationCode, r.LocationHight, r.LocationSurface, r.LocationType });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { savedCount = saved.Count, saved,
                sourceCopyPasteBug = "Ser_Mst_Location_Import (BizCarSv.Master.cs:7371): ca ba nhanh if (!IsEmpty(strLocationHight)) deu dung CHUNG bien Height, khong tu kiem bien cua chinh no (Surface/Type) â€” giu nguyen dung 'port dong ACTIVE', KHONG tu sua" });
        }).RequireAuthorization();


        app.MapDelete("/api/sermstlocations/{locationId}", async (string locationId, AppDbContext db,
            ITenantContext t, string? dealerCode) =>
        {
            var id = (locationId ?? "").Trim();
            var dl = (dealerCode ?? "").Trim();
            // Va THAM SO CHET cua nguon: loc CA DealerCode, khong chi LocationID.
            var row = await db.SerMstLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LocationID == id
                && (dl.Length == 0 || x.DealerCode == dl));
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_Location_NotExist", locationId = id, dealerCode = dl });
            // 3 guard cá»§a `Ser_Mst_Location_Delete` (BizCarSv.Master.cs:6990-7120), thá»© tá»± nguá»“n, má»—i guard CHá»ˆ Ä‘á»c DĂ’NG Äáº¦U (`top 1`/`Rows[0]`):
            //  1) cĂ²n tá»“n kho táº¡i vá»‹ trĂ­ (Ser_Inv_StockBalance.InStockQuantity > 0)        â‡’ `Ser_Location_AvaiableQuantityBalance`
            //  2) cĂ²n dĂ²ng phiáº¿u NHáº¬P (phiáº¿u Status khĂ´ng pháº£i 4/5) cĂ³ ActualLocationID nĂ y, Quantity > 0 â‡’ `Ser_Location_AvaiableStockInDetail`
            //  3) cĂ²n dĂ²ng phiáº¿u XUáº¤T (phiáº¿u Status khĂ´ng pháº£i 4/5) tÆ°Æ¡ng tá»±                â‡’ `Ser_Location_AvaiableStockOutDetail`
            // TrÆ°á»›c Ä‘Ă¢y xoĂ¡ má»m tháº³ng, bá» qua cáº£ ba. Nguá»“n lá»c theo Ä‘áº¡i lĂ½ cá»§a vá»‹ trĂ­.
            var locDealer = row.DealerCode;
            var firstBal = await db.SerInvStockBalances.Where(b => b.OrgId == t.OrgId && b.LocationID == id && b.DealerCode == locDealer)
                .OrderBy(b => b.Id).FirstOrDefaultAsync();
            if (firstBal is not null && firstBal.InStockQuantity > 0)
                return Results.BadRequest(new { error = "Vá»‹ trĂ­ cĂ²n tá»“n kho, khĂ´ng xoĂ¡ Ä‘Æ°á»£c.", code = "Ser_Location_AvaiableQuantityBalance", locationId = id });
            var firstIn = await (from l in db.PartStockInLines join h in db.PartStockIns on l.StockInId equals h.Id
                                 where l.OrgId == t.OrgId && h.OrgId == t.OrgId && h.Status != "4" && h.Status != "5" && l.DealerCode == locDealer && l.ActualLocationID == id
                                 orderby l.Id select new { h.StockInNo, l.Quantity }).FirstOrDefaultAsync();
            if (firstIn is not null && firstIn.Quantity > 0)
                return Results.BadRequest(new { error = "Vá»‹ trĂ­ cĂ²n phiáº¿u nháº­p chÆ°a hoĂ n táº¥t, khĂ´ng xoĂ¡ Ä‘Æ°á»£c.", code = "Ser_Location_AvaiableStockInDetail", stockInNo = firstIn.StockInNo });
            var firstOut = await (from l in db.PartStockOutLines join h in db.PartStockOuts on l.StockOutId equals h.Id
                                  where l.OrgId == t.OrgId && h.OrgId == t.OrgId && h.Status != "4" && h.Status != "5" && l.DealerCode == locDealer && l.ActualLocationID == id
                                  orderby l.Id select new { h.StockOutNo, l.Quantity }).FirstOrDefaultAsync();
            if (firstOut is not null && firstOut.Quantity > 0)
                return Results.BadRequest(new { error = "Vá»‹ trĂ­ cĂ²n phiáº¿u xuáº¥t chÆ°a hoĂ n táº¥t, khĂ´ng xoĂ¡ Ä‘Æ°á»£c.", code = "Ser_Location_AvaiableStockOutDetail", stockOutNo = firstOut.StockOutNo });
            row.IsActive = "0";   // XOA MEM, dung nhu nguon (update set IsActive = 0)
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                locationId = id, isActive = row.IsActive, softDeleted = true,
                sourceDeleteIsActuallySoftDelete = "#848: than ham Ser_Mst_Location_Delete la update Ser_MST_Location set IsActive = 0 where (1=1) and LocationID = @LocationID â€” KHONG co delete nao. Suot cac vong truoc, moi ..._Delete doc duoc (#819, #821, #824, #825, #839, #841, #843, #847) deu la XOA CUNG; day la ca XOA MEM dau tien => dung suy nghia tu hau to ten ham",
                sourceUsesLiteralInsteadOfConstant = "set IsActive = 0 (SO, khong nhay) trong khi ca tang dung TConst.Flag.Inactive = chuoi 0; cot la kieu chuoi nen SQL Server ep ngam â€” dung luat HANG khac GIA TRI",
                sourcePassesDeadDealerParam = "CA BA loi goi (_dbMain, _dbWH, _dbDealer) deu truyen @DealerCode, strDealerCode trong khi strSqlDelete CHI co and LocationID = @LocationID => tham so CHET (ho #828) VA lenh ghi KHONG co chieu dai ly. Khac #847 o cho: o day nguoi viet CO Y DINH loc dai ly (da truyen tham so) nhung QUEN viet menh de; o #847 ca guard lan lenh deu khong nhac toi dai ly",
                stockGuardChecksOnlyOneRow = "GUARD TON KHO CHI KIEM DUNG MOT DONG: GetTableContents(_dbDealer, Ser_Inv_StockBalance, top 1 *, rong, LocationID, =, ..., DealerCode, =, ...) roi chi doc Rows[0][InStockQuantity]. Ser_Inv_StockBalance la ton kho THEO TUNG PHU TUNG tai tung vi tri => mot LocationID co NHIEU dong; top 1 KHONG ORDER BY (#415). Neu dong dau tinh co co InStockQuantity = 0 con cac phu tung khac VAN CON TON thi guard DI QUA va vi tri bi vo hieu hoa du dang chua hang. Dung ra phai la sum(InStockQuantity) > 0 hoac exists (... where InStockQuantity > 0)",
                twoSiblingGuardsInSameFunctionAreCorrect = "AM TINH: hai guard anh em ngay ben duoi (phieu nhap / phieu xuat) dung select distinct ... where roi chi xet Rows.Count > 0 nen DUNG => trong CUNG MOT HAM, hai guard dung va mot guard hong",
                guardsAndWriteSeeSameDbSet = "AM TINH: ca ba guard chay tren _dbDealer (noi that su giu ton kho va phieu nhap/xuat), con lenh update chay tren _dbMain + _dbWH + _dbDealer => BAO TRUM. Trai voi #845 (Ser_Mst_Model_Delete guard doc _dbDealer nhung xoa o Main+WH, KHONG cham Dealer)",
                twoMachinesDiffOneLine848 = "3B: bon ham KHOP; Delete lech (7d061b40 vs b3370ddd) nen DIFF CHUAN HOA theo luat #331: khac DUNG MOT DONG â€” ban V20.2023.Release co them , siso.StockOutNo trong select distinct cua guard phieu xuat. Cot ay chi nam trong cau dung de DEM SU TON TAI (Rows.Count > 0) => KHONG doi hanh vi",
            });
        }).RequireAuthorization();

        // ===== đŸ”´đŸ”´đŸ”´ #846 MĂ€N Má»I: THIáº¾T Láº¬P Má»C Báº¢O DÆ¯á» NG THEO KM â€” `Ser_MST_ROMaintanceSetting_{Get,Save}` =====
        // `BizCarSv.Master.cs:10121 Get` md5 `0fff7da7` (121 dĂ²ng) Â· `:10242 Save` md5 `2cbe74b7` (**312 dĂ²ng**,
        // `Raise`=2, `SaveData`=3, `ExecQuery`=4). Vá» bá»c LIVE: `HTCWSCarSv/WSCarSv.asmx.cs:27725` vĂ  `:27755`.
        // **3B**: cáº£ hai md5 **KHá»P** mĂ¡y 150. Mini **chÆ°a há» cĂ³** báº£ng nĂ y â‡’ Â§12 Ä‘á»§ bá»‘n chá»—.
        //
        // đŸ”´đŸ”´đŸ”´ **GIĂ TRá» Cá»¦A CLIENT ÄÆ¯á»¢C NHĂNG THáº²NG VĂ€O SQL, TRONG Dáº¤U NHĂY**
        //     `â€¦ where (1=1) and t.ROMSID = '**@strROMSID**'` + `StringUtils.Replace(â€¦, "@strROMSID",`
        //     `    dt_â€¦_Input.Rows[i]["ROMSID"].ToString())`
        //   â‡’ ÄĂ¢y **khĂ´ng** pháº£i tham sá»‘: `@strROMSID` náº±m **trong cáº·p nhĂ¡y Ä‘Æ¡n** vĂ  bá»‹ thay báº±ng `Replace` chuá»—i.
        //     GiĂ¡ trá»‹ Ä‘áº¿n tá»« **DataSet do client gá»­i lĂªn** â‡’ **bá» máº·t SQL injection**.
        //   â‡’ CĂ¹ng há» cáº£nh bĂ¡o `[BAKE-PARAM-MIX]` Ä‘Ă£ ghi, nhÆ°ng á»Ÿ Ä‘Ă¢y **khĂ´ng cĂ³** trá»™n param â€” lĂ  **bake thuáº§n**,
        //     nĂªn khĂ´ng cĂ³ guard nĂ o cháº¿t cĂ¢m; thá»© há»ng lĂ  **ranh giá»›i dá»¯ liá»‡u/mĂ£ lá»‡nh**.
        //   đŸ“Œ Äá»‘i chiáº¿u: chĂ­nh hĂ m nĂ y á»Ÿ khá»‘i sau láº¡i dĂ¹ng **Ä‘Ăºng** tham sá»‘ â€” `_dbMain.ExecQuery(strSql_Get_Ser_ROWW_Main,`
        //     `"@ROMSID", iROMSID)` â‡’ **hai cĂ¡ch viáº¿t Ä‘á»‘i láº­p cĂ¡ch nhau chÆ°a tá»›i 100 dĂ²ng trong CĂ™NG má»™t hĂ m**.
        //
        // đŸ”´đŸ”´ **`Rows[0]` TRáº¦N, VĂ€ NHĂNH ÄÆ¯á»¢C CHá»ŒN CHá»ˆ Báº°NG Sá»° Tá»’N Táº I Cá»¦A Cá»˜T**
        //   NhĂ¡nh Sá»¬A Ä‘Æ°á»£c chá»n bá»Ÿi `if (dt_â€¦_Input.Columns.Contains("ROMSID"))` â€” tá»©c chá»‰ cáº§n **CĂ“ Cá»˜T**, báº¥t ká»ƒ
        //   giĂ¡ trá»‹ rá»—ng hay khĂ´ng tá»“n táº¡i trong DB. Ngay trong nhĂ¡nh Ä‘Ă³: `DataRow dr = dt_â€¦_Get.**Rows[0]**;`
        //   **khĂ´ng** kiá»ƒm `Rows.Count`.
        //   â‡’ Client gá»­i má»™t dĂ²ng **má»›i** trong `DataSet` vá»‘n cĂ³ sáºµn cá»™t `ROMSID` â‡’ cĂ¢u `select` tráº£ **0 dĂ²ng** â‡’
        //     `IndexOutOfRangeException` thĂ´, khĂ´ng pháº£i mĂ£ lá»—i nghiá»‡p vá»¥. Thuá»™c nhĂ³m **44 site tráº§n trá»¥i** cá»§a #814.
        //
        // đŸ”´đŸ”´đŸ”´ **`select @@Identity` â€” CA THá»¨ BA, VĂ€ Láº¦N NĂ€Y Äáº¾M ÄÆ¯á»¢C Cáº¢ Táº¦NG**
        //   `string strSqlGetROMSID = @"select @@Identity ROMSID;"` rá»“i `iROMSID` Ä‘Æ°á»£c dĂ¹ng Ä‘á»ƒ `select` láº¡i dĂ²ng vá»«a
        //   chĂ¨n, vĂ  **chĂ­nh dĂ²ng Ä‘Ă³** cung cáº¥p má»i giĂ¡ trá»‹ cho cĂ¢u `insert â€¦ into` DB kho (`_dbWH.ExecQuery(â€¦,`
        //   `"@Km", dtDB_â€¦_Main.**Rows[0]**["Km"], â€¦)`).
        //   â‡’ Náº¿u `@@IDENTITY` tráº£ id cá»§a má»™t **trigger** (nĂ³ khĂ´ng an toĂ n pháº¡m vi), cĂ¢u `select` láº¡i tráº£ **0 dĂ²ng**
        //     â‡’ `Rows[0]` **ná»•**. Hai lá»—i **cá»™ng hÆ°á»Ÿng**: id sai + `Rows[0]` tráº§n.
        //   â‡’ Theo luáº­t "láº§n thá»© ba thĂ¬ Ä‘i tĂ¬m hĂ m lĂ m ÄĂNG", **Ä‘Ă£ Ä‘áº¿m cáº£ táº§ng**:
        //     **`@@Identity` = 152 chá»—** (bá» dĂ²ng comment) Â· **`SCOPE_IDENTITY()` = 3 chá»—**
        //       (`Inventory.Quote.cs:1282` Â· `Service01.cs:6927` Â· `Service01.cs:7844`).
        //     â‡’ Táº§ng **biáº¿t** hĂ m Ä‘Ăºng, chá»‰ dĂ¹ng á»Ÿ **3/155** chá»—. Con sá»‘ nĂ y giá»‘ng há»‡t trĂªn mĂ¡y 150 (**3**).
        //   đŸ”´ ÄĂ¡ng chĂº Ă½ nháº¥t trong 152: `BizCarSv.Common.cs:469` vĂ  `CampaignMarketing/BizCarSv.Seq.cs:26` dĂ¹ng
        //     `delete {0} where AutoID = **@@Identity**; select @@Identity Tid;` â€” **xoĂ¡ theo `@@Identity`** trong bá»™
        //     sinh `Tid`. Ghi lĂ m **Ä‘áº§u má»‘i cáº§n Ä‘á»c riĂªng**, chÆ°a Ä‘á»c trá»n nĂªn **chÆ°a káº¿t luáº­n**.
        // âª `--//[mylock]` Ä‘áº·t sau tham chiáº¿u báº£ng á»Ÿ cáº£ hai cĂ¢u (Ä‘Ăºng chá»—).
        // đŸ“Œ Mini: `GET`/`POST /api/romaintancesettings` â€” upsert theo `ROMSID` **cĂ³ kiá»ƒm tá»“n táº¡i** (nguá»“n khĂ´ng kiá»ƒm),
        //   chá»n nhĂ¡nh theo **giĂ¡ trá»‹** `ROMSID` chá»© khĂ´ng theo sá»± tá»“n táº¡i cá»§a cá»™t, vĂ  khĂ´ng nhĂºng chuá»—i vĂ o SQL.
        app.MapGet("/api/romaintancesettings", async (AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var dl = (dealerCode ?? "").Trim();
            var items = await db.RoMaintanceSettings.Where(x => x.OrgId == t.OrgId)
                .Where(x => dl.Length == 0 || x.DealerCode == dl)
                .OrderBy(x => x.Km)
                .Select(x => new { x.Id, x.ROMSID, x.Km, x.Maintances, x.DealerCode, x.FlagActive, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/romaintancesettings", async (RoMaintanceSettingSaveDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var lines = dto.Items ?? new List<RoMaintanceSettingDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "khong co dong nao de luu" });
            // #1003: nguon Ser_MST_ROMaintanceSetting_Save guard Maintances<0 va Km<0 (Ser_MST_ROMaintanceSetting_Save_InvalidValue) â€” port cu thieu ca hai.
            foreach (var l in lines)
            {
                if (l.Km is < 0)
                    return Results.BadRequest(new { error = "Ser_MST_ROMaintanceSetting_Save_InvalidValue", detail = "Km khong duoc am.", l.ROMSID });
                if (!string.IsNullOrWhiteSpace(l.Maintances) && int.TryParse(l.Maintances, out var qty) && qty < 0)
                    return Results.BadRequest(new { error = "Ser_MST_ROMaintanceSetting_Save_InvalidValue", detail = "So luong hang muc bao duong khong duoc am.", l.ROMSID });
            }
            var updated = 0; var inserted = 0; var notFound = new List<long>();
            // #1099: nguon Ser_MST_ROMaintanceSetting_Save ghi CA LogLUDateTime lan LogLUBy (chi 2 cot nay,
            // bang khong co CreatedDate/CreatedBy) â€” port cu chi wire LogLUDateTime, thieu han LogLUBy.
            var by1099 = (partnerUserCode ?? "system").Trim();
            foreach (var l in lines)
            {
                // Guard NGUON THIEU: nguon chon nhanh SUA chi bang Columns.Contains(ROMSID) roi doc Rows[0] khong kiem.
                if (l.ROMSID is > 0)
                {
                    var cur = await db.RoMaintanceSettings
                        .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROMSID == l.ROMSID!.Value);
                    if (cur is null) { notFound.Add(l.ROMSID!.Value); continue; }
                    cur.Km = l.Km; cur.Maintances = l.Maintances;
                    if (!string.IsNullOrWhiteSpace(l.FlagActive)) cur.FlagActive = l.FlagActive!;
                    cur.LogLUDateTime = DateTime.UtcNow; cur.LogLUBy = by1099;
                    updated++;
                }
                else
                {
                    var next = await db.RoMaintanceSettings.Where(x => x.OrgId == t.OrgId)
                        .Select(x => (long?)x.ROMSID).MaxAsync() ?? 0L;
                    db.RoMaintanceSettings.Add(new RoMaintanceSetting
                    {
                        OrgId = t.OrgId, ROMSID = next + 1, Km = l.Km, Maintances = l.Maintances,
                        DealerCode = dto.DealerCode, FlagActive = l.FlagActive ?? "1",
                        LogLUDateTime = DateTime.UtcNow, LogLUBy = by1099,
                    });
                    inserted++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated, inserted, notFoundCount = notFound.Count, notFound,
                sourceBakesClientValueIntoSql = "#846: nguon dung ... where (1=1) and t.ROMSID = (nhay don)@strROMSID(nhay don) roi StringUtils.Replace(..., @strROMSID, dt_Input.Rows[i][ROMSID].ToString()) => KHONG phai tham so: placeholder nam TRONG CAP NHAY DON va bi thay bang Replace chuoi, gia tri den tu DataSet do CLIENT gui len => BE MAT SQL INJECTION. Cung ho canh bao BAKE-PARAM-MIX nhung o day KHONG co tron param â€” la BAKE THUAN, nen khong guard nao chet cam; thu hong la RANH GIOI du-lieu/ma-lenh",
                sameFunctionAlsoDoesItRight = "doi chieu: CHINH ham nay o khoi sau lai dung DUNG tham so â€” _dbMain.ExecQuery(strSql_Get_Ser_ROWW_Main, @ROMSID, iROMSID) => HAI CACH VIET DOI LAP cach nhau chua toi 100 dong trong CUNG MOT HAM",
                branchChosenByColumnExistenceNotValue = "nhanh SUA duoc chon boi if (dt_Input.Columns.Contains(ROMSID)) â€” tuc chi can CO COT, bat ke gia tri rong hay khong ton tai trong DB. Ngay trong nhanh do: DataRow dr = dt_Get.Rows[0] KHONG kiem Rows.Count => client gui mot dong MOI trong DataSet von co san cot ROMSID thi cau select tra 0 dong => IndexOutOfRangeException tho. Thuoc nhom 44 site tran trui cua #814",
                atAtIdentityThirdOccurrenceWithLayerCount = "select @@Identity ROMSID â€” CA THU BA (sau #844, #845). Lan nay DEM CA TANG: @@Identity = 152 cho (bo dong comment) con SCOPE_IDENTITY() = 3 cho (Inventory.Quote.cs:1282, Service01.cs:6927, Service01.cs:7844) => tang BIET ham dung, chi dung o 3/155 cho. Con so nay giong het tren may 150 (3)",
                identityBugCompoundsWithBareRows0 = "hai loi CONG HUONG: iROMSID duoc dung de select lai dong vua chen, va CHINH dong do cung cap moi gia tri cho cau insert sang DB kho (_dbWH.ExecQuery(..., @Km, dtDB_Main.Rows[0][Km], ...)). Neu @@IDENTITY tra id cua mot TRIGGER thi cau select tra 0 dong => Rows[0] NO",
                seqGeneratorDeletesByAtAtIdentity = "DAU MOI CAN DOC RIENG (chua doc tron nen CHUA ket luan): BizCarSv.Common.cs:469 va CampaignMarketing/BizCarSv.Seq.cs:26 dung delete {0} where AutoID = @@Identity; select @@Identity Tid; â€” XOA THEO @@Identity trong bo sinh Tid",
                mylockPlacedCorrectly846 = "AM TINH: --//[mylock] dat sau tham chieu bang o ca hai cau (dung cho)",
                twoMachinesVerified846 = "md5 chuan hoa KHOP may 150: Get 0fff7da7, Save 2cbe74b7",
            });
        }).RequireAuthorization();

        app.MapDelete("/api/servicemodels/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.ServiceModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_Model_NotFound", modelCode = c });
            // Guard cua NGUON (CheckModelForDelete) â€” NHUNG chay tren CUNG nguon voi lenh xoa, khac nguon.
            var inUse = await db.ServiceCars.CountAsync(x => x.OrgId == t.OrgId && x.ModelCode == c);
            if (inUse > 0)
            {
                return Results.Conflict(new
                {
                    error = "ErrCarSv.Ser_Mst_Model_Delete_UserAnother", modelCode = c, carCount = inUse,
                    guardReadsDifferentDbThanDelete = "#845 DANG MOI: nguon goi CheckModelForDelete(_dbDealer, ...) â€” helper tra Ser_Car theo (ModelID, DealerCode) tren DB DAI LY â€” nhung than xoa chay _dbMain.ExecQuery va _dbWH.ExecQuery, KHONG he dung _dbDealer. Neu DB dai ly rong / chua dong bo / la dai ly khac thi guard DI QUA, con xe dang tham chieu model o Main va WH thanh MO COI. Guard va hanh dong NHIN HAI NGUON DU LIEU KHAC NHAU. Khac #819 (khong co guard) va khac #844 (helper cung nhan dbAction nhung duoc truyen DUNG DB) â€” o day guard CO MAT nhung TRO SAI NGUON",
                });
            }
            db.ServiceModels.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                modelCode = c,
                twoWebServicesPointAtTwoGenerations = "#845: HTCWSCarSv/WSCarSv.asmx.cs:2419/:2495/:2533 tro vao _biz.Ser_Mst_Model_{Create,Update,Import}_New20200203 con TERP.WSCarSv/App_Code/WSCarSv.cs:2882/:3136/:3265 tro vao ban THUONG. CUNG MOT TEN WebMethod, HAI MAY CHU WS, HAI HANH VI. Day KHONG phai ban cu chet: ca hai deu LIVE, chi khac CONG VAO => client goi vao TERP.WSCarSv nhan the he CU. Khac khuon TVAN (nang version = clone + repoint controller) vi o do MOT vo boc duoc tro lai, con o day HAI vo boc song song va chi MOT duoc tro lai",
                plainGenerationMissesColumnAndGuard = "ban thuong THIEU mot cot va mot guard: Create_New20200203 ghi them Rows[0][ModelCode] = strModelCode, co throw Raise khi thieu strModelCode, va goi Mst_CarModelStd_CheckDB(..., Flag.Yes, Flag.Active) (model phai co trong DANH MUC CHUAN). Ban Create thuong KHONG ghi ModelCode va KHONG co guard nao => model tao qua TERP.WSCarSv nam trong bang voi ModelCode rong/NULL va khong duoc doi chieu danh muc chuan. Ban moi con mo _dbDealer (3 CSDL); ban thuong chi _dbMain + _dbWH",
                emptyCheckRegionThirdTimeInARow = "#region // Check: cua ban thuong CHI chua string strTDate = ... => rong ve nghiep vu. LAN THU BA lien tiep gap khuon nay (#841 Ser_CustomerCareBth, #843 Mst_Param_Create, nay Ser_Mst_Model_Create). Theo luat lan-thu-ba-di-tim-ham-lam-DUNG: DA TIM DUOC o #844 (Ser_MST_CustomerType_* â€” ca ba ham deu co guard that, guard xoa tra bang tham chieu). Tu nay so cum master moi voi #844",
                atAtIdentitySecondOccurrence = "select @@Identity ModelID â€” CA THU HAI sau #844, cung khuon: id lay xong duoc gan thang vao dt_Ser_Mst_Model_WH.Rows[0][ModelID] => trigger bat ky la ban WH lech id",
                strangeVocabularyInGuardHelper = "trong CheckModelForDelete, bien giu ket qua Ser_Car lai ten dtCusType â€” chep nguyen tu CheckCustomerTypeForDelete (#844), quen doi ten",
                refines331MeasurementRule = "TINH CHINH luat do cua #331: lan nay CA HAI phia deu dung sed s/[[:space:]]//g ma md5 van khac (29a74da8 vs 4c74c50d) trong khi diff RONG. Nguyen nhan: phia laptop chay echo \"$B\" | sed | md5sum (command substitution CAT newline cuoi), phia 150 chay sed -n ... | sed | md5sum (GIU). Khong chi can CONG THUC chuan hoa dung, ma phai la dung CUNG MOT DUONG ONG o ca hai may",
                twoMachinesVerified845 = "Delete b8730c17 va CheckModelForDelete 7f421dc0 KHOP; Create va Create_New20200203 diff chuan hoa = 0 dong",
            });
        }).RequireAuthorization();

        // ===== đŸ”´đŸ”´đŸ”´ #940 VĂ THEO `Ser_Mst_Model_Import_New20200203` (LIVE, `Master.cs:3428`) â€” THáº¾ Há»† THáº¬T ÄANG CHáº Y =====
        // #845 Ä‘Ă£ xĂ¡c Ä‘á»‹nh: HTCWSCarSv (host chĂ­nh, Ä‘ang deploy) trá» WebMethod `Ser_Mst_Model_Import` vĂ o thĂ¢n
        // `â€¦_New20200203`, KHĂ”NG pháº£i báº£n tráº§n â€” endpoint cÅ© á»Ÿ Ä‘Ă¢y port theo báº£n TRáº¦N (thiáº¿u guard) vĂ¬ chÆ°a Ä‘á»c ká»¹
        // #845 lĂºc viáº¿t. Báº£n `_New20200203` cĂ³ BA khĂ¡c biá»‡t cáº§n vĂ¡:
        //   1) Guard `TradeMarkCode`/`ModelName` khĂ´ng rá»—ng (mĂ£ lá»—i nguá»“n VAY tá»« `Ser_Mst_Service_Import` â€” há» #414
        //      "tá»« vá»±ng láº¡", giá»¯ Ă NGHÄ¨A khĂ´ng giá»¯ TĂN MĂƒ Lá»–I sai theo).
        //   2) `ModelCode` khĂ´ng rá»—ng â€” Rá»’I PHáº¢I Tá»’N Táº I trong danh má»¥c chuáº©n `Mst_CarModelStd` (ACTIVE) qua
        //      `Mst_CarModelStd_CheckDB(..., FlagExistToCheck=Yes, FlagActiveListToCheck=Active)` â€” model KHĂ”NG cĂ³
        //      trong danh má»¥c chuáº©n thĂ¬ import bá»‹ tá»« chá»‘i.
        // â ï¸ Nguá»“n upsert theo **`(ModelName, DealerCode)`** (khĂ´ng pháº£i `ModelCode`) â€” giá»¯ nguyĂªn khoĂ¡ `ModelCode`
        //    cá»§a Mini (Ä‘Ă£ Ä‘Ăºng tá»« trÆ°á»›c, an toĂ n hÆ¡n â€” trĂ¡nh hai dĂ²ng cĂ¹ng `ModelCode` khĂ¡c `ModelName`), CHá»ˆ vĂ¡
        //    thĂªm 2 guard cĂ²n thiáº¿u, khĂ´ng Ä‘á»•i khoĂ¡ upsert (rá»§i ro trĂ¹ng `ModelCode` náº¿u Ä‘á»•i theo nguá»“n).
        app.MapPost("/api/servicemodels/import", async (ServiceModelImportDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o Ä‘á»ƒ nháº­p." });
            var errors = new List<object>();
            var seen = new HashSet<string>();
            int created = 0, updated = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; var line = i + 1;
                var code = (r.ModelCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(r.TradeMarkCode)) { errors.Add(new { line, error = "Ser_Mst_Model_Import_TradeMarkCodeNotEmty" }); continue; }
                if (string.IsNullOrWhiteSpace(r.ModelName)) { errors.Add(new { line, code, error = "Ser_Mst_Model_Import_ModelNameNotEmty" }); continue; }
                if (string.IsNullOrEmpty(code)) { errors.Add(new { line, error = "Ser_Mst_Model_Import_ModelCodeNotEmty" }); continue; }
                var std = await db.CarModelStds.AnyAsync(m => m.OrgId == t.OrgId && m.ModelCode == code && m.FlagActive == "1");
                if (!std) { errors.Add(new { line, code, error = "Mst_CarModelStd_CheckDB_NotFound", note = "ModelCode chua co trong danh muc chuan Mst_CarModelStd" }); continue; }
                if (!seen.Add(code)) { errors.Add(new { line, code, error = "MĂ£ model bá»‹ trĂ¹ng trong file nháº­p." }); continue; }
                var ex = await db.ServiceModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == code);
                // #1182 SUA BUG THAT: nguon Ser_Mst_Model_Import_New20200203 (BizCarSv.Master.cs:3428+170-174 tao,
                // +212-214 sua) ghi du 4 cot nhat ky khi tao va cap LogLUDateTime/LogLUBy khi sua â€” port cu chua
                // tung dong cot nao.
                var by1182 = (partnerUserCode ?? "system").Trim(); var now1182 = DateTime.Now;
                if (ex is not null)
                {
                    ex.ModelName = r.ModelName; ex.TradeMarkCode = r.TradeMarkCode; ex.ProductionCode = r.ProductionCode; ex.DealerCode = r.DealerCode; ex.FlagActive = "1";
                    ex.LogLUDateTime = now1182; ex.LogLUBy = by1182;
                    updated++;
                }
                else
                {
                    db.ServiceModels.Add(new ServiceModel { OrgId = t.OrgId, ModelCode = code, ModelName = r.ModelName, TradeMarkCode = r.TradeMarkCode, ProductionCode = r.ProductionCode, DealerCode = r.DealerCode, FlagActive = "1",
                        CreatedDate = now1182, CreatedBy = by1182, LogLUDateTime = now1182, LogLUBy = by1182 });
                    created++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, created, updated, errorCount = errors.Count, errors,
                upsertKeyDiffersFromSource = "Nguon upsert theo (ModelName, DealerCode); Mini giu khoa ModelCode (an toan hon, khong doi de tranh trung ModelCode khac ModelName)." });
        }).RequireAuthorization();


        // ===== Xuáº¥t kho phá»¥ tĂ¹ng dá»‹ch vá»¥ (ServiceStockOut header-detail â€” port 1:1 FrmSerInventoryAccStockOut01, TCMotor) =====
        // â›” #378 Há»¢P NHáº¤T SONG SINH Ser_Inv_StockOut (khuĂ´n #340): báº£n chuáº©n = PartStockOut. GET Ä‘á»c báº£n chuáº©n (giá»¯ hĂ¬nh JSON cÅ©:
        //   ReceiverCode = CusID, Status "Confirmed"/"Draft" â†” mĂ£ "3"/"1"); má»i lá»‡nh GHI tráº£ 400 kĂ¨m route má»›i. Seeder #377 Ä‘Ă£ chĂ©p dá»¯ liá»‡u cÅ©.
        app.MapGet("/api/servicestockouts", async (AppDbContext db, ITenantContext t, string? q, string? status) =>
        {
            var query = db.PartStockOuts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.StockOutNo.Contains(q!) || (x.CusID != null && x.CusID.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(status)) { var st = status == "Confirmed" ? "3" : status == "Draft" ? "1" : status; query = query.Where(x => x.Status == st); }
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.StockOutNo, ReceiverCode = x.CusID, x.StockOutDate, x.StockOutType, Status = x.Status == "3" ? "Confirmed" : x.Status == "1" ? "Draft" : x.Status, StatusCode = x.Status,
                TotalQty = db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && l.StockOutId == x.Id).Sum(l => (decimal?)l.Quantity) ?? 0,
                TotalAmount = db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && l.StockOutId == x.Id).Sum(l => (decimal?)l.TotalPrice) ?? 0,
                x.DealerCode, x.CusID, x.UserCode, x.TruckNo,  x.CreatedAt,   // #1443 Â§12
                lines = db.PartStockOutLines.Count(l => l.OrgId == t.OrgId && l.StockOutId == x.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/stockouts" });
        }).RequireAuthorization();


        app.MapPost("/api/servicestockouts", (ServiceStockOutDto dto) => Results.BadRequest(new { error = "Phiáº¿u xuáº¥t kho Ä‘Ă£ há»£p nháº¥t vĂ o báº£n chuáº©n Ser_Inv_StockOut: /api/stockouts (+ /{no}/execute|post|reject).", route = "/api/stockouts", page = "/stockout.html" })).RequireAuthorization();


        // Doanh thu BĂN NGOĂ€I tá»« phiáº¿u xuáº¥t thÆ°á»ng â€” port 1:1 hai khá»‘i #tbl_Ser_Inv_StockOut_PartOut
        // vĂ  #tbl_Ser_Inv_StockOut_ShellOut cá»§a bĂ¡o cĂ¡o tá»•ng há»£p (BizCarSv.HTC.BaoCaoTongHop).
        // â ï¸ Nguá»“n tĂ¡ch Dáº¦U NHá»T khá»i PHá»¤ TĂ™NG báº±ng má»™t danh sĂ¡ch mĂ£ Cá»¨NG trong biz, khĂ´ng pháº£i cá» trĂªn master.
        app.MapGet("/api/report/stockout-revenue", async (
            AppDbContext db, ITenantContext t, DateTime? from, DateTime? to) =>
        {
            // Danh sĂ¡ch mĂ£ dáº§u nhá»›t hardcode trong biz nguá»“n â€” giá»¯ nguyĂªn Ä‘á»ƒ sá»‘ liá»‡u khá»›p bĂ¡o cĂ¡o cÅ©.
            var shellPartCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "D001", "D002", "D003", "D004", "D005", "D006", "D007", "D008", "0510000441", "0520000611" };

            // Nguá»“n lá»c: Status='3' (Ä‘Ă£ xuáº¥t) + StockOutType='2' (phiáº¿u xuáº¥t thÆ°á»ng) + khoáº£ng ngĂ y xuáº¥t.
            var headers = db.PartStockOuts.Where(o => o.OrgId == t.OrgId && o.Status == "3" && o.StockOutType == "2");
            if (from.HasValue) headers = headers.Where(o => o.StockOutDate >= from);
            if (to.HasValue) headers = headers.Where(o => o.StockOutDate <= to);
            var headerIds = await headers.Select(o => o.Id).ToListAsync();

            var lines = await db.PartStockOutLines
                .Where(l => l.OrgId == t.OrgId && headerIds.Contains(l.StockOutId))
                .Select(l => new { l.PartCode, l.PartName, l.Quantity, Amount = l.TotalPrice }).ToListAsync();   // #378 báº£n chuáº©n: TotalPrice

            var shellLines = lines.Where(l => shellPartCodes.Contains(l.PartCode)).ToList();
            var partLines = lines.Where(l => !shellPartCodes.Contains(l.PartCode)).ToList();

            return Results.Ok(new
            {
                from, to,
                partAmountOut = partLines.Sum(l => l.Amount),     // phá»¥ tĂ¹ng bĂ¡n ngoĂ i
                shellAmountOut = shellLines.Sum(l => l.Amount),   // dáº§u nhá»›t bĂ¡n ngoĂ i
                totalAmountOut = lines.Sum(l => l.Amount),
                partLineCount = partLines.Count,
                shellLineCount = shellLines.Count
            });
        }).RequireAuthorization();


        app.MapGet("/api/servicestockouts/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && l.StockOutId == h.Id)
                .Select(l => new { l.PartCode, l.PartName, l.Quantity, l.Price, Vat = l.VAT, Amount = l.TotalPrice, l.DealerCode, l.PartID /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { h.StockOutNo, Status = h.Status == "3" ? "Confirmed" : h.Status == "1" ? "Draft" : h.Status, count = lines.Count, lines, mergedInto = "/api/stockouts", h.StockOutType, stockOutDate = h.StockOutDate.ToString("yyyy-MM-dd") /*merge session-a*/  });
        }).RequireAuthorization();


        // XĂ¡c nháº­n xuáº¥t kho: kiá»ƒm tá»“n Ä‘á»§ Táº¤T Cáº¢ dĂ²ng trÆ°á»›c, rá»“i TRá»ª Tá»’N ServicePart (all-or-nothing).
        app.MapPost("/api/servicestockouts/{no}/confirm", (string no) => Results.BadRequest(new { error = "Phiáº¿u xuáº¥t kho Ä‘Ă£ há»£p nháº¥t vĂ o báº£n chuáº©n Ser_Inv_StockOut: /api/stockouts (+ /{no}/execute|post|reject).", route = $"/api/stockouts/{no}/execute + /post" })).RequireAuthorization();


        // ===== Nháº­p kho phá»¥ tĂ¹ng dá»‹ch vá»¥ (ServiceStockIn header-detail â€” port 1:1 FrmSerInventoryAccStockIn, TCMotor) =====
        // â›” #378 Há»¢P NHáº¤T SONG SINH Ser_Inv_StockIn (khuĂ´n #340): báº£n chuáº©n = PartStockIn. SupplierCode = SupplierID, TotalAmount = Î£ AfterTax.
        // ===== đŸ”´đŸ”´đŸ”´ #892 â€” `Ser_Mst_Part_GetForSupplierPaymentSave` (chá»n dĂ²ng nháº­p kho Ä‘á»ƒ láº­p phiáº¿u chi tráº£ NCC) â€” **1436/`2800 (51,4%)**
        // `BizCarSv.Inventory.StockOut.cs:15064` (181 dĂ²ng), LIVE. **3B khá»›p cáº£ hai cĂ¢y**. HĂ ng Ä‘á»£i **29**.
        //
        // đŸ”´đŸ”´đŸ”´ **`si.DealerCode = '@strDealerCode'` â€” BAKE QUA `StringUtils.Replace`, KHĂ”NG THAM Sá» HOĂ**:
        //   trong khi `strPartCodeList`/`strStockInNoList` Ä‘á»u Ä‘i Ä‘Ăºng `SqlUtils.BuildClause` (tham sá»‘ hoĂ¡), riĂªng
        //   `strDealerCode` â€” chá»‰ qua `StandardizeParam` (khĂ´ng lá»c kĂ½ tá»±) â€” Ä‘Æ°á»£c nhĂ©t vĂ o NGOáº¶C ÄÆ N literal SQL.
        //   CĂ¹ng há» #886/#887/#889 (má»™t tham sá»‘ bá»‹ bá» sĂ³t khá»i tham sá»‘ hoĂ¡ trong khi cĂ¡c tham sá»‘ anh em Ä‘á»u Ä‘Ăºng).
        // đŸ”´đŸ”´đŸ”´ **Tá»’N KHO Bá» NHĂ‚N Báº¢N THEO Tá»ªNG LĂ” NHáº¬P â€” `GROUP BY` CHá»¨A Cá»˜T KHĂ”NG Náº°M TRONG ÄIá»€U KIá»†N JOIN**:
        //     `join Ser_Inv_StockBalance sb on sb.DealerCode = t.DealerCode and sb.PartID = t.PartID`
        //     `group by sb.PartID, sb.DealerCode, **t.StockInID**` âŸµ **StockInID khĂ´ng xuáº¥t hiá»‡n trong ON**
        //   â‡’ náº¿u má»™t phá»¥ tĂ¹ng tá»«ng nháº­p qua **N lĂ´** (N `StockInID` khĂ¡c nhau), `SUM(sb.InStockQuantity)` â€” vá»‘n lĂ 
        //   **tá»•ng tá»“n kho DUY NHáº¤T cá»§a phá»¥ tĂ¹ng Ä‘Ă³** â€” bá»‹ **láº·p láº¡i N Láº¦N**, má»—i láº§n gáº¯n vá»›i má»™t lĂ´ nháº­p khĂ¡c nhau.
        //   â‡’ MĂ n chá»n dĂ²ng Ä‘á»ƒ láº­p phiáº¿u chi tráº£ **hiá»ƒn thá»‹ "tá»“n kho" bá»‹ thá»•i phá»“ng gáº¥p N láº§n** cho phá»¥ tĂ¹ng nháº­p
        //   nhiá»u lĂ´, dĂ¹ sá»‘ tá»“n tháº­t khĂ´ng Ä‘á»•i. KhĂ¡c #872 (subquery thiáº¿u tÆ°Æ¡ng quan lĂ m Máº¤T dĂ²ng) â€” Ä‘Ă¢y lĂ  NHĂ‚N dĂ²ng
        //   giá»¯ nguyĂªn giĂ¡ trá»‹ (biáº¿n thá»ƒ má»›i cá»§a há» #410/#414: `GROUP BY` má»™t cá»™t khĂ´ng tham gia `ON` = phĂ³ng Ä‘áº¡i sá»‘ liá»‡u tá»•ng há»£p, khĂ´ng pháº£i máº¥t dĂ²ng).
        // âª `PriceAfterVAT = Price + Price*(VAT/100)` â€” cĂ´ng thá»©c VAT ÄĂNG (khĂ´ng dĂ­nh `/100` má»™t mĂ¬nh nhÆ° #860).
        // âª `left join Ser_Mst_Location` â€” catalog LEFT JOIN, khĂ´ng máº¥t dĂ²ng (#410 trĂ¡nh Ä‘Ăºng).
        // đŸ“Œ Mini: `GET /api/servicestockins/for-supplier-payment` â€” tham sá»‘ hoĂ¡ `dealerCode`, vĂ  vĂ¬ MiniHTC lÆ°u
        // tá»“n kho Má»˜T giĂ¡ trá»‹/phá»¥ tĂ¹ng (khĂ´ng tĂ¡ch theo lĂ´ nháº­p) nĂªn KHĂ”NG dĂ­nh bug nhĂ¢n báº£n â€” ghi rĂµ Ä‘á»ƒ khĂ´ng ai
        // hiá»ƒu nháº§m lĂ  "Ä‘Ă£ sá»­a engine tá»“n kho theo lĂ´", chá»‰ lĂ  mĂ´ hĂ¬nh dá»¯ liá»‡u khĂ¡c tá»« Ä‘áº§u.
        app.MapGet("/api/servicestockins/for-supplier-payment", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCodeList, string? stockInNoList) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Can dealerCode." });
            var partCodes = (partCodeList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var stockInNos = (stockInNoList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            var heads = await db.ServiceStockIns.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealerCode
                && (stockInNos.Count == 0 || stockInNos.Contains(x.StockInNo))).AsNoTracking().ToListAsync();
            var headIds = heads.Select(x => x.Id).ToList();
            var lines = await db.ServiceStockInLines.Where(x => x.OrgId == t.OrgId && headIds.Contains(x.ServiceStockInId)
                && (partCodes.Count == 0 || partCodes.Contains(x.PartCode))).AsNoTracking().ToListAsync();
            var partCodesInLines = lines.Select(x => x.PartCode).Distinct().ToList();
            var parts = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && partCodesInLines.Contains(x.PartCode)).AsNoTracking().ToListAsync();

            var items = lines.Select(l =>
            {
                var head = heads.First(h => h.Id == l.ServiceStockInId);
                var part = parts.FirstOrDefault(p => p.PartCode == l.PartCode);
                return new
                {
                    dealerCode = head.DealerCode, l.PartCode, partName = part?.PartName, unit = part?.Unit,
                    head.StockInNo, l.Price, l.Vat,
                    priceAfterVat = l.Price + l.Price * (l.Vat / 100m),
                    qtyInventory = part?.Quantity ?? 0,   // #892: MOT gia tri/phu tung â€” KHONG nhan ban theo lo (khac loi nguon)
                    locationCode = (string?)null,          // Mini chua mo hinh hoa vi tri XUAT rieng cho man nay
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                onlyExistsOnBoth892 = "#892: Ser_Mst_Part_GetForSupplierPaymentSave â€” BizCarSv.Inventory.StockOut.cs:15064, LIVE ca hai cay. Hang doi 29",
                dealerCodeInjection = "si.DealerCode = @strDealerCode BAKE qua StringUtils.Replace, KHONG tham so hoa â€” cung ho #886/#887/#889, trong khi PartCodeList/StockInNoList deu dung SqlUtils.BuildClause",
                stockQtyMultipliedPerBatch = "TON KHO BI NHAN BAN THEO TUNG LO NHAP: group by sb.PartID, sb.DealerCode, t.StockInID nhung StockInID KHONG nam trong dieu kien JOIN (ON chi co DealerCode+PartID) => SUM(InStockQuantity) â€” von la TONG DUY NHAT cua phu tung â€” bi LAP LAI N LAN neu phu tung nhap qua N lo khac nhau. Bien the moi cua ho #410/#414: GROUP BY mot cot khong tham gia ON = PHONG DAI so lieu tong hop (khong phai mat dong nhu #872)",
                miniSidestepsBugByDataModel = "Mini luu ton kho MOT gia tri/phu tung (ServicePart.Quantity), khong tach theo StockInID, nen KHONG dinh bug nhan ban â€” day la khac biet MO HINH DU LIEU tu dau, khong phai da sua engine tinh ton kho theo lo",
            });
        }).RequireAuthorization();

        app.MapGet("/api/servicestockins", async (AppDbContext db, ITenantContext t, string? q, string? status) =>
        {
            var query = db.PartStockIns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.StockInNo.Contains(q!) || (x.SupplierID != null && x.SupplierID.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(status)) { var st = status == "Confirmed" ? "3" : status == "Draft" ? "1" : status; query = query.Where(x => x.Status == st); }
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.StockInNo, SupplierCode = x.SupplierID, x.DealerCode, x.StockInDate, Status = x.Status == "3" ? "Confirmed" : x.Status == "1" ? "Draft" : x.Status, StatusCode = x.Status,
                TotalAmount = db.PartStockInLines.Where(l => l.OrgId == t.OrgId && l.StockInId == x.Id).Sum(l => (decimal?)l.AfterTax) ?? 0,
                lines = db.PartStockInLines.Count(l => l.OrgId == t.OrgId && l.StockInId == x.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/stockins" });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #994 `SerStockInGetMaxStockInNo`/`_V2` (LIVE Cáº¢ HAI, BizCarSv.Inventory.StockIn.cs:4107/4233) =====
        // TRACE 2 Cá»”NG WS: `HTCWSCarSv/WSCarSv.asmx.cs:14721` gá»i `_V2` (CĂ“ lá»c `like '%'+yymmdd(hĂ´m nay)+'%'`);
        // `TERP.WSCarSv/App_Code/WSCarSv.cs:21377` gá»i báº£n TRáº¦N (KHĂ”NG lá»c ngĂ y) â€” ÄĂNG khuĂ´n bug Ä‘Ă£ phĂ¡t hiá»‡n á»Ÿ
        // `SerOrderPartGetMaxOrderNo`/`_V2` (#601/#604): hai cá»•ng Sá»NG cáº¥p sá»‘ theo HAI LUáº¬T khĂ¡c nhau trĂªn CĂ™NG
        // má»™t báº£ng â‡’ cá»•ng "theo ngĂ y" luĂ´n cáº¥p sá»‘ NHá» HÆ N cá»•ng "toĂ n bá»™" Ä‘Ă£ dĂ¹ng â‡’ TRĂ™NG Sá» CHá»¨NG Tá»ª cĂ³ há»‡ thá»‘ng,
        // khĂ´ng cáº§n Ä‘ua tranh. Cáº£ hai báº£n cĂ²n dĂ¹ng `with(nolock)` + `MAX()` trĂªn CHUá»–I (khĂ´ng nguyĂªn tá»­, khĂ´ng Ă©p
        // kiá»ƒu sá»‘) + lá»c `LEN` qua `BuildClause` (rá»—ng â‡’ máº¥t Ä‘iá»u kiá»‡n #410).
        // đŸ“Œ Port AN TOĂ€N (nhÆ° #601 Ä‘Ă£ lĂ m cho OrderPart): lá»c Ä‘Ăºng Ä‘áº¡i lĂ½, Ă©p kiá»ƒu sá»‘ khi so sĂ¡nh, khĂ´ng dĂ¹ng `LIKE`
        // trĂªn sá»‘ chá»©ng tá»«, vĂ  khĂ´ng phĂ¢n biá»‡t "trong ngĂ y"/"toĂ n bá»™" (chá»‰ Má»˜T luáº­t, trĂ¡nh chĂ­nh bug nguá»“n máº¯c pháº£i).
        app.MapGet("/api/servicestockins/next-number", async (AppDbContext db, ITenantContext t, string dealerCode, int stockInNoLength = 10) =>
        {
            var dc = (dealerCode ?? "").Trim();
            if (dc.Length == 0) return Results.BadRequest(new { error = "Can dealerCode." });
            var candidates = await db.ServiceStockIns
                .Where(x => x.OrgId == t.OrgId && x.DealerCode == dc && x.StockInNo.Length == stockInNoLength)
                .Select(x => x.StockInNo).ToListAsync();
            // So theo PHAN SO (khong LIKE theo ngay, khong MAX() chuoi tho) â€” tranh ca hai bug nguon.
            var maxNo = candidates.Where(s => long.TryParse(s, out _)).Select(long.Parse).DefaultIfEmpty(0).Max();
            return Results.Ok(new
            {
                dealerCode = dc, stockInNoLength, maxStockInNo = maxNo == 0 ? null : maxNo.ToString(),
                nextStockInNo = (maxNo + 1).ToString().PadLeft(stockInNoLength, '0'),
                onlyExistsOnMachine150_994 = "#994: SerStockInGetMaxStockInNo/_V2 â€” BizCarSv.Inventory.StockIn.cs:4107/4233",
                twoLiveGatewaysTwoLaws = "HTCWSCarSv goi _V2 (loc like yymmdd hom nay); TERP.WSCarSv/App_Code goi ban TRAN (khong loc ngay) â€” TRUNG SO CHUNG TU CO HE THONG khi hai cong cung chay, dung khuon bug da phat hien o SerOrderPartGetMaxOrderNo/_V2 (#601/#604). Port CHI dung MOT luat (khong LIKE ngay, khong nolock, ep so) de khong ke thua bug nao trong hai ban nguon.",
                noAtomicGuarantee = "Van co khoang ho dua tranh giua doc-max va ghi (chua co unique constraint tren (DealerCode, StockInNo) trong Seeder) â€” ghi lai nhu nguon, khong khang dinh da vĂ¡ triet de.",
            });
        }).RequireAuthorization();


        // Táº¡o phiáº¿u nháº­p (header + dĂ²ng; tĂ­nh Amount=Qty*Price + tá»•ng).
        app.MapPost("/api/servicestockins", (ServiceStockInDto dto) => Results.BadRequest(new { error = "Phiáº¿u nháº­p kho Ä‘Ă£ há»£p nháº¥t vĂ o báº£n chuáº©n Ser_Inv_StockIn: /api/stockins (+ /{no}/execute|post|reject).", route = "/api/stockins", page = "/stockin.html" })).RequireAuthorization();


        app.MapGet("/api/servicestockins/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId && l.StockInId == h.Id)
                .Select(l => new { l.PartCode, l.PartName, l.Quantity, l.Price, Vat = l.VAT, ActualLocationCode = l.Location, TotalBeforeVat = l.BeforeTax, VatAmount = l.AfterTax - l.BeforeTax, Amount = l.AfterTax }).ToListAsync();
            return Results.Ok(new { h.StockInNo, Status = h.Status == "3" ? "Confirmed" : h.Status == "1" ? "Draft" : h.Status, count = lines.Count, lines, mergedInto = "/api/stockins" });
        }).RequireAuthorization();


        // XĂ¡c nháº­n nháº­p kho: Draft->Confirmed + Cá»˜NG Tá»’N vĂ o ServicePart (tĂ­ch há»£p tháº­t).
        app.MapPost("/api/servicestockins/{no}/confirm", (string no) => Results.BadRequest(new { error = "Phiáº¿u nháº­p kho Ä‘Ă£ há»£p nháº¥t vĂ o báº£n chuáº©n Ser_Inv_StockIn: /api/stockins (+ /{no}/execute|post|reject).", route = $"/api/stockins/{no}/execute + /post" })).RequireAuthorization();


        app.MapGet("/api/stockdocs/statuses", () => Results.Ok(new
        {
            statuses = stockDocStatusSourceCodes.Select(kv => new { status = kv.Key, sourceCode = kv.Value }),
            voidStatuses = stockDocVoidStatuses,
            note = "Adjustment(4) vĂ  Rejected(5) bá»‹ loáº¡i khá»i má»i bĂ¡o cĂ¡o kho; Confirmed(3) má»›i lĂ  'Ä‘Ă£ duyá»‡t'."
        })).RequireAuthorization();


        // Huá»· / Ä‘iá»u chá»‰nh PHIáº¾U NHáº¬P. Náº¿u phiáº¿u Ä‘Ă£ duyá»‡t (Ä‘Ă£ cá»™ng tá»“n) thĂ¬ pháº£i TRá»ª Láº I tá»“n.
        app.MapPost("/api/servicestockins/{no}/void", (string no) => Results.BadRequest(new { error = "Phiáº¿u nháº­p kho Ä‘Ă£ há»£p nháº¥t vĂ o báº£n chuáº©n Ser_Inv_StockIn: /api/stockins (+ /{no}/execute|post|reject).", route = $"/api/stockins/{no}/reject" })).RequireAuthorization();


        // Huá»· / Ä‘iá»u chá»‰nh PHIáº¾U XUáº¤T. Náº¿u phiáº¿u Ä‘Ă£ duyá»‡t (Ä‘Ă£ trá»« tá»“n) thĂ¬ pháº£i Cá»˜NG Láº I tá»“n.
        app.MapPost("/api/servicestockouts/{no}/void", (string no) => Results.BadRequest(new { error = "Phiáº¿u xuáº¥t kho Ä‘Ă£ há»£p nháº¥t vĂ o báº£n chuáº©n Ser_Inv_StockOut: /api/stockouts (+ /{no}/execute|post|reject).", route = $"/api/stockouts/{no}/reject" })).RequireAuthorization();


        // ===== Nháº­p phá»¥ tĂ¹ng ná»£ tá»« Excel (port 1:1 FrmImportSerPartOO â€” TCMotor DMSCarSv/Services) =====
        // Nguá»“n: btnImportExcel_Click (validate) + btnSave_Click (gá»i partService.SerPartOOCreate tá»«ng dĂ²ng).
        // â ï¸ Excel gá»‘c Ä‘á»c báº±ng ExcelImport.Query(file, "A2") â‡’ HEADER á» DĂ’NG 2, khĂ´ng pháº£i dĂ²ng 1.
        //    Client pháº£i parse Excel rá»“i POST danh sĂ¡ch dĂ²ng vĂ o Ä‘Ă¢y (API nháº­n JSON, khĂ´ng nháº­n file .xls).
        // Äáº·c tĂ­nh quan trá»ng cá»§a nguá»“n: validate TOĂ€N Bá»˜ cĂ¡c dĂ²ng TRÆ¯á»C, chá»‰ 1 dĂ²ng sai lĂ  Dá»ªNG Háº²N,
        // khĂ´ng lÆ°u dĂ²ng nĂ o (all-or-nothing) â€” trĂ¡nh nháº­p ná»­a vá»i.
        app.MapPost("/api/servicepartoos/import", async (
            ImportPartOORequest request,
            AppDbContext database,
            ITenantContext tenant,
            System.Security.Claims.ClaimsPrincipal httpUser,
            string? partnerUserCode) =>
        {
            var importRows = request.Rows ?? new List<ImportPartOORowDto>();
            // Nguá»“n: file rá»—ng â†’ "File excel import khĂ´ng cĂ³ dá»¯ liá»‡u"
            if (importRows.Count == 0)
                return Results.BadRequest(new { error = "File excel import khĂ´ng cĂ³ dá»¯ liá»‡u" });

            // --- Pha 1: validate Táº¤T Cáº¢ cĂ¡c dĂ²ng (khĂ´ng ghi gĂ¬ xuá»‘ng DB) ---
            foreach (var row in importRows)
            {
                var validationError = ValidatePartOOImportRow(row);
                if (validationError is not null) return Results.BadRequest(new { error = validationError });
            }

            // --- Pha 2: mĂ£ phá»¥ tĂ¹ng pháº£i Tá»’N Táº I trong há»‡ thá»‘ng (nguá»“n tra Mst_Part theo danh sĂ¡ch PartCode) ---
            var importedPartCodes = importRows
                .Select(row => row.PartCode.Trim().ToUpperInvariant())
                .Distinct()
                .ToList();
            var knownPartCodes = await database.ServiceParts
                .Where(part => part.OrgId == tenant.OrgId && importedPartCodes.Contains(part.PartCode))
                .Select(part => part.PartCode)
                .ToListAsync();

            if (knownPartCodes.Count == 0)
                return Results.BadRequest(new { error = "Danh sĂ¡ch phá»¥ tĂ¹ng import khĂ´ng cĂ³ trong há»‡ thá»‘ng" });

            var knownPartCodeSet = knownPartCodes.ToHashSet();
            // ===== đŸ”´ #427 CĂCH NGUá»’N TRA DANH Má»¤C: chuá»—i Ä‘iá»u kiá»‡n Dá»°NG TAY, vĂ  má»™t "báº£n vĂ¡" 2019
            //        chá»¯a TRIá»†U CHá»¨NG chá»© khĂ´ng chá»¯a NGUYĂN NHĂ‚N =====
            // Nguá»“n (`FrmImportSerPartOO`) gom mĂ£ phá»¥ tĂ¹ng Ä‘Ă£ khá»­ trĂ¹ng rá»“i **tá»± ná»‘i chuá»—i**:
            //     `strPartCodeList = "in |" + "A|B|C"`
            //     `// 20190528 ThĂªm dáº¥u | sau Ä‘k IN má»›i tĂ¬m Ä‘Æ°á»£c pháº§n tá»­ Ä‘áº§u tiĂªn. VD: "in |001CHU01|001CHU02"`
            //   rá»“i Ä‘Æ°a vĂ o `MstPartGet2GetPaging` vá»›i cá»¡ trang `Int32.MaxValue` (â‡’ láº¥y háº¿t, khĂ´ng phĂ¢n trang).
            //
            // đŸ”´ **HAI HĂ€M Dá»°NG Má»†NH Äá»€ CĂ“ QUY Æ¯á»C NGÆ¯á»¢C NHAU** â€” Ä‘Ă¢y má»›i lĂ  nguyĂªn nhĂ¢n tháº­t:
            //   Â· `SqlUtils.BuildClause`             (`DataUtils.cs:1074`) **ÄĂ’I** tiá»n tá»‘ toĂ¡n tá»­ (`"in â€¦"`, `"= â€¦"`);
            //     thiáº¿u tiá»n tá»‘ thĂ¬ nĂ³ **bá» im láº·ng** cáº£ má»‡nh Ä‘á» (lá»‡ #410).
            //   Â· `SqlUtils.BuildClauseConditionList` (`DataUtils.cs:1015`) **KHĂ”NG Ä‘á»c toĂ¡n tá»­**: nĂ³ cáº¯t chuá»—i theo
            //     dáº¥u phĂ¢n cĂ¡ch rá»“i tá»± dá»±ng danh sĂ¡ch IN tá»« **má»i** token.
            //   NgÆ°á»i viáº¿t truyá»n tiá»n tá»‘ `"in "` cho hĂ m **THá»¨ HAI** â‡’ token Ä‘áº§u thĂ nh `"IN A"` thay vĂ¬ `"A"`
            //   â‡’ **pháº§n tá»­ Ä‘áº§u tiĂªn cá»§a danh sĂ¡ch bá»‹ máº¥t**. Báº£n vĂ¡ 2019 thĂªm má»™t dáº¥u phĂ¢n cĂ¡ch Ä‘á»ƒ tiá»n tá»‘ tĂ¡ch
            //   thĂ nh token riĂªng â€” cá»©u Ä‘Æ°á»£c pháº§n tá»­ Ä‘áº§u, **nhÆ°ng chuá»—i rĂ¡c `IN` váº«n Ä‘i vĂ o SQL** nhÆ° má»™t giĂ¡ trá»‹
            //   trong danh sĂ¡ch á»Ÿ **má»i** truy váº¥n. Chá»¯a triá»‡u chá»©ng, Ä‘á»ƒ nguyĂªn nguyĂªn nhĂ¢n.
            //   â ï¸ ChĂº thĂ­ch trong nguá»“n chá»‰ ghi láº¡i **hiá»‡n tÆ°á»£ng** ("thĂªm dáº¥u | má»›i tĂ¬m Ä‘Æ°á»£c pháº§n tá»­ Ä‘áº§u"),
            //     khĂ´ng ghi vĂ¬ sao â€” nĂªn báº«y nĂ y cĂ²n nguyĂªn cho ngÆ°á»i sá»­a sau.
            // đŸ“Œ MiniHTC khĂ´ng dá»±ng chuá»—i Ä‘iá»u kiá»‡n nĂªn khĂ´ng dĂ­nh; ghi láº¡i vĂ¬ Ä‘Ă¢y lĂ  **báº«y chung cá»§a cáº£ há»‡**:
            //   trÆ°á»›c khi truyá»n má»™t chuá»—i Ä‘iá»u kiá»‡n, pháº£i biáº¿t hĂ m nháº­n nĂ³ thuá»™c **quy Æ°á»›c nĂ o**.
            var missingPartCodes = importedPartCodes.Where(code => !knownPartCodeSet.Contains(code)).ToList();
            var missingPartCode = missingPartCodes.FirstOrDefault();
            if (missingPartCode is not null)
                return Results.BadRequest(new
                {
                    // ThĂ´ng Ä‘iá»‡p giá»¯ 1:1 vá»›i nguá»“n (nguá»“n chá»‰ bĂ¡o Má»˜T mĂ£).
                    error = $"MĂ£ phá»¥ tĂ¹ng '{missingPartCode}' khĂ´ng cĂ³ trong há»‡ thá»‘ng!",
                    // Bá»• sung KHĂ”NG lá»‡ch hĂ nh vi: liá»‡t kĂª háº¿t Ä‘á»ƒ sá»­a má»™t láº§n thay vĂ¬ nháº­p láº¡i nhiá»u lÆ°á»£t.
                    missingPartCodes,
                    conditionBuilderNote = "Nguá»“n dá»±ng tay chuá»—i \"in |A|B\" cho BuildClauseConditionList â€” hĂ m "
                        + "nĂ y KHĂ”NG Ä‘á»c toĂ¡n tá»­, nĂªn tiá»n tá»‘ 'in' trá»Ÿ thĂ nh má»™t GIĂ TRá» rĂ¡c trong danh sĂ¡ch IN. "
                        + "Báº£n vĂ¡ 2019 thĂªm dáº¥u phĂ¢n cĂ¡ch chá»‰ cá»©u Ä‘Æ°á»£c pháº§n tá»­ Ä‘áº§u bá»‹ máº¥t, khĂ´ng bá» Ä‘Æ°á»£c giĂ¡ trá»‹ rĂ¡c.",
                });

            // --- Pha 2b (#383): 3 luáº­t biz `Ser_Part_OO_Create` mĂ  SerPartOOCreate Ă¡p cho Tá»ªNG dĂ²ng â€” kiá»ƒm háº¿t TRÆ¯á»C khi ghi (all-or-nothing).
            // --- Pha 3: má»i dĂ²ng há»£p lá»‡ â†’ táº¡o phá»¥ tĂ¹ng ná»£ (nguá»“n gá»i Ser_Part_OO_Create tá»«ng dĂ²ng) ---
            // #1181 SUA BUG THAT: nguon Ser_Part_OO_Create (BizCarSv.Service.cs:15795+150-154) ghi du 4 cot nhat
            // ky khi tao â€” cong import Mini chua tung dong dau nao, khac han POST /api/servicepartoos don le (#1081).
            var by1181 = (partnerUserCode ?? "system").Trim(); var now1181 = DateTime.Now;
            foreach (var row in importRows)
            {
                var rowPlate = row.OOPlateNo.Trim();
                var rowOwed = decimal.Parse(row.SoLuongNo.Trim());
                var rowReturned = string.IsNullOrWhiteSpace(row.SoLuongTra) ? 0 : decimal.Parse(row.SoLuongTra.Trim());
                if (rowOwed <= 0) return Results.BadRequest(new { error = "Pháº£i nháº­p sá»‘ lÆ°á»£ng ná»£", plate = rowPlate, part = row.PartCode });
                if (rowPlate.Length < 8 || rowPlate.Length > 10) return Results.BadRequest(new { error = "Biá»ƒn sá»‘ pháº£i tá»« 8 Ä‘áº¿n 10 kĂ½ tá»±!", plate = rowPlate });
                if (rowReturned > rowOwed) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng tráº£ khĂ´ng Ä‘Æ°á»£c lá»›n hÆ¡n sá»‘ lÆ°á»£ng ná»£!", plate = rowPlate, part = row.PartCode });
            }

            // --- Pha 3: má»i dĂ²ng há»£p lá»‡ â†’ ghi phá»¥ tĂ¹ng ná»£ vĂ o Báº¢N CHUáº¨N PartBackorder (#383; nguá»“n gá»i SerPartOOCreate tá»«ng dĂ²ng).
            //     KhoĂ¡ nguá»“n (PartID, OOPlateNo) â‡’ dĂ²ng trĂ¹ng khoĂ¡ cáº­p nháº­t dĂ²ng Ä‘Ă£ cĂ³ thay vĂ¬ táº¡o báº£n thá»© hai.
            var createdCount = 0; var updatedCount = 0;
            var importUser = httpUser.Identity?.Name ?? "system"; var importNow = DateTime.Now;
            foreach (var row in importRows)
            {
                var plate = row.OOPlateNo.Trim().ToUpperInvariant();
                var code = row.PartCode.Trim().ToUpperInvariant();
                var target = database.PartBackorders.Local.FirstOrDefault(x => x.OrgId == tenant.OrgId && x.OOPlateNo == plate && x.PartCode == code)
                    ?? await database.PartBackorders.FirstOrDefaultAsync(x => x.OrgId == tenant.OrgId && x.OOPlateNo == plate && x.PartCode == code);
                if (target is null)
                {
                    target = new PartBackorder { OrgId = tenant.OrgId, OOPlateNo = plate, PartCode = code, CreatedDate = importNow, CreatedBy = importUser };
                    database.PartBackorders.Add(target); createdCount++;
                }
                else updatedCount++;
                target.SoLuongNo = decimal.Parse(row.SoLuongNo.Trim());
                target.SoLuongTra = string.IsNullOrWhiteSpace(row.SoLuongTra) ? 0 : decimal.Parse(row.SoLuongTra.Trim());
                target.LoaiXe = row.LoaiXe; target.CVDV = row.CVDV; target.GhiChu = row.GhiChu;
                target.DealerCode = request.DealerCode?.Trim().ToUpperInvariant();
                target.NgayDatHang = ParseOptionalDate(row.NgayDatHang);
                target.NgayVeDuKien = ParseOptionalDate(row.NgayVeDuKien);
                target.NgayHenTra = ParseOptionalDate(row.NgayHenTra);
                target.LogLUDateTime = importNow; target.LogLUBy = importUser;
            }
            await database.SaveChangesAsync();

            return Results.Ok(new { imported = createdCount, updated = updatedCount, message = "ÄĂ£ táº¡o phá»¥ tĂ¹ng ná»£ thĂ nh cĂ´ng" });
        }).RequireAuthorization();


        // ===== Phá»¥ tĂ¹ng ná»£/chá» giao theo xe â€” â›” #383 Há»¢P NHáº¤T SONG SINH Ser_Part_OO: báº£n chuáº©n = PartBackorder (/api/partbackorders).
        // GET Ä‘á»c báº£n chuáº©n, giá»¯ hĂ¬nh JSON cÅ© (QtyNeeded = SoLuongNo, QtyFulfilled = SoLuongTra, Status suy ra Open/Fulfilled â€” nguá»“n KHĂ”NG cĂ³
        // mĂ£ phiáº¿u OONo hay tráº¡ng thĂ¡i; OONo tráº£ null). GHI tráº£ 400 kĂ¨m route má»›i: nguá»“n tráº£ hĂ ng báº±ng cĂ¡ch Sá»¬A SoLuongTra (Ser_Part_OO_Update).
        // ===== â›” #789 ÄĂNH CHĂNH #491 (`Ser_Part_OO_Get` â†” `_WH`) =====
        // `BizCarSv.Service.cs:14874-15112` md5 `a9c96b05` (225 dĂ²ng) â†” `BizCarSv.WH.cs:27177-27414` md5 `d11b3b00` (222 dĂ²ng).
        // #491 ghi *"cáº·p `_WH` khĂ¡c **Ä‘Ăºng má»™t dĂ²ng khoáº£ng tráº¯ng**"*. DIFF chuáº©n hoĂ¡ trá»n hĂ m cho tháº¥y **khĂ´ng pháº£i**:
        //   Â· nhiá»u dĂ²ng khĂ¡c **khoáº£ng tráº¯ng** (`,string` vs `, string`; `,"zzzzâ€¦"` vs `, "zzzzâ€¦"`), khĂ´ng pháº£i má»™t;
        //   Â· vĂ  má»™t khĂ¡c biá»‡t **tháº­t sá»± cĂ³ nghÄ©a khi tra sá»± cá»‘**: báº£n Ä‘áº¡i lĂ½ dĂ¹ng `TError.**ErrCarSv**.Ser_Part_OO_Get`,
        //     báº£n kho dĂ¹ng `TError.**ErrCarSv_WH**.Ser_Part_OO_Get_WH` â€” **hai lá»›p háº±ng mĂ£ lá»—i khĂ¡c nhau** (#788 Ä‘áº¿m Ä‘Æ°á»£c
        //     `ErrCarSv_WH` xuáº¥t hiá»‡n **128** láº§n toĂ n táº§ng).
        // â‡’ Káº¿t luáº­n "tÆ°Æ¡ng Ä‘Æ°Æ¡ng vá» **nghiá»‡p vá»¥**" váº«n Ä‘Ăºng; cĂ¢u chá»¯ "khĂ¡c Ä‘Ăºng má»™t dĂ²ng khoáº£ng tráº¯ng" thĂ¬ **sai** vĂ  Ä‘Ă£ sá»­a.
        //
        // đŸ”´đŸ”´ **Bá»” SUNG â€” Ă” Lá»ŒC "CĂ’N Ná»¢ KHĂCH" CHá»ˆ CĂ“ TĂC Dá»¤NG Má»˜T CHIá»€U**
        //   `string zzzzClauseWhereIsConNoKhach = "";`
        //   `if (strIsConNoKhach == TConst.Flag.Active) zzzzClauseWhereIsConNoKhach = "and t.SoLuongConNoKhach > 0";`
        //   â‡’ Chá»n **"CĂ³"** (`"1"`) thĂ¬ lá»c Ä‘Ăºng. Chá»n **"KhĂ´ng"** (`"0"`) â€” hoáº·c báº¥t ká»³ giĂ¡ trá»‹ nĂ o khĂ¡c â€” thĂ¬ má»‡nh Ä‘á»
        //     **rá»—ng** â‡’ **tráº£ Táº¤T Cáº¢**, gá»“m cáº£ dĂ²ng cĂ²n ná»£. NgÆ°á»i dĂ¹ng tÆ°á»Ÿng Ä‘ang xem "phá»¥ tĂ¹ng Ä‘Ă£ tráº£ háº¿t cho khĂ¡ch",
        //     thá»±c táº¿ Ä‘ang xem **toĂ n bá»™**.
        //   đŸ“Œ #491 cĂ³ ghi "chá»‰ báº­t khi = 1" nhÆ°ng **chÆ°a nĂªu há»‡ quáº£**; Ä‘Ă¢y lĂ  chá»— khĂ¡c nhau giá»¯a *mĂ´ táº£ cÆ¡ cháº¿* vĂ 
        //     *nĂ³i ra cĂ¡i ngÆ°á»i dĂ¹ng nhĂ¬n tháº¥y*. Ghi bá»• sung, khĂ´ng pháº£i phĂ¡t hiá»‡n má»›i vá» cÆ¡ cháº¿.
        // đŸ”´ TĂªn cá»™t nguyĂªn vÄƒn: `SoLuongConNoKhach` (tiáº¿ng Viá»‡t khĂ´ng dáº¥u) â€” giá»¯ Ä‘Ăºng khi tra cá»©u.
        // ===== đŸ”´ #491 Bá»” SUNG Bá»˜ Lá»ŒC THáº¬T Cá»¦A `Ser_Part_OO_Get` (`BizCarSv.Service.cs:14874`) =====
        // âª Cáº·p `_WH` (`WH.cs:27177`) khĂ¡c **Ä‘Ăºng má»™t dĂ²ng khoáº£ng tráº¯ng** â‡’ tÆ°Æ¡ng Ä‘Æ°Æ¡ng; Ä‘Ă³ng thĂªm má»™t ca cá»§a
        //   #484 (**cĂ²n 11**).
        //
        // âª **KIá»‚M TRA Ă‚M TĂNH QUAN TRá»ŒNG (#410)** â€” thoáº¡t nhĂ¬n tÆ°á»Ÿng báº«y nhÆ°ng KHĂ”NG pháº£i:
        //   NÄƒm tham sá»‘ tĂªn `â€¦Pattern` (`OOPlateNo` Â· `PartCode` Â· `PartName` Â· `CVDV` Â· `GhiChu`) Ä‘i qua
        //   `SqlUtils.BuildClause` â€” vá»‘n **ÄĂ’I toĂ¡n tá»­ á»Ÿ Ä‘áº§u chuá»—i**, thiáº¿u lĂ  **bá» im láº·ng**.
        //   Truy tá»›i chá»— gá»i (`MstPartService.cs:1428`): giĂ¡ trá»‹ Ä‘Æ°á»£c bá»c báº±ng `Util.GenLikeCondition2Percent(x)`,
        //   vĂ  hĂ m Ä‘Ă³ (`TERP.HTCClient/Common/Util.cs:81`) tráº£ **`"like %{0}%"`** â€” **CĂ“** toĂ¡n tá»­ â‡’ Ä‘iá»u kiá»‡n CHáº Y.
        //   â‡’ Ghi láº¡i Ä‘á»ƒ lÆ°á»£t sau khá»i bĂ¡o Ä‘á»™ng nháº§m. **NhÆ°ng** pháº£i kĂ¨m má»™t sá»± tháº­t khĂ¡c:
        // đŸ”´ **BA bá»™ lá»c CHáº¾T-THEO-NGÆ¯á»œI-Gá»ŒI**: cĂ¹ng lá»i gá»i Ä‘Ă³ truyá»n `""` cho `strCVDVPattern`,
        //   `strLoaiXePattern` vĂ  `strGhiChuPattern` â‡’ ba Ă´ lá»c nĂ y **khĂ´ng bao giá» cháº¡y tá»« mĂ n hiá»‡n cĂ³**
        //   (Ä‘Ăºng lá»‡ #466: "cháº¿t" lĂ  thuá»™c tĂ­nh cá»§a Tá»ªNG NGÆ¯á»œI Gá»ŒI, khĂ´ng pháº£i cá»§a cĂ¢u SQL).
        // â ï¸ `strLoaiXePattern` lĂ  ngoáº¡i lá»‡ vá» CĂCH dá»±ng: nĂ³ dĂ¹ng `BuildClauseConditionSingle(â€¦, "like", â€¦)`
        //   â‡’ **tá»± cáº¥p toĂ¡n tá»­**, giĂ¡ trá»‹ bind nguyĂªn vÄƒn â€” khĂ¡c háº³n nÄƒm cĂ¡i kia. Ba lá»‘i dá»±ng trong má»™t hĂ m.
        // đŸ”´ Ă” lá»c **"cĂ²n ná»£ khĂ¡ch"** chá»‰ báº­t khi tham sá»‘ báº±ng `Flag.Active` (**"1"**), vĂ  khi Ä‘Ă³ thĂªm
        //   `and t.SoLuongConNoKhach > 0` â€” Ä‘iá»u kiá»‡n Ä‘áº·t trĂªn **cá»™t tĂ­nh á»Ÿ báº£ng táº¡m**, khĂ´ng pháº£i cá»™t gá»‘c.
        //   MiniHTC chÆ°a cĂ³ cá»™t Ä‘Ă³ â‡’ Ă¡nh xáº¡ sang `QtyNeeded - QtyFulfilled > 0` vĂ  **nĂªu cá»**, khĂ´ng láº·ng láº½ Ä‘á»•i nghÄ©a.
        // â ï¸ `PartID`/`DealerCode` dĂ¹ng `BuildClauseConditionList(â€¦, "|")` â‡’ **danh sĂ¡ch IN**, má»i token lĂ  GIĂ TRá»
        //   (khĂ´ng Ä‘á»c toĂ¡n tá»­) â€” ngÆ°á»i gá»i truyá»n "= X" vĂ o Ä‘Ă¢y thĂ¬ "=" thĂ nh má»™t mĂ£.
        app.MapGet("/api/servicepartoos", async (AppDbContext db, ITenantContext t, string? part, string? plate,
            string? status, string? partCodes, string? dealerCodes, string? loaiXe, string? cvdv, string? ghiChu,
            string? isConNoKhach) =>
        {
            var query = db.PartBackorders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(part)) query = query.Where(x => x.PartCode.Contains(part!.ToUpper()) || (x.PartName != null && x.PartName.Contains(part!)));
            if (!string.IsNullOrWhiteSpace(plate)) query = query.Where(x => x.OOPlateNo == plate);
            if (status == "Open") query = query.Where(x => x.SoLuongTra < x.SoLuongNo);
            else if (status == "Fulfilled") query = query.Where(x => x.SoLuongTra >= x.SoLuongNo);
            // #491: hai Ă´ danh sĂ¡ch IN (nguá»“n tĂ¡ch báº±ng "|", KHĂ”NG Ä‘á»c toĂ¡n tá»­).
            if (!string.IsNullOrWhiteSpace(partCodes))
            {
                var codes = partCodes!.Split((char)124, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();
                if (codes.Count > 0) query = query.Where(x => codes.Contains(x.PartCode));
            }
            if (!string.IsNullOrWhiteSpace(dealerCodes))
            {
                var codes = dealerCodes!.Split((char)124, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();
                if (codes.Count > 0) query = query.Where(x => x.DealerCode != null && codes.Contains(x.DealerCode));
            }
            // #491: ba Ă´ mĂ  mĂ n hiá»‡n cĂ³ cá»§a nguá»“n truyá»n rá»—ng â‡’ á»Ÿ nguá»“n lĂ  CHáº¾T-theo-ngÆ°á»i-gá»i; MiniHTC cho dĂ¹ng tháº­t.
            if (!string.IsNullOrWhiteSpace(loaiXe)) query = query.Where(x => x.LoaiXe != null && x.LoaiXe.Contains(loaiXe!.Trim()));
            if (!string.IsNullOrWhiteSpace(cvdv)) query = query.Where(x => x.CVDV != null && x.CVDV.Contains(cvdv!.Trim()));
            if (!string.IsNullOrWhiteSpace(ghiChu)) query = query.Where(x => x.GhiChu != null && x.GhiChu.Contains(ghiChu!.Trim()));
            // #491: "cĂ²n ná»£ khĂ¡ch" â€” nguá»“n chá»‰ báº­t khi tham sá»‘ = "1" (Flag.Active).
            var conNoKhachApplied = isConNoKhach == "1";
            if (conNoKhachApplied) query = query.Where(x => x.SoLuongNo - x.SoLuongTra > 0);
            var items = await query.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new
                {
                    OONo = (string?)null, x.PartCode, x.PartName, PlateNo = x.OOPlateNo, QtyNeeded = x.SoLuongNo, QtyFulfilled = x.SoLuongTra,
                    remaining = x.SoLuongNo - x.SoLuongTra, Note = x.GhiChu, Status = x.SoLuongTra >= x.SoLuongNo ? "Fulfilled" : "Open",
                    x.LoaiXe, x.CVDV, x.DealerCode, x.NgayDatHang, x.NgayVeDuKien, x.NgayHenTra,
                    createdAt = x.CreatedDate.ToString("yyyy-MM-dd"),
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy   // #1318 Â§12
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, openCount = items.Count(i => i.Status == "Open"), items, mergedInto = "/api/partbackorders", conNoKhachApplied, conNoKhachMappedTo = "QtyNeeded - QtyFulfilled > 0", conNoKhachSourceColumn = "SoLuongConNoKhach (cot tinh o bang tam cua nguon)", patternParamsCarryOperator = true, deadForCallerFilters = new[] { "CVDV", "LoaiXe", "GhiChu" }, listFiltersAreInNotOperator = new[] { "partCodes", "dealerCodes" }, whTwinEquivalent = true, whTwinDiffIsNotOnlyWhitespace = "#789 DINH CHINH: #491 ghi cap _WH khac DUNG MOT dong khoang trang. DIFF chuan hoa tron ham cho thay con khac LOP HANG MA LOI (ban dai ly TError.ErrCarSv.Ser_Part_OO_Get vs ban kho TError.ErrCarSv_WH.Ser_Part_OO_Get_WH) va NHIEU dong khoang trang, chu khong phai mot. Nghiep vu van tuong duong", whUsesSeparateErrorClass = "#789: lop TError.ErrCarSv_WH.* xuat hien 128 lan toan tang (dem o #788) => hai khong gian ma loi cho cung mot nghiep vu; grep mot ten ma se bo sot nhanh kia", conNoKhachIsOneWayOnly = "#789: nguon viet zzzzClauseWhereIsConNoKhach = \"\" roi CHI gan \"and t.SoLuongConNoKhach > 0\" khi strIsConNoKhach == Flag.Active (=1). Moi gia tri khac â€” KE CA \"0\" (chi lay da tra het) â€” deu de menh de RONG => chon Khong thi tra TAT CA (ca con no lan het no), khong phai loc nguoc. O loc chi co tac dung MOT CHIEU" /*merge session-a*/  });
        }).RequireAuthorization();


        app.MapPost("/api/servicepartoos", (ServicePartOODto dto) => Results.BadRequest(new { error = "Phá»¥ tĂ¹ng ná»£ Ä‘Ă£ há»£p nháº¥t vĂ o báº£n chuáº©n Ser_Part_OO: /api/partbackorders (khoĂ¡ biá»ƒn sá»‘ + mĂ£ PT).", route = "/api/partbackorders", page = "/partbackorder.html" })).RequireAuthorization();


        app.MapPost("/api/servicepartoos/{no}/fulfill", (string no, ServicePartFulfillDto dto) => Results.BadRequest(new { error = "Nguá»“n tráº£ phá»¥ tĂ¹ng báº±ng cĂ¡ch cáº­p nháº­t SoLuongTra (Ser_Part_OO_Update): POST /api/partbackorders.", route = "/api/partbackorders" })).RequireAuthorization();


        // ===== Nháº­p phá»¥ tĂ¹ng hĂ ng loáº¡t tá»« Excel (port 1:1 FrmImportPart, TCMotor) â€” tĂ¡i dĂ¹ng ServicePart =====
        // #1176 SUA SAI PHAN LOAI #938: doc lai FrmImportPart.cs (CA HAI ban WinForm) xac nhan no goi THANG
        // _mstService.Ser_Mst_Part_Import(dt_Service.Copy()) â€” CUNG MOT ham nguon voi kenh WS "import-catalog"
        // (BizCarSv.Service.cs:5843), KHONG PHAI "hai kenh doc lap" nhu #938 tung ket luan. Luoi Excel WinForm
        // CO san hai cot GroupName/TypeName (FrmImportPart.cs:59-60, "Loai vat tu"/"Loai hang") â€” nguon AP DUNG
        // VO DIEU KIEN cho MOI caller: override theo TST_Mst_Part, guard PartGroup/PartType theo ten+dealer+active,
        // va dong bo Ser_Inv_PartPrice (khoa PartID+DateEffect=hom nay). Port cu (#256/#938) chi ghi 5/10 truong,
        // bo qua ca ba hanh vi tren VA audit-trail â€” vĂ¡ Ä‘á»§, Ä‘Ăºng khuĂ´n #1174/#1175.
        app.MapPost("/api/serviceparts/import", async (ServicePartImportDto dto, string? dealerCode,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o Ä‘á»ƒ nháº­p." });
            var dl = (dealerCode ?? "").Trim();
            var errors = new List<object>();
            // PhĂ¡t hiá»‡n trĂ¹ng mĂ£ trong lĂ´ nháº­p â€” nguá»“n `MSG_WARNING_DUPLICATE_PARTCODE` = "MĂ£ phá»¥ tĂ¹ng trĂ¹ng nhau".
            // ===== đŸ”´ #256 Cá» Ă KHĂ”NG thĂªm guard kĂ½ tá»± Ä‘áº·c biá»‡t á»Ÿ Ä‘Ă¢y =====
            // Báº£n Ä‘á»“ regex #249 liá»‡t kĂª `FrmImportPart.cs` lĂ  mĂ n "dĂ¹ng `regex.IsMatch`". NhÆ°ng má»Ÿ ra Ä‘á»c
            // (:110-114) thĂ¬ **cáº£ khá»‘i guard Bá» COMMENT**:
            //     `//if (this.regex.IsMatch(strPartCode))`
            //     `//{ Util.ShowWarningMsgBox(ErrorMessage.MSG_WARNING_KEYSPE_PARTCODE); return; }`
            // â‡’ nguá»“n **cá»‘ Ă½ táº¯t** kiá»ƒm kĂ½ tá»± Ä‘áº·c biá»‡t cho import PHá»¤ TĂ™NG (khĂ¡c `FrmImportService` vá»‘n cĂ²n Sá»NG,
            //   vĂ  khĂ¡c `FrmPartPriceImport` cÅ©ng cĂ²n Sá»NG). ThĂªm guard á»Ÿ Ä‘Ă¢y = **cháº·t hÆ¡n nguá»“n**, cháº·n nháº§m
            //   mĂ£ phá»¥ tĂ¹ng há»£p lá»‡ cá»§a NCC. Giá»¯ nguyĂªn, khĂ´ng vĂ¡. (md5 `cbd2ec62` â€” KHá»P 2 mĂ¡y.)
            var seen = new HashSet<string>();
            int created = 0, updated = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var line = i + 1;
                var code = (row.PartCode ?? "").Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(code)) { errors.Add(new { line, error = "Thiáº¿u mĂ£ phá»¥ tĂ¹ng." }); continue; }
                var vieName = row.VieName; var unit = row.Unit; var vat = row.VAT; var price = row.Price;
                var tst = await db.TstParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TSTPartCode == code);
                if (tst is not null) { vieName = tst.VieName; unit = tst.Unit; vat = tst.VAT; price = tst.TSTPrice; }
                if (string.IsNullOrWhiteSpace(vieName)) { errors.Add(new { line, code, error = "Ser_Mst_Part_Import_VieNameNotEmty" }); continue; }
                if (string.IsNullOrWhiteSpace(unit)) { errors.Add(new { line, code, error = "Ser_Mst_Part_Import_UnitNotEmty" }); continue; }
                if (price is null) { errors.Add(new { line, code, error = "Ser_Mst_Part_Import_PriceNotEmty" }); continue; }
                if (row.MinQuantity is null) { errors.Add(new { line, code, error = "Ser_Mst_Part_Import_MinQuantityNotEmty" }); continue; }
                if (row.Cost is null) { errors.Add(new { line, code, error = "Ser_Mst_Part_Import_CostNotEmty" }); continue; }
                if (vat is null) { errors.Add(new { line, code, error = "Ser_Mst_Part_Import_VATNotEmty" }); continue; }
                if (!seen.Add(code)) { errors.Add(new { line, code, error = "MĂ£ phá»¥ tĂ¹ng bá»‹ trĂ¹ng trong file nháº­p." }); continue; }
                var group = await db.PartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupName == row.GroupName && x.FlagActive == "1");
                if (group is null) { errors.Add(new { line, code, error = "Ser_Mst_Part_Import_PartGroupNotFound", row.GroupName }); continue; }
                var type = await db.SerPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TypeName == row.TypeName && x.FlagActive == "1");
                if (type is null) { errors.Add(new { line, code, error = "Ser_Mst_Part_Import_PartTypeNotFound", row.TypeName }); continue; }
                var ex = await db.ServiceParts.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PartCode == code && p.DealerCode == dl);
                var by1176 = (partnerUserCode ?? "system").Trim(); var now1176 = DateTime.Now;
                var isNewPart1176 = ex is null;
                if (ex is null) { ex = new ServicePart { OrgId = t.OrgId, PartCode = code, DealerCode = dl }; db.ServiceParts.Add(ex); created++; }
                else updated++;
                if (isNewPart1176) { ex.CreatedDate = now1176; ex.CreatedBy = by1176; }
                ex.LogLUDateTime = now1176; ex.LogLUBy = by1176;
                ex.EngName = row.EngName; ex.PartName = vieName; ex.Unit = unit; ex.Model = row.Model;
                ex.VAT = vat; ex.MinQuantity = row.MinQuantity.Value; ex.Cost = row.Cost.Value; ex.Price = price.Value;
                ex.PartGroupCode = group.GroupCode; ex.PartTypeID = type.Id; ex.FlagActive = "1";
                var priceRow = await db.PartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code && x.EffectiveDate == now1176.Date);
                var isNewPrice1176 = priceRow is null;
                if (priceRow is null) { priceRow = new PartPrice { OrgId = t.OrgId, PartCode = code, EffectiveDate = now1176.Date }; db.PartPrices.Add(priceRow); }
                priceRow.PartName = vieName; priceRow.Price = price.Value; priceRow.IsActive = "1";
                if (isNewPrice1176) { priceRow.CreatedDate = now1176; priceRow.CreatedBy = by1176; }
                priceRow.LogLUDateTime = now1176; priceRow.LogLUBy = by1176;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, created, updated, errorCount = errors.Count, errors,
                tstOverrideNote = "PartCode co trong TST_Mst_Part thi VieName/Unit/VAT/Price lay tu TST, bo qua gia tri Excel gui." });
        }).RequireAuthorization();


        // ===== Xe khĂ¡ch trong há»‡ thá»‘ng dá»‹ch vá»¥ (ServiceCar â€” port 1:1 FrmCarInfo, TCMotor) =====
        app.MapGet("/api/servicecars", async (AppDbContext db, ITenantContext t, string? q, string? model, string? active) =>
        {
            var query = db.ServiceCars.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.FrameNo.Contains(q!.ToUpper()) || (x.PlateNo != null && x.PlateNo.Contains(q!)) || (x.CusName != null && x.CusName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(model)) query = query.Where(x => x.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.FrameNo).Take(500).Select(x => new
            {
                x.FrameNo, x.PlateNo, x.EngineNo, x.ModelCode, x.ColorCode, x.TradeMark, x.ProductYear, x.CurrentKm, x.CusName, x.CusMobile, x.FlagActive,
                x.MemberCarID, x.DealerCode, x.CusID,
                // #222 Â§12: 8 trÆ°á»ng má»›i pháº£i chiáº¿u á»Ÿ Cáº¢ GET
                x.CarID, x.SalesCarID, x.DateBuyCar, x.InsNo, x.InsContractNo, x.InsStartDate, x.InsFinishedDate, x.Note, x.PlateColorCode, x.CurrentServiceDate,
                x.SerialNo, x.BatteryNo, x.ProductionCode,                                    // #333 Â§12
                x.CusConfirmedWarrantyDate, x.WarrantyExpiresDate, x.WarrantyKM,              // #333 Â§12
                warrantyRegistrationDate = x.WarrantyRegistrationDate.HasValue                // #334 Â§12
                    ? x.WarrantyRegistrationDate.Value.ToString("yyyy-MM-dd") : "",
                warrantyDate = x.WarrantyDate.HasValue ? x.WarrantyDate.Value.ToString("yyyy-MM-dd") : ""
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== đŸ”´ #333 MA TRáº¬N KĂNH â‡„ Cá»˜T cá»§a há» `ProcessSaveCar01` (`BizCarSv.Customer.cs`) =====
        // **NÄ‚M WebMethod LIVE** trong `WSCarSv.asmx.cs`, má»—i cĂ¡i dĂ¹ng má»™t biáº¿n thá»ƒ riĂªng ghi **cĂ¹ng báº£ng `Ser_Car`**:
        //   `SerCustomerCarSalesCreate_New20180817` (:20859) â†’ `â€¦_New20180817`
        //   `SerCustomerCarSalesCreate_SBHOnline`   (:20936) â†’ `â€¦_SBHOnline`
        //   `SerCustomerCarSync_FromPDI`            (:34830) â†’ `â€¦_FromPDI` **vĂ ** `â€¦_FromPDIExt`
        //   `CarSv_Ser_CustomerCar_SalesCreate_New20180622` (:37005) â” **cĂ¹ng** dĂ¹ng `â€¦_New20180622`
        //   `CarSv_Ser_CustomerCar_MBSCreate`               (:37099) â”˜
        //   Báº£n tráº§n `ProcessSaveCar01` chá»‰ Ä‘Æ°á»£c gá»i tá»« `WSCarSv.cs` (KHĂ”NG pháº£i codebehind `.asmx.cs`) â‡’ cháº¿t.
        //
        // Cá»™t NGOĂ€I 12 cá»™t chung â€” khĂ´ng kĂªnh nĂ o ghi Ä‘á»§:
        //   kĂªnh          | Serial | Battery | ModelID | 3 cá»™t báº£o hĂ nh | ProductionCode | Created* | LogLU*
        //   N20180817     |   âœ”    |    âœ”    |    â€“    |       â€“        |       â€“        |    â€“     |   â€“
        //   SBHOnline     |   âœ”    |    âœ”    |    â€“    |       âœ”        |       â€“        |    â€“     |   â€“
        //   FromPDI       |   âœ”    |    âœ”    |    âœ”    |       â€“        |       â€“        |    âœ”     |   â€“
        //   FromPDIExt    |   âœ”    |    âœ”    |    â€“    |       â€“        |       â€“        |    â€“     |   â€“  (SQL update)
        //   N20180622     |   â€“    |    â€“    |    âœ”    |       â€“        |       âœ”        |    â€“     |   âœ”
        //
        // đŸ”´ `_New20180622` lĂ  biáº¿n thá»ƒ **NGĂ€Y Má»I NHáº¤T** nhÆ°ng láº¡i lĂ  báº£n LIVE **DUY NHáº¤T KHĂ”NG** ghi
        //   `SerialNo`/`BatteryNo` â€” thĂªm má»™t láº§n "má»›i nháº¥t = Ä‘áº§y Ä‘á»§ nháº¥t" lĂ  SAI. NĂ³ cĂ²n phá»¥c vá»¥ **hai** WebMethod.
        // â ï¸ `FromPDIExt` ghi báº±ng **SQL `update â€¦ set t.SerialNo/t.BatteryNo`**, khĂ´ng qua DataTable â‡’ mĂ¡y quĂ©t
        //   Ä‘áº¿m cá»™t theo `["X"] =` tráº£ vá» **0 cá»™t** cho nĂ³. Bá»‘n dáº¡ng ghi cá»™t (lá»‡ #314) váº«n cĂ²n hiá»‡u lá»±c.
        // â ï¸ `VIN` **khĂ´ng pháº£i cá»™t ghi**: nguá»“n dĂ¹ng `row["VIN"]` lĂ m **cá»™t Äáº¦U VĂ€O** rá»“i gĂ¡n
        //   `newRow["FrameNo"] = row["VIN"]`. Máº«u quĂ©t `\["X"\]\s*=` báº¯t nháº§m cáº£ `row["VIN"] ==` (so sĂ¡nh)
        //   â‡’ Ä‘Ă£ siáº¿t thĂ nh `=[^=]`. CĂ¹ng loáº¡i lá»—i Ä‘áº¿m vá»›i #310/#314.
        //
        // ===== đŸ”´ #334 ÄÆ¯á»œNG **Sá»¬A** XE â€” `ProcessUpdateCar*` (`BizCarSv.zzzzCode.cs`) =====
        // TRACE TWIN theo ÄÆ¯á»œNG Gá»ŒI (lá»‡ #332), **hai** báº£n cĂ²n sá»‘ng trong codebehind `WSCarSv.asmx.cs`:
        //   `Ser_Customer_Update01_New20220926` (:7515)  â†’ `ProcessUpdateCar_New20220926`  â‡’ **24 cá»™t**
        //   `OS_Ser_Customer_Update01`          (:36073) â†’ `ProcessUpdateCar_New20210802`  â‡’ **21 cá»™t**
        //   Hai báº£n CHáº¾T: `Ser_Customer_Update01` (chá»‰ gá»i tá»« `WSCarSv.cs`, **khĂ´ng** pháº£i codebehind) vĂ 
        //     `â€¦_New20180619` (chá»‰ cĂ²n trong áº£nh chá»¥p cÅ© `.asmx.20210208/.20210412.cs`).
        //
        // đŸ”´ Ba cá»™t kĂªnh **OS (Ä‘á»‘i tĂ¡c)** KHĂ”NG sá»­a Ä‘Æ°á»£c, kĂªnh ná»™i bá»™ thĂ¬ cĂ³:
        //   `PlateColorCode` Â· `WarrantyExpiresDate` Â· `WarrantyKM`
        //   â‡’ Ä‘á»‘i tĂ¡c gá»i OS API khĂ´ng bao giá» Ä‘á»•i Ä‘Æ°á»£c mĂ u biá»ƒn vĂ  háº¡n báº£o hĂ nh má»Ÿ rá»™ng. CĂ¹ng báº£ng `Ser_Car`.
        //   (TrĂ¹ng mĂ´-tĂ­p #332/#333: **má»™t báº£ng, má»—i kĂªnh má»™t táº­p cá»™t**.)
        //
        // âœ… ÄĂƒ KIá»‚M `alColumnEffective`: khĂ¡c #331 (nÆ¡i danh sĂ¡ch Ä‘á»ƒ Rá»–NG = biáº¿n cháº¿t), hai báº£n nĂ y **cĂ³ náº¡p**
        //   danh sĂ¡ch, nĂªn táº­p cá»™t lÆ°u tháº­t = giao cá»§a (cá»™t Ä‘Æ°á»£c gĂ¡n) âˆ© (danh sĂ¡ch hiá»‡u lá»±c). ÄĂ£ trĂ­ch cáº£ hai
        //   vĂ  chĂºng **trĂ¹ng khĂ­t** táº­p cá»™t gĂ¡n (24 vĂ  21) â‡’ khĂ´ng cĂ³ cá»™t nĂ o bá»‹ Ă¢m tháº§m loáº¡i. Ghi láº¡i vĂ¬ náº¿u
        //   lá»‡ch thĂ¬ má»i con sá»‘ cá»™t á»Ÿ trĂªn Ä‘á»u sai.
        //
        // đŸ”´ Rá»–NG = **XOĂ** á»Ÿ Ä‘Æ°á»ng sá»­a: nguá»“n viáº¿t `if (!IsEmpty(x)) { ghi } else { ghi DBNull }` cho
        //   `ProductYear` Â· `WarrantyRegistrationDate` Â· `PlateColorCode` â€¦ â‡’ gá»­i lĂªn rá»—ng lĂ  **xoĂ¡ giĂ¡ trá»‹ cÅ©**,
        //   KHĂC nhĂ³m "rá»—ng = giá»¯ nguyĂªn" cá»§a lá»‹ch háº¹n (#323). Port gĂ¡n tháº³ng `ex.X = dto.X` â‡’ cĂ¹ng káº¿t quáº£.
        // â ï¸ `WarrantyRegistrationDate` nguá»“n `Convert.ToDateTime(...).ToString("yyyy-MM-dd")` â‡’ **Cáº®T cĂ²n NGĂ€Y**.
        //
        // Upsert theo sá»‘ khung (VIN). Guard km khĂ´ng giáº£m (chá»‰ tÄƒng hoáº·c giá»¯).
        // ===== đŸ”´ #458 TRA Cá»¨U XE KĂˆM Dá»® LIá»†U GHĂ‰P â€” `SerCarGet_New20210816` (`BizCarSv.Car.cs:1181`) =====
        // TRACE 4 Táº¦NG (khĂ´ng map theo tĂªn): nĂºt *"Cáº­p nháº­t TTKH"* cá»§a mĂ n bĂ¡o giĂ¡ lá»‹ch háº¹n
        //   (`Views/Appointment/FrmQuotationApp.cs:1955 btnCapNhatTTKH_Click`) â†’ `MstCarService.SerCarGet`
        //   (`:161`, 11 tham sá»‘) â†’ WS `SerCarGet` â†’ biz **`SerCarGet_New20210816`**.
        //   â ï¸ Trong `BizCarSv.Car.cs` CĂ’N má»™t hĂ m tĂªn tráº§n `SerCarGet` (`:967`) â€” **KHĂ”NG WebMethod nĂ o gá»i**
        //     (WS chá»‰ gá»i `_New20210816`, `_FromMemberNo`, `_WH`) â‡’ báº£n tráº§n **CHáº¾T**. ÄĂ¢y Ä‘Ăºng lĂ  trÆ°á»ng há»£p
        //     ngÆ°á»£c vá»›i #455: láº§n nĂ y báº£n MANG Háº¬U Tá» NGĂ€Y má»›i lĂ  báº£n sá»‘ng. â‡’ Chá»‰ `grep` nÆ¡i gá»i má»›i biáº¿t.
        //
        // đŸ”´ Káº¾T QUáº¢ SAI HĂŒNH Dáº NG á» NGUá»’N: cĂ¢u lá»‡nh chá»n `t.*` **vĂ ** `cus.*` â€” hai báº£ng dĂ¹ng chung nhiá»u tĂªn cá»™t
        //   (`DealerCode`, `CusID`, `CreatedAt`â€¦) â‡’ `DataTable` tá»± Ä‘á»•i tĂªn cá»™t trĂ¹ng thĂ nh `CusID1`, `DealerCode1`â€¦
        //   Form Ä‘á»c theo TĂN nĂªn thá»© tá»± cá»™t Ä‘á»•i lĂ  há»ng. Port tráº£ **Ä‘á»‘i tÆ°á»£ng lá»“ng** (`car` / `customer`) Ä‘á»ƒ
        //   khĂ´ng tĂ¡i hiá»‡n cĂ¡i báº«y Ä‘Ă³ â€” sai lá»‡ch **Cá» Ă**, ghi cá» `wildcardColumnCollisionInSource`.
        // đŸ”´ `inner join Ser_Customer cus on cus.DealerCode = t.DealerCode **and** cus.CusID = t.CusID` â€” ná»‘i HAI
        //   cá»™t vĂ  lĂ  INNER â‡’ xe cĂ³ khĂ¡ch thuá»™c **Ä‘áº¡i lĂ½ khĂ¡c** thĂ¬ **máº¥t háº³n lĂºc Äá»ŒC** (luáº­t #410).
        //   Äáº¿m vĂ  tráº£ `droppedByCustomerDealerMismatch`.
        // âª `left join ser_insurance` ná»‘i `InsNo` **vĂ ** `DealerCode`, WHERE khĂ´ng Ä‘á»¥ng tá»›i `sin` â‡’ LEFT cĂ²n Sá»NG.
        //   Ba `left join` danh má»¥c (tá»‰nh/huyá»‡n/model) cÅ©ng sá»‘ng. Kiá»ƒm tra Ă¢m tĂ­nh, ghi Ä‘á»ƒ khá»i soi láº¡i.
        // â ï¸ `#region // Check` cá»§a nguá»“n **Rá»–NG** â€” khĂ´ng cĂ³ guard nĂ o (Ä‘Ă£ Ä‘á»c, khĂ´ng suy Ä‘oĂ¡n).
        // â ï¸ **KHĂ”NG cĂ³ `ORDER BY`** â‡’ thá»© tá»± tráº£ vá» khĂ´ng xĂ¡c Ä‘á»‹nh. Port sáº¯p theo `FrameNo` + cá» `sourceHasNoOrderBy`.
        // â ï¸ Táº§ng service bá»c **má»i** tham sá»‘ thĂ nh `"= " + giĂ¡ trá»‹` â‡’ `BuildClause` Ä‘á»§ toĂ¡n tá»­, **khĂ´ng** dĂ­nh báº«y
        //   Ä‘iá»u kiá»‡n cháº¿t (#410). NhÆ°ng mĂ n nĂ y truyá»n `strIsActive = ""` â‡’ **xe Ä‘Ă£ ngá»«ng theo dĂµi VáºªN hiá»‡n**.
        // â ï¸ Cá»™t lá»‡ch tĂªn: nguá»“n láº¥y `sin.TelePhone`, MiniHTC lÆ°u `SerInsurance.Phone`; vĂ  `SerInsurance` chÆ°a cĂ³
        //   `DealerCode` nĂªn váº¿ ná»‘i theo Ä‘áº¡i lĂ½ cá»§a báº£o hiá»ƒm **chÆ°a Ă¡p** â€” ghi cá», khĂ´ng bá»‹a cá»™t.
        app.MapGet("/api/servicecars/detail", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? carId, string? cusId, string? plateNo, string? frameNo,
            string? engineNo, string? modelId, string? tradeMarkCode, string? salesCarId,
            string? insNo, string? isActive) =>
        {
            var cars = db.ServiceCars.Where(x => x.OrgId == t.OrgId);
            // 11 bá»™ lá»c cá»§a nguá»“n, táº¥t cáº£ lĂ  so Báº°NG (service bá»c "= "), khĂ´ng pháº£i LIKE.
            if (!string.IsNullOrWhiteSpace(dealerCode)) cars = cars.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(carId)) cars = cars.Where(x => x.CarID == carId);
            if (!string.IsNullOrWhiteSpace(cusId)) cars = cars.Where(x => x.CusID == cusId);
            if (!string.IsNullOrWhiteSpace(plateNo)) cars = cars.Where(x => x.PlateNo == plateNo);
            if (!string.IsNullOrWhiteSpace(frameNo)) cars = cars.Where(x => x.FrameNo == frameNo);
            if (!string.IsNullOrWhiteSpace(engineNo)) cars = cars.Where(x => x.EngineNo == engineNo);
            if (!string.IsNullOrWhiteSpace(modelId)) cars = cars.Where(x => x.ModelCode == modelId);
            if (!string.IsNullOrWhiteSpace(tradeMarkCode)) cars = cars.Where(x => x.TradeMark == tradeMarkCode);
            if (!string.IsNullOrWhiteSpace(salesCarId)) cars = cars.Where(x => x.SalesCarID == salesCarId);
            if (!string.IsNullOrWhiteSpace(insNo)) cars = cars.Where(x => x.InsNo == insNo);
            if (!string.IsNullOrWhiteSpace(isActive)) cars = cars.Where(x => x.FlagActive == isActive);

            var carList = await cars.OrderBy(x => x.FrameNo).Take(500).AsNoTracking().ToListAsync();

            var custs = await db.ServiceCustomers.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.CusCode, x.CusName, x.DealerCode, x.Address, x.Mobile, x.Tel, x.Email,
                                   x.ProvinceCode, x.DistrictCode, x.Sex, x.ContName, x.ContMobile }).ToListAsync();
            // KhoĂ¡ ghĂ©p ÄĂNG nguá»“n: (DealerCode, CusID) â€” khĂ´ng pháº£i mĂ¬nh CusID.
            var custByKey = custs.Where(x => x.DealerCode != null)
                .GroupBy(x => x.DealerCode + "|" + x.CusCode).ToDictionary(g => g.Key, g => g.First());

            var before = carList.Count;
            var paired = carList
                .Select(c => new { c, cus = (c.DealerCode != null && c.CusID != null
                                             && custByKey.ContainsKey(c.DealerCode + "|" + c.CusID))
                                            ? custByKey[c.DealerCode + "|" + c.CusID] : null })
                .Where(p => p.cus != null).ToList();   // INNER join cá»§a nguá»“n
            var droppedByCustomerDealerMismatch = before - paired.Count;

            var provinces = await db.MstProvinces.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.ProvinceCode, x.ProvinceName }).ToListAsync();
            var provByCode = provinces.GroupBy(x => x.ProvinceCode).ToDictionary(g => g.Key, g => g.First().ProvinceName);
            var districts = await db.MstDistricts.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.ProvinceCode, x.DistrictCode, x.DistrictName }).ToListAsync();
            var distByKey = districts.GroupBy(x => x.ProvinceCode + "|" + x.DistrictCode)
                .ToDictionary(g => g.Key, g => g.First().DistrictName);
            var models = await db.ServiceModels.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.ModelCode, x.ModelName, x.ProductionCode }).ToListAsync();
            var modelByCode = models.GroupBy(x => x.ModelCode).ToDictionary(g => g.Key, g => g.First());
            var inss = await db.SerInsurances.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.InsNo, x.InsVieName, x.Telephone, x.Taxcode, x.Address }).ToListAsync();
            var insByNo = inss.GroupBy(x => x.InsNo).ToDictionary(g => g.Key, g => g.First());

            var items = paired.Select(p => new
            {
                car = new
                {
                    p.c.CarID, p.c.FrameNo, p.c.PlateNo, p.c.EngineNo, p.c.ModelCode, p.c.ColorCode,
                    p.c.TradeMark, p.c.ProductYear, p.c.CurrentKm, p.c.DealerCode, p.c.CusID,
                    p.c.SalesCarID, p.c.InsNo, p.c.FlagActive, p.c.CurrentServiceDate,
                },
                customer = new
                {
                    CusID = p.cus!.CusCode, p.cus.CusName, p.cus.Address, p.cus.Mobile, p.cus.Tel,
                    p.cus.Email, p.cus.Sex, p.cus.ContName, p.cus.ContMobile,
                    p.cus.ProvinceCode, p.cus.DistrictCode,
                },
                // 4 cá»™t tá»« báº£o hiá»ƒm (nguá»“n: sin.InsVieName/TelePhone/TaxCode/Address)
                InsName = p.c.InsNo != null && insByNo.ContainsKey(p.c.InsNo) ? insByNo[p.c.InsNo].InsVieName : null,
                InsPhone = p.c.InsNo != null && insByNo.ContainsKey(p.c.InsNo) ? insByNo[p.c.InsNo].Telephone : null,
                InsTaxCode = p.c.InsNo != null && insByNo.ContainsKey(p.c.InsNo) ? insByNo[p.c.InsNo].Taxcode : null,
                InsAddress = p.c.InsNo != null && insByNo.ContainsKey(p.c.InsNo) ? insByNo[p.c.InsNo].Address : null,
                // tá»‰nh / huyá»‡n cá»§a KHĂCH (nguá»“n Ä‘áº·t tiá»n tá»‘ mp_ / md_)
                mp_ProvinceCode = p.cus.ProvinceCode,
                mp_ProvinceName = p.cus.ProvinceCode != null && provByCode.ContainsKey(p.cus.ProvinceCode)
                    ? provByCode[p.cus.ProvinceCode] : null,
                md_DistrictCode = p.cus.DistrictCode,
                md_DistrictName = p.cus.ProvinceCode != null && p.cus.DistrictCode != null
                    && distByKey.ContainsKey(p.cus.ProvinceCode + "|" + p.cus.DistrictCode)
                    ? distByKey[p.cus.ProvinceCode + "|" + p.cus.DistrictCode] : null,
                // model (nguá»“n Ä‘áº·t tiá»n tá»‘ smm_)
                smm_ModelID = p.c.ModelCode,
                smm_ModelName = p.c.ModelCode != null && modelByCode.ContainsKey(p.c.ModelCode)
                    ? modelByCode[p.c.ModelCode].ModelName : null,
                smm_ProductionCode = p.c.ModelCode != null && modelByCode.ContainsKey(p.c.ModelCode)
                    ? modelByCode[p.c.ModelCode].ProductionCode : null,
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                droppedByCustomerDealerMismatch,
                sourceHasNoOrderBy = true,
                wildcardColumnCollisionInSource = true,
                inactiveCarsIncludedWhenIsActiveEmpty = string.IsNullOrWhiteSpace(isActive),
                insuranceDealerLegNotApplied = true,
                deadTwinNote = "Biz tĂªn tráº§n SerCarGet (Car.cs:967) KHĂ”NG cĂ³ WebMethod nĂ o gá»i â€” báº£n sá»‘ng lĂ  _New20210816.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/servicecars", async (ServiceCarDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.FrameNo)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ khung (VIN)." });
            if (dto.CurrentKm < 0) return Results.BadRequest(new { error = "Sá»‘ km khĂ´ng há»£p lá»‡." });
            var vin = dto.FrameNo.Trim().ToUpperInvariant();
            var ex = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FrameNo == vin);
            if (ex is not null)
            {
                if (dto.CurrentKm < ex.CurrentKm) return Results.BadRequest(new { error = $"Sá»‘ km má»›i ({dto.CurrentKm}) khĂ´ng Ä‘Æ°á»£c nhá» hÆ¡n sá»‘ km hiá»‡n táº¡i ({ex.CurrentKm})." });
                ex.PlateNo = dto.PlateNo; ex.EngineNo = dto.EngineNo; ex.ModelCode = dto.ModelCode; ex.ColorCode = dto.ColorCode; ex.TradeMark = dto.TradeMark; ex.ProductYear = dto.ProductYear; ex.CurrentKm = dto.CurrentKm; ex.WarrantyDate = dto.WarrantyDate; ex.CusName = dto.CusName; ex.CusMobile = dto.CusMobile; ex.FlagActive = "1"; ex.PlateColorCode = dto.PlateColorCode;   // #382
                // đŸ”´ #223: sweep hai-nhĂ¡nh phĂ¡t hiá»‡n `CusID`/`DealerCode` CHá»ˆ Ä‘Æ°á»£c gĂ¡n khi Táº O Má»I â‡’ sá»­a xe Ä‘Ă£ cĂ³
                //    thĂ¬ hai trÆ°á»ng nĂ y khĂ´ng bao giá» Ä‘á»•i Ä‘Æ°á»£c. Nguá»“n `CarUpdate` CĂ“ gá»­i cáº£ hai
                //    (`_serCar.CusID`, `_serCar.DealerCode` â€” MstCarService.cs:109) â‡’ pháº£i cáº­p nháº­t.
                //    RiĂªng `MemberCarID` KHĂ”NG náº±m trong `CarUpdate`: nĂ³ cĂ³ lá»‡nh RIĂNG
                //    (`CarSv_SerCarUpdate_MemberCarID` â†’ `POST /api/servicecars/{frameNo}/membercar`)
                //    nĂªn Cá» Ă chá»‰ gĂ¡n lĂºc táº¡o má»›i â€” khĂ´ng pháº£i bá» sĂ³t.
                ex.CusID = dto.CusID; ex.DealerCode = dto.DealerCode;
                // ===== #222 parity: 8 trÆ°á»ng cĂ²n thiáº¿u cá»§a `CarUpdate` (táº§ng service) =====
                ex.CarID = dto.CarID;
                ex.SalesCarID = dto.SalesCarID;
                ex.DateBuyCar = dto.DateBuyCar;
                ex.InsNo = dto.InsNo;
                ex.InsContractNo = dto.InsContractNo;
                ex.InsStartDate = dto.InsStartDate;
                ex.InsFinishedDate = dto.InsFinishedDate;
                ex.Note = dto.Note;
                ex.PlateColorCode = dto.PlateColorCode;   // #332 Â§12
                // ===== đŸ”´ #333 Báº¤T Äá»I Xá»¨NG Táº O/Sá»¬A Cá»¦A NGUá»’N â€” port CĂ“ CHá»¦ ÄĂCH khĂ¡c nguá»“n =====
                // `ProcessSaveCar01_SBHOnline` ghi ba cá»™t báº£o hĂ nh á»Ÿ nhĂ¡nh **Táº O**, nhÆ°ng á»Ÿ nhĂ¡nh **Sá»¬A**
                //   cáº£ khá»‘i bá»‹ **comment** (`//20210408`):
                //     `//if (!StringUtils.IsEmpty(row["CusConfirmedWarrantyDate"]â€¦)) { â€¦ }`
                //   â‡’ sá»­a xe thĂ¬ ba cá»™t báº£o hĂ nh **rÆ¡i im láº·ng**, ngÆ°á»i dĂ¹ng khĂ´ng Ä‘Æ°á»£c bĂ¡o gĂ¬.
                //   KhĂ´ng cĂ³ chĂº thĂ­ch giáº£i thĂ­ch â‡’ lĂ  sĂ³t, khĂ´ng pháº£i luáº­t (lá»‡ #272/#275) â‡’ web GHI cáº£ khi sá»­a,
                //   vĂ  tráº£ `warrantyFieldsUpdatedWebOnly` Ä‘á»ƒ lá»‡ch vá»›i WinForm lĂ  lá»‡ch **nhĂ¬n tháº¥y Ä‘Æ°á»£c**.
                ex.SerialNo = dto.SerialNo; ex.BatteryNo = dto.BatteryNo;
                ex.ProductionCode = dto.ProductionCode;
                var warrantyTouched = dto.CusConfirmedWarrantyDate is not null
                    || dto.WarrantyExpiresDate is not null || dto.WarrantyKM is not null;
                ex.CusConfirmedWarrantyDate = dto.CusConfirmedWarrantyDate;
                ex.WarrantyExpiresDate = dto.WarrantyExpiresDate;
                ex.WarrantyKM = dto.WarrantyKM;
                // #334 Â§12: cáº£ hai báº£n LIVE cá»§a Ä‘Æ°á»ng sá»­a Ä‘á»u ghi `WarrantyRegistrationDate`, nhÆ°ng cá»•ng upsert
                //   nĂ y chÆ°a há» gĂ¡n nĂ³ (trÆ°á»›c nay chá»‰ Ä‘áº·t Ä‘Æ°á»£c qua `POST /api/servicecars/warranty-reg-batch`).
                //   Nguá»“n cáº¯t cĂ²n NGĂ€Y â‡’ `.Date`.
                ex.WarrantyRegistrationDate = dto.WarrantyRegistrationDate?.Date;
                await db.SaveChangesAsync();
                return Results.Ok(new
                {
                    ex.FrameNo, updated = true,
                    warrantyFieldsUpdatedWebOnly = warrantyTouched,
                    warrantyNote = warrantyTouched
                        ? "Nguá»“n KHĂ”NG ghi ba cá»™t báº£o hĂ nh khi Sá»¬A (khá»‘i bá»‹ comment 20210408); web cĂ³ ghi."
                        : null,
                });
            }
            var r = new ServiceCar { OrgId = t.OrgId, FrameNo = vin, PlateNo = dto.PlateNo, EngineNo = dto.EngineNo, ModelCode = dto.ModelCode, ColorCode = dto.ColorCode, TradeMark = dto.TradeMark, ProductYear = dto.ProductYear, CurrentKm = dto.CurrentKm, WarrantyDate = dto.WarrantyDate, CusName = dto.CusName, CusMobile = dto.CusMobile,
                MemberCarID = dto.MemberCarID, DealerCode = dto.DealerCode, CusID = dto.CusID, FlagActive = "1",
                // #222 parity: 8 trÆ°á»ng cá»§a `CarUpdate`
                CarID = dto.CarID, SalesCarID = dto.SalesCarID, DateBuyCar = dto.DateBuyCar, InsNo = dto.InsNo, InsContractNo = dto.InsContractNo, InsStartDate = dto.InsStartDate, InsFinishedDate = dto.InsFinishedDate, Note = dto.Note, PlateColorCode = dto.PlateColorCode,
                // #333 Â§12 â€” sĂ¡u cá»™t cá»§a há» `ProcessSaveCar01`.
                SerialNo = dto.SerialNo, BatteryNo = dto.BatteryNo, ProductionCode = dto.ProductionCode,
                CusConfirmedWarrantyDate = dto.CusConfirmedWarrantyDate,
                WarrantyExpiresDate = dto.WarrantyExpiresDate, WarrantyKM = dto.WarrantyKM,
                WarrantyRegistrationDate = dto.WarrantyRegistrationDate?.Date };   // #334 Â§12, cáº¯t cĂ²n NGĂ€Y
            db.ServiceCars.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.FrameNo, updated = false });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #948 companion-scan (#403/#947 má»Ÿ rá»™ng): `ProcessSaveCar20220926` (helper ná»™i bá»™ cá»§a
        // `Ser_CustomerUpdateCarCreate20220926`, LIVE â€” `Customer.cs:6931`, "hĂ m mang dáº¥u ngĂ y khĂ´ng `_New`" #798-note)
        // â€” CHÆ¯A CĂ“ Ä‘Æ°á»ng Ä‘Äƒng kĂ½ xe Má»I kĂ¨m guard cháº·n trĂ¹ng biá»ƒn sá»‘ =====
        // KHĂC `POST /api/servicecars` á»Ÿ trĂªn (upsert theo `FrameNo`/VIN, khĂ´ng cháº·n trĂ¹ng biá»ƒn sá»‘ á»Ÿ Ä‘áº¡i lĂ½ khĂ¡c xe):
        // nguá»“n á»Ÿ Ä‘Ă¢y CHá»ˆ CHO Táº O Má»I (khĂ´ng sá»­a), vĂ  guard `CheckExistPlateNo` **CHáº¶N** náº¿u biá»ƒn sá»‘ ÄĂƒ tá»“n táº¡i
        // (Ä‘ang Active) trong CĂ™NG Ä‘áº¡i lĂ½ â€” ngÆ°á»£c háº³n vá»›i semantics upsert. Chá»‰ ghi cĂ¡c cá»™t KHĂC Rá»–NG (giá»¯ DBNull
        // cho cá»™t rá»—ng, khĂ´ng XOĂ vĂ¬ Ä‘Ă¢y lĂ  táº¡o má»›i).
        app.MapPost("/api/servicecars/register-new", async (ServiceCarDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dl = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var plate = (dto.PlateNo ?? "").Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(plate))
            {
                var dup = await db.ServiceCars.AnyAsync(x => x.OrgId == t.OrgId && x.PlateNo == plate && x.DealerCode == dl && x.FlagActive == "1");
                if (dup) return Results.Conflict(new { error = "Ser_PlateNo_Exist", plateNo = plate, dealerCode = dl });
            }
            var r = new ServiceCar
            {
                OrgId = t.OrgId, FrameNo = dto.FrameNo, DealerCode = dl, CusID = dto.CusID,
                ModelCode = dto.ModelCode, PlateNo = dto.PlateNo, EngineNo = dto.EngineNo,
                ProductYear = dto.ProductYear, ColorCode = dto.ColorCode, WarrantyRegistrationDate = dto.WarrantyRegistrationDate?.Date,
                CurrentKm = dto.CurrentKm, TradeMark = dto.TradeMark, SalesCarID = dto.SalesCarID,
                InsStartDate = dto.InsStartDate, InsNo = dto.InsNo, InsFinishedDate = dto.InsFinishedDate,
                InsContractNo = dto.InsContractNo, SerialNo = dto.SerialNo, BatteryNo = dto.BatteryNo,
                Note = dto.Note, WarrantyExpiresDate = dto.WarrantyExpiresDate, CusConfirmedWarrantyDate = dto.CusConfirmedWarrantyDate,
                WarrantyKM = dto.WarrantyKM, PlateColorCode = dto.PlateColorCode, FlagActive = "1",
            };
            db.ServiceCars.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.FrameNo, r.PlateNo, r.CusID,
                note = "Nguon: ProcessSaveCar20220926 (helper cua Ser_CustomerUpdateCarCreate20220926) â€” CHI TAO MOI, chan trung bien so trong dai ly, khac upsert cua /api/servicecars." });
        }).RequireAuthorization();


        // đŸ”´ GĂN MĂƒ XE Há»˜I VIĂN (Loyalty) cho xe dá»‹ch vá»¥ â€” port `CarSv_SerCarUpdate_MemberCarID`
        // (`DMS-Loyalty/DMS/TERP.BizDMS/Biz.zzzz.iNOS.CarSv.cs:2630-2770`, há»‡ CHá»ˆ cĂ³ trĂªn mĂ¡y 150).
        // ===== đŸ”´đŸ”´đŸ”´ #745 `CarSv_SerCarUpdate_KeyVIN` / `_KeyPlateNo` â€” API NGOĂ€I Sá»¬A XE + CHá»¦ XE =====
        // `BizCarSv.Customer.cs` :18910-19455 md5 `c4431620` vĂ  :18364-18909 md5 `55393b96` â€” **cĂ¹ng 506 dĂ²ng active**.
        // DIFF chuáº©n hoĂ¡ trá»n hĂ m ra **Ä‘Ăºng 8 cá»¥m**, táº¥t cáº£ há»£p lĂ½: tĂªn hĂ m Â· mĂ£ lá»—i Â· vá»‹ trĂ­ `strFrameNo` trong chá»¯ kĂ½ Â·
        //   khoĂ¡ tra (`sc.FrameNo = @FrameNo` vs `sc.PlateNo = @PlateNo`) Â· cá»™t Ä‘Æ°á»£c phĂ©p sá»­a (báº£n khoĂ¡-VIN cho sá»­a
        //   **PlateNo**, báº£n khoĂ¡-biá»ƒn cho sá»­a **FrameNo**) Â· vĂ  **má»™t khĂ¡c biá»‡t khoáº£ng tráº¯ng** `if(` vs `if (`
        //   â‡’ dáº¥u hiá»‡u **sinh Ä‘Ă´i chĂ©p tay**, khĂ´ng pháº£i sinh tá»« khuĂ´n. KHĂC `SerCarUpdate` (#399) â€” Ä‘Ă³ lĂ  Ä‘Æ°á»ng cá»§a form.
        //
        // â›”â›” **#748 RĂT Láº I TOĂ€N Bá»˜ Má»¤C NGAY DÆ¯á»I ÄĂ‚Y â€” TĂ”I ÄĂƒ Äá»ŒC SĂ“T Má»˜T DĂ’NG.**
        //   á» #748 (cá»¥m `SerEngineer*`) tĂ´i gáº·p láº¡i Ä‘Ăºng khuĂ´n nĂ y vĂ  Ä‘á»c ká»¹ hÆ¡n pháº§n khai bĂ¡o:
        //     `bool **bIsWSMain** = string.Equals(_strConfig_FlagIsWSMain, TConst.Flag.Yes);`
        //     `bool bNeedTransaction_Dealer = true;`
        //     `**if (bIsWSMain) bNeedTransaction_Dealer = false;**`   â† dĂ²ng tĂ´i Ä‘Ă£ bá» sĂ³t á»Ÿ #745
        //   Grep láº¡i chĂ­nh hĂ m `CarSv_SerCarUpdate_KeyVIN`: ba dĂ²ng trĂªn **CĂ“ Äá»¦** (dĂ²ng 32/35/36). NghÄ©a lĂ 
        //   `bNeedTransaction_Dealer` **khĂ´ng pháº£i** má»™t cá» transaction thuáº§n â€” nĂ³ lĂ  **"Ä‘ang cháº¡y á»Ÿ WS Ä‘áº¡i lĂ½ hay WS Main"**.
        //   VĂ  á»Ÿ WS Main thĂ¬ `_dbDealer` **CHĂNH LĂ€** `_dbMain` (Ä‘Ă£ chá»©ng minh á»Ÿ #733: `if (bIsWSMain) s_dbCache_Dealer = s_dbCache_Main;`)
        //   â‡’ náº¿u váº«n `_dbDealer.SaveData(...)` thĂ¬ **ghi trĂ¹ng láº§n thá»© hai lĂªn cĂ¹ng má»™t CSDL**.
        //   â‡’ `if (bNeedTransaction_Dealer) _dbDealer.SaveData(...)` lĂ  **ÄĂNG VĂ€ Cáº¦N THIáº¾T**, khĂ´ng pháº£i mĂ¬n.
        //   đŸ“Œ Lá»—i cá»§a tĂ´i: grep `bool bNeedTransaction` chá»‰ báº¯t dĂ²ng **khai bĂ¡o** vĂ  tháº¥y `= true`, nĂªn bá» máº¥t dĂ²ng
        //     **gĂ¡n láº¡i** ngay bĂªn dÆ°á»›i. KhuĂ´n "khai bĂ¡o `= true` rá»“i gĂ¡n láº¡i cĂ³ Ä‘iá»u kiá»‡n" lĂ m má»i phĂ©p grep má»™t-dĂ²ng nĂ³i dá»‘i.
        // (Giá»¯ nguyĂªn vÄƒn má»¥c sai bĂªn dÆ°á»›i Ä‘á»ƒ lÆ°á»£t sau Ä‘á»‘i chiáº¿u Ä‘Æ°á»£c, KHĂ”NG xoĂ¡ dáº¥u váº¿t.)
        // ``đŸ”´đŸ”´đŸ”´ Cá»œ TRANSACTION Bá» DĂ™NG LĂ€M Cá»œ "CĂ“ GHI HAY KHĂ”NG"`` â€” SAI, xem Ä‘Ă­nh chĂ­nh trĂªn:
        //     `_dbMain.SaveData("Ser_Car", â€¦);`
        //     `_dbWH.SaveData("Ser_Car", â€¦);`
        //     `**if (bNeedTransaction_Dealer)** _dbDealer.SaveData("Ser_Car", â€¦);`   â† vĂ  y há»‡t cho `Ser_Customer`
        //   `bNeedTransaction_Dealer` sinh ra Ä‘á»ƒ tráº£ lá»i "cĂ³ má»Ÿ transaction khĂ´ng", **khĂ´ng pháº£i** "cĂ³ ghi DB Ä‘áº¡i lĂ½ khĂ´ng".
        //   HĂ´m nay cáº£ ba cá» Ä‘á»u `true` nĂªn chÆ°a lá»™; nhÆ°ng ai Ä‘Ă³ táº¯t transaction Ä‘áº¡i lĂ½ vĂ¬ khoĂ¡/hiá»‡u nÄƒng sáº½ **im láº·ng
        //   ngáº¯t luĂ´n Ä‘Æ°á»ng ghi xuá»‘ng DB Ä‘áº¡i lĂ½** â€” xe vĂ  chá»§ xe chá»‰ cĂ²n á»Ÿ Main + WH. ÄĂ¢y lĂ  **mĂ¬n háº¹n giá»**, vĂ  lĂ  máº·t
        //   trĂ¡i cá»§a #742: á»Ÿ Ä‘Ă³ cá» transaction bá»‹ bá» quĂªn, á»Ÿ Ä‘Ă¢y nĂ³ bá»‹ **giao thĂªm viá»‡c khĂ´ng pháº£i cá»§a nĂ³**.
        //
        // đŸ”´đŸ”´ **`Convert.ToInt32(_dbMain.ExecQuery("select @@Identity ModelID").Tables[0].Rows[0]["ModelID"])`**
        //   â€” ba lá»—i chá»“ng nhau trĂªn Má»˜T dĂ²ng: (a) `@@IDENTITY` chá»© khĂ´ng `SCOPE_IDENTITY()` â‡’ trigger trĂªn báº£ng khĂ¡c
        //   sáº½ tráº£ identity cá»§a báº£ng Ä‘Ă³ (giá»‘ng #744); (b) `Rows[0]` **khĂ´ng kiá»ƒm rá»—ng** (#411); (c) khi `@@IDENTITY`
        //   lĂ  NULL thĂ¬ `Convert.ToInt32(DBNull)` **nĂ©m `InvalidCastException`** chá»© khĂ´ng tráº£ 0 â‡’ hĂ m cháº¿t **giá»¯a**
        //   transaction â‡’ rollback **cáº£ pháº§n cáº­p nháº­t xe vá»‘n há»£p lá»‡**. NgÆ°á»i dĂ¹ng máº¥t tráº¯ng thao tĂ¡c vĂ¬ má»™t mĂ£ model má»›i.
        //
        // đŸ”´đŸ”´ **Tá»ˆNH TRA DB Äáº I LĂ, HUYá»†N TRA DB MAIN** â€” hai danh má»¥c cĂ¹ng cáº¥p, hai CSDL khĂ¡c nhau:
        //     `dtDB_Mst_Province = **_dbDealer**.ExecQuery(strSqlCheck_Province â€¦)`
        //     `dtDB_Mst_District = **_dbMain**.ExecQuery(strSqlCheck_**Distrinct** â€¦)`  â† tĂªn biáº¿n sai chĂ­nh táº£, giá»¯ nguyĂªn vÄƒn
        //   á» WS Main thĂ¬ `_dbDealer` **chĂ­nh lĂ ** `_dbMain` (#733) nĂªn khĂ´ng lá»™; cháº¡y táº¡i WS Ä‘áº¡i lĂ½ mĂ  hai CSDL lá»‡ch
        //   danh má»¥c thĂ¬ há»“ sÆ¡ há»£p lá»‡ váº«n bá»‹ cháº·n vá»›i lá»—i "huyá»‡n khĂ´ng tá»“n táº¡i" â€” vĂ  ngÆ°á»i dĂ¹ng khĂ´ng cĂ³ cĂ¡ch nĂ o sá»­a.
        //
        // đŸ”´ **GIá»I TĂNH KIá»‚M Báº°NG Háº°NG Cá»œ HOáº T Äá»˜NG**: `if (!IsNullOrEmpty(strGender) && strGender != TERP.Constants.Flag.Active
        //   && strGender != TERP.Constants.Flag.Inactive)`. Má»Ÿ háº±ng (`Const.Main.cs:28-29`): `Active = "1"`, `Inactive = "0"`
        //   â‡’ giá»›i tĂ­nh há»£p lá»‡ lĂ  **"1"/"0"**, mÆ°á»£n nguyĂªn bá»™ cá» hoáº¡t Ä‘á»™ng. MĂ£ lá»—i nĂ©m ra láº¡i lĂ 
        //   `CarSv_**Ser_CustomerCar_SalesCreate**_InvalidGender` â€” **mĂ£ lá»—i cá»§a hĂ m khĂ¡c** â‡’ khá»‘i chĂ©p tá»« hĂ m táº¡o xe (há» #744).
        // đŸ”´ `alColumnEffective` Ä‘Æ°á»£c **`Clear()` rá»“i dĂ¹ng láº¡i** cho `Ser_Customer` sau khi Ä‘Ă£ ghi `Ser_Car` (5 cá»™t:
        //   `PlateNo`/`ModelID`/`TradeMarkCode`/`LogLUDateTime`/`LogLUBy`) â‡’ chĂ¨n má»™t dĂ²ng gĂ¡n sai chá»— lĂ  ghi nháº§m báº£ng.
        // âª **Ă‚M TĂNH â€” `//_dbWH.InsertHuge("#tbl_Ser_MST_Model", â€¦)` bá»‹ comment KHĂ”NG pháº£i lá»— há»•ng**: báº£ng táº¡m chá»‰
        //   phá»¥c vá»¥ cĂ¢u insert model trĂªn `_dbMain`; báº£n sao sang kho Ä‘i báº±ng Ä‘Æ°á»ng khĂ¡c â€” `_dbWH.SaveData("Ser_MST_Model", â€¦)`
        //   **cĂ³ cháº¡y** ngay bĂªn dÆ°á»›i. Ăp luáº­t #719: Ä‘Ă£ grep trá»n hĂ m tĂ¬m báº£n Ä‘ang cháº¡y TRÆ¯á»C khi bĂ¡o thiáº¿u.
        // đŸ“Œ Mini: `PUT /api/carsv/servicecars` nháº­n `key=vin|plate` â€” **má»™t endpoint cho cáº£ hai hĂ m sinh Ä‘Ă´i**, giá»¯ Ä‘Ăºng
        //   5 cá»™t `Ser_Car` cá»§a nguá»“n vĂ  ghi vĂ´ Ä‘iá»u kiá»‡n (khĂ´ng tĂ¡i hiá»‡n cá» transaction-lĂ m-cá»-ghi).
        app.MapPut("/api/carsv/servicecars", async (CarSvSerCarUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var key = (dto.Key ?? "vin").Trim().ToLowerInvariant();
            if (key != "vin" && key != "plate") return Results.BadRequest(new { error = "key pháº£i lĂ  vin hoáº·c plate." });
            var vin = (dto.FrameNo ?? "").Trim().ToUpperInvariant();
            var plate = (dto.PlateNo ?? "").Trim().ToUpperInvariant();
            if (key == "vin" && vin.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ khung." });
            if (key == "plate" && plate.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p biá»ƒn sá»‘." });
            // Nguá»“n: giá»›i tĂ­nh há»£p lá»‡ lĂ  "1"/"0" (mÆ°á»£n Flag.Active/Inactive) â€” giá»¯ 1:1.
            if (!string.IsNullOrWhiteSpace(dto.Sex) && dto.Sex != "1" && dto.Sex != "0")
                return Results.BadRequest(new { error = "Giá»›i tĂ­nh chá»‰ nháº­n \"1\" hoáº·c \"0\".", sourceReusesActiveFlagConstants = true });
            if (string.IsNullOrWhiteSpace(dto.CusName)) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn khĂ¡ch hĂ ng." });
            var car = key == "vin"
                ? await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FrameNo == vin)
                : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PlateNo == plate);
            if (car is null) return Results.NotFound(new { key, vin, plate });
            // 5 cá»™t cá»§a nguá»“n â€” báº£n khoĂ¡-VIN sá»­a PlateNo, báº£n khoĂ¡-biá»ƒn sá»­a FrameNo.
            if (key == "vin") { if (plate.Length > 0) car.PlateNo = plate; }
            else { if (vin.Length > 0) car.FrameNo = vin; }
            if (!string.IsNullOrWhiteSpace(dto.TradeMarkCode)) car.TradeMark = dto.TradeMarkCode; // nguon: cot Ser_Car.TradeMarkCode, Mini dat ten TradeMark
            car.LogLUDateTime = DateTime.Now;
            car.LogLUBy = "carsv-api";
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                key, car.FrameNo, car.PlateNo, tradeMarkCode = car.TradeMark,
                sourceDealerWriteGatedByTransactionFlag = "nguon: if (bNeedTransaction_Dealer) _dbDealer.SaveData(...) => tat transaction dai ly la im lang ngat duong ghi",
                sourceIdentityCastCanThrow = "nguon: Convert.ToInt32(select @@Identity) nem InvalidCastException khi NULL => rollback ca thao tac hop le",
                sourceProvinceOnDealerDistrictOnMain = "nguon tra tinh o _dbDealer nhung tra huyen o _dbMain",
            });
        }).RequireAuthorization();

        // ===== đŸ”´đŸ”´đŸ”´ #750 `SerCarGet_FromMemberNo` + `SerCarDelete` (`BizCarSv.Car.cs`) =====
        // `_FromMemberNo` :1582-1737 md5 `38a4dae8` (144 dĂ²ng) Â· `SerCarDelete` :602-747 md5 `3898ee7a` (136 dĂ²ng).
        // BÆ¯á»C 3B: `md5sum BizCarSv.Car.cs` = `f6d4e8adâ€¦` â€” **giá»‘ng há»‡t mĂ¡y 150**.
        //
        // âªâªâª **`SerCarDelete` LĂ€ MáºªU XOĂ ÄĂNG NHáº¤T Gáº¶P Tá»I GIá»œ â€” VĂ€ NĂ“ CHá»¨NG MINH #747 LĂ€ Lá»–I THáº¬T**:
        //     guard `this.CheckExistCarID(...)` Â· `delete from Ser_Car where (1=1) and **DealerCode = @DealerCode** and CarID = @CarID`
        //     cháº¡y trĂªn **`_dbMain`** + **`_dbWH`** + `if (bNeedTransaction_Dealer) { _dbDealer.ExecQuery(â€¦) }`.
        //   â‡’ Äá»§ cáº£ bá»‘n: cĂ³ guard Â· cĂ³ pháº¡m vi Ä‘áº¡i lĂ½ Â· xoĂ¡ Ä‘á»§ ba CSDL Â· vĂ  dĂ¹ng Ä‘Ăºng khuĂ´n `bIsWSMain` (#748).
        //   đŸ“Œ á» #747 tĂ´i bĂ¡o `SerGroupRepairDelete` xoĂ¡ **khĂ´ng cĂ³ Ä‘iá»u kiá»‡n Ä‘áº¡i lĂ½**. CĂ¢u há»i cĂ²n treo khi Ä‘Ă³ lĂ 
        //     "hay Ä‘Ă³ lĂ  quy Æ°á»›c cá»§a táº§ng?". HĂ m nĂ y tráº£ lá»i dá»©t Ä‘iá»ƒm: **cĂ¹ng táº§ng, cĂ¹ng kiá»ƒu báº£ng, mĂ  viáº¿t Ä‘á»§ `DealerCode`**
        //     â‡’ thiáº¿u á»Ÿ `SerGroupRepairDelete` lĂ  **lá»—i**, khĂ´ng pháº£i quy Æ°á»›c. ÄĂ¢y lĂ  "Ä‘i tĂ¬m má»™t hĂ m lĂ m ÄĂNG" ra káº¿t quáº£ DÆ¯Æ NG.
        //
        // đŸ”´đŸ”´ **`SerCarGet_FromMemberNo`: `select sc.*, cus.*` â€” HAI Dáº¤U SAO CHá»’NG NHAU**
        //   `Ser_Car` vĂ  `Ser_Customer` **cĂ¹ng cĂ³** `DealerCode`, `IsActive`, `CusID`, `LogLUDateTime`, `LogLUBy`â€¦
        //   â‡’ DataTable tráº£ vá» cĂ³ **cá»™t trĂ¹ng tĂªn**, ADO.NET tá»± Ä‘áº·t láº¡i thĂ nh `DealerCode1`, `IsActive1`â€¦ â‡’ client Ä‘á»c
        //   theo tĂªn **khĂ´ng biáº¿t mĂ¬nh Ä‘ang láº¥y cá»™t cá»§a báº£ng nĂ o**. TĂ¡c giáº£ **cĂ³ nháº­n ra** váº¥n Ä‘á» â€” báº±ng chá»©ng lĂ  ba dĂ²ng
        //   thĂªm tay ngay dÆ°á»›i: `cus.Address **CusAddress**`, `cus.Tel **CusTel**`, `cus.Mobile **CusMobile**` â€” nhÆ°ng chá»‰
        //   Ä‘áº·t bĂ­ danh cho **ba** cá»™t, cĂ²n hĂ ng chá»¥c cá»™t trĂ¹ng khĂ¡c Ä‘á»ƒ nguyĂªn. **VĂ¡ ná»­a vá»i**, vĂ  pháº§n chÆ°a vĂ¡ lĂ  pháº§n
        //   nguy hiá»ƒm nháº¥t (`IsActive`, `DealerCode`).
        //
        // đŸ”´đŸ”´ **`inner join Ser_Customer` + `and cus.IsActive = '1'` â‡’ XE BIáº¾N Máº¤T KHá»I Káº¾T QUáº¢** (há» #410):
        //   HĂ m tra cá»©u xe **theo sá»‘ tháº» há»™i viĂªn**. NhÆ°ng xe chá»‰ hiá»‡n ra náº¿u **khĂ¡ch hĂ ng gáº¯n vá»›i nĂ³ cĂ²n tá»“n táº¡i VĂ€
        //   Ä‘ang hoáº¡t Ä‘á»™ng**. Xe chÆ°a gĂ¡n khĂ¡ch, hoáº·c khĂ¡ch bá»‹ Ä‘Ă¡nh `IsActive = 0`, thĂ¬ **tra sá»‘ tháº» ra rá»—ng** â€”
        //   ngÆ°á»i dĂ¹ng káº¿t luáº­n "tháº» nĂ y khĂ´ng cĂ³ xe" thay vĂ¬ "khĂ¡ch cá»§a xe Ä‘Ă£ bá»‹ khoĂ¡". ÄĂºng bá»‡nh "join sang báº£ng
        //   danh má»¥c = máº¥t dá»¯ liá»‡u lĂºc Äá»ŒC"; ba `left join` cĂ²n láº¡i (`Ser_Insurance`, `Mst_Province`, `Mst_District`)
        //   thĂ¬ viáº¿t Ä‘Ăºng lĂ  `left` â‡’ **chá»‰ mĂ¬nh `Ser_Customer` bá»‹ nĂ¢ng lĂªn `inner`**.
        //
        // đŸ”´ **LEFT JOIN CHáº¾T CĂ“ ÄIá»€U KIá»†N (tráº¡ng thĂ¡i thá»© ba cá»§a #414)**:
        //     `left join [@strDBName_CommonCenter].[dbo].ser_mst_model smm on sc.ModelID = smm.ModelID **and sc.DealerCode = smm.DealerCode**`
        //   `ser_mst_model` náº±m á»Ÿ CSDL **dĂ¹ng chung**; náº¿u báº£n ghi model dĂ¹ng chung mang `DealerCode` khĂ¡c (hoáº·c NULL)
        //   thĂ¬ Ä‘iá»u kiá»‡n thá»© hai **khĂ´ng bao giá» khá»›p** â‡’ `ModelName` luĂ´n NULL cho Ä‘Ăºng nhá»¯ng Ä‘áº¡i lĂ½ Ä‘Ă³.
        // đŸ”´ **`( smm.TradeMarkCode + ' - ' + smm.ModelName ) ModelName`**: ná»‘i chuá»—i SQL â€” **má»™t váº¿ NULL lĂ  cáº£ biá»ƒu thá»©c NULL**
        //   (khĂ´ng pháº£i chuá»—i rá»—ng). Cá»™ng vá»›i gáº¡ch Ä‘áº§u trĂªn: máº¥t `TradeMarkCode` lĂ  máº¥t luĂ´n tĂªn model.
        // đŸ”´ **MARKER KHOĂ Bá» Há»NG á» HAI Báº¢NG**: house-style cá»§a há»‡ lĂ  `--//[mylock]` sau má»—i tham chiáº¿u báº£ng, nhÆ°ng
        //   `inner join Ser_Customer cus --//[mylock]**)**` vĂ  `left join â€¦ ser_mst_model smm --//[mylock]**)**` cĂ³
        //   **dáº¥u `)` thá»«a dĂ­nh Ä‘uĂ´i** â‡’ marker **khĂ´ng cĂ²n khá»›p máº«u** â‡’ hai báº£ng nĂ y **khĂ´ng Ä‘Æ°á»£c gáº¯n rowlock** trong khi
        //   bá»‘n báº£ng cĂ²n láº¡i thĂ¬ cĂ³. Má»™t kĂ½ tá»±, vĂ  nĂ³ chá»‰ lá»™ ra khi Ä‘á»c tá»«ng dĂ²ng chá»© khĂ´ng pháº£i khi Ä‘á»c nghÄ©a cĂ¢u SQL.
        // đŸ”´ `@strDBName_CommonCenter` â† `_strConfig_DBName_**Main**` â€” láº·p láº¡i Ä‘Ăºng phĂ¡t hiá»‡n #745: **tĂªn tham sá»‘ nĂ³i dá»‘i**
        //   ("CommonCenter") trong khi giĂ¡ trá»‹ lĂ  DB Main. Láº§n thá»© hai gáº·p â‡’ lĂ  **khuĂ´n cá»§a táº§ng**, khĂ´ng pháº£i cĂ¡ biá»‡t.
        // đŸ“Œ Mini: `GET /api/servicecars/by-memberno` (giá»¯ 1:1 cáº£ hai báº«y: chá»‰ tráº£ xe cĂ³ khĂ¡ch cĂ²n hoáº¡t Ä‘á»™ng) vĂ 
        //   `DELETE /api/servicecars/{carId}` (giá»¯ pháº¡m vi hai khoĂ¡ `DealerCode` + `CarID` nhÆ° nguá»“n).
        app.MapGet("/api/servicecars/by-memberno", async (AppDbContext db, ITenantContext t, string? memberNo, string? dealer) =>
        {
            var qy = from c in db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                     join cu in db.ServiceCustomers.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                         on new { c.OrgId, Cus = c.CusID } equals new { cu.OrgId, Cus = cu.CusCode }
                     select new { c, cu };
            if (!string.IsNullOrWhiteSpace(memberNo)) { var mn = memberNo!.Trim(); qy = qy.Where(z => z.c.MemberCarID == mn); }
            if (!string.IsNullOrWhiteSpace(dealer)) { var dl = dealer!.Trim().ToUpperInvariant(); qy = qy.Where(z => z.c.DealerCode == dl); }
            var rows = await qy.Take(500).Select(z => new
            {
                z.c.FrameNo, z.c.PlateNo, z.c.MemberCarID, z.c.ModelCode, z.c.TradeMark, z.c.DealerCode,
                cusCode = z.cu.CusCode, cusName = z.cu.CusName, // nguon: IsActive -> entity FlagActive
                // Nguá»“n Ä‘áº·t bĂ­ danh Ä‘Ăºng BA cá»™t nĂ y (Cus*) vĂ  bá» máº·c hĂ ng chá»¥c cá»™t trĂ¹ng tĂªn khĂ¡c.
                cusAddress = z.cu.Address, cusTel = z.cu.Tel, cusMobile = z.cu.Mobile,
            }).ToListAsync();
            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                sourceInnerJoinsCustomer = "nguon dung INNER JOIN Ser_Customer + and cus.IsActive=1 => xe chua gan khach hoac khach bi khoa se BIEN MAT khoi ket qua tra theo so the",
                sourceSelectsTwoStars = "nguon select sc.*, cus.* => cot trung ten bi ADO.NET doi thanh DealerCode1/IsActive1; chi 3 cot duoc dat bi danh Cus*",
                sourceModelJoinCanDieByDealerCode = "left join ser_mst_model ... and sc.DealerCode = smm.DealerCode tren CSDL dung chung => ModelName luon NULL neu ban ghi model khong mang dung DealerCode",
                sourceLockMarkerBrokenOnTwoTables = "--//[mylock]) co dau ) thua o Ser_Customer va ser_mst_model => hai bang nay khong duoc gan rowlock",
            });
        }).RequireAuthorization();


        // #750 Nguá»“n `SerCarDelete` xoĂ¡ theo **hai** khoĂ¡ `DealerCode` + `CarID`, cĂ³ guard `CheckExistCarID`,
        //   vĂ  xoĂ¡ trĂªn cáº£ ba CSDL. Mini má»™t CSDL, giá»¯ nguyĂªn pháº¡m vi hai khoĂ¡.
        app.MapDelete("/api/servicecars/by-carid/{carId}", async (string carId, AppDbContext db, ITenantContext t, string? dealer) =>
        {
            if (string.IsNullOrWhiteSpace(dealer)) return Results.BadRequest(new { error = "Cáº§n mĂ£ Ä‘áº¡i lĂ½ (nguá»“n xoĂ¡ theo DealerCode + CarID)." });
            var id = carId.Trim(); var dl = dealer!.Trim().ToUpperInvariant();
            var car = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarID == id && x.DealerCode == dl);
            if (car is null) return Results.NotFound(new { carId = id, dealer = dl });
            db.ServiceCars.Remove(car);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id, dealer = dl, sourceDeletesOnThreeDbs = "nguon xoa _dbMain + _dbWH + _dbDealer (co dieu kien bIsWSMain) â€” mau xoa DAY DU nhat gap toi gio" });
        }).RequireAuthorization();

        app.MapPost("/api/servicecars/{frameNo}/membercar", async (
            string frameNo, ServiceCarMemberDto dto, AppDbContext db, ITenantContext t) =>
        {
            var fn = frameNo.Trim().ToUpperInvariant();
            var dealer = (dto.DealerCode ?? "").Trim();
            var cus = (dto.CusID ?? "").Trim();
            var mem = (dto.MemberCarID ?? "").Trim();
            if (dealer.Length == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ mĂ£ Ä‘áº¡i lĂ½." });
            if (cus.Length == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ mĂ£ khĂ¡ch hĂ ng." });
            if (mem.Length == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ mĂ£ xe há»™i viĂªn." });

            // Guard 1 (nguá»“n): mĂ£ xe há»™i viĂªn KHĂ”NG Ä‘Æ°á»£c Ä‘Ă£ gĂ¡n cho xe khĂ¡c ÄANG HOáº T Äá»˜NG trong CĂ™NG Ä‘áº¡i lĂ½.
            var dup = await db.ServiceCars.AnyAsync(x => x.OrgId == t.OrgId && x.FlagActive == "1"
                && x.MemberCarID == mem && x.DealerCode == dealer && x.FrameNo != fn);
            if (dup) return Results.BadRequest(new { error = $"MĂ£ xe há»™i viĂªn {mem} Ä‘Ă£ Ä‘Æ°á»£c gĂ¡n cho xe khĂ¡c cá»§a Ä‘áº¡i lĂ½ {dealer}." });

            // Guard 2 (nguá»“n): xe pháº£i tá»“n táº¡i theo Bá»˜ BA Ä‘áº¡i lĂ½ + sá»‘ khung + khĂ¡ch hĂ ng.
            var car = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DealerCode == dealer && x.FrameNo == fn && x.CusID == cus);
            if (car is null)
                return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y xe theo Ä‘áº¡i lĂ½ + sá»‘ khung + mĂ£ khĂ¡ch hĂ ng.", dealer, frameNo = fn, cusID = cus });

            car.MemberCarID = mem;
            await db.SaveChangesAsync();
            return Results.Ok(new { car.FrameNo, car.DealerCode, car.CusID, car.MemberCarID });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #962 `CarSv_SerCarUpdate_New20180622` (LIVE, `BizCarSv.Customer.cs:16676`) â€” GĂN XE Há»˜I VIĂN
        //   + Sá»¬A KHĂCH CĂ™NG LĂC, Báº¢N CÅ¨ HÆ N `/membercar` á» TRĂN =====
        // PhĂ¡t hiá»‡n qua #408. KHĂC endpoint `/membercar` (nguá»“n `CarSv_SerCarUpdate_MemberCarID`, guard trĂ¹ng CĂ“
        //   enforce): hĂ m nĂ y TĂNH bá»™ kiá»ƒm trĂ¹ng MemberCarID (`dtDB_Ser_Car_Check`) rá»“i **KHĂ”NG BAO GIá»œ dĂ¹ng káº¿t
        //   quáº£ Ä‘Ă³** â€” khĂ´ng cĂ³ `if (...Rows.Count > 0) throw` nĂ o theo sau â‡’ guard trĂ¹ng MemberCarID **cháº¿t hoĂ n
        //   toĂ n** á»Ÿ hĂ m nĂ y (khĂ¡c `/membercar` nÆ¡i guard Ä‘Ă³ Sá»NG). Port giá»¯ Ä‘Ăºng: KHĂ”NG cháº·n trĂ¹ng MemberCarID.
        // đŸ”´ CĂ¹ng lĂºc GHI ÄĂˆ nhiá»u trÆ°á»ng cá»§a `Ser_Customer` (CusName báº¯t buá»™c; IDCardNo/ProvinceCode/DistrictCode/
        //   Tel/Mobile/Address theo luáº­t "rá»—ng = XOĂ" â€” khĂ¡c nhĂ³m "rá»—ng = giá»¯ nguyĂªn" hay gáº·p á»Ÿ cĂ¡c hĂ m khĂ¡c).
        // đŸ”´ `objDOB = StandardizeDateOrDBNull(strDOB)` Ä‘Æ°á»£c TĂNH nhÆ°ng dĂ²ng ghi tháº­t láº¡i dĂ¹ng `strDOB` (chuá»—i
        //   thĂ´, KHĂ”NG chuáº©n hoĂ¡) â€” biáº¿n `objDOB` cháº¿t, má»™t báº«y #411 khĂ¡c trong cĂ¹ng hĂ m.
        // đŸ”´ `strGender` chá»‰ nháº­n Ä‘Ăºng "1"/"0" (Flag.Active/Inactive), khĂ´ng pháº£i giá»›i tĂ­nh tá»± do.
        // âª Xe (theo DealerCode+FrameNo+CusID) nguá»“n Äá»ŒC THáº²NG `Rows[0]` KHĂ”NG guard tá»“n táº¡i trÆ°á»›c Ä‘Ă³ â‡’ xe khĂ´ng
        //   khá»›p bá»™ ba nĂ y sáº½ crash IndexOutOfRange á»Ÿ nguá»“n; Mini tráº£ `NotFound` thay vĂ¬ crash.
        app.MapPost("/api/servicecars/{frameNo}/membercar-and-customer", async (
            string frameNo, ServiceCarMemberAndCustomerDto dto, AppDbContext db, ITenantContext t) =>
        {
            var fn = frameNo.Trim().ToUpperInvariant();
            var dealer = (dto.DealerCode ?? "").Trim();
            var cusId = (dto.CusID ?? "").Trim();
            if (dealer.Length == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ mĂ£ Ä‘áº¡i lĂ½." });
            if (cusId.Length == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ mĂ£ khĂ¡ch hĂ ng." });

            var dealerRow = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.Status == "1");
            if (dealerRow is null) return Results.BadRequest(new { error = "Mst_Dealer_CheckDB", message = "Äáº¡i lĂ½ khĂ´ng tá»“n táº¡i hoáº·c khĂ´ng hoáº¡t Ä‘á»™ng.", dealer });

            var provinceCode = (dto.ProvinceCode ?? "").Trim().ToUpperInvariant();
            if (provinceCode.Length > 0 && !await db.MstProvinces.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == provinceCode))
                return Results.BadRequest(new { error = "Ser_CustomerCar_SalesCreate_InvalidProvinceCode", provinceCode });
            var districtCode = (dto.DistrictCode ?? "").Trim().ToUpperInvariant();
            if (districtCode.Length > 0 && !await db.MstDistricts.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == provinceCode && x.DistrictCode == districtCode))
                return Results.BadRequest(new { error = "Ser_CustomerCar_SalesCreate_InvalidDistrictCode", provinceCode, districtCode });
            if (string.IsNullOrWhiteSpace(dto.CusName))
                return Results.BadRequest(new { error = "CarSv_SerCarUpdate_InvalidCusName", message = "TĂªn khĂ¡ch hĂ ng khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
            var gender = (dto.Gender ?? "").Trim();
            if (gender.Length > 0 && gender != "1" && gender != "0")
                return Results.BadRequest(new { error = "CarSv_Ser_CustomerCar_SalesCreate_InvalidGender", message = "Giá»›i tĂ­nh chá»‰ nháº­n '1' hoáº·c '0'.", gender });

            var cus = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == cusId && x.DealerCode == dealer);
            if (cus is null) return Results.BadRequest(new { error = "CarSv_SerCarUpdate_Ser_CustomerNotFound", cusId, dealer });

            var car = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.FrameNo == fn && x.CusID == cusId);
            if (car is null)
                return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y xe theo Ä‘áº¡i lĂ½ + sá»‘ khung + mĂ£ khĂ¡ch hĂ ng (nguá»“n crash IndexOutOfRange á»Ÿ Ä‘Ă¢y, Mini tráº£ NotFound).", dealer, frameNo = fn, cusId });

            // KHĂ”NG cháº·n trĂ¹ng MemberCarID â€” port Ä‘Ăºng báº«y #411 cá»§a nguá»“n (guard tĂ­nh rá»“i bá»).
            car.MemberCarID = string.IsNullOrWhiteSpace(dto.MemberCarID) ? null : dto.MemberCarID.Trim();

            cus.CusName = dto.CusName!.Trim();
            cus.IDCardNo = string.IsNullOrWhiteSpace(dto.IDCardNo) ? null : dto.IDCardNo.Trim().ToUpperInvariant();
            cus.ProvinceCode = provinceCode.Length > 0 ? provinceCode : null;
            cus.DistrictCode = districtCode.Length > 0 ? districtCode : null;
            cus.Tel = string.IsNullOrWhiteSpace(dto.Tel) ? null : dto.Tel.Trim();
            cus.Mobile = string.IsNullOrWhiteSpace(dto.Mobile) ? null : dto.Mobile.Trim();
            cus.Address = string.IsNullOrWhiteSpace(dto.CusAddress) ? null : dto.CusAddress.Trim();
            cus.Sex = gender.Length > 0 ? gender : null;
            cus.DOB = dto.DOB;   // Mini kieu DateTime? nen buoc phai parse â€” nguon ghi chuoi tho (objDOB chuan hoa bi bo qua)
            cus.LogLUDateTime = DateTime.Now;

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                car.FrameNo, car.DealerCode, car.CusID, car.MemberCarID,
                cus.CusCode, cus.CusName, cus.IDCardNo, cus.ProvinceCode, cus.DistrictCode, cus.Tel, cus.Mobile, cus.Address, cus.Sex, cus.DOB,
                emptyClearsFieldNote = "IDCardNo/ProvinceCode/DistrictCode/Tel/Mobile/Address theo dung nguon: truyen rong se XOA gia tri cu (khac nhieu ham khac dung luat rong=giu nguyen).",
                duplicateMemberCarIdNotEnforcedNote = "Nguon TINH bo kiem trung MemberCarID (dtDB_Ser_Car_Check) nhung KHONG BAO GIO dung ket qua do â€” giu dung, khac /membercar o tren (guard SONG).",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #399 Sá»¬A THĂ”NG TIN XE (`FrmCustomerCarSearch` â†’ `SerCarUpdate`, `BizCarSv.Car.cs:328`) =====
        // TRACE 4 táº§ng: form â†’ `MstCarService.CarUpdate` (`:109`) â†’ WS `SerCarUpdate` â†’ biz `SerCarUpdate`.
        //
        // đŸ”´ **THAM Sá» ÄI Háº¾T Bá»N Táº¦NG Rá»’I KHĂ”NG AI DĂ™NG**: táº§ng service `JsonConvert.SerializeObject(objCrdMember)`
        //   (Ä‘á»‘i tÆ°á»£ng **há»™i viĂªn Loyalty**) vĂ  truyá»n lĂªn WS; biz nháº­n `string objCrdMember` â€” nhÆ°ng **toĂ n bá»™**
        //   khá»‘i `#region // Update PlateNo Loyalty` á»Ÿ cuá»‘i hĂ m **Ä‘Ă£ bá»‹ COMMENT**. â‡’ Äá»•i biá»ƒn sá»‘ **KHĂ”NG**
        //   Ä‘á»“ng bá»™ sang há»‡ Loyalty; cĂ´ng sá»©c serialize JSON qua bá»‘n táº§ng lĂ  **vĂ´ Ă­ch**.
        //   Äá»«ng port cĂ¡i tham sá»‘ nĂ y thĂ nh Ä‘Æ°á»ng ghi â€” nĂ³ lĂ  **luáº­t Ä‘Ă£ cháº¿t** (lá»‡ #305).
        // đŸ”´ HAI guard cá»§a nguá»“n, cáº£ hai Ä‘á»c trĂªn **DB Ä‘áº¡i lĂ½**:
        //   Â· `CheckExistCarID` â€” xe pháº£i tá»“n táº¡i;
        //   Â· `CheckExistPlateNoModify` â€” **biá»ƒn sá»‘ khĂ´ng Ä‘Æ°á»£c trĂ¹ng xe khĂ¡c** (loáº¡i trá»« chĂ­nh nĂ³).
        // â ï¸ Ghi `Ser_Car` trĂªn **Main + WH + Dealer** (Dealer cĂ³ Ä‘iá»u kiá»‡n), `alColumnEffective` liá»‡t kĂª
        //   **20 cá»™t** â€” khĂ´ng pháº£i cáº£ báº£ng.
        // đŸ“Œ MĂ n tĂ¬m kiáº¿m khĂ¡châ€“xe cÅ©ng gá»i `SerCustomerGetByCusIDOrPlateNo(strCusID, "")`: tĂªn cĂ³ 'OrPlateNo'
        //   nhÆ°ng thĂ¢n hĂ m **khĂ´ng dĂ¹ng tham sá»‘ biá»ƒn sá»‘**, vĂ  **cáº£ 4 nÆ¡i gá»i Ä‘á»u truyá»n rá»—ng** â‡’ ná»­a 'tĂ¬m theo
        //   biá»ƒn sá»‘' chÆ°a bao giá» cháº¡y. Endpoint `/api/servicecustomers/search` hiá»‡n cĂ³ **Ä‘Ăºng nguá»“n**: khĂ´ng tĂ¬m
        //   theo biá»ƒn sá»‘.
        // ===== đŸ”´ #424 Cáº¬P NHáº¬T NGĂ€Y ÄÄ‚NG KĂ Báº¢O HĂ€NH HĂ€NG LOáº T â€” nháº­p dá»Ÿ dang **khĂ´ng quay lui Ä‘Æ°á»£c**,
        //        vĂ  má»™t `break` Ä‘áº·t nháº§m chá»— **cáº¯t cá»¥t vĂ²ng Ä‘á»“ng bá»™ Ä‘áº¡i lĂ½** =====
        // TRACE: `FrmHTCUpdateWarrantyRegistrationDate.btnSave_Click` â†’ `SerCarHTCUpdateWarrantyDateService`
        //   â†’ WS `SerCarHTCUpdateWarrantyDate` (`WSCarSv.asmx.cs:8014`) â†’ biz (`BizCarSv.Car.cs:2125`).
        //
        // đŸ”´ **GHI Tá»ªNG DĂ’NG, KIá»‚M Tá»ªNG DĂ’NG, Dá»ªNG GIá»®A CHá»ªNG**: form láº·p qua lÆ°á»›i, **kiá»ƒm tra bĂªn TRONG vĂ²ng láº·p**
        //   vĂ  `return` ngay khi gáº·p dĂ²ng há»ng â€” **sau khi Ä‘Ă£ gá»i WS ghi cho má»i dĂ²ng phĂ­a trÆ°á»›c**.
        //   â‡’ Nháº­p 100 dĂ²ng mĂ  dĂ²ng thá»© 50 sai: **49 dĂ²ng Ä‘áº§u ÄĂƒ ghi vĂ o CSDL**, 51 dĂ²ng sau khĂ´ng.
        //     Há»™p thoáº¡i chá»‰ nĂ³i dĂ²ng Ä‘Ă³ sai, **khĂ´ng nĂ³i gĂ¬ vá» viá»‡c Ä‘Ă£ ghi má»™t ná»­a**. KhĂ´ng cĂ³ giao dá»‹ch bao ngoĂ i.
        //   đŸ“Œ MiniHTC **Cá» Ă Lá»†CH**: kiá»ƒm **TOĂ€N Bá»˜ trÆ°á»›c**, cĂ³ lá»—i thĂ¬ **khĂ´ng ghi dĂ²ng nĂ o**, vĂ  tráº£ vá» danh
        //     sĂ¡ch lá»—i theo tá»«ng dĂ²ng. Ghi ná»­a chá»«ng má»™t cĂ¡ch im láº·ng lĂ  thá»© khĂ´ng nĂªn tĂ¡i hiá»‡n.
        //
        // đŸ”´ **GUARD NGĂ€Y Rá»–NG LĂ€ CODE CHáº¾T**: form gá»i `Convert.ToDateTime(row[...])` **TRÆ¯á»C** khi kiá»ƒm
        //   `IsEmpty(strWarrantyRegistrationDate)` â‡’ Ă´ ngĂ y Ä‘á»ƒ trá»‘ng **nĂ©m FormatException trÆ°á»›c**, rÆ¡i vĂ o
        //   `catch` chung vĂ  hiá»‡n há»™p lá»—i ká»¹ thuáº­t. CĂ¢u *"NgĂ y báº£o hĂ nh khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng"* **khĂ´ng bao giá» hiá»‡n**.
        //   â ï¸ `Convert.ToDateTime` cĂ²n phá»¥ thuá»™c **vÄƒn hoĂ¡ mĂ¡y** (cĂ¹ng lá»‡ #421).
        // đŸ”´ **Kiá»ƒm trĂ¹ng VIN quĂ©t láº¡i cáº£ báº£ng cho Má»–I dĂ²ng** (`dt_Guarantee.Select(FrameNo = X)`) â‡’ O(nÂ²), vĂ 
        //   vĂ¬ náº±m trong vĂ²ng láº·p nĂªn trĂ¹ng chá»‰ bá»‹ phĂ¡t hiá»‡n **khi cháº¡m dĂ²ng Ä‘áº§u tiĂªn cá»§a cáº·p** â€” láº¡i lĂ  sau khi
        //   cĂ¡c dĂ²ng trÆ°á»›c Ä‘Ă£ ghi.
        //
        // đŸ”´ **GUARD Cá»¦A BIZ** (Ä‘á»c `#region // Check`, trĂ­ch nguyĂªn): hai cĂ¡i, cáº£ hai Ä‘á»u nĂ©m lá»—i:
        //   1. VIN pháº£i tá»“n táº¡i trong `ser_car` â†’ `SerCarHTCUpdateWarrantyDate_SerCarNotFound`.
        //   2. `DateBuyCar` (ngĂ y mua xe) **khĂ´ng Ä‘Æ°á»£c sau** ngĂ y Ä‘Äƒng kĂ½ báº£o hĂ nh
        //      â†’ `SerCarHTCUpdateWarrantyDate_InvalidWarrantyRegistrationDate`.
        //   â ï¸ CĂ¢u kiá»ƒm VIN **KHĂ”NG lá»c DealerCode** dĂ¹ tham sá»‘ `strDealerCode` cĂ³ Ä‘Æ°á»£c truyá»n vĂ  trim â‡’ cáº­p nháº­t
        //     Ä‘Æ°á»£c VIN thuá»™c **Ä‘áº¡i lĂ½ khĂ¡c**. Báº¥t Ä‘á»‘i xá»©ng Ä‘Ă¡ng ngá», ghi láº¡i.
        //   â ï¸ `DateBuyCar` lÆ°u dáº¡ng **CHUá»–I** vĂ  so báº±ng `Convert.ToDateTime` â‡’ láº¡i phá»¥ thuá»™c vÄƒn hoĂ¡.
        //
        // đŸ”´ **BA NÆ I GHI + RPC SANG Tá»ªNG Äáº I LĂ**: biz má»Ÿ **ba** giao dá»‹ch (`_dbMain`, `_dbWH`, `_dbDealer`) rá»“i
        //   `SaveData("Ser_Car", â€¦)` **ba láº§n**; sau Ä‘Ă³ cĂ²n duyá»‡t danh sĂ¡ch Ä‘áº¡i lĂ½, láº¥y `WSURLADDR` tá»« `Mst_Network`
        //   vĂ  gá»i **web service cá»§a Tá»ªNG Ä‘áº¡i lĂ½** (`ws.SerCarHTCUpdateWarrantyDate_SaveDealer`).
        //   â‡’ Má»™t thao tĂ¡c trĂ´ng nhÆ° "sá»­a má»™t Ă´ ngĂ y" thá»±c cháº¥t lĂ  **ghi ba CSDL + N lá»i gá»i liĂªn há»‡ thá»‘ng**.
        //   đŸ”´ Trong vĂ²ng Ä‘Ă³: `if (string.IsNullOrEmpty(strUrl)) **break**;` â€” **`break` chá»© khĂ´ng pháº£i `continue`**
        //     â‡’ gáº·p **má»™t** Ä‘áº¡i lĂ½ chÆ°a khai URL lĂ  **bá» luĂ´n Táº¤T Cáº¢ Ä‘áº¡i lĂ½ cĂ²n láº¡i** trong danh sĂ¡ch, im láº·ng.
        //     Äáº¡i lĂ½ Ä‘á»©ng sau trong danh sĂ¡ch **khĂ´ng bao giá» Ä‘Æ°á»£c Ä‘á»“ng bá»™**, vĂ  khĂ´ng ai biáº¿t.
        //   â ï¸ DĂ²ng `//if (strDealer.Equals("VS058"))` lĂ  bá»™ lá»c gá»¡ lá»—i **Ä‘Ă£ bá»‹ comment** â€” port dĂ²ng ACTIVE.
        //   đŸ“Œ MiniHTC má»™t CSDL, khĂ´ng cĂ³ RPC â‡’ ghi cá» `dealerPushNotModelled` thay vĂ¬ giáº£ vá» Ä‘Ă£ Ä‘á»“ng bá»™.
        app.MapPost("/api/servicecars/warranty-registration-date", async (WarrantyRegDateImportDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var rows = dto.Rows ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "LÆ°á»›i dá»¯ liá»‡u trá»‘ng" });

            var now = DateTime.Now;
            var errors = new List<object>();

            // TrĂ¹ng VIN trong chĂ­nh tá»‡p nháº­p (nguá»“n kiá»ƒm báº±ng cĂ¡ch quĂ©t láº¡i cáº£ báº£ng má»—i dĂ²ng).
            var dupVins = rows.GroupBy(r => (r.FrameNo ?? "").Trim())
                .Where(g => g.Key.Length > 0 && g.Count() > 1).Select(g => g.Key).ToHashSet();

            var vins = rows.Select(r => (r.FrameNo ?? "").Trim()).Where(v => v.Length > 0).Distinct().ToList();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId && vins.Contains(c.FrameNo)).ToListAsync();
            var carByVin = cars.GroupBy(c => c.FrameNo).ToDictionary(g => g.Key, g => g.First());

            // --- KIá»‚M TOĂ€N Bá»˜ TRÆ¯á»C (cá»‘ Ă½ lá»‡ch nguá»“n: nguá»“n kiá»ƒm-vĂ -ghi xen káº½).
            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i]; var line = i + 1;
                var vin = (r.FrameNo ?? "").Trim();
                if (vin.Length == 0)
                { errors.Add(new { line, error = "Sá»‘ Vin khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng" }); continue; }
                if (r.WarrantyRegistrationDate == null)
                { errors.Add(new { line, vin, error = "NgĂ y báº£o hĂ nh khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng" }); continue; }
                if (r.WarrantyRegistrationDate.Value > now)
                { errors.Add(new { line, vin, error = "NgĂ y báº£o hĂ nh khĂ´ng Ä‘Æ°á»£c lá»›n hÆ¡n ngĂ y hiá»‡n táº¡i" }); continue; }
                if (dupVins.Contains(vin))
                { errors.Add(new { line, vin, error = "Sá»‘ Vin khĂ´ng Ä‘Æ°á»£c trĂ¹ng nhau" }); continue; }
                if (!carByVin.TryGetValue(vin, out var car))
                { errors.Add(new { line, vin, error = "SerCarHTCUpdateWarrantyDate_SerCarNotFound" }); continue; }
                // Guard biz #2: ngĂ y mua xe khĂ´ng Ä‘Æ°á»£c SAU ngĂ y Ä‘Äƒng kĂ½ báº£o hĂ nh. DateBuyCar lÆ°u dáº¡ng CHUá»–I.
                if (!string.IsNullOrWhiteSpace(car.DateBuyCar)
                    && DateTime.TryParse(car.DateBuyCar, out var buy)
                    && buy > r.WarrantyRegistrationDate.Value)
                    errors.Add(new
                    {
                        line, vin, error = "SerCarHTCUpdateWarrantyDate_InvalidWarrantyRegistrationDate",
                        dateBuyCar = car.DateBuyCar, warrantyRegistrationDate = r.WarrantyRegistrationDate,
                    });
            }

            if (errors.Count > 0)
                return Results.BadRequest(new
                {
                    error = "CĂ³ dĂ²ng khĂ´ng há»£p lá»‡ â€” KHĂ”NG ghi dĂ²ng nĂ o.", errorCount = errors.Count, errors,
                    divergenceNote = "Cá» Ă Lá»†CH NGUá»’N: nguá»“n kiá»ƒm vĂ  ghi XEN Káº¼ trong cĂ¹ng vĂ²ng láº·p nĂªn khi gáº·p "
                        + "dĂ²ng há»ng nĂ³ Ä‘Ă£ ghi xong má»i dĂ²ng phĂ­a trÆ°á»›c vĂ  khĂ´ng quay lui Ä‘Æ°á»£c. MiniHTC kiá»ƒm toĂ n "
                        + "bá»™ trÆ°á»›c, sai thĂ¬ khĂ´ng ghi gĂ¬.",
                });

            // --- GHI (má»™t CSDL; nguá»“n ghi Main + WH + Dealer rá»“i cĂ²n RPC sang tá»«ng Ä‘áº¡i lĂ½).
            // #1188 SUA BUG THAT: nguon SerCarHTCUpdateWarrantyDate (BizCarSv.Car.cs:2118+141-143) ghi
            // LogLUDateTime/LogLUBy tren dt_Ser_CarUpdate â€” port cu chua tung dong dau (khac han SerCarUpdate
            // tran, von KHONG ghi cot nao, da xac nhan o #1051).
            var by1188 = (partnerUserCode ?? "system").Trim(); var now1188 = DateTime.Now;
            var updated = 0;
            foreach (var r in rows)
            {
                var car = carByVin[(r.FrameNo ?? "").Trim()];
                car.WarrantyRegistrationDate = r.WarrantyRegistrationDate;
                car.LogLUDateTime = now1188; car.LogLUBy = by1188;
                // ServiceCar khong co cot UpdatedAt
                updated++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                updated,
                allOrNothingNote = "ÄĂ£ kiá»ƒm toĂ n bá»™ trÆ°á»›c khi ghi. Nguá»“n thĂ¬ ghi dáº§n tá»«ng dĂ²ng vĂ  Dá»ªNG giá»¯a chá»«ng "
                    + "khi gáº·p lá»—i, Ä‘á»ƒ láº¡i dá»¯ liá»‡u ghi má»™t ná»­a mĂ  khĂ´ng thĂ´ng bĂ¡o.",
                deadGuardNote = "Trong nguá»“n, Convert.ToDateTime cháº¡y TRÆ¯á»C khi kiá»ƒm ngĂ y rá»—ng â‡’ cĂ¢u 'NgĂ y báº£o "
                    + "hĂ nh khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng' lĂ  CODE CHáº¾T, Ă´ trá»‘ng chá»‰ nĂ©m FormatException.",
                tripleWriteNotModelled = true,
                tripleWriteNote = "Biz má»Ÿ BA giao dá»‹ch (Main/WH/Dealer) vĂ  SaveData(\"Ser_Car\") ba láº§n. MiniHTC "
                    + "má»™t CSDL â‡’ chá»‰ ghi má»™t nÆ¡i.",
                dealerPushNotModelled = true,
                dealerPushNote = "Biz cĂ²n duyá»‡t Mst_Network láº¥y WSURLADDR vĂ  gá»i web service Cá»¦A Tá»ªNG Äáº I LĂ "
                    + "(SerCarHTCUpdateWarrantyDate_SaveDealer). MiniHTC khĂ´ng cĂ³ RPC â‡’ bĂ¡o cá», khĂ´ng giáº£ vá» Ä‘Ă£ Ä‘á»“ng bá»™.",
                dealerLoopBreakBugNote = "đŸ”´ Trong vĂ²ng Ä‘Ă³ nguá»“n dĂ¹ng `if (string.IsNullOrEmpty(strUrl)) break;` â€” "
                    + "BREAK chá»© khĂ´ng pháº£i CONTINUE â‡’ má»™t Ä‘áº¡i lĂ½ chÆ°a khai URL sáº½ Cáº®T Cá»¤T toĂ n bá»™ Ä‘áº¡i lĂ½ cĂ²n láº¡i "
                    + "trong danh sĂ¡ch, im láº·ng. CĂ¡c Ä‘áº¡i lĂ½ Ä‘á»©ng sau khĂ´ng bao giá» Ä‘Æ°á»£c Ä‘á»“ng bá»™.",
                crossDealerNote = "CĂ¢u kiá»ƒm VIN cá»§a biz KHĂ”NG lá»c DealerCode dĂ¹ cĂ³ nháº­n tham sá»‘ Ä‘Ă³ â‡’ cáº­p nháº­t "
                    + "Ä‘Æ°á»£c VIN thuá»™c Ä‘áº¡i lĂ½ khĂ¡c. Báº¥t Ä‘á»‘i xá»©ng Ä‘Ă¡ng ngá».",
                excelHeaderNote = "Tá»‡p nháº­p cá»§a nguá»“n Ä‘á»c báº±ng ExcelImport.Query(file, \"Ser_Car\", \"A2\") "
                    + "â‡’ HEADER á» DĂ’NG 2 (lá»‡ #402).",
            });
        }).RequireAuthorization();


        app.MapPut("/api/servicecars/{vin}", async (string vin, ServiceCarUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            vin = (vin ?? "").Trim().ToUpperInvariant();
            var car = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FrameNo == vin);
            if (car is null) return Results.NotFound(new { vin });

            // Guard: biá»ƒn sá»‘ khĂ´ng trĂ¹ng XE KHĂC (loáº¡i trá»« chĂ­nh nĂ³) â€” Ä‘Ăºng CheckExistPlateNoModify.
            if (!string.IsNullOrWhiteSpace(dto.PlateNo))
            {
                var plate = dto.PlateNo!.Trim().ToUpperInvariant();
                var dup = await db.ServiceCars.AnyAsync(x => x.OrgId == t.OrgId && x.Id != car.Id && x.PlateNo == plate);
                if (dup) return Results.BadRequest(new { error = "Biá»ƒn sá»‘ Ä‘Ă£ thuá»™c vá» xe khĂ¡c.", plateNo = plate });
            }

            var plateOld = car.PlateNo;

            // 20 cá»™t cá»§a alColumnEffective, giá»¯ Ä‘Ăºng danh sĂ¡ch nguá»“n.
            car.DealerCode = dto.DealerCode ?? car.DealerCode;
            car.CusID = dto.CusID ?? car.CusID;
            car.ModelCode = dto.ModelID ?? car.ModelCode;
            if (!string.IsNullOrWhiteSpace(dto.PlateNo)) car.PlateNo = dto.PlateNo!.Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(dto.FrameNo)) car.FrameNo = dto.FrameNo!.Trim().ToUpperInvariant();
            car.EngineNo = dto.EngineNo ?? car.EngineNo;
            car.ProductYear = dto.ProductYear ?? car.ProductYear;
            car.ColorCode = dto.ColorCode ?? car.ColorCode;
            car.WarrantyRegistrationDate = dto.WarrantyRegistrationDate ?? car.WarrantyRegistrationDate;
            car.DateBuyCar = dto.DateBuyCar ?? car.DateBuyCar;
            if (dto.CurrentKm is not null) car.CurrentKm = dto.CurrentKm.Value;
            car.TradeMark = dto.TradeMarkCode ?? car.TradeMark;
            car.SalesCarID = dto.SalesCarID ?? car.SalesCarID;
            car.InsStartDate = dto.InsStartDate ?? car.InsStartDate;
            car.InsNo = dto.InsNo ?? car.InsNo;
            car.InsFinishedDate = dto.InsFinishedDate ?? car.InsFinishedDate;
            car.InsContractNo = dto.InsContractNo ?? car.InsContractNo;
            car.FlagActive = dto.IsActive ?? car.FlagActive;
            car.Note = dto.Note ?? car.Note;
            await db.SaveChangesAsync();

            var plateChanged = !string.Equals(plateOld, car.PlateNo, StringComparison.OrdinalIgnoreCase);
            return Results.Ok(new
            {
                car.FrameNo, car.PlateNo, car.DealerCode, car.CusID, car.ModelCode, car.FlagActive,
                plateChanged, plateOld,
                loyaltySyncDead = true,
                loyaltyNote = "Nguá»“n nháº­n Ä‘á»‘i tÆ°á»£ng há»™i viĂªn Loyalty dÆ°á»›i dáº¡ng JSON qua Cáº¢ Bá»N táº§ng, nhÆ°ng khá»‘i "
                    + "\"Update PlateNo Loyalty\" ÄĂƒ Bá» COMMENT â‡’ Ä‘á»•i biá»ƒn sá»‘ KHĂ”NG Ä‘á»“ng bá»™ sang Loyalty. Luáº­t Ä‘Ă£ cháº¿t.",
                columnsNote = "Nguá»“n liá»‡t kĂª ÄĂNG 20 cá»™t trong alColumnEffective â€” khĂ´ng ghi cáº£ báº£ng.",
                dualWriteNote = "Nguá»“n ghi Ser_Car trĂªn Main + WH + Dealer; MiniHTC má»™t CSDL.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/servicecars/{vin}/toggle", async (string vin, AppDbContext db, ITenantContext t) =>
        {
            vin = vin.Trim().ToUpperInvariant();
            var x = await db.ServiceCars.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.FrameNo == vin);
            if (x is null) return Results.NotFound(new { vin });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { x.FrameNo, flagActive = x.FlagActive });
        }).RequireAuthorization();


        // ===== BĂ¡o giĂ¡ sá»­a chá»¯a â€” â›” #393 Há»¢P NHáº¤T SONG SINH: bĂ¡o giĂ¡ FrmQuotation = Ser_RO giai Ä‘oáº¡n CRE/PRT (báº£n chuáº©n RepairOrder, #392).
        // Route nĂ y lĂ  BĂ DANH CHá»ˆ Äá»ŒC giá»¯ hĂ¬nh JSON cÅ© (QuoteNo = RONo, PlateNo = LicensePlate, LaborTotal = Î£ tiá»n cĂ´ng, PartTotal = Î£ SLĂ—Ä‘Æ¡n giĂ¡,
        // Status = mĂ£ Ser_RO_Stage). Táº¡o bĂ¡o giĂ¡ = POST /api/repairorders (ra CRE); "duyá»‡t" = POST /api/repairorders/{no}/create-ro; huá»· = /reject.
        app.MapGet("/api/servicequotations", async (AppDbContext db, ITenantContext t, string? q, string? status) =>
        {
            var query = db.RepairOrders.Where(x => x.OrgId == t.OrgId && (x.Status == "CRE" || x.Status == "PRT"));
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.RONo.Contains(q!) || x.LicensePlate.Contains(q!));
            if (!string.IsNullOrWhiteSpace(status)) { var st = RoCode(status); query = query.Where(x => x.Status == st); }
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.Id, QuoteNo = x.RONo, x.RONo, x.Vin, PlateNo = x.LicensePlate, x.CusName,
                LaborTotal = db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == x.Id).Sum(s => (decimal?)s.Amount) ?? 0,
                PartTotal = db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == x.Id).Sum(p => (decimal?)(p.NeedQty * p.UnitPrice)) ?? 0,
                x.Status, InsuranceDeductible = x.InsuranceDeductible ?? 0, x.CreatedAt   // #1304
            }).ToListAsync();
            var rows = items.Select(x => new { x.Id, x.QuoteNo, x.RONo, x.Vin, x.PlateNo, x.CusName, x.LaborTotal, x.PartTotal, GrandTotal = x.LaborTotal + x.PartTotal, x.Status, x.InsuranceDeductible }).ToList();
            return Results.Ok(new { count = rows.Count, totalValue = rows.Sum(i => i.GrandTotal), items = rows, mergedInto = "/api/repairorders" });
        }).RequireAuthorization();


        app.MapPost("/api/servicequotations", (ServiceQuotationDto dto) =>
            Results.BadRequest(new { error = "BĂ¡o giĂ¡ = lá»‡nh sá»­a chá»¯a giai Ä‘oáº¡n CRE (Ser_RO_Create). Táº¡o qua /api/repairorders.", route = "/api/repairorders", page = "/repairorder.html" })).RequireAuthorization();


        app.MapGet("/api/servicequotations/{id}/detail", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var labors = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == id).AsNoTracking().ToListAsync();
            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == id).AsNoTracking().ToListAsync();
            return Results.Ok(new { QuoteNo = h.RONo, h.RONo, PlateNo = h.LicensePlate, h.CusName, h.Status,
                labors = labors.Select(x => new { x.SerCode, x.SerName, x.Amount, x.ExpenseType }), parts = parts.Select(x => new { x.PartCode, x.PartName, Quantity = x.NeedQty, Price = x.UnitPrice, x.ExpenseType }),
                mergedInto = $"/api/repairorders/{h.RONo}" });
        }).RequireAuthorization();


        app.MapPost("/api/servicequotations/{id}/status", (long id, ServiceQuotationStatusDto dto) =>
            Results.BadRequest(new { error = "Duyá»‡t bĂ¡o giĂ¡ = Táº¡o RO (Ser_RO_CreateRO); huá»· = tá»« chá»‘i RO.", route = "/api/repairorders/{no}/create-ro | /reject" })).RequireAuthorization();


        // ===== Thá»‘ng kĂª báº£o hĂ nh theo chiá»u (report tĂ¡i-dĂ¹ng ServiceWarrantyClaim â€” port 1:1 FrmChartWarrantyDealer/Month + FrmTK_WarrantyModel, TCMotor) =====
        // dimension: dealer | month | type. Äáº¿m sá»‘ ÄN + tá»•ng tiá»n + sá»‘ Ä‘Ă£ cháº¥p thuáº­n, gá»™p theo chiá»u.
        app.MapGet("/api/report/warranty-stats", async (AppDbContext db, ITenantContext t, string? dimension, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) q = q.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.CreatedAt < toDate.Value.Date.AddDays(1));
            var claims = await q.Select(x => new { x.DealerCode, x.WarrantyType, x.Amount, x.WarrantyStatus, x.CreatedAt }).ToListAsync();
            var dim = (dimension ?? "dealer").Trim().ToLowerInvariant();
            var keyed = claims.Select(c => new
            {
                key = dim == "month" ? c.CreatedAt.ToString("yyyy-MM") : dim == "type" ? (c.WarrantyType ?? "(khĂ´ng loáº¡i)") : (c.DealerCode ?? "(khĂ´ng rĂµ)"),
                c.Amount, c.WarrantyStatus
            });
            var rows = keyed.GroupBy(c => c.key).Select(g => new
            {
                key = g.Key, claims = g.Count(), totalAmount = g.Sum(x => x.Amount),
                accepted = g.Count(x => x.WarrantyStatus == "ACCE"), acceptedAmount = g.Where(x => x.WarrantyStatus == "ACCE").Sum(x => x.Amount)
            }).OrderByDescending(r => r.totalAmount).ToList();
            return Results.Ok(new { dimension = dim, count = rows.Count, totalClaims = claims.Count, grandAmount = rows.Sum(r => r.totalAmount), rows });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o chiáº¿n dá»‹ch marketing (report tĂ¡i-dĂ¹ng ServiceCampaign â€” port 1:1 FrmReportCamMarketingHTC/FrmCamExportRpt, TCMotor) =====
        app.MapGet("/api/report/campaign-marketing", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.ServiceCampaigns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            var cams = await q.OrderByDescending(x => x.Id).Select(x => new { x.Id, x.CamNo, x.CamName, x.CamDesc, x.ConditionDealer, x.Status, x.StartDate, x.EndDate, x.CreatedAt }).ToListAsync();   // #1321 Â§12
            var partAgg = await db.ServiceCampaignParts.Where(p => p.OrgId == t.OrgId)
                .GroupBy(p => p.ServiceCampaignId)
                .Select(g => new { camId = g.Key, parts = g.Count(), avgDiscount = g.Average(x => x.PercentDiscount), maxDiscount = g.Max(x => x.PercentDiscount) }).ToListAsync();
            var pMap = partAgg.ToDictionary(x => x.camId, x => x);
            var rows = cams.Select(c => {
                pMap.TryGetValue(c.Id, out var pa);
                return new { c.CamNo, c.CamName, c.CamDesc, c.ConditionDealer, c.Status,
                    startDate = c.StartDate.HasValue ? c.StartDate.Value.ToString("yyyy-MM-dd") : "",
                    endDate = c.EndDate.HasValue ? c.EndDate.Value.ToString("yyyy-MM-dd") : "",
                    c.CreatedAt,
                    parts = pa?.parts ?? 0, avgDiscount = pa != null ? Math.Round(pa.avgDiscount, 1) : 0m, maxDiscount = pa?.maxDiscount ?? 0m };
            }).ToList();
            var byStatus = cams.GroupBy(c => c.Status).Select(g => new { status = g.Key, count = g.Count() }).ToList();
            return Results.Ok(new { count = rows.Count, active = cams.Count(c => c.Status == "Active"), byStatus, rows });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o báº£o hĂ nh gá»­i DMS (report tĂ¡i-dĂ¹ng ServiceWarrantyClaim â€” port 1:1 FrmRpt_DMSSer_Rpt_DMSClaim, TCMotor) =====
        //
        // ===== đŸ”´đŸ”´đŸ”´ #683 Äá»ŒC NGUá»’N THáº¬T `Rpt_DMSSer_Rpt_DMSClaim_WH` â€” BĂO CĂO NĂ€Y GHĂ‰P **HAI Há»† NGOĂ€I** =====
        // (`Report.Special.Warranty.cs:4160-4374`, md5 `2f9c41fc` **KHá»P** mĂ¡y 150. Báº£n Main `:3946-4158`, md5 `3b728df1`.
        //  WS `WSCarSv.asmx.cs:33762` gá»i tháº³ng.)
        // đŸ”´ HĂ m **khĂ´ng cĂ³ SQL**; nĂ³ ghĂ©p **hai nguá»“n ngoĂ i**:
        //   â‘  `ws.Rpt_DMSSer_Rpt_DMSClaim_WH(...)` â†’ há»‡ **DMS.Sales** (báº£ng chĂ­nh),
        //   â‘¡ `postWebApi_DMSClaimByClaimType(...)` â†’ REST **iCIC/HCC** (báº£ng `DMSClaimByClaimType`, khiáº¿u náº¡i theo loáº¡i).
        //   â‡’ Port hiá»‡n táº¡i cá»§a MiniHTC tá»± tĂ­nh tá»« `ServiceWarrantyClaims` â€” **khĂ´ng pháº£i** dá»¯ liá»‡u cá»§a hai há»‡ Ä‘Ă³.
        //     Giá»¯ nguyĂªn pháº§n Ä‘ang cháº¡y, **ghi rĂµ Ä‘Ă¢y lĂ  Xáº¤P Xá»ˆ** vĂ  nĂªu cĂ¡c cáº¡m báº«y cá»§a nguá»“n.
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢NG Äáº¦U Cá»¦A Báº¢N KHO Äáº¶T TĂN CĂ“ `_WH`, NHÆ¯NG KHĂ”NG CLIENT NĂ€O Äá»ŒC TĂN ÄĂ“**:
        //   `dsGetData.Tables[0].TableName = **strFunctionName**` â‡’ báº£n kho Ä‘áº·t `"Rpt_DMSSer_Rpt_DMSClaim_WH"`.
        //   đŸ“Œ Grep toĂ n cĂ¢y: **0** chá»— Ä‘á»c `Tables["Rpt_DMSSer_Rpt_DMSClaim_WH"]`; client duy nháº¥t
        //   (`Service.ReportService.cs:1317`) Ä‘á»c `Tables["**Rpt_DMSSer_Rpt_DMSClaim**"]` (khĂ´ng `_WH`)
        //   â‡’ ai dĂ¹ng láº¡i Ä‘oáº¡n Ä‘á»c Ä‘Ă³ cho báº£n kho sáº½ nháº­n **`null`** rá»“i `NullReferenceException`.
        //   â ï¸ Äá»‘i chiáº¿u #680: á»Ÿ Ä‘Ă³ **ngÆ°á»£c láº¡i** â€” báº£n kho dĂ¹ng **háº±ng chuá»—i** khĂ´ng `_WH`, báº£n Main dĂ¹ng biáº¿n.
        //     Hai file, **hai quy Æ°á»›c ngÆ°á»£c nhau**, cĂ¹ng má»™t Ä‘á»™i.
        // đŸ”´đŸ”´đŸ”´ **BĂ“C TOĂN Tá»¬ Báº°NG Cáº®T Cá»¨NG 3 KĂ Tá»°** (guard theo **Vá» TRĂ KĂ Tá»°**, há» #411 nhÆ°ng trĂªn chuá»—i):
        //     `dealerCode = strDealerCodeConditionList.Substring(3, strDealerCodeConditionList.Length - 3);`
        //   đŸ“Œ Truy tá»›i **giĂ¡ trá»‹ tháº­t** (luáº­t #410): client ghĂ©p `"in " + Util.StretchListStringNew(lstDealerCode)`
        //     (`Service.ReportService.cs:1308`), vĂ  `StretchListStringNew` (`Common/Util.cs:160`) ná»‘i báº±ng **dáº¥u pháº©y**
        //     â‡’ chuá»—i lĂ  `"in VN030,VN031"` â‡’ `Substring(3)` cho `VN030,VN031`. **ÄĂºng cho Ä‘Ăºng má»™t cĂ¡ch ghĂ©p nĂ y.**
        //     Äá»•i toĂ¡n tá»­ sang `"="` (1 kĂ½ tá»±) hay `"like "` (5) â‡’ mĂ£ Ä‘áº¡i lĂ½ **lá»‡ch kĂ½ tá»±**, khĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o.
        //   đŸ“Œ VĂ  trÆ°á»ng `dealercode` (tĂªn **sá»‘ Ă­t**) cá»§a HCC nháº­n **danh sĂ¡ch phĂ¢n tĂ¡ch báº±ng dáº¥u pháº©y** â€” chá»‰ cháº¡y náº¿u
        //     phĂ­a HCC tá»± tĂ¡ch. KhĂ´ng kiá»ƒm chá»©ng Ä‘Æ°á»£c tá»« nguá»“n â‡’ ghi lĂ  **rá»§i ro cáº§n Ä‘o**, khĂ´ng káº¿t luáº­n.
        // đŸ”´đŸ”´ **HAI HĂ€M GHĂ‰P DANH SĂCH DĂ™NG HAI Dáº¤U PHĂ‚N TĂCH KHĂC NHAU**: đŸ“Œ Ä‘áº¿m â€” `StretchListString` (ná»‘i báº±ng
        //   **`|`**, Ä‘Ăºng dáº¥u mĂ  `BuildClauseConditionList(â€¦, "|")` tĂ¡ch) = **43** site; `StretchListString**New**`
        //   (ná»‘i báº±ng **`,`**) = **3** site. CĂ¹ng loáº¡i tham sá»‘ `â€¦ConditionList` nhÆ°ng **hai bá»™ phĂ¢n tĂ¡ch**.
        // đŸ”´đŸ”´ **Báº¢NG HCC Rá»–NG THĂŒ KHĂ”NG CĂ“ Cá»˜T NĂ€O**: `DataTable dtDB_DmsClaim_HCC = new DataTable("DMSClaimByClaimType")`
        //   chá»‰ Ä‘Æ°á»£c náº¡p schema khi `lst_DmsClaim_Return.Count > 0` â‡’ HCC tráº£ 0 dĂ²ng thĂ¬ client nháº­n báº£ng **khĂ´ng cá»™t**,
        //   khĂ¡c háº³n "cĂ³ cá»™t, 0 dĂ²ng" â‡’ lÆ°á»›i cĂ³ thá»ƒ vá»¡ thay vĂ¬ hiá»‡n rá»—ng.
        // đŸ”´đŸ”´ **Cáº¢ HAI `throw` Cá»¦A NHĂNH HCC Láº I Bá» NUá»T** bá»Ÿi `catch (Exception ex)` bao ngoĂ i (chá»‰ ghi lá»—i rá»“i cháº£y
        //   tiáº¿p xuá»‘ng `// Return Good:`) â€” **cĂ¹ng cáº¥u trĂºc vá»›i #680**, nay lĂ  **site thá»© hai**.
        //   đŸ“Œ Äáº¿m trong `TERP.BizCarSv`: `CProcessException.Process(...)` **khĂ´ng** kĂ¨m `return` = **272** site;
        //     kĂ¨m `return` = **1044** â‡’ dáº¡ng "ghi lá»—i rá»“i Ä‘i tiáº¿p" lĂ  **thiá»ƒu sá»‘ lá»›n (`21%)**.
        //     â ï¸ **KhĂ´ng** káº¿t luáº­n cáº£ 272 Ä‘á»u sai â€” má»™t sá»‘ náº±m trong vĂ²ng láº·p lĂ  chá»§ Ä‘Ă­ch; cáº§n phĂ¢n loáº¡i theo vai trĂ².
        // âª **Ă‚M TĂNH â€” mĂ£ lá»—i `â€¦_FromDMSSale` KHĂ”NG cĂ³ biáº¿n thá»ƒ `_WH` lĂ  CHá»¦ ÄĂCH**: `TERP.Constants/Error.CarSv.cs`
        //   `:1794-1797` chá»‰ khai `Rpt_DMSSer_Rpt_DMSClaim` Â· `â€¦_WH` Â· `â€¦_FromDMSSale` Â· `â€¦_FromiCIC`
        //   â‡’ hai báº£n sinh Ä‘Ă´i **buá»™c pháº£i** dĂ¹ng chung mĂ£ `_FromDMSSale`. KhĂ´ng pháº£i sÆ¡ suáº¥t.
        // đŸ”´ `Timeout = 123456000` (`34 giá») trĂªn WS client â€” náº±m trong loáº¡t site Ä‘Ă£ Ä‘áº¿m trÆ°á»›c Ä‘Ă¢y.
        // đŸ”´ Báº£n Main cĂ²n má»™t dĂ²ng **URL test bá»‹ comment** kĂ¨m **IP:cá»•ng cá»©ng** (`14.238.1.12:11208`, trá» `â€¦Sales.WH.WS`
        //   dĂ¹ náº±m trong hĂ m Main). Port **dĂ²ng ACTIVE**, chá»‰ ghi láº¡i nhÆ° mĂ¹i cáº¥u hĂ¬nh.
        app.MapGet("/api/report/dms-claim", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId && x.WarrantyStatus != "PEND"); // Ä‘Ă£ gá»­i DMS
            if (fromDate.HasValue) q = q.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.CreatedAt < toDate.Value.Date.AddDays(1));
            var claims = await q.Select(x => new { x.ROWNo, x.DealerCode, x.Vin, x.PlateNo, x.WarrantyType, x.Amount, x.WarrantyStatus }).ToListAsync();
            var byStatus = claims.GroupBy(c => c.WarrantyStatus).Select(g => new { status = g.Key, count = g.Count(), amount = g.Sum(x => x.Amount) }).ToList();
            var accepted = claims.Count(c => c.WarrantyStatus == "ACCE");
            var decided = claims.Count(c => c.WarrantyStatus == "ACCE" || c.WarrantyStatus == "REJ");
            var acceptRate = decided > 0 ? Math.Round((decimal)accepted / decided * 100, 1) : 0m;
            var rows = claims.OrderByDescending(c => c.Amount).Select(c => new { c.ROWNo, c.DealerCode, c.Vin, c.PlateNo, c.WarrantyType, c.Amount, c.WarrantyStatus }).ToList();
            return Results.Ok(new { count = claims.Count, totalAmount = claims.Sum(c => c.Amount), accepted, acceptRate, byStatus, rows,
                // ===== #683 =====
                sourceMergesTwoExternalSystems = "ham nguon KHONG co SQL; no ghep HAI nguon ngoai: (1) ws.Rpt_DMSSer_Rpt_DMSClaim_WH(...) -> he DMS.Sales (bang chinh), (2) postWebApi_DMSClaimByClaimType(...) -> REST iCIC/HCC (bang DMSClaimByClaimType, khieu nai theo loai). Port hien tai cua MiniHTC tu tinh tu ServiceWarrantyClaims â€” KHONG phai du lieu cua hai he do => day la XAP XI",
                firstTableNamedWithWhSuffixButNoClientReadsIt = "BANG DAU CUA BAN KHO DAT TEN CO _WH NHUNG KHONG CLIENT NAO DOC TEN DO: dsGetData.Tables[0].TableName = strFunctionName => ban kho dat Rpt_DMSSer_Rpt_DMSClaim_WH. Grep toan cay: 0 cho doc Tables[Rpt_DMSSer_Rpt_DMSClaim_WH]; client duy nhat (Service.ReportService.cs:1317) doc Tables[Rpt_DMSSer_Rpt_DMSClaim] khong _WH => ai dung lai doan doc do cho ban kho se nhan null roi NullReferenceException. Doi chieu #680: o do NGUOC LAI â€” ban kho dung HANG CHUOI khong _WH, ban Main dung bien => hai file hai quy uoc nguoc nhau",
                operatorStrippedByFixedSubstring3 = "BOC TOAN TU BANG CAT CUNG 3 KY TU (guard theo VI TRI KY TU, ho #411 nhung tren chuoi): dealerCode = strDealerCodeConditionList.Substring(3, Length - 3). Truy toi GIA TRI THAT (#410): client ghep \"in \" + Util.StretchListStringNew(lstDealerCode) (Service.ReportService.cs:1308), va StretchListStringNew (Common/Util.cs:160) noi bang DAU PHAY => chuoi la in VN030,VN031 => Substring(3) cho VN030,VN031. DUNG cho dung mot cach ghep nay; doi toan tu sang = (1 ky tu) hay like (5) thi ma dai ly LECH KY TU, khong loi khong canh bao",
                hccDealerCodeFieldReceivesCommaList = "truong dealercode (ten SO IT) cua HCC nhan DANH SACH phan tach bang dau phay â€” chi chay neu phia HCC tu tach; khong kiem chung duoc tu nguon => ghi la RUI RO CAN DO, khong ket luan",
                twoJoinHelpersUseDifferentSeparators = "HAI HAM GHEP DANH SACH DUNG HAI DAU PHAN TACH: dem â€” StretchListString (noi bang |, dung dau ma BuildClauseConditionList(â€¦, |) tach) = 43 site; StretchListStringNew (noi bang ,) = 3 site. Cung loai tham so â€¦ConditionList nhung HAI BO PHAN TACH",
                emptyHccTableHasNoColumns = "BANG HCC RONG THI KHONG CO COT NAO: DataTable dtDB_DmsClaim_HCC = new DataTable(DMSClaimByClaimType) chi duoc nap schema khi lst_DmsClaim_Return.Count > 0 => HCC tra 0 dong thi client nhan bang KHONG COT, khac han co-cot-0-dong => luoi co the vo thay vi hien rong",
                bothHccThrowsAreSwallowedAgain = "CA HAI throw CUA NHANH HCC LAI BI NUOT boi catch (Exception ex) bao ngoai (chi ghi loi roi chay tiep xuong // Return Good:) â€” cung cau truc voi #680, nay la SITE THU HAI. Dem trong TERP.BizCarSv: CProcessException.Process(...) KHONG kem return = 272 site; kem return = 1044 => dang ghi-loi-roi-di-tiep la THIEU SO LON (`21%). KHONG ket luan ca 272 deu sai â€” mot so nam trong vong lap la chu dich, can phan loai theo vai tro",
                negativeSharedErrorCodeIsIntentional = "AM TINH: ma loi â€¦_FromDMSSale KHONG co bien the _WH la CHU DICH â€” TERP.Constants/Error.CarSv.cs:1794-1797 chi khai Rpt_DMSSer_Rpt_DMSClaim, â€¦_WH, â€¦_FromDMSSale, â€¦_FromiCIC => hai ban sinh doi BUOC PHAI dung chung ma _FromDMSSale, khong phai so suat",
                timeoutIs34Hours = "Timeout = 123456000 (`34 gio) tren WS client â€” nam trong loat site da dem truoc day",
                commentedTestUrlWithHardcodedIp = "ban Main con mot dong URL test BI COMMENT kem IP:cong cung (14.238.1.12:11208, tro â€¦Sales.WH.WS du nam trong ham Main); port dong ACTIVE, chi ghi lai nhu mui cau hinh",
            });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o báº£o hĂ nh theo phá»¥ tĂ¹ng chĂ­nh (report tĂ¡i-dĂ¹ng ServiceWarrantyClaim â€” port 1:1 FrmReportWarranty_MainPart, TCMotor/Warranty) =====
        // Top phá»¥ tĂ¹ng xuáº¥t hiá»‡n trong Ä‘á» nghá»‹ báº£o hĂ nh: sá»‘ ÄN + tá»•ng tiá»n + sá»‘ Ä‘Ă£ cháº¥p thuáº­n theo mĂ£ PT.
        // ===== đŸ”´đŸ”´ #658 PARITY `Rpt_DMSSer_Warranty_MainPart_WH_New20230417` â€” VĂ€ Má»˜T Láº¦N Tá»° Sá»¬A Vá»€ CĂCH DIFF =====
        // 3B: vá» bá»c `WH.cs:13513` md5 `c1f187e3` **KHá»P** mĂ¡y 150; **thĂ¢n tháº­t** `Rpt_DMSSer_Warranty_MainPartX_New20230417`
        //   (`ZTemp.cs:719-909`) md5 `a84aa5d4` **KHá»P** mĂ¡y 150 `:719`.
        //
        // đŸ”´ **Tá»° Sá»¬A â€” CHUáº¨N HOĂ QUĂ TAY SUĂT CHO Káº¾T LUáº¬N SAI**: láº§n DIFF Ä‘áº§u tĂ´i thay **toĂ n bá»™** háº­u tá»‘
        //   `_New20230417` báº±ng chuá»—i rá»—ng á»Ÿ cáº£ hai báº£n rá»“i tháº¥y chĂºng **giá»‘ng há»‡t**, vĂ  suĂ½t ghi *"Ä‘á»£t 2023-04-17 cĂ³
        //   hĂ m Ä‘Æ°á»£c nhĂ¢n báº£n mĂ  khĂ´ng Ä‘á»•i gĂ¬"*. Sai: phĂ©p chuáº©n hoĂ¡ Ä‘Ă³ **xoĂ¡ luĂ´n háº­u tá»‘ trong Lá»œI Gá»ŒI HĂ€M CON**.
        //   Chuáº©n hoĂ¡ láº¡i cho Ä‘Ăºng thĂ¬ hai vá» bá»c khĂ¡c nhau **Ä‘Ăºng má»™t dĂ²ng** â€” chĂºng gá»i **hai thĂ¢n khĂ¡c nhau**:
        //     cÅ© : `Rpt_DMSSer_Warranty_MainPartX(` Â· má»›i: `Rpt_DMSSer_Warranty_MainPartX**_New20230417**(`
        //   â‡’ ÄĂ¢y chĂ­nh lĂ  cĂ¡i báº«y tĂ´i Ä‘Ă£ tá»± ghi á»Ÿ #645 ("pháº£i kiá»ƒm láº¡i cĂ¡c literal Ä‘Ă£ bá»‹ chuáº©n hoĂ¡") â€” vĂ  láº§n nĂ y tĂ´i
        //     máº¯c Ä‘Ăºng vĂ o nĂ³. **Káº¿t luáº­n Ä‘Ăºng: Ä‘á»£t 2023-04-17 KHĂ”NG cĂ³ hĂ m clone rá»—ng; hĂ m nĂ y cĂ³ thay Ä‘á»•i tháº­t.**
        //
        // đŸ”´đŸ”´ **THAY Äá»”I THáº¬T Náº°M á» THĂ‚N `â€¦X` â€” ÄĂNG KHUĂ”N Äá»¢T 2023-04-17, NHÆ¯NG Náº¶NG HÆ N #623/#640**:
        //   DIFF `Rpt_DMSSer_Warranty_MainPartX` â†’ `â€¦X_New20230417` cho **Ä‘Ăºng ba** thay Ä‘á»•i:
        //     `,sc.FrameNo`                  â†’ `,**ro**.FrameNo`
        //     `,sc.WarrantyRegistrationDate` â†’ `,**ro**.WarrantyRegistrationDate`
        //     **thĂªm** `left join Ser_RO ro --//[mylock] on srr.ROID = ro.ROID`
        //   â‡’ CĂ¹ng luáº­t "láº¥y thĂ´ng tin xe tá»« **lá»‡nh** thay vĂ¬ **há»“ sÆ¡ xe**" nhÆ° #618/#623/#640.
        //   â ï¸ **NHÆ¯NG á» ÄĂ‚Y Náº¶NG HÆ N**: á»Ÿ #623/#640 báº£ng `ro` vá»‘n **Ä‘Ă£ Ä‘Æ°á»£c ná»‘i sáºµn** nĂªn háº§u nhÆ° luĂ´n cĂ³; á»Ÿ Ä‘Ă¢y `ro`
        //     lĂ  **`left join` Má»I THĂM** â‡’ BCBH **chÆ°a gáº¯n lá»‡nh sá»­a chá»¯a** thĂ¬ `ro` **NULL** â‡’ **cáº£ hai cá»™t thĂ nh**
        //     **NULL** dĂ¹ `sc` (há»“ sÆ¡ xe) váº«n cĂ³ dá»¯ liá»‡u. VĂ  váº«n **khĂ´ng** cĂ³ `isnull(ro.X, sc.X)` â‡’ **máº¥t dá»¯ liá»‡u**
        //     **rĂµ rá»‡t hÆ¡n** hai ca trÆ°á»›c. Port dĂ¹ng **dá»± phĂ²ng** vĂ  nĂªu cá».
        // âª ThĂ¢n nĂ y cÅ©ng dĂ¹ng **cÆ¡ cháº¿ ternary** Ä‘Ă£ tĂ¬m ra á»Ÿ #655:
        //   `"@strDBName_CommonCenter.", dbAction == _dbDealer ? "[" + _strConfig_DBName_Main + "].[dbo]." : ""`
        //   â‡’ náº±m trong **7 site** Ä‘Ă£ Ä‘áº¿m; khĂ¡c biá»‡t cĂ²n láº¡i giá»¯a hai thĂ¢n **chá»‰ lĂ  khoáº£ng tráº¯ng** quanh dáº¥u `+`.
        // đŸ“Œ LÆ°á»£t PARITY â€” vĂ¡ endpoint `/api/report/warranty-by-part` Ä‘Ă£ cĂ³, **khĂ´ng** tÄƒng bá»™ Ä‘áº¿m mĂ n.
        app.MapGet("/api/report/warranty-by-part", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, int? top) =>
        {
            var n = top is > 0 and <= 200 ? top.Value : 30;
            var q = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId && x.PartCode != null && x.PartCode != "");
            if (fromDate.HasValue) q = q.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.CreatedAt < toDate.Value.Date.AddDays(1));
            var claims = await q.Select(x => new { x.PartCode, x.Amount, x.WarrantyStatus }).ToListAsync();
            var rows = claims.GroupBy(c => c.PartCode!).Select(g => new
            {
                partCode = g.Key, claims = g.Count(), totalAmount = g.Sum(x => x.Amount),
                accepted = g.Count(x => x.WarrantyStatus == "ACCE"), acceptedAmount = g.Where(x => x.WarrantyStatus == "ACCE").Sum(x => x.Amount)
            }).OrderByDescending(r => r.claims).ThenByDescending(r => r.totalAmount).Take(n).ToList();
            return Results.Ok(new { count = rows.Count, totalClaims = claims.Count, grandAmount = rows.Sum(r => r.totalAmount), rows });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o yĂªu cáº§u báº£o hĂ nh TCG (report tĂ¡i-dĂ¹ng WarrantyClaimTC â€” port 1:1 FrmClaimReport, 2010.HTC/Report) =====
        // Thá»‘ng kĂª YCBH theo tráº¡ng thĂ¡i + theo Ä‘áº¡i lĂ½ + tá»‰ lá»‡ cháº¥p thuáº­n, lá»c khoáº£ng ngĂ y.
        app.MapGet("/api/report/tcg-warranty-claim", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, string? dealer) =>
        {
            var q = db.WarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) q = q.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.CreatedAt < toDate.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            var claims = await q.Select(x => new { x.DealerCode, x.Status }).ToListAsync();
            var byStatus = claims.GroupBy(c => c.Status).Select(g => new { status = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
            var byDealer = claims.GroupBy(c => c.DealerCode).Select(g => new
            {
                dealerCode = g.Key, total = g.Count(),
                approved = g.Count(x => x.Status == "Approved" || x.Status == "Paid"), rejected = g.Count(x => x.Status == "Rejected")
            }).OrderByDescending(x => x.total).ToList();
            var decided = claims.Count(c => c.Status == "Approved" || c.Status == "Paid" || c.Status == "Rejected");
            var accepted = claims.Count(c => c.Status == "Approved" || c.Status == "Paid");
            return Results.Ok(new { total = claims.Count, accepted, acceptRate = decided > 0 ? Math.Round((decimal)accepted / decided * 100, 1) : 0m, byStatus, byDealer });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o há»£p Ä‘á»“ng Ä‘áº¡i lĂ½ (report tĂ¡i-dĂ¹ng DealerContract + DealerContractDetail â€” port 1:1 FrmContractReportForDealer, 2010.HTC/Report) =====
        // Gá»™p HÄ Ä‘áº¡i lĂ½ theo Ä‘áº¡i lĂ½ = sá»‘ HÄ + sá»‘ xe + tá»•ng giĂ¡ trá»‹ (Ä‘Æ¡n giĂ¡), lá»c tráº¡ng thĂ¡i.
        app.MapGet("/api/report/dealer-contracts", async (AppDbContext db, ITenantContext t, string? dealer, string? status) =>
        {
            var q = db.DealerContracts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            var contracts = await q.Select(x => new { x.Id, x.DealerCode, x.Status }).ToListAsync();
            var cids = contracts.Select(c => c.Id).ToHashSet();
            var details = await db.DealerContractDetails.Where(x => x.OrgId == t.OrgId).Select(x => new { x.DealerContractId, x.UnitPrice }).ToListAsync();
            var detByC = details.Where(x => cids.Contains(x.DealerContractId)).GroupBy(x => x.DealerContractId)
                .ToDictionary(g => g.Key, g => new { cars = g.Count(), value = g.Sum(x => x.UnitPrice) });
            var rows = contracts.GroupBy(c => c.DealerCode ?? "(khĂ´ng rĂµ)").Select(g =>
            {
                int cars = 0; decimal val = 0;
                foreach (var c in g) if (detByC.TryGetValue(c.Id, out var v)) { cars += v.cars; val += v.value; }
                return new { dealerCode = g.Key, contracts = g.Count(), cars, totalValue = val };
            }).OrderByDescending(r => r.totalValue).ToList();
            return Results.Ok(new { count = rows.Count, totalContracts = rows.Sum(r => r.contracts), totalCars = rows.Sum(r => r.cars), grandValue = rows.Sum(r => r.totalValue), rows });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o bĂ¡n hĂ ng Ä‘áº¡i lĂ½ (retail) (report tĂ¡i-dĂ¹ng DealerDeal + DealerDealDetail â€” port 1:1 FrmBanHangDL, 2010.HTC/Report) =====
        // BĂ¡n láº» Ä‘áº¡i lĂ½â†’khĂ¡ch: gá»™p theo Ä‘áº¡i lĂ½ = sá»‘ HÄ + sá»‘ xe + tá»•ng giĂ¡ trá»‹ (giĂ¡ sau VAT), lá»c khoáº£ng ngĂ y láº­p HÄ.
        app.MapGet("/api/report/dealer-retail-sales", async (AppDbContext db, ITenantContext t, string? dealer, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.DealerDeals.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            if (fromDate.HasValue) q = q.Where(x => x.DealDate >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.DealDate < toDate.Value.Date.AddDays(1));
            var deals = await q.Select(x => new { x.Id, x.DealerCode }).ToListAsync();
            var dealIds = deals.Select(d => d.Id).ToHashSet();
            var details = await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId).Select(x => new { x.DealId, x.PriceAFVAT }).ToListAsync();
            var detByDeal = details.Where(x => dealIds.Contains(x.DealId)).GroupBy(x => x.DealId)
                .ToDictionary(g => g.Key, g => new { cars = g.Count(), value = g.Sum(x => x.PriceAFVAT) });
            var rows = deals.GroupBy(d => d.DealerCode ?? "(khĂ´ng rĂµ)").Select(g =>
            {
                int cars = 0; decimal val = 0;
                foreach (var d in g) if (detByDeal.TryGetValue(d.Id, out var v)) { cars += v.cars; val += v.value; }
                return new { dealerCode = g.Key, deals = g.Count(), cars, totalValue = val };
            }).OrderByDescending(r => r.totalValue).ToList();
            return Results.Ok(new { count = rows.Count, totalDeals = rows.Sum(r => r.deals), totalCars = rows.Sum(r => r.cars), grandValue = rows.Sum(r => r.totalValue), rows });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o nhu cáº§u Ä‘áº·t hĂ ng theo lá»‹ch sá»­ SalesOrder â€” KHĂ”NG pháº£i port FrmBCGoiYDatHang (sá»­a nhĂ£n sai
        // #5909: comment cÅ© ghi "port 1:1 FrmBCGoiYDatHang" nhÆ°ng cĂ´ng thá»©c á»Ÿ Ä‘Ă¢y (TB SL Ä‘áº·t N thĂ¡ng Ă— há»‡ sá»‘, gom
        // SalesOrder) KHĂ”NG khá»›p cĂ´ng thá»©c nguá»“n â€” xem route `/api/report/goi-y-dat-hang` phĂ­a dÆ°á»›i má»›i lĂ  báº£n port
        // tháº­t. Giá»¯ route nĂ y vĂ¬ `ordersuggestion.html` Ä‘ang dĂ¹ng, chá»‰ sá»­a láº¡i nhĂ£n cho Ä‘Ăºng sá»± tháº­t.) =====
        app.MapGet("/api/report/order-suggestion", async (AppDbContext db, ITenantContext t, int? months, decimal? factor, string? dealer) =>
        {
            var n = months is > 0 and <= 24 ? months.Value : 6;
            var f = factor is > 0 and <= 6 ? factor.Value : 1m;
            var cutoff = DateTime.Today.AddMonths(-n);
            var soIds = db.SalesOrders.Where(o => o.OrgId == t.OrgId && o.CreatedAt >= cutoff && (o.Status == "A1" || o.Status == "A2" || o.Status == "P"));
            if (!string.IsNullOrWhiteSpace(dealer)) soIds = soIds.Where(o => o.DealerCode == dealer);
            var lines = await (from l in db.SalesOrderLines.Where(x => x.OrgId == t.OrgId)
                               join o in soIds on l.SalesOrderId equals o.Id
                               select new { o.DealerCode, l.ModelCode, l.SpecCode, l.RequestedQuantity }).ToListAsync();
            var rows = lines.GroupBy(x => new { x.DealerCode, x.ModelCode, spec = x.SpecCode ?? "" })
                .Select(g => {
                    var total = g.Sum(x => x.RequestedQuantity);
                    var avg = Math.Round((decimal)total / n, 1);
                    return new { g.Key.DealerCode, g.Key.ModelCode, spec = g.Key.spec, totalQty = total, avgMonthly = avg, suggestOrder = (int)Math.Ceiling(avg * f) };
                }).OrderBy(r => r.DealerCode).ThenByDescending(r => r.totalQty).ToList();
            return Results.Ok(new { months = n, factor = f, count = rows.Count, totalSuggest = rows.Sum(r => r.suggestOrder), rows });
        }).RequireAuthorization();


        // ===== #5909 Â§12 â€” FrmBCGoiYDatHang (bĂ¡o cĂ¡o Gá»¢I Ă Äáº¶T HĂ€NG tháº­t, 2010.HTC/Sales). Trace nguá»“n:
        // FrmBCGoiYDatHang.cs -> SalesService.Rpt_GoiYDatHang -> WSHTC.asmx.cs:24285 -> BizHTC zTemp.Report.cs:9341
        // Rpt_GoiYDatHang -> Rpt_GoiYDatHangX (:8692) -> RptSQLQuery.cs GetDataDraft/GetDataTonHDBL/GetDataTKBO.
        // 9 cá»™t nguá»“n `TblRpt_GoiYDatHang`, phĂ¢n loáº¡i theo Â§0 DEBAI_STUB:
        //   (A) Cáº¦N PORT â€” cĂ´ng thá»©c rĂµ, port ÄĂNG cĂ´ng thá»©c:
        //     QtyTotal_HTC = tá»•ng Qty cá»§a GoiYDatHangHtcs 3 thĂ¡ng hiá»‡n táº¡i/+1/+2 (zTemp.Report.cs:8886-8977)
        //     Qty_AvgSale  = round(SL bĂ¡n láº» 12 thĂ¡ng gáº§n nháº¥t / 12). Nguá»“n Ä‘á»c báº£ng pivot `Rpt_MasterDataByDealer`
        //       (RptType='BANLE') â€” Mini chÆ°a cĂ³ báº£ng Ä‘Ă³, tĂ­nh trá»±c tiáº¿p tá»« DealerDealDetail+CarVinMasters.
        //     Qty_TKBO = Äáº I LĂ Tá»° NHáº¬P (khĂ´ng pháº£i cĂ´ng thá»©c), báº£ng mirror GoiYDatHangDealers; cĂ³ POST riĂªng Ä‘á»ƒ
        //       lÆ°u, tÆ°Æ¡ng Ä‘Æ°Æ¡ng `Rpt_GoiYDatHang_Dealer_Save` (zTemp.Report.cs:10381).
        //     Qty_TKBOCuoiKy = Qty_TKBO * Qty_AvgSale (zTemp.Report.cs:9144)
        //     Qty_GoiYDatHang = Qty_TKBOCuoiKy + QtyTotal_HTC - Qty_TKBODauKy (zTemp.Report.cs:9145)
        //     Rtl_QtyTotal = tá»•ng Rtl_QtyM{hiá»‡n táº¡i/+1/+2} cá»§a BusinessPlanDtl Ä‘Ă£ duyá»‡t A2/ACTUAL, Ä‘Ăºng nÄƒm tá»«ng
        //       thĂ¡ng (xá»­ lĂ½ qua nÄƒm má»›i) (zTemp.Report.cs:9229).
        //   (D) ÄÆ N GIáº¢N HOĂ CĂ“ CHá»¦ ÄĂCH â€” nguá»“n náº·ng >500 dĂ²ng SQL/cá»™t (nhiá»u báº£ng Car/Deal/Contract/Payment +
        //       tráº¡ng thĂ¡i back-order + tuá»•i tá»“n theo ká»³), KHĂ”NG port nguyĂªn vÄƒn SQL trong 1 cá»¥m:
        //     Qty_TKBODauKy ~ sá»‘ VIN táº¡i Ä‘áº¡i lĂ½ (CarVinMasters.DealerCode) ÄĂƒ xuáº¥t kho (VinMyStatuses.DeliveryOutDate
        //       khĂ¡c null) mĂ  CHÆ¯A bĂ¡n láº» xong (khĂ´ng cĂ³ DealerDealDetail.DeliveryDate khĂ¡c null á»©ng vá»›i VIN Ä‘Ă³).
        //       Nguá»“n tháº­t cĂ²n cá»™ng back-order CHÆ¯A map VIN + trá»« sá»‘ há»§y há»£p Ä‘á»“ng theo tuá»•i tá»“n â€” KHĂ”NG port á»Ÿ Ä‘Ă¢y.
        //     Qty_HDBL ~ sá»‘ há»£p Ä‘á»“ng bĂ¡n láº» (DealerDealDetail FlagCurrent='1') CHÆ¯A giao xe (DeliveryDate null).
        //       Nguá»“n tháº­t trá»« thĂªm sá»‘ há»§y theo tá»«ng tuá»•i tá»“n (TonDauKy/PhatSinh/GiaoXe/Há»§y) â€” KHĂ”NG port á»Ÿ Ä‘Ă¢y.
        //   (B) Cá» Ă Bá»: QtyTotal_Dealer â€” ÄĂƒ XĂC NHáº¬N lĂ  cá»™t CHáº¾T á»Ÿ nguá»“n LIVE (gĂ¡n FieldName cho 2 cá»™t lÆ°á»›i
        //       nhÆ°ng bá»‹ comment khá»i `listColTotal`/`listColDB` á»Ÿ FrmBCGoiYDatHang.cs:335-338/389-399; khĂ´ng cĂ³
        //       SQL nĂ o sinh cá»™t nĂ y trong `Rpt_GoiYDatHangX` hiá»‡n hĂ nh, chá»‰ cĂ²n á»Ÿ Backup/Delete). KhĂ´ng port (#540).
        //   â ï¸ NhĂ³m theo (DealerCode, ModelCode, SpecCode) â€” KHĂ”NG tĂ¡ch theo mĂ u (`ColorExtCode`) nhÆ° nguá»“n, vĂ¬
        //      CarVinMasters chá»‰ cĂ³ `ColorCode` (khĂ´ng cĂ³ cá»™t mĂ u thá»© hai khá»›p `ColorExtCode`) â€” Ä‘Æ¡n giáº£n hoĂ¡ thĂªm.
        app.MapGet("/api/report/goi-y-dat-hang", async (AppDbContext db, ITenantContext t, string? dealerCode, string? modelCode, string? month) =>
        {
            DateTime m0Start;
            if (!string.IsNullOrWhiteSpace(month) && DateTime.TryParseExact(month + "01", "yyyyMMdd",
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed))
                m0Start = parsed;
            else
                m0Start = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            var months3 = new[] { m0Start, m0Start.AddMonths(1), m0Start.AddMonths(2) };
            var monthKeys3 = months3.Select(d => d.ToString("yyyyMM")).ToArray();
            var avgFrom = m0Start.AddMonths(-12);

            var dealerF = (dealerCode ?? "").Trim();
            var modelF = (modelCode ?? "").Trim();

            // QtyTotal_HTC â€” dá»± bĂ¡o HTC 3 thĂ¡ng
            var htcQ = db.GoiYDatHangHtcs.Where(x => x.OrgId == t.OrgId && monthKeys3.Contains(x.RptMonth));
            if (dealerF.Length > 0) htcQ = htcQ.Where(x => x.DealerCode == dealerF);
            if (modelF.Length > 0) htcQ = htcQ.Where(x => x.ModelCode == modelF);
            var htcRows = await htcQ.Select(x => new { x.DealerCode, x.ModelCode, x.SpecCode, x.Qty }).ToListAsync();

            // Qty_TKBO â€” Ä‘áº¡i lĂ½ tá»± nháº­p
            var tkboQ = db.GoiYDatHangDealers.Where(x => x.OrgId == t.OrgId && x.RptMonth == "TKBO");
            if (dealerF.Length > 0) tkboQ = tkboQ.Where(x => x.DealerCode == dealerF);
            if (modelF.Length > 0) tkboQ = tkboQ.Where(x => x.ModelCode == modelF);
            var tkboRows = await tkboQ.Select(x => new { x.DealerCode, x.ModelCode, x.SpecCode, x.Qty }).ToListAsync();

            // Qty_AvgSale â€” SL bĂ¡n láº» 12 thĂ¡ng gáº§n nháº¥t, láº¥y qua DealerDealDetail (FlagCurrent=1) join Deal + CarVinMaster
            var dealQ = db.DealerDeals.Where(x => x.OrgId == t.OrgId && x.DealDate >= avgFrom && x.DealDate < m0Start);
            if (dealerF.Length > 0) dealQ = dealQ.Where(x => x.DealerCode == dealerF);
            var retailLines = await (from dd in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.FlagCurrent == "1")
                                      join d in dealQ on dd.DealId equals d.Id
                                      join cv in db.CarVinMasters.Where(x => x.OrgId == t.OrgId) on dd.VIN equals cv.VIN
                                      select new { d.DealerCode, cv.ModelCode, cv.SpecCode }).ToListAsync();
            if (modelF.Length > 0) retailLines = retailLines.Where(x => x.ModelCode == modelF).ToList();

            // Qty_HDBL (ÄÆ N GIáº¢N HOĂ) â€” há»£p Ä‘á»“ng bĂ¡n láº» hiá»‡n hĂ nh chÆ°a giao xe
            var hdblLines = await (from dd in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.FlagCurrent == "1" && x.DeliveryDate == null)
                                    join d in db.DealerDeals.Where(x => x.OrgId == t.OrgId) on dd.DealId equals d.Id
                                    join cv in db.CarVinMasters.Where(x => x.OrgId == t.OrgId) on dd.VIN equals cv.VIN
                                    select new { d.DealerCode, cv.ModelCode, cv.SpecCode }).ToListAsync();
            if (dealerF.Length > 0) hdblLines = hdblLines.Where(x => x.DealerCode == dealerF).ToList();
            if (modelF.Length > 0) hdblLines = hdblLines.Where(x => x.ModelCode == modelF).ToList();

            // Qty_TKBODauKy (ÄÆ N GIáº¢N HOĂ) â€” VIN Ä‘Ă£ xuáº¥t kho vá» Ä‘áº¡i lĂ½, chÆ°a bĂ¡n láº» xong
            var deliveredVins = (await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.FlagCurrent == "1" && x.DeliveryDate != null && x.VIN != null)
                .Select(x => x.VIN!).Distinct().ToListAsync()).ToHashSet();
            var outboundVins = (await db.VinMyStatuses.Where(x => x.OrgId == t.OrgId && x.DeliveryOutDate != null)
                .Select(x => x.VIN).ToListAsync()).ToHashSet();
            var carQ = db.CarVinMasters.Where(x => x.OrgId == t.OrgId && x.DealerCode != null);
            if (dealerF.Length > 0) carQ = carQ.Where(x => x.DealerCode == dealerF);
            if (modelF.Length > 0) carQ = carQ.Where(x => x.ModelCode == modelF);
            var dauKyLines = (await carQ.Select(x => new { x.VIN, x.DealerCode, x.ModelCode, x.SpecCode }).ToListAsync())
                .Where(x => outboundVins.Contains(x.VIN) && !deliveredVins.Contains(x.VIN)).ToList();

            // Rtl_QtyTotal â€” Káº¿ hoáº¡ch KD Ä‘Ă£ duyá»‡t A2/ACTUAL, 3 thĂ¡ng hiá»‡n táº¡i/+1/+2 (xá»­ lĂ½ qua nÄƒm má»›i)
            var planHeaders = await db.BusinessPlanHeaders.Where(x => x.OrgId == t.OrgId && x.Status == "A2" && x.Version == "ACTUAL"
                && (dealerF.Length == 0 || x.DealerCode == dealerF)).AsNoTracking().ToListAsync();
            var planCodeToDealer = planHeaders.ToDictionary(h => h.BusinessPlanCode, h => h.DealerCode);
            var planYears = months3.Select(d => d.Year).Distinct().ToArray();
            var planDtlsQ = db.BusinessPlanDtls.Where(x => x.OrgId == t.OrgId && planYears.Contains(x.YearPlan) && planCodeToDealer.Keys.Contains(x.BusinessPlanCode));
            if (modelF.Length > 0) planDtlsQ = planDtlsQ.Where(x => x.ModelCode == modelF);
            var planDtls = await planDtlsQ.AsNoTracking().ToListAsync();
            static decimal RtlQtyMonth(BusinessPlanDtl d, int mo) => mo switch
            {
                1 => d.Rtl_QtyM1, 2 => d.Rtl_QtyM2, 3 => d.Rtl_QtyM3, 4 => d.Rtl_QtyM4, 5 => d.Rtl_QtyM5, 6 => d.Rtl_QtyM6,
                7 => d.Rtl_QtyM7, 8 => d.Rtl_QtyM8, 9 => d.Rtl_QtyM9, 10 => d.Rtl_QtyM10, 11 => d.Rtl_QtyM11, 12 => d.Rtl_QtyM12,
                _ => 0m
            };
            var rtlLines = new List<(string DealerCode, string ModelCode, decimal Qty)>();
            foreach (var mDate in months3)
                foreach (var d in planDtls.Where(x => x.YearPlan == mDate.Year))
                    if (planCodeToDealer.TryGetValue(d.BusinessPlanCode, out var dc))
                        rtlLines.Add((dc, d.ModelCode, RtlQtyMonth(d, mDate.Month)));

            // gá»™p táº¥t cáº£ theo khoĂ¡ (DealerCode, ModelCode, SpecCode) â€” SpecCode rá»—ng gá»™p vĂ o "" khi nguá»“n khĂ´ng tĂ¡ch spec (Rtl_QtyTotal)
            var keys = new HashSet<(string DealerCode, string ModelCode, string SpecCode)>();
            foreach (var x in htcRows) keys.Add((x.DealerCode, x.ModelCode, x.SpecCode ?? ""));
            foreach (var x in tkboRows) keys.Add((x.DealerCode, x.ModelCode, x.SpecCode ?? ""));
            foreach (var x in retailLines) keys.Add((x.DealerCode, x.ModelCode, x.SpecCode ?? ""));
            foreach (var x in hdblLines) keys.Add((x.DealerCode, x.ModelCode, x.SpecCode ?? ""));
            foreach (var x in dauKyLines) keys.Add((x.DealerCode!, x.ModelCode ?? "", x.SpecCode ?? ""));

            var rows = keys.Select(k =>
            {
                var qtyTotalHtc = htcRows.Where(x => x.DealerCode == k.DealerCode && x.ModelCode == k.ModelCode && (x.SpecCode ?? "") == k.SpecCode).Sum(x => x.Qty);
                var qtyTkbo = tkboRows.Where(x => x.DealerCode == k.DealerCode && x.ModelCode == k.ModelCode && (x.SpecCode ?? "") == k.SpecCode).Sum(x => x.Qty);
                var retailCount = retailLines.Count(x => x.DealerCode == k.DealerCode && x.ModelCode == k.ModelCode && (x.SpecCode ?? "") == k.SpecCode);
                var qtyAvgSale = Math.Round(retailCount / 12m, 0);
                var qtyHdbl = hdblLines.Count(x => x.DealerCode == k.DealerCode && x.ModelCode == k.ModelCode && (x.SpecCode ?? "") == k.SpecCode);
                var qtyTkboDauKy = dauKyLines.Count(x => x.DealerCode == k.DealerCode && x.ModelCode == k.ModelCode && (x.SpecCode ?? "") == k.SpecCode);
                var qtyTkboCuoiKy = Math.Round(qtyTkbo * qtyAvgSale, 0);
                var qtyGoiYDatHang = Math.Round(qtyTkboCuoiKy + qtyTotalHtc - qtyTkboDauKy, 0);
                var rtlQtyTotal = rtlLines.Where(x => x.DealerCode == k.DealerCode && x.ModelCode == k.ModelCode).Sum(x => x.Qty);
                return new
                {
                    dealerCode = k.DealerCode, modelCode = k.ModelCode, specCode = k.SpecCode,
                    qtyTotal_HTC = qtyTotalHtc, qty_AvgSale = qtyAvgSale, qty_TKBO = qtyTkbo,
                    qty_TKBODauKy = (decimal)qtyTkboDauKy, qty_TKBOCuoiKy = qtyTkboCuoiKy, qty_GoiYDatHang = qtyGoiYDatHang,
                    qty_HDBL = (decimal)qtyHdbl, rtl_QtyTotal = rtlQtyTotal
                };
            }).OrderBy(r => r.dealerCode).ThenBy(r => r.modelCode).ToList();

            return Results.Ok(new { months = monthKeys3, count = rows.Count, rows });
        }).RequireAuthorization();


        // #5909 â€” HTC nháº­p dá»± bĂ¡o bĂ¡n cho Ä‘áº¡i lĂ½ theo thĂ¡ng (input cá»§a QtyTotal_HTC), tÆ°Æ¡ng Ä‘Æ°Æ¡ng
        // `Rpt_GoiYDatHang_HTC_Save` nguá»“n (khĂ´ng trace Ä‘Æ°á»£c sá»‘ dĂ²ng cá»¥ thá»ƒ do hĂ m save khĂ´ng cĂ³ tĂªn chuáº©n hoĂ¡
        // trong zTemp.Report.cs â€” ghi rĂµ khĂ´ng suy diá»…n).
        app.MapPost("/api/report/goi-y-dat-hang/htc-forecast", async (AppDbContext db, ITenantContext t, GoiYDatHangHtcDto dto) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.ModelCode) || string.IsNullOrWhiteSpace(dto.RptMonth))
                return Results.BadRequest(new { error = "Can dealerCode, modelCode, rptMonth (yyyyMM)." });
            var row = await db.GoiYDatHangHtcs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dto.DealerCode
                && x.ModelCode == dto.ModelCode && (x.SpecCode ?? "") == (dto.SpecCode ?? "") && x.RptMonth == dto.RptMonth);
            if (row is null)
            {
                row = new GoiYDatHangHtc { OrgId = t.OrgId, DealerCode = dto.DealerCode, ModelCode = dto.ModelCode, SpecCode = dto.SpecCode, RptMonth = dto.RptMonth };
                db.GoiYDatHangHtcs.Add(row);
            }
            row.Qty = dto.Qty;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DealerCode, row.ModelCode, row.SpecCode, row.RptMonth, row.Qty });
        }).RequireAuthorization();


        // #5909 â€” Ä‘áº¡i lĂ½ tá»± nháº­p sá»‘ thĂ¡ng TK&BO cuá»‘i ká»³, tÆ°Æ¡ng Ä‘Æ°Æ¡ng `Rpt_GoiYDatHang_Dealer_Save`
        // (BizHTC.zTemp.Report.cs:10381).
        app.MapPost("/api/report/goi-y-dat-hang/dealer-tkbo", async (AppDbContext db, ITenantContext t, GoiYDatHangDealerDto dto) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.ModelCode))
                return Results.BadRequest(new { error = "Can dealerCode, modelCode." });
            var row = await db.GoiYDatHangDealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dto.DealerCode
                && x.ModelCode == dto.ModelCode && (x.SpecCode ?? "") == (dto.SpecCode ?? "") && x.RptMonth == "TKBO");
            if (row is null)
            {
                row = new GoiYDatHangDealer { OrgId = t.OrgId, DealerCode = dto.DealerCode, ModelCode = dto.ModelCode, SpecCode = dto.SpecCode, RptMonth = "TKBO" };
                db.GoiYDatHangDealers.Add(row);
            }
            row.Qty = dto.Qty;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DealerCode, row.ModelCode, row.SpecCode, row.RptMonth, row.Qty });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o doanh thu dá»‹ch vá»¥ (report tĂ¡i-dĂ¹ng ServiceInvoice â€” port 1:1 FrmAccTotalRevenue + FrmSer_InvReportRevenueRpt, TCMotor) =====
        // Gá»™p hĂ³a Ä‘Æ¡n theo thĂ¡ng: tiá»n hĂ ng (subtotal) + VAT âˆ’ chiáº¿t kháº¥u = tá»•ng; tĂ¡ch Ä‘Ă£ thu (Paid) vs chÆ°a thu.
        app.MapGet("/api/report/service-revenue", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.ServiceInvoices.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) q = q.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.CreatedAt < toDate.Value.Date.AddDays(1));
            var invs = await q.Select(x => new { x.SubTotal, x.VatAmount, x.DiscountAmount, x.TotalAmount, x.Status, x.CreatedAt }).ToListAsync();
            var byMonth = invs.GroupBy(x => x.CreatedAt.ToString("yyyy-MM")).Select(g => new
            {
                month = g.Key, invoices = g.Count(),
                subTotal = g.Sum(x => x.SubTotal), vat = g.Sum(x => x.VatAmount), discount = g.Sum(x => x.DiscountAmount), total = g.Sum(x => x.TotalAmount),
                paid = g.Where(x => x.Status == "Paid").Sum(x => x.TotalAmount), unpaid = g.Where(x => x.Status != "Paid").Sum(x => x.TotalAmount)
            }).OrderByDescending(x => x.month).ToList();
            return Results.Ok(new
            {
                totalInvoices = invs.Count,
                grandTotal = invs.Sum(x => x.TotalAmount), grandSubTotal = invs.Sum(x => x.SubTotal), grandVat = invs.Sum(x => x.VatAmount),
                grandPaid = invs.Where(x => x.Status == "Paid").Sum(x => x.TotalAmount), grandUnpaid = invs.Where(x => x.Status != "Paid").Sum(x => x.TotalAmount),
                byMonth
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #5894 `FrmReportTotalRevenue` â€” CHÆ¯A Tá»ªNG PORT (tiĂªu Ä‘á» comment trĂªn ghi nháº§m tĂªn hĂ m) =====
        // Ghi chĂº "port 1:1 ... FrmSer_InvReportRevenueRpt" á»Ÿ route `/api/report/service-revenue` phĂ­a trĂªn
        // KHĂ”NG khá»›p: route Ä‘Ă³ gá»™p `ServiceInvoice` theo thĂ¡ng, trong khi hĂ m nguá»“n tháº­t cá»§a mĂ n nĂ y
        // (`DoSearch()` â†’ `ServiceReportService.Ser_InvReportRevenueRpt(creator,fromDate,toDate)` â†’ WS cĂ¹ng tĂªn
        // â†’ biz LIVE **`Ser_InvReportRevenueRpt_New20230417`**, `BizCarSv.Service.Report.cs:3081`) tĂ­nh DOANH
        // THU Tá»ªNG Lá»†NH Sá»¬A CHá»®A (RO) Ä‘Ă£ thanh toĂ¡n, cĂ³ tĂ¡ch pháº§n Báº¢O HIá»‚M vĂ  pháº§n CĂ’N Ná»¢ â€” khĂ¡c háº³n.
        // Nguá»“n lá»c: `ro.Status in ('FNS','PAID')` + `PaidCreatedDate` trong [FromDate,ToDate] (so NGĂ€Y, bá» giá»
        // qua CONVERT 120) + lá»c tuá»³ chá»n `ro.Creator` (ngÆ°á»i láº­p lá»‡nh, KHĂ”NG pháº£i ngÆ°á»i thu tiá»n).
        // `Amount`/`AmountVAT`/`SumAmount` = tá»•ng Táº¤T Cáº¢ dĂ²ng phá»¥ tĂ¹ng+dá»‹ch vá»¥ cá»§a RO (khĂ´ng lá»c ExpenseType);
        // `InsAmount` = CHá»ˆ RIĂNG pháº§n `ExpenseType='ROINSURANCE'` (thĂ´ng tin thĂªm, KHĂ”NG trá»« khá»i SumAmount).
        // `DebitAmount` = dÆ° ná»£ khĂ¡ch hĂ ng CĂ’N Láº I sau khi trá»« Ä‘Ă£ thu (`CusDebit.DebitAmount - PaidAmount`, lá»c
        // `DebitType='1'`, khá»›p theo `RONo`); `RevenueCash` = `SumAmount - DebitAmount` (tiá»n máº·t THá»°C THU).
        app.MapGet("/api/report/ro-revenue-paid", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? creator) =>
        {
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Can fromDate va toDate." });
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date;
            var cr = (creator ?? "").Trim();

            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId
                    && (x.Status == "Finished" || x.Status == "Paid")
                    && x.PaidCreatedDate != null && x.PaidCreatedDate.Value.Date >= from && x.PaidCreatedDate.Value.Date <= to
                    && (cr.Length == 0 || x.Creator == cr))
                .AsNoTracking().ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();
            var partLines = roIds.Count == 0 ? new List<RoPartItem>()
                : await db.RoPartItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId)).AsNoTracking().ToListAsync();
            var serLines = roIds.Count == 0 ? new List<RoServiceItem>()
                : await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId)).AsNoTracking().ToListAsync();
            var roNos = ros.Select(x => x.RONo).ToList();
            var debits = roNos.Count == 0 ? new List<CusDebit>()
                : await db.CusDebits.Where(x => x.OrgId == t.OrgId && x.DebitType == "1" && roNos.Contains(x.RONo!)).AsNoTracking().ToListAsync();
            var debitByRoNo = debits.GroupBy(x => x.RONo!).ToDictionary(g => g.Key, g => g.Sum(x => x.DebitAmount - x.PaidAmount));

            var items = ros.Select(ro =>
            {
                var parts = partLines.Where(p => p.RoId == ro.Id).ToList();
                var sers = serLines.Where(s => s.RoId == ro.Id).ToList();
                var partAmount = parts.Sum(p => p.Factor * p.NeedQty * p.UnitPrice);
                var partVat = parts.Sum(p => p.Factor * p.NeedQty * p.UnitPrice * p.Vat * 0.01m);
                var serAmount = sers.Sum(s => s.Factor * s.Price);
                var serVat = sers.Sum(s => s.Factor * s.Price * s.Vat * 0.01m);
                var amount = partAmount + serAmount;
                var amountVat = partVat + serVat;
                var partIns = parts.Where(p => p.ExpenseType == "ROINSURANCE").Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1 + p.Vat * 0.01m));
                var serIns = sers.Where(s => s.ExpenseType == "ROINSURANCE").Sum(s => s.Factor * s.Price * (1 + s.Vat * 0.01m));
                var debitLeft = debitByRoNo.TryGetValue(ro.RONo, out var d) ? d : 0m;
                var sumAmount = amount + amountVat;
                return new
                {
                    roNo = "BG-" + ro.RONo, plateNo = ro.LicensePlate, ro.CheckInDate, ro.PaidCreatedDate, ro.ActualDeliveryDate,
                    ro.CusName, phoneNo = ro.CusTel ?? ro.CusMobile, ro.TradeMarkCode,
                    amount, amountVAT = amountVat, sumAmount,
                    debitAmount = debitLeft, revenueCash = sumAmount - debitLeft,
                    insAmount = partIns + serIns,
                };
            }).OrderBy(x => x.roNo).ToList();
            return Results.Ok(new
            {
                fromDate, toDate, creator = cr.Length > 0 ? cr : null,
                count = items.Count, totalSumAmount = items.Sum(x => x.sumAmount), totalRevenueCash = items.Sum(x => x.revenueCash),
                totalInsAmount = items.Sum(x => x.insAmount), items,
                insAmountIsInfoOnlyNote = "insAmount CHI la phan tach thong tin (ExpenseType=ROINSURANCE), KHONG bi tru khoi sumAmount/amount dung nguon",
            });
        }).RequireAuthorization();


        // ===== KPI dá»‹ch vá»¥ tá»•ng há»£p (report tĂ¡i-dĂ¹ng RepairOrder + ServiceInvoice â€” port 1:1 FrmReportKPI/FrmReportCollectiveDisplay_KPI/FrmRpt_Correct_Repair_Rate, TCMotor) =====
        app.MapGet("/api/report/service-kpi", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate) =>
        {
            var qro = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) qro = qro.Where(x => x.CheckInDate.HasValue && x.CheckInDate.Value.Date >= fromDate.Value.Date);
            if (toDate.HasValue) qro = qro.Where(x => x.CheckInDate.HasValue && x.CheckInDate.Value.Date <= toDate.Value.Date);
            var ros = await qro.Select(x => x.Status).ToListAsync();
            var totalRO = ros.Count;
            var finished = ros.Count(s => s == "FNS");   // #376 Ser_RO_Stage.Finished
            var byStatus = ros.GroupBy(s => s).Select(g => new { status = g.Key, count = g.Count() }).ToList();
            // Tá»‰ lá»‡ hoĂ n táº¥t (giao xe) â€” proxy cho "sá»­a Ä‘Ăºng, hoĂ n thĂ nh".
            var correctRate = totalRO > 0 ? Math.Round((decimal)finished / totalRO * 100, 1) : 0m;

            var qinv = db.ServiceInvoices.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) qinv = qinv.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate.HasValue) qinv = qinv.Where(x => x.CreatedAt < toDate.Value.Date.AddDays(1));
            var invs = await qinv.Select(x => new { x.TotalAmount, x.Status }).ToListAsync();
            var paidInv = invs.Where(i => i.Status == "Paid").ToList();
            var revenue = paidInv.Sum(i => i.TotalAmount);
            var avgTicket = paidInv.Count > 0 ? Math.Round(revenue / paidInv.Count, 0) : 0m;

            return Results.Ok(new
            {
                totalRO, finished, correctRate, byStatus,
                totalInvoices = invs.Count, paidInvoices = paidInv.Count, revenue, avgTicket,
                unpaidInvoices = invs.Count(i => i.Status != "Paid")
            });
        }).RequireAuthorization();


        // ===== Táº§n suáº¥t dá»‹ch vá»¥ theo xe (port 1:1 `FrmRpt_Vehicle_Service_Frequency`, TCMotor) =====
        // Má»—i VIN: sá»‘ lÆ°á»£t vĂ o xÆ°á»Ÿng + khoáº£ng cĂ¡ch TB (ngĂ y) giá»¯a cĂ¡c lÆ°á»£t liĂªn tiáº¿p (chá»‰ xe >=2 lÆ°á»£t má»›i cĂ³ táº§n suáº¥t).
        //
        // ===== đŸ”´ #376 Äá»I CHIáº¾U Báº¢N Gá»C â†” Báº¢N `_WH` (hai hĂ m song sinh, KHĂC NHAU HÆ N LĂ€ Äá»”I CSDL) =====
        // Nguá»“n cĂ³ cáº·p `Rpt_Vehicle_Service_Frequency` (`:6845`) / `â€¦_WH` (`:7080`), vĂ  cáº·p
        // `Rpt_Correct_Repair_Rate` (`:6440`) / `â€¦_WH` (`:6643`). Diff tá»«ng dĂ²ng cho tháº¥y **ba** khĂ¡c biá»‡t tháº­t:
        //
        // đŸ”´ 1. **BA CSDL, khĂ´ng pháº£i hai**: `Rpt_Vehicle_Service_Frequency` cháº¡y trĂªn `_dbDealer` (**DB Ä‘áº¡i lĂ½**),
        //    `Rpt_Correct_Repair_Rate` cháº¡y trĂªn `_dbMain`, cĂ²n cáº£ hai báº£n `_WH` cháº¡y trĂªn `_dbWH`.
        //    â‡’ Äá»«ng giáº£ Ä‘á»‹nh 'báº£n thÆ°á»ng = Main'; pháº£i Ä‘á»c Ä‘Ăºng Ä‘á»‘i tÆ°á»£ng `_db*` mĂ  hĂ m gá»i.
        // đŸ”´ 2. **Bá»˜ Lá»ŒC KHĂC NHAU giá»¯a hai báº£n**: á»Ÿ `Rpt_Correct_Repair_Rate` dĂ²ng
        //    `and (sr.ReceptionFNo is not null or sr.ReceptionFNo != '')` bá»‹ **COMMENT** trong báº£n thÆ°á»ng
        //    nhÆ°ng **ÄANG CHáº Y** trong báº£n `_WH` â‡’ hai bĂ¡o cĂ¡o cĂ¹ng tĂªn tráº£ **táº­p dĂ²ng khĂ¡c nhau**.
        //    â ï¸ Báº£n thĂ¢n Ä‘iá»u kiá»‡n Ä‘Ă³ **viáº¿t sai phĂ©p logic**: dĂ¹ng `or` nĂªn chuá»—i Rá»–NG váº«n lá»t
        //      (`'' is not null` = TRUE). Muá»‘n loáº¡i cáº£ NULL láº«n rá»—ng pháº£i lĂ  `and`. Giá»¯ 1:1: chá»‰ loáº¡i NULL.
        // đŸ”´ 3. **CHá»– GIá»® DANH Má»¤C MODEL KHĂC NHAU**: báº£n thÆ°á»ng `left join [@strDBName_CommonCenter].[dbo].Ser_MST_Model`,
        //    báº£n `_WH` `left join Ser_MST_Model` (báº£ng cá»¥c bá»™).
        //    â ï¸ VĂ  placeholder `@strDBName_CommonCenter` Ä‘Æ°á»£c **gĂ¡n báº±ng `_strConfig_DBName_Main`** â€” tĂªn nĂ³i
        //      'CommonCenter' nhÆ°ng giĂ¡ trá»‹ lĂ  **DB Main**. Láº¡i má»™t cĂ¡i tĂªn nĂ³i dá»‘i (cĂ¹ng lá»‡ #375).
        //
        // MiniHTC dĂ¹ng má»™t CSDL nĂªn khĂ´ng tĂ¡i hiá»‡n Ä‘Æ°á»£c ba-CSDL; `scope` chá»‰ tĂ¡i hiá»‡n **khĂ¡c biá»‡t Bá»˜ Lá»ŒC**
        // vĂ  tráº£ kĂ¨m ghi chĂº Ä‘á»ƒ khĂ´ng ai tÆ°á»Ÿng port thiáº¿u.
        app.MapGet("/api/report/vehicle-frequency", async (AppDbContext db, ITenantContext t, int? minVisits,
            string? scope, string? dealers, DateTime? from, DateTime? to) =>
        {
            var minV = minVisits is > 0 ? minVisits.Value : 2;
            var wh = (scope ?? "main").Trim().ToLowerInvariant() == "wh";

            var codes = (dealers ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();

            var qy = db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.Vin != null && x.Vin != "" && x.CheckInDate.HasValue);
            if (codes.Count > 0) qy = qy.Where(x => x.DealerCode != null && codes.Contains(x.DealerCode));
            if (from is not null) qy = qy.Where(x => x.CheckInDate >= from);
            if (to is not null) qy = qy.Where(x => x.CheckInDate <= to);
            // Chá»‰ báº£n _WH báº­t bá»™ lá»c nĂ y; vĂ  Ä‘Ăºng nguá»“n thĂ¬ nĂ³ CHá»ˆ loáº¡i NULL (phĂ©p `or` lĂ m rá»—ng váº«n lá»t).
            if (wh) qy = qy.Where(x => x.ReceptionFNo != null);

            var ros = await qy.Select(x => new { x.Vin, x.CusName, x.CheckInDate }).ToListAsync();
            var rows = ros.GroupBy(x => x.Vin!).Select(g =>
            {
                var dates = g.Select(x => x.CheckInDate!.Value.Date).OrderBy(d => d).ToList();
                double avgGap = 0;
                if (dates.Count >= 2)
                {
                    double sum = 0;
                    for (int i = 1; i < dates.Count; i++) sum += (dates[i] - dates[i - 1]).TotalDays;
                    avgGap = Math.Round(sum / (dates.Count - 1), 1);
                }
                return new { vin = g.Key, cusName = g.Select(x => x.CusName).FirstOrDefault(x => x != null),
                    visits = dates.Count, firstVisit = dates.First().ToString("yyyy-MM-dd"), lastVisit = dates.Last().ToString("yyyy-MM-dd"), avgGapDays = avgGap };
            }).Where(r => r.visits >= minV).OrderByDescending(r => r.visits).ThenBy(r => r.avgGapDays).ToList();
            return Results.Ok(new
            {
                minVisits = minV, count = rows.Count,
                avgVisits = rows.Count > 0 ? Math.Round(rows.Average(r => (double)r.visits), 1) : 0,
                rows,
                scope = wh ? "wh" : "main",
                dealerFilter = codes,
                receptionFilterApplied = wh,
                filterDivergenceNote = "Bá»™ lá»c `ReceptionFNo` bá»‹ COMMENT á»Ÿ báº£n thÆ°á»ng nhÆ°ng ÄANG CHáº Y á»Ÿ báº£n _WH "
                    + "â‡’ hai bĂ¡o cĂ¡o cĂ¹ng tĂªn tráº£ táº­p dĂ²ng khĂ¡c nhau.",
                brokenConditionNote = "Nguá»“n viáº¿t `(x is not null or x <> '')` â€” dĂ¹ng `or` nĂªn chuá»—i Rá»–NG váº«n lá»t; "
                    + "chá»‰ NULL bá»‹ loáº¡i. Giá»¯ nguyĂªn 1:1, khĂ´ng tá»± sá»­a thĂ nh `and`.",
                threeDatabasesNote = "Nguá»“n: báº£n nĂ y cháº¡y trĂªn DB Äáº I LĂ, Rpt_Correct_Repair_Rate cháº¡y trĂªn Main, "
                    + "cáº£ hai báº£n _WH cháº¡y trĂªn WH. MiniHTC má»™t CSDL nĂªn khĂ´ng tĂ¡i hiá»‡n Ä‘Æ°á»£c.",
                commonCenterNameLieNote = "Placeholder @strDBName_CommonCenter Ä‘Æ°á»£c gĂ¡n báº±ng _strConfig_DBName_Main "
                    + "â€” tĂªn nĂ³i CommonCenter nhÆ°ng giĂ¡ trá»‹ lĂ  DB Main.",
            });
        }).RequireAuthorization();


        // ===== Wave 2 â€” `Rpt_Vehicle_Service_Frequency_WH` (LIVE, `BizCarSv.Service.Report.cs:6852-7084`, WS `HTCWSCarSv/WSCarSv.asmx.cs:32835`, WinForm `FrmRpt_Vehicle_Service_Frequency.cs:190`) =====
        // KhĂ¡c vá»›i `/api/report/vehicle-frequency` cÅ© (tá»•ng há»£p Ä‘Æ¡n giáº£n theo VIN), hĂ m nguá»“n tráº£ ÄĂNG 3 báº£ng:
        //   K1 `Rpt_Summary` (`TotalRO`, `TotalCar`, `ServiceFrequencyRate` = TotalRO / TotalCar lĂ m trĂ²n 2 sá»‘ â€” Frm:228)
        //   K2 `Rpt_Vehicle_Service_Frequency` (`DealerCode`, `PlateNo`, `FrameNo`, `CusName`, `CheckInCount`, `having count >= 2`, `order by DealerCode asc`)
        //   K3 `Rpt_Vehicle_Service_FrequencyDtl` (`DealerCode`, `'BG-' + RONo`, `CusName`, `PlateNo`, `FrameNo`, `ModelName`, `Km`, `Creator`, `CheckInDate`, `ActualDeliveryDate`, `CusRequest`)
        // Chá»‰ tĂ­nh `Ser_RO.Status = 'FNS'`, inner join `Ser_Car`, left join `Ser_MST_Model`.
        app.MapGet("/api/report/vehicle-frequency-wh", async (AppDbContext db, ITenantContext t,
            string? dealers, DateTime? from, DateTime? to, int? minVisits) =>
        {
            var dealerList = (dealers ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (dealerList.Count == 0)
                return Results.BadRequest(new { error = "Pháº£i chá»n Ä‘áº¡i lĂ½ (strDealerCodeConditionList).", code = "ErrCarSv.Rpt_Vehicle_Service_Frequency_WH_InvalidDealerCodeConditionList" });
            if (from is null && to is null)
                return Results.BadRequest(new { error = "Pháº£i nháº­p khoáº£ng ngĂ y CheckInDate (strCheckInDateConditionList).", code = "ErrCarSv.Rpt_Vehicle_Service_Frequency_WH_InvalidCheckInDateConditionList" });
            if (from is not null && to is not null && from > to)
                return Results.BadRequest(new { error = "Thá»i gian xem bĂ¡o cĂ¡o khĂ´ng há»£p lá»‡ (from > to).", code = "ErrCarSv.Rpt_Vehicle_Service_Frequency_WH_InvalidCheckInDateConditionList" });

            var toEff = to.HasValue && to.Value.TimeOfDay == TimeSpan.Zero ? to.Value.Date.AddDays(1).AddSeconds(-1) : to;
            var minV = minVisits is > 0 ? minVisits.Value : 2;

            var roQ = db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.Status == "FNS"
                && r.DealerCode != null && dealerList.Contains(r.DealerCode.ToUpper()) && r.CheckInDate.HasValue);
            if (from is not null) roQ = roQ.Where(r => r.CheckInDate >= from);
            if (toEff is not null) roQ = roQ.Where(r => r.CheckInDate <= toEff);
            var ros = await roQ.AsNoTracking().ToListAsync();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId)
                .Select(m => new { m.ModelCode, m.ModelID, m.ModelName }).ToListAsync();

            // #tbl_Ser_RO_PlateNo: inner join Ser_RO + Ser_Car (Æ°u tiĂªn CarID, dá»± phĂ²ng FrameNo/PlateNo trong MiniHTC).
            var joined = new List<(RepairOrder Ro, ServiceCar Car, string PlateNo)>();
            foreach (var ro in ros)
            {
                ServiceCar? car = null;
                if (!string.IsNullOrWhiteSpace(ro.CarID))
                    car = cars.FirstOrDefault(c => c.Id.ToString() == ro.CarID.Trim());
                if (car is null && !string.IsNullOrWhiteSpace(ro.Vin))
                    car = cars.FirstOrDefault(c => string.Equals(c.FrameNo, ro.Vin.Trim(), StringComparison.OrdinalIgnoreCase));
                if (car is null && !string.IsNullOrWhiteSpace(ro.LicensePlate))
                    car = cars.FirstOrDefault(c => string.Equals(c.PlateNo, ro.LicensePlate.Trim(), StringComparison.OrdinalIgnoreCase));
                if (car is null) continue;
                var plate = (car.PlateNo ?? "").Trim();
                if (plate.Length == 0) continue;
                joined.Add((ro, car, plate));
            }

            var totalRO = ros.Count;
            var totalCar = joined.Select(x => x.PlateNo.ToUpperInvariant()).Distinct().Count();
            var freqRate = totalCar > 0 ? Math.Round((double)totalRO / totalCar, 2) : 0.0;

            // #tbl_Ser_RO_PlateNo_GroupBy: group by PlateNo having count >= 2, chá»n top 1 ROID.
            var groups = joined
                .GroupBy(x => x.PlateNo.ToUpperInvariant())
                .Where(g => g.Count() >= minV)
                .Select(g => new { Key = g.Key, CheckInCount = g.Count(), First = g.First() })
                .ToList();
            var qualifiedPlates = new HashSet<string>(groups.Select(g => g.Key));

            // K2: Rpt_Vehicle_Service_Frequency â€” order by sr.DealerCode asc.
            var frequency = groups
                .OrderBy(g => g.First.Ro.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ThenBy(g => g.First.PlateNo, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    dealerCode = g.First.Ro.DealerCode,
                    plateNo = g.First.Car.PlateNo,
                    frameNo = g.First.Car.FrameNo,
                    cusName = g.First.Ro.CusName,
                    checkInCount = g.CheckInCount,
                }).ToList();

            // K3: Rpt_Vehicle_Service_FrequencyDtl â€” left join Ser_MST_Model.
            var details = joined
                .Where(x => qualifiedPlates.Contains(x.PlateNo.ToUpperInvariant()))
                .Select(x =>
                {
                    var mdl = models.FirstOrDefault(m =>
                        (!string.IsNullOrWhiteSpace(x.Car.ModelCode) && (string.Equals(m.ModelCode, x.Car.ModelCode, StringComparison.OrdinalIgnoreCase) || string.Equals(m.ModelID, x.Car.ModelCode, StringComparison.OrdinalIgnoreCase)))
                        || (!string.IsNullOrWhiteSpace(x.Ro.ModelID) && (string.Equals(m.ModelID, x.Ro.ModelID, StringComparison.OrdinalIgnoreCase) || string.Equals(m.ModelCode, x.Ro.ModelID, StringComparison.OrdinalIgnoreCase))));
                    return new
                    {
                        dealerCode = x.Ro.DealerCode,
                        roNo = "BG-" + x.Ro.RONo,
                        cusName = x.Ro.CusName,
                        plateNo = x.Car.PlateNo,
                        frameNo = x.Car.FrameNo,
                        modelName = mdl?.ModelName,
                        km = x.Ro.Km,
                        creator = x.Ro.Creator,
                        checkInDate = x.Ro.CheckInDate,
                        actualDeliveryDate = x.Ro.ActualDeliveryDate,
                        cusRequest = x.Ro.CusRequest,
                    };
                }).ToList();

            return Results.Ok(new
            {
                summary = new { totalRO, totalCar, serviceFrequencyRate = freqRate },
                frequencyCount = frequency.Count,
                frequency,
                detailCount = details.Count,
                details,
                dealers = dealerList,
                from,
                to = toEff,
                minVisits = minV,
                sourceMethod = "Rpt_Vehicle_Service_Frequency_WH (BizCarSv.Service.Report.cs:6852-7084)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #997 `Rpt_Correct_Repair_Rate`/`_WH` (LIVE, `BizCarSv.Service.Report.cs:6440/6643`) â€” Tá»¶ Lá»† Sá»¬A ÄĂNG NGAY Láº¦N Äáº¦U =====
        // ÄĂƒ nháº¯c tĂªn á»Ÿ ghi chĂº #376 (cĂ¹ng khá»‘i vá»›i `Rpt_Vehicle_Service_Frequency`) NHÆ¯NG CHÆ¯A Tá»ªNG CĂ“ ENDPOINT â€”
        // #376 chá»‰ port `Rpt_Vehicle_Service_Frequency` (Ä‘o Táº¦N SUáº¤T ra xÆ°á»Ÿng), má»™t chá»‰ sá»‘ HOĂ€N TOĂ€N KHĂC vá»›i
        // "tá»· lá»‡ sá»­a Ä‘Ăºng ngay láº§n Ä‘áº§u" (Ä‘o RO nĂ o FINISHED rá»“i PHáº¢I QUAY Láº I Sá»¬A Láº I qua liĂªn káº¿t `Ser_ReceptionF.
        // BackRepairStatus='1'`) â€” bá»‹ gá»™p nháº§m lĂ  "Ä‘Ă£ port" vĂ¬ cĂ¹ng khá»‘i ghi chĂº diff, Ä‘Ăºng báº«y #420 má»›i (route Ä‘Ă£
        // cĂ³ cá»§a HĂ€M KHĂC che khuáº¥t hĂ m THáº¬T Sá»° chÆ°a cĂ³, dĂ¹ cĂ¹ng Ä‘oáº¡n vÄƒn nháº¯c tĂªn).
        // đŸ”´ Báº£n thÆ°á»ng: `and (sr.ReceptionFNo is not null or sr.ReceptionFNo != '')` Bá» COMMENT (khĂ´ng lá»c gĂ¬ thĂªm).
        // Báº£n `_WH`: dĂ²ng Ä‘Ă³ ÄANG CHáº Y nhÆ°ng dĂ¹ng `or` nĂªn chuá»—i Rá»–NG váº«n lá»t qua (chá»‰ NULL bá»‹ loáº¡i) â€” giá»¯ 1:1,
        // khĂ´ng tá»± sá»­a thĂ nh `and`. Theo máº«u #376: `scope=wh` báº­t Ä‘Ăºng lá»c nĂ y, khĂ´ng táº¡o endpoint thá»© hai.
        app.MapGet("/api/report/correct-repair-rate", async (AppDbContext db, ITenantContext t,
            string dealerCodeList, DateTime checkInDateFrom, DateTime? checkInDateTo, string? scope) =>
        {
            var wh = (scope ?? "main").Trim().ToLowerInvariant() == "wh";
            var dealers = (dealerCodeList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();
            if (dealers.Count == 0) return Results.BadRequest(new { error = "Rpt_Correct_Repair_Rate_InvalidDealerCodeConditionList" });
            var toDate = checkInDateTo ?? DateTime.Today;

            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.Status == "Finished"
                && dealers.Contains(x.DealerCode) && x.CheckInDate >= checkInDateFrom && x.CheckInDate <= toDate)
                .AsNoTracking().ToListAsync();
            var receptionFNos = ros.Where(x => x.ReceptionFNo != null).Select(x => x.ReceptionFNo!).Distinct().ToList();
            var receptions = await db.Receptions.Where(x => x.OrgId == t.OrgId && receptionFNos.Contains(x.ReceptionFNo)).AsNoTracking().ToListAsync();
            var backRepairFNos = receptions
                // Nguá»“n dĂ¹ng `or` â€” chá»‰ NULL bá»‹ loáº¡i, chuá»—i rá»—ng váº«n lá»t (giá»¯ nguyĂªn khi scope=wh).
                .Where(x => x.BackRepairStatus == "1" && (!wh || x.ReceptionFNo != null))
                .Select(x => x.ReceptionFNo).ToHashSet();
            var backRepairRos = ros.Where(x => x.ReceptionFNo != null && backRepairFNos.Contains(x.ReceptionFNo)).ToList();

            var carIds = backRepairRos.Select(x => x.CarID).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var cars = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && carIds.Contains(x.CarID)).AsNoTracking().ToListAsync();
            var modelIds = cars.Select(x => x.ModelCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var models = await db.ServiceModels.Where(x => x.OrgId == t.OrgId && modelIds.Contains(x.ModelCode)).AsNoTracking().ToListAsync();

            var detail = backRepairRos.Select(r =>
            {
                var car = cars.FirstOrDefault(c => c.CarID == r.CarID);
                var model = car?.ModelCode is null ? null : models.FirstOrDefault(m => m.ModelCode == car.ModelCode);
                return new
                {
                    r.DealerCode, roNo = "BG-" + r.RONo, r.CusName, plateNo = car?.PlateNo, frameNo = car?.FrameNo,
                    modelName = model?.ModelName, r.Km, r.Creator, r.CheckInDate, r.ActualDeliveryDate, r.CusRequest,
                };
            }).ToList();

            return Results.Ok(new
            {
                totalRO = ros.Count, totalROBackRepair = backRepairRos.Count,
                rate = ros.Count == 0 ? 0 : Math.Round((double)backRepairRos.Count / ros.Count * 100, 2),
                detail, scope = wh ? "wh" : "main",
                onlyExistsOnMachine150_997 = "#997: Rpt_Correct_Repair_Rate/_WH â€” BizCarSv.Service.Report.cs:6440/6643",
                distinctFromVehicleFrequency = "KHAC HOAN TOAN #376 (Rpt_Vehicle_Service_Frequency â€” do TAN SUAT ra xuong): ham nay do RO FINISHED roi PHAI QUAY LAI SUA LAI (Ser_ReceptionF.BackRepairStatus=1), tung bi tuong da port vi cung khoi ghi chu #376 nhac ten â€” CHUA TUNG co endpoint truoc #997.",
                brokenOrConditionKeptAsIs = "Nguon viet (ReceptionFNo is not null or ReceptionFNo != '') â€” dung 'or' nen chuoi RONG van lot qua, chi NULL bi loai; giu 1:1 khi scope=wh, khong tu sua thanh 'and'.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #311 KHáº¢ NÄ‚NG CUNG á»¨NG PHá»¤ TĂ™NG â€” viáº¿t láº¡i theo nguá»“n `Rpt_AbilitySupplyParts` =====
        // Nguá»“n: `BizCarSv.Inventory.Report.cs:8303` (LIVE). đŸ†• Äáº¿n Ä‘Æ°á»£c nhá» rĂ  **17 hit "lá»‡ch trá»¥c"** cá»§a sweep
        //   `top 1` (#308/#310): ba cáº·p `select f.StockOutID/StockOutTime â€¦ order by f.StockOutNo asc` náº±m trong
        //   bĂ¡o cĂ¡o nĂ y.
        //
        // â ï¸ Báº£n cÅ© á»Ÿ Ä‘Ă¢y lĂ  **HĂ€NG Tá»° CHáº¾**: gom `ServicePartOO` theo mĂ£ PT rá»“i chia ra %,. Nguá»“n KHĂ”NG lĂ m váº­y â€”
        //   nĂ³ Ä‘i tá»« **Lá»†NH Sá»¬A CHá»®A** â†’ lá»‡nh xuáº¥t kho â†’ **báº£ng ná»‘i** (#294) â†’ phiáº¿u xuáº¥t, rá»“i tĂ­nh Ä‘Ă¡p á»©ng.
        //
        // đŸ”´ Bá»N Ä‘iá»ƒm nguá»“n mĂ  báº£n tá»± cháº¿ sai háº³n:
        //  1. **Lá»c RO lĂ  BLACKLIST, khĂ´ng pháº£i whitelist.** Nguá»“n: `t.Status NOT IN (Wait4Part, HasPart,
        //     NotResponding, RejectRO)` â‡’ **LOáº I** bá»‘n tráº¡ng thĂ¡i Ä‘Ă³, giá»¯ má»i tráº¡ng thĂ¡i cĂ²n láº¡i (ká»ƒ cáº£ mĂ£ láº¡).
        //     Äá»c lÆ°á»›t ráº¥t dá»… hiá»ƒu ngÆ°á»£c thĂ nh "chá»‰ láº¥y bá»‘n tráº¡ng thĂ¡i nĂ y".
        //  2. **Ká»³ bĂ¡o cĂ¡o theo THĂNG** (`strPeriodMonth`) lá»c trĂªn `CreatedDate` cá»§a Lá»†NH, tá»« ngĂ y Ä‘áº§u Ä‘áº¿n ngĂ y
        //     cuá»‘i thĂ¡ng â€” khĂ´ng pháº£i khoáº£ng ngĂ y tuá»³ Ă½.
        //  3. **Phiáº¿u xuáº¥t Ä‘áº¡i diá»‡n = phiáº¿u Äáº¦U TIĂN theo Sá»**, khĂ´ng pháº£i má»›i nháº¥t:
        //     `select top 1 f.StockOutID â€¦ where f.Status = '3' order by f.StockOutNo **asc**`.
        //     â ï¸ `StockOutNo` lĂ  **CHUá»–I** â‡’ sáº¯p tÄƒng dáº§n theo chuá»—i, chá»‰ Ä‘Ăºng thá»© tá»± thá»i gian náº¿u cĂ¡ch Ä‘Ă¡nh sá»‘
        //       giá»¯ Ä‘Æ°á»£c thá»© tá»± tá»« Ä‘iá»ƒn. ÄĂ¢y lĂ  giáº£ Ä‘á»‹nh cá»§a nguá»“n, giá»¯ nguyĂªn vĂ  ghi láº¡i.
        //     â ï¸ Nguá»“n viáº¿t **HAI subquery giá»‘ng há»‡t** (má»™t láº¥y `StockOutID`, má»™t láº¥y `StockOutTime`) cĂ¹ng `order by`
        //       â‡’ hai giĂ¡ trá»‹ cháº¯c cháº¯n cĂ¹ng má»™t dĂ²ng. Port láº¥y má»™t láº§n rá»“i tĂ¡ch ra.
        //  4. **Tá»‰ lá»‡ Ä‘Ă¡p á»©ng lĂ  CHUá»–I "Ä‘Ă£/cáº§n"**, KHĂ”NG pháº£i pháº§n trÄƒm: `CONCAT(ResponseQuantityTotal, '/',
        //     RequestQuantityTotal)`. CĂ³ **HAI** tá»‰ lá»‡ khĂ¡c nhau: theo **mĂ£ phá»¥ tĂ¹ng** vĂ  theo **Lá»†NH**.
        //     Báº£n cÅ© tráº£ `fillRate` % â‡’ khĂ¡c háº³n con sá»‘ ngÆ°á»i dĂ¹ng quen Ä‘á»c.
        //
        // đŸ“Œ ÄĂ£ kiá»ƒm vĂ  KHĂ”NG pháº£i lá»—i: `f.Status = '@strStatusFinish'` trĂ´ng giá»‘ng báº«y **[BAKE-PARAM-MIX]**
        //   (nhĂ¡y bao quanh tham sá»‘), nhÆ°ng `@strStatusFinish` Ä‘Æ°á»£c **bake** báº±ng `StringUtils.Replace` vá»›i
        //   `TConst.Ser_Inv_StockOut.Finished` = `"3"` (`:8779`) â‡’ thĂ nh `'3'`, há»£p lá»‡.
        //
        // đŸ“Œ Ná»¢ ÄĂƒ KHAI: nguá»“n cĂ²n tham sá»‘ `strRespondType` vĂ  báº£ng `â€¦NotResponse` (chi tiáº¿t PT **khĂ´ng** Ä‘Ă¡p á»©ng,
        //   cĂ³ nhĂ¡nh `case when h.ResponseQuantity is null then t.NotResponseQuantity else h.NotResponseQuantity`).
        //   Port lÆ°á»£t nĂ y lĂ m **hai tá»‰ lá»‡ + danh sĂ¡ch Ä‘Ă¡p á»©ng/khĂ´ng Ä‘Ă¡p á»©ng theo mĂ£ PT**; nhĂ¡nh RespondType chÆ°a lĂ m.
        //
        // ===== đŸ”´đŸ”´ #686 Äá»ŒC Báº¢N KHO `Rpt_AbilitySupplyParts_WH` â€” Bá»” SUNG Bá»N ÄIá»‚M #311 CHÆ¯A GHI =====
        // Vá» bá»c `Inventory.Report.cs:8823-8938` (md5 `9b3bacbc`) â†’ thĂ¢n tháº­t **`Rpt_AbilitySupplyParts_WH**X**`**
        // (`:8939-9341`, md5 `6e6c67d0`) â€” **cáº£ hai KHá»P** mĂ¡y 150. WS `WSCarSv.asmx.cs:38362` gá»i vá» bá»c.
        // âª **Báº¢N KHO KHĂ”NG THĂM GĂŒ**: diff thĂ¢n `â€¦PartsX` (`:8420-8822`, md5 `cc1df9a4`) â†” `â€¦Parts_WHX` sau khi
        //   **chuáº©n hoĂ¡ khoáº£ng tráº¯ng** (phÆ°Æ¡ng phĂ¡p #671) ra **0 dĂ²ng khĂ¡c** trĂªn **289 dĂ²ng** â€” hai md5 thĂ´ khĂ¡c nhau
        //   **hoĂ n toĂ n do khoáº£ng tráº¯ng**. Káº¿t luáº­n "tÆ°Æ¡ng Ä‘Æ°Æ¡ng" á»Ÿ Ä‘Ă¢y cĂ³ báº±ng chá»©ng dá»©t khoĂ¡t.
        //
        // đŸ”´đŸ”´đŸ”´ **Lá»ŒC LOáº I PHá»¤ TĂ™NG Báº°NG TĂN TIáº¾NG VIá»†T HARDCODE TRONG C#**:
        //     SQL: `and j.TypeName in (N'@strTypeNamePTTT', N'@strTypeNamePTDB')`
        //     C# : `strTypeNamePTTT = "Phá»¥ tĂ¹ng thĂ´ng thÆ°á»ng"` Â· `strTypeNamePTDB = "Phá»¥ tĂ¹ng Ä‘áº·c biá»‡t (Ä‘á»™ng cÆ¡, lá»‘c mĂ¡y)"`
        //   â‡’ BĂ¡o cĂ¡o lá»c theo **TĂN** trong danh má»¥c `Ser_MST_PartType`, **khĂ´ng** theo mĂ£. Sá»­a má»™t chá»¯, thĂªm má»™t dáº¥u
        //     cĂ¡ch, hay Ä‘á»•i cĂ¡ch viáº¿t dáº¥u ngoáº·c trong danh má»¥c â‡’ **bĂ¡o cĂ¡o tráº£ 0 dĂ²ng**, khĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o.
        //     VĂ  hai chuá»—i Ä‘Ă³ náº±m **trong mĂ£ nguá»“n**, muá»‘n Ä‘á»•i pháº£i build láº¡i.
        // đŸ”´đŸ”´ **Bá»N CĂ‚U `select null tbl_â€¦, * from â€¦` LĂ€ Bá»N RESULT SET THáº¬T** (Ä‘Æ°á»£c Ä‘áº·t tĂªn á»Ÿ `nIdxTable++`):
        //   `Rpt_AbilitySupplyPartsResponse` Â· `â€¦NotResponse` Â· `â€¦_ResponseRateByPartCode` Â· `â€¦_ResponseRateByRO`.
        //   Má»—i báº£ng cĂ³ **cá»™t Ä‘áº§u tĂªn `tbl_â€¦` giĂ¡ trá»‹ luĂ´n NULL** â€” vá»‘n lĂ  dáº¥u phĂ¢n cĂ¡ch khi debug, nay lĂ  **há»£p Ä‘á»“ng
        //   API cá»‘ Ä‘á»‹nh á»Ÿ cáº£ bá»‘n báº£ng**. â ï¸ KhĂ¡c #681 (á»Ÿ Ä‘Ă³ cĂ¡c cĂ¢u tÆ°Æ¡ng tá»± **bá»‹ comment**, chá»‰ cĂ¢u cuá»‘i cĂ²n sá»‘ng).
        // đŸ”´ **`'' StockOutTime` vĂ  `null ResponseQuantity`** á»Ÿ `#tbl_â€¦NotResponse_Temp2` rá»“i ghĂ©p vá»›i `Temp1`
        //   (cá»™t `StockOutTime` kiá»ƒu **datetime**) â‡’ `''` bá»‹ Ă©p thĂ nh **`1900-01-01`**. CĂ¹ng há» guard-cháº¿t #685/#407:
        //   dĂ¹ng `''` thay cho NULL lĂ m má»i `isnull` phĂ­a sau **vĂ´ tĂ¡c dá»¥ng**.
        // âª **DÆ¯Æ NG TĂNH â€” hĂ m nĂ y THAM Sá» HOĂ ÄĂNG** (giá»‘ng #681, cĂ¹ng file `Inventory.Report.cs`):
        //   `@strDealerCode` Â· `@strPartCode` Â· `@strVieName` Â· `@strFirstPeriodMonth` Â· `@strLastPeriodMonth` Ä‘i qua
        //   `_dbWH.ExecQuery(sql, "@x", val â€¦)` thĂ nh **SqlParameter tháº­t**; chá»‰ cĂ¡c **háº±ng** (`@strStatus1..4` = `W4P`,
        //   `HPA`, `NORE`, `REJ` Â· `@strStatusFinish` = `"3"` Â· hai `@strTypeNameâ€¦`) má»›i `Replace` â€” vĂ  **Ä‘á»u Ä‘Æ°á»£c bá»c
        //   nhĂ¡y trong SQL** â‡’ há»£p lá»‡. â‡’ Hai hĂ m Ä‘Ă£ Ä‘á»c trong file nĂ y **Ä‘á»u khĂ´ng cĂ³ bá» máº·t tiĂªm SQL**.
        // âª **Ă‚M TĂNH â€” `inner join Ser_Car h on t.CarID = h.CarID` KHĂ”NG kĂ¨m `and t.CusID = h.CusID`**
        //   â‡’ **khĂ´ng** thuá»™c lá»›p máº¥t-dĂ²ng 102-site cá»§a #673. Kiá»ƒm rá»“i má»›i ghi.
        // đŸ“Œ Háº±ng `TConst.RespondType`: `Yes = "**Response**"` Â· `No = "**NotResponse**"` â€” lĂ  **chuá»—i**, khĂ´ng pháº£i
        //   `1`/`0`; nhĂ¡nh `else` cá»§a `StringEqualIgnoreCase(strRespondType, Yes)` tráº£ báº£ng `â€¦NotResponse`
        //   â‡’ **má»i giĂ¡ trá»‹ láº¡ Ä‘á»u rÆ¡i vĂ o "khĂ´ng Ä‘Ă¡p á»©ng"**, ká»ƒ cáº£ chuá»—i rá»—ng.
        // ===== đŸ”´đŸ”´đŸ”´ #756 `Rpt_AbilitySupplyParts_Save_AutoDealer` â€” JOB CHá»¤P Sá» LIá»†U KHáº¢ NÄ‚NG CUNG á»¨NG =====
        // Vá» bá»c `BizCarSv.Inventory.Report.cs:9342-9510` â†’ thĂ¢n tháº­t **`â€¦_Save_AutoDealerX`** (`:9814-10070`
        // md5 `c5876890`, 240 dĂ²ng active). BÆ¯á»C 3B: md5 file = `a2533ff4â€¦` â€” **giá»‘ng há»‡t mĂ¡y 150**.
        // #311/#686 Ä‘Ă£ port pháº§n Äá»ŒC (`/api/report/part-supply-ability`) â‡’ vĂ²ng nĂ y lĂ  Ä‘Æ°á»ng GHI (chá»¥p snapshot).
        //
        // đŸ”´đŸ”´đŸ”´ **CHĂˆN MĂ€ KHĂ”NG XOĂ Ká»² CÅ¨ â‡’ CHáº Y Láº I JOB LĂ€ Sá» LIá»†U NHĂ‚N ÄĂ”I**
        //   ToĂ n bá»™ pháº§n ghi cá»§a hĂ m X lĂ  **má»™t** cĂ¢u `insert into Rpt_AbilitySupplyParts (â€¦17 cá»™tâ€¦) select â€¦ from
        //   #input_Rpt_AbilitySupplyParts t`. Äáº¿m trá»n hĂ m: `grep -c "delete"` = **0**.
        //   `Rpt_AbilitySupplyParts` lĂ  báº£ng **chá»¥p theo thĂ¡ng** (`MonthReport`), nĂªn cháº¡y láº¡i job cho **cĂ¹ng má»™t thĂ¡ng**
        //   â€” vĂ¬ lá»—i máº¡ng, vĂ¬ cháº¡y tay Ä‘á»ƒ kiá»ƒm tra, vĂ¬ lá»‹ch trĂ¹ng â€” sáº½ **cá»™ng dá»“n thĂªm má»™t bá»™ dĂ²ng ná»¯a**. BĂ¡o cĂ¡o Ä‘á»c ra
        //   gáº¥p Ä‘Ă´i (hoáº·c gáº¥p N) mĂ  **khĂ´ng cĂ³ dáº¥u hiá»‡u nĂ o** Ä‘á»ƒ phĂ¢n biá»‡t: cĂ¡c dĂ²ng giá»‘ng há»‡t nhau, khĂ´ng cĂ³ cá»™t láº§n cháº¡y.
        //   â‡’ ÄĂ¢y lĂ  loáº¡i lá»—i mĂ  **Â§12 khĂ´ng báº¯t Ä‘Æ°á»£c** (Ä‘Ăºng cá»™t, Ä‘Ăºng kiá»ƒu, chá»‰ sai **sá»‘ dĂ²ng**).
        //
        // âªâª **HAI KIá»‚M TRA Ă‚M TĂNH â€” Cáº¢ HAI Äá»€U SUĂT THĂ€NH BĂO CĂO SAI Cá»¦A TĂ”I**:
        //   (1) **`_dbAction` KHĂ”NG pháº£i CSDL thá»© tÆ°.** Äá»c hĂ m X tháº¥y `_dbAction.ExecQuery(strSqlExec)` bĂªn cáº¡nh
        //       `_dbMain` vĂ  `_dbWH` â‡’ pháº£n xáº¡ Ä‘áº§u tiĂªn lĂ  "phĂ¡t hiá»‡n handle thá»© tÆ°, #733 thiáº¿u". NhÆ°ng `grep -rnE
        //       "IEzDAL[^/]*_dbAction"` cho tháº¥y nĂ³ lĂ  **TĂN THAM Sá»** cá»§a cĂ¡c hĂ m `â€¦X` (`, TDAL.IEzDAL _dbAction`),
        //       vĂ  lá»i gá»i á»Ÿ vá» bá»c truyá»n vĂ o chĂ­nh **`_dbDealer`**. â‡’ Váº«n Ä‘Ăºng **ba** CSDL nhÆ° #733 Ä‘Ă£ chá»‘t.
        //       đŸ“Œ ÄĂ¢y lĂ  láº§n thá»© ba má»™t cĂ¡i tĂªn `_dbâ€¦` láº¡ suĂ½t lĂ m tĂ´i cĂ´ng bá»‘ thĂªm CSDL (sau `_dbWH_Sys` vĂ  `_dbCarSv`
        //       á»Ÿ #728/#732, Ä‘á»u Ä‘Ă£ pháº£i rĂºt láº¡i á»Ÿ #733). Luáº­t: tháº¥y `_db<tĂªn láº¡>` â‡’ **grep khai bĂ¡o trÆ°á»›c**, Ä‘á»«ng Ä‘áº¿m.
        //   (2) **Ba láº§n `ExecQuery` cĂ¹ng má»™t cĂ¢u KHĂ”NG gĂ¢y chĂ¨n trĂ¹ng á»Ÿ WS Main.** Thá»© tá»± tháº­t:
        //       `_dbMain.ExecQuery(strSqlExec);` Â· `_dbWH.ExecQuery(strSqlExec);` Â· rá»“i **`if (!bIsWSMain) { _dbAction.ExecQuery(â€¦) }`**
        //       â‡’ Ä‘Ăºng khuĂ´n `bIsWSMain` mĂ  tĂ´i Ä‘Ă£ Ä‘Ă­nh chĂ­nh á»Ÿ #748: á»Ÿ WS Main `_dbDealer â‰¡ _dbMain` nĂªn **pháº£i bá» qua**
        //       láº§n ghi thá»© ba, vĂ  nguá»“n **cĂ³** bá» qua. Máº«u Ä‘Ăºng, khĂ´ng pháº£i bug.
        //
        // đŸ”´đŸ”´ **REGION TĂN `// Call All Dealer:` NHÆ¯NG CHá»ˆ Láº¤Y ÄĂNG Má»˜T Äáº I LĂ**
        //     `select t.DealerCode from Mst_Dealer t where (1=1) â€¦ **and t.DealerCode = @strDealerCode**`
        //   TĂªn region há»©a "gá»i cho má»i Ä‘áº¡i lĂ½"; cĂ¢u lá»‡nh lá»c **má»™t** mĂ£, vĂ  WS (`WSCarSv.asmx.cs:38516`) cÅ©ng truyá»n
        //   `strDealerCode` tá»« ngoĂ i vĂ o. â‡’ HĂ m `_Auto**Dealer**` nĂ y **khĂ´ng tá»± quĂ©t Ä‘áº¡i lĂ½**; ai Ä‘Ă³ tin cĂ¡i tĂªn region
        //   mĂ  lĂªn lá»‹ch cháº¡y má»™t láº§n/thĂ¡ng sáº½ chá»‰ chá»¥p Ä‘Æ°á»£c **má»™t** Ä‘áº¡i lĂ½. (Há» #751: tĂªn nĂ³i dá»‘i vá» viá»‡c hĂ m lĂ m.)
        // đŸ”´ **MĂƒ Äáº I LĂ TEST ÄĂ“NG Cá»¨NG TRONG SQL Sáº¢N XUáº¤T**: `and t.DealerCode not in ('**VN101**') -- Äáº¡i lĂ½ idocNet Test`
        //   â€” nguyĂªn vÄƒn cáº£ comment tiáº¿ng Viá»‡t. ThĂªm/bá»›t Ä‘áº¡i lĂ½ test pháº£i sá»­a mĂ£ nguá»“n vĂ  build láº¡i.
        //   Hai Ä‘iá»u kiá»‡n cĂ²n láº¡i (`FlagActive = '1'`, `FlagDealerHTC = '1'`) thĂ¬ náº±m á»Ÿ dá»¯ liá»‡u â€” khĂ´ng nháº¥t quĂ¡n.
        // đŸ”´ **BIáº¾N CHáº¾T + Tá»ª Vá»°NG Láº **: `string strListShellCode = _strConfig_ListShellCode;` â€” `grep -n` trong trá»n hĂ m
        //   cho **Ä‘Ăºng má»™t** láº§n xuáº¥t hiá»‡n (chĂ­nh dĂ²ng khai bĂ¡o) â‡’ gĂ¡n rá»“i **khĂ´ng ai dĂ¹ng**. "ShellCode" (mĂ£ vá» xe)
        //   khĂ´ng liĂªn quan gĂ¬ tá»›i pháº§n cĂ²n láº¡i cá»§a hĂ m â‡’ dáº¥u vĂ¢n tay khá»‘i chĂ©p tá»« bĂ¡o cĂ¡o khĂ¡c (há» #744/#745/#754).
        // đŸ“Œ Mini: `POST /api/report/part-supply-ability/snapshot` â€” **xoĂ¡ ká»³ cÅ© trÆ°á»›c khi chĂ¨n** (khĂ¡c nguá»“n CĂ“ CHá»¦ Ă)
        //   vĂ  tráº£ vá» sá»‘ dĂ²ng Ä‘Ă£ xoĂ¡ Ä‘á»ƒ tháº¥y rĂµ nguá»“n sáº½ nhĂ¢n Ä‘Ă´i á»Ÿ Ä‘Ăºng chá»— nĂ o.
        app.MapPost("/api/report/part-supply-ability/snapshot", async (RptAbilitySupplySnapshotDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var dealer = dto.DealerCode;
            var monthReport = dto.MonthReport;
            if (string.IsNullOrWhiteSpace(dealer)) return Results.BadRequest(new { error = "Cáº§n mĂ£ Ä‘áº¡i lĂ½." });
            if (string.IsNullOrWhiteSpace(monthReport)) return Results.BadRequest(new { error = "Cáº§n ká»³ bĂ¡o cĂ¡o (yyyy-MM)." });
            var dl = dealer!.Trim().ToUpperInvariant();
            var mr = monthReport!.Trim();
            // Nguá»“n lá»c Ä‘áº¡i lĂ½: FlagActive = 1, FlagDealerHTC = 1, vĂ  loáº¡i cá»©ng "VN101".
            var dlr = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dl);
            if (dlr is null) return Results.NotFound(new { dealer = dl });
            if (dl == "VN101") return Results.BadRequest(new { error = "Äáº¡i lĂ½ test bá»‹ loáº¡i á»Ÿ nguá»“n.", hardcodedInSourceSql = true });
            // #1492 Â§12 â€” báº£ng chá»¥p `Rpt_AbilitySupplyParts` Ä‘Ă£ Ä‘Æ°á»£c mĂ´ hĂ¬nh hoĂ¡ (entity + Seeder).
            // Nguá»“n: Má»˜T cĂ¢u `insert into Rpt_AbilitySupplyParts (17 cá»™t) select â€¦ from #input_Rpt_AbilitySupplyParts`,
            //   `grep -c "delete"` = 0 â‡’ cháº¡y láº¡i job cĂ¹ng MonthReport lĂ  Cá»˜NG Dá»’N. Mini port XOĂ-TRÆ¯á»C-CHĂˆN
            //   (khĂ¡c nguá»“n CĂ“ CHá»¦ Ă) vĂ  tráº£ sá»‘ dĂ²ng Ä‘Ă£ xoĂ¡ Ä‘á»ƒ tháº¥y rĂµ nguá»“n sáº½ nhĂ¢n Ä‘Ă´i á»Ÿ Ä‘Ăºng chá»— nĂ o.
            var oldRows = await db.RptAbilitySupplyParts
                .Where(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.MonthReport == mr).ToListAsync();
            var deleted = oldRows.Count;
            if (deleted > 0) { db.RptAbilitySupplyParts.RemoveRange(oldRows); }
            var now = DateTime.Now;
            var who = (partnerUserCode ?? "system").Trim();
            var incoming = dto.Rows ?? new List<RptAbilitySupplyRowDto>();
            foreach (var r in incoming)
            {
                db.RptAbilitySupplyParts.Add(new RptAbilitySupplyPart
                {
                    OrgId = t.OrgId, DealerCode = dl, MonthReport = mr,
                    ROID = r.ROID, RONo = r.RONo, PlateNo = r.PlateNo, PartID = r.PartID, PartCode = r.PartCode,
                    VieName = r.VieName, Unit = r.Unit,
                    RequestQuantity = r.RequestQuantity, ResponseQuantity = r.ResponseQuantity, NotResponseQuantity = r.NotResponseQuantity,
                    StockOutTime = r.StockOutTime, CreateDTime = r.CreateDTime ?? now, CreateBy = r.CreateBy ?? who,
                    LogLUDTime = now, LogLUBy = who,
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                dealer = dl, monthReport = mr, deleted, inserted = incoming.Count,
                sourceInsertsWithoutDelete = "nguon: 1 cau insert into Rpt_AbilitySupplyParts, grep delete = 0 => chay lai job cung MonthReport la CONG DON, khong co cot lan chay de phan biet",
                sourceRegionSaysAllDealerButFiltersOne = "region // Call All Dealer nhung SQL co and t.DealerCode = @strDealerCode, va WS cung truyen tu ngoai vao",
                sourceHardcodesTestDealer = "and t.DealerCode not in (VN101) -- Dai ly idocNet Test: ma dai ly test dong cung trong SQL san xuat",
                sourceHasDeadVariable = "string strListShellCode = _strConfig_ListShellCode; xuat hien dung 1 lan (chinh dong khai bao) => bien chet, tu vung la",
                sourceSkipsDealerWriteAtMain = "if (!bIsWSMain) moi ghi handle thu ba => KHONG chen trung o WS Main (mau DUNG, xem #748)",
            });
        }).RequireAuthorization();

        app.MapGet("/api/report/part-supply-ability", async (AppDbContext db, ITenantContext t,
            string? periodMonth, string? dealer, string? partCode, string? respondType) =>
        {
            // Ká»³: máº·c Ä‘á»‹nh thĂ¡ng hiá»‡n táº¡i. Nguá»“n lá»c CreatedDate cá»§a Lá»†NH trong [Ä‘áº§u thĂ¡ng, cuá»‘i thĂ¡ng].
            var baseMonth = DateTime.TryParse((periodMonth ?? "") + "-01", out var pm) ? pm : new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
            var monthFrom = new DateTime(baseMonth.Year, baseMonth.Month, 1);
            var monthTo = monthFrom.AddMonths(1);
            var periodStr = monthFrom.ToString("yyyy-MM");
            var dl = !string.IsNullOrWhiteSpace(dealer) ? dealer!.Trim().ToUpperInvariant() : null;
            var pc = !string.IsNullOrWhiteSpace(partCode) ? partCode!.Trim().ToUpperInvariant() : null;

            // 1. Kiá»ƒm tra dá»¯ liá»‡u chá»¥p RptAbilitySupplyParts trÆ°á»›c (náº¿u cĂ³)
            var snapQuery = db.RptAbilitySupplyParts.Where(x => x.OrgId == t.OrgId && x.MonthReport == periodStr);
            if (dl != null) snapQuery = snapQuery.Where(x => x.DealerCode == dl);
            if (pc != null) snapQuery = snapQuery.Where(x => x.PartCode == pc);
            var snapshots = await snapQuery.AsNoTracking().ToListAsync();

            List<dynamic> byPart;
            int roQuantity;
            int roResponded;

            if (snapshots.Count > 0)
            {
                // TĂ­nh toĂ¡n tá»« dá»¯ liá»‡u snapshot Ä‘Ă£ chá»‘t
                var partGroups = snapshots.GroupBy(s => s.PartCode ?? "")
                    .Select(g =>
                    {
                        var req = g.Sum(x => x.RequestQuantity ?? 0m);
                        var resp = g.Sum(x => x.ResponseQuantity ?? 0m);
                        var notResp = g.Sum(x => x.NotResponseQuantity ?? 0m);
                        return (dynamic)new
                        {
                            partCode = g.Key,
                            requestQuantity = req,
                            responseQuantity = resp,
                            notResponseQuantity = notResp,
                            responseRateByPartCode = resp.ToString("0.##") + "/" + req.ToString("0.##"),
                            responded = notResp == 0m && req > 0m
                        };
                    }).OrderBy(x => x.partCode).ToList<dynamic>();
                byPart = partGroups;

                roQuantity = snapshots.Select(s => s.RONo).Where(r => !string.IsNullOrEmpty(r)).Distinct().Count();
                roResponded = snapshots.Where(s => (s.ResponseQuantity ?? 0m) > 0m).Select(s => s.RONo).Where(r => !string.IsNullOrEmpty(r)).Distinct().Count();
            }
            else
            {
                // 1. Lá»†NH trong ká»³ â€” BLACKLIST bá»‘n tráº¡ng thĂ¡i (Ä‘Ăºng nguá»“n: NOT IN).
                var excluded = new[] { "Wait4Part", "HasPart", "NotResponding", "Rejected" };
                var roQuery = db.RepairOrders.Where(r => r.OrgId == t.OrgId
                    && r.CreatedAt >= monthFrom && r.CreatedAt < monthTo
                    && !excluded.Contains(r.Status));
                if (dl != null) roQuery = roQuery.Where(r => r.DealerCode == dl);
                var ros = await roQuery.Select(r => new { r.Id, r.RONo }).ToListAsync();
                var roIds = ros.Select(x => x.Id).ToList();
                var roNos = ros.Select(x => x.RONo).ToList();

                // 2. Lá»‡nh xuáº¥t kho cá»§a cĂ¡c lá»‡nh Ä‘Ă³ â†’ báº£ng ná»‘i (#294) â†’ phiáº¿u xuáº¥t ÄĂƒ Káº¾T THĂC ("3").
                var orders = await db.SerStockOutOrders
                    .Where(o => o.OrgId == t.OrgId && o.RONo != null && roNos.Contains(o.RONo))
                    .Select(o => new { o.Id, o.RONo }).ToListAsync();
                var orderIds = orders.Select(o => o.Id).ToList();

                var links = await (from lk in db.SerStockOutOrderStockOuts
                                   join so in db.PartStockOuts on lk.StockOutId equals so.Id
                                   where lk.OrgId == t.OrgId && so.OrgId == t.OrgId
                                         && orderIds.Contains(lk.StockOutOrderId)
                                         && so.Status == "3"                       // TConst.Ser_Inv_StockOut.Finished
                                   select new { lk.StockOutOrderId, so.Id, so.StockOutNo, so.StockOutDate, so.StockOutDateTime })
                                  .AsNoTracking().ToListAsync();
                // Phiáº¿u Äáº I DIá»†N cá»§a má»—i lá»‡nh xuáº¥t: Äáº¦U TIĂN theo Sá» (chuá»—i) tÄƒng dáº§n â€” Ä‘Ăºng nguá»“n.
                var firstByOrder = links.GroupBy(x => x.StockOutOrderId)
                    .ToDictionary(g => g.Key, g => g.OrderBy(x => x.StockOutNo, StringComparer.Ordinal).First());

                // 3. DĂ²ng phá»¥ tĂ¹ng: cáº§n (theo lá»‡nh xuáº¥t) vs Ä‘Ă£ xuáº¥t (theo phiáº¿u Ä‘áº¡i diá»‡n).
                var needLines = await db.SerStockOutOrderLines
                    .Where(l => l.OrgId == t.OrgId && orderIds.Contains(l.OrderId)).AsNoTracking().ToListAsync();
                var doneStockOutIds = firstByOrder.Values.Select(v => v.Id).ToList();
                var doneLines = await db.PartStockOutLines
                    .Where(l => l.OrgId == t.OrgId && doneStockOutIds.Contains(l.StockOutId)).AsNoTracking().ToListAsync();

                if (pc != null)
                {
                    needLines = needLines.Where(l => l.PartCode == pc).ToList();
                    doneLines = doneLines.Where(l => l.PartCode == pc).ToList();
                }

                var needByPart = needLines.GroupBy(l => l.PartCode).ToDictionary(g => g.Key, g => g.Sum(x => x.OrderQuantity));
                // PartStockOutLine dung cot Quantity (khac SerStockOutOrderLine dung OrderQuantity).
                var doneByPart = doneLines.GroupBy(l => l.PartCode).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

                byPart = needByPart.Keys.Union(doneByPart.Keys).OrderBy(k => k).Select(part =>
                {
                    var need = needByPart.TryGetValue(part, out var n) ? n : 0m;
                    var done = doneByPart.TryGetValue(part, out var d) ? d : 0m;
                    var notResp = need - done > 0 ? need - done : 0m;
                    return (dynamic)new
                    {
                        partCode = part,
                        requestQuantity = need,
                        responseQuantity = done,
                        notResponseQuantity = notResp,
                        // â ï¸ CHUá»–I "Ä‘Ă£/cáº§n" Ä‘Ăºng nguá»“n, KHĂ”NG pháº£i pháº§n trÄƒm.
                        responseRateByPartCode = done.ToString("0.##") + "/" + need.ToString("0.##"),
                        responded = notResp == 0m && need > 0m
                    };
                }).ToList<dynamic>();

                // 4. Tá»‰ lá»‡ theo Lá»†NH: sá»‘ lá»‡nh cĂ³ phiáº¿u xuáº¥t Ä‘Ă£ káº¿t thĂºc / tá»•ng sá»‘ lá»‡nh trong ká»³.
                var respondedOrderIds = firstByOrder.Keys.ToHashSet();
                roResponded = orders.Where(o => respondedOrderIds.Contains(o.Id)).Select(o => o.RONo).Distinct().Count();
                roQuantity = ros.Count;
            }

            var totalReq = byPart.Sum(x => (decimal)x.requestQuantity);
            var totalResp = byPart.Sum(x => (decimal)x.responseQuantity);
            var rateByPart = totalResp.ToString("0.##") + "/" + totalReq.ToString("0.##");

            // Lá»c theo RespondType nguá»“n ("1" = ÄĂ¡p á»©ng, "0" = KhĂ´ng Ä‘Ă¡p á»©ng)
            var respList = byPart.Where(x => (decimal)x.notResponseQuantity == 0m && (decimal)x.requestQuantity > 0m).ToList();
            var notRespList = byPart.Where(x => (decimal)x.notResponseQuantity > 0m).ToList();

            IEnumerable<dynamic> filteredRows = byPart;
            if (respondType == "1" || respondType?.ToLowerInvariant() == "true")
            {
                filteredRows = respList;
            }
            else if (respondType == "0" || respondType?.ToLowerInvariant() == "false")
            {
                filteredRows = notRespList;
            }

            return Results.Ok(new
            {
                periodMonth = periodStr,
                dealer = dl,
                respondType,
                roQuantity,
                roResponseQuantity = roResponded,
                responseRateByRO = roResponded + "/" + roQuantity,
                requestQuantityTotal = totalReq,
                responseQuantityTotal = totalResp,
                responseRateByPartCode = rateByPart,
                count = filteredRows.Count(),
                responded = respList,
                notResponded = notRespList,
                rows = filteredRows,
                note = "Tá»‰ lá»‡ lĂ  CHUá»–I \"Ä‘Ă£/cáº§n\" Ä‘Ăºng nguá»“n, KHĂ”NG pháº£i %. Lá»c lá»‡nh lĂ  BLACKLIST (loáº¡i "
                     + "Wait4Part/HasPart/NotResponding/Rejected). Phiáº¿u xuáº¥t Ä‘áº¡i diá»‡n = Äáº¦U TIĂN theo Sá» (chuá»—i) tÄƒng dáº§n.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizCarSv.Inventory.Report.cs:7965-8051 (Rpt_AbilitySupplyParts) â€” tham sá»‘ respondType ('1' Ä‘Ă¡p á»©ng, '0' khĂ´ng Ä‘Ă¡p á»©ng) vĂ  cáº¥u trĂºc NotResponseQuantity hai táº§ng (thiáº¿u má»™t pháº§n + chÆ°a cĂ³ phiáº¿u xuáº¥t)."
            });
        }).RequireAuthorization();


        // #311 Báº£n CÅ¨ (tá»± cháº¿, gom ServicePartOO theo mĂ£ PT rá»“i ra %). GIá»® á»Ÿ route riĂªng Ä‘á»ƒ khĂ´ng vá»¡ client Ä‘ang
        //   dĂ¹ng, nhÆ°ng KHĂ”NG cĂ²n lĂ  "port 1:1" â€” con sá»‘ khĂ¡c háº³n nguá»“n.
        app.MapGet("/api/report/part-supply-ability-legacy", async (AppDbContext db, ITenantContext t) =>
        {
            // #383 Ä‘á»c Báº¢N CHUáº¨N Ser_Part_OO (PartBackorder): cáº§n = SoLuongNo, Ä‘Ă£ giao = SoLuongTra, cĂ²n má»Ÿ = SoLuongTra < SoLuongNo.
            var agg = (await db.PartBackorders.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.PartCode, x.SoLuongNo, x.SoLuongTra }).ToListAsync())
                .GroupBy(x => x.PartCode)
                .Select(g => new { partCode = g.Key, needed = g.Sum(x => x.SoLuongNo), fulfilled = g.Sum(x => x.SoLuongTra), orders = g.Count(), openOrders = g.Count(x => x.SoLuongTra < x.SoLuongNo) })
                .ToList();
            var rows = agg.Select(a => new { a.partCode, a.needed, a.fulfilled, backorder = a.needed - a.fulfilled, a.orders, a.openOrders,
                    fillRate = a.needed > 0 ? Math.Round(a.fulfilled / a.needed * 100, 1) : 100m })
                .OrderBy(r => r.fillRate).ThenByDescending(r => r.backorder).ToList();
            var totNeed = rows.Sum(r => r.needed); var totFill = rows.Sum(r => r.fulfilled);
            return Results.Ok(new { count = rows.Count, totalNeeded = totNeed, totalFulfilled = totFill,
                overallFillRate = totNeed > 0 ? Math.Round(totFill / totNeed * 100, 1) : 100m, rows });
        }).RequireAuthorization();


        // ===== KhĂ¡ch lĂ¢u khĂ´ng quay láº¡i (report tĂ¡i-dĂ¹ng RepairOrder â€” port 1:1 FrmReportCustomerNotBack, TCMotor) =====
        // Xe/khĂ¡ch cĂ³ láº§n vĂ o xÆ°á»Ÿng gáº§n nháº¥t cĂ¡ch Ä‘Ă¢y > N thĂ¡ng (máº·c Ä‘á»‹nh 6) â€” cáº§n chÄƒm sĂ³c kĂ©o vá».
        app.MapGet("/api/report/customer-notback", async (AppDbContext db, ITenantContext t, int? months) =>
        {
            var n = months is > 0 and <= 60 ? months.Value : 6;
            var cutoff = DateTime.Today.AddMonths(-n);
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.CheckInDate.HasValue)
                .Select(x => new { x.Vin, x.CusName, x.LicensePlate, x.CheckInDate }).ToListAsync();
            var rows = ros.GroupBy(x => new { vin = x.Vin ?? "", cus = x.CusName ?? "", plate = x.LicensePlate ?? "" })
                .Select(g => new { g.Key.vin, cusName = g.Key.cus, plateNo = g.Key.plate, visits = g.Count(), lastVisit = g.Max(x => x.CheckInDate!.Value) })
                .Where(r => r.lastVisit < cutoff)
                .OrderBy(r => r.lastVisit)
                .Select(r => new { r.vin, r.cusName, r.plateNo, r.visits, lastVisit = r.lastVisit.ToString("yyyy-MM-dd"), daysSince = (int)(DateTime.Today - r.lastVisit.Date).TotalDays })
                .ToList();
            return Results.Ok(new { months = n, count = rows.Count, rows });
        }).RequireAuthorization();


        // ===== Phá»¥ tĂ¹ng luĂ¢n chuyá»ƒn cháº­m (report tĂ¡i-dĂ¹ng ServicePart + ServiceStockOut â€” port 1:1 FrmRpt_SlowRotationParts, TCMotor) =====
        //
        // ===== đŸ”´đŸ”´ #681 Äá»ŒC NGUá»’N THáº¬T `Rpt_SlowRotationParts_WH` â€” PORT CÅ¨ ÄOĂN SAI HĂŒNH Dáº NG =====
        // Vá» bá»c `Inventory.Report.cs:10361-10482` (md5 `04ab2e11`) â†’ thĂ¢n tháº­t **`Rpt_SlowRotationParts_WH**X**`**
        // (`:10483-10651`, md5 `5b74b6ed`) â€” **cáº£ hai KHá»P** mĂ¡y 150. WS `WSCarSv.asmx.cs:38442` gá»i vá» bá»c.
        // â ï¸ **Lá»–I PHÆ¯Æ NG PHĂP Cá»¦A TĂ”I, ÄĂƒ Sá»¬A**: cĂ¡c lÆ°á»£t trÆ°á»›c tĂ´i cáº¯t vĂ¹ng hĂ m báº±ng `awk /public DataSet /`.
        //   ThĂ¢n tháº­t á»Ÿ Ä‘Ă¢y khai `**private void** â€¦WHX(` â‡’ ranh giá»›i **khĂ´ng khá»›p** â‡’ vĂ¹ng trĂ­ch **nuá»‘t luĂ´n hĂ m sau**
        //   vĂ  md5 tĂ­nh trĂªn **artefact sai**. Nay cáº¯t báº±ng ranh giá»›i **má»i kiá»ƒu khai bĂ¡o** (`public|private|protected|
        //   internal` + `void|DataSet|â€¦`). ÄĂ¢y lĂ  láº§n thá»© hai má»™t giáº£ Ä‘á»‹nh vá» **chá»— Ä‘áº·t code** lĂ m há»ng phĂ©p Ä‘o (láº§n Ä‘áº§u:
        //   máº«u sá»‘ hĂ m `_WH` á»Ÿ #676).
        //
        // đŸ”´ **HĂŒNH Dáº NG THáº¬T KHĂC Háº²N PORT CÅ¨**: nguá»“n **khĂ´ng** Ä‘áº¿m "sá»‘ lÆ°á»£ng xuáº¥t trong N thĂ¡ng". NĂ³ dá»±ng
        //   `StockInDate = (select top 1 f.StockInDate â€¦ order by f.StockInDate desc)` vĂ  `StockOutDate` tÆ°Æ¡ng tá»±, rá»“i
        //   `TransactionDate = CASE WHEN ISNULL(StockOutDate,0) > ISNULL(StockInDate,0) THEN StockOutDate WHEN < THEN`
        //   `StockInDate ELSE StockOutDate END` vĂ  `RotaionTime = DATEDIFF(day, TransactionDate, GETDATE())`
        //   â‡’ tiĂªu chĂ­ lĂ  **"bao nhiĂªu ngĂ y ká»ƒ tá»« láº§n Ä‘á»™ng vĂ o kho Gáº¦N NHáº¤T"**, lá»c theo **khoáº£ng ngĂ y giao dá»‹ch** vĂ 
        //     **khoáº£ng sá»‘ ngĂ y tá»“n**, **khĂ´ng** theo tá»‰ lá»‡ xuáº¥t/tá»“n. Port cÅ© Ä‘oĂ¡n `soldInPeriod < stock*0.1` â€” **sai
        //     tiĂªu chĂ­**. Nay viáº¿t láº¡i theo nguá»“n, giá»¯ tham sá»‘ `months` cÅ© lĂ m Ä‘Æ°á»ng lĂ¹i.
        // đŸ”´đŸ”´ **PHá»¤ TĂ™NG CHÆ¯A Tá»ªNG NHáº¬P LáºªN XUáº¤T â€” Äá»I TÆ¯á»¢NG "CHáº¬M" NHáº¤T â€” BIáº¾N Máº¤T KHI Äáº¶T NGÆ¯á» NG**: cáº£ hai ngĂ y NULL
        //   â‡’ nhĂ¡nh `ELSE t.StockOutDate` â‡’ `TransactionDate` **NULL** â‡’ `DATEDIFF(day, NULL, GETDATE())` **NULL**
        //   â‡’ `RotaionTime` NULL â‡’ bá»™ lá»c `(@strRotationTimeValueFrom = '' or t.RotaionTime >= @â€¦)` **loáº¡i sáº¡ch** ngay
        //     khi ngÆ°á»i dĂ¹ng gĂµ ngÆ°á»¡ng. Bá» trá»‘ng ngÆ°á»¡ng thĂ¬ láº¡i hiá»‡n. â‡’ BĂ¡o cĂ¡o **Ä‘áº£o káº¿t quáº£ theo má»™t Ă´ lá»c**.
        // đŸ”´ **`ISNULL(t.StockOutDate, 0)`** â€” so `datetime` vá»›i **`0`**; SQL Server Ă©p `0` thĂ nh **`1900-01-01`**.
        //   Cháº¡y Ä‘Æ°á»£c vĂ  vá» ngá»¯ nghÄ©a cÅ©ng há»£p lĂ½ ("chÆ°a tá»«ng" = ráº¥t cÅ©), nhÆ°ng lĂ  phĂ©p Ă©p ngáº§m, khĂ´ng pháº£i Ă½ Ä‘á»‹nh rĂµ.
        // đŸ”´ **Cá»˜T RĂC THĂ€NH Há»¢P Äá»’NG API**: cĂ¢u cuá»‘i lĂ  `select null tbl_Rpt_SlowRotationParts, * from #tbl_â€¦` â€” cá»™t Ä‘áº§u
        //   tĂªn `tbl_Rpt_SlowRotationParts`, giĂ¡ trá»‹ luĂ´n **NULL**, vá»‘n lĂ  dáº¥u phĂ¢n cĂ¡ch khi debug. CĂ¡c cĂ¢u `--select null
        //   tbl_â€¦` khĂ¡c **Ä‘á»u bá»‹ comment**; **chá»‰ cĂ¢u cuá»‘i cĂ²n sá»‘ng** â‡’ client nháº­n thĂªm má»™t cá»™t rĂ¡c cá»‘ Ä‘á»‹nh.
        // đŸ”´ **`StandardizeParam` = `Trim().**ToUpper()**`** (`TERP.Utils/Utils.cs:222`) Ă¡p cho `strPartCode` **vĂ **
        //   `strVieName` â‡’ tĂªn tiáº¿ng Viá»‡t bá»‹ **Ă©p HOA** rá»“i so `=` chĂ­nh xĂ¡c vá»›i `t.VieName`.
        //   â ï¸ CĂ³ há»ng hay khĂ´ng **phá»¥ thuá»™c collation cá»§a DB** (CI thĂ¬ vĂ´ háº¡i) â‡’ **khĂ´ng káº¿t luáº­n**, ghi lĂ  rá»§i ro cáº§n Ä‘o.
        // âª **DÆ¯Æ NG TĂNH â€” HĂ€M NĂ€Y THAM Sá» HOĂ ÄĂNG**, hiáº¿m trong há»‡: **7** tham sá»‘ (`@strDealerCode`, `@strPartCode`,
        //   `@strVieName`, `@strTradingDateFrom/To`, `@strRotationTimeValueFrom/To`) Ä‘i qua `ExecQuery(sql, "@x", valâ€¦)`
        //   thĂ nh **SqlParameter tháº­t**; chá»‰ `@strIsActive` (háº±ng ná»™i bá»™, `TConst.Flag.Active` = **"1"**) vĂ  hai template
        //   `zzB_â€¦_zzE` Ä‘Æ°á»£c `Replace`. â‡’ **KhĂ´ng cĂ³ bá» máº·t tiĂªm SQL** â€” Ä‘á»‘i láº­p háº³n #672/#673/#679.
        //   âª CÅ©ng **khĂ´ng** dĂ­nh báº«y `[BAKE-PARAM-MIX]`: `@strIsActive` khĂ´ng pháº£i tiá»n tá»‘ cá»§a tham sá»‘ runtime nĂ o.
        // âª **Ă‚M TĂNH â€” `select top 1 â€¦ order by` á»Ÿ Ä‘Ă¢y Há»¢P Lá»†**: náº±m trong **subquery tÆ°Æ¡ng quan**, khĂ´ng pháº£i
        //   `SELECT â€¦ INTO` â‡’ `ORDER BY` **cĂ³ hiá»‡u lá»±c** (khĂ¡c #679).
        app.MapGet("/api/report/slow-rotation-parts", async (AppDbContext db, ITenantContext t, int? months,
            DateTime? tradingDateFrom, DateTime? tradingDateTo, int? rotationFrom, int? rotationTo) =>
        {
            var n = months is > 0 and <= 36 ? months.Value : 6;
            var cutoff = DateTime.Today.AddMonths(-n);
            var outIds = db.PartStockOuts.Where(o => o.OrgId == t.OrgId && o.Status == "3" && o.StockOutDate >= cutoff).Select(o => o.Id);
            var outByPart = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && outIds.Contains(l.StockOutId))
                .GroupBy(l => l.PartCode).Select(g => new { partCode = g.Key, qty = g.Sum(x => x.Quantity) }).ToListAsync();
            var outMap = outByPart.ToDictionary(x => x.partCode, x => x.qty);
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1" && p.Quantity > 0)
                .Select(p => new { p.PartCode, p.PartName, p.Unit, p.Quantity, p.Cost }).ToListAsync();
            var rows = parts.Select(p => {
                var outQ = outMap.TryGetValue(p.PartCode, out var v) ? v : 0m;
                return new { p.PartCode, p.PartName, p.Unit, stock = p.Quantity, soldInPeriod = outQ, stockValue = p.Quantity * p.Cost };
            }).Where(r => r.soldInPeriod == 0 || r.soldInPeriod < r.stock * 0.1m)  // xuáº¥t < 10% tá»“n hoáº·c khĂ´ng xuáº¥t
              .OrderByDescending(r => r.stockValue).ToList();

            // ===== #681: hĂ¬nh dáº¡ng THáº¬T cá»§a nguá»“n â€” ngĂ y Ä‘á»™ng kho gáº§n nháº¥t vĂ  sá»‘ ngĂ y ká»ƒ tá»« Ä‘Ă³ =====
            var lastIn = (await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId)
                    .Join(db.ServiceStockIns.Where(h => h.OrgId == t.OrgId), l => l.ServiceStockInId, h => h.Id,
                          (l, h) => new { l.PartCode, h.StockInDate })
                    .Where(x => x.StockInDate != null).AsNoTracking().ToListAsync())
                .GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.Max(x => x.StockInDate));
            var lastOut = (await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId)
                    .Join(db.ServiceStockOuts.Where(h => h.OrgId == t.OrgId), l => l.ServiceStockOutId, h => h.Id,
                          (l, h) => new { l.PartCode, h.StockOutDate })
                    .Where(x => x.StockOutDate != null).AsNoTracking().ToListAsync())
                .GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.Max(x => x.StockOutDate));

            var today = DateTime.Today;
            var rotationRows = parts.Select(p =>
            {
                lastIn.TryGetValue(p.PartCode, out var din);
                lastOut.TryGetValue(p.PartCode, out var dout);
                // Nguá»“n: CASE > / < / ELSE StockOutDate â‡’ hai NULL cho ra NULL.
                DateTime? tran = (dout, din) switch
                {
                    (null, null) => null,
                    (not null, null) => dout,
                    (null, not null) => din,
                    _ => dout > din ? dout : (dout < din ? din : dout),
                };
                int? rotation = tran is null ? null : (int)(today - tran.Value.Date).TotalDays;
                return new { p.PartCode, p.PartName, p.Unit, stock = p.Quantity, lastInDate = din,
                             lastOutDate = dout, transactionDate = tran, rotationTime = rotation,
                             stockValue = p.Quantity * p.Cost };
            })
            .Where(r => tradingDateFrom is null || (r.transactionDate is not null && r.transactionDate >= tradingDateFrom))
            .Where(r => tradingDateTo is null || (r.transactionDate is not null && r.transactionDate <= tradingDateTo))
            .Where(r => rotationFrom is null || (r.rotationTime is not null && r.rotationTime >= rotationFrom))
            .Where(r => rotationTo is null || (r.rotationTime is not null && r.rotationTime <= rotationTo))
            .OrderByDescending(r => r.rotationTime ?? int.MaxValue).ToList();

            var neverMoved = parts.Count(p => !lastIn.ContainsKey(p.PartCode) && !lastOut.ContainsKey(p.PartCode));

            return Results.Ok(new { months = n, count = rows.Count, tiedUpValue = rows.Sum(r => r.stockValue), rows,
                rotationRows, rotationCount = rotationRows.Count,
                // ===== #681 =====
                sourceShapeIsDaysSinceLastMovement = "HINH DANG THAT KHAC HAN PORT CU: nguon KHONG dem so luong xuat trong N thang. No dung StockInDate = (select top 1 f.StockInDate â€¦ order by f.StockInDate desc) va StockOutDate tuong tu, roi TransactionDate = CASE WHEN ISNULL(StockOutDate,0) > ISNULL(StockInDate,0) THEN StockOutDate WHEN < THEN StockInDate ELSE StockOutDate END, va RotaionTime = DATEDIFF(day, TransactionDate, GETDATE()) => tieu chi la BAO NHIEU NGAY KE TU LAN DONG VAO KHO GAN NHAT, loc theo khoang ngay giao dich va khoang so ngay ton, KHONG theo ti le xuat/ton. Port cu doan soldInPeriod < stock*0.1 la SAI TIEU CHI; nay viet lai theo nguon, giu tham so months cu lam duong lui",
                neverMovedPartsVanishWhenThresholdSet = "PHU TUNG CHUA TUNG NHAP LAN XUAT â€” DOI TUONG CHAM NHAT â€” BIEN MAT KHI DAT NGUONG: ca hai ngay NULL => nhanh ELSE t.StockOutDate => TransactionDate NULL => DATEDIFF(day, NULL, GETDATE()) NULL => RotaionTime NULL => bo loc (@strRotationTimeValueFrom = '' or t.RotaionTime >= @â€¦) LOAI SACH ngay khi nguoi dung go nguong; bo trong nguong thi lai hien => bao cao DAO KET QUA THEO MOT O LOC",
                neverMovedPartCount = neverMoved,
                isnullDatetimeComparedToZero = "ISNULL(t.StockOutDate, 0) â€” so datetime voi 0; SQL Server ep 0 thanh 1900-01-01. Chay duoc va ngu nghia cung hop ly (chua tung = rat cu) nhung la phep ep NGAM",
                junkNullColumnBecameApiContract = "cau cuoi la select null tbl_Rpt_SlowRotationParts, * from #tbl_â€¦ â€” cot dau ten tbl_Rpt_SlowRotationParts, gia tri luon NULL, von la dau phan cach khi debug. Cac cau --select null tbl_â€¦ khac DEU BI COMMENT; CHI cau cuoi con song => client nhan them mot cot rac co dinh",
                standardizeParamUppercasesVietnameseName = "StandardizeParam = Trim().ToUpper() (TERP.Utils/Utils.cs:222) ap cho strPartCode VA strVieName => ten tieng Viet bi EP HOA roi so = chinh xac voi t.VieName. Co hong hay khong PHU THUOC COLLATION cua DB (CI thi vo hai) => KHONG ket luan, ghi la rui ro can do",
                positiveThisFunctionParameterisesProperly = "DUONG TINH hiem trong he: 7 tham so (@strDealerCode, @strPartCode, @strVieName, @strTradingDateFrom/To, @strRotationTimeValueFrom/To) di qua ExecQuery(sql, @x, valâ€¦) thanh SqlParameter THAT; chi @strIsActive (hang noi bo TConst.Flag.Active = 1) va hai template zzB_â€¦_zzE duoc Replace => KHONG co be mat tiem SQL, doi lap han #672/#673/#679. Cung KHONG dinh bay [BAKE-PARAM-MIX]: @strIsActive khong phai tien to cua tham so runtime nao",
                negativeTop1OrderByIsValidHere = "AM TINH: select top 1 â€¦ order by o day HOP LE vi nam trong SUBQUERY TUONG QUAN, khong phai SELECT â€¦ INTO => ORDER BY co hieu luc (khac #679)",
                wrapperCallsPrivateVoidX = "vo boc Rpt_SlowRotationParts_WH (Inventory.Report.cs:10361-10482, md5 04ab2e11) goi than that Rpt_SlowRotationParts_WHX (:10483-10651, md5 5b74b6ed), ca hai KHOP may 150. LOI PHUONG PHAP DA SUA: cac luot truoc toi cat vung ham bang awk /public DataSet /; than that khai private void â€¦WHX( nen ranh gioi KHONG khop => vung trich NUOT LUON ham sau va md5 tinh tren ARTEFACT SAI. Nay cat bang ranh gioi MOI KIEU KHAI BAO",
            });
        }).RequireAuthorization();


        // ===== Xe cĂ²n háº¡n báº£o hĂ nh (report tĂ¡i-dĂ¹ng ServiceCar â€” port 1:1 FrmTK_XeConHanBaoHanh, TCMotor) =====
        app.MapGet("/api/report/cars-under-warranty", async (AppDbContext db, ITenantContext t, int? soonDays) =>
        {
            var soon = soonDays is > 0 and <= 365 ? soonDays.Value : 30;
            var today = DateTime.Today;
            var cars = await db.ServiceCars.Where(v => v.OrgId == t.OrgId && v.WarrantyDate.HasValue && v.WarrantyDate.Value >= today)
                .Select(v => new { v.FrameNo, v.PlateNo, v.ModelCode, v.CusName, v.WarrantyDate }).ToListAsync();
            var rows = cars.Select(v => new { v.FrameNo, v.PlateNo, v.ModelCode, v.CusName,
                    warrantyDate = v.WarrantyDate!.Value.ToString("yyyy-MM-dd"), daysLeft = (int)(v.WarrantyDate.Value.Date - today).TotalDays })
                .OrderBy(v => v.daysLeft).ToList();
            return Results.Ok(new { count = rows.Count, expiringSoon = rows.Count(r => r.daysLeft <= soon), soonDays = soon, rows });
        }).RequireAuthorization();


        // ===== Báº£ng theo dĂµi tiáº¿n Ä‘á»™ sá»­a chá»¯a (report tĂ¡i-dĂ¹ng RepairOrder â€” port 1:1 FrmDealerHistoryShareMng/Display, TCMotor) =====
        // Danh sĂ¡ch RO theo tráº¡ng thĂ¡i tiáº¿n Ä‘á»™ + Ä‘áº¿m theo tá»«ng tráº¡ng thĂ¡i (báº£ng Ä‘iá»u hĂ nh xÆ°á»Ÿng).
        app.MapGet("/api/report/ro-status-board", async (AppDbContext db, ITenantContext t, string? status, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            if (fromDate.HasValue) q = q.Where(x => x.CheckInDate.HasValue && x.CheckInDate.Value.Date >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.CheckInDate.HasValue && x.CheckInDate.Value.Date <= toDate.Value.Date);
            var rows = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.RONo, x.LicensePlate, x.Vin, x.CusName, x.CusRequest, x.Status, x.CusWaiting,
                checkInDate = x.CheckInDate.HasValue ? x.CheckInDate.Value.ToString("yyyy-MM-dd") : "",
                planedDelivery = x.PlanedDeliveryDate.HasValue ? x.PlanedDeliveryDate.Value.ToString("yyyy-MM-dd") : ""
            }).ToListAsync();
            // Äáº¿m theo má»i tráº¡ng thĂ¡i trong pháº¡m vi ngĂ y (khĂ´ng phá»¥ thuá»™c filter status).
            var qAll = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) qAll = qAll.Where(x => x.CheckInDate.HasValue && x.CheckInDate.Value.Date >= fromDate.Value.Date);
            if (toDate.HasValue) qAll = qAll.Where(x => x.CheckInDate.HasValue && x.CheckInDate.Value.Date <= toDate.Value.Date);
            var byStatus = await qAll.GroupBy(x => x.Status).Select(g => new { status = g.Key, count = g.Count() }).ToListAsync();
            return Results.Ok(new { count = rows.Count, byStatus, rows });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o Ä‘áº¿m lÆ°á»£t khĂ¡ch dá»‹ch vá»¥ (report tĂ¡i-dĂ¹ng RepairOrder â€” port 1:1 FrmReportCountCus/_OnlyHTC/_ToHTC, TCMotor) =====
        // Äáº¿m sá»‘ lÆ°á»£t vĂ o xÆ°á»Ÿng (RO) theo tá»«ng xe/khĂ¡ch; phĂ¢n loáº¡i khĂ¡ch má»›i (1 lÆ°á»£t) vs quay láº¡i (>1 lÆ°á»£t); lá»c khoáº£ng ngĂ y check-in.
        app.MapGet("/api/report/customer-visits", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, string? kind) =>
        {
            var q = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) q = q.Where(x => x.CheckInDate.HasValue && x.CheckInDate.Value.Date >= fromDate.Value.Date);
            if (toDate.HasValue) q = q.Where(x => x.CheckInDate.HasValue && x.CheckInDate.Value.Date <= toDate.Value.Date);
            var ros = await q.Select(x => new { x.Vin, x.CusName, x.CheckInDate }).ToListAsync();
            var grouped = ros.GroupBy(x => new { vin = x.Vin ?? "", cus = x.CusName ?? "" }).Select(g => new
            {
                vin = g.Key.vin, cusName = g.Key.cus, visits = g.Count(),
                lastVisit = g.Max(x => x.CheckInDate).HasValue ? g.Max(x => x.CheckInDate)!.Value.ToString("yyyy-MM-dd") : ""
            }).ToList();
            // kind: new (1 lÆ°á»£t) | returning (>1 lÆ°á»£t) | all
            var k = (kind ?? "all").Trim().ToLowerInvariant();
            var rows = (k == "new" ? grouped.Where(r => r.visits == 1)
                     : k == "returning" ? grouped.Where(r => r.visits > 1)
                     : grouped).OrderByDescending(r => r.visits).ToList();
            return Results.Ok(new
            {
                totalCustomers = grouped.Count, totalVisits = grouped.Sum(r => r.visits),
                newCustomers = grouped.Count(r => r.visits == 1), returningCustomers = grouped.Count(r => r.visits > 1),
                count = rows.Count, rows
            });
        }).RequireAuthorization();


        // ===== NgĂ y Ä‘Äƒng kĂ½ báº£o hĂ nh theo VIN (ServiceCar.WarrantyRegistrationDate â€” port 1:1 FrmHTCSearch/UpdateWarrantyRegistrationDate, TCMotor) =====
        // TĂ¬m xe + ngĂ y Ä‘Äƒng kĂ½ BH (lá»c frame/biá»ƒn sá»‘; onlyMissing=true chá»‰ xe chÆ°a cĂ³ ngĂ y ÄK).
        // ===== đŸ”´ #425 TĂŒM KHĂCH + XE CĂ“ PHĂ‚N TRANG (`SerCustomerCarGetPagingHTC`) â€” **Bá»N TĂN cho Má»˜T chuá»—i gá»i**
        //        vĂ  má»™t lÆ°á»£t kiá»ƒm cho ra **káº¿t quáº£ Ă‚M TĂNH** Ä‘Ă¡ng ghi =====
        // TRACE Ä‘áº§y Ä‘á»§ (Ä‘á»c thĂ¢n tá»«ng táº§ng, lá»‡ #400 â€” má»—i táº§ng Ä‘á»•i tĂªn má»™t láº§n):
        //   form `FrmHTCSearchWarrantyRegistrationDate`
        //     â†’ service `SerCustomerCarGetPagingHTC`   (`SerCarHTCUpdateWarrantyDateService.cs:102`)
        //     â†’ WS      `Ser_CustomerCar_Get`          (`WSCarSv.asmx.cs:6656`)
        //     â†’ biz     `Ser_CustomerCar_Get20220626`  (`BizCarSv.Customer.cs:1257` â€” chá»‰ lĂ  Vá» Bá»ŒC)
        //     â†’ thĂ¢n    `Ser_CustomerCar_GetX`         (`:1517` â€” nÆ¡i cĂ³ SQL tháº­t)
        //   â‡’ **Bá»‘n tĂªn khĂ¡c nhau cho má»™t chuá»—i gá»i.** Grep theo báº¥t ká»³ tĂªn nĂ o cÅ©ng chá»‰ tháº¥y má»™t máº¯t xĂ­ch.
        //
        // đŸ“Œ **Káº¾T QUáº¢ Ă‚M TĂNH, Ä‘Ă£ kiá»ƒm chá»© khĂ´ng Ä‘oĂ¡n** â€” hai chá»— trĂ´ng giá»‘ng báº«y Ä‘Ă£ gáº·p nhÆ°ng **KHĂ”NG pháº£i báº«y**:
        //   1. Táº§ng service bá»c `"%" + x + "%"` **KHĂ”NG kĂ¨m chá»¯ `like`** (khĂ¡c cĂ¡c service khĂ¡c dá»±ng `"like %x%"`).
        //      Theo lá»‡ #410 thĂ¬ giĂ¡ trá»‹ tráº§n vĂ o `BuildClause` sáº½ **cháº¿t cĂ¢m**. NhÆ°ng á»Ÿ Ä‘Ă¢y biz dĂ¹ng
        //      `BuildClauseConditionSingle("and", cá»™t, **"like"**, @param, giĂ¡ trá»‹, â€¦)` â€” **toĂ¡n tá»­ do BIZ cáº¥p riĂªng**,
        //      khĂ´ng Ä‘á»c tá»« chuá»—i â‡’ bá»™ lá»c **CHáº Y ÄĂNG**. Láº¡i má»™t xĂ¡c nháº­n: vá»‹ trĂ­ toĂ¡n tá»­ khĂ´ng cĂ³ quy luáº­t (#409).
        //   2. Sá»‘ Ä‘iá»‡n thoáº¡i lá»c trĂªn **HAI cá»™t** `t.Tel` vĂ  `t.Mobile`, cáº£ hai má»‡nh Ä‘á» Ä‘á»u mang tiá»n tá»‘ `and`.
        //      Náº¿u ghĂ©p tháº³ng thĂ¬ pháº£i khá»›p Cáº¢ HAI â‡’ gáº§n nhÆ° khĂ´ng ra káº¿t quáº£. NhÆ°ng SQL bá»c chĂºng thĂ nh
        //      `and ( ((1=1) <Tel>) OR ((1=1) <Mobile>) )` â‡’ **Ä‘Ăºng Ă½ OR**. KhĂ´ng pháº£i lá»—i.
        //   â‡’ Ghi láº¡i cáº£ hai Ä‘á»ƒ láº§n sau khá»i 'phĂ¡t hiá»‡n' láº¡i cĂ¹ng má»™t thá»© Ä‘Ă£ kiá»ƒm.
        //
        // đŸ”´ **Báº¤T Äá»I Xá»¨NG TOĂN Tá»¬**: `CusName` Â· `Address` Â· `PlateNo` Â· `FrameNo` Â· `EngineNo` dĂ¹ng `like`;
        //   cĂ²n `TradeMarkCode` vĂ  `ModelId` dĂ¹ng **`=` (khá»›p CHĂNH XĂC)**. NgÆ°á»i dĂ¹ng gĂµ má»™t pháº§n mĂ£ hĂ£ng/mĂ£
        //   dĂ²ng xe sáº½ **khĂ´ng ra gĂ¬**, trong khi má»i Ă´ khĂ¡c trĂªn cĂ¹ng form Ä‘á»u tĂ¬m gáº§n Ä‘Ăºng.
        // â ï¸ **KHE Há» NHáº¬T KĂ**: danh sĂ¡ch tham sá»‘ ghi log lá»—i (`alParamsCoupleError`) cá»§a cáº£ `Get20220626` láº«n
        //   `GetX` liá»‡t kĂª CusName/Address/PlateNo/FrameNo/EngineNo/TradeMark/ModelId nhÆ°ng **Bá» SĂ“T `strPhonePattern`**
        //   â‡’ khi hĂ m nĂ©m lá»—i, nháº­t kĂ½ **khĂ´ng ghi láº¡i ngÆ°á»i dĂ¹ng Ä‘Ă£ tĂ¬m sá»‘ Ä‘iá»‡n thoáº¡i nĂ o**.
        // â ï¸ PhĂ¢n trang theo `Row_Number() over (order by t.CusName asc)`; cĂ³ **má»™t báº£n dĂ²ng Ä‘Ă³ bá»‹ comment**
        //   á»Ÿ khá»‘i trĂªn, báº£n ACTIVE náº±m á»Ÿ khá»‘i dÆ°á»›i â€” port dĂ²ng active.
        // â ï¸ BiĂªn trang: `@MyRowIdx_Start = start + 1` (chĂº thĂ­ch nguá»“n: *C# Ä‘áº¿m tá»« 0, SQL Ä‘áº¿m tá»« 1*),
        //   `@MyRowIdx_End = start + count` â‡’ **bao gá»“m cáº£ hai Ä‘áº§u**.
        app.MapGet("/api/servicecars/search-paging", async (AppDbContext db, ITenantContext t,
            string? cusId, string? dealer, string? cusName, string? address, string? phone,
            string? plateNo, string? frameNo, string? engineNo, string? tradeMark, string? modelId,
            int? page, int? pageSize) =>
        {
            var size = pageSize is > 0 ? pageSize!.Value : 30;
            var cur = page is > 0 ? page!.Value : 1;
            var start = (cur - 1) * size;

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var custs = (await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => c.CusCode).ToDictionary(g => g.Key, g => g.First());

            bool Like(string? v, string? pat) => string.IsNullOrWhiteSpace(pat)
                || (v ?? "").Contains(pat!.Trim(), StringComparison.OrdinalIgnoreCase);

            var joined = cars.Select(c =>
            {
                custs.TryGetValue(c.CusID ?? "", out var cu);
                return new { Car = c, Cus = cu };
            })
            .Where(x => string.IsNullOrWhiteSpace(cusId) || x.Car.CusID == cusId)
            .Where(x => string.IsNullOrWhiteSpace(dealer) || x.Car.DealerCode == dealer)
            .Where(x => Like(x.Cus?.CusName, cusName))
            .Where(x => Like(x.Cus?.Address, address))
            .Where(x => Like(x.Car.PlateNo, plateNo))
            .Where(x => Like(x.Car.FrameNo, frameNo))
            .Where(x => Like(x.Car.EngineNo, engineNo))
            // đŸ”´ Hai cá»™t nĂ y nguá»“n dĂ¹ng "=" chá»© KHĂ”NG pháº£i like.
            .Where(x => string.IsNullOrWhiteSpace(tradeMark) || x.Car.TradeMark == tradeMark)
            .Where(x => string.IsNullOrWhiteSpace(modelId) || x.Car.ModelCode == modelId)
            // Äiá»‡n thoáº¡i: Tel HOáº¶C Mobile (nguá»“n bá»c hai má»‡nh Ä‘á» trong má»™t khá»‘i OR).
            .Where(x => string.IsNullOrWhiteSpace(phone)
                     || Like(x.Cus?.Tel, phone) || Like(x.Cus?.Mobile, phone))
            // Row_Number() over (order by t.CusName asc)
            .OrderBy(x => x.Cus?.CusName ?? "")
            .ToList();

            var total = joined.Count;
            var rows = joined.Skip(start).Take(size).Select(x => new
            {
                cusId = x.Car.CusID, cusName = x.Cus?.CusName, address = x.Cus?.Address,
                tel = x.Cus?.Tel, mobile = x.Cus?.Mobile,
                plateNo = x.Car.PlateNo, frameNo = x.Car.FrameNo, engineNo = x.Car.EngineNo,
                tradeMark = x.Car.TradeMark, modelCode = x.Car.ModelCode,
                dealerCode = x.Car.DealerCode,
                warrantyRegistrationDate = x.Car.WarrantyRegistrationDate,
                dateBuyCar = x.Car.DateBuyCar,
            }).ToList();

            return Results.Ok(new
            {
                count = rows.Count, total, page = cur, pageSize = size,
                rowIdxStart = start + 1, rowIdxEnd = start + size,
                fourNamesNote = "Má»™t chuá»—i gá»i, Bá»N tĂªn: SerCustomerCarGetPagingHTC (service) â†’ Ser_CustomerCar_Get "
                    + "(WS) â†’ Ser_CustomerCar_Get20220626 (biz, chá»‰ lĂ  vá» bá»c) â†’ Ser_CustomerCar_GetX (SQL tháº­t). "
                    + "Grep theo báº¥t ká»³ tĂªn nĂ o cÅ©ng chá»‰ tháº¥y má»™t máº¯t xĂ­ch.",
                verifiedNotABugNote = "ÄĂ£ KIá»‚M hai chá»— trĂ´ng giá»‘ng báº«y nhÆ°ng KHĂ”NG pháº£i: (1) service bá»c %x% khĂ´ng "
                    + "kĂ¨m chá»¯ like, nhÆ°ng biz cáº¥p toĂ¡n tá»­ riĂªng qua BuildClauseConditionSingle nĂªn bá»™ lá»c CHáº Y; "
                    + "(2) Tel vĂ  Mobile tuy cĂ¹ng tiá»n tá»‘ 'and' nhÆ°ng SQL bá»c chĂºng trong má»™t khá»‘i OR nĂªn Ä‘Ăºng Ă½.",
                operatorAsymmetryNote = "CusName/Address/PlateNo/FrameNo/EngineNo dĂ¹ng LIKE, cĂ²n TradeMarkCode vĂ  "
                    + "ModelId dĂ¹ng '=' (khá»›p CHĂNH XĂC) â‡’ gĂµ má»™t pháº§n mĂ£ hĂ£ng hoáº·c mĂ£ dĂ²ng xe sáº½ khĂ´ng ra gĂ¬, "
                    + "trong khi má»i Ă´ khĂ¡c trĂªn cĂ¹ng form Ä‘á»u tĂ¬m gáº§n Ä‘Ăºng.",
                logGapNote = "Danh sĂ¡ch tham sá»‘ ghi log lá»—i cá»§a cáº£ Get20220626 láº«n GetX Bá» SĂ“T strPhonePattern â‡’ "
                    + "khi hĂ m nĂ©m lá»—i, nháº­t kĂ½ khĂ´ng ghi ngÆ°á»i dĂ¹ng Ä‘Ă£ tĂ¬m sá»‘ Ä‘iá»‡n thoáº¡i nĂ o.",
                // ===== #426 Äá»I CHIáº¾U TWIN Ser_CustomerCar_Get_WH (WH.cs:31401-31777) =====
                // Báº£n _WH KHĂ”NG gá»i láº¡i GetX mĂ  CHĂ‰P TOĂ€N Bá»˜ SQL vĂ o thĂ¢n mĂ¬nh (352 vs 361 dĂ²ng).
                // Äáº¿m chuá»—i: BuildClauseConditionSingle 9=9 Â· like 7=7 Â· t.Tel 2=2 Â· t.Mobile 2=2 Â·
                //   car.TradeMarkCode 2=2 Â· car.ModelId 1=1 Â· MyRowIdx_Start 2=2 Â· rt.status FNS 1=1.
                // â‡’ KHĂ”NG cĂ³ lá»‡ch nghiá»‡p vá»¥. KhĂ¡c biá»‡t lĂ  CĂCH TĂNH, khĂ´ng pháº£i Káº¾T QUáº¢:
                //   Â· báº£n Main gom sáºµn vĂ o hai báº£ng táº¡m (#tbl_customer_tmp_CheckInDate/_CheckInCount) rá»“i ná»‘i;
                //   Â· báº£n _WH dĂ¹ng HAI TRUY Váº¤N CON TÆ¯Æ NG QUAN cháº¡y Láº I CHO Tá»ªNG DĂ’NG káº¿t quáº£.
                //   CĂ¹ng sá»‘ liá»‡u, nhÆ°ng chi phĂ­ khĂ¡c háº³n khi táº­p káº¿t quáº£ lá»›n â€” lá»‡ch HIá»†U NÄ‚NG, khĂ´ng lá»‡ch sá»‘.
                // â ï¸ Báº£n Main cĂ²n má»™t báº£ng táº¡m trung gian #tbl_ID_CusName (4 láº§n) mĂ  _WH khĂ´ng cĂ³, vĂ  giá»¯ láº¡i
                //   má»™t dĂ²ng Row_Number ÄĂƒ COMMENT; báº£n _WH Ä‘Ă£ bá» dĂ²ng cháº¿t Ä‘Ă³.
                // đŸ“ Thá»‘ng kĂª twin _WH tá»›i #426: giá»‘ng nghiá»‡p vá»¥ #406/#407/#409/#418/#426 Â· lá»‡ch #378/#413/#422.
                // ===== âœ… #480 XĂC NHáº¬N Láº I Cáº¶P NĂ€Y Báº°NG CĂ”NG Cá»¤, VĂ€ Má»˜T PHĂT HIá»†N Má»I Vá»€ KĂNH =====
                // Sweep `_WH` (#471/#478) xáº¿p cáº·p nĂ y vĂ o nhĂ³m "lá»‡ch" (105 â†’ 92 dĂ²ng SQL, macro=0).
                //   Soi láº¡i: Ä‘Ăºng nhÆ° #426 Ä‘Ă£ káº¿t luáº­n báº±ng tay â€” **khĂ´ng lá»‡ch nghiá»‡p vá»¥**, chá»‰ khĂ¡c CĂCH TĂNH
                //   (`#tbl_customer_tmp_CheckInDate/_CheckInCount` cá»§a Main vs hai truy váº¥n con tÆ°Æ¡ng quan cá»§a `_WH`).
                //   Äá»c trá»n hai khá»‘i: cáº£ hai Ä‘á»u ná»‘i `Ser_RO` **chá»‰ theo `CusID`**, `where(1=1)` â€” **khĂ´ng** cĂ³ pháº¡m vi
                //   Ä‘áº¡i lĂ½ hay khoáº£ng ngĂ y á»Ÿ Cáº¢ HAI bĂªn â‡’ cĂ¹ng con sá»‘. Ghi láº¡i nhÆ° má»™t **kiá»ƒm tra Ă¢m tĂ­nh cĂ³ báº±ng chá»©ng**.
                //   đŸ“Œ Váº­y con sá»‘ "105â†’92" cá»§a sweep lĂ  **chĂªnh cĂ¡ch viáº¿t**, khĂ´ng pháº£i ná»£ port. Trá»« ca nĂ y khá»i hĂ ng Ä‘á»£i.
                //
                // đŸ”´ PHĂT HIá»†N Má»I (nhá» #478 quĂ©t Ä‘á»§ 4 project WS): **hai hĂ m biz khĂ¡c nhau** cĂ¹ng phá»¥c vá»¥ tĂªn gáº§n giá»‘ng,
                //   má»—i hĂ m cho Má»˜T KĂNH:
                //     Â· `HTCWSCarSv`    â†’ `_biz.Ser_CustomerCar_Get20220626`  (vá» bá»c â†’ `â€¦_GetX`) â€” kĂªnh WEB
                //     Â· `HTCWSCarSvTab` â†’ `_biz.Ser_CustomerCar_Get`          (báº£n TRáº¦N)      â€” kĂªnh MĂY TĂNH Báº¢NG
                //   â‡’ Báº£n tráº§n **KHĂ”NG cháº¿t** nhÆ° cĂ¡ch Ä‘á»c cÅ©; nĂ³ lĂ  Ä‘Æ°á»ng cá»§a mĂ¡y tĂ­nh báº£ng. Khi sá»­a má»™t bĂªn pháº£i
                //     há»i ngay "kĂªnh kia cĂ³ dĂ¹ng chung khĂ´ng?" â€” Ä‘Ă¢y Ä‘Ă£ lĂ  láº§n thá»© hai gáº·p (xem #324: 4/5 WebMethod
                //     Ä‘á»‘i tĂ¡c dĂ¹ng láº¡i hĂ m ná»™i bá»™).
                customerCarGetChannels = new { web = "Ser_CustomerCar_Get20220626", tablet = "Ser_CustomerCar_Get",
                    wh = "Ser_CustomerCar_Get_WH", sweepGapIsStyleOnly = true },
                whTwinNote = "Ser_CustomerCar_Get_WH chĂ©p toĂ n bá»™ SQL thay vĂ¬ gá»i láº¡i GetX; KHĂ”NG lá»‡ch nghiá»‡p vá»¥ "
                    + "(Ä‘áº¿m chuá»—i 8 má»‘c Ä‘á»u báº±ng nhau) nhÆ°ng tĂ­nh FirstCheckInDate/CheckInCount báº±ng HAI TRUY Váº¤N "
                    + "CON TÆ¯Æ NG QUAN cho Tá»ªNG DĂ’NG, trong khi báº£n Main gom sáºµn vĂ o báº£ng táº¡m â‡’ lá»‡ch HIá»†U NÄ‚NG.",

                // ===== đŸ”´ #442 MĂ€N Gá»¬I SMS DĂ™NG CHUNG THĂ‚N NĂ€Y, NHÆ¯NG **Bá» TRá»NG Ă” Sá» ÄIá»†N THOáº I** =====
                // `FrmSMSCustomerSearch` (`Views/SMS`, 420 dĂ²ng) â†’ `MstCustomerService.SerCustomerCarGet`
                //   (`MstCustomerService.cs:540`) â†’ WS `Ser_CustomerCar_**GetDL**` (`WSCarSv.asmx.cs:6709`)
                //   â†’ biz `Ser_CustomerCar_GetDL20220626` (`Customer.cs:1387`) â†’ **cĂ¹ng thĂ¢n `Ser_CustomerCar_GetX`**
                //   nhÆ° #425, chá»‰ khĂ¡c: truyá»n `_dbDealer` thay vĂ¬ `_dbMain`.
                //   â‡’ Háº­u tá»‘ `DL` á»Ÿ Ä‘Ă¢y = **CSDL Ä‘áº¡i lĂ½**; SQL y há»‡t. (Äá»‘i chiáº¿u xong, khĂ´ng lá»‡ch nghiá»‡p vá»¥.)
                //
                // đŸ”´ **Ă” Sá» ÄIá»†N THOáº I KHĂ”NG ÄÆ¯á»¢C TRUYá»€N**: lá»i gá»i cá»§a mĂ n SMS Ä‘á»ƒ **chuá»—i rá»—ng** á»Ÿ Ä‘Ăºng vá»‹ trĂ­ Ä‘Ă³,
                //   kĂ¨m chĂº thĂ­ch `//So dien thoai 20130103`. Tra ngÆ°á»£c chá»¯ kĂ½ service:
                //   `string strPhonePattern, //20130103 -issue 986` â€” tham sá»‘ Ä‘Æ°á»£c **thĂªm nÄƒm 2013 cho issue 986**
                //   vĂ  á»Ÿ `Ser_CustomerCar_GetX` nĂ³ **cĂ³ hoáº¡t Ä‘á»™ng tháº­t** (lá»c `t.Tel` **HOáº¶C** `t.Mobile`, Ä‘Ă£ kiá»ƒm á»Ÿ #425).
                //   â‡’ TĂ­nh nÄƒng tĂ¬m theo sá»‘ Ä‘iá»‡n thoáº¡i **Ä‘Ă£ lĂ m xong á»Ÿ táº§ng dÆ°á»›i** nhÆ°ng **mĂ n SMS khĂ´ng ná»‘i dĂ¢y**.
                //     Trá»› trĂªu: Ä‘Ă¢y Ä‘Ăºng lĂ  mĂ n mĂ  sá»‘ Ä‘iá»‡n thoáº¡i quan trá»ng nháº¥t â€” nĂ³ dĂ¹ng Ä‘á»ƒ **chá»n ngÆ°á»i nháº­n tin nháº¯n**.
                //     MĂ n cÅ©ng **khĂ´ng cĂ³ Ă´ nháº­p** sá»‘ Ä‘iá»‡n thoáº¡i (kiá»ƒm cáº£ file `.Designer.cs`) â‡’ khĂ´ng pháº£i Ä‘iá»u khiá»ƒn
                //     cháº¿t, mĂ  lĂ  tĂ­nh nÄƒng **chÆ°a bao giá» Ä‘Æ°á»£c Ä‘Æ°a lĂªn giao diá»‡n**.
                //
                // â ï¸ MĂ n SMS gá»i vá»›i `startRow = 0`, `numRow = Int32.MaxValue` â‡’ **táº£i TOĂ€N Bá»˜ khĂ¡ch hĂ ng má»™t láº§n**,
                //   khĂ´ng phĂ¢n trang, dĂ¹ thĂ¢n hĂ m cĂ³ sáºµn cÆ¡ cháº¿ phĂ¢n trang báº±ng `Row_Number`.
                // â ï¸ NĂ³ **cĂ³** truyá»n `TradeMarkCode` vĂ  `ModelId` â€” hai Ă´ mĂ  #425 Ä‘Ă£ chá»‰ ra lĂ  dĂ¹ng `=` (khá»›p CHĂNH XĂC)
                //   trong khi má»i Ă´ khĂ¡c dĂ¹ng `like`. TrĂªn mĂ n SMS hai Ă´ nĂ y lĂ  há»™p chá»n nĂªn khá»›p chĂ­nh xĂ¡c lĂ  há»£p lĂ½;
                //   chĂ­nh á»Ÿ mĂ n nháº­p tay (#425) thĂ¬ nĂ³ má»›i gĂ¢y khĂ³.
                // ===== âœ… #443 QUĂ‰T TRá»ŒN CLIENT (Ă¡p luáº­t #441: lá»—i láº·p láº§n hai â‡’ Äá»”I SANG QUĂ‰T) =====
                // KhĂ´ng chá»‰ mĂ n SMS. Äáº¿m trĂªn toĂ n bá»™ `TERP.HTCServiceClient/Views`:
                //   Â· **13** nÆ¡i gá»i `SerCustomerCarGet(` / `SerCustomerCarGetPagingHTC(` (Ä‘Ă£ bá» dĂ²ng comment);
                //   Â· **0** nÆ¡i truyá»n báº¥t cá»© thá»© gĂ¬ vĂ o tham sá»‘ sá»‘ Ä‘iá»‡n thoáº¡i â€” khĂ´ng `txtPhone`/`txtMobile`/`txtTel`
                //     nĂ o xuáº¥t hiá»‡n gáº§n báº¥t ká»³ lá»i gá»i nĂ o;
                //   Â· **0** phĂ©p gĂ¡n `â€¦PhonePattern =` trong toĂ n bá»™ thÆ° má»¥c `Views`.
                // â‡’ Tham sá»‘ `strPhonePattern` (thĂªm **2013**, `issue 986`) Ä‘Æ°á»£c cĂ i **Ä‘áº§y Ä‘á»§ á»Ÿ táº§ng dÆ°á»›i**
                //   (`t.Tel like @p **OR** t.Mobile like @p`, Ä‘Ă£ kiá»ƒm á»Ÿ #425) nhÆ°ng **KHĂ”NG má»™t mĂ n nĂ o trong client
                //   dĂ¹ng tá»›i**. Má»™t tĂ­nh nÄƒng hoĂ n chá»‰nh, Ä‘Ă£ tráº£ tiá»n Ä‘á»ƒ lĂ m, **chÆ°a tá»«ng Ä‘Æ°á»£c Ä‘Æ°a lĂªn giao diá»‡n** â€”
                //   suá»‘t hÆ¡n mÆ°á»i nÄƒm.
                // â ï¸ `FrmQuotation` vĂ  `FrmQuotationApp` **cĂ³** Ă´ Ä‘iá»‡n thoáº¡i (12 hit trong `.Designer.cs`) nhÆ°ng lĂ  Ă´
                //   **NHáº¬P** sá»‘ Ä‘iá»‡n thoáº¡i khĂ¡ch lĂªn bĂ¡o giĂ¡, khĂ´ng pháº£i Ă´ **TĂŒM** â€” Ä‘Ă£ kiá»ƒm Ä‘á»ƒ khá»i káº¿t luáº­n nháº§m.
                // đŸ“Œ MiniHTC **cĂ³** lá»c Ä‘iá»‡n thoáº¡i á»Ÿ `/api/servicecars/search-paging` (tham sá»‘ `phone`, Tel HOáº¶C
                //   Mobile) â‡’ báº£n port **dĂ¹ng Ä‘Æ°á»£c** tĂ­nh nÄƒng mĂ  báº£n gá»‘c bá» quĂªn.
                phoneFilterSweep = new { callSites = 13, callSitesWiringPhone = 0, phonePatternAssignments = 0 },
                phoneFilterSweepNote = "QuĂ©t toĂ n bá»™ Views: 13 nÆ¡i gá»i hĂ m tĂ¬m khĂ¡châ€“xe, KHĂ”NG nÆ¡i nĂ o truyá»n tham "
                    + "sá»‘ sá»‘ Ä‘iá»‡n thoáº¡i, vĂ  0 phĂ©p gĂ¡n â€¦PhonePattern. TĂ­nh nÄƒng thĂªm 2013 (issue 986) cĂ i Ä‘áº§y Ä‘á»§ á»Ÿ "
                    + "táº§ng biz nhÆ°ng chÆ°a tá»«ng Ä‘Æ°á»£c ná»‘i lĂªn giao diá»‡n. MiniHTC cĂ³ dĂ¹ng (tham sá»‘ phone).",
                smsScreenPhoneNotWiredNote = "MĂ n FrmSMSCustomerSearch dĂ¹ng CHUNG thĂ¢n Ser_CustomerCar_GetX nhÆ°ng "
                    + "truyá»n chuá»—i rá»—ng vĂ o tham sá»‘ sá»‘ Ä‘iá»‡n thoáº¡i (chĂº thĂ­ch //So dien thoai 20130103). Tham sá»‘ nĂ y "
                    + "Ä‘Æ°á»£c thĂªm 2013 cho issue 986 vĂ  CHáº Y THáº¬T á»Ÿ táº§ng dÆ°á»›i (Tel HOáº¶C Mobile, Ä‘Ă£ kiá»ƒm #425) â€” chá»‰ lĂ  "
                    + "mĂ n SMS khĂ´ng ná»‘i dĂ¢y, vĂ  cÅ©ng khĂ´ng cĂ³ Ă´ nháº­p trĂªn giao diá»‡n. ÄĂºng mĂ n cáº§n sá»‘ Ä‘iá»‡n thoáº¡i nháº¥t.",
                dlVariantNote = "Ser_CustomerCar_GetDL20220626 gá»i CĂ™NG thĂ¢n GetX, chá»‰ Ä‘á»•i _dbMain â†’ _dbDealer â‡’ "
                    + "háº­u tá»‘ DL = CSDL Ä‘áº¡i lĂ½, SQL y há»‡t, khĂ´ng lá»‡ch nghiá»‡p vá»¥.",
                smsLoadsAllNote = "MĂ n SMS gá»i vá»›i startRow = 0, numRow = Int32.MaxValue â‡’ táº£i TOĂ€N Bá»˜ khĂ¡ch hĂ ng "
                    + "má»™t láº§n, bá» qua cÆ¡ cháº¿ phĂ¢n trang cĂ³ sáºµn trong thĂ¢n hĂ m.",
                pagingBoundNote = "Nguá»“n: MyRowIdx_Start = start + 1 (C# Ä‘áº¿m tá»« 0, SQL Ä‘áº¿m tá»« 1), MyRowIdx_End = "
                    + "start + count â‡’ bao gá»“m cáº£ hai Ä‘áº§u.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/servicecars/warranty-reg", async (AppDbContext db, ITenantContext t, string? frame, string? plate, bool? onlyMissing) =>
        {
            var q = db.ServiceCars.Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(frame)) q = q.Where(v => v.FrameNo.Contains(frame!));
            if (!string.IsNullOrWhiteSpace(plate)) q = q.Where(v => v.PlateNo != null && v.PlateNo.Contains(plate!));
            if (onlyMissing == true) q = q.Where(v => v.WarrantyRegistrationDate == null);
            var items = await q.OrderBy(v => v.FrameNo).Take(500).Select(v => new
            {
                v.FrameNo, v.PlateNo, v.ModelCode, v.CusName,
                warrantyRegDate = v.WarrantyRegistrationDate.HasValue ? v.WarrantyRegistrationDate.Value.ToString("yyyy-MM-dd") : "",
                warrantyDate = v.WarrantyDate.HasValue ? v.WarrantyDate.Value.ToString("yyyy-MM-dd") : ""
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, withReg = items.Count(i => i.warrantyRegDate != ""), items });
        }).RequireAuthorization();


        // Cáº­p nháº­t hĂ ng loáº¡t ngĂ y Ä‘Äƒng kĂ½ BH theo sá»‘ khung (Excel: FrameNo + ngĂ y). Validate frame tá»“n táº¡i + ngĂ y há»£p lá»‡ + khĂ´ng tÆ°Æ¡ng lai.
        app.MapPost("/api/servicecars/warranty-reg-batch", async (List<WarrantyRegRowDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o." });
            int updated = 0, errorCount = 0; var errors = new List<object>();
            int line = 0;
            foreach (var r in rows)
            {
                line++;
                var frame = (r.FrameNo ?? "").Trim();
                if (frame == "") { errorCount++; errors.Add(new { line, error = "Thiáº¿u sá»‘ khung." }); continue; }
                if (!DateTime.TryParse(r.WarrantyRegDate, out var d)) { errorCount++; errors.Add(new { line, frame, error = "NgĂ y khĂ´ng há»£p lá»‡." }); continue; }
                if (d.Date > DateTime.Today) { errorCount++; errors.Add(new { line, frame, error = "NgĂ y Ä‘Äƒng kĂ½ khĂ´ng Ä‘Æ°á»£c á»Ÿ tÆ°Æ¡ng lai." }); continue; }
                var car = await db.ServiceCars.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.FrameNo == frame);
                if (car is null) { errorCount++; errors.Add(new { line, frame, error = "KhĂ´ng tĂ¬m tháº¥y xe (sá»‘ khung)." }); continue; }
                car.WarrantyRegistrationDate = d.Date; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, updated, errorCount, errors });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #950 `OS_Ser_CarSalesUpd` (LIVE, `BizCarSv.Customer.cs:4373`) â€” Cá»”NG NGOĂ€I Sá»¬A/XOĂ Báº¢O HĂ€NH XE, CHÆ¯A CĂ“ =====
        // KHĂC `warranty-reg-batch` á»Ÿ trĂªn (cĂ´ng cá»¥ Excel ná»™i bá»™, chá»‰ set Má»˜T cá»™t `WarrantyRegistrationDate`):
        // Ä‘Ă¢y lĂ  API cho Äá»I TĂC NGOĂ€I (kĂªnh "OS"), nháº­n Cáº¢ BA cá»™t báº£o hĂ nh + cá» `FlagDelete`.
        // đŸ”´đŸ”´ **`DealerCode` LĂ€ THAM Sá» CHáº¾T**: cĂ¢u tra tá»“n táº¡i chá»‰ lá»c `FrameNo` â€” dĂ²ng lá»c `and sc.DealerCode =
        // @strDealerCode` bá»‹ COMMENT NGAY TRONG NGUá»’N â€” client gá»­i Ä‘áº¡i lĂ½ sai váº«n sá»­a Ä‘Æ°á»£c xe cá»§a Ä‘áº¡i lĂ½ khĂ¡c.
        // đŸ”´đŸ”´ **`WarrantyRegistrationDate` NHáº¬N NHÆ¯NG KHĂ”NG DĂ™NG** á»Ÿ nhĂ¡nh cáº­p nháº­t: tham sá»‘ Ä‘Æ°á»£c bind vĂ o cĂ¢u SQL
        // nhÆ°ng cĂ¢u lá»‡nh `UPDATE` chá»‰ gĂ¡n `WarrantyExpiresDate`/`CusConfirmedWarrantyDate` â€” cá»™t thá»© ba bá»‹ Bá» QUA
        // hoĂ n toĂ n (khĂ¡c `warranty-reg-batch`, Ä‘Ăºng cá»™t Ä‘Ă³, nhÆ°ng Ä‘Ă¢y lĂ  API riĂªng, khĂ´ng dĂ¹ng chung logic).
        // đŸ”´ **`FlagDelete = Active` KHĂ”NG XOĂ XE â€” XOĂ TRáº®NG Cáº¢ BA NGĂ€Y Báº¢O HĂ€NH** (Ä‘áº·t cáº£ ba vá» NULL) â€” tĂªn tham
        // sá»‘ nĂ³i "xoĂ¡" nhÆ°ng hĂ nh vi tháº­t lĂ  "reset thĂ´ng tin báº£o hĂ nh", giá»¯ nguyĂªn record xe.
        // âª Nguá»“n tá»± nháº­n thiáº¿u index vĂ¬ Má»˜T `FrameNo` cĂ³ thá»ƒ á»©ng vá»›i NHIá»€U `CarID` (dá»¯ liá»‡u thá»±c táº¿ lá»™n xá»™n) â€” cáº­p
        // nháº­t Ă¡p dá»¥ng cho Táº¤T Cáº¢ xe cĂ¹ng sá»‘ khung, khĂ´ng chá»‰ dĂ²ng Ä‘áº§u tiĂªn.
        app.MapPost("/api/servicecars/os-warranty-update", async (OsCarSalesUpdDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var frame = (dto.FrameNo ?? "").Trim();
            if (frame == "") return Results.BadRequest(new { error = "Cáº§n FrameNo." });
            var cars = await db.ServiceCars.Where(v => v.OrgId == t.OrgId && v.FrameNo == frame).ToListAsync();
            if (cars.Count == 0) return Results.NotFound(new { error = "OS_Ser_CustomerSalesUpd_SalesCarID_NotExist", frameNo = frame });
            var isDelete = string.Equals(dto.FlagDelete, "1", StringComparison.Ordinal);
            var now = DateTime.Now;
            foreach (var car in cars)
            {
                if (isDelete)
                {
                    car.WarrantyExpiresDate = null; car.CusConfirmedWarrantyDate = null; car.WarrantyRegistrationDate = null;
                }
                else
                {
                    car.WarrantyExpiresDate = dto.WarrantyExpiresDate; car.CusConfirmedWarrantyDate = dto.CusConfirmedWarrantyDate;
                    // đŸ”´ dto.WarrantyRegistrationDate Cá» Ă KHĂ”NG gĂ¡n â€” Ä‘Ăºng bug nguá»“n (tham sá»‘ nháº­n nhÆ°ng khĂ´ng dĂ¹ng).
                }
                // #1106 Sá»¬A BUG THáº¬T: nguá»“n `OS_Ser_CarSalesUpd` (Customer.cs:4373) ghi LogLUBy = strPartnerUserCode
                // (actor server gá»i OS) â€” port cÅ© nháº­n dto.LogLUBy tá»± client gá»­i.
                car.LogLUDateTime = now; car.LogLUBy = (partnerUserCode ?? "system").Trim();
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { frameNo = frame, carsUpdated = cars.Count, isDelete,
                dealerCodeIsDeadParam = "Nguon COMMENT dieu kien loc DealerCode trong cau tra ton tai â€” moi dai ly deu sua duoc xe cua dai ly khac qua cong nay.",
                warrantyRegistrationDateNotWrittenOnUpdate = "Nhanh khong-xoa: tham so nhan nhung KHONG duoc gan vao cot nao (dung bug nguon)." });
        }).RequireAuthorization();


        // ===== Danh má»¥c phá»¥ tĂ¹ng dá»‹ch vá»¥ (ServicePart â€” port 1:1 FrmPart/FrmPartSearch, TCMotor) =====
        // #991: `SerPartGetAllByDealer` (LIVE, `BizCarSv.Inventory.Master.cs:1221`) â€” hĂ m nguá»“n náº¡p picklist PT
        // theo Ä‘áº¡i lĂ½ (chá»‰ 4 cá»™t PartID/PartCode/Unit/VieName, IsActive='1' cá»©ng) chÆ°a tá»«ng ghĂ©p vĂ o GET chung
        // vĂ¬ thiáº¿u filter `dealerCode` â€” entity `ServicePart.DealerCode` Ä‘Ă£ cĂ³ sáºµn tá»« trÆ°á»›c, chá»‰ thiáº¿u tham sá»‘ lá»c.
        // #999: `Ser_Mst_Part_Get_OnlyPart` (LIVE, `BizCarSv.Service.cs:3593`) â€” nguá»“n ná»‘i THĂM `Ser_Mst_PartGroup`/
        // `Ser_Mst_PartType` Ä‘á»ƒ tráº£ `PartGroupName`/`PartTypeName` (GET chung trÆ°á»›c Ä‘Ă¢y chá»‰ cĂ³ mĂ£, khĂ´ng cĂ³ tĂªn).
        // â ï¸ Nguá»“n cĂ²n lá»c theo dĂ²ng há» nhĂ³m (`pg.FamilyID like '<mĂ£>.%' or t.PartGroupID = '<mĂ£>'`) Báº°NG Ná»I CHUá»–I
        // TRá»°C TIáº¾P (khĂ´ng tham sá»‘ hoĂ¡ â€” bá» máº·t SQL injection tháº­t cá»§a nguá»“n) â€” Mini KHĂ”NG cĂ³ cá»™t `FamilyID`
        // (Ä‘Æ°á»ng dáº«n pháº£ há»‡ nhĂ³m) trĂªn `PartGroup`, chá»‰ cĂ³ `ParentCode` má»™t cáº¥p; khĂ´ng suy diá»…n hĂ nh vi multi-cáº¥p
        // khi khĂ´ng cĂ³ dá»¯ liá»‡u Ä‘á»ƒ xĂ¡c nháº­n, ghi ná»£ rĂµ thay vĂ¬ bá»‹a.
        // #1004: `Ser_Mst_Part_Get_InvSearch` (LIVE, `BizCarSv.Service.cs:5584`) â€” picklist PT CĂ’N Tá»’N KHO cho mĂ n
        // láº­p hoĂ¡ Ä‘Æ¡n/bĂ¡o giĂ¡ (`and sb.InStockQuantity > 0`). ThĂªm `inStockOnly` vĂ o GET chung thay vĂ¬ táº¡o endpoint
        // má»›i. KHĂ”NG port khá»‘i `PriceEffectTmp`/`RANK() OVER (... ORDER BY DateEffect DESC)` (giĂ¡ hiá»‡u lá»±c tĂ­nh
        // láº¡i lĂºc hiá»ƒn thá»‹, khĂ´ng pháº£i dá»¯ liá»‡u Ä‘Ă£ lÆ°u â€” cĂ¹ng lĂ½ do Ä‘Ă£ ghi á»Ÿ #996/#999).
        // #310 GET theo Ser_Mst_Part_Get (BizCarSv.Service.cs:2296): PriceEffect = giĂ¡ Ă¡p dá»¥ng má»›i nháº¥t (Ser_Inv_PartPrice active,
        // DateEffect â‰¤ hĂ´m nay, RANK theo DateEffect desc) â€” khĂ´ng cĂ³ thĂ¬ = Price; TSTPrice = TST_Mst_Part.TSTPrice cĂ¹ng mĂ£.
        app.MapGet("/api/serviceparts", async (AppDbContext db, ITenantContext t, string? q, string? group, string? active, string? freqUsed, string? flagInTST, string? dealerCode, bool? inStockOnly) =>
        {
            var query = db.ServiceParts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.PartCode.Contains(q!.ToUpper()) || (x.PartName != null && x.PartName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(group)) query = query.Where(x => x.PartGroupCode == group);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            if (!string.IsNullOrWhiteSpace(dealerCode)) query = query.Where(x => x.DealerCode == dealerCode);   // #991
            if (inStockOnly == true) query = query.Where(x => x.Quantity > 0);   // #1004
            if (!string.IsNullOrWhiteSpace(freqUsed)) query = query.Where(x => x.FreqUsed == freqUsed);
            if (!string.IsNullOrWhiteSpace(flagInTST)) query = query.Where(x => x.FlagInTST == flagInTST);
            var rows = await query.OrderBy(x => x.PartCode).Take(500).AsNoTracking().ToListAsync();
            var codes = rows.Select(r => r.PartCode).ToList();
            var tomorrow = DateTime.Today.AddDays(1);
            var prices = await db.PartPrices.Where(p => p.OrgId == t.OrgId && codes.Contains(p.PartCode) && p.Status == "1" && p.EffectiveDate < tomorrow)
                .Select(p => new { p.PartCode, p.Price, p.EffectiveDate }).ToListAsync();
            var tst = await db.TstParts.Where(p => p.OrgId == t.OrgId && codes.Contains(p.TSTPartCode)).Select(p => new { p.TSTPartCode, p.TSTPrice }).ToListAsync();
            var typeIds = rows.Where(r => r.PartTypeID != null).Select(r => r.PartTypeID!.Value).Distinct().ToList();
            var types = await db.SerPartTypes.Where(p => p.OrgId == t.OrgId && typeIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.TypeName);
            var items = rows.Select(x => new { x.PartCode, x.PartName, x.EngName, x.Unit, x.Price, x.Cost, x.Location, x.Quantity, x.MinQuantity, x.PartGroupCode, x.Model, x.Note, x.FlagActive,
                    x.PartTypeID, PartTypeName = x.PartTypeID is long tid && types.TryGetValue(tid, out var tn) ? tn : null, x.VAT, x.FreqUsed, x.FlagInTST,
                    PriceEffect = prices.Where(p => p.PartCode == x.PartCode).OrderByDescending(p => p.EffectiveDate).Select(p => (decimal?)p.Price).FirstOrDefault() ?? x.Price,
                    TSTPrice = tst.Where(p => p.TSTPartCode == x.PartCode).Select(p => (decimal?)p.TSTPrice).FirstOrDefault(),
                    lowStock = x.Quantity < x.MinQuantity }).ToList();
            return Results.Ok(new { count = items.Count, lowStockCount = items.Count(i => i.lowStock), items });
        }).RequireAuthorization();


        // ===== đŸ”´ #1502 TRA Cá»¨U PHá»¤ TĂ™NG CHO MĂ€N Lá»†NH Sá»¬A CHá»®A â€” `Ser_Mst_Part_Get_ForROW` =====
        // Nguá»“n: `BizCarSv.Service.cs:3857 Ser_Mst_Part_Get_ForROW` (LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:3818`
        //   gá»i báº£n tráº§n). Endpoint: `GET /api/serviceparts/for-row`.
        // â ï¸ GREP TRÆ¯á»C: MiniHTC cĂ³ `/api/serviceparts` (GET chung) vĂ  `/api/serviceparts/...` nhiá»u route khĂ¡c,
        //   nhÆ°ng **KHĂ”NG** cĂ³ route nĂ o port hĂ m nĂ y (grep `Ser_Mst_Part_Get_ForROW` = 0 hit). ÄĂ¢y lĂ  GAP tháº­t.
        //
        // đŸ”´ Nguá»“n SELECT `f.*` (cáº£ báº£ng `Ser_MST_Part`) â€” bĂ i há»c #539: route pháº£i echo Äá»¦ cá»™t entity.
        //   Bá»‘n bá»™ lá»c: `PartID`/`DealerCode`/`PartCode`/`IsActive` (táº¥t cáº£ qua `BuildClause`/`BuildClauseConditionList`).
        //   â ï¸ `DealerCode` dĂ¹ng `BuildClauseConditionList` (danh sĂ¡ch `|`) â€” KHĂC ba bá»™ lá»c kia dĂ¹ng `BuildClause`.
        //   â ï¸ `IsActive` Ä‘Æ°á»£c chuáº©n hoĂ¡ `TRUE`â†’`1`, `FALSE`â†’`0` TRÆ¯á»C khi lá»c (nguá»“n `strIsActiveList.ToUpper().Replace(...)`).
        // đŸ”´ PHĂ‚N TRANG: nguá»“n dĂ¹ng `Row_Number() over (ORDER BY t.PartCode ASC)` rá»“i lá»c `MyRowIdx` trong
        //   `[start+1, start+count]` (C# 0-based, SQL 1-based) â‡’ port `Skip(start).Take(count)` + tráº£ `myCount`.
        //   â ï¸ Nguá»“n tráº£ HAI báº£ng: `Ser_Part_Summary` (MyCount) + `Ser_Mst_Part` (dá»¯ liá»‡u) â€” port tráº£ `myCount` + `items`.
        // â ï¸ Nguá»“n KHĂ”NG cĂ³ `ORDER BY` á»Ÿ cĂ¢u káº¿t quáº£ (chá»‰ cĂ³ trong `Row_Number`) â‡’ port sáº¯p tÆ°á»ng minh theo `PartCode`.
        app.MapGet("/api/serviceparts/for-row", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partId, string? partCode, string? isActive,
            int? recordStart, int? recordCount) =>
        {
            var qy = db.ServiceParts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(partId)) qy = qy.Where(x => x.PartID == partId!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(partCode)) qy = qy.Where(x => x.PartCode == partCode!.Trim());
            // Nguá»“n chuáº©n hoĂ¡ TRUE/FALSE -> 1/0 trÆ°á»›c khi lá»c.
            if (!string.IsNullOrWhiteSpace(isActive))
            {
                var act = isActive!.Trim().ToUpperInvariant().Replace("TRUE", "1").Replace("FALSE", "0");
                qy = qy.Where(x => x.FlagActive == act);
            }
            var myCount = await qy.CountAsync();
            var start = Math.Max(0, recordStart ?? 0);
            var count = recordCount is > 0 ? recordCount!.Value : myCount;
            var items = await qy.OrderBy(x => x.PartCode).Skip(start).Take(count)
                .Select(x => new
                {
                    x.Id, x.PartCode, x.PartName, x.EngName, x.Unit, x.Price, x.Cost, x.Location,
                    x.Quantity, x.MinQuantity, x.PartGroupCode, x.Model, x.Note, x.FlagActive, x.CreatedAt,
                    x.PartID, x.PartTypeID, x.DealerCode, x.VAT, x.InventoryQuantity,
                    x.TotalPrice, x.BalanceLocationId, x.FreqUsed, x.PriceEffect,
                    x.TSTPrice, x.TSTPriceBefore, x.FlagInTST, x.CusDebt,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                }).ToListAsync();
            return Results.Ok(new
            {
                myCount, count = items.Count, items,
                sourceSelectsWholeTable = "f.* (ca bang Ser_MST_Part) â€” bai hoc #539",
                dealerCodeUsesListClause = "DealerCode dung BuildClauseConditionList (danh sach |), ba bo loc kia dung BuildClause",
                isActiveNormalized = "TRUE->1, FALSE->0 truoc khi loc (nguon strIsActiveList.ToUpper().Replace)",
                pagingByRowNumber = "Row_Number() over (ORDER BY t.PartCode ASC), loc MyRowIdx trong [start+1, start+count]",
                sourceHasNoOrderBy = "cau ket qua nguon KHONG co order by (chi co trong Row_Number) â€” port sap tuong minh theo PartCode",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #1503 TRA Cá»¨U NHIá»€U PHá»¤ TĂ™NG THEO Tá»’N KHO â€” `Ser_Mst_Part_Get_Multi_InvSearch` =====
        // Nguá»“n: `BizCarSv.Service.cs:6581 Ser_Mst_Part_Get_Multi_InvSearch` (LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:4012`
        //   gá»i báº£n tráº§n). Endpoint: `GET /api/serviceparts/multi-invsearch`.
        // â ï¸ GREP TRÆ¯á»C: MiniHTC cĂ³ `/api/serviceparts` (GET chung, cĂ³ `inStockOnly` #1004) nhÆ°ng **KHĂ”NG** cĂ³ route
        //   nĂ o port hĂ m nĂ y (grep `Ser_Mst_Part_Get_Multi_InvSearch` = 0 hit). ÄĂ¢y lĂ  GAP tháº­t.
        //
        // đŸ”´ Nguá»“n SELECT `t.*` (cáº£ báº£ng `Ser_Mst_Part`) + cá»™t ECHO tá»« join (bĂ i há»c #539/#542):
        //   `pg.GroupName PartGroupName` (join `Ser_Mst_PartGroup`), `pt.TypeName PartTypeName` (join `Ser_Mst_PartType`),
        //   `isnull(sb.InStockQuantity,0) InStockQuantity` + `sb.LocationId` + `sb.LocationCode` (join `ser_inv_StockBalance`),
        //   `tprice.Price PriceEffectTmp` + `tprice.PartPriceID` (join giĂ¡ hiá»‡u lá»±c má»›i nháº¥t tá»« `Ser_Inv_Partprice`).
        //   â ï¸ Cá»™t dáº«n xuáº¥t `ISNULL(t.PriceEffectTmp, t.Price) AS PriceEffect` â€” giĂ¡ hiá»‡u lá»±c tĂ­nh lĂºc Ä‘á»c.
        // đŸ”´ GUARD Cá»¨NG: `AND sb.InStockQuantity > 0` â€” CHá»ˆ tráº£ phá»¥ tĂ¹ng CĂ’N Tá»’N KHO (join `ser_inv_StockBalance` lĂ 
        //   INNER â‡’ phá»¥ tĂ¹ng khĂ´ng cĂ³ dĂ²ng tá»“n kho bá»‹ loáº¡i háº³n).
        // â ï¸ `strPartGroupIDList` ná»‘i chuá»—i TRá»°C TIáº¾P (`pg.FamilyID LIKE '<ma>.%' or t.PartGroupID = '<ma>'`) â€”
        //   bá» máº·t SQL injection tháº­t cá»§a nguá»“n; MiniHTC `PartGroup` chá»‰ cĂ³ `ParentCode` má»™t cáº¥p, KHĂ”NG cĂ³ `FamilyID`
        //   â‡’ port lá»c theo `PartGroupCode` má»™t cáº¥p, ghi ná»£ rĂµ (cĂ¹ng lĂ½ do Ä‘Ă£ ghi á»Ÿ #1004).
        // â ï¸ `strCusTypeID` Ä‘Æ°á»£c gĂ¡n `"null"` khi rá»—ng nhÆ°ng token `@CusTypeID` KHĂ”NG xuáº¥t hiá»‡n trong SQL â‡’ tham sá»‘
        //   CHáº¾T (bĂ i há»c #540) â€” port bá» qua, ghi cá».
        // â ï¸ PHĂ‚N TRANG: `Row_Number() over (order by t.PartId desc)` rá»“i lá»c `MyRowIdx` trong `[start+1, start+count]`.
        //   Nguá»“n tráº£ HAI báº£ng: `Ser_Part_Summary` (MyCount) + `Ser_Mst_Part` (dá»¯ liá»‡u).
        app.MapGet("/api/serviceparts/multi-invsearch", async (AppDbContext db, ITenantContext t,
            string? partId, string? dealerCode, string? partCode, string? engName, string? vieName,
            string? isActive, string? partGroupId, int? recordStart, int? recordCount) =>
        {
            var qy = db.ServiceParts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(partId)) qy = qy.Where(x => x.PartID == partId!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(partCode)) qy = qy.Where(x => x.PartCode == partCode!.Trim());
            if (!string.IsNullOrWhiteSpace(engName)) qy = qy.Where(x => x.EngName != null && x.EngName!.Contains(engName!.Trim()));
            if (!string.IsNullOrWhiteSpace(vieName)) qy = qy.Where(x => x.PartName != null && x.PartName!.Contains(vieName!.Trim()));
            if (!string.IsNullOrWhiteSpace(isActive))
            {
                var act = isActive!.Trim().ToUpperInvariant().Replace("TRUE", "1").Replace("FALSE", "0");
                qy = qy.Where(x => x.FlagActive == act);
            }
            // Nguá»“n lá»c theo dĂ²ng há» nhĂ³m (FamilyID) â€” Mini chá»‰ cĂ³ ParentCode má»™t cáº¥p â‡’ lá»c má»™t cáº¥p, ghi ná»£.
            if (!string.IsNullOrWhiteSpace(partGroupId)) qy = qy.Where(x => x.PartGroupCode == partGroupId!.Trim());

            // GUARD Cá»¨NG: chá»‰ phá»¥ tĂ¹ng CĂ’N Tá»’N KHO (join ser_inv_StockBalance INNER + InStockQuantity > 0).
            var stockByPart = await db.PartStocks.Where(x => x.OrgId == t.OrgId && x.OnHand > 0)
                .GroupBy(x => x.PartCode)
                .Select(g => new { PartCode = g.Key, InStock = g.Sum(x => x.OnHand), Location = g.Max(x => x.Location) })
                .ToListAsync();
            var stockMap = stockByPart.ToDictionary(x => x.PartCode, x => x);
            var inStockCodes = stockMap.Keys.ToList();
            qy = qy.Where(x => inStockCodes.Contains(x.PartCode));

            var myCount = await qy.CountAsync();
            var start = Math.Max(0, recordStart ?? 0);
            var count = recordCount is > 0 ? recordCount!.Value : myCount;
            var parts = await qy.OrderByDescending(x => x.PartID).Skip(start).Take(count).AsNoTracking().ToListAsync();

            var groupCodes = parts.Select(x => x.PartGroupCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var groups = await db.PartGroups.Where(x => x.OrgId == t.OrgId && groupCodes.Contains(x.GroupCode)).AsNoTracking().ToListAsync();
            var typeIds = parts.Select(x => x.PartTypeID).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var types = await db.SerPartTypes.Where(x => x.OrgId == t.OrgId && typeIds.Contains((long?)x.Id)).AsNoTracking().ToListAsync();
            var partCodes = parts.Select(x => x.PartCode).Distinct().ToList();
            // GiĂ¡ hiá»‡u lá»±c má»›i nháº¥t (RANK() OVER PARTITION BY PartId ORDER BY DateEffect DESC, rn=1, IsActive='1', DateEffect <= now).
            var now = DateTime.Now;
            var prices = await db.PartPrices.Where(x => x.OrgId == t.OrgId && partCodes.Contains(x.PartCode)
                    && x.IsActive == "1" && x.EffectiveDate <= now)
                .AsNoTracking().ToListAsync();
            var latestPrice = prices.GroupBy(x => x.PartCode)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.EffectiveDate).First());

            var items = parts.Select(x =>
            {
                var st = stockMap.TryGetValue(x.PartCode, out var s) ? s : null;
                var lp = latestPrice.TryGetValue(x.PartCode, out var p) ? p : null;
                return new
                {
                    x.Id, x.PartCode, x.PartName, x.EngName, x.Unit, x.Price, x.Cost, x.Location,
                    x.Quantity, x.MinQuantity, x.PartGroupCode, x.Model, x.Note, x.FlagActive, x.CreatedAt,
                    x.PartID, x.PartTypeID, x.DealerCode, x.VAT, x.InventoryQuantity,
                    // `PriceEffect` KHĂ”NG láº¥y cá»™t lÆ°u: nguá»“n tĂ­nh `ISNULL(PriceEffectTmp, Price) AS PriceEffect` lĂºc Ä‘á»c (xem `priceEffect` bĂªn dÆ°á»›i);
                    // láº¥y cáº£ hai â‡’ JSON trĂ¹ng tĂªn â‡’ GET luĂ´n 500.
                    x.TotalPrice, x.BalanceLocationId, x.FreqUsed,
                    x.TSTPrice, x.TSTPriceBefore, x.FlagInTST, x.CusDebt,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                    partGroupName = groups.FirstOrDefault(g => g.GroupCode == x.PartGroupCode)?.GroupName,
                    partTypeName = types.FirstOrDefault(pt => pt.Id == x.PartTypeID)?.TypeName,
                    inStockQuantity = st?.InStock ?? 0m,
                    locationId = st?.Location,
                    locationCode = st?.Location,
                    priceEffectTmp = lp?.Price,
                    partPriceId = lp?.Id,
                    priceEffect = lp?.Price ?? x.Price,
                };
            }).ToList();
            return Results.Ok(new
            {
                myCount, count = items.Count, items,
                sourceSelectsWholeTable = "t.* (ca bang Ser_MST_Part) + cot ECHO tu join â€” bai hoc #539/#542",
                hardGuardInStockOnly = "AND sb.InStockQuantity > 0 â€” chi tra phu tung CON TON KHO (join ser_inv_StockBalance INNER)",
                priceEffectDerived = "ISNULL(t.PriceEffectTmp, t.Price) AS PriceEffect â€” gia hieu luc tinh luc doc",
                partGroupFamilyFilterNotPorted = "nguon loc pg.FamilyID like '<ma>.%' or t.PartGroupID = '<ma>' (BAKE CHUOI TRUC TIEP). MiniHTC PartGroup chi co ParentCode mot cap, khong co FamilyID â€” loc mot cap, ghi NO.",
                cusTypeIdDeadParam = "strCusTypeID gan 'null' khi rong nhung token @CusTypeID KHONG xuat hien trong SQL => tham so CHET (bai hoc #540)",
                pagingByRowNumber = "Row_Number() over (order by t.PartId desc), loc MyRowIdx trong [start+1, start+count]",
            });
        }).RequireAuthorization();
    }
}

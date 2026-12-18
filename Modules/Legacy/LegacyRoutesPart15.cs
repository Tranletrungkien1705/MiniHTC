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
    internal static void MapLegacyPart15(this WebApplication app)
    {

        // ===== đŸ”´đŸ”´đŸ”´ #783 `Ser_MST_ROWarrantyWork_Update` vs `_Update_Dealer` â€” TĂN NĂ“I Má»˜T Äáº°NG, Báº¢NG GHI Má»˜T NáººO =====
        // `BizCarSv.AssignmentOfWork.cs`: `_Update` `:4806-5285` md5 `8ac5b066` (**433 dĂ²ng**, `Raise` = 2) Â·
        // `_Update_Dealer` `:4649-4805` md5 `a0c54a02` (**143 dĂ²ng**, `Raise` = **0**). #â€¦ Ä‘Ă£ port cáº·p `_Save`/`_Save_Dealer`.
        // Hai báº£n cĂ²n khĂ¡c cáº£ **chá»¯ kĂ½**: báº£n CmCenter nháº­n `object[] arrobjDSData`, báº£n Dealer nháº­n `DataSet` trá»±c tiáº¿p.
        //
        // đŸ”´đŸ”´đŸ”´ **`_Update_Dealer` KHĂ”NG Cáº¬P NHáº¬T `Ser_MST_ROWarrantyWork` â€” NĂ“ Cáº¬P NHáº¬T `Ser_MST_Service`**
        //   ToĂ n bá»™ pháº§n ghi cá»§a nĂ³ lĂ  má»™t cĂ¢u:
        //     `update t set t.SerName = f.ROWWorkName, t.Cost = f.RatePrice, t.Price = f.Price, t.VAT = f.VAT,`
        //     `             t.Note = f.Remark, t.IsActive = f.FlagActive, t.LogLUDateTime = â€¦, t.LogLUBy = â€¦`
        //     `from **Ser_MST_Service** t inner join #input_Ser_MST_ROWarrantyWork f **on t.SerCode = f.ROWWorkCode**;`
        //   â‡’ TĂªn hĂ m há»©a "cáº­p nháº­t **cĂ´ng báº£o hĂ nh** á»Ÿ Ä‘áº¡i lĂ½"; viá»‡c tháº­t lĂ  **Ä‘á»“ng bá»™ cĂ´ng báº£o hĂ nh xuá»‘ng danh má»¥c
        //     Dá»CH Vá»¤ cá»§a Ä‘áº¡i lĂ½**, khá»›p theo `SerCode = ROWWorkCode`. Báº£ng `Ser_MST_ROWarrantyWork` **khĂ´ng bá»‹ Ä‘á»¥ng tá»›i**.
        //   â‡’ CĂ¹ng há» #751 (`SerGetToCCare`) vĂ  #781 (`SmsAccountPassword_ResetCache`): **tĂªn hĂ m mĂ´ táº£ sai viá»‡c tháº­t**.
        //     á» Ä‘Ă¢y há»‡ quáº£ lĂ  ngÆ°á»i báº£o trĂ¬ tĂ¬m nguyĂªn nhĂ¢n "giĂ¡ dá»‹ch vá»¥ á»Ÿ Ä‘áº¡i lĂ½ tá»± Ä‘á»•i" sáº½ **khĂ´ng nghÄ© tá»›i hĂ m nĂ y**.
        //
        // âªâª **KIá»‚M TRA Ă‚M TĂNH â€” "Tá»ª Vá»°NG Láº " á» ÄĂ‚Y KHĂ”NG PHáº¢I Dáº¤U HIá»†U CHĂ‰P KHá»I**
        //   Tham sá»‘ tĂªn `ds_Ser_Mst_Service`, biáº¿n `dt_Ser_Mst_Service_Input`, nhĂ£n SQL `---- Ser_MST_Service:` â€” trong má»™t
        //   hĂ m mang tĂªn `â€¦ROWarrantyWorkâ€¦` â‡’ pháº£n xáº¡ Ä‘áº§u tiĂªn (luáº­t "tá»« vá»±ng láº¡ = khá»‘i chĂ©p tá»« hĂ m khĂ¡c") lĂ  bĂ¡o chĂ©p nháº§m.
        //   NhÆ°ng Ä‘á»c cĂ¢u `update` thĂ¬ **báº£ng Ä‘Ă­ch ÄĂNG lĂ  `Ser_MST_Service`** â‡’ **tá»« vá»±ng khá»›p vá»›i viá»‡c hĂ m lĂ m**;
        //   thá»© sai lá»‡ch lĂ  **TĂN HĂ€M**, khĂ´ng pháº£i thĂ¢n hĂ m. â‡’ RĂºt láº¡i nghi ngá», vĂ  ghi láº¡i Ä‘á»ƒ lÆ°á»£t sau khĂ´ng bĂ¡o trĂ¹ng.
        //   đŸ“Œ BĂ i há»c: "tá»« vá»±ng láº¡" chá»‰ lĂ  **dáº¥u hiá»‡u**; pháº£i xĂ¡c Ä‘á»‹nh **báº£ng Ä‘Ă­ch tháº­t** rá»“i má»›i káº¿t luáº­n bĂªn nĂ o láº¡ â€”
        //     thĂ¢n hĂ m hay cĂ¡i tĂªn.
        //
        // đŸ”´đŸ”´ **`_Update_Dealer` KHĂ”NG CĂ“ GUARD NĂ€O** (Ä‘áº¿m ba nguá»“n #747+#760: `Raise` = 0 Â· `this.Check*` = 0 Â·
        //   `my*_Check*` = 0), trong khi báº£n CmCenter cĂ³ **hai**: `â€¦_Ser_MST_ROWarrantyWorkTblNotFound` vĂ  `â€¦TblInvalid`.
        //   â‡’ BĂªn Ä‘áº¡i lĂ½: `ds_Ser_Mst_Service.Tables["**Ser_MST_ROWarrantyWork_Input**"]` **khĂ´ng kiá»ƒm null** â€” vĂ  lÆ°u Ă½
        //     tĂªn báº£ng Ä‘áº§u vĂ o (`â€¦_Input`) **khĂ¡c** tĂªn tham sá»‘ láº«n tĂªn hĂ m â‡’ client gá»­i sai tĂªn báº£ng lĂ  **NullReference**.
        // đŸ”´ **`inner join` â‡’ CĂ”NG Báº¢O HĂ€NH CHÆ¯A CĂ“ Dá»CH Vá»¤ TÆ¯Æ NG á»¨NG THĂŒ Bá» IM Láº¶NG**: khĂ´ng `insert`, khĂ´ng bĂ¡o lá»—i,
        //   khĂ´ng Ä‘áº¿m dĂ²ng khá»›p. Äáº¡i lĂ½ má»›i (chÆ°a cĂ³ mĂ£ dá»‹ch vá»¥) Ä‘á»“ng bá»™ xong váº«n **khĂ´ng cĂ³ gĂ¬ thay Ä‘á»•i**.
        // đŸ”´ **NHĂƒN REGION SAI**: `#region //// SaveTemp Ser_MST_ROWarrantyWork: **Main.**` nhÆ°ng báº£ng táº¡m Ä‘Æ°á»£c dá»±ng trĂªn
        //   `_dbDealer` (`MyBuildDBDT_Common(**_dbDealer**, "#input_Ser_MST_ROWarrantyWork", â€¦)`).
        // âª DĂ²ng ghi WH **bá»‹ comment** (`//DataSet dsExec_WH = _dbWH.ExecQuery(...)`) â‡’ báº£n Dealer chá»‰ ghi Ä‘áº¡i lĂ½, báº£n
        //   CmCenter ghi Main + WH â‡’ **phĂ¢n vai há»£p lĂ½**, khĂ´ng pháº£i bá» sĂ³t (khĂ¡c #742/#748).
        // đŸ“Œ Mini: `POST /api/warrantyworkmsts/sync-to-service` â€” **Ä‘áº·t tĂªn theo viá»‡c tháº­t**, vĂ  **Ä‘áº¿m** sá»‘ mĂ£ khĂ´ng khá»›p
        //   thay vĂ¬ bá» im láº·ng nhÆ° nguá»“n.
        app.MapPost("/api/warrantyworkmsts/sync-to-service", async (List<WarrantyWorkSyncRowDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Danh sĂ¡ch rá»—ng.", sourceWouldThrowNullReference = "nguon lay Tables[\"Ser_MST_ROWarrantyWork_Input\"] khong kiem null" });
            var codes = rows.Where(r => !string.IsNullOrWhiteSpace(r.ROWWorkCode))
                .Select(r => r.ROWWorkCode!.Trim().ToUpperInvariant()).Distinct().ToList();
            var services = await db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId && codes.Contains(x.SerCode)).ToListAsync();
            var byCode = services.GroupBy(x => x.SerCode).ToDictionary(g => g.Key, g => g.First());
            var updated = 0; var notMatched = new List<string>();
            foreach (var r in rows)
            {
                var code = (r.ROWWorkCode ?? "").Trim().ToUpperInvariant();
                if (code.Length == 0) continue;
                // Nguá»“n: inner join â‡’ mĂ£ chÆ°a cĂ³ trong danh má»¥c dá»‹ch vá»¥ thĂ¬ Bá» IM Láº¶NG (khĂ´ng insert).
                if (!byCode.TryGetValue(code, out var sv)) { notMatched.Add(code); continue; }
                if (r.ROWWorkName != null) sv.SerName = r.ROWWorkName;
                if (r.RatePrice.HasValue) sv.Cost = r.RatePrice.Value;
                if (r.Price.HasValue) sv.Price = r.Price.Value;
                if (r.VAT.HasValue) sv.Vat = r.VAT.Value;
                if (r.Remark != null) sv.Note = r.Remark;
                if (!string.IsNullOrWhiteSpace(r.FlagActive)) sv.FlagActive = r.FlagActive!;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                received = rows.Count, updated, notMatched = notMatched.Count, notMatchedCodes = notMatched,
                sourceNameSaysWarrantyWorkButWritesService = "nguon Ser_MST_ROWarrantyWork_Update_Dealer thuc chat chay update Ser_MST_Service ... inner join #input_Ser_MST_ROWarrantyWork on t.SerCode = f.ROWWorkCode => bang Ser_MST_ROWarrantyWork KHONG bi dung toi",
                sourceDealerVersionHasNoGuard = "ban _Update_Dealer: Raise=0, this.Check*=0, my*_Check*=0; ban CmCenter co 2 guard (...TblNotFound va ...TblInvalid)",
                sourceSilentlySkipsUnmatched = "inner join => cong bao hanh chua co dich vu tuong ung thi bo im lang, khong insert, khong dem",
                sourceRegionLabelSaysMain = "#region //// SaveTemp Ser_MST_ROWarrantyWork: Main. nhung bang tam dung tren _dbDealer",
                vocabularyIsNotCopyPaste = "AM TINH: ten tham so ds_Ser_Mst_Service va nhan SQL ---- Ser_MST_Service KHONG phai chep khoi â€” chung KHOP voi bang dich that; cai sai lech la TEN HAM",
            });
        }).RequireAuthorization();

        app.MapPost("/api/warrantyworkmsts", async (WarrantyWorkMstDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (dto.ROWWorkCode ?? "").Trim().ToUpperInvariant();
            var model = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            var lineError = ValidateWarrantyWorkLine(code, dto.ROWWorkName, model, dto.RateHour, dto.RatePrice, dto.Price, dto.VAT, dto.FlagActive);
            if (lineError is not null) return Results.BadRequest(new { error = lineError });

            var row = await db.WarrantyWorkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWWorkCode == code && x.ModelCode == model);
            var isNew1095 = row is null;
            if (row is null) { row = new WarrantyWorkMst { OrgId = t.OrgId, ROWWorkCode = code, ModelCode = model }; db.WarrantyWorkMsts.Add(row); }
            if (!string.IsNullOrWhiteSpace(dto.ROWWID)) row.ROWWID = dto.ROWWID!.Trim();
            row.ROWWorkName = dto.ROWWorkName; row.AppTypeCode = dto.AppTypeCode; row.RateHour = dto.RateHour; row.RatePrice = dto.RatePrice; row.Price = dto.Price; row.VAT = dto.VAT; row.Remark = dto.Remark; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            // #1095: nhanh TAO ghi du 4 cot nhat ky; nhanh SUA chi ghi LogLUDateTime/LogLUBy.
            var by1095 = (partnerUserCode ?? "system").Trim(); var now1095 = DateTime.Now;
            if (isNew1095) { row.CreatedDate = now1095; row.CreatedBy = by1095; }
            row.LogLUDateTime = now1095; row.LogLUBy = by1095;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ROWWID, row.ROWWorkCode, row.ModelCode, row.FlagActive });
        }).RequireAuthorization();


        // Nháº­p hĂ ng loáº¡t tá»« Excel â€” port 1:1 nhĂ¡nh import cá»§a FrmMstWarrantyWorkMng.
        // Nguá»“n kiá»ƒm TOĂ€N Bá»˜ file trÆ°á»›c; gáº·p lá»—i lĂ  Dá»ªNG vĂ  KHĂ”NG lÆ°u gĂ¬ (return giá»¯a vĂ²ng láº·p).
        app.MapPost("/api/warrantyworkmsts/import", async (
            WarrantyWorkImportDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var lines = dto.Rows ?? new();
            if (lines.Count == 0) return Results.BadRequest(new { error = "File excel khĂ´ng cĂ³ dá»¯ liá»‡u!" });

            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var code = (line.ROWWorkCode ?? "").Trim();
                var model = (line.ModelCode ?? "").Trim();

                var lineError = ValidateWarrantyWorkLine(code, line.ROWWorkName, model, line.RateHour, line.RatePrice, line.Price, line.VAT, line.FlagActive);
                if (lineError is not null) return Results.BadRequest(new { row = i + 1, error = lineError });

                // â ï¸ Nguá»“n so trĂ¹ng CHá»ˆ theo mĂ£ cĂ´ng viá»‡c â€” váº¿ so ModelCode Ä‘Ă£ bá»‹ COMMENT.
                // NĂªn hai dĂ²ng cĂ¹ng mĂ£ CV nhÆ°ng khĂ¡c model VáºªN bá»‹ coi lĂ  trĂ¹ng.
                var duplicated = lines
                    .Where((other, otherIndex) => otherIndex != i)
                    .Any(other => string.Equals((other.ROWWorkCode ?? "").Trim(), code, StringComparison.OrdinalIgnoreCase));
                if (duplicated) return Results.BadRequest(new { row = i + 1, error = "MĂ£ cĂ´ng viá»‡c trong file excel bá»‹ trĂ¹ng láº·p!" });
            }

            var now = DateTime.Now;
            int added = 0, updated = 0;
            foreach (var line in lines)
            {
                var code = line.ROWWorkCode!.Trim().ToUpperInvariant();
                var model = (line.ModelCode ?? "").Trim().ToUpperInvariant();
                var row = await db.WarrantyWorkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWWorkCode == code && x.ModelCode == model);
                var isNewWw1178 = row is null;
                if (row is null)
                {
                    row = new WarrantyWorkMst { OrgId = t.OrgId, ROWWorkCode = code, ModelCode = model };
                    db.WarrantyWorkMsts.Add(row); added++;
                }
                else updated++;
                row.ROWWorkName = line.ROWWorkName; row.AppTypeCode = line.AppTypeCode;
                row.RateHour = line.RateHour; row.RatePrice = line.RatePrice;
                row.Price = line.Price; row.VAT = line.VAT; row.Remark = line.Remark;
                if (!string.IsNullOrWhiteSpace(line.FlagActive)) row.FlagActive = line.FlagActive!;
                row.UpdatedAt = now;
                // #1178 SUA BUG THAT: nguon Ser_MST_ROWarrantyWork_Save (BizCarSv.AssignmentOfWork.cs:4036, "Ham
                // CmCenter", goi tu Mst_Warranty_Work_Mng_Save cua nhanh import FrmMstWarrantyWorkMng) ghi du 4 cot
                // nhat ky khi TAO (:4360-4363) va CHI LogLUDateTime/LogLUBy khi SUA (:4230-4231, CreatedDate/CreatedBy
                // bi COMMENT o nhanh sua :4228-4229) â€” port cu (khac han /api/warrantyworkmsts don le da vĂ¡ #1095)
                // chua tung dong dau nao.
                var by1178 = (partnerUserCode ?? "system").Trim();
                if (isNewWw1178) { row.CreatedDate = now; row.CreatedBy = by1178; }
                row.LogLUDateTime = now; row.LogLUBy = by1178;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, updated, total = lines.Count, message = "Import thĂ nh cĂ´ng!" });
        }).RequireAuthorization();


        // #397 ĂP cĂ´ng viá»‡c báº£o hĂ nh cho Ä‘áº¡i lĂ½ â€” port `Ser_MST_ROWarrantyWork_Save_Dealer` (BizCarSv.AssignmentOfWork.cs:3523; WS LIVE).
        //   Má»—i ROWWorkCode: láº¥y dĂ²ng Ser_MST_ROWarrantyWork Äáº¦U TIĂN theo mĂ£ (nguá»“n khĂ´ng lá»c model â€” Rows[0]); khĂ´ng cĂ³ â‡’ nguá»“n vÄƒng
        //   IndexOutOfRange (rollback) â‡’ á»Ÿ Ä‘Ă¢y 400. TĂ¬m Ser_MST_Service SerCode = ROWWorkCode:
        //     CĂ“ â‡’ cáº­p nháº­t Model, SerName(=ROWWorkName), Price, Cost(=RatePrice), VAT, Note(=Remark), StdManHour(=RateHour), FlagWarranty=1, LogLU*;
        //     CHÆ¯A â‡’ táº¡o má»›i thĂªm SerCode, StdManHour rá»—ng â‡’ 1, DealerCode, SerTypeID=1, IsActive=1, CreatedBy + LogLU*.
        //   đŸ”´ Ghi nháº­n nguá»“n: guard Ser_RO_Create_NotFound_ROService_FlagWarranty (ZTemp.cs:6136) dĂ¹ng `select count(0)` â‡’ luĂ´n 1 dĂ²ng â‡’
        //      KHĂ”NG BAO GIá»œ cháº·n á»Ÿ LIVE â‡’ Cá» Ă khĂ´ng port (port theo Ă½ Ä‘á»‹nh sáº½ tá»« chá»‘i dá»¯ liá»‡u há»‡ tháº­t váº«n nháº­n).
        app.MapPost("/api/warrantyworkmsts/apply-dealer", async (WarrantyWorkDealerDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var codes = (dto.ROWWorkCodes ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x != "").Distinct().ToList();
            if (codes.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n cĂ´ng viá»‡c báº£o hĂ nh." });
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            int created = 0, updated = 0;
            foreach (var code in codes)
            {
                var w = await db.WarrantyWorkMsts.Where(x => x.OrgId == t.OrgId && x.ROWWorkCode == code).OrderBy(x => x.Id).FirstOrDefaultAsync();
                if (w is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y cĂ´ng viá»‡c báº£o hĂ nh {code}.", code = "Ser_MST_ROWarrantyWork_Save", ROWWorkCode = code });
                var s = await db.ServiceItemMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SerCode == code);
                if (s is null)
                {
                    s = new ServiceItemMst { OrgId = t.OrgId, SerCode = code, StdManHour = w.RateHour == 0 ? 1 : w.RateHour, DealerCode = dealer, SerTypeID = "1", FlagActive = "1", CreatedBy = who };
                    db.ServiceItemMsts.Add(s); created++;
                }
                else { s.StdManHour = w.RateHour; updated++; }
                s.Model = string.IsNullOrEmpty(w.ModelCode) ? null : w.ModelCode; s.SerName = w.ROWWorkName; s.Price = w.Price; s.Cost = w.RatePrice; s.Vat = w.VAT;
                s.Note = string.IsNullOrEmpty(w.Remark) ? null : w.Remark; s.FlagWarranty = "1"; s.LogLUDateTime = now; s.LogLUBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { dealer, created, updated });
        }).RequireAuthorization();


        // #397 Gá»  â€” port `Ser_MST_ROWarrantyWork_Delete_Dealer` (:5304): dá»‹ch vá»¥ SerCode = ROWWorkCode â‡’ FlagWarranty = 0 + LogLU* (khĂ´ng xoĂ¡ dĂ²ng).
        app.MapPost("/api/warrantyworkmsts/unapply-dealer", async (WarrantyWorkDealerDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var codes = (dto.ROWWorkCodes ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x != "").Distinct().ToList();
            if (codes.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n cĂ´ng viá»‡c báº£o hĂ nh." });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var rows = await db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId && codes.Contains(x.SerCode)).ToListAsync();
            foreach (var s in rows) { s.FlagWarranty = "0"; s.LogLUDateTime = now; s.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { unflagged = rows.Count });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyworkmsts/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.WarrantyWorkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            // #1131 cĂ¹ng luáº­t #1095: toggle = gá»i Ser_MST_ROWarrantyWork_Save nhĂ¡nh Sá»¬A (AssignmentOfWork.cs:4036,
            // dĂ²ng 4230/4243 luĂ´n ghi LogLUDateTime/LogLUBy khi cáº­p nháº­t báº£n ghi Ä‘Ă£ tá»“n táº¡i) â€” trÆ°á»›c Ä‘Ă³ bá»‹ bá» sĂ³t
            // vĂ¬ chá»‰ soi `_Delete` (xoĂ¡ cá»©ng, khĂ´ng liĂªn quan FlagActive) thay vĂ¬ soi Ä‘Ăºng `_Save`.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== #Round147 Äiá»u khoáº£n thanh toĂ¡n chiáº¿t kháº¥u/cĂ´ng ná»£ (PaymentTermMst â€” port 1:1 FrmMst_PaymentTerm, TCMotor DMSales.Foton/Admin/Product) =====
        app.MapGet("/api/paymenttermmsts", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.PaymentTermMsts.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.DCPType.Contains(q!) || x.DCPTypeName!.Contains(q!));
            var items = await qry.OrderBy(x => x.DCPType).Take(500)
                .Select(x => new { x.Id, x.DCPType, x.DCPTypeName, x.PaymentDueDays, x.GuaranteeDueDays, x.PaymentCLDueDays, x.PaymentNHSDueDays, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #Round147 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/paymenttermmsts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PaymentTermMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DCPType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_PaymentTerm_NotFound", code = c });
            return Results.Ok(new { row.Id, row.DCPType, row.DCPTypeName, row.PaymentDueDays, row.GuaranteeDueDays, row.PaymentCLDueDays, row.PaymentNHSDueDays, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/paymenttermmsts", async (PaymentTermMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.DCPType ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "DCPType", message = "ChÆ°a nháº­p mĂ£ Ä‘iá»u khoáº£n." });
            var name = (dto.DCPTypeName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "DCPTypeName", message = "ChÆ°a nháº­p tĂªn Ä‘iá»u khoáº£n." });
            if (dto.PaymentDueDays < 0 || dto.GuaranteeDueDays < 0 || dto.PaymentCLDueDays < 0 || dto.PaymentNHSDueDays < 0)
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_NOT_NUMERIC", message = "Sá»‘ ngĂ y Ä‘áº¿n háº¡n khĂ´ng Ä‘Æ°á»£c Ă¢m." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.PaymentTermMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DCPType == code);
            if (row is null)
            {
                row = new PaymentTermMst
                {
                    OrgId = t.OrgId,
                    DCPType = code,
                    DCPTypeName = name,
                    PaymentDueDays = dto.PaymentDueDays,
                    GuaranteeDueDays = dto.GuaranteeDueDays,
                    PaymentCLDueDays = dto.PaymentCLDueDays,
                    PaymentNHSDueDays = dto.PaymentNHSDueDays,
                    FlagActive = fa,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.PaymentTermMsts.Add(row);
                await db.SaveChangesAsync();
                return Results.Ok(new { row.Id, row.DCPType, row.DCPTypeName, row.PaymentDueDays, row.GuaranteeDueDays, row.PaymentCLDueDays, row.PaymentNHSDueDays, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = false });
            }
            row.DCPTypeName = name;
            row.PaymentDueDays = dto.PaymentDueDays;
            row.GuaranteeDueDays = dto.GuaranteeDueDays;
            row.PaymentCLDueDays = dto.PaymentCLDueDays;
            row.PaymentNHSDueDays = dto.PaymentNHSDueDays;
            row.FlagActive = fa;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DCPType, row.DCPTypeName, row.PaymentDueDays, row.GuaranteeDueDays, row.PaymentCLDueDays, row.PaymentNHSDueDays, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = true });
        }).RequireAuthorization();


        app.MapPost("/api/paymenttermmsts/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.PaymentTermMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_PaymentTerm_NotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DCPType, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/paymenttermmsts/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PaymentTermMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DCPType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_PaymentTerm_NotFound", code = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DCPType, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/paymenttermmsts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PaymentTermMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DCPType == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Mst_PaymentTerm_NotFound", code = c });
            db.PaymentTermMsts.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== TĂ¹y chá»n tiĂªu chuáº©n theo model+háº¡ng â€” â›” #379 Há»¢P NHáº¤T SONG SINH: CarStdOpt (Foton) â‰¡ CarStdOption (2010.HTC), cĂ¹ng báº£ng
        // Car_Std_Opt (TblCarStdOpt) + cĂ¹ng FrmStandarOption. Báº£n chuáº©n = CarStdOption. Route /api/carstdopts giá»¯ nguyĂªn tham sá»‘/hĂ¬nh JSON
        // nhÆ°ng Äá»ŒC/GHI báº£ng chuáº©n (cĂ¹ng mĂ n, cĂ¹ng luáº­t â‡’ bĂ­ danh, khĂ´ng pháº£i 400). Seeder Ä‘Ă£ chĂ©p dá»¯ liá»‡u cÅ© sang.
        app.MapGet("/api/carstdopts", async (AppDbContext db, ITenantContext t, string? model, bool? all) =>
        {
            var qry = db.CarStdOptions.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(model)) qry = qry.Where(x => x.ModelCode == model);
            var items = await qry.OrderBy(x => x.ModelCode).ThenBy(x => x.StdCode).Take(1000)
                .Select(x => new { x.Id, x.ModelCode, x.StdCode, x.StdDesc, x.GradeCode, x.GradeDesc, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1290 Â§12
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/carstdoptions" });
        }).RequireAuthorization();


        app.MapPost("/api/carstdopts", async (CarStdOptDto dto, AppDbContext db, ITenantContext t) =>
        {
            var model = (dto.ModelCode ?? "").Trim();
            var std = (dto.StdCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(model)) return Results.BadRequest(new { error = "ChÆ°a chá»n model." });
            if (string.IsNullOrWhiteSpace(std)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ tĂ¹y chá»n tiĂªu chuáº©n." });
            if (string.IsNullOrWhiteSpace(dto.StdDesc)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ´ táº£ tĂ¹y chá»n tiĂªu chuáº©n." });
            if (string.IsNullOrWhiteSpace(dto.GradeDesc)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ´ táº£ phĂ¢n cáº¥p." });
            var row = await db.CarStdOptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode.ToUpper() == model.ToUpper() && x.StdCode.ToUpper() == std.ToUpper());
            if (row is null) { row = new CarStdOption { OrgId = t.OrgId, ModelCode = model.ToUpperInvariant(), StdCode = std.ToUpperInvariant() }; db.CarStdOptions.Add(row); }
            row.StdDesc = dto.StdDesc; row.GradeCode = dto.GradeCode; row.GradeDesc = dto.GradeDesc; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ModelCode, row.StdCode, row.StdDesc, row.FlagActive });
        }).RequireAuthorization();


        app.MapPost("/api/carstdopts/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.CarStdOptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== Cáº¥u hĂ¬nh máº«u phá»¥ lá»¥c HÄ theo loáº¡i ÄH+HTTT+model (ContractTypeModel â€” port 1:1 FrmCtr_ContractTypeModel, TCMotor DMSales.Foton/Admin/Product) =====
        app.MapGet("/api/contracttypemodels", async (AppDbContext db, ITenantContext t, string? soType, string? pmtMethodNo, string? model, bool? all) =>
        {
            var qry = db.ContractTypeModels.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(soType)) qry = qry.Where(x => x.SOType == soType);
            if (!string.IsNullOrWhiteSpace(pmtMethodNo)) qry = qry.Where(x => x.PmtMethodNo == pmtMethodNo);
            if (!string.IsNullOrWhiteSpace(model)) qry = qry.Where(x => x.ModelCode == model);
            var items = await qry.OrderBy(x => x.SOType).ThenBy(x => x.ModelCode).Take(1000)
                .Select(x => new { x.Id, x.SOType, x.PmtMethodNo, x.ModelCode, x.ContractType, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1290 Â§12
            // #1724 â€” mpm_PmtMethodName (BizHTC.MasterData.cs:11686, join alias `mpm`): lĂ m giĂ u tĂªn hiá»ƒn thá»‹
            // tá»« category generic "PaymentMethod" Ä‘Ă£ thĂªm á»Ÿ MasterCatalog, KHĂ”NG lÆ°u trĂ¹ng cá»™t trĂªn entity.
            var pmtNames = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "PaymentMethod")
                .ToDictionaryAsync(m => m.Code, m => m.Name);
            var itemsOut = items.Select(x => new { x.Id, x.SOType, x.PmtMethodNo, PmtMethodName = pmtNames.TryGetValue(x.PmtMethodNo, out var n) ? n : null, x.ModelCode, x.ContractType, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
            return Results.Ok(new { count = items.Count, items = itemsOut });
        }).RequireAuthorization();


        app.MapGet("/api/contracttypemodels/{soType}/{pmtMethodNo}/{modelCode}", async (string soType, string pmtMethodNo, string modelCode, AppDbContext db, ITenantContext t) =>
        {
            var so = (soType ?? "").Trim().ToUpperInvariant();
            var pmt = (pmtMethodNo ?? "").Trim().ToUpperInvariant();
            var model = (modelCode ?? "").Trim().ToUpperInvariant();
            var row = await db.ContractTypeModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SOType == so && x.PmtMethodNo == pmt && x.ModelCode == model);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Ctr_ContractTypeModel_CheckDB_ContractTypeModelNotFound", message = "KhĂ´ng tĂ¬m tháº¥y cáº¥u hĂ¬nh máº«u phá»¥ lá»¥c há»£p Ä‘á»“ng." });
            var pmtName = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "PaymentMethod" && m.Code == row.PmtMethodNo).Select(m => m.Name).FirstOrDefaultAsync();
            return Results.Ok(new { row.Id, row.SOType, row.PmtMethodNo, PmtMethodName = pmtName, row.ModelCode, row.ContractType, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/contracttypemodels", async (ContractTypeModelDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var so = (dto.SOType ?? "").Trim().ToUpperInvariant();
            var pmt = (dto.PmtMethodNo ?? "").Trim().ToUpperInvariant();
            var model = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            var ctrType = (dto.ContractType ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(so) || string.IsNullOrWhiteSpace(pmt) || string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(ctrType))
                return Results.BadRequest(new { error = "ErrHTC.Ctr_ContractTypeModel_Save_Input_Ctr_ContractTypeModelTblInvalid", message = "Thiáº¿u thĂ´ng tin loáº¡i Ä‘Æ¡n hĂ ng, hĂ¬nh thá»©c thanh toĂ¡n, model hoáº·c loáº¡i há»£p Ä‘á»“ng." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Ctr_ContractTypeModel_CheckDB_FlagActiveNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.ContractTypeModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SOType == so && x.PmtMethodNo == pmt && x.ModelCode == model);
            if (row is null)
            {
                row = new ContractTypeModel
                {
                    OrgId = t.OrgId,
                    SOType = so,
                    PmtMethodNo = pmt,
                    ModelCode = model,
                    ContractType = ctrType,
                    FlagActive = fa,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.ContractTypeModels.Add(row);
            }
            else
            {
                row.ContractType = ctrType;
                row.FlagActive = fa;
                row.LogLUDateTime = now;
                row.LogLUBy = who;
                row.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SOType, row.PmtMethodNo, row.ModelCode, row.ContractType, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/contracttypemodels/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.ContractTypeModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Ctr_ContractTypeModel_CheckDB_ContractTypeModelNotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SOType, row.PmtMethodNo, row.ModelCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/contracttypemodels/{soType}/{pmtMethodNo}/{modelCode}/toggle", async (string soType, string pmtMethodNo, string modelCode, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var so = (soType ?? "").Trim().ToUpperInvariant();
            var pmt = (pmtMethodNo ?? "").Trim().ToUpperInvariant();
            var model = (modelCode ?? "").Trim().ToUpperInvariant();
            var row = await db.ContractTypeModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SOType == so && x.PmtMethodNo == pmt && x.ModelCode == model);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Ctr_ContractTypeModel_CheckDB_ContractTypeModelNotFound", soType = so, pmtMethodNo = pmt, modelCode = model });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SOType, row.PmtMethodNo, row.ModelCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapDelete("/api/contracttypemodels/{soType}/{pmtMethodNo}/{modelCode}", async (string soType, string pmtMethodNo, string modelCode, AppDbContext db, ITenantContext t) =>
        {
            var so = (soType ?? "").Trim().ToUpperInvariant();
            var pmt = (pmtMethodNo ?? "").Trim().ToUpperInvariant();
            var model = (modelCode ?? "").Trim().ToUpperInvariant();
            var row = await db.ContractTypeModels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SOType == so && x.PmtMethodNo == pmt && x.ModelCode == model);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.Ctr_ContractTypeModel_CheckDB_ContractTypeModelNotFound", soType = so, pmtMethodNo = pmt, modelCode = model });
            db.ContractTypeModels.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = new { soType = so, pmtMethodNo = pmt, modelCode = model } });
        }).RequireAuthorization();


        // ===== Tá»· lá»‡ duyá»‡t Ä‘Æ¡n hĂ ng tá»‘i Ä‘a theo Ä‘áº¡i lĂ½+model (RateApprOrderModelMax â€” port 1:1 FrmRateApprOrderModelMax, 2010.HTC/Admin/Dealer) =====
        app.MapGet("/api/rateapprordermodelmaxes", async (AppDbContext db, ITenantContext t, string? dealer, string? model, bool? all) =>
        {
            var qry = db.RateApprOrderModelMaxes.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(dealer)) qry = qry.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) qry = qry.Where(x => x.ModelCode == model);
            var items = await qry.OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).Take(1000).Select(x => new { x.Id, x.DealerCode, x.ModelCode, x.RateApprMax, x.FlagActive,
                x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #147 parity Mst_RateApprOrderModelMax
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/rateapprordermodelmaxes", async (RateApprOrderModelMaxDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var model = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(dealer)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });
            if (string.IsNullOrWhiteSpace(model)) return Results.BadRequest(new { error = "ChÆ°a chá»n model." });
            if (dto.RateApprMax < 0) return Results.BadRequest(new { error = "Tá»· lá»‡ duyá»‡t tá»‘i Ä‘a khĂ´ng Ä‘Æ°á»£c Ă¢m." });
            var row = await db.RateApprOrderModelMaxes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.ModelCode == model);
            if (row is null) { row = new RateApprOrderModelMax { OrgId = t.OrgId, DealerCode = dealer, ModelCode = model }; db.RateApprOrderModelMaxes.Add(row); }
            row.RateApprMax = dto.RateApprMax; row.UpdatedAt = DateTime.Now;
            // #1285 SUA BUG THAT: LogLUDateTime/LogLUBy truoc day chi ghi LUC TAO (trong khoi khoi tao `new`),
            // khong lam moi khi SUA - moc "sua gan nhat" luon la moc tao dau tien.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DealerCode, row.ModelCode, row.RateApprMax, row.FlagActive });
        }).RequireAuthorization();


        app.MapPost("/api/rateapprordermodelmaxes/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.RateApprOrderModelMaxes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();   // #1285 Â§12
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== Ná»™i dung cĂ´ng viá»‡c báº£o dÆ°á»¡ng (MaintWorkContent â€” port 1:1 FrmWorkContents, Admin/Maintenance 2010.HTC) =====
        app.MapGet("/api/maintworkcontents", async (AppDbContext db, ITenantContext t, string? q, string? item, string? active) =>
        {
            var query = db.MaintWorkContents.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.ContentCode.Contains(q!) || (x.Content != null && x.Content.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(item)) query = query.Where(x => x.ItemCode == item);
            if (active == "1" || active == "0") query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.ItemCode).ThenBy(x => x.DisplayOrder).Take(1000)
                .Select(x => new { x.Id, x.ContentCode, x.ItemCode, x.Content, x.DisplayOrder, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1291 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/maintworkcontents", async (MaintWorkContentDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.ContentCode ?? "").Trim();
            if (code == "") return Results.BadRequest(new { error = "Thiáº¿u mĂ£ ná»™i dung." });
            var c = await db.MaintWorkContents.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContentCode == code);
            if (c is null) { c = new MaintWorkContent { OrgId = t.OrgId, ContentCode = code }; db.MaintWorkContents.Add(c); }
            c.ItemCode = dto.ItemCode; c.Content = dto.Content; c.DisplayOrder = dto.DisplayOrder; c.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.ContentCode });
        }).RequireAuthorization();


        app.MapPost("/api/maintworkcontents/{code}/toggle", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.MaintWorkContents.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContentCode == code.Trim());
            if (c is null) return Results.NotFound(new { code });
            c.FlagActive = c.FlagActive == "1" ? "0" : "1"; c.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.ContentCode, c.FlagActive });
        }).RequireAuthorization();


        // ===== Quáº£n lĂ½ giĂ¡ vá»‘n phá»¥ tĂ¹ng (PartCostSnapshot â€” port 1:1 FrmPartCostManagement/FrmCaluCost/FrmReportHistoryCost, TCMotor) =====
        // GiĂ¡ vá»‘n bĂ¬nh quĂ¢n gia quyá»n THEO Ká»² â€” Ä‘Ăºng cĂ´ng thá»©c nguá»“n (biz Ser_PartCost_Calculate):
        //   AverageCost = (TGD + TGN) / (SLD + SLN)
        //     SLD/TGD = lÆ°á»£ng & giĂ¡ trá»‹ Tá»’N Äáº¦U Ká»² (phiáº¿u nháº­p TRÆ¯á»C FromDate)
        //     SLN/TGN = lÆ°á»£ng & giĂ¡ trá»‹ NHáº¬P TRONG Ká»²; TGN ÄĂƒ Gá»’M THUáº¾:
        //               sum(Price*Qty + VAT*0.01*Price*Qty)
        // Bá» trá»‘ng FromDate â‡’ nguá»“n máº·c Ä‘á»‹nh 1990-01-01 (tĂ­nh tá»« Ä‘áº§u, coi nhÆ° khĂ´ng cĂ³ tá»“n Ä‘áº§u ká»³).
        // ===== đŸ”´đŸ”´đŸ”´ #751 `SerGetToCCare` + `SerAverageCost` â€” HAI HĂ€M MĂ€ TĂN NĂ“I Dá»I =====
        // `SerGetToCCare` (`BizCarSv.Customer.cs:12916-13044` md5 `2d6c4dc2`, 116 dĂ²ng active) Â·
        // `SerAverageCost` (`BizCarSv.Inventory.Stock.cs:4225-4339` md5 `04aa6aba`) â†’ vá» bá»c, thĂ¢n tháº­t á»Ÿ
        // `ProcessSaveAverageCost02` (`:3992-4153` md5 `98d106d7`).
        //
        // đŸ”´đŸ”´đŸ”´ **`SerGetToCCare` TĂN LĂ€ "GET" NHÆ¯NG LĂ€ Má»˜T HĂ€M GHI, VĂ€ TRáº¢ Vá»€ Rá»–NG**
        //   ToĂ n bá»™ pháº§n "Save data" cá»§a nĂ³ Ä‘Ăºng bá»‘n dĂ²ng SQL:
        //     `--Update to dob`  /  `exec dbo.ProcCusToCareDoB @DealerCode=@@DealerCode ;`
        //   rá»“i `DataSet dsGetData = **new DataSet()**;` (rá»—ng) â†’ `MoveDataTable` â†’ `CommitSafety` â†’ return.
        //   â‡’ **Ba táº§ng gá»i sai tĂªn cĂ¹ng lĂºc**: tĂªn hĂ m nĂ³i "Get" Â· biáº¿n chá»©a cĂ¢u lá»‡nh tĂªn `strSql**Delete**`
        //     (chĂ©p tá»« má»™t hĂ m xoĂ¡) Â· cĂ²n viá»‡c tháº­t lĂ  **cháº¡y thá»§ tá»¥c cáº­p nháº­t ngĂ y sinh khĂ¡ch cáº§n chÄƒm sĂ³c**.
        //   â‡’ NgÆ°á»i gá»i nĂ o chá» dá»¯ liá»‡u tráº£ vá» sáº½ nháº­n DataSet rá»—ng vĂ  hiá»ƒu lĂ  "khĂ´ng cĂ³ khĂ¡ch nĂ o cáº§n chÄƒm sĂ³c",
        //     trong khi hĂ m vá»«a **ghi** xong. ÄĂ¢y lĂ  dáº¡ng nguy hiá»ƒm hÆ¡n #741/#744 (á»Ÿ Ä‘Ă³ chá»‰ nhĂ£n log sai).
        //   đŸ”´ **Ná»¢ KHĂ”NG THá»‚ PORT 1:1**: toĂ n bá»™ nghiá»‡p vá»¥ náº±m trong **stored procedure `dbo.ProcCusToCareDoB`**,
        //     khĂ´ng cĂ³ trong mĂ£ C# â‡’ MiniHTC **khĂ´ng thá»ƒ tĂ¡i hiá»‡n**. Ghi ná»£, khĂ´ng Ä‘oĂ¡n ná»™i dung proc (#738).
        //   â ï¸ **Tham sá»‘ viáº¿t `@DealerCode=@@DealerCode`** â€” hai dáº¥u `@`, vĂ  DAL Ä‘Æ°á»£c truyá»n cáº·p `"@@DealerCode", strDealerCode`.
        //     Trong T-SQL `@@` lĂ  tiá»n tá»‘ **biáº¿n há»‡ thá»‘ng**, nĂªn náº¿u DAL bind báº±ng `SqlParameter` thĂ¬ tĂªn nĂ y khĂ´ng há»£p lá»‡;
        //     nĂ³ chá»‰ cháº¡y Ä‘Æ°á»£c náº¿u DAL **thay chuá»—i** trÆ°á»›c khi gá»­i. ÄĂºng há» báº«y "trá»™n placeholder vá»›i tham sá»‘ runtime".
        //     CĂ¡ch kiá»ƒm chá»©ng: báº­t `_bDebugMode` vĂ  Ä‘á»c `strSql_SerGetToCCare` mĂ  `myDebug_SaveSql` ghi láº¡i.
        //   âª `#region // Check` **rá»—ng hoĂ n toĂ n** â€” trĂ­ch trá»n region chá»‰ ra hai dĂ²ng `#region`/`#endregion`
        //     (Ä‘á»§ Ä‘iá»u kiá»‡n #403 Ä‘á»ƒ tuyĂªn bá»‘). Dáº¡ng (d) cá»§a #728.
        //
        // đŸ”´đŸ”´ **`SerAverageCost`: BA Báº¢N, Má»˜T Báº¢N CHáº¾T â€” Äáº¾M NGÆ¯á»œI Gá»ŒI CHá»¨ Äá»ªNG ÄOĂN THEO TĂN**
        //   `grep -rnoE "ProcessSaveAverageCost[0-9]*\("` toĂ n táº§ng cho:
        //     `â€¦**01**` (`:3953`, 36 dĂ²ng): **6 nÆ¡i gá»i**, táº¥t cáº£ tá»« `BizCarSv.Inventory.StockIn.cs` (Ä‘Æ°á»ng nháº­p kho) â‡’ Sá»NG
        //     `â€¦**02**` (`:3992`, 154 dĂ²ng): **1 nÆ¡i gá»i** â€” chĂ­nh `SerAverageCost` (`:4286`) â‡’ Sá»NG
        //     `â€¦` **báº£n tráº§n** (`:4154`, 62 dĂ²ng active): **KHĂ”NG AI Gá»ŒI** â‡’ **CHáº¾T** (váº«n biĂªn dá»‹ch, váº«n náº±m trong DLL).
        //   â‡’ Báº£n tráº§n khĂ´ng cĂ³ háº­u tá»‘ láº¡i lĂ  báº£n cháº¿t â€” ngÆ°á»£c vá»›i trá»±c giĂ¡c "báº£n gá»‘c lĂ  báº£n chĂ­nh". CĂ¹ng bĂ i há»c vá»›i
        //     `Ser_App_GetForTab` (hĂ ng Ä‘á»£i ghi hai báº£n ngĂ y, báº£n LIVE láº¡i lĂ  báº£n thá»© ba).
        //   âª **HAI Báº¢N Sá»NG KHĂ”NG GHI DB KHO, VĂ€ CHĂNG NHáº¤T QUĂN Vá»I NHAU** â‡’ chá»§ Ă½, khĂ´ng pháº£i bá» sĂ³t:
        //     `01` cĂ³ `#region // Insert Ser_PartCost In Data WH` mĂ  **thĂ¢n chá»‰ lĂ  má»™t dĂ²ng comment cá»¥t `// k Update Vi`**;
        //     `02` thĂ¬ `_dbWH` = **0 láº§n**. Hai hĂ m, hai cĂ¡ch viáº¿t, cĂ¹ng má»™t káº¿t quáº£ â‡’ Ă¡p Ä‘Ăºng láº­p luáº­n #749
        //     (báº±ng chá»©ng lĂ  **tĂ­nh Ä‘á»‘i xá»©ng**, khĂ´ng pháº£i dáº¥u `//`). NhÆ°ng ghi láº¡i vĂ¬ lá»i giáº£i thĂ­ch **bá»‹ cáº¯t cá»¥t giá»¯a chá»«ng**
        //     â€” ngÆ°á»i sau Ä‘á»c `// k Update Vi` sáº½ khĂ´ng biáº¿t "vĂ¬" cĂ¡i gĂ¬.
        // đŸ“Œ `/api/partcosts/calculate` (port tá»« Form) Ä‘Ă£ cĂ³ â‡’ pháº§n giĂ¡ vá»‘n chá»‰ vĂ¡ cá», KHĂ”NG viáº¿t endpoint thá»© hai.
        // ===== đŸ”´đŸ”´đŸ”´ #752 `DMSWROGet` + `CommonGetMixItem` â€” Cá»”NG RA CHO DMS & Bá»˜ TIá»†N ĂCH CHUNG =====
        // `DMSWROGet` (`BizCarSv.Service01.cs:14633-14826` md5 `664661b9`, 177 dĂ²ng) Â·
        // `CommonGetMixItem` (`BizCarSv.Common.cs:981-1098` md5 `9754c2f6`, 112 dĂ²ng).
        // BÆ¯á»C 3B Ä‘áº·c biá»‡t: `BizCarSv.Common.cs` **khĂ¡c nhau giá»¯a hai mĂ¡y** (2408 dĂ²ng á»Ÿ 150 vs 1742 á»Ÿ laptop),
        //   nhÆ°ng trĂ­ch riĂªng hĂ m `CommonGetMixItem` thĂ¬ md5 **giá»‘ng há»‡t** (`9754c2f6â€¦`), cĂ¹ng á»Ÿ dĂ²ng 981-1098.
        //   â‡’ ChĂªnh lá»‡ch 666 dĂ²ng náº±m á»Ÿ hĂ m khĂ¡c; hĂ m nĂ y an toĂ n Ä‘á»ƒ port.
        //
        // đŸ”´đŸ”´đŸ”´ **`DMSWROGet` GHĂ‰P XE THEO Cáº¢ `CusID` â‡’ XE Äá»”I CHá»¦ LĂ€ Máº¤T Sáº CH Lá»†NH Sá»¬A CHá»®A CÅ¨**
        //     `join ser_car car with(nolock) on r.CarID = car.CarID **and r.cusid = car.cusid**`
        //   `Ser_Car.CusID` lĂ  **chá»§ xe HIá»†N Táº I**, cĂ²n `Ser_RO.CusID` lĂ  chá»§ xe **lĂºc láº­p lá»‡nh**. Xe sang tĂªn thĂ¬ hai
        //   giĂ¡ trá»‹ lá»‡ch nhau vÄ©nh viá»…n â‡’ má»i RO trÆ°á»›c ngĂ y sang tĂªn **rÆ¡i khá»i káº¿t quáº£** (join lĂ  INNER).
        //   â‡’ Äá»‘i tĂ¡c DMS gá»i API nĂ y sáº½ tháº¥y lá»‹ch sá»­ sá»­a chá»¯a cá»§a xe **cá»¥t máº¥t pháº§n trÆ°á»›c khi Ä‘á»•i chá»§**.
        //
        // đŸ”´đŸ”´đŸ”´ **JOIN KHĂ”NG CĂ“ `DealerCode` â€” VĂ€ #750 CHá»¨NG MINH ÄĂ“ LĂ€ Rá»¦I RO THáº¬T, KHĂ”NG PHáº¢I SUY DIá»„N**
        //   Hai join `ser_customer` / `ser_car` chá»‰ khá»›p `CusID` / `CarID`, **khĂ´ng** kĂ¨m `DealerCode`.
        //   CĂ¢u há»i: `CarID` cĂ³ duy nháº¥t toĂ n há»‡ khĂ´ng? **CĂ³ cĂ¢u tráº£ lá»i tá»« #750**: `SerCarDelete` xoĂ¡ báº±ng
        //     `where DealerCode = @DealerCode **and** CarID = @CarID` â€” náº¿u `CarID` Ä‘Ă£ duy nháº¥t toĂ n cá»¥c thĂ¬ thĂªm
        //     `DealerCode` lĂ  thá»«a. Viá»‡c hĂ m xoĂ¡ pháº£i dĂ¹ng **cáº£ hai** khoĂ¡ cho tháº¥y `CarID` **chá»‰ duy nháº¥t trong pháº¡m vi
        //     má»™t Ä‘áº¡i lĂ½** â‡’ join á»Ÿ Ä‘Ă¢y **cĂ³ thá»ƒ ghĂ©p lá»‡nh sá»­a chá»¯a cá»§a Ä‘áº¡i lĂ½ A vá»›i xe/khĂ¡ch cá»§a Ä‘áº¡i lĂ½ B**.
        //   đŸ“Œ ÄĂ¢y lĂ  kiá»ƒu káº¿t luáº­n chá»‰ rĂºt ra Ä‘Æ°á»£c khi **Ä‘á»c hai hĂ m á»Ÿ hai file khĂ¡c nhau rá»“i Ä‘á»‘i chiáº¿u**; Ä‘á»c riĂªng
        //     `DMSWROGet` thĂ¬ chá»‰ tháº¥y "thiáº¿u Ä‘iá»u kiá»‡n", khĂ´ng biáº¿t nĂ³ cĂ³ háº¡i hay khĂ´ng.
        //
        // đŸ”´đŸ”´ **`top 100` KHĂ”NG `ORDER BY`** (#415): 100 dĂ²ng **báº¥t ká»³** theo Ă½ bá»™ tá»‘i Æ°u. ÄĂ¢y lĂ  API cho Ä‘á»‘i tĂ¡c,
        //   nĂªn Ä‘á»‘i tĂ¡c nháº­n má»™t táº­p **khĂ´ng xĂ¡c Ä‘á»‹nh vĂ  khĂ´ng láº·p láº¡i Ä‘Æ°á»£c** giá»¯a hai láº§n gá»i cĂ¹ng tham sá»‘.
        // đŸ”´ **Hai khá»‘i `if/else` giá»‘ng há»‡t nhau, kiá»ƒm cĂ¹ng má»™t Ä‘iá»u kiá»‡n**, chá»‰ khĂ¡c chuá»—i bá»‹ bĂ³c:
        //     `if (rá»—ng) {} else strRONoâ€¦ = strRONoâ€¦.Replace("**LS-**", "");` rá»“i láº·p láº¡i y nguyĂªn vá»›i `"**BG-**"`.
        //   `Replace` bĂ³c **má»i** láº§n xuáº¥t hiá»‡n, khĂ´ng chá»‰ tiá»n tá»‘ â‡’ sá»‘ lá»‡nh chá»©a `LS-`/`BG-` á»Ÿ giá»¯a cÅ©ng bá»‹ cáº¯t.
        // đŸ”´ `with(nolock)` viáº¿t **thĂ´** trĂªn cáº£ bá»‘n báº£ng (khĂ´ng qua marker `--//[mylock]` nhÆ° pháº§n cĂ²n láº¡i cá»§a há»‡)
        //   â‡’ Ä‘á»‘i tĂ¡c DMS Ä‘á»c Ä‘Æ°á»£c cáº£ dá»¯ liá»‡u **chÆ°a commit**. âª `case â€¦ else N'KhĂ´ng xĂ¡c Ä‘á»‹nh'` thĂ¬ **khĂ´ng nuá»‘t dĂ²ng** â€” Ä‘Ăºng.
        // đŸ”´ `convert(nvarchar, r.CheckInDate, **23**)` â‡’ style 23 lĂ  `yyyy-mm-dd`: **máº¥t pháº§n giá»** cá»§a cáº£ ba má»‘c thá»i gian.
        //
        // đŸ”´đŸ”´ **`CommonGetMixItem` â€” BA NGUá»’N THá»œI GIAN KHĂC NHAU NĂP SAU BA CĂI TĂN Gáº¦N GIá»NG NHAU**:
        //     `GetTDate`     â†’ `myUtils_GetParamsRaw("TDate")`            â‡’ láº¥y tá»« **tham sá»‘ cáº¥u hĂ¬nh**
        //     `GetTDateTime` â†’ `DateTime.Now`                              â‡’ Ä‘á»“ng há»“ **mĂ¡y chá»§ á»©ng dá»¥ng**
        //     `GetDateTimeDB`â†’ `TDALUtils.DBUtils.GetDateTime(_dbMain)`    â‡’ Ä‘á»“ng há»“ **mĂ¡y chá»§ CSDL**
        //   TĂªn gá»i gá»£i Ă½ "cĂ¹ng nguá»“n, khĂ¡c Ä‘á»™ chi tiáº¿t" nhÆ°ng thá»±c cháº¥t lĂ  **ba nguá»“n Ä‘á»™c láº­p** cĂ³ thá»ƒ lá»‡ch nhau.
        //   MĂ£ láº¡ thĂ¬ `throw` (`CommonGetMixItem_InvalidMixCode`) â‡’ âª cĂ³ guard, Ä‘Ăºng.
        // âªâª **Ă‚M TĂNH QUAN TRá»ŒNG â€” `GetNewId` KHĂ”NG bá»‹ há»ng bá»Ÿi `RollbackSafety`, dĂ¹ nhĂ¬n ráº¥t giá»‘ng lá»—i**:
        //   Chuá»—i gá»i lĂ  `CommonGetMixItem` â†’ `myCommon_GetNewId(**_dbMain**, "Seq_Id", "")` â†’ `myUtils_GetSeqRaw`, mĂ 
        //   `_dbMain` **Ä‘ang trong transaction** vĂ  nhĂ¡nh `Return Good` gá»i **`RollbackSafety(_dbMain)`**. Tham sá»‘ láº¡i tĂªn lĂ 
        //   `dbMain_**SeqAutoCommit**` â‡’ thoáº¡t Ä‘á»c lĂ  "truyá»n nháº§m handle, sá»‘ cáº¥p ra bá»‹ rollback â‡’ trĂ¹ng ID".
        //   Äá»c tiáº¿p thĂ¢n `myUtils_GetSeqRaw` thĂ¬ tháº¥y nĂ³ cháº¡y `insert into Seq_Id values (null); delete â€¦ where AutoID = @@Identity;`
        //   `select @@Identity Tid;` â€” tá»©c **chá»‰ mÆ°á»£n bá»™ Ä‘áº¿m IDENTITY** lĂ m nguá»“n sá»‘. MĂ  **IDENTITY cá»§a SQL Server KHĂ”NG
        //   quay láº¡i khi rollback** (Ä‘áº·c tĂ­nh "identity gap"). â‡’ Rollback **khĂ´ng** cáº¥p láº¡i sá»‘ cÅ© â‡’ **khĂ´ng trĂ¹ng**.
        //   â‡’ Thiáº¿t káº¿ nĂ y **cá»‘ Ă½ dá»±a vĂ o** tĂ­nh cháº¥t Ä‘Ă³, vĂ  `delete` giá»¯ cho báº£ng luĂ´n rá»—ng. **KHĂ”NG pháº£i bug.**
        //   đŸ“Œ Ghi ra vĂ¬ Ä‘Ă¢y lĂ  ca suĂ½t over-claim rĂµ nháº¥t trong loáº¡t vá»«a qua: bá»‘n tĂ­n hiá»‡u Ä‘á»u chá»‰ vá» "lá»—i"
        //     (tĂªn tham sá»‘, transaction, rollback, `@@Identity`) mĂ  káº¿t luáº­n Ä‘Ăºng láº¡i lĂ  "an toĂ n".
        // đŸ”´ **NHÆ¯NG `strPrefix` THĂŒ CHáº¾T THáº¬T**: `myCommon_GetNewId` nháº­n `string strPrefix` rá»“i dá»±ng chuá»—i báº±ng
        //     `string.Format("{0}{1}.{2:000}", **""** /*strPrefix*/, DateTime.Nowâ€¦, nSeq % 1000)`
        //   â‡’ tham sá»‘ **bá»‹ thay báº±ng chuá»—i rá»—ng ngay táº¡i chá»— dĂ¹ng**, chĂº thĂ­ch `//strPrefix` náº±m ngay cáº¡nh. Má»i nÆ¡i
        //   truyá»n tiá»n tá»‘ Ä‘á»u bá»‹ bá» im láº·ng (há» #461: tham sá»‘ Ä‘i háº¿t cĂ¡c táº§ng rá»“i khĂ´ng ai dĂ¹ng).
        // â ï¸ Rá»§i ro cĂ²n láº¡i cá»§a `GetNewId`: khoĂ¡ lĂ  `yyyyMMdd.HHmmss` + `nSeq % 1000` â‡’ **trĂ¹ng náº¿u trong CĂ™NG má»™t giĂ¢y
        //   cĂ³ hai lá»i gá»i mĂ  sá»‘ thá»© tá»± lá»‡ch Ä‘Ăºng bá»™i 1000**. NgÆ°á»¡ng an toĂ n â‰ˆ 1000 lá»i gá»i/giĂ¢y.
        // đŸ“Œ Mini: `GET /api/dms/wro` giá»¯ 1:1 cáº£ bá»‘n báº«y cá»§a nguá»“n vĂ  tráº£ cá» cho tá»«ng cĂ¡i.
        app.MapGet("/api/dms/wro", async (AppDbContext db, ITenantContext t, string? roNo, string? plateNo, string? dealer) =>
        {
            var rn = (roNo ?? "").Trim();
            // Nguá»“n bĂ³c "LS-" rá»“i "BG-" báº±ng Replace (má»i vá»‹ trĂ­, khĂ´ng chá»‰ tiá»n tá»‘). Giá»¯ nguyĂªn hĂ nh vi.
            if (rn.Length > 0) { rn = rn.Replace("LS-", "").Replace("BG-", ""); }
            var qy = db.RepairOrders.Where(r => r.OrgId == t.OrgId);
            if (rn.Length > 0) qy = qy.Where(r => r.RONo == rn);
            if (!string.IsNullOrWhiteSpace(dealer)) { var dl = dealer!.Trim().ToUpperInvariant(); qy = qy.Where(r => r.DealerCode == dl); }
            // Nguá»“n: INNER join ser_customer + INNER join ser_car ON CarID **vĂ ** CusID â‡’ giá»¯ 1:1 (ká»ƒ cáº£ viá»‡c nuá»‘t dĂ²ng).
            var joined = from r in qy
                         join cu in db.ServiceCustomers.Where(x => x.OrgId == t.OrgId) on r.CusID equals cu.CusCode
                         join ca in db.ServiceCars.Where(x => x.OrgId == t.OrgId)
                             on new { C = r.CarID, U = r.CusID } equals new { C = ca.CarID, U = ca.CusID }
                         select new { r, cu, ca };
            if (!string.IsNullOrWhiteSpace(plateNo)) { var pl = plateNo!.Trim().ToUpperInvariant(); joined = joined.Where(z => z.ca.PlateNo == pl); }
            var raw = await joined.Take(100).Select(z => new { z.r.RONo, cu = z.cu.CusName, z.ca.PlateNo, z.ca.ModelCode, z.r.CheckInDate, z.r.PlanedDeliveryDate, z.r.ActualDeliveryDate, z.r.Status }).ToListAsync();
            var rows = raw.Select(z => new
            {
                z.RONo, cusName = z.cu, z.PlateNo, modelCode = z.ModelCode,
                // Nguá»“n convert(...,23) â‡’ chá»‰ ngĂ y, máº¥t giá». Giá»¯ 1:1.
                checkInDate = z.CheckInDate?.ToString("yyyy-MM-dd"),
                planedDeliveryDate = z.PlanedDeliveryDate?.ToString("yyyy-MM-dd"),
                actualDeliveryDate = z.ActualDeliveryDate?.ToString("yyyy-MM-dd"),
                rawStatus = z.Status,
                status = DmsWroStatusLabel(z.Status),
            }).ToList();
            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                sourceTop100WithoutOrderBy = "nguon SELECT top 100 ... khong ORDER BY => 100 dong BAT KY, khong lap lai duoc giua hai lan goi",
                sourceJoinsCarByCusIdToo = "nguon join ser_car on r.CarID=car.CarID and r.cusid=car.cusid => xe doi chu thi RO cu BIEN MAT",
                sourceJoinsWithoutDealerCode = "join khong kem DealerCode; #750 cho thay SerCarDelete phai dung DealerCode+CarID => CarID chi duy nhat trong pham vi dai ly => co the ghep cheo dai ly",
                sourceUsesRawNolock = "with(nolock) tho tren ca 4 bang => doi tac DMS doc duoc du lieu chua commit",
                sourceConvertStyle23DropsTime = "convert(nvarchar, ..., 23) => mat gio o ca ba moc thoi gian",
            });
        }).RequireAuthorization();

        app.MapPost("/api/customercare/refresh-dob", async (AppDbContext db, ITenantContext t, string? dealer) =>
        {
            if (string.IsNullOrWhiteSpace(dealer)) return Results.BadRequest(new { error = "Cáº§n mĂ£ Ä‘áº¡i lĂ½." });
            // đŸ“Œ Ná»¢ #751: nguá»“n chá»‰ `exec dbo.ProcCusToCareDoB @DealerCode=â€¦` â€” nghiá»‡p vá»¥ náº±m TRá»ŒN trong stored procedure,
            //   khĂ´ng cĂ³ trong mĂ£ C#. KhĂ´ng bá»‹a ná»™i dung proc; endpoint nĂ y cĂ´ng bá»‘ Ä‘Ăºng tĂ¬nh tráº¡ng Ä‘Ă³.
            await Task.CompletedTask;
            return Results.Ok(new
            {
                dealer = dealer!.Trim().ToUpperInvariant(),
                applied = false,
                notPortable = "NO: nghiep vu nam tron trong stored procedure dbo.ProcCusToCareDoB, khong co trong ma C# => MiniHTC chua tai hien duoc",
                sourceNameSaysGetButItWrites = "SerGetToCCare ten la Get nhung chi exec mot proc CAP NHAT roi tra DataSet RONG; bien chua cau lenh con ten strSqlDelete",
                sourceParamHasDoubleAt = "nguon viet @DealerCode=@@DealerCode va bind cap \"@@DealerCode\" => chi chay duoc neu DAL THAY CHUOI, khong phai bind SqlParameter",
                sourceCheckRegionEmpty = "#region // Check rong hoan toan (dang d cua #728)",
            });
        }).RequireAuthorization();

        app.MapPost("/api/partcosts/calculate", async (
            PartCostCalculateDto? dto, AppDbContext db, ITenantContext t) =>
        {
            var fromDate = dto?.FromDate ?? new DateTime(1990, 1, 1);
            var toDate = dto?.ToDate ?? DateTime.Today;
            if (toDate < fromDate) return Results.BadRequest(new { error = "NgĂ y cuá»‘i ká»³ pháº£i >= ngĂ y Ä‘áº§u ká»³." });
            // Nguá»“n chá»‘t má»‘c cuá»‘i ká»³ tá»›i Háº¾T NGĂ€Y: CalculateDateTime = ToDate + " 23:59:59".
            var toDateEndOfDay = toDate.Date.AddDays(1).AddTicks(-1);
            // #992: nguá»“n `Ser_PartCost_Calculate`/`SerAverageCost` LUĂ”N nháº­n vĂ  lá»c theo `strDealerCode` â€” port cÅ©
            // tĂ­nh gá»™p CHUNG má»i Ä‘áº¡i lĂ½ trong cĂ¹ng Org, sai pháº¡m vi so vá»›i nguá»“n khi Org cĂ³ nhiá»u Ä‘áº¡i lĂ½.
            var dealerCode = (dto?.DealerCode ?? "").Trim();
            if (dealerCode.Length == 0) return Results.BadRequest(new { error = "Can DealerCode â€” nguon Ser_PartCostCalculateGet/SerAverageCost luon loc theo dai ly." });

            var confirmedStockInIds = db.PartStockIns
                .Where(o => o.OrgId == t.OrgId && o.Status == "3" && o.DealerCode == dealerCode)
                .Select(o => o.Id);

            var stockInLines = await (
                from line in db.PartStockInLines.Where(l => l.OrgId == t.OrgId && confirmedStockInIds.Contains(l.StockInId))
                join header in db.PartStockIns.Where(o => o.OrgId == t.OrgId) on line.StockInId equals header.Id
                select new { line.PartCode, line.PartName, line.Quantity, line.Price, Vat = line.VAT, header.StockInDate }).ToListAsync();

            // GiĂ¡ trá»‹ má»™t dĂ²ng nháº­p ÄĂƒ Gá»’M THUáº¾ â€” Ä‘Ăºng biá»ƒu thá»©c TGN cá»§a nguá»“n.
            static decimal StockInLineValue(decimal quantity, decimal price, decimal vat)
                => quantity * price + vat * 0.01m * price * quantity;

            var openingLines = stockInLines.Where(l => l.StockInDate < fromDate).ToList();
            var inPeriodLines = stockInLines.Where(l => l.StockInDate >= fromDate && l.StockInDate <= toDateEndOfDay).ToList();

            var partCodes = openingLines.Select(l => l.PartCode).Concat(inPeriodLines.Select(l => l.PartCode)).Distinct().ToList();
            if (partCodes.Count == 0) return Results.Ok(new { calculated = 0, message = "ChÆ°a cĂ³ phiáº¿u nháº­p Ä‘Ă£ duyá»‡t Ä‘á»ƒ tĂ­nh giĂ¡ vá»‘n." });

            // Nguá»“n chá»‰ tĂ­nh phá»¥ tĂ¹ng Ä‘ang hiá»‡u lá»±c (p.IsActive = '1') Cá»¦A ÄĂNG Äáº I LĂ Ä‘ang chá»n.
            var activeParts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1" && p.DealerCode == dealerCode).ToListAsync();
            var partByCode = activeParts.ToDictionary(p => p.PartCode, p => p);

            var now = DateTime.Now;
            int calculated = 0, updated = 0;
            foreach (var partCode in partCodes)
            {
                if (!partByCode.TryGetValue(partCode, out var part)) continue;

                var opening = openingLines.Where(l => l.PartCode == partCode).ToList();
                var inPeriod = inPeriodLines.Where(l => l.PartCode == partCode).ToList();

                var openingQty = opening.Sum(l => l.Quantity);
                var openingValue = opening.Sum(l => StockInLineValue(l.Quantity, l.Price, l.Vat));
                var inQty = inPeriod.Sum(l => l.Quantity);
                var inValue = inPeriod.Sum(l => StockInLineValue(l.Quantity, l.Price, l.Vat));

                var totalQty = openingQty + inQty;
                var totalValue = openingValue + inValue;
                // Nguá»“n lá»c `(op.SLD != 0 or si.SLN != 0)` â€” vá»«a bá» dĂ²ng vĂ´ nghÄ©a, vá»«a CHáº¶N CHIA 0.
                if (totalQty == 0) continue;

                var averageCost = Math.Round(totalValue / totalQty, 2);
                db.PartCostSnapshots.Add(new PartCostSnapshot
                {
                    OrgId = t.OrgId, PartCode = partCode, DealerCode = dealerCode,   // #992
                    PartName = inPeriod.FirstOrDefault()?.PartName ?? opening.FirstOrDefault()?.PartName,
                    AverageCost = averageCost,
                    OpeningQty = openingQty, OpeningValue = openingValue,
                    InQty = inQty, InValue = inValue,
                    TotalQty = totalQty, TotalValue = totalValue,
                    FromDate = fromDate, ToDate = toDate, Method = "Average", CalculatedAt = now
                });
                part.Cost = averageCost;
                updated++; calculated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                calculated, partsUpdated = updated, fromDate, toDate, dealerCode,
                // ===== #992: `Ser_PartCostCalculateGet` (LIVE, `BizCarSv.Inventory.Stock.cs:4385`) =====
                dealerScopeAddedAt992 = "#992: nguon LUON loc theo strDealerCode (bang Ser_PartCost_Calculate.DealerCode) â€” port truoc day tinh GOP CHUNG moi dai ly trong cung Org. Nay bat buoc dealerCode + loc ServiceParts/StockIn theo dung dai ly, va ghi DealerCode vao PartCostSnapshot de xem lai lich su/lo tinh gan nhat theo GET /api/report/cost-calculate-history",
                // ===== đŸ”´đŸ”´đŸ”´ #829 TRáº¢ Lá»œI CĂ‚U Há»I Bá» NGá» á» #828: `strPartId` CHáº¾T VĂŒ HĂ€M TĂNH CHO **Táº¤T Cáº¢** =====
                sourcePartIdIsAcceptedButNeverPassedDown = "#829: SerAverageCost (Inventory.Stock.cs:4225-4339 md5 4e550368) nhan string strPartId trong chu ky nhung loi goi than that la ProcessSaveAverageCost02(ref alParamsCoupleError, strFromDate, strToDate, strDealerCode, strCreatedDate) â€” KHONG co strPartId. #751 da xac dinh day la VO BOC; nay biet them: tham so ma phu tung KHONG duoc truyen xuong",
                realScopeIsAllPartsOfDealer = "#829 HE QUA THAT: ham tinh lai gia von binh quan cho TOAN BO phu tung cua dai ly trong khoang ngay, KHONG phai cho mot ma. Man hinh cho nguoi dung chon MOT phu tung roi bam Tinh gia von => he thong tinh lai gia von cho TAT CA phu tung trong ky. Voi nghiep vu TIEN, tac dong rong hon nhieu so voi dieu nguoi dung tuong",
                partIdNotEvenInErrorLog = "#829: strPartId cung KHONG vao alParamsCoupleError => khi loi, nhat ky khong ghi ma phu tung nguoi dung chon",
                legacyRemnantOfOlderDesign = "#829: strPartId la TAN DU cua thiet ke cu (tinh theo tung ma). Chu ky con giu, than thi da chuyen sang tinh theo ky + dai ly â€” khong ai go tham so di",
                twoMachinesVerified829 = "#829 BUOC 3B: md5 chuan hoa SerAverageCost tren may 150 = 4e550368 KHOP laptop",
            });
        }).RequireAuthorization();


        // GiĂ¡ vá»‘n hiá»‡n táº¡i theo mĂ£ PT (snapshot má»›i nháº¥t má»—i mĂ£).
        app.MapGet("/api/partcosts", async (AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var qry = db.PartCostSnapshots.Where(x => x.OrgId == t.OrgId);
            // #992: PartCostSnapshot nay co DealerCode â€” loc theo dai ly de tranh gop nham hai dai ly cung ma PT.
            if (!string.IsNullOrWhiteSpace(dealerCode)) qry = qry.Where(x => x.DealerCode == dealerCode);
            var snaps = await qry.AsNoTracking().ToListAsync();
            var rows = snaps.GroupBy(x => new { x.PartCode, x.DealerCode }).Select(g => g.OrderByDescending(x => x.Id).First())
                .Select(x => new { x.PartCode, x.PartName, x.DealerCode, x.AverageCost, x.OpeningQty, x.OpeningValue, x.InQty, x.InValue, x.TotalQty, x.TotalValue, x.FromDate, x.ToDate, calculatedAt = x.CalculatedAt.ToString("yyyy-MM-dd HH:mm"), x.Method })   // #1267 Â§12
                .OrderBy(x => x.PartCode).ToList();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        // ===== đŸ”´ #1504 GIĂ Vá»N BĂŒNH QUĂ‚N THEO LĂ” NHáº¬P â€” `Ser_PartAverCostGet` =====
        // Nguá»“n: `BizCarSv.Inventory.Stock.cs:4320 Ser_PartAverCostGet` â†’ thĂ¢n tháº­t `BuildGetAverageCost01` (`:3658`).
        //   LIVE (WS `HTCWSCarSv/WSCarSv.asmx.cs` gá»i báº£n tráº§n). Endpoint: `GET /api/partcosts/average`.
        // â ï¸ GREP TRÆ¯á»C: MiniHTC cĂ³ `/api/partcosts` (Ä‘á»c `PartCostSnapshot` = `Ser_PartCost_Calculate`, bĂ¬nh quĂ¢n
        //   THEO Ká»²) nhÆ°ng **KHĂ”NG** cĂ³ route nĂ o Ä‘á»c báº£ng `Ser_PartCost` (bĂ¬nh quĂ¢n theo LĂ” NHáº¬P). Hai báº£ng KHĂC
        //   nhau (bĂ i há»c #538) â€” Ä‘Ă¢y lĂ  GAP tháº­t, thĂªm entity `PartCost` + DbSet + Seeder.
        //
        // đŸ”´ Nguá»“n SELECT `t.*` (cáº£ báº£ng `Ser_PartCost`) + cá»™t ECHO tá»« join (bĂ i há»c #539/#542):
        //   `isnull(sb.InStockQuantity,0) InStockQuantity` (join `ser_inv_StockBalance`),
        //   `p.PartCode` + `p.VieName` + `p.Unit` + `p.Model` (join `ser_mst_part`).
        // đŸ”´ `BuildGetAverageCost01` láº¥y **má»‘c giĂ¡ vá»‘n Má»I NHáº¤T** má»—i phá»¥ tĂ¹ng: `Row_Number() over (PARTITION BY
        //   PartID ORDER BY CreatedDate DESC)` rá»“i lá»c `rn = 1` â‡’ port `GroupBy(PartID).OrderByDescending(CreatedDate).First()`.
        // â ï¸ Bá»™ lá»c `strDealerCode`/`strPartCode`/`strPartID` qua `BuildClause`; `strPartCode` lá»c trĂªn `p.PartCode`
        //   (báº£ng master), KHĂ”NG pháº£i `t.PartCode` (báº£ng giĂ¡ vá»‘n khĂ´ng cĂ³ cá»™t PartCode).
        // â ï¸ Nguá»“n KHĂ”NG cĂ³ `ORDER BY` á»Ÿ cĂ¢u káº¿t quáº£ â‡’ port sáº¯p tÆ°á»ng minh theo `PartCode`.
        app.MapGet("/api/partcosts/average", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCode, string? partId) =>
        {
            var qy = db.PartCosts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(partId)) qy = qy.Where(x => x.PartID == partId!.Trim());
            var all = await qy.AsNoTracking().ToListAsync();
            // Má»‘c giĂ¡ vá»‘n Má»I NHáº¤T má»—i PartID (Row_Number PARTITION BY PartID ORDER BY CreatedDate DESC, rn=1).
            var latest = all.GroupBy(x => x.PartID ?? "")
                .Select(g => g.OrderByDescending(x => x.CreatedDate).ThenByDescending(x => x.Id).First())
                .ToList();

            // Join ser_mst_part (PartCode/VieName/Unit/Model) theo PartID.
            var partIds = latest.Select(x => x.PartID).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var parts = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.PartID != null && partIds.Contains(x.PartID!)).AsNoTracking().ToListAsync();
            var partByPartId = parts.GroupBy(x => x.PartID!).ToDictionary(g => g.Key, g => g.First());
            // Lá»c theo PartCode (trĂªn báº£ng master p.PartCode).
            if (!string.IsNullOrWhiteSpace(partCode))
            {
                var pc = partCode!.Trim();
                latest = latest.Where(x => x.PartID != null && partByPartId.TryGetValue(x.PartID!, out var p) && p.PartCode == pc).ToList();
            }

            // Join ser_inv_StockBalance (InStockQuantity) theo PartCode.
            var codes = latest.Select(x => x.PartID).Where(x => x != null && partByPartId.ContainsKey(x!))
                .Select(x => partByPartId[x!].PartCode).Distinct().ToList();
            var stockByPart = await db.PartStocks.Where(x => x.OrgId == t.OrgId && codes.Contains(x.PartCode))
                .GroupBy(x => x.PartCode).Select(g => new { PartCode = g.Key, InStock = g.Sum(x => x.OnHand) }).ToListAsync();
            var stockMap = stockByPart.ToDictionary(x => x.PartCode, x => x.InStock);

            var items = latest.Select(x =>
            {
                var p = x.PartID != null && partByPartId.TryGetValue(x.PartID!, out var pp) ? pp : null;
                return new
                {
                    x.Id, x.DealerCode, x.PartID, x.StockInID, x.AverageCost,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                    partCode = p?.PartCode,
                    vieName = p?.PartName,
                    unit = p?.Unit,
                    model = p?.Model,
                    inStockQuantity = p != null && stockMap.TryGetValue(p.PartCode, out var q) ? q : 0m,
                };
            }).OrderBy(x => x.partCode).ToList();
            return Results.Ok(new
            {
                count = items.Count, items,
                tableName = "Ser_PartCost",
                notTheSameAs = "PartCostSnapshot (Ser_PartCost_Calculate, binh quan THEO KY) â€” hai bang khac nhau (bai hoc #538)",
                sourceSelectsWholeTable = "t.* (ca bang Ser_PartCost) + cot ECHO tu join â€” bai hoc #539/#542",
                latestPerPart = "Row_Number() over (PARTITION BY PartID ORDER BY CreatedDate DESC), loc rn=1 => moc gia von MOI NHAT moi phu tung",
                partCodeFilterOnMaster = "strPartCode loc tren p.PartCode (bang master ser_mst_part), KHONG phai t.PartCode (bang gia von khong co cot PartCode)",
                sourceHasNoOrderBy = "cau ket qua nguon KHONG co order by â€” port sap tuong minh theo PartCode",
            });
        }).RequireAuthorization();


        // #992: `Ser_PartCostCalculateGet` (LIVE, `BizCarSv.Inventory.Stock.cs:4385`) â€” TRáº¢ 2 Báº¢NG nhÆ° nguá»“n:
        // TOĂ€N Bá»˜ lĂ´ tĂ­nh (theo Ä‘áº¡i lĂ½, má»›i nháº¥t trÆ°á»›c) + lĂ´ Gáº¦N NHáº¤T riĂªng (nguá»“n `TOP(1) ... order by CalculateDateTime DESC`).
        // Nguá»“n Ä‘á»c báº£ng `Ser_PartCost_Calculate` (1 dĂ²ng/lĂ´); MiniHTC lÆ°u 1 dĂ²ng/PHá»¤ TĂ™NG má»—i lĂ´ (PartCostSnapshot)
        // nĂªn "1 lĂ´" á»Ÿ Ä‘Ă¢y lĂ  GOM theo (dealerCode, CalculatedAt) â€” cĂ¹ng thá»i Ä‘iá»ƒm tĂ­nh = cĂ¹ng 1 láº§n báº¥m "TĂ­nh giĂ¡ vá»‘n".
        app.MapGet("/api/report/cost-calculate-history", async (AppDbContext db, ITenantContext t, string dealerCode) =>
        {
            var dc = (dealerCode ?? "").Trim();
            if (dc.Length == 0) return Results.BadRequest(new { error = "Can dealerCode." });
            var rows = await db.PartCostSnapshots.Where(x => x.OrgId == t.OrgId && x.DealerCode == dc).AsNoTracking().ToListAsync();
            var batches = rows.GroupBy(x => x.CalculatedAt)
                .Select(g => new { calculatedAt = g.Key, fromDate = g.First().FromDate, toDate = g.First().ToDate, partsCount = g.Count() })
                .OrderByDescending(x => x.calculatedAt).ToList();
            return Results.Ok(new
            {
                dealerCode = dc, count = batches.Count, batches,
                latestBatch = batches.FirstOrDefault(),
            });
        }).RequireAuthorization();


        // Lá»‹ch sá»­ tĂ­nh giĂ¡ vá»‘n 1 mĂ£ PT (cĂ¡c láº§n tĂ­nh theo thá»i gian).
        app.MapGet("/api/report/cost-history", async (AppDbContext db, ITenantContext t, string partCode, string? dealerCode) =>
        {
            var code = (partCode ?? "").Trim();
            if (code == "") return Results.BadRequest(new { error = "Cáº§n mĂ£ phá»¥ tĂ¹ng." });
            var qry = db.PartCostSnapshots.Where(x => x.OrgId == t.OrgId && x.PartCode == code);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qry = qry.Where(x => x.DealerCode == dealerCode);   // #992
            var rows = await qry.OrderByDescending(x => x.Id)
                .Select(x => new { x.DealerCode, x.AverageCost, x.OpeningQty, x.OpeningValue, x.InQty, x.InValue, x.TotalQty, x.TotalValue, x.FromDate, x.ToDate, x.Method, calculatedAt = x.CalculatedAt.ToString("yyyy-MM-dd HH:mm") }).ToListAsync();
            return Results.Ok(new { partCode = code, count = rows.Count, rows });
        }).RequireAuthorization();


        // ===== Äáº·t hĂ ng tá»“n kho tá»‘i Æ°u (report tĂ¡i-dĂ¹ng ServiceStockOut â€” port 1:1 FrmQLDathangtonkhotoiuu, TCMotor) =====
        // Nhu cáº§u bĂ¬nh quĂ¢n thĂ¡ng (MAD) = trung bĂ¬nh SL xuáº¥t 6 thĂ¡ng gáº§n nháº¥t; phĂ¢n nhĂ³m ABC theo tá»‰ trá»ng nhu cáº§u; Ä‘á» xuáº¥t Ä‘áº·t hĂ ng.
        app.MapGet("/api/report/optimal-reorder", async (AppDbContext db, ITenantContext t, decimal? leadFactor) =>
        {
            var factor = leadFactor is > 0 and <= 12 ? leadFactor.Value : 1.5m; // há»‡ sá»‘ thá»i gian giao + an toĂ n
            var now = DateTime.Now;
            var startMonth = new DateTime(now.Year, now.Month, 1).AddMonths(-5); // Ä‘áº§u thĂ¡ng cá»§a 6 thĂ¡ng gáº§n nháº¥t (gá»“m thĂ¡ng nĂ y)
            var confirmedIds = db.PartStockOuts.Where(o => o.OrgId == t.OrgId && o.Status == "3" && o.StockOutDate >= startMonth)
                .Select(o => new { o.Id, o.StockOutDate });
            var lines = await (from l in db.PartStockOutLines.Where(x => x.OrgId == t.OrgId)
                               join o in confirmedIds on l.StockOutId equals o.Id
                               select new { l.PartCode, l.Quantity, date = o.StockOutDate }).ToListAsync();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).Select(p => new { p.PartCode, p.PartName, p.Quantity, p.MinQuantity }).ToListAsync();
            var pMap = parts.ToDictionary(p => p.PartCode, p => p);
            // Gom theo mĂ£ PT + 6 rá»• thĂ¡ng (index 0 = 5 thĂ¡ng trÆ°á»›c ... 5 = thĂ¡ng nĂ y).
            int MonthIdx(DateTime d) => (d.Year - startMonth.Year) * 12 + (d.Month - startMonth.Month);
            var byPart = lines.GroupBy(l => l.PartCode).Select(g =>
            {
                var buckets = new decimal[6];
                foreach (var l in g) { var i = MonthIdx(l.date); if (i >= 0 && i < 6) buckets[i] += l.Quantity; }
                var total = buckets.Sum();
                var mad = Math.Round(total / 6m, 2);
                var months = g.Where(x => x.Quantity > 0).Select(x => new DateTime(x.date.Year, x.date.Month, 1)).Distinct().Count();
                pMap.TryGetValue(g.Key, out var p);
                var cur = p?.Quantity ?? 0m;
                var target = Math.Ceiling(mad * factor);
                var suggest = Math.Max(0, target - cur);
                return new { partCode = g.Key, partName = p?.PartName, buckets, total6mo = total, mad, freq = months, current = cur, target, suggestOrder = suggest };
            }).OrderByDescending(x => x.total6mo).ToList();
            // PhĂ¢n nhĂ³m ABC theo tá»‰ trá»ng lÅ©y káº¿ nhu cáº§u.
            var grand = byPart.Sum(x => x.total6mo);
            decimal cum = 0;
            var rows = byPart.Select(x =>
            {
                cum += x.total6mo;
                var share = grand > 0 ? cum / grand : 0;
                var icc = share <= 0.7m ? "A" : share <= 0.9m ? "B" : "C";
                return new { x.partCode, x.partName, x.buckets, x.total6mo, x.mad, x.freq, x.current, x.target, x.suggestOrder, icc };
            }).ToList();
            return Results.Ok(new { count = rows.Count, needOrder = rows.Count(r => r.suggestOrder > 0), totalSuggest = rows.Sum(r => r.suggestOrder), leadFactor = factor, rows });
        }).RequireAuthorization();


        // ===== File Ä‘Ă­nh kĂ¨m Ä‘á» nghá»‹ báº£o hĂ nh (WarrantyAttachment â€” port 1:1 FrmROAttachment, TCMotor) =====
        app.MapGet("/api/warrantyclaims/{id}/attachments", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });
            var files = await db.WarrantyAttachments.Where(a => a.OrgId == t.OrgId && a.ServiceWarrantyClaimId == id).OrderBy(a => a.Id)
                .Select(a => new { a.Id, a.FileName, a.FileNote, createdAt = a.CreatedAt.ToString("yyyy-MM-dd HH:mm") }).ToListAsync();
            return Results.Ok(new { c.ROWNo, count = files.Count, files });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyclaims/{id}/attachments", async (long id, WarrantyAttachmentDto dto, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });
            var fn = (dto.FileName ?? "").Trim();
            if (fn == "") return Results.BadRequest(new { error = "Cáº§n tĂªn file Ä‘Ă­nh kĂ¨m." });
            var a = new WarrantyAttachment { OrgId = t.OrgId, ServiceWarrantyClaimId = id, FileName = fn, FileNote = dto.FileNote };
            db.WarrantyAttachments.Add(a); await db.SaveChangesAsync();
            return Results.Ok(new { a.Id, a.FileName });
        }).RequireAuthorization();


        app.MapDelete("/api/warrantyclaims/{id}/attachments/{attId}", async (long id, long attId, AppDbContext db, ITenantContext t) =>
        {
            var a = await db.WarrantyAttachments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ServiceWarrantyClaimId == id && x.Id == attId);
            if (a is null) return Results.NotFound(new { attId });
            db.WarrantyAttachments.Remove(a); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = attId });
        }).RequireAuthorization();


        // ===== đŸ”´ #303 BĂO CĂO CHáº¤P THUáº¬N Báº¢O HĂ€NH â€” viáº¿t láº¡i theo báº£n LIVE =====
        // TRACE TWIN: `SerWarrantyAcceptRpt` cĂ³ **MÆ¯á»œI** biáº¿n thá»ƒ trong 2 file. WS gá»i Ä‘Ăºng bá»‘n:
        //   `_New20230417` (`WarrantyReport.cs:14575`) Â· `_GetAll` (:14083) Â· `_GetAll_WH` (:14329) Â·
        //   `_WH_New20230417` (`WH.cs:20271`). SĂ¡u báº£n cĂ²n láº¡i CHáº¾T â€” trong Ä‘Ă³ `SerWarrantyAcceptRpt_WH`
        //   (`WH.cs:19248`) chĂ­nh lĂ  chá»— sweep #302 chá»‰ tá»›i. Láº¡i má»™t láº§n ná»¯a: sweep chá»‰ Vá» TRĂ, khĂ´ng chá»‰ THáº¨M QUYá»€N.
        //
        // â ï¸ BĂ¡o cĂ¡o cÅ© á»Ÿ Ä‘Ă¢y lĂ  **hĂ ng tá»± cháº¿** (gá»™p theo Ä‘áº¡i lĂ½, láº¥y `claim.Amount`). Nguá»“n KHĂ”NG lĂ m váº­y:
        //   nĂ³ dá»±ng tá»«ng DĂ’NG cĂ´ng + DĂ’NG phá»¥ tĂ¹ng rá»“i má»›i ra tiá»n. Nay port Ä‘Ăºng.
        //
        // đŸ”´ CĂ”NG THá»¨C TIá»€N (khĂ¡c nhau giá»¯a hai loáº¡i dĂ²ng â€” **`Quantity` CHá»ˆ nhĂ¢n cho phá»¥ tĂ¹ng**):
        //   `ServicePrice = Factor*Price + Factor*Price*VAT*0.01`
        //   `PartPrice    = Factor*Price*Quantity + Factor*Price*Quantity*VAT*0.01`
        //   (VAT lĂ  **pháº§n trÄƒm**, nhĂ¢n 0.01 â€” khĂ´ng pháº£i há»‡ sá»‘ 0..1.)
        //
        // đŸ”´ FULL OUTER JOIN cĂ´ng âŸ— phá»¥ tĂ¹ng theo ROWID: Ä‘á» nghá»‹ **chá»‰ cĂ³ cĂ´ng** hoáº·c **chá»‰ cĂ³ phá»¥ tĂ¹ng** váº«n pháº£i
        //   ra bĂ¡o cĂ¡o. DĂ¹ng inner join lĂ  máº¥t háº³n hai nhĂ³m Ä‘Ă³. BĂªn thiáº¿u â‡’ tiá»n = 0 (`ISNULL(...,0)`).
        //
        // đŸ”´ CHá»ˆ Láº¤Y **Má»˜T DĂ’NG Äáº I DIá»†N** má»—i Ä‘á» nghá»‹: `top 1 itemid where ROWSerType = 'CVC'` (cĂ´ng chĂ­nh) vĂ 
        //   `top 1 itemid where ROWPartType = 'PTC'` (phá»¥ tĂ¹ng chĂ­nh) â€” nhÆ°ng **TIá»€N thĂ¬ cá»™ng TOĂ€N Bá»˜** cĂ¡c dĂ²ng.
        //   Hai viá»‡c khĂ¡c nhau: tĂªn/mĂ£ hiá»ƒn thá»‹ láº¥y dĂ²ng chĂ­nh, sá»‘ tiá»n láº¥y tá»•ng.
        //
        // â ï¸ Lá»c tráº¡ng thĂ¡i Ä‘áº·t á»Ÿ **Äáº¦U Äá»€ NGHá»** (`rwr.WarrantyStatus = 'ACCE'`). á» má»©c DĂ’NG, nguá»“n Ä‘Ă£
        //   **comment máº¥t** `--AND rwrs.WarrantyStatus = 'ACCE'` â‡’ Ä‘á» nghá»‹ Ä‘Ă£ cháº¥p thuáº­n thĂ¬ **Má»ŒI dĂ²ng Ä‘á»u tĂ­nh**,
        //   ká»ƒ cáº£ dĂ²ng cĂ³ tráº¡ng thĂ¡i riĂªng khĂ¡c. Giá»¯ Ä‘Ăºng (Ä‘Ă¢y lĂ  dĂ²ng ACTIVE, luáº­t B).
        //
        // â ï¸ Lá»c ngĂ y duyá»‡t cá»§a nguá»“n lĂ  `convert(char(10), rwr.ApprovedDate, 120)` â‡’ **so CHUá»–I yyyy-MM-dd**,
        //   khĂ´ng pháº£i khoáº£ng datetime. â ï¸ Lá»c `VAT` lĂ  Má»˜T tham sá»‘ Ă¡p cho **Cáº¢ HAI** báº£ng dĂ²ng (`rwrs.VAT` vĂ  `rwrp.VAT`).
        // ===== đŸ”´ #406 GAP: lá»c ngĂ y duyá»‡t cá»§a nguá»“n lĂ  **KHOáº¢NG**, khĂ´ng pháº£i má»™t ngĂ y =====
        // TRACE (Ä‘á»c thĂ¢n tá»«ng táº§ng, lá»‡ #400/#405): form `FrmWarrantyReportAcceptRpt`
        //   â†’ `SerROWarrantyReportSerivce.SerWarrantyAcceptRpt(dealer, dateFrom, dateTo, VAT)`
        //   â†’ WS `SerWarrantyAcceptRpt` â†’ biz `SerWarrantyAcceptRpt_New20230417` (`WarrantyReport.cs:14575`).
        //
        // đŸ”´ **TOĂN Tá»¬ Lá»ŒC Náº°M á» Táº¦NG SERVICE** (lá»‡ #401) â€” biz chá»‰ nháº­n má»™t CHUá»–I Ä‘iá»u kiá»‡n:
        //   `Util.GenDateRangeCondition(from, to)` (`Util.cs:180`) sinh ra **bá»‘n dáº¡ng** tuá»³ Ă´ nĂ o trá»‘ng:
        //     cáº£ hai trá»‘ng â†’ `""` (KHĂ”NG lá»c) Â· chá»‰ cĂ³ `to` â†’ `"<=to"` Â· chá»‰ cĂ³ `from` â†’ `">=from"`
        //     Â· Ä‘á»§ hai â†’ `">=from|<=to"`   (dáº¥u `|` = AND hai váº¿, theo cĂº phĂ¡p `SqlUtils.BuildClause`).
        //   Biz Ă¡p chuá»—i Ä‘Ă³ lĂªn `convert(char(10), rwr.ApprovedDate, 120)` â‡’ **so sĂ¡nh CHUá»–I**, khĂ´ng pháº£i datetime.
        //   May lĂ  `yyyy-MM-dd` xáº¿p thá»© tá»± tá»« Ä‘iá»ƒn trĂ¹ng thá»© tá»± thá»i gian nĂªn khoáº£ng váº«n Ä‘Ăºng â€” vĂ  form
        //   Ä‘á»‹nh dáº¡ng báº±ng `Nonsense.DATE_DB_FORMAT = "yyyy-MM-dd"` (`Constants.cs:120`), **khá»›p** `char(10)` kiá»ƒu 120.
        //   â ï¸ Náº¿u ai Ä‘Ă³ Ä‘á»•i `DATE_DB_FORMAT` sang `dd/MM/yyyy` thĂ¬ bá»™ lá»c **váº«n cháº¡y, váº«n ra káº¿t quáº£, chá»‰ lĂ  sai** â€”
        //     so chuá»—i khĂ´ng bao giá» bĂ¡o lá»—i kiá»ƒu. ÄĂ¢y lĂ  lĂ½ do port giá»¯ nguyĂªn so-chuá»—i thay vĂ¬ "sá»­a" thĂ nh so ngĂ y.
        //
        // đŸ”´ Báº£n port trÆ°á»›c (#303) chá»‰ cĂ³ `approvedDate` **má»™t ngĂ y, so báº±ng** â‡’ khĂ´ng diá»…n Ä‘áº¡t Ä‘Æ°á»£c thao tĂ¡c
        //   tháº­t cá»§a form (Ă´ *NgĂ y duyá»‡t tá»«* `deMonth` + Ă´ `dateTo`). Nay thĂªm `from`/`to` Ä‘Ăºng 4 dáº¡ng trĂªn;
        //   `approvedDate` giá»¯ láº¡i nhÆ° lá»‘i táº¯t "from = to = ngĂ y Ä‘Ă³".
        //
        // đŸ“Œ **Äá»I CHIáº¾U Báº¢N `_WH`** (lá»‡ #376/#378 â€” háº­u tá»‘ `_WH` KHĂ”NG máº·c nhiĂªn chá»‰ lĂ  Ä‘á»•i CSDL):
        //   diff thĂ¢n hai hĂ m LIVE `SerWarrantyAcceptRpt_New20230417` (`WarrantyReport.cs:14575-14938`) vs
        //   `SerWarrantyAcceptRpt_WH_New20230417` (`WH.cs:20271-20632`) = **45 dĂ²ng lá»‡ch, KHĂ”NG dĂ²ng nĂ o lá»‡ch nghiá»‡p vá»¥**:
        //   `_dbDealer`â†’`_dbWH`, `Mst_Dealer` bá» tiá»n tá»‘ `[@strDBName_CommonCenter]`, khĂ¡c hoa/thÆ°á»ng vĂ  khoáº£ng tráº¯ng,
        //   vĂ  **má»™t** `--//[mylock]` bá»‹ bá» trĂªn báº£ng táº¡m `#tblFinished`. â‡’ á» hĂ m NĂ€Y `_WH` Ä‘Ăºng lĂ  báº£n Ä‘á»•i CSDL
        //   thuáº§n tuĂ½ â€” khĂ¡c háº³n `â€¦_OnlyOneROWID_WH` á»Ÿ #378 (chá»— Ä‘Ă³ Ä‘á»•i háº³n Ä‘iá»u kiá»‡n chá»n dĂ²ng).
        //   MiniHTC má»™t CSDL â‡’ **khĂ´ng cáº§n tham sá»‘ `scope`** cho bĂ¡o cĂ¡o nĂ y; ghi láº¡i káº¿t luáº­n Ä‘á»ƒ láº§n sau khá»i dĂ².
        app.MapGet("/api/report/warranty-accept", async (AppDbContext db, ITenantContext t,
            string? dealer, string? approvedDate, string? from, string? to, decimal? vat, string? month) =>
        {
            var q = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId && x.WarrantyStatus == "ACCE");
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            // `month` giá»¯ láº¡i cho client cÅ© â€” KHĂ”NG cĂ³ trong nguá»“n, Ä‘Ă¡nh dáº¥u rĂµ lĂ  pháº§n má»Ÿ rá»™ng.
            if (!string.IsNullOrWhiteSpace(month) && DateTime.TryParse(month + "-01", out var m0))
            {
                var m1 = m0.AddMonths(1);
                q = q.Where(x => x.UpdatedAt >= m0 && x.UpdatedAt < m1);
            }

            var claims = await q.AsNoTracking().ToListAsync();
            // Lá»c ngĂ y duyá»‡t: nguá»“n so CHUá»–I `convert(char(10), ApprovedDate, 120)` = "yyyy-MM-dd",
            //   KHĂ”NG pháº£i khoáº£ng datetime â‡’ lá»c sau khi náº¡p, Ä‘Ăºng ngá»¯ nghÄ©a chuá»—i.
            // #406 Bá»‘n dáº¡ng cá»§a `GenDateRangeCondition`, so **CHUá»–I** `yyyy-MM-dd` Ä‘Ăºng nhÆ° nguá»“n.
            // `approvedDate` (báº£n #303) = lá»‘i táº¯t "from = to = ngĂ y Ä‘Ă³".
            var dFrom = (from ?? approvedDate ?? "").Trim();
            var dTo = (to ?? approvedDate ?? "").Trim();
            if (dFrom.Length > 0) claims = claims
                .Where(x => string.CompareOrdinal(x.ApprovedDate == null ? "" : x.ApprovedDate.Value.ToString("yyyy-MM-dd"), dFrom) >= 0).ToList();
            if (dTo.Length > 0) claims = claims
                .Where(x => string.CompareOrdinal(x.ApprovedDate == null ? "" : x.ApprovedDate.Value.ToString("yyyy-MM-dd"), dTo) <= 0).ToList();
            var ids = claims.Select(c => c.Id).ToList();

            var svcQ = db.WarrantyClaimServiceItems.Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId));
            var partQ = db.WarrantyClaimPartItems.Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId));
            if (vat.HasValue) { svcQ = svcQ.Where(i => i.VAT == vat.Value); partQ = partQ.Where(i => i.Vat == vat.Value); }
            var svcItems = await svcQ.AsNoTracking().ToListAsync();
            var partItems = await partQ.AsNoTracking().ToListAsync();

            var svcByClaim = svcItems.GroupBy(i => i.ClaimId).ToDictionary(g => g.Key, g => g.ToList());
            var partByClaim = partItems.GroupBy(i => i.ClaimId).ToDictionary(g => g.Key, g => g.ToList());

            // Chá»¯ hoa Ä‘áº§u, pháº§n cĂ²n láº¡i chá»¯ thÆ°á»ng â€” Ä‘Ăºng nguá»“n:
            //   upper(substring(X,1,1)) + lower(substring(X,2,len(X)))
            static string? TitleOne(string? v)
                => string.IsNullOrWhiteSpace(v) ? v : char.ToUpperInvariant(v![0]) + v.Substring(1).ToLowerInvariant();

            var rows = new List<WarrantyAcceptRptRow>();
            // FULL OUTER JOIN: duyá»‡t há»£p cá»§a hai táº­p khoĂ¡ Ä‘á» nghá»‹ cĂ³ dĂ²ng, cá»™ng cáº£ Ä‘á» nghá»‹ khĂ´ng cĂ³ dĂ²ng nĂ o
            //   (nguá»“n dĂ¹ng RIGHT JOIN #tbl_RO_Customer nĂªn Ä‘á» nghá»‹ trá»‘ng váº«n cĂ²n máº·t).
            foreach (var c in claims)
            {
                var svs = svcByClaim.TryGetValue(c.Id, out var s1) ? s1 : new List<WarrantyClaimServiceItem>();
                var pts = partByClaim.TryGetValue(c.Id, out var p1) ? p1 : new List<WarrantyClaimPartItem>();
                if (svs.Count == 0 && pts.Count == 0 && vat.HasValue) continue;   // lá»c VAT loáº¡i sáº¡ch hai bĂªn

                decimal servicePrice = svs.Sum(i => (i.Factor ?? 0) * (i.Price ?? 0) + (i.Factor ?? 0) * (i.Price ?? 0) * (i.VAT ?? 0) * 0.01m);
                decimal partPrice = pts.Sum(i => i.Factor * i.Price * i.Quantity
                                                + i.Factor * i.Price * i.Quantity * i.Vat * 0.01m);

                // dĂ²ng Äáº I DIá»†N: cĂ´ng chĂ­nh CVC, phá»¥ tĂ¹ng chĂ­nh PTC (top 1 theo Id â€” nguá»“n dĂ¹ng top 1 itemid)
                var mainSvc = svs.Where(i => i.ROWSerType == "CVC").OrderBy(i => i.Id).FirstOrDefault();
                var mainPart = pts.Where(i => i.RowPartType == "PTC").OrderBy(i => i.Id).FirstOrDefault();

                // ItemCode: mĂ£ PHá»¤ TĂ™NG tháº¯ng, mĂ£ dá»‹ch vá»¥ lĂ  dá»± phĂ²ng (Isnull(svp.PartCode, svs.sercode))
                var itemCode = mainPart?.PartCode ?? mainSvc?.SerCode;
                var itemName = TitleOne(mainPart?.PartName ?? mainSvc?.SerName);

                rows.Add(new WarrantyAcceptRptRow(
                    c.Id, c.ROWNo, c.RONo, c.Vin, c.DealerCode, c.ApprovedDate,
                    itemCode, itemName,
                    mainPart?.PartCode, mainPart?.PartName, mainPart?.Quantity,
                    mainSvc?.SerCode, mainSvc?.SerName, mainSvc?.StdManHour,
                    servicePrice, partPrice, servicePrice + partPrice,
                    // ItemIndex cá»§a nguá»“n: "1" = phá»¥ tĂ¹ng, "2" = cĂ´ng â€” dĂ¹ng Ä‘á»ƒ sáº¯p xáº¿p lÆ°á»›i.
                    mainPart is not null ? "1" : "2",
                    svs.Count, pts.Count));
            }
            // ÄĂºng nguá»“n: ORDER BY RONo, ItemIndex.
            rows = rows.OrderBy(r => r.RONo).ThenBy(r => r.ItemIndex).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                grandServicePrice = rows.Sum(r => r.ServicePrice),
                grandPartPrice = rows.Sum(r => r.PartPrice),
                note = "Tiá»n = Tá»”NG má»i dĂ²ng; mĂ£/tĂªn láº¥y DĂ’NG CHĂNH (CVC/PTC). Lá»c ACCE Ä‘áº·t á»Ÿ Ä‘áº§u Ä‘á» nghá»‹, "
                     + "KHĂ”NG lá»c á»Ÿ má»©c dĂ²ng (nguá»“n Ä‘Ă£ comment máº¥t Ä‘iá»u kiá»‡n Ä‘Ă³).",
                rows,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #406 Káº¾T XUáº¤T EXCEL BĂO CĂO CHáº¤P THUáº¬N Báº¢O HĂ€NH â€” **Má»ŒI Äáº I LĂ** =====
        // Nguá»“n: `FrmWarrantyReportAcceptRpt.btnExportExcel_Click` â†’
        //   `SerWarrantyAcceptRptAllDealer(from, to, bFlagWH)` (`SerROWarrantyReportSerivce.cs:1393`).
        // â ï¸ HĂ m nĂ y **KHĂ”NG cĂ³ biz riĂªng**: nĂ³ gá»i Ä‘Ăºng WS `SerWarrantyAcceptRpt` nhÆ° nĂºt xem bĂ¡o cĂ¡o,
        //   chá»‰ khĂ¡c **hai tham sá»‘**: `strDealerCodeConditionList = ""` (â‡’ **má»i Ä‘áº¡i lĂ½**) vĂ  VAT = `""` (â‡’ khĂ´ng lá»c VAT).
        //   Tá»©c "bĂ¡o cĂ¡o toĂ n há»‡ thá»‘ng" á»Ÿ Ä‘Ă¢y chá»‰ lĂ  *bá» trá»‘ng Ă´ Ä‘áº¡i lĂ½* â€” khĂ´ng pháº£i má»™t truy váº¥n khĂ¡c.
        //
        // đŸ”´ Sá» LIá»†U **KHĂ”NG GIá»NG** lÆ°á»›i trĂªn mĂ n, dĂ¹ cĂ¹ng nguá»“n â€” form nhĂ o láº¡i trÆ°á»›c khi ghi file:
        //   1. `TOTALAMOUNT = Math.Round(partPrice + servicePrice, MidpointRounding.AwayFromZero)`
        //      â‡’ **lĂ m trĂ²n vá» Sá» NGUYĂN**, ná»­a láº» lĂ m trĂ²n RA XA sá»‘ 0. ChĂº thĂ­ch nguá»“n nĂ³i tháº³ng lĂ½ do:
        //        *"lĂ m trĂ²n dá»¯ liá»‡u cá»™t total Ä‘á»ƒ khá»›p dá»¯ liá»‡u cĂ¡c column vĂ  TotalAmount.Summary"*.
        //      â ï¸ Cá»™ng-rá»“i-lĂ m-trĂ²n â‡’ **tá»•ng cá»™t Excel â‰  tá»•ng tiá»n tháº­t** khi cĂ³ pháº§n láº»; Ä‘Ă¢y lĂ  chá»§ Ä‘Ă­ch cá»§a nguá»“n.
        //   2. `CusRequest` bá» `-` `'` vĂ  **xuá»‘ng dĂ²ng**; `CarStatus` bá» `-` `'` vĂ  **TOĂ€N Bá»˜ khoáº£ng tráº¯ng**
        //      â‡’ *"Xe khĂ´ng ná»• mĂ¡y"* thĂ nh *"XekhĂ´ngná»•mĂ¡y"* trong file Excel. Äá»c ráº¥t khĂ³ nhÆ°ng lĂ  hĂ nh vi tháº­t.
        //   3. Cáº£ hai cá»™t **cáº¯t cĂ²n 255 kĂ½ tá»±** sau khi dá»n.
        //   4. Bá» háº³n hai cá»™t `ROWID` vĂ  `ROWNo`, rá»“i `SetOrdinal` Ă©p **thá»© tá»± cá»™t cá»‘ Ä‘á»‹nh**.
        // â ï¸ `BulletinNoHMC` cĂ³ trong lÆ°á»›i nhÆ°ng dĂ²ng `SetOrdinal` cá»§a nĂ³ **Ä‘Ă£ bá»‹ comment** â‡’ **khĂ´ng** ra file (luáº­t B).
        // đŸ“Œ (#502b Cáº¬P NHáº¬T) `WARRANTYSTATUSTEXT` Ä‘Ă£ tráº£; nay chá»‰ cĂ²n `HTCROWNo` â‡’ tráº£ `null` vĂ  bĂ¡o `columnsNotModelled`,
        //   thay vĂ¬ bá»‹a giĂ¡ trá»‹ cho Ä‘á»§ cá»™t.
        // ===== đŸ”´ #407 CĂ™NG BĂO CĂO, **HAI HĂŒNH Dáº NG Káº¾T QUáº¢ KHĂC Háº²N NHAU** =====
        // TRACE (Ä‘á»c thĂ¢n WS TRÆ¯á»C, lá»‡ #405): form `FrmWarrantyReportAcceptRpt.PrintDtl` â†’
        //   `SerWarrantyAcceptRpt_GetAll(dealer, from, to, VAT)` â†’ WS `SerWarrantyAcceptRpt_GetAll`
        //   (`WSCarSv.asmx.cs:19912`) â†’ biz `SerWarrantyAcceptRpt_GetAll` (`WarrantyReport.cs:14083`).
        //   â ï¸ á» Ä‘Ă¢y WS gá»i báº£n **KHĂ”NG háº­u tá»‘** â€” khĂ¡c háº³n nĂºt xem bĂ¡o cĂ¡o (#406) gá»i `_New20230417`.
        //     CĂ¹ng má»™t mĂ n, hai nĂºt, hai quy Æ°á»›c Ä‘áº·t tĂªn. Chá»‰ Ä‘á»c thĂ¢n WS má»›i biáº¿t.
        //
        // đŸ”´ `_GetAll` **KHĂ”NG pháº£i** `SerWarrantyAcceptRpt` + "láº¥y táº¥t cáº£ Ä‘áº¡i lĂ½". NĂ³ lĂ  **bĂ¡o cĂ¡o Má»¨C DĂ’NG**:
        //   Â· Báº£n #406 gá»™p má»—i Ä‘á» nghá»‹ thĂ nh **má»™t dĂ²ng** (`#tbl_rowr_tmp` full outer join + `sum`),
        //     láº¥y mĂ£/tĂªn cá»§a dĂ²ng chĂ­nh rá»“i cá»™ng tiá»n.
        //   Â· Báº£n `_GetAll` **bá» háº³n khá»‘i gá»™p Ä‘Ă³** â‡’ tráº£ **tá»«ng dĂ²ng cĂ´ng vĂ  tá»«ng dĂ²ng phá»¥ tĂ¹ng**, má»—i dĂ²ng
        //     má»™t mĂ£, má»™t má»©c VAT, má»™t sá»‘ tiá»n riĂªng.
        //   â‡’ Hai bĂ¡o cĂ¡o cĂ¹ng bá»™ lá»c cho ra **sá»‘ dĂ²ng khĂ¡c nhau**; Ä‘á»«ng dĂ¹ng cĂ¡i nĂ y kiá»ƒm tra cĂ¡i kia.
        //
        // đŸ”´ **INNER JOIN, khĂ´ng pháº£i RIGHT JOIN** (khĂ¡c #406): `_GetAll` ná»‘i `#tbl_RO_Customer` vá»›i báº£ng dĂ²ng báº±ng
        //   `inner join` â‡’ **Ä‘á» nghá»‹ Ä‘Ă£ duyá»‡t nhÆ°ng KHĂ”NG cĂ³ dĂ²ng nĂ o sáº½ BIáº¾N Máº¤T** khá»i bĂ¡o cĂ¡o chi tiáº¿t,
        //   trong khi váº«n **hiá»‡n** á»Ÿ bĂ¡o cĂ¡o tá»•ng (báº£n #406 dĂ¹ng `RIGHT JOIN #tbl_RO_Customer` giá»¯ chĂºng láº¡i).
        //   ÄĂ¢y lĂ  lĂ½ do tháº­t khiáº¿n tá»•ng hai mĂ n lá»‡ch nhau â€” khĂ´ng pháº£i lá»—i cá»™ng tiá»n.
        //
        // đŸ”´ **`rankType` â€” thá»© tá»± Æ°u tiĂªn trong má»™t RO**, chá»‰ cĂ³ á»Ÿ báº£n nĂ y:
        //   cĂ´ng: `CVC`â†’`1` Â· `CVPSN`â†’`2` Â· cĂ²n láº¡iâ†’`3`;  phá»¥ tĂ¹ng: `PTC`â†’`1` Â· `PTTT`â†’`2` Â· `VTP`â†’`3` Â· cĂ²n láº¡iâ†’`4`.
        //   Sáº¯p xáº¿p cuá»‘i: `order by RONo asc, ItemIndex DESC, rankType asc` â€” `ItemIndex` **giáº£m dáº§n** nĂªn
        //   `2` (CĂ´ng) Ä‘á»©ng TRÆ¯á»C `1` (Phá»¥ tĂ¹ng). Äá»c lÆ°á»›t ráº¥t dá»… Ä‘áº£o ngÆ°á»£c chá»— nĂ y.
        //
        // â ï¸ `PartPrice` cá»§a dĂ²ng cĂ´ng (vĂ  `ServicePrice` cá»§a dĂ²ng phá»¥ tĂ¹ng) lĂ  `''` â€” **chuá»—i rá»—ng, KHĂ”NG pháº£i NULL**.
        //   NĂªn `isnull(t.PartPrice, 0.0)` á»Ÿ dĂ²ng tá»•ng **khĂ´ng bao giá» kĂ­ch hoáº¡t**; sá»‘ 0 cĂ³ Ä‘Æ°á»£c lĂ  nhá» SQL Server
        //   Ă©p ngáº§m `''` â†’ 0 khi há»£p kiá»ƒu UNION. Guard chá»‘ng NULL á»Ÿ Ä‘Ă¢y lĂ  **guard cháº¿t**.
        // â ï¸ `order by RONo, ItemIndex` Ä‘áº·t trong cĂ¢u `SELECT â€¦ INTO #tbl_part_tmp` â€” ORDER BY trĂªn SELECT INTO
        //   **khĂ´ng báº£o Ä‘áº£m thá»© tá»± gĂ¬ cáº£**; thá»© tá»± tháº­t do cĂ¢u SELECT cuá»‘i quyáº¿t Ä‘á»‹nh. DĂ²ng thá»«a.
        // â ï¸ `--AND rwrs.WarrantyStatus = 'ACCE'` bá»‹ comment á»Ÿ **cáº£ hai** nhĂ¡nh (giá»‘ng #303): lá»c ACCE chá»‰ Ä‘áº·t á»Ÿ
        //   **Ä‘áº§u Ä‘á» nghá»‹**, má»i dĂ²ng con Ä‘á»u Ä‘Æ°á»£c tĂ­nh. Giá»¯ 1:1 (luáº­t B).
        // â ï¸ WS Ä‘áº·t `strFunctionName = "SerWarrantyAcceptRpt"` (KHĂ”NG cĂ³ `_GetAll`) â‡’ **nháº­t kĂ½ vĂ  phĂ¢n quyá»n cá»§a
        //   nĂºt nĂ y ghi dÆ°á»›i tĂªn nĂºt kia**. Tra log theo tĂªn hĂ m sáº½ láº«n hai nĂºt vĂ o nhau.
        // đŸ“Œ Báº£n `_GetAll_WH` (`WarrantyReport.cs:14329` â€” náº±m cĂ¹ng file, KHĂ”NG á»Ÿ `WH.cs`): diff 24 dĂ²ng,
        //   **khĂ´ng dĂ²ng nĂ o lá»‡ch nghiá»‡p vá»¥** (`_dbDealer`â†’`_dbWH`, `Mst_Dealer` bá» tiá»n tá»‘). KhĂ´ng cáº§n `scope`.
        // ===== đŸ”´ #409 Ă” CHá»ŒN Äáº I LĂ Lá»ŒC THEO **NGĂ€Y Táº O**, CĂ’N BĂO CĂO Lá»ŒC THEO **NGĂ€Y DUYá»†T** =====
        // TRACE (thĂ¢n WS trÆ°á»›c, lá»‡ #405): `FrmWarrantyReportAcceptRpt.Init()` â†’
        //   `Ser_ROWarrantyReportHTCDealer_Get(deMonth.ToString("yyyy-MM"), bFlagWH)` (`â€¦Serivce.cs:1528`)
        //   â†’ WS `Ser_ROWarrantyReportHTCDealer_Get` (`WSCarSv.asmx.cs:20198`)
        //   â†’ biz `Ser_ROWarrantyReportHTCDealer_Get` (`WarrantyReport.cs:18448`).
        //
        // đŸ”´ **Báº¤T Äá»I Xá»¨NG THáº¬T Sá»° Cá»¦A MĂ€N NĂ€Y**: Ă´ *NgĂ y duyá»‡t tá»«* (`deMonth`) vá»«a náº¡p danh sĂ¡ch Ä‘áº¡i lĂ½,
        //   vá»«a lĂ  má»‘c lá»c bĂ¡o cĂ¡o â€” nhÆ°ng **hai bĂªn lá»c trĂªn HAI Cá»˜T KHĂC NHAU**:
        //     Â· Náº¡p combo : `convert(char(7), td.**CreatedDate**, 120) = 'yyyy-MM'`
        //     Â· BĂ¡o cĂ¡o   : `convert(char(10), rwr.**ApprovedDate**, 120)` trong khoáº£ng (#406)
        //   â‡’ Äá» nghá»‹ **táº¡o thĂ¡ng trÆ°á»›c, duyá»‡t thĂ¡ng nĂ y**: Ä‘áº¡i lĂ½ Ä‘Ă³ **KHĂ”NG cĂ³ trong danh sĂ¡ch chá»n**,
        //     dĂ¹ bĂ¡o cĂ¡o cá»§a nĂ³ cĂ³ dá»¯ liá»‡u. NgÆ°á»i dĂ¹ng khĂ´ng tĂ¬m tháº¥y Ä‘áº¡i lĂ½ vĂ  káº¿t luáº­n "thĂ¡ng nĂ y khĂ´ng cĂ³".
        //   â‡’ NgÆ°á»£c láº¡i, Ä‘áº¡i lĂ½ **táº¡o thĂ¡ng nĂ y nhÆ°ng chÆ°a duyá»‡t xong** váº«n hiá»‡n trong combo rá»“i cho ra
        //     bĂ¡o cĂ¡o **rá»—ng**. Cáº£ hai chiá»u Ä‘á»u im láº·ng.
        //   đŸ“Œ Giá»¯ 1:1 (lá»c theo ngĂ y Táº O) vĂ  tráº£ kĂ¨m `dealersByApprovedDate` + `mismatch` Ä‘á»ƒ nhĂ¬n tháº¥y lá»‡ch.
        //
        // â ï¸ **NGOáº I Lá»† cá»§a lá»‡ #401**: láº§n nĂ y toĂ¡n tá»­ **KHĂ”NG** náº±m á»Ÿ táº§ng service â€” form truyá»n chuá»—i
        //   `yyyy-MM` **tráº§n**, vĂ  chĂ­nh **BIZ** ghĂ©p dáº¥u báº±ng: `BuildClause(â€¦, "=" + strMonthConditionList, â€¦)`.
        //   â‡’ Vá»‹ trĂ­ toĂ¡n tá»­ **khĂ´ng cĂ³ quy luáº­t cá»‘ Ä‘á»‹nh**; pháº£i Ä‘á»c cáº£ hai táº§ng, Ä‘á»«ng suy tá»« hĂ m khĂ¡c.
        // â ï¸ DĂ¹ng `with(nolock)` **viáº¿t tháº³ng**, khĂ´ng pháº£i dáº¥u `--//[mylock]` â‡’ cháº¥p nháº­n Ä‘á»c báº©n.
        // â ï¸ TĂªn hĂ m WH lĂ  `_GetWH` (**khĂ´ng** pháº£i `_Get_WH`) â€” láº¡i má»™t quy Æ°á»›c Ä‘áº·t tĂªn ná»¯a trong cĂ¹ng file.
        //   Diff hai thĂ¢n: chá»‰ Ä‘á»•i CSDL, **khĂ´ng lá»‡ch nghiá»‡p vá»¥** â‡’ khĂ´ng cáº§n `scope`.
        // ===== đŸ”´đŸ”´đŸ”´ #779 `Ser_ROWarrantyReportHTCDealer_Get` â†” `_GetWH` â€” TOĂN Tá»¬ "=" Ná»I Cá»¨NG LĂ€M Máº¤T Lá»°A CHá»ŒN "Má»ŒI THĂNG" =====
        // `WarrantyReport.cs:18448-18572` md5 `536f931f` (116 dĂ²ng) â†” `:18573-18698` md5 `33303d14` (117 dĂ²ng).
        // DIFF trá»n hĂ m: chá»‰ khĂ¡c **handle** (`_dbDealer` vs `_dbWH`), **nguá»“n `Mst_Dealer`** (CommonCenter vs cá»¥c bá»™),
        // tĂªn hĂ m/mĂ£ lá»—i vĂ  **má»™t khĂ¡c biá»‡t khoáº£ng tráº¯ng** â‡’ cáº·p nĂ y **lĂ nh vá» nghiá»‡p vá»¥** (khĂ¡c cáº·p á»Ÿ #771).
        //
        // đŸ”´đŸ”´đŸ”´ **`"=" + strMonthConditionList` â€” Bá» TRá»NG THĂNG THĂŒ BĂO CĂO Rá»–NG, KHĂ”NG PHáº¢I "Má»ŒI THĂNG"**
        //   Cáº£ hai báº£n viáº¿t:
        //     `BuildClause("and", "convert(char(7), td.CreatedDate, 120)", **"=" + strMonthConditionList**, "@p", ref alParamsCoupleSql)`
        //   Ná»‘i cá»©ng toĂ¡n tá»­ `=` vĂ o **trÆ°á»›c** giĂ¡ trá»‹ lĂ  cĂ¡ch quen thuá»™c Ä‘á»ƒ `BuildClause` **khĂ´ng bá» im láº·ng** Ä‘iá»u kiá»‡n (#410).
        //   NhÆ°ng Ä‘á»c thĂ¢n `BuildClause` (`CommonUtils/DataUtils.cs:1074`) má»›i tháº¥y há»‡ quáº£ tháº­t:
        //     `if (strConditionList == null) return "";`
        //     `strConditionList = strConditionList.Trim().ToUpper();`
        //     `if (strConditionList.Length < 1) return "";`   â† **chá»‰ bá» Ä‘iá»u kiá»‡n khi chuá»—i Rá»–NG**
        //   Vá»›i `"=" + ""` (hoáº·c `"=" + null`, C# ná»‘i `null` thĂ nh `""`) thĂ¬ chuá»—i lĂ  `"="` â‡’ **Length = 1**, **khĂ´ng rá»—ng**
        //   â‡’ Ä‘i tiáº¿p, `StartsWith("=")` â‡’ sinh `and convert(char(7), td.CreatedDate, 120) = @p0` vá»›i **`@p0` lĂ  chuá»—i rá»—ng**
        //   â‡’ **khĂ´ng thĂ¡ng nĂ o khá»›p** â‡’ **bĂ¡o cĂ¡o tráº£ Rá»–NG**.
        //   â‡’ VĂ  vĂ¬ `"="` **luĂ´n** Ä‘Æ°á»£c ná»‘i vĂ o, **khĂ´ng cĂ³ cĂ¡ch nĂ o** xin "má»i thĂ¡ng" qua tham sá»‘ nĂ y â€” ká»ƒ cáº£ bá» trá»‘ng.
        //   đŸ“Œ ÄĂ¢y lĂ  máº·t trĂ¡i cá»§a thá»§ thuáº­t chá»‘ng-bá»-im-láº·ng: nĂ³ **Ä‘á»•i im láº·ng "tráº£ háº¿t" thĂ nh im láº·ng "tráº£ rá»—ng"**.
        //     CĂ¹ng há» ná»£ `zonecode-null-vs-empty-filter` Ä‘Ă£ ghi trong sá»•, nhÆ°ng láº§n nĂ y **xĂ¡c minh báº±ng cĂ¡ch Ä‘á»c thĂ¢n
        //     `BuildClause`**, khĂ´ng suy Ä‘oĂ¡n.
        //
        // đŸ”´ **Lá»ŒC THĂNG Báº°NG CHUá»–I**: `convert(char(7), td.CreatedDate, 120)` cho ra `yyyy-MM` â‡’ so **chuá»—i** trĂªn má»™t
        //   biá»ƒu thá»©c cá»§a cá»™t â‡’ **khĂ´ng dĂ¹ng Ä‘Æ°á»£c index** trĂªn `CreatedDate` â‡’ quĂ©t báº£ng má»—i láº§n má»Ÿ bĂ¡o cĂ¡o.
        // đŸ”´ **`inner join Mst_Dealer` á»Ÿ Cáº¢ HAI Báº¢N, nhÆ°ng Láº¤Y Tá»ª HAI NÆ I**: báº£n Ä‘áº¡i lĂ½ Ä‘á»c
        //   `[@strDBName_CommonCenter].[dbo].Mst_Dealer` (`_strConfig_DBName_**Main**` â€” láº§n thá»© **nÄƒm** gáº·p tĂªn háº±ng nĂ³i dá»‘i,
        //   sau #745/#750/#763/#768), báº£n kho Ä‘á»c `Mst_Dealer` **cá»¥c bá»™** â‡’ náº¿u danh má»¥c Ä‘áº¡i lĂ½ á»Ÿ kho thiáº¿u má»™t mĂ£ thĂ¬
        //   báº£n `_GetWH` **nuá»‘t dĂ²ng** trong khi báº£n kia váº«n hiá»‡n (khuĂ´n Ä‘Ă£ gáº·p á»Ÿ #771).
        // đŸ”´ `with(nolock)` viáº¿t **thĂ´** (khĂ´ng qua marker `--//[mylock]`) â‡’ Ä‘á»c Ä‘Æ°á»£c dá»¯ liá»‡u chÆ°a commit (há» #752).
        // đŸ“Œ Mini: endpoint dÆ°á»›i Ä‘Ă¢y bá»• sung cá», vĂ  **cho phĂ©p bá» trá»‘ng `month` Ä‘á»ƒ láº¥y Má»ŒI thĂ¡ng** â€” khĂ¡c nguá»“n CĂ“ CHá»¦ Ă,
        //   vĂ¬ á»Ÿ nguá»“n lá»±a chá»n Ä‘Ă³ **khĂ´ng tá»“n táº¡i**.
        app.MapGet("/api/report/warranty-accept/dealers", async (AppDbContext db, ITenantContext t,
            string? month) =>
        {
            // `WarrantyStatus in ('ACCE')` â€” chá»‰ Ä‘á» nghá»‹ ÄĂƒ CHáº¤P THUáº¬N.
            var accepted = await db.ServiceWarrantyClaims
                .Where(x => x.OrgId == t.OrgId && x.WarrantyStatus == "Accepted")
                .Select(x => new { x.DealerCode, x.CreatedAt, x.ApprovedDate })
                .ToListAsync();

            var m = (month ?? "").Trim();
            // So CHUá»–I `yyyy-MM` â€” Ä‘Ăºng `convert(char(7), â€¦, 120)` cá»§a nguá»“n.
            var byCreated = accepted
                .Where(x => m.Length == 0 || x.CreatedAt.ToString("yyyy-MM") == m)
                .Select(x => x.DealerCode).Where(d => !string.IsNullOrWhiteSpace(d))
                .Distinct().ToList();
            // Chá»‰ Ä‘á»ƒ Äá»I CHIáº¾U â€” khĂ´ng pháº£i hĂ nh vi nguá»“n.
            var byApproved = accepted
                .Where(x => m.Length == 0
                    || (x.ApprovedDate != null && x.ApprovedDate.Value.ToString("yyyy-MM") == m))
                .Select(x => x.DealerCode).Where(d => !string.IsNullOrWhiteSpace(d))
                .Distinct().ToList();

            var names = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync();
            var nameOf = names.GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);

            // `inner join Mst_Dealer` â‡’ mĂ£ khĂ´ng cĂ³ trong danh má»¥c Ä‘áº¡i lĂ½ thĂ¬ Bá» LOáº I, khĂ´ng hiá»‡n lĂªn combo.
            var rows = byCreated.Where(d => nameOf.ContainsKey(d!))
                .Select(d => new { dealerCode = d, dealerName = nameOf[d!] })
                .OrderBy(x => x.dealerCode).ToList();
            var notInMaster = byCreated.Where(d => !nameOf.ContainsKey(d!)).OrderBy(x => x).ToList();

            var missingFromCombo = byApproved.Except(byCreated).OrderBy(x => x).ToList();
            var comboButNoReport = byCreated.Except(byApproved).OrderBy(x => x).ToList();

            return Results.Ok(new
            {
                month = m, count = rows.Count, rows,
                // ===== #779: cáº·p `Ser_ROWarrantyReportHTCDealer_Get` â†” `_GetWH` =====
                sourceHardcodesEqualsOperator = "#779: nguon goi BuildClause(..., \"=\" + strMonthConditionList, ...). Doc than BuildClause (DataUtils.cs:1074): chi return rong khi chuoi RONG; \"=\" + \"\" = \"=\" co Length=1 nen KHONG rong => sinh and convert(char(7),CreatedDate,120) = @p0 voi @p0 rong => bao cao RONG chu khong phai moi thang",
                sourceHasNoAllMonthsOption = "#779: vi \"=\" LUON duoc noi vao, KHONG co cach nao xin moi thang qua tham so nay; Mini cho bo trong month = lay tat ca (KHAC NGUON CO CHU Y)",
                sourceFiltersMonthAsString = "#779: convert(char(7), td.CreatedDate, 120) => so CHUOI tren bieu thuc cua cot => khong dung duoc index, quet bang moi lan mo bao cao",
                sourceTwoVersionsReadDealerFromDifferentDb = "#779: ban dai ly doc [@strDBName_CommonCenter].[dbo].Mst_Dealer (= _strConfig_DBName_Main â€” lan thu NAM sau #745/#750/#763/#768), ban kho doc Mst_Dealer CUC BO => thieu ma o kho thi ban _GetWH nuot dong (khuon #771)",
                sourcePairIsCleanOtherwise = "#779: DIFF tron ham cap Get/_GetWH chi khac handle, nguon Mst_Dealer, ten ham/ma loi va mot khac biet khoang trang => LANH ve nghiep vu, khac cap o #771",
                filterColumnNote = "Danh sĂ¡ch nĂ y lá»c theo NGĂ€Y Táº O (CreatedDate), trong khi bĂ¡o cĂ¡o lá»c theo "
                    + "NGĂ€Y DUYá»†T (ApprovedDate) â€” hai cá»™t khĂ¡c nhau trĂªn cĂ¹ng má»™t Ă´ nháº­p.",
                dealersByApprovedDate = byApproved.OrderBy(x => x),
                missingFromCombo,
                missingFromComboNote = missingFromCombo.Count > 0
                    ? "CĂ¡c Ä‘áº¡i lĂ½ nĂ y CĂ“ Ä‘á» nghá»‹ Ä‘Æ°á»£c duyá»‡t trong thĂ¡ng nhÆ°ng KHĂ”NG hiá»‡n trong Ă´ chá»n "
                      + "(Ä‘á» nghá»‹ táº¡o tá»« thĂ¡ng trÆ°á»›c) â‡’ ngÆ°á»i dĂ¹ng khĂ´ng chá»n Ä‘Æ°á»£c, tÆ°á»Ÿng lĂ  khĂ´ng cĂ³ dá»¯ liá»‡u."
                    : null,
                comboButNoReport,
                comboButNoReportNote = comboButNoReport.Count > 0
                    ? "CĂ¡c Ä‘áº¡i lĂ½ nĂ y HIá»†N trong Ă´ chá»n nhÆ°ng bĂ¡o cĂ¡o sáº½ Rá»–NG (táº¡o trong thĂ¡ng, chÆ°a duyá»‡t xong)."
                    : null,
                notInMaster,
                notInMasterNote = notInMaster.Count > 0
                    ? "CĂ³ Ä‘á» nghá»‹ mang mĂ£ Ä‘áº¡i lĂ½ KHĂ”NG náº±m trong danh má»¥c Mst_Dealer; inner join cá»§a nguá»“n loáº¡i "
                      + "chĂºng khá»i Ă´ chá»n â‡’ dá»¯ liá»‡u Ä‘Ă³ khĂ´ng ai xem Ä‘Æ°á»£c tá»« mĂ n nĂ y."
                    : null,
                operatorLocationNote = "ToĂ¡n tá»­ '=' do BIZ ghĂ©p (BuildClause(â€¦, \"=\" + month, â€¦)), KHĂ”NG do táº§ng "
                    + "service â€” ngÆ°á»£c vá»›i cĂ¡c hĂ m khĂ¡c cĂ¹ng mĂ n. Vá»‹ trĂ­ toĂ¡n tá»­ khĂ´ng cĂ³ quy luáº­t cá»‘ Ä‘á»‹nh.",
                nolockNote = "Nguá»“n dĂ¹ng with(nolock) viáº¿t tháº³ng (khĂ´ng pháº£i dáº¥u --//[mylock]) â‡’ cháº¥p nháº­n Ä‘á»c báº©n.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/warranty-accept/lines", async (AppDbContext db, ITenantContext t,
            string? dealer, string? from, string? to, decimal? vat) =>
        {
            var q = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId && x.WarrantyStatus == "Accepted");
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            var claims = await q.AsNoTracking().ToListAsync();

            // Lá»c ngĂ y duyá»‡t: KHOáº¢NG, so CHUá»–I `yyyy-MM-dd` â€” cĂ¹ng luáº­t #406.
            string DK(DateTime? d) => d == null ? "" : d.Value.ToString("yyyy-MM-dd");
            var dFrom = (from ?? "").Trim(); var dTo = (to ?? "").Trim();
            if (dFrom.Length > 0) claims = claims.Where(x => string.CompareOrdinal(DK(x.ApprovedDate), dFrom) >= 0).ToList();
            if (dTo.Length > 0) claims = claims.Where(x => string.CompareOrdinal(DK(x.ApprovedDate), dTo) <= 0).ToList();

            var byId = claims.ToDictionary(c => c.Id);
            var ids = claims.Select(c => c.Id).ToList();
            var svcQ = db.WarrantyClaimServiceItems.Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId));
            var partQ = db.WarrantyClaimPartItems.Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId));
            if (vat.HasValue) { svcQ = svcQ.Where(i => i.VAT == vat.Value); partQ = partQ.Where(i => i.Vat == vat.Value); }
            var svcItems = await svcQ.AsNoTracking().ToListAsync();
            var partItems = await partQ.AsNoTracking().ToListAsync();

            var rows = new List<WarrantyAcceptLineRow>();
            // --- NhĂ¡nh CĂ”NG: ItemIndex = "2", PartPrice = 0 (nguá»“n Ä‘á»ƒ '' rá»“i bá»‹ Ă©p vá» 0).
            foreach (var i in svcItems)
            {
                if (!byId.TryGetValue(i.ClaimId, out var c)) continue;
                var price = (i.Factor ?? 0) * (i.Price ?? 0) + (i.Factor ?? 0) * (i.Price ?? 0) * (i.VAT ?? 0) * 0.01m;
                var rank = i.ROWSerType == "CVC" ? "1" : i.ROWSerType == "CVPSN" ? "2" : "3";
                rows.Add(new WarrantyAcceptLineRow(c.RONo, c.Vin, "CĂ´ng", i.VAT ?? 0,
                    i.SerCode, i.SerName, price, 0m, price, "2", rank));
            }
            // --- NhĂ¡nh PHá»¤ TĂ™NG: ItemIndex = "1", ServicePrice = 0. Quantity CHá»ˆ nhĂ¢n á»Ÿ nhĂ¡nh nĂ y.
            foreach (var i in partItems)
            {
                if (!byId.TryGetValue(i.ClaimId, out var c)) continue;
                var price = i.Factor * i.Price * i.Quantity + i.Factor * i.Price * i.Quantity * i.Vat * 0.01m;
                var rank = i.RowPartType == "PTC" ? "1" : i.RowPartType == "PTTT" ? "2"
                         : i.RowPartType == "VTP" ? "3" : "4";
                rows.Add(new WarrantyAcceptLineRow(c.RONo, c.Vin, "Phá»¥ tĂ¹ng", i.Vat,
                    i.PartCode, i.PartName, 0m, price, price, "1", rank));
            }

            // đŸ”´ ItemIndex sáº¯p GIáº¢M Dáº¦N â‡’ CĂ´ng ("2") Ä‘á»©ng TRÆ¯á»C Phá»¥ tĂ¹ng ("1").
            rows = rows.OrderBy(r => r.RONo).ThenByDescending(r => r.ItemIndex).ThenBy(r => r.RankType).ToList();

            // INNER JOIN cá»§a nguá»“n â‡’ Ä‘á» nghá»‹ khĂ´ng cĂ³ dĂ²ng nĂ o bá»‹ LOáº I. Äáº¿m ra Ä‘á»ƒ tháº¥y chĂªnh vá»›i bĂ¡o cĂ¡o tá»•ng.
            var claimsWithLines = rows.Select(r => r.RONo).Distinct().Count();
            var claimsDropped = claims.Count - claims.Count(c => svcItems.Any(i => i.ClaimId == c.Id)
                                                              || partItems.Any(i => i.ClaimId == c.Id));

            return Results.Ok(new
            {
                count = rows.Count,
                acceptedClaims = claims.Count, claimsWithLines, claimsDropped,
                grandServicePrice = rows.Sum(r => r.ServicePrice),
                grandPartPrice = rows.Sum(r => r.PartPrice),
                shapeNote = "ÄĂ¢y lĂ  bĂ¡o cĂ¡o Má»¨C DĂ’NG (má»—i dĂ²ng cĂ´ng / má»—i dĂ²ng phá»¥ tĂ¹ng má»™t báº£n ghi), KHĂC "
                    + "/api/report/warranty-accept vá»‘n gá»™p má»—i Ä‘á» nghá»‹ thĂ nh Má»˜T dĂ²ng. Sá»‘ dĂ²ng hai bĂªn khĂ¡c nhau "
                    + "lĂ  Ä‘Ăºng, khĂ´ng pháº£i lá»—i.",
                droppedNote = claimsDropped > 0
                    ? $"{claimsDropped} Ä‘á» nghá»‹ Ä‘Ă£ duyá»‡t KHĂ”NG cĂ³ dĂ²ng nĂ o nĂªn bá»‹ INNER JOIN loáº¡i khá»i bĂ¡o cĂ¡o chi "
                      + "tiáº¿t, nhÆ°ng VáºªN hiá»‡n á»Ÿ bĂ¡o cĂ¡o tá»•ng (bĂªn Ä‘Ă³ dĂ¹ng RIGHT JOIN). ÄĂ¢y lĂ  nguá»“n lá»‡ch tá»•ng tháº­t sá»±."
                    : null,
                sortNote = "Sáº¯p xáº¿p: RONo tÄƒng, ItemIndex GIáº¢M (CĂ´ng trÆ°á»›c Phá»¥ tĂ¹ng), rankType tÄƒng "
                    + "(cĂ´ng CVC<CVPSN<khĂ¡c; phá»¥ tĂ¹ng PTC<PTTT<VTP<khĂ¡c).",
                deadGuardNote = "Nguá»“n dĂ¹ng isnull(PartPrice, 0.0) nhÆ°ng giĂ¡ trá»‹ lĂ  CHUá»–I Rá»–NG chá»© khĂ´ng pháº£i NULL "
                    + "â‡’ guard Ä‘Ă³ khĂ´ng bao giá» kĂ­ch hoáº¡t; sá»‘ 0 do SQL Ă©p ngáº§m '' â†’ 0 khi há»£p kiá»ƒu UNION.",
                logNameNote = "WS Ä‘áº·t strFunctionName = \"SerWarrantyAcceptRpt\" (thiáº¿u _GetAll) â‡’ nháº­t kĂ½/phĂ¢n "
                    + "quyá»n cá»§a nĂºt chi tiáº¿t ghi láº«n vá»›i nĂºt xem bĂ¡o cĂ¡o.",
                rows,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #408 Káº¾T XUáº¤T CHI TIáº¾T â€” **HAI KIá»‚U LĂ€M TRĂ’N KHĂC NHAU trong CĂ™NG má»™t dĂ²ng** =====
        // Nguá»“n: `FrmWarrantyReportAcceptRpt.btnExportExcelDtl_Click` (`:703`) â†’
        //   `SerWarrantyAcceptRptDtlAllDealer(from, to, bFlagWH)` (`SerROWarrantyReportSerivce.cs:1442`).
        // â ï¸ HĂ m service nĂ y gá»i Ä‘Ăºng WS `SerWarrantyAcceptRpt_GetAll` cá»§a #407, chá»‰ bá» trá»‘ng Ä‘áº¡i lĂ½ vĂ  VAT
        //   â‡’ **khĂ´ng cĂ³ truy váº¥n má»›i**. ToĂ n bá»™ giĂ¡ trá»‹ cá»§a lÆ°á»£t nĂ y náº±m á»Ÿ pháº§n form NHĂ€O Láº I dá»¯ liá»‡u.
        //
        // đŸ”´ **Ba sá»‘ tiá»n trĂªn má»™t dĂ²ng, lĂ m trĂ²n theo BA cĂ¡ch â€” nĂªn chĂºng KHĂ”NG cá»™ng khá»›p nhau**:
        //   1. `ServicePrice` vĂ  `PartPrice` bá»‹ **ghi Ä‘Ă¨** báº±ng `Convert.ToInt32(...)` â‡’ lĂ m trĂ²n **NGĂ‚N HĂ€NG**
        //      (ties-to-even): `0.5`â†’`0`, `1.5`â†’`2`, `2.5`â†’`2`.
        //   2. `TOTALAMOUNT` tĂ­nh tá»« **giĂ¡ trá»‹ Gá»C chÆ°a lĂ m trĂ²n** (biáº¿n `partPrice`/`servicePrice` mĂ  `TryParse`
        //      láº¥y ra **TRÆ¯á»C** khi ghi Ä‘Ă¨), rá»“i `Math.Round(..., AwayFromZero)` â‡’ lĂ m trĂ²n **RA XA Sá» 0**.
        //   â‡’ VĂ­ dá»¥ cĂ´ng `0.5` + phá»¥ tĂ¹ng `0.5`: hai cá»™t hiá»ƒn thá»‹ `0` vĂ  `0`, cá»™t tá»•ng hiá»ƒn thá»‹ `1`.
        //     NgÆ°á»i Ä‘á»c file tháº¥y **0 + 0 = 1**. KhĂ´ng cĂ³ lá»—i nĂ o Ä‘Æ°á»£c bĂ¡o â€” Ä‘Ă¢y lĂ  hĂ nh vi tháº­t cá»§a nguá»“n.
        //   3. Cá»™t `TOTALPRICE` **do SQL tĂ­nh** (tá»•ng chĂ­nh xĂ¡c, khĂ´ng lĂ m trĂ²n) thĂ¬ bá»‹ **XOĂ khá»i file**
        //      cĂ¹ng vá»›i `RANKTYPE` â‡’ con sá»‘ Ä‘Ăºng duy nháº¥t bá»‹ bá» Ä‘i, giá»¯ láº¡i con sá»‘ Ä‘Ă£ bá»‹ nhĂ o.
        //
        // â ï¸ `Convert.ToInt32` **NĂ‰M OverflowException** khi vÆ°á»£t `2_147_483_647`. Vá»›i tiá»n VNÄ Ä‘Ă¢y khĂ´ng pháº£i
        //   giáº£ thuyáº¿t xa vá»i: má»™t dĂ²ng > 2,1 tá»· lĂ  **sáº­p cáº£ thao tĂ¡c káº¿t xuáº¥t**, khĂ´ng pháº£i sai má»™t Ă´.
        //   đŸ“Œ **Cá» Ă Lá»†CH NGUá»’N**: MiniHTC KHĂ”NG nĂ©m â€” káº¹p giĂ¡ trá»‹ vĂ  Ä‘áº¿m vĂ o `int32OverflowRows`,
        //     vĂ¬ má»™t API sáº­p vĂ¬ dá»¯ liá»‡u thĂ¬ khĂ´ng nĂ³i cho ai biáº¿t Ä‘iá»u gĂ¬; con sá»‘ Ä‘áº¿m thĂ¬ cĂ³.
        // â ï¸ DĂ²ng cĂ´ng cĂ³ `PartPrice` rá»—ng â‡’ `double.TryParse("")` **tháº¥t báº¡i** â‡’ nhĂ¡nh ghi Ä‘Ă¨ **khĂ´ng cháº¡y**,
        //   vĂ  biáº¿n cá»¥c bá»™ giá»¯ nguyĂªn `0`. VĂ´ tĂ¬nh Ä‘Ăºng, nhÆ°ng Ä‘Ăºng do `TryParse` há»ng chá»© khĂ´ng do guard nĂ o.
        app.MapGet("/api/report/warranty-accept/lines/export", async (AppDbContext db, ITenantContext t,
            string? from, string? to) =>
        {
            // Äáº¡i lĂ½ + VAT Ä‘á»ƒ TRá»NG = má»i Ä‘áº¡i lĂ½, má»i má»©c VAT (Ä‘Ăºng nguá»“n).
            var claims = await db.ServiceWarrantyClaims
                .Where(x => x.OrgId == t.OrgId && x.WarrantyStatus == "Accepted").AsNoTracking().ToListAsync();
            string DK(DateTime? d) => d == null ? "" : d.Value.ToString("yyyy-MM-dd");
            var dFrom = (from ?? "").Trim(); var dTo = (to ?? "").Trim();
            if (dFrom.Length > 0) claims = claims.Where(x => string.CompareOrdinal(DK(x.ApprovedDate), dFrom) >= 0).ToList();
            if (dTo.Length > 0) claims = claims.Where(x => string.CompareOrdinal(DK(x.ApprovedDate), dTo) <= 0).ToList();

            var byId = claims.ToDictionary(c => c.Id);
            var ids = claims.Select(c => c.Id).ToList();
            var svcItems = await db.WarrantyClaimServiceItems
                .Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId)).AsNoTracking().ToListAsync();
            var partItems = await db.WarrantyClaimPartItems
                .Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId)).AsNoTracking().ToListAsync();

            // INNER JOIN cá»§a #407 váº«n Ă¡p: Ä‘á» nghá»‹ khĂ´ng cĂ³ dĂ²ng nĂ o thĂ¬ khĂ´ng xuáº¥t hiá»‡n.
            var raw = new List<(string? RONo, string? FrameNo, string ItemType, decimal VAT,
                string? ItemCode, string? ItemName, decimal Service, decimal Part, string ItemIndex, string Rank)>();
            foreach (var i in svcItems)
            {
                if (!byId.TryGetValue(i.ClaimId, out var c)) continue;
                var p = (i.Factor ?? 0) * (i.Price ?? 0) + (i.Factor ?? 0) * (i.Price ?? 0) * (i.VAT ?? 0) * 0.01m;
                raw.Add((c.RONo, c.Vin, "CĂ´ng", i.VAT ?? 0, i.SerCode, i.SerName, p, 0m, "2",
                    i.ROWSerType == "CVC" ? "1" : i.ROWSerType == "CVPSN" ? "2" : "3"));
            }
            foreach (var i in partItems)
            {
                if (!byId.TryGetValue(i.ClaimId, out var c)) continue;
                var p = i.Factor * i.Price * i.Quantity + i.Factor * i.Price * i.Quantity * i.Vat * 0.01m;
                raw.Add((c.RONo, c.Vin, "Phá»¥ tĂ¹ng", i.Vat, i.PartCode, i.PartName, 0m, p, "1",
                    i.RowPartType == "PTC" ? "1" : i.RowPartType == "PTTT" ? "2"
                        : i.RowPartType == "VTP" ? "3" : "4"));
            }
            raw = raw.OrderBy(r => r.RONo).ThenByDescending(r => r.ItemIndex).ThenBy(r => r.Rank).ToList();

            // Convert.ToInt32 trĂªn decimal = lĂ m trĂ²n NGĂ‚N HĂ€NG (ties-to-even) â€” giá»‘ng há»‡t nguá»“n.
            int overflow = 0;
            long ToInt32Like(decimal v)
            {
                var r = Math.Round(v, 0, MidpointRounding.ToEven);
                if (r > int.MaxValue || r < int.MinValue) { overflow++; return r > 0 ? int.MaxValue : int.MinValue; }
                return (long)r;
            }

            var rows = new List<object>();
            decimal sumColumns = 0m, sumTotalAmount = 0m, sumExact = 0m;
            foreach (var r in raw)
            {
                // đŸ”´ Cá»™t: ToEven. Tá»•ng: AwayFromZero TRĂN GIĂ TRá» Gá»C. Hai kiá»ƒu lĂ m trĂ²n, má»™t dĂ²ng.
                var svcCol = ToInt32Like(r.Service);
                var partCol = ToInt32Like(r.Part);
                var totalAmount = Math.Round(r.Service + r.Part, 0, MidpointRounding.AwayFromZero);
                sumColumns += svcCol + partCol; sumTotalAmount += totalAmount; sumExact += r.Service + r.Part;
                rows.Add(new
                {
                    RONo = r.RONo, FrameNo = r.FrameNo, ItemType = r.ItemType, VAT = r.VAT,
                    ItemCode = r.ItemCode, ItemName = r.ItemName,
                    SERVICEPRICE = svcCol,      // Ä‘Ă£ Convert.ToInt32 (ToEven)
                    PARTPRICE = partCol,        // Ä‘Ă£ Convert.ToInt32 (ToEven)
                    TOTALAMOUNT = totalAmount,  // Math.Round(gá»‘c, AwayFromZero)
                    // TOTALPRICE vĂ  RANKTYPE bá»‹ nguá»“n XOĂ khá»i file â‡’ khĂ´ng tráº£.
                });
            }

            var columnsDisagree = sumColumns != sumTotalAmount;
            return Results.Ok(new
            {
                count = rows.Count,
                fileNameHint = "BaoCaoChapThuanBaoHanhChiTiet_" + DateTime.Now.ToString("yyyy_MM_dd") + ".xls",
                sumColumns, sumTotalAmount, sumExact, columnsDisagree,
                roundingNote = "SERVICEPRICE/PARTPRICE lĂ m trĂ²n NGĂ‚N HĂ€NG (Convert.ToInt32, ties-to-even); "
                    + "TOTALAMOUNT lĂ m trĂ²n RA XA 0 trĂªn GIĂ TRá» Gá»C chÆ°a lĂ m trĂ²n. Hai kiá»ƒu khĂ¡c nhau â‡’ trong file "
                    + "SERVICEPRICE + PARTPRICE cĂ³ thá»ƒ KHĂC TOTALAMOUNT ngay trĂªn cĂ¹ng má»™t dĂ²ng (0 + 0 = 1).",
                droppedColumnsNote = "Nguá»“n XOĂ hai cá»™t TOTALPRICE (tá»•ng CHĂNH XĂC do SQL tĂ­nh) vĂ  RANKTYPE khá»i "
                    + "file â‡’ con sá»‘ Ä‘Ăºng duy nháº¥t bá»‹ bá» Ä‘i. sumExact á»Ÿ Ä‘Ă¢y chĂ­nh lĂ  tá»•ng TOTALPRICE Ä‘Ă³.",
                int32OverflowRows = overflow,
                int32OverflowNote = overflow > 0
                    ? $"{overflow} dĂ²ng vÆ°á»£t Int32: nguá»“n sáº½ NĂ‰M OverflowException vĂ  Sáº¬P cáº£ thao tĂ¡c káº¿t xuáº¥t. "
                      + "MiniHTC Cá» Ă lá»‡ch â€” káº¹p giĂ¡ trá»‹ vĂ  Ä‘áº¿m ra Ä‘Ă¢y thay vĂ¬ nĂ©m."
                    : "Nguá»“n dĂ¹ng Convert.ToInt32 â‡’ má»™t dĂ²ng > 2.147.483.647 VNÄ sáº½ lĂ m Sáº¬P cáº£ thao tĂ¡c káº¿t xuáº¥t.",
                sameQueryNote = "DĂ¹ng chung WS SerWarrantyAcceptRpt_GetAll vá»›i /lines (#407), chá»‰ bá» trá»‘ng Ä‘áº¡i lĂ½ "
                    + "vĂ  VAT â€” khĂ´ng cĂ³ truy váº¥n má»›i.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/warranty-accept/export", async (AppDbContext db, ITenantContext t,
            string? from, string? to) =>
        {
            // Äáº¡i lĂ½ Ä‘á»ƒ TRá»NG = má»i Ä‘áº¡i lĂ½ (Ä‘Ăºng `strDealerCodeConditionList = ""` cá»§a nguá»“n).
            var claims = await db.ServiceWarrantyClaims
                .Where(x => x.OrgId == t.OrgId && x.WarrantyStatus == "Accepted").AsNoTracking().ToListAsync();
            var dFrom = (from ?? "").Trim(); var dTo = (to ?? "").Trim();
            string DK(DateTime? d) => d == null ? "" : d.Value.ToString("yyyy-MM-dd");
            if (dFrom.Length > 0) claims = claims.Where(x => string.CompareOrdinal(DK(x.ApprovedDate), dFrom) >= 0).ToList();
            if (dTo.Length > 0) claims = claims.Where(x => string.CompareOrdinal(DK(x.ApprovedDate), dTo) <= 0).ToList();

            var ids = claims.Select(c => c.Id).ToList();
            var svcItems = await db.WarrantyClaimServiceItems
                .Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId)).AsNoTracking().ToListAsync();
            var partItems = await db.WarrantyClaimPartItems
                .Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId)).AsNoTracking().ToListAsync();
            var svcByClaim = svcItems.GroupBy(i => i.ClaimId).ToDictionary(g => g.Key, g => g.ToList());
            var partByClaim = partItems.GroupBy(i => i.ClaimId).ToDictionary(g => g.Key, g => g.ToList());

            var dealerNames = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync();
            var dealerName = dealerNames.GroupBy(d => d.DealerCode)
                .ToDictionary(g => g.Key, g => g.First().DealerName);
            // Phá»¥ tĂ¹ng Lá»–I: nguá»“n join `Ser_MST_Part` theo `PartIDError` Ä‘á»ƒ láº¥y mĂ£ + tĂªn.
            var errIds = claims.Select(c => c.PartIDError).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            var errParts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && errIds.Contains(p.PartID))
                .Select(p => new { p.PartID, p.PartCode, p.PartName }).ToListAsync();
            var errByPartId = errParts.Where(p => p.PartID != null).GroupBy(p => p.PartID!)
                .ToDictionary(g => g.Key, g => g.First());

            // Dá»n vÄƒn báº£n Ä‘Ăºng nguá»“n â€” CarStatus bá»‹ bá» Cáº¢ khoáº£ng tráº¯ng, CusRequest thĂ¬ khĂ´ng.
            static string? Clean(string? v, bool stripSpace)
            {
                if (v == null) return null;
                var s = v.Replace("-", "").Replace("'", "").Replace("\n", "");
                if (stripSpace) s = s.Replace(" ", "");
                s = s.Trim();
                return s.Length > 255 ? s.Substring(0, 255) : s;
            }
            static string? TitleOne(string? v)
                => string.IsNullOrWhiteSpace(v) ? v : char.ToUpperInvariant(v![0]) + v.Substring(1).ToLowerInvariant();

            var rows = new List<object>();
            decimal roundedTotalSum = 0m, exactTotalSum = 0m;
            foreach (var c in claims)
            {
                var svs = svcByClaim.TryGetValue(c.Id, out var s1) ? s1 : new List<WarrantyClaimServiceItem>();
                var pts = partByClaim.TryGetValue(c.Id, out var p1) ? p1 : new List<WarrantyClaimPartItem>();
                decimal servicePrice = svs.Sum(i => (i.Factor ?? 0) * (i.Price ?? 0) + (i.Factor ?? 0) * (i.Price ?? 0) * (i.VAT ?? 0) * 0.01m);
                decimal partPrice = pts.Sum(i => i.Factor * i.Price * i.Quantity
                                                + i.Factor * i.Price * i.Quantity * i.Vat * 0.01m);
                // đŸ”´ LĂ m trĂ²n vá» Sá» NGUYĂN, ná»­a láº» ra xa 0 â€” Ä‘Ăºng `Math.Round(x, MidpointRounding.AwayFromZero)`.
                decimal exact = servicePrice + partPrice;
                decimal totalAmount = Math.Round(exact, 0, MidpointRounding.AwayFromZero);
                roundedTotalSum += totalAmount; exactTotalSum += exact;

                var mainSvc = svs.Where(i => i.ROWSerType == "CVC").OrderBy(i => i.Id).FirstOrDefault();
                var mainPart = pts.Where(i => i.RowPartType == "PTC").OrderBy(i => i.Id).FirstOrDefault();
                errByPartId.TryGetValue(c.PartIDError ?? "", out var ep);

                // Thá»© tá»± khai bĂ¡o dÆ°á»›i Ä‘Ă¢y = Ä‘Ăºng thá»© tá»± `SetOrdinal` cá»§a nguá»“n (ROWID/ROWNo Ä‘Ă£ bá»‹ bá»).
                rows.Add(new
                {
                    DealerCode = c.DealerCode,
                    DealerName = c.DealerCode != null && dealerName.TryGetValue(c.DealerCode, out var dn) ? dn : null,
                    RONo = c.RONo,
                    HTCROWNo = (string?)null,          // chÆ°a mĂ´ hĂ¬nh hoĂ¡ trong MiniHTC
                    FrameNo = c.Vin,
                    PlateNo = c.PlateNo,
                    WarrantyRegistrationDate = c.WarrantyRegistrationDate,
                    Km = c.Km,
                    PartCodeError = ep?.PartCode,
                    PartNameError = ep?.PartName,
                    ITEMCODE = mainPart?.PartCode ?? mainSvc?.SerCode,
                    ITEMNAME = TitleOne(mainPart?.PartName ?? mainSvc?.SerName),
                    PartCode = mainPart?.PartCode,
                    VieName = mainPart?.PartName,
                    Quantity = mainPart?.Quantity,
                    SerCode = mainSvc?.SerCode,
                    SerName = mainSvc?.SerName,
                    StdManHour = mainSvc?.StdManHour,
                    ErrorCodePN = c.ErrorCodePN,
                    ErrorCodeCD = c.ErrorCodeCD,
                    CarStatus = Clean(c.CarStatus, true),    // đŸ”´ bá» Cáº¢ khoáº£ng tráº¯ng
                    SERVICEPRICE = servicePrice,
                    PARTPRICE = partPrice,
                    TOTALAMOUNT = totalAmount,
                    // ===== #502 TRáº¢ Ná»¬A Ná»¢: nhĂ£n tráº¡ng thĂ¡i báº£o hĂ nh ÄĂƒ cĂ³ báº£ng mĂ£ (6 mĂ£, khĂ´ng ELSE) =====
                    // Báº£ng mĂ£ láº¥y Ä‘Ăºng CASE cá»§a nguá»“n (SENT/PEND/CONF/ACCE/REJ/REVERT) â€” Ä‘Ă£ dĂ¹ng á»Ÿ #460/#466.
                    WARRANTYSTATUSTEXT = c.WarrantyStatus switch
                    {
                        "SENT" => "Chá» xem xĂ©t",
                        "PEND" => "ChÆ°a gá»­i",
                        "CONF" => "Chá» duyá»‡t",
                        "ACCE" => "Cháº¥p thuáº­n B.H",
                        "REJ" => "KhĂ´ng duyá»‡t",
                        "REVERT" => "HTC HoĂ n tráº£",
                        _ => (string?)null,   // nguá»“n KHĂ”NG cĂ³ ELSE â‡’ mĂ£ láº¡ ra null
                    },
                    CusRequest = Clean(c.CusRequest, false),
                    StartDate = c.StartDate,
                    FinishedDate = c.FinishedDate,
                    CreatedDate = c.CreatedAt,
                });
            }

            return Results.Ok(new
            {
                count = rows.Count,
                fileNameHint = "BaoCaoChapThuanBaoHanh_" + DateTime.Now.ToString("yyyy_MM_dd") + ".xls",
                roundedTotalSum, exactTotalSum,
                roundingNote = "TOTALAMOUNT lĂ m trĂ²n vá» Sá» NGUYĂN (AwayFromZero) Tá»ªNG DĂ’NG rá»“i má»›i cá»™ng â‡’ "
                    + "roundedTotalSum cĂ³ thá»ƒ Lá»†CH exactTotalSum. ÄĂ¢y lĂ  chá»§ Ä‘Ă­ch cá»§a nguá»“n (khá»›p TotalAmount.Summary).",
                textCleanNote = "CusRequest bá» - ' vĂ  xuá»‘ng dĂ²ng; CarStatus bá» - ' VĂ€ TOĂ€N Bá»˜ khoáº£ng tráº¯ng; "
                    + "cáº£ hai cáº¯t cĂ²n 255 kĂ½ tá»± â€” Ä‘Ăºng nguá»“n.",
                // #502: WARRANTYSTATUSTEXT Ä‘Ă£ tráº£ (dĂ¹ng báº£ng mĂ£ 6 giĂ¡ trá»‹ cá»§a nguá»“n).
                //   HTCROWNo váº«n ná»£: nguá»“n láº¥y tá»« hĂ m vĂ´ hÆ°á»›ng SQL 
                //   â€” khĂ´ng tĂ¡i táº¡o Ä‘Æ°á»£c náº¿u chÆ°a biáº¿t thĂ¢n hĂ m Ä‘Ă³, nĂªn KHĂ”NG bá»‹a.
                // #502b Ná»¬A Ná»¢ ÄĂƒ TRáº¢: `WARRANTYSTATUSTEXT` nay dá»±ng tá»« báº£ng mĂ£ 6 giĂ¡ trá»‹ cá»§a nguá»“n
                //   (`SENT`/`PEND`/`CONF`/`ACCE`/`REJ`/`REVERT`, **khĂ´ng cĂ³ ELSE**) â€” cĂ¹ng báº£ng Ä‘Ă£ dĂ¹ng á»Ÿ #460/#466.
                //   Ná»£ nĂ y trĂ´i lĂ¢u chá»‰ vĂ¬ ghi chĂº cÅ© gá»™p **hai** cá»™t vĂ o má»™t cá»; tĂ¡ch ra thĂ¬ má»™t ná»­a **tráº£ Ä‘Æ°á»£c ngay**.
                //   đŸ“Œ Lá»‡: cá» ná»£ nĂªn Ä‘áº·t **cho tá»«ng cá»™t**, Ä‘á»«ng gá»™p â€” gá»™p thĂ¬ pháº§n tráº£ Ä‘Æ°á»£c cÅ©ng bá»‹ chĂ´n theo.
                // đŸ”´ `HTCROWNo` **VáºªN Ná»¢**: nguá»“n láº¥y tá»« hĂ m vĂ´ hÆ°á»›ng SQL `dbo.ROWarrantyGetHTCWRID(ROWID)`;
                //   chÆ°a Ä‘á»c Ä‘Æ°á»£c thĂ¢n hĂ m Ä‘Ă³ nĂªn **khĂ´ng bá»‹a** cĂ¡ch sinh mĂ£.
                columnsNotModelled = new[] { "HTCROWNo" },
                warrantyStatusTextPaid = true,
                droppedByCommentNote = "BulletinNoHMC cĂ³ trĂªn lÆ°á»›i nhÆ°ng dĂ²ng SetOrdinal cá»§a nĂ³ Ä‘Ă£ bá»‹ COMMENT "
                    + "trong nguá»“n â‡’ KHĂ”NG ra file (port dĂ²ng active, luáº­t B).",
                allDealerNote = "NĂºt káº¿t xuáº¥t gá»i SerWarrantyAcceptRptAllDealer = CĂ™NG WS vá»›i nĂºt xem bĂ¡o cĂ¡o, "
                    + "chá»‰ bá» trá»‘ng Ä‘iá»u kiá»‡n Ä‘áº¡i lĂ½ vĂ  VAT.",
                rows,
            });
        }).RequireAuthorization();


        // #303 DĂ²ng CĂ”NG cá»§a má»™t Ä‘á» nghá»‹ báº£o hĂ nh.
        // ===== đŸ”´ #308 Láº¦N Sá»¬A Gáº¦N NHáº¤T TRÆ¯á»C ÄĂ“ cá»§a CĂ™NG XE + CĂ™NG PHá»¤ TĂ™NG (báº£o hĂ nh Láº¶P) =====
        // Nguá»“n: `Ser_ROWarrantyReportHTC_Get_OnlyOneROWID` (`WarrantyReport.cs:17800`), khá»‘i
        //   `select top 1 â€¦ into #tblSer_ROActualDeliveryDate`. Xuáº¥t hiá»‡n **6 chá»—** trong hai file
        //   (`WarrantyReport.cs` Ă—4 Â· `WH.cs` Ă—2) â€” cĂ¹ng má»™t luáº­t, dĂ¹ng á»Ÿ nhiá»u mĂ n báº£o hĂ nh.
        //
        // đŸ†• TĂ¬m ra nhá» **sweep `top 1` lá»‡ch trá»¥c** (`_audit/sweep_top1_orderby_mismatch.js`, sinh tá»« bĂ i há»c
        //   `C0-quingentesimustricesimusseptimus` á»Ÿ #307). á» ÄĂ‚Y lá»‡ch trá»¥c lĂ  **CHá»¦ ÄĂCH**, khĂ´ng pháº£i lá»—i:
        //   `select sr.ROID â€¦ order by sr.ActualDeliveryDate desc` = "láº¥y Lá»†NH cá»§a láº§n GIAO XE gáº§n nháº¥t".
        //   (KhĂ¡c háº³n `StockInDateLastest` cá»§a #307 â€” chá»— Ä‘Ă³ order/select tháº­t sá»± lá»‡ch Ă½ nghÄ©a.)
        //
        // đŸ”´ Bá»N Ä‘iá»u kiá»‡n, bá» cĂ¡i nĂ o cÅ©ng sai:
        //   1. `t.ROID > sr.ROID` â€” chĂº thĂ­ch nguá»“n: *"Chá»‰ láº¥y nhá»¯ng bĂ¡o giĂ¡ trÆ°á»›c Ä‘Ă³"*.
        //      â ï¸ Nguá»“n dĂ¹ng **thá»© tá»± KHOĂ TÄ‚NG Dáº¦N thay cho thá»© tá»± thá»i gian** (ROID nhá» hÆ¡n = cÅ© hÆ¡n),
        //        KHĂ”NG so ngĂ y. Port báº±ng `Id` Ä‘á»ƒ giá»¯ Ä‘Ăºng ngá»¯ nghÄ©a Ä‘Ă³.
        //   2. `inner join Ser_ROPartItems on sr.ROID = srpart.ROID AND t.PartID = srpart.PartID`
        //      â‡’ chá»‰ tĂ­nh láº§n sá»­a **cĂ³ dĂ¹ng ÄĂNG phá»¥ tĂ¹ng Ä‘ang xĂ©t** â€” Ä‘Ă¢y lĂ  cá»‘t lĂµi cá»§a "báº£o hĂ nh láº·p".
        //   3. `sr.ActualDeliveryDate is not null` â€” pháº£i **Ä‘Ă£ giao xe** má»›i tĂ­nh lĂ  má»™t láº§n sá»­a hoĂ n táº¥t.
        //   4. `sr.Status not in ('REJ')` â€” **BLACKLIST Ä‘Ăºng Má»˜T mĂ£** (lá»‡nh huá»·), khĂ´ng pháº£i whitelist
        //      danh sĂ¡ch tráº¡ng thĂ¡i há»£p lá»‡. MĂ£ láº¡/NULL **váº«n Ä‘Æ°á»£c tĂ­nh**.
        //
        // â ï¸ GhĂ©p xe theo **FrameNo** (sá»‘ khung) rá»“i má»›i sang `CarID` â€” khĂ´ng ghĂ©p tháº³ng `CarID`.
        // â ï¸ `ActualDeliveryDate` nguá»“n `convert(varchar, â€¦, 23)` â‡’ tráº£ **CHUá»–I `yyyy-MM-dd`**.
        // â ï¸ Tráº£ kĂ¨m `Km` â€” cĂ¹ng vá»›i ngĂ y giao, Ä‘Ă¢y lĂ  hai sá»‘ Ä‘á»ƒ tĂ­nh "láº·p sau bao lĂ¢u / bao nhiĂªu km".
        // ===== đŸ”´ #378 Äá»I CHIáº¾U Báº¢N `_WH` cá»§a guard 'láº§n sá»­a trÆ°á»›c Ä‘Ă³' â€” Lá»†CH NGHIá»†P Vá»¤, KHĂ”NG PHáº¢I Äá»”I CSDL =====
        // Nguá»“n cĂ³ bá»‘n hĂ m cĂ¹ng há»: `Ser_ROWarrantyReportHTC_Get_OnlyOneROWID(_New20230417)` (`WarrantyReport.cs`)
        // vĂ  `â€¦_WH(_New20230417)` (`WH.cs:33266/33646`). Diff bá» khoáº£ng tráº¯ng giá»¯a hai báº£n **LIVE**:
        //
        // đŸ”´ **ÄIá»€U KIá»†N CHá»ŒN Láº¦N Sá»¬A KHĂC Háº²N NHAU**:
        //     báº£n Main: `and t.ROID > sr.ROID`  `-- Chá»‰ láº¥y nhá»¯ng bĂ¡o giĂ¡ trÆ°á»›c Ä‘Ă³`
        //     báº£n `_WH` : `and t.ROID <> sr.ROID`   (**khĂ´ng** cĂ³ chĂº thĂ­ch)
        //   â‡’ Báº£n Main chá»‰ xĂ©t cĂ¡c lá»‡nh **TRÆ¯á»C ÄĂ“**; báº£n `_WH` xĂ©t **Má»ŒI lá»‡nh khĂ¡c, ká»ƒ cáº£ lá»‡nh SAU**.
        //     VĂ¬ sau Ä‘Ă³ cĂ²n `order by ActualDeliveryDate desc` nĂªn báº£n `_WH` cĂ³ thá»ƒ tráº£ vá» má»™t láº§n sá»­a
        //     **Xáº¢Y RA SAU** Ä‘á» nghá»‹ báº£o hĂ nh vĂ  gá»i Ä‘Ă³ lĂ  'láº§n thay gáº§n nháº¥t trÆ°á»›c Ä‘Ă³' â€” sai nghiá»‡p vá»¥,
        //     vĂ  lĂ m hai mĂ n (HTC vs kho) cho ra **káº¿t quáº£ khĂ¡c nhau trĂªn cĂ¹ng má»™t há»“ sÆ¡**.
        // â ï¸ Danh má»¥c loáº¡i BCBH: báº£n Main join qua `[@strDBName_CommonCenter]`, báº£n `_WH` join báº£ng cá»¥c bá»™;
        //   má»™t chá»— trong báº£n `_WH` cĂ²n Ä‘á»•i `--//[mylock]` thĂ nh `with(nolock)` â‡’ **gá»£i Ă½ khoĂ¡ khĂ¡c nhau**.
        //   (CĂ¹ng lá»‡ #376: háº­u tá»‘ `_WH` khĂ´ng chá»‰ lĂ  Ä‘á»•i CSDL.)
        // đŸ“Œ MiniHTC má»™t CSDL: `scope` tĂ¡i hiá»‡n **khĂ¡c biá»‡t Ä‘iá»u kiá»‡n**, máº·c Ä‘á»‹nh `main` (báº£n Ä‘Ăºng nghiá»‡p vá»¥).
        app.MapGet("/api/warrantyclaims/{id:long}/previous-repair", async (long id, AppDbContext db, ITenantContext t, string? scope) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { claimId = id });

            // Lá»‡nh sá»­a chá»¯a cá»§a chĂ­nh Ä‘á» nghá»‹ nĂ y (má»‘c Ä‘á»ƒ so "trÆ°á»›c Ä‘Ă³").
            var curRo = c.ROID is not null
                ? await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id.ToString() == c.ROID)
                : null;
            curRo ??= c.RONo is not null
                ? await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo == c.RONo)
                : null;
            if (curRo is null) return Results.Ok(new { claimId = id, found = false, reason = "ChÆ°a xĂ¡c Ä‘á»‹nh Ä‘Æ°á»£c lá»‡nh sá»­a chá»¯a cá»§a Ä‘á» nghá»‹." });

            var vin = curRo.Vin ?? c.Vin;
            if (string.IsNullOrWhiteSpace(vin))
                return Results.Ok(new { claimId = id, found = false, reason = "Äá» nghá»‹/lá»‡nh khĂ´ng cĂ³ sá»‘ khung." });

            // Phá»¥ tĂ¹ng cá»§a Ä‘á» nghá»‹ â€” chá»‰ xĂ©t láº§n sá»­a nĂ o cĂ³ dĂ¹ng ÄĂNG má»™t trong cĂ¡c mĂ£ nĂ y.
            var partCodes = await db.WarrantyClaimPartItems
                .Where(p => p.OrgId == t.OrgId && p.ClaimId == c.Id)
                .Select(p => p.PartCode).Distinct().ToListAsync();
            if (partCodes.Count == 0)
                return Results.Ok(new { claimId = id, found = false, reason = "Äá» nghá»‹ chÆ°a cĂ³ dĂ²ng phá»¥ tĂ¹ng." });

            // CĂ¡c lá»‡nh TRÆ¯á»C ÄĂ“ cá»§a cĂ¹ng xe: theo THá»¨ Tá»° KHOĂ (Id < Id hiá»‡n táº¡i), Ä‘Ăºng nhÆ° nguá»“n.
            // #378: báº£n _WH dĂ¹ng `<>` thay vĂ¬ `>` â‡’ nháº­n Cáº¢ lá»‡nh sau. Máº·c Ä‘á»‹nh giá»¯ báº£n Main.
            var whScope = (scope ?? "main").Trim().ToLowerInvariant() == "wh";
            var priorRoIds = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId && r.Vin == vin
                            && (whScope ? r.Id != curRo.Id : r.Id < curRo.Id)
                            && r.ActualDeliveryDate != null
                            && r.Status != "Rejected")            // blacklist Ä‘Ăºng Má»˜T mĂ£, Ä‘Ăºng nguá»“n
                .Select(r => r.Id).ToListAsync();
            if (priorRoIds.Count == 0)
                return Results.Ok(new { claimId = id, found = false, reason = "Xe chÆ°a cĂ³ láº§n sá»­a nĂ o trÆ°á»›c Ä‘Ă³ Ä‘Ă£ giao." });

            // Lá»c tiáº¿p: lá»‡nh Ä‘Ă³ pháº£i cĂ³ dĂ¹ng Ä‘Ăºng phá»¥ tĂ¹ng Ä‘ang xĂ©t.
            var matchedRoIds = await db.RoPartItems
                .Where(pi => pi.OrgId == t.OrgId && priorRoIds.Contains(pi.RoId) && partCodes.Contains(pi.PartCode))
                .Select(pi => pi.RoId).Distinct().ToListAsync();
            if (matchedRoIds.Count == 0)
                return Results.Ok(new { claimId = id, found = false, reason = "ChÆ°a tá»«ng thay Ä‘Ăºng phá»¥ tĂ¹ng nĂ y á»Ÿ láº§n sá»­a trÆ°á»›c." });

            // top 1 theo NGĂ€Y GIAO XE giáº£m dáº§n (lá»‡ch trá»¥c cĂ³ chá»§ Ä‘Ă­ch â€” xem chĂº thĂ­ch Ä‘áº§u khá»‘i).
            var prev = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId && matchedRoIds.Contains(r.Id))
                .OrderByDescending(r => r.ActualDeliveryDate)
                .FirstOrDefaultAsync();
            if (prev is null) return Results.Ok(new { claimId = id, found = false });

            return Results.Ok(new
            {
                claimId = id, found = true,
                // #378: báº£n _WH cá»§a nguá»“n dĂ¹ng `<>` nĂªn cĂ³ thá»ƒ tráº£ vá» má»™t láº§n sá»­a Xáº¢Y RA SAU.
                scope = whScope ? "wh" : "main",
                scopeNote = whScope
                    ? "Báº£n _WH dĂ¹ng `t.ROID <> sr.ROID` â‡’ nháº­n Cáº¢ lá»‡nh SAU Ä‘á» nghá»‹; káº¿t quáº£ cĂ³ thá»ƒ KHĂ”NG pháº£i láº§n sá»­a trÆ°á»›c Ä‘Ă³."
                    : "Báº£n Main dĂ¹ng `t.ROID > sr.ROID` â€” chá»‰ xĂ©t lá»‡nh TRÆ¯á»C ÄĂ“ (Ä‘Ăºng nghiá»‡p vá»¥).",
                laterRepairReturned = whScope && prev.Id > curRo.Id,
                roId = prev.Id, prev.RONo, prev.Km,
                actualDeliveryDate = prev.ActualDeliveryDate?.ToString("yyyy-MM-dd"),   // convert(varchar,â€¦,23)
                daysSincePrevious = prev.ActualDeliveryDate.HasValue
                    ? (int?)(DateTime.Now.Date - prev.ActualDeliveryDate.Value.Date).TotalDays : null,
                partCodes,
                note = "Láº§n sá»­a TRÆ¯á»C ÄĂ“ (theo thá»© tá»± khoĂ¡, Ä‘Ăºng nguá»“n) cá»§a cĂ¹ng xe vĂ  cĂ³ dĂ¹ng Ä‘Ăºng phá»¥ tĂ¹ng Ä‘ang xĂ©t; "
                     + "Ä‘Ă£ giao xe vĂ  khĂ´ng pháº£i lá»‡nh huá»·. DĂ¹ng Ä‘á»ƒ xĂ©t báº£o hĂ nh Láº¶P.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/warrantyclaims/{id:long}/serviceitems", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var items = await db.WarrantyClaimServiceItems.Where(i => i.OrgId == t.OrgId && i.ClaimId == id)
                .OrderBy(i => i.Id).AsNoTracking().ToListAsync();
            return Results.Ok(new { claimId = id, count = items.Count, items = items.Select(i => new
            {
                itemId = i.Id, i.SerID, i.SerCode, i.SerName, i.ROWSerType, i.Factor, i.Price, i.VAT,
                i.StdManHour, i.WarrantyStatus, i.Note, i.BulletinID, i.CreatedDate, i.CreatedBy,
                i.ApprovedDate, i.ApprovedBy, i.LogLUDateTime, i.LogLUBy,   // #1236 Â§12
                // #1484 Â§12: bon cot nguon `Ser_ROWarrantyReportServiceItems` ma entity Mini thieu.
                i.TypeID, i.ActManHour, i.ExpenseType, i.InsurancePrice,
                servicePrice = i.Factor * i.Price + i.Factor * i.Price * i.VAT * 0.01m,
            }) });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyclaims/{id:long}/serviceitems", async (long id, WarrantyClaimServiceItemDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { claimId = id });
            var type = string.IsNullOrWhiteSpace(dto.ROWSerType) ? null : dto.ROWSerType!.Trim().ToUpperInvariant();
            if (type is not null && type != "CVC" && type != "CVPSN")
                return Results.BadRequest(new { error = "Loáº¡i cĂ´ng viá»‡c khĂ´ng há»£p lá»‡ (chá»‰ CVC hoáº·c CVPSN)." });
            // Nguá»“n: má»—i Ä‘á» nghá»‹ chá»‰ ÄĂNG Má»˜T dĂ²ng cĂ´ng chĂ­nh â€” cĂ¹ng luáº­t vá»›i phá»¥ tĂ¹ng chĂ­nh "PTC".
            if (type == "CVC" && await db.WarrantyClaimServiceItems.AnyAsync(i => i.OrgId == t.OrgId && i.ClaimId == id && i.ROWSerType == "CVC"))
                return Results.BadRequest(new { error = "BĂ¡o cĂ¡o báº£o hĂ nh chá»‰ cĂ³ 1 cĂ´ng viá»‡c chĂ­nh!" });

            var r = new WarrantyClaimServiceItem
            {
                OrgId = t.OrgId, ClaimId = id,
                SerID = dto.SerID, SerCode = dto.SerCode, SerName = dto.SerName, ROWSerType = type,
                Factor = dto.Factor, Price = dto.Price, VAT = dto.VAT, StdManHour = dto.StdManHour,
                WarrantyStatus = dto.WarrantyStatus, Note = dto.Note,
                // â ï¸ Nguá»“n coi chuá»—i "0" nhÆ° Rá»–NG cho BulletinID (WarrantyReport.cs:246) â€” bá» qua, khĂ´ng ghi.
                BulletinID = long.TryParse(dto.BulletinID?.ToString(), out var bid45) && bid45 > 0 ? bid45 : null,
                // #1484 Â§12: bon cot nguon `Ser_ROWarrantyReportServiceItems` ma entity Mini thieu.
                TypeID = dto.TypeID, ActManHour = dto.ActManHour, ExpenseType = dto.ExpenseType,
                InsurancePrice = dto.InsurancePrice,
                // #1116 Sá»¬A BUG THáº¬T: nguá»“n ProcessSaveROWarrantyReportItems (WarrantyReport.cs:169) ghi Ä‘á»§ 4 cá»™t
                // nháº­t kĂ½ = strPartnerUserCode (actor server) â€” port cÅ© nháº­n dto.CreatedBy tá»« client cho cáº£ 2 cá»™t.
                CreatedDate = DateTime.Now, CreatedBy = (partnerUserCode ?? "system").Trim(),
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.WarrantyClaimServiceItems.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { itemId = r.Id, claimId = id, r.ROWSerType,
                servicePrice = r.Factor * r.Price + r.Factor * r.Price * r.VAT * 0.01m });
        }).RequireAuthorization();


        // BĂ¡o cĂ¡o NHáº¬P KHO CHI TIáº¾T â€” port 1:1 khá»‘i SQL bĂ¡o cĂ¡o nháº­p cá»§a BizCarSv.Inventory.Report.
        // Nguá»“n tráº£ RIĂNG hai cá»™t tiá»n: Total (trÆ°á»›c thuáº¿) vĂ  VATAmount (pháº§n thuáº¿), kĂ¨m vá»‹ trĂ­ THá»°C nháº­p.
        app.MapGet("/api/report/stockin-detail", async (
            AppDbContext db, ITenantContext t, DateTime? from, DateTime? to, string? dealer, string? supplier) =>
        {
            // Nguá»“n lá»c: sti.status = 3 (Ä‘Ă£ duyá»‡t) + khoáº£ng StockInDate + DealerCode + SupplierID.
            var headers = db.PartStockIns.Where(o => o.OrgId == t.OrgId && o.Status == "3");
            if (from.HasValue) headers = headers.Where(o => o.StockInDate >= from);
            if (to.HasValue) headers = headers.Where(o => o.StockInDate <= to);
            if (!string.IsNullOrWhiteSpace(dealer)) headers = headers.Where(o => o.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(supplier)) headers = headers.Where(o => o.SupplierID == supplier);   // #378 báº£n chuáº©n: SupplierID

            var rows = await (from line in db.PartStockInLines.Where(l => l.OrgId == t.OrgId)
                              join header in headers on line.StockInId equals header.Id
                              orderby header.StockInDate, header.StockInNo
                              select new
                              {
                                  line.PartCode, line.PartName,
                                  date = header.StockInDate, header.StockInNo,
                                  SupplierCode = header.SupplierID, header.DealerCode,
                                  line.Quantity, line.Price,
                                  total = line.BeforeTax,
                                  Vat = line.VAT, vatAmount = line.AfterTax - line.BeforeTax,   // #378 báº£n chuáº©n: BeforeTax/AfterTax
                                  location = line.Location
                              }).Take(2000).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                count = rows.Count,
                totalBeforeVat = rows.Sum(r => r.total),
                totalVat = rows.Sum(r => r.vatAmount),
                grandTotal = rows.Sum(r => r.total + r.vatAmount),
                rows
            });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o nháº­p-xuáº¥t-tá»“n + tháº» kho (report tĂ¡i-dĂ¹ng ServiceStockIn/Out â€” port 1:1 FrmReportInOutStock + FrmReportCardStock, TCMotor) =====
        // Nháº­p-xuáº¥t-tá»“n theo mĂ£ PT: tá»•ng nháº­p (phiáº¿u Confirmed), tá»•ng xuáº¥t (phiáº¿u Confirmed), tá»“n hiá»‡n táº¡i (ServicePart.Quantity).
        app.MapGet("/api/report/stock-inout", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate) =>
        {
            var ins = db.PartStockIns.Where(o => o.OrgId == t.OrgId && o.Status == "3");
            var outs = db.PartStockOuts.Where(o => o.OrgId == t.OrgId && o.Status == "3");
            if (fromDate.HasValue) { ins = ins.Where(o => o.StockInDate.Date >= fromDate.Value.Date); outs = outs.Where(o => o.StockOutDate.Date >= fromDate.Value.Date); }
            if (toDate.HasValue) { ins = ins.Where(o => o.StockInDate.Date <= toDate.Value.Date); outs = outs.Where(o => o.StockOutDate.Date <= toDate.Value.Date); }
            var inIds = ins.Select(o => o.Id); var outIds = outs.Select(o => o.Id);
            var inByPart = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId && inIds.Contains(l.StockInId))
                .GroupBy(l => l.PartCode).Select(g => new { partCode = g.Key, qty = g.Sum(x => x.Quantity) }).ToListAsync();
            var outByPart = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && outIds.Contains(l.StockOutId))
                .GroupBy(l => l.PartCode).Select(g => new { partCode = g.Key, qty = g.Sum(x => x.Quantity) }).ToListAsync();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).Select(p => new { p.PartCode, p.PartName, p.Unit, p.Quantity }).ToListAsync();
            var inMap = inByPart.ToDictionary(x => x.partCode, x => x.qty);
            var outMap = outByPart.ToDictionary(x => x.partCode, x => x.qty);
            var codes = parts.Select(p => p.PartCode).Union(inMap.Keys).Union(outMap.Keys).Distinct();
            var pMap = parts.ToDictionary(p => p.PartCode, p => p);
            var rows = codes.Select(c => {
                pMap.TryGetValue(c, out var p);
                var tin = inMap.TryGetValue(c, out var vi) ? vi : 0m;
                var tout = outMap.TryGetValue(c, out var vo) ? vo : 0m;
                return new { partCode = c, partName = p?.PartName, unit = p?.Unit, totalIn = tin, totalOut = tout, current = p?.Quantity ?? 0m };
            }).Where(r => r.totalIn != 0 || r.totalOut != 0).OrderBy(r => r.partCode).ToList();
            return Results.Ok(new { count = rows.Count, sumIn = rows.Sum(r => r.totalIn), sumOut = rows.Sum(r => r.totalOut), rows });
        }).RequireAuthorization();


        // Tháº» kho 1 mĂ£ PT: sá»• nháº­p/xuáº¥t theo thá»i gian + tá»“n lÅ©y káº¿ (chá»‰ phiáº¿u Confirmed).
        app.MapGet("/api/report/stock-card", async (AppDbContext db, ITenantContext t, string partCode) =>
        {
            var code = (partCode ?? "").Trim();
            if (code == "") return Results.BadRequest(new { error = "Cáº§n mĂ£ phá»¥ tĂ¹ng." });
            var inMoves = await (from l in db.PartStockInLines.Where(x => x.OrgId == t.OrgId && x.PartCode == code)
                                 join h in db.PartStockIns.Where(x => x.OrgId == t.OrgId && x.Status == "3") on l.StockInId equals h.Id
                                 select new { docNo = h.StockInNo, date = (DateTime?)h.StockInDate, inQty = l.Quantity, outQty = 0m }).ToListAsync();
            var outMoves = await (from l in db.PartStockOutLines.Where(x => x.OrgId == t.OrgId && x.PartCode == code)
                                  join h in db.PartStockOuts.Where(x => x.OrgId == t.OrgId && x.Status == "3") on l.StockOutId equals h.Id
                                  select new { docNo = h.StockOutNo, date = (DateTime?)h.StockOutDate, inQty = 0m, outQty = l.Quantity }).ToListAsync();
            var moves = inMoves.Concat(outMoves).OrderBy(m => m.date ?? DateTime.MaxValue).ThenBy(m => m.docNo).ToList();
            decimal bal = 0; var ledger = moves.Select(m => { bal += m.inQty - m.outQty; return new { m.docNo, date = m.date.HasValue ? m.date.Value.ToString("yyyy-MM-dd") : "", m.inQty, m.outQty, balance = bal }; }).ToList();
            return Results.Ok(new { partCode = code, totalIn = moves.Sum(m => m.inQty), totalOut = moves.Sum(m => m.outQty), closing = bal, ledger });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o phá»¥ tĂ¹ng (report tĂ¡i-dĂ¹ng ServicePart + ServiceStockOut â€” port 1:1 FrmReportPartMinQuantity/TopProfit/TopRotate, TCMotor) =====
        // Phá»¥ tĂ¹ng dÆ°á»›i Ä‘á»‹nh má»©c tá»“n (Quantity < MinQuantity) â€” cáº§n Ä‘áº·t hĂ ng bá»• sung.
        app.MapGet("/api/report/part-minquantity", async (AppDbContext db, ITenantContext t) =>
        {
            var rows = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1" && x.Quantity < x.MinQuantity)
                .OrderBy(x => x.Quantity - x.MinQuantity)
                .Select(x => new { x.PartCode, x.PartName, x.Unit, x.Quantity, x.MinQuantity, shortage = x.MinQuantity - x.Quantity, x.Location, x.PartGroupCode }).ToListAsync();
            return Results.Ok(new { count = rows.Count, totalShortage = rows.Sum(r => r.shortage), rows });
        }).RequireAuthorization();


        // Top phá»¥ tĂ¹ng lĂ£i cao: lá»£i nhuáº­n Ä‘Æ¡n vá»‹ = giĂ¡ bĂ¡n - giĂ¡ vá»‘n, vĂ  % lĂ£i trĂªn giĂ¡ vá»‘n.
        app.MapGet("/api/report/part-topprofit", async (AppDbContext db, ITenantContext t, int? top) =>
        {
            var n = top is > 0 and <= 200 ? top.Value : 20;
            var rows = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1" && x.Price > 0)
                .Select(x => new { x.PartCode, x.PartName, x.Price, x.Cost, unitProfit = x.Price - x.Cost,
                    marginPct = x.Cost > 0 ? Math.Round((x.Price - x.Cost) / x.Cost * 100, 1) : (decimal?)null })
                .OrderByDescending(x => x.unitProfit).Take(n).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        // ===== đŸ”´ #5880 `FrmReportPartTopProfit` â€” KHĂC Háº²N `/api/report/part-topprofit` ngay trĂªn =====
        // TRACE: `DoSearch()` gá»i `InventoryReportService.Ser_InvReportPartTopProfit(fromDate,toDate,top)` â†’ WS
        // `Ser_InvReportPartTopProfit` (`WSCarSv.asmx.cs:25003`, khĂ´ng `_Newâ€¦`) â†’ biz LIVE
        // `BizCarSv.Inventory.Report.cs:6729`. Route trĂªn tĂ­nh lĂ£i TÄ¨NH (Price-Cost trĂªn báº£ng master), cĂ²n hĂ m
        // NĂ€Y tĂ­nh lá»£i nhuáº­n THá»°C HIá»†N THEO Ká»²: chá»‰ tĂ­nh lĂ´ hĂ ng Ä‘Ă£ NHáº¬P (StockIn Status='3') VĂ€ ÄĂƒ XUáº¤T trong
        // [FromDate,ToDate] (DateOut trong ká»³, DateIn <= ToDate), giĂ¡ vá»‘n Æ°u tiĂªn dĂ²ng phiáº¿u nháº­p/giĂ¡ xuáº¥t Æ°u
        // tiĂªn dĂ²ng phiáº¿u xuáº¥t (fallback SIPrice/SOPrice cá»§a lĂ´), giĂ¡ vá»‘n CHá»ˆ tĂ­nh khi `Mst_Param(MCC,MCC)=FIFO`
        // (ngÆ°á»£c láº¡i = 0, giá»¯ nguyĂªn nhĂ¡nh Else '0' cá»§a nguá»“n â€” khĂ´ng suy Ä‘oĂ¡n GetAverageCost Ä‘Ă£ bá»‹ comment).
        // `Top` rá»—ng = KHĂ”NG giá»›i háº¡n (khĂ¡c route trĂªn máº·c Ä‘á»‹nh 20) â€” Ä‘Ăºng nguá»“n khĂ´ng gáº¯n TOP khi tham sá»‘ rá»—ng.
        // đŸ”´ #5880b: nguá»“n nháº­n `strDealerCode` (1 Ä‘áº¡i lĂ½, KHĂ”NG pháº£i list) vĂ  lá»c THEO Äáº I LĂ á»Ÿ Cáº¢ 4 Báº¢NG
        // (ser_inv_partInstance dealercode=@; Ser_Inv_StockIn dealercode=@+Status=3; mst_param dealercode=@;
        // ser_mst_part p.Dealercode=@ â€” BizCarSv.Inventory.Report.cs:6784/6786/6800/6822) â€” báº£n vĂ¡ Ä‘áº§u thiáº¿u háº³n
        // tham sá»‘ nĂ y (lá»c suĂ´ng theo OrgId), giá»‘ng Ä‘Ăºng pattern sibling `/api/reports/inventory-balance`.
        app.MapGet("/api/report/part-topprofit-byperiod", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, int? top) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Can dealerCode (nguon loc theo dai ly)." });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Can fromDate va toDate." });
            var dealer = dealerCode!.Trim();
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date;

            var mcc = await db.MstParams.Where(p => p.OrgId == t.OrgId && p.DealerCode == dealer
                    && p.ParamCode == "MCC" && p.ParamType == "MCC")
                .Select(p => p.ParamValue).FirstOrDefaultAsync();
            var isFifo = string.Equals(mcc, "FIFO", StringComparison.OrdinalIgnoreCase);

            var confirmedStockInNos = db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.DealerCode == dealer && s.Status == "3").Select(s => s.StockInNo);
            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.Status != "4" && x.Status != "5"
                    && x.StockInNo != null && confirmedStockInNos.Contains(x.StockInNo)
                    && x.StockOutNo != null
                    && x.DateOut != null && x.DateOut >= from && x.DateOut <= to
                    && x.DateIn != null && x.DateIn <= to)
                .AsNoTracking().ToListAsync();

            var stockInIds = inst.Where(x => x.StockInId != null).Select(x => x.StockInId!.Value).ToHashSet();
            var stockOutIds = inst.Where(x => x.StockOutId != null).Select(x => x.StockOutId!.Value).ToHashSet();
            var inLines = stockInIds.Count == 0 ? new List<PartStockInLine>()
                : await db.PartStockInLines.Where(l => l.OrgId == t.OrgId && stockInIds.Contains(l.StockInId)).AsNoTracking().ToListAsync();
            var outLines = stockOutIds.Count == 0 ? new List<PartStockOutLine>()
                : await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && stockOutIds.Contains(l.StockOutId)).AsNoTracking().ToListAsync();
            var inByKey = inLines.GroupBy(l => l.StockInId + "|" + l.PartCode).ToDictionary(g => g.Key, g => g.First());
            var outByKey = outLines.GroupBy(l => l.StockOutId + "|" + l.PartCode).ToDictionary(g => g.Key, g => g.First());
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.DealerCode == dealer).ToDictionaryAsync(p => p.PartCode);

            var rows = inst.GroupBy(x => x.PartCode).Select(g =>
            {
                parts.TryGetValue(g.Key, out var part);
                decimal tongGiaNhap = 0m, tongGiaBan = 0m;
                foreach (var x in g)
                {
                    var siLine = x.StockInId != null && inByKey.TryGetValue(x.StockInId + "|" + x.PartCode, out var li) ? li : null;
                    var soLine = x.StockOutId != null && outByKey.TryGetValue(x.StockOutId + "|" + x.PartCode, out var lo) ? lo : null;
                    if (isFifo)
                    {
                        var siPrice = siLine?.Price ?? x.SIPrice ?? 0m;
                        var siVat = siLine?.VAT ?? 0m;
                        tongGiaNhap += siPrice * x.Quantity + siVat * 0.01m * siPrice * x.Quantity;
                    }
                    var soPrice = soLine?.Price ?? x.SOPrice ?? 0m;
                    var soVat = soLine?.VAT ?? 0m;
                    tongGiaBan += soPrice * x.Quantity + soVat * 0.01m * soPrice * x.Quantity;
                }
                return new { partCode = g.Key, partName = part?.PartName, unit = part?.Unit,
                    tongGiaNhap, tongGiaBan, profit = tongGiaBan - tongGiaNhap };
            }).OrderByDescending(x => x.profit).ThenBy(x => x.partCode).ToList();

            var limited = top is > 0 ? rows.Take(top.Value).ToList() : rows;
            return Results.Ok(new { dealerCode = dealer, count = limited.Count, isFifo, rows = limited });
        }).RequireAuthorization();


        // ===== đŸ”´ #5884 Sá»¬A Láº I THEO ÄĂNG #417 (`FrmReportPartTopRotate`) â€” báº£n cÅ© SAI Háº²N Káº¾T Cáº¤U =====
        // Báº£n trÆ°á»›c chá»‰ tĂ­nh tá»•ng SL xuáº¥t (sum PartStockOutLines) â€” KHĂ”NG Ä‘Ăºng nguá»“n tháº­t (`DoSearch()` gá»i
        // `InventoryReportService.Ser_InvReportPartTopRotate(fromDate,toDate,top)` â†’ WS â†’ biz LIVE
        // `BizCarSv.Inventory.Report.cs:6902`), vá»‘n tĂ­nh Cáº¢ 2 CHIá»€U (nháº­p láº«n xuáº¥t) tá»« `Ser_Inv_PartInstance`
        // (= `PartInstance` Mini) rá»“i **INNER JOIN #IN vá»›i #OUT theo partid** â€” nghÄ©a lĂ  CHá»ˆ phá»¥ tĂ¹ng CĂ“ Cáº¢
        // nháº­p LáºªN xuáº¥t trong ká»³ má»›i xuáº¥t hiá»‡n; phá»¥ tĂ¹ng chá»‰-nháº­p hoáº·c chá»‰-xuáº¥t (nhĂ³m á»© Ä‘á»ng/bĂ¡n-tá»«-tá»“n-cÅ©)
        // Bá» LOáº I khá»i bĂ¡o cĂ¡o â€” giá»¯ Ä‘Ăºng hĂ nh vi nĂ y (khĂ´ng "sá»­a cho há»£p lĂ½"), tráº£ Ä‘áº¿m `inOnlyExcluded`/
        // `outOnlyExcluded` Ä‘á»ƒ biáº¿t cĂ³ bao nhiĂªu phá»¥ tĂ¹ng bá»‹ áº©n.
        // đŸ”´ Nguá»“n `select distinct` trĂªn TOĂ€N Bá»˜ cá»™t (gá»“m cáº£ Quantity) trÆ°á»›c khi gá»™p â€” hai dĂ²ng chi tiáº¿t
        // CĂ™NG phiáº¿u, CĂ™NG phá»¥ tĂ¹ng, CĂ™NG sá»‘ lÆ°á»£ng bá»‹ coi lĂ  1 dĂ²ng â‡’ Ä‘áº¿m thiáº¿u. Giá»¯ nguyĂªn `.Distinct()`.
        // đŸ”´ Thá»© tá»± sáº¯p xáº¿p THáº¬T (`OutQuantity desc, InQuantity asc, SoLanXuat asc, SoLanNhap desc`) MĂ‚U THUáºªN
        // vá»›i chĂº thĂ­ch Ä‘áº§u hĂ m nguá»“n ("1:SL xuáº¥t 2:SL nháº­p 3:Sá»‘ láº§n xuáº¥t 4:Sá»‘ láº§n nháº­p" â€” ngá»¥ Ă½ cĂ¹ng chiá»u Æ°u
        // tiĂªn) â€” giá»¯ Y Há»†T chiá»u nguá»“n (khĂ´ng tá»± Ä‘á»•i theo chĂº thĂ­ch), tráº£ cá» `sortDirectionSuspect=true`.
        app.MapGet("/api/report/part-toprotate", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, int? top) =>
        {
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Can fromDate va toDate." });
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date;

            var confirmedInIds = db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3").Select(s => s.Id);
            var confirmedOutIds = db.PartStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3").Select(s => s.Id);

            var inRows = await db.PartInstances.Where(x => x.OrgId == t.OrgId
                    && x.StockInId != null && confirmedInIds.Contains(x.StockInId.Value)
                    && x.DateIn != null && x.DateIn >= from && x.DateIn <= to)
                .Select(x => new { x.PartCode, x.StockInId, x.StockInNo, x.Quantity, x.DateIn })
                .Distinct().ToListAsync();                 // #417: DISTINCT nguyen ban - co the gop nham lo trung so lieu
            var outRows = await db.PartInstances.Where(x => x.OrgId == t.OrgId
                    && x.StockOutId != null && confirmedOutIds.Contains(x.StockOutId.Value)
                    && x.DateOut != null && x.DateOut >= from && x.DateOut <= to)
                .Select(x => new { x.PartCode, x.StockOutId, x.StockOutNo, x.Quantity, x.DateOut })
                .Distinct().ToListAsync();

            var inAgg = inRows.GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => (InQuantity: g.Sum(x => x.Quantity), SoLanNhap: g.Count()));
            var outAgg = outRows.GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => (OutQuantity: g.Sum(x => x.Quantity), SoLanXuat: g.Count()));
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).ToDictionaryAsync(p => p.PartCode);

            var commonCodes = inAgg.Keys.Intersect(outAgg.Keys).Where(parts.ContainsKey).ToList();
            var rows = commonCodes.Select(code =>
            {
                var (inQ, soLanNhap) = inAgg[code]; var (outQ, soLanXuat) = outAgg[code]; var p = parts[code];
                return new { partCode = code, partName = p.PartName, unit = p.Unit,
                    inQuantity = inQ, outQuantity = outQ, soLanNhap, soLanXuat };
            })
            .OrderByDescending(x => x.outQuantity).ThenBy(x => x.inQuantity).ThenBy(x => x.soLanXuat).ThenByDescending(x => x.soLanNhap)
            .ToList();

            var limited = top is > 0 ? rows.Take(top.Value).ToList() : rows;
            var inOnlyExcluded = inAgg.Keys.Except(outAgg.Keys).Count();
            var outOnlyExcluded = outAgg.Keys.Except(inAgg.Keys).Count();
            return Results.Ok(new { count = limited.Count, rows = limited,
                sortDirectionSuspect = true, inOnlyExcluded, outOnlyExcluded });
        }).RequireAuthorization();


        // ===== đŸ”´ #5878 BĂO CĂO Cáº¦N Äáº¶T HĂ€NG (`FrmReportInvPartOrder`) â€” KHĂC SIBLING `part-minquantity` =====
        // TRACE: `DoSearch()` gá»i `InventoryReportService.Ser_InventoryPartOrderNeed()` (khĂ´ng tham sá»‘) â†’ WS
        // `SerInventoryPartOrderNeed` (`WSCarSv.asmx.cs:17300`, khĂ´ng cĂ³ overload `_Newâ€¦`) â†’ biz LIVE
        // `BizCarSv.Inventory.Report.cs:5880` â€” SQL: `(InstockQuantity - MinQuantity) <= 0` (BAO Gá»’M dáº¥u Báº°NG),
        // KHĂ”NG lá»c `FlagActive`, `order by partcode`.
        // đŸ”´ MĂ n nĂ y KHĂC `FrmReportPartMinQuantity` Ä‘Ă£ port á»Ÿ `/api/report/part-minquantity` (ngay trĂªn) á»Ÿ
        // HAI Ä‘iá»ƒm: (1) biĂªn `<=0` (Báº°NG cÅ©ng tĂ­nh) thay vĂ¬ `<` NGHIĂM NGáº¶T cá»§a route kia; (2) nguá»“n KHĂ”NG cĂ³
        // Ä‘iá»u kiá»‡n `FlagActive` nĂ o. Hai route cĂ¹ng concept "cáº§n Ä‘áº·t hĂ ng" nhÆ°ng khĂ¡c biĂªn + khĂ¡c tĂªn hĂ m nguá»“n
        // â†’ khĂ´ng gá»™p, giá»¯ route riĂªng Ä‘á»ƒ Ä‘Ăºng 1:1 tá»«ng mĂ n.
        app.MapGet("/api/report/part-order-need", async (AppDbContext db, ITenantContext t) =>
        {
            var rows = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.Quantity - x.MinQuantity <= 0)
                .OrderBy(x => x.PartCode)
                .Select(x => new { x.PartCode, x.PartName, x.Unit, x.MinQuantity, instockQuantity = x.Quantity,
                    minQty = x.Quantity - x.MinQuantity }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows,
                boundaryNote = "#5878: nguon <=0 (BANG cung tinh la can dat hang), khac nghiem ngat '<' cua /api/report/part-minquantity; nguon khong loc FlagActive." });
        }).RequireAuthorization();


        // ===== đŸ”´ #1507 BĂO CĂO NHáº¬P KHO PHá»¤ TĂ™NG â€” `Ser_InventoryReport_In` (LIVE, `BizCarSv.Inventory.Report.cs:1026`) =====
        // Nguá»“n: `ser_mst_part p` JOIN (subquery `si`) ON `p.PartID = si.PartID`; subquery = `ser_inv_stockindetail stid`
        //   INNER JOIN (`ser_inv_stockin sti` WHERE `status = 3` AND `StockInDate` trong [FromDate, ToDate] AND lá»c
        //   DealerCode/SupplierCode) ON `stid.StockInID = sti.StockInID`
        //   INNER JOIN `ser_mst_location l` ON `stid.ActualLocationID = l.LocationID`.
        // Cá»™t: `PartCode`, `Date` (StockInDate), `StockInNo`, `PartID`, `VieName`, `Unit`, `Quantity`, `Price`, `Total`,
        //   `VAT`, `VATAmount`, `Location` (LocationCode).
        // â ï¸ Nguá»“n lá»c `status = 3` (háº±ng sá»‘ tráº¡ng thĂ¡i phiáº¿u nháº­p Ä‘Ă£ duyá»‡t); Mini dĂ¹ng `Status == "Confirmed"` (cĂ¹ng nghÄ©a).
        // â ï¸ Nguá»“n KHĂ”NG `ORDER BY`; Mini sáº¯p theo `StockInDate` rá»“i `StockInNo` cho á»•n Ä‘á»‹nh.
        app.MapGet("/api/report/inventory-in", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, string? dealer, string? supplier) =>
        {
            var ins = db.ServiceStockIns.Where(o => o.OrgId == t.OrgId && o.Status == "Confirmed");
            if (fromDate.HasValue) ins = ins.Where(o => o.StockInDate.HasValue && o.StockInDate.Value.Date >= fromDate.Value.Date);
            if (toDate.HasValue) ins = ins.Where(o => o.StockInDate.HasValue && o.StockInDate.Value.Date <= toDate.Value.Date);
            if (!string.IsNullOrWhiteSpace(dealer)) ins = ins.Where(o => o.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(supplier)) ins = ins.Where(o => o.SupplierCode == supplier);
            var rows = await (from l in db.ServiceStockInLines.Where(x => x.OrgId == t.OrgId)
                              join h in ins on l.ServiceStockInId equals h.Id
                              join p in db.ServiceParts.Where(x => x.OrgId == t.OrgId) on l.PartCode equals p.PartCode
                              join loc in db.SerMstLocations.Where(x => x.OrgId == t.OrgId) on l.ActualLocationCode equals loc.LocationCode into lg
                              from loc in lg.DefaultIfEmpty()
                              select new
                              {
                                  p.PartCode, date = h.StockInDate, h.StockInNo, p.PartID, vieName = p.PartName, p.Unit,
                                  l.Quantity, l.Price, total = l.TotalBeforeVat, l.Vat, l.VatAmount,
                                  location = loc != null ? loc.LocationCode : l.ActualLocationCode
                              }).ToListAsync();
            var ordered = rows.OrderBy(r => r.date ?? DateTime.MaxValue).ThenBy(r => r.StockInNo).ToList();
            return Results.Ok(new { count = ordered.Count, totalAmount = ordered.Sum(r => r.total), rows = ordered });
        }).RequireAuthorization();


        // ===== đŸ”´ #5882 Sá»¬A Láº I THEO ÄĂNG #415 (`FrmReportPartTopRevenue`) â€” báº£n cÅ© SAI CĂ”NG THá»¨C =====
        // Báº£n trÆ°á»›c tĂ­nh `revenue = qtyOut * GIĂ HIá»†N Táº I cá»§a ServicePart.Price` â€” SAI, vĂ¬ nguá»“n tháº­t
        // (`BizCarSv.Inventory.Report.cs:6571`, Ä‘Ă£ trace á»Ÿ #415 phĂ­a dÆ°á»›i) tĂ­nh doanh thu tá»« GIĂ + VAT
        // Lá»CH Sá»¬ ghi trĂªn Tá»ªNG DĂ’NG phiáº¿u xuáº¥t táº¡i thá»i Ä‘iá»ƒm bĂ¡n (`Price*Qty + Price*Qty*VAT/100`), khĂ´ng
        // pháº£i giĂ¡ catalog hiá»‡n táº¡i â€” hai con sá»‘ lá»‡ch háº³n khi giĂ¡ phá»¥ tĂ¹ng tá»«ng Ä‘á»•i. VĂ¡ theo Ä‘Ăºng SQL nguá»“n:
        // `sto.Status=3` (Káº¿t thĂºc) + `StockOutTime` trong [FromDate,ToDate] + `AmountFinal>0` + KHĂ”NG inner-join
        // ServiceParts (nguá»“n left-join, phá»¥ tĂ¹ng máº¥t khá»i danh má»¥c váº«n Ä‘Æ°á»£c TĂNH, chá»‰ máº¥t tĂªn/Ä‘Æ¡n vá»‹).
        // đŸ”´ Nguá»“n cĂ¢u cuá»‘i `select @Top * from #tbl_Revenue` KHĂ”NG cĂ³ order by tháº­t (hai order-by trÆ°á»›c Ä‘Ă³ náº±m
        // trĂªn SELECT INTO, khĂ´ng giá»¯ thá»© tá»±) â‡’ TOP N cá»§a nguá»“n lĂ  N dĂ²ng Báº¤T Ká»² â€” MiniHTC Cá» Ă lá»‡ch nguá»“n:
        // sáº¯p giáº£m dáº§n theo doanh thu rá»“i má»›i cáº¯t N (tĂ¡i hiá»‡n "báº¥t ká»³" lĂ  vĂ´ nghÄ©a, khĂ´ng thá»ƒ kiá»ƒm chá»©ng).
        // Tráº£ cá» `sourceHasNoOrderBy=true` Ä‘á»ƒ biáº¿t sá»‘ cá»§a WinForm gá»‘c cĂ³ thá»ƒ khĂ¡c thá»© tá»±.
        // â ï¸ Nguá»“n so `StockOutTime <= '@ToDate'` (chuá»—i ngĂ y, ngáº§m 00:00:00) trĂªn cá»™t datetime â‡’ phiáº¿u xuáº¥t
        // SAU 0h ngĂ y cuá»‘i bá»‹ loáº¡i â€” lá»—i lá»‡ch-má»™t-ngĂ y kinh Ä‘iá»ƒn, giá»¯ nguyĂªn hĂ nh vi, tráº£ cá» `endDateExclusive=true`.
        app.MapGet("/api/report/part-toprevenue", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, int? top) =>
        {
            var outs = db.PartStockOuts.Where(o => o.OrgId == t.OrgId && o.Status == "3");
            if (fromDate.HasValue) outs = outs.Where(o => o.StockOutDate >= fromDate.Value.Date);
            if (toDate.HasValue) outs = outs.Where(o => o.StockOutDate <= toDate.Value.Date);   // #5882: endDateExclusive, dung nguyen loi nguon
            var outIds = outs.Select(o => o.Id);
            var lines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && outIds.Contains(l.StockOutId)).AsNoTracking().ToListAsync();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).ToDictionaryAsync(p => p.PartCode);
            var rows = lines.GroupBy(l => l.PartCode).Select(g => {
                parts.TryGetValue(g.Key, out var p);
                var amount = g.Sum(l => (l.Price ?? 0m) * l.Quantity + (l.Price ?? 0m) * l.Quantity * l.VAT / 100m);
                return new { partCode = g.Key, partName = p?.PartName, unit = p?.Unit, amountFinal = amount };
            }).Where(x => x.amountFinal > 0).OrderByDescending(x => x.amountFinal).ToList();
            var limited = top is > 0 ? rows.Take(top.Value).ToList() : rows;
            return Results.Ok(new { count = limited.Count, totalRevenue = limited.Sum(r => r.amountFinal), rows = limited,
                sourceHasNoOrderBy = true, endDateExclusive = true });
        }).RequireAuthorization();


        // ===== đŸ”´ #5888 Sá»¬A Láº I THEO ÄĂNG #419 (`FrmReportPartVariationPrice`) â€” báº£n cÅ© THIáº¾U Lá»ŒC Ká»² + Lá»ŒC THá»ªA =====
        // Nguá»“n tháº­t (`DoSearch()` â†’ `Ser_InvReportPartTopVariationPrice(fromDate,toDate,top)` â†’ biz LIVE
        // `BizCarSv.Inventory.Report.cs:7125`): lá»c `Ser_Inv_StockIn.Status='3'` (Ä‘Ă£ xĂ¡c nháº­n) + `StockinDate`
        // trong [FromDate,ToDate] (má»‘c HEADER phiáº¿u nháº­p, khĂ´ng pháº£i dĂ²ng chi tiáº¿t), INNER JOIN `ser_mst_part`
        // (phá»¥ tĂ¹ng máº¥t khá»i danh má»¥c biáº¿n máº¥t â€” nháº¥t quĂ¡n cá»¥m #416/#417/#419). Báº£n cÅ© KHĂ”NG lá»c ká»³ (dĂ¹ng TOĂ€N
        // Bá»˜ lá»‹ch sá»­ nháº­p), KHĂ”NG giá»›i háº¡n Top, vĂ  tá»± Ă½ thĂªm `Where(countPrice>1)` â€” nguá»“n KHĂ”NG cĂ³ Ä‘iá»u kiá»‡n
        // nĂ y, má»i phá»¥ tĂ¹ng (ká»ƒ cáº£ chá»‰ 1 má»©c giĂ¡) Ä‘á»u xuáº¥t hiá»‡n. ÄĂ£ bá» lá»c thá»«a, thĂªm lá»c ká»³ + Top.
        // đŸ“Œ #419: `CountPrice` Ä‘áº¿m Sá» Má»¨C GIĂ KHĂC NHAU (DISTINCT), KHĂ”NG PHáº¢I sá»‘ láº§n nháº­p â€” Ä‘áº·t tĂªn rĂµ
        // `distinctPriceCount`, tráº£ thĂªm `stockInLineCount` (sá»‘ dĂ²ng nháº­p tháº­t) Ä‘á»ƒ khĂ´ng ai hiá»ƒu nháº§m.
        app.MapGet("/api/report/part-variationprice", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? top) =>
        {
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Can fromDate va toDate." });
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date;   // #5888: so <= toDate nhu nguon, endDateExclusive

            var inIds = db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3"
                    && s.StockInDate >= from && s.StockInDate <= to)
                .Select(s => s.Id);
            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId && inIds.Contains(l.StockInId)).AsNoTracking().ToListAsync();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).ToDictionaryAsync(p => p.PartCode);

            var rows = lines.Where(l => parts.ContainsKey(l.PartCode))
                .GroupBy(l => l.PartCode).Select(g =>
                {
                    var p = parts[g.Key];
                    var distinctPrices = g.Select(x => x.Price).Distinct().ToList();
                    return new
                    {
                        partCode = g.Key, partName = p.PartName, unit = p.Unit,
                        minPrice = distinctPrices.Count > 0 ? distinctPrices.Min() : (decimal?)null,
                        maxPrice = distinctPrices.Count > 0 ? distinctPrices.Max() : (decimal?)null,
                        distinctPriceCount = distinctPrices.Count, stockInLineCount = g.Count()
                    };
                }).OrderByDescending(x => x.distinctPriceCount).ToList();
            var limited = top is > 0 ? rows.Take(top.Value).ToList() : rows;
            return Results.Ok(new { count = limited.Count, rows = limited, endDateExclusive = true });
        }).RequireAuthorization();


        // ===== Lá»‹ch háº¹n dá»‹ch vá»¥ + báº£ng khoang/bay (ServiceAppointment â€” port 1:1 FrmAppList + FrmShowCavityStatus, TCMotor) =====
        // ===== đŸ”´đŸ”´ #621 PARITY DANH SĂCH Lá»CH Háº¸N â€” **Báº¢N KHO ÄĂNG, Báº¢N Äáº I LĂ ÄĂƒ Bá» "Tá»I Æ¯U" LĂ€M Há»NG** =====
        // DIFF hai báº£n LIVE cáº¡nh nhau trong cĂ¹ng file (`BizCarSv.ZTemp.cs`): `Ser_App_GetStatusList01_New20201230`
        //   (Ä‘áº¡i lĂ½, `_dbDealer`) vs `Ser_App_GetStatusList01_WH_New20201230` (kho, `_dbWH`).
        // 3B: laptop `:26252`/`:26679` md5 `8d3e14c4`/`781a052e` **KHá»P** mĂ¡y 150 `:26271`/`:26698` (lá»‡ch **+19**
        //   dĂ²ng, cÄƒn theo TĂN chá»© khĂ´ng theo sá»‘ dĂ²ng).
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢N Äáº I LĂ: `ORDER BY` Äáº¶T TRĂN `SELECT â€¦ INTO` â‡’ VĂ” NGHÄ¨A, Rá»’I `TOP 500` Máº¤T Sáº®P Xáº¾P** (#415):
        //   Báº£n Ä‘áº¡i lĂ½ **tĂ¡ch Ä‘Ă´i** cĂ¢u truy váº¥n vĂ  tá»± ghi chĂº lĂ½ do:
        //     `select tpro.* **into #tmpro1** from #tmpro where (1=1) **order by tpro.AppDateTime asc**;`
        //     `--ToanNH nĂ¢ng cáº¥p tĂ¡ch riĂªng order by tpro.AppDateTime asc`
        //     `--Do lá»‡nh order by Ä‘á»ƒ trong hĂ m join cĂ³ dá»¯ liá»‡u lá»›n gĂ¢y cháº­m`
        //     `select **top 500** tpro.*, â€¦ from #tmpro1 tpro left join â€¦ where (1=1) **--order by tpro.AppDateTime asc**;`
        //   â‡’ `ORDER BY` trĂªn má»™t `SELECT â€¦ INTO` **khĂ´ng báº£o toĂ n thá»© tá»±** cá»§a báº£ng táº¡m, vĂ  cĂ¢u láº¥y `TOP 500` thĂ¬
        //     `order by` Ä‘Ă£ **bá»‹ comment**. â‡’ MĂ n lá»‹ch háº¹n cá»§a **cá»•ng Ä‘áº¡i lĂ½** tráº£ **500 dĂ²ng Báº¤T Ká»²**, khĂ´ng pháº£i
        //     500 lá»‹ch háº¹n sá»›m nháº¥t. ÄĂºng báº«y #415 â€” vĂ  á»Ÿ Ä‘Ă¢y nĂ³ do **má»™t láº§n tá»‘i Æ°u hiá»‡u nÄƒng** gĂ¢y ra.
        //   âª **Báº¢N KHO THĂŒ ÄĂNG**: khĂ´ng tĂ¡ch báº£ng táº¡m, `order by tpro.AppDateTime asc` náº±m **trong chĂ­nh cĂ¢u**
        //     `top 500` â‡’ cáº¯t Ä‘Ăºng 500 lá»‹ch háº¹n sá»›m nháº¥t. â‡’ **Báº£n "cÅ© hÆ¡n vá» hĂ¬nh thá»©c" láº¡i lĂ  báº£n Ä‘Ăºng**; ná»‘i tiáº¿p
        //     #616 vĂ  #618 â€” **khĂ´ng suy Ä‘Æ°á»£c** "báº£n má»›i/báº£n nĂ¢ng cáº¥p thĂ¬ Ä‘Ăºng hÆ¡n".
        //   đŸ“Œ Port sáº¯p tÆ°á»ng minh **trÆ°á»›c khi** cáº¯t, vĂ  nĂªu cá» Ä‘á»ƒ giáº£i thĂ­ch vĂ¬ sao sá»‘ liá»‡u hai cá»•ng lá»‡ch nhau.
        // đŸ”´ **Cá»˜T GHĂ‰P CHUá»–I CHáº¾T VĂŒ Má»˜T Váº¾ Äáº¾N Tá»ª `left join`**:
        //     `(tm.TradeMarkName + ' - ' + **mdl.ModelName**) as TradeMarkNameModel` â€” `mdl` lĂ  `left join` â‡’ xe
        //   thiáº¿u mĂ£ model thĂ¬ **cáº£ cá»™t ghĂ©p lĂ  NULL** (khĂ´ng pháº£i `"HĂ£ng - "`), trong khi cá»™t `TradeMarkName` Ä‘á»©ng
        //   riĂªng váº«n cĂ³ giĂ¡ trá»‹ â‡’ trĂªn lÆ°á»›i hiá»‡n **Ă´ trá»‘ng khĂ³ hiá»ƒu**. Cáº§n `isnull(mdl.ModelName, '')`.
        // đŸ”´ **HAI Báº¢N Äá»ŒC DANH Má»¤C á» HAI DB** (báº±ng chá»©ng thá»© hai sau #619, cá»§ng cá»‘ pháº§n RĂT Láº I):
        //     Ä‘áº¡i lĂ½: `left join [@strDBName_CommonCenter].[dbo].ser_mst_Model` Â· `â€¦ .sys_user u`
        //     kho   : `left join **ser_mst_Model**`                              Â· `left join **sys_user** u`
        //   â‡’ KhĂ´ng pháº£i "Ä‘á»£t di trĂº" theo thá»i gian mĂ  lĂ  **phĂ¢n ká»³ theo Cá»”NG**: má»—i cá»•ng Ä‘á»c danh má»¥c á»Ÿ DB cá»§a nĂ³.
        // âª Ă‚m tĂ­nh (Ä‘Ă£ ghi á»Ÿ #474, khĂ´ng soi láº¡i): thiáº¿u `strDateTimeline` á»Ÿ báº£n kho Â· ba bá»™ dá»±ng má»‡nh Ä‘á» khĂ¡c quy
        //   Æ°á»›c Â· ba `inner join` lĂ m rÆ¡i lá»‹ch háº¹n thiáº¿u khĂ¡ch/xe/hĂ£ng Â· `join` â‰¡ `inner join`.
        // â ï¸ KhĂ¡c biá»‡t nhá»: báº£n kho `drop table #tmpro;` **Ä‘ang cháº¡y**, báº£n Ä‘áº¡i lĂ½ Ä‘á»ƒ **comment** cáº£ hai lá»‡nh drop.
        // đŸ“Œ LÆ°á»£t PARITY â€” bá»• sung cá» cho `/api/appointments` Ä‘Ă£ cĂ³, **khĂ´ng** tÄƒng bá»™ Ä‘áº¿m mĂ n.

        // ===== đŸ”´ #474 Bá»˜ Lá»ŒC THáº¬T Cá»¦A MĂ€N DANH SĂCH Lá»CH Háº¸N â€” `Ser_App_GetStatusList01_New20201230` =====
        // #285 má»›i port **báº£ng nhĂ£n tráº¡ng thĂ¡i**; báº£n thĂ¢n **bá»™ lá»c** thĂ¬ endpoint nĂ y cĂ²n thiáº¿u 4/6.
        // Nguá»“n (`ZTemp.cs:26252`) dĂ¹ng **BA bá»™ dá»±ng má»‡nh Ä‘á» khĂ¡c quy Æ°á»›c nhau trong CĂ™NG má»™t truy váº¥n**:
        //   Â· `BuildClauseConditionSingle("and","car.PlateNo","like","@strPlateNoParttern",â€¦)` â€” **tá»± cáº¥p toĂ¡n tá»­**,
        //     giĂ¡ trá»‹ bind NGUYĂN VÄ‚N â‡’ ngÆ°á»i gá»i pháº£i tá»± thĂªm `%`.
        //   Â· `BuildClause("and","cus.CusName", â€¦)` Â· `"ro.AppDateTimeFrom"` Â· `"ro.Creator"` â€” **ÄĂ’I toĂ¡n tá»­ á»Ÿ Ä‘áº§u
        //     chuá»—i**; thiáº¿u toĂ¡n tá»­ lĂ  **bá» im láº·ng** (luáº­t #410).
        //   Â· `BuildClauseConditionList("and","ro.AppTypeCode", strAppTypeCodeList, "|")` â€” **KHĂ”NG Ä‘á»c toĂ¡n tá»­**,
        //     má»i token thĂ nh giĂ¡ trá»‹ IN. Truyá»n `"= TYPE1"` vĂ o Ä‘Ă¢y thĂ¬ `"="` bá»‹ coi lĂ  **má»™t mĂ£ loáº¡i**.
        //   â‡’ CĂ¹ng má»™t mĂ n, ba tham sá»‘ ba luáº­t. Port mĂ´ hĂ¬nh hoĂ¡ theo NGHÄ¨A (contains / equals / IN) vĂ  ghi rĂµ.
        //
        // đŸ”´ **Bá»˜ Lá»ŒC "LĂT Cáº®T THá»œI ÄIá»‚M" `strDateTimeline`** â€” chá»‰ báº£n Main cĂ³:
        //     `and (ro.AppDateTimeFrom <= X and ro.AppDateTime >= X)`
        //   tá»©c "lá»‹ch háº¹n **Ä‘ang má»Ÿ táº¡i thá»i Ä‘iá»ƒm X**" (X náº±m trong khoáº£ng tá»«â€“Ä‘áº¿n), KHĂ”NG pháº£i "háº¹n trong ngĂ y X".
        //   Báº£n `_WH_New20201230` **khĂ´ng cĂ³** má»‡nh Ä‘á» nĂ y (46 â†’ 37 dĂ²ng SQL) â‡’ mĂ n kho **khĂ´ng lá»c Ä‘Æ°á»£c theo lĂ¡t
        //   cáº¯t thá»i Ä‘iá»ƒm**, tráº£ nhiá»u dĂ²ng hÆ¡n. Cá» `timelineFilterMissingInWhBranch`.
        // â ï¸ **BAKE-PARAM MIX**: riĂªng má»‡nh Ä‘á» nĂ y ná»‘i chuá»—i cĂ³ nhĂ¡y (`"â€¦ <= '" + strDateTimeline + "'"`) trong khi
        //   cĂ¡c má»‡nh Ä‘á» anh em Ä‘á»u dĂ¹ng tham sá»‘ â‡’ trá»™n hai lá»‘i trong má»™t cĂ¢u (lá»‡ Ä‘Ă£ ghi á»Ÿ sá»•). Port dĂ¹ng tham sá»‘ tháº­t.
        // âª KIá»‚M TRA Ă‚M TĂNH (#403): má»‡nh Ä‘á» nĂ y **CĂ“** guard `if (!StringUtils.IsEmpty(strDateTimeline))` â‡’
        //   bá» trá»‘ng thĂ¬ **khĂ´ng lá»c**, KHĂ”NG rÆ¡i vĂ o báº«y `<= ''` tráº£ 0 dĂ²ng. Ghi láº¡i Ä‘á»ƒ lÆ°á»£t sau khá»i soi láº¡i.
        // âª `inner join` (Main) vs `join` (WH) sang `Ser_Customer`/`Ser_Car`/`Ser_MST_TradeMark` â€” **cĂ¹ng nghÄ©a**,
        //   khĂ´ng pháº£i khĂ¡c biá»‡t. (NhÆ°ng váº«n lĂ  3 INNER â‡’ thiáº¿u khĂ¡ch/xe/hĂ£ng lĂ  **máº¥t dĂ²ng lĂºc Äá»ŒC**.)
        // ===== đŸ”´ #542 VĂ TRA Cá»¨U Lá»CH Háº¸N THEO Báº¢N MĂY TĂNH Báº¢NG `Ser_App_GetX_New20220926` =====
        // Nguá»“n: `BizCarSv.Tab.cs:2329 Ser_App_GetForTab_New20210108` â€” **vá» bá»c**, thĂ¢n tháº­t lĂ 
        //   `Ser_App_GetX_New20220926` (`:4114`). Báº£n port cÅ© (#474) má»›i phá»§ 4 bá»™ lá»c, cĂ²n thiáº¿u **ba** thá»©:
        //
        // đŸ”´ **1) KHOáº¢NG THá»œI GIAN GIAO NHAU â€” Bá»N Váº¾ `OR`, khĂ´ng pháº£i má»™t má»‘c**:
        //   Nguá»“n dá»±ng khi cĂ³ **cáº£** `DateTimelineFrom` láº«n `DateTimelineTo`:
        //     `and (( AppDateTime BETWEEN tá»«..Ä‘áº¿n )`
        //     ` or ( AppDateTimeFrom BETWEEN tá»«..Ä‘áº¿n )`
        //     ` or ( AppDateTimeFrom >= tá»« and AppDateTime <= Ä‘áº¿n )`
        //     ` or ( AppDateTimeFrom <= tá»« and AppDateTime >= Ä‘áº¿n ))`
        //   â‡’ Bá»‘n kiá»ƒu **chá»“ng láº¥n** giá»¯a lá»‹ch háº¹n vĂ  khoáº£ng há»i (báº¯t Ä‘áº§u trong, káº¿t thĂºc trong, náº±m trong,
        //     bao trĂ¹m). Báº£n port cÅ© chá»‰ cĂ³ `timeline` **má»™t má»‘c** â‡’ **bá» sĂ³t** lá»‹ch háº¹n bao trĂ¹m/giao má»™t pháº§n.
        // đŸ”´ **2) Ná»I CHUá»–I THáº²NG GIĂ TRá» CLIENT**: bá»‘n váº¿ trĂªn ghĂ©p báº±ng `"... >= '" + strDateTimelineFrom + "'"`
        //   â€” **khĂ´ng tham sá»‘ hoĂ¡** â‡’ bá» máº·t **tiĂªm SQL á»Ÿ bá»™ lá»c Äá»ŒC** (há» #536/#538 vá»‘n á»Ÿ cĂ¢u XOĂ).
        // đŸ”´ **3) PHĂ‚N TRANG + Tá»”NG Sá»**: nguá»“n cĂ³ `#tbl_Ser_App_Filter_Draft` vá»›i `identity()` rá»“i lá»c
        //   `MyIdxSeq` theo `@nFilterRecordStart/@nFilterRecordEnd`, vĂ  tráº£ riĂªng `select Count(0) MyCount`.
        //   Báº£n port cÅ© cáº¯t cá»©ng `Take(500)`, **khĂ´ng** tráº£ tá»•ng â‡’ client khĂ´ng biáº¿t cĂ²n bao nhiĂªu.
        //   â ï¸ NhÆ°ng `identity()` láº¡i gĂ¡n trĂªn `select distinct â€¦ **khĂ´ng cĂ³ `order by`**` (y há»‡t #533)
        //     â‡’ **trang khĂ´ng á»•n Ä‘á»‹nh**. Port sáº¯p tÆ°á»ng minh trÆ°á»›c khi cáº¯t + cá» `sourceHasNoOrderBy`.
        // đŸ”´ **4) HAI `inner join` LĂ€M RÆ I DĂ’NG**: `inner join ser_Customer on sera.CusID = cus.CusID` vĂ 
        //   `inner join ser_car on sera.carid = car.carid and sera.cusid = car.cusid` â‡’ lá»‹ch háº¹n **chÆ°a gáº¯n
        //   khĂ¡ch/xe** (khĂ¡ch vĂ£ng lai Ä‘áº·t háº¹n) **biáº¿n máº¥t khá»i danh sĂ¡ch** â€” luáº­t #410. MiniHTC lÆ°u lá»‹ch háº¹n
        //   pháº³ng nĂªn **khĂ´ng** rÆ¡i; nĂªu cá» `sourceInnerJoinsDropUnlinkedAppointments` Ä‘á»ƒ biáº¿t vĂ¬ sao sá»‘ lá»‡ch.
        // âª `left join sys_user su on Creator = UserCode and DealerCode = DealerCode` â€” **khĂ´ng cá»™t nĂ o cá»§a `su`**
        //   Ä‘Æ°á»£c select, **khĂ´ng** Ä‘iá»u kiá»‡n WHERE nĂ o trĂªn `su` â‡’ LEFT **cĂ²n sá»‘ng nhÆ°ng THá»ªA** (há» #414
        //   "khai bĂ¡o rá»“i khĂ´ng dĂ¹ng"): chá»‰ tá»‘n má»™t phĂ©p ná»‘i cross-DB má»—i láº§n tra.
        // ===== đŸ”´đŸ”´đŸ”´ #769 `idocNet_Support_Ser_App_Get` / `_GetWH` â€” HĂ€M Äá»ŒC Lá»CH Háº¸N **THá»¨ BA** =====
        // `BizCarSv.ZTemp.cs:33051-33203` md5 `49cf7f3a` vĂ  `:33204-33356` md5 `f4a9e61e` â€” hai vá» bá»c gá»i **CĂ™NG Má»˜T**
        // thĂ¢n `idocNet_Support_Ser_App_GetX` (`:33357-33671`), chá»‰ khĂ¡c handle truyá»n vĂ o (`_dbMain` vs `_dbWH`).
        // đŸ”´ BÆ¯á»C 3B (báº¯t buá»™c ká»¹ vĂ¬ `ZTemp.cs` **khĂ¡c nhau giá»¯a hai mĂ¡y**, +19 dĂ²ng á»Ÿ 150): hĂ m X á»Ÿ laptop `:33357-33671`,
        //   á»Ÿ mĂ¡y 150 `:33376-33690` â€” **lá»‡ch Ä‘Ăºng 19 dĂ²ng**, nhÆ°ng md5 **chuáº©n hoĂ¡** cá»§a cáº£ hai Ä‘á»u lĂ  `cefec818â€¦`
        //   â‡’ **ná»™i dung giá»‘ng há»‡t**. ÄĂ¢y lĂ  lĂ½ do pháº£i so md5 cá»§a **vĂ¹ng Ä‘Ă£ chuáº©n hoĂ¡**, khĂ´ng so sá»‘ dĂ²ng.
        //
        // âªâªâª **PHáº¢N VĂ Dá»¤ ÄĂ“NG Láº I Má»˜T PHĂT HIá»†N CÅ¨ (#542): `left join sys_user` KHĂ”NG pháº£i join cháº¿t cá»‘ há»¯u**
        //   #542 ghi cho `Ser_App_Getâ€¦`: *"`left join sys_user su` â€” khĂ´ng select cá»™t nĂ o, khĂ´ng Ä‘iá»u kiá»‡n nĂ o"* (join cháº¿t).
        //   HĂ m thá»© ba nĂ y join **y há»‡t** nhÆ°ng **cĂ³ dĂ¹ng**:
        //     `left join sys_user u on ro.creator = u.Usercode **and** ro.dealercode = u.dealercode` â€¦ vĂ  `select â€¦ **u.UserName**`
        //   â‡’ CĂ¹ng má»™t báº£ng, cĂ¹ng má»™t khoĂ¡, má»™t hĂ m láº¥y tĂªn ngÆ°á»i táº¡o, má»™t hĂ m bá» khĂ´ng â‡’ join cháº¿t á»Ÿ #542 lĂ  **Lá»–I**
        //     (bá» sĂ³t cá»™t khi chĂ©p), **khĂ´ng pháº£i** quy Æ°á»›c "join thá»«a cho vui". Ba hĂ m Ä‘á»c cĂ¹ng nghiá»‡p vá»¥ má»›i Ä‘á»§ Ä‘á»ƒ chá»‘t.
        //
        // đŸ”´đŸ”´đŸ”´ **PHĂ‚N TRANG: `identity(bigint,0,1)` MĂ€ KHĂ”NG CĂ“ Cáº¢ `ORDER BY` VĂ” NGHÄ¨A**
        //   `select identity(bigint, 0, 1) MyIdxSeq, ro.*, â€¦ into #tmpro from Ser_App ro â€¦ where (1=1) <9 má»‡nh Ä‘á»>;`
        //   â€” **khĂ´ng má»™t `order by` nĂ o**, rá»“i cáº¯t trang `where (t.MyIdxSeq >= @nFilterRecordStart) and (â€¦ <= @nFilterRecordEnd)`.
        //   â‡’ Náº·ng hÆ¡n #766 (á»Ÿ Ä‘Ă³ Ă­t nháº¥t cĂ³ `order by` dĂ¹ vĂ´ nghÄ©a) vĂ  ngang #767: **Ä‘Ă¡nh sá»‘ hoĂ n toĂ n tuá»³ Ă½**.
        // đŸ”´đŸ”´ **HAI Táº¦NG GIá»I Háº N CHá»’NG NHAU, THEO HAI THá»¨ Tá»° KHĂC NHAU**
        //   Sau khi Ä‘Ă£ cáº¯t `[RecordStart..RecordEnd]` báº±ng `MyIdxSeq`, cĂ¢u tráº£ vá» cĂ²n:
        //     `select **top 500** tpro.*, â€¦ from #tbl_Ser_App_Filter tpro â€¦ **order by tpro.AppDateTime asc**;`
        //   â‡’ (a) xin trang > 500 dĂ²ng thĂ¬ **500 dĂ²ng cuá»‘i biáº¿n máº¥t im láº·ng**; (b) trang Ä‘Æ°á»£c **cáº¯t** theo `MyIdxSeq`
        //     nhÆ°ng **hiá»ƒn thá»‹** theo `AppDateTime` â‡’ ná»™i dung cĂ¡c trang **khĂ´ng liĂªn tá»¥c theo thá»i gian**: cĂ¹ng má»™t
        //     ngĂ y cĂ³ thá»ƒ náº±m ráº£i á»Ÿ nhiá»u trang, vĂ  khĂ´ng trang nĂ o cho biáº¿t Ä‘iá»u Ä‘Ă³.
        //   âª RiĂªng cáº·p `top 500` + `order by` nĂ y thĂ¬ **Ä‘Ăºng luáº­t #415** (TOP cĂ³ ORDER BY trong chĂ­nh cĂ¢u) â€” cĂ¡i sai
        //     náº±m á»Ÿ chá»— **thá»© tá»± cáº¯t â‰  thá»© tá»± hiá»‡n**, khĂ´ng pháº£i á»Ÿ báº£n thĂ¢n `top`.
        //
        // đŸ”´đŸ”´ **BA `inner join` â€” Máº¤T THÆ¯Æ NG HIá»†U LĂ€ Máº¤T Lá»CH Háº¸N**: `ser_Customer`, `ser_car`, vĂ 
        //     `inner join ser_mst_TradeMark tm on car.TradeMarkCode = tm.TradeMarkCode **and ro.DealerCode = tm.DealerCode**`
        //   â‡’ danh má»¥c thÆ°Æ¡ng hiá»‡u **theo tá»«ng Ä‘áº¡i lĂ½** (Ä‘Ăºng khuĂ´n `Sys_Object` á»Ÿ #761) â‡’ Ä‘áº¡i lĂ½ **chÆ°a khai** thÆ°Æ¡ng hiá»‡u
        //     nĂ o thĂ¬ **toĂ n bá»™ lá»‹ch háº¹n cá»§a xe hiá»‡u Ä‘Ă³ biáº¿n máº¥t** khá»i mĂ n â€” khĂ´ng thĂ´ng bĂ¡o.
        // đŸ”´ `(tm.TradeMarkName + ' - ' + mdl.ModelName) as TradeMarkNameModel` â€” `mdl` lĂ  **left join** â‡’ xe chÆ°a gáº¯n model
        //   â‡’ **cáº£ chuá»—i NULL** (khĂ´ng pháº£i chá»‰ thiáº¿u váº¿ sau). CĂ¹ng bá»‡nh ná»‘i chuá»—i SQL Ä‘Ă£ ghi á»Ÿ #750.
        // đŸ”´ **Báº£ng mĂ£ `AppStatus` viáº¿t HAI láº§n trong cĂ¹ng má»™t hĂ m** (má»™t á»Ÿ `#tmpro` â†’ `StatusName`, má»™t á»Ÿ cĂ¢u tráº£ vá»
        //   â†’ `NewAppStatus`), **cáº£ hai Ä‘á»u khĂ´ng cĂ³ `else`** â‡’ mĂ£ láº¡ cho ra NULL, vĂ  sá»­a má»™t chá»— thĂ¬ quĂªn chá»— kia.
        // âª `isnull(cus.Tel, isnull(cus.mobile, cus.contTel)) as CusTel` â€” dá»± phĂ²ng ba cáº¥p, viáº¿t Ä‘Ăºng.
        app.MapGet("/api/appointments", async (AppDbContext db, ITenantContext t, string? plate, string? status,
            DateTime? date, string? cusName, string? creator, string? appTypeCodes,
            DateTime? appDateTimeFrom, DateTime? timeline, string? scope,
            DateTime? timelineFrom, DateTime? timelineTo, int? recordStart, int? recordCount) =>
        {
            var isWh = string.Equals(scope?.Trim(), "wh", StringComparison.OrdinalIgnoreCase);
            var q = db.ServiceAppointments.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(plate)) q = q.Where(x => x.PlateNo != null && x.PlateNo.Contains(plate!));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.AppStatus == status);
            if (date.HasValue) { var d0 = date.Value.Date; var d1 = d0.AddDays(1); q = q.Where(x => x.AppFrom >= d0 && x.AppFrom < d1); }
            // #474: bá»‘n bá»™ lá»c cĂ²n thiáº¿u cá»§a nguá»“n.
            if (!string.IsNullOrWhiteSpace(cusName)) q = q.Where(x => x.CusName != null && x.CusName.Contains(cusName!.Trim()));
            if (!string.IsNullOrWhiteSpace(creator)) q = q.Where(x => x.Creator == creator!.Trim());
            if (appDateTimeFrom.HasValue) q = q.Where(x => x.AppFrom >= appDateTimeFrom);
            if (!string.IsNullOrWhiteSpace(appTypeCodes))
            {
                // BuildClauseConditionList: tĂ¡ch theo "|", Má»ŒI token lĂ  giĂ¡ trá»‹ IN (khĂ´ng cĂ³ toĂ¡n tá»­).
                var codes = appTypeCodes!.Split((char)124, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
                if (codes.Count > 0) q = q.Where(x => x.AppTypeCode != null && codes.Contains(x.AppTypeCode));
            }
            // LĂ¡t cáº¯t thá»i Ä‘iá»ƒm â€” CHá»ˆ báº£n Main cĂ³; báº£n kho bá» qua.
            var timelineApplied = false;
            if (timeline.HasValue && !isWh)
            {
                q = q.Where(x => x.AppFrom <= timeline && x.AppTo >= timeline);
                timelineApplied = true;
            }
            // #542 Khoáº£ng GIAO NHAU bá»‘n váº¿ â€” Ä‘Ăºng nguá»“n (chá»‰ Ă¡p khi cĂ³ Äá»¦ hai Ä‘áº§u, nhÆ° nguá»“n).
            var timelineRangeApplied = false;
            if (timelineFrom.HasValue && timelineTo.HasValue)
            {
                var f = timelineFrom.Value; var e = timelineTo.Value;
                q = q.Where(x => (x.AppTo >= f && x.AppTo <= e)
                    || (x.AppFrom >= f && x.AppFrom <= e)
                    || (x.AppFrom >= f && x.AppTo <= e)
                    || (x.AppFrom <= f && x.AppTo >= e));
                timelineRangeApplied = true;
            }

            // #542 Tá»•ng sá»‘ TRÆ¯á»C khi cáº¯t trang â€” nguá»“n tráº£ riĂªng báº£ng MySummary (Count(0) MyCount).
            var myCount = await q.CountAsync();
            var start = Math.Max(0, recordStart ?? 0);
            var take = recordCount is > 0 ? recordCount!.Value : 500;
            var items = await q.OrderBy(x => x.AppFrom).ThenBy(x => x.Id).Skip(start).Take(take).Select(x => new
            {
                x.Id, x.AppNo, x.DealerCode, x.CavityID, CavityName = db.Cavities.Where(cv => cv.OrgId == t.OrgId && cv.CavityNo == x.CavityID).Select(cv => cv.CavityName).FirstOrDefault(), x.PlateNo, x.CusName, x.Mobile, x.ModelName, x.AppTypeCode,
                appFrom = x.AppFrom.ToString("yyyy-MM-dd HH:mm"), appTo = x.AppTo.ToString("yyyy-MM-dd HH:mm"), x.AppStatus, x.Note, x.CVDVCode, x.QuoteNo, x.CusRequest, x.FirstContactDateTime,
                 
                x.CarID,   // #319 Â§12: pháº£i cĂ³ á»Ÿ Cáº¢ GET láº«n POST
                // #323 Â§12: 4 cá»™t ngĂ y/giá» THĂ” + 2 mĂ£ gá»‘c â€” tráº£ kĂ¨m Ä‘á»ƒ Ä‘á»‘i chiáº¿u vá»›i AppFrom/AppTo Ä‘Ă£ gá»™p.
                x.AppDateTime, x.AppTime, x.AppDateTimeFrom, x.AppTimeFrom,
                 
                // #270 Â§12: cot bo sung co mat o CA GET lan POST
                x.CusID, x.Vin, x.HCCPushStatus, x.HCCPushDateTime,
                x.HCCFinishStatus, x.HCCFinishDateTime,   // #351 Â§12: ve DONG phai nhin thay duoc nhu ve MO
                // #282 Â§12
                x.Creator, x.CusAddress, x.CusTel, x.InsNo, x.Source,
                x.LastContactDateTime,
                serviceItems = db.AppointmentServiceItems.Count(i => i.OrgId == t.OrgId && i.AppNo == x.AppNo),
                partItems = db.AppointmentPartItems.Count(i => i.OrgId == t.OrgId && i.AppNo == x.AppNo)
            }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #542 =====
                myCount, recordStart = start, recordCount = take,
                timelineRangeApplied,
                timelineRangeIsFourWayOverlap = "AppDateTime trong / AppDateTimeFrom trong / nam trong / bao trum",
                timelineValuesConcatenatedInSource = "'\" + strDateTimelineFrom + \"' â€” khong tham so hoa",
                sourceHasNoOrderBy = "identity() tren select distinct khong order by => trang khong on dinh",
                // ===== #769: hĂ m Ä‘á»c lá»‹ch háº¹n THá»¨ BA (`idocNet_Support_Ser_App_Get`/`_GetWH`) =====
                thirdReaderPagingWorse = "#769: idocNet_Support_Ser_App_GetX dung identity(bigint,0,1) MA KHONG CO CA order by vo nghia, roi cat trang bang MyIdxSeq",
                thirdReaderDoubleLimit = "#769: sau khi cat [RecordStart..RecordEnd] con them top 500 + order by tpro.AppDateTime asc => xin trang >500 dong thi mat im lang, va thu tu CAT (MyIdxSeq) khac thu tu HIEN (AppDateTime) => trang khong lien tuc",
                thirdReaderInnerJoinTradeMark = "#769: inner join ser_mst_TradeMark on car.TradeMarkCode = tm.TradeMarkCode AND ro.DealerCode = tm.DealerCode => danh muc thuong hieu theo tung dai ly; dai ly chua khai thi MAT SACH lich hen cua xe hieu do",
                deadLeftJoinIsABugNotConvention = "#769 DONG LAI #542: cung left join sys_user voi cung khoa (creator + dealercode), ham thu ba CO select u.UserName => join chet o #542 la LOI bo sot cot, khong phai quy uoc",
                thirdReaderStatusMapTwice = "#769: bang ma AppStatus viet HAI lan trong cung mot ham (StatusName va NewAppStatus), ca hai KHONG co else",
                thirdReaderTwoMachinesVerified = "#769 BUOC 3B: ZTemp.cs lech 19 dong giua hai may nhung md5 CHUAN HOA cua ham X deu la cefec818 => noi dung giong het",
                sourceInnerJoinsDropUnlinkedAppointments = "inner join ser_Customer + ser_car",
                deadLeftJoinInSource = "left join sys_user su â€” khong select cot nao, khong dieu kien nao",
                // ===== #474 =====
                scope = isWh ? "wh" : "main",
                timelineApplied,
                timelineFilterMissingInWhBranch = true,
                // ===== #621 =====
                dealerVariantLostOrderingByOptimization = "ban DAI LY tach doi cau truy van: select tpro.* INTO #tmpro1 â€¦ ORDER BY tpro.AppDateTime asc (order by tren SELECT INTO la VO NGHIA) roi cau select top 500 co --order by BI COMMENT => man lich hen cong dai ly tra 500 dong BAT KY, khong phai 500 lich hen som nhat (bay #415)",
                optimizationCommentInSource = "--ToanNH nang cap tach rieng order by tpro.AppDateTime asc / --Do lenh order by de trong ham join co du lieu lon gay cham",
                whVariantOrdersCorrectly = "ban KHO khong tach bang tam, order by nam TRONG chinh cau top 500 => cat dung 500 lich hen som nhat; ban cu hon ve hinh thuc lai la ban DUNG (noi tiep #616/#618)",
                portOrdersBeforeTake = true,
                concatColumnDiesFromLeftJoin = "(tm.TradeMarkName + ' - ' + mdl.ModelName) as TradeMarkNameModel â€” mdl den tu LEFT JOIN => xe thieu ma model thi CA COT ghep la NULL (khong phai Hang - ), trong khi cot TradeMarkName dung rieng van co gia tri => luoi hien o trong kho hieu; can isnull(mdl.ModelName, '')",
                twoGatewaysReadCatalogsFromTwoDbs = "dai ly doc ser_mst_Model va sys_user CHEO sang DB Main; kho doc CUC BO => bang chung thu hai sau #619 rang day KHONG phai dot di tru theo thoi gian ma la PHAN KY THEO CONG",
                dropTempTableActiveOnlyInWhVariant = "ban kho drop table #tmpro dang chay; ban dai ly de comment ca hai lenh drop",
                appTypeCodesIsInListNotOperator = true,
                bakeParamMixInSource = true,
                timelineHasEmptyGuard = true,
            });
        }).RequireAuthorization();


        // Äáº·t lá»‹ch háº¹n. Guard: giá» káº¿t thĂºc > báº¯t Ä‘áº§u; khĂ´ng trĂ¹ng khoang cĂ¹ng lĂºc (bay khĂ´ng Ä‘Æ°á»£c Ä‘áº·t chá»“ng giá»).
        // ===== đŸ”´ #331 Äáº¶T Lá»CH Tá»ª á»¨NG Dá»¤NG DI Äá»˜NG (TVO) â€” `HTCMobileTVO_Ser_App_Create_New20210423` =====
        // (`BizCarSv.TVO.cs:1808`). TRACE TWIN: WS `:37191` gá»i báº£n `_New20210423` â‡’ báº£n tráº§n (`:1120`) CHáº¾T.
        // BÆ¯á»C 3B: md5 file TVO **giá»‘ng há»‡t** giá»¯a laptop (`V20.2023.Release.V2`) vĂ  mĂ¡y 150 (`V20.2023.Release`).
        //
        // ÄĂ¢y KHĂ”NG pháº£i báº£n sao cá»§a `POST /api/appointments`: kĂªnh nĂ y lĂ  **khĂ¡ch tá»± Ä‘áº·t**, chÆ°a cháº¯c Ä‘Ă£ cĂ³
        // há»“ sÆ¡ â‡’ nguá»“n **tá»± sinh khĂ¡ch + xe** rá»“i má»›i táº¡o lá»‹ch. Ba khĂ¡c biá»‡t cá»‘t lĂµi so vá»›i kĂªnh ná»™i bá»™:
        //
        // đŸ”´ (1) DANH TĂNH KHĂCH TRA THEO **BIá»‚N Sá»**, khĂ´ng theo tĂªn/Ä‘iá»‡n thoáº¡i:
        //       `from Ser_Car t inner join Ser_Customer f on t.CusID = f.CusID`
        //       `where t.PlateNo = @strPlateNo and f.DealerCode = @strDealerCode and t.IsActive = '1'`
        //     â‡’ Biá»ƒn sá»‘ Ä‘Ă£ cĂ³ táº¡i Ä‘áº¡i lĂ½ Ä‘Ă³ â‡’ **dĂ¹ng láº¡i khĂ¡ch + xe cÅ©**, vĂ  tĂªn/di Ä‘á»™ng/Ä‘á»‹a chá»‰ vá»«a gá»­i lĂªn
        //       bá»‹ **Bá» QUA HOĂ€N TOĂ€N** (nguá»“n khĂ´ng cáº­p nháº­t gĂ¬ lĂªn há»“ sÆ¡ cÅ©). NgÆ°á»i Ä‘áº·t há»™, ngÆ°á»i mua láº¡i xe,
        //       hay gĂµ nháº§m biá»ƒn Ä‘á»u rÆ¡i vĂ o há»“ sÆ¡ cá»§a chá»§ cÅ©. Giá»¯ 1:1 vĂ¬ Ä‘Ă¢y lĂ  luáº­t danh tĂ­nh cá»§a kĂªnh,
        //       nhÆ°ng tráº£ `customerMatchedByPlate` Ä‘á»ƒ chá»— Ä‘á»‘i chiáº¿u nhĂ¬n tháº¥y khi nĂ o há»“ sÆ¡ cÅ© Ä‘Æ°á»£c tĂ¡i dĂ¹ng.
        //
        // đŸ”´ (2) **KHĂ”NG cĂ³ guard chá»“ng giá»**. KĂªnh ná»™i bá»™ (#325) cháº·n trĂ¹ng khoang báº±ng `MyCheck_DateTime_Cavity`
        //     vá»›i Ä‘á»§ **3 nhĂ¡nh** (gá»“m nhĂ¡nh bao trĂ¹m); kĂªnh di Ä‘á»™ng nĂ y **khĂ´ng gá»i hĂ m nĂ o tÆ°Æ¡ng tá»±** â€”
        //     â‡’ khĂ¡ch tá»± Ä‘áº·t **Ä‘Ă¨ lĂªn lá»‹ch Ä‘Ă£ cĂ³** Ä‘Æ°á»£c. KhĂ´ng tá»± thĂªm guard (lá»‡ #299: khĂ´ng tá»± cháº¿ luáº­t),
        //       tráº£ cá» `overlapNotChecked` Ä‘á»ƒ lá»‡ch vá»›i kĂªnh ná»™i bá»™ lĂ  lá»‡ch **nhĂ¬n tháº¥y Ä‘Æ°á»£c**.
        //
        // đŸ”´ (3) `AppDateTime` ghi **THĂ”**, khĂ´ng cáº¯t ngĂ y nhÆ° kĂªnh ná»™i bá»™:
        //     TVO: `dt_Ser_App.Rows[0]["AppDateTime"] = strAppDateTime;` (nguyĂªn chuá»—i client gá»­i)
        //     ná»™i bá»™ (#323): `â€¦ = Convert.ToDateTime(str).ToString("yyyy-MM-dd");` (**cáº¯t cĂ²n ngĂ y**)
        //     â‡’ **cĂ¹ng má»™t cá»™t, hai kĂªnh ghi hai Ä‘á»‹nh dáº¡ng khĂ¡c nhau** â€” Ä‘Ăºng kiá»ƒu lá»‡ch mĂ  sweep #320 truy.
        //       Port giá»¯ nguyĂªn thĂ´, tráº£ `appDateTimeRawNote`.
        //
        // â ï¸ `Source` **Ä‘Ă³ng cá»©ng** `"HYUNDAIME"` trong nguá»“n (cĂ³ chĂº thĂ­ch "Fix cá»©ng") â‡’ khĂ´ng cho client Ä‘áº·t.
        // â ï¸ `AppStatus = "1"` ghi tháº³ng chá»¯ sá»‘ â€” cĂ¹ng tá»« vá»±ng thĂ´ cá»§a #319, khĂ´ng pháº£i nhĂ£n hiá»ƒn thá»‹.
        // â ï¸ `CreatedDate` dáº¡ng `"yyyy-MM-dd HH:mm"` â‡’ **cáº¯t GIĂ‚Y** (khĂ¡c #330 giá»¯ giĂ¢y).
        //
        // đŸ“Œ `alColumnEffective` trong nguá»“n Ä‘Æ°á»£c táº¡o Rá»–NG rá»“i truyá»n tháº³ng vĂ o `SaveData` â€” biáº¿n cháº¿t,
        //   khĂ´ng lá»c cá»™t nĂ o. KhĂ´ng port.
        // đŸ“Œ Ná»¢ ÄĂƒ KHAI (giá»¯ nguyĂªn ná»£ chung cá»§a fleet, khĂ´ng phĂ¡t sinh má»›i á»Ÿ lÆ°á»£t nĂ y):
        //   nguá»“n ghi **ba** CSDL `_dbMain` + `_dbWH` + `_dbDealer` trong má»™t giao dá»‹ch; MiniHTC má»™t CSDL.
        //   Nguá»“n cĂ²n gá»i HTTP `NotifyNewAppointment` sang HCC **bĂªn trong giao dá»‹ch Ä‘ang má»Ÿ** (giá»¯ khoĂ¡
        //   suá»‘t lá»i gá»i máº¡ng) â€” táº§ng HTTP HCC váº«n lĂ  ná»£; á»Ÿ Ä‘Ă¢y chá»‰ tráº£ `pendingAppCount` mĂ  HCC cáº§n.
        // ===== đŸ”´ #372 API MOBILE: KHĂCH Äáº¾N Háº N Báº¢O DÆ¯á» NG (`HTCMobileTVO_GetServiceReminders`) =====
        // Nguá»“n: `BizCarSv.TVO.cs:426-620` â€” chuá»—i 4 báº£ng táº¡m `_Draft_01` â†’ `_Draft_02` â†’ `_Draft` â†’ `_Filter`.
        // ChĂº thĂ­ch cá»§a chĂ­nh nguá»“n: *"API nĂ y tráº£ vá» danh sĂ¡ch KH Ä‘áº¿n háº¡n báº£o dÆ°á»¡ng vĂ  lĂ m dá»‹ch vá»¥"*.
        //
        // đŸ”´ **THAM Sá» NGĂ€Y KHĂ”NG PHáº¢I KHOáº¢NG**: nguá»“n gĂ¡n `strFromDate` vĂ  `strToDate` **cĂ¹ng báº±ng**
        //   `StandardizeDate(strDate)` â‡’ luĂ´n chá»‰ lá»c **ÄĂNG Má»˜T NGĂ€Y**. TĂªn biáº¿n `From`/`To` gá»£i Ă½ má»™t
        //   khoáº£ng, nhÆ°ng khĂ´ng cĂ³ tham sá»‘ thá»© hai nĂ o Ä‘á»ƒ truyá»n. Äá»«ng "sá»­a cho tiá»‡n" thĂ nh khoáº£ng ngĂ y.
        // đŸ”´ **PHĂ‚N TRANG KHĂ”NG PHĂ‚N ÄÆ¯á»¢C**: `nFilterRecordStart` Ä‘Ă³ng cá»©ng `0`, `nFilterRecordEnd = start + count - 1`
        //   â‡’ API **luĂ´n tráº£ vá» `count` báº£n ghi Äáº¦U TIĂN**, khĂ´ng cĂ³ Ä‘Æ°á»ng nĂ o láº¥y trang 2. á»¨ng dá»¥ng mobile
        //   chá»‰ "xem thĂªm" Ä‘Æ°á»£c báº±ng cĂ¡ch tÄƒng `count`. Giá»¯ 1:1 vĂ  bĂ¡o cá».
        // đŸ”´ **TRá»¤C CHá»ŒN Báº¢N Äáº I DIá»†N LĂ€ Láº¦N Sá»¬A CUá»I**, khĂ´ng pháº£i láº§n táº¡o:
        //   `select top 1 ro.ROID â€¦ order by ro.LogLUDateTime desc`
        //   â‡’ Má»™t lá»‡nh cÅ© chá»‰ cáº§n **bá»‹ sá»­a váº·t** (Ä‘á»•i ghi chĂº, cáº­p nháº­t hĂ nh chĂ­nh) lĂ  **nháº£y lĂªn lĂ m Ä‘áº¡i diá»‡n**
        //     cho khĂ¡ch Ä‘Ă³. KhĂ¡c háº³n `Tab.cs:8487` (#310) vá»‘n chá»n theo `CreatedDate` â€” cĂ¹ng máº«u "top 1 láº¥y
        //     báº£n Ä‘áº¡i diá»‡n" nhÆ°ng **hai trá»¥c khĂ¡c nhau** trong cĂ¹ng má»™t há»‡.
        // â ï¸ Gá»™p theo `CusID` láº¥y `max(ReminderMaintanceDate)` â€” nhÆ°ng bÆ°á»›c trÆ°á»›c Ä‘Ă£ lá»c vá» Ä‘Ăºng má»™t ngĂ y,
        //   nĂªn phĂ©p `max` nĂ y chá»‰ cĂ²n tĂ¡c dá»¥ng khi cá»™t cĂ³ pháº§n GIá»œ. Giá»¯ nguyĂªn, khĂ´ng rĂºt gá»n.
        // â ï¸ **KHĂ”NG lá»c Ä‘áº¡i lĂ½** á»Ÿ báº¥t ká»³ bÆ°á»›c nĂ o â‡’ API tráº£ khĂ¡ch cá»§a TOĂ€N há»‡. Cháº¡y trĂªn DB Main.
        // đŸ“Œ Äá»‘i chiáº¿u 3 cĂ¢y: laptop `.V2` = 150 `.Release` (md5 `7860ef59`); `V20` khĂ¡c md5 cáº£ file nhÆ°ng
        //   **vĂ¹ng hĂ m 426-560 giá»‘ng há»‡t** (`c5ea1781`) â‡’ hĂ m chÆ°a tá»«ng Ä‘á»•i.
        // ===== đŸ”´đŸ”´ #562 Sá»¬A #372: **PORT NHáº¦M Báº¢N CHáº¾T** â€” báº£n LIVE lĂ  `_20210603`, vĂ  nĂ³ Äá»”I HĂŒNH Dáº NG Káº¾T QUáº¢ =====
        // TRACE WS (luáº­t "Ä‘á»c thĂ¢n WS trÆ°á»›c"): `HTCWSCarSvTab/WSCarSvTab.asmx.cs:4747` gá»i
        //   `_biz.HTCMobileTVO_GetServiceReminders_**20210603**` â‡’ **báº£n cĂ³ háº­u tá»‘ ngĂ y má»›i lĂ  báº£n Sá»NG**.
        //   Báº£n tráº§n `:426` (mĂ  #372 Ä‘Ă£ port) chá»‰ cĂ²n Ä‘Æ°á»£c gá»i tá»« `WSCarSvTab.asmx.**20210412**.cs` â€” **file WS cÅ©**.
        // â ï¸ **Báº«y Ä‘Ă¡nh lá»«a**: báº£n `_20210603` Ä‘áº·t `strFunctionName = "HTCMobileTVO_GetServiceReminders"` â€”
        //   **khĂ´ng cĂ³ háº­u tá»‘** â‡’ log, mĂ£ lá»—i, tĂªn SQL debug Ä‘á»u ghi tĂªn báº£n tráº§n. Ai truy theo **log** sáº½
        //   káº¿t luáº­n báº£n tráº§n Ä‘ang cháº¡y. Chá»‰ **thĂ¢n WS** má»›i nĂ³i Ä‘Ăºng.
        //
        // đŸ“ DIFF hai báº£n (luáº­t #414) â€” khĂ¡c biá»‡t tháº­t náº±m á»Ÿ **CĂCH CHá»ŒN Báº¢N Äáº I DIá»†N**, tá»©c **HĂŒNH Dáº NG Káº¾T QUáº¢**:
        //   Â· Báº£n **cháº¿t**: gom theo `CusID` â†’ `max(ReminderMaintanceDate)` â†’ `top 1 â€¦ order by LogLUDateTime desc`
        //     â‡’ **má»™t KHĂCH má»™t dĂ²ng**, trá»¥c chá»n = **láº§n sá»­a cuá»‘i**.
        //   Â· Báº£n **sá»‘ng**: gom theo `(sc.PlateNo, ro.DealerCode)` â†’ `Max(ro.ROID)`
        //     â‡’ **má»™t XE táº¡i má»™t Äáº I LĂ má»™t dĂ²ng**; khĂ¡ch cĂ³ ba xe ra **ba dĂ²ng**; trá»¥c chá»n = **ROID lá»›n nháº¥t**.
        //   â‡’ ÄĂ¢y Ä‘Ăºng lĂ  cĂ¢u Â§12 khĂ´ng báº¯t Ä‘Æ°á»£c: *"má»™t báº£n ghi lĂ  má»™t CHá»¨NG Tá»ª hay má»™t DĂ’NG?"* â€” Ä‘á»•i báº£n lĂ 
        //     Ä‘á»•i **sá»‘ dĂ²ng** mĂ  mobile nháº­n, khĂ´ng pháº£i Ä‘á»•i vĂ i cá»™t.
        //
        // đŸ”´ **Bá»˜ Lá»ŒC NGáº¦M á» Báº¢N Sá»NG â€” `#tblSer_RO_Max` KHĂ”NG GIá»I Háº N THEO Ká»²**:
        //     `from #tbl_PlateNo_DealerCode t inner join Ser_RO ro on ro.DealerCode = t.DealerCode`
        //     `inner join Ser_Car sc on ro.CarID = sc.CarID and t.PlateNo = sc.PlateNo`
        //   Báº£ng `Ser_RO` á»Ÿ Ä‘Ă¢y ná»‘i theo **biá»ƒn + Ä‘áº¡i lĂ½**, **khĂ´ng** ná»‘i láº¡i vá»›i `#tbl_Ser_RO_Draft_01` â‡’ quĂ©t
        //   **TOĂ€N Bá»˜ lá»‹ch sá»­** lá»‡nh cá»§a xe Ä‘Ă³, rá»“i láº¥y `Max(ROID)`. Sau Ä‘Ă³ `#tbl_Ser_RO_Draft_02` ná»‘i
        //   `t.ROID = f.ROID` vá»›i Draft_01 â‡’ **xe nĂ o cĂ³ lá»‡nh má»›i hÆ¡n náº±m NGOĂ€I ngĂ y lá»c thĂ¬ bá»‹ loáº¡i sáº¡ch**.
        //   â‡’ ThĂ nh ra má»™t luáº­t nghiá»‡p vá»¥ ngáº§m: *"chá»‰ nháº¯c khi láº§n vĂ o xÆ°á»Ÿng gáº§n nháº¥t chĂ­nh lĂ  láº§n Ä‘ang xĂ©t"*.
        //   DĂ²ng Ä‘Ă¡ng láº½ giá»›i háº¡n ká»³ **bá»‹ comment ngay táº¡i Ä‘Ă³**: `--and ro.ReminderMaintanceDate >= @strFromDate`.
        // đŸ”´ `Max(ro.ROID)` = **giáº£ Ä‘á»‹nh ROID tÄƒng dáº§n theo thá»i gian** â€” phá»¥ thuá»™c ngáº§m vĂ o cĂ¡ch sinh khoĂ¡,
        //   khĂ¡c háº³n báº£n cháº¿t vá»‘n sáº¯p theo `LogLUDateTime`. Hai báº£n cĂ³ thá»ƒ chá»n **hai lá»‡nh khĂ¡c nhau** cho cĂ¹ng má»™t xe.
        // â ï¸ Báº£n sá»‘ng káº¿t báº±ng `RollbackSafety` (Ä‘á»c thuáº§n); báº£n cháº¿t gá»i `CommitSafety` dĂ¹ **khĂ´ng ghi gĂ¬**.
        // đŸ“Œ Giá»¯ tham sá»‘ `variant`: máº·c Ä‘á»‹nh `live` (báº£n Ä‘ang cháº¡y). `legacy` cháº¡y láº¡i logic #372 Ä‘á»ƒ **Ä‘á»‘i chiáº¿u**
        //   â€” cĂ¹ng má»™t ngĂ y, hai báº£n tráº£ **sá»‘ dĂ²ng khĂ¡c nhau**, vĂ  endpoint nĂ³i rĂµ chĂªnh bao nhiĂªu.
        app.MapGet("/api/tvo/service-reminders", async (AppDbContext db, ITenantContext t, DateTime? date, int? count,
            string? variant) =>
        {
            var day = (date ?? DateTime.Today).Date;
            var take = count is > 0 ? count!.Value : 50;
            var isLegacy = string.Equals((variant ?? "live").Trim(), "legacy", StringComparison.OrdinalIgnoreCase);

            // _Draft_01: lá»‡nh cĂ³ ngĂ y háº¹n báº£o dÆ°á»¡ng RÆ I ÄĂNG NGĂ€Y ÄĂ“ (from = to, khĂ´ng pháº£i khoáº£ng).
            var next = day.AddDays(1);
            var pool = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId
                            && r.ReminderMaintanceDate >= day && r.ReminderMaintanceDate < next
                            && r.CusID != null)
                .Select(r => new { r.Id, roid = r.Id, r.RONo, r.CusID, r.CarID, r.Vin, r.DealerCode,
                                   r.LicensePlate,   // #562 báº£n sá»‘ng gom theo (BIá»‚N Sá», Äáº I LĂ)
                                   r.ReminderMaintanceDate, r.LogLUDateTime })
                .ToListAsync();

            // _Draft_02 + _Draft: má»—i khĂ¡ch láº¥y má»‘c háº¹n Lá»N NHáº¤T, rá»“i trong Ä‘Ă³ chá»n lá»‡nh Sá»¬A Gáº¦N NHáº¤T.
            var legacyPicked = pool
                .GroupBy(r => r.CusID!)
                .Select(g =>
                {
                    var maxDate = g.Max(x => x.ReminderMaintanceDate);
                    var sameDate = g.Where(x => x.ReminderMaintanceDate == maxDate).ToList();
                    // TRá»¤C = LogLUDateTime (láº§n sá»­a cuá»‘i), KHĂ”NG pháº£i ngĂ y táº¡o â€” Ä‘Ăºng báº£n CHáº¾T :426.
                    var rep = sameDate.OrderByDescending(x => x.LogLUDateTime).First();
                    return new { rep, candidates = sameDate.Count };
                })
                .ToList();

            // ===== #562 Báº¢N Sá»NG `_20210603` â€” gom theo (BIá»‚N Sá», Äáº I LĂ), Ä‘áº¡i diá»‡n = ROID lá»›n nháº¥t =====
            // #tblSer_RO_Max: quĂ©t TOĂ€N Bá»˜ lá»‹ch sá»­ lá»‡nh cá»§a (biá»ƒn, Ä‘áº¡i lĂ½) â€” KHĂ”NG giá»›i háº¡n ngĂ y (Ä‘Ăºng nguá»“n).
            var pairs = pool.Select(r => new { plate = r.LicensePlate, dealer = r.DealerCode ?? "" })
                .Distinct().ToList();
            var plates = pairs.Select(p => p.plate).Distinct().ToList();
            var allRo = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId && plates.Contains(r.LicensePlate))
                .Select(r => new { r.Id, r.LicensePlate, r.DealerCode })
                .ToListAsync();
            var maxRoIds = allRo
                .Where(r => pairs.Any(p => p.plate == r.LicensePlate && p.dealer == (r.DealerCode ?? "")))
                .GroupBy(r => new { r.LicensePlate, dealer = r.DealerCode ?? "" })
                .Select(g => g.Max(x => x.Id))
                .ToHashSet();
            // Draft_02: chá»‰ giá»¯ lá»‡nh vá»«a thuá»™c ká»³, Vá»ªA lĂ  lá»‡nh má»›i nháº¥t cá»§a xe Ä‘Ă³ táº¡i Ä‘áº¡i lĂ½ Ä‘Ă³.
            var livePicked = pool.Where(r => maxRoIds.Contains(r.Id))
                .OrderBy(r => r.Id)
                .Select(r => new { rep = r, candidates = 1 })
                .ToList();
            // Sá»‘ xe bá»‹ luáº­t ngáº§m loáº¡i: cĂ³ máº·t trong ká»³ nhÆ°ng Ä‘Ă£ cĂ³ lá»‡nh má»›i hÆ¡n ngoĂ i ká»³.
            var droppedByNewerRoOutsidePeriod = pool.Count(r => !maxRoIds.Contains(r.Id));

            var picked = isLegacy ? legacyPicked : livePicked;

            // _Filter: MyIdxSeq trong [0 .. count-1] â€” start LUĂ”N báº±ng 0 nĂªn khĂ´ng cĂ³ trang 2.
            var totalBeforePaging = picked.Count;
            var legacyRowCount = legacyPicked.Count;   // #562 Ä‘á»ƒ Ä‘o chĂªnh lá»‡ch hĂ¬nh dáº¡ng káº¿t quáº£
            var page = picked.Take(take).ToList();

            var cusIds = page.Select(x => x.rep.CusID!).Distinct().ToList();
            var vins = page.Select(x => x.rep.Vin).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var cus = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && cusIds.Contains(c.CusCode)).AsNoTracking().ToListAsync();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId && vins.Contains(c.FrameNo)).AsNoTracking().ToListAsync();
            var modelCodes = cars.Select(c => c.ModelCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId && modelCodes.Contains(m.ModelCode)).AsNoTracking().ToListAsync();

            var items = page.Select(x =>
            {
                var r = x.rep;
                var c = cus.FirstOrDefault(z => z.CusCode == r.CusID);
                var car = r.Vin == null ? null : cars.FirstOrDefault(z => z.FrameNo == r.Vin);
                var mdl = car?.ModelCode == null ? null : models.FirstOrDefault(z => z.ModelCode == car.ModelCode);
                return new
                {
                    r.roid, r.RONo,
                    customerCode = r.CusID, customerName = c?.CusName,
                    customerMobile = c?.Mobile, customerIDCardNo = c?.IDCardNo,
                    r.CarID, plateNo = car?.PlateNo, vin = car?.FrameNo,
                    tradeMarkCode = car?.TradeMark,
                    modelCode = mdl?.ModelCode, modelName = mdl?.ModelName,
                    r.ReminderMaintanceDate, r.DealerCode,
                    // CĂ³ nhiá»u lá»‡nh cĂ¹ng má»‘c háº¹n â‡’ báº£n hiá»ƒn thá»‹ phá»¥ thuá»™c Láº¦N Sá»¬A CUá»I.
                    candidateCount = x.candidates,
                };
            }).ToList();

            return Results.Ok(new
            {
                date = day, count = items.Count, items,
                totalBeforePaging,
                // ===== #562 =====
                variant = isLegacy ? "legacy" : "live",
                liveBizIsDateSuffixed = "WSCarSvTab.asmx.cs goi HTCMobileTVO_GetServiceReminders_20210603; ban tran :426 chi con o file WS cu .20210412",
                liveBizLogsUnsuffixedName = "strFunctionName = HTCMobileTVO_GetServiceReminders => truy theo LOG se ket luan sai ban nao dang chay",
                resultShapeChangedBetweenVariants = "chet: mot KHACH mot dong (gom CusID); song: mot XE tai mot DAI LY mot dong (gom PlateNo+DealerCode)",
                legacyRowCount,
                liveRowCount = livePicked.Count,
                representativeAxis = isLegacy ? "LogLUDateTime desc (lan sua cuoi)" : "Max(ROID) â€” gia dinh ROID tang dan theo thoi gian",
                droppedByNewerRoOutsidePeriod,
                hiddenRuleOnlyRemindWhenLatestVisit = "#tblSer_RO_Max quet TOAN BO lich su (khong gioi han ky); dong gioi han bi comment: --and ro.ReminderMaintanceDate >= @strFromDate",
                truncated = totalBeforePaging > items.Count,
                pagingStartAlwaysZero = true,
                pagingNote = "Nguá»“n Ä‘Ă³ng cá»©ng vá»‹ trĂ­ báº¯t Ä‘áº§u = 0 â‡’ chá»‰ láº¥y Ä‘Æ°á»£c `count` báº£n ghi Äáº¦U; khĂ´ng cĂ³ trang 2.",
                singleDayNotRange = true,
                dateNote = "Nguá»“n Ä‘áº·t from = to = cĂ¹ng má»™t ngĂ y; tĂªn biáº¿n From/To gĂ¢y hiá»ƒu nháº§m lĂ  khoáº£ng.",
                legacyRepresentativeAxis = "LogLUDateTime (láº§n Sá»¬A cuá»‘i) â€” trá»¥c cá»§a báº£n CHáº¾T :426",
                axisNote = "Lá»‡nh cÅ© bá»‹ sá»­a váº·t sáº½ nháº£y lĂªn lĂ m Ä‘áº¡i diá»‡n. KhĂ¡c Tab.cs:8487 (#310) vá»‘n chá»n theo CreatedDate.",
                ambiguousCustomers = page.Count(x => x.candidates > 1),
                noDealerFilter = true,
                carJoinedByVin = true,
                carJoinNote = "Nguá»“n ghĂ©p xe theo CarID; MiniHTC ghĂ©p theo VIN vĂ¬ ServiceCar khĂ´ng cĂ³ cá»™t CarID.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #567 PHIáº¾U THU IN GIáº¤Y (`SerPaymentPaperRpt`) â€” **NGĂ€Y TRĂN PHIáº¾U LĂ€ NGĂ€Y IN** =====
        // Nguá»“n: `BizCarSv.Debit.cs:3472`. Tráº£ **hai báº£ng**: `Ser_Payment` (ná»™i dung phiáº¿u) vĂ  `Sys_User` (ngÆ°á»i kĂ½).
        //
        // đŸ”´đŸ”´ **`convert(varchar, GETDATE(), 103) AS PayDate`** â€” cá»™t ngĂ y cá»§a **chá»©ng tá»« in ra** láº¥y tá»«
        //   **`GETDATE()`**, tá»©c **ngĂ y IN**, chá»© khĂ´ng pháº£i ngĂ y thu tiá»n (`p1.PayDate` cĂ³ sáºµn trong báº£ng nhÆ°ng
        //   **khĂ´ng Ä‘Æ°á»£c chá»n**). â‡’ In láº¡i má»™t phiáº¿u thu cá»§a ba thĂ¡ng trÆ°á»›c thĂ¬ tá» giáº¥y ghi **ngĂ y hĂ´m nay**;
        //   hai láº§n in cĂ¹ng má»™t phiáº¿u cho **hai chá»©ng tá»« khĂ¡c ngĂ y**. ÄĂ¢y lĂ  **chá»©ng tá»« káº¿ toĂ¡n**, khĂ´ng pháº£i mĂ n tra cá»©u.
        //   đŸ“Œ Port tráº£ **cáº£ hai**: `payDate` (ngĂ y thu tháº­t) vĂ  `printedDate` (ngĂ y in), kĂ¨m cá» `sourcePrintsTodayAsPayDate`.
        // đŸ”´ **BA Bá»˜ Lá»ŒC DĂ™NG `BuildClause` KHĂ”NG TOĂN Tá»¬** (#410) â€” vĂ  Ä‘Ă¢y lĂ  bĂ¡o cĂ¡o **in giáº¥y**:
        //     `BuildClause("and", "p.PaymentID", strPaymentIDConditionList, "@p", ref â€¦)`
        //     `BuildClause("and", "u.DealerCode", strDealerCodeConditionList, "@p", ref â€¦)`
        //     `BuildClause("and", "u.UserCode", strUserNameConditionList, "@p", ref â€¦)`
        //   Client gá»­i giĂ¡ trá»‹ **tráº§n** (khĂ´ng má»Ÿ Ä‘áº§u báº±ng `=` / `in` / `like`) â‡’ `BuildClause` **bá» im láº·ng** â‡’
        //   cĂ¢u cĂ²n `WHERE 1=1` â‡’ **in TOĂ€N Bá»˜ phiáº¿u thu cá»§a má»i Ä‘áº¡i lĂ½** vĂ  **toĂ n bá»™ danh sĂ¡ch ngÆ°á»i dĂ¹ng**.
        //   Vá»›i má»™t biá»ƒu máº«u in ra giáº¥y thĂ¬ Ä‘Ă³ lĂ  **rĂ² rá»‰ dá»¯ liá»‡u**, khĂ´ng chá»‰ lĂ  káº¿t quáº£ sai.
        // đŸ”´ **`#region // Check` HOĂ€N TOĂ€N Rá»–NG** â€” trĂ­ch nguyĂªn vÄƒn (luáº­t #403): giá»¯a `#region // Check` vĂ 
        //   `#endregion` **khĂ´ng cĂ³ má»™t dĂ²ng lá»‡nh nĂ o**. KhĂ´ng kiá»ƒm tham sá»‘ rá»—ng, khĂ´ng kiá»ƒm quyá»n, khĂ´ng kiá»ƒm Ä‘áº¡i lĂ½.
        //   Cá»™ng vá»›i gáº¡ch Ä‘áº§u dĂ²ng trĂªn: **má»™t lá»i gá»i thiáº¿u toĂ¡n tá»­ lĂ  in sáº¡ch dá»¯ liá»‡u toĂ n há»‡**.
        // đŸ”´ **HAI Báº¢NG TRáº¢ Vá»€ KHĂ”NG Ná»I Vá»I NHAU**: `Ser_Payment` vĂ  `Sys_User` lĂ  **hai cĂ¢u `SELECT` Ä‘á»™c láº­p**;
        //   phiáº¿u thu **khĂ´ng** ná»‘i sang ngÆ°á»i dĂ¹ng. Client tá»± ghĂ©p ngÆ°á»i kĂ½ theo mĂ£ â€” nghÄ©a lĂ  **thá»© tá»± / bá»™ lá»c
        //   cá»§a báº£ng thá»© hai khĂ´ng liĂªn quan gĂ¬ Ä‘áº¿n phiáº¿u Ä‘ang in**, vĂ  náº¿u bá»™ lá»c user cháº¿t thĂ¬ client nháº­n cáº£ báº£ng.
        // đŸ”´ **BA NGUá»’N Dá»® LIá»†U TRONG Má»˜T CĂ‚U** (giá»‘ng #560): Ä‘á»c báº±ng `_dbDealer`, nhÆ°ng `ser_payment` vĂ  `sys_user`
        //   láº¥y tá»« `[@strDBName_CommonCenter]` (**cross-DB**), cĂ²n `Ser_Customer` / `Ser_Insurance` /
        //   `Ser_Mst_Supplier` láº¥y **táº¡i chá»— trĂªn DB Ä‘áº¡i lĂ½**. Phiáº¿u á»Ÿ trung tĂ¢m, tĂªn khĂ¡ch á»Ÿ Ä‘áº¡i lĂ½.
        // â ï¸ Ba `LEFT JOIN` Ä‘á»u kĂ¨m `with(nolock)` â‡’ **Ä‘á»c báº©n** khi dá»±ng **chá»©ng tá»« in**: tĂªn/Ä‘á»‹a chá»‰ cĂ³ thá»ƒ lĂ 
        //   báº£n ghi **chÆ°a commit** cá»§a giao dá»‹ch khĂ¡c.
        // âª Ă‚m tĂ­nh: ba `LEFT JOIN` song song (khĂ¡ch / báº£o hiá»ƒm / nhĂ  cung cáº¥p) lĂ  **Ä‘Ăºng thiáº¿t káº¿** â€” má»—i phiáº¿u chá»‰
        //   khá»›p má»™t nhĂ¡nh theo `PaymentType`; Ä‘Ă¢y **khĂ´ng** pháº£i join thá»«a.
        // đŸ“Œ MiniHTC tĂ¡ch ba báº£ng phiáº¿u thu (`CusDebitPayments` / `InsDebitPayments` / `SupplierDebitPayments`, #558)
        //   nĂªn Ä‘á»c theo `paymentType`; nguá»“n dĂ¹ng chung má»™t báº£ng `Ser_Payment`.
        app.MapGet("/api/payments/paper-report", async (AppDbContext db, ITenantContext t,
            string? paymentType, string? paymentNo, string? dealerCode, string? userCode) =>
        {
            var pt = (paymentType ?? "1").Trim();
            if (pt is not ("1" or "2" or "3"))
                return Results.BadRequest(new { error = "paymentType chá»‰ nháº­n 1 (KH), 2 (BH), 3 (NCC)." });
            // Nguá»“n KHĂ”NG cháº·n tham sá»‘ rá»—ng (#region Check rá»—ng) â‡’ in sáº¡ch. Port báº¯t buá»™c pháº£i cĂ³ sá»‘ phiáº¿u.
            if (string.IsNullOrWhiteSpace(paymentNo))
                return Results.BadRequest(new { error = "paymentNo báº¯t buá»™c â€” nguá»“n khĂ´ng cháº·n nĂªn in toĂ n bá»™ phiáº¿u thu." });
            var no = paymentNo!.Trim();

            object? row = null;
            if (pt == "1")
            {
                row = await db.CusDebitPayments.Where(x => x.OrgId == t.OrgId && x.PaymentNo == no)
                    .Select(x => new { x.Id, x.PaymentNo, x.PayPersonName, x.PaymentAmount, payDate = x.PayDate,
                        x.Note, x.DealerCode, partyKind = "customer" }).FirstOrDefaultAsync();
            }
            else if (pt == "2")
            {
                row = await db.InsDebitPayments.Where(x => x.OrgId == t.OrgId && x.PaymentNo == no)
                    .Select(x => new { x.Id, x.PaymentNo, payPersonName = (string?)null, x.PaymentAmount, payDate = x.PayDate,
                        x.Note, dealerCode = (string?)null, partyKind = "insurance" }).FirstOrDefaultAsync();
            }
            else
            {
                row = await db.SupplierDebitPayments.Where(x => x.OrgId == t.OrgId && x.PaymentNo == no)
                    .Select(x => new { x.Id, x.PaymentNo, payPersonName = (string?)null, x.PaymentAmount, payDate = x.PayDate,
                        x.Note, dealerCode = (string?)null, partyKind = "supplier" }).FirstOrDefaultAsync();
            }
            if (row is null) return Results.NotFound(new { error = "KhĂ´ng tháº¥y phiáº¿u thu." });

            // Báº£ng thá»© hai cá»§a nguá»“n: danh sĂ¡ch ngÆ°á»i dĂ¹ng, KHĂ”NG ná»‘i vá»›i phiáº¿u.
            var uq = db.SysUsers.Where(u => u.OrgId == t.OrgId);
            var userFilterApplied = false;
            if (!string.IsNullOrWhiteSpace(dealerCode)) { uq = uq.Where(u => u.DealerCode == dealerCode!.Trim()); userFilterApplied = true; }
            if (!string.IsNullOrWhiteSpace(userCode)) { uq = uq.Where(u => u.UserCode == userCode!.Trim()); userFilterApplied = true; }
            var users = userFilterApplied
                ? await uq.OrderBy(u => u.UserCode).Select(u => new { u.UserCode, u.UserName }).ToListAsync()
                : new List<dynamic>().Select(x => new { UserCode = "", UserName = (string?)null }).ToList();

            return Results.Ok(new
            {
                payment = row, users, paymentType = pt,
                printedDate = DateTime.Now,
                sourcePrintsTodayAsPayDate = "convert(varchar, GETDATE(), 103) AS PayDate â€” chung tu in ra mang NGAY IN, khong phai ngay thu",
                payDateIsRealValueHere = "port tra payDate that + printedDate rieng",
                threeFiltersWithoutOperator = new[] { "p.PaymentID", "u.DealerCode", "u.UserCode" },
                emptyFilterWouldPrintEverything = "BuildClause bo im lang => WHERE 1=1 => in TOAN BO phieu thu moi dai ly va toan bo danh sach nguoi dung",
                checkRegionIsEmptyInSource = "#region // Check khong co mot dong lenh nao",
                userTableNotJoinedToPayment = "hai cau SELECT doc lap; client tu ghep nguoi ky",
                userListOmittedWhenNoFilter = !userFilterApplied,
                threeDataSourcesInOneQuery = "doc bang _dbDealer; ser_payment + sys_user lay tu CommonCenter; Ser_Customer/Ser_Insurance/Ser_Mst_Supplier lay tai cho",
                dirtyReadOnPrintedDocument = "ba LEFT JOIN deu with(nolock)",
                miniHtcUsesThreePaymentTables = "CusDebitPayments / InsDebitPayments / SupplierDebitPayments (#558); nguon dung chung Ser_Payment",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #566 DANH Má»¤C Máº NG LÆ¯á»I (`CarService_GetNetworkID`) â€” Lá»ŒC SAI Cá»˜T SO Vá»I TĂN THAM Sá» =====
        // Nguá»“n: `BizCarSv.TVO.cs:2914`. **BA cá»­a WS cĂ¹ng gá»i má»™t biz**, khĂ¡c nhau á»Ÿ cĂ¡ch xĂ¡c thá»±c:
        //   `WSCarSv.asmx.cs:36620` (`CarService_GetNetworkID`, xĂ¡c thá»±c FOS user/password),
        //   `WSCarSv.asmx.cs:36648` (`CarService_GetNetworkID_**ForDesk**`, xĂ¡c thá»±c **SessionId**),
        //   `WSCarSvTab.asmx.cs:5027`. NgoĂ i ra job `DMS40_ChotKPIServices.cs:33` gá»i qua `_dbService`.
        //
        // đŸ”´ **THAM Sá» TĂN `strDealerCode` NHÆ¯NG Lá»ŒC Cá»˜T `t.NetworkID`**:
        //     `and (@strDealerCode = '' or t.**NetworkID** = @strDealerCode)`
        //   Báº£ng `CmCt_Mst_Network` **cĂ³ cá»™t riĂªng** cho máº¡ng lÆ°á»›i; ngÆ°á»i gá»i Ä‘á»c tĂªn tham sá»‘ sáº½ truyá»n **mĂ£ Ä‘áº¡i lĂ½**,
        //   trong khi cĂ¢u lá»‡nh so vá»›i **mĂ£ máº¡ng lÆ°á»›i**. Hai mĂ£ **thÆ°á»ng trĂ¹ng nhau** trong há»‡ nĂ y (má»™t Ä‘áº¡i lĂ½ = má»™t
        //   máº¡ng lÆ°á»›i) nĂªn **hiá»‡n cháº¡y Ä‘Ăºng** â€” nhÆ°ng Ä‘Ă¢y Ä‘Ăºng lĂ  má»¥c *"Lá»ŒC SAI Cá»˜T"* mĂ  Â§12 khĂ´ng báº¯t Ä‘Æ°á»£c:
        //   ngĂ y nĂ o má»™t Ä‘áº¡i lĂ½ cĂ³ nhiá»u máº¡ng lÆ°á»›i (hoáº·c ngÆ°á»£c láº¡i) lĂ  **sai cĂ¢m**. Port Ä‘áº·t tĂªn tham sá»‘ `networkId`
        //   vĂ  giá»¯ `dealerCode` lĂ m bĂ­ danh, tráº£ cá» `paramNamedDealerCodeButFiltersNetworkId`.
        // âª **KIá»‚M TRA Ă‚M TĂNH â€” VĂ€ LĂ€ Báº°NG CHá»¨NG TRá»°C TIáº¾P CHO #565**: á»Ÿ Ä‘Ă¢y guard "rá»—ng thĂ¬ bá» lá»c" viáº¿t
        //   `(@strDealerCode = '' or â€¦)` â€” **Ä‘Ăºng cĂ¡ch**. CĂ¹ng má»™t file `TVO.cs`, `SoBaoHanhOnline_GetSerRoService`
        //   láº¡i viáº¿t `(@strPlateNo **is null** or â€¦)` â‡’ **cháº¿t**. Hai cĂ¡ch viáº¿t cáº¡nh nhau, má»™t Ä‘Ăºng má»™t sai:
        //   kháº³ng Ä‘á»‹nh #565 lĂ  **lá»—i tháº­t**, khĂ´ng pháº£i quy Æ°á»›c cá»§a há»‡.
        // đŸ”´ **KHĂ”NG Lá»ŒC `FlagActive`, KHĂ”NG LOáº I `HTC`** â€” trong khi má»i chá»— khĂ¡c Ä‘á»c cĂ¹ng báº£ng Ä‘á»u lá»c:
        //     `BizCarSv.AssignmentOfWork.cs:4553` â† `where t.FlagActive = '1' and t.NetworkID not in ('HTC')`
        //   â‡’ API nĂ y tráº£ **cáº£ máº¡ng lÆ°á»›i Ä‘Ă£ ngÆ°ng hoáº¡t Ä‘á»™ng** vĂ  **cáº£ báº£n ghi tá»•ng 'HTC'**. BĂªn gá»i pháº£i tá»± lá»c:
        //     job KPI (`DMS40_ChotKPIServices.cs:51`) quáº£ tháº­t cĂ³ `if (Equals(strNetworkID, "HTC")) â€¦` â€” **lá»c á»Ÿ
        //     phĂ­a client**, nghÄ©a lĂ  client nĂ o quĂªn thĂ¬ **nhĂ¢n Ä‘Ă´i sá»‘ liá»‡u**. Port tráº£ cáº£ hai bá»™ + cá».
        // â ï¸ `string strCount = "12346560000";` â€” biáº¿n **khĂ´ng dĂ¹ng á»Ÿ Ä‘Ă¢u cáº£** (hai dĂ²ng phĂ¢n trang ngay dÆ°á»›i bá»‹
        //   comment). Má»™t háº±ng sá»‘ vĂ´ nghÄ©a cĂ²n sĂ³t láº¡i sau khi bá» phĂ¢n trang.
        // â ï¸ `StringUtils.Replace(@"â€¦")` gá»i vá»›i **Ä‘Ăºng má»™t tham sá»‘**, **khĂ´ng** cĂ³ cáº·p thay tháº¿ nĂ o â‡’ vĂ´ nghÄ©a,
        //   dáº¥u váº¿t cáº¯t dĂ¡n tá»« hĂ m cĂ³ cá» `zzzz`. â ï¸ `select t.*` â‡’ há»£p Ä‘á»“ng API **khĂ´ng xĂ¡c Ä‘á»‹nh**.
        // đŸ“Œ Â§12: MiniHTC chÆ°a cĂ³ báº£ng máº¡ng lÆ°á»›i â‡’ thĂªm entity `NetworkMst` + `CREATE TABLE IF NOT EXISTS`,
        //   cá»™t láº¥y theo script khá»Ÿi táº¡o tháº­t (`Refs/Migrate/â€¦InitDB.VC079.Main.sql:226`).
        app.MapGet("/api/networkmsts", async (AppDbContext db, ITenantContext t,
            string? networkId, string? dealerCode, bool? activeOnly, bool? excludeHtc) =>
        {
            var key = (networkId ?? dealerCode ?? "").Trim();   // nguá»“n: má»™t tham sá»‘, tĂªn lĂ  DealerCode
            var q0 = db.NetworkMsts.Where(x => x.OrgId == t.OrgId);
            if (key.Length > 0) q0 = q0.Where(x => x.NetworkID == key);

            var all = await q0.OrderBy(x => x.NetworkID).AsNoTracking().ToListAsync();
            var inactive = all.Count(x => x.FlagActive != "1");
            var htcRows = all.Count(x => x.NetworkID == "HTC");
            var rows = all
                .Where(x => activeOnly != true || x.FlagActive == "1")
                .Where(x => excludeHtc != true || x.NetworkID != "HTC")
                .ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                paramNamedDealerCodeButFiltersNetworkId = "nguon: (@strDealerCode = rong or t.NetworkID = @strDealerCode)",
                emptyGuardWrittenCorrectlyHere = "= rong (dung) â€” khac SoBaoHanhOnline dung is-null (chet, xem #565)",
                sourceDoesNotFilterFlagActive = true,
                sourceDoesNotExcludeHtc = true,
                inactiveRowsIncludedBySource = inactive,
                htcRowsIncludedBySource = htcRows,
                otherReadersFilterBoth = "BizCarSv.AssignmentOfWork.cs:4553 â€” where t.FlagActive = 1 and t.NetworkID not in (HTC)",
                clientSideFilteringRequired = "job DMS40_ChotKPIServices tu bo qua HTC o phia client => client nao quen thi nhan doi so lieu",
                unusedConstantInSource = "string strCount = 12346560000 â€” khong dung o dau",
                pointlessStringReplace = "StringUtils.Replace(@sql) goi voi dung mot tham so, khong cap thay the nao",
                selectStarContract = "nguon select t.* â€” hop dong API khong xac dinh",
                threeWebMethodsOneBiz = new[] { "CarService_GetNetworkID (FOS)", "CarService_GetNetworkID_ForDesk (SessionId)", "WSCarSvTab" },
            });
        }).RequireAuthorization();


        // #Round161: 1:1 error codes & guards CmCt_Mst_Network (Error.CarSv.cs:198-236)
        app.MapGet("/api/networkmsts/{networkId}", async (string networkId, AppDbContext db, ITenantContext t) =>
        {
            var nid = (networkId ?? "").Trim();
            var row = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.NetworkID == nid);
            if (row is null && long.TryParse(nid, out var idVal))
                row = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == idVal);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.CmCt_Mst_Network_CheckDB_NetworkNotFound", networkId = nid });
            return Results.Ok(new
            {
                row.Id, row.NetworkID, row.NetworkName, row.GroupNetworkID, row.CoreAddr,
                row.PingAddr, row.XSysAddr, row.WSUrlAddr, row.DBUrlAddr, row.WAUrlAddr,
                row.FlagActive, row.LogLUDTimeUTC, row.LogLUBy, row.CreatedDate, row.CreatedBy,
                row.LogLUDateTime, row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/networkmsts", async (NetworkMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var nid = (dto.NetworkID ?? "").Trim();
            if (string.IsNullOrWhiteSpace(nid))
                return Results.BadRequest(new { error = "ErrCarSv.CmCt_Mst_Network_Create_InvalidNetworkID", message = "NetworkID báº¯t buá»™c." });
            var name = (dto.NetworkName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name))
                return Results.BadRequest(new { error = "ErrCarSv.CmCt_Mst_Network_Create_InvalidNetworkName", message = "NetworkName báº¯t buá»™c." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrCarSv.CmCt_Mst_Network_CheckDB_FlagActiveNotMatched", message = "FlagActive chá»‰ nháº­n 0/1." });

            var existing = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.NetworkID == nid);
            if (existing is not null)
                return Results.Conflict(new { error = "ErrCarSv.CmCt_Mst_Network_CheckDB_NetworkExist", message = $"NetworkID {nid} Ä‘Ă£ tá»“n táº¡i." });

            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = new NetworkMst
            {
                OrgId = t.OrgId,
                NetworkID = nid,
                NetworkName = name,
                GroupNetworkID = dto.GroupNetworkID,
                CoreAddr = dto.CoreAddr,
                PingAddr = dto.PingAddr,
                XSysAddr = dto.XSysAddr,
                WSUrlAddr = dto.WSUrlAddr,
                DBUrlAddr = dto.DBUrlAddr,
                WAUrlAddr = dto.WAUrlAddr,
                FlagActive = fa,
                CreatedDate = dto.CreatedDate ?? now,
                CreatedBy = dto.CreatedBy ?? actor,
                LogLUDateTime = dto.LogLUDateTime ?? now,
                LogLUBy = dto.LogLUBy ?? actor,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.NetworkMsts.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.NetworkID, row.NetworkName, row.GroupNetworkID, row.CoreAddr,
                row.PingAddr, row.XSysAddr, row.WSUrlAddr, row.DBUrlAddr, row.WAUrlAddr,
                row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy,
                row.CreatedAt, row.UpdatedAt, isNew = true
            });
        }).RequireAuthorization();


        app.MapPut("/api/networkmsts/{networkId}", async (string networkId, NetworkMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var nid = (networkId ?? "").Trim();
            var row = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.NetworkID == nid);
            if (row is null && long.TryParse(nid, out var idVal))
                row = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == idVal);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.CmCt_Mst_Network_CheckDB_NetworkNotFound", networkId = nid });

            var name = (dto.NetworkName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name))
                return Results.BadRequest(new { error = "ErrCarSv.CmCt_Mst_Network_Update_InvalidNetworkName", message = "NetworkName báº¯t buá»™c." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrCarSv.CmCt_Mst_Network_CheckDB_FlagActiveNotMatched", message = "FlagActive chá»‰ nháº­n 0/1." });

            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            row.NetworkName = name;
            if (dto.GroupNetworkID is not null) row.GroupNetworkID = dto.GroupNetworkID;
            if (dto.CoreAddr is not null) row.CoreAddr = dto.CoreAddr;
            if (dto.PingAddr is not null) row.PingAddr = dto.PingAddr;
            if (dto.XSysAddr is not null) row.XSysAddr = dto.XSysAddr;
            if (dto.WSUrlAddr is not null) row.WSUrlAddr = dto.WSUrlAddr;
            if (dto.DBUrlAddr is not null) row.DBUrlAddr = dto.DBUrlAddr;
            if (dto.WAUrlAddr is not null) row.WAUrlAddr = dto.WAUrlAddr;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive.Trim();
            row.LogLUDateTime = now;
            row.LogLUBy = actor;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.NetworkID, row.NetworkName, row.GroupNetworkID, row.CoreAddr,
                row.PingAddr, row.XSysAddr, row.WSUrlAddr, row.DBUrlAddr, row.WAUrlAddr,
                row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy,
                row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/networkmsts/{networkId}/toggle", async (string networkId, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var nid = (networkId ?? "").Trim();
            var row = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.NetworkID == nid);
            if (row is null && long.TryParse(nid, out var idVal))
                row = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == idVal);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.CmCt_Mst_Network_CheckDB_NetworkNotFound", networkId = nid });

            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now;
            row.LogLUBy = actor;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.NetworkID, row.FlagActive,
                row.LogLUDateTime, row.LogLUBy, row.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapDelete("/api/networkmsts/{networkId}", async (string networkId, AppDbContext db, ITenantContext t) =>
        {
            var nid = (networkId ?? "").Trim();
            var row = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.NetworkID == nid);
            if (row is null && long.TryParse(nid, out var idVal))
                row = await db.NetworkMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == idVal);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.CmCt_Mst_Network_CheckDB_NetworkNotFound", networkId = nid });

            db.NetworkMsts.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = nid });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #565 Sá»” Báº¢O HĂ€NH ONLINE (`SoBaoHanhOnline_GetSerRoService`) â€” SINH ÄĂ”I Cá»¦A #564 =====
        // Nguá»“n: `BizCarSv.TVO.cs:3038`. **DIFF trÆ°á»›c, Ä‘á»c riĂªng sau** (luáº­t #414) â€” vĂ  diff cho tháº¥y hai hĂ m
        //   dĂ¹ng **chung má»™t khung**, khĂ¡c nhau á»Ÿ **tham sá»‘, danh sĂ¡ch tráº¡ng thĂ¡i, vĂ  danh sĂ¡ch cá»™t**.
        //
        // đŸ”´đŸ”´ **HAI Bá»˜ Lá»ŒC "TUá»² CHá»ŒN" THá»°C RA LĂ€ Báº®T BUá»˜C â€” GUARD VIáº¾T `is null` CHO THAM Sá» CHUá»–I**:
        //     `and (@strPlateNo **is null** or car.PlateNo = @strPlateNo)`
        //     `and (@strFrameNo **is null** or car.FrameNo = @strFrameNo)`
        //   Táº§ng WS/EzDAL truyá»n **chuá»—i rá»—ng** khi client bá» trá»‘ng, **khĂ´ng** truyá»n NULL â‡’ `'' is null` lĂ  **false**
        //   â‡’ rÆ¡i xuá»‘ng váº¿ `car.PlateNo = ''` â‡’ **khĂ´ng xe nĂ o khá»›p** â‡’ API tráº£ **rá»—ng cĂ¢m**, khĂ´ng lá»—i.
        //   â‡’ CĂ¹ng há» vá»›i #407 (`isnull(x,â€¦)` trĂªn giĂ¡ trá»‹ Ä‘Ă£ bá»‹ gĂ¡n `''`): **guard cháº¿t vĂ¬ sai kiá»ƒu rá»—ng**.
        //   đŸ“Œ Port coi **rá»—ng = khĂ´ng lá»c** (Ă½ Ä‘á»‹nh rĂµ rĂ ng cá»§a tĂ¡c giáº£) vĂ  tráº£ cá» `optionalFiltersAreEffectivelyRequired`.
        // đŸ”´ **DANH SĂCH TRáº NG THĂI KHĂC Háº²N Báº¢N #564 â€” VĂ€ á» ÄĂ‚Y `PAID` CĂ“ Máº¶T**:
        //     báº£n nĂ y: `and ro.Status in ('RPRD', 'PAID', 'FNS')` (Ä‘áº·t ngay á»Ÿ `_Draft_01`)
        //     báº£n #564: `in ('CRE','PRT','HRO','INGA','RPRD','CEND','FNS')` â€” **thiáº¿u `PAID`** (nhĂ¡nh bá»‹ comment).
        //   â‡’ CĂ¹ng má»™t há»‡, cĂ¹ng má»™t tĂ¡c giáº£: API sá»• báº£o hĂ nh **tháº¥y** xe Ä‘Ă£ thanh toĂ¡n, API tráº¡ng thĂ¡i xe **khĂ´ng**.
        //     Chá»©ng minh viá»‡c thiáº¿u `PAID` á»Ÿ #564 lĂ  **sĂ³t**, khĂ´ng pháº£i quy Æ°á»›c chung.
        // đŸ”´ **Bá» Háº²N ÄIá»€U KIá»†N LOáº I BĂO GIĂ PDI**: báº£n #564 cĂ³ `isnull(ro.DlrPDIReqNo,'') = ''`, báº£n nĂ y **khĂ´ng**
        //   â‡’ sá»• báº£o hĂ nh online **cĂ³ tĂ­nh cáº£ lá»‡nh PDI**. KhĂ¡c biá»‡t nghiá»‡p vá»¥ tháº­t, khĂ´ng pháº£i sao chĂ©p lá»—i.
        // âª **Ă‚m tĂ­nh Ä‘Ă¡ng ghi**: báº£n nĂ y **KHĂ”NG** cĂ³ `left join TVO_Ser_RO_RollbackStatus tvo_ro` â€” tá»©c **khĂ´ng**
        //   dĂ­nh lá»—i tĂ­ch Äá»-cĂ¡c cá»§a #561/#564. CĂ¹ng má»™t khung, chá»— cĂ³ chá»— khĂ´ng: lá»—i kia lĂ  **chĂ©p tay**, khĂ´ng pháº£i
        //   khuĂ´n máº«u chung. NhÆ°ng nhĂ¡nh `union all` vá»›i báº£ng thu há»“i **váº«n cĂ²n**, trong khi hai cá»™t `DeletionTime` vĂ 
        //   `DeletionStatus` **Ä‘á»u bá»‹ comment** â‡’ đŸ”´ dĂ²ng "Ä‘Ă£ thu há»“i" **láº«n vĂ o nhÆ° dĂ²ng thÆ°á»ng**, client **khĂ´ng cĂ³
        //   cĂ¡ch nĂ o phĂ¢n biá»‡t**. #564 thĂ¬ loáº¡i chĂºng Ä‘i; báº£n nĂ y thĂ¬ **trá»™n láº«n**. Hai cĂ¡ch há»ng, hai chiá»u ngÆ°á»£c nhau.
        // đŸ”´ `Convert(nvarchar, md.DealerName, **50**) DealerName` â€” láº¡i lĂ  báº«y **style â‰  Ä‘á»™ dĂ i** (#561): viáº¿t 50
        //   nhÆ°ng **váº«n cáº¯t 30**. TĂªn Ä‘áº¡i lĂ½ dĂ i hÆ¡n 30 kĂ½ tá»± bá»‹ cá»¥t.
        // â ï¸ CĂ¢u cuá»‘i **bá»** Ä‘iá»u kiá»‡n tráº¡ng thĂ¡i (Ä‘Ă£ lá»c á»Ÿ `_Draft_01`) â€” há»£p lĂ½; nhÆ°ng **khĂ´ng cĂ¢u nĂ o drop báº£ng táº¡m**
        //   (báº£n #564 cĂ³ ba lá»‡nh `drop table`). â ï¸ Hai cĂ¢u `select` phá»¥ (phá»¥ tĂ¹ng, dá»‹ch vá»¥) **thiáº¿u dáº¥u `;`** káº¿t cĂ¢u.
        // đŸ“Œ Káº¿t quáº£ gá»“m **BA báº£ng**: Ä‘áº§u xe/lá»‡nh, rá»“i **phá»¥ tĂ¹ng theo ROID**, rá»“i **dá»‹ch vá»¥ theo ROID** â€”
        //   cáº£ hai Ä‘á»u `inner join` sang danh má»¥c (`Ser_MST_Part`, `Ser_MST_Service`) â‡’ mĂ£ khĂ´ng cĂ³ trong danh má»¥c thĂ¬
        //   **dĂ²ng biáº¿n máº¥t** (#410). Port Ä‘áº¿m `droppedByCatalogJoin` cho tá»«ng nhĂ³m.
        app.MapGet("/api/warranty-online/ro-service", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? count, string? plateNo, string? frameNo) =>
        {
            var f = (fromDate ?? DateTime.Today).Date;
            var toRaw = (toDate ?? DateTime.Today);
            var toEx = toRaw.Date == toRaw ? toRaw.AddDays(1) : toRaw;   // #415
            var take = count is > 0 ? count!.Value : 50;
            // #1215 SUA BUG THAT: cung ho #1213/#1214 â€” RepairOrder.Status luu chuoi tieng Anh, khong phai ma nguon tho.
            var STATUSES = new[] { "Repaired", "Paid", "Finished" };

            var q0 = db.RepairOrders.Where(r => r.OrgId == t.OrgId
                && STATUSES.Contains(r.Status)
                && r.LogLUDateTime != null && r.LogLUDateTime >= f && r.LogLUDateTime < toEx);
            // Rá»—ng = KHĂ”NG lá»c (nguá»“n viáº¿t `is null` nĂªn rá»—ng láº¡i thĂ nh lá»c báº±ng rá»—ng â‡’ tráº£ rá»—ng cĂ¢m).
            if (!string.IsNullOrWhiteSpace(plateNo)) q0 = q0.Where(x => x.LicensePlate == plateNo!.Trim());
            if (!string.IsNullOrWhiteSpace(frameNo)) q0 = q0.Where(x => x.Vin == frameNo!.Trim());

            var rows = await q0.OrderBy(x => x.LogLUDateTime).Take(take).AsNoTracking().ToListAsync();
            var roIds = rows.Select(r => r.Id).ToList();
            var vins = rows.Select(r => r.Vin).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var dealerCodes = rows.Select(r => r.DealerCode).Where(x => x != null).Select(x => x!).Distinct().ToList();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId && vins.Contains(c.FrameNo)).AsNoTracking().ToListAsync();
            var modelCodes = cars.Select(c => c.ModelCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId && modelCodes.Contains(m.ModelCode)).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && dealerCodes.Contains(d.DealerCode)).AsNoTracking().ToListAsync();

            var partRows = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && roIds.Contains(p.RoId)).AsNoTracking().ToListAsync();
            var serRows = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId)).AsNoTracking().ToListAsync();
            var serCodes = serRows.Select(x => x.SerCode).Distinct().ToList();
            var serMst = await db.ServiceItemMsts.Where(m => m.OrgId == t.OrgId && serCodes.Contains(m.SerCode)).AsNoTracking().ToListAsync();

            // inner join sang danh muc => ma la thi DONG BIEN MAT (#410). Danh muc PHU TUNG chua co bang
            //   rieng trong MiniHTC (khong bia): lay ten tu chinh dong RO va bao ná»£ qua co partCatalogNotModelled.
            var droppedServicesByCatalogJoin = serRows.Count(x => !serMst.Any(m => m.SerCode == x.SerCode));

            var items = rows.Select(r =>
            {
                var car = r.Vin == null ? null : cars.FirstOrDefault(c => c.FrameNo == r.Vin);
                var mdl = car?.ModelCode == null ? null : models.FirstOrDefault(m => m.ModelCode == car.ModelCode);
                var d = r.DealerCode == null ? null : dealers.FirstOrDefault(z => z.DealerCode == r.DealerCode);
                return new
                {
                    roId = r.Id, plateNo = r.LicensePlate, vin = r.Vin,
                    modelName = mdl?.ModelName,
                    checkInDateTime = r.CheckInDate, actualDeliveryDateTime = r.ActualDeliveryDate,
                    r.Km, dealerName = d?.DealerName,        // KHĂ”NG cáº¯t 30 nhÆ° nguá»“n
                    parts = partRows.Where(p => p.RoId == r.Id)
                        .Select(p => new { p.PartCode, vieName = p.PartName })
                        .ToList(),
                    services = serRows.Where(x => x.RoId == r.Id)
                        .Where(x => serMst.Any(m => m.SerCode == x.SerCode))
                        .Select(x => new { x.SerCode, serName = serMst.First(m => m.SerCode == x.SerCode).SerName })
                        .ToList(),
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                optionalFiltersAreEffectivelyRequired = "nguon: (@strPlateNo is null or ...) â€” WS truyen chuoi RONG chu khong NULL => rong se loc bang rong => tra RONG CAM",
                plateNoApplied = !string.IsNullOrWhiteSpace(plateNo),
                frameNoApplied = !string.IsNullOrWhiteSpace(frameNo),
                statusListDiffersFrom564 = "ban nay RPRD/PAID/FNS (CO PAID); #564 thieu PAID => viec thieu o #564 la SOT, khong phai quy uoc",
                pdiNotExcludedHere = "ban nay BO dieu kien isnull(ro.DlrPDIReqNo, rong)=rong => so bao hanh tinh ca lenh PDI",
                noCartesianJoinHere = "ban nay KHONG co left join tvo_ro => loi tich de-cac o #561/#564 la CHEP TAY",
                rollbackRowsIndistinguishable = "union all van con nhung hai cot DeletionTime/DeletionStatus deu bi comment => dong da thu hoi lan vao nhu dong thuong",
                dealerNameTruncated = "Convert(nvarchar, md.DealerName, 50) â€” 50 la STYLE, van cat 30",
                partCatalogNotModelled = "MiniHTC chua co bang danh muc phu tung => khong do duoc so dong nguon lam roi qua inner join Ser_MST_Part",
                droppedServicesByCatalogJoin,
                tempTablesNeverDropped = "ban nay khong co lenh drop table nao (ban #564 co ba)",
                dateUpperBoundFixed = "nguon <= @strToDate; port dung < ngay ke tiep",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #564 API TVO TRáº NG THĂI XE ÄANG Sá»¬A (`HTCMobileTVO_GetSerRoService`) =====
        // Nguá»“n: `BizCarSv.TVO.cs:2650-2870`; WS LIVE `WSCarSvTab.asmx.cs:4963` gá»i **báº£n tráº§n** (khĂ´ng háº­u tá»‘).
        // ChĂº thĂ­ch nguá»“n: *"tráº£ vá» táº¥t cáº£ thĂ´ng tin bao gá»“m tráº¡ng thĂ¡i dá»‹ch vá»¥ cá»§a cĂ¡c xe Ä‘ang sá»­a chá»¯a vĂ  lá»‹ch sá»­"*.
        // Cáº¥u trĂºc **giá»‘ng há»‡t** #561: `union all` lá»‡nh trong ká»³ vá»›i báº£ng `TVO_Ser_RO_RollbackStatus` (bĂ¡o **xoĂ¡**
        //   cho mobile), rá»“i ba báº£ng táº¡m `_Draft_01` â†’ `_Draft` â†’ `_Filter`.
        //
        // đŸ”´đŸ”´ **CÆ  CHáº¾ BĂO XOĂ Tá»° HUá»¶**: nhĂ¡nh `union all` thĂªm cĂ¡c lá»‡nh **Ä‘Ă£ bá»‹ thu há»“i tráº¡ng thĂ¡i** vĂ o káº¿t quáº£
        //   (Ä‘á»ƒ mobile biáº¿t mĂ  xoĂ¡ khá»i mĂ¡y â€” cá»™t `DeletionStatus = '1'`). NhÆ°ng cĂ¢u tráº£ vá» láº¡i cĂ³:
        //     `left join Ser_RO ro on t.ROID = ro.ROID` â€¦ `where ro.Status in ('CRE','PRT','HRO','INGA','RPRD','CEND','FNS')`
        //   â‡’ Äiá»u kiá»‡n `where` Ä‘áº·t trĂªn **báº£ng LEFT** â‡’ **hoĂ¡ INNER** (luáº­t #414, cĂ¢u há»i thá»© ba). Lá»‡nh bá»‹ thu há»“i
        //     mĂ  tráº¡ng thĂ¡i hiá»‡n táº¡i **khĂ´ng náº±m trong báº£y mĂ£ Ä‘Ă³** (hoáº·c báº£n ghi Ä‘Ă£ máº¥t) thĂ¬ **rÆ¡i sáº¡ch** â€”
        //     tá»©c **Ä‘Ăºng nhá»¯ng dĂ²ng mĂ  nhĂ¡nh `union all` sinh ra Ä‘á»ƒ bĂ¡o xoĂ¡ láº¡i bá»‹ loáº¡i**. Cáº£ má»™t cÆ¡ cháº¿ **tá»± vĂ´ hiá»‡u**.
        //   đŸ“Œ Port: lá»c tráº¡ng thĂ¡i **chá»‰ Ă¡p cho dĂ²ng thÆ°á»ng**, dĂ²ng bĂ¡o xoĂ¡ **luĂ´n giá»¯**, vĂ  Ä‘áº¿m sá»‘ dĂ²ng mĂ  nguá»“n loáº¡i.
        // đŸ”´ **Láº¶P Láº I Y Há»†T Lá»–I TĂCH Äá»€-CĂC Cá»¦A #561**: `left join TVO_Ser_RO_RollbackStatus tvo_ro **on t.ROID = ro.ROID**`
        //   â€” váº¿ `on` **khĂ´ng nháº¯c `tvo_ro`**. Hai hĂ m khĂ¡c nhau, **cĂ¹ng má»™t dĂ²ng sai**: chĂ©p qua chĂ©p láº¡i.
        // đŸ”´ **HAI Cá»˜T TRĂ™NG TĂN `RONo` TRONG CĂ™NG Má»˜T `SELECT`**:
        //     `Convert(nvarchar, ro.RONo, 30) **RONo**` â€¦ vĂ  â€¦ `Convert(nvarchar, 'BG-'+ro.RONo, 30) **RONo**`
        //   â‡’ ADO.NET tá»± Ä‘á»•i tĂªn cá»™t thá»© hai thĂ nh `RONo1`. Client Ä‘á»c `"RONo"` nháº­n **sá»‘ tráº§n**, cĂ²n báº£n cĂ³ tiá»n tá»‘
        //     `BG-` náº±m á»Ÿ cá»™t **tĂªn khĂ¡c háº³n tĂ i liá»‡u**. Port tráº£ **hai tĂªn rĂµ rĂ ng** (`roNo` vĂ  `roNoDisplay`).
        // đŸ”´ **TRáº NG THĂI `PAID` BIáº¾N Máº¤T**: nhĂ¡nh `--when ro.Status in ('PAID') then N'Thanh toĂ¡n xong'` bá»‹ comment,
        //   kĂ¨m chĂº thĂ­ch *"Issue 981: thĂªm tráº¡ng thĂ¡i thanh toĂ¡n xong"* â€” vĂ  `where` cÅ©ng **khĂ´ng** liá»‡t kĂª `PAID`.
        //   â‡’ Xe **Ä‘Ă£ thanh toĂ¡n nhÆ°ng chÆ°a giao** hoĂ n toĂ n **khĂ´ng xuáº¥t hiá»‡n** trĂªn á»©ng dá»¥ng. ÄĂ¢y lĂ  **ná»£ chÆ°a lĂ m**
        //     ghi tháº³ng trong code, khĂ´ng pháº£i lá»—i gĂµ. Port giá»¯ 1:1 + cá» `paidStatusMissingIssue981`.
        // đŸ”´ `Convert(nvarchar, â€¦, 30)` kháº¯p nÆ¡i â‡’ cáº¯t 30 kĂ½ tá»± (báº«y **style â‰  Ä‘á»™ dĂ i**, #561). RiĂªng
        //   `Left(Convert(ngĂ y,120),19)` Ä‘Ăºng. `CusRequest` bá»‹ cáº¯t 30 lĂ  máº¥t ná»™i dung yĂªu cáº§u cá»§a khĂ¡ch.
        // đŸ”´ `ro.LogLUDateTime <= @strToDate` máº¥t trá»n ngĂ y cuá»‘i (#415) â‡’ port dĂ¹ng `<` ngĂ y káº¿ tiáº¿p.
        // âª Ă‚m tĂ­nh: `isnull(ro.DlrPDIReqNo, '') = ''` loáº¡i bĂ¡o giĂ¡ PDI â€” **cá»‘ Ă½**, cĂ³ chĂº thĂ­ch *"KhĂ´ng láº¥y BG PDI"*.
        // âª Ă‚m tĂ­nh: `left join Ser_MST_Model md` á»Ÿ `_Draft_01` **khĂ´ng chá»n cá»™t nĂ o, khĂ´ng Ä‘iá»u kiá»‡n nĂ o** â€” join
        //   thá»«a, nhÆ°ng `select distinct` cháº·n ná»Ÿ dĂ²ng nĂªn **vĂ´ háº¡i**; khĂ¡c háº³n `tvo_ro` á»Ÿ cĂ¢u cuá»‘i (khĂ´ng distinct).
        app.MapGet("/api/tvo/ro-service-status", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? count) =>
        {
            var f = (fromDate ?? DateTime.Today).Date;
            var toRaw = (toDate ?? DateTime.Today);
            var toEx = toRaw.Date == toRaw ? toRaw.AddDays(1) : toRaw;   // #415
            var take = count is > 0 ? count!.Value : 50;

            // #1213 SUA BUG THAT: mang nay truoc day dung MA NGUON THO ("CRE"/"PRT"/.../"FNS") de loc truc tiep
            // RepairOrder.Status, nhung cot do luu CHUOI TIENG ANH ("HasRO"/"InGarage"/...â€” xem `_roFlow` va
            // `roStatusSourceCodes` khai o cum "Lenh sua chua RO" phia duoi file) => STATUSES.Contains(r.Status)
            // KHONG BAO GIO dung, moi RO deu bi loai (droppedByStatusFilter = tong so, rows luon RONG).
            var STATUSES = new[] { "Created", "PrintedQuote", "HasRO", "InGarage", "Repaired", "CheckEnd", "Finished" };

            // _Draft_01: lá»‡nh sá»­a trong ká»³, Bá» bĂ¡o giĂ¡ PDI (Ä‘Ăºng nguá»“n).
            var pool = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId
                            && (r.DlrPDIReqNo == null || r.DlrPDIReqNo == "")
                            && r.LogLUDateTime != null && r.LogLUDateTime >= f && r.LogLUDateTime < toEx)
                .OrderBy(r => r.LogLUDateTime)
                .AsNoTracking().ToListAsync();

            // Nguá»“n: where ro.Status in (...) tren bang LEFT => hoa INNER, an ca dong bao xoa.
            var droppedByStatusFilter = pool.Count(r => !STATUSES.Contains(r.Status));
            var rows = pool.Where(r => STATUSES.Contains(r.Status)).Take(take).ToList();

            var vins = rows.Select(r => r.Vin).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var cusIds = rows.Select(r => r.CusID).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId && vins.Contains(c.FrameNo)).AsNoTracking().ToListAsync();
            var cus = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && cusIds.Contains(c.CusCode)).AsNoTracking().ToListAsync();
            var modelCodes = cars.Select(c => c.ModelCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId && modelCodes.Contains(m.ModelCode)).AsNoTracking().ToListAsync();

            // #1213: cung sua nhu STATUSES o tren â€” so theo chuoi Mini luu, khong phai ma nguon tho.
            string StatusName(string st) => st switch
            {
                "Created" or "PrintedQuote" or "HasRO" => "Chá» sá»­a",
                "InGarage" => "Äang sá»­a",
                "Repaired" => "Sá»­a xong",
                "CheckEnd" => "Kiá»ƒm tra cuá»‘i cĂ¹ng",
                "Finished" => "ÄĂ£ giao xe",
                _ => "KhĂ´ng xĂ¡c Ä‘á»‹nh",     // Paid/Rejected/Wait4Part/HasPart/NotResponding â€” nhĂ¡nh bá»‹ comment á»Ÿ nguá»“n
            };

            var items = rows.Select(r =>
            {
                var car = r.Vin == null ? null : cars.FirstOrDefault(c => c.FrameNo == r.Vin);
                var c = r.CusID == null ? null : cus.FirstOrDefault(z => z.CusCode == r.CusID);
                var mdl = car?.ModelCode == null ? null : models.FirstOrDefault(m => m.ModelCode == car.ModelCode);
                return new
                {
                    cusId = r.CusID, roId = r.Id,
                    roNo = r.RONo,                    // nguá»“n: cá»™t "RONo" sá»‘ tráº§n
                    roNoDisplay = "BG-" + r.RONo,     // nguá»“n: cá»™t THá»¨ HAI cÅ©ng tĂªn RONo => ADO.NET Ä‘á»•i thĂ nh RONo1
                    customerCode = c?.CusCode, customerName = c?.CusName,   // KHĂ”NG cáº¯t 30
                    customerMobile = c?.Mobile, customerIDCardNo = c?.IDCardNo,
                    r.CarID, plateNo = r.LicensePlate, vin = r.Vin,
                    tradeMarkCode = car?.TradeMark, modelCode = car?.ModelCode, modelName = mdl?.ModelName,
                    checkInDateTime = r.CheckInDate, actualDeliveryDateTime = r.ActualDeliveryDate,
                    planedDeliveryDateTime = r.PlanedDeliveryDate,
                    statusCode = r.Status, statusName = StatusName(r.Status),
                    r.CusRequest,                     // KHĂ”NG cáº¯t 30 â€” nguá»“n cáº¯t máº¥t ná»™i dung yĂªu cáº§u
                    r.DealerCode, r.Km, creatorCode = r.Creator,
                    deletionTime = (DateTime?)null, deletionStatus = "0",
                    createDateTime = r.CreatedAt, r.LogLUDateTime, r.FlagPause,
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                deletionMechanismSelfDefeating = "union all them dong bao xoa, roi where ro.Status in (...) tren bang LEFT hoa INNER => chinh nhung dong do bi loai",
                droppedByStatusFilter,
                statusWhitelist = STATUSES,
                paidStatusMissingIssue981 = "nhanh case PAID bi comment VA where cung khong liet ke PAID => xe da thanh toan chua giao bien mat",
                duplicateColumnNameRONo = "hai cot cung ten RONo trong mot SELECT (so tran va 'BG-'+RONo) => ADO.NET doi ten cot thu hai thanh RONo1",
                cartesianJoinRepeatedFrom561 = "left join TVO_Ser_RO_RollbackStatus tvo_ro ON t.ROID = ro.ROID â€” ve on khong nhac tvo_ro (giong het #561)",
                sourceTruncatesStringsAt30 = "Convert(nvarchar, x, 30) â€” ke ca CusRequest",
                dateUpperBoundFixed = "nguon <= @strToDate; port dung < ngay ke tiep",
                pdiExcludedOnPurpose = "isnull(ro.DlrPDIReqNo, rong) = rong â€” co chu thich Khong lay BG PDI",
                rollbackRowsNotModelled = "TVO_Ser_RO_RollbackStatus chua co trong MiniHTC => deletionStatus=0",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #563 API TVO Láº¤Y Lá»CH Háº¸N (`HTCMobileTVO_GetSer_App`) â€” **SĂU Bá»˜ Lá»ŒC Bá» COMMENT Sáº CH** =====
        // Nguá»“n: `BizCarSv.TVO.cs:888-1080`. WS LIVE: `WSCarSvTab.asmx.cs:4812` gá»i **báº£n tráº§n** (khĂ´ng háº­u tá»‘)
        //   â€” ngÆ°á»£c vá»›i #562, nĂªn **pháº£i trace tá»«ng hĂ m**, khĂ´ng suy tá»« hĂ m hĂ ng xĂ³m.
        //
        // đŸ”´đŸ”´ **TOĂ€N Bá»˜ SĂU Bá»˜ Lá»ŒC Äá»€U CHáº¾T** â€” khĂ´ng chá»‰ cá» `zzzz` trong SQL trÆ¡ láº¡i thĂ nh chĂº thĂ­ch, mĂ  **cáº£
        //   pháº§n khai bĂ¡o láº«n lá»i gá»i `StringUtils.Replace` cÅ©ng bá»‹ comment**:
        //     `//string zzzzClauseWhere_strDealerCodeList = BuildClauseConditionList("and", "ro.DealerCode", â€¦);`
        //     `//string zzzzClauseWhere_strStatusList â€¦` Â· `//â€¦ strPlateNoParttern â€¦` Â· `//â€¦ CusName â€¦`
        //     `//â€¦ AppDateTime â€¦` Â· `//â€¦ Creator â€¦` Â· vĂ  cáº£ khá»‘i `//strSqlGetData = StringUtils.Replace(â€¦)`.
        //   â‡’ API **khĂ´ng lá»c Ä‘áº¡i lĂ½, khĂ´ng lá»c tráº¡ng thĂ¡i, khĂ´ng lá»c biá»ƒn sá»‘, khĂ´ng lá»c tĂªn khĂ¡ch, khĂ´ng lá»c
        //     ngĂ y háº¹n, khĂ´ng lá»c ngÆ°á»i táº¡o**. á»¨ng dá»¥ng mobile gá»­i tham sá»‘ lĂªn thĂ¬ bá»‹ **bá» háº¿t**, vĂ  dá»¯ liá»‡u tráº£ vá»
        //     lĂ  cá»§a **toĂ n há»‡ thá»‘ng** chá»© khĂ´ng riĂªng Ä‘áº¡i lĂ½ gá»i. ÄĂ¢y lĂ  má»©c náº·ng nháº¥t cá»§a há» lá»—i "cá» search DEAD":
        //     á»Ÿ #410 tham sá»‘ cháº¿t vĂ¬ **thiáº¿u toĂ¡n tá»­**; á»Ÿ Ä‘Ă¢y cháº¿t vĂ¬ **cáº£ hĂ ng lá»‡nh bá»‹ comment**.
        //   đŸ“Œ Port **Ă¡p tháº­t** cĂ¡c bá»™ lá»c Ä‘Ă³ (client Ä‘Ă£ gá»­i lĂªn thĂ¬ pháº£i cĂ³ tĂ¡c dá»¥ng) vĂ  tráº£ cá» nĂ³i rĂµ nguá»“n khĂ´ng Ă¡p.
        // đŸ”´ Äiá»u kiá»‡n **duy nháº¥t cĂ²n sá»‘ng** vá» tráº¡ng thĂ¡i lĂ  háº±ng cá»©ng `and ro.AppStatus in ('2')` â‡’ chá»‰ lá»‹ch
        //   **XĂ¡c nháº­n**. Bá»™ lá»c tráº¡ng thĂ¡i do ngÆ°á»i dĂ¹ng chá»n (`strStatusList`) náº±m trong nhĂ³m bá»‹ comment â‡’ dĂ¹
        //   mobile xin tráº¡ng thĂ¡i khĂ¡c cÅ©ng **khĂ´ng bao giá» nháº­n Ä‘Æ°á»£c**.
        // âª Kiá»ƒm tra Ă¢m tĂ­nh: `case ro.AppStatus when '2' then N'XĂ¡c nháº­n' end` cĂ³ ba nhĂ¡nh khĂ¡c bá»‹ comment â‡’
        //   `StatusName` sáº½ **NULL** vá»›i má»i mĂ£ khĂ¡c. VĂ¬ Ä‘Ă£ lá»c cá»©ng `in ('2')` nĂªn **hiá»‡n khĂ´ng lá»™** â€” nhÆ°ng náº¿u
        //   ai Ä‘Ă³ bá» dĂ²ng lá»c cá»©ng Ä‘á»ƒ "má»Ÿ rá»™ng tráº¡ng thĂ¡i" thĂ¬ cá»™t tĂªn tráº¡ng thĂ¡i **tráº¯ng cĂ¢m**. Ghi láº¡i lĂ m mĂ¬n.
        // đŸ”´ **HAI `left join` VĂ€O CĂ™NG Má»˜T Báº¢NG `sys_user`, Ná»I KHĂC Sá» Cá»˜T**:
        //     `left join sys_user u on ro.creator = u.Usercode **and ro.dealercode = u.dealercode**`
        //     `left join Sys_User suser on ro.CVDVCode = suser.UserCode`   â† **thiáº¿u váº¿ Ä‘áº¡i lĂ½**
        //   â‡’ MĂ£ ngÆ°á»i dĂ¹ng trĂ¹ng nhau giá»¯a hai Ä‘áº¡i lĂ½ lĂ  `suser` **ná»Ÿ dĂ²ng**: má»™t lá»‹ch háº¹n ra nhiá»u dĂ²ng.
        //   CĂ¹ng má»™t báº£ng, cĂ¹ng má»™t cĂ¢u, má»™t chá»— nhá»› ná»‘i Ä‘áº¡i lĂ½, má»™t chá»— quĂªn â€” dáº¥u hiá»‡u chĂ©p tay.
        // đŸ”´ `inner join ser_mst_TradeMark tm on car.TradeMarkCode = tm.TradeMarkCode **and ro.DealerCode = tm.DealerCode**`
        //   â€” ná»‘i **INNER** sang **danh má»¥c hĂ£ng xe** kĂ¨m rĂ ng buá»™c Ä‘áº¡i lĂ½ â‡’ Ä‘áº¡i lĂ½ nĂ o chÆ°a khai hĂ£ng Ä‘Ă³ thĂ¬
        //   **má»i lá»‹ch háº¹n cá»§a xe hĂ£ng Ä‘Ă³ biáº¿n máº¥t** (#410: máº¥t dá»¯ liá»‡u lĂºc Äá»ŒC). Port Ä‘áº¿m `droppedByTradeMarkJoin`.
        // đŸ”´ `Convert(nvarchar, cus.CusName, 30)` â€¦ â€” láº¡i lĂ  báº«y **style â‰  Ä‘á»™ dĂ i** (#561): tĂªn khĂ¡ch, tĂªn CVDV
        //   **bá»‹ cáº¯t cĂ²n 30 kĂ½ tá»±**. Port tráº£ **nguyĂªn vÄƒn**.
        // đŸ”´ `ro.LogLUDateTime <= @strToDate` máº¥t trá»n ngĂ y cuá»‘i (#415) â‡’ port dĂ¹ng **< ngĂ y káº¿ tiáº¿p**.
        // â ï¸ `identity(bigint,0,1)` trĂªn `select â€¦ into` **khĂ´ng cĂ³ `order by`** â‡’ sá»‘ thá»© tá»± (vĂ  do Ä‘Ă³ **trang**)
        //   khĂ´ng á»•n Ä‘á»‹nh (#415). â ï¸ `nFilterRecordStart` Ä‘Ă³ng cá»©ng **0** â‡’ **khĂ´ng cĂ³ trang 2**.
        // â ï¸ `drop table #tmpro` nhÆ°ng **khĂ´ng drop** `#tbl_Ser_App_Filter` â€” sĂ³t dá»n dáº¹p trong chĂ­nh cĂ¢u SQL.
        // â ï¸ `left join Ser_Engineer se on tpro.CVDVCode = se.EngineerNo` â€” so **mĂ£ cá»‘ váº¥n dá»‹ch vá»¥** vá»›i **mĂ£ ká»¹
        //   thuáº­t viĂªn**: hai vai khĂ¡c nhau, chá»‰ khá»›p khi há»‡ dĂ¹ng chung má»™t dáº£i mĂ£. Giá»¯ 1:1 + cá».
        // đŸ“Œ MiniHTC: cá»™t tráº¡ng thĂ¡i lĂ  `ServiceAppointment.Status` (chĂ­nh lĂ  `AppStatus` chá»¯ sá»‘, xem #319);
        //   má»‘c thá»i gian dĂ¹ng `CreatedAt` vĂ¬ entity chÆ°a cĂ³ `LogLUDateTime` â€” ghi rĂµ, khĂ´ng láº·ng láº½ Ä‘á»•i trá»¥c.
        app.MapGet("/api/tvo/appointments/confirmed", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? count,
            string? dealerCode, string? statusList, string? plateNo, string? cusName, string? creator) =>
        {
            var f = (fromDate ?? DateTime.Today).Date;
            var toRaw = (toDate ?? DateTime.Today);
            var toEx = toRaw.Date == toRaw ? toRaw.AddDays(1) : toRaw;   // #415
            var take = count is > 0 ? count!.Value : 50;

            var q0 = db.ServiceAppointments.Where(x => x.OrgId == t.OrgId
                && x.CreatedAt >= f && x.CreatedAt < toEx);

            // Tráº¡ng thĂ¡i: nguá»“n Cá»¨NG in ('2'); bá»™ lá»c do ngÆ°á»i dĂ¹ng chá»n Ä‘Ă£ bá»‹ comment.
            // #1221: '2' la ma nguon tho cua "Confirmed" (xem appointmentStatusSourceCodes) - Mini luu ten trang thai.
            var statuses = (statusList ?? "").Split((char)124, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            if (statuses.Count > 0) q0 = q0.Where(x => statuses.Contains(x.AppStatus));
            else q0 = q0.Where(x => x.AppStatus == "Confirmed");

            // NÄƒm bá»™ lá»c cĂ²n láº¡i â€” nguá»“n KHĂ”NG Ă¡p (bá»‹ comment); port Ă¡p tháº­t.
            var revived = new List<string>();
            if (!string.IsNullOrWhiteSpace(dealerCode)) { q0 = q0.Where(x => x.DealerCode == dealerCode!.Trim()); revived.Add("dealerCode"); }
            if (!string.IsNullOrWhiteSpace(plateNo)) { var p = plateNo!.Trim().ToLower(); q0 = q0.Where(x => x.PlateNo != null && x.PlateNo.ToLower().Contains(p)); revived.Add("plateNo"); }
            if (!string.IsNullOrWhiteSpace(cusName)) { var c = cusName!.Trim().ToLower(); q0 = q0.Where(x => x.CusName != null && x.CusName.ToLower().Contains(c)); revived.Add("cusName"); }
            if (!string.IsNullOrWhiteSpace(creator)) { q0 = q0.Where(x => x.Creator == creator!.Trim()); revived.Add("creator"); }
            if (statuses.Count > 0) revived.Add("statusList");

            var myCount = await q0.CountAsync();
            var rows = await q0.OrderBy(x => x.AppFrom).ThenBy(x => x.Id).Take(take).AsNoTracking().ToListAsync();

            // inner join danh má»¥c hĂ£ng xe KĂˆM rĂ ng buá»™c Ä‘áº¡i lĂ½ â€” Ä‘áº¿m sá»‘ lá»‹ch nguá»“n sáº½ lĂ m rÆ¡i.
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var tradeMarks = cars.Where(c => c.TradeMark != null).Select(c => c.TradeMark!).Distinct().ToHashSet();
            var droppedByTradeMarkJoin = rows.Count(r =>
                r.Vin != null && cars.Any(c => c.FrameNo == r.Vin && (c.TradeMark == null || !tradeMarks.Contains(c.TradeMark))));

            var items = rows.Select(r =>
            {
                var car = r.Vin == null ? null : cars.FirstOrDefault(c => c.FrameNo == r.Vin);
                var mdl = car?.ModelCode == null ? null : models.FirstOrDefault(m => m.ModelCode == car.ModelCode);
                return new
                {
                    r.Id, r.AppNo, appAppNo = "AP-" + r.AppNo,
                    customerCode = r.CusID, customerName = r.CusName,   // KHĂ”NG cáº¯t 30 kĂ½ tá»±
                    customerMobile = r.Mobile, customerTel = r.CusTel,
                    r.PlateNo, vin = r.Vin, tradeMarkCode = car?.TradeMark,
                    modelCode = car?.ModelCode, modelName = mdl?.ModelName ?? r.ModelName,
                    r.DealerCode, r.CVDVCode,  r.Creator,
                    appStatus = r.AppStatus,
                    statusName = r.AppStatus == "2" ? "XĂ¡c nháº­n" : null,   // Ä‘Ăºng nguá»“n: nhĂ¡nh khĂ¡c bá»‹ comment
                    appFrom = r.AppFrom.ToString("yyyy-MM-dd HH:mm"),
                    appTo = r.AppTo.ToString("yyyy-MM-dd HH:mm"),
                    r.CusRequest, r.Note, r.QuoteNo, createDateTime = r.CreatedAt,
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, myCount, items,
                allSixFiltersCommentedOutInSource = new[] { "strDealerCodeList", "strStatusList", "strPlateNoParttern", "CusName", "AppDateTime", "Creator" },
                commentedAtDeclarationAndReplaceToo = "ca dong khai bao lan khoi StringUtils.Replace deu bi comment => tham so mobile gui len bi bo het, du lieu tra ve la TOAN HE",
                filtersRevivedByPort = revived,
                hardCodedStatusInSource = "and ro.AppStatus in ('2') â€” chi lich Xac nhan",
                statusNameOtherBranchesCommented = "case chi con nhanh '2'; bo dong loc cung thi StatusName trang cam",
                sysUserJoinedTwiceWithDifferentKeys = "u: Usercode+dealercode; suser: chi UserCode => trung ma giua hai dai ly se NO DONG",
                droppedByTradeMarkJoin,
                tradeMarkJoinIsInnerWithDealer = "inner join ser_mst_TradeMark on TradeMarkCode and ro.DealerCode = tm.DealerCode",
                sourceTruncatesStringsAt30 = "Convert(nvarchar, x, 30): 30 la STYLE, nvarchar mac dinh 30 ky tu",
                dateUpperBoundFixed = "nguon <= @strToDate; port dung < ngay ke tiep",
                pagingStartAlwaysZero = true,
                identityWithoutOrderBy = "identity() tren select into khong order by => so thu tu/trang khong on dinh",
                tempTableNotDropped = "#tbl_Ser_App_Filter khong duoc drop",
                engineerJoinedByCvdvCode = "left join Ser_Engineer on CVDVCode = EngineerNo â€” hai vai khac nhau",
                dateAxisSubstituted = "MiniHTC dung CreatedAt vi entity chua co LogLUDateTime",
            });
        }).RequireAuthorization();


        app.MapPost("/api/tvo/appointments", async (TvoAppCreateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // Thá»© tá»± vĂ  táº­p trÆ°á»ng báº¯t buá»™c láº¥y Ä‘Ăºng theo nguá»“n. ModelCode vĂ  CVDVCode **khĂ´ng** báº¯t buá»™c
            //   (hai guard Ä‘Ă³ bá»‹ comment trong nguá»“n) â‡’ khĂ´ng tá»± thĂªm.
            var req = new (string k, string? v)[]
            {
                ("CustomerName", dto.CustomerName), ("CustomerMobile", dto.CustomerMobile),
                ("CustomerAddress", dto.CustomerAddress), ("PlateNo", dto.PlateNo),
                ("TradeMarkCode", dto.TradeMarkCode), ("AppDateTime", dto.AppDateTime),
                ("AppTime", dto.AppTime), ("CusRequest", dto.CusRequest), ("DealerCode", dto.DealerCode),
            };
            foreach (var (k, v) in req)
                if (string.IsNullOrWhiteSpace(v)) return Results.BadRequest(new { error = "Thiáº¿u tham sá»‘ báº¯t buá»™c: " + k,
                    // mĂ£ lá»—i nguá»“n dáº¡ng `HTCMobileTVO_Ser_App_Create_Check_Invalid<TrÆ°á»ng>`
                    code = "HTCMobileTVO_Ser_App_Create_Check_Invalid" + k });

            var dealer = dto.DealerCode!.Trim().ToUpperInvariant();
            var plate = dto.PlateNo!.Trim().ToUpperInvariant();

            // Nguá»“n gá»i CheckExistDealerCode / CheckExistTradeMarkCode / CheckExistEngineerCode(náº¿u cĂ³ CVDV).
            // `HTCMobileTVO_Ser_App_Create_New20210423` (BizCarSv.TVO.cs:2018): CheckExistDealerCode(Flag.Active) â†’ CheckExistTradeMarkCode(TradeMarkCode,
            // DealerCode, Active) â†’ CheckExistEngineerCode(CVDV, DealerCode, Active) náº¿u cĂ³ CVDV. TrÆ°á»›c Ä‘Ă¢y chá»‰ kiá»ƒm Ä‘áº¡i lĂ½ Tá»’N Táº I (khĂ´ng kiá»ƒm Ä‘ang hoáº¡t Ä‘á»™ng),
            // bá» háº³n hai kiá»ƒm tra cĂ²n láº¡i.
            if (!await db.Dealers.AnyAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealer && d.FlagActive == "1"))
                return Results.BadRequest(new { error = "Äáº¡i lĂ½ khĂ´ng tá»“n táº¡i hoáº·c Ä‘Ă£ ngá»«ng hoáº¡t Ä‘á»™ng: " + dealer, code = "HTCMobileTVO_Ser_App_DealerCodeNotFound" });
            var tmCode = dto.TradeMarkCode!.Trim();
            if (!await db.ServiceTradeMarks.AnyAsync(m => m.OrgId == t.OrgId && m.TradeMarkCode == tmCode && m.DealerCode == dealer && m.FlagActive == "1"))
                return Results.BadRequest(new { error = "ThÆ°Æ¡ng hiá»‡u xe khĂ´ng tá»“n táº¡i: " + tmCode, code = "HTCMobileTVO_Ser_App_Create_Check_TradeMarkCode_NotFound" });

            var cvdv = (dto.CVDVCode ?? "").Trim();
            if (cvdv.Length > 0 && !await db.ServiceEngineers.AnyAsync(e => e.OrgId == t.OrgId && e.EngineerNo == cvdv && e.DealerCode == dealer && e.IsActive == "1"))
                return Results.BadRequest(new { error = "Cá»‘ váº¥n dá»‹ch vá»¥ khĂ´ng tá»“n táº¡i: " + cvdv, code = "HTCMobileTVO_Ser_App_CVDVNotFound" });

            // ---- (1) tra khĂ¡ch + xe THEO BIá»‚N Sá» (xe cĂ²n hiá»‡u lá»±c) ----
            var car = await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId
                && c.PlateNo == plate && c.DealerCode == dealer && c.FlagActive == "1");
            var matchedByPlate = car is not null;

            var now = DateTime.Now;
            string? cusId = car?.CusID;
            string? carId = car?.CarID;
            string? cusCreated = null, carCreated = null;

            if (!matchedByPlate)
            {
                // Nguá»“n táº¡o khĂ¡ch vá»›i **háº§u háº¿t cá»™t = DBNull** â€” chá»‰ giá»¯ tĂªn / di Ä‘á»™ng / Ä‘á»‹a chá»‰.
                //   `IsContact = true` vĂ  `IsActive = true` lĂ  hai giĂ¡ trá»‹ Ä‘Ă³ng cá»©ng.
                cusId = "TVO" + now.ToString("yyMMddHHmmssfff");
                db.ServiceCustomers.Add(new ServiceCustomer
                {
                    // MiniHTC Ä‘á»‹nh danh khĂ¡ch dá»‹ch vá»¥ báº±ng `CusCode` (khĂ´ng cĂ³ cá»™t `CusID` nhÆ° nguá»“n);
                    //   `ServiceCar.CusID` trá» vá» Ä‘Ăºng giĂ¡ trá»‹ nĂ y nĂªn quan há»‡ hai báº£ng giá»¯ nguyĂªn.
                    OrgId = t.OrgId, CusCode = cusId, DealerCode = dealer,
                    CusName = dto.CustomerName!.Trim(), Mobile = dto.CustomerMobile!.Trim(),
                    Address = dto.CustomerAddress!.Trim(),
                    // đŸ”´ Lá»†CH CĂ“ CHá»¦ ÄĂCH: nguá»“n **nháº­n** `strCustomerIDCardNo`, Ä‘Æ°a vĂ o máº£ng ghi log, rá»“i
                    //   **KHĂ”NG GHI VĂ€O ÄĂ‚U Cáº¢** â€” sá»‘ CMND/CCCD khĂ¡ch nháº­p trĂªn app **rÆ¡i máº¥t im láº·ng**.
                    //   KhĂ´ng cĂ³ chĂº thĂ­ch nĂ o giáº£i thĂ­ch â‡’ lĂ  sĂ³t, khĂ´ng pháº£i luáº­t (lá»‡ #272/#275).
                    //   MiniHTC Ä‘Ă£ sáºµn cá»™t `IDCardNo` â‡’ **ghi láº¡i**, vĂ  tráº£ cá» `idCardNoStoredWebOnly`.
                    IDCardNo = string.IsNullOrWhiteSpace(dto.CustomerIDCardNo) ? null : dto.CustomerIDCardNo!.Trim(),
                    // Nguá»“n ghi `true` (cá»™t bit); MiniHTC dĂ¹ng tá»« vá»±ng cá» "1"/"0" â‡’ "1".
                    IsContact = "1", FlagActive = "1",
                    // #1167 Sá»¬A BUG THáº¬T: nguá»“n HTCMobileTVO_Ser_App_Create_New20210423 (BizCarSv.TVO.cs:2334-2337)
                    // ghi CreatedDate/CreatedBy/LogLUDateTime/LogLUBy = strTDate/strPartnerUserCode trĂªn dt_Ser_Car â€”
                    // port cÅ© bá» sĂ³t cáº£ 4 cá»™t trĂªn ServiceCustomer láº«n ServiceCar.
                    CreatedDate = now, CreatedBy = (partnerUserCode ?? "system").Trim(),
                    LogLUDateTime = now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                });
                cusCreated = cusId;

                carId = "TVOC" + now.ToString("yyMMddHHmmssfff");
                db.ServiceCars.Add(new ServiceCar
                {
                    OrgId = t.OrgId, CarID = carId, CusID = cusId, DealerCode = dealer, PlateNo = plate,
                    TradeMark = dto.TradeMarkCode!.Trim(), ModelCode = string.IsNullOrWhiteSpace(dto.ModelCode) ? null : dto.ModelCode!.Trim(),
                    CusName = dto.CustomerName!.Trim(), CusMobile = dto.CustomerMobile!.Trim(),
                    FlagActive = "1",
                    CreatedDate = now, CreatedBy = (partnerUserCode ?? "system").Trim(),
                    LogLUDateTime = now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                });
                carCreated = carId;
            }
            else
            {
                // ---- (2) háº­u kiá»ƒm cá»§a nguá»“n: xe nĂ y cĂ³ Ä‘ang thuá»™c vá» khĂ¡ch KHĂC khĂ´ng ----
                //   `where t.CarID = @strCarID and f.CusID <> @strCusID` â‡’ nĂ©m lá»—i `â€¦_ReCheck_InvalidCusID`.
                //   â ï¸ Nguá»“n cháº¡y háº­u kiá»ƒm **SAU KHI Ä‘Ă£ ghi** lá»‹ch háº¹n vĂ o cáº£ ba CSDL; an toĂ n chá»‰ nhá» giao dá»‹ch
                //     bá»c ngoĂ i rollback. Port kiá»ƒm **TRÆ¯á»C KHI ghi** â€” cĂ¹ng káº¿t quáº£, khĂ´ng dá»±a vĂ o rollback.
                if (!string.IsNullOrWhiteSpace(carId) && !string.IsNullOrWhiteSpace(cusId)
                    && await db.ServiceCars.AnyAsync(c => c.OrgId == t.OrgId && c.CarID == carId && c.CusID != cusId))
                    return Results.BadRequest(new { error = "Xe Ä‘ang thuá»™c vá» khĂ¡ch hĂ ng khĂ¡c â€” khĂ´ng táº¡o Ä‘Æ°á»£c lá»‹ch háº¹n.", carId });
            }

            // ---- (3) táº¡o lá»‹ch háº¹n ----
            var appNo = "APP" + now.ToString("yyMMddHHmmss");
            // AppFrom/AppTo lĂ  cá»™t báº¯t buá»™c cá»§a MiniHTC; nguá»“n khĂ´ng cĂ³ cáº·p nĂ y (chá»‰ ngĂ y + giá» THĂ”)
            //   â‡’ dá»±ng láº¡i tá»« AppDateTime + AppTime Ä‘á»ƒ hai bĂªn khĂ´ng rá»i nhau, giá»‘ng cĂ¡ch #323 lĂ m ngÆ°á»£c láº¡i.
            var appFrom = DateTime.TryParse((dto.AppDateTime + " " + dto.AppTime).Trim(), out var pf) ? pf
                : DateTime.TryParse(dto.AppDateTime, out var pd) ? pd : now;
            var a = new ServiceAppointment
            {
                OrgId = t.OrgId, AppNo = appNo, DealerCode = dealer, PlateNo = plate,
                CusID = cusId, CarID = carId,
                CusName = dto.CustomerName!.Trim(), Mobile = dto.CustomerMobile!.Trim(),
                CusAddress = dto.CustomerAddress!.Trim(),
                CusRequest = dto.CusRequest!.Trim(),
                Creator = dto.PartnerUserCode,
                // #1221 SUA BUG THAT: nguon ghi AppStatus THO ("1"), nhung ServiceAppointment.Status cua Mini
                // luu TEN TRANG THAI TIENG ANH ("Booked" v.v â€” quyet dinh CO CHU Y cua #285: "giu ten trang thai
                // noi bo cua port", xem appointmentStatusSourceCodes/appointmentTransitions cung file) - ghi "1"
                // khien lich hen nay VO HINH voi POST /api/appointments/{id}/status (tra ve loi vi "1" khong nam
                // trong appointmentTransitions) va voi moi bo dem/filter khac dung ten trang thai.
                AppStatus = "1",
                Source = "HYUNDAIME",               // ÄĂ“NG Cá»¨NG trong nguá»“n â€” client khĂ´ng Ä‘áº·t Ä‘Æ°á»£c
                // â ï¸ THĂ”, **khĂ´ng** cáº¯t ngĂ y â€” khĂ¡c kĂªnh ná»™i bá»™ (#323). Xem chĂº thĂ­ch (3) á»Ÿ Ä‘áº§u khá»‘i.
                AppDateTime = dto.AppDateTime!.Trim(), AppDateTimeFrom = dto.AppDateTime!.Trim(),
                AppTime = dto.AppTime!.Trim(), AppTimeFrom = dto.AppTime!.Trim(),
                CVDVCode = cvdv == "" ? null : cvdv,
                AppFrom = appFrom, AppTo = appFrom,
                // Nguá»“n: `CreatedDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm")` â‡’ Cáº®T GIĂ‚Y.
                CreatedAt = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0),
            };
            db.ServiceAppointments.Add(a);
            await db.SaveChangesAsync();

            // Nguá»“n Ä‘áº¿m sá»‘ lá»‹ch `AppStatus = '1'` cá»§a Ä‘áº¡i lĂ½ rá»“i gá»­i sang HCC (`itemcount`).
            // #1221: so voi "Booked" (ten trang thai Mini luu), khong phai ma nguon tho "1".
            var pendingAppCount = await db.ServiceAppointments.CountAsync(x => x.OrgId == t.OrgId
                && x.DealerCode == dealer && x.AppStatus == "Booked");

            return Results.Ok(new
            {
                a.Id, appNo, dealerCode = dealer, plateNo = plate, cusId, carId,
                appStatus = "1", source = "HYUNDAIME",
                // Danh tĂ­nh tra theo BIá»‚N Sá»: true = dĂ¹ng láº¡i há»“ sÆ¡ cÅ©, tĂªn/di Ä‘á»™ng/Ä‘á»‹a chá»‰ gá»­i lĂªn bá»‹ bá» qua.
                customerMatchedByPlate = matchedByPlate,
                customerCreated = cusCreated, carCreated = carCreated,
                pendingAppCount,
                overlapNotChecked = true,
                overlapNote = "KĂªnh di Ä‘á»™ng KHĂ”NG kiá»ƒm chá»“ng giá» (kĂªnh ná»™i bá»™ #325 cĂ³ kiá»ƒm) â€” Ä‘Ăºng nguá»“n.",
                appDateTimeRawNote = "AppDateTime lÆ°u THĂ” theo chuá»—i client gá»­i; kĂªnh ná»™i bá»™ cáº¯t cĂ²n \"yyyy-MM-dd\".",
                idCardNoStoredWebOnly = !string.IsNullOrWhiteSpace(dto.CustomerIDCardNo),
                idCardNoNote = string.IsNullOrWhiteSpace(dto.CustomerIDCardNo) ? null
                    : "Nguá»“n NHáº¬N CustomerIDCardNo rá»“i bá» rÆ¡i (khĂ´ng ghi vĂ o Ä‘Ă¢u); web cĂ³ ghi â‡’ dá»¯ liá»‡u web Äáº¦Y HÆ N.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/appointments", async (AppointmentDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.AppTo <= dto.AppFrom) return Results.BadRequest(new { error = "Giá» káº¿t thĂºc pháº£i sau giá» báº¯t Ä‘áº§u." });
            // #399 Ser_App.CavityID = mĂ£ khoang (Cavity.CavityNo). Client cÅ© gá»­i CavityName â‡’ quy vá» mĂ£ theo danh má»¥c.
            var cavity = (dto.CavityID ?? "").Trim().ToUpperInvariant();
            if (cavity == "" && !string.IsNullOrWhiteSpace(dto.CavityName))
                cavity = await db.Cavities.Where(c => c.OrgId == t.OrgId && c.CavityName == dto.CavityName.Trim()).Select(c => c.CavityNo).FirstOrDefaultAsync() ?? dto.CavityName.Trim();
            if (cavity != "")
            {
                // Kiá»ƒm tra khoang cĂ³ tá»“n táº¡i trong danh má»¥c Cavity (náº¿u Ä‘Ă£ khai bĂ¡o).
                var hasCavityMaster = await db.Cavities.AnyAsync(c => c.OrgId == t.OrgId);
                if (hasCavityMaster && !await db.Cavities.AnyAsync(c => c.OrgId == t.OrgId && c.CavityNo == cavity))
                    return Results.BadRequest(new { error = "Khoang/bay khĂ´ng cĂ³ trong danh má»¥c: " + cavity });
                // ===== đŸ”´ #325 CHá»NG CHá»’NG GIá»œ CĂ™NG KHOANG â€” Ä‘á»‘i chiáº¿u `MyCheck_DateTime_Cavity` (`ZTemp.cs:23125`) =====
                // TRACE TWIN: báº£n `â€¦_Cavityxxx` (`:23078`) CHáº¾T; báº£n LIVE nháº­n thĂªm tham sá»‘ `dbAction`.
                //
                // đŸ”´ Sá»¬A 1 â€” KHOĂ SAI Cá»˜T: nguá»“n lá»c `t.CavityID = @strCavityID` (**khoĂ¡**), port cÅ© lá»c theo
                //   `CavityName` (**tĂªn hiá»ƒn thá»‹**) â‡’ hai lá»‹ch háº¹n cĂ¹ng khoang nhÆ°ng ghi tĂªn khĂ¡c chĂ­nh táº£
                //   (â€œBay 1â€ vs â€œBAY 1â€) **KHĂ”NG bá»‹ coi lĂ  trĂ¹ng** â‡’ Ä‘áº·t chá»“ng lá»t lÆ°á»›i.
                //   Nay khoĂ¡ theo `CavityID`; chá»‰ khi thiáº¿u `CavityID` má»›i lĂ¹i vá» tĂªn (dá»¯ liá»‡u cÅ©), vĂ  ghi rĂµ.
                //
                // â ï¸ SO SĂNH HAI GUARD CHá»’NG GIá»œ TRONG CĂ™NG Há»† â€” má»©c Ä‘áº§y Ä‘á»§ KHĂC NHAU:
                //   â€¢ **Lá»‹ch háº¹n** (Ä‘Ă¢y): nguá»“n cĂ³ **BA** nhĂ¡nh â€” hai nhĂ¡nh má»‘c + nhĂ¡nh
                //     `(cÅ©.From >= má»›i.From AND cÅ©.To <= má»›i.To)` â‡’ báº¯t Ä‘Æ°á»£c cáº£ ca **khoáº£ng má»›i BAO TRĂ™M khoáº£ng cÅ©**
                //     â‡’ **Äáº¦Y Äá»¦**.
                //   â€¢ **PhĂ¢n cĂ´ng cĂ´ng viá»‡c** (#309): chá»‰ **HAI** nhĂ¡nh má»‘c â‡’ **Bá» SĂ“T** ca bao trĂ¹m.
                //   â‡’ CĂ¹ng khĂ¡i niá»‡m "khoang báº­n", má»™t chá»— Ä‘Ă£ vĂ¡, má»™t chá»— chÆ°a. XĂ¡c nháº­n lá»— há»•ng ghi á»Ÿ #309 lĂ 
                //     **báº¥t nháº¥t cĂ³ tháº­t cá»§a nguá»“n**, khĂ´ng pháº£i thiáº¿t káº¿ chung.
                //   Vá»‹ tá»« cá»§a MiniHTC (`x.AppFrom < dto.AppTo && dto.AppFrom < x.AppTo`) **tÆ°Æ¡ng Ä‘Æ°Æ¡ng** ba nhĂ¡nh
                //   cá»§a nguá»“n â‡’ giá»¯ nguyĂªn, Ä‘Ăºng báº£n LIVE.
                //
                // â ï¸ Nguá»“n loáº¡i `AppStatus != '4'` (Há»§y) â€” **blacklist Ä‘Ăºng Má»˜T mĂ£**, mĂ£ láº¡/NULL **váº«n tĂ­nh lĂ  báº­n**.
                var cavityId = (dto.CavityID ?? "").Trim();
                var overlap = cavityId.Length > 0
                    ? await db.ServiceAppointments.AnyAsync(x => x.OrgId == t.OrgId && x.CavityID == cavityId
                          && x.AppStatus != "Cancelled" && x.AppFrom < dto.AppTo && dto.AppFrom < x.AppTo)
                    // lĂ¹i vá» TĂN chá»‰ khi chÆ°a cĂ³ CavityID (dá»¯ liá»‡u cÅ©) â€” kĂ©m chĂ­nh xĂ¡c, Ä‘Ă£ khai bĂ¡o.
                    : await db.ServiceAppointments.AnyAsync(x => x.OrgId == t.OrgId && x.CavityID == cavity
                          && x.AppStatus != "4" && x.AppFrom < dto.AppTo && dto.AppFrom < x.AppTo);
                if (overlap) return Results.BadRequest(new
                {
                    error = "Khoang " + (cavityId.Length > 0 ? cavityId : cavity) + " Ä‘Ă£ cĂ³ lá»‹ch trĂ¹ng khung giá».",
                    matchedBy = cavityId.Length > 0 ? "CavityID (Ä‘Ăºng nguá»“n)" : "CavityName (dá»¯ liá»‡u cÅ©, kĂ©m chĂ­nh xĂ¡c)",
                });
            }
            var engineerNo = (dto.CVDVCode ?? dto.EngineerNo ?? "").Trim().ToUpperInvariant();   // #399 CVDVCode (EngineerNo cÅ© váº«n nháº­n)
            if (engineerNo != "" && !await db.ServiceEngineers.AnyAsync(e => e.OrgId == t.OrgId && e.EngineerNo == engineerNo))
                return Results.BadRequest(new { error = "CVDV khĂ´ng tá»“n táº¡i: " + engineerNo });
            // TWIN Ä‘Ă£ trace: WS gá»i `Ser_App_Create_New20201230` (BizCarSv.ZTemp.cs) â€” KHĂ”NG pháº£i `Ser_App_Create` tráº§n.
            // Báº£n LIVE NĂ‰M Lá»–I khi dĂ²ng dá»‹ch vá»¥/phá»¥ tĂ¹ng thiáº¿u mĂ£ (báº£n cÅ© chá»‰ ghi DBNull) â‡’ port theo báº£n LIVE.
            var serviceItems = dto.ServiceItems ?? new();
            foreach (var line in serviceItems)
                if (string.IsNullOrWhiteSpace(line.SerCode))
                    return Results.BadRequest(new { error = "Dá»‹ch vá»¥ khĂ´ng cĂ³ trong danh má»¥c!" });
            var partItems = dto.PartItems ?? new();
            foreach (var line in partItems)
                if (string.IsNullOrWhiteSpace(line.PartCode))
                    return Results.BadRequest(new { error = "Phá»¥ tĂ¹ng khĂ´ng cĂ³ trong kho!" });

            // #336 Sá»‘ lá»‹ch háº¹n port 1:1 `myUtil_GetCmSeqCode` (BizCarSv.Common.cs:814, gá»i á»Ÿ Appointment.cs:251 vá»›i
            //   Prefix = "", báº£ng Ser_App, cá»™t AppNo): Ä‘á»‹nh dáº¡ng **DealerCode-yyMMdd-NNN**, reset Má»–I NGĂ€Y, PHáº M VI theo
            //   Ä‘áº¡i lĂ½; NNN = 3 kĂ½ tá»± cuá»‘i cá»§a Max(AppNo) khá»›p máº«u + 1. Rá»“i `CheckExistAppNo` (Ä‘Ă£ tá»“n táº¡i â‡’ lá»—i).
            //   Báº£n cÅ© "APP"+yyMMddHHmmss â‡’ 2 lá»‹ch táº¡o cĂ¹ng giĂ¢y TRĂ™NG sá»‘ (Ä‘Ă£ gáº·p khi verify #335).
            //   Nguá»“n láº¥y DealerCode tá»« phiĂªn ngÆ°á»i dĂ¹ng; MiniHTC chÆ°a cĂ³ Ä‘áº¡i lĂ½-theo-phiĂªn â‡’ nháº­n qua DTO, Báº®T BUá»˜C.
            var dealerApp = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealerApp == "") return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½ (xÆ°á»Ÿng) cá»§a lá»‹ch háº¹n." });
            var seqPrefix = CmSeq.Pattern("", dealerApp);
            var no = CmSeq.Next(await db.ServiceAppointments.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealerApp && x.AppNo.StartsWith(seqPrefix))
                .Select(x => x.AppNo).ToListAsync(), seqPrefix);
            if (await db.ServiceAppointments.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealerApp && x.AppNo == no))
                return Results.BadRequest(new { error = $"Sá»‘ lá»‹ch háº¹n {no} Ä‘Ă£ tá»“n táº¡i.", code = "Ser_App_CheckExistAppNo" });
            // đŸ”´ #270 KĂNH Táº O quyáº¿t Ä‘á»‹nh cĂ³ Ä‘áº©y HCC hay khĂ´ng: nguá»“n chá»‰ gáº¯n `HCC_Appointment_AddOSX` vĂ o
            //   `Ser_App_Create_ForTab` (kĂªnh mĂ¡y tĂ­nh báº£ng), KHĂ”NG gáº¯n vĂ o nhĂ¡nh táº¡o thÆ°á»ng.
            //   â‡’ `Channel == "TAB"` má»›i Ä‘áº·t cá» chá» Ä‘áº©y; máº·c Ä‘á»‹nh Ä‘á»ƒ `null` = khĂ´ng thuá»™c diá»‡n Ä‘áº©y.
            var isTab = string.Equals((dto.Channel ?? "").Trim(), "TAB", StringComparison.OrdinalIgnoreCase);
                // ===== đŸ”´ #319 SO HAI MĂY: báº£n 150 cá»§a `Ser_App_Create_ForTab` ghi **5 cá»™t** mĂ  báº£n laptop KHĂ”NG =====
            var a = new ServiceAppointment { OrgId = t.OrgId, AppNo = no, DealerCode = dealerApp, CavityID = cavity == "" ? null : cavity, PlateNo = dto.PlateNo,
                CusName = dto.CusName, Mobile = dto.Mobile, ModelName = dto.ModelName, AppTypeCode = dto.AppTypeCode ?? dto.AppType, AppFrom = dto.AppFrom, AppTo = dto.AppTo, Note = dto.Note, AppStatus = "1",
                CVDVCode = engineerNo == "" ? null : engineerNo, QuoteNo = dto.QuoteNo, CusRequest = dto.CusRequest, FirstContactDateTime = dto.FirstContactDateTime,
                // merge session-a #270/#282/#319/#323/#1046
                CusID = dto.CusID, Vin = dto.Vin?.Trim().ToUpperInvariant(),
                // #282 Â§12: 8 cá»™t tháº­t cá»§a `TblSerAppRO`. `Source` lĂ  cá»™t NGUá»’N; `Channel` (#270, port tá»± Ä‘áº·t)
                //   Ä‘Æ°á»£c ghi vĂ o chĂ­nh cá»™t Ä‘Ă³ khi client khĂ´ng gá»­i `Source` riĂªng.
                Creator = dto.Creator, CusAddress = dto.CusAddress, CusTel = dto.CusTel, InsNo = dto.InsNo,
                // ===== đŸ”´ #319 SO HAI MĂY: báº£n 150 cá»§a `Ser_App_Create_ForTab` ghi **5 cá»™t** mĂ  báº£n laptop KHĂ”NG =====
                //   `AppStatus` Â· `AppDateTime` Â· `CarID` Â· `InsNo` Â· `Note` (file `BizCarSv.Tab.cs` lá»‡ch **+18 dĂ²ng**;
                //   khoanh Ä‘Æ°á»£c Ä‘Ăºng chá»— chĂ¨n báº±ng **Ä‘á»™ dá»‹ch dĂ²ng tá»«ng hĂ m** â€” quy trĂ¬nh 3 táº§ng cá»§a #318).
                //   MiniHTC Ä‘Ă£ cĂ³ 4/5 (`AppFrom`â‰ˆAppDateTime Â· `Status` Â· `InsNo` Â· `Note`); **thiáº¿u `CarID`** â‡’ bá»• sung.
                CarID = dto.CarID,
                // ===== đŸ”´ #323 bá»‘n cá»™t NGĂ€Y/GIá»œ THĂ” + hai mĂ£ cá»§a nguá»“n =====
                // Nguá»“n ghi má»—i cá»™t dÆ°á»›i má»™t guard RIĂNG â‡’ cho phĂ©p cĂ³ ngĂ y mĂ  khĂ´ng giá» (vĂ  ngÆ°á»£c láº¡i).
                //   Rá»—ng thĂ¬ **KHĂ”NG ghi** (giá»¯ nguyĂªn) â€” khĂ¡c nhĂ³m "rá»—ng = xoĂ¡" á»Ÿ #321, pháº£i Ä‘á»c tá»«ng hĂ m.
                // KhĂ´ng cĂ³ giĂ¡ trá»‹ truyá»n lĂªn â‡’ dá»±ng láº¡i tá»« `AppFrom`/`AppTo` Ä‘á»ƒ dá»¯ liá»‡u hai bĂªn khĂ´ng rá»i nhau.
                AppDateTime = string.IsNullOrWhiteSpace(dto.AppDateTime) ? dto.AppTo.ToString("yyyy-MM-dd") : dto.AppDateTime!.Trim(),
                AppTime = string.IsNullOrWhiteSpace(dto.AppTime) ? dto.AppTo.ToString("HH:mm") : dto.AppTime!.Trim(),
                AppDateTimeFrom = string.IsNullOrWhiteSpace(dto.AppDateTimeFrom) ? dto.AppFrom.ToString("yyyy-MM-dd") : dto.AppDateTimeFrom!.Trim(),
                AppTimeFrom = string.IsNullOrWhiteSpace(dto.AppTimeFrom) ? dto.AppFrom.ToString("HH:mm") : dto.AppTimeFrom!.Trim(),
                // nguá»“n .Trim(),
                Source = string.IsNullOrWhiteSpace(dto.Source) ? (string.IsNullOrWhiteSpace(dto.Channel) ? null : dto.Channel!.Trim().ToUpperInvariant()) : dto.Source!.Trim().ToUpperInvariant(),
                // #1046: nguá»“n CHá»ˆ ghi khi client truyá»n khĂ¡c rá»—ng â€” khĂ´ng tá»± láº¥y DateTime.Now (Ä‘Ă³ lĂ  CreatedAt).
                CreatedDate = dto.CreatedDate,
                HCCPushStatus = isTab ? "P" : null };
            db.ServiceAppointments.Add(a);

            foreach (var line in serviceItems)
                db.AppointmentServiceItems.Add(new AppointmentServiceItem
                {
                    OrgId = t.OrgId, AppNo = no,
                    SerCode = line.SerCode!.Trim().ToUpperInvariant(), SerName = line.SerName,
                    StdManHour = line.StdManHour, Note = line.Note
                });
            foreach (var line in partItems)
                db.AppointmentPartItems.Add(new AppointmentPartItem
                {
                    OrgId = t.OrgId, AppNo = no,
                    PartCode = line.PartCode!.Trim().ToUpperInvariant(), PartName = line.PartName, EngName = line.EngName,
                    Unit = line.Unit, Quantity = line.Quantity, Note = line.Note
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { a.Id, a.AppNo, a.AppStatus, a.HCCPushStatus, serviceItems = serviceItems.Count, partItems = partItems.Count });
        }).RequireAuthorization();


        // Ná»™i dung Ä‘áº·t trÆ°á»›c cá»§a lá»‹ch háº¹n: danh sĂ¡ch dá»‹ch vá»¥ + phá»¥ tĂ¹ng khĂ¡ch yĂªu cáº§u.
        // đŸ”´ #270 PAYLOAD Äáº¨Y Lá»CH Háº¸N SANG HCC â€” dá»±ng Ä‘Ăºng 24 trÆ°á»ng cá»§a nguá»“n
        //   (`HCCIntergration/BizCarSv.HCC.cs:71-107`, cĂ¢u `----- HCC_Appointment:`).
        // â ï¸ `AppointmentSourceCode` lĂ  **háº±ng chuá»—i `'DMS'`** ngay trong cĂ¢u SQL, khĂ´ng pháº£i cá»™t nĂ o cáº£.
        // â ï¸ `AppointmentDTimeUTC` = `CONCAT(sa.AppDateTimeFrom, ' ', sa.AppTimeFrom)` â€” nguá»“n tĂ¡ch NGĂ€Y vĂ  GIá»œ
        //   thĂ nh hai cá»™t rá»“i má»›i ghĂ©p; MiniHTC lÆ°u má»™t `DateTime` nĂªn Ä‘á»‹nh dáº¡ng láº¡i cho khá»›p.
        // â ï¸ Nguá»“n cháº·n trÆ°á»›c: `AppId` rá»—ng â‡’ nĂ©m `HCC_Appointment_AddOSX_InvalidAppId`.
        // đŸ“Œ Ná»¢: lá»i gá»i HTTP tháº­t (`HCCService.Login` â†’ Ä‘áº©y `RQ_HCC_Appointment`) chÆ°a port; endpoint nĂ y dá»±ng
        //   payload + trá»¥c tráº¡ng thĂ¡i, pháº§n cĂ²n láº¡i lĂ  táº§ng váº­n chuyá»ƒn.
        // đŸ”´ #282 GHI Má»C LIĂN Há»† KHĂCH cá»§a lá»‹ch háº¹n (`FirstContactDateTime` / `LastContactDateTime`).
        // Nguá»“n giá»¯ **HAI** má»‘c chá»© khĂ´ng pháº£i má»™t: láº§n liĂªn há»‡ Äáº¦U TIĂN khĂ´ng bao giá» bá»‹ ghi Ä‘Ă¨, láº§n Gáº¦N NHáº¤T
        //   cáº­p nháº­t má»—i láº§n gá»i â‡’ Ä‘o Ä‘Æ°á»£c "bao lĂ¢u má»›i liĂªn há»‡ Ä‘Æ°á»£c khĂ¡ch láº§n Ä‘áº§u" vĂ  "liĂªn há»‡ gáº§n nháº¥t khi nĂ o".
        //   Gá»™p má»™t cá»™t lĂ  máº¥t háº³n chá»‰ tiĂªu thá»© nháº¥t.
        // ===== đŸ”´đŸ”´ #954 `Ser_App_Delete` (LIVE, `BizCarSv.Appointment.cs:1022`) â€” XOĂ Lá»CH Háº¸N, CHÆ¯A CĂ“ =====
        // Guard `CheckStatusAppForDelete`: chá»‰ xoĂ¡ Ä‘Æ°á»£c khi `AppStatus` lĂ  "1" (Má»I Táº O) hoáº·c "4" (HUá»¶) â€” báº£ng mĂ£
        // Ä‘Ăºng nguá»“n (`Rpt_Ser_App_GroupByDateAndStatusForTab`, #698): 1=MOITAO, 2=XACNHAN, 3=TIEPNHAN, 4=HUY.
        // MiniHTC dĂ¹ng nhĂ£n chuá»—i (`Booked`/`Cancelled`â€¦) â€” cháº¥p nháº­n Cáº¢ HAI dáº¡ng (sá»‘ thĂ´ láº«n nhĂ£n) vĂ¬ #319 Ä‘Ă£ ghi
        // dá»¯ liá»‡u cÅ© cĂ³ thá»ƒ cĂ²n á»Ÿ dáº¡ng sá»‘ thĂ´. XoĂ¡ cascade Ä‘Ăºng thá»© tá»± nguá»“n: `AppServiceItems`/`AppPartItems`
        // (`Ser_App_DeleteForCheckDeleteItems`) rá»“i má»›i xoĂ¡ `Ser_App`.
        app.MapDelete("/api/appointments/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == no);
            if (a is null) return Results.NotFound(new { no });
            var deletable = new[] { "1", "4", "Booked", "Cancelled" };
            if (!deletable.Contains(a.AppStatus))
                return Results.BadRequest(new { error = "Ser_App_Not_Delete", status = a.AppStatus, deletable });
            var svcItems = await db.AppointmentServiceItems.Where(x => x.OrgId == t.OrgId && x.AppNo == no).ToListAsync();
            db.AppointmentServiceItems.RemoveRange(svcItems);
            var partItems = await db.AppointmentPartItems.Where(x => x.OrgId == t.OrgId && x.AppNo == no).ToListAsync();
            db.AppointmentPartItems.RemoveRange(partItems);
            db.ServiceAppointments.Remove(a);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();


        app.MapPost("/api/appointments/{no}/contact", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == no.Trim());
            if (a is null) return Results.NotFound(new { no });
            var now = DateTime.Now;
            var isFirst = a.FirstContactDateTime is null;
            if (isFirst) a.FirstContactDateTime = now;   // chá»‰ ghi Má»˜T láº§n, khĂ´ng Ä‘Ă¨
            a.LastContactDateTime = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { a.AppNo, firstContact = a.FirstContactDateTime, lastContact = a.LastContactDateTime, isFirstContact = isFirst });
        }).RequireAuthorization();


        app.MapGet("/api/appointments/{no}/hcc-payload", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            if (no == "") return Results.BadRequest(new { error = "Thiáº¿u sá»‘ lá»‹ch háº¹n." });
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == no);
            if (a is null) return Results.NotFound(new { no });

            var d = a.DealerCode == null ? null : await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == a.DealerCode);
            var cus = a.CusID == null ? null : await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == a.CusID);
            var car = a.Vin == null ? null : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FrameNo == a.Vin);

            return Results.Ok(new
            {
                OrgID = d?.OrgHCCID, NetworkID = d?.NetworkHCCID, DealerCode = a.DealerCode,
                AppointmentCode = a.AppNo, AppointmentType = a.AppTypeCode,
                AppointmentDTimeUTC = a.AppFrom.ToString("yyyy-MM-dd HH:mm:ss"),
                UserCodeOwner = a.CVDVCode,
                AppointmentSourceCode = "DMS",
                CustomerCode = cus?.CusCode ?? a.CusID, CustomerName = cus?.CusName ?? a.CusName,
                CustomerPhone = cus?.Mobile ?? a.Mobile, CustomerEmail = cus?.Email, CustomerAddress = cus?.Address,
                ProvinceCode = cus?.ProvinceCode, DistrictCode = cus?.DistrictCode,
                ContactName = cus?.ContName, ContactPhone = cus?.ContMobile,
                ContactEmail = cus?.ContEmail, ContactAddress = cus?.ContAddress,
                // đŸ”´ #317 Sá»¬A: nguá»“n láº¥y Cáº¢ HAI **Tá»ª XE**, KHĂ”NG cĂ³ dá»± phĂ²ng sang lá»‹ch háº¹n:
                //   `car.PlateNo PlateNo` Â· `car.FrameNo VIN` (LEFT JOIN â‡’ xe khĂ´ng tra Ä‘Æ°á»£c thĂ¬ Ä‘á»ƒ **NULL**).
                //   Port cÅ© thĂªm `?? a.PlateNo` vĂ  dĂ¹ng tháº³ng `a.Vin` â‡’ **tá»± nghÄ© ra dá»± phĂ²ng** (lá»›p lá»—i
                //   `C0-quingentesimusquartusdecimus`). Náº¿u biá»ƒn sá»‘ trĂªn lá»‹ch háº¹n khĂ¡c há»“ sÆ¡ xe, HCC nháº­n sá»‘
                //   KHĂC vá»›i thá»© nguá»“n gá»­i â€” mĂ  khĂ´ng cĂ³ gĂ¬ bĂ¡o.
                PlateNo = car?.PlateNo, TradeMarkCode = car?.TradeMark,
                // `smm.ModelCode` â€” nguá»“n join `Ser_MST_Model` qua `car.ModelID`; MiniHTC lÆ°u sáºµn mĂ£ model trĂªn xe.
                ModelCode = car?.ModelCode, VIN = car?.FrameNo,
                AppointmentRequest = a.CusRequest,
                // Giá»¯ giĂ¡ trá»‹ cá»§a lá»‹ch háº¹n á»Ÿ trÆ°á»ng RIĂNG Ä‘á»ƒ Ä‘á»‘i chiáº¿u, KHĂ”NG trá»™n vĂ o payload.
                plateNoOnAppointment = a.PlateNo, vinOnAppointment = a.Vin,
                carResolved = car is not null,
                pushStatus = a.HCCPushStatus,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #351 GHI Káº¾T QUáº¢ Äáº¨Y **Lá»†NH ÄĂ“NG** Lá»CH Háº¸N SANG HCC =====
        // Cá»¥m `HCC*` trĂªn lá»‹ch háº¹n lĂ  **cÆ¡ cháº¿ cá»§a riĂªng MiniHTC** (nguá»“n khĂ´ng cĂ³ cá»™t nĂ o tĂªn `HCCâ€¦` trĂªn
        //   `Ser_App` â€” nguá»“n gá»i tháº³ng web service). VĂ¬ táº§ng HTTP HCC váº«n lĂ  ná»£, MiniHTC mĂ´ hĂ¬nh hoĂ¡ báº±ng
        //   má»™t HĂ€NG Äá»¢I hai váº¿: **Má»** khi táº¡o lá»‹ch (#270) vĂ  **ÄĂ“NG** khi xe tá»›i tiáº¿p nháº­n (#271).
        // đŸ”´ Váº¿ Má» cĂ³ Ä‘á»§ bá»™ ba `HCCPushStatus` / `HCCPushDateTime` / `HCCPushNote` vĂ  endpoint ghi káº¿t quáº£;
        //   váº¿ ÄĂ“NG má»›i chá»‰ Ä‘áº·t `HCCFinishStatus = "P"` lĂºc tiáº¿p nháº­n rá»“i **bá» lá»­ng** â€” khĂ´ng cĂ³ Ä‘Æ°á»ng ghi
        //   káº¿t quáº£, `HCCFinishDateTime` náº±m cháº¿t â‡’ **khĂ´ng biáº¿t lá»‡nh Ä‘Ă³ng Ä‘Ă£ Ä‘áº©y Ä‘Æ°á»£c hay chÆ°a**.
        //   ÄĂ¢y lĂ  cá»¥m bá»‹ port dá»Ÿ, cĂ¹ng mĂ´-tĂ­p #348 (cá»¥m phiĂªn báº£n há»£p Ä‘á»“ng).
        app.MapPost("/api/appointments/{no}/hccfinish", async (string no, AppointmentHccPushDto dto, AppDbContext db, ITenantContext t) =>
        {
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == no.Trim());
            if (a is null) return Results.NotFound(new { no });
            var to = (dto.ToStatus ?? "").Trim().ToUpperInvariant();
            if (to != "A" && to != "R") return Results.BadRequest(new { error = "ToStatus chá»‰ nháº­n A (thĂ nh cĂ´ng) hoáº·c R (lá»—i)." });
            // Chá»‰ lá»‹ch háº¹n ÄĂƒ Ä‘Æ°á»£c tiáº¿p nháº­n má»›i cĂ³ lá»‡nh Ä‘Ă³ng Ä‘á»ƒ Ä‘áº©y (nÆ¡i Ä‘áº·t "P").
            if (a.HCCFinishStatus is null)
                return Results.BadRequest(new { error = "Lá»‹ch háº¹n chÆ°a tiáº¿p nháº­n nĂªn khĂ´ng cĂ³ lá»‡nh Ä‘Ă³ng Ä‘á»ƒ Ä‘áº©y HCC." });
            a.HCCFinishStatus = to; a.HCCFinishDateTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { a.AppNo, a.HCCFinishStatus, a.HCCFinishDateTime });
        }).RequireAuthorization();


        // #270 Ghi káº¿t quáº£ Ä‘áº©y HCC (bá»™ Ä‘áº©y gá»i láº¡i) â€” cĂ¹ng lá»‡ vá»›i `/api/warrantyclaims/{id}/hmcsync`.
        app.MapPost("/api/appointments/{no}/hccpush", async (string no, AppointmentHccPushDto dto, AppDbContext db, ITenantContext t) =>
        {
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == no.Trim());
            if (a is null) return Results.NotFound(new { no });
            var to = (dto.ToStatus ?? "").Trim().ToUpperInvariant();
            if (to != "A" && to != "R") return Results.BadRequest(new { error = "ToStatus chá»‰ nháº­n A (thĂ nh cĂ´ng) hoáº·c R (lá»—i)." });
            if (a.HCCPushStatus is null) return Results.BadRequest(new { error = "Lá»‹ch háº¹n nĂ y khĂ´ng thuá»™c diá»‡n Ä‘áº©y HCC (chá»‰ kĂªnh TAB)." });
            a.HCCPushStatus = to; a.HCCPushDateTime = DateTime.Now; a.HCCPushNote = dto.Note;
            await db.SaveChangesAsync();
            return Results.Ok(new { a.AppNo, a.HCCPushStatus, a.HCCPushDateTime });
        }).RequireAuthorization();


        // ===== đŸ”´ #544 VĂ HAI Báº¢NG CON Cá»¦A Lá»CH Háº¸N THEO `Ser_App_GetX_New20220926` =====
        // Nguá»“n: hai macro `zzB_Select_Ser_AppServiceItems_zzE` / `zzB_Select_Ser_AppPartItems_zzE`
        //   (`BizCarSv.Tab.cs:4114` trong thĂ¢n `Ser_App_GetX_New20220926`, xem #542).
        //
        // đŸ”´ **THIáº¾U Háº²N `InventoryQuantity` â€” Cá»˜T QUYáº¾T Äá»NH Cá»¦A MĂ€N Háº¸N**:
        //     `(isnull(sb.TotalInStock, 0) + isnull(sb.TotalInShipment, 0)) InventoryQuantity`
        //     `left join vwSer_inv_stockbalancebypart sb on rp.partid = sb.partid`
        //   â‡’ NgÆ°á»i nháº­n háº¹n nhĂ¬n ngay Ä‘Æ°á»£c **phá»¥ tĂ¹ng cĂ³ sáºµn hay khĂ´ng** trÆ°á»›c khi há»©a ngĂ y tráº£ xe.
        //   Báº£n port cÅ© **khĂ´ng tráº£ gĂ¬** â‡’ máº¥t háº³n cÆ¡ sá»Ÿ quyáº¿t Ä‘á»‹nh. Nay bĂ¹, dĂ¹ng Ä‘Ăºng **cĂ´ng thá»©c cá»§a mĂ n háº¹n**
        //   (tá»“n + hĂ ng Ä‘ang vá»), **khĂ´ng** dĂ¹ng cĂ´ng thá»©c cá»§a mĂ n Ä‘áº·t hĂ ng (chá»‰ tá»“n) â€” hai cĂ´ng thá»©c lĂ  **chá»§ Ä‘Ă­ch**
        //   khĂ¡c nhau, Ä‘Ă£ phĂ¢n tĂ­ch á»Ÿ `/api/serviceparts/{code}/inventory`.
        //   â ï¸ MiniHTC **chÆ°a mĂ´ hĂ¬nh hoĂ¡ "hĂ ng Ä‘ang vá»"** (ná»£ #423) â‡’ tráº£ `inShipment = null` + cá», **khĂ´ng bá»‹a 0**.
        // đŸ”´ **TĂN/ÄVT Láº¤Y Tá»ª DANH Má»¤C, KHĂ”NG PHáº¢I Tá»ª DĂ’NG**: nguá»“n `left join Ser_Mst_Part mp on mp.PartID = rp.PartID`
        //   rá»“i láº¥y `mp.PartCode Â· mp.EngName Â· mp.VieName Â· mp.Unit`; dĂ²ng chi tiáº¿t chá»‰ giá»¯ `Quantity`/`Note`.
        //   MiniHTC lÆ°u **báº£n chá»¥p** tĂªn/ÄVT trĂªn dĂ²ng â‡’ **hĂ¬nh dáº¡ng khĂ¡c**: náº¿u danh má»¥c Ä‘á»•i tĂªn, nguá»“n hiá»‡n tĂªn Má»I
        //   cĂ²n MiniHTC giá»¯ tĂªn CÅ¨. Tráº£ **cáº£ hai** (tĂªn trĂªn dĂ²ng + tĂªn tra danh má»¥c) + cá» `nameFromMasterInSource`.
        //   âª LEFT á»Ÿ Ä‘Ă¢y **cĂ²n sá»‘ng** (khĂ´ng Ä‘iá»u kiá»‡n WHERE nĂ o trĂªn `mp`/`sb`) â‡’ phá»¥ tĂ¹ng Ä‘Ă£ xoĂ¡ khá»i danh má»¥c
        //     váº«n ra dĂ²ng, chá»‰ trá»‘ng tĂªn â€” kiá»ƒm tra Ă¢m tĂ­nh.
        // â ï¸ `rp.Quantity` Ä‘Æ°á»£c tráº£ **HAI Láº¦N**: `Quantity` vĂ  alias `Need` â€” hai cá»™t **trĂ¹ng giĂ¡ trá»‹**
        //   (há» `Qty`/`QtyRO` á»Ÿ #507). Giá»¯ cáº£ hai Ä‘á»ƒ khá»›p hĂ¬nh dáº¡ng.
        // â ï¸ Dá»‹ch vá»¥: `left join Ser_Mst_Service ms on ms.SerID = rs.SerID` â‡’ `SerCode/SerName/StdManHour` **tá»« danh má»¥c**,
        //   cĂ²n `rs.Note` vĂ  `rs.ItemID` tá»« dĂ²ng. â ï¸ Hai báº£ng con dĂ¹ng `inner join` vĂ o báº£ng chi tiáº¿t nĂªn lá»‹ch háº¹n
        //   **khĂ´ng cĂ³ háº¡ng má»¥c** Ä‘Æ¡n giáº£n lĂ  **khĂ´ng cĂ³ dĂ²ng nĂ o** á»Ÿ báº£ng Ä‘Ă³ (khĂ´ng pháº£i lá»—i).
        app.MapGet("/api/appointments/{no}/items", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == no);
            if (a is null) return Results.NotFound(new { no });

            var svcRows = await db.AppointmentServiceItems.Where(x => x.OrgId == t.OrgId && x.AppNo == no).AsNoTracking().ToListAsync();
            var svcCodes = svcRows.Select(x => x.SerCode).Where(x => x != null).Select(x => x!).ToList();
            var svcMaster = await db.ServiceItemMsts.Where(m => m.OrgId == t.OrgId && svcCodes.Contains(m.SerCode))
                .Select(m => new { m.SerCode, m.SerName, m.StdManHour }).ToListAsync();
            var services = svcRows.Select(x =>
            {
                var m = svcMaster.FirstOrDefault(v => v.SerCode == x.SerCode);
                return new
                {
                    x.Id, x.SerCode,
                    x.SerName,                                   // báº£n chá»¥p trĂªn dĂ²ng
                    serNameFromMaster = m?.SerName,              // nguá»“n láº¥y cá»™t nĂ y
                    x.StdManHour,
                    stdManHourFromMaster = m?.StdManHour,
                    x.Note,
                    // #1501 Â§12 â€” cá»™t nguá»“n `Ser_AppServiceItems` nay Ä‘Ă£ mĂ´ hĂ¬nh hoĂ¡ + echo.
                    x.ItemID, x.SerID, x.LogLUDateTime, x.LogLUBy,
                };
            }).ToList();

            var partRows = await db.AppointmentPartItems.Where(x => x.OrgId == t.OrgId && x.AppNo == no).AsNoTracking().ToListAsync();
            var partCodes = partRows.Select(x => x.PartCode).Where(x => x != null).Select(x => x!).ToList();
            var partMaster = await db.ServiceParts.Where(m => m.OrgId == t.OrgId && partCodes.Contains(m.PartCode))
                .Select(m => new { m.PartCode, m.PartName, m.Unit }).ToListAsync();
            // CĂ´ng thá»©c cá»§a MĂ€N Háº¸N: tá»“n + hĂ ng Ä‘ang vá». "HĂ ng Ä‘ang vá»" chÆ°a cĂ³ nguá»“n Ä‘Ăºng (#423) â‡’ null.
            var stock = await db.PartStocks.Where(s => s.OrgId == t.OrgId && partCodes.Contains(s.PartCode))
                .GroupBy(s => s.PartCode).Select(g => new { PartCode = g.Key, OnHand = g.Sum(x => x.OnHand) })
                .ToListAsync();

            var parts = partRows.Select(x =>
            {
                var m = partMaster.FirstOrDefault(v => v.PartCode == x.PartCode);
                var st = stock.FirstOrDefault(v => v.PartCode == x.PartCode);
                return new
                {
                    x.Id, x.PartCode,
                    x.PartName, x.EngName, x.Unit,               // báº£n chá»¥p trĂªn dĂ²ng
                    partNameFromMaster = m?.PartName,            // nguá»“n láº¥y cá»™t nĂ y (mp.VieName)
                    unitFromMaster = m?.Unit,
                    x.Quantity,
                    Need = x.Quantity,                           // alias TRĂ™NG giĂ¡ trá»‹, Ä‘Ăºng nguá»“n
                    x.Note,
                    inStock = st?.OnHand ?? 0m,
                    inShipment = (decimal?)null,                 // #423: chÆ°a cĂ³ nguá»“n Ä‘Ăºng, KHĂ”NG bá»‹a 0
                    InventoryQuantity = (decimal?)null,          // = inStock + inShipment â‡’ chÆ°a tĂ­nh Ä‘Æ°á»£c
                    // #1501 Â§12 â€” cá»™t nguá»“n `Ser_AppPartItems` nay Ä‘Ă£ mĂ´ hĂ¬nh hoĂ¡ + echo.
                    x.ItemID, x.PartID, x.LogLUDateTime, x.LogLUBy,
                };
            }).ToList();

            return Results.Ok(new
            {
                a.AppNo, a.PlateNo, a.CusName, a.CusRequest, a.AppFrom, a.AppTo, a.AppStatus,
                services, parts,
                // Tá»•ng giá» cĂ´ng Ä‘á»‹nh má»©c â€” cÆ¡ sá»Ÿ Æ°á»›c tĂ­nh thá»i gian giá»¯ khoang cho lá»‹ch háº¹n.
                totalStdManHour = services.Sum(s => s.StdManHour ?? 0),
                inventoryFormulaOfThisScreen = "isnull(TotalInStock,0) + isnull(TotalInShipment,0)",
                inShipmentNotModelled = "#423 â€” chua co nguon dung, tra null thay vi 0",
                nameFromMasterInSource = "mp.VieName / mp.Unit / ms.SerName â€” MiniHTC luu ban chup tren dong",
                quantityReturnedTwiceInSource = "Quantity va alias Need",
                masterJoinsAreLeftAndAlive = true,
            });
        }).RequireAuthorization();


        app.MapGet("/api/appointments/statuses", () => Results.Ok(new
        {
            statuses = appointmentStatusSourceCodes.Select(kv => new
            {
                appStatus = kv.Key, name = kv.Value,
                // #285 (session-a) nhĂ£n hiá»ƒn thá»‹ nguyĂªn vÄƒn nguá»“n Â· #289 giĂ¡ trá»‹ gá»­i Hyundai Me (NULL = khĂ´ng Ä‘áº©y).
                displayName = appointmentStatusDisplayNames.TryGetValue(kv.Key, out var dn) ? dn : null,
                hyundaiMe = appointmentStatusHyundaiMe.TryGetValue(kv.Key, out var hm) ? hm : null,
            }),
            // #289: báº£ng nhĂ£n THEO MĂ€N (applist = 4 mĂ£ Â· applist01 = 5 mĂ£, thĂªm "ÄĂ£ liĂªn há»‡ & ChÆ°a xĂ¡c nháº­n").
            byScreen = appointmentStatusDisplayNamesByScreen.Select(s => new
            {
                screen = s.Key, names = s.Value.Select(kv => new { code = kv.Key, name = kv.Value }),
            }),
            transitions = appointmentTransitions.Select(kv => new { from = kv.Key, to = kv.Value }),
            statusFiveWritableNote = "#444: mĂ£ '5' (ÄĂ£ liĂªn há»‡ & ChÆ°a xĂ¡c nháº­n) KHĂ”NG chá»‰ lĂ  nhĂ£n â€” "
                + "FrmQuotationApp.btnDaLHChuaXN_Click gá»i Ser_AppUpdateStatus(appId, \"5\") â‡’ ghi tháº³ng vĂ o CSDL. "
                + "Bá»™ mĂ¡y tráº¡ng thĂ¡i cá»§a báº£n port cÅ© dá»«ng á»Ÿ 1..4 nĂªn KHĂ”NG cĂ³ Ä‘Æ°á»ng nĂ o Ä‘áº·t Ä‘Æ°á»£c tráº¡ng thĂ¡i nĂ y.",
            // ===== âœ… #445 QUĂ‰T TRá»ŒN BIZ (Ă¡p luáº­t #441) â€” Ä‘áº¿m Ä‘Æ°á»£c má»©c Ä‘á»™ cá»§a lá»—i, khĂ´ng cĂ²n Æ°á»›c lÆ°á»£ng =====
            // Duyá»‡t **má»i** khá»‘i `case ro.AppStatus` / `case tpro.AppStatus` trong `TERP.BizCarSv`, bá» dĂ²ng comment,
            // rá»“i kiá»ƒm 10 dĂ²ng káº¿ xem cĂ³ `when '5'` khĂ´ng:
            //     **19 khá»‘i ACTIVE Â· chá»‰ 6 khá»‘i cĂ³ mĂ£ '5' Â· 13 khá»‘i THIáº¾U** (thĂªm 2 khá»‘i Ä‘Ă£ bá»‹ comment).
            //   Danh sĂ¡ch thiáº¿u: `Appointment.cs` 1497/1527/1692/1726 (**cáº£ bá»‘n** â€” chĂ­nh lĂ  mĂ n danh sĂ¡ch lá»‹ch háº¹n)
            //   Â· `PushToHyundaiMe.cs:315` Â· `TVO.cs` 959/1029 Â· `WH.cs` 3228/3262 Â· `ZTemp.cs` 26125/26159/26553/26587.
            // â‡’ Tráº¡ng thĂ¡i `5` **ghi Ä‘Æ°á»£c** tá»« nĂºt trĂªn mĂ n bĂ¡o giĂ¡ lá»‹ch háº¹n, nhÆ°ng **13/19 Ä‘Æ°á»ng hiá»ƒn thá»‹ khĂ´ng**
            //   **dá»‹ch ná»•i nĂ³** â€” vĂ  vĂ¬ cĂ¡c `CASE` Ä‘Ă³ **khĂ´ng cĂ³ `ELSE`**, káº¿t quáº£ lĂ  **Ă´ tráº¡ng thĂ¡i TRá»NG**,
            //   khĂ´ng pháº£i chá»¯ "KhĂ´ng xĂ¡c Ä‘á»‹nh". NgÆ°á»i dĂ¹ng tháº¥y má»™t dĂ²ng lá»‹ch háº¹n **khĂ´ng cĂ³ tráº¡ng thĂ¡i**.
            // đŸ“Œ Chá»‰ 6/19 khá»‘i biáº¿t mĂ£ `5` â‡’ Ä‘Ă¢y khĂ´ng pháº£i "má»™t mĂ n quĂªn", mĂ  lĂ  **tĂ­nh nÄƒng thĂªm sau mĂ  chá»‰
            //   vĂ¡ vĂ o vĂ i chá»— hiá»ƒn thá»‹**. MiniHTC cĂ³ nhĂ£n cho cáº£ 5 mĂ£ á»Ÿ **má»i** Ä‘Æ°á»ng Ä‘á»c.
            statusFiveDisplaySweep = new { caseBlocksActive = 19, withCode5 = 6, missingCode5 = 13, commentedOut = 2 },
            statusFiveDisplaySweepNote = "QuĂ©t toĂ n TERP.BizCarSv: 19 khá»‘i CASE AppStatus Ä‘ang cháº¡y, chá»‰ 6 khá»‘i cĂ³ "
                + "when '5', 13 khá»‘i THIáº¾U (gá»“m Cáº¢ Bá»N khá»‘i á»Ÿ Appointment.cs â€” mĂ n danh sĂ¡ch lá»‹ch háº¹n). CĂ¡c CASE "
                + "Ä‘Ă³ khĂ´ng cĂ³ ELSE â‡’ Ă´ tráº¡ng thĂ¡i TRá»NG, khĂ´ng pháº£i 'KhĂ´ng xĂ¡c Ä‘á»‹nh'.",
            statusFiveDisplaysBlankNote = "đŸ”´ Lá»–I NGUá»’N: CASE hiá»ƒn thá»‹ á»Ÿ Ser_Appâ€¦(BizCarSv.Appointment.cs:1497) chá»‰ "
                + "cĂ³ when '1'..'4' vĂ  KHĂ”NG cĂ³ ELSE â‡’ lá»‹ch háº¹n á»Ÿ tráº¡ng thĂ¡i '5' hiá»‡n StatusName = NULL, tá»©c Ă” "
                + "TRáº NG THĂI TRá»NG trĂªn lÆ°á»›i. ChĂ­nh mĂ n Ä‘áº·t Ä‘Æ°á»£c tráº¡ng thĂ¡i Ä‘Ă³ láº¡i khĂ´ng hiá»ƒn thá»‹ Ä‘Æ°á»£c nĂ³.",
            cancelNotTerminalNote = "#444: HUá»¶ KHĂ”NG pháº£i tráº¡ng thĂ¡i cuá»‘i. Sau khi huá»·, nguá»“n báº­t láº¡i btnConfirm/"
                + "btnSave/btnDelete/btnDaLHChuaXN â‡’ váº«n xĂ¡c nháº­n láº¡i, sá»­a, hoáº·c chuyá»ƒn 'Ä‘Ă£ liĂªn há»‡' Ä‘Æ°á»£c. Báº£ng "
                + "chuyá»ƒn tiáº¿p cÅ© ghi Cancelled = rá»—ng nĂªn CHáº¶N OAN luá»“ng 'khĂ¡ch huá»· rá»“i gá»i láº¡i Ä‘áº·t tiáº¿p'.",
            note = "#285: mĂ£ nguá»“n cá»§a AppStatus lĂ  CHá»® Sá» 1..4 (kiá»ƒm báº±ng lá»‡nh GHI, tham sá»‘ Lá»ŒC vĂ  CASE hiá»ƒn thá»‹). "
                 + "Lá»›p háº±ng TConst.Ser_App (CREA/CONF/ACCE/REJ) KHĂ”NG Ä‘Æ°á»£c dĂ¹ng á»Ÿ Ä‘Ă¢u trong cĂ¢y â‡’ háº±ng cháº¿t. "
                 + "Done khĂ´ng cĂ³ á»Ÿ nguá»“n â€” giá»¯ cho dá»¯ liá»‡u port cÅ©."
        })).RequireAuthorization();


        // ===== đŸ”´ #448 Sá»¬A CUá»˜C Háº¸N â€” nguá»“n dĂ¹ng **OVERLOAD KHĂC** cá»§a guard chá»‘ng trĂ¹ng khoang =====
        // `MyCheck_DateTime_Cavity` cĂ³ **HAI overload LIVE** trong `BizCarSv.ZTemp.cs`, cĂ¹ng tĂªn, khĂ¡c Ä‘Ăºng má»™t tham sá»‘:
        //   Â· `:23125` â€” **5 tham sá»‘** (khĂ´ng cĂ³ `strAppId`) â† **Táº O** gá»i báº£n nĂ y (`Ser_App_CreateX_New20201230:24119`)
        //   Â· `:23175` â€” **6 tham sá»‘**, thĂªm `strAppId`, vĂ  SQL cĂ³ thĂªm Ä‘Ăºng má»™t dĂ²ng: `and t.AppId <> @strAppId`
        //     â† Ä‘Ă¢y lĂ  báº£n dĂ nh cho **Sá»¬A**: **tá»± loáº¡i chĂ­nh cuá»™c háº¹n Ä‘ang sá»­a** khá»i phĂ©p kiá»ƒm trĂ¹ng.
        //   â‡’ Thiáº¿u dĂ²ng Ä‘Ă³ thĂ¬ **sá»­a giá» má»™t cuá»™c háº¹n sáº½ bĂ¡o trĂ¹ng vá»›i CHĂNH NĂ“** â€” lá»—i kinh Ä‘iá»ƒn cá»§a guard
        //     chá»“ng lá»‹ch. Nguá»“n Ä‘Ă£ xá»­ lĂ½ Ä‘Ăºng báº±ng cĂ¡ch tĂ¡ch overload; báº£n port trÆ°á»›c **chÆ°a cĂ³ Ä‘Æ°á»ng Sá»¬A nĂ o**.
        //
        // đŸ“Œ **ÄĂNH CHĂNH Má»˜T NHáº¦M LáºªN Cá»¦A CHĂNH TĂ”I trong lÆ°á»£t nĂ y**: ban Ä‘áº§u tĂ´i Ä‘á»c trĂºng
        //   `MyCheck_DateTime_Cavity**xxx**` (`:23078`) â€” báº£n **CHáº¾T** theo quy Æ°á»›c háº­u tá»‘ `xxx` â€” vĂ  báº£n cháº¿t Ä‘Ă³
        //   chá»‰ cĂ³ **HAI** nhĂ¡nh chá»“ng giá» nĂªn **bá» sĂ³t ca "khoáº£ng má»›i BAO TRĂ™M khoáº£ng cÅ©"**. Äáº¿m láº¡i trĂªn hai báº£n
        //   LIVE: `concat(t.AppDateTimeFrom` xuáº¥t hiá»‡n **3 láº§n á»Ÿ Cáº¢ HAI** â‡’ báº£n Ä‘ang cháº¡y **cĂ³ Ä‘á»§ ba nhĂ¡nh**,
        //   Ä‘Ăºng nhÆ° #325 Ä‘Ă£ ghi. â‡’ Lá»— há»•ng bao trĂ¹m lĂ  cá»§a **báº£n cÅ© Ä‘Ă£ bá»‹ bá»**, khĂ´ng pháº£i cá»§a báº£n Ä‘ang cháº¡y.
        //   (Láº¡i Ä‘Ăºng lá»‡ #425: grep khá»›p nháº§m site â€” láº§n nĂ y lĂ  khá»›p vĂ o **báº£n cháº¿t** vĂ¬ tĂªn lĂ  tiá»n tá»‘ cá»§a tĂªn sá»‘ng.)
        //
        // â ï¸ PhĂ©p so cá»§a nguá»“n lĂ  **so CHUá»–I** `concat(t.AppDateTimeFrom, ' ', t.AppTimeFrom)` â€” ná»‘i hai cá»™t
        //   **vÄƒn báº£n** ngĂ y vĂ  giá». Chá»‰ Ä‘Ăºng khi cáº£ hai Ä‘á»u Ä‘á»‡m 0 vĂ  cĂ¹ng Ä‘á»‹nh dáº¡ng; lá»‡ch Ä‘á»‹nh dáº¡ng lĂ  **há»ng cĂ¢m**.
        app.MapPut("/api/appointments/{appNo}", async (string appNo, AppointmentDto dto, AppDbContext db, ITenantContext t) =>
        {
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == appNo);
            if (a is null) return Results.NotFound(new { appNo });

            if (dto.AppTo <= dto.AppFrom)
                return Results.BadRequest(new { error = "Giá» káº¿t thĂºc pháº£i sau giá» báº¯t Ä‘áº§u." });

            var cavity = (dto.CavityName ?? "").Trim();
            var cavityId = (dto.CavityID ?? "").Trim();
            if (cavity != "" || cavityId != "")
            {
                // đŸ”´ ÄĂNG overload 6 tham sá»‘: loáº¡i CHĂNH cuá»™c háº¹n Ä‘ang sá»­a (and t.AppId <> @strAppId).
                var overlap = cavityId.Length > 0
                    ? await db.ServiceAppointments.AnyAsync(x => x.OrgId == t.OrgId && x.CavityID == cavityId
                          && x.AppNo != appNo
                          && x.AppStatus != "Cancelled" && x.AppFrom < dto.AppTo && dto.AppFrom < x.AppTo)
                    : await db.ServiceAppointments.AnyAsync(x => x.OrgId == t.OrgId && x.CavityID == cavity
                          && x.AppNo != appNo
                          && x.AppStatus != "Cancelled" && x.AppFrom < dto.AppTo && dto.AppFrom < x.AppTo);
                if (overlap) return Results.BadRequest(new
                {
                    error = "Khoang " + (cavityId.Length > 0 ? cavityId : cavity) + " Ä‘Ă£ cĂ³ lá»‹ch trĂ¹ng khung giá».",
                    selfExcluded = true,
                    selfExcludedNote = "ÄĂ£ loáº¡i chĂ­nh cuá»™c háº¹n Ä‘ang sá»­a khá»i phĂ©p kiá»ƒm (Ä‘Ăºng overload 6 tham sá»‘ "
                        + "cá»§a nguá»“n: and t.AppId <> @strAppId). Thiáº¿u dĂ²ng nĂ y thĂ¬ sá»­a giá» sáº½ bĂ¡o trĂ¹ng vá»›i CHĂNH NĂ“.",
                });
            }

            if (!string.IsNullOrWhiteSpace(dto.CavityName)) a.CavityID = dto.CavityName!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.CavityID)) a.CavityID = dto.CavityID!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.PlateNo)) a.PlateNo = dto.PlateNo!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.CusName)) a.CusName = dto.CusName!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.ModelName)) a.ModelName = dto.ModelName!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.AppType)) a.AppTypeCode = dto.AppType!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.CusRequest)) a.CusRequest = dto.CusRequest!.Trim();
            a.AppFrom = dto.AppFrom; a.AppTo = dto.AppTo;
            // #1010: `Ser_App_Update` (BizCarSv.Appointment.cs:515) ghi thĂªm 7 cá»™t â€” DTO ÄĂƒ CĂ“ Ä‘á»§ 7 trÆ°á»ng
            // (dĂ¹ng á»Ÿ POST Â§282/Â§319/Â§323) nhÆ°ng PUT CHÆ¯A Tá»ªNG Ä‘á»c â€” cĂ¹ng khuĂ´n bug #422/#1005: DTO cĂ³ tham sá»‘
            // khĂ´ng chá»©ng minh tham sá»‘ Ä‘Æ°á»£c PUT dĂ¹ng. Nguá»“n ghi "rá»—ng â‡’ KHĂ”NG Ä‘á»¥ng" cho tá»«ng cá»™t riĂªng láº».
            if (!string.IsNullOrWhiteSpace(dto.Creator)) a.Creator = dto.Creator!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.CusID)) a.CusID = dto.CusID!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.InsNo)) a.InsNo = dto.InsNo!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.CarID)) a.CarID = dto.CarID!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.Note)) a.Note = dto.Note!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.AppDateTime)) a.AppDateTime = dto.AppDateTime!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.AppTime)) a.AppTime = dto.AppTime!.Trim();
            // Nguá»“n XOĂ TOĂ€N Bá»˜ rá»“i CHĂˆN Láº I tá»« input (khĂ´ng so khá»›p dĂ²ng cÅ©) â€” chá»‰ lĂ m khi client THáº¬T Sá»° gá»­i
            // danh sĂ¡ch (khĂ¡c `null`); gá»­i `null` = khĂ´ng Ä‘á»¥ng dĂ²ng dá»‹ch vá»¥/phá»¥ tĂ¹ng (trĂ¡nh xoĂ¡ tráº¯ng do payload
            // rĂºt gá»n â€” nguá»“n luĂ´n nháº­n dsFull nĂªn khĂ´ng cĂ³ khĂ¡i niá»‡m "null", Mini thĂªm láº±n ranh nĂ y cĂ³ chá»§ Ä‘Ă­ch).
            int? newServiceItemsCount = null, newPartItemsCount = null;
            if (dto.ServiceItems is not null)
            {
                var oldSvc = await db.AppointmentServiceItems.Where(x => x.OrgId == t.OrgId && x.AppNo == appNo).ToListAsync();
                db.AppointmentServiceItems.RemoveRange(oldSvc);
                foreach (var line in dto.ServiceItems)
                    if (!string.IsNullOrWhiteSpace(line.SerCode))
                        db.AppointmentServiceItems.Add(new AppointmentServiceItem
                        {
                            OrgId = t.OrgId, AppNo = appNo, SerCode = line.SerCode!.Trim().ToUpperInvariant(),
                            SerName = line.SerName, StdManHour = line.StdManHour, Note = line.Note
                        });
                newServiceItemsCount = dto.ServiceItems.Count;
            }
            if (dto.PartItems is not null)
            {
                var oldPart = await db.AppointmentPartItems.Where(x => x.OrgId == t.OrgId && x.AppNo == appNo).ToListAsync();
                db.AppointmentPartItems.RemoveRange(oldPart);
                foreach (var line in dto.PartItems)
                    if (!string.IsNullOrWhiteSpace(line.PartCode))
                        db.AppointmentPartItems.Add(new AppointmentPartItem
                        {
                            OrgId = t.OrgId, AppNo = appNo, PartCode = line.PartCode!.Trim().ToUpperInvariant(),
                            PartName = line.PartName, EngName = line.EngName, Unit = line.Unit, Quantity = line.Quantity, Note = line.Note
                        });
                newPartItemsCount = dto.PartItems.Count;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                a.AppNo, a.CavityID,  a.AppFrom, a.AppTo, a.AppStatus,
                a.Note, a.InsNo, a.CarID, serviceItems = newServiceItemsCount, partItems = newPartItemsCount,
                overloadNote = "Nguá»“n cĂ³ HAI overload LIVE cĂ¹ng tĂªn MyCheck_DateTime_Cavity: báº£n 5 tham sá»‘ cho Táº O "
                    + "(ZTemp.cs:23125) vĂ  báº£n 6 tham sá»‘ cho Sá»¬A (:23175) â€” báº£n sá»­a thĂªm Ä‘Ăºng má»™t dĂ²ng "
                    + "`and t.AppId <> @strAppId` Ä‘á»ƒ tá»± loáº¡i chĂ­nh nĂ³.",
                // ===== đŸ”´ #449 QUĂ‰T TRá»ŒN BIZ: quy Æ°á»›c háº­u tá»‘ `xxx` = "code cháº¿t" **KHĂ”NG ÄĂNG TIN** =====
                // Äáº¿m trĂªn `TERP.BizCarSv`: **50** hĂ m mang háº­u tá»‘ `xxx` trong tĂªn Ä‘á»‹nh nghÄ©a.
                // Vá»›i má»—i tĂªn, tĂ¬m nÆ¡i Gá»ŒI (bá» chĂ­nh dĂ²ng Ä‘á»‹nh nghÄ©a, bá» dĂ²ng comment):
                //     **8/50 váº«n cĂ²n Ä‘Æ°á»£c gá»i**, vĂ  trong 8 Ä‘Ă³ **5 hĂ m Ä‘Æ°á»£c gá»i tá»« hĂ m KHĂ”NG mang `xxx`** â€”
                //     tá»©c tá»« code Ä‘ang sá»‘ng:
                //   Â· `CheckExistStockInxxx` â† `SerStockInCreate_New20240115` Â· `SerStockInUpdate_New20240115`
                //     Â· `SerStockInStatusUpdate` Â· `Blt_SerStockInStatusUpdate` (bá»‘n nÆ¡i, cĂ³ báº£n **2024**)
                //   Â· `CheckExistPartInstancexxx` â† `ProcessSaveStockInPb` Â· `CheckExistStockInNoxxx`
                //   Â· `CheckStockInPartInstanceRejectxxx` Â· `ProcessSaveStockInPbxxx`
                //   (3 hĂ m cĂ²n láº¡i chá»‰ Ä‘Æ°á»£c gá»i tá»« hĂ m `xxx` khĂ¡c â‡’ cháº¿t-gá»i-cháº¿t, coi nhÆ° cháº¿t tháº­t.)
                //
                // â‡’ **Háº­u tá»‘ `xxx` chá»‰ lĂ  Ă Äá»NH cá»§a ngÆ°á»i viáº¿t, khĂ´ng pháº£i sá»± tháº­t vá» liveness.** Má»™t guard tĂªn
                //   "Ä‘Ă£ bá»" Ä‘ang Ä‘Æ°á»£c **hĂ m táº¡o phiáº¿u nháº­p báº£n 2024** dĂ¹ng Ä‘á»ƒ kiá»ƒm tra. Bá» qua nĂ³ khi port lĂ 
                //   **bá» máº¥t má»™t guard Ä‘ang cháº¡y**.
                // đŸ“Œ Sá»­a lá»‡: gáº·p `xxx`/`zzzz`/`Delete.`/` - Copy` thĂ¬ **váº«n pháº£i tĂ¬m nÆ¡i Gá»ŒI** rá»“i xĂ©t xem hĂ m gá»i
                //   cĂ³ sá»‘ng khĂ´ng, y nhÆ° trace twin. Chá»‰ tĂªn thĂ´i khĂ´ng káº¿t luáº­n Ä‘Æ°á»£c.
                // ===== đŸ”´ #450 ÄĂNH CHĂNH Sá» LIá»†U Cá»¦A #449 â€” phĂ©p Ä‘o cÅ© dĂ¹ng máº«u nháº­n diá»‡n THIáº¾U =====
                // Sai á»Ÿ Ä‘Ă¢u: #449 dĂ² Ä‘á»‹nh nghÄ©a hĂ m báº±ng `grep` liá»‡t kĂª tay **bá»‘n** kiá»ƒu tráº£ vá»
                //   (`public DataSet` Â· `private void` Â· `public void` Â· `private DataSet`). CĂ¢y nguá»“n cĂ²n cĂ³
                //   `private ArrayList`, `private DataTable`, `private string`â€¦ â‡’ **bá» sĂ³t cáº£ Ä‘á»‹nh nghÄ©a láº«n hĂ m Gá»ŒI**.
                //   Há»‡ quáº£ cá»¥ thá»ƒ: lá»i gá»i á»Ÿ `Inventory.StockIn.cs:1649` bá»‹ quy nháº§m cho `SerStockInCreate_New20240115`,
                //   trong khi nĂ³ tháº­t sá»± náº±m trong `private **ArrayList** UpdateOldStockInForAdjxxx` (`:1635`) â€”
                //   má»™t hĂ m `xxx` khĂ¡c. CĂ¢u "báº£n 2024 gá»i guard Ä‘Ă£ bá»" á»Ÿ #449 vĂ¬ tháº¿ **KHĂ”NG Ä‘Ăºng**.
                //
                // Äo láº¡i báº±ng `_audit/sweepxxx.js` (nháº­n diá»‡n thĂ nh viĂªn báº±ng biá»ƒu thá»©c chĂ­nh quy Ä‘áº§y Ä‘á»§, vĂ  xĂ¡c
                // Ä‘á»‹nh hĂ m bao quanh theo **Ä‘á»‹nh nghÄ©a gáº§n nháº¥t phĂ­a trĂªn**):
                //     **60** hĂ m cĂ³ háº­u tá»‘ `xxx` Â· **10** cĂ²n Ä‘Æ°á»£c gá»i Â· **4** Ä‘Æ°á»£c gá»i tá»« hĂ m KHĂ”NG mang `xxx`
                //     Â· 6 chá»‰ Ä‘Æ°á»£c gá»i tá»« hĂ m `xxx` khĂ¡c (cháº¿t-gá»i-cháº¿t).
                // Bá»‘n hĂ m mang tĂªn "Ä‘Ă£ bá»" nhÆ°ng **Ä‘ang Ä‘Æ°á»£c code sá»‘ng gá»i** â€” kĂ¨m ÄĂCH DANH nÆ¡i gá»i:
                //   Â· `CheckExistStockInxxx`        â† `Blt_SerStockInStatusUpdate` (`Bulletin.cs:342`)
                //                                     Â· `SerStockInStatusUpdateToFinishedAdjustment` (`StockIn.cs:6857`)
                //   Â· `UpdateStockInStatusxxx`      â† `Blt_SerStockInStatusUpdate` Â· `SerStockInStatusUpdate` (`:4362`)
                //   Â· `CheckExistStockInNoxxx`      â† `CreateStockIn` (`StockIn.cs:2399`)
                //   Â· `CheckExistPartInstancexxx`   â† `ProcessStockIn01` (`Stock.cs:1833`)
                // â‡’ **Káº¾T LUáº¬N Cá»¦A #449 VáºªN ÄĂNG** (háº­u tá»‘ `xxx` khĂ´ng chá»©ng minh hĂ m Ä‘Ă£ cháº¿t), nhÆ°ng **báº±ng chá»©ng
                //   Ä‘Ă£ Ä‘Æ°á»£c thay báº±ng báº£n Ä‘o Ä‘Ăºng**. CĂ¡i sai lĂ  con sá»‘ vĂ  má»™t lá»i quy káº¿t, khĂ´ng pháº£i cĂ¡i káº¿t luáº­n.
                // đŸ“Œ BĂ i há»c cĂ´ng cá»¥: Ä‘Ă¢y lĂ  láº§n **thá»© tÆ°** cĂ¹ng má»™t há» lá»—i Ä‘o (offset cá»©ng #411 Â· grep trĂºng chá»— Gá»ŒI
                //   #425 Â· biĂªn vĂ¹ng thiáº¿u `private void` #430 Â· nay thiáº¿u **kiá»ƒu tráº£ vá»** #450). Tá»« nay dĂ² Ä‘á»‹nh nghÄ©a
                //   thĂ nh viĂªn C# pháº£i dĂ¹ng script, khĂ´ng dĂ¹ng danh sĂ¡ch kiá»ƒu liá»‡t kĂª tay.
                // ===== âœ… #452 KIá»‚M Láº I Báº°NG **KHáº¢ Äáº T THáº¬T** (reachability), khĂ´ng cĂ²n Ä‘oĂ¡n theo má»™t má»©c gá»i =====
                // CĂ´ng cá»¥ má»›i `_audit/reach.js`: dá»±ng Ä‘á»“ thá»‹ gá»i trong `TERP.BizCarSv`, láº¥y **Ä‘iá»ƒm vĂ o** lĂ  má»i
                //   `_biz.<Ten>(` xuáº¥t hiá»‡n trong `HTCWSCarSv` (tá»©c cĂ¡c `[WebMethod]`), rá»“i BFS.
                // đŸ“ Sá»‘ Ä‘o toĂ n cĂ¢y: **782 Ä‘iá»ƒm vĂ o WS Â· 1580 hĂ m biz Â· 1217 kháº£ Ä‘áº¡t**
                //   â‡’ **363 hĂ m (23%) KHĂ”NG kháº£ Ä‘áº¡t tá»« báº¥t ká»³ WebMethod nĂ o** â€” gáº§n má»™t pháº§n tÆ° táº§ng biz lĂ  code cháº¿t.
                // đŸ“ RiĂªng 60 hĂ m háº­u tá»‘ `xxx`: **4 kháº£ Ä‘áº¡t Â· 56 cháº¿t**. Bá»‘n hĂ m kháº£ Ä‘áº¡t **Ä‘Ăºng báº±ng** danh sĂ¡ch #450
                //   â‡’ phĂ©p Ä‘o má»™t-má»©c cá»§a #450 tĂ¬nh cá» cho Ä‘Ăºng Táº¬P, nhÆ°ng lĂ½ láº½ thĂ¬ chÆ°a Ä‘á»§ cháº·t.
                //
                // đŸ”´ **Bá» Má»˜T Báº°NG CHá»¨NG SAI Cá»¦A #450**: á»Ÿ Ä‘Ă³ tĂ´i dáº«n `Blt_SerStockInStatusUpdate` nhÆ° "hĂ m sá»‘ng"
                //   gá»i `CheckExistStockInxxx` vĂ  `UpdateStockInStatusxxx`. Kiá»ƒm láº¡i: **khĂ´ng WebMethod nĂ o** gá»i nĂ³
                //   (grep cáº£ `HTCWSCarSv` láº«n `TERP.WSCarSv` = 0 hit) vĂ  BFS xĂ¡c nháº­n **KHĂ”NG kháº£ Ä‘áº¡t** â‡’ nĂ³ **cÅ©ng cháº¿t**.
                //   Hai hĂ m kia váº«n kháº£ Ä‘áº¡t, nhÆ°ng qua Ä‘Æ°á»ng khĂ¡c: `SerStockInStatusUpdateToFinishedAdjustment`,
                //   `SerStockInStatusUpdate`, `CreateStockIn`, `ProcessStockIn01`.
                //   â‡’ Káº¿t luáº­n giá»¯ nguyĂªn; **má»™t dĂ²ng dáº«n chá»©ng bá»‹ rĂºt**.
                // đŸ“Œ BĂ i há»c: "Ä‘Æ°á»£c gá»i bá»Ÿi má»™t hĂ m khĂ´ng mang `xxx`" **chÆ°a Ä‘á»§** â€” hĂ m gá»i Ä‘Ă³ cĂ³ thá»ƒ tá»± nĂ³ cháº¿t.
                //   Liveness pháº£i tĂ­nh **báº¯c cáº§u tá»« Ä‘iá»ƒm vĂ o tháº­t**, vĂ  Ä‘iá»ƒm vĂ o á»Ÿ há»‡ nĂ y lĂ  `[WebMethod]`.
                // ===== đŸ”´ #453 ÄĂNH CHĂNH Sá» ÄO Cá»¦A #452 â€” cĂ´ng cá»¥ quĂ©t **KHĂ”NG Äá»† QUY** =====
                // PhĂ¡t hiá»‡n nhá» BÆ¯á»C 3B: Ä‘á»‘i chiáº¿u Ä‘iá»ƒm vĂ o WS hai mĂ¡y lá»‡ch **Ä‘Ăºng 1** hĂ m â€” `HCC_NoShow_CreateOS`
                //   chá»‰ cĂ³ á»Ÿ mĂ¡y 150. Truy tiáº¿p thĂ¬ biz cá»§a nĂ³ náº±m á»Ÿ `TERP.BizCarSv/**HCCIntergration**/BizCarSv.HCC.cs`
                //   â€” tá»©c **thÆ° má»¥c con**. MĂ  `reach.js` dĂ¹ng `fs.readdirSync(dir)` pháº³ng â‡’ chá»‰ Ä‘á»c **40/57** file (bá» 30%).
                // đŸ“ Äo láº¡i (quĂ©t Ä‘á»‡ quy): **820 Ä‘iá»ƒm vĂ o WS Â· 1717 hĂ m biz Â· 1278 kháº£ Ä‘áº¡t**
                //   â‡’ **439 hĂ m (25,6%) KHĂ”NG kháº£ Ä‘áº¡t** â€” khĂ´ng pháº£i 363/23% nhÆ° #452 cĂ´ng bá»‘.
                // đŸ“ Táº­p `xxx` **KHĂ”NG Ä‘á»•i** (60 Â· 10 Â· 4): toĂ n bá»™ hĂ m `xxx` náº±m á»Ÿ file má»©c trĂªn, nĂªn #450 váº«n Ä‘Ăºng;
                //   vĂ  `Blt_SerStockInStatusUpdate` váº«n **KHĂ”NG kháº£ Ä‘áº¡t** ká»ƒ cáº£ khi Ä‘Ă£ thĂªm 17 file â‡’ #452 giá»¯ káº¿t luáº­n.
                // đŸ”´ ÄĂ¢y lĂ  láº§n **thá»© nÄƒm** cĂ¹ng má»™t há» lá»—i ÄO (offset cá»©ng #411 Â· grep trĂºng chá»— Gá»ŒI #425 Â·
                //   biĂªn vĂ¹ng thiáº¿u `private void` #430 Â· thiáº¿u kiá»ƒu tráº£ vá» #450 Â· nay **quĂ©t khĂ´ng Ä‘á»‡ quy** #453).
                //   đŸ“Œ Luáº­t má»›i: cĂ´ng cá»¥ quĂ©t cĂ¢y nguá»“n pháº£i **in ra sá»‘ file Ä‘Ă£ Ä‘á»c** vĂ  sá»‘ Ä‘Ă³ pháº£i khá»›p `find -name *.cs`.
                // â ï¸ Há»† QUáº¢ Lá»N HÆ N: hai cĂ¢y nguá»“n **KHĂ”NG báº±ng nhau** â€” mĂ¡y 150 (`V20.2023.Release`) cĂ³ thĂªm WebMethod
                //   `HCC_NoShow_CreateOS` mĂ  laptop (`V20.2023.Release.V2`) khĂ´ng cĂ³ â‡’ giáº£ Ä‘á»‹nh "V2 â‰¡ Release" lĂ  **sai**.
                //   Tá»« nay má»—i lÆ°á»£t pháº£i cháº¥p nháº­n 150 cĂ³ thá»ƒ **má»›i hÆ¡n**, vĂ  ghi ná»£ Ä‘á»‘i chiáº¿u toĂ n bá»™ delta hai cĂ¢y.
                // ===== âœ… #479 ÄO Láº I KHáº¢ Äáº T + Há»Œ Háº¬U Tá» Vá»I Táº¬P Sá»NG Äáº¦Y Äá»¦ (4 project WS, #478) =====
                // đŸ“ Kháº£ Ä‘áº¡t: **896 Ä‘iá»ƒm vĂ o Â· 1717 hĂ m biz Â· 1413 kháº£ Ä‘áº¡t** â‡’ **304 hĂ m (17,7%) khĂ´ng kháº£ Ä‘áº¡t**,
                //   thay vĂ¬ 820/1278/439 (25,6%) mĂ  #453 cĂ´ng bá»‘. NĂ³i cĂ¡ch khĂ¡c: **135 hĂ m trÆ°á»›c bá»‹ gĂ¡n nháº§m lĂ  cháº¿t**.
                // đŸ“ HĂ m mang háº­u tá»‘ phiĂªn báº£n: **264 Â· kháº£ Ä‘áº¡t 186 Â· cháº¿t 78** (trÆ°á»›c: 171/93).
                //   MiniHTC trĂ­ch dáº«n **45** hĂ m (trÆ°á»›c Ä‘áº¿m 36), trong Ä‘Ă³ **5 hĂ m cháº¿t** â€” vĂ  **cáº£ 5 Ä‘á»u Ä‘Ă£ Ä‘Æ°á»£c ghi
                //   Ä‘Ăºng lĂ  CHáº¾T** tá»« trÆ°á»›c (`SerStockIn/Outâ€¦_New20240115` Â· `Ser_InvReportBalanceRpt_New20180610` Â·
                //   `Ser_RO_GetWarranty_V2`) â‡’ **táº­p váº«n Ä‘Ă³ng, 0 chá»— sai**.
                // đŸ“Œ Con sá»‘ cÅ© á»Ÿ dĂ²ng dÆ°á»›i giá»¯ láº¡i Ä‘á»ƒ Ä‘á»‘i chiáº¿u, KHĂ”NG dĂ¹ng ná»¯a.
                // ===== đŸ”´ #481 RĂ€ Láº I Má»ŒI Káº¾T LUáº¬N "CHáº¾T" + TINH CHá»ˆNH Táº¬P Sá»NG Láº¦N Ná»®A =====
                // (a) **Báº£n lÆ°u trá»¯ khĂ´ng Ä‘Æ°á»£c biĂªn dá»‹ch**: trong thÆ° má»¥c WS cĂ²n cĂ¡c báº£n chá»¥p theo ngĂ y
                //   `WSCarSv.asmx.20210208.cs` Â· `â€¦20210412.cs` Â· `WSCarSvTab.asmx.20210412.cs`.
                //   Má»Ÿ `HTCWSCarSv.csproj` thĂ¬ `<Compile Include>` **chá»‰ cĂ³ 2 má»¥c** (`WSCarSv.asmx.cs` vĂ  `AssemblyInfo.cs`)
                //   â‡’ ba file kia **KHĂ”NG vĂ o báº£n build**. #478 gá»™p cáº£ chĂºng nĂªn **thá»•i phá»“ng** táº­p sá»‘ng.
                //   Loáº¡i Ä‘Ăºng ba file Ä‘Ă³: **1009 tĂªn** (khĂ´ng pháº£i 1059) Â· **852 Ä‘iá»ƒm vĂ o Â· 1364 kháº£ Ä‘áº¡t Â· 353 cháº¿t**.
                //   â ï¸ `TERP.WSCarSv`/`TERP.WSHTC` lĂ  **website project** (thÆ° má»¥c `App_Code`, khĂ´ng cĂ³ `.csproj`)
                //     â‡’ má»i file trong `App_Code` **Ä‘á»u Ä‘Æ°á»£c biĂªn dá»‹ch** â€” váº«n tĂ­nh lĂ  sá»‘ng.
                //
                // (b) **RĂ  10 tĂªn Ä‘Ă£ bá»‹ ghi lĂ  CHáº¾T** trĂªn táº­p sá»‘ng Ä‘Ă£ sá»­a. Káº¿t quáº£: **9 Ä‘Ăºng, 1 SAI**.
                //   đŸ”´ SAI: `SerCarGet` â€” #458 viáº¿t "báº£n tráº§n khĂ´ng WebMethod nĂ o gá»i â‡’ CHáº¾T". Thá»±c ra nĂ³ **Sá»NG**,
                //     gá»i tá»« `TERP.WSCarSv/App_Code/WSCarSv.cs:12682` (kĂªnh **Ä‘á»‘i tĂ¡c**, khĂ´ng pháº£i kĂªnh web).
                //     â‡’ CĂ¹ng bĂ i há»c #480: nhiá»u báº£n cĂ¹ng sá»‘ng, má»—i báº£n má»™t KĂNH. CĂ¢u "báº£n tráº§n cháº¿t" cá»§a #458 **bá»‹ rĂºt**;
                //     pháº§n port cá»§a #458 (endpoint `/api/servicecars/detail` theo `_New20210816`) **váº«n Ä‘Ăºng** vĂ¬ kĂªnh
                //     web tháº­t sá»± dĂ¹ng báº£n `_New20210816`.
                //   âœ… 9 tĂªn cĂ²n láº¡i xĂ¡c nháº­n CHáº¾T tháº­t: `CommonSignIn2026NC` Â· `SerStockIn/Outâ€¦_New20240115` Â·
                //     `Ser_RO_GetWarranty_V2` Â· `Blt_SerStockInStatusUpdate` Â· `Ser_InvReportBalanceRpt_New20180610` Â·
                //     `â€¦_SumLocation_New20180601` Â· `SerWarrantyAcceptRpt_WH` Â· `Blt_Bulletin_Get_byVin_New20210618`.
                // â ï¸ CĂ´ng cá»¥ dĂ² theo KHOáº¢NG CĂCH chá»¯ ("tĂªn náº±m gáº§n chá»¯ CHáº¾T") cho **9/10 bĂ¡o Ä‘á»™ng giáº£** vĂ¬ tĂªn nĂ y lĂ 
                //   TIá»€N Tá» cá»§a tĂªn kia (`CommonSignIn` vs `CommonSignIn2026NC`). ÄĂ£ pháº£i Ä‘á»c tá»«ng cĂ¢u má»›i káº¿t luáº­n â€”
                //   ghi láº¡i Ä‘á»ƒ khĂ´ng tin con sá»‘ thĂ´ cá»§a cĂ´ng cá»¥ Ä‘Ă³.
                // đŸ“Œ BĂ i há»c: "file cĂ³ trong thÆ° má»¥c" â‰  "file Ä‘Æ°á»£c biĂªn dá»‹ch". Project cĂ³ `.csproj` thĂ¬ pháº£i Ä‘á»c
                //   `<Compile Include>`; website project (`App_Code`) thĂ¬ má»i file Ä‘á»u tĂ­nh.
                deadClaimAudit = new { claimsChecked = 10, confirmedDead = 9, wrongClaims = 1,
                    falseAlarmsFromProximityTool = 9,
                    wrongOne = "SerCarGet â€” song qua TERP.WSCarSv/App_Code" },
                // ===== đŸ”´đŸ”´ #519 **CĂ“ KĂNH VĂ€O THá»¨ NÄ‚M** â€” MĂ” HĂŒNH "Bá»N Dá»° ĂN WS" VáºªN CĂ’N THIáº¾U =====
                // Äi port `RptCrdCardForServiceFortab` (:3656) thĂ¬ tháº¥y **khĂ´ng WS nĂ o gá»i** â‡’ theo mĂ´ hĂ¬nh #481
                //   nĂ³ lĂ  **CHáº¾T**. NhÆ°ng grep toĂ n cĂ¢y thĂ¬ cĂ³ ngÆ°á»i gá»i:
                //   `TERP.HTCService.ClientService/Services/CrdCardService.cs:61` â€” **táº§ng dá»‹ch vá»¥ CLIENT**
                //   (á»©ng dá»¥ng desktop/mĂ¡y tĂ­nh báº£ng gá»i tháº³ng `BizCarSv`, **khĂ´ng qua SOAP**).
                //   â‡’ ÄĂ¢y lĂ  **kĂªnh vĂ o thá»© NÄ‚M**, ngang hĂ ng bá»‘n dá»± Ă¡n WS, mĂ  #478/#481 chÆ°a tá»«ng tĂ­nh.
                // â ï¸ VĂ¬ sao cĂ´ng cá»¥ bá» sĂ³t: `reach.js` chá»‰ báº¯t `_biz.Ten(` â€” kĂªnh nĂ y viáº¿t `biz.Ten(` (**khĂ´ng gáº¡ch
                //   dÆ°á»›i**, biz lĂ  **tham sá»‘ truyá»n vĂ o hĂ m**). Má»™t kĂ½ tá»± khĂ¡c nhau â‡’ máº¥t tráº¯ng má»™t kĂªnh.
                //   ÄĂ£ sá»­a `callRe` thĂ nh `\b_?biz\.` vĂ  cháº¡y láº¡i.
                // đŸ“ **Äo láº¡i toĂ n bá»™**: 4 kĂªnh â†’ `diemVao=852 Â· khaDat=1364 Â· chet=353`
                //                       5 kĂªnh â†’ `diemVao=859 Â· khaDat=**1373** Â· chet=**344**` (Ä‘á»c 116 file, 1016 tĂªn).
                // đŸ”´ **Báº¢Y hĂ m bá»‹ mĂ´ hĂ¬nh cÅ© káº¿t luáº­n CHáº¾T nhÆ°ng thá»±c táº¿ CĂ’N Sá»NG** (kiá»ƒm tá»«ng cĂ¡i báº±ng reach.js
                //   vá»›i táº­p 4 kĂªnh â€” cáº£ báº£y Ä‘á»u tráº£ "KHONG kha dat"):
                //     `CarSv_Ser_CustomerCar_Create_New20220926` (Táº O xe khĂ¡ch hĂ ng â€” hĂ m GHI!) Â·
                //     `Ser_ReceptionF_Reception_New20210727` (tiáº¿p nháº­n â€” hĂ m GHI!) Â· `UploadFile_ForTab` Â·
                //     `Mst_Compartment_Get` Â· `Mst_PlateColor_Get` Â· `Mst_Staff_Get` Â· `RptCrdCardForServiceFortab`.
                //   Hai trong sá»‘ Ä‘Ă³ lĂ  **hĂ m GHI dá»¯ liá»‡u** â€” xoĂ¡ nháº§m/bá» port vĂ¬ tÆ°á»Ÿng cháº¿t lĂ  máº¥t tĂ­nh nÄƒng tháº­t.
                // âª MiniHTC **chÆ°a tá»«ng trĂ­ch dáº«n** báº£y tĂªn nĂ y (grep = 0) â‡’ **khĂ´ng cĂ³ káº¿t luáº­n cÅ© nĂ o pháº£i rĂºt**;
                //   Ä‘Ă¢y lĂ  **kiá»ƒm tra Ă¢m tĂ­nh cĂ³ giĂ¡ trá»‹**: sai sĂ³t cá»§a mĂ´ hĂ¬nh chÆ°a ká»‹p gĂ¢y háº­u quáº£ trong báº£n port.
                // đŸ“Œ BĂ i há»c (há» #453/#478/#481/#509): **má»—i láº§n má»Ÿ rá»™ng táº­p kĂªnh vĂ o láº¡i lĂ²i ra kĂªnh má»›i**.
                //   Quy táº¯c tá»« nay: trÆ°á»›c khi gá»i má»™t hĂ m lĂ  "cháº¿t", pháº£i grep `<Ten>(` trĂªn **toĂ n cĂ¢y**, khĂ´ng chá»‰
                //   trong táº­p kĂªnh Ä‘Ă£ biáº¿t; táº­p kĂªnh lĂ  **giáº£ thiáº¿t**, grep toĂ n cĂ¢y lĂ  **báº±ng chá»©ng**.
                liveSetV4 = new { entryChannels = 5, wsEntryPoints = 859, reachable = 1373, unreachable = 344,
                    fifthChannel = "TERP.HTCService.ClientService (goi biz.Ten( truc tiep, khong qua SOAP)",
                    toolBugFixed = "reach.js callRe chi bat _biz. => bo sot biz.",
                    revivedFromDead = new[] { "CarSv_Ser_CustomerCar_Create_New20220926",
                        "Ser_ReceptionF_Reception_New20210727", "UploadFile_ForTab", "Mst_Compartment_Get",
                        "Mst_PlateColor_Get", "Mst_Staff_Get", "RptCrdCardForServiceFortab" },
                    writeFunctionsAmongRevived = 2,
                    // ===== â ï¸ #521 Sá»¬A Láº I CON Sá» Cá»¦A CHĂNH #519: `citedByMiniHtc = 0` LĂ€ **SAI** =====
                    // #519 grep **Ä‘Ăºng tĂªn Ä‘áº§y Ä‘á»§** cá»§a báº£y hĂ m trong `Program.cs` vĂ  Ä‘Æ°á»£c 0 â‡’ káº¿t luáº­n
                    //   "MiniHTC chÆ°a tá»«ng trĂ­ch dáº«n". Grep **lá»ng** (bá» háº­u tá»‘ ngĂ y, tra theo tĂªn Báº¢NG/MĂ€N) cho
                    //   káº¿t quáº£ khĂ¡c háº³n â€” vĂ¬ báº£n port **viáº¿t táº¯t** tĂªn hĂ m hoáº·c gá»i theo **tĂªn mĂ n WinForm**:
                    //     Â· `CarSv_Ser_CustomerCar_Create_New20220926` â†’ **ÄĂƒ PORT** á»Ÿ #332 (`:41256`), nÆ¡i viáº¿t
                    //       táº¯t lĂ  `â€¦_New20220926` nĂªn grep tĂªn Ä‘áº§y Ä‘á»§ **trÆ°á»£t**. #332 cĂ²n trace Ä‘Ăºng hai Ä‘Æ°á»ng
                    //       LIVE vĂ  chá»‰ ra báº£n 2022 hÆ¡n báº£n 2019 Ä‘Ăºng má»™t cá»™t `PlateColorCode`.
                    //     Â· `Mst_Staff_Get`   â†’ mĂ n `/api/staffmsts` (`:22823`) Ä‘Ă£ cĂ³ (port theo `FrmMst_Staff`).
                    //     Â· `Mst_Compartment_Get` â†’ `/api/compartmentmsts` (`:22791`) Ä‘Ă£ cĂ³.
                    //     Â· `Mst_PlateColor_Get`  â†’ vá»«a port á»Ÿ **#520**.
                    //   â‡’ **Bá»‘n trong báº£y** hĂ m "há»“i sinh" thá»±c ra **Ä‘Ă£ Ä‘Æ°á»£c phá»§**; chá»‰ cĂ²n **ba**:
                    //     `UploadFile_ForTab` (ná»£ táº§ng lÆ°u file, xem `:31943`) Â· `Ser_ReceptionF_Reception_New20210727`
                    //     (MiniHTC cĂ³ `POST /api/receptions` nhÆ°ng **chÆ°a Ä‘á»‘i chiáº¿u** vá»›i báº£n nĂ y) Â·
                    //     `RptCrdCardForServiceFortab` (**thĂ¢n rá»—ng**, xem #517 â€” khĂ´ng cĂ³ gĂ¬ Ä‘á»ƒ port).
                    // đŸ“Œ BĂ i há»c láº·p láº¡i láº§n thá»© hai trong cĂ¹ng phiĂªn (sau #509): **má»™t con sá»‘ grep chá»‰ Ä‘Ăºng báº±ng
                    //   Ä‘á»™ chĂ­nh xĂ¡c cá»§a máº«u tĂ¬m**. #519 tá»± dáº·n "grep toĂ n cĂ¢y má»›i lĂ  báº±ng chá»©ng" rá»“i láº¡i grep
                    //   **tĂªn Ä‘áº§y Ä‘á»§** trong báº£n port â€” mĂ  báº£n port cĂ³ quyá»n viáº¿t táº¯t. Quy táº¯c bá»• sung:
                    //   khi kiá»ƒm "MiniHTC Ä‘Ă£ port chÆ°a", grep theo **TĂN Báº¢NG + TĂN MĂ€N + tĂªn hĂ m ÄĂƒ Cáº®T háº­u tá»‘**,
                    //   Ä‘Ăºng nhÆ° BÆ¯á»C 2 cá»§a quy trĂ¬nh váº«n yĂªu cáº§u.
                    citedByMiniHtc = 4,
                    citedButWithAbbreviatedNames = new[] { "CarSv_Ser_CustomerCar_Create_New20220926 (#332)",
                        "Mst_Staff_Get (/api/staffmsts)", "Mst_Compartment_Get (/api/compartmentmsts)",
                        "Mst_PlateColor_Get (#520)" },
                    stillUnported = new[] { "UploadFile_ForTab", "Ser_ReceptionF_Reception_New20210727",
                        "RptCrdCardForServiceFortab (than rong â€” khong co gi de port)" },
                    correctsOwnClaim = "#519 citedByMiniHtc=0 (grep ten day du bi truot)",
                    supersedes = "#481 liveSetV3 (852/1364/353) â€” do thieu kenh ClientService" },
                liveSetV3 = new { compiledOnlyNames = 1009, archivedFilesExcluded = 3,
                    wsEntryPoints = 852, reachable = 1364, unreachable = 353,
                    supersedes = "#478/#479 (1059/896/1413) â€” do gom ca ban luu tru khong duoc bien dich" },
                deadSuffixReachV2 = new { wsEntryPoints = 896, bizFunctions = 1717, reachable = 1413,
                    unreachable = 304, versionSuffixed = 264, versionReachable = 186, versionDead = 78,
                    citedByMiniHtc = 45, citedAndDead = 5, citedDeadAlreadyFlagged = 5,
                    supersedes = "#452/#453/#456 â€” do chi quet 1/4 project WS" },
                deadSuffixReach = new { wsEntryPoints = 820, bizFunctions = 1717, reachable = 1278,
                    unreachable = 439, xxxReachable = 4, xxxDead = 56,
                    supersedes = "#452 (782/1580/1217/363) â€” do quĂ©t khĂ´ng Ä‘á»‡ quy" },
                // ===== âœ… #456 QUĂ‰T Äáº¾M ÄÆ¯á»¢C: "báº£n cĂ³ háº­u tá»‘ ngĂ y" cĂ³ pháº£i báº£n Ä‘ang cháº¡y khĂ´ng? =====
                // LĂ½ do quĂ©t: Ä‘Ă¢y lĂ  láº§n **thá»© ba** cĂ¹ng má»™t báº«y (#448 Ä‘á»c `â€¦Cavity**xxx**` thay vĂ¬ báº£n tráº§n Â·
                //   #455 port tá»« `CommonSignIn**2026NC**` Ä‘Ă£ cháº¿t Â· #449/#450 vá»›i `â€¦_New20240115`).
                //   Theo luáº­t "gáº·p láº§n thá»© hai thĂ¬ QUĂ‰T Cáº¢ CĂ‚Y", cĂ´ng cá»¥ `_audit/sweepversion.js` (in kĂ¨m Sá» FILE
                //   Ä‘á»c Ä‘Æ°á»£c â€” luáº­t #453) lá»c má»i tĂªn hĂ m biz cĂ³ háº­u tá»‘ phiĂªn báº£n rá»“i Ä‘á»‘i chiáº¿u vá»›i kháº£ Ä‘áº¡t.
                // đŸ“ **264 hĂ m mang háº­u tá»‘ phiĂªn báº£n: 171 kháº£ Ä‘áº¡t Â· 93 CHáº¾T (35%)**.
                //   MiniHTC trĂ­ch dáº«n **36** hĂ m trong sá»‘ Ä‘Ă³ â‡’ **33 sá»‘ng, 3 cháº¿t**:
                //   `SerStockInCreate_New20240115` Â· `SerStockInUpdate_New20240115` Â· `SerStockOutUpdate_New20240115`
                //   â€” cáº£ ba **Ä‘Ă£ Ä‘Æ°á»£c ghi Ä‘Ăºng lĂ  CHáº¾T** á»Ÿ #302/#320/#450 (WS gá»i báº£n TRáº¦N: `_biz.SerStockInCreate(` â€¦).
                // âœ… **Táº¬P ÄĂ“NG â€” 0 chá»— cĂ²n sai**: khĂ´ng cĂ³ hĂ m cháº¿t nĂ o Ä‘ang Ä‘Æ°á»£c port dĂ¹ng nhÆ° luáº­t sá»‘ng.
                //   Ghi láº¡i con sá»‘ Ä‘á»ƒ lÆ°á»£t sau khá»i quĂ©t láº¡i; quĂ©t láº¡i chá»‰ khi cĂ¢y nguá»“n Ä‘á»•i.
                // ===== âœ… #465 QUĂ‰T Äáº¾M ÄÆ¯á»¢C: chá»¯ kĂ½ PROXY cĂ³ khá»›p WebMethod khĂ´ng? =====
                // Dá»±ng sau khi #464 nghi ngá» sai lá»‡ch chá»¯ kĂ½. CĂ´ng cá»¥ `_audit/sweepproxy.js` Ä‘á»c
                //   `Web References/HTCCarSv/Reference.cs` (66287 dĂ²ng) vĂ  `WSCarSv.asmx.cs` (40396 dĂ²ng),
                //   bá» dĂ²ng comment, chá»‰ láº¥y WebMethod **khĂ´ng bá»‹ comment**, rá»“i so **Táº¬P TĂN** tham sá»‘.
                // đŸ“ **728 hĂ m proxy Â· 732 WebMethod Â· 728 tĂªn khá»›p hai bĂªn Â· Lá»†CH = 0**.
                //   â‡’ KhĂ´ng cĂ³ hĂ m nĂ o proxy vĂ  mĂ¡y chá»§ lá»‡ch tham sá»‘. Giáº£ thuyáº¿t cá»§a #464 **bá»‹ bĂ¡c bá» báº±ng sá»‘ liá»‡u**.
                // ===== đŸ”´ #467 QUĂ‰T Cáº¢ Há»Œ `_WH`: "báº£n kho chá»‰ khĂ¡c CSDL" lĂ  **SAI á» 1/3 Sá» CA** =====
                // LĂ½ do quĂ©t: #462 káº¿t luáº­n `Ser_CustomerCare_GetNew_WH` chá»‰ khĂ¡c **cÆ¡ sá»Ÿ dá»¯ liá»‡u**, rá»“i lÆ°á»£t nĂ y
                //   `Ser_InvReportInsuranceDebitRpt_WH` **cÅ©ng tháº¿** (29/29 dĂ²ng SQL trĂ¹ng khĂ­t) â‡’ gáº·p láº§n thá»© hai
                //   thĂ¬ **quĂ©t cáº£ cĂ¢y** thay vĂ¬ tá»•ng quĂ¡t hoĂ¡ tá»« hai ca (luáº­t #441).
                // CĂ´ng cá»¥ `_audit/sweepwh.js` (in kĂ¨m sá»‘ file Ä‘á»c â€” luáº­t #453): cáº¯t thĂ¢n tá»«ng hĂ m, giá»¯ **chá»‰ dĂ²ng SQL**,
                //   chuáº©n hoĂ¡ (bá» tiá»n tá»‘ chĂ©o-DB Â· bá» háº­u tá»‘ `_WH` Â· `with(nolock)`â†’`--//[mylock]` Â· bá» chĂº thĂ­ch
                //   Ä‘uĂ´i `--â€¦` Â· `(1=1)`â†’`1=1` Â· gom khoáº£ng tráº¯ng Â· háº¡ chá»¯ thÆ°á»ng) rá»“i so hai chuá»—i.
                // đŸ“ **91 hĂ m `_WH`, cáº£ 91 Ä‘á»u cĂ³ báº£n gá»‘c cĂ¹ng tĂªn. GIá»NG Há»†T: 64. KHĂC: 27.**
                //   â‡’ Giáº£ Ä‘á»‹nh "báº£n kho chá»‰ Ä‘á»•i CSDL" **Ä‘Ăºng khoáº£ng 2/3**, KHĂ”NG pháº£i luáº­t chung.
                //     Má»—i láº§n port má»™t nhĂ¡nh `_WH` váº«n pháº£i DIFF, khĂ´ng Ä‘Æ°á»£c suy tá»« ca trÆ°á»›c.
                // â ï¸ **27 lĂ  Cáº¬N TRĂN, khĂ´ng pháº£i sá»‘ Ä‘Ă£ xĂ¡c nháº­n**: trong Ä‘Ă³ **10 cáº·p cĂ³ Sá» DĂ’NG SQL Báº°NG NHAU**
                //   vĂ  hai ca Ä‘Ă£ soi tay (`Ser_CustomerCare_GetNew_WH` 95/96 Â· `Ser_InvReportInsuranceDebitRpt_WH`)
                //   hoĂ¡ ra **chá»‰ khĂ¡c chĂº thĂ­ch/khoáº£ng tráº¯ng** â‡’ bá»™ chuáº©n hoĂ¡ cĂ²n sĂ³t. NĂ³i "27 hĂ m khĂ¡c luáº­t" lĂ 
                //   **over-claim**; nĂ³i Ä‘Ăºng lĂ  "27 cáº·p Cáº¦N SOI, 17 trong sá»‘ Ä‘Ă³ lá»‡ch cáº£ sá»‘ dĂ²ng nĂªn kháº£ nÄƒng cao lĂ  tháº­t".
                // đŸ”´ NhĂ³m lá»‡ch NHIá»€U nháº¥t (sá»‘ dĂ²ng SQL gá»‘câ†’_WH) â€” Ä‘Ă¢y lĂ  ná»£ port cĂ³ tĂªn:
                //   `SerStockOutSearch_WH` 46â†’**80** Â· `Ser_ROWarrantyReport_Get_WH` 75â†’**50** Â·
                //   `Ser_CustomerCar_Get_WH` 105â†’**92** Â· `Ser_Part_OrderGet_StatusList_WH` 91â†’**81** Â·
                //   `Ser_InvReportCusDebitRpt_WH` 43â†’**36** Â· `Ser_InvReportPartTopVariationPrice_WH` 19â†’**12** Â·
                //   `Ser_CampaignMarketing_Get_WH` 55â†’**63** Â· `SerROInvoiceBill_WH` 43â†’**52**.
                //   â‡’ Báº£n kho **THĂM hoáº·c Bá»T háº³n khá»‘i SQL**, khĂ´ng chá»‰ Ä‘á»•i tĂªn CSDL.
                // ===== đŸ”´đŸ”´ #468 ÄO Láº I Há»Œ `_WH`: #467 GHĂ‰P SAI Cáº¶P =====
                // Sai á»Ÿ Ä‘Ă¢u: `sweepwh.js` ghĂ©p `X_WH` vá»›i **tĂªn tráº§n `X`**. NhÆ°ng báº£n MAIN Ä‘ang cháº¡y thÆ°á»ng mang
                //   háº­u tá»‘ ngĂ y, cĂ²n tĂªn tráº§n lĂ  **báº£n cháº¿t**. Ca lá»™ ra: `SerStockOutSearch_WH` bá»‹ bĂ¡o "46â†’80";
                //   thá»±c táº¿ WS gá»i `SerStockOutSearch_New20180623`, vĂ  so Ä‘Ăºng cáº·p thĂ¬ **80/80 â€” GIá»NG Há»†T**.
                //   â‡’ Má»™t pháº§n "khĂ¡c biá»‡t" cá»§a #467 lĂ  **giáº£**, do so vá»›i báº£n cháº¿t.
                // CĂ´ng cá»¥ má»›i `_audit/sweepwh2.js`: vá»›i má»—i `X_WH` láº¥y má»i á»©ng viĂªn `X` vĂ  `X_New########`, **Æ°u tiĂªn
                //   báº£n Ä‘Æ°á»£c WebMethod gá»i** (826 hĂ m biz cĂ³ WS gá»i), rá»“i má»›i so SQL Ä‘Ă£ chuáº©n hoĂ¡.
                // đŸ“ **91 cáº·p, ghĂ©p Ä‘á»§ 91 Â· GIá»NG Há»†T 44 Â· KHĂC 47** (trong Ä‘Ă³ **37 lá»‡ch cáº£ sá»‘ dĂ²ng SQL**).
                //   â‡’ Con sá»‘ Ä‘Ăºng **xáº¥u hÆ¡n** #467 tÆ°á»Ÿng: chá»‰ `48%` báº£n kho trĂ¹ng luáº­t vá»›i báº£n chĂ­nh.
                //
                // đŸ”´ HĂŒNH Dáº NG Cá»¦A SAI Lá»†CH â€” **báº£n `_WH` Tá»¤T Háº¬U so vá»›i báº£n chĂ­nh**, khĂ´ng pháº£i khĂ¡c thiáº¿t káº¿:
                //   `Report_KPIGet_Real` 344â†’**232** Â· `Ser_ROWarrantyReport_Get` 77â†’**50** Â·
                //   `SerWarrantyAcceptRpt` 90â†’**73** Â· `Ser_ROWarrantyReportHTMV_Get` 99â†’**90** Â·
                //   `Ser_App_GetStatusList01` 46â†’**30** Â· `Ser_InvReportTotalStockOutRpt` 15â†’**5**.
                //   CĂ¡c báº£n chĂ­nh Ä‘á»u lĂ  `_New2023â€¦` â‡’ **Ä‘á»£t sá»­a 2023 KHĂ”NG Ä‘Æ°á»£c chĂ©p sang nhĂ¡nh kho**.
                //   â‡’ MĂ n "tra cáº£ lá»‹ch sá»­ / báº£n kho" Ä‘ang tráº£ sá»‘ tĂ­nh theo **bá»™ luáº­t CÅ¨**. ÄĂ¢y lĂ  ná»£ há»‡ thá»‘ng,
                //     khĂ´ng pháº£i ná»£ cá»§a má»™t mĂ n.
                // âª Hai ca Ä‘i NGÆ¯á»¢C (báº£n chĂ­nh gáº§n nhÆ° rá»—ng SQL, `_WH` má»›i lĂ  báº£n Ä‘áº§y Ä‘á»§):
                //   `Rpt_DMSSer_Chart_ThongKeBaoHanh` 2â†’**59** Â· `Rpt_DMSSer_Warranty_MainPart` 2â†’**25**
                //   â‡’ báº£n chĂ­nh lĂ  **vá» bá»c**, pháº£i Ä‘á»c tiáº¿p má»›i tháº¥y SQL (Ä‘Ăºng cáº£nh bĂ¡o "biz cĂ³ thá»ƒ chá»‰ lĂ  Vá» Bá»ŒC").
                // ===== đŸ”´đŸ”´ #471 ÄO Láº¦N THá»¨ BA â€” #468 Má»I Sá»¬A Má»˜T Ná»¬A =====
                // #468 Ä‘Ă£ biáº¿t "báº£n chĂ­nh cĂ³ thá»ƒ mang háº­u tá»‘ ngĂ y", nĂªn chá»n MAIN theo táº­p hĂ m Ä‘Æ°á»£c WS gá»i.
                //   NhÆ°ng **phĂ­a `_WH` cÅ©ng cĂ³ háº­u tá»‘ ngĂ y** â€” cĂ¢y nguá»“n cĂ³ **51 hĂ m `X_WH_New########`** â€”
                //   vĂ  `X_WH` tráº§n thÆ°á»ng **cÅ©ng lĂ  báº£n cháº¿t**. #468 váº«n so báº£n chĂ­nh Sá»NG vá»›i báº£n kho CHáº¾T.
                // Ca lá»™ ra: `SerWarrantyAcceptRpt`. #468 bĂ¡o 90â†’73; nhÆ°ng WS gá»i `SerWarrantyAcceptRpt_WH_New20230417`,
                //   cĂ²n `SerWarrantyAcceptRpt_WH` tráº§n **khĂ´ng WebMethod nĂ o gá»i**. So Ä‘Ăºng cáº·p Sá»NGâ€“Sá»NG thĂ¬
                //   hai bĂªn **GIá»NG NHAU** (má»™t lÆ°á»£t trÆ°á»›c Ä‘Ă£ Ä‘á»c tay vĂ  ghi "45 dĂ²ng lá»‡ch, khĂ´ng dĂ²ng nĂ o lá»‡ch nghiá»‡p vá»¥").
                // CĂ´ng cá»¥ `_audit/sweepwh3.js`: chá»n **cáº£ hai phĂ­a** theo táº­p WS-gá»i; phĂ­a nĂ o khĂ´ng cĂ³ báº£n sá»‘ng thĂ¬
                //   **bá» qua, khĂ´ng Ä‘oĂ¡n**.
                // đŸ“ **93 base cĂ³ biáº¿n thá»ƒ `_WH` Â· 88 so Ä‘Æ°á»£c (cáº£ hai phĂ­a Ä‘á»u sá»‘ng) Â· 5 bá» qua**
                //     **Â· GIá»NG Há»†T 62 Â· KHĂC 26 (chá»‰ 12 lá»‡ch sá»‘ dĂ²ng)**.
                //   â‡’ Ná»£ "nhĂ¡nh kho tá»¥t háº­u" **NHá» HÆ N NHIá»€U** so vá»›i #468 cĂ´ng bá»‘ (45 khĂ¡c/37 lá»‡ch).
                //     Pháº§n lá»›n "khĂ¡c biá»‡t" cá»§a #467 vĂ  #468 lĂ  **giáº£, do ghĂ©p vá»›i báº£n cháº¿t**.
                // đŸ”´ 12 ca lá»‡ch THáº¬T, vĂ  hĂ¬nh dáº¡ng **ngÆ°á»£c** vá»›i káº¿t luáº­n vá»™i cá»§a #468: nhĂ³m lá»‡ch máº¡nh nháº¥t lĂ 
                //   báº£n kho **Lá»N HÆ N** báº£n chĂ­nh â€” `Ser_InvReportBalanceRpt` 19â†’**41** Â·
                //   `Ser_InvReportBalanceRpt_SumLocation` 23â†’**45** Â· `Ser_InventoryReport_InOutBalance` 67â†’**89** Â·
                //   `Ser_CampaignMarketing_Get` 55â†’**63**. NhĂ³m báº£n chĂ­nh lá»›n hÆ¡n: `Ser_CustomerCar_Get` 105â†’92 Â·
                //   `Ser_Part_OrderGet_StatusList` 91â†’81 Â· `Ser_App_GetStatusList01` 46â†’37 Â· `Ser_InvReportCusDebitRpt` 43â†’36.
                //   â‡’ **KhĂ´ng cĂ³ má»™t chiá»u "tá»¥t háº­u" chung**; pháº£i soi tá»«ng cáº·p. CĂ¢u "Ä‘á»£t sá»­a 2023 khĂ´ng chĂ©p sang
                //     nhĂ¡nh kho" cá»§a #468 **bá»‹ rĂºt** â€” nĂ³ dá»±a trĂªn cĂ¡c cáº·p ghĂ©p sai.
                // đŸ“Œ BĂ i há»c Ä‘o (láº§n thá»© Báº¢Y cá»§a há» lá»—i nĂ y): khi hai phĂ­a Ä‘á»u cĂ³ biáº¿n thá»ƒ phiĂªn báº£n thĂ¬ pháº£i
                //   chá»n báº£n sá»‘ng **CHO Cáº¢ HAI PHĂA**, vĂ  **bá» qua** cáº·p thiáº¿u báº£n sá»‘ng thay vĂ¬ láº¥y Ä‘áº¡i.
                // ===== â ï¸ #475 Cáº¢NH BĂO Äá»ŒC Sá»: `sqlIdentical`/`differing` dÆ°á»›i Ä‘Ă¢y Ä‘áº¿m **SQL VIáº¾T THáº²NG** =====
                // CĂ¢y nguá»“n sinh SQL báº±ng macro `zzB_â€¦_zzE` + `StringUtils.Replace` (**78 chá»—** á»Ÿ `Inventory.Report.cs`,
                //   **71 chá»—** á»Ÿ `WH.cs`). HĂ m dĂ¹ng macro chá»‰ Ä‘á»ƒ láº¡i **má»™t dĂ²ng giá»¯ chá»—** â‡’ phĂ©p Ä‘áº¿m coi nhÆ° "thiáº¿u".
                // QuĂ©t riĂªng dáº¥u hiá»‡u tá»“n-Ä‘áº§u-ká»³ (`_audit/sweepopen.js`, dá»±a trĂªn chá»¯ viáº¿t tháº³ng): 88 cáº·p so Ä‘Æ°á»£c â€”
                //   **cáº£ hai cĂ³ 1 Â· CHá»ˆ `_WH` cĂ³ 2 Â· chá»‰ MAIN cĂ³ 0 Â· cáº£ hai khĂ´ng 85**. Hai ca "chá»‰ `_WH`" chĂ­nh lĂ 
                //   `Ser_InvReportBalanceRpt` vĂ  `â€¦_SumLocation` â€” vĂ  Ä‘á»c tay thĂ¬ báº£n chĂ­nh **CĂ“** khá»‘i Ä‘Ă³ qua macro.
                //   â‡’ Chá»‰ sá»‘ nĂ y **KHĂ”NG káº¿t luáº­n Ä‘Æ°á»£c** "báº£n kho lĂ m thĂªm"; nĂ³ chá»‰ nĂ³i "viáº¿t tháº³ng hay khĂ´ng".
                openingBalanceSweep = new { comparablePairs = 88, bothInline = 1, whInlineOnly = 2,
                    mainInlineOnly = 0, neitherInline = 85,
                    caveat = "Dem chu SQL VIET THANG; ban chinh dung macro zzB_..._zzE nen khoi bi coi la thieu." },
                // ===== âœ… #476 CĂ”NG Cá»¤ ÄĂƒ BIáº¾T Äáº¾M MACRO â€” con sá»‘ nĂ o cĂ²n dĂ¹ng Ä‘Æ°á»£c =====
                // NĂ¢ng  vĂ  : má»—i láº§n so Ä‘á»u in thĂªm 
                //   (sá»‘ dĂ²ng giá»¯ chá»— ). Nhá» váº­y chá»— nĂ o khĂ´ng so Ä‘Æ°á»£c lĂ  **nhĂ¬n tháº¥y ngay**,
                //   khĂ´ng cĂ²n im láº·ng nhÆ° #472/#473.
                // đŸ“ Trong **26 cáº·p KHĂC** cá»§a #471: **12 cáº·p cĂ³ dĂ¹ng macro** â‡’ sá»‘ dĂ²ng SQL cá»§a chĂºng
                //   **khĂ´ng so sĂ¡nh Ä‘Æ°á»£c**; chá»‰ **14 cáº·p khĂ´ng macro** má»›i lĂ  á»©ng viĂªn lá»‡ch tháº­t.
                // VĂ­ dá»¥ rĂµ:  â€” main ,  
                //   â‡’ báº£n chĂ­nh **tiĂªm nhiá»u khá»‘i hÆ¡n**, nĂªn con sá»‘ 67â†’89 KHĂ”NG chá»©ng minh Ä‘iá»u gĂ¬.
                // ===== đŸ”´đŸ”´ #478 Gá»C Cá»¦A Má»ŒI PHĂ‰P ÄO LIVENESS Bá» SAI: TĂ”I CHá»ˆ QUĂ‰T **Má»˜T** PROJECT WS =====
                // CĂ¢y nguá»“n cĂ³ **Bá»N** project web-service gá»i táº§ng biz, khĂ´ng pháº£i má»™t:
                //   `HTCWSCarSv` (830 tĂªn) Â· `HTCWSCarSvTab` (97) Â· `TERP.WSCarSv` (436) Â· `TERP.WSHTC` (162).
                //   Há»£p láº¡i = **1059 tĂªn hĂ m biz Ä‘Æ°á»£c gá»i**, so vá»›i **830** mĂ  #452/#456/#468/#471 dĂ¹ng
                //   â‡’ táº­p "hĂ m sá»‘ng" bá»‹ **thiáº¿u 229 tĂªn (22%)**.
                // đŸ”´ Há»† QUáº¢ Cá»¤ THá»‚ â€” **rĂºt má»™t káº¿t luáº­n cá»§a #461**: á»Ÿ Ä‘Ă³ tĂ´i viáº¿t cá»¥m `Blt_Bulletin_Get_byVin`
                //   "cĂ³ 4 báº£n, WS chá»‰ gá»i báº£n 2022-11-14 â‡’ ba báº£n kia cháº¿t". Kiá»ƒm trĂªn Cáº¢ Bá»N project:
                //     Â· `Blt_Bulletin_Get_byVin`            â† `TERP.WSCarSv`
                //     Â· `â€¦_New20180625`                     â† `HTCWSCarSv`
                //     Â· `â€¦_New20191104`                     â† `HTCWSCarSvTab`   â‡ **Sá»NG**, khĂ´ng pháº£i cháº¿t
                //     Â· `â€¦_New20210618`                     â† tháº­t sá»± CHáº¾T
                //     Â· `â€¦_New20221114`                     â† `HTCWSCarSv`
                //   â‡’ **4/5 báº£n Ä‘á»u sá»‘ng**, má»—i báº£n phá»¥c vá»¥ má»™t KĂNH khĂ¡c nhau (web Â· mĂ¡y tĂ­nh báº£ng Â· Ä‘á»‘i tĂ¡c).
                //     CĂ¢u "ba báº£n kia cháº¿t" cá»§a #461 **bá»‹ rĂºt**; pháº§n port cá»§a #461 (bá»™ lá»c DateExpired) váº«n Ä‘Ăºng.
                // âœ… ÄĂ£ sá»­a Gá»C: `_audit/reach.js`, `sweepversion.js`, `sweepwh3.js`, `sweepopen.js` nay nháº­n
                //   **danh sĂ¡ch thÆ° má»¥c WS** (phĂ¢n cĂ¡ch báº±ng dáº¥u pháº©y) vĂ  in sá»‘ file + sá»‘ tĂªn Ä‘Ă£ Ä‘á»c.
                // đŸ“ Äo láº¡i há» `_WH` vá»›i táº­p sá»‘ng Ä‘áº§y Ä‘á»§: **89 cáº·p so Ä‘Æ°á»£c Â· GIá»NG Há»†T 60 Â· KHĂC 29**
                //   (15 lá»‡ch sá»‘ dĂ²ng, 12 cáº·p dĂ­nh macro).
                // â ï¸ CĂ²n má»™t Ä‘iá»ƒm CHÆ¯A cháº¯c, ghi rĂµ thay vĂ¬ láº¥p liáº¿m: khi **cáº£ báº£n tráº§n láº«n báº£n `_Newâ€¦` Ä‘á»u sá»‘ng**
                //   (má»—i cĂ¡i phá»¥c vá»¥ má»™t kĂªnh), "báº£n chĂ­nh" lĂ  báº£n NĂ€O phá»¥ thuá»™c kĂªnh Ä‘ang xĂ©t â‡’ so má»™t cáº·p duy nháº¥t
                //   lĂ  chÆ°a Ä‘á»§. CĂ´ng cá»¥ hiá»‡n chá»n báº£n nhiá»u dĂ²ng SQL nháº¥t â€” **má»™t heuristic**, khĂ´ng pháº£i chĂ¢n lĂ½.
                liveSetFix = new { wsProjects = 4, namesHTCWSCarSv = 830, namesAllProjects = 1059,
                    missedBefore = 229, whPairsRecomputed = 89, sqlIdentical = 60, differing = 29 },
                // ===== âœ… #484 PHĂ‚N LOáº I 23 Cáº¶P `_WH` CĂ’N Lá»†CH (macro-free, táº­p sá»‘ng Ä‘Ă£ sá»­a á»Ÿ #481) =====
                // đŸ“ **76 cáº·p macro-free so Ä‘Æ°á»£c Â· GIá»NG Há»†T 53 Â· Cáº¦N SOI 23.**
                // ÄĂ£ soi tay vĂ  **Ä‘Ă³ng 4 ca**:
                //   âœ… `Ser_Part_OrderGet_StatusList` (91â†’81): Main gom `#tbl_Ser_Part_Order_SumTotal`
                //     (`group by OrderPartID, OrderNO`, `where(1=1)`) rá»“i LEFT join; `_WH` dĂ¹ng **truy váº¥n con tÆ°Æ¡ng quan**
                //     `(select sum(t.DeliveryQuantity) â€¦ where t.OrderPartID = si.OrderPartID)`.
                //     Bá»™ lá»c chá»‰ giá»›i háº¡n **ÄÆ N**, khĂ´ng giá»›i háº¡n **DĂ’NG** â‡’ tá»•ng má»—i Ä‘Æ¡n **nhÆ° nhau**;
                //     Ä‘Æ¡n khĂ´ng cĂ³ dĂ²ng nĂ o thĂ¬ cáº£ hai Ä‘á»u ra `NULL`. â‡’ **Lá»‡ch HIá»†U NÄ‚NG, khĂ´ng lá»‡ch sá»‘.**
                //   âœ… `Ser_CustomerCar_Get` (105â†’92): cĂ¹ng Ä‘Ăºng khuĂ´n Ä‘Ă³, Ä‘Ă£ Ä‘Ă³ng á»Ÿ #480.
                //   âœ… `Ser_CampaignMarketing_Get` (55â†’63): báº£ng káº¿t quáº£ phá»¥, Ä‘Ă£ port á»Ÿ #482.
                //   âª `Rpt_SerCamMarketingHTC_Summary` vĂ  `Rpt_Ser_ReceptionF_SumQtyRecepForTab`: **main-only 0 /**
                //     **wh-only 0** â‡’ hai táº­p dĂ²ng SQL **báº±ng nhau**, chá»‰ khĂ¡c THá»¨ Tá»° xuáº¥t hiá»‡n â‡’ cosmetic.
                //   â‡’ CĂ²n **18 cáº·p** thá»±c sá»± pháº£i Ä‘á»c tay.
                //
                // â ï¸ THĂ€NH THáº¬T Vá»€ CĂ”NG Cá»¤: tĂ´i cĂ³ viáº¿t bá»™ phĂ¢n loáº¡i tá»± Ä‘á»™ng "Main dĂ¹ng báº£ng táº¡m â†” `_WH` dĂ¹ng truy váº¥n
                //   con" (`_audit/sweeprewrite.js`) â€” nĂ³ tráº£ **0 cáº·p**, tá»©c **KHĂ”NG nháº­n ra** ngay cáº£ hai ca tĂ´i vá»«a xĂ¡c
                //   nháº­n báº±ng tay (dĂ²ng `inner join Ser_Part_OrderDetail` khĂ´ng khá»›p máº«u "báº£ng táº¡m"). Váº­y con sá»‘ phĂ¢n
                //   loáº¡i á»Ÿ Ä‘Ă¢y lĂ  **do Ä‘á»c tay**, khĂ´ng pháº£i do cĂ´ng cá»¥. Giá»¯ cĂ´ng cá»¥ láº¡i nhÆ°ng **khĂ´ng dĂ¹ng sá»‘ cá»§a nĂ³**.
                //   đŸ“Œ ÄĂ¢y lĂ  láº§n thá»© chĂ­n cá»§a há» lá»—i ÄO â€” láº§n nĂ y tĂ´i báº¯t Ä‘Æ°á»£c TRÆ¯á»C khi bĂ¡o cĂ¡o, nhá» Ä‘Ă£ soi tay trÆ°á»›c.
                // ===== âª #485 ÄĂ“NG CA `Ser_RO_Get` (main-only 4 / wh-only 4) â€” HAI Lá»I VIáº¾T, CĂ™NG Má»˜T Táº¬P =====
                // Main (`BizCarSv.Service.RO.cs:32`) lá»c báº±ng `where exists (select ROID from ser_RO ro join ser_Customer`
                //   `cus â€¦ join ser_car car â€¦ and ro0.ROID = ro.ROID + 6 má»‡nh Ä‘á» zzzzâ€¦)`.
                // `_WH` (`BizCarSv.zzzzCode.cs:7277`) dá»±ng `select distinct ro.ROID into #tbl_ser_RO_Filter` vá»›i **Ä‘Ăºng
                //   hai phĂ©p ná»‘i vĂ  Ä‘Ăºng sĂ¡u má»‡nh Ä‘á» Ä‘Ă³**, rá»“i `inner join` láº¡i.
                //   âª Báº£ng táº¡m chá»‰ chá»©a **má»™t cá»™t ROID** vĂ  cĂ³ `distinct` â‡’ **khĂ´ng ná»Ÿ dĂ²ng**; `EXISTS` cÅ©ng khĂ´ng.
                //     â‡’ **CĂ¹ng má»™t táº­p ROID.** KhĂ¡c biá»‡t lĂ  **lá»‘i viáº¿t**, khĂ´ng pháº£i nghiá»‡p vá»¥.
                // â ï¸ KhĂ¡c tháº­t duy nháº¥t: Main ná»‘i `ser_car` **chĂ©o CSDL** (`[@strDBName_CommonCenter].[dbo].ser_car`),
                //   báº£n kho ná»‘i báº£ng **cá»¥c bá»™** â€” Ä‘Ăºng khuĂ´n Ä‘á»‹nh tuyáº¿n CSDL Ä‘Ă£ gáº·p á»Ÿ #462.
                // đŸ”´ **Lá»–I CHUNG Cá»¦A Cáº¢ HAI Báº¢N** (khĂ´ng pháº£i lá»‡ch giá»¯a hai báº£n): `select @ROID = ro0.ROID` láº¥y giĂ¡ trá»‹
                //   tá»« má»™t truy váº¥n **NHIá»€U DĂ’NG, KHĂ”NG ORDER BY** â‡’ `@ROID` nháº­n **má»™t dĂ²ng báº¥t ká»³**.
                //   âª á» Ä‘Ă¢y **vĂ´ háº¡i** vĂ¬ giĂ¡ trá»‹ chá»‰ dĂ¹ng cho `IF not @ROID IS NULL` (kiá»ƒm tra Tá»’N Táº I), khĂ´ng dĂ¹ng
                //     lĂ m khoĂ¡ Ä‘á»c dá»¯ liá»‡u. Ghi láº¡i nhÆ° **kiá»ƒm tra Ă¢m tĂ­nh cĂ³ lĂ½ do**, Ä‘á»ƒ lÆ°á»£t sau khá»i bĂ¡o Ä‘á»™ng láº¡i.
                //   â‡’ NhÆ°ng náº¿u lÆ°á»£t nĂ o tháº¥y khuĂ´n `select @X = â€¦` mĂ  giĂ¡ trá»‹ **Ä‘Æ°á»£c dĂ¹ng tiáº¿p**, thĂ¬ Ä‘Ă³ lĂ  báº«y #411 tháº­t.
                // â‡’ Trá»« ca nĂ y khá»i hĂ ng Ä‘á»£i: **cĂ²n 17 cáº·p** pháº£i Ä‘á»c tay.
                roGetPairClosed = new { equivalentSets = true, differenceIsQueryForm = true,
                    mainUsesCrossDbSerCar = true, sharedScalarPickWithoutOrderBy = true,
                    harmlessBecauseExistenceCheckOnly = true },
                // ===== âœ… #494 Bá» THĂM Má»˜T Lá»P NHIá»„U: `inner join` â‰¡ `join` =====
                // Ca lá»™ ra: `Ser_RO_ReportResult_Revenue` bá»‹ xáº¿p "lá»‡ch 15/15 dĂ²ng", nhÆ°ng Ä‘á»c ra thĂ¬ pháº§n lá»›n lĂ 
                //   báº£n chĂ­nh viáº¿t `inner join` cĂ²n báº£n kho viáº¿t `join` â€” **cĂ¹ng nghÄ©a trong T-SQL**.
                //   Sau khi chuáº©n hoĂ¡, cáº·p nĂ y cĂ²n **3/3 dĂ²ng**, vĂ  cáº£ ba chá»‰ khĂ¡c **vá»‹ trĂ­ dáº¥u ngoáº·c/khoáº£ng tráº¯ng**
                //   (`(select â€¦` vs `select â€¦` Â· `,(select` vs `, ( select`) â‡’ **tÆ°Æ¡ng Ä‘Æ°Æ¡ng**. ÄĂ³ng thĂªm má»™t ca.
                // đŸ“ Sweep sau khi thĂªm chuáº©n hoĂ¡: **88 cáº·p so Ä‘Æ°á»£c Â· GIá»NG Há»†T 60 Â· KHĂC 28**
                //   (15 lá»‡ch sá»‘ dĂ²ng Â· 12 cáº·p dĂ­nh macro).
                // đŸ“Œ ÄĂ¢y lĂ  **lá»›p nhiá»…u thá»© ba** Ä‘Ă£ gá»¡ (sau dáº¥u `--//[mylock]` vĂ  chĂº thĂ­ch Ä‘uĂ´i `--â€¦`).
                //   Má»—i láº§n gá»¡ má»™t lá»›p, danh sĂ¡ch "cáº§n soi" ngáº¯n láº¡i mĂ  **khĂ´ng pháº£i Ä‘á»c thĂªm hĂ m nĂ o**
                //   â‡’ luĂ´n gá»¡ nhiá»…u TRÆ¯á»C khi ngá»“i Ä‘á»c tay.
                innerJoinNormalized = true,

                // ===== đŸ”´ #495 HAI GIá»I Háº N Cá»¦A CĂ”NG Cá»¤ SO SĂNH â€” ghi rĂµ thay vĂ¬ Ä‘á»ƒ nĂ³ nĂ³i dá»‘i tiáº¿p =====
                // Ca kiá»ƒm: `Ser_InvReportPartMinQuantity` bá»‹ sweep xáº¿p "lá»‡ch 28 â†’ 9 dĂ²ng".
                //
                // đŸ”´ (1) **CHá»ŒN "Báº¢N CHĂNH" SAI KĂNH**. Cáº£ hai báº£n Ä‘á»u Sá»NG, má»—i báº£n má»™t kĂªnh:
                //     `Ser_InvReportPartMinQuantity_New20181027` â† `HTCWSCarSv`      (kĂªnh WEB)
                //     `Ser_InvReportPartMinQuantity` (tráº§n)      â† `TERP.WSCarSv`    (kĂªnh Äá»I TĂC)
                //   CĂ´ng cá»¥ chá»n báº£n **nhiá»u dĂ²ng SQL nháº¥t** â‡’ vá»› pháº£i báº£n Ä‘á»‘i tĂ¡c rá»“i so vá»›i báº£n kho â‡’ sá»‘ vĂ´ nghÄ©a.
                //   So **Ä‘Ăºng cáº·p cĂ¹ng kĂªnh** (`_New20181027` vs `_WH_New20181027`): **9/9 dĂ²ng, macro 6/6, GIá»NG Há»†T**.
                //   đŸ“Œ Khi cáº£ báº£n tráº§n láº«n báº£n háº­u-tá»‘ cĂ¹ng sá»‘ng, "báº£n chĂ­nh" **phá»¥ thuá»™c KĂNH** â€” khĂ´ng cĂ³ má»™t
                //     lá»±a chá»n Ä‘Ăºng duy nháº¥t, nĂªn má»i con sá»‘ cá»§a sweep pháº£i Ä‘á»c kĂ¨m cĂ¢u há»i "so vá»›i kĂªnh nĂ o?".
                //
                // đŸ”´ (2) **CĂ”NG Cá»¤ CHá»ˆ Äá»ŒC SQL, KHĂ”NG Äá»ŒC GUARD C#**. Cáº·p trĂªn SQL giá»‘ng há»‡t, nhÆ°ng thĂ¢n C# thĂ¬:
                //     báº£n chĂ­nh cĂ³ **2** láº§n `TConst.HTCConst.HTC_WareHouse` Â· báº£n `_WH` cĂ³ **0**
                //   â‡’ chá»‰ báº£n chĂ­nh **káº¹p má»‘c ngĂ y vá» 2017-12-31** â€” Ä‘Ăºng nhÆ° #422 Ä‘Ă£ káº¿t luáº­n báº±ng cĂ¡ch **Ä‘áº¿m chuá»—i
                //     trong toĂ n thĂ¢n hĂ m**, khĂ´ng pháº£i báº±ng diff SQL. â‡’ **#422 váº«n Ä‘Ăºng**, vĂ  nĂ³ Ä‘Ăºng *nhá»* dĂ¹ng
                //     phĂ©p Ä‘o khĂ¡c. Diff SQL mĂ  bĂ¡o "giá»‘ng há»‡t" **khĂ´ng** káº¿t luáº­n Ä‘Æ°á»£c "hai báº£n hĂ nh xá»­ nhÆ° nhau".
                //   đŸ“Œ Luáº­t: sau khi diff SQL, pháº£i **Ä‘áº¿m thĂªm cĂ¡c má»‘c trong thĂ¢n C#** (háº±ng, guard, `throw`,
                //     `Convert`) rá»“i má»›i nĂ³i hai báº£n tÆ°Æ¡ng Ä‘Æ°Æ¡ng.
                // ===== đŸ”´đŸ”´ #496 CĂ”NG Cá»¤ Má»I `_audit/diffguard.js` â€” SO **PHáº¦N C#**, KHĂ”NG CHá»ˆ SQL =====
                // Dá»±ng Ä‘á»ƒ bá»‹t Ä‘Ăºng lá»— há»•ng #495 nĂªu: Ä‘áº¿m cĂ¡c má»‘c trong thĂ¢n hĂ m (`throw` Â· `Check*` Â· háº±ng `TConst.*`
                //   Â· `Convert.To*` Â· `if (` Â· `.AddDays/Months` Â· `SaveData/ExecNonQuery`), ghĂ©p **cĂ¹ng háº­u tá»‘**
                //   Ä‘á»ƒ khĂ´ng láº«n kĂªnh (luáº­t #495).
                // đŸ“ **86 cáº·p cĂ¹ng-kĂªnh Â· má»‘c C# GIá»NG Há»†T 76 Â· KHĂC 10.**
                //
                // đŸ”´ **Tá»”NG QUĂT HOĂ #422 Tá»ª 1 LĂN 5 BĂO CĂO**: chá»¯ kĂ½ `TConstHang 2/0` + `ifGuard 2/1` chĂ­nh lĂ 
                //   **khá»‘i káº¹p má»‘c ngĂ y `HTC_WareHouse` ("2017-12-31") CHá»ˆ cĂ³ á»Ÿ báº£n chĂ­nh**. ÄĂ£ má»Ÿ tá»«ng thĂ¢n hĂ m
                //   Ä‘áº¿m láº¡i, cáº£ nÄƒm Ä‘á»u `HTC_WareHouse = 2` á»Ÿ báº£n chĂ­nh vĂ  **0** á»Ÿ báº£n kho:
                //     Â· `Ser_InvReportBalanceRpt_New20221011`
                //     Â· `Ser_InvReportBalanceRpt_SumLocation_New20221011`
                //     Â· `Ser_InvReportCardStockRpt_New20230623`
                //     Â· `Ser_InvReportPartMinQuantity_New20181027`   (ca #422 Ä‘Ă£ biáº¿t)
                //     Â· `Ser_InventoryReport_InOutBalance_New20191112`
                //   â‡’ Vá»›i **nÄƒm** bĂ¡o cĂ¡o kho nĂ y, mĂ n chĂ­nh vĂ  mĂ n kho **xem hai má»‘c thá»i gian khĂ¡c nhau** khi ngÆ°á»i
                //     dĂ¹ng xin má»‘c â‰¤ 31-12-2017. #422 chá»‰ má»›i tháº¥y má»™t; nay lĂ  **má»™t há»**.
                //     (#472/#473 Ä‘Ă£ port hai trong sá»‘ Ä‘Ă³ kĂ¨m `scope=main|wh`; ba cĂ¡i cĂ²n láº¡i lĂ  **ná»£ cĂ³ tĂªn**.)
                // đŸ”´ `Ser_ROWarrantyReportHTMV_Get`: `throw 4/1` Â· `Convert 8/1` Â· `ifGuard 13/10`
                //   â‡’ báº£n kho **thiáº¿u 3 lá»‡nh nĂ©m lá»—i** so vá»›i báº£n chĂ­nh â€” nghÄ©a lĂ  cĂ³ ba tĂ¬nh huá»‘ng mĂ  mĂ n chĂ­nh
                //     cháº·n cĂ²n mĂ n kho **cho Ä‘i tiáº¿p**. ChÆ°a Ä‘á»c tá»«ng cĂ¡i nĂªn **khĂ´ng káº¿t luáº­n háº­u quáº£**; ghi thĂ nh ná»£.
                // âª Bá»‘n cáº·p cĂ²n láº¡i lá»‡ch nháº¹ (1 `Check`, 1-2 `ifGuard`, 2 háº±ng) â€” xáº¿p hĂ ng Ä‘á»c tay.
                // ===== â ï¸ #503 Má»˜T BĂO Äá»˜NG GIáº¢ Cá»¦A `diffguard`, VĂ€ Má»˜T BĂ€I Há»ŒC Vá»€ CĂCH Sá»¬A CĂ”NG Cá»¤ =====
                // `Ser_CampaignDealerRpt` bá»‹ #496 xáº¿p "lá»‡ch `Check 1/0`". Äá»c ra: dĂ²ng khá»›p lĂ 
                //   `#region //CheckExistRptKPI` â€” **má»™t chá»‰ thá»‹ vĂ¹ng, khĂ´ng pháº£i lá»i gá»i**. Bá»™ lá»c chá»‰ bá» dĂ²ng
                //   báº¯t Ä‘áº§u báº±ng `//`, nĂªn dĂ²ng `#region` (thá»¥t Ä‘áº§u dĂ²ng) váº«n lá»t.
                //   Sá»­a: bá» luĂ´n `#region`/`#endregion` â‡’ **86 cáº·p Â· giá»‘ng há»‡t 77 Â· khĂ¡c 9** (trÆ°á»›c 76/10).
                // đŸ“Œ BĂ i há»c thao tĂ¡c (há» #427): sá»­a regex qua `node -e` trong bash **bá»‹ nuá»‘t dáº¥u `\\`** â€”
                //   ba láº§n vĂ¡ liĂªn tiáº¿p Ä‘á»u ra `/^s*#â€¦/` thay vĂ¬ `/^\\s*#â€¦/`, vĂ  láº§n thá»© tÆ° cĂ²n **lĂ m há»ng file**
                //   (pháº£i `git checkout` khĂ´i phá»¥c). CĂ¡ch Ä‘Ăºng: **ghi báº£n vĂ¡ ra FILE rá»“i cháº¡y**, khĂ´ng nhĂ©t regex
                //   qua dĂ²ng lá»‡nh. ÄĂ£ ghi vĂ o sá»•.
                // âª ChĂ­n cáº·p cĂ²n láº¡i Ä‘Ă£ cĂ³ lá»i giáº£i hoáº·c Ä‘ang lĂ  ná»£ cĂ³ tĂªn:
                //   Â· **5 cáº·p** = khá»‘i káº¹p má»‘c ngĂ y (#496) â€” Ä‘Ă£ port háº¿t á»Ÿ #472/#473/#498/#499/#500.
                //   Â· `Ser_ROWarrantyReportHTMV_Get` = thiáº¿u cáº£ tĂ¡c dá»¥ng phá»¥ HMC (#497, ná»£ cĂ³ tĂªn).
                //   Â· `Ser_App_GetStatusList01` `ifGuard 2/1` = lĂ¡t cáº¯t thá»i Ä‘iá»ƒm chá»‰ cĂ³ á»Ÿ báº£n chĂ­nh (#474, Ä‘Ă£ port).
                //   Â· `Rpt_Ser_ReceptionF_SumQtyRecepForTab` `TConstHang 2/0` vĂ  `SerStockOutSearch` `0/2`
                //     â‡’ **hai ca CHÆ¯A Ä‘á»c** â€” ghi thĂ nh ná»£, khĂ´ng Ä‘oĂ¡n.
                cSharpGuardSweep = new { sameChannelPairs = 86, guardMarksIdentical = 77, differing = 9,
                    falseAlarmFixed = "Ser_CampaignDealerRpt (#region bi dem nham la loi goi)",
                // ===== đŸ”´đŸ”´ #504 Äá»ŒC CA THá»¨ NHáº¤T: Báº¢N KHO **Bá» Háº²N NHĂNH Ráº¼ THEO KIá»‚U BĂO CĂO** =====
                // `Rpt_Ser_ReceptionF_SumQtyRecepForTab` (`Tab/BizCarSv.Tab.Report.cs:26`) â€” báº£n CHĂNH ráº½ hai nhĂ¡nh:
                //     `if (StringEqualIgnoreCase(TConst.ReportType.Hour, strReportType))` â†’ `Rpt_Ser_ReceptionF_SumQtyRecepX`
                //     `else`                                                             â†’ `Rpt_Ser_RO_RevenueByReportTypeX(â€¦, TConst.Flag.No)`
                //   Báº£n `_WH` (`:160`) **khĂ´ng cĂ³ `if/else`** â€” nĂ³ **luĂ´n** gá»i `Rpt_Ser_ReceptionF_SumQtyRecepX`.
                //   â‡’ NgÆ°á»i dĂ¹ng chá»n **NGĂ€Y / THĂNG / NÄ‚M** á»Ÿ mĂ n kho thĂ¬ váº«n nháº­n **sá»‘ liá»‡u theo GIá»œ**,
                //     khĂ´ng cĂ³ cáº£nh bĂ¡o nĂ o. ÄĂ¢y lĂ  `TConstHang 2/0` mĂ  #496 khoanh â€” nay Ä‘Ă£ Ä‘á»c ra nghÄ©a.
                // â ï¸ Háº°NG â‰  GIĂ TRá» (Ä‘Ă£ má»Ÿ `Const.Main.cs:219`): `Hour="HOUR"` Â· `DAY="DAY"` Â· `Month="MONTH"`
                //   Â· `Year="YEAR"`. LÆ°u Ă½ **tĂªn háº±ng khĂ´ng nháº¥t quĂ¡n** (`DAY` viáº¿t hoa cáº£ cá»¥m, ba cĂ¡i kia Pascal)
                //   â€” dá»… gĂµ nháº§m `ReportType.Day` (khĂ´ng tá»“n táº¡i) khi port.
                // â ï¸ So khá»›p báº±ng `StringEqualIgnoreCase` â‡’ **khĂ´ng phĂ¢n biá»‡t hoa thÆ°á»ng**; truyá»n "hour" váº«n trĂºng.
                // #1042-audit: "ná»£ cĂ³ tĂªn" cÅ© ÄĂƒ TRáº¢ á»Ÿ #506 (GET /api/reports/reception-qty-by-period) â€” bao gá»“m
                //   Ä‘Ăºng luáº­t ráº½ nhĂ¡nh HOUR/DAY/MONTH vĂ  cháº·n tháº³ng YEAR (nguá»“n tá»± rá»—ng-im-láº·ng cho nhĂ¡nh nĂ y).
                receptionSumByReportType = new { mainBranchesByReportType = true, whAlwaysUsesHourPath = true,
                    reportTypeValues = new[] { "HOUR", "DAY", "MONTH", "YEAR" },
                    comparisonIsCaseInsensitive = true,
                    portedAt = "GET /api/reports/reception-qty-by-period (#506)" },
                // ===== đŸ”´ #505 Äá»ŒC CA CUá»I â€” VĂ€ NĂ“ **KHĂ”NG PHáº¢I** Lá»†CH MAINâ†”KHO, MĂ€ LĂ€ **KĂNH Äá»I TĂC Tá»¤T Háº¬U** =====
                // `diffguard` bĂ¡o `SerStockOutSearch` vs `SerStockOutSearch_WH` lá»‡ch `TConstHang 0/2 Â· ifGuard 1/3`
                //   â€” tá»©c báº£n kho cĂ³ **NHIá»€U** guard hÆ¡n báº£n chĂ­nh, nghe Ä‘Ă£ ngÆ°á»£c Ä‘á»i.
                // Kiá»ƒm Ä‘Ăºng cáº·p cĂ¹ng kĂªnh (luáº­t #495): báº£n LIVE cá»§a kĂªnh WEB lĂ  `SerStockOutSearch_New20180623`,
                //   vĂ  nĂ³ **CĂ“ Ä‘á»§ hai guard** `if (StringEqual(strIsGetDetail, TConst.Flag.Active))` (Ä‘áº¿m = 2).
                //   Báº£n **tráº§n** `SerStockOutSearch` chá»‰ sá»‘ng qua `TERP.WSCarSv` (**kĂªnh Äá»I TĂC**) vĂ  **thiáº¿u cáº£ hai**.
                //   â‡’ KhĂ´ng pháº£i "báº£n kho lĂ m thĂªm" â€” mĂ  lĂ  **báº£n Ä‘á»‘i tĂ¡c chÆ°a Ä‘Æ°á»£c cáº­p nháº­t**.
                // đŸ”´ Hai guard Ä‘Ă³ bá»c khá»‘i `zzzzClauseSelect_Inv_StockOutDetail` (máº·c Ä‘á»‹nh `"-- Nothing."`):
                //   chá»‰ khi `strIsGetDetail = "1"` má»›i ghĂ©p thĂªm truy váº¥n **chi tiáº¿t tá»“n/vá»‹ trĂ­** (`#tbl_sbb`).
                //   â‡’ á» kĂªnh Ä‘á»‘i tĂ¡c, cá» `IsGetDetail` **khĂ´ng cĂ³ tĂ¡c dá»¥ng** â€” hĂ¬nh dáº¡ng káº¿t quáº£ cá»‘ Ä‘á»‹nh.
                //     Äá»‘i tĂ¡c gá»­i `IsGetDetail=1` mĂ  khĂ´ng nháº­n Ä‘Æ°á»£c khá»‘i chi tiáº¿t thĂ¬ **khĂ´ng cĂ³ lá»—i nĂ o bĂ¡o vá»**.
                // đŸ“Œ ÄĂ¢y lĂ  ca thá»© ba cho tháº¥y: má»i con sá»‘ cá»§a `diffguard`/`diffwh` pháº£i Ä‘á»c kĂ¨m cĂ¢u há»i
                //   **"hai bĂªn cĂ³ cĂ¹ng KĂNH khĂ´ng?"** â€” #495 nĂªu, #504 vĂ  #505 xĂ¡c nháº­n báº±ng hai ca Ä‘á»™c láº­p.
                // â‡’ **Danh sĂ¡ch 9 cáº·p lá»‡ch cá»§a #503 nay Ä‘Ă£ Ä‘á»c Háº¾T**: 5 káº¹p má»‘c ngĂ y (Ä‘Ă£ port) Â· 1 tĂ¡c dá»¥ng phá»¥ HMC
                //   (#497, ná»£) Â· 1 lĂ¡t cáº¯t thá»i Ä‘iá»ƒm (#474, Ä‘Ă£ port) Â· 1 ráº½ nhĂ¡nh kiá»ƒu bĂ¡o cĂ¡o (#504, ná»£) Â·
                //   1 kĂªnh Ä‘á»‘i tĂ¡c tá»¥t háº­u (ca nĂ y). **KhĂ´ng cĂ²n cáº·p nĂ o chÆ°a Ä‘á»c.**
                stockOutSearchChannelLag = new { webMainHasGuards = true, partnerBareLacksGuards = true,
                    guardControls = "khoi chi tiet ton/vi tri (#tbl_sbb) theo co IsGetDetail",
                    consequence = "Kenh doi tac: co IsGetDetail khong co tac dung, khong bao loi" },
                // ===== đŸ”´đŸ”´ #509 **RĂT Láº I #497**: KHĂ”NG Há»€ CĂ“ "TĂC Dá»¤NG PHá»¤ Äáº¨Y HMC" TRONG HĂ€M Äá»ŒC =====
                // Äi tráº£ ná»£ #497 (port táº§ng GHI sang HMC) thĂ¬ phĂ¡t hiá»‡n **khĂ´ng cĂ³ gĂ¬ Ä‘á»ƒ port** â€” vĂ¬ tuyĂªn bá»‘ gá»‘c SAI.
                // đŸ“ Äáº¿m láº¡i vá»›i ranh giá»›i hĂ m ÄĂNG (má»i chá»¯ kĂ½ method, khĂ´ng chá»‰ `public DataSet`/`public void`):
                //     `Ser_ROWarrantyReportHTMV_Get`        (:21119..21610) â†’ `Sync_Warranty_To_HMC` = **0**
                //     `..._New20191108`                     (:21611..22111) â†’ **0**
                //     `..._New20230417`                     (:22112..22621) â†’ **0**
                //   TĂ¡m láº§n khá»›p Ä‘á»u náº±m trong hĂ m **HĂ€NG XĂ“M** `public UtilHMC.WARTUtilHMC Sync_HMC(` (:22622),
                //   do `Ser_ROWarrantyReport_SendHMC` gá»i. â‡’ **Äá»c bĂ¡o cĂ¡o KHĂ”NG Ä‘áº©y HMC**; viá»‡c Ä‘áº©y náº±m á»Ÿ má»™t
                //   WebMethod GHI riĂªng, Ä‘Ăºng nhÆ° tĂªn nĂ³. #497 Ä‘á»c thĂ nh "hĂ m _Get cĂ³ tĂ¡c dá»¥ng phá»¥" lĂ  **SAI**.
                // đŸ”´ **NGUYĂN NHĂ‚N Gá»C LĂ€ Lá»–I CĂ”NG Cá»¤, KHĂ”NG PHáº¢I Lá»–I Äá»ŒC**: `diffguard.js` nháº­n diá»‡n ranh giá»›i hĂ m
                //   báº±ng `memberRe` vá»›i lá»›p kĂ½ tá»± kiá»ƒu tráº£ vá» `[A-Za-z0-9_<>,\[\]\s]` â€” **thiáº¿u dáº¥u cháº¥m**.
                //   Kiá»ƒu `UtilHMC.WARTUtilHMC` cĂ³ dáº¥u cháº¥m â‡’ `Sync_HMC` **khĂ´ng Ä‘Æ°á»£c tĂ­nh lĂ  ranh giá»›i** â‡’ thĂ¢n nĂ³
                //   bá»‹ **nháº­p vĂ o hĂ m liá»n trÆ°á»›c**, thá»•i phá»“ng má»i con sá»‘ cá»§a hĂ m Ä‘Ă³ (`throw 4/1` chĂ­nh lĂ  tháº¿).
                //   Sá»­a: thĂªm `.` vĂ o lá»›p kĂ½ tá»±. **Cháº¡y láº¡i toĂ n bá»™**:
                //     trÆ°á»›c: 86 cáº·p Â· giá»‘ng há»‡t 77 Â· khĂ¡c 9   â†’   **sau: 79 cáº·p Â· giá»‘ng há»‡t 73 Â· khĂ¡c 6**
                //   SĂ¡u cáº·p khĂ¡c **Ä‘á»u lĂ  há» káº¹p má»‘c ngĂ y** Ä‘Ă£ port á»Ÿ #472/#473/#498/#499/#500 + lĂ¡t cáº¯t #474.
                //   â‡’ `Ser_ROWarrantyReportHTMV_Get` **biáº¿n máº¥t khá»i danh sĂ¡ch lá»‡ch** â€” báº£n chĂ­nh vĂ  báº£n kho
                //     cĂ³ **cĂ¹ng 1 lá»‡nh nĂ©m lá»—i** vĂ  **cĂ¹ng** khá»‘i lĂ m giĂ u DMS Sales (Ä‘áº¿m láº¡i: throw 1/1,
                //     `CarVINGetList_Sales` 1/1) â‡’ phĂ¡t hiá»‡n #508 Ă¡p cho **cáº£ hai** nhĂ¡nh, khĂ´ng riĂªng báº£n chĂ­nh.
                // âª **#505 váº«n ÄĂNG** (kiá»ƒm láº¡i báº±ng tay vá»›i ranh giá»›i má»›i): thĂ¢n `SerStockOutSearch` tráº§n
                //   (`Inventory.StockOut.cs:3789..4021`) cĂ³ `strIsGetDetail` = **0 láº§n** â‡’ kĂªnh Ä‘á»‘i tĂ¡c tháº­t sá»±
                //   khĂ´ng cĂ³ khá»‘i chi tiáº¿t. Káº¿t luáº­n Ä‘á»©ng vá»¯ng dĂ¹ tĂ­n hiá»‡u sinh ra nĂ³ nay Ä‘Ă£ Ä‘á»•i.
                // đŸ“Œ BĂ i há»c (há» #453/#478/#481): **má»™t con sá»‘ sai vĂ¬ cĂ´ng cá»¥ cáº¯t sai ranh giá»›i sáº½ Ä‘áº» ra má»™t
                //   káº¿t luáº­n nghiá»‡p vá»¥ sai vĂ  má»™t Má»¤C Ná»¢ MA**. Ná»£ #497 nay **Ä‘Ă³ng vĂ¬ khĂ´ng tá»“n táº¡i**, khĂ´ng pháº£i
                //   vĂ¬ Ä‘Ă£ lĂ m xong. TrÆ°á»›c khi ghi ná»£ theo sá»‘ cá»§a cĂ´ng cá»¥: **kiá»ƒm tay má»™t ca**.
                hmcSideEffectClaimRetracted = new { retracts = "#497",
                    hmcCallsInsideHtmvGetFunctions = 0,
                    actualOwner = "Sync_HMC (:22622) do Ser_ROWarrantyReport_SendHMC goi",
                // ===== #778: tráº£ ná»£ #695 â€” cáº·p SendHMC/_SendHMC_Auto cá»§a bĂ¡o cĂ¡o báº£o hĂ nh =====
                twoMachinesRunDifferentLogic = "#778: WarrantyReport.cs laptop 23124 dong / may 150 23646 dong. Laptop CHI co Ser_ROWarrantyReport_SendHMCX (:9149); may 150 co THEM ...SendHMCX_20260227 (:9659). Va vo boc goi khac nhau: laptop -> SendHMCX, 150 -> SendHMCX_20260227 => THAN THAT khac nhau tuy may, o dung duong day du lieu sang HANG",
                newVersionGuardIsInverted = "#778: ban 150 viet //Neu BCBH da gui HMC thanh cong thi khong cho gui lai roi lai if (!Equal(strHMCApiStatus, HMCApiStatus.Success)) throw => CHAN dung ca can gui (Pending/Fail) va CHO gui lai ca da Success",
                errorPayloadProvesInversion = "#778: chinh khoi alParamsCoupleError ngay tren throw ghi Check.HMCApiStatusListToCheck = {Pending},{Fail} => danh sach hop le tac gia tu khai la P/R, nen dieu kien dung phai la NOT IN {P,R}",
                stageApprovedCoincidence = "#778 AM TINH: ban laptop so strHMCApiStatus != TConst.Stage.Approved â€” lop hang KHAC, nhung Stage.Approved = A trung y het HMCApiStatus.Success = A => dung y nghiep vu; la bug BAO TRI (doi Stage.Approved la vo cam), khong phai bug hanh vi",
                twoVersionsRequireDifferentInputStatus = "#778: laptop doi CheckExistROWarrantyReport(..., Status.Accepted) con 150 doi Status.Confirmed => cung mot nut gui HMC, may nay doi ACCE may kia doi CONF",
                whichVersionIsDeployedIsUnknown = "#778 NO: chua biet ban nao chay tren moi truong that; port theo ban 150 (moi hon, 150 la may dev chinh) nhung CHUA CHOT",
                    rootCause = "diffguard memberRe thieu dau '.' trong kieu tra ve => nuot ham hang xom",
                    sweepBefore = "86/77/9", sweepAfter = "79/73/6",
                    debtClosedAsNonexistent = true },
                guardDiffListFullyRead = true,
                    dateClampOnlyInMainBranch = 5,
                    missingThrowsInWhBranch = "Ser_ROWarrantyReportHTMV_Get (throw 4 vs 1)" },

                // ===== đŸ”´đŸ”´ #497 Äá»ŒC RA NGUYĂN NHĂ‚N: KHĂ”NG PHáº¢I "THIáº¾U GUARD" MĂ€ LĂ€ **THIáº¾U Cáº¢ TĂC Dá»¤NG PHá»¤** =====
                // #496 má»›i tháº¥y chá»¯ kĂ½ `throw 4/1` á»Ÿ `Ser_ROWarrantyReportHTMV_Get` vĂ  **cá»‘ Ă½ chÆ°a káº¿t luáº­n**.
                //   Nay Ä‘á»c tá»«ng khá»‘i: cáº£ **ba** lá»‡nh nĂ©m thiáº¿u Ä‘á»u lĂ  `TError.ErrCarSv.**Sync_Warranty_To_HMC_Fail**`.
                // đŸ“ Äáº¿m trong thĂ¢n hĂ m: chuá»—i `Sync_Warranty_To_HMC` xuáº¥t hiá»‡n **8 láº§n á»Ÿ báº£n chĂ­nh Â· 0 láº§n á»Ÿ báº£n kho**.
                //   â‡’ Báº£n `_WH` **khĂ´ng há» gá»i API Ä‘á»“ng bá»™ sang HMC**, chá»© khĂ´ng pháº£i "gá»i mĂ  quĂªn báº¯t lá»—i".
                // đŸ”´ Ă nghÄ©a tháº­t, vĂ  nĂ³ náº·ng hÆ¡n cĂ¡ch Ä‘á»c ban Ä‘áº§u:
                //   Â· Báº£n chĂ­nh lĂ  hĂ m **Äá»ŒC bĂ¡o cĂ¡o NHÆ¯NG CĂ“ TĂC Dá»¤NG PHá»¤** â€” nĂ³ **Ä‘áº©y dá»¯ liá»‡u sang HMC** vĂ 
                //     **nĂ©m lá»—i** náº¿u HMC há»ng (`result == null` Â· `result.response == null` Â· ngoáº¡i lá»‡ HTTP).
                //     TĂªn hĂ m lĂ  `..._Get` nhÆ°ng **khĂ´ng pháº£i chá»‰ Ä‘á»c**.
                //   Â· Báº£n kho lĂ  hĂ m **Ä‘á»c thuáº§n**.
                //   â‡’ CĂ¹ng má»™t "bĂ¡o cĂ¡o", má»Ÿ á»Ÿ mĂ n chĂ­nh cĂ³ thá»ƒ **ghi ra há»‡ ngoĂ i vĂ  bĂ¡o lá»—i**; má»Ÿ á»Ÿ mĂ n kho thĂ¬ khĂ´ng.
                //     NgÆ°á»i dĂ¹ng khĂ´ng cĂ³ cĂ¡ch nĂ o biáº¿t mĂ¬nh Ä‘ang á»Ÿ nhĂ¡nh nĂ o.
                // â ï¸ Cáº£ hai báº£n Ä‘á»u LIVE vĂ  **cĂ¹ng do `HTCWSCarSv` gá»i** â‡’ Ä‘Ă¢y lĂ  **hai WebMethod song song**,
                //   khĂ´ng pháº£i chuyá»‡n "kĂªnh web vs kĂªnh kho" nhÆ° #495.
                // â ï¸ Ngay dÆ°á»›i lá»‡nh nĂ©m thá»© nháº¥t cĂ²n hai dĂ²ng **Ä‘Ă£ bá»‹ COMMENT**:
                //   `//CMyDataSet.SetRemark(ref mdsFinal, "ERROR_SYNC_TO_HMC");` vĂ  `//â€¦SetWarningParams(â€¦)`
                //   â‡’ trÆ°á»›c Ä‘Ă¢y lá»—i HMC chá»‰ **ghi chĂº vĂ o káº¿t quáº£**; nay **nĂ©m tháº³ng**. Port dĂ²ng ACTIVE: nĂ©m.
                // đŸ“Œ Ná»¢ ÄĂƒ KHAI (khĂ´ng bá»‹a): MiniHTC chÆ°a cĂ³ táº§ng gá»i HMC â‡’ **chÆ°a port tĂ¡c dá»¥ng phá»¥ nĂ y**.
                //   Ghi thĂ nh cá» Ä‘á»ƒ lÆ°á»£t sau khĂ´ng tÆ°á»Ÿng nháº§m lĂ  Ä‘Ă£ xong.
                htmvGetSideEffect = new { mainPushesToHmc = true, whBranchIsReadOnly = true,
                    hmcMentionsMainVsWh = "8 vs 0", throwsAreAllSyncFail = 3,
                    bothLiveFromSameWs = "HTCWSCarSv",
                    olderBehaviourWasRemarkOnly = true,
                    notPortedYet = "MiniHTC chua co tang goi HMC â€” tac dung phu nay CHUA port" },
                whDiffToolLimits = new { mainChoiceDependsOnChannel = true, sqlOnlyDiffMissesCSharpGuards = true,
                    caseChecked = "Ser_InvReportPartMinQuantity: SQL 9/9 giong het nhung guard kep ngay 2 vs 0" },
                whDifferingTriage = new { macroFreeComparable = 76, identical = 53, needReview = 23,
                    closedByHand = 4, remaining = 18,
                    classifierFoundNothing = true,
                    note = "Con so phan loai la do DOC TAY; bo phan loai tu dong tra 0 va da bi bo qua." },
                macroAwareness = new { differingPairs = 26, pairsUsingMacro = 12, macroFreeCandidates = 14,
                    note = "So dong SQL chi so sanh duoc khi CA HAI phia macro=0." },
                whTwinSweep = new { basesWithWhVariant = 93, comparableBothLive = 88, skippedNoLiveSide = 5,
                    sqlIdentical = 62, differing = 26, differingLineCount = 12,
                    supersedes = "#467 (64/27) va #468 (44/47) â€” ca hai deu ghep voi ban CHET o mot phia",
                    note = "Khong co chieu tut-hau chung: 4 ca ban KHO lon hon, 4 ca ban CHINH lon hon." },
                proxyVsWebMethodSweep = new { proxyMethods = 728, webMethods = 732, matchedByName = 728,
                    signatureMismatches = 0 },
                versionSuffixSweep = new { versionSuffixedFunctions = 264, reachable = 171, dead = 93,
                    citedByMiniHtc = 36, citedAndDead = 3, citedDeadAlreadyFlagged = 3, openIssues = 0 },
                sourceTreeDelta = new { laptop = "V20.2023.Release.V2", may150 = "V20.2023.Release",
                    wsEntryPointsLaptop = 830, wsEntryPoints150 = 831,
                    onlyOn150 = new[] { "HCC_NoShow_CreateOS" },
                    // âœ… #456 ÄĂƒ TRáº¢ XONG Ná»¢ "Ä‘á»‘i chiáº¿u toĂ n bá»™ delta hai cĂ¢y" (má»Ÿ á»Ÿ #453):
                    //   **1766 file laptop Â· 1797 file 150 Â· 1828 Ä‘Æ°á»ng dáº«n chung**.
                    //   Â· **0 file chá»‰ cĂ³ á»Ÿ laptop** â‡’ laptop â‚ 150.
                    //   Â· **31 file chá»‰ cĂ³ á»Ÿ 150** = trá»n project job `Refs/Jobs/DMS.Service.Job.OSHCC` (Ä‘Ă£ port #269/#272).
                    //   Â· File chung Lá»†CH Ná»˜I DUNG (bá» SDK bĂªn thá»© ba `Reader2100DemoSDK`): `WSCarSv.asmx.cs` Â·
                    //     `BizCarSv.Common.cs` Â· `.Tab.cs` Â· `.WarrantyReport.cs` Â· `.ZTemp.cs` Â· `HCCIntergration/*` Â·
                    //     `Error.CarSv.cs` â€” Ä‘á»u Ä‘Ă£ soi: `SendHMCX_20260227` (#302), wiring `HCC_Appointment_AddOSX`
                    //     (#270), danh sĂ¡ch cháº·n Ä‘Äƒng nháº­p (#318 â†’ **sá»­a á»Ÿ #455**).
                    filesLaptop = 1766, files150 = 1797, sharedPaths = 1828,
                    onlyOnLaptop = 0, onlyOn150Files = 31,
                    deltaAuditClosed = true,
                    note = "Laptop â‚ 150. Delta = trá»n project job OSHCC + 10 file lá»‡ch ná»™i dung, Ä‘Ă£ soi háº¿t." },
                deadSuffixReachNote = "Reachability tháº­t (BFS tá»« 782 Ä‘iá»ƒm vĂ o WebMethod): 1217/1580 hĂ m biz kháº£ "
                    + "Ä‘áº¡t â‡’ 363 hĂ m (23%) lĂ  code cháº¿t. Trong 60 hĂ m háº­u tá»‘ xxx: 4 kháº£ Ä‘áº¡t, 56 cháº¿t. "
                    + "Blt_SerStockInStatusUpdate â€” tá»«ng Ä‘Æ°á»£c #450 dáº«n nhÆ° 'hĂ m sá»‘ng' â€” thá»±c ra KHĂ”NG kháº£ Ä‘áº¡t; "
                    + "dáº«n chá»©ng Ä‘Ă³ Ä‘Ă£ rĂºt, káº¿t luáº­n giá»¯ nguyĂªn.",
                deadSuffixSweep = new { xxxFunctions = 60, stillCalled = 10, calledFromLiveCaller = 4 },
                deadSuffixSweepNote = "QuĂ©t láº¡i báº±ng script (máº«u nháº­n diá»‡n thĂ nh viĂªn Äáº¦Y Äá»¦): 60 hĂ m háº­u tá»‘ xxx, "
                    + "10 cĂ²n Ä‘Æ°á»£c gá»i, 4 Ä‘Æ°á»£c gá»i tá»« hĂ m KHĂ”NG mang xxx â€” CheckExistStockInxxx, UpdateStockInStatusxxx, "
                    + "CheckExistStockInNoxxx, CheckExistPartInstancexxx. Háº­u tá»‘ xxx lĂ  Ă Äá»NH, khĂ´ng pháº£i sá»± tháº­t "
                    + "vá» liveness. (#450 Ä‘Ă­nh chĂ­nh sá»‘ liá»‡u cá»§a #449: báº£n Ä‘o cÅ© liá»‡t kĂª tay 4 kiá»ƒu tráº£ vá» nĂªn bá» sĂ³t.)",
                deadTwinNote = "CĂ²n má»™t báº£n CHáº¾T MyCheck_DateTime_Cavityxxx (:23078) chá»‰ cĂ³ HAI nhĂ¡nh chá»“ng giá» "
                    + "â‡’ bá» sĂ³t ca 'khoáº£ng má»›i bao trĂ¹m khoáº£ng cÅ©'. Hai báº£n LIVE Ä‘á»u cĂ³ Äá»¦ BA nhĂ¡nh (Ä‘áº¿m chuá»—i "
                    + "concat(t.AppDateTimeFrom = 3 á»Ÿ cáº£ hai) â‡’ lá»— há»•ng Ä‘Ă³ thuá»™c vá» báº£n cÅ© Ä‘Ă£ bá».",
                stringCompareNote = "Nguá»“n so CHUá»–I concat(cá»™t ngĂ y, ' ', cá»™t giá») â€” hai cá»™t VÄ‚N Báº¢N; chá»‰ Ä‘Ăºng khi "
                    + "cĂ¹ng Ä‘á»‹nh dáº¡ng vĂ  Ä‘á»‡m 0, lá»‡ch Ä‘á»‹nh dáº¡ng lĂ  há»ng cĂ¢m.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/appointments/{id}/status", async (long id, AppointmentStatusDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var a = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (a is null) return Results.NotFound(new { id });
            var s = (dto.Status ?? "").Trim();
            if (!appointmentStatusSourceCodes.ContainsKey(s))
                return Results.BadRequest(new { error = $"Tráº¡ng thĂ¡i há»£p lá»‡: {string.Join(", ", appointmentStatusSourceCodes.Keys)}" });
            // Chá»‰ cho Ä‘i theo báº£ng chuyá»ƒn tiáº¿p â€” port cÅ© cho nháº£y tá»± do giá»¯a má»i tráº¡ng thĂ¡i.
            if (!appointmentTransitions.TryGetValue(a.AppStatus, out var allowedNext) || !allowedNext.Contains(s))
                return Results.BadRequest(new { error = $"KhĂ´ng thá»ƒ chuyá»ƒn tá»« '{a.AppStatus}' sang '{s}'. Cho phĂ©p: {string.Join(", ", allowedNext ?? Array.Empty<string>())}" });
            a.AppStatus = s; a.LogLUDateTime = DateTime.Now; a.LogLUBy = user.Identity?.Name ?? "system"; await db.SaveChangesAsync();   // nguá»“n ghi AppStatus + LogLUDateTime/LogLUBy
            return Results.Ok(new { a.Id, a.AppStatus, name = appointmentStatusSourceCodes[s] });
        }).RequireAuthorization();


        // ===== đŸ”´ #431 Báº¢NG KHOANG THEO NGĂ€Y â€” bá»• sung bá»‘n luáº­t hiá»ƒn thá»‹ cá»§a `FrmShowCavityStatus` =====
        // Nguá»“n: `Views/Appointment/FrmShowCavityStatus.cs` (262 dĂ²ng) â€” váº½ biá»ƒu Ä‘á»“ Gantt tá»«
        //   `Ser_AppROGet(â€¦)` + `Ser_CavityGet("","","","","","1","")` (tham sá»‘ thá»© 6 = **chá»‰ khoang Ä‘ang dĂ¹ng**).
        // Báº£n port trÆ°á»›c chá»‰ liá»‡t kĂª lá»‹ch háº¹n theo khoang; bá»‘n luáº­t sau **náº±m á»Ÿ pháº§n Váº¼**, dá»… bá»‹ bá» khi port API:
        //
        // đŸ”´ 1. **KHUNG GIá»œ Cá» Äá»NH 06:00 â†’ 19:00** cá»§a ngĂ y Ä‘ang xem:
        //      `ganttChart.FromDate = new DateTime(y, m, d, **6**, 0, 0)` Â· `ToDate = â€¦ **19**, 0, 0`
        //    â‡’ Lá»‹ch háº¹n **ngoĂ i khung nĂ y váº«n tá»“n táº¡i nhÆ°ng KHĂ”NG hiá»‡n trĂªn biá»ƒu Ä‘á»“**. NgÆ°á»i Ä‘iá»u phá»‘i nhĂ¬n
        //      báº£ng tháº¥y khoang trá»‘ng, thá»±c táº¿ Ä‘Ă£ cĂ³ háº¹n lĂºc 5h30 hoáº·c 20h. ÄĂ¢y lĂ  **áº©n dá»¯ liá»‡u khi Váº¼**,
        //      khĂ´ng pháº£i bá»™ lá»c dá»¯ liá»‡u â€” nĂªn khĂ´ng ai tháº¥y nĂ³ trong cĂ¢u truy váº¥n.
        // đŸ”´ 2. **MĂ€U THEO LOáº I Háº¸N** (`AppTypeCode`) â€” chĂ­nh lĂ  thá»© lĂ m báº£ng nĂ y cĂ³ Ă­ch:
        //      `BDDK` â†’ cam nháº¡t (248,203,173) Â· `SCC` â†’ xĂ¡m (201,201,201) Â· `SCDS` â†’ xanh (0,176,240)
        //      Â· `SCK` â†’ vĂ ng (255,255,0) Â· **cĂ²n láº¡i** â†’ xanh lĂ¡.
        // đŸ”´ 3. **`AppStatus == "2"` (Ä‘Ă£ xĂ¡c nháº­n) â‡’ ÄĂNH Dáº¤U SAO** trĂªn thanh. Báº£n port cÅ© dĂ¹ng tiĂªu chĂ­
        //    khĂ¡c háº³n (`Status != "Cancelled"`) â‡’ máº¥t phĂ¢n biá»‡t "Ä‘Ă£ xĂ¡c nháº­n" vá»›i "má»›i Ä‘áº·t".
        //    (MĂ£ tráº¡ng thĂ¡i lĂ  **CHá»® Sá» 1..4** â€” xem ghi chĂº #285 ngay phĂ­a trĂªn.)
        // đŸ”´ 4. DĂ²ng cĂ³ `AppDateTimeFrom` hoáº·c `AppDateTime` **rá»—ng** bá»‹ `continue` â€” **bá» qua Láº¶NG Láº¼**,
        //    khĂ´ng Ä‘áº¿m, khĂ´ng cáº£nh bĂ¡o. Nay tráº£ `skippedNoTime`.
        //
        // đŸ“Œ **Káº¾T QUáº¢ Ă‚M TĂNH Ä‘Ă¡ng ghi**: form nĂ y parse ngĂ y báº±ng
        //   `DateTime.ParseExact(x, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)` â€” **Ä‘Ăºng cĂ¡ch**,
        //   ngÆ°á»£c háº³n vá»›i `DateTime.Now.ToString()` phá»¥ thuá»™c vÄƒn hoĂ¡ á»Ÿ #421. CĂ¹ng má»™t cĂ¢y nguá»“n, hai lá»‘i lĂ m.
        // â ï¸ Lá»‹ch háº¹n **chÆ°a gĂ¡n khoang** (`CavityID` rá»—ng) khĂ´ng bao giá» lĂªn báº£ng â€” cáº£ nguá»“n láº«n báº£n port.
        // ===== đŸ”´ #446 CUá»˜C Háº¸N NĂ€Y ÄĂƒ CĂ“ BĂO GIĂ CHÆ¯A (`Ser_RO_Get_ByAppId`) =====
        // TRACE: `FrmQuotationApp.btnCreateRO_Click` (`:2612`) â†’ `AppointmentService.Ser_RO_Get_ByAppId`
        //   (`:508`) â†’ biz (`BizCarSv.Appointment.cs:2086`). Káº¿t quáº£ quyáº¿t Ä‘á»‹nh nhĂ£n nĂºt:
        //   cĂ³ bĂ¡o giĂ¡ â‡’ **"Xem bĂ¡o giĂ¡"**, chÆ°a cĂ³ â‡’ **"Táº¡o bĂ¡o giĂ¡"**.
        //
        // đŸ”´ **CHá»ŒN BĂO GIĂ Báº°NG BIáº¾N, KHĂ”NG Sáº®P Xáº¾P**:
        //     `declare @ROID int`
        //     `select @ROID = ro0.ROID from ser_RO ro0 where exists ( â€¦ )`
        //   KhĂ´ng `TOP`, khĂ´ng `ORDER BY` â‡’ náº¿u **má»™t cuá»™c háº¹n cĂ³ nhiá»u lá»‡nh sá»­a**, `@ROID` nháº­n **má»™t cĂ¡i Báº¤T Ká»²**
        //   (cĂ¡i cuá»‘i cĂ¹ng mĂ¡y quĂ©t trĂºng). CĂ¹ng há» vá»›i lá»—i `TOP` thiáº¿u `ORDER BY` á»Ÿ #415, nhÆ°ng á»Ÿ Ä‘Ă¢y nĂ³ quyáº¿t Ä‘á»‹nh
        //   **ngÆ°á»i dĂ¹ng Ä‘Æ°á»£c má»Ÿ bĂ¡o giĂ¡ NĂ€O**. đŸ“Œ MiniHTC sáº¯p theo `Id` vĂ  tráº£ `candidateCount` Ä‘á»ƒ tháº¥y khi cĂ³ nhiá»u.
        //
        // đŸ”´ **NHĂNH "KHĂ”NG CĂ“" TRáº¢ Vá»€ Báº¢NG SAI LÆ¯á»¢C Äá»’**: `else BEGIN select 1 where (1 = 0) END`
        //   â‡’ má»™t báº£ng **rá»—ng nhÆ°ng chá»‰ cĂ³ má»™t cá»™t vĂ´ danh**, rá»“i biz váº«n **Ä‘áº·t tĂªn nĂ³ lĂ  `Ser_RO`**.
        //   Client nháº­n má»™t báº£ng tĂªn Ä‘Ăºng, **lÆ°á»£c Ä‘á»“ sai**. VĂ  vĂ¬ cĂ³ guard `if (dsGetData.Tables.Count > 1)`,
        //   hai báº£ng `Ser_Service`/`Ser_Part` **khĂ´ng tá»“n táº¡i** trong trÆ°á»ng há»£p nĂ y â‡’ `ds.Tables["Ser_Part"]`
        //   tráº£ **null**, Ä‘Æ°á»£c gĂ¡n tháº³ng vĂ o `frm.dtSerAppParts` â€” null lan Ă¢m tháº§m sang mĂ n bĂ¡o giĂ¡.
        //
        // đŸ”´ **NGUá»’N DĂ’NG Äá»”I THEO NHĂNH**: trong `btnCreateRO_Click`, khi Ä‘Ă£ cĂ³ bĂ¡o giĂ¡ vĂ  `bRoFirst == false`,
        //   nguá»“n **ghi Ä‘Ă¨** `frm.dtSerAppParts`/`Services` báº±ng cĂ¡c báº£ng láº¥y tá»« **Lá»†NH Sá»¬A**, thay cho báº£ng láº¥y tá»«
        //   **CUá»˜C Háº¸N** gĂ¡n ngay phĂ­a trĂªn. â‡’ CĂ¹ng má»™t mĂ n, dĂ²ng cĂ´ng/phá»¥ tĂ¹ng hiá»ƒn thá»‹ cĂ³ thá»ƒ Ä‘áº¿n tá»« **hai nguá»“n
        //   khĂ¡c nhau** tuá»³ Ä‘Ă£ cĂ³ bĂ¡o giĂ¡ hay chÆ°a. Äá»c lÆ°á»›t sáº½ tÆ°á»Ÿng luĂ´n láº¥y tá»« cuá»™c háº¹n.
        //
        // â ï¸ Chuá»—i fallback tĂªn/Ä‘á»‹a chá»‰ ngÆ°á»i liĂªn há»‡, Ä‘Ă¡ng chĂº Ă½ vĂ¬ **Ä‘á»‹a chá»‰ Ä‘i theo cĂ¡i TĂN**:
        //   `isnull(ro.CusName, isnull(cus.ContName, cus.CusName)) CusName` vĂ 
        //   `case when ro.CusName is not null then ro.**CusAddress** when cus.ContName is not null then cus.**ContAddress**`
        //   `     else cus.Address end` â€” Ä‘iá»u kiá»‡n xĂ©t **cá»™t TĂN** Ä‘á»ƒ chá»n **cá»™t Äá»A CHá»ˆ**.
        app.MapGet("/api/appointments/{appNo}/quotation", async (string appNo, AppDbContext db, ITenantContext t) =>
        {
            var app = await db.ServiceAppointments
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == appNo);
            if (app is null) return Results.NotFound(new { appNo });

            var candidates = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId && r.AppId == db.ServiceAppointments.Where(a => a.OrgId == t.OrgId && a.AppNo == appNo).Select(a => (long?)a.Id).FirstOrDefault())
                .OrderBy(r => r.Id).ToListAsync();

            if (candidates.Count == 0)
                return Results.Ok(new
                {
                    appNo, hasQuotation = false, buttonLabel = "Táº¡o bĂ¡o giĂ¡",
                    candidateCount = 0,
                    emptyShapeNote = "Nguá»“n tráº£ `select 1 where (1=0)` cho trÆ°á»ng há»£p nĂ y â‡’ má»™t báº£ng Rá»–NG chá»‰ cĂ³ "
                        + "Má»˜T Cá»˜T VĂ” DANH nhÆ°ng váº«n Ä‘Æ°á»£c Ä‘áº·t tĂªn Ser_RO (lÆ°á»£c Ä‘á»“ sai), vĂ  hai báº£ng Ser_Service/"
                        + "Ser_Part KHĂ”NG tá»“n táº¡i â‡’ ds.Tables[\"Ser_Part\"] tráº£ null, lan Ă¢m tháº§m sang mĂ n bĂ¡o giĂ¡.",
                });

            var ro = candidates[0];
            return Results.Ok(new
            {
                appNo, hasQuotation = true, buttonLabel = "Xem bĂ¡o giĂ¡",
                candidateCount = candidates.Count,
                ro.Id, ro.RONo, ro.Status, ro.CusRequest, ro.CarStatus, ro.Assistant, ro.Km,
                ro.CusID, ro.CarID, ro.DealerCode,
                // ===== âœ… #447 QUĂ‰T TRá»ŒN BIZ (luáº­t #441): máº«u "chá»n má»™t dĂ²ng vĂ o biáº¿n" dĂ¹ng **33 láº§n, 0 láº§n cĂ³
                //        tiĂªu chĂ­ chá»n** =====
                // Duyá»‡t má»i `select @X = â€¦` trong SQL nguá»“n, bá» cĂ¡c `@@Identity`/`SCOPE_IDENTITY()` (Ä‘Ă³ lĂ  láº¥y khoĂ¡
                // vá»«a sinh, khĂ´ng pháº£i chá»n dĂ²ng):
                //     **33 chá»— Â· 0 chá»— cĂ³ `ORDER BY` hoáº·c `TOP` Â· 22/33 lá»c báº±ng má»‡nh Ä‘á» Äá»˜NG (`zzzzClauseWhereâ€¦`)**.
                // â ï¸ **KhĂ´ng káº¿t luáº­n cáº£ 33 Ä‘á»u sai**: khi `WHERE` khoĂ¡ vĂ o má»™t cá»™t duy nháº¥t (sá»‘ RO, sá»‘ phiáº¿u) thĂ¬
                //   "láº¥y dĂ²ng báº¥t ká»³" váº«n ra Ä‘Ăºng. Äiá»u Ä‘o Ä‘Æ°á»£c lĂ : **tĂ­nh Ä‘Ăºng Ä‘áº¯n phá»¥ thuá»™c HOĂ€N TOĂ€N vĂ o viá»‡c
                //   má»‡nh Ä‘á» lá»c cĂ³ duy nháº¥t hay khĂ´ng â€” vĂ  khĂ´ng chá»— nĂ o tá»± báº£o Ä‘áº£m Ä‘iá»u Ä‘Ă³.**
                //   22 chá»— lá»c báº±ng má»‡nh Ä‘á» **dá»±ng Ä‘á»™ng lĂºc cháº¡y** â‡’ tĂ­nh duy nháº¥t **khĂ´ng thá»ƒ biáº¿t khi Ä‘á»c code**.
                // đŸ“Œ á» #446 thĂ¬ má»‡nh Ä‘á» lĂ  `ro.AppId` â€” **khĂ´ng** pháº£i khoĂ¡ duy nháº¥t (má»™t cuá»™c háº¹n cĂ³ thá»ƒ cĂ³ nhiá»u
                //   lá»‡nh sá»­a) â‡’ Ä‘Ă¢y lĂ  chá»— máº«u nĂ y **tháº­t sá»± nguy hiá»ƒm**, vĂ  lĂ  lĂ½ do endpoint tráº£ `candidateCount`.
                scalarPickSweep = new { sites = 33, withOrderByOrTop = 0, filteredByDynamicClause = 22 },
                scalarPickSweepNote = "QuĂ©t toĂ n TERP.BizCarSv: máº«u `select @X = â€¦` (bá» @@Identity/SCOPE_IDENTITY) "
                    + "dĂ¹ng 33 láº§n, KHĂ”NG láº§n nĂ o kĂ¨m ORDER BY hay TOP; 22/33 lá»c báº±ng má»‡nh Ä‘á» dá»±ng Äá»˜NG lĂºc cháº¡y. "
                    + "KhĂ´ng pháº£i cáº£ 33 Ä‘á»u sai â€” nhÆ°ng tĂ­nh Ä‘Ăºng Ä‘áº¯n phá»¥ thuá»™c hoĂ n toĂ n vĂ o viá»‡c má»‡nh Ä‘á» lá»c cĂ³ "
                    + "duy nháº¥t hay khĂ´ng, vĂ  khĂ´ng chá»— nĂ o tá»± báº£o Ä‘áº£m Ä‘iá»u Ä‘Ă³.",
                arbitraryPickNote = candidates.Count > 1
                    ? $"Cuá»™c háº¹n nĂ y cĂ³ {candidates.Count} lá»‡nh sá»­a. NGUá»’N chá»n báº±ng `select @ROID = ro0.ROID â€¦ "
                      + "where exists(â€¦)` KHĂ”NG cĂ³ TOP/ORDER BY â‡’ láº¥y má»™t cĂ¡i Báº¤T Ká»²; ngÆ°á»i dĂ¹ng cĂ³ thá»ƒ Ä‘Æ°á»£c má»Ÿ "
                      + "bĂ¡o giĂ¡ khĂ¡c nhau giá»¯a hai láº§n báº¥m. MiniHTC sáº¯p theo Id cho á»•n Ä‘á»‹nh."
                    : null,
                lineSourceSwitchNote = "Trong nguá»“n, khi ÄĂƒ cĂ³ bĂ¡o giĂ¡ vĂ  bRoFirst = false, cĂ¡c báº£ng dĂ²ng cĂ´ng/phá»¥ "
                    + "tĂ¹ng bá»‹ GHI ÄĂˆ báº±ng dá»¯ liá»‡u láº¥y tá»« Lá»†NH Sá»¬A thay cho dá»¯ liá»‡u láº¥y tá»« CUá»˜C Háº¸N gĂ¡n ngay phĂ­a "
                    + "trĂªn â‡’ cĂ¹ng má»™t mĂ n, dĂ²ng hiá»ƒn thá»‹ Ä‘áº¿n tá»« hai nguá»“n khĂ¡c nhau tuá»³ Ä‘Ă£ cĂ³ bĂ¡o giĂ¡ hay chÆ°a.",
                contactFallbackNote = "TĂªn ngÆ°á»i liĂªn há»‡: isnull(ro.CusName, isnull(cus.ContName, cus.CusName)). "
                    + "Äá»‹a chá»‰ chá»n theo ÄIá»€U KIá»†N TRĂN Cá»˜T TĂN (when ro.CusName is not null then ro.CusAddress â€¦) "
                    + "â‡’ Ä‘á»‹a chá»‰ Ä‘i theo nguá»“n cá»§a cĂ¡i TĂN, khĂ´ng tá»± xĂ©t cá»™t Ä‘á»‹a chá»‰.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/appointments/cavity-board", async (AppDbContext db, ITenantContext t,
            DateTime? date, int? fromHour, int? toHour) =>
        {
            var d0 = (date ?? DateTime.Today).Date; var d1 = d0.AddDays(1);
            // Khung giá» váº½ cá»§a nguá»“n: 6h â†’ 19h. Cho phĂ©p ná»›i báº±ng tham sá»‘, máº·c Ä‘á»‹nh giá»¯ Ä‘Ăºng nguá»“n.
            var h0 = fromHour ?? 6; var h1 = toHour ?? 19;
            var winFrom = d0.AddHours(h0); var winTo = d0.AddHours(h1);

            var cavities = await db.Cavities.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1")
                .OrderBy(c => c.CavityName).Select(c => new { c.CavityName, c.CavityNo }).ToListAsync();   // Cavity dung CavityNo

            var raw = await db.ServiceAppointments.Where(x => x.OrgId == t.OrgId && x.CavityID != null
                    && x.AppStatus != "4" && x.AppFrom >= d0 && x.AppFrom < d1)
                .OrderBy(x => x.AppFrom).AsNoTracking().ToListAsync();

            // Nguá»“n: dĂ²ng thiáº¿u giá» báº¯t Ä‘áº§u/káº¿t thĂºc bá»‹ `continue` â€” bá» qua láº·ng láº½. Nay Äáº¾M ra.
            var skippedNoTime = raw.Count(x => x.AppFrom == default || x.AppTo == default);
            var valid = raw.Where(x => x.AppFrom != default && x.AppTo != default).ToList();

            static string ColorOf(string? code) => code switch
            {
                "BDDK" => "#F8CBAD",   // 248,203,173
                "SCC" => "#C9C9C9",    // 201,201,201
                "SCDS" => "#00B0F0",   // 0,176,240
                "SCK" => "#FFFF00",    // 255,255,0
                _ => "#008000",        // Color.Green
            };

            var shaped = valid.Select(x => new
            {
                x.CavityID, x.AppNo, x.PlateNo, x.CusName, x.ModelName, x.AppStatus,
                appTypeCode = x.AppTypeCode,
                color = ColorOf(x.AppTypeCode),
                // AppStatus "2" = ÄĂƒ XĂC NHáº¬N â‡’ nguá»“n váº½ dáº¥u sao trĂªn thanh.
                markStar = x.AppStatus == "2",
                appFrom = x.AppFrom.ToString("HH:mm"), appTo = x.AppTo.ToString("HH:mm"),
                // Náº±m ngoĂ i khung váº½ 6h-19h â‡’ nguá»“n KHĂ”NG hiá»ƒn thá»‹.
                outsideChartWindow = x.AppFrom < winFrom || x.AppTo > winTo,
            }).ToList();

            var outsideCount = shaped.Count(a => a.outsideChartWindow);
            var board = cavities.Select(cv => new
            {
                cavityID = cv.CavityNo, cavityName = cv.CavityName, cavityNo = cv.CavityNo,
                appointments = shaped.Where(a => a.CavityID == cv.CavityNo).ToList(),   // #399 ná»‘i theo mĂ£ khoang
            }).ToList();

            return Results.Ok(new
            {
                date = d0.ToString("yyyy-MM-dd"),
                chartWindow = new { from = winFrom.ToString("HH:mm"), to = winTo.ToString("HH:mm") },
                totalCavity = cavities.Count, totalApp = shaped.Count,
                outsideChartWindowCount = outsideCount,
                outsideChartWindowNote = outsideCount > 0
                    ? "CĂ³ lá»‹ch háº¹n náº±m NGOĂ€I khung váº½ 06:00-19:00 cá»§a nguá»“n â‡’ trĂªn WinForm chĂºng KHĂ”NG hiá»‡n, "
                      + "khoang trĂ´ng nhÆ° Ä‘ang trá»‘ng. ÄĂ¢y lĂ  áº©n dá»¯ liá»‡u lĂºc Váº¼, khĂ´ng pháº£i bá»™ lá»c truy váº¥n."
                    : null,
                skippedNoTime,
                skippedNoTimeNote = skippedNoTime > 0
                    ? "Nguá»“n `continue` bá» qua dĂ²ng thiáº¿u giá» báº¯t Ä‘áº§u/káº¿t thĂºc â€” láº·ng láº½, khĂ´ng Ä‘áº¿m, khĂ´ng cáº£nh bĂ¡o."
                    : null,
                colorLegend = new
                {
                    BDDK = "#F8CBAD", SCC = "#C9C9C9", SCDS = "#00B0F0", SCK = "#FFFF00", other = "#008000",
                },
                markStarNote = "Nguá»“n Ä‘Ă¡nh dáº¥u SAO khi AppStatus = \"2\" (Ä‘Ă£ xĂ¡c nháº­n). Báº£n port trÆ°á»›c chá»‰ lá»c "
                    + "Status != Cancelled â‡’ máº¥t phĂ¢n biá»‡t 'Ä‘Ă£ xĂ¡c nháº­n' vá»›i 'má»›i Ä‘áº·t'.",
                parseExactNote = "Káº¾T QUáº¢ Ă‚M TĂNH: form nĂ y parse ngĂ y báº±ng ParseExact(..., InvariantCulture) â€” "
                    + "ÄĂNG cĂ¡ch, ngÆ°á»£c háº³n DateTime.Now.ToString() phá»¥ thuá»™c vÄƒn hoĂ¡ á»Ÿ #421. CĂ¹ng cĂ¢y nguá»“n, hai lá»‘i lĂ m.",
                unassignedNote = "Lá»‹ch háº¹n CHÆ¯A gĂ¡n khoang khĂ´ng bao giá» lĂªn báº£ng â€” cáº£ nguá»“n láº«n báº£n port.",
                board,
            });
        }).RequireAuthorization();


        // ===== CĂ´ng ná»£ báº£o hiá»ƒm + thu tiá»n (InsDebit â€” port 1:1 FrmInsDebitSearch/FrmInsPaymentCreate, TCMotor) =====
        app.MapGet("/api/insdebits", async (AppDbContext db, ITenantContext t, string? q, string? status, bool? isDebit) =>
        {
            var query = db.InsDebits.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.DebitNo.Contains(q!) || (x.InsName != null && x.InsName.Contains(q!)) || (x.InsNo != null && x.InsNo.Contains(q!)) || (x.RONo != null && x.RONo.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status);
            // #1684 Â§12 â€” cung guard chkIsDebit voi FrmCusDebitSearch (xem chu thich tren /api/cusdebits).
            if (isDebit == true) query = query.Where(x => x.DebitAmount - x.PaidAmount > 0);
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.DebitNo, x.InsNo, x.InsName, x.RONo, x.DebitAmount, x.PaidAmount, balance = x.DebitAmount - x.PaidAmount, x.Status, x.Note,
                debitDate = x.DebitDate.HasValue ? x.DebitDate.Value.ToString("yyyy-MM-dd") : "", x.CreatedAt   // #1273 Â§12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalDebit = items.Sum(i => i.DebitAmount), totalPaid = items.Sum(i => i.PaidAmount), totalBalance = items.Sum(i => i.balance), items });
        }).RequireAuthorization();


        // Táº¡o cĂ´ng ná»£ báº£o hiá»ƒm (hĂ£ng BH ná»£ tiá»n bá»“i thÆ°á»ng theo RO). DebitAmount > 0.
        app.MapPost("/api/insdebits", async (InsDebitDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.DebitAmount <= 0) return Results.BadRequest(new { error = "Sá»‘ tiá»n cĂ´ng ná»£ pháº£i lá»›n hÆ¡n 0." });
            var no = "ID" + DateTime.Now.ToString("yyMMddHHmmss");
            var r = new InsDebit { OrgId = t.OrgId, DebitNo = no, InsNo = dto.InsNo, InsName = dto.InsName, RONo = dto.RONo, DebitAmount = dto.DebitAmount, PaidAmount = 0, DebitDate = dto.DebitDate ?? DateTime.Now, Note = dto.Note, Status = "Open" };
            db.InsDebits.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.DebitNo });
        }).RequireAuthorization();


        app.MapGet("/api/insdebits/{no}/payments", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.InsDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DebitNo == no);
            if (h is null) return Results.NotFound(new { no });
            var pays = await db.InsDebitPayments.Where(p => p.OrgId == t.OrgId && p.InsDebitId == h.Id).OrderBy(p => p.Id)
                .Select(p => new { p.PaymentAmount, p.Note, p.PaymentNo, p.DealerCode, p.PayPersonName, p.PayPersonIDCardNo, p.CreatedAt, payDate = p.PayDate.HasValue ? p.PayDate.Value.ToString("yyyy-MM-dd") : "" }).ToListAsync();   // #1408 Â§12
            return Results.Ok(new { h.DebitNo, h.DebitAmount, h.PaidAmount, balance = h.DebitAmount - h.PaidAmount, h.Status, count = pays.Count, payments = pays });
        }).RequireAuthorization();


        // Thu tiá»n cĂ´ng ná»£ báº£o hiá»ƒm (khĂ´ng vÆ°á»£t sá»‘ dÆ°; Ä‘á»§ tiá»n -> Paid).
        app.MapPost("/api/insdebits/{no}/payments", async (string no, InsDebitPaymentDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.InsDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DebitNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (dto.PaymentAmount <= 0) return Results.BadRequest(new { error = "Sá»‘ tiá»n thu pháº£i lá»›n hÆ¡n 0." });
            // ===== đŸ”´ #570 Sá»¬A CHĂ THĂCH SAI á» TRĂN â€” Äá»ŒC TRá»ŒN `checkPaymentFieldEmpty` (`Debit.cs`) =====
            // ChĂº thĂ­ch cÅ© ghi *"ngÆ°á»i ná»™p + CMND/CCCD ... Ä‘á»u Báº®T BUá»˜C"* â€” **sai**. Trong thĂ¢n hĂ m check,
            //   **cáº£ hai** guard Ä‘Ă³ náº±m trong má»™t khá»‘i `/* â€¦ */` **bá»‹ comment**:
            //     `/*  if (IsEmpty(strPayPersonName)) throw â€¦ Ser_CusDebit_PayPersonEmpty;`
            //     `    if (IsEmpty(strPayPersonIDCardNo)) throw â€¦ Ser_CusDebit_PayPersonIDEmpty;  */`
            //   â‡’ Nguá»“n hiá»‡n chá»‰ báº¯t buá»™c **ba** thá»©: `DealerCode` Â· `PaymentAmount` Â· `PayDate`.
            //   Hai tham sá»‘ kia **váº«n náº±m trong chá»¯ kĂ½ hĂ m** nĂªn Ä‘á»c chá»¯ kĂ½ sáº½ tÆ°á»Ÿng cĂ²n kiá»ƒm.
            //   đŸ“Œ MiniHTC **giá»¯** cháº·t hÆ¡n nguá»“n (váº«n báº¯t buá»™c) vĂ¬ phiáº¿u thu tiá»n máº·t cáº§n danh tĂ­nh ngÆ°á»i ná»™p â€”
            //     nhÆ°ng nay nĂ³i **Ä‘Ăºng** ráº±ng Ä‘Ă³ lĂ  **lá»±a chá»n cá»§a port**, khĂ´ng pháº£i guard cá»§a nguá»“n.
            // đŸ”´ **GUARD Sá» TIá»€N Cá»¦A NGUá»’N KHĂ”NG BAO GIá»œ CHáº Y ÄĂNG**:
            //     `if (!double.TryParse(strPaymentAmount, out result) && !double.IsPositiveInfinity(float.Parse(strPaymentAmount)))`
            //   Â· Chuá»—i **há»£p lá»‡** â‡’ `TryParse` true â‡’ váº¿ Ä‘áº§u **false** â‡’ bá» qua kiá»ƒm â‡’ sá»‘ **Ă¢m** váº«n lá»t.
            //   Â· Chuá»—i **khĂ´ng pháº£i sá»‘** â‡’ váº¿ Ä‘áº§u true â‡’ cháº¡y tiáº¿p `float.Parse(...)` â‡’ **nĂ©m `FormatException` thĂ´**,
            //     **khĂ´ng** pháº£i mĂ£ lá»—i nghiá»‡p vá»¥ `Ser_CusDebit_ReceptAmountNotNumber` mĂ  dĂ²ng nĂ y Ä‘á»‹nh nĂ©m.
            //   â‡’ MĂ£ lá»—i "sá»‘ tiá»n khĂ´ng pháº£i sá»‘" **khĂ´ng bao giá» tá»›i tay ngÆ°á»i dĂ¹ng**. Port kiá»ƒm sá»‘ Ă¢m/khĂ´ng pháº£i sá»‘ tá»­ táº¿.
            // â ï¸ `//, strCusID` â€” lá»i gá»i cĂ³ comment **Ä‘Ăºng tham sá»‘ nĂ y**, vĂ  hĂ m check cÅ©ng **khĂ´ng cĂ²n** tham sá»‘ Ä‘Ă³.
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ Ä‘áº¡i lĂ½." });
            if (string.IsNullOrWhiteSpace(dto.PayPersonName)) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn ngÆ°á»i ná»™p tiá»n." });
            if (string.IsNullOrWhiteSpace(dto.PayPersonIDCardNo)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ CMND/CCCD ngÆ°á»i ná»™p tiá»n." });
            if (dto.PayDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y thu tiá»n." });
            var balance = h.DebitAmount - h.PaidAmount;
            if (dto.PaymentAmount > balance) return Results.BadRequest(new { error = $"Sá»‘ tiá»n thu vÆ°á»£t sá»‘ dÆ° cĂ´ng ná»£ ({balance})." });
            db.InsDebitPayments.Add(new InsDebitPayment { OrgId = t.OrgId, InsDebitId = h.Id, PaymentAmount = dto.PaymentAmount, PayDate = dto.PayDate ?? DateTime.Now, Note = dto.Note,
                PaymentNo = "PM" + DateTime.Now.ToString("yyMMddHHmmss"), DealerCode = dto.DealerCode, PayPersonName = dto.PayPersonName, PayPersonIDCardNo = dto.PayPersonIDCardNo });
            h.PaidAmount += dto.PaymentAmount;
            if (h.PaidAmount >= h.DebitAmount) h.Status = "Paid";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.DebitNo, paidAmount = h.PaidAmount, balance = h.DebitAmount - h.PaidAmount, status = h.Status });
        }).RequireAuthorization();


        // ===== CĂ´ng ná»£ nhĂ  cung cáº¥p phá»¥ tĂ¹ng + thu tiá»n (SupplierDebit â€” port 1:1 FrmSuplierDebitCreate/FrmSupplierDebitSearch/FrmSupplierPaymentCreate, TCMotor DMSCarSv/Debit) =====
        app.MapGet("/api/supplierdebits", async (AppDbContext db, ITenantContext t, string? supplier, string? supplierName, string? status, bool? isDebit) =>
        {
            var query = db.SupplierDebits.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(supplier)) query = query.Where(x => x.SupplierCode == supplier);
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status);
            // #1684 Â§12 â€” cung guard chkIsDebit voi FrmCusDebitSearch (xem chu thich o /api/cusdebits).
            if (isDebit == true) query = query.Where(x => x.DebitAmount - x.PaidAmount > 0);
            var rows = await query.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            // #1684 Â§12 FrmSupplierDebitSearch loc theo txtSupplierName.Text (TEN NCC), khong theo ma â€”
            // SupplierDebit chi luu SupplierCode => join sang danh muc SerMstSuppliers lay SupplierName.
            var codes = rows.Select(x => x.SupplierCode).Distinct().ToList();
            var names = await db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId && codes.Contains(x.SupplierCode))
                .ToDictionaryAsync(x => x.SupplierCode, x => x.SupplierName);
            var items = rows.Select(x => new
            {
                x.Id, x.SupplierCode, supplierName = names.TryGetValue(x.SupplierCode, out var sn) ? sn : null, x.StockInNo, x.DebitAmount, x.PaidAmount, balance = x.DebitAmount - x.PaidAmount, x.Status, x.Note,
                debitDate = x.DebitDate.HasValue ? x.DebitDate.Value.ToString("yyyy-MM-dd") : "", x.CreatedAt   // #1273 Â§12
            }).ToList();
            if (!string.IsNullOrWhiteSpace(supplierName))
                items = items.Where(x => x.supplierName != null && x.supplierName.Contains(supplierName!, StringComparison.OrdinalIgnoreCase)).ToList();
            return Results.Ok(new { count = items.Count, totalDebit = items.Sum(i => i.DebitAmount), totalPaid = items.Sum(i => i.PaidAmount), totalBalance = items.Sum(i => i.balance), items });
        }).RequireAuthorization();


        // Táº¡o/cá»™ng dá»“n ná»£ NCC theo (SupplierCode, StockInNo) â€” khá»›p Check_HaveDebit_01 WinForm gá»‘c.
        app.MapPost("/api/supplierdebits", async (SupplierDebitDto dto, AppDbContext db, ITenantContext t) =>
        {
            var supplier = (dto.SupplierCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(supplier)) return Results.BadRequest(new { error = "ChÆ°a chá»n nhĂ  cung cáº¥p." });
            if (dto.DebitAmount <= 0) return Results.BadRequest(new { error = "Sá»‘ tiá»n ná»£ pháº£i lá»›n hÆ¡n 0." });
            if (dto.DebitDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y tráº£ ná»£." });
            var stockIn = (dto.StockInNo ?? "").Trim();
            // audit 2026-09-03: CheckDebitAmount() gá»‘c cháº·n sá»‘ tiá»n ná»£ > dDefaultDebitAmount (sá»‘ tiá»n pháº£i tráº£ = tá»•ng phiáº¿u nháº­p) â€” port trÆ°á»›c thiáº¿u guard nĂ y.
            if (!string.IsNullOrWhiteSpace(stockIn))
            {
                var stockInTotal = await (from h in db.PartStockIns.Where(x => x.OrgId == t.OrgId && x.StockInNo == stockIn) join l in db.PartStockInLines on h.Id equals l.StockInId select (decimal?)l.AfterTax).SumAsync();   // #378 tá»•ng sau thuáº¿ cĂ¡c dĂ²ng (báº£n chuáº©n khĂ´ng lÆ°u TotalAmount)
                if (stockInTotal is not null)
                {
                    var already = await db.SupplierDebits.Where(x => x.OrgId == t.OrgId && x.SupplierCode == supplier && x.StockInNo == stockIn).Select(x => x.DebitAmount).FirstOrDefaultAsync();
                    if (already + dto.DebitAmount > stockInTotal.Value)
                        return Results.BadRequest(new { error = $"Sá»‘ tiá»n ná»£ vÆ°á»£t quĂ¡ sá»‘ tiá»n pháº£i tráº£ ({stockInTotal.Value})." });
                }
            }
            var row = await db.SupplierDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SupplierCode == supplier && x.StockInNo == stockIn);
            var isNew = row is null;
            if (isNew) { row = new SupplierDebit { OrgId = t.OrgId, SupplierCode = supplier, StockInNo = stockIn, Status = "Open" }; db.SupplierDebits.Add(row); }
            row!.DebitAmount += dto.DebitAmount; row.DebitDate = dto.DebitDate; row.Note = dto.Note;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SupplierCode, row.StockInNo, row.DebitAmount, isNew });
        }).RequireAuthorization();


        app.MapDelete("/api/supplierdebits/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.SupplierDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            db.SupplierDebits.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        }).RequireAuthorization();


        app.MapGet("/api/supplierdebits/{id:long}/payments", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.SupplierDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var pays = await db.SupplierDebitPayments.Where(p => p.OrgId == t.OrgId && p.SupplierDebitId == h.Id).OrderBy(p => p.Id)
                .Select(p => new { p.PaymentAmount, p.Note, p.PaymentNo, p.DealerCode, p.PayPersonName, p.PayPersonIDCardNo, p.CreatedAt, payDate = p.PayDate.HasValue ? p.PayDate.Value.ToString("yyyy-MM-dd") : "" }).ToListAsync();   // #1408 Â§12
            return Results.Ok(new { h.Id, h.SupplierCode, h.StockInNo, h.DebitAmount, h.PaidAmount, balance = h.DebitAmount - h.PaidAmount, h.Status, count = pays.Count, payments = pays });   // #1410 Â§12
        }).RequireAuthorization();


        // Thanh toĂ¡n ná»£ NCC (khĂ´ng vÆ°á»£t sá»‘ dÆ°; Ä‘á»§ tiá»n -> Paid).
        app.MapPost("/api/supplierdebits/{id:long}/payments", async (long id, SupplierDebitPaymentDto dto, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.SupplierDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            if (dto.PaymentAmount <= 0) return Results.BadRequest(new { error = "Sá»‘ tiá»n tráº£ pháº£i lá»›n hÆ¡n 0." });
            // ===== đŸ”´ #570 Sá»¬A CHĂ THĂCH SAI á» TRĂN â€” Äá»ŒC TRá»ŒN `checkPaymentFieldEmpty` (`Debit.cs`) =====
            // ChĂº thĂ­ch cÅ© ghi *"ngÆ°á»i ná»™p + CMND/CCCD ... Ä‘á»u Báº®T BUá»˜C"* â€” **sai**. Trong thĂ¢n hĂ m check,
            //   **cáº£ hai** guard Ä‘Ă³ náº±m trong má»™t khá»‘i `/* â€¦ */` **bá»‹ comment**:
            //     `/*  if (IsEmpty(strPayPersonName)) throw â€¦ Ser_CusDebit_PayPersonEmpty;`
            //     `    if (IsEmpty(strPayPersonIDCardNo)) throw â€¦ Ser_CusDebit_PayPersonIDEmpty;  */`
            //   â‡’ Nguá»“n hiá»‡n chá»‰ báº¯t buá»™c **ba** thá»©: `DealerCode` Â· `PaymentAmount` Â· `PayDate`.
            //   Hai tham sá»‘ kia **váº«n náº±m trong chá»¯ kĂ½ hĂ m** nĂªn Ä‘á»c chá»¯ kĂ½ sáº½ tÆ°á»Ÿng cĂ²n kiá»ƒm.
            //   đŸ“Œ MiniHTC **giá»¯** cháº·t hÆ¡n nguá»“n (váº«n báº¯t buá»™c) vĂ¬ phiáº¿u thu tiá»n máº·t cáº§n danh tĂ­nh ngÆ°á»i ná»™p â€”
            //     nhÆ°ng nay nĂ³i **Ä‘Ăºng** ráº±ng Ä‘Ă³ lĂ  **lá»±a chá»n cá»§a port**, khĂ´ng pháº£i guard cá»§a nguá»“n.
            // đŸ”´ **GUARD Sá» TIá»€N Cá»¦A NGUá»’N KHĂ”NG BAO GIá»œ CHáº Y ÄĂNG**:
            //     `if (!double.TryParse(strPaymentAmount, out result) && !double.IsPositiveInfinity(float.Parse(strPaymentAmount)))`
            //   Â· Chuá»—i **há»£p lá»‡** â‡’ `TryParse` true â‡’ váº¿ Ä‘áº§u **false** â‡’ bá» qua kiá»ƒm â‡’ sá»‘ **Ă¢m** váº«n lá»t.
            //   Â· Chuá»—i **khĂ´ng pháº£i sá»‘** â‡’ váº¿ Ä‘áº§u true â‡’ cháº¡y tiáº¿p `float.Parse(...)` â‡’ **nĂ©m `FormatException` thĂ´**,
            //     **khĂ´ng** pháº£i mĂ£ lá»—i nghiá»‡p vá»¥ `Ser_CusDebit_ReceptAmountNotNumber` mĂ  dĂ²ng nĂ y Ä‘á»‹nh nĂ©m.
            //   â‡’ MĂ£ lá»—i "sá»‘ tiá»n khĂ´ng pháº£i sá»‘" **khĂ´ng bao giá» tá»›i tay ngÆ°á»i dĂ¹ng**. Port kiá»ƒm sá»‘ Ă¢m/khĂ´ng pháº£i sá»‘ tá»­ táº¿.
            // â ï¸ `//, strCusID` â€” lá»i gá»i cĂ³ comment **Ä‘Ăºng tham sá»‘ nĂ y**, vĂ  hĂ m check cÅ©ng **khĂ´ng cĂ²n** tham sá»‘ Ä‘Ă³.
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ Ä‘áº¡i lĂ½." });
            if (string.IsNullOrWhiteSpace(dto.PayPersonName)) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn ngÆ°á»i ná»™p tiá»n." });
            if (string.IsNullOrWhiteSpace(dto.PayPersonIDCardNo)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ CMND/CCCD ngÆ°á»i ná»™p tiá»n." });
            if (dto.PayDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y thu tiá»n." });
            var balance = h.DebitAmount - h.PaidAmount;
            if (dto.PaymentAmount > balance) return Results.BadRequest(new { error = $"Sá»‘ tiá»n tráº£ vÆ°á»£t sá»‘ dÆ° cĂ´ng ná»£ ({balance})." });
            db.SupplierDebitPayments.Add(new SupplierDebitPayment { OrgId = t.OrgId, SupplierDebitId = h.Id, PaymentAmount = dto.PaymentAmount, PayDate = dto.PayDate ?? DateTime.Now, Note = dto.Note,
                PaymentNo = "PM" + DateTime.Now.ToString("yyMMddHHmmss"), DealerCode = dto.DealerCode, PayPersonName = dto.PayPersonName, PayPersonIDCardNo = dto.PayPersonIDCardNo });
            h.PaidAmount += dto.PaymentAmount;
            if (h.PaidAmount >= h.DebitAmount) h.Status = "Paid";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, paidAmount = h.PaidAmount, balance = h.DebitAmount - h.PaidAmount, status = h.Status });
        }).RequireAuthorization();


        // ===== đŸ”´ PHĂ‚N Bá»” 1 PHIáº¾U THU sang NHIá»€U CĂ”NG Ná»¢ (luáº­t cá»§a nguá»“n mĂ  port cÅ© lĂ m máº¥t) =====
        // Nguá»“n BizCarSv.Debit.cs:2976-3007: 1 phiáº¿u thu (Ser_Payment) sinh NHIá»€U dĂ²ng Ser_PaymentDetail,
        // tráº£ láº§n lÆ°á»£t cĂ¡c cĂ´ng ná»£ CHÆ¯A Háº¾T DÆ¯ cho tá»›i khi háº¿t tiá»n. Port cÅ© gáº¯n CHáº¶T 1 láº§n thu = 1 cĂ´ng ná»£
        // â‡’ thu 1 láº§n cho nhiá»u RO pháº£i tá»± tay bá»• ra tá»«ng dĂ²ng, vĂ  sá»‘ phiáº¿u thu khĂ´ng ná»‘i Ä‘Æ°á»£c cĂ¡c dĂ²ng Ä‘Ă³ vá»›i nhau.
        // Ba chá»§ thá»ƒ (khĂ¡ch hĂ ng / báº£o hiá»ƒm / nhĂ  cung cáº¥p) dĂ¹ng CHUNG luáº­t nĂ y â€” nguá»“n chá»‰ khĂ¡c cá»™t khoĂ¡.
        app.MapPost("/api/debits/allocate-payment", async (
            string subject, SerPaymentAllocateDto dto, AppDbContext db, ITenantContext t) =>
        {
            subject = (subject ?? "").Trim().ToLowerInvariant();
            if (subject != "cus" && subject != "ins" && subject != "supplier")
                return Results.BadRequest(new { error = "subject pháº£i lĂ  cus | ins | supplier." });

            // Guard cá»§a nguá»“n (checkPaymentFieldEmpty).
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ Ä‘áº¡i lĂ½." });
            if (dto.PaymentAmount <= 0) return Results.BadRequest(new { error = "Sá»‘ tiá»n thu pháº£i lá»›n hÆ¡n 0." });
            if (string.IsNullOrWhiteSpace(dto.PayPersonName)) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn ngÆ°á»i ná»™p tiá»n." });
            if (string.IsNullOrWhiteSpace(dto.PayPersonIDCardNo)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ CMND/CCCD ngÆ°á»i ná»™p tiá»n." });
            if (dto.PayDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y thu tiá»n." });
            if (string.IsNullOrWhiteSpace(dto.SubjectKey))
                return Results.BadRequest(new { error = "ChÆ°a chá»n chá»§ thá»ƒ cĂ´ng ná»£ (mĂ£ KH / sá»‘ HÄ báº£o hiá»ƒm / mĂ£ NCC)." });

            var payNo = "PM" + DateTime.Now.ToString("yyMMddHHmmss");
            var payDate = dto.PayDate;
            var remaining = dto.PaymentAmount;
            var allocated = new List<object>();

            // â ï¸ Lá»†CH CĂ“ CHá»¦ ÄĂCH so vá»›i nguá»“n: nguá»“n so sĂ¡nh "dÆ° ná»£ > tiá»n cĂ²n láº¡i" nĂªn khi Báº°NG NHAU sáº½ Ä‘i nhĂ¡nh
            // else rá»“i vĂ²ng sau sinh thĂªm 1 dĂ²ng phĂ¢n bá»• Sá» TIá»€N 0. á» Ä‘Ă¢y dá»«ng ngay khi háº¿t tiá»n.
            // Tiá»n dÆ° (náº¿u tráº£ quĂ¡ tá»•ng ná»£) KHĂ”NG bá»‹ cháº·n â€” giá»‘ng nguá»“n â€” mĂ  tráº£ vá» á»Ÿ "unallocated".
            if (subject == "cus")
            {
                var debts = await db.CusDebits.Where(x => x.OrgId == t.OrgId && x.CusId == dto.SubjectKey
                                && x.DebitAmount > x.PaidAmount).AsTracking().OrderBy(x => x.Id).ToListAsync(); // vinacore:tracked-write
                foreach (var h in debts)
                {
                    if (remaining <= 0) break;
                    var left = h.DebitAmount - h.PaidAmount;
                    var take = left > remaining ? remaining : left;
                    db.CusDebitPayments.Add(new CusDebitPayment { OrgId = t.OrgId, CusDebitId = h.Id, PaymentAmount = take,
                        PayDate = payDate, Note = dto.Note, PaymentNo = payNo, DealerCode = dto.DealerCode,
                        PayPersonName = dto.PayPersonName, PayPersonIDCardNo = dto.PayPersonIDCardNo });
                    h.PaidAmount += take;
                    if (h.PaidAmount >= h.DebitAmount) h.Status = "Paid";
                    remaining -= take;
                    allocated.Add(new { debitNo = h.DebitNo, amount = take, status = h.Status });
                }
            }
            else if (subject == "ins")
            {
                var debts = await db.InsDebits.Where(x => x.OrgId == t.OrgId && x.InsNo == dto.SubjectKey
                                && x.DebitAmount > x.PaidAmount).AsTracking().OrderBy(x => x.Id).ToListAsync(); // vinacore:tracked-write
                foreach (var h in debts)
                {
                    if (remaining <= 0) break;
                    var left = h.DebitAmount - h.PaidAmount;
                    var take = left > remaining ? remaining : left;
                    db.InsDebitPayments.Add(new InsDebitPayment { OrgId = t.OrgId, InsDebitId = h.Id, PaymentAmount = take,
                        PayDate = payDate, Note = dto.Note, PaymentNo = payNo, DealerCode = dto.DealerCode,
                        PayPersonName = dto.PayPersonName, PayPersonIDCardNo = dto.PayPersonIDCardNo });
                    h.PaidAmount += take;
                    if (h.PaidAmount >= h.DebitAmount) h.Status = "Paid";
                    remaining -= take;
                    allocated.Add(new { debitNo = h.DebitNo, amount = take, status = h.Status });
                }
            }
            else
            {
                var debts = await db.SupplierDebits.Where(x => x.OrgId == t.OrgId && x.SupplierCode == dto.SubjectKey
                                && x.DebitAmount > x.PaidAmount).AsTracking().OrderBy(x => x.Id).ToListAsync(); // vinacore:tracked-write
                foreach (var h in debts)
                {
                    if (remaining <= 0) break;
                    var left = h.DebitAmount - h.PaidAmount;
                    var take = left > remaining ? remaining : left;
                    db.SupplierDebitPayments.Add(new SupplierDebitPayment { OrgId = t.OrgId, SupplierDebitId = h.Id, PaymentAmount = take,
                        PayDate = payDate, Note = dto.Note, PaymentNo = payNo, DealerCode = dto.DealerCode,
                        PayPersonName = dto.PayPersonName, PayPersonIDCardNo = dto.PayPersonIDCardNo });
                    h.PaidAmount += take;
                    if (h.PaidAmount >= h.DebitAmount) h.Status = "Paid";
                    remaining -= take;
                    allocated.Add(new { debitNo = h.StockInNo ?? "", amount = take, status = h.Status });
                }
            }

            if (allocated.Count == 0)
                return Results.BadRequest(new { error = "Chá»§ thá»ƒ nĂ y khĂ´ng cĂ²n cĂ´ng ná»£ nĂ o chÆ°a tráº£ háº¿t." });

            await db.SaveChangesAsync();
            return Results.Ok(new { paymentNo = payNo, subject, subjectKey = dto.SubjectKey,
                paymentAmount = dto.PaymentAmount, allocatedAmount = dto.PaymentAmount - remaining,
                unallocated = remaining, count = allocated.Count, allocated });
        }).RequireAuthorization();


        // Tra 1 phiáº¿u thu theo Sá» PHIáº¾U â€” gom cĂ¡c dĂ²ng phĂ¢n bá»• cá»§a cĂ¹ng láº§n ná»™p (cáº£ 3 chá»§ thá»ƒ).
        app.MapGet("/api/debits/payments/{paymentNo}", async (string paymentNo, AppDbContext db, ITenantContext t) =>
        {
            var no = paymentNo.Trim();
            var cus = await db.CusDebitPayments.Where(x => x.OrgId == t.OrgId && x.PaymentNo == no)
                .Select(x => new { subject = "cus", x.PaymentAmount, x.DealerCode, x.PayPersonName, x.PayPersonIDCardNo, x.Note,
                    payDate = x.PayDate.HasValue ? x.PayDate.Value.ToString("yyyy-MM-dd") : "", x.CreatedAt }).ToListAsync();   // #1324 Â§12
            var ins = await db.InsDebitPayments.Where(x => x.OrgId == t.OrgId && x.PaymentNo == no)
                .Select(x => new { subject = "ins", x.PaymentAmount, x.DealerCode, x.PayPersonName, x.PayPersonIDCardNo, x.Note,
                    payDate = x.PayDate.HasValue ? x.PayDate.Value.ToString("yyyy-MM-dd") : "", x.CreatedAt }).ToListAsync();   // #1324 Â§12
            var sup = await db.SupplierDebitPayments.Where(x => x.OrgId == t.OrgId && x.PaymentNo == no)
                .Select(x => new { subject = "supplier", x.PaymentAmount, x.DealerCode, x.PayPersonName, x.PayPersonIDCardNo, x.Note,
                    payDate = x.PayDate.HasValue ? x.PayDate.Value.ToString("yyyy-MM-dd") : "", x.CreatedAt }).ToListAsync();   // #1324 Â§12
            var all = cus.Concat(ins).Concat(sup).ToList();
            if (all.Count == 0) return Results.NotFound(new { paymentNo = no });
            return Results.Ok(new { paymentNo = no, count = all.Count, totalAmount = all.Sum(x => x.PaymentAmount), lines = all });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o cĂ´ng ná»£ (report tĂ¡i-dĂ¹ng CusDebit + InsDebit â€” port 1:1 FrmReportTotalCusDebit/InsDebit/ReceivableDebit + FrmReportSerPaymentGet, TCMotor) =====
        // Tá»•ng cĂ´ng ná»£ pháº£i thu: gá»™p dÆ° ná»£ khĂ¡ch hĂ ng + hĂ£ng báº£o hiá»ƒm (má»—i bĂªn 1 nhĂ³m), cĂ³ tá»•ng cá»™ng.
        app.MapGet("/api/report/receivable-debt", async (AppDbContext db, ITenantContext t, string? debtorType) =>
        {
            var cus = await db.CusDebits.Where(x => x.OrgId == t.OrgId && x.DebitAmount > x.PaidAmount)
                .GroupBy(x => new { x.CusId, x.CusName })
                .Select(g => new { debtorType = "Customer", code = g.Key.CusId, name = g.Key.CusName, debit = g.Sum(x => x.DebitAmount), paid = g.Sum(x => x.PaidAmount), balance = g.Sum(x => x.DebitAmount - x.PaidAmount) }).ToListAsync();
            var ins = await db.InsDebits.Where(x => x.OrgId == t.OrgId && x.DebitAmount > x.PaidAmount)
                .GroupBy(x => new { x.InsNo, x.InsName })
                .Select(g => new { debtorType = "Insurance", code = g.Key.InsNo, name = g.Key.InsName, debit = g.Sum(x => x.DebitAmount), paid = g.Sum(x => x.PaidAmount), balance = g.Sum(x => x.DebitAmount - x.PaidAmount) }).ToListAsync();
            var all = cus.Concat(ins).ToList();
            if (!string.IsNullOrWhiteSpace(debtorType)) all = all.Where(r => r.debtorType == debtorType).ToList();
            all = all.OrderByDescending(r => r.balance).ToList();
            return Results.Ok(new { totalCustomer = cus.Sum(r => r.balance), totalInsurance = ins.Sum(r => r.balance), grandTotal = all.Sum(r => r.balance), rows = all });
        }).RequireAuthorization();


        // ===== đŸ”´ #215 TĂŒM KIáº¾M CĂ”NG Ná»¢ (3 loáº¡i) â€” `SerCusDebitSearch` =====
        // MĂ n gá»‘c: `Views/Debit/FrmCusDebitSearch.cs` (258 dĂ²ng, DMSCarSv) â€” hai nĂºt `btnSearch` Â· `btnExit`.
        // Nguá»“n: `TERP.BizCarSv/BizCarSv.Debit.cs:1632`; WS LIVE (`WSCarSv.asmx.cs:18250`) gá»i Ä‘Ăºng hĂ m nĂ y.
        // BÆ¯á»C 3B: md5 Cáº¢ FILE `9119d491` (3784 dĂ²ng) KHá»P 2 mĂ¡y.
        //
        // đŸ”´ PHĂT HIá»†N GIáº¢I THĂCH #213/#214: nguá»“n lá»c **`d.DebitType = @DebitType` VĂ€ `r.PaymentType = @DebitType`**
        //    â€” tá»©c mĂ£ loáº¡i ná»£ vĂ  mĂ£ loáº¡i phiáº¿u thu DĂ™NG CHUNG má»™t bá»™ háº±ng `TConst.SerDebitType` (Const.Main.cs:372):
        //      **1 = khĂ¡ch hĂ ng Â· 2 = báº£o hiá»ƒm Â· 3 = nhĂ  cung cáº¥p**.
        //    â‡’ `PaymentType='1'` á»Ÿ #213 vĂ  `'2'` á»Ÿ #214 khĂ´ng pháº£i hai quy Æ°á»›c rá»i ráº¡c mĂ  lĂ  CĂ™NG má»™t báº£ng mĂ£.
        //    Nguá»“n cĂ³ háº³n ba nhĂ¡nh SQL theo `DebitType` (1632: khĂ¡ch hĂ ng Â· 1876: báº£o hiá»ƒm Â· 1930: nhĂ  cung cáº¥p).
        //
        // đŸ”´ Bá»™ lá»c cá»§a nguá»“n dá»±ng báº±ng `SqlUtils.BuildClause` vá»›i chuá»—i Ä‘iá»u kiá»‡n Ä‘Ă£ ghĂ©p sáºµn á»Ÿ táº§ng service:
        //    tĂªn/hĂ£ng BH/NCC nháº­n dáº¡ng `"like %giĂ¡ trá»‹%"` â‡’ **so khá»›p CHá»¨A, khĂ´ng phĂ¢n biá»‡t hoa thÆ°á»ng**.
        //    RiĂªng `strIsDebit`: náº¿u = `Flag.Active` ("1") thĂ¬ thĂ nh `"> 0"`, ngÆ°á»£c láº¡i **chuá»—i rá»—ng â‡’ Bá» Háº²N Ä‘iá»u kiá»‡n**
        //    (khĂ´ng pháº£i lá»c `= 0`). NghÄ©a lĂ : báº­t cá» â‡’ chá»‰ hiá»‡n dĂ²ng CĂ’N ná»£; táº¯t cá» â‡’ hiá»‡n Táº¤T Cáº¢.
        // ===== đŸ”´ #559 VĂ `/api/debits/search` â€” TRáº¢ HAI Ná»¢ CĂ“ TĂN + GHI NHáº¬N Lá»–I `FULL JOIN` =====
        // Nguá»“n: `BizCarSv.Debit.cs:1632 SerCusDebitSearch` (Ä‘Ă£ port á»Ÿ cá»¥m #213/#214/#215).
        // Hai bá»™ lá»c tá»«ng ghi *"chÆ°a ná»‘i, KHĂ”NG bá»‹a"* nay **tráº£ Ä‘Æ°á»£c**, vĂ¬ hai cá»™t cáº§n thiáº¿t Ä‘Ă£ cĂ³:
        //   Â· `dealerCode` â€” cá»™t `CusDebit.DealerCode` vá»«a thĂªm á»Ÿ **#557 Â§12**;
        //   Â· `plateNo` â€” ná»‘i qua `RONo` sang `RepairOrders.LicensePlate` (nguá»“n ná»‘i `c.PlateNo` trĂªn báº£ng khĂ¡ch).
        //   â ï¸ RiĂªng `groupName` (`sg.GroupName`) **váº«n lĂ  ná»£**: MiniHTC chÆ°a cĂ³ báº£ng nhĂ³m khĂ¡ch hĂ ng.
        //
        // đŸ”´đŸ”´ **#568 RĂT Láº I Káº¾T LUáº¬N Cá»¦A #558/#559 â€” KHĂ”NG CĂ“ Lá»–I `FULL JOIN` NĂ€O á» ÄĂ‚Y**:
        //   #558 vĂ  #559 ghi ráº±ng `zzzzClauseJoin_Debit` luĂ´n Ä‘Æ°á»£c thay báº±ng `"ON d1.CusID = r1.CusID"` nĂªn ná»£
        //   báº£o hiá»ƒm/NCC bá»‹ tĂ¡ch Ä‘Ă´i. **Sai** â€” vĂ¬ tĂ´i má»›i Ä‘á»c **nhĂ¡nh Ä‘áº§u tiĂªn**. Äá»c trá»n hĂ m thĂ¬ tháº¥y
        //   `SerCusDebitSearch` cĂ³ **BA nhĂ¡nh** theo `strDebitType`, má»—i nhĂ¡nh thay báº±ng **khoĂ¡ Ä‘Ăºng cá»§a loáº¡i Ä‘Ă³**:
        //     `if (StringEqual(strDebitType, TConst.SerDebitType.**CusDebit**))`      â†’ `"ON d1.CusID = r1.CusID"`
        //     `if (StringEqual(strDebitType, TConst.SerDebitType.**InsuranceDebit**))` â†’ `"ON d1.**InsNo** = r1.InsNo"`
        //     `if (StringEqual(strDebitType, TConst.SerDebitType.**SupplierDebit**))` â†’ `"ON d1.**SupplierID** = r1.SupplierID"`
        //   â‡’ DĂ²ng `--ON d1.CusID = r1.CusID and d1.InsNo=â€¦ and d1.SupplierID=â€¦` lĂ  **phÆ°Æ¡ng Ă¡n gá»™p má»™t láº§n** Ä‘Ă£ bá»‹
        //     **thay báº±ng ba nhĂ¡nh riĂªng** â€” nĂ³ lĂ  **mĂ£ cÅ©**, khĂ´ng pháº£i "Ä‘iá»u kiá»‡n Ä‘Ăºng bá»‹ bá» quĂªn".
        //   đŸ“Œ BĂ i há»c quy trĂ¬nh: cá» `zzzzXxx` trong chuá»—i SQL **khĂ´ng** nĂ³i nĂ³ Ä‘Æ°á»£c thay báº±ng gĂ¬. Pháº£i grep **má»i**
        //     lá»i gá»i `Replace(â€¦, "zzzzXxx", â€¦)` trong hĂ m â€” cĂ³ thá»ƒ cĂ³ **nhiá»u lá»i gá»i á»Ÿ nhiá»u nhĂ¡nh**.
        //     Äá»c má»™t lá»i gá»i rá»“i káº¿t luáº­n lĂ  Ä‘Ăºng kiá»ƒu lá»—i mĂ  chĂ­nh #562 Ä‘Ă£ dáº¡y: **má»™t nhĂ¡nh khĂ´ng Ä‘áº¡i diá»‡n cáº£ hĂ m**.
        //
        // đŸ”´ **Lá»–I THáº¬T PHĂT HIá»†N KHI Äá»ŒC TRá»ŒN BA NHĂNH â€” TIá»€N Tá» `and` Bá» Bá» TRá»NG á» NHĂNH Báº¢O HIá»‚M**:
        //     nhĂ¡nh khĂ¡ch:     `BuildClause(**"and "**, "c.CusName", strNameConditionList, "@p", â€¦)`
        //     nhĂ¡nh báº£o hiá»ƒm:  `BuildClause(**""**,     "c.CusName", strNameConditionList, "@p", â€¦)`   â† **rá»—ng**
        //   `BuildClause` káº¿t báº±ng `string.Format("{0} ({1})", strOperatorPrefix, â€¦)` â‡’ tiá»n tá»‘ rá»—ng sinh ra
        //   `" ((c.CusName = @p3))"` **khĂ´ng cĂ³ `and`** Ä‘á»©ng trÆ°á»›c, dĂ¡n tháº³ng vĂ o `WHERE` sau má»‡nh Ä‘á» khĂ¡c
        //   â‡’ **lá»—i cĂº phĂ¡p SQL** â‡’ **cáº£ bĂ¡o cĂ¡o nĂ©m lá»—i** má»—i khi ngÆ°á»i dĂ¹ng lá»c **tĂªn khĂ¡ch** á»Ÿ loáº¡i ná»£ **báº£o hiá»ƒm**.
        //   KhĂ´ng pháº£i "bá» im láº·ng" nhÆ° #410 â€” Ä‘Ă¢y lĂ  **há»ng to tiáº¿ng**, nhÆ°ng chá»‰ trĂªn Ä‘Ăºng má»™t tá»• há»£p tham sá»‘.
        // â ï¸ `BuildClause` cĂ²n `strConditionList.Trim().**ToUpper()**` â‡’ **má»i giĂ¡ trá»‹ lá»c bá»‹ viáº¿t hoa** trÆ°á»›c khi
        //   thĂ nh tham sá»‘. Vá»›i collation phĂ¢n biá»‡t hoaâ€“thÆ°á»ng thĂ¬ lá»c theo tĂªn **khĂ´ng khá»›p gĂ¬ cáº£**.
        // đŸ”´ **Chá»‰ `DealerCode` Ä‘Æ°á»£c bá»c toĂ¡n tá»­; cĂ¡c bá»™ lá»c khĂ¡c thĂ¬ khĂ´ng** â€” báº±ng chá»©ng trá»±c tiáº¿p cho báº«y #410:
        //     `BuildClause("and", "c.DealerCode", **"=" + strDealerCodeConditionList**, â€¦)`
        //     `BuildClause("and", "c.CusID", strCusIDConditionList, â€¦)`   â† **khĂ´ng** toĂ¡n tá»­ â‡’ **bá» im láº·ng**
        //     `BuildClause("and", "c.PlateNo", strPlateNoConditionList, â€¦)` â† **khĂ´ng** toĂ¡n tá»­
        //   â ï¸ Má»™t lá»i gá»i cĂ²n viáº¿t `"and "` (**thá»«a dáº¥u cĂ¡ch**) â€” vĂ´ háº¡i, nhÆ°ng lĂ  dáº¥u váº¿t chĂ©p tay.
        // â ï¸ Ba tham sá»‘ bá»‹ **bake**: `d.DealerCode = '@DealerCode'` Â· `d.DebitType = '@DebitType'` Â·
        //   `r.PaymentType = '@DebitType'`. âª Kiá»ƒm tra Ă¢m tĂ­nh: hai báº£ng mĂ£ **trĂ¹ng giĂ¡ trá»‹**
        //   (`SerDebitType 1/2/3` â†” `SerPaymentType 1/2/3`) nĂªn dĂ¹ng chung **hiá»‡n Ä‘Ăºng** â€” nhÆ°ng lĂ  phá»¥ thuá»™c ngáº§m.
        app.MapGet("/api/debits/search", async (AppDbContext db, ITenantContext t,
            string? debitType, string? name, string? plateNo, string? insName, string? supplierName, string? isDebit,
            string? dealerCode) =>
        {
            var dt = (debitType ?? "1").Trim();
            if (dt is not ("1" or "2" or "3"))
                return Results.BadRequest(new { error = "Loáº¡i cĂ´ng ná»£ chá»‰ nháº­n 1 (khĂ¡ch hĂ ng) | 2 (báº£o hiá»ƒm) | 3 (nhĂ  cung cáº¥p)." });
            var onlyDebt = (isDebit ?? "").Trim() == "1";   // nguá»“n: Flag.Active â‡’ "> 0"; ngÆ°á»£c láº¡i bá» háº³n Ä‘iá»u kiá»‡n

            var rows = new List<object>();
            if (dt == "1")
            {
                var q1 = db.CusDebits.Where(x => x.OrgId == t.OrgId);
                if (!string.IsNullOrWhiteSpace(name)) q1 = q1.Where(x => x.CusName != null && x.CusName.ToLower().Contains(name!.Trim().ToLower()));
                // #559 dealerCode â€” bá»™ lá»c DUY NHáº¤T Ä‘Æ°á»£c nguá»“n bá»c toĂ¡n tá»­ "=".
                if (!string.IsNullOrWhiteSpace(dealerCode)) q1 = q1.Where(x => x.DealerCode == dealerCode!.Trim());
                // #559 plateNo â€” nguá»“n lá»c c.PlateNo; MiniHTC ná»‘i qua RONo sang lá»‡nh sá»­a chá»¯a.
                if (!string.IsNullOrWhiteSpace(plateNo))
                {
                    var pl = plateNo!.Trim().ToLower();
                    var roNos = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.LicensePlate.ToLower().Contains(pl))
                        .Select(r => r.RONo).ToListAsync();
                    q1 = q1.Where(x => x.RONo != null && roNos.Contains(x.RONo!));
                }
                var list = await q1.GroupBy(x => new { x.CusId, x.CusName })
                    .Select(g => new { g.Key.CusId, g.Key.CusName, Debit = g.Sum(x => x.DebitAmount), Paid = g.Sum(x => x.PaidAmount) })
                    .ToListAsync();
                rows.AddRange(list.Select(x => new { code = x.CusId, itemName = x.CusName, debitType = dt,
                                                    debitAmount = x.Debit, paymentAmount = x.Paid, remain = x.Debit - x.Paid })
                                  .Where(r => !onlyDebt || r.remain > 0).Cast<object>());
            }
            else if (dt == "2")
            {
                var q2 = db.InsDebits.Where(x => x.OrgId == t.OrgId);
                if (!string.IsNullOrWhiteSpace(insName)) q2 = q2.Where(x => x.InsName != null && x.InsName.ToLower().Contains(insName!.Trim().ToLower()));
                var list = await q2.GroupBy(x => new { x.InsNo, x.InsName })
                    .Select(g => new { g.Key.InsNo, g.Key.InsName, Debit = g.Sum(x => x.DebitAmount), Paid = g.Sum(x => x.PaidAmount) })
                    .ToListAsync();
                rows.AddRange(list.Select(x => new { code = x.InsNo, itemName = x.InsName, debitType = dt,
                                                    debitAmount = x.Debit, paymentAmount = x.Paid, remain = x.Debit - x.Paid })
                                  .Where(r => !onlyDebt || r.remain > 0).Cast<object>());
            }
            else
            {
                var q3 = db.SupplierDebits.Where(x => x.OrgId == t.OrgId);
                // Entity MiniHTC chá»‰ cĂ³ SupplierCode (khĂ´ng lÆ°u tĂªn NCC) â‡’ lá»c theo MĂƒ; tĂªn do báº£ng NCC riĂªng giá»¯.
                if (!string.IsNullOrWhiteSpace(supplierName)) q3 = q3.Where(x => x.SupplierCode.ToLower().Contains(supplierName!.Trim().ToLower()));
                var list = await q3.GroupBy(x => new { x.SupplierCode })
                    .Select(g => new { g.Key.SupplierCode, Debit = g.Sum(x => x.DebitAmount), Paid = g.Sum(x => x.PaidAmount) })
                    .ToListAsync();
                rows.AddRange(list.Select(x => new { code = x.SupplierCode, itemName = (string?)null, debitType = dt,
                                                    debitAmount = x.Debit, paymentAmount = x.Paid, remain = x.Debit - x.Paid })
                                  .Where(r => !onlyDebt || r.remain > 0).Cast<object>());
            }

            return Results.Ok(new { debitType = dt, onlyDebt, count = rows.Count, rows,
                note = "DebitType dĂ¹ng chung báº£ng mĂ£ vá»›i PaymentType (TConst.SerDebitType: 1 KH Â· 2 BH Â· 3 NCC).",
                // ===== #559 =====
                dealerCodeFilterApplied = !string.IsNullOrWhiteSpace(dealerCode),
                plateNoFilterApplied = !string.IsNullOrWhiteSpace(plateNo) && dt == "1",
                plateNoResolvedVia = "CusDebit.RONo -> RepairOrder.LicensePlate",
                // #568 RUT LAI hai co sai cua #559 (xem chu thich dau endpoint).
                retracted_sourceFullJoinOnCusIdOnly = "SAI â€” nguon co BA nhanh theo strDebitType, moi nhanh noi dung khoa cua loai do",
                joinKeyPerDebitType = "1 -> d1.CusID = r1.CusID Â· 2 -> d1.InsNo = r1.InsNo Â· 3 -> d1.SupplierID = r1.SupplierID",
                commentedJoinLineIsOldCode = "--ON d1.CusID=r1.CusID and d1.InsNo=... la phuong an gop mot lan DA BI THAY, khong phai dieu kien bi bo quen",
                insuranceBranchMissingAndPrefix = "BuildClause(\"\", \"c.CusName\", ...) â€” tien to rong => sinh menh de KHONG co 'and' => LOI CU PHAP SQL khi loc ten khach o loai no bao hiem",
                buildClauseUppercasesValues = "strConditionList.Trim().ToUpper() â€” moi gia tri loc bi viet hoa",
                onlyDealerCodeGetsOperatorPrefix = true,
                stillOwed = "Bo loc nhom khach (sg.GroupName) â€” MiniHTC chua co bang nhom khach hang." });
        }).RequireAuthorization();
    }
}

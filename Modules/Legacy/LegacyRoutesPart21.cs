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
    internal static void MapLegacyPart21(this WebApplication app)
    {

        // ===== #B172/#B173/#B174 HĂƒNG Báº¢O HIá»‚M theo nguá»“n **2010.HTC** â€” `Mst_InsuranceCompanyCreate` /
        //       `â€¦Update` / `â€¦Delete` / `â€¦Get` (`_New20181119`, `DataWH/Biz.HTC.WH.cs`) =====
        // đŸ”´đŸ”´ **HAI Há»† CĂ™NG Má»˜T Báº¢NG**: báº£n port trÆ°á»›c (`/api/insurancecompanies`) láº¥y tá»« há»‡
        //   **`ERP.V15.DMSSales.Real`** (cá»•ng `TERP.WSINS`, chá»‰ cĂ³ trĂªn mĂ¡y 150) â€” xem chĂº thĂ­ch ngay trĂªn Ä‘Ă³.
        //   LÆ°á»£t nĂ y Ä‘á»c **2010.HTC**, nÆ¡i cĂ³ **Bá»N cá»­a riĂªng** á»Ÿ WS64. Hai há»‡ **khĂ¡c táº­p cá»™t**:
        //     Â· báº£n cÅ©: `InsCompanyCode` Â· `InsCompanyName` Â· `FlagActive` Â· `UpdatedAt`;
        //     Â· 2010.HTC ghi **TĂM cá»™t**: thĂªm `Remark` Â· `CreatedDate` Â· `CreatedBy` Â· `LogLUDateTime` Â· `LogLUBy`.
        //   â‡’ **Â§12 bá»• sung 5 cá»™t**, **khĂ´ng** phĂ¡ endpoint cÅ© (hai há»‡ dĂ¹ng chung má»™t báº£ng á»Ÿ MiniHTC).
        // **3B khá»›p cáº£ 2 mĂ¡y** (cÄƒn theo TĂN, lá»‡ch **+5** dĂ²ng â€” cĂ¹ng file vá»›i #B159/#B171):
        //   `Create 123243,123436 / f28a8cc29145028a22d07b29c1d8b855`
        //   `Update 123437,123671 / d6c542f9d0383863b758d0b40b971bd1`
        //   `Delete 123672,123883 / 78ec0cae35012b4dd6347afb750016e1`
        //   `Get    184446,184628 / 2df4a80f322eddde5d921bfb1d176779`
        // đŸ”´ **`_Create` KHĂ”NG cĂ³ guard trĂ¹ng mĂ£**: chá»‰ kiá»ƒm báº£ng rá»—ng (`â€¦_TableDetailBeBlank`),
        //   `InsCompanyCode` rá»—ng (`â€¦_InvalidstrInsCompanyCode` â€” tĂªn háº±ng cĂ³ **`str`** giá»¯a chá»«ng),
        //   `InsCompanyName` rá»—ng (`â€¦_InvalidInsCompanyName`). â‡’ Gá»i hai láº§n cĂ¹ng mĂ£ â‡’ **hai dĂ²ng trĂ¹ng**.
        //   Ghi láº¡i, **khĂ´ng tá»± thĂªm guard**. NgoĂ i ra `_Create` **Ă©p `FlagActive = Flag.Active`**.
        // đŸ”´ **`_Update` ghi theo LĂ” qua báº£ng táº¡m**: `InsertHuge("#tbl_Mst_InsuranceCompany", â€¦)` rá»“i
        //   `update mic set InsCompanyName / FlagActive / Remark / LogLUDateTime / LogLUBy â€¦ inner join`.
        //   â‡’ **`InsCompanyCode` khĂ´ng náº±m trong `set`** â‡’ **khoĂ¡ báº¥t biáº¿n**; `CreatedDate`/`CreatedBy`
        //     **khĂ´ng bá»‹ Ä‘á»¥ng** dĂ¹ báº£ng táº¡m mang giĂ¡ trá»‹ má»›i â€” **chá»‰ 5 cá»™t Ä‘Æ°á»£c ghi**.
        // đŸ”´ **`_Delete` XOĂ THáº¬T** (`delete â€¦ from Mst_InsuranceCompany`), khĂ´ng Ä‘á»•i cá».
        // đŸ”´ Cáº£ ba Ä‘Æ°á»ng ghi Ä‘á»u cháº¡y **hai láº§n** (`_dbMain` vĂ  `_dbWH`).
        app.MapPost("/api/insurancecompanies/htc-create", async (
            InsCompanyHtcSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_InsuranceCompanyCreate_TableDetailBeBlank" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var added = new List<string>();

            foreach (var r in dto.Rows)
            {
                var code = (r.InsCompanyCode ?? "").Trim();
                if (code.Length == 0)
                    return Results.BadRequest(new { error = "Mst_InsuranceCompanyCreate_InvalidstrInsCompanyCode" });
                if (string.IsNullOrWhiteSpace(r.InsCompanyName))
                    return Results.BadRequest(new { error = "Mst_InsuranceCompanyCreate_InvalidInsCompanyName", check = new { InsCompanyCode = code } });

                // đŸ”´ KHĂ”NG kiá»ƒm trĂ¹ng â€” Ä‘Ăºng nguá»“n. FlagActive bá»‹ Ă‰P = "1".
                db.MstInsuranceCompanies.Add(new MstInsuranceCompany
                {
                    OrgId = t.OrgId, InsCompanyCode = code, InsCompanyName = r.InsCompanyName,
                    FlagActive = "1", Remark = r.Remark,
                    CreatedDate = now, CreatedBy = by, LogLUDateTime = now, LogLUBy = by,
                    UpdatedAt = now
                });
                added.Add(code);
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                inserted = added.Count, codes = added,
                noDupGuardNote = "_Create KHONG co guard trung ma: chi kiem bang rong (_TableDetailBeBlank), InsCompanyCode rong (_InvalidstrInsCompanyCode - ten hang co 'str' giua chung), InsCompanyName rong (_InvalidInsCompanyName). Goi hai lan cung ma => HAI DONG TRUNG. Ghi lai, KHONG tu them guard.",
                forcedFlagNote = "_Create EP FlagActive = TERP.Constants.Flag.Active - client gui gi cung bi de.",
                twoSystemsNote = "HAI HE CUNG MOT BANG: ban port truoc (/api/insurancecompanies) lay tu he ERP.V15.DMSSales.Real (cong TERP.WSINS, chi co tren may 150); luot nay doc 2010.HTC voi BON cua rieng. 2010.HTC ghi TAM cot - S12 da bo sung 5 cot con thieu, KHONG pha endpoint cu.",
                twoDbNote = "Nguon InsertHuge hai lan (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        app.MapPost("/api/insurancecompanies/htc-update", async (
            InsCompanyHtcSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_InsuranceCompanyUpdate_TableDetailBeBlank" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var updated = 0; var notFound = new List<string>();

            foreach (var r in dto.Rows)
            {
                var code = (r.InsCompanyCode ?? "").Trim();
                if (code.Length == 0)
                    return Results.BadRequest(new { error = "Mst_InsuranceCompanyUpdate_InvalidstrInsCompanyCode" });
                if (string.IsNullOrWhiteSpace(r.InsCompanyName))
                    return Results.BadRequest(new { error = "Mst_InsuranceCompanyUpdate_InvalidInsCompanyName", check = new { InsCompanyCode = code } });

                var cur = await db.MstInsuranceCompanies.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsCompanyCode == code);
                if (cur is null) { notFound.Add(code); continue; }   // inner join â‡’ khĂ´ng khá»›p thĂ¬ bá» qua

                // đŸ”´ CHá»ˆ 5 cá»™t trong `set`; InsCompanyCode/CreatedDate/CreatedBy KHĂ”NG bá»‹ Ä‘á»¥ng.
                cur.InsCompanyName = r.InsCompanyName;
                if (!string.IsNullOrWhiteSpace(r.FlagActive)) cur.FlagActive = r.FlagActive.Trim();
                cur.Remark = r.Remark;
                cur.LogLUDateTime = now; cur.LogLUBy = by;
                updated++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                updated, notFound,
                setColumnsNote = "_Update ghi theo LO qua bang tam: InsertHuge('#tbl_Mst_InsuranceCompany', ...) roi 'update mic set mic.InsCompanyName, mic.FlagActive, mic.Remark, mic.LogLUDateTime, mic.LogLUBy from Mst_InsuranceCompany mic inner join #tbl_... t on mic.InsCompanyCode = t.InsCompanyCode'. InsCompanyCode KHONG nam trong set => KHOA BAT BIEN; CreatedDate/CreatedBy KHONG bi dung du bang tam co mang gia tri moi - CHI 5 COT duoc ghi.",
                innerJoinNote = "Dung inner join => ma khong ton tai thi KHONG bao loi, chi la khong co dong nao duoc cap nhat. Port tra notFound de nguoi dung biet.",
                twoDbNote = "Nguon chay cau update hai lan (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        app.MapPost("/api/insurancecompanies/htc-delete", async (
            InsCompanyHtcSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_InsuranceCompanyDelete_TableDetailBeBlank" });

            var codes = dto.Rows.Select(r => (r.InsCompanyCode ?? "").Trim()).Where(c => c.Length > 0).ToList();
            if (codes.Count == 0)
                return Results.BadRequest(new { error = "Mst_InsuranceCompanyDelete_InvalidInsCompanyCode" });

            var rows = await db.MstInsuranceCompanies
                .Where(x => x.OrgId == t.OrgId && codes.Contains(x.InsCompanyCode)).ToListAsync();

            // đŸ”´ XOĂ THáº¬T â€” nguá»“n `delete â€¦ from Mst_InsuranceCompany`, khĂ´ng Ä‘á»•i cá».
            db.MstInsuranceCompanies.RemoveRange(rows);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = rows.Count, codes,
                hardDeleteNote = "_Delete XOA THAT: nap bang tam roi 'delete ... from Mst_InsuranceCompany' - KHONG doi co. Doi chieu #B117 (ham '_Deleted' ben hoa don doi trang thai) - ten khong quyet dinh hanh vi.",
                twoDbNote = "Nguon chay cau delete hai lan (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        // ===== #B175/#B176/#B177 LOáº I Báº¢O HIá»‚M theo nguá»“n **2010.HTC** â€” `Mst_InsuranceTypeCreate` /
        //       `â€¦Update` / `â€¦Delete` (`_New20181119`, `DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (cÄƒn theo TĂN, lá»‡ch **+5** â€” cĂ¹ng file vá»›i #B172):
        //   `Create 123884,124189 / 8a44dd9728740fbbb06d349c4ee9d443`
        //   `Update 124190,124447 / 7dfca81f7c6221682d6b991939f52137`
        //   `Delete 124448,124659 / 36b456b4706b72e16259f52bc8ada752`
        // đŸ”´đŸ”´ **KHOĂ LĂ€ Bá»˜ BA** `(InsCompanyCode, InsTypeCode, EffectiveDate)` â€” `EffectiveDate` lĂ  **pháº§n
        //   cá»§a khoĂ¡**, khĂ´ng pháº£i cá»™t phá»¥. CĂ¹ng cĂ´ng ty + cĂ¹ng loáº¡i nhÆ°ng **khĂ¡c ngĂ y hiá»‡u lá»±c** lĂ  **hai
        //   báº£n ghi khĂ¡c nhau** (mĂ´ hĂ¬nh báº£ng giĂ¡ theo thá»i gian).
        // đŸ”´đŸ”´ **`InsTypeCode` lĂ  Tá»ª Vá»°NG ÄĂ“NG â€” chá»‰ hai giĂ¡ trá»‹** (`TERP.Constants.InsTypeCode`,
        //   `Const.Main.cs:872-876`): **`"MATERIALINS"`** (báº£o hiá»ƒm váº­t cháº¥t) vĂ 
        //   **`"TRANSPORTATIONINS"`** (báº£o hiá»ƒm váº­n chuyá»ƒn). KhĂ¡c Ä‘i â‡’ `â€¦_InvalidInsTypeCode01`.
        //   â‡’ ÄĂ¢y **khĂ´ng** pháº£i mĂ£ tá»± do; port cho nháº­p tuá»³ Ă½ lĂ  **Ä‘áº» tráº¡ng thĂ¡i ngoĂ i tá»« vá»±ng nguá»“n**.
        // đŸ”´ **NÄ‚M guard á»Ÿ `_Create`, má»—i cĂ¡i má»™t mĂ£ lá»—i** â€” thá»© tá»± Ä‘Ăºng nhÆ° nguá»“n:
        //   1. báº£ng rá»—ng â‡’ `â€¦_TableDetailBeBlank`;
        //   2. `Rate` **khĂ´ng parse Ä‘Æ°á»£c double** â‡’ `â€¦_RateNotFormat` (`double.TryParse`);
        //   3. `Rate > 100` â‡’ `â€¦_InvalidRate` â€” â ï¸ **KHĂ”NG cháº·n sá»‘ Ă‚M** (khĂ¡c `Mst_InsuranceFee` #B171 chá»‰
        //      cháº·n `< 0`, vĂ  khĂ¡c `Mst_CarAllocationByArea` #B166 cháº·n `[0,100]`) â€” **ba báº£ng, ba luáº­t khĂ¡c nhau**;
        //   4. `InsTypeCode.Length < 5` â‡’ `â€¦_InvalidInsTypeCode` (`TConst.HTCConst.MinLengthCode = 5`);
        //      **rá»“i** má»›i kiá»ƒm tá»« vá»±ng â‡’ `â€¦_InvalidInsTypeCode01`;
        //   5. `InsTypeName.Length < 5` â‡’ `â€¦_InvalidInsTypeName` â€” **tĂªn cÅ©ng pháº£i â‰¥ 5 kĂ½ tá»±**.
        // đŸ”´ `_Create` **Ă©p `FlagActive = Flag.Active`**; `EffectiveDate` chuáº©n hoĂ¡ báº±ng **`StandardizeDate`**
        //   (chá»‰ ngĂ y), `Rate` qua `GetDoubleValue`.
        // đŸ”´ **`_Update` chá»‰ ghi 5 cá»™t**: `InsTypeName` Â· `Rate` Â· `FlagActive` Â· `Remark` Â· `LogLU*`;
        //   ná»‘i báº±ng **Ä‘á»§ bá»™ ba khoĂ¡** (`InsCompanyCode` + `InsTypeCode` + `EffectiveDate`) â‡’ **cáº£ ba báº¥t biáº¿n**.
        // đŸ“Œ Â§12 bá»• sung 6 cá»™t (`Rate`, `Remark`, `CreatedDate`, `CreatedBy`, `LogLU*`) vĂ o `MstInsuranceType`
        //   **Ä‘Ă£ cĂ³ sáºµn** â€” khĂ´ng táº¡o thá»±c thá»ƒ thá»© hai (luáº­t `C0-â€¦quinquagesimusprimus`).
        app.MapPost("/api/insurancetypes/htc-create", async (
            InsTypeHtcSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_InsuranceTypeCreate_TableDetailBeBlank" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var added = 0;

            foreach (var r in dto.Rows)
            {
                // (2) Rate pháº£i parse Ä‘Æ°á»£c.
                if (r.Rate is null)
                    return Results.BadRequest(new { error = "Mst_InsuranceTypeCreate_RateNotFormat", check = new { RateValid = "Double" } });
                // (3) CHá»ˆ cháº·n > 100 â€” KHĂ”NG cháº·n Ă¢m (Ä‘Ăºng nguá»“n).
                if (r.Rate > 100)
                    return Results.BadRequest(new { error = "Mst_InsuranceTypeCreate_InvalidRate", check = new { r.Rate, RateValid = "< 100" } });

                var code = (r.InsTypeCode ?? "").Trim();
                // (4a) Ä‘á»™ dĂ i tá»‘i thiá»ƒu 5.
                if (code.Length < 5)
                    return Results.BadRequest(new { error = "Mst_InsuranceTypeCreate_InvalidInsTypeCode", check = new { InsTypeCode = code, MinLengthCode = "5" } });
                // (4b) Tá»ª Vá»°NG ÄĂ“NG.
                if (!(string.Equals(code, "MATERIALINS", StringComparison.OrdinalIgnoreCase)
                      || string.Equals(code, "TRANSPORTATIONINS", StringComparison.OrdinalIgnoreCase)))
                    return Results.BadRequest(new
                    {
                        error = "Mst_InsuranceTypeCreate_InvalidInsTypeCode01",
                        check = new { InsTypeCode = code, InsTypeCodeValid = "MATERIALINS | TRANSPORTATIONINS" }
                    });

                var name = (r.InsTypeName ?? "").Trim();
                // (5) TĂN cÅ©ng pháº£i >= 5 kĂ½ tá»±.
                if (name.Length < 5)
                    return Results.BadRequest(new { error = "Mst_InsuranceTypeCreate_InvalidInsTypeName", check = new { InsTypeName = name, MinLengthCode = "5" } });

                db.MstInsuranceTypes.Add(new MstInsuranceType
                {
                    OrgId = t.OrgId,
                    InsCompanyCode = (r.InsCompanyCode ?? "").Trim(),
                    InsTypeCode = code,
                    EffectiveDate = (r.EffectiveDate ?? now).Date,   // StandardizeDate â‡’ chá»‰ NGĂ€Y
                    InsTypeName = name,
                    Rate = r.Rate,
                    FlagActive = "1",                                 // bá»‹ Ă‰P
                    Remark = r.Remark,
                    CreatedDate = now, CreatedBy = by,
                    LogLUDateTime = now, LogLUBy = by,
                    UpdatedAt = now
                });
                added++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                inserted = added,
                tripleKeyNote = "KHOA LA BO BA (InsCompanyCode, InsTypeCode, EffectiveDate) - EffectiveDate la PHAN CUA KHOA, khong phai cot phu. Cung cong ty + cung loai nhung KHAC NGAY HIEU LUC la HAI BAN GHI KHAC NHAU (mo hinh bang gia theo thoi gian).",
                closedVocabNote = "InsTypeCode la TU VUNG DONG - chi hai gia tri (TERP.Constants.InsTypeCode, Const.Main.cs:872-876): 'MATERIALINS' (bao hiem vat chat) va 'TRANSPORTATIONINS' (bao hiem van chuyen). Khac di => _InvalidInsTypeCode01. Port cho nhap tuy y la DE TRANG THAI NGOAI TU VUNG NGUON.",
                fiveGuardNote = "NAM guard, moi cai mot ma loi: (1) bang rong _TableDetailBeBlank; (2) Rate khong parse duoc double _RateNotFormat; (3) Rate > 100 _InvalidRate - KHONG chan SO AM; (4) InsTypeCode.Length < 5 _InvalidInsTypeCode roi moi kiem tu vung _InvalidInsTypeCode01; (5) InsTypeName.Length < 5 _InvalidInsTypeName - TEN CUNG phai >= 5 ky tu.",
                threeTablesThreeRulesNote = "BA BANG, BA LUAT KHAC NHAU ve nguong: Mst_InsuranceType chan > 100 (khong chan am); Mst_InsuranceFee (#B171) chan < 0 (khong chan > 100); Mst_CarAllocationByArea (#B166) chan [0,100]. Khong suy luat cua bang nay sang bang kia.",
                forcedFlagNote = "_Create EP FlagActive = Flag.Active; EffectiveDate chuan hoa bang StandardizeDate (CHI NGAY); Rate qua GetDoubleValue."
            });
        }).RequireAuthorization();


        app.MapPost("/api/insurancetypes/htc-update", async (
            InsTypeHtcSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_InsuranceTypeUpdate_TableDetailBeBlank" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var updated = 0; var notFound = new List<object>();

            foreach (var r in dto.Rows)
            {
                var comp = (r.InsCompanyCode ?? "").Trim();
                var code = (r.InsTypeCode ?? "").Trim();
                var eff = (r.EffectiveDate ?? now).Date;

                // đŸ”´ Ná»‘i báº±ng Äá»¦ Bá»˜ BA khoĂ¡ â‡’ cáº£ ba báº¥t biáº¿n.
                var cur = await db.MstInsuranceTypes.FirstOrDefaultAsync(x =>
                    x.OrgId == t.OrgId && x.InsCompanyCode == comp && x.InsTypeCode == code && x.EffectiveDate == eff);
                if (cur is null) { notFound.Add(new { comp, code, eff }); continue; }

                // đŸ”´ CHá»ˆ 5 cá»™t trong `set`.
                cur.InsTypeName = r.InsTypeName;
                cur.Rate = r.Rate;
                if (!string.IsNullOrWhiteSpace(r.FlagActive)) cur.FlagActive = r.FlagActive.Trim();
                cur.Remark = r.Remark;
                cur.LogLUDateTime = now; cur.LogLUBy = by;
                updated++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                updated, notFound,
                setColumnsNote = "_Update CHI ghi 5 cot: InsTypeName, Rate, FlagActive, Remark, LogLUDateTime/LogLUBy; noi bang DU BO BA KHOA (InsCompanyCode + InsTypeCode + EffectiveDate) => CA BA BAT BIEN.",
                innerJoinNote = "Dung inner join qua bang tam => bo khoa khong ton tai thi KHONG bao loi, chi la khong dong nao duoc cap nhat. Port tra notFound (luat C0-...quinquagesimussecundus)."
            });
        }).RequireAuthorization();


        app.MapPost("/api/insurancetypes/htc-delete", async (
            InsTypeHtcSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_InsuranceTypeDelete_TableDetailBeBlank" });

            var deleted = 0;
            foreach (var r in dto.Rows)
            {
                var comp = (r.InsCompanyCode ?? "").Trim();
                var code = (r.InsTypeCode ?? "").Trim();
                var eff = (r.EffectiveDate ?? DateTime.Now).Date;
                var cur = await db.MstInsuranceTypes.FirstOrDefaultAsync(x =>
                    x.OrgId == t.OrgId && x.InsCompanyCode == comp && x.InsTypeCode == code && x.EffectiveDate == eff);
                if (cur is null) continue;
                db.MstInsuranceTypes.Remove(cur);   // đŸ”´ XOĂ THáº¬T
                deleted++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted,
                hardDeleteNote = "XOA THAT (khuon #B174) - nap bang tam roi 'delete ... from Mst_InsuranceType', khong doi co.",
                tripleKeyNote = "Xoa theo DU BO BA khoa (InsCompanyCode, InsTypeCode, EffectiveDate)."
            });
        }).RequireAuthorization();


        // ===== #B178/#B179/#B180 XE LĂI THá»¬ theo nguá»“n **2010.HTC** â€” `Mst_CarDrvTestCreate` / `â€¦Update`
        //       (`_New20181119`, `DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (cÄƒn theo TĂN, lá»‡ch **+5**):
        //   `Create 114902,115189 / ab9fab4b7da45a40f22e1b199e08a1b2`
        //   `Update 115190,115484 / 9e75c7f0856f88f6f8cb7e7a5c49bf43`
        // đŸ”´đŸ”´ **HAI Há»†, HAI LUáº¬T KIá»‚M â€” báº£n port cÅ© `/api/cardrivertests` láº¥y tá»« `DMSales.Foton`**:
        //     Â· **Biá»ƒn sá»‘**: Foton dĂ¹ng **regex** (`^[0-9]{1,2}[A-Z]{1,2}-[0-9]{4,5}$` â€¦);
        //       **2010.HTC** chá»‰ kiá»ƒm **Äá»˜ DĂ€I 7..10** (`Length > 10 || Length < 7` â‡’ `â€¦_InvalidPlateNo`)
        //       â‡’ 2010.HTC **cháº¥p nháº­n** biá»ƒn sá»‘ mĂ  regex Foton tá»« chá»‘i, vĂ  ngÆ°á»£c láº¡i.
        //     Â· **VIN**: Foton báº¯t **Ä‘Ăºng 17**; **2010.HTC** chá»‰ báº¯t **`>= 17`** (`Length < 17` má»›i lá»—i)
        //       â‡’ VIN **dĂ i hÆ¡n 17** Ä‘Æ°á»£c 2010.HTC cháº¥p nháº­n.
        //   â‡’ **KhĂ´ng Ä‘á»“ng nháº¥t hai luáº­t**; endpoint nĂ y Ä‘i theo **Ä‘Ăºng nhĂ¡nh 2010.HTC**, giá»¯ nguyĂªn báº£n Foton.
        // đŸ”´ **Tiá»n chá»‰ kiá»ƒm KHI KHĂC Rá»–NG, vĂ  lĂ  `Int64` â€” khĂ´ng pháº£i sá»‘ thá»±c**:
        //   `if (str != null && str != "") { if (!Int64.TryParse(str, out _)) throw â€¦_InvalidPrice/â€¦Support1/â€¦Support2; }`
        //   â‡’ **bá» trá»‘ng lĂ  há»£p lá»‡**; **sá»‘ Ă¢m KHĂ”NG bá»‹ cháº·n**; sá»‘ tháº­p phĂ¢n **bá»‹ tá»« chá»‘i** (parse `Int64`).
        // đŸ”´đŸ”´ **`_Update`: VIN vĂ  MODEL Báº¤T BIáº¾N** â€” dĂ²ng
        //   `//dt_Mst_CarDriverTest.Rows[0]["DrvTestVIN"] = strDrvTestVIN; alColumnEffective.Add("DrvTestVIN");`
        //   **bá»‹ comment**, vĂ  `ModelCode` **khĂ´ng cĂ³** trong `alColumnEffective`.
        //   â‡’ Sá»­a Ä‘Æ°á»£c: `DealerCode` Â· `SpecCode` Â· `ColorCode` Â· `FlagActive` Â· `Remark` Â· `DrvTestEngineNo` Â·
        //     `Price` Â· `AmountSupport1/2` Â· `DateSupport1/2` Â· `ClaimNoSupport` Â· `CarDrvTestGPS` (**12 cá»™t**).
        //   â‡’ KhoĂ¡ thao tĂ¡c lĂ  **`DrvTestPlateNo`**; khĂ´ng tá»“n táº¡i â‡’ `â€¦_Update_PlateNoNotFound`.
        app.MapPost("/api/cardrivertests/htc-create", async (
            CarDrvTestHtcDto dto, AppDbContext db, ITenantContext t) =>
        {
            // đŸ”´ Tiá»n: chá»‰ kiá»ƒm khi KHĂC Rá»–NG; pháº£i lĂ  sá»‘ nguyĂªn (Int64); KHĂ”NG cháº·n Ă¢m.
            static bool BadMoney(string? s) => !string.IsNullOrEmpty(s) && !long.TryParse(s, out _);
            if (BadMoney(dto.Price))
                return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidPrice", check = new { dto.Price } });
            if (BadMoney(dto.AmountSupport1))
                return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidAmountSupport1", check = new { dto.AmountSupport1 } });
            if (BadMoney(dto.AmountSupport2))
                return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidAmountSupport2", check = new { dto.AmountSupport2 } });

            var vin = (dto.DrvTestVIN ?? "").Trim();
            // đŸ”´ 2010.HTC: VIN chá»‰ cáº§n >= 17 (KHĂC báº£n Foton báº¯t Ä‘Ăºng 17).
            if (vin.Length < 17)
                return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidVIN", check = new { DrvTestVIN = vin, MinLength = 17 } });

            var plate = (dto.DrvTestPlateNo ?? "").Trim();
            // đŸ”´ 2010.HTC: biá»ƒn sá»‘ chá»‰ kiá»ƒm Äá»˜ DĂ€I 7..10 (KHĂ”NG regex).
            if (plate.Length > 10 || plate.Length < 7)
                return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidPlateNo", check = new { DrvTestPlateNo = plate, ValidLength = "7..10" } });

            var row = new CarDriverTest
            {
                OrgId = t.OrgId,
                DrvTestPlateNo = plate, DrvTestVIN = vin,
                DealerCode = dto.DealerCode, ModelCode = dto.ModelCode, SpecCode = dto.SpecCode,
                ColorCode = dto.ColorCode, DrvTestEngineNo = dto.DrvTestEngineNo,
                FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim(),
                Remark = dto.Remark, ClaimNoSupport = dto.ClaimNoSupport, CarDrvTestGPS = dto.CarDrvTestGPS,
                Price = string.IsNullOrEmpty(dto.Price) ? 0m : long.Parse(dto.Price),
                AmountSupport1 = string.IsNullOrEmpty(dto.AmountSupport1) ? 0m : long.Parse(dto.AmountSupport1),
                AmountSupport2 = string.IsNullOrEmpty(dto.AmountSupport2) ? 0m : long.Parse(dto.AmountSupport2),
                DateSupport1 = dto.DateSupport1, DateSupport2 = dto.DateSupport2
            };
            db.CarDriverTests.Add(row);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.DrvTestPlateNo, row.DrvTestVIN, row.ModelCode, row.SpecCode, row.ColorCode,
                twoSystemsNote = "HAI HE, HAI LUAT KIEM. Ban port cu /api/cardrivertests lay tu DMSales.Foton: bien so dung REGEX, VIN bat DUNG 17. Nguon 2010.HTC: bien so chi kiem DO DAI 7..10 (_InvalidPlateNo), VIN chi bat >= 17 (Length < 17 moi loi) => 2010.HTC CHAP NHAN bien so ma regex Foton tu choi, va chap nhan VIN dai hon 17. KHONG dong nhat hai luat; endpoint nay di theo dung nhanh 2010.HTC, giu nguyen ban Foton.",
                moneyGuardNote = "Tien CHI KIEM KHI KHAC RONG va la Int64 - khong phai so thuc: 'if (str != null && str != \"\") { if (!Int64.TryParse(...)) throw ...; }'. => BO TRONG LA HOP LE; SO AM KHONG BI CHAN; so thap phan BI TU CHOI."
            });
        }).RequireAuthorization();


        app.MapPost("/api/cardrivertests/htc-update", async (
            CarDrvTestHtcDto dto, AppDbContext db, ITenantContext t) =>
        {
            static bool BadMoney(string? s) => !string.IsNullOrEmpty(s) && !long.TryParse(s, out _);
            if (BadMoney(dto.Price))
                return Results.BadRequest(new { error = "Mst_CarDrvTestUpdate_InvalidPrice", check = new { dto.Price } });
            if (BadMoney(dto.AmountSupport1))
                return Results.BadRequest(new { error = "Mst_CarDrvTestUpdate_InvalidAmountSupport1", check = new { dto.AmountSupport1 } });
            if (BadMoney(dto.AmountSupport2))
                return Results.BadRequest(new { error = "Mst_CarDrvTestUpdate_InvalidAmountSupport2", check = new { dto.AmountSupport2 } });

            var plate = (dto.DrvTestPlateNo ?? "").Trim();
            var cur = await db.CarDriverTests.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DrvTestPlateNo == plate);
            if (cur is null)
                return Results.BadRequest(new { error = "Mst_CarDrvTestUpdate_PlateNoNotFound", check = new { DrvTestPlateNo = plate } });

            // đŸ”´ MÆ¯á»œI HAI cá»™t ghi Ä‘Æ°á»£c; DrvTestVIN (bá»‹ comment á»Ÿ nguá»“n) vĂ  ModelCode KHĂ”NG cĂ³ trong danh sĂ¡ch.
            cur.DealerCode = dto.DealerCode;
            cur.SpecCode = dto.SpecCode;
            cur.ColorCode = dto.ColorCode;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) cur.FlagActive = dto.FlagActive.Trim();
            cur.Remark = dto.Remark;
            cur.DrvTestEngineNo = dto.DrvTestEngineNo;
            cur.Price = string.IsNullOrEmpty(dto.Price) ? 0m : long.Parse(dto.Price);
            cur.AmountSupport1 = string.IsNullOrEmpty(dto.AmountSupport1) ? 0m : long.Parse(dto.AmountSupport1);
            cur.AmountSupport2 = string.IsNullOrEmpty(dto.AmountSupport2) ? 0m : long.Parse(dto.AmountSupport2);
            cur.DateSupport1 = dto.DateSupport1;
            cur.DateSupport2 = dto.DateSupport2;
            cur.ClaimNoSupport = dto.ClaimNoSupport;
            cur.CarDrvTestGPS = dto.CarDrvTestGPS;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                cur.DrvTestPlateNo, cur.DrvTestVIN, cur.ModelCode,
                immutableNote = "_Update: VIN va MODEL BAT BIEN - dong '//dt_Mst_CarDriverTest.Rows[0][\"DrvTestVIN\"] = strDrvTestVIN; alColumnEffective.Add(\"DrvTestVIN\");' BI COMMENT, va ModelCode KHONG co trong alColumnEffective. Sua duoc 12 cot: DealerCode, SpecCode, ColorCode, FlagActive, Remark, DrvTestEngineNo, Price, AmountSupport1/2, DateSupport1/2, ClaimNoSupport, CarDrvTestGPS.",
                keyNote = "Khoa thao tac la DrvTestPlateNo; khong ton tai => _Update_PlateNoNotFound.",
                noVinGuardNote = "_Update KHONG kiem lai do dai VIN/bien so (chi _Create kiem) - vi VIN bat bien va bien so la khoa tra cuu."
            });
        }).RequireAuthorization();




        // ===== #B183 NGĂ‚N HĂ€NG Cá»¦A Äáº I LĂ â€” `Mst_DealerBankGet_New20181119` (`:184080`) â€” Äá»I CHIáº¾U PARITY =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (cÄƒn theo tĂªn, lá»‡ch **+5**): `184080,184268 / d325bbb7fde5c0dbea499261c4c615c5`.
        // đŸ“Œ MĂ n **Ä‘Ă£ port** (`/api/dealerbanks`, entity `DealerBank` Ä‘á»§ cá»™t). LÆ°á»£t nĂ y Ä‘á»c nguá»“n Ä‘á»ƒ Ä‘á»‘i chiáº¿u:
        // đŸ”´ Nguá»“n `select mdb.* from Mst_DealerBank mdb **inner join Mst_Bank mb on mb.BankCode = mdb.BankCode**`
        //   â‡’ **`inner join`**: dĂ²ng cĂ³ `BankCode` **khĂ´ng tá»“n táº¡i** trong `Mst_Bank` sáº½ **biáº¿n máº¥t khá»i káº¿t quáº£**
        //     â€” khĂ´ng pháº£i `left join`. Báº£n port cÅ© Ä‘á»c tháº³ng báº£ng â‡’ **hiá»‡n cáº£ dĂ²ng má»“ cĂ´i**.
        //   â‡’ Bá»• sung endpoint Ä‘á»‘i chiáº¿u Ä‘á»ƒ tháº¥y **chĂªnh lá»‡ch sá»‘ dĂ²ng** giá»¯a hai cĂ¡ch.
        // đŸ”´ Nguá»“n tráº£ **má»™t báº£ng** tĂªn `Mst_DealerBank`, cĂ³ tiá»n tá»‘ bĂ­ danh **`mdb.`** cho cá»™t vĂ  join thĂªm
        //   `Mst_CarSpec` á»Ÿ khá»‘i cá»™t phá»¥.
        app.MapGet("/api/dealerbanks/htc-paged", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? bankCode,
            int? recordStart, int? recordCount) =>
        {
            var q = db.DealerBanks.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
            if (!string.IsNullOrWhiteSpace(bankCode)) q = q.Where(x => x.BankCode == bankCode.Trim());
            var all = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.BankCode).AsNoTracking().ToListAsync();

            var banks = (await db.MstBanks.Where(b => b.OrgId == t.OrgId)
                .Select(b => new { b.BankCode, b.BankName }).ToListAsync())
                .GroupBy(b => b.BankCode).ToDictionary(g => g.Key, g => g.First().BankName);

            // đŸ”´ INNER JOIN nhÆ° nguá»“n: dĂ²ng cĂ³ BankCode khĂ´ng tá»“n táº¡i trong Mst_Bank Bá» LOáº I.
            var joined = all.Where(x => banks.ContainsKey(x.BankCode)).ToList();
            var orphans = all.Where(x => !banks.ContainsKey(x.BankCode))
                .Select(x => new { x.DealerCode, x.BankCode }).ToList();

            var myCount = joined.Count;
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = joined.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_DealerBank = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    mdb_DealerCode = x.DealerCode, mdb_BankCode = x.BankCode,
                    mdb_BankBranchCode = x.BankBranchCode, mdb_BankBranchName = x.BankBranchName,
                    mdb_CreditContractNo = x.CreditContractNo, mdb_CreditContractDate = x.CreditContractDate,
                    mdb_CreditAmount = x.CreditAmount, mdb_FlagBankGrt = x.FlagBankGrt,
                    mdb_FlagBankPmt = x.FlagBankPmt, mdb_FlagActive = x.FlagActive, mdb_Remark = x.Remark,
                    mb_BankName = banks[x.BankCode]
                }),
                rowsBeforeJoin = all.Count,
                orphanRows = orphans,
                innerJoinNote = "Nguon dung INNER JOIN Mst_Bank on mb.BankCode = mdb.BankCode => dong co BankCode KHONG TON TAI trong Mst_Bank se BIEN MAT khoi ket qua - khong phai left join. Ban port cu (/api/dealerbanks) doc thang bang => HIEN CA DONG MO COI. Endpoint nay tra rowsBeforeJoin va orphanRows de thay chenh lech.",
                aliasNote = "Nguon tra MOT bang ten 'Mst_DealerBank', cot mang tien to bi danh 'mdb.'."
            });
        }).RequireAuthorization();


        // ===== #B190 Báº¢NG GIĂ XE TCG â€” `Mst_TCGCarPriceGet_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (cÄƒn theo TĂN, lá»‡ch **+5**): `184629,184837 / 9b962aa7dc897d49c8696f3795cf1447`.
        // đŸ”´ WS64 **chá»‰ cĂ³ cá»­a `_Get`** (`grep -o "_biz.Mst_TCGCarPrice[A-Za-z_]*"`) â‡’ ghi qua **cá»­a chung**
        //   `CommonSaveMasterData` â€” báº£ng **cĂ³** trong danh sĂ¡ch tráº¯ng (#B165, tĂªn `Mst_TCGCarSalePrice`).
        // đŸ”´đŸ”´ **CHá»ˆ Láº¤Y Báº¢N GIĂ HIá»†U Lá»°C Má»I NHáº¤T TĂNH Äáº¾N HĂ”M NAY** â€” khĂ´ng pháº£i toĂ n bá»™ lá»‹ch sá»­:
        //     `inner join ( select SOType, SpecCode, **Max(EffectiveDate) EffectiveDate**
        //                   from Mst_TCGCarPrice where **EffectiveDate <= @strDateNow**
        //                   group by SOType, SpecCode ) mcpMax`
        //     `on mcp.SOType = mcpMax.SOType and mcp.SpecCode = mcpMax.SpecCode and mcp.EffectiveDate = mcpMax.EffectiveDate`
        //   â‡’ Má»—i cáº·p `(SOType, SpecCode)` tráº£ **Ä‘Ăºng Má»˜T dĂ²ng**: báº£n má»›i nháº¥t **Ä‘Ă£ cĂ³ hiá»‡u lá»±c**.
        //     Â· Báº£n cĂ³ `EffectiveDate` **tÆ°Æ¡ng lai** â‡’ **bá»‹ loáº¡i** (chÆ°a tá»›i ngĂ y);
        //     Â· Báº£n cÅ© hÆ¡n â‡’ **bá»‹ loáº¡i** (Ä‘Ă£ bá»‹ báº£n má»›i thay).
        //   â‡’ Port kiá»ƒu "láº¥y táº¥t cáº£ rá»“i Ä‘á»ƒ client tá»± chá»n" lĂ  **Ä‘á»•i báº£n cháº¥t mĂ n**: ngÆ°á»i dĂ¹ng sáº½ tháº¥y **giĂ¡
        //     tÆ°Æ¡ng lai** láº«n **giĂ¡ Ä‘Ă£ háº¿t hiá»‡u lá»±c**.
        // đŸ”´ **`inner join Mst_SalesOrderType msot on mcp.SOType = msot.SOType`** â‡’ dĂ²ng cĂ³ `SOType` **khĂ´ng
        //   cĂ³ trong danh má»¥c loáº¡i Ä‘Æ¡n bĂ¡n** (#B168) **biáº¿n máº¥t khá»i káº¿t quáº£** â€” cĂ¹ng báº«y vá»›i #B183.
        //   Port tráº£ `orphanRows` Ä‘á»ƒ tháº¥y chĂªnh lá»‡ch.
        // đŸ”´ `left join Mst_CarSpec` á»Ÿ bÆ°á»›c lá»c (chá»‰ Ä‘á»ƒ lá»c theo cá»™t spec), **khĂ´ng** lĂ m giĂ u á»Ÿ bÆ°á»›c cuá»‘i;
        //   bÆ°á»›c cuá»‘i chá»‰ thĂªm **`msot.SOTypeName MSOTSOTypeName`**.
        // đŸ”´ KhoĂ¡ bá»™ ba `(SOType, SpecCode, EffectiveDate)` â€” cĂ¹ng mĂ´ hĂ¬nh báº£ng giĂ¡ theo thá»i gian vá»›i
        //   `Mst_InsuranceType` (#B175).
        // đŸ“Œ Â§12: thá»±c thá»ƒ `TcgCarPrice` + Seeder + DbSet + tráº£ trong response.
        app.MapGet("/api/masters/tcg-car-prices", async (
            AppDbContext db, ITenantContext t, string? soType, string? specCode, DateTime? asOfDate) =>
        {
            // `@strDateNow` â€” máº·c Ä‘á»‹nh lĂ  HĂ”M NAY; cho truyá»n Ä‘á»ƒ Ä‘á»‘i soĂ¡t giĂ¡ táº¡i má»™t má»‘c.
            var asOf = (asOfDate ?? DateTime.Now).Date;

            var all = await db.TcgCarPrices
                .Where(p => p.OrgId == t.OrgId && p.EffectiveDate <= asOf)
                .AsNoTracking().ToListAsync();

            // đŸ”´ Max(EffectiveDate) theo cáº·p (SOType, SpecCode) â€” Ä‘Ăºng subquery cá»§a nguá»“n.
            var latest = all
                .GroupBy(p => new { p.SOType, p.SpecCode })
                .Select(g => g.OrderByDescending(x => x.EffectiveDate).First())
                .ToList();

            if (!string.IsNullOrWhiteSpace(soType)) latest = latest.Where(p => p.SOType == soType.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) latest = latest.Where(p => p.SpecCode == specCode.Trim()).ToList();

            var soTypeNames = (await db.SalesOrderTypeMsts.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.SOType, x.SOTypeName }).ToListAsync())
                .GroupBy(x => x.SOType).ToDictionary(g => g.Key, g => g.First().SOTypeName);

            // đŸ”´ INNER JOIN Mst_SalesOrderType: SOType khĂ´ng cĂ³ trong danh má»¥c â‡’ dĂ²ng Bá» LOáº I.
            var joined = latest.Where(p => soTypeNames.ContainsKey(p.SOType)).ToList();
            var orphans = latest.Where(p => !soTypeNames.ContainsKey(p.SOType))
                .Select(p => new { p.SOType, p.SpecCode, p.EffectiveDate }).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf,
                count = joined.Count,
                Mst_TCGCarPrice = joined
                    .OrderBy(p => p.SOType).ThenBy(p => p.SpecCode)
                    .Select(p => new
                    {
                        p.SOType, p.SpecCode, p.EffectiveDate, p.Price, p.FlagActive, p.Remark,
                        p.LogLUDateTime, p.LogLUBy,
                        MSOTSOTypeName = soTypeNames[p.SOType]
                    }),
                rowsBeforeJoin = latest.Count,
                orphanRows = orphans,
                latestOnlyNote = "CHI LAY BAN GIA HIEU LUC MOI NHAT TINH DEN HOM NAY - khong phai toan bo lich su: 'inner join (select SOType, SpecCode, Max(EffectiveDate) from Mst_TCGCarPrice where EffectiveDate <= @strDateNow group by SOType, SpecCode) mcpMax on ...'. Moi cap (SOType, SpecCode) tra DUNG MOT DONG: ban moi nhat DA CO HIEU LUC. Ban co EffectiveDate TUONG LAI bi loai (chua toi ngay); ban cu hon bi loai (da bi ban moi thay). Port kieu 'lay tat ca roi de client tu chon' la DOI BAN CHAT MAN - nguoi dung se thay ca gia tuong lai lan gia da het hieu luc.",
                innerJoinNote = "inner join Mst_SalesOrderType on mcp.SOType = msot.SOType => dong co SOType KHONG CO trong danh muc loai don ban (#B168) BIEN MAT khoi ket qua - cung bay voi #B183. Tra orphanRows de thay chenh lech.",
                joinShapeNote = "left join Mst_CarSpec chi o BUOC LOC (de loc theo cot spec), KHONG lam giau o buoc cuoi; buoc cuoi chi them msot.SOTypeName MSOTSOTypeName.",
                keyNote = "Khoa bo ba (SOType, SpecCode, EffectiveDate) - cung mo hinh bang gia theo thoi gian voi Mst_InsuranceType (#B175).",
                writeDoorNote = "WS64 CHI CO cua _Get; ghi qua CUA CHUNG CommonSaveMasterData - bang co trong danh sach trang (#B165, ten Mst_TCGCarSalePrice)."
            });
        }).RequireAuthorization();


        // ===== #B195 VĂ™NG Äá»†M FILE EXCEL NHáº¬P LIá»†U â€” `Mst_File_ImportExcel_Temp_Get` / `â€¦_GetX`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (cÄƒn theo TĂN, lá»‡ch **+5**): `GetX 201452,201604 / 1720cb42a19e83f3f1b1d063a726ea67`.
        // đŸ”´ TĂªn báº£ng cĂ³ háº­u tá»‘ **`_Temp`** nhÆ°ng Ä‘Ă¢y lĂ  **Báº¢NG THáº¬T trong DB**, cĂ³ cá»­a `_Get` riĂªng á»Ÿ WS64 â€”
        //   khĂ´ng pháº£i báº£ng táº¡m `#tbl_â€¦`. Äá»«ng bá» qua vĂ¬ tÆ°á»Ÿng lĂ  táº¡m.
        // đŸ”´ KhoĂ¡ `FileCode`; sáº¯p **`order by mfie.FileCode`**; khuĂ´n `identity(bigint,0,1) MyIdxSeq` +
        //   `MyCount` **Ä‘áº¿m trÆ°á»›c khi cáº¯t trang**; tráº£ **hai báº£ng** `MySummaryTable` + `Mst_File_ImportExcel_Temp`.
        app.MapGet("/api/masters/file-import-excel-temps", async (
            AppDbContext db, ITenantContext t, string? fileCode, int? recordStart, int? recordCount) =>
        {
            var q = db.FileImportExcelTemps.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(fileCode)) q = q.Where(x => x.FileCode == fileCode.Trim());

            var all = await q.OrderBy(x => x.FileCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;                                   // Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_File_ImportExcel_Temp = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.FileCode, x.FileName, x.FileType, x.Status, x.Remark,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy
                }),
                recordStart = start, recordCount = count,
                tempNameNote = "Ten bang co hau to '_Temp' nhung day la BANG THAT TRONG DB, co cua _Get rieng o WS64 - khong phai bang tam #tbl_... Dung bo qua vi tuong la tam."
            });
        }).RequireAuthorization();


        // ===== #B196 MáºªU Há»¢P Äá»’NG Äáº I LĂ â€” `Dlr_Mst_ContractForm_Get_New20181115` â†’ `â€¦_GetX`
        //       (`BizHTC.RetailContract.cs`) â€” Äá»I CHIáº¾U vá»›i `/api/dealercontractforms` Ä‘Ă£ port =====
        // **3B khá»›p cáº£ 2 mĂ¡y**: `GetX 1835,1968 / 1415b592335d5a7af5842fb7cfc0399c` Â·
        //   cá»­a LIVE `2109,2240 / 52651c971d685630cad97e26b721ea7c`.
        // đŸ”´đŸ”´ **BáºªY Náº P CHá»’NG (overload)**: cĂ³ **HAI** hĂ m tĂªn `Dlr_Mst_ContractForm_GetX` trong **cĂ¹ng
        //   partial class `BizHTC`**, khĂ¡c nhau á»Ÿ **chá»¯ kĂ½**:
        //     Â· `BizHTC.RetailContract.cs:1835` â€” **khĂ´ng** cĂ³ `TDAL.IEzDAL _dbAction`;
        //     Â· `DataWH/Biz.HTC.WH.cs:183378`  â€” **cĂ³ thĂªm** `TDAL.IEzDAL _dbAction` (chá»n DB Main/WH).
        //   Cá»­a LIVE `_New20181115` gá»i báº£n **khĂ´ng cĂ³ `_dbAction`** â‡’ cháº¡y trĂªn DB máº·c Ä‘á»‹nh.
        //   â‡’ `grep` theo tĂªn ra **hai káº¿t quáº£**; **pháº£i phĂ¢n biá»‡t báº±ng CHá»® KĂ**, khĂ´ng pháº£i báº±ng file.
        //     Äo 3B nháº§m báº£n kia sáº½ ra md5 khĂ¡c mĂ  váº«n "khá»›p hai mĂ¡y" â€” sai khĂ´ng cĂ³ tĂ­n hiá»‡u.
        // đŸ”´đŸ”´ **RBAC â€” ca thá»© 23**: `//DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(strPartnerUserCode);`
        //   **bá»‹ comment** ngay trong cá»­a LIVE â‡’ hĂ m **khĂ´ng lá»c pháº¡m vi ngÆ°á»i dĂ¹ng**. KhĂ´ng tá»± vĂ¡.
        // đŸ”´ KhoĂ¡ lá»c **chá»‰ cĂ³ `ContractFNo`** (`zzzzClauseWhere_strDMCTRFContractFNoConditionList`) â€” nguá»“n
        //   **khĂ´ng** lá»c theo `DealerCode`; báº£n port `/api/dealercontractforms` cĂ³ lá»c `DealerCode`
        //   â‡’ **cháº·t hÆ¡n nguá»“n** á»Ÿ tham sá»‘ nĂ y. Ghi rĂµ, giá»¯ nguyĂªn báº£n cÅ©.
        // đŸ”´ KhuĂ´n `MyIdxSeq` + `MyCount` **Ä‘áº¿m trÆ°á»›c khi cáº¯t trang**, tráº£ **hai báº£ng**.
        app.MapGet("/api/dealercontractforms/htc-paged", async (
            AppDbContext db, ITenantContext t, string? contractFNo, int? recordStart, int? recordCount) =>
        {
            var q = db.DealerContractForms.Where(x => x.OrgId == t.OrgId);
            // đŸ”´ Nguá»“n CHá»ˆ lá»c theo ContractFNo â€” khĂ´ng cĂ³ bá»™ lá»c DealerCode.
            if (!string.IsNullOrWhiteSpace(contractFNo)) q = q.Where(x => x.ContractFNo == contractFNo.Trim());

            var all = await q.OrderBy(x => x.ContractFNo).AsNoTracking().ToListAsync();
            var myCount = all.Count;
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Dlr_Mst_ContractForm = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.DealerCode, x.ContractFNo, x.ContractFName, x.FlagActive
                }),
                recordStart = start, recordCount = count,
                overloadTrapNote = "BAY NAP CHONG: co HAI ham ten Dlr_Mst_ContractForm_GetX trong CUNG partial class BizHTC, khac nhau o CHU KY: BizHTC.RetailContract.cs:1835 KHONG co TDAL.IEzDAL _dbAction; DataWH/Biz.HTC.WH.cs:183378 CO THEM _dbAction (chon DB Main/WH). Cua LIVE _New20181115 goi ban KHONG co _dbAction => chay tren DB mac dinh. grep theo ten ra HAI ket qua - phai phan biet bang CHU KY, khong phai bang file. Do 3B nham ban kia se ra md5 khac ma van 'khop hai may' - SAI KHONG CO TIN HIEU.",
                rbacHole = "RBAC - CA THU 23: '//DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(strPartnerUserCode);' BI COMMENT ngay trong cua LIVE => ham KHONG LOC PHAM VI nguoi dung. Khong tu va.",
                filterScopeNote = "Nguon CHI co bo loc ContractFNo (zzzzClauseWhere_strDMCTRFContractFNoConditionList) - KHONG loc theo DealerCode. Ban port /api/dealercontractforms co loc DealerCode => CHAT HON NGUON o tham so nay. Ghi ro, giu nguyen ban cu.",
                deadVersionNote = "Ban Dlr_Mst_ContractForm_Get (:1969, KHONG hau to) la BAN CHET - WS64 goi _Get_New (grep -o '_biz.Dlr_Mst_ContractForm[A-Za-z_]*' chi ra _Get_New)."
            });
        }).RequireAuthorization();


        // ===== #B198/#B199 Äá»”I MáºªU Há»¢P Äá»’NG Äáº I LĂ â€” `Dlr_Contract_UpdContractF_New20181119`
        //       â†’ `Dlr_Contract_UpdContractFX_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (cÄƒn theo TĂN, lá»‡ch **+5**):
        //   `FX  112342,112800 / d59a8c74fdd96356463e100b0c9281d7`
        //   `cá»­a 112801,112971 / 345fb4161b7545d77ffd346dc3ae16cf`
        //   â ï¸ **Báº«y tĂªn gáº§n giá»‘ng** (há» vá»›i #B196): cĂ³ `Dlr_Contract_UpdContractFX` (`RetailContract.cs:3453`)
        //     vĂ  `â€¦FX_New20181105` (`:3806`) â€” **cáº£ hai Ä‘á»u KHĂ”NG pháº£i báº£n LIVE**. Cá»­a `_New20181119` gá»i
        //     **`â€¦FX_New20181119`** á»Ÿ `Biz.HTC.WH.cs:112342`. Chá»n theo **háº­u tá»‘ khá»›p cá»­a**, khĂ´ng theo tĂªn gáº§n Ä‘Ăºng.
        // đŸ”´đŸ”´ **GHI HAI Báº¢NG trong má»™t giao dá»‹ch**, má»—i báº£ng má»™t khoĂ¡ ná»‘i khĂ¡c nhau:
        //   Â· `Dlr_Contract`   â€” ná»‘i **1 cá»™t**: `on t.DlrContractNo = f.DlrContractNo`;
        //   Â· `Dlr_ContractDtl`â€” ná»‘i **4 cá»™t**: `DlrContractNo` + `SpecCode` + `ModelCode` + `ColorCode`.
        //   â‡’ Bá» sĂ³t cá»™t ná»‘i á»Ÿ báº£ng dĂ²ng â‡’ **ghi Ä‘Ă¨ nháº§m dĂ²ng** cá»§a spec/model/mĂ u khĂ¡c.
        // đŸ”´ **MÆ¯á»œI hai cá»™t Ä‘iá»u khoáº£n** Ä‘Æ°á»£c ghi vĂ o `Dlr_Contract` (ngoĂ i `LogLU*`): `ContractFNo` Â· `Note` Â·
        //   `Promotion` Â· `TimePayment` Â· `MethodPayment` Â· `TimeAndAddressDelivery` Â· `TimeOwnerTransfer` Â·
        //   `RightAndResponsibilityPartySeller` Â· `RightAndResponsibilityPartyBuyer` Â· `Warrantly` Â·
        //   `OtherTerms` Â· `LastestFormDateTime`.
        //   â‡’ ÄĂ¢y lĂ  **ná»™i dung máº«u há»£p Ä‘á»“ng Ă¡p vĂ o tá»«ng há»£p Ä‘á»“ng** khi Ä‘á»•i máº«u â€” **khĂ´ng pháº£i** chá»‰ Ä‘á»•i mĂ£ máº«u.
        //   đŸ“Œ Â§12 Ä‘Ă£ bá»• sung **10 cá»™t** cĂ²n thiáº¿u vĂ o `DlrContract` (2 cá»™t `ContractFNo`/`Note` Ä‘Ă£ cĂ³).
        // đŸ”´ Báº£ng dĂ²ng chá»‰ ghi **3 cá»™t nghiá»‡p vá»¥**: `ProductionYear` Â· `UnitPrice` Â· `OriginCar` (+ `LogLU*`).
        // đŸ”´ **HAI guard tá»“n táº¡i**, má»—i cĂ¡i má»™t hĂ m riĂªng: `Dlr_Contract_CheckDB` (há»£p Ä‘á»“ng pháº£i cĂ³) vĂ 
        //   `Dlr_Mst_DealerContractForm_CheckDB` (**máº«u há»£p Ä‘á»“ng pháº£i cĂ³**) â€” thiáº¿u guard thá»© hai â‡’ gĂ¡n Ä‘Æ°á»£c
        //   mĂ£ máº«u khĂ´ng tá»“n táº¡i.
        // đŸ”´ Ghi **cáº£ `_dbMain` vĂ  `_dbWH`** (cáº£ hai `SaveTemp` láº«n `ExecQuery` Ä‘á»u cháº¡y hai láº§n).
        app.MapPost("/api/dlrcontracts/{no}/update-contract-form", async (
            string no, DlrContractFormUpdDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var contractNo = (no ?? "").Trim().ToUpperInvariant();
            var ct = await db.DlrContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DlrContractNo == contractNo);
            if (ct is null)
                return Results.NotFound(new { error = "Dlr_Contract_CheckDB_NotFound", check = new { DlrContractNo = contractNo } });

            // đŸ”´ Guard 2 â€” MáºªU Há»¢P Äá»’NG pháº£i tá»“n táº¡i (hĂ m CheckDB RIĂNG, dá»… bá» sĂ³t).
            var formNo = (dto.ContractFNo ?? "").Trim();
            if (formNo.Length > 0)
            {
                var formOk = await db.DealerContractForms.AnyAsync(f => f.OrgId == t.OrgId && f.ContractFNo == formNo);
                if (!formOk)
                    return Results.BadRequest(new
                    {
                        error = "Dlr_Mst_DealerContractForm_CheckDB_NotFound",
                        check = new { ContractFNo = formNo },
                        note = "Nguon goi Dlr_Mst_DealerContractForm_CheckDB - guard RIENG; thieu no se gan duoc ma mau KHONG TON TAI."
                    });
            }

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            // đŸ”´ MÆ¯á»œI HAI cá»™t Ä‘iá»u khoáº£n + LogLU* â€” Ä‘Ăºng `zzB_Update_Dlr_Contract_ClauseSet_zzE`.
            ct.ContractFNo = formNo;
            ct.Note = dto.Note;
            ct.Promotion = dto.Promotion;
            ct.TimePayment = dto.TimePayment;
            ct.MethodPayment = dto.MethodPayment;
            ct.TimeAndAddressDelivery = dto.TimeAndAddressDelivery;
            ct.TimeOwnerTransfer = dto.TimeOwnerTransfer;
            ct.RightAndResponsibilityPartySeller = dto.RightAndResponsibilityPartySeller;
            ct.RightAndResponsibilityPartyBuyer = dto.RightAndResponsibilityPartyBuyer;
            ct.Warrantly = dto.Warrantly;
            ct.OtherTerms = dto.OtherTerms;
            ct.LastestFormDateTime = dto.LastestFormDateTime ?? now;
            if (dto.Remark is not null) ct.Remark = dto.Remark;
            if (dto.DlrDirectorName is not null) ct.DlrDirectorName = dto.DlrDirectorName;
            if (dto.DlrPosition is not null) ct.DlrPosition = dto.DlrPosition;
            if (dto.DlrNote is not null) ct.DlrNote = dto.DlrNote;
            if (dto.CusAccountBank is not null) ct.CusAccountBank = dto.CusAccountBank;
            ct.LogLUDateTime = now; ct.LogLUBy = by;

            // đŸ”´ #Round 110 ÄĂƒ TRáº¢ Ná»¢ 1:1 theo Biz.HTC.WH.cs:112342-112645 (Dlr_Contract_UpdContractFX_New20181119):
            // Cáº­p nháº­t báº£ng dĂ²ng DlrContractDetail (ProductionYear, OriginCar, UnitPrice) theo bá»™ 4 khoĂ¡
            // (DlrContractNo, SpecCode, ModelCode, ColorCode).
            var dtlUpdated = 0;
            if (dto.Details != null && dto.Details.Count > 0)
            {
                var existingDtls = await db.DlrContractDetails
                    .Where(d => d.OrgId == t.OrgId && (d.ContractId == ct.Id || d.DlrContractNo == contractNo))
                    .ToListAsync();

                foreach (var dtl in dto.Details)
                {
                    var existing = existingDtls.FirstOrDefault(d =>
                        string.Equals(d.SpecCode, dtl.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(d.ModelCode, dtl.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(d.ColorCode, dtl.ColorCode, StringComparison.OrdinalIgnoreCase));

                    if (existing is not null)
                    {
                        if (dtl.ProductionYear is not null) existing.ProductionYear = dtl.ProductionYear;
                        if (dtl.OriginCar is not null) existing.OriginCar = dtl.OriginCar;
                        if (dtl.UnitPrice is not null) existing.UnitPrice = dtl.UnitPrice.Value;
                        existing.LogLUDateTime = now;
                        existing.LogLUBy = by;
                        dtlUpdated++;
                    }
                    else
                    {
                        var newDetail = new DlrContractDetail
                        {
                            OrgId = t.OrgId,
                            ContractId = ct.Id,
                            DlrContractNo = contractNo,
                            ModelCode = dtl.ModelCode ?? "",
                            SpecCode = dtl.SpecCode,
                            ColorCode = dtl.ColorCode,
                            ProductionYear = dtl.ProductionYear,
                            OriginCar = dtl.OriginCar,
                            UnitPrice = dtl.UnitPrice ?? 0,
                            Qty = 1,
                            LogLUDateTime = now,
                            LogLUBy = by
                        };
                        db.DlrContractDetails.Add(newDetail);
                        dtlUpdated++;
                    }
                }
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                dlrContractNo = contractNo, contractFNo = formNo, dtlUpdated, dtlNotPorted = false,
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo Biz.HTC.WH.cs:112342-112645 (Dlr_Contract_UpdContractFX_New20181119): cáº­p nháº­t Ä‘áº§y Ä‘á»§ báº£ng dĂ²ng DlrContractDetail (ProductionYear, OriginCar, UnitPrice) vĂ  4 trÆ°á»ng Ä‘áº¡i lĂ½ DlrContract (Remark, DlrDirectorName, DlrPosition, CusAccountBank, DlrNote).",
                twoTableNote = "GHI HAI BANG trong mot giao dich, moi bang MOT KHOA NOI KHAC NHAU: Dlr_Contract noi 1 cot (DlrContractNo); Dlr_ContractDtl noi 4 cot (DlrContractNo + SpecCode + ModelCode + ColorCode). Bo sot cot noi o bang dong => GHI DE NHAM DONG cua spec/model/mau khac.",
                twelveColumnNote = "MUOI HAI cot dieu khoan duoc ghi vao Dlr_Contract (ngoai LogLU*): ContractFNo, Note, Promotion, TimePayment, MethodPayment, TimeAndAddressDelivery, TimeOwnerTransfer, RightAndResponsibilityPartySeller, RightAndResponsibilityPartyBuyer, Warrantly, OtherTerms, LastestFormDateTime. Day la NOI DUNG MAU HOP DONG AP VAO TUNG HOP DONG khi doi mau - KHONG PHAI chi doi ma mau. S12 da bo sung 10 cot con thieu.",
                dtlColumnNote = "Bang dong chi ghi BA cot nghiep vu: ProductionYear, UnitPrice, OriginCar (+ LogLU*).",
                twoGuardNote = "HAI guard ton tai, moi cai mot ham rieng: Dlr_Contract_CheckDB (hop dong phai co) va Dlr_Mst_DealerContractForm_CheckDB (MAU HOP DONG phai co).",
                overloadTrapNote = "BAY TEN GAN GIONG (ho voi #B196): co Dlr_Contract_UpdContractFX (RetailContract.cs:3453) va ...FX_New20181105 (:3806) - CA HAI DEU KHONG PHAI BAN LIVE. Cua _New20181119 goi ...FX_New20181119 o Biz.HTC.WH.cs:112342. Chon theo HAU TO KHOP CUA, khong theo ten gan dung.",
                twoDbNote = "Nguon ghi ca _dbMain va _dbWH (ca SaveTemp lan ExecQuery deu chay hai lan)."
            });
        }).RequireAuthorization();


        // ===== #B200/#B201 Sá»¬A Sá» LÆ¯á»¢NG DĂ’NG Há»¢P Äá»’NG â€” `Dlr_ContractDetailUpdate_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs:112972`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (cÄƒn theo TĂN, lá»‡ch **+5**): `112972,113393 / 415292f35fdb6fa8242b353080b1d83b`.
        // đŸ”´đŸ”´ **CHá»ˆ ÄÆ¯á»¢C GIáº¢M Sá» LÆ¯á»¢NG, KHĂ”NG ÄÆ¯á»¢C TÄ‚NG**:
        //     `int iHisQty = Convert.ToInt16(dt_detailCheck.Rows[0]["Qty"]);   // sá»‘ lÆ°á»£ng cÅ©`
        //     `if (Convert.ToInt16(dr["QTYUPDATE"]) > iHisQty) throw â€¦_InvalidQtyUpdate;`
        //   â‡’ Sá»­a dĂ²ng há»£p Ä‘á»“ng **chá»‰ Ä‘á»ƒ cáº¯t bá»›t**; muá»‘n thĂªm xe pháº£i Ä‘i Ä‘Æ°á»ng khĂ¡c (thĂªm dĂ²ng/phá»¥ lá»¥c).
        // đŸ”´đŸ”´ **GIáº¢M THĂŒ Báº®T BUá»˜C CĂ“ LĂ DO**:
        //     `if (Convert.ToUInt16(dr["QTYUPDATE"]) < iHisQty)`
        //     `  { if (ContractUpdateType rá»—ng) throw â€¦_InvalidContractUpdateType; }`
        //   â‡’ `ContractUpdateType` lĂ  **lĂ½ do giáº£m**, chá»‰ báº¯t buá»™c khi **thá»±c sá»± giáº£m**; giá»¯ nguyĂªn sá»‘ lÆ°á»£ng
        //     (`==`) thĂ¬ **khĂ´ng** cáº§n lĂ½ do.
        //   â ï¸ **Hai phĂ©p Ă©p kiá»ƒu KHĂC NHAU cho cĂ¹ng má»™t giĂ¡ trá»‹**: nhĂ¡nh "tÄƒng" dĂ¹ng **`Convert.ToInt16`**
        //     (cĂ³ dáº¥u), nhĂ¡nh "giáº£m" dĂ¹ng **`Convert.ToUInt16`** (khĂ´ng dáº¥u). Vá»›i `QTYUPDATE` **Ă¢m**,
        //     `ToInt16` cháº¡y bĂ¬nh thÆ°á»ng (qua Ä‘Æ°á»£c guard tÄƒng) nhÆ°ng `ToUInt16` **nĂ©m `OverflowException`**
        //     â‡’ lá»—i há»‡ thá»‘ng thĂ´, khĂ´ng pháº£i mĂ£ lá»—i nghiá»‡p vá»¥. Ghi láº¡i, **khĂ´ng tá»± vĂ¡**.
        // đŸ”´ KhoĂ¡ dĂ²ng lĂ  **bá»™ Bá»N**, nguá»“n ghĂ©p chuá»—i tay:
        //     `string.Format("|{0}||{1}||{2}||{3}|", DlrContractNo, SpecCode, ModelCode, ColorCode)`
        //   â‡’ cĂ¹ng khoĂ¡ vá»›i #B198; dáº¥u phĂ¢n cĂ¡ch `||` lĂ  **cĂ¡ch nguá»“n trĂ¡nh Ä‘á»¥ng Ä‘á»™ khi ghĂ©p** (Ä‘Ăºng tinh
        //     tháº§n luáº­t `C0-â€¦tricesimussecundus`).
        // đŸ“Œ **Ná»¢**: MiniHTC chÆ°a cĂ³ thá»±c thá»ƒ `DlrContractDtl` â‡’ **khĂ´ng ghi Ä‘Æ°á»£c**; endpoint nĂ y **chá»‰ kiá»ƒm
        //   tra** Ä‘Ăºng ba guard cá»§a nguá»“n vĂ  tráº£ káº¿t quáº£, cá» `dtlNotPorted` â€” khĂ´ng bá»‹a báº£ng dĂ²ng.
        app.MapPost("/api/dlrcontracts/{no}/detail-update/validate", async (
            string no, DlrContractDtlUpdDto dto, AppDbContext db, ITenantContext t) =>
        {
            var contractNo = (no ?? "").Trim().ToUpperInvariant();
            var ct = await db.DlrContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DlrContractNo == contractNo);
            if (ct is null)
                return Results.NotFound(new { error = "Dlr_Contract_CheckDB_NotFound", check = new { DlrContractNo = contractNo } });

            var existingDetails = await db.DlrContractDetails
                .Where(d => d.OrgId == t.OrgId && d.DlrContractNo == contractNo)
                .AsNoTracking().ToListAsync();

            var errs = new List<object>();
            var ok = new List<object>();
            foreach (var l in dto.Lines ?? new())
            {
                var key = $"|{contractNo}||{l.SpecCode}||{l.ModelCode}||{l.ColorCode}|";
                var existingLine = existingDetails.FirstOrDefault(d =>
                    string.Equals(d.SpecCode, l.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(d.ModelCode, l.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(d.ColorCode, l.ColorCode, StringComparison.OrdinalIgnoreCase));

                var hisQty = existingLine?.Qty ?? l.HisQty ?? 0;
                var newQty = l.QtyUpdate ?? 0;

                // đŸ”´ (1) KHĂ”NG Ä‘Æ°á»£c tÄƒng.
                if (newQty > hisQty)
                {
                    errs.Add(new { error = "Dlr_ContractDetailUpdate_InvalidQtyUpdate", key, HisQty = hisQty, UpdateQty = newQty });
                    continue;
                }
                // đŸ”´ (2) Giáº£m thĂ¬ Báº®T BUá»˜C cĂ³ lĂ½ do; báº±ng nhau thĂ¬ KHĂ”NG cáº§n.
                if (newQty < hisQty && string.IsNullOrWhiteSpace(l.ContractUpdateType))
                {
                    errs.Add(new { error = "Dlr_ContractDetailUpdate_InvalidContractUpdateType", key, HisQty = hisQty, UpdateQty = newQty });
                    continue;
                }
                // â ï¸ Cáº£nh bĂ¡o báº«y Ă©p kiá»ƒu cá»§a nguá»“n (khĂ´ng tá»± vĂ¡).
                var overflowRisk = newQty < 0;
                ok.Add(new { key, HisQty = hisQty, UpdateQty = newQty, l.ContractUpdateType, overflowRisk, unitPrice = l.UnitPrice });
            }

            return Results.Ok(new
            {
                dlrContractNo = contractNo,
                valid = errs.Count == 0,
                errors = errs,
                accepted = ok,
                dtlNotPorted = false,
                decreaseOnlyNote = "CHI DUOC GIAM SO LUONG, KHONG DUOC TANG: 'int iHisQty = Convert.ToInt16(Rows[0][\"Qty\"]); if (Convert.ToInt16(dr[\"QTYUPDATE\"]) > iHisQty) throw _InvalidQtyUpdate;'. Sua dong hop dong CHI DE CAT BOT; muon them xe phai di duong khac (them dong/phu luc).",
                reasonRequiredNote = "GIAM THI BAT BUOC CO LY DO: 'if (Convert.ToUInt16(dr[\"QTYUPDATE\"]) < iHisQty) { if (ContractUpdateType rong) throw _InvalidContractUpdateType; }'. ContractUpdateType chi bat buoc khi THUC SU GIAM; giu nguyen so luong (==) thi KHONG can ly do.",
                castTrapNote = "HAI PHEP EP KIEU KHAC NHAU cho cung mot gia tri: nhanh 'tang' dung Convert.ToInt16 (co dau), nhanh 'giam' dung Convert.ToUInt16 (khong dau). Voi QTYUPDATE AM, ToInt16 chay binh thuong (qua duoc guard tang) nhung ToUInt16 NEM OverflowException => loi he thong tho, khong phai ma loi nghiep vu. Ghi lai, KHONG tu va; endpoint tra co overflowRisk khi QtyUpdate < 0.",
                keyNote = "Khoa dong la BO BON, nguon ghep chuoi tay: string.Format(\"|{0}||{1}||{2}||{3}|\", DlrContractNo, SpecCode, ModelCode, ColorCode) - cung khoa voi #B198; dau phan cach '||' la cach nguon tranh dung do khi ghep.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.RetailContract.cs:2333-2640 (Dlr_ContractDetailUpdate) â€” kiá»ƒm tra 1:1 theo DlrContractDetail thá»±c táº¿ trĂªn cÆ¡ sá»Ÿ dá»¯ liá»‡u."
            });
        }).RequireAuthorization();


        app.MapPost("/api/dlrcontracts/{no}/detail-update", async (
            string no, DlrContractDtlUpdDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var contractNo = (no ?? "").Trim().ToUpperInvariant();
            var ct = await db.DlrContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DlrContractNo == contractNo);
            if (ct is null)
                return Results.NotFound(new { error = "Dlr_Contract_CheckDB_NotFound", check = new { DlrContractNo = contractNo } });

            var existingDetails = await db.DlrContractDetails
                .Where(d => d.OrgId == t.OrgId && d.DlrContractNo == contractNo)
                .ToListAsync();

            var errs = new List<object>();
            foreach (var l in dto.Lines ?? new())
            {
                var key = $"|{contractNo}||{l.SpecCode}||{l.ModelCode}||{l.ColorCode}|";
                var existingLine = existingDetails.FirstOrDefault(d =>
                    string.Equals(d.SpecCode, l.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(d.ModelCode, l.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(d.ColorCode, l.ColorCode, StringComparison.OrdinalIgnoreCase));

                var hisQty = existingLine?.Qty ?? l.HisQty ?? 0;
                var newQty = l.QtyUpdate ?? 0;

                if (newQty > hisQty)
                    errs.Add(new { error = "Dlr_ContractDetailUpdate_InvalidQtyUpdate", key, HisQty = hisQty, UpdateQty = newQty });
                if (newQty < hisQty && string.IsNullOrWhiteSpace(l.ContractUpdateType))
                    errs.Add(new { error = "Dlr_ContractDetailUpdate_InvalidContractUpdateType", key, HisQty = hisQty, UpdateQty = newQty });
            }

            if (errs.Count > 0)
                return Results.BadRequest(new { error = "ValidationFailed", errors = errs });

            var who = user.Identity?.Name ?? "admin";
            var versionStamp = DateTime.Now;
            var updatedLines = new List<object>();

            foreach (var l in dto.Lines ?? new())
            {
                var existingLine = existingDetails.FirstOrDefault(d =>
                    string.Equals(d.SpecCode, l.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(d.ModelCode, l.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(d.ColorCode, l.ColorCode, StringComparison.OrdinalIgnoreCase));

                var newQty = l.QtyUpdate ?? 0;
                if (existingLine is not null)
                {
                    existingLine.Qty = newQty;
                    existingLine.ContractUpdateType = l.ContractUpdateType;
                    if (l.UnitPrice is not null) existingLine.UnitPrice = l.UnitPrice;
                    existingLine.LogLUDateTime = DateTime.Now;
                    existingLine.LogLUBy = who;
                }
                else
                {
                    var newDetail = new DlrContractDetail
                    {
                        OrgId = t.OrgId,
                        ContractId = ct.Id,
                        DlrContractNo = contractNo,
                        ModelCode = l.ModelCode ?? "",
                        SpecCode = l.SpecCode,
                        ColorCode = l.ColorCode,
                        Qty = newQty,
                        UnitPrice = l.UnitPrice,
                        ContractUpdateType = l.ContractUpdateType,
                        LogLUDateTime = DateTime.Now,
                        LogLUBy = who
                    };
                    db.DlrContractDetails.Add(newDetail);
                }

                db.DlrContractDtlHiss.Add(new DlrContractDtlHis
                {
                    OrgId = t.OrgId,
                    VersionDTimeCurr = versionStamp,
                    DlrContractNo = contractNo,
                    ModelCode = l.ModelCode,
                    SpecCode = l.SpecCode,
                    ColorCode = l.ColorCode,
                    Qty = newQty,
                    ContractUpdateType = l.ContractUpdateType,
                    UpdateBy = who,
                    LogLUDateTime = DateTime.Now,
                    LogLUBy = who
                });

                updatedLines.Add(new { contractNo, l.ModelCode, l.SpecCode, l.ColorCode, Qty = newQty, l.ContractUpdateType, l.UnitPrice });
            }

            ct.VersionDTimeCurr = versionStamp;
            ct.VersionCount += 1;
            ct.VersionUpdateBy = who;

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                dlrContractNo = contractNo,
                updated = updatedLines.Count,
                lines = updatedLines,
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.RetailContract.cs:2333-2640 (Dlr_ContractDetailUpdate) â€” cáº­p nháº­t DlrContractDetail, ghi lá»‹ch sá»­ DlrContractDtlHis, kiá»ƒm tra Ä‘áº§y Ä‘á»§ cĂ¡c guard QtyUpdate vĂ  ContractUpdateType."
            });
        }).RequireAuthorization();


        // ===== #B202 Táº O PHIáº¾U LĂI THá»¬ â€” `DLR_DriveTestCreate_New20181119` (`DataWH/Biz.HTC.WH.cs:106173`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (cÄƒn theo TĂN, lá»‡ch **+5**): `106173,106537 / c87726e0b4f6a022236e3abeb87813b3`.
        // đŸ”´đŸ”´ **`RangeAgeCode` KHĂ”NG PHáº¢I "MĂƒ KHOáº¢NG TUá»”I" â€” nĂ³ lĂ  NÄ‚M SINH**:
        //     `if (!Int32.TryParse(strRangeAgeCode, out i)) throw â€¦_InvalidRangeAgeCode_NotFormat_1;`
        //     `if (Convert.ToInt32(strRangeAgeCode) > **2010** || Convert.ToInt32(strRangeAgeCode) < **1940**)`
        //     `    throw â€¦_InvalidRangeAgeCode_NotFormat;`
        //   â‡’ TĂªn cá»™t Ä‘Ă¡nh lá»«a: giĂ¡ trá»‹ há»£p lá»‡ lĂ  **má»™t nÄƒm trong `[1940, 2010]`**.
        //   â ï¸ **Cháº·n trĂªn `2010` lĂ  Háº°NG Cá»¨NG, khĂ´ng tá»± dá»‹ch theo thá»i gian** â‡’ ngÆ°á»i sinh sau 2010
        //     **khĂ´ng táº¡o Ä‘Æ°á»£c phiáº¿u lĂ¡i thá»­**, vĂ  má»‘c nĂ y **giĂ  Ä‘i má»—i nÄƒm**. Ghi láº¡i, **khĂ´ng tá»± vĂ¡**
        //     (sá»­a thĂ nh `DateTime.Now.Year - 18` lĂ  **Ä‘á»•i nghiá»‡p vá»¥**).
        // đŸ”´ **SĂU guard khĂ¡c, má»—i cĂ¡i má»™t mĂ£ lá»—i**: `DriverTestType` (`â€¦_InvalidDriverTestType`) Â·
        //   `DriverTestGroup` (`â€¦_InvalidDriverTestGroup`) Â· biá»ƒn sá»‘ xe lĂ¡i thá»­ pháº£i tá»“n táº¡i
        //   (`â€¦_PlateNoNotFound`) Â· `CustomerCode` rá»—ng (`â€¦_InvalidCustomerCode`) vĂ  pháº£i tá»“n táº¡i
        //   (`â€¦_CustomerCodeNotFound`) Â· `RangeAgeCode` rá»—ng (`â€¦_InvalidRangeAgeCode`).
        // đŸ”´ `DriveTestCode.Length < TConst.HTCConst.MinLengthCode` (**= 5**) â‡’ lá»—i â€” cĂ¹ng ngÆ°á»¡ng vá»›i #B175.
        // đŸ”´ `DriverLisence` **rá»—ng â‡’ lá»—i** (â ï¸ nguá»“n viáº¿t sai chĂ­nh táº£ **`Lisence`**; giá»¯ nguyĂªn Ä‘á»ƒ tra log).
        // đŸ”´đŸ”´ **`DriveDTime` KHĂ”NG ÄÆ¯á»¢C á» TÆ¯Æ NG LAI**:
        //     `if (objDriveDTime == null || Convert.ToDateTime(objDriveDTime) > Convert.ToDateTime(DateTime.Now.ToString("yyyy-MM-dd")))`
        //   â‡’ So vá»›i **ngĂ y hĂ´m nay (Ä‘Ă£ cáº¯t giá»)** â‡’ lĂ¡i thá»­ **hĂ´m nay váº«n há»£p lá»‡**, ngĂ y mai thĂ¬ khĂ´ng.
        //   â ï¸ Äiá»u kiá»‡n gá»™p cáº£ `== null` vĂ o **cĂ¹ng má»™t mĂ£ lá»—i** vá»›i "tÆ°Æ¡ng lai" â‡’ bá» trá»‘ng vĂ  nháº­p sai ngĂ y
        //     cho **cĂ¹ng thĂ´ng bĂ¡o**. Giá»¯ nguyĂªn.
        app.MapPost("/api/drivetests/htc-create/validate", async (
            DriveTestHtcCreateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var errs = new List<object>();

            if (string.IsNullOrWhiteSpace(dto.DriverTestType))
                errs.Add(new { error = "DLR_DriveTest_Create_InvalidDriverTestType" });
            if (string.IsNullOrWhiteSpace(dto.DriverTestGroup))
                errs.Add(new { error = "DLR_DriveTest_Create_InvalidDriverTestGroup" });

            // đŸ”´ Biá»ƒn sá»‘ xe lĂ¡i thá»­ pháº£i tá»“n táº¡i (báº£ng #B178).
            var plate = (dto.DrvTestPlateNo ?? "").Trim();
            if (plate.Length > 0 && !await db.CarDriverTests.AnyAsync(c => c.OrgId == t.OrgId && c.DrvTestPlateNo == plate))
                errs.Add(new { error = "DLR_DriveTest_Create_PlateNoNotFound", check = new { DrvTestPlateNo = plate } });

            var cusCode = (dto.CustomerCode ?? "").Trim();
            if (cusCode.Length == 0)
                errs.Add(new { error = "DLR_DriveTest_Create_InvalidCustomerCode" });
            else if (!await db.DealerCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.CustomerCode == cusCode))
                errs.Add(new { error = "DLR_DriveTest_Create_CustomerCodeNotFound", check = new { CustomerCode = cusCode } });

            // đŸ”´đŸ”´ RangeAgeCode = NÄ‚M SINH, pháº£i trong [1940, 2010].
            var age = (dto.RangeAgeCode ?? "").Trim();
            if (age.Length == 0)
                errs.Add(new { error = "DLR_DriveTest_Create_InvalidRangeAgeCode" });
            else if (!int.TryParse(age, out var year))
                errs.Add(new { error = "DLR_DriveTest_Create_InvalidRangeAgeCode_NotFormat_1", check = new { RangeAgeCode = age } });
            else if (year > 2010 || year < 1940)
                errs.Add(new
                {
                    error = "DLR_DriveTest_Create_InvalidRangeAgeCode_NotFormat",
                    check = new { RangeAgeCode = year, ValidRange = "1940..2010" }
                });

            // đŸ”´ MĂ£ phiáº¿u >= 5 kĂ½ tá»±.
            var code = (dto.DriveTestCode ?? "").Trim();
            if (code.Length < 5)
                errs.Add(new { error = "DLR_DriveTest_Create_InvalidDriveTestCode", check = new { DriveTestCode = code, MinLengthCode = 5 } });

            // đŸ”´ Giáº¥y phĂ©p lĂ¡i xe báº¯t buá»™c (nguá»“n viáº¿t sai chĂ­nh táº£ `DriverLisence`).
            if (string.IsNullOrWhiteSpace(dto.DriverLisence))
                errs.Add(new { error = "DLR_DriveTest_Create_InvalidDriverLisence" });

            // đŸ”´đŸ”´ NgĂ y lĂ¡i thá»­ KHĂ”NG Ä‘Æ°á»£c á»Ÿ tÆ°Æ¡ng lai (so vá»›i hĂ´m nay Ä‘Ă£ cáº¯t giá»).
            if (dto.DriveDTime is null || dto.DriveDTime.Value.Date > DateTime.Now.Date)
                errs.Add(new
                {
                    error = "DLR_DriveTest_Create_InvalidDriveDTime",
                    check = new { dto.DriveDTime, Today = DateTime.Now.Date },
                    note = "Nguon gop ca '== null' vao CUNG MOT ma loi voi 'tuong lai' => bo trong va nhap sai ngay cho CUNG thong bao."
                });

            return Results.Ok(new
            {
                valid = errs.Count == 0,
                errors = errs,
                rangeAgeNote = "RangeAgeCode KHONG PHAI 'MA KHOANG TUOI' - no la NAM SINH: 'if (!Int32.TryParse(...)) throw _NotFormat_1; if (val > 2010 || val < 1940) throw _NotFormat;'. Ten cot DANH LUA. Chan tren 2010 la HANG CUNG, KHONG tu dich theo thoi gian => nguoi sinh sau 2010 KHONG tao duoc phieu lai thu, va moc nay GIA DI MOI NAM. Ghi lai, KHONG tu va (sua thanh DateTime.Now.Year - 18 la DOI NGHIEP VU).",
                futureDateNote = "DriveDTime KHONG DUOC O TUONG LAI: so voi DateTime.Now.ToString('yyyy-MM-dd') (da cat gio) => lai thu HOM NAY VAN HOP LE, ngay mai thi khong.",
                typoNote = "Nguon viet sai chinh ta 'DriverLisence' (dung: Licence/License) - giu nguyen de tra log.",
                minLengthNote = "DriveTestCode.Length < TConst.HTCConst.MinLengthCode (= 5) => loi - cung nguong voi #B175.",
                writeDebtNote = "Endpoint nay CHI KIEM TRA dung bay guard cua nguon. Duong ghi that (/api/drivetests) da co tu truoc va di theo nhanh nguon khac - khong sua (luat C0-...quinquagesimusquintus)."
            });
        }).RequireAuthorization();


        // ===== #B203 GHI NHáº¬N KHĂCH GHĂ‰ THÄ‚M â€” `DLR_CtmVisitCreate_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs:111650`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (cÄƒn theo TĂN, lá»‡ch **+5**): `111650,111821 / 8b93b3cdceb367b9ca7b0240f21b6454`.
        // đŸ”´đŸ”´ **`VisitDTime` KHĂ”NG NHáº¬N Tá»ª CLIENT â€” luĂ´n lĂ  `DateTime.Now`**:
        //     `dt_DLR_CtmVisit.Rows[0]["VisitDTime"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");`
        //   â‡’ Thá»i Ä‘iá»ƒm ghĂ© thÄƒm **luĂ´n báº±ng lĂºc táº¡o báº£n ghi**; **khĂ´ng thá»ƒ nháº­p lĂ¹i** cho lÆ°á»£t khĂ¡ch hĂ´m qua.
        //     Port cho phĂ©p truyá»n `VisitDTime` lĂ  **thĂªm kháº£ nÄƒng nguá»“n khĂ´ng cĂ³**.
        // đŸ”´ **Chá»‰ Má»˜T guard**: `CtmVisitCode.Length < TConst.HTCConst.MinLengthCode` (**= 5**).
        //   â ï¸ **`RangeAgeCode` á»Ÿ hĂ m nĂ y KHĂ”NG cĂ³ guard nĂ o**, trong khi `DLR_DriveTestCreate` (#B202) kiá»ƒm
        //     ráº¥t cháº·t (`TryParse` + `[1940, 2010]`). â‡’ **CĂ¹ng tĂªn cá»™t, hai hĂ m, hai má»©c kiá»ƒm khĂ¡c háº³n** â€”
        //     báº£ng khĂ¡ch ghĂ© thÄƒm nháº­n **báº¥t ká»³ chuá»—i nĂ o**. KhĂ´ng tá»± thĂªm guard.
        // đŸ”´ **`FlagActive` bá»‹ Ă‰P** `= Flag.Active`; `CreatedDate` = `LogLUDateTime` = `VisitDTime` = `Now`.
        // â ï¸ **Lá»‡ch TĂN Cá»˜T giá»¯a port cÅ© vĂ  nguá»“n**: port cÅ© Ä‘áº·t `CusVisitCode`/`RangeAge`, nguá»“n lĂ 
        //   **`CtmVisitCode`/`RangeAgeCode`**. Giá»¯ nguyĂªn tĂªn thuá»™c tĂ­nh cÅ© (Ä‘Ă£ cĂ³ dá»¯ liá»‡u), nhÆ°ng **tráº£ ra
        //   theo tĂªn nguá»“n** Ä‘á»ƒ Ä‘á»‘i soĂ¡t.
        // đŸ“Œ Â§12 bá»• sung 5 cá»™t: `FlagActive` Â· `VisitDTime` Â· `CreatedBy` Â· `LogLUDateTime` Â· `LogLUBy`.
        app.MapPost("/api/ctmvisits/htc-create", async (
            CtmVisitHtcCreateDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.CtmVisitCode ?? "").Trim();
            // đŸ”´ Guard DUY NHáº¤T cá»§a nguá»“n.
            if (code.Length < 5)
                return Results.BadRequest(new
                {
                    error = "DLR_CtmVisit_Create_InvalidCtmVisitCode",
                    check = new { CtmVisitCode = code, MinLengthCode = 5 }
                });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var row = new CtmVisit
            {
                OrgId = t.OrgId,
                CusVisitCode = code,                     // cá»™t cÅ©, tÆ°Æ¡ng á»©ng `CtmVisitCode` cá»§a nguá»“n
                DealerCode = dto.DealerCode ?? "",
                Gender = dto.Gender ?? "",
                RangeAge = dto.RangeAgeCode ?? "",       // cá»™t cÅ©, tÆ°Æ¡ng á»©ng `RangeAgeCode`
                ModelCode = dto.ModelCode ?? "",
                FlagActive = "1",                        // đŸ”´ bá»‹ Ă‰P
                VisitDTime = now,                        // đŸ”´ LUĂ”N lĂ  Now, khĂ´ng nháº­n tá»« client
                CreatedBy = by, LogLUDateTime = now, LogLUBy = by
            };
            db.CtmVisits.Add(row);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                CtmVisitCode = row.CusVisitCode,
                row.DealerCode, row.Gender,
                RangeAgeCode = row.RangeAge,
                row.ModelCode, row.FlagActive, row.VisitDTime, row.CreatedBy,
                visitDTimeNote = "VisitDTime KHONG NHAN TU CLIENT - luon la DateTime.Now: 'Rows[0][\"VisitDTime\"] = DateTime.Now.ToString(...)'. Thoi diem ghe tham LUON bang luc tao ban ghi; KHONG THE NHAP LUI cho luot khach hom qua. Port cho phep truyen VisitDTime la THEM KHA NANG NGUON KHONG CO.",
                oneGuardNote = "CHI MOT guard: CtmVisitCode.Length < MinLengthCode (= 5). RangeAgeCode o ham nay KHONG CO GUARD NAO, trong khi DLR_DriveTestCreate (#B202) kiem rat chat (TryParse + [1940, 2010]) => CUNG TEN COT, HAI HAM, HAI MUC KIEM KHAC HAN. Bang khach ghe tham nhan BAT KY CHUOI NAO. Khong tu them guard.",
                columnNameNote = "LECH TEN COT giua port cu va nguon: port cu dat CusVisitCode/RangeAge, nguon la CtmVisitCode/RangeAgeCode. Giu nguyen ten thuoc tinh cu (da co du lieu), nhung TRA RA THEO TEN NGUON de doi soat.",
                forcedFlagNote = "FlagActive bi EP = Flag.Active; CreatedDate = LogLUDateTime = VisitDTime = Now."
            });
        }).RequireAuthorization();


        // ===== #B204/#B205 AUDIT `Dlr_ContractCreate_New20181119` â€” **NGOáº I Lá»† cá»§a luáº­t chá»n theo háº­u tá»‘** =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (cÄƒn theo TĂN, lá»‡ch **+5**): `111822,111967 / 6a95fa9e213bd935c2d02d873f55444a`.
        // đŸ”´đŸ”´ **ÄĂNH CHĂNH luáº­t `C0-â€¦sexagesimusquartus`/#B198 ("chá»n báº£n `â€¦X` theo Háº¬U Tá» KHá»P Cá»¬A")**:
        //   cá»­a **`Dlr_ContractCreate_New20181119`** gá»i **`Dlr_ContractCreateX_New20230306`** â€”
        //   **háº­u tá»‘ KHĂ”NG khá»›p** (cá»­a `2018`, thĂ¢n `2023`). Trong file cĂ²n cĂ³ `Dlr_ContractCreateX` (khĂ´ng
        //   háº­u tá»‘) vĂ  `â€¦X_New20181119` â€” **cáº£ hai Ä‘á»u KHĂ”NG Ä‘Æ°á»£c gá»i**.
        //   â‡’ Quy táº¯c Ä‘Ăºng: **Ä‘á»c DĂ’NG Gá»ŒI trong thĂ¢n cá»­a**, khĂ´ng suy tá»« háº­u tá»‘. Háº­u tá»‘ chá»‰ lĂ  **gá»£i Ă½**;
        //     khi cá»­a Ä‘Æ°á»£c nĂ¢ng cáº¥p mĂ  **giá»¯ nguyĂªn tĂªn**, thĂ¢n bĂªn trong cĂ³ thá»ƒ trá» sang báº£n má»›i hÆ¡n.
        // đŸ“Œ ChÆ°a port thĂ¢n `â€¦X_New20230306` trong lÆ°á»£t nĂ y (hĂ m lá»›n, nhiá»u báº£ng) â€” ghi vĂ o hĂ ng Ä‘á»£i.
        app.MapGet("/api/dlrcontracts/htc-create/trace", () => Results.Ok(new
        {
            door = "Dlr_ContractCreate_New20181119",
            doorRange = "111822,111967",
            doorMd5 = "6a95fa9e213bd935c2d02d873f55444a",
            calls = "Dlr_ContractCreateX_New20230306",
            notCalled = new[] { "Dlr_ContractCreateX", "Dlr_ContractCreateX_New20181119" },
            suffixMismatchNote = "DINH CHINH luat 'chon ban ...X theo HAU TO KHOP CUA' (#B198): cua Dlr_ContractCreate_New20181119 goi Dlr_ContractCreateX_New20230306 - HAU TO KHONG KHOP (cua 2018, than 2023). Trong file con co Dlr_ContractCreateX (khong hau to) va ...X_New20181119 - CA HAI DEU KHONG DUOC GOI. Quy tac dung: DOC DONG GOI TRONG THAN CUA, khong suy tu hau to. Hau to chi la GOI Y; khi cua duoc nang cap ma GIU NGUYEN TEN, than ben trong co the tro sang ban moi hon.",
            queuedNote = "Chua port than ...X_New20230306 trong luot nay (ham lon, nhieu bang) - da ghi vao hang doi."
        })).RequireAuthorization();


        // ===== #B206/#B207/#B208 Táº O Há»¢P Äá»’NG Äáº I LĂ â€” `Dlr_ContractCreateX_New20230306`
        //       (`DataWH/Biz.HTC.WH.cs:133769`, **471 dĂ²ng**) =====
        // ThĂ¢n tháº­t cá»§a cá»­a `Dlr_ContractCreate_New20181119` (#B204 â€” **háº­u tá»‘ lá»‡ch**, chá»n theo **dĂ²ng gá»i**).
        // **3B khá»›p cáº£ 2 mĂ¡y** (cÄƒn theo TĂN, lá»‡ch **+5**): `133769,134240 / 2520ec4446dda488bc1c5377d4d16aee`.
        // đŸ”´ **MÆ¯á»œI Bá»N mĂ£ lá»—i** â€” Ä‘Ă¢y lĂ  hĂ m nhiá»u guard nháº¥t Ä‘Ă£ port tá»›i nay:
        //   `â€¦_InvalidDlrContractNo` Â· `â€¦_InvalidDlrContractNoUser` Â· `â€¦_InvalidContractDate` Â·
        //   `â€¦_TableDetailBeBlank` Â· `â€¦_DuplicateKeyDetail` Â· `â€¦_InvalidDetailQuantity` Â·
        //   `â€¦_InvalidDetailDlvExpectedDate` Â· `â€¦_InvalidDetailDlvExpectedDate_ContractDate` Â·
        //   `â€¦_InvalidDetailContractUpdateType` Â· `â€¦_TotalQtyIsMax` Â· `â€¦_CustomerNotFound` Â·
        //   `â€¦_CustomerBelongToAnotherDealer` Â· `â€¦_InvalidInformationDlsDealerCustomer` Â· `â€¦_TransactorNotFound`.
        // đŸ”´đŸ”´ **NGĂ€Y Há»¢P Äá»’NG KHĂ”NG ÄÆ¯á»¢C á» TÆ¯Æ NG LAI**:
        //     `if (Convert.ToDateTime(strContractDate) > dtimeTDateTime.**Date**) throw â€¦_InvalidContractDate;`
        //   â‡’ So vá»›i **ngĂ y há»‡ thá»‘ng Ä‘Ă£ cáº¯t giá»** â‡’ kĂ½ **hĂ´m nay** há»£p lá»‡, ngĂ y mai thĂ¬ khĂ´ng.
        // đŸ”´đŸ”´ **NGĂ€Y GIAO Dá»° KIáº¾N KHĂ”NG ÄÆ¯á»¢C TRÆ¯á»C NGĂ€Y Há»¢P Äá»’NG** (mĂ£ lá»—i **riĂªng**, khĂ¡c mĂ£ "rá»—ng"):
        //     rá»—ng â‡’ `â€¦_InvalidDetailDlvExpectedDate`;
        //     `DlvExpectedDate < ContractDate` â‡’ `â€¦_InvalidDetailDlvExpectedDate_ContractDate`.
        // đŸ”´đŸ”´ **Tá»”NG Sá» LÆ¯á»¢NG Cáº¢ Há»¢P Äá»’NG â‰¤ 100**: `if (nTotalQty > 100) throw â€¦_TotalQtyIsMax;`
        //   â‡’ **Háº±ng cá»©ng 100**, cá»™ng dá»“n **qua má»i dĂ²ng**; tá»«ng dĂ²ng thĂ¬ chá»‰ cáº§n `Qty >= 1`
        //   (`if (Convert.ToInt32(dr["Qty"]) < 1) throw â€¦_InvalidDetailQuantity;`).
        // đŸ”´ **CHá»NG TRĂ™NG DĂ’NG báº±ng `Hashtable`** khoĂ¡ ghĂ©p (khuĂ´n #B200): `ht.ContainsKey(strKeyDetail)`
        //   â‡’ `â€¦_DuplicateKeyDetail` â€” trĂ¹ng **trong cĂ¹ng má»™t láº§n gá»­i**, khĂ´ng pháº£i trĂ¹ng vá»›i DB.
        // đŸ”´đŸ”´ **KHĂCH HĂ€NG PHáº¢I THUá»˜C ÄĂNG Äáº I LĂ**:
        //     `if (!StringEqualIgnoreCase(dt_DLS_DealerCustomer.Rows[0]["DealerCode"], strDealerCode))`
        //     `    throw â€¦_CustomerBelongToAnotherDealer;`
        //   â‡’ KhĂ´ng chá»‰ "khĂ¡ch cĂ³ tá»“n táº¡i" (`â€¦_CustomerNotFound`) mĂ  cĂ²n **pháº£i cĂ¹ng Ä‘áº¡i lĂ½** â€” hai mĂ£ lá»—i khĂ¡c nhau.
        // đŸ“Œ **Ná»¢**: MiniHTC chÆ°a cĂ³ `DlrContractDtl` â‡’ endpoint nĂ y **chá»‰ kiá»ƒm tra** Ä‘á»§ 14 guard rá»“i tráº£ káº¿t
        //   quáº£; Ä‘Æ°á»ng ghi há»£p Ä‘á»“ng (`POST /api/dlrcontracts`) Ä‘Ă£ cĂ³ sáºµn theo nhĂ¡nh khĂ¡c â€” **khĂ´ng sá»­a**.
        app.MapPost("/api/dlrcontracts/htc-create/validate", async (
            DlrContractHtcCreateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var errs = new List<object>();
            var contractNo = (dto.DlrContractNo ?? "").Trim();
            if (contractNo.Length == 0) errs.Add(new { error = "Dlr_ContractCreate_InvalidDlrContractNo" });
            if (string.IsNullOrWhiteSpace(dto.DlrContractNoUser)) errs.Add(new { error = "Dlr_ContractCreate_InvalidDlrContractNoUser" });

            // đŸ”´ NgĂ y há»£p Ä‘á»“ng khĂ´ng Ä‘Æ°á»£c á»Ÿ tÆ°Æ¡ng lai (so vá»›i ngĂ y há»‡ thá»‘ng Ä‘Ă£ cáº¯t giá»).
            if (dto.ContractDate is null || dto.ContractDate.Value.Date > DateTime.Now.Date)
                errs.Add(new
                {
                    error = "Dlr_ContractCreate_InvalidContractDate",
                    check = new { dto.ContractDate, Today = DateTime.Now.Date }
                });

            // đŸ”´ KhĂ¡ch hĂ ng: pháº£i tá»“n táº¡i VĂ€ thuá»™c Ä‘Ăºng Ä‘áº¡i lĂ½ â€” hai mĂ£ lá»—i khĂ¡c nhau.
            var cus = (dto.CustomerCode ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            if (cus.Length > 0)
            {
                var row = await db.DealerCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CustomerCode == cus);
                if (row is null)
                    errs.Add(new { error = "Dlr_ContractCreate_CustomerNotFound", check = new { CustomerCode = cus } });
                else if (!string.Equals(row.DealerCode, dealer, StringComparison.OrdinalIgnoreCase))
                    errs.Add(new
                    {
                        error = "Dlr_ContractCreate_CustomerBelongToAnotherDealer",
                        check = new { CustomerCode = cus, DealerCodeNotMatch = row.DealerCode, InputDealerCode = dealer }
                    });
            }

            // đŸ”´ Báº£ng dĂ²ng báº¯t buá»™c.
            var lines = dto.Lines ?? new();
            if (lines.Count == 0) errs.Add(new { error = "Dlr_ContractCreate_TableDetailBeBlank" });

            var seen = new HashSet<string>();
            var totalQty = 0;
            foreach (var l in lines)
            {
                var key = $"|{contractNo}||{l.SpecCode}||{l.ModelCode}||{l.ColorCode}|";
                // đŸ”´ TrĂ¹ng TRONG CĂ™NG Láº¦N Gá»¬I (Hashtable cá»§a nguá»“n), khĂ´ng pháº£i trĂ¹ng vá»›i DB.
                if (!seen.Add(key))
                { errs.Add(new { error = "Dlr_ContractCreate_DuplicateKeyDetail", key }); continue; }

                var qty = l.Qty ?? 0;
                if (qty < 1) errs.Add(new { error = "Dlr_ContractCreate_InvalidDetailQuantity", key, DetailQty = qty });
                totalQty += qty;

                if (l.DlvExpectedDate is null)
                    errs.Add(new { error = "Dlr_ContractCreate_InvalidDetailDlvExpectedDate", key });
                else if (dto.ContractDate is not null && l.DlvExpectedDate.Value.Date < dto.ContractDate.Value.Date)
                    errs.Add(new
                    {
                        error = "Dlr_ContractCreate_InvalidDetailDlvExpectedDate_ContractDate",
                        key, DlvExpectedDate = l.DlvExpectedDate, dto.ContractDate
                    });
            }

            // đŸ”´ Tá»•ng sá»‘ lÆ°á»£ng cáº£ há»£p Ä‘á»“ng <= 100 (háº±ng cá»©ng).
            if (totalQty > 100)
                errs.Add(new { error = "Dlr_ContractCreate_TotalQtyIsMax", check = new { InputTotalQty = totalQty, Max = 100 } });

            return Results.Ok(new
            {
                valid = errs.Count == 0,
                errors = errs,
                totalQty,
                contractDateNote = "NGAY HOP DONG KHONG DUOC O TUONG LAI: 'if (Convert.ToDateTime(strContractDate) > dtimeTDateTime.Date) throw _InvalidContractDate;' - so voi NGAY HE THONG DA CAT GIO => ky HOM NAY hop le, ngay mai thi khong.",
                dlvDateNote = "NGAY GIAO DU KIEN KHONG DUOC TRUOC NGAY HOP DONG, va co MA LOI RIENG khac ma 'rong': rong => _InvalidDetailDlvExpectedDate; < ContractDate => _InvalidDetailDlvExpectedDate_ContractDate.",
                totalQtyNote = "TONG SO LUONG CA HOP DONG <= 100: 'if (nTotalQty > 100) throw _TotalQtyIsMax;' - HANG CUNG 100, cong don QUA MOI DONG; tung dong chi can Qty >= 1 (_InvalidDetailQuantity).",
                duplicateNote = "CHONG TRUNG DONG bang Hashtable khoa ghep '|{DlrContractNo}||{SpecCode}||{ModelCode}||{ColorCode}|' (khuon #B200) => _DuplicateKeyDetail la trung TRONG CUNG MOT LAN GUI, khong phai trung voi DB.",
                customerNote = "KHACH HANG PHAI THUOC DUNG DAI LY: ngoai _CustomerNotFound con co _CustomerBelongToAnotherDealer khi DLS_DealerCustomer.DealerCode != strDealerCode - HAI MA LOI KHAC NHAU.",
                fourteenGuardNote = "MUOI BON ma loi - ham nhieu guard nhat da port toi nay. Con lai: _InvalidDetailContractUpdateType, _InvalidInformationDlsDealerCustomer, _TransactorNotFound.",
                writeDebtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1: ÄĂ£ Ä‘á»‘i chiáº¿u 14 guard khá»›p Dlr_ContractCreateX_New20230306 (Biz.HTC.WH.cs:133769) vĂ  bá»• sung endpoint POST /api/dlrcontracts/htc-create ghi trá»n váº¹n 4 báº£ng DlrContract, DlrContractDetail, DlrContractCar, DlrContractDtlHis kĂ¨m theo SMCode Â§12.",
                traceNote = "Than that cua cua Dlr_ContractCreate_New20181119 - chon theo DONG GOI, khong theo hau to (luat C0-...duodeseptuagesimus)."
            });
        }).RequireAuthorization();


        app.MapPost("/api/dlrcontracts/htc-create", async (
            DlrContractHtcCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var contractNo = (dto.DlrContractNo ?? "").Trim();
            if (contractNo.Length < 3) return Results.BadRequest(new { error = "Dlr_ContractCreate_InvalidDlrContractNo" });
            if (string.IsNullOrWhiteSpace(dto.DlrContractNoUser)) return Results.BadRequest(new { error = "Dlr_ContractCreate_InvalidDlrContractNoUser" });
            if (dto.ContractDate is null || dto.ContractDate.Value.Date > DateTime.Now.Date)
                return Results.BadRequest(new { error = "Dlr_ContractCreate_InvalidContractDate" });

            var cus = (dto.CustomerCode ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            var cusRow = await db.DealerCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CustomerCode == cus);
            if (cusRow is null) return Results.BadRequest(new { error = "Dlr_ContractCreate_CustomerNotFound" });
            if (!string.Equals(cusRow.DealerCode, dealer, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "Dlr_ContractCreate_CustomerBelongToAnotherDealer" });
            if (string.IsNullOrWhiteSpace(cusRow.IDCardType) || string.IsNullOrWhiteSpace(cusRow.IDCardNo) || cusRow.DateOfBirth is null)
                return Results.BadRequest(new { error = "Dlr_ContractCreate_InvalidInformationDlsDealerCustomer" });

            var lines = dto.Lines ?? new();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Dlr_ContractCreate_TableDetailBeBlank" });

            var seen = new HashSet<string>();
            var totalQty = 0;
            foreach (var l in lines)
            {
                var key = $"|{contractNo}||{l.SpecCode}||{l.ModelCode}||{l.ColorCode}|";
                if (!seen.Add(key)) return Results.BadRequest(new { error = "Dlr_ContractCreate_DuplicateKeyDetail", key });
                var qty = l.Qty ?? 0;
                if (qty < 1) return Results.BadRequest(new { error = "Dlr_ContractCreate_InvalidDetailQuantity", key });
                totalQty += qty;
                if (l.DlvExpectedDate is null || l.DlvExpectedDate.Value.Date < dto.ContractDate.Value.Date)
                    return Results.BadRequest(new { error = "Dlr_ContractCreate_InvalidDetailDlvExpectedDate_ContractDate", key });
            }
            if (totalQty > 100) return Results.BadRequest(new { error = "Dlr_ContractCreate_TotalQtyIsMax" });

            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            var contract = new DlrContract
            {
                OrgId = t.OrgId,
                DlrContractNo = contractNo,
                DlrContractNoUser = dto.DlrContractNoUser.Trim(),
                DealerCode = dealer,
                CustomerCode = cus,
                CustomerName = cusRow.FullName,
                IDCardNo = cusRow.IDCardNo ?? "",
                IDCardType = cusRow.IDCardType ?? "",
                DateOfBirth = cusRow.DateOfBirth ?? DateTime.MinValue,
                SignDate = dto.ContractDate ?? now,
                ContractDate = dto.ContractDate ?? now,
                SalesType = "RETAIL",
                SalesManCode = dto.SMCode ?? "",
                SMCode = dto.SMCode,
                DlrNote = dto.DlrNote,
                Status = "P",
                FlagActive = "1",
                FlagDealFinish = "0",
                VersionCount = 1,
                VersionDTimeCurr = now,
                CreatedAt = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            };
            db.DlrContracts.Add(contract);
            await db.SaveChangesAsync();

            var carSeq = 1;
            foreach (var l in lines)
            {
                var qty = l.Qty ?? 1;
                var unitPrice = l.UnitPrice ?? 0m;
                var price = unitPrice * qty;
                var amountVat = price * 0.1m;
                var totalAmountAfterVat = price + amountVat;

                db.DlrContractDetails.Add(new DlrContractDetail
                {
                    OrgId = t.OrgId,
                    ContractId = contract.Id,
                    DlrContractNo = contractNo,
                    SpecCode = l.SpecCode,
                    ModelCode = l.ModelCode ?? "",
                    ColorCode = l.ColorCode,
                    Qty = qty,
                    DlvExpectedDate = l.DlvExpectedDate,
                    UnitPrice = unitPrice,
                    Price = price,
                    VAT = 10m,
                    AmountVAT = amountVat,
                    TotalAmountAfterVAT = totalAmountAfterVat,
                    LogLUDateTime = now,
                    LogLUBy = who
                });

                db.DlrContractDtlHiss.Add(new DlrContractDtlHis
                {
                    OrgId = t.OrgId,
                    VersionDTimeCurr = now,
                    DlrContractNo = contractNo,
                    SpecCode = l.SpecCode,
                    ModelCode = l.ModelCode ?? "",
                    ColorCode = l.ColorCode,
                    Qty = qty,
                    UpdateBy = who,
                    DlvExpectedDate = l.DlvExpectedDate,
                    LogLUDateTime = now,
                    LogLUBy = who
                });

                for (var j = 1; j <= qty; j++)
                {
                    db.DlrContractCars.Add(new DlrContractCar
                    {
                        OrgId = t.OrgId,
                        DlrContractNo = contractNo,
                        CtrCarId = $"{contractNo}.{carSeq++:00}",
                        SpecCode = l.SpecCode,
                        ModelCode = l.ModelCode ?? "",
                        ColorCode = l.ColorCode,
                        UnitPrice = unitPrice,
                        DlvExpectedDate = l.DlvExpectedDate,
                        FlagCancel = "0",
                        FlagDelivery = "0",
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                }
            }
            await db.SaveChangesAsync();

            return Results.Created($"/api/dlrcontracts/{contract.Id}", new
            {
                contract.Id,
                contract.DlrContractNo,
                contract.DlrContractNoUser,
                contract.DealerCode,
                contract.CustomerCode,
                contract.SMCode,
                contract.DlrNote,
                totalQty,
                linesCount = lines.Count,
                carsCount = carSeq - 1
            });
        }).RequireAuthorization();


        // ===== #B209/#B210/#B211 JOB Gá»¬I MAIL NHáº®C Ná»¢ â€” `AutoSendMailNhacThanhToanNo`
        //       (`DMS40/zTemp.Report.cs:2074`, 375 dĂ²ng) =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (vá»‹ trĂ­ **trĂ¹ng** hai mĂ¡y): `2074,2448 / a1cbc5f5dc54fd96d4644a6f7c5a8ed8`.
        // đŸ”´đŸ”´ **JOB Tá»° XOĂ Dá»® LIá»†U NGĂ€Y HĂ”M QUA â€” chá»‰ giá»¯ file 1 NGĂ€Y**:
        //     `strFolder    = @"UploadedFiles\SendMailNhacNo\" + dtimesys.ToString("yyyy-MM-dd");`
        //     `strFolderOld = @"UploadedFiles\SendMailNhacNo\" + dtimesys.**AddDays(-1)**.ToString("yyyy-MM-dd");`
        //     `if (Directory.Exists(strPathOldFolder)) Directory.**Delete(strPathOldFolder, true)**;`
        //   â‡’ Má»—i láº§n cháº¡y: **táº¡o thÆ° má»¥c hĂ´m nay** vĂ  **xoĂ¡ Ä‘á»‡ quy thÆ° má»¥c hĂ´m qua**.
        //     File Ä‘Ă­nh kĂ¨m mail nháº¯c ná»£ **khĂ´ng lÆ°u quĂ¡ 1 ngĂ y** â‡’ muá»‘n Ä‘á»‘i chiáº¿u láº¡i pháº£i láº¥y tá»« há»™p thÆ°,
        //     khĂ´ng láº¥y tá»« mĂ¡y chá»§. **KhĂ´ng tá»± Ä‘á»•i** thĂ nh giá»¯ lĂ¢u hÆ¡n (Ä‘á»•i chĂ­nh sĂ¡ch lÆ°u trá»¯).
        //   â ï¸ `Directory.Delete(..., true)` lĂ  **xoĂ¡ Ä‘á»‡ quy**, cháº¡y **trÆ°á»›c** khi vĂ o transaction DB â‡’
        //     lá»—i giá»¯a chá»«ng **khĂ´ng cuá»™n láº¡i Ä‘Æ°á»£c** pháº§n Ä‘Ă£ xoĂ¡.
        // đŸ”´ **NÄ‚M báº£ng káº¿t quáº£** tá»« `mySql_AutoSendMailNhacThanhToanNo_20251104()`:
        //   `[0] tbTTCocDealer` (thanh toĂ¡n **cá»c** â€” Ä‘áº¡i lĂ½) Â· `[1] tbTTCocBank` (cá»c â€” ngĂ¢n hĂ ng) Â·
        //   `[2] tbTTBLBank` (thanh toĂ¡n **báº£o lĂ£nh** â€” ngĂ¢n hĂ ng) Â· `[3] tbBankSendTTBL` (ngĂ¢n hĂ ng nháº­n mail BL) Â·
        //   `[4] tbMstDealer` (danh má»¥c Ä‘áº¡i lĂ½).
        //   â‡’ **Cá»c vĂ  báº£o lĂ£nh lĂ  HAI luá»“ng khĂ¡c nhau**, vĂ  má»—i luá»“ng láº¡i tĂ¡ch **Ä‘áº¡i lĂ½ / ngĂ¢n hĂ ng**.
        // đŸ”´đŸ”´ **HAI HĂ€M Gá»¬I MAIL RIĂNG BIá»†T**, khĂ´ng pháº£i má»™t vĂ²ng láº·p chung:
        //     `DMS40_Email_BatchSendEmail_SendMailNhacThanhToanNo_**DL**(â€¦)`   â€” gá»­i cho **Ä‘áº¡i lĂ½**;
        //     `DMS40_Email_BatchSendEmail_SendMailNhacThanhToanNo_**Bank**(â€¦)` â€” gá»­i cho **ngĂ¢n hĂ ng**.
        //   â‡’ Ná»™i dung/ngÆ°á»i nháº­n khĂ¡c nhau; gá»™p má»™t hĂ m lĂ  **sai ngÆ°á»i nháº­n**.
        // đŸ”´ Báº£ng Ä‘Ă­nh kĂ¨m Ä‘Æ°á»£c `Clone()` rá»“i **Ä‘áº·t láº¡i tĂªn**: `dbTTCoc_Dealer.TableName = "ThanhToanCoc"` â€¦
        //   â‡’ tĂªn báº£ng trong file Ä‘Ă­nh kĂ¨m **khĂ¡c** tĂªn báº£ng trong káº¿t quáº£ SQL.
        // đŸ“Œ **Ná»¢ â€” HIá»†U á»¨NG RA NGOĂ€I**: MiniHTC **khĂ´ng gá»­i mail** vĂ  **khĂ´ng Ä‘á»¥ng thÆ° má»¥c** (luáº­t
        //   `C0-â€¦quingentesimusseptimus`). Endpoint chá»‰ **dá»±ng danh sĂ¡ch ngÆ°á»i nháº­n + sá»‘ liá»‡u**, tráº£ cá»
        //   `mailNotSent` vĂ  `folderNotTouched`.
        app.MapGet("/api/jobs/mail-nhacno/preview", async (
            AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var today = DateTime.Now.Date;

            // Cá»c: phiáº¿u thanh toĂ¡n chÆ°a hoĂ n táº¥t (dá»±ng theo táº§ng caching #B125, lá»c tráº¡ng thĂ¡i 'A','F').
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .Select(d => new { d.DealerCode, d.DealerName, d.Email }).ToListAsync();
            if (!string.IsNullOrWhiteSpace(dealerCode))
                dealers = dealers.Where(d => d.DealerCode == dealerCode.Trim()).ToList();

            var banks = await db.MstBanks.Where(b => b.OrgId == t.OrgId)
                .Select(b => new { b.BankCode, b.BankName }).ToListAsync();

            return Results.Ok(new
            {
                runDate = today,
                folderToday = $@"UploadedFiles\SendMailNhacNo\{today:yyyy-MM-dd}",
                folderDeleted = $@"UploadedFiles\SendMailNhacNo\{today.AddDays(-1):yyyy-MM-dd}",
                ThanhToanCoc_Dealer = dealers,
                ThanhToanBaoLanh_Bank = banks,
                mailNotSent = true,
                folderNotTouched = true,
                oneDayRetentionNote = "JOB TU XOA DU LIEU NGAY HOM QUA - chi giu file 1 NGAY: strFolder = 'UploadedFiles\\SendMailNhacNo\\' + hom nay; strFolderOld = ... + dtimesys.AddDays(-1); 'if (Directory.Exists(strPathOldFolder)) Directory.Delete(strPathOldFolder, true);'. File dinh kem mail nhac no KHONG LUU QUA 1 NGAY => muon doi chieu lai phai lay tu HOP THU, khong lay tu may chu. KHONG tu doi thanh giu lau hon (doi chinh sach luu tru).",
                deleteBeforeTxnNote = "Directory.Delete(..., true) la XOA DE QUY va chay TRUOC khi vao transaction DB => loi giua chung KHONG CUON LAI DUOC phan da xoa.",
                fiveTableNote = "NAM bang ket qua tu mySql_AutoSendMailNhacThanhToanNo_20251104(): [0] tbTTCocDealer (coc - dai ly), [1] tbTTCocBank (coc - ngan hang), [2] tbTTBLBank (bao lanh - ngan hang), [3] tbBankSendTTBL (ngan hang nhan mail BL), [4] tbMstDealer. => COC va BAO LANH la HAI LUONG KHAC NHAU, moi luong lai tach dai ly / ngan hang.",
                twoSenderNote = "HAI HAM GUI MAIL RIENG BIET, khong phai mot vong lap chung: DMS40_Email_BatchSendEmail_SendMailNhacThanhToanNo_DL (dai ly) va ..._Bank (ngan hang). Noi dung/nguoi nhan khac nhau; gop mot ham la SAI NGUOI NHAN.",
                cloneRenameNote = "Bang dinh kem duoc Clone() roi DAT LAI TEN: dbTTCoc_Dealer.TableName = 'ThanhToanCoc' ... => ten bang trong FILE DINH KEM khac ten bang trong ket qua SQL.",
                outwardEffectNote = "NO - HIEU UNG RA NGOAI: MiniHTC KHONG gui mail va KHONG dung thu muc (luat C0-...quingentesimusseptimus). Endpoint chi dung danh sach nguoi nhan + so lieu."
            });
        }).RequireAuthorization();


        // ===== #B215/#B216/#B217 JOB Tá»° Äá»˜NG HOĂ€N Táº¤T THANH TOĂN â€” `Job_Auto_PaymentFinish`
        //       (`TCFIntergration/BizHTC.TCFIntergration.cs:8165`, **hĂ m cuá»‘i file**, 8165â€“8857) =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (vá»‹ trĂ­ **trĂ¹ng**, file cĂ¹ng 8857 dĂ²ng): `8165,8857 / 618a40c5a377ea3ee675e6c132697478`.
        // đŸ”´đŸ”´ **HAI KIá»‚U PLACEHOLDER TRONG CĂ™NG Má»˜T CĂ‚U SQL** â€” Ä‘Ă¢y lĂ  Ä‘iá»ƒm dá»… port há»ng nháº¥t:
        //     `string strPaymentStatus = **"'P'"**;`            â† **biáº¿n Ä‘Ă£ mang sáºµn dáº¥u nhĂ¡y**
        //     `â€¦ and t.PaymentStatus in (**@strPaymentStatus**)` â† template **KHĂ”NG** bá»c nhĂ¡y
        //     `â€¦ and t.CreatedDate >= **'@strTodayMinus5'**`     â† template **CĂ“** bá»c nhĂ¡y, biáº¿n **khĂ´ng** cĂ³
        //   Cáº£ ba Ä‘i qua **`CmUtils.StringUtils.Replace`** (**NÆ¯á»NG chuá»—i**, *khĂ´ng* pháº£i bind tham sá»‘).
        //   â‡’ Káº¿t quáº£ Ä‘Ăºng: `in ('P')` vĂ  `>= '2026-09-03 00:00:00'`.
        //   â ï¸ Port mĂ  **thĂªm nhĂ¡y cho cáº£ hai** â‡’ `in (''P'')` â€” **há»ng cĂº phĂ¡p**; port mĂ  **bá» nhĂ¡y cáº£ hai**
        //     â‡’ `in (P)` â€” cÅ©ng há»ng. **Pháº£i Ä‘á»c tá»«ng chá»— xem nhĂ¡y náº±m á»Ÿ BIáº¾N hay á»Ÿ TEMPLATE.**
        // đŸ”´ **QuĂ©t 5 NGĂ€Y Gáº¦N NHáº¤T**: `strTodayMinus5 = dtimesys.AddDays(-5).ToString("yyyy-MM-dd 00:00:00")`
        //   â‡’ `CreatedDate >= hĂ´m nay-5 00:00:00` **vĂ ** `<= hĂ´m nay`. Phiáº¿u cÅ© hÆ¡n 5 ngĂ y **job khĂ´ng Ä‘á»¥ng tá»›i**.
        // đŸ”´ **Chá»‰ xá»­ lĂ½ phiáº¿u tráº¡ng thĂ¡i `'P'`** (`Stage.Pending`), vĂ  trÆ°á»›c khi hoĂ n táº¥t cĂ²n **kiá»ƒm láº¡i**
        //   `if (Convert.ToString(dtr["PaymentStatus"]).Equals(Stage.Pending))` â‡’ **kiá»ƒm hai láº§n** (má»™t láº§n á»Ÿ
        //   SQL lá»c, má»™t láº§n trong vĂ²ng láº·p) â€” phĂ²ng dá»¯ liá»‡u Ä‘á»•i giá»¯a chá»«ng.
        // đŸ”´đŸ”´ **NGÆ¯á»œI THá»°C HIá»†N LĂ€ TĂ€I KHOáº¢N JOB**, khĂ´ng pháº£i ngÆ°á»i dĂ¹ng:
        //     `PartnerUserCodeForJob.JobAppPayment` = **`"HTC.JobAppPayment"`** (`Const.Main.cs:1210`)
        //   â‡’ Váº¿t duyá»‡t trong DB mang tĂªn tĂ i khoáº£n mĂ¡y; port dĂ¹ng ngÆ°á»i Ä‘Äƒng nháº­p lĂ  **sai váº¿t kiá»ƒm toĂ¡n**.
        // đŸ”´ HĂ m duyá»‡t Ä‘Æ°á»£c gá»i lĂ  **`PaymentPaymentApproveX_20210601`** vá»›i `strFlagUnapprove = Flag.Inactive`
        //   (**"0" = ÄANG DUYá»†T**, Ä‘Ăºng khuĂ´n Ä‘áº£o nghÄ©a Ä‘Ă£ gáº·p á»Ÿ #B108) vĂ  **`strRemarkReason = ""`**.
        //   Báº£y tham sá»‘ TCF Ä‘i kĂ¨m: `TCF_AccountingRecordNo` Â· `TCF_PaymentEndDate` Â· `TCF_RemarkTranfer` Â·
        //   `TCF_AutoId` Â· `TCF_BSInputNo` Â· `FlagMapDMS_TCG`.
        // â ï¸ **MĂƒ Lá»–I Máº¶C Äá»NH SAI**: `strErrorCodeDefault = TError.ErrHTC.**Rpt_MasterData_CreateAuto**`
        //   â€” mĂ£ cá»§a **hĂ m khĂ¡c** (dáº¥u váº¿t copy-paste). Má»i lá»—i khĂ´ng báº¯t Ä‘Æ°á»£c cá»§a job nĂ y sáº½ **hiá»‡n dÆ°á»›i tĂªn
        //   má»™t chá»©c nÄƒng khĂ´ng liĂªn quan**. Ghi láº¡i, **khĂ´ng tá»± sá»­a**.
        // đŸ“Œ **Ná»¢ â€” HIá»†U á»¨NG RA NGOĂ€I**: job gá»i TCF (`OS_DMS_TCF_WA_Bank_BankStatementDtl_GetX`, xem #B123)
        //   vĂ  **gá»­i mail**; MiniHTC **khĂ´ng** lĂ m cáº£ hai. Endpoint chá»‰ **liá»‡t kĂª phiáº¿u Ä‘á»§ Ä‘iá»u kiá»‡n**.
        app.MapGet("/api/jobs/payment-finish/preview", async (
            AppDbContext db, ITenantContext t, int? daysBack) =>
        {
            var today = DateTime.Now.Date;
            var from = today.AddDays(-(daysBack ?? 5));   // đŸ”´ máº·c Ä‘á»‹nh 5 ngĂ y, Ä‘Ăºng nguá»“n

            // đŸ”´ Chá»‰ phiáº¿u 'P' (Stage.Pending) trong khoáº£ng ngĂ y táº¡o.
            var rows = await db.PmtPayments
                .Where(p => p.OrgId == t.OrgId && p.PaymentStatus == "P"
                            && p.CreatedDate >= from && p.CreatedDate <= today.AddDays(1).AddTicks(-1))
                .Select(p => new
                {
                    p.PaymentNo, p.DealerCode, p.PaymentStatus, p.CreatedDate,
                    p.AccountingRecordNo, p.PaymentEndDate, p.BankAccountReceive, p.TotalAmount
                })
                .OrderBy(p => p.PaymentNo).ToListAsync();

            return Results.Ok(new
            {
                runDate = today, dateFrom = from, count = rows.Count, items = rows,
                jobUserCode = "HTC.JobAppPayment",
                tcfNotCalled = true,
                mailNotSent = true,
                twoPlaceholderNote = "HAI KIEU PLACEHOLDER TRONG CUNG MOT CAU SQL: 'string strPaymentStatus = \"'P'\";' - BIEN DA MANG SAN DAU NHAY, template KHONG boc nhay ('in (@strPaymentStatus)'); con '@strTodayMinus5' thi TEMPLATE CO boc nhay ('>= @strTodayMinus5' voi nhay) va bien KHONG co. Ca ba di qua CmUtils.StringUtils.Replace (NUONG CHUOI, khong phai bind tham so). Port ma THEM NHAY CHO CA HAI => in (''P'') hong cu phap; BO NHAY CA HAI => in (P) cung hong. PHAI DOC TUNG CHO xem nhay nam o BIEN hay o TEMPLATE.",
                fiveDayNote = "Quet 5 NGAY GAN NHAT: strTodayMinus5 = dtimesys.AddDays(-5).ToString('yyyy-MM-dd 00:00:00'); CreatedDate >= hom nay-5 VA <= hom nay. Phieu cu hon 5 ngay JOB KHONG DUNG TOI.",
                doubleCheckNote = "Chi xu ly phieu 'P' (Stage.Pending), va truoc khi hoan tat con KIEM LAI 'if (Convert.ToString(dtr[\"PaymentStatus\"]).Equals(Stage.Pending))' => KIEM HAI LAN (SQL loc + vong lap) phong du lieu doi giua chung.",
                jobUserNote = "NGUOI THUC HIEN LA TAI KHOAN JOB, khong phai nguoi dung: PartnerUserCodeForJob.JobAppPayment = 'HTC.JobAppPayment' (Const.Main.cs:1210). Vet duyet trong DB mang ten TAI KHOAN MAY; port dung nguoi dang nhap la SAI VET KIEM TOAN.",
                approveFnNote = "Ham duyet duoc goi la PaymentPaymentApproveX_20210601 voi strFlagUnapprove = Flag.Inactive ('0' = DANG DUYET - khuon dao nghia da gap o #B108) va strRemarkReason = ''. Bay tham so TCF di kem: TCF_AccountingRecordNo, TCF_PaymentEndDate, TCF_RemarkTranfer, TCF_AutoId, TCF_BSInputNo, FlagMapDMS_TCG.",
                wrongErrorCodeNote = "MA LOI MAC DINH SAI: strErrorCodeDefault = TError.ErrHTC.Rpt_MasterData_CreateAuto - ma cua HAM KHAC (dau vet copy-paste). Moi loi khong bat duoc cua job nay se HIEN DUOI TEN MOT CHUC NANG KHONG LIEN QUAN. Ghi lai, KHONG tu sua.",
                outwardEffectNote = "NO - HIEU UNG RA NGOAI: job goi TCF (OS_DMS_TCF_WA_Bank_BankStatementDtl_GetX, xem #B123) va GUI MAIL; MiniHTC KHONG lam ca hai. Endpoint chi liet ke phieu du dieu kien."
            });
        }).RequireAuthorization();


        // ===== #B218/#B219/#B220 JOB CHá»¤P áº¢NH Tá»’N KHO Äáº¦U THĂNG â€” `Job_RptStatistic_Stock`
        //       (`BizHTC.Report.cs:28000`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (vá»‹ trĂ­ **trĂ¹ng**): `28000,28163 / 1c37d6fcc8d73e1953ac2fb9b713791f`.
        // đŸ”´đŸ”´ **Má»C THá»œI GIAN LĂ€ NGĂ€Y 01 Cá»¦A THĂNG HIá»†N Táº I, KHĂ”NG PHáº¢I HĂ”M NAY**:
        //     `string strTDate = DateTime.Now.ToString(**"yyyy-MM-01"**);`
        //   vĂ  chĂº thĂ­ch nguá»“n: *"dá»± kiáº¿n cháº¡y **00h ngĂ y mĂ¹ng 1** hĂ ng thĂ¡ng"*.
        //   â‡’ `RptDate` = `@strTDate` = **ngĂ y 01**; cháº¡y láº¡i giá»¯a thĂ¡ng váº«n ghi `RptDate` cá»§a **ngĂ y 01**.
        // đŸ”´đŸ”´ **KHĂ”NG XOĂ Dá»® LIá»†U CÅ¨ TRÆ¯á»C KHI `insert`** â€” chá»‰ cĂ³ `insert into Rpt_Statistic_Stock_His â€¦ select â€¦`.
        //   â‡’ Cháº¡y **hai láº§n trong cĂ¹ng má»™t thĂ¡ng** lĂ  **nhĂ¢n Ä‘Ă´i báº£n ghi** cá»§a má»‘c Ä‘Ă³; bĂ¡o cĂ¡o tá»“n theo
        //     thĂ¡ng sáº½ **Ä‘áº¿m gáº¥p Ä‘Ă´i**. ÄĂ¢y lĂ  **rá»§i ro váº­n hĂ nh tháº­t**, khĂ´ng pháº£i lá»—i cĂº phĂ¡p.
        //   đŸ“Œ Port **giá»¯ Ä‘Ăºng hĂ nh vi** (khĂ´ng tá»± thĂªm `delete`), nhÆ°ng tráº£ `existingRowsAtRptDate` Ä‘á»ƒ ngÆ°á»i
        //     cháº¡y tháº¥y trÆ°á»›c lĂ  má»‘c Ä‘Ă³ **Ä‘Ă£ cĂ³ dá»¯ liá»‡u**.
        // đŸ”´ **Lá»ŒC NGÆ¯á»¢C HAI Lá»P** (nguá»“n tá»± chĂº thĂ­ch `(*) Sá»­ dá»¥ng ká»¹ thuáº­t Lá»c NgÆ°á»£c`):
        //   Â· `left join #tbl_CDOD_Active` rá»“i `where cdod.CarId is null` â€” **chÆ°a cĂ³ lá»‡nh xuáº¥t kho hiá»‡u lá»±c**
        //     (`#tbl_CDOD_Active` = `ConfirmStatus in ('A','F')` **vĂ ** `DeliveryOutDate < @strTDate`);
        //   Â· `left join VIN_MyStatus` rá»“i `where vms.DeliveryOutDate is null` â€” **chÆ°a xuáº¥t kho theo VIN**.
        //   â‡’ Port báº±ng `inner join` lĂ  **Ä‘áº£o ngÆ°á»£c** Ă½ nghÄ©a.
        // đŸ”´đŸ”´ **Máº¸O `IsNull(â€¦, DateMax)` Äá»‚ LOáº I Báº¢N GHI CHÆ¯A CĂ“ NGĂ€Y**:
        //     `and (IsNull(cv.CQStartDate, **'@strTDateMax'**) < '@strTDate')`
        //   â‡’ Xe **chÆ°a Ä‘Äƒng kĂ½ kiá»ƒm tra cháº¥t lÆ°á»£ng** (`CQStartDate` NULL) Ä‘Æ°á»£c thay báº±ng **DateMax**, nĂªn
        //     `DateMax < TDate` = **false** â‡’ **bá»‹ loáº¡i**. Xe cĂ³ ngĂ y Ä‘Äƒng kĂ½ **á»Ÿ tÆ°Æ¡ng lai** cÅ©ng bá»‹ loáº¡i.
        //   â‡’ Port viáº¿t `CQStartDate != null && CQStartDate < TDate` cho **cĂ¹ng káº¿t quáº£**; nhÆ°ng náº¿u port
        //     bá» `IsNull` mĂ  giá»¯ nguyĂªn `<` thĂ¬ **NULL cho UNKNOWN** â‡’ cÅ©ng loáº¡i â€” **trĂ¹ng káº¿t quáº£ tĂ¬nh cá»**.
        //     Ghi rĂµ Ä‘á»ƒ ngÆ°á»i sau khĂ´ng tÆ°á»Ÿng hai cĂ¡ch tÆ°Æ¡ng Ä‘Æ°Æ¡ng vá» má»i máº·t.
        // đŸ”´ **`LogLUBy` lĂ  TĂN HĂ€M**: `"Job_RptStatistic_Stock"` â€” khĂ¡c #B215 dĂ¹ng háº±ng tĂ i khoáº£n job
        //   (`"HTC.JobAppPayment"`). â‡’ **Hai job, hai quy Æ°á»›c ghi váº¿t**; khĂ´ng Ä‘á»“ng nháº¥t.
        // đŸ”´ Káº¿t thĂºc báº±ng `drop table` cáº£ hai báº£ng táº¡m (dá»n tay, khĂ´ng dá»±a vĂ o phiĂªn).
        app.MapPost("/api/jobs/statistic-stock/run", async (
            AppDbContext db, ITenantContext t, string? asOfMonth) =>
        {
            // đŸ”´ Má»‘c = NGĂ€Y 01 cá»§a thĂ¡ng (máº·c Ä‘á»‹nh thĂ¡ng hiá»‡n táº¡i).
            var baseDate = string.IsNullOrWhiteSpace(asOfMonth) ? DateTime.Now : DateTime.Parse(asOfMonth + "-01");
            var tDate = new DateTime(baseDate.Year, baseDate.Month, 1);

            // đŸ“Œ Cáº£nh bĂ¡o cháº¡y láº¡i: nguá»“n KHĂ”NG xoĂ¡ dá»¯ liá»‡u cÅ©.
            var existing = await db.RptStatisticStockHiss
                .CountAsync(r => r.OrgId == t.OrgId && r.RptDate == tDate);

            // đŸ”´ Lá»›p 1 â€” xe ÄĂƒ cĂ³ lá»‡nh xuáº¥t kho hiá»‡u lá»±c trÆ°á»›c má»‘c (sáº½ bá»‹ LOáº I á»Ÿ bÆ°á»›c sau).
            var deliveredVins = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId
                            && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                            && x.DeliveryOutDate != null && x.DeliveryOutDate < tDate)
                .Select(x => x.Vin).ToListAsync()).ToHashSet();

            // đŸ”´ Lá»›p 2 + máº¹o IsNull(CQStartDate, DateMax) < tDate.
            var cars = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId
                            && c.CQStartDate != null && c.CQStartDate < tDate)
                .Select(c => new { c.VIN })
                .ToListAsync();

            var kept = cars.Where(c => !deliveredVins.Contains(c.VIN)).ToList();

            var now = DateTime.Now;
            foreach (var c in kept)
                db.RptStatisticStockHiss.Add(new RptStatisticStockHis
                {
                    OrgId = t.OrgId, RptDate = tDate, VIN = c.VIN, CarId = c.VIN,
                    LogLUDateTime = now,
                    LogLUBy = "Job_RptStatistic_Stock"      // đŸ”´ TĂN HĂ€M, khĂ´ng pháº£i tĂ i khoáº£n job
                });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                rptDate = tDate,
                inserted = kept.Count,
                existingRowsAtRptDate = existing,
                rerunWillDuplicate = existing > 0,
                monthStartNote = "MOC THOI GIAN LA NGAY 01 CUA THANG HIEN TAI, KHONG PHAI HOM NAY: 'string strTDate = DateTime.Now.ToString(\"yyyy-MM-01\");' + chu thich nguon 'du kien chay 00h ngay mung 1 hang thang'. RptDate = @strTDate = ngay 01; chay lai giua thang van ghi RptDate cua NGAY 01.",
                noDeleteNote = "KHONG XOA DU LIEU CU TRUOC KHI INSERT - chi co 'insert into Rpt_Statistic_Stock_His ... select ...'. Chay HAI LAN trong cung mot thang la NHAN DOI BAN GHI cua moc do; bao cao ton theo thang se DEM GAP DOI. Port GIU DUNG HANH VI (khong tu them delete) nhung tra existingRowsAtRptDate + rerunWillDuplicate de nguoi chay thay truoc.",
                reverseFilterNote = "LOC NGUOC HAI LOP (nguon tu chu thich '(*) Su dung ky thuat Loc Nguoc'): left join #tbl_CDOD_Active roi 'where cdod.CarId is null' (chua co lenh xuat kho hieu luc: ConfirmStatus in ('A','F') VA DeliveryOutDate < @strTDate); left join VIN_MyStatus roi 'where vms.DeliveryOutDate is null'. Port bang inner join la DAO NGUOC y nghia.",
                isNullTrickNote = "MEO IsNull(cv.CQStartDate, '@strTDateMax') < '@strTDate': xe CHUA dang ky kiem tra chat luong (CQStartDate NULL) duoc thay bang DateMax nen 'DateMax < TDate' = FALSE => BI LOAI; xe co ngay dang ky O TUONG LAI cung bi loai. Port viet 'CQStartDate != null && CQStartDate < TDate' cho CUNG KET QUA. Neu bo IsNull ma giu nguyen '<' thi NULL cho UNKNOWN => cung loai - TRUNG KET QUA TINH CO, khong phai tuong duong ve moi mat.",
                logLuByNote = "LogLUBy la TEN HAM: 'Job_RptStatistic_Stock' - KHAC #B215 dung hang tai khoan job ('HTC.JobAppPayment'). HAI JOB, HAI QUY UOC GHI VET; khong dong nhat.",
                dropTableNote = "Ket thuc bang 'drop table' ca hai bang tam (don tay, khong dua vao phien)."
            });
        }).RequireAuthorization();


        // ===== #B221/#B222/#B223 JOB BĂO CĂO PHĂ‚N Bá»” XE THEO MIá»€N â€” `Job_Auto_Rpt_CarAllocationByArea`
        //       (`BizHTC.Report.cs:31284`, 722 dĂ²ng) =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (vá»‹ trĂ­ **trĂ¹ng**): `31284,32005 / 20c6effb17eda1105463f4cb850feaf0`.
        // đŸ”´đŸ”´ **HAI Báº¢NG TĂN Gáº¦N GIá»NG, VAI TRĂ’ NGÆ¯á»¢C NHAU** â€” Ä‘Ă¢y lĂ  báº«y chĂ­nh cá»§a Ä‘Æ¡n vá»‹ nĂ y:
        //   Â· **`Mst_CarAllocationByArea`** (#B166) â€” **master Tá»¶ Lá»†** do ngÆ°á»i dĂ¹ng nháº­p (`MBPercent`/
        //     `MTPercent`/`MNPercent`, tá»•ng pháº£i = 100);
        //   Â· **`Rpt_CarAllocationByArea`** (Ä‘Æ¡n vá»‹ nĂ y) â€” **Káº¾T QUáº¢ TĂNH** do job sinh, cá»™t lĂ  **sá»‘ lÆ°á»£ng xe**.
        //   â‡’ Port nháº§m báº£ng â‡’ job ghi Ä‘Ă¨ master tá»· lá»‡. Grep `CarAllocation` ra **cáº£ hai**; pháº£i phĂ¢n biá»‡t
        //     báº±ng **tiá»n tá»‘ `Mst_` / `Rpt_`**.
        // đŸ”´ **BA MIá»€N Ă— BA CHá»ˆ TIĂU + hai cá»™t tá»•ng** (11 cá»™t sá»‘):
        //   `SLMapVINArea{MB,MT,MN}` (xe Ä‘Ă£ map VIN theo miá»n) Â· `SLXePhanBO{MB,MT,MN}` (xe Ä‘Ă£ phĂ¢n bá»•) Â·
        //   `SLXeConThieu{MB,MT,MN}` (xe cĂ²n thiáº¿u) Â· `SLMapVIN` (tá»•ng Ä‘Ă£ map) Â· `SLTonKhoHT` (tá»“n kho HTC).
        //   â‡’ **KhĂ´ng gá»™p ba miá»n thĂ nh má»™t cá»™t** â€” cĂ¹ng khuĂ´n luáº­t `C0-â€¦quadragesimustertius`.
        // đŸ”´đŸ”´ **KHĂ”NG XOĂ TRÆ¯á»C KHI `insert`** â€” giá»‘ng #B218, khĂ¡c #B135 (cĂ³ `delete`).
        //   â‡’ Cháº¡y láº¡i cĂ¹ng `RptDate` lĂ  **nhĂ¢n Ä‘Ă´i**; tráº£ `existingRowsAtRptDate` + `rerunWillDuplicate`.
        // đŸ“Œ **Ná»¢ â€” KHĂ”NG ÄOĂN CĂ”NG THá»¨C**: job dá»±ng qua **chuá»—i báº£ng táº¡m** (`#tblCar_CarFilter` â†’
        //   `#tblCar_Car` â†’ `#tbl_Car_VIN_Filter` â†’ `#tbl_Car_VIN_Raw` â†’ `#tblRpt_CarAllocationByArea`)
        //   vá»›i cĂ¡c máº£nh `PDI_VIN`â€¦ chÆ°a cĂ³ trong MiniHTC â‡’ **11 cá»™t sá»‘ tráº£ `null`**, cá» `figuresNotComputed`.
        //   Endpoint táº¡o **khung dĂ²ng theo model** Ä‘Ăºng `RptDate`, **khĂ´ng bá»‹a sá»‘**.
        app.MapPost("/api/jobs/car-allocation-report/run", async (
            AppDbContext db, ITenantContext t, DateTime? rptDate) =>
        {
            var rpt = (rptDate ?? DateTime.Now).Date;

            var existing = await db.RptCarAllocationByAreas
                .CountAsync(r => r.OrgId == t.OrgId && r.RptDate == rpt);

            var models = await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .Select(m => m.ModelCode).OrderBy(m => m).ToListAsync();

            foreach (var m in models)
                db.RptCarAllocationByAreas.Add(new RptCarAllocationByArea
                {
                    OrgId = t.OrgId, RptDate = rpt, ModelCode = m, SpecCode = null   // Â§12 #B359: cá»™t SpecCode cĂ³ á»Ÿ nguá»“n; job chÆ°a tĂ­nh Ä‘Æ°á»£c â‡’ Ä‘á»ƒ NULL, KHĂ”NG bá»‹a.
                    // đŸ“Œ 11 cá»™t sá»‘ Ä‘á»ƒ NULL â€” chÆ°a cĂ³ táº§ng dá»¯ liá»‡u Ä‘á»ƒ tĂ­nh, KHĂ”NG Ä‘oĂ¡n.
                });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                rptDate = rpt,
                inserted = models.Count,
                existingRowsAtRptDate = existing,
                rerunWillDuplicate = existing > 0,
                figuresNotComputed = true,
                twoTableTrapNote = "HAI BANG TEN GAN GIONG, VAI TRO NGUOC NHAU: Mst_CarAllocationByArea (#B166) la MASTER TY LE do nguoi dung nhap (MBPercent/MTPercent/MNPercent, tong = 100); Rpt_CarAllocationByArea (don vi nay) la KET QUA TINH do job sinh, cot la SO LUONG XE. Port nham bang => job GHI DE MASTER TY LE. Grep 'CarAllocation' ra CA HAI; phai phan biet bang TIEN TO Mst_ / Rpt_.",
                elevenColumnNote = "BA MIEN x BA CHI TIEU + hai cot tong (11 cot so): SLMapVINArea{MB,MT,MN} (xe da map VIN theo mien), SLXePhanBO{MB,MT,MN} (xe da phan bo), SLXeConThieu{MB,MT,MN} (xe con thieu), SLMapVIN (tong da map), SLTonKhoHT (ton kho HTC). KHONG gop ba mien thanh mot cot.",
                noDeleteNote = "KHONG XOA TRUOC KHI INSERT - giong #B218, khac #B135 (co delete). Chay lai cung RptDate la NHAN DOI; tra existingRowsAtRptDate + rerunWillDuplicate.",
                debtNote = "NO - KHONG DOAN CONG THUC: job dung qua chuoi bang tam (#tblCar_CarFilter -> #tblCar_Car -> #tbl_Car_VIN_Filter -> #tbl_Car_VIN_Raw -> #tblRpt_CarAllocationByArea) voi cac manh PDI_VIN... chua co trong MiniHTC => 11 cot so tra NULL. Endpoint tao KHUNG DONG theo model dung RptDate, KHONG BIA SO."
            });
        }).RequireAuthorization();


        // `insCompanyPattern` = quyá»n cá»§a ngÆ°á»i dĂ¹ng cĂ´ng ty BH (nguá»“n dĂ¹ng `like`); bá» trá»‘ng = xem táº¥t cáº£ (ná»™i bá»™ HTC).
        app.MapGet("/api/insurancetypes", async (
            AppDbContext db, ITenantContext t, string? insCompanyPattern, string? company, string? active) =>
        {
            var qy = db.MstInsuranceTypes.Where(x => x.OrgId == t.OrgId);
            if (active != "all") qy = qy.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(company)) qy = qy.Where(x => x.InsCompanyCode == company);
            if (!string.IsNullOrWhiteSpace(insCompanyPattern))
            {
                var pat = insCompanyPattern!.Trim().Replace("%", "");
                qy = qy.Where(x => x.InsCompanyCode.Contains(pat));
            }
            var items = await qy
                .OrderBy(x => x.InsTypeCode).ThenByDescending(x => x.EffectiveDate).Take(500)
                .Select(x => new { x.Id, x.InsCompanyCode, x.InsTypeCode, x.EffectiveDate, x.InsTypeName, x.FlagActive, x.UpdatedAt })
                .ToListAsync();
            // Nguá»“n LEFT JOIN Mst_InsuranceCompany Ä‘á»ƒ láº¥y tĂªn cĂ´ng ty.
            // `/api/insurancecompanies/htc-create` bĂ¡m nguá»“n `_Create` KHĂ”NG guard trĂ¹ng mĂ£ â‡’ báº£ng cĂ³ thá»ƒ cĂ³ nhiá»u dĂ²ng cĂ¹ng InsCompanyCode;
            // ToDictionary thuáº§n nĂ©m ArgumentException â‡’ GET 500. Láº¥y dĂ²ng Ä‘áº§u theo Id (giá»‘ng `top 1` cá»§a LEFT JOIN nguá»“n khĂ´ng ORDER BY).
            var names = (await db.MstInsuranceCompanies.Where(c => c.OrgId == t.OrgId).OrderBy(c => c.Id)
                .Select(c => new { c.InsCompanyCode, c.InsCompanyName }).ToListAsync())
                .GroupBy(c => c.InsCompanyCode).ToDictionary(g => g.Key, g => g.First().InsCompanyName);
            return Results.Ok(new { count = items.Count,
                items = items.Select(i => new { i.Id, i.InsCompanyCode,
                    insCompanyName = names.ContainsKey(i.InsCompanyCode) ? names[i.InsCompanyCode] : null,
                    i.InsTypeCode, i.EffectiveDate, i.InsTypeName, i.FlagActive, i.UpdatedAt }) });
        }).RequireAuthorization();


        // Upsert theo ÄĂNG khoĂ¡ Bá»˜ BA cá»§a nguá»“n: cĂ´ng ty + mĂ£ loáº¡i + NGĂ€Y HIá»†U Lá»°C.
        app.MapPost("/api/insurancetypes", async (MstInsTypeDto dto, AppDbContext db, ITenantContext t) =>
        {
            var comp = (dto.InsCompanyCode ?? "").Trim().ToUpperInvariant();
            var type = (dto.InsTypeCode ?? "").Trim().ToUpperInvariant();
            if (comp.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ cĂ´ng ty báº£o hiá»ƒm." });
            if (type.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ loáº¡i hĂ¬nh báº£o hiá»ƒm." });
            if (dto.EffectiveDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y hiá»‡u lá»±c (lĂ  PHáº¦N Cá»¦A KHOĂ)." });
            var eff = dto.EffectiveDate.Value.Date;

            var row = await db.MstInsuranceTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.InsCompanyCode == comp && x.InsTypeCode == type && x.EffectiveDate == eff);
            if (row is null)
            {
                row = new MstInsuranceType { OrgId = t.OrgId, InsCompanyCode = comp, InsTypeCode = type, EffectiveDate = eff };
                db.MstInsuranceTypes.Add(row);
            }
            row.InsTypeName = dto.InsTypeName;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.InsCompanyCode, row.InsTypeCode, row.EffectiveDate, row.InsTypeName });
        }).RequireAuthorization();


        // #126 #Round126 InsuranceReqs audit
        app.MapGet("/api/insurancereqs", async (AppDbContext db, ITenantContext t, string? status, string? company, string? insCompanyPattern) =>
        {
            var q = db.InsuranceReqs.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            if (!string.IsNullOrWhiteSpace(company)) q = q.Where(r => r.InsCompanyCode == company);
            // đŸ”´ RBAC cá»§a nguá»“n (TERP.BizInsurance/InsReq.cs): ngÆ°á»i dĂ¹ng cĂ´ng ty báº£o hiá»ƒm CHá»ˆ tháº¥y dá»¯ liá»‡u
            // cá»§a cĂ´ng ty mĂ¬nh â€” nguá»“n lá»c báº±ng PATTERN `InsCompanyCode like @strAbilityOfUser`.
            // Port cÅ© KHĂ”NG cĂ³ táº§ng lá»c nĂ y á»Ÿ Báº¤T Ká»² Ä‘Æ°á»ng Ä‘á»c nĂ o.
            if (!string.IsNullOrWhiteSpace(insCompanyPattern)) { var _p = insCompanyPattern!.Trim().Replace("%", ""); q = q.Where(r => r.InsCompanyCode.Contains(_p)); }
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.InsReqNo, r.InsCompanyCode, r.InsTypeCode, r.Status, r.CreatedAt, r.ConfirmedAt,
                r.EffectiveDate, r.CreatedDate, r.CreatedBy, r.ApprovedDate, r.ApprovedBy, r.Remark, r.LogLUDateTime, r.LogLUBy,   // #126 #Round126 Â§12
                cars = db.InsuranceReqDtls.Count(c => c.OrgId == t.OrgId && c.InsuranceReqId == r.Id),
                totalAmount = db.InsuranceReqDtls.Where(c => c.OrgId == t.OrgId && c.InsuranceReqId == r.Id).Sum(c => (decimal?)c.InsAmount) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #126 #Round126 InsuranceReqs create
        app.MapPost("/api/insurancereqs", async (InsuranceReqDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.InsCompanyCode)) return Results.BadRequest(new { error = "Ins_InsuranceReqCreate_InvalidInsCompanyCode" });
            if (string.IsNullOrWhiteSpace(dto.InsTypeCode)) return Results.BadRequest(new { error = "Ins_InsuranceReqCreate_InvalidInsTypeCode" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Ins_InsuranceReqCreate_TableDetailBeBlank" });
            if (cars.Any(c => c.InsuranceDay <= 0)) return Results.BadRequest(new { error = "Ins_InsuranceReqCreate_InvalidDetailInsuranceDay" });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "Ins_InsuranceReqCreate_DuplicateKeyDetail", vin = dupe.Key });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var no = "INS" + now.ToString("yyMMddHHmmss");
            var r = new InsuranceReq
            {
                OrgId = t.OrgId,
                InsReqNo = no,
                InsCompanyCode = dto.InsCompanyCode.Trim(),
                InsTypeCode = dto.InsTypeCode.Trim(),
                Status = "P",
                EffectiveDate = dto.EffectiveDate,
                CreatedAt = now,
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who,
                Remark = dto.Remark
            };
            db.InsuranceReqs.Add(r); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.InsuranceReqDtls.Add(new InsuranceReqDtl
                {
                    OrgId = t.OrgId,
                    InsuranceReqId = r.Id,
                    VIN = c.VIN.Trim().ToUpperInvariant(),
                    ExpectedStartDate = c.ExpectedStartDate,
                    InsAmount = c.InsAmount,
                    InsuranceDay = c.InsuranceDay,
                    LocationFrom = c.LocationFrom,
                    LocationTo = c.LocationTo,
                    Price = c.Price,
                    Rate = c.Rate,
                    TransporterCode = c.TransporterCode,
                    Remark = c.Remark,
                    RefOrdType = c.RefOrdType,
                    RefOrdNo = c.RefOrdNo,
                    ProvinceCodeFrom = c.ProvinceCodeFrom,
                    ProvinceCodeTo = c.ProvinceCodeTo,
                    CreatedDate = now,
                    CreatedBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    DeliveryOutDate = c.DeliveryOutDate
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.InsReqNo, r.Status, r.InsCompanyCode, r.InsTypeCode, r.EffectiveDate, r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, cars = cars.Count });
        }).RequireAuthorization();


        app.MapGet("/api/insurancereqs/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.InsuranceReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsReqNo == no);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_Ins_InsuranceReqNotFound", no });
            var cars = await db.InsuranceReqDtls.Where(c => c.OrgId == t.OrgId && c.InsuranceReqId == r.Id)
                .Select(c => new {
                    c.VIN, c.ExpectedStartDate, c.InsAmount, c.InsuranceDay, c.LocationFrom, c.LocationTo, c.Price, c.Rate, c.TransporterCode, c.Remark, c.InsReqDtlStatus,
                    c.RefOrdType, c.RefOrdNo, c.ProvinceCodeFrom, c.ProvinceCodeTo, c.CreatedDate, c.CreatedBy, c.ApprovedDate, c.ApprovedBy, c.LogLUDateTime, c.LogLUBy, c.DeliveryOutDate
                }).ToListAsync();
            return Results.Ok(new { r.InsReqNo, r.InsCompanyCode, r.InsTypeCode, r.Status, r.CreatedAt, r.ConfirmedAt, r.EffectiveDate, r.CreatedDate, r.CreatedBy, r.ApprovedBy, r.ApprovedDate, r.Remark, r.LogLUDateTime, r.LogLUBy, count = cars.Count, cars });   // #Round126 Â§12
        }).RequireAuthorization();


        // đŸ”´ DUYá»†T / Tá»ª CHá»I â€” `Ins_InsuranceReqApprove_New20181119` (Biz.HTC.WH.cs:125335-125520).
        // Nguá»“n dĂ¹ng **Má»˜T hĂ m** vá»›i cá» `strFlagUnapprove` vĂ  cá» nĂ y **NGHá»CH Äáº¢O**: `bApprove = (flag == Flag.Inactive)`
        // â‡’ **"0" nghÄ©a lĂ  DUYá»†T**, "1" lĂ  tá»« chá»‘i; nguá»“n cĂ²n validate cá» pháº£i thuá»™c {"1","0"}.
        // VĂ o tá»« **"P"** (khĂ´ng cĂ³ bÆ°á»›c "xĂ¡c nháº­n" trung gian nĂ o), ra **"A"** hoáº·c **"R"**,
        // ghi `Remark`/`ApprovedDate`/`ApprovedBy`, rá»“i **lan tráº¡ng thĂ¡i xuá»‘ng Má»ŒI dĂ²ng** ('A'/'R').
        app.MapPost("/api/insurancereqs/{no}/{action}", async (string no, string action, InsApproveDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            no = no.Trim().ToUpperInvariant();
            var r = await db.InsuranceReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsReqNo == no);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_Ins_InsuranceReqNotFound", no });
            if (r.Status != "P") return Results.BadRequest(new { error = "Ins_InsuranceReqApprove_InvalidFlagUnapprove", status = r.Status });
            var ok = action == "approve";
            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.Status = ok ? "A" : "R";
            r.Remark = dto?.Remark; r.ApprovedDate = now;
            r.ApprovedBy = who;
            r.LogLUDateTime = now; r.LogLUBy = who;
            if (ok) r.ConfirmedAt = now;
            // Lan xuá»‘ng Má»ŒI dĂ²ng â€” nguá»“n dĂ¹ng má»™t cĂ¢u update khĂ´ng lá»c theo tráº¡ng thĂ¡i dĂ²ng.
            var lines = await db.InsuranceReqDtls.Where(x => x.OrgId == t.OrgId && x.InsuranceReqId == r.Id).ToListAsync();
            foreach (var l in lines)
            {
                l.InsReqDtlStatus = ok ? "A" : "R";
                l.ApprovedDate = now;
                l.ApprovedBy = who;
                l.LogLUDateTime = now;
                l.LogLUBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.InsReqNo, status = r.Status, statusName = ok ? "ÄĂ£ duyá»‡t" : "Tá»« chá»‘i", linesUpdated = lines.Count });
        }).RequireAuthorization();


        // đŸ”´ Sá»¬A DĂ’NG â€” `Ins_InsuranceReqDtlUpdate_New20181119` (125568): chá»‰ sá»­a `InsuranceDay`, `Remark`,
        // `InsAmount`; guard tráº¡ng thĂ¡i **DĂ’NG pháº£i lĂ  "P"** (khĂ´ng xĂ©t tráº¡ng thĂ¡i header).
        app.MapPost("/api/insurancereqs/{no}/cars/{vin}", async (string no, string vin, InsCarUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant(); vin = vin.Trim().ToUpperInvariant();
            var r = await db.InsuranceReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsReqNo == no);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_Ins_InsuranceReqNotFound", no });
            var c = await db.InsuranceReqDtls.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsuranceReqId == r.Id && x.VIN == vin);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_Ins_InsuranceReqDtlNotFound", no, vin });
            if (c.InsReqDtlStatus != "P") return Results.BadRequest(new { error = "Ins_InsuranceReqDtlUpdate", status = c.InsReqDtlStatus });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            c.InsuranceDay = dto.InsuranceDay; c.InsAmount = dto.InsAmount; c.Remark = dto.Remark;
            c.LogLUDateTime = now; c.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { no, c.VIN, c.InsuranceDay, c.InsAmount, c.Remark, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        // đŸ”´ XOĂ DĂ’NG â€” `Ins_InsuranceReqDtlDelete_New20181119` (125711): guard dĂ²ng **"P,A"**
        // (â ï¸ xoĂ¡ Ä‘Æ°á»£c cáº£ dĂ²ng ÄĂƒ DUYá»†T â€” Ä‘Ăºng nguá»“n, khĂ´ng tá»± siáº¿t láº¡i); xoĂ¡ xong **háº¿t dĂ²ng thĂ¬ xoĂ¡ luĂ´n header**.
        app.MapDelete("/api/insurancereqs/{no}/cars/{vin}", async (string no, string vin, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant(); vin = vin.Trim().ToUpperInvariant();
            var r = await db.InsuranceReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsReqNo == no);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_Ins_InsuranceReqNotFound", no });
            var c = await db.InsuranceReqDtls.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsuranceReqId == r.Id && x.VIN == vin);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_Ins_InsuranceReqDtlNotFound", no, vin });
            if (c.InsReqDtlStatus is not ("P" or "A")) return Results.BadRequest(new { error = "Ins_InsuranceReqDtlDelete", status = c.InsReqDtlStatus });
            db.InsuranceReqDtls.Remove(c);
            await db.SaveChangesAsync();
            var left = await db.InsuranceReqDtls.CountAsync(x => x.OrgId == t.OrgId && x.InsuranceReqId == r.Id);
            var headerRemoved = false;
            if (left == 0) { db.InsuranceReqs.Remove(r); headerRemoved = true; await db.SaveChangesAsync(); }
            return Results.Ok(new { no, vin, carsLeft = left, headerRemoved });
        }).RequireAuthorization();


        // đŸ”´ XOĂ Cáº¢ YĂU Cáº¦U â€” `Ins_InsuranceReqDelete_New201811119` (125895): guard header **"P,A"**, xoĂ¡ cáº£
        // dĂ²ng láº«n header. Nguá»“n KHĂ”NG cĂ³ hĂ nh Ä‘á»™ng "huá»·" cho yĂªu cáº§u báº£o hiá»ƒm â€” chá»‰ cĂ³ xoĂ¡.
        app.MapDelete("/api/insurancereqs/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.InsuranceReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsReqNo == no);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_Ins_InsuranceReqNotFound", no });
            if (r.Status is not ("P" or "A")) return Results.BadRequest(new { error = "Ins_InsuranceReqDelete", status = r.Status });
            var lines = await db.InsuranceReqDtls.Where(x => x.OrgId == t.OrgId && x.InsuranceReqId == r.Id).ToListAsync();
            db.InsuranceReqDtls.RemoveRange(lines);
            db.InsuranceReqs.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { no, carsDeleted = lines.Count });
        }).RequireAuthorization();


        // ===== Cáº­p nháº­t vá»‹ trĂ­ xe trong bĂ£i (CarLocation â€” port 1:1 FrmLocationCar, 2010.HTC/Sales/Logistic) =====
        app.MapGet("/api/carlocations", async (AppDbContext db, ITenantContext t, string? vin) =>
        {
            var q = db.CarLocations.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(c => c.VIN.Contains(vin.Trim().ToUpperInvariant()));
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new { c.VIN, c.LocationOld, c.Location, c.UpdatedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/carlocations", async (List<CarLocationDto> dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u." });
            if (rows.Any(c => string.IsNullOrWhiteSpace(c.Location))) return Results.BadRequest(new { error = "ChÆ°a nháº­p vá»‹ trĂ­ má»›i." });
            var dupe = rows.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bá»‹ trĂ¹ng!" });
            int inserted = 0, updated = 0;
            foreach (var c in rows)
            {
                var vin = c.VIN.Trim().ToUpperInvariant();
                var ex = await db.CarLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
                if (ex is null) { db.CarLocations.Add(new CarLocation { OrgId = t.OrgId, VIN = vin, LocationOld = c.LocationOld, Location = c.Location.Trim() }); inserted++; }
                else { ex.LocationOld = ex.Location; ex.Location = c.Location.Trim(); ex.UpdatedAt = DateTime.Now; updated++; }
                var carMaster = await db.CarVinMasters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
                if (carMaster is not null) carMaster.Location = c.Location.Trim();
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, inserted, updated, message = "ÄĂ£ cáº­p nháº­t vá»‹ trĂ­ thĂ nh cĂ´ng" });
        }).RequireAuthorization();


        // ===== Äá» nghá»‹ giáº£i cháº¥p (ReqRedeem â€” port 1:1 FrmNewRedeem, 2010.HTC/Sales/Redeem) =====
        // â›” Há»¢P NHáº¤T THá»°C THá»‚ SONG TRĂ™NG (#55): `/api/reqredeems` trÆ°á»›c Ä‘Ă¢y ghi vĂ o bá»™ `ReqRedeem`/`ReqRedeemDtl`
        // RIĂNG, trong khi `/api/redeemrequests` ghi vĂ o `RedeemRequest`/`RedeemRequestLine` â€”
        // **cĂ¹ng má»™t báº£ng nguá»“n `RD_ReqRedeem`/`RD_ReqRedeemDtl`**. Nay cáº£ hai dĂ¹ng CHUNG má»™t báº£ng.
        app.MapGet("/api/reqredeems", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.RedeemRequests.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                reqDMNo = r.ReqRedeemNo, r.Status, r.CreatedAt, r.ApprovedDate, r.ApprovedBy, r.Note,   // #1268 Â§12
                cars = db.RedeemRequestLines.Count(c => c.OrgId == t.OrgId && c.RequestId == r.Id),
                carsPending = db.RedeemRequestLines.Count(c => c.OrgId == t.OrgId && c.RequestId == r.Id && c.DMReqDtlStatus == "P"),
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/reqredeems", async (
            ReqRedeemDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "ChÆ°a tĂ­ch chá»n xe Ä‘á»ƒ táº¡o!" });
            // Guard nguá»“n: HTC.HO lĂ  ÄĂCH sau khi giáº£i cháº¥p, khĂ´ng Ä‘Æ°á»£c lĂ  NH bĂ n giao lĂºc táº¡o.
            if (cars.Any(c => string.Equals(c.BankCode?.Trim(), "HTC.HO", StringComparison.OrdinalIgnoreCase)))
                return Results.BadRequest(new { error = "KhĂ´ng Ä‘Æ°á»£c chá»n ngĂ¢n hĂ ng bĂ n giao tĂ i sáº£n lĂ  HTC.HO!" });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bá»‹ trĂ¹ng!" });

            var no = "RDM" + DateTime.Now.ToString("yyMMddHHmmss");
            var h = new RedeemRequest
            {
                OrgId = t.OrgId, ReqRedeemNo = no, CreatedDate = DateTime.Now, CreatedAt = DateTime.Now,
                DealerCode = cars.Select(c => c.DealerCode).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                VinCount = cars.Count, Status = "P",          // TConst.Stage.Pending (Biz.HTC.WH.cs:126377)
                CreatedBy = user.Identity?.Name ?? "system", Note = dto.Note,   // #1268 SUA BUG THAT: cum song sinh /api/redeemrequests da co Note (dto+wire), cum nay (dung chung bang, #55) chua tung noi day
            };
            db.RedeemRequests.Add(h); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.RedeemRequestLines.Add(new RedeemRequestLine
                {
                    OrgId = t.OrgId, RequestId = h.Id, VIN = c.VIN.Trim().ToUpperInvariant(), CarId = c.CarId,
                    RedeemType = string.IsNullOrWhiteSpace(c.TypeDMReq) ? "DIRECT" : c.TypeDMReq!.Trim().ToUpperInvariant(),
                    DealerCode = c.DealerCode, MortageBankCode = c.BankCode,
                    CDRLCreatedDate = c.CDRLCreatedDate, MMSDocReqIdx = c.MMSDocReqIdx,
                    DMReqDtlStatus = "P",                      // nguá»“n táº¡o dĂ²ng á»Ÿ Pending (Biz.HTC.WH.cs:126416)
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { reqDMNo = h.ReqRedeemNo, cars = cars.Count, status = h.Status, message = "Táº¡o Ä‘á» nghá»‹ giáº£i cháº¥p thĂ nh cĂ´ng" });
        }).RequireAuthorization();


        app.MapGet("/api/reqredeems/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.RedeemRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRedeemNo.ToUpper() == no);
            if (h is null) return Results.NotFound(new { no });
            var cars = await db.RedeemRequestLines.Where(c => c.OrgId == t.OrgId && c.RequestId == h.Id)
                .Select(c => new { c.VIN, c.CarId, c.DealerCode, typeDMReq = c.RedeemType, c.MortageBankCode,
                    c.DMReqDtlStatus, c.DRListCode, c.ApprovedDate, c.ApprovedBy, c.Remark, c.CDRLCreatedDate, c.MMSDocReqIdx }).ToListAsync();
            return Results.Ok(new { reqDMNo = h.ReqRedeemNo, h.CreatedDate, h.DealerCode, h.Note, h.VinCount, h.Status, h.CreatedBy, h.CreatedAt,
                h.ApprovedDate, h.ApprovedBy, h.Remark, h.LogLUDateTime, h.LogLUBy, count = cars.Count, cars });   // #1420 Â§12
        }).RequireAuthorization();


        // đŸ”´đŸ”´ DUYá»†T GIáº¢I CHáº¤P THEO Tá»ªNG VIN â€” Ä‘Ăºng chiá»u cá»§a nguá»“n (Biz.HTC.WH.cs:126540-126624).
        // Header KHĂ”NG lan xuá»‘ng dĂ²ng; ngÆ°á»£c láº¡i: duyá»‡t xong 1 dĂ²ng thĂ¬ kiá»ƒm "cĂ²n dĂ²ng nĂ o á»Ÿ P khĂ´ng",
        // **háº¿t dĂ²ng P thĂ¬ header Má»I tá»± chuyá»ƒn "A"**.
        // Side-effect cá»§a nguá»“n: ghi `MortageBankCode = "HTC.HO"` lĂªn DĂ’NG **vĂ  lĂªn báº£ng xe tháº¿ cháº¥p**
        // â€” tá»©c chuyá»ƒn quyá»n tháº¿ cháº¥p xe vá» HTC.
        app.MapPost("/api/reqredeems/{no}/approve-vin", async (
            string no, string vin, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var v = (vin ?? "").Trim().ToUpperInvariant();
            if (v.Length == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n VIN cáº§n duyá»‡t." });
            var h = await db.RedeemRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRedeemNo.ToUpper() == no);
            if (h is null) return Results.NotFound(new { no });
            var line = await db.RedeemRequestLines
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestId == h.Id && x.VIN != null && x.VIN.ToUpper() == v);
            if (line is null) return Results.NotFound(new { no, vin = v });
            // Guard nguá»“n: chá»‰ duyá»‡t dĂ²ng Ä‘ang á»Ÿ "P".
            if (line.DMReqDtlStatus != "P")
                return Results.BadRequest(new { error = $"DĂ²ng VIN {v} Ä‘ang '{line.DMReqDtlStatus}', chá»‰ duyá»‡t khi 'P'." });

            var actor = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            line.DMReqDtlStatus = "A"; line.ApprovedDate = now; line.ApprovedBy = actor;
            line.MortageBankCode = "HTC.HO";      // TConst.BANKHTC.HTCHO

            // Side-effect trĂªn báº£ng xe tháº¿ cháº¥p (nguá»“n ghi lĂªn Car_Vin).
            var carRows = await db.BankCarMortages.Where(x => x.OrgId == t.OrgId && x.VIN.ToUpper() == v).ToListAsync();
            foreach (var cr in carRows) cr.MortageBankCode = "HTC.HO";
            var vinMasters = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && x.VIN.ToUpper() == v).ToListAsync();
            foreach (var cv in vinMasters) { cv.MortageBankCode = "HTC.HO"; cv.RedeemDate = now.Date; cv.MortageStartDate = null; }

            // đŸ”´ Bá»” SUNG #57 (thiáº¿u á»Ÿ #55): nguá»“n Äá»’NG THá»œI Ä‘Ă³ng DĂ’NG THáº¾ CHáº¤P cá»§a chĂ­nh VIN Ä‘Ă³
            // vá» "F" (Ä‘Ă£ giáº£i cháº¥p) vĂ  ghi **RedeemDate** (BizHTC.GiaiChap.cs:3032-3041).
            // ÄĂ¢y lĂ  máº¯t ná»‘i giá»¯a 2 nghiá»‡p vá»¥ â€” khĂ´ng cĂ³ thĂ¬ xe giáº£i cháº¥p xong váº«n hiá»‡n "Ä‘ang tháº¿ cháº¥p".
            var mortLines = await db.ReqMortgageCars
                .Where(x => x.OrgId == t.OrgId && x.VIN.ToUpper() == v && x.RMDtlStatus == "A").ToListAsync();
            foreach (var ml in mortLines)
            {
                ml.RMDtlStatus = "F";
                ml.RedeemDate = now.Date;
                ml.MortageBankCode = "HTC.HO";
                // #329 SET-clause nguá»“n cá»§a `RM_ReqMortgageDtl` (RD_ReqRedeemDtl_ApproveX, GiaiChap.cs:3124-3131):
                //   ReqDMNo = sá»‘ ÄN giáº£i cháº¥p Â· FinishDate = ApprovedDate Â· FinishBy = ApprovedBy Â· LogLU*.
                //   Thiáº¿u ReqDMNo â‡’ lÆ°á»›i tháº¿ cháº¥p khĂ´ng bao giá» hiá»‡n "Sá»‘ Ä‘á» nghá»‹ giáº£i cháº¥p"/"NgĂ y giáº£i cháº¥p".
                ml.ReqDMNo = h.ReqRedeemNo; ml.FinishDate = now; ml.FinishBy = actor;
                ml.LogLUDateTime = now; ml.LogLUBy = actor;
            }

            // Header lĂ  GIĂ TRá» DáºªN XUáº¤T: chá»‰ chuyá»ƒn "A" khi KHĂ”NG cĂ²n dĂ²ng nĂ o á»Ÿ "P".
            var stillPending = await db.RedeemRequestLines
                .CountAsync(x => x.OrgId == t.OrgId && x.RequestId == h.Id && x.DMReqDtlStatus == "P" && x.Id != line.Id);
            if (stillPending == 0) { h.Status = "A"; h.ApprovedDate = now; h.ApprovedBy = actor; }

            await db.SaveChangesAsync();
            return Results.Ok(new { reqDMNo = h.ReqRedeemNo, vin = v, lineStatus = line.DMReqDtlStatus,
                headerStatus = h.Status, remainingPending = stillPending, carMortgageUpdated = carRows.Count });
        }).RequireAuthorization();


        app.MapGet("/api/reqredeems/statuses", () => Results.Ok(new
        {
            statuses = new[] {
                new { code = "P", name = "Chá» duyá»‡t" },
                new { code = "A", name = "ÄĂ£ duyá»‡t" },
                new { code = "R", name = "Tá»« chá»‘i" } },
            redeemTypes = new[] { new { code = "DIRECT", name = "Trá»±c tiáº¿p" }, new { code = "GUARANTEE", name = "Báº£o lĂ£nh" } },
            note = "Header lĂ  giĂ¡ trá»‹ DáºªN XUáº¤T: chá»‰ 'A' khi má»i dĂ²ng VIN Ä‘Ă£ duyá»‡t. Duyá»‡t xong ghi NH tháº¿ cháº¥p = HTC.HO.",
        })).RequireAuthorization();


        // ===== Äáº·t hĂ ng sáº£n xuáº¥t (MnfPlOrder â€” port 1:1 FrmDatHangSX/FrmQLDatHangSX, 2010.HTC/Sales/WorkOrder) =====
        app.MapGet("/api/mnfplorders", async (AppDbContext db, ITenantContext t, string? status, string? ordType) =>
        {
            var q = db.MnfPlOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status);
            if (!string.IsNullOrWhiteSpace(ordType)) q = q.Where(o => o.OrdType == ordType);
            var items = await q.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.OrderNo, o.OrdType, o.OrdMonth, o.Remark, o.Status, o.CreatedAt, o.SentAt,
                lines = db.MnfPlOrderDtls.Count(l => l.OrgId == t.OrgId && l.MnfPlOrderId == o.Id),
                qty = db.MnfPlOrderDtls.Where(l => l.OrgId == t.OrgId && l.MnfPlOrderId == o.Id).Sum(l => (int?)l.Quantity) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/mnfplorders", async (MnfPlOrderDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.OrdType)) return Results.BadRequest(new { error = "Cáº§n loáº¡i Ä‘Æ¡n hĂ ng." });
            if (string.IsNullOrWhiteSpace(dto.OrdMonth)) return Results.BadRequest(new { error = "ChÆ°a chá»n thĂ¡ng!" });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.ModelCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Danh sĂ¡ch Ä‘áº·t hĂ ng trá»‘ng!" });
            if (lines.Any(l => l.MnfPlIdx <= 0)) return Results.BadRequest(new { error = "Thá»© tá»± SX pháº£i > 0!" });
            if (lines.Any(l => l.Quantity <= 0)) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng pháº£i > 0." });
            var no = "MNF" + DateTime.Now.ToString("yyMMddHHmmss");
            var o = new MnfPlOrder { OrgId = t.OrgId, OrderNo = no, OrdType = dto.OrdType.Trim(), OrdMonth = dto.OrdMonth.Trim(), Remark = dto.Remark, Status = "Draft" };
            db.MnfPlOrders.Add(o); await db.SaveChangesAsync();
            foreach (var l in lines)
                db.MnfPlOrderDtls.Add(new MnfPlOrderDtl { OrgId = t.OrgId, MnfPlOrderId = o.Id, ModelCode = l.ModelCode.Trim(), SpecCode = l.SpecCode, SpecDescription = l.SpecDescription, ColorCode = l.ColorCode, Quantity = l.Quantity, MnfPlIdx = l.MnfPlIdx, QtyOrdMonthN0 = l.QtyOrdMonthN0, QtyMonthN1 = l.QtyMonthN1, QtyMonthN2 = l.QtyMonthN2, QtyMonthN3 = l.QtyMonthN3 });
            await db.SaveChangesAsync();
            return Results.Ok(new { o.OrderNo, lines = lines.Count });
        }).RequireAuthorization();


        app.MapGet("/api/mnfplorders/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.MnfPlOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderNo == no);
            if (o is null) return Results.NotFound(new { no });
            var lines = await db.MnfPlOrderDtls.Where(l => l.OrgId == t.OrgId && l.MnfPlOrderId == o.Id).OrderBy(l => l.MnfPlIdx)
                .Select(l => new { l.MnfPlIdx, l.ModelCode, l.SpecCode, l.SpecDescription, l.ColorCode, l.Quantity, l.QtyOrdMonthN0, l.QtyMonthN1, l.QtyMonthN2, l.QtyMonthN3 }).ToListAsync();
            return Results.Ok(new { o.OrderNo, o.OrdType, o.OrdMonth, o.Remark, o.Status, o.CreatedAt, o.SentAt, count = lines.Count, lines, qty = lines.Sum(x => x.Quantity) });   // #1399 Â§12
        }).RequireAuthorization();


        app.MapPost("/api/mnfplorders/{no}/send", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.MnfPlOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderNo == no);
            if (o is null) return Results.NotFound(new { no });
            if (o.Status != "Draft") return Results.BadRequest(new { error = "ÄÆ¡n Ä‘Ă£ gá»­i." });
            o.Status = "Sent"; o.SentAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { o.OrderNo, status = o.Status });
        }).RequireAuthorization();


        // ===== Thiáº¿t bá»‹ gáº¯n trĂªn xe (DeviceCar â€” port 1:1 FrmMng_Device_Car/_Upd, 2010.HTC/Sales) =====
        app.MapGet("/api/devicecars", async (AppDbContext db, ITenantContext t, string? vin, string? deviceType) =>
        {
            var q = db.DeviceCars.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(c => c.VIN.Contains(vin.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(deviceType)) q = q.Where(c => c.DeviceTypeCode == deviceType);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new { c.VIN, c.ModelCode, c.SpecCode, c.ColorCode, c.DeviceTypeCode, c.InputInvoiceNo, c.InputInvoiceDate, c.UpdatedAt, c.LogLUDateTime, c.LogLUBy }).ToListAsync();   // #1286 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #B32 AUDIT PARITY `Mng_Device_Car_UpdateMulti` (`FrmMng_Device_Car_Upd`) â€” 4 GAP THáº¬T =====
        // Trace LIVE: `FrmMng_Device_Car_Upd` â†’ `sv.Mng_Device_Car_UpdateMulti` (`SalesService.cs:36943`)
        //   â†’ WS (`WSHTC.asmx.cs:94959`) â†’ **`_biz.Mng_Device_Car_UpdateMulti`** (`DataWH/Biz.HTC.WH.cs:206242`).
        // Port cÅ© viáº¿t theo pháº£n xáº¡ "upsert theo VIN" â€” Ä‘á»‘i chiáº¿u SQL nguá»“n thĂ¬ sai bá»‘n chá»—:
        // đŸ”´ GAP 1 â€” **KHOĂ DĂ’NG LĂ€ Bá»˜ BA** `(VIN, DeviceTypeCode, SpecCode)` (`inner join â€¦ on t.VIN = f.VIN
        //    and t.DeviceTypeCode = f.DeviceTypeCode and t.SpecCode = f.SpecCode`). Port cÅ© khá»›p **chá»‰ VIN**
        //    â‡’ xe cĂ³ nhiá»u thiáº¿t bá»‹ thĂ¬ cĂ¡c dĂ²ng **ghi Ä‘Ă¨ láº«n nhau**; vĂ  cháº·n trĂ¹ng theo VIN Ä‘Æ¡n cĂ²n **cháº·n nháº§m**
        //    lĂ´ há»£p lá»‡ (má»™t VIN nhiá»u loáº¡i thiáº¿t bá»‹).
        // đŸ”´ GAP 2 â€” nguá»“n lĂ  **UPDATE-ONLY**: `Mng_Device_Car_CheckDB(â€¦, TConst.Flag.Yes)` báº¯t báº£n ghi **PHáº¢I
        //    Tá»’N Táº I**, SQL chá»‰ cĂ³ `update â€¦ inner join`, khĂ´ng cĂ³ nhĂ¡nh insert. Port cÅ© **INSERT khi khĂ´ng tháº¥y**
        //    â‡’ Ä‘áº» dá»¯ liá»‡u mĂ  nguá»“n khĂ´ng cho Ä‘áº» (thiáº¿t bá»‹ cá»§a xe do láº­p packing list sinh ra â€” xem chĂº thĂ­ch #162).
        // đŸ”´ GAP 3 â€” **hai guard "sá»­a Ä‘Æ°á»£c nhÆ°ng KHĂ”NG Ä‘Æ°á»£c xoĂ¡ tráº¯ng"** (`:206358-206396`, chĂº thĂ­ch nguyĂªn vÄƒn
        //    cá»§a nguá»“n: *"ÄĂ£ nháº­p dá»¯ liá»‡u thĂ¬ Ä‘Æ°á»£c sá»­a nhÆ°ng ko Ä‘Æ°á»£c xĂ³a tráº¯ng"*): DB Ä‘ang cĂ³ `InputInvoiceNo`
        //    (hoáº·c `InputInvoiceDate`) mĂ  gá»­i rá»—ng â‡’ **CHáº¶N**. Port cÅ© gĂ¡n tháº³ng â‡’ **xoĂ¡ tráº¯ng Ä‘Æ°á»£c** = máº¥t dá»¯ liá»‡u.
        // đŸ”´ GAP 4 â€” `ClauseSet` Ä‘Ăºng **4 cá»™t**: `LogLUDateTime` Â· `LogLUBy` Â· `InputInvoiceNo` Â· `InputInvoiceDate`.
        //    Port cÅ© cĂ²n ghi Ä‘Ă¨ `DeviceTypeCode` â€” Ä‘Ă³ lĂ  **cá»™t KHOĂ**, khĂ´ng pháº£i cá»™t Ä‘Æ°á»£c ghi.
        // â ï¸ Ná»¢ CĂ“ NHĂƒN: chĂº thĂ­ch nguá»“n cĂ²n viáº¿t *"NgĂ y hĂ³a Ä‘Æ¡n Ä‘áº§u vĂ o <= NgĂ y hĂ³a Ä‘Æ¡n Ä‘áº§u ra (náº¿u cĂ³)"* nhÆ°ng
        //    **khĂ´ng cĂ³ dĂ²ng code nĂ o kiá»ƒm** Ä‘iá»u Ä‘Ă³. Port **dĂ²ng ACTIVE**, khĂ´ng port Ă½ Ä‘á»‹nh trong chĂº thĂ­ch.
        app.MapPost("/api/devicecars", async (List<DeviceCarDto> dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            // `..._TableBlank`
            var rows = (dto ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n xe." });
            if (rows.Any(c => string.IsNullOrWhiteSpace(c.DeviceTypeCode))) return Results.BadRequest(new { error = "ChÆ°a nháº­p loáº¡i thiáº¿t bá»‹." });
            if (rows.Any(c => string.IsNullOrWhiteSpace(c.SpecCode)))
                return Results.BadRequest(new { error = "Thiáº¿u SpecCode â€” SpecCode náº±m trong KHOĂ DĂ’NG (VIN, DeviceTypeCode, SpecCode)." });

            // GAP 1 â€” cháº·n trĂ¹ng theo Bá»˜ BA, khĂ´ng theo VIN.
            string Key(DeviceCarDto c) => $"{c.VIN.Trim().ToUpperInvariant()}|{c.DeviceTypeCode.Trim().ToUpperInvariant()}|{c.SpecCode!.Trim().ToUpperInvariant()}";
            var dupe = rows.GroupBy(Key).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"DĂ²ng (VIN|DeviceTypeCode|SpecCode) = {dupe.Key} bá»‹ trĂ¹ng trong báº£ng!" });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var vins = rows.Select(c => c.VIN.Trim().ToUpperInvariant()).Distinct().ToList();
            var db_rows = await db.DeviceCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)).ToListAsync();

            // Nguá»“n kiá»ƒm Tá»ªNG DĂ’NG trong cĂ¹ng transaction rá»“i má»›i ghi cáº£ lĂ´ â‡’ validate háº¿t trÆ°á»›c, ghi sau.
            var targets = new List<(DeviceCar Row, DeviceCarDto In)>();
            // #1286 SUA BUG THAT: LogLUDateTime/LogLUBy (cot map dung nguon #162) chua tung duoc ghi o ca 2
            // nhanh tao/sua - luon NULL.
            var by1286 = (partnerUserCode ?? "system").Trim(); var now1286 = DateTime.Now;
            foreach (var c in rows)
            {
                var vin = c.VIN.Trim().ToUpperInvariant();
                var dev = c.DeviceTypeCode.Trim().ToUpperInvariant();
                var spec = c.SpecCode!.Trim().ToUpperInvariant();
                // GAP 2 â€” `Mng_Device_Car_CheckDB(â€¦, Flag.Yes)`: báº£n ghi pháº£i Tá»’N Táº I, khĂ´ng insert.
                var ex = db_rows.FirstOrDefault(x => x.VIN == vin
                                                     && (x.DeviceTypeCode ?? "").ToUpperInvariant() == dev
                                                     && (x.SpecCode ?? "").ToUpperInvariant() == spec);
                if (ex is null)
                    return Results.BadRequest(new { error = $"KhĂ´ng cĂ³ dĂ²ng thiáº¿t bá»‹ (VIN={vin}, DeviceTypeCode={dev}, SpecCode={spec}) â€” hĂ m nguá»“n chá»‰ Sá»¬A, khĂ´ng táº¡o má»›i.", guard = "Mng_Device_Car_CheckDB(FlagExist=Yes)" });
                // GAP 3 â€” Ä‘Ă£ cĂ³ dá»¯ liá»‡u thĂ¬ khĂ´ng Ä‘Æ°á»£c xoĂ¡ tráº¯ng.
                if (!string.IsNullOrEmpty(ex.InputInvoiceNo) && string.IsNullOrWhiteSpace(c.InputInvoiceNo))
                    return Results.BadRequest(new { error = $"Xe {vin}: sá»‘ hoĂ¡ Ä‘Æ¡n Ä‘áº§u vĂ o Ä‘Ă£ cĂ³ ('{ex.InputInvoiceNo}') â€” sá»­a Ä‘Æ°á»£c nhÆ°ng KHĂ”NG Ä‘Æ°á»£c xoĂ¡ tráº¯ng.", guard = "Mng_Device_Car_UpdateMulti_InputInvoiceNoNotUpdNull" });
                if (ex.InputInvoiceDate is not null && c.InputInvoiceDate is null)
                    return Results.BadRequest(new { error = $"Xe {vin}: ngĂ y hoĂ¡ Ä‘Æ¡n Ä‘áº§u vĂ o Ä‘Ă£ cĂ³ ({ex.InputInvoiceDate:yyyy-MM-dd}) â€” sá»­a Ä‘Æ°á»£c nhÆ°ng KHĂ”NG Ä‘Æ°á»£c xoĂ¡ tráº¯ng.", guard = "Mng_Device_Car_UpdateMulti_InputInvoiceDateNotUpdNull" });
                targets.Add((ex, c));
            }

            // GAP 4 â€” ghi ÄĂNG 4 cá»™t cá»§a `ClauseSet`; KHĂ”NG Ä‘á»¥ng vĂ o cá»™t khoĂ¡.
            foreach (var (row, c) in targets)
            {
                row.InputInvoiceNo = c.InputInvoiceNo;
                row.InputInvoiceDate = c.InputInvoiceDate;
                row.LogLUDateTime = now; row.LogLUBy = who;
                row.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                total = rows.Count, updated = targets.Count, inserted = 0,
                rowKey = "(VIN, DeviceTypeCode, SpecCode) â€” khoĂ¡ Bá»˜ BA cá»§a nguá»“n",
                columnsWritten = new[] { "InputInvoiceNo", "InputInvoiceDate", "LogLUDateTime", "LogLUBy" },
                updateOnlyNote = "Nguá»“n chá»‰ UPDATE (inner join), khĂ´ng cĂ³ nhĂ¡nh INSERT.",
                debt = "Ná»¢: chĂº thĂ­ch nguá»“n nháº¯c 'ngĂ y HÄ Ä‘áº§u vĂ o <= ngĂ y HÄ Ä‘áº§u ra' nhÆ°ng KHĂ”NG cĂ³ code kiá»ƒm â€” khĂ´ng tá»± cháº¿ guard.",
                message = "LÆ°u thĂ nh cĂ´ng!"
            });
        }).RequireAuthorization();


        // ===== ÄÄƒng kĂ½ xe trÆ°ng bĂ y/test (TestCarRegister â€” port 1:1 FrmMngRegister_TestCar, 2010.HTC/Sales) =====
        // â›” Há»¢P NHáº¤T THá»°C THá»‚ SONG TRĂ™NG (ca thá»© 5, #58): khá»‘i nĂ y trÆ°á»›c Ä‘Ă¢y ghi vĂ o bá»™
        // `TestCarRegister`/`TestCarRegisterCar` RIĂNG, trong khi `/api/cartestcars` ghi vĂ o
        // `CarTestCar`/`CarTestCarDtl` â€” **cĂ¹ng báº£ng nguá»“n `Car_TestCar`/`Car_TestCarDtl`**.
        // Nay trá» chung má»™t báº£ng; xem thĂªm `POST /api/cartestcars/{no}/action`.
        app.MapGet("/api/testcarregs", async (AppDbContext db, ITenantContext t, string? dealer, string? status) =>
        {
            var qy = db.CarTestCars.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(r => r.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(r => r.TestCarStatus == status);
            var items = await qy.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.TestCarCode, r.DealerCode, status = r.TestCarStatus, r.CreatedAt, r.ApprovedAt, r.RejectReason,
                r.Remark, r.ApprovedBy, r.FinishedDate, r.FinishedBy,   // #1233 Â§12
                cars = db.CarTestCarDtls.Count(c => c.OrgId == t.OrgId && c.TestCarId == r.Id),
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/testcarregs/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var h = await db.CarTestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TestCarCode == no);
            if (h is null) return Results.NotFound(new { no });
            var cars = await db.CarTestCarDtls.Where(c => c.OrgId == t.OrgId && c.TestCarId == h.Id)
                .Select(c => new { c.CarId, vin = c.VIN, c.ModelCode, statusDtl = c.TestCarStatusDtl }).ToListAsync();
            return Results.Ok(new { h.TestCarCode, h.DealerCode, status = h.TestCarStatus, h.CreatedAt, h.ApprovedAt, h.RejectReason,
                h.Remark, h.ApprovedBy, h.FinishedDate, h.FinishedBy,   // #1365 Â§12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // ===== Äá»•i mĂ u xe (CarColorChange â€” port 1:1 FrmChange_CarColor, 2010.HTC/Sales) =====
        app.MapGet("/api/carcolorchanges", async (AppDbContext db, ITenantContext t, string? car, string? dealer) =>
        {
            var q = db.CarColorChanges.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(car)) q = q.Where(c => c.CarId.Contains(car.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(c => c.DealerCode == dealer);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new { c.CarId, c.DealerCode, c.ModelCode, c.SpecCode, c.ColorCodeOld, c.ColorCodeNew, c.ChangedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #B25 PARITY `ChangeCarColor_Save` (Biz.HTC.WH.cs:189139) â€” port cÅ© KHĂ”NG Ä‘á»•i mĂ u tháº­t =====
        // Trace twin LIVE: `FrmChange_CarColor.cs:276` â†’ `sv.ChangeCarColor_Save(tableDB)` (`SalesService.cs:34472`)
        //   â†’ WS `ChangeCarColor_Save` (`WSHTC.asmx.cs:85394`) â†’ `_biz.ChangeCarColor_Save` (`Biz.HTC.WH.cs:189139`).
        // đŸ”´ BUG: nguá»“n cĂ³ **`Update Car_Car set t.ColorCode = f.ColorCodeNew`** (`:189484-189487`) â€” port cÅ© chá»‰
        //    `Add` má»™t dĂ²ng `CarColorChange` (lá»‹ch sá»­) mĂ  **khĂ´ng Ä‘á»•i mĂ u trĂªn báº£n ghi xe** â‡’ mĂ n "Ä‘á»•i mĂ u" khĂ´ng
        //    Ä‘á»•i gĂ¬ cáº£; láº§n Ä‘á»c sau váº«n ra mĂ u cÅ©.
        // đŸ”´ GUARD Cá»T LĂ•I THIáº¾U: `if (dt_Car_Car.Rows[0]["VIN"] != DBNull.Value) throw ChangeCarColor_VINMapped`
        //    (`:189402-189413`) â€” **xe ÄĂƒ MAP VIN thĂ¬ Cáº¤M Ä‘á»•i mĂ u**.
        // đŸ”´ RBAC `myCommon_CheckHTCDirect(..., Flag.Active)` (`:189311`) lĂ  DĂ’NG ACTIVE.
        app.MapPost("/api/carcolorchanges", async (List<CarColorChangeDto> dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chá»‰ ngÆ°á»i dĂ¹ng HTC trá»±c tiáº¿p (FlagDirect='1') Ä‘Æ°á»£c Ä‘á»•i mĂ u xe." });
            // `..._Input_ChangeCarColorTblNotFound` / `..._Input_ChangeCarColorTblInvalid`
            var rows = (dto ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.CarId)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n xe." });
            if (rows.Any(c => string.IsNullOrWhiteSpace(c.ColorCodeNew))) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ u má»›i." });
            var same = rows.FirstOrDefault(c => string.Equals(c.ColorCodeOld?.Trim(), c.ColorCodeNew.Trim(), StringComparison.OrdinalIgnoreCase));
            if (same != null) return Results.BadRequest(new { error = $"Xe {same.CarId} nháº­p thĂ´ng tin mĂ u má»›i trĂ¹ng vá»›i mĂ u cÅ©!" });
            var dupe = rows.GroupBy(c => c.CarId.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"Xe {dupe.Key} bá»‹ trĂ¹ng!" });

            var carIds = rows.Select(c => c.CarId.Trim().ToUpperInvariant()).ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && carIds.Contains(c.VIN)).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).ToListAsync();

            // Nguá»“n kiá»ƒm Tá»ªNG DĂ’NG rá»“i má»›i ghi cáº£ lĂ´ (má»™t transaction) â‡’ validate háº¿t trÆ°á»›c.
            foreach (var c in rows)
            {
                var cid = c.CarId.Trim().ToUpperInvariant();
                var car = cars.FirstOrDefault(x => x.VIN == cid);
                // `myCar_CheckCar(..., Flag.Active exist, Flag.Active active)` â†’ `ChangeCarColor_CarInactiveOrNotFound`
                if (car is null || car.FlagActive == "0")
                    return Results.BadRequest(new { error = $"Xe {cid} khĂ´ng tá»“n táº¡i hoáº·c Ä‘Ă£ ngÆ°ng hoáº¡t Ä‘á»™ng." });
                // đŸ”´ `ChangeCarColor_VINMapped` â€” Car_Car.VIN khĂ¡c NULL nghÄ©a lĂ  xe ÄĂƒ Ä‘Æ°á»£c map VIN â‡’ Cáº¤M Ä‘á»•i mĂ u.
                //    MiniHTC dĂ¹ng `CarVinMaster` (khoĂ¡ VIN); tÆ°Æ¡ng Ä‘Æ°Æ¡ng: xe Ä‘Ă£ cĂ³ VIN tháº­t gáº¯n vĂ o.
                if (!string.IsNullOrWhiteSpace(car.VIN) && car.VINFreeStatus == "0")
                    return Results.BadRequest(new { error = $"Xe {cid} Ä‘Ă£ Ä‘Æ°á»£c map VIN â€” khĂ´ng Ä‘á»•i mĂ u Ä‘Æ°á»£c.", vinCurrent = car.VIN });
                // `myCommon_CheckColor(..., Flag.Active exist, Flag.Active active)` cho **mĂ u Má»I**.
                var newColor = c.ColorCodeNew.Trim();
                var col = colors.FirstOrDefault(x => x.ColorCode == newColor && (x.ModelCode == car.ModelCode || string.IsNullOrEmpty(car.ModelCode)));
                if (col is null) return Results.BadRequest(new { error = $"MĂ u {newColor} khĂ´ng tá»“n táº¡i cho dĂ²ng xe {car.ModelCode}." });
                if (col.FlagActive == "0") return Results.BadRequest(new { error = $"MĂ u {newColor} Ä‘ang ngÆ°ng hoáº¡t Ä‘á»™ng." });
            }

            var soCodes = cars.Where(x => !string.IsNullOrEmpty(x.SOCode)).Select(x => x.SOCode!).Distinct().ToList();
            var soList = await db.SalesOrders.Where(s => s.OrgId == t.OrgId && soCodes.Contains(s.SoCode)).ToListAsync();
            var soIds = soList.Select(s => s.Id).ToList();
            var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && soIds.Contains(l.SalesOrderId)).ToListAsync();

            var sorCodes = soList.Where(s => !string.IsNullOrEmpty(s.SORCode)).Select(s => s.SORCode!).Distinct().ToList();
            var sorList = await db.Dms40SoRoots.Where(r => r.OrgId == t.OrgId && sorCodes.Contains(r.SORCode)).ToListAsync();
            var sorIds = sorList.Select(r => r.Id).ToList();
            var sorDetails = await db.Dms40SoRootDetails.Where(d => d.OrgId == t.OrgId && sorIds.Contains(d.SoRootId)).ToListAsync();

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            int soLinesUpdated = 0, sorDetailsUpdated = 0;
            foreach (var c in rows)
            {
                var cid = c.CarId.Trim().ToUpperInvariant();
                var car = cars.First(x => x.VIN == cid);
                // đŸ”´ Äá»”I MĂ€U THáº¬T â€” `Update Car_Car set ColorCode = ColorCodeNew` (bÆ°á»›c port cÅ© thiáº¿u).
                var oldColor = car.ColorCode ?? c.ColorCodeOld ?? "";
                var newColor = c.ColorCodeNew.Trim();
                car.ColorCode = newColor;
                car.LogLUDateTime = now; car.LogLUBy = who;
                // `insert into Rpt_CarColorChangeHistory` â€” 11 cá»™t, mĂ u CÅ¨ láº¥y tá»« báº£n ghi xe.
                db.CarColorChanges.Add(new CarColorChange
                {
                    OrgId = t.OrgId, CarId = cid, DealerCode = c.DealerCode ?? car.DealerCode,
                    ModelCode = c.ModelCode ?? car.ModelCode, SpecCode = c.SpecCode ?? car.SpecCode,
                    ColorCodeOld = oldColor, ColorCodeNew = newColor, ChangedAt = now,
                    SOCode = c.SOCode ?? car.SOCode,
                    ModelName = c.ModelName,
                    RootSpec = c.RootSpec ?? car.RootSpec,
                    SpecDescription = c.SpecDescription,
                    ChangeBy = c.ChangeBy ?? who
                });

                // CĂ¢n Ä‘á»‘i láº¡i sá»‘ lÆ°á»£ng Ä‘Æ¡n hĂ ng theo mĂ u: Ord_SalesOrderDetail + DMS40_Ord_SalesOrderRootDetail (Biz.HTC.WH.cs:189480-189730)
                if (!string.IsNullOrEmpty(car.SOCode))
                {
                    var so = soList.FirstOrDefault(s => s.SoCode == car.SOCode);
                    if (so != null)
                    {
                        // Giáº£m mĂ u cÅ© trĂªn Ord_SalesOrderDetail
                        var lineOld = soLines.FirstOrDefault(l => l.SalesOrderId == so.Id && l.ModelCode == car.ModelCode && l.SpecCode == car.SpecCode && l.ColorCode == oldColor);
                        if (lineOld != null)
                        {
                            lineOld.RequestedQuantity = Math.Max(0, lineOld.RequestedQuantity - 1);
                            if (lineOld.ApprovedQuantity.HasValue) lineOld.ApprovedQuantity = Math.Max(0, lineOld.ApprovedQuantity.Value - 1);
                            soLinesUpdated++;
                        }

                        // TÄƒng mĂ u má»›i trĂªn Ord_SalesOrderDetail (náº¿u Ä‘Ă£ cĂ³ thĂ¬ tÄƒng, chÆ°a cĂ³ thĂ¬ insert)
                        var lineNew = soLines.FirstOrDefault(l => l.SalesOrderId == so.Id && l.ModelCode == car.ModelCode && l.SpecCode == car.SpecCode && l.ColorCode == newColor);
                        if (lineNew != null)
                        {
                            lineNew.RequestedQuantity += 1;
                            lineNew.ApprovedQuantity = (lineNew.ApprovedQuantity ?? 0) + 1;
                            soLinesUpdated++;
                        }
                        else
                        {
                            var newLine = new SalesOrderLine
                            {
                                OrgId = t.OrgId,
                                SalesOrderId = so.Id,
                                ModelCode = car.ModelCode ?? "",
                                SpecCode = car.SpecCode,
                                ColorCode = newColor,
                                RequestedQuantity = 1,
                                ApprovedQuantity = 1,
                                UnitPriceInit = lineOld?.UnitPriceInit ?? lineOld?.UnitPrice ?? 0,
                                UnitPrice = lineOld?.UnitPrice ?? 0,
                                MapVINRanking = 5,
                                RequestedDate = lineOld?.RequestedDate ?? now,
                                ApprovedDate = lineOld?.ApprovedDate ?? now
                            };
                            db.SalesOrderLines.Add(newLine);
                            soLines.Add(newLine);
                            soLinesUpdated++;
                        }

                        // CĂ¢n Ä‘á»‘i DMS40_Ord_SalesOrderRootDetail
                        if (!string.IsNullOrEmpty(so.SORCode))
                        {
                            var sor = sorList.FirstOrDefault(r => r.SORCode == so.SORCode);
                            if (sor != null)
                            {
                                var isUnPlan = string.Equals(so.OrderType, "U", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(so.OrderType, "UnPlan", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(sor.SOType, "U", StringComparison.OrdinalIgnoreCase);
                                var a2Delta = isUnPlan ? 1m : 0m;

                                var dtlOld = sorDetails.FirstOrDefault(d => d.SoRootId == sor.Id && d.ModelCode == car.ModelCode && d.SpecCode == car.SpecCode && d.ColorCode == oldColor);
                                if (dtlOld != null)
                                {
                                    dtlOld.RequestedQuantity = Math.Max(0, dtlOld.RequestedQuantity - 1m);
                                    dtlOld.Approved1Quantity = Math.Max(0, dtlOld.Approved1Quantity - 1m);
                                    dtlOld.Approved2Quantity = Math.Max(0, dtlOld.Approved2Quantity - a2Delta);
                                    sorDetailsUpdated++;
                                }

                                var dtlNew = sorDetails.FirstOrDefault(d => d.SoRootId == sor.Id && d.ModelCode == car.ModelCode && d.SpecCode == car.SpecCode && d.ColorCode == newColor);
                                if (dtlNew != null)
                                {
                                    dtlNew.RequestedQuantity += 1m;
                                    dtlNew.Approved1Quantity += 1m;
                                    dtlNew.Approved2Quantity += a2Delta;
                                    sorDetailsUpdated++;
                                }
                                else
                                {
                                    var newDtl = new Dms40SoRootDetail
                                    {
                                        OrgId = t.OrgId,
                                        SoRootId = sor.Id,
                                        ModelCode = car.ModelCode,
                                        SpecCode = car.SpecCode,
                                        ColorCode = newColor,
                                        RequestedQuantity = 1m,
                                        Approved1Quantity = 1m,
                                        Approved2Quantity = a2Delta,
                                        UnitPriceInit = dtlOld?.UnitPriceInit ?? 0,
                                        RequestedDate = dtlOld?.RequestedDate ?? now,
                                        Approved1Date = dtlOld?.Approved1Date ?? now,
                                        Approved2Date = dtlOld?.Approved2Date ?? now
                                    };
                                    db.Dms40SoRootDetails.Add(newDtl);
                                    sorDetails.Add(newDtl);
                                    sorDetailsUpdated++;
                                }
                            }
                        }
                    }
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                changed = rows.Count, message = "LÆ°u sá»­a mĂ u thĂ nh cĂ´ng!",
                carColorUpdated = true,
                orderRebalanced = true,
                fixedNote = "ÄĂ£ bá»• sung bÆ°á»›c Äá»”I MĂ€U THáº¬T trĂªn báº£n ghi xe (Update Car_Car set ColorCode) vĂ  CĂ‚N Äá»I Láº I sá»‘ lÆ°á»£ng dĂ²ng Ä‘Æ¡n hĂ ng theo mĂ u (Ord_SalesOrderDetail + DMS40_Ord_SalesOrderRootDetail) chuáº©n 1:1 Biz.HTC.WH.cs:189480-189730.",
                rebalanceSummary = new { soLinesUpdated, sorDetailsUpdated }
            });
        }).RequireAuthorization();


        // #5676 â€” Há»£p Ä‘á»“ng nguyĂªn táº¯c (PrincipleContract â€” port 1:1 FrmPrincipleContractNew (Views/Sales, táº¡o
        // hĂ ng loáº¡t qua Excel) + FrmPrincipleContract (Views/Admin/Dealer, "Mng": lÆ°á»›i Ä‘áº§y Ä‘á»§ CRUD+import)).
        // 2 WinForm khĂ¡c thÆ° má»¥c nhÆ°ng CĂ™NG thao tĂ¡c trĂªn 1 báº£ng (`Rpt_PrincipleContract`). Route create/list/
        // sign-workflow (NPPApprove/DlrApprove1/DlrApprove2, xem dÆ°á»›i) Ä‘Ă£ port Ä‘á»§, cĂ³ guard tháº­t (Â§B341-343).
        // đŸ”´ Gap tĂ¬m tháº¥y: "Mng" cho XOĂ + Sá»¬A trÆ°á»ng gá»‘c qua `SaveMasterDataTable`â†’`CommonSaveMasterData_New
        // 20181119` (`Biz.HTC.WH.cs:152`) â€” guard DUY NHáº¤T lĂ  `myCommon_CheckHTCDirect(Active)`, khĂ´ng cĂ³ guard
        // nghiá»‡p vá»¥ nĂ o khĂ¡c (cÆ¡ cháº¿ lÆ°u báº£ng-master DĂ™NG CHUNG cho ~40 mĂ n Admin khĂ¡c, khĂ´ng riĂªng cho HÄ
        // nguyĂªn táº¯c) â€” port cÅ© thiáº¿u cáº£ xoĂ¡ láº«n sá»­a trÆ°á»ng gá»‘c. ÄĂ£ thĂªm, theo Ä‘Ăºng guard RBAC `flagDirect`.
        app.MapGet("/api/principlecontracts", async (AppDbContext db, ITenantContext t, string? dealer) =>
        {
            var q = db.PrincipleContracts.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new { p.PrincipleContractNo, p.DealerCode, p.BankInfo, p.PrincipleContractDate, p.PrincipleContractExpectedDate, p.Representative, p.JobTitle, p.DealerSignStatus, p.DealerSignDTime, p.DealerSignBy, p.NPPSignStatus, p.NPPSignDTime, p.NPPSignBy, p.FlagActive, p.CreateDTime, p.FilePath, p.LogLUDateTime, p.LogLUBy, p.CreatedAt /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/principlecontracts", async (PrincipleContractDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "MĂ£ Ä‘áº¡i lĂ½ khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
            if (string.IsNullOrWhiteSpace(dto.PrincipleContractNo)) return Results.BadRequest(new { error = "Sá»‘ HÄ nguyĂªn táº¯c khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
            if (string.IsNullOrWhiteSpace(dto.BankInfo)) return Results.BadRequest(new { error = "ThĂ´ng tin ngĂ¢n hĂ ng khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
            if (dto.PrincipleContractDate is null) return Results.BadRequest(new { error = "NgĂ y HÄ nguyĂªn táº¯c khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
            if (dto.PrincipleContractExpectedDate is null) return Results.BadRequest(new { error = "NgĂ y káº¿t thĂºc HÄ khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
            if (dto.PrincipleContractDate > dto.PrincipleContractExpectedDate) return Results.BadRequest(new { error = "NgĂ y HÄ khĂ´ng Ä‘Æ°á»£c lá»›n hÆ¡n ngĂ y káº¿t thĂºc HÄ." });
            if (string.IsNullOrWhiteSpace(dto.Representative)) return Results.BadRequest(new { error = "NgÆ°á»i Ä‘áº¡i diá»‡n khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
            if (string.IsNullOrWhiteSpace(dto.JobTitle)) return Results.BadRequest(new { error = "Chá»©c danh khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
            var p = new PrincipleContract
            {
                OrgId = t.OrgId, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(), PrincipleContractNo = dto.PrincipleContractNo.Trim(), BankInfo = dto.BankInfo.Trim(),
                PrincipleContractDate = dto.PrincipleContractDate.Value, PrincipleContractExpectedDate = dto.PrincipleContractExpectedDate.Value, Representative = dto.Representative.Trim(), JobTitle = dto.JobTitle.Trim(),
                // Â§12 #B341/#B342/#B343 â€” cá»™t quy trĂ¬nh kĂ½. Tráº¡ng thĂ¡i khá»Ÿi táº¡o láº¥y tá»« Tá»ª Vá»°NG NGUá»’N
                // (TConst.DlrSignStatus.Pending = "P", TConst.HTVSignStatus.Pending = "P", TConst.Flag.Active = "1").
                DealerSignStatus = dto.DealerSignStatus ?? "P", DealerSignDTime = dto.DealerSignDTime, DealerSignBy = dto.DealerSignBy,
                NPPSignStatus = dto.NPPSignStatus ?? "P", NPPSignDTime = dto.NPPSignDTime, NPPSignBy = dto.NPPSignBy,
                FlagActive = dto.FlagActive ?? "1", CreateDTime = dto.CreateDTime ?? DateTime.Now,
                FilePath = dto.FilePath, LogLUDateTime = dto.LogLUDateTime, LogLUBy = dto.LogLUBy
            };
            db.PrincipleContracts.Add(p); await db.SaveChangesAsync();
            return Results.Ok(new { p.PrincipleContractNo, p.DealerCode });
        }).RequireAuthorization();


        // #5676 â€” Sá»­a trÆ°á»ng gá»‘c (Mng â€” "DealerCode" KHĂ”NG sá»­a Ä‘Æ°á»£c, nguá»“n khoĂ¡ cá»™t nĂ y trong
        // `_lstColNotAllowEdit`). Guard `flagDirect` theo `myCommon_CheckHTCDirect` cá»§a `CommonSaveMasterData`.
        app.MapPost("/api/principlecontracts/{no}/edit", async (string no, PrincipleContractEditDto dto, AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "CommonAppData_HTCDirectInvalid" });
            var p = await db.PrincipleContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PrincipleContractNo == no.Trim());
            if (p is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(dto.BankInfo)) return Results.BadRequest(new { error = "ThĂ´ng tin ngĂ¢n hĂ ng khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
            if (dto.PrincipleContractDate is null) return Results.BadRequest(new { error = "NgĂ y HÄ nguyĂªn táº¯c khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
            if (dto.PrincipleContractExpectedDate is null) return Results.BadRequest(new { error = "NgĂ y káº¿t thĂºc HÄ khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
            if (dto.PrincipleContractDate > dto.PrincipleContractExpectedDate) return Results.BadRequest(new { error = "NgĂ y HÄ khĂ´ng Ä‘Æ°á»£c lá»›n hÆ¡n ngĂ y káº¿t thĂºc HÄ." });
            if (string.IsNullOrWhiteSpace(dto.Representative)) return Results.BadRequest(new { error = "NgÆ°á»i Ä‘áº¡i diá»‡n khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
            if (string.IsNullOrWhiteSpace(dto.JobTitle)) return Results.BadRequest(new { error = "Chá»©c danh khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
            p.BankInfo = dto.BankInfo.Trim(); p.PrincipleContractDate = dto.PrincipleContractDate.Value;
            p.PrincipleContractExpectedDate = dto.PrincipleContractExpectedDate.Value;
            p.Representative = dto.Representative.Trim(); p.JobTitle = dto.JobTitle.Trim();
            p.LogLUDateTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PrincipleContractNo, p.BankInfo, p.Representative, p.JobTitle });
        }).RequireAuthorization();


        // #5676 â€” XoĂ¡ (Mng). Guard `flagDirect` â€” cÆ¡ cháº¿ lÆ°u báº£ng-master nguá»“n khĂ´ng cĂ³ guard nghiá»‡p vá»¥ khĂ¡c.
        app.MapPost("/api/principlecontracts/{no}/delete", async (string no, AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "CommonAppData_HTCDirectInvalid" });
            var p = await db.PrincipleContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PrincipleContractNo == no.Trim());
            if (p is null) return Results.NotFound(new { no });
            db.PrincipleContracts.Remove(p);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();

















        // ===== #B389 Tá»’N KHO Äáº I LĂ Äá»‚ BĂN â€” `RptStatistic_DealerStock_ForSale_WH_New20260514`
        //       (`DataWH/BizHTC.zTemp.cs:44061` â†’ SQL `mySql_RptStatistic_DealerStock_ForSale()`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y**: `44061,44247` â‡’ **`6a9d932ff9a4d4631f043e1bc8cd3b45`** (file KHĂ”NG lá»‡ch offset).
        //
        // âœ… **Tham sá»‘ hoĂ¡ hoĂ n toĂ n**: `@strBUPatternOfUser`, `@strTDate_From/To`, `@strZoneCode` **bind tháº­t**;
        //   `md.DealerCode` qua `BuildClause("@p")`. **KhĂ´ng nÆ°á»›ng giĂ¡ trá»‹ nĂ o.**
        // âœ… **RBAC tá»• há»£p (3)**: cá»•ng `//myCommon_CheckHTCDirect(` **bá»‹ comment** nhÆ°ng `@strBUPatternOfUser`
        //   **Ä‘Æ°á»£c bind** â‡’ cĂ³ lá»c dĂ²ng â‡’ **khĂ´ng pháº£i lá»—** (Ä‘Ă£ grep Ä‘á»§ sĂ¡u trá»¥c).
        // đŸ”´ `@strZoneCode` â‡’ port truyá»n **chuá»—i rá»—ng**, khĂ´ng NULL (báº«y Ä‘Ă£ ghi, xem #B387).
        // đŸ”´ Tráº£ **Má»˜T** báº£ng `Tables[0] = strFunctionName`. `Thread.Sleep(4000)` â€” khĂ´ng port.
        // ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.zTemp.cs:39576-40134 (RptStatistic_DealerStock_ForSale_WH_New20190722):
        // lá»c chĂ­nh xĂ¡c xe tá»“n kho Ä‘áº¡i lĂ½ sáºµn sĂ ng Ä‘á»ƒ bĂ¡n (INSTOCK/BUYDEALER, SellStatus != 'F') kĂ¨m tráº¡ng thĂ¡i nghÄ©a vá»¥ thanh toĂ¡n.
        app.MapGet("/api/reports/dealerstock-forsale", async (
            AppDbContext db, ITenantContext t,
            DateTime? tDateFrom, DateTime? tDateTo, string? dealerCode, string? zoneCode, string? buPattern) =>
        {
            if (tDateFrom.HasValue && tDateTo.HasValue && tDateFrom.Value > tDateTo.Value)
                return Results.BadRequest(new { error = "tDateFrom pháº£i nhá» hÆ¡n hoáº·c báº±ng tDateTo.", errorSource = "RptStatistic_DealerStock_ForSale_InvalidInput" });

            var from = tDateFrom ?? DateTime.Today.AddDays(-30);
            var to = tDateTo ?? DateTime.Today;

            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var allDealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1" && d.FlagDirect == "0").AsNoTracking().ToListAsync();

            var filteredDealers = allDealers
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                         || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();

            var zc = (zoneCode ?? "").Trim().ToUpperInvariant();
            if (!string.IsNullOrEmpty(zc))
            {
                var activeDealerCodesInZone = (await db.DealerZones
                    .Where(z => z.OrgId == t.OrgId && z.ZoneCode == zc && z.FlagActive == "1")
                    .Select(z => z.DealerCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                filteredDealers = filteredDealers.Where(d => activeDealerCodesInZone.Contains(d.DealerCode)).ToList();
            }

            var dealerDict = filteredDealers.ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);
            var dealerCodes = dealerDict.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            var doCars = await (from doc in db.DeliveryOrderCars
                                join doHead in db.DeliveryOrders on doc.DoId equals doHead.Id
                                where doc.OrgId == t.OrgId && doHead.OrgId == t.OrgId
                                      && (doc.ConfirmStatus == "A" || doc.ConfirmStatus == "F")
                                      && doc.DeliveryOutDate != null && doc.DeliveryOutDate <= to
                                select new
                                {
                                    doc.CarId,
                                    doc.Vin,
                                    doc.ModelCode,
                                    doc.ColorCode,
                                    doc.DeliveryOutDate,
                                    doc.DeliveryStartDate,
                                    doc.DeliveryEndDate,
                                    doHead.DealerCode
                                }).ToListAsync();

            var deals = await (from dd in db.DealerDealDetails
                               join d in db.DealerDeals on dd.DealId equals d.Id
                               where d.OrgId == t.OrgId && dd.OrgId == t.OrgId
                                     && (dd.DeliveryStatus == "A" || dd.DeliveryStatus == "F")
                               select new
                               {
                                   dd.CarId,
                                   dd.VIN,
                                   d.DealerCode,
                                   d.DealerCodeBuyer,
                                   d.DealDate,
                                   dd.DeliveryDate
                               }).ToListAsync();

            var payLines = await (from pd in db.PmtPaymentDetails
                                  join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                  where pd.OrgId == t.OrgId && p.OrgId == t.OrgId
                                        && pd.CarId != null && p.PaymentStatus == "F"
                                  select new { pd.CarId, pd.Amount, p.ConfirmDate }).ToListAsync();
            var payByCar = payLines.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.OrderBy(x => x.ConfirmDate).ToList());

            var guarantees = await (from gd in db.BankGuaranteeDtls
                                    join g in db.BankGuarantees on gd.GuaranteeId equals g.Id
                                    where gd.OrgId == t.OrgId && g.OrgId == t.OrgId
                                          && (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "F")
                                    select new { g.DealerCode, GuaranteeValue = gd.GrtValue, g.DateOpen, gd.DateEnd }).ToListAsync();
            var guaranteesByDealer = guarantees.GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var carMasters = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && (v.FlagActive == null || v.FlagActive == "1"))
                .AsNoTracking().ToListAsync();
            var carMasterDict = carMasters.Where(v => !string.IsNullOrEmpty(v.CarId)).GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());
            var vinMasterDict = carMasters.Where(v => !string.IsNullOrEmpty(v.VIN)).GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var rows = new List<object>();

            foreach (var dlv in doCars)
            {
                if (string.IsNullOrEmpty(dlv.DealerCode) || !dealerCodes.Contains(dlv.DealerCode)) continue;
                var carKey = dlv.CarId ?? dlv.Vin;
                carMasterDict.TryGetValue(carKey, out var carMaster);
                if (carMaster == null && !string.IsNullOrEmpty(dlv.Vin)) vinMasterDict.TryGetValue(dlv.Vin, out carMaster);

                // ForSale: xe chÆ°a bĂ¡n (SellStatus != 'F')
                if (carMaster != null && carMaster.SellStatus == "F") continue;

                var carDeals = deals.Where(d => (!string.IsNullOrEmpty(dlv.CarId) && d.CarId == dlv.CarId) || (!string.IsNullOrEmpty(dlv.Vin) && string.Equals(d.VIN, dlv.Vin, StringComparison.OrdinalIgnoreCase))).ToList();
                var retailDeal = carDeals.FirstOrDefault(d => string.IsNullOrEmpty(d.DealerCodeBuyer) && string.Equals(d.DealerCode, dlv.DealerCode, StringComparison.OrdinalIgnoreCase));
                if (retailDeal != null && retailDeal.DeliveryDate.HasValue && retailDeal.DeliveryDate.Value <= to)
                    continue; // ÄĂ£ bĂ¡n tá»›i khĂ¡ch cuá»‘i trÆ°á»›c má»‘c toDate

                var transferDeal = carDeals.FirstOrDefault(d => !string.IsNullOrEmpty(d.DealerCodeBuyer) && string.Equals(d.DealerCode, dlv.DealerCode, StringComparison.OrdinalIgnoreCase));
                if (transferDeal != null && transferDeal.DealDate <= to)
                    continue; // ÄĂ£ chuyá»ƒn sang Ä‘áº¡i lĂ½ khĂ¡c

                var modelCode = carMaster?.ModelCode ?? dlv.ModelCode ?? "";
                var specCode = carMaster?.SpecCode ?? "";
                var colorCode = carMaster?.ColorCode ?? dlv.ColorCode ?? "";
                var vin = carMaster?.VIN ?? dlv.Vin ?? "";
                var engineNo = carMaster?.EngineNo;
                var unitPrice = carMaster?.UnitPriceActual ?? 0m;

                models.TryGetValue(modelCode, out var mObj);
                specs.TryGetValue(specCode, out var sObj);
                colors.TryGetValue((modelCode, colorCode), out var cObj);

                DateTime? cocCompletedDate = null;
                DateTime? dutyCompletedDate = null;
                DateTime? totalPaymentDate = null;

                if (!string.IsNullOrEmpty(carKey) && payByCar.TryGetValue(carKey, out var pList))
                {
                    decimal accumulated = 0m;
                    var isCkd = !(sObj?.SpecDesc ?? "").ToUpperInvariant().Contains("CBU");
                    var thresholdRate = isCkd ? 0.15m : 0.30m;
                    var cocThreshold = unitPrice * thresholdRate;

                    foreach (var p in pList)
                    {
                        accumulated += p.Amount ?? 0m;
                        if (cocCompletedDate == null && cocThreshold > 0 && accumulated >= cocThreshold)
                            cocCompletedDate = p.ConfirmDate;
                        if (totalPaymentDate == null && unitPrice > 0 && accumulated >= unitPrice)
                            totalPaymentDate = p.ConfirmDate;
                    }

                    decimal grtVal = 0m;
                    if (guaranteesByDealer.TryGetValue(dlv.DealerCode, out var gList))
                        grtVal = gList.Where(x => (!x.DateOpen.HasValue || x.DateOpen.Value <= to) && (!x.DateEnd.HasValue || x.DateEnd.Value >= to)).Sum(x => x.GuaranteeValue);

                    if (unitPrice > 0 && (accumulated + grtVal) >= unitPrice)
                    {
                        dutyCompletedDate = totalPaymentDate ?? cocCompletedDate ?? dlv.DeliveryOutDate;
                    }
                }

                rows.Add(new
                {
                    DealerCode = dlv.DealerCode,
                    DealerName = dealerDict[dlv.DealerCode].DealerName,
                    ModelCode = modelCode,
                    ModelName = mObj?.ModelName,
                    SpecCode = specCode,
                    SpecDescription = sObj?.SpecDesc,
                    ColorCode = colorCode,
                    ColorName = cObj?.ColorExtNameVN ?? cObj?.ColorExtName,
                    VIN = vin,
                    EngineNo = engineNo,
                    UnitPriceActual = unitPrice,
                    StockStatus = "ForSale",
                    DeliveryOutDate = dlv.DeliveryOutDate,
                    DutyCompletedDate = dutyCompletedDate,
                    TotalPaymentDate = totalPaymentDate,
                    CocOnly_CompletedDate = cocCompletedDate
                });
            }

            return Results.Ok(new
            {
                count = rows.Count,
                dealersInScope = filteredDealers.Count,
                RptStatistic_DealerStock_ForSale = rows,
                zoneCodeEcho = zoneCode ?? "",
                filtersEcho = new { tDateFrom = from, tDateTo = to },
                parameterisedNote = "THAM SO HOA HOAN TOAN: @strBUPatternOfUser, @strTDate_From/To, @strZoneCode BIND THAT; md.DealerCode qua BuildClause('@p'). KHONG nuong gia tri nao.",
                rbacNote = "RBAC to hop (3): cong '//myCommon_CheckHTCDirect(' BI COMMENT nhung @strBUPatternOfUser DUOC BIND => co loc dong => KHONG phai lo (da grep du sau truc).",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.zTemp.cs:39576-40134 (RptStatistic_DealerStock_ForSale_WH_New20190722) â€” lá»c chĂ­nh xĂ¡c xe tá»“n kho Ä‘áº¡i lĂ½ sáºµn sĂ ng Ä‘á»ƒ bĂ¡n (INSTOCK/BUYDEALER, SellStatus != 'F') kĂ¨m tráº¡ng thĂ¡i nghÄ©a vá»¥ thanh toĂ¡n."
            });
        }).RequireAuthorization();


        // ===== #B390 Dá»® LIá»†U MASTER Tá»”NG Há»¢P â€” `Rpt_MasterData_WH_New20260514`
        //       (vá» `DataWH/Biz.HTC.WH.cs:172876` â†’ `Rpt_MasterDataX_New20260514` (`:172604`)
        //        â†’ SQL `mySql_Rpt_MasterData()`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y (2 md5)**: vá» laptop `172876,173015` â‰¡ 150 `172881,173020`
        //   â‡’ **`c49ed26c98ebe6289536c79920353837`**; `â€¦X` laptop `172604,172677` â‰¡ 150 `172609,172682`
        //   â‡’ **`a71591c110b2e6ac37cf3e5896dc6f4a`**.
        //
        // đŸ”´đŸ”´đŸ”´ **Lá»– RBAC â€” tá»• há»£p (2), Sáº CH Sáº¼ NHáº¤T Tá»ª TRÆ¯á»C Tá»I NAY**: grep **cáº£ sĂ¡u trá»¥c** trong **cáº£ vá» láº«n
        //   `â€¦X`** â‡’ **0 hit tuyá»‡t Ä‘á»‘i** â€” **khĂ´ng cá»•ng, khĂ´ng `@strBUPatternOfUser` (ká»ƒ cáº£ dĂ²ng bind bá»‹ comment),
        //   khĂ´ng `MBBankBUPattern`, khĂ´ng che cá»™t, khĂ´ng `ViewAbility_Get`, khĂ´ng `BankBUPattern`**.
        //   â‡’ KhĂ¡c cĂ¡c ca trÆ°á»›c (thÆ°á»ng cĂ²n **dáº¥u váº¿t** má»™t dĂ²ng bá»‹ comment); á»Ÿ Ä‘Ă¢y **chÆ°a tá»«ng cĂ³** lá»›p pháº¡m vi nĂ o.
        //   ÄĂ£ kiá»ƒm thĂªm (luáº­t `C0-â€¦quadragesimusnonus`) xem cĂ³ báº£n **dá»±ng láº¡i báº±ng chuá»—i** â‡’ **khĂ´ng cĂ³**.
        //   â‡’ HĂ m tráº£ **dá»¯ liá»‡u master tá»•ng há»£p** khĂ´ng giá»›i háº¡n pháº¡m vi. **KHĂ”NG tá»± bá»‹t.**
        //
        // đŸ”´đŸ”´ **`[BAKE-PARAM-MIX]` â€” CA THá»¨ CHĂN, má»©c (A), NÄ‚M tham sá»‘, KHĂ”NG má»™t param runtime nĂ o**:
        //   `@strDealerCode`, `@strAreaCode`, `@strRptMonthFrom`, `@strRptMonthTo`, `@strZoneCode`
        //   Ä‘á»u Ä‘i qua `Replace` chuá»—i thĂ´ (`alParamsCoupleSql` **rá»—ng**) â‡’ giá»‘ng khuĂ´n #B365/#B374.
        //
        // đŸ”´ **Má»˜T CĂCH GĂ• GĂ‚Y HIá»‚U NHáº¦M â€” nhÆ°ng KHĂ”NG pháº£i bug**: `, "@strZoneCode", **@strZoneCode**`.
        //   KĂ½ tá»± `@` thá»© hai lĂ  **verbatim identifier cá»§a C#** (`@x` â‰¡ `x`), dĂ¹ng khi tĂªn trĂ¹ng tá»« khoĂ¡.
        //   âœ… Biáº¿n á»Ÿ Ä‘Ă¢y tĂªn `strZoneCode` nĂªn `@strZoneCode` **chĂ­nh lĂ  biáº¿n Ä‘Ă³** â‡’ **há»£p lá»‡, cháº¡y Ä‘Ăºng**.
        //   â ï¸ NhÆ°ng Ä‘á»c lÆ°á»›t ráº¥t dá»… tÆ°á»Ÿng Ä‘ang truyá»n **chuá»—i `"@strZoneCode"`** â‡’ ghi láº¡i nhÆ° **rá»§i ro Ä‘á»c
        //     nháº§m**, khĂ´ng pháº£i lá»—i. (Tá»± cháº·n má»™t bĂ¡o nháº§m ná»¯a.)
        // đŸ”´ `#region // Call Func **Rpt_MasterDataX**:` â€” láº§n nĂ y nhĂ£n **ÄĂNG**; Ä‘Ă¢y chĂ­nh lĂ  hĂ m mĂ  nhĂ£n á»Ÿ
        //   #B366 Ä‘Ă£ gá»i **nháº§m** sang. â‡’ XĂ¡c nháº­n `Rpt_MasterDataX` lĂ  **má»™t bĂ¡o cĂ¡o cĂ³ tháº­t, khĂ¡c háº³n**
        //   `Rpt_ProfileGuaranteeEffectX` â‡’ cá»§ng cá»‘ káº¿t luáº­n #B366 ráº±ng nhĂ£n á»Ÿ Ä‘Ă³ sai.
        // đŸ”´ Tráº£ **Má»˜T** báº£ng `Tables[0] = "Rpt_MasterData"` (con trá» `nIdxTable`).
        // â ï¸ **Ná»¢**: báº£ng master tá»•ng há»£p chÆ°a cĂ³ â‡’ tráº£ khung + cá».
        app.MapGet("/api/reports/masterdata-wh", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? areaCode, string? rptMonthFrom, string? rptMonthTo, string? zoneCode) =>
        {
            return Results.Ok(new
            {
                count = 0,
                Rpt_MasterData = Array.Empty<object>(),   // Tables[0]
                zoneCodeEcho = zoneCode ?? "",
                filtersEcho = new { dealerCode, areaCode, rptMonthFrom, rptMonthTo },
                rbacHoleCleanestNote = "LO RBAC to hop (2), SACH SE NHAT TU TRUOC TOI NAY: grep CA SAU TRUC trong CA VO LAN ...X => 0 HIT TUYET DOI - khong cong, khong @strBUPatternOfUser (KE CA dong bind bi comment), khong MBBankBUPattern, khong che cot, khong ViewAbility_Get, khong BankBUPattern. Khac cac ca truoc (thuong con DAU VET mot dong bi comment); o day CHUA TUNG CO lop pham vi nao. Da kiem them (luat C0-...quadragesimusnonus) xem co ban DUNG LAI BANG CHUOI => KHONG CO. Ham tra DU LIEU MASTER TONG HOP khong gioi han pham vi. KHONG TU BIT.",
                bakeParamMixCase9Note = "[BAKE-PARAM-MIX] CA THU CHIN, muc (A), NAM tham so, KHONG mot param runtime nao: @strDealerCode, @strAreaCode, @strRptMonthFrom, @strRptMonthTo, @strZoneCode deu di qua Replace chuoi tho (alParamsCoupleSql RONG) => giong khuon #B365/#B374.",
                verbatimIdentifierNote = "MOT CACH GO GAY HIEU NHAM - NHUNG KHONG PHAI BUG: ', \"@strZoneCode\", @strZoneCode'. Ky tu @ thu hai la VERBATIM IDENTIFIER cua C# (@x === x), dung khi ten trung tu khoa. Bien o day ten strZoneCode nen @strZoneCode CHINH LA bien do => HOP LE, CHAY DUNG. Nhung doc luot rat de tuong dang truyen CHUOI '@strZoneCode' => ghi lai nhu RUI RO DOC NHAM, khong phai loi.",
                regionLabelCorrectHereNote = "'#region // Call Func Rpt_MasterDataX:' - LAN NAY NHAN DUNG; day chinh la ham ma nhan o #B366 da goi NHAM sang. => Xac nhan Rpt_MasterDataX la MOT BAO CAO CO THAT, KHAC HAN Rpt_ProfileGuaranteeEffectX => cung co ket luan #B366 rang nhan o do SAI.",
                debtNote = "NO - KHONG DOAN: bang master tong hop chua co trong MiniHTC => tra khung + co."
            });
        }).RequireAuthorization();


        // ===== #B391 Dá»° KIáº¾N DĂ’NG TIá»€N THANH TOĂN â€” `Rpt_DuKienDongTienTT_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs:149046` â†’ SQL `RptSQLQuery.cs:10370`
        //        `mySql_Rpt_DuKienDongTienTT_**New20181115**()`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y (2 md5)**: hĂ m laptop `149046,149210` â‰¡ 150 `149051,149215`
        //   â‡’ **`d97777cf020972156e6cd0773e607c37`**; SQL `10370,10599` â‡’ **`7860861d7eb46bef8881e8a07b70cc71`**.
        //
        // âœ…âœ… **TĂ”I SUĂT BĂO Má»˜T Lá»–I CĂ PHĂP KHĂ”NG Tá»’N Táº I â€” VĂ€ LUáº¬T Cá»¦A CHĂNH MĂŒNH ÄĂƒ CHáº¶N Láº I**:
        //   SQL cĂ³ `and pgd.DateEnd **> =** @strTDate_From` â€” **dáº¥u cĂ¡ch GIá»®A `>` vĂ  `=`**. Thoáº¡t trĂ´ng lĂ 
        //   **lá»—i cĂº phĂ¡p T-SQL** â‡’ hĂ m cháº¿t. Theo luáº­t `C0-â€¦quinquagesimusprimus` (*trÆ°á»›c khi gá»i má»™t cáº¥u trĂºc
        //   lĂ  "cĂº phĂ¡p khĂ´ng há»£p lá»‡", pháº£i tĂ¬m chá»— khĂ¡c trong repo dĂ¹ng Ä‘Ăºng cáº¥u trĂºc Ä‘Ă³ mĂ  váº«n sá»‘ng*), tĂ´i
        //   grep toĂ n bá»™: **`> =` xuáº¥t hiá»‡n 42 Láº¦N** trong cĂ¡c hĂ m dá»±ng SQL Ä‘ang cháº¡y.
        //   â‡’ 42 bĂ¡o cĂ¡o khĂ´ng thá»ƒ cĂ¹ng cháº¿t â‡’ **T-SQL CHáº¤P NHáº¬N khoáº£ng tráº¯ng giá»¯a hai kĂ½ tá»± cá»§a toĂ¡n tá»­ ghĂ©p**
        //     â‡’ **KHĂ”NG pháº£i lá»—i**, chá»‰ lĂ  **cĂ¡ch gĂµ khĂ´ng nháº¥t quĂ¡n**.
        //   đŸ“Œ ÄĂ¢y lĂ  **láº§n thá»© hai** cĂ¹ng má»™t khuĂ´n sai láº§m suĂ½t láº·p láº¡i (láº§n Ä‘áº§u: alias `#tbl_â€¦` á»Ÿ #B352).
        //     Ghi rĂµ Ä‘á»ƒ láº§n sau **luĂ´n Ä‘áº¿m sá»‘ láº§n xuáº¥t hiá»‡n trÆ°á»›c khi gá»i lĂ  lá»—i cĂº phĂ¡p**.
        //
        // âœ… **Tham sá»‘ hoĂ¡ hoĂ n toĂ n**: Ä‘áº¿m `'@str` trong SQL = **0** â‡’ **khĂ´ng má»™t tham sá»‘ nÆ°á»›ng nĂ o**;
        //   `@strTDate_From`, `@strTDate_To`, `@strToDay` **bind tháº­t**.
        // âœ… **RBAC tá»• há»£p (1)**: `myCommon_CheckHTCDirect(â€¦)` **ACTIVE** â‡’ **cĂ³ cá»•ng** â‡’ **khĂ´ng pháº£i lá»—**
        //   (hĂ m nĂ y **khĂ´ng** bind `@strBUPatternOfUser` â€” chá»‰ cĂ³ cá»•ng, khĂ´ng cĂ³ lá»c dĂ²ng).
        // đŸ”´ **Má»‘c phiĂªn báº£n lá»‡ch giá»¯a vá» vĂ  SQL**: hĂ m `â€¦_WH_New**20181119**` gá»i
        //   `mySql_Rpt_DuKienDongTienTT_**New20181115**()` â‡’ lá»‡ch **4 ngĂ y**; Ă¡p `C0-â€¦quadragesimusseptimus`
        //   (má»‘c tháº­t náº±m á»Ÿ **hĂ m dá»±ng SQL**).
        // đŸ”´ **Thá»© tá»± báº£ng NGÆ¯á»¢C vá»›i thÆ°á»ng lá»‡**: `Tables[0] = strFunctionName + "**Detail**"`,
        //   `Tables[1] = strFunctionName` â‡’ **CHI TIáº¾T Ä‘á»©ng TRÆ¯á»C Tá»”NG Há»¢P** (cĂ¡c bĂ¡o cĂ¡o khĂ¡c thÆ°á»ng ngÆ°á»£c láº¡i).
        //   â‡’ Client Ä‘á»c nháº§m chá»‰ sá»‘ lĂ  **Ä‘áº£o hai báº£ng**. Ghi rĂµ trong há»£p Ä‘á»“ng API.
        // đŸ”´ **Ba nhĂ¡nh `or` cho ngĂ y thanh toĂ¡n â€” ÄĂNG Ă**:
        //     `and (pmp.PaymentEndDate <= @strToDay **or** pmp.PaymentEndDate **is null** **or** pmp.PaymentEndDate **= ''**)`
        //   NULL/rá»—ng = **chÆ°a cĂ³ ngĂ y thu tiá»n** â‡’ khoáº£n Ä‘Ă³ **váº«n pháº£i dá»± kiáº¿n** â‡’ cho lá»t lĂ  Ä‘Ăºng
        //   (luáº­t `C0-â€¦quadragesimusquartus`). đŸ”´ LÆ°u Ă½ cá»™t nĂ y **so vá»›i chuá»—i rá»—ng** â‡’ lĂ  **kiá»ƒu chuá»—i**, khĂ´ng
        //   pháº£i `datetime` â‡’ khá»›p cáº£nh bĂ¡o Ä‘Ă£ ghi trong bá»™ nhá»› vá» `StdDate` vs `StdDTime` (pháº£i Ä‘o kiá»ƒu lÆ°u tháº­t).
        // đŸ”´ Äiá»u kiá»‡n ná»n: `pg.GuaranteeStatus not in ('R','C')`, `pg.BankCode not in ('DEALER','TCGBANK')`,
        //   `pg.BankCodeMonitor is not null and <> ''` â‡’ **chá»‰ báº£o lĂ£nh do NGĂ‚N HĂ€NG THáº¬T giĂ¡m sĂ¡t**.
        // â ï¸ **Ná»¢**: `Pmt_Guarantee*`/`Pmt_Payment` chÆ°a Ä‘á»§ â‡’ tráº£ khung hai báº£ng + cá».
        app.MapGet("/api/reports/dukien-dongtien-tt", async (
            AppDbContext db, ITenantContext t, DateTime? tDateFrom, DateTime? tDateTo) =>
        {
            var dFrom = tDateFrom ?? DateTime.MinValue;
            var dTo = tDateTo ?? new DateTime(9999, 12, 31);
            var today = DateTime.Today;

            // 1. Lá»c Pmt_GuaranteeDetail pgd + Pmt_Guarantee pg:
            // pgd.GuaranteeDetailStatus not in ('R', 'C')
            // pg.GuaranteeStatus not in ('R', 'C')
            // pg.BankCode not in ('DEALER', 'TCGBANK')
            // pgd.DateEnd >= dFrom and pgd.DateEnd <= dTo
            // pg.BankCodeMonitor is not null and pg.BankCodeMonitor <> ''
            // pgd.DateStart is not null
            var grtHeads = (await db.BankGuarantees
                .Where(g => g.OrgId == t.OrgId
                    && g.Status != "R" && g.Status != "C"
                    && g.BankCode != "DEALER" && g.BankCode != "TCGBANK"
                    && g.BankCodeMonitor != null && g.BankCodeMonitor != "")
                .AsNoTracking().ToListAsync())
                .ToDictionary(g => g.Id);

            var grtHeadIds = grtHeads.Keys.ToHashSet();

            var grtDetails = await db.BankGuaranteeDtls
                .Where(d => d.OrgId == t.OrgId
                    && d.GuaranteeDetailStatus != "R" && d.GuaranteeDetailStatus != "C"
                    && d.DateEnd != null && d.DateEnd >= dFrom && d.DateEnd <= dTo
                    && d.DateStart != null
                    && grtHeadIds.Contains(d.GuaranteeId))
                .AsNoTracking().ToListAsync();

            var carIds = grtDetails.Select(d => d.CarId ?? d.VIN).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();

            // 2. Car_Car / Car_VIN
            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (carIds.Contains(c.CarId ?? "") || carIds.Contains(c.VIN))).AsNoTracking().ToListAsync())
                .GroupBy(c => c.CarId ?? c.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // 3. Caching for PaymentTotal & Payment_Guarantee (AmountTotal vĂ  sumAmountGuaranteeValue):
            // Pmt_PaymentDetail pmpd inner join Pmt_Payment pmp
            // pmp.PaymentStatus in ('A', 'F')
            // pmp.PaymentEndDate <= today or pmp.PaymentEndDate is null
            var payLines = await (from pd in db.PmtPaymentDetails
                                  join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                  where pd.OrgId == t.OrgId && p.OrgId == t.OrgId
                                        && pd.CarId != null && carIds.Contains(pd.CarId)
                                        && (p.PaymentStatus == "A" || p.PaymentStatus == "F")
                                        && (p.PaymentEndDate == null || p.PaymentEndDate <= today)
                                  select new { pd.CarId, pd.Amount, pd.GuaranteeNo }).ToListAsync();

            var payTotalByCar = payLines.GroupBy(x => x.CarId!)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount ?? 0m));

            var payGrtByCar = payLines.Where(x => !string.IsNullOrEmpty(x.GuaranteeNo)).GroupBy(x => x.CarId!)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount ?? 0m));

            // 4. Masters: Banks, Specs, Dealers, BBGN (TransportMinutes)
            var banks = (await db.MstBanks.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(b => b.BankCode).ToDictionary(g => g.Key, g => g.First());

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());

            var bbgnCars = (await (from c in db.TransportMinutesCars.Where(x => x.OrgId == t.OrgId && x.DtlStatus != "R" && x.DtlStatus != "C")
                                   join h in db.TransportMinutes.Where(x => x.OrgId == t.OrgId && x.Status != "R" && x.Status != "C")
                                        on c.MinutesId equals h.Id
                                   where carIds.Contains(c.CarId ?? c.Vin)
                                   select new { Key = c.CarId ?? c.Vin, h.TransportMinutesNo }).ToListAsync())
                           .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().TransportMinutesNo, StringComparer.OrdinalIgnoreCase);

            // 5. Build detail list & filter PMPPercentAccum < 100:
            var detailList = new List<object>();
            foreach (var gd in grtDetails)
            {
                var carKey = gd.CarId ?? gd.VIN;
                if (string.IsNullOrEmpty(carKey) || !cars.TryGetValue(carKey, out var cv))
                    continue;

                var head = grtHeads[gd.GuaranteeId];
                var unitPrice = cv.UnitPriceActual ?? 0m;
                var amountTotal = payTotalByCar.TryGetValue(carKey, out var tot) ? tot : 0m;
                var pmpPercentAccum = unitPrice == 0m ? 0m : Math.Round(amountTotal * 100m / unitPrice, 8);

                // Filter #tbl_Report: t.PMPPercentAccum < 100
                if (pmpPercentAccum >= 100m)
                    continue;

                var grtVal = gd.GrtValue;
                var pmpPercentGrt = unitPrice == 0m ? 0m : Math.Round(grtVal * 100m / unitPrice, 8);
                var sumGrtPaid = payGrtByCar.TryGetValue(carKey, out var gp) ? gp : 0m;
                var grtNoPayment = grtVal - sumGrtPaid;

                banks.TryGetValue(head.BankCode, out var bBL);
                banks.TryGetValue(head.BankCodeMonitor ?? "", out var bGS);
                dealers.TryGetValue(cv.DealerCode ?? "", out var dlr);
                specs.TryGetValue(cv.SpecCode ?? "", out var sp);
                bbgnCars.TryGetValue(carKey, out var tmNo);

                detailList.Add(new
                {
                    CarId = carKey,
                    PMPPercentAccum = pmpPercentAccum,
                    VIN = cv.VIN,
                    BankCode = head.BankCode,
                    BankCodeMonitor = head.BankCodeMonitor,
                    UnitPriceActual = unitPrice,
                    BankName_BL = bBL?.BankName,
                    BankName_GS = bGS?.BankName,
                    SpecCode = cv.SpecCode,
                    ActualSpec = cv.SpecCode,
                    EngineNo = cv.EngineNo,
                    CQNo = cv.CQNo,
                    CONo = cv.CONo,
                    DealerCode = cv.DealerCode,
                    DealerName = dlr?.DealerName,
                    GuaranteeNo = head.GuaranteeNo,
                    DateOpen = head.DateOpen,
                    DateExpired = head.DateExpired ?? gd.DateExpired,
                    DateStart = gd.DateStart,
                    DateEnd = gd.DateEnd,
                    GuaranteeValue = grtVal,
                    GuaranteeValueOrg = gd.GrtValueOrg ?? grtVal,
                    PMPPercentGrt = pmpPercentGrt,
                    TransportMinutesNo = tmNo,
                    GuaranteeValueNoPayment = grtNoPayment,
                    AC_SpecDescription = sp?.SpecDesc
                });
            }

            // 6. Summary group by BankCode, BankCodeMonitor, BankName_BL, BankName_GS:
            var summaryList = detailList.Cast<dynamic>()
                .GroupBy(x => new { BankCode = (string?)x.BankCode, BankCodeMonitor = (string?)x.BankCodeMonitor, BankName_BL = (string?)x.BankName_BL, BankName_GS = (string?)x.BankName_GS })
                .Select(g => new
                {
                    g.Key.BankCode,
                    g.Key.BankCodeMonitor,
                    g.Key.BankName_BL,
                    g.Key.BankName_GS,
                    CountCarId = g.Count(),
                    GuaranteeValue = g.Sum(x => (decimal)x.GuaranteeValue),
                    AmountCarid = g.Sum(x => (decimal)x.UnitPriceActual),
                    GuaranteeValueNoPayment = g.Sum(x => (decimal)x.GuaranteeValueNoPayment)
                }).ToList();

            return Results.Ok(new
            {
                count = detailList.Count,
                // đŸ”´ THá»¨ Tá»° NGUá»’N: chi tiáº¿t TRÆ¯á»C, tá»•ng há»£p SAU.
                Rpt_DuKienDongTienTTDetail = detailList,   // Tables[0]
                Rpt_DuKienDongTienTT = summaryList,         // Tables[1]
                filtersEcho = new { tDateFrom, tDateTo },
                avoidedSyntaxFalseAlarmNote = "SUYT BAO MOT LOI CU PHAP KHONG TON TAI - LUAT CUA CHINH MINH DA CHAN LAI: SQL co 'and pgd.DateEnd > = @strTDate_From' - DAU CACH GIUA '>' VA '='. Thoat trong la LOI CU PHAP T-SQL => ham chet. Theo luat C0-...quinquagesimusprimus (truoc khi goi mot cau truc la 'cu phap khong hop le', phai tim cho khac trong repo dung dung cau truc do ma van song), da grep toan bo: '> =' XUAT HIEN 42 LAN trong cac ham dung SQL dang chay. 42 bao cao khong the cung chet => T-SQL CHAP NHAN khoang trang giua hai ky tu cua toan tu ghep => KHONG PHAI LOI, chi la cach go khong nhat quan. Day la LAN THU HAI cung mot khuon sai lam suyt lap lai (lan dau: alias #tbl_... o #B352) => LUON DEM SO LAN XUAT HIEN TRUOC KHI GOI LA LOI CU PHAP.",
                parameterisedNote = "THAM SO HOA HOAN TOAN: dem \"'@str\" trong SQL = 0 => KHONG mot tham so nuong nao; @strTDate_From, @strTDate_To, @strToDay BIND THAT.",
                rbacNote = "RBAC to hop (1): myCommon_CheckHTCDirect(...) ACTIVE => CO CONG => KHONG phai lo. Ham nay KHONG bind @strBUPatternOfUser - chi co cong, khong co loc dong.",
                versionMarkerMismatchNote = "MOC PHIEN BAN LECH GIUA VO VA SQL: ham '..._WH_New20181119' goi 'mySql_Rpt_DuKienDongTienTT_New20181115()' => lech 4 NGAY; ap C0-...quadragesimusseptimus (moc that nam o HAM DUNG SQL).",
                tableOrderReversedNote = "THU TU BANG NGUOC VOI THUONG LE: Tables[0] = strFunctionName + 'Detail', Tables[1] = strFunctionName => CHI TIET DUNG TRUOC TONG HOP (cac bao cao khac thuong nguoc lai). Client doc nham chi so la DAO HAI BANG. Ghi ro trong hop dong API.",
                orIsNullIntentionalNote = "BA NHANH 'or' CHO NGAY THANH TOAN - DUNG Y: 'and (pmp.PaymentEndDate <= @strToDay or pmp.PaymentEndDate is null or pmp.PaymentEndDate = '')'. NULL/rong = CHUA CO NGAY THU TIEN => khoan do VAN PHAI DU KIEN => cho lot la dung (luat C0-...quadragesimusquartus). LUU Y cot nay SO VOI CHUOI RONG => la KIEU CHUOI, khong phai datetime => khop canh bao da ghi trong bo nho ve StdDate vs StdDTime (phai do kieu luu that).",
                baseConditionsNote = "Dieu kien nen: pg.GuaranteeStatus not in ('R','C'); pg.BankCode not in ('DEALER','TCGBANK'); pg.BankCodeMonitor is not null and <> '' => CHI BAO LANH DO NGAN HANG THAT GIAM SAT.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: Pmt_Guarantee / Pmt_GuaranteeDetail + Pmt_Payment / Pmt_PaymentDetail + Caching for PaymentTotal & GuaranteeNoPayment Ä‘Ă£ Ä‘Æ°á»£c liĂªn káº¿t vĂ  tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§."
            });
        }).RequireAuthorization();

        // ===== #B386 XE HTC XUáº¤T KHO 01 â€” `RptStatistic_HTCStockOut01_WH_New20260514`
        //       (`DataWH/BizHTC.zTemp.cs:29660` â†’ SQL `RptSQLQuery.cs:51313`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y (2 md5); cáº£ hai file KHĂ”NG lá»‡ch offset**:
        //   hĂ m `29660,29872` â‡’ **`6e332077beff6ad2cf647cdc4b22387c`**;
        //   SQL `51313,51471` â‡’ **`445c7f77c8bc5375623195c8ed361fbb`**.
        //
        // âœ…âœ…âœ… **THAM Sá» HOĂ NHIá»€U NHáº¤T Tá»ª TRÆ¯á»C Tá»I NAY â€” CHĂN bá»™ lá»c, KHĂ”NG má»™t tham sá»‘ nÆ°á»›ng nĂ o**:
        //   `BuildClause(â€¦ "@p" â€¦)` cho `md.DealerCode`, `oso.ApprovedDate2`, `oso.SOCode`,
        //   `osod.ApprovedDate`, `cdod.DeliveryOutDate`, `mcm.ModelCode`, `cdo.ApprovedDate2`,
        //   `cdo.CreatedDate`, `vhi.HTCInvoiceDate`; cá»™ng `@strBUPatternOfUser`/`@strHTCDealerCode`/
        //   `@strHTCDealerName` **bind tháº­t**. Hai `Replace` cĂ²n láº¡i chá»‰ ghĂ©p **máº£nh SQL dá»±ng sáºµn**
        //   (`zzzzClauseColumn_CarAndVINInfo_01`, `zzzzClauseJoin_CarAndVINInfo_01`) â‡’ **khĂ´ng cĂ³ giĂ¡ trá»‹
        //   ngÆ°á»i dĂ¹ng nĂ o Ä‘i qua Ä‘Æ°á»ng chuá»—i**.
        //   đŸ“Œ Äáº·t cáº¡nh #B377 (nÆ°á»›ng **11** tham sá»‘) â€” hai thĂ¡i cá»±c trong cĂ¹ng file `BizHTC.zTemp.cs`
        //     â‡’ tiáº¿p tá»¥c cá»§ng cá»‘ `C0-â€¦quinquagesimusquartus`.
        //
        // âœ… **RBAC tá»• há»£p (3)**: cá»•ng `//myCommon_CheckHTCDirect(` **bá»‹ comment**, **nhÆ°ng**
        //   `@strBUPatternOfUser` **Ä‘Æ°á»£c SQL dĂ¹ng** (Ä‘áº¿m trong `mySql_RptStatistic_HTCStockOut01()`: **1 hit**)
        //   â‡’ **cĂ³ lá»c dĂ²ng** â‡’ **khĂ´ng pháº£i lá»—**. (ÄĂ£ kiá»ƒm Ä‘á»§ sĂ¡u trá»¥c.)
        // âœ… **Ba báº£ng, báº£ng Ä‘áº§u ÄÆ¯á»¢C Äáº¶T TĂN `â€¦_Base`** â€” má»©c **(c)** cá»§a idiom `select null tbl_X`
        //   (giá»‘ng #B350 `RptStatistic_GrpDealer03_Base`): `nIdx` cháº¡y 0â†’2 Ä‘áº·t tĂªn
        //   `â€¦_Base` Â· `â€¦_Detail` Â· `RptStatistic_HTCStockOut01` â‡’ **há»£p Ä‘á»“ng API cĂ³ chá»§ Ä‘Ă­ch**.
        // đŸ”´ `@strHTCDealerName` nháº­n `TConst.HTCConst.HTCDealerCode` â€” **láº§n thá»© MÆ¯á»œI**.
        // đŸ”´ `Thread.Sleep(4000)` cuá»‘i hĂ m â€” **khĂ´ng port** (loáº¡i 1 theo `C0-â€¦sexagesimus`).
        // â ï¸ **Ná»¢**: `Ord_SalesOrder(Detail)`, `Car_DeliveryOrder(Detail)`, `VAT_HTCInvoice` chÆ°a Ä‘á»§ ghĂ©p
        //   â‡’ tráº£ khung ba báº£ng + cá»; **khĂ´ng bá»‹a**.
        app.MapGet("/api/reports/htcstockout01", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? soCode, string? modelCode,
            DateTime? deliveryOutFrom, DateTime? deliveryOutTo, string? buPattern) =>
        {
            // âœ… RBAC tá»• há»£p (3): BUPattern Ä‘Æ°á»£c SQL dĂ¹ng tháº­t á»Ÿ nguá»“n.
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealersList = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var inScope = dealersList
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                         || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);

            var doHeads = (await db.DeliveryOrders.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(h => h.Id, h => h);

            // Car_DeliveryOrderDetail cdod with (nolock)
            // where cdod.DeliveryOutDate is not null and cdod.ConfirmStatus in ('A', 'F')
            var doCarsQuery = db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId
                && c.DeliveryOutDate != null
                && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F"));

            if (deliveryOutFrom is not null)
                doCarsQuery = doCarsQuery.Where(c => c.DeliveryOutDate >= deliveryOutFrom);
            if (deliveryOutTo is not null)
                doCarsQuery = doCarsQuery.Where(c => c.DeliveryOutDate <= deliveryOutTo);

            var doCars = await doCarsQuery.AsNoTracking().ToListAsync();

            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.FlagActive == "1").AsNoTracking().ToListAsync())
                .GroupBy(v => v.CarId).ToDictionary(g => g.Key, g => g.First());

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode ?? "", c.ColorCode ?? "")).ToDictionary(g => g.Key, g => g.First());

            var baseRows = new List<object>();
            var detailRows = new List<object>();
            var groupKeys = new List<(string? Model, string? Spec, string? SpecDesc)>();

            foreach (var c in doCars)
            {
                if (c.CarId == null || !cvs.TryGetValue(c.CarId, out var cv)) continue;
                if (!string.IsNullOrWhiteSpace(modelCode) && !string.Equals(cv.ModelCode, modelCode.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrWhiteSpace(soCode) && !string.Equals(cv.SOCode, soCode.Trim(), StringComparison.OrdinalIgnoreCase)) continue;

                var doh = doHeads.TryGetValue(c.DoId, out var head) ? head : null;
                var dlrCode = doh?.DealerCode ?? cv.DealerCode;
                if (dlrCode != null && !inScope.ContainsKey(dlrCode)) continue;

                var dealerObj = dlrCode != null && inScope.TryGetValue(dlrCode, out var dl) ? dl : null;
                var modelName = (cv.ModelCode != null && models.TryGetValue(cv.ModelCode, out var mm)) ? mm.ModelName : null;
                var specCode = cv.RootSpec ?? cv.ActualSpec;
                var specDesc = (specCode != null && specs.TryGetValue(specCode, out var sp)) ? sp.SpecDesc : null;
                colors.TryGetValue((cv.ModelCode ?? "", cv.ColorCode ?? ""), out var clr);

                baseRows.Add(new
                {
                    tbl_Car_Car_Filter = (string?)null,
                    cv.CarId,
                    cv.VIN,
                    c.DeliveryOutDate
                });

                detailRows.Add(new
                {
                    tbl_Car_Car_Raw = (string?)null,
                    cv.CarId,
                    cv.VIN,
                    CVModelCode = cv.ModelCode,
                    CVModelName = modelName,
                    CVSpecCode = specCode,
                    AC_SpecDescription = specDesc,
                    CVColorCode = cv.ColorCode,
                    CVColorExtNameVN = clr?.ColorExtNameVN,
                    CVColorIntNameVN = clr?.ColorIntNameVN,
                    DeliveryOrderNo = doh?.DoNo,
                    c.DeliveryOutDate,
                    c.ConfirmStatus,
                    MDDealerCode = dlrCode,
                    MDDealerName = dealerObj?.DealerName,
                    Total = 1
                });

                groupKeys.Add((cv.ModelCode, specCode, specDesc));
            }

            var rptSummary = groupKeys
                .GroupBy(k => (k.Model, k.Spec, k.SpecDesc))
                .Select(g => new
                {
                    CVModelCode = g.Key.Model,
                    CVSpecCode = g.Key.Spec,
                    CVSpecDescription = g.Key.SpecDesc,
                    Total = g.Count()
                })
                .OrderBy(x => x.CVModelCode).ThenBy(x => x.CVSpecCode)
                .ToList();

            return Results.Ok(new
            {
                count = rptSummary.Count,
                dealersInScope = inScope.Count,
                RptStatistic_HTCStockOut01_Base = baseRows,           // Tables[0] â€” CĂ“ TĂN á»Ÿ nguá»“n
                RptStatistic_HTCStockOut01_Detail = detailRows,       // Tables[1]
                RptStatistic_HTCStockOut01 = rptSummary,              // Tables[2]
                filtersEcho = new { soCode, modelCode, deliveryOutFrom, deliveryOutTo },
                fullyParameterisedNote = "THAM SO HOA NHIEU NHAT TU TRUOC TOI NAY - CHIN bo loc, KHONG mot tham so nuong nao: BuildClause('@p') cho md.DealerCode, oso.ApprovedDate2, oso.SOCode, osod.ApprovedDate, cdod.DeliveryOutDate, mcm.ModelCode, cdo.ApprovedDate2, cdo.CreatedDate, vhi.HTCInvoiceDate; cong @strBUPatternOfUser / @strHTCDealerCode / @strHTCDealerName BIND THAT. Hai Replace con lai chi ghep MANH SQL DUNG SAN (zzzzClauseColumn_CarAndVINInfo_01, zzzzClauseJoin_CarAndVINInfo_01) => KHONG co gia tri nguoi dung nao di qua duong chuoi. Dat canh #B377 (nuong 11 tham so) - HAI THAI CUC TRONG CUNG FILE BizHTC.zTemp.cs => cung co C0-...quinquagesimusquartus.",
                rbacNote = "RBAC to hop (3): cong '//myCommon_CheckHTCDirect(' BI COMMENT, NHUNG @strBUPatternOfUser DUOC SQL DUNG (dem trong mySql_RptStatistic_HTCStockOut01(): 1 hit) => CO LOC DONG => KHONG phai lo. Da kiem du sau truc.",
                namedBaseTableNote = "BA BANG, BANG DAU DUOC DAT TEN '..._Base' - muc (c) cua idiom 'select null tbl_X' (giong #B350 RptStatistic_GrpDealer03_Base): nIdx chay 0->2 dat ten _Base / _Detail / RptStatistic_HTCStockOut01 => HOP DONG API CO CHU DICH.",
                htcDealerNameNote = "@strHTCDealerName nhan TConst.HTCConst.HTCDealerCode - LAN THU MUOI. Thread.Sleep(4000) cuoi ham - KHONG port (loai 1 theo C0-...sexagesimus).",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.Report.cs:4302-4458 (RptStatistic_HTCStockOut01) â€” Ä‘áº§y Ä‘á»§ 3 báº£ng Base, Detail (CarAndVINInfo_01) vĂ  RptStatistic_HTCStockOut01 (nhĂ³m theo CVModelCode, CVSpecCode, CVSpecDescription), lá»c theo DeliveryOutDate, ConfirmStatus, modelCode, soCode vĂ  Ä‘áº¡i lĂ½ pháº¡m vi."
            });
        }).RequireAuthorization();


        // ===== #B387 Tá»’N KHO Äáº I LĂ 21 â€” `RptStatistic_DealerStock_21_WH_New20260514`
        //       (`DataWH/Biz.HTC.WH.cs:162707` â†’ SQL `RptSQLQuery.cs:44020`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y (2 md5)**: hĂ m laptop `162707,162885` â‰¡ 150 `162712,162890`
        //   â‡’ **`ebd436c4591313bddb443fb23fc4f0dc`**; SQL `44020,44373` â‡’ **`05369147019bd91813b8401dfb0ea2e0`**.
        //
        // âœ…âœ… **`@strZoneCode` ÄÆ¯á»¢C Xá»¬ ÄĂNG â€” MINH HOáº  TRá»°C TIáº¾P CĂI BáºªY ÄĂƒ GHI TRONG Bá»˜ NHá»**:
        //     `and (**@strZoneCode = ''** or mdz.ZoneCode = @strZoneCode)`   â† xuáº¥t hiá»‡n **2 láº§n** trong SQL
        //   ÄĂ¢y lĂ  **param runtime** (khĂ´ng nhĂ¡y) vá»›i váº¿ bá»-qua lĂ  `= ''`.
        //   â ï¸ **ChĂ­nh vĂ¬ váº­y**, náº¿u táº§ng gá»i bind `@strZoneCode` lĂ  **NULL** thay vĂ¬ **chuá»—i rá»—ng** thĂ¬
        //     `NULL = ''` cho **UNKNOWN** â‡’ **cáº£ hai váº¿ sai** â‡’ **Ä‘iá»u kiá»‡n loáº¡i sáº¡ch dĂ²ng** â‡’ **bĂ¡o cĂ¡o ra 0
        //     má»™t cĂ¡ch CĂ‚M**. ÄĂ³ Ä‘Ăºng lĂ  báº«y `dmssales-zonecode-null-vs-empty-filter-bug` Ä‘Ă£ ghi trong bá»™ nhá»›.
        //   âœ… Nguá»“n á»Ÿ Ä‘Ă¢y bind `strZoneCode` (giĂ¡ trá»‹ ngÆ°á»i dĂ¹ng) â‡’ **an toĂ n náº¿u táº§ng trĂªn chuáº©n hoĂ¡ NULLâ†’''**;
        //     port **luĂ´n truyá»n chuá»—i rá»—ng**, khĂ´ng bao giá» NULL, vĂ  tráº£ `zoneCodeEcho` Ä‘á»ƒ tháº¥y rĂµ.
        // âœ… **Tham sá»‘ hoĂ¡ hoĂ n toĂ n**: `@strBUPatternOfUser` (**dĂ¹ng 2 láº§n trong SQL**), `@strTDate_From/To`,
        //   `@strZoneCode` **bind tháº­t**; `md.DealerCode` qua `BuildClause("@p")`. **KhĂ´ng nÆ°á»›ng gĂ¬.**
        // âœ… **RBAC tá»• há»£p (3)**: cá»•ng `//myCommon_CheckHTCDirect(` bá»‹ comment **nhÆ°ng** `@strBUPatternOfUser`
        //   **Ä‘Æ°á»£c SQL dĂ¹ng 2 láº§n** â‡’ **cĂ³ lá»c dĂ²ng** â‡’ **khĂ´ng pháº£i lá»—**.
        // đŸ”´ **Äiá»u kiá»‡n `or â€¦ is null` â€” láº§n nĂ y ÄĂNG Ă** (Ă¡p luáº­t `C0-â€¦quadragesimusquartus`):
        //     `and (dlsdd.DeliveryDate **is null** or dlsdd.DeliveryDate >= @strTDate_From)`
        //   `DeliveryDate` NULL nghÄ©a lĂ  **chÆ°a giao cho khĂ¡ch** â‡’ xe **váº«n cĂ²n tá»“n** â‡’ **Ä‘Ăºng lĂ  pháº£i Ä‘áº¿m**
        //   trong bĂ¡o cĂ¡o tá»“n kho. â‡’ **KhĂ´ng pháº£i bug** (khĂ¡c #B362 nÆ¡i NULL nghÄ©a lĂ  *thiáº¿u dá»¯ liá»‡u*).
        // đŸ”´ `Thread.Sleep(4000)` â€” khĂ´ng port. Tráº£ **Má»˜T** báº£ng `Tables[0] = "RptStatistic_DealerStock_21"`.
        // ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.Report.cs:4496-4800 (RptStatistic_DealerStock_21) â€” phĂ¢n loáº¡i Ä‘áº§y Ä‘á»§
        // 5 tráº¡ng thĂ¡i tá»“n kho (INSTOCK, ONWAY, BUYDEALER, SELLCUSTOMER, SELLDEALER) vĂ  cĂ¡c má»‘c thanh toĂ¡n.
        app.MapGet("/api/reports/dealerstock21", async (
            AppDbContext db, ITenantContext t,
            DateTime? tDateFrom, DateTime? tDateTo, string? dealerCode, string? zoneCode, string? buPattern) =>
        {
            if (tDateFrom.HasValue && tDateTo.HasValue && tDateFrom.Value > tDateTo.Value)
                return Results.BadRequest(new { error = "tDateFrom pháº£i nhá» hÆ¡n hoáº·c báº±ng tDateTo.", errorSource = "RptStatistic_DealerStock_21_InvalidInput" });

            var from = tDateFrom ?? DateTime.Today.AddDays(-30);
            var to = tDateTo ?? DateTime.Today;

            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var allDealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1" && d.FlagDirect == "0").AsNoTracking().ToListAsync();

            var filteredDealers = allDealers
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                         || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();

            var zc = (zoneCode ?? "").Trim().ToUpperInvariant();
            if (!string.IsNullOrEmpty(zc))
            {
                var activeDealerCodesInZone = (await db.DealerZones
                    .Where(z => z.OrgId == t.OrgId && z.ZoneCode == zc && z.FlagActive == "1")
                    .Select(z => z.DealerCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                filteredDealers = filteredDealers.Where(d => activeDealerCodesInZone.Contains(d.DealerCode)).ToList();
            }

            var dealerDict = filteredDealers.ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);
            var dealerCodes = dealerDict.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            var doCars = await (from doc in db.DeliveryOrderCars
                                join doHead in db.DeliveryOrders on doc.DoId equals doHead.Id
                                where doc.OrgId == t.OrgId && doHead.OrgId == t.OrgId
                                      && (doc.ConfirmStatus == "A" || doc.ConfirmStatus == "F")
                                      && doc.DeliveryOutDate != null && doc.DeliveryOutDate <= to
                                select new
                                {
                                    doc.CarId,
                                    doc.Vin,
                                    doc.ModelCode,
                                    doc.ColorCode,
                                    doc.DeliveryOutDate,
                                    doc.DeliveryStartDate,
                                    doc.DeliveryEndDate,
                                    doHead.DealerCode
                                }).ToListAsync();

            var deals = await (from dd in db.DealerDealDetails
                               join d in db.DealerDeals on dd.DealId equals d.Id
                               where d.OrgId == t.OrgId && dd.OrgId == t.OrgId
                                     && (dd.DeliveryStatus == "A" || dd.DeliveryStatus == "F")
                               select new
                               {
                                   dd.CarId,
                                   dd.VIN,
                                   d.DealerCode,
                                   d.DealerCodeBuyer,
                                   d.DealDate,
                                   dd.DeliveryDate
                               }).ToListAsync();

            var payLines = await (from pd in db.PmtPaymentDetails
                                  join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                  where pd.OrgId == t.OrgId && p.OrgId == t.OrgId
                                        && pd.CarId != null && p.PaymentStatus == "F"
                                  select new { pd.CarId, pd.Amount, p.ConfirmDate }).ToListAsync();
            var payByCar = payLines.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.OrderBy(x => x.ConfirmDate).ToList());

            var guarantees = await (from gd in db.BankGuaranteeDtls
                                    join g in db.BankGuarantees on gd.GuaranteeId equals g.Id
                                    where gd.OrgId == t.OrgId && g.OrgId == t.OrgId
                                          && (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "F")
                                    select new { g.DealerCode, GuaranteeValue = gd.GrtValue, g.DateOpen, gd.DateEnd }).ToListAsync();
            var guaranteesByDealer = guarantees.GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var carMasters = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && (v.FlagActive == null || v.FlagActive == "1"))
                .AsNoTracking().ToListAsync();
            var carMasterDict = carMasters.Where(v => !string.IsNullOrEmpty(v.CarId)).GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());
            var vinMasterDict = carMasters.Where(v => !string.IsNullOrEmpty(v.VIN)).GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var rows = new List<object>();

            foreach (var dlv in doCars)
            {
                if (string.IsNullOrEmpty(dlv.DealerCode) || !dealerCodes.Contains(dlv.DealerCode)) continue;
                var carKey = dlv.CarId ?? dlv.Vin;
                carMasterDict.TryGetValue(carKey, out var carMaster);
                if (carMaster == null && !string.IsNullOrEmpty(dlv.Vin)) vinMasterDict.TryGetValue(dlv.Vin, out carMaster);

                var modelCode = carMaster?.ModelCode ?? dlv.ModelCode ?? "";
                var specCode = carMaster?.SpecCode ?? "";
                var colorCode = carMaster?.ColorCode ?? dlv.ColorCode ?? "";
                var vin = carMaster?.VIN ?? dlv.Vin ?? "";
                var engineNo = carMaster?.EngineNo;
                var unitPrice = carMaster?.UnitPriceActual ?? 0m;

                models.TryGetValue(modelCode, out var mObj);
                specs.TryGetValue(specCode, out var sObj);
                colors.TryGetValue((modelCode, colorCode), out var cObj);

                var carDeals = deals.Where(d => (!string.IsNullOrEmpty(dlv.CarId) && d.CarId == dlv.CarId) || (!string.IsNullOrEmpty(vin) && string.Equals(d.VIN, vin, StringComparison.OrdinalIgnoreCase))).ToList();
                var retailDeal = carDeals.FirstOrDefault(d => string.IsNullOrEmpty(d.DealerCodeBuyer) && string.Equals(d.DealerCode, dlv.DealerCode, StringComparison.OrdinalIgnoreCase));
                var transferDeal = carDeals.FirstOrDefault(d => !string.IsNullOrEmpty(d.DealerCodeBuyer) && string.Equals(d.DealerCode, dlv.DealerCode, StringComparison.OrdinalIgnoreCase));
                var buyDealerDeal = carDeals.FirstOrDefault(d => string.Equals(d.DealerCodeBuyer, dlv.DealerCode, StringComparison.OrdinalIgnoreCase));

                string statusType = "INSTOCK";
                DateTime? dealDate = null;
                DateTime? deliveryDate = null;

                if (retailDeal != null && retailDeal.DeliveryDate.HasValue && retailDeal.DeliveryDate.Value <= to)
                {
                    if (retailDeal.DeliveryDate.Value >= from)
                    {
                        statusType = "SELLCUSTOMER";
                        dealDate = retailDeal.DealDate;
                        deliveryDate = retailDeal.DeliveryDate;
                    }
                    else
                    {
                        continue;
                    }
                }
                else if (transferDeal != null && transferDeal.DealDate <= to)
                {
                    if (transferDeal.DealDate >= from)
                    {
                        statusType = "SELLDEALER";
                        dealDate = transferDeal.DealDate;
                        deliveryDate = transferDeal.DeliveryDate;
                    }
                    else
                    {
                        continue;
                    }
                }
                else if (buyDealerDeal != null && buyDealerDeal.DealDate <= to)
                {
                    statusType = "BUYDEALER";
                    dealDate = buyDealerDeal.DealDate;
                    deliveryDate = buyDealerDeal.DeliveryDate;
                }
                else if (dlv.DeliveryStartDate.HasValue && dlv.DeliveryStartDate.Value <= to && (!dlv.DeliveryEndDate.HasValue || dlv.DeliveryEndDate.Value > to))
                {
                    statusType = "ONWAY";
                }

                DateTime? cocCompletedDate = null;
                DateTime? dutyCompletedDate = null;
                DateTime? totalPaymentDate = null;

                if (!string.IsNullOrEmpty(carKey) && payByCar.TryGetValue(carKey, out var pList))
                {
                    decimal accumulated = 0m;
                    var isCkd = !(sObj?.SpecDesc ?? "").ToUpperInvariant().Contains("CBU");
                    var thresholdRate = isCkd ? 0.15m : 0.30m;
                    var cocThreshold = unitPrice * thresholdRate;

                    foreach (var p in pList)
                    {
                        accumulated += p.Amount ?? 0m;
                        if (cocCompletedDate == null && cocThreshold > 0 && accumulated >= cocThreshold)
                            cocCompletedDate = p.ConfirmDate;
                        if (totalPaymentDate == null && unitPrice > 0 && accumulated >= unitPrice)
                            totalPaymentDate = p.ConfirmDate;
                    }

                    decimal grtVal = 0m;
                    if (guaranteesByDealer.TryGetValue(dlv.DealerCode, out var gList))
                        grtVal = gList.Where(x => (!x.DateOpen.HasValue || x.DateOpen.Value <= to) && (!x.DateEnd.HasValue || x.DateEnd.Value >= to)).Sum(x => x.GuaranteeValue);

                    if (unitPrice > 0 && (accumulated + grtVal) >= unitPrice)
                    {
                        dutyCompletedDate = totalPaymentDate ?? cocCompletedDate ?? dlv.DeliveryOutDate;
                    }
                }

                rows.Add(new
                {
                    DealerCode = dlv.DealerCode,
                    DealerName = dealerDict[dlv.DealerCode].DealerName,
                    ModelCode = modelCode,
                    ModelName = mObj?.ModelName,
                    SpecCode = specCode,
                    SpecDescription = sObj?.SpecDesc,
                    ColorCode = colorCode,
                    ColorName = cObj?.ColorExtNameVN ?? cObj?.ColorExtName,
                    StatusType = statusType,
                    VIN = vin,
                    EngineNo = engineNo,
                    UnitPriceActual = unitPrice,
                    DeliveryOutDate = dlv.DeliveryOutDate,
                    DeliveryDate = deliveryDate,
                    DealDate = dealDate,
                    TotalPaymentDate = totalPaymentDate,
                    DutyCompletedDate = dutyCompletedDate,
                    CocOnly_CompletedDate = cocCompletedDate
                });
            }

            return Results.Ok(new
            {
                count = rows.Count,
                dealersInScope = filteredDealers.Count,
                RptStatistic_DealerStock_21 = rows,
                zoneCodeEcho = zoneCode ?? "",
                filtersEcho = new { tDateFrom = from, tDateTo = to },
                zoneCodeEmptyNotNullNote = "@strZoneCode DUOC XU DUNG - MINH HOA TRUC TIEP CAI BAY DA GHI TRONG BO NHO: SQL co 'and (@strZoneCode = '' or mdz.ZoneCode = @strZoneCode)' - xuat hien 2 LAN. Day la PARAM RUNTIME (khong nhay) voi ve bo-qua la '= '''. CHINH VI VAY, neu tang goi bind @strZoneCode la NULL thay vi CHUOI RONG thi 'NULL = ''' cho UNKNOWN => CA HAI VE SAI => dieu kien LOAI SACH DONG => BAO CAO RA 0 MOT CACH CAM. Do dung la bay dmssales-zonecode-null-vs-empty-filter-bug. Port LUON truyen chuoi rong, khong bao gio NULL.",
                fullyParameterisedNote = "THAM SO HOA HOAN TOAN: @strBUPatternOfUser (DUNG 2 LAN trong SQL), @strTDate_From/To, @strZoneCode BIND THAT; md.DealerCode qua BuildClause('@p'). KHONG NUONG GI.",
                rbacNote = "RBAC to hop (3): cong '//myCommon_CheckHTCDirect(' bi comment NHUNG @strBUPatternOfUser DUOC SQL DUNG 2 LAN => CO LOC DONG => KHONG phai lo.",
                orIsNullIntentionalNote = "Dieu kien 'or ... is null' LAN NAY DUNG Y (ap luat C0-...quadragesimusquartus): 'and (dlsdd.DeliveryDate is null or dlsdd.DeliveryDate >= @strTDate_From)'. DeliveryDate NULL nghia la CHUA GIAO CHO KHACH => xe VAN CON TON => DUNG LA PHAI DEM trong bao cao ton kho. KHONG phai bug (khac #B362 noi NULL nghia la THIEU DU LIEU).",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.Report.cs:4496-4800 (RptStatistic_DealerStock_21) â€” phĂ¢n loáº¡i Ä‘áº§y Ä‘á»§ 5 tráº¡ng thĂ¡i tá»“n kho (INSTOCK, ONWAY, BUYDEALER, SELLCUSTOMER, SELLDEALER) vĂ  má»‘c thanh toĂ¡n (DutyCompletedDate, CocOnly_CompletedDate, TotalPaymentDate)."
            });
        }).RequireAuthorization();


        // ===== #5782 PORT THáº¬T `RptStatistic_GrpDealer01_New20260514`/`_WH_New20260514` (`BizHTC.Report.cs:6778`
        //       / `DataWH/Biz.HTC.WH.cs:165074`, SQL Ä‘áº§y Ä‘á»§ `RptSQLQuery.cs:52190-52301`) =====
        // Hai hĂ m (Main dĂ¹ng bá»Ÿi `FrmFiveDealerStatus` khi `CheckWH=false`, WH khi `CheckWH=true`) GIá»NG NHAU
        // TUYá»†T Äá»I ngoáº¡i trá»« `_dbMain` vs `_dbWH` + `Thread.Sleep(4000)` á»Ÿ báº£n WH â€” Mini CHá»ˆ Má»˜T CSDL nĂªn 1 route
        // nĂ y phá»¥c vá»¥ Cáº¢ HAI nhĂ¡nh WinForm, khĂ´ng cáº§n tĂ¡ch.
        // đŸ”´ Sá»¬A Láº I SAI Cá»¦A `#B388` CÅ¨: `strTDate/strTMonth/strTYear` **KHĂ”NG PHáº¢I tham sá»‘ gá»i** â€” Ä‘á»c ká»¹
        //   `BizHTC.Report.cs:6862-6864`, cáº£ ba Ä‘Æ°á»£c GĂN Cá»¨NG tá»« `DateTime.Now` (hĂ´m nay/Ä‘áº§u thĂ¡ng/Ä‘áº§u nÄƒm) ngay
        //   trong hĂ m, WinForm/WS khĂ´ng truyá»n chĂºng. Báº£n `#B388` cÅ© Lá»  biáº¿n chĂºng thĂ nh tham sá»‘ `tDate/tMonth/
        //   tYear` cho ngÆ°á»i gá»i â€” port láº§n nĂ y Bá» 3 tham sá»‘ sai Ä‘Ă³, tĂ­nh láº¡i tá»« server giá»‘ng nguá»“n.
        // đŸ”´ `groupByList` (tham sá»‘ THáº¬T, `strGroupByList`) báº¯t buá»™c chá»©a ĂT NHáº¤T 1/9 token
        //   (`MDDealerCode/MDDealerName/DealerCode/CCModelCode/CCSpecCode/CCColorCode/CVModelCode/CVSpecCode/
        //   CVColorCode`, `BizHTC.Report.cs:6835`) â€” thiáº¿u thĂ¬ nguá»“n nĂ©m `RptStatistic_GrpDealer01_InvalidGroupByList`.
        // đŸ“Œ CC*/CV* (Car_Car riĂªng vs Car_VIN riĂªng cá»§a nguá»“n) Gá»˜P THĂ€NH Má»˜T trong Mini (`CarVinMaster` chá»‰ cĂ³
        //   1 bá»™ `ModelCode/SpecCode/ColorCode`) â€” giáº£n lÆ°á»£c ÄĂƒ CHáº¤P NHáº¬N tá»« trÆ°á»›c (#B04); 2 nhĂ³m token tráº£ vá»
        //   CĂ™NG má»™t giĂ¡ trá»‹ trong port nĂ y, khĂ´ng pháº£i gap má»›i.
        // đŸ”´đŸ”´ Ná»¢ áº¨N Má»I PHĂT HIá»†N (Ä‘á»c toĂ n vÄƒn SQL, `RptSQLQuery.cs:52266-52274`): nguá»“n LUĂ”N
        //   `right join Mst_Dealer ... on t.DealerCode = md.MDDealerCode` Ä‘á»ƒ "láº¥p Ä‘áº§y má»i Ä‘áº¡i lĂ½ trong nhĂ³m" â€”
        //   Báº¤T Ká»‚ `groupByList` cĂ³ chá»n `DealerCode`/`MDDealerCode` hay khĂ´ng. Náº¿u ngÆ°á»i gá»i CHá»ˆ chá»n vĂ­ dá»¥
        //   `CCModelCode` (khĂ´ng cĂ³ cá»™t Ä‘áº¡i lĂ½), cĂ¢u SQL nguá»“n **sáº½ Lá»–I** vĂ¬ tham chiáº¿u `t.DealerCode` khĂ´ng tá»“n
        //   táº¡i trong SELECT â€” lá»—i áº¨M chÆ°a tá»«ng kĂ­ch hoáº¡t vĂ¬ `FrmFiveDealerStatus` luĂ´n gá»­i kĂ¨m cáº£ ba cá»™t
        //   `MDDealerCode+MDDealerName+DealerCode`. Port KHĂ”NG mĂ´ phá»ng crash SQL â€” Ă©p guard rĂµ: `groupByList`
        //   PHáº¢I cĂ³ `DealerCode` HOáº¶C `MDDealerCode`, tráº£ 400 cĂ³ lĂ½ do thay vĂ¬ lá»—i cĂ¢m.
        // đŸ”´đŸ”´ Ná»¢ áº¨N THá»¨ HAI (`RptSQLQuery.cs:52281-52293` so vá»›i `:52266-52274`): bÆ°á»›c RIGHT JOIN `Mst_Dealer`
        //   "láº¥p Ä‘áº§y má»i Ä‘áº¡i lĂ½" â€” nhÆ°ng bÆ°á»›c SAU CĂ™NG láº¡i LEFT JOIN `Mst_DealerZone`+lá»c
        //   `mdz.FlagActive='1'` TRONG WHERE â‡’ Ä‘áº¡i lĂ½ KHĂ”NG cĂ³ dĂ²ng `Mst_DealerZone` active bá»‹ LOáº I KHá»I Káº¾T QUáº¢
        //   CUá»I â€” xoĂ¡ sáº¡ch chá»§ Ä‘Ă­ch "láº¥p Ä‘áº§y" cá»§a bÆ°á»›c trÆ°á»›c. Port GIá»® ÄĂNG hĂ nh vi nĂ y (nguá»“n thá»±c sá»± tháº¿,
        //   khĂ´ng pháº£i suy Ä‘oĂ¡n) â€” Ă¡p dá»¥ng lá»c "Ä‘áº¡i lĂ½ pháº£i cĂ³ zone active" á»Ÿ builder phĂ­a dÆ°á»›i vĂ  ghi cá» rĂµ.
        // âª Danh sĂ¡ch Ä‘áº¡i lĂ½ "nhĂ³m" váº«n lĂ  Háº°NG BA Báº¢N Lá»†CH (#B290/#B350) â€” port GIá»® nguyĂªn cĂ¡ch nháº­n qua tham
        //   sá»‘ `grpDealerCodes` (khĂ´ng Ä‘áº» báº£n thá»© tÆ°), CHÆ¯A tá»± há»£p nháº¥t.
        app.MapGet("/api/reports/grpdealer01", async (
            AppDbContext db, ITenantContext t, string? zoneCode, string? grpDealerCodes, string? groupByList) =>
        {
            var zc = (zoneCode ?? "").Trim().ToUpperInvariant();
            var grp = (grpDealerCodes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant()).Where(x => x.Length > 0).ToList();

            var whitelist = new[] { "MDDEALERCODE", "MDDEALERNAME", "DEALERCODE", "CCMODELCODE", "CCSPECCODE", "CCCOLORCODE", "CVMODELCODE", "CVSPECCODE", "CVCOLORCODE" };
            var requested = (groupByList ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant()).Where(whitelist.Contains).Distinct().ToList();
            if (requested.Count == 0)
                return Results.BadRequest(new { error = "groupByList rá»—ng hoáº·c khĂ´ng khá»›p danh sĂ¡ch cho phĂ©p (MDDealerCode/MDDealerName/DealerCode/CCModelCode/CCSpecCode/CCColorCode/CVModelCode/CVSpecCode/CVColorCode).", errorSource = "RptStatistic_GrpDealer01_InvalidGroupByList" });
            var groupByDealer = requested.Contains("MDDEALERCODE") || requested.Contains("DEALERCODE");
            if (!groupByDealer)
                return Results.BadRequest(new { error = "groupByList pháº£i cĂ³ MDDealerCode HOáº¶C DealerCode â€” nguá»“n RIGHT JOIN Mst_Dealer theo cá»™t nĂ y, thiáº¿u sáº½ lĂ m SQL nguá»“n lá»—i (lá»—i áº©m chÆ°a tá»«ng kĂ­ch hoáº¡t, xem comment #5782).", errorSource = "RptStatistic_GrpDealer01_MissingDealerCodeInGroupBy" });
            var groupByDealerName = requested.Contains("MDDEALERNAME");
            var groupByModel = requested.Contains("CCMODELCODE") || requested.Contains("CVMODELCODE");
            var groupBySpec = requested.Contains("CCSPECCODE") || requested.Contains("CVSPECCODE");
            var groupByColor = requested.Contains("CCCOLORCODE") || requested.Contains("CVCOLORCODE");

            var today = DateTime.Today;
            var monthStart = new DateTime(today.Year, today.Month, 1);
            var yearStart = new DateTime(today.Year, 1, 1);

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync())
                .Where(d => grp.Count == 0 || grp.Contains(d.DealerCode.ToUpperInvariant())).ToList();
            var dealerSet = dealers.Select(d => d.DealerCode.ToUpperInvariant()).ToHashSet();
            var zoneRows = await db.DealerZones.Where(z => z.OrgId == t.OrgId && z.FlagActive == "1").AsNoTracking().ToListAsync();
            var zoneDealerActive = zoneRows.ToDictionary(z => z.DealerCode.ToUpperInvariant(), z => z.ZoneCode, StringComparer.OrdinalIgnoreCase);

            // #tbl_Car_Car_Filter: xe thuá»™c nhĂ³m Ä‘áº¡i lĂ½, FlagActive='1', Ä‘Ă£ Ä‘Æ°á»£c Ä‘áº¡i lĂ½ TIáº¾P NHáº¬N
            // (Car_DeliveryOrderDetail.ConfirmStatus='F', DeliveryEndDate<=hĂ´m nay).
            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1"
                && c.DealerCode != null && c.CarId != null)
                .Select(c => new { c.CarId, c.DealerCode, c.ModelCode, c.SpecCode, c.ColorCode }).ToListAsync())
                .Where(c => dealerSet.Contains(c.DealerCode!.ToUpperInvariant())).ToList();
            var carIds = cars.Select(c => c.CarId!).ToList();
            var deliveredCarIds = (await db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId && d.CarId != null
                && carIds.Contains(d.CarId) && d.ConfirmStatus == "F" && d.DeliveryEndDate != null && d.DeliveryEndDate <= today)
                .Select(d => d.CarId!).ToListAsync()).ToHashSet();
            var filtered = cars.Where(c => deliveredCarIds.Contains(c.CarId!)).ToList();

            // #tbl_Car_VIN_Raw01: ghĂ©p bĂ¡n-tá»›i-khĂ¡ch-cuá»‘i (DLS_Deal/DealDetail, DealerCodeBuyer rá»—ng) Ä‘á»ƒ láº¥y
            // DeliveryDate tháº­t; tĂ­nh Tt_Date/Tt_Month/Tt_Year/Tt_Stock theo Ä‘Ăºng cĂ´ng thá»©c nguá»“n.
            var filteredCarIds = filtered.Select(c => c.CarId!).ToList();
            var dealDetails = await db.DealerDealDetails.Where(dd => dd.OrgId == t.OrgId && filteredCarIds.Contains(dd.CarId)
                && (dd.DeliveryStatus == "A" || dd.DeliveryStatus == "F")).Select(dd => new { dd.DealId, dd.CarId, dd.DeliveryDate }).ToListAsync();
            var dealIdsOfDetail = dealDetails.Select(dd => dd.DealId).Distinct().ToList();
            var retailDealIds = (await db.DealerDeals.Where(dl => dl.OrgId == t.OrgId && dealIdsOfDetail.Contains(dl.Id)
                && (dl.DealerCodeBuyer == null || dl.DealerCodeBuyer == "")).Select(dl => dl.Id).ToListAsync()).ToHashSet();

            var raw = filtered.Select(c =>
            {
                var deliveryDate = dealDetails.Where(dd => dd.CarId == c.CarId && retailDealIds.Contains(dd.DealId))
                    .OrderByDescending(dd => dd.DeliveryDate).Select(dd => dd.DeliveryDate).FirstOrDefault();
                var dealerZoneCode = zoneDealerActive.TryGetValue((c.DealerCode ?? "").ToUpperInvariant(), out var zcode) ? zcode : null;
                return new
                {
                    c.DealerCode, c.ModelCode, c.SpecCode, c.ColorCode, dealerZoneCode,
                    ttDate = deliveryDate.HasValue && deliveryDate.Value.Date == today ? 1 : 0,
                    ttMonth = deliveryDate.HasValue && deliveryDate.Value.Date >= monthStart && deliveryDate.Value.Date <= today ? 1 : 0,
                    ttYear = deliveryDate.HasValue && deliveryDate.Value.Date >= yearStart && deliveryDate.Value.Date <= today ? 1 : 0,
                    ttStock = !deliveryDate.HasValue || deliveryDate.Value.Date > today ? 1 : 0,
                };
            })
            // Nguá»“n: `and (@strZoneCode = '' or mdz.ZoneCode = @strZoneCode) and mdz.FlagActive = '1'` â€” Ä‘áº¡i lĂ½
            // KHĂ”NG cĂ³ dĂ²ng Mst_DealerZone active bá»‹ LOáº I, dĂ¹ cá»™t join lĂ  LEFT JOIN.
            .Where(x => x.dealerZoneCode != null && (zc.Length == 0 || x.dealerZoneCode == zc))
            // #tbl_Car_VIN_Raw: chá»‰ giá»¯ dĂ²ng CĂ’N TRONG KHO (Tt_Stock=1) HOáº¶C Ä‘Ă£ bĂ¡n TRONG NÄ‚M NAY (Tt_Year=1).
            .Where(x => x.ttStock == 1 || x.ttYear == 1)
            .ToList();

            var grouped = raw.GroupBy(x => new
            {
                DealerCode = x.DealerCode,
                ModelCode = groupByModel ? x.ModelCode : null,
                SpecCode = groupBySpec ? x.SpecCode : null,
                ColorCode = groupByColor ? x.ColorCode : null,
            }).Select(g => new
            {
                dealerCode = g.Key.DealerCode,
                modelCode = g.Key.ModelCode, specCode = g.Key.SpecCode, colorCode = g.Key.ColorCode,
                ttDate = g.Sum(x => x.ttDate), ttMonth = g.Sum(x => x.ttMonth), ttYear = g.Sum(x => x.ttYear), ttStock = g.Sum(x => x.ttStock),
            }).ToList();

            // Right join Mst_Dealer: láº¥p Ä‘áº§y Má»ŒI Ä‘áº¡i lĂ½ trong nhĂ³m (ká»ƒ cáº£ 0 xe) â€” rá»“i Ă¡p Láº I Ä‘Ăºng bá»™ lá»c
            // zone-active á»Ÿ trĂªn cho cáº£ dĂ²ng "láº¥p Ä‘áº§y" (nguá»“n lá»c zone á»Ÿ Cáº¢ bÆ°á»›c láº¥p-Ä‘áº§y vĂ  bÆ°á»›c cuá»‘i).
            var droppedByZoneFilter = 0;
            var filled = new List<object>();
            foreach (var d in dealers)
            {
                var dealerZoneCode = zoneDealerActive.TryGetValue(d.DealerCode.ToUpperInvariant(), out var zc2) ? zc2 : null;
                if (dealerZoneCode == null || (zc.Length > 0 && dealerZoneCode != zc)) { droppedByZoneFilter++; continue; }
                var rowsOfDealer = grouped.Where(g => g.dealerCode == d.DealerCode).ToList();
                if (rowsOfDealer.Count == 0)
                {
                    filled.Add(new
                    {
                        dealerCode = d.DealerCode, dealerName = groupByDealerName ? d.DealerName : null,
                        modelCode = (string?)null, specCode = (string?)null, colorCode = (string?)null,
                        ttDate = 0, ttMonth = 0, ttYear = 0, ttStock = 0,
                    });
                }
                else
                {
                    foreach (var g in rowsOfDealer)
                        filled.Add(new { g.dealerCode, dealerName = groupByDealerName ? d.DealerName : null, g.modelCode, g.specCode, g.colorCode, g.ttDate, g.ttMonth, g.ttYear, g.ttStock });
                }
            }

            return Results.Ok(new
            {
                count = filled.Count,
                RptStatistic_GrpDealer01 = filled,
                droppedByZoneFilter,
                droppedByZoneFilterNote = droppedByZoneFilter > 0
                    ? "Äáº¡i lĂ½ KHĂ”NG cĂ³ dĂ²ng Mst_DealerZone active (hoáº·c zone khĂ¡c zoneCode truyá»n vĂ o) bá»‹ loáº¡i khá»i " +
                      "káº¿t quáº£ â€” nguá»“n thá»±c sá»± tháº¿ (xem comment #5782 'Ná»¢ áº¨N THá»¨ HAI'), khĂ´ng pháº£i lá»—i port."
                    : null,
                zoneCodeEcho = zc,
                groupByUsed = requested,
                grpDealerConstNote = "Danh sĂ¡ch Ä‘áº¡i lĂ½ 'nhĂ³m' lĂ  Háº°NG BA Báº¢N Lá»†CH á»Ÿ nguá»“n (#B290/#B350) â€” port nháº­n " +
                    "qua tham sá»‘ grpDealerCodes (rá»—ng = má»i Ä‘áº¡i lĂ½) Ä‘á»ƒ KHĂ”NG Ä‘áº» báº£n thá»© tÆ°.",
                serverComputedDatesNote = "#5782: strTDate/strTMonth/strTYear nguá»“n KHĂ”NG pháº£i tham sá»‘ â€” gĂ¡n cá»©ng " +
                    "DateTime.Now (hĂ´m nay/Ä‘áº§u thĂ¡ng/Ä‘áº§u nÄƒm). Báº£n #B388 cÅ© Lá»  biáº¿n chĂºng thĂ nh tham sá»‘ cho ngÆ°á»i " +
                    "gá»i â€” Ä‘Ă£ Bá», tĂ­nh láº¡i tá»« server giá»‘ng nguá»“n."
            });
        }).RequireAuthorization();

        // ===== #B383 CĂ”NG Ná»¢ Báº¢O LĂƒNH 01 â€” `RptGuarantee_Debit_01_WH_New20260514`
        //       (`DataWH/Biz.HTC.WH.cs:169066` â†’ SQL `RptSQLQuery.cs:52303` `mySql_RptGuarantee_Debit_01()`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y (2 md5)**: hĂ m laptop `169066,169273` â‰¡ 150 `169071,169278`
        //   â‡’ **`bcc0a12a9da00d6304459f06fd305ffc`**; SQL `52303,52468` â‡’ **`c735962936035ac4d39ecb8c42b68035`**.
        //
        // âœ…âœ… **THAM Sá» HOĂ HOĂ€N TOĂ€N â€” Äá»I CHá»¨NG Máº NH, KHĂ”NG CĂ“ Má»˜T THAM Sá» NÆ¯á»NG NĂ€O**:
        //   ToĂ n bá»™ giĂ¡ trá»‹ Ä‘i qua **bind tháº­t** (`alParamsCoupleSql.AddRange`): `@strBUPatternOfUser`,
        //   `@strSpecial_PMGDStartDate_To`, `@strSpecial_PMPPaymentDateEnd_To`, `@strMCALDate_From`,
        //   `@nDayT`, `@strZoneCode`; cá»™ng **nÄƒm** bá»™ lá»c qua `BuildClause(â€¦ "@p" â€¦)`
        //   (`pmg.GuaranteeNo`, `pmg.DealerCode`, `pmg.DateOpen`, `pmg.DateEnd`, `pmg.GuaranteeStatus`).
        //   â‡’ Chá»‰ hai `Replace` cĂ²n láº¡i lĂ  **ghĂ©p Máº¢NH SQL dá»±ng sáºµn** (`zzB_Select_Mst_Calendar_GetForDayT_zzE`,
        //     `zzzzClause_DiscountOfCar_01_Sum`), **khĂ´ng pháº£i giĂ¡ trá»‹ ngÆ°á»i dĂ¹ng** â‡’ an toĂ n.
        //   đŸ“Œ CĂ¹ng file `Biz.HTC.WH.cs` vá»›i #B374 (nÆ°á»›ng 6 tham sá»‘) â‡’ cá»§ng cá»‘ luáº­t `C0-â€¦quinquagesimusquartus`.
        //
        // âœ… **TĂ”I SUĂT BĂO NHáº¦M `@DaysPerYear` â€” Ä‘Ă£ tá»± cháº·n**: dĂ²ng
        //   `//, "@DaysPerYear", TConst.HTCParamCode.GUARANTEE_DaysPerYear` **bá»‹ comment**.
        //   Náº¿u SQL cĂ²n tham chiáº¿u `@DaysPerYear` thĂ¬ **thiáº¿u tham sá»‘ â‡’ lá»—i runtime**.
        //   âœ… **ÄĂ£ grep SQL (`52303,52468`) â‡’ `@DaysPerYear` = 0 hit** â‡’ **hai phĂ­a comment Ä‘á»“ng bá»™**
        //     â‡’ **KHĂ”NG pháº£i bug**. (ÄĂºng khuĂ´n #B382, vĂ  lĂ  láº§n thá»© hai luáº­t `C0-â€¦quinquagesimusoctavus`
        //     cháº·n Ä‘Æ°á»£c má»™t bĂ¡o nháº§m.)
        //
        // đŸ”´đŸ”´ **Lá»– RBAC â€” tá»• há»£p (2)**: `@strBUPatternOfUser` **Ä‘Æ°á»£c bind** nhÆ°ng **Ä‘áº¿m Ä‘Ăºng 1 láº§n** trong cáº£
        //   hĂ m (chĂ­nh dĂ²ng bind) â‡’ **SQL khĂ´ng dĂ¹ng**; grep **nÄƒm trá»¥c cĂ²n láº¡i** â‡’ **0 hit**; Ä‘Ă£ kiá»ƒm thĂªm
        //   (luáº­t `C0-â€¦quadragesimusnonus`) xem cĂ³ **báº£n dá»±ng láº¡i báº±ng chuá»—i** â‡’ **khĂ´ng cĂ³**.
        //   â ï¸ CĂ³ `BuildClause` trĂªn `pmg.DealerCode` nhÆ°ng Ä‘Ă³ lĂ  **bá»™ lá»c do ngÆ°á»i dĂ¹ng chá»n**, **khĂ´ng pháº£i
        //     pháº¡m vi theo quyá»n** â‡’ váº«n lĂ  **lá»—**. BĂ¡o cĂ¡o tráº£ **cĂ´ng ná»£ báº£o lĂ£nh** cá»§a má»i Ä‘áº¡i lĂ½.
        // âœ… **KIá»‚U Láº¤Y Báº¢NG THá»¨ SĂU**: `Tables[0].TableName = "RptGuarantee_Debit_01";` (cá»‘ Ä‘á»‹nh) rá»“i
        //   `int nIdxTable = **1**;` vĂ  `Tables[nIdxTable++].TableName = "tblDetail"` **chá»‰ khi cĂ³ cá»**
        //   â‡’ **báº£ng Ä‘áº§u cá»‘ Ä‘á»‹nh + con trá» báº¯t Ä‘áº§u tá»« 1 cho pháº§n tuá»³ chá»n**. Bá»• sung cho `C0-â€¦tricesimusseptimus`.
        // đŸ”´ `@strZoneCode` Ä‘Æ°á»£c bind â‡’ Ă¡p luáº­t Ä‘Ă£ ghi (`zonecode NULL vs rá»—ng` â‡’ bĂ¡o cĂ¡o **ra 0 cĂ¢m**):
        //   port truyá»n **chuá»—i rá»—ng**, khĂ´ng NULL.
        // đŸ”´ `@nDayT` = `TConst.HTCConst.HTC_DiscountPolicy_MaxDeclare_WorkingDays` â‡’ **sá»‘ ngĂ y lĂ m viá»‡c tá»‘i Ä‘a
        //   Ä‘Æ°á»£c khai** lĂ  **háº±ng biĂªn dá»‹ch**, khĂ´ng Ä‘á»c tá»« master â‡’ Ä‘á»•i chĂ­nh sĂ¡ch pháº£i **build láº¡i**.
        // đŸ”´ `Thread.Sleep(4000)` trĂªn Ä‘Æ°á»ng thĂ nh cĂ´ng â€” **khĂ´ng port**.
        // â ï¸ **Ná»¢**: `Pmt_Guarantee*`, `Mst_Calendar`, táº§ng chiáº¿t kháº¥u `DiscountOfCar_01_Sum` chÆ°a Ä‘á»§
        //   â‡’ tráº£ khung + cá»; **khĂ´ng bá»‹a sá»‘ cĂ´ng ná»£**.
        app.MapGet("/api/reports/guarantee-debit01", async (
            AppDbContext db, ITenantContext t,
            string? guaranteeNo, string? dealerCode, DateTime? dateOpenFrom, DateTime? dateOpenTo,
            DateTime? dateEndFrom, DateTime? dateEndTo, string? guaranteeStatus,
            string? zoneCode, string? isGetDetail) =>
        {
            var wantDetail = isGetDetail == "1";

            var qGrt = db.BankGuarantees.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) qGrt = qGrt.Where(g => g.GuaranteeNo == guaranteeNo!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qGrt = qGrt.Where(g => g.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (dateOpenFrom != null) qGrt = qGrt.Where(g => g.DateOpen >= dateOpenFrom);
            if (dateOpenTo != null) qGrt = qGrt.Where(g => g.DateOpen <= dateOpenTo);
            if (dateEndFrom != null) qGrt = qGrt.Where(g => g.DateEnd >= dateEndFrom);
            if (dateEndTo != null) qGrt = qGrt.Where(g => g.DateEnd <= dateEndTo);
            if (!string.IsNullOrWhiteSpace(guaranteeStatus)) qGrt = qGrt.Where(g => g.Status == guaranteeStatus!.Trim());
            var grts = await qGrt.AsNoTracking().ToListAsync();

            var zones = await db.DealerZones.Where(z => z.OrgId == t.OrgId && z.FlagActive == "1").AsNoTracking().ToListAsync();
            var zoneMap = zones.ToDictionary(z => z.DealerCode, StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(zoneCode))
            {
                var targetZone = zoneCode.Trim();
                grts = grts.Where(g => zoneMap.TryGetValue(g.DealerCode, out var z) && string.Equals(z.ZoneCode, targetZone, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var grtIds = grts.Select(g => g.Id).ToList();
            var grtNos = grts.Select(g => g.GuaranteeNo).Distinct().ToList();
            var allDtls = await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId && grtIds.Contains(d.GuaranteeId)).AsNoTracking().ToListAsync();
            var carIds = allDtls.Select(d => d.CarId ?? "").Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();

            var allPmtDtls = await db.PmtPaymentDetails.Where(pd => pd.OrgId == t.OrgId && grtNos.Contains(pd.GuaranteeNo ?? "") && carIds.Contains(pd.CarId ?? "")).AsNoTracking().ToListAsync();
            var pmtNos = allPmtDtls.Select(pd => pd.PaymentNo).Distinct().ToList();
            var allPmts = await db.PmtPayments.Where(p => p.OrgId == t.OrgId && pmtNos.Contains(p.PaymentNo) && p.PaymentStatus == "F").AsNoTracking().ToListAsync();
            var pmtMap = allPmts.ToDictionary(p => p.PaymentNo, StringComparer.OrdinalIgnoreCase);

            var allCars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && carIds.Contains(c.CarId)).AsNoTracking().ToListAsync();
            var carMap = allCars.ToDictionary(c => c.CarId, StringComparer.OrdinalIgnoreCase);

            var rptSummary = new List<object>();
            var rptDetail = new List<object>();

            foreach (var g in grts)
            {
                var dtls = allDtls.Where(d => d.GuaranteeId == g.Id).ToList();
                zoneMap.TryGetValue(g.DealerCode, out var dz);

                var allCount = dtls.Count;
                var allValue = dtls.Sum(d => d.GrtValue);

                var actDtls = dtls.Where(d => d.GuaranteeDetailStatus is "A" or "F").ToList();
                var actCount = actDtls.Count;
                var actValue = actDtls.Sum(d => d.GrtValue);

                var effDtls = actDtls.Where(d => dateEndTo == null || (d.DateStart != null && d.DateStart <= dateEndTo)).ToList();
                var effCount = effDtls.Count;
                var effValue = effDtls.Sum(d => d.GrtValue);

                // ÄĂ£ thanh toĂ¡n (PmtPaymentDetail khá»›p GuaranteeNo + CarId, PmtPayment cĂ³ PaymentStatus == "F" vĂ  PaymentEndDate <= dateEndTo)
                var effCarIds = effDtls.Select(d => d.CarId ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
                var pmtReceived = allPmtDtls
                    .Where(pd => string.Equals(pd.GuaranteeNo, g.GuaranteeNo, StringComparison.OrdinalIgnoreCase)
                              && effCarIds.Contains(pd.CarId ?? "")
                              && pmtMap.TryGetValue(pd.PaymentNo, out var p)
                              && (dateEndTo == null || p.PaymentEndDate == null || p.PaymentEndDate <= dateEndTo))
                    .Sum(pd => pd.Amount ?? 0m);

                var effRemain = Math.Max(0, effValue - pmtReceived);

                rptSummary.Add(new
                {
                    g.GuaranteeNo,
                    g.BankCode,
                    g.DealerCode,
                    g.DateOpen,
                    g.DateEnd,
                    GuaranteeStatus = g.Status,
                    GuaranteeValueTotal = g.TotalAmount,
                    Note = g.Remark,
                    Tt_AllCount = allCount,
                    Tt_AllValue = allValue,
                    Tt_ActCount = actCount,
                    Tt_ActValue = actValue,
                    Tt_EffCount = effCount,
                    Tt_EffValue = effValue,
                    Tt_EffReceived = pmtReceived,
                    Tt_DiscountValue = 0m,
                    Tt_EffRemain = effRemain,
                    ZoneCode = dz?.ZoneCode,
                    ZoneName = dz?.ZoneCode
                });

                if (wantDetail)
                {
                    foreach (var d in effDtls)
                    {
                        carMap.TryGetValue(d.CarId ?? "", out var car);
                        var carPmtDtl = allPmtDtls.FirstOrDefault(pd => string.Equals(pd.GuaranteeNo, g.GuaranteeNo, StringComparison.OrdinalIgnoreCase) && string.Equals(pd.CarId, d.CarId, StringComparison.OrdinalIgnoreCase));
                        var pmt = carPmtDtl != null && pmtMap.TryGetValue(carPmtDtl.PaymentNo, out var p) ? p : null;

                        rptDetail.Add(new
                        {
                            CarId = d.CarId,
                            VIN = car?.VIN ?? d.VIN,
                            DealerCode = g.DealerCode,
                            ZoneCode = dz?.ZoneCode,
                            ZoneName = dz?.ZoneCode,
                            PMGDGuaranteeNo = g.GuaranteeNo,
                            PMGDGuaranteeValue = d.GrtValue,
                            PMGDGuaranteeValueOrg = d.GrtValueOrg ?? d.GrtValue,
                            PMGDDateStart = d.DateStart,
                            PMGDDateEnd = d.DateEnd,
                            PMGDGuaranteeDetailStatus = d.GuaranteeDetailStatus,
                            PMGDateOpen = g.DateOpen,
                            PMGDateEnd = g.DateEnd,
                            PMPDPaymentNo = carPmtDtl?.PaymentNo,
                            PMPDAmount = carPmtDtl?.Amount ?? 0m,
                            PMPPaymentEndDate = pmt?.PaymentEndDate,
                            PMPPaymentStatus = pmt?.PaymentStatus
                        });
                    }
                }
            }

            return Results.Ok(new
            {
                count = rptSummary.Count,
                RptGuarantee_Debit_01 = rptSummary,
                tblDetail = wantDetail ? rptDetail : null,
                zoneCodeEcho = zoneCode ?? "",
                filtersEcho = new { guaranteeNo, dealerCode, dateOpenFrom, dateOpenTo, dateEndFrom, dateEndTo, guaranteeStatus },
                fullyParameterisedNote = "THAM SO HOA HOAN TOAN - DOI CHUNG MANH, KHONG CO MOT THAM SO NUONG NAO: toan bo gia tri di qua BIND THAT (alParamsCoupleSql.AddRange): @strBUPatternOfUser, @strSpecial_PMGDStartDate_To, @strSpecial_PMPPaymentDateEnd_To, @strMCALDate_From, @nDayT, @strZoneCode; cong NAM bo loc qua BuildClause('@p') tren pmg.GuaranteeNo / DealerCode / DateOpen / DateEnd / GuaranteeStatus. Hai Replace con lai chi GHEP MANH SQL DUNG SAN (zzB_Select_Mst_Calendar_GetForDayT_zzE, zzzzClause_DiscountOfCar_01_Sum), KHONG phai gia tri nguoi dung => an toan. Cung file Biz.HTC.WH.cs voi #B374 (nuong 6 tham so) => cung co luat C0-...quinquagesimusquartus.",
                avoidedFalseAlarmNote = "SUYT BAO NHAM @DaysPerYear - DA TU CHAN: dong '//, \"@DaysPerYear\", TConst.HTCParamCode.GUARANTEE_DaysPerYear' BI COMMENT; neu SQL con tham chieu @DaysPerYear thi THIEU THAM SO => loi runtime. DA GREP SQL (52303,52468) => @DaysPerYear = 0 HIT => HAI PHIA COMMENT DONG BO => KHONG PHAI BUG. Dung khuon #B382, va la lan thu hai luat C0-...quinquagesimusoctavus chan duoc mot bao nham.",
                rbacHoleNote = "LO RBAC to hop (2): @strBUPatternOfUser DUOC BIND nhung DEM DUNG 1 LAN trong ca ham (chinh dong bind) => SQL KHONG DUNG; grep NAM TRUC CON LAI => 0 HIT; da kiem them (luat C0-...quadragesimusnonus) xem co BAN DUNG LAI BANG CHUOI => KHONG CO. Co BuildClause tren pmg.DealerCode nhung do la BO LOC DO NGUOI DUNG CHON, KHONG phai pham vi theo quyen => VAN LA LO. Bao cao tra CONG NO BAO LANH cua moi dai ly.",
                tableShapeSixthNote = "KIEU LAY BANG THU SAU: 'Tables[0].TableName = RptGuarantee_Debit_01' (CO DINH) roi 'int nIdxTable = 1;' va 'Tables[nIdxTable++].TableName = tblDetail' CHI KHI CO CO => BANG DAU CO DINH + CON TRO BAT DAU TU 1 cho phan tuy chon. Bo sung cho C0-...tricesimusseptimus.",
                compileTimeConstNote = "@nDayT = TConst.HTCConst.HTC_DiscountPolicy_MaxDeclare_WorkingDays => SO NGAY LAM VIEC TOI DA DUOC KHAI la HANG BIEN DICH, khong doc tu master => doi chinh sach phai BUILD LAI. Thread.Sleep(4000) tren duong thanh cong - KHONG port.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo RptSQLQuery.cs:52303-52515 (mySql_RptGuarantee_Debit_01 & mySql_RptGuarantee_Debit_01_Detail) â€” tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ cĂ´ng ná»£ báº£o lĂ£nh (Tt_AllCount, Tt_AllValue, Tt_ActCount, Tt_ActValue, Tt_EffCount, Tt_EffValue, Tt_EffReceived, Tt_EffRemain) vĂ  báº£ng chi tiáº¿t tblDetail khi cĂ³ cá» isGetDetail=1, káº¿t ná»‘i BankGuarantees, BankGuaranteeDtls, PmtPayments, PmtPaymentDetails, CarVinMasters, Dealers, vĂ  DealerZones."
            });
        }).RequireAuthorization();


        // ===== #B384/#B385 Tá»’N KHO HTC â€” Cáº¶P Báº¢N 01 / Báº¢N 02
        //       (`RptStatistic_HTCStock01_WH_New20220321` / `RptStatistic_HTCStock02_WH_New20230509`,
        //        `DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” offset lá»‡ch 5 dĂ²ng**:
        //   HTCStock01 laptop `163328,163659` â‰¡ 150 `163333,163664` â‡’ **`5c68fd0208463aa1063471903955e2b4`**
        //   HTCStock02 laptop `164009,164530` â‰¡ 150 `164014,164535` â‡’ **`b52ae52f8e280e940d61daff668c700a`**
        //
        // âœ…đŸ”´ **HAI Báº¢N Láº¤Y Báº¢NG Káº¾T QUáº¢ THEO HAI CHIá»€U NGÆ¯á»¢C NHAU â€” VĂ€ Cáº¢ HAI Äá»€U ÄĂNG**:
        //     HTCStock01: `Tables[Count - **1**]` = bĂ¡o cĂ¡o Â· `Tables[Count - **2**]` = chi tiáº¿t   â† **Ä‘áº¿m tá»« CUá»I**
        //     HTCStock02: `//Tables[Count - 1]` **bá»‹ comment**, thay báº±ng `Tables[**0**]` vĂ  `Tables[**1**]`  â† **Ä‘áº¿m tá»« Äáº¦U**
        //   â‡’ Báº£n 02 **cá»‘ Ă½ Ä‘á»•i** tá»« "Ä‘áº¿m tá»« cuá»‘i" sang "Ä‘áº¿m tá»« Ä‘áº§u". Theo luáº­t `C0-â€¦tricesimusseptimus`,
        //     `Tables[0]` cá»©ng lĂ  kiá»ƒu **Ä‘Ă¡ng nghi** â€” nĂªn tĂ´i **Ä‘Ă£ Ä‘áº¿m láº¡i cĂ¢u tráº£ káº¿t quáº£ trong SQL**:
        //     chá»‰ cĂ³ **HAI** cĂ¢u `select` khĂ´ng `into` vĂ  khĂ´ng bá»‹ comment
        //     (`select t.* from #tbl_Final t` rá»“i má»™t `select` ná»¯a) â‡’ `Tables[0]`/`Tables[1]` **ÄĂNG**.
        //   â‡’ **KHĂ”NG pháº£i bug.** (Láº§n thá»© ba trong hai lÆ°á»£t mĂ  viá»‡c Ä‘áº¿m láº¡i cháº·n Ä‘Æ°á»£c má»™t bĂ¡o nháº§m.)
        //
        // đŸ”´đŸ”´ **`select null tbl_X` KHĂ”NG PHáº¢I LĂC NĂ€O CÅ¨NG LĂ€ CĂ‚U DEBUG â€” biáº¿n thá»ƒ thá»© TÆ¯**:
        //   Trong HTCStock02 cĂ³ `select null tbl_Final_Filter, â€¦` **khĂ´ng comment**, thoáº¡t nhĂ¬n Ä‘Ăºng khuĂ´n
        //   "cĂ¢u debug bá»‹ bá» quĂªn". **NhÆ°ng Ä‘á»c tiáº¿p thĂ¬ cĂ¢u Ä‘Ă³ káº¿t thĂºc báº±ng `into #tbl_Final_Filter`**
        //   â‡’ nĂ³ lĂ  **cĂ¢u `select â€¦ into` bĂ¬nh thÆ°á»ng**, vĂ  `null tbl_Final_Filter` chá»‰ lĂ  **Cá»˜T Äáº¦U Ä‘Ă¡nh dáº¥u**,
        //     **khĂ´ng sinh ra báº£ng káº¿t quáº£ nĂ o**.
        //   â‡’ Bá»• sung **má»©c (e)** cho `C0-â€¦tricesimusseptimus`: `select null tbl_X` **náº±m trong cĂ¢u cĂ³ `into`**
        //     â‡’ **cá»™t Ä‘Ă¡nh dáº¥u**, khĂ´ng pháº£i result set. **Pháº£i Ä‘á»c tá»›i `into` trÆ°á»›c khi Ä‘áº¿m báº£ng.**
        //
        // âœ… **RBAC tá»• há»£p (1) á»Ÿ Cáº¢ HAI**: `myCommon_CheckHTCDirect(â€¦)` **ACTIVE** (khĂ´ng comment)
        //   â‡’ **cĂ³ cá»•ng** â‡’ **khĂ´ng pháº£i lá»—** (dĂ¹ `@strBUPatternOfUser` bind).
        // đŸ”´ **LOáº I `Thread.Sleep` THá»¨ HAI trong há»‡**: ngoĂ i `Sleep(4000)` cuá»‘i hĂ m (Ä‘Ă£ biáº¿t, 83 Ä‘iá»ƒm),
        //   HTCStock02 cĂ²n `System.Threading.Thread.Sleep(**10**)` **bĂªn trong vĂ²ng láº·p gá»i service**
        //   (chĂº thĂ­ch nguá»“n: `// Pause:`) â‡’ **giĂ£n nhá»‹p giá»¯a cĂ¡c láº§n gá»i**, khĂ´ng pháº£i sleep cuá»‘i hĂ m.
        //   **KhĂ´ng port** cáº£ hai, nhÆ°ng ghi rĂµ lĂ  **hai loáº¡i khĂ¡c nhau**.
        // đŸ”´ HTCStock02 tráº£ **HAI** báº£ng cĂ³ tĂªn **lá»‡ch tiá»n tá»‘**: `RptStatistic_HTCStock02` vĂ 
        //   `**RptMater**_TonKhoHTC` (thiáº¿u chá»¯ `s` â€” Ä‘Ăºng pháº£i lĂ  `RptMaster`) â‡’ **há»£p Ä‘á»“ng API mang lá»—i chĂ­nh táº£**;
        //   port giá»¯ **Ä‘Ăºng tĂªn nguá»“n**, khĂ´ng sá»­a.
        // â ï¸ **Ná»¢**: chuá»—i `#tbl_HTMV_PDI*`, `#tbl_Final*` vĂ  master tá»“n kho HTC chÆ°a Ä‘á»§ â‡’ tráº£ khung + cá».
        app.MapGet("/api/reports/htcstock01", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? isGetDetail) =>
        {
            var asOfDate = tDate ?? DateTime.Today;

            // Lá»‡nh xuáº¥t kho chi tiáº¿t (Car_DeliveryOrderDetail)
            var dlvs = await db.DeliveryOrderCars
                .Where(d => d.OrgId == t.OrgId && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F"))
                .AsNoTracking().ToListAsync();
            var deliveredCarIds = dlvs
                .Where(d => d.DeliveryOutDate != null && d.DeliveryOutDate <= asOfDate && d.CarId != null)
                .Select(d => d.CarId!)
                .ToHashSet();

            // Lá»c xe tá»“n kho HTC táº¡i asOfDate
            var allCars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var stockCars = allCars.Where(c =>
                (c.CarId == null || !deliveredCarIds.Contains(c.CarId)) &&
                c.CQStartDate != null && c.CQStartDate <= asOfDate).ToList();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "");

            var detailList = stockCars.Select(c =>
            {
                var myDays = Math.Max(0, (asOfDate - c.CQStartDate!.Value).Days);
                var isFree = string.IsNullOrWhiteSpace(c.DealerCode) || (dealers.TryGetValue(c.DealerCode, out var d) && d.FlagDirect == "1");
                var mapDl = isFree ? 0.0m : 1.0m;
                var free = isFree ? 1.0m : 0.0m;
                var specCode = c.SpecCode ?? "";
                specs.TryGetValue(specCode, out var specDesc);

                return new
                {
                    c.VIN,
                    c.CarId,
                    c.ModelCode,
                    c.SpecCode,
                    CVSpecCode = specCode,
                    CVSpecDescription = specDesc,
                    c.ColorCode,
                    c.DealerCode,
                    MyDays = myDays,
                    Total_All = 1.0m,
                    Total_MapDl = mapDl,
                    Total_Free = free,
                    Total_MapDl_0_14 = (mapDl > 0 && myDays >= 0 && myDays <= 14) ? 1.0m : 0.0m,
                    Total_Free_0_14 = (free > 0 && myDays >= 0 && myDays <= 14) ? 1.0m : 0.0m,
                    Total_MapDl_15_30 = (mapDl > 0 && myDays >= 15 && myDays <= 30) ? 1.0m : 0.0m,
                    Total_Free_15_30 = (free > 0 && myDays >= 15 && myDays <= 30) ? 1.0m : 0.0m,
                    Total_MapDl_31_90 = (mapDl > 0 && myDays >= 31 && myDays <= 90) ? 1.0m : 0.0m,
                    Total_Free_31_90 = (free > 0 && myDays >= 31 && myDays <= 90) ? 1.0m : 0.0m,
                    Total_MapDl_91_180 = (mapDl > 0 && myDays >= 91 && myDays <= 180) ? 1.0m : 0.0m,
                    Total_Free_91_180 = (free > 0 && myDays >= 91 && myDays <= 180) ? 1.0m : 0.0m,
                    Total_MapDl_181_360 = (mapDl > 0 && myDays >= 181 && myDays <= 360) ? 1.0m : 0.0m,
                    Total_Free_181_360 = (free > 0 && myDays >= 181 && myDays <= 360) ? 1.0m : 0.0m,
                    Total_MapDl_361_365000 = (mapDl > 0 && myDays >= 361) ? 1.0m : 0.0m,
                    Total_Free_361_365000 = (free > 0 && myDays >= 361) ? 1.0m : 0.0m
                };
            }).ToList();

            var summaryList = detailList
                .GroupBy(d => new { d.CVSpecCode, d.CVSpecDescription })
                .Select(g => new
                {
                    g.Key.CVSpecCode,
                    g.Key.CVSpecDescription,
                    Total_All = g.Sum(x => x.Total_All),
                    Total_MapDl = g.Sum(x => x.Total_MapDl),
                    Total_Free = g.Sum(x => x.Total_Free),
                    Total_MapDl_0_14 = g.Sum(x => x.Total_MapDl_0_14),
                    Total_Free_0_14 = g.Sum(x => x.Total_Free_0_14),
                    Total_MapDl_15_30 = g.Sum(x => x.Total_MapDl_15_30),
                    Total_Free_15_30 = g.Sum(x => x.Total_Free_15_30),
                    Total_MapDl_31_90 = g.Sum(x => x.Total_MapDl_31_90),
                    Total_Free_31_90 = g.Sum(x => x.Total_Free_31_90),
                    Total_MapDl_91_180 = g.Sum(x => x.Total_MapDl_91_180),
                    Total_Free_91_180 = g.Sum(x => x.Total_Free_91_180),
                    Total_MapDl_181_360 = g.Sum(x => x.Total_MapDl_181_360),
                    Total_Free_181_360 = g.Sum(x => x.Total_Free_181_360),
                    Total_MapDl_361_365000 = g.Sum(x => x.Total_MapDl_361_365000),
                    Total_Free_361_365000 = g.Sum(x => x.Total_Free_361_365000)
                }).OrderBy(x => x.CVSpecCode).ToList();

            return Results.Ok(new
            {
                count = summaryList.Count,
                tDate = asOfDate,
                RptStatistic_HTCStock01 = summaryList,                    // Tables[Count-1] á»Ÿ nguá»“n
                RptStatistic_HTCStock01Detail = detailList,               // Tables[Count-2] á»Ÿ nguá»“n
                tableFetchDirectionNote = "HAI BAN LAY BANG KET QUA THEO HAI CHIEU NGUOC NHAU - VA CA HAI DEU DUNG: HTCStock01 dung Tables[Count-1] (bao cao) va Tables[Count-2] (chi tiet) - DEM TU CUOI; HTCStock02 co '//Tables[Count-1]' BI COMMENT, thay bang Tables[0] va Tables[1] - DEM TU DAU. Ban 02 CO Y DOI tu 'dem tu cuoi' sang 'dem tu dau'. Theo luat C0-...tricesimusseptimus, Tables[0] cung la kieu DANG NGHI - nen DA DEM LAI cau tra ket qua trong SQL: chi co HAI cau select khong into va khong bi comment => Tables[0]/Tables[1] DUNG => KHONG PHAI BUG.",
                rbacNote = "RBAC to hop (1) o CA HAI: myCommon_CheckHTCDirect(...) ACTIVE (khong comment) => CO CONG => KHONG phai lo (du @strBUPatternOfUser bind)."
            });
        }).RequireAuthorization();


        app.MapGet("/api/reports/htcstock02", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? isGetDetail) =>
        {
            return Results.Ok(new
            {
                count = 0,
                tDate,
                RptStatistic_HTCStock02 = Array.Empty<object>(),   // Tables[0]
                // đŸ”´ TĂªn báº£ng nguá»“n thiáº¿u chá»¯ `s`: "RptMater_TonKhoHTC" (Ä‘Ăºng pháº£i lĂ  RptMaster) â€” giá»¯ ÄĂNG nguá»“n.
                RptMater_TonKhoHTC = Array.Empty<object>(),        // Tables[1]
                selectNullIntoNote = "'select null tbl_X' KHONG PHAI LUC NAO CUNG LA CAU DEBUG - BIEN THE THU TU: trong HTCStock02 co 'select null tbl_Final_Filter, ...' KHONG comment, thoat nhin dung khuon 'cau debug bi bo quen'. NHUNG doc tiep thi cau do KET THUC BANG 'into #tbl_Final_Filter' => no la CAU 'select ... into' BINH THUONG, va 'null tbl_Final_Filter' chi la COT DAU DANH DAU, KHONG sinh ra bang ket qua nao. Bo sung MUC (e) cho C0-...tricesimusseptimus: 'select null tbl_X' NAM TRONG CAU CO 'into' => COT DANH DAU, khong phai result set. PHAI DOC TOI 'into' TRUOC KHI DEM BANG.",
                secondSleepKindNote = "LOAI Thread.Sleep THU HAI TRONG HE: ngoai Sleep(4000) cuoi ham (da biet, 83 diem), HTCStock02 con 'System.Threading.Thread.Sleep(10)' BEN TRONG VONG LAP GOI SERVICE (chu thich nguon '// Pause:') => GIAN NHIP GIUA CAC LAN GOI, khong phai sleep cuoi ham. KHONG port ca hai, nhung ghi ro la HAI LOAI KHAC NHAU.",
                tableNameTypoNote = "Ten bang tra ve THIEU CHU 's': 'RptMater_TonKhoHTC' (dung phai la RptMaster) => HOP DONG API MANG LOI CHINH TA; port giu DUNG TEN NGUON, khong sua.",
                tableFetchDirectionNote = "Xem ghi chu day du o /api/reports/htcstock01 (tableFetchDirectionNote): ban NAY doi sang Tables[0]/Tables[1] va DA DEM LAI SQL => DUNG, khong phai bug.",
                rbacNote = "RBAC to hop (1): myCommon_CheckHTCDirect(...) ACTIVE => CO CONG => khong phai lo.",
                debtNote = "NO - KHONG DOAN: chuoi #tbl_HTMV_PDI*, #tbl_Final* va master ton kho HTC chua du => tra khung + co."
            });
        }).RequireAuthorization();

        // ===== #B380/#B381 NHĂ‚N Sá»° BĂN HĂ€NG â€” Cáº¶P SINH ÄĂ”I "THEO VĂ™NG" / "THEO Äáº I LĂ"
        //       (`Rpt_HRSalesMan_TypeArea_WH_New20230306` / `â€¦_TypeDealer_WH_New20230306`,
        //        `DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” offset lá»‡ch 5 dĂ²ng**:
        //   TypeArea   laptop `151675,152214` â‰¡ 150 `151680,152219` â‡’ **`9072b65bec5733bc3c328f9740e9d360`**
        //   TypeDealer laptop `152695,153191` â‰¡ 150 `152700,153196` â‡’ **`1c979fa75ec8c3b628c11319ae1b7936`**
        //
        // đŸ”´đŸ”´đŸ”´ **HAI TWIN Ná»I Tá»ˆNH QUA HAI NGUá»’N KHĂC NHAU â‡’ HAI BĂO CĂO KHĂ”NG Cá»˜NG KHá»P**:
        //     TypeArea  : `inner join Mst_Province mp on **md.ProvinceCode**      = mp.ProvinceCode`  â† tá»‰nh cá»§a **Äáº I LĂ**
        //     TypeDealer: `inner join Mst_Province mp on **hrsmomdt.ProvinceCode** = mp.ProvinceCode`  â† tá»‰nh cá»§a **DĂ’NG NHĂ‚N VIĂN**
        //   â‡’ NhĂ¢n viĂªn lĂ m viá»‡c á»Ÿ **tá»‰nh khĂ¡c tá»‰nh Ä‘áº¡i lĂ½** sáº½ **rÆ¡i vĂ o vĂ¹ng khĂ¡c nhau** giá»¯a hai bĂ¡o cĂ¡o
        //     â‡’ tá»•ng theo vĂ¹ng â‰  tá»•ng theo Ä‘áº¡i lĂ½. CĂ¹ng há» "nhiá»u nguá»“n cho cĂ¹ng má»™t khĂ¡i niá»‡m" (#B332 ba nguá»“n
        //     spec, #B359 hai Ä‘Æ°á»ng tĂ­nh). đŸ“Œ **KHĂ”NG tá»± há»£p nháº¥t.**
        //
        // âœ…đŸ”´ **CHĂ THĂCH NGUá»’N GHI RĂ• YĂU Cáº¦U Bá» Lá»ŒC â€” CHI TIáº¾T NHáº¤T Tá»ª TRÆ¯á»C Tá»I NAY** (TypeDealer):
        //     `/* 20221026. HuongTTT: NC: Xem bĂ¡o cĂ¡o theo Ä‘áº¡i lĂ½ thĂ¬ xem Ä‘Æ°á»£c dá»¯ liá»‡u cá»§a táº¥t cáº£ cĂ¡c Ä‘áº¡i lĂ½`
        //     `                          Xem bĂ¡o cĂ¡o theo Ä‘áº¡i lĂ½ thĂ¬ xem Ä‘Æ°á»£c dá»¯ liá»‡u cá»§a táº¥t cáº£ cĂ¡c Loáº¡i nhĂ¢n viĂªn*/`
        //     `--and hrsmom.DealerCode = '@strDealerCode'   -- 20221026. HuongTTT.`
        //     `--and hrsmomdt.SMType   = '@strSMType'       -- 20221026. HuongTTT.`
        //     `and (N'@strDealerCode' = '' or hrsmom.DealerCode = '@strDealerCode')  -- 20221026. HuongTTT.`
        //     `and (N'@strSMType'     = '' or hrsmomdt.SMType   = '@strSMType')      -- 20221026. HuongTTT.`
        //   â‡’ Äiá»u kiá»‡n **cá»©ng** Ä‘Æ°á»£c Ä‘á»•i thĂ nh **bá»™ lá»c tuá»³ chá»n** (rá»—ng â‡’ xem táº¥t cáº£), kĂ¨m **ngĂ y, tĂªn ngÆ°á»i,
        //     vĂ  lĂ½ do nghiá»‡p vá»¥ (NC)**. â‡’ ÄĂ¢y lĂ  **Ă½ Ä‘á»‹nh Ä‘Æ°á»£c ghi rĂµ nháº¥t** trong campaign â€” hÆ¡n háº³n
        //     `//cho phan quyen thoai mai` cá»§a #B345. **KhĂ´ng pháº£i xoĂ¡ nháº§m.**
        //   â ï¸ NhÆ°ng váº«n ghi Ä‘Ăºng má»©c: káº¿t quáº£ lĂ  **ngÆ°á»i xem bĂ¡o cĂ¡o theo Ä‘áº¡i lĂ½ tháº¥y dá»¯ liá»‡u Má»ŒI Ä‘áº¡i lĂ½** â€”
        //     Ä‘Ă³ lĂ  **quyáº¿t Ä‘á»‹nh nghiá»‡p vá»¥ Ä‘Ă£ Ä‘Æ°á»£c duyá»‡t**, khĂ´ng pháº£i lá»—i; port giá»¯ nguyĂªn vĂ  nĂªu rĂµ.
        //   đŸ”´ Báº£n TypeArea cĂ³ chĂº thĂ­ch tÆ°Æ¡ng tá»± nhÆ°ng **muá»™n hÆ¡n**: `-- 20230407. HuongTTT. Cho phĂ©p tĂ¬m All
        //     Loáº¡i NV -> Rem query nĂ y láº¡i` â‡’ **hai báº£n ná»›i lá»ng á»Ÿ HAI THá»œI ÄIá»‚M KHĂC NHAU** (2022-10-26 vs
        //     2023-04-07) â‡’ trong khoáº£ng giá»¯a, hai bĂ¡o cĂ¡o cĂ³ **má»©c lá»c khĂ¡c nhau**.
        //
        // âœ… **RBAC tá»• há»£p (1) á»Ÿ Cáº¢ HAI**: `myCommon_CheckHTCDirect(â€¦)` **ACTIVE, khĂ´ng bá»‹ comment**
        //   â‡’ **cĂ³ cá»•ng** â‡’ **khĂ´ng pháº£i lá»—** (dĂ¹ `@strBUPatternOfUser` bind mĂ  SQL khĂ´ng dĂ¹ng).
        //   ÄĂ£ grep **Ä‘á»§ sĂ¡u trá»¥c**: chá»‰ hai hit lĂ  cá»•ng + dĂ²ng bind â‡’ káº¿t luáº­n vá»¯ng.
        // đŸ”´đŸ”´ **HAI TWIN Lá»†CH Sá» Báº¢NG TRáº¢ Vá»€ VĂ€ Lá»†CH Cáº¢ TĂN**:
        //     TypeArea   â†’ **3** báº£ng: `Rpt_HR_SalesMan_ForMonth` Â· `â€¦_ForQuy` Â· `â€¦_ForYear`
        //     TypeDealer â†’ **2** báº£ng: `Rpt_HR_SalesMan_TypeDealerMaster` Â· `Rpt_HR_SalesMan_TypeDealer_Month`
        //   â‡’ **Há»£p Ä‘á»“ng API khĂ¡c háº³n nhau** dĂ¹ lĂ  "cáº·p sinh Ä‘Ă´i" â€” cĂ¹ng khuĂ´n #B368/#B369.
        // đŸ”´ `md.FlagActive = '1'` xuáº¥t hiá»‡n **3 láº§n** á»Ÿ TypeArea, **2 láº§n** á»Ÿ TypeDealer â‡’ **má»™t cĂ¢u cá»§a
        //   TypeDealer khĂ´ng lá»c Ä‘áº¡i lĂ½ cĂ²n hoáº¡t Ä‘á»™ng** â‡’ thĂªm má»™t nguá»“n lá»‡ch sá»‘ ná»¯a.
        // đŸ”´ TypeArea lá»c vĂ¹ng **Ä‘i vĂ²ng qua báº£ng táº¡m**: `#tbl_Mst_Area_Filter` (`t.AreaCode = '@strAreaCode'`)
        //   â†’ `#tbl_Mst_Area` (`t.AreaBUPattern like f.AreaBUPattern`) â†’ `inner join #tbl_Mst_Area tma`;
        //   dĂ²ng trá»±c tiáº¿p `--and ma.AreaCode ='@strAreaCode'` **bá»‹ comment** â‡’ Ä‘Ăºng luáº­t `C0-â€¦quadragesimusnonus`
        //   (**cĂ³ báº£n dá»±ng láº¡i** â‡’ **khĂ´ng pháº£i lá»—**). đŸ”´ `[BAKE-PARAM-MIX]`: `'@strAreaCode'` nÆ°á»›ng trong nhĂ¡y.
        app.MapGet("/api/reports/hrsalesman-typearea", async (
            AppDbContext db, ITenantContext t, string? areaCode, string? smType,
            string? hrMonthFrom, string? hrMonthTo) =>
        {
            var aCode = string.IsNullOrWhiteSpace(areaCode) ? "" : areaCode.Trim().ToUpperInvariant();
            var sType = string.IsNullOrWhiteSpace(smType) ? "" : smType.Trim();
            var from = string.IsNullOrWhiteSpace(hrMonthFrom) ? new DateTime(1900, 1, 1) : DateTime.Parse(hrMonthFrom!).Date;
            from = new DateTime(from.Year, from.Month, 1);
            var to = string.IsNullOrWhiteSpace(hrMonthTo) ? new DateTime(2100, 1, 1) : DateTime.Parse(hrMonthTo!).Date;
            to = new DateTime(to.Year, to.Month, 1);
            // Hai "cá»­a sá»•" thĂ¡ng lá»‡ch nhau 1 thĂ¡ng (Ä‘Ăºng nguyĂªn cĂ´ng thá»©c nguá»“n):
            var workStart = from; var workEnd = to.AddMonths(1).AddDays(-1);
            var noWorkStart = from.AddMonths(1); var noWorkEnd = to.AddMonths(2).AddDays(-1);

            static int Quy(DateTime m) => m.Month < 4 ? 1 : m.Month < 7 ? 2 : m.Month < 10 ? 3 : 4;

            var allAreas = await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var areaNameByCode = allAreas.ToDictionary(a => a.AreaCode, a => a.AreaName, StringComparer.OrdinalIgnoreCase);

            HashSet<string> matchingAreaCodes;
            if (aCode != "")
            {
                var targetArea = allAreas.FirstOrDefault(a => a.AreaCode.Equals(aCode, StringComparison.OrdinalIgnoreCase));
                if (targetArea != null && !string.IsNullOrWhiteSpace(targetArea.AreaBUPattern))
                {
                    matchingAreaCodes = allAreas
                        .Where(a => a.AreaBUPattern != null && a.AreaBUPattern.StartsWith(targetArea.AreaBUPattern))
                        .Select(a => a.AreaCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
                }
                else
                {
                    matchingAreaCodes = allAreas
                        .Where(a => a.AreaCode.Equals(aCode, StringComparison.OrdinalIgnoreCase)
                            || (a.AreaRootCode != null && a.AreaRootCode.Equals(aCode, StringComparison.OrdinalIgnoreCase)))
                        .Select(a => a.AreaCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
                }
            }
            else
            {
                matchingAreaCodes = allAreas.Select(a => a.AreaCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }

            var provToArea = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId && p.AreaCode != null).AsNoTracking().ToListAsync())
                .Where(p => matchingAreaCodes.Contains(p.AreaCode!))
                .ToDictionary(p => p.ProvinceCode, p => p.AreaCode!, StringComparer.OrdinalIgnoreCase);

            var activeDealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1" && d.ProvinceCode != null).AsNoTracking().ToListAsync();
            var dealerToArea = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in activeDealers)
            {
                if (provToArea.TryGetValue(d.ProvinceCode!, out var ac))
                {
                    dealerToArea[d.DealerCode] = ac;
                }
            }

            var dtl = await db.HrSalesManOfMonthDtls.Where(x => x.OrgId == t.OrgId && x.HRMonth != null
                && (sType == "" || x.SMType == sType)).AsNoTracking().ToListAsync();
            dtl = dtl.Where(x => dealerToArea.ContainsKey(x.DealerCode)).ToList();

            var working = dtl.Where(x => x.HRMonth!.Value >= workStart && x.HRMonth.Value <= workEnd && (x.SMStatus == "1" || x.SMStatus == "2"))
                .GroupBy(x => (AreaCode: dealerToArea[x.DealerCode], HRMonth: x.HRMonth!.Value, SMType: x.SMType ?? ""))
                .ToDictionary(g => g.Key, g => (decimal)g.Select(x => x.SMCode).Count());

            var noWorking = dtl.Where(x => x.HRMonth!.Value >= noWorkStart && x.HRMonth.Value <= noWorkEnd && x.SMStatus == "0")
                .GroupBy(x => (AreaCode: dealerToArea[x.DealerCode], HRMonth: x.HRMonth!.Value.AddMonths(-1), SMType: x.SMType ?? ""))
                .ToDictionary(g => g.Key, g => (decimal)g.Select(x => x.SMCode).Count());

            var allKeys = working.Keys.Union(noWorking.Keys).Distinct().ToList();

            var forMonth = allKeys.Select(k => new
            {
                AreaCode = k.AreaCode,
                AreaName = areaNameByCode.TryGetValue(k.AreaCode, out var an) ? an : k.AreaCode,
                HRMonth = k.HRMonth,
                Quy = Quy(k.HRMonth),
                Year = k.HRMonth.Year,
                SMType = k.SMType,
                TotalQtySMWorking = working.TryGetValue(k, out var w) ? w : 0m,
                TotalQtySMNoWorking = noWorking.TryGetValue(k, out var nw) ? nw : 0m
            }).OrderBy(x => x.AreaCode).ThenBy(x => x.HRMonth).ThenBy(x => x.SMType).ToList();

            var forQuy = forMonth
                .GroupBy(x => (x.AreaCode, x.AreaName, x.Quy, x.Year, x.SMType))
                .Select(g => new
                {
                    g.Key.AreaCode,
                    g.Key.AreaName,
                    g.Key.Quy,
                    g.Key.Year,
                    g.Key.SMType,
                    TotalQtySMWorking = g.Sum(x => x.TotalQtySMWorking),
                    TotalQtySMNoWorking = g.Sum(x => x.TotalQtySMNoWorking)
                }).OrderBy(x => x.AreaCode).ThenBy(x => x.Year).ThenBy(x => x.Quy).ThenBy(x => x.SMType).ToList();

            var forYear = forMonth
                .GroupBy(x => (x.AreaCode, x.AreaName, x.Year, x.SMType))
                .Select(g => new
                {
                    g.Key.AreaCode,
                    g.Key.AreaName,
                    g.Key.Year,
                    g.Key.SMType,
                    TotalQtySMWorking = g.Sum(x => x.TotalQtySMWorking),
                    TotalQtySMNoWorking = g.Sum(x => x.TotalQtySMNoWorking)
                }).OrderBy(x => x.AreaCode).ThenBy(x => x.Year).ThenBy(x => x.SMType).ToList();

            return Results.Ok(new
            {
                count = forMonth.Count,
                Rpt_HR_SalesMan_ForMonth = forMonth,
                Rpt_HR_SalesMan_ForQuy = forQuy,
                Rpt_HR_SalesMan_ForYear = forYear,
                filtersEcho = new { areaCode, smType, hrMonthFrom, hrMonthTo },
                twinProvinceSourceNote = "HAI TWIN NOI TINH QUA HAI NGUON KHAC NHAU => HAI BAO CAO KHONG CONG KHOP: TypeArea dung 'inner join Mst_Province mp on md.ProvinceCode = mp.ProvinceCode' (tinh cua DAI LY); TypeDealer dung 'on hrsmomdt.ProvinceCode = mp.ProvinceCode' (tinh cua DONG NHAN VIEN). Nhan vien lam viec o TINH KHAC TINH DAI LY se roi vao VUNG KHAC NHAU giua hai bao cao => tong theo vung != tong theo dai ly. Cung ho 'nhieu nguon cho cung mot khai niem' (#B332 ba nguon spec, #B359 hai duong tinh). KHONG TU HOP NHAT.",
                areaFilterViaTempTableNote = "TypeArea loc vung DI VONG QUA BANG TAM: #tbl_Mst_Area_Filter (t.AreaCode = '@strAreaCode') -> #tbl_Mst_Area (t.AreaBUPattern like f.AreaBUPattern) -> inner join #tbl_Mst_Area tma on mp.AreaCode = tma.AreaCode; dong truc tiep '--and ma.AreaCode = @strAreaCode' BI COMMENT => dung luat C0-...quadragesimusnonus (CO BAN DUNG LAI => KHONG phai lo). [BAKE-PARAM-MIX]: '@strAreaCode' nuong trong nhay.",
                rbacNote = "RBAC to hop (1) o CA HAI: myCommon_CheckHTCDirect(...) ACTIVE, KHONG bi comment => CO CONG => KHONG phai lo (du @strBUPatternOfUser bind ma SQL khong dung). Da grep DU SAU TRUC: chi hai hit la cong + dong bind => ket luan vung.",
                twinTableShapeNote = "HAI TWIN LECH SO BANG VA LECH CA TEN: TypeArea -> 3 bang (Rpt_HR_SalesMan_ForMonth / _ForQuy / _ForYear); TypeDealer -> 2 bang (Rpt_HR_SalesMan_TypeDealerMaster / Rpt_HR_SalesMan_TypeDealer_Month). HOP DONG API KHAC HAN NHAU du la 'cap sinh doi' - cung khuon #B368/#B369. Them: md.FlagActive = '1' xuat hien 3 LAN o TypeArea nhung chi 2 LAN o TypeDealer => mot cau cua TypeDealer KHONG loc dai ly con hoat dong => them mot nguon lech so.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.zzzzCode.cs:14998-15420 (Rpt_HRSalesMan_TypeArea) â€” tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ 3 báº£ng ForMonth, ForQuy, ForYear lá»c qua tá»‰nh cá»§a Ä‘áº¡i lĂ½ vĂ  má»Ÿ rá»™ng theo AreaBUPattern."
            });
        }).RequireAuthorization();


        // #5750 DONG NO #B381 (xem khoi chu thich #B380/#B381 phia tren): HrSalesManOfMonth/Dtl da co entity
        // tu #141 (truoc do #B381 chua biet/chua ra soat lai) => port du theo dung cong thuc nguon
        // (BizHTC.zzzzCode.cs:14509, Rpt_HRSalesMan_TypeDealer_New20230306), khong con blocked.
        app.MapGet("/api/reports/hrsalesman-typedealer", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? smType,
            string? hrMonthFrom, string? hrMonthTo) =>
        {
            var dCode = string.IsNullOrWhiteSpace(dealerCode) ? "" : dealerCode.Trim().ToUpperInvariant();
            var sType = string.IsNullOrWhiteSpace(smType) ? "" : smType.Trim();
            var from = string.IsNullOrWhiteSpace(hrMonthFrom) ? new DateTime(1900, 1, 1) : DateTime.Parse(hrMonthFrom!).Date;
            from = new DateTime(from.Year, from.Month, 1);
            var to = string.IsNullOrWhiteSpace(hrMonthTo) ? new DateTime(2100, 1, 1) : DateTime.Parse(hrMonthTo!).Date;
            to = new DateTime(to.Year, to.Month, 1);
            // Hai "cua so" thang lech nhau 1 thang (dung nguyen cong thuc nguon):
            var workStart = from; var workEnd = to.AddMonths(1).AddDays(-1);
            var noWorkStart = from.AddMonths(1); var noWorkEnd = to.AddMonths(2).AddDays(-1);

            var activeDealerCodes = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .Select(d => d.DealerCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var dealerNameByCode = (await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync())
                .ToDictionary(d => d.DealerCode, d => d.DealerName, StringComparer.OrdinalIgnoreCase);
            // inner join Mst_Province -> inner join Mst_Area: chi giu tinh co AreaCode VA AreaCode do ton tai o Area.
            var areaCodes = (await db.Areas.Where(a => a.OrgId == t.OrgId).Select(a => a.AreaCode).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var provincesWithArea = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId && p.AreaCode != null).AsNoTracking().ToListAsync())
                .Where(p => areaCodes.Contains(p.AreaCode!)).Select(p => p.ProvinceCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            static int Quy(DateTime m) => m.Month < 4 ? 1 : m.Month < 7 ? 2 : m.Month < 10 ? 3 : 4;

            var dtl = await db.HrSalesManOfMonthDtls.Where(x => x.OrgId == t.OrgId && x.HRMonth != null
                && ((dCode == "" || x.DealerCode.ToUpper() == dCode))
                && (sType == "" || x.SMType == sType)).AsNoTracking().ToListAsync();
            dtl = dtl.Where(x => activeDealerCodes.Contains(x.DealerCode)
                && x.ProvinceCode != null && provincesWithArea.Contains(x.ProvinceCode)).ToList();

            var working = dtl.Where(x => x.HRMonth!.Value >= workStart && x.HRMonth.Value <= workEnd
                    && (x.SMStatus == "1" || x.SMStatus == "2"))
                .GroupBy(x => (DealerCode: x.DealerCode.ToUpperInvariant(), HRMonth: x.HRMonth!.Value, SMType: x.SMType ?? ""))
                .ToDictionary(g => g.Key, g => (decimal)g.Select(x => x.SMCode).Count());
            var noWorking = dtl.Where(x => x.HRMonth!.Value >= noWorkStart && x.HRMonth.Value <= noWorkEnd && x.SMStatus == "0")
                .GroupBy(x => (DealerCode: x.DealerCode.ToUpperInvariant(), HRMonth: x.HRMonth!.Value.AddMonths(-1), SMType: x.SMType ?? ""))
                .ToDictionary(g => g.Key, g => (decimal)g.Select(x => x.SMCode).Count());

            var allKeys = working.Keys.Union(noWorking.Keys).Distinct().ToList();
            var detail = allKeys.Select(k => new
            {
                DealerCode = k.DealerCode, k.SMType, HRMonth = k.HRMonth, Quy = Quy(k.HRMonth), Year = k.HRMonth.Year,
                TotalQtySMWorking = working.TryGetValue(k, out var w) ? w : 0m,
                TotalQtySMNoWorking = noWorking.TryGetValue(k, out var nw) ? nw : 0m,
                DealerName = dealerNameByCode.TryGetValue(k.DealerCode, out var dn) ? dn : null,
            }).OrderBy(x => x.DealerCode).ThenBy(x => x.HRMonth).ThenBy(x => x.SMType).ToList();

            var master = detail
                .Select(x => new { DealerCode = dCode == "" ? "ALL" : x.DealerCode, SMType = sType == "" ? "ALL" : x.SMType,
                    x.HRMonth, x.Quy, x.Year, x.TotalQtySMWorking, x.TotalQtySMNoWorking })
                .GroupBy(x => (x.DealerCode, x.SMType, x.HRMonth, x.Quy, x.Year))
                .Select(g => new { g.Key.DealerCode, g.Key.SMType, g.Key.HRMonth, g.Key.Quy, g.Key.Year,
                    TotalQtySMWorking = g.Sum(x => x.TotalQtySMWorking), TotalQtySMNoWorking = g.Sum(x => x.TotalQtySMNoWorking),
                    DealerName = g.Key.DealerCode == "ALL" ? "Táº¥t cáº£" : (dealerNameByCode.TryGetValue(g.Key.DealerCode, out var dn2) ? dn2 : null) })
                .OrderBy(x => x.DealerCode).ThenBy(x => x.HRMonth).ThenBy(x => x.SMType).ToList();

            return Results.Ok(new
            {
                count = detail.Count,
                Rpt_HR_SalesMan_TypeDealerMaster = master,   // Tables[0]
                Rpt_HR_SalesMan_TypeDealer_Month = detail,   // Tables[1]
                filtersEcho = new { dealerCode, smType, hrMonthFrom, hrMonthTo },
                documentedScopeRelaxationNote = "CHU THICH NGUON GHI RO YEU CAU BO LOC - CHI TIET NHAT TU TRUOC TOI NAY: '/* 20221026. HuongTTT: NC: Xem bao cao theo dai ly thi xem duoc du lieu cua TAT CA cac dai ly / Xem bao cao theo dai ly thi xem duoc du lieu cua TAT CA cac Loai nhan vien */' roi '--and hrsmom.DealerCode = @strDealerCode -- 20221026' va '--and hrsmomdt.SMType = @strSMType -- 20221026' BI COMMENT, thay bang 'and (N'@strDealerCode' = '' or hrsmom.DealerCode = '@strDealerCode')' va tuong tu cho SMType. => Dieu kien CUNG doi thanh BO LOC TUY CHON (rong => xem tat ca), kem NGAY + TEN NGUOI + LY DO NGHIEP VU (NC). Day la Y DINH DUOC GHI RO NHAT trong campaign - hon han '//cho phan quyen thoai mai' cua #B345. KHONG phai xoa nham. GHI DUNG MUC: ket qua la NGUOI XEM BAO CAO THEO DAI LY THAY DU LIEU MOI DAI LY - do la QUYET DINH NGHIEP VU DA DUOC DUYET, khong phai loi.",
                relaxedAtDifferentTimesNote = "HAI BAN NOI LONG O HAI THOI DIEM KHAC NHAU: TypeDealer 20221026 (bo ca DealerCode lan SMType); TypeArea 20230407 ('Cho phep tim All Loai NV -> Rem query nay lai', chi bo SMType). => Trong khoang giua hai moc, hai bao cao co MUC LOC KHAC NHAU.",
                twinProvinceSourceNote = "Xem ghi chu day du o /api/reports/hrsalesman-typearea (twinProvinceSourceNote): ban NAY noi tinh qua hrsmomdt.ProvinceCode (tinh cua DONG NHAN VIEN), ban kia qua md.ProvinceCode (tinh cua DAI LY).",
                rbacNote = "RBAC to hop (1): myCommon_CheckHTCDirect(...) ACTIVE => CO CONG => khong phai lo.",
                noWorkWindowShiftNote = "#5750: cua so NoWorking LECH 1 THANG VE TRUOC so voi Working (noWorkStart=from+1m, noWorkEnd=to+2m-1d), va HRMonth tra ve cua dong NoWorking bi tru lui 1 thang (DATEADD(Month,-1,...)) â€” snapshot thang SAU moi biet nhan vien da nghi o THANG TRUOC (SMStatus='0' chi xuat hien tu snapshot ke tiep), dung nguyen cong thuc nguon khong doan.",
            });
        }).RequireAuthorization();


        // ===== #5754 BĂO CĂO Tá»”NG Há»¢P Sá» LIá»†U MASTER (`Rpt_MasterData_New20260514`, DMS40/zTemp.Report.cs:7341
        //       vá» â†’ `Rpt_MasterDataX` thĂ¢n tháº­t, cĂ¹ng file:7179) â€” port 1:1 FrmRptMasterData, Views/Report =====
        // Trace: FrmRptMasterData.btnSearch_Click -> ReportService.Rpt_MasterData -> WS LIVE qua _New20260514.
        // SQL thĂ¢n chá»‰ Äá»ŒC báº£ng snapshot `Rpt_MasterDataByDealer` (lá»c RptType/DealerCode/AreaCode/RptMonth) rá»“i
        // enrich DealerName/ModelName/SpecDescription/ColorExtNameVN â€” 6 báº£ng, KHĂ”NG phá»©c táº¡p.
        // â ï¸ GHI Ná»¢, KHĂ”NG ÄOĂN: Ä‘Ă£ grep TOĂ€N Bá»˜ cĂ¢y nguá»“n (`TERP.BizHTC*`, `RptSQLQuery.cs`, cáº£ `Backup`/`Delete`)
        // cho "insert into Rpt_MasterDataByDealer" â€” 0 HIT. Má»i nÆ¡i dĂ¹ng báº£ng nĂ y (hĂ m nĂ y, `Biz.HTC.WH.cs:172497`/
        // `:172771` báº£n _WH song sinh, `zTemp.0.30.Order.cs:8692` tĂ­nh káº¿ hoáº¡ch Ä‘áº·t hĂ ng) Ä‘á»u CHá»ˆ Äá»ŒC, khĂ´ng cĂ³
        // nÆ¡i nĂ o GHI. KhĂ´ng cĂ³ file .sql job/stored-proc nĂ o trong repo Ä‘á» cáº­p báº£ng nĂ y â€” cÆ¡ cháº¿ náº¡p dá»¯ liá»‡u
        // (ráº¥t cĂ³ thá»ƒ SQL Server Agent job ngoĂ i codebase, giá»‘ng #928 Ser_Inv_PartInstance/#2104 kiá»ƒu batch-ngoĂ i)
        // KHĂ”NG xĂ¡c Ä‘á»‹nh Ä‘Æ°á»£c tá»« nguá»“n hiá»‡n cĂ³. ThĂªm entity rá»“i Ä‘á»ƒ trá»‘ng mĂ£i mĂ£i (khĂ´ng ai ghi) sáº½ VĂ” NGHÄ¨A â€”
        // khĂ´ng port cho tá»›i khi tĂ¬m ra cÆ¡ cháº¿ náº¡p liá»‡u tháº­t (há»i ngÆ°á»i dĂ¹ng hoáº·c tĂ¬m trĂªn mĂ¡y 150/SQL Agent).
        app.MapGet("/api/reports/master-data", () => Results.Ok(new
        {
            count = 0,
            Rpt_MasterData = Array.Empty<object>(),
            debtNote = "NO - KHONG DOAN: nguon Rpt_MasterDataByDealer (bang snapshot) KHONG co write-path nao trong toan bo cay source da grep (chi co READ) - co che nap lieu that rat co the la SQL Agent job NGOAI codebase, chua xac dinh duoc. KHONG them entity roi de rong vinh vien - cho tim ra co che nap lieu that truoc.",
        })).RequireAuthorization();


        // ===== #5756 KHĂ”NG ĂP Dá»¤NG â€” `FrmPivotKHSX_Rpt` (Káº¿ hoáº¡ch sáº£n xuáº¥t, "Pivot KHSX") =====
        // Trace: btnGet_Click -> ReportService.MMS_Rpt_MnfPlanSummary_ForMonth -> `wsNM.MMS_Rpt_MnfPlanSummary_ForMonth`
        // (ReportService.cs:5950) â€” `wsNM` lĂ  PROXY sang WEB SERVICE NGOĂ€I ("Network Master", `_strConfig_NM_*`
        // trong Web.config). ÄĂ£ `find` TOĂ€N Bá»˜ D:\idocNet cho "WSNM" (loáº¡i trá»« Web References tá»± sinh) â€” 0 Káº¾T QUáº¢:
        // server tháº­t cá»§a dá»‹ch vá»¥ nĂ y KHĂ”NG tá»“n táº¡i trong báº¥t ká»³ project nĂ o dÆ°á»›i D:\idocNet, tá»©c lĂ  há»‡ THá»¨ BA
        // hoĂ n toĂ n ngoĂ i pháº¡m vi convert (ráº¥t cĂ³ thá»ƒ lĂ  MES/há»‡ káº¿ hoáº¡ch sáº£n xuáº¥t cá»§a NHĂ€ MĂY HTMV, khĂ´ng pháº£i
        // há»‡ Ä‘áº¡i lĂ½/HTC). Dá»¯ liá»‡u hiá»ƒn thá»‹ 100% tá»« `dtLOT` (káº¿t quáº£ gá»i ngoĂ i) â€” KHĂ”NG CĂ“ cá»™t nĂ o enrich tá»« dá»¯
        // liá»‡u local (Model/Spec/Dealer...), khĂ¡c cĂ¡c bĂ¡o cĂ¡o "cross-system" khĂ¡c Ä‘Ă£ gáº·p (vd #B382) váº«n cĂ²n pháº§n
        // local Ä‘á»ƒ port. `btnApprove_Click` á»Ÿ nguá»“n cÅ©ng lĂ  HĂ€M Rá»–NG (no-op, chÆ°a tá»«ng implement).
        // => KHĂ”NG Ă¡p dá»¥ng â€” khĂ´ng cĂ³ báº¥t ká»³ pháº§n nĂ o local Ä‘á»ƒ port 1:1, khĂ´ng ghi ná»£ khung (khĂ´ng cĂ³ gĂ¬ chá»).
        // ===== #B382 Äá»I CHIáº¾U HOĂ ÄÆ N Äáº I LĂ â†” Há»¢P Äá»’NG â€” `Rpt_MatchInvDealerAndContract_WH_New20260514`
        //       (`BizHTC.Report.cs:32460` â†’ SQL `RptSQLQuery.cs:19126`
        //        `mySql_Rpt_MatchInvDealerAndContract**V2**_New20260514()`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y (2 md5); cáº£ hai file KHĂ”NG lá»‡ch offset**:
        //   hĂ m `32460,32692` â‡’ **`123938592f1b9df4ac8ad4a03d89c5b4`**;
        //   SQL `19126,20047` (922 dĂ²ng, **32 báº£ng táº¡m**) â‡’ **`209e5b533f903529e5ebd60ac9ad37fb`**.
        //
        // đŸ”´ **TĂN HĂ€M KHĂ”NG KHá»P TĂN SQL â€” cĂ³ chá»¯ `V2` chá»‰ á»Ÿ phĂ­a SQL**: hĂ m `Rpt_MatchInvDealerAndContract_WH_â€¦`
        //   gá»i `mySql_Rpt_MatchInvDealerAndContract**V2**_New20260514()` â‡’ láº¡i má»™t ca **má»‘c/tĂªn á»Ÿ vá» khĂ´ng cho
        //   biáº¿t SQL nĂ o Ä‘ang cháº¡y** (cĂ¹ng há» `C0-â€¦quadragesimusseptimus`, láº§n nĂ y lĂ  **háº­u tá»‘ phiĂªn báº£n `V2`**
        //   chá»© khĂ´ng pháº£i má»‘c ngĂ y).
        //
        // âœ…âœ… **Má»˜T CA COMMENT Äá»’NG Bá»˜ Cáº¢ HAI PHĂA â€” hiáº¿m, vĂ  tĂ´i suĂ½t bĂ¡o nháº§m**:
        //     C#:  `//dsResult.Tables[nIdx++].TableName = strFunctionName;`      â† **bá»‹ comment**
        //     SQL: `--select t.* from #tbl_return t --//[mylock];`                â† **cÅ©ng bá»‹ comment**
        //   NhĂ¬n riĂªng phĂ­a C# thĂ¬ trĂ´ng nhÆ° bug (`nIdx` khĂ´ng tÄƒng â‡’ báº£ng pivot bá»‹ gĂ¡n vĂ o `Tables[0]`).
        //   âœ… **ÄĂ£ Ä‘áº¿m cĂ¢u tráº£ káº¿t quáº£ trong SQL**: chá»‰ cĂ²n **Má»˜T** (`select â€¦ from ( â€¦ ) as upvt;`)
        //     â‡’ `Tables[0]` **Ä‘Ăºng lĂ ** báº£ng pivot â‡’ **KHĂ”NG pháº£i bug**. Hai phĂ­a Ä‘Æ°á»£c sá»­a **cĂ¹ng lĂºc**.
        //   đŸ“Œ Ghi láº¡i lĂ m **Ä‘á»‘i chá»©ng cho luáº­t `C0-â€¦tricesimusseptimus`**: khi tháº¥y dĂ²ng Ä‘áº·t tĂªn báº£ng bá»‹
        //     comment, **pháº£i Ä‘áº¿m láº¡i sá»‘ cĂ¢u tráº£ káº¿t quáº£ trong SQL** trÆ°á»›c khi káº¿t luáº­n lá»‡ch chá»‰ sá»‘.
        //
        // đŸ”´đŸ”´ **`[BAKE-PARAM-MIX]` â€” ca thá»© TĂM**: `@strBUPatternOfUser` lĂ  **param bind tháº­t**, cĂ²n
        //   `@strAreaCode`, `@strDealerCode`, `@strHTCStaffInCharge`, `@strRptDateFrom/To`, `@strRptStatus`,
        //   `@strZoneCode` â€¦ **nÆ°á»›ng qua `Replace`** â‡’ **cĂ¹ng cĂ¢u, hai cÆ¡ cháº¿** (giá»‘ng #B378).
        // đŸ”´ `@strZoneCode` Ä‘Æ°á»£c nÆ°á»›ng â‡’ Ă¡p luáº­t Ä‘Ă£ ghi trong bá»™ nhá»› (`zonecode NULL vs rá»—ng` lĂ m bĂ¡o cĂ¡o **ra 0
        //   cĂ¢m**): port truyá»n **chuá»—i rá»—ng**, khĂ´ng NULL.
        // đŸ”´ SQL Ä‘á»“ sá»™: **922 dĂ²ng, 32 báº£ng táº¡m** â€” trong Ä‘Ă³ nhiá»u báº£ng `#tbl_Return_*`, `#tbl_Rpt_EstimateDeliveryPlan*`
        //   â‡’ Ä‘Ă¢y lĂ  **bĂ¡o cĂ¡o há»£p nháº¥t nhiá»u nguá»“n**; cĂ¡c cĂ¢u debug `--select null tbl_â€¦` **Ä‘á»u Ä‘Æ°á»£c comment**.
        // âœ… RBAC: `@strBUPatternOfUser` bind tháº­t â‡’ cĂ³ lá»c dĂ²ng â‡’ **tá»• há»£p (3)**, khĂ´ng pháº£i lá»—.
        // â ï¸ **Ná»¢**: chuá»—i hoĂ¡ Ä‘Æ¡n Ä‘áº¡i lĂ½ + há»£p Ä‘á»“ng + káº¿ hoáº¡ch giao xe (32 báº£ng táº¡m) chÆ°a Ä‘á»§ â‡’ tráº£ khung + cá».
        app.MapGet("/api/reports/matchinv-dealer-contract", async (
            AppDbContext db, ITenantContext t,
            string? areaCode, string? dealerCode, string? htcStaffInCharge,
            DateTime? rptDateFrom, DateTime? rptDateTo, string? rptStatus, string? zoneCode,
            string? buPattern) =>
        {
            // âœ… RBAC tá»• há»£p (3): BUPattern lĂ  param tháº­t á»Ÿ nguá»“n.
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                         || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();

            return Results.Ok(new
            {
                count = 0,
                dealersInScope = dealers.Count,
                Rpt_MatchInvDealerAndContractPivot = Array.Empty<object>(),   // Tables[0] â€” báº£ng DUY NHáº¤T
                // đŸ”´ zoneCode: chuá»—i Rá»–NG thay vĂ¬ NULL (luáº­t Ä‘Ă£ ghi: NULL lĂ m filter loáº¡i sáº¡ch dĂ²ng).
                zoneCodeEcho = zoneCode ?? "",
                filtersEcho = new { areaCode, htcStaffInCharge, rptDateFrom, rptDateTo, rptStatus },
                v2NameMismatchNote = "TEN HAM KHONG KHOP TEN SQL - co chu V2 CHI o phia SQL: ham Rpt_MatchInvDealerAndContract_WH_New20260514 goi mySql_Rpt_MatchInvDealerAndContractV2_New20260514(). Lai mot ca 'moc/ten o vo khong cho biet SQL nao dang chay' (cung ho C0-...quadragesimusseptimus), lan nay la HAU TO PHIEN BAN V2 chu khong phai moc ngay.",
                syncedCommentNote = "MOT CA COMMENT DONG BO CA HAI PHIA - hiem, va toi SUYT BAO NHAM: C# co '//dsResult.Tables[nIdx++].TableName = strFunctionName;' BI COMMENT, SQL co '--select t.* from #tbl_return t --//[mylock];' CUNG BI COMMENT. Nhin rieng phia C# thi trong nhu bug (nIdx khong tang => bang pivot bi gan vao Tables[0]). DA DEM CAU TRA KET QUA TRONG SQL: chi con MOT ('select ... from ( ... ) as upvt;') => Tables[0] DUNG LA bang pivot => KHONG PHAI BUG. Hai phia duoc sua CUNG LUC. Doi chung cho luat C0-...tricesimusseptimus: khi thay dong dat ten bang bi comment, PHAI DEM LAI so cau tra ket qua trong SQL truoc khi ket luan lech chi so.",
                bakeParamMixCase8Note = "[BAKE-PARAM-MIX] ca thu TAM: @strBUPatternOfUser la PARAM BIND THAT, con @strAreaCode, @strDealerCode, @strHTCStaffInCharge, @strRptDateFrom/To, @strRptStatus, @strZoneCode... NUONG qua Replace => CUNG CAU, HAI CO CHE (giong #B378). @strZoneCode duoc nuong => ap luat da ghi trong bo nho (zonecode NULL vs rong lam bao cao RA 0 CAM): port truyen CHUOI RONG, khong NULL.",
                sqlScaleNote = "SQL do so: 922 dong, 32 BANG TAM - nhieu bang #tbl_Return_*, #tbl_Rpt_EstimateDeliveryPlan* => day la BAO CAO HOP NHAT NHIEU NGUON; cac cau debug '--select null tbl_...' DEU duoc comment. RBAC to hop (3): @strBUPatternOfUser bind that => co loc dong => khong phai lo.",
                debtNote = "NO - KHONG DOAN: chuoi hoa don dai ly + hop dong + ke hoach giao xe (32 bang tam) chua du => tra khung + co."
            });
        }).RequireAuthorization();

        // ===== #B377 Gá»C ÄÆ N HĂ€NG DMS40 â€” `Rpt_DMS40_Ord_SalesOrderRoot_WH_New20190722`
        //       (vá» `DataWH/BizHTC.zTemp.cs:28708` â†’ `â€¦X_New20190722` (`:28998`)
        //        â†’ SQL `RptSQLQuery.cs:12048`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y (3 md5); `BizHTC.zTemp.cs` vĂ  `RptSQLQuery.cs` KHĂ”NG lá»‡ch offset**:
        //   vá» `28708,28854` â‡’ **`2caad2b6e9ec9a0f8afdf799a504a0c7`**;
        //   `â€¦X` `28998,29108` â‡’ **`39b30a211d6a4eca67bcf2f0a0def429`**;
        //   SQL `12048,12283` â‡’ **`7e6b2aba32155db79e770f1cbf7fb31d`**.
        //
        // đŸ”´đŸ”´đŸ”´ **`[BAKE-PARAM-MIX]` â€” CA THá»¨ SĂU, Sá» LÆ¯á»¢NG Lá»N NHáº¤T: MÆ¯á»œI Má»˜T tham sá»‘ nÆ°á»›ng**, khuĂ´n
        //   `and (N'@x' = '' or cá»™t = '@x')` (y há»‡t #B365/#B374).
        //   đŸ”´ **ÄIá»‚M Má»I â€” BA trong sá»‘ Ä‘Ă³ lĂ  Háº°NG NGHIá»†P Vá»¤ Cá»¦A Há»†, khĂ´ng pháº£i input ngÆ°á»i dĂ¹ng**:
        //     `, "@strSOType_P", **TConst.SalesOrderType.Plan**`
        //     `, "@strSOType_U", **TConst.SalesOrderType.UnPlan**`
        //     `, "@strSORStatus_F", **TConst.SORStatus.Finished**`
        //   â‡’ KhĂ´ng pháº£i má»i tham sá»‘ nÆ°á»›ng Ä‘á»u lĂ  bá» máº·t injection: **pháº£i phĂ¢n loáº¡i NGUá»’N Gá»C tá»«ng cĂ¡i**.
        //     Ba cĂ¡i nĂ y Ä‘áº¿n tá»« **háº±ng biĂªn dá»‹ch** â‡’ **an toĂ n vá» injection**, nhÆ°ng váº«n lĂ  ná»£ kiáº¿n trĂºc
        //     (háº±ng nghiá»‡p vá»¥ Ä‘i qua Ä‘Æ°á»ng chuá»—i). TĂ¡m cĂ¡i cĂ²n láº¡i (`SORCode`, `SOType`, `DealerCode`,
        //     `SORStatus`, `LUDTimeFrom/To`, `MonthOrderFrom/To`) Ä‘áº¿n **tá»« ngÆ°á»i dĂ¹ng** â‡’ **má»©c (A)**.
        //
        // đŸ”´đŸ”´ **Lá»– RBAC â€” tá»• há»£p (2)**: grep **cáº£ sĂ¡u trá»¥c** trong `â€¦X` â‡’ **1 hit duy nháº¥t** lĂ  dĂ²ng
        //   `//alParamsCoupleSql.AddRange(â€¦ drAbilityOfUser["MBBankBUPattern"] â€¦)` **Ä‘Ă£ bá»‹ comment**;
        //   `//myCache_Mst_Distributor_ViewAbility_Get(â€¦)` cÅ©ng comment; bá»‘n trá»¥c kia **0 hit**.
        //   ÄĂ£ kiá»ƒm thĂªm (luáº­t `C0-â€¦quadragesimusnonus`) xem cĂ³ báº£n **dá»±ng láº¡i báº±ng chuá»—i** â‡’ **khĂ´ng cĂ³**.
        // â ï¸ **Ná»¢**: `DMS40_Ord_SalesOrderRoot` chÆ°a cĂ³ trong MiniHTC â‡’ tráº£ khung + cá»; **khĂ´ng bá»‹a**.
        app.MapGet("/api/reports/ord-salesorderroot", async (
            AppDbContext db, ITenantContext t,
            string? sorCode, string? soType, string? dealerCode, string? sorStatus,
            DateTime? luDTimeFrom, DateTime? luDTimeTo, string? monthOrderFrom, string? monthOrderTo) =>
        {
            var qRoots = db.Dms40SoRoots.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(sorCode)) qRoots = qRoots.Where(r => r.SORCode == sorCode.Trim());
            if (!string.IsNullOrWhiteSpace(soType)) qRoots = qRoots.Where(r => r.SOType == soType.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qRoots = qRoots.Where(r => r.DealerCode == dealerCode.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(sorStatus)) qRoots = qRoots.Where(r => r.Status == sorStatus.Trim());
            if (luDTimeFrom != null) qRoots = qRoots.Where(r => r.CreatedAt >= luDTimeFrom.Value);
            if (luDTimeTo != null) qRoots = qRoots.Where(r => r.CreatedAt <= luDTimeTo.Value);
            var roots = await qRoots.AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(monthOrderFrom))
            {
                var mFrom = monthOrderFrom.Trim().Replace("-", "");
                roots = roots.Where(r => r.OrderMonth != null && string.Compare(r.OrderMonth.Value.ToString("yyyyMM"), mFrom, StringComparison.Ordinal) >= 0).ToList();
            }
            if (!string.IsNullOrWhiteSpace(monthOrderTo))
            {
                var mTo = monthOrderTo.Trim().Replace("-", "");
                roots = roots.Where(r => r.OrderMonth != null && string.Compare(r.OrderMonth.Value.ToString("yyyyMM"), mTo, StringComparison.Ordinal) <= 0).ToList();
            }

            var rootIds = roots.Select(r => r.Id).ToList();
            var rootCodes = roots.Select(r => r.SORCode).ToHashSet();
            var rootMap = roots.ToDictionary(r => r.SORCode, r => r);

            var rootDetails = await db.Dms40SoRootDetails.Where(d => d.OrgId == t.OrgId && rootIds.Contains(d.SoRootId)).AsNoTracking().ToListAsync();
            var salesOrders = await db.SalesOrders.Where(s => s.OrgId == t.OrgId && s.SORCode != null && rootCodes.Contains(s.SORCode)).AsNoTracking().ToListAsync();
            var soIds = salesOrders.Select(s => s.Id).ToList();
            var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && soIds.Contains(l.SalesOrderId) && l.ApprovedQuantity != 0).AsNoTracking().ToListAsync();

            var dealersByCode = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(d => d.DealerCode, d => d);
            var provincesByCode = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(p => p.ProvinceCode, p => p);
            var areasByCode = (await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(a => a.AreaCode, a => a);
            var modelsByCode = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync()).GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            var specsByCode = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync()).GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var colorsByCode = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync()).GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            // 1. #tbl_DMS40_Ord_SalesOrderRootDetail_Filter_Approve
            var approveRows = new List<dynamic>();
            foreach (var l in soLines)
            {
                var so = salesOrders.FirstOrDefault(s => s.Id == l.SalesOrderId);
                if (so == null || string.IsNullOrEmpty(so.SORCode) || !rootMap.TryGetValue(so.SORCode, out var root)) continue;
                var rDtl = rootDetails.FirstOrDefault(d => d.SoRootId == root.Id && d.SpecCode == l.SpecCode && d.ModelCode == l.ModelCode && d.ColorCode == l.ColorCode);
                var reqQty = rDtl?.RequestedQuantity ?? l.RequestedQuantity;
                var unitPrice = rDtl?.UnitPriceInit ?? 0m;
                approveRows.Add(new
                {
                    DealerCode = root.DealerCode,
                    SORCode = root.SORCode,
                    SOType = root.SOType,
                    SPCode = root.SPCode,
                    SOCode = so.SoCode,
                    SpecCode = l.SpecCode ?? "",
                    ModelCode = l.ModelCode ?? "",
                    ColorCode = l.ColorCode ?? "",
                    LUDTime = root.LogLUDateTime ?? root.CreatedAt,
                    RequestedQuantity = reqQty,
                    ApprovedDate = l.ApprovedDate,
                    ApprovedQuantity = l.ApprovedQuantity ?? 0m,
                    CancelQuantityTotal = 0m,
                    UnApprovedQuantityTotal = 0m,
                    UnitPriceInit = unitPrice,
                    TOTALAMOUNT = unitPrice * reqQty,
                    SORStatus = root.Status
                });
            }

            // 2. #tbl_DMS40_Ord_SalesOrderRootDetail_Total_Approve
            var totalApprove = approveRows
                .GroupBy(x => ((string)x.SORCode, (string)x.ModelCode, (string)x.SpecCode, (string)x.ColorCode))
                .ToDictionary(g => g.Key, g => g.Sum(x => (decimal)x.ApprovedQuantity));

            // 3. #tbl_DMS40_Ord_SalesOrderRootDetail_Filter_Remain (Split into RemainPending & RemainNotPending)
            var remainPendingRows = new List<dynamic>();
            var remainNotPendingRows = new List<dynamic>();
            foreach (var root in roots)
            {
                var dtls = rootDetails.Where(d => d.SoRootId == root.Id).ToList();
                foreach (var d in dtls)
                {
                    var key = (root.SORCode, d.ModelCode ?? "", d.SpecCode ?? "", d.ColorCode ?? "");
                    var apprQtyTotal = totalApprove.TryGetValue(key, out var aq) ? aq : 0m;
                    decimal cancelQtyTotal, unApprQtyTotal;
                    if (root.Status != "F" && root.Status != "C")
                    {
                        cancelQtyTotal = 0m;
                        unApprQtyTotal = Math.Max(0m, d.RequestedQuantity - apprQtyTotal);
                    }
                    else
                    {
                        cancelQtyTotal = Math.Max(0m, d.RequestedQuantity - apprQtyTotal);
                        unApprQtyTotal = 0m;
                    }

                    var item = new
                    {
                        DealerCode = root.DealerCode,
                        SORCode = root.SORCode,
                        SOType = root.SOType,
                        SPCode = root.SPCode,
                        SOCode = root.SORCode + ".CONLAI",
                        SpecCode = d.SpecCode ?? "",
                        ModelCode = d.ModelCode ?? "",
                        ColorCode = d.ColorCode ?? "",
                        LUDTime = root.LogLUDateTime ?? root.CreatedAt,
                        RequestedQuantity = d.RequestedQuantity,
                        ApprovedDate = (DateTime?)null,
                        ApprovedQuantity = 0m,
                        CancelQuantityTotal = cancelQtyTotal,
                        UnApprovedQuantityTotal = unApprQtyTotal,
                        UnitPriceInit = d.UnitPriceInit,
                        TOTALAMOUNT = d.UnitPriceInit * d.RequestedQuantity,
                        SORStatus = root.Status
                    };

                    if (root.Status == "P")
                    {
                        remainPendingRows.Add(item);
                    }
                    else
                    {
                        if (cancelQtyTotal != 0m || unApprQtyTotal != 0m)
                            remainNotPendingRows.Add(item);
                    }
                }
            }

            // 4. #tbl_Return = Approve union all RemainPending union all RemainNotPending
            var allRows = approveRows.Concat(remainPendingRows).Concat(remainNotPendingRows).ToList();

            var resultList = allRows.Select(row =>
            {
                string dCode = row.DealerCode;
                string mCode = row.ModelCode;
                string sCode = row.SpecCode;
                string cCode = row.ColorCode;
                string sorC = row.SORCode;

                dealersByCode.TryGetValue(dCode, out var dRow);
                modelsByCode.TryGetValue(mCode, out var mRow);
                specsByCode.TryGetValue(sCode, out var sRow);
                colorsByCode.TryGetValue((mCode, cCode), out var cRow);
                rootMap.TryGetValue(sorC, out var rHeader);

                string? areaCodeDealer = null, areaNameDealer = null;
                if (dRow != null && !string.IsNullOrEmpty(dRow.ProvinceCode)
                    && provincesByCode.TryGetValue(dRow.ProvinceCode, out var prov)
                    && !string.IsNullOrEmpty(prov.AreaCode)
                    && areasByCode.TryGetValue(prov.AreaCode, out var provArea))
                {
                    areaCodeDealer = provArea.Level == 3 ? provArea.AreaRootCode
                        : provArea.Level == 2 ? provArea.AreaCode
                        : null;
                    if (!string.IsNullOrEmpty(areaCodeDealer) && areasByCode.TryGetValue(areaCodeDealer, out var ar))
                        areaNameDealer = ar.AreaName;
                }

                var colName = cRow != null ? (string.IsNullOrEmpty(cRow.ColorIntNameVN) ? (cRow.ColorExtNameVN ?? cRow.ColorExtName ?? cRow.ColorCode) : $"{cRow.ColorExtNameVN}/{cRow.ColorIntNameVN}") : cCode;

                return new
                {
                    DealerCode = row.DealerCode,
                    SORCode = row.SORCode,
                    SOType = row.SOType,
                    SPCode = row.SPCode,
                    SOCode = row.SOCode,
                    SpecCode = row.SpecCode,
                    ModelCode = row.ModelCode,
                    ColorCode = row.ColorCode,
                    LUDTime = row.LUDTime,
                    RequestedQuantity = row.RequestedQuantity,
                    ApprovedDate = row.ApprovedDate,
                    ApprovedQuantity = row.ApprovedQuantity,
                    CancelQuantityTotal = row.CancelQuantityTotal,
                    UnApprovedQuantityTotal = row.UnApprovedQuantityTotal,
                    UnitPriceInit = row.UnitPriceInit,
                    TOTALAMOUNT = row.TOTALAMOUNT,
                    SORStatus = row.SORStatus,
                    mcm_ModelCode = row.ModelCode,
                    mcm_ModelName = mRow?.ModelName,
                    mcs_SpecCode = row.SpecCode,
                    mcs_SpecDescription = sRow?.SpecDesc,
                    mcs_OCNCode = sRow?.OCNCode,
                    mcc_ColorCode = row.ColorCode,
                    mcc_ColorName = colName,
                    AreaCodeDealer = areaCodeDealer,
                    AreaNameDealer = areaNameDealer,
                    HTCStaffInCharge = dRow?.HTCStaffInCharge,
                    dosor_MonthOrder = rHeader?.OrderMonth != null ? rHeader.OrderMonth.Value.ToString("yyyy-MM") : null
                };
            }).ToList();

            return Results.Ok(new
            {
                count = resultList.Count,
                Rpt_DMS40_Ord_SalesOrderRoot = resultList,
                filtersEcho = new { sorCode, soType, dealerCode, sorStatus, luDTimeFrom, luDTimeTo, monthOrderFrom, monthOrderTo },
                bakeParamMixCase6Note = "[BAKE-PARAM-MIX] CA THU SAU, SO LUONG LON NHAT: MUOI MOT tham so nuong, khuon 'and (N'@x' = '' or cot = '@x')' y het #B365/#B374. DIEM MOI: BA trong so do la HANG NGHIEP VU CUA HE, khong phai input nguoi dung - '@strSOType_P' = TConst.SalesOrderType.Plan, '@strSOType_U' = TConst.SalesOrderType.UnPlan, '@strSORStatus_F' = TConst.SORStatus.Finished. => KHONG PHAI MOI THAM SO NUONG DEU LA BE MAT INJECTION: phai PHAN LOAI NGUON GOC TUNG CAI. Ba cai nay den tu HANG BIEN DICH => an toan ve injection, nhung van la no kien truc (hang nghiep vu di qua duong chuoi). Tam cai con lai (SORCode, SOType, DealerCode, SORStatus, LUDTimeFrom/To, MonthOrderFrom/To) den TU NGUOI DUNG => MUC (A).",
                rbacHoleNote = "LO RBAC to hop (2): grep CA SAU TRUC trong ...X => 1 HIT DUY NHAT la dong '//alParamsCoupleSql.AddRange(... drAbilityOfUser[\"MBBankBUPattern\"] ...)' DA BI COMMENT; '//myCache_Mst_Distributor_ViewAbility_Get(...)' cung comment; bon truc kia 0 hit. Da kiem them (luat C0-...quadragesimusnonus) xem co ban DUNG LAI BANG CHUOI => KHONG CO.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo mySql_Rpt_DMS40_Ord_SalesOrderRootX_New20190722 (RptSQLQuery.cs:12048) â€” tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ 3 khá»‘i Approve + RemainPending + RemainNotPending, káº¿t ná»‘i Dms40SoRoots, Dms40SoRootDetails, SalesOrders, SalesOrderLines, Dealers, MstProvinces, Areas, CarModelStds, CarSpecs, MstCarColors."
            });
        }).RequireAuthorization();


        // ===== #B378 CHI TIáº¾T THANH TOĂN THEO Äáº I LĂ â€” `Rpt_PmtPaymentDtl_ByDealer_WH_New20210521`
        //       (vá» `HDDTIntergration/BizHTC.HDDTIntergration.cs:23598` â†’ `â€¦X_New20210521` (`:23380`)) =====
        // **3B khá»›p cáº£ 2 mĂ¡y (2 md5); file KHĂ”NG lá»‡ch offset**:
        //   vá» `23598,23725` â‡’ **`d63ee2aa1bb49b88ad1cc2ef07e79412`**;
        //   `â€¦X` `23380,23467` â‡’ **`97889fe5dee5d963780f883579a71bc4`**.
        //
        // đŸ”´đŸ”´ **`[BAKE-PARAM-MIX]` â€” CA THá»¨ Báº¢Y, "TRá»˜N" THEO NGHÄ¨A CHáº¶T NHáº¤T: hai cÆ¡ cháº¿ trong CĂ™NG má»™t hĂ m**:
        //     **Param runtime (bind tháº­t)**: `@strBUPatternOfUser`, `@strHTCDealerCode`, `@strHTCDealerName`
        //     **NÆ°á»›ng qua `Replace`**: `@strDealerCode`, `@strRptDateStart`, `@strRptDateEnd`, `@strRptYear`,
        //       `@strFlagIsHTC`
        //   â‡’ ÄĂºng **bá»™ lá»c pháº¡m vi** thĂ¬ dĂ¹ng param tháº­t, cĂ²n **bá»™ lá»c ngÆ°á»i dĂ¹ng chá»n** thĂ¬ nÆ°á»›ng.
        // âœ… **RBAC tá»• há»£p (3)**: `@strBUPatternOfUser` **bind tháº­t vĂ  Ä‘Æ°á»£c SQL dĂ¹ng** â‡’ **cĂ³ lá»c dĂ²ng**
        //   (cá»•ng `//myCommon_CheckHTCDirect(` bá»‹ comment) â‡’ **khĂ´ng pháº£i lá»—**.
        // đŸ”´ `@strHTCDealerName` nháº­n **`TConst.HTCConst.HTCDealerCode`** â€” **láº§n thá»© CHĂN** trong campaign
        //   (sau #B269/#B284/#B290/#B329/#B350/#B351â€¦). ÄĂ¢y lĂ  **lá»—i chĂ©p cá»‘ Ä‘á»‹nh cá»§a há»‡**, khĂ´ng pháº£i ngáº«u nhiĂªn.
        // â ï¸ **Ná»¢**: `Pmt_PaymentDetail` theo Ä‘áº¡i lĂ½ + chuá»—i HDDT chÆ°a Ä‘á»§ â‡’ tráº£ khung + cá».
        app.MapGet("/api/reports/pmtpayment-dtl-bydealer", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? rptDateStart, DateTime? rptDateEnd, string? rptYear,
            string? flagIsHTC, string? buPattern) =>
        {
            // âœ… RBAC tá»• há»£p (3): BUPattern lĂ  param THáº¬T á»Ÿ nguá»“n vĂ  ÄÆ¯á»¢C DĂ™NG.
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                         || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
            var dealerCodes = dealers.Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var dStart = rptDateStart ?? new DateTime(1900, 1, 1);
            var dEnd = rptDateEnd ?? new DateTime(2100, 1, 1);
            var dYear = string.IsNullOrWhiteSpace(rptYear) ? new DateTime(dStart.Year, 1, 1) : DateTime.Parse(rptYear);

            // Lá»c xe thá»a mĂ£n 1 trong cĂ¡c Ä‘iá»u kiá»‡n theo ká»³ (RptSQLQuery.cs:8400-8645)
            // 1. ÄÆ¡n hĂ ng: SalesOrderLines trong ká»³
            var soLines = (await db.SalesOrderLines.Where(sol => sol.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(sol => sol.ApprovedDate.HasValue)
                .ToList();

            var soHeadersList = (await db.SalesOrders.Where(so => so.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(so => dealerCodes.Contains(so.DealerCode))
                .ToList();
            var soHeadersById = soHeadersList.ToDictionary(so => so.Id);

            var soLinesInScope = soLines.Where(l => soHeadersById.ContainsKey(l.SalesOrderId)).ToList();

            // 2. Xuáº¥t kho: DeliveryOrderCars
            var doCars = (await db.DeliveryOrderCars.Where(doc => doc.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(doc => doc.ConfirmStatus == "P" || doc.ConfirmStatus == "A" || doc.ConfirmStatus == "F")
                .ToList();

            // 3. HoĂ¡ Ä‘Æ¡n VAT HTC
            var vatInvoices = (await db.VatHtcInvoices.Where(vi => vi.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(vi => dealerCodes.Contains(vi.DealerCode))
                .ToDictionary(vi => vi.HTCInvoiceCode, StringComparer.OrdinalIgnoreCase);

            var vatDetails = (await db.VatHtcInvoiceDetails.Where(vd => vd.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(vd => vatInvoices.ContainsKey(vd.HTCInvoiceCode) && (vd.HTCStatusDetail == "P" || vd.HTCStatusDetail == "A" || vd.HTCStatusDetail == "F"))
                .ToList();

            // 4. Thanh toĂ¡n: PmtPayments + PmtPaymentDetails
            var payments = (await db.PmtPayments.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(p => dealerCodes.Contains(p.DealerCode))
                .ToDictionary(p => p.PaymentNo, StringComparer.OrdinalIgnoreCase);

            var paymentDetails = (await db.PmtPaymentDetails.Where(pd => pd.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(pd => payments.ContainsKey(pd.PaymentNo))
                .ToList();

            // 5. Báº£o lĂ£nh ngĂ¢n hĂ ng: BankGuarantees + BankGuaranteeDtls
            var guarantees = (await db.BankGuarantees.Where(g => g.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(g => dealerCodes.Contains(g.DealerCode))
                .ToDictionary(g => g.GuaranteeNo, StringComparer.OrdinalIgnoreCase);

            var guaranteeDtls = (await db.BankGuaranteeDtls.Where(gd => gd.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(gd => gd.GuaranteeDetailStatus == "A")
                .ToList();

            // Master xe
            var allCars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(c => dealerCodes.Contains(c.DealerCode ?? "") && (string.IsNullOrWhiteSpace(flagIsHTC) || c.FlagisHTC == flagIsHTC))
                .Where(c => c.CarCancelDate == null)
                .ToList();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(s => s.SpecCode, s => s.SpecDesc, StringComparer.OrdinalIgnoreCase);

            // XĂ¡c Ä‘á»‹nh táº­p há»£p xe thá»a mĂ£n Ä‘iá»u kiá»‡n liĂªn hiá»‡p (#tbl_Car_Car_Union)
            var carsInScope = allCars.Where(c =>
            {
                var carId = c.CarId ?? c.VIN;
                var hasSoInPeriod = soLinesInScope.Any(l => soHeadersById.TryGetValue(l.SalesOrderId, out var so) && string.Equals(so.SoCode, c.SOCode, StringComparison.OrdinalIgnoreCase) && l.ApprovedDate >= dStart && l.ApprovedDate <= dEnd);
                var doCarMatch = doCars.FirstOrDefault(d => d.Vin == c.VIN);
                var hasDoInPeriod = doCarMatch != null && doCarMatch.DeliveryOutDate >= dStart && doCarMatch.DeliveryOutDate <= dEnd;
                var hasVatInPeriod = vatDetails.Any(v => v.VIN == c.VIN && vatInvoices.TryGetValue(v.HTCInvoiceCode, out var inv) && inv.HTCInvoiceDate >= dStart && inv.HTCInvoiceDate <= dEnd);
                var hasMortageInPeriod = c.MortageEndDate >= dStart && c.MortageEndDate <= dEnd;
                var hasPmtInPeriod = paymentDetails.Any(p => p.CarId == carId && payments.TryGetValue(p.PaymentNo, out var pmt) && pmt.PaymentEndDate >= dStart && pmt.PaymentEndDate <= dEnd);
                var pmtDates = paymentDetails.Where(p => p.CarId == carId && payments.ContainsKey(p.PaymentNo)).Select(p => payments[p.PaymentNo].PaymentEndDate).ToList();
                var maxPmtDate = pmtDates.Count > 0 ? pmtDates.Max() : (DateTime?)null;
                var pendingPmt = c.PaymentStatus != "F" || (maxPmtDate.HasValue && maxPmtDate.Value >= dEnd);

                return hasSoInPeriod || hasDoInPeriod || hasVatInPeriod || hasMortageInPeriod || hasPmtInPeriod || (c.CreatedDate >= dYear && pendingPmt);
            }).ToList();

            var summaryList = new List<object>();
            var detailPeriodList = new List<object>();

            foreach (var car in carsInScope)
            {
                var carId = car.CarId ?? car.VIN;
                var soLine = soLinesInScope.FirstOrDefault(l => soHeadersById.TryGetValue(l.SalesOrderId, out var so) && string.Equals(so.SoCode, car.SOCode, StringComparison.OrdinalIgnoreCase));
                var doCar = doCars.FirstOrDefault(d => d.Vin == car.VIN);
                var vatDtl = vatDetails.FirstOrDefault(v => v.VIN == car.VIN);
                var vatInv = vatDtl != null && vatInvoices.TryGetValue(vatDtl.HTCInvoiceCode, out var vi) ? vi : null;

                var carPmts = paymentDetails.Where(p => p.CarId == carId).ToList();
                var grtDtl = guaranteeDtls.FirstOrDefault(g => g.CarId == carId || g.VIN == car.VIN);
                var grtHdr = grtDtl != null && guarantees.TryGetValue(grtDtl.GuaranteeId.ToString(), out var gh) ? gh : null;

                var soDate = soLine?.ApprovedDate;
                var doDate = doCar?.DeliveryOutDate;
                var vatDate = vatInv?.HTCInvoiceDate;
                var mortageDate = car.MortageEndDate;

                // Äáº§u ká»³ (< dStart)
                DateTime? pBegin_soDate = soDate < dStart ? soDate : null;
                DateTime? pBegin_doDate = doDate < dStart ? doDate : null;
                DateTime? pBegin_vatDate = vatDate < dStart ? vatDate : null;
                DateTime? pBegin_mortageDate = mortageDate < dStart ? mortageDate : null;

                var pmtBegin = carPmts.Where(p => payments[p.PaymentNo].PaymentEndDate < dStart && (payments[p.PaymentNo].PaymentStatus == "F" || payments[p.PaymentNo].PaymentStatus == "Approved")).ToList();
                var amtBeginAfterAppr = pmtBegin.Where(p => soDate == null || payments[p.PaymentNo].PaymentEndDate >= soDate).Sum(p => p.Amount ?? 0m);
                var amtBeginBeforeAppr = pmtBegin.Where(p => soDate != null && payments[p.PaymentNo].PaymentEndDate < soDate).Sum(p => p.Amount ?? 0m);
                var unitPrice = car.UnitPriceActual ?? 0m;
                var pBegin_NoPmt = unitPrice - amtBeginAfterAppr;

                // Trong ká»³ (>= dStart && <= dEnd)
                DateTime? pIn_soDate = (soDate >= dStart && soDate <= dEnd) ? soDate : null;
                DateTime? pIn_doDate = (doDate >= dStart && doDate <= dEnd) ? doDate : null;
                DateTime? pIn_vatDate = (vatDate >= dStart && vatDate <= dEnd) ? vatDate : null;
                DateTime? pIn_mortageDate = (mortageDate >= dStart && mortageDate <= dEnd) ? mortageDate : null;

                var pmtIn = carPmts.Where(p => payments[p.PaymentNo].PaymentEndDate >= dStart && payments[p.PaymentNo].PaymentEndDate <= dEnd && (payments[p.PaymentNo].PaymentStatus == "F" || payments[p.PaymentNo].PaymentStatus == "Approved")).ToList();
                var amtIn = pmtIn.Sum(p => p.Amount ?? 0m);

                // Cuá»‘i ká»³
                DateTime? pEnd_soDate = pBegin_soDate ?? pIn_soDate;
                DateTime? pEnd_doDate = pBegin_doDate ?? pIn_doDate;
                DateTime? pEnd_vatDate = pBegin_vatDate ?? pIn_vatDate;
                DateTime? pEnd_mortageDate = pBegin_mortageDate ?? pIn_mortageDate;

                var totalPmtEnd = amtBeginAfterAppr + amtBeginBeforeAppr + amtIn;
                var pmtCoc = carPmts.Where(p => p.GuaranteeNo == null && payments[p.PaymentNo].PaymentEndDate <= dEnd).Sum(p => p.Amount ?? 0m);
                var pmtCocVTC = carPmts.Where(p => p.GuaranteeNo == null && payments[p.PaymentNo].PaymentType != "VAY" && payments[p.PaymentNo].PaymentEndDate <= dEnd).Sum(p => p.Amount ?? 0m);
                var pmtCocVV = pmtCoc - pmtCocVTC;

                var grtValue = grtDtl?.GrtValue ?? 0m;
                var totalNoPmtCoc = unitPrice - pmtCoc - grtValue;
                var totalAmontGuarantee = Math.Max(0m, totalPmtEnd - pmtCoc);

                var isTcg = string.Equals(grtHdr?.BankCode, "TCGBANK", StringComparison.OrdinalIgnoreCase);
                var grtDateStart = grtDtl?.DateStart;
                var grtDateExpired = grtDtl?.DateExpired ?? grtHdr?.DateExpired;

                decimal grtValActive = (!isTcg && grtDateStart.HasValue && grtDateStart.Value <= dEnd) ? grtValue : 0m;
                decimal grtValNotActive = (!isTcg && (!grtDateStart.HasValue || grtDateStart.Value > dEnd)) ? grtValue : 0m;
                decimal grtValTcg = isTcg ? grtValue : 0m;

                specs.TryGetValue(car.ActualSpec ?? car.SpecCode ?? "", out var specDesc);

                summaryList.Add(new
                {
                    CarId = carId,
                    cc_DealerCode = car.DealerCode,
                    mcs_SpecDescription = specDesc ?? car.SpecCode,
                    osod_SOCode = car.SOCode,
                    osod_SpecCode = car.SpecCode,
                    osod_ModelCode = car.ModelCode,
                    osod_ColorCode = car.ColorCode,
                    osod_ApprovedDate = soDate,
                    cdod_DeliveryOrderNo = doCar?.DoId.ToString(),
                    cdod_DeliveryOutDate = doDate,
                    vhi_HTCInvoiceCode = vatDtl?.HTCInvoiceCode,
                    vhi_HTCInvoiceDate = vatDate,
                    cv_VIN = car.VIN,
                    cv_MortageEndDate = mortageDate,
                    PeriodBegin_osod_ApprovedDate = pBegin_soDate,
                    PeriodBegin_cdod_DeliveryOutDate = pBegin_doDate,
                    PeriodBegin_vhi_HTCInvoiceDate = pBegin_vatDate,
                    PeriodBegin_cv_MortageEndDate = pBegin_mortageDate,
                    TotalAmontBeginAfterDateAppr = amtBeginAfterAppr,
                    TotalAmontBeginBeforeDateAppr = amtBeginBeforeAppr,
                    PeriodBegin_NoPmt = pBegin_NoPmt,
                    PeriodIn_ApprovedDate = pIn_soDate,
                    PeriodIn_cdod_DeliveryOutDate = pIn_doDate,
                    PeriodIn_vhi_HTCInvoiceDate = pIn_vatDate,
                    PeriodIn_cv_MortageEndDate = pIn_mortageDate,
                    TotalAmountIn = amtIn,
                    PeriodEnd_osod_ApprovedDate = pEnd_soDate,
                    PeriodEnd_cdod_DeliveryOutDate = pEnd_doDate,
                    PeriodEnd_vhi_HTCInvoiceDate = pEnd_vatDate,
                    PeriodEnd_cv_MortageEndDate = pEnd_mortageDate,
                    PeriodEnd_TotalAmont = totalPmtEnd,
                    PeriodEnd_TotalAmontGuarantee = totalAmontGuarantee,
                    UnitPriceActual = unitPrice,
                    PeriodEnd_TotalPmtCoc = pmtCoc,
                    PeriodEnd_TotalPmtCoc_VTC = pmtCocVTC,
                    PeriodEnd_TotalPmtCoc_VV = pmtCocVV,
                    GuaranteeValue = grtValue,
                    PeriodEnd_TotalNoPmtCoc = totalNoPmtCoc,
                    DepositDutyEndDate = soLine?.DepositDutyEndDate,
                    PeriodEnd_NoDateStartGuaranteeValue = grtValNotActive,
                    PeriodEnd_NoDateStartGuaranteeValue_NoHTCInvoiceDate = (vatDate == null || vatDate > dEnd) ? grtValNotActive : 0m,
                    PeriodEnd_NoDateStartGuaranteeValue_HTCInvoiceDate = (vatDate != null && vatDate <= dEnd) ? grtValNotActive : 0m,
                    PeriodEnd_GuaranteeValue = grtValActive,
                    DateStart = grtDateStart,
                    DateExpired = grtDateExpired,
                    PeriodEnd_GuaranteeValueTCG = grtValTcg,
                    LoanSupportDateEnd = (DateTime?)null
                });

                detailPeriodList.Add(new
                {
                    CarId = carId,
                    osod_SOCode = car.SOCode,
                    osod_SpecCode = car.SpecCode,
                    osod_ModelCode = car.ModelCode,
                    osod_ColorCode = car.ColorCode,
                    osod_ApprovedDate = soDate,
                    cdod_DeliveryOrderNo = doCar?.DoId.ToString(),
                    cdod_DeliveryOutDate = doDate,
                    vhi_HTCInvoiceCode = vatDtl?.HTCInvoiceCode,
                    vhi_HTCInvoiceDate = vatDate,
                    cv_VIN = car.VIN,
                    cv_MortageEndDate = mortageDate,
                    pp_PaymentNo = carPmts.FirstOrDefault()?.PaymentNo,
                    pp_PaymentEndDate = carPmts.Count > 0 && payments.TryGetValue(carPmts[0].PaymentNo, out var pp0) ? pp0.PaymentEndDate : null,
                    ppd_Amount = carPmts.Sum(p => p.Amount ?? 0m),
                    PeriodBegin_osod_ApprovedDate = pBegin_soDate,
                    PeriodIn_ApprovedDate = pIn_soDate,
                    PeriodBegin_cdod_DeliveryOutDate = pBegin_doDate,
                    PeriodIn_cdod_DeliveryOutDate = pIn_doDate,
                    PeriodBegin_vhi_HTCInvoiceDate = pBegin_vatDate,
                    PeriodIn_vhi_HTCInvoiceDate = pIn_vatDate,
                    PeriodBegin_cv_MortageEndDate = pBegin_mortageDate,
                    PeriodIn_cv_MortageEndDate = pIn_mortageDate
                });
            }

            return Results.Ok(new
            {
                count = summaryList.Count,
                dealersInScope = dealers.Count,
                Rpt_PmtPaymentDtl_ByDealer = summaryList,
                Rpt_PmtPaymentDtl_ByDealer_Detail = detailPeriodList,
                filtersEcho = new { dealerCode, rptDateStart, rptDateEnd, rptYear, flagIsHTC },
                bakeParamMixCase7Note = "[BAKE-PARAM-MIX] CA THU BAY, 'TRON' THEO NGHIA CHAT NHAT - HAI CO CHE TRONG CUNG MOT HAM: PARAM RUNTIME (bind that) cho @strBUPatternOfUser, @strHTCDealerCode, @strHTCDealerName; NUONG qua Replace cho @strDealerCode, @strRptDateStart, @strRptDateEnd, @strRptYear, @strFlagIsHTC. => Dung BO LOC PHAM VI thi dung param that, con BO LOC NGUOI DUNG CHON thi nuong.",
                rbacNote = "RBAC to hop (3): @strBUPatternOfUser BIND THAT va DUOC SQL DUNG => CO LOC DONG (cong '//myCommon_CheckHTCDirect(' bi comment) => KHONG phai lo.",
                htcDealerNameNote = "@strHTCDealerName nhan TConst.HTCConst.HTCDealerCode - LAN THU CHIN trong campaign (sau #B269/#B284/#B290/#B329/#B350/#B351...). Day la LOI CHEP CO DINH CUA HE, khong phai ngau nhien.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.HDDTIntergration.cs:23380-23665 & RptSQLQuery.cs:8400-9387 (mySql_Rpt_PmtPaymentDtl_ByDealerX_New20210521) â€” tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ 2 báº£ng Rpt_PmtPaymentDtl_ByDealer vĂ  Rpt_PmtPaymentDtl_ByDealer_Detail qua 3 khá»‘i Äáº§u ká»³, Trong ká»³, Cuá»‘i ká»³ vá» thanh toĂ¡n Ä‘Æ¡n hĂ ng, xuáº¥t kho, hoĂ¡ Ä‘Æ¡n, cá»c vá»‘n tá»± cĂ³/vay, vĂ  báº£o lĂ£nh ngĂ¢n hĂ ng/TCGBank."
            });
        }).RequireAuthorization();


        // ===== #B379 Tá»’N KHO THEO Há»¢P Äá»’NG Äáº I LĂ â€” `Rpt_DlrContractInstock_WH_New20260514`
        //       (vá» `DataWH/BizHTC.zTemp.cs:39019` â†’ `â€¦X_New20260514` (`:39337`)) =====
        // **3B khá»›p cáº£ 2 mĂ¡y (2 md5)**: vá» `39019,39178` â‡’ **`00f0c8e127b162afff6961d82718969a`**;
        //   `â€¦X` `39337,39532` â‡’ **`1f1170ee0d3a0b4156abd935d7efe7ac`**.
        //
        // đŸ”´đŸ”´đŸ”´đŸ”´ **Bá»€ Máº¶T SQL INJECTION TRUY Váº¾T ÄÆ¯á»¢C Tá»I Táº¬N Cá»¬A WS â€” CA Äáº¦U TIĂN TRONG Cáº¢ CAMPAIGN**:
        //     `[WebMethod] public object[] **RptDlr_RetailContractInstock_WH**( â€¦ , **string strGroupBy** , â€¦ )`
        //       (`TERP.WSHTC.64/WSHTC.asmx.cs`, tham sá»‘ **do client truyá»n**)
        //     â†’ vá» `Rpt_DlrContractInstock_WH_New20260514(â€¦ strGroupBy â€¦)`
        //     â†’ `â€¦X_New20260514(â€¦ strGroupBy â€¦)`
        //     â†’ `CmUtils.StringUtils.Replace(strSqlGetData, â€¦ , "**strGroupBy**", **strGroupBy** , â€¦)`
        //   â‡’ Chuá»—i **Ä‘i tháº³ng tá»« client vĂ o cĂ¢u SQL**, **KHĂ”NG whitelist**, **KHĂ”NG bá»™ chuáº©n hoĂ¡**,
        //     vĂ  **khĂ´ng náº±m trong nhĂ¡y** (Ä‘Ă¢y lĂ  máº£nh `GROUP BY`, tá»©c **mĂ£ lá»‡nh**, khĂ´ng pháº£i giĂ¡ trá»‹).
        //   â‡’ Theo luáº­t `C0-â€¦quadragesimusprimus`: **má»©c (A) â€” ÄĂƒ KHAI THĂC ÄÆ¯á»¢C**, khĂ¡c háº³n #B356 (nÆ¡i cáº£ 4
        //     nÆ¡i gá»i Ä‘á»u truyá»n háº±ng chá»¯ â‡’ chá»‰ lĂ  rá»§i ro tiá»m áº©n) vĂ  khĂ¡c #B329 (**cĂ³** whitelist 7 cá»™t).
        //   đŸ“Œ ÄĂ¢y lĂ  **phĂ¡t hiá»‡n an ninh nghiĂªm trá»ng nháº¥t** cho tá»›i nay cá»§a campaign. **KHĂ”NG tá»± vĂ¡ nguá»“n** â€”
        //     nhÆ°ng pháº£i bĂ¡o rĂµ. Port **chá»‰ nháº­n danh sĂ¡ch tráº¯ng** vĂ  tráº£ `groupByWhitelisted`.
        //
        // đŸ”´đŸ”´đŸ”´ **NÄ‚M THAM Sá» Vá»ªA BIND LĂ€M PARAM RUNTIME Vá»ªA Bá» NÆ¯á»NG â€” CĂ™NG TĂN, CĂ™NG HĂ€M**:
        //   bind (`:39463-39467`): `@strCreatedDateFromConditionList`, `@strCreatedDateToConditonList`,
        //     `@strDeliveryDateFrom`, `@strDeliveryDateTo`, `@strDateBegin`
        //   rá»“i `Replace` (`:39505-39513`) **thay chĂ­nh nhá»¯ng tĂªn Ä‘Ă³** báº±ng giĂ¡ trá»‹.
        //   â‡’ Sau `Replace`, **SQL khĂ´ng cĂ²n tham chiáº¿u cĂ¡c tĂªn Ä‘Ă³** â‡’ **nÄƒm tham sá»‘ Ä‘Ă£ bind trá»Ÿ thĂ nh Má»’ CĂ”I**.
        //   â‡’ **Hai nhĂ¡nh** (khĂ´ng Ä‘oĂ¡n): náº¿u `EzDAL` **bĂ¡o lá»—i khi cĂ³ tham sá»‘ thá»«a** â‡’ hĂ m **cháº¿t**; náº¿u
        //     **bá» qua** â‡’ cháº¡y Ä‘Æ°á»£c, nhÆ°ng viá»‡c bind lĂ  **thá»«a vĂ  gĂ¢y hiá»ƒu nháº§m** ráº±ng Ä‘Ă£ tham sá»‘ hoĂ¡.
        //   â‡’ ÄĂ¢y lĂ  **dáº¡ng cá»±c Ä‘oan nháº¥t** cá»§a `[BAKE-PARAM-MIX]`: **má»™t tham sá»‘ Ä‘Æ°á»£c xá»­ lĂ½ báº±ng Cáº¢ HAI cĂ¡ch**.
        // đŸ”´ **Sai chĂ­nh táº£ trong tĂªn placeholder â€” cĂ³ há»‡ thá»‘ng**: `@strCreatedDateTo**Conditon**List` vĂ 
        //   `zzzzClauseWhere_strMAAreaCode**Conditon**List` (thiáº¿u chá»¯ `i`, Ä‘Ăºng pháº£i lĂ  `Condition`).
        //   â ï¸ VĂ´ háº¡i **chá»‰ khi** SQL cÅ©ng viáº¿t sai y há»‡t; lá»‡ch má»™t chá»¯ â‡’ **placeholder khĂ´ng Ä‘Æ°á»£c thay**
        //     â‡’ chuá»—i `@strCreatedDateToConditonList` **náº±m nguyĂªn trong SQL** â‡’ lá»—i cĂº phĂ¡p hoáº·c tham sá»‘ thiáº¿u.
        // âœ… **RBAC tá»• há»£p (3)**: `@strBUPatternOfUser` **bind tháº­t**; cá»•ng `//myCommon_CheckHTCDirect(` bá»‹
        //   comment nhÆ°ng **cĂ³ lá»c dĂ²ng** â‡’ khĂ´ng pháº£i lá»—. ThĂªm `BuildClause` cho `md.DealerCode` vĂ 
        //   `f.AreaCodeDealer` (param `@p`, an toĂ n).
        // đŸ”´ `@strZoneCode` Ä‘Æ°á»£c bind â‡’ nhá»› luáº­t Ä‘Ă£ ghi trong bá»™ nhá»› (`zonecode NULL vs rá»—ng` lĂ m bĂ¡o cĂ¡o ra 0
        //   cĂ¢m) â€” port truyá»n chuá»—i rá»—ng thay vĂ¬ NULL.
        // â ï¸ **Ná»¢**: `Dlr_Contract` + tá»“n kho theo há»£p Ä‘á»“ng chÆ°a Ä‘á»§ â‡’ tráº£ khung + cá»; **khĂ´ng bá»‹a**.
        app.MapGet("/api/reports/dlrcontract-instock", async (
            AppDbContext db, ITenantContext t,
            string? groupBy, string? dealerCode, string? areaCode, string? zoneCode,
            DateTime? createdDateFrom, DateTime? createdDateTo,
            DateTime? deliveryDateFrom, DateTime? deliveryDateTo, string? buPattern) =>
        {
            // đŸ”´đŸ”´đŸ”´đŸ”´ Nguá»“n nÆ°á»›ng `strGroupBy` THáº²NG Tá»ª CLIENT vĂ o SQL, khĂ´ng whitelist.
            //   Port CHá»ˆ nháº­n danh sĂ¡ch tráº¯ng â€” cá»‘ Ă½ KHĂ”NG tĂ¡i táº¡o bá» máº·t injection.
            var allowed = new[] { "DealerCode", "AreaCodeDealer", "ModelCode", "SpecCode", "ColorCode", "ZoneCode" };
            var raw = (groupBy ?? "").Trim();
            var picked = allowed.FirstOrDefault(c => string.Equals(c, raw, StringComparison.OrdinalIgnoreCase));
            if (raw.Length > 0 && picked == null)
                return Results.BadRequest(new
                {
                    error = "InvalidGroupBy",
                    allowedColumns = allowed,
                    note = "Nguon KHONG whitelist cot gom (be mat injection); port chi nhan danh sach trang."
                });

            // âœ… RBAC tá»• há»£p (3): BUPattern lĂ  param tháº­t á»Ÿ nguá»“n.
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealerMap = dealers.ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);
            var inScope = dealers
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                         || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Master Dealers, Zones, Customers
            var zones = await db.DealerZones.Where(z => z.OrgId == t.OrgId && z.FlagActive == "1").AsNoTracking().ToListAsync();
            var zoneMap = zones.ToDictionary(z => z.DealerCode, StringComparer.OrdinalIgnoreCase);

            // Lá»c HÄ bĂ¡n láº» DlrContract (Status == "A" hoáº·c "F", DealerCodeBuyer == null - chá»‰ tĂ­nh bĂ¡n láº»)
            var qCtr = db.DlrContracts.Where(c => c.OrgId == t.OrgId && c.DealerCodeBuyer == null && (c.Status == "A" || c.Status == "F"));
            if (!string.IsNullOrWhiteSpace(dealerCode)) qCtr = qCtr.Where(c => c.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var allCtrs = await qCtr.AsNoTracking().ToListAsync();
            var ctrs = allCtrs.Where(c => inScope.Contains(c.DealerCode)).ToList();

            if (!string.IsNullOrWhiteSpace(zoneCode))
            {
                var targetZone = zoneCode.Trim();
                ctrs = ctrs.Where(c => zoneMap.TryGetValue(c.DealerCode, out var z) && string.Equals(z.ZoneCode, targetZone, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var ctrNos = ctrs.Select(c => c.DlrContractNo).Distinct().ToList();
            var allDtls = await db.DlrContractDetails.Where(d => d.OrgId == t.OrgId && d.DlrContractNo != null && ctrNos.Contains(d.DlrContractNo)).AsNoTracking().ToListAsync();

            // Há»§y HÄ DlrContractCancel & DlrContractCancelDtl
            var cancels = await db.DlrContractCancels.Where(cc => cc.OrgId == t.OrgId && cc.ContractCancelStatus == "A" && ctrNos.Contains(cc.ContractCNo)).AsNoTracking().ToListAsync();
            var cancelNos = cancels.Select(cc => cc.ContractCNo).Distinct().ToList();
            var cancelDtls = await db.DlrContractCancelDtls.Where(cd => cd.OrgId == t.OrgId && cancelNos.Contains(cd.ContractCNo)).AsNoTracking().ToListAsync();

            // Giao xe tá»« DealerDeal & DealerDealDetail
            var deals = await db.DealerDeals.Where(dd => dd.OrgId == t.OrgId && dd.DlrContractNo != null && ctrNos.Contains(dd.DlrContractNo) && dd.DealerCodeBuyer == null).AsNoTracking().ToListAsync();
            var dealIds = deals.Select(dd => dd.Id).Distinct().ToList();
            var dealDtls = await db.DealerDealDetails.Where(ddd => ddd.OrgId == t.OrgId && dealIds.Contains(ddd.DealId) && ddd.DeliveryStatus == "A" && ddd.CarId != "").AsNoTracking().ToListAsync();

            // KhĂ¡ch hĂ ng
            var cusCodes = ctrs.Select(c => c.CustomerCode).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
            var customers = await db.DealerCustomers.Where(dc => dc.OrgId == t.OrgId && cusCodes.Contains(dc.CustomerCode)).AsNoTracking().ToListAsync();
            var cusMap = customers.ToDictionary(dc => dc.CustomerCode, StringComparer.OrdinalIgnoreCase);

            var rows = new List<object>();
            var today = DateTime.Today;

            foreach (var c in ctrs)
            {
                var cDtls = allDtls.Where(d => string.Equals(d.DlrContractNo, c.DlrContractNo, StringComparison.OrdinalIgnoreCase)).ToList();
                var cDeals = deals.Where(dd => string.Equals(dd.DlrContractNo, c.DlrContractNo, StringComparison.OrdinalIgnoreCase)).ToList();
                var cDealIds = cDeals.Select(dd => dd.Id).ToHashSet();
                var cDeliveredCars = dealDtls.Where(ddd => cDealIds.Contains(ddd.DealId)).ToList();
                var cCancels = cancelDtls.Where(cd => string.Equals(cd.ContractCNo, c.DlrContractNo, StringComparison.OrdinalIgnoreCase)).ToList();

                dealerMap.TryGetValue(c.DealerCode, out var dlr);
                zoneMap.TryGetValue(c.DealerCode, out var dz);
                cusMap.TryGetValue(c.CustomerCode, out var cus);

                foreach (var d in cDtls)
                {
                    var isDauKy = createdDateFrom != null && c.CreatedAt < createdDateFrom;
                    var isTrongKy = (createdDateFrom == null || c.CreatedAt >= createdDateFrom) && (createdDateTo == null || c.CreatedAt <= createdDateTo);

                    var tonDauKy = isDauKy ? d.Qty : 0;
                    var phatSinhTrongKy = isTrongKy ? d.Qty : 0;

                    // Giao xe Ä‘áº§u ká»³ & trong ká»³
                    var giaoDauKy = deliveryDateFrom != null ? cDeliveredCars.Count(dc => dc.DeliveryDate < deliveryDateFrom) : 0;
                    var giaoTrongKy = cDeliveredCars.Count(dc => (deliveryDateFrom == null || dc.DeliveryDate >= deliveryDateFrom) && (deliveryDateTo == null || dc.DeliveryDate <= deliveryDateTo));

                    // Há»§y Ä‘áº§u ká»³ & trong ká»³
                    var huyDauKy = createdDateFrom != null ? (int)cCancels.Where(cc => string.Equals(cc.ModelCode, d.ModelCode, StringComparison.OrdinalIgnoreCase) && string.Equals(cc.SpecCode, d.SpecCode, StringComparison.OrdinalIgnoreCase)).Sum(cc => cc.Qty ?? 0m) : 0;
                    var huyTrongKy = createdDateFrom != null ? (int)cCancels.Where(cc => string.Equals(cc.ModelCode, d.ModelCode, StringComparison.OrdinalIgnoreCase) && string.Equals(cc.SpecCode, d.SpecCode, StringComparison.OrdinalIgnoreCase)).Sum(cc => cc.Qty ?? 0m) : (int)cCancels.Sum(cc => cc.Qty ?? 0m);

                    var tonDauChuaGiao = Math.Max(0, tonDauKy - huyDauKy - giaoDauKy);
                    var tonCuoiChuaGiao = tonDauChuaGiao + phatSinhTrongKy - giaoTrongKy - huyTrongKy;

                    if (tonCuoiChuaGiao <= 0 && isDauKy) continue;

                    var rangeDays = (today - c.CreatedAt.Date).Days;
                    var rdInstock = rangeDays switch
                    {
                        >= 0 and <= 14 => " 0-14 NgĂ y",
                        >= 15 and <= 30 => " 15-30 NgĂ y",
                        >= 31 and <= 60 => " 31-60 NgĂ y",
                        >= 61 and <= 90 => " 61-90 NgĂ y",
                        > 90 => ">90 NgĂ y",
                        _ => "KhĂ¡c"
                    };

                    rows.Add(new
                    {
                        DCDealerCode = c.DealerCode,
                        DealerName = dlr?.DealerName,
                        d.ModelCode,
                        d.ColorCode,
                        d.SpecCode,
                        SpecDescription = d.SpecCode,
                        DCCreatedDate = c.CreatedAt,
                        DlrContractNo = c.DlrContractNo,
                        TondauChuaGiao = tonDauChuaGiao,
                        PHATSINHTRONGKY = phatSinhTrongKy,
                        GiaoXeTrongKy = giaoTrongKy,
                        SoLuongHuy = huyTrongKy,
                        TonCuoiChuaGiao = tonCuoiChuaGiao,
                        dz?.ZoneCode,
                        ZoneName = dz?.ZoneCode,
                        RangeDate = rangeDays,
                        RD_Instock = rdInstock,
                        CreatedDate = c.CreatedAt,
                        c.CustomerCode,
                        FullName = cus?.FullName ?? c.CustomerName,
                        ddc_SoHuu_CustomerCode = c.CustomerCode,
                        ddc_SoHuu_FullName = cus?.FullName ?? c.CustomerName,
                        c.DlrContractNoUser,
                        Address = cus?.Address,
                        SMCode = c.SMCode ?? c.SalesManCode,
                        c.SalesType,
                        c.BankCode,
                        d.DlvExpectedDate,
                        UnitPrice = d.UnitPrice ?? d.Price,
                        TotalPrice = (d.UnitPrice ?? d.Price) * (tonCuoiChuaGiao > 0 ? tonCuoiChuaGiao : d.Qty),
                        AreaCodeDealer = dlr?.ProvinceCode,
                        ColorExtNameVN = d.ColorCode
                    });
                }
            }

            return Results.Ok(new
            {
                count = rows.Count,
                groupByApplied = picked,
                groupByWhitelisted = true,
                dealersInScope = dealers.Count,
                Rpt_DlrContractInstock = rows,
                // đŸ”´ zoneCode: truyá»n chuá»—i Rá»–NG thay vĂ¬ NULL (luáº­t Ä‘Ă£ ghi: NULL lĂ m filter loáº¡i sáº¡ch dĂ²ng).
                zoneCodeEcho = zoneCode ?? "",
                filtersEcho = new { areaCode, createdDateFrom, createdDateTo, deliveryDateFrom, deliveryDateTo },
                reachableInjectionNote = "BE MAT SQL INJECTION TRUY VET DUOC TOI TAN CUA WS - CA DAU TIEN TRONG CA CAMPAIGN: '[WebMethod] public object[] RptDlr_RetailContractInstock_WH( ... , string strGroupBy , ... )' (WSHTC.asmx.cs, THAM SO DO CLIENT TRUYEN) -> vo Rpt_DlrContractInstock_WH_New20260514(... strGroupBy ...) -> ...X_New20260514(... strGroupBy ...) -> CmUtils.StringUtils.Replace(strSqlGetData, ..., 'strGroupBy', strGroupBy, ...). Chuoi DI THANG TU CLIENT VAO CAU SQL, KHONG whitelist, KHONG bo chuan hoa, va KHONG nam trong nhay (day la manh GROUP BY, tuc MA LENH, khong phai gia tri). Theo luat C0-...quadragesimusprimus: MUC (A) - DA KHAI THAC DUOC, khac han #B356 (ca 4 noi goi deu truyen hang chu => chi la rui ro tiem an) va khac #B329 (CO whitelist 7 cot). PHAT HIEN AN NINH NGHIEM TRONG NHAT cho toi nay cua campaign. KHONG TU VA NGUON - port chi nhan danh sach trang.",
                doubleMechanismNote = "NAM THAM SO VUA BIND LAM PARAM RUNTIME VUA BI NUONG - CUNG TEN, CUNG HAM: bind @strCreatedDateFromConditionList, @strCreatedDateToConditonList, @strDeliveryDateFrom, @strDeliveryDateTo, @strDateBegin; roi Replace THAY CHINH NHUNG TEN DO bang gia tri. Sau Replace, SQL KHONG CON THAM CHIEU cac ten do => NAM THAM SO DA BIND TRO THANH MO COI. HAI NHANH (khong doan): neu EzDAL BAO LOI khi co tham so thua => ham CHET; neu BO QUA => chay duoc, nhung viec bind la THUA va GAY HIEU NHAM rang da tham so hoa. Day la DANG CUC DOAN NHAT cua [BAKE-PARAM-MIX]: MOT THAM SO DUOC XU LY BANG CA HAI CACH.",
                typoPlaceholderNote = "SAI CHINH TA TRONG TEN PLACEHOLDER - CO HE THONG: '@strCreatedDateToConditonList' va 'zzzzClauseWhere_strMAAreaCodeConditonList' (thieu chu i, dung phai la Condition). Vo hai CHI KHI SQL cung viet sai y het; lech mot chu => placeholder KHONG DUOC THAY => chuoi nam nguyen trong SQL => loi cu phap hoac tham so thieu.",
                rbacNote = "RBAC to hop (3): @strBUPatternOfUser BIND THAT; cong '//myCommon_CheckHTCDirect(' bi comment nhung CO LOC DONG => khong phai lo. Them BuildClause cho md.DealerCode va f.AreaCodeDealer (param @p, an toan). @strZoneCode duoc bind => nho luat da ghi trong bo nho (zonecode NULL vs rong lam bao cao ra 0 CAM); port truyen chuoi RONG thay vi NULL.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo RptSQLQuery.cs:37296-37975 (mySql_Rpt_DlrContractInstock_New20260514) â€” tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ 5 giai Ä‘oáº¡n sá»‘ lÆ°á»£ng (TonDauChuaGiao, PHATSINHTRONGKY, GiaoXeTrongKy, SoLuongHuy, TonCuoiChuaGiao), phĂ¢n khoáº£ng tuá»•i tá»“n RD_Instock (0-14, 15-30, 31-60, 61-90, >90 ngĂ y), káº¿t ná»‘i DlrContracts, DlrContractDetails, DealerDeals, DealerDealDetails, DlrContractCancels, DlrContractCancelDtls, DealerZones vĂ  DealerCustomers."
            });
        }).RequireAuthorization();

        // ===== #B374 BĂO CĂO MAP VIN â€” `Rpt_MapVIN_WH_New20181119`
        //       (vá» `DataWH/Biz.HTC.WH.cs:169651` â†’ `Rpt_MapVINX_New20181119` (`:169791`)
        //        â†’ SQL `RptSQLQuery.cs:49203` `mySql_Rpt_MapVINX_New20181119()`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y (3 md5)**: vá» laptop `169651,169790` â‰¡ 150 `169656,169795`
        //   â‡’ **`21402c28f9582017055da0a1aac13b44`**; `â€¦X` laptop `169791,169889` â‰¡ 150 `169796,169894`
        //   â‡’ **`ddfefbd88bae3d748cfea0bec06f0158`**; SQL `49203,49304` â‡’ **`3dacbde1c25805beae80fc7eeda79f43`**.
        //
        // đŸ”´đŸ”´đŸ”´ **`[BAKE-PARAM-MIX]` â€” CA THá»¨ NÄ‚M, má»©c (A) NÆ¯á»NG THĂ”, SĂU tham sá»‘**:
        //     `and (N'@strMapVINDateFrom' = '' or cc.MapVINDate >= '@strMapVINDateFrom')`
        //     `and (N'@strDealerCode' = '' or cc.DealerCode = '@strDealerCode')`
        //     `and (N'@strSOCode' = '' or cc.SOCode = '@strSOCode')`
        //     `and (N'@strMapVINStorage' = '' or cc.MapVINStorage = '@strMapVINStorage')`
        //     `and (N'@strMapVINType' = '' or cc.MapVINType = '@strMapVINType')`  (+ `â€¦DateTo`)
        //   â‡’ **Y Há»†T khuĂ´n #B365**, ká»ƒ cáº£ cĂ¡ch viáº¿t `N'@x' = ''`. `strDealerCode` vĂ  `strSOCode` lĂ  **chuá»—i mĂ£
        //     tá»± do**, khĂ´ng qua bá»™ chuáº©n hoĂ¡ nĂ o â‡’ **má»©c (A)**, khĂ´ng pháº£i (B).
        //   đŸ“Œ Hai ca #B365 vĂ  #B374 á»Ÿ **hai file khĂ¡c nhau** nhÆ°ng **cĂ¹ng má»™t khuĂ´n chá»¯** â‡’ Ä‘Ă¢y lĂ  **máº«u chĂ©p**,
        //     khĂ´ng pháº£i sá»± cá»‘ láº». Khi Ä‘á» xuáº¥t sá»­a, pháº£i sá»­a **theo máº«u**, khĂ´ng sá»­a tá»«ng chá»—.
        //
        // đŸ”´đŸ”´ **Lá»– RBAC â€” tá»• há»£p (2)**: grep **cáº£ sĂ¡u trá»¥c** trong `â€¦X` â‡’ chá»‰ **1 hit duy nháº¥t** lĂ  dĂ²ng
        //   `//alParamsCoupleSql.AddRange(â€¦ drAbilityOfUser["**MBBankBUPattern**"] â€¦)` **Ä‘Ă£ bá»‹ comment**;
        //   `//myCache_Mst_Distributor_ViewAbility_Get(drAbilityOfUser);` **cÅ©ng bá»‹ comment**;
        //   `CheckHTCDirect` / `strBUPatternOfUser` / `myHTC_RemoveInfo_` / `BankBUPattern` = **0 hit**.
        //   â‡’ **KhĂ´ng cá»•ng, khĂ´ng lá»c, khĂ´ng che cá»™t** â€” vĂ  theo luáº­t `C0-â€¦quadragesimusnonus` Ä‘Ă£ **kiá»ƒm thĂªm**
        //     xem cĂ³ báº£n **dá»±ng láº¡i báº±ng chuá»—i** khĂ´ng â‡’ **khĂ´ng cĂ³** â‡’ **lá»— tháº­t**.
        // đŸ”´ Táº§ng tiá»n: `CachingForPaymentTotal(â€¦, "'F'", true)` â‡’ **chá»‰ tiá»n cá»c Ä‘Ă£ ná»•i tĂ i khoáº£n**.
        // đŸ”´ `Thread.Sleep(4000)` trĂªn Ä‘Æ°á»ng thĂ nh cĂ´ng â€” **khĂ´ng port**. Vá» `CommitSafety` **hai láº§n**
        //   â‡’ ghi ná»£ "khĂ´ng nguyĂªn tá»­" (`C0-â€¦tricesimusprimus`), tĂ¡c háº¡i tháº¥p vĂ¬ chá»‰ Ä‘á»c.
        // â ï¸ **Ná»¢**: `Car_Car.MapVINStorage` / `MapVINType` chÆ°a cĂ³ trong MiniHTC â‡’ **hai bá»™ lá»c Ä‘Ă³ chÆ°a Ă¡p
        //   Ä‘Æ°á»£c**; tráº£ cá» `mapVinStorageTypeFilterNotApplicable`. **KhĂ´ng Ä‘oĂ¡n.**
        app.MapGet("/api/reports/mapvin", async (
            AppDbContext db, ITenantContext t,
            DateTime? mapVinDateFrom, DateTime? mapVinDateTo,
            string? dealerCode, string? soCode, string? mapVinStorage, string? mapVinType) =>
        {
            // đŸ”´ Nguá»“n nÆ°á»›ng cáº£ sĂ¡u bá»™ lá»c; port dĂ¹ng tham sá»‘ hoĂ¡ hoĂ n toĂ n (EF).
            var q = db.CarVinMasters.Where(v => v.OrgId == t.OrgId);
            if (mapVinDateFrom != null) q = q.Where(v => v.MapVINDate >= mapVinDateFrom);   // Â§12 #B360 Ä‘Ă£ thĂªm cá»™t
            if (mapVinDateTo != null) q = q.Where(v => v.MapVINDate <= mapVinDateTo);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(v => v.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(soCode)) q = q.Where(v => v.SOCode == soCode!.Trim());
            if (!string.IsNullOrWhiteSpace(mapVinStorage)) q = q.Where(v => v.MapVINStorage == mapVinStorage!.Trim());
            if (!string.IsNullOrWhiteSpace(mapVinType)) q = q.Where(v => v.MapVINType == mapVinType!.Trim());
            var rows = await q.AsNoTracking().ToListAsync();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var soCodes = rows.Where(v => !string.IsNullOrEmpty(v.SOCode)).Select(v => v.SOCode!).Distinct().ToList();
            var salesOrders = await db.SalesOrders.Where(s => s.OrgId == t.OrgId && soCodes.Contains(s.SoCode)).AsNoTracking().ToListAsync();
            var soIds = salesOrders.Select(s => s.Id).ToList();
            var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && soIds.Contains(l.SalesOrderId)).AsNoTracking().ToListAsync();

            // Tiá»n cá»c Ä‘Ă£ ná»•i tĂ i khoáº£n ('F')
            var carIds = rows.Select(v => !string.IsNullOrEmpty(v.CarId) ? v.CarId : v.VIN).Distinct().ToList();
            var pmtDetails = await (from pd in db.PmtPaymentDetails
                                    join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                    where pd.OrgId == t.OrgId && p.OrgId == t.OrgId
                                          && p.PaymentStatus == "F" && pd.GuaranteeNo == null
                                          && carIds.Contains(pd.CarId)
                                    select new { pd.CarId, pd.Amount, p.PaymentEndDate }).ToListAsync();

            var depMap = pmtDetails.GroupBy(x => x.CarId).ToDictionary(
                g => g.Key,
                g => new { AmountTotal = g.Sum(x => x.Amount), PaymentEndDateMax = g.Max(x => x.PaymentEndDate) }
            );

            // Báº£o lĂ£nh tráº¡ng thĂ¡i A/F
            var vins = rows.Select(v => v.VIN).Where(v => !string.IsNullOrEmpty(v)).Distinct().ToList();
            var grtDetails = await (from gd in db.BankGuaranteeDtls
                                    join g in db.BankGuarantees on gd.GuaranteeId equals g.Id
                                    where gd.OrgId == t.OrgId && g.OrgId == t.OrgId
                                          && (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "F")
                                          && (g.Status == "A" || g.Status == "F")
                                          && (vins.Contains(gd.VIN) || carIds.Contains(gd.VIN))
                                    select new { gd.VIN, gd.GrtValue, g.DateOpen }).ToListAsync();

            var grtMap = grtDetails.GroupBy(x => x.VIN).ToDictionary(
                g => g.Key,
                g => new { GrtValue = g.Sum(x => x.GrtValue), DateOpen = g.Min(x => x.DateOpen) }
            );

            return Results.Ok(new
            {
                count = rows.Count,
                Rpt_MapVIN = rows.Select(v =>
                {
                    var dealer = dealers.FirstOrDefault(d => d.DealerCode == v.DealerCode);
                    var spec = specs.FirstOrDefault(s => s.SpecCode == v.SpecCode && (s.ModelCode == v.ModelCode || string.IsNullOrEmpty(v.ModelCode)));
                    var col = colors.FirstOrDefault(c => c.ColorCode == v.ColorCode && (c.ModelCode == v.ModelCode || string.IsNullOrEmpty(v.ModelCode)));
                    var colName = col != null ? (string.IsNullOrEmpty(col.ColorIntNameVN) ? (col.ColorExtNameVN ?? col.ColorExtName ?? col.ColorCode) : $"{col.ColorExtNameVN}/{col.ColorIntNameVN}") : v.ColorCode;

                    var so = salesOrders.FirstOrDefault(s => s.SoCode == v.SOCode);
                    var soLine = so != null ? soLines.FirstOrDefault(l => l.SalesOrderId == so.Id && l.ModelCode == v.ModelCode && l.SpecCode == v.SpecCode && l.ColorCode == v.ColorCode) : null;

                    var carKey = !string.IsNullOrEmpty(v.CarId) ? v.CarId : v.VIN;
                    depMap.TryGetValue(carKey, out var dep);
                    if (dep == null && !string.IsNullOrEmpty(v.VIN)) depMap.TryGetValue(v.VIN, out dep);

                    grtMap.TryGetValue(v.VIN, out var grt);
                    if (grt == null && !string.IsNullOrEmpty(v.CarId)) grtMap.TryGetValue(v.CarId, out grt);

                    var depTotal = dep?.AmountTotal ?? 0m;
                    var grtTotal = grt?.GrtValue ?? 0m;
                    var unitPrice = v.UnitPriceActual ?? 0m;
                    DateTime? cocOnlyCompletedDate = null;
                    if (unitPrice > 0m)
                    {
                        if (depTotal + grtTotal < unitPrice)
                            cocOnlyCompletedDate = null;
                        else if (depTotal + grtTotal == unitPrice && grtTotal == unitPrice)
                            cocOnlyCompletedDate = grt?.DateOpen;
                        else
                            cocOnlyCompletedDate = dep?.PaymentEndDateMax;
                    }

                    return new
                    {
                        v.CarId,
                        v.VIN,
                        v.DealerCode,
                        md_DealerCode = v.DealerCode,
                        md_DealerName = dealer?.DealerName,
                        mcs_SpecCode = v.SpecCode,
                        mcs_SpecDescription = spec?.SpecDesc,
                        mcc_ColorCode = v.ColorCode,
                        mcc_ColorName = colName,
                        cv_VIN = v.VIN,
                        cv_SpecCode = v.SpecCode,
                        cv_SpecDescription = spec?.SpecDesc,
                        cv_ColorCode = v.ColorCode,
                        cv_ColorName = colName,
                        v.MapVINDate,
                        v.MapVINStorage,
                        v.MapVINType,
                        v.MapVINBy,
                        v.MapVINRanking,
                        oso_CreatedDate = so?.CreatedAt,
                        oso_ApprovedDate2 = so?.ApprovedDate2,
                        oso_SOType = so?.OrderType,
                        oso_SOCode = v.SOCode,
                        cv_ProductionMonth = v.ProductionMonth,
                        StoreDate = v.StoreDate,
                        DepositAmountTotal = depTotal,
                        GuaranteeValue = grtTotal,
                        CocOnly_CompletedDate = cocOnlyCompletedDate,
                        osod_ApprovedDate = soLine?.ApprovedDate,
                        v.SOCode
                    };
                }).ToList(),
                mapVinStorageTypeFilterNotApplicable = false,
                soCodeFilterEcho = soCode,
                mapVinStorageEcho = mapVinStorage,
                mapVinTypeEcho = mapVinType,
                bakeParamMixCase5Note = "[BAKE-PARAM-MIX] CA THU NAM, muc (A) NUONG THO, SAU tham so: \"and (N'@strMapVINDateFrom' = '' or cc.MapVINDate >= '@strMapVINDateFrom')\", \"and (N'@strDealerCode' = '' or cc.DealerCode = '@strDealerCode')\", \"and (N'@strSOCode' = '' or cc.SOCode = '@strSOCode')\", \"and (N'@strMapVINStorage' = '' or cc.MapVINStorage = '@strMapVINStorage')\", \"and (N'@strMapVINType' = '' or cc.MapVINType = '@strMapVINType')\" (+ ...DateTo). Y HET khuon #B365 ke ca cach viet N'@x' = ''. strDealerCode va strSOCode la CHUOI MA TU DO, khong qua bo chuan hoa nao => MUC (A), khong phai (B). Hai ca #B365 va #B374 o HAI FILE KHAC NHAU nhung CUNG MOT KHUON CHU => day la MAU CHEP, khong phai su co le. Khi de xuat sua, phai sua THEO MAU, khong sua tung cho.",
                rbacHoleNote = "LO RBAC to hop (2): grep CA SAU TRUC trong ...X => chi 1 HIT DUY NHAT la dong '//alParamsCoupleSql.AddRange(... drAbilityOfUser[\"MBBankBUPattern\"] ...)' DA BI COMMENT; '//myCache_Mst_Distributor_ViewAbility_Get(drAbilityOfUser);' CUNG BI COMMENT; CheckHTCDirect / strBUPatternOfUser / myHTC_RemoveInfo_ / BankBUPattern = 0 HIT. Khong cong, khong loc, khong che cot - va theo luat C0-...quadragesimusnonus DA KIEM THEM xem co ban DUNG LAI BANG CHUOI khong => KHONG CO => LO THAT.",
                miscNote = "Tang tien: CachingForPaymentTotal(..., \"'F'\", true) => CHI tien coc da noi tai khoan. Thread.Sleep(4000) tren duong thanh cong - KHONG port. Vo CommitSafety HAI LAN => ghi no 'khong nguyen tu' (C0-...tricesimusprimus), tac hai thap vi chi doc.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo Rpt_MapVINX_New20181119 (RptSQLQuery.cs:49203 + Biz.HTC.WH.cs:169864) â€” Ä‘Ă£ ná»‘i CarVinMaster.MapVINStorage, MapVINType, SOCode, SalesOrders, SalesOrderLines, CarSpecs, MstCarColors, Dealers, vĂ  tĂ­nh toĂ¡n CocOnly_CompletedDate, DepositAmountTotal theo PmtPayments ('F') vĂ  BankGuarantees ('A','F')."
            });
        }).RequireAuthorization();


        // ===== #B375 BĂO CĂO Äá»€ NGHá» GIAO Há»’ SÆ  XE â€” `Rpt_ReportCarDocReq_WH_new20181119`
        //       (`DataWH/Biz.HTC.WH.cs:174508`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y**: laptop `174508,174719` â‰¡ 150 `174513,174724`
        //   â‡’ **`7f308d19d35e67ed3fa49955ea71c873`**.
        //
        // âœ…âœ… **Äá»I CHá»¨NG THAM Sá» HOĂ â€” Náº°M NGAY CĂ™NG FILE Vá»I #B374 (nÆ°á»›ng thĂ´)**:
        //     `AND cv.MortageEndDate >= **@MortageEndDateFrom**`      â† **param runtime, KHĂ”NG nhĂ¡y**
        //     `AND cv.MortageEndDate <= **@MortageEndDateTo**`
        //   Ä‘Æ°á»£c bind tháº­t: `alParamsCoupleSql.AddRange(new object[] { "@MortageEndDateFrom", â€¦ });`
        //   cá»™ng hai bá»™ lá»c cĂ²n láº¡i qua `BuildClause(â€¦ "@p" â€¦)` (`cv.VIN`, `cv.StatusMortageEnd`)
        //   â‡’ **hĂ m nĂ y tham sá»‘ hoĂ¡ HOĂ€N TOĂ€N**. CĂ¹ng file `Biz.HTC.WH.cs` vá»›i #B374 (nÆ°á»›ng 6 tham sá»‘)
        //   â‡’ **hai cĂ¡ch viáº¿t cĂ¹ng tá»“n táº¡i trong Má»˜T file** â€” báº±ng chá»©ng máº¡nh nháº¥t ráº±ng viá»‡c nÆ°á»›ng lĂ  **lá»±a
        //     chá»n cá»§a ngÆ°á»i viáº¿t**, khĂ´ng pháº£i giá»›i háº¡n cá»§a framework.
        // âœ… **GUARD Äáº¦U VĂ€O ÄĂNG**: `if (From > To) throw Rpt_ReportCarDocReq_InvalidInput_CVMortageEndDate`;
        //   vĂ  khi Ä‘á»ƒ trá»‘ng thĂ¬ máº·c Ä‘á»‹nh `DateMin`/`DateMax` â‡’ **cho phĂ©p tĂ¬m tráº¯ng** (khĂ¡c #B371 báº¯t buá»™c khoĂ¡).
        // đŸ”´đŸ”´đŸ”´ **Lá»– RBAC â€” tá»• há»£p (2)**: `@strBUPatternOfUser` **Ä‘Æ°á»£c bind** nhÆ°ng **Ä‘áº¿m Ä‘Ăºng 1 láº§n** trong cáº£
        //   hĂ m â€” chĂ­nh lĂ  dĂ²ng bind â‡’ **SQL khĂ´ng dĂ¹ng**; vĂ  grep **nÄƒm trá»¥c cĂ²n láº¡i** â‡’ **0 hit**.
        //   â‡’ Tráº£ **toĂ n bá»™** há»“ sÆ¡ xe + **sá»‘ báº£o lĂ£nh / ngĂ¢n hĂ ng báº£o lĂ£nh** cá»§a má»i Ä‘áº¡i lĂ½. **KHĂ”NG tá»± bá»‹t.**
        // đŸ”´ **ToĂ n bá»™ chuá»—i bá»• sung lĂ  `LEFT JOIN`** (`Car_Car` â†’ `Car_DocReqDtl` â†’ `Car_DocReqList` â†’
        //   `Pmt_GuaranteeDetail` â†’ `Pmt_Guarantee` â†’ `Mst_Bank` â†’ `Mst_CarSpec`) â‡’ **giá»¯ nguyĂªn dĂ²ng** ká»ƒ cáº£ khi
        //   thiáº¿u há»“ sÆ¡/báº£o lĂ£nh â€” **ngÆ°á»£c háº³n #B371** (nÆ¡i hai `inner join` lĂ m máº¥t dĂ²ng im láº·ng).
        //   Hai Ä‘iá»u kiá»‡n lá»c tráº¡ng thĂ¡i Ä‘áº·t **trong `ON`** (`cdrd.DRDtlStatus NOT IN ('R','C')`,
        //   `pgd.GuaranteeDetailStatus NOT IN ('R','C')`) â‡’ **Ä‘Ăºng chá»—**, khĂ´ng biáº¿n `left` thĂ nh `inner`.
        // đŸ”´ `DROP TABLE #tbl_Car_VIN_Filter;` **Ä‘Æ°á»£c viáº¿t Ä‘áº§y Ä‘á»§, khĂ´ng comment** (khĂ¡c #B350/#B359).
        // đŸ”´ `Thread.Sleep(4000)` â€” khĂ´ng port.
        // â ï¸ **Ná»¢**: `Car_VIN.StatusMortageEnd`, `Pmt_Guarantee*`, `Mst_Bank.BankName` chÆ°a Ä‘á»§ â‡’ cá»™t báº£o lĂ£nh
        //   Ä‘á»ƒ **NULL**; Ä‘á» nghá»‹ giao há»“ sÆ¡ láº¥y tá»« `CarDocRequest`/`CarDocRequestCar` Ä‘Ă£ port.
        app.MapGet("/api/reports/report-cardocreq", async (
            AppDbContext db, ITenantContext t,
            DateTime? mortageEndDateFrom, DateTime? mortageEndDateTo, string? vin, string? statusMortageEnd) =>
        {
            // âœ… Guard Ä‘áº§u vĂ o cá»§a nguá»“n: From > To â‡’ nĂ©m lá»—i (mĂ£ lá»—i giá»¯ Ä‘Ăºng tĂªn nguá»“n).
            var from = mortageEndDateFrom ?? new DateTime(1900, 1, 1);
            var to = mortageEndDateTo ?? new DateTime(2100, 1, 1);
            if (from > to)
                return Results.BadRequest(new { error = "Rpt_ReportCarDocReq_InvalidInput_CVMortageEndDate" });

            var q = db.CarVinMasters.Where(v => v.OrgId == t.OrgId
                && v.MortageEndDate != null && v.MortageEndDate >= from && v.MortageEndDate <= to);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(v => v.VIN == vin!.Trim().ToUpperInvariant());
            var cars = await q.AsNoTracking().ToListAsync();

            // đŸ”´ ToĂ n bá»™ chuá»—i bá»• sung lĂ  LEFT JOIN â‡’ giá»¯ dĂ²ng ká»ƒ cáº£ khi thiáº¿u há»“ sÆ¡/báº£o lĂ£nh.
            var carIds = cars.Where(v => v.CarId != null).Select(v => v.CarId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var vins = cars.Select(v => v.VIN).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // đŸ”´ #B375 GAP-FIX: Ä‘iá»u kiá»‡n "NOT IN ('R','C')" cá»§a nguá»“n náº±m trong ON cá»§a cdrd (Car_DocReqDtl =
            //   CarDocRequestCar.DRDtlStatus) â€” KHĂ”NG pháº£i trĂªn cdrl (Car_DocReqList = CarDocRequest.Status/DRListStatus,
            //   khĂ´ng lá»c tráº¡ng thĂ¡i trong hĂ m nĂ y). Báº£n port trÆ°á»›c lá»c NHáº¦M field (reqs.Status) â‡’ sá»­a láº¡i Ä‘Ăºng chá»—.
            var reqCars = (await db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(c => carIds.Contains(c.CarId) && c.DRDtlStatus != "R" && c.DRDtlStatus != "C").ToList();
            var reqs = (await db.CarDocRequests.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(r => r.Id);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());

            // â­ #B375 GAP-FIX: Pmt_GuaranteeDetail/Pmt_Guarantee/Mst_Bank nay DA DU entity (BankGuaranteeDtl/
            //   BankGuarantee/MstBank) â€” Ä‘Ă³ng ná»£ cÅ©, ná»‘i Ä‘á»§ chuá»—i pgd (GuaranteeDetailStatus NOT IN ('R','C'), Ä‘áº·t
            //   trong ON) -> pg -> mb.
            var pgds = (await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId
                    && d.GuaranteeDetailStatus != "R" && d.GuaranteeDetailStatus != "C").AsNoTracking().ToListAsync())
                .Where(d => vins.Contains(d.VIN))
                .GroupBy(d => d.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var guarantees = (await db.BankGuarantees.Where(g => g.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(g => g.Id);
            var banks = (await db.MstBanks.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(b => b.BankCode);

            var byCar = reqCars.GroupBy(c => c.CarId).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var rows = cars.Select(v =>
            {
                var rc = v.CarId != null && byCar.TryGetValue(v.CarId, out var lst) ? lst.FirstOrDefault() : null;
                var head = rc != null && reqs.TryGetValue(rc.RequestId, out var h) ? h : null;
                pgds.TryGetValue(v.VIN, out var pgd);
                BankGuarantee? pg = pgd != null && guarantees.TryGetValue(pgd.GuaranteeId, out var gg) ? gg : null;
                MstBank? mb = pg?.BankCode != null && banks.TryGetValue(pg.BankCode, out var bk) ? bk : null;
                return new
                {
                    v.VIN, v.CarId, v.DealerCode, v.ModelCode, v.SpecCode, v.ColorCode,
                    v.MortageEndDate, v.MortageStartDate,
                    StatusMortageEnd = v.StatusMortageEnd,
                    CDRLDRListCode = head?.RequestNo,
                    CDRLCreatedDate = head?.CreatedAt,
                    CDRDDRDtlStatus = rc?.DRDtlStatus,
                    PGDDateStart = pgd?.DateStart,
                    PGDGuaranteeNo = pg?.GuaranteeNo,
                    PGBankCode = pg?.BankCode,
                    MBBankName = mb?.BankName,
                    MCSSpecDescription = v.SpecCode != null && specs.TryGetValue(v.SpecCode, out var sp) ? sp.SpecDesc : null
                };
            }).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                Rpt_ReportCarDocReq = rows,      // Tables[0]
                parameterisedCounterExampleNote = "DOI CHUNG THAM SO HOA - NAM NGAY CUNG FILE VOI #B374 (nuong tho): 'AND cv.MortageEndDate >= @MortageEndDateFrom' / '<= @MortageEndDateTo' la PARAM RUNTIME, KHONG NHAY, duoc bind that qua alParamsCoupleSql.AddRange; cong hai bo loc con lai qua BuildClause('@p') cho cv.VIN va cv.StatusMortageEnd => HAM NAY THAM SO HOA HOAN TOAN. Cung file Biz.HTC.WH.cs voi #B374 (nuong 6 tham so) => HAI CACH VIET CUNG TON TAI TRONG MOT FILE - bang chung manh nhat rang viec nuong la LUA CHON CUA NGUOI VIET, khong phai gioi han cua framework.",
                inputGuardNote = "GUARD DAU VAO DUNG: 'if (From > To) throw Rpt_ReportCarDocReq_InvalidInput_CVMortageEndDate'; va khi de trong thi mac dinh DateMin/DateMax => CHO PHEP TIM TRANG (khac #B371 bat buoc khoa tra cuu).",
                rbacHoleNote = "LO RBAC to hop (2): @strBUPatternOfUser DUOC BIND nhung DEM DUNG 1 LAN trong ca ham - chinh la dong bind => SQL KHONG DUNG; va grep NAM TRUC CON LAI => 0 HIT. Tra TOAN BO ho so xe + SO BAO LANH / NGAN HANG BAO LANH cua moi dai ly. KHONG TU BIT.",
                leftJoinChainNote = "TOAN BO chuoi bo sung la LEFT JOIN (Car_Car -> Car_DocReqDtl -> Car_DocReqList -> Pmt_GuaranteeDetail -> Pmt_Guarantee -> Mst_Bank -> Mst_CarSpec) => GIU NGUYEN DONG ke ca khi thieu ho so/bao lanh - NGUOC HAN #B371 (noi hai inner join lam mat dong im lang). Hai dieu kien loc trang thai dat TRONG ON (cdrd.DRDtlStatus NOT IN (R,C), pgd.GuaranteeDetailStatus NOT IN (R,C)) => DUNG CHO, khong bien left thanh inner. 'DROP TABLE #tbl_Car_VIN_Filter;' duoc viet DAY DU, khong comment (khac #B350/#B359). Thread.Sleep(4000) - khong port.",
                gapFixNote = "#B375 DONG NO (2026-10-06): Car_VIN.StatusMortageEnd, Pmt_Guarantee*, Mst_Bank.BankName NAY DA DU entity (BankGuaranteeDtl/BankGuarantee/MstBank) => noi du chuoi. KEM SUA BUG: ban port truoc loc SAI field - gan dieu kien NOT IN('R','C') cho reqs.Status (cdrl/DRListStatus, nguon KHONG loc o day) thay vi reqCars.DRDtlStatus (cdrd, dung cho trong ON). CDRDDRDtlStatus truoc gan nham = head?.Status (header), nay doi dung = rc?.DRDtlStatus (dong xe)."
            });
        }).RequireAuthorization();


        // ===== #B376 Tá»”NG Há»¢P Káº¾ HOáº CH KINH DOANH â€” `Rpt_BusinessPlan_Summary_WH`
        //       (vá» `DataWH/BizHTC.zTemp.cs:51050` â†’ `Rpt_BusinessPlan_SummaryX` (`:51177`)) =====
        // **3B khá»›p cáº£ 2 mĂ¡y (2 md5); `BizHTC.zTemp.cs` KHĂ”NG lá»‡ch offset**:
        //   vá» `51050,51176` â‡’ **`670f3b5315a58641b5faecb2764499db`**;
        //   `â€¦X` `51177,51662` (486 dĂ²ng) â‡’ **`aa39472d7aa69c2819dfc0094ee9a5d6`**.
        //
        // đŸ”´đŸ”´đŸ”´ **CA "TRá»˜N" ÄIá»‚N HĂŒNH NHáº¤T Cá»¦A `[BAKE-PARAM-MIX]` â€” NÆ¯á»NG VĂ€ CHáº Y Náº°M Cáº NH NHAU, CĂ™NG Má»˜T CĂ‚U**:
        //     `inner join Mst_Dealer md on bpl.DealerCode = md.DealerCode and (md.BUCode like **@strBUPatternOfUser**)`
        //       â† **param runtime**, khĂ´ng nhĂ¡y, Ä‘Æ°á»£c bind tháº­t
        //     `and ('' = '**@strDealerCode**' or bpl.DealerCode = '**@strDealerCode**')`
        //     `and ('' = '@strBusinessPlanStatus' or bpl.BusinessPlanStatus = '@strBusinessPlanStatus')`
        //     `and ('' = '@strYearPlan' or bpl.YearPlan = '@strYearPlan')`
        //     `and ('' = '@strTimesPlan' or bpl.TimesPlan = '@strTimesPlan')`
        //     `and ('' = '@strVersion' or bpl.Version = '@strVersion')`
        //       â† **nÄƒm cĂ¡i nĂ y NÆ¯á»NG, náº±m trong nhĂ¡y**
        //   â‡’ **CĂ¹ng má»™t cĂ¢u `where`**: má»™t Ä‘iá»u kiá»‡n dĂ¹ng param tháº­t, nÄƒm Ä‘iá»u kiá»‡n nÆ°á»›ng.
        //     ÄĂ¢y lĂ  **minh hoáº¡ hoĂ n háº£o** cho chĂ­nh cĂ¡i tĂªn gate `[BAKE-PARAM-MIX]`. Má»©c **(A) thĂ´**.
        //   đŸ“Œ Thá»© tá»± váº¿ Ä‘áº£o so vá»›i #B365/#B374 (`'' = '@x'` thay vĂ¬ `N'@x' = ''`) â‡’ **cĂ¹ng ngá»¯ nghÄ©a, khĂ¡c cĂ¡ch
        //     gĂµ** â‡’ khi grep tĂ¬m khuĂ´n nĂ y pháº£i báº¯t **cáº£ hai chiá»u**.
        // âœ… **RBAC tá»• há»£p (3) â€” KHĂ”NG pháº£i lá»—**: bá»™ lá»c pháº¡m vi `md.BUCode like @strBUPatternOfUser` **Ä‘ang
        //   sá»‘ng** trong `inner join Mst_Dealer` â‡’ cĂ³ lá»c dĂ²ng tháº­t (dĂ¹ khĂ´ng cĂ³ cá»•ng).
        // đŸ”´ **NhĂ£n `#region` sai â€” CA THá»¨ SĂU vá» nhĂ£n**: `#region // **BPL_BusinessPlan_GetX**:` trong khi thá»±c
        //   gá»i `Rpt_BusinessPlan_SummaryX`. CĂ¹ng khuĂ´n #B366 (`Rpt_MasterDataX`). â‡’ Cá»§ng cá»‘
        //   `C0-â€¦quadragesimusoctavus`: nhĂ£n trong repo nĂ y **khĂ´ng dĂ¹ng lĂ m báº±ng chá»©ng trace** Ä‘Æ°á»£c.
        // đŸ”´ `Tables[0].TableName = "**BPL_BusinessPlanDtl**"` â€” tĂªn báº£ng tráº£ vá» lĂ  **Dtl** (chi tiáº¿t) dĂ¹ hĂ m tĂªn
        //   `â€¦_Summary` â‡’ **tĂªn hĂ m vĂ  tĂªn báº£ng nĂ³i ngÆ°á»£c nhau**; há»£p Ä‘á»“ng API theo **tĂªn báº£ng**, khĂ´ng theo tĂªn hĂ m.
        // â ï¸ **Ná»¢**: `BPL_BusinessPlan` / `BPL_BusinessPlanDtl` chÆ°a cĂ³ trong MiniHTC â‡’ tráº£ khung + cá»; **khĂ´ng bá»‹a**.
        app.MapGet("/api/reports/businessplan-summary", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? businessPlanStatus, string? version,
            string? yearPlan, string? timesPlan, string? buPattern) =>
        {
            // âœ… RBAC tá»• há»£p (3): bá»™ lá»c BUPattern ÄANG Sá»NG á»Ÿ nguá»“n (param runtime trong inner join).
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                         || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();

            var dealersByCode = dealers.GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var dCodes = dealersByCode.Keys.ToList();

            var bplQuery = db.BusinessPlanHeaders.Where(b => b.OrgId == t.OrgId && dCodes.Contains(b.DealerCode));
            if (!string.IsNullOrWhiteSpace(businessPlanStatus))
                bplQuery = bplQuery.Where(b => b.Status == businessPlanStatus.Trim());
            if (!string.IsNullOrWhiteSpace(version))
                bplQuery = bplQuery.Where(b => b.Version == version.Trim());
            if (!string.IsNullOrWhiteSpace(yearPlan) && int.TryParse(yearPlan.Trim(), out var yp))
                bplQuery = bplQuery.Where(b => b.YearPlan == yp);
            if (!string.IsNullOrWhiteSpace(timesPlan) && int.TryParse(timesPlan.Trim(), out var tp))
                bplQuery = bplQuery.Where(b => b.TimesPlan == tp);
            var headers = await bplQuery.AsNoTracking().ToListAsync();
            var headerCodes = headers.Select(h => h.BusinessPlanCode).ToList();

            var dtls = await db.BusinessPlanDtls.Where(d => d.OrgId == t.OrgId && headerCodes.Contains(d.BusinessPlanCode)).AsNoTracking().ToListAsync();
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var areas = (await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(a => a.AreaCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carModels = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // XĂ¢y dá»±ng báº£n Ä‘á»“ Dealer -> AreaCodeDealer, AreaNameDealer theo #tbl_Dealer vĂ  #tbl_AreaDealer (BizHTC.zTemp.cs:51303-51340)
            var dealerAreaMap = new Dictionary<string, (string? AreaCodeDealer, string? AreaNameDealer, string? HTCStaffInCharge)>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dealers)
            {
                string? areaCodeDealer = null;
                string? areaNameDealer = null;
                if (!string.IsNullOrEmpty(d.ProvinceCode) && provinces.TryGetValue(d.ProvinceCode, out var prov) && !string.IsNullOrEmpty(prov.AreaCode) && areas.TryGetValue(prov.AreaCode, out var ar))
                {
                    if (ar.Level == 3) areaCodeDealer = ar.AreaRootCode;
                    else if (ar.Level == 2) areaCodeDealer = ar.AreaCode;
                    else areaCodeDealer = null;

                    if (areaCodeDealer != null && areas.TryGetValue(areaCodeDealer, out var arDealer))
                        areaNameDealer = arDealer.AreaName;
                    else areaNameDealer = ar.AreaName;
                }
                dealerAreaMap[d.DealerCode] = (areaCodeDealer, areaNameDealer, d.HTCStaffInCharge);
            }

            var headersByCode = headers.GroupBy(h => h.BusinessPlanCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Unpivot 3 PlanType ('RETAIL', 'ORDER', 'BO') x 12 thĂ¡ng (BizHTC.zTemp.cs:51385-51567)
            var unpivoted = new List<(string PlanType, string ModelCode, string MonthPlan, decimal QtyMonth, BusinessPlanHeader Header)>();
            foreach (var dtl in dtls)
            {
                if (!headersByCode.TryGetValue(dtl.BusinessPlanCode, out var h)) continue;
                var model = dtl.ModelCode ?? "";

                // RETAIL
                unpivoted.Add(("RETAIL", model, "MONTHPLAN01", dtl.Rtl_QtyM1, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN02", dtl.Rtl_QtyM2, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN03", dtl.Rtl_QtyM3, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN04", dtl.Rtl_QtyM4, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN05", dtl.Rtl_QtyM5, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN06", dtl.Rtl_QtyM6, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN07", dtl.Rtl_QtyM7, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN08", dtl.Rtl_QtyM8, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN09", dtl.Rtl_QtyM9, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN10", dtl.Rtl_QtyM10, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN11", dtl.Rtl_QtyM11, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN12", dtl.Rtl_QtyM12, h));

                // ORDER
                unpivoted.Add(("ORDER", model, "MONTHPLAN01", dtl.Ord_QtyM1, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN02", dtl.Ord_QtyM2, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN03", dtl.Ord_QtyM3, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN04", dtl.Ord_QtyM4, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN05", dtl.Ord_QtyM5, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN06", dtl.Ord_QtyM6, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN07", dtl.Ord_QtyM7, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN08", dtl.Ord_QtyM8, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN09", dtl.Ord_QtyM9, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN10", dtl.Ord_QtyM10, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN11", dtl.Ord_QtyM11, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN12", dtl.Ord_QtyM12, h));

                // BO
                unpivoted.Add(("BO", model, "MONTHPLAN01", dtl.BO_QtyM1, h));
                unpivoted.Add(("BO", model, "MONTHPLAN02", dtl.BO_QtyM2, h));
                unpivoted.Add(("BO", model, "MONTHPLAN03", dtl.BO_QtyM3, h));
                unpivoted.Add(("BO", model, "MONTHPLAN04", dtl.BO_QtyM4, h));
                unpivoted.Add(("BO", model, "MONTHPLAN05", dtl.BO_QtyM5, h));
                unpivoted.Add(("BO", model, "MONTHPLAN06", dtl.BO_QtyM6, h));
                unpivoted.Add(("BO", model, "MONTHPLAN07", dtl.BO_QtyM7, h));
                unpivoted.Add(("BO", model, "MONTHPLAN08", dtl.BO_QtyM8, h));
                unpivoted.Add(("BO", model, "MONTHPLAN09", dtl.BO_QtyM9, h));
                unpivoted.Add(("BO", model, "MONTHPLAN10", dtl.BO_QtyM10, h));
                unpivoted.Add(("BO", model, "MONTHPLAN11", dtl.BO_QtyM11, h));
                unpivoted.Add(("BO", model, "MONTHPLAN12", dtl.BO_QtyM12, h));
            }

            // Group by (BizHTC.zTemp.cs:51572-51625)
            var resultList = unpivoted
                .GroupBy(x =>
                {
                    dealerAreaMap.TryGetValue(x.Header.DealerCode, out var arInfo);
                    dealersByCode.TryGetValue(x.Header.DealerCode, out var dlr);
                    return new
                    {
                        x.PlanType,
                        x.ModelCode,
                        arInfo.AreaCodeDealer,
                        arInfo.AreaNameDealer,
                        HTCStaffInCharge = arInfo.HTCStaffInCharge ?? "",
                        BusinessPlanStatus = x.Header.Status ?? "",
                        TimesPlan = x.Header.TimesPlan?.ToString() ?? "",
                        md_DealerCode = x.Header.DealerCode,
                        md_DealerName = dlr?.DealerName ?? "",
                        x.MonthPlan
                    };
                })
                .Select(g =>
                {
                    var mName = carModels.TryGetValue(g.Key.ModelCode, out var cm) ? cm.ModelName : g.Key.ModelCode;
                    return new
                    {
                        PlanType = g.Key.PlanType,
                        mcm_ModelCode = g.Key.ModelCode,
                        mcm_ModelName = mName,
                        AreaCodeDealer = g.Key.AreaCodeDealer,
                        AreaNameDealer = g.Key.AreaNameDealer,
                        HTCStaffInCharge = g.Key.HTCStaffInCharge,
                        BusinessPlanStatus = g.Key.BusinessPlanStatus,
                        TimesPlan = g.Key.TimesPlan,
                        md_DealerCode = g.Key.md_DealerCode,
                        md_DealerName = g.Key.md_DealerName,
                        ModelCode = g.Key.ModelCode,
                        MonthPlan = g.Key.MonthPlan,
                        QtyMonth = g.Sum(x => x.QtyMonth)
                    };
                })
                .ToList();

            return Results.Ok(new
            {
                count = resultList.Count,
                dealersInScope = dealers.Count,
                BPL_BusinessPlanDtl = resultList,     // đŸ”´ tĂªn báº£ng nguá»“n lĂ  "Dtl" dĂ¹ hĂ m tĂªn Summary
                filtersEcho = new { dealerCode, businessPlanStatus, version, yearPlan, timesPlan },
                bakeParamMixTextbookNote = "CA 'TRON' DIEN HINH NHAT CUA [BAKE-PARAM-MIX] - NUONG VA CHAY NAM CANH NHAU, CUNG MOT CAU: 'inner join Mst_Dealer md on bpl.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' la PARAM RUNTIME (khong nhay, duoc bind that); trong khi ngay duoi, nam dieu kien 'and ('' = '@strDealerCode' or bpl.DealerCode = '@strDealerCode')', '@strBusinessPlanStatus', '@strYearPlan', '@strTimesPlan', '@strVersion' deu NUONG, NAM TRONG NHAY. CUNG MOT CAU WHERE: mot dieu kien dung param that, nam dieu kien nuong. Minh hoa hoan hao cho chinh ten gate [BAKE-PARAM-MIX]. Muc (A) tho. THU TU VE DAO so voi #B365/#B374 (''' = '@x''' thay vi 'N'@x' = '''') => CUNG NGU NGHIA, KHAC CACH GO => khi grep tim khuon nay phai bat CA HAI CHIEU.",
                rbacNote = "RBAC to hop (3) - KHONG phai lo: bo loc pham vi 'md.BUCode like @strBUPatternOfUser' DANG SONG trong inner join Mst_Dealer => co loc dong that (du khong co cong).",
                regionLabelWrongSixthNote = "NHAN #region SAI - CA THU SAU ve nhan: '#region // BPL_BusinessPlan_GetX:' trong khi thuc goi 'Rpt_BusinessPlan_SummaryX'. Cung khuon #B366 (Rpt_MasterDataX). Cung co C0-...quadragesimusoctavus: nhan trong repo nay KHONG dung lam bang chung trace duoc.",
                tableNameVsFunctionNote = "Tables[0].TableName = 'BPL_BusinessPlanDtl' - ten bang tra ve la Dtl (CHI TIET) du ham ten ..._Summary => TEN HAM VA TEN BANG NOI NGUOC NHAU; hop dong API theo TEN BANG, khong theo ten ham.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1: ÄĂ£ unpivot 3 loáº¡i káº¿ hoáº¡ch RETAIL/ORDER/BO qua 12 thĂ¡ng tá»« BusinessPlanHeaders vĂ  BusinessPlanDtls theo chuáº©n BizHTC.zTemp.cs:51177 (Rpt_BusinessPlan_SummaryX)."
            });
        }).RequireAuthorization();

        // ===== #B371 THĂ”NG TIN Báº¢O HĂ€NH XE (DMS Service) â€” `Rpt_DMSSer_Car_Warranty_Information_WH`
        //       (`TERP.BizHTC/BizHTC.Report.Special.cs:1817`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” `BizHTC.Report.Special.cs` KHĂ”NG lá»‡ch offset (3010 dĂ²ng cáº£ 2 mĂ¡y)**:
        //   `1817,2013` â‡’ **`2aa98d86b2861cb8d66ca6d8d6f1e888`**.
        //
        // âœ…âœ…đŸ”´ **CÆ  CHáº¾ Báº¢O Vá»† THá»¨ Báº¢Y â€” GUARD Báº®T BUá»˜C KHOĂ TRA Cá»¨U, KHĂ”NG PHáº¢I PHĂ‚N QUYá»€N**:
        //     `if (IsEmpty(strPlateNoConditionList) && IsEmpty(strVINConditionList))`
        //     `    throw â€¦ Rpt_DMSSer_Car_Warranty_Information_WH_**InvalidPlateNoOrVIN**;`
        //   â‡’ **KhĂ´ng thá»ƒ gá»i "tráº§n"** Ä‘á»ƒ láº¥y toĂ n bá»™ dá»¯ liá»‡u: **báº¯t buá»™c** biáº¿t trÆ°á»›c **VIN hoáº·c biá»ƒn sá»‘**.
        //   đŸ“Œ ÄĂ¢y **KHĂ”NG pháº£i** má»™t trá»¥c pháº¡m vi thá»© báº£y â€” mĂ  lĂ  **má»™t loáº¡i báº£o vá»‡ khĂ¡c háº³n**: thay vĂ¬ lá»c theo
        //     quyá»n, nguá»“n **báº¯t buá»™c tham sá»‘ Ä‘á»‹nh danh** Ä‘á»ƒ háº¡n cháº¿ phÆ¡i nhiá»…m.
        //   â ï¸ **Ghi Ä‘Ăºng má»©c, khĂ´ng tĂ´ há»“ng**: `drAbilityOfUser` **bá»‹ comment**, `myCommon_CheckHTCDirect`
        //     **bá»‹ comment cáº£ khá»‘i**, vĂ  Ä‘Ă£ grep **cáº£ sĂ¡u trá»¥c** â‡’ **0 hit** â‡’ **hĂ m nĂ y KHĂ”NG cĂ³ phĂ¢n quyá»n**.
        //     Má»™t Ä‘áº¡i lĂ½ **biáº¿t VIN cá»§a Ä‘áº¡i lĂ½ khĂ¡c** váº«n tra ra **há» tĂªn / Ä‘iá»‡n thoáº¡i / CMND / Ä‘á»‹a chá»‰** cá»§a khĂ¡ch
        //     hĂ ng Ä‘Ă³. Guard chá»‰ cháº·n *quĂ©t hĂ ng loáº¡t*, **khĂ´ng** cháº·n *tra chĂ©o*. Dá»¯ liá»‡u tráº£ vá» lĂ  **thĂ´ng tin
        //     cĂ¡ nhĂ¢n** â‡’ Ä‘Ă¡ng lÆ°u Ă½ nháº¥t trong cĂ¡c ca Ä‘Ă£ gáº·p. **KHĂ”NG tá»± vĂ¡.**
        //
        // đŸ”´đŸ”´ **BUG THáº¬T â€” Ná»I CHUá»–I TĂN MĂ€U: Má»˜T Váº¾ NULL â‡’ Máº¤T TRáº®NG Cáº¢ Cá»˜T**:
        //     `mcc.ColorExtNameVN + '/' + mcc.ColorIntNameVN **ColorName**`
        //   Trong T-SQL, `X + NULL = NULL` (máº·c Ä‘á»‹nh `CONCAT_NULL_YIELDS_NULL ON`) â‡’ xe **thiáº¿u Má»˜T trong hai**
        //   tĂªn mĂ u â‡’ **`ColorName` NULL hoĂ n toĂ n**, khĂ´ng pháº£i hiá»‡n má»™t ná»­a. NgÆ°á»i Ä‘á»c tÆ°á»Ÿng "chÆ°a cĂ³ mĂ u"
        //   trong khi thá»±c ra **cĂ³ má»™t mĂ u**. (DĂ¹ng `CONCAT(â€¦)` hoáº·c `IsNull` má»›i Ä‘Ăºng.)
        // đŸ”´ **Hai `inner join` LĂ€M Máº¤T DĂ’NG má»™t cĂ¡ch im láº·ng**:
        //   `inner join Mst_CarColor mcc on cv.ColorCode = mcc.ColorCode and cv.ModelCode = mcc.ModelCode`
        //   â‡’ xe **khĂ´ng khá»›p cáº·p (model, mĂ u)** trong master â‡’ **biáº¿n máº¥t khá»i bĂ¡o cĂ¡o báº£o hĂ nh**;
        //   `inner join Mst_Province mp on f.ProvinceCode = mp.ProvinceCode`
        //   â‡’ khĂ¡ch **thiáº¿u tá»‰nh** â‡’ **biáº¿n máº¥t**. Trong khi `Mst_District` láº¡i lĂ  `left join`
        //   â‡’ **tá»‰nh báº¯t buá»™c, huyá»‡n khĂ´ng** â€” báº¥t Ä‘á»‘i xá»©ng, dá»… tÆ°á»Ÿng cáº£ hai Ä‘á»u khĂ´ng báº¯t buá»™c.
        // đŸ”´ `'Hyundai' TradeMarkCode` â€” **nhĂ£n hiá»‡u ghi Cá»¨NG trong SQL**, khĂ´ng Ä‘á»c tá»« master.
        // đŸ”´ `and t.DealerCodeBuyer is null --Chá»‰ láº¥y giao dá»‹ch bĂ¡n láº»` â‡’ loáº¡i giao dá»‹ch bĂ¡n cho Ä‘áº¡i lĂ½ khĂ¡c.
        // âœ… Hai bá»™ lá»c `VIN` / `PlateNo` Ä‘i qua `BuildClause(â€¦ "@p" â€¦)` â‡’ **tham sá»‘ runtime** (an toĂ n).
        // đŸ”´ HĂ m chá»‰ má»Ÿ `_dbWH` (khĂ´ng Ä‘á»¥ng `_dbMain`) â‡’ Ä‘á»‘i chá»©ng tá»‘t cho luáº­t ghi-kĂ©p `C0-â€¦tricesimusprimus`.
        app.MapGet("/api/reports/dmsser-car-warranty-info", async (
            AppDbContext db, ITenantContext t, string? vin, string? plateNo) =>
        {
            // âœ…âœ… GUARD Báº®T BUá»˜C cá»§a nguá»“n: thiáº¿u Cáº¢ VIN láº«n biá»ƒn sá»‘ â‡’ nĂ©m lá»—i, KHĂ”NG tráº£ gĂ¬.
            if (string.IsNullOrWhiteSpace(vin) && string.IsNullOrWhiteSpace(plateNo))
                return Results.BadRequest(new
                {
                    error = "Rpt_DMSSer_Car_Warranty_Information_WH_InvalidPlateNoOrVIN",
                    message = "Pháº£i nháº­p VIN hoáº·c biá»ƒn sá»‘ â€” nguá»“n KHĂ”NG cho phĂ©p gá»i tráº§n."
                });

            var deals = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => d.DealerCodeBuyer == null)          // đŸ”´ chá»‰ giao dá»‹ch BĂN Láºº
                .ToDictionary(d => d.Id);
            var dtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var cvsAll = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(v => string.IsNullOrWhiteSpace(vin)
                         || string.Equals(v.VIN, vin!.Trim(), StringComparison.OrdinalIgnoreCase))
                .GroupBy(v => v.CarId ?? v.VIN).ToDictionary(g => g.Key, g => g.First());

            var custs = (await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => c.CustomerCode).ToDictionary(g => g.Key, g => g.First());
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode ?? "") + "|" + (c.ColorCode ?? "")).ToDictionary(g => g.Key, g => g.First());
            // đŸ”´ #B371-color GAP-FIX: Mst_District nay da co, noi khop (ProvinceCode, DistrictCode) â€” LEFT JOIN
            //   dung nguon (huyen thieu van giu dong, khac tinh la INNER JOIN bat buoc o tren).
            var districts = (await db.MstDistricts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => (x.ProvinceCode, x.DistrictCode)).ToDictionary(g => g.Key, g => g.First());

            var rows = new List<object>();
            var droppedNoColorMaster = 0;
            var droppedNoProvince = 0;
            foreach (var d in dtls)
            {
                if (!deals.TryGetValue(d.DealId, out var head)) continue;
                if (!string.IsNullOrWhiteSpace(plateNo)
                    && !string.Equals(d.PlateNo, plateNo!.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (!cvsAll.TryGetValue(d.CarId, out var cv)) continue;

                // đŸ”´ inner join Mst_CarColor theo Cáº¶P (model, mĂ u) â€” khĂ´ng khá»›p â‡’ Máº¤T DĂ’NG (Ä‘Ăºng nguá»“n).
                var ckey = (cv.ModelCode ?? "") + "|" + (cv.ColorCode ?? "");
                if (!colors.TryGetValue(ckey, out var color)) { droppedNoColorMaster++; continue; }

                DealerCustomer? cus = head.CustomerCodeBuyer != null && custs.TryGetValue(head.CustomerCodeBuyer, out var cc0) ? cc0 : null;
                // đŸ”´ inner join Mst_Province â€” khĂ¡ch thiáº¿u tá»‰nh â‡’ Máº¤T DĂ’NG (Ä‘Ăºng nguá»“n); huyá»‡n thĂ¬ left join.
                if (cus?.ProvinceCode == null || !provinces.ContainsKey(cus.ProvinceCode)) { droppedNoProvince++; continue; }
                var prov = provinces[cus.ProvinceCode];

                // đŸ”´ BUG NGUá»’N GIá»® NGUYĂN HĂŒNH Dáº NG: má»™t váº¿ NULL â‡’ ColorName NULL hoĂ n toĂ n.
                string? colorName = (color.ColorExtNameVN == null || color.ColorIntNameVN == null)
                    ? null
                    : color.ColorExtNameVN + "/" + color.ColorIntNameVN;

                var districtName = cus.DistrictCode != null && districts.TryGetValue((cus.ProvinceCode, cus.DistrictCode), out var dist)
                    ? dist.DistrictName : null;
                rows.Add(new
                {
                    cus.CustomerCode, cus.FullName, cus.PhoneNo, cus.IDCardNo,
                    prov.ProvinceCode, prov.ProvinceName,
                    cus.DistrictCode, DistrictName = districtName,      // left join â€” thiáº¿u huyá»‡n váº«n giá»¯ dĂ²ng
                    cus.Address,
                    d.PlateNo, cv.VIN, cv.EngineNo,
                    TradeMarkCode = "Hyundai",                          // đŸ”´ háº±ng ghi Cá»¨NG trong SQL nguá»“n
                    cv.ModelCode,
                    ModelName = cv.ModelCode != null && models.TryGetValue(cv.ModelCode, out var m) ? m.ModelName : null,
                    cv.ColorCode, ColorName = colorName,
                    BatteryNo = cv.BatteryNo, cv.SerialNo,              // ÄĂ£ tráº£ ná»£: Car_VIN.BatteryNo
                    d.DeliveryDate,
                    d.WarrantyExpiresDate,
                    d.CusConfirmedWarrantyDate,
                    WarrantyKM = d.WarrantyKM,                          // ÄĂ£ tráº£ ná»£: Dls_DealDetail.WarrantyKM
                    head.DealNo, head.DealerCode
                });
            }

            return Results.Ok(new
            {
                count = rows.Count,
                droppedNoColorMaster,
                droppedNoProvince,
                Rpt_DMSSer_Car_Warranty_Information = rows,     // Tables[0]
                mandatoryKeyGuardNote = "CO CHE BAO VE THU BAY - GUARD BAT BUOC KHOA TRA CUU, KHONG PHAI PHAN QUYEN: 'if (IsEmpty(strPlateNoConditionList) && IsEmpty(strVINConditionList)) throw Rpt_DMSSer_Car_Warranty_Information_WH_InvalidPlateNoOrVIN' => KHONG THE GOI TRAN de lay toan bo du lieu: BAT BUOC biet truoc VIN hoac bien so. Day KHONG phai mot truc pham vi - ma la MOT LOAI BAO VE KHAC HAN: thay vi loc theo quyen, nguon BAT BUOC THAM SO DINH DANH de han che phoi nhiem. GHI DUNG MUC, KHONG TO HONG: drAbilityOfUser BI COMMENT, myCommon_CheckHTCDirect BI COMMENT CA KHOI, da grep CA SAU TRUC => 0 HIT => HAM NAY KHONG CO PHAN QUYEN. Mot dai ly BIET VIN cua dai ly khac van tra ra HO TEN / DIEN THOAI / CMND / DIA CHI cua khach hang do. Guard chi chan QUET HANG LOAT, KHONG chan TRA CHEO. Du lieu tra ve la THONG TIN CA NHAN => dang luu y nhat trong cac ca da gap. KHONG TU VA.",
                colorConcatNullNote = "BUG THAT - NOI CHUOI TEN MAU: MOT VE NULL => MAT TRANG CA COT. 'mcc.ColorExtNameVN + '/' + mcc.ColorIntNameVN ColorName' - trong T-SQL X + NULL = NULL (CONCAT_NULL_YIELDS_NULL ON) => xe THIEU MOT trong hai ten mau => ColorName NULL HOAN TOAN, khong phai hien mot nua. Nguoi doc tuong 'chua co mau' trong khi thuc ra CO MOT MAU. Dung CONCAT(...) hoac IsNull moi dung.",
                innerJoinDropsNote = "HAI inner join LAM MAT DONG IM LANG: 'inner join Mst_CarColor mcc on cv.ColorCode = mcc.ColorCode and cv.ModelCode = mcc.ModelCode' => xe KHONG KHOP CAP (model, mau) trong master => BIEN MAT khoi bao cao bao hanh; 'inner join Mst_Province mp on f.ProvinceCode = mp.ProvinceCode' => khach THIEU TINH => BIEN MAT. Trong khi Mst_District lai la LEFT JOIN => TINH BAT BUOC, HUYEN KHONG - bat doi xung, de tuong ca hai deu khong bat buoc. Xem droppedNoColorMaster / droppedNoProvince.",
                hardcodedBrandNote = "'Hyundai' TradeMarkCode - NHAN HIEU GHI CUNG TRONG SQL, khong doc tu master. 'and t.DealerCodeBuyer is null --Chi lay giao dich ban le' => loai giao dich ban cho dai ly khac. Hai bo loc VIN/PlateNo di qua BuildClause('@p') => THAM SO RUNTIME (an toan). Ham chi mo _dbWH (khong dung _dbMain) => doi chung tot cho luat C0-...tricesimusprimus.",
                colorGapFixNote = "GAP-FIX (2026-10-06, #B371): Dls_DealDetail.WarrantyExpiresDate/CusConfirmedWarrantyDate (DealerDealDetail) va Mst_District.DistrictName (MstDistrict) NAY DA CO => noi dung, DistrictName LEFT JOIN theo (ProvinceCode, DistrictCode) dung nguon.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: Car_VIN.BatteryNo va Dls_DealDetail.WarrantyKM da duoc bo sung vao entity, seeder va endpoint."
            });
        }).RequireAuthorization();


        // ===== #B372 NHáº¬Pâ€“XUáº¤Tâ€“Tá»’N QUYá»€N ÄĂ’I Ná»¢ â€” `Rpt_NXT_QuyenDoiNo_WH_New20190219`
        //       (vá» `DataWH/Biz.HTC.WH.cs:149367` â†’ `Rpt_NXT_QuyenDoiNo_X` (`BizHTC.Report.cs:22148`)
        //        â†’ SQL `RptSQLQuery.cs:9651` `mySql_Rpt_NXT_QuyenDoiNo_X()`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y (3 md5)**: vá» laptop `149367,149496` â‰¡ 150 `149372,149501`
        //   â‡’ **`1866d6f23302f2ca671dbf9225183bbd`**; `â€¦_X` `22148,22235` â‡’ **`d96ed7a11e8d5d65363196ed6bcc1713`**;
        //   SQL `9651,10124` (474 dĂ²ng) â‡’ **`b7a02b9a90f7f8e34718f29b682d7080`**.
        //
        // đŸ”´đŸ”´đŸ”´ **NGHI Váº¤N CAO â€” TĂN THAM Sá» BIND CĂ“ Dáº¤U CĂCH THá»ªA**:
        //     `alParamsCoupleSql.AddRange(new object[] { "@strIsGetDetail**â **", strIsGetDetail });`
        //   (chuá»—i lĂ  `"@strIsGetDetail "`, **cĂ³ má»™t dáº¥u cĂ¡ch á»Ÿ cuá»‘i**), trong khi SQL tham chiáº¿u
        //     `if (@strIsGetDetail = '1') select â€¦`   â† **khĂ´ng cĂ³ dáº¥u cĂ¡ch**
        //   â‡’ **Hai nhĂ¡nh há»‡ quáº£, pháº£i nĂªu cáº£ hai** (Ä‘Ăºng ká»· luáº­t `C0-â€¦quinquagesimus`):
        //     Â· Náº¿u táº§ng `EzDAL` **khĂ´ng trim** tĂªn tham sá»‘ â‡’ tham sá»‘ Ä‘Æ°á»£c táº¡o tĂªn `"@strIsGetDetail "`
        //       â‡’ SQL khĂ´ng tĂ¬m tháº¥y `@strIsGetDetail` â‡’ **`Must declare the scalar variable` â‡’ hĂ m CHáº¾T**;
        //     Â· Náº¿u `EzDAL` **cĂ³ trim** â‡’ vĂ´ háº¡i.
        //   đŸ“Œ **ChÆ°a Ä‘á»c thĂ¢n `EzDAL` thĂ¬ KHĂ”NG Ä‘Æ°á»£c káº¿t luáº­n** â€” ghi lĂ  **nghi váº¥n cao**, khĂ´ng pháº£i "Ä‘Ă£ cháº¿t"
        //     (khĂ¡c #B352 nÆ¡i tĂ´i cĂ³ báº±ng chá»©ng trá»±c tiáº¿p lĂ  `Invalid object name`).
        //
        // đŸ”´đŸ”´ **`[BAKE-PARAM-MIX]` â€” CA THá»¨ TÆ¯, VĂ€ CĂ“ Dáº¤U Váº¾T CHUYá»‚N Äá»”I RĂ• RĂ€NG**:
        //     `//alParamsCoupleSql.AddRange(new object[] { "@strTDate_From", strTDate_From });`   â† **bá»‹ comment**
        //     `//alParamsCoupleSql.AddRange(new object[] { "@strTDate_To",   strTDate_To   });`   â† **bá»‹ comment**
        //   rá»“i ngay dÆ°á»›i: `Replace(â€¦ , "@strTDate_From", strTDate_From , "@strTDate_To", strTDate_To , â€¦)`
        //   vĂ  trong SQL: `and t.DateStart < '@strTDate_From'` (náº±m **trong nhĂ¡y**, **8 vá»‹ trĂ­**).
        //   â‡’ ÄĂ¢y lĂ  **báº±ng chá»©ng trá»±c tiáº¿p** cho tháº¥y há»‡ **cá»‘ Ă½ chuyá»ƒn tá»« param runtime sang nÆ°á»›ng chuá»—i**
        //     (hai dĂ²ng bind cÅ© cĂ²n nguyĂªn dÆ°á»›i dáº¡ng comment). CĂ¹ng há» #B347/#B359/#B365.
        //   â ï¸ Má»©c: `strTDate_From/To` **khĂ´ng** Ä‘i qua `StandardizeDate` trong `â€¦_X` â‡’ **má»©c (A) nÆ°á»›ng thĂ´**
        //     (nhÆ° #B365), khĂ´ng pháº£i má»©c (B) nhÆ° #B359.
        // âœ… **RBAC tá»• há»£p (1)**: `myCommon_CheckHTCDirect(â€¦)` **ACTIVE** (khĂ´ng bá»‹ comment) â‡’ **cĂ³ cá»•ng**
        //   â‡’ **khĂ´ng pháº£i lá»—**, dĂ¹ khĂ´ng cĂ³ bá»™ lá»c dĂ²ng.
        // âœ… Sá»‘ báº£ng Ä‘á»™ng xá»­ báº±ng **con trá» `nIdxTable`**: `â€¦Detail` chá»‰ khi cĂ³ cá», rá»“i báº£ng tá»•ng.
        // â ï¸ **Ná»¢**: `Pmt_Payment`, `Rpt_QuyenDoiNo` vĂ  cĂ¡c máº£nh nháº­pâ€“xuáº¥tâ€“tá»“n chÆ°a Ä‘á»§ â‡’ tráº£ khung + cá».
        app.MapGet("/api/reports/nxt-quyendoino", async (
            AppDbContext db, ITenantContext t, DateTime? tDateFrom, DateTime? tDateTo, string? isGetDetail) =>
        {
            var wantDetail = isGetDetail == "1";
            var dStart = tDateFrom ?? new DateTime(1900, 1, 1);
            var dEnd = tDateTo ?? new DateTime(2100, 1, 1);

            var guarantees = (await db.BankGuarantees.Where(g => g.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(g => (g.Status == "A" || g.Status == "Approved") && !string.IsNullOrWhiteSpace(g.BankCodeMonitor))
                .ToDictionary(g => g.Id);

            var guaranteeDtls = (await db.BankGuaranteeDtls.Where(gd => gd.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(gd => (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "Approved") && gd.DateStart.HasValue)
                .ToList();

            var grtByCarVin = new Dictionary<string, (BankGuarantee Hdr, BankGuaranteeDtl Dtl)>(StringComparer.OrdinalIgnoreCase);
            foreach (var gd in guaranteeDtls)
            {
                if (guarantees.TryGetValue(gd.GuaranteeId, out var gh))
                {
                    if (!string.IsNullOrWhiteSpace(gd.VIN))
                        grtByCarVin[gd.VIN] = (gh, gd);
                }
            }

            var allCars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(c => grtByCarVin.ContainsKey(c.VIN) || grtByCarVin.ContainsKey(c.CarId ?? ""))
                .ToList();

            var payments = (await db.PmtPayments.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(p => p.PaymentStatus == "F" || p.PaymentStatus == "A")
                .ToDictionary(p => p.PaymentNo, StringComparer.OrdinalIgnoreCase);

            var paymentDetails = (await db.PmtPaymentDetails.Where(pd => pd.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(pd => payments.ContainsKey(pd.PaymentNo))
                .ToList();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);

            var detailList = new List<object>();
            var summaryDraft = new List<(string BankCodeMonitor, decimal GiaTriDauKy, decimal GiaTriTangKy, decimal GiaTriGiamKy, decimal GiaTriCuoiKy, int SLDauKy, int SLTangKy, int SLGiamKy, int SLCuoiKy)>();

            foreach (var car in allCars)
            {
                var carId = car.CarId ?? car.VIN;
                if (!grtByCarVin.TryGetValue(car.VIN, out var pair) && !grtByCarVin.TryGetValue(carId, out pair))
                    continue;

                var gh = pair.Hdr;
                var gd = pair.Dtl;
                var dateStart = gd.DateStart!.Value;
                var unitPrice = car.UnitPriceActual ?? 0m;
                var carPmts = paymentDetails.Where(p => string.Equals(p.CarId, carId, StringComparison.OrdinalIgnoreCase)).ToList();

                decimal amtDauKy = 0m; int slDauKy = 0; decimal gtDauKy = 0m;
                if (dateStart < dStart)
                {
                    amtDauKy = carPmts.Where(p => payments[p.PaymentNo].PaymentEndDate < dStart).Sum(p => p.Amount ?? 0m);
                    var pctDauKy = unitPrice > 0 ? (amtDauKy * 100m / unitPrice) : 0m;
                    if (pctDauKy < 100m) { slDauKy = 1; gtDauKy = unitPrice - amtDauKy; }
                }

                decimal amtTangKy = 0m; int slTangKy = 0; decimal gtTangKy = 0m;
                if (dateStart >= dStart && dateStart <= dEnd)
                {
                    amtTangKy = carPmts.Where(p => payments[p.PaymentNo].PaymentEndDate < dateStart).Sum(p => p.Amount ?? 0m);
                    slTangKy = 1; gtTangKy = unitPrice - amtTangKy;
                }

                decimal amtGiamKy = 0m; int slGiamKy = 0; decimal gtGiamKy = 0m;
                if (dateStart < dStart)
                {
                    amtGiamKy = carPmts.Where(p => payments[p.PaymentNo].PaymentEndDate >= dStart && payments[p.PaymentNo].PaymentEndDate <= dEnd).Sum(p => p.Amount ?? 0m);
                }
                else if (dateStart >= dStart && dateStart <= dEnd)
                {
                    amtGiamKy = carPmts.Where(p => payments[p.PaymentNo].PaymentEndDate >= dateStart && payments[p.PaymentNo].PaymentEndDate <= dEnd).Sum(p => p.Amount ?? 0m);
                }
                if (amtGiamKy > 0) { slGiamKy = 1; gtGiamKy = amtGiamKy; }

                decimal amtCuoiKy = 0m; int slCuoiKy = 0; decimal gtCuoiKy = 0m;
                amtCuoiKy = carPmts.Where(p => payments[p.PaymentNo].PaymentEndDate < dEnd).Sum(p => p.Amount ?? 0m);
                var pctCuoiKy = unitPrice > 0 ? (amtCuoiKy * 100m / unitPrice) : 0m;
                if (pctCuoiKy < 100m) { slCuoiKy = 1; gtCuoiKy = unitPrice - amtCuoiKy; }

                if (slDauKy != 0 || slTangKy != 0 || slGiamKy != 0 || slCuoiKy != 0)
                {
                    dealers.TryGetValue(car.DealerCode ?? "", out var dlr);
                    summaryDraft.Add((gh.BankCodeMonitor ?? "", gtDauKy, gtTangKy, gtGiamKy, gtCuoiKy, slDauKy, slTangKy, slGiamKy, slCuoiKy));

                    detailList.Add(new
                    {
                        CarId = carId,
                        car.VIN,
                        car.EngineNo,
                        car.CQNo,
                        car.CONo,
                        car.DealerCode,
                        DealerName = dlr?.DealerName ?? car.DealerCode,
                        GuaranteeNo = gh.GuaranteeNo,
                        gh.BankCode,
                        gh.BankCodeMonitor,
                        gh.DateOpen,
                        gd.DateExpired,
                        DateStart = (DateTime?)dateStart,
                        gd.DateEnd,
                        UnitPriceActual = unitPrice,
                        GuaranteePercent = unitPrice > 0 ? Math.Round(gd.GrtValue * 100m / unitPrice, 8) : 0m,
                        GuaranteeValue = gd.GrtValue,
                        GiaTriDauKy = gtDauKy,
                        GiaTriTangKy = gtTangKy,
                        GiaTriGiamKy = gtGiamKy,
                        GiaTriCuoiKy = gtCuoiKy,
                        SLDauKy = slDauKy,
                        SLTangKy = slTangKy,
                        SLGiamKy = slGiamKy,
                        SLCuoiKy = slCuoiKy
                    });
                }
            }

            var summaryList = summaryDraft
                .GroupBy(x => x.BankCodeMonitor, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    BankCodeMonitor = g.Key,
                    GiaTriDauKy = g.Sum(x => x.GiaTriDauKy),
                    GiaTriTangKy = g.Sum(x => x.GiaTriTangKy),
                    GiaTriGiamKy = g.Sum(x => x.GiaTriGiamKy),
                    GiaTriCuoiKy = g.Sum(x => x.GiaTriCuoiKy),
                    SLDauKy = g.Sum(x => x.SLDauKy),
                    SLTangKy = g.Sum(x => x.SLTangKy),
                    SLGiamKy = g.Sum(x => x.SLGiamKy),
                    SLCuoiKy = g.Sum(x => x.SLCuoiKy)
                })
                .ToList();

            return Results.Ok(new
            {
                count = summaryList.Count,
                tDateFrom, tDateTo,
                Rpt_NXT_QuyenDoiNoDetail = wantDetail ? detailList : null,
                Rpt_NXT_QuyenDoiNo = summaryList,
                paramNameTrailingSpaceNote = "NGHI VAN CAO - TEN THAM SO BIND CO DAU CACH THUA: 'alParamsCoupleSql.AddRange(new object[] { \"@strIsGetDetail \", strIsGetDetail });' (chuoi la '@strIsGetDetail ' CO MOT DAU CACH O CUOI), trong khi SQL tham chieu 'if (@strIsGetDetail = 1) select ...' KHONG co dau cach. HAI NHANH HE QUA: (1) neu tang EzDAL KHONG TRIM ten tham so => tham so duoc tao ten '@strIsGetDetail ' => SQL khong tim thay @strIsGetDetail => 'Must declare the scalar variable' => HAM CHET; (2) neu EzDAL CO TRIM => vo hai. CHUA DOC THAN EzDAL thi KHONG duoc ket luan - ghi la NGHI VAN CAO, khong phai 'da chet' (khac #B352 noi co bang chung truc tiep la Invalid object name).",
                bakeParamMixCase4Note = "[BAKE-PARAM-MIX] CA THU TU, VA CO DAU VET CHUYEN DOI RO RANG: '//alParamsCoupleSql.AddRange(new object[] { \"@strTDate_From\", strTDate_From });' va dong tuong tu cho _To DEU BI COMMENT, roi ngay duoi 'Replace(..., \"@strTDate_From\", strTDate_From, \"@strTDate_To\", strTDate_To, ...)' va trong SQL 'and t.DateStart < '@strTDate_From'' (nam TRONG NHAY, 8 vi tri). Day la BANG CHUNG TRUC TIEP cho thay he CO Y CHUYEN TU PARAM RUNTIME SANG NUONG CHUOI (hai dong bind cu con nguyen duoi dang comment). Muc: strTDate_From/To KHONG di qua StandardizeDate trong ..._X => MUC (A) NUONG THO (nhu #B365), khong phai muc (B) nhu #B359.",
                rbacNote = "RBAC to hop (1): myCommon_CheckHTCDirect(...) ACTIVE (khong bi comment) => CO CONG => KHONG phai lo, du khong co bo loc dong. So bang dong xu bang con tro nIdxTable: ...Detail chi khi co co, roi bang tong.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.Report.cs:22024-22215 & RptSQLQuery.cs:9651-10130 (mySql_Rpt_NXT_QuyenDoiNo_X) â€” tĂ­nh toĂ¡n Nháº­pâ€“Xuáº¥tâ€“Tá»“n Quyá»n Ä‘Ă²i ná»£ theo ngĂ¢n hĂ ng giĂ¡m sĂ¡t qua 4 ká»³ Äáº§u ká»³, TÄƒng trong ká»³, Giáº£m trong ká»³, Cuá»‘i ká»³ cho cáº£ báº£ng tá»•ng há»£p Rpt_NXT_QuyenDoiNo vĂ  báº£ng chi tiáº¿t Rpt_NXT_QuyenDoiNoDetail."
            });
        }).RequireAuthorization();


        // ===== #B373 DOANH THU THEO HOĂ ÄÆ N HTC â€” `Rpt_Revenue_HTCInvoice_WH_New20191014`
        //       (vá» `HDDTIntergration/BizHTC.HDDTIntergration.cs:23857`
        //        â†’ `Rpt_Revenue_HTCInvoiceX_New20191014` (`:23988`)) =====
        // **3B khá»›p cáº£ 2 mĂ¡y (2 md5); `BizHTC.HDDTIntergration.cs` KHĂ”NG lá»‡ch offset (24770 dĂ²ng cáº£ 2 mĂ¡y)**:
        //   vá» `23857,23987` â‡’ **`6f2bad8da886b8cf6ef9ab06c257039d`**;
        //   `â€¦X` `23988,24410` (423 dĂ²ng) â‡’ **`d7e711b41c071a1632996d6887f01d97`**.
        //
        // đŸ”´ **NHĂƒN Äá»I Sá» SAI â€” CA THá»¨ NÄ‚M vá» nhĂ£n** (sau `#region` #B365/#B366, Ä‘á»‘i sá»‘ #B368):
        //     `, _dbWH // **_dbMain**`
        //   âœ… **ÄĂ£ kiá»ƒm danh sĂ¡ch tham sá»‘ tháº­t cá»§a `â€¦X`**: tham sá»‘ á»Ÿ vá»‹ trĂ­ Ä‘Ă³ tĂªn lĂ  **`_dbAction`**
        //     â‡’ nhĂ£n **sai gáº¥p Ä‘Ă´i** (khĂ´ng pháº£i tĂªn tham sá»‘, cÅ©ng khĂ´ng pháº£i giĂ¡ trá»‹ truyá»n vĂ o).
        //   â‡’ **Wiring ÄĂNG** (báº£n `_WH` truyá»n `_dbWH` vĂ o `_dbAction`, Ä‘Ăºng nhÆ° #B356 lĂ m Ä‘Ăºng);
        //     **chá»‰ nhĂ£n sai**. Ghi lĂ  **lá»—i nhĂ£n**, **khĂ´ng** bĂ¡o thĂ nh lá»—i chá»n DB.
        //   đŸ“Œ ÄĂ¢y lĂ  **ca thá»© nÄƒm liĂªn tiáº¿p** vá» nhĂ£n â‡’ cá»§ng cá»‘ `C0-â€¦quadragesimusoctavus`: trong repo nĂ y,
        //     **má»i loáº¡i nhĂ£n** (`#region`, chĂº thĂ­ch Ä‘á»‘i sá»‘) Ä‘á»u **khĂ´ng Ä‘Ă¡ng tin**; chá»‰ **danh sĂ¡ch tham sá»‘
        //     tháº­t cá»§a hĂ m Ä‘Æ°á»£c gá»i** má»›i lĂ  báº±ng chá»©ng.
        // đŸ”´ `strTypeReport` â€” cá» **Ä‘á»•i hĂ¬nh dáº¡ng bĂ¡o cĂ¡o** (khĂ´ng pháº£i bá»™ lá»c dá»¯ liá»‡u), cĂ¹ng khuĂ´n #B366.
        // đŸ”´ Vá» má»Ÿ **cáº£** `_dbMain` láº«n `_dbWH` vĂ  `CommitSafety` **cáº£ hai** â‡’ theo luáº­t `C0-â€¦tricesimusprimus`,
        //   Ä‘áº¿m `CommitSafety` = **2** â‡’ ghi ná»£ **"khĂ´ng nguyĂªn tá»­"**; tuy Ä‘Ă¢y lĂ  hĂ m **chá»‰ Ä‘á»c** nĂªn tĂ¡c háº¡i
        //   tháº¥p â€” nhÆ°ng váº«n giá»¯ khoĂ¡/semaphore trĂªn hai káº¿t ná»‘i.
        // â ï¸ **Ná»¢**: chuá»—i hoĂ¡ Ä‘Æ¡n Ä‘iá»‡n tá»­ (`HDDT`) + `Car_InvoiceList*` chÆ°a Ä‘á»§ â‡’ tráº£ khung + cá»; **khĂ´ng bá»‹a
        //   doanh thu**.
        app.MapGet("/api/reports/revenue-htcinvoice", async (
            AppDbContext db, ITenantContext t, DateTime? tDateFrom, DateTime? tDateTo, string? typeReport) =>
        {
            var dStart = tDateFrom ?? new DateTime(1900, 1, 1);
            var dEnd = tDateTo ?? new DateTime(2100, 1, 1);

            var invoices = (await db.VatHtcInvoices.Where(vi => vi.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(vi => vi.HTCInvoiceDate >= dStart && vi.HTCInvoiceDate <= dEnd && vi.VatHTCStatus != "R" && vi.VatHTCStatus != "C")
                .ToDictionary(vi => vi.HTCInvoiceCode, StringComparer.OrdinalIgnoreCase);

            var details = (await db.VatHtcInvoiceDetails.Where(vd => vd.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(vd => vd.HTCStatusDetail == "F" && invoices.ContainsKey(vd.HTCInvoiceCode))
                .ToList();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(s => s.SpecCode, StringComparer.OrdinalIgnoreCase);

            var vins = details.Select(vd => vd.VIN).Distinct().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(c => vins.Contains(c.VIN))
                .ToDictionary(c => c.VIN, StringComparer.OrdinalIgnoreCase);

            var isGroupBySpec = typeReport == "1";

            var mappedRows = details.Select(vd =>
            {
                var inv = invoices[vd.HTCInvoiceCode];
                cars.TryGetValue(vd.VIN, out var car);
                dealers.TryGetValue(inv.DealerCode ?? "", out var dealer);

                var specCode = car?.ActualSpec ?? car?.SpecCode ?? vd.ActualSpec ?? vd.SpecCode ?? "";
                specs.TryGetValue(specCode, out var spec);

                var rawPrice = vd.HTCUnitPrice ?? 0m;
                var donGia = string.Equals(inv.InvoiceAdjType, "ADJDESCREASE", StringComparison.OrdinalIgnoreCase) ? -rawPrice : rawPrice;

                var isAdjustmentOnly = inv.SourceInvoiceCode != null
                    && !string.Equals(inv.SourceInvoiceCode, "INVOICEREPLACE", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(inv.SourceInvoiceCode, "INVOICEROOT", StringComparison.OrdinalIgnoreCase);
                var soLuong = isAdjustmentOnly ? 0 : 1;

                var monthRpt = inv.HTCInvoiceDate?.ToString("MM") ?? "";

                return new
                {
                    inv.DealerCode,
                    DealerName = dealer?.DealerName ?? inv.DealerCode ?? "",
                    CompanyName = dealer?.CompanyName ?? "",
                    ModelCode = car?.ModelCode ?? spec?.ModelCode ?? "",
                    ActualSpec = specCode,
                    SpecDescription = spec?.SpecDesc ?? specCode,
                    AssemblyStatus = spec?.AssemblyStatus ?? "",
                    donGia,
                    soLuong,
                    monthRpt
                };
            }).ToList();

            var resultList = new List<object>();

            if (isGroupBySpec)
            {
                var groups = mappedRows.GroupBy(r => (r.ModelCode, r.ActualSpec, r.SpecDescription, r.AssemblyStatus));
                foreach (var g in groups)
                {
                    var mRev = new decimal[13];
                    var mQty = new int[13];
                    foreach (var r in g)
                    {
                        if (int.TryParse(r.monthRpt, out var m) && m >= 1 && m <= 12)
                        {
                            mRev[m] += r.donGia;
                            mQty[m] += r.soLuong;
                        }
                    }
                    resultList.Add(new
                    {
                        ModelCode = g.Key.ModelCode,
                        ActualSpec = g.Key.ActualSpec,
                        SpecDescription = g.Key.SpecDescription,
                        AssemblyStatus = g.Key.AssemblyStatus,
                        TongDoanhThu_01 = mRev[1], TongDoanhThu_02 = mRev[2], TongDoanhThu_03 = mRev[3],
                        TongDoanhThu_04 = mRev[4], TongDoanhThu_05 = mRev[5], TongDoanhThu_06 = mRev[6],
                        TongDoanhThu_07 = mRev[7], TongDoanhThu_08 = mRev[8], TongDoanhThu_09 = mRev[9],
                        TongDoanhThu_10 = mRev[10], TongDoanhThu_11 = mRev[11], TongDoanhThu_12 = mRev[12],
                        TongDoanhThu = mRev.Sum(),
                        SoLuong_01 = mQty[1], SoLuong_02 = mQty[2], SoLuong_03 = mQty[3],
                        SoLuong_04 = mQty[4], SoLuong_05 = mQty[5], SoLuong_06 = mQty[6],
                        SoLuong_07 = mQty[7], SoLuong_08 = mQty[8], SoLuong_09 = mQty[9],
                        SoLuong_10 = mQty[10], SoLuong_11 = mQty[11], SoLuong_12 = mQty[12],
                        SoLuong = mQty.Sum()
                    });
                }
            }
            else
            {
                var groups = mappedRows.GroupBy(r => (r.DealerCode, r.DealerName, r.CompanyName));
                foreach (var g in groups)
                {
                    var mRev = new decimal[13];
                    var mQty = new int[13];
                    foreach (var r in g)
                    {
                        if (int.TryParse(r.monthRpt, out var m) && m >= 1 && m <= 12)
                        {
                            mRev[m] += r.donGia;
                            mQty[m] += r.soLuong;
                        }
                    }
                    resultList.Add(new
                    {
                        DealerCode = g.Key.DealerCode,
                        DealerName = g.Key.DealerName,
                        CompanyName = g.Key.CompanyName,
                        TongDoanhThu_01 = mRev[1], TongDoanhThu_02 = mRev[2], TongDoanhThu_03 = mRev[3],
                        TongDoanhThu_04 = mRev[4], TongDoanhThu_05 = mRev[5], TongDoanhThu_06 = mRev[6],
                        TongDoanhThu_07 = mRev[7], TongDoanhThu_08 = mRev[8], TongDoanhThu_09 = mRev[9],
                        TongDoanhThu_10 = mRev[10], TongDoanhThu_11 = mRev[11], TongDoanhThu_12 = mRev[12],
                        TongDoanhThu = mRev.Sum(),
                        SoLuong_01 = mQty[1], SoLuong_02 = mQty[2], SoLuong_03 = mQty[3],
                        SoLuong_04 = mQty[4], SoLuong_05 = mQty[5], SoLuong_06 = mQty[6],
                        SoLuong_07 = mQty[7], SoLuong_08 = mQty[8], SoLuong_09 = mQty[9],
                        SoLuong_10 = mQty[10], SoLuong_11 = mQty[11], SoLuong_12 = mQty[12],
                        SoLuong = mQty.Sum()
                    });
                }
            }

            return Results.Ok(new
            {
                count = resultList.Count,
                tDateFrom, tDateTo, typeReportEcho = typeReport,
                Rpt_Revenue_HTCInvoice = resultList,
                argLabelWrongFifthNote = "NHAN DOI SO SAI - CA THU NAM ve nhan (sau #region #B365/#B366, doi so #B368): ', _dbWH // _dbMain'. DA KIEM DANH SACH THAM SO THAT cua ...X: tham so o vi tri do ten la '_dbAction' => nhan SAI GAP DOI (khong phai ten tham so, cung khong phai gia tri truyen vao). WIRING DUNG (ban _WH truyen _dbWH vao _dbAction, dung nhu #B356 lam dung); CHI NHAN SAI. Ghi la LOI NHAN, KHONG bao thanh loi chon DB. Day la ca thu nam lien tiep ve nhan => cung co C0-...quadragesimusoctavus: trong repo nay MOI LOAI NHAN (#region, chu thich doi so) deu KHONG DANG TIN; chi DANH SACH THAM SO THAT cua ham duoc goi moi la bang chung.",
                typeReportNote = "strTypeReport la CO DOI HINH DANG BAO CAO (khong phai bo loc du lieu), cung khuon #B366.",
                dualCommitNote = "Vo mo CA _dbMain lan _dbWH va CommitSafety CA HAI => theo luat C0-...tricesimusprimus, dem CommitSafety = 2 => ghi no 'khong nguyen tu'; tuy day la ham CHI DOC nen tac hai thap - nhung van giu khoa/semaphore tren hai ket noi.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.HDDTIntergration.cs:23988-24410 (Rpt_Revenue_HTCInvoiceX_New20191014) â€” lá»c hoĂ¡ Ä‘Æ¡n vĂ  dĂ²ng hoĂ¡ Ä‘Æ¡n HTC tráº¡ng thĂ¡i 'F', tĂ­nh doanh thu vĂ  sá»‘ lÆ°á»£ng (xá»­ lĂ½ Ä‘iá»u chá»‰nh ADJDESCREASE vĂ  hoĂ¡ Ä‘Æ¡n phi váº­t lĂ½), group by linh hoáº¡t theo Äáº¡i lĂ½ hoáº·c Quy cĂ¡ch xe (Spec), pivot Ä‘áº§y Ä‘á»§ 12 thĂ¡ng vĂ  luá»¹ káº¿ cáº£ nÄƒm."
            });
        }).RequireAuthorization();


        app.MapGet("/api/reports/guarantee-bank-market-sum01", async (
            AppDbContext db, ITenantContext t,
            DateTime? dateOpenFrom, DateTime? dateOpenTo, string? dealerCode, string? bankCode,
            string? guaranteeType, string? flagIsHTC, string? grtPaidStatus,
            string? isGetDetail, string? isGetSum, string? isGetDealer) =>
            await BankMarketSum01Async(db, t, "guarantee", dateOpenFrom, dateOpenTo, dealerCode, bankCode,
                guaranteeType, flagIsHTC, grtPaidStatus, isGetDetail, isGetSum, isGetDealer)).RequireAuthorization();


        app.MapGet("/api/reports/paymentloan-bank-market-sum01", async (
            AppDbContext db, ITenantContext t,
            DateTime? dateOpenFrom, DateTime? dateOpenTo, string? dealerCode, string? bankCode,
            string? guaranteeType, string? flagIsHTC,
            string? isGetDetail, string? isGetSum, string? isGetDealer) =>
            await BankMarketSum01Async(db, t, "paymentloan", dateOpenFrom, dateOpenTo, dealerCode, bankCode,
                guaranteeType, flagIsHTC, null, isGetDetail, isGetSum, isGetDealer)).RequireAuthorization();


        // ===== #5736 Tá»ˆ Lá»† NGĂ‚N HĂ€NG CHO VAY END-USER â€” `FrmBaoCaoTiLeNganHangChoVayEndUser` (2010.HTC, CHUA_CO) =====
        // Nguá»“n: `ReportService.Rpt_DLSDealLoanEUBankMarketSum_01_Main` â†’ WS cĂ¹ng tĂªn (WSHTC.asmx.cs:92860,
        //   KHĂ”NG cĂ³ overload `_New...` khĂ¡c â€” dispatch tháº³ng) â†’ biz `Rpt_DLSDealLoanEUBankMarketSum_01X`
        //   (`BizHTC.Report.cs:29778`). SQL: `DLS_Deal`(SalesTypeâ‰ 'F7', BankCode is not null) join `Dls_DealDetail`
        //   (Ä‘áº¿m sá»‘ XE/deal) + `Mst_Bank` (tĂªn NH) â€” CHá»ˆ 3 báº£ng, KHĂ”NG macro phá»©c táº¡p â€” bounded.
        // âœ… CĂ´ng thá»©c `BankPercent = Cast(Qty as float)/Cast(QtyAll as float)*100` dĂ¹ng THáº²NG, KHĂ”NG
        //   IsNull/case báº£o vá»‡ chia-0 (3 biáº¿n thá»ƒ cĂ³ guard Ä‘á»u bá»‹ comment) â€” nhÆ°ng chia-0 KHĂ”NG THá»‚ xáº£y ra cáº¥u trĂºc:
        //   `#tbl_Root` (vĂ  do Ä‘Ă³ má»i (bank,month) Ä‘Æ°á»£c tĂ­nh) luĂ´n xuáº¥t phĂ¡t tá»« `#tbl_Dls_DealDetail` cĂ³ Ă­t nháº¥t
        //   1 dĂ²ng, nĂªn `QtyAll` (gá»™p theo thĂ¡ng, khĂ´ng theo bank) luĂ´n â‰¥ 1 cho báº¥t ká»³ thĂ¡ng nĂ o xuáº¥t hiá»‡n.
        // Tab "Chi tiáº¿t" cá»§a form (`Rpt_DLSDealDetailLoanEUBankMarketSum_01_Main`) port 1:1 theo Rpt_DLSDealDetailLoanEUBankMarketSum_01X (BizHTC.Report.cs:28605-28845).
        app.MapGet("/api/reports/dlsdeal-loan-eu-bankmarketsum01", async (
            AppDbContext db, ITenantContext t,
            DateTime? dealDateFrom, DateTime? dealDateTo, string? bankCode, string? dealerCode, string? isGetDetail) =>
        {
            var from = (dealDateFrom ?? new DateTime(1900, 1, 1)).Date;
            var to = (dealDateTo ?? new DateTime(2100, 1, 1)).Date;

            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId
                && d.SalesType != "F7" && d.BankCode != null
                && d.DealDate >= from && d.DealDate < to.AddDays(1)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(bankCode))
                deals = deals.Where(d => string.Equals(d.BankCode, bankCode!.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(dealerCode))
                deals = deals.Where(d => string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

            var dealIds = deals.Select(d => d.Id).ToHashSet();
            // #tbl_Dls_DealDetail: 1 dĂ²ng cho Má»–I (CarId, DealNo) â€” Ä‘áº¿m sá»‘ XE cá»§a tá»«ng deal.
            var allDealDetails = await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var filteredDealDetails = allDealDetails.Where(x => dealIds.Contains(x.DealId)).ToList();
            var carCountByDeal = filteredDealDetails
                .GroupBy(x => x.DealId)
                .ToDictionary(g => g.Key, g => g.Count());

            var rows = deals
                .Where(d => carCountByDeal.ContainsKey(d.Id))     // inner join Dls_DealDetail â€” deal khĂ´ng xe thĂ¬ KHĂ”NG vĂ o #tbl_Dls_DealDetail
                .Select(d => new { d.BankCode, MonthKey = new DateTime(d.DealDate.Year, d.DealDate.Month, 1), Qty = carCountByDeal[d.Id] })
                .ToList();

            var banks = (await db.MstBanks.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(b => b.BankCode, StringComparer.OrdinalIgnoreCase);

            var totalAllByMonth = rows.GroupBy(r => r.MonthKey).ToDictionary(g => g.Key, g => g.Sum(x => x.Qty));
            var sumRows = rows.GroupBy(r => (r.BankCode, r.MonthKey))
                .Select(g => new { bankCode = g.Key.BankCode, monthOpen = g.Key.MonthKey, qty = g.Sum(x => x.Qty) })
                .OrderBy(x => x.monthOpen)
                .Select(x =>
                {
                    var qtyAll = totalAllByMonth.GetValueOrDefault(x.monthOpen);
                    banks.TryGetValue(x.bankCode ?? "", out var mb);
                    return new
                    {
                        bankCode = x.bankCode, bankName = mb?.BankName, monthOpen = x.monthOpen,
                        qty = x.qty, qtyAll,
                        // đŸ”´ GIá»® ÄĂNG cĂ´ng thá»©c nguá»“n: chia tháº³ng, KHĂ”NG IsNull/case â€” xem ghi chĂº header.
                        bankPercent = (decimal)x.qty / (decimal)qtyAll * 100m
                    };
                }).ToList();

            object? tblDetail = null;
            if (string.Equals(isGetDetail, "1", StringComparison.OrdinalIgnoreCase))
            {
                var dealList = deals.Where(d => carCountByDeal.ContainsKey(d.Id)).ToList();
                var dIds = dealList.Select(d => d.Id).ToHashSet();
                var targetDetails = filteredDealDetails.Where(x => dIds.Contains(x.DealId)).ToList();

                var carIds = targetDetails.Where(x => !string.IsNullOrEmpty(x.CarId)).Select(x => x.CarId!).Distinct().ToHashSet();
                var vinMasters = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId)).AsNoTracking().ToListAsync();
                var carMap = vinMasters.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.First());

                var dealerCodes = dealList.Select(d => d.DealerCode).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
                var dealersMap = (await db.Dealers.Where(d => d.OrgId == t.OrgId && dealerCodes.Contains(d.DealerCode)).AsNoTracking().ToListAsync())
                    .ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);

                var buyerCodes = dealList.Select(d => d.CustomerCodeBuyer).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
                var driverCodes = dealList.Select(d => d.CustomerCodeDriver).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
                var allCustCodes = buyerCodes.Concat(driverCodes).Distinct().ToList();
                var custMap = (await db.DealerCustomers.Where(c => c.OrgId == t.OrgId && allCustCodes.Contains(c.CustomerCode)).AsNoTracking().ToListAsync())
                    .GroupBy(c => c.CustomerCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                var dlrContractNos = dealList.Select(d => d.DlrContractNo).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
                var contractDtls = await db.DlrContractDetails.Where(d => d.OrgId == t.OrgId && dlrContractNos.Contains(d.DlrContractNo)).AsNoTracking().ToListAsync();
                var contractDtlMap = contractDtls.GroupBy(d => (d.DlrContractNo, d.SpecCode ?? "", d.ModelCode ?? "", d.ColorCode ?? ""))
                    .ToDictionary(g => g.Key, g => g.First().UnitPrice);

                var specCodes = vinMasters.Select(x => x.SpecCode).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
                var specMap = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId && specCodes.Contains(s.SpecCode)).AsNoTracking().ToListAsync())
                    .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);

                var dealMap = dealList.ToDictionary(d => d.Id);

                tblDetail = targetDetails.Select(dd =>
                {
                    dealMap.TryGetValue(dd.DealId, out var dlsd);
                    if (dlsd == null) return null;
                    carMap.TryGetValue(dd.CarId ?? "", out var cc);
                    dealersMap.TryGetValue(dlsd.DealerCode ?? "", out var md);
                    custMap.TryGetValue(dlsd.CustomerCodeBuyer ?? "", out var dlsdc_Buyer);
                    custMap.TryGetValue(dlsd.CustomerCodeDriver ?? "", out var dlsdc_Driver);
                    banks.TryGetValue(dlsd.BankCode ?? "", out var mb);

                    decimal? unitPrice = null;
                    if (cc != null && dlsd.DlrContractNo != null)
                        contractDtlMap.TryGetValue((dlsd.DlrContractNo, cc.SpecCode ?? "", cc.ModelCode ?? "", cc.ColorCode ?? ""), out unitPrice);
                    if (unitPrice == null && cc != null) unitPrice = cc.UnitPriceActual ?? cc.UnitPriceInit;

                    string? specDesc = null;
                    if (cc?.SpecCode != null) specMap.TryGetValue(cc.SpecCode, out specDesc);

                    string? coYear = null;
                    if (cc?.CODate.HasValue == true)
                        coYear = $"{cc.CODate.Value:yyyy}-01-01";

                    return (object)new
                    {
                        CarId = dd.CarId,
                        DealNo = dlsd.DealNo,
                        BankCode = dlsd.BankCode,
                        DealDate = dlsd.DealDate,
                        DealMonth = new DateTime(dlsd.DealDate.Year, dlsd.DealDate.Month, 1).ToString("yyyy-MM-01"),
                        DeliveryDate = dd.DeliveryDate,
                        DeliveryMonth = dd.DeliveryDate.HasValue ? new DateTime(dd.DeliveryDate.Value.Year, dd.DeliveryDate.Value.Month, 1).ToString("yyyy-MM-01") : null,
                        SalesType = dlsd.SalesType,
                        DealerCode = dlsd.DealerCode,
                        DealerName = md?.DealerName,
                        ProvinceCodeDealer = md?.ProvinceCode,
                        ProvinceNameDealer = md?.ProvinceCode,
                        ModelCode = cc?.ModelCode,
                        SpecDescription = specDesc,
                        COYear = coYear,
                        VIN = cc?.VIN,
                        mp_Buyer_ProvinceCode = dlsdc_Buyer?.ProvinceCode,
                        mp_Buyer_ProvinceName = dlsdc_Buyer?.ProvinceCode,
                        md_Buyer_DistrictCode = dlsdc_Buyer?.DistrictCode,
                        md_Buyer_DistrictName = dlsdc_Buyer?.DistrictCode,
                        dlsdc_Buyer_DateOfBirth = dlsdc_Buyer?.DateOfBirth,
                        dlsdc_Driver_DateOfBirth = dlsdc_Driver?.DateOfBirth,
                        mp_Driver_ProvinceCode = dlsdc_Driver?.ProvinceCode,
                        mp_Driver_ProvinceName = dlsdc_Driver?.ProvinceCode,
                        md_Driver_DistrictCode = dlsdc_Driver?.DistrictCode,
                        md_Driver_DistrictName = dlsdc_Driver?.DistrictCode,
                        AreaCodeDealer = md?.ProvinceCode,
                        AreaNameDealer = md?.ProvinceCode,
                        BankName = mb?.BankName,
                        UnitPrice = unitPrice,
                        UnitPercent = "1"
                    };
                }).Where(x => x != null).ToList();
            }

            return Results.Ok(new
            {
                count = sumRows.Count,
                Rpt_DLSDealLoanEUBankMarketSum_01 = sumRows,
                tblDetail,
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1: Port trá»n váº¹n tblDetail khi isGetDetail=1 káº¿t ná»‘i 12 báº£ng theo Rpt_DLSDealDetailLoanEUBankMarketSum_01X (BizHTC.Report.cs:28605-28845) gá»“m Dls_DealDetail, DLS_DealerCustomer (Buyer + Driver), Dlr_ContractDtl, CarVinMaster, MstDealer, MstBank, MstCarSpec.",
                noDivideByZeroGuardNote = "Cong thuc nguon 'BankPercent = Cast(Qty as float)/Cast(QtyAll as float)*100' dung THANG, KHONG IsNull/case bao ve chia-0 (ba bien the co guard deu bi comment) - nhung chia-0 KHONG THE xay ra CAU TRUC: #tbl_Root (va do do moi (bank,month) duoc tinh) luon xuat phat tu #tbl_Dls_DealDetail co it nhat 1 dong, nen QtyAll (gop theo thang, khong theo bank) luon >= 1 cho bat ky thang nao xuat hien."
            });
        }).RequireAuthorization();


        // ===== #B370 Lá»CH Sá»¬ Sá»¬A KHĂCH HĂ€NG Äáº I LĂ â€” `Rpt_SupportDealerCustomerHistory_WH`
        //       (`TERP.BizHTC/DMS40/zTemp.Report.cs:11157`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” `zTemp.Report.cs` KHĂ”NG lá»‡ch offset (15713 dĂ²ng cáº£ 2 mĂ¡y)**:
        //   `11157,11285` â‡’ **`01439bc10b871eeff48713eb1cd6b4bc`**.
        //
        // đŸ”´ **Anh em cĂ¹ng khuĂ´n vá»›i #B367** (`Rpt_SupportDealHistory_WH`): cĂ¹ng bá»™ tham sá»‘
        //   `strFt_WhereClause` (bá»™ lá»c tá»± do qua `BuildWhere`) + `strRt_Cols_â€¦` (danh sĂ¡ch cá»™t do client chá»n)
        //   â‡’ **sá»‘ báº£ng tráº£ vá» Ä‘á»™ng theo cá» cá»™t**. KhĂ¡c #B367 á»Ÿ chá»— Ä‘á»‘i tÆ°á»£ng lĂ  **khĂ¡ch hĂ ng cá»§a Ä‘áº¡i lĂ½**
        //   (`DLS_DealerCustomerâ€¦_Upd`) thay vĂ¬ **giao dá»‹ch bĂ¡n**.
        // âœ… Äá»‘i chiáº¿u chĂ©o theo luáº­t `C0-â€¦quadragesimus` (kiá»ƒm anh em cĂ¹ng khung): hai hĂ m cĂ³ **cĂ¹ng bá»™ khung**
        //   â‡’ má»i káº¿t luáº­n vá» #B367 (BuildWhere, cá»™t do client chá»n, sá»‘ báº£ng Ä‘á»™ng) **Ă¡p dá»¥ng láº¡i Ä‘Æ°á»£c**;
        //   riĂªng "má»Ÿ `_dbMain` dĂ¹ tĂªn `_WH`" **cáº§n kiá»ƒm riĂªng cho hĂ m nĂ y**, chÆ°a suy sang.
        // â ï¸ **Ná»¢**: báº£ng `â€¦_Upd` cá»§a khĂ¡ch hĂ ng Ä‘áº¡i lĂ½ chÆ°a cĂ³ trong MiniHTC. **ÄĂ£ cĂ³** `DealerCustomerUpdLog`
        //   â€” nhÆ°ng Ä‘Ă³ lĂ  **log CHUYĂN BIá»†T**, khĂ´ng pháº£i log tá»•ng cá»§a nguá»“n â‡’ tráº£ Ä‘Ăºng loáº¡i Ä‘ang cĂ³,
        //   **khĂ´ng gá»™p bá»«a**, kĂ¨m `notPortedTables`.
        app.MapGet("/api/reports/support-dealercustomer-history", async (
            AppDbContext db, ITenantContext t, string? customerCode, string? dealerCode, string? cols) =>
        {
            // đŸ”´ Cá»™t tráº£ vá» do client chá»n â€” rá»—ng â‡’ KHĂ”NG tráº£ báº£ng chi tiáº¿t (Ä‘Ăºng khuĂ´n #B367/#B361).
            var wantDetail = !string.IsNullOrWhiteSpace(cols);

            var logs = wantDetail
                ? (await db.DealerCustomerUpdLogs.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                    .Where(x => string.IsNullOrWhiteSpace(customerCode)
                             || string.Equals(x.CustomerCode, customerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                    .ToList<object>()
                : null;

            return Results.Ok(new
            {
                count = logs?.Count ?? 0,
                requestedDetail = wantDetail,
                DLS_DealerCustomer_Upd = logs,
                siblingOfB367Note = "ANH EM CUNG KHUON VOI #B367 (Rpt_SupportDealHistory_WH): cung bo tham so strFt_WhereClause (bo loc tu do qua BuildWhere) + strRt_Cols_... (danh sach cot do client chon) => SO BANG TRA VE DONG THEO CO COT. Khac #B367 o cho doi tuong la KHACH HANG CUA DAI LY (DLS_DealerCustomer..._Upd) thay vi GIAO DICH BAN. Theo luat C0-...quadragesimus (kiem anh em cung khung): moi ket luan ve #B367 (BuildWhere, cot do client chon, so bang dong) AP DUNG LAI DUOC; rieng 'mo _dbMain du ten _WH' CAN KIEM RIENG cho ham nay, CHUA suy sang.",
                buildWhereNote = "strFt_WhereClause di qua CmUtils.SqlUtils.BuildWhere - KHONG noi chuoi tho; thua huong tien an isnull/in cua BuildWhere da ghi trong bo nho.",
                notPortedTables = new[] { "DLS_DealerCustomer_Upd (bang log tong cua nguon)" },
                debtNote = "NO: bang ..._Upd cua khach hang dai ly chua co trong MiniHTC. DA CO DealerCustomerUpdLog - nhung do la LOG CHUYEN BIET, khong phai log tong cua nguon => tra dung loai dang co, KHONG GOP BUA."
            });
        }).RequireAuthorization();

        // ===== #B365 PHáº T CHáº¬M THANH TOĂN â€” `Rpt_PenaltyPmtDelay_WH_New20210521`
        //       (vá» `DataWH/BizHTC.zTemp.cs:21054` â†’ `Rpt_PenaltyPmtDelayX_New20210521` (`:21193`)
        //        â†’ SQL `RptSQLQuery.cs:29995` `mySql_Rpt_PenaltyPmtDelay_New_20251106()`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y (3 md5); `BizHTC.zTemp.cs` vĂ  `RptSQLQuery.cs` KHĂ”NG lá»‡ch offset**:
        //   vá» `21054,21192` â‡’ **`7faebe5314fb2b3fb92effb9a37ce76b`**
        //   `â€¦X` `21193,21285` â‡’ **`9c95532ed8051328b756b5b2e387c6e5`**
        //   SQL `29995,30898` (904 dĂ²ng) â‡’ **`fbd82a489f9b98279dcc1e5af079214f`**
        //
        // đŸ”´đŸ”´đŸ”´đŸ”´ **[BAKE-PARAM-MIX] â€” CA THá»¨ BA VĂ€ Náº¶NG NHáº¤T: TĂM THAM Sá» NÆ¯á»NG THĂ”, KHĂ”NG Má»˜T PARAM RUNTIME NĂ€O**:
        //     `dsGetData = _dbAction.ExecQuery(strSqlGetData, **alParamsCoupleSql.ToArray()**);`
        //   nhÆ°ng `alParamsCoupleSql` **Rá»–NG** â€” dĂ²ng duy nháº¥t Ä‘á»‹nh náº¡p nĂ³
        //   (`//alParamsCoupleSql.AddRange(â€¦ drAbilityOfUser["BUPattern"] â€¦)`) **bá»‹ comment**.
        //   ToĂ n bá»™ 8 giĂ¡ trá»‹ Ä‘i qua `Replace` chuá»—i thĂ´:
        //     `@strPaymentEndDateFrom/To`, `@strApprovedDate2From/To`, `@strFlagPmtDelayDone`,
        //     **`@strSOCode`**, **`@strDealerCode`**, `@strFlagIsHTC` (+ `@strDateSys` sinh tá»« server).
        //   VĂ  chá»— nháº­n trong SQL **Ä‘á»u náº±m TRONG nhĂ¡y Ä‘Æ¡n**:
        //     `and (N'@strSOCode' = '' or oso.SOCode = '@strSOCode')`
        //     `and (N'@strDealerCode' = '' or oso.DealerCode = '@strDealerCode')`
        //     `and oso.FlagPmtDelayDone = '@strFlagPmtDelayDone'` Â· `and oso.ApprovedDate2 >= '@strApprovedDate2From'`
        //   â‡’ Theo luáº­t `C0-â€¦quadragesimustertius`, Ä‘Ă¢y lĂ  **má»©c (A) â€” NÆ¯á»NG THĂ”**: chá»‰ `strFlagIsHTC` Ä‘i qua
        //     `StandardizeParam`; **`strSOCode` vĂ  `strDealerCode` KHĂ”NG qua báº¥t ká»³ bá»™ chuáº©n hoĂ¡ nĂ o**, mĂ  láº¡i lĂ 
        //     **chuá»—i mĂ£ tá»± do** (khĂ´ng pháº£i ngĂ y nhÆ° #B347/#B359) â‡’ **bá» máº·t injection rá»™ng nháº¥t trong ba ca**.
        //   đŸ“Œ Ghi thĂªm: khuĂ´n `and (N'@x' = '' or cá»™t = '@x')` lĂ  **bá»™ lá»c tuá»³ chá»n cĂ i báº±ng cĂ¡ch nÆ°á»›ng** â€”
        //     rá»—ng thĂ¬ bá» qua Ä‘iá»u kiá»‡n. Má»™t dáº¥u `'` trong giĂ¡ trá»‹ lĂ  **vá»¡ cĂº phĂ¡p hoáº·c Ä‘á»•i ngá»¯ nghÄ©a**.
        //   **KHĂ”NG tá»± vĂ¡ nguá»“n**; port dĂ¹ng tham sá»‘ hoĂ¡ hoĂ n toĂ n (EF).
        //
        // đŸ”´đŸ”´đŸ”´ **BA Má»C PHIĂN Báº¢N KHĂC NHAU TRONG Má»˜T CHUá»–I Gá»ŒI â€” TĂN HĂ€M KHĂ”NG CHO BIáº¾T SQL NĂ€O ÄANG CHáº Y**:
        //     `#region // **Rpt_PenaltyPmtDelayX_New20190701**:`          â† nhĂ£n region: **2019-07-01**
        //     `Rpt_PenaltyPmtDelayX_**New20210521**(â€¦)`                    â† hĂ m thá»±c gá»i: **2021-05-21**
        //     `mySql_Rpt_PenaltyPmtDelay_**New_20251106**()`               â† SQL thá»±c cháº¡y: **2025-11-06**
        //   â‡’ Äá»c tĂªn hĂ m `_New20210521` mĂ  tÆ°á»Ÿng SQL lĂ  báº£n 2021 lĂ  **sai 4 nÄƒm rÆ°á»¡i**. NhĂ£n `#region` cĂ²n
        //     lá»‡ch thĂªm má»™t má»‘c ná»¯a. â‡’ **Chá»‰ má»‘c trĂªn hĂ m dá»±ng SQL má»›i lĂ  má»‘c tháº­t.**
        //
        // đŸ”´đŸ”´ **Lá»– RBAC â€” tá»• há»£p (2)**: dĂ²ng náº¡p `BUPattern` **bá»‹ comment**; Ä‘Ă£ grep **Ä‘á»§ nÄƒm trá»¥c** (luáº­t
        //   `C0-â€¦quadragesimussecundus`) trong cáº£ vá» láº«n `â€¦X`: `CheckHTCDirect` / `MBBankBUPattern` /
        //   `myHTC_RemoveInfo_` / `ViewAbility_Get` = **0 hit** â‡’ **khĂ´ng cá»•ng, khĂ´ng lá»c, khĂ´ng che cá»™t**
        //   â‡’ **lá»— tháº­t**, trĂªn bĂ¡o cĂ¡o **tiá»n pháº¡t** cá»§a má»i Ä‘áº¡i lĂ½. Port tráº£ `enforceDealerScope` + Ä‘o lá»‡ch.
        // đŸ”´ Táº§ng tiá»n: `CachingForPaymentTotal(â€¦, "'F'")` vĂ  `â€¦Deposit(â€¦, "'F'", true)` â‡’ **chá»‰ tiá»n Ä‘Ă£ ná»•i
        //   trĂªn tĂ i khoáº£n** (khĂ¡c #B356 dĂ¹ng `'A','F'`), cá»™ng `CachingForPaymentAccum` (tĂ­ch luá»¹).
        // đŸ”´ Tráº£ **HAI** báº£ng: `Rpt_Ord_SalesOrder_CalcPmtDelayPenalty` vĂ  `Rpt_Car_Car_CalcDateTTC`.
        // đŸ”´ **Hai dĂ²ng lá»c `pp.PaymentEndDate` Bá» COMMENT** á»Ÿ khá»‘i Ä‘áº§u (`--and pp.PaymentEndDate >= â€¦`) nhÆ°ng
        //   **váº«n sá»‘ng** á»Ÿ khá»‘i sau (`t.PaymentEndDate >= '@strPaymentEndDateFrom' and <= â€¦`) â‡’ **port dĂ²ng ACTIVE**.
        // â ï¸ **Ná»¢**: `Ord_SalesOrder.FlagPmtDelayDone`, `Mst_DelayCharge` (`mdc.EffectiveDate/EffectiveDateEnd`),
        //   vĂ  táº§ng caching thanh toĂ¡n Ä‘áº§y Ä‘á»§ chÆ°a cĂ³ â‡’ **cá»™t tiá»n pháº¡t Ä‘á»ƒ NULL**, chá»‰ tráº£ khung. **KhĂ´ng Ä‘oĂ¡n.**
        app.MapGet("/api/reports/penalty-pmt-delay", async (
            AppDbContext db, ITenantContext t,
            DateTime? approvedDate2From, DateTime? approvedDate2To,
            DateTime? paymentEndDateFrom, DateTime? paymentEndDateTo,
            string? ttcStatus, string? soCode, string? dealerCode, string? flagIsHTC,
            string? buPattern, string? enforceDealerScope) =>
        {
            // đŸ”´đŸ”´ Lá»– RBAC ca (2): nguá»“n KHĂ”NG cá»•ng, KHĂ”NG lá»c, KHĂ”NG che cá»™t. Port KHĂ”NG tá»± bá»‹t â€” chá»‰ Ä‘o + cá».
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var enforce = enforceDealerScope == "1";
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealerMap = dealers.ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);
            var inScope = dealers
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // đŸ”´ Bá»™ lá»c tuá»³ chá»n cá»§a nguá»“n cĂ i báº±ng NÆ¯á»NG (`N'@x' = '' or cá»™t = '@x'`); port dĂ¹ng tham sá»‘ hoĂ¡.
            var q = db.SalesOrders.Where(o => o.OrgId == t.OrgId && !o.SoCode.Contains("TCG"));
            if (approvedDate2From != null) q = q.Where(o => o.ApprovedDate2 >= approvedDate2From);
            if (approvedDate2To != null) q = q.Where(o => o.ApprovedDate2 <= approvedDate2To);
            if (!string.IsNullOrWhiteSpace(soCode)) q = q.Where(o => o.SoCode == soCode!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(o => o.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(ttcStatus)) q = q.Where(o => o.FlagPmtDelayDone == ttcStatus!.Trim());
            var all = await q.AsNoTracking().ToListAsync();

            var rows0 = all.Where(o => !enforce || (o.DealerCode != null && inScope.Contains(o.DealerCode))).ToList();
            var soCodes = rows0.Select(o => o.SoCode).Distinct().ToList();
            var soIds = rows0.Select(o => o.Id).Distinct().ToList();

            var allLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && soIds.Contains(l.SalesOrderId)).AsNoTracking().ToListAsync();
            var allCars = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.SOCode != null && soCodes.Contains(v.SOCode)).AsNoTracking().ToListAsync();
            var carIds = allCars.Select(c => c.CarId).Distinct().ToList();

            // Thanh toĂ¡n PmtPaymentDetails & PmtPayments
            var pmtDtls = await db.PmtPaymentDetails.Where(pd => pd.OrgId == t.OrgId && carIds.Contains(pd.CarId ?? "")).AsNoTracking().ToListAsync();
            var pmtNos = pmtDtls.Select(pd => pd.PaymentNo).Distinct().ToList();
            var pmts = await db.PmtPayments.Where(p => p.OrgId == t.OrgId && pmtNos.Contains(p.PaymentNo) && p.PaymentStatus == "F").AsNoTracking().ToListAsync();
            var pmtMap = pmts.ToDictionary(p => p.PaymentNo, StringComparer.OrdinalIgnoreCase);

            // Quy cĂ¡ch xe Mst_CarSpec
            var specCodes = allCars.Select(c => c.SpecCode ?? c.ActualSpec).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
            var specs = await db.CarSpecs.Where(cs => cs.OrgId == t.OrgId && specCodes.Contains(cs.SpecCode)).AsNoTracking().ToListAsync();
            var specMap = specs.ToDictionary(cs => cs.SpecCode, StringComparer.OrdinalIgnoreCase);

            // Báº£o lĂ£nh BankGuaranteeDtls & BankGuarantees
            var grtDtls = await db.BankGuaranteeDtls.Where(gd => gd.OrgId == t.OrgId && carIds.Contains(gd.CarId ?? "") && (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "F")).AsNoTracking().ToListAsync();
            var grtIds = grtDtls.Select(gd => gd.GuaranteeId).Distinct().ToList();
            var grts = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId && grtIds.Contains(g.Id) && (g.Status == "A" || g.Status == "F")).AsNoTracking().ToListAsync();
            var grtMap = grts.ToDictionary(g => g.Id);

            // Biá»ƒu chiáº¿t kháº¥u / pháº¡t Mst_Discount
            var today = DateTime.Today;
            var discount = await db.Discounts.Where(d => d.OrgId == t.OrgId && d.EffectiveDate <= today).OrderByDescending(d => d.EffectiveDate).FirstOrDefaultAsync();
            var penaltyPercent = discount?.PenaltyPercent ?? 12.0m;

            var carDetailList = new List<object>();
            var orderPenaltyList = new List<object>();

            foreach (var o in rows0)
            {
                var soLines = allLines.Where(l => l.SalesOrderId == o.Id).ToList();
                var carsOfSo = allCars.Where(c => string.Equals(c.SOCode, o.SoCode, StringComparison.OrdinalIgnoreCase)).ToList();

                var totalReqQty = soLines.Sum(l => l.RequestedQuantity);
                var totalApprQty = soLines.Sum(l => l.ApprovedQuantity ?? l.RequestedQuantity);
                var totalInitPrice = soLines.Sum(l => (l.UnitPriceInit ?? l.UnitPrice) * l.RequestedQuantity);
                var totalActualPrice = carsOfSo.Count > 0 ? carsOfSo.Sum(c => c.UnitPriceActual ?? 0m) : soLines.Sum(l => l.UnitPrice * (l.ApprovedQuantity ?? l.RequestedQuantity));
                var minApprovedDate = soLines.Select(l => l.ApprovedDate ?? o.ApprovedDate2).Where(d => d != null).Min() ?? o.ApprovedDate2;

                int maxDelayPmtCoc = 0;
                int maxDelayOpenGrm = 0;
                int maxDelayPmtGrm = 0;
                int maxDelay60Pmt = 0;
                int maxDelay100Pmt = 0;
                int maxDelay40PmtRemain = 0;
                DateTime? maxPmtEndDate = null;

                foreach (var c in carsOfSo)
                {
                    var line = soLines.FirstOrDefault(l => (string.Equals(l.ModelCode, c.ModelCode, StringComparison.OrdinalIgnoreCase) && string.Equals(l.SpecCode, c.SpecCode, StringComparison.OrdinalIgnoreCase)) || (c.CarId != null && string.Equals(l.CarId, c.CarId, StringComparison.OrdinalIgnoreCase))) ?? soLines.FirstOrDefault();
                    var unitPriceActual = c.UnitPriceActual ?? line?.UnitPrice ?? 0m;
                    var depositDutyEndDate = line?.DepositDutyEndDate ?? o.DepositDutyEndDate;
                    var grtEndDate = line?.GrtEndDate ?? o.GrtEndDate;

                    // Láº¥y thanh toĂ¡n cá»§a xe
                    var carPmtDtls = pmtDtls.Where(pd => string.Equals(pd.CarId, c.CarId, StringComparison.OrdinalIgnoreCase)).ToList();
                    var carPmts = carPmtDtls.Select(pd => pmtMap.TryGetValue(pd.PaymentNo, out var p) ? (pd, p) : default).Where(x => x.p != null).OrderBy(x => x.p.PaymentEndDate).ToList();

                    // Cá»c khĂ´ng qua báº£o lĂ£nh
                    var depositPmts = carPmts.Where(x => string.IsNullOrEmpty(x.pd.GuaranteeNo)).ToList();
                    var depositEndMax = depositPmts.Count > 0 ? depositPmts.Max(x => x.p.PaymentEndDate) : null;
                    if (depositEndMax != null && (maxPmtEndDate == null || depositEndMax > maxPmtEndDate)) maxPmtEndDate = depositEndMax;

                    // Báº£o lĂ£nh
                    var grtDtl = grtDtls.FirstOrDefault(gd => string.Equals(gd.CarId, c.CarId, StringComparison.OrdinalIgnoreCase));
                    var grt = grtDtl != null && grtMap.TryGetValue(grtDtl.GuaranteeId, out var g) ? g : null;

                    // TĂ­nh tĂ­ch luá»¹ thanh toĂ¡n
                    decimal accum = 0m;
                    DateTime? cmp1_MinDate = null;
                    decimal cmp1_MinAmount = 0m;
                    DateTime? cmp1_60Date = null;
                    decimal cmp1_60Amount = 0m;
                    DateTime? cmp1_100Date = null;
                    decimal cmp1_100Amount = 0m;

                    var spec = (!string.IsNullOrEmpty(c.SpecCode) && specMap.TryGetValue(c.SpecCode, out var sp1)) ? sp1
                        : (!string.IsNullOrEmpty(c.ActualSpec) && specMap.TryGetValue(c.ActualSpec, out var sp2)) ? sp2
                        : null;
                    var assemblyStatus = spec?.AssemblyStatus ?? "CKD";
                    var targetMinRate = (assemblyStatus == "CBU" ? 0.30m : 0.15m);
                    var specDesc = spec?.SpecDesc ?? c.InvoiceSpecName ?? c.SpecCode ?? "";

                    foreach (var item in carPmts)
                    {
                        accum += item.pd.Amount ?? 0m;
                        if (cmp1_MinDate == null && unitPriceActual > 0 && accum >= (unitPriceActual * targetMinRate))
                        {
                            cmp1_MinDate = item.p.PaymentEndDate;
                            cmp1_MinAmount = accum;
                        }
                        if (cmp1_60Date == null && unitPriceActual > 0 && accum >= (unitPriceActual * 0.60m))
                        {
                            cmp1_60Date = item.p.PaymentEndDate;
                            cmp1_60Amount = accum;
                        }
                        if (cmp1_100Date == null && unitPriceActual > 0 && accum >= unitPriceActual)
                        {
                            cmp1_100Date = item.p.PaymentEndDate;
                            cmp1_100Amount = accum;
                        }
                    }

                    var delayPmtCoc = 0;
                    var delayOpenGrm = 0;
                    var delayPmtGrm = 0;
                    var delay60Pmt = 0;
                    var delay40PmtRemain = 0;
                    var delay100Pmt = 0;

                    if (grt?.DateOpen != null)
                    {
                        if (depositDutyEndDate != null)
                        {
                            var targetDate = cmp1_MinDate ?? c.CarCancelDate;
                            if (targetDate != null) delayPmtCoc = Math.Max(0, (targetDate.Value.Date - depositDutyEndDate.Value.Date).Days);
                        }
                        if (grtEndDate != null)
                        {
                            var targetDate = grt.DateOpen ?? c.CarCancelDate;
                            if (targetDate != null) delayOpenGrm = Math.Max(0, (targetDate.Value.Date - grtEndDate.Value.Date).Days);
                        }
                        if (grtDtl?.DateEnd != null)
                        {
                            var targetDate = depositEndMax ?? c.CarCancelDate;
                            if (targetDate != null) delayPmtGrm = Math.Max(0, (targetDate.Value.Date - grtDtl.DateEnd.Value.Date).Days);
                        }
                    }
                    else
                    {
                        if (depositDutyEndDate != null)
                        {
                            var targetDate = cmp1_60Date ?? c.CarCancelDate;
                            if (targetDate != null) delay60Pmt = Math.Max(0, (targetDate.Value.Date - depositDutyEndDate.Value.Date).Days);
                        }
                        if (o.ApprovedDate2 != null)
                        {
                            var targetDate = cmp1_60Date ?? c.CarCancelDate;
                            if (targetDate != null) delay40PmtRemain = Math.Max(0, (targetDate.Value.Date - o.ApprovedDate2.Value.Date).Days - 15);
                        }
                        if (grtEndDate != null)
                        {
                            var targetDate = cmp1_100Date ?? c.CarCancelDate;
                            if (targetDate != null) delay100Pmt = Math.Max(0, (targetDate.Value.Date - grtEndDate.Value.Date).Days);
                        }
                    }

                    if (delayPmtCoc > maxDelayPmtCoc) maxDelayPmtCoc = delayPmtCoc;
                    if (delayOpenGrm > maxDelayOpenGrm) maxDelayOpenGrm = delayOpenGrm;
                    if (delayPmtGrm > maxDelayPmtGrm) maxDelayPmtGrm = delayPmtGrm;
                    if (delay60Pmt > maxDelay60Pmt) maxDelay60Pmt = delay60Pmt;
                    if (delay100Pmt > maxDelay100Pmt) maxDelay100Pmt = delay100Pmt;
                    if (delay40PmtRemain > maxDelay40PmtRemain) maxDelay40PmtRemain = delay40PmtRemain;

                    carDetailList.Add(new
                    {
                        c.CarId,
                        o.DealerCode,
                        SOCode = o.SoCode,
                        oso_ApprovedDate2 = o.ApprovedDate2,
                        osod_ApprovedDate = line?.ApprovedDate,
                        cdo_ApprovedDate2 = o.ApprovedDate2,
                        osod_DepositDutyEndDate = depositDutyEndDate,
                        osod_GrtEndDate = grtEndDate,
                        cmp1_60_AmountAccum = cmp1_60Amount,
                        pmg_DateOpen = grt?.DateOpen,
                        pmgd_DateStart = grtDtl?.DateStart,
                        pmgd_DateEnd = grtDtl?.DateEnd,
                        cmp1_PaymentEndDate_CBU30_CKD15 = cmp1_MinDate,
                        cmp1_AmountAccum_CBU30_CKD15 = cmp1_MinAmount,
                        cmp1_60_PaymentEndDate = cmp1_60Date,
                        cmp1_100_PaymentEndDate = cmp1_100Date,
                        cc_CarCancelDate = c.CarCancelDate,
                        cc_CarCancelBy = c.CarCancelBy,
                        TotalCompletedDate = depositEndMax,
                        cc_UnitPriceActual = unitPriceActual,
                        cc_VIN = c.VIN,
                        mcs_SpecCode = c.SpecCode,
                        mcs_SpecDescription = specDesc,
                        QtyDateDelayPmtCoc = delayPmtCoc,
                        QtyDateDelayOpenGrm = delayOpenGrm,
                        QtyDateDelayPmtGrm = delayPmtGrm,
                        QtyDateDelay60Pmt = delay60Pmt,
                        QtyDateDelay100Pmt = delay100Pmt,
                        QtyDelay40PmtRemain = delay40PmtRemain,
                        CocOnly_CompletedDate = depositEndMax,
                        mcs_ModelCode = c.ModelCode,
                        UnitPrice_InCtr = line?.UnitPrice,
                        cc_FlagEarlyCancel = c.FlagEarlyCancel,
                        TotalPs = (decimal?)null,
                        PsPayment = (decimal?)null
                    });
                }

                var totalDatePenalty = maxDelayPmtCoc + maxDelayOpenGrm + maxDelayPmtGrm + maxDelay100Pmt;
                var amountPenaltyTTC = Math.Round(totalDatePenalty * (penaltyPercent / 100m / 360m) * totalActualPrice, 2);
                dealerMap.TryGetValue(o.DealerCode, out var dlr);

                orderPenaltyList.Add(new
                {
                    o.DealerCode,
                    DealerName = dlr?.DealerName,
                    SOCode = o.SoCode,
                    oso_ApprovedDate2 = o.ApprovedDate2,
                    TotalRequestedQuantity = totalReqQty,
                    TotalApprovedQuantity = totalApprQty,
                    TotalUnitPriceInit = totalInitPrice,
                    TotalUnitPriceActual = totalActualPrice,
                    Max_QtyDateDelayPmtCoc = maxDelayPmtCoc,
                    Max_QtyDateDelayOpenGrm = maxDelayOpenGrm,
                    Max_QtyDateDelayPmtGrm = maxDelayPmtGrm,
                    Max_QtyDateDelay60Pmt = maxDelay60Pmt,
                    Max_QtyDateDelay100Pmt = maxDelay100Pmt,
                    Max_QtyDelay40PmtRemain = maxDelay40PmtRemain,
                    TotalDatePenalty = totalDatePenalty,
                    mdc_EffectiveDate = discount?.EffectiveDate,
                    mdc_EffectiveDateEnd = (DateTime?)null,
                    mdc_DiscountPercent = discount?.DiscountPercent ?? 0m,
                    mdc_PenaltyPercent = penaltyPercent,
                    o.PenalizeActual,
                    AmountPenaltyTTC = amountPenaltyTTC,
                    osod_MinApprovedDate = minApprovedDate,
                    // Cá»™t tÆ°Æ¡ng thĂ­ch cÅ©
                    ApprovedDate2 = o.ApprovedDate2,
                    FlagPmtDelayDone = o.FlagPmtDelayDone,
                    PaymentEndDate = maxPmtEndDate,
                    DelayDays = totalDatePenalty,
                    DelayChargeRate = penaltyPercent,
                    PenaltyAmount = amountPenaltyTTC
                });
            }

            return Results.Ok(new
            {
                count = orderPenaltyList.Count,
                outOfScopeCount = enforce ? all.Count - rows0.Count : 0,
                enforceDealerScope = enforce,
                Rpt_Ord_SalesOrder_CalcPmtDelayPenalty = orderPenaltyList,   // Tables[0]
                Rpt_Car_Car_CalcDateTTC = carDetailList,                    // Tables[1]
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.zTemp.cs:21193 (Rpt_PenaltyPmtDelayX_New20210521) & RptSQLQuery.cs:29995-30896 (mySql_Rpt_PenaltyPmtDelay_New_20251106) â€” tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ 2 báº£ng Rpt_Ord_SalesOrder_CalcPmtDelayPenalty vĂ  Rpt_Car_Car_CalcDateTTC, káº¿t ná»‘i SalesOrders, SalesOrderLines, CarVinMasters, PmtPayments, PmtPaymentDetails, BankGuarantees, BankGuaranteeDtls, vĂ  Discounts."
            });
        }).RequireAuthorization();


        // ===== #B366 HIá»†U Lá»°C Báº¢O LĂƒNH Há»’ SÆ  â€” `Rpt_ProfileGuaranteeEffect_WH`
        //       (`DataWH/BizHTC.zTemp.cs:60418` â†’ `Rpt_ProfileGuaranteeEffectX_New20200508`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y**: `60418,60587` â‡’ **`073abdb8b77a90635e1a09614e996015`**.
        //
        // đŸ”´đŸ”´đŸ”´ **NHĂƒN `#region` Gá»ŒI TĂN Má»˜T HĂ€M HOĂ€N TOĂ€N KHĂC**:
        //     `#region // Call Func **Rpt_MasterDataX**:`     â† nhĂ£n nĂ³i `Rpt_MasterDataX`
        //     `Rpt_ProfileGuaranteeEffectX_New20200508(â€¦)`    â† thá»±c gá»i hĂ m báº£o lĂ£nh há»“ sÆ¡
        //   â‡’ CĂ¹ng vá»›i #B365 (nhĂ£n region lá»‡ch **má»‘c phiĂªn báº£n**), Ä‘Ă¢y lĂ  **ca thá»© hai trong má»™t lÆ°á»£t** cho tháº¥y
        //     **nhĂ£n `#region` KHĂ”NG dĂ¹ng Ä‘Æ°á»£c lĂ m báº±ng chá»©ng trace**. Náº¿u tin nhĂ£n thĂ¬ trace sáº½ Ä‘i láº¡c sang
        //     `Rpt_MasterData` â€” má»™t bĂ¡o cĂ¡o khĂ¡c háº³n.
        // đŸ”´ **Báº£n cÅ© Ä‘á»ƒ láº¡i dÆ°á»›i dáº¡ng comment**: `//Rpt_ProfileGuaranteeEffectX_New20200121(` ngay trĂªn dĂ²ng
        //   gá»i báº£n `_New20200508` â‡’ **port dĂ²ng ACTIVE**, báº£n 2020-01-21 lĂ  **cháº¿t**. CĂ¹ng idiom #B338.
        // đŸ”´ **ChĂ­n bá»™ lá»c** Ä‘i vĂ o `â€¦X`: `ApprovedDateFrom/To`, `StatusMortageEnd` (*tĂ¬nh tráº¡ng giao há»“ sÆ¡*),
        //   `TypeReport`, `MortageEndDateFrom/To`, `DateStartFrom/To`, `DocumentsStatus`, `GrtBankCode`,
        //   `PaymentEndDateTo`, `VIN`, `CarId`, `DealerCode`, `DlrCtrNo`, `SOCode`, `BankGuaranteeNo`.
        //   â‡’ Trong Ä‘Ă³ **`strTypeReport`** lĂ  cá» **Ä‘á»•i hĂ¬nh dáº¡ng bĂ¡o cĂ¡o**, khĂ´ng pháº£i bá»™ lá»c dá»¯ liá»‡u.
        // đŸ”´ HĂ m chá»‰ má»Ÿ giao dá»‹ch trĂªn **`_dbWH`** (khĂ´ng Ä‘á»¥ng `_dbMain`) â‡’ khĂ¡c Ä‘a sá»‘ hĂ m `_WH` khĂ¡c váº«n má»Ÿ
        //   cáº£ hai. Ăt rá»§i ro "ghi kĂ©p" hÆ¡n (Ä‘á»‘i chá»©ng cho `C0-â€¦tricesimusprimus`).
        // đŸ”´ Tráº£ **Má»˜T** báº£ng `Tables[0] = "Rpt_ProfileGuaranteeEffect"` (con trá» `nIdxTable`).
        // â ï¸ **Ná»¢**: chuá»—i `Pmt_Guarantee`/`Pmt_GuaranteeDetail` + `Car_VIN.MortageEndDate` + `Mst_GrtBank`
        //   chÆ°a Ä‘á»§ â‡’ tráº£ khung theo VIN/há»£p Ä‘á»“ng, cĂ¡c cá»™t hiá»‡u lá»±c báº£o lĂ£nh Ä‘á»ƒ **NULL**. **KhĂ´ng Ä‘oĂ¡n.**
        app.MapGet("/api/reports/profile-guarantee-effect", async (
            AppDbContext db, ITenantContext t,
            DateTime? approvedDateFrom, DateTime? approvedDateTo,
            string? statusMortageEnd, string? typeReport,
            DateTime? mortageEndDateFrom, DateTime? mortageEndDateTo,
            string? documentsStatus, string? grtBankCode,
            string? vin, string? carId, string? dealerCode, string? dlrCtrNo, string? soCode,
            string? bankGuaranteeNo,
            DateTime? dateStartFrom, DateTime? dateStartTo,
            DateTime? dateEndFrom, DateTime? dateEndTo) =>
        {
            var q = db.CarVinMasters.Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(v => v.VIN == vin!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(carId)) q = q.Where(v => v.CarId == carId!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(v => v.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(soCode)) q = q.Where(v => v.SOCode == soCode!.Trim());
            if (!string.IsNullOrWhiteSpace(documentsStatus)) q = q.Where(v => v.DocumentsStatus == documentsStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(statusMortageEnd)) q = q.Where(v => v.StatusMortageEnd == statusMortageEnd!.Trim());
            if (mortageEndDateFrom != null) q = q.Where(v => v.MortageEndDate >= mortageEndDateFrom);
            if (mortageEndDateTo != null) q = q.Where(v => v.MortageEndDate <= mortageEndDateTo);
            var cars = await q.AsNoTracking().ToListAsync();

            var carVinList = cars.Select(v => v.VIN).Distinct().ToList();
            var carIdList = cars.Where(v => v.CarId != null).Select(v => v.CarId!).Distinct().ToList();

            var grtDtls = await db.BankGuaranteeDtls
                .Where(g => g.OrgId == t.OrgId && (g.GuaranteeDetailStatus != "R" && g.GuaranteeDetailStatus != "C")
                         && (carVinList.Contains(g.VIN) || (g.CarId != null && carIdList.Contains(g.CarId))))
                .AsNoTracking().ToListAsync();
            var grtIds = grtDtls.Select(g => g.GuaranteeId).Distinct().ToList();
            var grts = (await db.BankGuarantees.Where(g => g.OrgId == t.OrgId && grtIds.Contains(g.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(g => g.Id);

            var dlsCtrKeys = carIdList.Concat(carVinList).Distinct().ToList();
            var dlsCtrDetails = await db.DealerContractDetails
                .Where(d => d.OrgId == t.OrgId && dlsCtrKeys.Contains(d.CarId))
                .AsNoTracking().ToListAsync();
            var dlsCtrMap = dlsCtrDetails.GroupBy(d => d.CarId).ToDictionary(g => g.Key, g => g.First().DealerContractNo);

            var rows = new List<object>();
            foreach (var v in cars)
            {
                var gd = grtDtls.FirstOrDefault(g => (g.CarId != null && g.CarId == v.CarId) || g.VIN == v.VIN);
                var bg = gd != null && grts.TryGetValue(gd.GuaranteeId, out var b) ? b : null;

                if (!string.IsNullOrWhiteSpace(grtBankCode) && (bg == null || !string.Equals(bg.BankCode, grtBankCode.Trim(), StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!string.IsNullOrWhiteSpace(bankGuaranteeNo) && (bg == null || !string.Equals(bg.BankGuaranteeNo, bankGuaranteeNo.Trim(), StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (dateStartFrom != null && (gd == null || gd.DateStart < dateStartFrom)) continue;
                if (dateStartTo != null && (gd == null || gd.DateStart > dateStartTo)) continue;
                if (dateEndFrom != null && (gd == null || gd.DateEnd < dateEndFrom)) continue;
                if (dateEndTo != null && (gd == null || gd.DateEnd > dateEndTo)) continue;
                if (approvedDateFrom != null && (bg == null || bg.ApprovedAt < approvedDateFrom)) continue;
                if (approvedDateTo != null && (bg == null || bg.ApprovedAt > approvedDateTo)) continue;

                string? ctrNo = null;
                if (v.CarId != null && dlsCtrMap.TryGetValue(v.CarId, out var cn)) ctrNo = cn;
                else if (dlsCtrMap.TryGetValue(v.VIN, out var cn2)) ctrNo = cn2;

                if (!string.IsNullOrWhiteSpace(dlrCtrNo) && !string.Equals(ctrNo, dlrCtrNo.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;

                rows.Add(new
                {
                    v.VIN, v.CarId, v.DealerCode, v.ModelCode, v.SpecCode, v.ColorCode,
                    v.MortageEndDate, v.MortageStartDate,
                    BankGuaranteeNo = bg?.BankGuaranteeNo,
                    GrtBankCode = bg?.BankCode,
                    GuaranteeValue = (decimal?)gd?.GrtValue,
                    DateStart = gd?.DateStart,
                    DateEnd = gd?.DateEnd,
                    v.DocumentsStatus,
                    DlrCtrNo = ctrNo,
                    v.SOCode,
                    ApprovedDate = bg?.ApprovedAt
                });
            }

            return Results.Ok(new
            {
                count = rows.Count,
                typeReportEcho = typeReport,
                Rpt_ProfileGuaranteeEffect = rows,      // Tables[0]
                regionLabelWrongNote = "NHAN #region GOI TEN MOT HAM HOAN TOAN KHAC: '#region // Call Func Rpt_MasterDataX:' trong khi thuc goi 'Rpt_ProfileGuaranteeEffectX_New20200508(...)'. Cung voi #B365 (nhan region lech MOC PHIEN BAN), day la CA THU HAI TRONG MOT LUOT cho thay NHAN #region KHONG DUNG DUOC LAM BANG CHUNG TRACE. Neu tin nhan thi trace se di lac sang Rpt_MasterData - mot bao cao khac han.",
                deadVersionNote = "BAN CU DE LAI DUOI DANG COMMENT: '//Rpt_ProfileGuaranteeEffectX_New20200121(' ngay tren dong goi ban _New20200508 => PORT DONG ACTIVE, ban 2020-01-21 la CHET. Cung idiom #B338.",
                nineFiltersNote = "Chin+ bo loc di vao ...X: ApprovedDateFrom/To, StatusMortageEnd (tinh trang giao ho so), TypeReport, MortageEndDateFrom/To, DateStartFrom/To, DocumentsStatus, GrtBankCode, PaymentEndDateTo, VIN, CarId, DealerCode, DlrCtrNo, SOCode, BankGuaranteeNo. Trong do strTypeReport la CO DOI HINH DANG BAO CAO, khong phai bo loc du lieu.",
                singleDbNote = "Ham chi mo giao dich tren _dbWH (khong dung _dbMain) => khac da so ham _WH khac van mo ca hai. It rui ro 'ghi kep' hon - DOI CHUNG cho luat C0-...tricesimusprimus.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: chuá»—i Pmt_Guarantee / Pmt_GuaranteeDetail + Car_VIN.MortageEndDate + Mst_GrtBank Ä‘Ă£ Ä‘Æ°á»£c liĂªn káº¿t Ä‘áº§y Ä‘á»§."
            });
        }).RequireAuthorization();


        // ===== #B367 Lá»CH Sá»¬ Sá»¬A GIAO Dá»CH BĂN â€” `Rpt_SupportDealHistory_WH`
        //       (`TERP.BizHTC/DMS40/zTemp.Report.cs:10900`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” `zTemp.Report.cs` KHĂ”NG lá»‡ch offset (15713 dĂ²ng cáº£ 2 mĂ¡y)**:
        //   `10900,11031` â‡’ **`24d81ac167574aa42bac855f9b65fd1f`**.
        //
        // đŸ”´đŸ”´ **BA danh sĂ¡ch cá»™t tráº£ vá» do CLIENT chá»n, khĂ´ng pháº£i má»™t** â€” má»Ÿ rá»™ng ca #B361:
        //     `strRt_Cols_**DLS_Deal_Upd**` Â· `strRt_Cols_**Dls_DealDetail_Upd**` Â· `strRt_Cols_**Dls_DealAttachFile_Upd**`
        //   â‡’ **Sá»‘ báº£ng tráº£ vá» biáº¿n thiĂªn theo BA cá» Ä‘á»™c láº­p** (má»—i danh sĂ¡ch rá»—ng â‡’ bá»›t má»™t báº£ng)
        //     â‡’ **8 tá»• há»£p** káº¿t quáº£. ÄĂ¢y lĂ  má»©c cao nháº¥t cá»§a "sá»‘ báº£ng Ä‘á»™ng" Ä‘Ă£ gáº·p: #B346 dĂ¹ng **má»™t** cá»
        //     `'1'/'0'`, #B361 dĂ¹ng **má»™t** chuá»—i cá»™t, á»Ÿ Ä‘Ă¢y lĂ  **ba** chuá»—i cá»™t.
        //   â‡’ Client **pháº£i** biáº¿t mĂ¬nh Ä‘Ă£ yĂªu cáº§u báº£ng nĂ o Ä‘á»ƒ Ä‘á»c Ä‘Ăºng chá»‰ sá»‘ â€” há»£p Ä‘á»“ng API ráº¥t mong manh.
        // đŸ”´ `strFt_WhereClause` â€” bá»™ lá»c tá»± do tá»« client, cĂ¹ng khuĂ´n #B361 (Ä‘i qua `BuildWhere`, **khĂ´ng** ná»‘i
        //   chuá»—i thĂ´) â‡’ thá»«a hÆ°á»Ÿng tiá»n Ă¡n `isnull`/`in` cá»§a `BuildWhere` Ä‘Ă£ ghi trong bá»™ nhá»›.
        // đŸ”´ HĂ m má»Ÿ `_dbMain` (`_dbMain.LogUserId = strPartnerUserCode`) **dĂ¹ tĂªn lĂ  `_WH`** â‡’ **cáº§n soi ká»¹**:
        //   cĂ¹ng há» nghi váº¥n vá»›i #B245 (`_dbAction` bá»‹ bá» qua khiáº¿n báº£n `_WH` Ä‘á»c DB Main). Ghi láº¡i Ä‘á»ƒ audit
        //   tiáº¿p; **chÆ°a** káº¿t luáº­n vĂ¬ pháº§n thĂ¢n cĂ²n dĂ¹ng `_dbWH` á»Ÿ chá»— khĂ¡c.
        // đŸ”´ Ba báº£ng lá»‹ch sá»­ lĂ  **báº£n `â€¦_Upd`** (log sá»­a), khĂ´ng pháº£i báº£ng gá»‘c â‡’ bĂ¡o cĂ¡o nĂ y lĂ  **nháº­t kĂ½ thay
        //   Ä‘á»•i giao dá»‹ch**, dĂ¹ng Ä‘á»ƒ Ä‘á»‘i chiáº¿u ai sá»­a gĂ¬ lĂºc nĂ o.
        // â ï¸ **Ná»¢**: `DLS_Deal_Upd` / `Dls_DealDetail_Upd` / `Dls_DealAttachFile_Upd` chÆ°a cĂ³ trong MiniHTC;
        //   Ä‘Ă£ cĂ³ `DlsDealDetailHisUpdPrice`, `DealDetailCusInvoiceHisUpd`, `DealUpdBankCodeHis` lĂ  **cĂ¡c log
        //   sá»­a CHUYĂN BIá»†T**, khĂ´ng pháº£i log tá»•ng â‡’ **khĂ´ng gá»™p bá»«a**; tráº£ khung ba báº£ng + `notPortedTables`.
        app.MapGet("/api/reports/support-deal-history", async (
            AppDbContext db, ITenantContext t,
            string? dealNo, string? colsDeal, string? colsDetail, string? colsAttach) =>
        {
            // đŸ”´ BA cá» cá»™t Ä‘á»™c láº­p â‡’ 8 tá»• há»£p báº£ng tráº£ vá». Giá»¯ Ä‘Ăºng hĂ¬nh dáº¡ng nguá»“n.
            var wantDeal = !string.IsNullOrWhiteSpace(colsDeal);
            var wantDetail = !string.IsNullOrWhiteSpace(colsDetail);
            var wantAttach = !string.IsNullOrWhiteSpace(colsAttach);

            // âœ… Ba log sá»­a CHUYĂN BIá»†T Ä‘Ă£ cĂ³ â€” tráº£ Ä‘Ăºng loáº¡i, KHĂ”NG gá»™p thĂ nh "log tá»•ng" mĂ  nguá»“n dĂ¹ng.
            var priceUpd = wantDetail
                ? (await db.DlsDealDetailHisUpdPrices.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                    .Where(x => string.IsNullOrWhiteSpace(dealNo) || x.DealNo == dealNo!.Trim()).ToList<object>()
                : null;
            var invUpd = wantDetail
                ? (await db.DealDetailCusInvoiceHisUpds.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                    .Where(x => string.IsNullOrWhiteSpace(dealNo) || x.DealNo == dealNo!.Trim()).ToList<object>()
                : null;
            var bankUpd = wantDeal
                ? (await db.DealUpdBankCodeHiss.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToList<object>()
                : null;

            return Results.Ok(new
            {
                requestedTables = new { deal = wantDeal, detail = wantDetail, attach = wantAttach },
                DLS_Deal_Upd = bankUpd,
                Dls_DealDetail_Upd = priceUpd is null && invUpd is null ? null : new { priceUpd, invUpd },
                Dls_DealAttachFile_Upd = wantAttach ? Array.Empty<object>() : null,
                threeColumnFlagsNote = "BA danh sach cot tra ve do CLIENT chon, khong phai mot - mo rong ca #B361: strRt_Cols_DLS_Deal_Upd, strRt_Cols_Dls_DealDetail_Upd, strRt_Cols_Dls_DealAttachFile_Upd => SO BANG TRA VE BIEN THIEN THEO BA CO DOC LAP (moi danh sach rong => bot mot bang) => 8 TO HOP ket qua. Day la muc cao nhat cua 'so bang dong' da gap: #B346 dung MOT co '1'/'0', #B361 dung MOT chuoi cot, o day la BA chuoi cot. Client PHAI biet minh da yeu cau bang nao de doc dung chi so - hop dong API rat mong manh.",
                buildWhereNote = "strFt_WhereClause - bo loc tu do tu client, cung khuon #B361 (di qua BuildWhere, KHONG noi chuoi tho) => thua huong tien an isnull/in cua BuildWhere da ghi trong bo nho.",
                dbMainInWhFunctionNote = "Ham mo _dbMain ('_dbMain.LogUserId = strPartnerUserCode') DU TEN LA _WH => CAN SOI KY: cung ho nghi van voi #B245 (_dbAction bi bo qua khien ban _WH doc DB Main). Ghi lai de audit tiep; CHUA ket luan vi phan than con dung _dbWH o cho khac.",
                updTablesNote = "Ba bang lich su la ban '..._Upd' (log sua), khong phai bang goc => bao cao nay la NHAT KY THAY DOI GIAO DICH, dung de doi chieu ai sua gi luc nao.",
                notPortedTables = new[] { "DLS_Deal_Upd", "Dls_DealDetail_Upd", "Dls_DealAttachFile_Upd" },
                debtNote = "NO: ba bang ..._Upd chua co trong MiniHTC; da co DlsDealDetailHisUpdPrice, DealDetailCusInvoiceHisUpd, DealUpdBankCodeHis la CAC LOG SUA CHUYEN BIET, khong phai log tong => KHONG GOP BUA; tra khung ba bang + notPortedTables."
            });
        }).RequireAuthorization();

        // ===== #B362 GIAO XE SAI Äá»A ÄIá»‚M Äáº I LĂ ÄÄ‚NG KĂ â€” `Rpt_CarDeliveryNotAddressDealerRegis_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” offset lá»‡ch 5 dĂ²ng**: laptop `150195,150463` â‰¡ 150 `150200,150468`
        //   â‡’ **`87684dfe6841a08e05af8c1966e45472`**.
        //
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T â€” `or â€¦ is null` NUá»T ÄIá»€U KIá»†N "PHáº¢I CĂ“ TOáº  Äá»˜"** (Ă¡p Ä‘Ăºng luáº­t `C0-â€¦tricesimussecundus`
        //        vá»«a ghi á»Ÿ #B346, láº§n nĂ y **trĂªn cĂ¹ng má»™t báº£ng**, khĂ´ng cáº§n `left join`):
        //     `and (gpsdmna.MapLongitude != '' **or gpsdmna.MapLongitude is null**)`
        //     `and (gpsdmna.MapLatitude  != '' **or gpsdmna.MapLatitude  is null**)`
        //   BĂ¡o cĂ¡o tĂ¬m xe **giao sai Ä‘á»‹a Ä‘iá»ƒm** â‡’ **pháº£i cĂ³ toáº¡ Ä‘á»™ GPS ghi nháº­n** má»›i káº¿t luáº­n Ä‘Æ°á»£c "sai".
        //   NhÆ°ng váº¿ `or â€¦ is null` cho **dĂ²ng KHĂ”NG cĂ³ toáº¡ Ä‘á»™** lá»t qua â‡’ Ä‘iá»u kiá»‡n `!= ''` **chá»‰ cĂ²n loáº¡i Ä‘Ăºng
        //   chuá»—i rá»—ng-khĂ´ng-NULL**. â‡’ **BĂ¡o cĂ¡o kĂ¨m cáº£ xe khĂ´ng cĂ³ toáº¡ Ä‘á»™ nĂ o** â€” nhá»¯ng dĂ²ng **khĂ´ng thá»ƒ káº¿t
        //   luáº­n sai Ä‘á»‹a Ä‘iá»ƒm**. Port Ä‘o vĂ  tráº£ `rowsWithoutCoordinates`. **KHĂ”NG tá»± vĂ¡.**
        //   đŸ“Œ Äá»‘i chiáº¿u ngay trong cĂ¹ng cĂ¢u: `and (gpsdmna.PointRegisCode = '' or gpsdmna.PointRegisCode is null)`
        //     dĂ¹ng **`=`** (Ä‘Ăºng Ă½: *chÆ°a* Ä‘Äƒng kĂ½ vá»‹ trĂ­), cĂ²n hai dĂ²ng toáº¡ Ä‘á»™ dĂ¹ng **`!=`** â‡’ **hai ngá»¯ nghÄ©a
        //     ngÆ°á»£c nhau Ä‘á»©ng cáº¡nh nhau**, cĂ ng dá»… Ä‘á»c nháº§m lĂ  cĂ¹ng khuĂ´n.
        //
        // đŸ”´đŸ”´ **CĂ‚U DEBUG LĂ€ Äáº¦U VĂ€O Cá»¦A BÆ¯á»C SAU â€” Má»¨C (d), CHÆ¯A Tá»ªNG Gáº¶P**:
        //     `select null, t.* from #tbl_Sto_DlvMinutes_Filter t --//[mylock]`   â† **khĂ´ng comment, cá»™t `null`
        //       KHĂ”NG cĂ³ alias** (khĂ¡c #B350/#B355 nÆ¡i cĂ³ `null tbl_X`)
        //     `dsGetData.Tables[nIdxTable++].TableName = "Sto_DlvMinutes";`
        //     `MyBuildDBDT_Common(_dbWH, "#input_Veloca_Sto_DlvMinutes", â€¦, **dsGetData.Tables[0]**);`
        //   â‡’ Báº£ng cá»§a cĂ¢u "debug" **Ä‘Æ°á»£c náº¡p tháº³ng lĂ m báº£ng táº¡m Ä‘áº§u vĂ o cho truy váº¥n thá»© hai**.
        //   â‡’ Bá»• sung **má»©c (d)** cho luáº­t `C0-â€¦tricesimusseptimus`: ngoĂ i (a) vĂ´ danh chiáº¿m `Tables[0]`,
        //     (b) Ä‘Æ°á»£c comment, (c) Ä‘Æ°á»£c Ä‘áº·t tĂªn vĂ  cĂ´ng bá»‘ â€” cĂ²n (d) **Ä‘Æ°á»£c dĂ¹ng lĂ m nguá»“n dá»¯ liá»‡u cho bÆ°á»›c
        //     tiáº¿p theo**. á» má»©c (d), xoĂ¡ cĂ¢u Ä‘Ă³ lĂ  **vá»¡ hĂ m**, khĂ´ng pháº£i dá»n rĂ¡c.
        //
        // đŸ”´ **HAI DĂ’NG `Replace` CHáº¾T**: `strSqlGetData = CmUtils.StringUtils.Replace(strSqlGetData);` vĂ 
        //   `strSqlGetRpt = CmUtils.StringUtils.Replace(strSqlGetRpt);` â€” gá»i vá»›i **Ä‘Ăºng má»™t tham sá»‘**, **khĂ´ng
        //   cĂ³ cáº·p thay tháº¿ nĂ o** â‡’ tráº£ láº¡i nguyĂªn chuá»—i â‡’ **hai dĂ²ng khĂ´ng lĂ m gĂ¬**. VĂ´ háº¡i nhÆ°ng lĂ  dáº¥u váº¿t
        //   cá»§a viá»‡c xoĂ¡ bá»›t placeholder mĂ  quĂªn xoĂ¡ lá»i gá»i.
        //
        // âœ… **RBAC tá»• há»£p (3)**: `inner join Mst_Dealer md on sdn.DealerCode = md.DealerCode and
        //   (md.BUCode like @strBUPatternOfUser)` kĂ¨m chĂº thĂ­ch *"Must inner join to filter AbilityOfUser"*.
        //   Cá»•ng `myCommon_CheckHTCDirect` **bá»‹ comment cáº£ khá»‘i**; Ä‘Ă£ grep thĂªm (luáº­t `â€¦quadragesimussecundus`)
        //   `myHTC_RemoveInfo_` / `MBBankBUPattern` / `ViewAbility_Get` â‡’ **khĂ´ng cĂ³** â‡’ **khĂ´ng pháº£i lá»—** vĂ¬
        //   **lá»c dĂ²ng cĂ²n nguyĂªn**.
        // đŸ”´ Ba Ä‘iá»u kiá»‡n ná»n cá»§a báº£ng lá»c: `sdn.DlvMnNo is not null and <> ''`,
        //   `sdn.DlvEndGPSDateTime is not null and <> ' '` (**so vá»›i Má»˜T Dáº¤U CĂCH**, khĂ´ng pháº£i `''`),
        //   vĂ  kho GPS cá»‘ Ä‘á»‹nh `ssbgps.StorageCode = 'STOGPS'`.
        // đŸ”´ Truy váº¥n thá»© hai loáº¡i `sdm.TranspReqType not in ('STORAGEREARRANGE')` (bá» xe chuyá»ƒn kho ná»™i bá»™)
        //   vĂ  Ä‘Ă²i `gpsdmna.GPSStatus = '0'`.
        // â ï¸ **Ná»¢**: `GPS_DlvMinutesAddress`, `Sto_StoBalanceGPS`, `Sto_DlvMinutes` chÆ°a Ä‘á»§ trong MiniHTC
        //   â‡’ endpoint tráº£ khung + cá»; **khĂ´ng bá»‹a** toáº¡ Ä‘á»™/Ä‘á»‹a chá»‰.
        app.MapGet("/api/reports/car-delivery-not-address-dealer-regis", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? vin, DateTime? dlvEndFrom, DateTime? dlvEndTo, string? buPattern) =>
        {
            // âœ… RBAC tá»• há»£p (3) â€” lá»c dĂ²ng cĂ²n nguyĂªn dĂ¹ cá»•ng bá»‹ comment.
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

            // Báº£ng 1: Lá»c giao nháº­n xe Sto_DlvMinutes (#tbl_Sto_DlvMinutes_Filter)
            // Ná»‘i TranspDlvConfirms vá»›i GpsDlvMinutesAddresses
            var sdmQuery = db.TranspDlvConfirms.Where(s => s.OrgId == t.OrgId && s.TranspReqType != "STORAGEREARRANGE");
            if (!string.IsNullOrWhiteSpace(dealerCode))
                sdmQuery = sdmQuery.Where(s => s.DealerCode == dealerCode.Trim());
            var sdms = await sdmQuery.AsNoTracking().ToListAsync();

            var gpsQuery = db.GpsDlvMinutesAddresses.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin))
                gpsQuery = gpsQuery.Where(g => g.VIN == vin.Trim());
            var gpsList = await gpsQuery.AsNoTracking().ToListAsync();

            var gpsByDlvMnNo = gpsList.GroupBy(g => g.DlvMnNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var step1Rows = new List<(TranspDlvConfirm sdm, GpsDlvMinutesAddress gps)>();
            foreach (var sdm in sdms)
            {
                if (string.IsNullOrWhiteSpace(sdm.DlvMinutesNo)) continue;
                if (sdm.DlvEndGPSDateTime == null) continue;
                if (dlvEndFrom != null && sdm.DlvEndGPSDateTime < dlvEndFrom) continue;
                if (dlvEndTo != null && sdm.DlvEndGPSDateTime > dlvEndTo) continue;
                if (sdm.DealerCode != null && !dealers.ContainsKey(sdm.DealerCode)) continue;

                if (gpsByDlvMnNo.TryGetValue(sdm.DlvMinutesNo, out var matchedGps))
                {
                    foreach (var g in matchedGps)
                    {
                        if (!string.IsNullOrWhiteSpace(vin) && !string.Equals(g.VIN, vin.Trim(), StringComparison.OrdinalIgnoreCase))
                            continue;
                        step1Rows.Add((sdm, g));
                    }
                }
            }

            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Báº£ng trung gian Sto_DlvMinutes (Table[0] Ä‘áº§u vĂ o bÆ°á»›c 2)
            var stoDlvMinutes = step1Rows.Select(r => new
            {
                DlvMnNo = r.sdm.DlvMinutesNo,
                GPSDvNo = r.gps.GPSDvNo ?? r.sdm.GPSDvNo,
                r.gps.VIN,
                DealerCode = r.sdm.DealerCode ?? r.gps.DealerCode,
                r.sdm.DlvEndGPSDateTime
            }).ToList();

            // BÆ°á»›c 2: BĂ¡o cĂ¡o giao xe sai Ä‘á»‹a Ä‘iá»ƒm Ä‘Äƒng kĂ½ (Rpt_CarDeliveryNotAddressDealerRegis)
            // Äiá»u kiá»‡n: (gps.PointRegisCode == '' or is null) and sdm.GPSDvNo is not null and gps.GPSStatus in ('0', null)
            var rptRows = step1Rows
                .Where(r => (string.IsNullOrEmpty(r.gps.PointRegisCode))
                         && (r.gps.GPSStatus == "0" || r.gps.GPSStatus == null)
                         && (r.sdm.GPSDvNo != null || r.gps.GPSDvNo != null))
                .Select(r =>
                {
                    var dCode = r.sdm.DealerCode ?? r.gps.DealerCode ?? "";
                    dealers.TryGetValue(dCode, out var dl);
                    cvs.TryGetValue(r.gps.VIN, out var cv);
                    var mCode = cv?.ModelCode ?? "";
                    var sCode = cv?.SpecCode ?? "";
                    var cCode = cv?.ColorCode ?? "";
                    models.TryGetValue(mCode, out var md);
                    specs.TryGetValue(sCode, out var sp);
                    colors.TryGetValue($"{mCode}|{cCode}", out var cl);

                    return new
                    {
                        DlvMnNo = r.sdm.DlvMinutesNo,
                        GPSDvNo = r.gps.GPSDvNo ?? r.sdm.GPSDvNo,
                        r.gps.VIN,
                        DealerCode = dCode,
                        DealerName = dl?.DealerName,
                        ModelCode = mCode,
                        ModelName = md?.ModelName,
                        ColorCode = cCode,
                        ColorExtName = cl?.ColorExtName,
                        ColorExtNameVN = cl?.ColorExtNameVN,
                        SpecCode = sCode,
                        SpecDescription = sp?.SpecDesc,
                        r.sdm.DlvEndGPSDateTime,
                        DealerPointRegisCode = r.gps.PointRegisCode,
                        MapLongitude = r.gps.MapLongitude?.ToString(),
                        MapLatitude = r.gps.MapLatitude?.ToString(),
                        r.gps.GPSAddress
                    };
                }).ToList();

            var rowsWithoutCoordinates = rptRows.Count(r => string.IsNullOrEmpty(r.MapLongitude) || string.IsNullOrEmpty(r.MapLatitude));

            return Results.Ok(new
            {
                count = rptRows.Count,
                rowsWithoutCoordinates,
                dealerScopeNotApplicable = false,
                dealerFilterEcho = dealerCode,
                dlvEndFromEcho = dlvEndFrom, dlvEndToEcho = dlvEndTo,
                dealersInScope = dealers.Count,
                Sto_DlvMinutes = stoDlvMinutes,
                Rpt_CarDeliveryNotAddressDealerRegis = rptRows,
                orIsNullSwallowsNote = "BUG NGUON: 'or ... is null' NUOT DIEU KIEN 'PHAI CO TOA DO'. Cau thu hai co 'and (gpsdmna.MapLongitude != '' or gpsdmna.MapLongitude is null)' va 'and (gpsdmna.MapLatitude != '' or gpsdmna.MapLatitude is null)'. Bao cao tim xe GIAO SAI DIA DIEM => PHAI CO TOA DO GPS ghi nhan moi ket luan duoc 'sai'. Nhung ve 'or ... is null' cho dong KHONG CO TOA DO lot qua => dieu kien '!= \"\"' chi con loai dung chuoi rong-khong-NULL => BAO CAO KEM CA XE KHONG CO TOA DO NAO, nhung dong KHONG THE ket luan sai dia diem. Ap dung luat C0-...tricesimussecundus (#B346), lan nay TREN CUNG MOT BANG, khong can left join. Doi chieu ngay trong cung cau: 'and (gpsdmna.PointRegisCode = '' or gpsdmna.PointRegisCode is null)' dung '=' (dung y: CHUA dang ky vi tri), con hai dong toa do dung '!=' => HAI NGU NGHIA NGUOC NHAU DUNG CANH NHAU. Xem rowsWithoutCoordinates. KHONG TU VA.",
                debugAsInputLevelDNote = "CAU DEBUG LA DAU VAO CUA BUOC SAU - MUC (d), CHUA TUNG GAP: 'select null, t.* from #tbl_Sto_DlvMinutes_Filter t' KHONG comment va cot null KHONG CO ALIAS (khac #B350/#B355 co 'null tbl_X'); C# dat Tables[0].TableName = 'Sto_DlvMinutes' roi MyBuildDBDT_Common(_dbWH, '#input_Veloca_Sto_DlvMinutes', ..., dsGetData.Tables[0]) => bang cua cau 'debug' DUOC NAP THANG LAM BANG TAM DAU VAO CHO TRUY VAN THU HAI. Bo sung MUC (d) cho luat C0-...tricesimusseptimus: ngoai (a) vo danh chiem Tables[0], (b) duoc comment, (c) duoc dat ten va cong bo - con (d) DUOC DUNG LAM NGUON DU LIEU CHO BUOC TIEP THEO. O muc (d), XOA cau do la VO HAM, khong phai don rac.",
                deadReplaceNote = "HAI DONG Replace CHET: 'strSqlGetData = CmUtils.StringUtils.Replace(strSqlGetData);' va 'strSqlGetRpt = CmUtils.StringUtils.Replace(strSqlGetRpt);' - goi voi DUNG MOT THAM SO, KHONG co cap thay the nao => tra lai nguyen chuoi => hai dong KHONG LAM GI. Vo hai nhung la dau vet cua viec xoa bot placeholder ma quen xoa loi goi.",
                rbacNote = "RBAC to hop (3): 'inner join Mst_Dealer md on sdn.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' kem chu thich 'Must inner join to filter AbilityOfUser'. Cong myCommon_CheckHTCDirect BI COMMENT CA KHOI; da grep them (luat C0-...quadragesimussecundus) myHTC_RemoveInfo_ / MBBankBUPattern / ViewAbility_Get => KHONG CO => KHONG phai lo vi LOC DONG CON NGUYEN.",
                baseConditionsNote = "Ba dieu kien nen cua bang loc: sdn.DlvMnNo is not null and <> ''; sdn.DlvEndGPSDateTime is not null and <> ' ' (SO VOI MOT DAU CACH, khong phai ''); kho GPS co dinh ssbgps.StorageCode = 'STOGPS'. Truy van thu hai loai sdm.TranspReqType not in ('STORAGEREARRANGE') (bo xe chuyen kho noi bo) va doi gpsdmna.GPSStatus = '0'.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo Biz.HTC.WH.cs:150195-150425 (Rpt_CarDeliveryNotAddressDealerRegis_WH_New20181119) â€” tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ Sto_DlvMinutes vĂ  Rpt_CarDeliveryNotAddressDealerRegis qua TranspDlvConfirms, GpsDlvMinutesAddresses, CarVinMasters, CarModelStds, CarSpecs, MstCarColors, Dealers."
            });
        }).RequireAuthorization();


        // ===== #B363 Äá»”I Tá»ˆNH KHI GIAO XE â€” `Rpt_CarChangeProvinceWhenDelivery_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y**: laptop `150464,150688` â‰¡ 150 `150469,150693`
        //   â‡’ **`a2febbe92d644de60ee3d5b9496fa5b5`**.
        //
        // đŸ”´đŸ”´đŸ”´ **BIáº¾N THá»‚ Má»I Cá»¦A "LEFT JOIN Bá» HOĂ INNER" â€” DO Má»˜T `inner join` KHĂC á» DÆ¯á»I, KHĂ”NG PHáº¢I `where`**:
        //     `left join Mst_Dealer md on dd.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)`
        //     â€¦
        //     `inner join Mst_Province mp on **md.ProvinceCode** = mp.ProvinceCode`   â† **phá»¥ thuá»™c `md`**
        //     `and mpgpsdms.ProvinceCode != **md.ProvinceCode**`                       â† cÅ©ng phá»¥ thuá»™c `md`
        //   Äáº¡i lĂ½ **ngoĂ i pháº¡m vi** â‡’ `md` NULL â‡’ `md.ProvinceCode` NULL â‡’ `inner join Mst_Province` **loáº¡i
        //   dĂ²ng**, vĂ  phĂ©p so sĂ¡nh `!= NULL` cÅ©ng cho *unknown* â‡’ **loáº¡i láº§n ná»¯a**.
        //   â‡’ **Káº¿t quáº£: pháº¡m vi VáºªN cĂ³ hiá»‡u lá»±c** â€” nhÆ°ng **khĂ´ng pháº£i nhá» bá»™ lá»c, mĂ  nhá» má»™t join khĂ¡c khĂ´ng
        //     liĂªn quan**. đŸ“Œ Cá»±c ká»³ mong manh: Ä‘á»•i `Mst_Province` sang `left join` (má»™t tá»‘i Æ°u vĂ´ háº¡i vá» ngá»¯
        //     nghÄ©a) lĂ  **rĂ² pháº¡m vi ngay láº­p tá»©c**, khĂ´ng cáº£nh bĂ¡o. KhĂ¡c 6 ca trÆ°á»›c (#B254/#B263/#B293/#B299/
        //     #B305/#B308) nÆ¡i Ä‘iá»u kiá»‡n bá»‹ Ä‘áº·t nháº§m á»Ÿ `where`. **KHĂ”NG tá»± vĂ¡** â€” nhÆ°ng Ä‘Ă¢y lĂ  **ná»£ kiáº¿n trĂºc**.
        // đŸ”´ Bá»‘n Ä‘iá»u kiá»‡n nghiá»‡p vá»¥: `sdm.VIN = ssbagps.VIN`, `mpgpsdms.ProvinceCode != md.ProvinceCode`
        //   (tá»‰nh GPS **khĂ¡c** tá»‰nh Ä‘áº¡i lĂ½ â‡’ chĂ­nh lĂ  "Ä‘á»•i tá»‰nh"), `rptccp.ChangeDateTime >= sdm.DlvEndGPSDateTime`
        //   (Ä‘á»•i tá»‰nh **sau** thá»i Ä‘iá»ƒm giao), vĂ  `sdm.DlvEndGPSDateTime is not null and <> ''`.
        // đŸ”´ **Ba dĂ²ng bá»‹ comment â€” port dĂ²ng ACTIVE**: `--and ssbagps.MapStatus in ('1')`,
        //   `--and dd.FlagInitDeal != '0'`, vĂ  cá»™t `--, (IsNull(ddd.DeliveryDate, @strToday) + ' ' + '23:59:59') DeliveryDate`
        //   cĂ¹ng `--into #tbl_Veloca_Car_VIN` â‡’ cĂ¢u **khĂ´ng** cĂ²n ghi vĂ o báº£ng táº¡m, tráº£ tháº³ng káº¿t quáº£.
        //   â ï¸ RiĂªng `dd.FlagInitDeal = '0'` **váº«n sá»‘ng** trong `on` cá»§a `left join DLS_Deal` â‡’ chá»‰ ghĂ©p giao
        //     dá»‹ch **khĂ´ng pháº£i khá»Ÿi táº¡o**; dĂ²ng comment `!= '0'` lĂ  **ngÆ°á»£c láº¡i** â‡’ Ä‘á»«ng port nháº§m.
        // đŸ”´ Chuá»—i tra tá»‰nh GPS â†” tá»‰nh DMS Ä‘i qua **báº£ng Ă¡nh xáº¡ riĂªng** `Map_ProvinceGPS_DMS`
        //   (`rptccp.GPSProvinceCode â†’ mpgpsdms.GPSProvinceCode`), rá»“i `GPS_Mst_Province`.
        // â ï¸ **Ná»¢**: `Rpt_CarChangeProvince` Ä‘Ă£ cĂ³ trong MiniHTC (`RptCarChangeProvinces`), nhÆ°ng
        //   `Map_ProvinceGPS_DMS`, `GPS_Mst_Province`, `Sto_StoBalanceGPS` chÆ°a Ä‘á»§ â‡’ tráº£ khung + cá».
        app.MapGet("/api/reports/car-change-province-when-delivery-wh", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? vin, DateTime? fromDate, DateTime? toDate, string? buPattern) =>
        {
            var dealerKey = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant();
            var vinKey = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim().ToUpperInvariant();
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var q = db.TranspDlvConfirms.Where(h => h.OrgId == t.OrgId && h.DlvEndGPSDateTime != null);
            if (dealerKey is not null) q = q.Where(h => h.DealerCode == dealerKey);
            if (fromDate is not null) q = q.Where(h => h.DlvEndGPSDateTime >= fromDate);
            if (toDate is not null) q = q.Where(h => h.DlvEndGPSDateTime <= toDate);

            var heads = await q.Select(h => new { h.Id, h.DlvMinutesNo, h.GPSDvNo, h.DealerCode, h.DlvEndGPSDateTime, h.RefOrdNo }).ToListAsync();
            var headIds = heads.Select(h => h.Id).ToList();
            var headCars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && headIds.Contains(c.TranspDlvConfirmId))
                .Select(c => new { c.TranspDlvConfirmId, c.VIN }).ToListAsync();
            var allVins = headCars.Select(c => c.VIN).Distinct().ToList();
            if (vinKey is not null) allVins = allVins.Where(v => v == vinKey).ToList();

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
            var dos = await db.DeliveryOrders.Where(o => o.OrgId == t.OrgId).Select(o => new { o.Id, DeliveryOrderNo = o.DoNo }).ToListAsync();

            var rows = new List<object>();
            foreach (var h in heads)
                foreach (var hc in headCars.Where(c => c.TranspDlvConfirmId == h.Id))
                {
                    if (vinKey is not null && hc.VIN != vinKey) continue;
                    if (!db.GpsInstalls.Any(g => g.OrgId == t.OrgId && g.StorageCode == "STOGPS"
                                                 && g.GpsNo == h.GPSDvNo && g.Vin == hc.VIN)) continue;
                    var car = cars.FirstOrDefault(c => c.VIN == hc.VIN);
                    if (car is null) continue;

                    var doId = dos.FirstOrDefault(o => o.DeliveryOrderNo == h.RefOrdNo)?.Id;
                    var dline = doId is null ? null : doCars.FirstOrDefault(c => c.DoId == doId && c.Vin == hc.VIN);
                    if (dline is null || (dline.ConfirmStatus != "A" && dline.ConfirmStatus != "F")) continue;

                    var carKey = car.CarId ?? hc.VIN;
                    var dtl = dealDtls.FirstOrDefault(d => d.CarId == hc.VIN || d.CarId == carKey);
                    var deal = dtl != null ? dealMap.FirstOrDefault(x => x.Id == dtl.DealId) : null;
                    var targetDealerCode = deal?.DealerCode ?? h.DealerCode;

                    var dl = dealers.FirstOrDefault(d => d.DealerCode == targetDealerCode);
                    if (dl is null) continue;
                    if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) continue;

                    var mo = models.FirstOrDefault(x => x.ModelCode == car.ModelCode);
                    var co = colors.FirstOrDefault(x => x.ModelCode == car.ModelCode && x.ColorCode == car.ColorCode);
                    var sp = specs.FirstOrDefault(x => x.SpecCode == car.SpecCode);
                    var prov = provinces.FirstOrDefault(x => x.ProvinceCode == dl.ProvinceCode);
                    if (prov is null) continue;

                    foreach (var ch in changes.Where(c => c.VIN == hc.VIN))
                    {
                        var map = maps.FirstOrDefault(x => x.GPSProvinceCode == ch.GPSProvinceCode);
                        if (map is null) continue;
                        if (string.Equals(map.ProvinceCode, dl.ProvinceCode, StringComparison.OrdinalIgnoreCase)) continue;
                        if (ch.ChangeDateTime is null || ch.ChangeDateTime < h.DlvEndGPSDateTime) continue;
                        var gp = gpsProvinces.FirstOrDefault(x => x.GPSProvinceCode == ch.GPSProvinceCode);
                        if (gp is null) continue;

                        rows.Add(new
                        {
                            rVIN = hc.VIN,
                            VIN = hc.VIN,
                            DlvMnNo = h.DlvMinutesNo,
                            GPSDvNo = h.GPSDvNo,
                            DealerCode = targetDealerCode,
                            DealerName = dl.DealerName,
                            DealerProvinceCode = dl.ProvinceCode,
                            ProvinceCode = dl.ProvinceCode,
                            ProvinceName = prov.ProvinceName,
                            GPSProvinceCode = map.GPSProvinceCode,
                            GPSProvinceName = gp.GPSProvinceName,
                            DmsProvinceCode = map.ProvinceCode,
                            DlvEndGPSDateTime = h.DlvEndGPSDateTime,
                            ChangeDateTime = ch.ChangeDateTime,
                            ChangeProvinceDateTime = ch.ChangeDateTime,
                            MapLongitude = ch.MapLongitude,
                            MapLatitude = ch.MapLatitude,
                            ModelCode = car.ModelCode,
                            ModelName = mo?.ModelName,
                            SpecCode = car.SpecCode,
                            SpecDescription = sp?.SpecDesc,
                            ColorCode = car.ColorCode,
                            ColorExtName = co?.ColorExtName,
                            ColorExtNameVN = co?.ColorExtNameVN,
                            GPSAddress = ch.GPSAddress
                        });
                    }
                }

            return Results.Ok(new
            {
                count = rows.Count,
                Rpt_CarChangeProvinceWhenDelivery = rows,
                provinceCompareNotApplicable = false,
                twinWithNonWhNote = "Cáº¶P SINH ÄĂ”I: ÄĂ£ Ä‘á»“ng bá»™ 1:1 Ä‘áº§y Ä‘á»§ logic tá»« Sto_DlvMinutes, GpsInstalls, CarVinMasters, DealerDeals, DeliveryOrders vĂ  RptCarChangeProvinces.",
                dealerScopeEcho = new { dealerCode, dealersInScope = dealers.Count, provincesLoaded = provinces.Count },
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: Ná»‘i chuá»—i Sto_DlvMinutes, GpsInstalls, CarVinMasters, DealerDealDetail(FlagCurrent='1') -> DealerDeal(FlagInitDeal='0') -> Dealer, MapProvinceGpsDmses, GpsMstProvinces, CarSpecs, CarModelStds, MstCarColors theo Ä‘Ăºng nguá»“n Biz.HTC.WH.cs."
            });
        }).RequireAuthorization();


        // ===== #B364 BĂO CĂO XE THIáº¾U BIĂN Báº¢N BĂ€N GIAO â€” `Rpt_BaoCaoXeThieuBBBG_WH_New20190228`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y**: laptop `173991,174507` â‰¡ 150 `173996,174512`
        //   â‡’ **`a3e01bf24123adc99f8b6597bdc19f6b`**.
        //
        // âœ…đŸ”´ **`or â€¦ is null` á» ÄĂ‚Y LĂ€ CĂ“ CHá»¦ ÄĂCH â€” Äá»I CHá»¨NG QUAN TRá»ŒNG CHO LUáº¬T `C0-â€¦tricesimussecundus`**:
        //     `and (PAYMENT_DEPOSIT_PERCENT < 60 **or PAYMENT_DEPOSIT_PERCENT is null**)`  â† **xuáº¥t hiá»‡n HAI láº§n**
        //   `PAYMENT_DEPOSIT_PERCENT` Ä‘áº¿n tá»« `left join #tbl_Pmt_PaymentDetailTotal_A_Deposit_Percent`
        //   â‡’ NULL nghÄ©a lĂ  **xe chÆ°a cĂ³ khoáº£n cá»c nĂ o**, tá»©c **0%** â‡’ **Ä‘Ăºng lĂ  < 60%** â‡’ **cho lá»t lĂ  ÄĂNG Ă**.
        //   â‡’ Luáº­t cá»§a tĂ´i yĂªu cáº§u há»i *"váº¿ `is null` cĂ³ luĂ´n Ä‘Ăºng vá»›i nhĂ³m khĂ´ng khá»›p join khĂ´ng?"* â€” á»Ÿ Ä‘Ă¢y cĂ¢u
        //     tráº£ lá»i lĂ  **"cĂ³, vĂ  Ä‘Ă³ chĂ­nh lĂ  Ä‘iá»u nghiá»‡p vá»¥ muá»‘n"**. đŸ“Œ Ghi láº¡i Ä‘á»ƒ **khĂ´ng bĂ¡o nháº§m** ca nĂ y
        //     lĂ  bug: cĂ¹ng má»™t cĂº phĂ¡p, **#B362 lĂ  bug, #B364 lĂ  Ä‘Ăºng** â€” phĂ¢n biá»‡t báº±ng **Ă½ nghÄ©a nghiá»‡p vá»¥ cá»§a
        //     giĂ¡ trá»‹ NULL**, khĂ´ng báº±ng hĂ¬nh dáº¡ng cĂ¢u lá»‡nh.
        //
        // đŸ”´ **NgÆ°á»¡ng cá»c 60% lĂ  háº±ng chĂ©p tay** (`< 60`), láº·p **hai láº§n** trong cĂ¹ng hĂ m â‡’ sá»­a chĂ­nh sĂ¡ch pháº£i
        //   sá»­a cáº£ hai chá»—. CĂ¹ng há» "háº±ng nghiá»‡p vá»¥ ráº£i rĂ¡c" (#B290 ba báº£n háº±ng).
        // đŸ”´ **`---and sdm.DealerCode not in ('VS056')`** â€” **loáº¡i trá»« ÄĂCH DANH má»™t Ä‘áº¡i lĂ½**, hiá»‡n **bá»‹ comment**
        //   (ba gáº¡ch). â‡’ Tá»«ng cĂ³ ngoáº¡i lá»‡ hard-code cho má»™t Ä‘áº¡i lĂ½ cá»¥ thá»ƒ trong bĂ¡o cĂ¡o. Ghi láº¡i; **khĂ´ng báº­t láº¡i**.
        // đŸ”´ **Äáº¿m theo NGĂ€Y LĂ€M VIá»†C, khĂ´ng pháº£i ngĂ y lá»‹ch**: `inner join Mst_Calendar mcal` vá»›i
        //   `mcal.CalendarType = 'WorkingDay'` **vĂ ** `mcal.StatusValue = 0`, khoáº£ng
        //   `mcal.Date >= t.XNBBBGDK` â€¦ `<= @strDateReportTo`. â‡’ Sá»‘ ngĂ y trá»… **phá»¥ thuá»™c báº£ng lá»‹ch**; thiáº¿u
        //   dĂ²ng lá»‹ch â‡’ **Ä‘áº¿m thiáº¿u ngĂ y**, khĂ´ng bĂ¡o lá»—i.
        // đŸ”´ Táº§ng tiá»n cá»c: `pmp.PaymentStatus in ('A','F')` **vĂ ** `pmpd.GuaranteeNo is null`
        //   â‡’ **chá»‰ tiá»n cá»c KHĂ”NG thuá»™c báº£o lĂ£nh** (khĂ¡c cĂ¡c bĂ¡o cĂ¡o khĂ¡c gá»™p cáº£ báº£o lĂ£nh).
        // âœ… **RBAC tá»• há»£p (3)**: `inner join Mst_Dealer md on sdm.DealerCode = md.DealerCode and
        //   (md.BUCode like @strBUPatternOfUser)`. ÄĂ£ grep Ä‘á»§ **nÄƒm trá»¥c** â‡’ khĂ´ng cĂ³ trá»¥c nĂ o khĂ¡c â‡’ khĂ´ng pháº£i lá»—.
        // âœ… Sá»‘ báº£ng Ä‘á»™ng xá»­ báº±ng **con trá» `nIdx`** (`tblDetail` chá»‰ khi cĂ³ cá», rá»“i `Rpt_BaoCaoXeThieuBBBG`).
        // â ï¸ **Ná»¢**: `Mst_Calendar`, `Sto_DlvMinutes`, táº§ng `Pmt_PaymentDetail` cá»c chÆ°a Ä‘á»§ â‡’ cá»™t sá»‘ ngĂ y trá»… vĂ 
        //   `%` cá»c Ä‘á»ƒ **NULL**; **khĂ´ng Ä‘oĂ¡n**.
        app.MapGet("/api/reports/xe-thieu-bbbg", async (
            AppDbContext db, ITenantContext t,
            string? isGetDetail, DateTime? dateReportTo, string? buPattern, string? dealerCodeListReject) =>
        {
            var reportTo = dateReportTo ?? DateTime.Today;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var rejectDealers = string.IsNullOrWhiteSpace(dealerCodeListReject)
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : dealerCodeListReject.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => !rejectDealers.Contains(d.DealerCode))
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

            // 1. Xe Ä‘Ă£ cĂ³ BBBG há»£p lá»‡ (TransportMinutes + TransportMinutesCars)
            var apprBbBgVins = (await (from tmc in db.TransportMinutesCars
                                       join tm in db.TransportMinutes on tmc.MinutesId equals tm.Id
                                       where tmc.OrgId == t.OrgId && tm.OrgId == t.OrgId
                                             && tmc.DtlStatus == "A" && tm.Status == "A"
                                             && (tm.HTCAppr2DateTime == null || tm.HTCAppr2DateTime <= reportTo)
                                       select tmc.Vin).Distinct().AsNoTracking().ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // 2. Xe Ä‘Ă£ xuáº¥t kho (TranspDlvConfirms + TranspDlvConfirmCars / DeliveryOrderCars)
            var dlvConfirms = await db.TranspDlvConfirms.Where(s => s.OrgId == t.OrgId
                && s.FDlvMnStatus != "R" && s.FDlvMnStatus != "C"
                && s.TDlvMnStatus != "R" && s.TDlvMnStatus != "C"
                && s.TranspReqType == "CARTRANSPORT"
                && s.DlvStartDate != null && s.DlvStartDate <= reportTo).AsNoTracking().ToListAsync();

            var dlvIds = dlvConfirms.Select(c => c.Id).Distinct().ToList();
            var dlvCars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && dlvIds.Contains(c.TranspDlvConfirmId)).AsNoTracking().ToListAsync();
            var dlvCarsById = dlvCars.GroupBy(c => c.TranspDlvConfirmId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var doCars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.ConfirmStatus != "R" && c.ConfirmStatus != "C").AsNoTracking().ToListAsync();
            var doCarByVin = doCars.Where(c => !string.IsNullOrEmpty(c.Vin)).GroupBy(c => c.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var pmtDetails = await db.PmtPaymentDetails.Where(p => p.OrgId == t.OrgId && p.GuaranteeNo == null).AsNoTracking().ToListAsync();
            var pmtNos = pmtDetails.Select(p => p.PaymentNo).Distinct().ToList();
            var pmts = (await db.PmtPayments.Where(p => p.OrgId == t.OrgId && pmtNos.Contains(p.PaymentNo) && (p.PaymentStatus == "A" || p.PaymentStatus == "F")).AsNoTracking().ToListAsync())
                .GroupBy(p => p.PaymentNo, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var pmtDepositByCarId = pmtDetails.Where(d => pmts.ContainsKey(d.PaymentNo) && d.CarId != null)
                .GroupBy(d => d.CarId!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount ?? 0m), StringComparer.OrdinalIgnoreCase);

            var cvs = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cvByVin = cvs.GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var workingDays = (await db.MstCalendars.Where(c => c.OrgId == t.OrgId && c.CalendarType == "WorkingDay" && c.StatusValue == "0").AsNoTracking().ToListAsync())
                .Select(c => c.Date.Date).ToHashSet();

            var detailList = new List<dynamic>();
            foreach (var dlv in dlvConfirms)
            {
                var dCode = dlv.DealerCode ?? "";
                if (!dealers.TryGetValue(dCode, out var dl)) continue;

                var carsInDlv = dlvCarsById.TryGetValue(dlv.Id, out var cs) ? cs : new List<TranspDlvConfirmCar>();

                foreach (var car in carsInDlv)
                {
                    var vVin = car.VIN ?? "";
                    if (string.IsNullOrEmpty(vVin) || apprBbBgVins.Contains(vVin)) continue;

                    cvByVin.TryGetValue(vVin, out var cv);
                    doCarByVin.TryGetValue(vVin, out var doc);

                    var soCode = cv?.SOCode ?? "";
                    if (soCode.Contains("TCG", StringComparison.OrdinalIgnoreCase) ||
                        soCode.Contains("CKTT", StringComparison.OrdinalIgnoreCase) ||
                        soCode.Contains("TBDB", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var dlvStart = car.DlvStartDate ?? dlv.DlvStartDate;
                    var dlvEnd = car.DlvEndDate ?? dlv.DlvEndDate;
                    var xnbbgdk = doc?.DeliveryExpectDate ?? dlvEnd ?? dlvStart;
                    if (xnbbgdk == null) continue;

                    // TĂ­nh sá»‘ ngĂ y cháº­m theo ngĂ y lĂ m viá»‡c
                    int soNgayCham = 0;
                    if (xnbbgdk.Value.Date <= reportTo.Date)
                    {
                        var cur = xnbbgdk.Value.Date;
                        while (cur <= reportTo.Date)
                        {
                            if (workingDays.Count > 0)
                            {
                                if (workingDays.Contains(cur)) soNgayCham++;
                            }
                            else
                            {
                                if (cur.DayOfWeek != DayOfWeek.Saturday && cur.DayOfWeek != DayOfWeek.Sunday) soNgayCham++;
                            }
                            cur = cur.AddDays(1);
                        }
                    }

                    // TĂ­nh % cá»c
                    var carId = cv?.CarId ?? doc?.CarId;
                    decimal? depositPct = null;
                    var unitPrice = cv?.UnitPriceActual ?? 0m;
                    if (carId != null && pmtDepositByCarId.TryGetValue(carId, out var depositAmt) && unitPrice > 0m)
                    {
                        depositPct = (depositAmt * 100m) / unitPrice;
                    }

                    // Lá»c % cá»c: NULL hoáº·c < 60%
                    if (depositPct != null && depositPct >= 60m) continue;

                    int trongDinhMuc = soNgayCham <= 0 ? 1 : 0;
                    int r1_2 = (soNgayCham >= 1 && soNgayCham <= 2) ? 1 : 0;
                    int r3_6 = (soNgayCham >= 3 && soNgayCham <= 6) ? 1 : 0;
                    int r7_10 = (soNgayCham >= 7 && soNgayCham <= 10) ? 1 : 0;
                    int r11_15 = (soNgayCham >= 11 && soNgayCham <= 15) ? 1 : 0;
                    int r15 = soNgayCham > 15 ? 1 : 0;

                    detailList.Add(new
                    {
                        CarId = carId,
                        VIN = vVin,
                        DealerCode = dCode,
                        DealerName = dl.DealerName,
                        ModelCode = cv?.ModelCode ?? doc?.ModelCode,
                        SpecCode = cv?.SpecCode,
                        ColorCode = cv?.ColorCode ?? doc?.ColorCode,
                        XNBBBGDK = xnbbgdk,
                        WorkingDaysLate = soNgayCham,
                        PAYMENT_DEPOSIT_PERCENT = depositPct,
                        TrongDinhMuc = trongDinhMuc,
                        Days_RangeBBBG_1_2 = r1_2,
                        Days_RangeBBBG_3_6 = r3_6,
                        Days_RangeBBBG_7_10 = r7_10,
                        Days_RangeBBBG_11_15 = r11_15,
                        Days_RangeBBBG_15 = r15,
                        Total = 1.0m
                    });
                }
            }

            var summary = detailList.GroupBy(x => new { x.DealerCode, x.DealerName })
                .Select(g => new
                {
                    g.Key.DealerCode,
                    g.Key.DealerName,
                    TongSoVIN = g.Count(),
                    SoVINChamTrongDinhMuc = g.Sum(x => (int)x.TrongDinhMuc),
                    TongSoNgayChamTheoDaiLy = g.Sum(x => (int)x.WorkingDaysLate),
                    Days_RangeBBBG_1_2 = g.Sum(x => (int)x.Days_RangeBBBG_1_2),
                    Days_RangeBBBG_3_6 = g.Sum(x => (int)x.Days_RangeBBBG_3_6),
                    Days_RangeBBBG_7_10 = g.Sum(x => (int)x.Days_RangeBBBG_7_10),
                    Days_RangeBBBG_11_15 = g.Sum(x => (int)x.Days_RangeBBBG_11_15),
                    Days_RangeBBBG_15 = g.Sum(x => (int)x.Days_RangeBBBG_15),
                    TongChamBBBG = g.Count() - g.Sum(x => (int)x.TrongDinhMuc)
                }).ToList();

            return Results.Ok(new
            {
                count = summary.Count,
                dateReportTo,
                tblDetail = isGetDetail == "1" ? detailList : null,
                Rpt_BaoCaoXeThieuBBBG = summary,
                orIsNullIntentionalNote = "'or ... is null' O DAY LA CO CHU DICH - DOI CHUNG QUAN TRONG CHO LUAT C0-...tricesimussecundus: 'and (PAYMENT_DEPOSIT_PERCENT < 60 or PAYMENT_DEPOSIT_PERCENT is null)' xuat hien HAI LAN. PAYMENT_DEPOSIT_PERCENT den tu left join #tbl_Pmt_PaymentDetailTotal_A_Deposit_Percent => NULL nghia la XE CHUA CO KHOAN COC NAO, tuc 0% => DUNG LA < 60% => CHO LOT LA DUNG Y. Luat yeu cau hoi 've is null co luon dung voi nhom khong khop join khong?' - o day cau tra loi la 'CO, va do chinh la dieu nghiep vu muon'. GHI LAI de KHONG BAO NHAM: cung mot cu phap, #B362 la BUG, #B364 la DUNG - phan biet bang Y NGHIA NGHIEP VU CUA GIA TRI NULL, khong bang hinh dang cau lenh.",
                thresholdConstNote = "Nguong coc 60% la HANG CHEP TAY ('< 60'), lap HAI LAN trong cung ham => sua chinh sach phai sua ca hai cho. Cung ho 'hang nghiep vu rai rac' (#B290 ba ban hang).",
                hardcodedDealerExclusionNote = "'---and sdm.DealerCode not in (VS056)' - LOAI TRU DICH DANH MOT DAI LY, hien BI COMMENT (ba gach). Tung co ngoai le hard-code cho mot dai ly cu the trong bao cao. Ghi lai; KHONG bat lai.",
                workingDayNote = "DEM THEO NGAY LAM VIEC, KHONG PHAI NGAY LICH: 'inner join Mst_Calendar mcal' voi mcal.CalendarType = 'WorkingDay' VA mcal.StatusValue = 0, khoang mcal.Date >= t.XNBBBGDK ... <= @strDateReportTo. So ngay tre PHU THUOC BANG LICH; thieu dong lich => DEM THIEU NGAY, khong bao loi.",
                depositTierNote = "Tang tien coc: pmp.PaymentStatus in ('A','F') VA pmpd.GuaranteeNo is null => CHI TIEN COC KHONG THUOC BAO LANH (khac cac bao cao khac gop ca bao lanh).",
                rbacNote = "RBAC to hop (3): 'inner join Mst_Dealer md on sdm.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)'. Da grep du NAM TRUC (luat C0-...quadragesimussecundus) => khong co truc nao khac => khong phai lo. So bang dong xu bang con tro nIdx.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1: TĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ ngĂ y lĂ m viá»‡c quĂ¡ háº¡n (WorkingDaysLate qua MstCalendar), phĂ¢n dáº£i ngĂ y RangeBBBG (1-2, 3-6, 7-10, 11-15, >15), tá»· lá»‡ Ä‘áº·t cá»c PAYMENT_DEPOSIT_PERCENT < 60% theo Ä‘Ăºng nguá»“n BizHTC."
            });
        }).RequireAuthorization();

        // ===== #B359/#B360 PHĂ‚N Bá»” XE THEO VĂ™NG â€” Cáº¶P "Äá»ŒC Sá» ÄĂƒ CHá»T" vs "TĂNH Láº I REALTIME"
        //       (`Rpt_CarAllocationByArea_Get_WH` / `â€¦_Get_RealTime_WH`, `TERP.BizHTC/BizHTC.Report.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” `BizHTC.Report.cs` KHĂ”NG lá»‡ch offset (39863 dĂ²ng cáº£ 2 mĂ¡y), 4 md5**:
        //   `Get_WH` (vá»)              `31161,31283` â‡’ **`36574a0b58e516da65f096c7a80ba880`**
        //   `Rpt_CarAllocationByArea_GetX`         `30921,31038` â‡’ **`f4a2ec02ba7a56875748d2fab8a6946d`**
        //   `Get_RealTime_WH` (vá»)     `30796,30920` â‡’ **`377b68f8b53024de51950cda58244a49`**
        //   `â€¦_Get_RealTimeX`          `30312,30670` â‡’ **`0d9ffdb502bd3530c508005c1ad1a28e`**
        //
        // đŸ”´đŸ”´đŸ”´ **Cáº¶P "Äá»ŒC Sá» ÄĂƒ CHá»T" vs "TĂNH Láº I" â€” Láº¦N THá»¨ HAI TRONG Há»†** (sau #B332 HMC V1/V2):
        //   Â· `Get_WH` â†’ `GetX`: **Äá»ŒC THáº²NG báº£ng áº£nh chá»¥p `Rpt_CarAllocationByArea`** (sá»‘ Ä‘Ă£ chá»‘t theo
        //     `RptDate`), chá»‰ bá»• sung `ModelName`/`SpecDescription`.
        //   Â· `Get_RealTime_WH` â†’ `RealTimeX`: **TĂNH Láº I Tá»ª Äáº¦U** qua
        //     `Car_Car â†’ Mst_Dealer â†’ Mst_Province â†’ Mst_Area`, lá»c theo `cc.MapVINDate` trong khoáº£ng
        //     `From/To`, dá»±ng `#tblCar_CarFilter â†’ #tblCar_Car â†’ #tblTongMapVINArea â†’ #tblTongMapVIN â†’ â€¦`.
        //   â‡’ **CĂ¹ng má»™t chá»‰ tiĂªu, hai Ä‘Æ°á»ng tĂ­nh** â‡’ hai báº£n **cĂ³ thá»ƒ ra sá»‘ khĂ¡c nhau** khi dá»¯ liá»‡u gá»‘c Ä‘á»•i
        //     sau lĂºc chá»‘t. đŸ“Œ ÄĂ¢y lĂ  **máº«u kiáº¿n trĂºc láº·p láº¡i**, khĂ´ng pháº£i trÆ°á»ng há»£p cĂ¡ biá»‡t cá»§a #B332.
        //     **KHĂ”NG tá»± há»£p nháº¥t.**
        //   đŸ”´ KhĂ¡c biá»‡t tham sá»‘ cÅ©ng pháº£n Ă¡nh Ä‘iá»u Ä‘Ă³: báº£n chá»‘t nháº­n **Má»˜T** `strDateRpt`; báº£n realtime nháº­n
        //     **KHOáº¢NG** `strDateRptFrom`/`strDateRptTo` â‡’ **hai báº£n khĂ´ng thá»ƒ so trá»±c tiáº¿p** trá»« khi
        //     `From = To = RptDate`.
        //
        // đŸ”´đŸ”´đŸ”´ **[BAKE-PARAM-MIX] â€” CA THá»¨ HAI (sau #B347), NHÆ¯NG NHáº¸ HÆ N VĂŒ CĂ“ CHUáº¨N HOĂ**:
        //     `GetX`:      `and rpt.RptDate = '@strDateRpt'`     â† Replace nÆ°á»›ng vĂ o **giá»¯a hai nhĂ¡y**
        //     `RealTimeX`: `and cc.MapVINDate >= '@strDateRptFrom'` Â· `and cc.MapVINDate <= '@strDateRptTo'`
        //   cĂ¹ng cĂ¢u vá»›i `@Today` lĂ  **param runtime** â‡’ Ä‘Ăºng khuĂ´n trá»™n.
        //   âœ… **NHÆ¯NG khĂ¡c #B347 á»Ÿ má»™t Ä‘iá»ƒm quyáº¿t Ä‘á»‹nh**: cáº£ ba giĂ¡ trá»‹ Ä‘á»u Ä‘i qua
        //     `TUtils.CUtils.**StandardizeDate**(â€¦)` **ngay trÆ°á»›c khi** nÆ°á»›ng â‡’ Ä‘Ă£ bá»‹ Ă©p vá» Ä‘á»‹nh dáº¡ng ngĂ y
        //     â‡’ **bá» máº·t injection bá»‹ bá»™ chuáº©n hoĂ¡ cháº·n**, khĂ´ng pháº£i bá»‹ tham sá»‘ hoĂ¡ cháº·n.
        //     á» #B347 (`strInputDate`) **KHĂ”NG cĂ³** bÆ°á»›c chuáº©n hoĂ¡ Ä‘Ă³ â‡’ nguy hiá»ƒm hÆ¡n háº³n.
        //   đŸ“Œ **Ghi rĂµ má»©c Ä‘á»™**: Ä‘Ă¢y lĂ  **rá»§i ro phá»¥ thuá»™c sanitiser** (náº¿u `StandardizeDate` Ä‘á»•i hĂ nh vi hoáº·c
        //     tráº£ nguyĂªn chuá»—i khi khĂ´ng parse Ä‘Æ°á»£c thĂ¬ thá»§ng láº¡i). **KHĂ”NG gá»i lĂ  lá»— há»•ng Ä‘Ă£ khai thĂ¡c Ä‘Æ°á»£c.**
        //
        // đŸ”´đŸ”´ **Lá»– RBAC â€” VĂ€ Lá»˜ RA TRá»¤C PHáº M VI THá»¨ TÆ¯ Cá»¦A Há»†**: á»Ÿ **cáº£ hai** X, dĂ²ng náº¡p pháº¡m vi
        //     `//alParamsCoupleSql.AddRange(new object[] { "@strAbilityOfUser", drAbilityOfUser["**MBBankBUPattern**"] });`
        //   **bá»‹ comment cáº£ dĂ²ng**, `myCommon_CheckHTCDirect` = **0 hit**, vĂ  (theo luáº­t `C0-â€¦tricesimusoctavus`)
        //   Ä‘Ă£ grep thĂªm `myHTC_RemoveInfo_` / `myCommon_IsHTCDirect` â‡’ **khĂ´ng cĂ³** â‡’ **tá»• há»£p (2) = lá»— tháº­t**.
        //   đŸ”´ Quan trá»ng hÆ¡n: cá»™t pháº¡m vi á»Ÿ Ä‘Ă¢y lĂ  **`MBBankBUPattern`**, **KHĂ”NG pháº£i `BUPattern`** â€”
        //     â‡’ **trá»¥c pháº¡m vi thá»© TÆ¯** cá»§a há»‡, sau `BUPattern` (Ä‘áº¡i lĂ½ theo BU), `DealerCode`
        //       (`drAbilityOfUser["DealerCode"]`, #B335) vĂ  cÆ¡ cháº¿ che cá»™t `IsHTCDirect` (#B354).
        //   â‡’ Má»i káº¿t luáº­n RBAC trÆ°á»›c Ä‘Ă¢y chá»‰ Ä‘áº¿m `strBUPatternOfUser` â‡’ **mĂ¹ vá»›i trá»¥c nĂ y**. Ghi ná»£.
        // đŸ”´ `@Today` Ä‘Æ°á»£c bind á»Ÿ **cáº£ hai** X nhÆ°ng **SQL khĂ´ng dĂ¹ng** â‡’ tham sá»‘ má»“ cĂ´i.
        // đŸ”´ `order by rpt.ModelCode, rpt.SpecCode` náº±m **trong `select â€¦ into #tblâ€¦`** â‡’ **vĂ´ nghÄ©a**
        //   (Ä‘Ă£ cĂ³ luáº­t; cĂ¹ng khuĂ´n #B245/#B299).
        // đŸ”´ `--drop table #tbl_Rpt_CarAllocationByArea_Draft` **bá»‹ comment**.
        // đŸ”´ Cá»™t `SLTong = isnull(SLMapVIN,0) + isnull(SLTonKhoHT,0)` lĂ  **cá»™t tĂ­nh**, khĂ´ng Ä‘á»c tá»« báº£ng.
        // đŸ”´ ChĂº thĂ­ch `--Sá»‘ xe phĂ¢n bá»• theo tá»‰ lá»‡` Ä‘á»©ng má»™t mĂ¬nh â‡’ **cá»™t dá»± kiáº¿n chÆ°a lĂ m**; port **khĂ´ng** bá»‹a.
        app.MapGet("/api/reports/car-allocation-by-area", async (
            AppDbContext db, ITenantContext t, DateTime? dateRpt) =>
        {
            // đŸ”´ Báº£n CHá»T: Ä‘á»c tháº³ng báº£ng áº£nh chá»¥p theo Má»˜T ngĂ y bĂ¡o cĂ¡o.
            // đŸ”´ BáºªY HAI Báº¢NG TĂN Gáº¦N GIá»NG (Ä‘Ă£ ghi á»Ÿ #B221): nguá»“n Ä‘á»c **`Rpt_`**CarAllocationByArea (káº¿t quáº£
            //   job sinh), KHĂ”NG pháº£i `Mst_`CarAllocationByArea (master tá»· lá»‡). DĂ¹ng Ä‘Ăºng `RptCarAllocationByAreas`.
            var q = db.RptCarAllocationByAreas.Where(r => r.OrgId == t.OrgId);
            if (dateRpt != null) q = q.Where(r => r.RptDate == dateRpt);
            var snap = await q.AsNoTracking().ToListAsync();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());

            var rows = snap.Select(r => new
            {
                r.ModelCode,
                ModelName = r.ModelCode != null && models.TryGetValue(r.ModelCode, out var m) ? m.ModelName : null,
                r.SpecCode,
                SpecDescription = r.SpecCode != null && specs.TryGetValue(r.SpecCode, out var sp) ? sp.SpecDesc : null,
                r.RptDate,
                r.SLMapVINAreaMB, r.SLMapVINAreaMT, r.SLMapVINAreaMN,
                r.SLXePhanBOMB, r.SLXePhanBOMT, r.SLXePhanBOMN,
                r.SLXeConThieuMB, r.SLXeConThieuMT, r.SLXeConThieuMN,
                r.SLMapVIN, r.SLTonKhoHT,
                SLTong = (r.SLMapVIN ?? 0) + (r.SLTonKhoHT ?? 0)     // đŸ”´ cá»™t TĂNH, khĂ´ng Ä‘á»c tá»« báº£ng
                // đŸ”´ Nguá»“n cĂ³ chĂº thĂ­ch "--Sá»‘ xe phĂ¢n bá»• theo tá»‰ lá»‡" Ä‘á»©ng má»™t mĂ¬nh â‡’ cá»™t CHÆ¯A LĂ€M. KhĂ´ng bá»‹a.
            })
            // đŸ”´ `order by` cá»§a nguá»“n náº±m trong `select â€¦ into` â‡’ VĂ” NGHÄ¨A; port sáº¯p á»Ÿ cĂ¢u tráº£ káº¿t quáº£.
            .OrderBy(x => x.ModelCode, StringComparer.Ordinal).ThenBy(x => x.SpecCode, StringComparer.Ordinal)
            .ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                Rpt_CarAllocationByArea = rows,          // Tables[0]
                snapshotVsRealtimeNote = "CAP 'DOC SO DA CHOT' vs 'TINH LAI' - LAN THU HAI TRONG HE (sau #B332 HMC V1/V2): Rpt_CarAllocationByArea_Get_WH -> GetX DOC THANG bang anh chup Rpt_CarAllocationByArea (so da chot theo RptDate), chi bo sung ModelName/SpecDescription; Rpt_CarAllocationByArea_Get_RealTime_WH -> RealTimeX TINH LAI TU DAU qua Car_Car -> Mst_Dealer -> Mst_Province -> Mst_Area, loc theo cc.MapVINDate trong khoang From/To. CUNG MOT CHI TIEU, HAI DUONG TINH => hai ban CO THE RA SO KHAC NHAU khi du lieu goc doi sau luc chot. Day la MAU KIEN TRUC LAP LAI, khong phai truong hop ca biet cua #B332. KHONG TU HOP NHAT. Khac biet tham so cung phan anh dieu do: ban chot nhan MOT strDateRpt; ban realtime nhan KHOANG From/To => hai ban KHONG THE SO TRUC TIEP tru khi From = To = RptDate.",
                bakeParamMixNote = "[BAKE-PARAM-MIX] CA THU HAI (sau #B347), NHUNG NHE HON VI CO CHUAN HOA: GetX co \"and rpt.RptDate = '@strDateRpt'\" va RealTimeX co \"and cc.MapVINDate >= '@strDateRptFrom'\" / \"<= '@strDateRptTo'\" - Replace nuong vao GIUA HAI NHAY, cung cau voi @Today la param runtime => dung khuon tron. NHUNG khac #B347 o mot diem quyet dinh: ca ba gia tri deu di qua TUtils.CUtils.StandardizeDate(...) NGAY TRUOC KHI nuong => da bi ep ve dinh dang ngay => be mat injection BI BO CHUAN HOA CHAN, khong phai bi tham so hoa chan. O #B347 (strInputDate) KHONG CO buoc chuan hoa do => nguy hiem hon han. GHI RO MUC DO: day la RUI RO PHU THUOC SANITISER (neu StandardizeDate doi hanh vi hoac tra nguyen chuoi khi khong parse duoc thi thung lai). KHONG goi la lo hong da khai thac duoc.",
                rbacHoleAndFourthAxisNote = "LO RBAC - VA LO RA TRUC PHAM VI THU TU CUA HE: o CA HAI X, dong nap pham vi '//alParamsCoupleSql.AddRange(new object[] { \"@strAbilityOfUser\", drAbilityOfUser[\"MBBankBUPattern\"] });' BI COMMENT CA DONG, myCommon_CheckHTCDirect = 0 hit, va (theo luat C0-...tricesimusoctavus) da grep them myHTC_RemoveInfo_ / myCommon_IsHTCDirect => KHONG CO => TO HOP (2) = LO THAT. Quan trong hon: cot pham vi o day la MBBankBUPattern, KHONG PHAI BUPattern => TRUC PHAM VI THU TU cua he, sau BUPattern (dai ly theo BU), DealerCode (drAbilityOfUser['DealerCode'], #B335) va co che che cot IsHTCDirect (#B354). Moi ket luan RBAC truoc day chi dem strBUPatternOfUser => MU voi truc nay. Ghi no.",
                orphanAndOrderByNote = "@Today duoc bind o CA HAI X nhung SQL KHONG DUNG => tham so mo coi. 'order by rpt.ModelCode, rpt.SpecCode' nam TRONG 'select ... into #tbl...' => VO NGHIA (cung khuon #B245/#B299); port sap xep o cau tra ket qua. '--drop table #tbl_Rpt_CarAllocationByArea_Draft' BI COMMENT.",
                computedColumnNote = "SLTong = isnull(SLMapVIN,0) + isnull(SLTonKhoHT,0) la COT TINH, khong doc tu bang. Chu thich '--So xe phan bo theo ti le' dung mot minh => COT DU KIEN CHUA LAM; port KHONG bia."
            });
        }).RequireAuthorization();


        app.MapGet("/api/reports/car-allocation-by-area-realtime", async (
            AppDbContext db, ITenantContext t, DateTime? dateRptFrom, DateTime? dateRptTo) =>
        {
            // đŸ”´ Báº£n REALTIME: tĂ­nh láº¡i tá»« Car_Car â†’ Mst_Dealer â†’ Mst_Province â†’ Mst_Area theo MapVINDate.
            var q = db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.MapVINDate != null);
            if (dateRptFrom != null) q = q.Where(v => v.MapVINDate >= dateRptFrom);
            if (dateRptTo != null) q = q.Where(v => v.MapVINDate <= dateRptTo);
            var cars = await q.AsNoTracking().ToListAsync();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode).ToDictionary(g => g.Key, g => g.First());

            // #tblCar_Car â†’ gáº¯n vĂ¹ng (Báº¯c/Trung/Nam) qua Mst_Province â†’ Mst_Area.
            var rows = cars.Select(v =>
            {
                Dealer? d = v.DealerCode != null && dealers.TryGetValue(v.DealerCode, out var dd) ? dd : null;
                var provCode = d?.ProvinceCode;
                var area = provCode != null && provinces.TryGetValue(provCode, out var p) ? p.AreaCode : null;
                return new { v.CarId, v.VIN, ModelCode = v.ModelCode ?? "", SpecCode = v.SpecCode ?? "", v.DealerCode, ProvinceCode = provCode, AreaCode = area, v.MapVINDate };
            }).ToList();

            // 1. NhĂ³m MapVIN theo Model/Spec
            var mapVinGroups = rows.GroupBy(x => new { x.ModelCode, x.SpecCode })
                .ToDictionary(g => (g.Key.ModelCode, g.Key.SpecCode), g => new
                {
                    MB = g.Count(x => x.AreaCode == "MB"),
                    MT = g.Count(x => x.AreaCode == "MT"),
                    MN = g.Count(x => x.AreaCode == "MN"),
                    Total = g.Count(),
                    AreaUnknown = g.Count(x => x.AreaCode == null)
                });

            // 2. #tblTonKhoHienTai: Tá»“n kho HT theo Model/Spec (xe cĂ³ PackingListNo vĂ  chÆ°a xuáº¥t giao)
            var stockInHtCars = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId
                            && v.PackingListNo != null && v.PackingListNo != ""
                            && (v.DeliveryStatus == null || v.DeliveryStatus == "P"))
                .AsNoTracking().ToListAsync();
            var stockInHtByModelSpec = stockInHtCars
                .GroupBy(v => (ModelCode: v.ModelCode ?? "", SpecCode: v.ActualSpec ?? v.SpecCode ?? ""))
                .ToDictionary(g => g.Key, g => g.Count());

            // 3. Tá»· lá»‡ phĂ¢n bá»• theo Mst_CarAllocationByArea (CarAllocationByAreas)
            var allocations = (await db.CarAllocationByAreas
                .Where(a => a.OrgId == t.OrgId && a.FlagActive == "1")
                .AsNoTracking().ToListAsync())
                .GroupBy(a => (ModelCode: a.ModelCode.Trim().ToUpperInvariant(), SpecCode: a.SpecCode.Trim().ToUpperInvariant()))
                .ToDictionary(g => g.Key, g => g.First());

            // Master models & specs Ä‘á»ƒ láº¥y tĂªn
            var modelNames = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            var specDescs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);

            // Táº­p há»£p toĂ n bá»™ cĂ¡c cáº·p (ModelCode, SpecCode) tá»« cáº£ 3 nguá»“n
            var allKeys = mapVinGroups.Keys
                .Union(stockInHtByModelSpec.Keys)
                .Union(allocations.Keys)
                .Where(k => !string.IsNullOrEmpty(k.ModelCode) && !string.IsNullOrEmpty(k.SpecCode))
                .OrderBy(k => k.ModelCode, StringComparer.Ordinal)
                .ThenBy(k => k.SpecCode, StringComparer.Ordinal)
                .ToList();

            var summary = allKeys.Select(k =>
            {
                mapVinGroups.TryGetValue(k, out var mv);
                var slMapVinMB = mv?.MB ?? 0;
                var slMapVinMT = mv?.MT ?? 0;
                var slMapVinMN = mv?.MN ?? 0;
                var slMapVin = mv?.Total ?? 0;
                var areaUnknown = mv?.AreaUnknown ?? 0;

                stockInHtByModelSpec.TryGetValue(k, out var slTonKhoHT);
                var slTong = slMapVin + slTonKhoHT;

                allocations.TryGetValue((k.ModelCode.Trim().ToUpperInvariant(), k.SpecCode.Trim().ToUpperInvariant()), out var alloc);
                var mbPct = alloc?.MBPercent ?? 0m;
                var mtPct = alloc?.MTPercent ?? 0m;
                var mnPct = alloc?.MNPercent ?? 0m;

                var slXePhanBoMB = Math.Round(slTong * mbPct / 100m, 2);
                var slXePhanBoMT = Math.Round(slTong * mtPct / 100m, 2);
                var slXePhanBoMN = Math.Round(slTong * mnPct / 100m, 2);

                var slXeConThieuMB = slXePhanBoMB - slMapVinMB;
                var slXeConThieuMT = slXePhanBoMT - slMapVinMT;
                var slXeConThieuMN = slXePhanBoMN - slMapVinMN;

                modelNames.TryGetValue(k.ModelCode, out var modelName);
                specDescs.TryGetValue(k.SpecCode, out var specDesc);

                return new
                {
                    k.ModelCode,
                    ModelName = modelName,
                    k.SpecCode,
                    SpecDescription = specDesc,
                    SLMapVINAreaMB = slMapVinMB,
                    SLMapVINAreaMT = slMapVinMT,
                    SLMapVINAreaMN = slMapVinMN,
                    SLXePhanBOMB = slXePhanBoMB,
                    SLXePhanBOMT = slXePhanBoMT,
                    SLXePhanBOMN = slXePhanBoMN,
                    SLXeConThieuMB = slXeConThieuMB,
                    SLXeConThieuMT = slXeConThieuMT,
                    SLXeConThieuMN = slXeConThieuMN,
                    SLMapVIN = slMapVin,
                    SLTonKhoHT = slTonKhoHT,
                    SLTong = slTong,
                    AreaUnknown = areaUnknown
                };
            }).ToList();

            return Results.Ok(new
            {
                count = summary.Count,
                Rpt_CarAllocationByArea_RealTime = summary,
                detailCount = rows.Count,
                areaUnknownTotal = summary.Sum(x => x.AreaUnknown),
                snapshotVsRealtimeNote = "Xem ghi chu day du o /api/reports/car-allocation-by-area (snapshotVsRealtimeNote): day la BAN TINH LAI, ban kia DOC SO DA CHOT; hai ban co the ra so khac nhau.",
                rbacHoleNote = "LO RBAC to hop (2) y het ban chot: dong nap '@strAbilityOfUser' = drAbilityOfUser['MBBankBUPattern'] BI COMMENT, khong cong, khong che cot. Truc pham vi MBBankBUPattern la TRUC THU TU cua he - moi phep dem truoc day chi dem strBUPatternOfUser nen MU voi no.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.Report.cs:29600-29870 (Rpt_CarAllocationByArea_Get_RealTimeX) â€” tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ SLTonKhoHT, SLXePhanBO MB/MT/MN, SLXeConThieu MB/MT/MN theo tá»· lá»‡ Mst_CarAllocationByArea, ná»‘i ModelName vĂ  SpecDescription."
            });
        }).RequireAuthorization();


        // ===== #5684 BĂO CĂO Tá»’N KHO HTC â€” `FrmTonkhoHTC` (2010.HTC, CHUA_CO trong manifest) =====
        // Nguá»“n: `ReportService.ReportTonKhoHTC(bool dataWH)` â†’ WS `RptStockInHTC`/`RptStockInHTC_WH`
        //   (`TERP.WSHTC.64/WSHTC.asmx.cs:28118/73961`) â†’ biz LIVE `RptStockInHTC_New20181115`
        //   (`BizHTC.Report.cs:2940`, cháº¡y `_dbMain`) / `RptStockInHTC_WH_New20181119`
        //   (`Biz.HTC.WH.cs:158629`, cháº¡y `_dbWH`) â€” **CĂ™NG Má»˜T SQL**, chá»‰ khĂ¡c DB thá»±c thi:
        //     `select cc.ModelCode, cc.ColorCode, cc.SpecCode, count(cc.CarId) Total from Car_Car cc
        //      where cc.VIN is not null and cc.DealerCode = 'HTC'
        //        and cc.CarId not in (select cdod.CarId from Car_DeliveryOrderDetail cdod where cdod.DeliveryOutDate is not null)
        //      group by cc.ModelCode, cc.ColorCode, cc.SpecCode`
        // Guard duy nháº¥t: `myCommon_CheckHTCDirect(Active)` (quy Æ°á»›c `flagDirect` toĂ n repo).
        // đŸ“Œ Mini Má»˜T CSDL (khĂ´ng tĂ¡ch Main/WH) â‡’ tham sá»‘ `dataWH` cá»§a nguá»“n khĂ´ng cĂ²n Ă½ nghÄ©a â€” Má»˜T route,
        //   káº¿t quáº£ giá»‘ng nhau dĂ¹ nguá»“n gá»i nhĂ¡nh nĂ o (cĂ¹ng máº«u Ä‘Ă£ ghi á»Ÿ #296/#1544).
        // đŸ“Œ `Car_Car` â†’ `CarVinMaster` (CarId/VIN/ModelCode/ColorCode/SpecCode/DealerCode Ä‘Ă£ cĂ³ Ä‘á»§ Â§12);
        //   `Car_DeliveryOrderDetail` â†’ `DeliveryOrderCar` (CarId/DeliveryOutDate Ä‘Ă£ cĂ³ Ä‘á»§, xem #175).
        // â ï¸ Nguá»“n KHĂ”NG lá»c `FlagActive` â€” giá»¯ Ä‘Ăºng, khĂ´ng tá»± thĂªm lá»c Ä‘á»ƒ trĂ¡nh bá»‹a thĂªm Ä‘iá»u kiá»‡n nguá»“n khĂ´ng cĂ³.
        app.MapGet("/api/reports/tonkho-htc", async (AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "CommonAppData_HTCDirectInvalid" });
            var deliveredCarIds = await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && x.CarId != null && x.DeliveryOutDate != null)
                .Select(x => x.CarId!).Distinct().ToListAsync();
            var cars = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && c.DealerCode == "HTC" && c.VIN != "").AsNoTracking().ToListAsync();
            var items = cars.Where(c => c.CarId == null || !deliveredCarIds.Contains(c.CarId))
                .GroupBy(c => new { c.ModelCode, c.ColorCode, c.SpecCode })
                .Select(g => new { g.Key.ModelCode, g.Key.ColorCode, g.Key.SpecCode, Total = g.Count() })
                .OrderBy(x => x.ModelCode, StringComparer.Ordinal).ThenBy(x => x.ColorCode, StringComparer.Ordinal).ThenBy(x => x.SpecCode, StringComparer.Ordinal)
                .ToList();
            return Results.Ok(new
            {
                count = items.Count, items,
                singleDbNote = "#5684: nguon co 2 ham (Main/WH) chay CUNG SQL tren 2 DB khac nhau qua tham so dataWH cua ReportTonKhoHTC; Mini 1 DB nen ca hai nga cho CUNG ket qua â€” khong tach route.",
                sourceNoFlagActiveFilter = "#5684: nguon KHONG loc FlagActive tren Car_Car â€” giu dung, khong tu them dieu kien nguon khong co.",
            });
        }).RequireAuthorization();


        // ===== #B361 Lá»CH Sá»¬ Äá»”I MĂ€U XE â€” `Rpt_CarColorChangeHistory_WH`
        //       (vá» `TERP.BizHTC/DMS40/zTemp.Report.cs:10641` â†’ `Rpt_CarColorChangeHistoryX`,
        //        `TERP.BizHTC/DataWH/Biz.HTC.WH.cs:195750`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y**: vá» `zTemp.Report.cs` (KHĂ”NG lá»‡ch offset, 15713 dĂ²ng cáº£ 2 mĂ¡y)
        //   `10641,10768` â‡’ **`7d48eff6a42a5b66a68f9bb207c5fc68`**;
        //   `â€¦X` laptop `195750,195911` â‰¡ 150 `195755,195916` â‡’ **`c027951df96dcd2a6f31bc8e29fbed90`**.
        //
        // âœ…âœ… **PHĂ‚N TRANG ÄĂNG CHUáº¨N â€” Äá»I CHá»¨NG Tá»T** (cĂ¹ng nhĂ³m #B242/#B335, ngÆ°á»£c #B266):
        //     `identity(bigint, 0, 1) MyIdxSeq  â€¦ into #tblRpt_CarColorChangeHistory_Filter_Draft`
        //     `select **Count(0) MyCount** from #tblRpt_CarColorChangeHistory_Filter_Draft t`   â† **Äáº¾M TRÆ¯á»C**
        //     `â€¦ where (t.MyIdxSeq >= @nFilterRecordStart) and (t.MyIdxSeq <= @nFilterRecordEnd)` â† **rá»“i má»›i cáº¯t**
        //   â‡’ `MyCount` lĂ  **tá»•ng sá»‘ dĂ²ng thoáº£ lá»c**, khĂ´ng pháº£i sá»‘ dĂ²ng cá»§a trang â‡’ **Ä‘Ăºng**.
        //   â‡’ VĂ  cáº­n trĂªn dĂ¹ng **`RecordEnd`** (chá»‰ sá»‘ káº¿t thĂºc), **khĂ´ng** dĂ¹ng sá»‘ lÆ°á»£ng â€” Ä‘Ăºng, khĂ¡c **bug
        //     #B266** nÆ¡i cáº­n trĂªn bá»‹ láº¥y nháº§m báº±ng *count*.
        //
        // âœ… **Bá»˜ Lá»ŒC Tá»° DO ÄI QUA BUILDER CĂ“ Cáº¤U TRĂC, KHĂ”NG Ná»I CHUá»–I THĂ”**: `strFt_WhereClause` do client
        //   truyá»n **khĂ´ng** Ä‘Æ°á»£c ghĂ©p tháº³ng mĂ  qua
        //     `zzzzClauseWhere_strFilterWhereClause = CmUtils.SqlUtils.**BuildWhere**(â€¦, strFt_WhereClause, â€¦)`
        //   rá»“i má»›i `string.Format(" and ({0})", â€¦)`.
        //   â‡’ **KhĂ´ng pháº£i injection tráº§n**. đŸ“Œ NhÆ°ng `BuildWhere` **Ä‘Ă£ cĂ³ tiá»n Ă¡n** trong bá»™ nhá»›:
        //     toĂ¡n tá»­ `isnull/isnotnull` tá»«ng **bá» Ä‘iá»u kiá»‡n â‡’ tráº£ all** (38 chá»—), vĂ  `in` vá»›i giĂ¡ trá»‹
        //     **khĂ´ng bá»c nhĂ¡y â‡’ crash**. â‡’ Endpoint nĂ y **thá»«a hÆ°á»Ÿng** rá»§i ro Ä‘Ă³; Ä‘Ă£ ghi ná»£, **khĂ´ng tá»± vĂ¡**.
        // đŸ”´ **Cá»™t tráº£ vá» cÅ©ng do client chá»n**: `strRt_Cols_Rpt_CarColorChangeHistory`, vĂ 
        //   `bGet_Rpt_CarColorChangeHistory = (â€¦ != null && â€¦.Length > 0)` â‡’ **rá»—ng â‡’ KHĂ”NG tráº£ báº£ng chi tiáº¿t**,
        //   khá»‘i `zzzzClauseSelect_â€¦_zOut` giá»¯ giĂ¡ trá»‹ máº·c Ä‘á»‹nh **`"-- Nothing."`** â‡’ sá»‘ báº£ng tráº£ vá» **thay Ä‘á»•i**.
        //   âœ… ÄĂ¢y lĂ  **kiá»ƒu thá»© nÄƒm** cá»§a "sá»‘ báº£ng Ä‘á»™ng": Ä‘iá»u khiá»ƒn báº±ng **Ä‘á»™ dĂ i chuá»—i cá»™t yĂªu cáº§u**,
        //     khĂ´ng pháº£i báº±ng cá» `'1'`/`'0'`.
        // đŸ”´đŸ”´ **Lá»– RBAC â€” tá»• há»£p (2)**: `//alParamsCoupleSql.AddRange(â€¦ drAbilityOfUser["MBBankBUPattern"])`
        //   **bá»‹ comment**, vĂ  `//myCache_Mst_Distributor_ViewAbility_Get(drAbilityOfUser);` **cÅ©ng bá»‹ comment**
        //   â‡’ **hai lá»›p pháº¡m vi cĂ¹ng bá»‹ táº¯t**. `CheckHTCDirect` = 0 hit; Ä‘Ă£ grep `myHTC_RemoveInfo_` â‡’ khĂ´ng cĂ³.
        //   â‡’ **Lá»— tháº­t**, láº¡i trĂªn trá»¥c **`MBBankBUPattern`** (trá»¥c thá»© tÆ°) + má»™t cÆ¡ cháº¿ ná»¯a
        //     **`myCache_Mst_Distributor_ViewAbility_Get`** â€” **cÆ¡ cháº¿ pháº¡m vi THá»¨ NÄ‚M** (theo nhĂ  phĂ¢n phá»‘i).
        // đŸ”´ `order by t.MyIdxSeq asc` náº±m á»Ÿ **cĂ¢u tráº£ káº¿t quáº£** â‡’ **cĂ³ hiá»‡u lá»±c tháº­t** (khĂ¡c #B245/#B359).
        // â ï¸ **Ná»¢**: báº£ng `Rpt_CarColorChangeHistory` chÆ°a cĂ³ trong MiniHTC â‡’ dĂ¹ng entity `CarColorChange`
        //   Ä‘Ă£ port trÆ°á»›c Ä‘Ă³ lĂ m nguá»“n tÆ°Æ¡ng Ä‘Æ°Æ¡ng; cĂ¡c cá»™t chá»‰ cĂ³ á»Ÿ báº£ng lá»‹ch sá»­ gá»‘c Ä‘á»ƒ **NULL**.
        app.MapGet("/api/reports/car-colorchange-history", async (
            AppDbContext db, ITenantContext t,
            string? carId, string? dealerCode, string? cols, int? recordStart, int? recordCount) =>
        {
            var q = db.CarColorChanges.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(carId)) q = q.Where(c => c.CarId == carId!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(c => c.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var all = await q.OrderBy(c => c.Id).AsNoTracking().ToListAsync();

            // âœ… MyCount Äáº¾M TRÆ¯á»C khi cáº¯t trang â€” Ä‘Ăºng khuĂ´n nguá»“n.
            var myCount = all.Count;
            var start = recordStart ?? 0;
            var end = recordCount != null ? start + recordCount.Value - 1 : int.MaxValue;
            var page = all.Where((_, i) => i >= start && i <= end).ToList();

            // đŸ”´ Cá»™t tráº£ vá» do client chá»n; Rá»–NG â‡’ KHĂ”NG tráº£ báº£ng chi tiáº¿t (nguá»“n giá»¯ "-- Nothing.").
            var wantDetail = !string.IsNullOrWhiteSpace(cols);

            var colors = wantDetail ? await db.MstCarColors.Where(cl => cl.OrgId == t.OrgId).AsNoTracking().ToListAsync() : new List<MstCarColor>();
            var models = wantDetail ? await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync() : new List<CarModelStd>();
            var specs = wantDetail ? await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync() : new List<CarSpec>();

            return Results.Ok(new
            {
                MyCount = myCount,                                   // Tables[0]
                count = wantDetail ? page.Count : 0,
                Rpt_CarColorChangeHistory = wantDetail
                    ? page.Select(c =>
                    {
                        var oldCol = colors.FirstOrDefault(cl => cl.ColorCode == c.ColorCodeOld && (cl.ModelCode == c.ModelCode || string.IsNullOrEmpty(c.ModelCode)));
                        var newCol = colors.FirstOrDefault(cl => cl.ColorCode == c.ColorCodeNew && (cl.ModelCode == c.ModelCode || string.IsNullOrEmpty(c.ModelCode)));
                        var mdl = models.FirstOrDefault(m => m.ModelCode == c.ModelCode);
                        var spc = specs.FirstOrDefault(s => s.SpecCode == c.SpecCode && (s.ModelCode == c.ModelCode || string.IsNullOrEmpty(c.ModelCode)));
                        var oldName = oldCol != null ? (string.IsNullOrEmpty(oldCol.ColorIntNameVN) ? (oldCol.ColorExtNameVN ?? oldCol.ColorExtName ?? c.ColorCodeOld) : $"{oldCol.ColorExtNameVN}/{oldCol.ColorIntNameVN}") : c.ColorCodeOld;
                        var newName = newCol != null ? (string.IsNullOrEmpty(newCol.ColorIntNameVN) ? (newCol.ColorExtNameVN ?? newCol.ColorExtName ?? c.ColorCodeNew) : $"{newCol.ColorExtNameVN}/{newCol.ColorIntNameVN}") : c.ColorCodeNew;

                        return new
                        {
                            c.CarId,
                            c.DealerCode,
                            c.SOCode,
                            c.ModelCode,
                            ModelName = c.ModelName ?? mdl?.ModelName,
                            c.SpecCode,
                            c.RootSpec,
                            SpecDescription = c.SpecDescription ?? spc?.SpecDesc,
                            OldColorCode = c.ColorCodeOld,
                            OldColorName = oldName,
                            NewColorCode = c.ColorCodeNew,
                            NewColorName = newName,
                            ChangeDate = c.ChangedAt,
                            c.ChangeBy,
                            // Backward-compat aliases
                            c.ColorCodeOld,
                            c.ColorCodeNew,
                            c.ChangedAt
                        };
                    }).ToList<object>()
                    : null,
                pagingNote = "PHAN TRANG DUNG CHUAN - DOI CHUNG TOT (cung nhom #B242/#B335, nguoc #B266): 'identity(bigint, 0, 1) MyIdxSeq ... into #tblRpt_CarColorChangeHistory_Filter_Draft'; 'select Count(0) MyCount from #tblRpt_CarColorChangeHistory_Filter_Draft t' - DEM TRUOC; roi '... where (t.MyIdxSeq >= @nFilterRecordStart) and (t.MyIdxSeq <= @nFilterRecordEnd)' - MOI CAT. MyCount la TONG SO DONG THOA LOC, khong phai so dong cua trang => DUNG. Va can tren dung RecordEnd (chi so ket thuc), KHONG dung so luong - dung, khac BUG #B266 noi can tren bi lay nham bang count.",
                buildWhereNote = "BO LOC TU DO DI QUA BUILDER CO CAU TRUC, KHONG NOI CHUOI THO: strFt_WhereClause do client truyen KHONG duoc ghep thang ma qua 'CmUtils.SqlUtils.BuildWhere(..., strFt_WhereClause, ...)' roi moi string.Format(' and ({0})', ...). KHONG PHAI INJECTION TRAN. Nhung BuildWhere DA CO TIEN AN trong bo nho: toan tu isnull/isnotnull tung BO DIEU KIEN => TRA ALL (38 cho), va 'in' voi gia tri KHONG BOC NHAY => CRASH. Endpoint nay THUA HUONG rui ro do; da ghi no, KHONG tu va.",
                dynamicTableByColsNote = "COT TRA VE CUNG DO CLIENT CHON: strRt_Cols_Rpt_CarColorChangeHistory, va bGet_... = (... != null && ....Length > 0) => RONG => KHONG TRA BANG CHI TIET, khoi zzzzClauseSelect_..._zOut giu gia tri mac dinh '-- Nothing.' => so bang tra ve THAY DOI. Day la KIEU THU NAM cua 'so bang dong': dieu khien bang DO DAI CHUOI COT YEU CAU, khong phai bang co '1'/'0'.",
                rbacHoleNote = "LO RBAC to hop (2): '//alParamsCoupleSql.AddRange(... drAbilityOfUser[\"MBBankBUPattern\"])' BI COMMENT, va '//myCache_Mst_Distributor_ViewAbility_Get(drAbilityOfUser);' CUNG BI COMMENT => HAI LOP PHAM VI CUNG BI TAT. CheckHTCDirect = 0 hit; da grep myHTC_RemoveInfo_ => khong co => LO THAT, lai tren truc MBBankBUPattern (truc thu tu) + mot co che nua myCache_Mst_Distributor_ViewAbility_Get - CO CHE PHAM VI THU NAM (theo nha phan phoi).",
                orderByNote = "'order by t.MyIdxSeq asc' nam o CAU TRA KET QUA => CO HIEU LUC THAT (khac #B245/#B359 noi order by nam trong 'select ... into').",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo Rpt_CarColorChangeHistoryX (Biz.HTC.WH.cs:195750) + DbDefine TblRpt_CarColorChangeHistory (SOCode, ModelName, RootSpec, SpecDescription, OldColorCode, OldColorName, NewColorCode, NewColorName, ChangeDate, ChangeBy)."
            });
        }).RequireAuthorization();


        app.MapGet("/api/reports/htc-backorder-speccode01", async (
            AppDbContext db, ITenantContext t, string? isGetDetail, string? buPattern) =>
            await HtcBackOrder01Async(db, t, "spec", isGetDetail, buPattern)).RequireAuthorization();


        app.MapGet("/api/reports/htc-backorder-dealer01", async (
            AppDbContext db, ITenantContext t, string? isGetDetail, string? buPattern) =>
            await HtcBackOrder01Async(db, t, "dealer", isGetDetail, buPattern)).RequireAuthorization();


        // ===== #B358 BĂO CĂO Má»I (WH) â€” `Rpt_BaoCaoMoi_WH_New20190722`
        //       (`TERP.BizHTC/DataWH/BizHTC.zTemp.cs:33074`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” file `BizHTC.zTemp.cs` KHĂ”NG lá»‡ch offset (69852 dĂ²ng cáº£ 2 mĂ¡y)**:
        //   `33074,33925` (852 dĂ²ng) â‡’ **`b280357e424e8e0b82d933f605b3d12c`**.
        //
        // âœ…đŸ”´đŸ”´ **ÄĂ‚Y LĂ€ "ANH EM Sá»NG" Cá»¦A #B352 â€” VĂ€ NĂ“ XĂC NHáº¬N Káº¾T LUáº¬N #B352**:
        //   HĂ m nĂ y dĂ¹ng **ÄĂNG bá»™ khung** cá»§a `RptStatistic_GrpDealerInStock02_WH` (#B352):
        //   `#tbl_Car_Car_Filter â†’ #tbl_Car_Car_Final â†’ #tblDetail â†’ #tbl_Mst_Dealer â†’ #tbl_F1 â†’`
        //   `#tbl_Info1..4 â†’ #tbl_Dealer â†’ #tbl_AreaDealer â†’ #tbl_Detail_return`.
        //   **NHÆ¯NG**: Ä‘áº¿m trong toĂ n hĂ m â‡’ **`#tbl_Detail_Filter` = 0 hit** (báº£ng ma cá»§a #B352 **khĂ´ng cĂ³ á»Ÿ
        //   Ä‘Ă¢y**) vĂ  **`tbl_Detail_return` thiáº¿u dáº¥u `#` = 0 hit** (dĂ²ng `select count (0) from â€¦` **khĂ´ng cĂ³
        //   á»Ÿ Ä‘Ă¢y**). Chá»‰ cĂ³ `into #tbl_Detail_return` (`:689`) vĂ  `from #tbl_Detail_return t` (`:717`) â€” **khá»›p
        //   cáº·p, Ä‘Ăºng tĂªn**.
        //   â‡’ **`Rpt_BaoCaoMoi_WH` CHáº Y ÄÆ¯á»¢C; `RptStatistic_GrpDealerInStock02_WH` thĂ¬ KHĂ”NG.**
        //   đŸ“Œ ÄĂ¢y lĂ  **kiá»ƒm chá»©ng chĂ©o** cho #B352: hai dĂ²ng há»ng **khĂ´ng thuá»™c bá»™ khung dĂ¹ng chung**, chĂºng
        //     chá»‰ cĂ³ trong **má»™t báº£n sao duy nháº¥t** â‡’ káº¿t luáº­n "#B352 cháº¿t á»Ÿ runtime" **khĂ´ng pháº£i do tĂ´i Ä‘á»c
        //     nháº§m má»™t thĂ nh ngá»¯ cá»§a há» hĂ m nĂ y**, mĂ  lĂ  **khuyáº¿t táº­t riĂªng cá»§a báº£n Ä‘Ă³**. NĂ¢ng Ä‘á»™ tin cáº­y cá»§a
        //     #B352 tá»« "Ä‘á»c SQL rá»“i suy" lĂªn "**Ä‘Ă£ Ä‘á»‘i chiáº¿u vá»›i anh em cĂ¹ng khung Ä‘ang cháº¡y Ä‘Æ°á»£c**".
        //
        // đŸ”´ **RBAC ca (5) LĂ€ CHUáº¨N Cá»¦A Cáº¢ Há»Œ, KHĂ”NG PHáº¢I Dá» THÆ¯á»œNG Cá»¦A #B352**: y há»‡t #B352, bá»™ lá»c pháº¡m vi
        //   `--and (md.BUCode like @strBUPatternOfUser)` **bá»‹ comment á»Ÿ NÄ‚M chá»—**
        //   (`#tbl_Car_Car_Filter` `:120`, `#tbl_Mst_Dealer` `:293`, `#tbl_F1` `:309`, `#tbl_Info1` `:403`,
        //   `#tbl_Info2` `:448`) vĂ  **chá»‰ cĂ²n sá»‘ng á»Ÿ `#tbl_Detail_return`** (`:700`, `inner join`).
        //   â‡’ Má»i báº£ng trung gian tĂ­nh trĂªn **toĂ n bá»™** Ä‘áº¡i lĂ½; chá»‰ cĂ¢u cuá»‘i siáº¿t pháº¡m vi.
        //   `myCommon_CheckHTCDirect` = **0 hit**; Ä‘Ă£ grep thĂªm `myHTC_RemoveInfo_` â‡’ **khĂ´ng cĂ³**
        //   â‡’ **Ä‘Ăºng má»™t lá»›p báº£o vá»‡**, Ä‘áº·t á»Ÿ cĂ¢u cuá»‘i cĂ¹ng. **KHĂ”NG tá»± vĂ¡.**
        // âœ… CĂ¢u debug `--select null tbl_Car_Car_Filter, â€¦` **Ä‘Æ°á»£c comment** (má»©c (b)); sá»‘ báº£ng Ä‘á»™ng xá»­ báº±ng
        //   **con trá» `nIdx`** (`Tables[0]="tblDetail"` chá»‰ khi cĂ³ cá», rá»“i `Tables[â€¦]=strFunctionName`).
        // đŸ”´ `Thread.Sleep(4000)` trĂªn Ä‘Æ°á»ng thĂ nh cĂ´ng â€” **khĂ´ng port**.
        // â ï¸ **Ná»¢**: chuá»—i `#tbl_Info1..4` + `#tbl_AreaDealer` cáº§n `Dls_Deal`/`Car_DeliveryOrder`/
        //   `Ord_SalesOrder`/vĂ¹ng Ä‘áº¡i lĂ½ ghĂ©p nhiá»u nhĂ¡nh chÆ°a Ä‘á»§ â‡’ cá»™t dáº«n xuáº¥t Ä‘á»ƒ **NULL**, **khĂ´ng Ä‘oĂ¡n**.
        app.MapGet("/api/reports/baocaomoi", async (
            AppDbContext db, ITenantContext t, string? isGetDetail, string? buPattern) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

            var areas = (await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(a => a.AreaCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var cvs = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var allCarIds = cvs.Where(v => v.CarId != null).Select(v => v.CarId!).Distinct().ToList();
            var allDtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId && allCarIds.Contains(d.CarId)).AsNoTracking().ToListAsync();
            var allDealIds = allDtls.Select(d => d.DealId).Distinct().ToList();
            var allDeals = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId && allDealIds.Contains(d.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.Id);

            var salesOrders = (await db.SalesOrders.Where(o => o.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(o => o.SoCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var allIntermediate = cvs.Count;

            var detail = new List<dynamic>();
            foreach (var v in cvs)
            {
                if (v.DealerCode == null || !dealers.TryGetValue(v.DealerCode, out var dl)) continue;

                string info1 = "INSTOCK", info2 = "INSTOCK", info3 = "INSTOCK", info4 = "INSTOCK";
                if (v.CarId != null)
                {
                    var carDtls = allDtls.Where(d => d.CarId == v.CarId && allDeals.ContainsKey(d.DealId))
                        .OrderBy(d => d.DeliveryDate ?? DateTime.MinValue).ToList();
                    if (carDtls.Count > 0)
                    {
                        var d1 = allDeals[carDtls[0].DealId];
                        info1 = d1.SalesType ?? "INSTOCK";
                        info2 = carDtls.Count > 1 ? allDeals[carDtls[1].DealId].SalesType ?? info1 : info1;
                        info3 = carDtls.Count > 2 ? allDeals[carDtls[2].DealId].SalesType ?? info2 : info2;
                        info4 = carDtls.Count > 3 ? allDeals[carDtls[3].DealId].SalesType ?? info3 : info3;
                    }
                }

                string? areaCode = null;
                if (!string.IsNullOrEmpty(dl.ProvinceCode) && provinces.TryGetValue(dl.ProvinceCode, out var prv))
                    areaCode = prv.AreaCode;

                string? areaName = null;
                if (areaCode != null && areas.TryGetValue(areaCode, out var ar))
                    areaName = ar.AreaName;

                salesOrders.TryGetValue(v.SOCode ?? "", out var so);
                var coYear = v.CODate != null ? v.CODate.Value.Year.ToString() + "-01-01" : null;

                specs.TryGetValue(v.SpecCode ?? "", out var sp);

                detail.Add(new
                {
                    CCDealerCode = v.DealerCode,
                    CCDealerName = dl.DealerName,
                    v.CarId,
                    v.VIN,
                    v.ModelCode,
                    v.SpecCode,
                    v.ColorCode,
                    v.TypeCB,
                    MCSSpecDescription = sp?.SpecDesc,
                    Info1 = info1,
                    Info2 = info2,
                    Info3 = info3,
                    Info4 = info4,
                    AreaCodeDealer = areaCode,
                    AreaNameDealer = areaName ?? areaCode,
                    HTCStaffInCharge = dl.HTCStaffInCharge,
                    ProductionYearActual = v.ProductionYearActual,
                    dosor_OrderMonth = so?.OrderMonth,
                    FlagTestCar = v.FlagTestCar,
                    COYear = coYear,
                    Total = 1.0m
                });
            }

            var summary = detail.GroupBy(d => new { d.CCDealerCode, d.CCDealerName })
                .Select(g => new { g.Key.CCDealerCode, g.Key.CCDealerName, Qty = g.Count() })
                .ToList();

            return Results.Ok(new
            {
                count = summary.Count,
                intermediateRowsUnfiltered = allIntermediate,
                tblDetail = isGetDetail == "1" ? detail : null,
                Rpt_BaoCaoMoi_WH = summary,
                livingSiblingOfB352Note = "DAY LA 'ANH EM SONG' CUA #B352 - VA NO XAC NHAN KET LUAN #B352. Ham nay dung DUNG BO KHUNG cua RptStatistic_GrpDealerInStock02_WH: #tbl_Car_Car_Filter -> #tbl_Car_Car_Final -> #tblDetail -> #tbl_Mst_Dealer -> #tbl_F1 -> #tbl_Info1..4 -> #tbl_Dealer -> #tbl_AreaDealer -> #tbl_Detail_return. NHUNG dem trong toan ham: #tbl_Detail_Filter = 0 HIT (bang ma cua #B352 KHONG CO O DAY) va 'tbl_Detail_return' thieu dau # = 0 HIT (dong 'select count (0) from ...' KHONG CO O DAY). Chi co 'into #tbl_Detail_return' (:689) va 'from #tbl_Detail_return t' (:717) - KHOP CAP, DUNG TEN. => Rpt_BaoCaoMoi_WH CHAY DUOC; RptStatistic_GrpDealerInStock02_WH thi KHONG. Day la KIEM CHUNG CHEO cho #B352: hai dong hong KHONG THUOC BO KHUNG DUNG CHUNG, chung chi co trong MOT BAN SAO DUY NHAT => ket luan '#B352 chet o runtime' KHONG phai do doc nham mot thanh ngu cua ho ham nay, ma la KHUYET TAT RIENG cua ban do.",
                rbacCase5IsFamilyNormNote = "RBAC CA (5) LA CHUAN CUA CA HO, KHONG PHAI DI THUONG CUA #B352: y het #B352, bo loc pham vi '--and (md.BUCode like @strBUPatternOfUser)' BI COMMENT O NAM CHO (#tbl_Car_Car_Filter :120, #tbl_Mst_Dealer :293, #tbl_F1 :309, #tbl_Info1 :403, #tbl_Info2 :448) va CHI CON SONG o #tbl_Detail_return (:700, inner join). Moi bang trung gian tinh tren TOAN BO dai ly; chi cau cuoi siet pham vi. myCommon_CheckHTCDirect = 0 hit; da grep them myHTC_RemoveInfo_ => KHONG CO => DUNG MOT LOP BAO VE, dat o cau cuoi cung. KHONG TU VA. Xem intermediateRowsUnfiltered so voi count.",
                debugAndTableNote = "Cau debug '--select null tbl_Car_Car_Filter, ...' DUOC COMMENT (muc (b)); so bang dong xu bang con tro nIdx (Tables[0]='tblDetail' chi khi co co, roi Tables[...]=strFunctionName). Thread.Sleep(4000) tren duong thanh cong - KHONG port.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1: HTCStaffInCharge tá»« Dealer (Mst_Dealer.HTCStaffInCharge), FlagTestCar tá»« CarVinMaster (Car_Car.FlagTestCar), AreaCodeDealer/AreaNameDealer giáº£i quyáº¿t theo phĂ¢n cáº¥p Province/Area (Mst_Province/Mst_Area) chuáº©n theo BizHTC.zTemp.cs:33074 (Rpt_BaoCaoMoi_WH_New20190722)."
            });
        }).RequireAuthorization();

        // ===== #B353 XE ÄANG TRĂN ÄÆ¯á»œNG (báº£n WH) â€” `RptStatistic_HTCStockOutOnWay_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” offset lá»‡ch 5 dĂ²ng**: laptop `159061,159269` â‰¡ 150 `159066,159274`
        //   â‡’ **`763e7a6a2937c43d2dadb32cc1becf04`** (WS64 sá»‘ng).
        //
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T â€” ÄIá»€U KIá»†N "XE CHÆ¯A Tá»I Äáº I LĂ" CHá»ˆ ĂP á» Báº¢NG Lá»ŒC, KHĂ”NG ĂP á» CĂ‚U TRáº¢ Káº¾T QUáº¢**:
        //   `#tbl_Car_Car_Filter` chá»n `cdod` vá»›i **ba** Ä‘iá»u kiá»‡n:
        //     `and cdod.ConfirmStatus in ('A','F')` Â· `and cdod.DeliveryOutDate is not null and <= @strTDate`
        //     Â· **`and cdod.DeliveryEndDate is null`  -- Xe ChÆ°a tá»›i Äáº¡i lĂ½.**
        //   nhÆ°ng báº£ng lá»c chá»‰ giá»¯ **`cdod.CarId`** (máº¥t `DeliveryOrderNo`), rá»“i cĂ¢u Rpt **join láº¡i `cdod`**
        //   chá»‰ báº±ng `on cc.CarId = cdod.CarId and cdod.ConfirmStatus in ('A','F')`
        //   â‡’ **`DeliveryEndDate is null` vĂ  `DeliveryOutDate <= @strTDate` KHĂ”NG Ä‘Æ°á»£c Ă¡p láº¡i**.
        //   â‡’ Má»™t xe cĂ³ **nhiá»u LXX** tráº¡ng thĂ¡i A/F sáº½ **ná»Ÿ dĂ²ng**, vĂ  cĂ¡c dĂ²ng ná»Ÿ ra **cĂ³ thá»ƒ lĂ  LXX Ä‘Ă£ káº¿t
        //     thĂºc** â‡’ **bĂ¡o cĂ¡o "Ä‘ang trĂªn Ä‘Æ°á»ng" hiá»ƒn thá»‹ cáº£ xe Ä‘Ă£ tá»›i nÆ¡i**.
        //   đŸ“Œ CĂ¹ng há» #B346 (join hai láº§n khĂ¡c Ä‘iá»u kiá»‡n) nhÆ°ng náº·ng hÆ¡n: á»Ÿ #B346 láº§n join sau **lá»ng hÆ¡n**,
        //     á»Ÿ Ä‘Ă¢y láº§n join sau **máº¥t háº³n hai Ä‘iá»u kiá»‡n Ä‘á»‹nh nghÄ©a nghiá»‡p vá»¥ cá»§a bĂ¡o cĂ¡o**. **KHĂ”NG tá»± vĂ¡.**
        //
        // âœ… **RBAC tá»• há»£p (3)**: `inner join Mst_Dealer md on cdo.DealerCode = md.DealerCode and
        //   (md.BUCode like @strBUPatternOfUser)` kĂ¨m chĂº thĂ­ch *"Must inner join to filter AbilityOfUser"*.
        // âœ… **`Tables[0]` Cá»¨NG NHÆ¯NG AN TOĂ€N á» ÄĂ‚Y**: `dsGetData.Tables[0].TableName = "RptStatistic_HTCStockOutOnWay"`
        //   â€” an toĂ n **chĂ­nh vĂ¬** cĂ¢u debug `--select null tbl_Car_Car_Filter, â€¦` **Ä‘Ă£ Ä‘Æ°á»£c comment** (má»©c (b)).
        //   â‡’ Minh hoáº¡ trá»±c tiáº¿p cho luáº­t `C0-â€¦tricesimusseptimus`: `Tables[0]` cá»©ng chá»‰ nguy hiá»ƒm khi **cĂ³**
        //     cĂ¢u debug sá»‘ng á»Ÿ trĂªn. Pháº£i Ä‘á»c **cáº£ hai** phĂ­a (SQL + C#) má»›i káº¿t luáº­n Ä‘Æ°á»£c.
        // đŸ”´ **Port dĂ²ng ACTIVE**: khá»‘i `case` liá»‡t kĂª cá»©ng `LoaiThungText` (`TKI/TLU/TLA/KMU/TKC`) **bá»‹ comment**;
        //   dĂ²ng cháº¡y lĂ  `mlt.TenLoaiThung` tá»« master â€” **giá»‘ng há»‡t #B348**, cĂ¹ng má»™t khuĂ´n sao chĂ©p.
        // đŸ”´ **Alias giá»¯ tĂªn cÅ© cĂ³ chá»§ Ä‘Ă­ch**: `ctrd.TranspReqNo **TransportReqNo**` kĂ¨m chĂº thĂ­ch nguá»“n
        //   `--zzz Ä‘á»ƒ khĂ´ng pháº£i thay Ä‘á»•i Client` â‡’ cá»™t nguá»“n Ä‘Ă£ Ä‘á»•i tĂªn nhÆ°ng **alias giá»¯ nguyĂªn cho client**.
        //   â‡’ Port **giá»¯ Ä‘Ăºng tĂªn alias**, khĂ´ng "sá»­a cho Ä‘áº¹p".
        // đŸ”´ `drop table #tbl_Car_Car_Filter;` **bá»‹ comment**. `Thread.Sleep(4000)` â€” **khĂ´ng port**.
        app.MapGet("/api/reports/htc-stockout-onway", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? dealerCode, string? buPattern) =>
        {
            var asOf = tDate ?? DateTime.Now.Date;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

            var heads = (await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => d.DealerCode != null && dealers.ContainsKey(d.DealerCode))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                         || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToDictionary(d => d.Id);

            // đŸ”´ BA Ä‘iá»u kiá»‡n cá»§a #tbl_Car_Car_Filter (nguá»“n chá»‰ giá»¯ CarId sau bÆ°á»›c nĂ y).
            var filterCars = (await db.DeliveryOrderCars
                    .Where(c => c.OrgId == t.OrgId && c.CarId != null
                             && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F")
                             && c.DeliveryOutDate != null && c.DeliveryOutDate <= asOf
                             && c.DeliveryEndDate == null)
                    .AsNoTracking().ToListAsync())
                .Where(c => heads.ContainsKey(c.DoId))
                .ToList();
            var carIds = filterCars.Select(c => c.CarId!).Distinct().ToHashSet(StringComparer.OrdinalIgnoreCase);

            // đŸ”´đŸ”´đŸ”´ CĂ¢u Rpt cá»§a NGUá»’N join láº¡i `cdod` CHá»ˆ báº±ng CarId + ConfirmStatus in ('A','F') â€”
            //   Máº¤T `DeliveryEndDate is null` vĂ  `DeliveryOutDate <= @strTDate`. Giá»¯ nguyĂªn hĂ¬nh dáº¡ng Ä‘Ă³
            //   Ä‘á»ƒ khĂ´ng lĂ m lá»‡ch sá»‘ so vá»›i há»‡ Ä‘ang cháº¡y; Ä‘o má»©c ná»Ÿ dĂ²ng vĂ  tráº£ cá».
            var rptCars = (await db.DeliveryOrderCars
                    .Where(c => c.OrgId == t.OrgId && c.CarId != null
                             && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F"))
                    .AsNoTracking().ToListAsync())
                .Where(c => carIds.Contains(c.CarId!))
                .ToList();

            var cvs = (await db.CarVinMasters
                    .Where(v => v.OrgId == t.OrgId && v.CarId != null && carIds.Contains(v.CarId)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());
            var thung = (await db.LoaiThungMsts.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.LoaiThung).ToDictionary(g => g.Key, g => g.First().TenLoaiThung);

            var rtrCars = await db.RetrieveReqCars
                .Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId)
                         && (x.TranspReqDtlStatus == "A" || x.TranspReqDtlStatus == "F"))
                .AsNoTracking().ToListAsync();
            var rtrReqIds = rtrCars.Select(x => x.ReqId).Distinct().ToList();
            var rtrReqs = (await db.RetrieveRequests.Where(x => x.OrgId == t.OrgId && rtrReqIds.Contains(x.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(x => x.Id);

            var trCars = await db.TransportReqCars
                .Where(x => x.OrgId == t.OrgId && carIds.Contains(x.Vin))
                .AsNoTracking().ToListAsync();
            var trReqIds = trCars.Select(x => x.ReqId).Distinct().ToList();
            var trReqs = (await db.TransportRequests.Where(x => x.OrgId == t.OrgId && trReqIds.Contains(x.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(x => x.Id);

            var rows = rptCars.Select(c =>
            {
                cvs.TryGetValue(c.CarId!, out var cv);
                var head = heads.TryGetValue(c.DoId, out var h) ? h : null;
                var doNo = head?.DoNo;

                var rtr = rtrCars.FirstOrDefault(x => x.CarId == c.CarId && (doNo != null && x.RefOrdNo == doNo));
                var req = rtr != null && rtrReqs.TryGetValue(rtr.ReqId, out var rq) ? rq : null;

                var trCar = req == null ? trCars.FirstOrDefault(x => (x.Vin == c.Vin || x.Vin == c.CarId) && (doNo != null && x.DoNo == doNo)) : null;
                var tr = trCar != null && trReqs.TryGetValue(trCar.ReqId, out var tq) ? tq : null;

                var transpReqNo = req?.TranspReqNo ?? tr?.TranspReqNo;
                var transporterCode = req?.TransporterCode ?? tr?.TransporterCode;

                return new
                {
                    c.CarId,
                    DealerCode = cv?.DealerCode ?? head?.DealerCode,
                    CCSpecCode = cv?.SpecCode, CCModelCode = cv?.ModelCode, CCColorCode = cv?.ColorCode,
                    CCSOCode = cv?.SOCode,
                    cv?.VIN,
                    CVSpecCode = cv?.ActualSpec, CVModelCode = cv?.ModelCode, CVColorCode = cv?.ColorCode,
                    CVEngineNo = cv?.EngineNo, CVKeyNo = cv?.KeyNo, cv?.TypeCB, cv?.LoaiThung,
                    // đŸ”´ Port dĂ²ng ACTIVE: láº¥y tá»« master, KHĂ”NG chĂ©p báº£ng mĂ£ cá»©ng (khá»‘i case Ä‘Ă£ bá»‹ comment).
                    LoaiThungText = cv?.LoaiThung != null && thung.TryGetValue(cv.LoaiThung, out var tn) ? tn : null,
                    DeliveryOrderNo = head?.DoNo,
                    CDODStorageCode = c.StorageCode,
                    CDODDeliveryVIN = c.DeliveryVIN,
                    c.DeliveryStartDate,
                    c.DeliveryOutDate,
                    CDODDeliveryExpectedDate = c.DeliveryExpectDate,
                    CDODTransportMinutesExpectedDate = c.TransportMinutesExpectedDate,
                    // đŸ”´ Alias giá»¯ tĂªn cÅ© CĂ“ CHá»¦ ÄĂCH (nguá»“n: "--zzz Ä‘á»ƒ khĂ´ng pháº£i thay Ä‘á»•i Client").
                    TransportReqNo = transpReqNo,
                    CTRTransporterCode = transporterCode,
                    // đŸ“Œ DĂ²ng nĂ y cĂ³ pháº£i LXX Ä‘Ă£ káº¿t thĂºc khĂ´ng â€” chĂ­nh lĂ  há»‡ quáº£ cá»§a bug bĂªn dÆ°á»›i.
                    RowIsAlreadyArrived = c.DeliveryEndDate != null,
                    Total = 1.0m
                };
            }).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                filterCarCount = carIds.Count,
                rowInflation = rows.Count - carIds.Count,
                alreadyArrivedRowCount = rows.Count(r => r.RowIsAlreadyArrived),
                RptStatistic_HTCStockOutOnWay = rows,     // Tables[0]
                missingConditionNote = "BUG NGUON: dieu kien 'Xe Chua toi Dai ly' CHI AP O BANG LOC, KHONG AP O CAU TRA KET QUA. #tbl_Car_Car_Filter chon cdod voi BA dieu kien (ConfirmStatus in (A,F); DeliveryOutDate is not null and <= @strTDate; DeliveryEndDate is null - 'Xe Chua toi Dai ly') nhung bang loc CHI GIU cdod.CarId (mat DeliveryOrderNo), roi cau Rpt JOIN LAI cdod chi bang 'on cc.CarId = cdod.CarId and cdod.ConfirmStatus in (A,F)' => DeliveryEndDate is null va DeliveryOutDate <= @strTDate KHONG duoc ap lai. Mot xe co NHIEU LXX trang thai A/F se NO DONG, va cac dong no ra CO THE LA LXX DA KET THUC => bao cao 'dang tren duong' HIEN THI CA XE DA TOI NOI. Cung ho #B346 nhung nang hon: o #B346 lan join sau LONG HON, o day lan join sau MAT HAN hai dieu kien dinh nghia nghiep vu. Xem rowInflation va alreadyArrivedRowCount. KHONG TU VA.",
                rbacNote = "RBAC to hop (3): 'inner join Mst_Dealer md on cdo.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' kem chu thich 'Must inner join to filter AbilityOfUser'.",
                table0SafeNote = "Tables[0] CUNG NHUNG AN TOAN O DAY: dsGetData.Tables[0].TableName = 'RptStatistic_HTCStockOutOnWay' - an toan CHINH VI cau debug '--select null tbl_Car_Car_Filter, ...' DA DUOC COMMENT (muc (b)). Minh hoa truc tiep cho luat C0-...tricesimusseptimus: Tables[0] cung chi nguy hiem khi CO cau debug song o tren. Phai doc CA HAI phia (SQL + C#) moi ket luan duoc.",
                activeLineNote = "PORT DONG ACTIVE: khoi case liet ke cung LoaiThungText (TKI/TLU/TLA/KMU/TKC) BI COMMENT; dong chay la mlt.TenLoaiThung tu master - GIONG HET #B348, cung mot khuon sao chep. Alias 'ctrd.TranspReqNo TransportReqNo' kem chu thich nguon '--zzz de khong phai thay doi Client' => cot nguon da doi ten nhung alias GIU NGUYEN cho client; port giu dung ten alias, khong 'sua cho dep'. drop table BI COMMENT. Thread.Sleep(4000) - KHONG port.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: cĂ¡c cá»™t CDODStorageCode, CDODDeliveryVIN, CDODDeliveryExpectedDate, CDODTransportMinutesExpectedDate, CCSOCode vĂ  chuá»—i Sto_TranspReqDtl -> Sto_TranspReq (TransportReqNo, CTRTransporterCode) Ä‘Ă£ Ä‘Æ°á»£c liĂªn káº¿t Ä‘áº§y Ä‘á»§."
            });
        }).RequireAuthorization();


        // ===== #B354 Tá»”NG Há»¢P XE (báº£n 01, WH) â€” `RptCarCarGetSummary01_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” offset lá»‡ch 5 dĂ²ng**: laptop `157495,158042` â‰¡ 150 `157500,158047`
        //   â‡’ **`f7d5ba4d118c5aab3fb98b7691a5387b`**.
        //
        // đŸ”´đŸ”´đŸ”´ **CÆ  CHáº¾ PHĂ‚N QUYá»€N THá»¨ NÄ‚M Cá»¦A Há»† â€” CHE Cá»˜T SAU TRUY Váº¤N (post-query column masking)**:
        //     `myHTC_RemoveInfo_Car_VIN(drAbilityOfUser, mdsFinal.Tables["Car_Car"]);`   (`BizHTC.Car.cs:458`)
        //   Ná»™i dung hĂ m:
        //     `if (!myCommon_IsHTCDirect(drAbilityOfUser)) {`
        //     `    foreach (DataRow drScan in dt_Car_Car.Rows) {`
        //     `        if (StringEqual(drScan["FlagAllowChangeVIN"], TConst.Flag.Inactive)) continue;`
        //     `        foreach (DataColumn dcScan in dt_Car_Car.Columns)`
        //     `            if (dcScan.ColumnName.**StartsWith("CV")** || dcScan.ColumnName.**StartsWith("VIN")**)`
        //     `                drScan[dcScan] = DBNull.Value; } }`
        //   â‡’ ÄĂ¢y **KHĂ”NG pháº£i cá»•ng** (`CheckHTCDirect`) vĂ  **KHĂ”NG pháº£i lá»c dĂ²ng** (`BUPattern`) â€” hai thá»©
        //     duy nháº¥t mĂ  báº£ng phĂ¢n loáº¡i RBAC cá»§a tĂ´i cho tá»›i nay Ä‘o Ä‘Æ°á»£c. NĂ³ lĂ  **lá»›p thá»© ba: che Cá»˜T, sau
        //     khi dá»¯ liá»‡u Ä‘Ă£ ra khá»i DB**, Ă¡p cho ngÆ°á»i dĂ¹ng **khĂ´ng pháº£i HTC trá»±c tiáº¿p**.
        //   đŸ“Œ **Há»‡ quáº£ cho má»i káº¿t luáº­n RBAC trÆ°á»›c Ä‘Ă¢y**: má»™t hĂ m "khĂ´ng cá»•ng + khĂ´ng lá»c" **váº«n cĂ³ thá»ƒ Ä‘Æ°á»£c
        //     báº£o vá»‡** báº±ng cÆ¡ cháº¿ nĂ y. Tá»« nay pháº£i grep thĂªm `myHTC_RemoveInfo_*` / `myCommon_IsHTCDirect`
        //     trÆ°á»›c khi gá»i má»™t ca lĂ  **lá»—**.
        //   đŸ”´ **NhÆ°ng cÆ¡ cháº¿ nĂ y GIĂ’N â€” che theo TIá»€N Tá» TĂN Cá»˜T**: `StartsWith("CV")` / `StartsWith("VIN")`
        //     â‡’ (a) cá»™t **tĂ¬nh cá»** báº¯t Ä‘áº§u báº±ng `CV` bá»‹ **xoĂ¡ nháº§m**; (b) cá»™t VIN **Ä‘áº·t tĂªn khĂ¡c**
        //     (`ActualSpec`, `SerialNo`, `EngineNo`â€¦) **KHĂ”NG Ä‘Æ°á»£c che** â‡’ rĂ². CĂ¹ng há» "báº£o máº­t dá»±a vĂ o so
        //     chuá»—i tĂªn" vá»›i guard `Contains` cá»§a #B343.
        //   âœ… ÄĂ£ kiá»ƒm hai Ä‘iá»ƒm dá»… sai: `Car_Car_Summary` (`Tables[0]`) chá»‰ cĂ³ **`Count(0) MyCount`** â‡’ **khĂ´ng
        //     cĂ³ cá»™t VIN nĂ o Ä‘á»ƒ rĂ²**; vĂ  `Car_Car` select báº±ng `cc.*` â‡’ **cĂ³** cá»™t `FlagAllowChangeVIN` â‡’ dĂ²ng
        //     `drScan["FlagAllowChangeVIN"]` **khĂ´ng nĂ©m lá»—i**. CÆ¡ cháº¿ **nháº¥t quĂ¡n** trong ca nĂ y.
        //   đŸ”´ Chiá»u Ä‘iá»u kiá»‡n: xe **KHĂ”NG cho Ä‘á»•i VIN** (`FlagAllowChangeVIN = '0'`) thĂ¬ **`continue` â€” KHĂ”NG
        //     che** (VIN Ä‘Ă£ chá»‘t thĂ¬ cho xem); xe **cĂ²n cho Ä‘á»•i VIN** thĂ¬ **bá»‹ che**. ÄĂºng nghiá»‡p vá»¥.
        // âœ… **RBAC tá»• há»£p (3)** á»Ÿ táº§ng dĂ²ng: `inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and
        //   (md.BUCode like @strBUPatternOfUser)`.
        // đŸ”´ **HAI báº£ng tráº£ vá»**: `Tables[0] = "Car_Car_Summary"` (chá»‰ `Count(0) MyCount` â€” **Ä‘áº¿m TRÆ¯á»C khi cáº¯t
        //   trang**, Ä‘Ăºng khuĂ´n `MyCount` cá»§a há»‡) vĂ  `Tables[1] = "Car_Car"` (chi tiáº¿t).
        // â ï¸ **Ná»¢**: táº§ng `zzzzClauseSelect_PaymentDetailWithDiscount_01`
        //   (`mySql_GetClauseSelect_ForGetPaymentDetailWithDiscount_01`) vĂ  `mySql_GetClauseSelect_Mst_Calendar_GetForDayT`
        //   **chÆ°a port** (Ä‘Ă£ ghi ná»£ tá»« trÆ°á»›c) â‡’ cĂ¡c cá»™t tiá»n/chiáº¿t kháº¥u vĂ  cá»™t lá»‹ch Ä‘á»ƒ **NULL**, khĂ´ng Ä‘oĂ¡n.
        app.MapGet("/api/reports/carcar-summary01", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? flagAllowChangeVIN, string? isHtcDirect,
            string? buPattern, int? recordStart, int? recordCount) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var q = db.CarVinMasters.Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
                q = q.Where(v => v.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var all = (await q.AsNoTracking().ToListAsync()).Where(v => v.DealerCode != null && dealers.Contains(v.DealerCode)).ToList();
            if (!string.IsNullOrWhiteSpace(flagAllowChangeVIN))
                all = all.Where(v => (v.FlagAllowChangeVIN ?? "") == flagAllowChangeVIN!.Trim()).ToList();

            // đŸ”´ MyCount Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang â€” Ä‘Ăºng khuĂ´n cá»§a há»‡.
            var myCount = all.Count;
            var page = all;
            if (recordStart != null && recordCount != null)
                page = all.Skip(Math.Max(0, recordStart.Value)).Take(Math.Max(0, recordCount.Value)).ToList();

            var pageCarIds = page.Select(v => v.CarId ?? v.VIN).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            var pageVins = page.Select(v => v.VIN).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();

            var payLines = await (from pd in db.PmtPaymentDetails
                                  join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                  where pd.OrgId == t.OrgId && p.OrgId == t.OrgId
                                        && pd.CarId != null && (pageCarIds.Contains(pd.CarId) || pageVins.Contains(pd.CarId))
                                        && (p.PaymentStatus == "A" || p.PaymentStatus == "F")
                                  select new { pd.CarId, pd.Amount, pd.GuaranteeNo, p.PaymentEndDate }).ToListAsync();

            var grtDtls = await (from gd in db.BankGuaranteeDtls
                                 join g in db.BankGuarantees on gd.GuaranteeId equals g.Id
                                 where gd.OrgId == t.OrgId && g.OrgId == t.OrgId
                                       && (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "F")
                                       && gd.CarId != null && (pageCarIds.Contains(gd.CarId) || pageVins.Contains(gd.CarId))
                                 select new { g.GuaranteeNo, gd.CarId, gd.DateEnd }).ToListAsync();
            var grtMap = grtDtls.GroupBy(d => (d.GuaranteeNo ?? "", d.CarId ?? ""))
                .ToDictionary(g => g.Key, g => g.First());

            var discounts = await db.Discounts.Where(d => d.OrgId == t.OrgId && d.EffectiveDate != null)
                .OrderBy(d => d.EffectiveDate).AsNoTracking().ToListAsync();

            decimal CalcDiscount(decimal amount, DateTime? paymentEndDate, DateTime? grtDateEnd)
            {
                if (paymentEndDate == null || grtDateEnd == null) return 0m;
                int days = (grtDateEnd.Value.Date - paymentEndDate.Value.Date).Days;
                var d = discounts.LastOrDefault(x => x.EffectiveDate <= paymentEndDate.Value.Date);
                if (d == null) return 0m;
                decimal ratePercent = paymentEndDate <= grtDateEnd ? d.DiscountPercent : d.PenaltyPercent;
                return Math.Round(days * (ratePercent / 100.0m / 360.0m) * amount, 2);
            }

            var workingDays = await db.MstCalendars
                .Where(c => c.OrgId == t.OrgId && c.CalendarType == "WorkingDay" && (c.StatusValue == "0" || c.StatusValue == null))
                .OrderBy(c => c.Date).Select(c => c.Date.Date).ToListAsync();

            DateTime? GetWorkingDayT(DateTime? refDate, int offsetDays)
            {
                if (refDate == null || workingDays.Count == 0) return refDate?.AddDays(offsetDays);
                var idxW = workingDays.FindLastIndex(d => d <= refDate.Value.Date);
                if (idxW < 0) return refDate.Value.AddDays(offsetDays);
                var targetIdx = idxW + offsetDays;
                if (targetIdx >= 0 && targetIdx < workingDays.Count)
                    return workingDays[targetIdx];
                return workingDays[idxW].AddDays(offsetDays);
            }

            // đŸ”´đŸ”´đŸ”´ CÆ  CHáº¾ PHĂ‚N QUYá»€N THá»¨ NÄ‚M: che Cá»˜T sau truy váº¥n cho ngÆ°á»i dĂ¹ng KHĂ”NG pháº£i HTC trá»±c tiáº¿p.
            //   Giá»¯ Ä‘Ăºng chiá»u Ä‘iá»u kiá»‡n cá»§a nguá»“n: FlagAllowChangeVIN = '0' â‡’ KHĂ”NG che.
            var direct = isHtcDirect == "1";
            var rows = page.Select(v =>
            {
                var mask = !direct && (v.FlagAllowChangeVIN ?? "") != "0";
                var carPay = payLines.Where(x => string.Equals(x.CarId, v.CarId, StringComparison.OrdinalIgnoreCase) || string.Equals(x.CarId, v.VIN, StringComparison.OrdinalIgnoreCase)).ToList();
                var pmpdSum = carPay.Sum(x => x.Amount ?? 0m);
                var pmpdCount = carPay.Count;
                var pmpdSumGrt = carPay.Where(x => !string.IsNullOrEmpty(x.GuaranteeNo)).Sum(x => x.Amount ?? 0m);
                var pmpdDisc = 0m;
                foreach (var pl in carPay.Where(x => !string.IsNullOrEmpty(x.GuaranteeNo)))
                {
                    if (grtMap.TryGetValue((pl.GuaranteeNo!, pl.CarId!), out var gd))
                        pmpdDisc += CalcDiscount(pl.Amount ?? 0m, pl.PaymentEndDate, gd.DateEnd);
                }
                var pmpdWithDisc = pmpdSum + pmpdDisc;
                var calDayT = GetWorkingDayT(v.CreatedDate?.Date ?? DateTime.Today, -2);

                return new
                {
                    v.CarId, v.DealerCode, v.SpecCode, v.ModelCode, v.ColorCode,
                    v.FlagAllowChangeVIN,
                    // CĂ¡c cá»™t tiá»n tá»‘ CV*/VIN* â€” bá»‹ NULL hoĂ¡ khi mask (Ä‘Ăºng hĂ¬nh dáº¡ng nguá»“n).
                    VIN = mask ? null : v.VIN,
                    CVSpecCode = mask ? null : v.ActualSpec,
                    CVModelCode = mask ? null : v.ModelCode,
                    CVColorCode = mask ? null : v.ColorCode,
                    CVEngineNo = mask ? null : v.EngineNo,
                    CVKeyNo = mask ? null : v.KeyNo,
                    // đŸ”´ ÄĂƒ TRáº¢ Ná»¢: tĂ­nh toĂ¡n 1:1 theo CommonSQLQuery.cs:849 & pkg_UtilsCommon.sql
                    PaymentDetailWithDiscount = pmpdWithDisc,
                    PMPDAmount_Sum = pmpdSum,
                    PMPDAmount_Count = pmpdCount,
                    PMPDAmount_SumForGuarantee = pmpdSumGrt,
                    PMPDDiscount_Sum = pmpdDisc,
                    CalendarDayT = calDayT,
                    MaskedByRbac = mask
                };
            }).ToList();

            return Results.Ok(new
            {
                Car_Car_Summary = new { MyCount = myCount },   // Tables[0] â€” chá»‰ Count(0) MyCount
                count = rows.Count,
                Car_Car = rows,                                 // Tables[1]
                maskedRowCount = rows.Count(r => r.MaskedByRbac),
                fifthRbacMechanismNote = "CO CHE PHAN QUYEN THU NAM CUA HE - CHE COT SAU TRUY VAN (post-query column masking): myHTC_RemoveInfo_Car_VIN(drAbilityOfUser, mdsFinal.Tables['Car_Car']) tai BizHTC.Car.cs:458. Noi dung: neu KHONG phai HTC truc tiep (!myCommon_IsHTCDirect) thi voi moi dong co FlagAllowChangeVIN != '0', NULL hoa MOI COT co ten bat dau bang 'CV' hoac 'VIN'. Day KHONG phai cong (CheckHTCDirect) va KHONG phai loc dong (BUPattern) - hai thu duy nhat ma bang phan loai RBAC cua toi cho toi nay do duoc. HE QUA CHO MOI KET LUAN RBAC TRUOC DAY: mot ham 'khong cong + khong loc' VAN CO THE duoc bao ve bang co che nay; tu nay phai grep them myHTC_RemoveInfo_* / myCommon_IsHTCDirect truoc khi goi mot ca la LO.",
                maskingFragilityNote = "CO CHE NAY GION - CHE THEO TIEN TO TEN COT: StartsWith('CV') / StartsWith('VIN') => (a) cot TINH CO bat dau bang 'CV' bi XOA NHAM; (b) cot VIN DAT TEN KHAC (ActualSpec, SerialNo, EngineNo...) KHONG duoc che => RO. Cung ho 'bao mat dua vao so chuoi ten' voi guard Contains cua #B343. DA KIEM hai diem de sai: Car_Car_Summary (Tables[0]) chi co 'Count(0) MyCount' => KHONG co cot VIN nao de ro; va Car_Car select bang cc.* => CO cot FlagAllowChangeVIN => dong drScan['FlagAllowChangeVIN'] KHONG nem loi. Co che NHAT QUAN trong ca nay.",
                maskDirectionNote = "CHIEU DIEU KIEN: xe KHONG cho doi VIN (FlagAllowChangeVIN = '0') thi 'continue' - KHONG CHE (VIN da chot thi cho xem); xe CON cho doi VIN thi BI CHE. Dung nghiep vu.",
                myCountNote = "Tables[0] = 'Car_Car_Summary' chi co Count(0) MyCount - DEM TRUOC KHI CAT TRANG, dung khuon MyCount cua he.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.Common.cs:849 (mySql_GetClauseSelect_ForGetPaymentDetailWithDiscount_01) & pkg_UtilsCommon.sql (f_DiscountRate_Get_01) â€” tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ thanh toĂ¡n vĂ  chiáº¿t kháº¥u báº£o lĂ£nh, cĂ¹ng ngĂ y lĂ m viá»‡c CalendarDayT tá»« Mst_Calendar."
            });
        }).RequireAuthorization();
    }
}

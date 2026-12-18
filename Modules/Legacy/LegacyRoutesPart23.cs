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
    internal static void MapLegacyPart23(this WebApplication app)
    {

        // ===== đŸ”´ #279 BĂO CĂO SSI (Sales Satisfaction Index) â€” `RptSSI_ICIC_New2011119` =====
        // Chuá»—i gá»i 3 táº§ng: WS iCIC `Sales_ReportSSI_New20180622` (`ERP.ICIC/BizSalesSv.DlsDeal.cs:4681`, há»‡ CHá»ˆ
        //   CĂ“ TRĂN LAPTOP) â†’ proxy sang `WSHTC64.RptSSI_ICIC` â†’ biz tháº­t `BizHTC.DealerSales.cs:6504` (cĂ¢y
        //   `ERP.V15.DataWH.Release.2025`, file nĂ y KHá»P 2 mĂ¡y â€” xem báº£ng Ä‘o toĂ n cĂ¢y #273).
        //
        // â ï¸ TRACE TWIN â€” chĂº thĂ­ch `// Used` ÄĂNH Lá»ªA: cáº£ `Sales_ReportSSI` láº«n `Sales_ReportSSI_New20180622`
        //   Ä‘á»u Ä‘Æ°á»£c tĂ¡c giáº£ ghi `// Used`, nhÆ°ng WS chá»‰ gá»i báº£n `_New20180622` â‡’ báº£n kia CHáº¾T. ChĂº thĂ­ch cá»§a
        //   ngÆ°á»i viáº¿t KHĂ”NG thay Ä‘Æ°á»£c viá»‡c trace lá»i gá»i.
        // â ï¸ Báº£n biz tháº­t cÅ©ng cĂ³ nhiá»u báº£n trong `TERP.BizHTC/Backup/` vĂ  `Delete.BizHTC.*` â€” sweep .csproj cho
        //   tháº¥y **106 file CHáº¾T** trong TERP.BizHTC (cáº£ thÆ° má»¥c `Backup/` khĂ´ng Ä‘Æ°á»£c biĂªn dá»‹ch).
        //
        // đŸ”´ CĂ”NG THá»¨C `Mytotal` = Sá» CĂ‚U ÄĂƒ TRáº¢ Lá»œI, Ä‘áº¿m trĂªn **Survey1..Survey29**:
        //   `case when (Survey{i} is null or Survey{i} = '' or Survey{i} = 0) then 0 else 1 end` rá»“i Cá»˜NG láº¡i.
        //   â‡’ tráº£ lá»i **"0" cÅ©ng bá»‹ coi lĂ  CHÆ¯A tráº£ lá»i** (nguá»“n so cá»™t text vá»›i sá»‘ 0 â€” Ă©p kiá»ƒu ngáº§m).
        //
        // đŸ”´ Bá»˜ Lá»ŒC `StatusAnswer` (`TConst.SurveyStage`) â€” vĂ  **hai nhĂ¡nh CHá»’NG NHAU**:
        //   `ALLANSWERED` â‡’ `Mytotal >= 12` Â· `ANSWERED` â‡’ `Mytotal >= 0 and < 12` Â· `NOANSWER` â‡’ `Mytotal = 0`
        //   â ï¸ `Mytotal = 0` **thoáº£ Cáº¢ `ANSWERED` LáºªN `NOANSWER`** (vĂ¬ `>= 0`). Giá»¯ nguyĂªn hĂ nh vi nguá»“n.
        //   â ï¸ TĂªn háº±ng `ALLANSWERED` ÄĂNH Lá»ªA: ngÆ°á»¡ng lĂ  **12**, khĂ´ng pháº£i 29 â€” "tráº£ lá»i háº¿t" á»Ÿ Ä‘Ă¢y nghÄ©a lĂ 
        //      **tá»« 12 cĂ¢u trá»Ÿ lĂªn**. Äá»c tĂªn háº±ng mĂ  khĂ´ng tra ngÆ°á»¡ng lĂ  port sai.
        //
        // đŸ”´ HAI ÄIá»€U KIá»†N Lá»ŒC GIAO Dá»CH:
        //   `and dd.DealerCodeBuyer is null` â€” **KHĂ”NG tĂ­nh giao dá»‹ch bĂ¡n ngang** (Ä‘áº¡i lĂ½ bĂ¡n cho Ä‘áº¡i lĂ½), nguá»“n
        //     ghi chĂº `-- KhĂ´ng tĂ­nh giao dá»‹ch bĂ¡n ngang 20170703`.
        //   `and dd.FlagInitDeal = '0'` â€” loáº¡i giao dá»‹ch khá»Ÿi táº¡o.
        // â ï¸ DĂ²ng `-- and dd.CtmCareFlag = '1'` **ÄĂƒ Bá» COMMENT** kĂ¨m ghi chĂº *"BĂ¡o cĂ¡o SSI: Hiá»‡n nay dá»¯ liá»‡u chá»‰
        //   hiá»ƒn thá»‹ cĂ¡c kiá»ƒm chá»©ng tráº¡ng thĂ¡i A"* â‡’ **KHĂ”NG lá»c theo cá» kiá»ƒm chá»©ng**. Port theo dĂ²ng ÄANG CHáº Y.
        app.MapGet("/api/report/ssi", async (AppDbContext db, ITenantContext t,
            string? dealer, DateTime? deliveryFrom, DateTime? deliveryTo,
            DateTime? ctmCareFrom, DateTime? ctmCareTo, string? statusAnswer) =>
        {
            var stage = (statusAnswer ?? "").Trim().ToUpperInvariant();
            if (stage.Length > 0 && stage is not ("ALLANSWERED" or "ANSWERED" or "NOANSWER"))
                return Results.BadRequest(new { error = "StatusAnswer pháº£i lĂ  ALLANSWERED | ANSWERED | NOANSWER." });

            var deals = db.DealerDeals.Where(d => d.OrgId == t.OrgId
                // KhĂ´ng tĂ­nh giao dá»‹ch BĂN NGANG (Ä‘áº¡i lĂ½ bĂ¡n cho Ä‘áº¡i lĂ½) â€” nguá»“n: 20170703.
                && (d.DealerCodeBuyer == null || d.DealerCodeBuyer == "")
                // Loáº¡i giao dá»‹ch khá»Ÿi táº¡o.
                && (d.FlagInitDeal == null || d.FlagInitDeal == "0"));
            if (!string.IsNullOrWhiteSpace(dealer)) deals = deals.Where(d => d.DealerCode == dealer!.Trim().ToUpperInvariant());
            if (ctmCareFrom.HasValue) deals = deals.Where(d => d.CtmCareUpdDate != null && d.CtmCareUpdDate >= ctmCareFrom.Value);
            if (ctmCareTo.HasValue) deals = deals.Where(d => d.CtmCareUpdDate != null && d.CtmCareUpdDate <= ctmCareTo.Value);
            var dealList = await deals.AsNoTracking().ToListAsync();
            var dealIds = dealList.Select(d => d.Id).ToList();

            var lines = await db.DealerDealDetails
                .Where(x => x.OrgId == t.OrgId && dealIds.Contains(x.DealId)
                            && (deliveryFrom == null || (x.DeliveryDate != null && x.DeliveryDate >= deliveryFrom))
                            && (deliveryTo == null || (x.DeliveryDate != null && x.DeliveryDate <= deliveryTo)))
                .AsNoTracking().ToListAsync();

            var vins = lines.Select(l => l.CarId).Distinct().ToList();
            var surveys = await db.DlsVinSurveys.Where(s => s.OrgId == t.OrgId && vins.Contains(s.VIN)).AsNoTracking().ToListAsync();

            // ÄĂºng cĂ´ng thá»©c nguá»“n: rá»—ng/null/"0" â‡’ CHÆ¯A tráº£ lá»i.
            static int Answered(string? v) => string.IsNullOrWhiteSpace(v) || v.Trim() == "0" ? 0 : 1;
            int MyTotal(DlsVinSurvey s) =>
                Answered(s.Survey1) +        Answered(s.Survey2) +        Answered(s.Survey3) +        Answered(s.Survey4) +        Answered(s.Survey5) +        Answered(s.Survey6) +        Answered(s.Survey7) +        Answered(s.Survey8) +        Answered(s.Survey9) +        Answered(s.Survey10) +        Answered(s.Survey11) +        Answered(s.Survey12) +        Answered(s.Survey13) +        Answered(s.Survey14) +        Answered(s.Survey15) +        Answered(s.Survey16) +        Answered(s.Survey17) +        Answered(s.Survey18) +        Answered(s.Survey19) +        Answered(s.Survey20) +        Answered(s.Survey21) +        Answered(s.Survey22) +        Answered(s.Survey23) +        Answered(s.Survey24) +        Answered(s.Survey25) +        Answered(s.Survey26) +        Answered(s.Survey27) +        Answered(s.Survey28) +        Answered(s.Survey29);

            var totals = surveys.ToDictionary(s => s.VIN, s => MyTotal(s));
            var dealById = dealList.ToDictionary(d => d.Id);

            var rows = lines.Select(l =>
            {
                var d = dealById[l.DealId];
                var my = totals.TryGetValue(l.CarId, out var m) ? m : 0;
                return new
                {
                    dealNo = d.DealNo, carId = l.CarId, plateNo = l.PlateNo,
                    deliveryDate = l.DeliveryDate, cusInvoiceNo = l.CusInvoiceNo, cusInvoiceDate = l.CusInvoiceDate,
                    dealerCode = d.DealerCode, ctmCareFlag = d.CtmCareFlag, ctmCareUpdDate = d.CtmCareUpdDate,
                    ctmCareUpdBy = d.CtmCareUpdBy, ctmCareRemark = d.CtmCareRemark,
                    myTotal = my,
                };
            })
            // Ba nhĂ¡nh nguyĂªn vÄƒn nguá»“n â€” KHĂ”NG sá»­a chá»— chá»“ng nhau cá»§a ANSWERED/NOANSWER.
            .Where(r => stage.Length == 0
                     || (stage == "ALLANSWERED" && r.myTotal >= 12)
                     || (stage == "ANSWERED" && r.myTotal >= 0 && r.myTotal < 12)
                     || (stage == "NOANSWER" && r.myTotal == 0))
            .OrderByDescending(r => r.deliveryDate).Take(500).ToList();

            return Results.Ok(new
            {
                statusAnswer = stage.Length == 0 ? null : stage,
                allAnsweredThreshold = 12,        // ngÆ°á»¡ng THáº¬T cá»§a nguá»“n (KHĂ”NG pháº£i 29)
                surveyQuestionCount = 29,
                summary = new
                {
                    total = rows.Count,
                    allAnswered = rows.Count(r => r.myTotal >= 12),
                    noAnswer = rows.Count(r => r.myTotal == 0),
                },
                count = rows.Count, rows,
            });
        }).RequireAuthorization();


        // ===== KHáº¢O SĂT bĂ¡n láº»: theo GIAO Dá»CH (DLS_DealSurvey) vĂ  theo XE/VIN (DLS_VINSurvey) =====
        // Port 1:1 `DealerSalesDealUpdate_Survey_New20190424` (BizHTC.DealerSales.cs:5225) vĂ 
        // `DlsVINSurvey_Update_New20190424` (7214). TWIN: Ä‘Ă£ diff TOĂ€N Bá»˜ danh sĂ¡ch hĂ m cá»§a cá»¥m á»Ÿ cáº£ hai WS â€”
        // **khá»›p hoĂ n toĂ n**, khĂ´ng cĂ³ hĂ m nĂ o lá»‡ch bit (khĂ¡c cá»¥m KH Ä‘áº¡i lĂ½ á»Ÿ #124).
        // đŸ”´ 29 cĂ¢u há»i `Survey1`..`Survey29` lĂ  **cá»™t Rá»œI**, khĂ´ng pháº£i báº£ng con â€” giá»¯ nguyĂªn dáº¡ng Ä‘á»ƒ khá»›p
        //    schema khi import dá»¯ liá»‡u tháº­t tá»« SQL 228.
        // đŸ”´ KHĂC BIá»†T dual-write giá»¯a HAI báº£ng anh em: `DLS_DealSurvey` ghi Cáº¢ `_dbMain` láº«n `_dbWH`
        //    (5225-5226), cĂ²n `DLS_VINSurvey` cĂ³ dĂ²ng `_dbWH` **Bá» COMMENT** (7215, 7538) â‡’ chá»‰ ghi `_dbMain`.
        //    Äá»«ng suy hĂ nh vi tá»« báº£ng nĂ y sang báº£ng kia.
        // đŸ”´ Cáº£ hai lĂ  **UPSERT theo khoĂ¡** (DealNo / VIN): nguá»“n cĂ³ nhĂ¡nh táº¡o má»›i vĂ  nhĂ¡nh cáº­p nháº­t riĂªng
        //    (5225 vs 5276; 7214 vs 7537).
        app.MapGet("/api/dealsurveys", async (AppDbContext db, ITenantContext t, string? dealNo) =>
        {
            var qy = db.DlsDealSurveys.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) qy = qy.Where(x => x.DealNo == dealNo);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.DealNo, x.Note, x.ContactDate,
                x.Survey1, x.Survey2, x.Survey3, x.Survey4, x.Survey5, x.Survey6, x.Survey7, x.Survey8, x.Survey9, x.Survey10, x.Survey11, x.Survey12, x.Survey13, x.Survey14, x.Survey15, x.Survey16, x.Survey17, x.Survey18, x.Survey19, x.Survey20, x.Survey21, x.Survey22, x.Survey23, x.Survey24, x.Survey25, x.Survey26, x.Survey27, x.Survey28, x.Survey29,
                x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealsurveys/save", async (DlsDealSurveyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.DealNo ?? "").Trim();
            if (no.Length < 1) return Results.BadRequest(new { error = "Sá»‘ giao dá»‹ch rá»—ng." });
            var row = await db.DlsDealSurveys.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            var isNew = row is null;
            if (isNew) { row = new DlsDealSurvey { OrgId = t.OrgId, DealNo = no }; db.DlsDealSurveys.Add(row); }
            row!.Note = dto.Note;
            row.ContactDate = dto.ContactDate;
            row.Survey1 = dto.Survey1;
            row.Survey2 = dto.Survey2;
            row.Survey3 = dto.Survey3;
            row.Survey4 = dto.Survey4;
            row.Survey5 = dto.Survey5;
            row.Survey6 = dto.Survey6;
            row.Survey7 = dto.Survey7;
            row.Survey8 = dto.Survey8;
            row.Survey9 = dto.Survey9;
            row.Survey10 = dto.Survey10;
            row.Survey11 = dto.Survey11;
            row.Survey12 = dto.Survey12;
            row.Survey13 = dto.Survey13;
            row.Survey14 = dto.Survey14;
            row.Survey15 = dto.Survey15;
            row.Survey16 = dto.Survey16;
            row.Survey17 = dto.Survey17;
            row.Survey18 = dto.Survey18;
            row.Survey19 = dto.Survey19;
            row.Survey20 = dto.Survey20;
            row.Survey21 = dto.Survey21;
            row.Survey22 = dto.Survey22;
            row.Survey23 = dto.Survey23;
            row.Survey24 = dto.Survey24;
            row.Survey25 = dto.Survey25;
            row.Survey26 = dto.Survey26;
            row.Survey27 = dto.Survey27;
            row.Survey28 = dto.Survey28;
            row.Survey29 = dto.Survey29;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.DealNo, created = isNew });
        }).RequireAuthorization();


        app.MapGet("/api/vinsurveys", async (AppDbContext db, ITenantContext t, string? vin) =>
        {
            var qy = db.DlsVinSurveys.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(x => x.VIN == vin);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.VIN, x.Note, x.ContactDate, x.SurveyGmail,
                x.Survey1, x.Survey2, x.Survey3, x.Survey4, x.Survey5, x.Survey6, x.Survey7, x.Survey8, x.Survey9, x.Survey10, x.Survey11, x.Survey12, x.Survey13, x.Survey14, x.Survey15, x.Survey16, x.Survey17, x.Survey18, x.Survey19, x.Survey20, x.Survey21, x.Survey22, x.Survey23, x.Survey24, x.Survey25, x.Survey26, x.Survey27, x.Survey28, x.Survey29,
                x.SurveyDateTime, x.SurveyPosition, x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/vinsurveys/save", async (DlsVinSurveyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            if (vin.Length < 1) return Results.BadRequest(new { error = "VIN rá»—ng." });
            var row = await db.DlsVinSurveys.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
            var isNew = row is null;
            if (isNew) { row = new DlsVinSurvey { OrgId = t.OrgId, VIN = vin }; db.DlsVinSurveys.Add(row); }
            row!.Note = dto.Note;
            row.ContactDate = dto.ContactDate;
            row.SurveyGmail = dto.SurveyGmail;
            row.Survey1 = dto.Survey1;
            row.Survey2 = dto.Survey2;
            row.Survey3 = dto.Survey3;
            row.Survey4 = dto.Survey4;
            row.Survey5 = dto.Survey5;
            row.Survey6 = dto.Survey6;
            row.Survey7 = dto.Survey7;
            row.Survey8 = dto.Survey8;
            row.Survey9 = dto.Survey9;
            row.Survey10 = dto.Survey10;
            row.Survey11 = dto.Survey11;
            row.Survey12 = dto.Survey12;
            row.Survey13 = dto.Survey13;
            row.Survey14 = dto.Survey14;
            row.Survey15 = dto.Survey15;
            row.Survey16 = dto.Survey16;
            row.Survey17 = dto.Survey17;
            row.Survey18 = dto.Survey18;
            row.Survey19 = dto.Survey19;
            row.Survey20 = dto.Survey20;
            row.Survey21 = dto.Survey21;
            row.Survey22 = dto.Survey22;
            row.Survey23 = dto.Survey23;
            row.Survey24 = dto.Survey24;
            row.Survey25 = dto.Survey25;
            row.Survey26 = dto.Survey26;
            row.Survey27 = dto.Survey27;
            row.Survey28 = dto.Survey28;
            row.Survey29 = dto.Survey29;
            // đŸ”´ Nguá»“n tá»± Ä‘áº·t thá»i Ä‘iá»ƒm kháº£o sĂ¡t = DateTime.Now, KHĂ”NG nháº­n tá»« client (dĂ²ng 7213).
            row.SurveyDateTime = DateTime.Now;
            row.SurveyPosition = dto.SurveyPosition;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.VIN, created = isNew });
        }).RequireAuthorization();


        // đŸ”´ #124 Sá»­a KH Ä‘áº¡i lĂ½ â€” port `DealerSalesDealerCustomerUpdateAll_New20210109` (Biz.HTC.WH.cs:108188).
        // TWIN: WS 64-bit gá»i báº£n 2021 nĂ y, WS 32-bit váº«n gá»i báº£n 2018 â€” canonical lĂ  báº£n 2021 ("NĂ¢ng cáº¥p ghi log").
        // Sau khi ghi báº£n chĂ­nh, nguá»“n **chá»¥p SNAPSHOT toĂ n bá»™ báº£n ghi** sang `DLS_DealerCustomer_Upd`
        // (`AcceptChanges()` + `SetAdded()` rá»“i SaveData, dĂ²ng 108529-108541) â€” KHĂ”NG pháº£i cáº·p Old/New.
        app.MapPost("/api/dealercustomers/update", async (DealerCustomerUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.CustomerCode ?? "").Trim().ToUpperInvariant();
            var c = await db.DealerCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CustomerCode == code);
            if (c is null) return Results.NotFound(new { error = "DealerSalesDealerCustomerUpdate_CustomerNotFound", customerCode = code });
            if (dto.FullName is not null && string.IsNullOrWhiteSpace(dto.FullName)) return Results.BadRequest(new { error = "DealerSalesDealerCustomerUpdate_InvalidFullName" });
            if (dto.FullNameEN is not null && dto.FullNameEN.Trim().Length < 1) return Results.BadRequest(new { error = "DealerSalesDealerCustomerUpdate_InvalidFullNameEN" });

            // Nguá»“n ghi cĂ¡c cá»™t nĂ y khĂ´ng Ä‘iá»u kiá»‡n; riĂªng IDCardType/IDCardNo chá»‰ ghi khi KHĂ”NG rá»—ng
            // (`if (!IsEmpty(...))`, dĂ²ng 108515-108516) â€” giá»¯ Ä‘Ăºng Ä‘á»ƒ khĂ´ng xoĂ¡ máº¥t giáº¥y tá» Ä‘Ă£ lÆ°u.
            if (!string.IsNullOrWhiteSpace(dto.FullName)) c.FullName = dto.FullName!.Trim();
            c.FullNameEN = dto.FullNameEN;
            c.Gender = dto.Gender;
            if (!string.IsNullOrWhiteSpace(dto.Address)) c.Address = dto.Address!.Trim();
            if (!string.IsNullOrWhiteSpace(dto.PhoneNo)) c.PhoneNo = dto.PhoneNo!.Trim();
            c.TaxCode = dto.TaxCode;
            c.ProvinceCode = dto.ProvinceCode;
            c.DistrictCode = dto.DistrictCode;
            c.CusBaseCode = dto.CusBaseCode;          // cá»™t nguá»“n: CustomerBaseCode
            c.DateOfBirth = dto.DateOfBirth;
            c.Email = dto.Email;
            c.RepresentName = dto.RepresentName;
            c.Position = dto.Position;
            c.CusAccountBank = dto.CusAccountBank;
            if (!string.IsNullOrWhiteSpace(dto.IDCardType)) c.IDCardType = dto.IDCardType;
            if (!string.IsNullOrWhiteSpace(dto.IDCardNo)) c.IDCardNo = dto.IDCardNo;
            var whoUpd = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            c.LogLUDateTime = DateTime.Now;
            c.LogLUBy = whoUpd;

            // đŸ”´ Snapshot SAU khi sá»­a, Ä‘Ăºng nhÆ° nguá»“n.
            db.DealerCustomerUpdLogs.Add(new DealerCustomerUpdLog
            {
                OrgId = t.OrgId, CustomerCode = c.CustomerCode, DealerCode = c.DealerCode,
                CusBaseCode = c.CusBaseCode, FullName = c.FullName, FullNameEN = c.FullNameEN,
                Address = c.Address, PhoneNo = c.PhoneNo, Email = c.Email, TaxCode = c.TaxCode,
                ProvinceCode = c.ProvinceCode, DistrictCode = c.DistrictCode,
                IDCardNo = c.IDCardNo, IDCardType = c.IDCardType, Gender = c.Gender, DateOfBirth = c.DateOfBirth,
                RepresentName = c.RepresentName, Position = c.Position, CusAccountBank = c.CusAccountBank,
                LoggedAt = DateTime.Now,
                LoggedBy = whoUpd,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { c.CustomerCode, c.FullName, logged = true, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        // Äá»c nháº­t kĂ½ sá»­a. VĂ¬ nguá»“n lÆ°u SNAPSHOT (khĂ´ng pháº£i Old/New), muá»‘n biáº¿t "Ä‘á»•i gĂ¬" pháº£i so hai báº£n liĂªn tiáº¿p.
        app.MapGet("/api/dealercustomers/updlogs", async (AppDbContext db, ITenantContext t, string? customerCode) =>
        {
            var qy = db.DealerCustomerUpdLogs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(customerCode)) qy = qy.Where(x => x.CustomerCode == customerCode);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.CustomerCode, x.DealerCode, x.CusBaseCode, x.FullName, x.FullNameEN, x.Address, x.PhoneNo,
                x.Email, x.TaxCode, x.ProvinceCode, x.DistrictCode, x.IDCardNo, x.IDCardType, x.Gender,
                x.DateOfBirth, x.RepresentName, x.Position, x.CusAccountBank, x.LoggedAt, x.LoggedBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, note = "Má»—i dĂ²ng lĂ  SNAPSHOT toĂ n bá»™ báº£n ghi sau má»™t láº§n sá»­a (nguá»“n khĂ´ng lÆ°u Old/New)." });
        }).RequireAuthorization();


        app.MapPost("/api/dealercustomers", async (DealerCustomerDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.CustomerCode is not null && dto.CustomerCode.Trim().Length < 1) return Results.BadRequest(new { error = "DealerSalesDealerCustomerCreate_InvalidCustomerCode" });
            if (string.IsNullOrWhiteSpace(dto.CusTypeCode)) return Results.BadRequest(new { error = "HĂ£y nháº­p loáº¡i khĂ¡ch hĂ ng." });
            if (string.IsNullOrWhiteSpace(dto.FullName)) return Results.BadRequest(new { error = "DealerSalesDealerCustomerCreate_InvalidFullName" });
            if (dto.FullNameEN is not null && dto.FullNameEN.Trim().Length < 1) return Results.BadRequest(new { error = "DealerSalesDealerCustomerCreate_InvalidFullNameEN" });
            if (string.IsNullOrWhiteSpace(dto.Address)) return Results.BadRequest(new { error = "HĂ£y nháº­p Äá»‹a chá»‰." });
            if (string.IsNullOrWhiteSpace(dto.PhoneNo)) return Results.BadRequest(new { error = "HĂ£y nháº­p Sá»‘ Ä‘iá»‡n thoáº¡i." });
            // audit 2026-09-03: regex Ä‘Ăºng nguá»“n Util.IsPhoneNumber2 (FrmNewCustomer.txtPhone_Validating)
            if (!System.Text.RegularExpressions.Regex.IsMatch(dto.PhoneNo.Trim(), @"^(01[2689]|09|08|07|06|05|04|03|02)[0-9]{8,9}$"))
                return Results.BadRequest(new { error = "Sá»‘ Ä‘iá»‡n thoáº¡i khĂ´ng há»£p lá»‡!" });
            if (!string.IsNullOrWhiteSpace(dto.IDCardNo) && dto.IDCardNo.Any(ch => !char.IsLetterOrDigit(ch)))
                return Results.BadRequest(new { error = "IDCardNo khĂ´ng Ä‘Æ°á»£c nháº­p kĂ½ tá»± Ä‘áº·c biá»‡t." });
            // audit 2026-09-03: bá»• sung guard thiáº¿u â€” nguá»“n báº¯t buá»™c Tá»‰nh/Giá»›i tĂ­nh/Nguá»“n KH (btnApply_Click)
            if (string.IsNullOrWhiteSpace(dto.ProvinceCode)) return Results.BadRequest(new { error = "HĂ£y chá»n Tá»‰nh." });
            if (string.IsNullOrWhiteSpace(dto.Gender)) return Results.BadRequest(new { error = "HĂ£y chá»n Giá»›i tĂ­nh." });
            if (string.IsNullOrWhiteSpace(dto.CusBaseCode)) return Results.BadRequest(new { error = "HĂ£y chá»n Nguá»“n khĂ¡ch hĂ ng." });
            if (!string.IsNullOrWhiteSpace(dto.Email) && !System.Text.RegularExpressions.Regex.IsMatch(dto.Email, @"\w+([-+.']\w+)*@\w+([-.]\w+)*\.\w+([-.]\w+)*"))
                return Results.BadRequest(new { error = "Email khĂ´ng há»£p lá»‡." });
            var code = string.IsNullOrWhiteSpace(dto.CustomerCode) ? "DC" + DateTime.Now.ToString("yyMMddHHmmss") : dto.CustomerCode.Trim().ToUpperInvariant();
            if (await db.DealerCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.CustomerCode == code))
                return Results.BadRequest(new { error = "CommonAppData_DealerSalesCustomerFound", code, message = $"MĂ£ KH {code} Ä‘Ă£ tá»“n táº¡i!" });
            var whoCust = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowCust = DateTime.Now;
            var c = new DealerCustomer
            {
                OrgId = t.OrgId, CustomerCode = code, DealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant(), CusTypeCode = dto.CusTypeCode.Trim(),
                CreatedBy = whoCust,
                CreatedAt = nowCust,
                CreatedDate = dto.CreatedDate ?? nowCust,
                LogLUDateTime = dto.LogLUDateTime ?? nowCust,
                LogLUBy = dto.LogLUBy ?? whoCust,
                CusBaseCode = dto.CusBaseCode, FullName = dto.FullName.Trim(), FullNameEN = dto.FullNameEN, Address = dto.Address.Trim(), PhoneNo = dto.PhoneNo.Trim(),
                Email = dto.Email, TaxCode = dto.TaxCode, ProvinceCode = dto.ProvinceCode, DistrictCode = dto.DistrictCode,
                IDCardNo = dto.IDCardNo, IDCardType = dto.IDCardType, Gender = dto.Gender, DateOfBirth = dto.DateOfBirth,
                RepresentName = dto.RepresentName, Position = dto.Position, CusAccountBank = dto.CusAccountBank
            };
            db.DealerCustomers.Add(c); await db.SaveChangesAsync();
            return Results.Ok(new { c.CustomerCode, c.FullName, c.CreatedDate, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        // ===== Giao dá»‹ch bĂ¡n láº» Ä‘áº¡i lĂ½ (DealerDeal â€” port 1:1 FrmNewDeal/FrmMngDeal, DMSales.Foton/SalesDealer) =====
        // ===== Sá»­a ngĂ y láº­p HÄ + cá» kiá»ƒm chá»©ng CSKH (EditDeal â€” port 1:1 FrmEditDeal_DealDate/FrmEditDeal_KiemChung, 2010.HTC/SalesDealer) =====
        app.MapGet("/api/editdeal/dealinfo", async (AppDbContext db, ITenantContext t, string? dealNo, string? dealer) =>
        {
            var q = db.DealerDeals.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(x => x.DealNo.Contains(dealNo!) || (x.DealNoUser != null && x.DealNoUser.Contains(dealNo!)));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            var rows = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.Id, x.DealNo, x.DealNoUser, x.DealerCode, dealDate = x.DealDate.ToString("yyyy-MM-dd"), x.CtmCareFlag,
                x.CtmCareUpdDate, x.CtmCareUpdBy, x.CtmCareRemark,   // #196 Â§12
                x.FlagInitDeal   // #279 Â§12
            }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        // Sá»­a ngĂ y láº­p HÄ (khĂ´ng tÆ°Æ¡ng lai) vĂ /hoáº·c cá» kiá»ƒm chá»©ng CSKH (1=Ä‘Ă£ kiá»ƒm chá»©ng / 0=chÆ°a).
        app.MapPost("/api/editdeal/dealinfo", async (List<DealInfoFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (d is null) { changes.Add(new { f.Id, error = "KhĂ´ng tĂ¬m tháº¥y HÄ." }); continue; }
                DateTime newDate = d.DealDate;
                if (!string.IsNullOrWhiteSpace(f.DealDate))
                {
                    if (!DateTime.TryParse(f.DealDate, out var dt)) { changes.Add(new { f.Id, error = "NgĂ y khĂ´ng há»£p lá»‡." }); continue; }
                    if (dt.Date > DateTime.Today) { changes.Add(new { f.Id, error = "NgĂ y láº­p HÄ khĂ´ng Ä‘Æ°á»£c á»Ÿ tÆ°Æ¡ng lai." }); continue; }
                    newDate = dt.Date;
                }
                var newFlag = d.CtmCareFlag;
                if (!string.IsNullOrWhiteSpace(f.CtmCareFlag))
                {
                    var fl = f.CtmCareFlag.Trim();
                    if (fl != "0" && fl != "1") { changes.Add(new { f.Id, error = "Cá» kiá»ƒm chá»©ng pháº£i lĂ  0 hoáº·c 1." }); continue; }
                    newFlag = fl;
                }
                if (newDate == d.DealDate && newFlag == d.CtmCareFlag) continue;
                changes.Add(new { d.Id, d.DealNo, oldDate = d.DealDate.ToString("yyyy-MM-dd"), newDate = newDate.ToString("yyyy-MM-dd"), oldFlag = d.CtmCareFlag, newFlag });
                d.DealDate = newDate; d.CtmCareFlag = newFlag; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== Sá»­a biá»ƒn sá»‘ xe trong HÄ Ä‘áº¡i lĂ½ (EditDeal â€” port 1:1 FrmEditDeal_PlateNo, 2010.HTC/SalesDealer) =====
        app.MapGet("/api/editdeal/plateno", async (AppDbContext db, ITenantContext t, string? dealNo, string? vin) =>
        {
            var q = from d in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId)
                    join h in db.DealerDeals.Where(x => x.OrgId == t.OrgId) on d.DealId equals h.Id
                    select new { d.Id, h.DealNo, d.CarId, d.PlateNo };
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(x => x.DealNo.Contains(dealNo!));
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.CarId.Contains(vin!));
            var rows = await q.OrderBy(x => x.DealNo).Take(500).AsNoTracking().ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        app.MapPost("/api/editdeal/plateno", async (List<PlateNoFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                var pl = (f.PlateNo ?? "").Trim().ToUpperInvariant();
                if (pl == "") { changes.Add(new { f.Id, error = "Biá»ƒn sá»‘ trá»‘ng." }); continue; }
                var d = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (d is null) { changes.Add(new { f.Id, error = "KhĂ´ng tĂ¬m tháº¥y xe trong HÄ." }); continue; }
                // Chá»‘ng trĂ¹ng biá»ƒn sá»‘ trong cĂ¹ng org (bá» chĂ­nh nĂ³).
                if (await db.DealerDealDetails.AnyAsync(x => x.OrgId == t.OrgId && x.Id != d.Id && x.PlateNo == pl))
                { changes.Add(new { f.Id, error = "Biá»ƒn sá»‘ Ä‘Ă£ gĂ¡n cho xe khĂ¡c: " + pl }); continue; }
                if (d.PlateNo == pl) continue;
                changes.Add(new { d.Id, d.CarId, oldPlate = d.PlateNo, newPlate = pl });
                d.PlateNo = pl; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== Sá»­a kiá»ƒu bĂ¡n láº» trong HÄ Ä‘áº¡i lĂ½ (EditDeal â€” port 1:1 FrmEditDeal_SalesType, 2010.HTC/SalesDealer) =====
        app.MapGet("/api/editdeal/salestype", async (AppDbContext db, ITenantContext t, string? dealNo, string? dealer) =>
        {
            var q = db.DealerDeals.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(x => x.DealNo.Contains(dealNo!) || (x.DealNoUser != null && x.DealNoUser.Contains(dealNo!)));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            var rows = await q.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.Id, x.DealNo, x.DealNoUser, x.DealerCode, x.SalesType }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        app.MapPost("/api/editdeal/salestype", async (List<SalesTypeFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                var st = (f.SalesType ?? "").Trim();
                if (st == "") { changes.Add(new { f.Id, error = "Kiá»ƒu bĂ¡n trá»‘ng." }); continue; }
                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (d is null) { changes.Add(new { f.Id, error = "KhĂ´ng tĂ¬m tháº¥y HÄ." }); continue; }
                if (d.SalesType == st) continue;
                changes.Add(new { d.Id, d.DealNo, oldType = d.SalesType, newType = st });
                d.SalesType = st; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== CĂ´ng cá»¥ sá»­a HÄ VAT xuáº¥t khĂ¡ch (Support â€” port 1:1 FrmSearchForCusInvoice_Update/FrmSupportCusInvoice_Update, 2010.HTC) =====
        app.MapGet("/api/support/cus-invoice", async (AppDbContext db, ITenantContext t, string? dealNo, string? vin) =>
        {
            var q = from d in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId)
                    join h in db.DealerDeals.Where(x => x.OrgId == t.OrgId) on d.DealId equals h.Id
                    select new { d.Id, h.DealNo, d.CarId, d.CusInvoiceNo, d.CusInvoiceDate };
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(x => x.DealNo.Contains(dealNo!));
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.CarId.Contains(vin!));
            var rows = await q.OrderBy(x => x.DealNo).Take(500)
                .Select(x => new { x.Id, x.DealNo, x.CarId, x.CusInvoiceNo, cusInvoiceDate = x.CusInvoiceDate.HasValue ? x.CusInvoiceDate.Value.ToString("yyyy-MM-dd") : "" }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        app.MapPost("/api/support/cus-invoice", async (List<CusInvoiceFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                var d = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (d is null) { changes.Add(new { f.Id, error = "KhĂ´ng tĂ¬m tháº¥y dĂ²ng." }); continue; }
                DateTime? newDate = d.CusInvoiceDate;
                if (!string.IsNullOrWhiteSpace(f.CusInvoiceDate))
                {
                    if (!DateTime.TryParse(f.CusInvoiceDate, out var dt)) { changes.Add(new { f.Id, error = "NgĂ y HÄ khĂ´ng há»£p lá»‡." }); continue; }
                    newDate = dt.Date;
                }
                var newNo = string.IsNullOrWhiteSpace(f.CusInvoiceNo) ? d.CusInvoiceNo : f.CusInvoiceNo.Trim();
                if (newNo == d.CusInvoiceNo && newDate == d.CusInvoiceDate) continue;
                changes.Add(new { d.Id, d.CarId, oldNo = d.CusInvoiceNo, newNo });
                d.CusInvoiceNo = newNo; d.CusInvoiceDate = newDate; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== CĂ´ng cá»¥ sá»­a mĂ£ ngĂ¢n hĂ ng trĂªn HÄ Ä‘áº¡i lĂ½ (Support â€” port 1:1 FrmSearchForDLS_Deal_UpdateBankCode/FrmSupportDLS_Deal_UpdateBankCode, 2010.HTC) =====
        app.MapGet("/api/support/deal-bankcode", async (AppDbContext db, ITenantContext t, string? dealNo, string? dealer) =>
        {
            var q = db.DealerDeals.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(x => x.DealNo.Contains(dealNo!) || (x.DealNoUser != null && x.DealNoUser.Contains(dealNo!)));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            var rows = await q.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.Id, x.DealNo, x.DealNoUser, x.DealerCode, x.BankCode }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        app.MapPost("/api/support/deal-bankcode", async (List<DealBankFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                var bc = (f.BankCode ?? "").Trim();
                if (bc == "") { changes.Add(new { f.Id, error = "MĂ£ ngĂ¢n hĂ ng trá»‘ng." }); continue; }
                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (d is null) { changes.Add(new { f.Id, error = "KhĂ´ng tĂ¬m tháº¥y HÄ." }); continue; }
                if (d.BankCode == bc) continue;
                changes.Add(new { d.Id, d.DealNo, oldBank = d.BankCode, newBank = bc });
                d.BankCode = bc; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== CĂ´ng cá»¥ sá»­a phĂ²ng ban + loáº¡i NVBH (Support â€” port 1:1 FrmSearchForUpdateDepartmentAndSMType/FrmSupportUpdateDepartmentAndSMType, 2010.HTC) =====
        app.MapGet("/api/support/salesman-dept", async (AppDbContext db, ITenantContext t, string? q, string? dealer) =>
        {
            var query = db.SalesMen.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.SalesManCode.Contains(q!) || x.SalesManName.Contains(q!));
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(x => x.DealerCode == dealer);
            var rows = await query.OrderBy(x => x.SalesManCode).Take(500)
                .Select(x => new { x.Id, x.SalesManCode, x.SalesManName, x.DealerCode, x.DepartmentCode, x.SalesType }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        app.MapPost("/api/support/salesman-dept", async (List<SalesmanDeptFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                var s = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (s is null) { changes.Add(new { f.Id, error = "KhĂ´ng tĂ¬m tháº¥y NVBH." }); continue; }
                var dept = string.IsNullOrWhiteSpace(f.DepartmentCode) ? s.DepartmentCode : f.DepartmentCode.Trim();
                var type = string.IsNullOrWhiteSpace(f.SalesType) ? s.SalesType : f.SalesType.Trim();
                if (dept == s.DepartmentCode && type == s.SalesType) continue;
                changes.Add(new { s.Id, s.SalesManCode, oldDept = s.DepartmentCode, oldType = s.SalesType, newDept = dept, newType = type });
                s.DepartmentCode = dept; s.SalesType = type; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== CĂ´ng cá»¥ sá»­a ngĂ y giao xe thá»±c táº¿ (Support â€” port 1:1 FrmSearchForCarDeliveryDate_Update/FrmSupportCarDeliveryDate_Update, 2010.HTC) =====
        app.MapGet("/api/support/delivery-date", async (AppDbContext db, ITenantContext t, string? doNo, string? status) =>
        {
            var query = db.DeliveryOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(doNo)) query = query.Where(x => x.DoNo.Contains(doNo!));
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status);
            var rows = await query.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.Id, x.DoNo, x.Status, deliveredAt = x.DeliveredAt.HasValue ? x.DeliveredAt.Value.ToString("yyyy-MM-dd") : "" }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        app.MapPost("/api/support/delivery-date", async (List<DeliveryDateFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                if (!DateTime.TryParse(f.DeliveredAt, out var d)) { changes.Add(new { f.Id, error = "NgĂ y khĂ´ng há»£p lá»‡." }); continue; }
                if (d.Date > DateTime.Today) { changes.Add(new { f.Id, error = "NgĂ y giao khĂ´ng Ä‘Æ°á»£c á»Ÿ tÆ°Æ¡ng lai." }); continue; }
                var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (o is null) { changes.Add(new { f.Id, error = "KhĂ´ng tĂ¬m tháº¥y lá»‡nh giao." }); continue; }
                changes.Add(new { o.Id, o.DoNo, oldDate = o.DeliveredAt.HasValue ? o.DeliveredAt.Value.ToString("yyyy-MM-dd") : "", newDate = d.Date.ToString("yyyy-MM-dd") });
                o.DeliveredAt = d.Date; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== CĂ´ng cá»¥ sá»­a mĂ£ NVBH trĂªn HÄ Ä‘áº¡i lĂ½ (Support â€” port 1:1 FrmSearchForDlr_Contract_UpdateSMCode/FrmSupport_Dlr_Contract_UpdateSMCode, 2010.HTC) =====
        app.MapGet("/api/support/contract-smcode", async (AppDbContext db, ITenantContext t, string? contractNo, string? dealer) =>
        {
            var q = db.DlrContracts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(contractNo)) q = q.Where(x => x.DlrContractNo.Contains(contractNo!) || x.DlrContractNoUser.Contains(contractNo!));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            var rows = await q.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.Id, x.DlrContractNo, x.DlrContractNoUser, x.DealerCode, x.SalesManCode }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        app.MapPost("/api/support/contract-smcode", async (List<ContractSmFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                var sm = (f.NewSmCode ?? "").Trim();
                if (sm == "") { changes.Add(new { f.Id, error = "MĂ£ NVBH trá»‘ng." }); continue; }
                var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (c is null) { changes.Add(new { f.Id, error = "KhĂ´ng tĂ¬m tháº¥y HÄ." }); continue; }
                if (c.SalesManCode == sm) continue;
                changes.Add(new { c.Id, c.DlrContractNo, oldSm = c.SalesManCode, newSm = sm });
                c.SalesManCode = sm; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== CĂ´ng cá»¥ sá»­a tá»‰nh/huyá»‡n khĂ¡ch Ä‘áº¡i lĂ½ (Support â€” port 1:1 FrmSearchForUpdateProvinceAndDistrict/FrmSupport_BBGN_UpdateProvinceAndDistrict, 2010.HTC) =====
        app.MapGet("/api/support/customer-region", async (AppDbContext db, ITenantContext t, string? q, bool? onlyMissing) =>
        {
            var query = db.DealerCustomers.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.FullName.Contains(q!) || x.CustomerCode.Contains(q!));
            if (onlyMissing == true) query = query.Where(x => x.ProvinceCode == null || x.ProvinceCode == "" || x.DistrictCode == null || x.DistrictCode == "");
            var rows = await query.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.Id, cusId = x.CustomerCode, cusName = x.FullName, x.ProvinceCode, x.DistrictCode }).ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        app.MapPost("/api/support/customer-region", async (List<CustomerRegionFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                var c = await db.DealerCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (c is null) { changes.Add(new { f.Id, error = "KhĂ´ng tĂ¬m tháº¥y khĂ¡ch." }); continue; }
                var prov = string.IsNullOrWhiteSpace(f.ProvinceCode) ? c.ProvinceCode : f.ProvinceCode.Trim();
                var dist = string.IsNullOrWhiteSpace(f.DistrictCode) ? c.DistrictCode : f.DistrictCode.Trim();
                if (prov == c.ProvinceCode && dist == c.DistrictCode) continue;
                changes.Add(new { c.Id, cusName = c.FullName, oldProvince = c.ProvinceCode, oldDistrict = c.DistrictCode, newProvince = prov, newDistrict = dist });
                c.ProvinceCode = prov; c.DistrictCode = dist; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        // ===== CĂ´ng cá»¥ sá»­a giĂ¡ HÄ Ä‘áº¡i lĂ½ (Support â€” port 1:1 FrmSearchForUpdatePrice/FrmSupportUpdatePrice, 2010.HTC) =====
        // Tra chi tiáº¿t xe trong HÄ Ä‘áº¡i lĂ½ theo sá»‘ HÄ / VIN Ä‘á»ƒ sá»­a giĂ¡ (giĂ¡ sau VAT).
        app.MapGet("/api/support/deal-prices", async (AppDbContext db, ITenantContext t, string? dealNo, string? vin) =>
        {
            var q = from d in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId)
                    join h in db.DealerDeals.Where(x => x.OrgId == t.OrgId) on d.DealId equals h.Id
                    select new { d.Id, h.DealNo, h.DealerCode, d.CarId, d.PriceAFVAT };
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(x => x.DealNo.Contains(dealNo!));
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.CarId.Contains(vin!));
            var rows = await q.OrderBy(x => x.DealNo).ThenBy(x => x.CarId).Take(500).AsNoTracking().ToListAsync();
            return Results.Ok(new { count = rows.Count, rows });
        }).RequireAuthorization();


        // Sá»­a giĂ¡ hĂ ng loáº¡t theo id dĂ²ng chi tiáº¿t. Tráº£ sá»‘ dĂ²ng Ä‘Ă£ sá»­a + log giĂ¡ cÅ©â†’má»›i.
        app.MapPost("/api/support/deal-prices", async (List<DealPriceFixDto> fixes, AppDbContext db, ITenantContext t) =>
        {
            if (fixes is null || fixes.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng nĂ o." });
            int updated = 0; var changes = new List<object>();
            foreach (var f in fixes)
            {
                if (f.NewPrice < 0) { changes.Add(new { f.Id, error = "GiĂ¡ Ă¢m." }); continue; }
                var d = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == f.Id);
                if (d is null) { changes.Add(new { f.Id, error = "KhĂ´ng tĂ¬m tháº¥y dĂ²ng." }); continue; }
                if (d.PriceAFVAT == f.NewPrice) continue;
                changes.Add(new { d.Id, d.CarId, oldPrice = d.PriceAFVAT, newPrice = f.NewPrice });
                d.PriceAFVAT = f.NewPrice; updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = fixes.Count, updated, changes });
        }).RequireAuthorization();


        app.MapGet("/api/dealerdeals", async (AppDbContext db, ITenantContext t, string? dealer, string? salesType, string? buyer) =>
        {
            var q = db.DealerDeals.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(d => d.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(salesType)) q = q.Where(d => d.SalesType == salesType);
            if (!string.IsNullOrWhiteSpace(buyer)) q = q.Where(d => d.CustomerCodeBuyer == buyer);
            var items = await q.OrderByDescending(d => d.Id).Take(500).Select(d => new
            {
                d.DealNo, d.DealNoUser, d.DealerCode, d.CustomerCodeBuyer, d.SalesType, d.FlagPDI, d.DealDate,
                // #1458 Â§12: nguá»“n `DealerSalesDealGet_ICIC_New20230613` (LIVE, BizHTC.DealerSales.cs:10288) header
                //   SELECT lĂ  `dlsd.*` â€” TOĂ€N Bá»˜ cá»™t DLS_Deal á»Ÿ ngay danh sĂ¡ch chĂ­nh, KHĂ”NG chá»‰ á»Ÿ mĂ n chi tiáº¿t
                //   (Ä‘Ă£ cĂ³ sáºµn á»Ÿ /api/dealerdeals/{no}/cars, xem #1364). Danh sĂ¡ch trÆ°á»›c Ä‘Ă¢y chá»‰ tráº£ 7 cá»™t.
                d.CustomerCodeDriver, d.CustomerCodeHolder, d.DlrContractNo, d.BankCode, d.CtmCareFlag,
                d.FlagInitDeal, d.CtmCareUpdDate, d.CtmCareUpdBy, d.CtmCareRemark, d.ReasonNotPDI,
                d.DealerCodeBuyer, d.SalesManCode,
                d.CreatedDate, d.CreatedBy, d.LogLUDateTime, d.LogLUBy,   // #Round 128 Â§12
                cars = db.DealerDealDetails.Count(c => c.OrgId == t.OrgId && c.DealId == d.Id),
                total = db.DealerDealDetails.Where(c => c.OrgId == t.OrgId && c.DealId == d.Id).Sum(c => (decimal?)c.PriceAFVAT) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealerdeals", async (DealerDealDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "CommonAppData_InvalidDealerCode" });
            if (string.IsNullOrWhiteSpace(dto.CustomerCodeBuyer)) return Results.BadRequest(new { error = "DealerSalesDealCreate_CustomerNotFound" });
            if (string.IsNullOrWhiteSpace(dto.SalesType)) return Results.BadRequest(new { error = "DealerSalesDealCreate_InvalidSalesType" });
            if (dto.DealNoUser is not null && dto.DealNoUser.Trim().Length < 1) return Results.BadRequest(new { error = "DealerSalesDealCreate_InvalidDealNoUser" });
            var buyer = await db.DealerCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CustomerCode == dto.CustomerCodeBuyer.Trim().ToUpperInvariant());
            if (buyer is null) return Results.BadRequest(new { error = "DealerSalesDealCreate_CustomerNotFound" });
            if (!string.IsNullOrWhiteSpace(buyer.DealerCode) && !string.IsNullOrWhiteSpace(dto.DealerCode) && !buyer.DealerCode.Equals(dto.DealerCode.Trim(), StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "DealerSalesDealCreate_CustomerBelongToAnotherDealer" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.CarId)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "DealerSalesDealCreate_TableDetailBeBlank" });
            var dupe = cars.GroupBy(c => c.CarId.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "DealerSalesDealCreate_DuplicateKeyDetail", key = dupe.Key });
            var flagPdi = dto.FlagPDI == "0" ? "0" : "1";
            if (flagPdi == "0" && string.IsNullOrWhiteSpace(dto.ReasonNotPDI)) return Results.BadRequest(new { error = "DealerSalesDealCreate_ReasonNotPDIRequired" });
            var whoDeal = user.Identity?.Name ?? "system";
            var nowDeal = DateTime.Now;
            var no = "DL" + nowDeal.ToString("yyMMddHHmmss");
            var d = new DealerDeal
            {
                OrgId = t.OrgId, DealNo = no, DealNoUser = dto.DealNoUser, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(),
                CustomerCodeBuyer = dto.CustomerCodeBuyer.Trim().ToUpperInvariant(), CustomerCodeDriver = dto.CustomerCodeDriver, CustomerCodeHolder = dto.CustomerCodeHolder,
                DlrContractNo = dto.DlrContractNo, SalesType = dto.SalesType.Trim(), FlagPDI = flagPdi, ReasonNotPDI = dto.ReasonNotPDI,
                BankCode = dto.BankCode, BankName = dto.BankName, PmtType = dto.PmtType, FlagInitDeal = "0",
                CreatedBy = whoDeal, CreatedDate = dto.CreatedDate ?? nowDeal, LogLUDateTime = nowDeal, LogLUBy = whoDeal
            };
            db.DealerDeals.Add(d); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.DealerDealDetails.Add(new DealerDealDetail
                {
                    OrgId = t.OrgId, DealId = d.Id, CarId = c.CarId.Trim().ToUpperInvariant(),
                    CusInvoiceNo = c.CusInvoiceNo, CusInvoiceDate = c.CusInvoiceDate, PriceAFVAT = c.PriceAFVAT,
                    CreatedDate = c.CreatedDate ?? nowDeal, CreatedBy = c.CreatedBy ?? whoDeal,   // #Round 128 Â§12
                    LogLUDateTime = c.LogLUDateTime ?? nowDeal,
                    LogLUBy = c.LogLUBy ?? whoDeal,
                    OS_HDDT_InvoiceLink = c.OS_HDDT_InvoiceLink,
                    OS_HDDT_InvoiceCode = c.OS_HDDT_InvoiceCode
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { d.DealNo, d.CustomerCodeBuyer, cars = cars.Count, d.BankName, d.PmtType, d.CreatedDate, d.CreatedBy, d.LogLUDateTime, d.LogLUBy });
        }).RequireAuthorization();


        app.MapGet("/api/dealerdeals/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DealerSalesDealNotFound", no });
            var cars = await db.DealerDealDetails.Where(c => c.OrgId == t.OrgId && c.DealId == d.Id)
                // #1462 Â§12: cĂ¹ng route #1459 nhÆ°ng á»Ÿ Táº¦NG DĂ’NG XE â€” entity DealerDealDetail cĂ²n Price/DeliveryDate/
                //   WarrantyExpiresDate mĂ  máº£ng cars cá»§a mĂ n chi tiáº¿t chÆ°a tá»«ng chiáº¿u.
                .Select(c => new { c.CarId, c.CusInvoiceNo, c.CusInvoiceDate, c.PriceAFVAT, c.PlateNo, c.Price, c.DeliveryDate, c.WarrantyExpiresDate, c.DeliveryStatus, c.ConfirmDate, c.ConfirmBy, c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy, c.OS_HDDT_InvoiceLink, c.OS_HDDT_InvoiceCode }).ToListAsync();
            return Results.Ok(new { d.DealNo, d.DealNoUser, d.DealerCode, d.DealDate, d.CustomerCodeBuyer, d.CustomerCodeDriver, d.CustomerCodeHolder, d.SalesType, d.FlagPDI, d.CtmCareFlag, count = cars.Count, cars, total = cars.Sum(x => x.PriceAFVAT),
                // #1459 Â§12: cĂ¹ng gap #1458 â€” nguá»“n `dlsd.*` cĂ²n 9 cá»™t ná»¯a mĂ  mĂ n CHI TIáº¾T (Ä‘Ă¡ng láº½ Ä‘á»§ nháº¥t) cÅ©ng thiáº¿u.
                d.DlrContractNo, d.BankCode, d.BankName, d.PmtType, d.FlagInitDeal, d.CtmCareUpdDate, d.CtmCareUpdBy, d.CtmCareRemark,
                d.ReasonNotPDI, d.DealerCodeBuyer, d.SalesManCode,
                d.CreatedDate, d.CreatedBy, d.LogLUDateTime, d.LogLUBy });   // #1364 & #Round 128 Â§12
        }).RequireAuthorization();


        app.MapPost("/api/dealerdeals/{no}/delete", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DealerSalesDealNotFound", dealNo = no });
            var dtls = await db.DealerDealDetails.Where(c => c.OrgId == t.OrgId && c.DealId == d.Id).ToListAsync();
            if (dtls.Any(c => c.DeliveryStatus == "A" || c.DeliveryStatus == "F"))
                return Results.BadRequest(new { error = "DealerSalesDealDelete_CarDeliveried" });
            db.DealerDealDetails.RemoveRange(dtls);
            db.DealerDeals.Remove(d);
            await db.SaveChangesAsync();
            return Results.Ok(new { dealNo = no, deleted = true });
        }).RequireAuthorization();


        // Sá»­a hĂ ng loáº¡t KH mua/lĂ¡i/Ä‘á»©ng tĂªn trĂªn cĂ¡c GD bĂ¡n láº» Ä‘Ă£ láº­p (port 1:1 FrmEditDeal_KHGD, 2010.HTC/SalesDealer)
        // Re-verify: guard CHUNG RBAC+FlagInitDeal (Biz.HTC.WH.My.cs, cĂ¹ng cá»¥m #5301/#5364) + má»—i mĂ£ KH gá»­i lĂªn
        // pháº£i tá»“n táº¡i trong DLS_DealerCustomer (DealerCustomer) â€” cáº£ 3 field Ä‘á»u thiáº¿u guard trÆ°á»›c Ä‘Ă¢y.
        app.MapPost("/api/dealerdeals/edit-khgd", async (EditDealKhgdDto dto, AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chá»‰ ngÆ°á»i dĂ¹ng HTC trá»±c tiáº¿p (FlagDirect='1') Ä‘Æ°á»£c sá»­a thĂ´ng tin giao dá»‹ch." });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealNo)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u Ä‘Æ°á»£c thay Ä‘á»•i" });

            var custCodes = rows.SelectMany(r => new[] { r.CustomerCodeBuyer, r.CustomerCodeHolder, r.CustomerCodeDriver })
                .Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!.Trim()).ToHashSet();
            var validCusts = (await db.DealerCustomers.Where(x => x.OrgId == t.OrgId && custCodes.Contains(x.CustomerCode)).Select(x => x.CustomerCode).ToListAsync()).ToHashSet();
            var invalidCust = custCodes.Except(validCusts).ToList();
            if (invalidCust.Count > 0) return Results.BadRequest(new { error = $"KhĂ¡ch hĂ ng khĂ´ng tá»“n táº¡i: {string.Join(", ", invalidCust.Take(10))}." });

            int updated = 0; var notFound = new List<string>(); var locked = new List<string>();
            foreach (var r in rows)
            {
                var no = r.DealNo!.Trim();
                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
                if (d is null) { notFound.Add(no); continue; }
                if (DealLocked(d)) { locked.Add(no); continue; }
                if (r.CustomerCodeBuyer is not null) d.CustomerCodeBuyer = r.CustomerCodeBuyer;
                d.CustomerCodeHolder = r.CustomerCodeHolder;
                d.CustomerCodeDriver = r.CustomerCodeDriver;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20), locked = locked.Distinct().Take(20) });
        }).RequireAuthorization();


        // Sá»­a kiá»ƒu bĂ¡n láº» hĂ ng loáº¡t (port 1:1 FrmEditDeal_SalesType/DealerSalesDealUpdateSalesTypeMulti gá»‘c)
        // Re-verify: guard CHUNG RBAC+FlagInitDeal + mySalesType_CheckSalesType (SalesType má»›i pháº£i tá»“n táº¡i+Active
        // trong Mst_DealerSalesType) â€” Ä‘á»u thiáº¿u trÆ°á»›c Ä‘Ă¢y.
        app.MapPost("/api/dealerdeals/edit-salestype", async (EditDealSalesTypeDto dto, AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chá»‰ ngÆ°á»i dĂ¹ng HTC trá»±c tiáº¿p (FlagDirect='1') Ä‘Æ°á»£c sá»­a thĂ´ng tin giao dá»‹ch." });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealNo) && !string.IsNullOrWhiteSpace(r.SalesType)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u Ä‘Æ°á»£c thay Ä‘á»•i" });

            var types = rows.Select(r => r.SalesType!.Trim().ToUpperInvariant()).ToHashSet();
            var validTypes = (await db.MstDealerSalesTypes.Where(x => x.OrgId == t.OrgId && types.Contains(x.SalesType) && x.FlagActive == "1").Select(x => x.SalesType).ToListAsync()).ToHashSet();
            var invalidTypes = types.Except(validTypes).ToList();
            if (invalidTypes.Count > 0) return Results.BadRequest(new { error = $"Kiá»ƒu bĂ¡n khĂ´ng tá»“n táº¡i hoáº·c ngá»«ng hoáº¡t Ä‘á»™ng: {string.Join(", ", invalidTypes)}." });

            int updated = 0; var notFound = new List<string>(); var locked = new List<string>();
            foreach (var r in rows)
            {
                var no = r.DealNo!.Trim();
                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
                if (d is null) { notFound.Add(no); continue; }
                if (DealLocked(d)) { locked.Add(no); continue; }
                d.SalesType = r.SalesType!.Trim().ToUpperInvariant();
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20), locked = locked.Distinct().Take(20) });
        }).RequireAuthorization();


        // ===== đŸ”´ #196 DUYá»†T KIá»‚M CHá»¨NG BĂN Láºº â€” `OSHCC_DLS_Deal_UpdCtmCareFlagX_New20260805` =====
        // Nguá»“n: `TERP.BizHTC/HCC/BizHTC.HCC.cs` â€” hĂ m má»›i á»Ÿ **3654**, call-site Ä‘Ă£ repoint (3398).
        //
        // đŸ”´ BÆ¯á»C 3B â€” HĂ€M NĂ€Y **CHá»ˆ CĂ“ TRĂN MĂY 150**:
        //   So Ä‘Ăºng cáº·p `.Release.2025` â†” `.Release.2025` (Ä‘Ăºng luáº­t `C0-ducentesimusoctogesimustertius`):
        //   laptop `HCC/BizHTC.HCC.cs` 3651 dĂ²ng Â· mĂ¡y 150 **3982 dĂ²ng (+331)**; báº£n 150 cĂ³ thĂªm nguyĂªn hĂ m
        //   `..._New20260805` ("NĂ¢ng cáº¥p Call sang Membership táº¡o há»™i viĂªn khi Duyá»‡t kiá»ƒm chá»©ng bĂ¡n láº»", 2026-08-05)
        //   vĂ  Äá»”I call-site sang gá»i nĂ³. Báº£n laptop váº«n gá»i `OSHCC_DLS_Deal_UpdCtmCareFlagX` cÅ©.
        //   `BizHTC.Common.cs` trĂªn 150 cÅ©ng cĂ³ thĂªm 8 biáº¿n cáº¥u hĂ¬nh `_strUrlAPI_Loyalty*` phá»¥c vá»¥ Ä‘Ăºng hĂ m nĂ y.
        //   â‡’ canonical cho cá»¥m HCC = **mĂ¡y 150**. (NgÆ°á»£c vá»›i #195, nÆ¡i canonical lĂ  laptop â€” má»—i FILE má»™t chiá»u.)
        //
        // SĂU GUARD cá»§a nguá»“n, Ä‘Ăºng thá»© tá»±:
        //  1. Deal pháº£i Tá»’N Táº I (`myDealerSales_CheckDeal(..., Flag.Yes, "")`).
        //  2. `CtmCareFlag` Ä‘ang `Flag.Active` â‡’ lá»—i `..._InvalidCtmCareFlag` (Ä‘Ă£ kiá»ƒm chá»©ng rá»“i, khĂ´ng lĂ m láº¡i).
        //  3. `DealerCodeBuyer` CĂ“ giĂ¡ trá»‹ â‡’ lá»—i `..._CannotUpdateDealWithAnotherDealer` (bĂ¡n sang Ä‘áº¡i lĂ½ khĂ¡c).
        //  4. `DLS_DealDetail` pháº£i cĂ³ Ă­t nháº¥t 1 dĂ²ng â‡’ `..._TableDetailNotBlank`.
        //  5. Tá»ªNG dĂ²ng chi tiáº¿t: `CusInvoiceNo` â‰  rá»—ng Â· `CusInvoiceDate` â‰  null Â· `PlateNo` â‰  rá»—ng
        //     (ba mĂ£ lá»—i riĂªng: `..._CusInvoiceNoNotNull` / `..._CusInvoiceDateNotNull` / `..._PlateNoNotNull`).
        //  6. `DLS_DealAttachFile` pháº£i cĂ³ Ă­t nháº¥t 1 dĂ²ng **`DlsFileType = 'BILL'`** â€” nguá»“n ghi chĂº tháº³ng:
        //     *"Pháº£i cĂ³ áº£nh hĂ³a Ä‘Æ¡n má»›i Ä‘Æ°á»£c kiá»ƒm chá»©ng 20180313"* â‡’ `..._TableAttachNotBlank`.
        // GHI: `CtmCareFlag = "1"`, `CtmCareUpdDate`, `CtmCareUpdBy`, `CtmCareRemark` (ghi `_dbMain` vĂ  `_dbWH`).
        //
        // â ï¸ Ná»¢ (khĂ´ng bá»‹a): sau khi ghi, nguá»“n dá»±ng má»™t cĂ¢u SQL gá»™p 6 báº£ng
        //   (`DLS_Deal` Ă— `DLS_DealerCustomer` Ă— `Dls_DealDetail` Ă— `Car_Car` Ă— `Mst_CarModel`) rá»“i **gá»i API Loyalty**
        //   `Crd_Member_AddAndApprByDMS` Ä‘á»ƒ táº¡o + duyá»‡t há»™i viĂªn. MiniHTC chÆ°a cĂ³ táº§ng gá»i API ngoĂ i â‡’ endpoint nĂ y
        //   TRáº¢ Vá»€ sáºµn `loyaltyPayload` Ä‘Ăºng cĂ¡c trÆ°á»ng nguá»“n map (ká»ƒ cáº£ **Ä‘áº£o giá»›i tĂ­nh**: nguá»“n `Gender='0'` (Nam)
        //   â‡’ gá»­i `MemberGender='1'`) Ä‘á»ƒ táº§ng tĂ­ch há»£p dĂ¹ng, vĂ  ghi ná»£ pháº§n gá»i HTTP tháº­t.
        app.MapPost("/api/dealerdeals/{no}/verify-ctmcare", async (string no, VerifyCtmCareDto dto,
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            if (d is null) return Results.NotFound(new { no });                                  // guard 1

            if ((d.CtmCareFlag ?? "") == "1")                                                    // guard 2
                return Results.BadRequest(new { error = "Há»£p Ä‘á»“ng Ä‘Ă£ Ä‘Æ°á»£c kiá»ƒm chá»©ng rá»“i.", dealNo = no });

            if (!string.IsNullOrWhiteSpace(d.DealerCodeBuyer))                                   // guard 3
                return Results.BadRequest(new { error = "Há»£p Ä‘á»“ng bĂ¡n cho Ä‘áº¡i lĂ½ khĂ¡c â€” khĂ´ng kiá»ƒm chá»©ng Ä‘Æ°á»£c.", dealerCodeBuyer = d.DealerCodeBuyer });

            var lines = await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.DealId == d.Id).ToListAsync();
            if (lines.Count == 0)                                                                // guard 4
                return Results.BadRequest(new { error = "Há»£p Ä‘á»“ng chÆ°a cĂ³ dĂ²ng chi tiáº¿t." });

            foreach (var l in lines)                                                             // guard 5
            {
                if (string.IsNullOrWhiteSpace(l.CusInvoiceNo))
                    return Results.BadRequest(new { error = "ChÆ°a cĂ³ sá»‘ hoĂ¡ Ä‘Æ¡n khĂ¡ch hĂ ng.", carId = l.CarId });
                if (l.CusInvoiceDate is null)
                    return Results.BadRequest(new { error = "ChÆ°a cĂ³ ngĂ y hoĂ¡ Ä‘Æ¡n khĂ¡ch hĂ ng.", carId = l.CarId });
                if (string.IsNullOrWhiteSpace(l.PlateNo))
                    return Results.BadRequest(new { error = "ChÆ°a cĂ³ biá»ƒn sá»‘ xe.", carId = l.CarId });
            }

            // guard 6 â€” pháº£i cĂ³ áº£nh hoĂ¡ Ä‘Æ¡n ("BILL") má»›i Ä‘Æ°á»£c kiá»ƒm chá»©ng.
            var hasBill = await db.DlsDealAttachFiles
                .AnyAsync(x => x.OrgId == t.OrgId && x.DealNo == no && x.DlsFileType == "BILL");
            if (!hasBill)
                return Results.BadRequest(new { error = "ChÆ°a Ä‘Ă­nh kĂ¨m áº£nh hoĂ¡ Ä‘Æ¡n (DlsFileType = 'BILL') â€” khĂ´ng kiá»ƒm chá»©ng Ä‘Æ°á»£c." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            d.CtmCareFlag = "1";
            d.CtmCareUpdDate = now; d.CtmCareUpdBy = who;
            d.CtmCareRemark = (dto.Remark ?? "").Trim();
            await db.SaveChangesAsync();

            // Dá»¯ liá»‡u há»™i viĂªn Ä‘Ăºng phĂ©p map cá»§a nguá»“n â€” CHÆ¯A gá»i API (ghi ná»£ táº§ng tĂ­ch há»£p Loyalty).
            //
            // đŸ”´ #273 Äá»I CHIáº¾U Láº I Tá»ªNG TRÆ¯á»œNG vá»›i `objCrd_Member` cá»§a nguá»“n (`BizHTC.HCC.cs:3895-3915` â€”
            //   Ä‘á»c Ä‘Æ°á»£c nhá» cĂ¡ch so 2 mĂ¡y xĂ¡c láº­p á»Ÿ #269-#272). Nguá»“n gĂ¡n **20 trÆ°á»ng**, port cÅ© má»›i cĂ³ 16
            //   â‡’ **THIáº¾U 6**: `VIN` Â· `ModelCode` Â· `ModelName` Â· `WarrantyExpiryDate` Â· `MemberActiveDate` Â·
            //   `RegistrationDate`.
            //
            // đŸ”´ `RegistrationDate` vĂ  `MemberActiveDate` Láº¤Y CĂ™NG Má»˜T Cá»˜T `ddd.DeliveryDate` â€” nguá»“n select nĂ³
            //   HAI Láº¦N vá»›i hai alias (`:3864-3865`). KhĂ´ng pháº£i chĂ©p nháº§m: há»™i viĂªn **Ä‘Äƒng kĂ½ vĂ  cĂ³ hiá»‡u lá»±c**
            //   cĂ¹ng thá»i Ä‘iá»ƒm giao xe. Thiáº¿u má»™t trong hai thĂ¬ bĂªn Loyalty máº¥t má»‘c tĂ­nh ká»³.
            // â ï¸ Nguá»“n join `Car_Car cc on ddd.CarId = cc.CarId` rá»“i láº¥y `cc.VIN`/`cc.ModelCode` â‡’ á»Ÿ nguá»“n
            //   `CarId` **KHĂC** VIN. MiniHTC lÆ°u VIN ngay trong `DealerDealDetail.CarId` nĂªn phĂ©p join co láº¡i
            //   thĂ nh tra `CarVinMaster` theo VIN; tra khĂ´ng ra thĂ¬ Ä‘á»ƒ `vin = CarId`, `modelCode/modelName = null`
            //   â€” **KHĂ”NG bá»‹a giĂ¡ trá»‹**.
            // â ï¸ `carId` khĂ´ng cĂ³ trong payload nguá»“n (nguá»“n chá»‰ dĂ¹ng nĂ³ Ä‘á»ƒ join) â€” giá»¯ láº¡i, Ä‘Ă¡nh dáº¥u lĂ  trÆ°á»ng THĂM.
            var cust = await db.DealerCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CustomerCode == d.CustomerCodeBuyer);

            var carIds = lines.Select(x => x.CarId).Distinct().ToList();
            var vinRows = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && carIds.Contains(v.VIN)).ToListAsync();
            var vinMap = vinRows.GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First());
            var modelCodes = vinRows.Where(v => v.ModelCode != null).Select(v => v.ModelCode!).Distinct().ToList();
            var modelRows = await db.CarModelStds.Where(m => m.OrgId == t.OrgId && modelCodes.Contains(m.ModelCode)).ToListAsync();
            var modelMap = modelRows.GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);

            var loyaltyPayload = lines.Select(l =>
            {
                var cv = vinMap.TryGetValue(l.CarId, out var v) ? v : null;
                var mCode = cv?.ModelCode;
                return new
                {
                    dealNo = d.DealNo,
                    customerCode = d.CustomerCodeBuyer,
                    memberName = cust?.FullName,
                    phoneNo = cust?.PhoneNo,
                    memberGender = (cust?.Gender ?? "") == "0" ? "1" : "0",   // đŸ”´ nguá»“n Äáº¢O cá» giá»›i tĂ­nh, giá»¯ nguyĂªn
                    dateOfBirth = cust?.DateOfBirth,
                    provinceCode = cust?.ProvinceCode,
                    districtCode = cust?.DistrictCode,
                    memAddress = cust?.Address,
                    idCardNo = cust?.IDCardNo,
                    carId = l.CarId,                                          // trÆ°á»ng THĂM cá»§a port, nguá»“n khĂ´ng gá»­i
                    carNo = l.PlateNo,
                    vin = cv?.VIN ?? l.CarId,                                 // #273 cc.VIN
                    tradeMarkCode = "HYUNDAI",                                // nguá»“n ghi Cá»¨NG
                    modelCode = mCode,                                        // #273 cc.ModelCode
                    modelName = mCode != null && modelMap.TryGetValue(mCode, out var mn) ? mn : null, // #273 mcm.ModelName
                    dlCodeRegis = d.DealerCode,
                    warrantyExpiryDate = l.WarrantyExpiresDate,               // #273 ddd.WarrantyExpiresDate
                    memberActiveDate = l.DeliveryDate,                        // #273 ddd.DeliveryDate (alias 1)
                    registrationDate = l.DeliveryDate,                        // #273 ddd.DeliveryDate (alias 2 â€” CĂ™NG cá»™t)
                    invoiceDate = l.CusInvoiceDate,
                };
            }).ToList();

            return Results.Ok(new { d.DealNo, ctmCareFlag = d.CtmCareFlag, d.CtmCareUpdDate, d.CtmCareUpdBy, d.CtmCareRemark,
                detailRows = lines.Count, loyaltyPayload,
                note = "ChÆ°a gá»i API Loyalty Crd_Member_AddAndApprByDMS â€” MiniHTC chÆ°a cĂ³ táº§ng gá»i API ngoĂ i (ná»£)." });
        }).RequireAuthorization();


        // Sá»­a cá» kiá»ƒm chá»©ng CSKH hĂ ng loáº¡t (port 1:1 FrmEditDeal_KiemChung/DealerSalesDealUpdateCtmCareInfoMulti gá»‘c)
        app.MapPost("/api/dealerdeals/edit-ctmcare", async (EditDealCtmCareDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealNo)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u Ä‘Æ°á»£c thay Ä‘á»•i" });
            int updated = 0; var notFound = new List<string>();
            foreach (var r in rows)
            {
                var no = r.DealNo!.Trim();
                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
                if (d is null) { notFound.Add(no); continue; }
                d.CtmCareFlag = r.CtmCareFlag;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // Sá»­a biá»ƒn sá»‘ xe hĂ ng loáº¡t (port 1:1 FrmEditDeal_PlateNo/DealerSalesDealUpdatePlateNoMulti gá»‘c) â€” khĂ³a theo (DealNo, CarId)
        // Re-verify: guard CHUNG RBAC+FlagInitDeal + myCar_CheckCar (xe pháº£i tá»“n táº¡i+Active) â€” Ä‘á»u thiáº¿u trÆ°á»›c Ä‘Ă¢y.
        app.MapPost("/api/dealerdeals/edit-platenumber", async (EditDealPlateNoDto dto, AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chá»‰ ngÆ°á»i dĂ¹ng HTC trá»±c tiáº¿p (FlagDirect='1') Ä‘Æ°á»£c sá»­a thĂ´ng tin giao dá»‹ch." });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealNo) && !string.IsNullOrWhiteSpace(r.CarId)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u Ä‘Æ°á»£c thay Ä‘á»•i" });

            var carIds = rows.Select(r => r.CarId!.Trim()).ToHashSet();
            var cars = (await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId!)).ToListAsync())
                .ToDictionary(x => x.CarId!);
            var invalidCars = carIds.Where(c => !cars.TryGetValue(c, out var car) || car.FlagActive == "0").ToList();
            if (invalidCars.Count > 0) return Results.BadRequest(new { error = $"Xe khĂ´ng tá»“n táº¡i hoáº·c ngá»«ng hoáº¡t Ä‘á»™ng: {string.Join(", ", invalidCars.Take(10))}." });

            int updated = 0; var notFound = new List<string>(); var locked = new List<string>();
            foreach (var r in rows)
            {
                var no = r.DealNo!.Trim(); var carId = r.CarId!.Trim();
                var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
                if (d is null) { notFound.Add(no); continue; }
                if (DealLocked(d)) { locked.Add(no); continue; }
                var line = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealId == d.Id && x.CarId == carId);
                if (line is null) { notFound.Add($"{no}/{carId}"); continue; }
                line.PlateNo = r.PlateNo;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20), locked = locked.Distinct().Take(20) });
        }).RequireAuthorization();


        // ===== #B08 TĂŒM XE Äá»‚ BĂN CHO Äáº I LĂ (port 1:1 FrmSearchCarForDealer, 2010.HTC/SalesDealer) =====
        // Trace twin LIVE (Ä‘á»c WS TRÆ¯á»C): `btnQuery_Click` (:150) â†’ `DealerService.SearchCarToSellToDealer`
        //   (`DealerService.cs:1600`) â†’ WS `DealerSalesDealGet_Car` (`WSHTC.asmx.cs:25421`)
        //   â†’ **`_biz.DealerSalesDealGet_Car_New20181115`** (`BizHTC.DealerSales.cs:3326`).
        // âœ… grep `ws.` / `WSNM` trá»n thĂ¢n hĂ m â‡’ KHĂ”NG gá»i WS ngoĂ i (luáº­t C0-â€¦tertius).
        // đŸ”´ HAI BIáº¾N THá»‚ CĂ™NG Má»˜T WS, khĂ¡c **HĂŒNH Dáº NG Bá»˜ Lá»ŒC VIN** (luáº­t C0-â€¦quartus):
        //   Â· `SearchCarToSellToDealer`        â†’ `GenLikeCondition(vin)`     = Má»˜T giĂ¡ trá»‹, LIKE
        //   Â· `SearchCarToSellToDealer_ListVIN`â†’ `GenContainsCondition(vin)` = DANH SĂCH VIN, IN
        //   â‡’ endpoint nháº­n `vin` (má»™t, LIKE) **hoáº·c** `vins` (nhiá»u, khá»›p tuyá»‡t Ä‘á»‘i).

        // ===== #B10 TĂŒM XE Äá»‚ LĂ€M PDI (port 1:1 FrmSearchCarForPDI, 2010.HTC/SalesDealer) =====
        // Trace twin LIVE (Ä‘á»c WS TRÆ¯á»C): `DealerService.SearchCarToPDI` â†’ WS `SearchCarToPDI`
        //   (`WSHTC.asmx.cs:84668`) â†’ **`_biz.SearchCarToPDI`** (`BizHTC.DealerSales.cs:3679`).
        // đŸ”´ HĂŒNH Dáº NG Bá»˜ Lá»ŒC â€” bá»‘n Ă´, BA hĂ¬nh dáº¡ng khĂ¡c nhau (Ä‘á»c `Gen*Condition`, khĂ´ng Ä‘oĂ¡n theo tĂªn):
        //   Â· `dealerCodeBuyer` â†’ `GenEqualCondition2` â‡’ **"=" tuyá»‡t Ä‘á»‘i**
        //   Â· `modelCode`       â†’ `GenEqualCondition2` â‡’ **"=" tuyá»‡t Ä‘á»‘i**
        //   Â· `vin`             â†’ `GenLikeCondition`   â‡’ **LIKE %â€¦%**
        //   Â· `dlrContractNo`   â†’ `GenEqualCondition`  â‡’ **"=" tuyá»‡t Ä‘á»‘i**
        //   Â· `isInStock`       â†’ `GenEqualCondition2(Flag.Active)` gĂ¡n vĂ o `strDLSDDFlagCurrentConditionList`
        //     â‡’ láº¡i lĂ  **`DLS_DealDetail.FlagCurrent = '1'`**, KHĂ”NG pháº£i tá»“n kho (giá»‘ng báº«y á»Ÿ #B08).
        // đŸ”´ HAI NHĂNH SQL HOĂ€N TOĂ€N KHĂC NHAU tuá»³ `dlrContractNo` cĂ³ hay khĂ´ng (`:3749` vs `:3861`):
        //   Â· CĂ“ sá»‘ há»£p Ä‘á»“ng â†’ ná»‘i thĂªm `Dlr_ContractDtl` + `Dlr_Contract`, tráº£ `DlrContractNo`/`DDCFullName`/
        //     `DlvExpectedDate` THáº¬T, vĂ  **tá»± thĂªm guard `dc.DlrCtrStatus = TConst.Stage.Approved` ("A")**
        //     â€” guard nĂ y CHá»ˆ tá»“n táº¡i á»Ÿ nhĂ¡nh nĂ y (`:3837`).
        //   Â· KHĂ”NG cĂ³ â†’ truy váº¥n gá»n hÆ¡n, ba cá»™t kia tráº£ **chuá»—i Rá»–NG** (nguá»“n `select '' DlrContractNo`â€¦).

        // ===== #B11 Sá»¬A DĂ’NG XE TRĂN GIAO Dá»CH BĂN (port 1:1 FrmMngDeal â€” 2 nĂºt sá»­a) =====
        // Trace twin LIVE (Ä‘á»c WS TRÆ¯á»C):
        //   `DealerService.UpdateNormalInfoDealDetail` (:1384) â†’ WS `DealerSalesDealDetailUpdate_NormalInfo`
        //     â†’ **`_biz.â€¦_NormalInfo_New20181119`** (`Biz.HTC.WH.cs:94997`)
        //   `DealerService.UpdateDeliveryDateDealDetail` (:1434) â†’ WS `â€¦_DeliveryDate`
        //     â†’ **`_biz.â€¦_DeliveryDate_New20181119`** (`Biz.HTC.WH.cs:95592`)
        // KhoĂ¡ nghiá»‡p vá»¥ cá»§a Cáº¢ HAI = cáº·p (`DealNo`, `CarId`).

        // --- 1) Sá»­a BIá»‚N Sá» (NormalInfo) ---
        app.MapPost("/api/deals/{dealNo}/cars/{carId}/plateno", async (
            string dealNo, string carId, DealDetailPlateNoDto dto, AppDbContext db, ITenantContext t) =>
        {
            var no = dealNo.Trim().ToUpperInvariant();
            var cid = carId.Trim().ToUpperInvariant();
            // `..._InvalidPlateNo` â€” nguá»“n cháº·n biá»ƒn sá»‘ rá»—ng.
            if (string.IsNullOrWhiteSpace(dto.PlateNo)) return Results.BadRequest(new { error = "Biá»ƒn sá»‘ khĂ´ng há»£p lá»‡." });
            var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            if (d is null) return Results.NotFound(new { dealNo = no });
            var line = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealId == d.Id && x.CarId == cid);
            if (line is null) return Results.NotFound(new { dealNo = no, carId = cid });

            // `Car_Car_CheckDB(..., strCDODConfirmStatusListToCheck = TConst.Stage.Finished)`
            //   -- chĂº thĂ­ch nguá»“n: "Äáº¡i lĂ½ pháº£i Ä‘Ă£ Nháº­p xe."  (Stage.Finished = "F")
            var vinOfLine = line.VIN ?? line.CarId;
            var inStorage = await db.DeliveryOrderCars.AnyAsync(c => c.OrgId == t.OrgId && c.Vin == vinOfLine && c.ConfirmStatus == "F");
            if (!inStorage) return Results.BadRequest(new { error = $"Xe {vinOfLine} Ä‘áº¡i lĂ½ chÆ°a nháº­p kho (ConfirmStatus pháº£i = 'F')." });

            // `myCommon_CheckDealer(..., Flag.Active, Flag.Active)` â€” Ä‘áº¡i lĂ½ cá»§a giao dá»‹ch pháº£i tá»“n táº¡i & hoáº¡t Ä‘á»™ng.
            var dealer = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == d.DealerCode);
            if (dealer is null) return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {d.DealerCode} khĂ´ng tá»“n táº¡i." });
            if ((dealer.FlagActive ?? dealer.Status) == "0") return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {d.DealerCode} Ä‘ang ngÆ°ng hoáº¡t Ä‘á»™ng." });
            // â ï¸ `myCommon_CheckAccessDealerData(BUCode)` â€” táº§ng ability BUPattern, ná»£ chung fleet.

            // đŸ”´ GUARD Cá»T LĂ•I mĂ  port cÅ© khĂ´ng cĂ³: `CtmCareFlag = TConst.Flag.Active` ("1") â‡’ Cáº¤M sá»­a biá»ƒn sá»‘.
            //    NguyĂªn vÄƒn thĂ´ng Ä‘iá»‡p nguá»“n (Biz.HTC.WH.cs:95229): "ÄĂ£ kiá»ƒm chá»©ng, khĂ´ng Ä‘Æ°á»£c nháº­p (sá»­a) biá»ƒn sá»‘".
            if (d.CtmCareFlag == "1")
                return Results.BadRequest(new { error = "ÄĂ£ kiá»ƒm chá»©ng, khĂ´ng Ä‘Æ°á»£c nháº­p (sá»­a) biá»ƒn sá»‘", dealNo = no, ctmCareFlag = d.CtmCareFlag });

            // ===== #B14 Cáº¢NH BĂO TRĂ™NG BIá»‚N Sá» (port `FrmMngDeal.cs:853-885` + `GetDealDetailByPlateNo` :2443) =====
            // Luáº­t nguá»“n: **chá»‰ cháº¡y khi ngÆ°á»i dĂ¹ng KHĂ”NG pháº£i HTC** (`if (!MasterInit.Instance.IsHTC())`), tá»©c phĂ­a
            // Äáº I LĂ. Tra má»i dĂ²ng Ä‘ang mang biá»ƒn sá»‘ nĂ y (lá»c kĂ¨m `FlagInitDeal = "0"` do client hardcode); náº¿u cáº·p
            // (`DealNo`, `CarId`) hiá»‡n táº¡i **khĂ´ng náº±m trong** káº¿t quáº£ (tá»©c biá»ƒn sá»‘ thá»±c sá»± Ä‘á»•i sang xe khĂ¡c) thĂ¬ há»i:
            //   "Biá»ƒn sá»‘ '{plateNo}' Ä‘Ă£ Ä‘Æ°á»£c gáº¯n cho xe '{danh sĂ¡ch CarId};â€¦'. Báº¡n cĂ³ cháº¯c cháº¯n muá»‘n cáº­p nháº­tâ€¦?"
            // â ï¸ á» nguá»“n Ä‘Ă¢y lĂ  **MessageBox phĂ­a CLIENT** (chá»n No thĂ¬ `return`, khĂ´ng gá»i service). Chuyá»ƒn sang
            //    server nĂªn pháº£i cĂ³ cá» xĂ¡c nháº­n â€” Ä‘Ă¢y lĂ  **chuyá»ƒn vá»‹ trĂ­ cĂ³ nhĂ£n**, khĂ´ng pháº£i luáº­t má»›i.
            var newPlate = dto.PlateNo.Trim();
            if (!dto.IsHTC)                                        // `!MasterInit.Instance.IsHTC()`
            {
                var dupLines = await (
                    from f in db.DealerDealDetails.Where(f => f.OrgId == t.OrgId && f.PlateNo == newPlate)
                    join z in db.DealerDeals.Where(z => z.OrgId == t.OrgId && z.FlagInitDeal == "0")
                         on f.DealId equals z.Id
                    select new { f.CarId, DealNo = z.DealNo }).ToListAsync();
                // "Náº¿u biá»ƒn sá»‘ khĂ´ng thay Ä‘á»•i thĂ¬ bá» qua" â€” cáº·p (DealNo, CarId) hiá»‡n táº¡i Ä‘Ă£ cĂ³ trong káº¿t quáº£.
                var isSameCar = dupLines.Any(x => x.DealNo == no && x.CarId == cid);
                if (dupLines.Count > 0 && !isSameCar && !dto.ConfirmDuplicatePlateNo)
                {
                    var carDup = string.Join(";", dupLines.Select(x => x.CarId).Distinct());
                    return Results.BadRequest(new
                    {
                        error = $"Biá»ƒn sá»‘ '{newPlate}' Ä‘Ă£ Ä‘Æ°á»£c gáº¯n cho xe '{carDup}'. Báº¡n cĂ³ cháº¯c cháº¯n muá»‘n cáº­p nháº­t biá»ƒn sá»‘ nĂ y cho xe {cid}?",
                        needConfirm = true, plateNo = newPlate, duplicatedCarIds = carDup, duplicates = dupLines
                    });
                }
            }

            // `alColumnEffective` chá»‰ cĂ³ ÄĂNG Má»˜T cá»™t: PlateNo (:95246).
            line.PlateNo = newPlate;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                dealNo = no, carId = cid, line.PlateNo,
                // â ï¸ Ná»¢: sau khi lÆ°u, nguá»“n gá»i WS NGOĂ€I cá»§a há»‡ dá»‹ch vá»¥ (`_strConfig_OS_URLWSCarSv`) Ä‘áº©y thĂ´ng tin
                //    ngÆ°á»i mua/ngÆ°á»i Ä‘á»©ng tĂªn sang CarSv; lá»—i chá»‰ `SetWarning` (KHĂ”NG cháº·n lÆ°u). MiniHTC chÆ°a cĂ³ táº§ng Ä‘Ă³.
                carSvPushNote = "Ná»¢: nguá»“n Ä‘áº©y thĂ´ng tin KH sang WS CarSv sau khi lÆ°u (lá»—i chá»‰ cáº£nh bĂ¡o, khĂ´ng cháº·n) â€” chÆ°a port."
            });
        }).RequireAuthorization();


        // --- 2) XĂ¡c nháº­n / sá»­a NGĂ€Y GIAO XE (DeliveryDate) ---
        app.MapPost("/api/deals/{dealNo}/cars/{carId}/deliverydate", async (
            string dealNo, string carId, DealDetailDeliveryDateDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = dealNo.Trim().ToUpperInvariant();
            var cid = carId.Trim().ToUpperInvariant();
            var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            if (d is null) return Results.NotFound(new { dealNo = no });
            var line = await db.DealerDealDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealId == d.Id && x.CarId == cid);
            if (line is null) return Results.NotFound(new { dealNo = no, carId = cid });

            var vinOfLine = line.VIN ?? line.CarId;
            var inStorage = await db.DeliveryOrderCars.AnyAsync(c => c.OrgId == t.OrgId && c.Vin == vinOfLine && c.ConfirmStatus == "F");
            if (!inStorage) return Results.BadRequest(new { error = $"Xe {vinOfLine} Ä‘áº¡i lĂ½ chÆ°a nháº­p kho (ConfirmStatus pháº£i = 'F')." });

            // đŸ”´ "Check SellToDealer" (:95706-95714): `DLSDDealerCodeBuyer` CĂ“ giĂ¡ trá»‹ â‡’ nĂ©m
            //    `..._CannotUpdateDealWithAnotherDealer`. NghÄ©a lĂ  **KHĂ”NG Ä‘Æ°á»£c sá»­a ngĂ y giao cá»§a giao dá»‹ch
            //    bĂ¡n buĂ´n ÄLâ†’ÄL** â€” chá»‰ giao dá»‹ch bĂ¡n láº» cho khĂ¡ch má»›i Ä‘Æ°á»£c.
            if (!string.IsNullOrWhiteSpace(d.DealerCodeBuyer))
                return Results.BadRequest(new { error = "KhĂ´ng sá»­a Ä‘Æ°á»£c ngĂ y giao cá»§a giao dá»‹ch bĂ¡n cho Ä‘áº¡i lĂ½ khĂ¡c.", dealerCodeBuyer = d.DealerCodeBuyer });

            var dealer = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == d.DealerCode);
            if (dealer is null) return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {d.DealerCode} khĂ´ng tá»“n táº¡i." });
            if ((dealer.FlagActive ?? dealer.Status) == "0") return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {d.DealerCode} Ä‘ang ngÆ°ng hoáº¡t Ä‘á»™ng." });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var oldDate = line.DeliveryDate;
            // `bDeliveryConfirm` = client gá»­i ngĂ y (form: rá»—ng â‡’ chuá»—i ""), tá»©c Ä‘Ă¢y lĂ  lÆ°á»£t XĂC NHáº¬N giao.
            var bDeliveryConfirm = dto.DeliveryDate is not null;
            // `bConfirmFirstTime` = confirm && DeliveryStatus == Stage.Pending ("P")
            var bConfirmFirstTime = bDeliveryConfirm && line.DeliveryStatus == "P";
            // `bConfirmOrReconfirm` = confirm && ( "P"  ||  ("A" && ngĂ y Má»I khĂ¡c ngĂ y CÅ¨) )
            var bConfirmOrReconfirm = bDeliveryConfirm &&
                (line.DeliveryStatus == "P" || (line.DeliveryStatus == "A" && oldDate != dto.DeliveryDate));

            if (bConfirmOrReconfirm)
            {
                // 4 cá»™t cá»§a `alColumnEffective` (:95744-95747).
                line.DeliveryDate = dto.DeliveryDate;
                line.DeliveryStatus = "A";            // TConst.Stage.Approved
                line.ConfirmDate = now;
                line.ConfirmBy = who;
            }

            int hmcRows = 0;
            if (bConfirmFirstTime)
            {
                // đŸ”´ CHá»ˆ láº§n xĂ¡c nháº­n Äáº¦U TIĂN má»›i cĂ³ hai side-effect nĂ y (nhĂ¡nh `bConfirmFirstTime`, :95770+):
                //   (a) `Car_Car.SellStatus = TConst.Stage.Finished` ("F") â€” xe chuyá»ƒn sang tráº¡ng thĂ¡i ÄĂƒ BĂN;
                //   (b) sinh `HMC_Report` vá»›i `DeliveryType = TConst.HTCConst.HMCRpt_DeliveryToEndUser` = **"001A"**.
                var car = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == vinOfLine);
                if (car is not null) car.SellStatus = "F";
                var contents = BuildHmcPerformContents(d.DealerCode, dto.DeliveryDate ?? now, vinOfLine, "001A", d.SalesType, now);
                db.HmcReports.Add(new HmcReport { OrgId = t.OrgId, DealerCode = d.DealerCode, DealNo = no,
                    CarId = cid, VIN = vinOfLine, DeliveryType = "001A", SalesType = d.SalesType,
                    PerformDate = dto.DeliveryDate ?? now, CreatedDate = now, CreatedBy = who, PerformContents = contents });
                hmcRows = 1;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                dealNo = no, carId = cid, line.DeliveryDate, line.DeliveryStatus, line.ConfirmDate, line.ConfirmBy,
                bDeliveryConfirm, bConfirmFirstTime, bConfirmOrReconfirm, hmcReportRows = hmcRows,
                sellStatusSetToFinished = bConfirmFirstTime
            });
        }).RequireAuthorization();

        app.MapGet("/api/dealerdeals/cars-to-pdi", async (
            AppDbContext db, ITenantContext t,
            string? dealerCodeBuyer, string? vin, string? modelCode, string? dlrContractNo, string? inStock, string? buPattern) =>
        {
            var buyerKey = string.IsNullOrWhiteSpace(dealerCodeBuyer) ? null : dealerCodeBuyer.Trim().ToUpperInvariant();
            var vinKey = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim().ToUpperInvariant();
            var modelKey = string.IsNullOrWhiteSpace(modelCode) ? null : modelCode.Trim().ToUpperInvariant();
            var ctrKey = string.IsNullOrWhiteSpace(dlrContractNo) ? null : dlrContractNo.Trim().ToUpperInvariant();
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var hasContract = ctrKey is not null;

            // `from DLS_Deal dlsd inner join Mst_Dealer md on dlsd.DealerCodeBuyer = md.DealerCode and BUCode like â€¦`
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId && d.DealerCodeBuyer != null && d.DealerCodeBuyer != "").AsNoTracking().ToListAsync();
            if (buyerKey is not null) deals = deals.Where(d => d.DealerCodeBuyer == buyerKey).ToList();     // "=" tuyá»‡t Ä‘á»‘i
            int droppedByDealerJoin = 0;
            deals = deals.Where(d =>
            {
                var dl = dealers.FirstOrDefault(x => x.DealerCode == d.DealerCodeBuyer);
                if (dl is null) { droppedByDealerJoin++; return false; }                    // ná»‘i TRONG â‡’ máº¥t dĂ²ng
                if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { droppedByDealerJoin++; return false; }
                return true;
            }).ToList();

            var dealIds = deals.Select(d => d.Id).ToList();
            var details = await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && dealIds.Contains(x.DealId)).AsNoTracking().ToListAsync();
            // Ă´ tick "cĂ²n trong kho" â‡’ `dlsdd.FlagCurrent = '1'` (Flag.Active) â€” láº¡i lĂ  cá»™t FlagCurrent.
            if (inStock == "1" || inStock == "true") details = details.Where(x => x.FlagCurrent == "1").ToList();

            // MiniHTC khĂ´ng cĂ³ `Car_Car`; `DealerDealDetail.CarId` chĂ­nh lĂ  VIN (ghi rĂµ á»Ÿ entity) â‡’ ná»‘i tháº³ng Car_VIN.
            var carIds = details.Select(x => x.CarId).Distinct().ToList();
            var carsVin = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && carIds.Contains(c.VIN)).AsNoTracking().ToListAsync();
            // `inner join Car_DeliveryOrderDetail cdod on cc.CarId = cdod.CarId and cdod.ConfirmStatus = 'F'`
            //   -- chĂº thĂ­ch nguá»“n: "Äáº¡i lĂ½ Ä‘Ă£ nháº­p Kho."  (Stage.Finished = "F")
            var confirmedVins = (await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.ConfirmStatus == "F" && carIds.Contains(c.Vin))
                .Select(c => c.Vin).ToListAsync()).ToHashSet();

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();
            var ctrDtls = hasContract
                ? await db.DlrContractDetails.Where(x => x.OrgId == t.OrgId && x.DlrContractNo == ctrKey).AsNoTracking().ToListAsync()
                : new List<DlrContractDetail>();
            var contracts = hasContract
                ? await db.DlrContracts.Where(c => c.OrgId == t.OrgId && c.DlrContractNo == ctrKey).AsNoTracking().ToListAsync()
                : new List<DlrContract>();
            var dealerCustomers = hasContract
                ? await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).Select(c => new { c.CustomerCode, c.FullName }).ToListAsync()
                : null;

            var items = new List<object>();
            int droppedNoCar = 0, droppedNotInStorage = 0, droppedNoContractDtl = 0, droppedCtrNotApproved = 0;
            var seen = new HashSet<string>();                                   // `select distinct`
            foreach (var d in details)
            {
                var cv = carsVin.FirstOrDefault(c => c.VIN == d.CarId);
                if (cv is null) { droppedNoCar++; continue; }                   // inner join Car_Car/Car_VIN
                if (!confirmedVins.Contains(d.CarId)) { droppedNotInStorage++; continue; }
                if (vinKey is not null && !cv.VIN.ToUpperInvariant().Contains(vinKey)) continue;          // LIKE
                if (modelKey is not null && !string.Equals(cv.ModelCode, modelKey, StringComparison.OrdinalIgnoreCase)) continue;  // "="

                string? outCtrNo = null, outFullName = null; DateTime? outDlvExpected = null;
                if (hasContract)
                {
                    // `inner join Dlr_ContractDtl dcd on cc.ModelCode = dcd.ModelCode and cc.SpecCode = dcd.SpecCode
                    //  and **cv.ColorCode** = dcd.ColorCode` â€” chĂº thĂ­ch nguá»“n (20210909, ToanNH): mĂ u láº¥y theo mĂ u
                    // cá»§a VIN vĂ¬ khi map VIN cĂ³ luáº­t bá» qua mĂ u, cĂ²n há»£p Ä‘á»“ng láº¡i táº¡o theo mĂ u cá»§a VIN.
                    var dcd = ctrDtls.FirstOrDefault(x => x.ModelCode == cv.ModelCode && x.SpecCode == cv.SpecCode && x.ColorCode == cv.ColorCode);
                    if (dcd is null) { droppedNoContractDtl++; continue; }
                    var dc = contracts.FirstOrDefault(x => x.DlrContractNo == dcd.DlrContractNo);
                    // đŸ”´ Guard `dc.DlrCtrStatus = Stage.Approved` ("A") â€” nguá»“n CHá»ˆ thĂªm khi cĂ³ sá»‘ há»£p Ä‘á»“ng (:3837).
                    if (dc is null || dc.Status != "A") { droppedCtrNotApproved++; continue; }
                    outCtrNo = dcd.DlrContractNo;
                    outDlvExpected = dcd.DlvExpectedDate;
                    outFullName = dealerCustomers?.FirstOrDefault(x => x.CustomerCode == dc.CustomerCode)?.FullName;
                }

                var key = $"{cv.VIN}|{outCtrNo}";
                if (!seen.Add(key)) continue;
                items.Add(new
                {
                    vin = cv.VIN, cvSpecCode = cv.SpecCode, cvModelCode = cv.ModelCode, cvColorCode = cv.ColorCode,
                    cvActualSpec = cv.ActualSpec,
                    cvActualSpecDescription = specs.FirstOrDefault(s => s.SpecCode == cv.ActualSpec)?.SpecDesc,
                    // NhĂ¡nh KHĂ”NG cĂ³ sá»‘ há»£p Ä‘á»“ng: nguá»“n tráº£ **chuá»—i rá»—ng** cho ba cá»™t nĂ y, khĂ´ng pháº£i null.
                    dlrContractNo = outCtrNo ?? "", ddcFullName = outFullName ?? "",
                    dlvExpectedDate = hasContract ? (object?)outDlvExpected : ""
                });
            }

            return Results.Ok(new
            {
                count = items.Count, items,
                branch = hasContract ? "CĂ“ sá»‘ há»£p Ä‘á»“ng (ná»‘i Dlr_ContractDtl + guard DlrCtrStatus='A')" : "KHĂ”NG cĂ³ sá»‘ há»£p Ä‘á»“ng (3 cá»™t há»£p Ä‘á»“ng tráº£ rá»—ng)",
                filterShapes = new { dealerCodeBuyer = "=", modelCode = "=", vin = "LIKE", dlrContractNo = "=", inStock = "DLS_DealDetail.FlagCurrent='1'" },
                droppedByDealerJoin, droppedNoCar, droppedNotInStorage, droppedNoContractDtl, droppedCtrNotApproved,
                note = items.Count == 0 ? "KhĂ´ng cĂ³ káº¿t quáº£ nĂ o phĂ¹ há»£p Ä‘iá»u kiá»‡n tĂ¬m kiáº¿m" : null
            });
        }).RequireAuthorization();

        app.MapGet("/api/dealerdeals/cars-to-sell-to-dealer", async (
            AppDbContext db, ITenantContext t,
            string? carId, string? vin, string? vins, string? specCode, string? actualSpec, string? modelCode,
            string? dealerCodeBuyer, string? inStock, string? buPattern) =>
        {
            // đŸ”´ Ă” "Spec" cá»§a form Ä‘i vĂ o tham sá»‘ **actualSpec**, KHĂ”NG pháº£i specCode: form gá»i
            //    `SearchCarToSellToDealer(carId, vin, "", spec, modelCode, â€¦)` (FrmSearchCarForDealer.cs:150)
            //    trong khi chá»¯ kĂ½ lĂ  `(cardId, vin, specCode, actualSpec, modelCode, â€¦)`.
            //    Giá»¯ cáº£ hai tham sá»‘ Ä‘á»ƒ khĂ´ng máº¥t kháº£ nÄƒng lá»c, nhÆ°ng ghi rĂµ cĂ¡i nĂ o lĂ  cá»§a form.
            var vinList = string.IsNullOrWhiteSpace(vins)
                ? new List<string>()
                : vins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                      .Select(v => v.ToUpperInvariant()).Distinct().ToList();

            // --- `#tbl_DLS_DealDetail_Filter` (BizHTC.DealerSales.cs:3437-3480) ---
            // `inner join Mst_Dealer md on dlsd.DealerCodeBuyer = md.DealerCode and md.BUCode like @strBUPatternOfUser`
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();

            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId && d.DealerCodeBuyer != null).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(dealerCodeBuyer))
            {
                var k = dealerCodeBuyer.Trim().ToUpperInvariant();      // GenLikeCondition â‡’ LIKE '%â€¦%'
                deals = deals.Where(d => (d.DealerCodeBuyer ?? "").ToUpperInvariant().Contains(k)).ToList();
            }
            // `inner join Mst_Dealer` â€” Ä‘áº¡i lĂ½ mua khĂ´ng cĂ³ trong danh má»¥c â‡’ dĂ²ng bá»‹ LOáº I (khĂ´ng pháº£i left join).
            var dealIds = deals.Select(d => d.Id).ToList();
            var details = await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && dealIds.Contains(x.DealId)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(carId))
            {
                var k = carId.Trim().ToUpperInvariant();                 // GenLikeCondition â‡’ LIKE '%â€¦%'
                details = details.Where(x => x.CarId.ToUpperInvariant().Contains(k)).ToList();
            }
            // đŸ”´ chkInStock â‡’ `strDLSDDFlagCurrentConditionList = GenEqualCondition(Flag.Yes)` = `FlagCurrent = '1'`
            //    (Flag.Yes = Flag.Active = "1", `Const.Main.cs:51-55`). TĂªn Ă´ tick nĂ³i "InStock", cá»™t lĂ  FlagCurrent.
            if (inStock == "1" || inStock == "true") details = details.Where(x => x.FlagCurrent == "1").ToList();

            // `inner join Car_VIN cv on cc.VIN = cv.VIN` â€” MiniHTC khĂ´ng cĂ³ `Car_Car`, `DealerDealDetail.CarId`
            // chĂ­nh lĂ  VIN (Ä‘Ă£ ghi á»Ÿ entity: "CarId // VIN/CarID") â‡’ ná»‘i tháº³ng sang `CarVinMaster`.
            var carIds = details.Select(x => x.CarId).Distinct().ToList();
            var carsVin = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && carIds.Contains(c.VIN)).AsNoTracking().ToListAsync();
            // `inner join Car_DeliveryOrderDetail cdod on cc.CarId = cdod.CarId and cdod.ConfirmStatus = 'F'`
            //   -- chĂº thĂ­ch cá»§a nguá»“n: "Äáº¡i lĂ½ Ä‘Ă£ nháº­p Kho".
            var doneVins = (await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.ConfirmStatus == "F" && carIds.Contains(c.Vin))
                .Select(c => c.Vin).ToListAsync()).ToHashSet();

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();

            // --- `#tblDlr_PDIRequest` + `#tblDlr_PDIRequestDtl` (:3486-3516) ---
            // RANK() OVER(PARTITION BY VIN ORDER BY dpr.ApprovedDate, dpr.DlrPDIReqNo DESC) rá»“i láº¥y Rank = '1';
            // guard: `dpr.DlrPDIReqStatus='A'` Â· `dc.DlrCtrStatus='A'` Â· `dcc.FlagCancel='0'` Â· `dcc.FlagDelivery='0'`.
            var pdiReqs = await db.DlrPdiRequests.Where(r => r.OrgId == t.OrgId && r.Status == "A")
                .Select(r => new { r.Id, r.DlrPdiReqNo, r.ApprovedDate }).ToListAsync();
            var pdiReqIds = pdiReqs.Select(r => r.Id).ToList();
            var pdiDtls = await db.DlrPdiRequestDetails
                .Where(d => d.OrgId == t.OrgId && pdiReqIds.Contains(d.DlrPdiReqId) && d.VIN != null && carIds.Contains(d.VIN!))
                .Select(d => new { d.DlrPdiReqId, d.VIN, d.CtrCarId, d.DlrContractNo }).ToListAsync();
            var ctrCars = await db.DlrContractCars.Where(c => c.OrgId == t.OrgId && c.FlagCancel == "0" && c.FlagDelivery == "0")
                .Select(c => new { c.CtrCarId }).ToListAsync();
            var ctrCarIds = ctrCars.Select(c => c.CtrCarId).ToHashSet();
            // `dc.DlrCtrStatus = 'A'` â‡’ MiniHTC `DlrContract.Status` (Ä‘Ă£ ghi chĂº: P má»›i táº¡o Â· A xĂ¡c nháº­n Â· C huá»· Â· F hoĂ n thĂ nh)
            var activeContracts = (await db.DlrContracts.Where(c => c.OrgId == t.OrgId && c.Status == "A")
                .Select(c => c.DlrContractNo).ToListAsync()).ToHashSet();
            var pdiBest = pdiDtls
                .Where(d => d.CtrCarId != null && ctrCarIds.Contains(d.CtrCarId!)
                            && d.DlrContractNo != null && activeContracts.Contains(d.DlrContractNo!))
                .Select(d => new { d.VIN, d.CtrCarId, d.DlrContractNo, Req = pdiReqs.First(r => r.Id == d.DlrPdiReqId) })
                .GroupBy(x => x.VIN!)
                // Rank = 1 â‡’ ApprovedDate tÄƒng dáº§n, rá»“i DlrPDIReqNo GIáº¢M dáº§n (Ä‘Ăºng thá»© tá»± ORDER BY cá»§a nguá»“n).
                .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Req.ApprovedDate).ThenByDescending(x => x.Req.DlrPdiReqNo).First());

            var items = new List<object>();
            int skipNoDealer = 0, skipNoCar = 0, skipNotInStorage = 0;
            foreach (var d in details)
            {
                var deal = deals.First(x => x.Id == d.DealId);
                var dlBuyer = dealers.FirstOrDefault(x => x.DealerCode == deal.DealerCodeBuyer);
                if (dlBuyer is null) { skipNoDealer++; continue; }
                if (pattern is not null && !(dlBuyer.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { skipNoDealer++; continue; }
                var cv = carsVin.FirstOrDefault(c => c.VIN == d.CarId);
                if (cv is null) { skipNoCar++; continue; }                       // inner join Car_VIN
                if (!doneVins.Contains(d.CarId)) { skipNotInStorage++; continue; } // inner join Car_DeliveryOrderDetail 'F'
                // Bá»™ lá»c trĂªn Car_VIN â€” LIKE tá»«ng cá»™t (BuildClause "and", "cv.<Cá»™t>", GenLikeCondition(...)).
                if (!string.IsNullOrWhiteSpace(vin) && !(cv.VIN ?? "").ToUpperInvariant().Contains(vin.Trim().ToUpperInvariant())) continue;
                if (vinList.Count > 0 && !vinList.Contains(cv.VIN.ToUpperInvariant())) continue;   // biáº¿n thá»ƒ _ListVIN: IN
                if (!string.IsNullOrWhiteSpace(specCode) && !(cv.SpecCode ?? "").ToUpperInvariant().Contains(specCode.Trim().ToUpperInvariant())) continue;
                if (!string.IsNullOrWhiteSpace(actualSpec) && !(cv.ActualSpec ?? "").ToUpperInvariant().Contains(actualSpec.Trim().ToUpperInvariant())) continue;
                if (!string.IsNullOrWhiteSpace(modelCode) && !(cv.ModelCode ?? "").ToUpperInvariant().Contains(modelCode.Trim().ToUpperInvariant())) continue;

                // `left join Dls_Deal dlsd_Previous on dlsdd.DealNoPrevious = dlsd_Previous.DealNo`
                var prev = string.IsNullOrWhiteSpace(d.DealNoPrevious) ? null : deals.FirstOrDefault(x => x.DealNo == d.DealNoPrevious)
                           ?? await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == d.DealNoPrevious);
                // `left join Mst_CarSpec mcs on cv.ActualSpec = mcs.SpecCode` â€” join theo **ActualSpec**, khĂ´ng pháº£i SpecCode.
                var actualSpecDesc = specs.FirstOrDefault(s => s.SpecCode == cv.ActualSpec)?.SpecDesc;
                pdiBest.TryGetValue(cv.VIN, out var pdi);
                items.Add(new
                {
                    dealNo = deal.DealNo, carId = d.CarId, d.PlateNo, d.DeliveryDate, d.DeliveryStatus,
                    d.ConfirmDate, d.ConfirmBy, d.FlagCurrent, d.DealNoPrevious, d.Price, d.PriceAFVAT,
                    dealerCode = deal.DealerCode, dealerCodeBuyer = deal.DealerCodeBuyer, dealerNameBuyer = dlBuyer.DealerName,
                    dlsdpDealerCode = prev?.DealerCode, dlsdpDealerCodeBuyer = prev?.DealerCodeBuyer,   // alias DLSDPDealerCode*
                    vin = cv.VIN, cvSpecCode = cv.SpecCode, cvModelCode = cv.ModelCode, cvColorCode = cv.ColorCode,
                    cv.EngineNo, cv.KeyNo, cv.TypeCB, cv.LoaiThung,
                    cvActualSpec = cv.ActualSpec, cvSerialNo = cv.SerialNo, cvActualSpecDescription = actualSpecDesc,
                    pdiCtrCarId = pdi?.CtrCarId, pdiDlrContractNo = pdi?.DlrContractNo
                });
            }

            return Results.Ok(new
            {
                count = items.Count, items,
                vinFilterShape = vinList.Count > 0 ? "IN (biáº¿n thá»ƒ _ListVIN)" : "LIKE (biáº¿n thá»ƒ má»™t VIN)",
                skipNoDealer, skipNoCar, skipNotInStorage,
                note = items.Count == 0 ? "KhĂ´ng cĂ³ káº¿t quáº£ nĂ o phĂ¹ há»£p Ä‘iá»u kiá»‡n tĂ¬m kiáº¿m" : null   // Nonsense.MESS_NOTFOUND_RESULT
            });
        }).RequireAuthorization();


        // đŸ”´ #B09 ÄĂƒ Gá»  `POST /api/dealerdeals/todealer` â€” báº£n port Má»NG TRĂ™NG cá»§a cĂ¹ng mĂ n `FrmNewDealToDealer`:
        //    nĂ³ chá»‰ ghi 2/7 báº£ng, KHĂ”NG cĂ³ guard nĂ o cá»§a nguá»“n (xe pháº£i `FlagCurrent="1"` + Ä‘Ă£ nháº­p kho
        //    `ConfirmStatus="F"`, Ä‘áº¡i lĂ½ mua pháº£i active, sá»‘ giao dá»‹ch â‰¥ 5 kĂ½ tá»±), vĂ  **hardcode `SalesType = "F7"`**
        //    trong khi nguá»“n nháº­n `strSalesType` tá»« client. DĂ¹ng `POST /api/wholesaledeals` (báº£n Ä‘áº§y Ä‘á»§).

        // ===== YĂªu cáº§u PDI cá»§a Ä‘áº¡i lĂ½ (DlrPdiRequest â€” port 1:1 FrmNewDlr_PDIRequest, DMSales.Foton/SalesDealer) =====

        // ===== #B16 TĂŒM YĂU Cáº¦U PDI Äáº I LĂ (port 1:1 `SearchDlrPDIRequest` â†’ `DlrPDIRequest_Get`) =====
        // DĂ¹ng bá»Ÿi `FrmNewDlr_PDIRequest` (:216) vĂ  `FrmMngDlr_PDIRequest`.
        // Trace: `Dlr_PDIRequestService.SearchDlrPDIRequest` (:145) â†’ WS `DlrPDIRequest_Get`
        //   (`WSHTC.asmx.cs:84951`) â†’ `_biz.DlrPDIRequest_Get` (`â€¦DlrPDIRequest.cs:1914`, **Vá» Bá»ŒC**)
        //   â†’ **`Dlr_PDIRequest_GetX`** (`:855`) â€” SQL tháº­t.
        // đŸ”´ `left join Dlr_PDIRequestDtl` Rá»’I `inner join Car_VIN cv on dprd.VIN = cv.VIN` â‡’ cĂ¡i `left join`
        //    **bá»‹ vĂ´ hiá»‡u**: yĂªu cáº§u KHĂ”NG cĂ³ dĂ²ng nĂ o, hoáº·c dĂ²ng cĂ³ VIN chÆ°a khai trong `Car_VIN`, Ä‘á»u **bá»‹ LOáº I**.
        //    ÄĂ¢y lĂ  máº¥t dá»¯ liá»‡u lĂºc Äá»ŒC, khĂ´ng cĂ³ cáº£nh bĂ¡o nĂ o.
        // đŸ”´ ChĂ­n bá»™ lá»c, HAI hĂ¬nh dáº¡ng: `DlrPDIReqNo`/`VIN`/`DlrContractNo`/`CtrCarId` = **LIKE %â€¦%**;
        //    `DealerCode`/`DlrPDIReqStatus`/`ROStatus` = **"="**; `CreatedDate` = **">=" vĂ  "<="** (má»™t khoáº£ng).

        // ===== #B17 Sá»¬A HĂ€NG LOáº T QUY CĂCH XE THEO CarId (port 1:1 `FrmUpdateSpec_CarID`, 2010.HTC/Sales) =====
        // Trace twin LIVE: `FrmUpdateSpec_CarID.cs:136` â†’ `sv.CarCar_UpdateMultiSpecCode(table)` â†’ WS
        //   `CarCar_UpdateMultiSpecCode` (`WSHTC.asmx.cs:13476`) â†’ **`_biz.CarCar_UpdateMultiSpecCode`**
        //   (`BizHTC.zTemp.cs:32`). Input lĂ  **Báº¢NG** (`#input_Car_Car`), update join theo `t.CarId = f.CarId`.
        // đŸ”´ RBAC **DĂ’NG ACTIVE, khĂ´ng pháº£i comment**: `myCommon_CheckHTCDirect(..., TConst.Flag.Active)` (`:97-101`)
        //    â‡’ chá»‰ ngÆ°á»i dĂ¹ng **HTC trá»±c tiáº¿p** Ä‘Æ°á»£c cháº¡y mĂ n nĂ y. (Äá»‘i chiáº¿u: cĂ¹ng file, nhiá»u hĂ m khĂ¡c cĂ³ khá»‘i nĂ y
        //    bá»‹ comment â€” á»Ÿ Ä‘Ă¢y thĂ¬ KHĂ”NG.) MiniHTC chÆ°a cĂ³ táº§ng ability â‡’ nháº­n cá» `flagDirect` vĂ  ghi rĂµ ná»£.
        // đŸ”´ `alColumnEffective` chá»‰ cĂ³ **BA cá»™t**: `SpecCode` + `LogLUDateTime` + `LogLUBy` (`:242-246`).
        app.MapPost("/api/cars/update-multi-speccode", async (
            List<CarSpecBatchDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            // `..._CarCarTblNotFound` / `..._CarCarTblInvalid`
            if (rows is null) return Results.BadRequest(new { error = "Thiáº¿u báº£ng xe cáº§n sá»­a quy cĂ¡ch." });
            var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.CarId) && !string.IsNullOrWhiteSpace(r.SpecCode)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "Báº£ng xe cáº§n sá»­a quy cĂ¡ch rá»—ng hoáº·c thiáº¿u CarId/SpecCode." });

            // `myCommon_CheckHTCDirect(..., Flag.Active)` â€” port thĂ nh cá» vĂ¬ chÆ°a cĂ³ táº§ng ability.
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chá»‰ ngÆ°á»i dĂ¹ng HTC trá»±c tiáº¿p (FlagDirect='1') Ä‘Æ°á»£c sá»­a quy cĂ¡ch hĂ ng loáº¡t." });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var carIds = list.Select(r => r.CarId!.Trim().ToUpperInvariant()).ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (carIds.Contains(c.VIN) || (c.CarId != null && carIds.Contains(c.CarId)))).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToListAsync();

            // Nguá»“n kiá»ƒm **Tá»ªNG DĂ’NG rá»“i má»›i ghi cáº£ lĂ´** â€” má»™t dĂ²ng há»ng lĂ  **nĂ©m lá»—i, khĂ´ng ghi gĂ¬**
            // (toĂ n bá»™ náº±m trong má»™t transaction `_dbMain`). Port Ä‘Ăºng: validate háº¿t trÆ°á»›c, ghi sau.
            foreach (var r in list)
            {
                var cid = r.CarId!.Trim().ToUpperInvariant();
                var spec = r.SpecCode!.Trim();
                // `myCar_CheckCar(..., FlagExist=Yes, FlagActive=Active, "", "",
                //                 strFlagAllowChangeVINListToCheck = Flag.Yes, strVINFreeStatusToCheck = Flag.Active, "")`
                // â‡’ xe pháº£i Tá»’N Táº I, Ä‘ang hoáº¡t Ä‘á»™ng, **cho phĂ©p Ä‘á»•i VIN** vĂ  **VIN Ä‘ang Tá»° DO**.
                var car = cars.FirstOrDefault(c => c.VIN == cid || c.CarId == cid);
                if (car is null) return Results.BadRequest(new { error = $"Xe {cid} khĂ´ng tá»“n táº¡i." });
                if ((car.FlagActive ?? "1") == "0") return Results.BadRequest(new { error = $"Xe {cid} Ä‘Ă£ bá»‹ huá»·/ngÆ°ng hoáº¡t Ä‘á»™ng." });
                // Guard nguá»“n: FlagAllowChangeVIN pháº£i = Yes ("1").
                if ((car.FlagAllowChangeVIN ?? "1") != "1")
                    return Results.BadRequest(new { error = $"Xe {cid} khĂ´ng cho phĂ©p Ä‘á»•i quy cĂ¡ch (FlagAllowChangeVIN != '1')." });
                // Guard Cá»T LĂ•I nguá»“n: xe PHáº¢I CHÆ¯A map VIN (VINFreeStatus = Active = "1").
                if ((car.VINFreeStatus ?? "1") != "1")
                    return Results.BadRequest(new { error = $"Xe {cid} Ä‘Ă£ map VIN â€” khĂ´ng Ä‘á»•i quy cĂ¡ch Ä‘Æ°á»£c (VINFreeStatus != '1')." });
                // `myCommon_CheckSpecCode(..., Flag.Active)` + kiá»ƒm `FlagActive` cá»§a chĂ­nh báº£n ghi quy cĂ¡ch.
                var sp = specs.FirstOrDefault(s => s.SpecCode == spec);
                if (sp is null) return Results.BadRequest(new { error = $"Quy cĂ¡ch {spec} khĂ´ng tá»“n táº¡i." });
                if (sp.FlagActive == "0")
                    return Results.BadRequest(new { error = $"Quy cĂ¡ch {spec} Ä‘ang ngÆ°ng hoáº¡t Ä‘á»™ng (FlagActive='0')." });
                // `myCommon_CheckMatchingModelAndSpecCode(..., dt_Car_Car_Check["ModelCode"], drInput["SpecCode"])`
                // â‡’ quy cĂ¡ch má»›i pháº£i THUá»˜C ÄĂNG dĂ²ng xe (ModelCode) cá»§a chiáº¿c xe Ä‘Ă³.
                if (!string.IsNullOrEmpty(sp.ModelCode) && !string.IsNullOrEmpty(car.ModelCode)
                    && !string.Equals(sp.ModelCode, car.ModelCode, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = $"Quy cĂ¡ch {spec} khĂ´ng thuá»™c dĂ²ng xe {car.ModelCode} cá»§a xe {cid}." });
            }

            int updated = 0;
            foreach (var r in list)
            {
                var cid = r.CarId!.Trim().ToUpperInvariant();
                var car = cars.First(c => c.VIN == cid || c.CarId == cid);
                car.SpecCode = r.SpecCode!.Trim();          // 3 cá»™t cá»§a `alColumnEffective`
                car.LogLUDateTime = now; car.LogLUBy = who;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated, columnsWritten = new[] { "SpecCode", "LogLUDateTime", "LogLUBy" },
                rbacNote = "Nguá»“n cĂ³ myCommon_CheckHTCDirect(Flag.Active) á»Ÿ DĂ’NG ACTIVE â€” chá»‰ HTC trá»±c tiáº¿p; MiniHTC nháº­n qua cá» flagDirect (ná»£ táº§ng ability).",
                guardsNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1 theo BizHTC.zTemp.cs:150-189 & BizHTC.Car.cs:179-208: kiá»ƒm tra Ä‘áº§y Ä‘á»§ FlagAllowChangeVIN='1' (cho phĂ©p Ä‘á»•i VIN) vĂ  VINFreeStatus='1' (VIN tá»± do) trĂªn CarVinMaster."
            });
        }).RequireAuthorization();

        app.MapGet("/api/dlrpdirequests/search", async (
            AppDbContext db, ITenantContext t,
            string? dlrPDIReqNo, string? dealerCode, DateTime? createdFrom, DateTime? createdTo,
            string? dlrPDIReqStatus, string? vin, string? dlrContractNo, string? roStatus, string? ctrCarId,
            string? buPattern, int? recordStart, int? recordCount) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var reqs = await db.DlrPdiRequests.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            int droppedByDealerJoin = 0;
            reqs = reqs.Where(r =>
            {
                var dl = dealers.FirstOrDefault(x => x.DealerCode == r.DealerCode);
                if (dl is null) { droppedByDealerJoin++; return false; }
                if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { droppedByDealerJoin++; return false; }
                return true;
            }).ToList();

            // Bá»™ lá»c trĂªn Äáº¦U yĂªu cáº§u.
            if (!string.IsNullOrWhiteSpace(dlrPDIReqNo)) { var k = dlrPDIReqNo.Trim().ToUpperInvariant(); reqs = reqs.Where(r => r.DlrPdiReqNo.ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(dealerCode)) reqs = reqs.Where(r => r.DealerCode == dealerCode.Trim().ToUpperInvariant()).ToList();
            if (createdFrom is not null) reqs = reqs.Where(r => r.CreatedAt >= createdFrom).ToList();
            if (createdTo is not null) reqs = reqs.Where(r => r.CreatedAt <= createdTo).ToList();
            if (!string.IsNullOrWhiteSpace(dlrPDIReqStatus)) reqs = reqs.Where(r => r.Status == dlrPDIReqStatus.Trim()).ToList();

            var reqIds = reqs.Select(r => r.Id).ToList();
            var dtls = await db.DlrPdiRequestDetails.Where(x => x.OrgId == t.OrgId && reqIds.Contains(x.DlrPdiReqId)).AsNoTracking().ToListAsync();
            // Bá»™ lá»c trĂªn DĂ’NG.
            if (!string.IsNullOrWhiteSpace(vin)) { var k = vin.Trim().ToUpperInvariant(); dtls = dtls.Where(x => (x.VIN ?? "").ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(dlrContractNo)) { var k = dlrContractNo.Trim().ToUpperInvariant(); dtls = dtls.Where(x => (x.DlrContractNo ?? "").ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(roStatus)) dtls = dtls.Where(x => x.ROStatus == roStatus.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(ctrCarId)) { var k = ctrCarId.Trim().ToUpperInvariant(); dtls = dtls.Where(x => (x.CtrCarId ?? "").ToUpperInvariant().Contains(k)).ToList(); }

            // đŸ”´ `inner join Car_VIN` sau `left join` â‡’ dĂ²ng cĂ³ VIN chÆ°a khai bá»‹ LOáº I, vĂ  yĂªu cáº§u khĂ´ng cĂ²n dĂ²ng nĂ o
            //    cÅ©ng biáº¿n máº¥t khá»i káº¿t quáº£.
            var vinKeys = dtls.Where(x => x.VIN != null).Select(x => x.VIN!).Distinct().ToList();
            var carsVin = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vinKeys.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var knownVins = carsVin.Select(c => c.VIN).ToHashSet();
            var droppedNoCarVin = dtls.Count(x => x.VIN == null || !knownVins.Contains(x.VIN));
            dtls = dtls.Where(x => x.VIN != null && knownVins.Contains(x.VIN)).ToList();
            var keptReqIds = dtls.Select(x => x.DlrPdiReqId).ToHashSet();
            var droppedReqNoLine = reqs.Count(r => !keptReqIds.Contains(r.Id));
            reqs = reqs.Where(r => keptReqIds.Contains(r.Id)).ToList();

            // PhĂ¢n trang `identity(bigint,0,1) MyIdxSeq` trĂªn `distinct DlrPDIReqNo`, `order by dpr.DlrPDIReqNo`.
            var orderedNos = reqs.Select(r => r.DlrPdiReqNo).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            var myCount = orderedNos.Count;
            var pageNos = orderedNos.Skip(start).Take(count).ToHashSet();
            reqs = reqs.Where(r => pageNos.Contains(r.DlrPdiReqNo)).ToList();
            var pageReqIds = reqs.Select(r => r.Id).ToHashSet();
            dtls = dtls.Where(x => pageReqIds.Contains(x.DlrPdiReqId)).ToList();

            // `#tblDLS_Deal`: giao dá»‹ch bĂ¡n cá»§a cĂ¡c VIN trong trang â€” đŸ”´ **chá»‰ `dd.FlagInitDeal = '0'`**.
            var pageVins = dtls.Select(x => x.VIN!).Distinct().ToList();
            var dealLines = await (
                from f in db.DealerDealDetails.Where(f => f.OrgId == t.OrgId && pageVins.Contains(f.CarId))
                join z in db.DealerDeals.Where(z => z.OrgId == t.OrgId && z.FlagInitDeal == "0") on f.DealId equals z.Id
                select new { VIN = f.CarId, z.DealNo, z.DealDate, z.SalesType, z.DealerCode, z.DealerCodeBuyer }).ToListAsync();

            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync();
            var ctrDtls = await db.DlrContractDetails.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var custs = await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).Select(c => new { c.CustomerCode, c.FullName, c.DealerCode }).ToListAsync();

            var items = dtls.Select(x =>
            {
                var r = reqs.First(z => z.Id == x.DlrPdiReqId);
                var cv = carsVin.First(c => c.VIN == x.VIN);
                var mo = models.FirstOrDefault(m => m.ModelCode == cv.ModelCode);
                var sp = specs.FirstOrDefault(s => s.SpecCode == cv.SpecCode);
                var co = colors.FirstOrDefault(c => c.ModelCode == cv.ModelCode && c.ColorCode == cv.ColorCode);
                var dcd = ctrDtls.FirstOrDefault(z => z.DlrContractNo == x.DlrContractNo
                                                      && z.ModelCode == cv.ModelCode && z.SpecCode == cv.SpecCode && z.ColorCode == cv.ColorCode);
                var anyDeal = dealLines.FirstOrDefault(d => d.VIN == x.VIN);
                // đŸ”´ `DealNo`/`DealDate` chá»‰ láº¥y giao dá»‹ch cĂ³ **`dd.DealerCodeBuyer is null`** â€” tá»©c **bĂ¡n Láºº**,
                //    loáº¡i giao dá»‹ch bĂ¡n buĂ´n ÄLâ†’ÄL; cĂ²n `SalesType`/`DealerCode` KHĂ”NG cĂ³ Ä‘iá»u kiá»‡n Ä‘Ă³.
                var retailDeal = dealLines.FirstOrDefault(d => d.VIN == x.VIN && string.IsNullOrEmpty(d.DealerCodeBuyer));
                var cust = custs.FirstOrDefault(c => c.DealerCode == r.DealerCode);
                return new
                {
                    r.DlrPdiReqNo, dlrPDIReqStatus = r.Status, r.DealerCode, r.CreatedAt, r.CreatedBy,
                    r.ApprovedDate, r.ApprovedBy, r.FlagAccessory, r.Remark,
                    x.VIN, x.DlrContractNo, x.CtrCarId, x.RONo, x.ROCreatedDate, x.ROStatus, x.DlrPDIReqDtlStatus,
                    cvVIN = cv.VIN, cvSerialNo = cv.SerialNo, cvSpecCode = cv.SpecCode, mcsSpecDescription = sp?.SpecDesc,
                    cvModelCode = cv.ModelCode, mcmModelName = mo?.ModelName, cvColorCode = cv.ColorCode,
                    mccColorNameVN = co is null ? null : $"{co.ColorExtNameVN}/{co.ColorIntNameVN}",   // `concat(â€¦,'/',â€¦)`
                    cvActualSpec = cv.ActualSpec,
                    ddcCustomerCode = cust?.CustomerCode, ddcFullName = cust?.FullName,
                    dcdDlvExpectedDate = dcd?.DlvExpectedDate,
                    flagDealNo = anyDeal is null ? "0" : "1",       // `IsNull((select top 1 '1' â€¦), 0)`
                    salesType = anyDeal?.SalesType, dealerCodeOfDeal = anyDeal?.DealerCode,
                    dealNo = retailDeal?.DealNo, dealDate = retailDeal?.DealDate
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                rowShape = "Má»˜T báº£n ghi = Má»˜T DĂ’NG XE cá»§a yĂªu cáº§u PDI",
                filterShapes = "LIKE: DlrPDIReqNo/VIN/DlrContractNo/CtrCarId Â· '=': DealerCode/DlrPDIReqStatus/ROStatus Â· khoáº£ng: CreatedDate",
                dealNoRule = "DealNo/DealDate chá»‰ láº¥y giao dá»‹ch cĂ³ DealerCodeBuyer rá»—ng (bĂ¡n Láºº); SalesType/DealerCode khĂ´ng cĂ³ Ä‘iá»u kiá»‡n Ä‘Ă³",
                droppedByDealerJoin, droppedNoCarVin, droppedReqNoLine,
                droppedNote = "inner join Car_VIN sau left join â‡’ dĂ²ng VIN chÆ°a khai VĂ€ yĂªu cáº§u khĂ´ng cĂ²n dĂ²ng nĂ o Ä‘á»u bá»‹ loáº¡i (Ä‘Ăºng nguá»“n)"
            });
        }).RequireAuthorization();

        // ===== đŸ”´đŸ”´đŸ”´ #743 `DlrPDIRequest_Get_FromDMSSales` / `_GetWH_FromDMSSales` â€” Cá»”NG KĂ‰O YĂU Cáº¦U PDI Tá»ª DMS SALES =====
        // `BizCarSv.DMSSales.cs` :19-177 md5 `a5a77066` (144 dĂ²ng active) vĂ  :178-335 md5 `92dffb61` (146 dĂ²ng).
        // Cáº£ hai **khĂ´ng cháº¡y má»™t cĂ¢u SQL nĂ o** (`SaveData`/`ExecNonQuery`/`ExecQuery` = 0/0/0) â€” chĂºng lĂ  **proxy**
        // gá»i web service DMS Sales `WSHTC64.DlrPDIRequest_Get_OS` / `â€¦_GetWH_OS` rá»“i bĂª nguyĂªn hai báº£ng
        // `Dlr_PDIRequest` + `Dlr_PDIRequestDtl` vá». Diff hai báº£n = **Ä‘Ăºng 4 cá»¥m**: tĂªn hĂ m Â· mĂ£ lá»—i Â· tĂªn method WS
        // (`_Get_OS` vs `_GetWH_OS`) Â· `bNeedTransaction_Main` **false vs true**.
        //
        // đŸ”´đŸ”´đŸ”´ **`catch` NUá»T Lá»–I Rá»’I ÄI THáº²NG VĂ€O NHĂNH "Return Good"**
        //   `catch (Exception ex) { TUtils.CProcessException.Process(ref mdsFinal, ex, â€¦); }` â€” **khĂ´ng `throw` láº¡i**,
        //   vĂ  ngay sau khá»‘i `try/catch` lĂ  `// Return Good:` â†’ `mdsFinal.AcceptChanges(); return mdsFinal;`.
        //   â‡’ DMS Sales **cháº¿t, treo, Ä‘á»•i schema hay tráº£ lá»—i** thĂ¬ hĂ m váº«n **tráº£ vá» bĂ¬nh thÆ°á»ng**, chá»‰ khĂ¡c lĂ 
        //     **khĂ´ng cĂ³ báº£ng dá»¯ liá»‡u nĂ o**. Client nĂ o khĂ´ng tá»± gá»i `HasError` sáº½ Ä‘á»c thĂ nh **"Ä‘áº¡i lĂ½ khĂ´ng cĂ³
        //     yĂªu cáº§u PDI nĂ o"** â€” tá»©c **im láº·ng biáº¿n sá»± cá»‘ há»‡ thá»‘ng thĂ nh káº¿t quáº£ rá»—ng há»£p lá»‡** (há» #710/#736).
        //   đŸ”´ **Tinh vi hÆ¡n**: chĂ­nh hĂ m nĂ y **cĂ³** guard `if (CMyDataSet.HasError(mds_DMSSale)) throw CMyException.Raise(â€¦_01)`,
        //     nhÆ°ng guard Ä‘Ă³ náº±m **BĂN TRONG `try`** â‡’ cĂº `throw` cá»§a nĂ³ **rÆ¡i vĂ o Ä‘Ăºng cĂ¡i `catch` Ä‘ang nuá»‘t**.
        //     â‡’ guard khĂ´ng lĂ m hĂ m tháº¥t báº¡i, nĂ³ chá»‰ **ghi thĂªm mĂ£ lá»—i vĂ o log**. ÄĂ¢y lĂ  dáº¡ng thá»© SĂU cá»§a
        //     "guard váº¯ng máº·t" (ná»‘i tiáº¿p nÄƒm dáº¡ng á»Ÿ #736): **guard Ä‘áº§y Ä‘á»§, Ä‘Ăºng chá»—, nhÆ°ng bá»‹ `catch` cá»§a chĂ­nh hĂ m vĂ´ hiá»‡u hoĂ¡.**
        //
        // đŸ”´đŸ”´ **`Timeout = 123456000` â€” 123.456.000 ms â‰ˆ 34,3 GIá»œ**: Ä‘Ă¢y khĂ´ng pháº£i háº¡n chá» mĂ  lĂ  "khĂ´ng bao giá» háº¿t giá»",
        //   vĂ  con sá»‘ lĂ  **dĂ£y gĂµ bá»«a 1-2-3-4-5-6** chá»© khĂ´ng pháº£i má»™t giĂ¡ trá»‹ Ä‘Æ°á»£c cĂ¢n nháº¯c. Má»™t request DMS Sales treo sáº½
        //   **giá»¯ luá»“ng IIS suá»‘t hÆ¡n má»™t ngĂ y**; vĂ i request nhÆ° váº­y lĂ  Ä‘á»§ lĂ m cáº¡n pool. Cá»™ng vá»›i lá»—i nuá»‘t á»Ÿ trĂªn: ngÆ°á»i dĂ¹ng
        //   **khĂ´ng tháº¥y lá»—i, chá»‰ tháº¥y mĂ n hĂ¬nh quay mĂ£i**.
        //
        // đŸ”´ **`Rows[0]` KHĂ”NG KIá»‚M Rá»–NG NGAY TRONG NHĂNH Xá»¬ LĂ Lá»–I** (há» #411):
        //   `mds_DMSSale.Tables["c_K_DT_SysInfo"].**Rows[0]**["ErrorCode"]` â€” náº¿u DMS Sales tráº£ vá» DataSet lá»—i mĂ  thiáº¿u
        //   báº£ng `c_K_DT_SysInfo` hoáº·c báº£ng rá»—ng thĂ¬ dĂ²ng nĂ y nĂ©m `NullReference`/`IndexOutOfRange`, **Ä‘Ă¨ máº¥t lá»—i gá»‘c**,
        //   rá»“i láº¡i bá»‹ `catch` nuá»‘t â‡’ mĂ£ lá»—i tháº­t cá»§a DMS Sales **khĂ´ng bao giá» tá»›i Ä‘Æ°á»£c log**.
        // đŸ”´ Hai báº£ng láº¥y theo tĂªn cá»©ng `Tables["Dlr_PDIRequest"]` / `["Dlr_PDIRequestDtl"]` **khĂ´ng kiá»ƒm null** â‡’ DMS Sales
        //   Ä‘á»•i tĂªn báº£ng lĂ  NRE â‡’ cÅ©ng bá»‹ nuá»‘t â‡’ **rá»—ng im láº·ng**. Ba lá»—i trĂªn **cá»™ng dá»“n vá» cĂ¹ng má»™t triá»‡u chá»©ng**.
        // âª **Ă‚M TĂNH â€” `bNeedTransaction_Main` false/true lá»‡ch nhau KHĂ”NG gĂ¢y háº¡i á»Ÿ Ä‘Ă¢y**: khĂ¡c #742, hai hĂ m nĂ y
        //   **khĂ´ng ghi gĂ¬**, nĂªn báº£n `false` chá»‰ lĂ  láº¡c khuĂ´n chá»© khĂ´ng máº¥t kháº£ nÄƒng rollback. Ghi ra Ä‘á»ƒ lÆ°á»£t sau khá»i
        //   bĂ¡o trĂ¹ng â€” vĂ  Ä‘á»ƒ tháº¥y **cĂ¹ng má»™t dáº¥u hiá»‡u cĂ³ thá»ƒ lĂ  bug á»Ÿ hĂ m nĂ y, vĂ´ háº¡i á»Ÿ hĂ m kia**: pháº£i xĂ©t theo cĂ³ ghi hay khĂ´ng.
        // đŸ“Œ Mini **khĂ´ng cĂ³** káº¿t ná»‘i DMS Sales tháº­t â‡’ endpoint dÆ°á»›i Ä‘Ă¢y phá»¥c vá»¥ Ä‘Ăºng **hĂ¬nh dáº¡ng há»£p Ä‘á»“ng** (hai báº£ng
        //   `Dlr_PDIRequest` + `Dlr_PDIRequestDtl`) tá»« dá»¯ liá»‡u Mini vĂ  **nĂ³i tháº³ng** lĂ  khĂ´ng gá»i DMS Sales â€” KHĂ”NG bá»‹a
        //   má»™t táº§ng proxy giáº£ (cĂ¹ng nguyĂªn táº¯c "ghi Ná»¢ thay vĂ¬ bá»‹a dá»¯ liá»‡u" á»Ÿ #738).
        // ===== đŸ”´đŸ”´ #746 `GetMstDealer_FromDMSsales` / `GetMstCarModel_FromDMSsales` â€” KĂ‰O DANH Má»¤C Tá»ª DMS SALES =====
        // `BizCarSv.Report.Special.Warranty.cs` :49-185 md5 `edf285c2` Â· :186-334 md5 `0919dd43`. CĂ¹ng há» #743:
        // proxy gá»i `WSHTC64.MstDealerGetAll_ForDMSDV` / `MstCarModelGetAll_ForDMSDV`, **khĂ´ng ghi CSDL nĂ o**
        // (`_dbMain` chá»‰ cĂ³ `LogUserId` + `BeginTransaction`).
        //
        // đŸ”´đŸ”´ **TINH CHá»ˆNH PHĂT HIá»†N #743 Vá»€ `Timeout = 123456000` â€” KHĂ”NG PHáº¢I SÆ  SUáº¤T Má»˜T CHá»–**:
        //   á» #743 tĂ´i mĂ´ táº£ nĂ³ nhÆ° "dĂ£y gĂµ bá»«a" cá»§a riĂªng hĂ m Ä‘Ă³. Äáº¿m láº¡i toĂ n `TERP.BizCarSv`:
        //     `grep -rhoE "Timeout = [0-9]+" --include=*.cs . | sort | uniq -c` â‡’ **39 láº§n, Táº¤T Cáº¢ Ä‘á»u lĂ  `123456000`**,
        //     **khĂ´ng má»™t ngoáº¡i lá»‡ nĂ o**. â‡’ ÄĂ¢y lĂ  **háº±ng sá»‘ máº·c Ä‘á»‹nh cá»§a cáº£ táº§ng**, Ä‘Æ°á»£c sao chĂ©p 39 láº§n, chá»© khĂ´ng pháº£i
        //     má»™t ngÆ°á»i gĂµ bá»«a má»™t láº§n. Há»‡ quáº£ thá»±c táº¿ **náº·ng hÆ¡n** chá»© khĂ´ng nháº¹ Ä‘i: má»i cá»•ng ra DMS Sales Ä‘á»u
        //     "khĂ´ng bao giá» háº¿t giá»" (`34,3 giá»), vĂ  sá»­a Ä‘Ăºng pháº£i sá»­a **cáº£ 39 chá»—** chá»© khĂ´ng vĂ¡ má»™t hĂ m.
        //   đŸ“Œ ÄĂ¢y lĂ  láº§n Ă¡p luáº­t "ghi anti-pattern láº§n thá»© ba trá»Ÿ Ä‘i thĂ¬ Ä‘i tĂ¬m má»™t hĂ m lĂ m ÄĂNG" â€” vĂ  káº¿t quáº£ lĂ 
        //     **khĂ´ng tĂ¬m Ä‘Æ°á»£c hĂ m nĂ o lĂ m Ä‘Ăºng**. Ghi láº¡i káº¿t quáº£ tĂ¬m kiáº¿m Ă¢m tĂ­nh Ä‘Ă³ thay vĂ¬ im láº·ng.
        //
        // đŸ”´đŸ”´ **CĂ™NG Má»˜T WEB SERVICE, HAI HĂ€M GIáº¢I MĂƒ KHĂC NHAU** (nghi váº¥n cĂ³ cÆ¡ sá»Ÿ, chÆ°a káº¿t luáº­n):
        //     `GetMstDealerâ€¦`  â†’ `TERP.Utils.CUtils.**MyDSDecodeForOSSale**(mds_DMSSale)`
        //     `GetMstCarModelâ€¦`â†’ `TERP.Utils.CUtils.**MyDSDecode**(mds_DMSSale)`
        //   Hai hĂ m dĂ¹ng **chung** `WSDMSSale.WSHTC64` vĂ  **chung** `_strConfig_DMSSale_Url` â‡’ cĂ¹ng má»™t Ä‘á»‘i tĂ¡c, cĂ¹ng má»™t
        //   kiá»ƒu Ä‘Ă³ng gĂ³i. Má»™t trong hai lá»‘i giáº£i mĂ£ pháº£i sai, **trá»« khi** DMS Sales cá»‘ Ă½ mĂ£ hoĂ¡ hai báº£ng theo hai cĂ¡ch.
        //   CĂ¡ch kiá»ƒm chá»©ng khi cĂ³ mĂ´i trÆ°á»ng tháº­t: gá»i cáº£ hai, Ä‘áº¿m `Tables["Mst_CarModel"].Rows.Count`; náº¿u báº£ng model
        //   vá» **rá»—ng hoáº·c cá»™t lá»‡ch** trong khi báº£ng dealer bĂ¬nh thÆ°á»ng thĂ¬ `MyDSDecode` lĂ  bĂªn sai. **Ghi Ná»¢**, khĂ´ng Ä‘oĂ¡n.
        //
        // đŸ”´ **HAI THáº¾ Há»† KHUĂ”N Náº°M Ká»€ NHAU** (giá»‘ng #742): `GetMstDealer` dĂ¹ng khuĂ´n Má»I (`ProcessBizReq` /
        //   `ProcessBizReturn` / `bNeedTransaction_**Main**` / `dtimeSys`); `GetMstCarModel` ngay dÆ°á»›i váº«n dĂ¹ng khuĂ´n CÅ¨
        //   (`_log.WriteLogAsync` thá»§ cĂ´ng + `myUtils_ValidateId` + `bNeedTransaction`). â‡’ hĂ m dÆ°á»›i **chÆ°a Ä‘Æ°á»£c nĂ¢ng**.
        //   KĂ¨m nhĂ£n comment sai `// strAppU**Part**Code` cho tham sá»‘ `strPartnerUserCode` â€” dáº¥u vĂ¢n tay chĂ©p khá»‘i (há» #744/#745).
        // đŸ”´ **`catch` láº¡i nuá»‘t lá»—i rá»“i Ä‘i tiáº¿p** y nhÆ° #743, vĂ  guard `HasError` + `throw` láº¡i náº±m **trong `try`** â‡’
        //   dáº¡ng thá»© SĂU cá»§a "guard váº¯ng máº·t" láº·p láº§n thá»© hai. CĂ¹ng `Tables["c_K_DT_SysInfo"].Rows[0]` khĂ´ng kiá»ƒm rá»—ng.
        // âª **Ă‚M TĂNH â€” `Return Good` má»™t bĂªn `RollbackSafety`, má»™t bĂªn `CommitSafety`**: khĂ¡c nhau nhÆ°ng **vĂ´ háº¡i**,
        //   vĂ¬ cáº£ hai hĂ m khĂ´ng ghi gĂ¬. CĂ¹ng dáº¥u hiá»‡u, káº¿t luáº­n khĂ¡c #742 â€” váº«n pháº£i xĂ©t "hĂ m nĂ y cĂ³ ghi khĂ´ng" trÆ°á»›c.
        // âª **Ă‚M TĂNH â€” dĂ²ng `//Url = @"http://14.238.1.12:11208/Test.DMS.HTC.Sales.WH.WS/WSHTC.asmx"` bá»‹ comment**:
        //   cĂ³ dĂ²ng active thay tháº¿ ngay trĂªn (`Url = _strConfig_DMSSale_Url`) â‡’ **Ä‘Ăºng luáº­t port dĂ²ng ACTIVE**, khĂ´ng pháº£i
        //   tĂ­nh nÄƒng cháº¿t. Ghi ra vĂ¬ nĂ³ Ä‘á»ƒ lá»™ **IP + cá»•ng + tĂªn site ná»™i bá»™** ngay trong mĂ£ nguá»“n.
        // đŸ“Œ Mini khĂ´ng cĂ³ káº¿t ná»‘i DMS Sales â‡’ endpoint dÆ°á»›i Ä‘Ă¢y phá»¥c vá»¥ Ä‘Ăºng hĂ¬nh dáº¡ng há»£p Ä‘á»“ng tá»« dá»¯ liá»‡u Mini vĂ 
        //   nĂ³i tháº³ng Ä‘iá»u Ä‘Ă³ (nguyĂªn táº¯c "ghi Ná»¢ thay vĂ¬ bá»‹a" â€” #738/#743).
        app.MapGet("/api/masterdata/from-dmssales", async (AppDbContext db, ITenantContext t, string? what) =>
        {
            var w = (what ?? "dealer").Trim().ToLowerInvariant();
            if (w != "dealer" && w != "carmodel") return Results.BadRequest(new { error = "what pháº£i lĂ  dealer hoáº·c carmodel." });
            object payload;
            if (w == "dealer")
            {
                var rows = await db.Dealers.Where(x => x.OrgId == t.OrgId)
                    .OrderBy(x => x.DealerCode).Take(2000)
                    .Select(x => new { x.DealerCode, x.DealerName, x.BUCode, x.ProvinceCode, x.Address }).ToListAsync();
                payload = new { table = "Mst_Dealer", count = rows.Count, rows };
            }
            else
            {
                var rows = await db.CarModelStds.Where(x => x.OrgId == t.OrgId)
                    .OrderBy(x => x.Id).Take(2000).AsNoTracking().ToListAsync();
                payload = new { table = "Mst_CarModel", count = rows.Count, rows };
            }
            return Results.Ok(new
            {
                what = w, data = payload,
                sourceTimeoutMs = 123456000,
                sourceTimeoutIsLayerWide = "dem toan TERP.BizCarSv: 39/39 cho deu la 123456000, khong mot ngoai le => hang so mac dinh ca tang, khong phai so suat mot cho",
                sourceDecoderMismatch = "GetMstDealer dung MyDSDecodeForOSSale con GetMstCarModel dung MyDSDecode tren CUNG mot WS => NO, can moi truong that de xac minh",
                sourceSwallowsWsFailure = "catch khong throw lai va guard HasError nam trong try => giong het #743",
                notProxiedHere = "Mini khong goi WS DMS Sales; du lieu lay tu chinh Mini, chi giu dung hinh dang hop dong",
            });
        }).RequireAuthorization();

        app.MapGet("/api/dlrpdirequests/from-dmssales", async (AppDbContext db, ITenantContext t, string? dealer, string? scope) =>
        {
            var wh = string.Equals(scope, "wh", StringComparison.OrdinalIgnoreCase);
            var q = db.DlrPdiRequests.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            var heads = await q.OrderByDescending(p => p.Id).Take(500).AsNoTracking().ToListAsync();
            var ids = heads.Select(h => h.Id).ToList();
            var lines = await db.DlrPdiRequestDetails.Where(c => c.OrgId == t.OrgId && ids.Contains(c.DlrPdiReqId))
                .Select(c => new { c.DlrPdiReqId, c.RONo, c.ROCreatedDate, c.ROStatus, c.DlrPDIReqDtlStatus }).ToListAsync();
            return Results.Ok(new
            {
                scope = wh ? "GetWH_OS" : "Get_OS",
                Dlr_PDIRequest = heads.Select(h => new { h.DlrPdiReqNo, h.DealerCode, h.Status, h.CreatedAt, h.DoneAt }),
                Dlr_PDIRequestDtl = lines,
                // Ba cá» dÆ°á»›i giá»¯ nguyĂªn phĂ¡t hiá»‡n #743 Ä‘á»ƒ khĂ´ng ai Ä‘á»c endpoint nĂ y mĂ  tÆ°á»Ÿng nguá»“n Ä‘Ă£ an toĂ n.
                sourceSwallowsWsFailure = "catch(...) khong throw lai va di thang vao nhanh Return Good => DMS Sales chet van tra ve RONG hop le",
                sourceGuardDisabledByOwnCatch = "guard HasError + throw nam TRONG try nen roi vao dung cai catch dang nuot => chi ghi log, khong lam ham that bai",
                sourceTimeoutMs = 123456000,
                notProxiedHere = "Mini khong goi WS DMS Sales; du lieu lay tu chinh Mini, chi giu dung hinh dang hop dong 2 bang",
            });
        }).RequireAuthorization();

        app.MapGet("/api/dlrpdirequests", async (AppDbContext db, ITenantContext t, string? status, string? dealer) =>
        {
            var q = db.DlrPdiRequests.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            {
                p.DlrPdiReqNo, p.DealerCode, p.Status, p.CreatedAt, p.CreatedDate, p.CreatedBy, p.DoneAt,
                p.ApprovedDate, p.ApprovedBy, p.Remark, p.FlagAccessory,   // #Round129 Â§12
                cars = db.DlrPdiRequestDetails.Count(c => c.OrgId == t.OrgId && c.DlrPdiReqId == p.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dlrpdirequests", async (DlrPdiRequestDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            // ===== #B15 PORT Láº I 1:1 `DlrPDIRequestCreate` (FrmNewDlr_PDIRequest / â€¦2) =====
            // Trace: `Dlr_PDIRequestService.DlrPDIRequestCreate` (:45) â†’ WS `DlrPDIRequestCreate`
            //   (`WSHTC.asmx.cs:84744`) â†’ `_biz.DlrPDIRequestCreate` (`Biz.HTC.WH.DlrPDIRequest.cs:1438`, **Vá» Bá»ŒC**)
            //   â†’ **`DlrPDIRequestCreateX_New20230306`** (`:584`) â€” SQL/guard tháº­t á»Ÿ Ä‘Ă¢y.
            // đŸ”´ KHOĂ DĂ’NG SAI á» PORT CÅ¨: nguá»“n khoĂ¡ theo **VIN** (`strKeyDetail = "|{VIN}|"`, :673) vĂ  báº¯t buá»™c
            //    `DlrContractNo` + `CtrCarId`; `RONo`/`ROCreatedDate` nguá»“n gĂ¡n **DBNull lĂºc táº¡o** (:840-841),
            //    `ROStatus` khá»Ÿi táº¡o báº±ng literal **"NORE"**. Port cÅ© **báº¯t buá»™c RONo** vĂ  dĂ¹ng nĂ³ lĂ m khoĂ¡ â‡’
            //    khĂ´ng thá»ƒ táº¡o yĂªu cáº§u Ä‘Ăºng nghiá»‡p vá»¥, vĂ  khĂ´ng lÆ°u VIN/há»£p Ä‘á»“ng/xe-há»£p-Ä‘á»“ng.
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "DlrPDIRequestCreate_InvalidDealerCode" });
            var cars = (dto.Cars ?? dto.Details ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.VIN)).ToList();
            // `..._TableDetailBeBlank`
            if (cars.Count == 0) return Results.BadRequest(new { error = "DlrPDIRequestCreate_TableDetailBeBlank" });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var no = "PDIR" + now.ToString("yyMMddHHmmss");
            // `if (strDlrPDIReqNo.Length < TConst.HTCConst.MinLengthCode)` â‡’ **5** (Const.Main.cs:322)
            if (no.Length < 5) return Results.BadRequest(new { error = "DlrPDIRequestCreate_InvalidDlrPDIReqNo" });
            var dealerCode = dto.DealerCode.Trim().ToUpperInvariant();

            if (await db.Dealers.AnyAsync(x => x.OrgId == t.OrgId))
            {
                var dealer = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealerCode);
                if (dealer is null) return Results.BadRequest(new { error = "CommonAppData_DealerNotFound", dealer = dealerCode });
                if ((dealer.FlagActive ?? dealer.Status) == "0") return Results.BadRequest(new { error = "CommonAppData_DealerNotActive", dealer = dealerCode });
            }

            // `..._DuplicateKeyDetail` â€” khoĂ¡ lĂ  **VIN**, khĂ´ng pháº£i RONo.
            var dupVin = cars.GroupBy(r => r.VIN!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupVin != null) return Results.BadRequest(new { error = "DlrPDIRequestCreate_DuplicateKeyDetail", vin = dupVin.Key });
            // `..._DuplicateCtrCarId`
            var dupCtr = cars.Where(r => !string.IsNullOrWhiteSpace(r.CtrCarId))
                .GroupBy(r => r.CtrCarId!.Trim()).FirstOrDefault(g => g.Count() > 1);
            if (dupCtr != null) return Results.BadRequest(new { error = "DlrPDIRequestCreate_DuplicateCtrCarId", ctrCarId = dupCtr.Key });

            var vinKeys = cars.Select(r => r.VIN!.Trim().ToUpperInvariant()).ToList();
            var vinMasters = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && vinKeys.Contains(x.VIN))
                .Select(x => new { x.VIN, x.ModelCode, x.SpecCode, x.ColorCode }).ToListAsync();
            // `Car_Car_CheckDB(..., strCDODConfirmStatusListToCheck = TConst.Stage.Finished)` â€” "Äáº¡i lĂ½ pháº£i Ä‘Ă£ Nháº­p xe."
            var confirmedVins = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && x.ConfirmStatus == "F" && vinKeys.Contains(x.Vin))
                .Select(x => x.Vin).ToListAsync()).ToHashSet();
            var ctrCars = await db.DlrContractCars.Where(x => x.OrgId == t.OrgId).ToListAsync();
            var ctrDtls = await db.DlrContractDetails.Where(x => x.OrgId == t.OrgId).ToListAsync();

            var hasVinMasters = await db.CarVinMasters.AnyAsync(x => x.OrgId == t.OrgId);
            foreach (var r in cars)
            {
                var v = r.VIN!.Trim().ToUpperInvariant();
                if (hasVinMasters)
                {
                    var m = vinMasters.FirstOrDefault(x => x.VIN == v);
                    if (m is null) return Results.BadRequest(new { error = "CommonAppData_CarNotFound", vin = v });
                    if (confirmedVins.Count > 0 && !confirmedVins.Contains(v)) return Results.BadRequest(new { error = "DlrPDIRequestCreate_CarNotConfirmed", vin = v });
                    if (!string.IsNullOrWhiteSpace(r.DlrContractNo))
                    {
                        var inCtr = ctrDtls.Any(x => x.DlrContractNo == r.DlrContractNo!.Trim()
                                                     && x.ModelCode == m.ModelCode && x.SpecCode == m.SpecCode && x.ColorCode == m.ColorCode);
                        if (!inCtr) return Results.BadRequest(new { error = "DlrPDIRequestCreate_InputDetailNotInDlrContract", vin = v, dlrContractNo = r.DlrContractNo });
                    }
                }
                if (!string.IsNullOrWhiteSpace(r.CtrCarId))
                {
                    var cc = ctrCars.FirstOrDefault(x => (r.DlrContractNo == null || x.DlrContractNo == r.DlrContractNo.Trim()) && x.CtrCarId == r.CtrCarId!.Trim());
                    if (cc is null) return Results.BadRequest(new { error = "Dlr_ContractCar_CheckDB_ContractCarNotFound", ctrCarId = r.CtrCarId });
                    if (cc.FlagCancel != "0") return Results.BadRequest(new { error = "Dlr_ContractCancel_CheckDB_FlagCancelNotMatched", ctrCarId = r.CtrCarId });
                    if (cc.FlagDelivery != "0") return Results.BadRequest(new { error = "Dlr_ContractCancel_CheckDB_FlagDeliveryNotMatched", ctrCarId = r.CtrCarId });
                }
            }

            // Äáº§u yĂªu cáº§u (`dt_Dlr_PDIRequest`, :806-820): Approved* Ä‘á»ƒ **NULL**, tráº¡ng thĂ¡i **"O"** (Open).
            var remark = dto.Remark ?? dto.Remarks;
            var p = new DlrPdiRequest
            {
                OrgId = t.OrgId, DlrPdiReqNo = no, DealerCode = dealerCode, Status = "O",
                CreatedAt = now, CreatedDate = dto.CreatedDate ?? dto.RequestDate ?? now, CreatedBy = who, ApprovedDate = null, ApprovedBy = null,
                FlagAccessory = dto.FlagAccessory, Remark = remark
            };
            db.DlrPdiRequests.Add(p); await db.SaveChangesAsync();
            foreach (var r in cars)
                db.DlrPdiRequestDetails.Add(new DlrPdiRequestDetail
                {
                    OrgId = t.OrgId, DlrPdiReqId = p.Id,
                    VIN = r.VIN!.Trim().ToUpperInvariant(),
                    DlrContractNo = r.DlrContractNo?.Trim(), CtrCarId = r.CtrCarId?.Trim(),
                    RONo = r.RONo, ROCreatedDate = r.ROCreatedDate,
                    ROFinishedDate = r.ROFinishedDate,
                    ROStatus = "NORE",                       // literal cá»§a nguá»“n: NotResponding
                    DlrPDIReqDtlStatus = "O",
                    DealNo = r.DealNo,
                    DealDate = r.DealDate,
                    SalesType = r.SalesType,
                    DealerCode = dealerCode,
                    FlagDealNo = r.FlagDealNo ?? "0",
                    FlagDlrContractNo = r.FlagDlrContractNo ?? "0",
                    CreatedDate = r.CreatedDate ?? now,
                    CreatedBy = r.CreatedBy ?? who
                });
            await db.SaveChangesAsync();
            return Results.Created($"/api/dlrpdirequests/{p.DlrPdiReqNo}", new { dlrPdiReqNo = p.DlrPdiReqNo, cars = cars.Count, status = p.Status, p.FlagAccessory, p.CreatedDate, p.CreatedBy,
                rowKey = "VIN (khoĂ¡ dĂ²ng cá»§a nguá»“n), KHĂ”NG pháº£i RONo â€” RONo/ROCreatedDate Ä‘á»ƒ NULL, ROStatus='NORE'" });
        }).RequireAuthorization();


        app.MapGet("/api/dlrpdirequests/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.DlrPdiRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrPdiReqNo == no);
            if (p is null) return Results.NotFound(new { error = "CommonAppData_PDIRequestNotFound", no });
            return Results.Ok(new
            {
                p.DlrPdiReqNo, p.DealerCode, p.Status, p.CreatedAt, p.CreatedDate, p.CreatedBy, p.DoneAt,
                p.ApprovedDate, p.ApprovedBy, p.Remark, p.FlagAccessory
            });
        }).RequireAuthorization();


        app.MapGet("/api/dlrpdirequests/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.DlrPdiRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrPdiReqNo == no);
            if (p is null) return Results.NotFound(new { error = "CommonAppData_PDIRequestNotFound", no });
            var lines = await db.DlrPdiRequestDetails.Where(c => c.OrgId == t.OrgId && c.DlrPdiReqId == p.Id)
                .Select(c => new
                {
                    c.VIN, c.CtrCarId, c.DlrContractNo, c.RONo, c.ROCreatedDate, c.ROFinishedDate, c.ROStatus, c.DlrPDIReqDtlStatus,
                    c.DealNo, c.DealDate, c.SalesType, c.DealerCode, c.FlagDealNo, c.FlagDlrContractNo,
                    c.CreatedDate, c.CreatedBy   // #Round129 Â§12
                }).ToListAsync();
            return Results.Ok(lines);
        }).RequireAuthorization();


        app.MapPost("/api/dlrpdirequests/{no}/request", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.DlrPdiRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrPdiReqNo == no);
            if (p is null) return Results.NotFound(new { error = "CommonAppData_PDIRequestNotFound", no });
            if (p.Status != "P") return Results.BadRequest(new { error = "CmApp_PDIRequest_DlrPDIReqStatusNotMatched", no, currentStatus = p.Status, requiredStatus = "P" });
            p.Status = "R";
            await db.SaveChangesAsync();
            return Results.Ok(new { p.DlrPdiReqNo, status = p.Status });
        }).RequireAuthorization();


        app.MapGet("/api/dlrpdirequests/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.DlrPdiRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrPdiReqNo == no);
            if (p is null) return Results.NotFound(new { error = "CommonAppData_PDIRequestNotFound", no });
            var cars = await db.DlrPdiRequestDetails.Where(c => c.OrgId == t.OrgId && c.DlrPdiReqId == p.Id)
                .Select(c => new {
                    c.VIN, c.CtrCarId, c.DlrContractNo, c.RONo, c.ROCreatedDate, c.ROFinishedDate, c.ROStatus, c.DlrPDIReqDtlStatus,
                    c.DealNo, c.DealDate, c.SalesType, c.DealerCode, c.FlagDealNo, c.FlagDlrContractNo,
                    c.CreatedDate, c.CreatedBy   // #Round129 Â§12
                }).ToListAsync();
            return Results.Ok(new { p.DlrPdiReqNo, p.DealerCode, p.Status, p.CreatedAt, p.CreatedDate, p.CreatedBy, p.DoneAt, p.ApprovedBy, p.ApprovedDate, p.Remark, p.FlagAccessory, count = cars.Count, cars });   // #1380 Â§12
        }).RequireAuthorization();


        // đŸ”´ DUYá»†T â€” `DlrPDIRequestApprove` (Biz.HTC.WH.DlrPDIRequest.cs:1735-1870). VĂ o tá»« **"P"**, ra **"A"**;
        // ghi `Remark`/`ApprovedDate`/`ApprovedBy` rá»“i **lan tráº¡ng thĂ¡i 'A' xuá»‘ng Má»ŒI dĂ²ng** (`DlrPDIReqDtlStatus`).
        // â ï¸ Port cÅ© gá»i bÆ°á»›c nĂ y lĂ  "complete" (Draftâ†’Done) â€” máº¥t háº³n ngá»¯ nghÄ©a DUYá»†T vĂ  cáº£ táº§ng tráº¡ng thĂ¡i dĂ²ng.
        // â ï¸ Nguá»“n KHĂ”NG cĂ³ tá»« chá»‘i/huá»· cho yĂªu cáº§u nĂ y.
        app.MapPost("/api/dlrpdirequests/{no}/approve", async (string no, DlrPdiApproveDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.DlrPdiRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrPdiReqNo == no);
            if (p is null) return Results.NotFound(new { error = "CommonAppData_PDIRequestNotFound", no });
            if (p.Status != "P") return Results.BadRequest(new { error = "CmApp_PDIRequest_DlrPDIReqStatusNotMatched", no, currentStatus = p.Status, requiredStatus = "P" });
            var now = DateTime.Now;
            p.Status = "A"; p.DoneAt = now; p.ApprovedDate = now;
            p.ApprovedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            p.Remark = dto?.Remark;
            var lines = await db.DlrPdiRequestDetails.Where(x => x.OrgId == t.OrgId && x.DlrPdiReqId == p.Id).ToListAsync();
            foreach (var l in lines) l.DlrPDIReqDtlStatus = "A";
            await db.SaveChangesAsync();
            return Results.Ok(new { p.DlrPdiReqNo, status = p.Status, statusName = "ÄĂ£ duyá»‡t", linesUpdated = lines.Count });
        }).RequireAuthorization();


        // đŸ”´ XOĂ â€” `DlrPDIRequestDelete` (1564-1735): guard header **"P"** (Ä‘Ă£ duyá»‡t thĂ¬ khĂ´ng xoĂ¡ Ä‘Æ°á»£c);
        // xoĂ¡ dĂ²ng rá»“i xoĂ¡ header. ÄĂ¢y lĂ  Ä‘Æ°á»ng DUY NHáº¤T Ä‘á»ƒ bá» má»™t yĂªu cáº§u â€” nguá»“n khĂ´ng cĂ³ huá»·/tá»« chá»‘i.
        app.MapDelete("/api/dlrpdirequests/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.DlrPdiRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrPdiReqNo == no);
            if (p is null) return Results.NotFound(new { error = "CommonAppData_PDIRequestNotFound", no });
            if (p.Status != "P") return Results.BadRequest(new { error = "CmApp_PDIRequest_DlrPDIReqStatusNotMatched", no, currentStatus = p.Status, requiredStatus = "P" });
            var lines = await db.DlrPdiRequestDetails.Where(x => x.OrgId == t.OrgId && x.DlrPdiReqId == p.Id).ToListAsync();
            db.DlrPdiRequestDetails.RemoveRange(lines);
            db.DlrPdiRequests.Remove(p);
            await db.SaveChangesAsync();
            return Results.Ok(new { no, linesDeleted = lines.Count });
        }).RequireAuthorization();


        // ===== Chi tiáº¿t tá» khai háº£i quan (CtTkhq/CT_TKHQ â€” port 1:1 FrmNewCT_TKHQ, DMSales.Foton) =====
        // #127 #Round127 CtTkhqs audit
        app.MapGet("/api/cttkhqs", async (AppDbContext db, ITenantContext t, string? port) =>
        {
            var query = db.CtTkhqs.Where(k => k.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(port)) query = query.Where(k => k.PortCode == port);
            var items = await query.OrderByDescending(k => k.Id).Take(500).Select(k => new
            {
                k.DeclarationNo, k.OpenDate, k.PortCode, k.Remark, k.TaxPaymentDate, k.CreatedAt,
                k.CreatedDate, k.CreatedBy, k.LogLUDateTime, k.LogLUBy,   // #127 #Round127 Â§12
                vins = db.CtTkhqVins.Count(v => v.OrgId == t.OrgId && v.CtTkhqId == k.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Sá»­a hĂ ng loáº¡t ngĂ y ná»™p thuáº¿ (port 1:1 FrmMngCT_TKHQ btnUpdateTaxPaymentDate_Click) â€” guard TaxPaymentDate >= OpenDate.
        // ===== #B26 PARITY `ContractTKHQUpdate_TaxPaymentDate_New20181119` (Biz.HTC.WH.cs:38199) =====
        // Trace twin LIVE: `FrmMngCT_TKHQ.cs:501` â†’ `salesSv.ContractTKHQUpdate_TaxPaymentDate(ds_Car_VIN)`
        //   â†’ WS (`WSHTC.asmx.cs:8794`) â†’ `_biz.ContractTKHQUpdate_TaxPaymentDate_New20181119`.
        //   KhoĂ¡ dĂ²ng cá»§a nguá»“n = **`DeclarationNo`** (`strKeyDetail = "|{DeclarationNo}|"`, `:38297`).
        // đŸ”´ Bá»N GUARD nguá»“n mĂ  port cÅ© THIáº¾U â€” vĂ  ba trong Ä‘Ă³ nguá»“n **NĂ‰M Lá»–I** cĂ²n port cÅ© **bá» qua im láº·ng**:
        //   Â· `..._DuplicateKeyDetail`   â€” trĂ¹ng `DeclarationNo` trong báº£ng gá»­i lĂªn
        //   Â· `..._InvalidOpenDate`      â€” TKHQ **chÆ°a cĂ³ ngĂ y má»Ÿ** (`OpenDate` rá»—ng) â‡’ cháº·n
        //   Â· `..._InvalidTaxPaymentDate`â€” ngĂ y ná»™p thuáº¿ Rá»–NG â‡’ cháº·n (port cÅ© `continue`, coi nhÆ° thĂ nh cĂ´ng)
        //   Â· `CT_TKHQ_CheckDB(Flag.Active)` â€” TKHQ khĂ´ng tá»“n táº¡i â‡’ **nĂ©m lá»—i** (port cÅ© gom `notFound` rá»“i tráº£ 200)
        //   + `..._OpenDateAfterTaxPaymentDate` â€” `OpenDate > TaxPaymentDate` â‡’ cháº·n (port cÅ© Ä‘Ă£ cĂ³).
        // đŸ”´ RBAC `myCommon_CheckHTCDirect(..., Flag.Active)` (`:38258`) lĂ  DĂ’NG ACTIVE.
        // #127 #Round127 CtTkhqs tax-payment-date
        app.MapPost("/api/cttkhqs/tax-payment-date", async (CtTkhqTaxDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chá»‰ ngÆ°á»i dĂ¹ng HTC trá»±c tiáº¿p (FlagDirect='1') Ä‘Æ°á»£c cáº­p nháº­t ngĂ y ná»™p thuáº¿." });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DeclarationNo)).ToList();
            // `ContractTKHQUpdate_TaxPaymentDate_TableDetailBeBlank`
            if (rows.Count == 0) return Results.BadRequest(new { error = "ContractTKHQUpdate_TaxPaymentDate_TableDetailBeBlank" });
            // `ContractTKHQUpdate_TaxPaymentDate_DuplicateKeyDetail`
            var dup = rows.GroupBy(r => r.DeclarationNo!.Trim()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = "ContractTKHQUpdate_TaxPaymentDate_DuplicateKeyDetail", declarationNo = dup.Key });

            var nos = rows.Select(r => r.DeclarationNo!.Trim()).ToList();
            var tkhqs = await db.CtTkhqs.Where(x => x.OrgId == t.OrgId && nos.Contains(x.DeclarationNo)).ToListAsync();

            // Nguá»“n kiá»ƒm Tá»ªNG DĂ’NG rá»“i má»›i ghi cáº£ lĂ´ (má»™t transaction) â‡’ validate háº¿t trÆ°á»›c, ghi sau.
            foreach (var r in rows)
            {
                var no = r.DeclarationNo!.Trim();
                var k = tkhqs.FirstOrDefault(x => x.DeclarationNo == no);
                if (k is null) return Results.BadRequest(new { error = "CommonAppData_ContractTKHQNotFound", declarationNo = no });
                // `ContractTKHQUpdate_TaxPaymentDate_InvalidOpenDate` â€” `StandardizeDate(OpenDate)` rá»—ng â‡’ cháº·n.
                if (k.OpenDate == default) return Results.BadRequest(new { error = "ContractTKHQUpdate_TaxPaymentDate_InvalidOpenDate", declarationNo = no });
                // `ContractTKHQUpdate_TaxPaymentDate_InvalidTaxPaymentDate`
                if (r.TaxPaymentDate is null) return Results.BadRequest(new { error = "ContractTKHQUpdate_TaxPaymentDate_InvalidTaxPaymentDate", declarationNo = no });
                // `ContractTKHQUpdate_TaxPaymentDate_OpenDateAfterTaxPaymentDate` â€” nguá»“n so báº±ng `strOpenDate.CompareTo(strTaxPaymentDate) > 0`
                //   trĂªn chuá»—i "yyyy-MM-dd" â‡’ so theo NGĂ€Y, khĂ´ng theo giá».
                if (k.OpenDate.Date > r.TaxPaymentDate.Value.Date)
                    return Results.BadRequest(new { error = "ContractTKHQUpdate_TaxPaymentDate_OpenDateAfterTaxPaymentDate", declarationNo = no });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            int updated = 0;
            foreach (var r in rows)
            {
                var k = tkhqs.First(x => x.DeclarationNo == r.DeclarationNo!.Trim());
                k.TaxPaymentDate = r.TaxPaymentDate;   // ngá»¯ nghÄ©a ÄĂNG: má»—i dĂ²ng ngĂ y cá»§a chĂ­nh nĂ³
                k.LogLUDateTime = now; k.LogLUBy = who;   // #127 #Round127 Â§12
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated, columnsWritten = new[] { "TaxPaymentDate", "LogLUDateTime", "LogLUBy" },
                sourceQuirk = rows.Count > 1
                    ? "â ï¸ Nguá»“n gĂ¡n ..._Input.Rows[0][TaxPaymentDate] cho Má»ŒI dĂ²ng (Biz.HTC.WH.cs:38386) â€” gáº§n nhÆ° cháº¯c cháº¯n lĂ  lá»—i chá»‰ sá»‘. Báº£n port nĂ y gĂ¡n ÄĂNG ngĂ y cá»§a tá»«ng dĂ²ng. Náº¿u cáº§n khá»›p tuyá»‡t Ä‘á»‘i hĂ nh vi nguá»“n, xĂ¡c nháº­n Ä‘á»ƒ Ä‘á»•i."
                    : null,
                guardsAdded = new[] { "DuplicateKeyDetail", "InvalidOpenDate", "InvalidTaxPaymentDate", "TKHQ khĂ´ng tá»“n táº¡i â‡’ lá»—i (khĂ´ng cĂ²n tráº£ 200)", "CheckHTCDirect" }
            });
        }).RequireAuthorization();


        // XĂ³a hĂ ng loáº¡t tá» khai (port 1:1 FrmMngCT_TKHQ btnDeleteTk_Click)
        // #127 #Round127 CtTkhqs delete-batch
        app.MapPost("/api/cttkhqs/delete-batch", async (CtTkhqDeleteDto dto, AppDbContext db, ITenantContext t) =>
        {
            var nos = (dto.DeclarationNos ?? new()).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToList();
            if (nos.Count == 0) return Results.BadRequest(new { error = "ContractTKHQCreate_TableDetailBeBlank" });
            var deleted = new List<string>();
            foreach (var no in nos)
            {
                var k = await db.CtTkhqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeclarationNo == no);
                if (k is null) continue;
                db.CtTkhqVins.RemoveRange(db.CtTkhqVins.Where(v => v.OrgId == t.OrgId && v.CtTkhqId == k.Id));
                db.CtTkhqs.Remove(k);
                deleted.Add(no);
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted });
        }).RequireAuthorization();


        // #127 #Round127 CtTkhqs create
        app.MapPost("/api/cttkhqs", async (CtTkhqDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DeclarationNo)) return Results.BadRequest(new { error = "ContractTKHQCreate_InvalidDeclarationNo" });
            if (dto.OpenDate is null) return Results.BadRequest(new { error = "ContractTKHQCreate_InvalidOpenDate" });
            var no = dto.DeclarationNo.Trim();
            if (await db.CtTkhqs.AnyAsync(k => k.OrgId == t.OrgId && k.DeclarationNo == no))
                return Results.BadRequest(new { error = "CommonAppData_ContractTKHQFound" });
            var vins = (dto.Vins ?? new()).Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "ContractTKHQCreate_TableDetailBeBlank" });
            var dupe = vins.GroupBy(v => v.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "ContractTKHQCreate_DuplicateKeyDetail", vin = dupe.Key });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var k = new CtTkhq
            {
                OrgId = t.OrgId, DeclarationNo = no, OpenDate = dto.OpenDate.Value, PortCode = dto.PortCode, Remark = dto.Remark,
                TaxPaymentDate = dto.TaxPaymentDate,
                CreatedDate = dto.CreatedDate ?? now,
                CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = dto.LogLUDateTime ?? now,
                LogLUBy = dto.LogLUBy ?? who,   // #127 #Round127 Â§12
            };
            db.CtTkhqs.Add(k); await db.SaveChangesAsync();
            foreach (var v in vins)
                db.CtTkhqVins.Add(new CtTkhqVin
                {
                    OrgId = t.OrgId, CtTkhqId = k.Id, Vin = v.Trim().ToUpperInvariant(),
                    LogLUDateTime = now, LogLUBy = who,   // #127 #Round127 Â§12
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { k.DeclarationNo, k.CreatedDate, k.CreatedBy, k.LogLUDateTime, k.LogLUBy, vins = vins.Count });
        }).RequireAuthorization();


        // #127 #Round127 CtTkhqs vins
        app.MapGet("/api/cttkhqs/{no}/vins", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var k = await db.CtTkhqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeclarationNo == no);
            if (k is null) return Results.NotFound(new { error = "CommonAppData_ContractTKHQNotFound", no });
            var vins = await db.CtTkhqVins.Where(v => v.OrgId == t.OrgId && v.CtTkhqId == k.Id)
                .Select(v => new { v.Vin, v.LogLUDateTime, v.LogLUBy }).ToListAsync();   // #127 #Round127 Â§12
            return Results.Ok(new { k.DeclarationNo, k.CreatedDate, k.CreatedBy, k.LogLUDateTime, k.LogLUBy, count = vins.Count, vins });
        }).RequireAuthorization();


        // ===== ÄÆ¡n Ä‘áº·t hĂ ng (SalesOrder/So â€” port 1:1 FrmOrder, DMSales.Foton) =====
        app.MapGet("/api/salesorders", async (AppDbContext db, ITenantContext t, string? status, string? dealer, string? type) =>
        {
            var query = db.SalesOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(o => o.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(o => o.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(type)) query = query.Where(o => o.OrderType == type);
            var items = await query.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.SoCode, o.OrderType, o.PayType, o.SORCode, o.DealerCode, o.Status, o.CreatedAt, o.SentAt,
                o.SalesPolicy, o.ExpectedMonth, o.LatestDeliveryDate, o.Approved1At, o.Approved2At, o.RejectReason,
                o.ApprovedDateOld, o.DepositDutyEndDateOld, o.GrtEndDateOld, o.CarDueDateOld, o.UpdDTime, o.UpdBy,
                o.CreatedDate, o.CreatedBy, o.ApprovedDate1, o.ApprovedBy2,
                lines = db.SalesOrderLines.Count(l => l.OrgId == t.OrgId && l.SalesOrderId == o.Id),
                qty = db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && l.SalesOrderId == o.Id).Sum(l => (int?)l.RequestedQuantity) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/salesorders", async (SalesOrderDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "CommonAppData_InvalidDealerCode" });
            var type = (dto.OrderType ?? "Plan").Trim();
            if (type is not ("Plan" or "UnPlan")) return Results.BadRequest(new { error = "CommonAppData_MstSOTypeNotFound" });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.ModelCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "OrderSOCreate_TableDetailBeBlank" });
            if (lines.Any(l => l.RequestedQuantity <= 0)) return Results.BadRequest(new { error = "OrderSOCreate_InvalidDetailRequestedQuantity" });
            var dupe = lines.GroupBy(l => $"{l.ModelCode?.Trim()}|{l.SpecCode?.Trim()}|{l.ColorCode?.Trim()}").FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "OrderSOCreate_DuplicateKeyDetail", key = dupe.Key });
            var no = (type == "Plan" ? "SOP" : "SOU") + DateTime.Now.ToString("yyMMddHHmmss");
            var o = new SalesOrder { OrgId = t.OrgId, SoCode = no, OrderType = type, PayType = dto.PayType, OrderMonth = dto.OrderMonth, ApprovedDate2 = dto.ApprovedDate2, FlagPmtDelayDone = dto.FlagPmtDelayDone, PenalizeActual = dto.PenalizeActual ?? 0m, SORCode = string.IsNullOrWhiteSpace(dto.SORCode) ? null : dto.SORCode.Trim(), // đŸ”´ Nguá»“n táº¡o Ä‘Æ¡n lĂ  "P" (chá» duyá»‡t) NGAY â€” khĂ´ng cĂ³ bÆ°á»›c nhĂ¡p/gá»­i.
            DealerCode = dto.DealerCode.Trim().ToUpperInvariant(), Status = "P",
            ApprovedDateOld = dto.ApprovedDateOld, DepositDutyEndDateOld = dto.DepositDutyEndDateOld, GrtEndDateOld = dto.GrtEndDateOld, CarDueDateOld = dto.CarDueDateOld, UpdDTime = dto.UpdDTime, UpdBy = dto.UpdBy,
            CreatedDate = dto.CreatedDate ?? DateTime.Now, CreatedBy = dto.CreatedBy ?? (user.Identity?.Name ?? "system"),
            ApprovedDate1 = dto.ApprovedDate1, ApprovedBy2 = dto.ApprovedBy2 };
            db.SalesOrders.Add(o); await db.SaveChangesAsync();
            foreach (var l in lines)
                db.SalesOrderLines.Add(new SalesOrderLine { OrgId = t.OrgId, SalesOrderId = o.Id, ModelCode = l.ModelCode.Trim(), SpecCode = l.SpecCode, ContractType = l.ContractType, YearProduction = l.YearProduction, RequestedQuantity = l.RequestedQuantity, RequestedDate = l.RequestedDate, UnitPrice = l.UnitPrice, RemarkDL = l.RemarkDL, ColorCode = l.ColorCode, CarId = l.CarId,
                CreatedDate = l.CreatedDate ?? DateTime.Now, CreatedBy = l.CreatedBy ?? (user.Identity?.Name ?? "system"),
                LogLUDateTime = l.LogLUDateTime ?? DateTime.Now, LogLUBy = l.LogLUBy ?? (user.Identity?.Name ?? "system") });
            await db.SaveChangesAsync();
            return Results.Ok(new { o.SoCode, o.OrderType, lines = lines.Count, status = o.Status, o.OrderMonth, o.ApprovedDate2, o.FlagPmtDelayDone, o.PenalizeActual, o.ApprovedDateOld, o.DepositDutyEndDateOld, o.GrtEndDateOld, o.CarDueDateOld, o.UpdDTime, o.UpdBy, o.CreatedDate, o.CreatedBy, o.ApprovedDate1, o.ApprovedBy2 });
        }).RequireAuthorization();


        app.MapGet("/api/salesorders/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SoCode == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_OrdSOCodeNotFound", no });
            var lines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && l.SalesOrderId == o.Id)
                .Select(l => new { l.ModelCode, l.SpecCode, l.ColorCode, l.ContractType, l.YearProduction, l.RequestedQuantity, l.RequestedDate, l.UnitPrice, l.RemarkDL, l.ApprovedQuantity, l.ApprovedDate, l.UnitPriceInit, l.MapVINRanking, l.Remark, l.CarId, l.CreatedDate, l.CreatedBy, l.LogLUDateTime, l.LogLUBy }).ToListAsync();
            return Results.Ok(new { o.SoCode, o.OrderType, o.PayType, o.DealerCode, o.Status, o.CreatedAt, o.SentAt,
                o.SPCode, o.SalesPolicy, o.ExpectedMonth, o.ProductionMonth, o.OrderMonth, o.ApprovedDate2, o.FlagPmtDelayDone, o.PenalizeActual, o.LatestDeliveryDate, o.Approved1At, o.Approved2At, o.ApprovedBy1, o.RejectReason, o.RejectedAt,   // #1391 Â§12, ApprovedDate2
                o.DepositDutyEndDate, o.GrtEndDate, o.CarDueDate, o.ApprovedDateOld, o.DepositDutyEndDateOld, o.GrtEndDateOld, o.CarDueDateOld, o.UpdDTime, o.UpdBy,
                o.CreatedDate, o.CreatedBy, o.ApprovedDate1, o.ApprovedBy2,
                count = lines.Count, lines, qty = lines.Sum(x => x.RequestedQuantity) });
        }).RequireAuthorization();


        // â ï¸ ÄĂƒ Bá» `/api/salesorders/{no}/send`: nguá»“n KHĂ”NG cĂ³ bÆ°á»›c "gá»­i Ä‘Æ¡n" â€” `OrderSOCreate_New20181119`
        //    táº¡o tháº³ng `SOStatus = "P"`. "Draft"/"Sent" lĂ  hai tráº¡ng thĂ¡i port cÅ© tá»± Ä‘áº·t.

        // đŸ”´ HUá»¶ Ä‘Æ¡n hĂ ng â€” `OrderSOCancel_New20181119` (Biz.HTC.WH.cs:24674-24782): chá»‰ tá»« "P", sang "C".
        //    Nguá»“n phĂ¢n biá»‡t **Huá»· ("C")** vá»›i **Tá»« chá»‘i ("R")** lĂ  hai Ä‘Æ°á»ng khĂ¡c nhau; port cÅ© thiáº¿u háº³n Huá»·.
        // ===== #B38 AUDIT PARITY `OrderSOCancel_New20181119` (`FrmMngOrderDealer` â†’ `sv.CancelSalesOrder`) =====
        // Trace: `SalesService.CancelSalesOrder(List<string> lstSoCode)` (`:318`) â€” **nháº­n DANH SĂCH mĂ£ Ä‘Æ¡n** vĂ 
        //   gá»i WS `OrderSOCancel` **tá»«ng mĂ£ má»™t trong vĂ²ng láº·p**, tráº£ `Hashtable<soCode, bool>`; mĂ£ nĂ o lá»—i thĂ¬
        //   Ä‘á»ƒ `false`, **khĂ´ng lĂ m há»ng cĂ¡c mĂ£ cĂ²n láº¡i**.
        // đŸ”´ GAP 1 â€” thiáº¿u `myCommon_CheckDealer(â€¦, TConst.Flag.Active)` (`:24747`): Ä‘áº¡i lĂ½ cá»§a Ä‘Æ¡n pháº£i Tá»’N Táº I.
        // đŸ”´ GAP 2 â€” thiáº¿u `myCommon_CheckAccessDealerData(BUPattern, Mst_Dealer.BUCode)` (`:24755`) â€” RBAC pháº¡m vi.
        // đŸ”´ GAP 3 â€” `alColumnEffective` cá»§a nguá»“n cĂ³ **ÄĂNG Má»˜T cá»™t: `SOStatus`** (`:24765`). Port cÅ© cĂ²n ghi
        //    `RejectReason` + `RejectedAt` â€” **cá»™t NGOĂ€I nguá»“n**, vĂ  tá»‡ hÆ¡n: mÆ°á»£n cá»™t cá»§a Ä‘Æ°á»ng **Tá»ª CHá»I ("R")**
        //    cho hĂ nh Ä‘á»™ng **HUá»¶ ("C")**, lĂ m nhoĂ¨ Ä‘Ăºng hai Ä‘Æ°á»ng mĂ  nguá»“n cá»‘ tĂ¬nh tĂ¡ch. ÄĂ£ bá».
        // â ï¸ **DĂ’NG COMMENT, KHĂ”NG PORT**: guard `OrderSOCancel_Expired` (khĂ´ng cho Ä‘áº¡i lĂ½ huá»· Ä‘Æ¡n Plan sau ngĂ y
        //    15) náº±m trong `if` **váº«n cĂ²n** nhÆ°ng **thĂ¢n Ä‘Ă£ bá»‹ comment sáº¡ch** (`:24761-24772`), kĂ¨m chĂº thĂ­ch
        //    nguá»“n *"20110525.HoangTV: Requested by DucLA: Ignore this check."* â‡’ port dĂ²ng ACTIVE = **khĂ´ng cháº·n**.
        app.MapPost("/api/salesorders/{no}/cancel", async (string no, AppDbContext db, ITenantContext t,
            string? buPattern) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SoCode == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_OrdSOCodeNotFound", no });
            // `myOrder_CheckSO(â€¦, Flag.Active, Stage.Pending)`
            if (o.Status != "P") return Results.BadRequest(new { error = "CommonAppData_OrdSOStatusNotMatched", guard = "myOrder_CheckSO(SOStatus=P)" });
            // GAP 1 â€” `myCommon_CheckDealer(â€¦, Flag.Active)`
            var d = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == o.DealerCode);
            if (d is null) return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {o.DealerCode} cá»§a Ä‘Æ¡n khĂ´ng tá»“n táº¡i.", guard = "myCommon_CheckDealer" });
            // GAP 2 â€” `myCommon_CheckAccessDealerData(BUPattern, BUCode)`
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            if (pattern is not null && !(d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                return Results.BadRequest(new { error = $"NgoĂ i pháº¡m vi dá»¯ liá»‡u: BUCode {d.BUCode} khĂ´ng thuá»™c {buPattern}.", guard = "myCommon_CheckAccessDealerData" });

            o.Status = "C";   // GAP 3 â€” alColumnEffective cá»§a nguá»“n CHá»ˆ cĂ³ SOStatus
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                o.SoCode, status = o.Status, statusName = "Huá»·",
                columnsWritten = new[] { "SOStatus" },
                note = "Nguá»“n KHĂ”NG ghi lĂ½ do/ngÆ°á»i/thá»i Ä‘iá»ƒm huá»· â€” huá»· ('C') vĂ  tá»« chá»‘i ('R') lĂ  hai Ä‘Æ°á»ng tĂ¡ch biá»‡t.",
                expiredGuard = "OrderSOCancel_Expired á»Ÿ nguá»“n Ä‘Ă£ bá»‹ COMMENT (Requested by DucLA: Ignore this check) â€” khĂ´ng port."
            });
        }).RequireAuthorization();


        // #B38 â€” HUá»¶ HĂ€NG LOáº T, Ä‘Ăºng khuĂ´n `SalesService.CancelSalesOrder(List<string>)`:
        // đŸ”´ nguá»“n **KHĂ”NG dĂ¹ng má»™t transaction chung**: nĂ³ láº·p tá»«ng mĂ£, gá»i WS riĂªng láº», vĂ  tráº£
        //    `Hashtable<soCode, bool>` â€” mĂ£ nĂ o lá»—i thĂ¬ `false`, **cĂ¡c mĂ£ cĂ²n láº¡i váº«n Ä‘Æ°á»£c huá»·**.
        //    VĂ¬ váº­y endpoint nĂ y tráº£ **káº¿t quáº£ Tá»ªNG MĂƒ** thay vĂ¬ fail cáº£ lĂ´ á»Ÿ mĂ£ há»ng Ä‘áº§u tiĂªn.

        // ===== #B43 Cá»œ ÄĂƒ Xá»¬ LĂ PHáº T TRáº¢ CHáº¬M â€” `OrderSO_Upd_02_New20181119` (`FrmMngOrderHtc`) =====
        // Trace LIVE: `FrmMngOrderHtc` (`:706-726`) â†’ `salesSV.OrDerSOFlagDone(so)` (`SalesService.cs:259`)
        //   â†’ WS `OrderSO_Upd_02` (`WSHTC.asmx.cs:6966`) â†’ **`_biz.OrderSO_Upd_02_New20181119`**
        //   (`DataWH/Biz.HTC.WH.cs:26469`). Báº£n cháº¿t: `Delete.BizHTC.Report.cs:69001` (`_New20181115`),
        //   `Biz.HTC.WH.Rel.20230823.cs:24720` (ngoĂ i csproj).
        // đŸ”´ **`SearchSO` cá»§a mĂ n nĂ y ÄĂƒ CHáº¾T**: bá»‹ comment á»Ÿ **cáº£ ba táº§ng** â€” form (`:357-358`),
        //    `SalesService.cs:558` vĂ  `:771`. Tra theo tĂªn hĂ m sáº½ tÆ°á»Ÿng mĂ n cĂ³ chá»©c nÄƒng tĂ¬m kiáº¿m; **khĂ´ng cĂ³**.
        //    Nghiá»‡p vá»¥ GHI duy nháº¥t cĂ²n sá»‘ng cá»§a mĂ n lĂ  cá» nĂ y â‡’ port Ä‘Ăºng pháº§n cĂ²n sá»‘ng.
        // đŸ”´ `alColumnEffective` Ä‘Ăºng **Má»˜T cá»™t**: `FlagPmtDelayDone` (`:26597`), giĂ¡ trá»‹ láº¥y tháº³ng tá»« input.
        // đŸ”´ Bá»‘n guard: `myCommon_CheckHTCDirect(Flag.Active)` â€” **dĂ²ng ACTIVE**; `myOrder_CheckSO(Flag.Active,
        //    **Stage.Approved2**)` â€” Ä‘Æ¡n pháº£i Ä‘Ă£ **duyá»‡t cáº¥p 2**; `myCommon_CheckDealer(Active, Active)`;
        //    `myCommon_CheckAccessDealerData(BUPattern, BUCode)`.
        // đŸ”´ Form chá»‰ gá»­i khi giĂ¡ trá»‹ thuá»™c Ä‘Ăºng **{"0","1"}** (`FrmMngOrderHtc.cs:611-617`) â€” khĂ´ng tá»± cháº¿
        //    giĂ¡ trá»‹ khĂ¡c; vĂ  **láº·p tá»«ng Ä‘Æ¡n**, lá»—i má»™t Ä‘Æ¡n thĂ¬ `break` (dá»«ng háº³n), khĂ´ng bá» qua nhÆ° huá»· Ä‘Æ¡n (#B38).

        // ===== #B44 KIá»‚M TRA TRÆ¯á»C KHI Táº O GIAO Dá»CH BĂN Láºº â€” `DealerSalesDealWarning_New20181119` =====
        // Trace LIVE: `FrmNewDealFromRetail` â†’ `salesSv.InsertDealWarning(deal)` (`DealerService.cs:1109`)
        //   â†’ WS `DealerSalesDealWarning` (`WSHTC.asmx.cs:25756`) â†’ **`_biz.DealerSalesDealWarning_New20181119`**
        //   (`DataWH/Biz.HTC.WH.cs:91694`). Báº£n cháº¿t: `BizHTC.DealerSales.cs:4511` (`_New20181115`),
        //   `Delete.BizHTC.DealerSales.cs:3213`, `Biz.HTC.WH.Rel.20230823.cs:87757`.
        // đŸ”´ ÄĂ¢y lĂ  **BÆ¯á»C RIĂNG, cháº¡y TRÆ¯á»C** `InsertDeal` â€” form gá»i hĂ m nĂ y Ä‘á»ƒ **cáº£nh bĂ¡o** rá»“i má»›i lÆ°u.
        //    Port cÅ© chá»‰ cĂ³ `DealerSalesDealCreate`, **thiáº¿u háº³n bÆ°á»›c cáº£nh bĂ¡o** â‡’ ngÆ°á»i dĂ¹ng máº¥t háº³n lá»›p
        //    kiá»ƒm tra "xe khĂ´ng khá»›p há»£p Ä‘á»“ng Ä‘áº¡i lĂ½" trÆ°á»›c khi ghi.
        // đŸ”´ HAI má»©c, khĂ¡c háº³n nhau â€” Ä‘á»«ng gá»™p:
        //   Â· **Lá»–I Cá»¨NG** `_InputDetailNotInDlrContract`: bá»™ **(ModelCode, SpecCode)** cá»§a xe **khĂ´ng cĂ³**
        //     trong há»£p Ä‘á»“ng Ä‘áº¡i lĂ½ (`:91963-91975`). ChĂº Ă½: **chá»‰ so Model+Spec, KHĂ”NG so mĂ u**.
        //   Â· **Cáº¢NH BĂO** `_InputDetailNotColorDlrContract`: há»£p Ä‘á»“ng **cĂ³** (Model, Spec) nhÆ°ng **mĂ u khĂ¡c**
        //     â€” Ä‘iá»u kiá»‡n chĂ­nh xĂ¡c `arrColor.Count() > 0 && arrColorOther.Count() <= 0` (`:92022`), tá»©c
        //     "tá»“n táº¡i dĂ²ng cĂ¹ng Model+Spec mĂ u KHĂC, vĂ  KHĂ”NG cĂ³ dĂ²ng Ä‘Ăºng mĂ u nĂ y". Gom **táº¥t cáº£** dĂ²ng
        //     lá»‡ch mĂ u rá»“i má»›i nĂ©m **má»™t** lá»—i liá»‡t kĂª Ä‘á»§ (`:92073-92077`).
        // â ï¸ **DĂ’NG COMMENT, KHĂ”NG PORT**: guard `_InputDetailValidQtyColor` (so Sá» LÆ¯á»¢NG theo mĂ u) Ä‘Ă£ bá»‹ rem
        //    (`:92035-92042`) kĂ¨m chĂº thĂ­ch nguá»“n *"20140324 case cá»§a anh HÆ°Æ¡ng táº¡m thá»i rem láº¡i"* â€” cĂ³ vĂ­ dá»¥
        //    nghiá»‡p vá»¥ Ä‘i kĂ¨m. Port theo dĂ²ng ACTIVE â‡’ **khĂ´ng kiá»ƒm sá»‘ lÆ°á»£ng theo mĂ u**.
        app.MapPost("/api/dealerdeals/warning", async (DealerDealDto dto, AppDbContext db, ITenantContext t) =>
        {
            // CĂ¡c guard Ä‘áº§u giá»‘ng há»‡t `DealerSalesDealCreate` (nguá»“n cháº¡y láº¡i toĂ n bá»™) â€” kiá»ƒm pháº§n cá»‘t lĂµi.
            if (string.IsNullOrWhiteSpace(dto.DlrContractNo))
                return Results.BadRequest(new { error = "Thiáº¿u sá»‘ há»£p Ä‘á»“ng Ä‘áº¡i lĂ½.", guard = "DealerSalesDealCreate_InvalidDlrContractNo" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.CarId)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n xe.", guard = "DealerSalesDealCreate_TableDetailBeBlank" });
            var dupe = cars.GroupBy(c => c.CarId.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"Xe {dupe.Key} bá»‹ trĂ¹ng!", guard = "DealerSalesDealCreate_DuplicateKeyDetail" });

            var ctrNo = dto.DlrContractNo!.Trim();
            // `dtContractDtl` â€” cĂ¡c dĂ²ng cá»§a há»£p Ä‘á»“ng Ä‘áº¡i lĂ½.
            var ctrDtls = await db.DlrContractDetails.Where(x => x.OrgId == t.OrgId && x.DlrContractNo == ctrNo)
                .Select(x => new { x.ModelCode, x.SpecCode, x.ColorCode }).ToListAsync();

            var vins = cars.Select(c => c.CarId.Trim().ToUpperInvariant()).ToList();
            var vinInfo = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN))
                .Select(c => new { c.VIN, c.ModelCode, c.SpecCode, c.ColorCode }).ToListAsync();

            var colorWarnings = new List<object>();
            foreach (var vin in vins)
            {
                var v = vinInfo.FirstOrDefault(x => x.VIN == vin);
                if (v is null) return Results.BadRequest(new { error = $"Xe {vin} chÆ°a khai bĂ¡o trĂªn há»‡ thá»‘ng." });
                var model = (v.ModelCode ?? "").Trim(); var spec = (v.SpecCode ?? "").Trim(); var color = (v.ColorCode ?? "").Trim();

                // Lá»–I Cá»¨NG â€” chá»‰ so (Model, Spec), KHĂ”NG so mĂ u.
                var sameModelSpec = ctrDtls.Where(x => (x.ModelCode ?? "").Trim() == model && (x.SpecCode ?? "").Trim() == spec).ToList();
                if (sameModelSpec.Count == 0)
                    return Results.BadRequest(new
                    {
                        error = $"Xe {vin} (model {model}, spec {spec}) khĂ´ng náº±m trong há»£p Ä‘á»“ng Ä‘áº¡i lĂ½ {ctrNo}.",
                        guard = "DealerSalesDealWarning_InputDetailNotInDlrContract"
                    });

                // Cáº¢NH BĂO â€” cĂ³ cĂ¹ng Model+Spec mĂ u KHĂC, nhÆ°ng KHĂ”NG cĂ³ dĂ²ng Ä‘Ăºng mĂ u nĂ y.
                var exactColor = sameModelSpec.Count(x => (x.ColorCode ?? "").Trim() == color);
                var otherColor = sameModelSpec.Count(x => (x.ColorCode ?? "").Trim() != color);
                if (otherColor > 0 && exactColor <= 0)
                    colorWarnings.Add(new { vin, modelCode = model, specCode = spec, colorCode = color });
            }

            if (colorWarnings.Count > 0)
                return Results.BadRequest(new
                {
                    error = "CĂ³ xe khĂ´ng Ä‘Ăºng mĂ u so vá»›i há»£p Ä‘á»“ng Ä‘áº¡i lĂ½.",
                    guard = "DealerSalesDealWarning_InputDetailNotColorDlrContract",
                    isWarning = true,      // `CmUtils.CMyDataSet.SetWarning(ref mdsFinal, true)` cá»§a nguá»“n
                    items = colorWarnings,
                    note = "Nguá»“n gom Táº¤T Cáº¢ dĂ²ng lá»‡ch mĂ u rá»“i má»›i nĂ©m Má»˜T lá»—i liá»‡t kĂª Ä‘á»§, khĂ´ng dá»«ng á»Ÿ dĂ²ng Ä‘áº§u."
                });

            return Results.Ok(new
            {
                ok = true, cars = vins.Count, dlrContractNo = ctrNo,
                checkedRules = new[] { "InputDetailNotInDlrContract (Model+Spec, KHĂ”NG so mĂ u)", "InputDetailNotColorDlrContract (cáº£nh bĂ¡o lá»‡ch mĂ u)" },
                notPorted = "Guard _InputDetailValidQtyColor (so Sá» LÆ¯á»¢NG theo mĂ u) Ä‘Ă£ bá»‹ REM á»Ÿ nguá»“n (:92035-92042, '20140324 case cá»§a anh HÆ°Æ¡ng táº¡m thá»i rem láº¡i') â€” khĂ´ng port."
            });
        }).RequireAuthorization();

        app.MapPost("/api/salesorders/flag-pmtdelay-done", async (List<SoFlagDoneDto> rows, AppDbContext db,
            ITenantContext t, string? flagDirect, string? buPattern) =>
        {
            var list = (rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.SOCode)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ Ä‘Æ¡n hĂ ng thay Ä‘á»•i" });   // nguyĂªn vÄƒn thĂ´ng bĂ¡o cá»§a form
            // `myCommon_CheckHTCDirect(Flag.Active)` â€” dĂ²ng ACTIVE.
            if (flagDirect == "0")
                return Results.BadRequest(new { error = "Chá»‰ ngÆ°á»i dĂ¹ng HTC trá»±c tiáº¿p (FlagDirect='1') Ä‘Æ°á»£c cáº­p nháº­t cá» nĂ y.", guard = "myCommon_CheckHTCDirect" });
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var codes = list.Select(r => r.SOCode!.Trim().ToUpperInvariant()).Distinct().ToList();
            var orders = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && codes.Contains(o.SoCode)).ToListAsync();
            var dealerCodes = orders.Select(o => o.DealerCode).Distinct().ToList();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && dealerCodes.Contains(d.DealerCode))
                .Select(d => new { d.DealerCode, d.BUCode, d.FlagActive, d.Status }).ToListAsync();

            // Nguá»“n láº·p tá»«ng Ä‘Æ¡n; form **dá»«ng háº³n** á»Ÿ Ä‘Æ¡n lá»—i Ä‘áº§u tiĂªn (`break`) â€” port giá»¯ Ä‘Ăºng: validate háº¿t trÆ°á»›c.
            foreach (var r in list)
            {
                var code = r.SOCode!.Trim().ToUpperInvariant();
                var flag = (r.FlagPmtDelayDone ?? "").Trim();
                // Form chá»‰ gá»­i khi thuá»™c {"0","1"} â€” khĂ´ng Ä‘áº» giĂ¡ trá»‹ ngoĂ i tá»« vá»±ng nguá»“n.
                if (flag is not ("0" or "1"))
                    return Results.BadRequest(new { error = $"ÄÆ¡n {code}: FlagPmtDelayDone pháº£i lĂ  '0' hoáº·c '1'.", allowed = new[] { "0", "1" } });
                var o = orders.FirstOrDefault(x => x.SoCode == code);
                if (o is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y Ä‘Æ¡n hĂ ng {code}." });
                // `myOrder_CheckSO(â€¦, Stage.Approved2)`
                if (o.Status != "A2")
                    return Results.BadRequest(new { error = $"ÄÆ¡n {code} Ä‘ang á»Ÿ '{o.Status}' â€” chá»‰ Ä‘Æ¡n Ä‘Ă£ duyá»‡t cáº¥p 2 ('A2') má»›i Ä‘áº·t Ä‘Æ°á»£c cá».", guard = "myOrder_CheckSO(Stage.Approved2)" });
                // `myCommon_CheckDealer(Active, Active)`
                var d = dealers.FirstOrDefault(x => x.DealerCode == o.DealerCode);
                if (d is null) return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {o.DealerCode} cá»§a Ä‘Æ¡n {code} khĂ´ng tá»“n táº¡i.", guard = "myCommon_CheckDealer" });
                if ((d.FlagActive ?? d.Status) == "0")
                    return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {o.DealerCode} Ä‘ang ngÆ°ng hoáº¡t Ä‘á»™ng.", guard = "myCommon_CheckDealer(FlagActive)" });
                // `myCommon_CheckAccessDealerData(BUPattern, BUCode)`
                if (pattern is not null && !(d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                    return Results.BadRequest(new { error = $"NgoĂ i pháº¡m vi dá»¯ liá»‡u: BUCode {d.BUCode} khĂ´ng thuá»™c {buPattern}.", guard = "myCommon_CheckAccessDealerData" });
            }

            foreach (var r in list)
            {
                var o = orders.First(x => x.SoCode == r.SOCode!.Trim().ToUpperInvariant());
                o.FlagPmtDelayDone = r.FlagPmtDelayDone!.Trim();   // alColumnEffective: ÄĂNG má»™t cá»™t
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated = list.Count, soCodes = codes,
                columnsWritten = new[] { "FlagPmtDelayDone" },
                deadFunctionNote = "SearchSO cá»§a FrmMngOrderHtc Ä‘Ă£ bá»‹ comment á»Ÿ Cáº¢ BA táº§ng (form + SalesService:558 + :771) â€” mĂ n khĂ´ng cĂ²n chá»©c nÄƒng tĂ¬m kiáº¿m á»Ÿ há»‡ nguá»“n.",
                errorPolicy = "Form dá»«ng háº³n á»Ÿ Ä‘Æ¡n lá»—i Ä‘áº§u tiĂªn (break) â€” khĂ¡c huá»· Ä‘Æ¡n hĂ ng loáº¡t (#B38) vá»‘n bá» qua Ä‘Æ¡n lá»—i."
            });
        }).RequireAuthorization();

        app.MapPost("/api/salesorders/cancel-multi", async (List<string> soCodes, AppDbContext db,
            ITenantContext t, string? buPattern) =>
        {
            var codes = (soCodes ?? new()).Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();
            if (codes.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘Æ¡n hĂ ng nĂ o Ä‘á»ƒ huá»·." });
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var orders = await db.SalesOrders.Where(x => x.OrgId == t.OrgId && codes.Contains(x.SoCode)).ToListAsync();
            var dealerCodes = orders.Select(x => x.DealerCode).Distinct().ToList();
            var dealers = await db.Dealers.Where(x => x.OrgId == t.OrgId && dealerCodes.Contains(x.DealerCode))
                .Select(x => new { x.DealerCode, x.BUCode }).ToListAsync();

            var results = new List<object>(); int nOk = 0;
            foreach (var code in codes)
            {
                var o = orders.FirstOrDefault(x => x.SoCode == code);
                if (o is null) { results.Add(new { soCode = code, ok = false, reason = "KhĂ´ng tĂ¬m tháº¥y Ä‘Æ¡n hĂ ng." }); continue; }
                if (o.Status != "P") { results.Add(new { soCode = code, ok = false, reason = $"ÄÆ¡n Ä‘ang á»Ÿ '{o.Status}', chá»‰ huá»· Ä‘Æ°á»£c Ä‘Æ¡n 'P'." }); continue; }
                var d = dealers.FirstOrDefault(x => x.DealerCode == o.DealerCode);
                if (d is null) { results.Add(new { soCode = code, ok = false, reason = $"Äáº¡i lĂ½ {o.DealerCode} khĂ´ng tá»“n táº¡i." }); continue; }
                if (pattern is not null && !(d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                { results.Add(new { soCode = code, ok = false, reason = $"NgoĂ i pháº¡m vi dá»¯ liá»‡u (BUCode {d.BUCode})." }); continue; }
                o.Status = "C";
                results.Add(new { soCode = code, ok = true, reason = (string?)null }); nOk++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                total = codes.Count, cancelled = nOk,
                results,
                perCodeRule = "Nguá»“n láº·p tá»«ng mĂ£, lá»—i má»™t mĂ£ KHĂ”NG cháº·n cĂ¡c mĂ£ cĂ²n láº¡i (Hashtable<soCode,bool>)."
            });
        }).RequireAuthorization();


        // Duyá»‡t cáº¥p 1 (FrmOrderApprove): chĂ­nh sĂ¡ch bĂ¡n + thĂ¡ng dá»± kiáº¿n/SX/ngĂ y giao + SL duyá»‡t tá»«ng dĂ²ng; má»i dĂ²ng pháº£i cĂ³ nÄƒm SX
        app.MapPost("/api/salesorders/{no}/approve1", async (string no, SoApprove1Dto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SoCode == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_OrdSOCodeNotFound", no });
            if (o.Status != "P") return Results.BadRequest(new { error = "CommonAppData_OrdSOStatusNotMatched" });
            var lines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && l.SalesOrderId == o.Id).ToListAsync();
            if (lines.Any(l => string.IsNullOrWhiteSpace(l.YearProduction)))
                return Results.BadRequest(new { error = "OrderSOApprove1_WorkingDayNotBeSet" });

            // đŸ”´ Nguá»“n duyá»‡t cáº¥p 1 nháº­n TOĂ€N Bá»˜ dĂ²ng chi tiáº¿t tá»« ngÆ°á»i duyá»‡t vĂ  guard ráº¥t cháº·t
            //    (`OrderSOApprove1_new20181119`, Biz.HTC.WH.cs:25389-25485). Port cÅ© tá»± gĂ¡n SL duyá»‡t = SL yĂªu cáº§u.
            var inLines = dto.Lines ?? new();
            if (inLines.Count == 0)
                return Results.BadRequest(new { error = "OrderSOApprove1_TableDetailBeBlank" });
            if (inLines.Count != lines.Count)
                return Results.BadRequest(new { error = "OrderSOApprove1_InvalidDetailRowCount", count = inLines.Count, expected = lines.Count });
            // KhoĂ¡ Ä‘á»‘i chiáº¿u ÄĂNG nguá»“n: |SOCode||SpecCode||ModelCode||ColorCode| â€” ColorCode lĂ  má»™t pháº§n khoĂ¡.
            static string LineKey(string so, string? spec, string model, string? color) => $"|{so}||{spec}||{model}||{color}|";
            var inByKey = new Dictionary<string, SoApprove1LineDto>();
            foreach (var il in inLines)
            {
                var k = LineKey(o.SoCode, il.SpecCode, il.ModelCode ?? "", il.ColorCode);
                if (inByKey.ContainsKey(k))
                    return Results.BadRequest(new { error = "OrderSOApprove1_DuplicateKeyDetail", key = k });
                inByKey[k] = il;
            }
            foreach (var l in lines)
            {
                if (!inByKey.TryGetValue(LineKey(o.SoCode, l.SpecCode, l.ModelCode, l.ColorCode), out var il))
                    return Results.BadRequest(new { error = "OrderSOApprove1_InputDetailNotCorrespondingWithDB", key = $"{l.ModelCode}/{l.SpecCode}/{l.ColorCode}" });
                if (il.ApprovedQuantity < 0)
                    return Results.BadRequest(new { error = "OrderSOApprove1_InvalidDetailApprovedQuantity", model = l.ModelCode });
                // Nguá»“n báº¯t buá»™c UnitPriceInit **>= 1.0** (khĂ´ng pháº£i chá»‰ > 0).
                if (il.UnitPriceInit < 1.0m)
                    return Results.BadRequest(new { error = "OrderSOApprove1_InvalidDetailUnitPriceInit", model = l.ModelCode });
                l.ApprovedQuantity = il.ApprovedQuantity;
                l.ApprovedDate = il.ApprovedDate;
                l.UnitPriceInit = il.UnitPriceInit;
                l.MapVINRanking = 5.0m;   // nguá»“n gĂ¡n Cá»¨NG 5.0, cá»‘ tĂ¬nh khĂ´ng láº¥y input (dĂ²ng `dr["MapVINRanking"] = 5.0;`)
                l.Remark = il.Remark;
            }
            o.SPCode = dto.SPCode; o.SalesPolicy = dto.SalesPolicy; o.ExpectedMonth = dto.ExpectedMonth;
            o.ProductionMonth = dto.ProductionMonth; o.LatestDeliveryDate = dto.LatestDeliveryDate;
            o.Status = "A1"; o.Approved1At = DateTime.Now; o.ApprovedDate1 = DateTime.Now;
            o.ApprovedBy1 = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { o.SoCode, status = o.Status, statusName = "Duyá»‡t cáº¥p 1", approvedLines = lines.Count });
        }).RequireAuthorization();


        // Duyá»‡t cáº¥p 2 (duyá»‡t cuá»‘i)
        // đŸ”´ Duyá»‡t cáº¥p 2 â€” `OrderSOApprove2_New20181119` (Biz.HTC.WH.cs:25698-25813). VĂ o tá»« "A1".
        //    Nguá»“n cĂ³ **HAI ngáº£ trong CĂ™NG má»™t hĂ m**: máº·c Ä‘á»‹nh â†’ "A2"; náº¿u `strFlagUnapprove = Flag.Active`
        //    thĂ¬ **Bá» DUYá»†T, tráº£ Ä‘Æ¡n vá» "P"**. Port cÅ© thiáº¿u háº³n ngáº£ bá» duyá»‡t.
        app.MapPost("/api/salesorders/{no}/approve2", async (string no, AppDbContext db, ITenantContext t, bool? unapprove, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SoCode == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_OrdSOCodeNotFound", no });
            if (o.Status != "A1") return Results.BadRequest(new { error = "CommonAppData_OrdSOStatusNotMatched" });
            if (unapprove == true)
            {
                o.Status = "P"; o.Approved1At = null; o.Approved2At = null; o.ApprovedDate1 = null; o.ApprovedBy2 = null;
                await db.SaveChangesAsync();
                return Results.Ok(new { o.SoCode, status = o.Status, statusName = "Chá» duyá»‡t (Ä‘Ă£ bá» duyá»‡t)" });
            }
            o.Status = "A2"; o.Approved2At = DateTime.Now;
            o.ApprovedBy2 = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { o.SoCode, status = o.Status, statusName = "Duyá»‡t cáº¥p 2" });
        }).RequireAuthorization();


        app.MapPost("/api/salesorders/{no}/reject", async (string no, SoRejectDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SoCode == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_OrdSOCodeNotFound", no });
            // đŸ”´ Nguá»“n (`OrderSOReject_New201811119`) guard `strSOStatusListToCheck = Stage.Pending` â‡’ **CHá»ˆ tá»« "P"**.
            //    Port cÅ© cho tá»« chá»‘i cáº£ Ä‘Æ¡n Ä‘Ă£ duyá»‡t cáº¥p 1 â€” guard Rá»˜NG hÆ¡n nguá»“n (sai chiá»u).
            if (o.Status != "P") return Results.BadRequest(new { error = "CommonAppData_OrdSOStatusNotMatched" });
            o.Status = "R"; o.RejectReason = dto.Reason; o.RejectedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { o.SoCode, status = o.Status });
        }).RequireAuthorization();


        // ===== #B77 TĂNH Láº I BA Má»C Háº N Cá»¦A ÄÆ N BĂN â€” `Ord_SalesOrder_Update_Calc` =====
        // Trace LIVE: WS `Ord_SalesOrder_Update_Calc` (`WSHTC.asmx.cs:95559`) â†’
        //   **`_biz.Ord_SalesOrder_Update_Calc`** (`DataWH/Biz.HTC.WH.My.cs:20631`) â€” **KHĂ”NG cĂ³ háº­u tá»‘
        //   `_NewYYYYMMDD`**, hiáº¿m gáº·p; hĂ m dĂ¹ng chung `mySql_GetClauseSelect_Mst_Calendar_GetForDayT()`
        //   (`BizHTC.Common.cs:1682`).
        //   3B Ä‘o tháº­t, **khá»›p cáº£ 2 mĂ¡y**: start=20631 md5 `95d1d482a1736df64afc3797748a2d73`.
        // đŸ”´ **"NGĂ€Y THá»¨ T" LĂ€ NGĂ€Y LĂ€M VIá»†C THá»¨ T, KHĂ”NG PHáº¢I Cá»˜NG T NGĂ€Y Lá»CH.** CÆ¡ cháº¿ cá»§a nguá»“n:
        //      `select identity(bigint, 0, 1) MyIdxSeq, â€¦ into #tbl_Mst_Calendar_Filter from Mst_Calendar`
        //        `where CalendarType = 'WorkingDay' and StatusValue = 0 and Date >= @strMCALDate_From`
        //      rá»“i `left join â€¦ on t.MyIdxSeq + @nDayT = t1.MyIdxSeq`
        //    â‡’ Ä‘Ă¡nh sá»‘ **liĂªn tiáº¿p CĂC NGĂ€Y LĂ€M VIá»†C** Ä‘Ă£ lá»c, rá»“i nháº£y **T Vá» TRĂ** trong dĂ£y Ä‘Ă³.
        //    â ï¸ **`StatusValue = 0` NGHÄ¨A LĂ€ NGĂ€Y LĂ€M VIá»†C** (0 = khĂ´ng nghá»‰) â€” cáº£ hai má»‡nh Ä‘á» Ä‘á»u kĂ¨m chĂº
        //      thĂ­ch *"Only WorkingDay"*. Hiá»ƒu ngÆ°á»£c dáº¥u lĂ  lá»‡ch toĂ n bá»™ má»‘c háº¡n.
        //    â ï¸ Cá»­a sá»• lá»c báº¯t Ä‘áº§u tá»« **`@strMCALDate_From` = `ApprovedDate`**, nĂªn `MyIdxSeq = 0` chĂ­nh lĂ 
        //      ngĂ y lĂ m viá»‡c **Ä‘áº§u tiĂªn >= ngĂ y duyá»‡t**; khĂ´ng pháº£i chá»‰ sá»‘ toĂ n cá»¥c.
        // đŸ”´ **BA Má»C, HAI CÆ  CHáº¾ KHĂC NHAU â€” Ä‘á»«ng gá»™p**:
        //    1) `DepositDutyEndDate` (ngĂ y ÄL cam káº¿t thanh toĂ¡n **háº¿t cá»c**) = ngĂ y **lĂ m viá»‡c** thá»©
        //       `Calendar_DepositDuty_DayT` ká»ƒ tá»« `f_WorkingDate_Get_01(ApprovedDate)`.
        //    2) `GrtEndDate` (ngĂ y háº¿t háº¡n **phĂ¡t hĂ nh báº£o lĂ£nh**) = cĂ¹ng cÆ¡ cháº¿, tham sá»‘ **riĂªng**
        //       `Calendar_GrtDuty_DayT` (chĂº thĂ­ch nguá»“n: **7 ngĂ y**).
        //    3) `CarDueDate` (ngĂ y Ä‘áº¿n háº¡n **tráº£ xe** cho ÄL) = `DepositDutyEndDate` **+ sá»‘ NGĂ€Y Lá»CH**
        //       (`dateadd(dd, â€¦)`), **khĂ´ng** pháº£i ngĂ y lĂ m viá»‡c.
        // đŸ”´ **Báº£ng sá»‘ ngĂ y cá»§a `CarDueDate` vĂ  cĂ¡i báº«y `else`**:
        //      `AssemblyStatus='CKD'` vĂ  `FlagAmbulance='0'` â‡’ **45**
        //      `AssemblyStatus='CBU'` vĂ  `FlagAmbulance='0'` â‡’ **60**
        //      **else** â‡’ **80**
        //    â ï¸ Nguá»“n `left join Mst_CarSpec` (theo **Cáº¢ `SpecCode` VĂ€ `ModelCode`**). DĂ²ng **khĂ´ng khá»›p spec**
        //      cĂ³ `AssemblyStatus` NULL â‡’ rÆ¡i vĂ o `else` vĂ  **im láº·ng nháº­n 80 ngĂ y**, KHĂ”NG bĂ¡o lá»—i. NghÄ©a lĂ 
        //      `else 80` gĂ¡nh **hai** nhĂ³m ráº¥t khĂ¡c nhau: xe cá»©u thÆ°Æ¡ng (Ä‘Ăºng Ă½ Ä‘á»“) vĂ  **spec sai/thiáº¿u** (lá»—i
        //      dá»¯ liá»‡u bá»‹ che). Port tráº£ `noSpecMatchCount` Ä‘á»ƒ Ä‘o, **khĂ´ng tá»± Ä‘á»•i thĂ nh lá»—i**.
        // đŸ”´ **HAI Háº¬U KIá»‚M CHáº¶N Cá»¨NG**: sau khi Ä‘iá»n, nguá»“n `select * â€¦ where DepositDutyEndDate is null`
        //    (vĂ  tÆ°Æ¡ng tá»± `GrtEndDate is null`); **cĂ²n báº¥t ká»³ dĂ²ng NULL nĂ o â‡’ NĂ‰M**
        //    `â€¦_WorkingDayNotBeSet` / `â€¦_WorkingDayNotBeSet_GrtDateEnd`, kĂ¨m 7 tham sá»‘ cháº©n Ä‘oĂ¡n tá»« `Rows[0]`.
        //    â‡’ **Lá»‹ch lĂ m viá»‡c chÆ°a khai bĂ¡o Ä‘á»§ xa lĂ  Cáº¢ Lá»†NH Há»NG**, khĂ´ng pháº£i "Ä‘á»ƒ trá»‘ng rá»“i tĂ­nh sau".
        //    Port giá»¯ Ä‘Ăºng: thiáº¿u lá»‹ch â‡’ tráº£ lá»—i Ä‘Ă³, **khĂ´ng** ghi má»‘c nĂ o.
        // đŸ”´ BÆ°á»›c 1 luĂ´n cháº¡y trÆ°á»›c: `update Ord_SalesOrderDetail set ApprovedDate = @strApprovedDate
        //    where SOCode = @strSOCode` â€” **má»i dĂ²ng** cá»§a Ä‘Æ¡n, khĂ´ng lá»c thĂªm.
        // đŸ”´ Nguá»“n ghi **cáº£ `_dbMain` vĂ  `_dbWH`** á»Ÿ **cáº£ bá»‘n** bÆ°á»›c (cĂ¹ng khuĂ´n #B75/#B76).
        // đŸ“Œ Ná»¢: hai tham sá»‘ `Calendar_DepositDuty_DayT` / `Calendar_GrtDuty_DayT` náº±m á»Ÿ báº£ng tham sá»‘ há»‡ thá»‘ng
        //    (`myUtils_GetParamsRaw`) **chÆ°a cĂ³ trong MiniHTC**. **KHĂ”NG Ä‘oĂ¡n**: nháº­n qua query
        //    `depositDutyDayT` / `grtDutyDayT`; thiáº¿u â‡’ tráº£ `Ord_SalesOrder_Update_Calc_ParamNotSet`.
        //    RiĂªng `grtDutyDayT` cĂ³ chĂº thĂ­ch nguá»“n ghi 7 nhÆ°ng **váº«n khĂ´ng máº·c Ä‘á»‹nh** â€” chĂº thĂ­ch khĂ´ng pháº£i dá»¯ liá»‡u.
        app.MapPost("/api/salesorders/{no}/recalc-duedates", async (
            string no, AppDbContext db, ITenantContext t,
            DateTime? approvedDate, int? depositDutyDayT, int? grtDutyDayT) =>
        {
            var soCode = (no ?? "").Trim().ToUpperInvariant();
            if (soCode.Length < 1)
                return Results.BadRequest(new { error = "Ord_SalesOrder_Update_Calc_SOCodeEmpty" });
            if (approvedDate is null)
                return Results.BadRequest(new { error = "Ord_SalesOrder_Update_Calc_ApprovedDateEmpty", check = new { SOCode = soCode } });
            if (depositDutyDayT is null || grtDutyDayT is null)
                return Results.BadRequest(new
                {
                    error = "Ord_SalesOrder_Update_Calc_ParamNotSet",
                    missing = new[] { depositDutyDayT is null ? "Calendar_DepositDuty_DayT" : null,
                                      grtDutyDayT is null ? "Calendar_GrtDuty_DayT" : null }.Where(x => x != null),
                    note = "Hai tham so nay nam o bang tham so he thong (myUtils_GetParamsRaw) chua co trong MiniHTC. KHONG doan gia tri - phai truyen vao."
                });

            var so = await db.SalesOrders.FirstOrDefaultAsync(o => o.OrgId == t.OrgId && o.SoCode == soCode);
            if (so is null)
                return Results.BadRequest(new { error = "Ord_SalesOrder_Update_Calc_SOCodeNotFound", check = new { SOCode = soCode } });

            var appr = approvedDate.Value.Date;
            var lines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && l.SalesOrderId == so.Id).ToListAsync();

            // ---- BÆ°á»›c 1: má»i dĂ²ng cá»§a Ä‘Æ¡n nháº­n ApprovedDate.
            foreach (var l in lines) l.ApprovedDate = appr;

            // ---- DĂ£y NGĂ€Y LĂ€M VIá»†C ká»ƒ tá»« ApprovedDate (`StatusValue = 0` = ngĂ y lĂ m viá»‡c).
            var workDays = await db.MstCalendars
                .Where(c => c.OrgId == t.OrgId && c.CalendarType == "WorkingDay" && c.StatusValue == "0" && c.Date >= appr)
                .OrderBy(c => c.Date).Select(c => c.Date).ToListAsync();
            // `f_WorkingDate_Get_01(ApprovedDate)` â€” ngĂ y lĂ m viá»‡c Ä‘áº§u tiĂªn >= ngĂ y duyá»‡t = pháº§n tá»­ MyIdxSeq 0.
            DateTime? DayT(int n) => (n >= 0 && n < workDays.Count) ? workDays[n] : (DateTime?)null;

            var depositEnd = DayT(depositDutyDayT.Value);
            var grtEnd = DayT(grtDutyDayT.Value);

            // ---- Háº­u kiá»ƒm 1: cĂ²n dĂ²ng nĂ o NULL â‡’ NĂ‰M (khĂ´ng ghi gĂ¬).
            if (depositEnd is null)
            {
                var r0 = lines.FirstOrDefault();
                return Results.BadRequest(new
                {
                    error = "Ord_SalesOrder_Update_Calc_WorkingDayNotBeSet",
                    check = new
                    {
                        RowCount = lines.Count, SOCode = soCode, r0?.SpecCode, r0?.ModelCode, r0?.ColorCode,
                        ApprovedDate = appr, DepositDutyEndDate = (DateTime?)null
                    },
                    calendarNote = $"Lich lam viec chi co {workDays.Count} ngay tu {appr:yyyy-MM-dd} tro di, can it nhat {depositDutyDayT + 1}. Nguon NEM loi nay chu KHONG de trong roi tinh sau."
                });
            }
            if (grtEnd is null)
            {
                var r0 = lines.FirstOrDefault();
                return Results.BadRequest(new
                {
                    error = "Ord_SalesOrder_Update_Calc_WorkingDayNotBeSet_GrtDateEnd",
                    check = new
                    {
                        RowCount = lines.Count, SOCode = soCode, r0?.SpecCode, r0?.ModelCode, r0?.ColorCode,
                        ApprovedDate = appr, GrtEndDate = (DateTime?)null
                    },
                    calendarNote = $"Lich lam viec chi co {workDays.Count} ngay tu {appr:yyyy-MM-dd} tro di, can it nhat {grtDutyDayT + 1}."
                });
            }

            foreach (var l in lines) { l.DepositDutyEndDate = depositEnd; l.GrtEndDate = grtEnd; }

            // ---- BÆ°á»›c 4: CarDueDate = DepositDutyEndDate + sá»‘ NGĂ€Y Lá»CH theo spec.
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SpecCode, s.ModelCode, s.AssemblyStatus, s.FlagAmbulance }).ToListAsync();
            var noSpecMatchCount = 0;
            var byDays = new Dictionary<int, int>();
            foreach (var l in lines)
            {
                // `left join Mst_CarSpec` theo Cáº¢ SpecCode VĂ€ ModelCode.
                var sp = specs.FirstOrDefault(s => s.SpecCode == (l.SpecCode ?? "") && (s.ModelCode ?? "") == l.ModelCode);
                if (sp is null) noSpecMatchCount++;
                var asm = sp?.AssemblyStatus;
                var amb = sp?.FlagAmbulance;
                // đŸ”´ `else 80` gĂ¡nh Cáº¢ xe cá»©u thÆ°Æ¡ng LáºªN dĂ²ng khĂ´ng khá»›p spec (AssemblyStatus NULL).
                var nDay = (asm == "CKD" && amb == "0") ? 45
                         : (asm == "CBU" && amb == "0") ? 60
                         : 80;
                byDays.TryGetValue(nDay, out var c); byDays[nDay] = c + 1;
                l.CarDueDate = depositEnd.Value.AddDays(nDay);      // `dateadd(dd, â€¦)` â€” NGĂ€Y Lá»CH.
            }

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                soCode, approvedDate = appr,
                depositDutyDayT, grtDutyDayT,
                depositDutyEndDate = depositEnd, grtEndDate = grtEnd,
                lineCount = lines.Count,
                noSpecMatchCount,
                carDueDayBreakdown = byDays.OrderBy(x => x.Key).Select(x => new { nDay = x.Key, lines = x.Value }).ToList(),
                items = lines.Select(l => new
                {
                    l.SpecCode, l.ModelCode, l.ColorCode, l.ApprovedDate,
                    l.DepositDutyEndDate, l.GrtEndDate, l.CarDueDate
                }).ToList(),
                dayTNote = "'Ngay thu T' la NGAY LAM VIEC THU T, KHONG phai cong T ngay lich: nguon danh so lien tiep cac ngay da loc (CalendarType='WorkingDay' AND StatusValue=0, Date >= ApprovedDate) bang identity(bigint,0,1) MyIdxSeq roi self-join 't.MyIdxSeq + @nDayT = t1.MyIdxSeq' de nhay T VI TRI trong day do.",
                statusValueNote = "StatusValue = 0 NGHIA LA NGAY LAM VIEC (0 = khong nghi) - ca hai menh de deu kem chu thich 'Only WorkingDay'. Hieu nguoc dau la lech toan bo moc han.",
                threeDatesNote = "BA MOC, HAI CO CHE: DepositDutyEndDate va GrtEndDate dung NGAY LAM VIEC thu N (hai tham so RIENG); con CarDueDate = DepositDutyEndDate + so NGAY LICH (dateadd(dd,...)). Dung gop lam mot.",
                carDueRuleNote = "So ngay cong vao CarDueDate: CKD+FlagAmbulance='0' => 45 | CBU+FlagAmbulance='0' => 60 | else => 80. CANH BAO: nguon left join Mst_CarSpec theo CA SpecCode VA ModelCode; dong KHONG KHOP SPEC co AssemblyStatus NULL nen roi vao 'else' va IM LANG nhan 80 ngay, KHONG bao loi. Vay 'else 80' ganh HAI nhom rat khac nhau: xe cuu thuong (dung y do) va SPEC SAI/THIEU (loi du lieu bi che). Da do bang noSpecMatchCount; KHONG tu doi thanh loi.",
                postCheckNote = "HAI HAU KIEM CHAN CUNG: sau khi dien, nguon select lai cac dong con NULL; CON BAT KY DONG NAO ==> NEM WorkingDayNotBeSet / WorkingDayNotBeSet_GrtDateEnd kem 7 tham so chan doan tu Rows[0]. Lich lam viec chua khai bao du xa la CA LENH HONG, khong phai 'de trong roi tinh sau'.",
                twoDbNote = "Nguon ghi CA _dbMain va _dbWH o ca BON buoc - cung khuon #B75/#B76, khong phai 2-phase commit.",
                noSuffixNote = "Ten biz KHONG co hau to _NewYYYYMMDD - hiem gap trong 2010.HTC; dung dung ten khi tra cuu.",
                paramDebt = "NO: Calendar_DepositDuty_DayT / Calendar_GrtDuty_DayT nam o bang tham so he thong chua co trong MiniHTC. KHONG doan - nhan qua query. Chu thich nguon ghi GrtDuty = 7 ngay nhung VAN KHONG dat mac dinh: chu thich khong phai du lieu."
            });
        }).RequireAuthorization();

        app.MapGet("/api/dms40/so-root-approvals", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.Dms40SoRootApprovals.Where(x => x.OrgId == t.OrgId).OrderByDescending(x => x.Id).Take(100)
                .Select(x => new { x.ApprovalNo, x.RuleType, x.AffectedCount, x.RunAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #5481 â€” hĂ nh vi HIá»†N Táº I lĂ  stub (xem comment phĂ­a trĂªn): blanket approve/cancel má»i SO Status=="P",
        // KHĂ”NG khá»›p thuáº­t toĂ¡n cung-cáº§u/FinishAuto tháº­t. Giá»¯ nguyĂªn Ä‘á»ƒ khĂ´ng half-implement; Ä‘Ă£ ghi ná»£ Ä‘áº§y Ä‘á»§.
        app.MapPost("/api/dms40/so-root-approvals/run", async (Dms40ApproveDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rule = (dto.RuleType ?? "").Trim();
            if (!_d4OsoraRules.Contains(rule)) return Results.BadRequest(new { error = "Luáº­t khĂ´ng há»£p lá»‡ (Rule1|Rule2|Rule2A|Rule3|RuleCancel)." });
            var pending = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && o.Status == "P").ToListAsync();
            var now = DateTime.Now;
            if (rule == "RuleCancel")
                foreach (var o in pending) { o.Status = "C"; o.RejectReason = "Há»§y tá»± Ä‘á»™ng (" + rule + ")"; o.RejectedAt = now; }
            else
                foreach (var o in pending) { o.Status = "A2"; o.Approved1At = now; o.Approved2At = now; }
            var no = "D4OSORA" + DateTime.Now.ToString("yyMMddHHmmss");
            var log = new Dms40SoRootApproval { OrgId = t.OrgId, ApprovalNo = no, RuleType = rule, AffectedCount = pending.Count, RunAt = now };
            db.Dms40SoRootApprovals.Add(log);
            await db.SaveChangesAsync();
            return Results.Ok(new { log.ApprovalNo, log.RuleType, affected = pending.Count });
        }).RequireAuthorization();


        // Äá»•i sá»‘ Ä‘Æ¡n hĂ ng SO (port 1:1 FrmOrderSOModify, DMSales.Foton/Sales). Chá»‰ Ä‘á»•i khi cĂ²n Draft; mĂ£ má»›i khĂ´ng Ä‘Æ°á»£c trĂ¹ng.
        app.MapPost("/api/salesorders/{no}/rename-code", async (string no, SoRenameDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SoCode == no);
            if (o is null) return Results.NotFound(new { no });
            var newCode = (dto.NewSoCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(newCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ Ä‘Æ¡n hĂ ng má»›i." });
            if (o.Status != "P") return Results.BadRequest(new { error = "Chá»‰ Ä‘á»•i sá»‘ Ä‘Æ¡n hĂ ng khi Ä‘Æ¡n cĂ²n chá» duyá»‡t (P)." });
            if (newCode != no && await db.SalesOrders.AnyAsync(x => x.OrgId == t.OrgId && x.SoCode == newCode))
                return Results.BadRequest(new { error = $"Sá»‘ Ä‘Æ¡n hĂ ng '{newCode}' Ä‘Ă£ tá»“n táº¡i." });
            var oldCode = o.SoCode;
            o.SoCode = newCode;
            await db.SaveChangesAsync();
            return Results.Ok(new { oldCode, newCode = o.SoCode });
        }).RequireAuthorization();


        // ===== Packing List (PackingList/PL â€” port 1:1 FrmNewPL/FrmMngPL, DMSales.Foton) =====
        // ===== #162: Má»C VĂ’NG Äá»œI XE THEO VIN (VIN_MyStatus) =====
        // Nguá»“n: DataWH/Biz.HTC.WH.cs:33899 (csproj 272) â€” ContractPackingListCreate_New20190923, ghi táº¡i 35533.
        // BÆ¯á»C 3B: hĂ m báº¯t Ä‘áº§u cĂ¹ng dĂ²ng 33899 á»Ÿ Cáº¢ HAI mĂ¡y, vĂ¹ng 1767 dĂ²ng md5 d5407aae KHá»P.
        app.MapGet("/api/vinmystatus", async (AppDbContext db, ITenantContext t, string? vin, string? pending) =>
        {
            var q = db.VinMyStatuses.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN == vin!.Trim().ToUpperInvariant());
            // "pending=1": xe Ä‘Ă£ dá»±ng má»‘c nhÆ°ng CHÆ¯A map VIN vĂ  CHÆ¯A xuáº¥t kho â€” Ä‘Ăºng tráº¡ng thĂ¡i nguá»“n táº¡o ra.
            if (pending == "1") q = q.Where(x => x.MapDateTime == null && x.DeliveryOutDate == null);
            var items = await q.OrderByDescending(x => x.Id).Take(1000).Select(x => new {
                x.VIN, x.MapDateTime, x.DeliveryOutDate, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/packinglists", async (AppDbContext db, ITenantContext t, string? lc, string? port) =>
        {
            var query = db.PackingLists.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(lc)) query = query.Where(p => p.LcNo == lc);
            if (!string.IsNullOrWhiteSpace(port)) query = query.Where(p => p.PortCode == port);
            var items = await query.OrderByDescending(p => p.Id).Take(500).Select(p => new
            {
                p.PLNo, p.LcNo, p.PortCode, p.PLType, p.DeclarationNo, p.ShippingDateStart, p.ShippingDateEndExpected, p.ShippingDateEnd, p.PLStatus, p.CreatedAt,
                p.CreatedDate, p.CreatedBy,   // #Round124 Â§12: TblCT_PackingList.CreatedDate/CreatedBy
                p.LogLUDateTime, p.LogLUBy,   // #B81 Â§12
                vins = db.PackingListVins.Count(v => v.OrgId == t.OrgId && v.PLId == p.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/packinglists", async (PackingListDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.LcNo)) return Results.BadRequest(new { error = "Cáº§n sá»‘ LC.", errorCode = "ContractPackingListCreate_ImportantParamBeBlank" });
            if (dto.ShippingDateStart is null) return Results.BadRequest(new { error = "ChÆ°a cĂ³ thĂ´ng tin ngĂ y lĂªn tĂ u.", errorCode = "ContractPackingListCreate_ImportantParamBeBlank" });
            if (dto.ShippingDateEndExpected is null) return Results.BadRequest(new { error = "ChÆ°a cĂ³ thĂ´ng tin ngĂ y DK Ä‘áº¿n cáº£ng.", errorCode = "ContractPackingListCreate_ImportantParamBeBlank" });
            if (dto.ShippingDateEndExpected.Value < dto.ShippingDateStart.Value)
                return Results.BadRequest(new { error = "NgĂ y dá»± kiáº¿n Ä‘áº¿n cáº£ng khĂ´ng Ä‘Æ°á»£c sá»›m hÆ¡n ngĂ y lĂªn tĂ u.", errorCode = "ContractPackingListCreate_InvalidShippingDateEndExpected" });
            var vins = (dto.Vins ?? new()).Where(v => !string.IsNullOrWhiteSpace(v.Vin)).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "VIN trong danh sĂ¡ch khĂ´ng Ä‘Æ°á»£c trá»‘ng!", errorCode = "ContractPackingListCreate_TableDetailBeBlank" });
            var dupe = vins.GroupBy(v => v.Vin.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bá»‹ trĂ¹ng!", errorCode = "ContractPackingListCreate_DuplicateKeyDetail", vin = dupe.Key });
            var whoPl = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowPl = DateTime.Now;
            var no = "PL" + nowPl.ToString("yyMMddHHmmss");
            var p = new PackingList { OrgId = t.OrgId, PLNo = no, LcNo = dto.LcNo.Trim(), PortCode = dto.PortCode, PLType = dto.PLType, DeclarationNo = dto.DeclarationNo?.Trim(), ShippingDateStart = dto.ShippingDateStart.Value, ShippingDateEndExpected = dto.ShippingDateEndExpected.Value,
                CreatedDate = dto.CreatedDate ?? nowPl, CreatedBy = dto.CreatedBy ?? whoPl,   // #Round124 Â§12
                LogLUDateTime = nowPl, LogLUBy = whoPl,
                // đŸ”´ #123 parity CT_PackingList: nguá»“n gĂ¡n ngĂ y Ä‘áº¿n cáº£ng THá»°C Táº¾ báº±ng ngĂ y dá»± kiáº¿n ngay khi táº¡o
                // (Biz.HTC.WH.cs:34688-34689), vĂ  Ä‘áº·t PLStatus = Stage.Finished ("F") NGAY â€” nhĂ¡nh Ä‘áº·t "P" theo
                // PLType != HTMV Ä‘Ă£ bá»‹ COMMENT á»Ÿ nguá»“n (34691-34693).
                ShippingDateEnd = dto.ShippingDateEndExpected.Value, PLStatus = "F" };
            db.PackingLists.Add(p); await db.SaveChangesAsync();
            foreach (var v in vins)
                db.PackingListVins.Add(new PackingListVin { OrgId = t.OrgId, PLId = p.Id, Vin = v.Vin.Trim().ToUpperInvariant(), CrateType = v.CrateType,
                    CreatedDate = v.CreatedDate ?? nowPl, CreatedBy = v.CreatedBy ?? whoPl, LogLUDateTime = nowPl, LogLUBy = whoPl });   // #Round124 Â§12
            // ===== #162 side-effect: nguá»“n `ContractPackingListCreate_New20190923` ghi Bá»N báº£ng =====
            //   CT_PackingList Â· Car_VIN Â· VIN_MyStatus Â· Mng_Device_Car â€” port cÅ© chá»‰ cĂ³ hai báº£ng Ä‘áº§u.
            foreach (var v in vins)
            {
                var vinUp = (v.Vin ?? "").Trim().ToUpperInvariant();
                // (1) dá»±ng Má»C vĂ²ng Ä‘á»i cho VIN, hai má»‘c Ä‘á»ƒ NULL Ä‘Ăºng nhÆ° nguá»“n (Ä‘iá»n á»Ÿ bÆ°á»›c sau).
                if (vinUp.Length > 0 && !await db.VinMyStatuses.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vinUp))
                    db.VinMyStatuses.Add(new VinMyStatus { OrgId = t.OrgId, VIN = vinUp,
                        MapDateTime = null, DeliveryOutDate = null, LogLUDateTime = nowPl, LogLUBy = whoPl });

                // (2) gáº¯n THIáº¾T Bá» cá»§a xe: nguá»“n KHĂ”NG nháº­n tá»« Ä‘áº§u vĂ o mĂ  JOIN Mst_DeviceType_Spec
                //     theo Car_VIN.ActualSpec (lá»c FlagActive='1') â‡’ suy ra theo SPEC THá»°C Táº¾ cá»§a xe.
                var carVin = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == vinUp);
                if (carVin is not null)
                {
                    if (!string.IsNullOrWhiteSpace(p.DeclarationNo)) carVin.DeclarationNo = p.DeclarationNo;
                    var devTypes = await db.DeviceTypeSpecs
                        .Where(d => d.OrgId == t.OrgId && d.SpecCode == carVin.SpecCode && d.FlagActive == "1")
                        .Select(d => d.DeviceTypeCode).Distinct().ToListAsync();
                    foreach (var dt in devTypes)
                    {
                        if (await db.DeviceCars.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vinUp && x.DeviceTypeCode == dt)) continue;
                        db.DeviceCars.Add(new DeviceCar { OrgId = t.OrgId, VIN = vinUp, ModelCode = carVin.ModelCode,
                            SpecCode = carVin.SpecCode, DeviceTypeCode = dt,
                            LogLUDateTime = nowPl, LogLUBy = whoPl });
                    }
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PLNo, p.LcNo, p.DeclarationNo, vins = vins.Count, p.CreatedDate, p.CreatedBy, p.LogLUDateTime, p.LogLUBy });
        }).RequireAuthorization();


        app.MapGet("/api/storagetransactions/reftypes", () => Results.Ok(new
        {
            refTypes = storageRefTypeNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            note = "FlagInDay báº­t khi xe rá»i kho ngay trong ngĂ y vĂ o â€” chá»‰ tĂ­nh phĂ­ lÆ°u kho ngĂ y Ä‘Ă³ cho kho xuáº¥t.",
        })).RequireAuthorization();


        app.MapGet("/api/storagetransactions", async (
            AppDbContext db, ITenantContext t, string? vin, string? refNo, string? refType, string? storageCode) =>
        {
            // #4762 â€” re-verify: Sto_StorageTransaction_AddX (Biz.HTC.WH.cs:212240) guard list khá»›p Ä‘Ăºng (TableBeBlank/
            // DuplicateVIN/VINIsEmpty/RefNoIsEmpty/RefTypeIsEmpty/StorageCodeIsEmpty active; StorageCodeToIsEmpty/
            // DTimeToIsEmpty bá»‹ comment :212369/:212393 â€” Mini khĂ´ng port Ä‘Ăºng 2 guard Ä‘Ă£ táº¯t nĂ y). FlagInDay SQL
            // (:212425-212442) khá»›p Ä‘Ăºng logic Mini: kho Äáº¾N cá»§a dĂ²ng cÅ© = kho ÄI dĂ²ng má»›i, cĂ¹ng ngĂ y.
            var qy = db.StorageTransactions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(x => x.Vin == vin);
            if (!string.IsNullOrWhiteSpace(refNo)) qy = qy.Where(x => x.RefNo == refNo);
            if (!string.IsNullOrWhiteSpace(refType)) qy = qy.Where(x => x.RefType == refType);
            if (!string.IsNullOrWhiteSpace(storageCode)) qy = qy.Where(x => x.StorageCode == storageCode || x.StorageCodeTo == storageCode);
            var items = await qy.OrderBy(x => x.Vin).ThenBy(x => x.DTimeFrom).Take(1000).Select(x => new
            {
                x.Id, x.Vin, x.RefNo, x.RefType, x.StorageCode, x.StorageCodeTo, x.DTimeFrom, x.DTimeTo,
                x.FlagInDay, x.Remark, x.CreatedBy, x.CreatedDTime,
                stillInStorage = x.StorageCodeTo == null,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, inStorage = items.Count(i => i.stillInStorage), items });
        }).RequireAuthorization();


        // Ghi giao dá»‹ch kho theo LĂ” â€” port Ä‘á»§ chuá»—i guard cá»§a Sto_StorageTransaction_AddX.
        app.MapPost("/api/storagetransactions", async (
            List<StorageTransactionDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Danh sĂ¡ch giao dá»‹ch kho trá»‘ng." });

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var prepared = new List<StorageTransaction>();
            var actor = user.Identity?.Name ?? "system";

            foreach (var r in rows)
            {
                var vin = (r.Vin ?? "").Trim();
                // Guard nguá»“n: cĂ¡c trÆ°á»ng Báº®T BUá»˜C. StorageCodeTo/DTimeTo KHĂ”NG báº¯t buá»™c â€”
                // nguá»“n cĂ³ sáºµn 2 guard cho chĂºng nhÆ°ng Ä‘Ă£ COMMENT (luáº­t "port dĂ²ng active").
                if (vin.Length == 0) return Results.BadRequest(new { error = "CĂ³ dĂ²ng thiáº¿u sá»‘ khung (VIN)." });
                var refNo = (r.RefNo ?? "").Trim();
                if (refNo.Length == 0) return Results.BadRequest(new { error = $"VIN {vin}: chÆ°a nháº­p sá»‘ chá»©ng tá»« (RefNo)." });
                var refType = (r.RefType ?? "").Trim().ToUpperInvariant();
                if (refType.Length == 0) return Results.BadRequest(new { error = $"VIN {vin}: chÆ°a nháº­p loáº¡i chá»©ng tá»« (RefType)." });
                if (!storageRefTypeNames.ContainsKey(refType))
                    return Results.BadRequest(new { error = $"VIN {vin}: loáº¡i chá»©ng tá»« khĂ´ng há»£p lá»‡ (chá»‰ PL/BBGN)." });
                var storageCode = (r.StorageCode ?? "").Trim();
                if (storageCode.Length == 0) return Results.BadRequest(new { error = $"VIN {vin}: chÆ°a nháº­p mĂ£ kho." });
                if (r.DTimeFrom is null) return Results.BadRequest(new { error = $"VIN {vin}: chÆ°a nháº­p thá»i Ä‘iá»ƒm vĂ o kho." });

                // Guard nguá»“n: TRĂ™NG VIN trong cĂ¹ng má»™t lĂ´ input.
                if (!seen.Add(vin)) return Results.BadRequest(new { error = $"VIN {vin} bá»‹ láº·p trong cĂ¹ng má»™t lĂ´." });

                // Guard nguá»“n (Sto_StorageTransaction_Check, FlagExist = Inactive): cáº·p (VIN, RefNo) Ä‘Ă£ tá»“n táº¡i thĂ¬ Cáº¤M ghi láº¡i.
                var dup = await db.StorageTransactions.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vin && x.RefNo == refNo);
                if (dup) return Results.BadRequest(new { error = $"VIN {vin} Ä‘Ă£ cĂ³ giao dá»‹ch kho vá»›i chá»©ng tá»« {refNo}." });

                // đŸ”´ Luáº­t FlagInDay (áº£nh hÆ°á»Ÿng TIá»€N): cĂ³ giao dá»‹ch trÆ°á»›c cá»§a chĂ­nh VIN nĂ y rá»i kho ÄĂNG TRONG NGĂ€Y
                // xe vĂ o kho má»›i, vĂ  kho Äáº¾N cá»§a giao dá»‹ch cÅ© chĂ­nh lĂ  kho ÄI cá»§a giao dá»‹ch má»›i.
                var day = r.DTimeFrom.Value.Date;
                var inDay = await db.StorageTransactions.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vin
                    && x.StorageCodeTo == storageCode && x.DTimeTo != null
                    && x.DTimeTo.Value.Date == day);

                prepared.Add(new StorageTransaction
                {
                    OrgId = t.OrgId, Vin = vin, RefNo = refNo, RefType = refType, StorageCode = storageCode,
                    StorageCodeTo = string.IsNullOrWhiteSpace(r.StorageCodeTo) ? null : r.StorageCodeTo!.Trim(),
                    DTimeFrom = r.DTimeFrom.Value, DTimeTo = r.DTimeTo,
                    FlagInDay = inDay ? "1" : "0", Remark = r.Remark, CreatedBy = actor,
                });
            }

            db.StorageTransactions.AddRange(prepared);
            await db.SaveChangesAsync();
            return Results.Ok(new { created = prepared.Count, inDay = prepared.Count(x => x.FlagInDay == "1"),
                items = prepared.Select(x => new { x.Id, x.Vin, x.RefNo, x.RefType, x.StorageCode, x.FlagInDay }) });
        }).RequireAuthorization();


        // Sinh giao dá»‹ch kho tá»« PACKING LIST â€” port vĂ¹ng Ä‘Ă£ sá»­a á»Ÿ báº£n mĂ¡y 150 (CarVINUpdateMulti_New20181119).
        // đŸ”´ Guard Má»I cá»§a báº£n 150: KHĂ”NG gá»i hĂ m ghi khi khĂ´ng cĂ²n dĂ²ng nĂ o cáº§n ghi.
        // Báº£n laptop gá»i tháº³ng â‡’ ghi kho vá»›i lĂ´ Rá»–NG.
        app.MapPost("/api/packinglists/{no}/storage-transactions", async (
            string no, List<PackingListStorageDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var pl = await db.PackingLists.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PLNo == no);
            if (pl is null) return Results.NotFound(new { no });
            if (rows is null) rows = new List<PackingListStorageDto>();

            var plVins = await db.PackingListVins.Where(x => x.OrgId == t.OrgId && x.PLId == pl.Id)
                .Select(x => x.Vin).ToListAsync();
            var vinSet = new HashSet<string>(plVins, StringComparer.OrdinalIgnoreCase);

            var actor = user.Identity?.Name ?? "system";
            var prepared = new List<StorageTransaction>();
            var skippedNoStoreDate = 0; var skippedExisted = 0; var skippedNotInPl = 0;

            foreach (var r in rows)
            {
                var vin = (r.Vin ?? "").Trim();
                if (vin.Length == 0 || !vinSet.Contains(vin)) { skippedNotInPl++; continue; }
                // Nguá»“n chá»‰ ghi cho VIN CĂ“ ngĂ y nháº­p kho (StoreDate).
                if (r.StoreDate is null) { skippedNoStoreDate++; continue; }
                // Nguá»“n chá»‰ ghi khi CHÆ¯A cĂ³ giao dá»‹ch (VIN, RefNo) â€” cĂ³ rá»“i thĂ¬ bá» qua, KHĂ”NG bĂ¡o lá»—i.
                if (await db.StorageTransactions.AnyAsync(x => x.OrgId == t.OrgId && x.Vin == vin && x.RefNo == no))
                { skippedExisted++; continue; }
                if (prepared.Any(x => string.Equals(x.Vin, vin, StringComparison.OrdinalIgnoreCase))) { skippedExisted++; continue; }

                var day = r.StoreDate.Value.Date;
                var storageCode = (r.StorageCodeCurrent ?? "").Trim();
                var inDay = storageCode.Length > 0 && await db.StorageTransactions.AnyAsync(x => x.OrgId == t.OrgId
                    && x.Vin == vin && x.StorageCodeTo == storageCode && x.DTimeTo != null && x.DTimeTo.Value.Date == day);

                prepared.Add(new StorageTransaction
                {
                    OrgId = t.OrgId, Vin = vin, RefNo = no,
                    RefType = "PL",                       // TConst.Sto_StorageTransaction_RefType.PL
                    StorageCode = storageCode,
                    StorageCodeTo = null,                 // nguá»“n ghi DBNull â€” xe má»›i vĂ o kho, chÆ°a xuáº¥t
                    DTimeFrom = r.StoreDate.Value,
                    DTimeTo = null, Remark = null,
                    FlagInDay = inDay ? "1" : "0", CreatedBy = actor,
                });
            }

            // đŸ”´ ChĂ­nh lĂ  guard báº£n 150: khĂ´ng cĂ³ dĂ²ng nĂ o thĂ¬ KHĂ”NG ghi gĂ¬ cáº£.
            if (prepared.Count == 0)
                return Results.Ok(new { plNo = no, created = 0, skippedNoStoreDate, skippedExisted, skippedNotInPl,
                    note = "KhĂ´ng cĂ³ VIN nĂ o cáº§n ghi giao dá»‹ch kho â€” khĂ´ng gá»i ghi (guard báº£n mĂ¡y 150)." });

            db.StorageTransactions.AddRange(prepared);
            await db.SaveChangesAsync();
            return Results.Ok(new { plNo = no, created = prepared.Count, skippedNoStoreDate, skippedExisted, skippedNotInPl,
                items = prepared.Select(x => new { x.Vin, x.StorageCode, x.DTimeFrom, x.FlagInDay }) });
        }).RequireAuthorization();


        app.MapGet("/api/packinglists/{no}/vins", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var p = await db.PackingLists.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PLNo == no);
            if (p is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y packing list {no}.", errorCode = "CommonAppData_ContractPackingListNotFound", no });
            var vins = await db.PackingListVins.Where(v => v.OrgId == t.OrgId && v.PLId == p.Id)
                .Select(v => new { v.Vin, v.CrateType, v.CreatedDate, v.CreatedBy, v.LogLUDateTime, v.LogLUBy }).ToListAsync();   // #Round124 Â§12
            return Results.Ok(new { p.PLNo, p.LcNo, p.CreatedDate, p.CreatedBy, count = vins.Count, vins });
        }).RequireAuthorization();


        // #4301 â€” ÄĂƒ XOĂ "/api/foreigncontracts*" (ForeignContract/ForeignContractLine, báº£ng tá»± táº¡o free-form
        // RefNo+LcTemp): trĂ¹ng nghiá»‡p vá»¥ vá»›i "/api/contractoverseas*" (CtContractOversea, ~dĂ²ng 12235) â€” báº£n ÄĂ“
        // má»›i Ä‘Ăºng kiáº¿n trĂºc nguá»“n tháº­t (CO "claim" dĂ²ng PI cĂ³ sáºµn qua ContractContractOverseaCreate_New20181119,
        // Ä‘á»§ guard MinLength(5)/not-found/belong-to-another-contract). Báº£n free-form lĂ  code cháº¿t tá»« fire trÆ°á»›c
        // khi cĂ³ báº£n Ä‘Ăºng â€” wwwroot/forcontract.html Ä‘Ă£ trá» láº¡i sang /api/contractoverseas*.

        // ===== Äá» nghá»‹ giáº¥y tá» xe (CarDocRequest/DR â€” port 1:1 FrmNewDR/FrmMngDR, DMSales.Foton) =====
        app.MapGet("/api/cardocrequests", async (AppDbContext db, ITenantContext t, string? status, string? dealer) =>
        {
            var query = db.CarDocRequests.Where(r => r.OrgId == t.OrgId);
            // #374 DRListStatus mĂ£ nguá»“n; váº«n nháº­n tĂªn cÅ© Draft/Done/Rejected Ä‘á»ƒ khĂ´ng vá»¡ client.
            if (!string.IsNullOrWhiteSpace(status))
            {
                var stC = status.Trim() switch { "Draft" => "P", "Done" => "F", "Rejected" => "R", var x => x };
                query = query.Where(r => r.Status == stC);
            }
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(r => r.DealerCode == dealer);
            var items = await query.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.RequestNo, r.DealerCode, r.ReceivedPerson, r.ReceivedAddress, r.Status, r.TypeCRR, r.CreatedAt, r.DoneAt,
                cars = db.CarDocRequestCars.Count(c => c.OrgId == t.OrgId && c.RequestId == r.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/cardocrequests", async (CarDocRequestDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ReceivedPerson)) return Results.BadRequest(new { error = "Cáº§n ngÆ°á»i nháº­n." });
            if (string.IsNullOrWhiteSpace(dto.ReceivedAddress)) return Results.BadRequest(new { error = "Cáº§n Ä‘á»‹a chá»‰ nháº­n." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.CarId)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 xe." });
            var dupe = cars.GroupBy(c => c.CarId.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"Xe {dupe.Key} bá»‹ trĂ¹ng!" });
            // #1241 SUA BUG THAT: CarDocReqTypeCRR (Car_DocReqDtl.TypeCRR) truoc day khong co tren DTO va khong
            // tung duoc ghi khi tao dong â‡’ 3 guard doc lai cot nay (dong ~23967/55186/55191) LUON bi vo hieu
            // (NULL khong bao gio khop "NORMAL"/"SPECIAL"). Bo sung tham so + validate "Báº£n 2024 chá»‰ cháº¥p nháº­n
            // NORMAL hoáº·c DEALER" theo doc-comment cua entity.
            foreach (var c in cars)
            {
                var typeCrr = (c.CarDocReqTypeCRR ?? "NORMAL").Trim().ToUpperInvariant();
                if (typeCrr is not ("NORMAL" or "DEALER")) return Results.BadRequest(new { error = $"Xe {c.CarId}: CarDocReqTypeCRR pháº£i lĂ  NORMAL hoáº·c DEALER (Ä‘ang '{typeCrr}')." });
            }
            var no = "DR" + DateTime.Now.ToString("yyMMddHHmmss");
            // #B31 â€” `TypeCRR` pháº£i náº±m trong Tá»ª Vá»°NG `TConst.CarDocReqType`; khĂ´ng tá»± cháº¿ giĂ¡ trá»‹ má»›i.
            var typeCRR = string.IsNullOrWhiteSpace(dto.TypeCRR) ? "NORMAL" : dto.TypeCRR.Trim().ToUpperInvariant();
            if (typeCRR is not ("NORMAL" or "SPECIAL" or "DEALER" or "DEALERTCG"))
                return Results.BadRequest(new { error = $"TypeCRR '{typeCRR}' khĂ´ng há»£p lá»‡.", allowed = new[] { "NORMAL", "SPECIAL", "DEALER", "DEALERTCG" } });
            var r = new CarDocRequest { OrgId = t.OrgId, RequestNo = no, DealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant(), ReceivedPerson = dto.ReceivedPerson.Trim(), ReceivedAddress = dto.ReceivedAddress.Trim(), Status = "P", TypeCRR = typeCRR };   // #374 TConst.Stage.Pending
            db.CarDocRequests.Add(r); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.CarDocRequestCars.Add(new CarDocRequestCar { OrgId = t.OrgId, RequestId = r.Id, CarId = c.CarId.Trim().ToUpperInvariant(), Remark = c.Remark, DeliveryStartDate = c.DeliveryStartDate, CarDocReqTypeCRR = (c.CarDocReqTypeCRR ?? "NORMAL").Trim().ToUpperInvariant(), DealerCodeInvoice = c.DealerCodeInvoice, DRListCode = c.DRListCode, ReceivedDateInvoice = c.ReceivedDateInvoice });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RequestNo, r.ReceivedPerson, r.TypeCRR, cars = cars.Count, status = r.Status });
        }).RequireAuthorization();


        app.MapGet("/api/cardocrequests/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.CarDocRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestNo == no);
            if (r is null) return Results.NotFound(new { no });
            var cars = await db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId && c.RequestId == r.Id)
                .Select(c => new { c.CarId, c.Remark, c.DeliveryStartDate, c.CarDocReqTypeCRR, c.DRDtlStatus, c.RejectDate, c.RejectBy, c.LogLUDateTime, c.LogLUBy, c.DealerCodeInvoice, c.DRListCode, c.ReceivedDateInvoice }).ToListAsync();
            return Results.Ok(new { r.RequestNo, r.Status, r.TypeCRR, count = cars.Count, cars, r.DealerCode, r.ReceivedPerson, r.ReceivedAddress, r.CreatedAt, r.DoneAt, r.RejectReason, r.RejectedAt /*merge session-a*/  });
        }).RequireAuthorization();



        // ===== #B39 HUá»¶ DĂ’NG XE Cá»¦A Äá»€ NGHá» GIáº¤Y Tá»œ â€” `CarDocReqDtlCancel_New20210223` =====
        // Trace LIVE: `FrmMngDocReqDealer` â†’ `salesSv.CancelCDRDetail(strDRListCode, List<string> lstVin)`
        //   (`SalesService.cs:25935`) â†’ WS `CarDocReqDtlCancel` (`WSHTC.asmx.cs:38387`) â†’
        //   **`_biz.CarDocReqDtlCancel_New20210223`** (`DataWH/Biz.HTC.WH.cs:82986`).
        //   â ï¸ **4 báº£n CHáº¾T** cĂ¹ng há»: `Delete.BizHTC.Report.cs:118296` (khĂ´ng háº­u tá»‘) vĂ  `:118610`
        //      (`_New20181115`), `DataWH/Delete.Biz.HTC.WH.My.cs:18445` (`_New20181119`), vĂ  báº£n trong
        //      `Biz.HTC.WH.Rel.20230823.cs:79103` (file ngoĂ i `TERP.BizHTC.csproj`).
        // đŸ”´ ÄĂ¢y lĂ  **bÆ°á»›c Báº®T BUá»˜C TRÆ¯á»C** lá»‡nh xoĂ¡ Ä‘Ă£ port á»Ÿ #B31: `Car_DocReqDtlDelete` chá»‰ nháº­n dĂ²ng
        //    Ä‘ang á»Ÿ `"C"`. TrÆ°á»›c lÆ°á»£t nĂ y MiniHTC **khĂ´ng cĂ³ Ä‘Æ°á»ng nĂ o Ä‘Æ°a dĂ²ng vá» "C"** â‡’ lá»‡nh xoĂ¡ vĂ´ dá»¥ng.
        // đŸ”´ Äáº§u vĂ o lĂ  **má»™t `DRListCode` + DANH SĂCH VIN**, nguá»“n láº·p tá»«ng VIN trong CĂ™NG transaction.
        // đŸ”´ `alColumnEffective` Ä‘Ăºng **4 cá»™t** (`:83262-83266`): `DRDtlStatus = Stage.Cancel ("C")` Â·
        //    `CancelDate` Â· `CancelBy` Â· `Remark`. Nguá»“n tĂ¡ch háº³n cáº·p HUá»¶ vá»›i cáº·p Tá»ª CHá»I (`RejectDate`/`RejectBy`).
        // đŸ”´ NÄ‚M guard, trong Ä‘Ă³ **hai guard cuá»‘i chĂ­nh lĂ  Ná»¢ Ä‘Ă£ ghi á»Ÿ #B31** â€” nay Ä‘á»c Ä‘Æ°á»£c SQL nĂªn Ä‘Ă³ng luĂ´n:
        //    Â· `_ExistAnotherSpecial` â€” chĂº thĂ­ch nguá»“n: *"Muá»‘n há»§y Äá» nghá»‹ Normal â‡’ pháº£i há»§y ÄN Special trÆ°á»›c"*;
        //    Â· `_ExistInvoice` â€” `VAT_HTCInvoiceDetail.HTCInvoiceCode` hoáº·c `VAT_TCGInvoiceDetail.TCGInvoiceCode`;
        //    Â· `_ExistRedeem` â€” `RD_ReqRedeemDtl` join **`DRListCode` VĂ€ `VIN`**, chá»‰ dĂ²ng `DMReqDtlStatus not in ('R','C')`;
        //    Â· `_ExistRDInvoice` â€” `RD_ReqInvoiceDtl` join **CHá»ˆ theo `VIN`** (KHĂ”NG kĂ¨m `DRListCode` â€” khĂ¡c háº³n
        //      nhĂ¡nh giáº£i cháº¥p ngay bĂªn trĂªn; chĂ©p nháº§m lĂ  Ä‘á»•i háº³n nghiá»‡p vá»¥), dĂ²ng `RDReqIvDtlStatus not in ('R','C')`.
        // #375 Duyá»‡t Äáº¦U Ä‘á» nghá»‹ â€” port `CarDocReqApprove1_New20190722` (BizHTC.zTemp.cs:10375; WS WSHTC.64 â€” LIVE, báº£n _New20181119 khĂ´ng cĂ²n gá»i).
        //   myCar_CheckCarDocReq: tá»“n táº¡i + DRListStatus âˆˆ {P}. TypeCRR = NORMAL â‡’ A2 (ghi ApprovedDate2/By2 cĂ¹ng lĂºc); loáº¡i khĂ¡c â‡’ A1.
        //   ApprovedDate1/By1 luĂ´n ghi. DĂ’NG: DRDtlStatus + ApprovedDate1/By1 (+Date2/By2 khi NORMAL) + LogLU*.
        //   đŸ”´ Lá»–I NGUá»’N ghi nháº­n: cĂ¢u UPDATE dĂ²ng dĂ¹ng @DRDtlStatus/@LogLUDateTime/@LogLUBy/@strDRListCode nhÆ°ng ExecNonQuery KHĂ”NG truyá»n
        //   tham sá»‘ â‡’ T-SQL "Must declare the scalar variable" â‡’ cáº£ giao dá»‹ch rollback. Port theo Ă Äá»NH: dĂ²ng nháº­n cĂ¹ng tráº¡ng thĂ¡i vá»›i Ä‘áº§u.
        //   Gá»­i email (DMS40_Email_BatchSendEmail_SendCarDocReq*) â€” há»‡ ngoĂ i, khĂ´ng port.
        app.MapPost("/api/cardocrequests/{no}/approve1", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.CarDocRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestNo == no);
            if (r is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y Ä‘á» nghá»‹ {no}.", code = "myCar_CheckCarDocReq_NotExist" });
            if (r.Status != "P") return Results.BadRequest(new { error = $"Äá» nghá»‹ Ä‘ang '{r.Status}', chá»‰ duyá»‡t Ä‘Æ°á»£c khi 'P'.", code = "myCar_CheckCarDocReq_StatusNotMatched", r.Status });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var isNormal = string.Equals(r.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase);
            r.Status = isNormal ? "A2" : "A1";
            if (isNormal) { r.ApprovedDate2 = now; r.ApprovedBy2 = who; }
            r.ApprovedDate1 = now; r.ApprovedBy1 = who;
            var lines = await db.CarDocRequestCars.Where(x => x.OrgId == t.OrgId && x.RequestId == r.Id).ToListAsync();
            foreach (var l in lines)
            {
                l.DRDtlStatus = r.Status; l.ApprovedDate1 = now; l.ApprovedBy1 = who;
                if (isNormal) { l.ApprovedDate2 = now; l.ApprovedBy2 = who; }
                l.LogLUDateTime = now; l.LogLUBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RequestNo, r.Status, r.TypeCRR, lines = lines.Count, r.ApprovedDate1, r.ApprovedBy1, r.ApprovedDate2, r.ApprovedBy2 });
        }).RequireAuthorization();


        app.MapPost("/api/cardocrequests/{no}/cars/cancel", async (string no, CdrCancelDto dto,
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            // `CarDocReqDtlCancel_TblVINTblNotFound` / `_TblVINTblNotInvalid`
            var vins = (dto.Vins ?? new()).Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim().ToUpperInvariant()).Distinct().ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n xe nĂ o Ä‘á»ƒ huá»·.", guard = "CarDocReqDtlCancel_TblVINTblNotFound" });

            var r = await db.CarDocRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestNo == no);
            if (r is null) return Results.NotFound(new { no });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var lines = await db.CarDocRequestCars.Where(x => x.OrgId == t.OrgId && x.RequestId == r.Id && vins.Contains(x.CarId)).ToListAsync();

            // Nguá»“n láº·p tá»«ng VIN trong CĂ™NG má»™t transaction â‡’ validate háº¿t trÆ°á»›c, ghi sau.
            foreach (var vin in vins)
            {
                // `myCar_CheckCar_DocReqDtl(â€¦, Flag.Active)`
                var line = lines.FirstOrDefault(x => x.CarId == vin);
                if (line is null) return Results.BadRequest(new { error = $"Xe {vin} khĂ´ng náº±m trong Ä‘á» nghá»‹ {no}." });

                // GUARD 1 â€” chĂ©o NORMAL â†” SPECIAL.
                if (string.Equals(r.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase))
                {
                    var aliveSpecial = await (
                        from c in db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId && c.CarId == vin && c.DRDtlStatus != "R" && c.DRDtlStatus != "C")
                        join h in db.CarDocRequests.Where(h => h.OrgId == t.OrgId && h.Id != r.Id
                                                               && h.TypeCRR != "NORMAL" && h.Status != "R" && h.Status != "C")
                             on c.RequestId equals h.Id
                        select h.RequestNo).FirstOrDefaultAsync();
                    if (aliveSpecial is not null)
                        return Results.BadRequest(new { error = $"Xe {vin} cĂ²n trong Ä‘á» nghá»‹ SPECIAL {aliveSpecial} cĂ²n sá»‘ng â€” huá»· Ä‘á» nghá»‹ SPECIAL trÆ°á»›c.", guard = "CarDocReqDtlCancel_ExistAnotherSpecial" });
                }

                // GUARD 2 â€” Ä‘Ă£ cĂ³ hoĂ¡ Ä‘Æ¡n HTC hoáº·c TCG.
                var hasHtcInv = await db.VatInvoiceCars.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin);   // #348 báº£n chuáº©n
                var hasTcgInv = await db.VatTcgInvoiceDetails.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
                if (hasHtcInv || hasTcgInv)
                    return Results.BadRequest(new { error = $"Xe {vin} Ä‘Ă£ cĂ³ hoĂ¡ Ä‘Æ¡n (HTC={hasHtcInv}, TCG={hasTcgInv}) â€” khĂ´ng huá»· Ä‘Æ°á»£c dĂ²ng Ä‘á» nghá»‹.", guard = "CarDocReqDtlCancel_ExistInvoice" });

                // GUARD 3 â€” `_ExistRedeem`: join theo **DRListCode VĂ€ VIN**.
                var redeem = await db.ReqRedeemDtls.Where(x => x.OrgId == t.OrgId && x.VIN == vin
                        && x.DRListCode == no && x.DMReqDtlStatus != "R" && x.DMReqDtlStatus != "C")
                    .Select(x => x.ReqRedeemId).FirstOrDefaultAsync();
                if (redeem != 0)
                    return Results.BadRequest(new { error = $"Xe {vin} Ä‘Ă£ cĂ³ Ä‘á» nghá»‹ GIáº¢I CHáº¤P cĂ²n sá»‘ng (id {redeem}) â€” khĂ´ng huá»· Ä‘Æ°á»£c.", guard = "CarDocReqDtlCancel_ExistRedeem" });

                // GUARD 4 â€” `_ExistRDInvoice`: join **CHá»ˆ theo VIN**, khĂ´ng kĂ¨m DRListCode.
                var rdInv = await db.ReqInvoiceDtls.Where(x => x.OrgId == t.OrgId && x.VIN == vin
                        && x.RDReqIvDtlStatus != "R" && x.RDReqIvDtlStatus != "C")
                    .Select(x => x.ReqInvoiceId).FirstOrDefaultAsync();
                if (rdInv != 0)
                    return Results.BadRequest(new { error = $"Xe {vin} Ä‘Ă£ cĂ³ Ä‘á» nghá»‹ HOĂ ÄÆ N giáº£i cháº¥p cĂ²n sá»‘ng (id {rdInv}) â€” khĂ´ng huá»· Ä‘Æ°á»£c.", guard = "CarDocReqDtlCancel_ExistRDInvoice", joinNote = "Nguá»“n join CHá»ˆ theo VIN, khĂ´ng kĂ¨m DRListCode." });
            }

            foreach (var vin in vins)
            {
                var line = lines.First(x => x.CarId == vin);
                line.DRDtlStatus = "C";                 // `TConst.Stage.Cancel`
                line.CancelDate = now; line.CancelBy = who;
                line.Remark = dto.Remark;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                requestNo = no, cancelled = vins.Count, vins,
                columnsWritten = new[] { "DRDtlStatus", "CancelDate", "CancelBy", "Remark" },
                nextStep = "DĂ²ng Ä‘Ă£ á»Ÿ 'C' â€” nay má»›i xoĂ¡ Ä‘Æ°á»£c báº±ng DELETE /api/cardocrequests/{no}/cars/{carId} (#B31).",
                guardsChecked = new[] { "ExistAnotherSpecial", "ExistInvoice(HTC/TCG)", "ExistRedeem", "ExistRDInvoice" }
            });
        }).RequireAuthorization();

        // ===== #B42 Cáº¢NH BĂO â€” **KHĂ”NG PORT** `Car_DocReqDtlDelete_ByDealer_New20181119` (`:84003`) =====
        // HĂ m anh em "ByDealer" cá»§a khá»‘i dÆ°á»›i Ä‘Ă¢y lĂ  **HĂ€M CHáº¾T LOGIC**: nĂ³ gá»i `myCar_CheckCarDocReq` **HAI Láº¦N**
        // cho **CĂ™NG má»™t `strDRListCode`**, vá»›i hai danh sĂ¡ch tráº¡ng thĂ¡i **loáº¡i trá»« nhau**:
        //   Â· `:84076` â†’ `TConst.Stage.Cancel` = `"C"`      (chĂº thĂ­ch: *"chá»‰ xĂ³a Äá» nghá»‹ á»Ÿ tráº¡ng thĂ¡i C"*)
        //   Â· `:84107` â†’ `"P,A1,A2,F"`                       (**khĂ´ng chá»©a "C"**)
        // `myCar_CheckCarDocReq` chá»‰ cĂ³ **Má»˜T chá»¯ kĂ½** (`BizHTC.Car.Profile.cs:147`), luĂ´n kiá»ƒm **cĂ¹ng cá»™t**
        // `Car_DocReqList.DRListStatus` báº±ng `strRequestStatusListToCheck.Contains(status)` (`:190`).
        // â‡’ KhĂ´ng tráº¡ng thĂ¡i tháº­t nĂ o thoáº£ **cáº£ hai** â‡’ hĂ m **luĂ´n nĂ©m `CommonAppData_DRListStatusNotMatched`**.
        // â ï¸ Káº½ há»Ÿ duy nháº¥t: `.Contains` lĂ  so **chuá»—i con**, nĂªn `DRListStatus` **Rá»–NG** sáº½ lá»t cáº£ hai guard
        //    (`"C".Contains("")` vĂ  `"P,A1,A2,F".Contains("")` Ä‘á»u `true`). Thá»±c táº¿ má»i Ä‘á» nghá»‹ Ä‘á»u cĂ³ tráº¡ng thĂ¡i.
        // đŸ”´ VĂ¬ váº­y **KHĂ”NG táº¡o endpoint** cho nĂ³: port má»™t hĂ m mĂ  há»‡ nguá»“n khĂ´ng bao giá» cháº¡y Ä‘Æ°á»£c thĂ nh API
        //    cháº¡y Ä‘Æ°á»£c chĂ­nh lĂ  **bá»‹a nghiá»‡p vá»¥**. Ghi nháº­n á»Ÿ Ä‘Ă¢y Ä‘á»ƒ lÆ°á»£t sau khĂ´ng "port cho Ä‘á»§ danh sĂ¡ch".
        // đŸ“Œ Cáº§n ngÆ°á»i nghiá»‡p vá»¥ chá»‘t Ă½ Ä‘á»‹nh tháº­t (Ä‘áº§u Ä‘á» nghá»‹ pháº£i "C" hay "P,A1,A2,F") rá»“i má»›i port.
        // đŸ“Œ Äá»‘i chiáº¿u: báº£n HTC (`Car_DocReqDtlDelete_New20181119`, ngay dÆ°á»›i) **khĂ´ng** máº¯c lá»—i nĂ y â€” chá»‰ gá»i
        //    guard Ä‘áº§u Ä‘á» nghá»‹ **má»™t láº§n** vá»›i `"P,A1,A2,F"`.

        // ===== #B31 XOĂ DĂ’NG XE KHá»I Äá»€ NGHá» GIAO Há»’ SÆ  â€” `Car_DocReqDtlDelete_New20181119` =====
        // Trace twin LIVE: `SalesService.DeleteCDRDetail` (`:26022`) â†’ WS (`WSHTC.asmx.cs:38579`) â†’
        //   **`_biz.Car_DocReqDtlDelete_New20181119`** (`Biz.HTC.WH.cs:83620`).
        //   â ï¸ **4 báº£n CHáº¾T** cĂ¹ng há» trong `Delete.BizHTC.Report.cs` (`:118913`, `:119297`, `:119670`, `:120022`),
        //      vĂ  má»™t biáº¿n thá»ƒ `_ByDealer_New20181119` (`:84003`) dĂ¹ng cho WS khĂ¡c (`:38645`).
        // đŸ”´ GUARD 1 â€” chá»‰ xoĂ¡ Ä‘Æ°á»£c dĂ²ng Ä‘ang á»Ÿ **`Stage.Cancel` ("C")**: `myCar_CheckCar_DocReqDtl(..., TConst.Stage.Cancel)`
        //    kĂ¨m chĂº thĂ­ch nguyĂªn vÄƒn cá»§a nguá»“n: *"chá»‰ xĂ³a Äá» nghá»‹ á»Ÿ tráº¡ng thĂ¡i C"*. â‡’ **pháº£i HUá»¶ trÆ°á»›c, rá»“i má»›i XOĂ**.
        // đŸ”´ GUARD 2 â€” Äá»€ NGHá» pháº£i thuá»™c **"P,A1,A2,F"** (`myCar_CheckCarDocReq`).
        // đŸ”´ GUARD 3 â€” **CHĂ‰O Normal â†” SPECIAL** (`..._ExistAnotherSpecial`): Ä‘á» nghá»‹ loáº¡i `Normal` mĂ  VIN Ä‘Ă³ cĂ²n náº±m
        //    trong má»™t Ä‘á» nghá»‹ **SPECIAL khĂ¡c cĂ²n sá»‘ng** â‡’ cháº·n. (CĂ¹ng cÆ¡ cháº¿ Ä‘Ă£ port á»Ÿ lá»‡nh Tá»ª CHá»I #209.)
        // đŸ”´ GUARD 4 â€” **`..._ExistInvoice`**: VIN Ä‘Ă£ cĂ³ **hoĂ¡ Ä‘Æ¡n HTC** (`VHD_HTCInvoiceCode`) **hoáº·c** **hoĂ¡ Ä‘Æ¡n TCG**
        //    (`VTD_TCGInvoiceCode`) khĂ¡c rá»—ng â‡’ cháº·n xoĂ¡.
        // đŸ”´ GUARD 5/6 â€” `..._ExistRedeem` vĂ  `..._ExistRDInvoice`: Ä‘Ă£ cĂ³ Ä‘á» nghá»‹ giáº£i cháº¥p / hoĂ¡ Ä‘Æ¡n giáº£i cháº¥p â‡’ cháº·n.
        // đŸ”´ SIDE-EFFECT Dá»ŒN RĂC: sau khi xoĂ¡ dĂ²ng, nguá»“n **xoĂ¡ luĂ´n Äá»€ NGHá» náº¿u khĂ´ng cĂ²n dĂ²ng nĂ o**
        //    (`delete Car_DocReqList â€¦ left join Car_DocReqDtl â€¦ where cdrd.DRListCode is null` â€” "ká»¹ thuáº­t lá»c ngÆ°á»£c",
        //    chĂº thĂ­ch cá»§a nguá»“n). Port cÅ© khĂ´ng cĂ³ bÆ°á»›c nĂ y â‡’ Ä‘á»ƒ láº¡i Ä‘á» nghá»‹ Rá»–NG treo trong danh sĂ¡ch.
        app.MapDelete("/api/cardocrequests/{no}/cars/{carId}", async (string no, string carId,
            AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            // `myCommon_CheckHTCDirect(..., Flag.Active)` (`:83680`) â€” DĂ’NG ACTIVE.
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chá»‰ ngÆ°á»i dĂ¹ng HTC trá»±c tiáº¿p (FlagDirect='1') Ä‘Æ°á»£c xoĂ¡ dĂ²ng Ä‘á» nghá»‹." });
            no = no.Trim().ToUpperInvariant(); carId = carId.Trim().ToUpperInvariant();
            var r = await db.CarDocRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestNo == no);
            if (r is null) return Results.NotFound(new { no });
            var line = await db.CarDocRequestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestId == r.Id && x.CarId == carId);
            if (line is null) return Results.NotFound(new { no, carId });

            // GUARD 1 â€” dĂ²ng pháº£i Ä‘ang "C" (Ä‘Ă£ huá»·).
            if (line.DRDtlStatus != "C")
                return Results.BadRequest(new { error = $"Chá»‰ xoĂ¡ Ä‘Æ°á»£c dĂ²ng Ä‘ang á»Ÿ tráº¡ng thĂ¡i huá»· 'C' (Ä‘ang '{line.DRDtlStatus}') â€” pháº£i HUá»¶ trÆ°á»›c rá»“i má»›i xoĂ¡." });
            // GUARD 2 â€” Ä‘á» nghá»‹ pháº£i thuá»™c P,A1,A2,F.
            var listStatus = r.Status;
            if (listStatus is not ("P" or "A1" or "A2" or "F"))
                return Results.BadRequest(new { error = $"Äá» nghá»‹ pháº£i thuá»™c 'P,A1,A2,F' (Ä‘ang '{listStatus}')." });

            // GUARD 3 â€” chĂ©o Normal â†” SPECIAL.
            if (string.Equals(r.TypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase))
            {
                var aliveSpecial = await (
                    from c in db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId && c.CarId == carId && c.DRDtlStatus != "R" && c.DRDtlStatus != "C")
                    join h in db.CarDocRequests.Where(h => h.OrgId == t.OrgId && h.Id != r.Id
                                                           && h.TypeCRR != "NORMAL" && h.Status != "R" && h.Status != "C")
                         on c.RequestId equals h.Id
                    select h.RequestNo).FirstOrDefaultAsync();
                if (aliveSpecial is not null)
                    return Results.BadRequest(new { error = $"Xe {carId} cĂ²n náº±m trong Ä‘á» nghá»‹ SPECIAL {aliveSpecial} cĂ²n sá»‘ng â€” huá»· Ä‘á» nghá»‹ SPECIAL trÆ°á»›c.", guard = "CarDocReqDtlDelete_ExistAnotherSpecial" });
            }

            // GUARD 4 â€” Ä‘Ă£ cĂ³ hoĂ¡ Ä‘Æ¡n HTC hoáº·c TCG.
            var hasHtcInv = await db.VatInvoiceCars.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == carId);   // #348 báº£n chuáº©n
            var hasTcgInv = await db.VatTcgInvoiceDetails.AnyAsync(x => x.OrgId == t.OrgId && x.VIN == carId);
            if (hasHtcInv || hasTcgInv)
                return Results.BadRequest(new { error = $"Xe {carId} Ä‘Ă£ cĂ³ hoĂ¡ Ä‘Æ¡n (HTC={hasHtcInv}, TCG={hasTcgInv}) â€” khĂ´ng xoĂ¡ Ä‘Æ°á»£c dĂ²ng Ä‘á» nghá»‹.", guard = "CarDocReqDtlDelete_ExistInvoice" });

            // âœ… #B39 ÄĂ“NG Ná»¢ #B31 â€” hai guard cuá»‘i, SQL Ä‘á»c Ä‘Æ°á»£c á»Ÿ hĂ m HUá»¶ anh em (`Biz.HTC.WH.cs:83225-83246`).
            // GUARD 5 â€” `_ExistRedeem`: `RD_ReqRedeemDtl` join **DRListCode VĂ€ VIN**, dĂ²ng `not in ('R','C')`.
            var delRedeem = await db.ReqRedeemDtls.Where(x => x.OrgId == t.OrgId && x.VIN == carId
                    && x.DRListCode == no && x.DMReqDtlStatus != "R" && x.DMReqDtlStatus != "C")
                .Select(x => x.ReqRedeemId).FirstOrDefaultAsync();
            if (delRedeem != 0)
                return Results.BadRequest(new { error = $"Xe {carId} Ä‘Ă£ cĂ³ Ä‘á» nghá»‹ GIáº¢I CHáº¤P cĂ²n sá»‘ng (id {delRedeem}) â€” khĂ´ng xoĂ¡ Ä‘Æ°á»£c.", guard = "Car_DocReqDtlDelete_ExistRedeem" });
            // GUARD 6 â€” `_ExistRDInvoice`: `RD_ReqInvoiceDtl` join **CHá»ˆ theo VIN**, dĂ²ng `not in ('R','C')`.
            var delRdInv = await db.ReqInvoiceDtls.Where(x => x.OrgId == t.OrgId && x.VIN == carId
                    && x.RDReqIvDtlStatus != "R" && x.RDReqIvDtlStatus != "C")
                .Select(x => x.ReqInvoiceId).FirstOrDefaultAsync();
            if (delRdInv != 0)
                return Results.BadRequest(new { error = $"Xe {carId} Ä‘Ă£ cĂ³ Ä‘á» nghá»‹ HOĂ ÄÆ N giáº£i cháº¥p cĂ²n sá»‘ng (id {delRdInv}) â€” khĂ´ng xoĂ¡ Ä‘Æ°á»£c.", guard = "Car_DocReqDtlDelete_ExistRDInvoice" });

            db.CarDocRequestCars.Remove(line);
            await db.SaveChangesAsync();

            // SIDE-EFFECT: xoĂ¡ luĂ´n Äá»€ NGHá» náº¿u khĂ´ng cĂ²n dĂ²ng nĂ o ("ká»¹ thuáº­t lá»c ngÆ°á»£c" cá»§a nguá»“n).
            var remain = await db.CarDocRequestCars.CountAsync(x => x.OrgId == t.OrgId && x.RequestId == r.Id);
            var headerDeleted = false;
            if (remain == 0) { db.CarDocRequests.Remove(r); await db.SaveChangesAsync(); headerDeleted = true; }

            return Results.Ok(new
            {
                deleted = new { no, carId }, remainingCars = remain, headerDeleted,
                headerDeleteRule = "Nguá»“n xoĂ¡ luĂ´n Car_DocReqList khi khĂ´ng cĂ²n Car_DocReqDtl tÆ°Æ¡ng á»©ng (left join â€¦ where is null).",
                guardsChecked = new[] { "DRDtlStatus='C'", "DRListStatus in (P,A1,A2,F)", "ExistAnotherSpecial", "ExistInvoice(HTC/TCG)" },
                debt = "ÄĂƒ ÄĂ“NG á»Ÿ #B39: _ExistRedeem vĂ  _ExistRDInvoice nay Ä‘Ă£ kiá»ƒm (SQL Ä‘á»c Ä‘Æ°á»£c tá»« hĂ m HUá»¶ anh em)."
            });
        }).RequireAuthorization();


        // â ï¸ #B31 ÄĂƒ Gá»  `POST /api/cardocrequests/{no}/complete` â€” nĂºt "hoĂ n táº¥t" **Tá»° CHáº¾** (Draftâ†’Done).
        //    Há» lá»‡nh THáº¬T cá»§a nguá»“n á»Ÿ má»©c DĂ’NG: `CarDocReqDtlApprove2` Â· `CarDocReqDtlCancel` Â· `CarDocReqDtlReject`
        //    Â· `Car_DocReqDtlDelete`; á»Ÿ má»©c Äá»€ NGHá» chá»‰ cĂ³ `CarDocReqListCancel` / `CarDocReqListDelete`.
        //    **KhĂ´ng cĂ³ lá»‡nh nĂ o "hoĂ n táº¥t" cáº£ Ä‘á» nghá»‹** (luáº­t C0-trecentesimusseptuagesimussextus).

        // ===== đŸ”´ #209 Tá»ª CHá»I THEO DĂ’NG â€” `CarDocReqDtlReject_New20181119` (DataWH/Biz.HTC.WH.cs:83426) =====
        // BÆ¯á»C 3B: cÄƒn theo **Má»C HĂ€M** (laptop 83426 / mĂ¡y 150 83431 â€” file nĂ y lá»‡ch offset, xem luáº­t #208):
        //   md5 vĂ¹ng hĂ m `634c0032` KHá»P 2 mĂ¡y.
        // TWIN FILE: hĂ m cĂ²n á»Ÿ `Biz.HTC.WH.Rel.20230823.cs:79543` â€” file KHĂ”NG cĂ³ trong csproj â‡’ FILE CHáº¾T.
        //
        // â ï¸ ÄĂƒ Bá» `POST /api/cardocrequests/{no}/reject` (tá»« chá»‘i theo HEADER): nguá»“n **khĂ´ng cĂ³** lá»‡nh nĂ o tá»« chá»‘i
        //    cáº£ Ä‘á» nghá»‹. Cáº£ há» lá»‡nh Ä‘á»u á»Ÿ má»©c DĂ’NG â€” `CarDocReqDtlApprove2` Â· `CarDocReqDtlCancel` Â·
        //    `CarDocReqDtlReject` Â· `Car_DocReqDtlDelete`; má»©c Ä‘á» nghá»‹ chá»‰ cĂ³ `CarDocReqListCancel`/`...ListDelete`.
        //
        // BA GUARD cá»§a nguá»“n, Ä‘Ăºng thá»© tá»±:
        //  1. DĂ’NG pháº£i Ä‘ang **"A2"** (Ä‘Ă£ duyá»‡t cáº¥p 2) â€” `myCar_CheckCar_DocReqDtl(..., "A2")`;
        //  2. Äá»€ NGHá» pháº£i thuá»™c **"P,A1,A2,F"** â€” `myCar_CheckCarDocReq(..., "P,A1,A2,F")`;
        //  3. đŸ”´ **GUARD CHĂ‰O Normal â†” SPECIAL**: náº¿u Ä‘á» nghá»‹ lĂ  loáº¡i `Normal` mĂ  chĂ­nh VIN Ä‘Ă³ cĂ²n náº±m trong má»™t
        //     Ä‘á» nghá»‹ **SPECIAL khĂ¡c** cĂ²n sá»‘ng (`DRListStatus not in ('R','C')` **vĂ ** `DRDtlStatus not in ('R','C')`)
        //     â‡’ cháº·n vá»›i `CarDocReqDtlReject_ExistAnotherSpecial` â€” *muá»‘n huá»· ÄN Normal pháº£i huá»· ÄN Special trÆ°á»›c*.
        //
        // Nguá»“n ghi trĂªn DĂ’NG: `DRDtlStatus = Stage.Rejected ("R")` Â· `RejectDate` Â· `RejectBy` Â· `Remark` Â· `LogLU*`.
        // #374 Ä‘Ă£ Ä‘á»•i `CarDocRequest.Status` sang `DRListStatus` P/A1/A2/A/F/R/C (Seeder chuyá»ƒn Draft/Done/Rejected â†’ P/F/R).
        app.MapPost("/api/cardocrequests/{no}/cars/{carId}/reject", async (string no, string carId,
            SoRejectDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant(); carId = carId.Trim().ToUpperInvariant();
            var r = await db.CarDocRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestNo == no);
            if (r is null) return Results.NotFound(new { no });
            var line = await db.CarDocRequestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestId == r.Id && x.CarId == carId);
            if (line is null) return Results.NotFound(new { no, carId });

            // guard 1 â€” dĂ²ng pháº£i Ä‘Ă£ duyá»‡t cáº¥p 2.
            if ((line.DRDtlStatus ?? "") != "A2")
                return Results.BadRequest(new { error = $"DĂ²ng xe {carId} Ä‘ang '{line.DRDtlStatus}' â€” chá»‰ tá»« chá»‘i dĂ²ng Ä‘Ă£ duyá»‡t cáº¥p 2 (A2)." });

            // guard 3 â€” Normal mĂ  VIN cĂ²n trong má»™t ÄN SPECIAL khĂ¡c cĂ²n sá»‘ng thĂ¬ cháº·n.
            if (string.Equals(line.CarDocReqTypeCRR, "NORMAL", StringComparison.OrdinalIgnoreCase))
            {
                var conflict = await db.CarDocRequestCars
                    .Where(x => x.OrgId == t.OrgId && x.CarId == carId && x.RequestId != r.Id
                             && x.DRDtlStatus != "R" && x.DRDtlStatus != "C"
                             && x.CarDocReqTypeCRR == "SPECIAL")
                    .Select(x => x.RequestId).FirstOrDefaultAsync();
                if (conflict != 0)
                    return Results.BadRequest(new { error = $"Xe {carId} cĂ²n náº±m trong má»™t Ä‘á» nghá»‹ SPECIAL khĂ¡c â€” pháº£i huá»· Ä‘á» nghá»‹ SPECIAL trÆ°á»›c.", conflictRequestId = conflict });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            line.DRDtlStatus = "R";                      // TConst.Stage.Rejected
            line.RejectDate = now; line.RejectBy = who;
            if (!string.IsNullOrWhiteSpace(dto?.Reason)) line.Remark = dto!.Reason!.Trim();   // nguá»“n ghi vĂ o `Remark`
            line.LogLUDateTime = now; line.LogLUBy = who;

            await db.SaveChangesAsync();
            return Results.Ok(new { r.RequestNo, line.CarId, drDtlStatus = line.DRDtlStatus, line.RejectDate, line.RejectBy, line.Remark });
        }).RequireAuthorization();


        // ===== Lá»‡nh giao xe cho Ä‘áº¡i lĂ½ (DeliveryOrder â€” port 1:1 FrmNewDO/FrmMngDO, DMSales.Foton) =====
        app.MapGet("/api/deliveryorders", async (AppDbContext db, ITenantContext t, string? status, string? dealer) =>
        {
            var q = db.DeliveryOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(o => o.DealerCode == dealer);
            var items = await q.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.DoNo, o.DealerCode, o.Status, o.CreatedAt, o.CreatedBy, o.DeliveredAt, o.Approved1At, o.Approved2At, o.RejectReason,   // #1475 CreatedBy
                o.ApprovedBy1, o.ApprovedBy2, o.RejectedAt,   // #1231 Â§12
                o.DeliveryAddress, o.TransportCompanyName, o.TransportCompanyPhoneNo, o.TransportCompanyFaxNo, o.D4CDONo, o.D4CDOType,
                o.DealerName, o.ApprovedDate, o.ApprovedBy,   // #Round119 Â§12
                o.LogLUDateTime, o.LogLUBy,   // #Round 125 Â§12
                cars = db.DeliveryOrderCars.Count(c => c.OrgId == t.OrgId && c.DoId == o.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/deliveryorders", async (DeliveryOrderDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "CarDeliveryOrderCreate_InvalidDealerCode" });
            var vins = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.Vin)).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "CarDeliveryOrderCreate_TableDetailBeBlank" });
            var dupe = vins.GroupBy(c => c.Vin.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "CarDeliveryOrderCreate_DuplicateKeyDetail", key = dupe.Key });
            var no = "DO" + DateTime.Now.ToString("yyMMddHHmmss");
            // đŸ”´ Nguá»“n `CarDeliveryOrderCreate_New20181119` (Biz.HTC.WH.cs:49868) táº¡o lá»‡nh lĂ  "P" ngay.
            // #1475: nguá»“n CarDeliveryOrderCreate ghi CreatedBy = strPartnerUserCode (ngÆ°á»i láº­p lá»‡nh).
            var whoDO = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowDO = DateTime.Now;
            var o = new DeliveryOrder { OrgId = t.OrgId, DoNo = no, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(), Status = "P", CreatedBy = whoDO,
                DealerName = dto.DealerName, ApprovedDate = dto.ApprovedDate, ApprovedBy = dto.ApprovedBy,
                LogLUDateTime = dto.LogLUDateTime ?? nowDO, LogLUBy = dto.LogLUBy ?? whoDO };   // #Round 125 Â§12
            db.DeliveryOrders.Add(o); await db.SaveChangesAsync();
            foreach (var c in vins)
                db.DeliveryOrderCars.Add(new DeliveryOrderCar { OrgId = t.OrgId, DoId = o.Id, Vin = c.Vin.Trim().ToUpperInvariant(), ModelCode = c.ModelCode, ColorCode = c.ColorCode, StorageCode = c.StorageCode, DeliveryExpectDate = c.DeliveryExpectDate, DeliveryVIN = c.DeliveryVIN, TransportMinutesExpectedDate = c.TransportMinutesExpectedDate,
                    ConfirmRemark = c.ConfirmRemark, DlrCtrNo = c.DlrCtrNo, DealerCode = c.DealerCode ?? dto.DealerCode.Trim().ToUpperInvariant(), DealerName = c.DealerName ?? dto.DealerName,
                    PaymentPercent = c.PaymentPercent, GrtPercent = c.GrtPercent, BankGrtNo = c.BankGrtNo, UnitPriceActual = c.UnitPriceActual,   // #Round 125 Â§12
                    LogLUDateTime = nowDO, LogLUBy = whoDO });
            await db.SaveChangesAsync();
            return Results.Ok(new { o.DoNo, o.DealerCode, cars = vins.Count, status = o.Status, o.DealerName, o.ApprovedDate, o.ApprovedBy, o.LogLUDateTime, o.LogLUBy });
        }).RequireAuthorization();


        // ===== #175 Tá»° SINH Lá»†NH GIAO XE HĂ€NG LOáº T â€” `DMS40_Car_DeliveryOrder_CreateAuto_New20190125` =====
        // Nguá»“n: `TERP.BizHTC/DMS40/zTemp.0.31.Car.cs:4601` (csproj 280).
        // BÆ¯á»C 3B: md5 Cáº¢ FILE `9a2ec524` KHá»P 2 mĂ¡y. TWIN: WS 32-bit vĂ  64-bit gá»i CĂ™NG báº£n `_New20190125`.
        //
        // đŸ”´ ÄĂ¢y lĂ  lá»‡nh CUá»I CĂ™NG cĂ²n thiáº¿u cá»§a cá»¥m `Car_DeliveryOrder` â€” MiniHTC Ä‘Ă£ cĂ³
        //    Create/Approve1/Approve2/DetailUpdate/DetailDelete, chá»‰ thiáº¿u báº£n Tá»° SINH.
        //
        // Nghiá»‡p vá»¥: tá»« má»™t **Ä‘á»£t tá»± sinh** (`D4CDONo`) Ä‘Ă£ gom sáºµn danh sĂ¡ch Ä‘áº¡i lĂ½ (`Auto_Car_DeliveryOrder_Dealer`)
        // vĂ  danh sĂ¡ch xe theo Ä‘áº¡i lĂ½ (`Auto_Car_DeliveryOrder_Car`), hĂ m **duyá»‡t Tá»ªNG Ä‘áº¡i lĂ½** vĂ  vá»›i má»—i Ä‘áº¡i lĂ½:
        //   1. xin má»™t sá»‘ lá»‡nh giao má»›i (`SequenceGetForDMS_MyGet`, `SequenceTypeDMS.CarDeliveryOrder`);
        //   2. láº¥y Ä‘á»‹a chá»‰ giao = `Mst_Dealer.DealerAddress01` (KHĂ”NG nháº­p tay);
        //   3. láº¥y xe cá»§a Ä‘áº¡i lĂ½ Ä‘Ă³, má»—i dĂ²ng gá»“m `CarId` + `StorageCode` = **`Car_VIN.StorageCodeCurrent`**
        //      (kho HIá»†N Táº I cá»§a xe, khĂ´ng pháº£i kho khai bĂ¡o) + `DeliveryVIN`, cĂ²n `DeliveryOutDate`/`DeliveryRemark`
        //      Ä‘á»ƒ **NULL** (Ä‘iá»n á»Ÿ bÆ°á»›c giao thá»±c táº¿);
        //   4. gá»i liá»n chuá»—i **Create â†’ Approve1 â†’ Approve2** â‡’ lá»‡nh giao ra Ä‘á»i **Ä‘Ă£ duyá»‡t cáº¥p 2 ngay**.
        //
        // đŸ”´ `D4CDOType` báº¯t buá»™c (`CreateAuto_InvalidD4CDOType`) vĂ  chá»‰ nháº­n **"RULE1"** hoáº·c **"RULE2"**
        //    (`TConst.D4CDOType`). KhĂ¡c biá»‡t: RULE1 dĂ¹ng `CarDeliveryOrderCreateX`, RULE2 dĂ¹ng
        //    `CarDeliveryOrderCreate_Rule2X`; **cáº£ hai nhĂ¡nh Ä‘á»u duyá»‡t tiáº¿p 1 rá»“i 2**.
        // â ï¸ Nguá»“n gá»i Approve2 vá»›i `dtimeTDate.AddSeconds(2)` â€” cá»‘ Ă½ Ä‘á»ƒ má»‘c duyá»‡t cáº¥p 2 SAU cáº¥p 1, trĂ¡nh hai
        //    má»‘c trĂ¹ng giĂ¢y. ÄĂ£ giá»¯.
        app.MapPost("/api/deliveryorders/create-auto", async (DoCreateAutoDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var batchNo = (dto.D4CDONo ?? "").Trim().ToUpperInvariant();
            if (batchNo.Length == 0) return Results.BadRequest(new { error = "Auto_Car_DeliveryOrder_SaveX_Input_CarDeliveryOrderDealerTblNotFound" });
            var ruleType = (dto.D4CDOType ?? "").Trim().ToUpperInvariant();
            if (ruleType is not ("RULE1" or "RULE2"))
                return Results.BadRequest(new { error = "DMS40_Car_DeliveryOrder_CreateAuto_InvalidD4CDOType" });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            // Danh sĂ¡ch Ä‘áº¡i lĂ½ cá»§a Ä‘á»£t.
            var dealerCodes = await db.AutoDoDealers.Where(x => x.OrgId == t.OrgId && x.D4CDONo == batchNo)
                .Select(x => x.DealerCode).Distinct().ToListAsync();
            if (dealerCodes.Count == 0)
                return Results.BadRequest(new { error = "Auto_Car_DeliveryOrder_SaveX_StorageCodeDealerInvalid", d4cdoNo = batchNo });

            var created = new List<object>();
            foreach (var dealerCode in dealerCodes)
            {
                // Äá»‹a chá»‰ giao láº¥y tá»« MASTER Ä‘áº¡i lĂ½, khĂ´ng nháº­p tay.
                var dlr = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealerCode);
                if (dlr is null) return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {dealerCode} khĂ´ng tá»“n táº¡i.", dealerCode });

                var cars = await db.AutoDoCars.Where(x => x.OrgId == t.OrgId && x.D4CDONo == batchNo && x.DealerCode == dealerCode).AsNoTracking().ToListAsync();
                if (cars.Count == 0) continue;   // Ä‘áº¡i lĂ½ khĂ´ng cĂ³ xe trong Ä‘á»£t thĂ¬ bá» qua

                var doNo = "DO" + now.ToString("yyMMddHHmmss") + created.Count.ToString("00");
                var o = new DeliveryOrder
                {
                    OrgId = t.OrgId, DoNo = doNo, DealerCode = dealerCode,
                    DeliveryAddress = dlr.DealerAddress01,
                    // chuá»—i Create â†’ Approve1 â†’ Approve2 cháº¡y liá»n â‡’ tráº¡ng thĂ¡i cuá»‘i lĂ  "A2"
                    Status = "A2", CreatedAt = now, CreatedBy = who,   // #1475 nguá»“n ghi CreatedBy = strPartnerUserCode
                    Approved1At = now, ApprovedBy1 = who,
                    Approved2At = now.AddSeconds(2), ApprovedBy2 = who,   // nguá»“n cá»™ng 2 giĂ¢y, giá»¯ nguyĂªn
                    // Ba cot don vi van chuyen: nguon truyen vao CarDeliveryOrderCreateX qua tham so.
                    TransportCompanyName = dto.TransportCompanyName, TransportCompanyPhoneNo = dto.TransportCompanyPhoneNo,
                    TransportCompanyFaxNo = dto.TransportCompanyFaxNo,
                    D4CDONo = batchNo, D4CDOType = ruleType,
                    LogLUDateTime = now, LogLUBy = who,   // #Round 125 Â§12
                };
                db.DeliveryOrders.Add(o);
                await db.SaveChangesAsync();

                foreach (var c in cars)
                {
                    // `StorageCode` láº¥y tá»« `Car_VIN.StorageCodeCurrent` â€” kho HIá»†N Táº I cá»§a xe.
                    var vinRow = await db.CarVinMasters.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.VIN == c.VIN);
                    db.DeliveryOrderCars.Add(new DeliveryOrderCar
                    {
                        OrgId = t.OrgId, DoId = o.Id, Vin = c.VIN, CarId = c.CarId,
                        StorageCode = vinRow?.StorageCodeCurrent ?? c.StorageCode,
                        DeliveryOutDate = null, DeliveryRemark = null,   // nguá»“n Ä‘á»ƒ NULL, Ä‘iá»n á»Ÿ bÆ°á»›c giao thá»±c táº¿
                        ConfirmStatus = "P",
                        LogLUDateTime = now, LogLUBy = who,
                    });
                }
                await db.SaveChangesAsync();
                created.Add(new { doNo, dealerCode, cars = cars.Count });
            }

            return Results.Ok(new { d4cdoNo = batchNo, d4cdoType = ruleType, dealers = dealerCodes.Count,
                ordersCreated = created.Count, orders = created });
        }).RequireAuthorization();


        app.MapGet("/api/deliveryorders/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            var cars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.DoId == o.Id)
                .Select(c => new { c.Vin, c.CarId, c.ModelCode, c.ColorCode, c.StorageCode, c.DeliveryExpectDate, c.DeliveryOutDate, c.DeliveryRemark, c.ConfirmStatus,
                                   c.LogLUDateTime, c.LogLUBy,   // #197 Â§12
                                   // #1461 Â§12: route song sinh `/carsdates` cĂ³ 4 cá»™t nĂ y mĂ  route hiá»ƒn thá»‹ chĂ­nh láº¡i
                                   //   thiáº¿u, vĂ  ngÆ°á»£c láº¡i route Ä‘Ă³ láº¡i thiáº¿u CarId/DeliveryRemark â€” gap Cáº¢ HAI CHIá»€U (há» #533).
                                   c.DeliveryStartDate, c.DeliveryEndDate, c.ConfirmDate, c.ConfirmBy,
                                   c.DeliveryVIN, c.TransportMinutesExpectedDate,
                                   c.ConfirmRemark, c.DlrCtrNo, c.DealerCode, c.DealerName,   // #Round119 Â§12
                                   c.PaymentPercent, c.GrtPercent, c.BankGrtNo, c.UnitPriceActual,   // #Round 125 Â§12
                                   flagAllowChangeVIN = db.CarVinMasters.Where(m => m.OrgId == t.OrgId && m.VIN == c.Vin).Select(m => m.FlagAllowChangeVIN).FirstOrDefault() }).ToListAsync();
            return Results.Ok(new { o.DoNo, o.DealerCode, o.Status, o.ApprovedBy1, o.ApprovedBy2, o.DealerName, o.ApprovedDate, o.ApprovedBy, o.LogLUDateTime, o.LogLUBy, count = cars.Count, cars });
        }).RequireAuthorization();


        // Sá»­a lá»‡nh giao â€” cáº­p nháº­t ngĂ y giao BÄ/KT + ngĂ y xuáº¥t kho theo VIN (port 1:1 FrmEditDO, TCMotor/Sales/Logistic).
        app.MapGet("/api/deliveryorders/{no}/carsdates", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            var cars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.DoId == o.Id)
                .Select(c => new { c.Vin, c.ModelCode, c.ColorCode, c.StorageCode, c.DeliveryExpectDate, c.DeliveryStartDate, c.DeliveryEndDate, c.DeliveryOutDate,
                    c.ConfirmStatus, c.ConfirmDate, c.ConfirmBy, c.LogLUDateTime, c.LogLUBy,
                    c.CarId, c.DeliveryRemark, c.DeliveryVIN, c.TransportMinutesExpectedDate,
                    c.ConfirmRemark, c.DlrCtrNo, c.DealerCode, c.DealerName,   // #Round119 Â§12
                    c.PaymentPercent, c.GrtPercent, c.BankGrtNo, c.UnitPriceActual }).ToListAsync();   // #Round 125 Â§12
            return Results.Ok(new { o.DoNo, o.DealerCode, o.Status, o.DealerName, o.ApprovedDate, o.ApprovedBy, o.LogLUDateTime, o.LogLUBy, count = cars.Count, cars });
        }).RequireAuthorization();


        app.MapPost("/api/deliveryorders/{no}/edit-dates", async (string no, DoEditDatesDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.Vin)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "CarDeliveryOrderCreate_TableDetailBeBlank" });
            // validate: ngĂ y KT >= ngĂ y BÄ
            foreach (var l in lines)
                if (l.DeliveryStartDate.HasValue && l.DeliveryEndDate.HasValue && l.DeliveryEndDate < l.DeliveryStartDate)
                    return Results.BadRequest(new { error = "CarDeliveryOrderCreate_InvalidDetailDeliveryExpectedDate", vin = l.Vin });
            var cars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.DoId == o.Id).ToListAsync();
            var byVin = cars.ToDictionary(c => c.Vin.ToUpperInvariant(), c => c);
            int updated = 0; var notFound = new List<string>();
            foreach (var l in lines)
            {
                var key = l.Vin!.Trim().ToUpperInvariant();
                if (!byVin.TryGetValue(key, out var c)) { notFound.Add(l.Vin!.Trim()); continue; }
                c.DeliveryStartDate = l.DeliveryStartDate; c.DeliveryEndDate = l.DeliveryEndDate; c.DeliveryOutDate = l.DeliveryOutDate;
                c.LogLUDateTime = DateTime.Now;
                updated++;
            }
            o.LogLUDateTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { updated, notFound = notFound.Distinct().Take(20) });
        }).RequireAuthorization();


        // â ï¸ ÄĂƒ Bá» `/deliver`: nguá»“n KHĂ”NG cĂ³ tráº¡ng thĂ¡i "Ä‘Ă£ giao" trĂªn `Car_DeliveryOrder`
        //    (chá»‰ 3 Ä‘iá»ƒm ghi cá»™t tráº¡ng thĂ¡i, Ä‘á»u lĂ  P/A1/A2/R). Giao xe thá»±c táº¿ thuá»™c mĂ n BiĂªn báº£n giao xe.
        // â ï¸ ÄĂƒ Bá» `/reject` riĂªng: nguá»“n Ä‘áº·t **tá»« chá»‘i lĂ  NHĂNH FALSE cá»§a duyá»‡t cáº¥p 1**
        //    (`objDeliveryOrderStatusNew = bApprove ? Approved1 : Rejected`), khĂ´ng pháº£i má»™t hĂ nh Ä‘á»™ng Ä‘á»™c láº­p.

        // đŸ”´ Duyá»‡t cáº¥p 1 â€” `CarDeliveryOrderApprove1_New20181119` (Biz.HTC.WH.cs:50318-50420).
        //    VĂ o tá»« "P". `approve=false` â‡’ **"R" (tá»« chá»‘i)** ngay trong hĂ m nĂ y. Ghi cáº£ ngĂ y LáºªN ngÆ°á»i duyá»‡t.
        app.MapPost("/api/deliveryorders/{no}/approve1", async (string no, DoApproveDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            if (o.Status != "P") return Results.BadRequest(new { error = "CommonAppData_CarDeliveryOrderStatusNotMatched" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var ok = dto?.Approve ?? true;
            var now1 = DateTime.Now;
            o.Status = ok ? "A1" : "R";
            o.Approved1At = now1; o.ApprovedBy1 = who;
            o.LogLUDateTime = now1; o.LogLUBy = who;   // #Round 125 Â§12
            if (!ok) { o.RejectReason = dto?.Reason; o.RejectedAt = now1; }

            // đŸ”´ #197 CASCADE khi Tá»ª CHá»I â€” khá»‘i `if (!bApprove)` cá»§a nguá»“n (Biz.HTC.WH.cs:50424-50470).
            //    VĂ¹ng hĂ m 50318-50630 md5 `c5ffcc37` KHá»P 2 mĂ¡y (file nĂ y CĂ“ lá»‡ch á»Ÿ chá»— khĂ¡c â€” dĂ²ng `65379 â€”
            //    nĂªn pháº£i Ä‘o md5 THEO VĂ™NG HĂ€M, khĂ´ng theo cáº£ file; xem luáº­t `C0-ducentesimusoctogesimusprimus`).
            //    Nguá»“n lĂ m HAI viá»‡c mĂ  port cÅ© bá» cáº£ hai:
            //      (a) má»i dĂ²ng xe cá»§a lá»‡nh â†’ `ConfirmStatus = "R"` + `LogLU*`;
            //      (b) đŸ”´ `Car_Car.FlagAllowChangeVIN = "1"` cho tá»«ng xe â€” **tráº£ xe vá» tráº¡ng thĂ¡i cĂ²n Ä‘á»•i VIN Ä‘Æ°á»£c**.
            //    NhĂ¡nh DUYá»†T (`bApprove`) KHĂ”NG cascade gĂ¬ â€” giá»¯ Ä‘Ăºng sá»± báº¥t Ä‘á»‘i xá»©ng Ä‘Ă³.
            var rejectedRows = 0; var vinsFreed = 0;
            if (!ok)
            {
                var doCars = await db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && x.DoId == o.Id).ToListAsync();
                foreach (var dc in doCars)
                { dc.ConfirmStatus = "R"; dc.LogLUDateTime = now1; dc.LogLUBy = who; rejectedRows++; }
                var vins = doCars.Select(x => x.Vin).ToList();
                foreach (var cv in await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)).ToListAsync())
                { cv.FlagAllowChangeVIN = "1"; cv.LogLUDateTime = now1; cv.LogLUBy = who; vinsFreed++; }
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { o.DoNo, status = o.Status, statusName = ok ? "Duyá»‡t cáº¥p 1" : "Tá»« chá»‘i",
                                    rejectedRows, vinsFreed });
        }).RequireAuthorization();


        // đŸ”´ Duyá»‡t cáº¥p 2 â€” `CarDeliveryOrderApprove2_New20181119` (50523-50626). VĂ o tá»« "A1".
        //    `approve=false` â‡’ **Bá» DUYá»†T, tráº£ lá»‡nh vá» "P"** (KHĂC cáº¥p 1: cáº¥p 1 tá»« chá»‘i sang "R").
        app.MapPost("/api/deliveryorders/{no}/approve2", async (string no, DoApproveDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == no);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no });
            if (o.Status != "A1") return Results.BadRequest(new { error = "CommonAppData_CarDeliveryOrderStatusNotMatched" });
            var ok = dto?.Approve ?? true;
            var now2 = DateTime.Now;
            var who2 = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            o.Status = ok ? "A2" : "P";
            o.Approved2At = now2; o.ApprovedBy2 = who2;
            o.LogLUDateTime = now2; o.LogLUBy = who2;   // #Round 125 Â§12
            await db.SaveChangesAsync();
            return Results.Ok(new { o.DoNo, status = o.Status, statusName = ok ? "Duyá»‡t cáº¥p 2" : "Chá» duyá»‡t (Ä‘Ă£ bá» duyá»‡t)" });
        }).RequireAuthorization();
    }
}

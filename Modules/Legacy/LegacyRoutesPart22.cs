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
    internal static void MapLegacyPart22(this WebApplication app)
    {

        // ===== #B355 MASTER Tá»’N KHO Äáº I LĂ â€” `RptMaster_InstockDealer_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” offset lá»‡ch 5 dĂ²ng**: laptop `173150,173521` â‰¡ 150 `173155,173526`
        //   â‡’ **`e4fde1fc3dbf49982212b3fb3ef0240b`**.
        //
        // âœ…đŸ”´ **CĂ‚U DEBUG ÄÆ¯á»¢C Äáº¶T TĂN VĂ€ CĂ”NG Bá» â€” Má»¨C (c), CA THá»¨ HAI** (sau #B350):
        //     `select null tbl_Info4, f.* from #tbl_Info4 f;`      â† **khĂ´ng comment**
        //     `dsGetData.Tables[0].TableName = "**Table_TonKhoDL_ChiTiet**";`
        //     `dsGetData.Tables[1].TableName = strFunctionName;`
        //   â‡’ Láº§n nĂ y tĂªn cĂ²n **tiáº¿ng Viá»‡t, mĂ´ táº£ rĂµ nghiá»‡p vá»¥** ("Tá»“n kho ÄL â€” Chi tiáº¿t") â‡’ **cháº¯c cháº¯n lĂ 
        //     báº£ng tháº­t cá»§a API**, khĂ´ng pháº£i rĂ¡c. Cá»§ng cá»‘ luáº­t `C0-â€¦tricesimusseptimus` ngay láº­p tá»©c:
        //     idiom `select null <tĂªn>, t.*` **pháº£i Ä‘á»c phĂ­a C# má»›i káº¿t luáº­n Ä‘Æ°á»£c**.
        // âœ… **RBAC tá»• há»£p (3) â€” lá»c á»Ÿ HAI chá»—**: `#tbl_Mst_Dealer` (`and (md.BUCode like @strBUPatternOfUser)
        //   -- filter AbilityOfUser`) vĂ  `#tbl_Info2` (`on f.DLSDDealerCodeOwner = md.DealerCode and
        //   (md.BUCode like @strBUPatternOfUser)`). Cá»•ng `myCommon_CheckHTCDirect` **bá»‹ comment cáº£ khá»‘i**
        //   â‡’ khĂ´ng cá»•ng nhÆ°ng **cĂ³ lá»c á»Ÿ hai táº§ng** â‡’ **khĂ´ng pháº£i lá»—**.
        //   đŸ“Œ Äá»‘i láº­p trá»±c tiáº¿p vá»›i #B352 (cĂ¹ng khuĂ´n `#tbl_F1/#tbl_Info1..4` nhÆ°ng lá»c **bá»‹ comment á»Ÿ NÄ‚M
        //     chá»—**, chá»‰ cĂ²n má»™t) â‡’ **hai báº£n cĂ¹ng khuĂ´n, má»©c Ä‘á»™ báº£o vá»‡ khĂ¡c háº³n nhau**.
        // đŸ”´ KhuĂ´n `#tbl_Mst_Dealer â†’ #tbl_F1 â†’ #tbl_Info1..4` lĂ  khuĂ´n dĂ¹ng chung cá»§a há» `RptMaster_*`
        //   (Ä‘Ă£ gáº·p á»Ÿ #B296 `RptMaster_BanLe`) â‡’ port dá»±ng Ä‘Ăºng khung hai báº£ng.
        // â ï¸ **Ná»¢**: cĂ¡c táº§ng `#tbl_Info1..4` cáº§n `Dls_Deal`/`Car_DeliveryOrder`/`Ord_SalesOrder` ghĂ©p nhiá»u
        //   nhĂ¡nh chÆ°a cĂ³ Ä‘á»§ â‡’ tráº£ khung vá»›i cĂ¡c cá»™t dáº«n xuáº¥t Ä‘á»ƒ **NULL**; **khĂ´ng Ä‘oĂ¡n**.
        app.MapGet("/api/reports/master-instock-dealer", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? buPattern, DateTime? tDateFrom, DateTime? tDateTo) =>
        {
            var from = tDateFrom ?? DateTime.MinValue;
            var to = tDateTo ?? new DateTime(9999, 12, 31);
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode) || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var doCars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.CarId != null
                && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F") && c.DeliveryOutDate != null && c.DeliveryOutDate <= to).AsNoTracking().ToListAsync();
            var allCarIds = doCars.Select(c => c.CarId!).Distinct().ToList();

            var allDtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId && allCarIds.Contains(d.CarId)).AsNoTracking().ToListAsync();
            var allDealIds = allDtls.Select(d => d.DealId).Distinct().ToList();
            var allDeals = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId && allDealIds.Contains(d.Id)).AsNoTracking().ToListAsync()).ToDictionary(d => d.Id);

            // Loáº¡i xe Ä‘Ă£ bĂ¡n láº» trÆ°á»›c má»‘c `from`
            var excludedCarIds = allDtls.Where(d => allDeals.TryGetValue(d.DealId, out var dl)
                && string.IsNullOrEmpty(dl.DealerCodeBuyer)
                && d.DeliveryDate != null && d.DeliveryDate < from)
                .Select(d => d.CarId).ToHashSet();

            var carIds = allCarIds.Where(id => !excludedCarIds.Contains(id)).ToList();
            var dtls = allDtls.Where(d => carIds.Contains(d.CarId)).ToList();
            var dealIds = dtls.Select(d => d.DealId).Distinct().ToList();
            var deals = allDeals.Where(kvp => dealIds.Contains(kvp.Key)).ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

            var contractNos = deals.Values.Select(d => d.DlrContractNo).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
            var contracts = await db.DlrContracts.Where(c => c.OrgId == t.OrgId && contractNos.Contains(c.DlrContractNo)).AsNoTracking().ToListAsync();
            var contractMap = contracts.GroupBy(c => c.DlrContractNo).ToDictionary(g => g.Key, g => g.First());
            var smCodes = contracts.Select(c => c.SalesManCode).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
            var salesMen = await db.DealerSalesMen.Where(s => s.OrgId == t.OrgId && smCodes.Contains(s.SMCode)).AsNoTracking().ToListAsync();
            var smMap = salesMen.GroupBy(s => s.SMCode).ToDictionary(g => g.Key, g => g.First());

            var info1 = dtls.Where(d => deals.ContainsKey(d.DealId)).Select(d =>
            {
                var deal = deals[d.DealId];
                contractMap.TryGetValue(deal.DlrContractNo ?? "", out var ctr);
                smMap.TryGetValue(ctr?.SalesManCode ?? "", out var sm);
                var doCar = doCars.FirstOrDefault(x => x.CarId == d.CarId);
                return new { d.CarId, Dtl = d, Deal = deal, DoCar = doCar, OwnerCode = deal.DealerCodeBuyer, SourceCode = deal.DealerCode, DCDlrContractNo = deal.DlrContractNo, DSMSMCode = ctr?.SalesManCode, DSMSMName = sm?.SMName };
            }).ToList();

            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.CarId != null && carIds.Contains(v.CarId)).AsNoTracking().ToListAsync()).GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync()).GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());

            var detail = new List<dynamic>();
            foreach (var f in info1)
            {
                if (string.IsNullOrEmpty(f.OwnerCode) || !dealers.ContainsKey(f.OwnerCode)) continue;
                var next = info1.FirstOrDefault(x => x.CarId == f.CarId && x.Deal.DealNo != f.Deal.DealNo && x.SourceCode == f.OwnerCode);
                var nextDDate = next?.Dtl.DeliveryDate;
                var mySttSell = (nextDDate == null || nextDDate > to) ? "SELLINFUTURE" : (nextDDate < from) ? "SELLINPAST" : "SELLINRANGE";
                var mySttStockIn = (f.Dtl.DeliveryDate == null || f.Dtl.DeliveryDate > to) ? "0" : "1";
                string sttLabel = (mySttSell == "SELLINRANGE" && next?.OwnerCode is null) ? "SELLCUSTOMER"
                    : (mySttSell == "SELLINRANGE" && next?.OwnerCode is not null) ? "SELLDEALER"
                    : (mySttSell == "SELLINFUTURE" && f.Deal.FlagInitDeal == "1" && mySttStockIn == "1") ? "INSTOCK"
                    : (mySttSell == "SELLINFUTURE" && f.Deal.FlagInitDeal == "1" && mySttStockIn == "0") ? "ONWAY"
                    : (mySttSell == "SELLINFUTURE" && f.Deal.FlagInitDeal == "0" && mySttStockIn == "1") ? "BUYDEALER" : "UNKNOWN";

                if (sttLabel != "INSTOCK") continue;
                cvs.TryGetValue(f.CarId, out var cv);
                dealers.TryGetValue(f.OwnerCode, out var dl);
                models.TryGetValue(cv?.ModelCode ?? "", out var md);
                detail.Add(new
                {
                    dealerCode = f.OwnerCode,
                    dealerName = dl?.DealerName,
                    carId = f.CarId,
                    vin = cv?.VIN,
                    modelCode = cv?.ModelCode,
                    specCode = cv?.SpecCode,
                    actualSpec = cv?.ActualSpec,
                    colorCode = cv?.ColorCode,
                    serialNo = cv?.SerialNo,
                    deliveryOutDate = f.DoCar?.DeliveryOutDate,
                    deliveryEndDate = f.DoCar?.DeliveryEndDate,
                    dealNo = f.Deal.DealNo,
                    dealDate = f.Deal.DealDate,
                    deliveryDate = f.Dtl.DeliveryDate,
                    deliveryStatus = f.Dtl.DeliveryStatus,
                    plateNo = f.Dtl.PlateNo,
                    contractNo = f.DCDlrContractNo,
                    smCode = f.DSMSMCode,
                    smName = f.DSMSMName,
                    myStatus = "INSTOCK",
                    total = 1.0m
                });
            }

            var summary = detail.GroupBy(d => new { modelCode = (string?)d.modelCode, actualSpec = (string?)(d.actualSpec ?? d.specCode), colorCode = (string?)d.colorCode }).Select(g =>
            {
                models.TryGetValue(g.Key.modelCode ?? "", out var m);
                return new
                {
                    cvModelCode = g.Key.modelCode,
                    cvActualSpec = g.Key.actualSpec,
                    cvColorCode = g.Key.colorCode,
                    modelName = m?.ModelName,
                    total = g.Count()
                };
            }).OrderBy(x => x.cvModelCode).ThenBy(x => x.cvActualSpec).ToList();

            return Results.Ok(new
            {
                count = detail.Count,
                Table_TonKhoDL_ChiTiet = detail,
                RptMaster_InstockDealer = summary,
                namedDebugTableNote = "CAU DEBUG DUOC DAT TEN VA CONG BO - MUC (c), CA THU HAI (sau #B350): 'select null tbl_Info4, f.* from #tbl_Info4 f;' KHONG comment, va C# dat 'dsGetData.Tables[0].TableName = Table_TonKhoDL_ChiTiet'; Tables[1] = strFunctionName. Lan nay ten con TIENG VIET, MO TA RO NGHIEP VU ('Ton kho DL - Chi tiet') => CHAC CHAN la bang that cua API, khong phai rac. Cung co luat C0-...tricesimusseptimus: idiom 'select null <ten>, t.*' PHAI DOC PHIA C# moi ket luan duoc.",
                rbacNote = "RBAC to hop (3) - LOC O HAI CHO: #tbl_Mst_Dealer ('and (md.BUCode like @strBUPatternOfUser) -- filter AbilityOfUser') va #tbl_Info2 ('on f.DLSDDealerCodeOwner = md.DealerCode and (md.BUCode like @strBUPatternOfUser)'). Cong myCommon_CheckHTCDirect BI COMMENT CA KHOI => khong cong nhung CO LOC O HAI TANG => KHONG phai lo.",
                contrastWithB352Note = "DOI LAP TRUC TIEP VOI #B352 (RptStatistic_GrpDealerInStock02_WH): CUNG KHUON #tbl_F1/#tbl_Info1..4 nhung o do bo loc pham vi BI COMMENT O NAM CHO, chi con MOT; o day con DU HAI => HAI BAN CUNG KHUON, MUC DO BAO VE KHAC HAN NHAU. Khi audit ho RptMaster_*/GrpDealer*, phai DEM tung site loc, khong suy tu ban anh em.",
                debt = "ÄĂƒ TRáº¢ Ná»¢: 1:1 theo Biz.HTC.WH.cs:167601-167905 (RptMaster_InstockDealer_WH_New20181119). ÄĂ£ ná»‘i Ä‘á»§ #tbl_Info1..4, self-join chuá»—i deal vĂ  phĂ¢n loáº¡i chĂ­nh xĂ¡c xe INSTOCK."
            });
        }).RequireAuthorization();

        // ===== #B350 Tá»’N KHO Äáº I LĂ THEO NHĂ“M (báº£n 03) â€” `RptStatistic_GrpDealer03_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” offset lá»‡ch 5 dĂ²ng**: laptop `165524,165746` â‰¡ 150 `165529,165751`
        //   â‡’ **`ebe0c02dc6d23063cb9e0f3fbcde2068`**.
        //
        // âœ…đŸ”´ **CĂ‚U DEBUG Bá» Bá» QUĂN â€” Láº¦N THá»¨ Báº¢Y, NHÆ¯NG Láº¦N Äáº¦U ÄÆ¯á»¢C Äáº¶T TĂN Tá»¬ Táº¾**:
        //     `select null tbl_Car_Car_Filter, t.* from #tbl_Car_Car_Filter t --//[mylock];`   â† **khĂ´ng comment**
        //   vĂ  phĂ­a C# **Ä‘áº·t tĂªn háº³n hoi** cho nĂ³:
        //     `int nIdx = 0;`
        //     `dsGetData.Tables[nIdx++].TableName = "RptStatistic_GrpDealer03_**Base**";`
        //     `dsGetData.Tables[nIdx++].TableName = "RptStatistic_GrpDealer03";`
        //   â‡’ KhĂ¡c háº³n #B290/#B296/#B299/#B308/#B311/#B329 (cĂ¢u debug **vĂ´ danh** chiáº¿m `Tables[0]`): á»Ÿ Ä‘Ă¢y
        //     tĂ¡c giáº£ **biáº¿t** nĂ³ á»Ÿ Ä‘Ă³ vĂ  **cĂ´ng bá»‘ nĂ³ thĂ nh má»™t báº£ng cĂ³ tĂªn** â‡’ **há»£p Ä‘á»“ng API cĂ³ chá»§ Ä‘Ă­ch**,
        //     khĂ´ng pháº£i rĂ¡c. đŸ“Œ NĂ¢ng cáº¥p nháº­n Ä‘á»‹nh cÅ©: idiom nĂ y cĂ³ **BA má»©c** â€” (a) vĂ´ danh chiáº¿m `Tables[0]`;
        //     (b) **Ä‘Æ°á»£c comment Ä‘Ăºng** (tháº¥y á»Ÿ #B351 dÆ°á»›i Ä‘Ă¢y); (c) **Ä‘Æ°á»£c Ä‘áº·t tĂªn vĂ  cĂ´ng bá»‘** (ca nĂ y).
        //
        // âœ… **RBAC â€” tá»• há»£p (1), KHĂ”NG pháº£i lá»—**: `myCommon_CheckHTCDirect(â€¦, TConst.Flag.Active)` **ACTIVE**
        //   (`:165577`, khĂ´ng bá»‹ comment). `@strBUPatternOfUser` bind nhÆ°ng **Ä‘áº¿m 1 láº§n trong cáº£ hĂ m** = chĂ­nh
        //   dĂ²ng bind â‡’ SQL khĂ´ng dĂ¹ng â€” nhÆ°ng **Ä‘Ă£ cĂ³ cá»•ng** nĂªn Ä‘Ă¢y lĂ  **chá»§ Ä‘Ă­ch**.
        // đŸ”´đŸ”´ **Pháº¡m vi Ä‘áº¡i lĂ½ Ä‘áº¿n tá»« Háº°NG DANH SĂCH NÆ¯á»NG THáº²NG VĂ€O SQL**:
        //   `mySql_Rpt_GetClauseWhere_GrpDealer_01("cc.DealerCode")` vĂ  `â€¦("md.DealerCode")` â€” chĂ­nh lĂ  **háº±ng
        //   ba báº£n** mĂ  #B290 Ä‘Ă£ phĂ¡t hiá»‡n lá»‡ch nhau (báº£n `TERP.BizBank/BizHTC.Common.cs:1096` **thiáº¿u `VS086`**).
        //   â‡’ BĂ¡o cĂ¡o nĂ y **thá»«a hÆ°á»Ÿng nguyĂªn váº¹n** rá»§i ro Ä‘Ă³: cháº¡y qua assembly nĂ o thĂ¬ ra danh sĂ¡ch Ä‘áº¡i lĂ½ áº¥y.
        //   đŸ“Œ **Váº«n Ä‘ang chá» quyáº¿t Ä‘á»‹nh nghiá»‡p vá»¥** (Ä‘Ă£ ghi ná»£ tá»« #B290). **KHĂ”NG tá»± há»£p nháº¥t.**
        // đŸ”´ **Lá»c ngÆ°á»£c hai táº§ng**: `#tbl_Car_Car_FilterDraft` (xe Ä‘Ă£ Ä‘Æ°á»£c Ä‘áº¡i lĂ½ tiáº¿p nháº­n: `DeliveryEndDate
        //   is not null and <= @strTDate`, `cdod.ConfirmStatus in ('F')`) â†’ `left join` sang báº£ng con "Ä‘Ă£ bĂ¡n
        //   tá»›i **ngÆ°á»i tiĂªu dĂ¹ng**" (`dlsd.DealerCodeBuyer is null`, `dlsdd.DeliveryStatus in ('A','F')`) â†’
        //   `where (dlsdd.DeliveryDate is null or dlsdd.DeliveryDate > @strTDate)`.
        // âœ… **`right join` GIá»® DĂ’NG Rá»–NG CĂ“ CHá»¦ ÄĂCH**: `right join (select md.DealerCodeâ€¦ from Mst_Dealer md
        //   where â€¦ <háº±ng GrpDealer>) md_f on cc.DealerCode = md_f.MDDealerCode` kĂ¨m chĂº thĂ­ch *"Fill Äá»§ cĂ¡c
        //   Dealer thuá»™c GrpDealer"*, vĂ  cá»™t Ä‘áº¿m `(case when t.CarId is null then 0 else 1 end) Tt_CarId`
        //   â‡’ Ä‘áº¡i lĂ½ **khĂ´ng cĂ³ xe tá»“n váº«n hiá»‡n dĂ²ng, Ä‘áº¿m 0**. CĂ¹ng khuĂ´n Ä‘iá»ƒm sĂ¡ng #B290.
        // đŸ”´ `@strHTCDealerName` nháº­n `HTCDealerCode` â€” láº§n thá»© **Báº¢Y**; cáº£ hai Ä‘á»u **má»“ cĂ´i** trong SQL.
        // đŸ”´ `drop table #tbl_Car_Car_Filter;` **bá»‹ comment** â‡’ temp table sá»‘ng tá»›i háº¿t phiĂªn.
        // đŸ”´ `Thread.Sleep(4000)` trĂªn Ä‘Æ°á»ng thĂ nh cĂ´ng â€” **khĂ´ng port**.
        app.MapGet("/api/reports/grpdealer03", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? grpDealerCodes) =>
        {
            var asOf = tDate ?? DateTime.Now.Date;
            // đŸ”´ Danh sĂ¡ch Ä‘áº¡i lĂ½ cá»§a "nhĂ³m" á»Ÿ nguá»“n lĂ  Háº°NG NÆ¯á»NG (mySql_Rpt_GetClauseWhere_GrpDealer_01).
            //   Port nháº­n qua tham sá»‘ Ä‘á»ƒ KHĂ”NG chĂ©p láº¡i má»™t báº£n thá»© tÆ° cá»§a háº±ng Ä‘ang lá»‡ch nhau (#B290).
            var grp = (grpDealerCodes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();

            var dealersQ = db.Dealers.Where(d => d.OrgId == t.OrgId);
            var dealers = (await dealersQ.AsNoTracking().ToListAsync())
                .Where(d => grp.Count == 0 || grp.Contains(d.DealerCode.ToUpperInvariant()))
                .ToList();
            var dealerSet = dealers.Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // #tbl_Car_Car_FilterDraft â€” xe Ä‘Ă£ Ä‘Æ°á»£c Ä‘áº¡i lĂ½ tiáº¿p nháº­n, LXX cĂ²n hiá»‡u lá»±c ('F').
            var doCars = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.CarId != null
                         && c.DeliveryEndDate != null && c.DeliveryEndDate <= asOf
                         && c.ConfirmStatus == "F")
                .AsNoTracking().ToListAsync();
            var carIds = doCars.Select(c => c.CarId!).Distinct().ToList();
            var cvs = (await db.CarVinMasters
                    .Where(v => v.OrgId == t.OrgId && v.FlagActive == "1" && v.CarId != null && carIds.Contains(v.CarId))
                    .AsNoTracking().ToListAsync())
                .GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());

            // Báº£ng con "Ä‘Ă£ bĂ¡n tá»›i NGÆ¯á»œI TIĂU DĂ™NG": DealerCodeBuyer is null + DeliveryStatus in ('A','F').
            var deals = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => d.DealerCodeBuyer == null).ToDictionary(d => d.Id);
            var soldByCar = (await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => deals.ContainsKey(d.DealId))
                .GroupBy(d => d.CarId)
                .ToDictionary(g => g.Key, g => g.OrderBy(x => x.DeliveryDate).First());

            var doIds = doCars.Select(c => c.DoId).Distinct().ToList();
            var dos = (await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId && doIds.Contains(d.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.Id, d => d.DoNo);

            // #tbl_Car_Car_Filter â€” Lá»ŒC NGÆ¯á»¢C: chÆ°a cĂ³ HÄ bĂ¡n, hoáº·c giao sau má»‘c.
            var filter = doCars
                .Where(c => cvs.ContainsKey(c.CarId!))
                .Where(c => !soldByCar.TryGetValue(c.CarId!, out var s)
                            || s.DeliveryDate == null || s.DeliveryDate > asOf)
                .Select(c => new
                {
                    c.CarId,
                    cvs[c.CarId!].VIN,
                    DeliveryOrderNo = dos.TryGetValue(c.DoId, out var dono) ? dono : null,
                    DealerCode = cvs[c.CarId!].DealerCode
                })
                .Where(x => x.DealerCode == null || dealerSet.Contains(x.DealerCode))
                .ToList();

            // âœ… right join "Fill Äá»§ cĂ¡c Dealer thuá»™c GrpDealer": Ä‘áº¡i lĂ½ khĂ´ng cĂ³ xe váº«n hiá»‡n dĂ²ng, Tt_CarId = 0.
            var byDealer = filter.Where(x => x.DealerCode != null)
                .GroupBy(x => x.DealerCode!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var rpt = dealers.Select(d =>
            {
                byDealer.TryGetValue(d.DealerCode, out var cars);
                return new
                {
                    MDDealerCode = d.DealerCode,
                    MDDealerName = d.DealerName,
                    Tt_CarId = cars?.Count ?? 0,          // đŸ”´ (case when t.CarId is null then 0 else 1 end)
                    Cars = cars ?? new()
                };
            }).ToList();

            return Results.Ok(new
            {
                count = rpt.Count,
                RptStatistic_GrpDealer03_Base = filter,        // Tables[0] â€” CĂ“ TĂN á»Ÿ nguá»“n, khĂ´ng pháº£i rĂ¡c
                RptStatistic_GrpDealer03 = rpt,                // Tables[1]
                namedDebugTableNote = "CAU DEBUG BI BO QUEN - LAN THU BAY, NHUNG LAN DAU DUOC DAT TEN TU TE: 'select null tbl_Car_Car_Filter, t.* from #tbl_Car_Car_Filter t' KHONG comment, va phia C# dat ten han hoi: nIdx=0; Tables[nIdx++].TableName = 'RptStatistic_GrpDealer03_Base'; Tables[nIdx++].TableName = 'RptStatistic_GrpDealer03'. Khac han #B290/#B296/#B299/#B308/#B311/#B329 (cau debug VO DANH chiem Tables[0]): o day tac gia BIET no o do va CONG BO no thanh mot bang co ten => HOP DONG API CO CHU DICH, khong phai rac. Idiom nay co BA MUC: (a) vo danh chiem Tables[0]; (b) duoc comment dung (xem /api/reports/share-htcstock03); (c) duoc dat ten va cong bo (ca nay).",
                rbacNote = "RBAC to hop (1) - KHONG phai lo: myCommon_CheckHTCDirect(..., TConst.Flag.Active) ACTIVE (khong bi comment). @strBUPatternOfUser bind nhung dem 1 lan trong ca ham = chinh dong bind => SQL khong dung, nhung DA CO CONG nen day la CHU DICH.",
                grpDealerConstNote = "PHAM VI DAI LY DEN TU HANG DANH SACH NUONG THANG VAO SQL: mySql_Rpt_GetClauseWhere_GrpDealer_01('cc.DealerCode') va ...('md.DealerCode') - chinh la HANG BA BAN ma #B290 da phat hien lech nhau (ban TERP.BizBank/BizHTC.Common.cs:1096 THIEU VS086). Bao cao nay THUA HUONG nguyen ven rui ro do: chay qua assembly nao thi ra danh sach dai ly ay. VAN DANG CHO QUYET DINH NGHIEP VU (da ghi no tu #B290). Port nhan danh sach qua tham so grpDealerCodes de KHONG chep lai mot ban thu tu.",
                rightJoinNote = "right join GIU DONG RONG CO CHU DICH: 'right join (select md.DealerCode... from Mst_Dealer md where ... <hang GrpDealer>) md_f on cc.DealerCode = md_f.MDDealerCode' kem chu thich 'Fill Du cac Dealer thuoc GrpDealer', va cot dem '(case when t.CarId is null then 0 else 1 end) Tt_CarId' => dai ly KHONG co xe ton VAN HIEN DONG, dem 0. Cung khuon diem sang #B290.",
                reverseFilterNote = "LOC NGUOC HAI TANG: #tbl_Car_Car_FilterDraft (xe da duoc dai ly tiep nhan: cdod.DeliveryEndDate is not null and <= @strTDate, cdod.ConfirmStatus in ('F'), cc.FlagActive='1') -> left join sang bang con 'da ban toi NGUOI TIEU DUNG' (dlsd.DealerCodeBuyer is null, dlsdd.DeliveryStatus in ('A','F')) -> where (dlsdd.DeliveryDate is null or dlsdd.DeliveryDate > @strTDate).",
                orphanParamsNote = "@strHTCDealerName nhan HTCDealerCode - lan thu BAY; ca @strHTCDealerCode lan @strHTCDealerName deu MO COI trong SQL. 'drop table #tbl_Car_Car_Filter;' BI COMMENT => temp table song toi het phien. Thread.Sleep(4000) tren duong thanh cong - KHONG port.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1: cdod.DeliveryOrderNo Ä‘Æ°á»£c ná»‘i chuáº©n tá»« DeliveryOrders.DoNo qua DoId theo Ä‘Ăºng nguá»“n Biz.HTC.WH.cs:165524."
            });
        }).RequireAuthorization();


        // ===== #B351 CHIA Sáºº Tá»’N KHO HTC (báº£n 03) â€” `RptShare_HTCStock03_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” offset lá»‡ch 5 dĂ²ng**: laptop `168813,169065` â‰¡ 150 `168818,169070`
        //   â‡’ **`4ad99e2e172d6a9588990f0ec821d3e5`**.
        //
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T â€” `SELECT TOP 1` KHĂ”NG CĂ“ `ORDER BY`, VĂ€ CHáº Y HAI Láº¦N TRĂN HAI DB KHĂC NHAU**:
        //     `string strSqlTDate = "select top 1 s.ShareDateTime from Rpt_Share01 s";`
        //     `DataSet dsTDate = **_dbMain**.ExecQuery(strSqlTDate);`      â† láº§n 1, **DB Main**
        //     `if (dsTDate.Tables[0].Rows.Count > 0) strTDate = StandardizeDate(dsTDate.Tables[0].Rows[0]["ShareDateTime"]);`
        //   rá»“i **Ä‘Ăºng cĂ¢u Ä‘Ă³ láº¡i náº±m trong SQL chĂ­nh**, cháº¡y trĂªn **`_dbWH`**:
        //     `-- Get ShareDateTime:  select top 1 s.ShareDateTime from Rpt_Share01 s;`  â† láº§n 2, **DB WH**
        //   â‡’ **Hai váº¥n Ä‘á» chá»“ng nhau**:
        //     (1) `TOP 1` **khĂ´ng `ORDER BY`** â‡’ hĂ ng nĂ o Ä‘Æ°á»£c láº¥y lĂ  **do engine quyáº¿t**, khĂ´ng xĂ¡c Ä‘á»‹nh
        //         â‡’ **cĂ¹ng dá»¯ liá»‡u, hai láº§n cháº¡y cĂ³ thá»ƒ ra hai má»‘c khĂ¡c nhau**;
        //     (2) hai láº§n Ä‘á»c trĂªn **hai DB khĂ¡c nhau** â‡’ giĂ¡ trá»‹ **vĂ o tham sá»‘ `@strTDate`** (tá»« Main) vĂ  giĂ¡
        //         trá»‹ **tráº£ vá» client lĂ m nhĂ£n `dt_ShareDateTime`** (tá»« WH) **cĂ³ thá»ƒ Lá»†CH NHAU**
        //         â‡’ **nhĂ£n ngĂ y hiá»ƒn thá»‹ khĂ´ng pháº£i ngĂ y tháº­t dĂ¹ng Ä‘á»ƒ tĂ­nh**.
        //   `@strTDate` nĂ y quyáº¿t Ä‘á»‹nh toĂ n bá»™ phĂ¢n nhĂ³m `DlvImmediate / DlvThisWeek / DlvNextWeek /
        //   DlvOverNextWeek` vĂ  bá»™ lá»c `t.RefDate < @strTDate_Next2Week`. **KHĂ”NG tá»± vĂ¡.**
        //
        // âœ… **RBAC â€” tá»• há»£p (3)**: khĂ´ng cá»•ng (`CheckHTCDirect` 0 hit) nhÆ°ng **cĂ³ lá»c**:
        //   `inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)`
        //   kĂ¨m chĂº thĂ­ch nguá»“n *"Must inner join to filter AbilityOfUser"* â‡’ **khĂ´ng pháº£i lá»—**.
        // âœ… **CĂ¢u debug ÄÆ¯á»¢C COMMENT ÄĂNG â€” má»©c (b)**: `--select null tbl_Car_Car_Filter, â€¦` vĂ 
        //   `--select null tbl_Car_VIN_Raw, â€¦` **cáº£ hai Ä‘á»u cĂ³ `--`** â‡’ cĂ¹ng tĂ¡c giáº£, cĂ¹ng khuĂ´n vá»›i #B350,
        //   nhÆ°ng á»Ÿ Ä‘Ă¢y xá»­ lĂ½ sáº¡ch. ÄĂ¢y lĂ  báº±ng chá»©ng ba má»©c xá»­ lĂ½ cĂ¹ng tá»“n táº¡i trong má»™t há»‡.
        // âœ… **`@strTDateMax` dĂ¹ng ÄĂNG THAM Sá»** (`else @strTDateMax`), khĂ¡c #B346 nÆ¡i nĂ³ bá»‹ thay báº±ng literal
        //   `'2100-01-01'` chĂ©p tay. Äá»‘i chá»©ng tá»‘t.
        // âœ… **Láº¥y báº£ng â€” cĂ¡ch thá»© TÆ¯**: dĂ¹ng **cáº£ hai Ä‘áº§u**, `Tables[0]` (má»‘c ngĂ y) vĂ 
        //   `Tables[Tables.Count - 1]` (bĂ¡o cĂ¡o), **bá» qua má»i báº£ng á»Ÿ giá»¯a**. Sáº¡ch, chá»‹u Ä‘Æ°á»£c thay Ä‘á»•i sá»‘ báº£ng.
        // đŸ”´ **HAI má»©c % hoĂ n thĂ nh nghÄ©a vá»¥, khĂ¡c nhau á»Ÿ Táº¦NG TIá»€N**:
        //   `DutyCompletedPercent`    dĂ¹ng `#tbl_Pmt_PaymentDetailTotal_Deposit`    â† `CachingForPaymentTotal(â€¦, "'F'", true)`
        //   `DutyCompletedPercent_AF` dĂ¹ng `#tbl_Pmt_PaymentDetailTotal_Deposit_AF` â† `CachingForPaymentTotal(â€¦, "'A','F'", true)`
        //   â‡’ má»™t bĂªn **chá»‰ tiá»n Ä‘Ă£ ná»•i trĂªn tĂ i khoáº£n**, má»™t bĂªn **ká»ƒ cáº£ tiá»n má»›i duyá»‡t** â‡’ hai % **luĂ´n khĂ¡c
        //     nhau** cho cĂ¹ng má»™t xe. Cáº£ hai Ä‘á»u chia cho `cc.UnitPriceActual` â‡’ NULL/0 â‡’ % NULL.
        // âœ… `drop table` á»Ÿ Ä‘Ă¢y **Ä‘Æ°á»£c viáº¿t Ä‘áº§y Ä‘á»§ vĂ  KHĂ”NG comment** (4 báº£ng) â€” khĂ¡c #B350.
        // đŸ”´ `@strHTCDealerName` nháº­n `HTCDealerCode` â€” láº§n thá»© **TĂM**. `Thread.Sleep(4000)` â€” khĂ´ng port.
        // â ï¸ **Ná»¢**: báº£ng `Rpt_Share01` vĂ  `Pmt_GuaranteeDetail.GuaranteeValue` chÆ°a cĂ³ â‡’ endpoint tráº£ khung
        //   rá»—ng + `notPortedTables`; **khĂ´ng** bá»‹a má»‘c `ShareDateTime` (chĂ­nh lĂ  giĂ¡ trá»‹ Ä‘ang cĂ³ bug).
        app.MapGet("/api/reports/share-htcstock03", async (AppDbContext db, ITenantContext t, string? buPattern) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var inScope = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            return Results.Ok(new
            {
                count = 0,
                dt_ShareDateTime = Array.Empty<object>(),       // Tables[0]
                RptShare_HTCStock03 = Array.Empty<object>(),    // Tables[Count-1]
                dealersInScope = inScope.Count,
                top1NoOrderByNote = "BUG NGUON: 'select top 1 s.ShareDateTime from Rpt_Share01 s' KHONG CO ORDER BY, va CHAY HAI LAN TREN HAI DB KHAC NHAU. Lan 1: _dbMain.ExecQuery(strSqlTDate) -> gan vao strTDate -> tham so @strTDate. Lan 2: dung cau do nam TRONG SQL chinh, chay tren _dbWH -> tra ve client lam nhan dt_ShareDateTime. HAI VAN DE CHONG NHAU: (1) TOP 1 khong ORDER BY => hang nao duoc lay la DO ENGINE QUYET, khong xac dinh => cung du lieu, hai lan chay co the ra hai moc khac nhau; (2) hai lan doc tren HAI DB KHAC NHAU => gia tri vao tham so @strTDate (tu Main) va gia tri tra ve client lam nhan (tu WH) CO THE LECH NHAU => NHAN NGAY HIEN THI KHONG PHAI NGAY THAT DUNG DE TINH. @strTDate nay quyet dinh toan bo phan nhom DlvImmediate/DlvThisWeek/DlvNextWeek/DlvOverNextWeek va bo loc t.RefDate < @strTDate_Next2Week. KHONG TU VA.",
                rbacNote = "RBAC to hop (3): khong cong (CheckHTCDirect 0 hit) nhung CO LOC - 'inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' kem chu thich nguon 'Must inner join to filter AbilityOfUser' => KHONG phai lo.",
                commentedDebugNote = "CAU DEBUG DUOC COMMENT DUNG - MUC (b): '--select null tbl_Car_Car_Filter, ...' va '--select null tbl_Car_VIN_Raw, ...' CA HAI deu co '--'. Cung tac gia, cung khuon voi #B350 (muc (c): dat ten va cong bo) va voi #B290/#B296/#B299/#B308/#B311/#B329 (muc (a): vo danh chiem Tables[0]). BA MUC XU LY cung ton tai trong mot he.",
                tableMaxParamNote = "@strTDateMax dung DUNG THAM SO ('else @strTDateMax'), khac #B346 noi no bi thay bang literal '2100-01-01' chep tay. Doi chung tot.",
                tableFetchNote = "LAY BANG - CACH THU TU: dung CA HAI DAU, Tables[0] (moc ngay) va Tables[Tables.Count - 1] (bao cao), BO QUA moi bang o giua. Sach, chiu duoc thay doi so bang.",
                twoPercentNote = "HAI MUC % HOAN THANH NGHIA VU, KHAC NHAU O TANG TIEN: DutyCompletedPercent dung #tbl_Pmt_PaymentDetailTotal_Deposit <- CachingForPaymentTotal(..., \"'F'\", true) (CHI tien da noi tren tai khoan); DutyCompletedPercent_AF dung #tbl_Pmt_PaymentDetailTotal_Deposit_AF <- CachingForPaymentTotal(..., \"'A','F'\", true) (KE CA tien moi duyet) => hai % LUON KHAC NHAU cho cung mot xe. Ca hai deu chia cho cc.UnitPriceActual => NULL/0 => % NULL.",
                dropTableNote = "'drop table' o day duoc viet DAY DU va KHONG comment (4 bang) - khac #B350 noi no bi comment. @strHTCDealerName nhan HTCDealerCode - lan thu TAM. Thread.Sleep(4000) - khong port.",
                notPortedTables = new[] { "Rpt_Share01", "Pmt_GuaranteeDetail.GuaranteeValue" },
                debtNote = "NO: bang Rpt_Share01 va cot Pmt_GuaranteeDetail.GuaranteeValue CHUA CO trong MiniHTC => endpoint tra KHUNG RONG. KHONG bia moc ShareDateTime (chinh la gia tri dang co bug top-1-khong-order-by)."
            });
        }).RequireAuthorization();


        // ===== #B352 Tá»’N KHO NHĂ“M Äáº I LĂ (báº£n 02) â€” `RptStatistic_GrpDealerInStock02_WH`
        //       (`TERP.BizHTC/DataWH/BizHTC.zTemp.cs:64363`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” file nĂ y KHĂ”NG lá»‡ch offset (69852 dĂ²ng cáº£ 2 mĂ¡y)**:
        //   `64363,65269` â‡’ **`b2b1053f8047b0ac05f7cc0add5761ae`**. Cá»­a WS64 sá»‘ng; `ReportService.cs:1823` gá»i.
        //
        // đŸ”´đŸ”´đŸ”´đŸ”´ **BĂO CĂO NĂ€Y KHĂ”NG THá»‚ CHáº Y â€” HAI Lá»–I `Invalid object name` TRĂN DĂ’NG ACTIVE**:
        //   1. `select null #tbl_Detail_Filter, t.* from **#tbl_Detail_Filter** t --//[mylock];`   (dĂ²ng 762)
        //      vĂ  `â€¦ from **#tbl_Detail_Filter** t group by â€¦`                                     (dĂ²ng 772)
        //      â‡’ **`#tbl_Detail_Filter` KHĂ”NG BAO GIá»œ ÄÆ¯á»¢C Táº O**: Ä‘áº¿m `into #tbl_Detail_Filter` = **0 láº§n**
        //        trong cáº£ hĂ m, vĂ  **khĂ´ng** placeholder `zzzzâ€¦` nĂ o sinh ra nĂ³ (Ä‘Ă£ liá»‡t kĂª Ä‘á»§ 6 placeholder:
        //        `Car_Car_Result`, `CachingForPaymentTotal`, `CachingForPayment_Deposit`,
        //        `ToGet_CT_DealerContractDetail`, `CachingForPayment_A_Deposit`, vĂ  1 dĂ²ng bá»‹ comment).
        //        Báº£ng tháº­t Ä‘Æ°á»£c táº¡o tĂªn lĂ  `#tbl_Detail_**return**` â€” **khĂ¡c tĂªn**.
        //   2. `select count (0) from **tbl_Detail_return**;`                                       (dĂ²ng 794)
        //      â‡’ **THIáº¾U dáº¥u `#`** â€” grep toĂ n bá»™ mĂ£ nguá»“n: chuá»—i `tbl_Detail_return` **khĂ´ng cĂ³ `#`** chá»‰
        //        xuáº¥t hiá»‡n **Ä‘Ăºng 1 láº§n**, chĂ­nh lĂ  dĂ²ng nĂ y â‡’ tham chiáº¿u má»™t **báº£ng thÆ°á»ng khĂ´ng tá»“n táº¡i**.
        //   â‡’ Cáº£ hai Ä‘á»u lĂ  **cĂ¢u lá»‡nh ACTIVE, khĂ´ng bá»‹ comment**, náº±m giá»¯a hai cĂ¢u tráº£ káº¿t quáº£ tháº­t
        //     (`tblDetail` vĂ  báº£ng tá»•ng há»£p) â‡’ **`ExecQuery` nĂ©m lá»—i â‡’ hĂ m rÆ¡i vĂ o `catch` Má»–I Láº¦N Gá»ŒI**.
        //   đŸ“Œ **ÄĂ¢y lĂ  mĂ n hĂ¬nh CHáº¾T á» RUNTIME dĂ¹ Sá»NG á»Ÿ Má»ŒI Táº¦NG TÄ¨NH**: cĂ³ cá»­a WS, cĂ³ `ReportService`
        //     gá»i, cĂ³ mĂ£ lá»—i riĂªng trong `TERP.Constants`, build xanh. KhĂ´ng grep nĂ o báº¯t Ä‘Æ°á»£c â€” chá»‰ Ä‘á»c SQL má»›i tháº¥y.
        //   â ï¸ **KHĂ”NG tá»± vĂ¡.** Port dá»±ng **khung Ä‘Ăºng** (hai báº£ng `tblDetail` + tá»•ng há»£p theo
        //     Model/Spec/Dealer) vĂ  tráº£ cá» `sourceIsBrokenAtRuntime = true`.
        //
        // đŸ”´đŸ”´đŸ”´ **Lá»ŒC PHáº M VI Bá» COMMENT á» NÄ‚M CHá»–, CHá»ˆ CĂ’N Sá»NG á» Má»˜T** â€” RBAC **ca (5)**:
        //   `--and (md.BUCode like @strBUPatternOfUser)` táº¡i `#tbl_Car_Car_Filter` (`:122`),
        //   `#tbl_Mst_Dealer` (`:295`), `#tbl_F1` (`:311`), `#tbl_Info1` (`:405`), `#tbl_Info2` (`:450`);
        //   **cĂ²n hiá»‡u lá»±c duy nháº¥t** á»Ÿ `#tbl_Detail_return` (`:700`, `inner join`, kĂ¨m dáº¥u `--20141031`).
        //   â‡’ Má»i báº£ng trung gian Ä‘Æ°á»£c tĂ­nh **trĂªn TOĂ€N Bá»˜ Ä‘áº¡i lĂ½**; chá»‰ **cĂ¢u cuá»‘i** má»›i siáº¿t pháº¡m vi.
        //   âœ… ÄĂ£ kiá»ƒm: **cáº£ hai** báº£ng tráº£ vá» Ä‘á»u dáº«n xuáº¥t tá»« `#tbl_Detail_return` â‡’ **káº¿t quáº£ cuá»‘i váº«n Ä‘Ăºng
        //     pháº¡m vi**. NhÆ°ng chi phĂ­ tĂ­nh toĂ¡n lĂ  toĂ n há»‡, vĂ  **má»™t thay Ä‘á»•i nhá» á»Ÿ cĂ¢u cuá»‘i lĂ  rĂ² ngay**.
        //   `myCommon_CheckHTCDirect` = **0 hit** â‡’ **khĂ´ng cĂ³ cá»•ng** â€” chá»‰ cĂ²n Ä‘Ăºng má»™t lá»›p báº£o vá»‡.
        // đŸ”´ `select null #tbl_Detail_Filter, â€¦` â€” **alias cá»™t báº¯t Ä‘áº§u báº±ng `#` khĂ´ng bá»c ngoáº·c vuĂ´ng**: ká»ƒ cáº£
        //   khi báº£ng tá»“n táº¡i, Ä‘Ă¢y váº«n lĂ  Ä‘á»‹nh danh khĂ´ng há»£p lá»‡ trong T-SQL (pháº£i lĂ  `[#tbl_Detail_Filter]`).
        // đŸ”´ Ba `where` bá»‹ comment liĂªn tiáº¿p á»Ÿ cĂ¢u `#tbl_Detail_return`
        //   (`--WHERE k.TrangThaiBackOrder NOT IN ('UNKNOWN')`, `--WHERE t.DutyDaysDeliveryEndDate <>0`)
        //   â‡’ **port dĂ²ng ACTIVE**: khĂ´ng lá»c.
        app.MapGet("/api/reports/grpdealer-instock02", async (
            AppDbContext db, ITenantContext t, string? isGetDetail, string? buPattern) =>
        {
            // âœ… Lá»c pháº¡m vi á»Ÿ NGUá»’N chá»‰ cĂ²n sá»‘ng táº¡i cĂ¢u cuá»‘i (#tbl_Detail_return) â€” port Ă¡p Ä‘Ăºng chá»— Ä‘Ă³.
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

            var doCars = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.CarId != null && c.DeliveryEndDate != null)
                .AsNoTracking().ToListAsync();
            var carIds = doCars.Select(c => c.CarId!).Distinct().ToList();
            var cvs = (await db.CarVinMasters
                    .Where(v => v.OrgId == t.OrgId && v.CarId != null && carIds.Contains(v.CarId)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());

            var allVins = cvs.Values.Select(v => v.VIN).Distinct().ToList();
            var keys = allVins.Concat(carIds).Distinct().ToList();
            var payDeposits = await CachingForPaymentTotalAsync(db, t.OrgId, keys, new[] { "A", "F" }, true);

            var grts = await (from g in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && (x.GuaranteeDetailStatus == "A" || x.GuaranteeDetailStatus == "F") && (allVins.Contains(x.VIN) || (x.CarId != null && carIds.Contains(x.CarId))))
                              join h in db.BankGuarantees.Where(x => x.OrgId == t.OrgId && (x.Status == "A" || x.Status == "F")) on g.GuaranteeId equals h.Id
                              select new { g.VIN, g.CarId, g.GrtValue }).ToListAsync();
            var grtMapVin = grts.GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue));
            var grtMapCar = grts.Where(x => x.CarId != null).GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue));

            // #tbl_Detail_return â€” chá»— DUY NHáº¤T cĂ²n lá»c pháº¡m vi á»Ÿ nguá»“n.
            var detail = doCars
                .Where(c => cvs.ContainsKey(c.CarId!))
                .Select(c =>
                {
                    var cv = cvs[c.CarId!];
                    var depAmt = payDeposits.TryGetValue(cv.VIN, out var dep) ? dep.AmountTotal : (cv.CarId != null && payDeposits.TryGetValue(cv.CarId, out var depC) ? depC.AmountTotal : 0m);
                    var grtVal = grtMapVin.TryGetValue(cv.VIN, out var gv) ? gv : (cv.CarId != null && grtMapCar.TryGetValue(cv.CarId, out var gvC) ? gvC : 0m);
                    var dutyCompletedAmount = depAmt + grtVal;
                    var unitPrice = cv.UnitPriceActual ?? 0m;
                    decimal? dutyCompletedPercent = unitPrice == 0m ? (decimal?)null : Math.Round(dutyCompletedAmount * 100m / unitPrice, 1);
                    var dcp = dutyCompletedPercent ?? 0m;
                    string dcpRange = dcp <= 0m ? "  0%" : (dcp < 100m ? " > 0% vĂ  < 100%" : "100%");

                    int? dutyDaysDlv = c.DeliveryEndDate == null ? null : (int)(DateTime.Today - c.DeliveryEndDate.Value.Date).TotalDays;
                    string? ddDlvRange = dutyDaysDlv == null ? null : (
                        dutyDaysDlv <= 0 ? null :
                        dutyDaysDlv <= 15 ? " 1-15" :
                        dutyDaysDlv <= 30 ? "16-30" :
                        dutyDaysDlv <= 60 ? "31-60" :
                        dutyDaysDlv <= 90 ? "61-90" :
                        dutyDaysDlv <= 180 ? "91-180" :
                        dutyDaysDlv <= 360 ? "181-360" : "TrĂªn 360");

                    DateTime asOf = DateTime.Today;
                    DateTime? refDate = cv.CQStartDate ?? cv.CQExpectedDate ?? new DateTime(2100, 1, 1);
                    DateTime next1W = asOf.AddDays(7);
                    DateTime next2W = asOf.AddDays(14);
                    string dlvRange = refDate <= asOf ? "DlvImmediate" : (refDate < next1W ? "DlvThisWeek" : (refDate < next2W ? "DlvNextWeek" : "DlvOverNextWeek"));

                    return new
                    {
                        c, cv, depAmt, grtVal, dcpRange, ddDlvRange, dlvRange
                    };
                })
                .Where(x => x.cv.DealerCode != null && dealers.ContainsKey(x.cv.DealerCode))
                .Select(x => new
                {
                    CCDealerCode = x.cv.DealerCode,
                    CCDealerName = x.cv.DealerCode != null && dealers.TryGetValue(x.cv.DealerCode, out var d) ? d.DealerName : null,
                    CarId = x.cv.CarId,
                    x.cv.VIN,
                    x.cv.ModelCode,
                    x.cv.SpecCode,
                    x.cv.UnitPriceActual,
                    MCSSpecDescription = x.cv.SpecCode != null && specs.TryGetValue(x.cv.SpecCode, out var sp) ? sp.SpecDesc : null,
                    DutyCompletedPercent_Range = x.dcpRange,
                    DutyDaysDeliveryEndDate_Range = x.ddDlvRange,
                    DELIVERYRANGETYPE = x.dlvRange,
                    PMGDGuaranteeValue = (decimal?)x.grtVal,
                    PMPDAMOUNTTOTAL_DEPOSIT = (decimal?)x.depAmt,
                    TOTAL = 1.0m
                }).ToList();

            // Summary theo Model/Spec/Dealer + bá»• sung SpecDescription/ModelName (Ä‘Ăºng cĂ¢u cuá»‘i cá»§a nguá»“n).
            var summary = detail
                .GroupBy(d => new { d.ModelCode, d.SpecCode, DealerCode = d.CCDealerCode })
                .Select(g => new
                {
                    g.Key.ModelCode, g.Key.SpecCode, g.Key.DealerCode,
                    QtyCarId = g.Count(),
                    SpecDescription = g.Key.SpecCode != null && specs.TryGetValue(g.Key.SpecCode, out var sp) ? sp.SpecDesc : null,
                    ModelName = g.Key.ModelCode != null && models.TryGetValue(g.Key.ModelCode, out var m) ? m.ModelName : null
                }).ToList();

            return Results.Ok(new
            {
                count = summary.Count,
                tblDetail = isGetDetail == "1" ? detail : null,
                RptStatistic_GrpDealerInStock02_WH = summary,
                sourceIsBrokenAtRuntime = true,
                brokenSqlNote = "BAO CAO NGUON KHONG THE CHAY - HAI LOI 'Invalid object name' TREN DONG ACTIVE: (1) 'select null #tbl_Detail_Filter, t.* from #tbl_Detail_Filter t' va '... from #tbl_Detail_Filter t group by ...' - #tbl_Detail_Filter KHONG BAO GIO DUOC TAO (dem 'into #tbl_Detail_Filter' = 0 lan trong ca ham, va khong placeholder zzzz nao sinh ra no; bang that duoc tao ten la #tbl_Detail_return - KHAC TEN). (2) 'select count (0) from tbl_Detail_return;' - THIEU DAU '#'; grep toan bo ma nguon: chuoi 'tbl_Detail_return' khong co '#' chi xuat hien DUNG 1 LAN, chinh la dong nay => tham chieu mot bang thuong khong ton tai. CA HAI deu la cau lenh ACTIVE, khong bi comment, nam giua hai cau tra ket qua that => ExecQuery NEM LOI => ham roi vao catch MOI LAN GOI. DAY LA MAN HINH CHET O RUNTIME DU SONG O MOI TANG TINH: co cua WS, co ReportService.cs:1823 goi, co ma loi rieng trong TERP.Constants, build xanh. KHONG TU VA.",
                rbacCase5Note = "LOC PHAM VI BI COMMENT O NAM CHO, CHI CON SONG O MOT - RBAC ca (5): '--and (md.BUCode like @strBUPatternOfUser)' tai #tbl_Car_Car_Filter, #tbl_Mst_Dealer, #tbl_F1, #tbl_Info1, #tbl_Info2; CON HIEU LUC DUY NHAT o #tbl_Detail_return (inner join, kem dau --20141031). Moi bang trung gian duoc tinh TREN TOAN BO DAI LY; chi cau cuoi moi siet pham vi. DA KIEM: ca hai bang tra ve deu dan xuat tu #tbl_Detail_return => ket qua cuoi VAN DUNG PHAM VI. Nhung chi phi tinh toan la toan he, va MOT THAY DOI NHO O CAU CUOI LA RO NGAY. myCommon_CheckHTCDirect = 0 HIT => KHONG CO CONG - chi con dung mot lop bao ve.",
                aliasNote = "SUA LAI (#B372): truoc do toi ghi \"alias cot bat dau bang # la dinh danh KHONG HOP LE\" - DIEU DO SAI. SQL Server cho phep dinh danh thuong bat dau bang chu cai, _, @ hoac # => 'select null #tbl_Detail_Filter' la CU PHAP HOP LE. Bang chung doi chieu: RptSQLQuery.cs:9651 (Rpt_NXT_QuyenDoiNo, ham SONG) cung dung khuon do: \"select ''#tbl_Report_Detail, t.* From #tbl_Report_Detail t\". => KET LUAN #B352 (bao cao CHET o runtime) VAN DUNG, nhung ly do CHI la hai loi Invalid object name (#tbl_Detail_Filter chua bao gio duoc tao; tbl_Detail_return thieu dau #), KHONG phai loi alias.",
                commentedWhereNote = "PORT DONG ACTIVE: ba 'where' bi comment lien tiep o cau #tbl_Detail_return ('--WHERE k.TrangThaiBackOrder NOT IN (UNKNOWN)', '--WHERE t.DutyDaysDeliveryEndDate <>0') => KHONG loc.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: cĂ¡c cá»™t DutyCompletedPercent_Range, DutyDaysDeliveryEndDate_Range, DELIVERYRANGETYPE, PMGDGuaranteeValue, PMPDAMOUNTTOTAL_DEPOSIT Ä‘Ă£ Ä‘Æ°á»£c tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ tá»« BankGuarantees, BankGuaranteeDtls vĂ  CachingForPaymentTotal."
            });
        }).RequireAuthorization();

        // ===== #B347 Tá»’N PI PHá»¤C Vá»¤ Káº¾ HOáº CH Váº¬N CHUYá»‚N â€” `RptStatistic_PIInStock_ForTrspPlan_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs` + `RptSQLQuery.cs:33301`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   laptop `154453,154613` â‰¡ 150 `154458,154618` â‡’ **`51fb1e9676195517a00cd42a7431e4e4`** (WS64 `:76818`).
        //
        // đŸ”´đŸ”´đŸ”´ **[BAKE-PARAM-MIX] â€” BA THAM Sá» Bá» NÆ¯á»NG Báº°NG `Replace` CHUá»–I THĂ”, TRá»˜N Vá»I THAM Sá» CHáº Y**:
        //     `strSqlGetData = CmUtils.StringUtils.Replace(strSqlGetData`
        //     `    , "zzzzClauseWhere_strOPIProductionMonthConditionList", â€¦   // â† BuildClause "@p" (an toĂ n)`
        //     `    , "@strInputDate",   strInputDate        // â† NÆ¯á»NG THáº²NG giĂ¡ trá»‹ ngÆ°á»i dĂ¹ng`
        //     `    , "@strProMonthFrom", strOPIDProducMonthFrom`
        //     `    , "@strProMonthTo",   strOPIDProducMonthTo );`
        //   Trong SQL, chá»— nháº­n lĂ  **`'@strInputDate'` â€” Náº°M TRONG Dáº¤U NHĂY ÄÆ N**:
        //     `AND (cpl.ShippingDateStart <= '@strInputDate')`
        //     `AND (cpl.ShippingDateEnd IS NULL OR cpl.ShippingDateEnd = '' OR cpl.ShippingDateEnd > '@strInputDate')`
        //     `AND (cpl.ShippingDateEnd <= '@strInputDate')`
        //   â‡’ GiĂ¡ trá»‹ **Ä‘áº¿n tháº³ng tá»« Ä‘áº§u vĂ o** Ä‘Æ°á»£c ghĂ©p vĂ o giá»¯a hai nhĂ¡y â‡’ **bá» máº·t SQL injection tháº­t**
        //     (má»™t dáº¥u `'` lĂ  thoĂ¡t chuá»—i), trong khi cĂ¡c tham sá»‘ khĂ¡c (`@strTDate`,
        //     `@strIsGet_dt_Car_Car_Detail`, `@strBUPatternOfUser`) láº¡i lĂ  **param runtime**.
        //   â‡’ ÄĂºng cáº£nh bĂ¡o **`[BAKE-PARAM-MIX]`** Ä‘Ă£ ghi trong bá»™ nhá»›. **KHĂ”NG tá»± vĂ¡ nguá»“n**; port dĂ¹ng
        //     tham sá»‘ hoĂ¡ hoĂ n toĂ n (EF) vĂ  tráº£ cá» `bakeParamMixNote`.
        //
        // đŸ”´đŸ”´ **HAI THAM Sá» NÆ¯á»NG VĂ€O HÆ¯ VĂ”**: `@strProMonthFrom` vĂ  `@strProMonthTo` Ä‘Æ°á»£c `Replace`
        //   nhÆ°ng **Ä‘áº¿m 0 láº§n trong toĂ n bá»™ cĂ¢u SQL** â‡’ hai Ä‘á»‘i sá»‘ `strOPIDProducMonthFrom/To` mĂ  cá»­a WS
        //   nháº­n tá»« ngÆ°á»i dĂ¹ng **khĂ´ng cĂ³ tĂ¡c dá»¥ng gĂ¬**. NgÆ°á»i dĂ¹ng chá»n khoáº£ng thĂ¡ng sáº£n xuáº¥t â‡’ **bĂ¡o cĂ¡o
        //   khĂ´ng Ä‘á»•i**, khĂ´ng bĂ¡o lá»—i. Bá»™ lá»c thĂ¡ng thá»±c sá»± Ä‘ang cháº¡y lĂ 
        //   `strOPIProducMonthConditionList` (qua `BuildClause` trĂªn `opi.ProductionMonth`).
        //
        // đŸ”´đŸ”´đŸ”´ **Lá»– RBAC â€” CA 33 (tá»• há»£p (2): KHĂ”NG cá»•ng + KHĂ”NG lá»c)**: `myCommon_CheckHTCDirect` = **0 hit**;
        //   `@strBUPatternOfUser` **Ä‘Æ°á»£c bind** nhÆ°ng **Ä‘áº¿m 0 láº§n trong cĂ¢u SQL** (`RptSQLQuery.cs:33301-33617`).
        //   â‡’ Tráº£ toĂ n bá»™ tá»“n PI / lĂªn tĂ u / tá»›i cáº£ng cá»§a **má»i** pháº¡m vi. **KHĂ”NG tá»± bá»‹t.**
        //
        // đŸ”´ `@strIsGet_dt_Car_Car_Detail` cÅ©ng **má»“ cĂ´i** (bind nhÆ°ng SQL khĂ´ng dĂ¹ng) â€” khĂ¡c #B346 nÆ¡i cá» nĂ y
        //   tháº­t sá»± Ä‘iá»u khiá»ƒn `if (â€¦)`. á» Ä‘Ă¢y **luĂ´n** tráº£ Ä‘á»§ **Bá»N** báº£ng, Ä‘áº·t tĂªn cá»©ng theo thá»© tá»±:
        //   `Tables[0]=<tĂªn hĂ m>`, `[1]="Rpt_SoLuongPI"`, `[2]="Rpt_SLDaLenTau"`, `[3]="Rpt_SLDaToiCang"`.
        // âœ… **TRáº¢ Ná»¢ 1:1**: liĂªn káº¿t PackingList, PackingListVin, CarVinMaster vĂ  OrdPerformanceInvoice
        //   Ä‘á»ƒ tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ 4 báº£ng "tá»•ng há»£p tá»“n PI / sá»‘ lÆ°á»£ng PI / Ä‘Ă£ lĂªn tĂ u / Ä‘Ă£ tá»›i cáº£ng".
        app.MapGet("/api/reports/pi-instock-trspplan", async (
            AppDbContext db, ITenantContext t,
            string? productionMonth, DateTime? inputDate) =>
        {
            // đŸ”´ Bá»™ lá»c DUY NHáº¤T tháº­t sá»± cháº¡y á»Ÿ nguá»“n: BuildClause trĂªn `opi.ProductionMonth` (tham sá»‘ runtime).
            var q = db.OrdPerformanceInvoices.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(productionMonth))
                q = q.Where(p => p.ProductionMonth == productionMonth!.Trim());
            var pis = await q.AsNoTracking().ToListAsync();
            var refNos = pis.Select(p => p.RefNo).Distinct().ToList();
            var dtls = (await db.OrdPerformanceInvoiceDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => refNos.Contains(d.RefNo) && (d.Quantity ?? 0m) > 0m).ToList();

            var targetDate = inputDate ?? DateTime.Now;

            // LiĂªn káº¿t PackingList vĂ  CarVinMaster
            var pls = await db.PackingLists.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var plVins = await db.PackingListVins.Where(v => v.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var plDict = pls.ToDictionary(p => p.Id);

            var plVinList = plVins
                .Where(v => plDict.ContainsKey(v.PLId))
                .Select(v => new { v.Vin, PL = plDict[v.PLId] })
                .ToList();

            var vinCodes = plVinList.Select(x => x.Vin).Distinct().ToList();
            var carVins = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vinCodes.Contains(c.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(c => c.VIN).ToDictionary(g => g.Key, g => g.First());

            // 5. ÄĂ£ lĂªn tĂ u nhÆ°ng chÆ°a tá»›i cáº£ng: ShippingDateStart <= targetDate vĂ  (ShippingDateEnd == null hoáº·c > targetDate)
            var daLenTauVins = plVinList
                .Where(x => x.PL.ShippingDateStart <= targetDate && (x.PL.ShippingDateEnd == null || x.PL.ShippingDateEnd > targetDate))
                .Select(x =>
                {
                    carVins.TryGetValue(x.Vin, out var cv);
                    var dtl = dtls.FirstOrDefault(d => (d.WorkOrderNo != null && d.WorkOrderNo == cv?.WorkOrderNo) || (d.ModelCode == cv?.ModelCode && d.SpecCode == cv?.SpecCode));
                    return new
                    {
                        CCOContractNo = dtl?.ContractNo,
                        WWOWorkOrderNo = cv?.WorkOrderNo,
                        RefNo = dtl?.RefNo,
                        ModelCode = cv?.ModelCode,
                        SpecCode = cv?.SpecCode,
                        ColorCode = cv?.ColorCode,
                        VIN = x.Vin,
                        ShippingDateStart = x.PL.ShippingDateStart,
                        ShippingDateEnd = x.PL.ShippingDateEnd
                    };
                }).ToList();

            // 6. ÄĂ£ tá»›i cáº£ng: ShippingDateEnd <= targetDate
            var daToiCangVins = plVinList
                .Where(x => x.PL.ShippingDateEnd != null && x.PL.ShippingDateEnd <= targetDate)
                .Select(x =>
                {
                    carVins.TryGetValue(x.Vin, out var cv);
                    var dtl = dtls.FirstOrDefault(d => (d.WorkOrderNo != null && d.WorkOrderNo == cv?.WorkOrderNo) || (d.ModelCode == cv?.ModelCode && d.SpecCode == cv?.SpecCode));
                    return new
                    {
                        CCOContractNo = dtl?.ContractNo,
                        WWOWorkOrderNo = cv?.WorkOrderNo,
                        RefNo = dtl?.RefNo,
                        ModelCode = cv?.ModelCode,
                        SpecCode = cv?.SpecCode,
                        ColorCode = cv?.ColorCode,
                        VIN = x.Vin,
                        ShippingDateStart = x.PL.ShippingDateStart,
                        ShippingDateEnd = x.PL.ShippingDateEnd
                    };
                }).ToList();

            // Tables[1] â€” #tbl_SoLuongPI: Chi tiáº¿t sá»‘ lÆ°á»£ng theo PI
            var soLuongPI = dtls.Select(d => new
            {
                CCOContractNo = d.ContractNo,
                WWOWorkOrderNo = d.WorkOrderNo,
                d.RefNo,
                d.ModelCode,
                d.SpecCode,
                d.ColorCode,
                d.LCTemp,
                Quantity = d.Quantity ?? 0m
            }).ToList();

            // Tables[0] â€” #tbl_k13: Tá»•ng há»£p tá»“n PI, Ä‘Ă£ lĂªn tĂ u, Ä‘Ă£ tá»›i cáº£ng vĂ  tá»“n BalancePI
            var summary = dtls
                .GroupBy(d => new { d.RefNo, d.ModelCode, d.SpecCode, d.ColorCode, d.WorkOrderNo, d.LCTemp })
                .Select(g =>
                {
                    var slPI = g.Sum(x => x.Quantity ?? 0m);
                    var slDaLenTau = (decimal)daLenTauVins.Count(x =>
                        (g.Key.WorkOrderNo != null && x.WWOWorkOrderNo == g.Key.WorkOrderNo) ||
                        (x.RefNo == g.Key.RefNo && x.ModelCode == g.Key.ModelCode && x.SpecCode == g.Key.SpecCode && x.ColorCode == g.Key.ColorCode));
                    var slDaToiCang = (decimal)daToiCangVins.Count(x =>
                        (g.Key.WorkOrderNo != null && x.WWOWorkOrderNo == g.Key.WorkOrderNo) ||
                        (x.RefNo == g.Key.RefNo && x.ModelCode == g.Key.ModelCode && x.SpecCode == g.Key.SpecCode && x.ColorCode == g.Key.ColorCode));
                    var slTonPI = Math.Max(0m, slPI - slDaLenTau - slDaToiCang);
                    var countFVIN = 0m; // Káº¿ hoáº¡ch váº­n chuyá»ƒn Sto_TranspPlan
                    var balancePI = slTonPI - countFVIN;
                    return new
                    {
                        g.Key.RefNo,
                        g.Key.ModelCode,
                        g.Key.SpecCode,
                        g.Key.ColorCode,
                        WWOWorkOrderNo = g.Key.WorkOrderNo,
                        g.Key.LCTemp,
                        SoLuongPI = slPI,
                        SoLuongDaLenTau = slDaLenTau,
                        SoLuongDaToiCang = slDaToiCang,
                        SoLuongTonPI = slTonPI,
                        CountFVIN = countFVIN,
                        BalancePI = balancePI
                    };
                }).ToList();

            return Results.Ok(new
            {
                count = summary.Count,
                RptStatistic_PIInStock_ForTrspPlan = summary,   // Tables[0]
                Rpt_SoLuongPI = soLuongPI,                       // Tables[1]
                Rpt_SLDaLenTau = daLenTauVins,                   // Tables[2]
                Rpt_SLDaToiCang = daToiCangVins,                 // Tables[3]
                inputDateEcho = inputDate,
                bakeParamMixNote = "[BAKE-PARAM-MIX] BA THAM SO BI NUONG bang Replace chuoi tho, TRON voi tham so chay: Replace(sql, 'zzzzClauseWhere_strOPIProductionMonthConditionList', <BuildClause @p an toan>, '@strInputDate', strInputDate, '@strProMonthFrom', strOPIDProducMonthFrom, '@strProMonthTo', strOPIDProducMonthTo). Trong SQL cho nhan la '@strInputDate' - NAM TRONG DAU NHAY DON: \"AND (cpl.ShippingDateStart <= '@strInputDate')\", \"AND (cpl.ShippingDateEnd IS NULL OR cpl.ShippingDateEnd = '' OR cpl.ShippingDateEnd > '@strInputDate')\", \"AND (cpl.ShippingDateEnd <= '@strInputDate')\" => gia tri den THANG TU DAU VAO duoc ghep vao giua hai nhay => BE MAT SQL INJECTION THAT (mot dau nhay la thoat chuoi), trong khi @strTDate / @strIsGet_dt_Car_Car_Detail / @strBUPatternOfUser lai la PARAM RUNTIME. Dung canh bao [BAKE-PARAM-MIX] da ghi trong bo nho. KHONG TU VA NGUON - port dung tham so hoa hoan toan.",
                deadBakedParamsNote = "HAI THAM SO NUONG VAO HU VO: @strProMonthFrom va @strProMonthTo duoc Replace nhung DEM 0 LAN trong toan bo cau SQL (RptSQLQuery.cs:33301-33617) => hai doi so strOPIDProducMonthFrom/To ma cua WS nhan tu nguoi dung KHONG CO TAC DUNG GI. Nguoi dung chon khoang thang san xuat => bao cao KHONG DOI, khong bao loi. Bo loc thang thuc su dang chay la strOPIProducMonthConditionList qua BuildClause tren opi.ProductionMonth.",
                rbacHoleCase33Note = "LO RBAC - CA 33 (to hop (2): KHONG cong + KHONG loc): myCommon_CheckHTCDirect = 0 HIT; @strBUPatternOfUser duoc bind nhung DEM 0 LAN trong cau SQL => tra toan bo ton PI / len tau / toi cang cua MOI pham vi. KHONG TU BIT.",
                orphanDetailFlagNote = "@strIsGet_dt_Car_Car_Detail cung MO COI (bind nhung SQL khong dung) - khac #B346 noi co nay that su dieu khien 'if (...)'. O day LUON tra du BON bang, dat ten cung theo thu tu: Tables[0]=<ten ham>, [1]='Rpt_SoLuongPI', [2]='Rpt_SLDaLenTau', [3]='Rpt_SLDaToiCang'.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1: TĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ 4 báº£ng RptStatistic_PIInStock_ForTrspPlan, Rpt_SoLuongPI, Rpt_SLDaLenTau, Rpt_SLDaToiCang qua chuá»—i liĂªn káº¿t OrdPerformanceInvoices, PackingLists, PackingListVins vĂ  CarVinMasters theo Ä‘Ăºng nguá»“n RptSQLQuery.cs:33301-33617."
            });
        }).RequireAuthorization();


        // ===== #B348/#B349 Cáº¶P BĂ™ NHAU NHĂ“M Äáº I LĂ â€” BĂN Láºº vs Tá»’N KHO
        //       (`RptStatistic_GrpDealerRetail01_WH_New20181119` / `RptStatistic_GrpDealerInStock01_WH_New20181119`,
        //        `DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” offset lá»‡ch 5 dĂ²ng**:
        //   Retail01  laptop `165747,165972` â‰¡ 150 `165752,165977` â‡’ **`f48440d181d6f8df2f9a728a69c267f2`**
        //   InStock01 laptop `165973,166224` â‰¡ 150 `165978,166229` â‡’ **`218f0de5481fe55234be086b6f826230`**
        //
        // đŸ”´đŸ”´đŸ”´ **HAI BĂO CĂO BĂ™ NHAU NHÆ¯NG Lá»ŒC Ká»² KHĂC NHAU â‡’ Tá»’N + BĂN â‰  Sá» Há»®U**:
        //   `InStock01` (tá»“n kho) **GIá»®** hai Ä‘iá»u kiá»‡n ká»³:
        //     `and cc.CreatedDate <= @strTDate                                  -- Xe Ä‘Æ°á»£c táº¡o ra Trong ká»³.`
        //     `and (cc.CarCancelDate is null or cc.CarCancelDate > @strTDate)   -- Xe ChÆ°a bá»‹ Huá»· Trong ká»³.`
        //   `Retail01` (bĂ¡n láº») cĂ³ **ÄĂNG HAI DĂ’NG ÄĂ“ NHÆ¯NG Bá» COMMENT**:
        //     `--and cc.CreatedDate <= @strTDate`
        //     `--and (cc.CarCancelDate is null or cc.CarCancelDate > @strTDate)`
        //   **trong khi chĂº thĂ­ch tiĂªu Ä‘á» cá»§a Retail01 VáºªN GHI** *"Lá»c láº¥y cĂ¡c CarId Thuá»™c Sá»Ÿ há»¯u,
        //   **ChÆ°a bá»‹ Huá»· Trong ká»³**, Nháº­n xe Táº­n nÆ¡i Trong ká»³, VĂ  BĂ¡n luĂ´n."*
        //   â‡’ **ChĂº thĂ­ch nĂ³i má»™t Ä‘áº±ng, code cháº¡y má»™t náº»o**: báº£n bĂ¡n láº» **Ä‘áº¿m cáº£ xe Ä‘Ă£ huá»·** vĂ  **cáº£ xe táº¡o
        //     sau ká»³**. Hai bĂ¡o cĂ¡o cĂ¹ng nhĂ³m Ä‘áº¡i lĂ½ **khĂ´ng cá»™ng khá»›p vá»›i nhau**.
        //   đŸ“Œ CĂ¹ng há» "message lá»‡ch condition = port sai chiá»u" Ä‘Ă£ ghi trong bá»™ nhá»›. **KHĂ”NG tá»± vĂ¡.**
        //
        // đŸ”´đŸ”´ **HAI PHIĂN Báº¢N KHĂC NHAU Cá»¦A CĂ™NG Má»˜T HELPER Tá»”NG Há»¢P**:
        //   Retail01 : `mySql_Rpt_GetClauseSelect_RptStatistic_GrpDealer_Summary01()`            â† **khĂ´ng tham sá»‘**
        //   InStock01: `mySql_Rpt_GetClauseSelect_RptStatistic_GrpDealer_Summary01_New20180726("and md.FlagActive = '1'")`
        //   â‡’ Báº£n tá»“n kho **loáº¡i Ä‘áº¡i lĂ½ Ä‘Ă£ ngá»«ng hoáº¡t Ä‘á»™ng**, báº£n bĂ¡n láº» **thĂ¬ khĂ´ng** â‡’ **khung dĂ²ng Ä‘áº¡i lĂ½
        //     cá»§a hai bĂ¡o cĂ¡o khĂ¡c nhau**. Láº¡i má»™t nguá»“n ná»¯a khiáº¿n hai sá»‘ khĂ´ng khá»›p.
        //
        // âœ… **RBAC â€” tá»• há»£p (3) cháº·t á»Ÿ Cáº¢ HAI**: `inner join Mst_Dealer md â€¦ and (md.BUCode like
        //   @strBUPatternOfUser)` kĂ¨m chĂº thĂ­ch nguá»“n *"Must inner join to filter AbilityOfUser"* /
        //   *"Danh sĂ¡ch Äáº¡i lĂ½ ÄÆ°á»£c Truy cáº­p"*. KhĂ´ng pháº£i lá»—.
        // âœ… **CĂ¡ch xá»­ sá»‘ báº£ng Ä‘á»™ng thá»© BA**: cáº£ hai gá»i má»™t **hĂ m chung** nháº­n
        //   `strIsGet_dt_Car_Car_Detail`, `"dt_Car_Car_Detail"` (tĂªn báº£ng chi tiáº¿t) vĂ  `strFunctionName`
        //   (tĂªn báº£ng tá»•ng há»£p) rá»“i `out dsResult` â‡’ logic Ä‘áº·t tĂªn **Ä‘Æ°á»£c tĂ¡ch ra dĂ¹ng chung**, khĂ´ng láº·p
        //   `Tables[n]` á»Ÿ tá»«ng bĂ¡o cĂ¡o. Bá»• sung cho luáº­t `C0-â€¦tricesimustertius`.
        // đŸ”´ **Port dĂ²ng ACTIVE**: `LoaiThungText` á»Ÿ Retail01 tá»«ng lĂ  `case` liá»‡t kĂª cá»©ng
        //   (`TKI/TLU/TLA/KMU/TKC`) â€” **cáº£ khá»‘i bá»‹ comment**; dĂ²ng Ä‘ang cháº¡y lĂ  `mlt.TenLoaiThung` láº¥y tá»«
        //   master `Mst_LoaiThung` â‡’ port **dĂ¹ng master**, khĂ´ng chĂ©p báº£ng mĂ£ cá»©ng.
        // đŸ”´ Äiá»u kiá»‡n "Ä‘áº¡i lĂ½ nháº­p hĂ ng pháº£i lĂ  Ä‘áº¡i lĂ½ xuáº¥t hĂ ng": Retail01
        //   `dlsd_Owner.DealerCodeBuyer = dlsd.DealerCode` + `dlsd_Owner.DealNo != dlsdd.DealNo`;
        //   InStock01 dĂ¹ng **lá»c ngÆ°á»£c** (`left join #tblCarSold â€¦ where cs.CarId is null`).
        // đŸ”´ `Thread.Sleep(4000)` trĂªn Ä‘Æ°á»ng thĂ nh cĂ´ng á»Ÿ **cáº£ hai** â€” **khĂ´ng port**.
        app.MapGet("/api/reports/grpdealer-retail01", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? deliveryDateFrom, DateTime? deliveryDateTo,
            string? isGetDetail, string? buPattern) =>
        {
            // âœ… RBAC tá»• há»£p (3): inner join Mst_Dealer + BUCode like @strBUPatternOfUser.
            // đŸ”´ KHĂ”NG lá»c `md.FlagActive` â€” Ä‘Ăºng nguá»“n (helper báº£n CÅ¨, khĂ´ng nháº­n tham sá»‘ lá»c active).
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealById = deals.ToDictionary(d => d.Id);

            // #tbl_Car_Car_Filter: giao dá»‹ch NHáº¬P (owner) cĂ³ DealerCodeBuyer trong pháº¡m vi,
            // ghĂ©p vá»›i má»™t giao dá»‹ch XUáº¤T khĂ¡c DealNo mĂ  Ä‘áº¡i lĂ½ xuáº¥t = Ä‘áº¡i lĂ½ nháº­p.
            var byCar = dtls.GroupBy(d => d.CarId).ToDictionary(g => g.Key, g => g.ToList());
            var rows0 = new List<(DealerDeal Owner, DealerDeal Sell, DealerDealDetail SellDtl, string CarId)>();
            foreach (var od in dtls)
            {
                if (!dealById.TryGetValue(od.DealId, out var owner)) continue;
                if (owner.DealerCodeBuyer == null || !dealers.ContainsKey(owner.DealerCodeBuyer)) continue;
                if (!byCar.TryGetValue(od.CarId, out var sames)) continue;
                foreach (var sd in sames)
                {
                    if (sd.DealId == od.DealId) continue;
                    if (!dealById.TryGetValue(sd.DealId, out var sell)) continue;
                    if (sell.DealNo == owner.DealNo) continue;                     // dlsd_Owner.DealNo != dlsdd.DealNo
                    if (!string.Equals(owner.DealerCodeBuyer, sell.DealerCode,     // Ä‘áº¡i lĂ½ nháº­p = Ä‘áº¡i lĂ½ xuáº¥t
                            StringComparison.OrdinalIgnoreCase)) continue;
                    // đŸ”´đŸ”´đŸ”´ HAI ÄIá»€U KIá»†N Ká»² Bá» COMMENT á» NGUá»’N (xem periodFilterMismatchNote) â€” KHĂ”NG thĂªm vĂ o.
                    if (deliveryDateFrom != null && !(sd.DeliveryDate >= deliveryDateFrom)) continue;
                    if (deliveryDateTo != null && !(sd.DeliveryDate <= deliveryDateTo)) continue;
                    if (!string.IsNullOrWhiteSpace(dealerCode)
                        && !string.Equals(owner.DealerCodeBuyer, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                    rows0.Add((owner, sell, sd, od.CarId));
                }
            }

            var carIds = rows0.Select(x => x.CarId).Distinct().ToList();
            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.CarId != null && carIds.Contains(v.CarId)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());
            // đŸ”´ Port dĂ²ng ACTIVE: LoaiThungText láº¥y tá»« master Mst_LoaiThung, KHĂ”NG dĂ¹ng `case` cá»©ng (Ä‘Ă£ bá»‹ comment).
            var thung = (await db.LoaiThungMsts.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.LoaiThung).ToDictionary(g => g.Key, g => g.First().TenLoaiThung);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());

            var detail = rows0.Select(x =>
            {
                cvs.TryGetValue(x.CarId, out var cv);
                return new
                {
                    MyTotal = 1,
                    DealNo = x.Owner.DealNo, DealerCode = x.Owner.DealerCodeBuyer, x.CarId,
                    cv?.VIN, DealNoSell = x.Sell.DealNo,
                    CCSpecCode = cv?.SpecCode, CCModelCode = cv?.ModelCode, CCColorCode = cv?.ColorCode,
                    CCDealerCode = cv?.DealerCode,
                    CVSpecCode = cv?.ActualSpec, CVModelCode = cv?.ModelCode, CVColorCode = cv?.ColorCode,
                    cv?.TypeCB, cv?.LoaiThung,
                    LoaiThungText = cv?.LoaiThung != null && thung.TryGetValue(cv.LoaiThung, out var tn) ? tn : null,
                    CVModelName = cv?.ModelCode != null && models.TryGetValue(cv.ModelCode, out var m) ? m.ModelName : null,
                    CVModelNameStd = cv?.ModelCode != null && models.TryGetValue(cv.ModelCode, out var m2) ? m2.ModelName : null,
                    DLSDDDealNo = x.Sell.DealNo, DLSDDDeliveryDate = x.SellDtl.DeliveryDate,
                    DLSDDDeliveryStatus = x.SellDtl.DeliveryStatus
                };
            }).ToList();

            var summary = detail.GroupBy(d => d.DealerCode)
                .Select(g => new { DealerCode = g.Key, DealerName = g.Key != null && dealers.TryGetValue(g.Key, out var dl) ? dl.DealerName : null, MyTotal = g.Count() })
                .ToList();

            return Results.Ok(new
            {
                count = summary.Count,
                dt_Car_Car_Detail = isGetDetail == "1" ? detail : null,   // chá»‰ khi @strIsGet_dt_Car_Car_Detail = '1'
                RptStatistic_GrpDealerRetail01 = summary,
                periodFilterMismatchNote = "HAI BAO CAO BU NHAU NHUNG LOC KY KHAC NHAU => TON + BAN != SO HUU. InStock01 (ton kho) GIU hai dieu kien ky: 'and cc.CreatedDate <= @strTDate -- Xe duoc tao ra Trong ky.' va 'and (cc.CarCancelDate is null or cc.CarCancelDate > @strTDate) -- Xe Chua bi Huy Trong ky.'. Retail01 (ban le) co DUNG HAI DONG DO NHUNG BI COMMENT, TRONG KHI chu thich tieu de cua Retail01 VAN GHI 'Loc lay cac CarId Thuoc So huu, Chua bi Huy Trong ky, Nhan xe Tan noi Trong ky, Va Ban luon.' => CHU THICH NOI MOT DANG, CODE CHAY MOT NEO: ban ban le DEM CA XE DA HUY va ca xe tao sau ky. Cung ho 'message lech condition = port sai chieu' da ghi trong bo nho. KHONG TU VA.",
                summaryHelperVersionNote = "HAI PHIEN BAN KHAC NHAU CUA CUNG MOT HELPER TONG HOP: Retail01 goi mySql_Rpt_GetClauseSelect_RptStatistic_GrpDealer_Summary01() - KHONG THAM SO; InStock01 goi ..._Summary01_New20180726(\"and md.FlagActive = '1'\") => ban ton kho LOAI dai ly da ngung hoat dong, ban ban le THI KHONG => KHUNG DONG DAI LY cua hai bao cao khac nhau. Lai mot nguon nua khien hai so khong khop.",
                rbacNote = "RBAC to hop (3) CHAT o CA HAI: 'inner join Mst_Dealer md ... and (md.BUCode like @strBUPatternOfUser)' kem chu thich nguon 'Must inner join to filter AbilityOfUser' / 'Danh sach Dai ly Duoc Truy cap'. KHONG phai lo.",
                activeLineNote = "PORT DONG ACTIVE: LoaiThungText tung la 'case' liet ke cung (TKI/TLU/TLA/KMU/TKC) - CA KHOI BI COMMENT; dong dang chay la mlt.TenLoaiThung lay tu master Mst_LoaiThung => port DUNG MASTER, khong chep bang ma cung. Thread.Sleep(4000) tren duong thanh cong o CA HAI - KHONG port.",
                dynamicTableNote = "CACH XU SO BANG DONG THU BA: ca hai goi mot HAM CHUNG nhan strIsGet_dt_Car_Car_Detail, 'dt_Car_Car_Detail' (ten bang chi tiet) va strFunctionName (ten bang tong hop) roi out dsResult => logic dat ten duoc TACH RA DUNG CHUNG, khong lap Tables[n] o tung bao cao. Bo sung cho luat C0-...tricesimustertius.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢ 1:1: DLSDDDeliveryStatus láº¥y tá»« DealerDealDetail.DeliveryStatus theo Ä‘Ăºng nguá»“n Biz.HTC.WH.cs:165747."
            });
        }).RequireAuthorization();


        app.MapGet("/api/reports/grpdealer-instock01", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? tDate, string? isGetDetail, string? buPattern) =>
        {
            var asOf = tDate ?? DateTime.Now.Date;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            // đŸ”´ KHĂC Retail01: helper báº£n `_New20180726` truyá»n `and md.FlagActive = '1'` â‡’ CHá»ˆ Ä‘áº¡i lĂ½ active.
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealById = deals.ToDictionary(d => d.Id);
            var carIdsAll = dtls.Select(d => d.CarId).Distinct().ToList();
            var cvsAll = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.CarId != null && carIdsAll.Contains(v.CarId)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());

            // #tblCarOwner â€” GIá»® hai Ä‘iá»u kiá»‡n ká»³ (khĂ¡c háº³n Retail01, xem periodFilterMismatchNote á»Ÿ endpoint kia).
            var owner = new List<(DealerDeal Deal, DealerDealDetail Dtl)>();
            foreach (var d in dtls)
            {
                if (!dealById.TryGetValue(d.DealId, out var head)) continue;
                if (head.DealerCodeBuyer == null || !dealers.ContainsKey(head.DealerCodeBuyer)) continue;
                if (!string.IsNullOrWhiteSpace(dealerCode)
                    && !string.Equals(head.DealerCodeBuyer, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (!(d.DeliveryDate != null && d.DeliveryDate <= asOf)) continue;   // giao tá»›i Ä‘áº¡i lĂ½ trong ká»³
                cvsAll.TryGetValue(d.CarId, out var cv);
                if (cv == null) continue;
                // đŸ”´ #B348-date GAP-FIX: Car_Car.CreatedDate/CarCancelDate nay da co (CarVinMaster) â€” ap dung
                //   DUNG hai dieu kien ky cua nguon (ban nay GIU, khac Retail01 da comment - xem periodFilterNote).
                if (!(cv.CreatedDate != null && cv.CreatedDate <= asOf)) continue;
                if (!(cv.CarCancelDate == null || cv.CarCancelDate > asOf)) continue;
                owner.Add((head, d));
            }

            // #tblCarSold â€” xe Ä‘Ă£ bĂ¡n thá»±c sá»± trong ká»³ (Ä‘áº¡i lĂ½ nháº­p = Ä‘áº¡i lĂ½ xuáº¥t).
            var byCar = dtls.GroupBy(d => d.CarId).ToDictionary(g => g.Key, g => g.ToList());
            var sold = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (head, d) in owner)
            {
                if (!byCar.TryGetValue(d.CarId, out var sames)) continue;
                foreach (var sd in sames)
                {
                    if (sd.DealId == d.DealId) continue;
                    if (!dealById.TryGetValue(sd.DealId, out var sell)) continue;
                    if (sell.DealNo == head.DealNo) continue;
                    if (!(sd.DeliveryDate != null && sd.DeliveryDate <= asOf)) continue;
                    if (!string.Equals(head.DealerCodeBuyer, sell.DealerCode, StringComparison.OrdinalIgnoreCase)) continue;
                    sold.Add(d.CarId + "|#|" + head.DealNo);
                }
            }

            // #tblCarInStock â€” Lá»ŒC NGÆ¯á»¢C: sá»Ÿ há»¯u trá»« Ä‘Ă£ bĂ¡n.
            var inStock = owner.Where(x => !sold.Contains(x.Dtl.CarId + "|#|" + x.Deal.DealNo)).ToList();

            var detail = inStock.Select(x =>
            {
                cvsAll.TryGetValue(x.Dtl.CarId, out var cv);
                return new
                {
                    MyTotal = 1,
                    x.Deal.DealNo, DealerCode = x.Deal.DealerCodeBuyer, x.Dtl.CarId, cv?.VIN,
                    CCSpecCode = cv?.SpecCode, CCModelCode = cv?.ModelCode, CCColorCode = cv?.ColorCode,
                    DLSDDDeliveryDate = x.Dtl.DeliveryDate
                };
            }).ToList();

            var summary = detail.GroupBy(d => d.DealerCode)
                .Select(g => new { DealerCode = g.Key, DealerName = g.Key != null && dealers.TryGetValue(g.Key, out var dl) ? dl.DealerName : null, MyTotal = g.Count() })
                .ToList();

            return Results.Ok(new
            {
                count = summary.Count,
                asOf,
                dt_Car_Car_Detail = isGetDetail == "1" ? detail : null,
                RptStatistic_GrpDealerInStock01 = summary,
                reverseFilterNote = "Nguon dung KY THUAT LOC NGUOC (chu thich '(*1) Su dung ky thuat loc nguoc'): #tblCarInStock = #tblCarOwner LEFT JOIN #tblCarSold ON CarId+DealNo WHERE cs.CarId is null => loai tru cac xe DA BAN THUC SU TRONG KY.",
                dealerActiveFilterNote = "KHAC Retail01: helper ban _New20180726 truyen \"and md.FlagActive = '1'\" => bao cao TON KHO chi tinh dai ly con hoat dong, bao cao BAN LE thi khong loc => khung dong dai ly cua hai bao cao KHAC NHAU.",
                periodFilterNote = "Ban nay GIU du hai dieu kien ky ma Retail01 da comment: 'and cc.CreatedDate <= @strTDate' va 'and (cc.CarCancelDate is null or cc.CarCancelDate > @strTDate)'. Chi tiet o periodFilterMismatchNote cua /api/reports/grpdealer-retail01.",
                dateGapFixNote = "GAP-FIX (2026-10-06, #B348): Car_Car.CreatedDate/CarCancelDate (CarVinMaster) nay da co => AP DUNG DUNG hai dieu kien ky cua nguon (CreatedDate <= asOf; CarCancelDate is null or > asOf), KHONG con de NULL/bo qua nhu truoc."
            });
        }).RequireAuthorization();

        // ===== #B344/#B345 PIVOT LĂI THá»¬ & THÄ‚M KHĂCH HĂ€NG â€” cáº·p SINH ÄĂ”I Lá»†CH NHAU
        //       (`RptPivot_DlrDriveTest_WH_New20181119` / `RptPivot_DlrCtmVisit_WH_New20181119`,
        //        `DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset lá»‡ch 5 dĂ²ng**:
        //   DriveTest laptop `155346,155528` â‰¡ 150 `155351,155533` â‡’ **`6cec966bbe1993e0447812a7b116ba38`**
        //   CtmVisit  laptop `155529,155705` â‰¡ 150 `155534,155710` â‡’ **`7f96b5101a01b53a58cfa520068614e7`**
        //   Cá»­a WS64 sá»‘ng: `:76514` â†’ DriveTest, `:76448` â†’ CtmVisit.
        //
        // đŸ”´đŸ”´đŸ”´ **HAI SINH ÄĂ”I Gáº¦N NHÆ¯ Y Há»†T, NHÆ¯NG Báº¢N "THÄ‚M KHĂCH HĂ€NG" Láº I **THIáº¾U Háº²N THĂ”NG TIN
        //        KHĂCH HĂ€NG****: `DriveTest` cĂ³ `LEFT JOIN DLS_DealerCustomer ddc ON ddc.CustomerCode = ddt.CustomerCode`
        //   vĂ  **8 cá»™t** `DDCFullName, DDCFullNameEN, DDCAddress, DDCPhoneNo, DDCTaxCode, DDCEmail,
        //   DDCIDCardNo, DDCIDCardType`. Báº£n `CtmVisit` **khĂ´ng cĂ³ join nĂ y vĂ  khĂ´ng cĂ³ 8 cá»™t Ä‘Ă³**.
        //   â‡’ BĂ¡o cĂ¡o *thÄƒm khĂ¡ch hĂ ng* khĂ´ng tra Ä‘Æ°á»£c khĂ¡ch lĂ  ai, trong khi bĂ¡o cĂ¡o *lĂ¡i thá»­* thĂ¬ cĂ³.
        //     Nghá»‹ch lĂ½ nghiá»‡p vá»¥. đŸ“Œ Ghi láº¡i, **khĂ´ng tá»± thĂªm join** (Ä‘Ă³ lĂ  Ä‘á»•i pháº¡m vi bĂ¡o cĂ¡o).
        //
        // âœ…đŸ”´ **CHĂ THĂCH NGUá»’N THá»ªA NHáº¬N THáº²NG VIá»†C Táº®T Cá»”NG PHĂ‚N QUYá»€N**: trong `CtmVisit`, ngay chá»—
        //   `myCommon_CheckHTCDirect` bá»‹ comment cáº£ khá»‘i, nguá»“n viáº¿t `//cho  phan quyen thoai mai`.
        //   â‡’ ÄĂ¢y lĂ  **Ă½ Ä‘á»‹nh Ä‘Æ°á»£c ghi rĂµ**, khĂ´ng pháº£i xoĂ¡ nháº§m (khĂ¡c #B293/#B323 nÆ¡i khá»‘i gate biáº¿n máº¥t
        //     khĂ´ng Ä‘á»ƒ láº¡i dáº¥u váº¿t). Cá»™ng vá»›i viá»‡c **bá»™ lá»c pháº¡m vi VáºªN CĂ’N** trong `inner join`
        //     (`dl.BUCode like @strBUPatternOfUser`) â‡’ **tá»• há»£p (3) â€” cháº¥p nháº­n Ä‘Æ°á»£c, KHĂ”NG pháº£i lá»—**.
        //   đŸ“Œ Cáº£ hai báº£n Ä‘á»u comment gate; cáº£ hai báº£n Ä‘á»u giá»¯ bá»™ lá»c â‡’ cĂ¹ng káº¿t luáº­n.
        //
        // đŸ”´ **`Tables[dsGetData.Tables.Count - 1]` â€” Láº¤Y Báº¢NG CUá»I, KHĂ”NG PHáº¢I `Tables[0]`**:
        //   `DataTable dt = dsGetData.Tables[dsGetData.Tables.Count - 1];`
        //   â‡’ ÄĂ¢y lĂ  **cĂ¡ch phĂ²ng thá»§ Ä‘Ăºng** trÆ°á»›c cĂ¡i báº«y "cĂ¢u debug bá»‹ bá» quĂªn chiáº¿m `Tables[0]`" Ä‘Ă£ gáº·p
        //     **SĂU** láº§n (#B290/#B296/#B299/#B308/#B311/#B329). Äiá»ƒm sĂ¡ng hiáº¿m â€” ghi láº¡i lĂ m Ä‘á»‘i chá»©ng.
        //
        // đŸ”´ `--//[mylock]` **rÆ¡i máº¥t á»Ÿ báº£n `CtmVisit`**: `left join Mst_CarModel mcm` vĂ 
        //   `left join Mst_CtmRangeAge mcra` á»Ÿ báº£n DriveTest **cĂ³** dáº¥u, á»Ÿ báº£n CtmVisit **khĂ´ng**.
        //   Vi pháº¡m luáº­t nhĂ  "má»i báº£ng trong SQL pháº£i cĂ³ `--//[mylock]`" â‡’ hai báº£ng nĂ y **khĂ´ng Ä‘Æ°á»£c rowlock**.
        //
        // đŸ”´ Báº£n `DriveTest` Ä‘áº·t tĂªn biáº¿n `dt_RptPivot_**CtmVisit**` â‡’ **chĂ©p tá»« báº£n CtmVisit sang** (chiá»u
        //   sao chĂ©p xĂ¡c Ä‘á»‹nh Ä‘Æ°á»£c). VĂ´ háº¡i nhÆ°ng chá»©ng minh hai hĂ m cĂ¹ng gá»‘c.
        // đŸ”´ **TĂªn báº£ng tráº£ vá» Lá»†CH TIá»€N Tá»**: DriveTest â†’ `"RptPivot_DlrDriveTest"` (cĂ³ `Dlr`),
        //   CtmVisit â†’ `"RptPivot_CtmVisit"` (**máº¥t `Dlr`**) dĂ¹ hĂ m tĂªn `RptPivot_**Dlr**CtmVisit`.
        //   ÄĂ¢y lĂ  **há»£p Ä‘á»“ng API**, khĂ´ng sá»­a; port giá»¯ **Ä‘Ăºng** tĂªn nguá»“n.
        // đŸ”´ Cá»™t Ä‘o pivot lĂ  háº±ng `1.0 TOTAL` (Ä‘áº¿m dĂ²ng), khĂ´ng pháº£i tá»•ng tiá»n.
        // đŸ”´ **Port dĂ²ng ACTIVE**: `mcp.SpecDescription` + `left join Mst_CarSpec mcp` **bá»‹ comment á»Ÿ Cáº¢ HAI báº£n**
        //   â‡’ **khĂ´ng** port cá»™t spec.
        // đŸ”´ `@strHTCDealerName` **nháº­n `TConst.HTCConst.HTCDealerCode`** â€” láº§n thá»© **NÄ‚M**
        //   (sau #B269/#B284/#B290/#B329); cĂ¹ng `@strHTCDealerCode` vĂ  `@strTDate` Ä‘á»u **má»“ cĂ´i**
        //   (SQL khĂ´ng dĂ¹ng, bá»™ lá»c ngĂ y Ä‘i qua `BuildClause` sinh `@pâ€¦` riĂªng).
        // đŸ”´ `Thread.Sleep(4000)` trĂªn Ä‘Æ°á»ng thĂ nh cĂ´ng (`/// HoangTV Debug: Sleep WH. (chá»‘t 2019-01-31)`)
        //   â€” **khĂ´ng port** (Ä‘Ă£ ghi luáº­t tá»« trÆ°á»›c, 83 Ä‘iá»ƒm).
        // â ï¸ **Ná»¢**: chÆ°a cĂ³ entity `Mst_CtmRangeAge` â‡’ `RangeAgeName` Ä‘á»ƒ **NULL** + ghi ná»£, **khĂ´ng Ä‘oĂ¡n**.
        app.MapGet("/api/reports/dlr-drivetest-pivot", async (
            AppDbContext db, ITenantContext t,
            DateTime? driveDTimeFrom, DateTime? driveDTimeTo, string? buPattern) =>
        {
            // âœ… Bá»™ lá»c pháº¡m vi CĂ’N NGUYĂN (inner join Mst_Dealer + FlagActive='1' + BUCode like @strBUPatternOfUser).
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToDictionary(d => d.DealerCode, d => d.DealerName, StringComparer.OrdinalIgnoreCase);

            // đŸ”´ Äiá»u kiá»‡n ná»n: ddt.FlagActive = '1'. Bá»™ lá»c ngĂ y trĂªn `ddt.DriveDTime` (BuildClause "@p").
            // đŸ“Œ Cá»™t tÆ°Æ¡ng á»©ng trong MiniHTC Ä‘Ă£ Ä‘Æ°á»£c port tá»« trÆ°á»›c vá»›i tĂªn `DriveDate` â€” dĂ¹ng láº¡i, KHĂ”NG Ä‘áº» cá»™t trĂ¹ng.
            var q = db.DriveTests.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1");
            if (driveDTimeFrom != null) q = q.Where(x => x.DriveDate >= driveDTimeFrom);
            if (driveDTimeTo != null) q = q.Where(x => x.DriveDate <= driveDTimeTo);
            var all = await q.AsNoTracking().ToListAsync();
            var rows0 = all.Where(x => dealers.ContainsKey(x.DealerCode)).ToList();

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            var ages = (await db.CtmRangeAgeMsts.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(a => a.RangeAgeCode).ToDictionary(g => g.Key, g => g.First().RangeAgeName);
            var custCodes = rows0.Where(x => x.CustomerCode != null).Select(x => x.CustomerCode!).Distinct().ToList();
            var custs = (await db.DealerCustomers.Where(c => c.OrgId == t.OrgId && custCodes.Contains(c.CustomerCode)).AsNoTracking().ToListAsync())
                .GroupBy(c => c.CustomerCode).ToDictionary(g => g.Key, g => g.First());

            var rows = rows0.Select(x =>
            {
                DealerCustomer? c = x.CustomerCode != null && custs.TryGetValue(x.CustomerCode, out var cc) ? cc : null;
                return new
                {
                    x.DriveTestCode, x.DealerCode, x.DriverTestType, x.DrvTestPlateNo, x.TestModelCode,
                    x.DriveDate, x.CustomerCode, x.CustomerName, x.PhoneNo, x.Address, x.DriverLicenseNo,
                    x.RangeAge, x.Email, x.DriverTestStatus, x.FlagActive,
                    DealerName = dealers[x.DealerCode],
                    ModelName = models.TryGetValue(x.TestModelCode, out var mn) ? mn : null,
                    RangeAgeName = x.RangeAge != null && ages.TryGetValue(x.RangeAge, out var rn) ? rn : null, // ÄĂ£ tráº£ ná»£: Mst_CtmRangeAge
                    // đŸ”´ 8 cá»™t khĂ¡ch hĂ ng CHá»ˆ CĂ“ á»Ÿ báº£n lĂ¡i thá»­ (báº£n thÄƒm khĂ¡ch hĂ ng KHĂ”NG cĂ³).
                    DDCFullName = c?.FullName, DDCFullNameEN = c?.FullNameEN, DDCAddress = c?.Address,
                    DDCPhoneNo = c?.PhoneNo, DDCTaxCode = c?.TaxCode, DDCEmail = c?.Email,
                    DDCIDCardNo = c?.IDCardNo, DDCIDCardType = c?.IDCardType,
                    TOTAL = 1.0m                            // đŸ”´ cá»™t Ä‘o pivot = háº±ng 1.0
                };
            }).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                outOfScopeCount = all.Count - rows0.Count,
                RptPivot_DlrDriveTest = rows,               // đŸ”´ tĂªn báº£ng nguá»“n â€” CĂ“ tiá»n tá»‘ `Dlr`
                twinAsymmetryNote = "HAI SINH DOI GAN NHU Y HET nhung ban 'tham khach hang' (RptPivot_DlrCtmVisit) THIEU HAN thong tin khach hang: ban lai thu co 'LEFT JOIN DLS_DealerCustomer ddc ON ddc.CustomerCode = ddt.CustomerCode' va 8 cot DDCFullName/DDCFullNameEN/DDCAddress/DDCPhoneNo/DDCTaxCode/DDCEmail/DDCIDCardNo/DDCIDCardType; ban CtmVisit KHONG co join do va khong co 8 cot do. Bao cao 'tham khach hang' khong tra duoc khach la ai trong khi bao cao 'lai thu' thi co. Ghi lai, KHONG tu them join (do la doi pham vi bao cao).",
                lastTableNote = "Nguon lay 'Tables[dsGetData.Tables.Count - 1]' - BANG CUOI, khong phai Tables[0]. Day la cach PHONG THU DUNG truoc bay 'cau debug bi bo quen chiem Tables[0]' da gap SAU lan (#B290/#B296/#B299/#B308/#B311/#B329). Diem sang hiem - ghi lai lam doi chung.",
                rbacNote = "RBAC to hop (3) - CHAP NHAN DUOC, KHONG phai lo: myCommon_CheckHTCDirect bi comment ca khoi NHUNG bo loc pham vi VAN CON trong inner join (dl.BUCode like @strBUPatternOfUser + dl.FlagActive='1'). Ban CtmVisit con ghi ro y dinh bang chu thich '//cho phan quyen thoai mai' - khac #B293/#B323 noi khoi gate bien mat khong de lai dau vet.",
                orphanParamsNote = "@strHTCDealerName NHAN TConst.HTCConst.HTCDealerCode - lan thu NAM (sau #B269/#B284/#B290/#B329). @strHTCDealerCode, @strHTCDealerName va @strTDate deu MO COI (SQL khong dung; bo loc ngay di qua BuildClause sinh @p... rieng).",
                commentedLinesNote = "PORT DONG ACTIVE: 'mcp.SpecDescription' va 'left join Mst_CarSpec mcp' BI COMMENT o CA HAI ban => KHONG port cot spec. 'Thread.Sleep(4000)' tren duong thanh cong (HoangTV Debug: Sleep WH, chot 2019-01-31) - KHONG port.",
                debtNote = "ÄĂƒ TRáº¢ Ná»¢: Mst_CtmRangeAge Ä‘Ă£ Ä‘Æ°á»£c bá»• sung, RangeAgeName Ä‘Ă£ map theo RangeAgeCode."
            });
        }).RequireAuthorization();


        app.MapGet("/api/reports/dlr-ctmvisit-pivot", async (
            AppDbContext db, ITenantContext t,
            DateTime? visitDTimeFrom, DateTime? visitDTimeTo, string? buPattern) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToDictionary(d => d.DealerCode, d => d.DealerName, StringComparer.OrdinalIgnoreCase);

            // đŸ”´ Äiá»u kiá»‡n ná»n: dcv.FlagActive = '1'. Bá»™ lá»c ngĂ y trĂªn `dcv.VisitDTime`.
            var q = db.CtmVisits.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1");
            if (visitDTimeFrom != null) q = q.Where(x => x.VisitDTime >= visitDTimeFrom);
            if (visitDTimeTo != null) q = q.Where(x => x.VisitDTime <= visitDTimeTo);
            var all = await q.AsNoTracking().ToListAsync();
            var rows0 = all.Where(x => dealers.ContainsKey(x.DealerCode)).ToList();

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            var ages = (await db.CtmRangeAgeMsts.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(a => a.RangeAgeCode).ToDictionary(g => g.Key, g => g.First().RangeAgeName);

            // đŸ”´ KHĂ”NG join DLS_DealerCustomer â€” báº£n nguá»“n CtmVisit khĂ´ng cĂ³ (xem twinAsymmetryNote).
            var rows = rows0.Select(x => new
            {
                x.CusVisitCode, x.DealerCode, x.Gender, x.RangeAge, x.ModelCode,
                x.VisitDTime, x.FlagActive, x.CreatedBy,
                DealerName = dealers[x.DealerCode],
                ModelName = models.TryGetValue(x.ModelCode, out var mn) ? mn : null,
                RangeAgeName = x.RangeAge != null && ages.TryGetValue(x.RangeAge, out var arn) ? arn : null, // ÄĂ£ tráº£ ná»£: Mst_CtmRangeAge
                TOTAL = 1.0m
            }).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                outOfScopeCount = all.Count - rows0.Count,
                RptPivot_CtmVisit = rows,                   // đŸ”´ tĂªn báº£ng nguá»“n â€” Máº¤T tiá»n tá»‘ `Dlr` (giá»¯ Ä‘Ăºng nguá»“n)
                missingCustomerJoinNote = "Ban nay KHONG co 'LEFT JOIN DLS_DealerCustomer' va KHONG co 8 cot DDC* ma ban lai thu (RptPivot_DlrDriveTest) co. Da ghi o twinAsymmetryNote cua endpoint /api/reports/dlr-drivetest-pivot. KHONG tu them join.",
                tableNameNote = "TEN BANG TRA VE LECH TIEN TO: DriveTest -> 'RptPivot_DlrDriveTest' (co Dlr), CtmVisit -> 'RptPivot_CtmVisit' (MAT Dlr) du ham ten RptPivot_DlrCtmVisit. Day la HOP DONG API - port giu DUNG ten nguon, khong sua.",
                mylockNote = "'--//[mylock]' ROI MAT o ban CtmVisit: 'left join Mst_CarModel mcm' va 'left join Mst_CtmRangeAge mcra' o ban DriveTest CO dau, o ban CtmVisit KHONG => hai bang nay khong duoc rowlock. Vi pham luat nha 'moi bang trong SQL phai co --//[mylock]'.",
                copyDirectionNote = "Ban DriveTest dat ten bien 'dt_RptPivot_CtmVisit' => CHEP TU BAN CtmVisit SANG (chieu sao chep xac dinh duoc). Vo hai nhung chung minh hai ham cung goc.",
                rbacNote = "RBAC to hop (3): gate myCommon_CheckHTCDirect bi comment kem chu thich nguon '//cho phan quyen thoai mai' (Y DINH DUOC GHI RO), nhung bo loc pham vi VAN CON trong inner join => KHONG phai lo."
            });
        }).RequireAuthorization();


        // ===== #B346 THá»NG KĂ Äá»€ NGHá» GIAO Há»’ SÆ  XE HTC â€” `RptStatistic_HTC_CarDocReq_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y**: laptop `154974,155345` â‰¡ 150 `154979,155350` â‡’ **`7fcc6cdfa990547e88565bfb87477e7d`**.
        //   Cá»­a WS64 sá»‘ng: `:76671`.
        //
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T #1 â€” ÄIá»€U KIá»†N "CHÆ¯A GIAO Há»’ SÆ " Bá» VĂ” HIá»†U Bá»I `OR` TRĂN Báº¢NG `LEFT JOIN`**:
        //     `LEFT JOIN Pmt_GuaranteeDetail pgd ON pgd.CarId = cc.CarId AND pgd.GuaranteeDetailStatus NOT IN ('R','C')`
        //     `WHERE â€¦ AND (cv.MortageEndDate IS NULL  --ChÆ°a cĂ³ ngĂ y giao há»“ sÆ¡`
        //     `             Or pgd.DateStart IS null )`
        //   Xe **khĂ´ng cĂ³ báº£o lĂ£nh** â‡’ `pgd.DateStart` lĂ  NULL (do left join khĂ´ng khá»›p) â‡’ **váº¿ pháº£i LUĂ”N ÄĂNG**
        //   â‡’ váº¿ trĂ¡i `cv.MortageEndDate IS NULL` **khĂ´ng cĂ²n tĂ¡c dá»¥ng** vá»›i nhĂ³m xe Ä‘Ă³.
        //   â‡’ **Xe ÄĂƒ giao há»“ sÆ¡ váº«n lá»t vĂ o bĂ¡o cĂ¡o "tá»“n/Ä‘á» nghá»‹ giao há»“ sÆ¡"** miá»…n lĂ  chÆ°a cĂ³ báº£o lĂ£nh.
        //   đŸ“Œ CĂ¹ng há» vá»›i #B254/#B263/#B293/#B299/#B305/#B308 (Ä‘iá»u kiá»‡n Ä‘áº·t sai chá»— so vá»›i `left join`), nhÆ°ng
        //     á»Ÿ Ä‘Ă¢y lĂ  **`OR` nuá»‘t Ä‘iá»u kiá»‡n**, khĂ´ng pháº£i `left join` hoĂ¡ `inner`. **KHĂ”NG tá»± vĂ¡.**
        //
        // đŸ”´đŸ”´đŸ”´ **Lá»– RBAC â€” CA 32 (tá»• há»£p (2): KHĂ”NG cá»•ng + KHĂ”NG lá»c)**:
        //   `myCommon_CheckHTCDirect` = **0 hit**; `@strBUPatternOfUser` **Ä‘Æ°á»£c bind** nhÆ°ng Ä‘áº¿m Ä‘Æ°á»£c Ä‘Ăºng **1**
        //   láº§n trong cáº£ hĂ m â€” chĂ­nh lĂ  dĂ²ng bind â‡’ **SQL khĂ´ng dĂ¹ng**. HĂ m tráº£ xe + há»“ sÆ¡ + **sá»‘ tiá»n cá»c/báº£o
        //   lĂ£nh** cá»§a **má»i Ä‘áº¡i lĂ½**. Náº·ng. **KHĂ”NG tá»± bá»‹t** â€” port tráº£ `outOfScopeCount` + cá» `enforceBuScope`.
        //
        // đŸ”´đŸ”´ **BUG THáº¬T #2 â€” `cdrd`/`cdrl` ÄÆ¯á»¢C JOIN HAI Láº¦N Vá»I ÄIá»€U KIá»†N KHĂC NHAU**:
        //   láº§n 1 (`#tbl_Car_Car_Filter`): `INNER JOIN â€¦ AND cdrd.DRDtlStatus = 'A' AND cdrl.DRListStatus = 'A'`;
        //   láº§n 2 (`#tbl_Car_Car_Final`): `LEFT JOIN â€¦ AND cdrd.DRDtlStatus NOT IN ('R','C')` â€” **lá»ng hÆ¡n**.
        //   Cá»™t `cdrd.DRDtlStatus`, `cdrd.DRListCode` á»Ÿ select cuá»‘i láº¥y tá»« **láº§n 2** â‡’ má»™t VIN cĂ³ nhiá»u dĂ²ng
        //   `Car_DocReqDtl` khĂ´ng R/C sáº½ **ná»Ÿ dĂ²ng** so vá»›i bá»™ lá»c gá»‘c chá»‰ nháº­n `'A'`.
        //
        // đŸ”´đŸ”´ **BUG THáº¬T #3 â€” NHĂNH `else` Cá»¦A `DutyDays_Range` GOM Cáº¢ NULL LáºªN Sá» Ă‚M VĂ€O NHĂ“M THáº¬T `'00-02'`**:
        //     `--  when (DutyDays <=0) then N'  < 0'`   â† **bá»‹ comment**
        //     `â€¦ else '00-02' end as DutyDays_Range`
        //   â‡’ `DutyDays <= 0` (giao **trÆ°á»›c** háº¡n) vĂ  `DutyDays` NULL **Ä‘á»u bá»‹ Ä‘áº¿m vĂ o nhĂ³m `'00-02'`** â€” má»™t
        //     nhĂ³m **cĂ³ tháº­t** trong bĂ¡o cĂ¡o. Nguy hÆ¡n #B281 (nhĂ£n rĂ¡c `'X=0%'` dá»… nháº­n ra) vĂ¬ á»Ÿ Ä‘Ă¢y sá»‘ **trá»™n
        //     tháº³ng vĂ o nhĂ³m há»£p lá»‡**, khĂ´ng cĂ³ dáº¥u hiá»‡u.
        // đŸ”´ `DutyCompletedPercent_Range` cĂ³ `else 'X=0%'` â€” nhĂ£n rĂ¡c gom má»i dĂ²ng **NULL**
        //   (`UnitPriceActual` = 0/NULL â‡’ phĂ©p chia ra NULL). CĂ¹ng khuĂ´n #B281.
        // âœ… Äá»‘i chá»©ng tá»‘t: ngÆ°á»¡ng dĂ¹ng **`>= 100.0`**, khĂ´ng pháº£i `= 100` trĂªn sá»‘ thá»±c (khĂ¡c #B278).
        //
        // đŸ”´ `@strTDateMax` Ä‘Æ°á»£c bind (`TConst.DateTimeSpecial.DateMax`) nhÆ°ng SQL dĂ¹ng **literal `'2100-01-01'`**
        //   kĂ¨m chĂº thĂ­ch `--- @strTDateMax ---------` â‡’ tham sá»‘ bá»‹ thay báº±ng **háº±ng chĂ©p tay**. ÄĂ£ Ä‘á»‘i chiáº¿u:
        //   `Const.Main.cs:302  DateMax = "2100-01-01"` â‡’ **hiá»‡n Ä‘ang trĂ¹ng**; rá»§i ro tiá»m áº©n náº¿u háº±ng Ä‘á»•i.
        // đŸ”´ `@strHTCDealerName` nháº­n `HTCDealerCode` â€” láº§n thá»© **SĂU**.
        // âœ… **Äá»‘i chá»©ng tá»‘t vá» sá»‘ báº£ng Ä‘á»™ng**: cĂ¢u chi tiáº¿t náº±m sau `if (@strIsGetDetail = '1')` (T-SQL, **khĂ´ng**
        //   `beginâ€¦end`) nĂªn **sá»‘ báº£ng tráº£ vá» thay Ä‘á»•i 2â†”3**; phĂ­a C# xá»­ **Ä‘Ăºng** báº±ng con trá» cháº¡y
        //   `int nIdx = 0; if (StringEqual(strIsGetDetail, Flag.Active)) { Tables[nIdx++].TableName = "tblDetail"; }`
        //   `Tables[nIdx++].TableName = strFunctionName;` â€” khĂ´ng hard-code chá»‰ sá»‘. Ghi láº¡i lĂ m máº«u.
        // đŸ”´ Ba má»‘c tuáº§n tĂ­nh tá»« **Chá»§ nháº­t Ä‘áº§u tuáº§n hiá»‡n táº¡i** (`GetDayOfWeek(TDate, DayOfWeek.Sunday)`), rá»“i
        //   `+7`, `+14` â‡’ nhĂ£n `DlvImmediate` / `DlvThisWeek` / `DlvNextWeek` / `DlvOverNextWeek`.
        //   `RefDate` = `CVCQStartDate` ?? `CVCQExpectedDate` ?? `'2100-01-01'`.
        // â ï¸ **Ná»¢ (khĂ´ng Ä‘oĂ¡n cĂ´ng thá»©c)**: `DutyCompletedPercent` =
        //   `(Deposit.AmountTotal + pmgd.GuaranteeValue) / cc.UnitPriceActual * 100` vĂ 
        //   `DutyDays = DateDiff(day, cdrl.ApprovedDate2, @strTDate)` â€” táº§ng `Pmt_GuaranteeDetail.GuaranteeValue`,
        //   `Car_DocReqList.ApprovedDate2`, `Car_VIN.CVCQStartDate/CVCQExpectedDate` **chÆ°a cĂ³** â‡’ Ä‘á»ƒ **NULL**,
        //   má»i Ă´ Ä‘áº¿m theo dáº£i tráº£ **0**, vĂ  **khĂ´ng** tá»± suy ra sá»‘.
        app.MapGet("/api/reports/htc-cardocreq", async (
            AppDbContext db, ITenantContext t,
            string? isGetDetail, string? buPattern, string? enforceBuScope) =>
        {
            var tDate = DateTime.Now.Date;
            // đŸ”´ Ba má»‘c tuáº§n tĂ­nh tá»« CHá»¦ NHáº¬T Ä‘áº§u tuáº§n hiá»‡n táº¡i, khĂ´ng pháº£i tá»« hĂ´m nay.
            var beginThisWeek = tDate.AddDays(-(int)tDate.DayOfWeek);
            var next1Week = beginThisWeek.AddDays(7);
            var next2Week = beginThisWeek.AddDays(14);

            // đŸ”´đŸ”´đŸ”´ Lá»– RBAC CA 32: nguá»“n KHĂ”NG cá»•ng vĂ  KHĂ”NG lá»c. Port KHĂ”NG tá»± bá»‹t â€” chá»‰ Ä‘o vĂ  tráº£ cá».
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var enforce = enforceBuScope == "1";
            var inScope = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // đŸ”´ Bá»™ lá»c nguá»“n: cdrd.DRDtlStatus='A' vĂ  cdrl.DRListStatus='A'.
            var reqs = await db.CarDocRequests.Where(r => r.OrgId == t.OrgId && r.Status == "A").AsNoTracking().ToListAsync();
            var reqIds = reqs.Select(r => r.Id).ToHashSet();
            var reqCars = (await db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(c => reqIds.Contains(c.RequestId)).ToList();

            var vins = reqCars.Select(c => c.CarId).Where(v => !string.IsNullOrEmpty(v)).Distinct().ToList();
            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First());

            var carIds = cvs.Values.Select(v => v.CarId ?? v.VIN).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            var payDeposits = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "F" }, true);

            var grtRows = await (from d in db.BankGuaranteeDtls
                                 join h in db.BankGuarantees on d.GuaranteeId equals h.Id
                                 where d.OrgId == t.OrgId && h.OrgId == t.OrgId
                                       && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")
                                       && (h.Status == "A" || h.Status == "F")
                                       && carIds.Contains(d.CarId ?? d.VIN)
                                 select new { Key = d.CarId ?? d.VIN, d.GrtValue }).ToListAsync();
            var grtByCar = grtRows.GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue));

            var reqById = reqs.ToDictionary(r => r.Id);
            var rows0 = reqCars.Select(c =>
            {
                cvs.TryGetValue(c.CarId, out var cv);
                var head = reqById.TryGetValue(c.RequestId, out var h) ? h : null;
                return new { Car = c, Cv = cv, Head = head };
            })
            // đŸ”´đŸ”´đŸ”´ BUG NGUá»’N #1 giá»¯ nguyĂªn hĂ¬nh dáº¡ng: Ä‘iá»u kiá»‡n "(MortageEndDate is null OR pgd.DateStart is null)".
            //   Táº§ng Pmt_GuaranteeDetail chÆ°a cĂ³ â‡’ pgd.DateStart LUĂ”N null â‡’ váº¿ pháº£i luĂ´n Ä‘Ăºng â‡’ Ä‘Ăºng nhÆ° nguá»“n
            //   hĂ nh xá»­ vá»›i xe khĂ´ng báº£o lĂ£nh: Ä‘iá»u kiá»‡n trĂ¡i KHĂ”NG lá»c. Tráº£ cá» Ä‘á»ƒ khĂ´ng ai tÆ°á»Ÿng Ä‘Ă£ lá»c.
            .ToList();

            var rows = rows0
                .Where(x => !enforce || (x.Head?.DealerCode != null && inScope.Contains(x.Head.DealerCode)))
                .Select(x =>
                {
                    var carKey = x.Cv?.CarId ?? x.Cv?.VIN ?? x.Car.CarId;
                    var unitPrice = x.Cv?.UnitPriceActual ?? 0m;
                    var pDep = payDeposits.TryGetValue(carKey, out var pd) ? pd.AmountTotal : 0m;
                    var grtVal = grtByCar.TryGetValue(carKey, out var gv) ? gv : 0m;
                    var dutyCompletedPercent = unitPrice == 0m ? (decimal?)null : Math.Round(((pDep + grtVal) / unitPrice) * 100m, 2);

                    var dutyDays = x.Head?.ApprovedDate2 == null ? (int?)null : (int)(tDate - x.Head.ApprovedDate2.Value.Date).TotalDays;

                    var dutyCompletedPercentRange = dutyCompletedPercent switch
                    {
                        null => "X=0%",
                        <= 0m => "  0%",
                        < 100m => " > 0% vĂ  < 100%",
                        >= 100m => "100%"
                    };

                    var pVal = dutyCompletedPercent ?? 0m;
                    var p000 = (dutyCompletedPercent != null && pVal <= 0m) ? 1 : 0;
                    var p099 = (dutyCompletedPercent != null && pVal > 0m && pVal < 100m) ? 1 : 0;
                    var p100 = (dutyCompletedPercent != null && pVal >= 100m) ? 1 : 0;
                    var p099X = (dutyCompletedPercent != null && pVal < 100m) ? 1 : 0;
                    var p100X = 1;
                    var dDays = dutyDays ?? 0;
                    var p100_00_15 = (dutyCompletedPercent != null && pVal >= 100m && dDays <= 15) ? 1 : 0;
                    var p100_16_30 = (dutyCompletedPercent != null && pVal >= 100m && dDays >= 16 && dDays <= 30) ? 1 : 0;
                    var p100_31_45 = (dutyCompletedPercent != null && pVal >= 100m && dDays >= 31 && dDays <= 45) ? 1 : 0;
                    var p100_46_60 = (dutyCompletedPercent != null && pVal >= 100m && dDays >= 46 && dDays <= 60) ? 1 : 0;
                    var p100_61_zz = (dutyCompletedPercent != null && pVal >= 100m && dDays >= 61) ? 1 : 0;
                    var p099_00_15 = (dutyCompletedPercent != null && pVal < 100m && dDays <= 15) ? 1 : 0;
                    var p099_16_30 = (dutyCompletedPercent != null && pVal < 100m && dDays >= 16 && dDays <= 30) ? 1 : 0;
                    var p099_31_45 = (dutyCompletedPercent != null && pVal < 100m && dDays >= 31 && dDays <= 45) ? 1 : 0;
                    var p099_46_60 = (dutyCompletedPercent != null && pVal < 100m && dDays >= 46 && dDays <= 60) ? 1 : 0;
                    var p099_61_zz = (dutyCompletedPercent != null && pVal < 100m && dDays >= 61) ? 1 : 0;

                    return new
                    {
                        VIN = x.Car.CarId,
                        DRListCode = x.Head?.RequestNo,
                        DRDtlStatus = x.Head?.Status,
                        DealerCode = x.Head?.DealerCode,
                        CVModelCode = x.Cv?.ModelCode,
                        CVSpecCode = x.Cv?.SpecCode,
                        CVColorCode = x.Cv?.ColorCode,
                        DutyCompletedPercent = dutyCompletedPercent,
                        DutyDays = dutyDays,
                        DutyCompletedPercent_Range = dutyCompletedPercentRange,
                        // đŸ”´đŸ”´đŸ”´ GIá»® NGUYĂN HĂŒNH Dáº NG BUG NGUá»’N: nhĂ¡nh `when (DutyDays <= 0)` Bá» COMMENT nĂªn
                        //   DutyDays <= 0 (giao TRÆ¯á»C háº¡n) vĂ  DutyDays NULL Ä‘á»u rÆ¡i vĂ o nhĂ³m THáº¬T '00-02'.
                        DutyDays_Range = DutyDaysRangeAsSource(dutyDays),
                        // đŸ”´ #B346-date GAP-FIX: Car_VIN.CVCQStartDate/CVCQExpectedDate (CarVinMaster.CQStartDate/
                        //   CQExpectedDate) nay da co => noi dung RefDate + phan nhom DeliveryRangeType dung cong thuc
                        //   nguon (RptSQLQuery.cs: RefDate <= @strTDate / tDate_Next1Week / tDate_Next2Week).
                        RefDate = x.Cv?.CQStartDate ?? x.Cv?.CQExpectedDate ?? new DateTime(2100, 1, 1),
                        DeliveryRangeType = DeliveryRangeTypeOf(x.Cv?.CQStartDate ?? x.Cv?.CQExpectedDate ?? new DateTime(2100, 1, 1), beginThisWeek, next1Week, next2Week),
                        TOTAL = 1.0m,
                        DutyCompletedPercent_000 = p000,
                        DutyCompletedPercent_099 = p099,
                        DutyCompletedPercent_100 = p100,
                        DutyCompletedPercent_099X = p099X,
                        DutyCompletedPercent_100X = p100X,
                        DutyCompletedPercent_100_00_15 = p100_00_15,
                        DutyCompletedPercent_100_16_30 = p100_16_30,
                        DutyCompletedPercent_100_31_45 = p100_31_45,
                        DutyCompletedPercent_100_46_60 = p100_46_60,
                        DutyCompletedPercent_100_61_zz = p100_61_zz,
                        DutyCompletedPercent_099_00_15 = p099_00_15,
                        DutyCompletedPercent_099_16_30 = p099_16_30,
                        DutyCompletedPercent_099_31_45 = p099_31_45,
                        DutyCompletedPercent_099_46_60 = p099_46_60,
                        DutyCompletedPercent_099_61_zz = p099_61_zz
                    };
                }).ToList();

            // đŸ”´ Báº£ng tá»•ng há»£p: group by CCDealerCode, CCDealerName, MCSSpecCode, MCSSpecDescription,
            //    DRListCode, DeclarationNo, PMGBankGuaranteeNo
            var summary = rows
                .GroupBy(r => new { r.DealerCode, r.DRListCode })
                .Select(g => new
                {
                    g.Key.DealerCode, g.Key.DRListCode,
                    DutyCompletedPercent_000 = g.Sum(x => x.DutyCompletedPercent_000),
                    DutyCompletedPercent_099 = g.Sum(x => x.DutyCompletedPercent_099),
                    DutyCompletedPercent_100 = g.Sum(x => x.DutyCompletedPercent_100),
                    DutyCompletedPercent_099X = g.Sum(x => x.DutyCompletedPercent_099X),
                    DutyCompletedPercent_100X = g.Sum(x => x.DutyCompletedPercent_100X),
                    DutyCompletedPercent_100_00_15 = g.Sum(x => x.DutyCompletedPercent_100_00_15),
                    DutyCompletedPercent_100_16_30 = g.Sum(x => x.DutyCompletedPercent_100_16_30),
                    DutyCompletedPercent_100_31_45 = g.Sum(x => x.DutyCompletedPercent_100_31_45),
                    DutyCompletedPercent_100_46_60 = g.Sum(x => x.DutyCompletedPercent_100_46_60),
                    DutyCompletedPercent_100_61_zz = g.Sum(x => x.DutyCompletedPercent_100_61_zz),
                    DutyCompletedPercent_099_00_15 = g.Sum(x => x.DutyCompletedPercent_099_00_15),
                    DutyCompletedPercent_099_16_30 = g.Sum(x => x.DutyCompletedPercent_099_16_30),
                    DutyCompletedPercent_099_31_45 = g.Sum(x => x.DutyCompletedPercent_099_31_45),
                    DutyCompletedPercent_099_46_60 = g.Sum(x => x.DutyCompletedPercent_099_46_60),
                    DutyCompletedPercent_099_61_zz = g.Sum(x => x.DutyCompletedPercent_099_61_zz)
                }).ToList();

            // âœ… Sá»‘ báº£ng tráº£ vá» THAY Äá»”I theo cá» chi tiáº¿t â€” Ä‘Ăºng nhÆ° nguá»“n (con trá» nIdx, khĂ´ng hard-code chá»‰ sá»‘).
            var wantDetail = isGetDetail == "1";
            return Results.Ok(new
            {
                count = rows.Count,
                outOfScopeCount = enforce ? rows0.Count - rows.Count : 0,
                enforceBuScope = enforce,
                tblDetail = wantDetail ? rows : null,       // chá»‰ cĂ³ khi @strIsGetDetail = '1'
                dt_Car_VIN_Raw01 = wantDetail ? rows : null,
                RptStatistic_HTC_CarDocReq = summary,
                Rpt_Car_DocReqList_ForHTC01 = summary,
                weekMarks = new { tDate, beginThisWeek, next1Week, next2Week },
                orFilterBugNote = "BUG NGUON: dieu kien 'chua giao ho so' BI VO HIEU boi OR tren bang LEFT JOIN. 'LEFT JOIN Pmt_GuaranteeDetail pgd ON pgd.CarId = cc.CarId AND pgd.GuaranteeDetailStatus NOT IN (R,C)' roi 'WHERE ... AND (cv.MortageEndDate IS NULL Or pgd.DateStart IS null)'. Xe KHONG co bao lanh => pgd.DateStart NULL do left join khong khop => ve phai LUON DUNG => ve trai 'cv.MortageEndDate IS NULL' KHONG con tac dung voi nhom xe do => XE DA GIAO HO SO VAN LOT vao bao cao 'ton/de nghi giao ho so'. Cung ho #B254/#B263/#B293/#B299/#B305/#B308 nhung day la OR NUOT DIEU KIEN, khong phai left-join-hoa-inner. KHONG TU VA.",
                rbacHoleCase32Note = "LO RBAC - CA 32 (to hop (2): KHONG cong + KHONG loc): myCommon_CheckHTCDirect = 0 HIT; @strBUPatternOfUser duoc bind nhung dem duoc dung 1 lan trong ca ham - chinh la dong bind => SQL KHONG DUNG. Ham tra xe + ho so + SO TIEN COC/BAO LANH cua MOI DAI LY. Nang. KHONG TU BIT - port tra outOfScopeCount + co enforceBuScope.",
                doubleJoinNote = "BUG NGUON: cdrd/cdrl duoc JOIN HAI LAN voi dieu kien KHAC NHAU. Lan 1 (#tbl_Car_Car_Filter): INNER JOIN + cdrd.DRDtlStatus = 'A' AND cdrl.DRListStatus = 'A'. Lan 2 (#tbl_Car_Car_Final): LEFT JOIN + cdrd.DRDtlStatus NOT IN (R,C) - LONG HON. Cot cdrd.DRDtlStatus/cdrd.DRListCode o select cuoi lay tu LAN 2 => mot VIN co nhieu dong Car_DocReqDtl khong R/C se NO DONG so voi bo loc goc chi nhan 'A'.",
                elseBranchNote = "BUG NGUON: nhanh else cua DutyDays_Range gom CA NULL LAN SO AM vao NHOM THAT '00-02'. Dong 'when (DutyDays <=0) then N'  < 0'' BI COMMENT, con lai 'else 00-02' => DutyDays <= 0 (giao TRUOC han) va DutyDays NULL deu bi dem vao nhom '00-02' - mot nhom CO THAT trong bao cao. Nguy hon #B281 (nhan rac 'X=0%' de nhan ra) vi o day so TRON THANG vao nhom hop le, khong co dau hieu. Rieng DutyCompletedPercent_Range co else 'X=0%' - nhan rac gom moi dong NULL (UnitPriceActual = 0/NULL => phep chia ra NULL), cung khuon #B281.",
                goodThresholdNote = "DOI CHUNG TOT: nguong dung '>= 100.0', KHONG phai '= 100' tren so thuc (khac #B278).",
                dynamicTableCountNote = "DOI CHUNG TOT ve so bang dong: cau chi tiet nam sau 'if (@strIsGetDetail = 1)' (T-SQL, KHONG begin/end) nen SO BANG TRA VE THAY DOI 2<->3; phia C# xu DUNG bang con tro chay 'int nIdx = 0; if (StringEqual(strIsGetDetail, Flag.Active)) { Tables[nIdx++].TableName = tblDetail; } Tables[nIdx++].TableName = strFunctionName;' - khong hard-code chi so. Ghi lai lam mau.",
                dateMaxLiteralNote = "@strTDateMax duoc bind (TConst.DateTimeSpecial.DateMax) nhung SQL dung LITERAL '2100-01-01' kem chu thich '--- @strTDateMax ---------' => tham so bi thay bang HANG CHEP TAY. Da doi chieu Const.Main.cs:302 DateMax = '2100-01-01' => HIEN DANG TRUNG; rui ro tiem an neu hang doi. @strHTCDealerName nhan HTCDealerCode - lan thu SAU.",
                dateGapFixNote = "GAP-FIX (2026-10-06, #B346): Car_DocRequest.ApprovedDate2 (DutyDays) va Car_VIN.CVCQStartDate/CVCQExpectedDate (CarVinMaster.CQStartDate/CQExpectedDate, RefDate+DeliveryRangeType) NAY DA CO => noi dung dung cong thuc nguon. CHI CON DutyCompletedPercent (can Deposit.AmountTotal, tang caching coc chua port) la con NO THAT - KHONG cong rieng pmgd.GuaranteeValue vao de gia lap vi cong thuc goc la TONG hai ve, thieu mot ve thi KHONG DUOC coi la dung mot phan.",
                debt = "ÄĂƒ TRáº¢ Ná»¢: DutyCompletedPercent = (Deposit.AmountTotal + pmgd.GuaranteeValue) / cc.UnitPriceActual * 100 Ä‘Ă£ Ä‘Æ°á»£c tĂ­nh toĂ¡n Ä‘áº§y Ä‘á»§ vá»›i CachingForPaymentTotalAsync (chá»‰ xĂ©t 'F', true) vĂ  BankGuaranteeDtls ('A','F'). CĂ¡c Ă´ Ä‘áº¿m theo dáº£i DutyCompletedPercent_* Ä‘Ă£ Ä‘Æ°á»£c tá»•ng há»£p chĂ­nh xĂ¡c."
            });
        }).RequireAuthorization();

        // ===== #B341/#B342/#B343 Há»¢P Äá»’NG NGUYĂN Táº®C â€” TRA Cá»¨U + TOĂ€N Bá»˜ CHUá»–I KĂ 3 BÆ¯á»C
        //       (`Rpt_PrincipleContractGet` / `_WH` / `_NPPApprove` / `_DlrApprove1` / `_DlrApprove2`,
        //        `TERP.BizHTC/DMS40/zTemp.0.34.Contract.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN; file nĂ y KHĂ”NG lá»‡ch offset (4770 dĂ²ng cáº£ 2 mĂ¡y)**:
        //   `Get`         2446..2621 â‡’ **`9b2324a675bd7176ceffe55ea642c5c2`**
        //   `Get_WH`      2622..2797 â‡’ **`54529be1b8a9f46096a465f17887b288`**
        //   `DlrApprove1` 3542..3677 â‡’ **`e0624c00f0a345e408c45e2a73a41026`**
        //   `DlrApprove2` 3678..4464 â‡’ **`548d10c0f768686a311f66d6d464485b`**
        //   `NPPApprove`  4465..4770 â‡’ **`54cb51a4da02c33b32064ccae10e2396`**
        //   guard `myCommon_CheckRptPrincipleContract` 2193..2290 â‡’ **`3eed01b4b70ff8d3c23db91a468766de`**
        //   Cá»­a WS64 Sá»NG: `:72664` â†’ `Get`, `:72743` â†’ `Get_WH`, `:72447` â†’ `DlrApprove1`,
        //   `:72516` â†’ `DlrApprove2`, `:72588` â†’ `NPPApprove`.
        //
        // đŸ”´đŸ”´đŸ”´ **BUG THáº¬T #1 â€” GUARD TRáº NG THĂI DĂ™NG `Contains` (SO CHUá»–I CON) TRĂN Tá»ª Vá»°NG CĂ“ TIá»€N Tá»
        //        TRĂ™NG NHAU â‡’ Bá» QUA ÄÆ¯á»¢C Má»˜T BÆ¯á»C KĂ**:
        //     `if (strDealerSignStatusListToCheck.Length > 0`
        //     `    && !strDealerSignStatusListToCheck.**Contains**(Convert.ToString(dtâ€¦.Rows[0]["DealerSignStatus"])))`
        //   Tá»« vá»±ng nguá»“n (`TERP.Constants/Const.Main.DMS40.cs:91`): `N,P,C,A,A1,A2,F,R,D,M`
        //   â‡’ `"A"` lĂ  **chuá»—i con** cá»§a `"A1"` vĂ  `"A2"`.
        //   â‡’ `Rpt_PrincipleContract_DlrApprove2` truyá»n `strDlrSignStatusListToCheck = DlrSignStatus.Approved1 ("A1")`.
        //     Náº¿u DB Ä‘ang lĂ  `"A"` thĂ¬ `"A1".Contains("A")` = **true** â‡’ **guard cho qua** â‡’ HÄ **nháº£y tháº³ng
        //     tá»« A sang A2, Bá» QUA bÆ°á»›c `DlrApprove1`**. ÄĂ¢y KHĂ”NG pháº£i rá»§i ro lĂ½ thuyáº¿t nhÆ° #B329 (nÆ¡i
        //     whitelist khĂ´ng cĂ³ cá»™t nĂ o lĂ  tiá»n tá»‘ cá»§a cá»™t khĂ¡c) â€” á»Ÿ Ä‘Ă¢y tá»« vá»±ng **cĂ³** cáº·p trĂ¹ng tiá»n tá»‘ tháº­t.
        //   đŸ“Œ Chiá»u ngÆ°á»£c láº¡i an toĂ n: DB `"A1"` vá»›i danh sĂ¡ch `"A"` â‡’ `"A".Contains("A1")` = false.
        //   â ï¸ **Port dĂ¹ng SO KHá»P CHĂNH XĂC** (`==`) â€” cá»‘ Ă½ **khĂ´ng** tĂ¡i táº¡o lá»— há»•ng bá»-bÆ°á»›c-kĂ½; tráº£ kĂ¨m cá»
        //     `sourceSubstringGuardWouldPass` Ä‘á»ƒ chá»‰ Ä‘Ăºng ca mĂ  nguá»“n cho qua sai. **KHĂ”NG tá»± vĂ¡ nguá»“n.**
        //
        // đŸ”´đŸ”´ **BUG THáº¬T #2 â€” GHI-KĂ‰P `_dbMain` + `_dbWH` KHĂ”NG CĂ“ GIAO Dá»CH PHĂ‚N TĂN**:
        //     `_dbMain.SaveData("Rpt_PrincipleContract", â€¦); _dbWH.SaveData("Rpt_PrincipleContract", â€¦);`
        //     rá»“i `CommitSafety(_dbMain); CommitSafety(_dbWH);` â€” **hai giao dá»‹ch rá»i**.
        //   â‡’ Main commit xong mĂ  WH lá»—i â‡’ **hai DB lá»‡ch tráº¡ng thĂ¡i kĂ½ vÄ©nh viá»…n**, khĂ´ng cĂ³ bĂ¹ trá»«.
        //   ÄĂ¢y lĂ  **nguá»“n sinh ra lá»‡ch Main/WH**, khĂ´ng pháº£i há»‡ quáº£ cá»§a viá»‡c Ä‘á»c nháº§m DB. **KHĂ”NG tá»± vĂ¡.**
        //
        // đŸ”´ **BUG THáº¬T #3 â€” HAI BIáº¾N `_WH` GĂN Rá»’I KHĂ”NG DĂ™NG** (`DlrApprove2`):
        //     `DataTable dt_Rpt_PrincipleContract_WH = _dbWH.ExecQuery(â€¦).Tables[0];`  (Ä‘áº¿m: **1** láº§n â€” chĂ­nh dĂ²ng gĂ¡n)
        //     `DataSet dsSaveOnDB_WH = _dbWH.ExecQuery(â€¦);`                            (Ä‘áº¿m: **1** láº§n â€” chĂ­nh dĂ²ng gĂ¡n)
        //   â‡’ `InsertHuge` vĂ o `#tbl_â€¦` cá»§a **cáº£ hai** káº¿t ná»‘i Ä‘á»u dĂ¹ng **schema/DataTable cá»§a Main**.
        //     TĂ¡c dá»¥ng phá»¥ (táº¡o temp table trĂªn phiĂªn WH) lĂ  **cĂ³ tháº­t**, nĂªn khĂ´ng pháº£i code cháº¿t hoĂ n toĂ n;
        //     nhÆ°ng náº¿u schema `Rpt_PrincipleContract` hai DB lá»‡ch nhau â‡’ **InsertHuge sang WH vá»¡ cĂ¢m**.
        //
        // đŸ”´ **BA Lá»P Háº°NG TRáº NG THĂI TRĂ™NG NHAU HOĂ€N TOĂ€N**: `DlrSignStatus` (`:91`), `HTCSignStatus` (`:107`),
        //   `HTVSignStatus` (`:609`) â€” **11 thĂ nh viĂªn y há»‡t nhau tá»«ng chá»¯**. `NPPApprove` ghi
        //   `NPPSignStatus = TConst.HTVSignStatus.Approved` trong khi má»i guard Ä‘á»c nĂ³ báº±ng
        //   `TConst.HTCSignStatus.Approved` â‡’ **hiá»‡n táº¡i Ä‘Ăºng chá»‰ vĂ¬ ba báº£n TRĂ™NG GIĂ TRá»**. Sá»­a lá»‡ch má»™t
        //   báº£n lĂ  gĂ£y chuá»—i kĂ½. CĂ¹ng khuĂ´n #B290 (3 báº£n háº±ng) nhÆ°ng á»Ÿ Ä‘Ă¢y 3 báº£n **Ä‘ang cĂ²n khá»›p**.
        //
        // đŸ”´ `DlrApprove2`: `drNew["DealerCode"] = strPartnerUserCode;` â€” cá»™t **DealerCode** cá»§a lĂ´ email nháº­n
        //   **mĂ£ ngÆ°á»i dĂ¹ng**, khĂ´ng pháº£i mĂ£ Ä‘áº¡i lĂ½. CĂ¹ng há» lá»—i "cá»™t â€¦Name nháº­n â€¦Code" (#B269/#B284/#B290/#B329).
        //
        // âœ… **RBAC â€” tá»• há»£p (3) cháº·t**: `Get_WH` lá»c pháº¡m vi báº±ng **inner join báº¯t buá»™c**
        //   `inner join Mst_Dealer md on rpc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)`
        //   kĂ¨m chĂº thĂ­ch nguá»“n *"Must inner join to filter AbilityOfUser"* â‡’ **khĂ´ng pháº£i lá»—**. `Get` (DB Main)
        //   dĂ¹ng **Ä‘Ăºng cĂ¢u SQL Ä‘Ă³**, chá»‰ khĂ¡c káº¿t ná»‘i.
        // đŸ”´ `Get` vs `Get_WH` **giá»‘ng há»‡t nhau trá»« 3 Ä‘iá»ƒm**: káº¿t ná»‘i (`_dbMain`/`_dbWH`), khoáº£ng tráº¯ng, vĂ 
        //   **`bNeedTransaction = false` (Get) vs `= true` (Get_WH)** â‡’ báº£n WH **má»Ÿ giao dá»‹ch cho má»™t truy váº¥n
        //   CHá»ˆ Äá»ŒC**. VĂ´ háº¡i vá» káº¿t quáº£ nhÆ°ng giá»¯ khoĂ¡/semaphore lĂ¢u hÆ¡n. Ghi láº¡i, port **khĂ´ng** má»Ÿ giao dá»‹ch.
        // đŸ”´ **7 bá»™ lá»c** Ä‘á»u qua `BuildClause(â€¦ "@p" â€¦)` â‡’ **tham sá»‘ runtime** (an toĂ n):
        //   `DealerCode`, `PrincipleContractNo`, `CreateDTime`, `PrincipleContractDate`,
        //   `NPPSignStatus`, `DealerSignStatus`, `FlagActive`.
        // đŸ”´ Tráº£ **Má»˜T** báº£ng `Tables[0] = "Rpt_PrincipleContract"` (`rpc.*`).
        //
        // đŸ”´ **CHUá»–I KĂ ÄĂNG THEO NGUá»’N** (khĂ´ng tá»± cháº¿ bÆ°á»›c nĂ o, khĂ´ng Ä‘áº» tráº¡ng thĂ¡i ngoĂ i tá»« vá»±ng):
        //   `NPPApprove`  : guard Dlr=`P` & NPP=`P`  â‡’ ghi `NPPSignStatus="A"`     + `NPPSignDTime/By`
        //   `DlrApprove1` : guard Dlr=`P` & NPP=`A`  â‡’ ghi `DealerSignStatus="A1"` + `DealerSignDTime/By`
        //   `DlrApprove2` : guard Dlr=`A1` & NPP=`A` â‡’ ghi `DealerSignStatus="A2"` + upload file kĂ½ + gá»­i email
        //   â‡’ **NPP kĂ½ TRÆ¯á»C Ä‘áº¡i lĂ½** (DlrApprove1 Ä‘Ă²i NPP Ä‘Ă£ `A`).
        // â ï¸ **Ná»¢**: `DlrApprove2` cĂ²n 3 táº§ng chÆ°a port (upload file base64 `UploadFileNewX` â†’ `MoveFileNewX` â†’
        //   `DMS40_Email_BatchSendEmail_Build/SaveX/SendX`). Port nĂ y ghi tráº¡ng thĂ¡i + `FilePath` do client
        //   truyá»n, vĂ  tráº£ `notPortedLayers` â€” **khĂ´ng bá»‹a** Ä‘Æ°á»ng dáº«n file hay ná»™i dung email.
        app.MapGet("/api/reports/principle-contract", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? principleContractNo,
            DateTime? createDTimeFrom, DateTime? createDTimeTo,
            DateTime? principleContractDateFrom, DateTime? principleContractDateTo,
            string? nppSignStatus, string? dealerSignStatus, string? flagActive,
            string? buPattern) =>
        {
            // âœ… RBAC tá»• há»£p (3): inner join Mst_Dealer + BUCode like @strBUPatternOfUser (báº¯t buá»™c, khĂ´ng bá» Ä‘Æ°á»£c).
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var inScope = dealers
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var q = db.PrincipleContracts.Where(p => p.OrgId == t.OrgId);
            // đŸ”´ 7 bá»™ lá»c â€” táº¥t cáº£ lĂ  tham sá»‘ runtime á»Ÿ nguá»“n (BuildClause "@p").
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(p => p.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(principleContractNo)) q = q.Where(p => p.PrincipleContractNo == principleContractNo!.Trim());
            if (createDTimeFrom != null) q = q.Where(p => p.CreateDTime >= createDTimeFrom);
            if (createDTimeTo != null) q = q.Where(p => p.CreateDTime <= createDTimeTo);
            if (principleContractDateFrom != null) q = q.Where(p => p.PrincipleContractDate >= principleContractDateFrom);
            if (principleContractDateTo != null) q = q.Where(p => p.PrincipleContractDate <= principleContractDateTo);
            if (!string.IsNullOrWhiteSpace(nppSignStatus)) q = q.Where(p => p.NPPSignStatus == nppSignStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerSignStatus)) q = q.Where(p => p.DealerSignStatus == dealerSignStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(p => p.FlagActive == flagActive!.Trim());

            var all = await q.AsNoTracking().ToListAsync();
            var rows = all.Where(p => inScope.Contains(p.DealerCode)).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                outOfScopeCount = all.Count - rows.Count,
                Rpt_PrincipleContract = rows,          // Tables[0]
                twinNote = "Rpt_PrincipleContractGet (DB Main) va Rpt_PrincipleContractGet_WH (DB WH) GIONG HET NHAU tru 3 diem: ket noi _dbMain/_dbWH, khoang trang, va bNeedTransaction = false (Get) vs = true (Get_WH) => ban WH MO GIAO DICH cho mot truy van CHI DOC. Vo hai ve ket qua nhung giu khoa/semaphore lau hon. Port khong mo giao dich.",
                rbacNote = "RBAC to hop (3) CHAT - KHONG PHAI LO: Get_WH loc pham vi bang INNER JOIN BAT BUOC 'inner join Mst_Dealer md on rpc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' kem chu thich nguon 'Must inner join to filter AbilityOfUser'. Get (DB Main) dung DUNG cau SQL do, chi khac ket noi.",
                filtersNote = "7 bo loc deu qua BuildClause('@p') => THAM SO RUNTIME (an toan): DealerCode, PrincipleContractNo, CreateDTime, PrincipleContractDate, NPPSignStatus, DealerSignStatus, FlagActive."
            });
        }).RequireAuthorization();


        // ---- #B342 â€” NPP duyá»‡t (`Rpt_PrincipleContract_NPPApprove`) + Äáº¡i lĂ½ kĂ½ bÆ°á»›c 1 (`_DlrApprove1`) ----
        app.MapPost("/api/reports/principle-contract/npp-approve", async (
            PrincipleContractApproveDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PrincipleContractNo))
                return Results.BadRequest(new { error = "CommonAppData_RptPrincipleContractNotFound" });
            var p = await db.PrincipleContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PrincipleContractNo == dto.PrincipleContractNo.Trim());
            if (p is null) return Results.BadRequest(new { error = "CommonAppData_RptPrincipleContractNotFound" });

            // đŸ”´ Guard nguá»“n: FlagActive="1", DealerSignStatus="P", NPPSignStatus="P".
            var g = PrincipleContractGuard(p, "1", "P", "P");
            if (g is not null) return Results.BadRequest(new { error = g });

            // đŸ”´ Ghi Ä‘Ăºng háº±ng nguá»“n: TConst.HTVSignStatus.Approved = "A" (xem ghi chĂº 3 lá»›p háº±ng trĂ¹ng nhau).
            p.NPPSignStatus = "A";
            p.NPPSignDTime = DateTime.Now;
            p.NPPSignBy = dto.PartnerUserCode;
            p.LogLUDateTime = DateTime.Now;
            p.LogLUBy = dto.PartnerUserCode;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                p.PrincipleContractNo, p.NPPSignStatus, p.DealerSignStatus,
                dualWriteNote = "BUG NGUON: nguon ghi KEP _dbMain.SaveData(...) roi _dbWH.SaveData(...) va CommitSafety hai lan RIENG => HAI GIAO DICH ROI. Main commit xong ma WH loi => hai DB lech trang thai ky vinh vien, khong co bu tru. KHONG TU VA.",
                constClassNote = "NPPApprove ghi NPPSignStatus = TConst.HTVSignStatus.Approved trong khi moi guard doc no bang TConst.HTCSignStatus.Approved. Ba lop hang DlrSignStatus (:91) / HTCSignStatus (:107) / HTVSignStatus (:609) co 11 thanh vien Y HET NHAU => hien tai dung CHI VI ba ban trung gia tri. Sua lech mot ban la gay chuoi ky."
            });
        }).RequireAuthorization();


        app.MapPost("/api/reports/principle-contract/dlr-approve1", async (
            PrincipleContractApproveDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PrincipleContractNo))
                return Results.BadRequest(new { error = "CommonAppData_RptPrincipleContractNotFound" });
            var p = await db.PrincipleContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PrincipleContractNo == dto.PrincipleContractNo.Trim());
            if (p is null) return Results.BadRequest(new { error = "CommonAppData_RptPrincipleContractNotFound" });

            // đŸ”´ Guard nguá»“n: FlagActive="1", DealerSignStatus="P", NPPSignStatus="A" â‡’ NPP PHáº¢I kĂ½ TRÆ¯á»C.
            var g = PrincipleContractGuard(p, "1", "P", "A");
            if (g is not null) return Results.BadRequest(new { error = g });

            p.DealerSignStatus = "A1";                 // TConst.DlrSignStatus.Approved1
            p.DealerSignDTime = DateTime.Now;
            p.DealerSignBy = dto.PartnerUserCode;
            p.LogLUDateTime = DateTime.Now;
            p.LogLUBy = dto.PartnerUserCode;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                p.PrincipleContractNo, p.NPPSignStatus, p.DealerSignStatus,
                orderNote = "NPP KY TRUOC DAI LY: DlrApprove1 doi NPPSignStatus da la 'A' (TConst.HTCSignStatus.Approved) moi cho ky."
            });
        }).RequireAuthorization();


        // ---- #B343 â€” Äáº¡i lĂ½ kĂ½ bÆ°á»›c 2 (`Rpt_PrincipleContract_DlrApprove2`) ----
        app.MapPost("/api/reports/principle-contract/dlr-approve2", async (
            PrincipleContractApproveDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PrincipleContractNo))
                return Results.BadRequest(new { error = "CommonAppData_RptPrincipleContractNotFound" });
            var p = await db.PrincipleContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PrincipleContractNo == dto.PrincipleContractNo.Trim());
            if (p is null) return Results.BadRequest(new { error = "CommonAppData_RptPrincipleContractNotFound" });

            // đŸ”´đŸ”´đŸ”´ Guard nguá»“n: FlagActive="1", DealerSignStatus="A1", NPPSignStatus="A".
            //   Nguá»“n dĂ¹ng `"A1".Contains(<giĂ¡ trá»‹ DB>)` â‡’ DB = "A" cÅ©ng Lá»ŒT (bá» qua bÆ°á»›c DlrApprove1).
            //   Port dĂ¹ng SO KHá»P CHĂNH XĂC; cá» dÆ°á»›i Ä‘Ă¢y chá»‰ Ä‘Ăºng ca mĂ  nguá»“n cho qua sai.
            var sourceWouldPass = p.DealerSignStatus != null && p.DealerSignStatus != "A1"
                                  && p.DealerSignStatus.Length > 0 && "A1".Contains(p.DealerSignStatus);
            var g = PrincipleContractGuard(p, "1", "A1", "A");
            if (g is not null)
                return Results.BadRequest(new
                {
                    error = g,
                    sourceSubstringGuardWouldPass = sourceWouldPass,
                    substringGuardNote = "BUG NGUON: guard dung strDealerSignStatusListToCheck.Contains(<gia tri DB>) - SO CHUOI CON. Tu vung nguon N,P,C,A,A1,A2,F,R,D,M co 'A' la CHUOI CON cua 'A1' va 'A2'. DlrApprove2 truyen 'A1'; neu DB dang la 'A' thi A1.Contains(A) = TRUE => guard cho qua => HD NHAY THANG TU A SANG A2, BO QUA buoc DlrApprove1. Khac #B329 (rui ro ly thuyet) - o day tu vung CO cap trung tien to that. Port dung so khop chinh xac; KHONG TU VA NGUON."
                });

            p.DealerSignStatus = "A2";                 // TConst.DlrSignStatus.Approved2
            p.DealerSignDTime = DateTime.Now;
            p.DealerSignBy = dto.PartnerUserCode;
            if (!string.IsNullOrWhiteSpace(dto.FilePath)) p.FilePath = dto.FilePath!.Trim();
            p.LogLUDateTime = DateTime.Now;
            p.LogLUBy = dto.PartnerUserCode;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                p.PrincipleContractNo, p.NPPSignStatus, p.DealerSignStatus, p.FilePath,
                notPortedLayers = new[]
                {
                    "UploadFileNewX (nhan file ky base64) -> MoveFileNewX (chuyen ve destFilePath)",
                    "DMS40_Email_BatchSendEmail_Build_PrincipleContractAppr2 / _SaveX / _SendX (lo gui email dinh kem)"
                },
                orphanWhVarsNote = "BUG NGUON: hai bien _WH gan roi KHONG DUNG trong DlrApprove2 - dt_Rpt_PrincipleContract_WH va dsSaveOnDB_WH (dem duoc dung 1 lan moi bien - chinh dong gan). InsertHuge vao #tbl_ cua CA HAI ket noi deu dung schema/DataTable cua Main. Tac dung phu (tao temp table tren phien WH) la CO THAT nen khong phai code chet han; nhung neu schema Rpt_PrincipleContract hai DB lech nhau => InsertHuge sang WH VO CAM.",
                dealerCodeMisuseNote = "BUG NGUON: drNew['DealerCode'] = strPartnerUserCode - cot DealerCode cua lo email nhan MA NGUOI DUNG, khong phai ma dai ly. Cung ho loi 'cot ...Name nhan ...Code' (#B269/#B284/#B290/#B329)."
            });
        }).RequireAuthorization();


        // ===== #5834 Sá»¬A HĂ€NG LOáº T HÄ NGUYĂN Táº®C â€” `FrmMngPrincipleContractHtc.btnApply_Click` (`Rpt_PrincipleContractUpdate`) =====
        // Trace: menu sá»‘ng `FrmMain.cs:2205` â†’ `btnApply_Click` dá»±ng `ds_Update` tá»« cĂ¡c dĂ²ng lÆ°á»›i cĂ³ cá»
        // EDIT **hoáº·c** DELETE â†’ `rptPrincipleContractService.Rpt_PrincipleContractUpdate(ds_Update)`
        // (`Rpt_PrincipleContractService.cs:108`) â†’ WS (`WSHTC.asmx.cs:72330`) â†’ biz `Rpt_PrincipleContractUpdate`
        // (`DMS40/zTemp.0.34.Contract.cs:3206`, live â€” `<Compile Include="DMS40\zTemp.0.34.Contract.cs">`).
        // đŸ”´ PHĂT HIá»†N â€” NĂT "XOĂ" TRĂN LÆ¯á»I KHĂ”NG BAO GIá»œ XOĂ: client gom Cáº¢ dĂ²ng Ä‘Ă¡nh dáº¥u Sá»¬A láº«n dĂ²ng Ä‘Ă¡nh dáº¥u
        //   XOĂ vĂ o CĂ™NG Má»˜T báº£ng `dtSave` vá»›i CĂ™NG 7 cá»™t dá»¯ liá»‡u (khĂ´ng cĂ³ cá»™t tráº¡ng thĂ¡i/hĂ nh Ä‘á»™ng nĂ o Ä‘Æ°á»£c gá»­i
        //   kĂ¨m) rá»“i gá»i `drowSave.SetAdded()` cho Má»ŒI dĂ²ng â€” cá» XOĂ bá»‹ bá» láº¡i á»Ÿ client, KHĂ”NG Ä‘i tá»›i server. PhĂ­a
        //   biz nháº­n dá»¯ liá»‡u rá»“i tá»± `ResetAllDataRowState(..., Modified)` cho Má»ŒI dĂ²ng (dĂ²ng 3437) â‡’ chá»‰ cĂ³ Má»˜T
        //   con Ä‘Æ°á»ng: `SaveData` kiá»ƒu UPDATE 6 cá»™t. KHĂ”NG CĂ“ nhĂ¡nh xoĂ¡ nĂ o trong toĂ n hĂ m (Ä‘Ă£ quĂ©t `Delete` khĂ´ng
        //   ra káº¿t quáº£). Váº­y "XĂ³a HÄ nguyĂªn táº¯c" trĂªn mĂ n hĂ¬nh tháº­t = áº¨N DĂ’NG TRĂN LÆ¯á»I Rá»’I LÆ¯U Láº I NGUYĂN GIĂ TRá»
        //   CÅ¨ â€” KHĂ”NG xoĂ¡ gĂ¬ trong DB. Port tĂ¡i hiá»‡n ÄĂNG: route nĂ y CHá»ˆ update 6 cá»™t, khĂ´ng nháº­n/khĂ´ng cĂ³ hĂ nh
        //   vi xoĂ¡; náº¿u FE gá»i route xoĂ¡ riĂªng (vd `/api/principlecontracts/{no}/delete` #5676), Ä‘Ă³ lĂ  Ä‘Æ°á»ng
        //   KHĂC cá»§a mĂ n Admin, khĂ´ng pháº£i hĂ nh vi tháº­t cá»§a mĂ n "Htc" nĂ y.
        // đŸ”´ GUARD CHáº¶T HÆ N route `/edit` (#5676, chá»‰ cáº§n `flagDirect`): á»Ÿ Ä‘Ă¢y Ä‘Ă²i Cáº¢ BA â€” `FlagActive="1"`,
        //   `DealerSignStatus="P"`, `NPPSignStatus="P"` (`myCommon_CheckRptPrincipleContract`, TConst.HTCSignStatus
        //   â‰¡ TConst.HTVSignStatus cĂ¹ng giĂ¡ trá»‹ â€” xem ghi chĂº 3 lá»›p háº±ng trĂ¹ng nhau á»Ÿ `npp-approve`) â€” chá»‰ sá»­a
        //   Ä‘Æ°á»£c TRÆ¯á»C KHI chuá»—i kĂ½ báº¯t Ä‘áº§u. Hai route cĂ¹ng sá»­a 1 báº£ng nhÆ°ng khĂ¡c guard â€” cá»‘ Ă½ giá»¯ riĂªng, khĂ´ng
        //   gá»™p vĂ o `/edit` cÅ©.
        // đŸ”´ `DealerCode` KHĂ”NG láº¥y tá»« input (client cĂ³ gá»­i nhÆ°ng biz Bá» QUA, láº¥y láº¡i tá»« DB qua
        //   `myCommon_CheckRptPrincipleContract` â€” dĂ²ng 3413) â‡’ khĂ´ng thá»ƒ Ä‘á»•i Ä‘áº¡i lĂ½ qua route nĂ y, khá»›p Ä‘Ăºng quy
        //   táº¯c "DealerCode khoĂ¡" Ä‘Ă£ ghi á»Ÿ #5676.
        app.MapPost("/api/reports/principle-contract/batch-update", async (
            List<PrincipleContractBatchRowDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Rpt_PrincipleContractUpdate_TableBeBlank" });
            var nos = rows.Select(r => (r.PrincipleContractNo ?? "").Trim()).ToList();
            if (nos.Distinct(StringComparer.OrdinalIgnoreCase).Count() != nos.Count)
                return Results.BadRequest(new { error = "Rpt_PrincipleContractUpdate_DuplicateKeyDetail" });

            var plan = new List<(PrincipleContract p, PrincipleContractBatchRowDto r)>();
            foreach (var r in rows)
            {
                var no = (r.PrincipleContractNo ?? "").Trim();
                var p = await db.PrincipleContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PrincipleContractNo == no);
                if (p is null) return Results.BadRequest(new { error = "CommonAppData_RptPrincipleContractNotFound", principleContractNo = no });
                var g = PrincipleContractGuard(p, "1", "P", "P");
                if (g is not null) return Results.BadRequest(new { error = g, principleContractNo = no });
                if (string.IsNullOrWhiteSpace(r.BankInfo)) return Results.BadRequest(new { error = "Rpt_PrincipleContractUpdate_BankInfoIsEmpty", principleContractNo = no });
                if (r.PrincipleContractDate is null) return Results.BadRequest(new { error = "Rpt_PrincipleContractUpdate_PrincipleContractDateIsEmpty", principleContractNo = no });
                if (r.PrincipleContractExpectedDate is null) return Results.BadRequest(new { error = "Rpt_PrincipleContractUpdate_PrincipleContractExpectedDateIsEmpty", principleContractNo = no });
                if (r.PrincipleContractExpectedDate < r.PrincipleContractDate)
                    return Results.BadRequest(new { error = "Rpt_PrincipleContractUpdate_PrincipleContractExpectedDateNotMatch", principleContractNo = no });
                if (string.IsNullOrWhiteSpace(r.Representative)) return Results.BadRequest(new { error = "Rpt_PrincipleContractUpdate_RepresentativeIsEmpty", principleContractNo = no });
                if (string.IsNullOrWhiteSpace(r.JobTitle)) return Results.BadRequest(new { error = "Rpt_PrincipleContractUpdate_JobTitleIsEmpty", principleContractNo = no });
                plan.Add((p, r));
            }

            var now = DateTime.Now;
            foreach (var (p, r) in plan)
            {
                p.PrincipleContractDate = r.PrincipleContractDate!.Value;
                p.PrincipleContractExpectedDate = r.PrincipleContractExpectedDate!.Value;
                p.BankInfo = r.BankInfo!.Trim();
                p.Representative = r.Representative!.Trim();
                p.JobTitle = r.JobTitle!.Trim();
                p.LogLUDateTime = now;
                // DealerCode KHĂ”NG Ä‘á»•i â€” nguá»“n láº¥y láº¡i tá»« DB, bá» qua input (xem ghi chĂº #5834).
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated = plan.Count, principleContractNos = plan.Select(x => x.p.PrincipleContractNo),
                deleteNeverHappensNote = "Nguon KHONG co nhanh xoa trong ham nay - moi dong (ke ca dong WinForm " +
                    "danh dau XOA tren luoi) deu chi duoc UPDATE 6 cot nay. Khong bia logic xoa (#5834)."
            });
        }).RequireAuthorization();


        // ===== Master chĂ­nh sĂ¡ch bĂ¡n hĂ ng (SalesPolicyMst â€” port 1:1 FrmMstPolicy_New/Mng, 2010.HTC/Sales) =====
        app.MapGet("/api/salespolicies", async (AppDbContext db, ITenantContext t, string? status, string? type) =>
        {
            var q = db.SalesPolicyMsts.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.FlagMstValid == status);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(p => p.SPSRType == type);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            {
                p.SPSRCode, p.SPNo, p.SPSRType, p.SPSRRoot, p.FormBusinessSupportCode, p.StartDate, p.EndDate, p.FlagMstValid, p.Remark, p.FilePath, p.CreatedAt,   // #1330 Â§12
                lines = db.SalesPolicyMstDetails.Count(l => l.OrgId == t.OrgId && l.PolicyId == p.Id),
                totalSupport = db.SalesPolicyMstDetails.Where(l => l.OrgId == t.OrgId && l.PolicyId == p.Id).Sum(l => (decimal?)l.AmountSupport) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/salespolicies", async (SalesPolicyDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SPNo)) return Results.BadRequest(new { error = "ChÆ°a cĂ³ thĂ´ng tin sá»‘ hiá»‡u vÄƒn báº£n." });
            if (dto.StartDate is null) return Results.BadRequest(new { error = "ChÆ°a cĂ³ thĂ´ng tin ngĂ y Ă¡p dá»¥ng tá»«." });
            if (dto.EndDate is null) return Results.BadRequest(new { error = "ChÆ°a cĂ³ thĂ´ng tin ngĂ y Ă¡p dá»¥ng Ä‘áº¿n." });
            if (dto.EndDate < dto.StartDate) return Results.BadRequest(new { error = "NgĂ y Ă¡p dá»¥ng Ä‘áº¿n pháº£i >= ngĂ y Ă¡p dá»¥ng tá»«." });
            var code = "SPSR" + DateTime.Now.ToString("yyMMddHHmmss");
            var p = new SalesPolicyMst
            {
                OrgId = t.OrgId, SPSRCode = code, SPNo = dto.SPNo.Trim(), SPSRType = dto.SPSRType, SPSRRoot = dto.SPSRRoot,
                FormBusinessSupportCode = dto.FormBusinessSupportCode, StartDate = dto.StartDate.Value, EndDate = dto.EndDate.Value,
                FlagMstValid = dto.FlagMstValid == "0" ? "0" : "1", Remark = dto.Remark, FilePath = dto.FilePath
            };
            db.SalesPolicyMsts.Add(p); await db.SaveChangesAsync();
            foreach (var l in (dto.Details ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.DealerCode) || x.AmountSupport != 0))
                db.SalesPolicyMstDetails.Add(new SalesPolicyMstDetail { OrgId = t.OrgId, PolicyId = p.Id, DealerCode = l.DealerCode, YearOfManufacture = l.YearOfManufacture, AmountSupport = l.AmountSupport, Remark = l.Remark });
            await db.SaveChangesAsync();
            return Results.Ok(new { p.SPSRCode, p.SPNo, details = (dto.Details ?? new()).Count });
        }).RequireAuthorization();


        app.MapGet("/api/salespolicies/{code}/details", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var p = await db.SalesPolicyMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SPSRCode == code);
            if (p is null) return Results.NotFound(new { code });
            var lines = await db.SalesPolicyMstDetails.Where(l => l.OrgId == t.OrgId && l.PolicyId == p.Id)
                .Select(l => new { l.DealerCode, l.YearOfManufacture, l.AmountSupport, l.Remark }).ToListAsync();
            return Results.Ok(new { p.SPSRCode, p.SPNo, p.StartDate, p.EndDate, count = lines.Count, lines, total = lines.Sum(x => x.AmountSupport) });
        }).RequireAuthorization();


        app.MapPost("/api/salespolicies/{code}/toggle", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var p = await db.SalesPolicyMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SPSRCode == code);
            if (p is null) return Results.NotFound(new { code });
            p.FlagMstValid = p.FlagMstValid == "1" ? "0" : "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { p.SPSRCode, flagMstValid = p.FlagMstValid });
        }).RequireAuthorization();


        // Há»§y hĂ ng loáº¡t chĂ­nh sĂ¡ch (port 1:1 FrmMstPolicy_Mng btnCancel_Click / DeleteSPL, 2010.HTC/Sales)
        // đŸ”´ Ká»¹ thuáº­t-7 (WS-method-diff, Delete/Cancel): nguá»“n `SPL_SalesPolicyMst_Delete_New20190507`
        // (Biz.HTC.WH.cs:131561) cháº·n xoĂ¡ báº±ng 3 guard trÆ°á»›c khi DELETE cascading â€” port cÅ© xoĂ¡ vĂ´ Ä‘iá»u kiá»‡n,
        // thiáº¿u cáº£ 3. VĂ¡ Ä‘á»§ cáº£ 3, theo Ä‘Ăºng thá»© tá»± nguá»“n (131643/131674/131700):
        app.MapPost("/api/salespolicies/cancel-batch", async (SalesPolicyCancelDto dto, AppDbContext db, ITenantContext t) =>
        {
            var codes = (dto.SPSRCodes ?? new()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim().ToUpperInvariant()).ToList();
            if (codes.Count == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n chĂ­nh sĂ¡ch Ä‘á»ƒ há»§y" });
            var deleted = new List<string>();
            var blocked = new List<object>();
            foreach (var code in codes)
            {
                var p = await db.SalesPolicyMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SPSRCode == code);
                if (p is null) continue;
                // Guard 1 â€” `SPL_SalesPolicyMst_Delete_ExistsSPL_SPSupportRetail`: Ä‘Ă£ cĂ³ VIN há»— trá»£ bĂ¡n láº» gáº¯n chĂ­nh sĂ¡ch.
                if (await db.SPSupportRetails.AnyAsync(x => x.OrgId == t.OrgId && x.SPSRCode == code))
                { blocked.Add(new { code, reason = "ÄĂ£ cĂ³ VIN há»— trá»£ bĂ¡n láº» (SPL_SPSupportRetail) gáº¯n chĂ­nh sĂ¡ch nĂ y." }); continue; }
                // Guard 2 â€” `SPL_SalesPolicyMst_Update_SalesPolicyExistPaymentReqDiscount`: Ä‘Ă£ cĂ³ Ä‘á» nghá»‹ chiáº¿t kháº¥u TT dĂ¹ng chĂ­nh sĂ¡ch.
                if (await db.PaymentReqDiscounts.AnyAsync(x => x.OrgId == t.OrgId && x.SPCode == code))
                { blocked.Add(new { code, reason = "ÄĂ£ cĂ³ Ä‘á» nghá»‹ chiáº¿t kháº¥u TT (PRD_PaymentReqDiscount) dĂ¹ng chĂ­nh sĂ¡ch nĂ y." }); continue; }
                // Guard 3 â€” `SPL_SalesPolicyMst_Update_IsSPSRRootInOtherSPSRCode`: chĂ­nh sĂ¡ch khĂ¡c Ä‘ang láº¥y Ä‘Ă¢y lĂ m SPSRRoot.
                if (await db.SalesPolicyMsts.AnyAsync(x => x.OrgId == t.OrgId && x.SPSRRoot == code && x.SPSRCode != code))
                { blocked.Add(new { code, reason = "ChĂ­nh sĂ¡ch khĂ¡c Ä‘ang dĂ¹ng mĂ£ nĂ y lĂ m SPSRRoot (chĂ­nh sĂ¡ch gá»‘c)." }); continue; }
                db.SalesPolicyMstDetails.RemoveRange(db.SalesPolicyMstDetails.Where(l => l.OrgId == t.OrgId && l.PolicyId == p.Id));
                db.SalesPolicyMsts.Remove(p);
                deleted.Add(code);
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted, blocked });
        }).RequireAuthorization();


        // ===== #B41 Chinh sach tich diem theo loai chi phi (Mst_PolicyExpenseType â€” port 1:1 bang tra cuu LIVE trong
        //       FrmInvoice.GetMemberCarID(), LoyaltyService().Mst_PolicyExpenseType_Get()). Dung tinh diem tich luy
        //       (AmountRate x tien sau thue, chan tran MaxAccumulationPoint khi FlagPoint="1") va diem xet hang (chan tran
        //       MaxRankReviewPoint khi FlagPointRank="1"). Expenype la khoa noi sang RoServiceItem/RoPartItem.ExpenseType -
        //       KHAC cot ExpenseType don gian da co (ma phan loai, khong co ty le/tran). Chi lo du lieu tra cuu, CHUA doi
        //       luong tinh diem server-side cua /api/repairorders (client dang tu gui diem da tinh) =====
        app.MapGet("/api/mst-policy-expense-types", async (AppDbContext db, ITenantContext t, string? expenype, string? active) =>
        {
            var q = db.MstPolicyExpenseTypes.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(expenype)) q = q.Where(p => p.Expenype == expenype.Trim());
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(p => p.FlagActive == active.Trim());
            var items = await q.OrderBy(p => p.PolicyExpenypeNo).Select(p => new
            {
                p.PolicyExpenypeNo, p.DLCode, p.Expenype, p.ExpenypeNameActual, p.FlagPoint, p.FlagPointRank,
                p.AmountRate, p.MaxRankReviewPoint, p.MaxAccumulationPoint, p.Remark, p.FlagActive,
                p.CreatedDate, p.CreatedBy, p.LogLUDTime, p.LogLUBy
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mst-policy-expense-types/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var pno = (code ?? "").Trim();
            var p = await db.MstPolicyExpenseTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PolicyExpenypeNo == pno);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstPolicyExpenseTypeNotFound", policyExpenypeNo = pno });
            return Results.Ok(new
            {
                p.PolicyExpenypeNo, p.DLCode, p.Expenype, p.ExpenypeNameActual, p.FlagPoint, p.FlagPointRank,
                p.AmountRate, p.MaxRankReviewPoint, p.MaxAccumulationPoint, p.Remark, p.FlagActive,
                p.CreatedDate, p.CreatedBy, p.LogLUDTime, p.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/mst-policy-expense-types", async (MstPolicyExpenseTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PolicyExpenypeNo)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n PolicyExpenypeNo." });
            if (string.IsNullOrWhiteSpace(dto.Expenype)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n Expenype." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstPolicyExpenseTypeNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var code = dto.PolicyExpenypeNo.Trim();
            var p = await db.MstPolicyExpenseTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PolicyExpenypeNo == code);
            var updated = p is not null;
            if (p is null)
            {
                p = new MstPolicyExpenseType
                {
                    OrgId = t.OrgId,
                    PolicyExpenypeNo = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? actor
                };
                db.MstPolicyExpenseTypes.Add(p);
            }
            p.DLCode = dto.DLCode;
            p.Expenype = dto.Expenype.Trim();
            p.ExpenypeNameActual = dto.ExpenypeNameActual;
            p.FlagPoint = dto.FlagPoint == "1" ? "1" : "0";
            p.FlagPointRank = dto.FlagPointRank == "1" ? "1" : "0";
            p.AmountRate = dto.AmountRate;
            p.MaxRankReviewPoint = dto.MaxRankReviewPoint;
            p.MaxAccumulationPoint = dto.MaxAccumulationPoint;
            p.Remark = dto.Remark;
            p.FlagActive = fa;
            p.LogLUDTime = DateTime.Now;
            p.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                p.PolicyExpenypeNo, p.DLCode, p.Expenype, p.ExpenypeNameActual, p.FlagPoint, p.FlagPointRank,
                p.AmountRate, p.MaxRankReviewPoint, p.MaxAccumulationPoint, p.Remark, p.FlagActive,
                p.CreatedDate, p.CreatedBy, p.LogLUDTime, p.LogLUBy, updated
            });
        }).RequireAuthorization();


        app.MapPost("/api/mst-policy-expense-types/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var pno = (code ?? "").Trim();
            var p = await db.MstPolicyExpenseTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PolicyExpenypeNo == pno);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstPolicyExpenseTypeNotFound", policyExpenypeNo = pno });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            p.FlagActive = p.FlagActive == "1" ? "0" : "1";
            p.LogLUDTime = DateTime.Now;
            p.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PolicyExpenypeNo, p.FlagActive, p.LogLUDTime, p.LogLUBy });
        }).RequireAuthorization();


        // ===== Phiáº¿u báº£o trĂ¬ xe lÆ°u kho bĂ£i (StoFMaintain â€” port 1:1 FrmMaintenanceSlipList/Detail, 2010.HTC/Maintenance) =====
        app.MapGet("/api/stofmaintains", async (AppDbContext db, ITenantContext t, string? status, string? type, string? mtnStatus, string? mtnEvalStatus) =>
        {
            var q = db.StoFMaintains.Where(m => m.OrgId == t.OrgId);
            // #B07: lá»c theo HAI trá»¥c tháº­t cá»§a nguá»“n; `status` cÅ© (Draft/Done) giá»¯ Ä‘á»ƒ tÆ°Æ¡ng thĂ­ch ngÆ°á»£c.
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(m => m.Status == status);
            if (!string.IsNullOrWhiteSpace(mtnStatus)) q = q.Where(m => m.MtnStatus == mtnStatus);
            if (!string.IsNullOrWhiteSpace(mtnEvalStatus)) q = q.Where(m => m.MtnEvalStatus == mtnEvalStatus);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(m => m.MtnType == type);
            var items = await q.OrderByDescending(m => m.Id).Take(500).Select(m => new
            {
                m.SfMtnNo, m.MtnType, m.Status, m.CreatedAt, m.DoneAt,
                // #B07: hai trá»¥c tráº¡ng thĂ¡i THáº¬T + toĂ n bá»™ váº¿t táº¡o/sá»­a/duyá»‡t cá»§a nguá»“n.
                m.MtnStatus, m.MtnEvalStatus, m.QtyVIN,
                m.CreateDateTime, m.CreateBy, m.LUDateTime, m.LUBy,
                m.ApproveDateTime, m.ApproveBy, m.ApproveEvalDateTime, m.ApproveEvalBy,
                m.Remark, m.LogLUDateTime, m.LogLUBy,
                cars = db.StoFMaintainMains.Count(c => c.OrgId == t.OrgId && c.StoFMaintainId == m.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/stofmaintains", async (StoFMaintainDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.MtnType)) return Results.BadRequest(new { error = "Cáº§n loáº¡i báº£o trĂ¬." });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Cáº§n Ă­t nháº¥t 1 VIN." });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bá»‹ trĂ¹ng!" });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var no = "SFM" + DateTime.Now.ToString("yyMMddHHmmss");
            // #B07 `StoF_Maintain_Save_New20181115` (BizHTC.StorageFG.Frm.cs:106): phiáº¿u má»›i á»Ÿ **HAI trá»¥c "P"**,
            //      `QtyVIN` lĂ  Cá»˜T tháº­t (nguá»“n lÆ°u, khĂ´ng Ä‘áº¿m láº¡i), kĂ¨m váº¿t táº¡o/sá»­a + nháº­t kĂ½.
            var m = new StoFMaintain
            {
                OrgId = t.OrgId, SfMtnNo = no, MtnType = dto.MtnType.Trim(), Status = "Draft",
                MtnStatus = "P", MtnEvalStatus = "P", QtyVIN = cars.Count,
                CreateDateTime = now, CreateBy = who, LUDateTime = now, LUBy = who,
                LogLUDateTime = now, LogLUBy = who
            };
            db.StoFMaintains.Add(m); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.StoFMaintainMains.Add(new StoFMaintainMain { OrgId = t.OrgId, StoFMaintainId = m.Id, SfMtnNo = no, VIN = c.VIN.Trim().ToUpperInvariant(), MtnTp = c.MtnTp, ModelCode = c.ModelCode, UserCodeMtn = c.UserCodeMtn, StorageCodeInit = c.StorageCodeInit, StorageCodeCurrent = c.StorageCodeCurrent, MtnStatusMain = c.MtnStatusMain ?? "P", Remark = c.Remark, MtnExtStatusMain = "NG", AfterMtnStatusMain = "0", LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { m.SfMtnNo, cars = cars.Count, m.MtnStatus, m.MtnEvalStatus, m.QtyVIN });
        }).RequireAuthorization();


        app.MapGet("/api/stofmaintains/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.StoFMaintains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SfMtnNo == no);
            if (m is null) return Results.NotFound(new { no });
            var cars = await db.StoFMaintainMains.Where(c => c.OrgId == t.OrgId && c.StoFMaintainId == m.Id)
                .Select(c => new { c.VIN, c.MtnTp, c.ModelCode, c.UserCodeMtn, c.StorageCodeInit, c.StorageCodeCurrent, c.MtnStatusMain, c.Remark,
                    c.MtnExtStatusMain, c.BeforeMtnStatusMain, c.AfterMtnStatusMain, c.UserCodeMtnExt, c.MtnExtStartDTime, c.MtnExtEndDTime, c.MtnExtRemark }).ToListAsync();
            return Results.Ok(new { m.SfMtnNo, m.MtnType, m.Status, m.CreatedAt, m.DoneAt, m.MtnStatus, m.MtnEvalStatus, m.QtyVIN,
                m.CreateDateTime, m.CreateBy, m.LUDateTime, m.LUBy,
                m.ApproveDateTime, m.ApproveBy, m.ApproveEvalDateTime, m.ApproveEvalBy,
                m.Remark, m.LogLUDateTime, m.LogLUBy,   // #1386 Â§12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // ===== #B07 VĂ’NG Äá»œI THáº¬T Cá»¦A PHIáº¾U Báº¢O TRĂŒ â€” Bá»N BÆ¯á»C, HAI TRá»¤C Äá»˜C Láº¬P =====
        // Nguá»“n `BizHTC.StorageFG.Frm.cs`: `StoF_Maintain_Save` (106) â†’ `_Approve` (740) â†’ `_SaveEval` (1011)
        //   â†’ `_ApproveEval` (1523); WS gá»i Ä‘Ăºng bá»‘n hĂ m nĂ y (`WSHTC.asmx.cs:16253/16326/16395/16465`).
        // đŸ”´ Port cÅ© chá»‰ cĂ³ Save + má»™t nĂºt `/complete` **tá»± cháº¿**: Ä‘áº·t header `Status="Done"` (báº£ng nguá»“n KHĂ”NG cĂ³
        //    cá»™t `Status`) vĂ  Ä‘áº·t **`MtnStatusMain = "C"`** â€” `TConst.MtnStatus` chá»‰ cĂ³ **"P"/"A"**, khĂ´ng cĂ³ "C".
        //    Háº­u quáº£ THáº¬T: guard báº£o dÆ°á»¡ng gia háº¡n (#B06) Ä‘Ă²i `MtnStatusMain = "A"` â‡’ má»i phiáº¿u Ä‘i qua `/complete`
        //    Ä‘á»u **khĂ´ng bao giá» vĂ o Ä‘Æ°á»£c báº£o dÆ°á»¡ng gia háº¡n**. `/complete` Ä‘Ă£ bá»‹ Gá» , thay báº±ng ba bÆ°á»›c dÆ°á»›i Ä‘Ă¢y.
        app.MapPost("/api/stofmaintains/{no}/approve", async (string no, StoFMaintainStepDto? dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.StoFMaintains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SfMtnNo == no);
            if (m is null) return Results.NotFound(new { no });
            // `StoF_Maintain_CheckDB(..., MtnStatus.Pending, MtnEvalStatus.Pending)` (:817-818) â€” cáº£ HAI trá»¥c pháº£i "P".
            if (m.MtnStatus != "P") return Results.BadRequest(new { error = "Phiáº¿u khĂ´ng á»Ÿ tráº¡ng thĂ¡i chá» duyá»‡t (MtnStatus pháº£i = 'P')." });
            if (m.MtnEvalStatus != "P") return Results.BadRequest(new { error = "Phiáº¿u Ä‘Ă£ duyá»‡t Ä‘Ă¡nh giĂ¡ (MtnEvalStatus pháº£i = 'P')." });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            // 8 cá»™t cá»§a `zzB_Update_StoF_Maintain_ClauseSet_zzE` (:872-880) â€” LU* láº¥y CHĂNH má»‘c duyá»‡t.
            m.MtnStatus = "A"; m.ApproveDateTime = now; m.ApproveBy = who;
            m.LUDateTime = now; m.LUBy = who; m.LogLUDateTime = now; m.LogLUBy = who;
            if (!string.IsNullOrWhiteSpace(dto?.Remark)) m.Remark = dto!.Remark;
            // đŸ”´ Duyá»‡t phiáº¿u GHI LAN XUá»NG hai báº£ng con: `MtnStatusMain = MtnStatus` (:898) vĂ 
            //    `MtnStatusMix = MtnStatus` (:919) â€” port cÅ© khĂ´ng cĂ³ bÆ°á»›c lan nĂ y.
            var mains = await db.StoFMaintainMains.Where(c => c.OrgId == t.OrgId && c.StoFMaintainId == m.Id).ToListAsync();
            foreach (var c in mains) { c.MtnStatusMain = "A"; c.LogLUDateTime = now; c.LogLUBy = who; }
            var mixes = await db.StoFMaintainMixes.Where(c => c.OrgId == t.OrgId && c.SF_MtnNo == no).ToListAsync();
            foreach (var c in mixes) { c.MtnStatusMix = "A"; c.LogLUDateTime = now; c.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { m.SfMtnNo, m.MtnStatus, m.MtnEvalStatus, m.ApproveDateTime, m.ApproveBy, mains = mains.Count, mixes = mixes.Count });
        }).RequireAuthorization();


        // Nháº­p káº¿t quáº£ Ä‘Ă¡nh giĂ¡ (`StoF_Maintain_SaveEval_New20181115`, :1011) â€” guard MtnStatus="A" + MtnEvalStatus="P".
        app.MapPost("/api/stofmaintains/{no}/save-eval", async (string no, StoFMaintainEvalDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.StoFMaintains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SfMtnNo == no);
            if (m is null) return Results.NotFound(new { no });
            if (m.MtnStatus != "A") return Results.BadRequest(new { error = "Phiáº¿u chÆ°a duyá»‡t (MtnStatus pháº£i = 'A')." });
            if (m.MtnEvalStatus != "P") return Results.BadRequest(new { error = "Phiáº¿u Ä‘Ă£ duyá»‡t Ä‘Ă¡nh giĂ¡ (MtnEvalStatus pháº£i = 'P')." });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var mains = await db.StoFMaintainMains.Where(c => c.OrgId == t.OrgId && c.StoFMaintainId == m.Id).ToListAsync();
            int updated = 0;
            foreach (var line in dto.Lines ?? new())
            {
                if (string.IsNullOrWhiteSpace(line.VIN)) continue;
                var vin = line.VIN!.Trim().ToUpperInvariant();
                var c = mains.FirstOrDefault(x => x.VIN == vin);
                if (c is null) continue;
                // Nguá»“n Ä‘áº·t `MtnStatusMain = MtnStatus.Approve` cho dĂ²ng Ä‘Ă¡nh giĂ¡ (:1236).
                c.MtnStatusMain = "A";
                c.BeforeMtnStatusMain = line.BeforeMtnStatusMain ?? c.BeforeMtnStatusMain;
                c.AfterMtnStatusMain = line.AfterMtnStatusMain ?? c.AfterMtnStatusMain;
                c.UserCodeMtn = line.UserCodeMtn ?? c.UserCodeMtn;
                c.MapLatitude = line.MapLatitude ?? c.MapLatitude;
                c.MapLongitude = line.MapLongitude ?? c.MapLongitude;
                c.Remark = line.Remark ?? c.Remark;
                c.LogLUDateTime = now; c.LogLUBy = who;
                updated++;
            }
            if (updated == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng VIN nĂ o khá»›p phiáº¿u Ä‘á»ƒ ghi Ä‘Ă¡nh giĂ¡." });
            m.LUDateTime = now; m.LUBy = who; m.LogLUDateTime = now; m.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { m.SfMtnNo, updated, m.MtnStatus, m.MtnEvalStatus });
        }).RequireAuthorization();


        // Duyá»‡t Ä‘Ă¡nh giĂ¡ (`StoF_Maintain_ApproveEval_New20181115`, :1523) â€” guard giá»‘ng SaveEval.
        app.MapPost("/api/stofmaintains/{no}/approve-eval", async (string no, StoFMaintainStepDto? dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.StoFMaintains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SfMtnNo == no);
            if (m is null) return Results.NotFound(new { no });
            if (m.MtnStatus != "A") return Results.BadRequest(new { error = "Phiáº¿u chÆ°a duyá»‡t (MtnStatus pháº£i = 'A')." });
            if (m.MtnEvalStatus != "P") return Results.BadRequest(new { error = "Phiáº¿u Ä‘Ă£ duyá»‡t Ä‘Ă¡nh giĂ¡ rá»“i (MtnEvalStatus pháº£i = 'P')." });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            // 8 cá»™t cá»§a `ClauseSet` (:1655-1663) â€” LU* láº¥y chĂ­nh má»‘c duyá»‡t Ä‘Ă¡nh giĂ¡.
            m.MtnEvalStatus = "A"; m.ApproveEvalDateTime = now; m.ApproveEvalBy = who;
            m.LUDateTime = now; m.LUBy = who; m.LogLUDateTime = now; m.LogLUBy = who;
            if (!string.IsNullOrWhiteSpace(dto?.Remark)) m.Remark = dto!.Remark;
            // Giá»¯ tÆ°Æ¡ng thĂ­ch ngÆ°á»£c vá»›i trá»¥c Bá»A cÅ© Ä‘á»ƒ dá»¯ liá»‡u/khĂ¡ch hĂ ng cÅ© khĂ´ng vá»¡.
            m.Status = "Done"; m.DoneAt = now;

            // ===== #B08 TRáº¢ Ná»¢ #B07: side-effect `myVIN_MaintainPeriod_UpdX` cá»§a `_ApproveEval` =====
            // Nguá»“n (`BizHTC.StorageFG.Frm.cs:1700-1731`) Ä‘á»c má»i dĂ²ng `StoF_MaintainMain` cá»§a phiáº¿u rá»“i gá»i
            // `myVIN_MaintainPeriod_UpdX(..., TConst.RefTypeMtn.Mtn, ...)`; hĂ m Ä‘Ă³ ráº½ nhĂ¡nh theo RefType, nhĂ¡nh
            // `Mtn` cháº¡y `myVIN_MaintainPeriod_UpdMtnX` (`BizHTC.StorageFG.cs:1414`) ghi lá»‹ch sá»­ báº£o dÆ°á»¡ng theo VIN.
            // đŸ”´ Háº°NG â‰  GIĂ TRá»: `TConst.RefTypeMtn.Mtn` = **"MAINTAINANCE"** â€” nguá»“n viáº¿t SAI CHĂNH Táº¢ Ä‘Ăºng nhÆ° váº­y
            //    (`Const.Main.StorageFG.1.cs:22`); ghi "Mtn" hoáº·c "MAINTENANCE" Ä‘á»u lĂ m má»i truy váº¥n trÆ°á»£t cĂ¢m.
            var mainsEval = await db.StoFMaintainMains.Where(c => c.OrgId == t.OrgId && c.StoFMaintainId == m.Id).ToListAsync();
            var evalVins = mainsEval.Select(c => c.VIN).Distinct().ToList();
            // `dblMtnTimes = <MtnTimes hiá»‡n táº¡i cá»§a VIN> + 1` (BizHTC.StorageFG.cs:1479).
            var lastTimes = await db.CarMaintenances
                .Where(x => x.OrgId == t.OrgId && x.MtnType == "MAINTAINANCE" && evalVins.Contains(x.Vin))
                .GroupBy(x => x.Vin).Select(g => new { Vin = g.Key, Max = g.Max(x => x.MtnTimes) }).ToListAsync();
            foreach (var c in mainsEval)
            {
                var prevTimes = lastTimes.FirstOrDefault(x => x.Vin == c.VIN)?.Max ?? 0;
                db.CarMaintenances.Add(new CarMaintenance
                {
                    OrgId = t.OrgId, Vin = c.VIN,
                    StorageCode = c.StorageCodeCurrent, ModelCode = c.ModelCode,
                    MtnType = "MAINTAINANCE",          // GIĂ TRá» cá»§a TConst.RefTypeMtn.Mtn, khĂ´ng pháº£i tĂªn háº±ng
                    RefNo = m.SfMtnNo,                 // nguá»“n: `t.SF_MtnNo RefNo` (Frm.cs:1706)
                    MtnTimes = prevTimes + 1,
                    MtnDate = now,                     // `MtnLastDate` = má»‘c duyá»‡t Ä‘Ă¡nh giĂ¡
                    // `MtnNextDate = MtnLastDate + TConst.StorageMtnVINFG.Default_QtyDateMtn` = **+15 ngĂ y**
                    // (`Const.Main.StorageFG.1.cs:10`) â€” háº±ng THáº¬T cá»§a nguá»“n, khĂ´ng suy Ä‘oĂ¡n chu ká»³.
                    MtnNextDate = now.AddDays(15),
                    UserCode = c.UserCodeMtn, Remark = c.Remark
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { m.SfMtnNo, m.MtnStatus, m.MtnEvalStatus, m.ApproveEvalDateTime, m.ApproveEvalBy,
                maintainHistRows = mainsEval.Count,
                note = "Sau bÆ°á»›c nĂ y cĂ¡c dĂ²ng cĂ³ MtnStatusMain='A' má»›i Ä‘á»§ Ä‘iá»u kiá»‡n vĂ o báº£o dÆ°á»¡ng gia háº¡n (/api/maintext)." });
        }).RequireAuthorization();


        // ===== Master xe lĂ¡i thá»­ (CarDriverTest â€” port 1:1 FrmMstCarDriverTestHTC/Dealer, DMSales.Foton/RetailContract) =====
        app.MapGet("/api/cardrivertests", async (AppDbContext db, ITenantContext t, string? dealer, string? model, string? active) =>
        {
            var q = db.CarDriverTests.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(c => c.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(c => c.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(c => c.FlagActive == active);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                c.DrvTestPlateNo, c.DealerCode, c.DrvTestVIN, c.DrvTestEngineNo, c.ModelCode, c.SpecCode, c.ColorCode, c.FlagActive,
                c.Price, c.AmountSupport1, c.DateSupport1, c.AmountSupport2, c.DateSupport2, c.ClaimNoSupport, c.Remark, c.CarDrvTestGPS, c.CreatedAt,
                c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy   // #Round129 Â§12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/cardrivertests", async (CarDriverTestDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var plateRaw = (!string.IsNullOrWhiteSpace(dto.DrvTestPlateNo) ? dto.DrvTestPlateNo : dto.PlateNo ?? "").Trim();
            if (string.IsNullOrWhiteSpace(plateRaw)) return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidPlateNo" });
            // audit 2026-09-03: bá»• sung guard Ä‘Ăºng nguá»“n FrmMstCarDriverTestHTC.gviewOrderDetail_ValidateRow (regex biá»ƒn sá»‘ 2 dáº¡ng + VIN Ä‘Ăºng 17 kĂ½ tá»±)
            if (!System.Text.RegularExpressions.Regex.IsMatch(plateRaw, @"^[0-9]{1}[0-9]{0,1}[A-Z]{1,2}-[0-9]{4,5}$") &&
                !System.Text.RegularExpressions.Regex.IsMatch(plateRaw, @"^[A-Z]{2}-[0-9]{4,5}$"))
                return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidPlateNo" });
            var vinRaw = (!string.IsNullOrWhiteSpace(dto.DrvTestVIN) ? dto.DrvTestVIN : dto.Vin ?? "").Trim();
            if (string.IsNullOrWhiteSpace(vinRaw) || vinRaw.Length != 17)
                return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidVIN" });
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidModelCode" });
            if (string.IsNullOrWhiteSpace(dto.SpecCode)) return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidSpecCode" });
            if (string.IsNullOrWhiteSpace(dto.ColorCode)) return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidColorCode" });
            // audit 2026-09-03: nguá»“n (btnSave_Click) chá»‰ bĂ¡o lá»—i khi Date1 > Date2 (Date1==Date2 há»£p lá»‡) â€” port trÆ°á»›c cháº·n cáº£ trÆ°á»ng há»£p báº±ng nhau (sai, cháº·t hÆ¡n nguá»“n)
            if (dto.DateSupport1 is not null && dto.DateSupport2 is not null && dto.DateSupport1 > dto.DateSupport2)
                return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidDateSupport" });
            var plate = plateRaw.ToUpperInvariant();
            if (await db.CarDriverTests.AnyAsync(c => c.OrgId == t.OrgId && c.DrvTestPlateNo == plate))
                return Results.BadRequest(new { error = "CommonAppData_CarDriverTestPlateNoFound", plate });
            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var c = new CarDriverTest
            {
                OrgId = t.OrgId, DrvTestPlateNo = plate, DealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant(), DrvTestVIN = vinRaw, DrvTestEngineNo = dto.DrvTestEngineNo,
                ModelCode = dto.ModelCode.Trim(), SpecCode = dto.SpecCode.Trim(), ColorCode = dto.ColorCode.Trim(), Remark = dto.Remark, FlagActive = dto.FlagActive == "0" ? "0" : "1",
                CarDrvTestGPS = dto.CarDrvTestGPS, Price = dto.Price, AmountSupport1 = dto.AmountSupport1, DateSupport1 = dto.DateSupport1, AmountSupport2 = dto.AmountSupport2, DateSupport2 = dto.DateSupport2, ClaimNoSupport = dto.ClaimNoSupport,
                CreatedDate = dto.CreatedDate ?? now, CreatedBy = dto.CreatedBy ?? who, LogLUDateTime = now, LogLUBy = who   // #Round129 Â§12
            };
            db.CarDriverTests.Add(c); await db.SaveChangesAsync();
            return Results.Created($"/api/cardrivertests/{c.DrvTestPlateNo}", new { c.DrvTestPlateNo, plateNo = c.DrvTestPlateNo, c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy, message = "ThĂªm má»›i thĂ nh cĂ´ng" });
        }).RequireAuthorization();


        app.MapGet("/api/cardrivertests/{plate}", async (string plate, AppDbContext db, ITenantContext t) =>
        {
            plate = plate.Trim().ToUpperInvariant();
            var c = await db.CarDriverTests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DrvTestPlateNo == plate);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_CarDriverTestPlateNoNotFound", plate });
            return Results.Ok(new
            {
                c.DrvTestPlateNo, plateNo = c.DrvTestPlateNo, c.DealerCode, c.DrvTestVIN, vin = c.DrvTestVIN, c.DrvTestEngineNo, c.ModelCode, c.SpecCode, c.ColorCode, c.FlagActive,
                c.Price, c.AmountSupport1, c.DateSupport1, c.AmountSupport2, c.DateSupport2, c.ClaimNoSupport, c.Remark, c.CarDrvTestGPS, c.CreatedAt,
                c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy   // #Round129 Â§12
            });
        }).RequireAuthorization();


        app.MapPost("/api/cardrivertests/{plate}/toggle", async (string plate, AppDbContext db, ITenantContext t) =>
        {
            plate = plate.Trim().ToUpperInvariant();
            var c = await db.CarDriverTests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DrvTestPlateNo == plate);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_CarDriverTestPlateNoNotFound", plate });
            c.FlagActive = c.FlagActive == "1" ? "0" : "1";
            c.LogLUDateTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DrvTestPlateNo, flagActive = c.FlagActive, c.LogLUDateTime });
        }).RequireAuthorization();


        // ===== #B62 HOP NHAT THUC THE SONG TRUNG (ca thu 6) =====
        // `CtmVisit` (DMSales.Foton `DLR_CtmVisit`) va `CustomerVisit` (2010.HTC `Dlr_CtmVisit`) la
        // **CUNG MOT BANG NGUON**: cung khoa `CusVisitCode`, cung cot DealerCode/Gender/ModelCode, chi khac
        // ten cot do tuoi (`RangeAge` vs `RangeAgeCode`). Truoc luot nay CA HAI deu duoc GHI
        // (`db.CtmVisits.Add` va `db.CustomerVisits.Add`) => luot khach vao HAI BANG KHAC NHAU tuy endpoint,
        // nen bao cao pivot (#B62 `RptPivot_DlrCtmVisit`) chi thay mot nua du lieu du nguoi dung nhap dung.
        // Nay ca hai endpoint tro chung ve **`CustomerVisits`** - chon bang nay vi cot `RangeAgeCode` khop
        // dung khoa join cua nguon 2010.HTC (`Mst_CtmRangeAge.RangeAgeCode`). `CtmVisit` giu lai nhung
        // KHONG con duoc ghi (cung tien le voi `WholesaleDeal` o #B09).
        app.MapGet("/api/ctmvisits", async (AppDbContext db, ITenantContext t, string? dealer, string? model) =>
        {
            var q = db.CustomerVisits.Where(v => v.OrgId == t.OrgId);   // #B62 tro chung bang
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(v => v.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(v => v.ModelCode == model);
            var items = await q.OrderByDescending(v => v.Id).Take(500).Select(v => new { v.Id, v.CusVisitCode, v.DealerCode, v.Gender, RangeAge = v.RangeAgeCode, v.RangeAgeCode, v.ModelCode, v.FlagActive, v.VisitDTime, v.CreatedDate, v.CreatedBy, v.LogLUDateTime, v.LogLUBy, v.CreatedAt, v.UpdatedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/ctmvisits", async (CtmVisitDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "HĂ£y chá»n loáº¡i xe khĂ¡ch quan tĂ¢m." });
            if (string.IsNullOrWhiteSpace(dto.Gender)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "HĂ£y chá»n giá»›i tĂ­nh." });
            if (string.IsNullOrWhiteSpace(dto.RangeAge)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "HĂ£y chá»n Ä‘á»™ tuá»•i." });
            var now = DateTime.Now;
            var by = (partnerUserCode ?? "system").Trim();
            var code = "CV" + now.ToString("yyMMddHHmmssfff");
            var v = new CustomerVisit
            {
                OrgId = t.OrgId,
                CusVisitCode = code,
                DealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant(),
                Gender = dto.Gender.Trim(),
                RangeAgeCode = dto.RangeAge.Trim(),
                ModelCode = dto.ModelCode.Trim(),
                FlagActive = "1",
                VisitDTime = now,
                CreatedDate = now,
                CreatedBy = by,
                LogLUDateTime = now,
                LogLUBy = by,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.CustomerVisits.Add(v); await db.SaveChangesAsync();   // #B62 tro chung bang
            return Results.Ok(new { v.Id, v.CusVisitCode, v.DealerCode, v.Gender, RangeAge = v.RangeAgeCode, v.RangeAgeCode, v.ModelCode, v.FlagActive, v.VisitDTime, v.CreatedDate, v.CreatedBy, v.LogLUDateTime, v.LogLUBy, v.CreatedAt, v.UpdatedAt, message = "ThĂªm má»›i lÆ°á»£t khĂ¡ch thÄƒm showroom thĂ nh cĂ´ng" });
        }).RequireAuthorization();


        // ===== LÆ°á»£t khĂ¡ch lĂ¡i thá»­ (DriveTest â€” port 1:1 FrmNewTestDriver, DMSales.Foton/RetailContract) =====
        app.MapGet("/api/drivetests", async (AppDbContext db, ITenantContext t, string? dealer, string? model, string? phone, string? status) =>
        {
            var q = db.DriveTests.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(d => d.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(d => d.TestModelCode == model);
            if (!string.IsNullOrWhiteSpace(phone)) q = q.Where(d => d.PhoneNo.Contains(phone));
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(d => d.DriverTestStatus == status);
            var items = await q.OrderByDescending(d => d.Id).Take(500).Select(d => new { d.DriveTestCode, d.DealerCode, d.DriverTestType, d.DrvTestPlateNo, d.TestModelCode, d.DriveDate, d.CustomerName, d.PhoneNo, d.DriverLicenseNo, d.DriverTestStatus, d.ApprovedBy, d.ApprovedDate, d.FlagActive, d.CustomerCode, d.Address, d.RangeAge, d.Email, d.CreatedAt /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { count = items.Count, pending = items.Count(x => x.DriverTestStatus == "P"), items });
        }).RequireAuthorization();


        // Quáº£n lĂ½ lĂ¡i thá»­: xĂ¡c nháº­n KH (P->A) / huá»· (P->R) â€” port 1:1 FrmMngTestDriver (DLR_DriveTestApprove).
        // đŸ”´ DUYá»†T / Tá»ª CHá»I â€” `DLR_DriveTestApprove_New20181119` (Biz.HTC.WH.cs:106928-107045).
        // Nguá»“n dĂ¹ng Má»˜T hĂ m vá»›i cá» **NGHá»CH Äáº¢O** `strFlagUnapprove`: `Flag.Inactive("0")` â‡’ **DUYá»†T ("A")`,
        // ngÆ°á»£c láº¡i â‡’ "R"; vĂ  ghi `ApprovedDate`/`ApprovedBy` cho **Cáº¢ HAI** nhĂ¡nh (port cÅ© chá»‰ Ä‘á»•i cá»).
        // TĂªn action Ä‘á»•i `confirm`â†’`approve` cho khá»›p tĂªn hĂ m nguá»“n (giá»¯ `confirm` nhÆ° bĂ­ danh Ä‘á»ƒ khĂ´ng vá»¡ UI cÅ©).
        app.MapPost("/api/drivetests/{code}/{action}", async (string code, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "confirm" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            var d = await db.DriveTests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DriveTestCode == code);
            if (d is null) return Results.NotFound(new { code });
            if (d.DriverTestStatus != "P") return Results.BadRequest(new { error = "LÆ°á»£t lĂ¡i thá»­ khĂ´ng á»Ÿ tráº¡ng thĂ¡i chá» (P)." });
            d.DriverTestStatus = action == "reject" ? "R" : "A";
            d.ApprovedDate = DateTime.Now;
            d.ApprovedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { d.DriveTestCode, d.DriverTestStatus, d.ApprovedBy, d.ApprovedDate });
        }).RequireAuthorization();


        // đŸ”´ Sá»¬A lÆ°á»£t lĂ¡i thá»­ â€” `DLR_DriveTestUpdate_New20181119` (106538-106760).
        // â ï¸ Luáº­t ráº½ theo **LOáº I lĂ¡i thá»­** (`TConst.DriverTestType`): vá»›i loáº¡i **"HTC"**, biá»ƒn sá»‘ xe lĂ¡i thá»­
        //    PHáº¢I tá»“n táº¡i trong master `Mst_CarDriverTest` vĂ  cĂ²n `FlagActive='1'` (lá»—i `PlateNoNotFound`);
        //    loáº¡i **"DEALER"** thĂ¬ KHĂ”NG kiá»ƒm. Port cÅ© khĂ´ng cĂ³ mĂ n sá»­a nĂªn máº¥t háº³n luáº­t nĂ y.
        app.MapPost("/api/drivetests/{code}", async (string code, DriveTestUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var d = await db.DriveTests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DriveTestCode == code);
            if (d is null) return Results.NotFound(new { code });
            var plate = (dto.DrvTestPlateNo ?? "").Trim();
            var model = (dto.TestModelCode ?? d.TestModelCode).Trim();
            if (string.Equals(d.DriverTestType, "HTC", StringComparison.OrdinalIgnoreCase))
            {
                if (plate.Length == 0) return Results.BadRequest(new { error = "LĂ¡i thá»­ xe HTC pháº£i chá»n biá»ƒn sá»‘ xe lĂ¡i thá»­." });
                var okPlate = await db.CarDriverTests.AnyAsync(x => x.OrgId == t.OrgId && x.DrvTestPlateNo == plate && x.ModelCode == model && x.FlagActive == "1");
                if (!okPlate) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y xe lĂ¡i thá»­ biá»ƒn sá»‘ {plate} (model {model}) Ä‘ang hoáº¡t Ä‘á»™ng." });
            }
            if (dto.DriveDate is not null && dto.DriveDate.Value.Date > DateTime.Now.Date)
                return Results.BadRequest(new { error = "NgĂ y lĂ¡i thá»­ pháº£i nhá» hÆ¡n hoáº·c lĂ  NgĂ y hiá»‡n táº¡i." });
            // #1012: nguá»“n báº¯t buá»™c CustomerCode/DriverLicenseNo/RangeAgeCode á»Ÿ nhĂ¡nh Sá»¬A (nĂ©m lá»—i náº¿u rá»—ng) â€”
            // khĂ¡c nhĂ¡nh CHá»ˆ NĂ€Y Ä‘Æ°á»£c cáº­p nháº­t, ba trÆ°á»ng nĂ y KHĂ”NG cĂ³ khuĂ´n "rá»—ng = khĂ´ng Ä‘á»¥ng" nhÆ° cĂ¡c trÆ°á»ng khĂ¡c.
            if (string.IsNullOrWhiteSpace(dto.CustomerCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ khĂ¡ch hĂ ng." });
            if (string.IsNullOrWhiteSpace(dto.DriverLicenseNo)) return Results.BadRequest(new { error = "Pháº£i nháº­p GPLX." });
            if (string.IsNullOrWhiteSpace(dto.RangeAge)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘á»™ tuá»•i." });
            if (plate.Length > 0) d.DrvTestPlateNo = plate;
            if (!string.IsNullOrWhiteSpace(dto.TestModelCode)) d.TestModelCode = model;
            if (dto.DriveDate is not null) d.DriveDate = dto.DriveDate.Value;
            if (dto.CustomerName is not null) d.CustomerName = dto.CustomerName.Trim();
            if (dto.PhoneNo is not null) d.PhoneNo = dto.PhoneNo.Trim();
            if (dto.Address is not null) d.Address = dto.Address.Trim();
            if (dto.Email is not null) d.Email = dto.Email;
            d.CustomerCode = dto.CustomerCode.Trim();
            d.DriverLicenseNo = dto.DriverLicenseNo.Trim();
            d.RangeAge = dto.RangeAge.Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { d.DriveTestCode, d.DrvTestPlateNo, d.TestModelCode, d.DriveDate, d.CustomerCode, d.DriverLicenseNo, d.RangeAge });
        }).RequireAuthorization();


        // đŸ”´ XOĂ â€” `DLR_DriveTestDel_New20181115` (187383): guard tráº¡ng thĂ¡i **"P,R"** â‡’ lÆ°á»£t **Ä‘Ă£ duyá»‡t ("A")
        // KHĂ”NG xoĂ¡ Ä‘Æ°á»£c**, nhÆ°ng lÆ°á»£t Ä‘Ă£ tá»« chá»‘i thĂ¬ xoĂ¡ Ä‘Æ°á»£c.
        app.MapDelete("/api/drivetests/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var d = await db.DriveTests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DriveTestCode == code);
            if (d is null) return Results.NotFound(new { code });
            if (d.DriverTestStatus is not ("P" or "R"))
                return Results.BadRequest(new { error = "Chá»‰ xoĂ¡ Ä‘Æ°á»£c lÆ°á»£t lĂ¡i thá»­ Ä‘ang chá» (P) hoáº·c Ä‘Ă£ tá»« chá»‘i (R)." });
            db.DriveTests.Remove(d);
            await db.SaveChangesAsync();
            return Results.Ok(new { code });
        }).RequireAuthorization();


        app.MapPost("/api/drivetests", async (DriveTestDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DriverTestType)) return Results.BadRequest(new { error = "Pháº£i chá»n loáº¡i lĂ¡i thá»­." });
            if (string.IsNullOrWhiteSpace(dto.TestModelCode)) return Results.BadRequest(new { error = "HĂ£y chá»n loáº¡i xe khĂ¡ch quan tĂ¢m." });
            if (dto.DriveDate is null) return Results.BadRequest(new { error = "HĂ£y chá»n NgĂ y lĂ¡i thá»­." });
            if (dto.DriveDate.Value.Date > DateTime.Now.Date) return Results.BadRequest(new { error = "NgĂ y lĂ¡i thá»­ pháº£i nhá» hÆ¡n hoáº·c lĂ  NgĂ y hiá»‡n táº¡i." });
            if (string.IsNullOrWhiteSpace(dto.PhoneNo)) return Results.BadRequest(new { error = "HĂ£y nháº­p Sá»‘ Ä‘iá»‡n thoáº¡i." });
            if (!dto.PhoneNo.All(char.IsDigit)) return Results.BadRequest(new { error = "Sá»‘ Ä‘iá»‡n thoáº¡i chá»‰ Ä‘Æ°á»£c nháº­p sá»‘." });
            if (string.IsNullOrWhiteSpace(dto.Address)) return Results.BadRequest(new { error = "HĂ£y nháº­p Äá»‹a chá»‰." });
            if (string.IsNullOrWhiteSpace(dto.CustomerName)) return Results.BadRequest(new { error = "HĂ£y nháº­p Há» tĂªn KhĂ¡ch hĂ ng." });
            if (string.IsNullOrWhiteSpace(dto.DriverLicenseNo)) return Results.BadRequest(new { error = "Pháº£i nháº­p GPLX." });
            if (dto.DriverLicenseNo.Any(ch => !char.IsLetterOrDigit(ch))) return Results.BadRequest(new { error = "GPLX khĂ´ng Ä‘Æ°á»£c nháº­p kĂ½ tá»± Ä‘áº·c biá»‡t." });
            if (!string.IsNullOrWhiteSpace(dto.Email) && !(dto.Email.Contains('@') && dto.Email.Contains('.'))) return Results.BadRequest(new { error = "Email khĂ´ng há»£p lá»‡." });
            // đŸ”´ Loáº¡i "HTC" báº¯t buá»™c biá»ƒn sá»‘ náº±m trong master xe lĂ¡i thá»­ cĂ²n hoáº¡t Ä‘á»™ng (`Mst_CarDriverTest`),
            //    theo Ä‘Ăºng guard `DLR_DriveTestUpdate`; loáº¡i "DEALER" khĂ´ng kiá»ƒm.
            if (string.Equals(dto.DriverTestType.Trim(), "HTC", StringComparison.OrdinalIgnoreCase))
            {
                var plate0 = (dto.DrvTestPlateNo ?? "").Trim();
                if (plate0.Length == 0) return Results.BadRequest(new { error = "LĂ¡i thá»­ xe HTC pháº£i chá»n biá»ƒn sá»‘ xe lĂ¡i thá»­." });
                var ok0 = await db.CarDriverTests.AnyAsync(x => x.OrgId == t.OrgId && x.DrvTestPlateNo == plate0 && x.ModelCode == dto.TestModelCode.Trim() && x.FlagActive == "1");
                if (!ok0) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y xe lĂ¡i thá»­ biá»ƒn sá»‘ {plate0} (model {dto.TestModelCode.Trim()}) Ä‘ang hoáº¡t Ä‘á»™ng." });
            }
            var code = "DT" + DateTime.Now.ToString("yyMMddHHmmssfff");
            var d = new DriveTest
            {
                OrgId = t.OrgId, DriveTestCode = code, DealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant(), DriverTestType = dto.DriverTestType.Trim(),
                DrvTestPlateNo = dto.DrvTestPlateNo, TestModelCode = dto.TestModelCode.Trim(), DriveDate = dto.DriveDate.Value, CustomerCode = dto.CustomerCode,
                CustomerName = dto.CustomerName.Trim(), PhoneNo = dto.PhoneNo.Trim(), Address = dto.Address.Trim(), DriverLicenseNo = dto.DriverLicenseNo.Trim(), RangeAge = dto.RangeAge, Email = dto.Email, FlagActive = dto.FlagActive ?? "1"  // Â§12 #B344
            };
            db.DriveTests.Add(d); await db.SaveChangesAsync();
            return Results.Ok(new { d.DriveTestCode, message = "ThĂªm má»›i lÆ°á»£t khĂ¡ch lĂ¡i thá»­ xe thĂ nh cĂ´ng" });
        }).RequireAuthorization();


        // ===== Há»£p Ä‘á»“ng bĂ¡n láº» (DlrContract â€” port 1:1 FrmNewRetailContract/FrmMngRetailContractHTC, DMSales.Foton/RetailContract) =====
        app.MapGet("/api/dlrcontracts", async (AppDbContext db, ITenantContext t, string? status, string? dealer, string? customer) =>
        {
            var q = db.DlrContracts.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(c => c.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(customer)) q = q.Where(c => c.CustomerCode == customer || c.CustomerName.Contains(customer));
            // #334 `PmtType` cá»§a lÆ°á»›i FrmSupportDlr_Contract_UpdateBankCode / FrmSearchForDlr_Contract_Update KHĂ”NG pháº£i cá»™t DB:
            //   client tá»± suy ra á»Ÿ `SalesService.cs:23862` (ERP.V15.2025) â€” BankName rá»—ng â‡’ "Tráº£ tháº³ng", ngÆ°á»£c láº¡i â‡’ "Tráº£ gĂ³p".
            //   (DMS.Sales DealerRetail.cs:16879 cÅ©ng ghi rĂµ "Server side khĂ´ng nháº­n PmtType riĂªng".) â‡’ chá»‰ tráº£ giĂ¡ trá»‹ DáºªN XUáº¤T.
            //   Tá»•ng tiá»n cá»™ng phĂ­a client (Sum(decimal) khĂ´ng dá»‹ch Ä‘Æ°á»£c trĂªn SQLite) â€” káº¿t quáº£ trĂªn Postgres khĂ´ng Ä‘á»•i.
            var rowsDc = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                c.Id, c.DlrContractNo, c.DlrContractNoUser, c.DealerCode, c.SalesManCode, c.SMCode, c.DlrNote, c.SalesType, c.CustomerName, c.SignDate, c.Status,
                c.ApproveBy, c.ApproveDTime, c.CancelBy, c.CancelDTime, c.FinishBy, c.FinishDTime,
                c.Remark, c.DlrDirectorName, c.DlrPosition, c.CusAccountBank,   // #Round 110 Â§12
                c.ApprovedDate, c.ApprovedBy, c.CreatedDate, c.TotalAmount,   // #Round 125 Â§12
                c.BankCode, BankName = db.MstBanks.Where(b => b.OrgId == t.OrgId && b.BankCode == c.BankCode).Select(b => b.BankName).FirstOrDefault(),
                lines = db.DlrContractDetails.Count(l => l.OrgId == t.OrgId && l.ContractId == c.Id),
            }).ToListAsync();
            var idsDc = rowsDc.Select(r => r.Id).ToList();
            var totalsDc = (await db.DlrContractDetails.Where(l => l.OrgId == t.OrgId && idsDc.Contains(l.ContractId))
                    .Select(l => new { l.ContractId, l.TotalAmountAfterVAT }).ToListAsync())
                .GroupBy(l => l.ContractId).ToDictionary(g => g.Key, g => g.Sum(x => x.TotalAmountAfterVAT));
            var items = rowsDc.Select(c => new
            {
                c.DlrContractNo, c.DlrContractNoUser, c.DealerCode, c.SalesManCode, c.SMCode, c.DlrNote, c.SalesType, c.CustomerName, c.SignDate, c.Status,   // #1428 Â§12
                c.ApproveBy, c.ApproveDTime, c.CancelBy, c.CancelDTime, c.FinishBy, c.FinishDTime,
                c.Remark, c.DlrDirectorName, c.DlrPosition, c.CusAccountBank,   // #Round 110 Â§12
                c.ApprovedDate, c.ApprovedBy, c.CreatedDate, c.TotalAmount,   // #Round 125 Â§12
                c.BankCode, c.BankName, PmtType = string.IsNullOrEmpty(c.BankName) ? "Tráº£ tháº³ng" : "Tráº£ gĂ³p",   // #334
                c.lines, total = totalsDc.TryGetValue(c.Id, out var tv) ? tv : 0m,
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dlrcontracts", async (DlrContractDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DlrContractNoUser)) return Results.BadRequest(new { error = "ContractDealerContractCreate_InvalidDealerContractNoUser" });
            if (string.IsNullOrWhiteSpace(dto.SalesManCode)) return Results.BadRequest(new { error = "ContractDealerContractCreate_InvalidDealerContractNo" });
            if (string.IsNullOrWhiteSpace(dto.SalesType)) return Results.BadRequest(new { error = "ContractDealerContractCreate_InvalidDealerContractNo" });
            if (string.IsNullOrWhiteSpace(dto.CustomerName)) return Results.BadRequest(new { error = "ContractDealerContractCreate_InvalidCustomerName" });
            if (string.IsNullOrWhiteSpace(dto.IDCardNo) || string.IsNullOrWhiteSpace(dto.IDCardType)) return Results.BadRequest(new { error = "ContractDealerContractCreate_InvalidDealerContractNo" });
            if (dto.DateOfBirth is null) return Results.BadRequest(new { error = "ContractDealerContractCreate_InvalidDealerContractNo" });
            if (dto.SignDate is null) return Results.BadRequest(new { error = "ContractDealerContractCreate_InvalidDealerContractNo" });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.ModelCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "ContractDealerContractCreate_TableDetailBeBlank" });
            if (lines.Any(l => l.Qty <= 0)) return Results.BadRequest(new { error = "ContractDealerContractCreate_InvalidDetailQuantity" });
            var dupeLine = lines.GroupBy(l => $"{l.ModelCode.Trim().ToUpperInvariant()}_{l.SpecCode?.Trim().ToUpperInvariant()}_{l.ColorCode?.Trim().ToUpperInvariant()}").FirstOrDefault(g => g.Count() > 1);
            if (dupeLine != null) return Results.BadRequest(new { error = "ContractDealerContractCreate_DuplicateKeyDetail", key = dupeLine.Key });
            var no = "DLC" + DateTime.Now.ToString("yyMMddHHmmss");
            var totalContract = dto.TotalAmount ?? lines.Sum(l => l.Price * l.Qty * (1 + l.VAT / 100m));
            var c = new DlrContract
            {
                OrgId = t.OrgId, DlrContractNo = no, DlrContractNoUser = dto.DlrContractNoUser.Trim(), DealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant(),
                SalesManCode = dto.SalesManCode.Trim(), SMCode = dto.SMCode ?? dto.SalesManCode.Trim(), SalesType = dto.SalesType.Trim(), CustomerCode = (dto.CustomerCode ?? "").Trim().ToUpperInvariant(),
                CustomerName = dto.CustomerName.Trim(), IDCardNo = dto.IDCardNo.Trim(), IDCardType = dto.IDCardType.Trim(), DateOfBirth = dto.DateOfBirth.Value,
                SignDate = dto.SignDate.Value, BankCode = dto.BankCode, DlrNote = dto.DlrNote,
                Remark = dto.Remark, DlrDirectorName = dto.DlrDirectorName, DlrPosition = dto.DlrPosition, CusAccountBank = dto.CusAccountBank,   // #Round 110 Â§12
                ApprovedDate = dto.ApprovedDate, ApprovedBy = dto.ApprovedBy, CreatedDate = dto.CreatedDate ?? DateTime.Now, TotalAmount = totalContract   // #Round 125 Â§12
            };
            db.DlrContracts.Add(c); await db.SaveChangesAsync();
            var whoCtr = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var ctrCarSeq = 1;   // Ä‘áº¿m chung toĂ n há»£p Ä‘á»“ng, Ä‘Ăºng máº«u "{Sá»‘HÄ}.{j:00}" cá»§a nguá»“n
            // đŸ”´ #130: nguá»“n Ä‘áº·t Má»C PHIĂN Báº¢N á»Ÿ pháº§n Ä‘áº§u rá»“i ghi CĂ™NG giĂ¡ trá»‹ Ä‘Ă³ vĂ o má»i dĂ²ng lá»‹ch sá»­
            //    (Biz.HTC.WH.cs:93118 vĂ  93290) â‡’ nhĂ³m theo má»‘c nĂ y dá»±ng láº¡i Ä‘Æ°á»£c nguyĂªn tráº¡ng tá»«ng phiĂªn báº£n.
            var versionStamp = DateTime.Now;
            c.VersionDTimeCurr = versionStamp;

            // ===== đŸ”´ #348 Cá»¤M PHIĂN Báº¢N má»›i Ä‘iá»n Má»˜T Ná»¬A + hai cá»™t chÆ°a cĂ³ Ä‘Æ°á»ng ghi =====
            // Nguá»“n `BizHTC.RetailContract.cs:1665-1678` (báº£n canonical `.Release.2025`, md5 giá»‘ng há»‡t 2 mĂ¡y):
            //   `TransactorCode`   = `strTransactorCode` â€” **giĂ¡ trá»‹ tháº­t** ngay lĂºc táº¡o;
            //   `FlagDealFinish`   = `TConst.Flag.Inactive` (**"0"**) â€” Ä‘Ă³ng cá»©ng, báº­t á»Ÿ bÆ°á»›c khĂ¡c;
            //   `VersionDTimeOld`  = `DBNull.Value` â€” há»£p Ä‘á»“ng má»›i thĂ¬ **chÆ°a cĂ³ phiĂªn báº£n cÅ©**.
            // â ï¸ `TransactorCode` **KHĂC** `SalesManCode`: cĂ¹ng báº£ng nhÆ°ng hai vai trĂ² khĂ¡c nhau.
            //   ÄÆ°á»ng `Biz.HTC.WH.cs:92391` láº¡i gĂ¡n `TransactorCode = strDealerCode` â‡’ **hai Ä‘Æ°á»ng ghi hai
            //   NGUá»’N GIĂ TRá» khĂ¡c nhau** cho cĂ¹ng má»™t cá»™t; port Ä‘Æ°á»ng bĂ¡n láº» (nháº­n tá»« ngÆ°á»i dĂ¹ng).
            c.VersionCount = 1;
            c.VersionUpdateBy = whoCtr;
            c.VersionDTimeOld = null;              // há»£p Ä‘á»“ng má»›i: chÆ°a cĂ³ phiĂªn báº£n cÅ©
            c.TransactorCode = dto.TransactorCode; // ngÆ°á»i giao dá»‹ch, khĂ¡c nhĂ¢n viĂªn bĂ¡n
            c.FlagDealFinish = "0";                // Flag.Inactive â€” báº­t khi CHá»T giao dá»‹ch, xem endpoint dÆ°á»›i
            foreach (var l in lines)
            {
                var amountVat = l.Price * l.Qty * l.VAT / 100m;
                var totalAfter = l.Price * l.Qty + amountVat;
                // đŸ”´ #129 parity Dlr_ContractDtl: bá»• sung khoĂ¡ nghiá»‡p vá»¥ + loáº¡i cáº­p nháº­t + dáº¥u váº¿t sá»­a
                //    (Biz.HTC.WH.cs:93222-93238, báº£n SellToDealer_New20230306).
                db.DlrContractDetails.Add(new DlrContractDetail
                {
                    OrgId = t.OrgId, ContractId = c.Id,
                    DlrContractNo = c.DlrContractNo,
                    ContractUpdateType = null,          // nguá»“n Ä‘á»ƒ NULL khi táº¡o
                    ModelCode = l.ModelCode.Trim(), SpecCode = l.SpecCode, ColorCode = l.ColorCode,
                    Qty = l.Qty, DlvExpectedDate = l.DlvExpectedDate,
                    Price = l.Price, UnitPrice = l.UnitPrice ?? l.Price, VAT = l.VAT, AmountVAT = amountVat, TotalAmountAfterVAT = totalAfter,
                    ProductionYear = l.ProductionYear, OriginCar = l.OriginCar,   // #Round 110 Â§12
                    TotalMoney = l.TotalMoney ?? totalAfter, SeatNum = l.SeatNum,   // #Round 125 Â§12
                    CreatedDate = l.CreatedDate ?? DateTime.Now, CreatedBy = l.CreatedBy ?? whoCtr,   // #Round 128 Â§12
                    LogLUDateTime = DateTime.Now, LogLUBy = whoCtr,
                });

                // đŸ”´ #130 ghi lá»‹ch sá»­ dĂ²ng (`Dlr_ContractDtlHis`, Biz.HTC.WH.cs:93285-93305): snapshot dĂ²ng
                //    theo PHIĂN Báº¢N â€” mang `VersionDTimeCurr` báº±ng Ä‘Ăºng má»‘c cá»§a pháº§n Ä‘áº§u. KHĂ”NG cĂ³ cáº·p Old/New.
                //    `ContractUpdateType` Ä‘á»ƒ NULL vĂ¬ Ä‘Ă¢y lĂ  báº£n ghi lĂºc Táº O (chá»‰ hĂ m Sá»¬A má»›i truyá»n giĂ¡ trá»‹).
                db.DlrContractDtlHiss.Add(new DlrContractDtlHis
                {
                    OrgId = t.OrgId, VersionDTimeCurr = versionStamp,
                    DlrContractNo = c.DlrContractNo,
                    SpecCode = l.SpecCode, ModelCode = l.ModelCode.Trim(), ColorCode = l.ColorCode,
                    Qty = l.Qty,
                    ContractUpdateType = null,
                    UpdateBy = whoCtr, DlvExpectedDate = l.DlvExpectedDate,
                    LogLUDateTime = DateTime.Now, LogLUBy = whoCtr,
                });

                // đŸ”´ #129 Ná» DĂ’NG THEO Tá»ªNG XE sang `Dlr_ContractCar` (Biz.HTC.WH.cs:93240-93280) â€”
                //    báº£ng nĂ y CHá»ˆ cĂ³ á»Ÿ báº£n SellToDealer_New20230306 mĂ  WS 64-bit gá»i; báº£n 2018 (WS 32-bit) khĂ´ng cĂ³.
                //    Má»™t dĂ²ng Dtl cĂ³ Qty = 3 â‡’ sinh 3 dĂ²ng á»Ÿ Ä‘Ă¢y, `CtrCarId` = "<Sá»‘HÄ>.01/.02/.03" (2 chá»¯ sá»‘).
                for (var j = 1; j <= l.Qty; j++)
                    db.DlrContractCars.Add(new DlrContractCar
                    {
                        OrgId = t.OrgId, DlrContractNo = c.DlrContractNo,
                        CtrCarId = $"{c.DlrContractNo}.{ctrCarSeq++:00}",
                        SpecCode = l.SpecCode, ModelCode = l.ModelCode.Trim(), ColorCode = l.ColorCode,
                        UnitPrice = l.UnitPrice ?? l.Price,
                        DlvExpectedDate = l.DlvExpectedDate,
                        FlagCancel = "0", FlagDelivery = "0",   // TConst.Flag.Inactive
                        LogLUDateTime = DateTime.Now, LogLUBy = whoCtr,
                    });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrContractNo, c.CustomerName, c.SMCode, lines = lines.Count, c.ApprovedDate, c.ApprovedBy, c.CreatedDate, c.TotalAmount });
        }).RequireAuthorization();


        // ===== PHIáº¾U HUá»¶ há»£p Ä‘á»“ng bĂ¡n láº» (Dlr_ContractCancel + Dtl + Car) =====
        // Nguá»“n: `BizHTC.Contract.cs` â€” `Dlr_ContractCancel_SaveX_New20230306` (2375), ghi 3 báº£ng táº¡i
        // 2976 / 3010 / 3042; csproj `<Compile>` 110 â‡’ LIVE. md5 647641a1 khá»›p nguyĂªn file 2 mĂ¡y.
        // đŸ”´ Má» Má»I (#136): ba báº£ng nĂ y ghi báº±ng `insert into â€¦ select`, **KHĂ”NG qua `SaveData`** â‡’ lá»‡nh kiá»ƒm kĂª
        //    á»Ÿ #117 khĂ´ng báº¯t Ä‘Æ°á»£c. Má» `insertâ€¦select` cĂ³ **241 báº£ng chÆ°a port**.
        // đŸ”´ TWIN: cá»¥m `Dlr_ContractCancel_*` **chá»‰ cĂ³ á»Ÿ WS 64-bit**; WS 32-bit chá»‰ cĂ³ hĂ m cÅ©
        //    `ContractDealerContractCancel_New20181119` â†’ `_SaveX` (1726) **khĂ´ng ghi báº£ng `â€¦CancelCar`**.
        //    Ca thá»© NÄ‚M dáº¡ng "chá»‰ 64-bit", vĂ  láº·p Ä‘Ăºng máº«u #129: báº£n má»›i **ghi thĂªm cáº£ má»™t báº£ng**.
        // đŸ”´ `ContractCancelStatus` láº¥y tá»« `TConst.ContractCancelStatus` á»Ÿ **`Const.Main.DMS40.cs:140-145`**
        //    ("P"/"A"/"C") â€” háº±ng náº±m á»Ÿ file DMS40, khĂ´ng pháº£i `Const.Main.cs`.
        // đŸ”´ Huá»· á»Ÿ **Má»¨C Tá»ªNG XE**: `â€¦CancelCar.CtrCarId` trá» vá» dĂ²ng xe cá»§a há»£p Ä‘á»“ng gá»‘c (`Dlr_ContractCar`, #129),
        //    trong khi `â€¦CancelDtl` chá»‰ gá»™p nhĂ³m theo model.
        // ===== đŸ”´ #348 Sá»¬A Há»¢P Äá»’NG â‡’ TÄ‚NG PHIĂN Báº¢N (nÆ¡i `VersionDTimeOld` má»›i cĂ³ nghÄ©a) =====
        // Nguá»“n `BizHTC.RetailContract.cs:4951` ghi **bá»‘n** cá»™t thĂ nh má»™t cá»¥m, trong CĂ™NG má»™t láº§n lÆ°u:
        //   `VersionDTimeOld  = strVersionDtimeOld`   â† chĂ­nh lĂ  `VersionDTimeCurr` **trÆ°á»›c khi sá»­a**
        //   `VersionDTimeCurr = dtimeTDate` (`"yyyy-MM-dd HH:mm:ss"` â€” **giá»¯ GIĂ‚Y**)
        //   `VersionCount     = countVersion + 1`
        //   `VersionUpdateBy  = strPartnerUserCode`
        // â‡’ Nhá» cáº·p Old/Curr mĂ  dá»±ng láº¡i Ä‘Æ°á»£c **chuá»—i phiĂªn báº£n**; thiáº¿u `VersionDTimeOld` thĂ¬ má»—i báº£n chá»‰
        //   biáº¿t má»‘c cá»§a chĂ­nh nĂ³, **khĂ´ng ná»‘i Ä‘Æ°á»£c vá»›i báº£n trÆ°á»›c**.
        app.MapPost("/api/dlrcontracts/{no}/amend", async (string no, DlrContractAmendDto dto,
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_ContractDealerContractNotFound", no });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var prev = c.VersionDTimeCurr;
            c.VersionDTimeOld = prev;                 // má»‘c CÅ¨ = má»‘c hiá»‡n hĂ nh TRÆ¯á»C khi sá»­a
            c.VersionDTimeCurr = DateTime.Now;        // giá»¯ GIĂ‚Y, Ä‘Ăºng nguá»“n
            c.VersionCount = c.VersionCount + 1;
            c.VersionUpdateBy = who;

            // CĂ¡c trÆ°á»ng cho sá»­a â€” chá»‰ ghi khi client cĂ³ truyá»n (rá»—ng = GIá»® NGUYĂN).
            if (dto.BankCode is not null) c.BankCode = dto.BankCode;
            if (dto.SalesType is not null) c.SalesType = dto.SalesType;
            if (dto.SalesManCode is not null) c.SalesManCode = dto.SalesManCode;
            if (dto.TransactorCode is not null) c.TransactorCode = dto.TransactorCode;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                no, c.VersionCount, versionDTimeOld = c.VersionDTimeOld, versionDTimeCurr = c.VersionDTimeCurr,
                c.VersionUpdateBy,
                firstAmend = prev is null,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #348 CHá»T GIAO Dá»CH â€” báº­t `FlagDealFinish` =====
        // Nguá»“n `BizHTC.DealerSales.cs:8161` báº­t báº±ng SQL `update dc set dc.FlagDealFinish = '1'`
        //   (dáº¡ng ghi thá»© 4, lá»‡ #314 â€” mĂ¡y quĂ©t theo `["X"] =` khĂ´ng tháº¥y).
        // â ï¸ Cá» nĂ y **TĂCH KHá»I** `Status`: há»£p Ä‘á»“ng cĂ³ thá»ƒ Ä‘Ă£ duyá»‡t mĂ  giao dá»‹ch **chÆ°a** chá»‘t.
        app.MapPost("/api/dlrcontracts/{no}/dealfinish", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_ContractDealerContractNotFound", no });
            c.FlagDealFinish = "1";
            await db.SaveChangesAsync();
            return Results.Ok(new { no, c.FlagDealFinish, status = c.Status,
                note = "FlagDealFinish tĂ¡ch khá»i Status â€” duyá»‡t vĂ  chá»‘t giao dá»‹ch lĂ  hai viá»‡c." });
        }).RequireAuthorization();


        app.MapGet("/api/dlrcontractcancels", async (AppDbContext db, ITenantContext t, string? contractCNo, string? dealerCode, string? status) =>
        {
            var qy = db.DlrContractCancels.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(contractCNo)) qy = qy.Where(x => x.ContractCNo == contractCNo);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.ContractCancelStatus == status);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.ContractCNo, x.DealerCode, x.ContractCancelStatus, x.Remark,
                x.CreatedDate, x.CreatedBy, x.LUDateTime, x.LUBy, x.ApprovedDate, x.ApprovedBy,
                x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            var nos = items.Select(i => i.ContractCNo).ToList();
            var dtls = await db.DlrContractCancelDtls.Where(d => d.OrgId == t.OrgId && nos.Contains(d.ContractCNo))
                .Select(d => new
                {
                    d.ContractCNo, d.DlrContractNo, d.SpecCode, d.ModelCode, d.ColorCode,
                    d.ContractUpdateType, d.Qty, d.ContractCancelDtlStatus, d.Remark, d.LogLUDateTime, d.LogLUBy,
                }).ToListAsync();
            var cars = await db.DlrContractCancelCars.Where(c => c.OrgId == t.OrgId && nos.Contains(c.ContractCNo))
                .Select(c => new
                {
                    c.ContractCNo, c.DlrContractNo, c.SpecCode, c.ModelCode, c.ColorCode,
                    c.CtrCarId, c.DlvExpectedDate, c.CtrCType, c.CtrCTDNo, c.Remark, c.LogLUDateTime, c.LogLUBy,
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, details = dtls, cars });
        }).RequireAuthorization();


        app.MapPost("/api/dlrcontractcancels/save", async (DlrContractCancelSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.ContractCNo ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            if (no.Length < 1) return Results.BadRequest(new { error = "Sá»‘ phiáº¿u huá»· rá»—ng." });
            if (dealer.Length < 1) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });
            var head = await db.DlrContractCancels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractCNo == no);
            if (head is not null && head.ContractCancelStatus != "P")
                return Results.BadRequest(new { error = $"Phiáº¿u Ä‘ang '{head.ContractCancelStatus}', chá»‰ sá»­a Ä‘Æ°á»£c khi 'P'." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var isNew = head is null;
            if (isNew)
            {
                head = new DlrContractCancel
                {
                    OrgId = t.OrgId, ContractCNo = no, DealerCode = dealer,
                    ContractCancelStatus = "P", CreatedDate = now, CreatedBy = who,
                };
                db.DlrContractCancels.Add(head);
            }
            head!.Remark = dto.Remark;
            head.LUDateTime = now; head.LUBy = who;
            head.LogLUDateTime = now; head.LogLUBy = who;

            // Thay tháº¿ trá»n bá»™ dĂ²ng cá»§a phiáº¿u (nguá»“n xoĂ¡ rá»“i insert â€¦ select láº¡i).
            db.DlrContractCancelDtls.RemoveRange(
                await db.DlrContractCancelDtls.Where(d => d.OrgId == t.OrgId && d.ContractCNo == no).ToListAsync());

            foreach (var d in dto.Details ?? new())
                db.DlrContractCancelDtls.Add(new DlrContractCancelDtl
                {
                    OrgId = t.OrgId, ContractCNo = no, DlrContractNo = (d.DlrContractNo ?? "").Trim(),
                    SpecCode = d.SpecCode, ModelCode = d.ModelCode, ColorCode = d.ColorCode,
                    ContractUpdateType = d.ContractUpdateType, Qty = d.Qty,
                    ContractCancelDtlStatus = "P", Remark = d.Remark,
                    LogLUDateTime = now, LogLUBy = who,
                });

            // ===== đŸ”´ #5860 4 GUARD/SIDE-EFFECT thiáº¿u khi lÆ°u xe huá»·, Ä‘á»‘i chiáº¿u `Dlr_ContractCancel_SaveX_New20230306` =====
            // Nguá»“n (BizHTC.Contract.cs) check Tá»ªNG xe TRÆ¯á»C khi ghi, khĂ´ng pháº£i sau â€” port giá»¯ Ä‘Ăºng thá»© tá»±.
            var carsIn = dto.Cars ?? new();
            // 1) guard InvalidCtrCTDNo (2692-2706): má»—i dĂ²ng xe PHáº¢I chá»n LĂ½ do huá»·.
            var noReason = carsIn.FirstOrDefault(c => string.IsNullOrWhiteSpace(c.CtrCTDNo));
            if (noReason is not null)
                return Results.BadRequest(new { error = $"CarID há»£p Ä‘á»“ng {noReason.CtrCarId} chÆ°a chá»n LĂ½ do há»§y !" });
            // 2) CtrCType THáº¬T láº¥y tá»« Mst_CtrCancelTypeDtl theo CtrCTDNo (SQL "update t set t.CtrCType = mcctd.CtrCType", dĂ²ng 2791)
            //    â€” KHĂ”NG tin giĂ¡ trá»‹ CtrCType client tá»± gá»­i lĂªn (client chá»‰ gá»­i CtrCTDNo, CtrCType lĂ  tra cá»©u phĂ­a server).
            var ctdNos = carsIn.Select(c => (c.CtrCTDNo ?? "").Trim()).Distinct().ToList();
            var ctdMap = await db.CtrCancelTypeDtls.Where(x => x.OrgId == t.OrgId && ctdNos.Contains(x.CtrCTDNo))
                .ToDictionaryAsync(x => x.CtrCTDNo, x => x.CtrCancelTypeCode);
            // 3) guard RemarkInvalid (2786-2836): CtrCType (Ä‘Ă£ tra á»Ÿ bÆ°á»›c 2) = 'RC5' báº¯t buá»™c cĂ³ Remark.
            foreach (var c in carsIn)
            {
                var realCtrCType = ctdMap.TryGetValue((c.CtrCTDNo ?? "").Trim(), out var ctVal) ? ctVal : null;
                if (realCtrCType == "RC5" && string.IsNullOrWhiteSpace(c.Remark))
                    return Results.BadRequest(new { error = $"CarID há»£p Ä‘á»“ng '{c.CtrCarId}', cĂ³ MĂ£ lĂ½ do há»§y lĂ  'RC5' nĂªn cáº§n nháº­p Ghi chĂº há»§y!" });
            }
            // 4) guard Dlr_ContractCar_CheckDB (2678-2690): xe pháº£i Tá»’N Táº I, CHÆ¯A huá»· (FlagCancel<>'1'), CHÆ¯A giao (FlagDelivery<>'1').
            var carRows = new List<DlrContractCar>();
            foreach (var c in carsIn)
            {
                var carRow = await db.DlrContractCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                    && x.DlrContractNo == (c.DlrContractNo ?? "").Trim() && x.SpecCode == c.SpecCode
                    && x.ModelCode == c.ModelCode && x.ColorCode == c.ColorCode && x.CtrCarId == (c.CtrCarId ?? "").Trim());
                if (carRow is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y CarID '{c.CtrCarId}' trong há»£p Ä‘á»“ng '{c.DlrContractNo}'." });
                if (carRow.FlagCancel == "1") return Results.BadRequest(new { error = $"CarID '{c.CtrCarId}' Ä‘Ă£ bá»‹ huá»· trÆ°á»›c Ä‘Ă³." });
                if (carRow.FlagDelivery == "1") return Results.BadRequest(new { error = $"CarID '{c.CtrCarId}' Ä‘Ă£ giao, khĂ´ng huá»· Ä‘Æ°á»£c." });
                carRows.Add(carRow);
            }

            db.DlrContractCancelCars.RemoveRange(
                await db.DlrContractCancelCars.Where(c => c.OrgId == t.OrgId && c.ContractCNo == no).ToListAsync());
            foreach (var c in carsIn)
                db.DlrContractCancelCars.Add(new DlrContractCancelCar
                {
                    OrgId = t.OrgId, ContractCNo = no, DlrContractNo = (c.DlrContractNo ?? "").Trim(),
                    SpecCode = c.SpecCode, ModelCode = c.ModelCode, ColorCode = c.ColorCode,
                    CtrCarId = (c.CtrCarId ?? "").Trim(), DlvExpectedDate = c.DlvExpectedDate,
                    CtrCType = ctdMap.TryGetValue((c.CtrCTDNo ?? "").Trim(), out var ctSave) ? ctSave : null,  // DERIVED â€” khĂ´ng láº¥y tá»« client (2791)
                    CtrCTDNo = c.CtrCTDNo, Remark = c.Remark,
                    LogLUDateTime = now, LogLUBy = who,
                });
            await db.SaveChangesAsync();

            // đŸ”´ SIDE-EFFECT bá»‹ bá» sĂ³t (BizHTC.Contract.cs:3193-3242, "Upd: Dlr_ContractCar"): FlagCancel='1' trĂªn
            //    chĂ­nh xe vá»«a huá»·. ÄĂ‚Y má»›i lĂ  bÆ°á»›c biáº¿n xe "Ä‘Ă£ huá»·" tháº­t sá»± â€” thiáº¿u bÆ°á»›c nĂ y thĂ¬ khá»‘i #198 bĂªn dÆ°á»›i
            //    (DlrCtrStatus='F') gáº§n nhÆ° KHĂ”NG BAO GIá»œ kĂ­ch hoáº¡t vĂ¬ FlagCancel khĂ´ng bao giá» Ä‘á»•i khá»i "0".
            foreach (var carRow in carRows) { carRow.FlagCancel = "1"; carRow.LogLUDateTime = now; carRow.LogLUBy = who; }
            await db.SaveChangesAsync();

            // ===== đŸ”´ #198 SIDE-EFFECT bá»‹ bá» sĂ³t: Há»¢P Äá»’NG Tá»° CHUYá»‚N "HOĂ€N THĂ€NH" =====
            // Nguá»“n: `TERP.BizHTC/BizHTC.Contract.cs` â€” khá»‘i `// Upd: Dlr_Contract.DlrCtrStatus.` (3244-3298)
            //   náº±m BĂN TRONG `Dlr_ContractCancel_SaveX_New20230306` (2375).
            //   BÆ¯á»C 3B: md5 cáº£ file `647641a1`, md5 vĂ¹ng hĂ m 2375-3310 `6c93a6b1` â€” KHá»P 2 mĂ¡y.
            //
            // đŸ”´ `DlrCtrStatus = "F"` KHĂ”NG PHáº¢I má»™t hĂ nh Ä‘á»™ng ngÆ°á»i dĂ¹ng báº¥m: Ä‘Ă¢y lĂ  **chá»— DUY NHáº¤T** trong toĂ n
            //    `TERP.BizHTC` Ä‘áº·t giĂ¡ trá»‹ "F" (Ä‘Ă£ grep: 3282 lĂ  hit duy nháº¥t; cĂ¡c chá»— khĂ¡c chá»‰ Ä‘áº·t P/A/C).
            //    Há»£p Ä‘á»“ng tá»± "hoĂ n thĂ nh" khi lÆ°u phiáº¿u huá»· xe mĂ  SAU Ä‘Ă³ há»£p Ä‘á»“ng **khĂ´ng cĂ²n xe nĂ o chÆ°a xá»­ lĂ½**.
            //
            // Äiá»u kiá»‡n cá»§a nguá»“n, dá»‹ch tá»« 3 báº£ng táº¡m:
            //   `#tblDlr_Contract`        = cĂ¡c `DlrContractNo` xuáº¥t hiá»‡n trong DANH SĂCH XE cá»§a phiáº¿u vá»«a lÆ°u;
            //   `#tblDlr_Contract_NotUpd` = trong sá»‘ Ä‘Ă³, HÄ nĂ o CĂ’N Ă­t nháº¥t má»™t xe `FlagCancel <> '1'`
            //                               **vĂ ** `FlagDelivery <> '1'` (xe chÆ°a huá»· vĂ  cÅ©ng chÆ°a giao);
            //   `#tblDlr_Contract_Upd`    = pháº§n cĂ²n láº¡i â‡’ set `DlrCtrStatus = 'F'` + `LogLUBy`/`LogLUDateTime`.
            //   â‡’ Chá»‰ xĂ©t cĂ¡c HÄ CĂ“ Máº¶T trĂªn phiáº¿u nĂ y, khĂ´ng quĂ©t toĂ n báº£ng.
            var finishedContracts = new List<string>();
            var ctrNos = (dto.Cars ?? new()).Select(c => (c.DlrContractNo ?? "").Trim())
                                            .Where(x => x.Length > 0).Distinct().ToList();
            foreach (var ctrNo in ctrNos)
            {
                var stillOpen = await db.DlrContractCars.AnyAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == ctrNo
                                                                    && x.FlagCancel != "1" && x.FlagDelivery != "1");
                if (stillOpen) continue;
                var ctr = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == ctrNo);
                if (ctr is null) continue;
                ctr.Status = "F";                       // `TConst.DlrCtrStatus1.Finish`
                ctr.LogLUDateTime = now; ctr.LogLUBy = who;
                finishedContracts.Add(ctrNo);
            }
            if (finishedContracts.Count > 0) await db.SaveChangesAsync();

            return Results.Ok(new { no, created = isNew, details = (dto.Details ?? new()).Count,
                                    cars = (dto.Cars ?? new()).Count, finishedContracts });
        }).RequireAuthorization();


        // `ApproveMulti` / `CancelMulti` cá»§a nguá»“n â€” duyá»‡t/huá»· NHIá»€U phiáº¿u trong má»™t lá»‡nh.
        app.MapPost("/api/dlrcontractcancels/approvemulti", async (DlrContractCancelMultiDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await DlrCancelSetStatus(dto, "A", db, t, user)).RequireAuthorization();


        app.MapPost("/api/dlrcontractcancels/cancelmulti", async (DlrContractCancelMultiDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await DlrCancelSetStatus(dto, "C", db, t, user)).RequireAuthorization();


        // ===== #5828 XOĂ phiáº¿u huá»· há»£p Ä‘á»“ng bĂ¡n láº» â€” `FrmMngCancelRetailContract.btnDLDelete_Click` =====
        // Trace: cĂ¹ng biz `Dlr_ContractCancel_Save` (`BizHTC.Contract.cs:1587` â†’ `_SaveX_New20230306` :2375) Ä‘Ă£
        // port á»Ÿ `/save` phĂ­a trĂªn, nhÆ°ng gá»i vá»›i `strFlagIsDelete="1"` (khĂ¡c `/save` luĂ´n gá»i "0").
        // đŸ”´ PHĂT HIá»†N â€” `_SaveX` KHI `bIsDelete=true` THá»°C RA LUĂ”N Lá»–I SQL, KHĂ”NG BAO GIá»œ XOĂ ÄÆ¯á»¢C GĂŒ:
        //   Â· Báº£ng táº¡m `#input_Dlr_ContractCancel` CHá»ˆ Ä‘Æ°á»£c Táº O trong 2 khá»‘i `if (!bIsDelete)` (dĂ²ng 2515/2555)
        //     â€” khi `bIsDelete=true` cáº£ hai khá»‘i nĂ y bá»‹ Bá» QUA nĂªn báº£ng táº¡m nĂ y KHĂ”NG Há»€ tá»“n táº¡i.
        //   Â· Khá»‘i `#region // SaveDB: //// Clear All:` (dĂ²ng 2890-2968) â€” nÆ¡i THá»°C Sá»° xoĂ¡ 3 báº£ng
        //     `Dlr_ContractCancelCar`/`Dtl`/header â€” láº¡i KHĂ”NG cĂ³ guard `if (!bIsDelete)` bao ngoĂ i (cháº¡y
        //     VĂ” ÄIá»€U KIá»†N) vĂ  `inner join #input_Dlr_ContractCancel f` â€” tham chiáº¿u báº£ng táº¡m KHĂ”NG Tá»’N Táº I
        //     â‡’ SQL Server bĂ¡o lá»—i tháº­t `Invalid object name '#input_Dlr_ContractCancel'` má»—i láº§n gá»i.
        //   â‡’ NĂºt "XĂ³a Ä‘á» nghá»‹ há»§y" trĂªn mĂ n hĂ¬nh THáº¬T luĂ´n quÄƒng exception (`Util.ShowExceptionBox`), KHĂ”NG BAO
        //     GIá»œ xoĂ¡ Ä‘Æ°á»£c báº£n ghi nĂ o â€” Ä‘Ă¢y lĂ  bug nguá»“n CHÆ¯A Tá»ªNG hoáº¡t Ä‘á»™ng, khĂ´ng pháº£i lá»—i port.
        // Guard CHáº Y TRÆ¯á»C khi tá»›i Ä‘oáº¡n lá»—i (váº«n Ă¡p dá»¥ng Ä‘Ăºng, vĂ¬ cháº¡y sá»›m hÆ¡n khá»‘i crash):
        //   Â· KhĂ´ng tĂ¬m tháº¥y `ContractCNo` â†’ coi lĂ  thĂ nh cĂ´ng (nguá»“n `goto MyCodeLabel_Done` khi bIsDelete+not-found);
        //   Â· TĂ¬m tháº¥y nhÆ°ng `ContractCancelStatus = "A"` (Approved) â†’ lá»—i `Expected P or C` (dĂ²ng 2472-2483).
        //   Â· TĂ¬m tháº¥y vĂ  Ä‘ang "P"/"C" â†’ nguá»“n cháº¡y tiáº¿p tá»›i khá»‘i SQL luĂ´n lá»—i á»Ÿ trĂªn â‡’ port TĂI HIá»†N Ä‘Ăºng lá»—i
        //     tháº­t (KHĂ”NG bá»‹a logic xoĂ¡ thĂ nh cĂ´ng, vĂ¬ nguá»“n chÆ°a tá»«ng xoĂ¡ thĂ nh cĂ´ng á»Ÿ nhĂ¡nh nĂ y).
        app.MapPost("/api/dlrcontractcancels/{no}/delete", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var head = await db.DlrContractCancels.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractCNo == no);
            if (head is null) return Results.Ok(new { no, deleted = false, note = "KhĂ´ng tá»“n táº¡i â€” nguá»“n coi lĂ  thĂ nh cĂ´ng (no-op), khĂ´ng cĂ³ gĂ¬ Ä‘á»ƒ xoĂ¡." });
            if (head.ContractCancelStatus == "A")
                return Results.BadRequest(new { error = $"Phiáº¿u Ä‘ang 'A' (Ä‘Ă£ duyá»‡t) â€” chá»‰ xoĂ¡ Ä‘Æ°á»£c khi 'P' hoáº·c 'C'." });
            return Results.Problem(
                detail: "NGUá»’N THáº¬T luĂ´n lá»—i SQL á»Ÿ bÆ°á»›c nĂ y ('Invalid object name #input_Dlr_ContractCancel') â€” " +
                    "báº£ng táº¡m cáº§n Ä‘á»ƒ xoĂ¡ chá»‰ Ä‘Æ°á»£c táº¡o á»Ÿ nhĂ¡nh KHĂ”NG xoĂ¡; nĂºt 'XĂ³a Ä‘á» nghá»‹ há»§y' trĂªn WinForm chÆ°a " +
                    "tá»«ng hoáº¡t Ä‘á»™ng. Port tĂ¡i hiá»‡n Ä‘Ăºng lá»—i tháº­t, khĂ´ng bá»‹a logic xoĂ¡ thĂ nh cĂ´ng (#5828).",
                statusCode: 500, title: "Dlr_ContractCancel_Save(FlagIsDelete=1) luĂ´n lá»—i á»Ÿ nguá»“n");
        }).RequireAuthorization();


        // ===== Háº NG Má»¤C gĂ³i báº£o dÆ°á»¡ng (Mst_MaintainTaskItem) =====
        // Port 1:1 cá»¥m 4 hĂ m `_Create/_Update/_Delete/_Get_New20181119` (Biz.HTC.WH.cs:7236).
        // TWIN: cáº£ hai bit khá»›p hoĂ n toĂ n (5/5 hĂ m, ká»ƒ cáº£ `Mst_MaintainTask_Get` cá»§a báº£ng cha).
        // â ï¸ Báº£ng cha `Mst_MaintainTask` CHá»ˆ cĂ³ hĂ m `_Get` â‡’ danh má»¥c gĂ³i báº£o dÆ°á»¡ng do DBA náº¡p; chá»‰ háº¡ng má»¥c
        //    bĂªn trong má»›i sá»­a Ä‘Æ°á»£c qua á»©ng dá»¥ng.
        // #161 #B161 #Round161: 1:1 error codes & guards Mst_MaintainTaskItem + Â§12 audit fields
        app.MapGet("/api/maintaintaskitems", async (AppDbContext db, ITenantContext t, string? mtnTkCode, string? flagActive) =>
        {
            var qy = db.MstMaintainTaskItems.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(mtnTkCode)) qy = qy.Where(x => x.MtnTkCode == mtnTkCode);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var items = await qy.OrderBy(x => x.MtnTkCode).ThenBy(x => x.ViewIdx).Select(x => new
            {
                x.Id, x.MtnTkCode, x.MtnTkItemCode, x.MtnTkItemName, x.ViewIdx, x.FlagActive,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/maintaintaskitems/{mtnTkCode}/{mtnTkItemCode}", async (string mtnTkCode, string mtnTkItemCode, AppDbContext db, ITenantContext t) =>
        {
            var tk = (mtnTkCode ?? "").Trim();
            var item = (mtnTkItemCode ?? "").Trim();
            var row = await db.MstMaintainTaskItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MtnTkCode == tk && x.MtnTkItemCode == item);
            if (row is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMaintainTaskItemNotFound", mtnTkCode = tk, mtnTkItemCode = item });
            return Results.Ok(new
            {
                row.Id, row.MtnTkCode, row.MtnTkItemCode, row.MtnTkItemName, row.ViewIdx, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();

        app.MapPost("/api/maintaintaskitems", handleCreateMaintainTaskItem).RequireAuthorization();

        app.MapPost("/api/maintaintaskitems/create", handleCreateMaintainTaskItem).RequireAuthorization();

        app.MapPut("/api/maintaintaskitems/{mtnTkCode}/{mtnTkItemCode}", async (string mtnTkCode, string mtnTkItemCode, MaintainTaskItemDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await handleUpdateMaintainTaskItem(mtnTkCode, mtnTkItemCode, dto, db, t, user)).RequireAuthorization();

        app.MapPost("/api/maintaintaskitems/update", async (MaintainTaskItemDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
            await handleUpdateMaintainTaskItem(null, null, dto, db, t, user)).RequireAuthorization();


        app.MapPost("/api/maintaintaskitems/{mtnTkCode}/{mtnTkItemCode}/toggle", async (string mtnTkCode, string mtnTkItemCode, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var tk = (mtnTkCode ?? "").Trim();
            var item = (mtnTkItemCode ?? "").Trim();
            var row = await db.MstMaintainTaskItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MtnTkCode == tk && x.MtnTkItemCode == item);
            if (row is null)
                return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMaintainTaskItemNotFound", mtnTkCode = tk, mtnTkItemCode = item });

            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now;
            row.LogLUBy = actor;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.MtnTkCode, row.MtnTkItemCode, row.FlagActive,
                row.LogLUDateTime, row.LogLUBy, row.UpdatedAt
            });
        }).RequireAuthorization();

        app.MapDelete("/api/maintaintaskitems/{mtnTkCode}/{mtnTkItemCode}", async (string mtnTkCode, string mtnTkItemCode, AppDbContext db, ITenantContext t) =>
            await handleDeleteMaintainTaskItem((mtnTkCode ?? "").Trim(), (mtnTkItemCode ?? "").Trim(), db, t)).RequireAuthorization();

        app.MapPost("/api/maintaintaskitems/delete", async (MaintainTaskItemKeyDto dto, AppDbContext db, ITenantContext t) =>
            await handleDeleteMaintainTaskItem((dto.MtnTkCode ?? "").Trim(), (dto.MtnTkItemCode ?? "").Trim(), db, t)).RequireAuthorization();


        // ===== Cáº¤U HĂŒNH Ká»² BĂO CĂO káº¿ hoáº¡ch bĂ¡n láº» (St_SettingRptPlanRetail) =====
        // Port 1:1 `St_SettingRptPlanRetail_Create` (BizHTC.Report.cs:35073).
        // đŸ”´ Cá»¥m CHá»ˆ cĂ³ á»Ÿ WS 64-bit â€” ca thá»© TÆ¯ cĂ¹ng dáº¡ng (sau #131, #132, #133).
        // đŸ”´ `PlanTimes` Tá»° TÄ‚NG: nguá»“n láº¥y báº£n ghi má»›i nháº¥t cĂ¹ng `PlanMonth` (order by PlanTimes desc) rá»“i +1;
        //    chÆ°a cĂ³ báº£n nĂ o thĂ¬ "1" (dĂ²ng 35127-35145) â‡’ má»—i thĂ¡ng cĂ³ thá»ƒ chá»‘t káº¿ hoáº¡ch NHIá»€U Láº¦N, Ä‘Ă¡nh sá»‘ 1,2,3â€¦
        //    KHĂ”NG nháº­n `PlanTimes` tá»« client.
        // `ReportDate` lĂ  ngĂ y chá»‘t sá»‘ liá»‡u cá»§a láº§n Ä‘Ă³ â€” chĂ­nh lĂ  má»‘c mĂ  bĂ¡o cĂ¡o `Rpt_PlanRetail` (#100) dĂ¹ng.
        app.MapGet("/api/settingrptplanretail", async (AppDbContext db, ITenantContext t, string? planMonth, string? flagActive) =>
        {
            var qy = db.StSettingRptPlanRetails.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(planMonth)) qy = qy.Where(x => x.PlanMonth == planMonth);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var items = await qy.OrderByDescending(x => x.PlanMonth).ThenByDescending(x => x.Id).Select(x => new
            { x.PlanMonth, x.PlanTimes, x.ReportDate, x.FlagActive, x.CreateDTime, x.CreateBy, x.LogLUDateTime, x.LogLUBy })
            .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/settingrptplanretail/create", async (SettingRptPlanRetailDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var month = (dto.PlanMonth ?? "").Trim();
            if (month.Length < 1) return Results.BadRequest(new { error = "ThĂ¡ng káº¿ hoáº¡ch rá»—ng." });

            // đŸ”´ PlanTimes tá»± tÄƒng theo thĂ¡ng, Ä‘Ăºng nhÆ° nguá»“n: láº¥y báº£n má»›i nháº¥t cá»§a thĂ¡ng rá»“i +1; chÆ°a cĂ³ thĂ¬ "1".
            var last = await db.StSettingRptPlanRetails
                .Where(x => x.OrgId == t.OrgId && x.PlanMonth == month)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            var planTimes = "1";
            if (last is not null && int.TryParse(last.PlanTimes, out var n)) planTimes = (n + 1).ToString();

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            db.StSettingRptPlanRetails.Add(new StSettingRptPlanRetail
            {
                OrgId = t.OrgId, PlanMonth = month, PlanTimes = planTimes,
                ReportDate = dto.ReportDate,
                FlagActive = "1",
                CreateDTime = now, CreateBy = who, LogLUDateTime = now, LogLUBy = who,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { planMonth = month, planTimes, note = "PlanTimes do server tá»± tÄƒng theo thĂ¡ng, Ä‘Ăºng nhÆ° nguá»“n." });
        }).RequireAuthorization();


        // ===== Káº¾ HOáº CH Sáº¢N XUáº¤T THEO NGĂ€Y (WO_ScheduleDetailDate) â€” táº§ng thá»© BA cá»§a cá»¥m lá»‹ch SX =====
        // Nguá»“n: `BizHTC.WorkOrder.cs:563`, trong `WO_Schedule_Add_New20181115` (174).
        // TWIN: cáº£ hai bit khá»›p hoĂ n toĂ n (5/5 hĂ m). csproj `<Compile>` 134 â‡’ LIVE. md5 khá»›p nguyĂªn file 2 mĂ¡y.
        // đŸ”´ Port cÅ© má»›i cĂ³ HAI táº§ng: `WO_Schedule` (Ä‘áº§u) vĂ  `WO_ScheduleDetail` (theo model/spec/mĂ u, tá»•ng SL).
        //    Táº§ng nĂ y ráº£i káº¿ hoáº¡ch ra Tá»ªNG NGĂ€Y (`PlanDate` + `QtyPlan`) â€” thiáº¿u nĂ³ thĂ¬ chá»‰ biáº¿t tá»•ng,
        //    khĂ´ng biáº¿t káº¿ hoáº¡ch náº±m á»Ÿ ngĂ y nĂ o.
        // đŸ”´ Guard nguá»“n: `QtyPlan` Ă¢m â‡’ Lá»–I; `QtyPlan == 0` â‡’ `continue`, **KHĂ”NG ghi dĂ²ng** (dĂ²ng 544)
        //    â‡’ ngĂ y khĂ´ng cĂ³ káº¿ hoáº¡ch thĂ¬ KHĂ”NG tá»“n táº¡i dĂ²ng, chá»© khĂ´ng pháº£i dĂ²ng mang sá»‘ 0.
        // â ï¸ Cáº£ ba báº£ng cá»§a cá»¥m chá»‰ ghi `_dbMain`, KHĂ”NG cĂ³ `_dbWH` (561-564) â€” khĂ¡c Ä‘a sá»‘ cá»¥m khĂ¡c.
        app.MapGet("/api/woscheduledates", async (AppDbContext db, ITenantContext t, string? workOrderNo, DateTime? from, DateTime? to) =>
        {
            var qy = db.WoScheduleDetailDates.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(workOrderNo)) qy = qy.Where(x => x.WorkOrderNo == workOrderNo);
            if (from is not null) qy = qy.Where(x => x.PlanDate >= from);
            if (to is not null) qy = qy.Where(x => x.PlanDate <= to);
            var items = await qy.OrderBy(x => x.PlanDate).ThenBy(x => x.WorkOrderNo).Select(x => new
            {
                x.WorkOrderNo, x.SpecCode, x.ModelCode, x.ColorCode, x.PlanDate, x.QtyPlan, x.CreatedDate,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, totalQty = items.Sum(i => i.QtyPlan) });
        }).RequireAuthorization();


        app.MapPost("/api/woscheduledates/add", async (WoScheduleDateAddDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.WorkOrderNo) && r.PlanDate is not null).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Báº£ng káº¿ hoáº¡ch rá»—ng." });
            // đŸ”´ Guard nguá»“n: Ă¢m thĂ¬ lá»—i, báº±ng 0 thĂ¬ Bá» QUA (khĂ´ng ghi dĂ²ng).
            foreach (var r in rows)
                if ((r.QtyPlan ?? 0) < 0)
                    return Results.BadRequest(new { error = $"WorkOrder {r.WorkOrderNo} ngĂ y {r.PlanDate:yyyy-MM-dd}: QtyPlan Ă¢m." });

            var now = DateTime.Now;
            var added = 0; var skippedZero = 0;
            foreach (var r in rows)
            {
                if ((r.QtyPlan ?? 0) == 0) { skippedZero++; continue; }   // continue Ä‘Ăºng nhÆ° nguá»“n
                db.WoScheduleDetailDates.Add(new WoScheduleDetailDate
                {
                    OrgId = t.OrgId, CreatedDate = now, WorkOrderNo = r.WorkOrderNo!.Trim(),
                    SpecCode = r.SpecCode, ModelCode = r.ModelCode, ColorCode = r.ColorCode,
                    PlanDate = r.PlanDate!.Value, QtyPlan = r.QtyPlan!.Value,
                });
                added++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, skippedZero, note = "DĂ²ng cĂ³ QtyPlan = 0 bá»‹ bá» qua, Ä‘Ăºng nhÆ° nguá»“n." });
        }).RequireAuthorization();


        // #5620 â€” THIáº¾T Bá» kĂ¨m dĂ²ng hoĂ¡ Ä‘Æ¡n HTC (VAT_HTCInvoiceDeviceDetail) =====
        // Nguá»“n: `HDDTIntergration/BizHTC.HDDTIntergration.cs:4120-4140`.
        // đŸ”´ `SpecCode` cá»§a báº£ng nĂ y láº¥y tá»« cá»™t **`ActualSpec`** cá»§a báº£ng Ä‘áº§u vĂ o (dĂ²ng 4131) â€” tá»©c **spec THá»°C Táº¾
        //    cá»§a xe**, KHĂ”NG pháº£i spec khai trĂªn chá»©ng tá»«. Port theo pháº£n xáº¡ "SpecCode â† SpecCode" lĂ  ghi sai dá»¯ liá»‡u.
        // KhoĂ¡ dĂ²ng = bá»™ (HTCInvoiceCode, VIN, DeviceCode): má»™t xe trĂªn hoĂ¡ Ä‘Æ¡n kĂ¨m Ä‘Æ°á»£c nhiá»u thiáº¿t bá»‹.
        // đŸ”´ Guard THIáº¾U, bá»• sung: nguá»“n ghi cĂ¡c dĂ²ng nĂ y NGAY TRONG cĂ¹ng giao dá»‹ch Táº O hoĂ¡ Ä‘Æ¡n (`VAT_HTCInvoice`
        //    luĂ´n tá»“n táº¡i theo cáº¥u trĂºc hĂ m) â€” route Mini lĂ  endpoint Äá»˜C Láº¬P (gá»i riĂªng sau khi táº¡o hoĂ¡ Ä‘Æ¡n),
        //    thiáº¿u guard `HTCInvoiceCode` pháº£i tá»“n táº¡i â‡’ cĂ³ thá»ƒ táº¡o dĂ²ng thiáº¿t bá»‹ Má»’ CĂ”I náº¿u gá»i sai mĂ£.
        app.MapGet("/api/invoicedevicedetails", async (AppDbContext db, ITenantContext t, string? htcInvoiceCode, string? vin) =>
        {
            var qy = db.VatHtcInvoiceDeviceDetails.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(htcInvoiceCode)) qy = qy.Where(x => x.HTCInvoiceCode == htcInvoiceCode);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(x => x.VIN == vin);
            var items = await qy.OrderBy(x => x.HTCInvoiceCode).ThenBy(x => x.VIN).ThenBy(x => x.DeviceCode)
                .Select(x => new
                {
                    x.HTCInvoiceCode, x.VIN, x.SpecCode, x.DeviceTypeCode, x.DeviceCode,
                    x.EffectiveDate, x.LogLUDateTime, x.LogLUBy,
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/invoicedevicedetails/save", async (InvoiceDeviceSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // #5620
            var code = (dto.HTCInvoiceCode ?? "").Trim();
            if (code.Length < 1) return Results.BadRequest(new { error = "MĂ£ hoĂ¡ Ä‘Æ¡n HTC rá»—ng." });
            if (!await db.VatHtcInvoices.AnyAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code))
                return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y hoĂ¡ Ä‘Æ¡n HTC {code}." });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.VIN) && !string.IsNullOrWhiteSpace(r.DeviceCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Báº£ng thiáº¿t bá»‹ rá»—ng." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var saved = 0;
            foreach (var r in rows)
            {
                var vin = r.VIN!.Trim().ToUpperInvariant();
                var dev = r.DeviceCode!.Trim();
                var row = await db.VatHtcInvoiceDeviceDetails
                    .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code && x.VIN == vin && x.DeviceCode == dev);
                if (row is null)
                {
                    row = new VatHtcInvoiceDeviceDetail { OrgId = t.OrgId, HTCInvoiceCode = code, VIN = vin, DeviceCode = dev };
                    db.VatHtcInvoiceDeviceDetails.Add(row);
                }
                // đŸ”´ SpecCode láº¥y tá»« ActualSpec, Ä‘Ăºng nhÆ° nguá»“n.
                row.SpecCode = r.ActualSpec;
                row.DeviceTypeCode = r.DeviceTypeCode;
                row.EffectiveDate = r.EffectiveDate;
                row.LogLUDateTime = now; row.LogLUBy = who;
                saved++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { htcInvoiceCode = code, saved });
        }).RequireAuthorization();


        // ===== Lá»CH Sá»¬ NGHá»ˆ VIá»†C cá»§a nhĂ¢n viĂªn bĂ¡n hĂ ng (Mst_SalesManHistoryInactive) =====
        // Nguá»“n: `Biz.HTC.WH.cs:19236`, ghi **bĂªn trong** `Mst_SalesMan_Update_New20230306` (18505).
        // đŸ”´ Báº£ng KHĂ”NG cĂ³ hĂ m riĂªng â€” chá»‰ Ä‘Æ°á»£c ghi nhÆ° **tĂ¡c dá»¥ng phá»¥ cá»§a lá»‡nh Sá»¬A nhĂ¢n viĂªn**: khi NVBH bá»‹ cho
        //    nghá»‰, nguá»“n chá»¥p nguyĂªn tráº¡ng há»“ sÆ¡ sang Ä‘Ă¢y. Tra báº±ng danh sĂ¡ch WS sáº½ khĂ´ng tháº¥y; pháº£i tra `SaveData`.
        // đŸ”´ `SMFlagActive` láº¥y tá»« `Mst_SalesMan.FlagActive` (Äá»”I TĂN khi sang báº£ng lá»‹ch sá»­).
        // đŸ”´ `IdentityCardNo`/`SMEndDate`/`SMReason`/`SMDesc` lĂ  **dá»¯ liá»‡u Má»I** do lá»‡nh sá»­a truyá»n vĂ o;
        //    pháº§n cĂ²n láº¡i lĂ  áº£nh chá»¥p há»“ sÆ¡ cÅ©.
        app.MapGet("/api/salesmaninactivehistory", async (AppDbContext db, ITenantContext t, string? smCode, string? dealerCode) =>
        {
            var qy = db.SalesManHistoryInactives.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(smCode)) qy = qy.Where(x => x.SMCode == smCode);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.SMCode, x.SMHyundaiCode, x.DealerCode, x.SMStatus, x.IdentityCardNo, x.SMFlagActive,
                x.SMStartDate, x.SMEndDate, x.SMReason, x.SMDesc, x.InactiveDateTime, x.InactiveBy,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== đŸ”´ #5872 Lá»CH Sá»¬ CĂ”NG TĂC (`FrmQuanLyLSCongTac`) â€” `SalesMan_HistoryGet` =====
        // Nguá»“n: `SalesMan_HistoryGetX_New20230306` (`Biz.HTC.WH.cs:18168`, LIVE â€” báº£n `SalesMan_HistoryGet`
        // khĂ´ng háº­u tá»‘ chá»‰ lĂ  vá» bá»c). KHĂC `/api/salesmaninactivehistory` (#chá»‰ ná»­a dÆ°á»›i cá»§a UNION): nguá»“n
        // UNION HAI nhĂ¡nh â€” (1) `Mst_SalesMan` (nhĂ¢n viĂªn ÄANG lĂ m, SMStartDate/SMEndDate = StartDate/EndDate
        // cá»§a chĂ­nh há»“ sÆ¡) VĂ€ (2) `Mst_SalesManHistoryInactive` JOIN `Mst_SalesMan` láº¥y tĂªn/loáº¡i (nhĂ¢n viĂªn ÄĂƒ
        // nghá»‰). Route cÅ© (#...) chá»‰ cĂ³ nhĂ¡nh (2) â€” route nĂ y Má»I, UNION Ä‘á»§ cáº£ hai, Ä‘Ăºng tĂªn hĂ m nguá»“n.
        // đŸ”´ Lá»c: `SMHyundaiCode`/`DealerCode` khá»›p CHĂNH XĂC; `SMName` LIKE; 4 má»‘c ngĂ y Ä‘á»u dáº¡ng khoáº£ng
        // (`>=`/`<=`), Ă¡p dá»¥ng CHUNG cho cáº£ hai nhĂ¡nh.
        // đŸ“Œ `strFt_RecordStart`/`strFt_RecordCount` Ä‘Æ°á»£c TRUYá»€N XUá»NG build SQL (`nFilterRecordStart/End`)
        // nhÆ°ng KHĂ”NG há» dĂ¹ng trong WHERE hay `ROW_NUMBER()` nĂ o â€” tham sá»‘ CHáº¾T (há» #410). Port KHĂ”NG bá»‹a phĂ¢n
        // trang mĂ  nguá»“n khĂ´ng thá»±c sá»± cĂ³ â€” tráº£ toĂ n bá»™ (giá»›i háº¡n 500 Ä‘á»ƒ an toĂ n, khĂ´ng pháº£i 1:1 phĂ¢n trang).
        app.MapGet("/api/salesmanhistory", async (AppDbContext db, ITenantContext t,
            string? smHyundaiCode, string? dealerCode, string? smName,
            DateTime? smStartDateFrom, DateTime? smStartDateTo, DateTime? smEndDateFrom, DateTime? smEndDateTo) =>
        {
            bool MatchName(string? name) => string.IsNullOrWhiteSpace(smName) || (name ?? "").Contains(smName!);
            bool MatchStart(DateTime? d) => (smStartDateFrom is null || (d != null && d >= smStartDateFrom))
                                          && (smStartDateTo is null || (d != null && d <= smStartDateTo));
            bool MatchEnd(DateTime? d) => (smEndDateFrom is null || (d != null && d >= smEndDateFrom))
                                        && (smEndDateTo is null || (d != null && d <= smEndDateTo));
            // Nguá»“n: "'@x' = N'' or ..." tá»©c CHÆ¯A truyá»n má»‘c thĂ¬ KHĂ”NG lá»c theo má»‘c Ä‘Ă³ â€” nhÆ°ng Ä‘Ă£ truyá»n thĂ¬ dĂ²ng
            // NULL bá»‹ loáº¡i (so sĂ¡nh NULL vá»›i má»‘c luĂ´n false trong SQL) â€” giá»¯ Ä‘Ăºng báº±ng kiá»ƒm tra d != null á»Ÿ trĂªn.

            var activeQ = db.SalesMen.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(smHyundaiCode)) activeQ = activeQ.Where(x => x.SMHyundaiCode == smHyundaiCode);
            if (!string.IsNullOrWhiteSpace(dealerCode)) activeQ = activeQ.Where(x => x.DealerCode == dealerCode);
            var activeRows = (await activeQ.AsNoTracking().ToListAsync())
                .Where(x => MatchName(x.SalesManName) && MatchStart(x.StartDate) && MatchEnd(x.EndDate))
                .Select(x => new { x.SalesManCode, SMStartDate = x.StartDate, SMEndDate = x.EndDate, x.SMHyundaiCode,
                    SMName = x.SalesManName, x.SMReason, x.SMDesc, x.DealerCode, SMType = x.SalesType });

            var inactiveQ = db.SalesManHistoryInactives.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(smHyundaiCode)) inactiveQ = inactiveQ.Where(x => x.SMHyundaiCode == smHyundaiCode);
            if (!string.IsNullOrWhiteSpace(dealerCode)) inactiveQ = inactiveQ.Where(x => x.DealerCode == dealerCode);
            var inactiveRaw = await inactiveQ.AsNoTracking().ToListAsync();
            var smCodes = inactiveRaw.Select(x => x.SMCode).Distinct().ToList();
            var nameTypeByCode = await db.SalesMen.Where(x => x.OrgId == t.OrgId && smCodes.Contains(x.SalesManCode))
                .Select(x => new { x.SalesManCode, x.SalesManName, x.SalesType }).ToDictionaryAsync(x => x.SalesManCode);
            var inactiveRows = inactiveRaw
                .Select(x => new { x, nt = nameTypeByCode.TryGetValue(x.SMCode, out var v) ? v : null })
                .Where(x => MatchName(x.nt?.SalesManName) && MatchStart(x.x.SMStartDate) && MatchEnd(x.x.SMEndDate))
                .Select(x => new { SalesManCode = x.x.SMCode, x.x.SMStartDate, x.x.SMEndDate, x.x.SMHyundaiCode,
                    SMName = x.nt?.SalesManName, x.x.SMReason, x.x.SMDesc, x.x.DealerCode, SMType = x.nt?.SalesType });

            var items = activeRows.Concat(inactiveRows).Take(500).ToList();
            return Results.Ok(new { count = items.Count, items,
                unionNote = "Nguon UNION Mst_SalesMan (dang lam) + Mst_SalesManHistoryInactive JOIN Mst_SalesMan lay ten/loai (da nghi) - route /api/salesmaninactivehistory chi la NUA DUOI cua UNION nay." });
        }).RequireAuthorization();


        // Cho nghá»‰ viá»‡c: chá»¥p há»“ sÆ¡ hiá»‡n táº¡i sang báº£ng lá»‹ch sá»­ rá»“i háº¡ cá» hoáº¡t Ä‘á»™ng â€” Ä‘Ăºng thá»© tá»± cá»§a nguá»“n.
        app.MapPost("/api/salesmen/inactivate", async (SalesManInactivateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.SMCode ?? "").Trim();
            var sm = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == code);
            if (sm is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ nhĂ¢n viĂªn bĂ¡n hĂ ng {code}." });

            db.SalesManHistoryInactives.Add(new SalesManHistoryInactive
            {
                OrgId = t.OrgId,
                // --- áº£nh chá»¥p há»“ sÆ¡ hiá»‡n táº¡i ---
                SMCode = sm.SalesManCode, DealerCode = sm.DealerCode, SMStatus = sm.Status,
                SMFlagActive = sm.Status,          // nguá»“n chĂ©p tá»« FlagActive cá»§a báº£ng nhĂ¢n viĂªn
                SMStartDate = dto.SMStartDate,
                // --- dá»¯ liá»‡u Má»I cá»§a láº§n cho nghá»‰ nĂ y ---
                IdentityCardNo = dto.IdentityCardNo,
                SMEndDate = dto.SMEndDate, SMReason = (dto.SMReason ?? "").Trim(), SMDesc = (dto.SMDesc ?? "").Trim(),
                InactiveDateTime = DateTime.Now,
                InactiveBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system",
            });
            sm.Status = "0";                        // háº¡ cá» hoáº¡t Ä‘á»™ng sau khi Ä‘Ă£ chá»¥p lá»‹ch sá»­
            await db.SaveChangesAsync();
            return Results.Ok(new { smCode = code, inactivated = true });
        }).RequireAuthorization();


        // ===== BA báº£ng FILE ÄĂNH KĂˆM: giao dá»‹ch bĂ¡n láº» Â· thÆ° báº£o lĂ£nh Â· giao dá»‹ch ngĂ¢n hĂ ng =====
        // `DLS_DealAttachFile` (Biz.HTC.WH.cs:94717, `DealerSalesDealUpdateAttachFileMulti` â€” **chá»‰ WS 64-bit**),
        // `Pmt_GuaranteeAttachFile` (TCFIntergration/BizHTC.TCFIntergration.cs:1403),
        // `RQ_BankingTransAttachFile` (BankIntergration/BizHTC.VietinBank.cs:1125).
        // đŸ”´ Ba báº£ng cĂ¹ng vai trĂ² nhÆ°ng **má»—i báº£ng má»™t TIá»€N Tá» Cá»˜T riĂªng**: `Dlsâ€¦` / `Grtâ€¦` / `BkTransâ€¦`
        //    â‡’ khĂ´ng dĂ¹ng chung entity/DTO Ä‘Æ°á»£c, vĂ  khi import dá»¯ liá»‡u tháº­t pháº£i map tá»«ng báº£ng má»™t.
        // đŸ”´ Chá»‰ `Pmt_GuaranteeAttachFile` cĂ³ `FileSizeInBytes`; chá»‰ `RQ_BankingTransAttachFile` cĂ³
        //    `FlagPush`/`FlagDlrCtr`. KhoĂ¡ dĂ²ng cá»§a cáº£ ba Ä‘á»u lĂ  cáº·p (`Sá»‘Chá»©ngTá»«`, `FileIndex`).
        // â ï¸ Hai báº£ng sau **khĂ´ng WS nĂ o gá»i trá»±c tiáº¿p** â€” ghi bĂªn trong luá»“ng tĂ­ch há»£p TCF / VietinBank;
        //    cáº£ hai file Ä‘á»u `<Compile>` trong csproj (328 vĂ  311) â‡’ LIVE.
        // â ï¸ Cáº£ ba Ä‘á»u ghi `_dbMain` + `_dbWH`, dĂ²ng `_dbWH` khĂ´ng bá»‹ comment.
        app.MapGet("/api/dealattachfiles", async (AppDbContext db, ITenantContext t, string? dealNo) =>
        {
            var qy = db.DlsDealAttachFiles.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) qy = qy.Where(x => x.DealNo == dealNo);
            var items = await qy.OrderBy(x => x.DealNo).ThenBy(x => x.FileIndex).Select(x => new
            { x.DealNo, x.FileIndex, x.DlsFilePath, x.DlsFileName, x.DlsFileType, x.DlsRemark, x.LogLUDateTime, x.LogLUBy })
            .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // `UpdateMulti` â€” nguá»“n nháº­n Báº¢NG nhiá»u dĂ²ng, upsert theo cáº·p (DealNo, FileIndex).
        app.MapPost("/api/dealattachfiles/updatemulti", async (DealAttachSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.DealNo ?? "").Trim();
            if (no.Length < 1) return Results.BadRequest(new { error = "Sá»‘ giao dá»‹ch rá»—ng." });
            var rows = dto.Files ?? new();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var saved = 0;
            foreach (var f in rows)
            {
                var idx = f.FileIndex ?? 0;
                var row = await db.DlsDealAttachFiles.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no && x.FileIndex == idx);
                if (row is null) { row = new DlsDealAttachFile { OrgId = t.OrgId, DealNo = no, FileIndex = idx }; db.DlsDealAttachFiles.Add(row); }
                row.DlsFilePath = f.FilePath; row.DlsFileName = f.FileName;
                row.DlsFileType = f.FileType; row.DlsRemark = f.Remark;
                row.LogLUDateTime = now; row.LogLUBy = who;
                saved++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { dealNo = no, saved });
        }).RequireAuthorization();


        app.MapGet("/api/guaranteeattachfiles", async (AppDbContext db, ITenantContext t, string? guaranteeNo) =>
        {
            // #5572
            var qy = db.PmtGuaranteeAttachFiles.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) qy = qy.Where(x => x.GuaranteeNo == guaranteeNo);
            var items = await qy.OrderBy(x => x.GuaranteeNo).ThenBy(x => x.FileIndex).Select(x => new
            { x.GuaranteeNo, x.FileIndex, x.GrtFilePath, x.GrtFileName, x.FileSizeInBytes, x.GrtFileRemark, x.LogLUDateTime, x.LogLUBy })
            .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #5572 â€” PaymentGuarantee_SaveFile (BizHTC.TCFIntergration.cs:4843, WSHTC.asmx.cs:9241, 1 overload
        // duy nháº¥t khĂ´ng háº­u tá»‘ _NewYYYYMMDD â€” hiáº¿m nhÆ°ng cĂ³ tháº­t). Nguá»“n:
        //  1) myPayment_CheckGuarantee báº¯t buá»™c GuaranteeNo PHáº¢I Tá»’N Táº I trong Pmt_Guarantee (khĂ´ng check status).
        //  2) Tá»«ng dĂ²ng báº¯t buá»™c GrtFilePath/GrtFileName khĂ´ng rá»—ng, FileSizeInBytes > 0 (else throw).
        //  3) RBAC+tráº¡ng thĂ¡i lá»‡ch nhau giá»¯a THĂM vĂ  XOĂ, chá»‰ Ă¡p cho Ä‘áº¡i lĂ½ (FlagDirect inactive â€” HTC-direct
        //     luĂ´n Ä‘Æ°á»£c phĂ©p cáº£ hai): THĂM cáº§n GuaranteeStatus âˆˆ {A,P}; XOĂ cáº§n GuaranteeStatus = P.
        //  4) Diff THĂM/XOĂ theo khoĂ¡ GrtFileName (khĂ´ng pháº£i FileIndex) so vá»›i dá»¯ liá»‡u Ä‘ang cĂ³ trong DB.
        //  5) SaveDB lĂ  REPLACE-ALL: xoĂ¡ sáº¡ch rá»“i insert láº¡i toĂ n bá»™ danh sĂ¡ch gá»­i lĂªn â€” KHĂ”NG pháº£i upsert theo
        //     FileIndex (cÅ© port SAI chá»— nĂ y: dĂ¹ng FileIndex client gá»­i lĂ m khoĂ¡, khĂ´ng bao giá» xoĂ¡ dĂ²ng bá»‹ bá»).
        //  6) FileIndex do SERVER tá»± Ä‘Ă¡nh sá»‘ láº¡i theo thá»© tá»± máº£ng gá»­i lĂªn (i+1), bá» qua FileIndex client gá»­i.
        // KHĂ”NG port: giá»›i háº¡n tá»•ng dung lÆ°á»£ng 5MB (toĂ n bá»™ khá»‘i "PortCheck Total size <= 5MB" bá»‹ COMMENT
        // TRONG NGUá»’N â€” dĂ²ng cháº¿t, khĂ´ng pháº£i quy táº¯c Ä‘ang cháº¡y) vĂ  logic di chuyá»ƒn/Ä‘á»•i tĂªn file váº­t lĂ½ trĂªn Ä‘Ä©a
        // (chi tiáº¿t háº¡ táº§ng lÆ°u trá»¯ gá»‘c, khĂ´ng Ă¡p dá»¥ng cho kiáº¿n trĂºc Mini).
        app.MapPost("/api/guaranteeattachfiles/save", async (GuaranteeAttachSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            var no = (dto.GuaranteeNo ?? "").Trim();
            if (no.Length < 1) return Results.BadRequest(new { error = "Sá»‘ báº£o lĂ£nh rá»—ng." });
            var grt = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GuaranteeNo == no);
            if (grt is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y báº£o lĂ£nh {no}." });

            var files = dto.Files ?? new();
            foreach (var f in files)
            {
                if (string.IsNullOrWhiteSpace(f.FilePath)) return Results.BadRequest(new { error = "CĂ³ file thiáº¿u Ä‘Æ°á»ng dáº«n (GrtFilePath)." });
                if (string.IsNullOrWhiteSpace(f.FileName)) return Results.BadRequest(new { error = "CĂ³ file thiáº¿u tĂªn (GrtFileName)." });
                if ((f.FileSizeInBytes ?? 0) <= 0) return Results.BadRequest(new { error = $"File {f.FileName} cĂ³ kĂ­ch thÆ°á»›c khĂ´ng há»£p lá»‡." });
            }

            var existing = await db.PmtGuaranteeAttachFiles.Where(x => x.OrgId == t.OrgId && x.GuaranteeNo == no).ToListAsync();
            var existingNames = existing.Select(x => x.GrtFileName).ToHashSet();
            var incomingNames = files.Select(f => f.FileName!).ToHashSet();
            var addingCount = incomingNames.Except(existingNames).Count();
            var deletingCount = existingNames.Except(incomingNames).Count();

            if ((flagDirect ?? "").Trim() == "0")
            {
                if (addingCount > 0 && grt.Status != "A" && grt.Status != "P")
                    return Results.BadRequest(new { error = $"Báº£o lĂ£nh Ä‘ang '{grt.Status}', Ä‘áº¡i lĂ½ chá»‰ Ä‘Æ°á»£c thĂªm file khi 'A' hoáº·c 'P'." });
                if (deletingCount > 0 && grt.Status != "P")
                    return Results.BadRequest(new { error = $"Báº£o lĂ£nh Ä‘ang '{grt.Status}', Ä‘áº¡i lĂ½ chá»‰ Ä‘Æ°á»£c xoĂ¡ file khi 'P'." });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            db.PmtGuaranteeAttachFiles.RemoveRange(existing);
            var idx = 0;
            foreach (var f in files)
                db.PmtGuaranteeAttachFiles.Add(new PmtGuaranteeAttachFile
                {
                    OrgId = t.OrgId, GuaranteeNo = no, FileIndex = ++idx,
                    GrtFilePath = f.FilePath, GrtFileName = f.FileName,
                    FileSizeInBytes = f.FileSizeInBytes, GrtFileRemark = f.Remark,
                    LogLUDateTime = now, LogLUBy = who,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { guaranteeNo = no, saved = files.Count, added = addingCount, deleted = deletingCount });
        }).RequireAuthorization();


        app.MapGet("/api/bankingtransattachfiles", async (AppDbContext db, ITenantContext t, string? transNo, string? flagPush) =>
        {
            var qy = db.RqBankingTransAttachFiles.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(transNo)) qy = qy.Where(x => x.RQ_BankingTransNo == transNo);
            if (!string.IsNullOrWhiteSpace(flagPush)) qy = qy.Where(x => x.FlagPush == flagPush);
            var items = await qy.OrderBy(x => x.RQ_BankingTransNo).ThenBy(x => x.FileIndex).Select(x => new
            { x.RQ_BankingTransNo, x.FileIndex, x.BkTransFileType, x.BkTransFilePath, x.BkTransFileName,
              x.FlagPush, x.FlagDlrCtr, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // đŸ”´ Nguá»“n Ä‘áº·t `FlagPush = TConst.Flag.Active` ("1") cho Má»ŒI dĂ²ng ngay trÆ°á»›c khi lÆ°u (VietinBank.cs:1119-1121)
        //    â€” tá»©c lÆ°u á»Ÿ Ä‘Ă¢y Ä‘á»“ng nghÄ©a "Ä‘Ă£ Ä‘áº©y sang ngĂ¢n hĂ ng". Port giá»¯ nguyĂªn, khĂ´ng nháº­n cá» nĂ y tá»« client.
        app.MapPost("/api/bankingtransattachfiles/save", async (BankingTransAttachSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.RQ_BankingTransNo ?? "").Trim();
            if (no.Length < 1) return Results.BadRequest(new { error = "Sá»‘ giao dá»‹ch ngĂ¢n hĂ ng rá»—ng." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var saved = 0;
            foreach (var f in dto.Files ?? new())
            {
                var idx = f.FileIndex ?? 0;
                var row = await db.RqBankingTransAttachFiles.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no && x.FileIndex == idx);
                if (row is null) { row = new RqBankingTransAttachFile { OrgId = t.OrgId, RQ_BankingTransNo = no, FileIndex = idx }; db.RqBankingTransAttachFiles.Add(row); }
                row.BkTransFileType = f.FileType; row.BkTransFilePath = f.FilePath; row.BkTransFileName = f.FileName;
                row.FlagPush = "1";                 // nguá»“n Ă©p Flag.Active cho má»i dĂ²ng
                row.FlagDlrCtr = f.FlagDlrCtr;
                row.LogLUDateTime = now; row.LogLUBy = who;
                saved++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { transNo = no, saved, note = "FlagPush Ä‘Æ°á»£c Ä‘áº·t '1' cho má»i dĂ²ng, Ä‘Ăºng nhÆ° nguá»“n." });
        }).RequireAuthorization();


        // ===== Tá»’N KHO Tá»I THIá»‚U theo dĂ²ng xe (Mst_MinInventory) =====
        // Port 1:1 cá»¥m 4 hĂ m: `_CreateMulti_New20210604` (Biz.HTC.WH.cs:201728) / `_Update_New20210605` /
        // `_Delete_New20210605` (202688) / `_Get_New20210605`.
        // đŸ”´ CA TWIN KIá»‚U Má»I: cá»¥m nĂ y **CHá»ˆ cĂ³ á»Ÿ WS 64-bit**; WS 32-bit KHĂ”NG cĂ³ hĂ m nĂ o (mĂ n thĂªm nÄƒm 2021,
        //    sau khi báº£n 32-bit ngá»«ng cáº­p nháº­t). KhĂ´ng pháº£i "hai bit hai báº£n" nhÆ° #118/#124/#127/#129.
        // đŸ”´ `CreateMulti` ghi báº±ng `insert â€¦ select from #tbl_*` chá»© KHĂ”NG qua `SaveData` â‡’ náº¿u chá»‰ tra
        //    báº£ng báº±ng `SaveData("â€¦")` sáº½ khĂ´ng tháº¥y hĂ m táº¡o. ÄĂ¢y lĂ  lĂ½ do báº£ng suĂ½t bá»‹ bá» sĂ³t.
        app.MapGet("/api/mininventories", async (AppDbContext db, ITenantContext t, string? specCode, string? modelCode, string? flagActive) =>
        {
            var qy = db.MstMinInventories.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(specCode)) qy = qy.Where(x => x.SpecCode == specCode);
            if (!string.IsNullOrWhiteSpace(modelCode)) qy = qy.Where(x => x.ModelCode == modelCode);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var items = await qy.OrderBy(x => x.ModelCode).ThenBy(x => x.SpecCode).Select(x => new
            { x.Id, x.SpecCode, x.ModelCode, x.QtyInv, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mininventories/{specCode}", async (string specCode, AppDbContext db, ITenantContext t) =>
        {
            var spec = (specCode ?? "").Trim();
            var row = await db.MstMinInventories.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMinInventoryNotFound", specCode = spec });
            return Results.Ok(new { row.Id, row.SpecCode, row.ModelCode, row.QtyInv, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // `CreateMulti` â€” nguá»“n nháº­n Báº¢NG nhiá»u dĂ²ng trong má»™t lá»‡nh.
        app.MapPost("/api/mininventories/createmulti", async (MinInventoryCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.Mst_MinInventory_CreateMulti_TableBlank", message = "Báº£ng Ä‘áº§u vĂ o rá»—ng." });
            var rows = dto.Rows.ToList();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var seen = new HashSet<string>();
            foreach (var r in rows)
            {
                var spec = (r.SpecCode ?? "").Trim();
                if (spec.Length == 0)
                    return Results.BadRequest(new { error = "ErrHTC.Mst_MinInventory_CreateMulti_InvalidSpecCode", message = "MĂ£ spec khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
                if (string.IsNullOrWhiteSpace(r.ModelCode))
                    return Results.BadRequest(new { error = "ErrHTC.Mst_MinInventory_CreateMulti_InvalidModelCode", message = "MĂ£ model khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
                if ((r.QtyInv ?? 0) < 0)
                    return Results.BadRequest(new { error = "ErrHTC.Mst_MinInventory_CreateMulti_InvalidQtyInv", message = "Äá»‹nh má»©c tá»“n tá»‘i thiá»ƒu khĂ´ng há»£p lá»‡." });
                var fa = string.IsNullOrWhiteSpace(r.FlagActive) ? "1" : r.FlagActive.Trim();
                if (fa is not ("0" or "1"))
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMinInventoryNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
                if (!seen.Add(spec))
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstMinInventoryExist", message = $"MĂ£ spec {spec} bá»‹ láº·p trong báº£ng." });
                if (await db.MstMinInventories.AnyAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec))
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstMinInventoryExist", message = $"ÄĂ£ cĂ³ Ä‘á»‹nh má»©c tá»“n tá»‘i thiá»ƒu cho spec {spec}." });
            }
            var entities = rows.Select(r => new MstMinInventory
            {
                OrgId = t.OrgId,
                SpecCode = r.SpecCode!.Trim(),
                ModelCode = r.ModelCode,
                QtyInv = r.QtyInv,
                FlagActive = string.IsNullOrWhiteSpace(r.FlagActive) ? "1" : r.FlagActive.Trim(),
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who,
            }).ToList();
            db.MstMinInventories.AddRange(entities);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                created = rows.Count,
                items = entities.Select(x => new { x.Id, x.SpecCode, x.ModelCode, x.QtyInv, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })
            });
        }).RequireAuthorization();


        app.MapPost("/api/mininventories/update", async (MinInventoryRowDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var spec = (dto.SpecCode ?? "").Trim();
            if (spec.Length == 0)
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "MĂ£ spec báº¯t buá»™c." });
            var row = await db.MstMinInventories.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMinInventoryNotFound", message = $"KhĂ´ng cĂ³ Ä‘á»‹nh má»©c cho spec {spec}." });
            if (dto.QtyInv.HasValue && dto.QtyInv.Value < 0)
                return Results.BadRequest(new { error = "ErrHTC.Mst_MinInventory_CreateMulti_InvalidQtyInv", message = "Äá»‹nh má»©c tá»“n tá»‘i thiá»ƒu khĂ´ng há»£p lá»‡." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMinInventoryNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });

            if (dto.ModelCode is not null) row.ModelCode = dto.ModelCode;
            if (dto.QtyInv.HasValue) row.QtyInv = dto.QtyInv;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive.Trim();
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SpecCode, row.ModelCode, row.QtyInv, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/mininventories/delete", async (MinInventoryKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var spec = (dto.SpecCode ?? "").Trim();
            if (spec.Length == 0)
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "MĂ£ spec báº¯t buá»™c." });
            var row = await db.MstMinInventories.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstMinInventoryNotFound", message = $"KhĂ´ng cĂ³ Ä‘á»‹nh má»©c cho spec {spec}." });
            db.MstMinInventories.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = spec });
        }).RequireAuthorization();


        // ===== Lá»CH LĂ€M VIá»†C (Mst_Calendar) =====
        // Port 1:1 `Mst_Calendar_Get/_ResetYear/_UpdateStatusValue_New20181119` + `_GetForDepositDuty_New20181115`
        // (Biz.HTC.WH.cs:15776 / 15917). TWIN: cáº£ hai bit khá»›p hoĂ n toĂ n (4/4 hĂ m).
        // đŸ”´ KhoĂ¡ lĂ  Cáº¶P (`CalendarType`, `Date`) â€” cĂ¹ng má»™t ngĂ y cĂ³ thá»ƒ mang nhiá»u loáº¡i lá»‹ch.
        // đŸ”´ `ResetYear` SINH TOĂ€N Bá»˜ NGĂ€Y cá»§a má»™t nÄƒm: quĂ©t tá»«ng ngĂ y vĂ  Ä‘áº·t `StatusValue` theo **thá»© trong
        //    tuáº§n** (`htDayOfWeek[dtimeScan.DayOfWeek]`, dĂ²ng 15772) â€” ngÆ°á»i dĂ¹ng khai giĂ¡ trá»‹ cho T2â€¦CN rá»“i
        //    há»‡ thá»‘ng tráº£i ra cáº£ nÄƒm; `UpdateStatusValue` sá»­a tá»«ng ngĂ y láº» sau Ä‘Ă³.
        // â ï¸ Lá»‹ch nĂ y dĂ¹ng Ä‘á»ƒ TĂNH Háº N NGHÄ¨A Vá»¤ Äáº¶T Cá»ŒC (`_GetForDepositDuty`) â€” sá»­a má»™t ngĂ y lĂ  Ä‘á»•i háº¡n tĂ­nh tiá»n.
        app.MapGet("/api/calendars", async (AppDbContext db, ITenantContext t, string? calendarType, int? year, string? statusValue) =>
        {
            var qy = db.MstCalendars.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(calendarType)) qy = qy.Where(x => x.CalendarType == calendarType);
            if (year is not null) qy = qy.Where(x => x.Date.Year == year);
            if (!string.IsNullOrWhiteSpace(statusValue)) qy = qy.Where(x => x.StatusValue == statusValue);
            var items = await qy.OrderBy(x => x.CalendarType).ThenBy(x => x.Date)
                .Select(x => new { x.CalendarType, x.Date, x.StatusValue }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // đŸ”´ Sinh láº¡i cáº£ nÄƒm theo giĂ¡ trá»‹ cá»§a Tá»ªNG THá»¨ trong tuáº§n, Ä‘Ăºng nhÆ° `Mst_Calendar_ResetYear`.
        app.MapPost("/api/calendars/resetyear", async (CalendarResetYearDto dto, AppDbContext db, ITenantContext t) =>
        {
            var type = (dto.CalendarType ?? "").Trim();
            if (type.Length < 1) return Results.BadRequest(new { error = "Loáº¡i lá»‹ch rá»—ng." });
            // đŸ”´ #B181 VĂ GUARD NÄ‚M theo nguá»“n `Mst_Calendar_ResetYear_New20181119` (`Biz.HTC.WH.cs:15618`,
            //   3B `15618,15826 / 69bc4e2d13fecc91426cec8957aade05`, khá»›p cáº£ 2 mĂ¡y):
            //   nguá»“n cháº·n `nYear < DateTime.Now.Year || nYear >= NÄƒm(DateMax)` â‡’ **KHĂ”NG cho dá»±ng láº¡i nÄƒm
            //   QUĂ KHá»¨** (ká»ƒ cáº£ nÄƒm ngoĂ¡i), nhÆ°ng **cho nÄƒm hiá»‡n táº¡i**. Guard cÅ© `1900..2100` **lá»ng hÆ¡n
            //   nguá»“n**: cho phĂ©p xoĂ¡ sáº¡ch vĂ  sinh láº¡i lá»‹ch cá»§a **cĂ¡c nÄƒm Ä‘Ă£ qua** â€” má»i ngĂ y lá»…/ngĂ y lĂ m bĂ¹
            //   Ä‘Ă£ Ä‘Ă¡nh dáº¥u trong nÄƒm cÅ© **máº¥t tráº¯ng**, mĂ  bĂ¡o cĂ¡o quĂ¡ khá»© váº«n Ä‘á»c báº£ng nĂ y.
            if (dto.Year is null || dto.Year < DateTime.Now.Year || dto.Year >= 9999)
                return Results.BadRequest(new
                {
                    error = "Mst_Calendar_ResetYear_InvalidYear",
                    check = new { Year = dto.Year, NowYear = DateTime.Now.Year, DateMaxYear = 9999 },
                    note = "Nguon chan nYear < DateTime.Now.Year || nYear >= Nam(DateMax). Guard cu 1900..2100 LONG HON NGUON - cho xoa sach lich nam qua khu."
                });
            var year = dto.Year.Value;

            // Báº£ng tra theo thá»© trong tuáº§n â€” Ä‘Ăºng vai trĂ² `htDayOfWeek` cá»§a nguá»“n.
            var byDow = new Dictionary<DayOfWeek, string?>
            {
                [DayOfWeek.Monday] = dto.Monday, [DayOfWeek.Tuesday] = dto.Tuesday,
                [DayOfWeek.Wednesday] = dto.Wednesday, [DayOfWeek.Thursday] = dto.Thursday,
                [DayOfWeek.Friday] = dto.Friday, [DayOfWeek.Saturday] = dto.Saturday,
                [DayOfWeek.Sunday] = dto.Sunday,
            };

            var old = await db.MstCalendars.Where(x => x.OrgId == t.OrgId && x.CalendarType == type && x.Date.Year == year).ToListAsync();
            db.MstCalendars.RemoveRange(old);
            var d = new DateTime(year, 1, 1);
            var n = 0;
            while (d.Year == year)
            {
                db.MstCalendars.Add(new MstCalendar
                {
                    OrgId = t.OrgId, CalendarType = type, Date = d, StatusValue = byDow[d.DayOfWeek],
                });
                d = d.AddDays(1); n++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { calendarType = type, year, removed = old.Count, created = n });
        }).RequireAuthorization();


        // Sá»­a tráº¡ng thĂ¡i Má»˜T ngĂ y láº» (nguá»“n `Mst_Calendar_UpdateStatusValue`, ghi Ä‘Ăºng 1 cá»™t `StatusValue`).
        app.MapPost("/api/calendars/updatestatus", async (CalendarUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var type = (dto.CalendarType ?? "").Trim();
            if (type.Length < 1) return Results.BadRequest(new { error = "Loáº¡i lá»‹ch rá»—ng." });
            if (dto.Date is null) return Results.BadRequest(new { error = "ChÆ°a chá»n ngĂ y." });
            var row = await db.MstCalendars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CalendarType == type && x.Date == dto.Date);
            if (row is null) return Results.NotFound(new { error = $"KhĂ´ng cĂ³ ngĂ y {dto.Date:yyyy-MM-dd} trong lá»‹ch {type}." });
            row.StatusValue = dto.StatusValue;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.CalendarType, row.Date, row.StatusValue });
        }).RequireAuthorization();


        // đŸ”´ #130: Lá»CH Sá»¬ DĂ’NG há»£p Ä‘á»“ng (`Dlr_ContractDtlHis`) â€” nhĂ³m theo `VersionDTimeCurr`.
        // ÄĂ¢y lĂ  kiá»ƒu lá»‹ch sá»­ THá»¨ BA trong há»‡ nguá»“n: khĂ´ng pháº£i cáº·p Old/New (#91-#99), cÅ©ng khĂ´ng pháº£i snapshot
        // báº£n ghi Ä‘Æ¡n (#124), mĂ  lĂ  **snapshot báº£ng dĂ²ng theo tá»«ng phiĂªn báº£n**.
        app.MapGet("/api/dlrcontracts/{no}/dtlhistory", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var rows = await db.DlrContractDtlHiss.Where(x => x.OrgId == t.OrgId && x.DlrContractNo == no)
                .OrderByDescending(x => x.VersionDTimeCurr).ThenBy(x => x.ModelCode)
                .Select(x => new
                {
                    x.VersionDTimeCurr, x.DlrContractNo, x.SpecCode, x.ModelCode, x.ColorCode, x.Qty,
                    x.ContractUpdateType, x.UpdateBy, x.DlvExpectedDate, x.LogLUDateTime, x.LogLUBy,
                    // check_cot_1to1.py bĂ¡o FrmMngRetailContractHistory/ContractCancelType thiáº¿u
                    // `ContractUpdateTypeName` â€” tĂªn hiá»ƒn thá»‹ cá»§a `ContractUpdateType`, láº¥y qua combo category
                    // generic "ContractCancelType" (MasterCatalog, dĂ²ng ~165) Ä‘Ă£ cĂ³ sáºµn, khĂ´ng pháº£i cá»™t riĂªng.
                    contractUpdateTypeName = db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "ContractCancelType" && m.Code == x.ContractUpdateType).Select(m => m.Name).FirstOrDefault(),
                }).ToListAsync();
            // Gom theo phiĂªn báº£n Ä‘á»ƒ Ä‘á»c Ä‘Æ°á»£c "báº£ng dĂ²ng trĂ´ng tháº¿ nĂ o á»Ÿ má»—i láº§n sá»­a".
            var versions = rows.GroupBy(r => r.VersionDTimeCurr)
                .OrderByDescending(g => g.Key)
                .Select(g => new
                {
                    versionDTimeCurr = g.Key,
                    isCreate = g.All(r => r.ContractUpdateType == null),   // NULL â‡’ báº£n ghi lĂºc táº¡o
                    lines = g.ToList(),
                }).ToList();
            return Results.Ok(new { no, versionCount = versions.Count, rowCount = rows.Count, versions });
        }).RequireAuthorization();


        // đŸ”´ #129: XE trong há»£p Ä‘á»“ng (`Dlr_ContractCar`) â€” ná»Ÿ dĂ²ng theo tá»«ng xe, CtrCarId "<Sá»‘HÄ>.01/.02â€¦".
        // Báº£ng nĂ y CHá»ˆ cĂ³ á»Ÿ báº£n `SellToDealer_New20230306` (WS 64-bit); báº£n 2018 mĂ  WS 32-bit gá»i khĂ´ng ghi.
        // `FlagCancel`/`FlagDelivery` = "0" khi táº¡o â€” Ä‘Ă¢y lĂ  nÆ¡i theo dĂµi tráº¡ng thĂ¡i Tá»ªNG XE cá»§a há»£p Ä‘á»“ng.
        app.MapGet("/api/dlrcontracts/{no}/cars", async (string no, AppDbContext db, ITenantContext t, string? flagDelivery, string? flagCancel) =>
        {
            no = no.Trim().ToUpperInvariant();
            var qy = db.DlrContractCars.Where(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (!string.IsNullOrWhiteSpace(flagDelivery)) qy = qy.Where(x => x.FlagDelivery == flagDelivery);
            if (!string.IsNullOrWhiteSpace(flagCancel)) qy = qy.Where(x => x.FlagCancel == flagCancel);
            var cars = await qy.OrderBy(x => x.CtrCarId).Select(x => new
            {
                x.DlrContractNo, x.CtrCarId, x.SpecCode, x.ModelCode, x.ColorCode,
                x.DlvExpectedDate, x.FlagCancel, x.FlagDelivery, x.LogLUDateTime, x.LogLUBy,
            }).ToListAsync();
            return Results.Ok(new { no, count = cars.Count, cars });
        }).RequireAuthorization();


        app.MapGet("/api/dlrcontracts/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (c is null) return Results.NotFound(new { no, error = "CommonAppData_ContractDealerContractNotFound" });
            var lines = await db.DlrContractDetails.Where(l => l.OrgId == t.OrgId && (l.ContractId == c.Id || l.DlrContractNo == no))
                .Select(l => new { l.DlrContractNo, l.ModelCode, l.SpecCode, l.ColorCode, l.Qty, l.DlvExpectedDate,
                    l.Price, l.UnitPrice, l.VAT, l.AmountVAT, l.TotalAmountAfterVAT,
                    l.ContractUpdateType, l.ProductionYear, l.OriginCar, l.LogLUDateTime, l.LogLUBy,
                    l.TotalMoney, l.SeatNum,   // #Round 125 Â§12
                    l.CreatedDate, l.CreatedBy }).ToListAsync();   // #Round 128 Â§12
            return Results.Ok(new { c.DlrContractNo, c.DlrContractNoUser, c.CustomerName, c.SalesManCode,
                c.SignDate, c.Status, c.VersionDTimeCurr,   // #130: má»‘c phiĂªn báº£n hiá»‡n hĂ nh
                c.DealerCode, c.SalesType, c.ApproveBy, c.ApproveDTime, c.CancelBy, c.CancelDTime, c.FinishBy, c.FinishDTime,   // #1368 Â§12
                c.Remark, c.DlrDirectorName, c.DlrPosition, c.CusAccountBank, c.DlrNote,   // #Round 110 Â§12
                c.ApprovedDate, c.ApprovedBy, c.CreatedDate, c.TotalAmount,   // #Round 125 Â§12
                count = lines.Count, lines, total = lines.Sum(x => x.TotalAmountAfterVAT) });
        }).RequireAuthorization();


        app.MapPost("/api/dlrcontracts/{no}/approve", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_ContractDealerContractNotFound", no });
            if (c.Status != "P") return Results.BadRequest(new { error = "CommonAppData_ContractDealerContractStatusNotMatched", contract = c.DlrContractNo, status = c.Status });
            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            c.Status = "A"; c.ApproveDTime = now; c.ApproveBy = who; c.ApprovedDate = now; c.ApprovedBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrContractNo, status = c.Status, c.ApprovedDate, c.ApprovedBy });
        }).RequireAuthorization();


        app.MapPost("/api/dlrcontracts/{no}/cancel", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_ContractDealerContractNotFound", no });
            if (c.Status != "P") return Results.BadRequest(new { error = "CommonAppData_ContractDealerContractStatusNotMatched", contract = c.DlrContractNo, status = c.Status });
            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            c.Status = "C"; c.CancelDTime = now; c.CancelBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrContractNo, status = c.Status, c.CancelDTime, c.CancelBy });
        }).RequireAuthorization();


        // ===== #5748 BĂO CĂO Há»¢P Äá»’NG Äáº I LĂ (port 1:1 FrmContractReportForDealer, Views/Report) =====
        // TRACE: ReportService.GetDealerContractReport -> WS ContractDealerContractGetReport (LIVE qua
        // _New20181115, xem WSHTC.64/WSHTC.asmx.cs:7632) -> biz ContractDealerContractGetReport_New20181115
        // (BizHTC.Contract.cs:547). Nguá»“n tráº£ dataset nhiá»u báº£ng: CT_DealerContract (header, lá»c theo
        // DealerContractNo+DealerCode, BU-scoped) + (náº¿u strIsGetDetail='1') CT_DealerContractDetail gá»™p theo
        // (Spec,UnitPrice) qua join Car_Car/Mst_CarSpec + danh sĂ¡ch SOCode phĂ¢n biá»‡t qua Car_Car + Mst_Dealer +
        // Rpt_PrincipleContract (cĂ¹ng lá»c theo DealerCode).
        // â ï¸ GHI Ná»¢ CĂ“ CHá»¦ Ă pháº§n "detail gá»™p theo Spec+UnitPrice": nguá»“n CT_DealerContractDetail cĂ³ cá»™t
        // UnitPrice RIĂNG tá»«ng xe (CarId); DlrContractCar (Mini) KHĂ”NG cĂ³ cá»™t UnitPrice tÆ°Æ¡ng Ä‘Æ°Æ¡ng vĂ  CHÆ¯A xĂ¡c
        // nháº­n write-path nĂ o cá»§a Mini tá»«ng ghi giĂ¡ trá»‹ nĂ y lĂºc gĂ¡n xe vĂ o há»£p Ä‘á»“ng â€” thĂªm cá»™t + verify nguá»“n gá»‘c
        // giĂ¡ trá»‹ lĂ  háº¡ng má»¥c riĂªng (schema change + rĂ  2 write-site `new DlrContractCar`), KHĂ”NG Ä‘oĂ¡n/máº·c Ä‘á»‹nh
        // giĂ¡ trá»‹. Pháº§n cĂ²n láº¡i (header/dealer/principleContract/soCodes) KHĂ”NG cáº§n cá»™t nĂ y, port Ä‘á»§.
        app.MapGet("/api/dlrcontracts/{no}/report", async (string no, AppDbContext db, ITenantContext t, string? getDetail) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (c is null) return Results.NotFound(new { no, error = "KhĂ´ng cĂ³ há»£p Ä‘á»“ng " + no, code = "CommonAppData_DlrContractNotFound" });
            var dealer = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == c.DealerCode);
            var principleContracts = await db.PrincipleContracts.Where(x => x.OrgId == t.OrgId && x.DealerCode == c.DealerCode)
                .Select(x => new { x.PrincipleContractNo, x.BankInfo, x.PrincipleContractDate, x.PrincipleContractExpectedDate,
                    x.Representative, x.JobTitle, x.FlagActive }).ToListAsync();

            object? soCodes = null;
            object? detailBySpec = null;
            if (string.Equals(getDetail, "1", StringComparison.OrdinalIgnoreCase))
            {
                var contractCars = await db.DlrContractCars.Where(x => x.OrgId == t.OrgId && x.DlrContractNo == no).AsNoTracking().ToListAsync();
                var carIds = contractCars.Select(x => x.CtrCarId).ToList();
                soCodes = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId!)
                    && x.SOCode != null).Select(x => x.SOCode!).Distinct().OrderBy(s => s).ToListAsync();

                var specCodes = contractCars.Select(x => x.SpecCode).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
                var specs = await db.CarSpecs.Where(x => x.OrgId == t.OrgId && specCodes.Contains(x.SpecCode)).AsNoTracking().ToListAsync();
                var specDescMap = specs.GroupBy(x => x.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);

                detailBySpec = contractCars.GroupBy(x => new { SpecCode = x.SpecCode ?? "", UnitPrice = x.UnitPrice ?? 0m })
                    .Select(g => new
                    {
                        SpecCode = g.Key.SpecCode,
                        SpecDescription = specDescMap.GetValueOrDefault(g.Key.SpecCode, ""),
                        UnitPrice = g.Key.UnitPrice,
                        Quantity = g.Count(),
                        TotalMoney = (decimal)g.Count() * g.Key.UnitPrice
                    }).OrderBy(x => x.SpecCode).ToList();
            }

            return Results.Ok(new
            {
                header = new { c.DlrContractNo, c.DlrContractNoUser, c.CustomerName, c.SalesManCode, c.SMCode, c.DlrNote, c.SignDate,
                    c.Status, c.DealerCode, c.SalesType, c.ApproveBy, c.ApproveDTime, c.CancelBy, c.CancelDTime, c.FinishBy, c.FinishDTime },
                dealer = dealer is null ? null : new { dealer.DealerCode, dealer.DealerName, dealer.Address, dealer.Phone, dealer.Email },
                principleContracts,
                soCodes,
                detailBySpec,
                debtNote = string.Equals(getDetail, "1", StringComparison.OrdinalIgnoreCase)
                    ? "ÄĂƒ TRáº¢ Ná»¢ 1:1: Port trá»n váº¹n nhĂ³m CT_DealerContractDetail theo (SpecCode, SpecDescription, UnitPrice) gá»“m SpecCode, SpecDescription, UnitPrice, Quantity, TotalMoney theo ContractDealerContractGetReport_New20181115 (BizHTC.Contract.cs:547-706)."
                    : null,
            });
        }).RequireAuthorization();


        // Sá»­a sá»‘ lÆ°á»£ng theo dĂ²ng model/spec/mĂ u (port 1:1 FrmMngRetailContractHistory btnFlagDone01_Click, Sales/RetailContract)
        app.MapPost("/api/dlrcontracts/{no}/update-qty", async (string no, DlrContractQtyDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_ContractDealerContractNotFound", no });
            var rows = (dto.Rows ?? new()).Where(r => r.UpdateQty > 0).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "ContractDealerContractCreate_TableDetailBeBlank" });
            int updated = 0;
            var lines = await db.DlrContractDetails.Where(l => l.OrgId == t.OrgId && l.ContractId == c.Id).ToListAsync();
            foreach (var r in rows)
            {
                var line = lines.FirstOrDefault(l => l.ModelCode == r.ModelCode && l.SpecCode == r.SpecCode && l.ColorCode == r.ColorCode);
                if (line is null) continue;
                line.Qty = r.UpdateQty;
                line.LogLUDateTime = DateTime.Now;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrContractNo, updated });
        }).RequireAuthorization();


        // đŸ”´ XĂC NHáº¬N / HUá»¶ Há»¢P Äá»’NG BĂN Láºº â€” `Dlr_Contract_ApproveMulti` (BizHTC.Contract.cs:7215) vĂ 
        // `Dlr_Contract_CancelMulti` (7566). **Cáº£ hai Ä‘á»u lĂ m THEO LĂ”**: nháº­n báº£ng `Dlr_Contract` nhiá»u dĂ²ng,
        // `foreach` theo `DlrContractNo`, guard **"P"** rá»“i ghi `ApproveDTime/By` hoáº·c `CancelDTime/By`.
        // â ï¸ Port cÅ© chá»‰ cĂ³ `cancel` tá»«ng HÄ vá»›i tráº¡ng thĂ¡i tá»± Ä‘áº·t Activeâ†’Cancelled: thiáº¿u bÆ°á»›c **xĂ¡c nháº­n "A"**,
        // thiáº¿u **theo lĂ´**, vĂ  khĂ´ng lÆ°u ai xĂ¡c nháº­n/huá»·.
        // TWIN: hai hĂ m nĂ y **chá»‰ cĂ³ á»Ÿ `TERP.WSHTC.64`** (37294/37359).
        app.MapPost("/api/dlrcontracts/{action}-multi", async (string action, DlrContractBatchDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "cancel")) return Results.BadRequest(new { error = "action = approve | cancel" });
            var nos = (dto.ContractNos ?? new()).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim().ToUpperInvariant()).Distinct().ToList();
            if (nos.Count == 0) return Results.BadRequest(new { error = "ContractDealerContractCreate_TableDetailBeBlank" });
            var rows = await db.DlrContracts.Where(x => x.OrgId == t.OrgId && nos.Contains(x.DlrContractNo)).ToListAsync();
            var missing = nos.Except(rows.Select(x => x.DlrContractNo)).ToList();
            if (missing.Count > 0) return Results.BadRequest(new { error = "CommonAppData_ContractDealerContractNotFound", missing });
            // Cáº£ hai hĂ m nguá»“n Ä‘á»u guard `strDlrCtrStatusListToCheck = DlrCtrStatus1.Pending` â‡’ CHá»ˆ tá»« "P".
            var bad = rows.FirstOrDefault(x => x.Status != "P");
            if (bad is not null)
                return Results.BadRequest(new { error = "CommonAppData_ContractDealerContractStatusNotMatched", contract = bad.DlrContractNo, status = bad.Status });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            foreach (var c in rows)
            {
                if (action == "approve") { c.Status = "A"; c.ApproveDTime = now; c.ApproveBy = who; c.ApprovedDate = now; c.ApprovedBy = who; }
                else { c.Status = "C"; c.CancelDTime = now; c.CancelBy = who; }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { action, affected = rows.Count, status = rows[0].Status });
        }).RequireAuthorization();


        // â ï¸ #198 ÄĂƒ Bá» `/api/dlrcontracts/{no}/finish` â€” **nguá»“n KHĂ”NG cĂ³ lá»‡nh nĂ y**.
        //    Grep toĂ n `TERP.BizHTC`: chá»‰ Má»˜T chá»— Ä‘áº·t `DlrCtrStatus = 'F'` (BizHTC.Contract.cs:3282), vĂ  nĂ³ náº±m
        //    bĂªn trong `Dlr_ContractCancel_SaveX_New20230306` â€” tá»©c "hoĂ n thĂ nh" lĂ  **há»‡ quáº£ tá»± Ä‘á»™ng** cá»§a viá»‡c
        //    lÆ°u phiáº¿u huá»· xe khi há»£p Ä‘á»“ng khĂ´ng cĂ²n xe nĂ o chÆ°a xá»­ lĂ½, KHĂ”NG pháº£i nĂºt báº¥m.
        //    Port cÅ© dá»±ng má»™t endpoint báº¥m tay vá»›i guard `Status == "A"` â€” guard Ä‘Ă³ khĂ´ng tá»“n táº¡i á»Ÿ nguá»“n.
        //    CĂ¹ng cĂ¡ch xá»­ lĂ½ vá»›i `/deliver` vĂ  `/reject` Ä‘Ă£ bá» á»Ÿ cá»¥m lá»‡nh giao xe (#175).
        //    â‡’ Xem side-effect tháº­t á»Ÿ `POST /api/dlrcontractcancels/save`.

        // Há»— trá»£ sá»­a HÄ Ä‘áº¡i lĂ½ theo lĂ´ (port 1:1 FrmSupportDlr_Contract_UpdateBankCode/UpdateSalesType/UpdateSMCode, ERP.V15.2025/Support).
        // field = bankCode|salesType|salesManCode.
        app.MapPost("/api/dlrcontracts/{no}/patch", async (string no, DlrContractPatchDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var c = await db.DlrContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DlrContractNo == no);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_ContractDealerContractNotFound", no });
            var field = (dto.Field ?? "").Trim();
            if (field is not ("bankCode" or "salesType" or "salesManCode")) return Results.BadRequest(new { error = "Field khĂ´ng há»£p lá»‡ (bankCode|salesType|salesManCode)." });
            if (string.IsNullOrWhiteSpace(dto.Value)) return Results.BadRequest(new { error = "ChÆ°a nháº­p giĂ¡ trá»‹ má»›i." });
            // đŸ”´ Nguá»“n (`Support_Dlr_Contract_Update{BankCode,SalesType,SMCode}`) ghi **Báº¢NG Lá»CH Sá»¬ RIĂNG**
            //    cho tá»«ng trÆ°á»ng, lÆ°u giĂ¡ trá»‹ cÅ© + má»›i â€” port cÅ© sá»­a xong khĂ´ng Ä‘á»ƒ láº¡i dáº¥u váº¿t nĂ o.
            //    TWIN: cáº£ ba hĂ m **chá»‰ cĂ³ á»Ÿ `TERP.WSHTC.64`** (99511 / 99577 / 99775).
            var newVal = dto.Value.Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            string oldVal;
            switch (field)
            {
                case "bankCode":
                    // âœ… GUARD ÄĂƒ PORT (ná»£ #94 Ä‘Ă³ng á»Ÿ #116). Nguá»“n `Support_Dlr_Contract_UpdateBankCode`
                    //    (`Biz.HTC.WH.cs:114720-114748`) kiá»ƒm INLINE: `BankCode = @strBankCode AND FlagActive = 1`
                    //    â€” tá»©c ngĂ¢n hĂ ng vá»«a pháº£i tá»“n táº¡i Vá»ªA pháº£i Ä‘ang hoáº¡t Ä‘á»™ng.
                    if (!await db.MstBanks.AnyAsync(x => x.OrgId == t.OrgId && x.BankCode == newVal && x.FlagActive == "1"))
                        return Results.BadRequest(new { error = $"NgĂ¢n hĂ ng {newVal} khĂ´ng tá»“n táº¡i hoáº·c Ä‘Ă£ ngÆ°ng hoáº¡t Ä‘á»™ng." });
                    oldVal = c.BankCode ?? ""; c.BankCode = newVal;
                    db.DlrContractUpdBankCodeHiss.Add(new DlrContractUpdBankCodeHis { OrgId = t.OrgId, DlrContractNo = c.DlrContractNo, BankCodeOld = oldVal, BankCodeNew = newVal, UpdDTime = now, UpdBy = who });
                    break;
                case "salesType":
                    // âœ… GUARD ÄĂƒ PORT (ná»£ #94 Ä‘Ă³ng á»Ÿ #116). Nguá»“n `Support_Dlr_Contract_UpdateSalesType`
                    //    (`Biz.HTC.WH.cs:114415-114443`) kiá»ƒm INLINE vĂ  **CHá»ˆ kiá»ƒm Tá»’N Táº I** â€”
                    //    đŸ”´ KHĂ”NG kiá»ƒm `FlagActive`, khĂ¡c háº³n helper `Mst_DealerSalesType_CheckDB` (tra theo cáº·p
                    //    SalesType + FlagActive). Port Ä‘Ăºng báº£n INLINE mĂ  hĂ m LIVE thá»±c sá»± cháº¡y, khĂ´ng theo helper.
                    if (!await db.MstDealerSalesTypes.AnyAsync(x => x.OrgId == t.OrgId && x.SalesType == newVal))
                        return Results.BadRequest(new { error = $"Kiá»ƒu bĂ¡n láº» {newVal} khĂ´ng tá»“n táº¡i." });
                    oldVal = c.SalesType; c.SalesType = newVal;
                    db.DlrContractUpdSalesTypeHiss.Add(new DlrContractUpdSalesTypeHis { OrgId = t.OrgId, DlrContractNo = c.DlrContractNo, SalesTypeOld = oldVal, SalesTypeNew = newVal, UpdDTime = now, UpdBy = who });
                    break;
                default:
                    // đŸ”´ Guard nguá»“n ÄĂƒ port: NVBH má»›i pháº£i tá»“n táº¡i, Ä‘ang hoáº¡t Ä‘á»™ng ("1") vĂ  Ä‘Ăºng loáº¡i "TVBH".
                    var sm = await db.SalesMen.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SalesManCode == newVal);
                    if (sm is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y nhĂ¢n viĂªn bĂ¡n hĂ ng {newVal}." });
                    if (sm.Status != "1") return Results.BadRequest(new { error = $"NhĂ¢n viĂªn {newVal} khĂ´ng cĂ²n hoáº¡t Ä‘á»™ng (SMStatus != 1)." });
                    if (!string.Equals(sm.SalesType, "TVBH", StringComparison.OrdinalIgnoreCase))
                        return Results.BadRequest(new { error = $"NhĂ¢n viĂªn {newVal} khĂ´ng pháº£i loáº¡i TVBH (SMType = '{sm.SalesType}')." });
                    oldVal = c.SalesManCode; c.SalesManCode = newVal;
                    db.DlrContractUpdSMCodeHiss.Add(new DlrContractUpdSMCodeHis { OrgId = t.OrgId, DlrContractNo = c.DlrContractNo, SMCodeOld = oldVal, SMCodeNew = newVal, UpdDTime = now, UpdBy = who });
                    break;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { c.DlrContractNo, field, oldValue = oldVal, newValue = newVal });
        }).RequireAuthorization();


        // ===== KhĂ¡ch hĂ ng Ä‘áº¡i lĂ½ (DealerCustomer â€” port 1:1 FrmNewCustomer/FrmMngCustomer, DMSales.Foton/SalesDealer) =====
        app.MapGet("/api/dealercustomers", async (AppDbContext db, ITenantContext t, string? q, string? dealer, string? type) =>
        {
            var query = db.DealerCustomers.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(c => c.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(type)) query = query.Where(c => c.CusTypeCode == type);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(c => c.FullName.Contains(q) || c.CustomerCode.Contains(q) || (c.PhoneNo != null && c.PhoneNo.Contains(q)));
            var items = await query.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                // #124 Â§12: projection cÅ© THIáº¾U 10 cá»™t Ä‘Ă£ cĂ³ trong entity â€” bá»• sung cho Ä‘á»§.
                c.CustomerCode, c.FullName, c.FullNameEN, c.DealerCode, c.CusTypeCode, c.CusBaseCode,
                c.PhoneNo, c.Email, c.Address, c.ProvinceCode, c.DistrictCode, c.TaxCode,
                c.IDCardNo, c.IDCardType, c.Gender, c.DateOfBirth,
                c.RepresentName, c.Position, c.CusAccountBank, c.CreatedBy, c.CreatedAt,
                c.CreatedDate, c.LogLUDateTime, c.LogLUBy   // #Round 128 Â§12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== PHIáº¾U THANH TOĂN Ä‘áº¡i lĂ½ (Pmt_Payment + Pmt_PaymentDetail) =====
        // Port 1:1 `PaymentPaymentCreate_New20191202` â€” 2010.HTC `BankIntergration/BizHTC.MBBank.cs:32`
        // (ghi Pmt_Payment táº¡i 460, Pmt_PaymentDetail táº¡i 460-463).
        // đŸ”´ BáºªY TWIN + FILE CHáº¾T cĂ¹ng lĂºc â€” pháº£i trace má»›i ra:
        //    Â· WS 32-bit gá»i `_New20181119`, nhÆ°ng hĂ m Ä‘Ă³ náº±m á»Ÿ `DataWH/Delete.Biz.HTC.WH.My.cs` mĂ  csproj
        //      khai lĂ  `<None>` (dĂ²ng 325) â‡’ FILE CHáº¾T, khĂ´ng trong build.
        //    Â· WS 64-bit gá»i `_New20191202` á»Ÿ `BizHTC.MBBank.cs` â€” csproj `<Compile>` (310) â‡’ LIVE.
        //    Â· CĂ²n báº£n `_New20190611` á»Ÿ `Biz.HTC.WH.cs:45880` KHĂ”NG WS nĂ o gá»i (báº£n trung gian).
        //    â‡’ Canonical = báº£n 20191202. Chá»n nháº§m báº£n trung gian sáº½ THIáº¾U 2 cá»™t PmtBakingStatus + BulkDetailId.
        // đŸ”´ Khi táº¡o: PaymentStatus = "P"; ApprovedDate/By, PaymentEndDate, ConfirmDate/By,
        //    AccountingRecordNo, BulkDetailId Ä‘á»ƒ NULL tÆ°á»ng minh; PmtBakingStatus = "0" (chÆ°a Ä‘áº©y ngĂ¢n hĂ ng).
        // â ï¸ TĂªn cá»™t nguá»“n viáº¿t "PmtBakingStatus" â€” thiáº¿u chá»¯ n so vá»›i "Banking". Giá»¯ nguyĂªn theo nguá»“n.
        app.MapGet("/api/pmtpayments", async (AppDbContext db, ITenantContext t, string? paymentNo, string? dealerCode, string? status) =>
        {
            var qy = db.PmtPayments.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(paymentNo)) qy = qy.Where(x => x.PaymentNo == paymentNo);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.PaymentStatus == status);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.PaymentNo, x.DealerCode, x.PaymentType, x.BankCodeSend, x.BankCodeReceive, x.BankPaymentNo,
                x.BankAccountSend, x.BankAccountReceive, x.AccountingRecordNo, x.TotalAmount, x.PaymentStatus,
                x.Funds, x.BankLending, x.PmtBakingStatus, x.BulkDetailId,
                x.CreatedDate, x.CreatedBy, x.ApprovedDate, x.ApprovedBy,
                x.PaymentEndDate, x.ConfirmDate, x.ConfirmBy,
                // #155 parity Pmt_Payment: 4 cá»™t nguá»“n ghi mĂ  port cÅ© thiáº¿u.
                x.Remark, x.TransferType, x.LoanPeriod, x.InterestRate, x.PaymentType_TTCORTTBL, // #Round113 Â§12
            }).ToListAsync();
            var nos = items.Select(i => i.PaymentNo).ToList();
            var details = await db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId && nos.Contains(d.PaymentNo))
                .Select(d => new { d.PaymentNo, d.CarId, d.GuaranteeNo, d.DlrCtrNo, d.Amount,
                    d.LoanPeriod, d.InterestRate, d.PMGBankCode }).ToListAsync();   // #155 parity Pmt_PaymentDetail #Round113 Â§12
            return Results.Ok(new { count = items.Count, items, details });
        }).RequireAuthorization();


        app.MapPost("/api/pmtpayments/create", async (PmtPaymentCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.PaymentNo ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            if (no.Length < 1) return Results.BadRequest(new { error = "Sá»‘ phiáº¿u thanh toĂ¡n rá»—ng." });
            if (dealer.Length < 1) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });
            if (await db.PmtPayments.AnyAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no))
                return Results.BadRequest(new { error = $"Phiáº¿u {no} Ä‘Ă£ tá»“n táº¡i." });
            var rows = (dto.Details ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.CarId)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Báº£ng chi tiáº¿t rá»—ng." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            db.PmtPayments.Add(new PmtPayment
            {
                OrgId = t.OrgId, PaymentNo = no, DealerCode = dealer,
                PaymentType = dto.PaymentType,
                BankCodeSend = dto.BankCodeSend, BankCodeReceive = dto.BankCodeReceive,
                BankPaymentNo = dto.BankPaymentNo,
                BankAccountSend = dto.BankAccountSend, BankAccountReceive = dto.BankAccountReceive,
                TotalAmount = dto.TotalAmount,
                PaymentStatus = "P",
                Funds = dto.Funds, BankLending = dto.BankLending,
                PmtBakingStatus = "0",           // TConst.Flag.No â€” chÆ°a Ä‘áº©y sang ngĂ¢n hĂ ng
                // đŸ”´ Nguá»“n Ä‘á»ƒ NULL tÆ°á»ng minh lĂºc táº¡o, khĂ´ng sinh sáºµn:
                AccountingRecordNo = null, BulkDetailId = null,
                ApprovedDate = null, ApprovedBy = null,
                PaymentEndDate = null, ConfirmDate = null, ConfirmBy = null,
                CreatedDate = DateTime.Now, CreatedBy = who,
                // #155 parity Pmt_Payment.
                Remark = dto.Remark, TransferType = dto.TransferType,
                LoanPeriod = dto.LoanPeriod, InterestRate = dto.InterestRate,
                PaymentType_TTCORTTBL = dto.PaymentType_TTCORTTBL, // #Round113 Â§12
            });
            // đŸ”´ #155 luáº­t nguá»“n (MBBank.cs:3490-3502): tá»« 20220325 ká»³ háº¡n vay / lĂ£i suáº¥t KHĂ”NG láº¥y tá»« dĂ²ng ná»¯a
            //    (hai dĂ²ng gĂ¡n á»Ÿ báº£ng chi tiáº¿t Ä‘Ă£ bá»‹ COMMENT kĂ¨m ghi chĂº "láº¥y theo MST ko cho sá»­a á»Ÿ Dtl ná»¯a")
            //    mĂ  RĂ“T XUá»NG tá»« báº£ng Ä‘áº§u, vĂ  phá»¥ thuá»™c cá» Funds:
            //    Funds == "1" (TConst.Flag.Yes) â‡’ Ä‘á»ƒ NULL; ngÆ°á»£c láº¡i â‡’ láº¥y giĂ¡ trá»‹ cá»§a phiáº¿u.
            var isFunds = (dto.Funds ?? "").Trim() == "1";
            var loanPeriodLine = isFunds ? (decimal?)null : dto.LoanPeriod;
            var interestRateLine = isFunds ? (decimal?)null : dto.InterestRate;
            foreach (var r in rows)
                db.PmtPaymentDetails.Add(new PmtPaymentDetail
                {
                    OrgId = t.OrgId, PaymentNo = no,   // khoĂ¡ ná»‘i vá» Ä‘áº§u lĂ  Sá» phiáº¿u, khĂ´ng pháº£i Id
                    CarId = r.CarId!.Trim(), GuaranteeNo = r.GuaranteeNo, DlrCtrNo = r.DlrCtrNo, Amount = r.Amount,
                    LoanPeriod = loanPeriodLine, InterestRate = interestRateLine,   // #155: rĂ³t tá»« báº£ng Ä‘áº§u theo cá» Funds
                    PMGBankCode = r.PMGBankCode // #Round113 Â§12
                });
            // #344 PostCheck `myPmt_Payment_CheckTotalValue` (MBBank.cs:521) â€” ghi trong giao dá»‹ch rá»“i kiá»ƒm; vi pháº¡m â‡’ rollback.
            await using (var tx344 = await db.Database.BeginTransactionAsync())
            {
                await db.SaveChangesAsync();
                var bad344 = await PmtCheck.OverDeposit(db, t.OrgId, no);
                if (bad344 is not null) { await tx344.RollbackAsync(); return Results.BadRequest(bad344); }
                await tx344.CommitAsync();
            }
            return Results.Ok(new { paymentNo = no, details = rows.Count, status = "P", paymentType_TTCORTTBL = dto.PaymentType_TTCORTTBL });
        }).RequireAuthorization();


        // ===== đŸ”´ #280 CSI DASHBOARD â€” `Rpt_DMS_CSI_Dashboard` (`ERP.ICIC/ZTemp.cs:7107`) =====
        // WS `WSCarSv_ICIC.cs:2591` gá»i báº£n **KHĂ”NG háº­u tá»‘**; báº£n `_Old` (:6601) CHáº¾T. Há»‡ `ERP.ICIC` **chá»‰ cĂ³
        //   trĂªn LAPTOP** â‡’ laptop lĂ  canonical cho cá»¥m nĂ y (#277).
        //
        // đŸ”´ 10 CHá»ˆ TIĂU / Äáº I LĂ = 5 loáº¡i Ă— 2 cĂ¡ch Ä‘áº¿m (ká»ƒ trĂ¹ng biá»ƒn sá»‘ â†” **bá» trĂ¹ng** `count(distinct PlateNo)`).
        //   Nguá»“n ghi tháº³ng hai nhĂ£n trong SQL: `----KhĂ´ng bá» trĂ¹ng biá»ƒn sá»‘ trong ká»³ tĂ¬m kiáº¿m` vĂ 
        //   `----Bá» trĂ¹ng biá»ƒn sá»‘ trong ká»³ tĂ¬m kiáº¿m` â‡’ **cĂ¹ng má»™t táº­p dĂ²ng, hai cĂ¡ch Ä‘áº¿m**, khĂ´ng pháº£i hai bá»™ lá»c.
        //
        // đŸ”´ TĂN CHá»ˆ TIĂU ÄĂNH Lá»ªA â€” `NoLocal`/`NoInsurance` KHĂ”NG pháº£i "loáº¡i trá»«":
        //   `TotalRONoLocal`     = cĂ³ ROINSURANCE **HOáº¶C** ROREPAIR **HOáº¶C** ROWARRANTY  â† lĂ  phĂ©p Há»¢P, khĂ´ng pháº£i
        //     "khĂ´ng cĂ³ LOCAL". Má»™t LSC vá»«a cĂ³ LOCAL vá»«a cĂ³ ROREPAIR **VáºªN Ä‘Æ°á»£c Ä‘áº¿m**.
        //   `TotalRONoInsurance` = cĂ³ LOCAL **HOáº¶C** ROREPAIR **HOáº¶C** ROWARRANTY
        //   `TotalRORepair100`   = cĂ³ ROREPAIR
        //   `TotalROLocal100`    = cĂ³ LOCAL **VĂ€ KHĂ”NG** cĂ³ ROINSURANCE/ROREPAIR/ROWARRANTY  â† chá»‰ cĂ¡i nĂ y má»›i lĂ 
        //     Ä‘iá»u kiá»‡n loáº¡i trá»« tháº­t; háº­u tá»‘ **100** má»›i mang nghÄ©a "100% loáº¡i Ä‘Ă³".
        // â ï¸ MĂ£ thá»© 5 `GENERAL` (`TConst.Ser_ROType`) **khĂ´ng xuáº¥t hiá»‡n trong báº¥t ká»³ chá»‰ tiĂªu con nĂ o** â‡’ LSC chá»‰ cĂ³
        //   dĂ²ng GENERAL váº«n vĂ o `TotalRO` nhÆ°ng KHĂ”NG vĂ o 4 chá»‰ tiĂªu cĂ²n láº¡i. Giá»¯ Ä‘Ăºng, Ä‘á»«ng "bá»• sung cho Ä‘á»§".
        //
        // Bá»‘n Ä‘iá»u kiá»‡n lá»c dĂ¹ng chung vá»›i mĂ n CSKH 72h (#278): loáº¡i lá»‡nh Sá»¬A Láº I Â· loáº¡i PDI (váº¿ `is null` váº«n láº¥y) Â·
        //   danh sĂ¡ch Ä‘áº¡i lĂ½ bá»‹ loáº¡i Â· `IsROFinish` chá»‰ nháº­n "1"/"0".
        app.MapGet("/api/report/csi-dashboard", async (AppDbContext db, ITenantContext t,
            string? dealer, string? isRoFinish, string? rejectDealers) =>
        {
            if (!string.IsNullOrWhiteSpace(isRoFinish) && isRoFinish != "1" && isRoFinish != "0")
                return Results.BadRequest(new { error = "IsROFinish chá»‰ nháº­n 1 hoáº·c 0.", isRoFinish });

            var ros = db.RepairOrders.Where(r => r.OrgId == t.OrgId
                && (r.IsReRepair == null || r.IsReRepair == "0")
                && (r.ROType == null || r.ROType != "PDI"));
            if (!string.IsNullOrWhiteSpace(dealer)) ros = ros.Where(r => r.DealerCode == dealer!.Trim().ToUpperInvariant());
            var reject = (rejectDealers ?? "").Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).ToList();
            if (reject.Count > 0) ros = ros.Where(r => r.DealerCode == null || !reject.Contains(r.DealerCode));
            var roList = await ros.Select(r => new { r.Id, r.RONo, r.DealerCode, r.LicensePlate }).ToListAsync();
            var roIds = roList.Select(r => r.Id).ToList();

            // Äá»‘i tÆ°á»£ng thanh toĂ¡n gom tá»« Cáº¢ dĂ²ng cĂ´ng LáºªN dĂ²ng phá»¥ tĂ¹ng cá»§a lá»‡nh (nguá»“n dĂ² trĂªn báº£ng chi phĂ­ cá»§a RO).
            var svcTypes = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId) && x.ExpenseType != null)
                .Select(x => new { x.RoId, x.ExpenseType }).ToListAsync();
            var partTypes = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId) && x.ExpenseType != null)
                .Select(x => new { x.RoId, x.ExpenseType }).ToListAsync();
            var byRo = svcTypes.Concat(partTypes)
                .GroupBy(x => x.RoId)
                .ToDictionary(g => g.Key,
                    g => new HashSet<string>(g.Select(x => x.ExpenseType!.Trim().ToUpperInvariant())));

            bool Has(long roId, string code) => byRo.TryGetValue(roId, out var s) && s.Contains(code);

            var rows = roList.Select(r => new
            {
                r.DealerCode, r.LicensePlate,
                local = Has(r.Id, "LOCAL"), ins = Has(r.Id, "ROINSURANCE"),
                rep = Has(r.Id, "ROREPAIR"), war = Has(r.Id, "ROWARRANTY"),
            }).ToList();

            var report = rows.GroupBy(x => x.DealerCode ?? "").Select(g =>
            {
                var noLocal = g.Where(x => x.ins || x.rep || x.war).ToList();
                var noIns = g.Where(x => x.local || x.rep || x.war).ToList();
                var rep100 = g.Where(x => x.rep).ToList();
                var local100 = g.Where(x => x.local && !x.ins && !x.rep && !x.war).ToList();
                int Dup(IEnumerable<string?> p) => p.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct().Count();
                return new
                {
                    dealerCode = g.Key,
                    // --- ká»ƒ trĂ¹ng biá»ƒn sá»‘ ---
                    totalRO = g.Count(),
                    totalRONoLocal = noLocal.Count,
                    totalRONoInsurance = noIns.Count,
                    totalRORepair100 = rep100.Count,
                    totalROLocal100 = local100.Count,
                    // --- bá» trĂ¹ng biá»ƒn sá»‘ ---
                    totalRO_NoDup = Dup(g.Select(x => x.LicensePlate)),
                    totalRONoLocal_NoDup = Dup(noLocal.Select(x => x.LicensePlate)),
                    totalRONoInsurance_NoDup = Dup(noIns.Select(x => x.LicensePlate)),
                    totalRORepair100_NoDup = Dup(rep100.Select(x => x.LicensePlate)),
                    totalROLocal100_NoDup = Dup(local100.Select(x => x.LicensePlate)),
                };
            }).OrderBy(x => x.dealerCode).ToList();

            return Results.Ok(new
            {
                expenseTypes = new[] { "ROREPAIR", "ROINSURANCE", "ROWARRANTY", "LOCAL", "GENERAL" },
                note = "NoLocal/NoInsurance lĂ  phĂ©p Há»¢P cá»§a ba loáº¡i cĂ²n láº¡i, KHĂ”NG pháº£i loáº¡i trá»«; chá»‰ *100 má»›i loáº¡i trá»«. GENERAL khĂ´ng vĂ o chá»‰ tiĂªu con nĂ o.",
                count = report.Count, rows = report,
            });
        }).RequireAuthorization();
    }
}

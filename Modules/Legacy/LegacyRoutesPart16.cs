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
    internal static void MapLegacyPart16(this WebApplication app)
    {

        // ===== đŸ”´ #214 CĂ”NG Ná»¢ Báº¢O HIá»‚M theo Ká»² â€” `Ser_InvReportInsuranceDebitRpt_New20210618` =====
        // MĂ n gá»‘c: `Views/Debit/FrmReportTotalInsDebit.cs` (303 dĂ²ng, DMSCarSv) â€” 4 nĂºt Search/Print/Export/ThoĂ¡t.
        // Nguá»“n: `TERP.BizCarSv/BizCarSv.Service.Report.cs:2392`. md5 Cáº¢ FILE `b7ecca4c` KHá»P 2 mĂ¡y.
        //
        // đŸ”´ TWIN + FILE CHáº¾T (báº¯t Ä‘Æ°á»£c nhá» trace, khĂ´ng theo tĂªn):
        //   Â· Biz cĂ³ HAI hĂ m cĂ¹ng tĂªn: `Ser_InvReportInsuranceDebitRpt` (2184) vĂ  `..._New20210618` (2392).
        //   Â· ThÆ° má»¥c WS cĂ³ BA file: `WSCarSv.asmx.20210208.cs` Â· `WSCarSv.asmx.20210412.cs` Â· `WSCarSv.asmx.cs`;
        //     csproj chá»‰ `<Compile Include="WSCarSv.asmx.cs">` â‡’ hai file cĂ³ ngĂ y trong tĂªn lĂ  **FILE CHáº¾T**.
        //   Â· Hai file cháº¿t gá»i báº£n 2184; **báº£n LIVE (13080) gá»i `_New20210618`** â‡’ port theo 2392.
        //
        // BĂ¡o cĂ¡o theo Ká»² (FromDate..ToDate), má»—i hĂ£ng báº£o hiá»ƒm 4 chá»‰ tiĂªu:
        //   `TGD` dÆ° Ä‘áº§u ká»³  = (ná»£ phĂ¡t sinh TRÆ¯á»C FromDate) âˆ’ (thu TRÆ¯á»C FromDate)
        //   `PST` phĂ¡t sinh tÄƒng = ná»£ trong ká»³          `PSG` phĂ¡t sinh giáº£m = thu trong ká»³
        //   `TGC` dÆ° cuá»‘i ká»³ = TGD + PST âˆ’ PSG
        // đŸ”´ Thu cá»§a nhĂ¡nh Báº¢O HIá»‚M lá»c `PaymentType = '2'` â€” khĂ¡c nhĂ¡nh KHĂCH HĂ€NG dĂ¹ng `'1'` (xem #213).
        //    Hai mĂ£ nĂ y lĂ  hai loáº¡i phiáº¿u thu khĂ¡c nhau, KHĂ”NG Ä‘Æ°á»£c dĂ¹ng láº«n.
        // đŸ”´ Guard cuá»‘i cá»§a nguá»“n: `where (deb.InsNo is not null or dk.InsNo is not null)` â€” hĂ£ng nĂ o **khĂ´ng cĂ³
        //    phĂ¡t sinh trong ká»³ VĂ€ khĂ´ng cĂ³ dÆ° Ä‘áº§u ká»³** thĂ¬ KHĂ”NG lĂªn bĂ¡o cĂ¡o (khĂ¡c vá»›i lá»c `sá»‘ dÆ° != 0` á»Ÿ #213).
        app.MapGet("/api/report/insurance-debit", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate) =>
        {
            var from = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;
            if (from > to) return Results.BadRequest(new { error = "Tá»« ngĂ y pháº£i nhá» hÆ¡n hoáº·c báº±ng Ä‘áº¿n ngĂ y." });

            var debits = await db.InsDebits.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var pays = await (from p in db.InsDebitPayments.Where(x => x.OrgId == t.OrgId)
                              join h in db.InsDebits.Where(x => x.OrgId == t.OrgId) on p.InsDebitId equals h.Id
                              select new { h.InsNo, h.InsName, p.PaymentAmount, p.PayDate }).ToListAsync();

            var keys = debits.Select(d => new { d.InsNo, d.InsName })
                .Concat(pays.Select(p => new { p.InsNo, p.InsName }))
                .Distinct().ToList();

            var rows = new List<object>();
            decimal sTGD = 0, sPST = 0, sPSG = 0, sTGC = 0;
            foreach (var k in keys)
            {
                // dÆ° Äáº¦U Ká»²: má»i phĂ¡t sinh TRÆ¯á»C FromDate (nguá»“n: substring(...) < @FromDate).
                var debBefore = debits.Where(d => d.InsNo == k.InsNo && d.DebitDate.HasValue && d.DebitDate.Value.Date < from).Sum(d => d.DebitAmount);
                var payBefore = pays.Where(p => p.InsNo == k.InsNo && p.PayDate.HasValue && p.PayDate.Value.Date < from).Sum(p => p.PaymentAmount);
                var tgd = debBefore - payBefore;

                // trong ká»³
                var pst = debits.Where(d => d.InsNo == k.InsNo && d.DebitDate.HasValue && d.DebitDate.Value.Date >= from && d.DebitDate.Value.Date <= to).Sum(d => d.DebitAmount);
                var psg = pays.Where(p => p.InsNo == k.InsNo && p.PayDate.HasValue && p.PayDate.Value.Date >= from && p.PayDate.Value.Date <= to).Sum(p => p.PaymentAmount);

                // guard cá»§a nguá»“n: khĂ´ng cĂ³ phĂ¡t sinh trong ká»³ VĂ€ khĂ´ng cĂ³ dÆ° Ä‘áº§u ká»³ thĂ¬ bá» háº³n dĂ²ng.
                var hasInPeriod = pst != 0 || psg != 0;
                if (!hasInPeriod && tgd == 0) continue;

                var tgc = tgd + pst - psg;
                sTGD += tgd; sPST += pst; sPSG += psg; sTGC += tgc;
                rows.Add(new { insNo = k.InsNo, insName = k.InsName, tgd, pst, psg, tgc });
            }

            return Results.Ok(new
            {
                fromDate = from, toDate = to,
                totalTGD = sTGD, totalPST = sPST, totalPSG = sPSG, totalTGC = sTGC,
                count = rows.Count, rows,
                note = "PSG chá»‰ gá»“m phiáº¿u thu loáº¡i báº£o hiá»ƒm (nguá»“n lá»c PaymentType='2'); nhĂ¡nh khĂ¡ch hĂ ng dĂ¹ng '1'."
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #213 CĂ”NG Ná»¢ PHáº¢I THU táº¡i thá»i Ä‘iá»ƒm â€” `Ser_ReportReceivableDebitRpt` =====
        // MĂ n gá»‘c: `TERP.HTCServiceClient/Views/Debit/FrmReportTotalReceivableDebit.cs` (274 dĂ²ng, DMSCarSv) â€”
        //   bá»‘n nĂºt `btnSearch` Â· `btnPrint` Â· `btnExportExcel` Â· `btnThoat` (Ä‘Ă£ grep KHĂ”NG phĂ¢n biá»‡t hoa/thÆ°á»ng).
        // Nguá»“n: `TERP.BizCarSv/BizCarSv.Service.Report.cs:2605`.
        // BÆ¯á»C 3B: md5 Cáº¢ FILE `b7ecca4c` (7315 dĂ²ng) KHá»P 2 mĂ¡y (laptop `.Release.V2` â‰¡ mĂ¡y 150 `.Release`).
        //
        // Nguá»“n gom **BA nguá»“n ná»£** rá»“i ghĂ©p, lá»c bá» dĂ²ng cĂ³ sá»‘ dÆ° = 0:
        //  1. **Báº£o hiá»ƒm ná»£**: `ser_insurance` âŸ— (ná»£ `ser_cusdebit` gom theo `InsNo`) âˆ’ (thu `Ser_Payment` gom theo `InsNo`);
        //  2. **KhĂ¡ch hĂ ng ná»£**: `ser_customer` âŸ— (ná»£ gom theo `CusID`) âˆ’ (thu gom theo `CusID`, **chá»‰ `PaymentType='1'`**);
        //  3. **Báº£ng chá»‘t lá»‹ch sá»­** `BaoCoCongNoKhachHang_20170101` â€” dá»¯ liá»‡u cÅ©, ghĂ©p báº±ng `union` (khá»­ trĂ¹ng).
        //
        // đŸ”´ BA CHI TIáº¾T Dá»„ Máº¤T khi port:
        //  Â· Lá»c má»‘c thá»i gian cá»§a nguá»“n lĂ  `substring(DebitDate,1,11) <= @ToDate` â‡’ cá»™t ngĂ y á»Ÿ nguá»“n lĂ  **VARCHAR**;
        //    MiniHTC lÆ°u `DateTime?` nĂªn so sĂ¡nh theo NGĂ€Y (`.Date <=`) â€” cĂ¹ng ngá»¯ nghÄ©a, ghi rĂµ Ä‘á»ƒ khá»i tÆ°á»Ÿng lá»‡ch.
        //  Â· NhĂ¡nh KHĂCH HĂ€NG lá»c `PaymentType='1'`; nhĂ¡nh Báº¢O HIá»‚M **khĂ´ng** lá»c â€” báº¥t Ä‘á»‘i xá»©ng CĂ“ CHá»¦ Ă, giá»¯ nguyĂªn.
        //  Â· Hai nhĂ¡nh Ä‘áº§u ghĂ©p báº±ng `union all` (giá»¯ trĂ¹ng), riĂªng báº£ng lá»‹ch sá»­ ghĂ©p báº±ng `union` (khá»­ trĂ¹ng).
        // â ï¸ Ná»¢: báº£ng chá»‘t `BaoCoCongNoKhachHang_20170101` náº±m á»Ÿ DB CommonCenter, MiniHTC chÆ°a cĂ³ â‡’ **KHĂ”NG bá»‹a**;
        //   endpoint tráº£ `legacyRows: null` kĂ¨m ghi chĂº thay vĂ¬ láº·ng láº½ bá» nguá»“n thá»© ba.
        // ===== đŸ”´ #413 Báº¢N `_WH` Cá»¦A BĂO CĂO NĂ€Y **THIáº¾U Háº²N Má»˜T NHĂNH UNION** =====
        // Diff thĂ¢n hai hĂ m LIVE (bá» khoáº£ng tráº¯ng, bá» khĂ¡c biá»‡t Ä‘á»‹nh tuyáº¿n CSDL):
        //   `Ser_ReportReceivableDebitRpt`      (`Service.Report.cs:2605-2830`, 226 dĂ²ng)
        //   `Ser_ReportReceivableDebitRpt_WH`   (`WH.cs:10764-10989`,           215 dĂ²ng)
        // KhĂ¡c biá»‡t nghiá»‡p vá»¥ **duy nháº¥t nhÆ°ng lá»›n**: báº£n Main cĂ³ nhĂ¡nh thá»© ba
        //   `union select â€¦ N'KhĂ¡ch hĂ ng ná»£' â€¦ from [@strDBName_CommonCenter].[dbo].BaoCoCongNoKhachHang_20170101`
        //   â€” báº£n `_WH` **KHĂ”NG cĂ³** (Ä‘áº¿m Ä‘Æ°á»£c: chuá»—i `BaoCoCongNoKhachHang` xuáº¥t hiá»‡n 1 láº§n á»Ÿ Main, **0** láº§n á»Ÿ `_WH`).
        // â‡’ CĂ¹ng má»™t Ä‘áº¡i lĂ½, cĂ¹ng má»™t má»‘c ngĂ y, **hai mĂ n cho hai Tá»”NG Ná»¢ khĂ¡c nhau** â€” bĂªn kho thiáº¿u toĂ n bá»™
        //   pháº§n ná»£ chá»‘t theo báº£ng lá»‹ch sá»­. KhĂ´ng cĂ³ cáº£nh bĂ¡o nĂ o; chá»‰ lĂ  má»™t con sá»‘ nhá» hÆ¡n.
        // đŸ“Œ Láº¡i Ä‘Ăºng lá»‡ #378/#406: háº­u tá»‘ `_WH` **khĂ´ng** máº·c nhiĂªn chá»‰ lĂ  Ä‘á»•i CSDL. Ba lÆ°á»£t gáº§n Ä‘Ă¢y cĂ³ hai láº§n
        //   `_WH` giá»‘ng há»‡t (#406, #407, #409) vĂ  má»™t láº§n lá»‡ch tháº­t (#413) â€” nĂªn váº«n pháº£i diff tá»«ng hĂ m.
        //
        // â ï¸ Hai chi tiáº¿t cá»§a chĂ­nh nhĂ¡nh Ä‘Ă³, Ä‘Ă¡ng ngáº¡i Ä‘á»™c láº­p vá»›i chuyá»‡n thiáº¿u/Ä‘á»§:
        //   Â· TĂªn báº£ng **Ä‘Ă³ng bÄƒng theo ngĂ y**: `BaoCoCongNoKhachHang_20170101` â€” má»™t báº£ng chá»‘t nÄƒm 2017 náº±m
        //     cá»©ng trong bĂ¡o cĂ¡o Ä‘ang cháº¡y. KhĂ´ng ai Ä‘á»•i tĂªn báº£ng thĂ¬ bĂ¡o cĂ¡o mĂ£i mĂ£i Ä‘á»c sá»‘ liá»‡u chá»‘t 2017.
        //   Â· `and t.DealerCOde = '@DealerCode'` â€” mĂ£ Ä‘áº¡i lĂ½ **nhĂºng tháº³ng vĂ o chuá»—i SQL** báº±ng `StringUtils.Replace`,
        //     khĂ´ng pháº£i tham sá»‘. Vá»«a lĂ  bá» máº·t tiĂªm SQL, vá»«a lĂ  kiá»ƒu trá»™n nhĂ¡y-vá»›i-tham-sá»‘ Ä‘Ă£ tá»«ng lĂ m
        //     guard cháº¿t cĂ¢m á»Ÿ há»‡ khĂ¡c (xem lá»‡ `[BAKE-PARAM-MIX]`).
        // ===== đŸ”´ #414 DANH SĂCH KHĂCH Gá»¬I Vá»€ HTC â€” `Ser_Count_Customer_ToHTC` =====
        // TRACE: `FrmInsuranceReport` (`Views/Insurance`, 280 dĂ²ng) â†’ `ServiceReportService.Ser_Count_Customer_ToHTC`
        //   (`Service.ReportService.cs:606`) â†’ WS `Ser_Count_Customer_ToHTC` (`WSCarSv.asmx.cs:13715`)
        //   â†’ biz `Ser_Count_Customer_ToHTC` (`BizCarSv.Customer.cs:16839`).
        //
        // đŸ”´ **TĂN HĂ€M NĂ“I Dá»I**: `Count_Customer` nhÆ°ng nĂ³ **KHĂ”NG Ä‘áº¿m gĂ¬ cáº£** â€” tráº£ vá» **danh sĂ¡ch chi tiáº¿t**
        //   tá»«ng xe/tá»«ng lá»‡nh sá»­a. Äá»«ng tĂ¬m cá»™t sá»‘ lÆ°á»£ng, khĂ´ng cĂ³.
        //
        // đŸ”´ **HAI NHĂNH `if/else` Gáº¦N NHÆ¯ GIá»NG Há»†T â€” vĂ  Ä‘iá»u kiá»‡n ráº½ nhĂ¡nh KHĂ”NG dĂ¹ng Ä‘á»ƒ lá»c**:
        //   Biz kiá»ƒm `if (!IsEmpty(strTradeMarkCodeConditionList))` rá»“i viáº¿t **hai báº£n sao `30 dĂ²ng SQL**.
        //   NhÆ°ng má»‡nh Ä‘á» lá»c `zzzzClauseWhereTradeMarkCodeConditionList` Ä‘Æ°á»£c nhĂ©t vĂ o **Cáº¢ HAI** nhĂ¡nh y há»‡t,
        //   nĂªn ráº½ nhĂ¡nh **cháº³ng thay Ä‘á»•i bá»™ lá»c chĂºt nĂ o**. KhĂ¡c biá»‡t duy nháº¥t giá»¯a hai báº£n sao:
        //   nhĂ¡nh CĂ“ hĂ£ng chá»n thĂªm cá»™t `tm.TradeMarkName`, nhĂ¡nh KHĂ”NG thĂ¬ **thiáº¿u cá»™t Ä‘Ă³**.
        //   â‡’ **HĂ¬nh dáº¡ng káº¿t quáº£ Ä‘á»•i theo viá»‡c ngÆ°á»i dĂ¹ng cĂ³ tick Ă´ Hyundai hay khĂ´ng.** LÆ°á»›i gáº¯n cá»©ng
        //     danh sĂ¡ch cá»™t sáº½ máº¥t má»™t cá»™t á»Ÿ má»™t trong hai cháº¿ Ä‘á»™. Hai báº£n sao chá»‰ Ä‘á»ƒ thĂªm Má»˜T cá»™t.
        //
        // đŸ”´ **BA LEFT JOIN NHÆ¯NG THá»°C CHáº¤T LĂ€ INNER** â€” chá»— nuá»‘t dĂ²ng tháº­t sá»± cá»§a bĂ¡o cĂ¡o nĂ y:
        //   Nguá»“n ná»‘i `ser_car` âŸ• `ser_ro`, rá»“i ná»‘i tiáº¿p khĂ¡ch/model/hĂ£ng **báº±ng `ro.DealerCode`**:
        //     `left join ser_Customer cus on car.cusid = cus.cusid **and ro.DealerCode = cus.DealerCode**`
        //     `left join ser_mst_Model mdl on car.ModelID = mdl.ModelID **and ro.DealerCode = mdl.DealerCode**`
        //     `join      ser_mst_TradeMark tm on car.TradeMarkCode = tm.TradeMarkCode **and ro.DealerCode = tm.DealerCode**`
        //   Xe **khĂ´ng cĂ³ lá»‡nh sá»­a nĂ o** â‡’ `ro.DealerCode` lĂ  NULL â‡’ cáº£ ba Ä‘iá»u kiá»‡n trĂªn Ä‘á»u sai â‡’ vĂ  vĂ¬
        //   `ser_mst_TradeMark` ná»‘i **TRONG** nĂªn **cáº£ dĂ²ng bá»‹ loáº¡i**. Cá»™ng thĂªm `ro.ROID is not null` vĂ 
        //   `ro.Status in ('PAID','FNS')` náº±m á»Ÿ WHERE â€” hai Ä‘iá»u kiá»‡n nĂ y **tá»± tay huá»·** tĂ­nh cháº¥t LEFT.
        //   â‡’ Ba chá»¯ `left join` á»Ÿ Ä‘Ă¢y lĂ  **trang trĂ­**: káº¿t quáº£ y há»‡t nhÆ° ná»‘i TRONG. Ai Ä‘á»c lÆ°á»›t sáº½ tÆ°á»Ÿng
        //     bĂ¡o cĂ¡o cĂ³ cáº£ xe chÆ°a tá»«ng vĂ o xÆ°á»Ÿng.
        //   â ï¸ Ngay cáº£ khi cĂ³ RO, xe mang mĂ£ hĂ£ng **khĂ´ng cĂ³ trong danh má»¥c `ser_mst_TradeMark`** cÅ©ng **biáº¿n máº¥t**.
        //
        // â ï¸ Bá»™ lá»c hĂ£ng dá»±ng á»Ÿ **Táº¦NG SERVICE**: `"like %" + code + "%"` â‡’ **LIKE hai Ä‘áº§u**, khĂ´ng pháº£i so báº±ng;
        //   vĂ  Ă´ tick gá»­i xuá»‘ng chuá»—i `"hyundai"` (chá»¯ thÆ°á»ng, viáº¿t cá»©ng trong form).
        // â ï¸ Má»‘c ngĂ y: `datediff(day, convert(datetime,'@FromDate',20), ro.CheckInDate) >= 0` vĂ  chiá»u ngÆ°á»£c láº¡i
        //   â‡’ **bao gá»“m cáº£ hai Ä‘áº§u, so theo NGĂ€Y** (bá» pháº§n giá»). Kiá»ƒu 20 = `yyyy-mm-dd hh:mi:ss`.
        // â ï¸ `@DealerCode`, `@FromDate`, `@ToDate` Ä‘á»u **nhĂºng tháº³ng vĂ o chuá»—i SQL** báº±ng `StringUtils.Replace`,
        //   khĂ´ng pháº£i tham sá»‘ â€” cĂ¹ng bá» máº·t tiĂªm SQL nhÆ° #413.
        // â ï¸ `'LS-' + ro.RONO`: sá»‘ lá»‡nh cĂ³ **tiá»n tá»‘ cá»©ng** khi hiá»ƒn thá»‹. `isnull(cus.tel, cus.mobile)`: Ä‘iá»‡n thoáº¡i
        //   Æ°u tiĂªn sá»‘ bĂ n, rÆ¡i vá» di Ä‘á»™ng.
        // đŸ“Œ TĂªn cá»™t MiniHTC lá»‡ch nguá»“n: `ServiceCar.TradeMark` (nguá»“n `TradeMarkCode`), `ModelCode` (nguá»“n `ModelID`),
        //   `ServiceCustomer.CusCode` (nguá»“n `CusID`) â€” Ă¡nh xáº¡ theo Ă NGHÄ¨A, ghi rĂµ á»Ÿ Ä‘Ă¢y Ä‘á»ƒ khá»i tÆ°á»Ÿng sai.
        // ===== đŸ”´ #415 "TOP PHá»¤ TĂ™NG DOANH THU CAO" â€” **KHĂ”NG Sáº®P Xáº¾P, nĂªn KHĂ”NG pháº£i TOP** =====
        // TRACE: `FrmReportPartTopRevenue` (`Views/PartReport`, 218 dĂ²ng) â†’
        //   `InventoryReportService.Ser_InvReportPartTopRevenue` (`Inventory.ReportService.cs:759`)
        //   â†’ WS (`WSCarSv.asmx.cs:24920`) â†’ biz (`BizCarSv.Inventory.Report.cs:6571`).
        //
        // đŸ”´ **Lá»–I Náº¶NG NHáº¤T â€” cĂ¢u cuá»‘i KHĂ”NG cĂ³ `order by`**:
        //     `select @Top * from #tbl_Revenue where AmountFinal > 0;`
        //   Hai cĂ¢u trÆ°á»›c Ä‘Ă³ **cĂ³** `order by ... desc`, nhÆ°ng cáº£ hai Ä‘á»u lĂ  `SELECT â€¦ INTO #tmp` â€”
        //   **ORDER BY trĂªn SELECT INTO khĂ´ng báº£o Ä‘áº£m thá»© tá»± gĂ¬ cáº£**. Äáº¿n cĂ¢u láº¥y `TOP N` thĂ¬ khĂ´ng cĂ²n
        //   tiĂªu chĂ­ sáº¯p xáº¿p nĂ o â‡’ SQL Server tráº£ vá» **N dĂ²ng Báº¤T Ká»²** thoáº£ Ä‘iá»u kiá»‡n.
        //   â‡’ **BĂ¡o cĂ¡o "phá»¥ tĂ¹ng doanh thu cao nháº¥t" khĂ´ng há» tráº£ vá» nhá»¯ng phá»¥ tĂ¹ng doanh thu cao nháº¥t.**
        //     NĂ³ váº«n ra Ä‘Ăºng N dĂ²ng, váº«n cĂ³ sá»‘ tiá»n, váº«n trĂ´ng há»£p lĂ½ â€” nĂªn gáº§n nhÆ° khĂ´ng thá»ƒ phĂ¡t hiá»‡n
        //     báº±ng máº¯t. ÄĂ¢y lĂ  loáº¡i sai tá»‡ nháº¥t: káº¿t quáº£ Ä‘áº¹p nhÆ°ng vĂ´ nghÄ©a.
        //   đŸ“Œ **Cá» Ă Lá»†CH NGUá»’N**: MiniHTC **sáº¯p giáº£m dáº§n theo doanh thu** rá»“i má»›i cáº¯t N, vĂ¬ tĂ¡i hiá»‡n
        //     "N dĂ²ng báº¥t ká»³" lĂ  tĂ¡i hiá»‡n má»™t hĂ nh vi khĂ´ng xĂ¡c Ä‘á»‹nh â€” khĂ´ng thá»ƒ kiá»ƒm chá»©ng, khĂ´ng cĂ³ giĂ¡ trá»‹.
        //     Tráº£ cá» `sourceHasNoOrderBy` Ä‘á»ƒ ngÆ°á»i Ä‘á»c biáº¿t sá»‘ cá»§a WinForm cĂ³ thá»ƒ KHĂC.
        //
        // đŸ”´ **`TOP` ghĂ©p chuá»—i tá»« Ă´ nháº­p cá»§a ngÆ°á»i dĂ¹ng**: táº§ng service lĂ m `"Top " + txtTop.Text.Trim()`
        //   rá»“i biz `StringUtils.Replace(sql, "@Top", strTop)` â‡’ **ná»™i dung Ă´ nháº­p Ä‘i tháº³ng vĂ o cĂ¢u SQL**,
        //   khĂ´ng kiá»ƒm sá»‘, khĂ´ng tham sá»‘ hoĂ¡. Vá»«a lĂ  bá» máº·t **tiĂªm SQL**, vá»«a lĂ  nguá»“n lá»—i cĂº phĂ¡p cĂ¢m.
        //   â ï¸ Ă” Ä‘á»ƒ **trá»‘ng** â‡’ chuá»—i rá»—ng â‡’ cĂ¢u thĂ nh `select  * from â€¦` â‡’ **tráº£ vá» TOĂ€N Bá»˜**, khĂ´ng giá»›i háº¡n.
        //
        // â ï¸ Má»‘c ngĂ y so **CHUá»–I vá»›i cá»™t datetime**: `sto.StockOutTime <= '@ToDate'` vá»›i `@ToDate` chá»‰ cĂ³ ngĂ y
        //   (`yyyy-MM-dd` â‡’ ngáº§m hiá»ƒu 00:00:00) â‡’ **má»i phiáº¿u xuáº¥t trong ngĂ y cuá»‘i sau 0 giá» Ä‘á»u Bá» LOáº I**.
        //   Lá»—i lá»‡ch má»™t ngĂ y kinh Ä‘iá»ƒn, vĂ  nĂ³ im láº·ng. MiniHTC giá»¯ Ä‘Ăºng ngá»¯ nghÄ©a Ä‘Ă³, tráº£ cá» `endDateExclusive`.
        // â ï¸ `sto.Status = 3` â€” tráº¡ng thĂ¡i báº±ng **Sá»**, khĂ´ng pháº£i mĂ£ chá»¯ nhÆ° cĂ¡c báº£ng khĂ¡c cĂ¹ng há»‡.
        // â ï¸ Cá»™t `AmountNoVat` Ä‘Æ°á»£c tĂ­nh á»Ÿ báº£ng táº¡m rá»“i **khĂ´ng bao giá» dĂ¹ng** â€” cĂ¢u gá»™p chá»‰ `sum(Amount)`.
        // â ï¸ `left join Ser_MST_Part` rá»“i `group by part.PartCode` â‡’ dĂ²ng xuáº¥t cĂ³ mĂ£ phá»¥ tĂ¹ng **khĂ´ng cĂ³ trong
        //   danh má»¥c** sáº½ gom chung vĂ o má»™t nhĂ³m NULL. KhĂ´ng máº¥t dĂ²ng, nhÆ°ng **trá»™n nhiá»u mĂ£ lĂ m má»™t**.
        // â ï¸ `where AmountFinal > 0` â‡’ phá»¥ tĂ¹ng doanh thu 0 hoáº·c Ă‚M (tráº£ hĂ ng) **khĂ´ng xuáº¥t hiá»‡n**.
        // â ï¸ `@DealerCode`/`@FromDate`/`@ToDate` nhĂºng tháº³ng vĂ o chuá»—i SQL â€” cĂ¹ng bá» máº·t tiĂªm nhÆ° #413/#414.
        // ===== đŸ”´ #416 "TOP PHá»¤ TĂ™NG Lá»¢I NHUáº¬N CAO" â€” phÆ°Æ¡ng phĂ¡p tĂ­nh giĂ¡ vá»‘n KHĂ”NG PHáº¢I FIFO thĂ¬
        //        GIĂ Vá»N = 0, tá»©c **Lá»¢I NHUáº¬N = DOANH THU** =====
        // TRACE: `FrmReportPartTopProfit` (`Views/PartReport`, 275 dĂ²ng) â†’ `InventoryReportService`
        //   â†’ WS â†’ biz `Ser_InvReportPartTopProfit` (`BizCarSv.Inventory.Report.cs:6729`).
        //
        // đŸ“Œ **KIá»‚M Tá»ªNG CĂI, Äá»ªNG SUY** (Ä‘Ăºng ghi chĂº hĂ ng Ä‘á»£i á»Ÿ #415): hĂ m nĂ y **CĂ“** `order by Profit desc,`
        //   `t.partcode` ngay trong cĂ¢u láº¥y `@Top` â‡’ **KHĂ”NG dĂ­nh lá»—i thiáº¿u ORDER BY cá»§a #415**. Hai bĂ¡o cĂ¡o
        //   sinh Ä‘Ă´i vá» hĂ¬nh thá»©c nhÆ°ng chá»‰ má»™t cĂ¡i há»ng. Suy tá»« cĂ¡i kia lĂ  káº¿t luáº­n sai.
        //
        // đŸ”´ **Lá»–I THáº¬T â€” giĂ¡ vá»‘n báº±ng 0 khi khĂ´ng dĂ¹ng FIFO**:
        //     `case when (select paramvalue from mst_param where paramcode='MCC' â€¦) = 'FIFO'`
        //     `     then sum(giĂ¡ nháº­p Ă— SL + VATâ€¦)`
        //     `     Else '0'`   â† nhĂ¡nh bĂ¬nh quĂ¢n gia quyá»n **Ä‘Ă£ bá»‹ COMMENT háº¿t**
        //     `end TongGiaNhap`
        //   â‡’ Äáº¡i lĂ½ **khĂ´ng cáº¥u hĂ¬nh MCC = FIFO** sáº½ cĂ³ `TongGiaNhap = 0`, vĂ  vĂ¬
        //     `Profit = TongGiaBan âˆ’ TongGiaNhap` nĂªn **toĂ n bá»™ doanh thu bá»‹ bĂ¡o lĂ  lá»£i nhuáº­n**.
        //     BĂ¡o cĂ¡o váº«n cháº¡y, váº«n xáº¿p háº¡ng, váº«n ra sá»‘ Ä‘áº¹p â€” chá»‰ lĂ  má»—i con sá»‘ Ä‘á»u sai vĂ  sai Ráº¤T Lá»N.
        //     KhĂ´ng cáº£nh bĂ¡o, khĂ´ng log, khĂ´ng cĂ¡ch nĂ o nháº­n ra tá»« giao diá»‡n.
        //   â ï¸ NhĂ¡nh `Else` tráº£ **CHUá»–I `'0'`** trong khi nhĂ¡nh kia tráº£ sá»‘ â‡’ `case` trá»™n kiá»ƒu.
        //   đŸ“Œ MiniHTC: tráº£ `costingMethod` + cá» `zeroCostFallback` vĂ  **váº«n tĂ­nh giĂ¡ vá»‘n tháº­t**; Ä‘á»“ng thá»i
        //     tráº£ `profitIfSourceBehaviour` Ä‘á»ƒ tháº¥y nguá»“n sáº½ ra con sá»‘ nĂ o. KhĂ´ng im láº·ng báº¯t chÆ°á»›c.
        //
        // đŸ”´ `and StockOutNo like '%%'` â€” nhĂ¬n nhÆ° **khĂ´ng lá»c gĂ¬**, nhÆ°ng `like` **loáº¡i NULL** â‡’ thá»±c cháº¥t lĂ 
        //   *"chá»‰ láº¥y lĂ´ ÄĂƒ XUáº¤T"*. Má»™t Ä‘iá»u kiá»‡n nghiá»‡p vá»¥ quan trá»ng Ä‘Æ°á»£c viáº¿t dÆ°á»›i dáº¡ng vĂ´ háº¡i.
        // đŸ”´ `left join ser_mst_part p` rá»“i `where p.Dealercode = '@DealerCode'` **á»Ÿ WHERE** â‡’ LEFT join CHáº¾T
        //   (Ä‘Ăºng lá»‡ #414): phá»¥ tĂ¹ng khĂ´ng cĂ³ trong danh má»¥c **biáº¿n máº¥t** khá»i bĂ¡o cĂ¡o lĂ£i.
        // â ï¸ `Status not in ('4','5')` â€” **danh sĂ¡ch ÄEN**: mĂ£ láº¡/NULL **váº«n Ä‘Æ°á»£c tĂ­nh**.
        // â ï¸ Ba má»‘c ngĂ y cĂ¹ng lĂºc: `DateOut` trong khoáº£ng, **vĂ ** `DateIn <= @ToDate` (lĂ´ nháº­p sau ká»³ bá»‹ loáº¡i).
        // â ï¸ GiĂ¡ láº¥y theo thá»© tá»± dá»± phĂ²ng: dĂ²ng chi tiáº¿t phiáº¿u trÆ°á»›c, khĂ´ng cĂ³ thĂ¬ má»›i láº¥y giĂ¡ lÆ°u á»Ÿ lĂ´
        //   (`isnull(sidd.Price, isnull(pf.SIPrice,0))`) â€” **hai nguá»“n giĂ¡ cho cĂ¹ng má»™t lĂ´**.
        // ===== đŸ”´đŸ”´đŸ”´ #791 Bá»” SUNG #417 â€” `Ser_InvReportPartTopRotate`: BAKE `@Top` **KHĂ”NG NHĂY** = INJECTION THáº²NG =====
        // `BizCarSv.Inventory.Report.cs:6902-7124` md5 `da908026` (217 dĂ²ng) â†” báº£n kho `BizCarSv.WH.cs:7357-7580`
        // md5 `809f0c53` (215 dĂ²ng). âª **Cáº·p `_WH` LĂ€NH**: DIFF trá»n hĂ m chá»‰ khĂ¡c handle (`_dbDealer` vs `_dbWH`),
        //   tĂªn hĂ m vĂ  **lá»›p mĂ£ lá»—i** (`TError.ErrCarSv` vs `TError.**ErrCarSv_WH**`) â‡’ khĂ¡c háº³n cáº·p báº£o hiá»ƒm á»Ÿ #790.
        //   â‡’ Ba cáº·p `_WH` Ä‘á»c liĂªn tiáº¿p: #788 lĂ nh Â· #790 **khĂ´ng lĂ nh** Â· #791 lĂ nh â‡’ Ä‘Ăºng nhÆ° #790 Ä‘Ă£ cáº£nh bĂ¡o,
        //     **pháº£i diff tá»«ng cáº·p**, khĂ´ng suy sang nhau.
        //
        // đŸ”´đŸ”´đŸ”´ **`select @Top *` â€” BAKE Má»˜T TOKEN SQL, KHĂ”NG Bá»ŒC NHĂY**
        //   CĂ¢u cuá»‘i cá»§a hĂ m viáº¿t `select **@Top**` rá»“i `*` `from #tbl_Rotate â€¦`, vĂ  cuá»‘i hĂ m:
        //     `strSqlGetData = StringUtils.Replace(strSqlGetData, â€¦, "@FromDate", strFromDate, "@ToDate", strToDate,`
        //     `                                    "@DealerCode", strDealerCode, **"@Top", strTop**);`
        //   â‡’ `@Top` **khĂ´ng náº±m trong cáº·p nhĂ¡y** (khĂ¡c ba cĂ¡i kia) â‡’ giĂ¡ trá»‹ client gá»­i Ä‘Æ°á»£c **ghĂ©p tháº³ng thĂ nh cĂº phĂ¡p SQL**.
        //     NgÆ°á»i gá»i bĂ¬nh thÆ°á»ng truyá»n `"top 20"`; nhÆ°ng báº¥t ká»³ chuá»—i nĂ o cÅ©ng vĂ o Ä‘Æ°á»£c vá»‹ trĂ­ Ä‘Ă³.
        //   â‡’ **Náº·ng hÆ¡n #768**: á»Ÿ Ä‘Ă³ chuá»—i bá»‹ bake **bĂªn trong nhĂ¡y** (muá»‘n thoĂ¡t pháº£i cĂ³ dáº¥u `'`); á»Ÿ Ä‘Ă¢y **khĂ´ng cáº§n**
        //     dáº¥u nhĂ¡y nĂ o cáº£. ÄĂ¢y lĂ  bake á»Ÿ vá»‹ trĂ­ **cĂº phĂ¡p**, khĂ´ng pháº£i vá»‹ trĂ­ **giĂ¡ trá»‹**.
        //
        // đŸ”´đŸ”´ **BA THAM Sá» CĂ’N Láº I BAKE TRONG NHĂY** â€” `and p.dealercode = '@DealerCode'` (2 chá»—) Â·
        //   `and spi.DateIn >= '@FromDate'` / `<= '@ToDate'` Â· `and spi.DateOut >= '@FromDate'` / `<= '@ToDate'`
        //   â‡’ cĂ¹ng há» bake-chuá»—i Ä‘Ă£ ghi á»Ÿ #768, vĂ  **`<= '@ToDate'` trĂªn cá»™t DATETIME â‡’ máº¥t trá»n ngĂ y cuá»‘i** (#415):
        //     phiáº¿u nháº­p/xuáº¥t lĂºc 08:00 ngĂ y `ToDate` **khĂ´ng Ä‘Æ°á»£c tĂ­nh** vĂ o bĂ¡o cĂ¡o luĂ¢n chuyá»ƒn.
        //
        // đŸ”´ **HAI `ORDER BY` VĂ” NGHÄ¨A TRĂN `SELECT â€¦ INTO`** (#415): `select â€¦ into **#IN** â€¦ group by t.Partid`
        //   `**order by t.partid**;` vĂ  y há»‡t cho `into #OUT`. Báº£ng táº¡m **khĂ´ng giá»¯ thá»© tá»±**, vĂ  cĂ¢u tráº£ vá» Ä‘Ă£ cĂ³
        //   `order by` riĂªng â‡’ hai láº§n sáº¯p xáº¿p nĂ y **khĂ´ng Ä‘á»•i káº¿t quáº£, chá»‰ tá»‘n cĂ´ng**. (#417 Ä‘Ă£ kiá»ƒm `order by` cá»§a cĂ¢u
        //   `@Top` vĂ  káº¿t luáº­n "khĂ´ng dĂ­nh #415" â€” Ä‘Ăºng cho cĂ¢u ÄĂ“; hai cĂ¢u `INTO` nĂ y thĂ¬ cĂ³, nay ghi bá»• sung.)
        // ===== đŸ”´ #417 "PHá»¤ TĂ™NG LUĂ‚N CHUYá»‚N NHANH" â€” thá»© tá»± sáº¯p xáº¿p **MĂ‚U THUáºªN vá»›i chĂº thĂ­ch cá»§a chĂ­nh nĂ³**
        //        vĂ  phĂ©p ná»‘i TRONG lĂ m **biáº¿n máº¥t Ä‘Ăºng nhĂ³m hĂ ng cáº§n cáº£nh bĂ¡o** =====
        // TRACE: `FrmReportPartTopRotate` (`Views/PartReport`, 286 dĂ²ng) â†’ `InventoryReportService` â†’ WS
        //   â†’ biz `Ser_InvReportPartTopRotate` (`BizCarSv.Inventory.Report.cs:6902`).
        //
        // đŸ“Œ Kiá»ƒm ORDER BY (lá»‡ #415): hĂ m nĂ y **CĂ“** `order by` trong chĂ­nh cĂ¢u láº¥y `@Top` â‡’ **khĂ´ng** dĂ­nh lá»—i
        //   cá»§a #415. Ba bĂ¡o cĂ¡o cĂ¹ng há»: #415 há»ng, #416 lĂ nh, #417 lĂ nh. **Kiá»ƒm tá»«ng cĂ¡i, Ä‘á»«ng suy.**
        //
        // đŸ”´ **NHÆ¯NG HÆ¯á»NG Sáº®P Xáº¾P Tá»° MĂ‚U THUáºªN**. ChĂº thĂ­ch ngay Ä‘áº§u hĂ m ghi thá»© tá»± Æ°u tiĂªn:
        //     `--1: So luong xuat / --2: So luong nhap / --3: So lan xuat / --4: So lan nhap`
        //   CĂ²n cĂ¢u lá»‡nh tháº­t lĂ :
        //     `order by Outquantity desc, InQuantity **asc**, SoLanXuat **asc**, SoLanNhap **desc**`
        //   â‡’ TiĂªu chĂ­ phá»¥ `SoLanXuat asc` xáº¿p **phá»¥ tĂ¹ng cĂ³ ĂT láº§n xuáº¥t kho lĂªn TRĂN** â€” ngÆ°á»£c háº³n vá»›i
        //     nghÄ©a "luĂ¢n chuyá»ƒn nhanh". Bá»‘n cá»™t Ä‘áº£o chiá»u xen káº½ desc/asc/asc/desc, khĂ´ng khá»›p báº¥t ká»³
        //     cĂ¡ch hiá»ƒu máº¡ch láº¡c nĂ o vá» tá»‘c Ä‘á»™ luĂ¢n chuyá»ƒn.
        //   đŸ“Œ ÄĂ¢y lĂ  **NGHI Váº¤N cĂ³ cÄƒn cá»©**, khĂ´ng pháº£i káº¿t luáº­n: hÆ°á»›ng sáº¯p lĂ  Ă½ Ä‘á»“ nghiá»‡p vá»¥, tĂ´i khĂ´ng
        //     tá»± sá»­a. Port **giá»¯ nguyĂªn 1:1** vĂ  tráº£ `sortDirectionSuspect` + `sortSpec` Ä‘á»ƒ ngÆ°á»i biáº¿t nghiá»‡p vá»¥ chá»‘t.
        //
        // đŸ”´ **`#IN join #OUT on partid` lĂ  ná»‘i TRONG** â‡’ phá»¥ tĂ¹ng **chá»‰ nháº­p mĂ  chÆ°a xuáº¥t láº§n nĂ o** trong ká»³
        //   **biáº¿n máº¥t hoĂ n toĂ n** khá»i bĂ¡o cĂ¡o. MĂ  Ä‘Ă³ chĂ­nh lĂ  nhĂ³m hĂ ng **á»© Ä‘á»ng** â€” thá»© Ä‘Ă¡ng pháº£i nhĂ¬n tháº¥y nháº¥t.
        //   TÆ°Æ¡ng tá»±, hĂ ng bĂ¡n ra tá»« tá»“n ká»³ trÆ°á»›c (ká»³ nĂ y khĂ´ng nháº­p) cÅ©ng biáº¿n máº¥t. â†’ cá» `inOnly`/`outOnly`.
        //
        // đŸ”´ `select DISTINCT` rá»“i má»›i `sum(Quantity)` vĂ  `count(StockInID)`: DISTINCT tráº£i trĂªn **chĂ­n cá»™t**
        //   (gá»“m cáº£ `Quantity`), nĂªn **hai dĂ²ng chi tiáº¿t cĂ¹ng phiáº¿u, cĂ¹ng phá»¥ tĂ¹ng, CĂ™NG sá»‘ lÆ°á»£ng** bá»‹ gá»™p lĂ m má»™t
        //   â‡’ **tá»•ng sá»‘ lÆ°á»£ng vĂ  sá»‘ láº§n Ä‘á»u bá»‹ Äáº¾M THIáº¾U**. Sai Ă¢m tháº§m, chá»‰ lá»™ khi Ä‘á»‘i chiáº¿u phiáº¿u gá»‘c.
        //
        // â ï¸ `left join ser_mst_part p` rá»“i `where p.dealercode = '@DealerCode'` á»Ÿ WHERE â‡’ **LEFT join CHáº¾T**
        //   (lá»‡ #414, láº§n thá»© ba trong cá»¥m nĂ y). â ï¸ `and p.PartId is not null` Ä‘áº·t sau ná»‘i TRONG â‡’ **thá»«a**.
        // â ï¸ `sti.Status = '3'` â€” **chuá»—i**, trong khi #415 cĂ¹ng Ă½ nghÄ©a láº¡i viáº¿t `= 3` **sá»‘**. CĂ¹ng há»‡, hai lá»‘i viáº¿t.
        // â ï¸ Má»‘c `<= '@ToDate'` trĂªn cá»™t ngĂ y â‡’ **máº¥t trá»n ngĂ y cuá»‘i** (lá»‡ #415).
        // ===== đŸ”´ #419 "PHá»¤ TĂ™NG BIáº¾N Äá»˜NG GIĂ" â€” `CountPrice` **khĂ´ng pháº£i sá»‘ láº§n nháº­p** =====
        // TRACE: `FrmReportPartVariationPrice` â†’ `InventoryReportService.Ser_InvReportPartTopVariationPrice`
        //   â†’ WS â†’ biz `Ser_InvReportPartTopVariationPrice` (`BizCarSv.Inventory.Report.cs:7125`).
        //
        // đŸ“Œ Kiá»ƒm ORDER BY (lá»‡ #415): hĂ m nĂ y **CĂ“** `order by countPrice desc` trong chĂ­nh cĂ¢u láº¥y `@Top`.
        //   Bá»‘n bĂ¡o cĂ¡o cĂ¹ng há» Ä‘Ă£ kiá»ƒm: **#415 há»ng Â· #416 lĂ nh Â· #417 lĂ nh Â· #419 lĂ nh**. ÄĂºng nhÆ° Ä‘Ă£ ghi:
        //   kiá»ƒm tá»«ng cĂ¡i, suy tá»« cĂ¡i bĂªn cáº¡nh lĂ  sai.
        //
        // đŸ”´ **`count(price)` Äáº¾M Sá» Má»¨C GIĂ KHĂC NHAU, KHĂ”NG PHáº¢I Sá» Láº¦N NHáº¬P** â€” vĂ¬ báº£ng táº¡m dá»±ng báº±ng
        //   `select DISTINCT` trĂªn `(partid, partcode, vieName, unit, price, status)`. Nháº­p **50 láº§n cĂ¹ng má»™t giĂ¡**
        //   â‡’ DISTINCT gá»™p cĂ²n **má»™t** dĂ²ng â‡’ `CountPrice = 1`.
        //   â‡’ Vá»›i Ă½ Ä‘á»“ "biáº¿n Ä‘á»™ng giĂ¡" thĂ¬ Ä‘Ă¢y lĂ  **Ä‘Ăºng** (Ä‘áº¿m sá»‘ má»©c giĂ¡ Ä‘Ă£ tá»«ng nháº­p), nhÆ°ng **tĂªn cá»™t nĂ³i dá»‘i**:
        //     ai Ä‘á»c `CountPrice` mĂ  hiá»ƒu lĂ  "sá»‘ láº§n nháº­p" sáº½ dĂ¹ng sai con sá»‘. MiniHTC Ä‘áº·t tĂªn rĂµ:
        //     `distinctPriceCount`, vĂ  tráº£ thĂªm `stockInLineCount` (sá»‘ dĂ²ng nháº­p tháº­t) Ä‘á»ƒ phĂ¢n biá»‡t hai khĂ¡i niá»‡m.
        //   â ï¸ Há»‡ quáº£ kĂ¨m: `MinPrice`/`MaxPrice` cÅ©ng tĂ­nh trĂªn **táº­p giĂ¡ DUY NHáº¤T**, khĂ´ng theo trá»ng sá»‘ láº§n nháº­p.
        //
        // â ï¸ `count(price)` cá»§a SQL **bá» qua NULL** â‡’ phá»¥ tĂ¹ng mĂ  má»i dĂ²ng nháº­p Ä‘á»u thiáº¿u giĂ¡ sáº½ hiá»‡n vá»›i
        //   `CountPrice = 0`, `Min/Max = NULL` â€” váº«n cĂ³ máº·t trong bĂ¡o cĂ¡o nhÆ°ng vĂ´ nghÄ©a. â†’ `rowsWithoutPrice`.
        // â ï¸ `st.Status` náº±m trong danh sĂ¡ch DISTINCT nhÆ°ng WHERE Ä‘Ă£ ghim `Status = '3'` â‡’ cá»™t háº±ng, **thá»«a**.
        // â ï¸ `join Ser_mst_part` lĂ  ná»‘i TRONG â‡’ phá»¥ tĂ¹ng khĂ´ng cĂ³ trong danh má»¥c **biáº¿n máº¥t** (nháº¥t quĂ¡n vá»›i
        //   #416/#417 â€” cáº£ cá»¥m bĂ¡o cĂ¡o kho Ä‘á»u loáº¡i nhĂ³m nĂ y).
        // â ï¸ Má»‘c `st.StockinDate <= '@ToDate'` â‡’ **máº¥t trá»n ngĂ y cuá»‘i** (lá»‡ #415). â ï¸ `@Top` váº«n ghĂ©p chuá»—i
        //   tá»« Ă´ nháº­p, khĂ´ng tham sá»‘ hoĂ¡ (lá»‡ #415).
        // â ï¸ Chá»‰ xĂ©t **giĂ¡ NHáº¬P** (`Ser_Inv_StockInDetail.price`), khĂ´ng dĂ­nh gĂ¬ tá»›i giĂ¡ bĂ¡n.
        // ===== đŸ”´ #421 PHá»¤ TĂ™NG CHáº M Tá»’N Tá»I THIá»‚U â€” háº±ng tĂªn **"WareHouse"** tháº­t ra lĂ  má»™t **NGĂ€Y**,
        //        vĂ  nĂ³ Ă¢m tháº§m kĂ©o má»‘c bĂ¡o cĂ¡o vá» **31-12-2017** =====
        // TRACE (thĂ¢n WS trÆ°á»›c, lá»‡ #405): `FrmOrderPartStockSearch.DoPaging` / `FrmReportPartMinQuantity`
        //   â†’ `InventoryReportService.Ser_InvReportPartMinQuantity` (`Inventory.ReportService.cs:724`)
        //   â†’ WS `Ser_InvReportPartMinQuantity` (`WSCarSv.asmx.cs:24889`)
        //   â†’ biz **`Ser_InvReportPartMinQuantity_New20181027`** (`Inventory.Report.cs:6395`).
        //   â ï¸ Báº£n **khĂ´ng háº­u tá»‘** á»Ÿ `:6170` **KHĂ”NG pháº£i báº£n LIVE** â€” WS gá»i báº£n `_New20181027`.
        //
        // đŸ”´ **Háº°NG NĂ“I Dá»I + Má»C NGĂ€Y Bá» Káº¸P**. Khá»‘i `#region // Refine and Check` cá»§a biz:
        //     `if (StringUtils.StringCompareIgnoreCase(strToDate, TConst.HTCConst.HTC_WareHouse) < 1)`
        //     `    strToDate = TConst.HTCConst.HTC_WareHouse;`
        //   TĂªn háº±ng Ä‘á»c nhÆ° má»™t **mĂ£ kho**, nhÆ°ng giĂ¡ trá»‹ tháº­t lĂ  `"2017-12-31"` (`Const.Main.cs:138`) â€” **má»™t NGĂ€Y**.
        //   `StringCompareIgnoreCase` chá»‰ lĂ  `string.Compare(..., true)` â‡’ **SO CHUá»–I**, vĂ  `< 1` nghÄ©a lĂ  **<=**.
        //   â‡’ Má»i má»‘c ngĂ y **sáº¯p chuá»—i khĂ´ng lá»›n hÆ¡n `"2017-12-31"` Ä‘á»u bá»‹ KĂ‰O vá» 31-12-2017**. BĂ¡o cĂ¡o khĂ´ng thá»ƒ
        //     nhĂ¬n tá»“n kho trÆ°á»›c má»‘c Ä‘Ă³, vĂ  **khĂ´ng cĂ³ gĂ¬ bĂ¡o ráº±ng ngĂ y Ä‘Ă£ bá»‹ Ä‘á»•i**.
        //
        // đŸ”´ **NGÆ¯á»œI Gá»ŒI TRUYá»€N NGĂ€Y SAI Äá»NH Dáº NG**: `FrmOrderPartStockSearch` gá»i vá»›i `DateTime.Now.ToString()`
        //   â€” **Ä‘á»‹nh dáº¡ng theo vÄƒn hoĂ¡ mĂ¡y tráº¡m**, khĂ´ng pháº£i `yyyy-MM-dd`. Hai Ä‘Æ°á»ng Ä‘á»u há»ng:
        //     Â· MĂ¡y dĂ¹ng `dd/MM/yyyy` (vi-VN) â‡’ chuá»—i báº¯t Ä‘áº§u báº±ng `"0"`/`"1"`/`"2"` â‡’ so chuá»—i **nhá» hÆ¡n** `"2017-â€¦"`
        //       trong háº§u háº¿t trÆ°á»ng há»£p â‡’ **bá»‹ káº¹p vá» 2017-12-31**: mĂ n hĂ¬nh luĂ´n xem tá»“n kho cá»§a **cuá»‘i 2017**.
        //     Â· MĂ¡y dĂ¹ng `M/d/yyyy` (en-US) â‡’ cĂ³ thá»ƒ **khĂ´ng** bá»‹ káº¹p, nhÆ°ng khi Ä‘Ă³ chuá»—i `"9/7/2026 8:30:00 PM"`
        //       Ä‘Æ°á»£c nhĂ©t tháº³ng vĂ o SQL lĂ m má»‘c ngĂ y â‡’ **Ă©p kiá»ƒu sai hoáº·c lá»‡ch ngĂ y**.
        //   â‡’ CĂ¹ng má»™t mĂ n, **hai mĂ¡y cáº¥u hĂ¬nh vĂ¹ng khĂ¡c nhau cho ra hai káº¿t quáº£ khĂ¡c nhau**. Im láº·ng cáº£ hai chiá»u.
        //   đŸ“Œ MiniHTC nháº­n `toDate` kiá»ƒu ngĂ y tháº­t; tráº£ `clampedToFloor` + `floorDate` khi má»‘c rÆ¡i vĂ o vĂ¹ng bá»‹ káº¹p.
        //
        // đŸ”´ **PHĂ‚N TRANG GIáº¢** á»Ÿ `FrmOrderPartStockSearch.DoPaging(int _currPage)`: hĂ m **bá» qua háº³n tham sá»‘**
        //   `_currPage`, gá»i bĂ¡o cĂ¡o láº¥y **toĂ n bá»™** rá»“i gĂ¡n cáº£ táº­p vĂ o lÆ°á»›i. Lá»i gá»i cĂ³ phĂ¢n trang tháº­t
        //   (`MstPartGet2GetPaging(..., out myRowCount)`) **Ä‘Ă£ bá»‹ comment**, nĂªn `myRowCount` **khĂ´ng bao giá» Ä‘Æ°á»£c gĂ¡n**
        //   â‡’ nhĂ£n `"Trang: x/y"` tĂ­nh tá»« má»™t biáº¿n rá»—ng, cĂ²n nĂºt **Trang sau/Trang trÆ°á»›c chá»‰ Ä‘á»•i con sá»‘ trĂªn nhĂ£n**.
        //   NgÆ°á»i dĂ¹ng tháº¥y giao diá»‡n phĂ¢n trang Ä‘áº§y Ä‘á»§ mĂ  **khĂ´ng cĂ³ phĂ¢n trang nĂ o cáº£**.
        //
        // â ï¸ `left join ser_mst_part p` rá»“i `where p.IsActive='1' and p.DealerCode='@DealerCode'` á»Ÿ WHERE
        //   â‡’ **LEFT join CHáº¾T** (lá»‡ #414 â€” láº§n thá»© tÆ° trong cá»¥m kho nĂ y).
        // â ï¸ Äiá»u kiá»‡n `Minquantity >= SLC` bá»‹ **comment** trong cĂ¢u gá»™p rá»“i Ä‘áº·t láº¡i á»Ÿ cĂ¢u cuá»‘i
        //   (`select * from #tbl_Final where Minquantity >= SLC`) â€” port theo dĂ²ng ACTIVE.
        // â ï¸ `'1' as Factor` â€” cá»™t háº±ng viáº¿t cá»©ng, khĂ´ng pháº£i dá»¯ liá»‡u.
        // ===== đŸ”´ #422 Báº¢N `_WH` **KHĂ”NG CĂ“** khá»‘i káº¹p ngĂ y â€” hai mĂ n, hai Má»C THá»œI GIAN khĂ¡c nhau =====
        // Diff hai hĂ m LIVE (bá» khoáº£ng tráº¯ng + Ä‘á»‹nh tuyáº¿n CSDL + cĂ¡ch ghi log):
        //   `Ser_InvReportPartMinQuantity_New20181027`     (`Inventory.Report.cs:6395-6570`, 166 dĂ²ng)
        //   `Ser_InvReportPartMinQuantity_WH_New20181027`  (`WH.cs:7976-8150`,               169 dĂ²ng)
        // đŸ“Œ Äáº¿m chuá»—i (lá»‡ #413 â€” Ä‘á»«ng Ä‘á»c lÆ°á»›t): `Minquantity >= SLC` 2=2 Â· `IsActive='1'` 1=1 Â· `as Factor` 1=1
        //   Â· `23:59:59` 1=1 Â· **`HTC_WareHouse` 2 á»Ÿ báº£n Main, 0 á»Ÿ báº£n `_WH`**.
        //   â‡’ Báº£n `_WH` **KHĂ”NG cĂ³ khá»‘i `#region // Refine and Check`**, tá»©c **khĂ´ng káº¹p má»‘c vá» 2017-12-31**.
        //
        // đŸ”´ GhĂ©p vá»›i #421 thĂ¬ há»‡ quáº£ ráº¥t lá»›n: ngÆ°á»i gá»i truyá»n `DateTime.Now.ToString()` theo vÄƒn hoĂ¡ mĂ¡y,
        //   chuá»—i Ä‘Ă³ thÆ°á»ng **thua** `"2017-12-31"` khi so chuá»—i â‡’
        //     Â· mĂ n **Main**: bá»‹ káº¹p â‡’ bĂ¡o cĂ¡o tá»“n kho **cuá»‘i nÄƒm 2017**;
        //     Â· mĂ n **kho (`_WH`)**: khĂ´ng káº¹p â‡’ bĂ¡o cĂ¡o **Ä‘Ăºng ngĂ y yĂªu cáº§u**.
        //   CĂ¹ng má»™t phá»¥ tĂ¹ng, cĂ¹ng má»™t lĂºc, **hai mĂ n cho hai danh sĂ¡ch "cháº¡m tá»“n tá»‘i thiá»ƒu" khĂ¡c háº³n nhau**,
        //   lá»‡ch nhau nhiá»u NÄ‚M dá»¯ liá»‡u â€” vĂ  khĂ´ng mĂ n nĂ o nĂ³i mĂ¬nh Ä‘ang xem má»‘c nĂ o.
        // đŸ“Œ MiniHTC thĂªm `scope`: `main` (máº·c Ä‘á»‹nh, cĂ³ káº¹p) Â· `wh` (khĂ´ng káº¹p, Ä‘Ăºng báº£n `_WH`). Cáº£ hai Ä‘á»u tráº£
        //   `effectiveDate` Ä‘á»ƒ má»‘c tháº­t luĂ´n nhĂ¬n tháº¥y Ä‘Æ°á»£c.
        // đŸ“ Thá»‘ng kĂª twin `_WH` tá»›i #422: **giá»‘ng há»‡t** #406, #407, #409, #418 Â· **lá»‡ch tháº­t** #378, #413, #422.
        //   â‡’ 3/7 lá»‡ch. Tá»‰ lá»‡ cao hÆ¡n háº³n cáº£m giĂ¡c ban Ä‘áº§u â€” khĂ´ng bao giá» Ä‘Æ°á»£c suy tá»« hĂ m bĂªn cáº¡nh.
        // ===== đŸ”´ #423 `Ser_Inv_OrderInshipment_GetAll_01` â€” tĂªn nĂ³i **"HĂ€NG ÄANG Vá»€"**, thĂ¢n Ä‘á»c
        //        **PHá»¤ TĂ™NG MĂ€ Lá»†NH Sá»¬A ÄANG CHá»œ** =====
        // TRACE: `FrmPartROSearch.DoPaging` â†’ `PartOrderService.Ser_Inv_OrderInshipment_GetAll_01`
        //   (`PartOrderService.cs:23`) â†’ WS (`WSCarSv.asmx.cs:23891`) â†’ biz (`BizCarSv.PartOrder.cs:3985`).
        //
        // đŸ”´ **TĂN HĂ€M SAI NGHÄ¨A HOĂ€N TOĂ€N.** `OrderInshipment` gá»£i Ă½ *hĂ ng Ä‘áº·t Ä‘ang trĂªn Ä‘Æ°á»ng vá»*, nhÆ°ng SQL
        //   tháº­t Ä‘á»c `ser_Ro` âŸ• `Ser_ROPartItems` vá»›i `ro.status = 'w4p'` (**chá» phá»¥ tĂ¹ng**) â€” tá»©c lĂ  **NHU Cáº¦U**
        //   phá»¥ tĂ¹ng cá»§a cĂ¡c lá»‡nh sá»­a Ä‘ang treo, **khĂ´ng pháº£i hĂ ng trong váº­n chuyá»ƒn**.
        //   đŸ“Œ Quan trá»ng cho MiniHTC: chĂº thĂ­ch á»Ÿ endpoint tá»“n kho tá»‘i Æ°u (`inShipmentNotModelled`) Ä‘ang ná»£
        //     khĂ¡i niá»‡m *"hĂ ng Ä‘ang vá»"* â€” **KHĂ”NG Ä‘Æ°á»£c láº¥y hĂ m nĂ y láº¥p vĂ o**, hai khĂ¡i niá»‡m khĂ¡c háº³n nhau.
        //     Láº¥p nháº§m sáº½ cá»™ng nhu cáº§u vĂ o tá»“n kho. Ná»£ Ä‘Ă³ váº«n cĂ²n, ghi rĂµ á»Ÿ Ä‘Ă¢y.
        //
        // đŸ”´ `ro.status = 'w4p'` â€” literal **CHá»® THÆ¯á»œNG**, trong khi mĂ£ tráº¡ng thĂ¡i kháº¯p há»‡ Ä‘á»u CHá»® HOA.
        //   Cháº¡y Ä‘Æ°á»£c lĂ  nhá» Ä‘á»‘i chiáº¿u (collation) khĂ´ng phĂ¢n biá»‡t hoa thÆ°á»ng; Ä‘á»•i sang collation phĂ¢n biá»‡t
        //   thĂ¬ cĂ¢u nĂ y **tráº£ rá»—ng, khĂ´ng bĂ¡o lá»—i**.
        // đŸ”´ `left join Ser_ROPartItems` vĂ  `left join Ser_MST_Part` rá»“i `where part.IsActive = '@IsActive'`
        //   â‡’ **LEFT join CHáº¾T** (lá»‡ #414 â€” **láº§n thá»© nÄƒm**). Lá»‡nh sá»­a chÆ°a cĂ³ dĂ²ng phá»¥ tĂ¹ng nĂ o **biáº¿n máº¥t**,
        //   dĂ¹ Ä‘Ă³ chĂ­nh lĂ  lá»‡nh Ä‘ang chá» phá»¥ tĂ¹ng.
        // đŸ”´ `Row_Number() over (order by part.PartId desc)` â€” **thá»© tá»± phĂ¢n trang theo mĂ£ ká»¹ thuáº­t phá»¥ tĂ¹ng**,
        //   khĂ´ng theo lá»‡nh sá»­a, khĂ´ng theo ngĂ y. NgÆ°á»i dĂ¹ng láº­t trang tháº¥y dá»¯ liá»‡u nháº£y khĂ´ng theo logic nĂ o.
        // â ï¸ `'BG-' + ro.RoNo` â€” tiá»n tá»‘ cá»©ng. Äá»‘i chiáº¿u #414: cĂ¹ng cá»™t `RONo` nhÆ°ng bĂ¡o cĂ¡o kia gáº¯n `'LS-'`.
        //   **CĂ¹ng má»™t sá»‘ lá»‡nh, hai bĂ¡o cĂ¡o in ra hai tiá»n tá»‘ khĂ¡c nhau** â€” khĂ´ng thá»ƒ Ä‘á»‘i chiáº¿u chĂ©o báº±ng máº¯t.
        // â ï¸ `part.IsActive = '@IsActive'` **nhĂºng chuá»—i** (StringUtils.Replace), khĂ´ng tham sá»‘ hoĂ¡.
        // đŸ“Œ PhĂ¢n trang á»Ÿ form nĂ y lĂ  **THáº¬T** (truyá»n `page_size`, `currentPage`, `out myRowCount`) â€” **khĂ¡c háº³n**
        //   `FrmOrderPartStockSearch` á»Ÿ #421 (phĂ¢n trang giáº£). CĂ¹ng thÆ° má»¥c, cĂ¹ng kiá»ƒu mĂ n, má»™t cĂ¡i cháº¡y má»™t cĂ¡i khĂ´ng.
        //   â ï¸ NhÆ°ng `DoPaging(int _currPage)` váº«n **khĂ´ng dĂ¹ng tham sá»‘** `_currPage` mĂ  Ä‘á»c field `currentPage` â€”
        //     may lĂ  nĂºt báº¥m gĂ¡n field trÆ°á»›c khi gá»i, nĂªn váº«n Ä‘Ăºng. Tham sá»‘ thá»«a lĂ  máº§m lá»—i.
        app.MapGet("/api/report/ro-waiting-parts", async (AppDbContext db, ITenantContext t,
            string? dealer, int? page, int? pageSize) =>
        {
            var size = pageSize is > 0 ? pageSize!.Value : 30;   // form máº·c Ä‘á»‹nh 30
            var cur = page is > 0 ? page!.Value : 1;

            // ro.status = 'w4p' (chá»¯ thÆ°á»ng trong nguá»“n) â€” so KHĂ”NG phĂ¢n biá»‡t hoa thÆ°á»ng, Ä‘Ăºng collation nguá»“n.
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId
                    && r.Status.ToLower() == "w4p"
                    && (dealer == null || r.DealerCode == dealer))
                .Select(r => new { r.Id, r.RONo, r.DealerCode }).ToListAsync();
            var roIds = ros.Select(r => r.Id).ToHashSet();
            var roById = ros.ToDictionary(r => r.Id);

            var items = await db.RoPartItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId)).AsNoTracking().ToListAsync();
            var activeParts = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1")
                .Select(p => new { p.PartCode, p.PartName, p.EngName, p.Unit }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());

            // LEFT join CHáº¾T: lá»‡nh sá»­a khĂ´ng cĂ³ dĂ²ng phá»¥ tĂ¹ng, hoáº·c phá»¥ tĂ¹ng khĂ´ng active â‡’ Máº¤T DĂ’NG.
            var rosWithoutLines = ros.Count(r => !items.Any(i => i.RoId == r.Id));
            var droppedInactivePart = items.Count(i => !activeParts.ContainsKey(i.PartCode));

            var all = items.Where(i => activeParts.ContainsKey(i.PartCode)).Select(i =>
            {
                var ro = roById[i.RoId];
                var pm = activeParts[i.PartCode];
                return new
                {
                    dealerCode = ro.DealerCode,
                    roId = ro.Id,
                    roNo = "BG-" + ro.RONo,          // tiá»n tá»‘ cá»©ng cá»§a nguá»“n
                    partCode = i.PartCode,
                    engName = pm.EngName,
                    vieName = pm.PartName,
                    unit = pm.Unit,
                    quantity = i.NeedQty,
                    vat = i.Vat,
                    note = i.Note,
                };
            })
            // Row_Number() over (order by part.PartId desc) â€” nguá»“n sáº¯p theo MĂƒ PHá»¤ TĂ™NG giáº£m dáº§n.
            .OrderByDescending(x => x.partCode).ToList();

            var total = all.Count;
            var rows = all.Skip((cur - 1) * size).Take(size).ToList();
            var pageCount = size == 0 ? 0 : (total % size > 0 ? total / size + 1 : total / size);

            return Results.Ok(new
            {
                count = rows.Count, total, page = cur, pageSize = size, pageCount,
                nameLiesNote = "TĂªn hĂ m Ser_Inv_OrderInshipment_GetAll_01 gá»£i Ă½ 'hĂ ng Ä‘ang vá»', nhÆ°ng thĂ¢n Ä‘á»c "
                    + "ser_Ro + Ser_ROPartItems vá»›i ro.status = 'w4p' (chá» phá»¥ tĂ¹ng) â‡’ Ä‘Ă¢y lĂ  NHU Cáº¦U phá»¥ tĂ¹ng "
                    + "cá»§a lá»‡nh sá»­a Ä‘ang treo, KHĂ”NG pháº£i hĂ ng trong váº­n chuyá»ƒn.",
                inShipmentDebtNote = "KHĂ”NG Ä‘Æ°á»£c dĂ¹ng sá»‘ nĂ y láº¥p cho inShipment á»Ÿ bĂ¡o cĂ¡o tá»“n kho tá»‘i Æ°u â€” láº¥p "
                    + "nháº§m lĂ  cá»™ng NHU Cáº¦U vĂ o Tá»’N KHO. Ná»£ 'hĂ ng Ä‘ang vá»' váº«n cĂ²n nguyĂªn.",
                statusLiteralNote = "Nguá»“n so ro.status = 'w4p' viáº¿t CHá»® THÆ¯á»œNG trong khi mĂ£ tráº¡ng thĂ¡i kháº¯p há»‡ "
                    + "Ä‘á»u CHá»® HOA; cháº¡y Ä‘Æ°á»£c nhá» collation khĂ´ng phĂ¢n biá»‡t hoa thÆ°á»ng. Äá»•i collation â‡’ tráº£ rá»—ng, "
                    + "khĂ´ng bĂ¡o lá»—i.",
                rosWithoutLines, droppedInactivePart,
                deadLeftJoinNote = "Hai left join bá»‹ WHERE part.IsActive giáº¿t â‡’ lá»‡nh sá»­a CHÆ¯A cĂ³ dĂ²ng phá»¥ tĂ¹ng "
                    + "biáº¿n máº¥t, dĂ¹ Ä‘Ă³ chĂ­nh lĂ  lá»‡nh Ä‘ang chá» phá»¥ tĂ¹ng (lá»‡ #414, láº§n thá»© nÄƒm).",
                orderNote = "Nguá»“n Ä‘Ă¡nh sá»‘ dĂ²ng báº±ng Row_Number() over (order by part.PartId desc) â‡’ thá»© tá»± phĂ¢n "
                    + "trang theo MĂƒ Ká»¸ THUáº¬T phá»¥ tĂ¹ng, khĂ´ng theo lá»‡nh sá»­a hay ngĂ y.",
                prefixNote = "Nguá»“n gáº¯n tiá»n tá»‘ cá»©ng 'BG-' vĂ o RONo; bĂ¡o cĂ¡o á»Ÿ #414 gáº¯n 'LS-' cho CĂ™NG cá»™t â‡’ "
                    + "cĂ¹ng má»™t sá»‘ lá»‡nh, hai bĂ¡o cĂ¡o in hai tiá»n tá»‘ khĂ¡c nhau.",
                pagingRealNote = "PhĂ¢n trang á»Ÿ form nĂ y lĂ  THáº¬T (khĂ¡c #421 phĂ¢n trang giáº£) â€” nhÆ°ng DoPaging(int "
                    + "_currPage) váº«n khĂ´ng dĂ¹ng tham sá»‘ mĂ  Ä‘á»c field currentPage; tham sá»‘ thá»«a lĂ  máº§m lá»—i.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/part-min-quantity", async (AppDbContext db, ITenantContext t,
            DateTime? toDate, string? dealer, string? scope) =>
        {
            // Má»‘c sĂ n cá»§a nguá»“n: háº±ng TĂN LĂ€ "WareHouse" nhÆ°ng GIĂ TRá» lĂ  ngĂ y 2017-12-31.
            // đŸ”´ Báº£n _WH KHĂ”NG cĂ³ khá»‘i káº¹p nĂ y â‡’ scope=wh thĂ¬ bá» qua sĂ n.
            var isWh = string.Equals(scope, "wh", StringComparison.OrdinalIgnoreCase);
            var floor = new DateTime(2017, 12, 31);
            var asked = (toDate ?? DateTime.Today).Date;
            var clamped = !isWh && asked <= floor;
            var cut = clamped ? floor : asked;
            var cutEnd = cut.AddDays(1).AddSeconds(-1);          // nguá»“n ghĂ©p " 23:59:59"

            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1").AsNoTracking().ToListAsync();

            // SLC = tá»“n tĂ­nh tá»›i má»‘c. Æ¯u tiĂªn tĂ­nh tá»« PartInstances (#416); khĂ´ng cĂ³ dá»¯ liá»‡u thĂ¬ dĂ¹ng
            // ServicePart.Quantity vĂ  BĂO Cá»œ â€” khĂ´ng láº·ng láº½ Ä‘á»•i nguá»“n sá»‘ liá»‡u.
            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId
                    && (dealer == null || x.DealerCode == dealer)).AsNoTracking().ToListAsync();
            var usedInstances = inst.Count > 0;
            var onHand = new Dictionary<string, decimal>();
            foreach (var x in inst)
            {
                var inAt = x.DateIn != null && x.DateIn <= cutEnd ? x.Quantity : 0m;
                var outAt = x.DateOut != null && x.DateOut <= cutEnd ? x.Quantity : 0m;
                onHand[x.PartCode] = (onHand.TryGetValue(x.PartCode, out var v) ? v : 0m) + inAt - outAt;
            }

            var rows = new List<object>();
            foreach (var p in parts)
            {
                var slc = usedInstances ? (onHand.TryGetValue(p.PartCode, out var v) ? v : 0m) : p.Quantity;
                // CĂ¢u cuá»‘i cá»§a nguá»“n: chá»‰ giá»¯ phá»¥ tĂ¹ng cĂ³ Minquantity >= SLC.
                if (!(p.MinQuantity >= slc)) continue;
                rows.Add(new
                {
                    partCode = p.PartCode, partName = p.PartName, engName = p.EngName, unit = p.Unit,
                    slc, minQuantity = p.MinQuantity, price = p.Price, cost = p.Cost,
                    model = p.Model, note = p.Note, quantity = p.Quantity,
                    factor = "1",       // cá»™t háº±ng viáº¿t cá»©ng trong SQL nguá»“n
                });
            }
            rows = rows.OrderBy(r => (string)r.GetType().GetProperty("partCode")!.GetValue(r)!).ToList();

            return Results.Ok(new
            {
                count = rows.Count, askedDate = asked, effectiveDate = cut,
                clampedToFloor = clamped, floorDate = floor,
                scope = isWh ? "wh" : "main",
                whTwinDivergesNote = "Báº£n _WH (WH.cs:7976) KHĂ”NG cĂ³ khá»‘i Refine káº¹p má»‘c vá» 2017-12-31 mĂ  báº£n Main "
                    + "cĂ³ (Ä‘áº¿m chuá»—i HTC_WareHouse: 2 á»Ÿ Main, 0 á»Ÿ _WH). GhĂ©p vá»›i lá»—i ngĂ y á»Ÿ #421: mĂ n Main thÆ°á»ng "
                    + "bĂ¡o tá»“n CUá»I 2017 cĂ²n mĂ n kho bĂ¡o Ä‘Ăºng ngĂ y yĂªu cáº§u â‡’ hai mĂ n cho hai danh sĂ¡ch khĂ¡c háº³n "
                    + "nhau, lá»‡ch nhiá»u NÄ‚M dá»¯ liá»‡u, vĂ  khĂ´ng mĂ n nĂ o nĂ³i mĂ¬nh Ä‘ang xem má»‘c nĂ o.",
                clampNote = clamped
                    ? "Má»‘c ngĂ y yĂªu cáº§u Ä‘Ă£ bá»‹ KĂ‰O vá» 2017-12-31: nguá»“n cĂ³ khá»‘i Refine káº¹p strToDate vá» háº±ng "
                      + "TConst.HTCConst.HTC_WareHouse â€” tĂªn Ä‘á»c nhÆ° MĂƒ KHO nhÆ°ng giĂ¡ trá»‹ tháº­t lĂ  NGĂ€Y '2017-12-31'. "
                      + "Nguá»“n khĂ´ng bĂ¡o gĂ¬ khi Ä‘á»•i ngĂ y."
                    : "Má»‘c ngĂ y lá»›n hÆ¡n sĂ n 2017-12-31 nĂªn khĂ´ng bá»‹ káº¹p.",
                callerDateFormatNote = "FrmOrderPartStockSearch gá»i vá»›i DateTime.Now.ToString() â€” Ä‘á»‹nh dáº¡ng theo "
                    + "VÄ‚N HOĂ mĂ¡y tráº¡m. MĂ¡y dd/MM/yyyy thÆ°á»ng bá»‹ káº¹p vá» 2017-12-31 (mĂ n hĂ¬nh luĂ´n xem tá»“n cuá»‘i "
                    + "2017); mĂ¡y M/d/yyyy cĂ³ thá»ƒ khĂ´ng bá»‹ káº¹p nhÆ°ng láº¡i nhĂ©t chuá»—i cĂ³ giá» vĂ o má»‘c ngĂ y SQL. "
                    + "Hai mĂ¡y khĂ¡c vĂ¹ng â‡’ hai káº¿t quáº£ khĂ¡c nhau, im láº·ng cáº£ hai chiá»u.",
                fakePagingNote = "DoPaging(int _currPage) cá»§a form Bá» QUA tham sá»‘, láº¥y TOĂ€N Bá»˜ rá»“i gĂ¡n vĂ o lÆ°á»›i; "
                    + "lá»i gá»i phĂ¢n trang tháº­t Ä‘Ă£ bá»‹ comment nĂªn myRowCount khĂ´ng bao giá» Ä‘Æ°á»£c gĂ¡n â‡’ nhĂ£n Trang x/y "
                    + "tĂ­nh tá»« biáº¿n rá»—ng vĂ  nĂºt Trang sau/trÆ°á»›c chá»‰ Ä‘á»•i con sá»‘ trĂªn nhĂ£n. Giao diá»‡n phĂ¢n trang Ä‘áº§y "
                    + "Ä‘á»§ mĂ  khĂ´ng cĂ³ phĂ¢n trang nĂ o.",
                liveTwinNote = "WS gá»i Ser_InvReportPartMinQuantity_New20181027 (Inventory.Report.cs:6395); báº£n "
                    + "KHĂ”NG háº­u tá»‘ á»Ÿ :6170 khĂ´ng pháº£i báº£n LIVE.",
                deadLeftJoinNote = "left join ser_mst_part rá»“i Ä‘Æ°a p.IsActive vĂ  p.DealerCode vĂ o WHERE â‡’ LEFT "
                    + "join cháº¿t (lá»‡ #414, láº§n thá»© tÆ° trong cá»¥m kho).",
                onHandSource = usedInstances ? "PartInstances (nháº­p âˆ’ xuáº¥t tá»›i má»‘c)" : "ServicePart.Quantity (dá»± phĂ²ng)",
                onHandSourceNote = usedInstances ? null
                    : "ChÆ°a cĂ³ dá»¯ liá»‡u PartInstances nĂªn SLC láº¥y táº¡m tá»« ServicePart.Quantity â€” KHĂ”NG pháº£i cĂ¡ch "
                      + "nguá»“n tĂ­nh (nguá»“n dá»±ng tá»« nháº­p/xuáº¥t theo má»‘c). BĂ¡o cá» thay vĂ¬ láº·ng láº½ Ä‘á»•i nguá»“n sá»‘ liá»‡u.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/part-variation-price", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? top) =>
        {
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            var inIds = (await db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3"
                    && s.StockInDate >= f && s.StockInDate <= to)
                .Select(s => s.Id).ToListAsync()).ToHashSet();
            var lines = await db.PartStockInLines
                .Where(l => l.OrgId == t.OrgId && inIds.Contains(l.StockInId)).AsNoTracking().ToListAsync();
            var partMaster = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());

            var droppedNotInMaster = 0; var rowsWithoutPrice = 0;
            var rows = new List<dynamic>();
            foreach (var g in lines.GroupBy(l => l.PartCode))
            {
                // Ná»‘i TRONG vá»›i danh má»¥c: khĂ´ng cĂ³ thĂ¬ Máº¤T DĂ’NG.
                if (!partMaster.TryGetValue(g.Key, out var pm)) { droppedNotInMaster++; continue; }

                // đŸ”´ DISTINCT cá»§a nguá»“n â‡’ táº­p Má»¨C GIĂ duy nháº¥t, khĂ´ng pháº£i sá»‘ láº§n nháº­p.
                var prices = g.Select(l => l.Price).Distinct().ToList();   // Price khong nullable trong entity nay
                if (prices.Count == 0) rowsWithoutPrice++;
                rows.Add(new
                {
                    partCode = g.Key, partName = pm.PartName, unit = pm.Unit,
                    minPrice = prices.Count == 0 ? (decimal?)null : prices.Min(),
                    maxPrice = prices.Count == 0 ? (decimal?)null : prices.Max(),
                    distinctPriceCount = prices.Count,          // = CountPrice cá»§a nguá»“n
                    stockInLineCount = g.Count(),               // sá»‘ dĂ²ng nháº­p THáº¬T â€” nguá»“n khĂ´ng cĂ³
                    priceSpread = prices.Count == 0 ? (decimal?)null : prices.Max() - prices.Min(),
                });
            }

            var ordered = rows.OrderByDescending(r => (int)r.distinctPriceCount).ToList();
            var n = top ?? 0;
            var outRows = n > 0 ? ordered.Take(n).ToList() : ordered;

            return Results.Ok(new
            {
                count = outRows.Count, fromDate = f, toDate = to, top = n > 0 ? n : (int?)null,
                countPriceMeaningNote = "CountPrice cá»§a nguá»“n Äáº¾M Sá» Má»¨C GIĂ KHĂC NHAU, KHĂ”NG pháº£i sá»‘ láº§n nháº­p "
                    + "(báº£ng táº¡m dá»±ng báº±ng select DISTINCT gá»“m cáº£ cá»™t price). Nháº­p 50 láº§n cĂ¹ng má»™t giĂ¡ â‡’ CountPrice = 1. "
                    + "MiniHTC Ä‘áº·t tĂªn rĂµ: distinctPriceCount, vĂ  tráº£ thĂªm stockInLineCount lĂ  sá»‘ dĂ²ng nháº­p tháº­t.",
                minMaxNote = "MinPrice/MaxPrice cÅ©ng tĂ­nh trĂªn táº­p giĂ¡ DUY NHáº¤T, khĂ´ng theo trá»ng sá»‘ láº§n nháº­p.",
                rowsWithoutPrice,
                nullPriceNote = rowsWithoutPrice > 0
                    ? "count(price) cá»§a SQL bá» qua NULL â‡’ phá»¥ tĂ¹ng mĂ  má»i dĂ²ng nháº­p Ä‘á»u thiáº¿u giĂ¡ váº«n cĂ³ máº·t "
                      + "vá»›i CountPrice = 0 vĂ  Min/Max = NULL â€” hiá»‡n trong bĂ¡o cĂ¡o nhÆ°ng vĂ´ nghÄ©a."
                    : null,
                droppedNotInMaster,
                droppedNotInMasterNote = "join Ser_mst_part lĂ  ná»‘i TRONG â‡’ phá»¥ tĂ¹ng khĂ´ng cĂ³ trong danh má»¥c biáº¿n "
                    + "máº¥t; nháº¥t quĂ¡n vá»›i #416/#417 â€” cáº£ cá»¥m bĂ¡o cĂ¡o kho Ä‘á»u loáº¡i nhĂ³m nĂ y.",
                orderByOkNote = "CĂ“ order by countPrice desc trong chĂ­nh cĂ¢u láº¥y TOP â‡’ khĂ´ng dĂ­nh lá»—i #415. "
                    + "Bá»‘n bĂ¡o cĂ¡o cĂ¹ng há» Ä‘Ă£ kiá»ƒm: #415 há»ng, #416/#417/#419 lĂ nh.",
                redundantColumnNote = "st.Status náº±m trong danh sĂ¡ch DISTINCT nhÆ°ng WHERE Ä‘Ă£ ghim Status = '3' "
                    + "â‡’ cá»™t háº±ng, thá»«a.",
                endDateExclusive = true,
                scopeNote = "Chá»‰ xĂ©t GIĂ NHáº¬P (Ser_Inv_StockInDetail.price), khĂ´ng liĂªn quan giĂ¡ bĂ¡n.",
                rows = outRows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/part-top-rotate", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? top, string? dealer) =>
        {
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId
                    && (dealer == null || x.DealerCode == dealer)).AsNoTracking().ToListAsync();
            var stockIns = (await db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3")
                .Select(s => s.Id).ToListAsync()).ToHashSet();
            var stockOuts = (await db.PartStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3")
                .Select(s => s.Id).ToListAsync()).ToHashSet();
            var partMaster = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());

            // --- #tbl_partin: DISTINCT trĂªn bá»™ cá»™t gá»“m cáº£ Quantity â‡’ gá»™p dĂ²ng trĂ¹ng (nguá»“n Ä‘áº¿m thiáº¿u).
            var inKeys = inst.Where(x => x.StockInId != null && stockIns.Contains(x.StockInId!.Value)
                    && x.DateIn != null && x.DateIn >= f && x.DateIn <= to)
                .Select(x => new { x.PartCode, x.StockInId, x.Quantity, x.DateIn })
                .Distinct().ToList();
            var outKeys = inst.Where(x => x.StockOutId != null && stockOuts.Contains(x.StockOutId!.Value)
                    && x.DateOut != null && x.DateOut >= f && x.DateOut <= to)
                .Select(x => new { x.PartCode, x.StockOutId, x.Quantity, x.DateOut })
                .Distinct().ToList();

            var inAgg = inKeys.GroupBy(x => x.PartCode).ToDictionary(g => g.Key,
                g => new { Qty = g.Sum(x => x.Quantity), Times = g.Count() });
            var outAgg = outKeys.GroupBy(x => x.PartCode).ToDictionary(g => g.Key,
                g => new { Qty = g.Sum(x => x.Quantity), Times = g.Count() });

            // đŸ”´ Ná»‘i TRONG: chá»‰ giá»¯ phá»¥ tĂ¹ng CĂ“ Cáº¢ nháº­p LáºªN xuáº¥t trong ká»³.
            var both = inAgg.Keys.Intersect(outAgg.Keys).ToList();
            var inOnly = inAgg.Keys.Except(outAgg.Keys).OrderBy(x => x).ToList();
            var outOnly = outAgg.Keys.Except(inAgg.Keys).OrderBy(x => x).ToList();

            var droppedNotInMaster = 0;
            var rows = new List<dynamic>();
            foreach (var code in both)
            {
                if (!partMaster.TryGetValue(code, out var pm)) { droppedNotInMaster++; continue; }
                rows.Add(new
                {
                    partCode = code, partName = pm.PartName, unit = pm.Unit,
                    inQuantity = inAgg[code].Qty, outQuantity = outAgg[code].Qty,
                    soLanNhap = inAgg[code].Times, soLanXuat = outAgg[code].Times,
                });
            }

            // Giá»¯ NGUYĂN hÆ°á»›ng sáº¯p cá»§a nguá»“n, ká»ƒ cáº£ chá»— nghi ngá».
            var ordered = rows
                .OrderByDescending(r => (decimal)r.outQuantity)
                .ThenBy(r => (decimal)r.inQuantity)
                .ThenBy(r => (int)r.soLanXuat)
                .ThenByDescending(r => (int)r.soLanNhap)
                .ToList();
            var n = top ?? 0;
            var outRows = n > 0 ? ordered.Take(n).ToList() : ordered;

            return Results.Ok(new
            {
                count = outRows.Count, fromDate = f, toDate = to, top = n > 0 ? n : (int?)null,
                sortSpec = "outQuantity desc, inQuantity ASC, soLanXuat ASC, soLanNhap desc (nguyĂªn vÄƒn nguá»“n)",
                sortDirectionSuspect = true,
                // ===== #791 bá»• sung cho #417 =====
                sourceBakesTopTokenWithoutQuotes = "#791: cau cuoi viet select @Top * from #tbl_Rotate va cuoi ham StringUtils.Replace(..., \"@Top\", strTop) â€” @Top KHONG nam trong cap nhay => gia tri client duoc ghep thang thanh CU PHAP SQL. Nang hon #768 vi o do chuoi bi bake BEN TRONG nhay",
                sourceBakesThreeParamsInsideQuotes = "#791: and p.dealercode = @DealerCode (2 cho) va spi.DateIn/DateOut >= @FromDate / <= @ToDate deu bake TRONG nhay don â€” cung ho #768",
                sourceLosesLastDay = "#791: <= @ToDate tren cot DATETIME => phieu nhap/xuat luc 08:00 ngay ToDate KHONG duoc tinh (#415)",
                sourceHasTwoUselessOrderBy = "#791: select ... into #IN / #OUT ... group by t.Partid order by t.partid â€” ORDER BY tren SELECT INTO khong giu thu tu, va cau tra ve da co order by rieng => chi ton cong sap xep",
                whPairIsClean = "#791: ban _WH (WH.cs:7357-7580 md5 809f0c53) khac DUNG handle + ten ham + lop ma loi ErrCarSv_WH => LANH; ba cap _WH doc lien tiep: #788 lanh, #790 KHONG lanh, #791 lanh => phai diff TUNG cap",
                sortNote = "ChĂº thĂ­ch Ä‘áº§u hĂ m ghi thá»© tá»± Æ°u tiĂªn 1..4 nhÆ°ng cĂ¢u ORDER BY Ä‘áº£o chiá»u xen káº½; "
                    + "riĂªng soLanXuat ASC xáº¿p phá»¥ tĂ¹ng cĂ³ ĂT láº§n xuáº¥t lĂªn TRĂN â€” ngÆ°á»£c nghÄ©a 'luĂ¢n chuyá»ƒn nhanh'. "
                    + "Giá»¯ nguyĂªn 1:1, KHĂ”NG tá»± sá»­a; cáº§n ngÆ°á»i náº¯m nghiá»‡p vá»¥ chá»‘t hÆ°á»›ng Ä‘Ăºng.",
                innerJoinDropped = new { inOnlyCount = inOnly.Count, outOnlyCount = outOnly.Count },
                inOnly, outOnly,
                innerJoinNote = "Nguá»“n ná»‘i TRONG #IN vá»›i #OUT â‡’ phá»¥ tĂ¹ng CHá»ˆ NHáº¬P mĂ  chÆ°a xuáº¥t láº§n nĂ o trong ká»³ "
                    + "biáº¿n máº¥t hoĂ n toĂ n â€” Ä‘Ăºng nhĂ³m hĂ ng á»¨ Äá»ŒNG, thá»© Ä‘Ă¡ng nhĂ¬n tháº¥y nháº¥t. HĂ ng bĂ¡n tá»« tá»“n ká»³ "
                    + "trÆ°á»›c (ká»³ nĂ y khĂ´ng nháº­p) cÅ©ng biáº¿n máº¥t. Hai danh sĂ¡ch trĂªn lĂ  pháº§n bá»‹ loáº¡i.",
                distinctUndercountNote = "Nguá»“n select DISTINCT trĂªn chĂ­n cá»™t (gá»“m cáº£ Quantity) Rá»’I má»›i sum/count "
                    + "â‡’ hai dĂ²ng chi tiáº¿t cĂ¹ng phiáº¿u, cĂ¹ng phá»¥ tĂ¹ng, CĂ™NG sá»‘ lÆ°á»£ng bá»‹ gá»™p lĂ m má»™t â‡’ tá»•ng sá»‘ lÆ°á»£ng "
                    + "vĂ  sá»‘ láº§n Ä‘á»u Äáº¾M THIáº¾U. MiniHTC tĂ¡i hiá»‡n Ä‘Ăºng Ä‘á»ƒ sá»‘ khá»›p WinForm.",
                droppedNotInMaster,
                deadLeftJoinNote = "left join ser_mst_part rá»“i Ä‘Æ°a p.dealercode vĂ o WHERE â‡’ LEFT join cháº¿t (lá»‡ #414). "
                    + "and p.PartId is not null Ä‘áº·t sau ná»‘i TRONG lĂ  Ä‘iá»u kiá»‡n THá»ªA.",
                statusLiteralNote = "sti.Status = '3' viáº¿t dáº¡ng CHUá»–I á»Ÿ Ä‘Ă¢y, nhÆ°ng #415 cĂ¹ng Ă½ nghÄ©a láº¡i viáº¿t = 3 dáº¡ng Sá».",
                endDateExclusive = true,
                endDateNote = "Má»‘c <= toDate trĂªn cá»™t ngĂ y â‡’ máº¥t trá»n ngĂ y cuá»‘i náº¿u cá»™t cĂ³ pháº§n giá» (lá»‡ #415).",
                rows = outRows,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #1535 PHá»¤ TĂ™NG LUĂ‚N CHUYá»‚N NHANH (báº£n KHO) `Ser_InvReportPartTopRotate_WH` =====
        // (`BizCarSv.WH.cs:6655-6900`, LIVE WS `HTCWSCarSv/WSCarSv.asmx.cs:30713` gá»i THáº²NG khĂ´ng háº­u tá»‘).
        // GREP TRÆ¯á»C: Mini cĂ³ `GET /api/report/part-top-rotate` (port `Ser_InvReportPartTopRotate` báº£n Main #417/#791)
        //   nhÆ°ng **KHĂ”NG** cĂ³ route nĂ o port báº£n KHO nĂ y (grep `Ser_InvReportPartTopRotate_WH` = 0 hit) â‡’ GAP tháº­t.
        // đŸ”´ Báº¢N ANH EM cá»§a #417/#791: thĂ¢n SQL GIá»NG Há»†T báº£n Main (cĂ¹ng #tbl_partin/#tbl_partout/#IN/#OUT/#tbl_Rotate,
        //   cĂ¹ng `select @Top * from #tbl_Rotate`, cĂ¹ng ORDER BY Ä‘áº£o chiá»u) â€” chá»‰ khĂ¡c cháº¡y trĂªn `_dbWH` thay `_dbMain`.
        //   MiniHTC má»™t CSDL â‡’ cĂ¹ng káº¿t quáº£; giá»¯ HAI route riĂªng Ä‘á»ƒ phá»§ Ä‘á»§ hai WebMethod (bĂ i há»c #560).
        // đŸ”´ `select @Top * from #tbl_Rotate` + `StringUtils.Replace(..., "@Top", strTop)` â€” `@Top` KHĂ”NG náº±m trong cáº·p
        //   nhĂ¡y â‡’ giĂ¡ trá»‹ client ghĂ©p THáº²NG thĂ nh cĂº phĂ¡p SQL (náº·ng hÆ¡n #768 vĂ¬ á»Ÿ Ä‘Ă³ chuá»—i bá»‹ bake BĂN TRONG nhĂ¡y).
        // đŸ”´ `and p.dealercode = '@DealerCode'` (2 chá»—) vĂ  `spi.DateIn/DateOut >= '@FromDate' / <= '@ToDate'` Ä‘á»u bake
        //   TRONG nhĂ¡y Ä‘Æ¡n â€” cĂ¹ng há» #768.
        // đŸ”´ `<= @ToDate` trĂªn cá»™t DATETIME â‡’ phiáº¿u nháº­p/xuáº¥t lĂºc 08:00 ngĂ y ToDate KHĂ”NG Ä‘Æ°á»£c tĂ­nh (#415).
        // đŸ”´ `select ... into #IN / #OUT ... group by t.Partid order by t.partid` â€” ORDER BY trĂªn SELECT INTO khĂ´ng giá»¯
        //   thá»© tá»±, vĂ  cĂ¢u tráº£ vá» Ä‘Ă£ cĂ³ order by riĂªng â‡’ chá»‰ tá»‘n cĂ´ng sáº¯p xáº¿p.
        // đŸ”´ Ná»‘i TRONG `#IN t1 join #OUT t2` â‡’ phá»¥ tĂ¹ng CHá»ˆ NHáº¬P mĂ  chÆ°a xuáº¥t láº§n nĂ o trong ká»³ biáº¿n máº¥t hoĂ n toĂ n.
        // đŸ”´ `select DISTINCT` trĂªn chĂ­n cá»™t (gá»“m cáº£ Quantity) Rá»’I má»›i sum/count â‡’ hai dĂ²ng chi tiáº¿t cĂ¹ng phiáº¿u, cĂ¹ng
        //   phá»¥ tĂ¹ng, CĂ™NG sá»‘ lÆ°á»£ng bá»‹ gá»™p lĂ m má»™t â‡’ tá»•ng sá»‘ lÆ°á»£ng vĂ  sá»‘ láº§n Ä‘á»u Äáº¾M THIáº¾U.
        // â ï¸ `Ser_Inv_StockIn.Status`/`Ser_Inv_StockOut.Status` = '3' viáº¿t dáº¡ng CHUá»–I á»Ÿ Ä‘Ă¢y.
        // Entity `PartInstance`/`PartStockIn`/`PartStockOut`/`ServicePart` Ä‘Ă£ Ä‘á»§ cá»™t â‡’ KHĂ”NG cáº§n Â§12.
        app.MapGet("/api/report/part-top-rotate-wh", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? top, string? dealer) =>
        {
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId
                    && (dealer == null || x.DealerCode == dealer)).AsNoTracking().ToListAsync();
            var stockIns = (await db.PartStockIns.Where(s => s.OrgId == t.OrgId && s.Status == "3")
                .Select(s => s.Id).ToListAsync()).ToHashSet();
            var stockOuts = (await db.PartStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3")
                .Select(s => s.Id).ToListAsync()).ToHashSet();
            var partMaster = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());

            // --- #tbl_partin: DISTINCT trĂªn bá»™ cá»™t gá»“m cáº£ Quantity â‡’ gá»™p dĂ²ng trĂ¹ng (nguá»“n Ä‘áº¿m thiáº¿u).
            var inKeys = inst.Where(x => x.StockInId != null && stockIns.Contains(x.StockInId!.Value)
                    && x.DateIn != null && x.DateIn >= f && x.DateIn <= to)
                .Select(x => new { x.PartCode, x.StockInId, x.Quantity, x.DateIn })
                .Distinct().ToList();
            var outKeys = inst.Where(x => x.StockOutId != null && stockOuts.Contains(x.StockOutId!.Value)
                    && x.DateOut != null && x.DateOut >= f && x.DateOut <= to)
                .Select(x => new { x.PartCode, x.StockOutId, x.Quantity, x.DateOut })
                .Distinct().ToList();

            var inAgg = inKeys.GroupBy(x => x.PartCode).ToDictionary(g => g.Key,
                g => new { Qty = g.Sum(x => x.Quantity), Times = g.Count() });
            var outAgg = outKeys.GroupBy(x => x.PartCode).ToDictionary(g => g.Key,
                g => new { Qty = g.Sum(x => x.Quantity), Times = g.Count() });

            // đŸ”´ Ná»‘i TRONG: chá»‰ giá»¯ phá»¥ tĂ¹ng CĂ“ Cáº¢ nháº­p LáºªN xuáº¥t trong ká»³.
            var both = inAgg.Keys.Intersect(outAgg.Keys).ToList();
            var inOnly = inAgg.Keys.Except(outAgg.Keys).OrderBy(x => x).ToList();
            var outOnly = outAgg.Keys.Except(inAgg.Keys).OrderBy(x => x).ToList();

            var droppedNotInMaster = 0;
            var rows = new List<dynamic>();
            foreach (var code in both)
            {
                if (!partMaster.TryGetValue(code, out var pm)) { droppedNotInMaster++; continue; }
                rows.Add(new
                {
                    partCode = code, partName = pm.PartName, unit = pm.Unit,
                    inQuantity = inAgg[code].Qty, outQuantity = outAgg[code].Qty,
                    soLanNhap = inAgg[code].Times, soLanXuat = outAgg[code].Times,
                });
            }

            // Giá»¯ NGUYĂN hÆ°á»›ng sáº¯p cá»§a nguá»“n, ká»ƒ cáº£ chá»— nghi ngá».
            var ordered = rows
                .OrderByDescending(r => (decimal)r.outQuantity)
                .ThenBy(r => (decimal)r.inQuantity)
                .ThenBy(r => (int)r.soLanXuat)
                .ThenByDescending(r => (int)r.soLanNhap)
                .ToList();
            var n = top ?? 0;
            var outRows = n > 0 ? ordered.Take(n).ToList() : ordered;

            return Results.Ok(new
            {
                count = outRows.Count, fromDate = f, toDate = to, top = n > 0 ? n : (int?)null,
                // ===== #1535 =====
                onlyLiveConfirmed1535 = "#1535: Ser_InvReportPartTopRotate_WH â€” BizCarSv.WH.cs:6655, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:30713 (goi thang khong hau to)",
                siblingOf417ButWh = "BAN ANH EM cua #417/#791: than SQL GIONG HET ban Main (cung #tbl_partin/#tbl_partout/#IN/#OUT/#tbl_Rotate, cung select @Top * from #tbl_Rotate, cung ORDER BY dao chieu) â€” chi khac chay tren _dbWH thay _dbMain. MiniHTC mot CSDL => cung ket qua; giu HAI route rieng de phu du hai WebMethod (bai hoc #560)",
                sourceBakesTopTokenWithoutQuotes = "select @Top * from #tbl_Rotate + StringUtils.Replace(..., @Top, strTop) â€” @Top KHONG nam trong cap nhay => gia tri client ghep THANG thanh cu phap SQL (nang hon #768 vi o do chuoi bi bake BEN TRONG nhay)",
                sourceBakesThreeParamsInsideQuotes = "and p.dealercode = @DealerCode (2 cho) va spi.DateIn/DateOut >= @FromDate / <= @ToDate deu bake TRONG nhay don â€” cung ho #768",
                sourceLosesLastDay = "<= @ToDate tren cot DATETIME => phieu nhap/xuat luc 08:00 ngay ToDate KHONG duoc tinh (#415)",
                sourceHasTwoUselessOrderBy = "select ... into #IN / #OUT ... group by t.Partid order by t.partid â€” ORDER BY tren SELECT INTO khong giu thu tu, va cau tra ve da co order by rieng => chi ton cong sap xep",
                sortSpec = "outQuantity desc, inQuantity ASC, soLanXuat ASC, soLanNhap desc (nguyen van nguon)",
                sortDirectionSuspect = true,
                innerJoinDropped = new { inOnlyCount = inOnly.Count, outOnlyCount = outOnly.Count },
                inOnly, outOnly,
                innerJoinNote = "Nguon noi TRONG #IN voi #OUT => phu tung CHI NHAP ma chua xuat lan nao trong ky bien mat hoan toan â€” dung nhom hang U DONG, thu dang nhin thay nhat. Hang ban tu ton ky truoc (ky nay khong nhap) cung bien mat. Hai danh sach tren la phan bi loai.",
                distinctUndercountNote = "Nguon select DISTINCT tren chin cot (gom ca Quantity) ROI moi sum/count => hai dong chi tiet cung phieu, cung phu tung, CUNG so luong bi gop lam mot => tong so luong va so lan deu DEM THIEU. MiniHTC tai hien dung de so khop WinForm.",
                droppedNotInMaster,
                deadLeftJoinNote = "left join ser_mst_part roi dua p.dealercode vao WHERE => LEFT join chet (le #414). and p.PartId is not null dat sau noi TRONG la dieu kien THUA.",
                statusLiteralNote = "sti.Status = '3' viet dang CHUOI o day, nhung #415 cung y nghia lai viet = 3 dang SO.",
                endDateExclusive = true,
                endDateNote = "Moc <= toDate tren cot ngay => mat tron ngay cuoi neu cot co phan gio (le #415).",
                twoTreesDiffer = "3B: ban V20.2023.Release cua Ser_InvReportPartTopRotate_WH la HAM KHAC HAN (bao cao lich su gia nhap Ser_ReportHistoryCost_WH). Port theo cay CHUAN V20.",
                rows = outRows,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #1525 KHĂCH HĂ€NG KHĂ”NG QUAY Láº I â€” `Ser_ReportCustomerNotBack_WH` =====
        // Nguá»“n: `BizCarSv.Service.Report.cs:5844 Ser_ReportCustomerNotBack_WH` (LIVE, WS
        //   `HTCWSCarSv/WSCarSv.asmx.cs:24737` gá»i báº£n tráº§n). Endpoint: `GET /api/report/customer-not-back`.
        // â ï¸ GREP TRÆ¯á»C: Mini cĂ³ nhiá»u route `/api/report/...` nhÆ°ng **KHĂ”NG** cĂ³ route nĂ o port hĂ m nĂ y
        //   (grep `Ser_ReportCustomerNotBack` = 0 hit) â‡’ GAP tháº­t.
        // đŸ”´ GUARD `strDateCount` âˆˆ {6,12,24,36} â€” ngoĂ i táº­p nĂ y nĂ©m `Ser_ReportCustomerNotBack_InputInvalid_DateCount`.
        //   Má»‘c lá»c: `strDateSelect = now.AddDays(-dateCount*30).ToString("yyyy-MM-dd 00:00:00")` (30 ngĂ y/thĂ¡ng).
        // đŸ”´ `#tblCustomerAndCar`: `Ser_Car t inner join Ser_Customer f on t.CusID = f.CusID`
        //   lá»c `t.CurrentServiceDate <= @strDate` AND `f.DealerCode = @strDealerCode` AND `f.IsActive = @strIsActive` (= "1").
        //   â‡’ xe CHÆ¯A tá»«ng vĂ o xÆ°á»Ÿng (`CurrentServiceDate` NULL) bá»‹ loáº¡i (so sĂ¡nh NULL).
        // đŸ”´ CĂ¢u káº¿t quáº£ ná»‘i TRONG 6 báº£ng: `Ser_Customer f` Â· `Mst_Dealer mstd` Â· `Mst_District md` Â·
        //   `Mst_Province mp` Â· `Ser_Car sc` Â· `Ser_MST_Model smm` â‡’ thiáº¿u báº¥t ká»³ danh má»¥c nĂ o thĂ¬ dĂ²ng BIáº¾N Máº¤T.
        //   Cá»™t: `f.DealerCode, mstd.DealerName, f.CusName, f.Mobile, f.Address, f.DistrictCode, md.DistrictName,
        //   f.ProvinceCode, mp.ProvinceName, sc.PlateNo, sc.FrameNo, sc.ModelID, smm.ModelName, sc.ColorCode,
        //   sc.WarrantyExpiresDate, sc.CurrentKm, sc.CurrentServiceDate`.
        // â ï¸ Nguá»“n KHĂ”NG `ORDER BY` â‡’ Mini sáº¯p tÆ°á»ng minh theo (DealerCode, CusName, PlateNo).
        // â ï¸ `Ser_Car.ModelID` â†’ Mini `ServiceCar.ModelCode`; `Ser_Customer.CusID` â†’ Mini `ServiceCustomer.CusCode`.
        app.MapGet("/api/report/customer-not-back", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? dateCount) =>
        {
            var dc = (dateCount ?? "").Trim();
            if (dc != "6" && dc != "12" && dc != "24" && dc != "36")
                return Results.BadRequest(new { error = "Ser_ReportCustomerNotBack_InputInvalid_DateCount", dateCount = dc });
            var cut = DateTime.Now.AddDays(0 - Convert.ToInt16(dc) * 30);

            var cars = await db.ServiceCars.Where(x => x.OrgId == t.OrgId
                    && x.CurrentServiceDate != null && x.CurrentServiceDate <= cut).AsNoTracking().ToListAsync();
            var custs = await db.ServiceCustomers.Where(x => x.OrgId == t.OrgId
                    && (dealerCode == null || x.DealerCode == dealerCode)
                    && x.FlagActive == "1").AsNoTracking().ToListAsync();
            var custByCode = custs.GroupBy(x => x.CusCode).ToDictionary(g => g.Key, g => g.First());

            // #tblCustomerAndCar: inner join Ser_Car t / Ser_Customer f on t.CusID = f.CusID.
            var pairs = cars.Where(c => c.CusID != null && custByCode.ContainsKey(c.CusID!))
                .Select(c => new { Car = c, Cus = custByCode[c.CusID!] }).ToList();

            var dealers = (await db.Dealers.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var districts = (await db.MstDistricts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.DistrictCode).ToDictionary(g => g.Key, g => g.First());
            var provinces = (await db.MstProvinces.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.ProvinceCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.ServiceModels.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.ModelCode).ToDictionary(g => g.Key, g => g.First());

            var droppedNoDealer = 0; var droppedNoDistrict = 0; var droppedNoProvince = 0; var droppedNoModel = 0;
            var rows = new List<object>();
            foreach (var p in pairs)
            {
                var cus = p.Cus; var car = p.Car;
                if (cus.DealerCode == null || !dealers.TryGetValue(cus.DealerCode, out var dl)) { droppedNoDealer++; continue; }
                if (cus.DistrictCode == null || !districts.TryGetValue(cus.DistrictCode, out var dt)) { droppedNoDistrict++; continue; }
                if (cus.ProvinceCode == null || !provinces.TryGetValue(cus.ProvinceCode, out var pv)) { droppedNoProvince++; continue; }
                if (car.ModelCode == null || !models.TryGetValue(car.ModelCode, out var md)) { droppedNoModel++; continue; }
                rows.Add(new
                {
                    dealerCode = cus.DealerCode, dealerName = dl.DealerName,
                    cusName = cus.CusName, mobile = cus.Mobile, address = cus.Address,
                    districtCode = cus.DistrictCode, districtName = dt.DistrictName,
                    provinceCode = cus.ProvinceCode, provinceName = pv.ProvinceName,
                    plateNo = car.PlateNo, frameNo = car.FrameNo, modelId = car.ModelCode, modelName = md.ModelName,
                    colorCode = car.ColorCode, warrantyExpiresDate = car.WarrantyExpiresDate,
                    currentKm = car.CurrentKm, currentServiceDate = car.CurrentServiceDate,
                });
            }
            var ordered = rows.OrderBy(r => ((dynamic)r).dealerCode).ThenBy(r => ((dynamic)r).cusName)
                .ThenBy(r => ((dynamic)r).plateNo).ToList();

            return Results.Ok(new
            {
                count = ordered.Count, dealerCode, dateCount = dc, cutDate = cut,
                sourceHasNoOrderBy = true,
                innerJoinDropsRows = new { droppedNoDealer, droppedNoDistrict, droppedNoProvince, droppedNoModel },
                innerJoinNote = "Nguá»“n ná»‘i TRONG 6 báº£ng (Ser_Customer/Mst_Dealer/Mst_District/Mst_Province/Ser_Car/Ser_MST_Model) "
                    + "â‡’ thiáº¿u báº¥t ká»³ danh má»¥c nĂ o thĂ¬ dĂ²ng BIáº¾N Máº¤T im láº·ng. Bá»‘n bá»™ Ä‘áº¿m trĂªn lĂ  pháº§n bá»‹ loáº¡i.",
                nullCurrentServiceDateDropped = "Xe CHÆ¯A tá»«ng vĂ o xÆ°á»Ÿng (CurrentServiceDate NULL) bá»‹ loáº¡i bá»Ÿi so sĂ¡nh <= @strDate.",
                rows = ordered,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #1526 Lá»CH Sá»¬ GIĂ NHáº¬P PHá»¤ TĂ™NG â€” `Ser_ReportHistoryCost_WH` =====
        // Nguá»“n: `BizCarSv.WH.cs:5911 Ser_ReportHistoryCost_WH` (LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:31044`
        //   gá»i báº£n tráº§n). Endpoint: `GET /api/report/history-cost`.
        // â ï¸ GREP TRÆ¯á»C: Mini cĂ³ nhiá»u route `/api/report/...` nhÆ°ng **KHĂ”NG** cĂ³ route nĂ o port hĂ m nĂ y
        //   (grep `Ser_ReportHistoryCost` = 0 hit) â‡’ GAP tháº­t.
        // đŸ”´ GUARD `CheckPartNotFound(_dbWH, ..., strPartCode, strDealerCode)` â€” phá»¥ tĂ¹ng PHáº¢I tá»“n táº¡i theo
        //   (PartCode, DealerCode); tra ra `strPartID` rá»“i má»›i lá»c `spi.PartID='@PartID'`.
        // đŸ”´ Báº£ng 1 `Ser_ReportHistoryCost`: `ser_inv_partInstance spi` LEFT JOIN `Ser_Inv_StockInDetail sid`
        //   (on StockInID + DealerCode + PartID) JOIN `Ser_Inv_StockIn si` (on StockInID + DealerCode)
        //   lá»c `spi.DateIn >= @FromDate and <= @ToDate` AND `spi.DealerCode = @DealerCode` AND `spi.PartID='@PartID'`
        //   AND `spi.Status not in ('4','5')` AND `si.Status not in ('4','5')`
        //   group by `spi.PartID, spi.LocationID, spi.StockInID, spi.StockInNo, spi.SIPrice, spi.DateIn`.
        //   Cá»™t: `PartID, RefID (StockInID), RefNo (StockInNo), RefDate (DateIn), Remark = N'Nháº­p kho', LocationID,
        //   SLN (sum Quantity), TGN (sum Quantity*SIPrice + Quantity*SIPrice*0.01*VAT), Price (SIPrice)`.
        // đŸ”´ Báº£ng 2 `Ser_Mst_Part`: `PartID, PartCode, VieName, Unit, isnull(Location,'') Location` theo `PartID`.
        // â ï¸ `Ser_Inv_StockInDetail.VAT` â†’ Mini `ServiceStockInLine.Vat`; `Ser_Inv_PartInstance.SIPrice` â†’ `PartInstance.SIPrice`.
        // â ï¸ Nguá»“n KHĂ”NG `ORDER BY` â‡’ Mini sáº¯p tÆ°á»ng minh theo (RefDate, RefNo).
        app.MapGet("/api/report/history-cost", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var dl = (dealerCode ?? "").Trim();
            var pc = (partCode ?? "").Trim();
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            // CheckPartNotFound: phá»¥ tĂ¹ng pháº£i tá»“n táº¡i theo (PartCode, DealerCode).
            var part = await db.ServiceParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.PartCode == pc && x.DealerCode == dl);
            if (part is null)
                return Results.BadRequest(new { error = "Ser_ReportHistoryCost_CheckPartNotFound", partCode = pc, dealerCode = dl });
            var partId = part.PartID;

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId
                    && x.DealerCode == dl && x.PartID == partId
                    && x.DateIn != null && x.DateIn >= f && x.DateIn <= to
                    && x.Status != "4" && x.Status != "5")
                .AsNoTracking().ToListAsync();
            var stockInIds = inst.Where(x => x.StockInId != null).Select(x => x.StockInId!.Value).Distinct().ToList();
            var heads = (await db.ServiceStockIns.Where(s => s.OrgId == t.OrgId && stockInIds.Contains(s.Id)
                    && s.DealerCode == dl && s.Status != "4" && s.Status != "5").AsNoTracking().ToListAsync())
                .ToDictionary(s => s.Id);
            var lines = (await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId && stockInIds.Contains(l.ServiceStockInId)
                    && l.DealerCode == dl && l.PartID == partId).AsNoTracking().ToListAsync())
                .GroupBy(l => l.ServiceStockInId).ToDictionary(g => g.Key, g => g.First());

            // group by (PartID, LocationID, StockInID, StockInNo, SIPrice, DateIn)
            var groups = inst.Where(x => x.StockInId != null && heads.ContainsKey(x.StockInId!.Value))
                .GroupBy(x => new { x.PartID, x.LocationID, x.StockInId, x.StockInNo, x.SIPrice, x.DateIn })
                .Select(g =>
                {
                    var head = heads[g.Key.StockInId!.Value];
                    var line = lines.TryGetValue(g.Key.StockInId!.Value, out var ln) ? ln : null;
                    var vat = line?.Vat ?? 0m;
                    var sln = g.Sum(x => x.Quantity);
                    var price = g.Key.SIPrice ?? 0m;
                    var tgn = g.Sum(x => x.Quantity * (x.SIPrice ?? 0m)) + g.Sum(x => x.Quantity * (x.SIPrice ?? 0m)) * 0.01m * vat;
                    return new
                    {
                        partId = g.Key.PartID, refId = g.Key.StockInId, refNo = g.Key.StockInNo,
                        refDate = g.Key.DateIn, remark = "Nháº­p kho", locationId = g.Key.LocationID,
                        sln, tgn, price,
                    };
                })
                .OrderBy(r => r.refDate).ThenBy(r => r.refNo).ToList();

            return Results.Ok(new
            {
                count = groups.Count, dealerCode = dl, partCode = pc, fromDate = f, toDate = to,
                sourceHasNoOrderBy = true,
                part = new { part.PartID, part.PartCode, vieName = part.PartName, part.Unit, location = part.Location ?? "" },
                rows = groups,
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/part-top-profit", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? top, string? dealer, string? costingMethod) =>
        {
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;
            var mcc = (costingMethod ?? "FIFO").Trim().ToUpperInvariant();

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId
                    && (dealer == null || x.DealerCode == dealer)
                    && x.Status != "4" && x.Status != "5"          // danh sĂ¡ch ÄEN, khĂ´ng pháº£i tráº¯ng
                    && x.StockOutNo != null                        // `like '%%'` loáº¡i NULL â‡’ chá»‰ lĂ´ ÄĂƒ XUáº¤T
                    && x.DateOut != null && x.DateOut >= f && x.DateOut <= to
                    && x.DateIn != null && x.DateIn <= to)
                .AsNoTracking().ToListAsync();

            var inLines = (await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(l => l.StockInId + "|" + l.PartCode).ToDictionary(g => g.Key, g => g.First());
            var outLines = (await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(l => l.StockOutId + "|" + l.PartCode).ToDictionary(g => g.Key, g => g.First());
            var partMaster = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());

            var droppedNotInMaster = 0;
            var rows = new List<dynamic>();
            foreach (var g in inst.GroupBy(x => x.PartCode))
            {
                // LEFT join cháº¿t: nguá»“n Ä‘Æ°a p.Dealercode vĂ o WHERE â‡’ khĂ´ng cĂ³ trong danh má»¥c lĂ  Máº¤T DĂ’NG.
                if (!partMaster.TryGetValue(g.Key, out var pm)) { droppedNotInMaster++; continue; }

                decimal cost = 0m, sale = 0m;
                foreach (var x in g)
                {
                    inLines.TryGetValue(x.StockInId + "|" + x.PartCode, out var il);
                    outLines.TryGetValue(x.StockOutId + "|" + x.PartCode, out var ol);
                    var inPrice = il?.Price ?? x.SIPrice ?? 0m;      // isnull(sidd.Price, isnull(pf.SIPrice,0))
                    var inVat = il?.VAT ?? 0m;
                    var outPrice = ol?.Price ?? x.SOPrice ?? 0m;
                    var outVat = (ol?.VAT ?? 0m);
                    cost += inPrice * x.Quantity + inVat * 0.01m * inPrice * x.Quantity;
                    sale += outPrice * x.Quantity + outVat * 0.01m * outPrice * x.Quantity;
                }

                rows.Add(new
                {
                    partCode = g.Key, partName = pm.PartName, unit = pm.Unit,
                    tongGiaNhap = cost, tongGiaBan = sale, profit = sale - cost,
                    // Con sá»‘ mĂ  NGUá»’N sáº½ ra náº¿u Ä‘áº¡i lĂ½ khĂ´ng dĂ¹ng FIFO: giĂ¡ vá»‘n coi nhÆ° 0.
                    profitIfSourceBehaviour = mcc == "FIFO" ? sale - cost : sale,
                    instanceCount = g.Count(),
                });
            }

            // Nguá»“n CĂ“ order by Profit desc, partcode â€” giá»¯ Ä‘Ăºng.
            var ordered = rows.OrderByDescending(r => (decimal)r.profit).ThenBy(r => (string)r.partCode).ToList();
            var n = top ?? 0;
            var outRows = n > 0 ? ordered.Take(n).ToList() : ordered;

            return Results.Ok(new
            {
                count = outRows.Count, fromDate = f, toDate = to, top = n > 0 ? n : (int?)null,
                costingMethod = mcc,
                zeroCostFallback = mcc != "FIFO",
                zeroCostNote = mcc != "FIFO"
                    ? "NGUá»’N sáº½ tráº£ TongGiaNhap = 0 vĂ¬ tham sá»‘ MCC cá»§a Ä‘áº¡i lĂ½ khĂ´ng pháº£i FIFO (nhĂ¡nh bĂ¬nh quĂ¢n "
                      + "gia quyá»n Ä‘Ă£ bá»‹ COMMENT) â‡’ toĂ n bá»™ doanh thu bá»‹ bĂ¡o lĂ  lá»£i nhuáº­n. MiniHTC VáºªN tĂ­nh giĂ¡ "
                      + "vá»‘n tháº­t (cá»™t profit); xem profitIfSourceBehaviour Ä‘á»ƒ biáº¿t con sá»‘ nguá»“n sáº½ ra."
                    : "MCC = FIFO â‡’ nguá»“n vĂ  MiniHTC tĂ­nh giá»‘ng nhau.",
                // ===== #418 Äá»I CHIáº¾U TWIN `_WH` â€” láº§n nĂ y GIá»NG Há»†T, vĂ  Ä‘Ă³ cÅ©ng lĂ  má»™t káº¿t quáº£ =====
                // Diff `Ser_InvReportPartTopProfit` (`Inventory.Report.cs:6729-6901`, 164 dĂ²ng sau khi bá»
                //   khoáº£ng tráº¯ng) vá»›i `Ser_InvReportPartTopProfit_WH` (`WH.cs:7581-7750`, 162 dĂ²ng):
                //   khĂ¡c biá»‡t cĂ²n láº¡i **chá»‰ lĂ  hai dĂ²ng Ä‘Ă¡nh dáº¥u `#region`**, ngoĂ i pháº§n Ä‘á»‹nh tuyáº¿n CSDL.
                // đŸ“Œ Kiá»ƒm báº±ng Äáº¾M CHUá»–I (lá»‡ #413 â€” Ä‘á»«ng Ä‘á»c lÆ°á»›t), nÄƒm má»‘c Ä‘á»u 1=1 á»Ÿ cáº£ hai báº£n:
                //   `Else '0'` Â· `paramcode='MCC'` Â· `like '%%'` Â· `GetAverageCost` Â· `order by Profit desc`.
                //   â‡’ **Lá»—i giĂ¡ vá»‘n = 0 khi khĂ´ng FIFO cĂ³ á»Ÿ Cáº¢ HAI báº£n** â€” khĂ´ng pháº£i chá»‰ báº£n Main.
                //     Chuyá»ƒn sang mĂ n kho cÅ©ng khĂ´ng thoĂ¡t; sá»­a thĂ¬ pháº£i sá»­a cáº£ hai.
                // đŸ“ Thá»‘ng kĂª twin `_WH` tá»›i #418: giá»‘ng há»‡t á»Ÿ #406, #407, #409, #418 Â· lá»‡ch tháº­t á»Ÿ #378, #413.
                //   4/6 giá»‘ng â€” nhÆ°ng 2 láº§n lá»‡ch Ä‘á»u lĂ  lá»‡ch NGHIá»†P Vá»¤ náº·ng, nĂªn váº«n pháº£i diff tá»«ng hĂ m.
                whTwinIdentical = true,
                whTwinNote = "Ser_InvReportPartTopProfit_WH (WH.cs:7581) diff vá»›i báº£n Main chá»‰ cĂ²n hai dĂ²ng "
                    + "#region ngoĂ i pháº§n Ä‘á»‹nh tuyáº¿n CSDL. Äáº¿m chuá»—i: Else '0' / paramcode='MCC' / like '%%' / "
                    + "GetAverageCost / order by Profit desc Ä‘á»u 1=1 hai bĂªn â‡’ Lá»–I GIĂ Vá»N = 0 CĂ“ á» Cáº¢ HAI Báº¢N, "
                    + "sá»­a thĂ¬ pháº£i sá»­a cáº£ hai. KhĂ´ng cáº§n tham sá»‘ scope cho bĂ¡o cĂ¡o nĂ y.",
                orderByNote = "HĂ m nĂ y CĂ“ order by Profit desc, partcode trong chĂ­nh cĂ¢u láº¥y TOP â‡’ KHĂ”NG dĂ­nh "
                    + "lá»—i thiáº¿u ORDER BY cá»§a #415. Hai bĂ¡o cĂ¡o sinh Ä‘Ă´i vá» hĂ¬nh thá»©c, chá»‰ má»™t cĂ¡i há»ng.",
                soldOnlyNote = "Nguá»“n lá»c StockOutNo like '%%' â€” trĂ´ng nhÆ° khĂ´ng lá»c, nhÆ°ng like LOáº I NULL "
                    + "â‡’ thá»±c cháº¥t chá»‰ láº¥y lĂ´ ÄĂƒ XUáº¤T.",
                droppedNotInMaster,
                droppedNotInMasterNote = droppedNotInMaster > 0
                    ? "Phá»¥ tĂ¹ng khĂ´ng cĂ³ trong danh má»¥c bá»‹ loáº¡i: nguá»“n left join ser_mst_part rá»“i Ä‘Æ°a "
                      + "p.Dealercode vĂ o WHERE â‡’ LEFT join cháº¿t (lá»‡ #414)."
                    : null,
                statusBlacklistNote = "Status not in ('4','5') lĂ  danh sĂ¡ch ÄEN â€” mĂ£ láº¡ hoáº·c NULL VáºªN Ä‘Æ°á»£c tĂ­nh.",
                dateNote = "Ba má»‘c cĂ¹ng lĂºc: DateOut trong khoáº£ng, VĂ€ DateIn <= toDate (lĂ´ nháº­p sau ká»³ bá»‹ loáº¡i).",
                priceFallbackNote = "GiĂ¡ láº¥y dĂ²ng chi tiáº¿t phiáº¿u trÆ°á»›c, khĂ´ng cĂ³ má»›i láº¥y giĂ¡ lÆ°u á»Ÿ lĂ´ "
                    + "(isnull(sidd.Price, isnull(pf.SIPrice,0))) â€” hai nguá»“n giĂ¡ cho cĂ¹ng má»™t lĂ´.",
                rows = outRows,
            });
        }).RequireAuthorization();


        // #1537 â€” Ser_InvReportPartTopProfit_WH (báº£n KHO) â€” WebMethod LIVE riĂªng, chÆ°a tá»«ng cĂ³ route.
        //   WS `HTCWSCarSv/WSCarSv.asmx.cs:30630` gá»i THáº²NG biz `Ser_InvReportPartTopProfit_WH`
        //   (`BizCarSv.WH.cs:6879`). ÄĂ¢y lĂ  ANH EM cá»§a `/api/report/part-top-profit` (#418, báº£n Main
        //   `Ser_InvReportPartTopProfit`, `Inventory.Report.cs:5929`). Diff hai thĂ¢n hĂ m (Ä‘Ă£ bá» khoáº£ng
        //   tráº¯ng): GIá»NG Há»†T ngoĂ i pháº§n Ä‘á»‹nh tuyáº¿n CSDL (`_dbDealer` vs `_dbWH`) + tĂªn hĂ m/mĂ£ lá»—i.
        //   MiniHTC má»™t CSDL â‡’ cĂ¹ng káº¿t quáº£; giá»¯ HAI route riĂªng Ä‘á»ƒ phá»§ Ä‘á»§ hai WebMethod (bĂ i há»c #560).
        app.MapGet("/api/report/part-top-profit-wh", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? top, string? dealer, string? costingMethod) =>
        {
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;
            var mcc = (costingMethod ?? "FIFO").Trim().ToUpperInvariant();

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId
                    && (dealer == null || x.DealerCode == dealer)
                    && x.Status != "4" && x.Status != "5"          // danh sĂ¡ch ÄEN, khĂ´ng pháº£i tráº¯ng
                    && x.StockOutNo != null                        // `like '%%'` loáº¡i NULL â‡’ chá»‰ lĂ´ ÄĂƒ XUáº¤T
                    && x.DateOut != null && x.DateOut >= f && x.DateOut <= to
                    && x.DateIn != null && x.DateIn <= to)
                .AsNoTracking().ToListAsync();

            var inLines = (await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(l => l.StockInId + "|" + l.PartCode).ToDictionary(g => g.Key, g => g.First());
            var outLines = (await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(l => l.StockOutId + "|" + l.PartCode).ToDictionary(g => g.Key, g => g.First());
            var partMaster = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());

            var droppedNotInMaster = 0;
            var rows = new List<dynamic>();
            foreach (var g in inst.GroupBy(x => x.PartCode))
            {
                // LEFT join cháº¿t: nguá»“n Ä‘Æ°a p.Dealercode vĂ o WHERE â‡’ khĂ´ng cĂ³ trong danh má»¥c lĂ  Máº¤T DĂ’NG.
                if (!partMaster.TryGetValue(g.Key, out var pm)) { droppedNotInMaster++; continue; }

                decimal cost = 0m, sale = 0m;
                foreach (var x in g)
                {
                    inLines.TryGetValue(x.StockInId + "|" + x.PartCode, out var il);
                    outLines.TryGetValue(x.StockOutId + "|" + x.PartCode, out var ol);
                    var inPrice = il?.Price ?? x.SIPrice ?? 0m;      // isnull(sidd.Price, isnull(pf.SIPrice,0))
                    var inVat = il?.VAT ?? 0m;
                    var outPrice = ol?.Price ?? x.SOPrice ?? 0m;
                    var outVat = (ol?.VAT ?? 0m);
                    cost += inPrice * x.Quantity + inVat * 0.01m * inPrice * x.Quantity;
                    sale += outPrice * x.Quantity + outVat * 0.01m * outPrice * x.Quantity;
                }

                rows.Add(new
                {
                    partCode = g.Key, partName = pm.PartName, unit = pm.Unit,
                    tongGiaNhap = cost, tongGiaBan = sale, profit = sale - cost,
                    // Con sá»‘ mĂ  NGUá»’N sáº½ ra náº¿u Ä‘áº¡i lĂ½ khĂ´ng dĂ¹ng FIFO: giĂ¡ vá»‘n coi nhÆ° 0.
                    profitIfSourceBehaviour = mcc == "FIFO" ? sale - cost : sale,
                    instanceCount = g.Count(),
                });
            }

            // Nguá»“n CĂ“ order by Profit desc, partcode â€” giá»¯ Ä‘Ăºng.
            var ordered = rows.OrderByDescending(r => (decimal)r.profit).ThenBy(r => (string)r.partCode).ToList();
            var n = top ?? 0;
            var outRows = n > 0 ? ordered.Take(n).ToList() : ordered;

            return Results.Ok(new
            {
                count = outRows.Count, fromDate = f, toDate = to, top = n > 0 ? n : (int?)null,
                costingMethod = mcc,
                zeroCostFallback = mcc != "FIFO",
                zeroCostNote = mcc != "FIFO"
                    ? "NGUá»’N sáº½ tráº£ TongGiaNhap = 0 vĂ¬ tham sá»‘ MCC cá»§a Ä‘áº¡i lĂ½ khĂ´ng pháº£i FIFO (nhĂ¡nh bĂ¬nh quĂ¢n "
                      + "gia quyá»n Ä‘Ă£ bá»‹ COMMENT) â‡’ toĂ n bá»™ doanh thu bá»‹ bĂ¡o lĂ  lá»£i nhuáº­n. MiniHTC VáºªN tĂ­nh giĂ¡ "
                      + "vá»‘n tháº­t (cá»™t profit); xem profitIfSourceBehaviour Ä‘á»ƒ biáº¿t con sá»‘ nguá»“n sáº½ ra."
                    : "MCC = FIFO â‡’ nguá»“n vĂ  MiniHTC tĂ­nh giá»‘ng nhau.",
                onlyLiveConfirmed1537 = "#1537: Ser_InvReportPartTopProfit_WH â€” BizCarSv.WH.cs:6879, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:30630 (goi thang khong hau to)",
                whTwinIdentical = true,
                whTwinNote = "Ser_InvReportPartTopProfit_WH (WH.cs:6879) diff vá»›i báº£n Main (Inventory.Report.cs:5929) "
                    + "GIá»NG Há»†T ngoĂ i pháº§n Ä‘á»‹nh tuyáº¿n CSDL (_dbDealer vs _dbWH) + tĂªn hĂ m/mĂ£ lá»—i. Äáº¿m chuá»—i: "
                    + "Else '0' / paramcode='MCC' / like '%%' / GetAverageCost / order by Profit desc Ä‘á»u 1=1 hai bĂªn "
                    + "â‡’ Lá»–I GIĂ Vá»N = 0 CĂ“ á» Cáº¢ HAI Báº¢N, sá»­a thĂ¬ pháº£i sá»­a cáº£ hai.",
                orderByNote = "HĂ m nĂ y CĂ“ order by Profit desc, partcode trong chĂ­nh cĂ¢u láº¥y TOP â‡’ KHĂ”NG dĂ­nh "
                    + "lá»—i thiáº¿u ORDER BY cá»§a #415.",
                soldOnlyNote = "Nguá»“n lá»c StockOutNo like '%%' â€” trĂ´ng nhÆ° khĂ´ng lá»c, nhÆ°ng like LOáº I NULL "
                    + "â‡’ thá»±c cháº¥t chá»‰ láº¥y lĂ´ ÄĂƒ XUáº¤T.",
                droppedNotInMaster,
                droppedNotInMasterNote = droppedNotInMaster > 0
                    ? "Phá»¥ tĂ¹ng khĂ´ng cĂ³ trong danh má»¥c bá»‹ loáº¡i: nguá»“n left join ser_mst_part rá»“i Ä‘Æ°a "
                      + "p.Dealercode vĂ o WHERE â‡’ LEFT join cháº¿t (lá»‡ #414)."
                    : null,
                statusBlacklistNote = "Status not in ('4','5') lĂ  danh sĂ¡ch ÄEN â€” mĂ£ láº¡ hoáº·c NULL VáºªN Ä‘Æ°á»£c tĂ­nh.",
                dateNote = "Ba má»‘c cĂ¹ng lĂºc: DateOut trong khoáº£ng, VĂ€ DateIn <= toDate (lĂ´ nháº­p sau ká»³ bá»‹ loáº¡i).",
                priceFallbackNote = "GiĂ¡ láº¥y dĂ²ng chi tiáº¿t phiáº¿u trÆ°á»›c, khĂ´ng cĂ³ má»›i láº¥y giĂ¡ lÆ°u á»Ÿ lĂ´ "
                    + "(isnull(sidd.Price, isnull(pf.SIPrice,0))) â€” hai nguá»“n giĂ¡ cho cĂ¹ng má»™t lĂ´.",
                rows = outRows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/part-top-revenue", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, int? top, string? warehouse) =>
        {
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;   // â ï¸ nguá»“n coi lĂ  00:00:00 cá»§a ngĂ y nĂ y

            var outs = await db.PartStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3"
                    && (warehouse == null || s.WarehouseCode == warehouse))
                .Select(s => new { s.Id, s.StockOutDate }).ToListAsync();
            // ÄĂºng nguá»“n: má»‘c trĂªn so vá»›i 00:00 cá»§a ngĂ y káº¿t thĂºc â‡’ loáº¡i phiáº¿u trong ngĂ y cuá»‘i sau 0 giá».
            var okIds = outs.Where(s => s.StockOutDate >= f && s.StockOutDate <= to)
                .Select(s => s.Id).ToHashSet();
            var excludedOnEndDate = outs.Count(s => s.StockOutDate.Date == to && s.StockOutDate > to);

            var lines = await db.PartStockOutLines
                .Where(l => l.OrgId == t.OrgId && okIds.Contains(l.StockOutId)).AsNoTracking().ToListAsync();

            var partNames = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());

            // Amount = giĂ¡*SL + giĂ¡*SL*VAT/100 (VAT lĂ  PHáº¦N TRÄ‚M). AmountNoVat cá»§a nguá»“n lĂ  cá»™t CHáº¾T.
            var grouped = lines.GroupBy(l => l.PartCode).Select(g => new
            {
                partCode = g.Key,
                partName = partNames.TryGetValue(g.Key, out var pn) ? pn.PartName : null,
                unit = partNames.TryGetValue(g.Key, out var pu) ? pu.Unit : null,
                amountFinal = g.Sum(l => (l.Price ?? 0) * l.Quantity
                                       + (l.Price ?? 0) * l.Quantity * (l.VAT) / 100m),
                lineCount = g.Count(),
            }).Where(x => x.amountFinal > 0).ToList();

            var notInMaster = grouped.Where(x => x.partName == null).Select(x => x.partCode).ToList();

            // đŸ“Œ Cá» Ă Lá»†CH: sáº¯p giáº£m dáº§n rá»“i má»›i cáº¯t N. Nguá»“n KHĂ”NG sáº¯p â‡’ tráº£ N dĂ²ng báº¥t ká»³.
            var n = top ?? 0;
            var ordered = grouped.OrderByDescending(x => x.amountFinal).ToList();
            var rows = n > 0 ? ordered.Take(n).ToList() : ordered;   // Ă´ trá»‘ng â‡’ nguá»“n tráº£ TOĂ€N Bá»˜

            return Results.Ok(new
            {
                count = rows.Count, fromDate = f, toDate = to, top = n > 0 ? n : (int?)null,
                grandTotal = rows.Sum(x => x.amountFinal),
                sourceHasNoOrderBy = true,
                orderByNote = "CĂ¢u láº¥y TOP cá»§a nguá»“n KHĂ”NG cĂ³ ORDER BY (hai ORDER BY phĂ­a trÆ°á»›c náº±m trĂªn "
                    + "SELECT INTO nĂªn vĂ´ nghÄ©a) â‡’ WinForm tráº£ N dĂ²ng Báº¤T Ká»², khĂ´ng pháº£i N dĂ²ng doanh thu cao "
                    + "nháº¥t. MiniHTC Cá» Ă sáº¯p giáº£m dáº§n rá»“i má»›i cáº¯t â€” sá»‘ hai bĂªn cĂ³ thá»ƒ KHĂC nhau.",
                emptyTopReturnsAllNote = "Ă” Top Ä‘á»ƒ trá»‘ng â‡’ nguá»“n sinh \"select  * from â€¦\" â‡’ tráº£ TOĂ€N Bá»˜, "
                    + "khĂ´ng giá»›i háº¡n. MiniHTC giá»¯ Ä‘Ăºng: khĂ´ng truyá»n top thĂ¬ tráº£ háº¿t.",
                sqlInjectionNote = "Nguá»“n ghĂ©p \"Top \" + ná»™i dung Ă´ nháº­p rá»“i Replace tháº³ng vĂ o SQL â€” khĂ´ng kiá»ƒm "
                    + "sá»‘, khĂ´ng tham sá»‘ hoĂ¡.",
                endDateExclusive = true,
                endDateNote = "Nguá»“n so StockOutTime <= 'yyyy-MM-dd' (ngáº§m 00:00:00) â‡’ phiáº¿u xuáº¥t trong NGĂ€Y "
                    + "CUá»I sau 0 giá» bá»‹ loáº¡i â€” lá»‡ch má»™t ngĂ y, im láº·ng.",
                excludedOnEndDate,
                statusNote = "Lá»c sto.Status = 3 â€” tráº¡ng thĂ¡i báº±ng Sá», khĂ¡c cĂ¡c báº£ng dĂ¹ng mĂ£ chá»¯ cĂ¹ng há»‡.",
                deadColumnNote = "Nguá»“n tĂ­nh AmountNoVat á»Ÿ báº£ng táº¡m rá»“i khĂ´ng bao giá» dĂ¹ng.",
                notInMaster,
                notInMasterNote = notInMaster.Count > 0
                    ? "MĂ£ phá»¥ tĂ¹ng khĂ´ng cĂ³ trong danh má»¥c: nguá»“n left join rá»“i group by cá»™t cá»§a danh má»¥c â‡’ cĂ¡c mĂ£ "
                      + "nĂ y bá»‹ GOM CHUNG vĂ o má»™t nhĂ³m NULL (khĂ´ng máº¥t dĂ²ng, nhÆ°ng trá»™n nhiá»u mĂ£ lĂ m má»™t)."
                    : null,
                zeroExcludedNote = "where AmountFinal > 0 â‡’ phá»¥ tĂ¹ng doanh thu 0 hoáº·c Ă‚M (tráº£ hĂ ng) khĂ´ng xuáº¥t hiá»‡n.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/customer-to-htc", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? tradeMark, string? dealer) =>
        {
            var f = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId
                    && (dealer == null || c.DealerCode == dealer)).AsNoTracking().ToListAsync();
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var customers = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var marks = await db.ServiceTradeMarks.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var cusBy = customers.GroupBy(c => c.CusCode).ToDictionary(g => g.Key, g => g.First());
            var mdlBy = models.GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            var markBy = marks.GroupBy(m => m.TradeMarkCode).ToDictionary(g => g.Key, g => g.First());

            // Bá»™ lá»c hĂ£ng: LIKE HAI Äáº¦U, khĂ´ng so báº±ng (táº§ng service dá»±ng "like %x%").
            var tmLike = (tradeMark ?? "").Trim();
            var rows = new List<object>();
            int droppedNoRO = 0, droppedNoTradeMark = 0, droppedByStatus = 0;

            foreach (var car in cars)
            {
                // LEFT JOIN ser_ro â€” nhÆ°ng WHERE bĂªn dÆ°á»›i sáº½ huá»· tĂ­nh cháº¥t LEFT.
                var carROs = ros.Where(r => r.CarID != null && r.CarID == car.CarID
                                         && r.DealerCode == car.DealerCode).ToList();
                if (carROs.Count == 0) { droppedNoRO++; continue; }   // ro.ROID is not null

                foreach (var ro in carROs)
                {
                    if (ro.Status != "Paid" && ro.Status != "Finished") { droppedByStatus++; continue; }
                    if (ro.CheckInDate == null) { droppedByStatus++; continue; }
                    var d = ro.CheckInDate.Value.Date;
                    if (d < f || d > to) continue;                     // datediff(day,â€¦) >= 0 hai chiá»u

                    if (tmLike.Length > 0 &&
                        !(car.TradeMark ?? "").Contains(tmLike, StringComparison.OrdinalIgnoreCase)) continue;

                    // đŸ”´ Ná»‘i TRONG vá»›i danh má»¥c hĂ£ng: khĂ´ng cĂ³ trong danh má»¥c â‡’ Máº¤T DĂ’NG.
                    if (car.TradeMark == null || !markBy.TryGetValue(car.TradeMark, out var mark))
                    { droppedNoTradeMark++; continue; }

                    cusBy.TryGetValue(car.CusID ?? "", out var cus);
                    mdlBy.TryGetValue(car.ModelCode ?? "", out var mdl);

                    rows.Add(new
                    {
                        CusName = cus?.CusName,
                        Address = cus?.Address,
                        Phone = cus?.Tel ?? cus?.Mobile,        // isnull(tel, mobile)
                        CarID = car.CarID,
                        PlateNo = car.PlateNo,
                        FrameNo = car.FrameNo,
                        // Cá»™t nĂ y CHá»ˆ cĂ³ á»Ÿ nhĂ¡nh "cĂ³ lá»c hĂ£ng" cá»§a nguá»“n â€” xem shapeNote.
                        TradeMarkName = tmLike.Length > 0 ? mark.TradeMarkName : null,
                        TradeMarkNameModel = mark.TradeMarkName + " - " + (mdl?.ModelName ?? ""),
                        RONo = "LS-" + ro.RONo,                 // tiá»n tá»‘ cá»©ng cá»§a nguá»“n
                        CheckInDate = ro.CheckInDate,
                        CusRequest = ro.CusRequest,
                        CusAddress = ro.CusAddress,
                    });
                }
            }
            rows = rows.OrderBy(r => (string?)r.GetType().GetProperty("CusName")!.GetValue(r)).ToList();

            return Results.Ok(new
            {
                count = rows.Count, fromDate = f, toDate = to,
                tradeMarkFilter = tmLike.Length > 0 ? "like %" + tmLike + "%" : null,
                shapeNote = "Nguá»“n cĂ³ HAI nhĂ¡nh SQL gáº§n nhÆ° giá»‘ng há»‡t; khĂ¡c biá»‡t DUY NHáº¤T lĂ  nhĂ¡nh CĂ“ lá»c hĂ£ng "
                    + "chá»n thĂªm cá»™t TradeMarkName. Äiá»u kiá»‡n ráº½ nhĂ¡nh KHĂ”NG Ä‘á»•i bá»™ lá»c (má»‡nh Ä‘á» lá»c náº±m á»Ÿ cáº£ hai "
                    + "nhĂ¡nh) â‡’ hĂ¬nh dáº¡ng káº¿t quáº£ Ä‘á»•i theo viá»‡c ngÆ°á»i dĂ¹ng cĂ³ tick Ă´ hĂ£ng hay khĂ´ng.",
                droppedNoRO, droppedByStatus, droppedNoTradeMark,
                deadLeftJoinNote = "Ba `left join` cá»§a nguá»“n thá»±c cháº¥t lĂ  INNER: cĂ¡c báº£ng danh má»¥c ná»‘i theo "
                    + "ro.DealerCode (NULL khi xe chÆ°a cĂ³ lá»‡nh sá»­a), ser_mst_TradeMark ná»‘i TRONG, vĂ  WHERE cĂ²n "
                    + "co ro.ROID is not null + ro.Status thuoc PAID/FNS. Xe chua tung vao xuong KHONG bao gio "
                    + "xuáº¥t hiá»‡n, dĂ¹ Ä‘á»c SQL thĂ¬ tÆ°á»Ÿng cĂ³.",
                droppedNoTradeMarkNote = droppedNoTradeMark > 0
                    ? "Xe mang mĂ£ hĂ£ng KHĂ”NG cĂ³ trong danh má»¥c ser_mst_TradeMark bá»‹ loáº¡i háº³n (ná»‘i TRONG)."
                    : null,
                nameNote = "HĂ m tĂªn Ser_Count_Customer_ToHTC nhÆ°ng KHĂ”NG Ä‘áº¿m gĂ¬ â€” tráº£ danh sĂ¡ch chi tiáº¿t.",
                dateRangeNote = "Má»‘c ngĂ y so theo NGĂ€Y, bao gá»“m cáº£ hai Ä‘áº§u (datediff(day,â€¦) >= 0 hai chiá»u).",
                bakedParamNote = "Nguá»“n nhĂºng tháº³ng @DealerCode/@FromDate/@ToDate vĂ o chuá»—i SQL "
                    + "(StringUtils.Replace), khĂ´ng dĂ¹ng tham sá»‘ â€” cĂ¹ng bá» máº·t tiĂªm SQL nhÆ° #413.",
                columnNameMapNote = "MiniHTC: ServiceCar.TradeMark (nguá»“n TradeMarkCode), ModelCode (nguá»“n "
                    + "ModelID), ServiceCustomer.CusCode (nguá»“n CusID) â€” Ă¡nh xáº¡ theo Ă½ nghÄ©a.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/report/receivable-debit", async (AppDbContext db, ITenantContext t, DateTime? toDate,
            string? scope) =>
        {
            var cut = (toDate ?? DateTime.Today).Date;

            // (1) ná»£ + thu theo KHĂCH HĂ€NG
            var cusDebits = await db.CusDebits.Where(x => x.OrgId == t.OrgId)
                .Where(x => x.DebitDate == null || x.DebitDate.Value.Date <= cut)
                .GroupBy(x => new { x.CusId, x.CusName })
                .Select(g => new { g.Key.CusId, g.Key.CusName, Debit = g.Sum(x => x.DebitAmount), Paid = g.Sum(x => x.PaidAmount) })
                .ToListAsync();

            // (2) ná»£ + thu theo HĂƒNG Báº¢O HIá»‚M
            var insDebits = await db.InsDebits.Where(x => x.OrgId == t.OrgId)
                .Where(x => x.DebitDate == null || x.DebitDate.Value.Date <= cut)
                .GroupBy(x => new { x.InsNo, x.InsName })
                .Select(g => new { g.Key.InsNo, g.Key.InsName, Debit = g.Sum(x => x.DebitAmount), Paid = g.Sum(x => x.PaidAmount) })
                .ToListAsync();

            var insRows = insDebits
                .Select(x => new { itemCode = x.InsNo, itemName = x.InsName, remark = "Báº£o hiá»ƒm ná»£", debitAmount = x.Debit - x.Paid })
                .Where(r => r.debitAmount != 0).ToList();
            var cusRows = cusDebits
                .Select(x => new { itemCode = x.CusId, itemName = x.CusName, remark = "KhĂ¡ch hĂ ng ná»£", debitAmount = x.Debit - x.Paid })
                .Where(r => r.debitAmount != 0).ToList();

            // union all giá»¯a hai nhĂ¡nh â€” Ä‘Ăºng nguá»“n (khĂ´ng khá»­ trĂ¹ng).
            var rows = insRows.Concat(cusRows).OrderByDescending(r => r.debitAmount).ToList();

            return Results.Ok(new
            {
                toDate = cut,
                totalInsurance = insRows.Sum(r => r.debitAmount),
                totalCustomer = cusRows.Sum(r => r.debitAmount),
                grandTotal = rows.Sum(r => r.debitAmount),
                count = rows.Count,
                rows,
                legacyRows = (object?)null,
                // #413 nhĂ¡nh thá»© ba chá»‰ cĂ³ á»Ÿ báº£n Main; báº£n _WH thiáº¿u háº³n.
                scope = string.Equals(scope, "wh", StringComparison.OrdinalIgnoreCase) ? "wh" : "main",
                legacyBranchInSource = !string.Equals(scope, "wh", StringComparison.OrdinalIgnoreCase),
                whDivergenceNote = "Báº£n _WH cá»§a nguá»“n (WH.cs:10764) THIáº¾U Háº²N nhĂ¡nh union "
                    + "BaoCoCongNoKhachHang_20170101 mĂ  báº£n Main (Service.Report.cs:2605) cĂ³ â‡’ cĂ¹ng Ä‘áº¡i lĂ½, cĂ¹ng "
                    + "má»‘c ngĂ y, hai mĂ n cho HAI Tá»”NG Ná»¢ khĂ¡c nhau, khĂ´ng cáº£nh bĂ¡o gĂ¬.",
                legacyTableFrozenNote = "TĂªn báº£ng Ä‘Ă³ng bÄƒng theo ngĂ y (_20170101): má»™t báº£ng chá»‘t 2017 náº±m cá»©ng "
                    + "trong bĂ¡o cĂ¡o Ä‘ang cháº¡y.",
                bakedDealerCodeNote = "Nguá»“n nhĂºng tháº³ng mĂ£ Ä‘áº¡i lĂ½ vĂ o chuá»—i SQL (StringUtils.Replace), khĂ´ng "
                    + "dĂ¹ng tham sá»‘ â€” bá» máº·t tiĂªm SQL vĂ  lĂ  kiá»ƒu trá»™n nhĂ¡y/tham sá»‘ Ä‘Ă£ tá»«ng gĂ¢y guard cháº¿t cĂ¢m.",
                note = "Nguá»“n cĂ²n union báº£ng chá»‘t lá»‹ch sá»­ BaoCoCongNoKhachHang_20170101 (DB CommonCenter) â€” MiniHTC chÆ°a cĂ³ báº£ng nĂ y, KHĂ”NG bá»‹a dá»¯ liá»‡u."
            });
        }).RequireAuthorization();


        // BĂ¡o cĂ¡o tá»•ng cĂ´ng ná»£ khĂ¡ch hĂ ng: Ä‘áº§u ká»³ 0, phĂ¡t sinh tÄƒng = tá»•ng ná»£, phĂ¡t sinh giáº£m = tá»•ng thu, cuá»‘i ká»³ = dÆ° ná»£.
        app.MapGet("/api/report/cusdebit-total", async (AppDbContext db, ITenantContext t) =>
        {
            var rows = await db.CusDebits.Where(x => x.OrgId == t.OrgId)
                .GroupBy(x => new { x.CusId, x.CusName })
                .Select(g => new { code = g.Key.CusId, name = g.Key.CusName, increase = g.Sum(x => x.DebitAmount), decrease = g.Sum(x => x.PaidAmount), closing = g.Sum(x => x.DebitAmount - x.PaidAmount), count = g.Count() })
                .OrderByDescending(r => r.closing).ToListAsync();
            return Results.Ok(new { totalIncrease = rows.Sum(r => r.increase), totalDecrease = rows.Sum(r => r.decrease), totalClosing = rows.Sum(r => r.closing), rows });
        }).RequireAuthorization();


        // BĂ¡o cĂ¡o lá»‹ch sá»­ thu tiá»n dá»‹ch vá»¥: gá»™p thu tiá»n khĂ¡ch hĂ ng + báº£o hiá»ƒm theo ngĂ y.
        app.MapGet("/api/report/service-payments", async (AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate) =>
        {
            var cusPay = await (from p in db.CusDebitPayments.Where(x => x.OrgId == t.OrgId)
                                join h in db.CusDebits.Where(x => x.OrgId == t.OrgId) on p.CusDebitId equals h.Id
                                select new { p.PaymentAmount, p.PayDate, debitNo = h.DebitNo, payer = h.CusName, payerType = "Customer", p.Note }).ToListAsync();
            var insPay = await (from p in db.InsDebitPayments.Where(x => x.OrgId == t.OrgId)
                                join h in db.InsDebits.Where(x => x.OrgId == t.OrgId) on p.InsDebitId equals h.Id
                                select new { p.PaymentAmount, p.PayDate, debitNo = h.DebitNo, payer = h.InsName, payerType = "Insurance", p.Note }).ToListAsync();
            var all = cusPay.Concat(insPay);
            if (fromDate.HasValue) all = all.Where(x => x.PayDate.HasValue && x.PayDate.Value.Date >= fromDate.Value.Date);
            if (toDate.HasValue) all = all.Where(x => x.PayDate.HasValue && x.PayDate.Value.Date <= toDate.Value.Date);
            var rows = all.OrderByDescending(x => x.PayDate).Select(x => new { x.debitNo, x.payer, x.payerType, x.PaymentAmount, payDate = x.PayDate.HasValue ? x.PayDate.Value.ToString("yyyy-MM-dd") : "", x.Note }).ToList();
            return Results.Ok(new { count = rows.Count, total = rows.Sum(r => r.PaymentAmount), rows });
        }).RequireAuthorization();


        // ===== đŸ”´ #272 Xáº¾P HĂ€NG Äáº¨Y NO-SHOW SANG HCC =====
        // Nguá»“n: pháº§n "Call HCC" cá»§a `HCC_NoShow_CreateOSX` (`BizCarSv.HCC.cs:704-763`, **chá»‰ cĂ³ trĂªn mĂ¡y 150**).
        //
        // đŸ”´ TĂ€I KHOáº¢N ÄÄ‚NG NHáº¬P HCC LĂ€ TĂ€I KHOáº¢N Ná»€N, KHĂ”NG PHáº¢I NGÆ¯á»œI DĂ™NG:
        //   `HCCService.Login(url, GwUserCode, GwPassword, tid, **_strOS_HCC_BG_WAUserCode**, **â€¦BG_WAUserPassword**)`
        //   â€” khĂ¡c háº³n `CommonSignIn2026NC` (truyá»n chĂ­nh máº­t kháº©u ngÆ°á»i Ä‘Äƒng nháº­p). Job cháº¡y khĂ´ng cĂ³ ngÆ°á»i dĂ¹ng
        //   nĂ o ngá»“i Ä‘Ă³, nĂªn pháº£i dĂ¹ng tĂ i khoáº£n riĂªng; Ä‘Äƒng nháº­p há»ng â‡’ nĂ©m `..._HCCLoginFail`.
        //
        // đŸ”´ `AppAgent = "BizSkodaService"` â€” chuá»—i Cá» Äá»NH, vĂ  nĂ³ ghi **Skoda** trong há»‡ TCMotor/Hyundai.
        //   Dáº¥u váº¿t copy tá»« báº£n dá»±ng cá»§a hĂ£ng khĂ¡c. Giá»¯ nguyĂªn vÄƒn khi Ä‘á»‘i soĂ¡t log phĂ­a HCC, Ä‘á»«ng "sá»­a cho Ä‘Ăºng".
        //   CĂ¹ng khá»‘i: `UtcOffset = "7"`, `Authorization = "Bearer " + AccessToken`.
        //
        // â˜ ï¸ Káº¾T QUáº¢ Äáº¨Y KHĂ”NG ÄÆ¯á»¢C KIá»‚M: cáº£ khá»‘i kiá»ƒm `objCMyMsgResult` vĂ  lá»‡nh `throw` Ä‘á»u **bá»‹ comment**
        //   â‡’ HCC tráº£ lá»—i thĂ¬ job váº«n coi nhÆ° xong, **há»ng Ă¢m tháº§m**. (Lá»‡nh throw bá»‹ comment Ä‘Ă³ cĂ²n dĂ¹ng NHáº¦M háº±ng
        //   lá»—i cá»§a hĂ m khĂ¡c: `HCC_Appointment_AddOSX_InvalidOutSite` náº±m trong `HCC_NoShow_CreateOSX`.)
        //   â‡’ Port **KHĂ”NG báº¯t chÆ°á»›c chá»— há»ng Ă¢m tháº§m**: cĂ³ trá»¥c tráº¡ng thĂ¡i "R" + ghi chĂº lá»—i. Sai lá»‡ch Cá» Ă.
        //
        // đŸ”´ Nguá»“n Ä‘áº©y **THEO Tá»ªNG Äáº I LĂ** (vĂ²ng láº·p `dt_Mst_Dealer`) â‡’ nháº­t kĂ½ cÅ©ng má»™t dĂ²ng / má»™t Ä‘áº¡i lĂ½.
        app.MapPost("/api/hcc/noshow/queue", async (AppDbContext db, ITenantContext t, string? dealer, int? months) =>
        {
            var m = months ?? 6;
            if (m != 6 && m != 12)
                return Results.BadRequest(new { error = "months chá»‰ nháº­n 6 hoáº·c 12 (nguá»“n chá»‰ Ä‘á»‹nh nghÄ©a hai má»‘c)." });

            var now = DateTime.Now;
            var noShowType = m == 6 ? "6Month" : "12Month";
            var fromDate = now.AddMonths(m == 6 ? -12 : -24).Date;
            var toDate = now.AddMonths(m == 6 ? -6 : -12).Date.AddDays(1).AddSeconds(-1);

            var dealers = db.Dealers.Where(d => d.OrgId == t.OrgId && d.OrgHCCID != null);
            if (!string.IsNullOrWhiteSpace(dealer)) dealers = dealers.Where(d => d.DealerCode == dealer!.Trim().ToUpperInvariant());
            var dealerList = await dealers.AsNoTracking().ToListAsync();

            var created = new List<HccNoShowPush>();
            foreach (var d in dealerList)
            {
                var count = await (from car in db.ServiceCars
                                   join cus in db.ServiceCustomers on car.CusID equals cus.CusCode
                                   where car.OrgId == t.OrgId && cus.OrgId == t.OrgId
                                         && car.CurrentServiceDate > fromDate && car.CurrentServiceDate <= toDate
                                         && cus.DealerCode == d.DealerCode && cus.FlagActive == "1"
                                   select car.Id).CountAsync();

                // Danh sĂ¡ch rá»—ng â‡’ nguá»“n KHĂ”NG gá»i HCC (guard `strOrgID` váº«n null). KhĂ´ng táº¡o dĂ²ng nháº­t kĂ½.
                if (count == 0) continue;

                var row = new HccNoShowPush
                {
                    OrgId = t.OrgId, NoShowType = noShowType, DealerCode = d.DealerCode,
                    WindowFrom = fromDate, WindowTo = toDate, CandidateCount = count, PushStatus = "P",
                };
                db.HccNoShowPushes.Add(row); created.Add(row);
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                noShowType,
                from = fromDate.ToString("yyyy-MM-dd HH:mm:ss"), to = toDate.ToString("yyyy-MM-dd HH:mm:ss"),
                dealersScanned = dealerList.Count, queued = created.Count,
                skippedEmpty = dealerList.Count - created.Count,
                items = created.Select(x => new { x.Id, x.DealerCode, x.CandidateCount, x.PushStatus }),
            });
        }).RequireAuthorization();


        // #272 Äá»c nháº­t kĂ½ Ä‘áº©y NoShow.
        app.MapGet("/api/hcc/noshow/pushes", async (AppDbContext db, ITenantContext t, string? dealer, string? status) =>
        {
            var qy = db.HccNoShowPushes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.PushStatus == status);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.Id, x.NoShowType, x.DealerCode, x.CandidateCount, x.PushStatus, x.PushNote,
                windowFrom = x.WindowFrom.ToString("yyyy-MM-dd HH:mm:ss"),
                windowTo = x.WindowTo.ToString("yyyy-MM-dd HH:mm:ss"),
                pushDateTime = x.PushDateTime.HasValue ? x.PushDateTime.Value.ToString("yyyy-MM-dd HH:mm:ss") : null,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #272 Ghi káº¿t quáº£ Ä‘áº©y (bá»™ Ä‘áº©y gá»i láº¡i). Nguá»“n Bá» QUA káº¿t quáº£ (khá»‘i kiá»ƒm bá»‹ comment) â€” port ghi láº¡i.
        app.MapPost("/api/hcc/noshow/pushes/{id}/result", async (long id, HccNoShowResultDto dto, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.HccNoShowPushes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            var to = (dto.ToStatus ?? "").Trim().ToUpperInvariant();
            if (to != "A" && to != "R") return Results.BadRequest(new { error = "ToStatus chá»‰ nháº­n A (thĂ nh cĂ´ng) hoáº·c R (lá»—i)." });
            if (to == "R" && string.IsNullOrWhiteSpace(dto.Note))
                return Results.BadRequest(new { error = "Äáº©y lá»—i pháº£i ghi lĂ½ do (nguá»“n nuá»‘t lá»—i, port thĂ¬ khĂ´ng)." });
            row.PushStatus = to; row.PushDateTime = DateTime.Now; row.PushNote = dto.Note;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.PushStatus, row.PushDateTime, row.PushNote });
        }).RequireAuthorization();


        // ===== đŸ”´ #433 Cáº¤U HĂŒNH MĂY CHá»¦ THÆ¯ (`Email_Config`) â€” **KHĂC** `Email_ConfigSendAuto` cá»§a #290 =====
        // Nguá»“n: `Views/SendEmail/FrmEmail_ConfigCreate.cs` (238 dĂ²ng) â†’ `EmailSendEmailService`
        //   `Email_Config_Get / _Create / _Update`.
        // â ï¸ Hai báº£ng tĂªn gáº§n giá»‘ng nhau: `Email_ConfigSendAuto` (#290) lĂ  **lá»‹ch gá»­i tá»± Ä‘á»™ng**;
        //   `Email_Config` lĂ  **thĂ´ng sá»‘ SMTP**. Grep theo "Email_Config" trĂºng cáº£ hai â€” dá»… tÆ°á»Ÿng Ä‘Ă£ port.
        //
        // đŸ”´ **Äá»ŒC CĂ“ Lá»ŒC Äáº I LĂ, GHI THĂŒ KHĂ”NG**:
        //     `db.Email_Config_Get(**SystemGlobal.strDealerCode**, strID_config, â€¦)  //20121010 huongkt`
        //     `db.Email_Config_Create(**""**, strPort, strTimeOut, â€¦)`   â† tham sá»‘ Ä‘áº§u Ä‘á»ƒ **Rá»–NG**
        //   ChĂº thĂ­ch `20121010` cho tháº¥y pháº¡m vi theo Ä‘áº¡i lĂ½ Ä‘Æ°á»£c thĂªm vĂ o **Ä‘Æ°á»ng Äá»ŒC** mĂ  **quĂªn Ä‘Æ°á»ng GHI**.
        //   â‡’ Cáº¥u hĂ¬nh vá»«a táº¡o **khĂ´ng mang mĂ£ Ä‘áº¡i lĂ½** nĂªn chĂ­nh mĂ n Ä‘Ă³ **Ä‘á»c láº¡i khĂ´ng tháº¥y**; ngÆ°á»i dĂ¹ng báº¥m
        //     Táº¡o thĂ nh cĂ´ng rá»“i má»Ÿ láº¡i tháº¥y trá»‘ng, vĂ  báº¥m Táº¡o tiáº¿p â‡’ **sinh ra nhiá»u báº£n ghi má»“ cĂ´i**.
        //   đŸ“Œ MiniHTC **Cá» Ă Lá»†CH**: ghi kĂ¨m `dealerCode` Ä‘á»ƒ Ä‘á»c-ghi cĂ¹ng pháº¡m vi, vĂ  tráº£ cá» `dealerScopeFixed`.
        //
        // đŸ”´ **Máº¬T KHáº¨U SMTP LÆ¯U NGUYĂN VÄ‚N**: form láº¥y `txtmailServerPassword.Text.Trim()` rá»“i truyá»n tháº³ng
        //   xuá»‘ng, khĂ´ng bÄƒm, khĂ´ng mĂ£ hoĂ¡. Ă” nháº­p chá»‰ Ä‘á»•i `PasswordChar` **sau khi lÆ°u xong** â€” tá»©c lĂºc gĂµ váº«n
        //   hiá»‡n rĂµ. ÄĂ¢y lĂ  dá»¯ liá»‡u nháº¡y cáº£m, ghi vĂ o log Ä‘á»ƒ bĂªn nghiá»‡p vá»¥ quyáº¿t cĂ¡ch xá»­ lĂ½.
        //
        // â ï¸ `EnableSSL` lÆ°u chuá»—i `"True"`/`"False"` (tá»« `Convert.ToString(chk.Checked)`), **khĂ´ng** theo quy Æ°á»›c
        //   cá» `"1"`/`"0"` cá»§a há»‡; lĂºc Ä‘á»c láº¡i nguá»“n so `== "False"` â‡’ **má»i giĂ¡ trá»‹ khĂ¡c "False" Ä‘á»u thĂ nh báº­t**.
        // â ï¸ Guard cá»§a form (`ValidateInput`) báº¯t buá»™c **nÄƒm** Ă´: Ä‘á»‹a chá»‰ mĂ¡y chá»§ Â· TimeOut Â· Port Â· Máº­t kháº©u Â· User.
        //   â ï¸ **KHĂ”NG** kiá»ƒm Port/TimeOut cĂ³ pháº£i sá»‘ hay khĂ´ng â‡’ nháº­p chá»¯ váº«n lÆ°u Ä‘Æ°á»£c.
        // â ï¸ NhĂ¡nh táº¡o vĂ  nhĂ¡nh sá»­a **há»i xĂ¡c nháº­n báº±ng hai thĂ´ng Ä‘iá»‡p khĂ¡c nhau** rá»“i má»›i gá»i; sau khi táº¡o,
        //   form tá»± chuyá»ƒn sang cháº¿ Ä‘á»™ sá»­a (`b_isUpdate = true`) vĂ  giá»¯ `IdConfig` vá»«a nháº­n.
        app.MapGet("/api/emailserverconfigs", async (AppDbContext db, ITenantContext t, string? dealer) =>
        {
            var qy = db.EmailServerConfigs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer!.Trim());
            var items = await qy.OrderBy(x => x.Id).Select(x => new
            {
                x.IdConfig, x.DealerCode, x.MailServerAddress, x.MailServerUser,
                x.Port, x.TimeOut, x.EnableSSL,
                // KhĂ´ng tráº£ máº­t kháº©u ra danh sĂ¡ch; chá»‰ bĂ¡o Ä‘Ă£ Ä‘áº·t hay chÆ°a.
                hasPassword = !string.IsNullOrEmpty(x.MailServerPassword), x.CreatedAt,   // #1291 Â§12
            }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                passwordNote = "Nguá»“n lÆ°u máº­t kháº©u SMTP NGUYĂN VÄ‚N. Endpoint nĂ y KHĂ”NG tráº£ máº­t kháº©u ra danh sĂ¡ch "
                    + "(chá»‰ bĂ¡o hasPassword) â€” cá»‘ Ă½ khĂ¡c nguá»“n, vĂ¬ tráº£ ra lĂ  phĂ¡t tĂ¡n thĂªm.",
            });
        }).RequireAuthorization();


        app.MapPost("/api/emailserverconfigs", async (EmailServerConfigDto dto, AppDbContext db, ITenantContext t) =>
        {
            // Guard cá»§a form: NÄ‚M Ă´ báº¯t buá»™c, Ä‘Ăºng thá»© tá»± bĂ¡o lá»—i cá»§a nguá»“n.
            if (string.IsNullOrWhiteSpace(dto.MailServerAddress))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p Äá»‹a chá»‰ mail server" });
            if (string.IsNullOrWhiteSpace(dto.TimeOut))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p TimeOut" });
            if (string.IsNullOrWhiteSpace(dto.Port))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p Port" });
            if (string.IsNullOrWhiteSpace(dto.MailServerPassword))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p Máº­t kháº©u" });
            if (string.IsNullOrWhiteSpace(dto.MailServerUser))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p User" });

            // Nguá»“n KHĂ”NG kiá»ƒm Port/TimeOut lĂ  sá»‘ â€” giá»¯ 1:1, chá»‰ BĂO Cá»œ.
            var portNotNumeric = !int.TryParse(dto.Port!.Trim(), out _);
            var timeOutNotNumeric = !int.TryParse(dto.TimeOut!.Trim(), out _);

            var id = "EC" + DateTime.Now.ToString("yyMMddHHmmss");
            var r = new EmailServerConfig
            {
                OrgId = t.OrgId, IdConfig = id,
                // đŸ”´ Cá» Ă Lá»†CH: nguá»“n truyá»n chuá»—i rá»—ng á»Ÿ Ä‘Ă¢y nĂªn báº£n ghi khĂ´ng Ä‘á»c láº¡i Ä‘Æ°á»£c.
                DealerCode = dto.DealerCode?.Trim(),
                MailServerAddress = dto.MailServerAddress!.Trim(),
                MailServerUser = dto.MailServerUser!.Trim(),
                MailServerPassword = dto.MailServerPassword!.Trim(),
                Port = dto.Port!.Trim(), TimeOut = dto.TimeOut!.Trim(),
                // Nguá»“n lÆ°u chuá»—i "True"/"False", khĂ´ng pháº£i "1"/"0".
                EnableSSL = (dto.EnableSSL ?? false) ? "True" : "False",
            };
            db.EmailServerConfigs.Add(r);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                r.IdConfig, r.DealerCode, message = "ÄĂ£ thĂªm má»›i thĂ nh cĂ´ng",
                dealerScopeFixed = true,
                dealerScopeNote = "Nguá»“n gá»i Email_Config_Create(\"\", â€¦) â€” bá» TRá»NG mĂ£ Ä‘áº¡i lĂ½, trong khi "
                    + "Email_Config_Get láº¡i Lá»ŒC theo mĂ£ Ä‘áº¡i lĂ½ (thĂªm 2012) â‡’ báº£n ghi vá»«a táº¡o khĂ´ng Ä‘á»c láº¡i Ä‘Æ°á»£c, "
                    + "báº¥m Táº¡o nhiá»u láº§n sinh ra báº£n ghi má»“ cĂ´i. MiniHTC ghi kĂ¨m dealerCode Ä‘á»ƒ Ä‘á»c-ghi cĂ¹ng pháº¡m vi.",
                portNotNumeric, timeOutNotNumeric,
                numericNote = (portNotNumeric || timeOutNotNumeric)
                    ? "Port hoáº·c TimeOut KHĂ”NG pháº£i sá»‘. Nguá»“n khĂ´ng kiá»ƒm nĂªn váº«n lÆ°u â€” giá»¯ 1:1, chá»‰ bĂ¡o cá»."
                    : null,
                enableSslNote = "LÆ°u chuá»—i \"True\"/\"False\" theo nguá»“n (khĂ´ng pháº£i \"1\"/\"0\"); nguá»“n Ä‘á»c láº¡i "
                    + "chá»‰ so == \"False\" â‡’ má»i giĂ¡ trá»‹ khĂ¡c Ä‘á»u hiá»ƒu lĂ  Báº¬T.",
                passwordPlainNote = "Nguá»“n lÆ°u máº­t kháº©u SMTP NGUYĂN VÄ‚N, khĂ´ng bÄƒm khĂ´ng mĂ£ hoĂ¡ â€” ghi láº¡i Ä‘á»ƒ "
                    + "bĂªn nghiá»‡p vá»¥ quyáº¿t cĂ¡ch xá»­ lĂ½.",
            });
        }).RequireAuthorization();


        app.MapPut("/api/emailserverconfigs/{idConfig}", async (string idConfig, EmailServerConfigDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var r = await db.EmailServerConfigs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.IdConfig == idConfig);
            if (r is null) return Results.NotFound(new { idConfig });
            // Nguá»“n dĂ¹ng CHUNG hĂ m ValidateInput cho cáº£ táº¡o láº«n sá»­a â‡’ nÄƒm Ă´ váº«n báº¯t buá»™c.
            if (string.IsNullOrWhiteSpace(dto.MailServerAddress) || string.IsNullOrWhiteSpace(dto.TimeOut)
                || string.IsNullOrWhiteSpace(dto.Port) || string.IsNullOrWhiteSpace(dto.MailServerPassword)
                || string.IsNullOrWhiteSpace(dto.MailServerUser))
                return Results.BadRequest(new { error = "Thiáº¿u má»™t trong nÄƒm trÆ°á»ng báº¯t buá»™c (Ä‘á»‹a chá»‰, TimeOut, Port, máº­t kháº©u, user)." });

            r.MailServerAddress = dto.MailServerAddress!.Trim();
            r.MailServerUser = dto.MailServerUser!.Trim();
            r.MailServerPassword = dto.MailServerPassword!.Trim();
            r.Port = dto.Port!.Trim(); r.TimeOut = dto.TimeOut!.Trim();
            r.EnableSSL = (dto.EnableSSL ?? false) ? "True" : "False";
            if (!string.IsNullOrWhiteSpace(dto.DealerCode)) r.DealerCode = dto.DealerCode!.Trim();
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                r.IdConfig, r.DealerCode,
                sharedValidateNote = "Nguá»“n dĂ¹ng CHUNG ValidateInput cho táº¡o vĂ  sá»­a (khĂ¡c lá»‡ #404 nÆ¡i hai thao "
                    + "tĂ¡c cĂ³ guard khĂ¡c nhau) â€” á»Ÿ mĂ n nĂ y hai bĂªn GIá»NG nhau, Ä‘Ă£ kiá»ƒm.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/emailconfigsendauto/vocab", (string? screen) =>
        {
            var key = string.IsNullOrWhiteSpace(screen) ? "config" : screen!.Trim().ToLowerInvariant();
            if (!emailTypeNamesByScreen.TryGetValue(key, out var map))
                return Results.BadRequest(new { error = "screen pháº£i lĂ  config | history.", screen = key });
            return Results.Ok(new
            {
                screen = key,
                typeEmail = map.Select(kv => new { code = kv.Key, name = kv.Value }),
                sendMode = emailSendModeNames.Select(kv => new { code = kv.Key, name = kv.Value }),
                isActive = new[] { new { code = "0", name = "KhĂ´ng kĂ­ch hoáº¡t" }, new { code = "1", name = "KĂ­ch hoáº¡t" } },
                note = "MĂ n history cĂ³ thĂªm mĂ£ 0 vá»›i nhĂ£n Rá»–NG (\"chÆ°a phĂ¢n loáº¡i\") vĂ  viáº¿t táº¯t mĂ£ 3 = \"ChĂºc má»«ng SN\".",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #437 DANH SĂCH Cáº¤U HĂŒNH Gá»¬I Tá»° Äá»˜NG â€” **Náº P thĂ¬ lá»c Ä‘áº¡i lĂ½, TĂŒM thĂ¬ khĂ´ng** =====
        // Nguá»“n: `Views/SendEmail/FrmAutoSendConfigList.cs` (396 dĂ²ng) â†’ `Email_ConfigSendAuto_Get`.
        // Hai lá»i gá»i trong **cĂ¹ng má»™t form**, khĂ¡c nhau Ä‘Ăºng **tham sá»‘ Ä‘áº§u tiĂªn**:
        //   Â· LĂºc Náº P lÆ°á»›i:  `db.Email_ConfigSendAuto_Get(**SystemGlobal.strDealerCode**, "", "", "", â€¦)`
        //   Â· LĂºc báº¥m TĂŒM:   `db.Email_ConfigSendAuto_Get(**""**, "", "", "", <ngĂ y>, "", <cháº¿ Ä‘á»™ gá»­i>, â€¦)`
        // â‡’ Má»Ÿ mĂ n tháº¥y **Ä‘Ăºng cáº¥u hĂ¬nh cá»§a Ä‘áº¡i lĂ½ mĂ¬nh**; báº¥m TĂ¬m má»™t cĂ¡i lĂ  **tháº¥y cáº¥u hĂ¬nh cá»§a Má»ŒI Ä‘áº¡i lĂ½**.
        //   KhĂ´ng cĂ³ thĂ´ng bĂ¡o nĂ o; ngÆ°á»i dĂ¹ng tÆ°á»Ÿng bá»™ lá»c vá»«a ná»›i ngĂ y/cháº¿ Ä‘á»™, thá»±c ra nĂ³ **ná»›i cáº£ pháº¡m vi Ä‘áº¡i lĂ½**.
        //   ÄĂ¢y lĂ  rĂ² pháº¡m vi ngay **trong má»™t mĂ n**, khĂ¡c #433 (rĂ² giá»¯a Ä‘Æ°á»ng Äá»ŒC vĂ  Ä‘Æ°á»ng GHI).
        // đŸ“Œ MiniHTC **giá»¯ tham sá»‘ `dealer` cho má»i láº§n gá»i** vĂ  tráº£ cá» `dealerScopeLostOnSearchInSource` Ä‘á»ƒ
        //   ngÆ°á»i dĂ¹ng biáº¿t sá»‘ liá»‡u WinForm cĂ³ thá»ƒ rá»™ng hÆ¡n.
        //
        // â ï¸ HĂ m nháº­n **mÆ°á»i hai** tham sá»‘, form truyá»n **rá»—ng mÆ°á»i cĂ¡i**; báº£n gá»i cÅ© (báº£y tham sá»‘) cĂ²n náº±m
        //   ngay trĂªn dÆ°á»›i dáº¡ng comment â‡’ chá»¯ kĂ½ Ä‘Ă£ Ä‘á»•i Ă­t nháº¥t má»™t láº§n mĂ  nÆ¡i gá»i chá»‰ Ä‘á»™n thĂªm `""`.
        app.MapGet("/api/emailconfigsendauto", async (AppDbContext db, ITenantContext t,
            string? dealer, string? typeEmail, string? isActive, string? sendMode, DateTime? autoDate) =>
        {
            var qy = db.EmailConfigSendAutos.Where(x => x.OrgId == t.OrgId);
            // #437 hai bá»™ lá»c mĂ  mĂ n TĂŒM cá»§a nguá»“n cĂ³ nhÆ°ng báº£n port cÅ© thiáº¿u.
            if (!string.IsNullOrWhiteSpace(sendMode)) qy = qy.Where(x => x.SendMode == sendMode!.Trim());
            if (autoDate.HasValue) qy = qy.Where(x => x.ConfigDate != null && x.ConfigDate!.Value.Date == autoDate.Value.Date);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(typeEmail)) qy = qy.Where(x => x.TypeEmail == typeEmail);
            if (!string.IsNullOrWhiteSpace(isActive)) qy = qy.Where(x => x.IsActive == isActive);
            var rows = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var cfg = emailTypeNamesByScreen["config"];
            var items = rows.Select(x => new
            {
                x.Id, x.DealerCode, x.AutoTime, x.StartDate, x.EndDate, x.Description,
                x.SendMode,
                sendModeName = x.SendMode is not null && emailSendModeNames.TryGetValue(x.SendMode, out var sm) ? sm : null,
                x.IsActive, x.TypeEmail,
                // #437 cá» cáº£nh bĂ¡o rĂ² pháº¡m vi Ä‘áº¡i lĂ½ á»Ÿ mĂ n nguá»“n.
                dealerScopeLostOnSearchInSource = true,
                typeEmailName = x.TypeEmail is not null && cfg.TryGetValue(x.TypeEmail, out var te) ? te : null,
                x.ConfigDate, x.AutoDate, x.AutoDay, x.CreatedAt,   // #1291 Â§12
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/emailconfigsendauto", async (EmailConfigSendAutoDto dto, AppDbContext db, ITenantContext t) =>
        {
            var mode = (dto.SendMode ?? "").Trim();
            if (mode.Length > 0 && !emailSendModeNames.ContainsKey(mode))
                return Results.BadRequest(new { error = "SendMode pháº£i lĂ  1 (má»™t láº§n) | 2 (hĂ ng ngĂ y) | 3 (hĂ ng tuáº§n)." });
            var type = (dto.TypeEmail ?? "").Trim();
            if (type.Length > 0 && !emailTypeNamesByScreen["history"].ContainsKey(type))
                return Results.BadRequest(new { error = "TypeEmail pháº£i náº±m trong 0..7 (0 = chÆ°a phĂ¢n loáº¡i)." });

            var row = new EmailConfigSendAuto
            {
                OrgId = t.OrgId, DealerCode = dto.DealerCode?.Trim().ToUpperInvariant(),
                AutoTime = dto.AutoTime, StartDate = dto.StartDate, EndDate = dto.EndDate,
                Description = dto.Description, SendMode = mode.Length == 0 ? null : mode,
                IsActive = string.IsNullOrWhiteSpace(dto.IsActive) ? "1" : dto.IsActive!.Trim(),
                TypeEmail = type.Length == 0 ? null : type,
                ConfigDate = dto.ConfigDate ?? DateTime.Now,
                AutoDate = dto.AutoDate, AutoDay = dto.AutoDay,
            };
            db.EmailConfigSendAutos.Add(row); await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SendMode, row.TypeEmail, row.IsActive });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #590 XOĂ Cáº¤U HĂŒNH Gá»¬I Tá»° Äá»˜NG (`Email_ConfigSendAuto_Delete`, `SendMail.cs:1603`) =====
        // KhĂ©p láº¡i bá»™ ba Create (`:1124`) / Update (`:1369`) / Delete (`:1603`) â€” vĂ  bá»™ ba nĂ y **khĂ´ng nháº¥t quĂ¡n**.
        //
        // âª **KIá»‚M TRA Ă‚M TĂNH (Ä‘iá»u tá»‘t, pháº£i ghi):** cĂ¢u xoĂ¡ dĂ¹ng **tham sá»‘ tháº­t** vĂ  **cĂ³** rĂ ng buá»™c Ä‘áº¡i lĂ½:
        //     `delete from Email_ConfigSendAuto where (1=1) and **DealerCode=@DealerCode** and ConfigAutoID = @ConfigAutoID`
        //     `_dbMain.ExecQuery(strSqlDelete, "@ConfigAutoID", strConfigAutoID, "@DealerCode", strDealerCode);`
        //   â‡’ **Chá»‰ Delete cĂ³ rĂ ng buá»™c Ä‘áº¡i lĂ½**; Update (#589) thĂ¬ **khĂ´ng** â€” cĂ¹ng cá»¥m ba hĂ m, cĂ¹ng báº£ng, cĂ¹ng tĂ¡c
        //     giáº£, nhÆ°ng chá»‰ má»™t cá»­a khoĂ¡. KhĂ´ng thá»ƒ suy "cá»¥m nĂ y an toĂ n" tá»« má»™t hĂ m.
        // đŸ”´ **KHĂ”NG KIá»‚M Tá»’N Táº I, KHĂ”NG Äá»ŒC Sá» DĂ’NG áº¢NH HÆ¯á»NG**: khĂ´ng cĂ³ `#region // Check` (chá»‰ `myUtils_ValidateId`
        //   kiá»ƒm Tid), vĂ  sau `ExecQuery` khĂ´ng ai há»i Ä‘Ă£ xoĂ¡ Ä‘Æ°á»£c máº¥y dĂ²ng â‡’ **xoĂ¡ 0 dĂ²ng váº«n tráº£ vá» thĂ nh cĂ´ng**
        //   (Ä‘Ăºng khuĂ´n #571). Sai mĂ£ Ä‘áº¡i lĂ½ â‡’ ngÆ°á»i dĂ¹ng tháº¥y "Ä‘Ă£ xoĂ¡" mĂ  báº£n ghi **váº«n cĂ²n**.
        // đŸ”´ **XOĂ Cá»¨NG, TRONG KHI Cá»¤M ÄĂƒ CĂ“ `Email_ConfigSendAuto_Cancel` RIĂNG** (huá»· = **táº¯t cá»**, khĂ´ng xoĂ¡).
        //   â‡’ Hai Ä‘Æ°á»ng "bá»" khĂ¡c ngá»¯ nghÄ©a trong cĂ¹ng má»™t cá»¥m â€” **máº«u láº·p láº§n thá»© hai** sau cáº·p
        //     `Blt_Bullentin_Delete` (cá»©ng) / `Blt_BulletinUpdate_Delete` (má»m) á»Ÿ #578/#579.
        //
        // đŸ“Œ Äá»c trá»n nhĂ¡nh Create cĂ²n ra thĂªm **hai** Ä‘iá»u:
        // đŸ”´ **CREATE TRáº¢ Vá»€ Báº¢N GHI TRA Báº°NG `@@IDENTITY`**:
        //     `_dbMain.SaveData("Email_ConfigSendAuto", dt_Email_ConfigSendAuto);`
        //     `declare @ID int  select @ID = **@@Identity**  select cf.* â€¦ where cf.ConfigAutoID = @ID`
        //   âª Biáº¿n `@ID` Ä‘Æ°á»£c **khai bĂ¡o trong chĂ­nh cĂ¢u SQL** nĂªn **khĂ´ng** thiáº¿u tham sá»‘ (Ä‘á»c thoĂ¡ng dá»… tÆ°á»Ÿng lĂ 
        //     lá»—i "Must declare the scalar variable" â€” Ä‘á»c tiáº¿p má»›i tháº¥y dĂ²ng `declare`).
        //   đŸ”´ NhÆ°ng `@@IDENTITY` **khĂ´ng giá»›i háº¡n pháº¡m vi**: náº¿u báº£ng cĂ³ **trigger** ghi sang báº£ng khĂ¡c thĂ¬ nĂ³ tráº£
        //     khoĂ¡ **cá»§a báº£ng kia** â‡’ Create tráº£ vá» client **má»™t báº£n ghi khĂ¡c** vá»›i cĂ¡i vá»«a táº¡o. ÄĂºng ra dĂ¹ng
        //     `SCOPE_IDENTITY()` â€” láº·p láº¡i y há»‡t #570/#575/#577.
        // đŸ”´ **`case TypeEmail` THIáº¾U MĂƒ `0` VĂ€ KHĂ”NG CĂ“ `else`**: chá»‰ liá»‡t kĂª `'1'`â€¦`'7'` â‡’ cáº¥u hĂ¬nh mang mĂ£ `0`
        //   (*"chÆ°a phĂ¢n loáº¡i"*, xem #290) tráº£ vá» nhĂ£n **NULL** â€” Ă´ trá»‘ng trĂªn mĂ n, khĂ´ng pháº£i chá»¯ "KhĂ¡c".
        app.MapPost("/api/emailconfigsendauto/{id:long}/delete", async (long id, AppDbContext db, ITenantContext t,
            string? dealerCode) =>
        {
            // Nguá»“n rĂ ng buá»™c Cáº¢ dealerCode láº«n id â‡’ port báº¯t buá»™c truyá»n dealerCode Ä‘á»ƒ 1:1 vá»›i cĂ¢u xoĂ¡.
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new
                {
                    error = "dealerCode bat buoc â€” cau xoa cua nguon co and DealerCode=@DealerCode.",
                });
            var dc = dealerCode!.Trim().ToUpperInvariant();

            var row = await db.EmailConfigSendAutos
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id && x.DealerCode == dc);

            // Nguá»“n KHĂ”NG kiá»ƒm tá»“n táº¡i vĂ  KHĂ”NG Ä‘á»c sá»‘ dĂ²ng áº£nh hÆ°á»Ÿng â‡’ xoĂ¡ 0 dĂ²ng váº«n "thĂ nh cĂ´ng".
            if (row is null)
                return Results.NotFound(new
                {
                    id, dealerCode = dc,
                    sourceWouldReportSuccessWithZeroRows = "khong co #region Check, khong doc so dong anh huong sau ExecQuery",
                });

            db.EmailConfigSendAutos.Remove(row);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = id, dealerCode = dc,
                deleteHasDealerScopeButUpdateDoesNot = "chi Delete co and DealerCode=@DealerCode; Update (#589) thi khong â€” cung cum ba ham ma chi mot cua khoa",
                parametersProperlyBoundHere = "@ConfigAutoID va @DealerCode deu la tham so that, khong bake",
                sourceDoesNotCheckAffectedRows = true,
                hardDeleteWhileCancelExists = "cum da co Email_ConfigSendAuto_Cancel (tat co) â€” hai duong bo khac ngu nghia, mau lap lan hai sau #578/#579",
                createReturnsRowFoundByAtAtIdentity = "declare @ID int; select @ID = @@Identity; select cf.* where cf.ConfigAutoID = @ID â€” @@IDENTITY khong gioi han pham vi nen trigger o bang khac se tra khoa SAI",
                atAtIdentityNotAScopedIdentity = "nen dung SCOPE_IDENTITY(); lap lai #570/#575/#577",
                typeEmailCaseMissesZeroAndElse = "case TypeEmail chi co 1..7, khong co nhanh 0 va khong co else => ma 0 (chua phan loai) tra nhan NULL",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #589 Sá»¬A Cáº¤U HĂŒNH Gá»¬I Tá»° Äá»˜NG (`Email_ConfigSendAuto_Update`, `SendMail.cs:1369`) =====
        // Äá»‘i chiáº¿u cáº·p create/update (luáº­t #404) vá»›i `Email_ConfigSendAuto_Create` (`:1124`). Hai hĂ m dĂ¹ng **chung
        //   má»™t danh sĂ¡ch 11 trÆ°á»ng**, vĂ  DIFF cho ra **ba** khĂ¡c biá»‡t â€” cáº£ ba Ä‘á»u lĂ  lá»—i.
        //
        // đŸ”´đŸ”´ **NGÆ¯á»¢C CHIá»€U Má»ŒI CA TRÆ¯á»C: Láº¦N NĂ€Y NHĂNH Sá»¬A Má»I LĂ€ NHĂNH THIáº¾U GUARD Rá»–NG.**
        //   Â· Create: `if (string.IsNullOrEmpty(strStartDate)) row["StartDate"] = **DBNull.Value**; else row["StartDate"] = strStartDate;`
        //     (tÆ°Æ¡ng tá»± cho `EndDate`) â€” cĂ³ nhĂ¡nh `else` Ä‘Ă ng hoĂ ng.
        //   Â· Update: `row["StartDate"] = strStartDate;` Â· `row["EndDate"] = strEndDate;` â€” **gĂ¡n tháº³ng, khĂ´ng guard**.
        //   â‡’ Sá»­a cáº¥u hĂ¬nh mĂ  bá» trá»‘ng ngĂ y â‡’ **chuá»—i rá»—ng Ä‘i vĂ o cá»™t `datetime`**: hoáº·c nĂ©m lá»—i kiá»ƒu, hoáº·c rÆ¡i vá»
        //     `1900-01-01` tuá»³ provider â€” chá»© **khĂ´ng** thĂ nh NULL nhÆ° khi táº¡o má»›i.
        //   đŸ“Œ á» #570/#573/#575 thĂ¬ nhĂ¡nh Sá»¬A lĂ  bĂªn xoĂ¡ tráº¯ng cĂ²n nhĂ¡nh Táº O bá» qua; á»Ÿ Ä‘Ă¢y **Ä‘áº£o ngÆ°á»£c**. KhĂ´ng cĂ³
        //     quy Æ°á»›c chung nĂ o cáº£ â€” **pháº£i Ä‘á»c tá»«ng cáº·p**, khĂ´ng suy tá»« cáº·p Ä‘Ă£ Ä‘á»c.
        // đŸ”´ **UPDATE KHĂ”NG KIá»‚M `Rows.Count` TRÆ¯á»C KHI Äá»ŒC `Rows[0]`**:
        //     `GetTableContents(_dbMain, "Email_ConfigSendAuto", "top 1 *", "", "ConfigAutoID", "=", strConfigAutoID)`
        //     rá»“i **ngay** `Rows[0]["DealerCode"] = â€¦` â‡’ id khĂ´ng tá»“n táº¡i lĂ  **`IndexOutOfRangeException` thĂ´**.
        //   â‡’ **CĂ¹ng lá»—i, cĂ¹ng file** vá»›i `EmailSendEmailUpdateStatus` (#588) â‡’ Ä‘Ă¢y lĂ  **khuĂ´n cá»§a cáº£ `SendMail.cs`**,
        //     khĂ´ng pháº£i sÆ¡ suáº¥t láº». (Äá»‘i chiáº¿u: `CheckExistPayment` bĂªn `Debit.cs` **cĂ³** kiá»ƒm.)
        // đŸ”´ **`#region // Check:` Cá»¦A CREATE HOĂ€N TOĂ€N Rá»–NG** (trĂ­ch theo #403) â€” vĂ  **UPDATE thĂ¬ khĂ´ng cĂ³ khá»‘i Ä‘Ă³**.
        //   â‡’ `DealerCode` vĂ  `AutoTime` Ä‘Æ°á»£c gĂ¡n **vĂ´ Ä‘iá»u kiá»‡n á»Ÿ cáº£ hai nhĂ¡nh**: cáº¥u hĂ¬nh cĂ³ thá»ƒ lÆ°u vá»›i **giá» cháº¡y
        //     rá»—ng**, vĂ  job háº¹n giá» sáº½ **khĂ´ng bao giá» khá»›p** â€” im láº·ng, khĂ´ng lá»—i.
        // đŸ”´ **UPDATE KHĂ”NG RĂ€NG BUá»˜C Äáº I LĂ**: cĂ¢u tra chá»‰ cĂ³ `"ConfigAutoID", "=", â€¦` â‡’ Ä‘áº¡i lĂ½ A sá»­a Ä‘Æ°á»£c cáº¥u hĂ¬nh
        //   gá»­i thÆ° cá»§a Ä‘áº¡i lĂ½ B (láº·p láº¡i #588 â€” cĂ¹ng file, cĂ¹ng kiá»ƒu).
        // â ï¸ **HAI CÆ  CHáº¾ GHI TRONG Má»˜T Cáº¶P**: Create dĂ¹ng `GetSchema` + `Rows.Add(NewRow())` + `SaveData(table, dt)`
        //   **khĂ´ng** truyá»n danh sĂ¡ch cá»™t â‡’ ghi **má»i** cá»™t; Update truyá»n `alEffectiveColumn` (11 cá»™t). CĂ¹ng báº£ng,
        //   hai há»£p Ä‘á»“ng ghi khĂ¡c nhau (Ä‘Ă£ gáº·p á»Ÿ #575 vá»›i `Ser_CusDebit`).
        // â ï¸ `"top 1 *"` + `orderBy` rá»—ng â€” **láº§n thá»© ba** gáº·p khuĂ´n nĂ y (#571, #588); tra theo khoĂ¡ nĂªn vĂ´ háº¡i.
        app.MapPost("/api/emailconfigsendauto/{id:long}/update", async (long id, EmailConfigSendAutoDto dto,
            AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var qy = db.EmailConfigSendAutos.Where(x => x.OrgId == t.OrgId && x.Id == id);
            // GUARD nguá»“n KHĂ”NG cĂ³: rĂ ng buá»™c Ä‘áº¡i lĂ½.
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var row = await qy.FirstOrDefaultAsync();
            // GUARD nguá»“n KHĂ”NG cĂ³: kiá»ƒm tá»“n táº¡i (nguá»“n Ä‘á»c tháº³ng Rows[0]).
            if (row is null)
                return Results.NotFound(new
                {
                    id,
                    sourceWouldThrowIndexOutOfRange = "GetTableContents roi doc thang Rows[0], khong kiem Rows.Count â€” giong #588 cung file",
                });

            var mode = (dto.SendMode ?? "").Trim();
            if (mode.Length > 0 && !emailSendModeNames.ContainsKey(mode))
                return Results.BadRequest(new { error = "SendMode pháº£i lĂ  1 (má»™t láº§n) | 2 (hĂ ng ngĂ y) | 3 (hĂ ng tuáº§n)." });
            var type = (dto.TypeEmail ?? "").Trim();
            if (type.Length > 0 && !emailTypeNamesByScreen["history"].ContainsKey(type))
                return Results.BadRequest(new { error = "TypeEmail pháº£i náº±m trong 0..7 (0 = chÆ°a phĂ¢n loáº¡i)." });
            // GUARD nguá»“n KHĂ”NG cĂ³: giá» cháº¡y rá»—ng â‡’ job khĂ´ng bao giá» khá»›p.
            if (string.IsNullOrWhiteSpace(dto.AutoTime))
                return Results.BadRequest(new
                {
                    error = "AutoTime bat buoc â€” nguon gan vo dieu kien nen luu duoc gio chay RONG va job khong bao gio khop.",
                    sourceAssignsAutoTimeUnconditionally = true,
                });

            row.DealerCode = dto.DealerCode?.Trim().ToUpperInvariant() ?? row.DealerCode;
            row.AutoTime = dto.AutoTime;
            // ÄĂNG NGUá»’N á» CHá»– CĂ“ NGHÄ¨A, KHĂC á» CHá»– Há»NG: nguá»“n gĂ¡n tháº³ng chuá»—i rá»—ng vĂ o cá»™t datetime.
            row.StartDate = dto.StartDate;
            row.EndDate = dto.EndDate;
            row.Description = string.IsNullOrWhiteSpace(dto.Description) ? null : dto.Description;
            row.SendMode = mode.Length == 0 ? null : mode;
            row.IsActive = string.IsNullOrWhiteSpace(dto.IsActive) ? null : dto.IsActive!.Trim();
            row.TypeEmail = type.Length == 0 ? null : type;
            row.ConfigDate = dto.ConfigDate;
            row.AutoDate = dto.AutoDate;
            row.AutoDay = dto.AutoDay;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.DealerCode, row.AutoTime, row.StartDate, row.EndDate,
                row.SendMode, row.TypeEmail, row.IsActive, row.ConfigDate, row.AutoDate, row.AutoDay,
                emptyDateHandlingInvertedVsCreate = "Create co else DBNull cho StartDate/EndDate; Update gan THANG => chuoi rong vao cot datetime",
                noConventionAcrossPairs = "o #570/#573/#575 nhanh SUA la ben xoa trang; o day nguoc lai â€” phai doc tung cap",
                guardsAddedByPort = new[] { "kiem ton tai", "rang buoc DealerCode", "AutoTime khac rong" },
                sourceUpdateHasNoCheckRegion = "Create co #region Check nhung RONG; Update khong co khoi do",
                sourceNoDealerScopeOnUpdate = "cau tra chi co ConfigAutoID = ... nen dai ly A sua duoc cau hinh cua dai ly B",
                twoWriteContractsInOnePair = "Create: GetSchema + SaveData KHONG truyen danh sach cot (ghi moi cot); Update: truyen alEffectiveColumn 11 cot",
                topOneWithoutOrderByThirdTime = "khuon TOP-khong-ORDER-BY lan thu ba (#571, #588)",
            });
        }).RequireAuthorization();


        // Nguá»“n cĂ³ `Email_ConfigSendAuto_Cancel` RIĂNG, tĂ¡ch khá»i `_Delete` â‡’ huá»· = **táº¯t cá»**, khĂ´ng xoĂ¡ báº£n ghi.
        app.MapPost("/api/emailconfigsendauto/{id:long}/cancel", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.EmailConfigSendAutos.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.IsActive = "0";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.IsActive, note = "Nguá»“n tĂ¡ch Cancel khá»i Delete â‡’ huá»· lĂ  Táº®T Cá»œ, khĂ´ng xoĂ¡." });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #608 `Ser_OrderPart_UpdateStatus` (`PartOrder.cs:3061`) â€” **CHá»ˆ GHI Má»˜T DB TRONG KHI Táº O GHI BA** =====
        // ToĂ n bá»™ pháº§n lĂ m viá»‡c **Ä‘Ăºng bá»‘n dĂ²ng**:
        //     `DataTable dt_Ser_OrderPart = GetTableContents(**_dbMain**, "Ser_Part_Order", "top 1 *", "", "OrderPartID", "=", strOrderPartID);`
        //     `dt_Ser_OrderPart.Rows[**0**]["Status"] = strStatus; alEffectiveColumn.Add("Status");`
        //     `**_dbMain**.SaveData("Ser_Part_Order", dt_Ser_OrderPart, alEffectiveColumn.ToArray());`
        //
        // đŸ”´đŸ”´ **GHI Má»˜T DB, TRONG KHI CĂ™NG Báº¢NG ÄĂ“ CĂC HĂ€M KHĂC GHI BA**: `Ser_Part_OrderCreate` / `_Update`
        //   (#605) má»Ÿ giao dá»‹ch vĂ  ghi **`_dbMain` + `_dbWH` + `_dbDealer`**; `SerPartOrderDelete` (#606) cÅ©ng xoĂ¡
        //   ba nÆ¡i. RiĂªng hĂ m Ä‘á»•i **tráº¡ng thĂ¡i** chá»‰ Ä‘á»¥ng `_dbMain` (vĂ  `bNeedTransaction` cÅ©ng chá»‰ má»Ÿ Main).
        //   â‡’ ÄÆ¡n Ä‘Æ°á»£c duyá»‡t/huá»· á»Ÿ trung tĂ¢m, **kho vĂ  Ä‘áº¡i lĂ½ váº«n tháº¥y tráº¡ng thĂ¡i cÅ©** â€” khĂ´ng lá»—i, khĂ´ng log.
        //   â‡’ **Biáº¿n thá»ƒ thá»© TÆ¯** cá»§a há» "nhiá»u DB, má»™t thao tĂ¡c": #571 (xoĂ¡ **quĂªn** dealer) Â· #573 (ghi dealer
        //     **ngoĂ i** giao dá»‹ch) Â· #598 (**xoĂ¡ má»™t bĂªn, chĂ¨n hai bĂªn**) Â· **#608 (ghi má»™t DB trong khi táº¡o ghi ba)**.
        //     Ba cĂ¡i trÆ°á»›c lĂ  **gĂµ nháº§m/sĂ³t**; cĂ¡i nĂ y lĂ  **thiáº¿u háº³n hai lá»i gá»i** â€” náº·ng hÆ¡n vĂ¬ tráº¡ng thĂ¡i lĂ  thá»©
        //     má»i mĂ n tra cá»©u Ä‘á»u lá»c theo.
        // đŸ”´ **KHĂ”NG KIá»‚M `Rows.Count` TRÆ¯á»C `Rows[0]`** â‡’ `OrderPartID` sai lĂ  **`IndexOutOfRangeException` thĂ´**.
        //   TrÆ°á»›c nay máº«u nĂ y Ä‘áº¿m Ä‘Æ°á»£c **bá»‘n** láº§n trong `SendMail.cs` (#588/#589/#592/#593) nĂªn tĂ´i ghi lĂ  *"khuĂ´n
        //   cá»§a cáº£ file Ä‘Ă³"*. Nay gáº·p láº¡i á»Ÿ **`PartOrder.cs`** â‡’ **má»Ÿ rá»™ng káº¿t luáº­n**: Ä‘Ă¢y lĂ  **khuĂ´n toĂ n há»‡**,
        //   khĂ´ng riĂªng má»™t file. (Äá»‘i chá»©ng váº«n Ä‘á»©ng: `CheckExistPayment` bĂªn `Debit.cs` **cĂ³** kiá»ƒm.)
        // đŸ”´ **KHĂ”NG KIá»‚M GIĂ TRá» `strStatus`** â‡’ ghi **báº¥t ká»³ chuá»—i nĂ o** vĂ o cá»™t tráº¡ng thĂ¡i â‡’ Ä‘Æ¡n rÆ¡i khá»i má»i bá»™
        //   lá»c tráº¡ng thĂ¡i cá»§a mĂ n tra cá»©u (`Ser_Part_OrderGet` lá»c `si.IsActive` vĂ  `Status`). Láº·p láº¡i #588 â€”
        //   vĂ  lĂ  **máº¯t xĂ­ch thá»© SĂU** cá»§a chuá»—i "cá»™t phĂ¢n loáº¡i bá»‹ ghi bá»«a/NULL" (#575 Â· #579 Â· #588 Â· #591 Â· #593).
        // đŸ”´ **KHĂ”NG RĂ€NG BUá»˜C Äáº I LĂ**: tra chá»‰ theo `OrderPartID` â‡’ Ä‘áº¡i lĂ½ A Ä‘á»•i tráº¡ng thĂ¡i Ä‘Æ¡n cá»§a Ä‘áº¡i lĂ½ B.
        // â ï¸ **ChĂº thĂ­ch sai tĂªn báº£ng**: khá»‘i mang nhĂ£n `#region // **Ser_RO**:` nhÆ°ng báº£ng thao tĂ¡c lĂ 
        //   `Ser_Part_Order` â€” thĂªm má»™t dáº¥u váº¿t chĂ©p khá»‘i (cĂ¹ng há» #602 mĂ£ lá»—i láº¡c cá»¥m, #607 chĂº thĂ­ch Ä‘Ăºng/mĂ£ sai).
        // â ï¸ `"top 1 *"` + `orderBy` rá»—ng â€” khuĂ´n `TOP` khĂ´ng `ORDER BY` (#571/#588/#589), á»Ÿ Ä‘Ă¢y tra theo khoĂ¡ nĂªn vĂ´ háº¡i.
        app.MapPost("/api/supplierpartorders/{orderNo}/status", async (string orderNo, AppDbContext db,
            ITenantContext t, string? status, string? dealerCode) =>
        {
            var no = orderNo.Trim().ToUpperInvariant();
            var st = (status ?? "").Trim();

            // GUARD nguá»“n KHĂ”NG cĂ³: tráº¡ng thĂ¡i rá»—ng/láº¡.
            if (st.Length == 0)
                return Results.BadRequest(new
                {
                    error = "status bat buoc â€” nguon ghi thang bat ky chuoi nao vao cot trang thai.",
                    sourceHasNoStatusValidation = true,
                });
            if (!supplierPartOrderStatusNames.ContainsKey(st))
                return Results.BadRequest(new
                {
                    error = $"status khong hop le: {st}",
                    allowed = supplierPartOrderStatusNames.Keys,
                    sixthLinkOfSameChain = "#575 DebitType, #579 IsActive, #588 trang thai email, #591 luc NAP, #593 luc SUA, #608 trang thai don hang",
                });

            var qy = db.SupplierPartOrders.Where(x => x.OrgId == t.OrgId && x.OrderNo == no);
            // GUARD nguá»“n KHĂ”NG cĂ³: rĂ ng buá»™c Ä‘áº¡i lĂ½.
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var h = await qy.FirstOrDefaultAsync();
            // GUARD nguá»“n KHĂ”NG cĂ³: kiá»ƒm tá»“n táº¡i (nguá»“n Ä‘á»c tháº³ng Rows[0]).
            if (h is null)
                return Results.NotFound(new
                {
                    orderNo = no,
                    sourceWouldThrowIndexOutOfRange = "GetTableContents roi doc thang Rows[0], khong kiem Rows.Count",
                });

            var old = h.Status;
            h.Status = st;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                h.OrderNo, oldStatus = old, newStatus = h.Status,
                statusName = supplierPartOrderStatusNames.TryGetValue(st, out var nm) ? nm : null,
                sourceWritesMainOnly = "chi _dbMain.SaveData; Create/Update (#605) ghi ca _dbMain + _dbWH + _dbDealer, Delete (#606) xoa ba noi",
                fourthVariantOfMultiDbBug = "#571 quen dealer, #573 ngoai giao dich, #598 xoa mot ben chen hai ben, #608 ghi mot DB trong khi tao ghi ba",
                consequence = "don duoc duyet/huy o trung tam nhung kho va dai ly VAN thay trang thai cu â€” khong loi khong log",
                rowsZeroWithoutCountCheck = "mau nay tung dem duoc BON lan trong SendMail.cs (#588/#589/#592/#593); nay gap o PartOrder.cs => KHUON TOAN HE, khong rieng mot file",
                noDealerScopeInSource = "tra chi theo OrderPartID => dai ly A doi trang thai don cua dai ly B",
                regionCommentNamesWrongTable = "khoi mang nhan #region // Ser_RO: nhung bang thao tac la Ser_Part_Order",
                guardsAddedByPort = new[] { "status khac rong va thuoc bang ma", "rang buoc DealerCode", "kiem ton tai" },
            });
        }).RequireAuthorization();


        app.MapGet("/api/supplierpartorders/statuses", () => Results.Ok(new
        {
            statuses = supplierPartOrderStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            // ===== #611 =====
            deliveryStatuses = supplierPartOrderDeliveryStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            liveVariantDroppedDeliveryStatusColumn = "ban _old (:1608) CO case tinh tu SumDeliveryQuantity; ban LIVE Ser_Part_OrderGet (:1886) BO han",
            allGatewaysCallLiveVariant = "WSCarSv.asmx.cs:23630 va TERP.WSCarSv/App_Code/WSCarSv.cs:32021 deu goi ban LIVE => _old CHET",
            threeFindingsCombine = "bo cot tinh-ra (#611) + Status ghi duoc bat ky chuoi (#608) + Status chi ghi mot DB (#608) => KHONG con cach nao phat hien lech",
            portKeepsBothForReconciliation = "MiniHTC tra ca status (cot) lan deliveryStatus (tinh lai) â€” nay la duong DUY NHAT de doi soat",
            sysUserJoinMovedToCrossDb = "ban _old: INNER JOIN Sys_user; ban LIVE: INNER JOIN [CommonCenter].[dbo].Sys_user â€” van INNER nen don co UserCreate khong ton tai o trung tam se MAT khoi danh sach (#410, cung kieu chuyen nhu #581)",
            liveVariantDroppedMylockHint = "FROM Ser_Part_Order si (khong con --//[mylock]) trong khi ban _old co => lech chuan nha, cong cu quet theo dau nay se bo sot bang",
            note = "Bá»™ mĂ£ TRá»˜N sá»‘ + chá»¯ trong cĂ¹ng má»™t cá»™t (chá»‰ CONF lĂ  mĂ£ chá»¯). MĂ£ ngoĂ i bá»‘n giĂ¡ trá»‹ â‡’ nhĂ£n NULL (nguá»“n khĂ´ng cĂ³ ELSE).",
        })).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #617 BIĂN Báº¢N Lá»†NH Sá»¬A CHá»®A (`SerROReport_WH20220926`, `BizCarSv.WH.cs:1190`) =====
        // DIFF vá»›i báº£n tráº§n `SerROReport_WH` (`:975`) â€” **cá»±c gá»n, chá»‰ Má»˜T khĂ¡c biá»‡t tháº­t**: báº£n má»›i thĂªm cá»™t
        //   `, rp.**FlagAccessory**` vĂ o báº£ng thá»© 6 (`Ser_ROPartItems`). TRACE WS: `WSCarSv.asmx.cs:32738` gá»i
        //   `SerROReport_WH**20220926**` (lÆ°u Ă½: háº­u tá»‘ **khĂ´ng** cĂ³ dáº¥u `_`), hai file WS cÅ© gá»i báº£n tráº§n â‡’ báº£n tráº§n **cháº¿t**.
        // Káº¿t quáº£ gá»“m **7 báº£ng**: `#tbl_ser_ro` (táº¡m) Â· Sys_User Â· Ser_RO Â· Ser_Customer Â· Ser_Car Â· Mst_ReportHeader Â·
        //   Ser_ROPartItems (+ dá»‹ch vá»¥).
        //
        // đŸ”´đŸ”´ **Cá»˜T THĂ€NH TIá»€N LĂ€ CHUá»–I Rá»–NG Cá»¨NG**: báº£ng phá»¥ tĂ¹ng chá»n
        //     `, rp.Quantity, rp.Price, rp.Factor, **'' Amount**, (Isnull(rp.VAT,0)) VAT, rp.Note`
        //   â‡’ Cá»™t `Amount` (**thĂ nh tiá»n**) **khĂ´ng Ä‘Æ°á»£c tĂ­nh**, luĂ´n lĂ  **chuá»—i rá»—ng**. BiĂªn báº£n in ra cĂ³ sá»‘ lÆ°á»£ng,
        //     Ä‘Æ¡n giĂ¡, há»‡ sá»‘, VAT â€” nhÆ°ng **Ă´ thĂ nh tiá»n trá»‘ng**, vĂ  chá»— gá»i pháº£i tá»± nhĂ¢n láº¡i.
        //   â ï¸ ÄĂ¢y lĂ  **chá»©ng tá»« in** (há» #567/#582): Ă´ trá»‘ng trĂªn giáº¥y lĂ  lá»—i nghiá»‡p vá»¥, khĂ´ng chá»‰ lá»‡ch sá»‘.
        //   đŸ“Œ Port **tĂ­nh tháº­t** `quantity Ă— price Ă— factor Ă— (1 + vat/100)` vĂ  nĂªu cá».
        //
        // âª **HAI KIá»‚M TRA Ă‚M TĂNH â€” SUĂT BĂO NHáº¦M, Äá»ŒC TIáº¾P Má»I RĂ•**:
        //   1) Cá» `zzzzClauseWhere_strROIDConditionList` sinh ra má»‡nh Ä‘á» dĂ¹ng alias **`r`**
        //      (`BuildClause("and", "**r**.ROID", â€¦)`) vĂ  Ä‘Æ°á»£c chĂ¨n vĂ o **cáº£** cĂ¢u `sys_user`. Thoáº¡t nhĂ¬n tÆ°á»Ÿng
        //      *"multi-part identifier 'r.ROID' could not be bound"* vĂ¬ cĂ¢u Ä‘Ă³ `FROM sys_user **t**`. Äá»c tiáº¿p thĂ¬
        //      tháº¥y cĂ¢u Ä‘Ă³ **cĂ³** `left join #tbl_ser_ro **r** on t.Usercode = r.Creator` (kĂ¨m chĂº thĂ­ch `issue 962`)
        //      â‡’ alias `r` **tá»“n táº¡i** â‡’ **khĂ´ng lá»—i**. Láº¡i má»™t ca cá»§a luáº­t *"Ä‘á»c tá»›i khi THáº¤Y"* (nhÆ° #592/#590).
        //   2) Cá» `zzzzClauseWhere_strDealerCodeConditionList` dĂ¹ng alias **`t`** vĂ  Ä‘Æ°á»£c chĂ¨n vĂ o **hai** cĂ¢u khĂ¡c
        //      báº£ng: `sys_user **t**` vĂ  `Mst_ReportHeader **t**` â‡’ **cáº£ hai Ä‘á»u cĂ³** alias `t` â‡’ cháº¡y Ä‘Ăºng.
        //      â ï¸ NhÆ°ng Ä‘Ă¢y lĂ  **trĂ¹ng há»£p may máº¯n**: hai báº£ng khĂ¡c nhau **tĂ¬nh cá»** cĂ¹ng Ä‘áº·t alias má»™t chá»¯. ThĂªm má»™t
        //      cĂ¢u thá»© ba dĂ¹ng alias khĂ¡c lĂ  **vá»¡** â€” cĂ¹ng dáº¡ng rá»§i ro "má»™t má»‡nh Ä‘á» chĂ¨n vĂ o nhiá»u cĂ¢u" Ä‘Ă£ ghi á»Ÿ #574.
        // đŸ”´ `left join #tbl_ser_ro r` **kĂ¨m** `where â€¦ r.ROID â€¦` â‡’ **LEFT hoĂ¡ INNER** (luáº­t #414, cĂ¢u há»i thá»© ba).
        //   âª á» Ä‘Ă¢y **Ä‘Ăºng Ă½**: báº£ng Sys_User cá»§a biĂªn báº£n chá»‰ cáº§n **ngÆ°á»i táº¡o lá»‡nh**, khĂ´ng pháº£i danh má»¥c ngÆ°á»i dĂ¹ng
        //     (hai chĂº thĂ­ch `issue 962` cho tháº¥y lĂ  thay Ä‘á»•i cĂ³ chá»§ Ä‘Ă­ch). Ghi rĂµ Ä‘á»ƒ láº§n sau khĂ´ng bĂ¡o nháº§m lĂ  bug.
        // đŸ”´ `INNER JOIN #tbl_ser_ro` á»Ÿ báº£ng **Ser_Customer** vĂ  **Ser_Car** â‡’ lá»‡nh khĂ´ng khá»›p khĂ¡ch/xe **rÆ¡i khá»i**
        //   biĂªn báº£n (#410) â€” port Ä‘áº¿m.
        app.MapGet("/api/ro-reports/{roNo}", async (AppDbContext db, ITenantContext t, string? roNo) =>
        {
            var no = (roNo ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0) return Results.BadRequest(new { error = "roNo bat buoc." });
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { roNo = no });

            var cus = ro.CusID == null ? null
                : await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == ro.CusID);
            var car = ro.Vin == null ? null
                : await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.FrameNo == ro.Vin);
            var creator = ro.Creator == null ? null
                : await db.SysUsers.FirstOrDefaultAsync(u => u.OrgId == t.OrgId && u.UserCode == ro.Creator);

            var partRows = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id).AsNoTracking().ToListAsync();
            var parts = partRows.Select(p => new
            {
                p.PartCode, p.PartName, p.Unit,
                quantity = p.NeedQty, price = p.UnitPrice, factor = p.Factor, vat = p.Vat, p.Note,
                flagAccessory = p.FlagAccessory,                       // cá»™t báº£n LIVE THĂM
                // Nguá»“n tráº£ '' Amount (chuá»—i rá»—ng cá»©ng) â€” port TĂNH THáº¬T.
                amount = p.UnitPrice * p.NeedQty * p.Factor * (1m + p.Vat / 100m),
            }).ToList();

            var services = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .Select(x => new { x.SerCode, x.SerName, x.Price, x.Factor, x.Vat, x.Amount, x.ExpenseType }).ToListAsync();

            return Results.Ok(new
            {
                roNo = no, ro.Status, ro.CheckInDate, ro.DealerCode, ro.Creator,
                creatorName = creator?.UserName,
                customer = cus is null ? null : new { cus.CusCode, cus.CusName, cus.Address, cus.Mobile },
                vehicle = car is null ? null : new { car.PlateNo, car.FrameNo, car.EngineNo, car.ModelCode },
                parts, services,
                droppedByInnerJoinCustomer = cus is null,
                droppedByInnerJoinCar = car is null,
                amountIsEmptyStringInSource = "bang phu tung chon \"\" Amount â€” cot THANH TIEN khong duoc tinh, luon la chuoi rong; bien ban in ra co so luong/don gia/he so/VAT nhung O THANH TIEN TRONG",
                portComputesAmount = "quantity * price * factor * (1 + vat/100)",
                printedDocumentFamily = "ho #567/#582 â€” o trong tren giay la loi nghiep vu, khong chi lech so",
                liveVariantAddsFlagAccessory = "ban _WH20220926 chi khac ban tran DUNG MOT cot: rp.FlagAccessory (hau to KHONG co dau gach duoi)",
                negativeCheckAliasRBound = "co ROID dung alias r va duoc chen vao ca cau sys_user; cau do CO left join #tbl_ser_ro r on t.Usercode = r.Creator nen alias r TON TAI => khong loi (luat doc-toi-khi-thay)",
                negativeCheckAliasTLucky = "co DealerCode dung alias t va duoc chen vao HAI cau khac bang (sys_user t va Mst_ReportHeader t) â€” ca hai deu co alias t, nhung day la TRUNG HOP may man; them cau thu ba alias khac la VO (rui ro #574)",
                leftJoinTurnedInnerButIntended = "left join #tbl_ser_ro r + where r.ROID => hoa INNER; o day DUNG Y vi bang Sys_User cua bien ban chi can NGUOI TAO lenh (hai chu thich issue 962)",
                sevenResultTables = new[] { "#tbl_ser_ro", "Sys_User", "Ser_RO", "Ser_Customer", "Ser_Car", "Mst_ReportHeader", "Ser_ROPartItems" },
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #616 HOĂ ÄÆ N Lá»†NH Sá»¬A CHá»®A (`Ser_ROInvoice_Get_WH_New20220926`, `BizCarSv.WH.cs:2778`) =====
        // HĂ m cĂ³ **Bá»N** báº£n: tráº§n (`:1742`) Â· `_New20181105` (`:2085`) Â· `_New20200118` (`:2439`) Â·
        //   `_New20220926` (`:2778`). TRACE WS: `WSCarSv.asmx.cs:32579` gá»i báº£n **`_New20220926`**; hai file WS cÅ©
        //   gá»i `_New20200118` â‡’ ba báº£n kia **cháº¿t**. DIFF hai báº£n gáº§n nhau nháº¥t (`20200118` â†’ `20220926`):
        //
        // âª **HIáº¾M â€” Báº¢N Má»I Sá»¬A ÄĂNG Má»˜T BUG Cá»¦A Báº¢N CÅ¨** (pháº£i ghi, vĂ¬ gáº§n nhÆ° má»i lÆ°á»£t trÆ°á»›c báº£n má»›i Ä‘á»u lĂ m há»ng thĂªm):
        //   Báº£n cÅ© cĂ³ **ba** khá»‘i `case` cĂ¹ng khuĂ´n *"lá»‡nh sá»­a cĂ³ tĂªn khĂ¡ch riĂªng thĂ¬ láº¥y cá»§a lá»‡nh"*:
        //     `case when not ro.CusName is null then **ro.CusAddress** â€¦ end CusAddress`   â† **ÄĂNG**
        //     `case when not ro.CusName is null then **cus.Tel**       â€¦ end CusTel`       â† **SAI**
        //     `case when not ro.CusName is null then **cus.Mobile**    â€¦ end CusMobile`    â† **SAI**
        //   â‡’ Äiá»u kiá»‡n há»i *"lá»‡nh cĂ³ tĂªn khĂ¡ch riĂªng khĂ´ng"* nhÆ°ng hai khá»‘i sau láº¡i láº¥y sá»‘ Ä‘iá»‡n thoáº¡i **tá»« há»“ sÆ¡**
        //     **khĂ¡ch** chá»© khĂ´ng pháº£i **tá»« lá»‡nh** â‡’ hoĂ¡ Ä‘Æ¡n in **sá»‘ Ä‘iá»‡n thoáº¡i cá»§a há»“ sÆ¡**, dĂ¹ ngÆ°á»i nháº­n xe khai sá»‘
        //     khĂ¡c trĂªn lá»‡nh. Ba khá»‘i cáº¡nh nhau, **má»™t Ä‘Ăºng hai sai** â€” dáº¥u váº¿t chĂ©p khá»‘i rá»“i sá»­a thiáº¿u.
        //   â‡’ Báº£n `_New20220926` **thay cáº£ ba** báº±ng `isnull(ro.X, isnull(cus.X, cus.ContX))` â€” máº¡ch láº¡c vĂ  Ä‘Ăºng thá»©
        //     tá»± Æ°u tiĂªn. **Báº£n má»›i á»Ÿ Ä‘Ă¢y lĂ  báº£n sá»­a bug.**
        // đŸ”´ **Báº¢N Má»I THĂM Má»˜T LOáº T `isnull(ro.X, car.X)` CHO THĂ”NG TIN XE**: `ModelID` Â· `PlateNo` Â· `FrameNo` Â·
        //   `EngineNo` Â· `ColorCode` Â· `TradeMarkCode` Â· `BatteryNo` Â· `SerialNo` Â· `WarrantyRegistrationDate` Â·
        //   `WarrantyExpiresDate` Â· `WarrantyKM`. â‡’ TrÆ°á»›c Ä‘Ă³ hoĂ¡ Ä‘Æ¡n láº¥y thĂ´ng tin xe tá»« **má»™t nguá»“n duy nháº¥t**;
        //     nay Æ°u tiĂªn **báº£n chá»¥p trĂªn lá»‡nh**, thiáº¿u má»›i láº¥y **há»“ sÆ¡ xe**. ÄĂ¢y lĂ  **quy táº¯c nghiá»‡p vá»¥ tháº­t**:
        //     chá»©ng tá»« pháº£i in Ä‘Ăºng thá»© Ä‘Ă£ ghi lĂºc tiáº¿p nháº­n, ká»ƒ cáº£ khi há»“ sÆ¡ xe **Ä‘á»•i sau Ä‘Ă³**.
        // đŸ”´ **HAI Báº¢NG DANH Má»¤C ÄÆ¯á»¢C Ná»I HAI Láº¦N**: báº£n má»›i thĂªm `left join ser_mst_Model **mdl1**` vĂ 
        //   `left join ser_mst_TradeMark **tm1**` rá»“i láº¥y `isnull(tm1.TradeMarkName, tm.TradeMarkName)` â€”
        //   má»™t nhĂ¡nh ná»‘i theo mĂ£ **trĂªn lá»‡nh**, má»™t nhĂ¡nh theo mĂ£ **cá»§a xe**. Cáº§n thiáº¿t Ä‘á»ƒ khá»›p quy táº¯c trĂªn,
        //   nhÆ°ng lĂ m cĂ¢u truy váº¥n náº·ng thĂªm vĂ  **dá»… ná»Ÿ dĂ²ng** náº¿u danh má»¥c cĂ³ mĂ£ trĂ¹ng.
        // đŸ”´ **Báº¢N Má»I TRáº¢ THĂM Báº¢NG THá»¨ TÆ¯** `Ser_RO_MemberVoucher` (voucher há»™i viĂªn) vĂ  cá»™t
        //   `ro.PointConsumptionPrm` (Ä‘iá»ƒm tiĂªu dĂ¹ng) â‡’ **hĂ¬nh dáº¡ng káº¿t quáº£ Ä‘á»•i**: chá»— gá»i báº£n cÅ© Ä‘á»c `Tables[0..2]`,
        //   báº£n má»›i cĂ³ `Tables[3]`. Â§12 khĂ´ng báº¯t Ä‘Æ°á»£c loáº¡i thay Ä‘á»•i nĂ y.
        app.MapGet("/api/ro-invoices/{roNo}", async (AppDbContext db, ITenantContext t, string? roNo) =>
        {
            var no = (roNo ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0) return Results.BadRequest(new { error = "roNo bat buoc." });
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { roNo = no });

            var cus = ro.CusID == null ? null
                : await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == ro.CusID);
            var car = ro.Vin == null ? null
                : await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.FrameNo == ro.Vin);

            string? Pick(string? onOrder, string? onProfile, string? onContact = null)
                => !string.IsNullOrWhiteSpace(onOrder) ? onOrder
                 : !string.IsNullOrWhiteSpace(onProfile) ? onProfile : onContact;

            // Báº£n LIVE: isnull(ro.X, isnull(cus.X, cus.ContX)) â€” Æ°u tiĂªn Báº¢N CHá»¤P TRĂN Lá»†NH.
            var customer = new
            {
                cusCode = ro.CusID,
                cusName = Pick(ro.CusName, cus?.CusName, cus?.ContName),
                cusAddress = Pick(ro.CusAddress, cus?.Address),
                cusTel = Pick(ro.CusTel, cus?.Tel),
                cusMobile = Pick(ro.CusMobile, cus?.Mobile),
                idCardNo = Pick(ro.IDCardNo, cus?.IDCardNo),
            };

            // Báº£n LIVE: isnull(ro.X, car.X) cho 11 cá»™t thĂ´ng tin xe.
            var vehicle = new
            {
                plateNo = Pick(ro.LicensePlate, car?.PlateNo),
                frameNo = Pick(ro.Vin, car?.FrameNo),
                engineNo = car?.EngineNo,
                modelCode = car?.ModelCode,
                colorCode = car?.ColorCode,
                tradeMarkCode = car?.TradeMark,
                batteryNo = car?.BatteryNo,
                serialNo = car?.SerialNo,
                warrantyRegistrationDate = car?.WarrantyRegistrationDate,
                warrantyExpiresDate = car?.WarrantyExpiresDate,
                warrantyKM = car?.WarrantyKM,
            };

            var services = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .Select(x => new { x.SerCode, x.SerName, x.Price, x.Factor, x.Vat, x.Amount }).ToListAsync();
            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .Select(x => new { x.PartCode, x.PartName, x.NeedQty, x.UnitPrice, x.Vat, x.Amount }).ToListAsync();
            var memberVouchers = await db.RoVoucherUses.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .OrderBy(x => x.VoucherNo)
                .Select(x => new { x.MemberNo, x.VoucherNo, x.PointVCUse, x.AppliedAt })
                .ToListAsync();

            return Results.Ok(new
            {
                roNo = no, ro.Status, ro.CheckInDate, ro.ActualDeliveryDate, ro.DealerCode,
                pointConsumptionPrm = ro.PointConsumptionPrm,   // cá»™t báº£n LIVE THĂM
                customer, vehicle,
                services, parts,
                memberVouchers,                                  // báº£ng thá»© TÆ¯ cá»§a báº£n LIVE â€” Ser_RO_MemberVoucher (BizCarSv.Service.RO.cs:2512-2519)
                liveVariantIsNew20220926 = "WSCarSv.asmx.cs:32579 goi _New20220926; hai file WS cu goi _New20200118 => ba ban kia CHET",
                newVariantFixedOldBug = "ban cu co BA khoi case cung khuon: CusAddress lay ro.CusAddress (DUNG) nhung CusTel lay cus.Tel va CusMobile lay cus.Mobile (SAI) â€” dieu kien hoi ro.CusName con gia tri lay tu ho so khach; ban moi thay ca ba bang isnull(ro.X, isnull(cus.X, cus.ContX))",
                rareCaseNewerVariantIsTheFix = "gan nhu moi luot truoc ban moi lam hong them; day la lan ban moi SUA BUG",
                vehicleFieldsNowPreferOrderSnapshot = "isnull(ro.X, car.X) cho 11 cot: ModelID/PlateNo/FrameNo/EngineNo/ColorCode/TradeMarkCode/BatteryNo/SerialNo/WarrantyRegistrationDate/WarrantyExpiresDate/WarrantyKM",
                whyItMatters = "chung tu phai in dung thu da ghi luc tiep nhan, ke ca khi ho so xe DOI SAU DO",
                catalogJoinedTwice = "left join ser_mst_Model mdl1 va ser_mst_TradeMark tm1 (theo ma tren LENH) ben canh mdl/tm (theo ma cua XE); isnull(tm1.TradeMarkName, tm.TradeMarkName)",
                resultShapeChanged = "ban moi tra them Tables[3] = Ser_RO_MemberVoucher va cot ro.PointConsumptionPrm => cho goi ban cu chi doc Tables[0..2]; Â§12 khong bat duoc loai thay doi nay"
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #614 Báº¢N THá»¨ BA `Ser_Part_OrderGet_StatusList_WH` (`BizCarSv.WH.cs:29834`) â€” **HAI Cá»”NG, HAI Sá» ÄÆ N** =====
        // HĂ m nĂ y náº±m á»Ÿ **file khĂ¡c** (`BizCarSv.WH.cs`, khĂ´ng pháº£i `PartOrder.cs`) nĂªn grep theo file sáº½ trÆ°á»£t â€”
        //   pháº£i grep theo **tĂªn hĂ m** (bĂ i há»c #582: hĂ m náº±m nháº§m/khĂ¡c file).
        // TRACE WS: `WSCarSv.asmx.cs:**29274**` gá»i báº£n `_WH`; `:23686` gá»i báº£n Dealer (#613). **Cáº£ hai Ä‘á»u sá»‘ng.**
        //
        // đŸ”´đŸ”´ **Báº¢N `_WH` GIá»® SUBQUERY â€” KHĂ”NG NUá»T ÄÆ N; Báº¢N DEALER DĂ™NG `inner join` â€” NUá»T**:
        //     báº£n `_WH`  : `, (select sum(t.DeliveryQuantity) from Ser_Part_OrderDetail t with(nolock) where t.OrderPartID = si.OrderPartID) SumDeliveryQuantity`
        //     báº£n Dealer: **hai dĂ²ng Ä‘Ă³ bá»‹ comment**, thay báº±ng `inner join Ser_Part_OrderDetail f â€¦ group by â€¦`
        //   â‡’ CĂ¹ng má»™t mĂ n tra cá»©u Ä‘Æ¡n hĂ ng: **cá»•ng kho** tráº£ **cáº£** Ä‘Æ¡n chÆ°a cĂ³ dĂ²ng chi tiáº¿t, **cá»•ng Ä‘áº¡i lĂ½** thĂ¬
        //     **khĂ´ng**. NgÆ°á»i dĂ¹ng tháº¥y Ä‘Æ¡n á»Ÿ mĂ n nĂ y mĂ  **khĂ´ng tháº¥y** á»Ÿ mĂ n kia â€” vĂ  khĂ´ng cĂ³ thĂ´ng bĂ¡o nĂ o.
        //   â‡’ ÄĂ¢y lĂ  **láº§n thá»© ba** gáº·p "hai cá»•ng WS, hai luáº­t" trong cĂ¹ng cá»¥m: #604 (cáº¥p sá»‘: cĂ³/khĂ´ng lá»c ngĂ y) Â·
        //     #611/#613 (bá» cá»™t + bá» bá»™ lá»c `StatusText`) Â· **#614 (nuá»‘t/khĂ´ng nuá»‘t Ä‘Æ¡n)**. Cá»¥m `Ser_Part_Order`
        //     **khĂ´ng cĂ³ má»™t Ä‘á»‹nh nghÄ©a thá»‘ng nháº¥t** vá» "danh sĂ¡ch Ä‘Æ¡n hĂ ng".
        // đŸ”´ **`SELECT distinct` CHá»ˆ CĂ“ á» Báº¢N DEALER**: báº£n `_WH` lĂ  `SELECT` tráº§n. â‡’ Dáº¥u hiá»‡u báº£n Dealer **Ä‘Ă£ tá»«ng
        //   ná»Ÿ dĂ²ng** (vĂ¬ `inner join` sang báº£ng chi tiáº¿t) vĂ  Ä‘Æ°á»£c vĂ¡ báº±ng `distinct` â€” vĂ¡ **triá»‡u chá»©ng**, khĂ´ng vĂ¡
        //   **nguyĂªn nhĂ¢n**: `distinct` khá»­ trĂ¹ng láº·p nhÆ°ng **khĂ´ng** tráº£ láº¡i cĂ¡c Ä‘Æ¡n Ä‘Ă£ bá»‹ `inner join` loáº¡i.
        // đŸ”´ **Äá»ŒC DB KHĂC NHAU**: báº£n `_WH` Ä‘á»c `_dbWH`; báº£n Dealer Ä‘á»c `_dbDealer`; báº£n cháº¿t `_StatusList01` Ä‘á»c
        //   `_dbMain` â‡’ **ba báº£n, ba DB** cho cĂ¹ng má»™t cĂ¢u há»i (má»Ÿ rá»™ng há» #560/#581/#613).
        // đŸ“Œ MiniHTC má»™t DB â‡’ endpoint `/api/supplierpartorders` **giá»¯ Ä‘Æ¡n** (nhÆ° báº£n `_WH`) vĂ  tráº£
        //   `ordersWithoutLinesDroppedBySource` Ä‘á»ƒ tháº¥y báº£n Dealer sáº½ nuá»‘t bao nhiĂªu.
        //
        // ===== đŸ”´đŸ”´ #613 DIFF `Ser_Part_OrderGet_StatusList01` (`:2169`, CHáº¾T) vs `_StatusList` (`:2466`, LIVE) =====
        // TRACE WS: `WSCarSv.asmx.cs:23686` vĂ  `TERP.WSCarSv/App_Code/WSCarSv.cs:32112` Ä‘á»u gá»i báº£n **khĂ´ng háº­u tá»‘**
        //   â‡’ `_StatusList01` **cháº¿t**. (CĂ²n má»™t báº£n thá»© ba `_StatusList_**WH**` á»Ÿ `:29274` â€” vĂ o hĂ ng Ä‘á»£i.)
        //
        // đŸ”´đŸ”´ **Báº¢N CHáº¾T CĂ“ Bá»˜ Lá»ŒC THEO NHĂƒN TRáº NG THĂI, Báº¢N LIVE Bá» Háº²N**:
        //     `_StatusList01`: tham sá»‘ `strStatusTextList` â†’
        //         `BuildClauseConditionList("and", "fo.**StatusText**", strStatusTextList, "|")`
        //         (dĂ¹ng á»Ÿ **hai** chá»— trong cĂ¢u: `:151` vĂ  `:189`)
        //     `_StatusList` (LIVE): **khĂ´ng cĂ³** tham sá»‘ Ä‘Ă³.
        //   â‡’ **Cá»¦NG Cá» #611 báº±ng báº±ng chá»©ng thá»© hai**: á»Ÿ #611 tĂ´i tháº¥y báº£n LIVE cá»§a `Ser_Part_OrderGet` **bá» cá»™t**
        //     `StatusText`; nay tháº¥y báº£n LIVE cá»§a `_StatusList` **bá» luĂ´n bá»™ lá»c** theo nhĂ£n Ä‘Ă³. Hai hĂ m khĂ¡c nhau,
        //     cĂ¹ng má»™t hÆ°á»›ng â‡’ kháº³ng Ä‘á»‹nh "gá»¡ khĂ¡i niá»‡m tráº¡ng-thĂ¡i-giao-hĂ ng" lĂ  **chá»§ Ä‘Ă­ch nháº¥t quĂ¡n**, khĂ´ng pháº£i sĂ³t.
        //     Káº¿t luáº­n cÅ© á»Ÿ #611 (*"bá» lĂ  cĂ³ chá»§ Ä‘Ă­ch"*) nay **cĂ³ cÆ¡ sá»Ÿ**, khĂ´ng cĂ²n lĂ  suy Ä‘oĂ¡n tá»« má»™t chá»—.
        // đŸ”´đŸ”´ **Báº¢N LIVE Äá»”I CĂCH TĂNH Sá» LÆ¯á»¢NG GIAO â€” Tá»ª SUBQUERY SANG `inner join`** (Ä‘á»•i **hĂ¬nh dáº¡ng káº¿t quáº£**):
        //     báº£n cháº¿t: `(select sum(t.DeliveryQuantity) from Ser_Part_OrderDetail t where t.OrderPartID = si.OrderPartID) SumDeliveryQuantity`
        //     báº£n LIVE: hai dĂ²ng Ä‘Ă³ **bá»‹ comment** (`:80-81`), thay báº±ng
        //               `inner join Ser_Part_OrderDetail f â€¦ group by â€¦ sum(f.DeliveryQuantity) SumDeliveryQuantity`
        //   â‡’ Subquery **giá»¯** Ä‘Æ¡n khĂ´ng cĂ³ dĂ²ng chi tiáº¿t (tráº£ NULL); `inner join` thĂ¬ **loáº¡i háº³n** Ä‘Æ¡n Ä‘Ă³ khá»i danh
        //     sĂ¡ch. â‡’ **ÄÆ¡n vá»«a táº¡o, chÆ°a nháº­p dĂ²ng phá»¥ tĂ¹ng nĂ o, BIáº¾N Máº¤T khá»i mĂ n tra cá»©u** â€” Ä‘Ăºng cĂ¢u há»i Â§12
        //     *"dĂ²ng cĂ³ bá»‹ nuá»‘t khĂ´ng?"*. Port dĂ¹ng `left join` (giá»¯ Ä‘Æ¡n) vĂ  **Ä‘áº¿m** sá»‘ Ä‘Æ¡n nguá»“n sáº½ nuá»‘t.
        // đŸ”´ **Äá»”I DB NGUá»’N**: báº£n cháº¿t Ä‘á»c `_dbMain`; báº£n LIVE Ä‘á»c `_dbDealer` (cĂ¹ng há» #560/#581 â€” hai báº£n cá»§a má»™t
        //   nghiá»‡p vá»¥ Ä‘á»c hai DB khĂ¡c nhau).
        // đŸ”´ Báº£n LIVE **thĂªm ba bá»™ lá»c**: `strPartCodeConditionList` Â· `strOrderConfirmNoConditionList` Â·
        //   `strOrderCreatorCodeConditionList` â‡’ tra Ä‘Æ°á»£c theo **mĂ£ phá»¥ tĂ¹ng**, **sá»‘ xĂ¡c nháº­n**, **ngÆ°á»i táº¡o**.
        // â ï¸ Báº£n cháº¿t dĂ¹ng **tháº¿ há»‡ log cÅ©** (`_log.WriteLogAsync`), báº£n LIVE dĂ¹ng `ProcessBizReq` â€” dáº¥u hiá»‡u phá»¥ Ä‘á»ƒ
        //   Ä‘oĂ¡n báº£n nĂ o má»›i, nhÆ°ng **khĂ´ng** Ä‘á»§ Ä‘á»ƒ káº¿t luáº­n báº£n nĂ o sá»‘ng (xem #579: kiá»ƒu cÅ© mĂ  váº«n sá»‘ng).
        app.MapGet("/api/supplierpartorders", async (AppDbContext db, ITenantContext t,
            string? status, string? dealer, string? supplier, string? orderNo, string? includeDeleted,
            string? partCode, string? confirmNo, string? creatorCode) =>
        {
            // đŸ”´ #298 XOĂ Má»€M: hĂ m LIVE `Ser_Part_OrderGet` lá»c `si.IsActive = '1'` á»Ÿ BA chá»—. Port cÅ© tráº£ cáº£ Ä‘Æ¡n
            //   Ä‘Ă£ xoĂ¡. `includeDeleted=1` Ä‘á»ƒ soi dá»¯ liá»‡u, máº·c Ä‘á»‹nh theo nguá»“n.
            var qy = db.SupplierPartOrders.Where(x => x.OrgId == t.OrgId);
            if (includeDeleted != "1") qy = qy.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(supplier)) qy = qy.Where(x => x.SupplierID == supplier);
            if (!string.IsNullOrWhiteSpace(orderNo)) qy = qy.Where(x => x.OrderNo.Contains(orderNo!) || (x.OrderNoUser != null && x.OrderNoUser.Contains(orderNo!)));
            // #613: ba bá»™ lá»c báº£n LIVE THĂM so vá»›i báº£n cháº¿t.
            if (!string.IsNullOrWhiteSpace(confirmNo)) qy = qy.Where(x => x.ConfirmNo == confirmNo!.Trim());
            if (!string.IsNullOrWhiteSpace(creatorCode)) qy = qy.Where(x => x.UserCreate == creatorCode!.Trim());
            if (!string.IsNullOrWhiteSpace(partCode))
            {
                var pc = partCode!.Trim().ToUpperInvariant();
                var idsByPart = await db.SupplierPartOrderLines
                    .Where(l => l.OrgId == t.OrgId && l.PartCode == pc)
                    .Select(l => l.SupplierPartOrderId).Distinct().ToListAsync();
                qy = qy.Where(x => idsByPart.Contains(x.Id));
            }

            var heads = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            // #613: báº£n LIVE dĂ¹ng `inner join Ser_Part_OrderDetail` â‡’ Ä‘Æ¡n KHĂ”NG cĂ³ dĂ²ng chi tiáº¿t bá»‹ LOáº I.
            //   Port dĂ¹ng left join (giá»¯ Ä‘Æ¡n) vĂ  Ä‘áº¿m sá»‘ Ä‘Æ¡n nguá»“n sáº½ nuá»‘t.
            var headIds = heads.Select(x => x.Id).ToList();
            var idsWithLines = await db.SupplierPartOrderLines
                .Where(l => l.OrgId == t.OrgId && headIds.Contains(l.SupplierPartOrderId))
                .Select(l => l.SupplierPartOrderId).Distinct().ToListAsync();
            var ordersWithoutLinesDroppedBySource = heads.Count(h => !idsWithLines.Contains(h.Id));
            var ids = heads.Select(h => h.Id).ToList();
            var lines = await db.SupplierPartOrderLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.SupplierPartOrderId)).AsNoTracking().ToListAsync();
            var byOrder = lines.GroupBy(l => l.SupplierPartOrderId).ToDictionary(g => g.Key, g => g.ToList());

            var items = heads.Select(h =>
            {
                var ls = byOrder.TryGetValue(h.Id, out var v) ? v : new List<SupplierPartOrderLine>();
                decimal sumQty = ls.Sum(l => l.Quantity);
                decimal sumDlv = ls.Sum(l => l.DeliveryQuantity);
                // đŸ”´ #298 TIá»€N THáº¬T cá»§a nguá»“n (`#tbl_Amount`, PartOrder.cs:2018-2037) â€” tĂ­nh tá»« `Cost` vĂ  `VAT`,
                //   **KHĂ”NG** tá»« cá»™t `Price`/`Amount` mĂ  port cÅ© tá»± Ä‘áº·t ra, vĂ  **KHĂ”NG trá»« `Discount`**:
                //     BeforeTax = Cost Ă— Quantity   Â·   AfterTax = Cost Ă— Quantity Ă— (100 + VAT) / 100
                decimal beforeTax = ls.Sum(l => (l.Cost ?? 0m) * l.Quantity);
                decimal afterTax = ls.Sum(l => (l.Cost ?? 0m) * l.Quantity * (100m + (l.VAT ?? 0m)) / 100m);
                // ÄĂºng thá»© tá»± nhĂ¡nh cá»§a nguá»“n: <=0 hoáº·c rá»—ng trÆ°á»›c, rá»“i < , rá»“i >=.
                var deliveryStatus = sumDlv <= 0 ? "Má»›i táº¡o" : (sumDlv < sumQty ? "HĂ ng Ä‘ang vá»" : "HoĂ n thĂ nh");
                return new
                {
                    h.OrderNo, h.OrderNoUser, h.CreateDate, h.DealerCode, h.SupplierID,
                    h.Status,
                    statusName = h.Status is not null && supplierPartOrderStatusNames.TryGetValue(h.Status, out var sn) ? sn : null,
                    h.SendDate, h.ReceivePartDate, h.UserCreate, h.UserApproved, h.ApprovedDate,
                    h.TypeOrder, h.HTCConfirm, h.PartialShipment, h.TypeTransport, h.VIN, h.ConfirmNo, h.CusCharges,
                    h.FlagActive, h.CreatedAt, h.LogLUDateTime, h.LogLUBy,   // #1431 Â§12
                    lineCount = ls.Count, sumQuantity = sumQty, sumDeliveryQuantity = sumDlv,
                    beforeTax, afterTax, amount = afterTax,
                    deliveryStatus,
                    // #298 PendingDeliveryQty lĂ  cá»™t TĂNH, khĂ´ng lÆ°u â€” káº¹p sĂ n 0 Ä‘Ăºng nguá»“n.
                    pendingDeliveryQty = ls.Sum(l => Math.Max(0m, l.Quantity - l.DeliveryQuantity)),
                };
            }).ToList();
            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #613 =====
                ordersWithoutLinesDroppedBySource,
                liveVariantUsesInnerJoinForDetail = "ban chet dung subquery (giu don khong co dong chi tiet, tra NULL); ban LIVE comment hai subquery va thay bang inner join Ser_Part_OrderDetail + group by => don vua tao chua nhap dong nao BIEN MAT khoi man tra cuu",
                liveVariantDroppedStatusTextFilter = "ban chet co strStatusTextList loc theo fo.StatusText o hai cho; ban LIVE khong co tham so do",
                confirmsIntentOf611 = "bang chung THU HAI: #611 thay ban LIVE bo COT StatusText, #613 thay ban LIVE bo BO LOC theo nhan do => go khai niem trang-thai-giao-hang la chu dich nhat quan, khong phai sot",
                liveVariantReadsDealerDb = "ban chet doc _dbMain, ban LIVE doc _dbDealer (ho #560/#581)",
                liveVariantAddedThreeFilters = new[] { "strPartCodeConditionList", "strOrderConfirmNoConditionList", "strOrderCreatorCodeConditionList" },
                thirdVariantExists = "Ser_Part_OrderGet_StatusList_WH (WSCarSv.asmx.cs:29274) â€” chua doc, vao hang doi",
                deadVariantUsesOldLogging = "_log.WriteLogAsync vs ProcessBizReq â€” dau hieu phu, KHONG du de ket luan ban nao song (xem #579)",
                // ===== #614 =====
                thirdVariantIsAlsoLive = "Ser_Part_OrderGet_StatusList_WH (BizCarSv.WH.cs:29834) duoc WSCarSv.asmx.cs:29274 goi => CA HAI ban deu song",
                whVariantKeepsSubqueryDoesNotDropOrders = "ban _WH GIU subquery SumDeliveryQuantity/SumQuantity; ban Dealer comment chung va dung inner join => cong kho tra CA don chua co dong chi tiet, cong dai ly thi KHONG",
                sameScreenTwoRowCounts = "nguoi dung thay don o man nay ma khong thay o man kia, khong co thong bao nao",
                thirdTimeTwoGatewaysTwoRules = "#604 (cap so: co/khong loc ngay), #611+#613 (bo cot + bo bo loc StatusText), #614 (nuot/khong nuot don) => cum Ser_Part_Order khong co dinh nghia thong nhat ve danh sach don hang",
                distinctOnlyOnDealerVariant = "SELECT distinct chi co o ban Dealer; ban _WH la SELECT tran => dau hieu ban Dealer tung NO DONG vi inner join roi duoc va bang distinct â€” va trieu chung, khong va nguyen nhan: distinct khong tra lai cac don da bi inner join loai",
                threeVariantsThreeDbs = "_StatusList01 doc _dbMain, _StatusList doc _dbDealer, _StatusList_WH doc _dbWH",
                functionLivesInDifferentFile = "ban _WH nam trong BizCarSv.WH.cs chu khong phai PartOrder.cs â€” grep theo TEN HAM, dung grep theo file (#582)",
            });
        }).RequireAuthorization();


        // #298 XOĂ Má»€M Ä‘Æ¡n Ä‘áº·t phá»¥ tĂ¹ng NCC â€” nguá»“n khĂ´ng xoĂ¡ váº­t lĂ½, chá»‰ háº¡ `IsActive`.
        app.MapDelete("/api/supplierpartorders/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var code = no.Trim();
            var h = await db.SupplierPartOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderNo == code);
            if (h is null) return Results.NotFound(new { orderNo = code });
            h.FlagActive = "0";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.OrderNo, deleted = true, note = "XoĂ¡ má»m (IsActive=0) â€” báº£n ghi váº«n cĂ²n trong DB." });
        }).RequireAuthorization();


        // #298 Äá»c DĂ’NG cá»§a má»™t Ä‘Æ¡n, kĂ¨m hai cá»™t TĂNH cá»§a nguá»“n (BeforeTax/AfterTax/PendingDeliveryQty).
        app.MapGet("/api/supplierpartorders/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var code = no.Trim();
            var h = await db.SupplierPartOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderNo == code);
            if (h is null) return Results.NotFound(new { orderNo = code });
            var ls = await db.SupplierPartOrderLines.Where(l => l.OrgId == t.OrgId && l.SupplierPartOrderId == h.Id).AsNoTracking().ToListAsync();
            var items = ls.Select(l => new
            {
                l.PartCode, l.PartName, l.PartID, l.Quantity, l.DeliveryQuantity,
                l.Cost, l.VAT, l.Discount, l.Factor, l.Model, l.HTCConfirm, l.LastDateDelivery,
                l.MIP, l.OO, l.BO, l.OH, l.SOQ, l.ICC, l.Note,
                beforeTax = (l.Cost ?? 0m) * l.Quantity,
                afterTax = (l.Cost ?? 0m) * l.Quantity * (100m + (l.VAT ?? 0m)) / 100m,
                pendingDeliveryQty = Math.Max(0m, l.Quantity - l.DeliveryQuantity),
            }).ToList();
            return Results.Ok(new { h.OrderNo, h.OrderNoUser, h.CreateDate, h.DealerCode, h.SupplierID, h.Status, h.FlagActive,
                h.SendDate, h.ReceivePartDate, h.UserCreate, h.UserApproved, h.ApprovedDate,
                h.TypeOrder, h.HTCConfirm, h.PartialShipment, h.TypeTransport, h.VIN, h.ConfirmNo, h.CusCharges,   // #1396 Â§12
                h.CreatedAt, h.LogLUDateTime, h.LogLUBy,   // #1431 Â§12
                count = items.Count, items });
        }).RequireAuthorization();


        // â ï¸ #298 KHĂC BIá»†T CĂ“ CHá»¦ ÄĂCH so vá»›i nguá»“n, khai bĂ¡o rĂµ Ä‘á»ƒ khĂ´ng ai tÆ°á»Ÿng port sĂ³t:
        //  (1) Nguá»“n `Ser_Part_OrderGet` dĂ¹ng **INNER JOIN Sys_user ON si.LogLUBy = suser.UserCode AND dealercode**
        //      â‡’ Ä‘Æ¡n nĂ o cĂ³ `LogLUBy` rá»—ng, hoáº·c ngÆ°á»i sá»­a cuá»‘i Ä‘Ă£ bá»‹ xoĂ¡/Ä‘á»•i Ä‘áº¡i lĂ½, **BIáº¾N Máº¤T khá»i danh sĂ¡ch**.
        //      CĂ¹ng lĂ½ do vá»›i `INNER JOIN Ser_MST_Supplier`. TĂ¡c giáº£ **khĂ´ng giáº£i thĂ­ch** chá»§ Ä‘Ă­ch â‡’ theo lá»‡ Ä‘Ă£
        //      chá»‘t á»Ÿ #272/#275, KHĂ”NG báº¯t chÆ°á»›c máº¥t-dá»¯-liá»‡u-cĂ¢m; á»Ÿ Ä‘Ă¢y váº«n tráº£ Ä‘Æ¡n.
        //      (ChĂº Ă½: báº£n `_StatusList` Ä‘Ă£ **comment máº¥t** Ä‘Ăºng join Sys_user Ä‘Ă³ â‡’ hai hĂ m LIVE cĂ¹ng mĂ n cho ra
        //       sá»‘ dĂ²ng khĂ¡c nhau â€” thĂªm má»™t báº±ng chá»©ng join nĂ y lĂ  tai náº¡n, khĂ´ng pháº£i luáº­t.)
        //  (2) Bá»™ lá»c ngĂ y: `Ser_Part_OrderGet` lá»c theo **CreateDate**, cĂ²n `_StatusList` lá»c theo **SendDate**
        //      vá»›i CĂ™NG tham sá»‘ `@FromDate/@ToDate`. Endpoint nĂ y chÆ°a má»Ÿ lá»c ngĂ y; khi má»Ÿ pháº£i chá»n Cá»˜T rĂµ rĂ ng.
        // ===== đŸ”´đŸ”´ #605 Cáº¶P `Ser_Part_OrderCreate` (`:756`) / `Ser_Part_OrderUpdate` (`:1155`) â€” GUARD Lá»†CH BA CHá»– =====
        // Äá»‘i chiáº¿u cáº·p create/update (luáº­t #404). â ï¸ Báº£n Update lĂ  **Vá» Bá»ŒC**: thĂ¢n nĂ³ chá»‰ ghi log rá»“i gá»i
        //   `UpdatePartOrder(...)` â€” má»i guard vĂ  SQL náº±m **trong hĂ m con** (cĂ¹ng khuĂ´n #580 `Blt_BulletinUpdate`).
        //   Dá»«ng á»Ÿ hĂ m ngoĂ i sáº½ káº¿t luáº­n *"nhĂ¡nh sá»­a khĂ´ng cĂ³ guard nĂ o"* â€” **sai**.
        //
        // đŸ“ **Báº¢NG GUARD** (Ä‘á»c trá»n cáº£ hai nhĂ¡nh):
        //     Táº O   : `CheckExistOrderNo(_dbDealer, â€¦)` Â· `CheckExistOrderNoUser(_dbDealer, â€¦)`            â†’ **2**
        //     Sá»¬A   : `CheckExistOrderNoUser_Update` Â· `CheckExistConfirmNo` Â· `CheckExistOrderNo_Update`  â†’ **3**
        //
        // đŸ”´đŸ”´ **GUARD THá»¨ BA Cá»¦A NHĂNH Sá»¬A LĂ€ GUARD CHáº¾T**: `CheckExistOrderNo_Update` (`:108`) chĂ­nh lĂ  má»™t trong
        //   **15 chá»—** dĂ¹ng `if (dt == null **&&** dt.Rows.Count == 0)` Ä‘Ă£ Ä‘áº¿m á»Ÿ #600 â‡’ thĂ¢n `if` **khĂ´ng Ä‘Æ°á»ng nĂ o
        //   tá»›i Ä‘Æ°á»£c** â‡’ nhĂ¡nh sá»­a thá»±c cháº¥t chá»‰ cĂ²n **2 guard sá»‘ng**, Ä‘Ăºng báº±ng nhĂ¡nh táº¡o.
        //   â‡’ NhĂ¬n sá»‘ lÆ°á»£ng lá»i gá»i thĂ¬ tÆ°á»Ÿng "sá»­a cháº·t hÆ¡n táº¡o"; Ä‘á»c vĂ o thĂ¢n guard thĂ¬ **báº±ng nhau**.
        // đŸ”´đŸ”´ **`CheckExistConfirmNo` CHá»ˆ CĂ“ á» NHĂNH Sá»¬A**: táº¡o Ä‘Æ¡n vá»›i `ConfirmNo` **Ä‘Ă£ tá»“n táº¡i** thĂ¬ **lá»t**,
        //   nhÆ°ng sá»­a sang Ä‘Ăºng sá»‘ Ä‘Ă³ thĂ¬ **bá»‹ cháº·n** (`Ser_OrderPart_ConfirmNo_Exist`).
        //   â‡’ Tráº¡ng thĂ¡i dá»¯ liá»‡u **khĂ´ng thá»ƒ táº¡o ra báº±ng cá»­a sá»­a láº¡i táº¡o Ä‘Æ°á»£c báº±ng cá»­a táº¡o** â€” nghá»‹ch lĂ½ kinh Ä‘iá»ƒn
        //     khi guard chá»‰ Ä‘áº·t á»Ÿ má»™t cá»­a (cĂ¹ng há» #587: guard chá»‰ á»Ÿ Ä‘Æ°á»ng gá»­i lĂ´).
        //   đŸ“Œ MiniHTC **cá»‘ Ă½ lá»‡ch**: cháº·n trĂ¹ng `ConfirmNo` á»Ÿ **cáº£ hai** cá»­a, vĂ  nĂªu cá».
        // âª Ă‚m tĂ­nh: cáº£ hai nhĂ¡nh Ä‘á»u tra guard báº±ng `_dbDealer` (nháº¥t quĂ¡n), vĂ  Ä‘á»u má»Ÿ giao dá»‹ch **cáº£ ba** DB
        //   (`_dbMain`/`_dbWH`/`_dbDealer`) rá»“i `CommitSafety` Ä‘á»§ ba â€” **khĂ´ng** dĂ­nh lá»—i "quĂªn má»™t DB" cá»§a #571/#598.
        app.MapPost("/api/supplierpartorders", async (SupplierPartOrderDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SupplierID)) return Results.BadRequest(new { error = "ChÆ°a chá»n nhĂ  cung cáº¥p." });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "ÄÆ¡n pháº£i cĂ³ Ă­t nháº¥t 1 dĂ²ng phá»¥ tĂ¹ng." });

            var no = string.IsNullOrWhiteSpace(dto.OrderNo) ? "PO" + DateTime.Now.ToString("yyMMddHHmmss") : dto.OrderNo!.Trim();

            // #605 GUARD nguá»“n CĂ“ á»Ÿ nhĂ¡nh táº¡o: CheckExistOrderNo + CheckExistOrderNoUser (cháº·n trĂ¹ng sá»‘).
            if (await db.SupplierPartOrders.AnyAsync(x => x.OrgId == t.OrgId && x.OrderNo == no))
                return Results.BadRequest(new { error = $"So don {no} da ton tai (CheckExistOrderNo)." });
            if (!string.IsNullOrWhiteSpace(dto.OrderNoUser)
                && await db.SupplierPartOrders.AnyAsync(x => x.OrgId == t.OrgId && x.OrderNoUser == dto.OrderNoUser))
                return Results.BadRequest(new { error = "So don nguoi dung da ton tai (CheckExistOrderNoUser)." });
            // #605 GUARD nguá»“n CHá»ˆ CĂ“ á» NHĂNH Sá»¬A â€” port thĂªm vĂ o nhĂ¡nh Táº O (cá»‘ Ă½ lá»‡ch).
            var confirmNoDuplicated = !string.IsNullOrWhiteSpace(dto.ConfirmNo)
                && await db.SupplierPartOrders.AnyAsync(x => x.OrgId == t.OrgId && x.ConfirmNo == dto.ConfirmNo);
            if (confirmNoDuplicated)
                return Results.BadRequest(new
                {
                    error = "Ser_OrderPart_ConfirmNo_Exist: so xac nhan da ton tai.",
                    sourceChecksThisOnlyOnUpdate = "nguon: CheckExistConfirmNo CHI co o nhanh SUA => tao don trung ConfirmNo thi LOT, sua sang dung so do lai bi chan",
                });
            var h = new SupplierPartOrder
            {
                OrgId = t.OrgId, OrderNo = no, OrderNoUser = dto.OrderNoUser,
                CreateDate = dto.CreateDate ?? DateTime.Now,
                DealerCode = dto.DealerCode?.Trim().ToUpperInvariant(),
                // Nguá»“n nháº­n Status tá»« tham sá»‘; máº·c Ä‘á»‹nh "1" (Má»›i táº¡o) Ä‘Ăºng báº£ng mĂ£ LIVE.
                Status = string.IsNullOrWhiteSpace(dto.Status) ? "1" : dto.Status!.Trim(),
                ReceivePartDate = dto.ReceivePartDate, SendDate = dto.SendDate,
                SupplierID = dto.SupplierID, UserCreate = dto.UserCreate, UserApproved = dto.UserApproved,
                ApprovedDate = dto.ApprovedDate, TypeOrder = dto.TypeOrder, HTCConfirm = dto.HTCConfirm,
                PartialShipment = dto.PartialShipment, TypeTransport = dto.TypeTransport,
                VIN = dto.VIN?.Trim().ToUpperInvariant(), ConfirmNo = dto.ConfirmNo, CusCharges = dto.CusCharges,
                // #1114 Â§12: nguá»“n Ser_Part_OrderCreate ghi LogLUDateTime/LogLUBy (= strPartnerUserCode) trĂªn header.
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.SupplierPartOrders.Add(h); await db.SaveChangesAsync();
            // #605: cá» mĂ´ táº£ lá»‡ch guard giá»¯a hai nhĂ¡nh cá»§a nguá»“n (xem chĂº thĂ­ch Ä‘áº§u endpoint).
            var guardNote = new
            {
                sourceCreateGuards = new[] { "CheckExistOrderNo", "CheckExistOrderNoUser" },
                sourceUpdateGuards = new[] { "CheckExistOrderNoUser_Update", "CheckExistConfirmNo", "CheckExistOrderNo_Update (CHET â€” mau == null && , #600)" },
                updateLooksStricterButIsNot = "dem loi goi thi 3 so 2; doc than guard thi BANG NHAU vi guard thu ba khong bao gio chay",
                confirmNoGuardOnlyOnUpdateInSource = true,
                portAppliesConfirmNoGuardOnBothDoors = true,
                updateIsWrapperCallingUpdatePartOrder = "Ser_Part_OrderUpdate chi ghi log roi goi UpdatePartOrder â€” guard nam trong ham con (khuon #580)",
                allThreeDbsOpenedAndCommitted = "ca hai nhanh mo giao dich _dbMain/_dbWH/_dbDealer va CommitSafety du ba â€” KHONG dinh loi quen mot DB cua #571/#598",
            };

            foreach (var l in lines)
                db.SupplierPartOrderLines.Add(new SupplierPartOrderLine
                {
                    OrgId = t.OrgId, SupplierPartOrderId = h.Id,
                    PartCode = l.PartCode.Trim().ToUpperInvariant(), PartName = l.PartName,
                    Quantity = l.Quantity, DeliveryQuantity = l.DeliveryQuantity,
                    Price = l.Price, Amount = l.Amount, Note = l.Note,
                    // #605: guardNote Ä‘Æ°á»£c tráº£ á»Ÿ cuá»‘i endpoint (xem biáº¿n guardNote).
                    // #298 Â§12: khá»‘i cá»™t THáº¬T cá»§a `Ser_Part_OrderDetail` (nguá»“n chá»‰ ghi khi tham sá»‘ KHĂC Rá»–NG
                    //   â€” á»Ÿ Ä‘Ă¢y `null` vĂ o cá»™t `null` nĂªn tÆ°Æ¡ng Ä‘Æ°Æ¡ng).
                    PartID = l.PartID, Factor = l.Factor, Cost = l.Cost, VAT = l.VAT, Discount = l.Discount,
                    Model = l.Model, HTCConfirm = l.HTCConfirm, LastDateDelivery = l.LastDateDelivery,
                    MIP = l.MIP, OO = l.OO, BO = l.BO, OH = l.OH, SOQ = l.SOQ, ICC = l.ICC,
                    // #1114 Sá»¬A BUG THáº¬T: Ser_Part_OrderDetailCreate (PartOrder.cs:637) ghi LogLUBy = strPartnerUserCode
                    // (actor server), KHĂC UserCreate (cá»™t nghiá»‡p vá»¥ trĂªn header, client-nháº­p).
                    LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.OrderNo, h.Status, lines = lines.Count, guardNote, confirmNoDuplicated });
        }).RequireAuthorization();


        // ===== đŸ”´ #269 HCC NO-SHOW â€” khĂ¡ch QUĂ Háº N chÆ°a quay láº¡i xÆ°á»Ÿng =====
        // Nguá»“n: `TERP.BizCarSv/HCCIntergration/BizCarSv.HCC.cs:381 HCC_NoShow_CreateOS` + hĂ m con `â€¦OSX`,
        //   cháº¡y bá»Ÿi job `Refs/Jobs/DMS.Service.Job.OSHCC` (`DMSServices_OSHCC.HCCNoShowCreateOS`).
        // â ï¸ **Cáº¢ Cá»¤M NĂ€Y CHá»ˆ CĂ“ TRĂN MĂY 150** â€” grep `HCC_NoShow_CreateOS` trĂªn laptop ra **0 dĂ²ng**, vĂ  cáº£
        //   project job `DMS.Service.Job.OSHCC` (30 file) cÅ©ng chá»‰ cĂ³ á»Ÿ 150. KhĂ´ng Ä‘á»‘i chiáº¿u 2 mĂ¡y thĂ¬ khĂ´ng
        //   bao giá» tháº¥y tĂ­nh nÄƒng nĂ y. (Äo toĂ n cĂ¢y á»Ÿ #269: laptop â‚ 150, 0 file riĂªng cá»§a laptop.)
        //
        // ===== đŸ”´ HAI Cá»¬A Sá»” THá»œI GIAN KHĂ”NG GIAO NHAU =====
        //   `months = 6`  â‡’ NoShowType "6Month"  Â· láº§n vĂ o xÆ°á»Ÿng gáº§n nháº¥t trong **[nayâˆ’12 thĂ¡ng, nayâˆ’6 thĂ¡ng]**
        //   `months = 12` â‡’ NoShowType "12Month" Â· láº§n vĂ o xÆ°á»Ÿng gáº§n nháº¥t trong **[nayâˆ’24 thĂ¡ng, nayâˆ’12 thĂ¡ng]**
        //   Job gá»i Ä‘Ăºng hai láº§n: `HCCNoShowCreateOS(6)` rá»“i `(12)`. Hai cá»­a sá»• **rá»i nhau** nĂªn má»™t xe chá»‰ rÆ¡i
        //   vĂ o má»™t nhĂ³m â€” khĂ´ng nhĂ¢n Ä‘Ă´i.
        // â ï¸ Cáº­n dÆ°á»›i **Há»** (`>`), cáº­n trĂªn **ÄĂ“NG** (`<=`) â€” giá»¯ Ä‘Ăºng, Ä‘á»«ng "lĂ m cho Ä‘á»‘i xá»©ng".
        // â ï¸ Nguá»“n **KHĂ”NG cĂ³ nhĂ¡nh else**: truyá»n sá»‘ khĂ¡c 6/12 thĂ¬ cáº£ ba biáº¿n (`NoShowType`, from, to) á»Ÿ láº¡i
        //   `null` â‡’ cĂ¢u SQL lá»c báº±ng NULL, tráº£ rá»—ng, **khĂ´ng bĂ¡o lá»—i**. Port CHáº¶N THáº²NG thay vĂ¬ im láº·ng â€”
        //   Ä‘Ă¢y lĂ  sai lá»‡ch Cá» Ă, ghi rĂµ Ä‘á»ƒ khĂ´ng bá»‹ coi lĂ  port sai.
        //
        // â ï¸ Lá»c `IsActive` lĂ  cá»§a **KHĂCH HĂ€NG** (`cus.IsActive`), KHĂ”NG pháº£i cá»§a xe â€” dá»… Ä‘á»c nháº§m alias.
        // â ï¸ `OrgHCCID is not null` xuáº¥t hiá»‡n á»Ÿ **hai** cĂ¢u (chá»n Ä‘áº¡i lĂ½, rá»“i ghĂ©p dá»¯ liá»‡u) â€” cá»•ng cháº·n kĂ©p.
        //
        // đŸ“Œ Ná»¢ (khĂ´ng bá»‹a): (1) lá»i gá»i HTTP sang HCC (`HCCService.Login` rá»“i Ä‘áº©y `RQ_HCC_NoShow`) chÆ°a port â€”
        //   endpoint nĂ y má»›i dá»±ng Ä‘Ăºng DANH SĂCH á»©ng viĂªn, lĂ  pháº§n nghiá»‡p vá»¥; (2) job gá»‘c láº·p qua má»i máº¡ng lÆ°á»›i
        //   trong `CmCt_Mst_Network` vĂ  **bá» qua `NetworkID == "HTC"`** (tá»•ng cĂ´ng ty tá»± nĂ³ khĂ´ng cĂ³ khĂ¡ch) â€”
        //   MiniHTC má»™t tenant nĂªn tham sá»‘ `dealer` thay cho vĂ²ng láº·p Ä‘Ă³.
        app.MapGet("/api/hcc/noshow", async (AppDbContext db, ITenantContext t, string? dealer, int? months) =>
        {
            var m = months ?? 6;
            if (m != 6 && m != 12)
                return Results.BadRequest(new { error = "months chá»‰ nháº­n 6 hoáº·c 12 (nguá»“n chá»‰ Ä‘á»‹nh nghÄ©a hai má»‘c)." });

            var now = DateTime.Now;
            var noShowType = m == 6 ? "6Month" : "12Month";
            // â ï¸ KHONG dat ten bien la `from`/`to`: `from` la tu khoa ngu canh cua LINQ query syntax,
            //    `car.CurrentServiceDate > from` bi phan tich thanh menh de query (CS1525).
            var fromDate = now.AddMonths(m == 6 ? -12 : -24).Date;                          // 00:00:00
            var toDate = now.AddMonths(m == 6 ? -6 : -12).Date.AddDays(1).AddSeconds(-1);    // 23:59:59

            // Äáº¡i lĂ½ pháº£i Ä‘Ă£ Ä‘Äƒng kĂ½ HCC (OrgHCCID is not null).
            var dealers = db.Dealers.Where(d => d.OrgId == t.OrgId && d.OrgHCCID != null);
            if (!string.IsNullOrWhiteSpace(dealer)) dealers = dealers.Where(d => d.DealerCode == dealer!.Trim().ToUpperInvariant());
            var dealerList = await dealers.AsNoTracking().ToListAsync();
            if (dealerList.Count == 0)
                return Results.Ok(new { noShowType, from = fromDate, to = toDate, count = 0, items = Array.Empty<object>(), note = "KhĂ´ng Ä‘áº¡i lĂ½ nĂ o cĂ³ OrgHCCID." });
            var codes = dealerList.Select(d => d.DealerCode).ToList();

            var rows = await (from car in db.ServiceCars
                              join cus in db.ServiceCustomers on car.CusID equals cus.CusCode
                              where car.OrgId == t.OrgId && cus.OrgId == t.OrgId
                                    && car.CurrentServiceDate > fromDate && car.CurrentServiceDate <= toDate
                                    && cus.DealerCode != null && codes.Contains(cus.DealerCode)
                                    && cus.FlagActive == "1"
                              select new { car, cus }).ToListAsync();

            // ===== đŸ”´ #454 TRáº¢ Ná»¢ #269: hai cá»™t **SAI HĂŒNH Dáº NG** mĂ  Â§12 khĂ´ng báº¯t Ä‘Æ°á»£c =====
            // (a) `ModelName` trÆ°á»›c Ä‘Ă¢y Ä‘á»ƒ cá»©ng `null`. Nguá»“n cĂ³ `left join Ser_MST_Model smm on car.ModelID =`
            //     `smm.ModelID` rá»“i tráº£ `smm.ModelName` â‡’ Ä‘Ă¢y lĂ  **cá»™t thiáº¿u háº³n**, khĂ´ng pháº£i cá»™t rá»—ng.
            //     â ï¸ Lá»‡ch khoĂ¡ **cá»‘ Ă½**: nguá»“n ná»‘i báº±ng `ModelID`, MiniHTC khĂ´ng cĂ³ cá»™t Ä‘Ă³ nĂªn ná»‘i báº±ng `ModelCode`.
            //     Váº«n lĂ  LEFT (xe chÆ°a gĂ¡n model váº«n pháº£i ra) â€” ná»‘i INNER sáº½ **nuá»‘t dĂ²ng** á»Ÿ táº§ng Äá»ŒC.
            // (b) `Km` tráº£ sá»‘ tháº­p phĂ¢n, trong khi nguá»“n `CONVERT(nvarchar(50), t.Km)` vĂ  model JSON
            //     `UtilHCC.HCC_NoShow.Km` lĂ  **string**. ToĂ n bá»™ 19 cá»™t cá»§a báº£n tin HCC Ä‘á»u lĂ  chuá»—i â€”
            //     gá»­i sá»‘ sáº½ lá»‡ch kiá»ƒu á»Ÿ phĂ­a nháº­n. ÄÆ°a vá» chuá»—i cho Ä‘Ăºng há»£p Ä‘á»“ng.
            var modelNames = await db.ServiceModels.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.ModelCode, x.ModelName }).ToListAsync();
            var modelByCode = modelNames.Where(x => x.ModelCode != null)
                .GroupBy(x => x.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            var byCode = dealerList.ToDictionary(d => d.DealerCode);
            var items = rows.Select(r => new
            {
                NoShowType = noShowType,
                OrgID = r.cus.DealerCode != null && byCode.ContainsKey(r.cus.DealerCode) ? byCode[r.cus.DealerCode].OrgHCCID : null,
                NetworkID = r.cus.DealerCode != null && byCode.ContainsKey(r.cus.DealerCode) ? byCode[r.cus.DealerCode].NetworkHCCID : null,
                DealerCode = r.cus.DealerCode,
                CustomerCode = r.cus.CusCode, CustomerName = r.cus.CusName,
                CustomerAddress = r.cus.Address, CustomerEmail = r.cus.Email, CustomerPhone = r.cus.Mobile,
                ContactName = r.cus.ContName, ContactAddress = r.cus.ContAddress,
                ContactEmail = r.cus.ContEmail, ContactPhone = r.cus.ContMobile,
                PlateNo = r.car.PlateNo, ModelCode = r.car.ModelCode,
                ModelName = r.car.ModelCode != null && modelByCode.ContainsKey(r.car.ModelCode)
                    ? modelByCode[r.car.ModelCode] : null,
                VIN = r.car.FrameNo,
                DeliveryDTimeUTC = r.car.CurrentServiceDate.HasValue ? r.car.CurrentServiceDate.Value.ToString("yyyy-MM-dd HH:mm:ss") : null,
                Km = r.car.CurrentKm.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }).ToList();

            return Results.Ok(new
            {
                noShowType,
                from = fromDate.ToString("yyyy-MM-dd HH:mm:ss"),
                to = toDate.ToString("yyyy-MM-dd HH:mm:ss"),
                count = items.Count, items,

                // ===== đŸ”´ #454 BA PHĂT HIá»†N Vá»€ NGUá»’N (Ä‘á»c trĂªn mĂ¡y 150, laptop khĂ´ng cĂ³) =====
                // đŸ”´ (1) **HĂ€M BAO TRáº¢ Vá»€ Rá»–NG MĂƒI MĂƒI**: `HCC_NoShow_CreateOS` khai `DataSet dsGetData = null;`,
                //     gá»i `HCC_NoShow_CreateOSX(...)` â€” hĂ m nĂ y `private **void**`, **khĂ´ng** nháº­n `ref dsGetData` â€”
                //     rá»“i `MoveDataTable(ref mdsFinal, ref dsGetData)` vá»›i `dsGetData` váº«n lĂ  `null`.
                //     â‡’ WebMethod luĂ´n tráº£ **rá»—ng**; viá»‡c Ä‘áº©y sang HCC chá»‰ lĂ  *tĂ¡c dá»¥ng phá»¥*. NgÆ°á»i gá»i khĂ´ng cĂ³
                //     cĂ¡ch nĂ o biáº¿t Ä‘Ă£ Ä‘áº©y bao nhiĂªu báº£n ghi. Port **khĂ´ng báº¯t chÆ°á»›c**: tráº£ `count` + `items` tháº­t,
                //     vĂ  gáº¯n cá» dÆ°á»›i Ä‘Ă¢y Ä‘á»ƒ chá»— lá»‡ch lĂ  **cá»‘ Ă½, cĂ³ tĂªn**.
                // đŸ”´ (2) **KIá»‚M TRA Káº¾T QUáº¢ HCC Bá» COMMENT**: cáº£ khá»‘i `if (!StringEqual(objCMyMsgResult._strErrCode,`
                //     `TConst.Flag.No)) throw â€¦` náº±m trong `//` â‡’ HCC bĂ¡o lá»—i thĂ¬ há»‡ váº«n **commit vĂ  coi lĂ  thĂ nh cĂ´ng**.
                //     (Theo LÆ¯U Ă "port dĂ²ng ACTIVE, khĂ´ng port dĂ²ng COMMENT": báº£n cháº¡y = KHĂ”NG kiá»ƒm.)
                // âª (3) KIá»‚M TRA Ă‚M TĂNH â€” **khĂ´ng pháº£i lá»—i**: `strOrgID`/`strNetworkID` gĂ¡n trong vĂ²ng láº·p chi tiáº¿t
                //     rá»“i dĂ¹ng **sau** vĂ²ng láº·p (chá»‰ cĂ²n giĂ¡ trá»‹ dĂ²ng CUá»I). VĂ´ háº¡i vĂ¬ vĂ²ng ngoĂ i Ä‘Ă£ cá»‘ Ä‘á»‹nh má»™t Ä‘áº¡i lĂ½
                //     nĂªn má»i dĂ²ng cĂ¹ng `OrgHCCID`. Ghi láº¡i Ä‘á»ƒ lÆ°á»£t sau khá»i Ä‘iá»u tra láº¡i chá»— nĂ y.
                //     NhÆ°ng há»‡ quáº£ tháº­t: 0 dĂ²ng â‡’ `strOrgID` á»Ÿ láº¡i `null` â‡’ **bá» qua toĂ n bá»™ lá»i gá»i HCC im láº·ng**.
                // âª (4) `left join Mst_Dealer` á»Ÿ cĂ¢u thá»© hai Ä‘i kĂ¨m `where md.OrgHCCID is not null` â‡’ **LEFT cháº¿t**,
                //     thá»±c cháº¥t lĂ  INNER. Port dĂ¹ng danh sĂ¡ch Ä‘áº¡i lĂ½ Ä‘Ă£ lá»c sáºµn nĂªn tÆ°Æ¡ng Ä‘Æ°Æ¡ng.
                sourceReturnsEmptyAlways = true,
                sourceSkipsHccErrorCheck = true,
                modelNameJoinedByCodeNotId = true,
            });
        }).RequireAuthorization();


        // ===== Chia sáº» phá»¥ tĂ¹ng giá»¯a Ä‘áº¡i lĂ½ (SharePart â€” port 1:1 FrmSharePart/ShareDealer, TCMotor) =====
        // ===== đŸ”´ #420 Äá»ŒC PHIáº¾U CHIA Sáºº (`SpSharePartGet`) â€” **má»™t tham sá»‘ Ä‘áº¡i lĂ½, HAI má»‡nh Ä‘á» lá»c** =====
        // TRACE: `FrmSharePartPublic` â†’ `MstPartService.SpSharePartGet` (`MstPartService.cs:1299`)
        //   â†’ WS `SpSharePartGet` (`WSCarSv.asmx.cs:20335`) â†’ biz `SpSharePartGet` (`BizCarSv.PartOrder.cs:5554`).
        // (Báº£n ghi/táº¡o Ä‘Ă£ port á»Ÿ #267; Ä‘Ă¢y lĂ  bá»• sung phĂ­a Äá»ŒC.)
        //
        // đŸ”´ **`strDealerCodeConditionList` Ä‘Æ°á»£c dĂ¹ng LĂ€M HAI má»‡nh Ä‘á» khĂ¡c nghÄ©a nhau**:
        //     `BuildClause("and", "**ssp**.DealerCode", strDealerCodeConditionList, â€¦)`  â† Ä‘áº¡i lĂ½ ÄÄ‚NG phiáº¿u
        //     `BuildClause("and", "**smp**.DealerCode", strDealerCodeConditionList, â€¦)`  â† Ä‘áº¡i lĂ½ sá»Ÿ há»¯u báº£n ghi
        //                                                                                 DANH Má»¤C phá»¥ tĂ¹ng
        //   Cáº£ hai cĂ¹ng vĂ o `WHERE` cá»§a truy váº¥n Ä‘áº§u â‡’ lá»c "Ä‘áº¡i lĂ½ X" Ä‘Ă²i **Cáº¢ phiáº¿u LáºªN dĂ²ng danh má»¥c phá»¥ tĂ¹ng**
        //   pháº£i thuá»™c X. Náº¿u danh má»¥c phá»¥ tĂ¹ng do Ä‘Æ¡n vá»‹ khĂ¡c quáº£n lĂ½ thĂ¬ truy váº¥n tráº£ **Rá»–NG** â€” vĂ  rá»—ng á»Ÿ Ä‘Ă¢y
        //   trĂ´ng y há»‡t "Ä‘áº¡i lĂ½ nĂ y khĂ´ng chia sáº» gĂ¬". Má»™t tham sá»‘, hai Ă½ nghÄ©a, khĂ´ng ai khai bĂ¡o.
        //
        // đŸ”´ **`0.0 SOPrice`** â€” cá»™t giĂ¡ bĂ¡n trong pháº§n chi tiáº¿t lĂ  **sá»‘ 0 VIáº¾T Cá»¨NG trong SQL**, khĂ´ng pháº£i dá»¯ liá»‡u.
        //   LÆ°á»›i hiá»ƒn thá»‹ má»™t cá»™t "giĂ¡" mĂ  **luĂ´n báº±ng 0** á»Ÿ má»i dĂ²ng, má»i Ä‘áº¡i lĂ½, má»i thá»i Ä‘iá»ƒm.
        // đŸ”´ `LEFT JOIN vwSer_inv_stockbalancebypart sb ON p.partid = sb.partid` â€” **THIáº¾U Ä‘iá»u kiá»‡n Ä‘áº¡i lĂ½**,
        //   trong khi Má»ŒI phĂ©p ná»‘i khĂ¡c trong cĂ¹ng cĂ¢u Ä‘á»u cĂ³. Náº¿u khung nhĂ¬n nĂ y khĂ´ng tá»± giá»›i háº¡n theo Ä‘áº¡i lĂ½
        //   thĂ¬ `InStockQuantity` Ä‘ang láº¥y tá»“n kho **khĂ´ng phĂ¢n biá»‡t Ä‘áº¡i lĂ½**. KhĂ´ng Ä‘á»c Ä‘Æ°á»£c Ä‘á»‹nh nghÄ©a khung
        //   nhĂ¬n tá»« cĂ¢y nguá»“n â‡’ ghi lĂ  **Báº¤T Äá»I Xá»¨NG Cáº¦N XĂC MINH**, khĂ´ng káº¿t luáº­n.
        //
        // â ï¸ Chi tiáº¿t lá»c `WHERE sspd.QuantityShare > 0` â‡’ dĂ²ng chia sáº» **sá»‘ lÆ°á»£ng 0 khĂ´ng hiá»‡n**. NhÆ°ng #267 Ä‘Ă£
        //   xĂ¡c Ä‘á»‹nh gá»­i 0 nghÄ©a lĂ  *"thĂ´i chia sáº»"* â‡’ ghi 0 rá»“i thĂ¬ **khĂ´ng Ä‘á»c láº¡i Ä‘Æ°á»£c**, chá»‰ biáº¿t qua viá»‡c nĂ³ biáº¿n máº¥t.
        // â ï¸ Ná»‘i `Ser_Mst_Part` theo **cáº£ `PartID` LáºªN `DealerCode`** (`sspd.DealerCode = p.DealerCode`) â‡’ cĂ¹ng cĂ¡i
        //   báº«y chĂ©o Ä‘áº¡i lĂ½ nhÆ° trĂªn. â ï¸ `INNER JOIN Mst_Dealer` hai láº§n â‡’ Ä‘áº¡i lĂ½ váº¯ng danh má»¥c lĂ  **máº¥t phiáº¿u** (lá»‡ #410).
        // â ï¸ Táº§ng service dá»±ng `like %x%` cho **mĂ£** vĂ  **tĂªn** phá»¥ tĂ¹ng (lá»‡ #401); cĂ²n `SharePartID`/`PartID`
        //   truyá»n **tráº§n** â‡’ `BuildClause` **bá» im láº·ng** náº¿u ngÆ°á»i gá»i khĂ´ng tá»± thĂªm toĂ¡n tá»­ (lá»‡ #410).
        // â ï¸ Service cĂ³ `if (strDealerCodeConditionList == "=") strDealerCodeConditionList = "";` â€” chuáº©n hoĂ¡
        //   trÆ°á»ng há»£p mĂ£ Ä‘áº¡i lĂ½ rá»—ng; vĂ  ngay dÆ°á»›i lĂ  `strDealerCodeConditionList = strDealerCodeConditionList;`
        //   â€” **tá»± gĂ¡n chĂ­nh nĂ³, má»™t dĂ²ng CHáº¾T** náº±m trong thĂ¢n `if` khĂ´ng lĂ m gĂ¬ cáº£.
        // â ï¸ TĂªn tham sá»‘ nguá»“n viáº¿t SAI CHĂNH Táº¢ `strPartIDCondit**o**nList` (thiáº¿u `i`) vĂ  sai nháº¥t quĂ¡n qua **cáº£ ba**
        //   táº§ng â‡’ grep theo tĂªn Ä‘Ăºng chĂ­nh táº£ sáº½ TRÆ¯á»¢T. Giá»¯ nguyĂªn vÄƒn khi tra cá»©u.
        // đŸ“Œ Nguá»“n Ä‘á»c trĂªn **DB Main** (chĂº thĂ­ch *"láº¥y trĂªn main. vĂ¬ lĂ  nghiá»‡p vá»¥ chia sáº»"*), khĂ´ng pháº£i DB Ä‘áº¡i lĂ½.
        // ===== đŸ”´đŸ”´đŸ”´ #754 `SP_SharePartUpdate` (`BizCarSv.PartOrder.cs:5389-5553` md5 `17a22ab9`) =====
        // #420 Ä‘Ă£ port `SpSharePartGet` â‡’ vĂ²ng nĂ y Ä‘á»c hĂ m Sá»¬A vĂ  bá»• sung `PUT`, KHĂ”NG tĂ­nh mĂ n má»›i.
        // HĂ m khĂ´ng tá»± cháº¡y SQL (`_dbMain`/`_dbWH`/`_dbDealer` ghi = 0/0/0) â€” nĂ³ Ä‘iá»u phá»‘i **sĂ¡u** helper:
        //   `CheckExistSharePart` Â· `CheckSP_SharePartDetailEmpty` Â· `SPSharePartDetailDelete` Â·
        //   `CheckPartIDEmpty` Â· `CheckQuantityEmpty` Â· `SP_SharePartDetailCreate`.
        //
        // đŸ”´đŸ”´đŸ”´ **XOĂ Sáº CH CHI TIáº¾T CÅ¨ Rá»’I Má»I KIá»‚M Tá»ªNG DĂ’NG Má»I**
        //   Thá»© tá»± tháº­t trong hĂ m:
        //     1. `CheckSP_SharePartDetailEmpty(dtSharePartDetail)`      â† chá»‰ kiá»ƒm báº£ng gá»­i lĂªn **cĂ³ rá»—ng khĂ´ng**
        //     2. `**SPSharePartDetailDelete(strSharePartID)**`           â† **XOĂ TOĂ€N Bá»˜ chi tiáº¿t Ä‘ang cĂ³**
        //     3. `foreach (DataRow row in dtSharePartDetail.Rows)` â†’ `CheckPartIDEmpty` / `CheckQuantityEmpty` â† **má»›i kiá»ƒm**
        //     4. `SP_SharePartDetailCreate(...)`
        //   â‡’ DĂ²ng thá»© N há»ng (thiáº¿u `PartID` hoáº·c `QuantityShare`) thĂ¬ lĂºc nĂ©m lá»—i, **chi tiáº¿t cÅ© Ä‘Ă£ bá»‹ xoĂ¡ sáº¡ch**
        //     vĂ  N-1 dĂ²ng má»›i Ä‘Ă£ Ä‘Æ°á»£c chĂ¨n. Kiá»ƒm-sau-khi-phĂ¡ lĂ  thá»© tá»± sai vá» nguyĂªn táº¯c.
        //   âª **NHÆ¯NG TRANSACTION Cá»¨U ÄÆ¯á»¢C â€” vĂ  Ä‘iá»u Ä‘Ă³ pháº£i nĂ³i rĂµ, khĂ´ng Ä‘Æ°á»£c thá»•i phá»“ng**: hĂ m khai
        //     `bNeedTransaction_Main = true` / `bNeedTransaction_WH = true`, cĂ³ `BeginTransaction` cho cáº£ hai vĂ 
        //     `RollbackSafety` á»Ÿ **cáº£ `catch` láº«n `finally`** â‡’ trong váº­n hĂ nh hiá»‡n táº¡i, má»i thá»© Ä‘Æ°á»£c huá»· sáº¡ch.
        //   đŸ•“ **Vá»¡ khi nĂ o**: Ä‘Ăºng lĂºc ai Ä‘Ă³ Ä‘áº·t `bNeedTransaction_Main = false` â€” chĂ­nh xĂ¡c cĂ¡i Ä‘Ă£ xáº£y ra á»Ÿ
        //     `JDPowerTerm_Update` (#742), nÆ¡i guard háº­u-ghi máº¥t transaction vĂ  dá»¯ liá»‡u sai náº±m láº¡i vÄ©nh viá»…n.
        //     CĂ¹ng má»™t khuĂ´n "phĂ¡ trÆ°á»›c, kiá»ƒm sau", má»™t hĂ m cĂ²n transaction thĂ¬ lĂ nh, má»™t hĂ m máº¥t transaction thĂ¬ há»ng.
        //     â‡’ ÄĂ¢y lĂ  **rá»§i ro cĂ³ Ä‘iá»u kiá»‡n**, khĂ´ng pháº£i bug Ä‘ang xáº£y ra. Ghi Ä‘Ăºng má»©c Ä‘Ă³.
        //
        // đŸ”´đŸ”´ **HAI KIá»‚U CHá»® CHO CĂ™NG Má»˜T Cá»˜T, TRONG CĂ™NG Má»˜T VĂ’NG Láº¶P**:
        //     guard  : `row["**PartID**"]`      Â· `row["**QuantityShare**"]`
        //     insert : `row["**PARTID**"]`      Â· `row["**QUANTITYSHARE**"]` Â· `row["**REMARK**"]`
        //   `DataTable` máº·c Ä‘á»‹nh `CaseSensitive = false` nĂªn hĂ´m nay cáº£ hai Ä‘á»u Ä‘á»c trĂºng. NhÆ°ng DataSet nĂ y Ä‘áº¿n tá»«
        //   client qua `MyDSDecode`; **náº¿u** báº£ng Ä‘Æ°á»£c dá»±ng vá»›i `CaseSensitive = true` thĂ¬ **má»™t trong hai nhĂ³m nĂ©m
        //   `ArgumentException`** â€” vĂ  khĂ´ng nhĂ³m nĂ o lĂ  "Ä‘Ăºng" hÆ¡n nhĂ³m nĂ o. CĂ¡ch kiá»ƒm chá»©ng: log
        //   `dtSharePartDetail.CaseSensitive` khi nháº­n. DĂ¹ cháº¡y Ä‘Æ°á»£c, nĂ³ váº«n lĂ  báº±ng chá»©ng **hai khá»‘i Ä‘Æ°á»£c chĂ©p tá»«
        //   hai nguá»“n khĂ¡c nhau** (há» #744/#745: dáº¥u vĂ¢n tay chĂ©p khá»‘i).
        // đŸ”´ `SP_SharePartDetailCreate(**Convert.ToInt32(strSharePartID)**, â€¦)` â€” khĂ´ng kiá»ƒm rá»—ng trÆ°á»›c khi Ă©p kiá»ƒu;
        //   `Convert.ToInt32("")` nĂ©m `FormatException`, `Convert.ToInt32(null)` tráº£ 0 â‡’ chuá»—i rá»—ng vĂ  null cho ra
        //   **hai hĂ nh vi khĂ¡c nhau**, cáº£ hai Ä‘á»u khĂ´ng pháº£i cĂ¡i ngÆ°á»i dĂ¹ng muá»‘n.
        // âª Guard Ä‘áº¿m theo luáº­t #747: **3** helper `Check*` + 0 `Raise` trá»±c tiáº¿p. `CheckExistSharePart` cháº¡y **trÆ°á»›c**
        //   má»i thao tĂ¡c â‡’ sá»­a phiáº¿u khĂ´ng tá»“n táº¡i bá»‹ cháº·n Ä‘Ăºng chá»— (khĂ¡c `SerGroupRepairDelete` á»Ÿ #747).
        // đŸ“Œ Mini gá»™p master+chi tiáº¿t vĂ o **má»™t** báº£ng `SharePart` (má»—i dĂ²ng = má»™t phá»¥ tĂ¹ng cá»§a phiáº¿u), nĂªn `PUT` dÆ°á»›i Ä‘Ă¢y
        //   tĂ¡i hiá»‡n Ä‘Ăºng ngá»¯ nghÄ©a "thay toĂ n bá»™ danh sĂ¡ch" â€” nhÆ°ng **kiá»ƒm TRÆ¯á»C, xoĂ¡ SAU** (khĂ¡c biá»‡t CĂ“ CHá»¦ Ă).
        app.MapPut("/api/shareparts/{shareNo}", async (string shareNo, List<SharePartLineDto> lines, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var no = shareNo.Trim().ToUpperInvariant();
            var existing = await db.ShareParts.Where(x => x.OrgId == t.OrgId && x.ShareNo == no).ToListAsync();
            // Nguá»“n `CheckExistSharePart` cháº¡y Ä‘áº§u tiĂªn â€” giá»¯ nguyĂªn vá»‹ trĂ­ Ä‘Ă³.
            if (existing.Count == 0) return Results.NotFound(new { shareNo = no });
            // Nguá»“n `CheckSP_SharePartDetailEmpty`: báº£ng chi tiáº¿t gá»­i lĂªn khĂ´ng Ä‘Æ°á»£c rá»—ng.
            if (lines is null || lines.Count == 0) return Results.BadRequest(new { error = "Danh sĂ¡ch phá»¥ tĂ¹ng chia sáº» khĂ´ng Ä‘Æ°á»£c rá»—ng." });
            // đŸ“Œ KHĂC NGUá»’N CĂ“ CHá»¦ Ă: nguá»“n xoĂ¡ háº¿t rá»“i má»›i kiá»ƒm tá»«ng dĂ²ng; á»Ÿ Ä‘Ă¢y kiá»ƒm trá»n TRÆ¯á»C khi xoĂ¡.
            for (var i = 0; i < lines.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i].PartCode))   // DTO SharePartLineDto da co san (#420)
                    return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ phá»¥ tĂ¹ng.", line = i + 1 });
                if (lines[i].QuantityShare <= 0)
                    return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng chia sáº» pháº£i > 0.", line = i + 1 });
            }
            var head = existing[0];
            db.ShareParts.RemoveRange(existing);
            foreach (var l in lines)
                db.ShareParts.Add(new SharePart
                {
                    OrgId = t.OrgId, ShareNo = no, DealerCode = head.DealerCode,
                    PartCode = l.PartCode!.Trim().ToUpperInvariant(), QuantityShare = l.QuantityShare,
                    Remark = l.Remark, Status = head.Status, FlagLatest = "1",
                    // #1121 Sá»¬A BUG: nguá»“n `SP_SharePartDetailCreate` (gá»i tá»« `UpdateSharePart`) ghi Cáº¢
                    // `CreatedBy` LáºªN `LogLUBy` = `strPartnerUserCode` (actor server) â€” port cÅ© hard-code
                    // `LogLUBy = "api"` vĂ  bá» sĂ³t `CreatedBy` hoĂ n toĂ n.
                    CreatedBy = (partnerUserCode ?? "system").Trim(),
                    LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                });
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                shareNo = no, replaced = existing.Count, inserted = lines.Count,
                sourceDeletesBeforeValidating = "nguon goi SPSharePartDetailDelete TRUOC roi moi CheckPartIDEmpty/CheckQuantityEmpty trong vong lap => phai co transaction moi khong mat du lieu",
                sourceSafeOnlyBecauseTransaction = "bNeedTransaction_Main/_WH = true + RollbackSafety o ca catch lan finally; neu ai do dat false (nhu JDPowerTerm_Update #742) thi mat sach chi tiet cu",
                sourceMixesColumnNameCasing = "guard doc row[PartID]/row[QuantityShare] con insert doc row[PARTID]/row[QUANTITYSHARE]/row[REMARK] â€” chay duoc vi DataTable.CaseSensitive mac dinh false",
                sourceConvertToInt32WithoutGuard = "Convert.ToInt32(strSharePartID) khong kiem rong: chuoi rong nem FormatException, null tra 0",
            });
        }).RequireAuthorization();

        app.MapGet("/api/shareparts", async (AppDbContext db, ITenantContext t, string? dealer, string? part,
            string? status, string? shareNo, string? partCode, string? partName, string? createdBy,
            DateTime? createdDate, bool? includeZeroShare, string? dealerScope) =>
        {
            var query = db.ShareParts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) query = query.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(part)) query = query.Where(x => x.PartCode.Contains(part!.ToUpper()) || (x.PartName != null && x.PartName.Contains(part!)));
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status);
            // #420 cĂ¡c bá»™ lá»c cá»§a SpSharePartGet mĂ  báº£n #267 chÆ°a cĂ³:
            if (!string.IsNullOrWhiteSpace(shareNo)) query = query.Where(x => x.ShareNo == shareNo);
            // mĂ£ vĂ  tĂªn phá»¥ tĂ¹ng: nguá»“n dá»±ng `like %x%` á»Ÿ Táº¦NG SERVICE â‡’ chá»©a, khĂ´ng pháº£i báº±ng.
            if (!string.IsNullOrWhiteSpace(partCode)) query = query.Where(x => x.PartCode.Contains(partCode!));
            if (!string.IsNullOrWhiteSpace(partName)) query = query.Where(x => x.PartName != null && x.PartName.Contains(partName!));
            if (!string.IsNullOrWhiteSpace(createdBy)) query = query.Where(x => x.CreatedBy == createdBy);
            // #1548 Â§12: nguá»“n `SpSharePartGet` lá»c `ssp.CreatedDate` (KHĂ”NG pháº£i CreatedAt quy Æ°á»›c Mini).
            if (createdDate.HasValue) query = query.Where(x => x.CreatedDate != null && x.CreatedDate.Value.Date == createdDate.Value.Date);
            // đŸ”´ Nguá»“n lá»c QuantityShare > 0 á»Ÿ pháº§n chi tiáº¿t â€” máº·c Ä‘á»‹nh giá»¯ Ä‘Ăºng váº­y.
            var keepZero = includeZeroShare ?? false;
            if (!keepZero) query = query.Where(x => x.QuantityShare > 0);

            var items = await query.OrderByDescending(x => x.Id).Take(500)
                // #267 Â§12: cá»™t bá»• sung cĂ³ máº·t á»Ÿ Cáº¢ GET láº«n POST
                .Select(x => new { x.ShareNo, x.DealerCode, x.PartCode, x.PartName, x.Unit, x.InStock, x.MinQuantity,
                    x.QuantityShare, x.QuantityShareRequested, x.FlagLatest, x.Remark, x.Note, x.Status,
                    x.CreatedBy, x.LogLUDateTime, x.LogLUBy, createdAt = x.CreatedAt.ToString("yyyy-MM-dd"),   // #1355 Â§12
                    createdDate = x.CreatedDate != null ? x.CreatedDate.Value.ToString("yyyy-MM-dd") : null,   // #1548 Â§12
                    // #420 Cá»™t SOPrice cá»§a nguá»“n lĂ  sá»‘ 0 VIáº¾T Cá»¨NG trong SQL â€” tráº£ Ä‘Ăºng váº­y, kĂ¨m ghi chĂº.
                    soPrice = 0.0m }).ToListAsync();

            var zeroShareHidden = keepZero ? 0
                : await db.ShareParts.CountAsync(x => x.OrgId == t.OrgId && x.QuantityShare <= 0
                    && (string.IsNullOrWhiteSpace(dealer) || x.DealerCode == dealer));

            return Results.Ok(new
            {
                count = items.Count,
                dealerFilterAppliedTwiceNote = "Nguá»“n dĂ¹ng CĂ™NG tham sá»‘ Ä‘áº¡i lĂ½ cho HAI má»‡nh Ä‘á» khĂ¡c nghÄ©a: "
                    + "ssp.DealerCode (Ä‘áº¡i lĂ½ ÄÄ‚NG phiáº¿u) vĂ  smp.DealerCode (Ä‘áº¡i lĂ½ sá»Ÿ há»¯u báº£n ghi DANH Má»¤C phá»¥ "
                    + "tĂ¹ng). Lá»c 'Ä‘áº¡i lĂ½ X' Ä‘Ă²i Cáº¢ HAI thuá»™c X â‡’ náº¿u danh má»¥c do Ä‘Æ¡n vá»‹ khĂ¡c quáº£n lĂ½ thĂ¬ tráº£ "
                    + "Rá»–NG, trĂ´ng y há»‡t 'Ä‘áº¡i lĂ½ nĂ y khĂ´ng chia sáº» gĂ¬'. MiniHTC chá»‰ lá»c theo Ä‘áº¡i lĂ½ ÄÄ‚NG.",
                soPriceNote = "Cá»™t SOPrice lĂ  0.0 viáº¿t cá»©ng trong SQL nguá»“n â€” lÆ°á»›i hiá»ƒn thá»‹ má»™t cá»™t giĂ¡ LUĂ”N "
                    + "báº±ng 0 á»Ÿ má»i dĂ²ng. KhĂ´ng pháº£i dá»¯ liá»‡u.",
                stockBalanceJoinNote = "LEFT JOIN vwSer_inv_stockbalancebypart CHá»ˆ ná»‘i theo partid, THIáº¾U Ä‘iá»u "
                    + "kiá»‡n Ä‘áº¡i lĂ½ trong khi má»i join khĂ¡c cĂ¹ng cĂ¢u Ä‘á»u cĂ³ â‡’ InStockQuantity cĂ³ thá»ƒ khĂ´ng phĂ¢n "
                    + "biá»‡t Ä‘áº¡i lĂ½. Báº¤T Äá»I Xá»¨NG Cáº¦N XĂC MINH (khĂ´ng Ä‘á»c Ä‘Æ°á»£c Ä‘á»‹nh nghÄ©a khung nhĂ¬n tá»« cĂ¢y nguá»“n).",
                zeroShareHidden,
                zeroShareNote = "Nguá»“n lá»c sspd.QuantityShare > 0 â‡’ dĂ²ng sá»‘ lÆ°á»£ng 0 KHĂ”NG hiá»‡n. MĂ  theo #267, "
                    + "gá»­i 0 nghÄ©a lĂ  'thĂ´i chia sáº»' â‡’ ghi 0 rá»“i thĂ¬ khĂ´ng Ä‘á»c láº¡i Ä‘Æ°á»£c, chá»‰ biáº¿t qua viá»‡c nĂ³ "
                    + "biáº¿n máº¥t. Truyá»n includeZeroShare=true Ä‘á»ƒ xem cáº£ cĂ¡c dĂ²ng Ä‘Ă³.",
                misspelledParamNote = "Tham sá»‘ nguá»“n viáº¿t sai chĂ­nh táº£ strPartIDConditonList (thiáº¿u i) vĂ  sai "
                    + "NHáº¤T QUĂN qua cáº£ ba táº§ng â‡’ grep theo tĂªn Ä‘Ăºng chĂ­nh táº£ sáº½ TRÆ¯á»¢T.",
                dbNote = "Nguá»“n Ä‘á»c trĂªn DB Main (chĂº thĂ­ch: láº¥y trĂªn main, vĂ¬ lĂ  nghiá»‡p vá»¥ chia sáº»).",
                items,
            });
        }).RequireAuthorization();


        // đŸ”´ #267 ÄÄ‚NG CHIA Sáºº PHá»¤ TĂ™NG â€” port 1:1 `SP_SharePartCreate` + `FrmSharePart.btnShare_Click`.
        //
        // ===== LUáº¬T TRáº¦N CHIA Sáºº (thá»© port cÅ© THIáº¾U Háº²N) =====
        //   `SoLuongDcChiaSe     = InStock âˆ’ MinQuantity`      (tá»“n hiá»‡n cĂ³ TRá»ª tá»“n tá»‘i thiá»ƒu)
        //   `SoLuongChiaSeThucTe = CASE`
        //       `WHEN yĂªu-cáº§u >= tráº§n AND tráº§n    >= 0 THEN tráº§n`
        //       `WHEN yĂªu-cáº§u <  tráº§n AND yĂªu-cáº§u >= 0 THEN yĂªu-cáº§u`
        //       `ELSE 0`
        //   â‡’ Ä‘áº¡i lĂ½ **khĂ´ng Ä‘Æ°á»£c chia sáº» pháº§n tá»“n tá»‘i thiá»ƒu**; tá»“n Ä‘Ă£ dÆ°á»›i má»©c tá»‘i thiá»ƒu (tráº§n Ă¢m) â‡’ chia sáº» = 0.
        //   Nguá»“n KHĂ”NG tin sá»‘ client gá»­i: sau khi `InsertHuge` nĂ³ cĂ²n `UPDATE â€¦ SET QuantityShare =`
        //   `SoLuongChiaSeThucTe` Ä‘Ă¨ lĂªn. Port lĂ m Ä‘Ăºng váº­y: **káº¹p á»Ÿ server**, giá»¯ sá»‘ gá»‘c á»Ÿ `QuantityShareRequested`.
        //
        // â ï¸ Form CĂ’N cháº·n trÆ°á»›c á»Ÿ client (`FrmSharePart.cs:243`): `if (checksl <= slt - slttt || checksl == 0)`
        //    ngÆ°á»£c láº¡i bĂ¡o **"Sá»‘ lÆ°á»£ng chia sáº» vÆ°á»£t quĂ¡ quy Ä‘á»‹nh!"** â€” giá»¯ NGUYĂN VÄ‚N cĂ¢u nĂ y. LÆ°u Ă½ `== 0` Ä‘Æ°á»£c
        //    cho qua: gá»­i 0 nghÄ©a lĂ  **thĂ´i chia sáº»** phá»¥ tĂ¹ng Ä‘Ă³, KHĂ”NG pháº£i lá»—i.
        //    â‡’ bá» hai guard cÅ© `QuantityShare <= 0` vĂ  `QuantityShare > InStock`: cáº£ hai Ä‘á»u SAI so vá»›i nguá»“n
        //      (nguá»“n cho 0, vĂ  tráº§n lĂ  `InStock âˆ’ MinQuantity` chá»© khĂ´ng pháº£i `InStock`).
        //
        // ===== LUáº¬T "Báº¢N Má»I THAY Báº¢N CÅ¨" =====
        //   Nguá»“n xoĂ¡ má»i báº£n ghi cÅ© CĂ™NG Äáº I LĂ khĂ¡c `SharePartID` vá»«a táº¡o (`delete t from SP_SharePart t inner`
        //   `join #tbl_..._Filter f` â€¦), vĂ  ghi `FlagLatest = Flag.Active` cho báº£n má»›i â‡’ **má»—i Ä‘áº¡i lĂ½ chá»‰ cĂ³ Má»˜T
        //   Ä‘á»£t chia sáº» Ä‘ang hiá»‡u lá»±c**. VĂ¬ váº­y POST nháº­n Cáº¢ DANH SĂCH (`Lines`) trong má»™t láº§n â€” gá»­i tá»«ng phá»¥ tĂ¹ng
        //   má»™t sáº½ xoĂ¡ máº¥t phá»¥ tĂ¹ng gá»­i trÆ°á»›c, Ä‘Ăºng nhÆ° nguá»“n.
        //
        // â˜ ï¸ BáºªY CODE CHáº¾T ÄĂƒ TRĂNH: region "Save on DB old" dá»±ng chuá»—i `strSql_SaveOnDB_01` chá»©a
        //   `DELETE FROM SP_SharePart_Detail;` / `DELETE FROM SP_SharePart;` **KHĂ”NG CĂ“ WHERE** (xoĂ¡ sáº¡ch báº£ng).
        //   Chuá»—i Ä‘Ă³ **dá»±ng xong rá»“i vá»©t â€” khĂ´ng hĂ m Exec* nĂ o nháº­n nĂ³**. Báº£n CHáº Y lĂ  `strSql_SaveOnDB`, Ä‘Ă£
        //   thĂªm `where SharePartID <> @â€¦ and DealerCode = @â€¦`. Port theo block cháº¿t = viáº¿t API xoĂ¡ sáº¡ch báº£ng.
        //   (Hai block cĂ²n khĂ¡c nhau á»Ÿ CASE: báº£n cháº¡y thĂªm `AND tráº§n >= 0` / `and yĂªu-cáº§u >= 0`.)
        //
        // đŸ“Œ Ná»¢: nguá»“n `ExecNonQuery` **hai láº§n** â€” `_dbMain` rá»“i `_dbWH` (ghi kĂ©p Main/WH). MiniHTC má»™t DB.
        //
        // ===== âªđŸ”´ #831 (TRáº¢ Ná»¢ #828) Bá»N "THAM Sá» CHáº¾T" â€” HAI CĂI LĂ€ **CHá»¦ Ă Báº¢O Máº¬T**, HAI CĂI LĂ€ TĂ€N DÆ¯ =====
        // `SP_SharePartCreate` (`PartOrder.cs:4702-5388` md5 `d57bca58`, 654 dĂ²ng). **BÆ¯á»C 3B**: md5 trĂªn mĂ¡y 150
        // = `d57bca58` **KHá»P**. #828 Ä‘áº¿m **bá»‘n** tham sá»‘ chá»¯ kĂ½ khĂ´ng xuáº¥t hiá»‡n trong thĂ¢n:
        //   `strCreatedDate` Â· `strCreatedBy` Â· `strPartID` Â· `strQuantityShare`.
        // Äá»c thĂ¢n má»›i tháº¥y **hai loáº¡i khĂ¡c háº³n nhau**:
        //
        // âª **HAI CĂI Äáº¦U LĂ€ THIáº¾T Káº¾ ÄĂNG â€” NGUá»’N KHĂ”NG TIN CLIENT** (nguyĂªn vÄƒn):
        //     `string strTDate = dtimeSys.ToString("yyyy-MM-dd HH:mm:ss");`  â† `dtimeSys = DateTime.Now` (giá» **mĂ¡y chá»§**)
        //     `strFN = "CreatedDate"; drMaster[strFN] = **strTDate**;`
        //     `strFN = "CreatedBy";   drMaster[strFN] = **strPartnerUserCode**;`  â† láº¥y tá»« **phiĂªn WS**
        //   â‡’ `strCreatedBy`/`strCreatedDate` client gá»­i lĂªn bá»‹ **cá»‘ Ă½ bá» qua**: ngÆ°á»i táº¡o vĂ  ngĂ y táº¡o **do mĂ¡y chá»§
        //     quyáº¿t Ä‘á»‹nh**. ÄĂ¢y lĂ  chá»— nguá»“n **lĂ m ÄĂNG** â€” cĂ¹ng loáº¡i vá»›i viá»‡c Mini "káº¹p sá»‘ lÆ°á»£ng á»Ÿ server" Ä‘Ă£ ghi trĂªn.
        //   đŸ“Œ â‡’ **Äiá»u chá»‰nh cĂ¡ch Ä‘á»c #828**: "tham sá»‘ cháº¿t" **khĂ´ng máº·c nhiĂªn lĂ  lá»—i**; hai trong bá»‘n ca á»Ÿ hĂ m nĂ y lĂ 
        //     **biá»‡n phĂ¡p báº£o máº­t**. TrÆ°á»›c khi bĂ¡o, pháº£i há»i: *giĂ¡ trá»‹ Ä‘Ă³ Ä‘Æ°á»£c láº¥y tá»« nguá»“n nĂ o thay tháº¿?*
        //
        // đŸ”´ **HAI CĂI SAU Má»I LĂ€ TĂ€N DÆ¯**: `strPartID` vĂ  `strQuantityShare` â€” dá»¯ liá»‡u tháº­t náº±m trá»n trong
        //   `DataSet dsSPDetail` (Ä‘Ăºng nhÆ° khá»‘i port á»Ÿ trĂªn Ä‘Ă£ nháº­n ra: *"nguá»“n luĂ´n gá»­i cáº£ báº£ng chi tiáº¿t"*).
        //   â‡’ Client gá»­i hai tham sá»‘ Ä‘Ă³ mĂ  **khĂ´ng** gá»­i `dsSPDetail` thĂ¬ **khĂ´ng táº¡o gĂ¬** â€” vĂ  khĂ´ng cĂ³ lá»—i nĂ o bĂ¡o láº¡i.
        // âª HĂ m **cĂ³** RBAC: `DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(strPartnerUserCode);` cĂ¹ng **2**
        //   `CMyException.Raise` â‡’ khĂ´ng thuá»™c nhĂ³m "khĂ´ng guard".
        app.MapPost("/api/shareparts", async (SharePartDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });

            // Má»™t dĂ²ng pháº³ng (tÆ°Æ¡ng thĂ­ch ngÆ°á»£c) HOáº¶C cáº£ danh sĂ¡ch â€” nguá»“n luĂ´n gá»­i cáº£ báº£ng chi tiáº¿t.
            var lines = dto.Lines is { Count: > 0 }
                ? dto.Lines
                : new List<SharePartLineDto> { new(dto.PartCode, dto.PartName, dto.Unit, dto.InStock, dto.QuantityShare, dto.MinQuantity, dto.Remark) };
            if (lines.Any(l => string.IsNullOrWhiteSpace(l.PartCode))) return Results.BadRequest(new { error = "ChÆ°a chá»n phá»¥ tĂ¹ng." });

            // TrĂ¹ng phá»¥ tĂ¹ng trong má»™t Ä‘á»£t: nguá»“n nĂ©m SP_SharePart_Create_DuplicateKeyDetail (khoĂ¡ "|PartID|").
            var dupe = lines.GroupBy(l => l.PartCode.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe is not null) return Results.BadRequest(new { error = "Phá»¥ tĂ¹ng bá»‹ láº·p trong danh sĂ¡ch chia sáº»: " + dupe.Key });

            var dealer = dto.DealerCode.Trim().ToUpperInvariant();
            var no = "SP" + DateTime.Now.ToString("yyMMddHHmmss");
            var now = DateTime.Now;
            var rows = new List<SharePart>();

            foreach (var l in lines)
            {
                var code = l.PartCode.Trim().ToUpperInvariant();
                // Tá»“n / tá»“n tá»‘i thiá»ƒu láº¥y tá»« DANH Má»¤C PHá»¤ TĂ™NG khi cĂ³ â€” nguá»“n tĂ­nh SLC tá»« Ser_Inv_PartInstance
                //   vĂ  MinQuantity tá»« Ser_Mst_Part, KHĂ”NG láº¥y sá»‘ client gá»­i. KhĂ´ng cĂ³ trong danh má»¥c thĂ¬ má»›i dĂ¹ng
                //   sá»‘ client gá»­i (MiniHTC chÆ°a port táº§ng partInstance â€” Ä‘Ă£ ghi ná»£).
                var mp = await db.ServiceParts.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PartCode == code);
                var inStock = mp?.Quantity ?? l.InStock;
                var minQty = mp?.MinQuantity ?? l.MinQuantity;
                var room = inStock - minQty;              // SoLuongDcChiaSe
                var req = l.QuantityShare;

                // Cháº·n phĂ­a client cá»§a nguá»“n â€” giá»¯ nguyĂªn vÄƒn cĂ¢u thĂ´ng bĂ¡o.
                if (!(req <= room || req == 0))
                    return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng chia sáº» vÆ°á»£t quĂ¡ quy Ä‘á»‹nh!", partCode = code });

                // Káº¹p phĂ­a server (CASE cá»§a nguá»“n) â€” váº«n cháº¡y dĂ¹ guard trĂªn Ä‘Ă£ qua, Ä‘Ăºng nhÆ° nguá»“n lĂ m hai lá»›p.
                var actual = (req >= room && room >= 0) ? room
                           : (req < room && req >= 0) ? req
                           : 0m;

                rows.Add(new SharePart
                {
                    OrgId = t.OrgId, ShareNo = no, DealerCode = dealer, PartCode = code,
                    PartName = l.PartName ?? mp?.PartName, Unit = l.Unit ?? mp?.Unit,
                    InStock = inStock, MinQuantity = minQty,
                    QuantityShareRequested = req, QuantityShare = actual,
                    Remark = l.Remark, Note = dto.Note, Status = "Open", FlagLatest = "1",
                    // #1548 Â§12: nguá»“n `SP_SharePartCreate` ghi `CreatedDate = strTDate` (thá»i Ä‘iá»ƒm hiá»‡n táº¡i),
                    //   KHĂ”NG dĂ¹ng tham sá»‘ `strCreatedDate` client gá»­i (tham sá»‘ Ä‘Ă³ bá»‹ Lá»œ). Port 1:1: ghi `now`.
                    CreatedDate = now,
                    CreatedBy = (partnerUserCode ?? "system").Trim(), LogLUDateTime = now, LogLUBy = (partnerUserCode ?? "system").Trim(),
                });
            }

            // Báº£n má»›i THAY báº£n cÅ©: nguá»“n XOĂ háº³n cĂ¡c báº£n ghi cÅ© cá»§a chĂ­nh Ä‘áº¡i lĂ½ Ä‘Ă³ (khĂ´ng pháº£i chá»‰ háº¡ cá»).
            var old = await db.ShareParts.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.ShareNo != no).ToListAsync();
            if (old.Count > 0) db.ShareParts.RemoveRange(old);

            db.ShareParts.AddRange(rows);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                shareNo = no, replaced = old.Count,
                items = rows.Select(x => new { x.PartCode, requested = x.QuantityShareRequested, shared = x.QuantityShare, room = x.InStock - x.MinQuantity }),
            });
        }).RequireAuthorization();


        // ÄĂ³ng tin chia sáº» (Open -> Closed).
        app.MapPost("/api/shareparts/{no}/close", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var x = await db.ShareParts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.ShareNo == no);
            if (x is null) return Results.NotFound(new { no });
            if (x.Status == "Closed") return Results.BadRequest(new { error = "Tin chia sáº» Ä‘Ă£ Ä‘Ă³ng." });
            x.Status = "Closed"; await db.SaveChangesAsync();
            return Results.Ok(new { x.ShareNo, status = x.Status });
        }).RequireAuthorization();


        // ===== ThĂ´ng bĂ¡o ká»¹ thuáº­t (Bulletin â€” port 1:1 FrmBulletinHTCCreate/Modify/Search, TCMotor) =====
        app.MapGet("/api/bulletins", async (AppDbContext db, ITenantContext t, string? q, string? part, string? active) =>
        {
            var query = db.Bulletins.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.BulletinNo.Contains(q!) || (x.Remark != null && x.Remark.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(part)) query = query.Where(x => x.PartCode == part);
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.BulletinNo, x.BulletinNoHMC, x.Remark, x.PartCode, x.PartName, x.SerCode, x.SerName, x.FileNameAttachment, x.FileAttachment, x.FlagActive, x.CreateDate, x.UserCreate,   // #377 Â§12
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt,   // #1317 Â§12
                vins = db.BulletinVins.Count(v => v.OrgId == t.OrgId && v.BulletinNo == x.BulletinNo),
                dateExpired = x.DateExpired.HasValue ? x.DateExpired.Value.ToString("yyyy-MM-dd") : ""
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/bulletins", (BulletinDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) => BulletinSave(dto, db, t, partnerUserCode, true)).RequireAuthorization();

        app.MapPut("/api/bulletins/{no}", (string no, BulletinDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
            BulletinSave(dto with { BulletinNo = no }, db, t, partnerUserCode, false)).RequireAuthorization();


        // Chi tiáº¿t má»™t báº£n tin: dá»‹ch vá»¥/phá»¥ tĂ¹ng liĂªn quan + danh sĂ¡ch VIN Ă¡p dá»¥ng kĂ¨m tráº¡ng thĂ¡i tá»«ng xe.
        // ===== đŸ”´ #377 THĂ”NG BĂO Ká»¸ THUáº¬T ĂP CHO Má»˜T XE (`Blt_Bulletin_Get_byVin_ForTab`, `Bulletin.cs:4145`) =====
        // MĂ n Tab tra thĂ´ng bĂ¡o ká»¹ thuáº­t theo **VIN**: lá»c trĂªn báº£ng ná»‘i `Btl_Bulletin_VIN` rá»“i láº¥y thĂ´ng bĂ¡o.
        //
        // đŸ”´ **MĂƒ TEST Lá»ŒT LĂN Báº¢N CHáº Y THáº¬T** â€” cá»™t `FileAttachment` Ä‘Æ°á»£c láº¥y báº±ng:
        //   `(select top 1 t.FileAttachment from Btl_Bulletin t where t.BulletinNo = 'TEST201911')`
        //   Truy váº¥n con nĂ y **KHĂ”NG tÆ°Æ¡ng quan vá»›i dĂ²ng nĂ o cáº£**: má»i thĂ´ng bĂ¡o tráº£ vá» Ä‘á»u nháº­n tá»‡p Ä‘Ă­nh kĂ¨m
        //   cá»§a **má»™t báº£n ghi TEST**. Náº¿u báº£n ghi Ä‘Ă³ khĂ´ng tá»“n táº¡i thĂ¬ cá»™t luĂ´n NULL.
        //   đŸ“Œ CĂ³ máº·t á»Ÿ **cáº£ ba cĂ¢y nguá»“n** (laptop `.V2`, 150 `.Release`, vĂ  cáº£ `V20` cÅ©) â‡’ tá»“n táº¡i nhiá»u nÄƒm,
        //     khĂ´ng pháº£i sÆ¡ suáº¥t má»›i. MiniHTC **khĂ´ng tĂ¡i hiá»‡n**: tráº£ Ä‘Ăºng tá»‡p cá»§a tá»«ng thĂ´ng bĂ¡o vĂ  báº­t cá».
        // đŸ”´ **Cá»˜T Láº¶P TRONG DANH SĂCH SELECT**: `bb.CreateDate` xuáº¥t hiá»‡n **HAI Láº¦N** trong cĂ¹ng cĂ¢u select
        //   (kĂ¨m `bb.UserCreate` / `bb.CreatedBy` lĂ  hai cá»™t ngÆ°á»i táº¡o khĂ¡c nhau) â‡’ ADO tráº£ vá» `CreateDate` vĂ 
        //   `CreateDate1`. Ai map theo chá»‰ sá»‘ cá»™t sáº½ lá»‡ch.
        // â ï¸ **TRá»˜N BAKE + PARAM trĂªn CĂ™NG má»™t token** (lá»‡ `[BAKE-PARAM-MIX]`): `@strIsActive` vá»«a Ä‘Æ°á»£c
        //   `BuildClauseConditionSingle` Ä‘Äƒng kĂ½ lĂ m **tham sá»‘**, vá»«a bá»‹ `StringUtils.Replace` **thay tháº³ng báº±ng
        //   giĂ¡ trá»‹ thĂ´, KHĂ”NG bá»c nhĂ¡y**. Replace cháº¡y trÆ°á»›c nĂªn tham sá»‘ thĂ nh vĂ´ dá»¥ng, vĂ  giĂ¡ trá»‹ Ä‘Æ°á»£c ghĂ©p
        //   trá»±c tiáº¿p vĂ o SQL. Port dĂ¹ng tham sá»‘ tháº­t.
        // â ï¸ `Status` cá»§a dĂ²ng VIN: `isnull(bv.Status, 'P')` â‡’ trá»‘ng hiá»ƒu lĂ  **P** (chá» xá»­ lĂ½).
        // â ï¸ Bá»™ lá»c VIN/Ä‘áº¡i lĂ½/tráº¡ng thĂ¡i Ä‘á»u lĂ  **DANH SĂCH ngÄƒn cĂ¡ch `|`** (`BuildClauseConditionList`).
        // ===== đŸ”´ #379 Háº N THANH TOĂN Cá»ŒC = NGĂ€Y LĂ€M VIá»†C **T+N**, KHĂ”NG PHáº¢I Cá»˜NG NGĂ€Y THÆ¯á»œNG =====
        // Nguá»“n: `BizHTC.Order.cs:1773` + `BizHTC.MasterData.cs:2276` gá»i
        //   `myUtils_GetParamsRaw(TConst.HTCParamCode.Calendar_DepositDuty_DayT)` láº¥y N, rá»“i dĂ¹ng
        //   `mySql_GetClauseSelect_Mst_Calendar_GetForDayT()` (`BizHTC.Common.cs:959`) Ä‘á»ƒ tra lá»‹ch:
        //     1. lá»c `Mst_Calendar` `CalendarType = 'WorkingDay'` **vĂ ** `StatusValue = 0`, `Date >= hĂ´m nay`,
        //        Ä‘Ă¡nh sá»‘ tuáº§n tá»± báº±ng `identity(bigint, 0, 1)` â‡’ **chá»‰ ngĂ y LĂ€M VIá»†C má»›i cĂ³ sá»‘ thá»© tá»±**;
        //     2. tá»± ná»‘i `t.MyIdxSeq + @nDayT = t1.MyIdxSeq` â‡’ ngĂ y lĂ m viá»‡c **thá»© N ká»ƒ tá»«** ngĂ y Ä‘ang xĂ©t;
        //     3. `update osod set DepositDutyEndDate = mcDayT.DateDayT ... on osod.ApprovedDate = mcDayT.Date`.
        //   â‡’ Cá»™ng N **ngĂ y lá»‹ch** lĂ  SAI: N á»Ÿ Ä‘Ă¢y Ä‘áº¿m **ngĂ y lĂ m viá»‡c**, nháº£y qua má»i ngĂ y nghá»‰.
        //
        // đŸ”´ `StatusValue = 0` **nghÄ©a lĂ  NGĂ€Y LĂ€M VIá»†C** (chĂº thĂ­ch nguá»“n `-- Only WorkingDay`) â€” trá»±c giĂ¡c
        //   dá»… hiá»ƒu ngÆ°á»£c thĂ nh 'tráº¡ng thĂ¡i rá»—ng/chÆ°a set'. KhĂ¡c 0 = ngĂ y nghá»‰.
        // đŸ”´ **Báº¢NG Lá»CH Lá»ŒC Tá»ª HĂ”M NAY**, khĂ´ng pháº£i tá»« `ApprovedDate`: `and mcal.Date >= @strMCALDate_From`
        //   vá»›i `@strMCALDate_From = DateTime.Now`. â‡’ ÄÆ¡n cĂ³ `ApprovedDate` **trong QUĂ KHá»¨** khĂ´ng khá»›p dĂ²ng
        //   nĂ o, `left join` tráº£ NULL vĂ  cĂ¢u `update` **ghi NULL Ä‘Ă¨ lĂªn háº¡n cá»c Ä‘ang cĂ³** â€” lÆ°u láº¡i má»™t Ä‘Æ¡n cÅ©
        //   lĂ  **xoĂ¡ tráº¯ng háº¡n thanh toĂ¡n cá»c** cá»§a nĂ³ mĂ  khĂ´ng bĂ¡o gĂ¬.
        // đŸ”´ `myUtils_GetParamsRaw` (`Common.cs:648`) Ä‘á»c `Mst_Param` báº±ng `top 1` khĂ´ng `order by` rá»“i tráº£
        //   `Rows[0][0]` **khĂ´ng kiá»ƒm `Rows.Count`** â‡’ thiáº¿u báº£n ghi tham sá»‘ thĂ¬ **NĂ‰M Lá»–I CHá»ˆ Sá»**, khĂ´ng pháº£i
        //   tráº£ rá»—ng; lá»—i hiá»‡n ra ráº¥t xa nÆ¡i thá»±c sá»± sai (thiáº¿u cáº¥u hĂ¬nh).
        // â ï¸ CĂ¢u `update` Ä‘áº·t `with (nolock)` **trĂªn chĂ­nh báº£ng bá»‹ GHI** (`Ord_SalesOrderDetail`).
        // ===== đŸ”´ #380 Tá»’N KHO PHá»¤ TĂ™NG LĂ€ Sá» **TĂNH**, KHĂ”NG PHáº¢I Sá» **LÆ¯U** =====
        // đŸ†• TĂ¬m ra báº±ng sweep #313 `_audit/sweep_stored_vs_derived.js` cháº¡y trĂªn **Cáº¢ HAI** cĂ¢y nguá»“n
        //   (TCMotor CarSv + 2010.HTC BizHTC) â€” sweep tá»± cáº£nh bĂ¡o pháº£i quĂ©t má»i cĂ¢y, vĂ¬ cá»™t cá»§a há»‡ khĂ´ng
        //   Ä‘Æ°á»£c truyá»n vĂ o sáº½ trĂ´ng nhÆ° 'dáº«n xuáº¥t' má»™t cĂ¡ch giáº£ táº¡o.
        //
        // Kiá»ƒm chá»©ng tay: trong toĂ n bá»™ file Sá»NG cá»§a nguá»“n, `InventoryQuantity` **KHĂ”NG cĂ³ má»™t chá»— ghi nĂ o**
        // (0 hit cho `[\"InventoryQuantity\"]` / `alColumnEffective`); nĂ³ luĂ´n lĂ  **alias tĂ­nh lĂºc Ä‘á»c**.
        //
        // đŸ”´ **HAI CĂ”NG THá»¨C KHĂC NHAU cho cĂ¹ng má»™t tĂªn cá»™t**:
        //   Â· `Appointment.cs:1323` Â· `Appointment.cs:2299` Â· `Service.RO.cs:362`
        //       `(isnull(sb.TotalInStock,0) + isnull(sb.TotalInShipment,0))` = **tá»“n kho + hĂ ng Ä‘ang vá»**
        //   Â· `PartOrder.cs:4415`
        //       `(isnull(sb.TotalInStock,0))` = **CHá»ˆ tá»“n kho**
        //   â‡’ MĂ n Ä‘áº·t hĂ ng nhĂ¬n tháº¥y con sá»‘ **nhá» hÆ¡n** mĂ n háº¹n/lá»‡nh sá»­a chá»¯a trĂªn cĂ¹ng má»™t mĂ£ phá»¥ tĂ¹ng.
        //     ÄĂ¢y lĂ  chá»§ Ä‘Ă­ch (Ä‘áº·t hĂ ng khĂ´ng Ä‘Æ°á»£c tĂ­nh hĂ ng chÆ°a vá»), nĂªn **khĂ´ng há»£p nháº¥t hai cĂ´ng thá»©c**.
        // â ï¸ MiniHTC chÆ°a mĂ´ hĂ¬nh hoĂ¡ 'hĂ ng Ä‘ang vá»' â‡’ tráº£ `inShipment = null` vĂ  báº­t cá», thay vĂ¬ bá»‹a sá»‘ 0.
        // ===== đŸ”´đŸ”´đŸ”´ #887 â€” `Ser_Mst_Part_Get01` (tĂ¬m phá»¥ tĂ¹ng nĂ¢ng cao, LIVE cáº£ hai cĂ¢y) â€” **1431/`2800 (51,1%)**
        // `BizCarSv.Service.cs:18621` (394 dĂ²ng), LIVE. **3B khá»›p cáº£ hai cĂ¢y**. HĂ ng Ä‘á»£i **29** (#874 Ä‘o láº¡i).
        //
        // đŸ”´đŸ”´đŸ”´ **Há»† Sá» GIĂ THEO LOáº I KHĂCH â€” CHáº¾T VĂŒ HAI LĂ DO Äá»˜C Láº¬P, KHĂC Háº²N #734 (LĂ€M ÄĂNG)**:
        //     `LEFT JOIN Ser_Mst_CusPartFactor mcpf **ON mcpf.CusTypeID = NULL** AND mcpf.PartID = k7.PartID â€¦`
        //   â“µ `= NULL` lĂ  **literal SQL**, luĂ´n UNKNOWN (khĂ´ng pháº£i `IS NULL`) â‡’ JOIN **khĂ´ng bao giá» khá»›p**.
        //   â“¶ Biáº¿n `strCusTypeID` Ä‘Æ°á»£c nháº­n, chuáº©n hoĂ¡ (`if empty then "null"`), Ä‘Æ°a vĂ o `Replace(â€¦, "@CusTypeID",
        //   strCusTypeID)` â€” nhÆ°ng token `@CusTypeID` **khĂ´ng há» xuáº¥t hiá»‡n** á»Ÿ báº¥t ká»³ Ä‘Ă¢u trong chuá»—i SQL â‡’ tham sá»‘
        //   **cháº¿t hai lá»›p Ä‘á»™c láº­p**: JOIN dĂ¹ng háº±ng `NULL` cá»©ng, vĂ  biáº¿n chuáº©n-hoĂ¡ khĂ´ng cĂ³ chá»— cáº¯m.
        //   â‡’ Cá»™t `Factor` (`isnull(mcpf.Factor, mct.CusFactor)`) **LUĂ”N NULL** â‡’ toĂ n bá»™ "giĂ¡ theo loáº¡i khĂ¡ch" cháº¿t
        //   láº·ng, dĂ¹ tham sá»‘ `strCusTypeID` váº«n Ä‘Æ°á»£c ghi vĂ o log lá»—i nhÆ° thá»ƒ Ä‘ang dĂ¹ng. **Máº«u ÄĂNG Ä‘Ă£ cĂ³ á»Ÿ #734**
        //   (`COALESCE(cpf.Factor, ct.CusFactor, 1)` â€” ba táº§ng dá»± phĂ²ng, JOIN Ä‘Ăºng cá»™t) â‡’ cĂ¹ng khĂ¡i niá»‡m, hai hĂ m khĂ¡c
        //   nhau, má»™t Ä‘Ăºng má»™t cháº¿t â€” khĂ´ng tá»•ng quĂ¡t hoĂ¡ cho `Get02` (cáº§n Ä‘á»c láº¡i riĂªng).
        // đŸ”´đŸ”´đŸ”´ **INJECTION THáº¬T â€” DUY NHáº¤T TRONG HĂ€M NĂ€Y Bá» QUA THAM Sá» HOĂ**: 12 Ä‘iá»u kiá»‡n lá»c khĂ¡c Ä‘á»u qua
        //   `SqlUtils.BuildClause*`, riĂªng `strPartGroupIDList` Ä‘Æ°á»£c **ná»‘i chuá»—i trá»±c tiáº¿p**:
        //     `"AND ((pg.FamilyID LIKE '" + strPartGroupIDList + ".%') or (t.PartGroupID = '" + strPartGroupIDList + "'))"`
        //   â‡’ tham sá»‘ WS Ä‘i tháº³ng vĂ o SQL, khĂ´ng qua `alParamsCoupleSql` â€” khĂ¡c kiá»ƒu bake #367/#886 (field baked qua
        //   `Replace` vá»›i TOKEN cá»‘ Ä‘á»‹nh) â€” á»Ÿ Ä‘Ă¢y GIĂ TRá» NGÆ¯á»œI DĂ™NG Ä‘Æ°á»£c ná»‘i trá»±c tiáº¿p vĂ o literal SQL.
        // âª **Máº«u OR ÄĂNG NGOáº¶C â€” Ä‘á»‘i chiáº¿u #886/#378**: `AND ( ((1=1) zzzzVieNamePattern) OR ((1=1) zzzzEngNamePattern) )`
        //   â€” á»Ÿ Ä‘Ă¢y váº¿ trÆ°á»›c dáº¥u `AND` **khĂ´ng** pháº£i háº±ng Ä‘Ăºng Ä‘Æ¡n thuáº§n mĂ  lĂ  cáº£ cá»¥m `(1=1) OR (1=1)` lá»“ng nhau cĂ³
        //   NGOáº¶C Äáº¦Y Äá»¦ quanh khá»‘i OR â‡’ khĂ¡c #886 (nÆ¡i thiáº¿u ngoáº·c vĂ´ háº¡i vĂ¬ váº¿ trÆ°á»›c lĂ  tautology) â€” á»Ÿ ÄĂ‚Y ngoáº·c
        //   **cáº§n thiáº¿t tháº­t** (káº¿t quáº£ OR hai Ä‘iá»u kiá»‡n tĂªn khĂ¡c nhau) vĂ  tĂ¡c giáº£ **viáº¿t Ä‘Ăºng**. CĂ¹ng file class, khĂ¡c
        //   hĂ m, má»™t chá»— cáº§n ngoáº·c thĂ¬ viáº¿t Ä‘Ăºng; PartGroupID láº¡i khĂ´ng tham sá»‘ hoĂ¡ â€” khĂ´ng nháº¥t quĂ¡n, khĂ´ng pháº£i quy Æ°á»›c.
        // đŸ”´ **Lá»c hai láº§n cĂ¹ng má»™t khá»‘i 8 Ä‘iá»u kiá»‡n**: `#tbl_tem1` (k2) Ä‘Ă£ lá»c Ä‘á»§ 8 Ä‘iá»u kiá»‡n trÆ°á»›c khi Ä‘Ă¡nh `MyRowIdx`
        //   vĂ  cáº¯t trang (k4); khá»‘i K8 sau Ä‘Ă³ Láº¶P Láº I nguyĂªn khá»‘i 8 Ä‘iá»u kiá»‡n áº¥y trĂªn `#tbl_k7` (vá»‘n Ä‘Ă£ Ä‘Æ°á»£c lá»c tá»«
        //   `#tblTemp_Filter`, con cá»§a `#tbl_tem1`) â‡’ **tĂ­nh láº¡i vĂ´ Ă­ch** â€” khĂ´ng sai káº¿t quáº£ (vĂ¬ cĂ¹ng PartID, cĂ¹ng
        //   Ä‘iá»u kiá»‡n) nhÆ°ng lĂ£ng phĂ­, vĂ  lĂ  **báº£n sao-dĂ¡n khá»‘i SQL trong CHĂNH hĂ m** (há» #376, láº§n nĂ y ná»™i bá»™ 1 hĂ m).
        // đŸ“Œ Mini: `GET /api/serviceparts/search-full` â€” tham sá»‘ hoĂ¡ **PartGroupID**, há»‡ sá»‘ giĂ¡ theo loáº¡i khĂ¡ch dĂ¹ng
        // Ä‘Ăºng `IS NULL`/khá»›p `CusTypeID` tháº­t (máº«u #734), lá»c má»™t lÆ°á»£t, phĂ¢n trang skip/take.
        // ===== đŸ”´đŸ”´đŸ”´ #889 â€” `Ser_Mst_Part_Get02` (sibling cá»§a `Get01`/#887, LIVE cáº£ hai cĂ¢y) â€” **1433/`2800 (51,2%)**
        // `BizCarSv.Service.cs:19015` (434 dĂ²ng). HĂ ng Ä‘á»£i **29**. KhĂ¡c `Get01` (#887): lá»c theo `PartTypeIDList`
        // thay vĂ¬ `PartGroupIDList`, vĂ  thĂªm cá»™t `TSTUnit` (join `TST_Mst_Exchange_Unit`).
        //
        // đŸ”´đŸ”´đŸ”´ **`strVieNamePattern` INJECTION THáº¬T â€” CĂ™NG THAM Sá», Get01 THAM Sá» HOĂ ÄĂNG, Get02 Ná»I CHUá»–I**:
        //     Get01: `SqlUtils.BuildClauseConditionSingle("and", "t.VieName", "like", "@strVieNamePattern", â€¦)`
        //     Get02: `zzzzClauseWhereVieNamePattern = "AND (t.VieName like N'%" + strVieNamePattern + "%')"`
        //   â‡’ **cĂ¹ng má»™t tham sá»‘, cĂ¹ng má»™t khĂ¡i niá»‡m lá»c, hai hĂ m anh em** â€” má»™t tham sá»‘ hoĂ¡ Ä‘Ăºng, má»™t ná»‘i chuá»—i
        //   trá»±c tiáº¿p. KhĂ´ng pháº£i quy Æ°á»›c cá»§a táº§ng (khĂ¡c #887 nÆ¡i tĂ´i tá»«ng nghi PartGroupID lĂ  ca láº») â€” nay cĂ³ Äá»¦ HAI
        //   vĂ­ dá»¥ Ä‘á»‘i láº­p trong CĂ™NG cáº·p hĂ m Ä‘á»ƒ kháº³ng Ä‘á»‹nh: Ä‘Ă¢y lĂ  **lá»—i cá»§a riĂªng ngÆ°á»i viáº¿t `Get02`**.
        // đŸ”´đŸ”´đŸ”´ **THAM Sá» `strEngNamePattern` ÄÆ¯á»¢C TĂNH TOĂN VĂ€ ĂP Dá»¤NG NHÆ¯NG CHáº¾T VĂŒ Táº¦NG TRÆ¯á»C ÄĂƒ Lá»ŒC Bá»**:
        //   khá»‘i `k2` (`#tbl_tem1`, quyáº¿t Ä‘á»‹nh Táº¬P á»¨NG VIĂN + Ä‘Ă¡nh `MyRowIdx` Ä‘á»ƒ cáº¯t trang) á»Ÿ `Get02` **chá»‰** cĂ³
        //   `zzzzClauseWhereVieNamePattern` â€” **khĂ´ng há» nháº¯c tá»›i** `zzzzClauseWhereEngNamePattern`. Khá»‘i `K8` (chi
        //   tiáº¿t, cháº¡y SAU khi trang Ä‘Ă£ Ä‘Æ°á»£c cáº¯t tá»« táº­p á»©ng viĂªn cá»§a k2) má»›i Ă¡p láº¡i Ä‘Ăºng khá»‘i `OR` cáº£ hai tĂªn nhÆ°
        //   `Get01`. â‡’ Phá»¥ tĂ¹ng khá»›p **CHá»ˆ** `EngNamePattern` (khĂ´ng khá»›p `VieNamePattern`) **khĂ´ng bao giá»** vĂ o
        //   Ä‘Æ°á»£c `#tbl_tem1` â‡’ khĂ´ng cĂ³ `MyRowIdx` â‡’ khĂ´ng lá»t qua `#tblTemp_Filter` â‡’ **`K8` khĂ´ng bao giá» cĂ³ cÆ¡
        //   há»™i cháº¡y tá»›i nĂ³** dĂ¹ chĂ­nh `K8` cĂ³ SQL Ä‘Ăºng Ä‘á»ƒ khá»›p nĂ³. **Dáº¡ng cháº¿t má»›i**: tham sá»‘ Ä‘Æ°á»£c tĂ­nh, Ä‘Æ°á»£c rĂ¡p
        //   Ä‘Ăºng cĂº phĂ¡p, Ä‘Æ°á»£c dĂ¹ng á»Ÿ táº§ng sau â€” nhÆ°ng **táº§ng lá»c Sá»M HÆ N Ä‘Ă£ loáº¡i bá» á»©ng viĂªn trÆ°á»›c khi táº§ng Ä‘Ă³ cháº¡y**.
        // âª **XĂ¡c nháº­n chĂ©o #887**: `LEFT JOIN Ser_Mst_CusPartFactor mcpf ON mcpf.CusTypeID = NULL` â€” **giá»‘ng há»‡t**
        //   `Get01`, cĂ¹ng hai lĂ½ do cháº¿t (literal `NULL` + token `@CusTypeID` khĂ´ng cĂ³ chá»— cáº¯m) â‡’ Ä‘Ă¢y lĂ  **báº£n sao-dĂ¡n
        //   nguyĂªn khá»‘i K8 giá»¯a hai hĂ m** (há» #376), khĂ´ng pháº£i trĂ¹ng há»£p â€” bug factor cháº¿t á»Ÿ Cáº¢ HAI, khĂ´ng cáº§n Ä‘á»c
        //   láº¡i riĂªng nhÆ° tĂ´i tá»«ng dá»± tĂ­nh á»Ÿ #887.
        // đŸ”´ **`strPartTypeIDList` cÅ©ng bake y há»‡t `PartGroupIDList` cá»§a `Get01`**: `"AND (t.PartTypeID = '" +
        //   strPartTypeIDList + "')"`, thĂªm injection thá»© hai cá»§a hĂ m nĂ y.
        // âª **KhĂ¡c biá»‡t chá»©c nÄƒng tháº­t (khĂ´ng pháº£i bug)**: `Get02` thĂªm cá»™t `TSTUnit` (join `TST_Mst_Exchange_Unit`) mĂ 
        //   `Get01` khĂ´ng cĂ³ â€” hai API phá»¥c vá»¥ hai mĂ n khĂ¡c nhau, giá»¯ khĂ¡c biá»‡t khi port, khĂ´ng gá»™p lĂ m má»™t.
        // đŸ“Œ Mini: `GET /api/serviceparts/search-by-type` â€” lá»c PartTypeID **tham sá»‘ hoĂ¡**, VieName/EngName Ă¡p CĂ™NG
        // má»™t táº§ng lá»c (vĂ¡ bug táº§ng-sá»›m-loáº¡i-bá»), há»‡ sá»‘ giĂ¡ dĂ¹ng CusTypeCode tháº­t (máº«u #734/#887), cĂ³ `tstUnit`.
        app.MapGet("/api/serviceparts/search-by-type", async (AppDbContext db, ITenantContext t,
            string? partTypeId, string? vieNamePattern, string? engNamePattern, string? cusTypeId,
            string? dealerCode, string? isActive, int? start, int? count) =>
        {
            var query = db.ServiceParts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(partTypeId)) query = query.Where(x => x.PartTypeID.ToString() == partTypeId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) query = query.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(isActive)) query = query.Where(x => x.FlagActive == isActive);
            // Vi FIX ho so: VieName/EngName ap CUNG MOT tang loc (nguon Get02 chi loc VieName o tang ung vien,
            // khien EngName-only bi loai truoc khi tang sau kip khop) â€” tham so hoa ca hai, khong noi chuoi.
            if (!string.IsNullOrWhiteSpace(vieNamePattern) || !string.IsNullOrWhiteSpace(engNamePattern))
            {
                query = query.Where(x =>
                    (!string.IsNullOrWhiteSpace(vieNamePattern) && x.PartName != null && x.PartName.Contains(vieNamePattern!))
                    || (!string.IsNullOrWhiteSpace(engNamePattern) && x.EngName != null && x.EngName.Contains(engNamePattern!)));
            }

            var total = await query.CountAsync();
            var skip = start ?? 0;
            var take = count is > 0 and <= 1000 ? count!.Value : 100;
            var page = await query.OrderBy(x => x.PartCode).Skip(skip).Take(take).AsNoTracking().ToListAsync();

            Dictionary<string, decimal> factorByPart = new();
            if (!string.IsNullOrWhiteSpace(cusTypeId))
            {
                var partIds = page.Select(x => x.PartID).Where(x => x != null).Select(x => x!).ToList();
                var cpf = await db.CusPartFactors.Where(x => x.OrgId == t.OrgId && x.CusTypeID == cusTypeId && partIds.Contains(x.PartID)).AsNoTracking().ToListAsync();
                var ct = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusTypeCode == cusTypeId);
                foreach (var p in page)
                {
                    var byPart = cpf.FirstOrDefault(x => x.PartID == p.PartID)?.Factor;
                    factorByPart[p.PartCode] = byPart ?? ct?.CusFactor ?? 1m;
                }
            }
            var codes = page.Select(x => x.PartCode).ToList();
            var units = await db.TstExchangeUnits.Where(x => x.OrgId == t.OrgId && codes.Contains(x.TSTPartCode)).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                totalCount = total, start = skip, count = page.Count,
                items = page.Select(p => new { p.PartCode, p.PartName, p.EngName, p.Unit, p.Price, p.Cost,
                    p.Quantity, p.MinQuantity, p.PartTypeID, p.FlagActive, p.FlagInTST, p.DealerCode,
                    tstUnit = units.FirstOrDefault(u => u.TSTPartCode == p.PartCode)?.TSTUnit,
                    factor = factorByPart.TryGetValue(p.PartCode, out var f) ? f : (decimal?)null }),
                onlyExistsOnBoth889 = "#889: Ser_Mst_Part_Get02 â€” BizCarSv.Service.cs:19015, sibling cua Get01/#887. Hang doi 29",
                vieNamePatternInjectionOnlyInGet02 = "CUNG THAM SO, Get01 THAM SO HOA DUNG (BuildClauseConditionSingle), Get02 NOI CHUOI TRUC TIEP (AND (t.VieName like N%+strVieNamePattern+%)) => loi CUA RIENG NGUOI VIET Get02, khong phai quy uoc tang, vi co ca hai vi du doi lap trong CUNG cap ham",
                engNamePatternDeadBecauseEarlyStageDropsIt = "DANG CHET MOI: strEngNamePattern duoc tinh dung cu phap va dung o tang K8 (chi tiet), NHUNG tang k2 (quyet dinh TAP UNG VIEN + danh MyRowIdx de cat trang) CHI loc VieName, KHONG nhac EngName => phu tung khop CHI EngNamePattern khong bao gio vao duoc tap ung vien => K8 KHONG BAO GIO co co hoi chay toi no du SQL cua no dung",
                cusTypeFactorDeadConfirmedInBothSiblings = "XAC NHAN CHEO #887: LEFT JOIN Ser_Mst_CusPartFactor ON mcpf.CusTypeID = NULL giong het Get01, cung hai ly do chet â€” BAN SAO-DAN NGUYEN KHOI K8 giua hai ham (ho #376), khong phai trung hop doc lap",
                partTypeIdInjectionSameShapeAsGet01PartGroupId = "strPartTypeIDList cung bake y het PartGroupIDList cua Get01: AND (t.PartTypeID = + strPartTypeIDList + ) â€” injection thu hai cua ham nay",
            });
        }).RequireAuthorization();

        app.MapGet("/api/serviceparts/search-full", async (AppDbContext db, ITenantContext t,
            string? partCodePattern, string? partCodeList, string? engNamePattern, string? vieNamePattern,
            string? cusTypeId, string? dealerCode, string? partGroupId, string? isActive, string? flagInTST,
            int? start, int? count) =>
        {
            var codeList = (partCodeList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var query = db.ServiceParts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(partCodePattern)) query = query.Where(x => x.PartCode.Contains(partCodePattern!));
            if (codeList.Count > 0) query = query.Where(x => codeList.Contains(x.PartCode));
            if (!string.IsNullOrWhiteSpace(dealerCode)) query = query.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(isActive)) query = query.Where(x => x.FlagActive == isActive);
            if (!string.IsNullOrWhiteSpace(flagInTST)) query = query.Where(x => x.FlagInTST == flagInTST);
            // Tham so hoa PartGroupID (vs literal-concat cua nguon): so bang MA hoac nhom CHA truc tiep (Mini khong co FamilyID phan cap).
            if (!string.IsNullOrWhiteSpace(partGroupId))
            {
                var childCodes = await db.PartGroups.Where(x => x.OrgId == t.OrgId && x.ParentID == db.PartGroups.Where(g => g.OrgId == t.OrgId && g.GroupCode == partGroupId).Select(g => (long?)g.Id).FirstOrDefault()).Select(x => x.GroupCode).ToListAsync();
                query = query.Where(x => x.PartGroupCode == partGroupId || childCodes.Contains(x.PartGroupCode!));
            }
            // Ten OR dung: khop TEN VIET **hoac** TEN ANH, giu dung nghia nguon (nguon co ngoac, khong bug precedence).
            if (!string.IsNullOrWhiteSpace(vieNamePattern) || !string.IsNullOrWhiteSpace(engNamePattern))
            {
                query = query.Where(x =>
                    (!string.IsNullOrWhiteSpace(vieNamePattern) && x.PartName != null && x.PartName.Contains(vieNamePattern!))
                    || (!string.IsNullOrWhiteSpace(engNamePattern) && x.EngName != null && x.EngName.Contains(engNamePattern!)));
            }

            var total = await query.CountAsync();
            var skip = start ?? 0;
            var take = count is > 0 and <= 1000 ? count!.Value : 100;
            var page = await query.OrderBy(x => x.PartCode).Skip(skip).Take(take).AsNoTracking().ToListAsync();

            // Vi FIX ho so: he so gia theo loai khach dung CusTypeID that (nguon = mcpf.CusTypeID = NULL, luon chet).
            Dictionary<string, decimal> factorByPart = new();
            if (!string.IsNullOrWhiteSpace(cusTypeId))
            {
                var partIds = page.Select(x => x.PartID).Where(x => x != null).Select(x => x!).ToList();
                var cpf = await db.CusPartFactors.Where(x => x.OrgId == t.OrgId && x.CusTypeID == cusTypeId && partIds.Contains(x.PartID)).AsNoTracking().ToListAsync();
                var ct = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusTypeCode == cusTypeId);
                foreach (var p in page)
                {
                    var byPart = cpf.FirstOrDefault(x => x.PartID == p.PartID)?.Factor;
                    factorByPart[p.PartCode] = byPart ?? ct?.CusFactor ?? 1m;
                }
            }

            return Results.Ok(new
            {
                totalCount = total, start = skip, count = page.Count,
                items = page.Select(p => new { p.PartCode, p.PartName, p.EngName, p.Unit, p.Price, p.Cost, p.Location,
                    p.Quantity, p.MinQuantity, p.PartGroupCode, p.FlagActive, p.FlagInTST, p.DealerCode,
                    factor = factorByPart.TryGetValue(p.PartCode, out var f) ? f : (decimal?)null }),
                onlyExistsOnBoth887 = "#887: Ser_Mst_Part_Get01 â€” BizCarSv.Service.cs:18621, LIVE ca hai cay. Hang doi 29 (#874 do lai)",
                cusTypeFactorDeadTwoIndependentReasons = "HE SO GIA THEO LOAI KHACH CHET VI HAI LY DO DOC LAP: (1) LEFT JOIN Ser_Mst_CusPartFactor mcpf ON mcpf.CusTypeID = NULL la LITERAL, luon UNKNOWN, khong phai IS NULL => JOIN khong bao gio khop; (2) strCusTypeID duoc chuan hoa roi dua vao Replace voi token @CusTypeID nhung token do KHONG XUAT HIEN o bat ky dau trong SQL => tham so CHET HAI LOP DOC LAP. Mau DUNG da co o #734 (COALESCE(cpf.Factor, ct.CusFactor, 1), JOIN dung cot) â€” cung khai niem, hai ham khac nhau, mot dung mot chet",
            partGroupIdInjection = "INJECTION THAT â€” DUY NHAT trong ham nay bo qua tham so hoa: strPartGroupIDList noi chuoi TRUC TIEP vao literal SQL (AND ((pg.FamilyID LIKE + strPartGroupIDList + .%) or (t.PartGroupID = + strPartGroupIDList))), trong khi 12 dieu kien loc khac deu qua SqlUtils.BuildClause*",
                correctOrParenthesesContrastWith886 = "MAU OR DUNG NGOAC â€” doi chieu #886/#378: AND ( ((1=1) VieNamePattern) OR ((1=1) EngNamePattern) ) co NGOAC DAY DU quanh khoi OR, khac #886 (thieu ngoac vo hai vi ve truoc la tautology) â€” o day ngoac CAN THIET THAT va tac gia viet DUNG. Cung file class, khac ham, khong nhat quan (PartGroupID lai khong tham so hoa)",
                duplicateFilterBlockAppliedTwice = "LOC HAI LAN CUNG MOT KHOI 8 DIEU KIEN: #tbl_tem1 (k2) da loc du 8 dieu kien truoc khi cat trang (k4); khoi K8 sau do LAP LAI y het khoi 8 dieu kien ay tren #tbl_k7 (da duoc loc tu con cua #tbl_tem1) => tinh lai vo ich, khong sai ket qua nhung lang phi â€” ban sao-dan khoi SQL TRONG CHINH MOT HAM (ho #376)",
            });
        }).RequireAuthorization();

        // ===== đŸ”´đŸ”´đŸ”´ #1540 â€” `Ser_Mst_Part_Get_New20210618` (LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:3508` goi THANG `_New20210618`) =====
        // Nguon `BizCarSv.Service.cs:2682-3050` (md5 than ham KHOP giua V20 va V20.2023.Release).
        // GREP TRUOC: Mini co `GET /api/serviceparts/search-full` (port `Ser_Mst_Part_Get01` #887) va
        //   `/api/serviceparts/search-by-type` (port `Ser_Mst_Part_Get02` #889) nhung **KHONG** co route nao port
        //   `Ser_Mst_Part_Get_New20210618` (grep ten ham = 0 hit) â‡’ GAP that. đŸ”´ BAI HOC #560: WS `Ser_Mst_Part_Get`
        //   (WS:3508) KHONG goi biz `Ser_Mst_Part_Get` tran ma goi `_New20210618` â‡’ ten WS â‰  ten ham biz dang chay.
        // đŸ”´đŸ”´đŸ”´ HE SO GIA THEO LOAI KHACH CHET (ho #887/#889, ban sao-dan khoi K8): `LEFT JOIN Ser_Mst_CusPartFactor mcpf
        //   ON mcpf.CusTypeID = NULL` la LITERAL (luon UNKNOWN, khong phai IS NULL) â‡’ JOIN khong bao gio khop; va
        //   `strCusTypeID` duoc chuan hoa (`if empty then "null"`) roi dua vao `Replace(..., "@CusTypeID", strCusTypeID)`
        //   nhung token `@CusTypeID` KHONG XUAT HIEN o bat ky dau trong SQL â‡’ tham so CHET HAI LOP DOC LAP â‡’ cot `Factor`
        //   (`isnull(mcpf.Factor, mct.CusFactor)`) LUON NULL. Port 1:1: giu Factor = null (khong bia he so).
        // đŸ”´đŸ”´đŸ”´ INJECTION THAT: `strPartGroupIDList` noi chuoi TRUC TIEP vao literal SQL
        //   (`"AND ((pg.FamilyID LIKE '" + strPartGroupIDList + ".%') or (t.PartGroupID = '" + strPartGroupIDList + "'))"`)
        //   â€” 12 dieu kien loc khac deu qua `SqlUtils.BuildClause*`. Port tham so hoa (khong bia lo hong).
        // đŸ”´ `DateEffect <= '@strDateNow'` va `IsActive = '1'` bake TRONG nhay don (ho #768); `@strDateNow` = hom nay.
        // đŸ”´ `select DISTINCT t.*` (k4) va `select distinct t.*` (K9) â€” DISTINCT tren TOAN BO cot.
        // đŸ”´ `JOIN Ser_Mst_PartGroup pg` (k2) va `JOIN Ser_Mst_PartGroup pg`/`JOIN Ser_Mst_PartType pt` (K8) la INNER
        //   â‡’ phu tung KHONG co nhom/loai bi LOAI KHOI tap ung vien (k2) va khoi ket qua (K8).
        // đŸ”´ `inner JOIN ser_mst_part t` (K8) â€” INNER â‡’ phu tung khong co trong danh muc bi loai.
        // đŸ”´ `LEFT JOIN #tbl_vwSer_inv_stockbalancebypart sb ON k7.partid = sb.partid zzzzClauseWhereSBDealerCode` â€”
        //   dieu kien dai ly nam trong ON (khong phai WHERE) â‡’ LEFT join SONG (khac ho #414).
        // đŸ”´ `select @Top` khong co o day; `@MyRowIdx_Start`/`@MyRowIdx_End` = start+1 .. start+count (phan trang 1-based).
        // âª `LEFT JOIN [CommonCenter].TST_Mst_Part tmp ON t.PartCode = tmp.TSTPartCode` â€” LEFT join SONG (khong co
        //   dieu kien TST trong WHERE) â‡’ TSTPartCode/TSTPrice/TSTPriceBefore co the NULL.
        // â ï¸ `Ser_inv_stockbalance` â†’ Mini `SerInvStockBalance`; `Ser_Inv_Partprice` â†’ Mini `PartPrice`;
        //   `Ser_Mst_CusPartFactor` â†’ Mini `CusPartFactor`; `Ser_Mst_CustomerType` â†’ Mini `CustomerType`;
        //   `Ser_Mst_PartGroup` â†’ Mini `PartGroup`; `Ser_Mst_PartType` â†’ Mini `SerPartType`; `TST_Mst_Part` â†’ Mini `TstPart`.
        //   Entity `ServicePart`/`SerInvStockBalance`/`PartPrice`/`CusPartFactor`/`CustomerType`/`PartGroup`/`SerPartType`/`TstPart`
        //   da du cot â‡’ KHONG can Â§12.
        app.MapGet("/api/serviceparts/search-full-20210618", async (AppDbContext db, ITenantContext t,
            string? partIdList, string? dealerCodeList, string? partCodePattern, string? partCodeList,
            string? engNamePattern, string? vieNamePattern, string? cusTypeId, string? freqUsedList,
            string? isActiveList, string? partGroupIdList, int? start, int? count) =>
        {
            var partIds = (partIdList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var dealerCodes = (dealerCodeList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var codeList = (partCodeList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var freqUsed = (freqUsedList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            // Nguon: strIsActiveList.ToUpper().Replace("TRUE","1").Replace("FALSE","0") roi BuildClauseConditionList.
            var isActive = (isActiveList ?? "").ToUpperInvariant().Replace("TRUE", "1").Replace("FALSE", "0")
                .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            // k2: tap ung vien = Ser_MST_Part INNER JOIN Ser_Mst_PartGroup (phu tung khong co nhom bi loai).
            var query = db.ServiceParts.Where(x => x.OrgId == t.OrgId);
            if (partIds.Count > 0) query = query.Where(x => x.PartID != null && partIds.Contains(x.PartID));
            if (dealerCodes.Count > 0) query = query.Where(x => x.DealerCode != null && dealerCodes.Contains(x.DealerCode));
            if (!string.IsNullOrWhiteSpace(partCodePattern)) query = query.Where(x => x.PartCode.Contains(partCodePattern!));
            if (codeList.Count > 0) query = query.Where(x => codeList.Contains(x.PartCode));
            if (isActive.Count > 0) query = query.Where(x => isActive.Contains(x.FlagActive));
            if (freqUsed.Count > 0) query = query.Where(x => x.FreqUsed != null && freqUsed.Contains(x.FreqUsed));
            // Nguon: AND ((pg.FamilyID LIKE '<x>.%') or (t.PartGroupID = '<x>')) â€” noi chuoi truc tiep (injection).
            // Port tham so hoa: khop MA nhom hoac nhom CHA truc tiep (Mini khong co FamilyID phan cap).
            if (!string.IsNullOrWhiteSpace(partGroupIdList))
            {
                var childCodes = await db.PartGroups.Where(x => x.OrgId == t.OrgId && x.ParentID == db.PartGroups.Where(g => g.OrgId == t.OrgId && g.GroupCode == partGroupIdList).Select(g => (long?)g.Id).FirstOrDefault())
                    .Select(x => x.GroupCode).ToListAsync();
                query = query.Where(x => x.PartGroupCode == partGroupIdList || childCodes.Contains(x.PartGroupCode!));
            }
            // k2 INNER JOIN Ser_Mst_PartGroup â‡’ chi giu phu tung co nhom ton tai.
            var groupCodes = await db.PartGroups.Where(x => x.OrgId == t.OrgId).Select(x => x.GroupCode).ToListAsync();
            query = query.Where(x => x.PartGroupCode != null && groupCodes.Contains(x.PartGroupCode));
            // Ten OR dung ngoac: khop TEN VIET **hoac** TEN ANH (nguon co ngoac day du).
            if (!string.IsNullOrWhiteSpace(vieNamePattern) || !string.IsNullOrWhiteSpace(engNamePattern))
            {
                query = query.Where(x =>
                    (!string.IsNullOrWhiteSpace(vieNamePattern) && x.PartName != null && x.PartName.Contains(vieNamePattern!))
                    || (!string.IsNullOrWhiteSpace(engNamePattern) && x.EngName != null && x.EngName.Contains(engNamePattern!)));
            }

            var total = await query.CountAsync();
            var skip = start ?? 0;
            var take = count is > 0 and <= 1000 ? count!.Value : 100;
            var page = await query.OrderBy(x => x.PartCode).Skip(skip).Take(take).AsNoTracking().ToListAsync();

            // k5/k6: gia hieu luc = Ser_Inv_Partprice moi nhat co DateEffect <= hom nay va IsActive='1'.
            var pagePartIds = page.Select(x => x.PartID).Where(x => x != null).Select(x => x!).ToList();
            var today = DateTime.Now.Date;
            var priceRows = await db.PartPrices.Where(x => x.OrgId == t.OrgId && x.IsActive == "1"
                && x.EffectiveDate <= today && pagePartIds.Contains(x.PartCode)).AsNoTracking().ToListAsync();
            var priceByPart = priceRows.GroupBy(x => x.PartCode)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.EffectiveDate).First());

            // k7a: ton kho = SUM(InStockQuantity)/SUM(InShipmentQuantity) theo DealerCode+PartID.
            var balanceRows = await db.SerInvStockBalances.Where(x => x.OrgId == t.OrgId && pagePartIds.Contains(x.PartID!)).AsNoTracking().ToListAsync();
            var balanceByPart = balanceRows.GroupBy(x => x.PartID!)
                .ToDictionary(g => g.Key, g => (inStock: g.Sum(x => x.InStockQuantity), inShipment: g.Sum(x => x.InShipmentQuantity)));

            // K8: PartGroup/PartType INNER join â‡’ chi giu phu tung co nhom VA loai ton tai.
            var typeCodes = await db.SerPartTypes.Where(x => x.OrgId == t.OrgId).Select(x => x.TypeCode).ToListAsync();
            var groupNameByCode = await db.PartGroups.Where(x => x.OrgId == t.OrgId)
                .ToDictionaryAsync(x => x.GroupCode, x => x.GroupName);
            var typeNameByCode = await db.SerPartTypes.Where(x => x.OrgId == t.OrgId && x.TypeCode != null)
                .ToDictionaryAsync(x => x.TypeCode!, x => x.TypeName);

            // K9: LEFT JOIN TST_Mst_Part theo PartCode = TSTPartCode.
            var codes = page.Select(x => x.PartCode).ToList();
            var tstRows = await db.TstParts.Where(x => x.OrgId == t.OrgId && codes.Contains(x.TSTPartCode)).AsNoTracking().ToListAsync();
            var tstByCode = tstRows.GroupBy(x => x.TSTPartCode).ToDictionary(g => g.Key, g => g.First());

            var items = page
                .Where(p => p.PartGroupCode != null && groupNameByCode.ContainsKey(p.PartGroupCode)
                    && p.PartTypeID != null && typeCodes.Contains(p.PartTypeID.ToString()))
                .Select(p =>
                {
                    var price = priceByPart.TryGetValue(p.PartCode, out var pr) ? pr : null;
                    var bal = balanceByPart.TryGetValue(p.PartID ?? "", out var b) ? b : (inStock: 0m, inShipment: 0m);
                    var tst = tstByCode.TryGetValue(p.PartCode, out var tp) ? tp : null;
                    return new
                    {
                        p.PartID, p.PartCode, p.PartName, p.EngName, p.Note, p.Unit, p.Location, p.VAT,
                        p.Quantity, p.MinQuantity, p.Cost, p.Price, p.Model, p.FlagActive, p.FreqUsed, p.FlagInTST,
                        p.PartGroupCode, p.PartTypeID, p.DealerCode,
                        partGroupName = p.PartGroupCode != null && groupNameByCode.TryGetValue(p.PartGroupCode, out var gn) ? gn : null,
                        partTypeName = p.PartTypeID != null && typeNameByCode.TryGetValue(p.PartTypeID.Value.ToString(), out var tn) ? tn : null,
                        // Nguon: isnull(mcpf.Factor, mct.CusFactor) â€” CHET (JOIN literal NULL + token @CusTypeID khong co cho cam) â‡’ LUON NULL.
                        factor = (decimal?)null,
                        inStockQuantity = bal.inStock,
                        inShipmentQuantity = bal.inShipment,
                        couldUseQuantity = bal.inStock - bal.inShipment,
                        inventoryQuantity = bal.inStock,
                        balanceLocationId = p.BalanceLocationId,
                        priceEffectTmp = price?.Price,
                        partPriceId = price?.Id,
                        priceEffect = price?.Price ?? p.Price,
                        tstPartCode = tst?.TSTPartCode,
                        tstPrice = tst?.TSTPrice,
                        tstPriceBefore = tst?.TSTPriceBefore,
                    };
                }).ToList();

            return Results.Ok(new
            {
                totalCount = total, start = skip, count = items.Count,
                items,
                onlyLiveConfirmed1540 = "#1540: Ser_Mst_Part_Get_New20210618 â€” BizCarSv.Service.cs:2682, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:3508 (WS Ser_Mst_Part_Get goi THANG _New20210618)",
                wsNameDiffersFromBizName = "BAI HOC #560: WS Ser_Mst_Part_Get (WS:3508) KHONG goi biz Ser_Mst_Part_Get tran ma goi _New20210618 => ten WS â‰  ten ham biz dang chay",
                cusTypeFactorDeadTwoIndependentReasons = "HE SO GIA THEO LOAI KHACH CHET (ban sao-dan khoi K8, ho #887/#889): (1) LEFT JOIN Ser_Mst_CusPartFactor mcpf ON mcpf.CusTypeID = NULL la LITERAL (luon UNKNOWN) => JOIN khong bao gio khop; (2) strCusTypeID chuan hoa roi dua vao Replace token @CusTypeID nhung token do KHONG XUAT HIEN trong SQL => tham so CHET HAI LOP DOC LAP => cot Factor LUON NULL. Port 1:1 giu Factor = null",
                partGroupIdInjection = "INJECTION THAT: strPartGroupIDList noi chuoi TRUC TIEP vao literal SQL (AND ((pg.FamilyID LIKE + x + .%) or (t.PartGroupID = + x + ))), 12 dieu kien loc khac deu qua SqlUtils.BuildClause*",
                innerJoinsDropRows = "k2 JOIN Ser_Mst_PartGroup va K8 JOIN Ser_Mst_PartGroup/Ser_Mst_PartType deu INNER => phu tung khong co nhom/loai bi LOAI; K8 inner JOIN ser_mst_part => phu tung khong co trong danh muc bi loai",
                leftJoinDealerInOnClause = "LEFT JOIN #tbl_vwSer_inv_stockbalancebypart sb ON k7.partid = sb.partid zzzzClauseWhereSBDealerCode â€” dieu kien dai ly nam trong ON (khong phai WHERE) => LEFT join SONG (khac ho #414)",
                twoTreesMatch = "3B: than ham Ser_Mst_Part_Get_New20210618 md5 KHOP giua V20 va V20.2023.Release (8bf9b8da)",
            });
        }).RequireAuthorization();

        // ===== đŸ”´đŸ”´đŸ”´ #1541 â€” `Ser_Mst_Part_SP_Get_WH` (LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:28696` goi THANG) =====
        // Nguon `BizCarSv.WH.cs:23920-24300` (md5 than ham KHOP giua V20 va V20.2023.Release).
        // GREP TRUOC: Mini co `Ser_Mst_Part_SP_Get` (ban dai ly, #493) nhung **KHONG** co route nao port ban `_WH`
        //   (grep `Ser_Mst_Part_SP_Get_WH` = 0 hit) â‡’ GAP that. đŸ”´ BAN ANH EM cua #493: cung khuon phu tung cham
        //   luan chuyen nhung chay tren `_dbWH` va them cot chia se (`SP_SharePart_Detail`). MiniHTC mot CSDL â‡’
        //   giu HAI route rieng (bai hoc #560).
        // đŸ”´đŸ”´đŸ”´ HE SO GIA THEO LOAI KHACH CHET (ban sao-dan khoi K8, ho #887/#889/#1540): `LEFT JOIN Ser_Mst_CusPartFactor
        //   mcpf ON mcpf.CusTypeID = NULL` la LITERAL â‡’ JOIN khong bao gio khop; token `@CusTypeID` khong xuat hien
        //   trong SQL â‡’ tham so CHET HAI LOP â‡’ cot `Factor` LUON NULL. Port 1:1: giu `factor = null`.
        // đŸ”´đŸ”´đŸ”´ INJECTION THAT: `strPartGroupIDList` noi chuoi TRUC TIEP vao literal SQL (giong #1540). Port tham so hoa.
        // đŸ”´ `DateEffect <= '@strDateNow'` va `IsActive = '1'` bake TRONG nhay don (ho #768).
        // đŸ”´ K8.1: `sisi.[Status] = '3'` va `siso.[Status] = '3'` (ket thuc) + `sisi.DealerCode = '@strDealerCode'`
        //   bake TRONG nhay don; `sisi.DealerCode = '@strDealerCode'` nam trong ON cua LEFT JOIN â‡’ LEFT join SONG.
        // đŸ”´ K10: `k9.KLuanChuyen >= '@iNotRotateFrom'` va `<= '@iNotRotateTo'` bake TRONG nhay don; `KLuanChuyen`
        //   = `DATEDIFF(DAY, MaxStockInDate, GETDATE())` â€” so ngay ke tu lan NHAP kho gan nhat (trang thai ket thuc).
        // đŸ”´ `INNER JOIN #tbl_k8a q ON t.PartID = q.PartID` (K9) â€” INNER â‡’ phu tung khong co dong nhap/xuat nao
        //   (MaxStockInDate NULL) bi LOAI. đŸ”´ `JOIN Ser_Mst_PartGroup pg`/`JOIN Ser_Mst_PartType pt` (K8) INNER.
        // đŸ”´ `inner JOIN ser_mst_part t` (K8) INNER. đŸ”´ `select DISTINCT t.*` (k4) va `select distinct t.*` (K9).
        // đŸ”´ Guard `iNotRotateFrom > iNotRotateTo` â‡’ nem `Ser_Mst_Part_SP_Get_InvalidRotate` (port: 400).
        // â ï¸ `Ser_Inv_StockInDetail` â†’ Mini `PartStockInLine`; `Ser_Inv_StockIn` â†’ Mini `PartStockIn`;
        //   `Ser_Inv_StockOutDetail` â†’ Mini `PartStockOutLine`; `Ser_Inv_StockOut` â†’ Mini `PartStockOut`;
        //   `SP_SharePart_Detail` â†’ Mini `SharePart`. Â§12: them `PartID`/`DealerCode` vao `PartStockOutLine`.
        app.MapGet("/api/serviceparts/slow-rotate-wh", async (AppDbContext db, ITenantContext t,
            string? partIdList, string? dealerCodeList, string? partCodePattern, string? engNamePattern,
            string? vieNamePattern, string? cusTypeId, string? freqUsedList, string? isActiveList,
            string? partGroupId, int? notRotateFrom, int? notRotateTo, int? start, int? count) =>
        {
            // Guard nguon: iNotRotateFrom > iNotRotateTo â‡’ nem loi.
            var f = notRotateFrom ?? 0;
            var tto = notRotateTo ?? 0;
            if (f > tto) return Results.BadRequest(new { error = "Ser_Mst_Part_SP_Get_InvalidRotate", from = f, to = tto });

            var partIds = (partIdList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var dealerCodes = (dealerCodeList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var freqUsed = (freqUsedList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var isActive = (isActiveList ?? "").ToUpperInvariant().Replace("TRUE", "1").Replace("FALSE", "0")
                .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            // k2: tap ung vien = Ser_MST_Part INNER JOIN Ser_Mst_PartGroup.
            var query = db.ServiceParts.Where(x => x.OrgId == t.OrgId);
            if (partIds.Count > 0) query = query.Where(x => x.PartID != null && partIds.Contains(x.PartID));
            if (dealerCodes.Count > 0) query = query.Where(x => x.DealerCode != null && dealerCodes.Contains(x.DealerCode));
            if (!string.IsNullOrWhiteSpace(partCodePattern)) query = query.Where(x => x.PartCode.Contains(partCodePattern!));
            if (isActive.Count > 0) query = query.Where(x => isActive.Contains(x.FlagActive));
            if (freqUsed.Count > 0) query = query.Where(x => x.FreqUsed != null && freqUsed.Contains(x.FreqUsed));
            if (!string.IsNullOrWhiteSpace(partGroupId))
            {
                var childCodes = await db.PartGroups.Where(x => x.OrgId == t.OrgId && x.ParentID == db.PartGroups.Where(g => g.OrgId == t.OrgId && g.GroupCode == partGroupId).Select(g => (long?)g.Id).FirstOrDefault())
                    .Select(x => x.GroupCode).ToListAsync();
                query = query.Where(x => x.PartGroupCode == partGroupId || childCodes.Contains(x.PartGroupCode!));
            }
            var groupCodes = await db.PartGroups.Where(x => x.OrgId == t.OrgId).Select(x => x.GroupCode).ToListAsync();
            query = query.Where(x => x.PartGroupCode != null && groupCodes.Contains(x.PartGroupCode));
            if (!string.IsNullOrWhiteSpace(vieNamePattern) || !string.IsNullOrWhiteSpace(engNamePattern))
            {
                query = query.Where(x =>
                    (!string.IsNullOrWhiteSpace(vieNamePattern) && x.PartName != null && x.PartName.Contains(vieNamePattern!))
                    || (!string.IsNullOrWhiteSpace(engNamePattern) && x.EngName != null && x.EngName.Contains(engNamePattern!)));
            }

            var total = await query.CountAsync();
            var skip = start ?? 0;
            var take = count is > 0 and <= 1000 ? count!.Value : 100;
            var page = await query.OrderBy(x => x.PartCode).Skip(skip).Take(take).AsNoTracking().ToListAsync();

            // k5/k6: gia hieu luc = Ser_Inv_Partprice moi nhat co DateEffect <= hom nay va IsActive='1'.
            var pagePartIds = page.Select(x => x.PartID).Where(x => x != null).Select(x => x!).ToList();
            var today = DateTime.Now.Date;
            var priceRows = await db.PartPrices.Where(x => x.OrgId == t.OrgId && x.IsActive == "1"
                && x.EffectiveDate <= today && pagePartIds.Contains(x.PartCode)).AsNoTracking().ToListAsync();
            var priceByPart = priceRows.GroupBy(x => x.PartCode)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.EffectiveDate).First());

            // k1: ton kho = SUM(InStockQuantity)/SUM(InShipmentQuantity) theo DealerCode+PartID.
            var balanceRows = await db.SerInvStockBalances.Where(x => x.OrgId == t.OrgId && pagePartIds.Contains(x.PartID!)).AsNoTracking().ToListAsync();
            var balanceByPart = balanceRows.GroupBy(x => x.PartID!)
                .ToDictionary(g => g.Key, g => (inStock: g.Sum(x => x.InStockQuantity), inShipment: g.Sum(x => x.InShipmentQuantity)));

            // K8: PartGroup/PartType INNER join â‡’ chi giu phu tung co nhom VA loai ton tai.
            var typeCodes = await db.SerPartTypes.Where(x => x.OrgId == t.OrgId).Select(x => x.TypeCode).ToListAsync();
            var groupNameByCode = await db.PartGroups.Where(x => x.OrgId == t.OrgId)
                .ToDictionaryAsync(x => x.GroupCode, x => x.GroupName);
            var typeNameByCode = await db.SerPartTypes.Where(x => x.OrgId == t.OrgId && x.TypeCode != null)
                .ToDictionaryAsync(x => x.TypeCode!, x => x.TypeName);

            // K8.1: MaxStockInDate (phieu nhap ket thuc) / MaxStockOutDate (phieu xuat ket thuc) theo PartID+DealerCode.
            var inLines = await db.PartStockInLines.Where(x => x.OrgId == t.OrgId && x.PartID != null && pagePartIds.Contains(x.PartID)).AsNoTracking().ToListAsync();
            var inHeaders = await db.PartStockIns.Where(x => x.OrgId == t.OrgId && x.Status == "3").AsNoTracking().ToListAsync();
            var inHeaderById = inHeaders.ToDictionary(x => x.Id, x => x);
            var maxStockInByPart = inLines
                .Where(l => l.StockInId != 0 && inHeaderById.ContainsKey(l.StockInId))
                .GroupBy(l => l.PartID!)
                .ToDictionary(g => g.Key, g => g.Max(l => inHeaderById[l.StockInId].StockInDate));

            var outLines = await db.PartStockOutLines.Where(x => x.OrgId == t.OrgId && x.PartID != null && pagePartIds.Contains(x.PartID)).AsNoTracking().ToListAsync();
            var outHeaders = await db.PartStockOuts.Where(x => x.OrgId == t.OrgId && x.Status == "3").AsNoTracking().ToListAsync();
            var outHeaderById = outHeaders.ToDictionary(x => x.Id, x => x);
            var maxStockOutByPart = outLines
                .Where(l => l.StockOutId != 0 && outHeaderById.ContainsKey(l.StockOutId))
                .GroupBy(l => l.PartID!)
                .ToDictionary(g => g.Key, g => g.Max(l => outHeaderById[l.StockOutId].StockOutDateTime ?? outHeaderById[l.StockOutId].StockOutDate));

            // K10: LEFT JOIN SP_SharePart_Detail theo PartID+DealerCode.
            var shareRows = await db.ShareParts.Where(x => x.OrgId == t.OrgId && pagePartIds.Contains(x.PartCode)).AsNoTracking().ToListAsync();
            var shareByPart = shareRows.GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.First());

            var now = DateTime.Now;
            var items = page
                .Where(p => p.PartGroupCode != null && groupNameByCode.ContainsKey(p.PartGroupCode)
                    && p.PartTypeID != null && typeCodes.Contains(p.PartTypeID.ToString()))
                // K9 INNER JOIN #tbl_k8a â‡’ phu tung khong co dong nhap ket thuc nao bi loai.
                .Where(p => p.PartID != null && maxStockInByPart.ContainsKey(p.PartID))
                .Select(p =>
                {
                    var price = priceByPart.TryGetValue(p.PartCode, out var pr) ? pr : null;
                    var bal = balanceByPart.TryGetValue(p.PartID ?? "", out var b) ? b : (inStock: 0m, inShipment: 0m);
                    var maxIn = maxStockInByPart.TryGetValue(p.PartID!, out var mi) ? mi : (DateTime?)null;
                    var maxOut = maxStockOutByPart.TryGetValue(p.PartID!, out var mo) ? mo : (DateTime?)null;
                    var share = shareByPart.TryGetValue(p.PartCode, out var sp) ? sp : null;
                    var kLuanChuyen = maxIn.HasValue ? (int)(now - maxIn.Value).TotalDays : (int?)null;
                    return new
                    {
                        p.PartID, p.PartCode, p.PartName, p.EngName, p.Unit, p.MinQuantity, p.Price, p.Model,
                        p.FlagActive, p.DealerCode,
                        partGroupName = p.PartGroupCode != null && groupNameByCode.TryGetValue(p.PartGroupCode, out var gn) ? gn : null,
                        partTypeName = p.PartTypeID != null && typeNameByCode.TryGetValue(p.PartTypeID.Value.ToString(), out var tn) ? tn : null,
                        // Nguon: isnull(mcpf.Factor, mct.CusFactor) â€” CHET (JOIN literal NULL + token @CusTypeID khong co cho cam) â‡’ LUON NULL.
                        factor = (decimal?)null,
                        inStockQuantity = bal.inStock,
                        inShipmentQuantity = bal.inShipment,
                        couldUseQuantity = bal.inStock - bal.inShipment,
                        inventoryQuantity = bal.inStock,
                        balanceLocationId = p.BalanceLocationId,
                        priceEffectTmp = price?.Price,
                        partPriceId = price?.Id,
                        priceEffect = price?.Price ?? p.Price,
                        maxStockInDate = maxIn,
                        maxStockOutDate = maxOut,
                        kLuanChuyen,
                        sspdQuantityShare = share?.QuantityShare,
                        remark = share?.Remark,
                    };
                })
                // K10: loc theo so ngay khong luan chuyen (bake trong nhay don o nguon).
                .Where(x => x.kLuanChuyen.HasValue && x.kLuanChuyen.Value >= f && x.kLuanChuyen.Value <= tto)
                .ToList();

            return Results.Ok(new
            {
                totalCount = total, start = skip, count = items.Count,
                items,
                onlyLiveConfirmed1541 = "#1541: Ser_Mst_Part_SP_Get_WH â€” BizCarSv.WH.cs:23920, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:28696 (WS goi THANG)",
                siblingOf493 = "BAN ANH EM cua #493 (Ser_Mst_Part_SP_Get ban dai ly): cung khuon phu tung cham luan chuyen nhung chay tren _dbWH va them cot chia se (SP_SharePart_Detail). MiniHTC mot CSDL => giu HAI route rieng (bai hoc #560)",
                cusTypeFactorDeadTwoIndependentReasons = "HE SO GIA THEO LOAI KHACH CHET (ban sao-dan khoi K8, ho #887/#889/#1540): (1) LEFT JOIN Ser_Mst_CusPartFactor mcpf ON mcpf.CusTypeID = NULL la LITERAL; (2) token @CusTypeID khong xuat hien trong SQL => tham so CHET HAI LOP => cot Factor LUON NULL. Port 1:1 giu Factor = null",
                partGroupIdInjection = "INJECTION THAT: strPartGroupIDList noi chuoi TRUC TIEP vao literal SQL (giong #1540)",
                innerJoinsDropRows = "K9 INNER JOIN #tbl_k8a => phu tung khong co dong nhap ket thuc nao (MaxStockInDate NULL) bi LOAI; K8 JOIN Ser_Mst_PartGroup/Ser_Mst_PartType INNER; K8 inner JOIN ser_mst_part INNER",
                kLuanChuyenFormula = "KLuanChuyen = DATEDIFF(DAY, MaxStockInDate, GETDATE()) â€” so ngay ke tu lan NHAP kho gan nhat o trang thai ket thuc ('3'); loc >= '@iNotRotateFrom' va <= '@iNotRotateTo' (bake trong nhay don)",
                guardInvalidRotate = "iNotRotateFrom > iNotRotateTo => nem Ser_Mst_Part_SP_Get_InvalidRotate (port: 400)",
                twoTreesMatch = "3B: than ham Ser_Mst_Part_SP_Get_WH md5 KHOP giua V20 va V20.2023.Release (c87f4b88)",
            });
        }).RequireAuthorization();

        app.MapGet("/api/serviceparts/{code}/inventory", async (string code, AppDbContext db, ITenantContext t,
            string? formula) =>
        {
            code = (code ?? "").Trim().ToUpperInvariant();
            var part = await db.ServiceParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code);
            if (part is null) return Results.NotFound(new { code });

            var inStock = await db.PartStocks.Where(s => s.OrgId == t.OrgId && s.PartCode == code)
                .SumAsync(s => (decimal?)s.OnHand) ?? 0m;

            // "order" = cĂ´ng thá»©c cá»§a PartOrder.cs (CHá»ˆ tá»“n kho); máº·c Ä‘á»‹nh = cĂ´ng thá»©c cá»§a Appointment/Service.RO.
            var orderShape = (formula ?? "").Trim().ToLowerInvariant() == "order";

            return Results.Ok(new
            {
                code, inStock,
                inShipment = (decimal?)null,
                inventoryQuantity = inStock,   // + inShipment khi cĂ³ mĂ´ hĂ¬nh hĂ ng Ä‘ang vá»
                formula = orderShape ? "PartOrder: CHá»ˆ tá»“n kho" : "Appointment/Service.RO: tá»“n kho + hĂ ng Ä‘ang vá»",
                inShipmentNotModelled = !orderShape,
                twoFormulaNote = "Nguá»“n dĂ¹ng HAI cĂ´ng thá»©c cho cĂ¹ng tĂªn cá»™t: mĂ n Ä‘áº·t hĂ ng KHĂ”NG cá»™ng hĂ ng Ä‘ang vá», "
                    + "mĂ n háº¹n/lá»‡nh sá»­a chá»¯a CĂ“ cá»™ng. KhĂ´ng há»£p nháº¥t â€” khĂ¡c biá»‡t lĂ  chá»§ Ä‘Ă­ch.",
                storedValueIgnored = part.InventoryQuantity,
                storedValueNote = "Cá»™t InventoryQuantity trĂªn master lĂ  DI Sáº¢N: nguá»“n khĂ´ng bao giá» ghi nĂ³. "
                    + "Tá»« #380 endpoint táº¡o/sá»­a phá»¥ tĂ¹ng KHĂ”NG nháº­n giĂ¡ trá»‹ nĂ y tá»« client ná»¯a.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/calendar/workday-offset", async (AppDbContext db, ITenantContext t,
            DateTime? date, int? days, DateTime? from) =>
        {
            var baseDate = (date ?? DateTime.Today).Date;
            var n = days ?? 0;
            // ÄĂºng nguá»“n: má»‘c lá»c lá»‹ch lĂ  HĂ”M NAY, khĂ´ng pháº£i ngĂ y Ä‘ang xĂ©t.
            var fromDate = (from ?? DateTime.Today).Date;

            // Chá»‰ NGĂ€Y LĂ€M VIá»†C má»›i Ä‘Æ°á»£c Ä‘Ă¡nh sá»‘: CalendarType = WorkingDay vĂ  StatusValue = 0.
            var workdays = await db.MstCalendars
                .Where(c => c.OrgId == t.OrgId && c.CalendarType == "WorkingDay" && c.StatusValue == "0"
                            && c.Date >= fromDate)
                .OrderBy(c => c.Date).Select(c => c.Date).ToListAsync();

            var idx = workdays.FindIndex(d => d.Date == baseDate);
            if (idx < 0)
                return Results.Ok(new
                {
                    date = baseDate, days = n, found = false,
                    resultDate = (DateTime?)null,
                    reason = "NgĂ y Ä‘ang xĂ©t KHĂ”NG náº±m trong dáº£i lá»‹ch lĂ m viá»‡c lá»c tá»« má»‘c `from`.",
                    pastDateWipesValue = baseDate < fromDate,
                    wipeNote = baseDate < fromDate
                        ? "Nguá»“n lá»c lá»‹ch tá»« HĂ”M NAY: ngĂ y duyá»‡t trong QUĂ KHá»¨ khĂ´ng khá»›p dĂ²ng nĂ o, `left join` ra NULL "
                          + "vĂ  cĂ¢u `update` GHI NULL ÄĂˆ lĂªn háº¡n cá»c Ä‘ang cĂ³."
                        : null,
                    calendarFrom = fromDate, workdayCount = workdays.Count,
                });

            var targetIdx = idx + n;
            DateTime? result = targetIdx >= 0 && targetIdx < workdays.Count ? workdays[targetIdx] : null;

            return Results.Ok(new
            {
                date = baseDate, days = n, found = true,
                resultDate = result,
                calendarExhausted = result is null,
                exhaustedNote = result is null
                    ? "Lá»‹ch lĂ m viá»‡c chÆ°a kĂ©o dĂ i Ä‘á»§ N ngĂ y â‡’ nguá»“n tráº£ NULL (khĂ´ng bĂ¡o lá»—i)."
                    : null,
                calendarDaysSpanned = result is null ? (int?)null : (int)(result.Value - baseDate).TotalDays,
                workdayIndex = idx, workdayCount = workdays.Count, calendarFrom = fromDate,
                semanticsNote = "N Ä‘áº¿m theo NGĂ€Y LĂ€M VIá»†C (nháº£y qua ngĂ y nghá»‰), khĂ´ng pháº£i cá»™ng ngĂ y lá»‹ch.",
                statusValueNote = "StatusValue = 0 nghÄ©a lĂ  NGĂ€Y LĂ€M VIá»†C; khĂ¡c 0 lĂ  ngĂ y nghá»‰ (dá»… hiá»ƒu ngÆ°á»£c).",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #843 MĂ€N Má»I: THAM Sá» Há»† THá»NG â€” `Mst_Param_{Create,Save,Update,Delete}` (`Master.cs`) =====
        // **Bá»N** Ä‘Æ°á»ng ghi cho **má»™t** báº£ng (chÆ°a ká»ƒ 2 hĂ m Ä‘á»c), **cáº£ bá»‘n LIVE** (19/22/21/19 lá»i gá»i):
        //   `:899  Create` md5 `575985ff` (144 dĂ²ng, `SaveData`=2, `Check`=**0**)
        //   `:1043 Save`   md5 `51920579` (171, `SaveData`=3, `ExecQuery`=**3**)
        //   `:1214 Update` md5 `c5a1e5f0` (153, `SaveData`=2, `Check`=**1** â†’ `this.CheckExistParam`)
        //   `:1367 Delete` md5 `c39f8d00` (148, `Raise`=**0**, `SaveData`=0)
        //   Helper `CheckExistParam` `:501` md5 `58acf006`. **3B**: **cáº£ nÄƒm md5 KHá»P** mĂ¡y 150.
        //
        // đŸ”´đŸ”´đŸ”´ **`Mst_Param_Save` XOĂ Sáº CH Cáº¢ NHĂ“M THAM Sá» Rá»’I CHĂˆN Láº I â€” THEO `ParamType`**
        //   Trong vĂ²ng láº·p tá»«ng dĂ²ng cá»§a `DataSet` gá»­i lĂªn, nguá»“n cháº¡y
        //     `delete â€¦ where (1=1) and DealerCode = @DealerCode **and ParamType = @ParamType**`
        //   rá»“i cuá»‘i vĂ²ng láº·p má»›i `SaveData("Mst_Param", dt_Mst_Param)` **cáº£ lĂ´**.
        //   â‡’ CĂ¢u xoĂ¡ **khĂ´ng** lá»c theo `ParamCode` â‡’ **toĂ n bá»™ tham sá»‘ cĂ¹ng `ParamType` cá»§a Ä‘áº¡i lĂ½ bá»‹ xoĂ¡**,
        //     vĂ  chá»‰ nhá»¯ng dĂ²ng **cĂ³ trong gĂ³i gá»­i lĂªn** Ä‘Æ°á»£c chĂ¨n láº¡i.
        //   â‡’ Client gá»­i **thiáº¿u** má»™t tham sá»‘ cá»§a nhĂ³m â‡’ tham sá»‘ Ä‘Ă³ **biáº¿n máº¥t khĂ´ng má»™t lá»i bĂ¡o**.
        //     ÄĂ¢y lĂ  ngá»¯ nghÄ©a **"thay cáº£ nhĂ³m"** nhÆ°ng tĂªn hĂ m chá»‰ lĂ  `Save` â€” khĂ´ng cĂ³ gĂ¬ trong tĂªn hay chá»¯ kĂ½
        //     nĂ³i ráº±ng gĂ³i pháº£i **Ä‘áº§y Ä‘á»§**.
        //   đŸ”´ CĂ¢u xoĂ¡ cĂ²n náº±m **trong vĂ²ng láº·p**: N dĂ²ng â‡’ cháº¡y delete **N láº§n** trĂªn cĂ¹ng pháº¡m vi (láº§n 2 trá»Ÿ Ä‘i
        //     xoĂ¡ 0 dĂ²ng) â€” vĂ´ háº¡i vá» káº¿t quáº£ nhÆ°ng cho tháº¥y khá»‘i nĂ y vá»‘n Ä‘Æ°á»£c viáº¿t cho **má»™t** dĂ²ng.
        //
        // đŸ”´đŸ”´đŸ”´ **Bá»N HĂ€M GHI, HAI PHáº M VI CSDL KHĂC NHAU**
        //   `Save`  : `_dbMain` + `_dbWH` + **`_dbDealer`** (cáº£ xoĂ¡ láº«n chĂ¨n, cĂ³ gĂ¡c `bNeedTransaction_Dealer`)
        //   `Create`/`Update`/`Delete`: **chá»‰** `_dbMain` + `_dbWH` â€” **khĂ´ng há»** khai `_dbDealer`.
        //   â‡’ `Mst_Param` á»Ÿ **DB Ä‘áº¡i lĂ½** chá»‰ Ä‘Æ°á»£c cáº­p nháº­t qua **Ä‘Ăºng má»™t** trong bá»‘n Ä‘Æ°á»ng. ThĂªm/sá»­a/xoĂ¡ láº» má»™t
        //     tham sá»‘ â‡’ DB Ä‘áº¡i lĂ½ **giá»¯ nguyĂªn giĂ¡ trá»‹ cÅ©**; chá»‰ khi ai Ä‘Ă³ báº¥m "lÆ°u cáº£ nhĂ³m" nĂ³ má»›i Ä‘á»“ng bá»™ láº¡i.
        //   â‡’ CĂ¹ng há» #841 (`Ser_CustomerCareBth`: Create 3 CSDL / Delete 1) nhÆ°ng **rá»™ng hÆ¡n** â€” á»Ÿ Ä‘Ă¢y lá»‡ch trĂªn
        //     **ba** hĂ m chá»© khĂ´ng pháº£i má»™t.
        //
        // đŸ”´đŸ”´ **#404 â€” `Create` KHĂ”NG CĂ“ GUARD, `Update` THĂŒ CĂ“**
        //   Ăp **#403**, trĂ­ch **trá»n** danh sĂ¡ch region cá»§a `Mst_Param_Create`: `#region // temp` Â· `#region // Init:` Â·
        //   `#region // Save data` Â· `#region // Return` Â· catch Â· finally â€” **khĂ´ng cĂ³ `#region Check`**; `Raise`=0.
        //   `Mst_Param_Update` thĂ¬ cĂ³ `#region //Check` gá»i `this.CheckExistParam(â€¦)` (nĂ©m `Mst_Param_NotExist`).
        //   â ï¸ **Äá»«ng suy vá»™i thĂ nh "táº¡o trĂ¹ng Ä‘Æ°á»£c"**: cĂ¢u xoĂ¡ cá»§a `Mst_Param_Delete` chĂº thĂ­ch tháº³ng
        //     `and ParamCode = @ParamCode **-- PK**` â‡’ khoĂ¡ chĂ­nh lĂ  `(DealerCode, ParamCode)`, nĂªn DB **váº«n cháº·n** trĂ¹ng.
        //     Háº­u quáº£ tháº­t lĂ  **hĂ¬nh thá»©c lá»—i**: ngÆ°á»i dĂ¹ng nháº­n ngoáº¡i lá»‡ SQL/.NET thĂ´ thay vĂ¬ mĂ£ lá»—i nghiá»‡p vá»¥
        //     `Mst_Param_Exist` â€” Ä‘Ăºng kiá»ƒu #824. Ghi Ä‘Ăºng má»©c Ä‘Ă³, khĂ´ng hÆ¡n.
        //
        // đŸ”´ **`Mst_Param_Delete` â€” `#region //Check` Rá»–NG**: `#region //Check` rá»“i `#endregion` **ngay dĂ²ng káº¿ tiáº¿p**.
        //   â‡’ **XĂ¡c nháº­n** nhĂ£n "zero guard" mĂ  #825 gĂ¡n cho hĂ m nĂ y lĂ  **ÄĂNG** â€” khĂ¡c `JDPowerTerm_Delete` (#842)
        //     nÆ¡i nhĂ£n áº¥y sai. â‡’ Danh sĂ¡ch 16 cá»§a #825 hiá»‡n **Ä‘Ă£ Ä‘á»c tay 3**: 1 sai (#842), 2 Ä‘Ăºng.
        //   â‡’ XoĂ¡ tham sá»‘ khĂ´ng tá»“n táº¡i váº«n **bĂ¡o thĂ nh cĂ´ng** (delete khá»›p 0 dĂ²ng).
        //
        // đŸ”´ **`CheckExistParam` tra `(ParamCode, DealerCode)` nhÆ°ng `Update` GHI Láº I chĂ­nh hai cá»™t áº¥y**:
        //   `dt_Param.Rows[0]["DealerCode"] = strDealerCode; alColumnEffective.Add("DealerCode");`
        //   `dt_Param.Rows[0]["ParamCode"]  = strParamCode;  alColumnEffective.Add("ParamCode");`
        //   Hai giĂ¡ trá»‹ nĂ y **chĂ­nh lĂ ** thá»© vá»«a dĂ¹ng Ä‘á»ƒ tĂ¬m ra dĂ²ng â‡’ **gĂ¡n láº¡i Ä‘Ăºng giĂ¡ trá»‹ cÅ©**, vĂ  váº«n Ä‘Æ°á»£c
        //   Ä‘Æ°a vĂ o `alColumnEffective` â‡’ **hai cá»™t thá»«a trong cĂ¢u UPDATE**, trong Ä‘Ă³ cĂ³ **cá»™t khoĂ¡ chĂ­nh**.
        // đŸ”´ `CheckExistParam` dĂ¹ng `"top 1 *"` vá»›i `strClauseOrderBy = ""` â€” `top 1` **khĂ´ng `ORDER BY`** (#415).
        // âª `ParamType` **khĂ´ng** thuá»™c khoĂ¡ â‡’ `Update` cĂ³ thá»ƒ Ä‘á»•i `ParamType` cá»§a má»™t tham sá»‘, vĂ  sau Ä‘Ă³
        //   `Mst_Param_Save` cá»§a nhĂ³m **cÅ©** sáº½ khĂ´ng cĂ²n tháº¥y nĂ³ â€” hai Ä‘Æ°á»ng ghi nhĂ¬n báº£ng báº±ng hai khoĂ¡ khĂ¡c nhau.
        // đŸ“Œ Mini: `POST`/`PUT`/`DELETE /api/params` + `POST /api/params/save-by-type` â€” báº£n `save-by-type` **Ä‘áº¿m vĂ 
        //   tráº£ vá»** Ä‘Ăºng nhá»¯ng tham sá»‘ sáº½ bá»‹ xoĂ¡ vĂ¬ váº¯ng máº·t trong gĂ³i (nguá»“n xoĂ¡ im láº·ng), vĂ  `POST` **thĂªm** guard
        //   trĂ¹ng mĂ£ Ä‘á»ƒ tráº£ mĂ£ lá»—i nghiá»‡p vá»¥ thay vĂ¬ ngoáº¡i lá»‡ SQL.
        app.MapPost("/api/params", async (MstParamDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.ParamCode ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "thieu ParamCode" });
            var dup = await db.Masters.AnyAsync(m => m.OrgId == t.OrgId && m.Category == "Mst_Param" && m.Code == code);
            if (dup)
            {
                return Results.Conflict(new
                {
                    error = "Mst_Param_Exist", paramCode = code,
                    sourceHasNoSuchGuard = "nguon Mst_Param_Create KHONG co #region Check nao => trung ma bat ra ngoai le SQL/.NET tho (PK la DealerCode+ParamCode) thay vi ma loi nghiep vu",
                });
            }
            var row = new MasterItem
            {
                OrgId = t.OrgId, Category = "Mst_Param", Code = code,
                Name = dto.ParamValue ?? "", ParentCode = dto.ParamType, Status = "1",
            };
            db.Masters.Add(row); await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, paramCode = row.Code, paramValue = row.Name, paramType = row.ParentCode });
        }).RequireAuthorization();


        app.MapPut("/api/params/{code}", async (string code, MstParamDto dto, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var row = await db.Masters.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.Category == "Mst_Param" && m.Code == c);
            if (row is null) return Results.NotFound(new { error = "Mst_Param_NotExist", paramCode = c });
            if (dto.ParamValue != null) row.Name = dto.ParamValue;
            var typeChanged = dto.ParamType != null && dto.ParamType != row.ParentCode;
            if (dto.ParamType != null) row.ParentCode = dto.ParamType;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, paramCode = row.Code, paramValue = row.Name, paramType = row.ParentCode,
                typeChanged,
                sourceRewritesItsOwnLookupKeys = "NGUON Mst_Param_Update ghi lai DUNG HAI COT vua dung de tim ra dong: dt_Param.Rows[0][DealerCode] = strDealerCode va [ParamCode] = strParamCode, ca hai van duoc them vao alColumnEffective => HAI COT THUA trong cau UPDATE, trong do co COT KHOA CHINH",
                typeChangeSplitsTheTwoWritePaths = "ParamType KHONG thuoc khoa => Update co the doi ParamType cua mot tham so, va sau do Mst_Param_Save cua nhom CU se khong con thay no â€” hai duong ghi nhin bang bang HAI KHOA khac nhau",
            });
        }).RequireAuthorization();


        app.MapDelete("/api/params/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var row = await db.Masters.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.Category == "Mst_Param" && m.Code == c);
            if (row is null)
            {
                return Results.NotFound(new
                {
                    error = "Mst_Param_NotExist", paramCode = c,
                    confirms825ZeroGuardLabel = "#843 XAC NHAN nhan zero-guard ma #825 gan cho Mst_Param_Delete la DUNG: #region //Check roi #endregion NGAY DONG KE TIEP => region RONG (dang d cua #728), Raise=0 => xoa tham so khong ton tai van bao THANH CONG. Khac JDPowerTerm_Delete (#842) noi nhan ay SAI => danh sach 16 cua #825 hien da doc tay 3: 1 sai, 2 dung",
                });
            }
            db.Masters.Remove(row); await db.SaveChangesAsync();
            return Results.Ok(new
            {
                paramCode = c,
                sourceDeleteTouchesTwoDbsOnly = "nguon Mst_Param_Delete chi chay tren _dbMain + _dbWH, KHONG khai _dbDealer => DB dai ly giu nguyen gia tri cu sau khi xoa",
            });
        }).RequireAuthorization();


        app.MapPost("/api/params/save-by-type", async (MstParamSaveByTypeDto dto, AppDbContext db, ITenantContext t) =>
        {
            var type = (dto.ParamType ?? "").Trim();
            if (type.Length == 0) return Results.BadRequest(new { error = "thieu ParamType" });
            var incoming = (dto.Items ?? new List<MstParamDto>())
                .Where(x => !string.IsNullOrWhiteSpace(x.ParamCode))
                .GroupBy(x => x.ParamCode!.Trim()).ToDictionary(g => g.Key, g => g.Last());
            var existing = await db.Masters
                .Where(m => m.OrgId == t.OrgId && m.Category == "Mst_Param" && m.ParentCode == type).ToListAsync();
            // NGUON xoa SACH ca nhom roi chen lai => tham so vang mat trong goi bi MAT IM LANG. Mini DEM va TRA VE.
            var wouldBeWiped = existing.Where(e => !incoming.ContainsKey(e.Code))
                .Select(e => new { e.Code, e.Name }).ToList();
            if (wouldBeWiped.Count > 0 && dto.AllowWipe != true)
            {
                return Results.Conflict(new
                {
                    error = "goi gui len THIEU tham so cua nhom", paramType = type,
                    wouldBeWipedCount = wouldBeWiped.Count, wouldBeWiped,
                    hint = "goi lai voi allowWipe=true neu that su muon xoa chung",
                    sourceWipesSilently = "NGUON Mst_Param_Save xoa ca nhom roi chen lai ma KHONG canh bao",
                });
            }
            foreach (var e in existing.Where(e => !incoming.ContainsKey(e.Code))) db.Masters.Remove(e);
            foreach (var kv in incoming)
            {
                var cur = existing.FirstOrDefault(e => e.Code == kv.Key);
                if (cur is null)
                {
                    db.Masters.Add(new MasterItem
                    {
                        OrgId = t.OrgId, Category = "Mst_Param", Code = kv.Key,
                        Name = kv.Value.ParamValue ?? "", ParentCode = type, Status = "1",
                    });
                }
                else cur.Name = kv.Value.ParamValue ?? cur.Name;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                paramType = type, saved = incoming.Count, wipedCount = wouldBeWiped.Count, wiped = wouldBeWiped,
                sourceDeletesWholeTypeNotOneCode = "NGUON: trong vong lap tung dong, delete ... where (1=1) and DealerCode = @DealerCode and ParamType = @ParamType â€” KHONG loc theo ParamCode => TOAN BO tham so cung ParamType cua dai ly bi xoa, chi nhung dong CO trong goi duoc chen lai => client gui THIEU mot tham so thi tham so do BIEN MAT khong mot loi bao. Ten ham chi la Save, khong co gi noi rang goi phai DAY DU",
                sourceDeleteSitsInsideTheLoop = "cau xoa nam TRONG vong lap: N dong => chay delete N lan tren cung pham vi (lan 2 tro di xoa 0 dong) â€” vo hai ve ket qua nhung cho thay khoi nay von duoc viet cho MOT dong",
                fourWritePathsTwoDbScopes = "BON HAM GHI, HAI PHAM VI CSDL: Save chay _dbMain + _dbWH + _dbDealer (ca xoa lan chen, co gac bNeedTransaction_Dealer) con Create/Update/Delete CHI _dbMain + _dbWH, khong he khai _dbDealer => Mst_Param o DB dai ly chi duoc cap nhat qua DUNG MOT trong bon duong; them/sua/xoa le mot tham so thi DB dai ly GIU NGUYEN gia tri cu. Cung ho #841 nhung rong hon â€” lech tren BA ham chu khong phai mot",
                createHasNoGuardButPkStillBlocks = "#404: Mst_Param_Create KHONG co #region Check nao (trich tron danh sach region theo #403: temp / Init / Save data / Return / catch / finally), Raise=0; con Mst_Param_Update CO CheckExistParam. NHUNG dung suy voi thanh tao-trung-duoc: cau xoa cua Delete chu thich thang and ParamCode = @ParamCode -- PK => khoa chinh la (DealerCode, ParamCode) nen DB VAN chan trung. Hau qua that la HINH THUC LOI: nguoi dung nhan ngoai le SQL/.NET tho thay vi ma loi nghiep vu Mst_Param_Exist (kieu #824)",
                checkExistParamTopOneNoOrderBy = "CheckExistParam dung top 1 * voi strClauseOrderBy rong â€” top 1 KHONG ORDER BY (#415)",
                twoMachinesVerified843 = "md5 chuan hoa CA NAM ham tren may 150 KHOP laptop: Create 575985ff, Save 51920579, Update c5a1e5f0, Delete c39f8d00, CheckExistParam 58acf006",
            });
        }).RequireAuthorization();

        // Tham sá»‘ há»‡ thá»‘ng Ä‘á»c thĂ´ (`myUtils_GetParamsRaw`) â€” nguá»“n CRASH khi thiáº¿u báº£n ghi.
        app.MapGet("/api/params/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = (code ?? "").Trim();
            var rows = await db.Masters
                .Where(m => m.OrgId == t.OrgId && m.Category == "Mst_Param" && m.Code == code)
                .Select(m => m.Name).ToListAsync();

            return Results.Ok(new
            {
                code, found = rows.Count > 0,
                value = rows.FirstOrDefault(),          // nguá»“n: top 1 KHĂ”NG order by
                matchCount = rows.Count,
                ambiguous = rows.Count > 1,
                sourceCrashesWhenMissing = rows.Count == 0,
                crashNote = rows.Count == 0
                    ? "Nguá»“n Ä‘á»c Rows[0][0] mĂ  KHĂ”NG kiá»ƒm Rows.Count â‡’ thiáº¿u tham sá»‘ lĂ  NĂ‰M Lá»–I CHá»ˆ Sá», "
                      + "khĂ´ng pháº£i tráº£ rá»—ng. MiniHTC tráº£ found = false thay vĂ¬ nĂ©m."
                    : null,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #428 TRA Báº¢N TIN Ká»¸ THUáº¬T (`Blt_BulletinSearch`) â€” Ă´ **GHI CHĂ** khĂ´ng bao giá» ra káº¿t quáº£ =====
        // TRACE: `FrmBulletinHTCSearch` â†’ `BltBulletin.Blt_BulletinSearch` (`BltBulletin.cs:801`)
        //   â†’ WS `Blt_Bulletin_Get` â†’ biz **`Blt_Bulletin_Get_20210224`** (`BizCarSv.Bulletin.cs:2523`).
        //   â ï¸ CĂ³ **11 hĂ m cĂ¹ng há» `Blt_Bulletin_Get*`** trong má»™t file; WS chá»‰ gá»i báº£n `_20210224`.
        //
        // đŸ”´ **Lá»–I THáº¬T â€” HAI QUY Æ¯á»C Dá»°NG Má»†NH Äá»€ TRá»˜N TRONG CĂ™NG Má»˜T HĂ€M** (cĂ¹ng gá»‘c vá»›i #427):
        //   Biz dĂ¹ng `BuildClause` cho `BulletinID` Â· `BulletinNo` Â· `CreateDate` Â· `UserCreate` Â· `VinNo`
        //     â‡’ chuá»—i truyá»n vĂ o **PHáº¢I kĂ¨m toĂ¡n tá»­** (`"like%abc%"`, `">=2026-01-01"`).
        //   nhÆ°ng dĂ¹ng `BuildClauseConditionSingle("and", "si.Remark", **"like"**, @p, giĂ¡ trá»‹)` cho `Remark`
        //     â‡’ hĂ m nĂ y **tá»± cáº¥p toĂ¡n tá»­** vĂ  Ä‘Æ°a giĂ¡ trá»‹ vĂ o tham sá»‘ **NGUYĂN VÄ‚N** (Ä‘á»c thĂ¢n: nĂ³ chá»‰
        //       `string.Format("{0} ({1} {2} {3})")` rá»“i `AddRange(paramName, paramValue)`, **khĂ´ng cáº¯t gĂ¬ cáº£**).
        //   MĂ  táº§ng service láº¡i dá»±ng `strRemarkConditionList = "like" + "%abc%"` cho **cáº£ hai** loáº¡i nhÆ° nhau.
        //   â‡’ Vá»›i Remark, cĂ¢u SQL thĂ nh `si.Remark like @p` vá»›i `@p = "like%abc%"`
        //     â‡’ **tĂ¬m nhá»¯ng ghi chĂº báº¯t Ä‘áº§u báº±ng Ä‘Ăºng chá»¯ "like"**. NgÆ°á»i dĂ¹ng gĂµ gĂ¬ cÅ©ng ra **rá»—ng**.
        //     KhĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o â€” Ă´ tĂ¬m kiáº¿m chá»‰ Ä‘Æ¡n giáº£n lĂ  khĂ´ng bao giá» khá»›p.
        //   đŸ“Œ MiniHTC lá»c Remark báº±ng **chá»©a (contains)** Ä‘Ăºng Ă½ Ä‘á»‹nh cá»§a mĂ n, vĂ  tráº£ cá» `remarkFilterBrokenInSource`.
        //
        // đŸ“Œ **Káº¾T QUáº¢ Ă‚M TĂNH Ä‘Ă£ kiá»ƒm** (Ä‘á»«ng "phĂ¡t hiá»‡n" láº¡i): service ná»‘i `"like"` + `"%x%"` **KHĂ”NG cĂ³ dáº¥u cĂ¡ch**
        //   (`"like%x%"`) cho BulletinNo/Vin/Remark, chá»‰ `UserCreate` cĂ³ dáº¥u cĂ¡ch (`"like "`). Vá»›i `BuildClause` thĂ¬
        //   **khĂ´ng sao**: nĂ³ nháº­n diá»‡n tiá»n tá»‘ báº±ng `StartsWith("LIKE")` rá»“i cáº¯t Ä‘Ăºng `Substring(4)` â‡’ ba Ă´ kia cháº¡y Ä‘Ăºng.
        //   Chá»‰ `Remark` há»ng, vĂ¬ nĂ³ Ä‘i vĂ o hĂ m KHĂC.
        //
        // đŸ”´ **THAM Sá» CHáº¾T**: service khai `strIsActive` nhÆ°ng khi gá»i WS láº¡i truyá»n cá»©ng `Constants.Flag.Active`
        //   (= `"1"`) â‡’ **khĂ´ng bao giá» tra Ä‘Æ°á»£c báº£n tin Ä‘Ă£ ngá»«ng hiá»‡u lá»±c**. ÄĂ¢y lĂ  ca **thá»© tÆ°** cĂ¹ng kiá»ƒu
        //   (#410 mĂ£ Ä‘áº¡i lĂ½ bá»‹ thay báº±ng phiĂªn Ä‘Äƒng nháº­p Â· #420 tá»± gĂ¡n chĂ­nh nĂ³ Â· #423 tĂªn nĂ³i sai khĂ¡i niá»‡m).
        // â ï¸ Khoáº£ng ngĂ y dá»±ng thĂ nh `">=from|<=to"` (giá»‘ng #406) vĂ  Ă¡p lĂªn `si.CreateDate`.
        // â ï¸ `BuildClause` gá»i `.ToUpper()` lĂªn **cáº£ giĂ¡ trá»‹ tham sá»‘** â‡’ dá»¯ liá»‡u lÆ°u chá»¯ thÆ°á»ng cĂ³ thá»ƒ khĂ´ng khá»›p.
        // ===== đŸ”´ #429 BĂO CĂO CHIáº¾N Dá»CH THEO Äáº I LĂ (`Ser_CampaignDealerRpt`) =====
        // TRACE: `FrmCamExportRpt` (722 dĂ²ng) â†’ `Ser_CampaignDealerRpt` / `_WH` tuá»³ Ă´ "toĂ n bá»™ lá»‹ch sá»­"
        //   â†’ WS (`WSCarSv.asmx.cs:13161`) â†’ biz (`BizCarSv.Service.Report.cs:3323`).
        //
        // đŸ”´ **Má»˜T THAM Sá» Äáº I LĂ, HAI Báº¢NG á» HAI CSDL** (cĂ¹ng kiá»ƒu #420, nhÆ°ng náº·ng hÆ¡n):
        //   `zzzzClauseWhereDealerCodeConditionList` Ä‘Æ°á»£c nhĂ©t vĂ o **Cáº¢ HAI**:
        //     Â· `#tbl_cam`  â† `from [@strDBName_CommonCenter].[dbo].Ser_Campaign` (**CSDL TRUNG TĂ‚M**)
        //     Â· `#tbl_ro`   â† `from ser_ro` (CSDL Ä‘áº¡i lĂ½)
        //   â‡’ Lá»c "Ä‘áº¡i lĂ½ X" Ä‘Ă²i **chiáº¿n dá»‹ch cÅ©ng pháº£i mang mĂ£ Ä‘áº¡i lĂ½ X**. Náº¿u chiáº¿n dá»‹ch Ä‘Æ°á»£c khai á»Ÿ trung
        //     tĂ¢m dÆ°á»›i má»™t mĂ£ khĂ¡c (hoáº·c Ä‘á»ƒ trá»‘ng), táº­p `#tbl_cam` **rá»—ng** â‡’ má»i phĂ©p ná»‘i sau Ä‘Ă³ rá»—ng theo
        //     â‡’ **bĂ¡o cĂ¡o tráº¯ng**, trĂ´ng y há»‡t "Ä‘áº¡i lĂ½ nĂ y khĂ´ng tham gia chiáº¿n dá»‹ch nĂ o".
        //
        // đŸ“Œ **Káº¾T QUáº¢ Ă‚M TĂNH â€” Ä‘Ă£ kiá»ƒm, KHĂ”NG pháº£i bug** (ghi Ä‘á»ƒ lÆ°á»£t sau khá»i dĂ² láº¡i):
        //   Khá»‘i gá»™p táº§ng 1 (`#tbl_ser_ROPartItems`) cĂ³ `group by` chá»©a **chĂ­nh cĂ¡c cá»™t Ä‘ang Ä‘Æ°á»£c `sum`**
        //     (`Factor`, `Price`, `Quantity`, `VAT`) â€” nhĂ¬n ráº¥t giá»‘ng lá»—i gá»™p sai. **NhÆ°ng** ngay sau Ä‘Ă³ cĂ³
        //     táº§ng 2 (`#tbl_ser_ROPartItems_PartAmount`) gá»™p láº¡i theo `ROID + CamID` â‡’ tá»•ng cuá»‘i **Ä‘Ăºng**.
        //     Hai táº§ng gá»™p bĂ¹ nhau; Ä‘á»c má»™t táº§ng rá»“i káº¿t luáº­n lĂ  sai.
        //   â ï¸ CĂ³ má»™t khá»‘i `#tmpAmount` dĂ¹ng `full outer join` **Ä‘Ă£ bá»‹ comment trá»n váº¹n** â€” báº£n ACTIVE lĂ 
        //     hai khá»‘i gá»™p riĂªng rá»“i ná»‘i sau. Port theo dĂ²ng active.
        //
        // â ï¸ Tiá»n **cĂ´ng** tĂ­nh `Factor Ă— Price` (**khĂ´ng** nhĂ¢n sá»‘ lÆ°á»£ng), tiá»n **phá»¥ tĂ¹ng** tĂ­nh
        //   `Factor Ă— Price Ă— Quantity` â€” báº¥t Ä‘á»‘i xá»©ng CĂ“ CHá»¦ Ă, giá»‘ng há»‡t lá»‡ #303.
        // â ï¸ VAT lĂ  **pháº§n trÄƒm** (`Ă— VAT Ă— 0.01`), khĂ´ng pháº£i há»‡ sá»‘ 0..1.
        // â ï¸ `#tbl_ro` chá»‰ láº¥y lá»‡nh `Status = 'FNS'` (Ä‘Ă£ hoĂ n táº¥t) vĂ  ná»‘i `ser_customer`/`ser_car` báº±ng
        //   **ná»‘i TRONG** kĂ¨m `DealerCode` á»Ÿ cáº£ hai váº¿ â‡’ xe/khĂ¡ch lá»‡ch Ä‘áº¡i lĂ½ lĂ  **máº¥t dĂ²ng**.
        app.MapGet("/api/report/campaign-dealer", async (AppDbContext db, ITenantContext t,
            string? camNo, string? dealer, DateTime? fromDate, DateTime? toDate) =>
        {
            // #tbl_cam â€” nguá»“n lá»c chiáº¿n dá»‹ch báº±ng CĂ™NG mĂ£ Ä‘áº¡i lĂ½ dĂ¹ng cho lá»‡nh sá»­a.
            var camQ = db.Campaigns.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(camNo)) camQ = camQ.Where(c => c.CamNo == camNo!.Trim());
            var cams = await camQ.AsNoTracking().ToListAsync();
            var camIds = cams.Select(c => c.CamNo).ToHashSet();   // Campaign: khoa nghiep vu la CamNo (khong co cot CamID)

            // #tbl_ro â€” chá»‰ lá»‡nh Ä‘Ă£ hoĂ n táº¥t.
            var roQ = db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.Status == "Finished");
            if (!string.IsNullOrWhiteSpace(dealer)) roQ = roQ.Where(r => r.DealerCode == dealer!.Trim());
            if (fromDate.HasValue) roQ = roQ.Where(r => r.CheckInDate >= fromDate.Value.Date);
            if (toDate.HasValue) roQ = roQ.Where(r => r.CheckInDate <= toDate.Value.Date);
            var ros = await roQ.AsNoTracking().ToListAsync();
            var roIds = ros.Select(r => r.Id).ToHashSet();

            var partItems = (await db.RoPartItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .AsNoTracking().ToListAsync()).Where(i => i.CamID != null && camIds.Contains(i.CamID!)).ToList();
            var svcItems = (await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .AsNoTracking().ToListAsync()).Where(i => i.CamID != null && camIds.Contains(i.CamID!)).ToList();

            // Tiá»n: phá»¥ tĂ¹ng CĂ“ nhĂ¢n sá»‘ lÆ°á»£ng, cĂ´ng KHĂ”NG. VAT lĂ  pháº§n trÄƒm.
            var partAmt = partItems.GroupBy(i => (i.RoId, i.CamID!))
                .ToDictionary(g => g.Key, g => g.Sum(i =>
                    i.Factor * i.NeedQty * i.UnitPrice
                  + i.Factor * i.NeedQty * i.UnitPrice * i.Vat * 0.01m));
            var svcAmt = svcItems.GroupBy(i => (i.RoId, i.CamID!))
                .ToDictionary(g => g.Key, g => g.Sum(i =>
                    i.Factor * i.Price + i.Factor * i.Price * i.Vat * 0.01m));

            var keys = partAmt.Keys.Union(svcAmt.Keys).ToList();
            var roById = ros.ToDictionary(r => r.Id);
            var camByCode = cams.GroupBy(c => c.CamNo)
                .ToDictionary(g => g.Key, g => g.First());

            var rows = keys.Select(k =>
            {
                var ro = roById[k.Item1];
                camByCode.TryGetValue(k.Item2, out var cam);
                var pa = partAmt.TryGetValue(k, out var p) ? p : 0m;
                var sa = svcAmt.TryGetValue(k, out var s) ? s : 0m;
                return new
                {
                    roId = ro.Id, roNo = ro.RONo, dealerCode = ro.DealerCode,
                    checkInDate = ro.CheckInDate, km = ro.Km, cusRequest = ro.CusRequest,
                    camId = k.Item2, camNo = cam?.CamNo, camName = cam?.CamName,
                    partAmount = pa, serviceAmount = sa, sumAmount = pa + sa,
                };
            }).OrderBy(x => x.roNo).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                campaignCount = cams.Count, finishedRoCount = ros.Count,
                grandPartAmount = rows.Sum(r => r.partAmount),
                grandServiceAmount = rows.Sum(r => r.serviceAmount),
                dealerFilterOnCampaignNote = "Nguá»“n nhĂ©t CĂ™NG má»‡nh Ä‘á» mĂ£ Ä‘áº¡i lĂ½ vĂ o Cáº¢ HAI báº£ng: Ser_Campaign á»Ÿ "
                    + "CSDL TRUNG TĂ‚M vĂ  ser_ro á»Ÿ CSDL Ä‘áº¡i lĂ½. Náº¿u chiáº¿n dá»‹ch khai á»Ÿ trung tĂ¢m dÆ°á»›i mĂ£ khĂ¡c (hoáº·c "
                    + "Ä‘á»ƒ trá»‘ng) thĂ¬ #tbl_cam rá»—ng â‡’ BĂO CĂO TRáº®NG, trĂ´ng y há»‡t 'Ä‘áº¡i lĂ½ khĂ´ng tham gia chiáº¿n dá»‹ch'. "
                    + "MiniHTC chá»‰ lá»c Ä‘áº¡i lĂ½ trĂªn Lá»†NH Sá»¬A.",
                // ===== #430 Äá»I CHIáº¾U TWIN `Ser_CampaignDealerRpt_WH` (`WH.cs:8791-9164`) =====
                // Äáº¿m chuá»—i 8 má»‘c: `Status='FNS'` 1=1 Â· `zzzzClauseWhereDealerCodeConditionList` **5=5** Â·
                //   `full outer join` 1=1 (comment cáº£ hai bĂªn) Â· `ropAmount` 4=4 Â· `rsiAmount` 4=4 Â· `group by` 5=5.
                // â‡’ **KHĂ”NG lá»‡ch nghiá»‡p vá»¥.** Hai khĂ¡c biá»‡t duy nháº¥t:
                //   â‘  `strDBName_CommonCenter` 3 á»Ÿ Main, **0** á»Ÿ `_WH` â€” báº£n kho Ä‘á»c `Ser_Campaign` **cá»¥c bá»™**
                //     thay vĂ¬ CSDL trung tĂ¢m (Ä‘Ăºng báº£n cháº¥t háº­u tá»‘ `_WH`).
                //   â‘¡ Báº£n Main cĂ³ **báº£y** cĂ¢u `drop table` dá»n báº£ng táº¡m; báº£n `_WH` **bá» háº¿t**. KhĂ´ng Ä‘á»•i káº¿t quáº£
                //     (báº£ng `#temp` tá»± huá»· khi phiĂªn káº¿t ná»‘i Ä‘Æ°á»£c Ä‘áº·t láº¡i) nhÆ°ng lĂ  khĂ¡c biá»‡t vá» vá»‡ sinh tĂ i nguyĂªn.
                // â ï¸ BĂ i há»c Ä‘o lÆ°á»ng: láº§n bound Ä‘áº§u tĂ´i cáº¯t hĂ m Main báº±ng má»‘c `public DataSet` nĂªn **láº¥n sang**
                //   hai hĂ m `private void CheckExistRptKPI*` phĂ­a sau â‡’ diff nhiá»…u. Má»‘c káº¿t thĂºc pháº£i gá»“m **cáº£**
                //   `private void` / `private DataSet`, khĂ´ng chá»‰ `public DataSet`.
                // đŸ“ Thá»‘ng kĂª twin `_WH` tá»›i #430: **giá»‘ng nghiá»‡p vá»¥ 6** (#406/#407/#409/#418/#426/#430) Â·
                //   **lá»‡ch tháº­t 3** (#378/#413/#422) â‡’ 3/9.
                whTwinNote = "Ser_CampaignDealerRpt_WH: Ä‘áº¿m chuá»—i 8 má»‘c Ä‘á»u báº±ng nhau â‡’ KHĂ”NG lá»‡ch nghiá»‡p vá»¥. "
                    + "KhĂ¡c biá»‡t: báº£n kho Ä‘á»c Ser_Campaign Cá»¤C Bá»˜ (khĂ´ng qua CSDL trung tĂ¢m) vĂ  bá» háº¿t báº£y cĂ¢u "
                    + "drop table dá»n báº£ng táº¡m.",
                twoStageAggregateNote = "KIá»‚M Rá»’I, KHĂ”NG pháº£i bug: táº§ng gá»™p 1 cĂ³ group by chá»©a chĂ­nh cĂ¡c cá»™t Ä‘ang "
                    + "sum (Factor/Price/Quantity/VAT) â€” nhĂ¬n nhÆ° gá»™p sai â€” nhÆ°ng táº§ng gá»™p 2 gá»™p láº¡i theo ROID+CamID "
                    + "nĂªn tá»•ng cuá»‘i Ä‘Ăºng. Hai táº§ng bĂ¹ nhau.",
                deadBlockNote = "Khá»‘i #tmpAmount dĂ¹ng full outer join Ä‘Ă£ bá»‹ COMMENT trá»n váº¹n; báº£n active lĂ  hai "
                    + "khá»‘i gá»™p riĂªng rá»“i ná»‘i sau. Port theo dĂ²ng active.",
                amountFormulaNote = "Tiá»n CĂ”NG = Factor Ă— Price (KHĂ”NG nhĂ¢n sá»‘ lÆ°á»£ng); tiá»n PHá»¤ TĂ™NG = Factor Ă— "
                    + "Price Ă— Quantity. VAT lĂ  PHáº¦N TRÄ‚M (Ă— 0.01). Báº¥t Ä‘á»‘i xá»©ng cĂ³ chá»§ Ă½, giá»‘ng lá»‡ #303.",
                innerJoinNote = "Nguá»“n ná»‘i ser_customer/ser_car báº±ng ná»‘i TRONG kĂ¨m DealerCode á»Ÿ cáº£ hai váº¿ â‡’ xe "
                    + "hoáº·c khĂ¡ch lá»‡ch Ä‘áº¡i lĂ½ lĂ  Máº¤T DĂ’NG.",
                rows,
            });
        }).RequireAuthorization();


        app.MapGet("/api/bulletins/search", async (AppDbContext db, ITenantContext t,
            string? bulletinId, string? bulletinNo, DateTime? createDateFrom, DateTime? createDateTo,
            string? remark, string? userCreate, string? vin, bool? includeInactive, bool? getDetail) =>
        {
            var qy = db.Bulletins.Where(b => b.OrgId == t.OrgId);

            // Nguá»“n ghim cá»©ng Flag.Active â€” tham sá»‘ strIsActive cá»§a service KHĂ”NG Ä‘Æ°á»£c dĂ¹ng.
            var wantInactive = includeInactive ?? false;
            if (!wantInactive) qy = qy.Where(b => b.FlagActive == "1");

            if (!string.IsNullOrWhiteSpace(bulletinId))
                qy = qy.Where(b => b.Id.ToString() == bulletinId!.Trim());
            if (!string.IsNullOrWhiteSpace(bulletinNo))
                qy = qy.Where(b => b.BulletinNo.Contains(bulletinNo!.Trim()));
            if (createDateFrom.HasValue) qy = qy.Where(b => b.CreateDate >= createDateFrom.Value.Date);
            if (createDateTo.HasValue) qy = qy.Where(b => b.CreateDate <= createDateTo.Value.Date);

            var items = await qy.AsNoTracking().ToListAsync();

            // đŸ”´ Remark: nguá»“n Há»NG (tĂ¬m chuá»—i "likeâ€¦"). MiniHTC lĂ m Ä‘Ăºng Ă½ Ä‘á»‹nh = CHá»¨A.
            var remarkQ = (remark ?? "").Trim();
            if (remarkQ.Length > 0)
                items = items.Where(b => (b.Remark ?? "").Contains(remarkQ, StringComparison.OrdinalIgnoreCase)).ToList();

            var userQ = (userCreate ?? "").Trim();
            if (userQ.Length > 0)
                items = items.Where(b => (b.UserCreate ?? "").Contains(userQ, StringComparison.OrdinalIgnoreCase)).ToList();

            // VIN náº±m á»Ÿ báº£ng chi tiáº¿t (Blt_Bulletin_VIN) â€” nguá»“n lá»c si d.VinNo like %x%.
            var vinQ = (vin ?? "").Trim();
            List<string>? vinBulletinIds = null;
            if (vinQ.Length > 0)
            {
                vinBulletinIds = await db.BulletinVins
                    .Where(v => v.OrgId == t.OrgId && v.VinNo.Contains(vinQ))
                    .Select(v => v.BulletinNo).Distinct().ToListAsync();
                items = items.Where(b => vinBulletinIds.Contains(b.BulletinNo)).ToList();
            }

            var rows = items.OrderByDescending(b => b.CreateDate).Select(b => new
            {
                b.Id, b.BulletinNo, b.BulletinNoHMC, b.Remark, b.PartCode, b.PartName,
                b.SerCode, b.SerName, b.DateExpired, b.FlagActive, b.CreateDate, b.UserCreate,
                b.FileNameAttachment, b.FileAttachment,
                b.CreatedDate, b.CreatedBy, b.LogLUDateTime, b.LogLUBy, b.CreatedAt,   // #1455 Â§12
            }).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                remarkFilterBrokenInSource = true,
                remarkNote = "Trong NGUá»’N, Ă´ Ghi chĂº KHĂ”NG BAO GIá»œ ra káº¿t quáº£: táº§ng service dá»±ng chuá»—i "
                    + "\"like%abc%\" (kĂ¨m toĂ¡n tá»­) rá»“i Ä‘Æ°a vĂ o BuildClauseConditionSingle â€” hĂ m nĂ y Tá»° cáº¥p toĂ¡n tá»­ "
                    + "vĂ  bind giĂ¡ trá»‹ NGUYĂN VÄ‚N â‡’ SQL thĂ nh `si.Remark like 'like%abc%'`, chá»‰ khá»›p ghi chĂº báº¯t "
                    + "Ä‘áº§u báº±ng Ä‘Ăºng chá»¯ 'like'. MiniHTC lá»c theo CHá»¨A, Ä‘Ăºng Ă½ Ä‘á»‹nh cá»§a mĂ n.",
                verifiedNotABugNote = "Ba Ă´ BulletinNo/Vin/UserCreate cÅ©ng ná»‘i \"like\" liá»n \"%x%\" khĂ´ng dáº¥u "
                    + "cĂ¡ch, NHÆ¯NG chĂºng Ä‘i qua BuildClause â€” hĂ m nĂ y cáº¯t theo Äá»˜ DĂ€I toĂ¡n tá»­ nĂªn váº«n Ä‘Ăºng. "
                    + "Chá»‰ Remark há»ng vĂ¬ Ä‘i qua hĂ m khĂ¡c.",
                isActiveParamDead = true,
                isActiveNote = "Service khai tham sá»‘ strIsActive nhÆ°ng khi gá»i WS truyá»n cá»©ng Flag.Active ('1') "
                    + "â‡’ nguá»“n KHĂ”NG BAO GIá»œ tra Ä‘Æ°á»£c báº£n tin Ä‘Ă£ ngá»«ng hiá»‡u lá»±c. MiniHTC má»Ÿ báº±ng includeInactive.",
                liveTwinNote = "CĂ³ 11 hĂ m cĂ¹ng há» Blt_Bulletin_Get* trong má»™t file; WS chá»‰ gá»i báº£n _20210224.",
                upperCaseNote = "BuildClause gá»i .ToUpper() lĂªn cáº£ GIĂ TRá» tham sá»‘ â‡’ dá»¯ liá»‡u lÆ°u chá»¯ thÆ°á»ng cĂ³ "
                    + "thá»ƒ khĂ´ng khá»›p trong nguá»“n.",
                rows,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #461 TRáº¢ Ná»¢ `by-vin`: báº£n LIVE lĂ  `_New20221114`, KHĂ”NG pháº£i `_New20210618` =====
        // TRACE 4 Táº¦NG: `FrmQuotation` â†’ `BltBulletin.Blt_BulletinGetByVin` (`:910`) â†’
        //   WS **`Blt_Bulletin_Get_byVin`** (trĂªn `_commonCenterService`, KHĂC tĂªn hĂ m á»Ÿ client)
        //   â†’ biz **`Blt_Bulletin_Get_byVin_New20221114`** (`BizCarSv.Bulletin.cs:3796`).
        //   Cá»¥m cĂ³ **4 báº£n**; WS chá»‰ gá»i báº£n 2022-11-14 â‡’ ba báº£n kia cháº¿t.
        // đŸ”´ DIFF hai nhĂ¡nh dĂ i (luáº­t #414) â€” 2022-11-14 so vá»›i 2021-06-18 thĂªm ÄĂNG hai thá»©:
        //   (1) tham sá»‘ lá»c **`strDateExpiredConditionList`** â†’ `BuildClause("and", "b.DateExpired", â€¦)`;
        //   (2) cá»™t **`bb.BulletinNoHMC`** vĂ o HAI báº£ng káº¿t quáº£. WHERE cĂ²n láº¡i y há»‡t.
        //   â‡’ Port cÅ© thiáº¿u **bá»™ lá»c háº¡n hiá»‡u lá»±c**; bá»• sung `expiredFrom`/`expiredTo` á»Ÿ Ä‘Ă¢y.
        //
        // đŸ”´ Táº¦NG SERVICE **THAY** tham sá»‘ cá»§a ngÆ°á»i gá»i: hĂ m nháº­n `strIsActive` nhÆ°ng khi gá»i WS láº¡i truyá»n
        //   `Constants.Flag.Active` (= "1") **Ä‘Ă³ng cá»©ng** â‡’ tham sá»‘ `strIsActive` cá»§a client **khĂ´ng bao giá» tá»›i
        //   Ä‘Æ°á»£c biz**. NgÆ°á»i gá»i tÆ°á»Ÿng tra Ä‘Æ°á»£c thĂ´ng bĂ¡o Ä‘Ă£ ngá»«ng, thá»±c táº¿ **luĂ´n chá»‰ ra báº£n Ä‘ang hiá»‡u lá»±c**.
        //   Giá»¯ tham sá»‘ `active` cá»§a MiniHTC (há»¯u dá»¥ng hÆ¡n) nhÆ°ng nĂªu cá» `sourceForcesActiveOnly`.
        // âª KIá»‚M TRA Ă‚M TĂNH (Ä‘á»«ng káº¿t luáº­n vá»™i): service ghĂ©p chuá»—i `Append("like"); Append("%x%")` â‡’ ra
        //   `"like%x%"` **KHĂ”NG cĂ³ dáº¥u cĂ¡ch**. Äá»c `BuildClause` (`DataUtils.cs:1074`): nĂ³ `Trim().ToUpper()` rá»“i
        //   `StartsWith("LIKE")` â‡’ **váº«n nháº­n Ä‘Ăºng toĂ¡n tá»­**, Ä‘iá»u kiá»‡n KHĂ”NG cháº¿t. (`strUserCreate` thĂ¬ cĂ³ dáº¥u
        //   cĂ¡ch â€” hai lá»‘i viáº¿t khĂ¡c nhau, cĂ¹ng káº¿t quáº£.) Ghi láº¡i Ä‘á»ƒ lÆ°á»£t sau khá»i bĂ¡o nháº§m "bá»™ lá»c cháº¿t".
        // â ï¸ Khoáº£ng ngĂ y táº¡o ghĂ©p báº±ng dáº¥u `|`: `">= tá»«"` vĂ  `"<= Ä‘áº¿n"` â€” hai Ä‘iá»u kiá»‡n trong Má»˜T chuá»—i.
        // â ï¸ Tham sá»‘ vá»‹ trĂ­ thá»© 4 khi gá»i WS luĂ´n lĂ  `""` (má»™t Ă´ Ä‘iá»u kiá»‡n bá» trá»‘ng cá»‘ Ä‘á»‹nh).
        // ===== đŸ”´đŸ”´ #588 Äá»”I TRáº NG THĂI EMAIL (`EmailSendEmailUpdateStatus`, `SendMail.cs:457`) =====
        // ToĂ n bá»™ pháº§n "lĂ m viá»‡c" cá»§a hĂ m **vá»n váº¹n ba dĂ²ng**:
        //     `DataTable dt = GetTableContents(_dbMain, "Email_SendEmail", "top 1 *", "", "IdSendEmail", "=", strIdSendEmail);`
        //     `dt.Rows[**0**]["Status"] = strStatusNew; alEffectiveColumn.Add("Status");`
        //     `_dbMain.SaveData("Email_SendEmail", dt, alEffectiveColumn.ToArray());`
        //
        // đŸ”´đŸ”´ **KHĂ”NG KIá»‚M Báº¢NG Rá»–NG TRÆ¯á»C KHI Äá»ŒC `Rows[0]`**: `IdSendEmail` khĂ´ng tá»“n táº¡i â‡’ `Rows[0]` nĂ©m
        //   **`IndexOutOfRangeException` thĂ´**, khĂ´ng pháº£i mĂ£ lá»—i nghiá»‡p vá»¥. So sĂ¡nh trá»±c tiáº¿p: `CheckExistPayment`
        //   (#571) **cĂ³** `if (dtPayment == null || dtPayment.Rows.Count == 0) throw Ser_Payment_NotFound`.
        //   â‡’ CĂ¹ng má»™t há»‡, cĂ¹ng má»™t khuĂ´n "Ä‘á»c báº£n ghi rá»“i sá»­a", chá»— cĂ³ guard chá»— khĂ´ng.
        // đŸ”´đŸ”´ **KHĂ”NG CĂ“ `#region // Check` NĂ€O Cáº¢** (trĂ­ch theo #403: giá»¯a Init vĂ  Update **khĂ´ng tá»“n táº¡i** khá»‘i Ä‘Ă³,
        //   chá»‰ cĂ³ `myUtils_ValidateId` kiá»ƒm **Tid** á»Ÿ pháº§n Init) â‡’ `strStatusNew` **khĂ´ng há» Ä‘Æ°á»£c kiá»ƒm**:
        //   truyá»n chuá»—i rá»—ng, truyá»n `"XYZ"`, truyá»n khoáº£ng tráº¯ng â€” táº¥t cáº£ **ghi tháº³ng** vĂ o cá»™t tráº¡ng thĂ¡i.
        //   â‡’ Email mang tráº¡ng thĂ¡i láº¡ **rÆ¡i khá»i má»i bá»™ lá»c** `status = '0'` cá»§a hĂ ng Ä‘á»£i gá»­i (xem #587) â‡’
        //     **khĂ´ng bao giá» Ä‘Æ°á»£c gá»­i, cÅ©ng khĂ´ng náº±m trong nhĂ³m lá»—i**. ÄĂºng khuĂ´n há»‡ quáº£ chuá»—i cá»§a #575/#579.
        // đŸ”´ **KHĂ”NG RĂ€NG BUá»˜C Äáº I LĂ**: cĂ¢u tra chá»‰ cĂ³ `"IdSendEmail", "=", strIdSendEmail` â€” **khĂ´ng** lá»c
        //   `DealerCode` â‡’ ngÆ°á»i dĂ¹ng cá»§a Ä‘áº¡i lĂ½ A Ä‘á»•i Ä‘Æ°á»£c tráº¡ng thĂ¡i email cá»§a Ä‘áº¡i lĂ½ B. CĂ¹ng há» #571 (guard háº¹p
        //   hÆ¡n pháº¡m vi ghi), nhÆ°ng á»Ÿ Ä‘Ă¢y **khĂ´ng cĂ³ guard nĂ o cáº£**.
        // â ï¸ `"top 1 *"` vá»›i `strClauseOrderBy = ""` â‡’ `TOP` **khĂ´ng** `ORDER BY` (#415). âª Ă‚m tĂ­nh: tra theo khoĂ¡
        //   `IdSendEmail` nĂªn chá»‰ má»™t dĂ²ng â€” nhÆ°ng Ä‘Ă¢y lĂ  **láº§n thá»© hai** gáº·p Ä‘Ăºng khuĂ´n nĂ y (láº§n Ä‘áº§u #571).
        // đŸ“Œ MiniHTC: báº£ng tÆ°Æ¡ng á»©ng gáº§n nháº¥t lĂ  `EmailBatches` (cá»™t `BatchStatus`). Port **thĂªm** cáº£ ba guard mĂ 
        //   nguá»“n thiáº¿u vĂ  nĂªu cá» Ä‘á»ƒ chá»— Ä‘á»‘i chiáº¿u tháº¥y rĂµ mĂ¬nh Ä‘ang cháº·t hÆ¡n nguá»“n.
        app.MapPost("/api/emails/batches/{batchNo}/status", async (string batchNo, AppDbContext db, ITenantContext t,
            string? status, string? dealerCode) =>
        {
            var no = batchNo.Trim().ToUpperInvariant();

            // GUARD 1 â€” nguá»“n KHĂ”NG cĂ³: cháº·n tráº¡ng thĂ¡i rá»—ng/láº¡.
            var st = (status ?? "").Trim();
            var ALLOWED = new[] { "0", "1", "2", "3", "-1" };
            if (st.Length == 0)
                return Results.BadRequest(new
                {
                    error = "status bat buoc â€” nguon ghi thang chuoi rong vao cot trang thai.",
                    sourceHasNoStatusValidation = true,
                });
            if (!ALLOWED.Contains(st))
                return Results.BadRequest(new
                {
                    error = $"status khong hop le: {st}",
                    allowed = ALLOWED,
                    sourceWouldAcceptAnyString = "nguon ghi bat ky chuoi nao => email roi khoi moi bo loc status=0 va khong bao gio duoc gui",
                });

            var qy = db.EmailBatches.Where(x => x.OrgId == t.OrgId && x.BatchNo == no);
            // GUARD 2 â€” nguá»“n KHĂ”NG cĂ³: rĂ ng buá»™c Ä‘áº¡i lĂ½.
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            var row = await qy.FirstOrDefaultAsync();

            // GUARD 3 â€” nguá»“n KHĂ”NG cĂ³: kiá»ƒm tá»“n táº¡i (nguá»“n Ä‘á»c tháº³ng Rows[0]).
            if (row is null)
                return Results.NotFound(new
                {
                    batchNo = no,
                    sourceWouldThrowIndexOutOfRange = "nguon doc dt.Rows[0] ngay sau GetTableContents, khong kiem Rows.Count",
                });

            var old = row.BatchStatus;
            row.BatchStatus = st;
            row.LogLUDateTime = DateTime.Now;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.BatchNo, row.DealerCode, oldStatus = old, newStatus = row.BatchStatus,
                guardsAddedByPort = new[] { "status khac rong va thuoc danh sach", "rang buoc DealerCode", "kiem ton tai truoc khi ghi" },
                sourceBodyIsThreeLines = "GetTableContents -> Rows[0][Status] = moi -> SaveData; khong co gi khac",
                sourceHasNoCheckRegion = "giua Init va Update khong ton tai #region Check; chi co myUtils_ValidateId kiem Tid",
                sourceNoDealerScope = "cau tra chi co IdSendEmail = ... nen dai ly A doi duoc trang thai email cua dai ly B",
                topOneWithoutOrderBy = "GetTableContents(top 1 *, orderBy rong) â€” tra theo khoa nen vo hai, nhung lan thu hai gap khuon nay (lan dau #571)",
                contrastWithCheckExistPayment = "CheckExistPayment (#571) CO kiem Rows.Count == 0 roi nem Ser_Payment_NotFound; ham nay thi khong",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #587 GIá»I Háº N Tá»†P ÄĂNH KĂˆM EMAIL (`CheckAttachmentLimit`, `SendMail.cs:858`) =====
        // Guard Ä‘á»c tham sá»‘ `MaxAttachmentSize` trong `mst_param` theo Ä‘áº¡i lĂ½ rá»“i so vá»›i Ä‘á»™ dĂ i máº£ng byte.
        // Chá»‰ **Má»˜T** nÆ¡i gá»i: `SendMail.cs:993` (bĂªn trong `Email_BatchSendEmailCreate`).
        //
        // đŸ”´đŸ”´ **GUARD CHá»ˆ Báº¢O Vá»† ÄÆ¯á»œNG Gá»¬I HĂ€NG LOáº T, ÄÆ¯á»œNG Gá»¬I ÄÆ N Láºº KHĂ”NG CĂ“**: `Email_SendEmailCreate` (`:25`)
        //   **khĂ´ng** gá»i `CheckAttachmentLimit` á»Ÿ Ä‘Ă¢u cáº£ â€” Ä‘á»c trá»n `#region // Check:` cá»§a nĂ³ (luáº­t #403) thĂ¬ tháº¥y
        //   khá»‘i Ä‘Ă³ chá»‰ **láº¥y cáº¥u hĂ¬nh SMTP**, khĂ´ng cĂ³ má»™t dĂ²ng kiá»ƒm dung lÆ°á»£ng nĂ o.
        //   â‡’ CĂ¹ng má»™t há»‡ thá»‘ng: gá»­i **theo lĂ´** thĂ¬ bá»‹ cháº·n tá»‡p lá»›n, gá»­i **Ä‘Æ¡n láº»** thĂ¬ **khĂ´ng**.
        // đŸ”´đŸ”´ **`catch` NĂ‰M Láº I Vá»I MĂƒ Lá»–I Rá»–NG**:
        //     `string strErrorCode = "";`  â€¦ (gĂ¡n mĂ£ á»Ÿ tá»«ng nhĂ¡nh nĂ©m) â€¦
        //     `catch (Exception exc) { throw CMyException.Raise(**strErrorCode**, exc, â€¦); }`
        //   Náº¿u lá»—i xáº£y ra **trÆ°á»›c** khi ká»‹p gĂ¡n â€” vĂ­ dá»¥ `ExecQuery` há»ng, hoáº·c `Convert.ToInt32(ParamValue)` nĂ©m
        //   `FormatException` vĂ¬ tham sá»‘ cáº¥u hĂ¬nh ghi `"10MB"`/rá»—ng â€” thĂ¬ mĂ£ lá»—i nĂ©m lĂªn lĂ  **chuá»—i rá»—ng**.
        //   â‡’ Táº§ng trĂªn nháº­n má»™t lá»—i **khĂ´ng tĂªn**: khĂ´ng tra Ä‘Æ°á»£c, khĂ´ng dá»‹ch Ä‘Æ°á»£c ra thĂ´ng bĂ¡o cho ngÆ°á»i dĂ¹ng.
        // đŸ”´ **HAI NGUYĂN NHĂ‚N, Má»˜T THĂ”NG BĂO**: `if (dtGetParams.Rows.Count != 1) throw Email_AttachmentNotAllowed`
        //   â‡’ *"chÆ°a khai tham sá»‘"* vĂ  *"khai TRĂ™NG hai dĂ²ng"* Ä‘á»u ra **cĂ¹ng má»™t** mĂ£ *"khĂ´ng Ä‘Æ°á»£c phĂ©p Ä‘Ă­nh kĂ¨m"*.
        //   NgÆ°á»i quáº£n trá»‹ khai thá»«a má»™t dĂ²ng sáº½ Ä‘i tĂ¬m quyá»n, trong khi lá»—i tháº­t lĂ  **dá»¯ liá»‡u danh má»¥c trĂ¹ng**.
        // đŸ”´ **ÄÆ N Vá» Cá»¦A NGÆ¯á» NG KHĂ”NG ÄÆ¯á»¢C GHI á» ÄĂ‚U**: so `arrbAttachment.Length` (**byte**) vá»›i `iMaxAttachmentSize`
        //   láº¥y tháº³ng tá»« `ParamValue`. Náº¿u ngÆ°á»i khai hiá»ƒu lĂ  **MB** thĂ¬ ngÆ°á»¡ng thĂ nh `10` byte â‡’ **cháº·n má»i tá»‡p**.
        // đŸ”´ **Bake**: `where DealerCode = '@strDealerCode'` + `StringUtils.Replace`, trong khi `alParamsCoupleSql`
        //   Ä‘Æ°á»£c táº¡o **rá»—ng** rá»“i váº«n truyá»n vĂ o `ExecQuery` â€” y há»‡t #576.
        //
        // đŸ“Œ PhĂ¡t hiá»‡n thĂªm khi Ä‘á»c `#region // Check:` cá»§a `Email_SendEmailCreate`:
        // đŸ”´ `INNER JOIN Email_Config ec ON t.DealerCode = ec.DealerCode` â‡’ Ä‘áº¡i lĂ½ **chÆ°a cáº¥u hĂ¬nh SMTP** thĂ¬ email
        //   cá»§a há» **khĂ´ng bao giá» Ä‘Æ°á»£c láº¥y ra Ä‘á»ƒ gá»­i**: báº£n ghi náº±m im á»Ÿ `status='0'` **mĂ£i mĂ£i**, khĂ´ng lá»—i,
        //   khĂ´ng hĂ ng Ä‘á»£i lá»—i. (CĂ¹ng há» "inner join danh má»¥c lĂ m máº¥t dĂ²ng" #410, nhÆ°ng háº­u quáº£ lĂ  **thÆ° khĂ´ng Ä‘i**.)
        // đŸ”´ `SELECT â€¦ ec.mailServerPassword â€¦` â€” **máº­t kháº©u SMTP Ä‘Æ°á»£c chá»n ra** cĂ¹ng dá»¯ liá»‡u email vĂ  Ä‘i vĂ o
        //   `DataSet` tráº£ vá» táº§ng trĂªn; cĂ¢u SQL nĂ y cĂ²n Ä‘Æ°á»£c `myDebug_SaveSql` ghi láº¡i khi báº­t gá»¡ lá»—i.
        // â ï¸ `AND t.EffectDate <= GETDATE()` dĂ¹ng giá» **mĂ¡y chá»§ DB** (khĂ¡c #567 vá»‘n dĂ¹ng `GETDATE()` lĂ m **ngĂ y in**).
        app.MapPost("/api/emails/check-attachment-limit", async (AppDbContext db, ITenantContext t,
            string? dealerCode, long? attachmentBytes) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "dealerCode bat buoc." });
            var dc = dealerCode!.Trim();

            // Nguá»“n: select ParamCode, ParamValue from mst_param where DealerCode = ... and ParamCode = MaxAttachmentSize
            var rows = await db.Masters
                .Where(m => m.OrgId == t.OrgId && m.Category == "MaxAttachmentSize" && m.Code == dc)
                .AsNoTracking().ToListAsync();

            if (rows.Count != 1)
                return Results.BadRequest(new
                {
                    error = "Email_AttachmentNotAllowed",
                    rowCount = rows.Count,
                    reason = rows.Count == 0 ? "Chua khai tham so MaxAttachmentSize cho dai ly nay"
                                             : "Khai TRUNG nhieu dong â€” nguon gop hai nguyen nhan vao mot ma loi",
                    sourceMergesTwoCausesIntoOneCode = true,
                });

            var raw = (rows[0].Name ?? "").Trim();
            if (!long.TryParse(raw, out var maxBytes))
                return Results.BadRequest(new
                {
                    error = "MaxAttachmentSize khong phai so.",
                    rawValue = raw,
                    sourceWouldThrowWithEmptyErrorCode = "Convert.ToInt32 nem FormatException roi catch nem lai voi strErrorCode = chuoi RONG",
                });

            var size = attachmentBytes ?? 0;
            var overLimit = size > maxBytes;

            return Results.Ok(new
            {
                dealerCode = dc, maxAttachmentSize = maxBytes, attachmentBytes = size, overLimit,
                error = overLimit ? "Email_AttachmentSizeOverLimit" : null,
                guardOnlyOnBatchPath = "chi Email_BatchSendEmailCreate goi CheckAttachmentLimit; Email_SendEmailCreate KHONG kiem dung luong",
                catchRethrowsEmptyErrorCode = "strErrorCode khoi tao rong; loi xay ra truoc khi gan thi nem len ma loi KHONG TEN",
                thresholdUnitUndocumented = "so arrbAttachment.Length (byte) voi ParamValue tho â€” khai theo MB la chan moi tep",
                parameterBakedIntoSql = "where DealerCode = quote@strDealerCode + StringUtils.Replace; alParamsCoupleSql tao ra RONG",
                emailConfigInnerJoinBlocksSending = "Email_SendEmailCreate: INNER JOIN Email_Config on DealerCode => dai ly chua cau hinh SMTP thi email nam im o status=0 MAI MAI, khong loi",
                smtpPasswordSelectedIntoResultSet = "cau SQL chon ca ec.mailServerPassword va di vao DataSet tra ve tang tren; con bi myDebug_SaveSql ghi lai khi bat go loi",
                effectDateUsesDbClock = "AND t.EffectDate <= GETDATE()",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #586 Táº¦NG Váº¬N CHUYá»‚N HYUNDAI ME (`HyundaiMeService` + hĂ ng Ä‘á»£i ná»n) â€” **Máº¤T GĂ“I IM Láº¶NG** =====
        // Nguá»“n: `PushToHyundaiMe.cs:381` (`ser_bgfuncProcessLogQueue`) vĂ  `:601` (`PostData`), `:625/:636`
        //   (`WA_OSHyundaiMe_PushAppointments` / `WA_OSHyundaiMe_PushRO`).
        //
        // đŸ”´đŸ”´ **GĂ“I Bá» Láº¤Y RA KHá»I HĂ€NG Äá»¢I TRÆ¯á»C KHI Äáº¨Y**:
        //     `if (cqLogBuff.TryDequeue(out objItem)) { PushToHyundaiMe(objItem); }`
        //   â‡’ `TryDequeue` **thĂ nh cĂ´ng lĂ  gĂ³i Ä‘Ă£ rá»i hĂ ng Ä‘á»£i**; náº¿u `PushToHyundaiMe` nĂ©m lá»—i thĂ¬ **khĂ´ng cĂ²n báº£n
        //     nĂ o Ä‘á»ƒ phĂ¡t láº¡i**. KhĂ´ng cĂ³ `Peek`, khĂ´ng cĂ³ Ä‘Æ°a láº¡i vĂ o hĂ ng, khĂ´ng cĂ³ báº£ng lÆ°u.
        // đŸ”´đŸ”´ **`catch` Rá»–NG HOĂ€N TOĂ€N** á»Ÿ chĂ­nh vĂ²ng láº·p Ä‘Ă³ â€” trĂ­ch nguyĂªn vÄƒn:
        //     `catch (Exception exc)`
        //     `{`
        //     `    //using (StreamWriter sw = new StreamWriter("D:\\logQELTS.txt"))` â€¦ (toĂ n bá»™ thĂ¢n **bá»‹ comment**)
        //     `}`
        //   â‡’ Má»i lá»—i **bá»‹ nuá»‘t sáº¡ch**: khĂ´ng log, khĂ´ng Ä‘áº¿m, khĂ´ng bĂ¡o. Cá»™ng vá»›i gáº¡ch Ä‘áº§u dĂ²ng trĂªn â‡’ **máº¥t gĂ³i**
        //     **hoĂ n toĂ n im láº·ng**. BĂªn hĂ£ng khĂ´ng nháº­n Ä‘Æ°á»£c, bĂªn mĂ¬nh **khĂ´ng cĂ³ má»™t dáº¥u váº¿t nĂ o**.
        // đŸ”´ **HĂ€NG Äá»¢I Náº°M TRONG Bá»˜ NHá»** (`ConcurrentQueue<object>`, khá»Ÿi táº¡o á»Ÿ `InitQueue()`) â‡’ **restart IIS /
        //   app pool recycle = máº¥t sáº¡ch** má»i gĂ³i chÆ°a ká»‹p Ä‘áº©y. KhĂ´ng cĂ³ hĂ ng Ä‘á»£i bá»n vá»¯ng nĂ o phĂ­a sau.
        // đŸ”´ **KHĂ”NG Äá»ŒC Káº¾T QUáº¢ TRáº¢ Vá»€**: báº£n Ä‘ang cháº¡y lĂ  `PostData(ref alParamsCoupleError, apiUrl, data)` â€”
        //   nĂ³ **chá»‰ nhĂ©t** pháº£n há»“i vĂ o máº£ng log (`"RTFromHyundaiMe", response`) rá»“i thĂ´i. **KhĂ´ng** kiá»ƒm mĂ£ HTTP,
        //   **khĂ´ng** Ä‘á»c `status`/`code`/`message` dĂ¹ lá»›p `UtilHyundaiMe.WARTBase` **cĂ³ sáºµn ba trÆ°á»ng Ä‘Ă³**.
        //   â‡’ HĂ£ng tráº£ HTTP 200 kĂ¨m thĂ¢n bĂ¡o lá»—i nghiá»‡p vá»¥ â‡’ ta **coi nhÆ° thĂ nh cĂ´ng**.
        //   âª Ă‚m tĂ­nh (luáº­t "port dĂ²ng ACTIVE"): báº£n tá»•ng quĂ¡t `PostData<R, M>` **cĂ³** `JsonConvert.DeserializeObject<R>`
        //     vĂ  rĂ ng buá»™c `where R : WARTBase` â€” nhÆ°ng **cáº£ hai lá»i gá»i dĂ¹ng nĂ³ Ä‘á»u bá»‹ comment** â‡’ báº£n Ä‘ang cháº¡y lĂ 
        //     báº£n `void`. Äá»c nháº§m báº£n comment sáº½ káº¿t luáº­n "cĂ³ kiá»ƒm káº¿t quáº£".
        // đŸ”´ `WebClient.UploadString`: **khĂ´ng Ä‘áº·t timeout** (máº·c Ä‘á»‹nh 100 giĂ¢y), **khĂ´ng retry**, **khĂ´ng** dĂ¹ng
        //   `using` nĂªn `WebClient` khĂ´ng Ä‘Æ°á»£c giáº£i phĂ³ng. Má»™t láº§n hĂ£ng treo lĂ  **giá»¯ luá»“ng ná»n 100 giĂ¢y**.
        // â ï¸ `BuildUrlAPI` â€” dĂ²ng **active**: `string.Format("{0}{1}/{2}", apiUrl, objServiceName, objFunctionName)`
        //   â‡’ **khĂ´ng cĂ³ dáº¥u `/` giá»¯a `apiUrl` vĂ  tĂªn dá»‹ch vá»¥**, vĂ  **bá» `api/v1`** (dĂ²ng cĂ³ `api/v1` **bá»‹ comment**)
        //   â‡’ cáº¥u hĂ¬nh `_strOS_HyundaiMe_API_Url` **báº¯t buá»™c pháº£i káº¿t thĂºc báº±ng `/`**; thiáº¿u má»™t kĂ½ tá»± lĂ  URL sai cĂ¢m.
        //   ÄÆ°á»ng tháº­t: `webhook/push-appointment` vĂ  `webhook/push-service-status`.
        // đŸ“Œ Â§12 â€” MiniHTC **cá»‘ Ă½ lá»‡ch**: thĂªm báº£ng `HyundaiMeOutboxes` (há»™p thÆ° Ä‘i) Ä‘á»ƒ gĂ³i Ä‘Æ°á»£c **ghi xuá»‘ng DB trÆ°á»›c**,
        //   Ä‘Ă¡nh dáº¥u `SENT` sau, vĂ  Ä‘áº¿m `AttemptCount` â‡’ cĂ³ Ä‘Æ°á»ng phĂ¡t láº¡i. Nguá»“n **khĂ´ng cĂ³** báº£ng nĂ o tÆ°Æ¡ng Ä‘Æ°Æ¡ng.
        app.MapPost("/api/hyundaime/outbox/{kind}/{refNo}", async (string kind, string refNo, AppDbContext db,
            ITenantContext t, string? payload) =>
        {
            var k = kind.Trim().ToLowerInvariant();
            if (k is not ("ro" or "app"))
                return Results.BadRequest(new { error = "kind chi nhan ro hoac app." });
            var no = refNo.Trim().ToUpperInvariant();

            var row = new HyundaiMeOutbox
            {
                OrgId = t.OrgId, Kind = k, RefNo = no,
                Endpoint = k == "ro" ? "webhook/push-service-status" : "webhook/push-appointment",
                Payload = payload, Status = "PENDING",
            };
            db.HyundaiMeOutboxes.Add(row);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.Kind, row.RefNo, row.Endpoint, row.Status, row.AttemptCount, row.CreatedAt,
                sourceDequeuesBeforeSending = "TryDequeue roi moi PushToHyundaiMe => day loi la goi da roi hang doi, khong con ban nao de phat lai",
                sourceCatchBlockIsEmpty = "empty catch (Exception exc) block â€” toan bo than bi comment, khong log khong dem khong bao",
                sourceQueueIsInMemoryOnly = "ConcurrentQueue<object> khoi tao o InitQueue() => restart IIS la mat sach goi chua day",
                sourceIgnoresResponse = "PostData(ref al, url, data) chi nhet phan hoi vao mang log; khong kiem ma HTTP, khong doc status/code/message du WARTBase co san",
                typedPostDataIsCommentedOut = "ban PostData<R,M> co DeserializeObject va rang buoc where R : WARTBase nhung CA HAI loi goi deu bi comment",
                noTimeoutNoRetryNoUsing = "WebClient.UploadString: timeout mac dinh 100s, khong retry, khong using",
                buildUrlHasNoSlashAndDropsApiV1 = "string.Format({0}{1}/{2}) â€” thieu dau gach giua apiUrl va service; dong co api/v1 bi comment",
                portAddsDurableOutbox = "MiniHTC ghi goi xuong bang HyundaiMeOutboxes truoc, danh dau SENT sau, dem AttemptCount â€” nguon KHONG co bang tuong duong",
            });
        }).RequireAuthorization();


        app.MapGet("/api/hyundaime/outbox", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var qy = db.HyundaiMeOutboxes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status!.Trim().ToUpperInvariant());
            var rows = await qy.OrderByDescending(x => x.Id).Take(200)
                .Select(x => new { x.Id, x.Kind, x.RefNo, x.Endpoint, x.Status, x.AttemptCount, x.LastError, x.CreatedAt, x.SentAt })
                .ToListAsync();
            return Results.Ok(new
            {
                count = rows.Count, rows,
                pending = rows.Count(x => x.Status == "PENDING"),
                sourceHasNoSuchVisibility = "nguon khong luu goi o dau ca nen khong the liet ke goi chua day",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #585 GĂ“I Äáº¨Y **Lá»CH Háº¸N** SANG HYUNDAI ME (`PushDataAppToHyundaiMe`, `PushToHyundaiMe.cs:289`) =====
        // Sinh Ä‘Ă´i cá»§a #583 nhÆ°ng cho `Ser_App`. Chá»‰ **má»™t** nÆ¡i gá»i: `BizCarSv.ZTemp.cs:19060`.
        //
        // đŸ”´ **`case` KHĂ”NG CĂ“ NHĂNH `else`**: `case ro.AppStatus when '2' then N'confirm' when '4' then N'reject' end`
        //   â‡’ mĂ£ khĂ¡c (1 = má»›i táº¡o, 3 = tiáº¿p nháº­n) cho `Status = NULL` **gá»­i tháº³ng sang hĂ£ng**.
        //   âª **Kiá»ƒm tra Ă¢m tĂ­nh**: nÆ¡i gá»i duy nháº¥t truyá»n `string.Format("'{0}','{1}'", "2", "4")` â‡’ má»‡nh Ä‘á»
        //     `where ro.AppStatus in ('2','4')` cháº·n trÆ°á»›c, nĂªn **hiá»‡n khĂ´ng lá»™**.
        //   â ï¸ NhÆ°ng hai chá»¯ sá»‘ `"2"`/`"4"` á»Ÿ nÆ¡i gá»i lĂ  **gĂµ tay**, vĂ  `case` trong SQL cÅ©ng **gĂµ tay** â‡’ **hai báº£n
        //     sao cá»§a cĂ¹ng má»™t quy Æ°á»›c, khĂ´ng lá»›p háº±ng nĂ o giá»¯**. ThĂªm má»™t mĂ£ vĂ o `where` mĂ  quĂªn sá»­a `case` lĂ 
        //     hĂ£ng nháº­n `Status: null`. (Äá»‘i láº­p: #584 Ă­t nháº¥t cĂ²n dĂ¹ng `Constants.Ser_RO_Stage.*`.)
        // đŸ”´ **`inner join Ser_Mst_TradeMark tm` CHá»ˆ Äá»‚ Lá»ŒC, KHĂ”NG CHá»ŒN Cá»˜T NĂ€O** â€” kĂ¨m `and ro.DealerCode = tm.DealerCode`
        //   â‡’ lá»‹ch háº¹n cá»§a hĂ£ng xe **chÆ°a khai á»Ÿ Ä‘áº¡i lĂ½ Ä‘Ă³** thĂ¬ `DataTable` **rá»—ng** â‡’ **khĂ´ng Ä‘áº©y, khĂ´ng lá»—i, khĂ´ng**
        //   **log** (khá»‘i log náº±m bĂªn trong nhĂ¡nh cĂ³ dĂ²ng â€” cĂ¹ng cÆ¡ cháº¿ cĂ¢m Ä‘Ă£ ghi á»Ÿ #583).
        //   ÄĂ¢y lĂ  **láº§n thá»© hai** gáº·p Ä‘Ăºng join nĂ y lĂ m máº¥t dá»¯ liá»‡u: láº§n Ä‘áº§u á»Ÿ Ä‘Æ°á»ng Äá»ŒC (#563), nay á»Ÿ Ä‘Æ°á»ng **Äáº¨Y**.
        // đŸ”´ **CĂ™NG Má»˜T TRÆ¯á»œNG, HAI GĂ“I Cáº®T KHĂC NHAU**: á»Ÿ gĂ³i RO (#583) `CusRequest` bá»‹ `Convert(nvarchar, â€¦, 30)`
        //   â‡’ **cáº¯t 30**; á»Ÿ gĂ³i lá»‹ch háº¹n nĂ y `ro.CusRequest CusRequest` **Ä‘á»ƒ nguyĂªn**. TÆ°Æ¡ng tá»± `car.PlateNo` vĂ 
        //   `ro.AppDateTimeFrom` cÅ©ng khĂ´ng bá»‹ bá»c `Convert`. â‡’ HĂ£ng nháº­n **cĂ¹ng má»™t loáº¡i ná»™i dung** vá»›i **hai Ä‘á»™ dĂ i**
        //   tuá»³ nĂ³ Ä‘áº¿n tá»« lá»‡nh sá»­a chá»¯a hay tá»« lá»‹ch háº¹n.
        // â ï¸ `'' CustomerNote` â€” háº±ng **chuá»—i rá»—ng** (láº·p láº¡i `DeletionTime`/`DeletionStatus` cá»§a #583).
        // â ï¸ `left join Sys_User` **bá»‹ comment**, thay báº±ng `left join Ser_Engineer se on ro.CVDVCode = se.EngineerNo`
        //   â€” so **mĂ£ cá»‘ váº¥n dá»‹ch vá»¥** vá»›i **mĂ£ ká»¹ thuáº­t viĂªn** (Ä‘Ă£ ghi á»Ÿ #563), nhÆ°ng á»Ÿ Ä‘Ă¢y **cĂ³** ná»‘i thĂªm
        //   `DealerCode` nĂªn Ă­t nháº¥t khĂ´ng ná»Ÿ dĂ²ng.
        // â ï¸ Bake toĂ n bá»™ (`'@strAppId'`, `in (@strStatus)` khĂ´ng bá»c nhĂ¡y) â€” y há»‡t #583.
        app.MapGet("/api/hyundaime/app-payload/{appNo}", async (string appNo, AppDbContext db, ITenantContext t,
            string? statusList) =>
        {
            var no = appNo.Trim().ToUpperInvariant();
            var ap = await db.ServiceAppointments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppNo == no);
            if (ap is null) return Results.NotFound(new { appNo = no });

            // NÆ¡i gá»i duy nháº¥t cá»§a nguá»“n truyá»n cá»©ng '2','4'.
            var wanted = (statusList ?? "2|4").Split((char)124, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().Trim((char)39)).Where(x => x.Length > 0).ToList();
            if (!wanted.Contains(ap.AppStatus))
                return Results.Ok(new
                {
                    pushed = false, appNo = no, appStatus = ap.AppStatus,
                    reason = "Trang thai ngoai danh sach => DataTable rong => bo qua im lang, khong log.",
                });

            // case chá»‰ cĂ³ hai nhĂ¡nh, KHĂ”NG cĂ³ else.
            string? StatusWord(string st) => st switch { "2" => "confirm", "4" => "reject", _ => null };
            var statusWord = StatusWord(ap.AppStatus);

            var car = ap.Vin == null ? null : await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.FrameNo == ap.Vin);
            var cus = ap.CusID == null ? null : await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == ap.CusID);
            var mdl = car?.ModelCode == null ? null : await db.ServiceModels.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.ModelCode == car.ModelCode);
            var eng = ap.CVDVCode == null ? null : await db.ServiceEngineers.FirstOrDefaultAsync(e => e.OrgId == t.OrgId && e.EngineerNo == ap.CVDVCode);

            // inner join ser_Customer / ser_car / Ser_Mst_TradeMark á»Ÿ nguá»“n â‡’ thiáº¿u báº¥t ká»³ cĂ¡i nĂ o lĂ  KHĂ”NG Ä‘áº©y.
            var tradeMarkKnown = car?.TradeMark != null;
            var droppedByInnerJoins = cus is null || car is null || !tradeMarkKnown;

            var payload = new
            {
                CustomerCode = ap.CusID, CustomerName = cus?.CusName,
                CustomerMobile = cus?.Mobile ?? ap.Mobile, CustomerIDCardNo = cus?.IDCardNo,
                PlateNo = ap.PlateNo,                       // nguá»“n KHĂ”NG bá»c Convert â‡’ khĂ´ng cáº¯t
                VIN = ap.Vin, TradeMarkCode = car?.TradeMark,
                ModelCode = car?.ModelCode, ModelName = mdl?.ModelName,
                AppDateTime = ap.AppDateTimeFrom, AppTime = ap.AppTimeFrom,
                ap.CusRequest,                              // KHĂ”NG cáº¯t â€” khĂ¡c gĂ³i RO (#583) vá»‘n cáº¯t 30
                ap.DealerCode, AppCode = ap.Id, ap.AppNo,
                CVDVName = eng?.EngineerName,
                CreateDateTime = ap.CreatedAt, LogLUDTime = ap.CreatedAt,
                CustomerNote = "",                          // háº±ng chuá»—i rá»—ng, Ä‘Ăºng nguá»“n
                Status = statusWord,
            };

            return Results.Ok(new
            {
                pushed = !droppedByInnerJoins, payload,
                droppedByInnerJoins, tradeMarkKnown,
                statusCaseHasNoElse = "case chi co 2 -> confirm va 4 -> reject; ma khac cho Status = NULL gui sang hang",
                statusWordIsNull = statusWord is null,
                onlyCallerPassesLiteralTwoAndFour = "ZTemp.cs:19060 truyen string.Format(quote2,quote4) â€” go tay, khong dung lop hang",
                conventionDuplicatedInTwoPlaces = "danh sach ma o WHERE va nhanh case la hai ban sao go tay; them ma vao WHERE ma quen sua case => hang nhan Status null",
                tradeMarkJoinOnlyFilters = "inner join Ser_Mst_TradeMark khong chon cot nao, chi de loc â€” lan thu hai gap join nay lam mat du lieu (lan dau #563, o duong DOC)",
                sameFieldTruncatedDifferentlyAcrossPayloads = "CusRequest: goi RO (#583) cat 30; goi lich hen de nguyen",
                emptyStringConstants = new[] { "CustomerNote" },
                engineerJoinedByCvdvCode = "left join Ser_Engineer on CVDVCode = EngineerNo (co noi them DealerCode nen khong no dong)",
                everythingBakedNoRuntimeParams = new[] { "@strAppId", "@strStatus" },
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #584 HAI HĂ€M **TRĂ™NG TĂN** `PushDataROToHyundaiMe` â€” QUĂ Táº¢I KHĂC ÄĂNG Má»˜T THAM Sá» =====
        // DIFF hai vĂ¹ng `:17-157` vĂ  `:158-288` (luáº­t #414) cho ra **Ä‘Ăºng ba** khĂ¡c biá»‡t:
        //     `private void PushDataROToHyundaiMe(string strROID, string strStatus, string strCavityID)`   â† 3 tham sá»‘
        //     `private void PushDataROToHyundaiMe(string strROID, string strCavityID)`                     â† **2** tham sá»‘
        //   Â· báº£n 3 tham sá»‘ cĂ³ `and ro.Status in (@strStatus)` vĂ  dĂ²ng thay `, "@strStatus", strStatus`;
        //   Â· báº£n 2 tham sá»‘ **khĂ´ng cĂ³** hai dĂ²ng Ä‘Ă³ â€” tá»©c **KHĂ”NG lá»c tráº¡ng thĂ¡i**, Ä‘áº©y **báº¥t ká»ƒ lá»‡nh Ä‘ang á»Ÿ Ä‘Ă¢u**.
        //   NgoĂ i ra **giá»‘ng nhau tá»«ng kĂ½ tá»±**.
        // đŸ”´đŸ”´ â‡’ **Sá»‘ Ä‘á»‘i sá»‘ á»Ÿ nÆ¡i gá»i quyáº¿t Ä‘á»‹nh cĂ³ lá»c tráº¡ng thĂ¡i hay khĂ´ng, vĂ  trĂ¬nh biĂªn dá»‹ch chá»n im láº·ng.**
        //   ÄĂ¢y lĂ  dáº¡ng "sinh Ä‘Ă´i" khĂ³ tháº¥y nháº¥t tá»« trÆ°á»›c tá»›i nay: **cĂ¹ng tĂªn, cĂ¹ng file** â€” grep theo tĂªn hĂ m cho
        //   ra **má»™t** káº¿t quáº£ tÆ°á»Ÿng lĂ  má»™t hĂ m. Chá»‰ khi DIFF hai vĂ¹ng má»›i lá»™.
        //   Äáº¿m nÆ¡i gá»i tháº­t: **hai** chá»— gá»i báº£n 2 tham sá»‘ (`AssignmentOfWork.cs:889` vĂ  `:1495`), cĂ²n láº¡i (`:1491`,
        //   `Service.RO.cs:5127`, `Service01.cs:8267/9759/11230`, `ZTemp.cs:12254/13956/14955`) gá»i báº£n 3 tham sá»‘.
        //   â‡’ CĂ¹ng má»™t nghiá»‡p vá»¥ "giao viá»‡c", hai nhĂ¡nh code Ä‘áº©y sang hĂ£ng theo **hai luáº­t khĂ¡c nhau**.
        //
        // đŸ”´đŸ”´ **Háº°NG â‰  GIĂ TRá» â€” HAI Lá»P Háº°NG CĂ™NG TĂN THĂ€NH VIĂN, Má»˜T Lá»P CHá»¨A HAI MĂƒ TRONG Má»˜T CHUá»–I**:
        //     `Constants.**Ser_RO_Stage**.Repaired      = "RPRD"`        (`Const.Main.cs:182`)
        //     `Constants.**Ser_RO_Stage4Search**.Repaired = "**RPRD,PAID**"` (`Const.Main.cs:192`)
        //   NÆ¡i gá»i viáº¿t `string.Format("'{0}'", Constants.Ser_RO_Stage.Repaired)` â‡’ `'RPRD'` â€” **Ä‘Ăºng**.
        //   â ï¸ NhÆ°ng náº¿u ai Ä‘Ă³ "sá»­a cho Ä‘Ăºng nghiá»‡p vá»¥" thĂ nh lá»›p `Ser_RO_Stage4Search` thĂ¬ chuá»—i thĂ nh `'RPRD,PAID'`
        //     â€” **má»™t literal chá»©a dáº¥u pháº©y náº±m TRONG má»™t cáº·p nhĂ¡y** â‡’ `in ('RPRD,PAID')` **khĂ´ng khá»›p gĂ¬ cáº£**,
        //     khĂ´ng pháº£i hai giĂ¡ trá»‹. Káº¿t há»£p Ä‘Ăºng hai báº«y Ä‘Ă£ ghi: **bake chuá»—i** (#583) + **háº±ng â‰  giĂ¡ trá»‹**.
        //   đŸ“Œ GiĂ¡ trá»‹ Ä‘áº§y Ä‘á»§ cá»§a `Ser_RO_Stage` (chĂ©p nguyĂªn): `CRE` Láº­p bĂ¡o giĂ¡ Â· `PRT` In bĂ¡o giĂ¡ Â· `W4P` Äá»£i phá»¥
        //     tĂ¹ng Â· `HPA` ÄĂ£ cĂ³ phá»¥ tĂ¹ng Â· `HRO` Láº­p lá»‡nh sá»­a chá»¯a Â· `REJ` Há»§y Â· `INGA` VĂ o sá»­a chá»¯a Â· `CEND` Kiá»ƒm
        //     tra cuá»‘i cĂ¹ng Â· `RPRD` Sá»­a xong Â· `PAID` ÄĂ£ thanh toĂ¡n Â· `FNS` ÄĂ£ hoĂ n thĂ nh Â· `NORE` ChÆ°a dĂ¹ng.
        //     VĂ  `Ser_RO_Stage4Search` gom nhĂ³m: `CRE,PRT,HRO` Chá» sá»­a Â· `INGA` Äang sá»­a Â· `RPRD,PAID` Sá»­a xong Â·
        //     `FNS` ÄĂ£ giao xe Â· `W4P,HPA,NORE` **Há»§y, Háº¹n láº¡i** â† nhĂ³m nĂ y Ä‘Ăºng báº±ng ba nhĂ¡nh **bá»‹ comment** á»Ÿ #564.
        //
        // ===== đŸ”´đŸ”´ #583 GĂ“I Dá»® LIá»†U Äáº¨Y SANG HYUNDAI ME (`PushDataROToHyundaiMe`, `PushToHyundaiMe.cs:17`) =====
        // ÄĂ¢y lĂ  **hĂ ng Ä‘áº©y ra ngoĂ i há»‡** (API cá»§a hĂ£ng), khĂ´ng pháº£i mĂ n tra cá»©u â‡’ má»i lá»—i á»Ÿ Ä‘Ă¢y Ä‘i tháº³ng sang Ä‘á»‘i tĂ¡c.
        // Luá»“ng: `BizCarSv.AssignmentOfWork.cs` gá»i `PushDataROToHyundaiMe(strROID, strStatus, strCavityID)` â†’
        //   dá»±ng `DataTable` â†’ `qworker` (hĂ ng Ä‘á»£i ná»n) â†’ `HyundaiMeService.WA_OSHyundaiMe_PushRO`.
        //
        // đŸ”´đŸ”´ **Cá»˜T `LogLUDateTime` ÄÆ¯á»¢C CHá»ŒN HAI Láº¦N, GIá»NG Há»†T NHAU**:
        //     `, Convert(nvarchar, ro.LogLUDateTime, 120) LogLUDateTime`
        //     `, Convert(nvarchar, ro.LogLUDateTime, 120) LogLUDateTime`   â† **láº·p nguyĂªn vÄƒn dĂ²ng trĂªn**
        //   â‡’ ADO.NET tá»± Ä‘á»•i tĂªn cá»™t thá»© hai thĂ nh `LogLUDateTime1`, vĂ  gĂ³i Ä‘áº©y sang hĂ£ng mang **má»™t cá»™t thá»«a**.
        //   CĂ¹ng há» #564 (hai cá»™t trĂ¹ng tĂªn `RONo`) nhÆ°ng á»Ÿ Ä‘Ă³ hai cá»™t **khĂ¡c giĂ¡ trá»‹**; á»Ÿ Ä‘Ă¢y lĂ  **báº£n sao y**.
        // đŸ”´đŸ”´ **TOĂ€N Bá»˜ THAM Sá» Bá» BAKE, KHĂ”NG CĂ“ THAM Sá» RUNTIME NĂ€O**:
        //     `and ro.ROID = '@strROID'` Â· `and t.CavityID = '@strCavityID'` Â· `'@strCavityNo' Slot`
        //     `and ro.Status in (**@strStatus**)`   â† **KHĂ”NG bá»c nhĂ¡y**
        //   â‡’ Váº¿ `in (â€¦)` buá»™c **nÆ¡i gá»i pháº£i tá»± táº¡o chuá»—i Ä‘Ă£ cĂ³ nhĂ¡y** (`'CRE','PRT'`). Má»™t há»£p Ä‘á»“ng **ngáº§m** giá»¯a
        //     hai file: Ä‘á»•i cĂ¡ch nÆ¡i gá»i ghĂ©p chuá»—i lĂ  cĂ¢u SQL **há»ng hoáº·c lá»c sai**, khĂ´ng cĂ³ gĂ¬ cáº£nh bĂ¡o.
        //     VĂ  má»i giĂ¡ trá»‹ Ä‘á»u **dĂ¡n tháº³ng** â‡’ bá» máº·t chĂ¨n SQL trĂªn Ä‘Æ°á»ng **Ä‘áº©y ra ngoĂ i**.
        // đŸ”´ **Báº¢NG MĂƒ TRáº NG THĂI KHĂC Vá»I #564 â€” CĂ™NG NGHIá»†P Vá»¤, KHĂC NHĂƒN**:
        //     á»Ÿ Ä‘Ă¢y **CĂ“** `when ro.Status in ('REJ') then N'Lá»‡nh há»§y'`;
        //     á»Ÿ `HTCMobileTVO_GetSerRoService` (#564) nhĂ¡nh `REJ` **khĂ´ng cĂ³**, vĂ  cáº£ hai Ä‘á»u **thiáº¿u `PAID`**
        //     (cĂ¹ng má»™t dĂ²ng comment *"Issue 981"*).
        //   â‡’ Ba nÆ¡i cĂ¹ng dá»‹ch má»™t mĂ£ tráº¡ng thĂ¡i ra **ba táº­p nhĂ£n khĂ¡c nhau**: app TVO, gĂ³i Ä‘áº©y Hyundai Me, vĂ  mĂ n ná»™i
        //     bá»™. KhĂ¡ch nhĂ¬n app hĂ£ng vĂ  nhĂ¢n viĂªn nhĂ¬n mĂ n ná»™i bá»™ cĂ³ thá»ƒ Ä‘á»c **hai chá»¯ khĂ¡c nhau cho cĂ¹ng má»™t xe**.
        // đŸ”´ **HAI `inner join` KHĂ”NG Ná»I Äáº I LĂ**: `Ser_Customer` (chá»‰ `CusID`) vĂ  `Ser_Car` (`carID` + `CusID`).
        //   Lá»‡nh nĂ o khĂ´ng khá»›p Ä‘Æ°á»£c khĂ¡ch/xe â‡’ `DataTable` **rá»—ng** â‡’ khá»‘i Ä‘áº©y bá»‹ bá» qua â‡’ **khĂ´ng Ä‘áº©y, khĂ´ng lá»—i,
        //   khĂ´ng log** (khá»‘i ghi log chá»‰ cháº¡y **bĂªn trong** nhĂ¡nh cĂ³ dĂ²ng).
        // đŸ”´ `Convert(nvarchar, â€¦, 30)` kháº¯p nÆ¡i â‡’ **cáº¯t 30 kĂ½ tá»±** (báº«y style â‰  Ä‘á»™ dĂ i, #561) â€” ká»ƒ cáº£ `CusRequest`
        //   (yĂªu cáº§u cá»§a khĂ¡ch) vĂ  `CustomerName`. Dá»¯ liá»‡u **cá»¥t** Ä‘Æ°á»£c gá»­i sang há»‡ cá»§a hĂ£ng.
        // â ï¸ `'' DeletionTime` / `'' DeletionStatus` â€” háº±ng **chuá»—i rá»—ng**, khĂ´ng pháº£i NULL â‡’ phĂ­a nháº­n khĂ´ng phĂ¢n
        //   biá»‡t Ä‘Æ°á»£c *"chÆ°a cĂ³"* vá»›i *"rá»—ng"*.
        // â ï¸ `left join Ser_Cavity` **bá»‹ comment**; thay vĂ o Ä‘Ă³ má»™t truy váº¥n **riĂªng** láº¥y `CavityNo` rá»“i **bake** vĂ o
        //   chuá»—i lĂ m cá»™t `Slot` â‡’ hai láº§n round-trip DB cho má»™t cá»™t, vĂ  giĂ¡ trá»‹ Ä‘i qua Ä‘Æ°á»ng chuá»—i.
        // â ï¸ Äá»c báº±ng `_dbDealer` nhÆ°ng `Ser_MST_Model` vĂ  `Sys_User` láº¥y tá»« `[CommonCenter]` â€” láº¡i lĂ  **Ä‘a nguá»“n**
        //   trong má»™t cĂ¢u (Ä‘Ă£ ghi á»Ÿ #560/#567).
        // đŸ“Œ MiniHTC khĂ´ng gá»i API hĂ£ng; endpoint dÆ°á»›i **dá»±ng Ä‘Ăºng gĂ³i dá»¯ liá»‡u** Ä‘á»ƒ Ä‘á»‘i chiáº¿u, vĂ  nĂªu má»i cá» trĂªn.
        app.MapGet("/api/hyundaime/ro-payload/{roNo}", async (string roNo, AppDbContext db, ITenantContext t,
            string? statusList, string? cavityNo) =>
        {
            var no = roNo.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { roNo = no });

            // Nguá»“n: and ro.Status in (@strStatus) â€” chuá»—i do NÆ I Gá»ŒI tá»± ghĂ©p, Ä‘Ă£ mang sáºµn dáº¥u nhĂ¡y.
            var wanted = (statusList ?? "").Split((char)124, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().Trim((char)39)).Where(x => x.Length > 0).ToList();
            var statusMatched = wanted.Count == 0 || wanted.Contains(ro.Status);
            if (!statusMatched)
                return Results.Ok(new
                {
                    pushed = false, roNo = no, status = ro.Status,
                    reason = "Trang thai khong nam trong danh sach => nguon tra DataTable rong va BO QUA im lang.",
                    sourceSkipsSilently = "khoi ghi log nam BEN TRONG nhanh co dong nen khong day cung khong log",
                });

            var car = ro.Vin == null ? null : await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.FrameNo == ro.Vin);
            var cus = ro.CusID == null ? null : await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == ro.CusID);
            var mdl = car?.ModelCode == null ? null : await db.ServiceModels.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.ModelCode == car.ModelCode);

            // inner join Ser_Customer / Ser_Car á»Ÿ nguá»“n â‡’ thiáº¿u má»™t trong hai lĂ  KHĂ”NG Ä‘áº©y.
            var droppedByInnerJoins = cus is null || car is null;

            // #1213 SUA BUG THAT: cung loi nhu DmsWroStatusLabel â€” ham nay nhan RepairOrder.Status (chuoi tieng
            // Anh Mini luu), khong phai ma nguon tho, cac case cu khong bao gio khop.
            string StatusName(string st) => st switch
            {
                "Created" or "PrintedQuote" or "HasRO" => "Chá» sá»­a",
                "InGarage" => "Äang sá»­a",
                "Repaired" => "Sá»­a xong",
                "CheckEnd" => "Kiá»ƒm tra cuá»‘i cĂ¹ng",
                "Finished" => "ÄĂ£ giao xe",
                "Rejected" => "Lá»‡nh há»§y",          // nhĂ¡nh NĂ€Y cĂ³ á»Ÿ gĂ³i Hyundai Me, KHĂ”NG cĂ³ á»Ÿ #564
                _ => "KhĂ´ng xĂ¡c Ä‘á»‹nh",        // Paid váº«n thiáº¿u á»Ÿ cáº£ hai (Issue 981)
            };

            var payload = new
            {
                CustomerCode = ro.CusID, CustomerName = cus?.CusName,      // KHĂ”NG cáº¯t 30 nhÆ° nguá»“n
                CustomerMobile = cus?.Mobile, CustomerIDCardNo = cus?.IDCardNo,
                PlateNo = ro.LicensePlate, VIN = ro.Vin,
                TradeMarkCode = car?.TradeMark, ModelCode = car?.ModelCode, ModelName = mdl?.ModelName,
                CheckInDateTime = ro.CheckInDate, ActualDeliveryDateTime = ro.ActualDeliveryDate,
                PlanedDeliveryDateTime = ro.PlanedDeliveryDate,
                StatusCode = ro.Status, StatusName = StatusName(ro.Status),
                ro.FlagPause, RONo = ro.RONo, ro.CusRequest, ro.DealerCode, KM = ro.Km,
                Creator = ro.Creator,
                CreateDateTime = ro.CreatedAt, ro.LogLUDateTime,
                DeletionTime = "", DeletionStatus = "",   // Ä‘Ăºng nguá»“n: háº±ng CHUá»–I Rá»–NG, khĂ´ng pháº£i NULL
                Slot = cavityNo,
            };

            return Results.Ok(new
            {
                pushed = !droppedByInnerJoins, payload,
                droppedByInnerJoins,
                duplicateColumnSelectedTwice = "LogLUDateTime duoc chon HAI LAN giong het nhau => ADO.NET doi cot thu hai thanh LogLUDateTime1, goi day mang mot cot thua",
                everythingBakedNoRuntimeParams = new[] { "@strROID", "@strCavityID", "@strCavityNo", "@strStatus" },
                statusInClauseNotQuoted = "and ro.Status in (@strStatus) â€” noi goi phai tu tao chuoi da co nhay; hop dong NGAM giua hai file",
                statusLabelsDifferFromTvoVariant = "goi Hyundai Me CO nhanh REJ; #564 thi khong; ca hai deu thieu PAID (Issue 981)",
                innerJoinsWithoutDealerScope = "Ser_Customer chi noi CusID; Ser_Car noi carID + CusID",
                sourceTruncatesStringsAt30 = "Convert(nvarchar, x, 30) â€” ke ca CusRequest va CustomerName, du lieu CUT gui sang he cua hang",
                deletionFieldsAreEmptyStringsNotNull = true,
                cavityFetchedBySeparateQueryThenBaked = "left join Ser_Cavity bi comment; truy van rieng lay CavityNo roi dan vao chuoi lam cot Slot",
                multipleDataSourcesInOneQuery = "doc bang _dbDealer nhung Ser_MST_Model va Sys_User lay tu [CommonCenter]",
                // ===== #584 =====
                twoOverloadsSameName = "PushDataROToHyundaiMe co ban 3 tham so (LOC trang thai) va ban 2 tham so (KHONG loc) â€” cung ten cung file, trinh bien dich chon im lang theo so doi so",
                callersOfTwoArgOverload = new[] { "AssignmentOfWork.cs:889", "AssignmentOfWork.cs:1495" },
                statusFilterAppliedHere = wanted.Count > 0,
                constantValuesSerRoStage = "CRE/PRT/W4P/HPA/HRO/REJ/INGA/CEND/RPRD/PAID/FNS/NORE",
                twoConstantClassesSameMemberName = "Ser_RO_Stage.Repaired = RPRD nhung Ser_RO_Stage4Search.Repaired = RPRD,PAID",
                bakedInClauseWouldBreakWithGroupedConstant = "neu dung hang nhom thi in (RPRD,PAID) trong MOT cap nhay => literal co dau phay, khong khop gi ca",
                cancelGroupMatchesCommentedBranches = "Ser_RO_Stage4Search.Cancel = W4P,HPA,NORE dung bang ba nhanh bi comment o #564",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #582 BIĂN Báº¢N NHáº¬P KHO IN GIáº¤Y (`Blt_SerStockInPaperRpt`, `Bulletin.cs:23`) =====
        // HĂ m náº±m **nháº§m file** (`BizCarSv.Bulletin.cs`) dĂ¹ khĂ´ng liĂªn quan báº£n tin â€” tra theo tĂªn báº£ng nguá»“n
        //   (`Ser_Inv_StockIn`) má»›i tháº¥y; tĂ¬m theo "file nĂ o chá»©a nghiá»‡p vá»¥ kho" thĂ¬ trÆ°á»£t.
        //
        // đŸ”´đŸ”´ **HAI `INNER JOIN` SANG DANH Má»¤C, Äá»€U KĂˆM RĂ€NG BUá»˜C Äáº I LĂ â€” TRĂN Má»˜T CHá»¨NG Tá»ª IN**:
        //     Ä‘áº§u phiáº¿u: `INNER JOIN Ser_MST_Supplier su ON si.SupplierID = su.SupplierID **AND si.DealerCode = su.DealerCode**`
        //     chi tiáº¿t:  `INNER JOIN Ser_Mst_Part p ON sid.PartID = p.PartID **AND sid.DealerCode = p.DealerCode**`
        //   â‡’ (a) NhĂ  cung cáº¥p **chÆ°a khai á»Ÿ Ä‘áº¡i lĂ½ Ä‘Ă³** â‡’ **cáº£ phiáº¿u biáº¿n máº¥t** khá»i biĂªn báº£n.
        //     (b) Phá»¥ tĂ¹ng chÆ°a khai á»Ÿ Ä‘áº¡i lĂ½ â‡’ **dĂ²ng chi tiáº¿t rÆ¡i** trong khi **Ä‘áº§u phiáº¿u váº«n in** â‡’ tá» giáº¥y cĂ³
        //         phiáº¿u nhÆ°ng **thiáº¿u dĂ²ng hĂ ng**, vĂ  **tá»•ng tiá»n in ra thiáº¿u** mĂ  khĂ´ng má»™t dĂ²ng cáº£nh bĂ¡o nĂ o.
        //   CĂ¹ng há» #567 (biá»ƒu máº«u in): sai á»Ÿ Ä‘Ă¢y khĂ´ng chá»‰ lĂ  sá»‘ liá»‡u lá»‡ch mĂ  lĂ  **chá»©ng tá»« giáº¥y sai**.
        //   đŸ“Œ Port dĂ¹ng `left join` Ä‘á»ƒ **giá»¯ dĂ²ng**, vĂ  **Ä‘áº¿m** sá»‘ dĂ²ng nguá»“n sáº½ lĂ m rÆ¡i (`droppedByâ€¦`).
        // đŸ”´ **`LEFT JOIN Ser_Mst_Location l ON sid.ActualLocationID = l.LocationID` â€” THIáº¾U Váº¾ Äáº I LĂ**, trong khi
        //   **cáº£ hai** join phĂ­a trĂªn Ä‘á»u cĂ³ `AND â€¦ DealerCode = â€¦` â‡’ mĂ£ vá»‹ trĂ­ trĂ¹ng nhau giá»¯a hai Ä‘áº¡i lĂ½ lĂ 
        //   **ná»Ÿ dĂ²ng chi tiáº¿t** (Ä‘Ăºng dáº¡ng Ä‘Ă£ gáº·p á»Ÿ `sys_user` #563 vĂ  `ser_customer` #572).
        // đŸ”´ **`#region // Check` HOĂ€N TOĂ€N Rá»–NG** (trĂ­ch theo #403) â€” cá»™ng vá»›i hai bá»™ lá»c dĂ¹ng `BuildClause` **khĂ´ng**
        //   **toĂ¡n tá»­** (`si.DealerCode`, `si.StockInNo`): client gá»­i giĂ¡ trá»‹ tráº§n â‡’ **bá» im láº·ng** â‡’ biĂªn báº£n in
        //   **toĂ n bá»™ phiáº¿u nháº­p cá»§a má»i Ä‘áº¡i lĂ½**. ÄĂ¢y lĂ  **láº§n thá»© hai** gáº·p cáº·p "bĂ¡o cĂ¡o in + guard rá»—ng + `BuildClause`
        //   thiáº¿u toĂ¡n tá»­" (láº§n Ä‘áº§u #567) â‡’ khĂ´ng pháº£i cĂ¡ biá»‡t.
        // đŸ”´ **BA Cá»˜T TIá»€N Äá»˜C Láº¬P, KHĂ”NG Cá»˜T NĂ€O Gá»’M THUáº¾**:
        //     `Cost = ISNULL(sid.Price,0)`
        //     `TotalPrice = ISNULL(sid.Price,0) * ISNULL(sid.Quantity,0)`
        //     `VAT = ISNULL(sid.VAT,0) * Price * Quantity * **0.01**`
        //   â‡’ `TotalPrice` lĂ  tiá»n **trÆ°á»›c thuáº¿**; muá»‘n tá»•ng pháº£i tá»± cá»™ng `TotalPrice + VAT`. **KhĂ´ng cĂ³ phĂ©p lĂ m
        //     trĂ²n nĂ o** (#408) â‡’ sá»‘ láº» Ä‘i tháº³ng ra giáº¥y. Port tráº£ **cáº£ ba** cá»™t **vĂ ** tá»•ng Ä‘Ă£ cá»™ng, ghi rĂµ.
        // â ï¸ Báº£ng chi tiáº¿t chá»‰ Ä‘Æ°á»£c sinh khi `strIsGetDetail` báº±ng `TConst.Flag.Active`; ngÆ°á»£c láº¡i cá» Ä‘Æ°á»£c thay báº±ng
        //   chuá»—i `"-- Nothing."` â‡’ káº¿t quáº£ **chá»‰ cĂ³ hai báº£ng**. Chá»— gá»i pháº£i tá»± biáº¿t mĂ  khĂ´ng Ä‘á»c `Tables[2]`.
        // â ï¸ `SELECT si.*` â‡’ há»£p Ä‘á»“ng khĂ´ng xĂ¡c Ä‘á»‹nh (láº·p láº¡i #564/#572).
        app.MapGet("/api/stockins/paper-report", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? stockInNo, bool? withDetail) =>
        {
            // Nguá»“n KHĂ”NG cháº·n tham sá»‘ rá»—ng (#region Check rá»—ng) â‡’ in cáº£ há»‡. Port báº¯t buá»™c má»™t trong hai.
            if (string.IsNullOrWhiteSpace(dealerCode) && string.IsNullOrWhiteSpace(stockInNo))
                return Results.BadRequest(new
                {
                    error = "Can dealerCode hoac stockInNo â€” nguon khong chan nen in toan bo phieu nhap moi dai ly.",
                    sourceCheckRegionIsEmpty = true,
                });

            var hq = db.ServiceStockIns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) hq = hq.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(stockInNo)) hq = hq.Where(x => x.StockInNo == stockInNo!.Trim());
            var heads = await hq.OrderBy(x => x.StockInNo).AsNoTracking().ToListAsync();
            if (heads.Count == 0) return Results.NotFound(new { error = "Khong co phieu nhap nao khop." });

            var supCodes = heads.Select(x => x.SupplierCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var sups = await db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId && supCodes.Contains(x.SupplierCode)).AsNoTracking().ToListAsync();
            // INNER JOIN danh má»¥c NCC kĂ¨m DealerCode â‡’ nguá»“n lĂ m RÆ I Cáº¢ PHIáº¾U.
            var droppedHeadsBySupplierJoin = heads.Count(h => h.SupplierCode == null
                || !sups.Any(sp => sp.SupplierCode == h.SupplierCode));

            var ids = heads.Select(h => h.Id).ToList();
            var lines = withDetail == true
                ? await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.ServiceStockInId)).AsNoTracking().ToListAsync()
                : new List<ServiceStockInLine>();

            var items = heads.Select(h =>
            {
                var sp = h.SupplierCode == null ? null : sups.FirstOrDefault(x => x.SupplierCode == h.SupplierCode);
                var det = lines.Where(l => l.ServiceStockInId == h.Id).Select(l => new
                {
                    l.PartCode, l.PartName, l.Quantity, l.ActualLocationCode,
                    cost = l.Price,
                    totalPrice = l.Price * l.Quantity,                      // TRÆ¯á»C thuáº¿, Ä‘Ăºng nguá»“n
                    vat = l.Vat * l.Price * l.Quantity * 0.01m,             // nguá»“n nhĂ¢n 0.01, khĂ´ng lĂ m trĂ²n
                    totalWithVat = l.Price * l.Quantity * (1m + l.Vat * 0.01m),   // port cá»™ng sáºµn â€” nguá»“n KHĂ”NG cĂ³
                }).ToList();
                return new
                {
                    h.StockInNo, h.DealerCode, h.StockInDate, h.Status, h.TotalAmount,
                    supplierCode = h.SupplierCode,
                    supplierName = sp?.SupplierName, supplierAddress = sp?.Address,
                    supplierMissingInCatalog = sp is null,
                    detailCount = det.Count, detail = det,
                    detailSubTotal = det.Sum(x => x.totalPrice),
                    detailVat = det.Sum(x => x.vat),
                    detailTotal = det.Sum(x => x.totalWithVat),
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items, withDetail = withDetail == true,
                sourceInnerJoinsDropRows = "Ser_MST_Supplier (roi CA PHIEU) va Ser_Mst_Part (roi DONG CHI TIET) deu inner join kem AND DealerCode",
                droppedHeadsBySupplierJoin,
                detailLinesMayVanishSilently = "dong chi tiet roi ma dau phieu van in => to giay thieu dong hang, tong tien thieu, khong canh bao",
                locationJoinMissingDealerScope = "LEFT JOIN Ser_Mst_Location chi noi LocationID, khong noi DealerCode => no dong",
                twoFiltersWithoutOperator = new[] { "si.DealerCode", "si.StockInNo" },
                checkRegionIsEmptyInSource = true,
                threeMoneyColumnsNoneIncludeVat = "Cost = Price; TotalPrice = Price*Quantity (TRUOC thue); VAT = VAT*Price*Quantity*0.01",
                noRoundingAnywhereInSource = "khong co Math.Round/Convert => so le di thang ra giay",
                detailTableOmittedWhenFlagOff = "zzzzClauseSelect_Inv_StockInDetail bi thay bang chuoi -- Nothing. => ket qua chi co HAI bang",
                functionLivesInUnrelatedFile = "Blt_SerStockInPaperRpt nam trong BizCarSv.Bulletin.cs du la nghiep vu kho",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #581 TRA Báº¢N TIN THEO VIN â€” **HAI WS Gá»ŒI HAI Báº¢N, Äá»ŒC HAI DB KHĂC NHAU** =====
        // Nguá»“n cĂ³ **nÄƒm** báº£n cĂ¹ng tĂªn gá»‘c `Blt_Bulletin_Get_byVin` (`:2987` tráº§n Â· `_New20180625` `:3155` Â·
        //   `_New20191104` `:3367` Â· `_New20210618` `:3585` Â· `_New20221114` `:3796`). Hai báº£n **Ä‘ang sá»‘ng**:
        //     `HTCWSCarSv**Tab**/WSCarSvTab.asmx.cs:6169`  â†’ `Blt_Bulletin_Get_byVin_**New20191104**`
        //     `HTCWSCarSv/WSCarSv.asmx.cs:26446`          â†’ `Blt_Bulletin_Get_byVin_**New20221114**`
        //   â ï¸ **Cáº£ nÄƒm báº£n Ä‘á»u Ä‘áº·t `strFunctionName = "Blt_Bulletin_Get_byVin"`** (khĂ´ng háº­u tá»‘) â‡’ log khĂ´ng phĂ¢n
        //     biá»‡t Ä‘Æ°á»£c báº£n nĂ o cháº¡y â€” Ä‘Ăºng báº«y Ä‘Ă£ ghi á»Ÿ #562, nay gáº·p á»Ÿ quy mĂ´ **nÄƒm** báº£n.
        //
        // đŸ“ DIFF hai báº£n Ä‘ang sá»‘ng (luáº­t #414):
        // đŸ”´đŸ”´ **KHĂC NGUá»’N Dá»® LIá»†U, KHĂ”NG PHáº¢I KHĂC LOGIC**: báº£n Tab Ä‘á»c báº£ng **táº¡i chá»—**
        //     `inner join Btl_Bulletin_VIN bv` Â· `inner join Btl_Bulletin bb`
        //   cĂ²n báº£n Main Ä‘á»c **cross-DB** cho **má»i** báº£ng:
        //     `inner join [@strDBName_CommonCenter].[dbo].Btl_Bulletin_VIN bv`
        //     `inner join [@strDBName_CommonCenter].[dbo].Btl_Bulletin bb`
        //     `inner join [@strDBName_CommonCenter].[dbo].Btl_BulletinDtl bdtl`
        //   â‡’ **MĂ¡y tĂ­nh báº£ng ngoĂ i xÆ°á»Ÿng vĂ  web ná»™i bá»™ Ä‘á»c hai DB khĂ¡c nhau** cho cĂ¹ng má»™t cĂ¢u há»i "xe nĂ y cĂ³ báº£n
        //     tin nĂ o?". GhĂ©p vá»›i #577 (báº£n sao WH **khĂ´ng cĂ³** ná»™i dung tá»‡p) vĂ  #580 (chá»‰ hĂ m Sá»¬A má»›i ghi VIN):
        //     hai kĂªnh cĂ³ thá»ƒ tráº£ **hai danh sĂ¡ch khĂ¡c nhau**, vĂ  kĂªnh Ä‘á»c DB kho cĂ²n **máº¥t file Ä‘Ă­nh kĂ¨m**.
        // đŸ”´ Báº£n Main (má»›i hÆ¡n) **thĂªm** bá»™ lá»c `strDateExpiredConditionList` vĂ  cá»™t `bb.DateExpired` â‡’ báº£n Tab
        //   **khĂ´ng lá»c Ä‘Æ°á»£c theo háº¡n**: mĂ¡y tĂ­nh báº£ng tháº¥y cáº£ báº£n tin **Ä‘Ă£ háº¿t háº¡n**, web thĂ¬ lá»c Ä‘Æ°á»£c.
        // âª Kiá»ƒm tra Ă¢m tĂ­nh (luáº­t #410): `BuildClause("and", "**b**.DateExpired", â€¦)` dĂ¹ng alias `b` â€” soi láº¡i cĂ¢u
        //   thĂ¬ báº£ng gá»‘c Ä‘Ăºng lĂ  `â€¦ .Btl_Bulletin **b**` vĂ  cá» Ä‘Æ°á»£c chĂ¨n **trong chĂ­nh cĂ¢u Ä‘Ă³** â‡’ **alias khá»›p**,
        //   khĂ´ng pháº£i lá»c nháº§m báº£ng. (Alias `bb` á»Ÿ cĂ¡c cĂ¢u sau lĂ  báº£ng khĂ¡c, khĂ´ng dĂ­nh bá»™ lá»c nĂ y.)
        // â ï¸ Báº£n Tab cĂ²n dĂ¹ng **tháº¿ há»‡ log cÅ©** (`_log.WriteLogAsync` + `nTidSeq`), báº£n Main dĂ¹ng `ProcessBizReq` â€”
        //   láº¡i má»™t ca "kiá»ƒu cÅ© mĂ  váº«n sá»‘ng" (Ä‘Ă£ ghi á»Ÿ #579).
        // ===== đŸ”´đŸ”´đŸ”´ #853 PARITY: `Blt_Bulletin_Get*` â€” **CHĂN** HĂ€M, **Bá»N** Cá»”NG VĂ€O, **Bá»N** HĂ€NH VI =====
        // Mini Ä‘Ă£ cĂ³ `/api/bulletins/by-vin` â‡’ **vĂ²ng parity, KHĂ”NG tÄƒng bá»™ Ä‘áº¿m mĂ n**.
        // `BizCarSv.Bulletin.cs` cĂ³ **chĂ­n** hĂ m `Blt_Bulletin_Get*`. Grep `_biz.Blt_Bulletin_Get` á»Ÿ **má»i** vá» bá»c
        // (luáº­t #333) cho báº£ng Ä‘á»‹nh tuyáº¿n **tháº­t**:
        //   `HTCWSCarSv/WSCarSv.asmx.cs` (báº£n hiá»‡n hĂ nh) â†’ `_20210224` Â· `_byVin_**New20210618**` Â· `_OnlyByBulletinID`
        //   `HTCWSCarSv/WSCarSv.asmx.**20210208**.cs` vĂ  `.**20210412**.cs` â†’ báº£n **thÆ°á»ng** Â· `_byVin_**New20180625**`
        //   `HTCWSCarSvTab/WSCarSvTab.asmx.cs` (+ `.20210412`) â†’ **chá»‰** `_byVin_**New20191104**`
        //   `TERP.WSCarSv/App_Code/WSCarSv.cs` â†’ báº£n **thÆ°á»ng** Â· `_byVin` **thÆ°á»ng**
        //   â‡’ **Bá»‘n** biáº¿n thá»ƒ `byVin` cĂ¹ng sá»‘ng, má»—i cá»•ng vĂ o má»™t báº£n. VĂ  **hai** hĂ m **KHĂ”NG vá» bá»c nĂ o gá»i**:
        //     `Blt_Bulletin_Get_**New20191104**` (`:2715` md5 `f015024a`) Â· `Blt_Bulletin_Get_byVin_**ForTab**`
        //     (`:3891` md5 `9cb39738`) â‡’ **CHáº¾T**, dĂ¹ tĂªn `ForTab` gá»£i Ă½ nĂ³ má»›i lĂ  báº£n cho mĂ¡y tĂ­nh báº£ng.
        //   **3B**: `_New20180625` `60c01c50` Â· `_New20191104` `c68b6f05` Â· `_New20210618` `41432aca` â€” **KHá»P** mĂ¡y 150;
        //     `_20210224` lá»‡ch (`5211a76a` vs `07669279`) â‡’ cĂ²n ná»£ diff, **chÆ°a káº¿t luáº­n**.
        //
        // đŸ”´đŸ”´đŸ”´ **MĂY TĂNH Báº¢NG VĂ€ WEB Äá»ŒC HAI KHO Dá»® LIá»†U KHĂC NHAU**
        //   `_byVin_New20191104` (tablet): `from **Btl_Bulletin** b â€¦ inner join **Btl_Bulletin_VIN** bv` â€” báº£ng **cá»¥c bá»™**.
        //   `_byVin_New20210618` (web)   : `from **[@strDBName_CommonCenter].[dbo].Btl_Bulletin** b â€¦` â€” **DB trung tĂ¢m**
        //     (`_strConfig_DBName_Main` Ä‘Æ°á»£c bÆ¡m vĂ o qua `Replace`).
        //   â‡’ CĂ¹ng má»™t VIN, cĂ¹ng má»™t API, **hai nguá»“n sá»± tháº­t**. Báº£n tin phĂ¡t á»Ÿ trung tĂ¢m mĂ  chÆ°a Ä‘á»“ng bá»™ xuá»‘ng DB
        //     cá»¥c bá»™ thĂ¬ **mĂ¡y tĂ­nh báº£ng khĂ´ng tháº¥y**; ngÆ°á»£c láº¡i báº£n tin cÅ© cĂ²n sĂ³t á»Ÿ cá»¥c bá»™ thĂ¬ tablet **váº«n tháº¥y**.
        //
        // đŸ”´đŸ”´ **Sá» Báº¢NG TRáº¢ Vá»€ KHĂC NHAU**: báº£n `_New20210618` cĂ³ thĂªm háº³n má»™t cĂ¢u `----: Btl_BulletinDtl` vĂ 
        //   `dsGetData.Tables[**2**].TableName = "Btl_BulletinDtl";` â‡’ web nháº­n **ba** báº£ng, tablet nháº­n **hai**.
        //   â‡’ Client tablet **khĂ´ng bao giá» nháº­n chi tiáº¿t báº£n tin** â€” khĂ´ng pháº£i vĂ¬ quyá»n, mĂ  vĂ¬ **gá»i nháº§m tháº¿ há»‡**.
        //
        // đŸ”´đŸ”´ **Cá»˜T `DateExpired` Máº¤T Rá»’I QUAY Láº I**: cĂ³ á»Ÿ `_New20180625`, **biáº¿n máº¥t** á»Ÿ `_New20191104`,
        //   **quay láº¡i** á»Ÿ `_New20210618` (`, bb.DateExpired`).
        //   â‡’ MĂ¡y tĂ­nh báº£ng **khĂ´ng cĂ³ háº¡n báº£n tin** â‡’ khĂ´ng lá»c/hiá»ƒn thá»‹ Ä‘Æ°á»£c báº£n tin Ä‘Ă£ háº¿t háº¡n.
        //   â‡’ ÄĂ¢y lĂ  báº±ng chá»©ng rĂµ nháº¥t cho luáº­t #333: **thá»© tá»± thá»i gian cá»§a háº­u tá»‘ KHĂ”NG pháº£i thá»© tá»± tiáº¿n hoĂ¡**
        //     â€” báº£n giá»¯a **thá»¥t lĂ¹i** so vá»›i báº£n trÆ°á»›c nĂ³.
        //
        // đŸ”´đŸ”´đŸ”´ **DANH SĂCH Cá»˜T Láº¶P TRONG CĂ™NG Má»˜T `SELECT`** (`_New20191104`, báº£n **tablet Ä‘ang cháº¡y**):
        //     `select bb.BulletinID, bb.CreateDate, bb.FileNameAttachment, bb.IsActive, bb.Remark,`
        //     `       bb.LogLUDateTime, bb.LogLUBy, bb.UserCreate, bb.**BulletinID**, bb.**CreateDate**, bb.CreatedBy`
        //   â‡’ `BulletinID` vĂ  `CreateDate` **xuáº¥t hiá»‡n HAI Láº¦N**. ADO.NET khĂ´ng lá»—i, nĂ³ **tá»± Ä‘á»•i tĂªn** cá»™t thá»© hai
        //     thĂ nh `BulletinID1` / `CreateDate1` â‡’ client Ä‘á»c theo tĂªn cá»™t nháº­n thĂªm hai cá»™t rĂ¡c, vĂ  báº¥t ká»³ vĂ²ng láº·p
        //     `foreach (DataColumn â€¦)` nĂ o cÅ©ng Ä‘áº¿m thá»«a.
        //
        // âª **`RollbackSafety(_dbMain)` á» Lá»I RA THĂ€NH CĂ”NG Cá»¦A Báº¢N Má»I LĂ€ ÄĂNG, KHĂ”NG PHáº¢I Bá»†NH #710**
        //   `_New20191104` dĂ¹ng `CommitSafety(_dbMain)`; `_New20210618` Ä‘á»•i thĂ nh `RollbackSafety(_dbMain)`.
        //   ÄĂ¢y lĂ  hĂ m **chá»‰ Ä‘á»c** â‡’ rollback Ä‘á»ƒ **nháº£ khoĂ¡ sá»›m** lĂ  Ä‘Ăºng (Ä‘Ă£ ghi á»Ÿ ghi chĂº `positiveRollbackOnSuccessIsCorrectHere`).
        //   â‡’ Ghi láº¡i nhÆ° **má»™t cáº£i tiáº¿n tháº­t** cá»§a tháº¿ há»‡ má»›i, Ä‘á»«ng Ä‘áº¿m nháº§m thĂ nh lá»—i.
        // âª **HAI THáº¾ Há»† KHUĂ”N Háº  Táº¦NG**: `_New20191104` tá»± gá»i `_log.WriteLogAsync(â€¦)` + `myUtils_ValidateId(â€¦)`;
        //   `_New20210618` dĂ¹ng `ProcessBizReq(â€¦)` / `ProcessBizReturn(â€¦)`. CĂ¹ng viá»‡c, hai cĂ¡ch â€” khĂ´ng pháº£i lá»—i,
        //   nhÆ°ng giáº£i thĂ­ch vĂ¬ sao `Raise`/`SaveData` Ä‘áº¿m khĂ¡c nhau giá»¯a cĂ¡c tháº¿ há»‡.
        // đŸ“Œ Mini: `/api/bulletins/by-vin` Ä‘Ă£ cĂ³ â‡’ vĂ²ng nĂ y **chá»‰ ghi cá»**; thĂªm endpoint tra cá»©u Ä‘á»‹nh tuyáº¿n bá»‘n cá»•ng.
        // ===== đŸ”´đŸ”´đŸ”´ #854 MĂ€N Má»I: Gáº®N Lá»CH Háº¸N VĂ€O PHIáº¾U Sá»¬A CHá»®A â€” `Ser_RO_UpdateAppId` =====
        // `BizCarSv.Appointment.cs:1955-2085` md5 `35f225c2` (131 dĂ²ng), LIVE (**4** vá» bá»c). **3B**: **KHá»P** mĂ¡y 150.
        // Mini cĂ³ cá»™t `RepairOrder.AppId` (#271) nhÆ°ng **khĂ´ng endpoint nĂ o ghi nĂ³** â‡’ mĂ n má»›i.
        //
        // đŸ”´đŸ”´đŸ”´ **`Rows[0]` TRáº¦N, VĂ€ TOĂ€N HĂ€M KHĂ”NG Má»˜T `Raise`**
        //   `dt_Ser_RO = GetTableContents(_dbDealer, "Ser_RO", "top 1 *", "", "ROID","=",strROID);`
        //   `dt_Ser_RO.**Rows[0]**["AppId"] = strAppId;`  â† **dĂ²ng ngay sau**, khĂ´ng kiá»ƒm `Rows.Count`
        //   â‡’ `strROID` sai (hoáº·c phiáº¿u **chÆ°a Ä‘á»“ng bá»™ xuá»‘ng DB Ä‘áº¡i lĂ½**) â‡’ `IndexOutOfRange` thĂ´, khĂ´ng mĂ£ lá»—i.
        //   â‡’ Thuá»™c nhĂ³m **44 site tráº§n trá»¥i** cá»§a #814. Ăp **#403** â€” trĂ­ch trá»n danh sĂ¡ch region:
        //     `#region // Temp:` Â· `#region // Init:` Â· `#region // **Check Input Detail:**` Â· `#region // Update:`
        //     Â· `#region // Ser_RO:` Â· catch Â· finally. Region tĂªn `Check Input Detail` **chá»‰ chá»©a**
        //     `string strTDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");` â‡’ **rá»—ng vá» nghiá»‡p vá»¥**.
        //   â‡’ **Láº§n thá»© NÄ‚M** gáº·p region-Check-rá»—ng (#841, #843, #845, #851, Ä‘Ă¢y); vĂ  Ä‘Ă¢y thuá»™c **trÆ°á»ng há»£p con (i)**
        //     cá»§a #851 â€” **khĂ´ng cĂ³ guard á»Ÿ báº¥t ká»³ region nĂ o**, chá»© khĂ´ng pháº£i guard Ä‘áº·t nháº§m chá»—.
        //
        // đŸ”´đŸ”´ **Äá»ŒC `_dbDealer` NHÆ¯NG GHI Cáº¢ BA CSDL** â€” ca thá»© HAI cá»§a kiá»ƒu "guard háº¹p hÆ¡n pháº¡m vi ghi"
        //   `_dbMain.SaveData("Ser_RO", â€¦)` Â· `_dbWH.SaveData(â€¦)` Â· `if (bNeedTransaction_Dealer) _dbDealer.SaveData(â€¦)`
        //   â‡’ Phiáº¿u **cĂ³ á»Ÿ Main/WH nhÆ°ng chÆ°a xuá»‘ng Dealer** â‡’ ná»• ngay á»Ÿ `Rows[0]`, dĂ¹ báº£n Main hoĂ n toĂ n há»£p lá»‡.
        //   â‡’ ÄĂºng kiá»ƒu #851 (`SerMstPartUpdateActive`) â‡’ **hai ca** â‡’ cá»§ng cá»‘ #338, **chÆ°a Ä‘á»§ ba Ä‘á»ƒ gá»i lĂ  khuĂ´n táº§ng**.
        //   â‡’ VĂ  `DataTable` mang **schema cá»§a Dealer** láº¡i Ä‘Æ°á»£c `SaveData` lĂªn Main/WH.
        //
        // đŸ”´đŸ”´ **KHĂ”NG KIá»‚M Lá»CH Háº¸N CĂ“ THáº¬T, CÅ¨NG KHĂ”NG KIá»‚M PHIáº¾U ÄĂƒ Gáº®N Lá»CH KHĂC**
        //   `strAppId` Ä‘Æ°á»£c gĂ¡n tháº³ng vĂ o cá»™t `AppId` â€” **khĂ´ng** má»™t truy váº¥n nĂ o tra báº£ng lá»‹ch háº¹n.
        //   â‡’ â‘  Gáº¯n `AppId` **khĂ´ng tá»“n táº¡i** â‡’ phiáº¿u trá» tá»›i lá»‹ch háº¹n **ma**; mĂ n lá»‹ch háº¹n lá»c
        //       `BuildClauseConditionList("and", "ro.AppId", â€¦)` (`Ser_RO_Get_ByAppId`) sáº½ **khĂ´ng bao giá»** tĂ¬m ra nĂ³,
        //       nhÆ°ng phiáº¿u váº«n mang giĂ¡ trá»‹ rĂ¡c.
        //   â‡’ â‘¡ Phiáº¿u **Ä‘Ă£ cĂ³** `AppId` khĂ¡c â‡’ bá»‹ **ghi Ä‘Ă¨ im láº·ng**, liĂªn káº¿t cÅ© máº¥t, **khĂ´ng** cĂ³ báº£n ghi lá»‹ch sá»­.
        //   â‡’ Há»‡ quáº£ nghiá»‡p vá»¥ Ä‘Ă£ ghi á»Ÿ #271: `AppId` khĂ¡c rá»—ng â‡’ **khĂ¡ch cĂ³ háº¹n** â‡’ Ä‘áº©y dá»¯ liá»‡u sang HCC;
        //     `AppId` rá»—ng â‡’ khĂ¡ch vĂ£ng lai, **khĂ´ng Ä‘áº©y gĂ¬**. Váº­y má»™t `AppId` rĂ¡c **báº­t nháº§m** cáº£ luá»“ng gá»­i HCC.
        // đŸ“Œ Mini: `POST /api/repairorders/{roNo}/appointment` â€” **kiá»ƒm lá»‹ch háº¹n tá»“n táº¡i**, **bĂ¡o** khi ghi Ä‘Ă¨ liĂªn káº¿t cÅ©
        //   (nguá»“n im láº·ng), vĂ  tráº£ `willPushToHcc` Ä‘á»ƒ tháº¥y rĂµ há»‡ quáº£ cá»§a viá»‡c Ä‘áº·t `AppId`.
        // merge: bá» POST /api/repairorders/{roNo}/appointment cá»§a session-a (trĂ¹ng /appid #409 cá»§a master; AppId = khoĂ¡ sá»‘ lá»‹ch háº¹n).
        app.MapGet("/api/_meta/bulletin-generation-routing", () => Results.Ok(new
        {
            totalGetFunctions = 9,
            routing = new[]
            {
                "HTCWSCarSv/WSCarSv.asmx.cs (ban hien hanh) -> Blt_Bulletin_Get_20210224, Blt_Bulletin_Get_byVin_New20210618, Blt_Bulletin_Get_OnlyByBulletinID",
                "HTCWSCarSv/WSCarSv.asmx.20210208.cs va .20210412.cs -> Blt_Bulletin_Get (thuong), Blt_Bulletin_Get_byVin_New20180625",
                "HTCWSCarSvTab/WSCarSvTab.asmx.cs (+ .20210412) -> CHI Blt_Bulletin_Get_byVin_New20191104",
                "TERP.WSCarSv/App_Code/WSCarSv.cs -> Blt_Bulletin_Get (thuong), Blt_Bulletin_Get_byVin (thuong)",
            },
            deadDespiteSuggestiveName = "HAI ham KHONG vo boc nao goi: Blt_Bulletin_Get_New20191104 (:2715 md5 f015024a) va Blt_Bulletin_Get_byVin_ForTab (:3891 md5 9cb39738) => CHET, du ten ForTab goi y no moi la ban cho may tinh bang",
            tabletAndWebReadDifferentDatabases = "#853: _byVin_New20191104 (tablet) doc from Btl_Bulletin b ... inner join Btl_Bulletin_VIN bv â€” bang CUC BO; _byVin_New20210618 (web) doc from [@strDBName_CommonCenter].[dbo].Btl_Bulletin b ... â€” DB TRUNG TAM (_strConfig_DBName_Main bom vao qua Replace). Cung mot VIN, cung mot API, HAI NGUON SU THAT: ban tin phat o trung tam ma chua dong bo xuong cuc bo thi may tinh bang KHONG THAY; nguoc lai ban tin cu con sot o cuc bo thi tablet VAN THAY",
            differentNumberOfResultTables = "ban _New20210618 co them han mot cau ----: Btl_BulletinDtl va dsGetData.Tables[2].TableName = Btl_BulletinDtl => web nhan BA bang, tablet nhan HAI => client tablet KHONG BAO GIO nhan chi tiet ban tin, khong phai vi quyen ma vi GOI NHAM THE HE",
            dateExpiredLostThenRestored = "cot DateExpired co o _New20180625, BIEN MAT o _New20191104, QUAY LAI o _New20210618 (, bb.DateExpired) => may tinh bang KHONG co han ban tin nen khong loc/hien thi duoc ban tin het han. Day la bang chung ro nhat cho luat #333: THU TU THOI GIAN CUA HAU TO KHONG PHAI THU TU TIEN HOA â€” ban giua THUT LUI so voi ban truoc no",
            duplicateColumnsInSelect = "DANH SACH COT LAP TRONG CUNG MOT SELECT o _New20191104 (ban TABLET DANG CHAY): select bb.BulletinID, bb.CreateDate, bb.FileNameAttachment, bb.IsActive, bb.Remark, bb.LogLUDateTime, bb.LogLUBy, bb.UserCreate, bb.BulletinID, bb.CreateDate, bb.CreatedBy => BulletinID va CreateDate xuat hien HAI LAN. ADO.NET khong loi, no TU DOI TEN cot thu hai thanh BulletinID1 / CreateDate1 => client doc theo ten cot nhan them hai cot rac, va moi vong lap foreach (DataColumn ...) deu dem thua",
            rollbackOnSuccessIsAnImprovementHere = "AM TINH: _New20191104 dung CommitSafety(_dbMain) con _New20210618 doi thanh RollbackSafety(_dbMain) o loi ra THANH CONG. Day la ham CHI DOC nen rollback de NHA KHOA SOM la DUNG (da ghi o positiveRollbackOnSuccessIsCorrectHere), KHONG phai benh #710 => ghi lai nhu MOT CAI TIEN THAT cua the he moi, dung dem nham thanh loi",
            twoGenerationsOfInfrastructureTemplate = "AM TINH: _New20191104 tu goi _log.WriteLogAsync(...) + myUtils_ValidateId(...); _New20210618 dung ProcessBizReq(...) / ProcessBizReturn(...). Cung viec, hai cach â€” khong phai loi, nhung giai thich vi sao phep dem Raise/SaveData khac nhau giua cac the he",
            twoMachinesVerified853 = "3B: _New20180625 60c01c50, _New20191104 c68b6f05, _New20210618 41432aca KHOP may 150; _20210224 LECH (5211a76a vs 07669279) => CON NO DIFF, chua ket luan",
        })).RequireAuthorization();

        app.MapGet("/api/bulletins/by-vin", async (AppDbContext db, ITenantContext t,
            string? vins, string? dealers, string? status, string? active,
            string? bulletinNo, string? remark, string? userCreate,
            DateTime? createFrom, DateTime? createTo,
            DateTime? expiredFrom, DateTime? expiredTo, string? channel) =>
        {
            // #581: kĂªnh gá»i quyáº¿t Ä‘á»‹nh Báº¢N nguá»“n â€” vĂ  do Ä‘Ă³ quyáº¿t Ä‘á»‹nh DB Ä‘á»c + cĂ³ lá»c háº¡n hay khĂ´ng.
            var isTablet = string.Equals((channel ?? "main").Trim(), "tab", StringComparison.OrdinalIgnoreCase);
            List<string> Split(string? s) => (s ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();

            var vinList = Split(vins);
            var dealerList = Split(dealers);
            var statusList = Split(status);

            var linkQ = db.BulletinVins.Where(x => x.OrgId == t.OrgId);
            if (vinList.Count > 0) linkQ = linkQ.Where(x => x.VinNo != null && vinList.Contains(x.VinNo));
            if (dealerList.Count > 0) linkQ = linkQ.Where(x => x.DealerCode != null && dealerList.Contains(x.DealerCode));
            var links = await linkQ.AsNoTracking().ToListAsync();

            // Trá»‘ng hiá»ƒu lĂ  "P" â€” Ä‘Ăºng nguá»“n (isnull(bv.Status, 'P')). Lá»c tráº¡ng thĂ¡i Ă¡p SAU khi Ä‘Ă£ bĂ¹ máº·c Ä‘á»‹nh.
            var linkRows = links.Select(x => new
            {
                x.BulletinNo, x.VinNo, x.DealerCode,
                Status = string.IsNullOrWhiteSpace(x.Status) ? "P" : x.Status!,
            }).ToList();
            if (statusList.Count > 0) linkRows = linkRows.Where(x => statusList.Contains(x.Status.ToUpperInvariant())).ToList();

            var nos = linkRows.Select(x => x.BulletinNo).Distinct().ToList();
            var bq = db.Bulletins.Where(b => b.OrgId == t.OrgId && nos.Contains(b.BulletinNo));
            if (!string.IsNullOrWhiteSpace(active)) bq = bq.Where(b => b.FlagActive == active!.Trim());
            // #461: ba bá»™ lá»c LIKE cá»§a táº§ng service (BulletinNo Â· Remark Â· UserCreate) + khoáº£ng ngĂ y táº¡o.
            if (!string.IsNullOrWhiteSpace(bulletinNo))
                bq = bq.Where(b => b.BulletinNo.Contains(bulletinNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(remark))
                bq = bq.Where(b => b.Remark != null && b.Remark.Contains(remark!.Trim()));
            if (!string.IsNullOrWhiteSpace(userCreate))
                bq = bq.Where(b => b.UserCreate != null && b.UserCreate.Contains(userCreate!.Trim()));
            if (createFrom.HasValue) bq = bq.Where(b => b.CreateDate >= createFrom);
            if (createTo.HasValue) bq = bq.Where(b => b.CreateDate <= createTo);
            // #461 Cá»˜T Má»I Cá»¦A Báº¢N 2022-11-14: lá»c theo háº¡n hiá»‡u lá»±c `b.DateExpired`.
            if (expiredFrom.HasValue) bq = bq.Where(b => b.DateExpired >= expiredFrom);
            if (expiredTo.HasValue) bq = bq.Where(b => b.DateExpired <= expiredTo);

            var bulletins = await bq.Select(b => new
            {
                b.BulletinNo, b.BulletinNoHMC, b.Remark, b.CreateDate, b.UserCreate,
                b.FileNameAttachment,
                // KHĂ”NG láº¥y theo sá»‘ thĂ´ng bĂ¡o Ä‘Ă³ng cá»©ng nhÆ° nguá»“n â€” láº¥y Ä‘Ăºng tá»‡p cá»§a chĂ­nh dĂ²ng nĂ y.
                b.FileAttachment,
                b.FlagActive, b.DateExpired,
                b.CreatedDate, b.CreatedBy, b.LogLUDateTime, b.LogLUBy, b.CreatedAt,   // #1454 Â§12
            }).ToListAsync();

            return Results.Ok(new
            {
                count = bulletins.Count, bulletins,
                vinLinks = linkRows,
                vinFilter = vinList, dealerFilter = dealerList, statusFilter = statusList,
                // ===== #581 =====
                channel = isTablet ? "tab (WSCarSvTab -> _New20191104)" : "main (WSCarSv -> _New20221114)",
                twoLiveVariantsReadDifferentDbs = "ban Tab doc bang TAI CHO; ban Main doc cross-DB tu [CommonCenter] cho CA BA bang",
                expiredFilterOnlyOnMainVariant = "ban Tab khong co strDateExpiredConditionList => may tinh bang thay ca ban tin DA HET HAN",
                expiredFilterApplied = expiredFrom.HasValue || expiredTo.HasValue,
                expiredFilterUnavailableOnTabInSource = isTablet && (expiredFrom.HasValue || expiredTo.HasValue),
                allFiveVariantsShareOneFunctionNameInLog = "moi ban deu dat strFunctionName = Blt_Bulletin_Get_byVin (khong hau to)",
                dateExpiredAliasVerified = "BuildClause dung alias b va cau goc la Btl_Bulletin b â€” alias KHOP (kiem tra am tinh)",
                hardcodedTestBulletinInSource = "TEST201911",
                divergenceNote = "Nguá»“n láº¥y FileAttachment báº±ng truy váº¥n con Ä‘Ă³ng cá»©ng BulletinNo = 'TEST201911' "
                    + "(khĂ´ng tÆ°Æ¡ng quan dĂ²ng nĂ o) â‡’ má»i thĂ´ng bĂ¡o nháº­n tá»‡p cá»§a má»™t báº£n ghi TEST. MiniHTC tráº£ Ä‘Ăºng "
                    + "tá»‡p cá»§a tá»«ng thĂ´ng bĂ¡o â€” Cá» Ă khĂ¡c nguá»“n, cáº§n nghiá»‡p vá»¥ xĂ¡c nháº­n.",
                duplicateColumnNote = "Nguá»“n select `bb.CreateDate` HAI Láº¦N â‡’ ADO tráº£ CreateDate vĂ  CreateDate1; "
                    + "map theo chá»‰ sá»‘ cá»™t sáº½ lá»‡ch.",
                bakeParamMixNote = "Nguá»“n trá»™n bake + param trĂªn cĂ¹ng token @strIsActive (Replace thay giĂ¡ trá»‹ thĂ´, "
                    + "khĂ´ng bá»c nhĂ¡y). Port dĂ¹ng tham sá»‘ tháº­t.",
                statusDefaultNote = "Status cá»§a dĂ²ng VIN trá»‘ng â‡’ hiá»ƒu lĂ  'P' (chá» xá»­ lĂ½), Ä‘Ăºng nguá»“n.",
                // ===== #461 =====
                sourceForcesActiveOnly = true,
                liveBizNote = "WS gá»i Blt_Bulletin_Get_byVin_New20221114 (Bulletin.cs:3796); ba báº£n cĂ²n láº¡i cá»§a "
                    + "cá»¥m 4 báº£n lĂ  code cháº¿t. Báº£n 2022-11-14 thĂªm bá»™ lá»c DateExpired vĂ  cá»™t BulletinNoHMC.",
                likeWithoutSpaceIsHarmless = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #579 `Blt_BulletinUpdate_Delete` (`Bulletin.cs:4354`) â€” **"XOĂ" THá»¨ HAI, KHĂC Háº²N CĂI THá»¨ NHáº¤T** =====
        // WS LIVE: `WSCarSv.asmx.cs:26257`. CĂ¹ng file vá»›i `Blt_Bullentin_Delete` (#578) mĂ  **khĂ¡c nhau má»i máº·t**:
        //
        // đŸ”´đŸ”´ **ÄĂ‚Y LĂ€ XOĂ Má»€M, VĂ€ CHá»ˆ GHI Má»˜T DB**: toĂ n thĂ¢n hĂ m chá»‰ cĂ³ **má»™t** thao tĂ¡c ghi â€”
        //     `if (!IsEmpty(strIsActive)) dt_Blt_Bulletin.Rows[0]["IsActive"] = strIsActive;`
        //     `else dt_Blt_Bulletin.Rows[0]["IsActive"] = DBNull.Value;`
        //     `alColumnEffective.Add("IsActive");`
        //     `**_dbMain**.SaveData("Btl_Bulletin", dt_Blt_Bulletin, alColumnEffective.ToArray());`
        //   **KhĂ´ng cĂ³ `_dbWH`**. Trong khi `Blt_Bullentin_Delete` (#578) xoĂ¡ **cá»©ng** á»Ÿ **cáº£ Main láº«n WH**.
        //   â‡’ Hai hĂ m tĂªn gáº§n giá»‘ng nhau, cĂ¹ng file, cĂ¹ng Ä‘Æ°á»£c WS gá»i, nhÆ°ng: má»™t **xoĂ¡ cá»©ng hai DB**, má»™t **áº©n má»m
        //     má»™t DB**. áº¨n báº£n tin á»Ÿ trung tĂ¢m xong, **kho váº«n tháº¥y nĂ³ Ä‘ang hoáº¡t Ä‘á»™ng** â€” vĂ  khĂ´ng ai Ä‘Æ°á»£c bĂ¡o.
        // đŸ”´ **Rá»–NG â‡’ `IsActive = DBNull`, KHĂ”NG PHáº¢I `"0"`**: hĂ m tĂªn *"Delete"* nhÆ°ng khi client **khĂ´ng gá»­i** cá»
        //   thĂ¬ cá»™t bá»‹ Ä‘áº·t **NULL**. Má»i cĂ¢u lá»c `IsActive = '1'` loáº¡i nĂ³ ra, má»i cĂ¢u `IsActive = '0'` **cÅ©ng** loáº¡i
        //   â‡’ báº£n tin rÆ¡i vĂ o tráº¡ng thĂ¡i **vĂ´ hĂ¬nh vá»›i cáº£ hai phĂ­a** â€” khĂ´ng hoáº¡t Ä‘á»™ng, cÅ©ng khĂ´ng náº±m trong danh
        //     sĂ¡ch Ä‘Ă£ áº©n. **Há»‡ quáº£ chuá»—i** y nhÆ° #575 (`DebitType` bá»‹ xoĂ¡ tráº¯ng).
        // đŸ”´ **TĂN NĂ“I Dá»I (láº§n thá»© hai sau #576)**: tham sá»‘ lĂ  `strIsActive` **tá»± do**, nĂªn gá»i hĂ m `..._Delete` vá»›i
        //   `strIsActive = "1"` chĂ­nh lĂ  **kĂ­ch hoáº¡t láº¡i** báº£n tin. Má»™t endpoint "xoĂ¡" dĂ¹ng Ä‘Æ°á»£c Ä‘á»ƒ "phá»¥c há»“i".
        // â ï¸ HĂ m nĂ y cĂ²n thuá»™c **tháº¿ há»‡ log cÅ©**: dĂ¹ng `_log.WriteLogAsync(...)` + `myUtils_ValidateId(...)` thay vĂ¬
        //   `ProcessBizReq/ProcessBizReturn` nhÆ° cĂ¡c hĂ m cĂ¹ng file â€” dáº¥u hiá»‡u code chÆ°a Ä‘Æ°á»£c nĂ¢ng theo khuĂ´n má»›i,
        //   dĂ¹ WS **váº«n gá»i**. (Äá»«ng suy "hĂ m kiá»ƒu cÅ© â‡’ hĂ m cháº¿t": á»Ÿ Ä‘Ă¢y kiá»ƒu cÅ© mĂ  **sá»‘ng**.)
        // â ï¸ `int nTidSeq = 0;` thá»«a â€” cĂ¹ng dáº¥u váº¿t chĂ©p hĂ m Ä‘Ă£ gáº·p á»Ÿ #574/#577.
        // đŸ“Œ MiniHTC: cá»™t tÆ°Æ¡ng á»©ng lĂ  `Bulletin.FlagActive`. Endpoint dÆ°á»›i **báº¯t buá»™c** truyá»n cá» (cháº·n Ä‘Ăºng lá»—
        //   NULL cá»§a nguá»“n) vĂ  ghi rĂµ hai Ä‘Æ°á»ng xoĂ¡ khĂ¡c nhau.
        app.MapPost("/api/bulletins/{bulletinNo}/set-active", async (string bulletinNo, AppDbContext db,
            ITenantContext t, string? isActive, string? partnerUserCode) =>
        {
            var no = bulletinNo.Trim().ToUpperInvariant();
            var b = await db.Bulletins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BulletinNo == no);
            if (b is null) return Results.NotFound(new { bulletinNo = no });   // nguá»“n: CheckExistBulletin

            var v = (isActive ?? "").Trim();
            if (v.Length == 0)
                return Results.BadRequest(new
                {
                    error = "isActive bat buoc â€” nguon de rong se ghi NULL, ban tin thanh vo hinh voi ca hai phia.",
                    sourceWritesNullWhenEmpty = true,
                });
            if (v is not ("0" or "1"))
                return Results.BadRequest(new { error = "isActive chi nhan 0 hoac 1 (Constants.Flag.Active = 1)." });

            b.FlagActive = v;
            // #1122 Â§12 gap: nguá»“n `UpdateBulletin_20210224` LUĂ”N ghi `LogLUDateTime`/`LogLUBy` = `strPartnerUserCode`
            // trong CĂ™NG cĂ¢u update Ä‘á»•i `IsActive` (Bulletin.cs:921, dĂ²ng 992-994) â€” port cÅ© bá» sĂ³t hoĂ n toĂ n.
            b.LogLUDateTime = DateTime.Now; b.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                b.BulletinNo, flagActive = b.FlagActive,
                action = v == "1" ? "kich hoat lai" : "an (xoa mem)",
                softDeleteWritesMainOnlyInSource = "toan ham chi co mot _dbMain.SaveData; KHONG co _dbWH => kho van thay ban tin dang hoat dong",
                hardDeleteTwinWritesBothDbs = "Blt_Bullentin_Delete (#578) xoa CUNG o ca Main lan WH",
                twoDeletePathsDifferentSemantics = "mot xoa cung hai DB, mot an mem mot DB â€” ten gan giong nhau, cung file, cung duoc WS goi",
                emptyBecomesNullNotZero = "else row[IsActive] = DBNull.Value => khong thuoc ca nhom dang hoat dong lan nhom da an",
                deleteFunctionCanReactivate = "tham so strIsActive tu do nen goi ham _Delete voi 1 la KICH HOAT LAI",
                sourceUsesOldLoggingGeneration = "_log.WriteLogAsync + myUtils_ValidateId thay vi ProcessBizReq â€” kieu cu ma VAN SONG",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #578 XOĂ Báº¢N TIN (`Blt_Bullentin_Delete`, `Bulletin.cs:2122`) =====
        // â ï¸ **TĂªn hĂ m SAI CHĂNH Táº¢ trong nguá»“n**: `Blt_**Bullentin**_Delete` (thiáº¿u chá»¯, "Bullentin" â‰  "Bulletin"),
        //   trong khi mĂ£ lá»—i láº¡i viáº¿t Ä‘Ăºng: `TError.ErrCarSv.Blt_**Bulletin**_Delete`. Giá»¯ nguyĂªn khi tra cá»©u â€”
        //   sá»­a "cho Ä‘Ăºng" lĂ  **grep trÆ°á»£t**. WS LIVE gá»i tháº³ng tĂªn sai nĂ y (`WSCarSv.asmx.cs:26288`).
        //
        // đŸ”´đŸ”´ **GUARD Háº¸P HÆ N HĂ€NH VI XOĂ â‡’ Máº¤T Dá»® LIá»†U IM Láº¶NG** (cĂ¹ng há» #571):
        //   Guard chá»‰ cháº·n khi báº£n tin cĂ³ dĂ²ng VIN thoáº£ **cáº£ hai** Ä‘iá»u kiá»‡n:
        //     `select top 1 t.BulletinID from Btl_Bulletin_VIN t join #tbl_Bulletin tb on â€¦`
        //     `where t.Status = 'F' **and** t.Dealercode is not NULL`
        //   NhÆ°ng lá»‡nh xoĂ¡ thĂ¬ **xoĂ¡ Sáº CH má»i dĂ²ng VIN** cá»§a báº£n tin:
        //     `select bbv.IDDetail into #tbl_Btl_Bulletin_VIN from Btl_Bulletin_VIN bbv where bbv.BulletinID = @BulletinID`
        //     `delete t from Btl_Bulletin_VIN t inner join #tbl_Btl_Bulletin_VIN q on t.IDDetail = q.IDDetail`
        //   â‡’ Báº£n tin cĂ³ xe á»Ÿ **tráº¡ng thĂ¡i khĂ¡c `'F'`** (hoáº·c chÆ°a gĂ¡n Ä‘áº¡i lĂ½) **váº«n xoĂ¡ Ä‘Æ°á»£c**, vĂ  **kĂ©o theo**
        //     toĂ n bá»™ danh sĂ¡ch xe â€” khĂ´ng cáº£nh bĂ¡o, khĂ´ng log. Guard há»i *"cĂ³ xe ÄĂƒ Xá»¬ LĂ khĂ´ng?"*, lá»‡nh lĂ m
        //     *"xoĂ¡ Má»ŒI xe"*.
        // đŸ”´ **CHI TIáº¾T `Btl_BulletinDtl` KHĂ”NG Bá» XOĂ**: cĂ¢u xoĂ¡ chá»‰ Ä‘á»¥ng `Btl_Bulletin_VIN` vĂ  `Btl_Bulletin`.
        //   Trong khi `Blt_BulletinCreate_20210224` (#577) **cĂ³** ghi `Btl_BulletinDtl` (mĂ£ dá»‹ch vá»¥ / phá»¥ tĂ¹ng) á»Ÿ
        //   **cáº£ hai** DB â‡’ xoĂ¡ báº£n tin Ä‘á»ƒ láº¡i **chi tiáº¿t má»“ cĂ´i á»Ÿ cáº£ Main láº«n WH**. So vá»›i #571 (má»“ cĂ´i chá»‰ á»Ÿ kho),
        //   á»Ÿ Ä‘Ă¢y má»“ cĂ´i **hai nÆ¡i** vĂ¬ cĂ¹ng má»™t cĂ¢u SQL cháº¡y trĂªn cáº£ hai DB.
        // â ï¸ **THIáº¾U Dáº¤U `;` GIá»®A HAI Lá»†NH `DELETE`**: sau `where (1=1)` cá»§a lá»‡nh xoĂ¡ VIN lĂ  **ngay** `delete t` cá»§a
        //   lá»‡nh xoĂ¡ báº£n tin, khĂ´ng cĂ³ `;` ngÄƒn cĂ¡ch. T-SQL váº«n cháº¡y Ä‘Æ°á»£c (`DELETE` má»Ÿ cĂ¢u má»›i), nĂªn **hiá»‡n khĂ´ng**
        //   **lá»—i** â€” nhÆ°ng chá»‰ cáº§n ai Ä‘Ă³ thĂªm má»™t má»‡nh Ä‘á» vĂ o `where (1=1)` lĂ  hai cĂ¢u **dĂ­nh vĂ o nhau**.
        // â ï¸ Hai biáº¿n `dtBltDetail` vĂ  `dtROWarrantyReportServiceItems` Ä‘Æ°á»£c gĂ¡n tá»« `Tables[0]`/`Tables[1]` rá»“i
        //   **khĂ´ng dĂ¹ng á»Ÿ Ä‘Ă¢u cáº£**; guard tháº­t cháº¡y báº±ng `foreach (DataTable dtable in dsGetData.Tables)` â€” nĂ©m lá»—i
        //   náº¿u **báº¥t ká»³** báº£ng nĂ o cĂ³ dĂ²ng. Hai biáº¿n thá»«a khiáº¿n ngÆ°á»i Ä‘á»c tÆ°á»Ÿng guard phĂ¢n biá»‡t Ä‘Æ°á»£c **lĂ½ do** cháº·n,
        //   trong khi mĂ£ lá»—i tráº£ vá» **chá»‰ cĂ³ má»™t** (`Blt_Bulletin_NotDelete`): ngÆ°á»i dĂ¹ng khĂ´ng biáº¿t vÆ°á»›ng cĂ¡i gĂ¬.
        // âª Ă‚m tĂ­nh: `@BulletinID` á»Ÿ **cáº£** cĂ¢u kiá»ƒm láº«n cĂ¢u xoĂ¡ Ä‘á»u lĂ  **tham sá»‘ tháº­t** (`ExecQuery(sql, "@BulletinID", â€¦)`),
        //   khĂ´ng bake â€” khĂ¡c háº³n `Blt_Bulletin_Get_OnlyByBulletinID` (#576) vá»‘n dĂ¡n chuá»—i. CĂ¹ng file, hai kiá»ƒu.
        app.MapPost("/api/bulletins/{bulletinNo}/delete", async (string bulletinNo, AppDbContext db, ITenantContext t,
            bool? force) =>
        {
            var no = bulletinNo.Trim().ToUpperInvariant();
            var b = await db.Bulletins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BulletinNo == no);
            if (b is null) return Results.NotFound(new { bulletinNo = no });

            var vins = await db.BulletinVins.Where(x => x.OrgId == t.OrgId && x.BulletinNo == no).ToListAsync();
            // Guard NGUá»’N: chá»‰ cháº·n khi cĂ³ dĂ²ng Status='F' VĂ€ DealerCode khĂ¡c rá»—ng.
            var blockedBySourceGuard = vins.Count(v => v.Status == "F" && !string.IsNullOrWhiteSpace(v.DealerCode));
            // Sá»‘ dĂ²ng nguá»“n sáº½ XOĂ MĂ€ KHĂ”NG há»i: má»i dĂ²ng cĂ²n láº¡i.
            var vinsDeletedWithoutWarning = vins.Count - blockedBySourceGuard;

            if (blockedBySourceGuard > 0)
                return Results.BadRequest(new
                {
                    error = "Blt_Bulletin_NotDelete: ban tin da co xe da xu ly (Status=F, co dai ly).",
                    blockedBySourceGuard,
                    sourceReturnsOneErrorCodeForEveryReason = "nguon dung chung ma loi cho ca VIN lan phieu bao hanh",
                });

            // Nguá»“n KHĂ”NG kiá»ƒm phiáº¿u báº£o hĂ nh á»Ÿ MiniHTC (chÆ°a mĂ´ hĂ¬nh hoĂ¡ quan há»‡ BulletinIDâ†’RO warranty) â€” ghi ná»£.
            if (vinsDeletedWithoutWarning > 0 && force != true)
                return Results.BadRequest(new
                {
                    error = $"Ban tin dang gan {vinsDeletedWithoutWarning} xe (trang thai khac F). Nguon se xoa sach ma khong hoi â€” them force=true de dong y.",
                    vinsDeletedWithoutWarning,
                    sourceDeletesThemSilently = true,
                });

            db.BulletinVins.RemoveRange(vins);
            db.Bulletins.Remove(b);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = no, vinsDeleted = vins.Count,
                sourceFunctionNameMisspelled = "Blt_Bullentin_Delete (ma loi lai viet dung Blt_Bulletin_Delete)",
                guardNarrowerThanDelete = "guard hoi co xe DA XU LY khong; lenh xoa MOI xe cua ban tin",
                vinsDeletedWithoutWarning,
                detailTableNotDeletedInSource = "Btl_BulletinDtl (ghi o #577) khong nam trong cau xoa => chi tiet mo coi o CA Main lan WH",
                missingSemicolonBetweenDeletes = "sau where (1=1) la ngay delete t â€” T-SQL van chay, nhung them menh de vao where la hai cau dinh nhau",
                unusedGuardVariables = "dtBltDetail va dtROWarrantyReportServiceItems duoc gan roi khong dung; guard that chay bang foreach tren moi bang",
                parametersProperlyBoundHere = "@BulletinID la tham so that o ca cau kiem lan cau xoa â€” khac #576 von dan chuoi",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #576 TRA Báº¢N TIN Ká»¸ THUáº¬T THEO MĂƒ (`Blt_Bulletin_Get_OnlyByBulletinID`) â€” **TĂN HĂ€M NĂ“I Dá»I** =====
        // Nguá»“n: `BizCarSv.Bulletin.cs:4014`; WS LIVE `WSCarSv.asmx.cs:26409` gá»i tháº³ng báº£n nĂ y (khĂ´ng háº­u tá»‘).
        //
        // đŸ”´đŸ”´ **TĂN NĂ“I "ONLY BY BulletinID" NHÆ¯NG CĂ‚U Lá»†NH Báº®T BUá»˜C PHáº¢I CĂ“ VIN**:
        //     `select distinct b.BulletinID into #tbl_Btl_Bulletin`
        //     `from Btl_Bulletin b **inner join Btl_Bulletin_VIN bv on b.bulletinid = bv.BulletinId**`
        //     `WHERE (1=1) and b.BulletinID = '@strBulletinID'`
        //   â‡’ Báº£n tin **chÆ°a gáº¯n VIN nĂ o** thĂ¬ tra **Ä‘Ăºng mĂ£** váº«n ra **rá»—ng**. TĂªn hĂ m há»©a "chá»‰ theo mĂ£ báº£n tin",
        //     thá»±c táº¿ lĂ  *"theo mĂ£ **vĂ ** pháº£i Ä‘Ă£ cĂ³ Ă­t nháº¥t má»™t xe"*. Báº£n tin vá»«a táº¡o, hoáº·c báº£n tin thĂ´ng bĂ¡o chung
        //     khĂ´ng gáº¯n xe cá»¥ thá»ƒ, **khĂ´ng tá»“n táº¡i** dÆ°á»›i con máº¯t cá»§a API nĂ y.
        //   đŸ“Œ Port tra **tháº³ng theo mĂ£** vĂ  tráº£ thĂªm `vinCount` + cá» `sourceRequiresAtLeastOneVin` Ä‘á»ƒ chá»— gá»i biáº¿t
        //     nguá»“n sáº½ **giáº¥u** báº£n ghi nĂ o.
        // đŸ”´ **BAKE THAM Sá»**: `b.BulletinID = '@strBulletinID'` rá»“i `StringUtils.Replace(sql, "@strBulletinID", â€¦)`.
        //   `alParamsCoupleSql` Ä‘Æ°á»£c táº¡o ra **rá»—ng** vĂ  váº«n truyá»n vĂ o `ExecQuery` â‡’ khĂ´ng pháº£i [BAKE-PARAM-MIX]
        //   (khĂ´ng trá»™n hai cÆ¡ cháº¿) mĂ  lĂ  **bake thuáº§n** â€” má»™t dáº¥u nhĂ¡y trong mĂ£ báº£n tin lĂ  **chĂ¨n SQL**.
        // đŸ”´ **`#region // Check` CHá»ˆ CĂ“ Má»˜T DĂ’NG** (trĂ­ch theo #403):
        //     `strBulletinID = TUtils.CUtils.StandardizeParam(strBulletinID);`
        //   `StandardizeParam` = `Convert.ToString(x).Trim().**ToUpper()**` â‡’ (a) **khĂ´ng** cháº·n rá»—ng â€” mĂ£ rá»—ng cho
        //     `b.BulletinID = ''` nĂªn may máº¯n ra rá»—ng chá»© khĂ´ng tráº£ háº¿t; (b) mĂ£ bá»‹ **viáº¿t hoa**, nĂªn vá»›i collation
        //     phĂ¢n biá»‡t hoaâ€“thÆ°á»ng thĂ¬ báº£n tin cĂ³ mĂ£ chá»¯ thÆ°á»ng **khĂ´ng bao giá» tra Ä‘Æ°á»£c**.
        // â ï¸ CĂ¢u SQL Ä‘i **vĂ²ng thá»«a**: gom `BulletinID` vĂ o báº£ng táº¡m rá»“i `inner join` **láº¡i chĂ­nh** `Btl_Bulletin`
        //   Ä‘á»ƒ láº¥y `bb.*` â€” káº¿t quáº£ y há»‡t viá»‡c chá»n tháº³ng, chá»‰ thĂªm má»™t láº§n quĂ©t. `select bb.*` â‡’ há»£p Ä‘á»“ng má»Ÿ.
        // â ï¸ `-- drop table #tbl_Btl_Bulletin` **bá»‹ comment** â‡’ báº£ng táº¡m khĂ´ng Ä‘Æ°á»£c dá»n (giá»‘ng #565).
        app.MapGet("/api/bulletins/by-id/{bulletinNo}", async (string bulletinNo, AppDbContext db, ITenantContext t,
            bool? requireVin) =>
        {
            var id = bulletinNo.Trim().ToUpperInvariant();   // nguá»“n: StandardizeParam = Trim + ToUpper
            if (id.Length == 0)
                return Results.BadRequest(new { error = "bulletinNo rá»—ng â€” nguá»“n khĂ´ng cháº·n, chá»‰ may mĂ  ra rá»—ng." });

            var b = await db.Bulletins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BulletinNo == id);
            if (b is null) return Results.NotFound(new { bulletinNo = id });

            var vins = await db.BulletinVins.Where(x => x.OrgId == t.OrgId && x.BulletinNo == id)
                .OrderBy(x => x.VinNo)
                .Select(x => new { x.VinNo, x.DealerCode, x.Status })
                .ToListAsync();

            // Nguá»“n INNER JOIN sang báº£ng VIN â‡’ khĂ´ng VIN thĂ¬ khĂ´ng tháº¥y. Port cho chá»n, máº·c Ä‘á»‹nh KHĂ”NG báº¯t buá»™c.
            var hiddenBySource = vins.Count == 0;
            if (requireVin == true && hiddenBySource)
                return Results.NotFound(new
                {
                    bulletinNo = id,
                    reason = "Ban tin chua gan VIN nao â€” dung khuon inner join cua nguon.",
                });

            return Results.Ok(new
            {
                b.Id, b.BulletinNo, b.BulletinNoHMC, b.Remark, b.PartCode, b.PartName,
                b.SerCode, b.SerName, b.DateExpired, b.FileNameAttachment, b.FileAttachment, b.FlagActive,
                b.CreateDate, b.UserCreate,
                b.CreatedDate, b.CreatedBy, b.LogLUDateTime, b.LogLUBy, b.CreatedAt,   // #1453 Â§12
                vinCount = vins.Count, vins,
                sourceRequiresAtLeastOneVin = "inner join Btl_Bulletin_VIN â€” ten ham noi Only By BulletinID nhung ban tin chua gan VIN thi tra RONG",
                hiddenBySource,
                parameterBakedNotParameterised = "b.BulletinID = '@strBulletinID' + StringUtils.Replace; alParamsCoupleSql tao ra RONG",
                checkRegionHasOnlyStandardizeParam = "Trim + ToUpper: khong chan rong, va ma chu thuong khong tra duoc neu collation phan biet hoa thuong",
                redundantTempTableRoundTrip = "gom BulletinID vao bang tam roi inner join lai chinh Btl_Bulletin",
                tempTableDropCommentedOut = "-- drop table #tbl_Btl_Bulletin",
            });
        }).RequireAuthorization();


        app.MapGet("/api/bulletins/{no}/details", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var row = await db.Bulletins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BulletinNo == no);
            if (row is null) return Results.NotFound(new { no });
            var details = await db.BulletinDtls.Where(d => d.OrgId == t.OrgId && d.BulletinNo == no)
                .Select(d => new { d.SerCode, d.SerName, d.PartCode, d.PartName }).ToListAsync();
            var vins = await db.BulletinVins.Where(v => v.OrgId == t.OrgId && v.BulletinNo == no)
                .Select(v => new { v.VinNo, v.DealerCode, v.Status, v.LogLUDateTime, v.LogLUBy }).ToListAsync();
            return Results.Ok(new
            {
                row.BulletinNo, row.BulletinNoHMC, row.Remark, row.CreateDate, row.UserCreate,
                row.DateExpired, row.FileNameAttachment, row.FileAttachment, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt,   // #1452 Â§12
                details, vins,
                pendingVins = vins.Count(v => v.Status == "P")
            });
        }).RequireAuthorization();


        // Äáº¡i lĂ½ cáº­p nháº­t tráº¡ng thĂ¡i xá»­ lĂ½ cá»§a Má»˜T xe trĂªn báº£n tin (FrmBulletinDealerSearch).
        app.MapPost("/api/bulletins/{no}/vins/{vin}/status", async (
            string no, string vin, BulletinVinStatusDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            vin = vin.Trim().ToUpperInvariant();
            var row = await db.BulletinVins.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.BulletinNo == no && v.VinNo == vin);
            if (row is null) return Results.NotFound(new { no, vin });
            var status = (dto.Status ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(status)) return Results.BadRequest(new { error = "ChÆ°a chá»n tráº¡ng thĂ¡i." });
            row.Status = status;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = user.Identity?.Name ?? "system";   // #424
            await db.SaveChangesAsync();
            return Results.Ok(new { row.BulletinNo, row.VinNo, row.Status, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/bulletins/{no}/toggle", async (string no, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var x = await db.Bulletins.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.BulletinNo == no);
            if (x is null) return Results.NotFound(new { no });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            // #1123 cĂ¹ng luáº­t #1122: nguá»“n `UpdateBulletin_20210224` LUĂ”N ghi LogLUDateTime/LogLUBy khi Ä‘á»•i IsActive,
            // báº¥t ká»ƒ client gá»i qua Ä‘Æ°á»ng nĂ o â€” endpoint láº­t cá» (song song vá»›i set-active) cÅ©ng pháº£i ghi.
            x.LogLUDateTime = DateTime.Now; x.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { x.BulletinNo, flagActive = x.FlagActive });
        }).RequireAuthorization();


        // ===== BĂ¡o giĂ¡ phá»¥ tĂ¹ng dá»‹ch vá»¥ (PartQuote header-detail â€” port 1:1 FrmPartQuotation/Search, TCMotor) =====
        app.MapGet("/api/partquotes", async (AppDbContext db, ITenantContext t, string? q, string? status, DateTime? fromDate, DateTime? toDate) =>
        {
            var query = db.PartQuotes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.QuoteNo.Contains(q!) || (x.CusName != null && x.CusName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status);
            // #681 PARITY FrmPartQuotationSearch: lá»c theo CreatedDate (checkbox tráº¡ng thĂ¡i SOStatus 1/3/4/5/6
            //   KHĂ”NG Ă¡p dá»¥ng â€” Mini dĂ¹ng enum Status riĂªng Draft/Sent/Approved/Cancelled, khĂ´ng khá»›p 1:1 vá»›i
            //   Status sá»‘ nguá»“n (1=Má»›iTáº¡o,2=Huá»·,3=ÄĂ£Táº¡oPhiáº¿uXuáº¥t,4=ÄĂ£Xuáº¥t,5=ÄĂ£Äiá»uChá»‰nh,6=ÄĂ£Huá»·Phiáº¿uXuáº¥t) â€” ná»£, cáº§n
            //   port láº¡i toĂ n bá»™ luá»“ng tráº¡ng thĂ¡i PartQuote má»›i khá»›p Ä‘Æ°á»£c 5 checkbox gá»‘c.
            if (fromDate is not null) query = query.Where(x => x.CreatedDate >= fromDate);
            if (toDate is not null) query = query.Where(x => x.CreatedDate <= toDate);
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.QuoteNo, x.DealerCode, x.Creator, x.CreatedBy, x.IsActive, x.CusId, x.CusName, x.Mobile, x.ReceiveName, x.PaymentMethod, x.TotalAmount, x.Status,
                createdAt = x.CreatedAt.ToString("yyyy-MM-dd"),
                x.SumAmountNoFactor,
                // #1463 Â§12: entity ghi chĂº #1083 (Ser_Inv_Quote_Create/Update Ä‘á»u ghi cĂ¡c cá»™t nĂ y) nhÆ°ng route
                //   list chÆ°a tá»«ng chiáº¿u â€” cĂ¹ng gap á»Ÿ route `/{no}/lines` (Ä‘Ă£ vĂ¡ kĂ¨m, xem dÆ°á»›i).
                 x.Remark, x.CreatedDate,  x.LogLUDateTime, x.LogLUBy,
                lines = db.PartQuoteLines.Count(l => l.OrgId == t.OrgId && l.PartQuoteId == x.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Táº¡o bĂ¡o giĂ¡ (header + dĂ²ng phá»¥ tĂ¹ng; tĂ­nh Amount=Qty*Price*(1+VAT/100) + tá»•ng).
        app.MapPost("/api/partquotes", async (PartQuoteDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ dĂ²ng phá»¥ tĂ¹ng." });
            if (lines.Any(l => l.Quantity <= 0)) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng pháº£i lá»›n hÆ¡n 0." });
            // #338 QuoteNo port 1:1 `Ser_Inv_Quote_Create` (BizCarSv.Inventory.Quote.cs:296):
            //   `myUtil_GetCmSeqCode(_dbDealer, "Ser_Inv_Quote", "QuoteNo", "", strDealerCode)` â‡’ DealerCode-yyMMdd-NNN.
            //   Báº£n cÅ© "PQ"+yyMMddHHmmss trĂ¹ng khi táº¡o cĂ¹ng giĂ¢y. DealerCode nguá»“n láº¥y tá»« phiĂªn (SystemGlobal.strDealerCode) â‡’ Báº®T BUá»˜C.
            //   Ghi thĂªm Creator / CreatedBy / IsActive="1" / LogLU nhÆ° nguá»“n (:311-324).
            //   â ï¸ Ná»¢: nguá»“n gĂ¡n Status = Flag.Active ("1") lĂºc táº¡o; MiniHTC cĂ²n dĂ¹ng "Draft"â†’Sentâ†’Approved/Cancelled tá»± Ä‘áº·t.
            var dealerPq = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealerPq == "") return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½ (xÆ°á»Ÿng) láº­p bĂ¡o giĂ¡." });
            var pqPrefix = CmSeq.Pattern("", dealerPq);
            var no = CmSeq.Next(await db.PartQuotes.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealerPq && x.QuoteNo.StartsWith(pqPrefix))
                .Select(x => x.QuoteNo).ToListAsync(), pqPrefix);
            var whoPq = user.Identity?.Name ?? "system"; var nowPq = DateTime.Now;
            var h = new PartQuote { OrgId = t.OrgId, QuoteNo = no, CusId = dto.CusId, CusName = dto.CusName, Mobile = dto.Mobile, ReceiveName = dto.ReceiveName, PaymentMethod = dto.PaymentMethod, Remark = dto.Remark, Status = "Draft",
                DealerCode = dealerPq, Creator = string.IsNullOrWhiteSpace(dto.Creator) ? whoPq : dto.Creator.Trim(), CreatedBy = whoPq, CreatedDate = nowPq, IsActive = "1", LogLUDateTime = nowPq, LogLUBy = whoPq };
            db.PartQuotes.Add(h); await db.SaveChangesAsync();
            decimal total = 0m, sumAmountNoFactor = 0m;
            foreach (var l in lines)
            {
                // Há»‡ sá»‘ giáº£m giĂ¡: nguá»“n Ä‘á»c `isnull(sst.Factor, 1)` â‡’ khĂ´ng nháº­p thĂ¬ coi nhÆ° 1 (khĂ´ng giáº£m).
                var factor = l.Factor ?? 1m;
                // CĂ´ng thá»©c nguyĂªn vÄƒn nguá»“n (Issue 813) â€” há»‡ sá»‘ nhĂ¢n vĂ o Cáº¢ pháº§n gá»‘c LáºªN pháº§n thuáº¿:
                //   Amount = Qty*Price*Factor + Qty*Price*0.01*VAT*Factor
                var amountBeforeVat = l.Quantity * l.UnitPrice * factor;
                var amount = amountBeforeVat + l.Quantity * l.UnitPrice * (l.Vat / 100m) * factor;
                total += amount;
                // đŸ”´ Cá»™t SumAmount cá»§a nguá»“n tĂ­nh KHĂ”NG cĂ³ Factor:
                //   sum(Qty*Price + Qty*Price*0.01*VAT)
                // Nguá»“n báº¥t Ä‘á»‘i xá»©ng giá»¯a dĂ²ng vĂ  tá»•ng â€” giá»¯ nguyĂªn cáº£ hai, khĂ´ng tá»± sá»­a cho khá»›p.
                sumAmountNoFactor += l.Quantity * l.UnitPrice * (1 + l.Vat / 100m);
                db.PartQuoteLines.Add(new PartQuoteLine
                {
                    OrgId = t.OrgId, PartQuoteId = h.Id,
                    PartCode = l.PartCode.Trim().ToUpperInvariant(), PartName = l.PartName, Unit = l.Unit,
                    Quantity = l.Quantity, UnitPrice = l.UnitPrice, Vat = l.Vat,
                    Factor = factor, PartPriceId = l.PartPriceId, Note = l.Note,
                    AmountBeforeVat = amountBeforeVat, Amount = amount
                });
            }
            h.TotalAmount = total;
            h.SumAmountNoFactor = sumAmountNoFactor;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.QuoteNo, lines = lines.Count, totalAmount = total, sumAmountNoFactor });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #858 MĂ€N Má»I: Sá»¬A BĂO GIĂ PHá»¤ TĂ™NG â€” `Ser_Inv_Quote_Update` (`Inventory.Quote.cs:1006`) =====
        // md5 `9bb3b107` (170 dĂ²ng, `Raise`=**0**, `SaveData`=3, `Check`=**0**), LIVE (4 vá» bá»c). **3B**: **KHá»P** mĂ¡y 150.
        // Mini cĂ³ `GET`/`POST /api/partquotes` + `/{no}/{action}` nhÆ°ng **khĂ´ng cĂ³ `PUT`** â‡’ mĂ n má»›i.
        //
        // đŸ”´đŸ”´đŸ”´ **`Status` ÄÆ¯á»¢C GHI VĂ” ÄIá»€U KIá»†N â€” KHĂ”NG Má»˜T GUARD CHUYá»‚N TRáº NG THĂI NĂ€O**
        //   `dt_Ser_Inv_Quote.Rows[0]["**Status**"] = strStatus; alEffectiveColumn.Add("Status");`
        //   ToĂ n hĂ m `Raise`=0, `this.Check*`=0 â‡’ **khĂ´ng** so tráº¡ng thĂ¡i cÅ© vá»›i tráº¡ng thĂ¡i má»›i.
        //   â‡’ Má»™t bĂ¡o giĂ¡ **Ä‘Ă£ duyá»‡t** (hoáº·c Ä‘Ă£ sinh lá»‡nh xuáº¥t kho) cĂ³ thá»ƒ bá»‹ Ä‘áº©y **ngÆ°á»£c** vá» nhĂ¡p báº±ng má»™t lá»i gá»i
        //     `Update`; vĂ  ngÆ°á»£c láº¡i, nháº£y tháº³ng tá»« nhĂ¡p sang duyá»‡t **khĂ´ng qua bÆ°á»›c nĂ o**.
        //   â‡’ Äá»‘i chiáº¿u Mini: `POST /api/partquotes/{no}/{action}` Ä‘Ă£ mĂ´ hĂ¬nh hoĂ¡ vĂ²ng Ä‘á»i
        //     `Draft â†’ Sent â†’ Approved / Cancelled` â‡’ **Mini cháº·t hÆ¡n nguá»“n**; giá»¯ nguyĂªn, vĂ  `PUT` má»›i **khĂ´ng**
        //     cho Ä‘á»•i `Status` (pháº£i Ä‘i qua `/{action}`).
        //
        // đŸ”´đŸ”´ **XOĂ Sáº CH DĂ’NG CHI TIáº¾T Rá»’I CHĂˆN Láº I** (khuĂ´n #843 `Mst_Param_Save`)
        //     `this.ProcessDeleteQuotePartItems(ref alParamsCoupleError, strQuoteID);`
        //     `this.ProcessSaveQuotePartItems(ds_QuotePartItems, strQuoteID, strPartnerUserCode);`
        //   â‡’ GĂ³i gá»­i lĂªn thiáº¿u má»™t dĂ²ng â‡’ dĂ²ng Ä‘Ă³ **biáº¿n máº¥t**. KhĂ¡c #843 á»Ÿ chá»—: sá»­a bĂ¡o giĂ¡ **vá»‘n lĂ ** thao tĂ¡c
        //     "thay cáº£ lĂ´" nĂªn ngá»¯ nghÄ©a **cháº¥p nháº­n Ä‘Æ°á»£c** â€” nhÆ°ng váº«n pháº£i nĂ³i rĂµ vĂ¬ `Update` khĂ´ng há» bĂ¡o
        //     **Ä‘Ă£ xoĂ¡ bao nhiĂªu dĂ²ng**.
        //   đŸ”´ **Thá»© tá»± Ä‘Ă¡ng ngá»**: lá»‡nh xuáº¥t kho bá»• sung Ä‘Æ°á»£c táº¡o **TRÆ¯á»C** khi chi tiáº¿t cÅ© bá»‹ xoĂ¡ â€”
        //     `ProcessCreateAdditionalStockOutOrderPartQuote(_dbDealer, strQuoteID, â€¦, dt_â€¦_Input, â€¦)` cháº¡y á»Ÿ region
        //     `// Create Additional StockOut Order`, **rá»“i má»›i** tá»›i region `// Ser_Inv_QuotePartItems:` (xoĂ¡ + lÆ°u).
        //     Helper áº¥y láº¡i `SELECT â€¦ FROM Ser_Inv_QuotePartItems WHERE QuoteID = â€¦` â€” tá»©c **Ä‘á»c dá»¯ liá»‡u CÅ¨** trong khi
        //     tham sá»‘ `dtPartItem` lĂ  dá»¯ liá»‡u **Má»I**. Hai nguá»“n sá»‘ liá»‡u trong má»™t láº§n gá»i.
        //
        // đŸ”´ **HAI CSDL CHO HAI VIá»†C TRONG CĂ™NG Má»˜T HĂ€M**: báº£n ghi bĂ¡o giĂ¡ Ä‘á»c tá»« `**_dbMain**`
        //   (`GetTableContents(_dbMain, "Ser_Inv_Quote", â€¦)`) nhÆ°ng lá»‡nh xuáº¥t kho bá»• sung cháº¡y trĂªn `**_dbDealer**`
        //   (`ProcessCreateAdditionalStockOutOrderPartQuote(_dbDealer, â€¦)`), cĂ²n `SaveData` thĂ¬ cáº£ ba.
        // đŸ”´ `Rows[0]` **tráº§n** ngay sau `GetTableContents` â€” nhĂ³m 44 site cá»§a #814.
        //
        // âª **`CreatedDate` Bá» COMMENT â€” VĂ€ ÄĂ“ LĂ€ HĂ€NH VI ÄĂNG**
        //     `//dt_Ser_Inv_Quote.Rows[0]["CreatedDate"] = Convert.ToDateTime(strCreatedDate)â€¦; alEffectiveColumn.Add("CreatedDate");`
        //   â‡’ Port **dĂ²ng ACTIVE**: hĂ m nĂ y **khĂ´ng** Ä‘Ă¨ ngĂ y táº¡o. Äá»‘i chiáº¿u #607/#612 (`SerCustomerGroupUpdate`) nÆ¡i
        //     `CreatedDate`/`CreatedBy` **bá»‹ ghi Ä‘Ă¨** báº±ng thá»i Ä‘iá»ƒm Sá»¬A â‡’ **táº§ng cĂ³ Cáº¢ HAI hĂ nh vi**, vĂ  chá»— Ä‘Ăºng lĂ 
        //     chá»— ngÆ°á»i ta Ä‘Ă£ **chá»§ Ä‘á»™ng comment Ä‘i**.
        //
        // â ï¸ **KHĂ”NG Káº¾T LUáº¬N Vá»˜I Vá»€ Sá» Lá»†NH XUáº¤T KHO**: helper `ProcessCreateAdditionalStockOutOrderPartQuote`
        //   (`Inventory.StockOut.cs:11876`) ráº½ nhĂ¡nh theo háº±ng `TConst.Ser_Inv_StockOut.{NoSOO, SOOHasSO, SOIsSO}`
        //   vĂ  cĂ³ `if (dtTempPart.Rows.Count > 0)`. TĂ´i **chÆ°a** Ä‘á»c háº¿t ba nhĂ¡nh nĂªn **khĂ´ng** kháº³ng Ä‘á»‹nh "má»—i láº§n
        //   Update láº¡i sinh thĂªm má»™t lá»‡nh xuáº¥t kho". Ghi lĂ m **Ä‘áº§u má»‘i cáº§n Ä‘á»c riĂªng**. Guard á»Ÿ Ä‘Ă¢y **náº±m trong helper**
        //   â‡’ Ä‘Ăºng há» #328: phĂ©p Ä‘áº¿m `Raise` trong thĂ¢n hĂ m **khĂ´ng** tháº¥y nĂ³.
        // đŸ“Œ Cáº·p `xxx`: `â€¦PartQuote**xxx**` (`:11742`, Ä‘á»c `_dbMain`) lĂ  báº£n **cháº¿t**; báº£n sá»‘ng `â€¦PartQuote` (`:11876`)
        //   nháº­n `TDAL.IEzDAL dbAction`. â‡’ **Láº§n thá»© HAI** gáº·p khuĂ´n "clone má»™t báº£n `xxx` chá»‰ Ä‘á»ƒ tham sá»‘ hoĂ¡ CSDL Äá»ŒC"
        //   (láº§n Ä‘áº§u: `Ser_CustomerCareStatusUpdatexxx` á»Ÿ #856). **Hai** ca â€” chÆ°a Ä‘á»§ ba Ä‘á»ƒ gá»i lĂ  khuĂ´n cá»§a táº§ng.
        // ===== đŸ”´đŸ”´đŸ”´ #859 TRáº¢ Ná»¢ #858: Äá»ŒC TRá»ŒN 5 NHĂNH Cá»¦A `ProcessCreateAdditionalStockOutOrderPartQuote` =====
        // `Inventory.StockOut.cs:11876-12022` md5 `a84995a3` (147 dĂ²ng) Â· báº£n cháº¿t `â€¦**xxx**` `:11742` md5 `1f9562b6`
        // Â· `ProcessTypeAddStockOutOrderPartQuote` md5 `f412bc5a`. **3B**: **cáº£ ba KHá»P** mĂ¡y 150.
        // **VĂ²ng tráº£ ná»£/parity â‡’ KHĂ”NG tÄƒng bá»™ Ä‘áº¿m mĂ n.**
        //
        // âœ… **TRáº¢ Lá»œI CĂ‚U Há»I TREO á» #858**: helper nĂ y **KHĂ”NG** sinh thĂªm lá»‡nh xuáº¥t kho má»—i láº§n `Update`.
        //   Cáº¥u trĂºc tháº­t (`type = this.ProcessTypeAddStockOutOrderPartQuote(_dbDealer, â€¦)`):
        //     `if (dtTempPart.Rows.Count > 0) {`
        //     `    if (type == NoSOO) { }                         â† **KHá»I Rá»–NG**`
        //     `    else {  â€¦ xoĂ¡ SOO chÆ°a cĂ³ SO (Main + WH + Dealer) â€¦`
        //     `        if (type == SOOHasSO) { xoĂ¡ sáº¡ch Ser_Inv_StockOutDetail rá»“i Táº O Láº I tá»« dtTempPart }`
        //     `        if (type == SOIsSO)   { ProcessCheckUpdateROSO(dbAction, â€¦) }`
        //     `    } }`
        //
        // đŸ”´đŸ”´đŸ”´ **HAI LOáº I `type` RÆ I VĂ€O `else` MĂ€ KHĂ”NG CĂ“ NHĂNH Xá»¬ LĂ â€” CHá»ˆ XOĂ, KHĂ”NG Táº O Láº I**
        //   Má»Ÿ háº±ng (`TConst.Ser_Inv_StockOut`, luáº­t Háº°NG â‰  GIĂ TRá»):
        //     `NoSOO = **1**` (khĂ´ng cĂ³ SOO má»›i) Â· `SOONoSO = **2**` (cĂ³ SOO **chÆ°a** táº¡o SO) Â· `SOOHasSO = **3**`
        //     Â· `SOIsSO = **4**` (SO **Ä‘Ă£ xuáº¥t**) Â· `SOOHasSORej = **5**` Â· `SOOHasSOEXC = **5**`
        //   â‡’ `type` = **2** hoáº·c **5** â‡’ vĂ o `else` â‡’ **xoĂ¡ SOO chÆ°a cĂ³ SO** trĂªn cáº£ ba CSDL, rá»“i **khĂ´ng nhĂ¡nh nĂ o**
        //     `if (type == â€¦)` khá»›p â‡’ **khĂ´ng táº¡o láº¡i gĂ¬**. ÄĂºng trÆ°á»ng há»£p `SOONoSO` â€” *"cĂ³ SOO nhÆ°ng chÆ°a táº¡o SO"* â€”
        //     tá»©c phiáº¿u xuáº¥t vá»«a láº­p xong mĂ  **chÆ°a** sinh phiáº¿u kho, thĂ¬ bá»‹ **xoĂ¡ máº¥t** khi ngÆ°á»i dĂ¹ng sá»­a bĂ¡o giĂ¡.
        //
        // đŸ”´đŸ”´đŸ”´ **HAI Háº°NG TRĂ™NG GIĂ TRá», KHĂC NGHÄ¨A** (cĂ³ á»Ÿ **cáº£ hai** cĂ¢y nguá»“n):
        //     `public const int SOOHasSO**Rej** = 5;  // CĂ³ SOO vĂ  cĂ³ SO, SO **huá»· hoáº·c bá»‹ xoĂ¡**`
        //     `public const int SOOHasSO**EXC** = 5;  // CĂ³ SOO vĂ  cĂ³ SO (á»Ÿ tráº¡ng thĂ¡i **tiáº¿n hĂ nh**)  //20121210 - Issue 933`
        //   â‡’ **Hai tĂªn, má»™t giĂ¡ trá»‹**, hai nghÄ©a **loáº¡i trá»« nhau**. Má»i `if (type == â€¦)` so vá»›i `5` **khĂ´ng thá»ƒ phĂ¢n biá»‡t**
        //     "SO Ä‘Ă£ huá»·" vá»›i "SO Ä‘ang tiáº¿n hĂ nh" â‡’ hai tĂ¬nh huá»‘ng nghiá»‡p vá»¥ ngÆ°á»£c nhau bá»‹ gá»™p lĂ m má»™t.
        //   đŸ“Œ CĂ¹ng lá»›p háº±ng áº¥y cĂ²n cĂ³ `Reject = **"5"**` (**chuá»—i**, tráº¡ng thĂ¡i phiáº¿u) â€” cĂ¹ng sá»‘ 5, **khĂ¡c kiá»ƒu**,
        //     **khĂ¡c nghÄ©a**. Ba thá»© khĂ¡c nhau mang sá»‘ 5 trong má»™t lá»›p.
        //
        // đŸ”´ **TĂN HĂ€M NĂ“I `Create`, NHĂNH Máº¶C Äá»NH Láº I LĂ€ KHá»I Rá»–NG**: `ProcessCreateâ€¦StockOutOrderâ€¦` vá»›i
        //   `if (type == NoSOO) { }` â‡’ á»Ÿ Ä‘Ăºng trÆ°á»ng há»£p *"chÆ°a cĂ³ SOO"* â€” trÆ°á»ng há»£p **duy nháº¥t** tháº­t sá»± cáº§n **táº¡o má»›i** â€”
        //   hĂ m **khĂ´ng lĂ m gĂ¬ cáº£**. â‡’ ÄĂ¢y lĂ  dáº¡ng (d) cá»§a #728 xuáº¥t hiá»‡n á»Ÿ **nhĂ¡nh `if`** chá»© khĂ´ng pháº£i á»Ÿ `#region`.
        //
        // đŸ”´đŸ”´ **`dbAction` Láº I CHá»ˆ ÄIá»€U KHIá»‚N Má»˜T PHáº¦N** (ca thá»© HAI sau #856):
        //   nháº­n `TDAL.IEzDAL dbAction`; dĂ¹ng `**dbAction**.ExecQuery(â€¦)` Ä‘á»ƒ **Ä‘á»c** danh sĂ¡ch phá»¥ tĂ¹ng vĂ 
        //   `ProcessCheckUpdateROSO(**dbAction**, â€¦)`, nhÆ°ng `ProcessTypeAddStockOutOrderPartQuote(**_dbDealer**, â€¦)`
        //   vĂ  cĂ¢u **xoĂ¡** thĂ¬ hardcode `_dbMain` / `_dbWH` / `if (!bIsWSMain) _dbDealer`.
        //   â‡’ Má»™t tham sá»‘, **ba** cĂ¡ch xá»­ lĂ½ CSDL trong cĂ¹ng má»™t hĂ m.
        // âª NhĂ¡nh `SOOHasSO` thĂªm 4 cá»™t (`StockOutOrderID`, `StockOutOrderNo`, `PlanLocationID`, `ActualLocationID`)
        //   vĂ o `dtTempPart` **trÆ°á»›c** khi gĂ¡n trong `foreach` â‡’ thá»© tá»± **Ä‘Ăºng**, vĂ  `dtTempPart` chá»‰ cĂ³ `PartID`+`Quantity`
        //   nĂªn **khĂ´ng** Ä‘á»¥ng `DuplicateNameException` nhÆ° #836. Ghi Ă¢m tĂ­nh Ä‘á»ƒ khá»i bĂ¡o nháº§m.
        // đŸ“Œ Mini: endpoint tra cá»©u báº£ng nhĂ¡nh + cáº£nh bĂ¡o hai háº±ng trĂ¹ng giĂ¡ trá»‹.
        // ===== đŸ”´đŸ”´đŸ”´ #860 MĂ€N Má»I: BĂO CĂO DOANH THU Tá»”NG Há»¢P â€” `Ser_RO_Sumary_Revenue` =====
        // `BizCarSv.Service.Report.cs:1134-1315` md5 `41102830` (182 dĂ²ng), LIVE (4 vá» bá»c). **3B**: **KHá»P** mĂ¡y 150.
        // Mini **chÆ°a cĂ³** bĂ¡o cĂ¡o nĂ y (grep `Sumary_Revenue` = 0) â‡’ mĂ n má»›i.
        //
        // đŸ”´đŸ”´đŸ”´ **`VAT/100` â€” PHĂ‰P CHIA NGUYĂN NUá»T Sáº CH THUáº¾** (luáº­t #408)
        //     phá»¥ tĂ¹ng: `sum(Price*Quantity*Factor*(1+**VAT/100**)) ROPartItems_SumTotal`
        //     dá»‹ch vá»¥ : `sum(Price*Factor*(1+**VAT/100**)) ROServiceItems_SumTotal`
        //   â‡’ Náº¿u cá»™t `VAT` lĂ  **kiá»ƒu nguyĂªn** (int/tinyint â€” ráº¥t thÆ°á»ng gáº·p vĂ¬ lÆ°u `10` nghÄ©a lĂ  10%),
        //     `VAT/100` = `10/100` = **0** trong T-SQL â‡’ `(1+0)` = **1** â‡’ **doanh thu bĂ¡o cĂ¡o KHĂ”NG cĂ³ thuáº¿**,
        //     vĂ  **khĂ´ng má»™t cáº£nh bĂ¡o nĂ o**. Chá»‰ khi `VAT` lĂ  `decimal/float` thĂ¬ cĂ´ng thá»©c má»›i Ä‘Ăºng.
        //   â‡’ ÄĂ¢y lĂ  báº«y Ä‘Ă£ thĂ nh luáº­t; ghi á»Ÿ má»©c Ä‘iá»u kiá»‡n: **phá»¥ thuá»™c kiá»ƒu cá»™t**, nhÆ°ng cáº£ hai cĂ¢u Ä‘á»u dĂ¹ng
        //     Ä‘Ăºng cĂ¡ch viáº¿t nguy hiá»ƒm áº¥y.
        //
        // đŸ”´đŸ”´ **Dá»CH Vá»¤ KHĂ”NG NHĂ‚N Sá» LÆ¯á»¢NG, PHá»¤ TĂ™NG THĂŒ CĂ“**
        //     phá»¥ tĂ¹ng: `Price * **Quantity** * Factor * (1+VAT/100)`
        //     dá»‹ch vá»¥ : `Price *              Factor * (1+VAT/100)`   â† **thiáº¿u `Quantity`**
        //   â‡’ Má»™t háº¡ng má»¥c dá»‹ch vá»¥ lĂ m **nhiá»u láº§n** trĂªn cĂ¹ng phiáº¿u chá»‰ Ä‘Æ°á»£c tĂ­nh **má»™t láº§n** vĂ o doanh thu.
        //     CĂ³ thá»ƒ lĂ  **cá»‘ Ă½** (cĂ´ng tĂ­nh theo láº§n), nhÆ°ng hai cĂ´ng thá»©c náº±m cáº¡nh nhau, **cĂ¹ng má»™t khuĂ´n**, vĂ 
        //     chá»‰ khĂ¡c Ä‘Ăºng má»™t thá»«a sá»‘ â‡’ **pháº£i ghi láº¡i Ä‘á»ƒ ngÆ°á»i sau khĂ´ng sá»­a nháº§m chiá»u**.
        //
        // đŸ”´đŸ”´đŸ”´ **NGĂ€Y ÄÆ¯á»¢C NHĂNG THáº²NG VĂ€O SQL TRONG Dáº¤U NHĂY** (cĂ¹ng há» #846, `bake` thuáº§n)
        //     `and datediff(day, convert(datetime, '**@FromDate**', 20), ro.CheckInDate) >= 0`
        //     `and datediff(day, ro.CheckInDate, convert(datetime, '**@ToDate**', 20)) >= 0`
        //   vĂ  cuá»‘i hĂ m: `StringUtils.Replace(strSqlGetData, â€¦, "@FromDate", strFromDate, "@ToDate", strToDate)`
        //   â‡’ **KhĂ´ng pháº£i tham sá»‘** â€” hai má»‘c ngĂ y do client gá»­i bá»‹ `Replace` vĂ o **giá»¯a cáº·p nhĂ¡y Ä‘Æ¡n**
        //     â‡’ **bá» máº·t SQL injection**.
        //   đŸ”´ VĂ  `datediff(day, â€¦, ro.CheckInDate)` Ä‘áº·t **hĂ m lĂªn cá»™t** â‡’ **non-sargable**: SQL Server khĂ´ng dĂ¹ng
        //     Ä‘Æ°á»£c index trĂªn `CheckInDate`, pháº£i quĂ©t toĂ n báº£ng `Ser_RO`. Viáº¿t Ä‘Ăºng lĂ  `ro.CheckInDate >= @From`
        //     `and ro.CheckInDate < dateadd(day,1,@To)`.
        //
        // đŸ”´đŸ”´ **BIá»‚N Sá» Láº¤Y Tá»ª Báº¢NG KHĂCH HĂ€NG, KHĂ”NG PHáº¢I Tá»ª XE**
        //     `select â€¦ , **cus.PlateNo** , cus.CusName â€¦`  vá»›i `inner join Ser_Customer **cus** on cus.CusID = ro.CusID`
        //   trong khi báº£ng xe **cĂ³** Ä‘Æ°á»£c join: `inner join ser_car car on ro.carID = car.CarID and ro.CusID = car.CusID`
        //   `and ro.DealerCode = car.DealerCode` â€” nhÆ°ng **khĂ´ng má»™t cá»™t nĂ o cá»§a `car` Ä‘Æ°á»£c dĂ¹ng**.
        //   â‡’ Hai kháº£ nÄƒng, **cáº£ hai Ä‘á»u Ä‘Ă¡ng ghi**: â‘  `Ser_Customer` **cĂ³** cá»™t `PlateNo` â‡’ Ä‘Ă³ lĂ  biá»ƒn **cá»§a khĂ¡ch**
        //     (thÆ°á»ng lĂ  xe Ä‘Äƒng kĂ½ Ä‘áº§u tiĂªn), **khĂ´ng pháº£i** biá»ƒn cá»§a chiáº¿c xe trong phiáº¿u â‡’ khĂ¡ch nhiá»u xe sáº½ ra
        //     **sai biá»ƒn**; â‘¡ `Ser_Customer` **khĂ´ng** cĂ³ cá»™t áº¥y â‡’ cĂ¢u lá»—i `Invalid column name`.
        //   đŸ“Œ `cus.PlateNo` chá»‰ xuáº¥t hiá»‡n **2 láº§n** trong cáº£ táº§ng â‡’ khĂ´ng pháº£i cĂ¡ch viáº¿t phá»• biáº¿n.
        //   đŸ”´ `inner join ser_car` **khĂ´ng dĂ¹ng cá»™t nĂ o** â‡’ join **cĂ¢m**: ngÆ°á»i Ä‘á»c tÆ°á»Ÿng Ä‘á»ƒ láº¥y dá»¯ liá»‡u, thá»±c ra
        //     chá»‰ Ä‘á»ƒ **lá»c** â€” phiáº¿u nĂ o khĂ´ng khá»›p **bá»™ ba** `(CarID, CusID, DealerCode)` sáº½ **biáº¿n máº¥t khá»i bĂ¡o cĂ¡o**
        //     (luáº­t #410: `inner join` = máº¥t dĂ²ng khi Äá»ŒC). Xe sang tĂªn Ä‘á»•i chá»§ lĂ  máº¥t doanh thu cá»§a phiáº¿u cÅ©.
        //
        // đŸ”´ **TIá»€N Tá» Cá»¨NG Gáº®N VĂ€O MĂƒ PHIáº¾U**: `'**LS-**' + ro.RONo RONo` â‡’ mĂ£ tráº£ vá» **khĂ´ng khá»›p** mĂ£ trong DB;
        //   ngÆ°á»i dĂ¹ng copy mĂ£ tá»« bĂ¡o cĂ¡o Ä‘i tra cá»©u sáº½ **khĂ´ng tĂ¬m tháº¥y**.
        // đŸ”´ **`and ro.status = 'FNS'`** â€” literal thay vĂ¬ háº±ng (Háº°NG â‰  GIĂ TRá»); vĂ  chá»‰ phiáº¿u **Ä‘Ă£ káº¿t thĂºc** má»›i
        //   vĂ o bĂ¡o cĂ¡o, nĂªn doanh thu phiáº¿u **Ä‘ang dá»Ÿ** khĂ´ng Ä‘Æ°á»£c thá»ƒ hiá»‡n á»Ÿ Ä‘Ă¢u cáº£.
        // âª Hai `left join` vĂ o báº£ng táº¡m tá»•ng tiá»n + `IsNull(â€¦, 0)` â‡’ phiáº¿u **khĂ´ng cĂ³** dĂ²ng phá»¥ tĂ¹ng/dá»‹ch vá»¥ váº«n
        //   ra `Revenue = 0` thay vĂ¬ `NULL` â‡’ **lĂ m Ä‘Ăºng** (Ä‘á»‘i láº­p vá»›i cĂ¡c `inner join` á»Ÿ trĂªn).
        // âª Khá»‘i tĂ­nh doanh thu báº±ng **truy váº¥n con** náº±m ngay Ä‘Ă³ nhÆ°ng **Ä‘Ă£ bá»‹ comment**; báº£n ACTIVE dĂ¹ng báº£ng táº¡m
        //   `#tbl_Ser_ROPartItems_SumTotal` / `#tbl_Ser_ROServiceItems_SumTotal` â‡’ port **dĂ²ng ACTIVE**.
        // đŸ“Œ Mini: `GET /api/report/ro-revenue-summary` â€” tĂ­nh thuáº¿ báº±ng `decimal` (khĂ´ng chia nguyĂªn), **nhĂ¢n sá»‘ lÆ°á»£ng**
        //   cho cáº£ dá»‹ch vá»¥, láº¥y biá»ƒn sá»‘ **tá»« phiáº¿u** (`RepairOrder.LicensePlate`), vĂ  **khĂ´ng** cáº¯t dĂ²ng báº±ng inner join.
        // ===== đŸ”´đŸ”´ #861 MĂ€N Má»I: THá»NG KĂ PHá»¤ TĂ™NG THEO PHIáº¾U â€” `Ser_RO_Statistic_Part` =====
        // `Service.Report.cs:842-1000` md5 `3a905f13` (159 dĂ²ng), LIVE (4 vá» bá»c). **3B**: **KHá»P** mĂ¡y 150
        // (vĂ  `Ser_RO_Statistic_Service` `:491` md5 `4adab057` cÅ©ng khá»›p). Mini **chÆ°a cĂ³** â‡’ mĂ n má»›i.
        //
        // âªâªâª **ÄĂ‚Y LĂ€ HĂ€M LĂ€M ÄĂNG HAI THá»¨ MĂ€ #860 LĂ€M SAI â€” VĂ€ NĂ“ Náº°M CĂ™NG FILE**
        //   â‘  **Thuáº¿**: `â€¦ + (isnull(si.Factor,0)*isnull(si.Price,0)*isnull(si.Quantity,0)*isnull(si.VAT,0)***0.01**)`
        //      â‡’ nhĂ¢n `0.01` (**literal tháº­p phĂ¢n**) thay vĂ¬ `VAT/**100**` â‡’ **khĂ´ng dĂ­nh chia nguyĂªn** (#408).
        //      `Ser_RO_Sumary_Revenue` (#860) cĂ¡ch Ä‘Ă³ `200 dĂ²ng láº¡i viáº¿t `(1+VAT/100)` â‡’ **cĂ¹ng má»™t file, hai cĂ¡ch**,
        //      má»™t cĂ¡ch an toĂ n vĂ  má»™t cĂ¡ch nuá»‘t thuáº¿.
        //   â‘¡ **Biá»ƒn sá»‘**: `**car**.PlateNo` â€” láº¥y tá»« báº£ng **XE**, Ä‘Ăºng chiáº¿c xe trong phiáº¿u; cĂ²n #860 láº¥y `cus.PlateNo`
        //      tá»« báº£ng **khĂ¡ch**. â‡’ Khi cáº§n máº«u Ä‘Ăºng cho hai báº«y áº¥y, dĂ¹ng **hĂ m nĂ y** lĂ m má»‘c.
        //   đŸ“Œ ÄĂºng tinh tháº§n "láº§n thá»© ba thĂ¬ Ä‘i tĂ¬m hĂ m lĂ m ÄĂNG": pháº£n vĂ­ dá»¥ **khĂ´ng** á»Ÿ Ä‘Ă¢u xa mĂ  á»Ÿ **ngay cĂ¹ng file**.
        //
        // đŸ”´đŸ”´ **`with(nolock)` á» Má»ŒI Báº¢NG â€” BĂO CĂO TĂ€I CHĂNH Äá»ŒC Báº¨N**
        //   Báº£y tham chiáº¿u báº£ng trong hĂ m Ä‘á»u `with(nolock)`; **cáº£ file cĂ³ 61 chá»—**.
        //   â‡’ Äá»c báº©n (dirty read): thá»‘ng kĂª cĂ³ thá»ƒ **Ä‘áº¿m cáº£ dĂ²ng chÆ°a commit** vĂ  **bá» sĂ³t/Ä‘áº¿m trĂ¹ng** dĂ²ng Ä‘ang
        //     bá»‹ page-split. Vá»›i bĂ¡o cĂ¡o **tiá»n** thĂ¬ Ä‘Ă¢y lĂ  rá»§i ro tháº­t, khĂ´ng pháº£i chuyá»‡n phong cĂ¡ch.
        //   â‡’ Äá»‘i chiáº¿u #860 (`Ser_RO_Sumary_Revenue`) trong **cĂ¹ng file** láº¡i dĂ¹ng `--//[mylock]` â‡’ **hai bĂ¡o cĂ¡o,
        //     hai ká»· luáº­t khoĂ¡ Ä‘á»‘i láº­p**. Bá»• sung #850 (trá»™n `nolock`/`[mylock]` trong **cĂ¹ng má»™t lĂ´ lá»‡nh**).
        //
        // đŸ”´đŸ”´ **`INNER JOIN Ser_Mst_Part` â€” Máº¤T DĂ’NG TRĂN CHĂNH BĂO CĂO PHá»¤ TĂ™NG** (luáº­t #410)
        //     `INNER JOIN Ser_ROPartItems si on tsr.ROID = si.ROID`
        //     `INNER JOIN Ser_Mst_Part ss on si.PartID = ss.PartID`
        //   â‡’ DĂ²ng phá»¥ tĂ¹ng cĂ³ `PartID` **khĂ´ng cĂ²n** trong danh má»¥c (Ä‘Ă£ xoĂ¡ â€” mĂ  `Ser_MST_PartGroup_Delete` á»Ÿ #839
        //     xoĂ¡ **khĂ´ng kiá»ƒm rĂ ng buá»™c**) sáº½ **biáº¿n máº¥t khá»i thá»‘ng kĂª**. ÄĂ¢y lĂ  bĂ¡o cĂ¡o **thá»‘ng kĂª phá»¥ tĂ¹ng**,
        //     nĂªn máº¥t dĂ²ng = **sai tá»•ng**, khĂ´ng chá»‰ thiáº¿u thĂ´ng tin.
        //
        // đŸ”´ **`Quantity` ÄÆ¯á»¢C DĂ™NG Äá»‚ TĂNH TIá»€N NHÆ¯NG KHĂ”NG ÄÆ¯á»¢C TRáº¢ Vá»€**: danh sĂ¡ch cá»™t cĂ³ `si.PartID`, `si.Factor`,
        //   `si.Price`, `si.VAT`, `ss.PartCode`, `ss.VieName`, `Amount` â€” **khĂ´ng cĂ³** `si.Quantity`, dĂ¹ `Quantity`
        //   náº±m trong cĂ´ng thá»©c `Amount`. â‡’ NgÆ°á»i dĂ¹ng tháº¥y **tiá»n** mĂ  **khĂ´ng tháº¥y sá»‘ lÆ°á»£ng** â‡’ khĂ´ng tá»± kiá»ƒm Ä‘Æ°á»£c.
        // đŸ”´ **Láº·p láº¡i hai lá»—i cá»§a #860**: `'@FromDate'`/`'@ToDate'` **bake trong nhĂ¡y** qua `StringUtils.Replace`
        //   (**injection**) vĂ  `datediff(day, â€¦, ro.CheckInDate)` Ä‘áº·t **hĂ m lĂªn cá»™t** (**non-sargable**);
        //   cĂ¹ng vá»›i tiá»n tá»‘ cá»©ng `'**LS-**' + ro.RONO AS RONO`.
        // âª `JOIN Ser_Car` viáº¿t thiáº¿u chá»¯ `INNER` trong khi cĂ¡c join khĂ¡c ghi Ä‘á»§ â€” **tÆ°Æ¡ng Ä‘Æ°Æ¡ng vá» ngá»¯ nghÄ©a**,
        //   chá»‰ lĂ  khĂ´ng nháº¥t quĂ¡n; ghi Ä‘á»ƒ khá»i ai Ä‘Ă³ tÆ°á»Ÿng lĂ  `LEFT`.
        // đŸ“Œ Mini: `GET /api/report/ro-part-statistic` â€” giá»¯ cĂ¡ch tĂ­nh thuáº¿ **Ä‘Ăºng** cá»§a nguá»“n, **tráº£ thĂªm `quantity`**,
        //   vĂ  **khĂ´ng** cáº¯t dĂ²ng khi phá»¥ tĂ¹ng váº¯ng danh má»¥c (Ä‘áº¿m riĂªng sá»‘ dĂ²ng nguá»“n sáº½ bá»).
        // ===== đŸ”´đŸ”´đŸ”´ #862 MĂ€N Má»I: BĂO CĂO PHIáº¾U KHĂ”NG PHáº¢N Há»’I â€” `Ser_RO_Sumary_NotResponding` =====
        // `Service.Report.cs:1001-1133` md5 `b380db99` (133 dĂ²ng), LIVE (4 vá» bá»c). **3B**: **KHá»P** mĂ¡y 150.
        // Mini **chÆ°a cĂ³** bĂ¡o cĂ¡o nĂ y â‡’ mĂ n má»›i.
        //
        // đŸ”´đŸ”´đŸ”´ **BĂO CĂO Lá»ŒC Cá»¨NG Má»˜T TRáº NG THĂI MĂ€ CHĂNH Táº¦NG Háº°NG GHI LĂ€ "CHÆ¯A DĂ™NG"**
        //     SQL: `and ro.Status = '**NORE**'`  (literal, khĂ´ng dĂ¹ng háº±ng)
        //     Háº±ng: `TConstâ€¦.**NotResponding = "NORE";  // **ChÆ°a dĂ¹ng****`  â† chĂº thĂ­ch **nguyĂªn vÄƒn cá»§a nguá»“n**
        //   â‡’ Náº¿u chĂº thĂ­ch áº¥y Ä‘Ăºng, bĂ¡o cĂ¡o nĂ y **luĂ´n tráº£ vá» rá»—ng** â€” vĂ  khĂ´ng cĂ³ gĂ¬ trong hĂ m nĂ³i cho ngÆ°á»i dĂ¹ng biáº¿t.
        //   â‡’ Náº¿u chĂº thĂ­ch áº¥y **lá»—i thá»i** (tráº¡ng thĂ¡i nay Ä‘Ă£ dĂ¹ng) thĂ¬ chĂº thĂ­ch Ä‘ang **nĂ³i dá»‘i** ngÆ°á»i Ä‘á»c sau.
        //     Cáº£ hai kháº£ nÄƒng Ä‘á»u pháº£i ghi; **khĂ´ng** káº¿t luáº­n lĂ  "bĂ¡o cĂ¡o cháº¿t" khi chÆ°a Ä‘o dá»¯ liá»‡u tháº­t.
        //   đŸ“Œ ChĂº thĂ­ch nĂ y cĂ³ á»Ÿ **cáº£ hai** cĂ¢y nguá»“n (Ä‘áº¿m trĂªn mĂ¡y 150 = 1).
        //
        // đŸ”´đŸ”´ **CĂ™NG MĂƒ `NORE` Láº I Náº°M TRONG Má»˜T Háº°NG KHĂC â€” DÆ¯á»I NGHÄ¨A "HUá»¶"**
        //     `public const string **Cancel** = "W4P,HPA,**NORE**";  // Há»§y, Háº¹n láº¡i`
        //   â‡’ Má»™t háº±ng **chá»©a DANH SĂCH ba mĂ£ trong Má»˜T chuá»—i**, vĂ  `NORE` Ä‘Æ°á»£c xáº¿p vĂ o nhĂ³m **huá»·/háº¹n láº¡i**.
        //   â‡’ Váº­y `NORE` mang **hai vai** tuá»³ nÆ¡i Ä‘á»c: tráº¡ng thĂ¡i riĂªng "khĂ´ng pháº£n há»“i" (bĂ¡o cĂ¡o nĂ y) vĂ  má»™t pháº§n
        //     cá»§a nhĂ³m "huá»·" (`Cancel`). Ai lá»c theo `Cancel` sáº½ **gá»™p** phiáº¿u khĂ´ng-pháº£n-há»“i vĂ o sá»‘ liá»‡u huá»·.
        //   đŸ“Œ Äá»‘i chiáº¿u MiniHTC: `Program.cs:25983` Ä‘Ă£ ghi `RO.Status NOT IN ('CRE','PRT','HPA','NORE','REJ')`
        //     â€” **danh sĂ¡ch ÄEN** â‡’ á»Ÿ Ä‘Ă³ `NORE` bá»‹ **loáº¡i**. â‡’ CĂ¹ng má»™t mĂ£, ba cĂ¡ch Ä‘á»‘i xá»­ trong ba mĂ n.
        //
        // đŸ”´đŸ”´ **Láº¶P Láº I ÄĂNG KHUĂ”N SAI Cá»¦A #860 â€” BIá»‚N Sá» Tá»ª Báº¢NG KHĂCH + JOIN CĂ‚M**
        //     `select â€¦ , **cus.PlateNo** , â€¦` vá»›i `inner JOIN Ser_Customer cus on ro.CusID = cus.CusID`
        //     `inner join ser_Car car on ro.CarID = car.CarID and ro.CusID = car.CusID and ro.DealerCode = car.DealerCode`
        //   â‡’ Báº£ng xe **Ä‘Æ°á»£c join nhÆ°ng KHĂ”NG má»™t cá»™t nĂ o Ä‘Æ°á»£c dĂ¹ng** â‡’ join **cĂ¢m**, chá»‰ Ä‘á»ƒ **lá»c**;
        //     phiáº¿u khĂ´ng khá»›p **bá»™ ba** `(CarID, CusID, DealerCode)` **biáº¿n máº¥t khá»i bĂ¡o cĂ¡o** (#410).
        //   â‡’ ÄĂ¢y lĂ  **láº§n thá»© HAI** Ä‘Ăºng khuĂ´n áº¥y (#860 `Ser_RO_Sumary_Revenue`), trong khi **#861**
        //     `Ser_RO_Statistic_Part` â€” **cĂ¹ng file** â€” láº¥y `car.PlateNo` vĂ  dĂ¹ng cá»™t cá»§a `car`.
        //     â‡’ Trong **má»™t file** cĂ³ **hai** hĂ m sai vĂ  **má»™t** hĂ m Ä‘Ăºng cĂ¹ng má»™t chi tiáº¿t.
        //   đŸ”´ `inner JOIN Ser_Customer cus` á»Ÿ Ä‘Ă¢y **chá»‰ ná»‘i `CusID`**, **khĂ´ng** ná»‘i `DealerCode` â€” khĂ¡c `Ser_RO_Statistic_Part`
        //     (`on ro.CusID=cus.CusID and ro.DealerCode=cus.DealerCode`) â‡’ khĂ¡ch trĂ¹ng `CusID` giá»¯a hai Ä‘áº¡i lĂ½ sáº½ **nhĂ¢n dĂ²ng**.
        //
        // đŸ”´ **Láº·p láº¡i ba lá»—i Ä‘Ă£ ghi**: `'@FromDate'`/`'@ToDate'` **bake trong nhĂ¡y** (injection) Â· `datediff(day, â€¦, ro.CheckInDate)`
        //   Ä‘áº·t **hĂ m lĂªn cá»™t** (non-sargable) Â· tiá»n tá»‘ cá»©ng `'**LS-**' + ro.RONO AS RONO`.
        // âª DĂ¹ng `--//[mylock]` (khĂ´ng pháº£i `with(nolock)` nhÆ° #861) â‡’ **cĂ¹ng file, hai ká»· luáº­t khoĂ¡** â€” Ä‘Ă£ ghi á»Ÿ #349.
        // âª `inner JOIN` / `inner join` viáº¿t hoa-thÆ°á»ng láº«n lá»™n trong cĂ¹ng cĂ¢u â€” vĂ´ háº¡i, ghi Ä‘á»ƒ khá»i ai tÆ°á»Ÿng khĂ¡c nghÄ©a.
        // đŸ“Œ Mini: `GET /api/report/ro-not-responding` â€” lá»c theo **háº±ng** (khĂ´ng literal), **khĂ´ng** cáº¯t dĂ²ng báº±ng join cĂ¢m,
        //   ná»‘i khĂ¡ch **cĂ³** chiá»u Ä‘áº¡i lĂ½, vĂ  **bĂ¡o rĂµ** khi táº­p káº¿t quáº£ rá»—ng vĂ¬ tráº¡ng thĂ¡i chÆ°a tá»«ng Ä‘Æ°á»£c dĂ¹ng.
        // ===== đŸ”´đŸ”´đŸ”´ #863 PARITY: CHUYá»‚N TRáº NG THĂI PHIáº¾U NHáº¬P â€” `SerStockInStatusUpdateTo*` =====
        // Mini Ä‘Ă£ cĂ³ `POST /api/stockins/{stockInId}/status` â‡’ **vĂ²ng parity, KHĂ”NG tÄƒng bá»™ Ä‘áº¿m mĂ n**.
        //   `Inventory.StockIn.cs:3429 â€¦ToExecuting` md5 `ef308486` (160 dĂ²ng) Â· `:3589 â€¦ToPending` `b76f3f18` (158)
        //   Â· `:3747 â€¦ToFinished` `a1d99202` (**400**) Â· `:4147 â€¦ToFinished_New20200118` `47c64b4a` (388)
        //   Â· helper `UpdateStockInStatus` `:3349` `dce7c406`.
        //
        // đŸ”´đŸ”´ **Äá»NH TUYáº¾N TĂCH ÄĂ”I â€” Láº¦N THá»¨ BA Cá»¦A KHUĂ”N #333/#845**
        //   `HTCWSCarSv/WSCarSv.asmx.cs` + `.20210208` + `.20210412` â†’ `_biz.SerStockInStatusUpdateToFinished**_New20200118**`
        //   `TERP.WSCarSv/App_Code/WSCarSv.cs`                        â†’ `_biz.SerStockInStatusUpdateToFinished` (**báº£n thÆ°á»ng**)
        //   (cáº£ bá»‘n vá» bá»c Ä‘á»u trá» `â€¦ToFinishedAdjustment` chung).
        //   â‡’ Ba cá»¥m Ä‘Ă£ gáº·p khuĂ´n nĂ y: `Ser_Mst_Model_*` (#845) Â· `SerEngineer*` (#849) Â· **`SerStockInStatusUpdateToFinished`**
        //     (Ä‘Ă¢y) â‡’ **Ä‘á»§ ba** â‡’ Ä‘Ă¢y **lĂ ** khuĂ´n cá»§a táº§ng, khĂ´ng cĂ²n lĂ  cĂ¡ biá»‡t: **`TERP.WSCarSv` bá»‹ bá» láº¡i á»Ÿ tháº¿ há»‡ cÅ©**.
        //
        // đŸ”´đŸ”´đŸ”´ **"Äá»”I TRáº NG THĂI" THá»°C RA GHI ÄĂˆ TOĂ€N Bá»˜ PHIáº¾U**
        //   Cáº£ `â€¦ToExecuting` láº«n `â€¦ToPending` gá»i `UpdateStockIn(_dbDealer, strSupplierID, strDealerCode, strStockInID,`
        //   `strStockInNo, strStockInType, strStockInDate, strStatus, strDescription, strStaffID, strDriverName,`
        //   `strDrivingLicense, strDriverID, strTruckNo, strBillNo, strAdjustmentBy, strAdjustmentDate,`
        //   `strAdjustmentNote, strOldStockInID, **dsStockInDetail**, â€¦)` **trÆ°á»›c** khi Ä‘á»•i tráº¡ng thĂ¡i.
        //   â‡’ Má»™t lá»i gá»i mang tĂªn *"chuyá»ƒn sang Äang thá»±c hiá»‡n"* **ghi láº¡i toĂ n bá»™ `19 trÆ°á»ng + cáº£ DataSet chi tiáº¿t**
        //     báº±ng dá»¯ liá»‡u client gá»­i lĂªn. Client gá»­i thiáº¿u trÆ°á»ng nĂ o â‡’ trÆ°á»ng Ä‘Ă³ bá»‹ **ghi Ä‘Ă¨ theo giĂ¡ trá»‹ gá»­i lĂªn**
        //     (há» #852: má»i cá»™t luĂ´n náº±m trong danh sĂ¡ch ghi).
        //   â‡’ ÄĂ¢y lĂ  lĂ½ do `Raise`=0/`SaveData`=0 Ä‘o Ä‘Æ°á»£c trong thĂ¢n hai hĂ m áº¥y **khĂ´ng** nĂ³i lĂªn Ä‘iá»u gĂ¬ â€” **toĂ n bá»™**
        //     viá»‡c ghi vĂ  guard náº±m trong hai helper (`UpdateStockIn`, `UpdateStockInStatus`) â‡’ Ä‘Ăºng há» #328.
        //
        // đŸ”´đŸ”´ **Háº°NG DĂ™NG SAI Há»Œ â€” Láº¦N THá»¨ HAI SAU #842**
        //   `private ArrayList UpdateStockInStatus(â€¦, string strStatus, string **strIsRevert**, â€¦)`
        //     `â€¦ToExecuting` truyá»n `UpdateStockInStatus(â€¦, TConst.Ser_Inv_StockIn.Executing, **TConst.Flag.Inactive**, â€¦)`
        //     `â€¦ToPending`   truyá»n `UpdateStockInStatus(â€¦, TConst.Ser_Inv_StockIn.Pending,   **TConst.Flag.Active**,   â€¦)`
        //   â‡’ Tham sá»‘ tĂªn `strIsRevert` lĂ  má»™t **cá» Ä‘Ăºng/sai** (*cĂ³ pháº£i lĂ¹i tráº¡ng thĂ¡i khĂ´ng*), nhÆ°ng giĂ¡ trá»‹ truyá»n vĂ o
        //     láº¥y tá»« há» háº±ng cá»§a **cá»™t tráº¡ng thĂ¡i** `Flag.Active`/`Flag.Inactive` â€” **Ä‘Ăºng y báº«y #842**
        //     (`strFlagExistToCheck` nháº­n `Flag.Active`). Má»Ÿ háº±ng: `Active = "1"`, `Inactive = "0"`, vĂ  `Yes = Active`,
        //     `No = Inactive` â‡’ **bá»‘n tĂªn, hai giĂ¡ trá»‹**; Ä‘á»c chá»¯ kĂ½ sáº½ tÆ°á»Ÿng Ä‘ang báº­t/táº¯t má»™t tráº¡ng thĂ¡i.
        //   â‡’ **Hai ca** â‡’ chÆ°a Ä‘á»§ ba Ä‘á»ƒ gá»i lĂ  khuĂ´n táº§ng, nhÆ°ng Ä‘Ă£ Ä‘á»§ Ä‘á»ƒ **luĂ´n má»Ÿ háº±ng ra khi tháº¥y tham sá»‘ cá»**.
        //
        // đŸ”´đŸ”´ **KHĂC BIá»†T NGHIá»†P Vá»¤ THáº¬T THá»¨ SĂU GIá»®A HAI CĂ‚Y â€” CĂ“ CHá»® KĂ VĂ€ NGĂ€Y**
        //   `UpdateStockInStatus` lá»‡ch md5 (`dce7c406` laptop vs `858a171e` mĂ¡y 150); diff chuáº©n hoĂ¡ cho tháº¥y báº£n
        //   `V20.2023.Release` **thĂªm**:
        //     `//2025-01-24: dongnt: StockInDate láº¥y theo thá»i gian duyá»‡t F`
        //     `if (StringEqual(TConst.Ser_Inv_StockIn.Finished, strStatus))`
        //     `{ dt_Inv_StockIn.Rows[0]["StockInDate"] = DateTime.Now.ToString("yyyy-MM-dd"); }`
        //   vĂ  `alColumnEffective.Add("**StockInDate**");` (**vĂ´ Ä‘iá»u kiá»‡n**).
        //   â‡’ TrĂªn báº£n má»›i, **ngĂ y nháº­p kho bá»‹ ghi Ä‘Ă¨ thĂ nh ngĂ y DUYá»†T** khi phiáº¿u chuyá»ƒn sang `Finished`.
        //     Má»i bĂ¡o cĂ¡o lá»c/nhĂ³m theo `StockInDate` **Ä‘á»•i káº¿t quáº£** giá»¯a hai báº£n. ÄĂ¢y lĂ  **thay Ä‘á»•i nghiá»‡p vá»¥ cĂ³ chá»§ Ă½**
        //     (cĂ³ chĂº thĂ­ch, cĂ³ ngĂ y, cĂ³ tĂªn ngÆ°á»i) â€” khĂ´ng pháº£i lá»—i â€” nhÆ°ng **pháº£i biáº¿t báº£n nĂ o Ä‘ang cháº¡y** má»›i Ä‘á»c
        //     Ä‘Ăºng sá»‘ liá»‡u.
        //   đŸ”´ `alColumnEffective.Add("StockInDate")` náº±m **ngoĂ i** `if` â‡’ ká»ƒ cáº£ chuyá»ƒn sang tráº¡ng thĂ¡i **khĂ¡c**,
        //     cá»™t áº¥y váº«n náº±m trong danh sĂ¡ch ghi (ghi láº¡i giĂ¡ trá»‹ cÅ© â€” vĂ´ háº¡i hĂ´m nay, lĂ  mĂ¬n náº¿u ai sá»­a nhĂ¡nh).
        // â ï¸ **CĂ’N Ná»¢**: hai hĂ m `â€¦ToFinished` (thÆ°á»ng `a1d99202` vs `675b6437`; `_New20200118` `47c64b4a` vs `e26f7b17`)
        //   **cÅ©ng lá»‡ch md5 giá»¯a hai cĂ¢y** â€” **chÆ°a diff, chÆ°a káº¿t luáº­n gĂ¬ vá» chĂºng**.
        // âª Guard tháº­t náº±m trong `UpdateStockInStatus`: `CheckExistStockIn(dbAction, â€¦)` rá»“i
        //   `CheckStockInNotPendingExecuting(currentStatus)` vĂ , náº¿u Ä‘ang `Pending`, thĂªm `CheckStockInNotExecuting(â€¦)`
        //   â‡’ **cĂ³** kiá»ƒm tráº¡ng thĂ¡i hiá»‡n táº¡i trÆ°á»›c khi chuyá»ƒn â€” khĂ¡c háº³n #858 (`Ser_Inv_Quote_Update` ghi `Status` vĂ´ Ä‘iá»u kiá»‡n).
        // đŸ“Œ Mini: thĂªm endpoint tra cá»©u Ä‘á»‹nh tuyáº¿n + báº£ng chuyá»ƒn tráº¡ng thĂ¡i Ä‘á»ƒ khĂ´ng ai port nháº§m tháº¿ há»‡.
        // ===== â›”đŸ”´đŸ”´ #864 TRáº¢ Ná»¢ #863 â€” VĂ€ Sá»¬A Láº I CHĂNH #863: CĂ“ **THáº¾ Há»† THá»¨ BA** CHá»ˆ Tá»’N Táº I TRĂN MĂY 150 =====
        // **VĂ²ng tráº£ ná»£/parity â‡’ KHĂ”NG tÄƒng bá»™ Ä‘áº¿m mĂ n.**
        //
        // âœ… **Hai hĂ m `â€¦ToFinished` KHĂ”NG há» khĂ¡c nhau giá»¯a hai cĂ¢y** â€” diff chuáº©n hoĂ¡ cho **0 dĂ²ng khĂ¡c biá»‡t**
        //   (`â€¦ToFinished` thÆ°á»ng: **400 = 400** dĂ²ng, diff rá»—ng). â‡’ Hai láº§n "md5 lá»‡ch" ghi á»Ÿ #863 Ä‘á»u lĂ  **Lá»–I ÄO**:
        //   vĂ²ng láº·p Ä‘o phĂ­a laptop dĂ¹ng `B=$(sed -n â€¦)` rá»“i `echo "$B" | â€¦` trong khi phĂ­a 150 dĂ¹ng `sed -n â€¦ | â€¦`
        //   â‡’ Ä‘Ăºng cĂ¡i báº«y Ä‘Ă£ ghi á»Ÿ **#331** vĂ  pháº§n tinh chá»‰nh á»Ÿ **#845**. â›” **RĂºt láº¡i** pháº§n "cĂ²n ná»£ diff" cá»§a #863:
        //   **khĂ´ng** cĂ³ khĂ¡c biá»‡t nghiá»‡p vá»¥ á»Ÿ hai hĂ m áº¥y.
        //
        // đŸ”´đŸ”´đŸ”´ **NHÆ¯NG DIFF Láº I LĂ’I RA THá»¨ KHĂC: Má»˜T HĂ€M CHá»ˆ CĂ“ TRĂN CĂ‚Y `V20.2023.Release`**
        //   DĂ²ng lá»‡ch duy nháº¥t á»Ÿ `â€¦_New20200118` náº±m **ngay ranh giá»›i cuá»‘i hĂ m** vĂ  hoĂ¡ ra lĂ  chĂº thĂ­ch **má»Ÿ Ä‘áº§u cho
        //   má»™t thĂ nh viĂªn Má»I** mĂ  cĂ¢y laptop **khĂ´ng há» cĂ³**:
        //     `// 2023-07-21: HungLD. Äá»•i cá» khi Ä‘Ă£ nháº­p háº¿t sá»‘ lÆ°á»£ng trong Ä‘Æ¡n hĂ ng TST`
        //     `public DataSet SerStockInStatusUpdateToFinished_New**20230721**(â€¦)`  â€” **526 dĂ²ng**, md5 `ec4d0583`
        //   â‡’ Há» `SerStockInStatusUpdateToFinished` thá»±c táº¿ cĂ³ **BA** tháº¿ há»‡, khĂ´ng pháº£i hai.
        //
        // â›” **Sá»¬A Láº I Báº¢NG Äá»NH TUYáº¾N Cá»¦A #863** â€” báº£ng áº¥y chá»‰ Ä‘Ăºng cho cĂ¢y `V20` (laptop). TrĂªn cĂ¢y `V20.2023.Release`:
        //     `HTCWSCarSv/WSCarSv.asmx.cs` (**báº£n hiá»‡n hĂ nh**) â†’ `_New**20230721**`   â† tháº¿ há»‡ **má»›i nháº¥t**
        //     `HTCWSCarSv/WSCarSv.asmx.**20210208**.cs` vĂ  `.**20210412**.cs`      â†’ `_New**20200118**`
        //     `TERP.WSCarSv/App_Code/WSCarSv.cs`                                  â†’ **báº£n thÆ°á»ng**
        //   â‡’ **Ba cá»•ng vĂ o, ba tháº¿ há»‡, cĂ¹ng má»™t nghiá»‡p vá»¥ "káº¿t thĂºc phiáº¿u nháº­p".**
        //   â‡’ Káº¿t luáº­n #350 (`TERP.WSCarSv` bá»‹ bá» láº¡i) **váº«n Ä‘Ăºng, vĂ  cĂ²n náº·ng hÆ¡n**: trĂªn cĂ¢y má»›i nĂ³ tá»¥t **HAI** tháº¿ há»‡.
        //   đŸ“Œ **BĂ i há»c**: báº£ng Ä‘á»‹nh tuyáº¿n **phá»¥ thuá»™c cĂ¢y nguá»“n**. Grep `_biz.X` trĂªn **má»™t** cĂ¢y chá»‰ cho biáº¿t cĂ¢y Ä‘Ă³;
        //     muá»‘n nĂ³i "báº£n nĂ o Ä‘ang cháº¡y" thĂ¬ pháº£i grep trĂªn **cĂ¢y cá»§a mĂ¡y Ä‘ang phá»¥c vá»¥**.
        //
        // đŸ”´ **Má»¥c Ä‘Ă­ch cá»§a tháº¿ há»‡ 2023-07-21 náº±m ngay trong chĂº thĂ­ch**: *"Äá»•i cá» khi Ä‘Ă£ nháº­p háº¿t sá»‘ lÆ°á»£ng trong
        //   Ä‘Æ¡n hĂ ng TST"* â‡’ Ä‘Ă¢y lĂ  **thay Ä‘á»•i nghiá»‡p vá»¥ vá» cá» Ä‘Æ¡n hĂ ng TST**, khĂ´ng pháº£i refactor.
        //   â‡’ Client Ä‘i qua `TERP.WSCarSv` (báº£n thÆ°á»ng) **khĂ´ng** cĂ³ logic áº¥y, client Ä‘i qua `.20210208`/`.20210412`
        //     cÅ©ng **khĂ´ng** â€” chá»‰ `WSCarSv.asmx.cs` cĂ³. **ChÆ°a Ä‘á»c thĂ¢n hĂ m 526 dĂ²ng** nĂªn **chÆ°a** káº¿t luáº­n chi tiáº¿t
        //     nĂ³ Ä‘á»•i cá» nĂ o; ghi lĂ m **Ä‘áº§u má»‘i cáº§n Ä‘á»c riĂªng**.
        // đŸ“Œ Mini: endpoint tra cá»©u ba tháº¿ há»‡, thay cho báº£ng hai tháº¿ há»‡ Ä‘Ă£ ghi á»Ÿ #863.
        // ===== đŸ”´đŸ”´đŸ”´ #865 TRáº¢ Ná»¢ #864: Äá»ŒC KHá»I Má»I Cá»¦A `SerStockInStatusUpdateToFinished_New20230721` =====
        // **VĂ²ng tráº£ ná»£/parity â‡’ KHĂ”NG tÄƒng bá»™ Ä‘áº¿m mĂ n.** Diff `_New20200118` (387 dĂ²ng) â†’ `_New20230721` (526 dĂ²ng)
        // trĂªn **cĂ¹ng cĂ¢y** `V20.2023.Release`: khĂ¡c biá»‡t lĂ  **má»™t khá»‘i 138 dĂ²ng** thĂªm vĂ o cuá»‘i, Ä‘Ăºng nhÆ° chĂº thĂ­ch
        // `// 2023-07-21: HungLD. Äá»•i cá» khi Ä‘Ă£ nháº­p háº¿t sá»‘ lÆ°á»£ng trong Ä‘Æ¡n hĂ ng TST`.
        //
        // **Khá»‘i má»›i lĂ m gĂ¬** (tĂ³m táº¯t trung thá»±c):
        //   `strOrderPartNo = StandardizeParam(dt_StockInOrder.Rows[0]["OrderPartNo"]);`  â†’ náº¿u rá»—ng thĂ¬ **bá» qua**
        //   `Ser_Order_Part_CheckDB(ref â€¦, strOrderPartNo, "", "", "", out dtDB_Ser_Order_Part);`
        //   náº¿u `OrderPartType == TConst.OrderPartType.**TST**` (`= "TST"`) thĂ¬ cháº¡y má»™t lĂ´ SQL:
        //     `#tbl_QtyStockIn` = tá»•ng `Quantity` Ä‘Ă£ nháº­p theo `(OrderPartNo, PartID)` **chá»‰ láº¥y phiáº¿u `f.Status = '3'`**
        //     `#tbl_QtyOrd`     = `t.QtyAppr * ISNULL(g.ExchangeRate, 1.0)` tá»« `Ser_Order_PartDtl` â‹ˆ `TST_Mst_Exchange_Unit`
        //     `#tbl_Final`      = `QtyOrd - QtyStockIn` â†’ `QtyRemain`
        //     tráº£ **hai** báº£ng: **toĂ n bá»™** dĂ²ng, vĂ  dĂ²ng cĂ³ `QtyRemain = '0'`
        //   `if (dtCheckAll.Rows.Count == dtCheckCondition.Rows.Count)` â‡’ `update Ser_Order_Part set OrderPartStatus =`
        //     `TConst.OrderPartStatus.**Finished**` (`= "F"`) trĂªn `_dbMain` + `_dbWH` + (náº¿u khĂ´ng pháº£i WS chĂ­nh) `_dbDealer`.
        //
        // đŸ”´đŸ”´đŸ”´ **NHáº¬P THá»ªA THĂŒ ÄÆ N HĂ€NG KHĂ”NG BAO GIá»œ ÄÆ¯á»¢C ÄĂ“NG**
        //   Äiá»u kiá»‡n Ä‘Ă³ng lĂ  `and t.QtyRemain = '0'` â€” **báº±ng Ä‘Ăºng 0**. Náº¿u kho nháº­p **nhiá»u hÆ¡n** sá»‘ Ä‘áº·t
        //   (`QtyStockIn > QtyOrd`) thĂ¬ `QtyRemain` **Ă¢m** â‡’ dĂ²ng Ä‘Ă³ **khĂ´ng** vĂ o `dtCheckCondition` â‡’ hai `Count`
        //   **khĂ¡c nhau** â‡’ **khĂ´ng Ä‘á»•i cá»**. â‡’ ÄÆ¡n TST nháº­p thá»«a **treo mĂ£i á»Ÿ tráº¡ng thĂ¡i chÆ°a hoĂ n thĂ nh**.
        //   â‡’ Viáº¿t Ä‘Ăºng pháº£i lĂ  `QtyRemain **<=** 0`.
        //
        // đŸ”´đŸ”´ **PHĂ‰P TRá»ª DĂ™NG Cá»˜T THĂ” TRONG KHI NGAY BĂN Cáº NH ÄĂƒ `ISNULL`**
        //     `, ISNULL(f.QtyStockIn, 0.0) QtyStockIn`
        //     `, (t.QtyOrd - **f.QtyStockIn**) QtyRemain`   â† **khĂ´ng** dĂ¹ng báº£n Ä‘Ă£ `ISNULL`
        //   vá»›i `f` lĂ  `left join #tbl_QtyStockIn` â‡’ phá»¥ tĂ¹ng **chÆ°a nháº­p dĂ²ng nĂ o** cho `QtyRemain` = **NULL**.
        //   â ï¸ Há»‡ quáº£ **hiá»‡n táº¡i láº¡i Ä‘Ăºng Ă½**: `NULL` khĂ´ng thoáº£ `= '0'` â‡’ khĂ´ng Ä‘áº¿m â‡’ khĂ´ng Ä‘Ă³ng Ä‘Æ¡n. NhÆ°ng nĂ³ **Ä‘Ăºng
        //     má»™t cĂ¡ch tĂ¬nh cá»** â€” hai cá»™t cáº¡nh nhau, má»™t cĂ³ `ISNULL` má»™t khĂ´ng; ai "dá»n dáº¹p" cho nháº¥t quĂ¡n sáº½ **Ä‘á»•i hĂ nh vi**.
        //
        // đŸ”´đŸ”´ **`left join TST_Mst_Exchange_Unit` KHĂ”NG `group by` â‡’ NGUY CÆ  NHĂ‚N DĂ’NG**
        //     `from Ser_Order_PartDtl t left join Ser_MST_Part f on t.PartID = f.PartID`
        //     `left join TST_Mst_Exchange_Unit g on **f.PartCode = g.TSTPartCode**`
        //   Náº¿u báº£ng quy Ä‘á»•i cĂ³ **nhiá»u dĂ²ng** cho má»™t `TSTPartCode`, `#tbl_QtyOrd` **ná»Ÿ dĂ²ng** cho cĂ¹ng `PartID`
        //   â‡’ `dtCheckAll.Rows.Count` **phá»“ng lĂªn** trong khi `#tbl_QtyStockIn` Ä‘Ă£ `group by` â‡’ hai `Count` lá»‡ch
        //   â‡’ **khĂ´ng bao giá» Ä‘Ă³ng Ä‘Æ¡n**. (ChÆ°a Ä‘o Ä‘Æ°á»£c báº£ng quy Ä‘á»•i cĂ³ trĂ¹ng khoĂ¡ hay khĂ´ng â‡’ ghi lĂ  **nguy cÆ¡**.)
        //
        // đŸ”´đŸ”´ **`with(nolock)` TRĂN CHĂNH CĂ‚U `UPDATE`**
        //     `update t set t.OrderPartStatus = @strOrderPartStatus from Ser_Order_Part t **with(nolock)** where â€¦`
        //   â‡’ Äáº·t hint Ä‘á»c-báº©n lĂªn báº£ng **Ä‘ang Ä‘Æ°á»£c ghi**. Cáº£ lĂ´ SQL cá»§a khá»‘i nĂ y dĂ¹ng `with(nolock)` á»Ÿ **má»i** báº£ng,
        //     trong khi pháº§n cĂ²n láº¡i cá»§a táº§ng dĂ¹ng `--//[mylock]` â‡’ láº¡i Ä‘Ăºng bĂ i há»c **#349**, láº§n nĂ y **trong cĂ¹ng má»™t hĂ m**.
        //
        // đŸ”´ **Má»˜T CĂ‚U SQL, HAI KIá»‚U VIáº¾T Háº°NG**: `and f.Status = '**3**'` (literal) trong khi cĂ¹ng khá»‘i láº¡i dĂ¹ng
        //   `TConst.OrderPartStatus.Finished` cho cá» kia. Má»Ÿ háº±ng: `Ser_Inv_StockIn.Finished = "3"` â€” **cĂ³ sáºµn háº±ng**
        //   mĂ  khĂ´ng dĂ¹ng.
        // đŸ”´ **Gá»ŒI HĂ€M `â€¦_CheckDB` Vá»I Má»ŒI ÄIá»€U KIá»†N KIá»‚M Äá»‚ Rá»–NG**: `Ser_Order_Part_CheckDB(ref â€¦, strOrderPartNo,`
        //   `"", "", "", out dtDB_Ser_Order_Part)` â‡’ ba tham sá»‘ `strFlagExistToCheck` / `strSupplierStatusListToCheck` /
        //   `strStatusListToCheck` Ä‘á»u **rá»—ng** â‡’ helper **khĂ´ng kiá»ƒm gĂ¬**, chá»‰ cĂ²n tĂ¡c dá»¥ng **láº¥y dá»¯ liá»‡u**.
        //   â‡’ Dáº¡ng má»›i: **hĂ m hĂ¬nh dĂ¡ng guard Ä‘Æ°á»£c dĂ¹ng lĂ m getter** â€” ai Ä‘áº¿m `Check*` Ä‘á»ƒ suy ra "cĂ³ guard" sáº½ **Ä‘áº¿m nháº§m**
        //     (bá»• sung #328: guard náº±m trong helper â‡’ Ä‘áº¿m thiáº¿u; **á»Ÿ Ä‘Ă¢y** gá»i helper mĂ  **táº¯t háº¿t** guard â‡’ Ä‘áº¿m thá»«a).
        //
        // đŸ”´đŸ”´ **CHĂ THĂCH Háº°NG NĂ“I SAI â€” Äá»ŒC THáº²NG Tá»ª `Const.Main.cs`**
        //   `Ser_Inv_StockIn`: `Finished = "3"; // Káº¿t thĂºc` vĂ  `**Reject = "5"; // Káº¿t thĂºc**` â† `Reject` mĂ  chĂº thĂ­ch
        //     ghi *"Káº¿t thĂºc"*; Ä‘Ăºng ra pháº£i lĂ  *"Huá»·"*.
        //   `Ser_Inv_StockIn**Type**`: `**Nomarl** = "1"; // Má»›i táº¡o` Â· `StockInAdj = "2"; // Tiáº¿n hĂ nh` â† Ä‘Ă¢y lĂ  lá»›p
        //     **KIá»‚U phiáº¿u**, nhÆ°ng chĂº thĂ­ch **chĂ©p nguyĂªn** tá»« lá»›p **TRáº NG THĂI** á»Ÿ trĂªn â‡’ sai hoĂ n toĂ n;
        //     vĂ  tĂªn háº±ng `Nomarl` **sai chĂ­nh táº£** (`Normal`), nguyĂªn vÄƒn nguá»“n.
        // đŸ“Œ Mini: endpoint tra cá»©u khá»‘i má»›i + hai cá» liĂªn quan, Ä‘á»ƒ ai port `Finished` biáº¿t pháº£i kĂ©o theo logic TST.
        app.MapGet("/api/_meta/stockin-finished-tst-orderflag", () => Results.Ok(new
        {
            paysDebtOf864 = "#865 TRA NO #864: da doc khoi moi cua SerStockInStatusUpdateToFinished_New20230721 (diff _New20200118 387 dong -> _New20230721 526 dong tren CUNG cay V20.2023.Release) â€” khac biet la MOT KHOI 138 DONG them vao cuoi",
            whatTheNewBlockDoes = new[]
            {
                "strOrderPartNo = StandardizeParam(dt_StockInOrder.Rows[0][OrderPartNo]) â€” neu rong thi BO QUA",
                "Ser_Order_Part_CheckDB(ref ..., strOrderPartNo, rong, rong, rong, out dtDB_Ser_Order_Part)",
                "neu OrderPartType == TConst.OrderPartType.TST (= chuoi TST) thi chay mot lo SQL",
                "#tbl_QtyStockIn = tong Quantity da nhap theo (OrderPartNo, PartID), CHI lay phieu f.Status = 3",
                "#tbl_QtyOrd = t.QtyAppr * ISNULL(g.ExchangeRate, 1.0) tu Ser_Order_PartDtl join TST_Mst_Exchange_Unit",
                "#tbl_Final = QtyOrd - QtyStockIn -> QtyRemain; tra HAI bang: toan bo dong, va dong co QtyRemain = 0",
                "if (dtCheckAll.Rows.Count == dtCheckCondition.Rows.Count) => update Ser_Order_Part set OrderPartStatus = OrderPartStatus.Finished (= F) tren _dbMain + _dbWH + (neu khong phai WS chinh) _dbDealer",
            },
            overReceiptNeverClosesOrder = "#865 NHAP THUA THI DON HANG KHONG BAO GIO DUOC DONG: dieu kien dong la and t.QtyRemain = chuoi 0 â€” BANG DUNG 0. Neu kho nhap NHIEU HON so dat (QtyStockIn > QtyOrd) thi QtyRemain AM => dong do khong vao dtCheckCondition => hai Count KHAC NHAU => KHONG doi co => don TST nhap thua TREO MAI o trang thai chua hoan thanh. Viet dung phai la QtyRemain <= 0",
            subtractionUsesRawColumnNextToIsnull = "PHEP TRU DUNG COT THO TRONG KHI NGAY BEN CANH DA ISNULL: , ISNULL(f.QtyStockIn, 0.0) QtyStockIn va , (t.QtyOrd - f.QtyStockIn) QtyRemain â€” KHONG dung ban da ISNULL; f la left join #tbl_QtyStockIn nen phu tung CHUA NHAP DONG NAO cho QtyRemain = NULL. He qua HIEN TAI lai dung y (NULL khong thoa = 0 nen khong dem, khong dong don) nhung DUNG MOT CACH TINH CO â€” hai cot canh nhau, mot co ISNULL mot khong; ai don dep cho nhat quan se DOI HANH VI",
            exchangeUnitJoinMayMultiplyRows = "left join TST_Mst_Exchange_Unit g on f.PartCode = g.TSTPartCode KHONG group by => neu bang quy doi co NHIEU DONG cho mot TSTPartCode thi #tbl_QtyOrd NO DONG cho cung PartID, trong khi #tbl_QtyStockIn da group by => hai Count lech => KHONG BAO GIO dong don. Chua do duoc bang quy doi co trung khoa hay khong nen ghi la NGUY CO",
            nolockOnTheUpdateStatement = "with(nolock) TREN CHINH CAU UPDATE: update t set t.OrderPartStatus = @strOrderPartStatus from Ser_Order_Part t with(nolock) where ... => dat hint doc-ban len bang DANG DUOC GHI. Ca lo SQL cua khoi nay dung with(nolock) o MOI bang trong khi phan con lai cua tang dung --//[mylock] => lai dung bai hoc #349, lan nay TRONG CUNG MOT HAM",
            oneStatementTwoConstantStyles = "MOT CAU SQL HAI KIEU VIET HANG: and f.Status = chuoi 3 (literal) trong khi cung khoi lai dung TConst.OrderPartStatus.Finished cho co kia. Mo hang: Ser_Inv_StockIn.Finished = 3 â€” CO SAN HANG ma khong dung",
            checkDbCalledWithAllChecksDisabled = "GOI HAM ..._CheckDB VOI MOI DIEU KIEN KIEM DE RONG: Ser_Order_Part_CheckDB(ref ..., strOrderPartNo, rong, rong, rong, out dt) => ba tham so strFlagExistToCheck / strSupplierStatusListToCheck / strStatusListToCheck deu RONG => helper KHONG KIEM GI, chi con tac dung LAY DU LIEU. DANG MOI: ham hinh dang guard duoc dung lam GETTER â€” ai dem Check* de suy ra co-guard se DEM NHAM (bo sung #328: guard nam trong helper => dem THIEU; o day goi helper ma TAT HET guard => dem THUA)",
            constantCommentsLie = "CHU THICH HANG NOI SAI (doc thang tu Const.Main.cs): Ser_Inv_StockIn co Finished = 3 // Ket thuc VA Reject = 5 // Ket thuc â€” Reject ma chu thich ghi Ket thuc, dung ra phai la Huy. Ser_Inv_StockInType co Nomarl = 1 // Moi tao va StockInAdj = 2 // Tien hanh â€” day la lop KIEU PHIEU nhung chu thich CHEP NGUYEN tu lop TRANG THAI o tren nen sai hoan toan; va ten hang Nomarl SAI CHINH TA (Normal), nguyen van nguon",
            constantsOpened = new[] { "OrderPartType.TST = TST", "OrderPartType.Other = OTHER", "OrderPartStatus.Pending = P", "OrderPartStatus.Approved = A", "OrderPartStatus.Finished = F", "OrderPartStatus.Rejected = R", "Ser_Inv_StockIn.Finished = 3" },
        })).RequireAuthorization();

        app.MapGet("/api/_meta/stockin-finished-generations", () => Results.Ok(new
        {
            paysDebtOf863 = "#864 TRA NO #863: da diff chuan hoa hai ham ...ToFinished giua hai cay",
            retracts863MeasurementClaim = "RUT LAI phan con-no-diff cua #863: hai ham ...ToFinished KHONG he khac nhau giua hai cay â€” diff chuan hoa cho 0 dong khac biet (ban thuong 400 = 400 dong). Hai lan md5 lech deu la LOI DO: vong lap do phia laptop dung B=$(sed -n ...) roi echo \"$B\" | ... trong khi phia 150 dung sed -n ... | ... => dung cai bay da ghi o #331 va phan tinh chinh o #845",
            thirdGenerationExistsOnlyOn150 = "NHUNG DIFF LAI LOI RA THU KHAC: dong lech duy nhat o ..._New20200118 nam NGAY RANH GIOI cuoi ham va hoa ra la chu thich MO DAU cho mot thanh vien MOI ma cay laptop KHONG he co: // 2023-07-21: HungLD. Doi co khi da nhap het so luong trong don hang TST â€” public DataSet SerStockInStatusUpdateToFinished_New20230721(...) 526 dong, md5 ec4d0583 => ho SerStockInStatusUpdateToFinished thuc te co BA the he, khong phai hai",
            routingOnV20Laptop = new[]
            {
                "HTCWSCarSv/WSCarSv.asmx.cs + .20210208 + .20210412 -> _New20200118",
                "TERP.WSCarSv/App_Code/WSCarSv.cs -> ban thuong",
            },
            routingOnV20_2023Release = new[]
            {
                "HTCWSCarSv/WSCarSv.asmx.cs (ban hien hanh) -> _New20230721  <- the he MOI NHAT",
                "HTCWSCarSv/WSCarSv.asmx.20210208.cs va .20210412.cs -> _New20200118",
                "TERP.WSCarSv/App_Code/WSCarSv.cs -> ban thuong",
            },
            correctsRoutingTableOf863 = "SUA LAI bang dinh tuyen cua #863 â€” bang ay CHI DUNG cho cay V20 (laptop). Tren cay V20.2023.Release co BA CONG VAO, BA THE HE cho cung mot nghiep vu ket thuc phieu nhap. Ket luan #350 (TERP.WSCarSv bi bo lai) VAN DUNG va con NANG HON: tren cay moi no tut HAI the he",
            routingTableDependsOnSourceTree = "BAI HOC: bang dinh tuyen PHU THUOC CAY NGUON. Grep _biz.X tren MOT cay chi cho biet cay do; muon noi ban nao dang chay thi phai grep tren CAY CUA MAY DANG PHUC VU",
            purposeOfNewestGeneration = "muc dich cua the he 2023-07-21 nam ngay trong chu thich: Doi co khi da nhap het so luong trong don hang TST => day la THAY DOI NGHIEP VU ve co don hang TST, khong phai refactor. Client di qua TERP.WSCarSv (ban thuong) KHONG co logic ay, client di qua .20210208/.20210412 cung KHONG â€” chi WSCarSv.asmx.cs co",
            notYetRead = "CHUA DOC than ham 526 dong nen CHUA ket luan chi tiet no doi co nao â€” DAU MOI CAN DOC RIENG",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/stockin-status-routing", () => Results.Ok(new
        {
            routing = new[]
            {
                "HTCWSCarSv/WSCarSv.asmx.cs + .20210208 + .20210412 -> _biz.SerStockInStatusUpdateToFinished_New20200118",
                "TERP.WSCarSv/App_Code/WSCarSv.cs -> _biz.SerStockInStatusUpdateToFinished (ban thuong)",
                "ca bon vo boc -> _biz.SerStockInStatusUpdateToFinishedAdjustment (chung)",
            },
            thirdOccurrenceMakesItAPattern = "#863: BA cum da gap khuon dinh tuyen tach doi nay â€” Ser_Mst_Model_* (#845), SerEngineer* (#849), SerStockInStatusUpdateToFinished (day) => DU BA => day LA khuon cua tang, khong con la ca biet: TERP.WSCarSv bi BO LAI o the he cu trong khi HTCWSCarSv da chuyen sang ban _New",
            statusChangeRewritesWholeRecord = "DOI TRANG THAI THUC RA GHI DE TOAN BO PHIEU: ca ...ToExecuting lan ...ToPending goi UpdateStockIn(_dbDealer, strSupplierID, strDealerCode, strStockInID, strStockInNo, strStockInType, strStockInDate, strStatus, strDescription, strStaffID, strDriverName, strDrivingLicense, strDriverID, strTruckNo, strBillNo, strAdjustmentBy, strAdjustmentDate, strAdjustmentNote, strOldStockInID, dsStockInDetail, ...) TRUOC khi doi trang thai => mot loi goi mang ten chuyen sang Dang thuc hien ghi lai toan bo `19 truong + ca DataSet chi tiet bang du lieu client gui len (ho #852)",
            whyRaiseCountIsMisleadingHere = "day la ly do Raise=0 / SaveData=0 do duoc trong than hai ham ay KHONG noi len dieu gi â€” toan bo viec ghi va guard nam trong hai helper (UpdateStockIn, UpdateStockInStatus) => dung ho #328",
            constantFromWrongFamilySecondCase = "HANG DUNG SAI HO â€” LAN THU HAI SAU #842: UpdateStockInStatus(..., string strStatus, string strIsRevert, ...) nhung ...ToExecuting truyen TConst.Flag.Inactive va ...ToPending truyen TConst.Flag.Active cho tham so strIsRevert. Tham so do la mot CO dung/sai (co phai lui trang thai khong) nhung gia tri lay tu ho hang cua COT TRANG THAI â€” dung y bay #842 (strFlagExistToCheck nhan Flag.Active). Mo hang: Active = 1, Inactive = 0, va Yes = Active, No = Inactive => BON TEN, HAI GIA TRI; doc chu ky se tuong dang bat/tat mot trang thai. HAI ca â€” chua du ba de goi la khuon tang nhung du de LUON MO HANG RA khi thay tham so co",
            sixthRealTreeDivergenceWithSignature = "KHAC BIET NGHIEP VU THAT THU SAU giua hai cay, CO CHU KY VA NGAY: UpdateStockInStatus lech md5 (dce7c406 laptop vs 858a171e may 150); diff chuan hoa cho thay ban V20.2023.Release THEM //2025-01-24: dongnt: StockInDate lay theo thoi gian duyet F roi if (StringEqual(TConst.Ser_Inv_StockIn.Finished, strStatus)) { dt_Inv_StockIn.Rows[0][StockInDate] = DateTime.Now.ToString(yyyy-MM-dd); } va alColumnEffective.Add(StockInDate) VO DIEU KIEN => tren ban moi, NGAY NHAP KHO BI GHI DE THANH NGAY DUYET khi phieu chuyen sang Finished. Moi bao cao loc/nhom theo StockInDate DOI KET QUA giua hai ban. Day la thay doi nghiep vu CO CHU Y (co chu thich, co ngay, co ten nguoi) â€” khong phai loi â€” nhung PHAI BIET BAN NAO DANG CHAY moi doc dung so lieu",
            effectiveColumnAddedOutsideIf = "alColumnEffective.Add(StockInDate) nam NGOAI if => ke ca chuyen sang trang thai KHAC, cot ay van nam trong danh sach ghi (ghi lai gia tri cu â€” vo hai hom nay, la min neu ai sua nhanh)",
            stillOwedDiff = "CON NO: hai ham ...ToFinished (thuong a1d99202 vs 675b6437; _New20200118 47c64b4a vs e26f7b17) CUNG LECH md5 giua hai cay â€” CHUA DIFF, CHUA KET LUAN gi ve chung",
            positiveStatusGuardsExist = "AM TINH: guard that nam trong UpdateStockInStatus â€” CheckExistStockIn(dbAction, ...) roi CheckStockInNotPendingExecuting(currentStatus) va, neu dang Pending, them CheckStockInNotExecuting(...) => CO kiem trang thai hien tai truoc khi chuyen, khac han #858 (Ser_Inv_Quote_Update ghi Status vo dieu kien)",
            twoMachinesVerified863 = "md5 KHOP may 150: ...ToExecuting ef308486, ...ToPending b76f3f18; UpdateStockInStatus LECH va da diff (xem tren)",
        })).RequireAuthorization();

        app.MapGet("/api/report/ro-not-responding", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            const string StatusNotResponding = "NotResponding";   // HANG, khong literal NORE
            var dl = (dealerCode ?? "").Trim();
            var rows = await db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => fromDate == null || (x.CheckInDate != null && x.CheckInDate >= fromDate))
                .Where(x => toDate == null || (x.CheckInDate != null && x.CheckInDate < toDate!.Value.AddDays(1)))
                .Where(x => x.Status == StatusNotResponding)
                .Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusName, x.CheckInDate, x.Creator, x.CusRequest })
                .ToListAsync();
            var totalInRange = await db.RepairOrders.CountAsync(x => x.OrgId == t.OrgId
                && (fromDate == null || (x.CheckInDate != null && x.CheckInDate >= fromDate))
                && (toDate == null || (x.CheckInDate != null && x.CheckInDate < toDate!.Value.AddDays(1))));
            return Results.Ok(new
            {
                fromDate, toDate, dealerCode = dl.Length > 0 ? dl : null,
                count = rows.Count, totalRepairOrdersInRange = totalInRange,
                items = rows.Select(r => new
                {
                    roNo = r.RONo, plateNo = r.LicensePlate,   // tu PHIEU, khong phai tu bang khach
                    r.CusName, r.CheckInDate, r.Creator, r.CusRequest,
                }),
                emptyBecauseStatusNeverUsed = rows.Count == 0 && totalInRange > 0,
                sourceFiltersAStatusMarkedUnused = "#862: SQL loc cung and ro.Status = (nhay)NORE(nhay) (literal, khong dung hang) trong khi hang TConst....NotResponding = NORE mang chu thich NGUYEN VAN cua nguon la Chua dung. Neu chu thich ay DUNG thi bao cao nay LUON TRA VE RONG va khong gi trong ham noi cho nguoi dung biet; neu chu thich LOI THOI (trang thai nay da dung) thi chu thich dang NOI DOI nguoi doc sau. CA HAI kha nang deu phai ghi â€” KHONG ket luan bao cao chet khi chua do du lieu that. Chu thich nay co o CA HAI cay nguon (dem tren may 150 = 1)",
                sameCodeAlsoMeansCancel = "CUNG MA NORE LAI NAM TRONG MOT HANG KHAC DUOI NGHIA HUY: public const string Cancel = W4P,HPA,NORE; // Huy, Hen lai â€” mot hang CHUA DANH SACH BA MA TRONG MOT CHUOI, va NORE duoc xep vao nhom huy/hen lai => NORE mang HAI VAI tuy noi doc; ai loc theo Cancel se GOP phieu khong-phan-hoi vao so lieu huy. Doi chieu MiniHTC Program.cs:25983 da ghi RO.Status NOT IN (CRE,PRT,HPA,NORE,REJ) â€” danh sach DEN, o do NORE bi LOAI => cung mot ma, BA cach doi xu trong ba man",
                repeatsWrongTemplateOf860 = "LAP LAI DUNG KHUON SAI CUA #860: select ..., cus.PlateNo ... voi inner JOIN Ser_Customer cus on ro.CusID = cus.CusID va inner join ser_Car car on ro.CarID = car.CarID and ro.CusID = car.CusID and ro.DealerCode = car.DealerCode â€” bang XE duoc join nhung KHONG mot cot nao duoc dung => JOIN CAM, chi de LOC; phieu khong khop BO BA (CarID, CusID, DealerCode) BIEN MAT khoi bao cao (#410). Day la LAN THU HAI dung khuon ay, trong khi #861 Ser_RO_Statistic_Part â€” CUNG FILE â€” lay car.PlateNo va dung cot cua car => trong MOT FILE co HAI ham sai va MOT ham dung cung mot chi tiet",
                customerJoinMissesDealerScope = "inner JOIN Ser_Customer cus o day CHI noi CusID, KHONG noi DealerCode â€” khac Ser_RO_Statistic_Part (on ro.CusID=cus.CusID and ro.DealerCode=cus.DealerCode) => khach trung CusID giua hai dai ly se NHAN DONG",
                repeatsThreeKnownBugs = "lap lai ba loi da ghi: (nhay)@FromDate(nhay)/(nhay)@ToDate(nhay) BAKE TRONG NHAY (injection) Â· datediff(day, ..., ro.CheckInDate) dat HAM LEN COT (non-sargable) Â· tien to cung LS- + ro.RONO AS RONO",
                positiveUsesMylock = "AM TINH: dung --//[mylock] (khong phai with(nolock) nhu #861) => cung file, hai ky luat khoa â€” da ghi o bai hoc #349",
                twoMachinesVerified862 = "md5 chuan hoa b380db99 KHOP may 150",
            });
        }).RequireAuthorization();

        // ===== đŸ”´đŸ”´đŸ”´ #867 MĂ€N Má»I: DOANH THU THEO Ká»¸ THUáº¬T VIĂN â€” `Ser_RO_ReportResult_Revenue_ByEngineer` =====
        // `Service.Report.cs:6035-6211` md5 `24422406` (177 dĂ²ng), LIVE (4 vá» bá»c). **3B**: **KHá»P** mĂ¡y 150
        // (kĂ¨m `â€¦_ByRO` `:1614` `e7b37b93` cÅ©ng khá»›p). BÆ¯á»C 2 grep **cáº£ hai** kiá»ƒu (luáº­t #357): tĂªn hĂ m ra 2 hit
        // (chá»‰ lĂ  ghi chĂº á»Ÿ #675 vá» báº£n `_WH`), Ä‘Æ°á»ng dáº«n `revenue-by-engineer` ra **0** â‡’ **mĂ n má»›i**.
        //
        // đŸ”´đŸ”´đŸ”´ **`select DISTINCT` TRĂN BĂO CĂO TIá»€N â€” NUá»T DĂ’NG TRĂ™NG Há»¢P Lá»†**
        //     `select **distinct** 'LS-'+ro.RONo RONo, car.PlateNo, cus.CusName, â€¦, sri.Price,`
        //     `       isnull(sri.Price*sri.Factor*(1+sri.VAT/100), 0) as PriceAfterVAT, â€¦, se.EngineerName, sms.SerName, 0 SumCost`
        //   â‡’ Má»™t phiáº¿u cĂ³ **hai háº¡ng má»¥c dá»‹ch vá»¥ giá»‘ng há»‡t nhau** (cĂ¹ng dá»‹ch vá»¥, cĂ¹ng giĂ¡, cĂ¹ng KTV â€” chuyá»‡n bĂ¬nh thÆ°á»ng
        //     khi lĂ m láº¡i/lĂ m hai láº§n) sáº½ bá»‹ `distinct` **gá»™p thĂ nh má»™t dĂ²ng** â‡’ **máº¥t doanh thu**, im láº·ng.
        //   â‡’ `distinct` á»Ÿ Ä‘Ă¢y rĂµ rĂ ng dĂ¹ng Ä‘á»ƒ **chá»¯a chĂ¡y viá»‡c ná»Ÿ dĂ²ng** do chuá»—i `inner join`, nhÆ°ng nĂ³ chá»¯a báº±ng cĂ¡ch
        //     **xoĂ¡ cáº£ dĂ²ng tháº­t**.
        //
        // đŸ”´đŸ”´ **Ná» DĂ’NG THEO Sá» KTV, VĂ€ TIá»€N KHĂ”NG ÄÆ¯á»¢C CHIA**
        //     `INNER JOIN Ser_ROServiceItemsEngineer srie ON srie.ItemID = sri.ItemID AND srie.SerID = sri.SerID`
        //     `                                           AND srie.ROID = sri.ROID`
        //     `INNER JOIN Ser_Engineer se ON se.EngineerID = srie.EngineerID`
        //   â‡’ Má»™t háº¡ng má»¥c do **N ká»¹ thuáº­t viĂªn** cĂ¹ng lĂ m â‡’ **N dĂ²ng**, má»—i dĂ²ng mang **NGUYĂN** `PriceAfterVAT`.
        //     `distinct` **khĂ´ng** cá»©u Ä‘Æ°á»£c vĂ¬ `se.EngineerName` khĂ¡c nhau.
        //   â‡’ Ai `sum(PriceAfterVAT)` Ä‘á»ƒ ra tá»•ng doanh thu sáº½ **cá»™ng gáº¥p N láº§n**. Muá»‘n dĂ¹ng cho nÄƒng suáº¥t KTV thĂ¬ tiá»n
        //     pháº£i **chia cho sá»‘ KTV** (hoáº·c theo tá»· lá»‡ cĂ´ng) â€” nguá»“n **khĂ´ng** lĂ m.
        //
        // đŸ”´đŸ”´đŸ”´ **`sri.VAT/100` â€” CHIA NGUYĂN, CA THá»¨ HAI TRONG CĂ™NG FILE**
        //   `(1 + sri.**VAT/100**)` â‡’ `VAT` kiá»ƒu nguyĂªn thĂ¬ `10/100 = 0` â‡’ **máº¥t thuáº¿** (#408).
        //   â‡’ Trong **má»™t file** `Service.Report.cs` nay Ä‘Ă£ cĂ³: `/100` á»Ÿ `Ser_RO_Sumary_Revenue` (#860) vĂ  á»Ÿ **Ä‘Ă¢y**;
        //     `*0.01` (Ä‘Ăºng) á»Ÿ `Ser_RO_Statistic_Part` (#861). â‡’ **Hai sai, má»™t Ä‘Ăºng, cĂ¹ng má»™t file.**
        //
        // đŸ”´đŸ”´ **Cá»˜T CHI PHĂ LĂ€ Háº°NG Sá» 0**: `, **0 SumCost**` â€” bĂ¡o cĂ¡o tĂªn *ReportResult* (káº¿t quáº£) cĂ³ cá»™t `SumCost`
        //   nhÆ°ng **luĂ´n báº±ng 0** â‡’ má»i phĂ©p "lĂ£i = doanh thu âˆ’ chi phĂ­" dá»±a trĂªn cá»™t nĂ y cho ra **lĂ£i = doanh thu**.
        //   â‡’ Cá»™t **chÆ°a Ä‘Æ°á»£c cĂ i Ä‘áº·t** nhÆ°ng váº«n xuáº¥t hiá»‡n trong káº¿t quáº£ nhÆ° thá»ƒ cĂ³ nghÄ©a.
        //
        // đŸ”´đŸ”´ **HAI BĂO CĂO DOANH THU, HAI Táº¬P TRáº NG THĂI KHĂC NHAU**
        //     Ä‘Ă¢y: `and ro.Status **in ('FNS','PAID')**`     Â·     #860 `Ser_RO_Sumary_Revenue`: `and ro.status=**'FNS'**`
        //   â‡’ CĂ¹ng gá»i lĂ  "doanh thu" nhÆ°ng **táº­p phiáº¿u khĂ¡c nhau** â‡’ hai bĂ¡o cĂ¡o **khĂ´ng bao giá» khá»›p tá»•ng**,
        //     vĂ  khĂ´ng cĂ³ gĂ¬ trong tĂªn hay tham sá»‘ nĂ³i cho ngÆ°á»i dĂ¹ng biáº¿t. Cáº£ hai Ä‘á»u dĂ¹ng **literal**, khĂ´ng dĂ¹ng háº±ng.
        //
        // âªâª **HAI THá»¨ HĂ€M NĂ€Y LĂ€M ÄĂNG** (Ä‘á»‘i láº­p vá»›i #860/#861/#862 cĂ¹ng file):
        //   â‘  **NgĂ y Ä‘Æ°á»£c THAM Sá» HOĂ**, khĂ´ng bake: `BuildClause("and", "ro.CheckInDate", strDateCheckInConditonList,`
        //      `"@p", ref alParamsCoupleSql)` vĂ  tÆ°Æ¡ng tá»± cho `ro.PaidCreatedDate`, `ro.DealerCode` â‡’ **khĂ´ng** cĂ³
        //      `'@FromDate'` trong nhĂ¡y, **khĂ´ng** `datediff` trĂªn cá»™t â‡’ **khĂ´ng injection, khĂ´ng non-sargable**.
        //   â‘¡ **Biá»ƒn sá»‘ láº¥y tá»« báº£ng XE**: `car.PlateNo`, vĂ  `inner join ser_car` á»Ÿ Ä‘Ă¢y **cĂ³ dĂ¹ng cá»™t** â‡’ khĂ´ng pháº£i join cĂ¢m.
        //   â‡’ Khi cáº§n máº«u Ä‘Ăºng cho viá»‡c **lá»c ngĂ y**, dĂ¹ng **hĂ m nĂ y**; cho **thuáº¿** vĂ  **biá»ƒn sá»‘**, dĂ¹ng #861.
        // đŸ”´ `INNER JOIN Ser_MST_Service sms` â€” join danh má»¥c â‡’ háº¡ng má»¥c cĂ³ `SerID` Ä‘Ă£ bá»‹ xoĂ¡ khá»i danh má»¥c **biáº¿n máº¥t**
        //   khá»i bĂ¡o cĂ¡o (#410), Ä‘Ăºng nhÆ° #861 vá»›i `Ser_Mst_Part`.
        // đŸ“Œ Mini: `GET /api/report/revenue-by-engineer` â€” **khĂ´ng** `distinct`, **chia** tiá»n theo sá»‘ KTV cá»§a háº¡ng má»¥c,
        //   tĂ­nh thuáº¿ báº±ng `decimal`, vĂ  tráº£ kĂ¨m sá»‘ dĂ²ng mĂ  `distinct` cá»§a nguá»“n sáº½ nuá»‘t.
        // ===== đŸ”´đŸ”´đŸ”´ #868 MĂ€N Má»I: LĂƒI/Lá»– THEO PHIáº¾U Sá»¬A CHá»®A â€” `Ser_RO_ReportResult_Revenue_ByRO` =====
        // `Service.Report.cs:1614-1922` md5 `e7b37b93` (309 dĂ²ng), LIVE (4 vá» bá»c). **3B**: **KHá»P** mĂ¡y 150.
        // BÆ¯á»C 2 (luáº­t #357): tĂªn hĂ m **0** hit tháº­t (2 hit kia lĂ  ghi chĂº cá»§a #675 vá» báº£n `_WH`), Ä‘Æ°á»ng dáº«n
        // `revenue-by-ro` / `result-revenue` = **0** â‡’ mĂ n má»›i.
        // CĂ´ng thá»©c cuá»‘i: `(SerPrice + PartOut âˆ’ **PartIn** âˆ’ **SumCost**) Profit`.
        //
        // đŸ”´đŸ”´đŸ”´ **GIĂ Vá»N = 0 KHI Äáº I LĂ KHĂ”NG DĂ™NG FIFO â€” DĂ’NG TĂNH THáº¬T Bá» COMMENT**
        //     `case when (select paramvalue from mst_param where dealercode='@DealerCode'`
        //     `          and paramcode='MCC' and paramtype='MCC') = 'FIFO'`
        //     `     then isnull(sidd.Price, 0)`
        //     `     Else **'0'** -- isnull(dbo.**GetAverageCost**('@DealerCode', sidd.PartID, isnull(spp.StockOutDateTime, spp.StockOutTime)), 0)`
        //   â‡’ NhĂ¡nh `Else` tráº£ **`'0'`**, cĂ²n lá»i gá»i `GetAverageCost` â€” thá»© **thá»±c sá»±** tĂ­nh giĂ¡ vá»‘n bĂ¬nh quĂ¢n â€”
        //     **Ä‘ang bá»‹ comment**. Port **dĂ²ng ACTIVE** â‡’ Ä‘áº¡i lĂ½ cáº¥u hĂ¬nh phÆ°Æ¡ng phĂ¡p **bĂ¬nh quĂ¢n** (khĂ´ng FIFO) cĂ³
        //     **giĂ¡ vá»‘n phá»¥ tĂ¹ng = 0** â‡’ `Profit` = **toĂ n bá»™ doanh thu**.
        //   â‡’ ÄĂ¢y lĂ  **tham sá»‘ `Mst_Param` `ParamType='MCC'`** mĂ  MiniHTC Ä‘Ă£ ghi á»Ÿ khá»‘i `#â€¦` trÆ°á»›c Ä‘Ă³
        //     (`SerMethodCostCapital.Average` / `.FIFO`) â‡’ **má»™t dĂ²ng comment quyáº¿t Ä‘á»‹nh toĂ n bá»™ con sá»‘ lĂ£i/lá»—**.
        //   đŸ”´ `Else '0'` cĂ²n lĂ  **chuá»—i** trong biá»ƒu thá»©c sá»‘ (`then isnull(sidd.Price,0)` lĂ  numeric) â‡’ `case` tráº£ kiá»ƒu
        //     há»—n há»£p, SQL Server pháº£i Ă©p kiá»ƒu.
        //
        // đŸ”´đŸ”´ **`SumCost` LĂ€ Háº°NG Sá» 0 NHÆ¯NG VáºªN Náº°M TRONG CĂ”NG THá»¨C**: `, **0 SumCost**` rá»“i `â€¦ âˆ’ SumCost` â‡’
        //   **phĂ©p trá»« vĂ´ nghÄ©a**. KhĂ¡c #867 á»Ÿ chá»—: á»Ÿ Ä‘Ă³ `SumCost` chá»‰ lĂ  cá»™t thá»«a; á»Ÿ Ä‘Ă¢y nĂ³ **tham gia cĂ´ng thá»©c lĂ£i**,
        //   nĂªn ngÆ°á»i Ä‘á»c tÆ°á»Ÿng giĂ¡ vá»‘n Ä‘Ă£ Ä‘Æ°á»£c trá»« **hai láº§n** (`PartIn` vĂ  `SumCost`) trong khi thá»±c táº¿ chá»‰ **má»™t**.
        //
        // âªâª **THUáº¾ á» ÄĂ‚Y TĂNH ÄĂNG â€” VĂ€ TRĂI Háº²N ANH EM CĂ™NG Há»Œ**
        //   Cáº£ ba chá»— Ä‘á»u dĂ¹ng `**VAT*0.01**`:
        //     `sum(Price*Factor + Price*Factor***VAT*0.01**)` (dá»‹ch vá»¥) Â·
        //     `sum(p.ROPAPrice*p.ROPAQuantity*p.Factor + p.ROPAPrice*p.ROPAQuantity***p.ROPAVAT*0.01***p.Factor)` (phá»¥ tĂ¹ng ra) Â·
        //     `sum(p.Price*p.SOQuantity + p.Price*p.SOQuantity***p.VAT*0.01**)` (phá»¥ tĂ¹ng vĂ o)
        //   â‡’ Trong **cĂ¹ng má»™t há»** `Ser_RO_ReportResult_Revenue_*`: **anh em `_ByEngineer` (#867) dĂ¹ng `VAT/100`**
        //     (**chia nguyĂªn, máº¥t thuáº¿**) cĂ²n **`_ByRO` (Ä‘Ă¢y) dĂ¹ng `*0.01`** (Ä‘Ăºng). â‡’ Hai bĂ¡o cĂ¡o cĂ¹ng há», cĂ¹ng file,
        //     **hai cĂ´ng thá»©c thuáº¿ khĂ¡c nhau** â‡’ sá»‘ liá»‡u khĂ´ng thá»ƒ Ä‘á»‘i chiáº¿u.
        //
        // đŸ”´đŸ”´ **Dá»CH Vá»¤ KHĂ”NG NHĂ‚N Sá» LÆ¯á»¢NG, PHá»¤ TĂ™NG THĂŒ CĂ“** â€” láº·p láº¡i Ä‘Ăºng báº¥t Ä‘á»‘i xá»©ng cá»§a #860:
        //   dá»‹ch vá»¥ `Price*Factor*(â€¦)` **thiáº¿u `Quantity`**; phá»¥ tĂ¹ng cĂ³ `ROPAQuantity` / `SOQuantity`.
        //
        // đŸ”´đŸ”´ **BAKE `'@DealerCode'` â€” VĂ€ CHá»ˆ Má»˜T Äáº I LĂ Má»–I Láº¦N Gá»ŒI**
        //   `and ro.DealerCode=**'@DealerCode'**` (4 chá»— trong hĂ m) cĂ¹ng `'@FromDate'`/`'@ToDate'` â‡’ **bake trong nhĂ¡y**
        //   â‡’ **injection** (há» #846/#860); vĂ  `datediff(day, â€¦, ro.PaidCreatedDate)` â‡’ **non-sargable**.
        //   â‡’ KhĂ¡c `_ByEngineer` (#867) dĂ¹ng `BuildClause("and", "ro.DealerCode", strDealerCodeList, "@p", â€¦)` â€” **danh sĂ¡ch**
        //     vĂ  **tham sá»‘ hoĂ¡**. â‡’ **Hai anh em, hai kiá»ƒu lá»c Ä‘áº¡i lĂ½**: má»™t cĂ¡i nháº­n **nhiá»u** Ä‘áº¡i lĂ½ an toĂ n,
        //     má»™t cĂ¡i nháº­n **má»™t** Ä‘áº¡i lĂ½ báº±ng cĂ¡ch nhĂºng chuá»—i.
        //
        // đŸ”´ **`and so.Status = '3'`** literal (`Ser_Inv_StockOut.Finished = "3"` cĂ³ sáºµn háº±ng) â€” láº·p láº¡i #865.
        // đŸ”´ `inner join Ser_ROPartItems ropa on spp.Roid = ropa.Roid and spp.Partid = ropa.Partid` â€” **khĂ´ng** ná»‘i
        //   `LocationID` trong khi cĂ¡c join lĂ¢n cáº­n Ä‘á»u cĂ³ â‡’ cĂ¹ng phá»¥ tĂ¹ng á»Ÿ **nhiá»u vá»‹ trĂ­** cĂ³ thá»ƒ **ná»Ÿ dĂ²ng** á»Ÿ `#tbl_partOut`.
        // âª ChĂº thĂ­ch nghiá»‡p vá»¥ cĂ³ tháº­t trong nguá»“n: `and ro.Status in ('FNS','PAID') ---- issue 980 - bĂ¡o cĂ¡o káº¿t quáº£`
        //   `kinh doanh hiá»ƒn thá»‹ nhá»¯ng bĂ¡o giĂ¡ Thanh toĂ¡n xong, Ä‘Ă£ giao xe` â‡’ táº­p tráº¡ng thĂ¡i **giá»‘ng `_ByEngineer`**,
        //   **khĂ¡c** `Ser_RO_Sumary_Revenue` (#860, chá»‰ `'FNS'`).
        // đŸ“Œ Mini: `GET /api/report/ro-profit` â€” tĂ­nh thuáº¿ `decimal`, **nhĂ¢n sá»‘ lÆ°á»£ng cho cáº£ dá»‹ch vá»¥**, vĂ  **nĂªu rĂµ**
        //   giĂ¡ vá»‘n cĂ³ Ä‘Æ°á»£c tĂ­nh hay khĂ´ng theo tham sá»‘ `MCC` (nguá»“n tráº£ 0 khi khĂ´ng pháº£i FIFO).
        // ===== đŸ”´đŸ”´đŸ”´ #869 MĂ€N Má»I: THá»NG KĂ Dá»CH Vá»¤ (báº£n Äáº I LĂ) â€” `Ser_RO_Statistic_Service` =====
        // `Service.Report.cs:491-662` md5 `4adab057` (172 dĂ²ng), LIVE. **3B**: **KHá»P** mĂ¡y 150.
        // BÆ¯á»C 2 (luáº­t #357): Mini **chá»‰ cĂ³** `/api/report/ro-service-statistic-**wh**` â‡’ báº£n **Ä‘áº¡i lĂ½** lĂ  mĂ n má»›i.
        //
        // đŸ”´đŸ”´đŸ”´ **HĂ€M SQL CHUáº¨N HOĂ TĂN TRáº NG THĂI Bá» COMMENT á» **Cáº¢ 21 CHá»–** TRONG Táº¦NG**
        //   Trong bĂ¡o cĂ¡o nĂ y: `--, dbo.**ROStatus_GetStatusNameByCode**(ro.Status) StatusName` (bá»‹ comment), thay báº±ng
        //   má»™t `case â€¦ when ro.Status in ('CRE','PRT','HRO') then N'Chá» sá»­a' â€¦ end StatusName` **viáº¿t tháº³ng**.
        //   Äáº¿m cáº£ `TERP.BizCarSv`: tĂªn hĂ m áº¥y xuáº¥t hiá»‡n **21 láº§n** â€” vĂ  **cáº£ 21 láº§n Ä‘á»u náº±m trĂªn dĂ²ng bá»‹ comment**
        //   (`--, dbo.ROStatus_GetStatusNameByCode(...)`), **0 láº§n** Ä‘Æ°á»£c gá»i tháº­t.
        //   â‡’ Táº§ng **cĂ³** má»™t hĂ m SQL chuáº©n hoĂ¡ tĂªn tráº¡ng thĂ¡i nhÆ°ng **khĂ´ng nÆ¡i nĂ o dĂ¹ng**; má»—i bĂ¡o cĂ¡o **tá»± chĂ©p**
        //     má»™t báº£ng Ă¡nh xáº¡ `case` riĂªng â‡’ **21 báº£n sao** cá»§a cĂ¹ng má»™t tri thá»©c nghiá»‡p vá»¥.
        //   â‡’ ThĂªm/Ä‘á»•i **má»™t** tráº¡ng thĂ¡i pháº£i sá»­a **21 chá»—**, vĂ  khĂ´ng cĂ³ gĂ¬ báº£o Ä‘áº£m 21 báº£n áº¥y giá»‘ng nhau.
        //   đŸ“Œ ÄĂ¢y chĂ­nh lĂ  luáº­t **#358** (dĂ²ng comment cáº¡nh dĂ²ng active) Ă¡p á»Ÿ **quy mĂ´ cáº£ táº§ng**, vĂ  nĂ³ **Ä‘o Ä‘Æ°á»£c**.
        //
        // âªâª **`case` á» ÄĂ‚Y CĂ“ `else` â€” LĂ€M ÄĂNG**: `else N'KhĂ´ng xĂ¡c Ä‘á»‹nh'` â‡’ mĂ£ láº¡ váº«n ra chá»¯, khĂ´ng ra `NULL`.
        //   â‡’ TrĂ¡i háº³n #837 (`SerCampaign_ListCustomerGet`) nÆ¡i `case` **khĂ´ng** cĂ³ `else` nĂªn mĂ£ ngoĂ i {1,2,3} ra `NULL`.
        //   â‡’ **Máº«u Ä‘Ăºng** cho viá»‡c Ă¡nh xáº¡ tráº¡ng thĂ¡i: dĂ¹ng **hĂ m nĂ y**.
        //
        // đŸ”´ **Báº¢NG ĂNH Xáº  TRáº NG THĂI Äáº¦Y Äá»¦ á» ÄĂ‚Y** (nguyĂªn vÄƒn, port dĂ²ng ACTIVE):
        //   `CRE, PRT, HRO â†’ "Chá» sá»­a"` Â· `INGA â†’ "Äang sá»­a"` Â· `RPRD â†’ "Sá»­a xong"` Â· `CEND â†’ "Kiá»ƒm tra cuá»‘i cĂ¹ng"`
        //   Â· `PAID â†’ "Thanh toĂ¡n xong"` (kĂ¨m chĂº thĂ­ch `----Issue 981`) Â· `FNS â†’ "ÄĂ£ giao xe"` Â· `REJ â†’ "Lá»‡nh há»§y"`
        //   Â· `**W4P, HPA, NORE** â†’ "Há»§y, Háº¹n láº¡i"` Â· `else â†’ "KhĂ´ng xĂ¡c Ä‘á»‹nh"`
        //   â‡’ **XĂ¡c nháº­n #862**: `NORE` á»Ÿ Ä‘Ă¢y Ä‘Æ°á»£c gá»™p vĂ o nhĂ³m **huá»·**, Ä‘Ăºng nhÆ° háº±ng `Cancel = "W4P,HPA,NORE"`.
        //     â‡’ CĂ¹ng má»™t mĂ£ `NORE` nay Ä‘Ă£ tháº¥y **ba** cĂ¡ch Ä‘á»‘i xá»­: tráº¡ng thĂ¡i riĂªng (#862 `Ser_RO_Sumary_NotResponding`),
        //     nhĂ³m huá»· (Ä‘Ă¢y + háº±ng `Cancel`), vĂ  **bá»‹ loáº¡i** khá»i danh sĂ¡ch Ä‘en (`Program.cs:25983`).
        //
        // âªâª **Báº¢N `_WH` Gáº¦N NHÆ¯ GIá»NG Há»†T â€” VĂ€ ÄĂ“ LĂ€ THĂ”NG TIN**
        //   Diff chuáº©n hoĂ¡ (bá» hoa/thÆ°á»ng) `Ser_RO_Statistic_Service` â†” `Ser_RO_Statistic_Service_WH` (`WH.cs:10820`,
        //   md5 `34549d8d`): khĂ¡c **duy nháº¥t** á»Ÿ tĂªn hĂ m/mĂ£ lá»—i, `_dbDealer` â†” `_dbWH`, **vĂ  má»™t khá»‘i**:
        //     báº£n thÆ°á»ng cĂ³ `---- Clear For Debug:` + `**drop table #tbl_Ser_RO;**`
        //     báº£n `_WH` **khĂ´ng cĂ³** khá»‘i Ä‘Ă³.
        //   â ï¸ Há»‡ quáº£: báº£ng táº¡m **khĂ´ng Ä‘Æ°á»£c dá»n tÆ°á»ng minh** á»Ÿ báº£n `_WH`. `#temp` sá»‘ng theo **phiĂªn**; ADO.NET pooling
        //     thÆ°á»ng gá»­i `sp_reset_connection` khi tráº£ káº¿t ná»‘i vá» pool nĂªn nĂ³ **Ä‘Æ°á»£c dá»n** â€” nhÆ°ng náº¿u cĂ¹ng **má»™t** káº¿t ná»‘i
        //     Ä‘ang má»Ÿ cháº¡y lĂ´ nĂ y **hai láº§n** (vĂ­ dá»¥ trong cĂ¹ng má»™t transaction) thĂ¬ láº§n thá»© hai gáº·p
        //     *"There is already an object named '#tbl_Ser_RO'"*. â‡’ Ghi lĂ  **rá»§i ro cĂ³ Ä‘iá»u kiá»‡n**, khĂ´ng pháº£i lá»—i cháº¯c cháº¯n.
        //   đŸ“Œ VĂ  Ä‘Ă¢y lĂ  **thĂ´ng tin ngÆ°á»£c** Ä‘Ă¡ng giĂ¡: `Rpt_Correct_Repair_Rate` vs `_WH` cĂ³ **ba** khĂ¡c biá»‡t nghiá»‡p vá»¥
        //     (Ä‘Ă£ ghi á»Ÿ khá»‘i `#â€¦` trÆ°á»›c), cĂ²n cáº·p nĂ y **khĂ´ng cĂ³ khĂ¡c biá»‡t nghiá»‡p vá»¥ nĂ o** â‡’ **khĂ´ng pháº£i cáº·p `_WH` nĂ o
        //     cÅ©ng lá»‡ch**; pháº£i diff tá»«ng cáº·p.
        //
        // đŸ”´ **Bá»‘n phĂ©p kiá»ƒm báº¯t buá»™c cá»§a #359** cho bĂ¡o cĂ¡o nĂ y:
        //   â‘  **Thuáº¿**: `â€¦*isnull(si.VAT,0)***0.01**` â‡’ **ÄĂNG** (khĂ´ng chia nguyĂªn).
        //   â‘¡ **Sá»‘ lÆ°á»£ng**: `isnull(si.Factor,0)*isnull(si.Price,0)` â€” **khĂ´ng nhĂ¢n `Quantity`** (giá»‘ng #860/#868 cho dá»‹ch vá»¥).
        //   â‘¢ **Lá»c ngĂ y**: `'@FromDate'`/`'@ToDate'` **bake trong nhĂ¡y** + `datediff` trĂªn cá»™t â‡’ **injection + non-sargable**.
        //   â‘£ **Lá»c Ä‘áº¡i lĂ½**: `BuildClauseConditionList("and", "ro.DealerCode", strDealerCodeList, "|")` â‡’ **danh sĂ¡ch**, á»•n.
        //   â‡’ Hai Ä‘Ăºng, hai sai â€” **khĂ´ng** giá»‘ng báº¥t ká»³ hĂ m nĂ o Ä‘Ă£ Ä‘á»c trong cĂ¹ng file, Ä‘Ăºng nhÆ° #359 dá»± bĂ¡o.
        // đŸ”´ `INNER JOIN Ser_Mst_Service ss` â‡’ dá»‹ch vá»¥ bá»‹ xoĂ¡ khá»i danh má»¥c lĂ m **máº¥t dĂ²ng** (#410), nhÆ° #861/#867.
        // đŸ”´ `'LS-'+ro.RONO AS RONO` â€” tiá»n tá»‘ cá»©ng, láº·p láº¡i #860/#861/#862.
        // đŸ“Œ Mini: `GET /api/report/ro-service-statistic` (báº£n Ä‘áº¡i lĂ½) â€” thuáº¿ `decimal`, lá»c ngĂ y **sargable**,
        //   Ă¡nh xáº¡ tráº¡ng thĂ¡i dĂ¹ng **má»™t** báº£ng dĂ¹ng chung (khĂ´ng chĂ©p), vĂ  **khĂ´ng** cáº¯t dĂ²ng khi dá»‹ch vá»¥ váº¯ng danh má»¥c.
        // ===== đŸ”´đŸ”´đŸ”´ #870 MĂ€N Má»I: Tá»”NG Há»¢P Lá»†NH Sá»¬A CHá»®A (báº£n Äáº I LĂ) â€” `Ser_RO_Sumary` =====
        // `Service.Report.cs:271-490` md5 `b23eaa7d` (220 dĂ²ng), LIVE. **3B**: **KHá»P** mĂ¡y 150.
        // Mini **chá»‰ cĂ³** `/api/report/ro-summary-**wh**` â‡’ báº£n Ä‘áº¡i lĂ½ lĂ  mĂ n má»›i (luáº­t #357).
        //
        // âªâªâª **Lá»ŒC NGĂ€Y á» ÄĂ‚Y LĂ€ SARGABLE â€” HĂ€M DUY NHáº¤T LĂ€M ÄĂNG CHUYá»†N NĂ€Y TRONG FILE**
        //     `AND ro.CheckInDate >= '@FromDate'`
        //     `AND ro.CheckInDate <= '@ToDate'`
        //   â‡’ **KhĂ´ng** `datediff(day, â€¦, ro.CheckInDate)` â‡’ SQL Server **dĂ¹ng Ä‘Æ°á»£c index** trĂªn `CheckInDate`.
        //     TrĂ¡i háº³n #860/#861/#862/#868/#869 â€” táº¥t cáº£ Ä‘á»u bá»c cá»™t trong `datediff`.
        //
        // đŸ”´đŸ”´đŸ”´ **NHÆ¯NG `<= '@ToDate'` TRĂN Cá»˜T DATETIME â‡’ Máº¤T NGĂ€Y CUá»I** (luáº­t #415)
        //   `CheckInDate` lĂ  `datetime`; `'@ToDate'` Ä‘Æ°á»£c bake dáº¡ng `yyyy-MM-dd` â‡’ so sĂ¡nh thĂ nh `<= 2026-09-11 00:00:00`
        //   â‡’ **má»i phiáº¿u tiáº¿p nháº­n trong ngĂ y cuá»‘i** (báº¥t ká»³ giá» nĂ o sau ná»­a Ä‘Ăªm) **bá»‹ loáº¡i khá»i bĂ¡o cĂ¡o**.
        //   â‡’ Viáº¿t Ä‘Ăºng lĂ  `< dateadd(day, 1, @ToDate)`. â‡’ HĂ m nĂ y **Ä‘Ăºng vá» index nhÆ°ng sai vá» biĂªn** â€”
        //     cĂ²n cĂ¡c hĂ m `datediff` kia thĂ¬ **sai vá» index nhÆ°ng Ä‘Ăºng vá» biĂªn** (vĂ¬ `datediff(day,â€¦)` cáº¯t pháº§n giá»).
        //     **KhĂ´ng hĂ m nĂ o trong file lĂ m Ä‘Ăºng cáº£ hai.**
        //   đŸ”´ VĂ  `'@FromDate'`/`'@ToDate'` váº«n **bake trong nhĂ¡y** qua `StringUtils.Replace` â‡’ **injection** (há» #846).
        //
        // đŸ”´đŸ”´đŸ”´ **`VAT/100` â€” CA THá»¨ BA TRONG FILE; Äáº¾M ÄÆ¯á»¢C Cáº¢ FILE**
        //     `sum(Price*Quantity*Factor*(1+**VAT/100**)) ROPartItems_SumTotal`
        //     `sum(Price*Factor*(1+**VAT/100**)) ROServiceItems_SumTotal`
        //   Äáº¿m toĂ n `BizCarSv.Service.Report.cs`: **`VAT/100` = 9 chá»—** Â· **`VAT*0.01` = 35 chá»—**
        //   (**giá»‘ng há»‡t** trĂªn mĂ¡y 150). â‡’ CĂ¡ch viáº¿t **Ä‘Ăºng** Ă¡p Ä‘áº£o 35:9, nhÆ°ng **9 chá»— váº«n Ă¢m tháº§m máº¥t thuáº¿**
        //     náº¿u cá»™t `VAT` lĂ  kiá»ƒu nguyĂªn. Ba hĂ m Ä‘Ă£ Ä‘á»c dĂ¹ng `/100`: #860, #867, **Ä‘Ă¢y**; ba hĂ m dĂ¹ng `*0.01`: #861, #868, #869.
        //
        // đŸ”´đŸ”´ **TĂN Cá»˜T NĂ“I Dá»I**: `, **Ro.RoNo as SoPhieuThanhToan**` â€” cá»™t *"Sá»‘ phiáº¿u thanh toĂ¡n"* thá»±c ra lĂ 
        //   **sá»‘ phiáº¿u sá»­a chá»¯a**. VĂ  ngay dĂ²ng Ä‘áº§u Ä‘Ă£ cĂ³ `'LS-'+ro.RONo RONo` â‡’ **cĂ¹ng má»™t giĂ¡ trá»‹ xuáº¥t hiá»‡n HAI Láº¦N
        //   dÆ°á»›i HAI TĂN**, má»™t báº£n cĂ³ tiá»n tá»‘ `LS-`, má»™t báº£n khĂ´ng â‡’ ngÆ°á»i dĂ¹ng Ä‘á»‘i chiáº¿u hai cá»™t sáº½ tháº¥y "khĂ¡c nhau".
        //
        // đŸ”´đŸ”´ **Báº¢NG `Ser_Car` ÄÆ¯á»¢C JOIN HAI Láº¦N Vá»I HAI Bá»˜ KHOĂ KHĂC NHAU**
        //   á»Ÿ `#tbl_ro`: `inner join ser_car car on ro.CarID=car.CarID **and ro.CusID=car.CusID and ro.DealerCode=car.DealerCode**`
        //   á»Ÿ cĂ¢u chĂ­nh: `left join Ser_Car **scar** on ro.CarID = scar.CarID`  â† **chá»‰** `CarID`
        //   â‡’ Hai láº§n join cĂ¹ng má»™t báº£ng, má»™t láº§n **bá»™ ba khoĂ¡**, má»™t láº§n **má»™t khoĂ¡**. Náº¿u `CarID` khĂ´ng duy nháº¥t
        //     xuyĂªn Ä‘áº¡i lĂ½ thĂ¬ láº§n join thá»© hai **ná»Ÿ dĂ²ng**; vĂ  cĂ¡c cá»™t `scar_*`, `smm_*`, `TradeMarkNameModel`
        //     cĂ³ thá»ƒ thuá»™c **chiáº¿c xe cá»§a Ä‘áº¡i lĂ½ khĂ¡c**.
        //
        // đŸ”´ **Ná»I CHUá»–I KHĂ”NG `isnull`**: `(tm.TradeMarkName + ' - ' + smm.ModelName) as TradeMarkNameModel`
        //   â‡’ `NULL` á»Ÿ **má»™t** váº¿ lĂ m **cáº£ chuá»—i** thĂ nh `NULL` â‡’ xe thiáº¿u nhĂ£n hiá»‡u **hoáº·c** thiáº¿u model ra **Ă´ trá»‘ng**,
        //     thay vĂ¬ hiá»‡n pháº§n cĂ²n cĂ³. Hai `left join` ngay trĂªn Ä‘Ă³ **cá»‘ tĂ¬nh** cho phĂ©p NULL, rá»“i dĂ²ng nĂ y **phĂ¡** Ă½ Ä‘Ă³.
        // đŸ”´ `left join [@strDBName_CommonCenter].[dbo].Ser_MST_Model` â‡’ danh má»¥c model Ä‘á»c tá»« **DB trung tĂ¢m** (há» #853).
        // âª `case` tráº¡ng thĂ¡i **cĂ³ `else`** vĂ  lĂ  **báº£n sao thá»© HAI** cá»§a báº£ng Ă¡nh xáº¡ Ä‘Ă£ Ä‘áº¿m á»Ÿ #869 (21 báº£n);
        //   chĂº thĂ­ch `-------issue 1040` cho biáº¿t vĂ¬ sao `ROStatus_GetStatusNameByCode` bá»‹ comment á»Ÿ chá»— nĂ y.
        // âª Hai `left join` vĂ o báº£ng táº¡m tá»•ng tiá»n + `IsNull(â€¦, 0)` â‡’ phiáº¿u khĂ´ng cĂ³ dĂ²ng váº«n ra `Revenue = 0` â€” **Ä‘Ăºng**.
        // âª Khá»‘i tĂ­nh `Revenue` báº±ng **truy váº¥n con** náº±m ngay Ä‘Ă³ nhÆ°ng **Ä‘Ă£ bá»‹ comment**; báº£n ACTIVE dĂ¹ng báº£ng táº¡m.
        // đŸ“Œ Mini: `GET /api/report/ro-summary` â€” lá»c ngĂ y **vá»«a sargable vá»«a Ä‘Ăºng biĂªn** (`< ToDate + 1 ngĂ y`),
        //   thuáº¿ `decimal`, ná»‘i chuá»—i cĂ³ phĂ²ng `null`, vĂ  **khĂ´ng** join láº¡i báº£ng xe báº±ng khoĂ¡ háº¹p hÆ¡n.
        // ===== â›”âª #871 QUĂ‰T TRáº¢ Ná»¢ #360: **ÄO** 21 Báº¢N SAO `case â€¦ StatusName` â€” CHĂNG **GIá»NG Há»†T NHAU** =====
        // **VĂ²ng quĂ©t/tráº£ ná»£ â‡’ KHĂ”NG tÄƒng bá»™ Ä‘áº¿m mĂ n.**
        //
        // â›” **RĂT Láº I Dá»° ÄOĂN Cá»¦A CHĂNH #360.** á» Ä‘Ă³ tĂ´i viáº¿t *"kháº£ nÄƒng 21 báº£n Ä‘Ă£ lá»‡ch nhau lĂ  **cao**"*.
        //   Nay **Ä‘o tháº­t**: trĂ­ch 22 dĂ²ng sau má»—i site, rĂºt chá»¯ kĂ½ `when ro.Status in (â€¦) then N'â€¦'` + nhĂ¡nh `else`,
        //   rá»“i `sort | uniq -c`:
        //     laptop `V20`            â†’ **21/21 chá»¯ kĂ½ GIá»NG Há»†T** (1 nhĂ³m duy nháº¥t)
        //     mĂ¡y 150 `V20.2023.Release` â†’ **31/31 chá»¯ kĂ½ GIá»NG Há»†T** (1 nhĂ³m duy nháº¥t)
        //   â‡’ **0 báº£n lá»‡ch.** Dá»± Ä‘oĂ¡n sai; ghi láº¡i Ä‘á»ƒ khĂ´ng ai trĂ­ch dáº«n pháº§n áº¥y cá»§a #360.
        //   đŸ“Œ BĂ i há»c tá»± soi: cĂ¢u *"kháº£ nÄƒng â€¦ lĂ  cao"* lĂ  **suy Ä‘oĂ¡n**, vĂ  luáº­t cá»§a chĂ­nh Ä‘á»£t grind nĂ y lĂ  **Ä‘áº¿m trÆ°á»›c**.
        //     Láº§n nĂ y chi phĂ­ Ä‘áº¿m chá»‰ lĂ  **má»™t vĂ²ng láº·p shell**.
        //
        // âª **NHÆ¯NG Káº¾T LUáº¬N CHĂNH Cá»¦A #869 VáºªN NGUYĂN**: hĂ m SQL `dbo.ROStatus_GetStatusNameByCode` **khĂ´ng nÆ¡i nĂ o
        //   gá»i tháº­t** â€” **0/21** trĂªn laptop vĂ  **0/31** trĂªn mĂ¡y 150; má»i site Ä‘á»u lĂ  dĂ²ng bá»‹ comment.
        //   â‡’ Ná»£ ká»¹ thuáº­t váº«n tháº­t: Ä‘á»•i **má»™t** tráº¡ng thĂ¡i = sá»­a **21** (hoáº·c **31**) chá»—. Chá»‰ lĂ  **hiá»‡n táº¡i chĂºng chÆ°a lá»‡ch**.
        //
        // đŸ”´đŸ”´ **HAI CĂ‚Y NGUá»’N KHĂC NHAU Vá»€ QUY MĂ” NHĂ‚N Báº¢N** (bá»• sung #352):
        //     laptop `V20`: **21** site / **4** file â€” `WH.cs` 7 Â· `ZTemp.cs` 6 Â· `Service01.cs` 5 Â· `Service.Report.cs` 3
        //     mĂ¡y 150      : **31** site / **6** file â€” `WH.cs` 8 Â· `ZTemp.cs` 6 Â· `Service01.cs` 6 Â· **`Service.RO.cs` 5**
        //                    Â· **`zzzzCode.cs` 3** Â· `Service.Report.cs` 3
        //   â‡’ CĂ¢y má»›i cĂ³ thĂªm **10** báº£n sao vĂ  **2 file má»›i** mang khuĂ´n nĂ y â‡’ **nhĂ¢n báº£n váº«n Ä‘ang TIáº¾P DIá»„N**,
        //     khĂ´ng pháº£i di sáº£n Ä‘Ă³ng bÄƒng.
        //
        // đŸ“‹ **CHá»® KĂ CHUáº¨N (giá»‘ng nhau á»Ÿ cáº£ 52 site cá»§a hai cĂ¢y)** â€” 8 nhĂ¡nh + `else`:
        //   `CRE, PRT, HRO â†’ Chá» sá»­a` Â· `INGA â†’ Äang sá»­a` Â· `RPRD â†’ Sá»­a xong` Â· `CEND â†’ Kiá»ƒm tra cuá»‘i cĂ¹ng`
        //   Â· `PAID â†’ Thanh toĂ¡n xong` Â· `FNS â†’ ÄĂ£ giao xe` Â· `REJ â†’ Lá»‡nh há»§y` Â· `W4P, HPA, NORE â†’ Há»§y, Háº¹n láº¡i`
        //   Â· `else â†’ KhĂ´ng xĂ¡c Ä‘á»‹nh`
        //   â‡’ MiniHTC dĂ¹ng **Ä‘Ăºng má»™t** báº£ng Ă¡nh xáº¡ nĂ y cho má»i bĂ¡o cĂ¡o (Ä‘Ă£ Ă¡p á»Ÿ #869/#870), **khĂ´ng** chĂ©p láº¡i.
        // ===== đŸ”´đŸ”´đŸ”´ #873 QUĂ‰T: SO **DANH Má»¤C HĂ€M PUBLIC** GIá»®A HAI CĂ‚Y â€” Lá»†CH **168 / 9** =====
        // **VĂ²ng quĂ©t â‡’ KHĂ”NG tÄƒng bá»™ Ä‘áº¿m mĂ n.** Xuáº¥t phĂ¡t tá»« luáº­t #363 (md5 lá»‡ch â‡’ diff Ä‘Ă¡ng lĂ m) vĂ  #352
        // (hĂ m cĂ³ thá»ƒ **chá»‰ tá»“n táº¡i á»Ÿ má»™t cĂ¢y**): thay vĂ¬ diff tá»«ng hĂ m, **so cáº£ danh má»¥c**.
        // PhÆ°Æ¡ng phĂ¡p: `grep -rhoE '^[[:space:]]*public[[:space:]]+(DataSet|void|ArrayList|string|int|bool)[[:space:]]+[A-Za-z0-9_]+\('`
        // trĂªn `TERP.BizCarSv` cá»§a **cáº£ hai** cĂ¢y â†’ rĂºt tĂªn â†’ `sort -u` â†’ `comm`.
        //   laptop `V20`               : **2859** hĂ m
        //   mĂ¡y 150 `V20.2023.Release` : **3018** hĂ m
        //   **168** hĂ m chá»‰ cĂ³ trĂªn **150** Â· **9** hĂ m chá»‰ cĂ³ trĂªn **laptop**
        //
        // đŸ”´đŸ”´đŸ”´ **Cáº¢ Má»˜T Sá» PHĂ‚N Há»† Váº®NG Máº¶T TRĂN CĂ‚Y LAPTOP** (nhĂ³m theo tiá»n tá»‘, 168 hĂ m):
        //   `Ser_*` **98** â€” lá»›n nháº¥t lĂ  Ä‘á»£t **`_New20230220`** (`13 hĂ m: `Ser_RO_Get_New20230220`,
        //     `Ser_RO_GetStatusList{,02}_â€¦_New20230220`, `Ser_RO_Update_New20230220`,
        //     `Ser_RO_UpdateAmountFromMC_New20230220`, kĂ¨m báº£n `_WH` vĂ  `â€¦GetClaimX`) â‡’ **má»™t Ä‘á»£t nĂ¢ng cáº¥p trá»n gĂ³i**
        //     mĂ  cĂ¢y laptop **khĂ´ng há» cĂ³**; cá»™ng `Ser_RO_GetWarranty_V2_New20230417`, `Ser_RO_UpdateMemberVoucher`,
        //     `Ser_SupplierPayment_{Get,Save,Appr}Async`.
        //   `OSVeloca_*` **15** â€” **toĂ n bá»™** phĂ¢n há»‡ Ä‘á»“ng bá»™ sang há»‡ **Veloca** (`â€¦Ser_RO_Get`, `â€¦Ser_Inv_StockIn/Out_*`,
        //     `â€¦UpdFlagSyncVeloca`, kĂ¨m hai báº£n `_New20240606`). â‡’ Khá»›p vá»›i ghi chĂº Ä‘Ă£ cĂ³: *Veloca/iDealer chá»‰ á»Ÿ 150*.
        //   `Rpt_DMSSer_*` â€” hai cá»¥m gá»­i HMC (`DealerNetPrice` vĂ  `PartsOrderDetail`: `_LastGet`, `_PartGet`,
        //     `_SendHMC`, `â€¦X`, `â€¦_Auto`) + `Rpt_DMSSer_Warranty_MainPartâ€¦_New20230417`.
        //   **Táº§ng `*Async` gáº§n nhÆ° khĂ´ng tá»“n táº¡i trĂªn laptop**: `Mst_DeliveryLocation_{Get,Add,Update,Delete}Async`,
        //     `Mst_{DeliveryForm,OrderComplainType,OrderComplainImageType}_GetAsync`, `Req_PartPrice_*Async`,
        //     `TST_Mst_*Async`, `Rpt_{SlowRotationParts,AbilitySupplyParts}{,_WH}Async`, `UploadFileV2_ForRO{,Async}`.
        //   `CarSv_SerCarUpdate_Key{PlateNo,VIN}{,Async}` Â· `CarSv_Ser_CustomerCar_MBSCreate{,Async}` Â·
        //     `CommonSignIn**2026**NC` Â· `HCC_NoShow_CreateOS` Â· `CreatFile{DNP,POD}SendHMC` Â· `Report_KPI*_New20221101`.
        //   đŸ”´ **`Blt_Bulletin_Get_byVin_New20221114`** â‡’ **tháº¿ há»‡ THá»¨ TÆ¯** cá»§a `byVin`, bá»• sung cho #853
        //     (á»Ÿ Ä‘Ă³ tĂ´i liá»‡t kĂª 9 hĂ m/4 biáº¿n thá»ƒ **trĂªn cĂ¢y laptop**; cĂ¢y 150 cĂ²n nhiá»u hÆ¡n).
        //
        // đŸ”´ **9 HĂ€M CHá»ˆ CĂ“ TRĂN LAPTOP â‡’ CĂ‚Y Má»I ÄĂƒ XOĂ Háº²N**:
        //   `SerROStatusUpdatePaid_New20160628` Â· `SerROStatusUpdatePaid_New20220926` Â· `SerStockInGet_New20221013`
        //   Â· `Ser_Order_Part_CreateTST` Â· `Ser_Suggest_Price_Get` Â· `Ser_Suggest_Price_SaveTST`
        //   Â· `TST_Mst_Part_Bravo_Get` Â· `Sync_HMC` Â· `SequenceGetForPXNCC`
        //   â‡’ ÄĂ¢y lĂ  **báº±ng chá»©ng cĂ¢y laptop KHĂ”NG pháº£i táº­p con** cá»§a cĂ¢y 150: má»—i cĂ¢y cĂ³ thá»© cĂ¢y kia khĂ´ng cĂ³.
        //
        // â ï¸ **Há»† QUáº¢ CHO CHĂNH Äá»¢T GRIND NĂ€Y** (ghi tháº³ng, khĂ´ng tĂ´ há»“ng):
        //   Má»i vĂ²ng tá»« trÆ°á»›c tá»›i nay Ä‘á»u **chá»n mĂ n tá»« cĂ¢y laptop** rá»“i má»›i Ä‘á»‘i chiáº¿u 150. Vá»›i **168** hĂ m chá»‰ cĂ³ á»Ÿ 150,
        //   **danh sĂ¡ch mĂ n cáº§n port Ä‘ang thiáº¿u** Ä‘Ăºng chá»«ng áº¥y Ä‘áº§u viá»‡c â€” trong Ä‘Ă³ cĂ³ cáº£ phĂ¢n há»‡ **Veloca** vĂ  toĂ n bá»™
        //   táº§ng **Async**. â‡’ Máº«u sá»‘ ``2800` **khĂ´ng** bao gá»“m chĂºng.
        //   â‡’ Tá»« nay, khi láº­p hĂ ng Ä‘á»£i pháº£i quĂ©t **cáº£ hai** cĂ¢y rá»“i há»£p nháº¥t, vĂ  ghi rĂµ mĂ n thuá»™c **cĂ¢y nĂ o**.
        // đŸ“Œ Mini: endpoint tra cá»©u báº£ng chĂªnh lá»‡ch Ä‘á»ƒ cĂ¡c vĂ²ng sau láº¥y hĂ ng Ä‘á»£i tá»« Ä‘Ă¢y.
        // ===== â›” #874 Sá»¬A Láº I CHĂNH #873: KHĂ”NG PHáº¢I 168 Äáº¦U VIá»†C THIáº¾U â€” ÄO RA **60** =====
        // **VĂ²ng sá»­a/Ä‘o â‡’ KHĂ”NG tÄƒng bá»™ Ä‘áº¿m mĂ n.**
        //
        // â›” á» #873 tĂ´i viáº¿t *"danh sĂ¡ch mĂ n cáº§n port **Ä‘ang thiáº¿u Ä‘Ăºng chá»«ng áº¥y (168) Ä‘áº§u viá»‡c**"*. ÄĂ³ lĂ  **suy ra**
        //   tá»« con sá»‘ lá»‡ch danh má»¥c, **khĂ´ng pháº£i Ä‘o**. Nay Ä‘o tháº­t, ba táº§ng lá»c:
        //     â‘  168 tĂªn "chá»‰ cĂ³ á»Ÿ 150" â†’ grep tá»«ng tĂªn trong `Program.cs`:
        //        **72 Ä‘Ă£ cĂ³ tĂªn** trong MiniHTC Â· **96 chÆ°a**.
        //     â‘¡ Trong 96 chÆ°a cĂ³: **46** lĂ  báº£n `*Async`, vĂ  **36** trong sá»‘ Ä‘Ă³ **cĂ³ báº£n KHĂ”NG-`Async` Ä‘Ă£ port**
        //        â‡’ chá»‰ lĂ  **cáº·p Ä‘á»“ng bá»™/báº¥t Ä‘á»“ng bá»™** cá»§a cĂ¹ng má»™t nghiá»‡p vá»¥, khĂ´ng pháº£i mĂ n má»›i.
        //     â‘¢ **CĂ²n láº¡i tháº­t sá»±: 60**.
        //   â‡’ Con sá»‘ Ä‘Ăºng lĂ  **60**, khĂ´ng pháº£i 168. Lá»‡ch **2,8 láº§n**. â›” RĂºt láº¡i phĂ¡t biá»ƒu cá»§a #873.
        //   đŸ“Œ Láº·p láº¡i Ä‘Ăºng bĂ i há»c #362 (Ä‘o trÆ°á»›c khi viáº¿t) â€” vĂ  láº§n nĂ y tĂ´i vi pháº¡m **ngay á»Ÿ vĂ²ng káº¿ tiáº¿p**.
        //     Ghi láº¡i Ä‘á»ƒ nhá»›: con sá»‘ **lá»‡ch danh má»¥c** â‰  con sá»‘ **viá»‡c cĂ²n pháº£i lĂ m**; giá»¯a chĂºng cĂ³ Ă­t nháº¥t ba táº§ng lá»c.
        //
        // âª **VĂ  pháº§n lá»›n trong 60 áº¥y lĂ  PARITY, khĂ´ng pháº£i mĂ n má»›i** â€” chĂºng lĂ  **tháº¿ há»‡ cĂ³ háº­u tá»‘ ngĂ y** cá»§a hĂ m
        //   MiniHTC **Ä‘Ă£ port**: `Ser_ROWarrantyReportHTC_*_**New20230417**` (7) Â· `Ser_RO_GetStatusList*_**New20230220/23**` (4)
        //   Â· `SerStockInGet_**New20240115**` / `_WH_â€¦` / `_**New20230620**` Â· `SerStockOutSearch{,_WH}_**New20240115**`
        //   Â· `SerStockOutCreate_**New20240115**` Â· `SerStockBalanceQuantityGet_**New20240115**`
        //   Â· `SerROStatusUpdatePaid_**New20230220**` Â· `Ser_CustomerCareStatusUpdate_**New20240530**`
        //   Â· `Ser_ROWarrantyReport_{Get,Update_V2}_**New20230220**` Â· `SerWarrantyRepairRpt_**New20230417**`
        //   Â· `Ser_InvReportRevenueRpt_**New20230417**` Â· `Ser_InvReportTotalStockOutDetailRpt_**New20230623**`
        //   â‡’ ÄĂ¢y lĂ  **hĂ ng Ä‘á»£i PARITY** (so tháº¿ há»‡ má»›i vá»›i báº£n Ä‘Ă£ port), Ä‘Ăºng khuĂ´n #333/#350/#352.
        //
        // đŸ”´ **PHĂ‚N Há»† THáº¬T Sá»° CHÆ¯A CĂ“** (mĂ n má»›i, Æ°u tiĂªn cho cĂ¡c vĂ²ng sau):
        //   `Rpt_DMSSer_**DealerNetPrice**_{LastGet,PartGet,SendHMC}{,X,_Auto}` (7) vĂ 
        //   `Rpt_DMSSer_**PartsOrderDetail**_{LastGet,PartGet,SendHMC}{,X,_Auto}` (7) â‡’ **hai cá»¥m gá»­i HMC**
        //   Â· `CreatFile**DNP**SendHMC` + `CreatFile**POD**SendHMC` (sinh file gá»­i HMC)
        //   Â· `TST_Mst_Part_SyncPartInfo_DMSDealer{,Async}` Â· `Ser_CampaignMarketing_GetSpecial`
        //   Â· `Ser_Customer_**Active**` Â· `Ser_Customer_**GetAllDL**` Â· `Ser_RO_**GetForStockOutOrder**`
        //   Â· `Ser_ROAttachment_**UpdateFlagHMC**` Â· `Ser_ROWarrantyReportHTCDealer_**GetWH**`
        //   Â· `Report_KPIGet_Real_WHX_New20221101`.
        //
        // âª **Pháº§n Ä‘Ă£ cĂ³ (72/168) chá»©ng minh cĂ¡c vĂ²ng trÆ°á»›c ÄĂƒ Ä‘á»c cĂ¢y 150**: `OSVeloca_*`, `HCC_NoShow_*`,
        //   `CommonSignIn2026NC`, `CarSv_SerCarUpdate_Key*`, `UploadFileV2_ForRO`, `Ser_SupplierPayment_*`
        //   Ä‘á»u Ä‘Ă£ xuáº¥t hiá»‡n trong `Program.cs` â‡’ **khĂ´ng** pháº£i "chá»‰ Ä‘á»c cĂ¢y laptop" nhÆ° #873 ngá»¥ Ă½.
        //   â‡’ PhĂ¡t biá»ƒu Ä‘Ăºng lĂ : **hĂ ng Ä‘á»£i láº¥y tá»« cĂ¢y laptop bá» sĂ³t 60 Ä‘áº§u viá»‡c**, chá»© khĂ´ng pháº£i cáº£ 168.
        // ===== đŸ”´đŸ”´đŸ”´ #876 MĂ€N Má»I (chá»‰ cĂ³ trĂªn cĂ¢y 150): CHá»ŒN PHIáº¾U Sá»¬A CHá»®A Äá»‚ Láº¬P ÄÆ N XUáº¤T KHO =====
        // `Ser_RO_GetForStockOutOrder` â€” `BizCarSv.Service.RO.cs:7230` trĂªn `V20.2023.Release`, md5 `ad4dfc95`
        // (166 dĂ²ng), **1** vá» bá»c. **3B**: cĂ¢y laptop `V20` **KHĂ”NG CĂ“** (grep = rá»—ng). Láº¥y tá»« hĂ ng Ä‘á»£i **60** (#874).
        //
        // đŸ”´đŸ”´đŸ”´ **`ORDER BY` Äáº¶T TRĂN `SELECT â€¦ INTO` â‡’ VĂ” NGHÄ¨A, VĂ€ CĂ‚U TRáº¢ Vá»€ KHĂ”NG Sáº®P Xáº¾P** (luáº­t #415)
        //     `select ro.ROID **into #tbl_ro** from Ser_RO ro where 1=1 â€¦ **order by ro.CheckInDate desc** ;`
        //     `--Return`
        //     `select ro.ROID, ro.RONo, â€¦ from #tbl_ro t inner join ser_RO ro â€¦ where (1=1) ;`  â† **KHĂ”NG cĂ³ `order by`**
        //   â‡’ Báº£ng táº¡m **khĂ´ng giá»¯ thá»© tá»±**; `order by` á»Ÿ cĂ¢u `into` chá»‰ áº£nh hÆ°á»Ÿng cĂ¡ch SQL Server chĂ¨n, **khĂ´ng**
        //     áº£nh hÆ°á»Ÿng thá»© tá»± Ä‘á»c ra. â‡’ MĂ n **chá»n phiáº¿u Ä‘á»ƒ láº­p Ä‘Æ¡n xuáº¥t kho** tráº£ danh sĂ¡ch **thá»© tá»± tuá»³ Ă½**,
        //     dĂ¹ tĂ¡c giáº£ rĂµ rĂ ng muá»‘n **má»›i nháº¥t trÆ°á»›c**.
        //   â‡’ ÄĂ¢y lĂ  ca Ä‘áº§u cá»§a Ä‘á»£t grind gáº·p báº«y #415 **cĂ³ háº­u quáº£ nhĂ¬n tháº¥y Ä‘Æ°á»£c á»Ÿ mĂ n hĂ¬nh ngÆ°á»i dĂ¹ng**.
        //
        // đŸ”´đŸ”´ **DANH SĂCH ÄEN â€” VĂ€ Lá»†CH Vá»I DANH SĂCH ÄEN Cá»¦A MĂ€N KHĂC**
        //     Ä‘Ă¢y: `and ro.Status **not in ('CRE','W4P','REJ','NORE')`**  (loáº¡i **4** mĂ£)
        //     Ä‘Ă£ ghi á»Ÿ khá»‘i trÆ°á»›c (`Program.cs:25983`): `RO.Status **NOT IN ('CRE','PRT','HPA','NORE','REJ')`**  (loáº¡i **5** mĂ£)
        //   â‡’ Hai mĂ n dĂ¹ng **hai danh sĂ¡ch Ä‘en khĂ¡c nhau**: mĂ n nĂ y **KHĂ”NG loáº¡i** `PRT`/`HPA` (chá» phá»¥ tĂ¹ng / cĂ³ phá»¥ tĂ¹ng)
        //     nhÆ°ng **loáº¡i thĂªm** `W4P`. â‡’ CĂ¹ng cĂ¢u há»i *"phiáº¿u nĂ o cĂ²n dĂ¹ng Ä‘Æ°á»£c?"*, hai cĂ¢u tráº£ lá»i.
        //   â‡’ VĂ  vĂ¬ lĂ  **danh sĂ¡ch ÄEN**, má»i tráº¡ng thĂ¡i **má»›i thĂªm vá» sau tá»± Ä‘á»™ng Lá»ŒT vĂ o** cáº£ hai mĂ n â€” khĂ´ng ai pháº£i sá»­a gĂ¬.
        //     Báº£ng tráº¡ng thĂ¡i Ä‘áº§y Ä‘á»§ Ä‘Ă£ Ä‘áº¿m á»Ÿ #869: `CRE, PRT, HRO, INGA, RPRD, CEND, PAID, FNS, REJ, W4P, HPA, NORE`.
        //     â‡’ MĂ n nĂ y giá»¯ láº¡i: `PRT, HRO, INGA, RPRD, CEND, PAID, FNS, HPA` (**8**); mĂ n kia giá»¯ `HRO, INGA, RPRD, CEND, PAID, FNS` (**6**).
        //
        // đŸ”´ **Äá»”I Tá»ª Lá»ŒC DANH SĂCH SANG Lá»ŒC `like`, DĂ’NG CÅ¨ CĂ’N NGUYĂN** (port dĂ²ng ACTIVE):
        //     `//string zzzzClauseWhere_strCusNameList = SqlUtils.BuildClauseConditionList("and", "ro.CusName", strCusNameList, "|");`
        //     `string zzzzClauseWhere_strCusNameList = SqlUtils.BuildClauseConditionSingle("and", "ro.CusName", **"like"**,`
        //     `        "@strCusNameList", strCusNameList, ref alParamsCoupleSql);`
        //   â‡’ TĂªn biáº¿n váº«n lĂ  `â€¦**List**` nhÆ°ng nay nháº­n **má»™t** giĂ¡ trá»‹ vĂ  so báº±ng `like` â‡’ **tĂªn nĂ³i dá»‘i** (há» #850/#872).
        //   â‡’ `BuildClauseConditionSingle` **cĂ³** tham sá»‘ hoĂ¡ (`@strCusNameList`) â‡’ âª khĂ´ng injection.
        //
        // âªâª **MĂ€N NĂ€Y TRĂNH ÄÆ¯á»¢C ÄĂNG HAI BáºªY Cá»¦A #860/#862**: nĂ³ lá»c vĂ  hiá»ƒn thá»‹ `ro.PlateNo`, `ro.CusName`,
        //   `ro.FrameNo`, `ro.CusAddress` **láº¥y tháº³ng tá»« `Ser_RO`** â€” khĂ´ng join sang `Ser_Customer`/`ser_car`
        //   â‡’ **khĂ´ng** cĂ³ join cĂ¢m, **khĂ´ng** láº¥y biá»ƒn sá»‘ tá»« báº£ng khĂ¡ch. (Phiáº¿u sá»­a chá»¯a lÆ°u **báº£n sao** cĂ¡c trÆ°á»ng nĂ y.)
        // âª `left join [@strDBName_CommonCenter].[dbo].Ser_MST_Model` â‡’ danh má»¥c model tá»« **DB trung tĂ¢m** (há» #853),
        //   nhÆ°ng lĂ  `left join` â‡’ **khĂ´ng** máº¥t dĂ²ng khi model váº¯ng danh má»¥c â€” **Ä‘Ăºng**.
        // âª `strCheckInDate` Ä‘i qua `BuildClause(â€¦, "@p", ref alParamsCoupleSql)` â‡’ **tham sá»‘ hoĂ¡**.
        // đŸ“Œ Mini: `GET /api/repairorders/for-stockout-order` â€” **cĂ³ `ORDER BY` á»Ÿ cĂ¢u tráº£ vá»** (vĂ¡ báº«y #415), giá»¯ Ä‘Ăºng
        //   danh sĂ¡ch Ä‘en 4 mĂ£ cá»§a nguá»“n, vĂ  **tráº£ kĂ¨m** táº­p tráº¡ng thĂ¡i mĂ  mĂ n kia loáº¡i Ä‘á»ƒ tháº¥y rĂµ hai mĂ n lá»‡ch nhau.
        // ===== đŸ”´đŸ”´đŸ”´ #877 MĂ€N Má»I (chá»‰ cĂ³ trĂªn cĂ¢y 150): DANH SĂCH KHĂCH CĂ“ PHĂ‚N TRANG â€” `Ser_Customer_GetAllDL` =====
        // `BizCarSv.Customer.cs:630` trĂªn `V20.2023.Release`, md5 `3198bcd3` (209 dĂ²ng), **1** vá» bá»c.
        // **3B**: cĂ¢y laptop **KHĂ”NG CĂ“**. Láº¥y tá»« hĂ ng Ä‘á»£i **60** (#874).
        // â ï¸ **Äá»«ng nháº§m vá»›i `Ser_CustomerCar_GetAllDL`** â€” hĂ m **khĂ¡c**, Ä‘Ă£ port (ghi chĂº á»Ÿ `Program.cs:57327`).
        //   Hai tĂªn chá»‰ khĂ¡c chá»¯ `Car`; Ä‘Ăºng loáº¡i nháº§m mĂ  luáº­t #357 sinh ra Ä‘á»ƒ cháº·n.
        //
        // đŸ”´đŸ”´đŸ”´ **Bá»˜ Lá»ŒC "CHá»ˆ KHĂCH ÄANG HOáº T Äá»˜NG" Bá» COMMENT â€” VĂ€ Náº¾U Báº¬T Láº I CÅ¨NG SAI**
        //     `from Ser_Customer t --//[mylock]`
        //     `where (1=1)`
        //     `    **--and t.IsActive = 1**`      â† dĂ²ng **bá»‹ comment**
        //   â‡’ Danh sĂ¡ch khĂ¡ch tráº£ vá» **gá»“m cáº£ khĂ¡ch Ä‘Ă£ bá»‹ xoĂ¡ má»m**. Port **dĂ²ng ACTIVE** â‡’ Mini pháº£i biáº¿t Ä‘iá»u nĂ y.
        //   â‡’ VĂ  náº¿u ai báº­t láº¡i dĂ²ng áº¥y thĂ¬ **váº«n sai**: nĂ³ so vá»›i **sá»‘ `1`** (khĂ´ng nhĂ¡y), trong khi cáº·p hĂ m báº­t/táº¯t
        //     ghi **chuá»—i** `"True"`/`"False"` (#855 + #875).
        //   â‡’ Váº­y **cá»™t `IsActive` cá»§a `Ser_Customer` Ä‘ang cĂ³ BA cĂ¡ch hiá»ƒu trong cĂ¹ng má»™t cá»¥m**:
        //     â‘  ghi `"True"`/`"False"` (`Ser_Customer_Active`/`_Delete`) Â· â‘¡ guard so `Flag.Inactive = "0"`
        //     Â· â‘¢ bá»™ lá»c so `= 1` (sá»‘). **KhĂ´ng cĂ¡ch nĂ o khá»›p cĂ¡ch nĂ o.**
        //
        // đŸ”´đŸ”´ **PLACEHOLDER CHáº¾T â€” Dá»°NG, TRUYá»€N VĂ€O `Replace`, NHÆ¯NG SQL KHĂ”NG CĂ“ CHá»– Cáº®M**
        //     `string zzzzClauseWhereDealerCodeList**2** = BuildClauseConditionList("and", "**rt**.DealerCode", strDealerCodeList, "|");`
        //     `strSqlGetData = StringUtils.Replace(strSqlGetData, â€¦, "zzzzClauseWhereDealerCodeList2", zzzzClauseWhereDealerCodeList2 â€¦)`
        //   NhÆ°ng chuá»—i SQL **khĂ´ng há» chá»©a** `zzzzClauseWhereDealerCodeList2`, vĂ  alias `rt` **khĂ´ng tá»“n táº¡i** trong cĂ¢u nĂ o
        //   (grep vĂ¹ng hĂ m: `rt.` chá»‰ khá»›p á»Ÿ **chĂ­nh dĂ²ng khai bĂ¡o** â€” hai hit cĂ²n láº¡i lĂ  `nResultRecordSta**rt.**`,
        //    dÆ°Æ¡ng tĂ­nh giáº£ cá»§a chĂ­nh phĂ©p grep; Ä‘Ă£ kiá»ƒm láº¡i tá»«ng dĂ²ng).
        //   â‡’ **Bá»™ lá»c Ä‘áº¡i lĂ½ thá»© hai khĂ´ng bao giá» Ä‘Æ°á»£c Ă¡p.** CĂ¹ng há» #811 (placeholder bá»‹ comment) vĂ  #828 (tham sá»‘ cháº¿t),
        //     nhÆ°ng Ä‘Ă¢y lĂ  dáº¡ng **placeholder khĂ´ng cĂ³ chá»— cáº¯m** â€” `Replace` cháº¡y, khĂ´ng thay gĂ¬, **khĂ´ng bĂ¡o lá»—i**.
        //
        // đŸ”´đŸ”´ **PHĂ‚N TRANG Báº°NG `Row_Number()` NHÆ¯NG CĂ‚U TRáº¢ Vá»€ KHĂ”NG `ORDER BY`** (láº¡i #415, y nhÆ° #876)
        //     `select *, **Row_Number() over (order by t.CusID desc) MyRowIdx** into #tbl_customer_tmp â€¦`
        //     `select t.* into #tbl_customer_Filter from #tbl_customer_tmp where t.MyRowIdx between @Start and @End;`
        //     `---- Return:  select t.*, IsNull(t_ro.CheckInCount,0) â€¦  from #tbl_customer_Filter t â€¦ ;`  â† **khĂ´ng `order by`**
        //   â‡’ Trang Ä‘Æ°á»£c cáº¯t **Ä‘Ăºng**, nhÆ°ng **thá»© tá»± trong trang khĂ´ng Ä‘áº£m báº£o** â‡’ ngÆ°á»i dĂ¹ng láº­t trang cĂ³ thá»ƒ tháº¥y
        //     danh sĂ¡ch **nháº£y lung tung** dĂ¹ dá»¯ liá»‡u khĂ´ng Ä‘á»•i.
        //   đŸ”´ VĂ  khoĂ¡ sáº¯p xáº¿p lĂ  `t.CusID desc` â€” **khoĂ¡ ká»¹ thuáº­t**, khĂ´ng pháº£i thá»© tá»± nghiá»‡p vá»¥ (tĂªn/ngĂ y táº¡o).
        //
        // âª **KIá»‚M Rá»’I Má»I BĂO â€” hai thá»© tĂ´i suĂ½t bĂ¡o nháº§m**:
        //   â‘  *"chá»‰ `drop` má»™t trong ba báº£ng táº¡m"* â€” **SAI**: Ä‘á»c tiáº¿p thĂ¬ cĂ³ Ä‘á»§ ba `drop table` (`_tmp`, `_Filter`,
        //      `_Ser_RO_Count;`). Láº§n Ä‘á»c Ä‘áº§u bá»‹ cáº¯t vĂ¹ng.
        //   â‘¡ *"má»‡nh Ä‘á» `(1=1 â€¦Telâ€¦) OR (1=1 â€¦Mobileâ€¦)` luĂ´n TRUE khi má»™t váº¿ rá»—ng"* â€” **SAI**: cáº£ hai váº¿ Ä‘á»u dá»±ng tá»«
        //      **cĂ¹ng** `strPhonePattern` â‡’ hoáº·c cĂ¹ng rá»—ng, hoáº·c cĂ¹ng cĂ³ â‡’ khĂ´ng cĂ³ ca má»™t-rá»—ng-má»™t-cĂ³.
        //   đŸ“Œ Ghi láº¡i vĂ¬ Ä‘Ăºng tinh tháº§n #362/#364: **Ä‘á»c Ä‘á»§ vĂ¹ng rá»“i má»›i káº¿t luáº­n**.
        // âª `left join Ser_mst_customertype` vĂ  `left join #tbl_Ser_RO_Count` + `IsNull(â€¦,0)` â‡’ **khĂ´ng** nuá»‘t dĂ²ng â€” Ä‘Ăºng.
        // âª `CusName`/`Address`/`Tel`/`Mobile` lá»c qua `BuildClauseConditionSingle(â€¦ "like" â€¦ @param â€¦)` â‡’ **tham sá»‘ hoĂ¡**.
        // đŸ“Œ Mini: `GET /api/servicecustomers/all-dl` â€” phĂ¢n trang **cĂ³ `ORDER BY` á»•n Ä‘á»‹nh**, tráº£ `totalCount` nhÆ° nguá»“n,
        //   Ä‘áº¿m sá»‘ láº§n vĂ o xÆ°á»Ÿng, vĂ  **cá» `includesInactive`** Ä‘á»ƒ ngÆ°á»i gá»i biáº¿t nguá»“n khĂ´ng lá»c khĂ¡ch Ä‘Ă£ xoĂ¡.
        // ===== â›”đŸ”´đŸ”´ #878 ÄĂNH CHĂNH #874 Láº¦N Ná»®A + Äá»ŒC 5 HĂ€M CĂ’N THIáº¾U Cá»¦A HAI Cá»¤M Gá»¬I HMC =====
        // **VĂ²ng parity/GAP â‡’ KHĂ”NG tÄƒng bá»™ Ä‘áº¿m mĂ n.**
        //
        // â›” **#874 xáº¿p `Rpt_DMSSer_{DealerNetPrice,PartsOrderDetail}_*` (14 hĂ m) vĂ o "PHĂ‚N Há»† THáº¬T Sá»° CHÆ¯A CĂ“" â€”
        //   SAI.** Hai cá»¥m áº¥y **Ä‘Ă£ Ä‘Æ°á»£c audit** á»Ÿ **#694** (DealerNetPrice) vĂ  **#695** (PartsOrderDetail), cá»™ng **#810**.
        //   â‡’ **VĂ¬ sao grep cá»§a #874 trÆ°á»£t**: cĂ¡c khá»‘i chĂº thĂ­ch ghi tĂªn **RĂT Gá»ŒN** (`_LastGet`, `_PartGetX`,
        //     `_SendHMC`) hoáº·c gá»™p (`{LastGet,PartGet,SendHMC}`), cĂ²n tĂ´i grep **tĂªn Ä‘áº§y Ä‘á»§** `Rpt_DMSSer_â€¦_LastGet`
        //     â‡’ **0 hit** cho cáº£ 14 tĂªn dĂ¹ ná»™i dung Ä‘Ă£ cĂ³.
        //   â‡’ **Dáº¡ng dÆ°Æ¡ng-tĂ­nh-giáº£ thá»© hai cá»§a BÆ¯á»C 2** (bá»• sung #357): grep **tĂªn Ä‘áº§y Ä‘á»§** trÆ°á»£t khi tĂ i liá»‡u ghi
        //     **tĂªn rĂºt gá»n**. Pháº£i grep thĂªm **háº­u tá»‘ Ä‘áº·c trÆ°ng** (`_SendHMC_Auto`, `_PartGetX`) vĂ  **tĂªn báº£ng nguá»“n**
        //     (`Rpt_DealerNetPrice`, `Rpt_PartsOrderDetail`).
        //
        // âœ… **ÄO Láº I CHĂNH XĂC â€” cĂ²n ÄĂNG 5 hĂ m chÆ°a Ä‘á»c** (khĂ´ng pháº£i 14):
        //   `Rpt_DMSSer_**DealerNetPrice**_SendHMC**X**`   `:4700` md5 `bf74658f` (261 dĂ²ng)
        //   `Rpt_DMSSer_**PartsOrderDetail**_LastGet`      `:5218` `cadf0dc6` (98)
        //   `Rpt_DMSSer_**PartsOrderDetail**_LastGet**X**` `:5179` `1cc6b0c6` (**39**)
        //   `Rpt_DMSSer_**PartsOrderDetail**_PartGet`      `:5384` `67b1ab6a` (103)
        //   `Rpt_DMSSer_**PartsOrderDetail**_SendHMC**X**` `:5487` `0e0c36b0` (187)
        //   đŸ“Œ ÄĂ¡ng chĂº Ă½: #694 Ä‘Ă£ Ä‘á»c `_SendHMC` vĂ  `_SendHMC_Auto` (hai **vá» bá»c**) nhÆ°ng **chÆ°a** `_SendHMCX`
        //     â€” tá»©c **thĂ¢n tháº­t** chÆ°a Ä‘Æ°á»£c Ä‘á»c. KhuĂ´n `X` = worker Ä‘Ă£ biáº¿t tá»« lĂ¢u; Ä‘Ă¢y lĂ  láº§n nĂ³ lĂ m tĂ´i bá» sĂ³t.
        //
        // đŸ”´đŸ”´đŸ”´ **"Láº¦N Gá»¬I Gáº¦N NHáº¤T" KHĂ”NG Lá»ŒC Äáº I LĂ â€” VĂ€ ÄĂ‚Y LĂ€ KHUĂ”N, KHĂ”NG PHáº¢I CĂ BIá»†T**
        //   `Rpt_DMSSer_PartsOrderDetail_LastGetX` (**cáº£ thĂ¢n hĂ m chá»‰ 39 dĂ²ng**):
        //     `select **MAX(t.RptID)** RptID into #tbl_Rpt_PartsOrderDetail from Rpt_PartsOrderDetail t --//[mylock] ;`
        //     `select t.* from Rpt_PartsOrderDetail t inner join #tbl_Rpt_PartsOrderDetail f on t.RptID = f.RptID ;`
        //     â‡’ **KHĂ”NG má»™t má»‡nh Ä‘á» `where` nĂ o** â€” khĂ´ng `DealerCode`, khĂ´ng ká»³ bĂ¡o cĂ¡o.
        //   Kiá»ƒm hĂ m anh em `Rpt_DMSSer_**DealerNetPrice**_LastGetX` (`:4376`, #694 Ä‘Ă£ liá»‡t md5 nhÆ°ng chÆ°a má»•):
        //     `select MAX(t.RptID) RptID â€¦ from **Rpt_DealerNetPrice** t --//[mylock]` â€” **cÅ©ng khĂ´ng `where`**.
        //   â‡’ **Cáº£ hai cá»¥m gá»­i HMC bĂ¡o "láº§n gá»­i gáº§n nháº¥t" theo TOĂ€N Há»† THá»NG**, khĂ´ng theo Ä‘áº¡i lĂ½ Ä‘ang há»i.
        //     Äáº¡i lĂ½ A má»Ÿ mĂ n sáº½ tháº¥y báº£n ghi mĂ  Ä‘áº¡i lĂ½ B vá»«a gá»­i â‡’ tÆ°á»Ÿng mĂ¬nh Ä‘Ă£ gá»­i rá»“i â‡’ **bá» gá»­i ká»³ Ä‘Ă³**.
        //   â‡’ GhĂ©p vá»›i phĂ¡t hiá»‡n #694 (báº£n `_Auto` bá» trá»‘ng bá»™ lá»c ngĂ y â‡’ gá»­i **toĂ n bá»™ lá»‹ch sá»­**): luá»“ng tá»± Ä‘á»™ng
        //     gá»­i **táº¥t cáº£**, cĂ²n mĂ n tra "Ä‘Ă£ gá»­i chÆ°a" láº¡i nhĂ¬n **báº£n cá»§a ngÆ°á»i khĂ¡c**. Hai lá»—i **cĂ¹ng má»™t luá»“ng**.
        //
        // đŸ“Œ Mini: `GET /api/report/hmc-last-sent` â€” tráº£ "láº§n gá»­i gáº§n nháº¥t" **CĂ“ lá»c Ä‘áº¡i lĂ½**, vĂ  nĂªu rĂµ nguá»“n khĂ´ng lá»c.
        // ===== âªâªđŸ”´ #879 MĂ€N Má»I (chá»‰ cĂ³ trĂªn cĂ¢y 150): Äáº¶T Cá»œ Gá»¬I HMC CHO áº¢NH ÄĂNH KĂˆM =====
        // `Ser_ROAttachment_UpdateFlagHMC` â€” `BizCarSv.Service01.cs:12701` trĂªn `V20.2023.Release`, md5 `d52f7adc`
        // (233 dĂ²ng), **1** vá» bá»c. **3B**: cĂ¢y laptop **KHĂ”NG CĂ“**. Láº¥y tá»« hĂ ng Ä‘á»£i **60** (#874).
        // BÆ¯á»C 2 theo **bá»‘n** phĂ©p grep (#357 + #368): tĂªn Ä‘áº§y Ä‘á»§ Â· háº­u tá»‘ `UpdateFlagHMC` Â· cá»™t `FlagHMC` Â· Ä‘Æ°á»ng dáº«n
        // `roattachments/flag` â‡’ chá»‰ khá»›p hai ghi chĂº cá»§a #874 â‡’ **chÆ°a port**.
        //
        // âªâªâª **HĂ€M VALIDATE Äáº¦U VĂ€O CHáº¶T NHáº¤T ÄĂƒ Gáº¶P â€” VĂ€ LĂ€ MáºªU ÄĂNG CHO THá»¨ #866 THIáº¾U**
        //   SĂ¡u `Raise` **riĂªng biá»‡t** trÆ°á»›c khi ghi:
        //     `_InvalidDataSetAttachment` (DataSet rá»—ng) Â· `_InvalidDataTableAttachment` (thiáº¿u báº£ng)
        //     Â· `_InvalidID` (ID rá»—ng) Â· `_FlagHMCisnull` (cá» rá»—ng)
        //     Â· `_**InvalidFlagHMC**` â† `if (!Rows[i]["FlagHMC"].Equals(Flag.Active) && !â€¦Equals(Flag.Inactive)) throw`
        //     Â· `_InvalidID` láº§n hai (tra DB khĂ´ng tháº¥y báº£n ghi)
        //   â‡’ **Kiá»ƒm MIá»€N GIĂ TRá» cá»§a cá»** â€” Ä‘Ăºng thá»© `SerStockOutOrderStatusUpdate` (#866) **khĂ´ng cĂ³** (á»Ÿ Ä‘Ă³
        //     `strStatus` Ä‘Æ°á»£c ghi tháº³ng, nháº­n **báº¥t ká»³** giĂ¡ trá»‹ nĂ o). â‡’ Khi cáº§n máº«u Ä‘Ăºng cho "kiá»ƒm tráº¡ng thĂ¡i Ä‘Ă­ch",
        //     dĂ¹ng **hĂ m nĂ y**.
        // âª `DataUtils.ResetAllDataRowState(ref dtAttachment, Modified)` rá»“i `alColumnEffective.Add("**FlagHMC**")`
        //   â€” **chá»‰ Ä‘Ăºng má»™t cá»™t** â‡’ khĂ´ng ghi Ä‘Ă¨ cá»™t khĂ¡c, trĂ¡i háº³n #852 (má»i cá»™t luĂ´n vĂ o danh sĂ¡ch) vĂ  #863
        //   (Ä‘á»•i tráº¡ng thĂ¡i ghi Ä‘Ă¨ `19 trÆ°á»ng).
        //
        // đŸ”´đŸ”´ **CHĂ THĂCH NĂ“I "KHĂ”NG ÄÆ¯á»¢C XOĂ áº¢NH" â€” NHÆ¯NG HĂ€M KHĂ”NG XOĂ GĂŒ, VĂ€ CHáº¶N ĂT HÆ N CHĂ THĂCH NĂ“I**
        //     `#region // Check náº¿u bĂ¡o cĂ¡o báº£o hĂ nh thuá»™c tráº¡ng thĂ¡i **Ä‘Ă£ gá»­i HTC, chá» xem xĂ©t vĂ  Ä‘Ă£ duyá»‡t** thĂ¬`
        //     `           **khĂ´ng Ä‘Æ°á»£c xĂ³a áº£nh**`
        //   â‡’ â‘  HĂ m nĂ y **cáº­p nháº­t cá»**, **khĂ´ng xoĂ¡** â€” chĂº thĂ­ch chĂ©p tá»« hĂ m xoĂ¡ áº£nh.
        //   â‡’ â‘¡ ChĂº thĂ­ch liá»‡t kĂª **ba** tráº¡ng thĂ¡i, nhÆ°ng code chá»‰ cháº·n **má»™t**:
        //     `if (strWarrantyStatus.Equals(TERP.Constants.Ser_WarrantyReport_Status.**Accepted**)) throw â€¦`
        //     â‡’ "Ä‘Ă£ gá»­i HTC" vĂ  "chá» xem xĂ©t" **khĂ´ng bá»‹ cháº·n** â‡’ váº«n Ä‘á»•i Ä‘Æ°á»£c cá» gá»­i HMC cá»§a áº£nh thuá»™c BCBH
        //     **Ä‘ang chá» hĂ£ng xem xĂ©t**.
        //
        // đŸ”´ **MĂƒ Lá»–I MÆ¯á»¢N Tá»ª HĂ€M KHĂC**: nhĂ¡nh áº¥y nĂ©m `TError.ErrCarSv.**Ser_RO_UpdateStatus**_InvalidWarrantyStatus`
        //   â€” mĂ£ cá»§a `Ser_RO_UpdateStatus`, **khĂ´ng** pháº£i cá»§a hĂ m nĂ y â‡’ log/telemetry quy **sai hĂ m**.
        //   (CĂ¹ng bá»‡nh Ä‘Ă£ ghi: *"mĂ£ lá»—i máº·c Ä‘á»‹nh chá»‰ sang má»™t hĂ m hoĂ n toĂ n khĂ¡c"*.)
        // đŸ”´đŸ”´ **`with(nolock)` TRONG CHĂNH CĂ‚U GUARD**: `from Ser_ROAttachment t **with(nolock)** inner join Ser_RO sr`
        //   `**with(nolock)** left join Ser_ROWarrantyReport f **with(nolock)**` â‡’ **Ä‘á»c báº©n Ä‘á»ƒ quyáº¿t Ä‘á»‹nh cháº·n hay cho ghi**
        //   â€” nguy hiá»ƒm hÆ¡n `nolock` trĂªn bĂ¡o cĂ¡o (#861/#349): má»™t `WarrantyStatus` **chÆ°a commit** cĂ³ thá»ƒ cho qua guard.
        // đŸ”´ **Truy váº¥n kiá»ƒm náº±m TRONG vĂ²ng láº·p**: má»—i dĂ²ng áº£nh má»™t láº§n `_dbDealer.ExecQuery(â€¦, "@ID", â€¦)` â‡’ **N+1**;
        //   gá»­i 50 áº£nh lĂ  50 lÆ°á»£t round-trip, táº¥t cáº£ trong **má»™t** transaction Ä‘ang má»Ÿ trĂªn ba CSDL.
        // đŸ”´ **Äá»c `_dbDealer` nhÆ°ng ghi cáº£ ba** â‡’ **ca thá»© NÄ‚M** cá»§a há» #338/#351 (sau #851, #854, #855, #875).
        // đŸ“Œ Mini: `POST /api/roattachments/flag-hmc` â€” Â§12 Ä‘á»§ bá»‘n chá»— (**entity** `FlagHMC` + **Seeder `ALTER â€¦ ADD COLUMN
        //   IF NOT EXISTS`** + **DTO** + **endpoint**); giá»¯ **kiá»ƒm miá»n giĂ¡ trá»‹** cá»§a nguá»“n, cháº·n **Ä‘á»§ ba** tráº¡ng thĂ¡i
        //   mĂ  chĂº thĂ­ch nguá»“n nĂ³i, vĂ  kiá»ƒm **má»™t lÆ°á»£t** thay vĂ¬ N+1.
        app.MapPost("/api/roattachments/flag-hmc", async (RoAttachmentFlagHmcDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var lines = dto.Items ?? new List<RoAttachmentFlagHmcLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Ser_ROAttachment_UpdateFlagHMC_InvalidDataSetAttachment" });
            // Kiem MIEN GIA TRI nhu nguon: chi nhan "1" hoac "0".
            var badFlag = lines.Where(x => x.FlagHMC != "1" && x.FlagHMC != "0").Select(x => x.Id).ToList();
            if (badFlag.Count > 0)
            {
                return Results.BadRequest(new
                {
                    error = "Ser_ROAttachment_UpdateFlagHMC_InvalidFlagHMC", ids = badFlag,
                    rule = "FlagHMC chi nhan Flag.Active (1) hoac Flag.Inactive (0) â€” giu dung kiem mien gia tri cua nguon",
                });
            }
            var ids = lines.Select(x => x.Id).Distinct().ToList();
            var rows = await db.RoAttachments.Where(x => x.OrgId == t.OrgId && ids.Contains(x.Id)).ToListAsync();
            var missing = ids.Where(i => rows.All(r => r.Id != i)).ToList();
            if (missing.Count > 0) return Results.NotFound(new { error = "Ser_ROAttachment_UpdateFlagHMC_InvalidID", ids = missing });
            // Guard trang thai BCBH â€” KIEM MOT LUOT (nguon kiem trong VONG LAP, N+1).
            var roNos = rows.Select(r => r.RONo).Distinct().ToList();
            var blocked = await db.ServiceWarrantyClaims
                .Where(w => w.OrgId == t.OrgId && w.RONo != null && roNos.Contains(w.RONo))
                .Where(w => w.WarrantyStatus == "Accepted" || w.WarrantyStatus == "SentHTC" || w.WarrantyStatus == "WaitReview")
                .Select(w => w.RONo).ToListAsync();
            var blockedRows = rows.Where(r => blocked.Contains(r.RONo)).Select(r => r.Id).ToList();
            if (blockedRows.Count > 0)
            {
                return Results.Conflict(new
                {
                    error = "Ser_ROAttachment_UpdateFlagHMC_InvalidWarrantyStatus", ids = blockedRows,
                    sourceBlocksOnlyAccepted = "NGUON chi chan Accepted du chu thich noi ca da-gui-HTC va cho-xem-xet",
                });
            }
            var map = lines.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.Last().FlagHMC);
            foreach (var r in rows) if (map.TryGetValue(r.Id, out var f)) r.FlagHMC = f;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated = rows.Count,
                items = rows.Select(r => new { r.Id, r.RONo, r.ImageName, r.FlagHMC }),
                onlyExistsOnMachine150_879 = "#879: Ser_ROAttachment_UpdateFlagHMC â€” BizCarSv.Service01.cs:12701 tren V20.2023.Release, md5 d52f7adc (233 dong), 1 vo boc; cay laptop KHONG CO. Lay tu hang doi 60 cua #874",
                sourceHasStrictestInputValidation = "AM TINH â€” HAM VALIDATE DAU VAO CHAT NHAT DA GAP, va la MAU DUNG cho thu #866 THIEU: sau Raise rieng biet truoc khi ghi â€” _InvalidDataSetAttachment, _InvalidDataTableAttachment, _InvalidID (ID rong), _FlagHMCisnull, _InvalidFlagHMC (if (!Rows[i][FlagHMC].Equals(Flag.Active) && !...Equals(Flag.Inactive)) throw) va _InvalidID lan hai (tra DB khong thay). KIEM MIEN GIA TRI cua co â€” dung thu SerStockOutOrderStatusUpdate (#866) KHONG CO (o do strStatus duoc ghi thang, nhan BAT KY gia tri nao)",
                sourceWritesOnlyOneColumn = "AM TINH: DataUtils.ResetAllDataRowState(ref dtAttachment, Modified) roi alColumnEffective.Add(FlagHMC) â€” CHI DUNG MOT COT => khong ghi de cot khac, trai han #852 (moi cot luon vao danh sach) va #863 (doi trang thai ghi de `19 truong)",
                commentSaysDeleteButFunctionUpdates = "CHU THICH NOI KHONG DUOC XOA ANH NHUNG HAM KHONG XOA GI: #region // Check neu bao cao bao hanh thuoc trang thai da gui HTC, cho xem xet va da duyet thi khong duoc xoa anh â€” (1) ham nay CAP NHAT CO, khong xoa, chu thich chep tu ham xoa anh; (2) chu thich liet ke BA trang thai nhung code chi chan MOT: if (strWarrantyStatus.Equals(Ser_WarrantyReport_Status.Accepted)) throw => da-gui-HTC va cho-xem-xet KHONG bi chan nen van doi duoc co gui HMC cua anh thuoc BCBH dang cho hang xem xet",
                errorCodeBorrowedFromAnotherFunction = "MA LOI MUON TU HAM KHAC: nhanh ay nem TError.ErrCarSv.Ser_RO_UpdateStatus_InvalidWarrantyStatus â€” ma cua Ser_RO_UpdateStatus, KHONG phai cua ham nay => log/telemetry quy SAI HAM",
                nolockInsideTheGuardQuery = "with(nolock) TRONG CHINH CAU GUARD: from Ser_ROAttachment t with(nolock) inner join Ser_RO sr with(nolock) left join Ser_ROWarrantyReport f with(nolock) => DOC BAN DE QUYET DINH CHAN HAY CHO GHI â€” nguy hiem hon nolock tren bao cao (#861/#349): mot WarrantyStatus CHUA COMMIT co the cho qua guard",
                guardQueryInsideLoop = "TRUY VAN KIEM NAM TRONG VONG LAP: moi dong anh mot lan _dbDealer.ExecQuery(..., @ID, ...) => N+1; gui 50 anh la 50 luot round-trip, tat ca trong MOT transaction dang mo tren ba CSDL. Mini kiem MOT LUOT",
                readsDealerWritesThree879 = "doc _dbDealer nhung ghi ca ba CSDL => CA THU NAM cua ho #338/#351 (sau #851, #854, #855, #875)",
            });
        }).RequireAuthorization();

        // ===== đŸ”´đŸ”´đŸ”´ #880 TRáº¢ Ná»¢ #878: Má»” **THĂ‚N THáº¬T** `â€¦_SendHMCX` Cá»¦A HAI Cá»¤M Gá»¬I HMC =====
        // **VĂ²ng parity/GAP â‡’ KHĂ”NG tÄƒng bá»™ Ä‘áº¿m mĂ n.** Ăp luáº­t #369 (Ä‘á»c vá» bá»c â‰  Ä‘á»c thĂ¢n tháº­t).
        //   `Rpt_DMSSer_PartsOrderDetail_SendHMC**X**` `:5487` md5 `0e0c36b0` (187 dĂ²ng)
        //   `Rpt_DMSSer_DealerNetPrice_SendHMC**X**`   `:4700` md5 `bf74658f` (261 dĂ²ng)
        //   Cáº£ hai **chá»‰ cĂ³ trĂªn cĂ¢y `V20.2023.Release`**.
        //
        // đŸ”´đŸ”´đŸ”´ **`f.QtyAppr = f.QtyOrd` â€” SO Báº°NG ÄĂNG â‡’ ÄÆ N DUYá»†T THá»ªA KHĂ”NG BAO GIá»œ ÄÆ¯á»¢C Gá»¬I HMC**
        //   Bá»™ lá»c cá»§a `PartsOrderDetail_SendHMCX`:
        //     `and t.OrderPartType = 'TST'`  Â·  `and t.DeliveryFormCode = '2'`  Â·  `and t.SupplierStatus in ('2','4')`
        //     `and **f.QtyAppr = f.QtyOrd**`  Â·  `and rpodp.OrderPartNo is null -- ChÆ°a tĂ¹ng gá»­i HMC`
        //   â‡’ DĂ²ng Ä‘Æ¡n hĂ ng Ä‘Æ°á»£c **duyá»‡t nhiá»u hÆ¡n** sá»‘ Ä‘áº·t (`QtyAppr > QtyOrd`) **khĂ´ng lá»t bá»™ lá»c** â‡’ **khĂ´ng bao giá»**
        //     cĂ³ máº·t trong file gá»­i HMC. ÄĂºng khuĂ´n **#355** (`= 0` thay vĂ¬ `<= 0`) â€” **ca thá»© HAI**, á»Ÿ luá»“ng khĂ¡c.
        //     Viáº¿t Ä‘Ăºng pháº£i lĂ  `f.QtyAppr >= f.QtyOrd`.
        //   âª **KhĂ´ng tá»•ng quĂ¡t hoĂ¡**: hĂ m anh em `DealerNetPrice_SendHMCX` **khĂ´ng** dĂ­nh báº«y nĂ y â€” nĂ³ dĂ¹ng
        //     `and (f.TSTPartCode **is null** or t.TSTWarrantyPrice **<>** f.TSTWarrantyPrice)` (giĂ¡ Ä‘á»•i **hoáº·c** phá»¥ tĂ¹ng má»›i)
        //     â‡’ `=`-cá»©ng lĂ  **cĂ¡ biá»‡t cá»§a cá»¥m PartsOrderDetail**, khĂ´ng pháº£i khuĂ´n cá»§a táº§ng.
        //
        // đŸ”´đŸ”´ **Bá»N ÄIá»€U KIá»†N Lá»ŒC Äá»€U LĂ€ LITERAL TRONG KHI Táº¦NG CĂ“ Sáº´N Háº°NG** (Háº°NG â‰  GIĂ TRá»)
        //     `'TST'`     â‡ `TConst.OrderPartType.**TST** = "TST"` (Ä‘Ă£ má»Ÿ á»Ÿ #865)
        //     `'2','4'`  â‡ `TConst.SupplierStatus.**SS_2** = "2"` (*ÄĂ£ duyá»‡t, chá» hoĂ n thiá»‡n*) vĂ 
        //                    `**SS_4** = "4"` (*ÄĂ£ hoĂ n thiá»‡n*) â€” lá»›p áº¥y **cĂ²n cĂ³** `SS_1 = "1"` (*Chá» duyá»‡t*)
        //                    vĂ  `SS_7 = "7"` (*ÄÆ¡n lá»—i, chá» kinh doanh Ä‘iá»u chá»‰nh*).
        //     `'2'` cho `DeliveryFormCode` â‡’ **chÆ°a má»Ÿ Ä‘Æ°á»£c háº±ng** tÆ°Æ¡ng á»©ng (cĂ¢y 150 cĂ³ `Mst_DeliveryForm_GetAsync`
        //       nhÆ°ng chÆ°a Ä‘á»c) â‡’ ghi lĂ  **chÆ°a xĂ¡c Ä‘á»‹nh**, khĂ´ng Ä‘oĂ¡n.
        //   â‡’ NghÄ©a nghiá»‡p vá»¥ tháº­t cá»§a bá»™ lá»c: **chá»‰** Ä‘Æ¡n **TST**, hĂ¬nh thá»©c giao **"2"**, nhĂ  cung cáº¥p á»Ÿ tráº¡ng thĂ¡i
        //     *Ä‘Ă£ duyá»‡t* hoáº·c *Ä‘Ă£ hoĂ n thiá»‡n*, vĂ  **duyá»‡t Ä‘Ăºng báº±ng Ä‘áº·t**, vĂ  **chÆ°a tá»«ng gá»­i**.
        //
        // đŸ”´đŸ”´ **XĂC NHáº¬N #695 Tá»ª THĂ‚N THáº¬T â€” Cá»˜T `PriceVAT` KHĂ”NG CĂ“ VAT**
        //     `--, cast(isnull(ROUND(f.UPAfterDc **/ 100**, 0), 0) as int) * **(1 + isnull(f.VAT, 0))** * 0.01 PriceVAT`  â† **comment**
        //     `,   cast(ROUND(isnull(f.UPAfterDc, 0) ***0.01**, 0) as int) PriceVAT`                                    â† **ÄANG CHáº Y**
        //   â‡’ DĂ²ng **cĂ³** VAT náº±m á»Ÿ báº£n **bá»‹ comment**; báº£n ACTIVE **khĂ´ng** nhĂ¢n VAT. #695 káº¿t luáº­n Ä‘Ăºng, nay cĂ³
        //     **báº±ng chá»©ng tá»« thĂ¢n tháº­t** thay vĂ¬ tá»« vá» bá»c.
        //
        // đŸ”´đŸ”´ **`select @@Identity RptID` Rá»’I GĂN VĂ€O Báº¢N WH** â€” á»Ÿ **cáº£ hai** hĂ m (`:5627` vĂ  `:4869` tÆ°Æ¡ng á»©ng)
        //   â‡’ Há» #335 (152 chá»— `@@Identity` vs 3 chá»— `SCOPE_IDENTITY()`), nhÆ°ng á»Ÿ Ä‘Ă¢y háº­u quáº£ **cá»™ng hÆ°á»Ÿng vá»›i #878**:
        //     `RptID` sai â‡’ báº£n `Rpt_*` á»Ÿ WH mang khoĂ¡ sai â‡’ `LastGetX` (láº¥y `MAX(RptID)`, **khĂ´ng `where`**)
        //     láº¥y nháº§m báº£n â‡’ **mĂ n "Ä‘Ă£ gá»­i chÆ°a" bĂ¡o sai**.
        // đŸ”´ Cáº£ hai `SendHMCX` chá»‰ ghi `_dbMain` + `_dbWH` â€” **khĂ´ng** `_dbDealer`.
        // âª `DealerNetPrice_SendHMCX` cĂ²n ghi `TST_Mst_Part_DNP` (`SaveData` + `InsertHuge`) â€” **Ä‘Ăºng báº£ng mĂ  #810
        //   Ä‘Ă£ ghi ná»£ "chÆ°a mĂ´ hĂ¬nh hoĂ¡"**; nay xĂ¡c nháº­n nĂ³ lĂ  **báº£ng snapshot giĂ¡ net Ä‘Ă£ gá»­i**, ghi trĂªn cáº£ Main vĂ  WH.
        // đŸ“Œ Mini: endpoint tra cá»©u bá»™ lá»c tháº­t cá»§a luá»“ng gá»­i HMC, Ä‘á»ƒ ai port `SendHMC` biáº¿t Ä‘á»§ 5 Ä‘iá»u kiá»‡n.
        // ===== â›”đŸ”´đŸ”´ #885 Má»” Ná»T BA HĂ€M CĂ’N Láº I Cá»¦A HĂ€NG Äá»¢I 29 â€” Cá»¤M HMC DealerNetPrice/PartsOrderDetail =====
        // **VĂ²ng parity/GAP â‡’ KHĂ”NG tÄƒng bá»™ Ä‘áº¿m mĂ n.** BizCarSv.Report.Special.Warranty.cs trĂªn V20.2023.Release:
        //   `Rpt_DMSSer_DealerNetPrice_PartGetX`      :4513 (84 dĂ²ng)  Â· vá» `_PartGet` :4597 (473 dĂ²ng, chá»‰ gá»i X)
        //   `Rpt_DMSSer_PartsOrderDetail_PartGetX`    :5316 (68 dĂ²ng)
        //   `Rpt_DMSSer_DealerNetPrice_SendHMC_Auto`  :5070 (109 dĂ²ng)
        // Cáº£ ba **chá»‰ cĂ³ trĂªn cĂ¢y 150**, láº¥y tá»« hĂ ng Ä‘á»£i **29** (Ä‘o láº¡i tá»« #874 báº±ng grep ná»›i lá»ng).
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢N SAO NGUYĂN VÄ‚N Bá»˜ Lá»ŒC BUG Cá»¦A #880 â€” á» ÄĂ‚Y LĂ€ MĂ€N HIá»‚N THá», KHĂ”NG PHáº¢I MĂ€N Gá»¬I**
        //   `PartsOrderDetail_PartGetX` (cĂ¢u Láº¤Y DANH SĂCH Äá»‚ HIá»‚N THá») chá»©a **Y Há»†T** 5 Ä‘iá»u kiá»‡n cá»§a
        //   `PartsOrderDetail_SendHMCX` (#880), gá»“m cáº£ `f.QtyAppr = f.QtyOrd` (so báº±ng Ä‘Ăºng â€” bug #355 ca 2).
        //   â‡’ **ÄĂ¢y lĂ  báº£n SAO-DĂN cá»§a cĂ¹ng má»™t khá»‘i SQL vĂ o HAI hĂ m khĂ¡c nhau**, khĂ´ng pháº£i hai láº§n Ä‘á»™c láº­p bá»‹ cĂ¹ng
        //   má»™t lá»—i â‡’ vĂ¡ má»™t chá»— mĂ  quĂªn chá»— kia thĂ¬ **mĂ n hiá»ƒn thá»‹ vĂ  file gá»­i sáº½ vÄ©nh viá»…n lá»‡ch nhau báº±ng Ä‘Ăºng lá»—i Ä‘Ă³**.
        //
        // đŸ”´đŸ”´ **Cá»˜T `PriceVAT` Láº I KHĂ”NG CĂ“ VAT (xĂ¡c nháº­n #695/#880 láº§n THá»¨ BA) â€” NHÆ¯NG NGAY DĂ’NG DÆ¯á»I CĂ“ Cá»˜T `Amount` CĂ“ VAT**
        //     `, cast(ROUND(isnull(f.UPAfterDc, 0) * 0.01, 0) as int) PriceVAT`   -- KHĂ”NG nhĂ¢n VAT (dĂ²ng cĂ³ VAT bá»‹ comment ngay trĂªn)
        //     `, isnull(f.Price, 0) * (1 + isnull(f.VAT, 0)) Amount`               -- CĂ“ nhĂ¢n VAT
        //   â‡’ **TĂªn cá»™t nĂ³i dá»‘i kiá»ƒu #869/#872**: `PriceVAT` nghe nhÆ° "giĂ¡ Ä‘Ă£ gá»“m VAT" nhÆ°ng KHĂ”NG; cá»™t `Amount` má»›i
        //   thá»±c sá»± gá»“m VAT. Ai Ä‘á»c lÆ°á»›t tĂªn cá»™t Ä‘á»ƒ tá»•ng há»£p doanh thu sáº½ **cá»™ng nháº§m cá»™t khĂ´ng thuáº¿**.
        //
        // âªâª **`DealerNetPrice_PartGetX` KHĂ”NG dĂ­nh hai báº«y trĂªn** â€” chá»‰ tráº£ cá»™t thĂ´ (`TSTPrice = TSTWarrantyPrice/100`,
        //   khĂ´ng cĂ³ cá»™t `PriceVAT`/`Amount`) vĂ  KHĂ”NG cĂ³ filter `QtyAppr` (khĂ´ng Ă¡p dá»¥ng á»Ÿ cá»¥m giĂ¡ net).
        //   đŸ”´ NhÆ°ng cĂ³ cá»™t **`TSTUrgentPrice` = báº£n sao y há»‡t `TSTWarrantyPrice`** (`t.TSTWarrantyPrice TSTUrgentPrice`)
        //   â‡’ tĂªn ngá»¥ Ă½ "giĂ¡ kháº©n cáº¥p" khĂ¡c giĂ¡ thÆ°á»ng, nhÆ°ng giĂ¡ trá»‹ **luĂ´n báº±ng nhau** â€” cĂ¹ng há» tĂªn-cá»™t-nĂ³i-dá»‘i,
        //   khĂ¡c cÆ¡ cháº¿ (á»Ÿ Ä‘Ă¢y lĂ  bĂ­ danh cá»§a CHĂNH nĂ³, khĂ´ng pháº£i cĂ´ng thá»©c khĂ¡c cá»™t khĂ¡c nhÆ° #880).
        //
        // âª **`SendHMC_Auto` cá»§a DealerNetPrice â€” KHĂ”NG tá»•ng quĂ¡t hoĂ¡ theo #694 (cáº£nh bĂ¡o cho PartsOrderDetail)**:
        //   `_Auto` gá»i `SendHMCX` vá»›i `strReportDateConditionList = ""` (bá» lá»c ngĂ y) â€” giá»‘ng há»‡t Ä‘iá»u #694 tá»«ng
        //   cáº£nh bĂ¡o cho `PartsOrderDetail_SendHMC_Auto`. NhÆ°ng cÆ¡ cháº¿ cháº·n gá»­i láº¡i cá»§a HAI cá»¥m khĂ¡c nhau:
        //   `DealerNetPrice_SendHMCX` tá»± lá»c theo **diff giĂ¡** (`TST_Mst_Part_DNP` chÆ°a cĂ³ hoáº·c giĂ¡ Ä‘á»•i) â€” bá» ngĂ y
        //   filter váº«n **khĂ´ng** gá»­i láº¡i pháº§n khĂ´ng Ä‘á»•i. `PartsOrderDetail` lá»c theo **"chÆ°a gá»­i" qua `rpodp` NULL**
        //   â€” cÅ©ng tá»± cháº·n gá»­i láº¡i, khĂ´ng phá»¥ thuá»™c ngĂ y. â‡’ Cáº£ hai `_Auto` **vĂ´ háº¡i** vá»›i viá»‡c bá» lá»c ngĂ y vĂ¬ cÆ¡ cháº¿
        //   chá»‘ng-gá»­i-láº¡i náº±m á»Ÿ **JOIN**, khĂ´ng pháº£i á»Ÿ khoáº£ng ngĂ y; #694 gá»i Ä‘Ă¢y lĂ  "gá»­i toĂ n bá»™ lá»‹ch sá»­" lĂ  Ä‘Ăºng nghÄ©a
        //   **quĂ©t toĂ n bá»™ báº£ng nguá»“n má»—i láº§n cháº¡y** (khĂ´ng pháº£i gá»­i trĂ¹ng dá»¯ liá»‡u cÅ©) â€” ghi rĂµ Ä‘á»ƒ khĂ´ng suy diá»…n quĂ¡.
        // đŸ“Œ Mini: endpoint tra cá»©u tá»•ng há»£p ba phĂ¡t hiá»‡n trĂªn, Ä‘á»ƒ ai port `PartGet`/`SendHMC_Auto` biáº¿t Ä‘á»§.
        app.MapGet("/api/_meta/dnp-pod-partget-audit", () => Results.Ok(new
        {
            scope885 = "#885 mo not ba ham con lai cua hang doi 29: DealerNetPrice_PartGetX :4513 (+vo PartGet :4597), PartsOrderDetail_PartGetX :5316, DealerNetPrice_SendHMC_Auto :5070 tren BizCarSv.Report.Special.Warranty.cs V20.2023.Release. Ca ba CHI CO tren cay 150",
            copyPastedBugFromSendHMCX880 = "PartsOrderDetail_PartGetX (man HIEN THI) chua Y HET 5 dieu kien loc cua PartsOrderDetail_SendHMCX (#880), gom ca f.QtyAppr = f.QtyOrd (bug #355 ca 2). Day la BAN SAO-DAN cung mot khoi SQL vao HAI ham khac nhau => va mot cho ma quen cho kia thi man hien thi va file gui se VINH VIEN LECH NHAU bang dung loi do",
            priceVatLiesAgain = "COT PriceVAT LAI KHONG CO VAT (xac nhan #695/#880 LAN THU BA): cast(ROUND(isnull(f.UPAfterDc,0)*0.01,0) as int) PriceVAT KHONG nhan VAT (dong co VAT bi comment ngay tren); nhung ngay dong duoi co cot Amount = isnull(f.Price,0)*(1+isnull(f.VAT,0)) MOI thuc su gom VAT. Ten cot noi doi kieu #869/#872: ai cong nham PriceVAT tuong da gom thue se sai",
            dealerNetPricePartGetXClean = "AM TINH â€” DealerNetPrice_PartGetX KHONG dinh hai bay tren: chi tra cot tho, KHONG co PriceVAT/Amount, KHONG co filter QtyAppr. Nhung co cot TSTUrgentPrice = t.TSTWarrantyPrice TSTUrgentPrice â€” BAN SAO Y HET TSTWarrantyPrice, ten ngu y gia khan cap khac gia thuong nhung gia tri LUON BANG NHAU â€” cung ho ten-cot-noi-doi, khac co che (bi danh cua CHINH NO, khong phai cong thuc khac cot khac nhu #880)",
            sendHmcAutoNotGeneralizedFrom694 = "KHONG TONG QUAT HOA: DealerNetPrice_SendHMC_Auto goi SendHMCX voi strReportDateConditionList = rong (bo loc ngay) giong dung dieu #694 tung canh bao cho PartsOrderDetail_SendHMC_Auto. NHUNG co che chan gui lai cua HAI cum khac nhau: DealerNetPrice tu loc theo DIFF GIA (TST_Mst_Part_DNP chua co hoac gia doi); PartsOrderDetail loc theo CHUA GUI qua rpodp NULL. Ca hai deu tu chan gui lai o TANG JOIN, khong phu thuoc ngay => bo loc ngay VO HAI voi viec gui trung, chi la QUET TOAN BO BANG NGUON moi lan chay â€” ghi ro de khong suy dien qua",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/hmc-send-filters", () => Results.Ok(new
        {
            paysDebtOf878 = "#880 TRA NO #878: mo THAN THAT ..._SendHMCX cua hai cum (PartsOrderDetail :5487 md5 0e0c36b0 187 dong; DealerNetPrice :4700 md5 bf74658f 261 dong) â€” ca hai CHI CO tren cay V20.2023.Release. Ap luat #369",
            partsOrderDetailFilters = new[]
            {
                "and t.OrderPartType = TST", "and t.DeliveryFormCode = 2", "and t.SupplierStatus in (2,4)",
                "and f.QtyAppr = f.QtyOrd", "and rpodp.OrderPartNo is null -- Chua tung gui HMC",
            },
            qtyApprEqualsQtyOrdBlocksOverApproved = "#880 f.QtyAppr = f.QtyOrd â€” SO BANG DUNG => dong don hang duoc DUYET NHIEU HON so dat (QtyAppr > QtyOrd) KHONG LOT bo loc => KHONG BAO GIO co mat trong file gui HMC. Dung khuon #355 (= 0 thay vi <= 0) â€” CA THU HAI, o luong khac. Viet dung phai la f.QtyAppr >= f.QtyOrd",
            doNotGeneralise880 = "AM TINH â€” KHONG TONG QUAT HOA: ham anh em DealerNetPrice_SendHMCX KHONG dinh bay nay, no dung and (f.TSTPartCode is null or t.TSTWarrantyPrice <> f.TSTWarrantyPrice) tuc gia doi HOAC phu tung moi => dau bang cung la CA BIET cua cum PartsOrderDetail, khong phai khuon cua tang",
            literalsWhereConstantsExist = "BON DIEU KIEN LOC DEU LA LITERAL TRONG KHI TANG CO SAN HANG: TST <= TConst.OrderPartType.TST = TST (da mo o #865); 2 va 4 <= TConst.SupplierStatus.SS_2 = 2 (Da duyet, cho hoan thien) va SS_4 = 4 (Da hoan thien) â€” lop ay CON CO SS_1 = 1 (Cho duyet) va SS_7 = 7 (Don loi, cho kinh doanh dieu chinh); rieng 2 cua DeliveryFormCode CHUA MO DUOC hang tuong ung (cay 150 co Mst_DeliveryForm_GetAsync nhung chua doc) nen ghi la CHUA XAC DINH, khong doan",
            businessMeaningOfFilter = "Nghia nghiep vu that cua bo loc: CHI don TST, hinh thuc giao 2, nha cung cap o trang thai da-duyet hoac da-hoan-thien, VA duyet DUNG BANG dat, VA chua tung gui",
            confirms695FromRealBody = "XAC NHAN #695 TU THAN THAT â€” COT PriceVAT KHONG CO VAT: dong --, cast(isnull(ROUND(f.UPAfterDc / 100, 0), 0) as int) * (1 + isnull(f.VAT, 0)) * 0.01 PriceVAT BI COMMENT (dong nay CO VAT), con dong DANG CHAY la , cast(ROUND(isnull(f.UPAfterDc, 0) * 0.01, 0) as int) PriceVAT KHONG nhan VAT. #695 ket luan dung, nay co BANG CHUNG TU THAN THAT thay vi tu vo boc",
            atAtIdentityCompoundsWith878 = "select @@Identity RptID roi gan vao ban WH o CA HAI ham => ho #335, nhung o day hau qua CONG HUONG VOI #878: RptID sai => ban Rpt_* o WH mang khoa sai => LastGetX (lay MAX(RptID), KHONG where) lay nham ban => man da-gui-chua BAO SAI",
            bothWriteOnlyMainAndWh = "ca hai SendHMCX chi ghi _dbMain + _dbWH â€” KHONG _dbDealer",
            tstMstPartDnpIdentified = "AM TINH: DealerNetPrice_SendHMCX con ghi TST_Mst_Part_DNP (SaveData + InsertHuge) â€” DUNG BANG ma #810 da ghi no chua-mo-hinh-hoa; nay xac nhan no la BANG SNAPSHOT GIA NET DA GUI, ghi tren ca Main va WH",
        })).RequireAuthorization();

        app.MapGet("/api/report/hmc-last-sent", (string? dealerCode) => Results.Ok(new
        {
            dealerCode = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode!.Trim(),
            corrects874Again = "#878 DINH CHINH #874 LAN NUA: #874 xep Rpt_DMSSer_{DealerNetPrice,PartsOrderDetail}_* (14 ham) vao PHAN HE THAT SU CHUA CO â€” SAI. Hai cum ay DA duoc audit o #694 (DealerNetPrice) va #695 (PartsOrderDetail), cong #810",
            whyTheGrepMissed = "VI SAO GREP CUA #874 TRUOT: cac khoi chu thich ghi ten RUT GON (_LastGet, _PartGetX, _SendHMC) hoac gop ({LastGet,PartGet,SendHMC}), con toi grep TEN DAY DU Rpt_DMSSer_..._LastGet => 0 hit cho ca 14 ten du noi dung DA CO. Day la DANG DUONG-TINH-GIA THU HAI cua BUOC 2 (bo sung #357): grep TEN DAY DU truot khi tai lieu ghi TEN RUT GON. Phai grep them HAU TO DAC TRUNG (_SendHMC_Auto, _PartGetX) va TEN BANG NGUON (Rpt_DealerNetPrice, Rpt_PartsOrderDetail)",
            fiveFunctionsActuallyMissing = new[]
            {
                "Rpt_DMSSer_DealerNetPrice_SendHMCX :4700 md5 bf74658f (261 dong)",
                "Rpt_DMSSer_PartsOrderDetail_LastGet :5218 md5 cadf0dc6 (98)",
                "Rpt_DMSSer_PartsOrderDetail_LastGetX :5179 md5 1cc6b0c6 (39)",
                "Rpt_DMSSer_PartsOrderDetail_PartGet :5384 md5 67b1ab6a (103)",
                "Rpt_DMSSer_PartsOrderDetail_SendHMCX :5487 md5 0e0c36b0 (187)",
            },
            wrapperReadBodyNot = "DANG CHU Y: #694 da doc _SendHMC va _SendHMC_Auto (hai VO BOC) nhung CHUA _SendHMCX â€” tuc THAN THAT chua duoc doc. Khuon X = worker da biet tu lau; day la lan no lam toi bo sot",
            lastSentIgnoresDealer = "#878 LAN GUI GAN NHAT KHONG LOC DAI LY â€” VA DAY LA KHUON: Rpt_DMSSer_PartsOrderDetail_LastGetX (ca than ham chi 39 dong) chay select MAX(t.RptID) RptID into #tbl_Rpt_PartsOrderDetail from Rpt_PartsOrderDetail t; roi select t.* from Rpt_PartsOrderDetail t inner join #tbl... on t.RptID = f.RptID; â€” KHONG mot menh de where nao: khong DealerCode, khong ky bao cao. Ham anh em Rpt_DMSSer_DealerNetPrice_LastGetX (:4376) CUNG KHONG co where => CA HAI cum gui HMC bao lan-gui-gan-nhat theo TOAN HE THONG, khong theo dai ly dang hoi",
            businessConsequence878 = "Dai ly A mo man se thay ban ghi ma dai ly B vua gui => tuong minh da gui roi => BO GUI KY DO. Ghep voi phat hien #694 (ban _Auto bo trong bo loc ngay nen gui TOAN BO LICH SU): luong tu dong gui TAT CA, con man tra da-gui-chua lai nhin BAN CUA NGUOI KHAC â€” hai loi CUNG MOT LUONG",
            miniBehaviour = "Mini: endpoint nay tra lan gui gan nhat CO LOC DAI LY (khi Mini mo hinh hoa hai bang Rpt_DealerNetPrice / Rpt_PartsOrderDetail); hien tai chua mo hinh hoa hai bang do nen chi cong bo ket luan audit",
        })).RequireAuthorization();

        app.MapGet("/api/servicecustomers/all-dl", async (AppDbContext db, ITenantContext t,
            string? cusName, string? address, string? phone, int? start, int? count, bool? onlyActive) =>
        {
            var cn = (cusName ?? "").Trim();
            var ad = (address ?? "").Trim();
            var ph = (phone ?? "").Trim();
            var skip = start ?? 0;
            var take = count is > 0 and <= 500 ? count!.Value : 50;
            var qy = db.ServiceCustomers.Where(x => x.OrgId == t.OrgId)
                .Where(x => cn.Length == 0 || (x.CusName != null && x.CusName.Contains(cn)))
                .Where(x => ad.Length == 0 || (x.Address != null && x.Address.Contains(ad)))
                .Where(x => ph.Length == 0 || (x.Mobile != null && x.Mobile.Contains(ph)))
                // Nguon KHONG loc IsActive (dong bi comment) â€” Mini cho chon, mac dinh GIONG NGUON.
                .Where(x => onlyActive != true || x.FlagActive == "1");
            var total = await qy.CountAsync();
            var page = await qy
                .OrderByDescending(x => x.CusCode)   // ON DINH; nguon danh Row_Number roi QUEN order by o cau tra ve
                .Skip(skip).Take(take)
                .Select(x => new { x.Id, x.CusCode, x.CusName, x.Address, x.Mobile, x.CusTypeID, x.FlagActive })
                .ToListAsync();
            var codes = page.Select(x => x.CusCode).ToList();
            // #986: nguon dem theo `ro.CusID` (khoa THAT), Mini truoc day dem theo CusName (khoa YEU â€” trung ten
            // se cong don sai). CusID cua RO luu ma khach (giong CusCode), khong phai Id noi bo â€” sua lai dung khoa.
            var roCount = (await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.CusID != null && codes.Contains(x.CusID))
                    .Select(x => new { x.CusID }).ToListAsync())
                .GroupBy(x => x.CusID!).ToDictionary(g => g.Key, g => g.Count());
            // #986: nguon con noi `Ser_mst_customertype sut on t.CusTypeID=sut.CusTypeID` de tra `sut.CusPersonType` â€” port cu bo sot.
            var custTypes = await db.CustomerTypes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var items = page.Select(x => new
            {
                x.CusCode, x.CusName, x.Address, x.Mobile, x.CusTypeID, x.FlagActive,
                cusPersonType = custTypes.FirstOrDefault(ct => ct.CusTypeCode == x.CusTypeID)?.CusPersonType,   // #986
                checkInCount = roCount.TryGetValue(x.CusCode, out var c) ? c : 0,
            }).ToList();
            return Results.Ok(new
            {
                totalCount = total, start = skip, count = items.Count, items,
                includesInactive = onlyActive != true,
                onlyExistsOnMachine150_877 = "#877: Ser_Customer_GetAllDL â€” BizCarSv.Customer.cs:630 tren V20.2023.Release, md5 3198bcd3 (209 dong), 1 vo boc; cay laptop KHONG CO. Lay tu hang doi 60 cua #874. DUNG NHAM voi Ser_CustomerCar_GetAllDL (ham KHAC, da port, ghi chu o Program.cs:57327) â€” hai ten chi khac chu Car",
                activeFilterCommentedAndWouldBeWrongAnyway = "BO LOC CHI-KHACH-DANG-HOAT-DONG BI COMMENT: from Ser_Customer t where (1=1) --and t.IsActive = 1 => danh sach tra ve GOM CA KHACH DA BI XOA MEM. Va neu ai bat lai dong ay thi VAN SAI: no so voi SO 1 (khong nhay) trong khi cap ham bat/tat ghi CHUOI True/False (#855 + #875) => cot IsActive cua Ser_Customer dang co BA cach hieu trong cung mot cum: (1) ghi True/False, (2) guard so Flag.Inactive = chuoi 0, (3) bo loc so = so 1. KHONG cach nao khop cach nao",
                deadPlaceholderNoSlotInSql = "PLACEHOLDER CHET â€” DUNG, TRUYEN VAO Replace, NHUNG SQL KHONG CO CHO CAM: zzzzClauseWhereDealerCodeList2 = BuildClauseConditionList(and, rt.DealerCode, strDealerCodeList, |) va duoc truyen vao StringUtils.Replace, nhung chuoi SQL KHONG he chua ten placeholder do va alias rt KHONG ton tai trong cau nao (grep vung ham: rt. chi khop o CHINH DONG KHAI BAO; hai hit con lai la nResultRecordStart. â€” duong tinh gia cua phep grep, da kiem lai tung dong) => BO LOC DAI LY THU HAI KHONG BAO GIO DUOC AP. Cung ho #811 va #828 nhung day la dang placeholder KHONG CO CHO CAM: Replace chay, khong thay gi, KHONG BAO LOI",
                pagingWithoutOrderByOnReturn = "PHAN TRANG BANG Row_Number() NHUNG CAU TRA VE KHONG ORDER BY (lai #415, y nhu #876): select *, Row_Number() over (order by t.CusID desc) MyRowIdx into #tbl_customer_tmp ...; roi cat trang bang MyRowIdx between @Start and @End; roi ---- Return: select t.*, IsNull(t_ro.CheckInCount,0) ... from #tbl_customer_Filter t ... ; KHONG co order by => trang duoc cat DUNG nhung THU TU TRONG TRANG khong dam bao => nguoi dung lat trang co the thay danh sach nhay lung tung du du lieu khong doi. Va khoa sap xep la t.CusID desc â€” KHOA KY THUAT, khong phai thu tu nghiep vu",
                twoThingsIAlmostReportedWrongly = "KIEM ROI MOI BAO â€” hai thu toi suyt bao nham: (1) chi drop mot trong ba bang tam â€” SAI, doc tiep thi co du ba drop table (_tmp, _Filter, _Ser_RO_Count;), lan doc dau bi cat vung; (2) menh de (1=1 ...Tel...) OR (1=1 ...Mobile...) luon TRUE khi mot ve rong â€” SAI, ca hai ve deu dung tu CUNG strPhonePattern nen hoac cung rong hoac cung co. Ghi lai vi dung tinh than #362/#364: DOC DU VUNG ROI MOI KET LUAN",
                positiveLeftJoinsAndParameterisation = "AM TINH: left join Ser_mst_customertype va left join #tbl_Ser_RO_Count + IsNull(...,0) => KHONG nuot dong. CusName/Address/Tel/Mobile loc qua BuildClauseConditionSingle(... like ... @param ...) => THAM SO HOA",
            });
        }).RequireAuthorization();

        app.MapGet("/api/repairorders/for-stockout-order", async (AppDbContext db, ITenantContext t,
            DateTime? checkInDate, string? plateNo, string? roNo, string? cusName) =>
        {
            var pn = (plateNo ?? "").Trim();
            var rn = (roNo ?? "").Trim();
            var cn = (cusName ?? "").Trim();
            // Danh sach DEN cua nguon: not in (CRE, W4P, REJ, NORE) â€” anh xa sang ma trang thai cua MiniHTC.
            var excluded = new[] { "Created", "Wait4Part", "Rejected", "NotResponding" };
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => !excluded.Contains(x.Status))
                .Where(x => checkInDate == null || (x.CheckInDate != null && x.CheckInDate >= checkInDate))
                .Where(x => pn.Length == 0 || (x.LicensePlate != null && x.LicensePlate.Contains(pn)))
                .Where(x => rn.Length == 0 || x.RONo == rn)
                .Where(x => cn.Length == 0 || (x.CusName != null && x.CusName.Contains(cn)))
                .OrderByDescending(x => x.CheckInDate)        // VA BAY #415: nguon dat order by o cau INTO nen mat
                .AsNoTracking().ToListAsync();
            // #985: nguon con tra DealerCode/CusID/CusAddress/ModelID (ro.ModelID join Ser_MST_Model chi de xac
            // nhan ModelID la ma model hop le â€” MiniHTC.RepairOrder.ModelID da luu THANG ma model, khong phai
            // khoa noi bo can dich, nen join khong sinh them cot moi ngoai chinh no) â€” port cu bo sot ca 4 cot dau.
            var rows = ros.Select(x => new
            {
                x.RONo, x.DealerCode, x.CusID, x.CusName, x.CusAddress, x.ModelID,
                x.LicensePlate, x.Vin, x.CheckInDate, x.Creator, x.Status, x.CreatedAt,
            }).ToList();
            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                onlyExistsOnMachine150_876 = "#876: Ser_RO_GetForStockOutOrder â€” BizCarSv.Service.RO.cs:7230 tren V20.2023.Release, md5 ad4dfc95 (166 dong), 1 vo boc; cay laptop V20 KHONG CO (grep = rong). Lay tu hang doi 60 cua #874",
                sourceOrderByOnSelectIntoIsUseless = "ORDER BY DAT TREN SELECT ... INTO => VO NGHIA, VA CAU TRA VE KHONG SAP XEP (luat #415): select ro.ROID into #tbl_ro from Ser_RO ro where 1=1 ... order by ro.CheckInDate desc; roi --Return select ... from #tbl_ro t inner join ser_RO ro ... where (1=1); KHONG co order by. Bang tam KHONG giu thu tu => man chon phieu de lap don xuat kho tra danh sach THU TU TUY Y du tac gia ro rang muon MOI NHAT TRUOC. Mini them OrderByDescending(CheckInDate) o cau tra ve",
                blacklistDiffersFromOtherScreen = "DANH SACH DEN â€” VA LECH VOI DANH SACH DEN CUA MAN KHAC: day dung and ro.Status not in (CRE, W4P, REJ, NORE) tuc loai 4 ma; khoi da ghi o Program.cs:25983 dung RO.Status NOT IN (CRE, PRT, HPA, NORE, REJ) tuc loai 5 ma => man nay KHONG loai PRT/HPA (cho phu tung / co phu tung) nhung LOAI THEM W4P. Cung cau hoi phieu-nao-con-dung-duoc, HAI cau tra loi",
                blacklistLetsNewStatusesThrough = "va vi la danh sach DEN, moi trang thai MOI THEM VE SAU TU DONG LOT VAO ca hai man â€” khong ai phai sua gi. Bang trang thai day du da dem o #869: CRE, PRT, HRO, INGA, RPRD, CEND, PAID, FNS, REJ, W4P, HPA, NORE => man nay giu lai 8 ma (PRT, HRO, INGA, RPRD, CEND, PAID, FNS, HPA); man kia giu 6 ma (HRO, INGA, RPRD, CEND, PAID, FNS)",
                switchedFromListToLikeOldLineKept = "DOI TU LOC DANH SACH SANG LOC LIKE, DONG CU CON NGUYEN (port dong ACTIVE): dong //string ...= BuildClauseConditionList(and, ro.CusName, strCusNameList, |) BI COMMENT, dong active la BuildClauseConditionSingle(and, ro.CusName, like, @strCusNameList, strCusNameList, ref alParamsCoupleSql) => ten bien van la ...List nhung nay nhan MOT gia tri va so bang like => TEN NOI DOI (ho #850/#872). BuildClauseConditionSingle CO tham so hoa (@strCusNameList) nen khong injection",
                positiveAvoidsTwoTrapsOf860 = "AM TINH: man nay TRANH duoc dung hai bay cua #860/#862 â€” no loc va hien thi ro.PlateNo, ro.CusName, ro.FrameNo, ro.CusAddress LAY THANG TU Ser_RO, khong join sang Ser_Customer/ser_car => KHONG co join cam, KHONG lay bien so tu bang khach (phieu sua chua luu BAN SAO cac truong nay)",
                positiveLeftJoinModelCatalog = "AM TINH: left join [@strDBName_CommonCenter].[dbo].Ser_MST_Model => danh muc model tu DB TRUNG TAM (ho #853) nhung la LEFT JOIN nen KHONG mat dong khi model vang danh muc â€” DUNG",
                positiveCheckInDateParameterised = "AM TINH: strCheckInDate di qua BuildClause(..., @p, ref alParamsCoupleSql) => THAM SO HOA",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/source-tree-gap-measured", () => Results.Ok(new
        {
            corrects873 = "#874 SUA LAI #873: o do toi viet danh sach man can port dang thieu dung chung ay (168) dau viec â€” do la SUY RA tu con so lech danh muc, KHONG PHAI DO",
            threeFilterLayers = new[]
            {
                "(1) 168 ten chi-co-o-150 -> grep tung ten trong Program.cs: 72 DA CO TEN trong MiniHTC, 96 chua",
                "(2) trong 96 chua co: 46 la ban *Async, va 36 trong so do CO ban KHONG-Async DA PORT => chi la cap dong bo/bat dong bo cua cung mot nghiep vu",
                "(3) CON LAI THAT SU: 60",
            },
            correctNumberIs60Not168 = "Con so dung la 60, khong phai 168. Lech 2,8 lan",
            repeatsLesson362 = "Lap lai dung bai hoc #362 (do truoc khi viet) â€” va lan nay toi vi pham NGAY O VONG KE TIEP. Ghi lai de nho: con so LECH DANH MUC khong bang con so VIEC CON PHAI LAM; giua chung co it nhat BA TANG LOC",
            mostOf60IsParityNotNewScreens = new[]
            {
                "Ser_ROWarrantyReportHTC_*_New20230417 (7)", "Ser_RO_GetStatusList*_New20230220/23 (4)",
                "SerStockInGet_New20240115 / _WH_... / _New20230620", "SerStockOutSearch{,_WH}_New20240115",
                "SerStockOutCreate_New20240115", "SerStockBalanceQuantityGet_New20240115",
                "SerROStatusUpdatePaid_New20230220", "Ser_CustomerCareStatusUpdate_New20240530",
                "Ser_ROWarrantyReport_{Get,Update_V2}_New20230220", "SerWarrantyRepairRpt_New20230417",
                "Ser_InvReportRevenueRpt_New20230417", "Ser_InvReportTotalStockOutDetailRpt_New20230623",
            },
            genuinelyNewSubsystems = new[]
            {
                "Rpt_DMSSer_DealerNetPrice_{LastGet,PartGet,SendHMC}{,X,_Auto} (7)",
                "Rpt_DMSSer_PartsOrderDetail_{LastGet,PartGet,SendHMC}{,X,_Auto} (7)",
                "CreatFileDNPSendHMC + CreatFilePODSendHMC", "TST_Mst_Part_SyncPartInfo_DMSDealer{,Async}",
                "Ser_CampaignMarketing_GetSpecial", "Ser_Customer_Active", "Ser_Customer_GetAllDL",
                "Ser_RO_GetForStockOutOrder", "Ser_ROAttachment_UpdateFlagHMC",
                "Ser_ROWarrantyReportHTCDealer_GetWH", "Report_KPIGet_Real_WHX_New20221101",
            },
            previousRoundsDidReadThe150Tree = "AM TINH: phan da co (72/168) chung minh cac vong truoc DA doc cay 150 â€” OSVeloca_*, HCC_NoShow_*, CommonSignIn2026NC, CarSv_SerCarUpdate_Key*, UploadFileV2_ForRO, Ser_SupplierPayment_* deu da xuat hien trong Program.cs => KHONG phai chi doc cay laptop nhu #873 ngu y. Phat bieu dung la: hang doi lay tu cay laptop BO SOT 60 dau viec, chu khong phai ca 168",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/source-tree-function-gap", () => Results.Ok(new
        {
            method = "grep -rhoE ^[[:space:]]*public[[:space:]]+(DataSet|void|ArrayList|string|int|bool)[[:space:]]+[A-Za-z0-9_]+\\( tren TERP.BizCarSv cua CA HAI cay, rut ten, sort -u, roi comm",
            laptopV20FunctionCount = 2859,
            machine150FunctionCount = 3018,
            only150Count = 168,
            onlyLaptopCount = 9,
            only150ByPrefix = new[]
            {
                "Ser_* : 98 (lon nhat la dot _New20230220 khoang 13 ham: Ser_RO_Get_New20230220, Ser_RO_GetStatusList{,02}_..._New20230220, Ser_RO_Update_New20230220, Ser_RO_UpdateAmountFromMC_New20230220, kem ban _WH va ...GetClaimX; cong Ser_RO_GetWarranty_V2_New20230417, Ser_RO_UpdateMemberVoucher, Ser_SupplierPayment_{Get,Save,Appr}Async)",
                "OSVeloca_* : 15 (TOAN BO phan he dong bo sang he Veloca â€” ...Ser_RO_Get, ...Ser_Inv_StockIn/Out_*, ...UpdFlagSyncVeloca, kem hai ban _New20240606). Khop ghi chu da co: Veloca/iDealer chi o 150",
                "Rpt_DMSSer_* : hai cum gui HMC (DealerNetPrice va PartsOrderDetail: _LastGet, _PartGet, _SendHMC, ...X, ..._Auto) + Rpt_DMSSer_Warranty_MainPart..._New20230417",
                "Tang *Async gan nhu KHONG TON TAI tren laptop: Mst_DeliveryLocation_{Get,Add,Update,Delete}Async, Mst_{DeliveryForm,OrderComplainType,OrderComplainImageType}_GetAsync, Req_PartPrice_*Async, TST_Mst_*Async, Rpt_{SlowRotationParts,AbilitySupplyParts}{,_WH}Async, UploadFileV2_ForRO{,Async}",
                "CarSv_SerCarUpdate_Key{PlateNo,VIN}{,Async}, CarSv_Ser_CustomerCar_MBSCreate{,Async}, CommonSignIn2026NC, HCC_NoShow_CreateOS, CreatFile{DNP,POD}SendHMC, Report_KPI*_New20221101",
                "Blt_Bulletin_Get_byVin_New20221114 => THE HE THU TU cua byVin, bo sung cho #853 (o do liet ke 9 ham/4 bien the TREN CAY LAPTOP)",
            },
            onlyLaptop = new[]
            {
                "SerROStatusUpdatePaid_New20160628", "SerROStatusUpdatePaid_New20220926", "SerStockInGet_New20221013",
                "Ser_Order_Part_CreateTST", "Ser_Suggest_Price_Get", "Ser_Suggest_Price_SaveTST",
                "TST_Mst_Part_Bravo_Get", "Sync_HMC", "SequenceGetForPXNCC",
            },
            neitherTreeIsASubsetOfTheOther = "9 ham CHI CO tren laptop => bang chung cay laptop KHONG PHAI TAP CON cua cay 150: moi cay co thu cay kia khong co",
            consequenceForThisGrind = "HE QUA CHO CHINH DOT GRIND NAY (ghi thang, khong to hong): moi vong tu truoc toi nay deu CHON MAN TU CAY LAPTOP roi moi doi chieu 150. Voi 168 ham chi co o 150, DANH SACH MAN CAN PORT DANG THIEU dung chung ay dau viec â€” trong do co ca phan he Veloca va toan bo tang Async. Mau so `2800 KHONG bao gom chung. Tu nay khi lap hang doi phai quet CA HAI cay roi hop nhat, va ghi ro man thuoc CAY NAO",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/ro-status-name-copies", () => Results.Ok(new
        {
            retracts360Prediction = "#871 RUT LAI DU DOAN CUA CHINH #360: o do toi viet kha nang 21 ban da lech nhau la CAO. Nay DO THAT bang cach trich 22 dong sau moi site, rut chu ky when ro.Status in (...) then N(...) + nhanh else roi sort | uniq -c: laptop V20 cho 21/21 chu ky GIONG HET (1 nhom duy nhat), may 150 cho 31/31 GIONG HET (1 nhom duy nhat) => 0 BAN LECH. Du doan SAI",
            selfLesson = "BAI HOC TU SOI: cau kha nang ... la cao la SUY DOAN, trong khi luat cua chinh dot grind nay la DEM TRUOC. Lan nay chi phi dem chi la MOT VONG LAP SHELL",
            mainConclusionOf869Stands = "KET LUAN CHINH CUA #869 VAN NGUYEN: ham SQL dbo.ROStatus_GetStatusNameByCode KHONG NOI NAO GOI THAT â€” 0/21 tren laptop va 0/31 tren may 150; moi site deu la dong bi comment => no ky thuat van that (doi MOT trang thai = sua 21 hoac 31 cho), chi la HIEN TAI CHUNG CHUA LECH",
            laptopDistribution = new[] { "BizCarSv.WH.cs: 7", "BizCarSv.ZTemp.cs: 6", "BizCarSv.Service01.cs: 5", "BizCarSv.Service.Report.cs: 3", "TONG: 21 site / 4 file / 0 goi that" },
            machine150Distribution = new[] { "BizCarSv.WH.cs: 8", "BizCarSv.ZTemp.cs: 6", "BizCarSv.Service01.cs: 6", "BizCarSv.Service.RO.cs: 5", "BizCarSv.zzzzCode.cs: 3", "BizCarSv.Service.Report.cs: 3", "TONG: 31 site / 6 file / 0 goi that" },
            duplicationIsStillGrowing = "HAI CAY NGUON KHAC NHAU VE QUY MO NHAN BAN (bo sung #352): cay moi co THEM 10 ban sao va 2 FILE MOI mang khuon nay (Service.RO.cs, zzzzCode.cs) => NHAN BAN VAN DANG TIEP DIEN, khong phai di san dong bang",
            canonicalSignature = new[]
            {
                "CRE, PRT, HRO -> Cho sua", "INGA -> Dang sua", "RPRD -> Sua xong",
                "CEND -> Kiem tra cuoi cung", "PAID -> Thanh toan xong", "FNS -> Da giao xe",
                "REJ -> Lenh huy", "W4P, HPA, NORE -> Huy, Hen lai", "else -> Khong xac dinh",
            },
            miniUsesOneSharedMap = "MiniHTC dung DUNG MOT bang anh xa nay cho moi bao cao (da ap o #869/#870), KHONG chep lai",
        })).RequireAuthorization();

        // ===== đŸ”´ #5890 Sá»¬A `status` THĂ€NH DANH SĂCH NHIá»€U GIĂ TRá» cho `FrmReportROByDate` =====
        // MĂ n `FrmReportROByDate` (nguá»“n, `Views/Services/FrmReportROByDate.cs`) build `strStatusList` báº±ng
        // `Util.StretchListString` tá»« NHIá»€U checkbox cĂ¹ng lĂºc (vd tick "Chá» sá»­a"+"Äang sá»­a" â‡’ gá»­i Má»˜T DANH SĂCH
        // nhiá»u mĂ£ tráº¡ng thĂ¡i), vĂ  biz `Ser_RO_Sumary` lá»c `ro.Status IN (@list)` qua macro
        // `zzzzClauseWhere_strStatusList`. Route cÅ© chá»‰ so `x.Status == st` (Má»˜T giĂ¡ trá»‹) â‡’ khĂ´ng thá»ƒ tĂ¡i hiá»‡n
        // báº¥t ká»³ tá»• há»£p 2+ checkbox nĂ o â€” Ä‘Ă¢y má»›i lĂ  cĂ¡ch dĂ¹ng BĂŒNH THÆ¯á»œNG cá»§a mĂ n (má»™t checkbox "Chá» sá»­a" má»™t
        // mĂ¬nh Ä‘Ă£ cáº§n OR nhiá»u tráº¡ng thĂ¡i con). Sá»­a nháº­n `status` dáº¡ng CSV, lá»c báº±ng `.Contains()`.
        app.MapGet("/api/report/ro-summary", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? status) =>
        {
            var statusList = (status ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => fromDate == null || (x.CheckInDate != null && x.CheckInDate >= fromDate))
                // DUNG BIEN: < ToDate + 1 ngay (nguon dung <= ToDate nen mat ca ngay cuoi)
                .Where(x => toDate == null || (x.CheckInDate != null && x.CheckInDate < toDate!.Value.AddDays(1)))
                .Where(x => statusList.Count == 0 || statusList.Contains(x.Status))
                .Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusRequest, x.CheckInDate, x.Km, x.Status, x.Vin })
                .ToListAsync();
            var ids = ros.Select(x => x.Id).ToList();
            var partRows = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.UnitPrice, x.NeedQty, x.Factor, x.Vat }).ToListAsync();
            var serRows = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Price, x.Factor, x.Vat }).ToListAsync();
            var partSum = partRows.GroupBy(x => x.RoId).ToDictionary(g => g.Key,
                g => g.Sum(x => x.UnitPrice * x.NeedQty * (x.Factor == 0m ? 1m : x.Factor) * (1m + x.Vat * 0.01m)));
            var serSum = serRows.GroupBy(x => x.RoId).ToDictionary(g => g.Key,
                g => g.Sum(x => x.Price * (x.Factor == 0m ? 1m : x.Factor) * (1m + x.Vat * 0.01m)));
            var statusText = new Dictionary<string, string>
            {
                ["Created"] = "Chá» sá»­a", ["HasRO"] = "Chá» sá»­a", ["InGarage"] = "Äang sá»­a",
                ["Repaired"] = "Sá»­a xong", ["CheckEnd"] = "Kiá»ƒm tra cuá»‘i cĂ¹ng", ["Paid"] = "Thanh toĂ¡n xong",
                ["Finished"] = "ÄĂ£ giao xe", ["Rejected"] = "Lá»‡nh há»§y",
            };
            var items = ros.Select(r => new
            {
                roNo = r.RONo, plateNo = r.LicensePlate, r.CusRequest, r.CheckInDate, r.Km, r.Vin,
                roStatus = r.Status,
                statusName = statusText.TryGetValue(r.Status, out var sn) ? sn : "KhĂ´ng xĂ¡c Ä‘á»‹nh",
                revenue = (partSum.TryGetValue(r.Id, out var pv) ? pv : 0m) + (serSum.TryGetValue(r.Id, out var sv) ? sv : 0m),
            }).OrderByDescending(x => x.CheckInDate).ToList();
            return Results.Ok(new
            {
                fromDate, toDate, status = statusList.Count > 0 ? statusList : null,
                count = items.Count, totalRevenue = items.Sum(x => x.revenue), items,
                positiveDateFilterIsSargable = "#870 AM TINH: AND ro.CheckInDate >= @FromDate AND ro.CheckInDate <= @ToDate â€” KHONG datediff(day, ..., ro.CheckInDate) => SQL Server DUNG DUOC INDEX tren CheckInDate. Trai han #860/#861/#862/#868/#869 deu boc cot trong datediff",
                butUpperBoundLosesLastDay = "NHUNG <= @ToDate TREN COT DATETIME => MAT NGAY CUOI (luat #415): CheckInDate la datetime, @ToDate bake dang yyyy-MM-dd nen so sanh thanh <= ngay-do 00:00:00 => MOI PHIEU tiep nhan trong NGAY CUOI bi loai khoi bao cao. Viet dung la < dateadd(day, 1, @ToDate). Ham nay DUNG VE INDEX nhung SAI VE BIEN, con cac ham datediff kia SAI VE INDEX nhung DUNG VE BIEN (vi datediff(day,...) cat phan gio) => KHONG ham nao trong file lam dung CA HAI",
                datesStillBaked = "@FromDate/@ToDate van BAKE TRONG NHAY qua StringUtils.Replace => INJECTION (ho #846)",
                vatDivisionThirdCaseWithFileCount = "VAT/100 â€” CA THU BA TRONG FILE. Dem toan BizCarSv.Service.Report.cs: VAT/100 = 9 cho, VAT*0.01 = 35 cho (GIONG HET tren may 150) => cach viet DUNG ap dao 35:9 nhung 9 cho VAN AM THAM MAT THUE neu cot VAT kieu nguyen. Ba ham dung /100: #860, #867, day; ba ham dung *0.01: #861, #868, #869",
                columnNameLies = "TEN COT NOI DOI: , Ro.RoNo as SoPhieuThanhToan â€” cot So phieu thanh toan thuc ra la SO PHIEU SUA CHUA. Va ngay dong dau da co LS-+ro.RONo RONo => CUNG MOT GIA TRI xuat hien HAI LAN duoi HAI TEN, mot ban co tien to LS- mot ban khong => nguoi dung doi chieu hai cot se thay khac nhau",
                carTableJoinedTwiceWithDifferentKeys = "BANG Ser_Car DUOC JOIN HAI LAN VOI HAI BO KHOA KHAC NHAU: o #tbl_ro dung inner join ser_car car on ro.CarID=car.CarID and ro.CusID=car.CusID and ro.DealerCode=car.DealerCode (BO BA); o cau chinh dung left join Ser_Car scar on ro.CarID = scar.CarID (CHI CarID) => neu CarID khong duy nhat xuyen dai ly thi lan join thu hai NO DONG, va cac cot scar_*, smm_*, TradeMarkNameModel co the thuoc CHIEC XE CUA DAI LY KHAC",
                concatWithoutIsnull = "NOI CHUOI KHONG ISNULL: (tm.TradeMarkName + chuoi - + smm.ModelName) as TradeMarkNameModel => NULL o MOT ve lam CA CHUOI thanh NULL => xe thieu nhan hieu HOAC thieu model ra O TRONG thay vi hien phan con co. Hai left join ngay tren do CO Y cho phep NULL, roi dong nay PHA y do",
                modelCatalogFromCentralDb = "left join [@strDBName_CommonCenter].[dbo].Ser_MST_Model => danh muc model doc tu DB TRUNG TAM (ho #853)",
                positiveCaseElseAndSecondCopy = "AM TINH: case trang thai CO else, va day la BAN SAO THU HAI cua bang anh xa da dem o #869 (21 ban); chu thich -------issue 1040 cho biet vi sao ROStatus_GetStatusNameByCode bi comment o cho nay",
                positiveLeftJoinTotalsAndActiveLines = "AM TINH: hai left join vao bang tam tong tien + IsNull(..., 0) => phieu khong co dong van ra Revenue = 0 (DUNG). Va khoi tinh Revenue bang TRUY VAN CON nam ngay do nhung DA BI COMMENT; ban ACTIVE dung bang tam => port dong ACTIVE",
                twoMachinesVerified870 = "md5 chuan hoa b23eaa7d KHOP may 150; so dem VAT/100 = 9 va VAT*0.01 = 35 cung khop hai may",
            });
        }).RequireAuthorization();

        app.MapGet("/api/report/ro-service-statistic", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? status) =>
        {
            var st = (status ?? "").Trim();
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => fromDate == null || (x.CheckInDate != null && x.CheckInDate >= fromDate))
                .Where(x => toDate == null || (x.CheckInDate != null && x.CheckInDate < toDate!.Value.AddDays(1)))
                .Where(x => st.Length == 0 || x.Status == st)
                .Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CheckInDate, x.Status })
                .ToListAsync();
            var ids = ros.Select(x => x.Id).ToList();
            var roMap = ros.ToDictionary(x => x.Id, x => x);
            var items = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.SerCode, x.SerName, x.Price, x.Factor, x.Vat }).ToListAsync();
            var catalog = (await db.Masters.Where(x => x.OrgId == t.OrgId && x.Category == "Ser_Mst_Service")
                .Select(x => x.Code).ToListAsync()).ToHashSet();
            var rows = items.Select(i =>
            {
                var ro = roMap[i.RoId];
                var f = i.Factor == 0m ? 1m : i.Factor;
                var baseAmt = f * i.Price;
                return new
                {
                    roNo = ro.RONo, plateNo = ro.LicensePlate, ro.CheckInDate,
                    i.SerCode, i.SerName, factor = f, price = i.Price, vat = i.Vat,
                    amount = baseAmt + baseAmt * i.Vat * 0.01m,
                    roStatus = ro.Status,
                    inCatalog = catalog.Count == 0 || catalog.Contains(i.SerCode),
                };
            }).OrderBy(x => x.roNo).ToList();
            return Results.Ok(new
            {
                fromDate, toDate, status = st.Length > 0 ? st : null,
                count = rows.Count, totalAmount = rows.Sum(x => x.amount),
                rowsSourceWouldDrop = rows.Count(x => !x.inCatalog), items = rows,
                sourceStatusNameFunctionIsCommentedEverywhere = "#869: trong bao cao nay --, dbo.ROStatus_GetStatusNameByCode(ro.Status) StatusName BI COMMENT, thay bang mot case ... end StatusName viet thang. Dem ca TERP.BizCarSv: ten ham ay xuat hien 21 LAN va CA 21 LAN deu nam tren dong BI COMMENT, 0 lan duoc goi that => tang CO mot ham SQL chuan hoa ten trang thai nhung KHONG NOI NAO DUNG; moi bao cao TU CHEP mot bang anh xa case rieng => 21 BAN SAO cua cung mot tri thuc nghiep vu. Them/doi MOT trang thai phai sua 21 CHO, va khong gi bao dam 21 ban ay giong nhau. Day la luat #358 ap o QUY MO CA TANG, va no DO DUOC",
                positiveCaseHasElse = "AM TINH: case o day CO else N(Khong xac dinh) => ma la van ra chu, khong ra NULL. Trai han #837 (SerCampaign_ListCustomerGet) noi case KHONG co else nen ma ngoai {1,2,3} ra NULL => MAU DUNG cho viec anh xa trang thai la ham nay",
                statusMapFromSource = new[]
                {
                    "CRE, PRT, HRO -> Cho sua", "INGA -> Dang sua", "RPRD -> Sua xong",
                    "CEND -> Kiem tra cuoi cung", "PAID -> Thanh toan xong (chu thich ----Issue 981)",
                    "FNS -> Da giao xe", "REJ -> Lenh huy", "W4P, HPA, NORE -> Huy, Hen lai", "else -> Khong xac dinh",
                },
                confirmsNoreIsCancelHere = "XAC NHAN #862: NORE o day duoc gop vao nhom HUY, dung nhu hang Cancel = W4P,HPA,NORE => cung mot ma NORE nay da thay BA cach doi xu: trang thai rieng (#862 Ser_RO_Sumary_NotResponding), nhom huy (day + hang Cancel), va BI LOAI khoi danh sach den (Program.cs:25983)",
                whVersionDiffersOnlyByMissingDrop = "AM TINH + rui ro co dieu kien: diff chuan hoa (bo hoa/thuong) Ser_RO_Statistic_Service vs Ser_RO_Statistic_Service_WH (WH.cs:10820, md5 34549d8d) khac DUY NHAT o ten ham/ma loi, _dbDealer vs _dbWH, VA mot khoi: ban thuong co ---- Clear For Debug: + drop table #tbl_Ser_RO; con ban _WH KHONG co. #temp song theo PHIEN; ADO.NET pooling thuong gui sp_reset_connection khi tra ket noi ve pool nen no DUOC DON â€” nhung neu cung MOT ket noi dang mo chay lo nay HAI LAN (vi du trong cung mot transaction) thi lan thu hai gap There is already an object named #tbl_Ser_RO. Ghi la RUI RO CO DIEU KIEN, khong phai loi chac chan",
                notAllWhPairsDiffer = "THONG TIN NGUOC dang gia: Rpt_Correct_Repair_Rate vs _WH co BA khac biet nghiep vu (da ghi truoc do), con cap nay KHONG co khac biet nghiep vu nao => KHONG phai cap _WH nao cung lech; phai DIFF TUNG CAP",
                fourChecksOf359 = "BON PHEP KIEM BAT BUOC cua #359: (1) THUE: ...*isnull(si.VAT,0)*0.01 => DUNG, khong chia nguyen; (2) SO LUONG: isnull(si.Factor,0)*isnull(si.Price,0) â€” KHONG nhan Quantity (giong #860/#868 cho dich vu); (3) LOC NGAY: @FromDate/@ToDate BAKE TRONG NHAY + datediff tren cot => injection + non-sargable; (4) LOC DAI LY: BuildClauseConditionList(and, ro.DealerCode, strDealerCodeList, |) => DANH SACH, on. Hai dung hai sai â€” KHONG giong bat ky ham nao da doc trong cung file, dung nhu #359 du bao",
                innerJoinServiceCatalog = "INNER JOIN Ser_Mst_Service ss => dich vu bi xoa khoi danh muc lam MAT DONG (#410), nhu #861/#867. Mini dem rowsSourceWouldDrop thay vi cat dong",
                hardcodedPrefix869 = "LS- + ro.RONO AS RONO â€” tien to cung, lap lai #860/#861/#862",
                twoMachinesVerified869 = "md5 chuan hoa 4adab057 KHOP may 150",
            });
        }).RequireAuthorization();

        app.MapGet("/api/report/ro-profit", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate) =>
        {
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => fromDate == null || (x.CheckInDate != null && x.CheckInDate >= fromDate))
                .Where(x => toDate == null || (x.CheckInDate != null && x.CheckInDate < toDate!.Value.AddDays(1)))
                .Where(x => x.Status == "Finished" || x.Status == "Paid")
                .Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusName, x.CusRequest, x.CheckInDate })
                .ToListAsync();
            var ids = ros.Select(x => x.Id).ToList();
            var ser = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Price, x.Factor, x.Vat }).ToListAsync();
            var part = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.UnitPrice, x.NeedQty, x.Factor, x.Vat }).ToListAsync();
            var mccFifo = await db.Masters.AnyAsync(m => m.OrgId == t.OrgId && m.Category == "Mst_Param"
                && m.Code == "MCC" && m.Name == "FIFO");
            var serSum = ser.GroupBy(x => x.RoId).ToDictionary(g => g.Key,
                g => g.Sum(x => x.Price * (x.Factor == 0m ? 1m : x.Factor) * (1m + x.Vat * 0.01m)));
            var partSum = part.GroupBy(x => x.RoId).ToDictionary(g => g.Key,
                g => g.Sum(x => x.UnitPrice * x.NeedQty * (x.Factor == 0m ? 1m : x.Factor) * (1m + x.Vat * 0.01m)));
            var items = ros.Select(r => new
            {
                roNo = r.RONo, plateNo = r.LicensePlate, r.CusName, r.CusRequest, r.CheckInDate,
                serPrice = serSum.TryGetValue(r.Id, out var sv) ? sv : 0m,
                partOut = partSum.TryGetValue(r.Id, out var pv) ? pv : 0m,
            }).ToList();
            return Results.Ok(new
            {
                fromDate, toDate, costMethodIsFifo = mccFifo,
                count = items.Count, items,
                costSideNotModelled = "Mini chua mo hinh hoa chuoi Ser_Inv_StockOutOrder + StockOutDetail + PartInstance + StockInDetail nen KHONG tinh PartIn â€” tra ve doanh thu (serPrice, partOut) va co costMethodIsFifo de biet nguon co tinh gia von hay khong",
                sourceCostIsZeroWhenNotFifo = "#868 GIA VON = 0 KHI DAI LY KHONG DUNG FIFO: case when (select paramvalue from mst_param where dealercode=@DealerCode and paramcode=MCC and paramtype=MCC) = FIFO then isnull(sidd.Price, 0) Else (chuoi 0) -- isnull(dbo.GetAverageCost(@DealerCode, sidd.PartID, isnull(spp.StockOutDateTime, spp.StockOutTime)), 0). Nhanh Else tra chuoi 0 con loi goi GetAverageCost â€” thu THUC SU tinh gia von binh quan â€” DANG BI COMMENT. Port dong ACTIVE => dai ly cau hinh phuong phap BINH QUAN co GIA VON PHU TUNG = 0 => Profit = TOAN BO doanh thu. Mot dong comment quyet dinh toan bo con so lai/lo",
                sourceElseReturnsStringInNumericCase = "Else chuoi 0 con la CHUOI trong bieu thuc so (then isnull(sidd.Price,0) la numeric) => case tra kieu hon hop, SQL Server phai ep kieu",
                sumCostIsZeroButStillInFormula = "SumCost LA HANG SO 0 NHUNG VAN NAM TRONG CONG THUC: , 0 SumCost roi (SerPrice + PartOut - PartIn - SumCost) Profit => PHEP TRU VO NGHIA. Khac #867 o cho: o do SumCost chi la cot thua; o day no THAM GIA cong thuc lai nen nguoi doc tuong gia von da duoc tru HAI LAN (PartIn va SumCost) trong khi thuc te chi MOT",
                vatIsCorrectHereUnlikeSibling = "AM TINH: ca ba cho deu dung VAT*0.01 (dich vu, phu tung ra, phu tung vao) => DUNG. Trong CUNG MOT HO Ser_RO_ReportResult_Revenue_*: anh em _ByEngineer (#867) dung VAT/100 (CHIA NGUYEN, MAT THUE) con _ByRO (day) dung *0.01 => hai bao cao cung ho, cung file, HAI CONG THUC THUE KHAC NHAU => so lieu khong the doi chieu",
                serviceMissesQuantityAgain = "DICH VU KHONG NHAN SO LUONG, PHU TUNG THI CO â€” lap lai dung bat doi xung cua #860: dich vu Price*Factor*(...) THIEU Quantity; phu tung co ROPAQuantity / SOQuantity",
                bakesDealerCodeAndOnlyOneDealer = "BAKE @DealerCode TRONG NHAY (4 cho) cung @FromDate/@ToDate => INJECTION (ho #846/#860); va datediff(day, ..., ro.PaidCreatedDate) => NON-SARGABLE. Khac _ByEngineer (#867) dung BuildClause(and, ro.DealerCode, strDealerCodeList, @p, ...) â€” DANH SACH va THAM SO HOA => HAI ANH EM, HAI KIEU LOC DAI LY: mot cai nhan NHIEU dai ly an toan, mot cai nhan MOT dai ly bang cach nhung chuoi",
                statusLiteralAndJoinWithoutLocation = "and so.Status = chuoi 3 literal (Ser_Inv_StockOut.Finished = 3 co san hang) â€” lap lai #865. Va inner join Ser_ROPartItems ropa on spp.Roid = ropa.Roid and spp.Partid = ropa.Partid KHONG noi LocationID trong khi cac join lan can deu co => cung phu tung o NHIEU VI TRI co the NO DONG o #tbl_partOut",
                sourceIssueCommentOnStatusSet = "AM TINH: chu thich nghiep vu co that trong nguon â€” and ro.Status in (FNS, PAID) ---- issue 980 - bao cao ket qua kinh doanh hien thi nhung bao gia Thanh toan xong, da giao xe => tap trang thai GIONG _ByEngineer, KHAC Ser_RO_Sumary_Revenue (#860, chi FNS)",
                twoMachinesVerified868 = "md5 chuan hoa e7b37b93 KHOP may 150",
            });
        }).RequireAuthorization();

        app.MapGet("/api/report/revenue-by-engineer", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, DateTime? fromDatePaid, DateTime? toDatePaid, string? engineerNo) =>
        {
            var eng = (engineerNo ?? "").Trim();
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => fromDate == null || (x.CheckInDate != null && x.CheckInDate >= fromDate))
                .Where(x => toDate == null || (x.CheckInDate != null && x.CheckInDate < toDate!.Value.AddDays(1)))
                // #867-fix: nguon BuildClause CA HAI cua so ro.CheckInDate VA ro.PaidCreatedDate (dong 55787) â€”
                // ban truoc chi loc CheckInDate, thieu han cua so PaidCreatedDate cua form (dateEdit1/dateEdit2).
                .Where(x => fromDatePaid == null || (x.PaidCreatedDate != null && x.PaidCreatedDate >= fromDatePaid))
                .Where(x => toDatePaid == null || (x.PaidCreatedDate != null && x.PaidCreatedDate < toDatePaid!.Value.AddDays(1)))
                .Where(x => x.Status == "Finished" || x.Status == "Paid")
                .Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusName, x.CusRequest, x.CheckInDate, x.PaidCreatedDate })
                .ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();
            var roMap = ros.ToDictionary(x => x.Id, x => x);
            var items = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.Id, x.RoId, x.SerCode, x.SerName, x.Price, x.Factor, x.Vat }).ToListAsync();
            var itemIds = items.Select(x => x.Id).ToList();
            var links = await db.RoServiceItemEngineers
                .Where(x => x.OrgId == t.OrgId && itemIds.Contains(x.RoServiceItemId))
                .Select(x => new { x.RoServiceItemId, x.EngineerNo }).ToListAsync();
            var byItem = links.GroupBy(x => x.RoServiceItemId).ToDictionary(g => g.Key, g => g.Select(x => x.EngineerNo).ToList());
            var rows = new List<object>();
            var distinctWouldSwallow = 0;
            var seen = new HashSet<string>();
            foreach (var it in items)
            {
                var ro = roMap[it.RoId];
                var f = it.Factor == 0m ? 1m : it.Factor;
                var priceAfterVat = it.Price * f * (1m + it.Vat / 100m);   // decimal, KHONG chia nguyen
                var engs = byItem.TryGetValue(it.Id, out var e) ? e : new List<string>();
                if (engs.Count == 0) engs = new List<string> { "" };       // KHONG cat dong nhu inner join cua nguon
                var share = priceAfterVat / engs.Count;                    // CHIA cho so KTV â€” nguon KHONG chia
                foreach (var en in engs)
                {
                    if (eng.Length > 0 && en != eng) continue;
                    // Dem xem distinct cua nguon se nuot bao nhieu dong (moi cot giong het nhau).
                    var key = string.Join("|", ro.RONo, ro.LicensePlate, it.SerName, it.Price, priceAfterVat, it.Vat, en);
                    if (!seen.Add(key)) distinctWouldSwallow++;
                    rows.Add(new
                    {
                        roNo = ro.RONo, plateNo = ro.LicensePlate, ro.CusName, ro.CusRequest, ro.CheckInDate, ro.PaidCreatedDate,
                        serCode = it.SerCode, serName = it.SerName,
                        price = it.Price, vat = it.Vat, priceAfterVat,
                        engineerNo = en, engineerCount = engs.Count, revenueShare = share,
                    });
                }
            }
            return Results.Ok(new
            {
                fromDate, toDate, fromDatePaid, toDatePaid, engineerNo = eng.Length > 0 ? eng : null,
                count = rows.Count, rowsSourceDistinctWouldSwallow = distinctWouldSwallow, items = rows,
                sourceDistinctSwallowsRealRows = "#867: select DISTINCT tren bao cao TIEN â€” mot phieu co HAI hang muc dich vu giong het nhau (cung dich vu, cung gia, cung KTV â€” chuyen binh thuong khi lam lai) se bi distinct GOP THANH MOT DONG => MAT DOANH THU, im lang. distinct o day ro rang dung de CHUA CHAY viec no dong do chuoi inner join, nhung no chua bang cach XOA CA DONG THAT",
                sourceMultipliesRowsByEngineerWithoutSplitting = "NO DONG THEO SO KTV, VA TIEN KHONG DUOC CHIA: INNER JOIN Ser_ROServiceItemsEngineer srie ON srie.ItemID = sri.ItemID AND srie.SerID = sri.SerID AND srie.ROID = sri.ROID roi INNER JOIN Ser_Engineer se ON se.EngineerID = srie.EngineerID => mot hang muc do N ky thuat vien cung lam ra N DONG, moi dong mang NGUYEN PriceAfterVAT; distinct KHONG cuu duoc vi se.EngineerName khac nhau => ai sum(PriceAfterVAT) se cong GAP N LAN. Mini chia tien theo so KTV (revenueShare)",
                integerDivisionSecondCaseSameFile = "sri.VAT/100 â€” CHIA NGUYEN, CA THU HAI TRONG CUNG FILE: trong Service.Report.cs nay da co /100 o Ser_RO_Sumary_Revenue (#860) va o day; *0.01 (DUNG) o Ser_RO_Statistic_Part (#861) => HAI SAI, MOT DUNG, CUNG MOT FILE",
                sumCostIsHardcodedZero = "COT CHI PHI LA HANG SO 0: , 0 SumCost â€” bao cao ten ReportResult (ket qua) co cot SumCost nhung LUON BANG 0 => moi phep lai = doanh thu tru chi phi dua tren cot nay cho ra LAI = DOANH THU. Cot CHUA DUOC CAI DAT nhung van xuat hien trong ket qua nhu the co nghia",
                twoRevenueReportsTwoStatusSets = "HAI BAO CAO DOANH THU, HAI TAP TRANG THAI KHAC NHAU: day dung and ro.Status in (FNS, PAID) con #860 Ser_RO_Sumary_Revenue dung and ro.status = FNS => cung goi la doanh thu nhung TAP PHIEU KHAC NHAU nen hai bao cao KHONG BAO GIO KHOP TONG, va khong gi trong ten hay tham so noi cho nguoi dung biet. Ca hai deu dung LITERAL, khong dung hang",
                positiveDatesAreParameterised = "AM TINH â€” HAM NAY LAM DUNG viec loc ngay: BuildClause(and, ro.CheckInDate, strDateCheckInConditonList, @p, ref alParamsCoupleSql) va tuong tu cho ro.PaidCreatedDate, ro.DealerCode => KHONG co @FromDate trong nhay, KHONG datediff tren cot => khong injection, khong non-sargable. Khi can mau dung cho viec LOC NGAY thi dung HAM NAY; cho THUE va BIEN SO thi dung #861",
                positivePlateFromCarTable = "AM TINH: bien so lay car.PlateNo tu bang XE, va inner join ser_car o day CO DUNG COT => khong phai join cam nhu #860/#862",
                innerJoinServiceCatalogLosesRows = "INNER JOIN Ser_MST_Service sms â€” join danh muc => hang muc co SerID da bi xoa khoi danh muc BIEN MAT khoi bao cao (#410), dung nhu #861 voi Ser_Mst_Part",
                twoMachinesVerified867 = "md5 chuan hoa KHOP may 150: _ByEngineer 24422406, _ByRO e7b37b93",
            });
        }).RequireAuthorization();

        app.MapGet("/api/report/ro-part-statistic", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? partCode) =>
        {
            var pc = (partCode ?? "").Trim();
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => fromDate == null || (x.CheckInDate != null && x.CheckInDate >= fromDate))
                .Where(x => toDate == null || (x.CheckInDate != null && x.CheckInDate < toDate!.Value.AddDays(1)))
                .Select(x => new { x.Id, x.RONo, x.CheckInDate, x.LicensePlate, x.CusName })
                .ToListAsync();
            var ids = ros.Select(x => x.Id).ToList();
            var roMap = ros.ToDictionary(x => x.Id, x => x);
            var lines = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Where(x => pc.Length == 0 || x.PartCode == pc)
                .Select(x => new { x.RoId, x.PartCode, x.PartName, x.NeedQty, x.UnitPrice, x.Factor, x.Vat })
                .ToListAsync();
            var catalog = (await db.ServiceParts.Where(x => x.OrgId == t.OrgId)
                .Select(x => x.PartCode).ToListAsync()).ToHashSet();
            var items = lines.Select(l =>
            {
                var ro = roMap[l.RoId];
                var f = l.Factor == 0m ? 1m : l.Factor;
                // Giu DUNG cach tinh cua nguon: base + base * VAT * 0.01 (KHONG chia nguyen).
                var base_ = f * l.UnitPrice * l.NeedQty;
                return new
                {
                    roNo = ro.RONo, ro.CheckInDate,
                    plateNo = ro.LicensePlate,      // tu bang XE/phieu, giong nguon (car.PlateNo)
                    ro.CusName,
                    l.PartCode, l.PartName,
                    quantity = l.NeedQty,           // NGUON KHONG TRA VE cot nay
                    factor = f, price = l.UnitPrice, vat = l.Vat,
                    amount = base_ + base_ * l.Vat * 0.01m,
                    inCatalog = catalog.Contains(l.PartCode),
                };
            }).OrderBy(x => x.roNo).ToList();
            return Results.Ok(new
            {
                fromDate, toDate, partCode = pc.Length > 0 ? pc : null,
                count = items.Count, totalAmount = items.Sum(x => x.amount),
                rowsSourceWouldDrop = items.Count(x => !x.inCatalog),
                items,
                thisIsTheCorrectExampleForTwoTraps = "#861 AM TINH â€” HAM LAM DUNG HAI THU MA #860 LAM SAI, va no NAM CUNG FILE: (1) THUE: ... + (isnull(si.Factor,0)*isnull(si.Price,0)*isnull(si.Quantity,0)*isnull(si.VAT,0)*0.01) â€” nhan 0.01 (literal thap phan) thay vi VAT/100 => KHONG dinh chia nguyen (#408), trong khi Ser_RO_Sumary_Revenue (#860) cach do `200 dong viet (1+VAT/100); (2) BIEN SO: car.PlateNo lay tu bang XE, dung chiec xe trong phieu, con #860 lay cus.PlateNo tu bang KHACH. Khi can mau dung cho hai bay ay, dung HAM NAY lam moc",
                sourceUsesNolockEverywhere = "with(nolock) o MOI BANG: bay tham chieu bang trong ham deu co, CA FILE co 61 cho => doc ban (dirty read): thong ke co the dem ca dong CHUA COMMIT va bo sot/dem trung dong dang bi page-split. Voi bao cao TIEN thi day la rui ro that. Doi chieu #860 trong CUNG FILE lai dung --//[mylock] => HAI BAO CAO, HAI KY LUAT KHOA DOI LAP (bo sung #850 noi tron nolock va mylock trong CUNG MOT LO LENH)",
                innerJoinCatalogLosesRows = "INNER JOIN Ser_ROPartItems si on tsr.ROID = si.ROID roi INNER JOIN Ser_Mst_Part ss on si.PartID = ss.PartID => dong phu tung co PartID KHONG CON trong danh muc (da xoa â€” ma Ser_MST_PartGroup_Delete o #839 xoa KHONG kiem rang buoc) se BIEN MAT khoi thong ke. Day la bao cao THONG KE PHU TUNG nen mat dong = SAI TONG, khong chi thieu thong tin. Mini dem rowsSourceWouldDrop thay vi cat dong",
                quantityUsedButNotReturned = "Quantity duoc dung de TINH TIEN nhung KHONG duoc tra ve: danh sach cot co si.PartID, si.Factor, si.Price, si.VAT, ss.PartCode, ss.VieName, Amount â€” KHONG co si.Quantity du Quantity nam trong cong thuc Amount => nguoi dung thay TIEN ma khong thay SO LUONG nen khong tu kiem duoc. Mini tra them quantity",
                repeatsTwoBugsOf860 = "lap lai hai loi cua #860: (nhay)@FromDate(nhay) va (nhay)@ToDate(nhay) BAKE TRONG NHAY qua StringUtils.Replace (injection) va datediff(day, ..., ro.CheckInDate) dat HAM LEN COT (non-sargable); cung voi tien to cung LS- + ro.RONO AS RONO",
                joinKeywordInconsistent = "AM TINH: JOIN Ser_Car viet thieu chu INNER trong khi cac join khac ghi du â€” TUONG DUONG ve ngu nghia, chi la khong nhat quan; ghi de khoi ai do tuong la LEFT",
                twoMachinesVerified861 = "md5 chuan hoa KHOP may 150: Ser_RO_Statistic_Part 3a905f13, Ser_RO_Statistic_Service 4adab057; so luong with(nolock) trong file cung la 61",
            });
        }).RequireAuthorization();

        app.MapGet("/api/report/ro-revenue-summary", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, string? status) =>
        {
            var st = string.IsNullOrWhiteSpace(status) ? "Finished" : status!;
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => fromDate == null || (x.CheckInDate != null && x.CheckInDate >= fromDate))
                .Where(x => toDate == null || (x.CheckInDate != null && x.CheckInDate < toDate!.Value.AddDays(1)))
                .Where(x => x.Status == st)
                .Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusName, x.CusRequest, x.CheckInDate, x.CreatedAt })
                .ToListAsync();
            var ids = ros.Select(x => x.Id).ToList();
            var partRows = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.UnitPrice, x.NeedQty, x.Factor, x.Vat }).ToListAsync();
            var serRows = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && ids.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Price, x.Factor, x.Vat }).ToListAsync();
            // decimal: KHONG chia nguyen nhu nguon (VAT/100 trong T-SQL).
            var partSum = partRows.GroupBy(x => x.RoId).ToDictionary(g => g.Key,
                g => g.Sum(x => x.UnitPrice * x.NeedQty * (x.Factor == 0m ? 1m : x.Factor) * (1m + x.Vat / 100m)));
            var serSum = serRows.GroupBy(x => x.RoId).ToDictionary(g => g.Key,
                g => g.Sum(x => x.Price * (x.Factor == 0m ? 1m : x.Factor) * (1m + x.Vat / 100m)));
            var items = ros.Select(r => new
            {
                roNo = r.RONo,
                plateNo = r.LicensePlate,          // tu PHIEU, khong phai tu bang khach hang
                r.CusName, r.CusRequest, r.CheckInDate, createdDate = r.CreatedAt,
                partTotal = partSum.TryGetValue(r.Id, out var pv) ? pv : 0m,
                serviceTotal = serSum.TryGetValue(r.Id, out var sv) ? sv : 0m,
                revenue = (partSum.TryGetValue(r.Id, out var pv2) ? pv2 : 0m) + (serSum.TryGetValue(r.Id, out var sv2) ? sv2 : 0m),
            }).OrderByDescending(x => x.CheckInDate).ToList();
            return Results.Ok(new
            {
                fromDate, toDate, status = st, dealerCode,
                count = items.Count, totalRevenue = items.Sum(x => x.revenue), items,
                sourceIntegerDivisionEatsVat = "#860 (luat #408): nguon tinh sum(Price*Quantity*Factor*(1+VAT/100)) cho phu tung va sum(Price*Factor*(1+VAT/100)) cho dich vu. Neu cot VAT la KIEU NGUYEN (int/tinyint â€” rat thuong gap vi luu 10 nghia la 10%) thi VAT/100 = 10/100 = 0 trong T-SQL => (1+0) = 1 => DOANH THU BAO CAO KHONG CO THUE, va khong mot canh bao nao. Chi khi VAT la decimal/float thi cong thuc moi dung. Mini tinh bang decimal",
                serviceMissesQuantity = "DICH VU KHONG NHAN SO LUONG, PHU TUNG THI CO: phu tung Price*Quantity*Factor*(1+VAT/100) con dich vu Price*Factor*(1+VAT/100) â€” THIEU Quantity => mot hang muc dich vu lam NHIEU LAN tren cung phieu chi duoc tinh MOT LAN vao doanh thu. Co the la CO Y (cong tinh theo lan) nhung hai cong thuc nam canh nhau, cung mot khuon, chi khac dung mot thua so => ghi lai de nguoi sau khong sua nham chieu",
                sourceBakesDatesIntoSql = "NGAY NHUNG THANG VAO SQL TRONG DAU NHAY (cung ho #846, bake thuan): and datediff(day, convert(datetime, (nhay)@FromDate(nhay), 20), ro.CheckInDate) >= 0 va tuong tu cho @ToDate; cuoi ham StringUtils.Replace(strSqlGetData, ..., @FromDate, strFromDate, @ToDate, strToDate) => KHONG phai tham so, hai moc ngay do client gui bi Replace vao GIUA CAP NHAY DON => BE MAT SQL INJECTION",
                sourceFilterIsNonSargable = "datediff(day, ..., ro.CheckInDate) dat HAM LEN COT => NON-SARGABLE: SQL Server khong dung duoc index tren CheckInDate, phai quet toan bang Ser_RO. Viet dung la ro.CheckInDate >= @From and ro.CheckInDate < dateadd(day,1,@To) â€” chinh la cach Mini lam",
                plateNoComesFromCustomerNotCar = "BIEN SO LAY TU BANG KHACH HANG: select ..., cus.PlateNo, cus.CusName ... voi inner join Ser_Customer cus on cus.CusID = ro.CusID, trong khi bang xe CO duoc join (inner join ser_car car on ro.carID = car.CarID and ro.CusID = car.CusID and ro.DealerCode = car.DealerCode) nhung KHONG MOT COT NAO cua car duoc dung. Hai kha nang, ca hai deu dang ghi: (1) Ser_Customer CO cot PlateNo => do la bien CUA KHACH, khong phai bien cua chiec xe trong phieu => khach nhieu xe se ra SAI BIEN; (2) Ser_Customer KHONG co cot ay => cau loi Invalid column name. cus.PlateNo chi xuat hien 2 lan trong ca tang nen khong phai cach viet pho bien. Mini lay tu PHIEU (RepairOrder.LicensePlate)",
                silentInnerJoinOnCar = "inner join ser_car KHONG dung cot nao => JOIN CAM: nguoi doc tuong de lay du lieu, thuc ra chi de LOC â€” phieu nao khong khop BO BA (CarID, CusID, DealerCode) se BIEN MAT KHOI BAO CAO (luat #410: inner join = mat dong khi DOC). Xe sang ten doi chu la mat doanh thu cua phieu cu",
                hardcodedPrefixOnRoNo = "TIEN TO CUNG GAN VAO MA PHIEU: (nhay)LS-(nhay) + ro.RONo RONo => ma tra ve KHONG KHOP ma trong DB; nguoi dung copy ma tu bao cao di tra cuu se KHONG TIM THAY",
                statusLiteralAndScope = "and ro.status = (nhay)FNS(nhay) â€” literal thay vi hang (HANG khac GIA TRI); va chi phieu DA KET THUC moi vao bao cao nen doanh thu phieu DANG DO khong duoc the hien o dau ca",
                positiveLeftJoinOnTotals = "AM TINH: hai left join vao bang tam tong tien + IsNull(..., 0) => phieu KHONG CO dong phu tung/dich vu van ra Revenue = 0 thay vi NULL => LAM DUNG, doi lap voi cac inner join o tren",
                positivePortActiveLines = "AM TINH: khoi tinh doanh thu bang TRUY VAN CON nam ngay do nhung DA BI COMMENT; ban ACTIVE dung bang tam #tbl_Ser_ROPartItems_SumTotal / #tbl_Ser_ROServiceItems_SumTotal => port DONG ACTIVE",
                twoMachinesVerified860 = "md5 chuan hoa 41102830 KHOP may 150",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/quote-stockout-branches", () => Results.Ok(new
        {
            paysDebtOf858 = "#859 TRA NO #858: helper ProcessCreateAdditionalStockOutOrderPartQuote KHONG sinh them lenh xuat kho moi lan Update â€” da doc tron ca nam nhanh",
            typeConstants = new[]
            {
                "NoSOO = 1 â€” khong co SOO moi",
                "SOONoSO = 2 â€” co SOO nhung CHUA tao SO cho SOO do",
                "SOOHasSO = 3 â€” co SOO va co SO cho SOO do",
                "SOIsSO = 4 â€” co SOO va co SO, SO DA XUAT",
                "SOOHasSORej = 5 â€” co SOO va co SO, SO HUY hoac bi XOA",
                "SOOHasSOEXC = 5 â€” co SOO va co SO (o trang thai TIEN HANH) //20121210 - Issue 933",
            },
            branchTable = new[]
            {
                "type 1 (NoSOO) -> if (type == NoSOO) { } â€” KHOI RONG, khong lam gi",
                "type 2 (SOONoSO) -> vao else: XOA SOO chua co SO tren Main+WH+Dealer, roi KHONG nhanh nao khop => KHONG tao lai gi",
                "type 3 (SOOHasSO) -> vao else: xoa SOO, roi SerStockOutDetailDelete + SerStockOutDetailCreate tu dtTempPart",
                "type 4 (SOIsSO) -> vao else: xoa SOO, roi ProcessCheckUpdateROSO(dbAction, ...)",
                "type 5 (SOOHasSORej / SOOHasSOEXC) -> vao else: XOA SOO, roi KHONG nhanh nao khop => KHONG tao lai gi",
            },
            twoTypesDeleteWithoutRecreate = "#859: type 2 va type 5 roi vao else (XOA SOO chua co SO tren ca ba CSDL) roi KHONG nhanh if (type == ...) nao khop => CHI XOA, KHONG TAO LAI. Dung truong hop SOONoSO â€” co SOO nhung chua tao SO â€” tuc phieu xuat vua lap xong ma chua sinh phieu kho, thi bi XOA MAT khi nguoi dung sua bao gia",
            twoConstantsSameValueOppositeMeaning = "HAI HANG TRUNG GIA TRI, KHAC NGHIA (co o CA HAI cay nguon): public const int SOOHasSORej = 5 (SO HUY hoac bi XOA) va public const int SOOHasSOEXC = 5 (SO o trang thai TIEN HANH). HAI TEN, MOT GIA TRI, hai nghia LOAI TRU NHAU => moi if (type == ...) so voi 5 KHONG THE phan biet SO da huy voi SO dang tien hanh => hai tinh huong nghiep vu nguoc nhau bi gop lam mot",
            thirdThingNumberedFive = "cung lop hang ay con co Reject = chuoi 5 (trang thai phieu) â€” cung so 5, KHAC KIEU, KHAC NGHIA => BA thu khac nhau mang so 5 trong mot lop",
            nameSaysCreateButDefaultBranchIsEmpty = "ten ham noi Create nhung if (type == NoSOO) { } la KHOI RONG â€” o dung truong hop chua co SOO, truong hop DUY NHAT that su can TAO MOI, ham KHONG LAM GI CA. Day la dang (d) cua #728 xuat hien o NHANH IF chu khong phai o #region",
            dbActionControlsOnlyPartOfIt = "ca thu HAI sau #856: ham nhan TDAL.IEzDAL dbAction; dung dbAction.ExecQuery(...) de DOC danh sach phu tung va ProcessCheckUpdateROSO(dbAction, ...), nhung ProcessTypeAddStockOutOrderPartQuote(_dbDealer, ...) va cau XOA thi hardcode _dbMain / _dbWH / if (!bIsWSMain) _dbDealer => MOT tham so, BA cach xu ly CSDL trong cung mot ham",
            positiveNoDuplicateColumnException = "AM TINH: nhanh SOOHasSO them 4 cot (StockOutOrderID, StockOutOrderNo, PlanLocationID, ActualLocationID) vao dtTempPart TRUOC khi gan trong foreach => thu tu DUNG; va dtTempPart chi co PartID + Quantity nen KHONG dung DuplicateNameException nhu #836",
            twoMachinesVerified859 = "md5 chuan hoa KHOP may 150: helper a84995a3, ban chet xxx 1f9562b6, ProcessTypeAdd... f412bc5a; hai hang trung gia tri cung co tren 150",
        })).RequireAuthorization();

        app.MapPut("/api/partquotes/{no}", async (string no, PartQuoteDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var qn = (no ?? "").Trim();
            var qt = await db.PartQuotes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.QuoteNo == qn);
            if (qt is null)
            {
                return Results.NotFound(new
                {
                    error = "Ser_Inv_Quote_NotFound", quoteNo = qn,
                    sourceWouldCrashHere = "nguon doc Rows[0] NGAY sau GetTableContents nen truong hop nay la IndexOutOfRange tho (nhom 44 site #814)",
                });
            }
            if (qt.Status != "Draft")
            {
                // Guard NGUON KHONG CO: nguon ghi Status vo dieu kien, khong so trang thai cu voi moi.
                return Results.Conflict(new
                {
                    error = "bao gia khong con o trang thai Draft", quoteNo = qn, status = qt.Status,
                    hint = "doi trang thai qua POST /api/partquotes/{no}/{action}",
                    sourceHasNoStatusGuard = true,
                });
            }
            if (dto.CusId != null) qt.CusId = dto.CusId;
            if (dto.CusName != null) qt.CusName = dto.CusName;
            if (dto.Mobile != null) qt.Mobile = dto.Mobile;
            if (dto.ReceiveName != null) qt.ReceiveName = dto.ReceiveName;
            if (dto.PaymentMethod != null) qt.PaymentMethod = dto.PaymentMethod;
            if (dto.CusName != null || dto.Remark != null) qt.Remark = dto.Remark ?? qt.Remark;
            // #1083: Ser_Inv_Quote_Update (:1006) ghi lai DealerCode (active o CA hai ham) + LogLUDateTime/LogLUBy
            // (dong gan CreatedDate o Update bi COMMENT trong nguon => KHONG dong, khac nhanh TAO).
            if (dto.DealerCode != null) qt.DealerCode = dto.DealerCode;
            qt.LogLUDateTime = DateTime.Now; qt.LogLUBy = (partnerUserCode ?? "system").Trim();
            var removed = 0; var added = 0;
            if (dto.Lines != null)
            {
                // Nguon: ProcessDeleteQuotePartItems roi ProcessSaveQuotePartItems â€” THAY CA LO.
                var old = await db.PartQuoteLines.Where(x => x.OrgId == t.OrgId && x.PartQuoteId == qt.Id).ToListAsync();
                removed = old.Count;
                db.PartQuoteLines.RemoveRange(old);
                foreach (var l in dto.Lines)
                {
                    db.PartQuoteLines.Add(new PartQuoteLine
                    {
                        OrgId = t.OrgId, PartQuoteId = qt.Id, PartCode = l.PartCode ?? "",
                        PartName = l.PartName, Quantity = l.Quantity, UnitPrice = l.UnitPrice,
                    });
                    added++;
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                qt.QuoteNo, qt.CusId, qt.CusName, qt.ReceiveName, qt.PaymentMethod, qt.Remark, qt.Status,
                linesRemoved = removed, linesAdded = added,
                sourceWritesStatusUnconditionally = "#858: dt_Ser_Inv_Quote.Rows[0][Status] = strStatus; alEffectiveColumn.Add(Status); va TOAN HAM Raise=0, this.Check*=0 => KHONG so trang thai cu voi trang thai moi. Mot bao gia DA DUYET (hoac da sinh lenh xuat kho) co the bi day NGUOC ve nhap bang mot loi goi Update; va nguoc lai, nhay thang tu nhap sang duyet KHONG qua buoc nao. Mini chan: PUT nay khong cho doi Status, phai di qua POST /api/partquotes/{no}/{action}",
                sourceReplacesAllDetailLines = "ProcessDeleteQuotePartItems roi ProcessSaveQuotePartItems => goi gui len thieu mot dong thi dong do BIEN MAT (khuon #843 Mst_Param_Save). Khac #843 o cho: sua bao gia VON LA thao tac thay-ca-lo nen ngu nghia chap nhan duoc â€” nhung nguon khong he bao DA XOA BAO NHIEU DONG; Mini tra linesRemoved/linesAdded",
                suspiciousOrderOfOperations = "THU TU DANG NGO: lenh xuat kho bo sung duoc tao TRUOC khi chi tiet cu bi xoa â€” ProcessCreateAdditionalStockOutOrderPartQuote(_dbDealer, strQuoteID, ..., dt_Input, ...) chay o region Create Additional StockOut Order, ROI MOI toi region Ser_Inv_QuotePartItems (xoa + luu). Helper ay lai SELECT ... FROM Ser_Inv_QuotePartItems WHERE QuoteID = ... tuc DOC DU LIEU CU trong khi tham so dtPartItem la du lieu MOI => hai nguon so lieu trong mot lan goi",
                twoDatabasesForTwoJobs = "ban ghi bao gia doc tu _dbMain (GetTableContents(_dbMain, Ser_Inv_Quote, ...)) nhung lenh xuat kho bo sung chay tren _dbDealer, con SaveData thi ca ba",
                createdDateCommentedOutIsCorrect = "AM TINH: //dt_Ser_Inv_Quote.Rows[0][CreatedDate] = Convert.ToDateTime(strCreatedDate)...; bi COMMENT => port dong ACTIVE: ham nay KHONG de ngay tao. Doi chieu #607/#612 (SerCustomerGroupUpdate) noi CreatedDate/CreatedBy BI GHI DE bang thoi diem SUA => tang co CA HAI hanh vi, va cho dung la cho nguoi ta da CHU DONG comment di",
                doNotConcludeAboutStockOutCount = "KHONG KET LUAN VOI: helper ProcessCreateAdditionalStockOutOrderPartQuote (Inventory.StockOut.cs:11876) re nhanh theo hang TConst.Ser_Inv_StockOut.{NoSOO, SOOHasSO, SOIsSO} va co if (dtTempPart.Rows.Count > 0). Chua doc het ba nhanh nen KHONG khang dinh moi lan Update lai sinh them mot lenh xuat kho. DAU MOI CAN DOC RIENG. Guard o day NAM TRONG HELPER => dung ho #328: phep dem Raise trong than ham khong thay no",
                secondXxxCloneForReadDbOnly = "cap xxx: ...PartQuotexxx (:11742, doc _dbMain) la ban CHET; ban song ...PartQuote (:11876) nhan TDAL.IEzDAL dbAction => LAN THU HAI gap khuon clone mot ban xxx CHI de tham so hoa CSDL DOC (lan dau: Ser_CustomerCareStatusUpdatexxx o #856). HAI ca â€” chua du ba de goi la khuon cua tang",
                twoMachinesVerified858 = "md5 chuan hoa 9bb3b107 KHOP may 150",
            });
        }).RequireAuthorization();

        app.MapGet("/api/partquotes/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.PartQuotes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.QuoteNo == no);
            if (h is null) return Results.NotFound(new { no });
            // ===== đŸ”´ #313 TIá»€N DĂ’NG BĂO GIĂ: nguá»“n TĂNH LĂC Äá»ŒC, khĂ´ng lÆ°u =====
            // đŸ†• TĂ¬m ra nhá» sweep `_audit/sweep_stored_vs_derived.js` (sinh tá»« sá»± cá»‘ #312) rá»“i **kiá»ƒm tay**:
            //   `Amount`/`AmountBeforeVAT` chá»‰ xuáº¥t hiá»‡n lĂ m alias trong `Inventory.Quote.cs:2070-2071` vĂ 
            //   **khĂ´ng cĂ³ chá»— nĂ o GHI** (Ä‘Ă£ grep `Rows[0][â€¦]` / `strFN` / `alColumnEffective` â€” rá»—ng).
            // CĂ´ng thá»©c nguá»“n (Issue 813 â€” há»‡ sá»‘ nhĂ¢n vĂ o Cáº¢ pháº§n gá»‘c LáºªN pháº§n thuáº¿):
            //   `Amount          = Qty*Price*Factor + Qty*Price*0.01*VAT*Factor`
            //   `AmountBeforeVAT = Qty*Price*Factor`
            // â ï¸ MiniHTC tĂ­nh lĂºc GHI rá»“i lÆ°u. **KhĂ´ng** pháº£i lá»— há»•ng nhÆ° #312 (DTO khĂ´ng nháº­n hai cá»™t nĂ y),
            //   nhÆ°ng váº«n Lá»†CH PHA Ä‘Æ°á»£c náº¿u vá» sau cĂ³ Ä‘Æ°á»ng sá»­a Qty/Price/Factor/Vat mĂ  quĂªn tĂ­nh láº¡i.
            //   â‡’ Äá»c thĂ¬ TĂNH Láº I nhÆ° nguá»“n; tráº£ kĂ¨m giĂ¡ trá»‹ LÆ¯U + cá» `amountStale` Ä‘á»ƒ phĂ¡t hiá»‡n lá»‡ch.
            var rows = await db.PartQuoteLines.Where(l => l.OrgId == t.OrgId && l.PartQuoteId == h.Id).AsNoTracking().ToListAsync();
            var lines = rows.Select(l =>
            {
                var beforeVat = l.Quantity * l.UnitPrice * l.Factor;
                var amount = beforeVat + l.Quantity * l.UnitPrice * 0.01m * l.Vat * l.Factor;
                return new
                {
                    l.PartCode, l.PartName, l.Unit, l.Quantity, l.UnitPrice, l.Vat, l.Factor, l.PartPriceId, l.Note,
                    amountBeforeVat = beforeVat, amount,
                    // giĂ¡ trá»‹ Ä‘ang LÆ¯U â€” Ä‘á»ƒ Ä‘á»‘i chiáº¿u, khĂ´ng dĂ¹ng Ä‘á»ƒ hiá»ƒn thá»‹
                    amountBeforeVatStored = l.AmountBeforeVat, amountStored = l.Amount,
                    amountStale = l.Amount != amount || l.AmountBeforeVat != beforeVat,
                };
            }).ToList();
            return Results.Ok(new { h.QuoteNo, h.CusId, h.CusName, h.Mobile, h.ReceiveName, h.PaymentMethod, h.Status, h.TotalAmount, h.SumAmountNoFactor, h.CreatedAt,   // #1388 Â§12
                h.DealerCode, h.Remark, h.CreatedDate, h.CreatedBy, h.LogLUDateTime, h.LogLUBy,   // #1464 Â§12: cung gap #1463
                count = lines.Count,
                // Tá»•ng TĂNH Láº I tá»« dĂ²ng â€” náº¿u khĂ¡c `TotalAmount` Ä‘ang lÆ°u thĂ¬ dá»¯ liá»‡u Ä‘Ă£ lá»‡ch pha.
                totalAmountRecomputed = lines.Sum(x => x.amount),
                anyStale = lines.Any(x => x.amountStale),
                note = "Tiá»n dĂ²ng TĂNH Láº I theo nguá»“n (Issue 813: há»‡ sá»‘ nhĂ¢n cáº£ pháº§n gá»‘c láº«n pháº§n thuáº¿). "
                     + "amountStale = true nghÄ©a lĂ  giĂ¡ trá»‹ Ä‘ang lÆ°u Ä‘Ă£ lá»‡ch so vá»›i Qty/Price/Factor/Vat hiá»‡n táº¡i.",
                lines });
        }).RequireAuthorization();
    }
}

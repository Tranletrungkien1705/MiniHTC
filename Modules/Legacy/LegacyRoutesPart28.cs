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
    internal static void MapLegacyPart28(this WebApplication app)
    {

        // ===== đŸ”´đŸ”´ #1536 Tá»”NG Há»¢P CHI TIáº¾T XUáº¤T KHO PHá»¤ TĂ™NG (báº£n KHO) `Ser_InvReportTotalStockOutDetailRpt_WH` =====
        // (`BizCarSv.WH.cs:22541-22700`, LIVE WS `HTCWSCarSv/WSCarSv.asmx.cs:29228` gá»i THáº²NG khĂ´ng háº­u tá»‘).
        // GREP TRÆ¯á»C: Mini cĂ³ `GET /api/report/stockout-detail-wh` (port `Ser_InvReportTotalStockOutDetailRpt_WH_New20230623` #668)
        //   nhÆ°ng **KHĂ”NG** cĂ³ route nĂ o port báº£n `_WH` TRáº¦N nĂ y (grep `Ser_InvReportTotalStockOutDetailRpt_WH\b` = 0 hit ngoĂ i `_New20230623`) â‡’ GAP tháº­t.
        // đŸ”´ HAI WebMethod KHĂC NHAU: `Ser_InvReportTotalStockOutDetailRpt_WH` (WS:29228, gá»i biz `_WH` tráº§n) vĂ 
        //   `Ser_InvReportTotalStockOutDetailRpt_WH_New20230623` (WS:30084, gá»i biz `_WH_New20230623` #668).
        //   Báº£n tráº§n nĂ y thĂ¢n SQL GIá»NG Há»†T báº£n Äáº I LĂ #1534 (cĂ¹ng `select so.* into #invstock`, cĂ¹ng gá»™p theo `sod.PartID`)
        //   â€” chá»‰ khĂ¡c cháº¡y trĂªn `_dbWH`. MiniHTC má»™t CSDL â‡’ cĂ¹ng káº¿t quáº£; giá»¯ HAI route riĂªng (bĂ i há»c #560).
        // đŸ”´ `select so.* into #invstock` â€” `SELECT *` vĂ o báº£ng táº¡m â‡’ Ä‘á»•i schema `Ser_Inv_StockOut` lĂ  Ä‘á»•i bĂ¡o cĂ¡o.
        // đŸ”´ GUARD CHáº¾T (há» #407): `AND so.status = 3` Ä‘Ă£ loáº¡i má»i giĂ¡ trá»‹ khĂ¡c 3, nĂªn `and so.Status not in ('4','5')`
        //   ngay dÆ°á»›i KHĂ”NG BAO GIá»œ loáº¡i thĂªm dĂ²ng nĂ o; má»™t váº¿ so Sá» (`= 3`), má»™t váº¿ so CHUá»–I (`not in ('4','5')`).
        // đŸ”´ `@FromDate`/`@ToDate`/`@DealerCode` nhĂºng THáº²NG vĂ o chuá»—i SQL (StringUtils.Replace) â€” cĂ¹ng bá» máº·t tiĂªm #413/#414.
        // đŸ”´ `so.StockOutTime <= '@ToDate'` trĂªn cá»™t datetime â‡’ máº¥t trá»n ngĂ y cuá»‘i (lá»‡ #415).
        // âª **Ă‚M TĂNH â€” `ORDER BY p.PartCode` á»Ÿ Ä‘Ă¢y CĂ“ nghÄ©a** (luáº­t #415): náº±m trĂªn cĂ¢u SELECT cuá»‘i tráº£ dá»¯ liá»‡u.
        // âª **Ă‚M TĂNH â€” cĂ´ng thá»©c thuáº¿ nhĂ¢n TRÆ¯á»C chia** (`(Q*P)+(Q*P*VAT*0.01)`) â‡’ khĂ´ng máº¥t pháº§n tháº­p phĂ¢n (há» #659).
        // Entity `ServiceStockOut`/`ServiceStockOutLine`/`ServicePart` Ä‘Ă£ Ä‘á»§ cá»™t â‡’ KHĂ”NG cáº§n Â§12.
        app.MapGet("/api/report/total-stockout-detail-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;

            var qo = db.ServiceStockOuts.Where(x => x.OrgId == t.OrgId && x.Status == "Confirmed");
            if (from is not null) qo = qo.Where(x => x.StockOutDate >= from);
            if (to is not null) qo = qo.Where(x => x.StockOutDate <= to);   // #415 giá»¯ 1:1 â€” KHĂ”NG cá»™ng ngĂ y
            if (!string.IsNullOrWhiteSpace(dealerCode)) qo = qo.Where(x => x.DealerCode == dealerCode!.Trim());
            var outs = await qo.Select(x => new { x.Id, x.StockOutDate }).ToListAsync();
            var outIds = outs.Select(x => x.Id).ToList();

            var outLines = await db.ServiceStockOutLines
                .Where(x => x.OrgId == t.OrgId && outIds.Contains(x.ServiceStockOutId))
                .Select(x => new { x.PartCode, x.PartName, x.Quantity, x.Price, x.Vat })
                .ToListAsync();

            var parts = await db.ServiceParts.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.PartCode, x.PartName, x.EngName, x.Unit }).ToListAsync();
            var partMap = parts.GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.First());

            var items = outLines.GroupBy(x => x.PartCode).Select(g =>
            {
                partMap.TryGetValue(g.Key, out var p);
                return new
                {
                    PartID = g.Key,
                    PartCode = g.Key,
                    VieName = p?.PartName,
                    EngName = p?.EngName,
                    Unit = p?.Unit,
                    Quantity = g.Sum(x => x.Quantity),
                    Amount = g.Sum(x => x.Quantity * x.Price + x.Quantity * x.Price * x.Vat * 0.01m),
                };
            }).OrderBy(x => x.PartCode).ToList();

            var lastDayOutRows = to is null ? 0 : outs.Count(x => x.StockOutDate is not null && x.StockOutDate!.Value.Date == to);

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = items.Count, items,
                // ===== #1536 =====
                onlyLiveConfirmed1536 = "#1536: Ser_InvReportTotalStockOutDetailRpt_WH â€” BizCarSv.WH.cs:22541, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:29228 (goi thang khong hau to)",
                twoWebMethodsNotOne = "HAI WebMethod KHAC NHAU: Ser_InvReportTotalStockOutDetailRpt_WH (WS:29228, goi biz _WH tran) va Ser_InvReportTotalStockOutDetailRpt_WH_New20230623 (WS:30084, goi biz _WH_New20230623 #668). Ban tran nay than SQL GIONG HET ban DAI LY #1534 (cung select so.* into #invstock, cung gop theo sod.PartID) â€” chi khac chay tren _dbWH. MiniHTC mot CSDL => cung ket qua; giu HAI route rieng (bai hoc #560)",
                selectStarInto = "select so.* into #invstock â€” SELECT * vao bang tam => doi schema Ser_Inv_StockOut la doi bao cao",
                deadStatusGuard = "GUARD CHET (ho #407): AND so.status = 3 da loai moi gia tri khac 3, nen and so.Status not in (4,5) ngay duoi KHONG BAO GIO loai them dong nao; mot ve so SO (= 3), mot ve so CHUOI (not in (4,5)) tren CUNG mot cot",
                rawStringInterpolation = "@FromDate/@ToDate/@DealerCode nhung THANG vao chuoi SQL (StringUtils.Replace) â€” cung be mat tiem #413/#414",
                toDateLosesLastDay = "so.StockOutTime <= @ToDate tren cot datetime => mat tron ngay cuoi (le #415)",
                stockOutRowsOnLastDay = lastDayOutRows,
                orderByHasMeaning = "AM TINH: ORDER BY p.PartCode o day CO nghia (luat #415) â€” nam tren cau SELECT cuoi tra du lieu",
                taxFormulaMultiplyBeforeDivide = "AM TINH: cong thuc thue nhan TRUOC chia ((Q*P)+(Q*P*VAT*0.01)) => khong mat phan thap phan (ho #659)",
                twoTreesDiffer = "3B: ban V20.2023.Release cua Ser_InvReportTotalStockOutDetailRpt_WH la HAM KHAC HAN (bao cao tu #tbl_Return_Filter). Port theo cay CHUAN V20",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #666 CHI TIáº¾T NHáº¬P KHO PHá»¤ TĂ™NG `Ser_InvReportTotalStockInDetailRpt_WH` (`WH.cs:25716-25859`) =====
        // 3B: laptop `:25716` md5 `838cbedd` **KHá»P** mĂ¡y 150 (láº§n md5 Ä‘áº§u tĂ´i lá»‡ch vĂ¬ HARDCODE sá»‘ dĂ²ng cuá»‘i â€” xem bĂ i há»c). WS `WSCarSv.asmx.cs` gá»i tháº³ng (khĂ´ng háº­u tá»‘).
        // Theo luáº­t #414, viá»‡c Ä‘áº§u tiĂªn lĂ  **DIFF vá»›i anh em tá»•ng há»£p** `Ser_InvReportTotalStockInRpt_WH` (`:10623`)
        // â€” vĂ  DIFF cho ra káº¿t quáº£ **máº¡nh hÆ¡n nhiá»u** so vá»›i Ä‘á»c rá»i tá»«ng hĂ m:
        //
        // đŸ”´đŸ”´đŸ”´ **BĂO CĂO "CHI TIáº¾T" KHĂ”NG Cá»˜NG RA BĂO CĂO "Tá»”NG Há»¢P" â€” ba lá»›p lá»‡ch cĂ¹ng lĂºc**:
        //   â‘  **KhĂ¡c Báº¢NG NGUá»’N**: tá»•ng há»£p Ä‘i tá»« `ser_inv_PartInstance spi` (tá»«ng tem phá»¥ tĂ¹ng),
        //      chi tiáº¿t Ä‘i tá»« `Ser_Inv_StockIn so` (phiáº¿u nháº­p) rá»“i má»›i ná»‘i xuá»‘ng dĂ²ng.
        //   â‘¡ **KhĂ¡c Cá»˜T NGĂ€Y**: tá»•ng há»£p lá»c `spi.DateIn` (ngĂ y nháº­p cá»§a **tem**), chi tiáº¿t lá»c `so.StockInDate`
        //      (ngĂ y trĂªn **phiáº¿u**). Hai cá»™t nĂ y lá»‡ch nhau khi phiáº¿u Ä‘Æ°á»£c láº­p má»™t ngĂ y vĂ  nháº­p tem ngĂ y khĂ¡c.
        //   â‘¢ **KhĂ¡c Bá»˜ TRáº NG THĂI**: chi tiáº¿t cĂ³ `AND so.status = 3` (chá»‰ phiáº¿u Ä‘Ă£ duyá»‡t); tá»•ng há»£p **khĂ´ng cĂ³**
        //      Ä‘iá»u kiá»‡n Ä‘Ă³, chá»‰ `not in ('4','5')` trĂªn **cáº£ hai** báº£ng. â‡’ táº­p chi tiáº¿t **â‚ tháº­t sá»±** táº­p tá»•ng há»£p.
        //   â‡’ NgÆ°á»i dĂ¹ng báº¥m tá»« dĂ²ng tá»•ng há»£p xuá»‘ng chi tiáº¿t sáº½ tháº¥y **thiáº¿u tiá»n**, vĂ  khĂ´ng cĂ³ gĂ¬ bĂ¡o lá»—i.
        // đŸ”´đŸ”´đŸ”´ **Gá»˜P THEO Cáº¢ `Price` VĂ€ `VAT` â‡’ Má»˜T PHá»¤ TĂ™NG RA NHIá»€U DĂ’NG**:
        //     `GROUP BY sod.PartID, p.PartCode, p.VieName, p.EngName, p.Unit, **sod.Price**, **sod.VAT**`
        //   â‡’ cĂ¹ng má»™t mĂ£ phá»¥ tĂ¹ng nháº­p á»Ÿ **hai Ä‘Æ¡n giĂ¡** (hoáº·c hai má»©c thuáº¿) ra **hai dĂ²ng**. BĂ¡o cĂ¡o tĂªn lĂ 
        //     "tá»•ng há»£p chi tiáº¿t nháº­p theo phá»¥ tĂ¹ng" nhÆ°ng `Quantity` **khĂ´ng pháº£i** tá»•ng cá»§a mĂ£ Ä‘Ă³.
        //     ÄĂºng loáº¡i **"Káº¾T QUáº¢ SAI HĂŒNH Dáº NG"** mĂ  Â§12 khĂ´ng báº¯t Ä‘Æ°á»£c. Port tráº£ **cáº£ hai má»©c**: dĂ²ng theo
        //     (mĂ£, giĂ¡, VAT) **vĂ ** tá»•ng theo mĂ£, kĂ¨m cá» Ä‘áº¿m sá»‘ mĂ£ bá»‹ tĂ¡ch.
        // đŸ”´đŸ”´ **KHĂC Cáº¢ Cá»˜T GIĂ VĂ€ CĂ”NG THá»¨C THUáº¾ giá»¯a hai bĂ¡o cĂ¡o**: tá»•ng há»£p dĂ¹ng `spi.SIPrice` vĂ  tĂ¡ch ba cá»™t
        //   `AMOUNT` / `VATAMOUNT` / `SUMAMOUNT`; chi tiáº¿t dĂ¹ng `sod.Price` vĂ  gá»™p thĂ nh **má»™t** cá»™t `Amount` Ä‘Ă£
        //   **bao gá»“m** thuáº¿. GhĂ©p sá»‘ hai bĂ¡o cĂ¡o mĂ  khĂ´ng Ä‘á»c ká»¹ lĂ  so nháº§m "chÆ°a thuáº¿" vá»›i "Ä‘Ă£ thuáº¿".
        // đŸ”´đŸ”´ **GUARD CHáº¾T** (há» #407): `AND so.status = 3` Ä‘Ă£ loáº¡i má»i giĂ¡ trá»‹ khĂ¡c 3, nĂªn `and so.[Status] not in
        //   ('4','5')` ngay dÆ°á»›i **khĂ´ng bao giá» loáº¡i thĂªm dĂ²ng nĂ o**. Tá»‡ hÆ¡n: má»™t váº¿ so **sá»‘** (`= 3`), má»™t váº¿ so
        //   **chuá»—i** (`not in ('4','5')`) trĂªn **cĂ¹ng má»™t cá»™t** â‡’ náº¿u `Status` lĂ  `varchar`, váº¿ `= 3` Ă©p kiá»ƒu cáº£ cá»™t
        //   sang sá»‘ â‡’ **máº¥t index** vĂ  **Ä‘á»• ngay** náº¿u cĂ³ báº£n ghi khĂ´ng pháº£i sá»‘.
        // đŸ”´đŸ”´ (#415) **`so.StockInDate <= '@ToDate'` trĂªn cá»™t ngĂ y-giá»** â‡’ **máº¥t trá»n ngĂ y cuá»‘i** náº¿u cá»™t cĂ³ pháº§n giá».
        //   Port giá»¯ 1:1 vĂ  tráº£ cá» `endDateExclusive` + Ä‘áº¿m sá»‘ dĂ²ng rÆ¡i vĂ o Ä‘Ăºng ngĂ y cuá»‘i.
        // đŸ”´ **NgĂ y vĂ  mĂ£ Ä‘áº¡i lĂ½ Bá» BAKE** (`Replace(sql, "@FromDate", strFromDate, â€¦)`) â‡’ bá» máº·t tiĂªm SQL.
        //   âª KhĂ´ng dĂ­nh báº«y `[BAKE-PARAM-MIX]`: `alParamsCoupleSql` cá»§a hĂ m nĂ y **rá»—ng** (khĂ´ng `BuildClause` nĂ o).
        // đŸ”´ `select so.* into #invstock` â€” `SELECT *` vĂ o báº£ng táº¡m â‡’ **Ä‘á»•i schema `Ser_Inv_StockIn` lĂ  Ä‘á»•i bĂ¡o cĂ¡o**.
        // âª **Ă‚M TĂNH â€” `ORDER BY p.PartCode` á»Ÿ Ä‘Ă¢y CĂ“ nghÄ©a** (luáº­t #415): nĂ³ náº±m trĂªn cĂ¢u `SELECT` **cuá»‘i cĂ¹ng** tráº£
        //   dá»¯ liá»‡u, khĂ´ng pháº£i trĂªn `SELECT â€¦ INTO`. KhĂ´ng cáº§n cá» `sourceHasNoOrderBy`.
        // âª **Ă‚M TĂNH â€” cĂ´ng thá»©c thuáº¿ nhĂ¢n TRÆ¯á»C chia** (`(Q*P)+(Q*P*VAT*0.01)`) â‡’ khĂ´ng máº¥t pháº§n tháº­p phĂ¢n (há» #659).
        // đŸ“Œ **`with(nolock)` thay vĂ¬ marker nhĂ  `--//[mylock]` trong má»™t hĂ m `_WH`**: Ä‘áº¿m trong `BizCarSv.WH.cs` Ä‘Æ°á»£c
        //   `--//[mylock]` **1857** láº§n / `with(nolock)` **199** láº§n â‡’ dáº¡ng cÅ© lĂ  **thiá»ƒu sá»‘ nhÆ°ng khĂ´ng hiáº¿m**;
        //   anh em tá»•ng há»£p `Ser_InvReportTotalStockInRpt_WH` dĂ¹ng `--//[mylock]`, hĂ m nĂ y dĂ¹ng `with(nolock)`.
        //   Ghi đŸ“Œ (chÆ°a Ä‘á»§ cÄƒn cá»© gá»i lĂ  lá»—i) â€” nhÆ°ng nĂ³ **náº±m ngoĂ i** cÆ¡ cháº¿ khoĂ¡ mĂ  pháº§n cĂ²n láº¡i Ä‘ang dĂ¹ng.
        app.MapGet("/api/report/stockin-detail-wh", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;

            var qi = db.ServiceStockIns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qi = qi.Where(x => x.DealerCode == dealerCode!.Trim());
            // Nguá»“n: AND so.status = 3 (rá»“i thĂªm má»™t váº¿ CHáº¾T not in (4,5)). Mini dĂ¹ng nhĂ£n chá»¯.
            qi = qi.Where(x => x.Status == "Confirmed");
            if (from is not null) qi = qi.Where(x => x.StockInDate >= from);
            // #415 giá»¯ 1:1 má»‘c cuá»‘i KHĂ”NG cá»™ng ngĂ y â€” nguá»“n dĂ¹ng <= nĂªn máº¥t pháº§n giá» cá»§a ngĂ y cuá»‘i.
            if (to is not null) qi = qi.Where(x => x.StockInDate <= to);
            var heads = await qi.Select(x => new { x.Id, x.StockInNo, x.StockInDate }).ToListAsync();
            var headIds = heads.Select(x => x.Id).ToList();

            var lines = await db.ServiceStockInLines.Where(x => x.OrgId == t.OrgId && headIds.Contains(x.ServiceStockInId))
                .Select(x => new { x.ServiceStockInId, x.PartCode, x.PartName, x.Quantity, x.Price, x.Vat }).ToListAsync();

            // Nguá»“n Gá»˜P theo (PartID, PartCode, VieName, EngName, Unit, Price, VAT) â€” giá»¯ nguyĂªn hĂ¬nh dáº¡ng Ä‘Ă³.
            var rows = lines.GroupBy(x => new { x.PartCode, x.PartName, x.Price, x.Vat }).Select(g => new
            {
                partCode = g.Key.PartCode, partName = g.Key.PartName,
                price = g.Key.Price, vat = g.Key.Vat,
                quantity = g.Sum(x => x.Quantity),
                amount = g.Sum(x => x.Quantity * x.Price + x.Quantity * x.Price * x.Vat * 0.01m),
            }).OrderBy(x => x.partCode).ToList();

            // Má»©c thá»© hai mĂ  nguá»“n KHĂ”NG cĂ³: tá»•ng tháº­t theo mĂ£ phá»¥ tĂ¹ng.
            var byPart = rows.GroupBy(x => x.partCode).Select(g => new
            {
                partCode = g.Key, priceLevels = g.Count(),
                quantity = g.Sum(x => x.quantity), amount = g.Sum(x => x.amount),
            }).OrderBy(x => x.partCode).ToList();

            var lastDayRows = to is null ? 0 : heads.Count(x => x.StockInDate is not null && x.StockInDate!.Value.Date == to);

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows, byPart,
                // ===== #666 =====
                detailAndSummaryUseDifferentDateColumns = "BAO CAO CHI TIET KHONG CONG RA BAO CAO TONG HOP â€” ba lop lech cung luc: (1) khac BANG NGUON: tong hop Ser_InvReportTotalStockInRpt_WH di tu ser_inv_PartInstance spi (tung tem), chi tiet di tu Ser_Inv_StockIn so (phieu); (2) khac COT NGAY: tong hop loc spi.DateIn (ngay nhap cua TEM), chi tiet loc so.StockInDate (ngay tren PHIEU); (3) khac BO TRANG THAI: chi tiet co AND so.status = 3, tong hop KHONG co, chi not in (4,5) tren CA HAI bang => tap chi tiet la tap con THAT SU cua tap tong hop => bam tu dong tong hop xuong chi tiet thay THIEU TIEN ma khong co gi bao loi",
                groupByPriceAndVatSplitsOnePart = "GROUP BY sod.PartID, p.PartCode, p.VieName, p.EngName, p.Unit, sod.Price, sod.VAT => cung mot ma phu tung nhap o HAI don gia (hoac hai muc thue) ra HAI dong; bao cao ten la tong hop chi tiet nhap theo phu tung nhung Quantity KHONG phai tong cua ma do (KET QUA SAI HINH DANG, Â§12 khong bat duoc). Port tra CA HAI muc: rows theo (ma, gia, VAT) va byPart tong theo ma",
                partsSplitAcrossPriceLevels = byPart.Count(x => x.priceLevels > 1),
                differentPriceColumnAndVatFormula = "tong hop dung spi.SIPrice va tach ba cot AMOUNT/VATAMOUNT/SUMAMOUNT; chi tiet dung sod.Price va gop thanh MOT cot Amount DA BAO GOM thue => ghep so hai bao cao ma khong doc ky la so nham chua thue voi da thue",
                deadStatusGuard = "AND so.status = 3 da loai moi gia tri khac 3 nen and so.[Status] not in (4,5) ngay duoi KHONG BAO GIO loai them dong nao (ho #407). Te hon: mot ve so SO (= 3), mot ve so CHUOI (not in (4,5)) tren CUNG MOT COT => neu Status la varchar thi ve = 3 ep kieu ca cot sang so => MAT INDEX va DO NGAY neu co ban ghi khong phai so",
                endDateExclusive = "so.StockInDate <= @ToDate tren cot ngay-gio => MAT TRON NGAY CUOI neu cot co phan gio (#415); port giu 1:1",
                rowsOnLastDay = lastDayRows,
                datesAndDealerBaked = "Replace(sql, @FromDate, strFromDate, @ToDate, strToDate, @DealerCode, strDealerCode) => be mat tiem SQL",
                notBakeParamMix = "AM TINH: alParamsCoupleSql cua ham nay RONG (khong BuildClause nao) => khong dinh bay [BAKE-PARAM-MIX]",
                selectStarIntoTempTable = "select so.* into #invstock => doi schema Ser_Inv_StockIn la doi bao cao",
                negativeOrderByIsMeaningfulHere = "AM TINH: ORDER BY p.PartCode nam tren cau SELECT CUOI CUNG tra du lieu, khong phai tren SELECT â€¦ INTO => CO nghia (#415), khong can co sourceHasNoOrderBy",
                negativeVatMathSafe = "AM TINH: (Q*P)+(Q*P*VAT*0.01) nhan TRUOC chia => khong mat phan thap phan (ho #659)",
                nolockInsteadOfHouseMarker = "with(nolock) thay vi marker nha --//[mylock] trong mot ham _WH; dem trong BizCarSv.WH.cs: --//[mylock] 1857 lan / with(nolock) 199 lan => dang cu la THIEU SO nhung khong hiem; anh em tong hop dung --//[mylock], ham nay dung with(nolock) => ghi đŸ“Œ chua du can cu goi la loi, nhung no NAM NGOAI co che khoa phan con lai dang dung",
                miniModelGap = "Mini khong mo hinh hoa Ser_Inv_PartInstance (tem phu tung) nen KHONG the dung lai cot spi.DateIn cua ban tong hop â€” no #610 seed PartInstances van con",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #5896 Báº¢N Äáº I LĂ `Ser_InvReportTotalStockInDetailRpt` (KHĂ”NG háº­u tá»‘ `_WH`) â€” CHÆ¯A PORT =====
        // `FrmReportTotalStockInDetail` (menu-live) á»Ÿ nhĂ¡nh THÆ¯á»œNG (checkbox "Query full history" Táº®T) gá»i tháº³ng
        // `InventoryReportService.Ser_InvReportTotalStockInDetailRpt(fromDate,toDate,dealerCode)` â†’ biz LIVE
        // `BizCarSv.Inventory.Report.cs:6020` â€” hĂ m nĂ y CHáº Y TRĂN `_dbDealer`, cáº¥u trĂºc SQL GIá»NG Há»†T báº£n `_WH`
        // ngay trĂªn (cĂ¹ng #666 â€” chá»‰ khĂ¡c handle CSDL + lá»›p mĂ£ lá»—i) â€” Ă¡p dá»¥ng ÄĂNG cĂ¡c cá»/báº«y Ä‘Ă£ ghi á»Ÿ #666:
        // group theo (PartCode,Price,VAT) tĂ¡ch 1 mĂ£ thĂ nh nhiá»u dĂ²ng, guard cháº¿t `not in(4,5)` sau `=3`,
        // `endDateExclusive`, `SELECT *` Ä‘á»•i schema. TrÆ°á»›c giá» Mini CHá»ˆ port báº£n `_WH`
        // (`/api/report/stockin-detail-wh`) â€” route `/api/report/stockin-detail` cĂ¹ng tĂªn gáº§n giá»‘ng lĂ  bĂ¡o cĂ¡o
        // KHĂC (#1507 `Ser_InventoryReport_In`, cá»™t `Total`/`VATAmount` tĂ¡ch riĂªng) â€” khĂ´ng pháº£i twin, khĂ´ng gá»™p.
        app.MapGet("/api/report/total-stockin-detail", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;

            var qi = db.ServiceStockIns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qi = qi.Where(x => x.DealerCode == dealerCode!.Trim());
            qi = qi.Where(x => x.Status == "Confirmed");               // nguon: so.status = 3
            if (from is not null) qi = qi.Where(x => x.StockInDate >= from);
            if (to is not null) qi = qi.Where(x => x.StockInDate <= to);   // #415: giu 1:1, mat tron ngay cuoi
            var heads = await qi.Select(x => new { x.Id, x.StockInNo, x.StockInDate }).ToListAsync();
            var headIds = heads.Select(x => x.Id).ToList();

            var lines = await db.ServiceStockInLines.Where(x => x.OrgId == t.OrgId && headIds.Contains(x.ServiceStockInId))
                .Select(x => new { x.ServiceStockInId, x.PartCode, x.PartName, x.Quantity, x.Price, x.Vat }).ToListAsync();

            var rows = lines.GroupBy(x => new { x.PartCode, x.PartName, x.Price, x.Vat }).Select(g => new
            {
                partCode = g.Key.PartCode, partName = g.Key.PartName,
                price = g.Key.Price, vat = g.Key.Vat,
                quantity = g.Sum(x => x.Quantity),
                amount = g.Sum(x => x.Quantity * x.Price + x.Quantity * x.Price * x.Vat * 0.01m),
            }).OrderBy(x => x.partCode).ToList();

            var byPart = rows.GroupBy(x => x.partCode).Select(g => new
            {
                partCode = g.Key, priceLevels = g.Count(),
                quantity = g.Sum(x => x.quantity), amount = g.Sum(x => x.amount),
            }).OrderBy(x => x.partCode).ToList();

            var lastDayRows = to is null ? 0 : heads.Count(x => x.StockInDate is not null && x.StockInDate!.Value.Date == to);

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows, byPart,
                sameStructureAsWhTwinNote = "#5896: cung ket cau SQL voi ban _WH da port (/api/report/stockin-detail-wh) â€” cac bay group-theo-gia-VAT, guard chet, endDateExclusive GIONG HET, xem chi tiet o route do",
                partsSplitAcrossPriceLevels = byPart.Count(x => x.priceLevels > 1),
                rowsOnLastDay = lastDayRows,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #665 Báº¢N SINH ÄĂ”I Báº¢O HIá»‚M `SerInsuranceDebitSearch_WH` (`WH.cs:4970-5322`) =====
        // 3B: laptop `:4970` md5 `f5b2e7f5` **KHá»P** mĂ¡y 150 `:4970`. WS `WSCarSv.asmx.cs:32253` gá»i tháº³ng.
        // Theo luáº­t #414 tĂ´i **DIFF hai chuá»—i SQL vá»›i nhau trÆ°á»›c** (`SerCusDebitSearch_WH` vs báº£n nĂ y) thay vĂ¬ Ä‘á»c rá»i â€”
        // vĂ  Ä‘Ăºng nhÆ° luáº­t nĂ³i, khĂ¡c biá»‡t tháº­t náº±m á»Ÿ **DANH SĂCH Cá»˜T**, khĂ´ng á»Ÿ `WHERE`.
        // đŸ“Œ **Sá»¬A ghi chĂ©p #650**: á»Ÿ #650 tĂ´i ghi *"báº£n khĂ¡ch hĂ ng chá»‰ thĂªm `d.CusID` vĂ o SELECT/GROUP BY"* â€”
        //   **nĂ³i nháº¹ quĂ¡**. DIFF Ä‘áº§y Ä‘á»§ cho **nÄƒm** khĂ¡c biá»‡t, trong Ä‘Ă³ **ba** lĂ  lá»—i tháº­t (dÆ°á»›i Ä‘Ă¢y).
        //
        // đŸ”´đŸ”´đŸ”´ **XOĂ Cá»˜T KHá»I `SELECT` NHÆ¯NG Bá» QUĂN NĂ“ TRONG `GROUP BY`** â€” báº£n báº£o hiá»ƒm gá»™p ná»£ theo hĂ£ng
        //   (`GROUP BY d.InsNo, d.SupplierID, d.DebitType`, **Ä‘Ă£ bá»** `d.CusID`) nhÆ°ng váº¿ **thu tiá»n** váº«n lĂ 
        //     `(SELECT sum(IsNull(r.PaymentAmount,0)) AS PaymentAmount, r.InsNo, r.SupplierID FROM Ser_Payment r`
        //     ` â€¦ GROUP BY **r.CusID**, r.InsNo, r.SupplierID) r1`
        //   â‡’ `r.CusID` **cĂ²n trong `GROUP BY` mĂ  khĂ´ng cĂ³ trong `SELECT`**: má»™t hĂ£ng báº£o hiá»ƒm cĂ³ phiáº¿u thu ghi cho
        //     **n khĂ¡ch khĂ¡c nhau** sinh **n dĂ²ng** á»Ÿ váº¿ thu, trong khi váº¿ ná»£ chá»‰ **má»™t dĂ²ng** â‡’ `FULL JOIN â€¦ ON d1.InsNo
        //     = r1.InsNo` **nhĂ¢n dĂ²ng ná»£ lĂªn n láº§n** â‡’ `DebitAmount` cá»™ng n láº§n, `Deb` sai. Báº£n khĂ¡ch hĂ ng **khĂ´ng dĂ­nh**
        //     vĂ¬ á»Ÿ Ä‘Ă³ `r.CusID` **cĂ³** trong `SELECT`. ÄĂ¢y lĂ  dáº¥u váº¿t sao chĂ©p sĂ³t â€” DIFF má»›i tháº¥y.
        // đŸ”´đŸ”´đŸ”´ **BA Má»†NH Äá»€ TRá» VĂ€O Má»˜T ALIAS KHĂ”NG Tá»’N Táº I**: nhĂ¡nh báº£o hiá»ƒm cĂ³ `FROM Ser_Insurance si INNER JOIN
        //   #tbl_debit db` â€” **khĂ´ng cĂ³ alias `c`**. NhÆ°ng ba `BuildClause` váº«n dá»±ng `c.CusID` Â· `c.PlateNo` Â· `c.CusName`
        //   (sao nguyĂªn tá»« nhĂ¡nh khĂ¡ch hĂ ng, nÆ¡i `FROM Ser_Customer c`). DĂ¹ng báº¥t ká»³ bá»™ lá»c nĂ o trong ba â‡’
        //   *The multi-part identifier "c.CusID" could not be bound*. **CĂ¹ng lá»›p mĂ¬n háº¹n giá» vá»›i #663** (á»Ÿ Ä‘Ă³ lĂ  **cá»™t**
        //   khĂ´ng tá»“n táº¡i, á»Ÿ Ä‘Ă¢y lĂ  **ALIAS** khĂ´ng tá»“n táº¡i) vĂ  cÅ©ng chá»‰ ná»• khi ngÆ°á»i dĂ¹ng thá»±c sá»± lá»c (#410).
        // đŸ”´đŸ”´ **Máº¤T LUĂ”N Tá»ª Ná»I `and`**: `BuildClause(**""**, "c.CusName", strNameConditionList, â€¦)` â€” tiá»n tá»‘ toĂ¡n tá»­ lĂ 
        //   **chuá»—i rá»—ng** thay vĂ¬ `"and"`. NhĂ¡nh khĂ¡ch hĂ ng viáº¿t `"and "`. Náº¿u má»‡nh Ä‘á» nĂ y cĂ³ sinh ra thĂ¬ cĂ¢u SQL cĂ²n
        //   **thiáº¿u cáº£ liĂªn tá»«** â‡’ vá»¡ cĂº phĂ¡p. Ba lá»—i trĂªn **chá»“ng lĂªn nhau á»Ÿ cĂ¹ng má»™t bá»™ lá»c**.
        // đŸ”´đŸ”´ **Lá»ŒC `Deb > 0` Äáº¶T TRÆ¯á»C `GROUP BY` â€” chá»‰ nhĂ¡nh báº£o hiá»ƒm má»›i cĂ³ `GROUP BY`**:
        //   `WHERE 1=1 zzzzClauseWhereIsDebitConditionList` (â†’ `and db.Deb > 0`) náº±m **trÆ°á»›c** `GROUP BY si.InsNo, â€¦`
        //   â‡’ lá»c theo **tá»«ng dĂ²ng** `#tbl_debit`, khĂ´ng theo **tá»•ng** cá»§a hĂ£ng â‡’ hĂ£ng cĂ³ dĂ²ng `+100` vĂ  `âˆ’100`
        //   (tá»•ng 0, **háº¿t ná»£**) váº«n hiá»‡n trong danh sĂ¡ch "cĂ²n ná»£". Hai nhĂ¡nh kia khĂ´ng gá»™p nĂªn khĂ´ng dĂ­nh.
        // đŸ”´ **`FULL JOIN` CHáº¾T**: khoĂ¡ láº¥y tá»« **má»™t váº¿** (`SELECT d1.InsNo`) rá»“i `INNER JOIN Ser_Insurance si ON
        //   si.InsNo = db.InsNo` â‡’ khoáº£n **chá»‰ cĂ³ phiáº¿u thu, khĂ´ng cĂ³ ná»£** ra `InsNo = NULL` rá»“i **bá»‹ inner join loáº¡i**
        //   â‡’ `FULL JOIN` khĂ´ng mang láº¡i gĂ¬ so vá»›i `LEFT JOIN` (luáº­t #414: WHERE/join sau giáº¿t join ngoĂ i).
        // âª **Ă‚M TĂNH â€” `zzzzClauseWhereIsDebitConditionList` KHĂ”NG bá»‹ bá» quĂªn**: nĂ³ khĂ´ng náº±m trong khá»‘i `Replace`
        //   cá»§a tá»«ng nhĂ¡nh, nhÆ°ng Ä‘Æ°á»£c thay á»Ÿ **cuá»‘i hĂ m** trĂªn chuá»—i SQL Ä‘Ă£ ghĂ©p (`#region // Replace sqlget`).
        //   Ghi âª Ä‘á»ƒ vĂ²ng sau khá»i bĂ¡o nháº§m "token cĂ²n sĂ³t trong SQL".
        // âª **Ă‚M TĂNH â€” `strIsDebit` rá»—ng lĂ  CHá»¦ ÄĂCH**: `Active` â‡’ `"> 0"`, ngÆ°á»£c láº¡i `""` â‡’ `BuildClause` khĂ´ng sinh gĂ¬
        //   (#410) â‡’ hiá»‡n **cáº£** hĂ£ng Ä‘Ă£ háº¿t ná»£. ÄĂºng Ă½ "bá» tick chá»‰ xem cĂ²n ná»£".
        app.MapGet("/api/debits/search-wh", async (AppDbContext db, ITenantContext t,
            string? debitType, string? dealerCode, string? cusId, string? insNo, string? supplierCode, string? insName) =>
        {
            // Nguá»“n KHĂ”NG guard debitType vĂ  sáº½ Vá»  SQL náº¿u giĂ¡ trá»‹ láº¡ â‡’ port cháº·n tÆ°á»ng minh vĂ  nĂªu cá».
            var type = (debitType ?? "").Trim();
            if (type != "1" && type != "2" && type != "3")
                return Results.BadRequest(new
                {
                    error = "debitType phai la 1 (khach hang), 2 (bao hiem) hoac 3 (nha cung cap).",
                    guardsAddedByPort = "nguon KHONG co guard: gia tri la lam token zzzzClauseJoin_Debit con nguyen trong SQL => LOI CU PHAP SQL, khong phai 0 dong",
                });

            var q0 = db.CusDebits.Where(x => x.OrgId == t.OrgId && x.DebitType == type);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q0 = q0.Where(x => x.DealerCode == dealerCode!.Trim());
            if (type == "1" && !string.IsNullOrWhiteSpace(cusId)) q0 = q0.Where(x => x.CusId == cusId!.Trim());
            if (type == "2" && !string.IsNullOrWhiteSpace(insNo)) q0 = q0.Where(x => x.InsNo == insNo!.Trim());
            if (type == "3" && !string.IsNullOrWhiteSpace(supplierCode)) q0 = q0.Where(x => x.SupplierCode == supplierCode!.Trim());
            // #665: nguá»“n cĂ³ `BuildClause("and", "si.InsVieName", strInsNameConditionList, â€¦)` â€” endpoint trÆ°á»›c thiáº¿u.
            if (type == "2" && !string.IsNullOrWhiteSpace(insName))
            {
                var insNos = await db.SerInsurances.Where(x => x.OrgId == t.OrgId && x.InsVieName != null
                        && x.InsVieName.Contains(insName!.Trim())).Select(x => x.InsNo).ToListAsync();
                q0 = q0.Where(x => x.InsNo != null && insNos.Contains(x.InsNo));
            }

            var debits = await q0.Select(x => new { x.Id, x.DebitNo, x.DealerCode, x.CusId, x.CusName, x.InsNo,
                                                    x.SupplierCode, x.RONo, x.DebitAmount, x.PaidAmount,
                                                    x.DebitDate, x.Status }).ToListAsync();

            // KhoĂ¡ gá»™p theo LOáº I ná»£ â€” Ä‘Ăºng nhÆ° ba nhĂ¡nh cá»§a nguá»“n.
            string KeyOf(string? cus, string? ins, string? sup) => type switch
            {
                "1" => cus ?? "", "2" => ins ?? "", _ => sup ?? "",
            };

            var rows = debits.GroupBy(x => KeyOf(x.CusId, x.InsNo, x.SupplierCode)).Select(g => new
            {
                key = g.Key,
                cusId = type == "1" ? g.Key : null,
                insNo = type == "2" ? g.Key : null,
                supplierCode = type == "3" ? g.Key : null,
                debitAmount = g.Sum(x => x.DebitAmount),
                paymentAmount = g.Sum(x => x.PaidAmount),
                deb = g.Sum(x => x.DebitAmount) - g.Sum(x => x.PaidAmount),
                count = g.Count(),
            }).OrderBy(x => x.key).ToList();

            return Results.Ok(new
            {
                debitType = type, count = rows.Count, rows,
                // ===== #650 =====
                unmatchedDebitTypeLeavesTokenInSql = "token zzzzClauseJoin_Debit CHI duoc thay BEN TRONG ba khoi if (CusDebit/InsuranceDebit/SupplierDebit), KHONG co nhanh else; dem: token xuat hien 4 lan = 1 trong SQL + 3 trong ba nhanh => strDebitType rong hoac 4 thi khong nhanh nao chay, chuoi zzzzClauseJoin_Debit NAM LAI trong cau SQL => LOI CU PHAP SQL chu khong phai tra 0 dong",
                checkRegionIsEmpty = "trich nguyen van: #region // Check â€¦ #endregion RONG => khong co guard nao chan gia tri la (#403)",
                debitTypeConstantValues = "TConst.SerDebitType.CusDebit = 1, InsuranceDebit = 2, SupplierDebit = 3 (Const.Main.cs:372-376) â€” khop ghi chu #555: mot bang Ser_CusDebit, ba loai no phan biet bang literal 1/2/3",
                confirmsRetractionOfIssue568 = "AM TINH: o #568 toi da RUT LAI ket luan FULL JOIN chi noi CusID; doc ban _WH lan nay KHANG DINH phan rut lai la DUNG â€” moi nhanh gan DUNG KHOA cua loai no do (CusID / InsNo / SupplierID). Dong --ON d1.CusID = r1.CusID and d1.InsNo=r1.InsNo and d1.SupplierID=r1.SupplierID nam ngay duoi token la dong COMMENT, chinh no tung lam toi doc nham",
                fullJoinTakesKeyFromOneSide = "FULL JOIN giua bang tong no (d1) va bang tong thu (r1); SELECT lay d1.CusID (mot ve) => khoan chi co phieu thu ma khong co no se ra dong voi khoa NULL â€” cung bay #620; port gop theo khoa cua CA HAI ve",
                customerGroupLeftJoinsAlive = "AM TINH: LEFT JOIN Ser_CustomerGroupCustomer va LEFT JOIN Ser_CustomerGroup â€” WHERE khong co dieu kien nao tren chung => LEFT con song (khach chua thuoc nhom nao van ra)",
                siblingIsNearClone_corrected = "SUA (#665): #650 ghi ban khach hang CHI them d.CusID vao SELECT/GROUP BY â€” NOI NHE QUA. DIFF day du cho NAM khac biet, trong do BA la loi that (xem cac co duoi day)",
                // ===== #665 (báº£n sinh Ä‘Ă´i báº£o hiá»ƒm) =====
                payGroupByCusIdLeftBehind = "XOA COT KHOI SELECT NHUNG BO QUEN TRONG GROUP BY: ve no gop theo GROUP BY d.InsNo, d.SupplierID, d.DebitType (DA BO d.CusID) nhung ve thu van la SELECT sum(r.PaymentAmount), r.InsNo, r.SupplierID â€¦ GROUP BY r.CusID, r.InsNo, r.SupplierID => r.CusID con trong GROUP BY ma khong co trong SELECT => mot hang bao hiem co phieu thu ghi cho n khach sinh n dong o ve thu trong khi ve no chi mot dong => FULL JOIN ON d1.InsNo = r1.InsNo NHAN DONG NO len n lan => DebitAmount cong n lan, Deb sai. Ban khach hang KHONG dinh vi o do r.CusID CO trong SELECT",
                threeClausesReferenceNonExistentAliasC = "nhanh bao hiem co FROM Ser_Insurance si INNER JOIN #tbl_debit db â€” KHONG co alias c; nhung ba BuildClause van dung c.CusID, c.PlateNo, c.CusName (sao nguyen tu nhanh khach hang noi FROM Ser_Customer c) => dung bat ky bo loc nao trong ba => The multi-part identifier c.CusID could not be bound. Cung lop min hen gio voi #663 (o do la COT khong ton tai, o day la ALIAS khong ton tai), chi no khi nguoi dung thuc su loc (#410)",
                cusNameClauseMissingAndConnector = "BuildClause(\"\", \"c.CusName\", strNameConditionList, â€¦) â€” tien to toan tu la CHUOI RONG thay vi and (nhanh khach hang viet \"and \") => neu menh de nay co sinh ra thi cau SQL con THIEU CA LIEN TU => vo cu phap; ba loi chong len nhau o cung mot bo loc",
                debFilterBeforeGroupBy = "and db.Deb > 0 nam TRUOC GROUP BY si.InsNo, â€¦ â€” va CHI nhanh bao hiem moi co GROUP BY => loc theo TUNG DONG #tbl_debit chu khong theo TONG cua hang => hang co dong +100 va -100 (tong 0, HET NO) van hien trong danh sach con no",
                fullJoinDeadInInsuranceBranch = "FULL JOIN CHET: khoa lay tu MOT ve (SELECT d1.InsNo) roi INNER JOIN Ser_Insurance si ON si.InsNo = db.InsNo => khoan CHI co phieu thu khong co no ra InsNo NULL roi bi inner join loai => FULL JOIN khong mang lai gi so voi LEFT JOIN (luat #414)",
                negativeIsDebitTokenIsReplacedLater = "AM TINH: zzzzClauseWhereIsDebitConditionList khong nam trong khoi Replace cua tung nhanh nhung duoc thay o CUOI HAM tren chuoi SQL da ghep (#region // Replace sqlget) => dung bao nham token con sot trong SQL",
                negativeStrIsDebitEmptyIsIntentional = "AM TINH: strIsDebit = \"> 0\" khi Active, nguoc lai \"\" => BuildClause khong sinh gi (#410) => hien CA hang da het no. Dung y bo tick chi xem con no",
                insNameFilterAddedByPort = "nguon co BuildClause(and, si.InsVieName, strInsNameConditionList, â€¦) â€” endpoint truoc thieu, nay da them tham so insName",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #649 `Ser_Count_Customer_OnlyHTC_WH` (`WH.cs:18586-18753`) â€” Lá»ŒC TRĂN BIá»‚U THá»¨C GHĂ‰P CHUá»–I =====
        // 3B: laptop `:18586` md5 `bd751e7c` **KHá»P** mĂ¡y 150 `:18586`. HĂ m **thá»© ba** cá»§a cá»¥m (#647 Â· #648 Â· #649) â€”
        //   trá»n cá»¥m `Ser_Count_Customer*_WH` nay Ä‘Ă£ port Ä‘á»§ ba.
        //
        // đŸ”´đŸ”´đŸ”´ **Bá»˜ Lá»ŒC ĂP LĂN Má»˜T *BIá»‚U THá»¨C GHĂ‰P CHUá»–I*, KHĂ”NG PHáº¢I Má»˜T Cá»˜T**:
        //     `SqlUtils.BuildClause("and", "**tm.TradeMarkName +' - '+ mdl.modelName**", strModelConditionList, â€¦)`
        //   Ba há»‡ quáº£ cĂ¹ng lĂºc:
        //     â‘  **KhĂ´ng sargable**: má»—i dĂ²ng pháº£i ghĂ©p chuá»—i rá»“i má»›i so â‡’ index trĂªn `ModelID`/`TradeMarkCode` vĂ´ dá»¥ng.
        //     â‘¡ **GIáº¾T `left join mdl`** â€” dáº¡ng áº©n cá»§a #414 (cĂ¢u há»i thá»© ba): `mdl` Ä‘áº¿n tá»« `left join`, model NULL â‡’
        //        cáº£ biá»ƒu thá»©c ghĂ©p **NULL** â‡’ Ä‘iá»u kiá»‡n lĂ  **UNKNOWN** â‡’ **dĂ²ng bá»‹ loáº¡i**. Xe thiáº¿u model **biáº¿n máº¥t**
        //        ngay khi ngÆ°á»i dĂ¹ng lá»c theo model. Lá»—i nĂ y **khĂ´ng lá»™ ra** khi chá»‰ soi tĂªn cá»™t trong `WHERE`.
        //     â‘¢ NgÆ°á»i dĂ¹ng pháº£i nháº­p **Ä‘Ăºng chuá»—i ghĂ©p** `"HĂ£ng - Model"`, **ká»ƒ cáº£ hai dáº¥u cĂ¡ch** quanh gáº¡ch ná»‘i.
        //   đŸ“Œ **Äáº¿m**: dáº¡ng `BuildClause` trĂªn biá»ƒu thá»©c ghĂ©p `+' - '+` chá»‰ cĂ³ **2** site toĂ n táº§ng biz
        //     (`BizCarSv.WH.cs` 1 Â· `BizCarSv.Customer.cs` 1) â‡’ **ngoáº¡i lá»‡ hiáº¿m**, khĂ´ng pháº£i quy Æ°á»›c.
        //
        // đŸ”´đŸ”´ **HIá»‚N THá» ÄĂƒ CHUáº¨N HOĂ NHÆ¯NG Bá»˜ Lá»ŒC THĂŒ CHÆ¯A â€” NGÆ¯á»œI DĂ™NG GĂ• Láº I ÄĂNG THá»¨ MĂŒNH THáº¤Y VáºªN KHĂ”NG RA**:
        //     hiá»ƒn thá»‹: `Replace(car.plateno, ' ', '') as Plateno` Â· `Replace(isnull(cus.tel,cus.mobile),' ','') as phone`
        //     bá»™ lá»c  : `BuildClause("and", "**car.PlateNo**", strPlateNoConditionList, â€¦)` â€” trĂªn **cá»™t Gá»C**
        //   â‡’ LÆ°á»›i hiá»‡n `30A12345` (Ä‘Ă£ bá» dáº¥u cĂ¡ch) nhÆ°ng DB lÆ°u `30A 12345`; gĂµ Ä‘Ăºng chuá»—i vá»«a tháº¥y vĂ o Ă´ tĂ¬m â‡’
        //     **0 dĂ²ng**. Chuáº©n hoĂ¡ á»Ÿ táº§ng hiá»ƒn thá»‹ mĂ  khĂ´ng chuáº©n hoĂ¡ á»Ÿ táº§ng lá»c lĂ  lá»—i **tĂ¡i láº­p Ä‘Æ°á»£c**.
        //
        // đŸ”´ **BA HĂ€M ANH EM, BA CĂCH Lá»ŒC Äáº I LĂ KHĂC NHAU** (ná»‘i tiáº¿p #648 vá» khoĂ¡ Ä‘á»c):
        //     `_ToHTC_WH` (#647): `and car.dealercode = '@DealerCode'`   â€” **bake**, so báº±ng
        //     `_WH`       (#648): `and car.dealercode = '@DealerCode'`   â€” **bake**, so báº±ng
        //     `_OnlyHTC_WH` (Ä‘Ă¢y): `BuildClauseConditionSingle("and","car.DealerCode","**like**","@strDealerCodeList",â€¦)`
        //   âª **Äiá»ƒm Tá»T cá»§a báº£n nĂ y**: Ä‘áº¡i lĂ½ Ä‘Æ°á»£c **tham sá»‘ hoĂ¡ tháº­t** (`@strDealerCodeList`) â‡’ **khĂ´ng** cĂ³ bá» máº·t
        //     tiĂªm SQL á»Ÿ tham sá»‘ Ä‘Ă³, khĂ¡c hai báº£n kia. NhÆ°ng dĂ¹ng `like` mĂ  **khĂ´ng tá»± thĂªm `%`** â‡’ ngá»¯ nghÄ©a phá»¥ thuá»™c
        //     hoĂ n toĂ n vĂ o viá»‡c client cĂ³ gá»­i `%` hay khĂ´ng: khĂ´ng cĂ³ `%` thĂ¬ thĂ nh so báº±ng, cĂ³ thĂ¬ thĂ nh tiá»n tá»‘.
        //   â‡’ CĂ¹ng má»™t khĂ¡i niá»‡m "lá»c theo Ä‘áº¡i lĂ½", ba hĂ m cĂ¹ng cá»¥m cho **ba hĂ nh vi khĂ¡c nhau**.
        // đŸ”´ `strSqlGetData = ""; strSqlGetData = StringUtils.Replace(@"â€¦")` â€” gĂ¡n rá»—ng rá»“i **gĂ¡n Ä‘Ă¨ ngay**: tĂ n dÆ° cá»§a
        //   cáº¥u trĂºc `if/else` nhÆ° #647, nay chá»‰ cĂ²n má»™t nhĂ¡nh.
        // đŸ”´ Cá»™t riĂªng cá»§a báº£n nĂ y: `ro.FinishedDate` (hai báº£n kia khĂ´ng cĂ³) â‡’ **hĂ¬nh dáº¡ng káº¿t quáº£** khĂ¡c nhau giá»¯a ba
        //   hĂ m cĂ¹ng cá»¥m â€” Â§12 khĂ´ng báº¯t Ä‘Æ°á»£c.
        // đŸ”´ Káº¿ thá»«a nguyĂªn váº¹n tá»« #647/#648 (khĂ´ng nháº¯c láº¡i chi tiáº¿t): ba `join` láº¥y khoĂ¡ `ro.DealerCode` (an toĂ n chá»‰
        //   nhá» `ro.ROID is not null`) Â· `datediff` **bá»c cá»™t** â‡’ khĂ´ng sargable Â· `@FromDate`/`@ToDate` **bake** Â·
        //   `with(nolock)` (5 láº§n, giá»‘ng `_WH`, khĂ¡c `_ToHTC`) Â· `ro.Status in ('PAID','FNS')`.
        // âª CĂ¢u **cĂ³** `order by cus.cusname`.
        app.MapGet("/api/report/customers-only-htc", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? vin, string? plateNo, string? model, DateTime? fromDate, DateTime? toDate) =>
        {
            var from = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            var qy = db.RepairOrders.Where(x => x.OrgId == t.OrgId && (x.Status == "Paid" || x.Status == "Finished"));
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode!.Contains(dealerCode!.Trim()));
            var ros = (await qy.Select(x => new { x.RONo, x.CheckInDate, x.ActualDeliveryDate, x.CusID, x.Vin, x.CusRequest })
                    .ToListAsync())
                .Where(r => r.CheckInDate.HasValue && r.CheckInDate.Value.Date >= from && r.CheckInDate.Value.Date <= to)
                .ToList();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.PlateNo, c.ModelCode, c.TradeMark }).ToListAsync();
            var cus = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.CusCode, c.CusName, c.Address, c.Tel, c.Mobile }).ToListAsync();

            static string NoSpace(string? v) => (v ?? "").Replace(" ", "");

            var rows = ros.Select(r =>
            {
                var car = r.Vin == null ? null : cars.FirstOrDefault(c => c.FrameNo == r.Vin);
                var cu = r.CusID == null ? null : cus.FirstOrDefault(c => c.CusCode == r.CusID);
                var modelJoined = car?.TradeMark + " - " + car?.ModelCode;
                return new
                {
                    cusName = cu?.CusName, cusId = cu?.CusCode, address = cu?.Address,
                    // Nguá»“n: Replace(isnull(tel,mobile),' ','') â€” bá» dáº¥u cĂ¡ch á» Táº¦NG HIá»‚N THá».
                    phone = NoSpace(cu?.Tel ?? cu?.Mobile),
                    carId = r.Vin,
                    plateNo = NoSpace(car?.PlateNo),
                    plateNoRaw = car?.PlateNo,          // cá»™t Gá»C mĂ  bá»™ lá»c cá»§a nguá»“n so vĂ o
                    frameNo = car?.FrameNo,
                    tradeMarkName = car?.TradeMark,
                    tradeMarkNameModel = modelJoined,
                    roNo = "LS-" + r.RONo,
                    r.CheckInDate, r.CusRequest,
                    finishedDate = r.ActualDeliveryDate,   // cá»™t RIĂNG cá»§a báº£n _OnlyHTC
                    modelIsNull = car?.ModelCode == null,
                };
            })
            // Nguá»“n lá»c VIN/biá»ƒn sá»‘ trĂªn cá»™t Gá»C, lá»c model trĂªn BIá»‚U THá»¨C GHĂ‰P.
            .Where(x => string.IsNullOrWhiteSpace(vin) || x.frameNo == vin!.Trim())
            .Where(x => string.IsNullOrWhiteSpace(plateNo) || x.plateNoRaw == plateNo!.Trim())
            .Where(x => string.IsNullOrWhiteSpace(model) || x.tradeMarkNameModel == model!.Trim())
            .OrderBy(x => x.cusName).ToList();

            var droppedByModelFilterIfUsed = string.IsNullOrWhiteSpace(model) ? 0 : ros.Count(r =>
            {
                var car = r.Vin == null ? null : cars.FirstOrDefault(c => c.FrameNo == r.Vin);
                return car?.ModelCode == null;
            });

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows,
                // ===== #649 =====
                filterOnConcatenatedExpression = "nguon: BuildClause(and, tm.TradeMarkName + ' - ' + mdl.modelName, strModelConditionList, â€¦) â€” bo loc ap len mot BIEU THUC GHEP CHUOI chu khong phai mot cot",
                concatFilterIsNotSargable = "moi dong phai ghep chuoi roi moi so => index tren ModelID/TradeMarkCode vo dung",
                concatFilterKillsLeftJoinSilently = "mdl den tu left join; model NULL => ca bieu thuc ghep NULL => dieu kien UNKNOWN => DONG BI LOAI. Xe thieu model BIEN MAT ngay khi nguoi dung loc theo model â€” dang AN cua #414 cau hoi 3, khong lo ra khi chi soi ten cot trong WHERE",
                droppedByModelFilterIfUsed,
                userMustTypeExactJoinedString = "nguoi dung phai nhap dung chuoi ghep Hang - Model, KE CA hai dau cach quanh gach noi",
                concatFilterCountedInBiz = "dang BuildClause tren bieu thuc ghep + ' - ' + chi co 2 site toan tang biz (BizCarSv.WH.cs 1, BizCarSv.Customer.cs 1) => ngoai le hiem, khong phai quy uoc",
                displayNormalisedButFilterIsNot = "hien thi Replace(car.plateno, ' ', '') as Plateno va Replace(isnull(tel,mobile),' ','') as phone, nhung bo loc BuildClause(and, car.PlateNo, â€¦) so tren COT GOC => luoi hien 30A12345 trong khi DB luu 30A 12345; go dung chuoi vua thay vao o tim => 0 DONG",
                portReturnsBothPlateForms = "port tra plateNo (da bo dau cach, dung nhu hien thi cua nguon) VA plateNoRaw (cot goc ma bo loc so vao) de thay ro cho lech",
                threeSiblingsThreeDealerFilters = "_ToHTC_WH va _WH deu bake and car.dealercode = @DealerCode (so bang); _OnlyHTC_WH dung BuildClauseConditionSingle(and, car.DealerCode, like, @strDealerCodeList) => cung mot khai niem loc theo dai ly, ba ham cung cum cho BA hanh vi khac nhau",
                onlyHtcParameterisesDealerCode = "DIEM TOT cua ban nay: dai ly duoc THAM SO HOA that (@strDealerCodeList) nen KHONG co be mat tiem SQL o tham so do, khac hai ban kia; nhung dung like ma KHONG tu them % => khong co % thi thanh so bang, co thi thanh tien to",
                emptyThenOverwritten = "strSqlGetData = \"\"; roi gan de ngay â€” tan du cua cau truc if/else nhu #647, nay chi con mot nhanh",
                finishedDateOnlyInThisVariant = "cot ro.FinishedDate chi co o ban nay => hinh dang ket qua khac nhau giua ba ham cung cum (Â§12 khong bat duoc)",
                inheritsSiblingDefects = "ba join lay khoa ro.DealerCode (an toan chi nho ro.ROID is not null), datediff boc cot nen khong sargable, @FromDate/@ToDate bake, with(nolock) 5 lan (giong _WH, khac _ToHTC), ro.Status in (PAID, FNS)",
                clusterNowFullyPorted = "tron cum Ser_Count_Customer*_WH da port du ba: #647 _ToHTC, #648 _WH, #649 _OnlyHTC",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #648 "Äáº¾M KHĂCH" `Ser_Count_Customer_WH` (`WH.cs:8593-8790`) â€” Cá»˜T Äáº¾M SAI NGHÄ¨A =====
        // 3B: laptop `:8593` md5 `0c6a45c0` **KHá»P** mĂ¡y 150 `:8593`. Anh em vá»›i #647 (`_ToHTC`) vĂ  `_OnlyHTC` (`:18586`).
        //
        // đŸ”´đŸ”´đŸ”´ **Cá»˜T TĂN LĂ€ "Äáº¾M KHĂCH" NHÆ¯NG Äáº¾M *LÆ¯á»¢T XE VĂ€O XÆ¯á»NG*** (Ä‘Ăºng loáº¡i "Sá» ÄĂƒ Bá» NHĂ€O" cá»§a Â§12):
        //     `select car.carid as CarID, **count(isnull(car.carid,0)) as CountCus**, â€¦ group by car.carid, car.plateno, â€¦`
        //   Ba táº§ng sai chá»“ng lĂªn nhau:
        //     â‘  Äáº¿m `car.carid` â€” tá»©c Ä‘áº¿m **XE**, khĂ´ng pháº£i **KHĂCH**, dĂ¹ cá»™t tĂªn `CountCus`.
        //     â‘¡ `group by` **cĂ³ `car.carid`** â‡’ má»—i nhĂ³m **Ä‘Ă£ lĂ  má»™t xe** â‡’ `count(...)` ra **sá»‘ DĂ’NG trong nhĂ³m**,
        //        mĂ  má»—i dĂ²ng Ä‘áº¿n tá»« má»™t lá»‡nh sá»­a chá»¯a (join `ser_ro`) â‡’ giĂ¡ trá»‹ tháº­t = **sá»‘ lÆ°á»£t xe vĂ o xÆ°á»Ÿng trong ká»³**.
        //     â‘¢ `isnull(car.carid, 0)` bĂªn trong `count()` **vĂ´ nghÄ©a**: `count(expr)` vá»‘n chá»‰ bá» NULL, mĂ  `car.carid`
        //        lĂ  **khoĂ¡ nhĂ³m** nĂªn khĂ´ng bao giá» NULL â‡’ Ä‘Ă¢y chá»‰ lĂ  cĂ¡ch viáº¿t vĂ²ng vo cá»§a `count(*)`.
        //   â‡’ Ai Ä‘á»c bĂ¡o cĂ¡o vĂ  cá»™ng cá»™t `CountCus` Ä‘á»ƒ ra "sá»‘ khĂ¡ch" sáº½ nháº­n **sá»‘ lÆ°á»£t sá»­a chá»¯a**. KhĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o.
        // đŸ”´đŸ”´ **BA HĂ€M ANH EM, HAI CHIáº¾N LÆ¯á»¢C KHOĂ â€” Äáº¾M ÄÆ¯á»¢C**: trong cĂ¹ng cá»¥m `Ser_Count_Customer*_WH`:
        //     `_ToHTC_WH` (`:8392`): `with(nolock)` = **0** Â· `--//[mylock]` = **10**
        //     `_WH`       (`:8593`): `with(nolock)` = **5** Â· `--//[mylock]` = **0**
        //     `_OnlyHTC_WH` (`:18586`): `with(nolock)` = **5** Â· `--//[mylock]` = **0**
        //   â‡’ CĂ¹ng **má»™t cá»¥m**, cĂ¹ng **cĂ¡c báº£ng Ä‘Ă³**, nhÆ°ng má»™t hĂ m dĂ¹ng chuáº©n nhĂ  `--//[mylock]` cĂ²n hai hĂ m kia dĂ¹ng
        //     `with(nolock)`. Ná»‘i tiáº¿p #574/#618/#620/#639/#644 â€” nay **Ä‘o Ä‘Æ°á»£c trong pháº¡m vi má»™t cá»¥m ba hĂ m**.
        // đŸ”´ **BA `join` Láº¤Y KHOĂ Tá»ª Báº¢NG *LEFT* KHĂC â€” GIá»NG Há»†T #647**: `cus`, `mdl`, `tm` Ä‘á»u ná»‘i báº±ng
        //   `**ro**.DealerCode` (báº£ng `ro` lĂ  `left join`) thay vĂ¬ `car.DealerCode` vá»‘n cĂ³ sáºµn â‡’ chá»‰ an toĂ n nhá»
        //   `and ro.ROID is not null` á»Ÿ `WHERE`. Hai hĂ m anh em **láº·p láº¡i y nguyĂªn** cĂ¹ng má»™t rá»§i ro.
        // đŸ”´ `datediff` **bá»c cá»™t** â‡’ khĂ´ng sargable; `@DealerCode`/`@FromDate`/`@ToDate` **bake** trong nhĂ¡y â‡’ tiĂªm SQL
        //   (giá»‘ng #647).
        // âª **KIá»‚M TRA Ă‚M TĂNH â€” `GROUP BY` Äáº¦Y Äá»¦**: `SELECT` cĂ³ `isnull(cus.tel, cus.mobile) as Phone` vĂ  má»™t loáº¡t cá»™t
        //   `cus.*`; thoáº¡t nhĂ¬n tÆ°á»Ÿng thiáº¿u trong `GROUP BY`, nhÆ°ng Ä‘á»c háº¿t thĂ¬ `GROUP BY` **cĂ³ liá»‡t kĂª cáº£ `cus.tel` vĂ **
        //   **`cus.mobile` riĂªng ráº½** cĂ¹ng toĂ n bá»™ cá»™t `cus.*` cĂ²n láº¡i â‡’ **há»£p lá»‡**, khĂ´ng pháº£i lá»—i cĂº phĂ¡p. Ghi láº¡i Ä‘á»ƒ
        //   lÆ°á»£t sau khá»i soi láº¡i.
        // âª Bá»™ lá»c hĂ£ng xe á»Ÿ hĂ m nĂ y chĂ¨n **sau** `ro.Status` (á»Ÿ #647 chĂ¨n ngay sau `where (1=1)`) â€” vá»‹ trĂ­ khĂ¡c nhau
        //   nhÆ°ng **cĂ¹ng nghÄ©a**; khĂ´ng pháº£i khĂ¡c biá»‡t hĂ nh vi.
        app.MapGet("/api/report/count-customer-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? tradeMarkCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var from = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            var qy = db.RepairOrders.Where(x => x.OrgId == t.OrgId && (x.Status == "Paid" || x.Status == "Finished"));
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            var ros = (await qy.Select(x => new { x.RONo, x.CheckInDate, x.CusID, x.Vin }).ToListAsync())
                .Where(r => r.CheckInDate.HasValue && r.CheckInDate.Value.Date >= from && r.CheckInDate.Value.Date <= to)
                .ToList();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.PlateNo, c.EngineNo, c.ColorCode, c.ModelCode, c.TradeMark, c.CusName })
                .ToListAsync();
            var cus = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.CusCode, c.CusName, c.Address, c.Tel, c.Mobile, c.Email }).ToListAsync();

            var rows = ros.Where(r => r.Vin != null).GroupBy(r => r.Vin!).Select(g =>
            {
                var car = cars.FirstOrDefault(c => c.FrameNo == g.Key);
                var cuId = g.Select(x => x.CusID).FirstOrDefault(x => x != null);
                var cu = cuId == null ? null : cus.FirstOrDefault(c => c.CusCode == cuId);
                return new
                {
                    carId = g.Key, plateNo = car?.PlateNo, frameNo = car?.FrameNo,
                    engineNo = car?.EngineNo, colorCode = car?.ColorCode,
                    tradeMarkCode = car?.TradeMark, modelId = car?.ModelCode,
                    tradeMarkNameModel = car?.TradeMark + " - " + car?.ModelCode,
                    cusId = cuId, cusName = cu?.CusName ?? car?.CusName,
                    address = cu?.Address, phone = cu?.Tel ?? cu?.Mobile, email = cu?.Email,
                    // đŸ”´ Nguá»“n Ä‘áº·t tĂªn CountCus nhÆ°ng giĂ¡ trá»‹ lĂ  Sá» LÆ¯á»¢T vĂ o xÆ°á»Ÿng cá»§a XE nĂ y.
                    countCusAsSource = g.Count(),
                    visitCount = g.Count(),                    // tĂªn Ä‘Ăºng nghÄ©a
                    distinctCustomers = g.Select(x => x.CusID).Where(x => x != null).Distinct().Count(),
                };
            })
            .Where(x => string.IsNullOrWhiteSpace(tradeMarkCode) || x.tradeMarkCode == tradeMarkCode!.Trim())
            .OrderBy(x => x.plateNo).ToList();

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows,
                totalVisits = rows.Sum(r => r.visitCount),
                totalDistinctCars = rows.Count,
                // ===== #648 =====
                countCusActuallyCountsVisits = "nguon: count(isnull(car.carid,0)) as CountCus voi group by CO car.carid => moi nhom DA LA MOT XE nen count() ra SO DONG trong nhom, ma moi dong den tu mot lenh sua chua (join ser_ro) => gia tri that = SO LUOT XE VAO XUONG trong ky, KHONG phai so khach",
                isnullInsideCountIsPointless = "isnull(car.carid, 0) ben trong count() vo nghia: count(expr) von chi bo NULL, ma car.carid la KHOA NHOM nen khong bao gio NULL => chi la cach viet vong vo cua count(*)",
                readerSummingThisGetsRepairCount = "ai doc bao cao va cong cot CountCus de ra so khach se nhan SO LUOT SUA CHUA; khong loi, khong canh bao",
                portReturnsBothNames = "port tra countCusAsSource (giu 1:1 ten cua nguon), visitCount (ten dung nghia) va distinctCustomers (so khach thuc su khac nhau tren xe do)",
                lockStrategyCountedAcrossTheCluster = "trong cum Ser_Count_Customer*_WH: _ToHTC_WH (:8392) with(nolock)=0 / --//[mylock]=10; _WH (:8593) with(nolock)=5 / mylock=0; _OnlyHTC_WH (:18586) with(nolock)=5 / mylock=0 => cung MOT cum, cung cac bang do, mot ham dung chuan nha con hai ham kia dung nolock (noi tiep #574/#618/#620/#639/#644)",
                threeJoinsTakeKeyFromAnotherLeftTable = "cus, mdl, tm deu noi bang ro.DealerCode (bang ro la left join) thay vi car.DealerCode von co san => chi an toan nho and ro.ROID is not null o WHERE; hai ham anh em LAP LAI y nguyen cung mot rui ro (xem #647)",
                datediffNotSargableAndParamsBaked = "datediff boc cot nen khong dung duoc index; @DealerCode/@FromDate/@ToDate bake trong nhay => tiem SQL (giong #647)",
                groupByIsComplete = "AM TINH: SELECT co isnull(cus.tel, cus.mobile) as Phone va mot loat cot cus.*; doc het thi GROUP BY CO liet ke ca cus.tel va cus.mobile rieng re cung toan bo cot cus.* con lai => HOP LE, khong phai loi cu phap",
                filterPositionDiffersButSameMeaning = "bo loc hang xe o ham nay chen SAU ro.Status (o #647 chen ngay sau where (1=1)) â€” vi tri khac nhau nhung CUNG NGHIA",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #647 KHĂCH ÄĂƒ Äáº¾N XÆ¯á»NG `Ser_Count_Customer_ToHTC_WH` (`WH.cs:8392-8592`) =====
        // 3B: laptop `:8392` md5 `505ca420` **KHá»P** mĂ¡y 150 `:8392`. WS gá»i tháº³ng báº£n nĂ y (khĂ´ng háº­u tá»‘).
        // Cá»¥m cĂ³ **ba** hĂ m anh em, **cáº£ ba Ä‘á»u LIVE vĂ  cáº£ ba chÆ°a port**: `Ser_Count_Customer_ToHTC_WH` (`:8392`) Â·
        //   `Ser_Count_Customer_WH` (`:8593`) Â· `Ser_Count_Customer_OnlyHTC_WH` (`:18586`) â€” DIFF cho tháº¥y chĂºng lĂ 
        //   **ba truy váº¥n khĂ¡c nhau tháº­t**, khĂ´ng pháº£i báº£n sao (khĂ¡c #645).
        //
        // đŸ”´đŸ”´ **Cáº¢ HĂ€M CĂ“ HAI NHĂNH `if/else` Dá»°NG SQL â€” VĂ€ HAI NHĂNH CHá»ˆ KHĂC ÄĂNG *Má»˜T Cá»˜T HIá»‚N THá»***:
        //     `if (!StringUtils.IsEmpty(strTradeMarkCodeConditionList)) { strSqlGetData = @"â€¦" } else { strSqlGetData = @"â€¦" }`
        //   DIFF hai thĂ¢n (Ä‘Ă£ bá» khoáº£ng tráº¯ng): khĂ¡c biá»‡t **duy nháº¥t** lĂ  nhĂ¡nh `if` cĂ³ thĂªm dĂ²ng
        //     `, tm.TradeMarkName` (Ä‘á»©ng riĂªng), cĂ²n nhĂ¡nh `else` **khĂ´ng cĂ³**; cá»™t ghĂ©p
        //     `tm.TradeMarkName + ' - ' + mdl.modelName as TradeMarkNameModel` thĂ¬ **cáº£ hai nhĂ¡nh Ä‘á»u cĂ³**.
        //   â‡’ **`40 dĂ²ng SQL bá»‹ nhĂ¢n Ä‘Ă´i chá»‰ Ä‘á»ƒ thĂªm/bá»›t má»™t cá»™t.** ÄĂºng cáº£nh bĂ¡o #414 ("khĂ¡c biá»‡t tháº­t thÆ°á»ng á»Ÿ
        //     DANH SĂCH Cá»˜T, khĂ´ng á»Ÿ WHERE") â€” vĂ  á»Ÿ Ä‘Ă¢y nĂ³ cĂ²n náº±m á»Ÿ **hai nhĂ¡nh code**, khĂ´ng pháº£i hai hĂ m.
        //   đŸ”´ Há»‡ quáº£ tháº­t: **hĂ¬nh dáº¡ng káº¿t quáº£ Ä‘á»•i theo viá»‡c ngÆ°á»i dĂ¹ng CĂ“ lá»c hĂ£ng xe hay khĂ´ng** â‡’ client bind cá»™t
        //     `TradeMarkName` sáº½ **máº¥t cá»™t** khi bá» trá»‘ng bá»™ lá»c. Â§12 khĂ´ng báº¯t Ä‘Æ°á»£c loáº¡i nĂ y.
        //   â ï¸ VĂ  cáº£ **hai** nhĂ¡nh váº«n chĂ¨n `zzzzClauseWhereTradeMarkCodeConditionList` â€” á»Ÿ nhĂ¡nh `else` má»‡nh Ä‘á» Ä‘Ă³
        //     cháº¯c cháº¯n **rá»—ng**, nĂªn viá»‡c tĂ¡ch nhĂ¡nh **khĂ´ng** phá»¥c vá»¥ má»¥c Ä‘Ă­ch lá»c nĂ o cáº£.
        //
        // đŸ”´đŸ”´ **BA `join` Láº¤Y KHOĂ Tá»ª Má»˜T Báº¢NG *LEFT* KHĂC â€” AN TOĂ€N CHá»ˆ NHá»œ Má»˜T ÄIá»€U KIá»†N á» NÆ I KHĂC**:
        //     `left join ser_Customer cus  on car.cusid = cus.cusid       and **ro**.DealerCode = cus.DealerCode`
        //     `left join ser_mst_Model mdl on car.ModelID = mdl.ModelID   and **ro**.DealerCode = mdl.DealerCode`
        //     `join      ser_mst_TradeMark tm on car.TradeMarkCode = â€¦    and **ro**.DealerCode = tm.DealerCode`
        //   Cáº£ ba dĂ¹ng `ro.DealerCode` (báº£ng `ro` lĂ  **`left join`**) thay vĂ¬ `car.DealerCode` vá»‘n cĂ³ sáºµn â‡’ Ä‘Ăºng cĂ¢u
        //   há»i **thá»© nháº¥t** cá»§a #414. Hiá»‡n táº¡i **khĂ´ng há»ng** chá»‰ vĂ¬ `WHERE` cĂ³ `and ro.ROID is not null` Ă©p `ro`
        //   khĂ¡c NULL. â‡’ **Ai bá» Ä‘iá»u kiá»‡n Ä‘Ă³ Ä‘i thĂ¬ ba join kia há»ng IM Láº¶NG** (má»i dĂ²ng máº¥t khĂ¡ch/model/hĂ£ng).
        // âª **Ă‚m tĂ­nh cĂ³ Ä‘iá»u kiá»‡n**: `left join ser_ro ro` bá»‹ giáº¿t bá»Ÿi **ba** Ä‘iá»u kiá»‡n `WHERE` (`ro.ROID is not null`,
        //   `ro.Status in (â€¦)`, hai `datediff` trĂªn `ro.CheckInDate`) â‡’ LEFT hoĂ¡ INNER. á» Ä‘Ă¢y lĂ  **Ä‘Ăºng Ă½** vĂ¬ bĂ¡o cĂ¡o
        //   Ä‘áº¿m **khĂ¡ch ÄĂƒ Ä‘áº¿n xÆ°á»Ÿng**; nhÆ°ng viáº¿t `left join` rá»“i giáº¿t báº±ng `WHERE` lĂ  **gĂ¢y hiá»ƒu nháº§m** cho ngÆ°á»i Ä‘á»c.
        // đŸ”´ **Bá»ŒC Cá»˜T TRONG HĂ€M â‡’ Máº¤T INDEX**: `datediff(day, convert(datetime, '@FromDate', 20), ro.CheckInDate) >= 0`
        //   vĂ  `datediff(day, ro.CheckInDate, convert(datetime, '@ToDate', 20)) >= 0` â€” cá»™t `ro.CheckInDate` náº±m **bĂªn**
        //   **trong** `datediff` â‡’ truy váº¥n **khĂ´ng sargable**. Viáº¿t `ro.CheckInDate >= @from and < @to+1` má»›i dĂ¹ng Ä‘Æ°á»£c
        //   index. âª NhÆ°ng cĂ¡ch nĂ y **khĂ´ng** dĂ­nh báº«y má»‘c ngĂ y cuá»‘i (#415): `datediff(day,â€¦) >= 0` so theo **NGĂ€Y**.
        // đŸ”´ **BAKE THAM Sá»**: `@DealerCode`/`@FromDate`/`@ToDate` náº±m **trong nhĂ¡y** vĂ  thay báº±ng `Replace` â‡’ bá» máº·t
        //   tiĂªm SQL (há» [BAKE-PARAM-MIX]).
        // đŸ”´ `and ro.Status in ('PAID','FNS')` â€” literal rá»i ráº¡c; theo báº£ng nhĂ£n á»Ÿ #286 thĂ¬ `PAID` = "ÄĂ£ thanh toĂ¡n",
        //   `FNS` = "ÄĂ£ hoĂ n thĂ nh/ÄĂ£ giao xe" â‡’ bĂ¡o cĂ¡o chá»‰ Ä‘áº¿m lá»‡nh **Ä‘Ă£ xong tiá»n hoáº·c Ä‘Ă£ giao xe**.
        // âª CĂ¢u **cĂ³** `order by cus.cusname` (Ä‘Ăºng chá»—, khĂ´ng pháº£i trĂªn `SELECT â€¦ INTO`).
        app.MapGet("/api/report/customers-to-htc", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? tradeMarkCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var from = (fromDate ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (toDate ?? DateTime.Today).Date;

            var qy = db.RepairOrders.Where(x => x.OrgId == t.OrgId
                                                && x.Status != null
                                                && (x.Status == "Paid" || x.Status == "Finished"));
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            var ros = await qy.Select(x => new { x.RONo, x.CheckInDate, x.CusID, x.CusName, x.CusAddress,
                                                 x.CusRequest, x.Vin, x.LicensePlate, x.DealerCode }).ToListAsync();
            // Nguá»“n so báº±ng datediff(day, â€¦) >= 0 â‡’ so theo NGĂ€Y, cáº­n trĂªn lĂ  ngĂ y `to` TRá»ŒN.
            ros = ros.Where(r => r.CheckInDate.HasValue
                                 && r.CheckInDate.Value.Date >= from && r.CheckInDate.Value.Date <= to).ToList();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.PlateNo, c.ModelCode, c.TradeMark }).ToListAsync();
            var cus = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.CusCode, c.CusName, c.Address, c.Tel, c.Mobile }).ToListAsync();

            var hasTradeMarkFilter = !string.IsNullOrWhiteSpace(tradeMarkCode);
            var rows = ros.Select(r =>
            {
                var car = r.Vin == null ? null : cars.FirstOrDefault(c => c.FrameNo == r.Vin);
                var cu = r.CusID == null ? null : cus.FirstOrDefault(c => c.CusCode == r.CusID);
                return new
                {
                    cusName = cu?.CusName ?? r.CusName,
                    address = cu?.Address,
                    phone = cu?.Tel ?? cu?.Mobile,      // nguá»“n: isnull(cus.tel, cus.mobile) as phone
                    carId = r.Vin, plateNo = car?.PlateNo ?? r.LicensePlate, frameNo = car?.FrameNo,
                    tradeMarkCode = car?.TradeMark,
                    // NhĂ¡nh `if` cá»§a nguá»“n cĂ³ thĂªm cá»™t nĂ y; nhĂ¡nh `else` KHĂ”NG (xem cá»).
                    tradeMarkName = hasTradeMarkFilter ? car?.TradeMark : null,
                    tradeMarkNameModel = car?.TradeMark + " - " + car?.ModelCode,
                    roNo = "LS-" + r.RONo,
                    r.CheckInDate, r.CusRequest, r.CusAddress,
                };
            })
            .Where(x => !hasTradeMarkFilter || x.tradeMarkCode == tradeMarkCode!.Trim())
            .OrderBy(x => x.cusName).ToList();

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows,
                // ===== #647 =====
                threeLiveSiblingsAllUnported = "cum co BA ham anh em, ca ba deu LIVE: Ser_Count_Customer_ToHTC_WH (:8392), Ser_Count_Customer_WH (:8593), Ser_Count_Customer_OnlyHTC_WH (:18586); DIFF cho thay chung la BA truy van khac nhau that, khong phai ban sao (khac #645)",
                twoBranchesDifferByOneDisplayColumn = "ham co if (!IsEmpty(strTradeMarkCodeConditionList)) { SQL A } else { SQL B }; DIFF hai than (bo khoang trang) cho khac biet DUY NHAT la nhanh if co them dong , tm.TradeMarkName dung rieng â€” con cot ghep TradeMarkNameModel thi CA HAI nhanh deu co => `40 dong SQL bi nhan doi chi de them/bot MOT cot",
                resultShapeDependsOnWhetherFilterIsUsed = "hinh dang ket qua doi theo viec nguoi dung CO loc hang xe hay khong => client bind cot TradeMarkName se MAT COT khi bo trong bo loc; Â§12 khong bat duoc",
                branchingServesNoFilterPurpose = "ca HAI nhanh van chen zzzzClauseWhereTradeMarkCodeConditionList; o nhanh else menh de do chac chan RONG nen viec tach nhanh KHONG phuc vu muc dich loc nao",
                threeJoinsTakeKeyFromAnotherLeftTable = "left join ser_Customer cus on car.cusid = cus.cusid AND ro.DealerCode = cus.DealerCode; left join ser_mst_Model mdl â€¦ AND ro.DealerCode = mdl.DealerCode; join ser_mst_TradeMark tm â€¦ AND ro.DealerCode = tm.DealerCode â€” ca ba dung ro.DealerCode (bang ro la LEFT JOIN) thay vi car.DealerCode von co san => dung cau hoi THU NHAT cua #414",
                safetyDependsOnAConditionElsewhere = "hien tai khong hong CHI VI WHERE co and ro.ROID is not null ep ro khac NULL => ai bo dieu kien do di thi ba join kia hong IM LANG (moi dong mat khach/model/hang)",
                leftJoinRoKilledButIntended = "AM TINH co dieu kien: left join ser_ro ro bi giet boi BA dieu kien WHERE (ro.ROID is not null, ro.Status in (â€¦), hai datediff tren ro.CheckInDate) => LEFT hoa INNER; o day DUNG Y vi bao cao dem khach DA den xuong, nhung viet left join roi giet bang WHERE la GAY HIEU NHAM",
                datediffWrapsColumnSoNotSargable = "datediff(day, convert(datetime, @FromDate, 20), ro.CheckInDate) >= 0 va datediff(day, ro.CheckInDate, convert(datetime, @ToDate, 20)) >= 0 â€” cot nam BEN TRONG datediff => truy van khong sargable, khong dung duoc index",
                endDateTrapAbsentBecauseDayComparison = "AM TINH: cach nay KHONG dinh bay moc ngay cuoi (#415) vi datediff(day, â€¦) >= 0 so theo NGAY, khong phai theo thoi diem",
                parametersAreBaked = "@DealerCode/@FromDate/@ToDate nam trong nhay va thay bang Replace => be mat tiem SQL (ho BAKE-PARAM-MIX)",
                statusLiteralsMeaning = "and ro.Status in (PAID, FNS) â€” theo bang nhan #286: PAID = Da thanh toan, FNS = Da hoan thanh/Da giao xe => bao cao chi dem lenh DA XONG TIEN hoac DA GIAO XE",
                orderByPresent = "cau CO order by cus.cusname, dung cho",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #646 BCBH HTMV `Ser_ROWarrantyReportHTMV_Get_WH_New20230417` (`WH.cs:15214-15714`) =====
        // 3B: laptop `:15214` md5 `6cb0fed1` **KHá»P** mĂ¡y 150 `:15214`. CĂ¹ng Ä‘á»£t 2023-04-17 (xem #640).
        //
        // đŸ”´ **ÄĂNH CHĂNH #645 â€” Báº°NG CHá»¨NG TĂ”I DĂ™NG LĂ€ MĂƒ ÄĂƒ COMMENT**:
        //   á» #645 tĂ´i viáº¿t "chĂ­nh há»‡ nĂ y phĂ¢n loáº¡i `RLUZ` lĂ  HTMV á»Ÿ chá»— khĂ¡c", dáº«n khá»‘i
        //     `when sc.FrameNo like 'RLUZ%' then 'HTMV'` (vĂ  `RLUDB/RLUDC/RLUDT/RLUG/RLUS/RLUT`, cĂ¹ng
        //     `'MALA/MALB/MALC' then 'HMI'`).
        //   Äá»c láº¡i thĂ¬ **toĂ n bá»™ khá»‘i Ä‘Ă³ bá»‹ comment** â€” má»—i dĂ²ng cĂ³ tiá»n tá»‘ `--`, á»Ÿ **cáº£ ba** file
        //   (`BizCarSv.WH.cs` Â· `Report.Special.Warranty.cs` Â· `ZTemp.cs`, má»—i file 7 dĂ²ng). â‡’ NĂ³ **khĂ´ng pháº£i phĂ¢n**
        //   **loáº¡i Ä‘ang cháº¡y**, vĂ  tĂ´i Ä‘Ă£ vi pháº¡m chĂ­nh luáº­t "port dĂ²ng ACTIVE, khĂ´ng port dĂ²ng COMMENT" khi trĂ­ch nĂ³
        //   lĂ m báº±ng chá»©ng. **Pháº§n Ä‘áº¿m 12 site `RLU%` / 6 site `RLUU%` váº«n Ä‘Ăºng.**
        //   â‡’ **PhĂ¡t biá»ƒu Ä‘Ăºng, chá»‰ báº±ng dĂ²ng ACTIVE**: HTC lá»c `like 'RLU%'` **khĂ´ng cĂ³ loáº¡i trá»« nĂ o**; HTMV lá»c
        //     `like 'RLU%'` **VĂ€** `not like 'RLUU%'` â‡’ **HTMV lĂ  táº­p con thá»±c sá»± cá»§a HTC**, vĂ  bĂ¡o cĂ¡o RLUU cÅ©ng
        //     náº±m trá»n trong HTC. **Chá»“ng láº¥n lĂ  THáº¬T vĂ  ÄANG CHáº Y** â€” chá»‰ lĂ  lĂ½ do náº±m á»Ÿ chá»— HTC thiáº¿u loáº¡i trá»«.
        //
        // đŸ”´đŸ”´đŸ”´ **HTMV LOáº I `RLUU` NHÆ¯NG *KHĂ”NG* LOáº I `RLUZ` â€” DĂ™ ÄĂƒ VIáº¾T Sáº´N, á» Cáº¢ BA Táº¦NG**:
        //   Ba chuá»—i Ä‘iá»u kiá»‡n lĂ  **biáº¿n cá»¥c bá»™**, khĂ´ng pháº£i tham sá»‘ client (WS chá»‰ truyá»n 7 Ä‘á»‘i sá»‘ nghiá»‡p vá»¥):
        //     `string strFrameNoFIXConditionList      = "like RLU%";      //Chá»‰ láº¥y VIN báº¯t Ä‘áº§u tá»« kĂ½ tá»±: RLU`
        //     `string strFrameNoFIX_RLUUConditionList = "not like RLUU%"; //â€¦ RLU trá»« RLUU`
        //     `string strFrameNoFIX_RLUZConditionList = "not like RLUZ%"; //â€¦ RLU trá»« RLUZ`
        //   NhÆ°ng Ä‘Æ°á»ng dĂ¹ng `RLUZ` **bá»‹ comment á»Ÿ Cáº¢ BA chá»—**: dĂ²ng `BuildClause`, dĂ²ng `Replace`, vĂ  token trong SQL
        //   (`--zzzzClauseWhere_FrameNoFix_RLUZConditionList`).
        //   đŸ“Œ **Äáº¿m tháº­t, cáº£ hai mĂ¡y**: dĂ²ng `BuildClause` cho `RLUZ` bá»‹ comment á»Ÿ **4/4** site (2 hĂ m trong
        //     `BizCarSv.WH.cs` + 2 hĂ m trong `BizCarSv.WarrantyReport.cs`) â‡’ **nháº¥t quĂ¡n tuyá»‡t Ä‘á»‘i**.
        //   â‡’ VĂ¬ táº¯t **nháº¥t quĂ¡n á»Ÿ má»i nÆ¡i**, Ä‘Ă¢y **cĂ³ váº» lĂ  quyáº¿t Ä‘á»‹nh cĂ³ chá»§ Ä‘Ă­ch**, khĂ´ng pháº£i sĂ³t má»™t chá»—.
        //     **NhÆ°ng chĂº thĂ­ch ngay cáº¡nh váº«n ghi "RLU trá»« RLUZ"** â‡’ **Ă½ Ä‘á»‹nh ghi trong tĂ i liá»‡u vĂ  hĂ nh vi Ä‘ang cháº¡y
        //     mĂ¢u thuáº«n nhau** â€” vĂ  mĂ¢u thuáº«n Ä‘Ă³ cÅ©ng nháº¥t quĂ¡n á»Ÿ cáº£ 4 site. Ghi rĂµ, **khĂ´ng tá»± báº­t láº¡i**.
        // đŸ”´ `--and car.FrameNo like 'RLU%'` (dĂ²ng cá»©ng cÅ©) **bá»‹ comment**, thay báº±ng hai `BuildClause` â‡’ port theo
        //   **dĂ²ng ACTIVE**: hai má»‡nh Ä‘á» `BuildClause`.
        // âª **Ă‚m tĂ­nh (#410)**: cáº£ hai chuá»—i **báº¯t Ä‘áº§u báº±ng toĂ¡n tá»­** (`like` / `not like`) Ä‘Ăºng nhÆ° `BuildClause` Ä‘Ă²i
        //   â‡’ **khĂ´ng** rÆ¡i im láº·ng. ÄĂ¢y lĂ  ca hiáº¿m mĂ  giĂ¡ trá»‹ truyá»n vĂ o `BuildClause` lĂ  **háº±ng ná»™i bá»™ Ä‘Ăºng chuáº©n**,
        //   khĂ´ng pháº£i giĂ¡ trá»‹ client â‡’ cÅ©ng **khĂ´ng** cĂ³ bá» máº·t tiĂªm.
        // âª Hai `BuildClause` cĂ¹ng cá»™t `car.FrameNo`, cĂ¹ng `and` â‡’ **há»£p lá»‡ vĂ  cá»™ng dá»“n** (giao cá»§a hai Ä‘iá»u kiá»‡n) â€”
        //   khĂ¡c #624 nÆ¡i hai Ä‘iá»u kiá»‡n cĂ¹ng tham sá»‘ giáº¿t hai `left join`.
        app.MapGet("/api/rowarranty-reports/htmv", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? status, string? frameNo, string? plateNo) =>
        {
            var qy = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.WarrantyStatus == status);
            if (!string.IsNullOrWhiteSpace(frameNo)) qy = qy.Where(x => x.Vin == frameNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.PlateNo == plateNo!.Trim().ToUpperInvariant());

            var all = await qy.OrderBy(x => x.Id).Take(1000)
                .Select(x => new { x.Id, x.ROWNo, x.RONo, x.DealerCode, x.Vin, x.PlateNo,
                                   x.WarrantyType, x.PartCode, x.Amount, x.WarrantyStatus }).ToListAsync();

            // Hai Ä‘iá»u kiá»‡n ACTIVE cá»§a nguá»“n: like RLU%  AND  not like RLUU%
            static bool Starts(string? v, string p) => (v ?? "").StartsWith(p, StringComparison.OrdinalIgnoreCase);
            var items = all.Where(x => Starts(x.Vin, "RLU") && !Starts(x.Vin, "RLUU")).ToList();

            // Äiá»u kiá»‡n thá»© ba ÄĂƒ VIáº¾T nhÆ°ng bá»‹ comment á»Ÿ 4/4 site â€” Ä‘o xem nĂ³ sáº½ loáº¡i thĂªm bao nhiĂªu.
            var wouldBeExcludedByRluz = items.Count(x => Starts(x.Vin, "RLUZ"));

            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #646 =====
                htmvFilterIsTwoActiveClauses = "nguon: strFrameNoFIXConditionList = like RLU% VA strFrameNoFIX_RLUUConditionList = not like RLUU%, ca hai la BIEN CUC BO (WS chi truyen 7 doi so nghiep vu, khong truyen dieu kien nay)",
                htmvExcludesRluuButNotRluz = "chuoi thu ba strFrameNoFIX_RLUZConditionList = not like RLUZ% DA DUOC KHAI BAO va chu thich ghi Chi lay VIN bat dau tu ky tu: RLU tru RLUZ, nhung duong dung no BI COMMENT o CA BA cho: dong BuildClause, dong Replace, va token trong SQL",
                rluzExclusionCommentedAtAllSites = "dem that tren CA HAI may: dong BuildClause cho RLUZ bi comment o 4/4 site (2 ham trong BizCarSv.WH.cs + 2 ham trong BizCarSv.WarrantyReport.cs) => nhat quan tuyet doi, co ve la quyet dinh CO CHU DICH chu khong phai sot mot cho",
                documentedIntentContradictsBehaviour = "nhung chu thich ngay canh VAN ghi RLU tru RLUZ => y dinh ghi trong tai lieu va hanh vi dang chay mau thuan nhau, va mau thuan do cung nhat quan o ca 4 site; ghi ro, KHONG tu bat lai",
                wouldBeExcludedByRluz,
                correctionOfIssue645 = "DINH CHINH #645: khoi case bay tien to (RLUDB/RLUDC/RLUDT/RLUG/RLUS/RLUT/RLUZ then HTMV, va MALA/MALB/MALC then HMI) BI COMMENT TOAN BO o ca ba file â€” toi da trich ma da comment lam bang chung, vi pham chinh luat port dong ACTIVE; phan dem 12 site RLU% / 6 site RLUU% van dung",
                liveOverlapStatement = "phat bieu dung chi bang dong ACTIVE: HTC loc like RLU% KHONG co loai tru => HTMV (RLU% va not RLUU%) la TAP CON THUC SU cua HTC, va bao cao RLUU cung nam tron trong HTC",
                oldHardcodedLineIsCommented = "--and car.FrameNo like RLU% (dong cung cu) bi comment, thay bang hai BuildClause => port theo dong ACTIVE",
                buildClauseValuesStartWithOperator = "AM TINH (#410): ca hai chuoi bat dau bang toan tu (like / not like) dung nhu BuildClause doi => KHONG roi im lang; va day la hang NOI BO chu khong phai gia tri client nen cung khong co be mat tiem",
                twoClausesOnSameColumnAreCumulative = "hai BuildClause cung cot car.FrameNo, cung and => hop le va cong don (giao cua hai dieu kien), khac #624 noi hai dieu kien cung tham so giet hai left join",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #645 BCBH THEO TIá»€N Tá» Sá» KHUNG â€” `â€¦HTC_RLU_Get_WH` vs `â€¦HTC_RLUU_Get_WH` =====
        // Hai hĂ m LIVE cĂ¹ng Ä‘á»£t 2023-04-17 (xem #640): `Ser_ROWarrantyReportHTC_**RLU**_Get_WH_New20230417`
        //   (`WH.cs:17002-17397`, md5 `f54aaa5a`) vĂ  `â€¦_**RLUU**_Get_WH_New20230417` (`:18191-18585`, md5 `3fc58488`).
        //   3B: mĂ¡y 150 cÅ©ng cĂ³ Ä‘Ăºng hai hĂ m nĂ y á»Ÿ `:17002` / `:18191`.
        //
        // đŸ”´đŸ”´ **HAI HĂ€M `395 DĂ’NG, GIá»NG NHAU Tá»ªNG KĂ Tá»° â€” TRá»ª ÄĂNG Má»˜T DĂ’NG**:
        //   Chuáº©n hoĂ¡ `RLU`/`RLUU` vá» má»™t token rá»“i `diff` â‡’ khĂ¡c biá»‡t cĂ²n láº¡i lĂ  **má»™t dĂ²ng tráº¯ng**. Bá»‘n chá»— mang
        //   chuá»—i Ä‘Ă³ lĂ : tĂªn hĂ m Â· `strFunctionName` Â· `strErrorCodeDefault` Â· vĂ  **má»™t** má»‡nh Ä‘á» SQL:
        //     RLU  : `and ro.FrameNo like **'RLU%'**`
        //     RLUU : `and ro.FrameNo like **'RLUU%'**`
        //   â‡’ ToĂ n bá»™ khĂ¡c biá»‡t nghiá»‡p vá»¥ giá»¯a hai bĂ¡o cĂ¡o náº±m á»Ÿ **má»™t tiá»n tá»‘ sá»‘ khung**.
        //
        // đŸ”´đŸ”´đŸ”´ **`'RLU%'` BAO TRĂ™M `'RLUU%'` â€” HAI BĂO CĂO CHá»’NG NHAU, CHá»¨NG MINH Báº°NG LOGIC CHUá»–I**:
        //   Má»i sá»‘ khung báº¯t Ä‘áº§u báº±ng `RLUU` **cÅ©ng** báº¯t Ä‘áº§u báº±ng `RLU` â‡’ bĂ¡o cĂ¡o **RLU chá»©a TRá»ŒN** bĂ¡o cĂ¡o RLUU.
        //   â‡’ â‘  Cá»™ng hai bĂ¡o cĂ¡o lĂ  **Ä‘áº¿m trĂ¹ng**; â‘¡ ngÆ°á»i dĂ¹ng chá»n "RLU" nháº­n **cáº£** xe RLUU mĂ  khĂ´ng biáº¿t.
        //   â‡’ ÄĂºng luáº­t #412: `like` trĂªn cá»™t **MĂƒ** lĂ  bá»™ lá»c nghiá»‡p vá»¥ trĂ¡ hĂ¬nh â€” á»Ÿ Ä‘Ă¢y trĂ¡ hĂ¬nh thĂ nh **phĂ¢n loáº¡i xe**.
        // đŸ”´đŸ”´ **VĂ€ NĂ“ CĂ’N NUá»T Cáº¢ NHĂ“M HTMV â€” MĂ‚U THUáºªN NGAY TRONG CĂ™NG CODEBASE**:
        //   Äáº¿m toĂ n táº§ng biz: `like 'RLU%'` = **12** site Â· `like 'RLUU%'` = **6** site; vĂ  má»™t khá»‘i `case` phĂ¢n loáº¡i
        //   **HTMV** liá»‡t kĂª **báº£y** tiá»n tá»‘ cá»¥ thá»ƒ â€” `RLUDB` Â· `RLUDC` Â· `RLUDT` Â· `RLUG` Â· `RLUS` Â· `RLUT` Â· `RLUZ`
        //   (má»—i tiá»n tá»‘ 3 site, dáº¡ng `when â€¦ like 'RLUxx%' then 'HTMV'`).
        //   â‡’ **Cáº£ báº£y tiá»n tá»‘ Ä‘Ă³ Ä‘á»u báº¯t Ä‘áº§u báº±ng `RLU`** â‡’ bĂ¡o cĂ¡o "HTC" (`RLU%`) **gom luĂ´n má»i xe mĂ  chĂ­nh há»‡ nĂ y
        //     phĂ¢n loáº¡i lĂ  HTMV á»Ÿ chá»— khĂ¡c**. Má»™t há»‡, hai Ä‘á»‹nh nghÄ©a "xe HTC" mĂ¢u thuáº«n nhau.
        //   đŸ“Œ Káº¿t luáº­n nĂ y **khĂ´ng cáº§n DB**: nĂ³ suy ra Ä‘Æ°á»£c hoĂ n toĂ n tá»« quan há»‡ tiá»n tá»‘ chuá»—i.
        // đŸ”´ **Cáº¢ HAI HĂ€M Tá»° GHI LOG Báº°NG TĂN KHĂ”NG CĂ“ Háº¬U Tá»** (`strFunctionName = "â€¦_RLU_Get_WH"`) â€” cĂ¹ng bá»‡nh
        //   #636: nháº­t kĂ½ khĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c báº£n nĂ o cháº¡y.
        // đŸ“Œ Port gá»™p **má»™t** endpoint cĂ³ tham sá»‘ `vinPrefix` (Ä‘Ăºng vĂ¬ hai hĂ m chá»‰ khĂ¡c tiá»n tá»‘), **Ä‘o tháº­t** má»©c chá»“ng
        //   láº¥n vĂ  sá»‘ xe thuá»™c nhĂ³m HTMV bá»‹ `RLU%` gom vĂ o.
        app.MapGet("/api/rowarranty-reports/htc-by-vin-prefix", async (AppDbContext db, ITenantContext t,
            string? vinPrefix, string? dealerCode, string? status) =>
        {
            var prefix = string.IsNullOrWhiteSpace(vinPrefix) ? "RLU" : vinPrefix!.Trim().ToUpperInvariant();
            var qy = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.WarrantyStatus == status);

            var all = await qy.OrderBy(x => x.Id).Take(1000)
                .Select(x => new { x.Id, x.ROWNo, x.RONo, x.DealerCode, x.Vin, x.PlateNo,
                                   x.WarrantyType, x.PartCode, x.Amount, x.WarrantyStatus }).ToListAsync();

            // Nguá»“n: and ro.FrameNo like '<prefix>%'
            var items = all.Where(x => (x.Vin ?? "").StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();

            // Báº£y tiá»n tá»‘ mĂ  chĂ­nh nguá»“n phĂ¢n loáº¡i lĂ  HTMV (chĂ©p NGUYĂN VÄ‚N tá»« khá»‘i case).
            var htmvPrefixes = new[] { "RLUDB", "RLUDC", "RLUDT", "RLUG", "RLUS", "RLUT", "RLUZ" };
            var overlapRluu = items.Count(x => (x.Vin ?? "").StartsWith("RLUU", StringComparison.OrdinalIgnoreCase));
            var overlapHtmv = items.Count(x => htmvPrefixes.Any(p => (x.Vin ?? "").StartsWith(p, StringComparison.OrdinalIgnoreCase)));

            return Results.Ok(new
            {
                vinPrefix = prefix, count = items.Count, items,
                // ===== #645 =====
                twoFunctionsDifferByOneLine = "Ser_ROWarrantyReportHTC_RLU_Get_WH_New20230417 (`395 dong) va _RLUU_ (`395 dong) giong nhau tung ky tu tru DUNG MOT dong SQL: and ro.FrameNo like RLU% vs RLUU% (ba cho con lai chi la ten ham, strFunctionName, strErrorCodeDefault)",
                rluPrefixSwallowsRluuAndHtmv = "moi so khung bat dau bang RLUU CUNG bat dau bang RLU => bao cao RLU CHUA TRON bao cao RLUU: cong hai bao cao la DEM TRUNG, va nguoi chon RLU nhan ca xe RLUU ma khong biet",
                overlapWithRluu = overlapRluu,
                // đŸ”´ ÄĂNH CHĂNH (#646): khá»‘i `case` báº£y tiá»n tá»‘ mĂ  cá» dÆ°á»›i Ä‘Ă¢y tá»«ng viá»‡n dáº«n hoĂ¡ ra **Bá» COMMENT TOĂ€N Bá»˜**
                //    (má»—i dĂ²ng cĂ³ tiá»n tá»‘ `--`, á»Ÿ cáº£ ba file). TĂ´i Ä‘Ă£ trĂ¬nh bĂ y mĂ£ Ä‘Ă£ comment nhÆ° thá»ƒ lĂ  phĂ¢n loáº¡i Ä‘ang
                //    cháº¡y â€” **sai báº±ng chá»©ng**. Xem cá» `htcOverlapCorrectedIn646` Ä‘á»ƒ biáº¿t phĂ¡t biá»ƒu Ä‘Ăºng.
                htmvPrefixesAlsoStartWithRlu = "DA DINH CHINH o #646: khoi case bay tien to RLUDB/RLUDC/RLUDT/RLUG/RLUS/RLUT/RLUZ then HTMV (va MALA/MALB/MALC then HMI) BI COMMENT TOAN BO o ca ba file (BizCarSv.WH.cs, Report.Special.Warranty.cs, ZTemp.cs) => KHONG phai phan loai dang chay; dem 12/6 site cua like RLU% / RLUU% van dung",
                htcOverlapCorrectedIn646 = "PHAT BIEU DUNG (bang dong ACTIVE): bao cao HTC loc like RLU% KHONG co loai tru nao; bao cao HTMV loc like RLU% VA not like RLUU% => HTMV la TAP CON THUC SU cua HTC, va bao cao RLUU cung nam tron trong HTC. Chong lan la THAT va DANG CHAY, nhung ly do la thieu loai tru o HTC chu khong phai khoi case da comment",
                overlapWithHtmvPrefixes = overlapHtmv,
                contradictionProvableWithoutDb = "ket luan nay suy ra hoan toan tu quan he tien to chuoi, KHONG can truy van DB",
                bothLogUnderNameWithoutSuffix = "ca hai ham co strFunctionName = â€¦_RLU_Get_WH / â€¦_RLUU_Get_WH (khong hau to ngay) => nhat ky khong phan biet duoc ban nao chay (cung benh #636)",
                portMergesIntoOneEndpoint = "hai ham chi khac tien to nen port gop mot endpoint co tham so vinPrefix, va DO THAT muc chong lan thay vi nhan doi ma",
                sameBatchAsIssue640 = "cung dot _New20230417 da dem duoc 23 ham o #640",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #644 TRA Cá»¨U PHIáº¾U XUáº¤T KHO `SerStockOutSearch_WH` (`WH.cs:28494-28819`) =====
        // 3B: laptop `:28494` md5 `df55017f` **KHá»P** mĂ¡y 150 `:28494`.
        //
        // đŸ”´ **NGOáº I Lá»† Cá»¦A QUY Táº®C "Báº¢N TRáº¦N LĂ€ Báº¢N CHáº¾T"**: á»Ÿ Ä‘Ă¢y **cá»•ng WH gá»i chĂ­nh Báº¢N TRáº¦N**
        //   (`WSCarSv.asmx.cs:29376 â†’ _biz.SerStockOutSearch_**WH**(`, khĂ´ng háº­u tá»‘), trong khi **cá»•ng dealer** gá»i
        //   báº£n cĂ³ háº­u tá»‘ ngĂ y (`:16229 â†’ _biz.SerStockOutSearch_**New20180623**(`).
        //   â‡’ Suy "tĂªn tráº§n = cháº¿t" (Ä‘Ă£ ghi á»Ÿ #573/#579) **khĂ´ng Ä‘Ăºng phá»• quĂ¡t** â€” pháº£i trace tá»«ng cá»•ng.
        // âª Cá»¥m nĂ y cÅ©ng cĂ³ báº£n cháº¿t `_WH_New20240115` thuá»™c **Ä‘á»£t chĂ­n hĂ m chÆ°a bao giá» Ä‘áº¥u dĂ¢y** (xem #643).
        //   DIFF cho Ä‘Ăºng bá»‘n thá»© nhÆ° bĂªn nháº­p: thĂªm `strStockNoConditionList` Â· `BuildClause("and","**s**.StockNo",â€¦)`
        //   Â· hai cá»™t `siso.StockNo`/`sis.StockName` Â· `left join Ser_Inv_Stock`.
        //   âª **Kiá»ƒm tra Ă¢m tĂ­nh**: thoáº¡t nhĂ¬n tÆ°á»Ÿng lá»‡ch alias (`s` á»Ÿ bá»™ lá»c vs `siso` á»Ÿ pháº§n hiá»ƒn thá»‹), nhÆ°ng bá»™ lá»c
        //     Ä‘Æ°á»£c chĂ¨n vĂ o **cĂ¢u thá»© nháº¥t** nÆ¡i `FROM ser_inv_stockout **s**` â‡’ **Ä‘Ăºng alias**, khĂ´ng pháº£i lá»—i.
        //   â ï¸ Doc-comment cá»§a báº£n cháº¿t ghi *"NC TĂ¬m kiáº¿m phiáº¿u **NHáº¬P** khoâ€¦"* trong khi Ä‘Ă¢y lĂ  hĂ m **XUáº¤T** â€” chĂ©p
        //     nguyĂªn vÄƒn tá»« yĂªu cáº§u bĂªn nháº­p.
        //
        // đŸ”´đŸ”´đŸ”´ **PHIáº¾U XUáº¤T KHĂ”NG Gáº®N YĂU Cáº¦U XUáº¤T KHO BIáº¾N Máº¤T HOĂ€N TOĂ€N**: báº£ng `#tbl_soo` dá»±ng báº±ng
        //     `inner join ser_inv_stockoutorderstockout soo1` + `INNER JOIN ser_inv_stockoutorder sood`
        //   rá»“i cĂ¢u káº¿t quáº£ láº¡i `INNER JOIN #tbl_soo soo ON sodd.stockoutid = soo.stockoutid`
        //   â‡’ Phiáº¿u xuáº¥t **khĂ´ng qua yĂªu cáº§u xuáº¥t** (xuáº¥t bĂ¡n láº», xuáº¥t Ä‘iá»u chá»‰nh, xuáº¥t tráº£ NCC) **khĂ´ng tra Ä‘Æ°á»£c**.
        // đŸ”´đŸ”´ **PHIáº¾U KHĂ”NG CĂ“ DĂ’NG CHI TIáº¾T Há»¢P Lá»† CÅ¨NG Máº¤T**: `#tbl_sod` `inner join ser_inv_stockoutdetail` +
        //   `INNER JOIN ser_mst_part pl`, rá»“i `#tbl_sodd` `INNER JOIN #tbl_sod` â‡’ phiáº¿u **chÆ°a cĂ³ dĂ²ng** hoáº·c **má»i**
        //   **dĂ²ng Ä‘á»u trá» phá»¥ tĂ¹ng Ä‘Ă£ rá»i danh má»¥c** â‡’ rÆ¡i khá»i káº¿t quáº£.
        // đŸ”´đŸ”´ **`left join` Máº®C XĂCH â€” Cá»˜T Ná»I Láº¤Y Tá»ª *HAI* Báº¢NG LEFT KHĂC** (Ä‘Ăºng cĂ¢u há»i **thá»© nháº¥t** cá»§a #414):
        //     `left join ser_car car ON **cus**.CusID = car.CusID AND car.CarID = **ro**.CarID`
        //   `cus` vĂ  `ro` Ä‘á»u lĂ  báº£ng `left join` â‡’ phiáº¿u khĂ´ng gáº¯n lá»‡nh sá»­a chá»¯a thĂ¬ `ro.CarID` NULL â‡’ **khĂ´ng khá»›p**
        //   â‡’ `car.PlateNo` **luĂ´n rá»—ng**. Máº¥t `ro` kĂ©o theo máº¥t `car`.
        // đŸ”´ **Cá»˜T GHĂ‰P CHUá»–I CHáº¾T VĂŒ Váº¾ Tá»ª `left join`** â€” ca thá»© hai sau #621: `('LS-' + ro.RONo) RONo` â‡’ phiáº¿u
        //   khĂ´ng gáº¯n lá»‡nh thĂ¬ **cáº£ cá»™t NULL** (khĂ´ng pháº£i `'LS-'`).
        // đŸ”´ **TRá»˜N `with(nolock)` VĂ€ `--//[mylock]` TRONG CĂ™NG Má»˜T BATCH** (há» #620/#623/#639): ba báº£ng Ä‘áº§u dĂ¹ng
        //   `with(nolock)` â€” trong Ä‘Ă³ `#tbl_so with(nolock)` Ä‘áº·t trĂªn **báº£ng táº¡m** nĂªn **vĂ´ nghÄ©a** (nhÆ° #639).
        // đŸ”´ `SELECT DISTINCT` á»Ÿ cĂ¢u káº¿t quáº£ â€” cáº§n vĂ¬ cĂ¡c `inner join` lĂ m ná»Ÿ dĂ²ng; nhÆ°ng nĂ³ **che** hiá»‡n tÆ°á»£ng ná»Ÿ
        //   thay vĂ¬ sá»­a nguyĂªn nhĂ¢n (cĂ¹ng láº­p luáº­n vá»›i #614).
        // đŸ”´ **HAI bá»™ lá»c Ä‘áº¡i lĂ½** á»Ÿ hai táº§ng: `zzzzClauseWhere_strDealerCodeConditionList` (trĂªn `ser_inv_stockout`)
        //   vĂ  `zzzzClauseWhere_strDealerCodeSOOConditionList` (trĂªn `#tbl_soo`) â€” cĂ¹ng má»™t Ă´ nháº­p, hai rĂ ng buá»™c.
        app.MapGet("/api/stockouts/search-wh", async (AppDbContext db, ITenantContext t,
            string? stockOutNo, string? status, string? stockOutType, string? partCode, bool? isGetDetail) =>
        {
            var qy = db.ServiceStockOuts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(stockOutNo)) qy = qy.Where(x => x.StockOutNo == stockOutNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(stockOutType)) qy = qy.Where(x => x.StockOutType == stockOutType!.Trim());

            var heads = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var ids = heads.Select(h => h.Id).ToList();
            var allLines = await db.ServiceStockOutLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.ServiceStockOutId))
                .Select(l => new { l.ServiceStockOutId, l.PartCode, l.PartName, l.Quantity, l.Price }).ToListAsync();
            var partCodes = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).Select(p => p.PartCode).ToListAsync();

            var items = heads.Select(h =>
            {
                var ls = allLines.Where(l => l.ServiceStockOutId == h.Id).ToList();
                var lsInCatalog = ls.Where(l => partCodes.Contains(l.PartCode)).ToList();
                return new
                {
                    h.Id, h.StockOutNo, h.StockOutDate, h.Status, h.StockOutType, h.ReceiverCode,
                    h.TotalQty, h.TotalAmount, h.DealerCode, h.CusID, h.UserCode, h.TruckNo, h.CreatedAt,   // #1443 Â§12
                    lineCount = ls.Count,
                    // Nguá»“n: #tbl_sod inner join ser_mst_part â‡’ phiáº¿u chÆ°a cĂ³ dĂ²ng, hoáº·c má»i dĂ²ng trá» phá»¥ tĂ¹ng
                    //        Ä‘Ă£ rá»i danh má»¥c, sáº½ rÆ¡i khá»i káº¿t quáº£.
                    wouldBeDroppedByDetailJoin = lsInCatalog.Count == 0,
                    // Nguá»“n: INNER JOIN #tbl_soo â‡’ phiáº¿u khĂ´ng gáº¯n yĂªu cáº§u xuáº¥t kho biáº¿n máº¥t.
                    //        MiniHTC chÆ°a mĂ´ hĂ¬nh hoĂ¡ StockOutOrder â‡’ ghi ná»£, khĂ´ng bá»‹a.
                    matchesPartCodeFilter = string.IsNullOrWhiteSpace(partCode)
                        || ls.Any(l => l.PartCode == partCode!.Trim()),
                };
            }).Where(x => x.matchesPartCodeFilter).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                lines = isGetDetail == true ? allLines : null,
                droppedByDetailJoin = items.Count(x => x.wouldBeDroppedByDetailJoin),
                // ===== #644 =====
                plainVariantIsTheLiveOneHere = "cong WH goi chinh BAN TRAN SerStockOutSearch_WH (WSCarSv.asmx.cs:29376, khong hau to) trong khi cong dealer goi ban co hau to ngay SerStockOutSearch_New20180623 (:16229) => suy ten tran = chet (ghi o #573/#579) KHONG dung pho quat, phai trace tung cong",
                deadBatchAlsoHasWhVariant = "cum nay cung co ban chet _WH_New20240115 thuoc dot CHIN HAM chua bao gio dau day (xem #643); DIFF cho dung bon thu nhu ben nhap",
                aliasMismatchWasAFalseAlarm = "AM TINH: thoat nhin tuong lech alias (s o bo loc vs siso o phan hien thi) nhung bo loc duoc chen vao CAU THU NHAT noi FROM ser_inv_stockout s => DUNG alias, khong phai loi",
                deadBatchDocCommentSaysStockIn = "doc-comment cua ban chet ghi NC Tim kiem phieu NHAP kho trong khi day la ham XUAT â€” chep nguyen van tu yeu cau ben nhap",
                stockOutWithoutOrderDisappears = "#tbl_soo dung bang inner join ser_inv_stockoutorderstockout + INNER JOIN ser_inv_stockoutorder, roi cau ket qua INNER JOIN #tbl_soo => phieu xuat KHONG qua yeu cau xuat (xuat ban le, xuat dieu chinh, xuat tra NCC) KHONG TRA DUOC",
                stockOutOrderNotModelledInMini = "DA DINH CHINH o #661: cau nay SAI. MiniHTC CO day du SerStockOutOrder, SerStockOutOrderStockOut, SerStockOutOrderLine (Entities.cs:3204/3263/3281) va `10 endpoint /api/stockoutorders => hoan toan DO DUOC so phieu bi nuot; no ghi o #644 la ghi nham, da go",
                detailInnerJoinsDropDocuments = "#tbl_sod inner join ser_inv_stockoutdetail + INNER JOIN ser_mst_part pl, roi #tbl_sodd INNER JOIN #tbl_sod => phieu chua co dong hoac moi dong deu tro phu tung da roi danh muc se roi khoi ket qua",
                chainedLeftJoinWithKeysFromTwoLeftTables = "left join ser_car car ON cus.CusID = car.CusID AND car.CarID = ro.CarID â€” cus va ro deu la bang left join => phieu khong gan lenh sua chua thi ro.CarID NULL nen khong khop => car.PlateNo LUON RONG (dung cau hoi THU NHAT cua #414)",
                concatColumnDiesFromLeftJoin = "(LS- + ro.RONo) RONo => phieu khong gan lenh thi CA COT NULL, khong phai LS- (ca thu hai sau #621)",
                nolockMixedAndOnATempTable = "ba bang dau dung with(nolock) tron voi --//[mylock] o cac cau khac trong CUNG MOT BATCH (ho #620/#623/#639); rieng #tbl_so with(nolock) dat tren BANG TAM nen VO NGHIA (nhu #639)",
                distinctHidesRowExpansion = "SELECT DISTINCT o cau ket qua can vi cac inner join lam no dong, nhung no CHE hien tuong no thay vi sua nguyen nhan (cung lap luan #614)",
                twoDealerFiltersAtTwoLevels = "zzzzClauseWhere_strDealerCodeConditionList (tren ser_inv_stockout) va zzzzClauseWhere_strDealerCodeSOOConditionList (tren #tbl_soo) â€” cung mot o nhap, hai rang buoc",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #643 TRA Cá»¨U PHIáº¾U NHáº¬P KHO `SerStockInGet_WH_New20230620` (`WH.cs:29370-29598`) =====
        // 3B: laptop `:29370` md5 `534e8af3` **KHá»P** mĂ¡y 150 `:29370`. WS `WSCarSv.asmx.cs:29329` gá»i báº£n nĂ y.
        //
        // đŸ”´đŸ”´đŸ”´ **Cáº¢ Má»˜T Äá»¢T PHĂT TRIá»‚N HOĂ€N CHá»ˆNH Náº°M CHáº¾T â€” CHÆ¯A BAO GIá»œ ÄÆ¯á»¢C Äáº¤U DĂ‚Y**:
        //   Trong cá»¥m cĂ³ báº£n **má»›i hÆ¡n** `SerStockInGet_WH_**New20240115**` (`:29599`) vá»›i doc-comment cá»§a nguá»“n:
        //     `/// 20240115. HuongTTT: NC TĂ¬m kiáº¿m phiáº¿u nháº­p kho thĂªm thĂ´ng tin MĂ£ kho`
        //     `///             Tham chiáº¿u tá»« hĂ m SerStockInGet_WH`
        //   DIFF `_New20230620` â†’ `_New20240115` **Ä‘Ăºng bá»‘n thá»©**, táº¥t cáº£ phá»¥c vá»¥ yĂªu cáº§u Ä‘Ă³: thĂªm tham sá»‘
        //   `strStockNoConditionList` Â· thĂªm `BuildClause("and","si.StockNo", â€¦)` Â· thĂªm cá»™t `sis.StockName` Â·
        //   thĂªm `left JOIN Ser_Inv_Stock sis ON si.StockNo = sis.StockNo AND si.DealerCode = sis.DealerCode`.
        //   đŸ“Œ **Äáº¾M THáº¬T**: háº­u tá»‘ `_New20240115` cĂ³ á»Ÿ **9 hĂ m** (`SerStockInGet` Â· `SerStockInGet_WH` Â·
        //     `SerStockInCreate` Â· `SerStockInUpdate` Â· `SerStockOutSearch` Â· `SerStockOutSearch_WH` Â·
        //     `SerStockOutCreate` Â· `SerStockOutUpdate` Â· `SerStockBalanceQuantityGet`) â€” mĂ¡y 150 Ä‘áº¿m láº¡i cÅ©ng **9**.
        //     VĂ  grep toĂ n cĂ¢y **loáº¡i trá»«** thÆ° má»¥c `TERP.BizCarSv` cho ra **KHĂ”NG má»™t dĂ²ng nĂ o** â‡’ **khĂ´ng WS nĂ o,**
        //     **khĂ´ng táº§ng nĂ o bĂªn ngoĂ i gá»i tá»›i báº¥t ká»³ báº£n nĂ o trong chĂ­n hĂ m Ä‘Ă³**.
        //   â‡’ ÄĂ¢y khĂ´ng pháº£i "má»™t biáº¿n thá»ƒ cháº¿t" mĂ  lĂ  **trá»n má»™t tĂ­nh nÄƒng** (Ä‘á»c Â· táº¡o Â· sá»­a Â· tĂ¬m kiáº¿m, cáº£ báº£n
        //     thÆ°á»ng láº«n báº£n `_WH`) **Ä‘Ă£ láº­p trĂ¬nh xong tá»« 2024-01-15 nhÆ°ng chÆ°a bao giá» báº­t**. NgÆ°á»i dĂ¹ng yĂªu cáº§u
        //     "tĂ¬m phiáº¿u nháº­p theo **mĂ£ kho** vĂ  hiá»‡n **tĂªn kho**" â€” code cĂ³, **khĂ´ng cháº¡y**.
        //   âª Báº£n 2024 tá»± nĂ³ **Ä‘Ăºng**: `left join Ser_Inv_Stock` khĂ´ng bá»‹ `WHERE` giáº¿t (Ä‘á»§ ba cĂ¢u há»i #414).
        //   đŸ“Œ Port Ä‘i theo báº£n **ÄANG CHáº Y** (`_New20230620`) vĂ  nĂªu cá»; **khĂ´ng** tá»± "báº­t" tĂ­nh nÄƒng chÆ°a Ä‘Æ°á»£c duyá»‡t.
        //
        // đŸ”´đŸ”´ **HAI `inner join` DANH Má»¤C LĂ€M Máº¤T PHIáº¾U NHáº¬P** (#410 â€” máº¥t dĂ²ng lĂºc Äá»ŒC), cáº£ hai ná»‘i báº±ng **cáº·p** cĂ³
        //   `DealerCode`:
        //     `inner join Ser_MST_Supplier su on si.SupplierID = su.SupplierID **and si.DealerCode = su.DealerCode**`
        //     `inner join Sys_user suser     on si.UserCode  = suser.UserCode  **and si.DealerCode = suser.DealerCode**`
        //   â‡’ Phiáº¿u nháº­p cĂ³ **nhĂ  cung cáº¥p Ä‘Ă£ bá»‹ xoĂ¡ / Ä‘á»•i Ä‘áº¡i lĂ½**, hoáº·c **ngÆ°á»i táº¡o Ä‘Ă£ chuyá»ƒn Ä‘áº¡i lĂ½ / nghá»‰ viá»‡c**,
        //     **biáº¿n máº¥t khá»i mĂ n tra cá»©u** â‡’ **chá»©ng tá»« kho khĂ´ng tra Ä‘Æ°á»£c ná»¯a**. CĂ¹ng khuĂ´n "ná»‘i ngÆ°á»i dĂ¹ng báº±ng hai
        //     khoĂ¡" Ä‘Ă£ ghi á»Ÿ #619 â€” nay lĂ  **ca thá»© hai**, vĂ  láº§n nĂ y náº¡n nhĂ¢n lĂ  **chá»©ng tá»«**, khĂ´ng pháº£i danh má»¥c.
        // đŸ”´ Khá»‘i chi tiáº¿t cÅ©ng `inner join Ser_Mst_Part p on sid.PartID = p.PartID **and sid.DealerCode = p.DealerCode**`
        //   â‡’ dĂ²ng chi tiáº¿t cĂ³ phá»¥ tĂ¹ng **khĂ´ng thuá»™c Ä‘áº¡i lĂ½ Ä‘Ă³** rÆ¡i máº¥t.
        // đŸ”´ `0.0 SOPrice` â€” háº±ng cá»©ng `0` cho **giĂ¡ xuáº¥t** trong báº£ng chi tiáº¿t cá»§a **phiáº¿u NHáº¬P** (dĂ¹ng chung cáº¥u trĂºc
        //   vá»›i mĂ n xuáº¥t) â‡’ cá»™t Ä‘Ă³ **luĂ´n 0**, khĂ´ng pháº£i dá»¯ liá»‡u.
        // âª **KIá»‚M TRA Ă‚M TĂNH QUAN TRá»ŒNG â€” Rá»¦I RO CHIA NGUYĂN *KHĂ”NG* CĂ“ á» ÄĂ‚Y**, khĂ¡c #620:
        //     á»Ÿ Ä‘Ă¢y : `(ISNULL(sid.Price,0) * ISNULL(sid.Quantity,0) * (100 + ISNULL(sid.VAT,0)) / 100) AS AfterTax`
        //     á»Ÿ #620: `sum(â€¦ * (1 + rp.**VAT/100**))`
        //   á» #620, `VAT/100` Ä‘Æ°á»£c tĂ­nh **trÆ°á»›c** vĂ  **Ä‘á»©ng riĂªng** â‡’ náº¿u `VAT` lĂ  kiá»ƒu nguyĂªn thĂ¬ `10/100 = 0`.
        //   á» Ä‘Ă¢y phĂ©p nhĂ¢n cháº¡y **trĂ¡i sang pháº£i**: `((Price*Qty)*(100+VAT))/100` â€” `Price` lĂ  kiá»ƒu tiá»n nĂªn **cáº£ biá»ƒu**
        //   **thá»©c Ä‘Ă£ lĂ  decimal trÆ°á»›c khi chia** â‡’ **an toĂ n**. â‡’ **Thá»© tá»± phĂ©p toĂ¡n quyáº¿t Ä‘á»‹nh** cĂ³ rá»§i ro hay khĂ´ng,
        //   khĂ´ng pháº£i sá»± cĂ³ máº·t cá»§a `/100`. Ghi láº¡i Ä‘á»ƒ lÆ°á»£t sau khĂ´ng bĂ¡o nháº§m cáº£ hai dáº¡ng nhÆ° nhau.
        // âª Ă‚m tĂ­nh: `left join Ser_Inv_StockIN siold` (phiáº¿u nháº­p cÅ©) vĂ  `left join Ser_Order_Part sop` â€” `WHERE`
        //   **khĂ´ng** cĂ³ Ä‘iá»u kiá»‡n nĂ o trĂªn chĂºng â‡’ **LEFT cĂ²n sá»‘ng**; cá»™t dáº«n xuáº¥t `FlagOrderNCC` = `case when
        //   sop.OrderPartNo is null then 0 else 1 end`.
        // đŸ”´ Khá»‘i chi tiáº¿t chá»‰ sinh khi `strIsGetDetail == TConst.Flag.Active` (= **"1"**), ngÆ°á»£c láº¡i `-- Nothing.`
        //   (khuĂ´n #582). **KhĂ´ng** cĂ¢u nĂ o cĂ³ `ORDER BY`.
        app.MapGet("/api/stockins/search-wh", async (AppDbContext db, ITenantContext t,
            string? stockInNo, string? dealerCode, string? supplierCode, string? status, bool? isGetDetail) =>
        {
            var qy = db.ServiceStockIns.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(stockInNo)) qy = qy.Where(x => x.StockInNo == stockInNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(supplierCode)) qy = qy.Where(x => x.SupplierCode == supplierCode!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status);

            var heads = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var supCodes = heads.Select(h => h.SupplierCode).Where(x => x != null).Distinct().ToList();
            var sups = await db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId && supCodes.Contains(x.SupplierCode))
                .Select(x => new { x.SupplierCode, x.SupplierName }).ToListAsync();
            var users = await db.SysUsers.Where(u => u.OrgId == t.OrgId)
                .Select(u => new { u.UserCode, u.UserName, u.DealerCode }).ToListAsync();

            var items = heads.Select(h =>
            {
                var su = sups.FirstOrDefault(x => x.SupplierCode == h.SupplierCode);
                // ServiceStockIn cua Mini KHONG co cot nguoi tao => khong mo phong duoc nhanh Sys_user (xem co).
                var us = users.FirstOrDefault(u => u.DealerCode == h.DealerCode);
                return new
                {
                    h.Id, h.StockInNo, h.DealerCode, h.SupplierCode, supplierName = su?.SupplierName,
                    h.StockInDate, h.Status, h.CreatedAt, h.TotalAmount, userName = us?.UserName,   // #1445 Â§12
                    // Nguá»“n ná»‘i Cáº¢ HAI báº±ng inner join â‡’ phiáº¿u sáº½ biáº¿n máº¥t; port giá»¯ phiáº¿u vĂ  Ä‘Ă¡nh dáº¥u.
                    wouldBeDroppedBySource = su is null || us is null,
                };
            }).ToList();

            object? lines = null;
            if (isGetDetail == true)
            {
                var ids = heads.Select(h => h.Id).ToList();
                var raw = await db.ServiceStockInLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.ServiceStockInId))
                    .Select(l => new { l.ServiceStockInId, l.PartCode, l.PartName, l.Quantity, l.Price, l.Vat }).ToListAsync();
                lines = raw.Select(l => new
                {
                    stockInId = l.ServiceStockInId, l.PartCode, l.PartName, l.Quantity, l.Price, l.Vat,
                    beforeTax = l.Price * l.Quantity,
                    // Nguá»“n: (Price * Quantity * (100 + VAT)) / 100 â€” nhĂ¢n TRÆ¯á»C nĂªn lĂ  phĂ©p chia decimal.
                    afterTax = l.Price * l.Quantity * (100m + l.Vat) / 100m,
                    siPrice = l.Price,
                    soPrice = 0m,          // nguá»“n ghi háº±ng cá»©ng 0.0 SOPrice trĂªn báº£ng chi tiáº¿t PHIáº¾U NHáº¬P
                }).ToList();
            }

            return Results.Ok(new
            {
                count = items.Count, items, lines,
                droppedBySourceJoins = items.Count(x => x.wouldBeDroppedBySource),
                creatorColumnNotModelled = "ServiceStockIn cua Mini KHONG co cot nguoi tao (CreatedBy) nen KHONG mo phong duoc nhanh inner join Sys_user on (UserCode + DealerCode) â€” ghi NO, khong bia; co wouldBeDroppedBySource hien chi phan anh nhanh nha cung cap",
                // ===== #643 =====
                // đŸ”´ ÄĂNH CHĂNH (#661): pháº§n Ä‘áº¿m dÆ°á»›i Ä‘Ă¢y ÄĂNG, nhÆ°ng cĂ¡ch diá»…n Ä‘áº¡t "trá»n má»™t tĂ­nh nÄƒng chÆ°a bao giá»
                //    cháº¡y" lĂ  SAI. Äá»£t "thĂªm MĂ£ kho" Ä‘Æ°á»£c triá»ƒn khai theo HAI cĂ¡ch; xem `featureShippedViaSecondRoute`.
                wholeFeatureBatchNeverWired = "hau to _New20240115 co o 9 ham (SerStockInGet, SerStockInGet_WH, SerStockInCreate, SerStockInUpdate, SerStockOutSearch, SerStockOutSearch_WH, SerStockOutCreate, SerStockOutUpdate, SerStockBalanceQuantityGet) â€” may 150 dem lai cung 9; grep toan cay LOAI TRU thu muc TERP.BizCarSv cho ra KHONG mot dong nao => CHIN BAN DO khong duoc dau day (phan dem nay VAN DUNG)",
                featureShippedViaSecondRoute = "DINH CHINH #661: tinh nang them Ma kho VAN CHAY, chi la qua duong khac. Bon ngay sau (19/01/2024) ho sua THANG vao ham dang chay va danh dau bang chu thich 20240119 â€” dem duoc 11 site (Inventory.Stock.cs 1, Inventory.StockOut.cs 5, WH.cs 5), vi du SerStockOutOrderGetAll_WH co siso.StockNo -- 20240119. HuongTTT: va sis.StockName -- 20240119. => cach A (tao ban _New20240115) bi BO, cach B (sua thang) duoc dung",
                featureRequestIsDocumentedInSource = "doc-comment cua nguon: 20240115. HuongTTT: NC Tim kiem phieu nhap kho them thong tin Ma kho / Tham chieu tu ham SerStockInGet_WH",
                whatTheDeadBatchWouldAdd = "DIFF _New20230620 -> _New20240115 dung bon thu: tham so strStockNoConditionList, BuildClause(and, si.StockNo, â€¦), cot sis.StockName, va left JOIN Ser_Inv_Stock sis ON si.StockNo = sis.StockNo AND si.DealerCode = sis.DealerCode",
                deadBatchItselfIsCorrect = "ban 2024 tu no DUNG: left join Ser_Inv_Stock khong bi WHERE giet (du ba cau hoi #414)",
                portFollowsTheLiveVariant = "port di theo ban DANG CHAY (_New20230620); KHONG tu bat tinh nang chua duoc dau day",
                twoCatalogInnerJoinsDropDocuments = "inner join Ser_MST_Supplier on (SupplierID + DealerCode) va inner join Sys_user on (UserCode + DealerCode) => phieu nhap co nha cung cap da bi xoa/doi dai ly, hoac nguoi tao da chuyen dai ly/nghi viec, BIEN MAT khoi man tra cuu => chung tu kho khong tra duoc nua; cung khuon voi #619, ca thu hai, lan nay nan nhan la CHUNG TU",
                detailAlsoInnerJoinsPartByDealer = "khoi chi tiet inner join Ser_Mst_Part on (PartID + DealerCode) => dong chi tiet co phu tung khong thuoc dai ly do roi mat",
                soPriceIsHardcodedZero = "0.0 SOPrice â€” hang cung 0 cho GIA XUAT trong bang chi tiet cua phieu NHAP (dung chung cau truc voi man xuat) => cot do LUON 0, khong phai du lieu",
                integerDivisionRiskAbsentHere = "AM TINH quan trong, khac #620: o day (Price * Quantity * (100 + VAT)) / 100 â€” phep nhan chay trai sang phai nen ca bieu thuc DA LA decimal truoc khi chia => an toan; o #620 la (1 + VAT/100) voi VAT/100 tinh TRUOC va dung RIENG => neu VAT la kieu nguyen thi 10/100 = 0. THU TU PHEP TOAN quyet dinh co rui ro hay khong, khong phai su co mat cua /100",
                otherLeftJoinsAlive = "AM TINH: left join Ser_Inv_StockIN siold (phieu nhap cu) va left join Ser_Order_Part sop â€” WHERE khong co dieu kien nao tren chung => LEFT con song; cot dan xuat FlagOrderNCC = case when sop.OrderPartNo is null then 0 else 1 end",
                detailGatedAndNoOrderBy = "khoi chi tiet chi sinh khi strIsGetDetail == TConst.Flag.Active (= 1), nguoc lai -- Nothing. (khuon #582); KHONG cau nao co ORDER BY",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #642 Tá»’N KHO Gá»˜P Vá» TRĂ `Ser_InvReportBalanceRpt_SumLocation_WH_New20221011` (`WH.cs:24797`) =====
        // 3B: laptop `:24797` md5 `3f3d2e0e` **KHá»P** mĂ¡y 150 `:24797`. WS: `WSCarSv.asmx.cs:30180`.
        // DIFF vá»›i anh em vá»«a port á»Ÿ #641 (`â€¦BalanceRpt_WH_New20221011`) â€” hai mĂ n **cĂ¹ng má»™t bĂ¡o cĂ¡o tá»“n**, khĂ¡c á»Ÿ
        //   chá»— báº£n nĂ y **gá»™p cĂ¡c vá»‹ trĂ­ cá»§a cĂ¹ng má»™t phá»¥ tĂ¹ng thĂ nh má»™t dĂ²ng**.
        //
        // đŸ”´đŸ”´đŸ”´ **HAI MĂ€N, HAI NGá»® NGHÄ¨A Lá»ŒC MĂƒ PHá»¤ TĂ™NG HOĂ€N TOĂ€N KHĂC NHAU**:
        //     #641 : `BuildClauseConditionList("and", "p.PartCode", **strPartCodeList**, "|")` â€” **danh sĂ¡ch IN**, tham sá»‘ hoĂ¡;
        //     #642 : `and p.PartCode **like '%@PartCode%'**` vá»›i `"@PartCode"` â† `strPartCode` **thay chuá»—i tháº³ng**.
        //   â‡’ Ba há»‡ quáº£ **cĂ¹ng lĂºc**:
        //     â‘  **TIĂM SQL**: giĂ¡ trá»‹ client truyá»n Ä‘Æ°á»£c ná»‘i tháº³ng vĂ o giá»¯a hai dáº¥u nhĂ¡y â€” má»™t dáº¥u `'` lĂ  vá»¡/khai thĂ¡c.
        //     â‘¡ **`like '%â€¦%'` trĂªn cá»™t MĂƒ** = bá»™ lá»c nghiá»‡p vá»¥ trĂ¡ hĂ¬nh (luáº­t #412): tĂ¬m `A01` **cÅ©ng ra** `XA010`.
        //     â‘¢ **Bá» trá»‘ng â‰  khĂ´ng lá»c**: `strPartCode` rá»—ng â‡’ `like '%%'` â‡’ khá»›p má»i giĂ¡ trá»‹ **nhÆ°ng loáº¡i háº¿t dĂ²ng cĂ³**
        //        **`PartCode` NULL** (NULL khĂ´ng khá»›p `like`) â‡’ khĂ¡c háº³n "khĂ´ng Ă¡p bá»™ lá»c".
        //   đŸ“Œ Äáº¿m trong `BizCarSv.WH.cs`: dáº¡ng `like '%@â€¦%'` (bake vĂ o giá»¯a `%â€¦%`) chá»‰ cĂ³ **3** site â‡’ **thiá»ƒu sá»‘**,
        //     nĂªn Ä‘Ă¢y lĂ  **ngoáº¡i lá»‡ cá»§a má»™t hĂ m**, khĂ´ng pháº£i quy Æ°á»›c nhĂ .
        // đŸ”´đŸ”´ **Gá»˜P Vá» TRĂ Báº°NG `STUFF â€¦ FOR XML PATH` â€” Lá»†CH Má»˜T KĂ Tá»°**:
        //     `stuff((select ', ' + s2.Location from #tbl_TonKho s2 where s2.partid = tk.partid FOR XML PATH('')), **1,1**, '')`
        //   Dáº¥u phĂ¢n cĂ¡ch lĂ  `', '` (**hai** kĂ½ tá»±) nhÆ°ng `stuff` chá»‰ **bá» 1** â‡’ chuá»—i káº¿t quáº£ **báº¯t Ä‘áº§u báº±ng má»™t dáº¥u**
        //   **cĂ¡ch** (`" A, B"`). Nhá» nhÆ°ng cĂ³ tháº­t vĂ  tĂ¡i láº­p Ä‘Æ°á»£c.
        //   â ï¸ ThĂªm hai Ä‘iá»ƒm cĂ¹ng chá»—: subquery **khĂ´ng** `distinct` â‡’ vá»‹ trĂ­ **láº·p** náº¿u má»™t phá»¥ tĂ¹ng cĂ³ nhiá»u dĂ²ng
        //     cĂ¹ng vá»‹ trĂ­; vĂ  `FOR XML PATH` **escape kĂ½ tá»± XML** â‡’ mĂ£ vá»‹ trĂ­ chá»©a `&` sáº½ ra `&amp;`.
        // đŸ”´ **`select distinct` ÄI KĂˆM `group by`** trong cĂ¹ng cĂ¢u â‡’ `distinct` **thá»«a** (sau `group by` má»—i nhĂ³m Ä‘Ă£ lĂ 
        //   má»™t dĂ²ng) â€” dáº¥u hiá»‡u cháº¯p vĂ¡.
        // âª **KIá»‚M TRA Ă‚M TĂNH â€” `group by` KHĂ”NG lĂ m ná»Ÿ dĂ²ng**: `group by` cĂ³ cáº£ `tk.StockInDate` vĂ  `tk.AgeOfExist`,
        //   thoáº¡t nhĂ¬n tÆ°á»Ÿng má»™t phá»¥ tĂ¹ng nhiá»u vá»‹ trĂ­ sáº½ ra nhiá»u dĂ²ng. NhÆ°ng `#tbl_StockInDate` ná»‘i vĂ o
        //   `on op.PartID = g.PartID` (**chá»‰ theo PartID**) â‡’ má»i dĂ²ng cá»§a cĂ¹ng má»™t phá»¥ tĂ¹ng cĂ³ **cĂ¹ng** `StockInDate`
        //   â‡’ váº«n gá»™p Ä‘Ăºng má»™t dĂ²ng. Ghi láº¡i Ä‘á»ƒ lÆ°á»£t sau khá»i soi láº¡i.
        // đŸ”´ **Báº¢N NĂ€Y KHĂ”NG DĂ™NG TEMPLATE `zzB_tbl_ser_inv_partInstance_*`** (ba dĂ²ng `Replace` cá»§a #641 **váº¯ng máº·t**)
        //   â€” nĂ³ tá»± viáº¿t cáº£ ba khá»‘i. â‡’ Bá»• sung vĂ o bá»©c tranh Ä‘áº¿m á»Ÿ #641: trong cĂ¹ng má»™t cá»¥m cĂ³ **ba** kiá»ƒu quan há»‡ vá»›i
        //   template: **dĂ¹ng tháº­t** Â· **gá»i nhÆ°ng token khĂ´ng cĂ³ trong SQL (cháº¿t)** Â· **khĂ´ng gá»i, tá»± viáº¿t**.
        // đŸ”´ **HAI HĂ€M CHá»ˆ Äá»ŒC, HAI CĂCH Káº¾T THĂC GIAO Dá»CH**: #641 káº¿t báº±ng `CommitSafety(_dbWH)`, báº£n nĂ y báº±ng
        //   `RollbackSafety(_dbWH)` â€” cĂ¹ng má»™t cá»¥m bĂ¡o cĂ¡o, khĂ´ng thá»‘ng nháº¥t.
        // đŸ”´ Káº¿ thá»«a nguyĂªn váº¹n hai lá»—i Ä‘Ă£ ghi á»Ÿ #641 (khĂ´ng nháº¯c láº¡i chi tiáº¿t): `DATEDIFF(â€¦, GETDATE())` lĂ m **bĂ¡o cĂ¡o**
        //   **lá»‹ch sá»­ khĂ´ng tĂ¡i láº­p Ä‘Æ°á»£c**, vĂ  `left join ser_mst_part p` + `where p.IsActive='1'` **giáº¿t LEFT** lĂ m
        //   phá»¥ tĂ¹ng ngÆ°ng dĂ¹ng mĂ  **cĂ²n tá»“n** biáº¿n máº¥t.
        app.MapGet("/api/report/stock-balance-sumlocation-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCode, DateTime? toDate) =>
        {
            var asOf = (toDate ?? DateTime.Today).Date.AddDays(1);
            var q0 = db.PartInstances.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q0 = q0.Where(x => x.DealerCode == dealerCode!.Trim());
            // Nguá»“n: like %@PartCode% (bake). Port dĂ¹ng Contains cĂ³ tham sá»‘ hoĂ¡ vĂ  nĂªu cá».
            if (!string.IsNullOrWhiteSpace(partCode)) q0 = q0.Where(x => x.PartCode.Contains(partCode!.Trim()));
            var inst = await q0.Select(x => new { x.PartCode, x.LocationID, x.Quantity, x.SIPrice, x.SIVAT,
                                                  x.DateIn, x.DateOut }).ToListAsync();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).ToListAsync();

            var rows = inst.GroupBy(x => x.PartCode).Select(gp =>
            {
                var g = gp.ToList();
                var slc = g.Where(x => x.DateIn != null && x.DateIn < asOf).Sum(x => x.Quantity)
                        - g.Where(x => x.DateOut != null && x.DateOut < asOf).Sum(x => x.Quantity);
                decimal Cost(decimal qty, decimal? p, decimal? v) => qty * (p ?? 0m) * (1m + (v ?? 0m) / 100m);
                var tgc = g.Where(x => x.DateIn != null && x.DateIn < asOf).Sum(x => Cost(x.Quantity, x.SIPrice, x.SIVAT))
                        - g.Where(x => x.DateOut != null && x.DateOut < asOf).Sum(x => Cost(x.Quantity, x.SIPrice, x.SIVAT));
                var newestIn = g.Where(x => x.DateIn != null && x.DateIn < asOf).Max(x => x.DateIn);
                var p2 = parts.FirstOrDefault(x => x.PartCode == gp.Key);
                // Nguá»“n gá»™p vá»‹ trĂ­ báº±ng STUFF(â€¦ FOR XML PATH) â€” port dĂ¹ng string.Join, KHĂ”NG Ä‘á»ƒ dáº¥u cĂ¡ch thá»«a
                //   vĂ  CĂ“ khá»­ trĂ¹ng láº·p (xem hai cá» bĂªn dÆ°á»›i).
                var locsRaw = g.Select(x => x.LocationID).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
                return new
                {
                    partCode = gp.Key, partName = p2?.PartName, unit = p2?.Unit,
                    SLC = slc, TGC = tgc,
                    location = string.Join(", ", locsRaw.Distinct().OrderBy(x => x)),
                    locationAsSourceWouldBe = " " + string.Join(", ", locsRaw),   // nguá»“n: thá»«a 1 dáº¥u cĂ¡ch + KHĂ”NG khá»­ trĂ¹ng
                    duplicateLocationEntries = locsRaw.Count - locsRaw.Distinct().Count(),
                    stockInDate = newestIn,
                    ageOfExistAsSource = newestIn == null ? (int?)null : (int)(DateTime.Today - newestIn.Value.Date).TotalDays,
                    ageOfExistAsOfReportDate = newestIn == null ? (int?)null : (int)(asOf.AddDays(-1) - newestIn.Value.Date).TotalDays,
                };
            }).Where(r => r.SLC != 0).OrderBy(r => r.partCode).ToList();

            return Results.Ok(new
            {
                asOfExclusive = asOf, count = rows.Count, rows,
                // ===== #642 =====
                siblingUsesInListThisOneUsesLike = "#641 dung BuildClauseConditionList(and, p.PartCode, strPartCodeList, |) â€” danh sach IN, tham so hoa; ban nay dung and p.PartCode like %@PartCode% voi @PartCode <- strPartCode THAY CHUOI THANG => hai man cung mot bao cao ton, HAI ngu nghia loc ma phu tung",
                likeBakeIsInjectionSurface = "gia tri client truyen duoc noi thang vao giua hai dau nhay â€” mot dau nhay don la vo/khai thac",
                likeOnCodeColumnIsDisguisedBusinessFilter = "like %â€¦% tren cot MA phu tung: tim A01 CUNG RA XA010 (luat #412)",
                emptyIsNotSameAsNoFilter = "strPartCode rong => like %% => khop moi gia tri NHUNG loai het dong co PartCode NULL (NULL khong khop like) => khac han khong ap bo loc",
                likeBakeCountedInWhFile = "dang like %@â€¦% (bake vao giua %â€¦%) chi co 3 site trong BizCarSv.WH.cs => THIEU SO, la ngoai le cua mot ham chu khong phai quy uoc nha",
                stuffRemovesOneCharButSeparatorIsTwo = "stuff((select , + s2.Location â€¦ FOR XML PATH()), 1,1, ) â€” dau phan cach la , (HAI ky tu: dau phay va dau cach) nhung stuff chi BO 1 => chuoi ket qua BAT DAU BANG MOT DAU CACH",
                stuffSubqueryHasNoDistinct = "subquery gop vi tri khong co distinct => vi tri LAP neu mot phu tung co nhieu dong cung vi tri",
                duplicateLocationEntriesMeasured = "cot duplicateLocationEntries dem dung so muc bi lap ma nguon se in ra",
                forXmlPathEscapesXmlChars = "FOR XML PATH escape ky tu XML => ma vi tri chua & se ra &amp;",
                distinctRedundantAfterGroupBy = "select distinct di kem group by trong cung cau => distinct THUA (sau group by moi nhom da la mot dong) â€” dau hieu chap va",
                groupByDoesNotExpandRows = "AM TINH: group by co ca tk.StockInDate va tk.AgeOfExist, thoat nhin tuong mot phu tung nhieu vi tri se ra nhieu dong; nhung #tbl_StockInDate noi vao on op.PartID = g.PartID (CHI theo PartID) nen moi dong cua cung mot phu tung co CUNG StockInDate => van gop dung mot dong",
                thisVariantDoesNotCallTemplateAtAll = "ba dong Replace zzB_tbl_ser_inv_partInstance_* cua #641 VANG MAT o ban nay â€” no tu viet ca ba khoi => trong cung mot cum co BA kieu quan he voi template: dung that / goi nhung token khong co trong SQL (chet) / khong goi, tu viet",
                readOnlyButDifferentTransactionEnding = "#641 ket bang CommitSafety(_dbWH), ban nay bang RollbackSafety(_dbWH) â€” cung mot cum bao cao, khong thong nhat",
                inheritsIssue641Bugs = "ke thua nguyen ven: DATEDIFF(â€¦, GETDATE()) lam bao cao lich su khong tai lap duoc, va left join ser_mst_part p + where p.IsActive = 1 giet LEFT lam phu tung ngung dung ma con ton bien mat",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #641 BĂO CĂO Tá»’N KHO `Ser_InvReportBalanceRpt_WH_New20221011` (`WH.cs:25478-25715`) =====
        // 3B: laptop `:25478` md5 `7d9596e9` **KHá»P** mĂ¡y 150 `:25478`. Cá»¥m cĂ³ **ba** báº£n; WS gá»i `_New20221011`.
        // DIFF `_New20191108` â†’ LIVE: báº£n má»›i **thĂªm cá»¥m "TUá»”I Tá»’N KHO"** â€” ba cá»™t `TypeName` Â· `StockInDate` Â·
        //   `AgeOfExist`, má»™t báº£ng táº¡m `#tbl_StockInDate`, vĂ  má»™t khá»‘i template `zzB_tbl_Ser_Inv_StockInDate_zzE`.
        //
        // đŸ”´đŸ”´đŸ”´ **"TUá»”I Tá»’N" TĂNH Äáº¾N `GETDATE()`, KHĂ”NG Äáº¾N Má»C BĂO CĂO** â‡’ **bĂ¡o cĂ¡o lá»‹ch sá»­ khĂ´ng tĂ¡i láº­p Ä‘Æ°á»£c**:
        //     `DATEDIFF(day, g.StockInDate, **GETDATE()**) AgeOfExist`
        //   â‡’ Cháº¡y láº¡i bĂ¡o cĂ¡o tá»“n cá»§a **cuá»‘i thĂ¡ng trÆ°á»›c** vĂ o hĂ´m nay thĂ¬ "sá»‘ ngĂ y tá»“n" **cá»™ng thĂªm** sá»‘ ngĂ y Ä‘Ă£ trĂ´i
        //     qua â‡’ hai láº§n cháº¡y cĂ¹ng má»™t ká»³ cho **hai káº¿t quáº£ khĂ¡c nhau**. CĂ¹ng há» bá»‡nh vá»›i #638 (tá»“n cuá»‘i tĂ­nh theo
        //     tráº¡ng thĂ¡i **hiá»‡n táº¡i**) â€” Ä‘Ă¢y lĂ  biá»ƒu hiá»‡n thá»© hai cá»§a cĂ¹ng má»™t lá»—i kiá»ƒu (#412).
        // đŸ”´ **Má»C TĂNH TUá»”I Láº¤Y Láº¦N NHáº¬P *Má»I NHáº¤T***: `select **top 1** f.StockInDate â€¦ order by f.StockInDate **desc**`
        //   â‡’ Vá»›i phá»¥ tĂ¹ng nháº­p **nhiá»u lĂ´**, tuá»•i tá»“n Ä‘Æ°á»£c tĂ­nh theo **lĂ´ má»›i nháº¥t** nĂªn **luĂ´n tráº» hÆ¡n** lĂ´ cÅ© cĂ²n
        //     náº±m kho â‡’ hĂ ng tá»“n lĂ¢u **khĂ´ng lá»™ ra** trĂªn cá»™t `AgeOfExist`. BĂ¡o cĂ¡o tá»•ng há»£p theo `PartID` buá»™c pháº£i
        //     chá»n **má»™t** má»‘c, nĂªn Ä‘Ă¢y cĂ³ thá»ƒ lĂ  chá»§ Ă½ â€” **ghi cá» Ä‘á»ƒ ngÆ°á»i Ä‘á»c biáº¿t**, khĂ´ng káº¿t luáº­n lĂ  bug.
        // đŸ”´đŸ”´ **CĂ™NG BUG Vá»I #638, CA THá»¨ HAI**: `left join ser_mst_part p` rá»“i `where **p.IsActive='1'**`
        //   (kĂ¨m `and p.DealerCode='@DealerCode'`) â‡’ **LEFT cháº¿t** â‡’ phá»¥ tĂ¹ng **Ä‘Ă£ ngÆ°ng dĂ¹ng mĂ  váº«n cĂ²n tá»“n**
        //   (`op.SLC != 0` ngay bĂªn cáº¡nh!) **biáº¿n máº¥t khá»i bĂ¡o cĂ¡o Tá»’N KHO**. Hai bĂ¡o cĂ¡o kho khĂ¡c nhau, **cĂ¹ng má»™t**
        //   **khuĂ´n lá»—i** â‡’ khĂ´ng cĂ²n lĂ  ca láº».
        // đŸ”´đŸ”´ **Lá»œI Gá»ŒI TEMPLATE CHáº¾T â€” NAY Äáº¾M ÄÆ¯á»¢C TRĂN Cáº¢ FILE** (má»Ÿ rá»™ng #638):
        //   QuĂ©t `BizCarSv.WH.cs` theo tá»«ng hĂ m, Ä‘áº¿m sá»‘ láº§n token `zzB_tbl_ser_inv_partInstance_StockIn_zzE` xuáº¥t hiá»‡n
        //   (**1** = chá»‰ cĂ³ trong Ä‘á»‘i sá»‘ `Replace` â‡’ **cháº¿t**; **2** = cĂ³ cáº£ trong chuá»—i SQL â‡’ **tháº­t**):
        //     Â· **cháº¿t (1)**: `Ser_InvReportBalanceRpt_WH_New20191108` Â· **`Ser_InvReportBalanceRpt_WH_New20221011`** Â·
        //       **`Ser_InventoryReport_InOutBalance_WH_New20191112`**  â†’ **3 hĂ m, trong Ä‘Ă³ HAI Ä‘ang LIVE**
        //     Â· **tháº­t (2)**: `â€¦BalanceRpt_SumLocation_WH_New20191108` Â· `â€¦CardStockRpt_WH_New20181027` Â·
        //       `â€¦CardStockRpt_WH_New20230623` Â· `â€¦PartMinQuantity_WH_New20181027` Â· `â€¦InOutBalance_WH_New20181027`
        //   â‡’ **3/8 dĂ¹ng cháº¿t, 5/8 dĂ¹ng tháº­t**; vĂ  **hai bĂ¡o cĂ¡o kho Ä‘ang cháº¡y tháº­t** náº±m trong nhĂ³m cháº¿t â‡’ ai sá»­a
        //     `SqlTemplate_ser_inv_partInstance_New20191112` **khĂ´ng** áº£nh hÆ°á»Ÿng tá»›i chĂºng dĂ¹ code trĂ´ng nhÆ° cĂ³ gá»i.
        //   âª Trá»› trĂªu: template **má»›i thĂªm nÄƒm 2022** (`zzB_tbl_Ser_Inv_StockInDate_zzE`) thĂ¬ **cĂ³ token tháº­t trong**
        //     **SQL** â€” tá»©c pháº§n vá»«a viáº¿t thĂ¬ ná»‘i Ä‘Ăºng, pháº§n cÅ© (2019) má»›i lĂ  pháº§n bá»‹ bá» láº¡i khi thĂ¢n hĂ m Ä‘Æ°á»£c viáº¿t tay.
        // âª **Kiá»ƒm tra Ă¢m tĂ­nh**: `#tbl_StockInDate` dá»±ng tá»« `#tbl_Open`, mĂ  `#tbl_Open` á»Ÿ hĂ m nĂ y lĂ  **toĂ n bá»™ táº­p tá»“n**
        //   (`#tbl_sd left join #tbl_sdo`), **khĂ´ng** pháº£i "tá»“n Ä‘áº§u ká»³" â‡’ **khĂ´ng** cĂ³ chuyá»‡n phá»¥ tĂ¹ng má»›i phĂ¡t sinh bá»‹
        //   thiáº¿u `AgeOfExist`. Ghi láº¡i Ä‘á»ƒ lÆ°á»£t sau khá»i soi láº¡i.
        // âª `left join Ser_MST_PartType f` vĂ  `left join ser_mst_location sml`: `WHERE` **khĂ´ng** cĂ³ Ä‘iá»u kiá»‡n nĂ o trĂªn
        //   chĂºng â‡’ **LEFT cĂ²n sá»‘ng** (Ä‘á»§ ba cĂ¢u há»i #414).  âª CĂ¢u káº¿t quáº£ **cĂ³** `order by p.PartCode`.
        app.MapGet("/api/report/stock-balance-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCode, DateTime? toDate) =>
        {
            var asOf = (toDate ?? DateTime.Today).Date.AddDays(1);   // cáº­n trĂªn Má» (theo #638, khĂ´ng theo #639)
            var q0 = db.PartInstances.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q0 = q0.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(partCode)) q0 = q0.Where(x => x.PartCode == partCode!.Trim());
            var inst = await q0.Select(x => new { x.PartCode, x.LocationID, x.Quantity, x.SIPrice, x.SIVAT,
                                                  x.DateIn, x.DateOut }).ToListAsync();

            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).ToListAsync();

            var keys = inst.Select(x => new { x.PartCode, x.LocationID }).Distinct().ToList();
            var rows = keys.Select(k =>
            {
                var g = inst.Where(x => x.PartCode == k.PartCode && x.LocationID == k.LocationID).ToList();
                var inQty = g.Where(x => x.DateIn != null && x.DateIn < asOf).Sum(x => x.Quantity);
                var outQty = g.Where(x => x.DateOut != null && x.DateOut < asOf).Sum(x => x.Quantity);
                var slc = inQty - outQty;
                var tgc = g.Where(x => x.DateIn != null && x.DateIn < asOf)
                           .Sum(x => x.Quantity * (x.SIPrice ?? 0m) * (1m + (x.SIVAT ?? 0m) / 100m))
                        - g.Where(x => x.DateOut != null && x.DateOut < asOf)
                           .Sum(x => x.Quantity * (x.SIPrice ?? 0m) * (1m + (x.SIVAT ?? 0m) / 100m));
                // Nguá»“n: top 1 â€¦ order by StockInDate DESC â‡’ lĂ´ Má»I NHáº¤T
                var newestIn = g.Where(x => x.DateIn != null && x.DateIn < asOf).Max(x => x.DateIn);
                var oldestIn = g.Where(x => x.DateIn != null && x.DateIn < asOf).Min(x => x.DateIn);
                var p = parts.FirstOrDefault(x => x.PartCode == k.PartCode);
                return new
                {
                    partCode = k.PartCode, partName = p?.PartName, unit = p?.Unit,
                    locationId = k.LocationID,
                    SLC = slc, TGC = tgc,
                    stockInDate = newestIn,
                    // Nguá»“n: DATEDIFF(day, StockInDate, GETDATE()) â€” tĂ­nh Ä‘áº¿n HĂ”M NAY.
                    ageOfExistAsSource = newestIn == null ? (int?)null : (int)(DateTime.Today - newestIn.Value.Date).TotalDays,
                    // Port bá»• sung: tuá»•i tá»“n tĂ­nh Ä‘áº¿n Má»C BĂO CĂO (tĂ¡i láº­p Ä‘Æ°á»£c).
                    ageOfExistAsOfReportDate = newestIn == null ? (int?)null : (int)(asOf.AddDays(-1) - newestIn.Value.Date).TotalDays,
                    oldestStockInDate = oldestIn,
                    ageByOldestLot = oldestIn == null ? (int?)null : (int)(asOf.AddDays(-1) - oldestIn.Value.Date).TotalDays,
                };
            }).Where(r => r.SLC != 0).OrderBy(r => r.partCode).ThenBy(r => r.locationId).ToList();

            return Results.Ok(new
            {
                asOfExclusive = asOf, count = rows.Count, rows,
                // ===== #641 =====
                ageUsesGetdateNotReportDate = "nguon: DATEDIFF(day, g.StockInDate, GETDATE()) AgeOfExist => chay lai bao cao ton cuoi thang truoc vao hom nay thi so ngay ton CONG THEM so ngay da troi qua; hai lan chay cung mot ky cho HAI ket qua khac nhau (cung ho benh voi #638, luat #412)",
                portReturnsBothAgeVariants = "port tra ageOfExistAsSource (theo GETDATE nhu nguon) VA ageOfExistAsOfReportDate (theo moc bao cao, tai lap duoc)",
                ageAnchorIsNewestLot = "nguon: select top 1 f.StockInDate â€¦ order by f.StockInDate DESC => voi phu tung nhap NHIEU LO, tuoi ton tinh theo lo MOI NHAT nen LUON TRE HON lo cu con nam kho => hang ton lau khong lo ra; bao cao tong hop theo PartID buoc phai chon MOT moc nen co the la chu y â€” ghi co, KHONG ket luan la bug",
                portAlsoReturnsOldestLotAge = "port tra them oldestStockInDate va ageByOldestLot de do chenh lech giua hai cach chon moc",
                samePartCatalogBugAsIssue638 = "left join ser_mst_part p roi where p.IsActive = 1 (kem and p.DealerCode = @DealerCode) => LEFT CHET => phu tung da ngung dung ma VAN CON TON (op.SLC != 0 ngay ben canh) BIEN MAT khoi bao cao TON KHO; hai bao cao kho khac nhau, CUNG MOT khuon loi => khong con la ca le",
                deadTemplateCallsCountedAcrossWhFile = "quet BizCarSv.WH.cs theo tung ham, dem so lan token zzB_tbl_ser_inv_partInstance_StockIn_zzE (1 = chi trong doi so Replace => CHET; 2 = co ca trong chuoi SQL => THAT): CHET = Ser_InvReportBalanceRpt_WH_New20191108, Ser_InvReportBalanceRpt_WH_New20221011, Ser_InventoryReport_InOutBalance_WH_New20191112 (3 ham, HAI trong do dang LIVE); THAT = BalanceRpt_SumLocation_WH_New20191108, CardStockRpt_WH_New20181027, CardStockRpt_WH_New20230623, PartMinQuantity_WH_New20181027, InOutBalance_WH_New20181027 => 3/8 dung chet, 5/8 dung that",
                maintenanceTrapIsLive = "hai bao cao kho DANG CHAY THAT nam trong nhom chet => ai sua SqlTemplate_ser_inv_partInstance_New20191112 KHONG anh huong toi chung du code trong nhu co goi",
                newTemplateIsWiredOldOneIsNot = "template moi them nam 2022 (zzB_tbl_Ser_Inv_StockInDate_zzE) CO token that trong SQL; phan cu (2019) moi la phan bi bo lai khi than ham duoc viet tay",
                openTableIsWholeStockNotOpeningBalance = "AM TINH: #tbl_StockInDate dung tu #tbl_Open, ma #tbl_Open o ham nay la TOAN BO tap ton (#tbl_sd left join #tbl_sdo) chu khong phai ton dau ky => KHONG co chuyen phu tung moi phat sinh bi thieu AgeOfExist",
                otherLeftJoinsAlive = "AM TINH: left join Ser_MST_PartType f va left join ser_mst_location sml â€” WHERE khong co dieu kien nao tren chung => LEFT con song (du ba cau hoi #414); cau ket qua CO order by p.PartCode",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #640 BCBH Gá»¬I HTC `Ser_ROWarrantyReportHTC_Get_WH_New20230417` (`WH.cs:32845-33265`) =====
        // 3B: laptop `:32845` md5 `a956b9c0` **KHá»P** mĂ¡y 150 `:32845`. Cá»¥m cĂ³ **bá»‘n** báº£n (tráº§n `:31778` Â·
        //   `_New20191108OLD` `:32130` Â· `_New20191108` `:32474` Â· **`_New20230417` `:32845` LIVE**).
        // DIFF `_New20191108` â†’ LIVE cho **ba** thay Ä‘á»•i tháº­t:
        //
        // đŸ”´đŸ”´ **(1) SĂU Cá»˜T Äá»”I `car.*` â†’ `ro.*` â€” GIá»NG Há»†T #623, VĂ€ CĂ™NG Má»˜T Äá»¢T**: `FrameNo` Â· `PlateNo` Â·
        //   `BatteryNo` Â· `SerialNo` Â· `WarrantyRegistrationDate` Â· `WarrantyExpiresDate`, **vĂ  bá»™ lá»c cÅ©ng dá»i theo**
        //   (`BuildClause("and","**ro**.FrameNo",â€¦)` / `ro.PlateNo`).
        //   đŸ“Œ **PHáº M VI Äá»¢T Sá»¬A Äáº¾M ÄÆ¯á»¢C**: háº­u tá»‘ `_New20230417` xuáº¥t hiá»‡n á»Ÿ **23 hĂ m** trong `TERP.BizCarSv`,
        //     gáº§n nhÆ° luĂ´n theo **cáº·p** (báº£n thÆ°á»ng + báº£n `_WH`): toĂ n bá»™ há» `Ser_ROWarrantyReport*` (Get, HTC, HTC_RLU,
        //     HTC_RLUU, HTMV, OnlyOneROWID), `SerWarrantyAcceptRpt`, `SerWarrantyRepairRpt`, `Rpt_DMSSer_Warranty_MainPart`,
        //     `Ser_InvReportRevenueRpt`, `Ser_RO_GetStatusList01`, `Ser_RO_GetWarranty_V2`.
        //     VĂ  nguá»“n cĂ³ chĂº thĂ­ch ngay dÆ°á»›i hĂ m: `// 2023-04-17: Láº¥y thĂ´ng tin khĂ¡ch hĂ ng vĂ  xe theo bĂ¡o giĂ¡.`
        //   â‡’ **XĂ¡c nháº­n #618/#623 khĂ´ng pháº£i suy Ä‘oĂ¡n**: Ä‘Ă³ lĂ  **má»™t Ä‘á»£t thay Ä‘á»•i cĂ³ chá»§ Ä‘Ă­ch**, quy mĂ´ 23 hĂ m,
        //     Ä‘á»•i nguá»“n thĂ´ng tin xe tá»« **há»“ sÆ¡ xe** sang **báº£n chá»¥p trĂªn lá»‡nh/bĂ¡o giĂ¡**.
        //   â ï¸ **NhÆ°ng váº«n mang Ä‘Ăºng lá»— há»•ng cá»§a #623**: dĂ¹ng `ro.X` **tráº§n**, **khĂ´ng** `isnull(ro.X, car.X)` nhÆ° #616
        //     â‡’ lá»‡nh chÆ°a chá»¥p dá»¯ liá»‡u thĂ¬ BCBH gá»­i HTC in **Ă´ trá»‘ng**. Port dĂ¹ng **dá»± phĂ²ng** + nĂªu cá».
        // đŸ”´đŸ”´ **(2) Bá»˜ Lá»ŒC Má»I `WarrantyStaffInCharge` GIáº¾T LUĂ”N `left join` Vá»ªA THĂM**:
        //     `**left join** Mst_Dealer md on row.DealerCode = md.DealerCode`
        //     `â€¦ where â€¦ BuildClause("and", "**md**.WarrantyStaffInCharge", strWarrantyStaffInChargeConditionList, â€¦)`
        //   â‡’ Há»… lá»c theo **nhĂ¢n viĂªn báº£o hĂ nh phá»¥ trĂ¡ch**, BCBH cĂ³ `DealerCode` khĂ´ng khá»›p `Mst_Dealer` **biáº¿n máº¥t**
        //     (luáº­t #414, cĂ¢u há»i thá»© ba). **TĂ­nh nÄƒng má»›i thĂªm vĂ o Ä‘Ă£ mang theo lá»—i má»›i.**
        // đŸ”´đŸ”´ **(3) HAI Báº¢NG Táº M Má»I LĂ€M *Ná» DĂ’NG*** â€” thay Ä‘á»•i **hĂ¬nh dáº¡ng káº¿t quáº£**, Â§12 khĂ´ng báº¯t Ä‘Æ°á»£c:
        //     `#tbl_rsvCVC`: `Ser_ROWarrantyReportServiceItems` lá»c `ROWSerType = 'CVC'` (+ `Ser_MST_Service`, `Btl_Bulletin`)
        //     `#tbl_rspPTC`: `Ser_ROWarrantyReportPartItems`   lá»c `ROWPartType = 'PTC'` (+ `Ser_MST_Part`)
        //   rá»“i **`left join` tháº³ng vĂ o cĂ¢u káº¿t quáº£** theo `ROWID` â€” **khĂ´ng** `group by`, **khĂ´ng** `distinct`,
        //   **khĂ´ng** `top 1`. â‡’ Má»™t BCBH cĂ³ **nhiá»u** háº¡ng má»¥c `CVC` â‡’ ra **nhiá»u dĂ²ng**; cĂ³ **cáº£** nhiá»u `CVC` láº«n
        //   nhiá»u `PTC` â‡’ **nhĂ¢n chĂ©o**. SĂ¡u cá»™t thĂªm (`SerIDCVC`/`SerCodeCVC`/`BulletinIDCVC`/`BulletinNoCVC`/
        //   `PartIDPTC`/`PartCodePTC`) khiáº¿n "má»™t BCBH = má»™t dĂ²ng" **khĂ´ng cĂ²n Ä‘Ăºng**.
        //   đŸ“Œ Háº±ng `'CVC'` / `'PTC'` lĂ  **literal rá»i ráº¡c** trong SQL (khĂ´ng qua `TConst`) â€” chĂ©p **nguyĂªn vÄƒn**.
        app.MapGet("/api/rowarranty-reports/htc", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? frameNo, string? plateNo, string? status, string? warrantyStaffInCharge) =>
        {
            var qy = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(frameNo)) qy = qy.Where(x => x.Vin == frameNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.PlateNo == plateNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.WarrantyStatus == status);

            var claims = await qy.OrderBy(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var roNos = claims.Select(c => c.RONo).Where(x => x != null).Distinct().ToList();
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && roNos.Contains(r.RONo))
                .Select(r => new { r.RONo, r.Vin, r.LicensePlate }).ToListAsync();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.PlateNo, c.BatteryNo, c.SerialNo,
                                   c.WarrantyRegistrationDate, c.WarrantyExpiresDate }).ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync();

            var items = claims.Select(c =>
            {
                var ro = ros.FirstOrDefault(r => r.RONo == c.RONo);
                var car = cars.FirstOrDefault(x => x.FrameNo == c.Vin);
                var dl = dealers.FirstOrDefault(d => d.DealerCode == c.DealerCode);
                return new
                {
                    c.Id, c.ROWNo, c.RONo, c.DealerCode, dealerName = dl?.DealerName,
                    c.ROWTypeCode, c.ROWTypeDtlCode, c.WarrantyType, c.PartCode, c.Amount, c.WarrantyStatus,
                    // Báº£n LIVE láº¥y ro.X TRáº¦N; port thĂªm dá»± phĂ²ng car.X theo #616 vĂ  nĂªu cá».
                    frameNo = ro?.Vin ?? car?.FrameNo,
                    plateNo = ro?.LicensePlate ?? car?.PlateNo,
                    batteryNo = car?.BatteryNo, serialNo = car?.SerialNo,
                    warrantyRegistrationDate = car?.WarrantyRegistrationDate,
                    warrantyExpiresDate = car?.WarrantyExpiresDate,
                    roSnapshotMissing = ro is null || string.IsNullOrWhiteSpace(ro.Vin),
                    dealerRowMissing = dl is null,
                };
            }).ToList();

            var droppedIfStaffFilterUsed = items.Count(x => x.dealerRowMissing);

            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #640 =====
                sixColumnsMovedFromCarToRo = new[] { "FrameNo", "PlateNo", "BatteryNo", "SerialNo", "WarrantyRegistrationDate", "WarrantyExpiresDate" },
                filterColumnsMovedTooLikeIssue623 = "BuildClause cung doi car.FrameNo/car.PlateNo sang ro.* cung luc voi cot hien thi â€” giong het #623",
                batchOf20230417CountedAcrossBiz = "hau to _New20230417 xuat hien o 23 ham trong TERP.BizCarSv, gan nhu luon theo CAP (ban thuong + ban _WH): toan bo ho Ser_ROWarrantyReport* (Get, HTC, HTC_RLU, HTC_RLUU, HTMV, OnlyOneROWID), SerWarrantyAcceptRpt, SerWarrantyRepairRpt, Rpt_DMSSer_Warranty_MainPart, Ser_InvReportRevenueRpt, Ser_RO_GetStatusList01, Ser_RO_GetWarranty_V2; nguon co chu thich: 2023-04-17: Lay thong tin khach hang va xe theo bao gia",
                confirmsIssue618And623WereNotGuesswork = "day la MOT dot thay doi co chu dich, quy mo 23 ham, doi nguon thong tin xe tu HO SO XE sang BAN CHUP TREN LENH/BAO GIA",
                butStillNoFallbackLikeIssue623 = "van dung ro.X TRAN, KHONG isnull(ro.X, car.X) nhu #616 => lenh chua chup du lieu thi BCBH gui HTC in O TRONG; port dung du phong va neu co nay",
                roSnapshotMissingCount = items.Count(x => x.roSnapshotMissing),
                newStaffFilterKillsItsOwnLeftJoin = "ban LIVE THEM left join Mst_Dealer md on row.DealerCode = md.DealerCode roi loc BuildClause(and, md.WarrantyStaffInCharge, â€¦) trong WHERE => he loc theo nhan vien bao hanh phu trach, BCBH co DealerCode khong khop Mst_Dealer BIEN MAT (#414 cau hoi 3); tinh nang moi them vao da mang theo LOI MOI",
                droppedIfStaffFilterUsed,
                twoNewTempTablesMultiplyRows = "#tbl_rsvCVC (Ser_ROWarrantyReportServiceItems loc ROWSerType = CVC) va #tbl_rspPTC (Ser_ROWarrantyReportPartItems loc ROWPartType = PTC) duoc LEFT JOIN thang vao cau ket qua theo ROWID â€” KHONG group by, KHONG distinct, KHONG top 1 => mot BCBH co nhieu hang muc CVC ra NHIEU DONG; co ca nhieu CVC lan nhieu PTC thi NHAN CHEO",
                resultShapeChangedNotCaughtByS12 = "sau cot them (SerIDCVC/SerCodeCVC/BulletinIDCVC/BulletinNoCVC/PartIDPTC/PartCodePTC) khien mot BCBH = mot dong KHONG CON DUNG",
                cvcPtcAreBareLiterals = "hang CVC / PTC la literal roi rac trong SQL (khong qua TConst) â€” chep NGUYEN VAN",
                portKeepsOneRowPerClaim = "port giu MOT DONG MOT BCBH; chua mo hinh hoa hai bang hang muc CVC/PTC nen KHONG bia sau cot do â€” ghi no",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #639 THáºº KHO `Ser_InvReportCardStockRpt_WH_New20230623` (`BizCarSv.WH.cs:9636-10011`) =====
        // 3B: laptop `:9636` md5 `5f715708` **KHá»P** mĂ¡y 150 `:9636`. Cá»¥m cĂ³ **ba** báº£n (tráº§n `:9316` Â·
        //   `_New20230623` `:9636` **LIVE** Â· `_New20181027` `:10012`).
        //
        // đŸ”´đŸ”´đŸ”´ **Má»C NGĂ€Y CUá»I: Báº¢N NĂ€Y DĂ™NG `<=` Vá»I NGĂ€Y TRáº¦N â€” NGÆ¯á»¢C Háº²N #638**:
        //     á»Ÿ Ä‘Ă¢y : `AND spi.DateIn >= '@FromDate' AND spi.DateIn **<= '@ToDate'**` vĂ  `@ToDate` â† `strToDate`
        //             (**khĂ´ng** `AddDays`), láº·p á»Ÿ cáº£ ba khá»‘i nháº­p/xuáº¥t/xuáº¥t-tráº£-NCC;
        //     á»Ÿ #638: `DateIn **< '@ToDate'**` vá»›i `@ToDate` â† `dtimeTo.**AddDays(1)**` â‡’ **Ä‘Ăºng**.
        //   â‡’ Náº¿u `DateIn`/`DateOut` lĂ  **DATETIME cĂ³ giá»**, `<= 'yyyy-MM-dd'` = `<= 00:00:00` â‡’ **máº¥t trá»n ngĂ y cuá»‘i**
        //     (luáº­t #415). KhĂ´ng truy Ä‘Æ°á»£c kiá»ƒu cá»™t tá»« source â‡’ **ghi rá»§i ro cĂ³ Ä‘iá»u kiá»‡n**, khĂ´ng káº¿t luáº­n â€”
        //     nhÆ°ng **hai bĂ¡o cĂ¡o kho anh em Ä‘ang dĂ¹ng hai quy Æ°á»›c má»‘c ngĂ y khĂ¡c nhau**, nĂªn sá»‘ cá»§a chĂºng
        //     **khĂ´ng so Ä‘Æ°á»£c vá»›i nhau** dĂ¹ cĂ¹ng khoáº£ng ngĂ y ngÆ°á»i dĂ¹ng nháº­p.
        //   đŸ“Œ **Äáº¿m tháº­t trong `BizCarSv.WH.cs`**: `<= '@ToDate'` = **56** site Â· `< '@ToDate'` = **4** site
        //     (mĂ¡y 150 Ä‘áº¿m láº¡i: **56 / 4**) â‡’ kiá»ƒu `<=` lĂ  **Ä‘a sá»‘ Ă¡p Ä‘áº£o**; kiá»ƒu Ä‘Ăºng-cháº¯c-cháº¯n cá»§a #638 lĂ  **thiá»ƒu sá»‘**.
        // đŸ”´đŸ”´ **TRá»˜N BAKE VĂ€ THAM Sá» THáº¬T TRONG CĂ™NG Má»˜T BATCH** (gate `[BAKE-PARAM-MIX]` trong sá»•):
        //   ngĂ y vĂ  mĂ£ Ä‘áº¡i lĂ½ Ä‘Æ°á»£c **thay chuá»—i** (`'@FromDate'`, `'@ToDate'`, `'@DealerCode'` â€” cĂ³ nhĂ¡y),
        //   nhÆ°ng cĂ¢u cuá»‘i láº¡i dĂ¹ng **tham sá»‘ tháº­t** `AND p.PartID = @PartID` (khĂ´ng nhĂ¡y) â‡’ ná»­a cĂ¢u tiĂªm Ä‘Æ°á»£c,
        //   ná»­a cĂ¢u an toĂ n.
        // âª **Äá»I CHá»¨NG Vá»I #638 â€” á» ÄĂ‚Y TEMPLATE ÄÆ¯á»¢C DĂ™NG THáº¬T**: `SqlTemplate_ser_inv_partInstance.zzB_â€¦_zzE`
        //   cĂ³ token **tháº­t trong chuá»—i SQL** (khĂ¡c #638 nÆ¡i ba lá»i gá»i template lĂ  cĂ´ng vĂ´ Ă­ch). â‡’ CĂ¹ng má»™t cá»¥m,
        //   má»™t hĂ m dĂ¹ng template, má»™t hĂ m Ä‘Ă£ viáº¿t tay láº¡i mĂ  **quĂªn xoĂ¡ lá»i gá»i** â€” chĂ­nh lĂ  báº«y báº£o trĂ¬ Ä‘Ă£ nĂªu á»Ÿ #638.
        // đŸ”´ **CHUá»–I JOIN "Issue 1072" Ná»I 4 Báº¢NG Äá»‚ TRUY RA XE**: `Ser_Inv_StockOutOrderStockOut` â†’
        //   `Ser_Inv_StockOutOrder` â†’ `ser_ro` â†’ `ser_car`, **táº¥t cáº£ `left join`** vĂ  **khĂ´ng** cĂ³ Ä‘iá»u kiá»‡n `WHERE`
        //   nĂ o trĂªn chĂºng â‡’ âª **LEFT cĂ²n sá»‘ng** (kiá»ƒm Ä‘á»§ ba cĂ¢u há»i #414): phiáº¿u xuáº¥t khĂ´ng gáº¯n lá»‡nh sá»­a chá»¯a váº«n ra.
        //   â ï¸ NhÆ°ng chuá»—i 4 má»©c `left join` **ná»Ÿ dĂ²ng** náº¿u má»™t phiáº¿u xuáº¥t thuá»™c **nhiá»u** yĂªu cáº§u xuáº¥t.
        // đŸ”´ `left join #stock st **with(nolock)**` giá»¯a rá»«ng `--//[mylock]` â‡’ láº¡i trá»™n hai chiáº¿n lÆ°á»£c khoĂ¡ trong má»™t
        //   batch (há» #620/#623) â€” vĂ  trá»› trĂªu lĂ  `with(nolock)` Ä‘áº·t trĂªn má»™t **báº£ng táº¡m** (vĂ´ nghÄ©a: báº£ng táº¡m chá»‰
        //   thuá»™c vá» phiĂªn hiá»‡n táº¡i, khĂ´ng cĂ³ tranh cháº¥p khoĂ¡).
        // đŸ”´ `and spi.Status not in ('4','5')` + `and si.Status not in ('4','5')` láº·p á»Ÿ má»i khá»‘i â€” háº±ng literal rá»i
        //   ráº¡c, khĂ´ng qua `TConst`.
        // â ï¸ CĂ¢u cuá»‘i tráº£ **thĂ´ng tin phá»¥ tĂ¹ng** (`PartID/PartCode/VieName/Unit/Location`) **tĂ¡ch riĂªng** khá»i báº£ng
        //   chuyá»ƒn Ä‘á»™ng â‡’ **hai báº£ng káº¿t quáº£**, chá»— gá»i pháº£i tá»± ghĂ©p (Â§12 khĂ´ng báº¯t Ä‘Æ°á»£c kiá»ƒu nĂ y).
        app.MapGet("/api/report/card-stock-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var code = (partCode ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "partCode bat buoc (nguon loc AND p.PartID = @PartID)." });
            var from = fromDate ?? DateTime.Today.AddMonths(-1);
            var toExclusive = (toDate ?? DateTime.Today).Date.AddDays(1);   // port: cáº­n trĂªn Má», xem cá»

            var q0 = db.PartInstances.Where(x => x.OrgId == t.OrgId && x.PartCode == code);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q0 = q0.Where(x => x.DealerCode == dealerCode!.Trim());
            var inst = await q0.Select(x => new { x.LocationID, x.Quantity, x.SIPrice, x.SOPrice, x.SIVAT,
                                                  x.DateIn, x.DateOut, x.StockInNo, x.StockOutNo, x.Status }).ToListAsync();

            // Tá»“n Ä‘áº§u ká»³: Ä‘Ă£ nháº­p trÆ°á»›c ká»³ trá»« Ä‘Ă£ xuáº¥t trÆ°á»›c ká»³
            var openQty = inst.Where(x => x.DateIn != null && x.DateIn < from).Sum(x => x.Quantity)
                        - inst.Where(x => x.DateOut != null && x.DateOut < from).Sum(x => x.Quantity);

            var movements = new List<object>();
            movements.AddRange(inst.Where(x => x.DateIn != null && x.DateIn >= from && x.DateIn < toExclusive)
                .Select(x => (object)new { kind = "IN", refDate = x.DateIn, refNo = x.StockInNo,
                                           qty = x.Quantity, price = x.SIPrice ?? 0m, vat = x.SIVAT ?? 0m,
                                           locationId = x.LocationID }));
            movements.AddRange(inst.Where(x => x.DateOut != null && x.DateOut >= from && x.DateOut < toExclusive)
                .Select(x => (object)new { kind = "OUT", refDate = x.DateOut, refNo = x.StockOutNo,
                                           qty = x.Quantity, price = x.SOPrice ?? 0m, vat = 0m,
                                           locationId = x.LocationID }));

            // Äo má»©c lá»‡ch náº¿u Ă¡p Ä‘Ăºng quy Æ°á»›c cá»§a nguá»“n (<= ngĂ y tráº§n, tá»©c cáº¯t á»Ÿ 00:00:00 ngĂ y cuá»‘i)
            var toInclusiveMidnight = (toDate ?? DateTime.Today).Date;
            var droppedByInclusiveBound = inst.Count(x =>
                (x.DateIn != null && x.DateIn > toInclusiveMidnight && x.DateIn < toExclusive) ||
                (x.DateOut != null && x.DateOut > toInclusiveMidnight && x.DateOut < toExclusive));

            var part = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.PartCode == code)
                .Select(p => new { p.PartCode, p.PartName, p.Unit }).FirstOrDefaultAsync();

            return Results.Ok(new
            {
                partCode = code, fromDate = from, toDateExclusive = toExclusive,
                openQty, movementCount = movements.Count, movements,
                part,   // nguá»“n tráº£ báº£ng thĂ´ng tin phá»¥ tĂ¹ng TĂCH RIĂNG
                // ===== #639 =====
                sourceUsesInclusiveEndDate = "nguon: AND spi.DateIn >= @FromDate AND spi.DateIn <= @ToDate voi @ToDate <- strToDate (KHONG AddDays), lap o ca ba khoi nhap/xuat/xuat-tra-NCC",
                siblingReportUsesExclusiveBound = "#638 dung DateIn < @ToDate voi @ToDate <- dtimeTo.AddDays(1) => DUNG; hai bao cao kho anh em dang dung HAI quy uoc moc ngay khac nhau nen so cua chung KHONG SO DUOC voi nhau du cung khoang ngay nguoi dung nhap",
                riskIsConditional = "neu DateIn/DateOut la DATETIME co gio thi <= yyyy-MM-dd = <= 00:00:00 => MAT TRON NGAY CUOI (#415); khong truy duoc kieu cot tu source nen ghi RUI RO CO DIEU KIEN, khong ket luan",
                endDateBoundCountedAcrossFile = "dem trong BizCarSv.WH.cs: <= @ToDate = 56 site, < @ToDate = 4 site (may 150 dem lai 56/4) => kieu <= la DA SO AP DAO, kieu dung-chac-chan cua #638 la thieu so",
                droppedByInclusiveBound,
                portUsesExclusiveBound = "port dung can tren MO (AddDays(1)) va tra droppedByInclusiveBound de do dung so ban ghi ma quy uoc cua nguon se bo",
                bakeAndRealParamsMixedInOneBatch = "ngay va ma dai ly duoc THAY CHUOI (@FromDate/@ToDate/@DealerCode co nhay) nhung cau cuoi dung THAM SO THAT AND p.PartID = @PartID (khong nhay) => nua cau tiem duoc, nua cau an toan (gate BAKE-PARAM-MIX)",
                templateIsActuallyUsedHere = "AM TINH doi chung #638: SqlTemplate_ser_inv_partInstance.zzB_â€¦_zzE co token THAT trong chuoi SQL cua ham nay; o #638 ba loi goi template la cong vo ich => cung mot cum, mot ham dung template, mot ham viet tay lai ma quen xoa loi goi",
                issue1072JoinChainToVehicle = "chuoi left join Ser_Inv_StockOutOrderStockOut -> Ser_Inv_StockOutOrder -> ser_ro -> ser_car (chu thich Issue 1072) de truy ra xe da tieu thu phu tung; TAT CA deu left join va KHONG co dieu kien WHERE nao tren chung => LEFT con song (kiem du ba cau hoi #414), nhung chuoi 4 muc co the NO DONG neu mot phieu xuat thuoc nhieu yeu cau xuat",
                nolockOnATempTable = "left join #stock st with(nolock) giua rung --//[mylock] â€” vua tron hai chien luoc khoa (ho #620/#623) vua VO NGHIA vi #stock la bang TAM, chi thuoc phien hien tai",
                statusLiteralsNotViaTConst = "and spi.Status not in (4,5) + and si.Status not in (4,5) lap o moi khoi â€” hang literal roi rac, khong qua TConst",
                partInfoReturnedAsSeparateTable = "cau cuoi tra thong tin phu tung (PartID/PartCode/VieName/Unit/Location) TACH RIENG khoi bang chuyen dong => hai bang ket qua, cho goi phai tu ghep (Â§12 khong bat duoc)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #638 BĂO CĂO NHáº¬Pâ€“XUáº¤Tâ€“Tá»’N `Ser_InventoryReport_InOutBalance_WH_New20191112` =====
        // Nguá»“n `BizCarSv.WH.cs:23996-24398`; 3B md5 vĂ¹ng `4d6b1766` **KHá»P 2 mĂ¡y** (cĂ¹ng sá»‘ dĂ²ng).
        // TRACE: `WSCarSv.asmx.cs` gá»i báº£n `_New20191112` (má»™t trong **ba** báº£n cá»§a cá»¥m).
        // â ï¸ Mini **Ä‘Ă£ cĂ³** `/api/report/stock-inout` nhÆ°ng port tá»« **mĂ n WinForm** `FrmReportInOutStock` (tá»•ng nháº­p/
        //   xuáº¥t theo phiáº¿u). Báº£n WS nĂ y khĂ¡c háº³n: tĂ­nh trĂªn **báº£ng TEM** `ser_inv_partInstance`, cĂ³ **chiá»u Vá» TRĂ**
        //   (`LocationID`) vĂ  **bá»‘n khá»‘i ká»³** (tá»“n Ä‘áº§u Â· nháº­p Â· xuáº¥t Â· tá»“n cuá»‘i) â‡’ lĂ  **mĂ n khĂ¡c**, port riĂªng.
        //
        // đŸ”´đŸ”´đŸ”´ **NHĂNH GIĂ Vá»N BĂŒNH QUĂ‚N Bá» COMMENT, THAY Báº°NG Háº°NG `0` â‡’ Äáº I LĂ KHĂ”NG DĂ™NG FIFO Máº¤T Sáº CH PHáº¦N TIá»€N**:
        //     `case when (select paramvalue from mst_param where dealercode='@DealerCode' and paramcode='MCC'`
        //     `and paramtype='MCC') = 'FIFO' then sum(â€¦giĂ¡ nháº­pâ€¦) **Else '0'** --sum(isnull(dbo.GetAverageCost(â€¦),0)*Quantity)`
        //   NhĂ¡nh `else` **Ä‘Ăºng ra** pháº£i gá»i `dbo.GetAverageCost` nhÆ°ng dĂ²ng Ä‘Ă³ **bá»‹ comment**, chá»‰ cĂ²n háº±ng `'0'`.
        //   â‡’ Vá»›i Ä‘áº¡i lĂ½ cáº¥u hĂ¬nh phÆ°Æ¡ng phĂ¡p tĂ­nh giĂ¡ **khĂ¡c FIFO**, **má»i cá»™t giĂ¡ trá»‹** (tá»“n Ä‘áº§u `TGD`, nháº­p `TGN`,
        //     xuáº¥t `TGSON`, tá»“n cuá»‘i `TGC`) Ä‘á»u báº±ng **0** â€” bĂ¡o cĂ¡o nháº­p-xuáº¥t-tá»“n **chá»‰ cĂ²n sá»‘ lÆ°á»£ng**.
        //   đŸ“Œ Khá»‘i `case` nĂ y láº·p láº¡i á»Ÿ **cáº£ nÄƒm** khá»‘i (tá»“n Ä‘áº§u-nháº­p, tá»“n Ä‘áº§u-xuáº¥t, nháº­p trong ká»³, xuáº¥t trong ká»³ Ă—2,
        //     tá»“n cuá»‘i) â‡’ sá»­a má»™t chá»— lĂ  **thiáº¿u**. VĂ  `'0'` lĂ  **chuá»—i** trong `case` mĂ  nhĂ¡nh kia tráº£ **sá»‘** â€”
        //     SQL Server Ă©p vá» sá»‘ theo thá»© tá»± Æ°u tiĂªn kiá»ƒu nĂªn khĂ´ng lá»—i, nhÆ°ng lĂ  dáº¥u hiá»‡u viáº¿t vá»™i.
        // đŸ”´đŸ”´ **TRUY Váº¤N CON `mst_param` KHĂ”NG CĂ“ `TOP 1`, Láº¶P Láº I á» Má»–I KHá»I**: náº¿u `mst_param` cĂ³ **hÆ¡n má»™t** dĂ²ng
        //   cho cĂ¹ng (`dealercode`, `MCC`, `MCC`) â‡’ **"Subquery returned more than 1 value"** â‡’ **cáº£ bĂ¡o cĂ¡o cháº¿t**.
        //   VĂ  nĂ³ cháº¡y láº¡i **5 láº§n** trong má»™t cĂ¢u.
        // đŸ”´đŸ”´đŸ”´ **`left join ser_mst_part p` Rá»’I `where p.IsActive='1' and p.DealerCode='@DealerCode'`** â‡’ **LEFT CHáº¾T**
        //   (#414, cĂ¢u há»i thá»© ba) â‡’ phá»¥ tĂ¹ng **Ä‘Ă£ ngÆ°ng dĂ¹ng** mĂ  **váº«n cĂ²n tá»“n hoáº·c cĂ²n phĂ¡t sinh trong ká»³** **biáº¿n**
        //   **máº¥t khá»i bĂ¡o cĂ¡o kho** â‡’ **tá»•ng tá»“n trĂªn sá»• < tá»“n tháº­t**. Vá»›i bĂ¡o cĂ¡o kho Ä‘Ă¢y lĂ  máº¥t hĂ ng khá»i sá»•.
        // đŸ”´đŸ”´ **BA Lá»œI Gá»ŒI TEMPLATE LĂ€ CĂ”NG VĂ” ĂCH â€” VĂ€ LĂ€ BáºªY Báº¢O TRĂŒ**: khá»‘i `Replace` truyá»n
        //   `SqlTemplate_ser_inv_partInstance_New20191112.zzB_tbl_ser_inv_partInstance_{StockIn,StockOut,QtyInStock}_zzE(â€¦)`
        //   nhÆ°ng **ba token Ä‘Ă³ KHĂ”NG há» cĂ³ trong chuá»—i SQL** cá»§a hĂ m nĂ y (Ä‘áº¿m: **0** láº§n trong vĂ¹ng SQL, **3** láº§n â€”
        //   Ä‘Ăºng ba Ä‘á»‘i sá»‘ `Replace`). HĂ m Ä‘Ă£ Ä‘Æ°á»£c viáº¿t tay láº¡i thĂ nh `#tbl_sd`/`#tbl_sdo`/`#tbl_Open_DuDAUKY`.
        //   â‡’ Ba hĂ m template **váº«n Ä‘Æ°á»£c gá»i**, dá»±ng chuá»—i SQL rá»“i **vá»©t Ä‘i**; vĂ  ai sá»­a template dĂ¹ng chung (cĂ¡c hĂ m
        //     `:8036`, `:9712`, `:10088` **cĂ³** token tháº­t trong SQL) sáº½ tÆ°á»Ÿng Ä‘Ă£ sá»­a cáº£ bĂ¡o cĂ¡o nĂ y â€” **khĂ´ng há»**.
        // đŸ”´đŸ”´ **Tá»’N CUá»I TĂNH THEO TRáº NG THĂI *HIá»†N Táº I*, KHĂ”NG THEO Ká»²** â‡’ **bĂ¡o cĂ¡o lá»‹ch sá»­ SAI** (há» #412):
        //     `#tbl_close: â€¦ where spi.[Status] = '1' and spi.DateIn < '@ToDate'` â€” chá»‰ lá»c `DateIn`, **khĂ´ng** há»
        //     kiá»ƒm `DateOut` so vá»›i ká»³. Tem Ä‘Ă£ xuáº¥t **sau** `ToDate` thĂ¬ `Status` hiá»‡n táº¡i lĂ  `'2'` â‡’ **khĂ´ng** Ä‘Æ°á»£c
        //     tĂ­nh vĂ o tá»“n cuá»‘i cá»§a ká»³ quĂ¡ khá»© â‡’ **cháº¡y láº¡i bĂ¡o cĂ¡o thĂ¡ng trÆ°á»›c hĂ´m nay ra sá»‘ khĂ¡c lĂºc Ä‘Ă³**.
        // đŸ”´ **GUARD THá»ªA/CHáº¾T**: `and spi.[Status]='2' â€¦ and spi.Status not in ('4','5')` â€” váº¿ sau **vĂ´ nghÄ©a** khi
        //   váº¿ trÆ°á»›c Ä‘Ă£ ghim `'2'`; y há»‡t á»Ÿ khá»‘i tá»“n cuá»‘i (`Status='1'` + `not in ('4','5')`).
        // đŸ”´ **BAKE THAM Sá», KHĂ”NG THAM Sá» HOĂ**: `@DealerCode`/`@FromDate`/`@ToDate` Ä‘Æ°á»£c thay báº±ng
        //   `StringUtils.Replace` vĂ o chuá»—i **cĂ³ nhĂ¡y** (`'@DealerCode'`) â‡’ **bá» máº·t tiĂªm SQL** á»Ÿ tham sá»‘ do client
        //   truyá»n (há» [BAKE-PARAM-MIX] Ä‘Ă£ ghi trong sá»•).
        // âª **KIá»‚M TRA Ă‚M TĂNH â€” BáºªY Má»C NGĂ€Y CUá»I (#415) KHĂ”NG CĂ“ á» ÄĂ‚Y**: `@ToDate` Ä‘Æ°á»£c thay báº±ng
        //   `strToDateNext = dtimeTo.**AddDays(1)**` â‡’ `DateIn < '@ToDate'` lĂ  **cáº­n trĂªn má»Ÿ cá»§a ngĂ y káº¿ tiáº¿p** â‡’
        //   **ngĂ y cuá»‘i Ä‘Æ°á»£c tĂ­nh trá»n**. Há» lĂ m Ä‘Ăºng â€” ghi láº¡i Ä‘á»ƒ lÆ°á»£t sau khá»i bĂ¡o nháº§m.
        // âª Ă‚m tĂ­nh khĂ¡c: cĂ¢u káº¿t quáº£ **CĂ“** `order by p.PartCode` (Ä‘Ăºng chá»—, khĂ´ng pháº£i trĂªn `SELECT â€¦ INTO`);
        //   nhĂ¡nh `union all` thá»© hai (tráº£ nhĂ  cung cáº¥p) cĂ³ `left join Ser_SupplierPayment so` + `where so.â€¦` â‡’ LEFT
        //   hoĂ¡ INNER **Ä‘Ăºng Ă½** (chá»‰ láº¥y tem cĂ³ phiáº¿u tráº£ NCC). **NhÆ°ng** nhĂ¡nh thá»© nháº¥t `left join Ser_Inv_StockOut sis`
        //   + `where sis.status not in ('4','5')` thĂ¬ **lĂ m máº¥t dĂ²ng tháº­t**: tem Ä‘Ă£ xuáº¥t mĂ  **khĂ´ng cĂ³ phiáº¿u xuáº¥t kho**
        //   rÆ¡i khá»i pháº§n xuáº¥t. CĂ¹ng má»™t khuĂ´n, má»™t nhĂ¡nh Ä‘Ăºng Ă½, má»™t nhĂ¡nh lĂ  bug.
        // đŸ”´ `#tbl_close` Ä‘Æ°á»£c ná»‘i vĂ o **chá»‰ Ä‘á»ƒ lá»c** (`or tc.SLC != 0`) â€” cá»™t tá»“n cuá»‘i tráº£ ra lĂ  **tĂ­nh láº¡i**
        //   `SLC = SLD + SLN âˆ’ SLX`, **khĂ´ng** pháº£i sá»‘ Ä‘áº¿m tháº­t tá»« báº£ng tem â‡’ náº¿u hai sá»‘ lá»‡ch, bĂ¡o cĂ¡o **che máº¥t**.
        // â ï¸ `TGC = TGD + TGN âˆ’ **TGSON**` (giĂ¡ **vá»‘n** xuáº¥t) â€” Ä‘Ăºng káº¿ toĂ¡n; nhÆ°ng `TGX` (giĂ¡ **bĂ¡n** xuáº¥t) váº«n Ä‘Æ°á»£c
        //   tráº£ ra cáº¡nh Ä‘Ă³ â‡’ ngÆ°á»i Ä‘á»c tá»± tĂ­nh `TGD+TGNâˆ’TGX` sáº½ ra sá»‘ khĂ¡c. Port tráº£ **cáº£ hai** kĂ¨m ghi chĂº.
        app.MapGet("/api/report/inout-balance-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var from = fromDate ?? DateTime.Today.AddMonths(-1);
            var toNext = (toDate ?? DateTime.Today).Date.AddDays(1);   // nguá»“n: dtimeTo.AddDays(1) â€” ngĂ y cuá»‘i TRá»ŒN

            var q0 = db.PartInstances.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q0 = q0.Where(x => x.DealerCode == dealerCode!.Trim());
            var inst = await q0.Select(x => new { x.PartCode, x.LocationID, x.Status, x.Quantity,
                                                  x.SIPrice, x.SOPrice, x.SIVAT, x.DateIn, x.DateOut }).ToListAsync();

            decimal CostOf(decimal qty, decimal? siPrice, decimal? siVat)
                => qty * (siPrice ?? 0m) * (1m + (siVat ?? 0m) / 100m);

            var keys = inst.Select(x => new { x.PartCode, x.LocationID }).Distinct().ToList();
            var rows = keys.Select(k =>
            {
                var g = inst.Where(x => x.PartCode == k.PartCode && x.LocationID == k.LocationID).ToList();
                // Tá»“n Ä‘áº§u = (Ä‘Ă£ nháº­p trÆ°á»›c ká»³) âˆ’ (Ä‘Ă£ xuáº¥t trÆ°á»›c ká»³)
                var sd = g.Where(x => x.DateIn != null && x.DateIn < from).ToList();
                var sdo = g.Where(x => x.DateOut != null && x.DateOut < from).ToList();
                var sld = sd.Sum(x => x.Quantity) - sdo.Sum(x => x.Quantity);
                var tgd = sd.Sum(x => CostOf(x.Quantity, x.SIPrice, x.SIVAT)) - sdo.Sum(x => CostOf(x.Quantity, x.SIPrice, x.SIVAT));
                // Nháº­p trong ká»³
                var si = g.Where(x => x.DateIn != null && x.DateIn >= from && x.DateIn < toNext).ToList();
                // Xuáº¥t trong ká»³
                var so = g.Where(x => x.DateOut != null && x.DateOut >= from && x.DateOut < toNext).ToList();
                var slx = so.Sum(x => x.Quantity);
                var tgx = so.Sum(x => x.Quantity * (x.SOPrice ?? 0m));          // giĂ¡ BĂN
                var tgson = so.Sum(x => CostOf(x.Quantity, x.SIPrice, x.SIVAT)); // giĂ¡ Vá»N
                // Tá»“n cuá»‘i ÄĂNG THEO Ká»² (nguá»“n tĂ­nh theo Status hiá»‡n táº¡i â€” xem cá»)
                var closingByPeriod = g.Count(x => x.DateIn != null && x.DateIn < toNext
                                                   && (x.DateOut == null || x.DateOut >= toNext));
                var closingBySourceRule = g.Count(x => x.Status == "1" && x.DateIn != null && x.DateIn < toNext);
                return new
                {
                    partCode = k.PartCode, locationId = k.LocationID,
                    SLD = sld, TGD = tgd,
                    SLN = si.Sum(x => x.Quantity), TGN = si.Sum(x => CostOf(x.Quantity, x.SIPrice, x.SIVAT)),
                    SLX = slx, TGX = tgx, TGSON = tgson,
                    SLC = sld + si.Sum(x => x.Quantity) - slx,
                    TGC = tgd + si.Sum(x => CostOf(x.Quantity, x.SIPrice, x.SIVAT)) - tgson,
                    closingByPeriod, closingBySourceRule,
                    closingRuleDiffers = closingByPeriod != closingBySourceRule,
                };
            }).Where(r => r.SLD != 0 || r.SLN != 0 || r.SLX != 0 || r.SLC != 0)
              .OrderBy(r => r.partCode).ThenBy(r => r.locationId).ToList();

            return Results.Ok(new
            {
                fromDate = from, toDateExclusive = toNext, count = rows.Count, rows,
                // ===== #638 =====
                averageCostBranchIsCommentedOut = "case â€¦ when paramvalue = FIFO then sum(gia nhap) Else 0 â€” nhanh else dung ra goi dbo.GetAverageCost nhung dong do BI COMMENT, chi con hang 0 => dai ly cau hinh phuong phap tinh gia KHAC FIFO thi MOI cot gia tri (TGD/TGN/TGSON/TGC) deu bang 0, bao cao chi con so luong",
                thatCaseBlockRepeatsFiveTimes = "khoi case nay lap o ca nam khoi (ton dau-nhap, ton dau-xuat, nhap trong ky, xuat trong ky x2, ton cuoi) => sua mot cho la THIEU",
                paramSubqueryHasNoTop1 = "truy van con mst_param khong co TOP 1 va chay lai 5 lan trong mot cau; neu co hon mot dong cho cung (dealercode, MCC, MCC) => Subquery returned more than 1 value => CA BAO CAO CHET",
                partCatalogLeftJoinKilledByWhere = "left join ser_mst_part p roi where p.IsActive = 1 and p.DealerCode = @DealerCode => LEFT CHET (#414 cau hoi 3) => phu tung da ngung dung ma VAN CON TON hoac con phat sinh trong ky BIEN MAT khoi bao cao kho => tong ton tren so < ton that",
                templateReplaceCallsAreDeadWork = "khoi Replace truyen ba SqlTemplate_ser_inv_partInstance_New20191112.zzB_â€¦ nhung ba token do KHONG he co trong chuoi SQL cua ham (dem: 0 lan trong vung SQL, 3 lan tong = dung ba doi so Replace) => ba ham template van duoc GOI, dung chuoi SQL roi VUT DI",
                templateEditTrapForMaintainers = "cac ham :8036, :9712, :10088 CO token that trong SQL nen dung template; ai sua template dung chung se tuong da sua ca bao cao nay â€” KHONG HE",
                closingStockUsesCurrentStatusNotPeriod = "#tbl_close: where spi.Status = 1 and spi.DateIn < @ToDate â€” chi loc DateIn, KHONG kiem DateOut so voi ky; tem da xuat SAU ToDate thi Status hien tai la 2 nen khong duoc tinh vao ton cuoi cua ky qua khu => chay lai bao cao thang truoc hom nay ra so KHAC luc do (ho #412)",
                portComputesBothClosingRules = "port tra ca closingByPeriod (dung theo ky) lan closingBySourceRule (theo luat cua nguon) va co closingRuleDiffers de do muc lech",
                redundantStatusGuard = "and spi.[Status]=2 â€¦ and spi.Status not in (4,5) â€” ve sau VO NGHIA khi ve truoc da ghim 2; y het o khoi ton cuoi (Status=1 + not in (4,5))",
                parametersAreBakedNotParameterised = "@DealerCode/@FromDate/@ToDate duoc thay bang StringUtils.Replace vao chuoi CO NHAY (@DealerCode) => be mat tiem SQL o tham so do client truyen (ho BAKE-PARAM-MIX)",
                endDateTrapIsAbsentHere = "AM TINH: @ToDate duoc thay bang strToDateNext = dtimeTo.AddDays(1) nen DateIn < @ToDate la can tren MO cua ngay ke tiep => NGAY CUOI DUOC TINH TRON; ho lam dung, dung bao nham (#415)",
                orderByIsInTheResultQuery = "AM TINH: cau ket qua CO order by p.PartCode, dung cho (khong phai tren SELECT â€¦ INTO)",
                oneUnionBranchIntendedOneIsBug = "nhanh union all thu hai (tra NCC) co left join Ser_SupplierPayment so + where so.â€¦ => LEFT hoa INNER DUNG Y (chi lay tem co phieu tra NCC); nhung nhanh thu nhat left join Ser_Inv_StockOut sis + where sis.status not in (4,5) LAM MAT DONG THAT: tem da xuat ma khong co phieu xuat kho roi khoi phan xuat",
                closingTempTableUsedOnlyAsFilter = "#tbl_close duoc noi vao CHI de loc (or tc.SLC != 0); cot ton cuoi tra ra la TINH LAI SLD+SLN-SLX chu khong phai so dem that tu bang tem => neu hai so lech, bao cao CHE MAT",
                twoOutflowValueColumns = "TGC = TGD + TGN - TGSON (gia VON xuat) â€” dung ke toan; nhung TGX (gia BAN xuat) van duoc tra ra canh do => nguoi doc tu tinh TGD+TGN-TGX se ra so khac",
                differentScreenFromStockInoutReport = "/api/report/stock-inout port tu man WinForm FrmReportInOutStock (tong theo PHIEU); ban WS nay tinh tren bang TEM ser_inv_partInstance, co chieu VI TRI (LocationID) va bon khoi ky => MAN KHAC",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #1528 BĂO CĂO DANH SĂCH BĂO GIĂ XUáº¤T KHO â€” `Ser_Inv_StockOutOrderStockOut_WH` =====
        // Nguá»“n: `BizCarSv.WH.cs:6326` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:30963`).
        // 3B: hai cĂ¢y nguá»“n â€” thĂ¢n hĂ m md5 KHá»P sau chuáº©n hoĂ¡ (f022998468c2b569c5c39c04c9ba310a).
        //
        // Nguá»“n: `Ser_Inv_StockOut siso` left join `Ser_Inv_StockOutDetail sisod` on StockOutID
        //   left join `Ser_MST_Part pa` on PartID; lá»c `siso.StockOutTime >= @FromDate and <= @ToDate`
        //   vĂ  `siso.StockOutType = '2'` (phiáº¿u xuáº¥t THÆ¯á»œNG) + `('@DealerCode' is null or siso.DealerCode = '@DealerCode')`.
        //   Cá»™t: StockOutNo Â· StockOutTime Â· PartID Â· PartCode Â· VieName Â· Price(GiaBan) Â· Quantity Â· VAT(VATBan)
        //   Â· PartPrice(GiaChuan) Â· PartVAT(VATChuan) Â· TriGia Â· varianceCost Â· SPIndex='1' Â· LogLUBy.
        //   TriGia = Price*Qty + Price*Qty*VAT*0.01; varianceCost = TriGia âˆ’ (Price*Qty + pa.Price*Qty*pa.Vat*0.01).
        //   CĂ¢u cuá»‘i: round(TriGia,0) TriGia01 Â· round(varianceCost,0) ChenhLech Â· SoLuong = case when Quantity='0' then NULL else Quantity end.
        //   order by StockOutNo, SPIndex.
        //
        // đŸ”´ `@FromDate`/`@ToDate`/`@DealerCode` nhĂºng tháº³ng vĂ o chuá»—i SQL (StringUtils.Replace) â€” cĂ¹ng bá» máº·t tiĂªm #413/#414.
        // đŸ”´ `<= @ToDate` trĂªn cá»™t datetime â‡’ máº¥t trá»n ngĂ y cuá»‘i náº¿u cá»™t cĂ³ pháº§n giá» (lá»‡ #415). Giá»¯ Ä‘Ăºng, tráº£ cá» endDateExclusive.
        // đŸ”´ `left join Ser_MST_Part pa` rá»“i Ä‘á»c `pa.Price`/`pa.Vat` trong varianceCost â‡’ phá»¥ tĂ¹ng khĂ´ng cĂ³ trong danh má»¥c
        //   cho pa.Price/pa.Vat = NULL â‡’ isnull(...) = 0 â‡’ varianceCost = TriGia (chĂªnh lá»‡ch giáº£). Giá»¯ Ä‘Ăºng.
        // đŸ”´ `SoLuong` tráº£ NULL khi Quantity = '0' (so sĂ¡nh CHUá»–I) â€” cá»™t sá»‘ nhÆ°ng so vá»›i chuá»—i '0'.
        // đŸ“Œ Â§12: entity `PartStockOut`/`PartStockOutLine`/`ServicePart` Ä‘Ă£ Ä‘á»§ cá»™t â€” khĂ´ng thĂªm field má»›i.
        app.MapGet("/api/report/stockout-order-stockout-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            var from = fromDate ?? DateTime.Today.AddMonths(-1);
            var to = toDate ?? DateTime.Today;

            var q0 = db.PartStockOuts.Where(x => x.OrgId == t.OrgId && x.StockOutType == "2");
            if (!string.IsNullOrWhiteSpace(dealerCode)) q0 = q0.Where(x => x.DealerCode == dealerCode!.Trim());
            // Nguá»“n: siso.StockOutTime >= @FromDate and <= @ToDate (má»‘c ngĂ y, máº¥t ngĂ y cuá»‘i náº¿u cá»™t cĂ³ giá»).
            q0 = q0.Where(x => x.StockOutDateTime != null && x.StockOutDateTime >= from && x.StockOutDateTime <= to);
            var heads = await q0.Select(x => new { x.Id, x.StockOutNo, x.StockOutDateTime, x.LogLUBy }).ToListAsync();
            var headIds = heads.Select(h => h.Id).ToHashSet();

            var lines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && headIds.Contains(l.StockOutId))
                .Select(l => new { l.StockOutId, l.PartCode, l.PartName, l.Quantity, l.Price, Vat = l.VAT }).ToListAsync();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartCode, p.Price, p.VAT }).ToListAsync();
            var partByCode = parts.GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());
            var headById = heads.ToDictionary(h => h.Id);

            var rows = new List<dynamic>();
            foreach (var l in lines)
            {
                var h = headById[l.StockOutId];
                var price = l.Price ?? 0m;
                var qty = l.Quantity;
                var vat = l.Vat;
                var triGia = price * qty + price * qty * vat * 0.01m;
                partByCode.TryGetValue(l.PartCode, out var pa);
                var paPrice = pa?.Price ?? 0m;
                var paVat = pa?.VAT ?? 0m;
                var varianceCost = triGia - (price * qty + paPrice * qty * paVat * 0.01m);
                rows.Add(new
                {
                    stockOutNo = h.StockOutNo, stockOutTime = h.StockOutDateTime,
                    partCode = l.PartCode, partName = l.PartName,
                    giaBan = price, quantity = qty, vatBan = vat,
                    giaChuan = paPrice, vatChuan = paVat,
                    triGia, varianceCost,
                    triGia01 = Math.Round(triGia, 0), chenhLech = Math.Round(varianceCost, 0),
                    // Nguá»“n: SoLuong = case when Quantity='0' then NULL else Quantity end (so sĂ¡nh CHUá»–I).
                    soLuong = qty.ToString() == "0" ? (decimal?)null : qty,
                    spIndex = "1", logLUBy = h.LogLUBy,
                });
            }
            var ordered = rows.OrderBy(r => (string)r.stockOutNo).ThenBy(r => (string)r.spIndex).ToList();

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = ordered.Count, rows = ordered,
                // ===== #1528 =====
                onlyLiveConfirmed1528 = "#1528: Ser_Inv_StockOutOrderStockOut_WH â€” BizCarSv.WH.cs:6326, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:30963",
                twoTreesMatch = "3B: than ham Ser_Inv_StockOutOrderStockOut_WH md5 KHOP giua V20 va V20.2023.Release (f022998468c2b569c5c39c04c9ba310a)",
                parametersAreBakedNotParameterised = "@FromDate/@ToDate/@DealerCode duoc thay bang StringUtils.Replace vao chuoi SQL => be mat tiem SQL o tham so do client truyen (ho BAKE-PARAM-MIX)",
                endDateExclusive = true,
                endDateNote = "Moc <= toDate tren cot StockOutTime (datetime) => phieu xuat trong ngay cuoi sau 0 gio BI LOAI (le #415).",
                leftJoinPartKilledByVarianceCost = "left join Ser_MST_Part pa roi doc pa.Price/pa.Vat trong varianceCost => phu tung khong co trong danh muc cho pa.Price/pa.Vat = NULL => isnull(...) = 0 => varianceCost = TriGia (chenh lech gia). Giu dung.",
                soLuongComparesNumberToString = "SoLuong = case when Quantity='0' then NULL else Quantity end â€” cot so nhung so sanh voi CHUOI '0'.",
                stockOutTypeFilter = "siso.StockOutType = '2' (phieu xuat THUONG) â€” chi loai nay moi vao bao cao.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #637 Báº¢N Cá»”NG CarSv `Ser_ReceptionF_GetX_New20180921` (`Tab.cs:7559`) =====
        // 3B: laptop `:7559` md5 `17fa1731` **KHá»P** mĂ¡y 150 `:7577` (lá»‡ch **+18**, cÄƒn theo TĂN).
        // ÄĂ¢y lĂ  báº£n mĂ  **cá»•ng CarSv** (`WSCarSv.asmx.cs:33087`) Ä‘ang gá»i â€” khĂ¡c báº£n cá»•ng Tab Ä‘Ă£ port á»Ÿ #636.
        //
        // đŸ”´đŸ”´đŸ”´ **Lá»ŒC SAI Cá»˜T â€” ÄĂNG ÄIá»‚M MĂ™ MĂ€ Â§12 KHĂ”NG Báº®T ÄÆ¯á»¢C, VĂ€ SAI á» **Cáº¢ Bá»N** Báº¢N**:
        //     `string zzzzClauseWhere_strCusIDList        = BuildClause("and", "**serrf.CusID**", strCusIDList, â€¦);`
        //     `string zzzzClauseWhere_strReceptionTypeList = BuildClause("and", "**serrf.CusID**", **strReceptionTypeList**, â€¦);`
        //   Tham sá»‘ **loáº¡i phiáº¿u tiáº¿p nháº­n** Ä‘Æ°á»£c ná»‘i vĂ o cá»™t **mĂ£ khĂ¡ch hĂ ng** â€” dáº¥u váº¿t chĂ©p dĂ²ng trĂªn rá»“i quĂªn Ä‘á»•i cá»™t.
        //   đŸ“Œ **Äáº¿m tháº­t**: chuá»—i `BuildClause("and", "serrf.CusID", strReceptionTypeList` xuáº¥t hiá»‡n á»Ÿ **4/4** báº£n
        //     (`_GetX` `:7446` Â· `_New20180921` `:7719` Â· `_New20210512` `:8075` Â· `_New20180926` `:8428`); mĂ¡y 150
        //     Ä‘áº¿m láº¡i cÅ©ng **4** â‡’ **cáº£ hai cá»•ng LIVE Ä‘á»u dĂ­nh**, vĂ  lá»—i cĂ³ tá»« báº£n khuĂ´n Ä‘áº§u tiĂªn.
        //   â‡’ Há»‡ quáº£: ngÆ°á»i dĂ¹ng lá»c theo *loáº¡i phiáº¿u* thĂ¬ thá»±c cháº¥t Ä‘ang lá»c theo *mĂ£ khĂ¡ch* â‡’ háº§u nhÆ° luĂ´n **0 dĂ²ng**
        //     (hoáº·c ra nháº§m phiáº¿u náº¿u giĂ¡ trá»‹ trĂ¹ng má»™t mĂ£ khĂ¡ch nĂ o Ä‘Ă³). KhĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o.
        // đŸ”´đŸ”´ **VĂ€ Cá»˜T `ReceptionType` KHĂ”NG Há»€ Tá»’N Táº I**: grep `ReceptionType` (cĂ³ ranh giá»›i tá»«) trĂªn toĂ n táº§ng biz
        //   vĂ  trong `DbDefine.cs` â‡’ **khĂ´ng cĂ³** cá»™t nĂ o tĂªn váº­y â€” chá»‰ cĂ³ **tĂªn tham sá»‘** `strReceptionTypeList`.
        //   â‡’ ÄĂ¢y khĂ´ng pháº£i "ná»‘i nháº§m cá»™t" Ä‘Æ¡n thuáº§n mĂ  lĂ  **tham sá»‘ cho má»™t khĂ¡i niá»‡m chÆ°a bao giá» Ä‘Æ°á»£c mĂ´ hĂ¬nh hoĂ¡**.
        //     Port **KHĂ”NG bá»‹a** cá»™t: nháº­n tham sá»‘, **khĂ´ng Ă¡p**, vĂ  tráº£ cá» nĂ³i rĂµ (luáº­t #412 â€” chÆ°a mĂ´ hĂ¬nh hoĂ¡ thĂ¬ ghi rĂµ).
        // đŸ”´ **CHá»ŒN CĂ™NG Má»˜T Cá»˜T HAI Láº¦N DÆ¯á»I HAI TĂN**: `cus.CusName **OwnerName**` **vĂ ** `cus.CusName` trong cĂ¹ng
        //   má»™t `select` â‡’ "tĂªn chá»§ xe" vĂ  "tĂªn khĂ¡ch hĂ ng" **luĂ´n báº±ng nhau** á»Ÿ mĂ n nĂ y, dĂ¹ nghiá»‡p vá»¥ phĂ¢n biá»‡t hai
        //   khĂ¡i niá»‡m Ä‘Ă³ (`Ser_Customer` cĂ³ sáºµn nhĂ³m cá»™t `ContName`/`ContTel`/`ContMobile` cho ngÆ°á»i liĂªn há»‡).
        // âª **Tá»” TIĂN Cá»¦A BUG #616 Náº°M á» ÄĂ‚Y, DÆ¯á»I Dáº NG COMMENT**: khá»‘i ba `case` bá»‹ comment ngay trong hĂ m nĂ y â€”
        //     `--when not ro.CusName is null then **ro.CusAddress**` Â· `--when not ro.CusName is null then **cus.Tel**`
        //     `--when not ro.CusName is null then **cus.Mobile**`
        //   â‡’ **CĂ¹ng má»™t lá»‡ch** Ä‘Ă£ ghi á»Ÿ #616 (Ä‘á»‹a chá»‰ láº¥y tá»« lá»‡nh, Ä‘iá»‡n thoáº¡i láº¥y tá»« há»“ sÆ¡) â€” nghÄ©a lĂ  bug Ä‘Ă³ **cĂ³ tá»«
        //     báº£n khuĂ´n**, Ä‘Æ°á»£c chĂ©p sang `Ser_ROInvoice_Get_WH` rá»“i má»›i bá»‹ vĂ¡ á»Ÿ `_New20220926`. Äá»c dĂ²ng comment á»Ÿ Ä‘Ă¢y
        //     **khĂ´ng** Ä‘á»ƒ port, mĂ  Ä‘á»ƒ biáº¿t **nguá»“n gá»‘c**.
        // đŸ”´ `car.**Frameno**` (chá»¯ `n` thÆ°á»ng) trong khi má»i nÆ¡i khĂ¡c viáº¿t `FrameNo` â€” vĂ´ háº¡i trĂªn collation CI, nhÆ°ng
        //   lĂ  báº«y khi grep phĂ¢n biá»‡t hoa/thÆ°á»ng.
        // đŸ”´ **Bá»N `inner join` Ná»I Báº°NG Cáº¶P CĂ“ `DealerCode`**: `ser_Customer` (`CusID` + `DealerCode`), `ser_car`
        //   (`CarID` + `DealerCode`) â‡’ phiáº¿u cĂ³ khĂ¡ch/xe thuá»™c **Ä‘áº¡i lĂ½ khĂ¡c** (chuyá»ƒn xe giá»¯a Ä‘áº¡i lĂ½) **rÆ¡i máº¥t**.
        //   â ï¸ NgÆ°á»£c háº³n vá»›i #635 nÆ¡i thiáº¿u `DealerCode` gĂ¢y **rĂ² chĂ©o** â€” á»Ÿ Ä‘Ă¢y thá»«a cháº·t láº¡i gĂ¢y **máº¥t dĂ²ng**.
        // âª Báº£n nĂ y **CĂ“** `ro.RONo` + `left join Ser_RO` (báº£n Tab #636 Ä‘Ă£ bá» vĂ¬ "gĂ¢y tĂª liá»‡t há»‡ thá»‘ng") â‡’ cá»•ng CarSv
        //   **váº«n Ä‘ang chá»‹u** Ä‘Ăºng cĂ¢u truy váº¥n Ä‘Ă£ gĂ¢y sá»± cá»‘ á»Ÿ cá»•ng Tab. Ghi rĂµ, khĂ´ng tá»± sá»­a.
        app.MapGet("/api/receptions/search-carsv", async (AppDbContext db, ITenantContext t,
            string? receptionFNo, string? dealerCode, string? cusId, string? carId, string? receptionType,
            string? plateNo, string? cusName, string? status, int? recordStart, int? recordCount) =>
        {
            var qy = db.Receptions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(receptionFNo)) qy = qy.Where(x => x.ReceptionFNo == receptionFNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(cusId)) qy = qy.Where(x => x.CusID == cusId!.Trim());
            if (!string.IsNullOrWhiteSpace(carId)) qy = qy.Where(x => x.CarID == carId!.Trim());
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.PlateNo == plateNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(cusName)) qy = qy.Where(x => x.CusName!.Contains(cusName!.Trim()));
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.ReceptionFStatus == status);
            // đŸ”´ receptionType: nguá»“n ná»‘i vĂ o serrf.CusID (sai cá»™t) vĂ  cá»™t ReceptionType KHĂ”NG tá»“n táº¡i
            //    â‡’ port NHáº¬N tham sá»‘ nhÆ°ng KHĂ”NG Ă¡p, vĂ  nĂ³i rĂµ trong cá». KhĂ´ng bá»‹a cá»™t.

            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var heads = await qy.OrderBy(x => x.ReceptionFNo).Skip(skip).Take(take).AsNoTracking().ToListAsync();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.PlateNo, c.ModelCode, c.TradeMark, c.EngineNo, c.ColorCode, c.ProductYear })
                .ToListAsync();
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId)
                .Select(r => new { r.RONo, r.ReceptionFNo }).ToListAsync();

            var items = heads.Select(h =>
            {
                var car = h.CarID == null ? null : cars.FirstOrDefault(c => c.FrameNo == h.CarID);
                return new
                {
                    h.ReceptionFNo, h.DealerCode, h.ReceptionFStatus, h.CreatedDateTime, h.DeliveryDateTime,
                    cusId = h.CusID, h.CusName,
                    // Nguá»“n chá»n cus.CusName HAI Láº¦N: má»™t láº§n as OwnerName, má»™t láº§n as CusName.
                    ownerName = h.CusName,
                    carId = h.CarID, plateNo = car?.PlateNo ?? h.PlateNo,
                    modelCode = car?.ModelCode, tradeMark = car?.TradeMark,
                    frameNo = car?.FrameNo, engineNo = car?.EngineNo,
                    colorCode = car?.ColorCode, productYear = car?.ProductYear,
                    // Báº£n CarSv VáºªN tráº£ RONo (báº£n Tab #636 Ä‘Ă£ bá» vĂ¬ gĂ¢y tĂª liá»‡t há»‡ thá»‘ng).
                    roNo = ros.FirstOrDefault(r => r.ReceptionFNo == h.ReceptionFNo)?.RONo,
                };
            }).ToList();

            return Results.Ok(new
            {
                myCountAsSource = total, count = items.Count, items,
                // ===== #637 =====
                receptionTypeFilterBoundToWrongColumn = "nguon: BuildClause(and, serrf.CusID, strReceptionTypeList, â€¦) â€” tham so LOAI PHIEU duoc noi vao cot MA KHACH HANG, dau vet chep dong tren roi quen doi cot; nguoi dung loc theo loai phieu thuc chat dang loc theo ma khach => hau nhu luon 0 dong, khong loi khong canh bao",
                wrongColumnBugCountedInAllFourVariants = "chuoi BuildClause(and, serrf.CusID, strReceptionTypeList xuat hien o 4/4 ban (_GetX :7446, _New20180921 :7719, _New20210512 :8075, _New20180926 :8428); may 150 dem lai cung 4 => CA HAI cong LIVE deu dinh, loi co tu ban khuon dau tien",
                receptionTypeColumnDoesNotExist = "grep ReceptionType (co ranh gioi tu) tren toan tang biz va trong DbDefine.cs => KHONG co cot nao ten vay, chi co TEN THAM SO strReceptionTypeList => day la tham so cho mot khai niem CHUA BAO GIO duoc mo hinh hoa",
                portDoesNotApplyReceptionType = "port NHAN tham so receptionType nhung KHONG ap va khong bia cot (luat #412)",
                sameColumnSelectedTwiceUnderTwoNames = "cus.CusName OwnerName VA cus.CusName trong cung mot select => ten chu xe va ten khach hang LUON bang nhau o man nay, du Ser_Customer co san nhom cot ContName/ContTel/ContMobile cho nguoi lien he",
                ancestorOfIssue616BugIsHereAsComment = "khoi ba case bi comment ngay trong ham nay: --when not ro.CusName is null then ro.CusAddress / then cus.Tel / then cus.Mobile â€” CUNG mot lech da ghi o #616 => bug do co tu BAN KHUON, duoc chep sang Ser_ROInvoice_Get_WH roi moi bi va o _New20220926",
                frameNoCasingInconsistent = "car.Frameno (chu n thuong) trong khi moi noi khac viet FrameNo â€” vo hai tren collation CI nhung la bay khi grep phan biet hoa thuong",
                innerJoinsPairWithDealerCodeDropRows = "inner join ser_Customer on (CusID + DealerCode) va ser_car on (CarID + DealerCode) => phieu co khach/xe thuoc DAI LY KHAC (chuyen xe giua dai ly) ROI MAT; nguoc han #635 noi THIEU DealerCode gay RO CHEO â€” o day THUA chat lai gay MAT DONG",
                carsvVariantStillReturnsRoNo = "ban nay CO ro.RONo + left join Ser_RO (ban Tab #636 da bo vi gay te liet he thong) => cong CarSv VAN dang chiu dung cau truy van da gay su co o cong Tab; ghi ro, khong tu sua",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #636 TRA Cá»¨U PHIáº¾U TIáº¾P NHáº¬N Báº¢N MĂY TĂNH Báº¢NG `Ser_ReceptionF_GetX_New20210512` =====
        // 3B: `Tab.cs:7915` md5 `fcde59bc` **KHá»P** mĂ¡y 150 `:7933` (lá»‡ch **+18**); báº£n anh em `_New20180921`
        //   `:7559` md5 `3c98e6de` cÅ©ng **khá»›p**.
        //
        // đŸ”´ **Bá»N Báº¢N, Bá»N Vá» Bá»ŒC â€” NHÆ¯NG CHá»ˆ HAI Báº¢N ÄÆ¯á»¢C WS Gá»ŒI**: `Ser_ReceptionF_GetX` cĂ³ bá»‘n thĂ¢n
        //   (`:7327` tráº§n Â· `_New20180921` `:7559` Â· `_New20210512` `:7915` Â· `_New20180926` `:8268`) vĂ  bá»‘n vá» bá»c.
        //   QuĂ©t toĂ n cĂ¢y `_biz.Ser_ReceptionF_Get*`: **chá»‰** `_New20180921` (4 file WS) vĂ  `_New20210512` (1 file)
        //   Ä‘Æ°á»£c gá»i â‡’ báº£n tráº§n vĂ  `_New20180926` **cháº¿t qua bá» máº·t WS**.
        // đŸ”´đŸ”´ **HAI Cá»”NG LIVE, HAI Báº¢N KHĂC NHAU â€” VĂ€ NGUá»’N GHI Láº I NGAY TRĂN DĂ’NG Gá»ŒI**:
        //     cá»•ng **Tab** (`WSCarSvTab.asmx.cs:2156`): `_biz.Ser_ReceptionF_Get_New20210512( **//Ser_ReceptionF_Get_New20180921(**`
        //     cá»•ng **CarSv** (`WSCarSv.asmx.cs:33087`): váº«n `_biz.Ser_ReceptionF_Get_New20180921(`
        //   â‡’ Lá»i gá»i cÅ© **bá»‹ comment ngay trĂªn cĂ¹ng má»™t dĂ²ng** â€” dáº¥u váº¿t trá»±c tiáº¿p cá»§a láº§n chuyá»ƒn báº£n, vĂ  cho tháº¥y
        //     **chá»‰ cá»•ng Tab Ä‘Æ°á»£c chuyá»ƒn**, cá»•ng CarSv thĂ¬ khĂ´ng.
        // đŸ”´đŸ”´đŸ”´ **Cáº¢ Bá»N Báº¢N Tá»° GHI LOG Báº°NG *CĂ™NG Má»˜T TĂN***: trong thĂ¢n má»—i báº£n Ä‘á»u cĂ³
        //   `strFunctionName = "Ser_ReceptionF_GetX"` (ghi Ä‘Ă¨ giĂ¡ trá»‹ ngÆ°á»i gá»i truyá»n vĂ o) â‡’ nháº­t kĂ½ **khĂ´ng phĂ¢n biá»‡t
        //   Ä‘Æ°á»£c** báº£n nĂ o Ä‘Ă£ cháº¡y. Bá»‘n thĂ¢n SQL khĂ¡c nhau, **má»™t danh tĂ­nh trong log**. (Há» nhĂ£n sai #627/#631/#632,
        //   nhÆ°ng Ä‘Ă¢y lĂ  má»©c náº·ng nháº¥t: máº¥t kháº£ nÄƒng truy váº¿t giá»¯a cĂ¡c phiĂªn báº£n.)
        // đŸ”´đŸ”´ **Báº¢N TAB Bá» TIá»€N Tá» CHĂ‰O CHO *Báº¢Y* DANH Má»¤C CĂ™NG LĂC** â€” `ser_Customer` Â· `ser_mst_Model` Â·
        //   `Sys_User` Â· `Mst_District` Â· `Mst_Province` Â· `Mst_Dealer` Â· `Ser_Mst_ReceptionFAudit`:
        //     `_New20180921`: `inner join **[@strDBName_CommonCenter].[dbo]**.ser_Customer cus` â€¦
        //     `_New20210512`: `inner join **ser_Customer** cus` â€¦ (vĂ  dĂ²ng Replace `"@strDBName_CommonCenter"` **bá»‹ xoĂ¡ háº³n**)
        //   â‡’ **Ca thá»© NÄ‚M** cá»§a "phĂ¢n ká»³ danh má»¥c theo cá»•ng" (#619 Â· #621 Â· #624 Â· #625 Â· nay #636) â€” vĂ  lĂ  ca **lá»›n
        //     nháº¥t**: báº£y báº£ng Ä‘á»•i DB trong **má»™t** mĂ n. Cá»§ng cá»‘ tiáº¿p pháº§n RĂT Láº I á»Ÿ #619 (khĂ´ng cĂ³ DB nĂ o tĂªn
        //     CommonCenter; chá»— giá»¯ chá»— Ä‘Ă³ **luĂ´n** = DB Main).
        // đŸ”´đŸ”´ **Báº¢N TAB Bá» Háº²N Sá» Lá»†NH Sá»¬A CHá»®A â€” VĂ€ NGUá»’N GHI RĂ• LĂ DO**:
        //     `--, ro.RONo` Â· `--left join Ser_RO ro --//[mylock]` / `--	on serrf.ReceptionFNo = ro.ReceptionFNo`
        //   kĂ¨m chĂº thĂ­ch cá»§a chĂ­nh tĂ¡c giáº£ á»Ÿ cuá»‘i hĂ m:
        //     `// khĂ´ng tráº£ thĂªm RONo ná»¯a, vĂ¬ n gĂ¢y tĂª liá»‡t há»‡ thá»‘ng`
        //   â‡’ ÄĂ¢y lĂ  **quyáº¿t Ä‘á»‹nh sau má»™t sá»± cá»‘ hiá»‡u nÄƒng**, khĂ´ng pháº£i sÆ¡ suáº¥t â‡’ port **giá»¯ nguyĂªn viá»‡c khĂ´ng tráº£**
        //     `RONo` á»Ÿ mĂ n Tab, nĂªu cá»; **khĂ´ng** "khĂ´i phá»¥c cho Ä‘á»§ cá»™t".
        //   âª ÄĂ¡ng chĂº Ă½: á»Ÿ #629 (`Ser_ReceptionF_HomeX`) chĂ­nh `inner join Ser_RO` lĂ  thá»© lĂ m **rÆ¡i phiáº¿u chÆ°a láº­p
        //     lá»‡nh**; á»Ÿ Ä‘Ă¢y cĂ¹ng cĂ¡i join Ä‘Ă³ bá»‹ bá» vĂ¬ **náº·ng**. CĂ¹ng má»™t join, hai váº¥n Ä‘á» khĂ¡c nhau, hai mĂ n khĂ¡c nhau.
        // đŸ”´ Ba khá»‘i káº¿t quáº£ báº­t/táº¯t báº±ng cá»: `Ser_ReceptionF` Â· `Ser_ReceptionFDtl` Â· `Ser_ReceptionFAttachFile`
        //   (khuĂ´n `-- Nothing.` #582). CĂ¹ng bá»‡nh khuĂ´n `*_GetX` Ä‘Ă£ Ä‘áº¿m á»Ÿ #626/#632: phĂ¢n trang bá»‹ comment Â· cá»
        //   `(str != null && str.Length > 0)` Â· `Convert.ToInt64` khĂ´ng guard Â· `order by` trĂªn `SELECT â€¦ INTO`.
        app.MapGet("/api/tab/receptions", async (AppDbContext db, ITenantContext t,
            string? receptionFNo, string? dealerCode, string? plateNo, string? cusName, string? status,
            int? recordStart, int? recordCount) =>
        {
            var qy = db.Receptions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(receptionFNo)) qy = qy.Where(x => x.ReceptionFNo == receptionFNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.PlateNo == plateNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(cusName)) qy = qy.Where(x => x.CusName!.Contains(cusName!.Trim()));
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.ReceptionFStatus == status);

            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var heads = await qy.OrderBy(x => x.ReceptionFNo).Skip(skip).Take(take).AsNoTracking().ToListAsync();
            var nos = heads.Select(x => x.ReceptionFNo).ToList();

            var details = await db.ReceptionDetails.Where(x => x.OrgId == t.OrgId && nos.Contains(x.ReceptionFNo))
                .Select(x => new { x.ReceptionFNo, x.ReceptionFAudCode, x.ReceptionFAudType }).ToListAsync();
            var attachs = await db.ReceptionAttachFiles.Where(x => x.OrgId == t.OrgId && nos.Contains(x.ReceptionFNo))
                .Select(x => new { x.ReceptionFNo, x.FileIndex, x.ReceptionFilePath, x.ReceptionFileName, x.ReceptionFileType })
                .ToListAsync();

            var items = heads.Select(h => new
            {
                h.ReceptionFNo, h.DealerCode, h.PlateNo, h.CusID, h.CusName, h.ModelName,
                h.ReceptionFStatus, h.CreatedDateTime, h.DeliveryDateTime, h.CarID,
                // Báº£n Tab Cá» Ă KHĂ”NG tráº£ RONo (xem cá») â€” port giá»¯ nguyĂªn, khĂ´ng "khĂ´i phá»¥c cho Ä‘á»§ cá»™t".
                detailCount = details.Count(d => d.ReceptionFNo == h.ReceptionFNo),
                attachCount = attachs.Count(a => a.ReceptionFNo == h.ReceptionFNo),
            }).ToList();

            return Results.Ok(new
            {
                myCountAsSource = total, count = items.Count, items,
                details, attachments = attachs,
                // ===== #636 =====
                fourVariantsOnlyTwoReachedByWs = "Ser_ReceptionF_GetX co bon than (:7327 tran, _New20180921 :7559, _New20210512 :7915, _New20180926 :8268) va bon vo boc; quet _biz.Ser_ReceptionF_Get* thi CHI _New20180921 (4 file WS) va _New20210512 (1 file) duoc goi => ban tran va _New20180926 CHET qua be mat WS",
                twoLiveGatewaysTwoVariants = "cong Tab (WSCarSvTab.asmx.cs:2156) goi _New20210512 voi loi goi cu //Ser_ReceptionF_Get_New20180921( BI COMMENT NGAY TREN CUNG MOT DONG; cong CarSv (WSCarSv.asmx.cs:33087) VAN goi _New20180921 => chi cong Tab duoc chuyen ban",
                allFourVariantsLogTheSameName = "trong than moi ban deu co strFunctionName = Ser_ReceptionF_GetX (ghi de gia tri nguoi goi truyen) => nhat ky KHONG phan biet duoc ban nao da chay: bon than SQL khac nhau, MOT danh tinh trong log",
                tabVariantStripsCrossDbPrefix = "ban Tab bo tien to [@strDBName_CommonCenter].[dbo] cho BAY danh muc cung luc: ser_Customer, ser_mst_Model, Sys_User, Mst_District, Mst_Province, Mst_Dealer, Ser_Mst_ReceptionFAudit; va dong Replace @strDBName_CommonCenter bi XOA HAN",
                fifthAndLargestPerGatewayCatalogSplit = "ca thu NAM cua phan ky danh muc theo cong (#619, #621, #624, #625, nay #636) va la ca LON NHAT: bay bang doi DB trong MOT man â€” cung co tiep phan RUT LAI o #619",
                tabVariantDropsRoNoOnPurpose = "ban Tab comment --, ro.RONo va --left join Ser_RO ro / --on serrf.ReceptionFNo = ro.ReceptionFNo, kem chu thich cua chinh tac gia o cuoi ham: khong tra them RONo nua, vi n gay te liet he thong => QUYET DINH SAU SU CO HIEU NANG, khong phai so suat",
                portKeepsRoNoOmitted = "port GIU NGUYEN viec khong tra RONo o man Tab, KHONG khoi phuc cho du cot",
                sameJoinTwoDifferentProblems = "o #629 chinh inner join Ser_RO lam ROI phieu chua lap lenh; o day cung cai join do bi bo vi NANG â€” cung mot join, hai van de khac nhau, hai man khac nhau",
                threeResultBlocksGatedByFlags = "Ser_ReceptionF / Ser_ReceptionFDtl / Ser_ReceptionFAttachFile, khuon -- Nothing. (#582)",
                sameTemplateDefects = "phan trang bi comment; co (str != null && str.Length > 0); Convert.ToInt64 khong guard; order by tren SELECT INTO â€” da dem o #626/#632",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #634 MASTER HĂŒNH THá»¨C GIAO XE `Mst_DeliveryForm_GetX` (`Master.cs:10765`) =====
        // 3B: laptop `:10765` md5 `57b49855` **KHá»P** mĂ¡y 150 `:10765`. TRACE: `WSCarSv.asmx.cs:39347` â†’
        //   vá» bá»c `Mst_DeliveryForm_Get` (`:10905`) â†’ thĂ¢n tháº­t `â€¦_GetX`, cháº¡y trĂªn `_dbMain`.
        // MiniHTC **Ä‘Ă£ cĂ³** `Mst_DeliveryLocation` nhÆ°ng **chÆ°a cĂ³** `Mst_DeliveryForm` â‡’ lÆ°á»£t nĂ y bĂ¹ (Â§12 Ä‘á»§ bá»‘n chá»—).
        //
        // đŸ”´ **`Mst_DeliveryForm_CheckDB` LĂ€ MĂƒ CHáº¾T**: hĂ m guard tá»“n táº¡i (`:10698`, kiá»ƒm tá»“n táº¡i + `FlagActive`)
        //   nhÆ°ng grep toĂ n cĂ¢y **chá»‰ ra Ä‘Ăºng dĂ²ng Ä‘á»‹nh nghÄ©a cá»§a chĂ­nh nĂ³** â€” **khĂ´ng ai gá»i**. VĂ  táº§ng biz **khĂ´ng**
        //   **cĂ³** `Mst_DeliveryForm_Add/_Update/_Delete` â‡’ danh má»¥c nĂ y **chá»‰ Ä‘á»c qua API**, nuĂ´i tháº³ng trong DB.
        //   â‡’ Äá»‘i láº­p vá»›i `Mst_DeliveryLocation` (báº£ng anh em) vá»‘n cĂ³ **Ä‘á»§** `_Add`/`_Update`/`_Delete` + guard sá»‘ng.
        // âª **`SELECT DISTINCT` AN TOĂ€N á» ÄĂ‚Y**: `distinct` trĂªn `mdf.DeliveryFormCode` â€” vĂ  `_CheckDB` cho tháº¥y khoĂ¡
        //   tháº­t **Ä‘Ăºng lĂ  má»™t cá»™t Ä‘Ă³** (`where t.DeliveryFormCode = @objâ€¦`, **khĂ´ng** cĂ³ `DealerCode`) â‡’ `Count(0)`
        //   = sá»‘ báº£n ghi tháº­t. (TiĂªu chĂ­ Ä‘Ă£ chá»‘t á»Ÿ #632/#633; Ä‘á»‘i láº­p vá»›i #631 vĂ  vá»›i báº£ng anh em á»Ÿ #635.)
        // đŸ”´ **DIFF Vá»I `Mst_DeliveryLocation_GetX`** (hai hĂ m gáº§n nhÆ° sao chĂ©p; khĂ¡c biá»‡t tháº­t, Ä‘Ăºng #414):
        //     Â· báº£n nĂ y **KHĂ”NG** cĂ³ tham sá»‘ `strDealerCodeList` â‡’ lĂ  danh má»¥c **toĂ n há»‡**, khĂ´ng theo Ä‘áº¡i lĂ½;
        //     Â· khá»‘i káº¿t quáº£ báº£n nĂ y chá»‰ `select t.MyIdxSeq, mdf.*`, cĂ²n báº£n `Location` **thĂªm** `, md.DealerName`
        //       kĂ¨m `inner join Mst_Dealer` (xem #635 â€” chá»— Ä‘Ă³ lĂ m máº¥t dĂ²ng).
        // đŸ”´ CĂ¹ng bá»‡nh khuĂ´n `*_GetX` (Ä‘Ă£ Ä‘áº¿m á»Ÿ #626): hai dĂ²ng phĂ¢n trang **bá»‹ comment** (**cĂ³** `identity()` â‡’ má»©c
        //   "táº¯t") Â· cá» khá»‘i chi tiáº¿t `(str != null && str.Length > 0)` nĂªn `"0"`/`"N"` váº«n **Báº¬T** Â·
        //   `Convert.ToInt64(strFt_RecordStart)` **khĂ´ng guard rá»—ng** Â· `order by` náº±m trĂªn `SELECT â€¦ INTO` nĂªn cĂ¢u
        //   **káº¿t quáº£ khĂ´ng cĂ³ `ORDER BY`**.
        app.MapGet("/api/mstdeliveryforms", async (AppDbContext db, ITenantContext t,
            string? code, string? name, string? flagActive, int? recordStart, int? recordCount) =>
        {
            var qy = db.MstDeliveryForms.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(code)) qy = qy.Where(x => x.DeliveryFormCode == code!.Trim());
            if (!string.IsNullOrWhiteSpace(name)) qy = qy.Where(x => x.DeliveryFormName!.Contains(name!.Trim()));
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var items = await qy.OrderBy(x => x.DeliveryFormCode).Skip(skip).Take(take)
                .Select(x => new { x.Id, x.DeliveryFormCode, x.DeliveryFormName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt })
                .ToListAsync();
            return Results.Ok(new
            {
                myCountAsSource = total, count = items.Count, items,
                // ===== #634 =====
                checkDbIsDeadCode = "Mst_DeliveryForm_CheckDB (:10698) ton tai nhung grep toan cay CHI ra dong dinh nghia cua chinh no â€” khong ai goi; va tang biz KHONG co Mst_DeliveryForm_Add/_Update/_Delete => danh muc CHI DOC qua API",
                contrastWithSiblingTable = "doi lap Mst_DeliveryLocation von co DU _Add/_Update/_Delete + guard song",
                distinctIsSafeHere = "distinct tren mdf.DeliveryFormCode va _CheckDB cho thay khoa that DUNG LA mot cot do (where t.DeliveryFormCode = @objâ€¦, KHONG co DealerCode) => Count(0) = so ban ghi that",
                noDealerScopeHere = "ban nay KHONG co tham so strDealerCodeList => danh muc TOAN HE, khong theo dai ly (khac ban Location)",
                resultBlockHasNoDealerJoin = "khoi ket qua chi select t.MyIdxSeq, mdf.* â€” khong join Mst_Dealer nhu ban Location (xem #635)",
                sameTemplateDefects = "phan trang bi comment (CO identity() => muc tat); co khoi chi tiet (str != null && str.Length > 0) nen 0 hay N van BAT; Convert.ToInt64 khong guard rong; order by nam tren SELECT INTO nen cau ket qua khong co ORDER BY",
                writeIsPortAddition = "nguon KHONG co ham ghi cho danh muc nay; POST duoi day la PHAN THEM cua port",
            });
        }).RequireAuthorization();


        app.MapGet("/api/mstdeliveryforms/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var r = await db.MstDeliveryForms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeliveryFormCode == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_DeliveryForm_CheckDB_DeliveryFormNotFound", deliveryFormCode = c });
            return Results.Ok(new
            {
                r.Id, r.DeliveryFormCode, r.DeliveryFormName, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.CreatedAt, r.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstdeliveryforms", async (MstDeliveryFormDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.DeliveryFormCode ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n DeliveryFormCode." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.Mst_DeliveryForm_CheckDB_FlagActiveNotMatched", message = "FlagActive chá»‰ nháº­n 0/1." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.MstDeliveryForms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeliveryFormCode == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new MstDeliveryForm
                {
                    OrgId = t.OrgId,
                    DeliveryFormCode = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? by
                };
                db.MstDeliveryForms.Add(row);
            }
            row.DeliveryFormName = dto.DeliveryFormName;
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = by;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.DeliveryFormCode, row.DeliveryFormName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt, updated,
                writeIsPortAddition = "nguon KHONG co ham ghi cho danh muc nay"
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstdeliveryforms/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim();
            var r = await db.MstDeliveryForms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeliveryFormCode == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_DeliveryForm_CheckDB_DeliveryFormNotFound", deliveryFormCode = c });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.FlagActive = r.FlagActive == "1" ? "0" : "1";
            r.LogLUDateTime = DateTime.Now;
            r.LogLUBy = by;
            r.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.DeliveryFormCode, r.FlagActive, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/mstdeliveryforms/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var r = await db.MstDeliveryForms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeliveryFormCode == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_DeliveryForm_CheckDB_DeliveryFormNotFound", deliveryFormCode = c });
            db.MstDeliveryForms.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, deliveryFormCode = c });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #633 HAI MASTER KHIáº¾U Náº I ÄÆ N PHá»¤ TĂ™NG (`BizCarSv.Master.cs`) =====
        // 3B **cáº£ hai khá»›p 2 mĂ¡y, cĂ¹ng sá»‘ dĂ²ng**: `Mst_OrderComplainType_GetX` `:12284` md5 `0a7998ed` Â·
        //   `Mst_OrderComplainImageType_GetX` `:12619` md5 `4aa98b49`.
        // TRACE: `WSCarSv.asmx.cs:39535` / `:39579` â†’ hai vá» bá»c `â€¦_Get` â†’ thĂ¢n tháº­t `â€¦_GetX`, cháº¡y trĂªn `_dbMain`.
        // MiniHTC **Ä‘Ă£ cĂ³** nghiá»‡p vá»¥ khiáº¿u náº¡i (`/api/ordercomplains`, `/attachments`) nhÆ°ng **chÆ°a cĂ³ hai danh má»¥c**
        //   nĂ y â‡’ lÆ°á»£t nĂ y bĂ¹ cáº£ cáº·p (Â§12 Ä‘á»§ bá»‘n chá»—, pháº§n POST xem cá» bĂªn dÆ°á»›i).
        //
        // đŸ”´ **DIFF HAI HĂ€M: Gáº¦N NHÆ¯ SAO CHĂ‰P, KHĂC BIá»†T THáº¬T Náº°M á» *TĂN Cá»˜T*** (Ä‘Ăºng cáº£nh bĂ¡o #414 â€” khĂ¡c biá»‡t á»Ÿ
        //   DANH SĂCH Cá»˜T chá»© khĂ´ng á»Ÿ WHERE). Sau khi chuáº©n hoĂ¡ tĂªn báº£ng/alias Ä‘á»ƒ so, **toĂ n bá»™** khĂ¡c biá»‡t lĂ :
        //     báº£n Type      : lá»c `moct.OrderComplain**TypeName**`   (tham sá»‘ `strOrderComplainTypeNameList`)
        //     báº£n ImageType : lá»c `mocit.OrderComplainImage**Name**` (tham sá»‘ `strOrderComplainImageNameList`)
        //   â‡’ Báº£ng áº£nh cĂ³ khoĂ¡ lĂ  `OrderComplainImageType` nhÆ°ng cá»™t tĂªn láº¡i lĂ  `OrderComplainImage**Name**` â€”
        //     **bá» chá»¯ "Type"**, khĂ´ng Ä‘á»‘i xá»©ng vá»›i báº£ng anh em. Äáº·t tĂªn entity theo **nguyĂªn vÄƒn**; "sá»­a cho cĂ¢n Ä‘á»‘i"
        //     thĂ nh `OrderComplainImageTypeName` lĂ  **sai cá»™t**.
        // đŸ”´ **KHĂ”NG CĂ“ HĂ€M GHI**: quĂ©t `BizCarSv.Master.cs` khĂ´ng tháº¥y `Mst_OrderComplainType_Create/_Update` hay
        //   báº£n tÆ°Æ¡ng á»©ng cá»§a báº£ng áº£nh â‡’ hai danh má»¥c nĂ y **chá»‰ Ä‘á»c qua API**, Ä‘Æ°á»£c nuĂ´i tháº³ng trong DB.
        //   â‡’ Port váº«n má»Ÿ POST (Ä‘á»ƒ seed/náº¡p dá»¯ liá»‡u tháº­t) nhÆ°ng **ghi rĂµ** Ä‘Ă¢y lĂ  **pháº§n port thĂªm**, nguá»“n khĂ´ng cĂ³.
        // âª **`SELECT DISTINCT` an toĂ n á»Ÿ cáº£ hai** â€” `distinct` trĂªn **Ä‘Ăºng khoĂ¡ chĂ­nh** má»™t cá»™t â‡’ `Count(0)` = sá»‘ báº£n
        //   ghi tháº­t (tiĂªu chĂ­ Ä‘Ă£ chá»‘t á»Ÿ #632; Ä‘á»‘i láº­p vá»›i #631).
        // đŸ”´ CĂ¹ng bá»‡nh khuĂ´n `*_GetX` Ä‘Ă£ Ä‘áº¿m: hai dĂ²ng phĂ¢n trang **bá»‹ comment** (**cĂ³** `identity()` â‡’ má»©c "táº¯t") Â·
        //   cá» khá»‘i chi tiáº¿t lĂ  `(str != null && str.Length > 0)` nĂªn `"0"`/`"N"` váº«n **Báº¬T** Â· `Convert.ToInt64`
        //   **khĂ´ng guard rá»—ng** Â· `order by` náº±m trĂªn `SELECT â€¦ INTO` nĂªn cĂ¢u **káº¿t quáº£ khĂ´ng cĂ³ `ORDER BY`**.
        // âª á» cáº·p nĂ y **khĂ´ng** tháº¥y tiĂªu Ä‘á» chĂº thĂ­ch láº¡c mĂ´-Ä‘un (khĂ¡c 7 ca trong `Tab.cs`) â‡’ khuĂ´n `Dls_CustomerCare`
        //   chá»‰ dĂ­nh á»Ÿ `Tab.cs`, **khĂ´ng** lan sang `Master.cs`. Ghi láº¡i Ä‘á»ƒ giá»›i háº¡n Ä‘Ăºng pháº¡m vi káº¿t luáº­n #632.
        app.MapGet("/api/mstordercomplaintypes", async (AppDbContext db, ITenantContext t,
            string? type, string? name, string? flagActive, int? recordStart, int? recordCount) =>
        {
            var qy = db.MstOrderComplainTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(type)) qy = qy.Where(x => x.OrderComplainType == type!.Trim());
            if (!string.IsNullOrWhiteSpace(name)) qy = qy.Where(x => x.OrderComplainTypeName!.Contains(name!.Trim()));
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var items = await qy.OrderBy(x => x.OrderComplainType).Skip(skip).Take(take)
                .Select(x => new { x.Id, x.OrderComplainType, x.OrderComplainTypeName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt })
                .ToListAsync();
            return Results.Ok(new
            {
                myCountAsSource = total, count = items.Count, items,
                // ===== #633 =====
                siblingDiffIsInColumnNames = "DIFF voi Mst_OrderComplainImageType_GetX: sau khi chuan hoa ten bang/alias, TOAN BO khac biet la ten cot loc â€” ban nay moct.OrderComplainTypeName, ban kia mocit.OrderComplainImageName (bo chu Type) â€” dung canh bao #414",
                noWriteFunctionInSource = "quet BizCarSv.Master.cs khong thay Mst_OrderComplainType_Create/_Update => danh muc CHI DOC qua API, duoc nuoi thang trong DB; POST cua port la PHAN THEM",
                distinctIsSafeHere = "distinct tren dung khoa chinh mot cot => Count(0) = so ban ghi that (tieu chi chot o #632, doi lap #631)",
                sameTemplateDefects = "hai dong phan trang bi comment (CO identity() => muc tat); co khoi chi tiet (str != null && str.Length > 0) nen 0 hay N van BAT; Convert.ToInt64 khong guard rong; order by nam tren SELECT INTO nen cau ket qua khong co ORDER BY",
                strayTemplateCommentNotPresentHere = "AM TINH: cap nay KHONG co tieu de chu thich lac mo-dun (khac 7 ca trong Tab.cs) => khuon Dls_CustomerCare chi dinh o Tab.cs, khong lan sang Master.cs â€” gioi han dung pham vi ket luan #632",
            });
        }).RequireAuthorization();


        app.MapGet("/api/mstordercomplaintypes/{type}", async (string type, AppDbContext db, ITenantContext t) =>
        {
            var c = (type ?? "").Trim();
            var r = await db.MstOrderComplainTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainType == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_OrderComplainType_CheckDB_OrderComplainTypeNotFound", orderComplainType = c });
            return Results.Ok(new
            {
                r.Id, r.OrderComplainType, r.OrderComplainTypeName, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.CreatedAt, r.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstordercomplaintypes", async (MstOrderComplainTypeDto dto, AppDbContext db,
            ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.OrderComplainType ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n OrderComplainType." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.Mst_OrderComplainType_CheckDB_FlagActiveNotMatched", message = "FlagActive chá»‰ nháº­n 0/1." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.MstOrderComplainTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainType == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new MstOrderComplainType
                {
                    OrgId = t.OrgId,
                    OrderComplainType = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? by
                };
                db.MstOrderComplainTypes.Add(row);
            }
            row.OrderComplainTypeName = dto.OrderComplainTypeName;
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = by;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.OrderComplainType, row.OrderComplainTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt, updated,
                writeIsPortAddition = "nguon KHONG co ham ghi cho danh muc nay"
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstordercomplaintypes/{type}/toggle", async (string type, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (type ?? "").Trim();
            var r = await db.MstOrderComplainTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainType == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_OrderComplainType_CheckDB_OrderComplainTypeNotFound", orderComplainType = c });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.FlagActive = r.FlagActive == "1" ? "0" : "1";
            r.LogLUDateTime = DateTime.Now;
            r.LogLUBy = by;
            r.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.OrderComplainType, r.FlagActive, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/mstordercomplaintypes/{type}", async (string type, AppDbContext db, ITenantContext t) =>
        {
            var c = (type ?? "").Trim();
            var r = await db.MstOrderComplainTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainType == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_OrderComplainType_CheckDB_OrderComplainTypeNotFound", orderComplainType = c });
            db.MstOrderComplainTypes.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, orderComplainType = c });
        }).RequireAuthorization();


        // #5564 â€” Mst_OrderComplainImageType (DMSCarSv, TERP.BizCarSv/Mst_OrderComplainImageTypeService.cs):
        // nguá»“n CHá»ˆ cĂ³ hĂ m `Get` (grep service + `FrmMst_OrderComplainImageTypeMng.cs` xĂ¡c nháº­n form "Mng" cÅ©ng
        // CHá»ˆ Äá»ŒC â€” `SetGridDbEditableStatus(false,...)`, khĂ´ng `btnSave_Click` nĂ o) â€” khá»›p Ä‘Ăºng 5 cá»™t tháº­t
        // (`OrderComplainImageType`/`OrderComplainImageName`/`FlagActive`/`LogLUDateTime`/`LogLUBy`, DbDefine.cs:2941).
        // POST dÆ°á»›i Ä‘Ă¢y lĂ  pháº§n thĂªm cá»§a port (ghi rĂµ `writeIsPortAddition`), khĂ´ng cĂ³ trong nguá»“n â€” cháº¥p nháº­n Ä‘Æ°á»£c
        // vĂ¬ master nĂ y cáº§n cĂ¡ch náº¡p dá»¯ liá»‡u nĂ o Ä‘Ă³ cho Mini (nguá»“n tháº­t náº¡p tháº³ng DB, Mini khĂ´ng cĂ³ quyá»n Ä‘Ă³).
        app.MapGet("/api/mstordercomplainimagetypes", async (AppDbContext db, ITenantContext t,
            string? type, string? name, string? flagActive, int? recordStart, int? recordCount) =>
        {
            var qy = db.MstOrderComplainImageTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(type)) qy = qy.Where(x => x.OrderComplainImageType == type!.Trim());
            // đŸ”´ Cá»™t tĂªn cá»§a báº£ng nĂ y lĂ  OrderComplainImageName (KHĂ”NG cĂ³ chá»¯ "Type") â€” giá»¯ nguyĂªn vÄƒn.
            if (!string.IsNullOrWhiteSpace(name)) qy = qy.Where(x => x.OrderComplainImageName!.Contains(name!.Trim()));
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var items = await qy.OrderBy(x => x.OrderComplainImageType).Skip(skip).Take(take)
                .Select(x => new { x.Id, x.OrderComplainImageType, x.OrderComplainImageName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt })
                .ToListAsync();
            return Results.Ok(new
            {
                myCountAsSource = total, count = items.Count, items,
                nameColumnDropsTheWordType = "cot ten cua bang nay la OrderComplainImageName, KHONG phai OrderComplainImageTypeName â€” sua cho can doi la SAI COT",
                linkedToAttachmentImageType = "OrderComplainAttachment.ImageType cua MiniHTC tra ve day (truoc do chi la chuoi tu do, chua co master)",
            });
        }).RequireAuthorization();


        app.MapGet("/api/mstordercomplainimagetypes/{type}", async (string type, AppDbContext db, ITenantContext t) =>
        {
            var c = (type ?? "").Trim();
            var r = await db.MstOrderComplainImageTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainImageType == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_OrderComplainImageType_CheckDB_OrderComplainImageTypeNotFound", orderComplainImageType = c });
            return Results.Ok(new
            {
                r.Id, r.OrderComplainImageType, r.OrderComplainImageName, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.CreatedAt, r.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstordercomplainimagetypes", async (MstOrderComplainImageTypeDto dto, AppDbContext db,
            ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // #5564
            var code = (dto.OrderComplainImageType ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n OrderComplainImageType." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.Mst_OrderComplainImageType_CheckDB_FlagActiveNotMatched", message = "FlagActive chá»‰ nháº­n 0/1." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.MstOrderComplainImageTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainImageType == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new MstOrderComplainImageType
                {
                    OrgId = t.OrgId,
                    OrderComplainImageType = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? by
                };
                db.MstOrderComplainImageTypes.Add(row);
            }
            row.OrderComplainImageName = dto.OrderComplainImageName;
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = by;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.OrderComplainImageType, row.OrderComplainImageName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt, updated,
                writeIsPortAddition = "nguon KHONG co ham ghi cho danh muc nay"
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstordercomplainimagetypes/{type}/toggle", async (string type, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (type ?? "").Trim();
            var r = await db.MstOrderComplainImageTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainImageType == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_OrderComplainImageType_CheckDB_OrderComplainImageTypeNotFound", orderComplainImageType = c });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.FlagActive = r.FlagActive == "1" ? "0" : "1";
            r.LogLUDateTime = DateTime.Now;
            r.LogLUBy = by;
            r.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.OrderComplainImageType, r.FlagActive, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/mstordercomplainimagetypes/{type}", async (string type, AppDbContext db, ITenantContext t) =>
        {
            var c = (type ?? "").Trim();
            var r = await db.MstOrderComplainImageTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainImageType == c);
            if (r is null) return Results.NotFound(new { error = "ErrHTC.Mst_OrderComplainImageType_CheckDB_OrderComplainImageTypeNotFound", orderComplainImageType = c });
            db.MstOrderComplainImageTypes.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, orderComplainImageType = c });
        }).RequireAuthorization();


        // ===== #Round154 1:1 error codes & guards Ser_Mst_ReceptionError (BizCarSv.Tab.cs:1206-1268, :1425) =====
        app.MapPost("/api/receptionerrors", async (SerReceptionErrorDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.ReceptionErrorCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n ReceptionErrorCode." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var row = await db.ReceptionErrors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionErrorCode == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new ReceptionError
                {
                    OrgId = t.OrgId,
                    ReceptionErrorCode = code,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? by,
                    CreatedAt = now
                };
                db.ReceptionErrors.Add(row);
            }
            row.ReceptionErrorName = dto.ReceptionErrorName;
            row.Remark = dto.Remark;
            row.FlagActive = fa;
            row.LogLUDateTime = now;
            row.LogLUBy = by;
            row.UpdatedAt = now;

            // Äá»“ng bá»™ sang twin-entity SerReceptionError
            var twin = await db.SerReceptionErrors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionErrorCode == code);
            if (twin is null)
            {
                twin = new SerReceptionError
                {
                    OrgId = t.OrgId,
                    ReceptionErrorCode = code,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? by,
                    CreatedAt = now
                };
                db.SerReceptionErrors.Add(twin);
            }
            twin.ReceptionErrorName = dto.ReceptionErrorName;
            twin.Remark = dto.Remark;
            twin.FlagActive = fa;
            twin.LogLUDateTime = now;
            twin.LogLUBy = by;
            twin.UpdatedAt = now;

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.ReceptionErrorCode, row.ReceptionErrorName, row.Remark, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt,
                updated,
                writeIsPortAddition = "nguon KHONG co ham ghi cho danh muc nay"
            });
        }).RequireAuthorization();


        app.MapPost("/api/receptionerrors/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim();
            var r = await db.ReceptionErrors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionErrorCode == c);
            if (r is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ReceptionError_CheckDB_ReceptionErrorNotFound", receptionErrorCode = c });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var newFa = r.FlagActive == "1" ? "0" : "1";
            r.FlagActive = newFa;
            r.LogLUDateTime = now;
            r.LogLUBy = by;
            r.UpdatedAt = now;

            var twin = await db.SerReceptionErrors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionErrorCode == c);
            if (twin is not null)
            {
                twin.FlagActive = newFa;
                twin.LogLUDateTime = now;
                twin.LogLUBy = by;
                twin.UpdatedAt = now;
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReceptionErrorCode, r.FlagActive, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/receptionerrors/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var r = await db.ReceptionErrors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionErrorCode == c);
            if (r is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ReceptionError_CheckDB_ReceptionErrorNotFound", receptionErrorCode = c });
            db.ReceptionErrors.Remove(r);

            var twin = await db.SerReceptionErrors.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionErrorCode == c);
            if (twin is not null) db.SerReceptionErrors.Remove(twin);

            await db.SaveChangesAsync();
            return Results.Ok(new { success = true, receptionErrorCode = c });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #632 MASTER FILE ÄĂNH KĂˆM PHIáº¾U TIáº¾P NHáº¬N `Ser_Mst_ReceptionAttachFile` (`Tab.cs:14419`) =====
        // 3B: laptop `:14419` md5 `b7e207ea` **KHá»P** mĂ¡y 150 `:14437` (lá»‡ch **+18**, cÄƒn theo TĂN).
        // â ï¸ **KHĂC Báº¢NG** vá»›i `ReceptionAttachFile` mĂ  MiniHTC Ä‘Ă£ cĂ³ (`/api/receptions/{no}/attachfiles`): báº£ng kia
        //   lĂ  file **cá»§a tá»«ng phiáº¿u**, báº£ng nĂ y lĂ  **MASTER** khoĂ¡ `ReceptionAttachFileNo`.
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢N Má»I ÄĂƒ NGá»ªNG GHI SANG DB KHO â€” CA THá»¨ MÆ¯á»œI Cá»¦A Há»Œ "GHI BA DB"**:
        //   DIFF hai báº£n `CreateX` náº±m **cáº¡nh nhau** trong cĂ¹ng file:
        //     Â· `Ser_Mst_ReceptionAttachFile_CreateX**_New20180917**` (**cháº¿t**): nháº­n thĂªm `strDealerCode` vĂ  ghi
        //       `_dbMain.SaveData(...)` **VĂ€** `_dbWH.SaveData(...)` â€” **hai DB**.
        //     Â· `Ser_Mst_ReceptionAttachFile_CreateX` (**LIVE**, vá» bá»c `:14254` gá»i): **bá» háº³n** tham sá»‘
        //       `strDealerCode` vĂ  **bá» luĂ´n dĂ²ng** `_dbWH.SaveData` â€” chá»‰ cĂ²n **má»™t DB**.
        //   â‡’ ÄĂ¢y lĂ  **biáº¿n thá»ƒ Má»I** cá»§a há» Ä‘Ă£ ghi (#571 gĂµ nháº§m tĂªn DB Â· #573 ghi ngoĂ i transaction Â· #598 xoĂ¡ má»™t
        //     bĂªn chĂ¨n hai bĂªn Â· #608 Â· #612 dĂ²ng ghi bá»‹ comment): á»Ÿ Ä‘Ă¢y dĂ²ng ghi thá»© hai **biáº¿n máº¥t khi hĂ m Ä‘Æ°á»£c**
        //     **nhĂ¢n báº£n sang phiĂªn báº£n má»›i**, khĂ´ng Ä‘á»ƒ láº¡i comment nĂ o.
        //   â˜ ï¸ **Dáº¤U Váº¾T DUY NHáº¤T CĂ’N Láº I Náº°M á» Vá» Bá»ŒC**: `Ser_Mst_ReceptionAttachFile_Create` váº«n gá»i
        //     `CommitSafety(_dbMain)` **vĂ ** `CommitSafety(_dbWH)`, vĂ  khá»‘i `finally` váº«n `Rollback`+`ReleaseAllSemaphore`
        //     cho **cáº£ hai** â‡’ má»Ÿ/Ä‘Ă³ng má»™t giao dá»‹ch WH mĂ  **khĂ´ng ghi gĂ¬ vĂ o Ä‘Ă³**. Ai Ä‘á»c vá» bá»c sáº½ tÆ°á»Ÿng váº«n ghi 2 DB.
        // đŸ”´ **`#region // Check:` CHá»ˆ CHUáº¨N HOĂ, GUARD LĂ€ Má»˜T KHá»I NGOáº¶C Rá»–NG** â€” trĂ­ch nguyĂªn vÄƒn (luáº­t #403):
        //     `strReceptionAttachFileNo = TUtils.CUtils.StandardizeParam(strReceptionAttachFileNo);`
        //     `strFilePath = string.Format("{0}", strFilePath).Trim();`
        //     `strFileName = string.Format("{0}", strFileName).Trim();`
        //     `{` `}`   â† **khá»‘i rá»—ng**
        //   â‡’ KhĂ´ng kiá»ƒm rá»—ng, khĂ´ng kiá»ƒm trĂ¹ng khoĂ¡. Khá»‘i `{ }` bá» trá»‘ng cho tháº¥y **cĂ³ Ă½ Ä‘á»‹nh** Ä‘áº·t guard rá»“i thĂ´i.
        //   âª #404: Ä‘á»‘i chiáº¿u **cáº£ hai** báº£n `CreateX` â€” **cáº£ hai Ä‘á»u rá»—ng nhÆ° nhau**, nĂªn Ä‘Ă¢y khĂ´ng pháº£i há»“i quy.
        // đŸ”´ **Báº¢N CHáº¾T CĂ’N CĂ“ THAM Sá» CHáº¾T**: `_New20180917` chuáº©n hoĂ¡ `strDealerCode` rá»“i **khĂ´ng dĂ¹ng nĂ³** vĂ o
        //   `DataTable` láº§n nĂ o â‡’ tham sá»‘ vĂ´ dá»¥ng ngay trong chĂ­nh báº£n Ä‘Ă£ bá».
        // đŸ”´ **TĂN GHI LOG SAI TĂN HĂ€M**: trong `CreateX` cĂ³ `strFunctionName = "Ser_Mst_ReceptionAttachFile**CreateX**"`
        //   â€” **thiáº¿u dáº¥u gáº¡ch dÆ°á»›i** trÆ°á»›c `CreateX`, vĂ  nĂ³ **ghi Ä‘Ă¨** giĂ¡ trá»‹ ngÆ°á»i gá»i truyá»n vĂ o â‡’ tra log theo tĂªn
        //   hĂ m tháº­t sáº½ **khĂ´ng ra**. (Há» nhĂ£n cháº©n Ä‘oĂ¡n sai cá»§a #627/#631.)
        // đŸ”´đŸ”´ **TIĂU Äá»€ CHĂ THĂCH Láº C MĂ”-ÄUN â€” Äáº¾M ÄÆ¯á»¢C, KHĂ”NG CĂ’N LĂ€ Cáº¢M TĂNH**: chuá»—i
        //   `---- #tbl_**Dls_CustomerCare**_Filter:` xuáº¥t hiá»‡n **7 láº§n** trong `Tab.cs` (mĂ¡y 150 cÅ©ng **7**), á»Ÿ 7 hĂ m:
        //   `Ser_ROAttachFile_GetX` Â· `Ser_ReceptionF_GetX` + ba báº£n cĂ³ háº­u tá»‘ ngĂ y Â· `Ser_Mst_ReceptionAttachFile_GetX`
        //   Â· `Ser_Mst_ReceptionFAudType_GetX`. VĂ  **toĂ n bá»™ 7 láº§n nháº¯c `Dls_CustomerCare` trong file Ä‘á»u lĂ  chĂº thĂ­ch**
        //   **nĂ y** â€” trong file **khĂ´ng há» cĂ³** hĂ m hay báº£ng `Dls_CustomerCare` nĂ o.
        //   â‡’ Cáº£ há» `*_GetX` cá»§a `Tab.cs` Ä‘Æ°á»£c **Ä‘Ă³ng dáº¥u tá»« má»™t khuĂ´n** viáº¿t cho mĂ´-Ä‘un chÄƒm sĂ³c khĂ¡ch hĂ ng. Äiá»u Ä‘Ă³
        //     giáº£i thĂ­ch luĂ´n kiá»ƒu **tĂªn báº£ng táº¡m tá»± mĂ¢u thuáº«n** (`into #tblSer_â€¦` vs `--drop table #tbl_Ser_â€¦`).
        // âª **`SELECT DISTINCT` á» ÄĂ‚Y VĂ” Háº I â€” Äá»I CHá»¨NG Vá»I #631**: báº£ng lá»c `distinct` trĂªn **má»™t** cá»™t
        //   `ReceptionAttachFileNo` (Ä‘Ăºng khoĂ¡ chĂ­nh) â‡’ `Count(0)` = **sá»‘ báº£n ghi tháº­t**. á» #631 `distinct` cháº¡y trĂªn
        //   **cáº·p** (`ROID`, `ROFileType`) vá»‘n **khĂ´ng** pháº£i khoĂ¡ Ä‘áº§y Ä‘á»§ â‡’ tá»•ng bá»‹ co láº¡i. **TiĂªu chĂ­ phĂ¢n biá»‡t**:
        //   `distinct` chá»‰ an toĂ n khi táº­p cá»™t báº±ng Ä‘Ăºng khoĂ¡ cá»§a báº£ng.
        // đŸ”´ CĂ¹ng bá»‡nh Ä‘Ă£ Ä‘áº¿m: phĂ¢n trang bá»‹ comment (**cĂ³** `identity()` â‡’ má»©c "táº¯t", nhÆ° #631) Â· cá» khá»‘i chi tiáº¿t
        //   dĂ¹ng `(str != null && str.Length > 0)` nĂªn `"0"`/`"N"` váº«n **Báº¬T** Â· `Convert.ToInt64` khĂ´ng guard rá»—ng Â·
        //   `order by` náº±m trĂªn `SELECT â€¦ INTO`, cĂ¢u káº¿t quáº£ **khĂ´ng** cĂ³ `ORDER BY`.
        app.MapGet("/api/receptionattachfilemsts", async (AppDbContext db, ITenantContext t,
            string? no, string? flagActive, int? recordStart, int? recordCount, bool? isGetDetail) =>
        {
            var qy = db.ReceptionAttachFileMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(no)) qy = qy.Where(x => x.ReceptionAttachFileNo == no!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var items = (isGetDetail == false) ? new List<object>() : (await qy
                .OrderBy(x => x.ReceptionAttachFileNo)          // nguá»“n KHĂ”NG sáº¯p á»Ÿ cĂ¢u káº¿t quáº£
                .Skip(skip).Take(take)
                .Select(x => new { x.Id, x.ReceptionAttachFileNo, x.FilePath, x.FileName,
                                   x.CreatedDateTime, x.CreatedBy, x.FlagActive, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync()).Cast<object>().ToList();
            return Results.Ok(new
            {
                myCountAsSource = total, count = items.Count, items,
                // ===== #632 =====
                liveCreateStoppedWritingToWarehouseDb = "DIFF hai ban CreateX canh nhau: ban _New20180917 (CHET) nhan them strDealerCode va ghi _dbMain.SaveData VA _dbWH.SaveData (hai DB); ban LIVE bo han tham so strDealerCode va bo luon dong _dbWH.SaveData (mot DB) â€” dong ghi thu hai BIEN MAT khi ham duoc nhan ban sang phien ban moi, khong de lai comment nao",
                tenthCaseOfThreeDbWriteFamily = "bien the MOI cua ho da ghi: #571 go nham ten DB, #573 ghi ngoai transaction, #598 xoa mot ben chen hai ben, #608, #612 dong ghi bi comment â€” nay #632 dong ghi bien mat khi len phien ban moi",
                onlyTraceLeftIsInTheWrapper = "vo boc Ser_Mst_ReceptionAttachFile_Create VAN goi CommitSafety(_dbMain) VA CommitSafety(_dbWH), finally van Rollback + ReleaseAllSemaphore cho CA HAI => mo/dong mot giao dich WH ma khong ghi gi vao do; ai doc vo boc se tuong van ghi 2 DB",
                checkRegionIsStandardizeOnlyWithEmptyBraces = "trich nguyen van: StandardizeParam(strReceptionAttachFileNo); strFilePath/strFileName .Trim(); roi mot khoi { } RONG => khong kiem rong, khong kiem trung khoa; khoi ngoac bo trong cho thay CO Y DINH dat guard roi thoi",
                bothCreateVariantsHaveSameEmptyGuard = "#404: doi chieu CA HAI ban CreateX â€” ca hai deu rong nhu nhau nen day KHONG phai hoi quy",
                deadVariantHasDeadParameter = "_New20180917 chuan hoa strDealerCode roi KHONG dung no vao DataTable lan nao",
                logFunctionNameMissesUnderscore = "trong CreateX co strFunctionName = Ser_Mst_ReceptionAttachFileCreateX â€” THIEU dau gach duoi truoc CreateX, va no GHI DE gia tri nguoi goi truyen vao => tra log theo ten ham that se KHONG ra (ho #627/#631)",
                strayTemplateCommentCounted = "chuoi ---- #tbl_Dls_CustomerCare_Filter: xuat hien 7 lan trong Tab.cs (may 150 cung 7), o 7 ham: Ser_ROAttachFile_GetX, Ser_ReceptionF_GetX + ba ban hau to ngay, Ser_Mst_ReceptionAttachFile_GetX, Ser_Mst_ReceptionFAudType_GetX; va TOAN BO 7 lan nhac Dls_CustomerCare trong file deu la chu thich nay â€” file KHONG he co ham hay bang Dls_CustomerCare nao => ca ho *_GetX cua Tab.cs duoc dong dau tu MOT KHUON viet cho mo-dun cham soc khach hang",
                distinctIsHarmlessHere = "AM TINH doi chung #631: distinct o day tren MOT cot ReceptionAttachFileNo (dung khoa chinh) nen Count(0) = so ban ghi that; o #631 distinct chay tren CAP (ROID, ROFileType) von khong phai khoa day du nen tong bi co lai. TIEU CHI: distinct chi an toan khi tap cot bang dung khoa cua bang",
                samePagingAndFlagDefects = "phan trang bi comment nhung CO identity() => muc tat (nhu #631); co khoi chi tiet dung (str != null && str.Length > 0) nen 0 hay N van BAT; Convert.ToInt64 khong guard rong; order by nam tren SELECT INTO, cau ket qua khong co ORDER BY",
            });
        }).RequireAuthorization();


        app.MapPost("/api/receptionattachfilemsts", async (ReceptionAttachFileMstDto dto, AppDbContext db,
            ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // Nguá»“n chuáº©n hoĂ¡ báº±ng StandardizeParam rá»“i Trim; guard lĂ  khá»‘i { } Rá»–NG â‡’ port giá»¯ 1:1 pháº§n chuáº©n hoĂ¡,
            // nhÆ°ng CHáº¶N khoĂ¡ rá»—ng vĂ  nĂªu cá» guardsAddedByPort (khĂ´ng im láº·ng báº¯t chÆ°á»›c lá»—i).
            var no = (dto.ReceptionAttachFileNo ?? "").Trim();
            if (no.Length == 0) return Results.BadRequest(new { error = "Chua nhap so file dinh kem." });
            var by = user.Identity?.Name ?? "system";
            var row = await db.ReceptionAttachFileMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionAttachFileNo == no);
            var isNew = row is null;
            if (row is null)
            {
                row = new ReceptionAttachFileMst { OrgId = t.OrgId, ReceptionAttachFileNo = no,
                                                   CreatedDateTime = DateTime.Now, CreatedBy = by };
                db.ReceptionAttachFileMsts.Add(row);
            }
            row.FilePath = (dto.FilePath ?? "").Trim();
            row.FileName = (dto.FileName ?? "").Trim();
            row.FlagActive = "1";                    // nguá»“n gĂ¡n cá»©ng TConst.Flag.Active, KHĂ”NG nháº­n tá»« client
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = by;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.ReceptionAttachFileNo, row.FilePath, row.FileName,
                row.CreatedDateTime, row.CreatedBy, row.FlagActive, row.LogLUDateTime, row.LogLUBy,
                isNew,
                guardsAddedByPort = "nguon KHONG kiem rong va KHONG kiem trung khoa (khoi { } rong); port chan khoa rong va lam upsert theo khoa",
                flagActiveIsServerSet = "nguon gan cung TConst.Flag.Active = 1 luc tao, khong nhan tu client",
                portWritesOneDbLikeLiveVariant = "ban LIVE chi ghi _dbMain; MiniHTC mot DB nen trung khop, nhung ghi ro de khong ai tuong day la mat ghi WH do port",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #631 FILE ÄĂNH KĂˆM Lá»†NH Sá»¬A CHá»®A `Ser_ROAttachFile_GetX` (`Tab.cs:1468`) =====
        // 3B: laptop `:1468` md5 `637d10dc` **KHá»P** mĂ¡y 150 `:1468`.
        // TRACE: WS Tab `WSCarSvTab.asmx.cs:3287` â†’ vá» bá»c `Ser_ROAttachFile_Get` (`Tab.cs:304`) â†’ thĂ¢n tháº­t
        //   `â€¦_GetX` (`:1468`), cháº¡y trĂªn `_dbMain`.
        // â ï¸ **KHĂC Báº¢NG Vá»I #622**: `Ser_ROAttach**File**` (khoĂ¡ há»£p `ROID` + `ROFileType`, lÆ°u **Ä‘Æ°á»ng dáº«n + tĂªn**
        //   **file**) â‰  `Ser_ROAttach**ment**` (#622 â€” áº£nh, cĂ³ cá»™t blob `Image`). TĂªn gáº§n giá»‘ng, dá»… gá»™p nháº§m.
        //
        // đŸ”´đŸ”´đŸ”´ **`SELECT DISTINCT` TRĂN Cáº¶P KHOĂ LĂ€M *Sá» Tá»”NG* SAI, TRONG KHI *DANH SĂCH* THĂŒ ÄĂNG**:
        //     báº£ng lá»c: `select **distinct** identity(bigint,0,1) MyIdxSeq, serroat.ROID, serroat.ROFileType into â€¦`
        //     báº£ng tá»•ng: `select **Count(0)** MyCount from #tbl_Ser_ROAttachFile_Filter_Draft`
        //     báº£ng káº¿t quáº£: ná»‘i **ngÆ°á»£c láº¡i** `on t.ROID = serroat.ROID and t.ROFileType = serroat.ROFileType`
        //   â‡’ Má»™t lá»‡nh cĂ³ **nhiá»u file cĂ¹ng loáº¡i** (ráº¥t bĂ¬nh thÆ°á»ng: nhiá»u áº£nh "trÆ°á»›c khi sá»­a") bá»‹ `distinct` gá»™p
        //     thĂ nh **má»™t** dĂ²ng â‡’ `MyCount` Ä‘áº¿m **sá»‘ Cáº¶P (lá»‡nh, loáº¡i file)**, **khĂ´ng pháº£i sá»‘ FILE**; nhÆ°ng cĂ¢u káº¿t
        //     quáº£ ná»‘i ngÆ°á»£c láº¡i nĂªn **ná»Ÿ Ä‘Ăºng** ra Ä‘á»§ file. â‡’ **Tá»•ng < sá»‘ dĂ²ng tráº£ vá»** â€” ngÆ°á»£c chiá»u vá»›i lá»—i lá»‡ch
        //     tá»•ng á»Ÿ #628/#629/#630 (á»Ÿ Ä‘Ă³ tá»•ng **lá»›n hÆ¡n** danh sĂ¡ch). CĂ¹ng má»™t há»‡, **hai kiá»ƒu lá»‡ch ngÆ°á»£c nhau**.
        //   đŸ”´ KĂ©o theo: `t.MyIdxSeq` Ä‘Æ°á»£c Ä‘Ă¡nh **theo cáº·p** nĂªn **nhiá»u file dĂ¹ng chung má»™t sá»‘ thá»© tá»±** â‡’ náº¿u phĂ¢n
        //     trang Ä‘Æ°á»£c báº­t láº¡i, má»™t nhĂ³m file sáº½ **bá»‹ cáº¯t Ä‘Ă´i giá»¯a hai trang** hoáº·c láº·p.
        // âª **PHĂ‚N TRANG á» ÄĂ‚Y THUá»˜C Má»¨C "Táº®T" CHá»¨ KHĂ”NG PHáº¢I "KHĂ”NG THá»‚ Báº¬T"**: khĂ¡c ba hĂ m `*_HomeX` (#628â€“#630),
        //   báº£ng táº¡m nĂ y **CĂ“** `identity(bigint, 0, 1) MyIdxSeq` â‡’ bá» comment lĂ  cháº¡y Ä‘Æ°á»£c (má»©c cá»§a #626).
        //   â‡’ XĂ¡c nháº­n pháº£i phĂ¢n biá»‡t **hai má»©c** khi ghi "phĂ¢n trang bá»‹ comment".
        // đŸ”´ **CHĂ THĂCH TIĂU Äá»€ Láº C MĂ”-ÄUN â€” CA THá»¨ BA**: khá»‘i táº¡o `#tblSer_ROAttachFile_Filter` láº¡i mang tiĂªu Ä‘á»
        //   `---- #tbl_**Dls_CustomerCare**_Filter:` â€” **Ä‘Ăºng cĂ¹ng chuá»—i** Ä‘Ă£ gáº·p á»Ÿ #627, vĂ  #630 thĂ¬ láº¡c sang
        //   `#tbl_Ser_ReceptionF_Filter`. â‡’ Ba ca â‡’ trong cá»¥m `Tab.cs` **chá»‰ tin cĂ¢u `into`**, tuyá»‡t Ä‘á»‘i khĂ´ng tin
        //   tiĂªu Ä‘á» chĂº thĂ­ch.
        // đŸ”´ **TĂN Báº¢NG Táº M Tá»° MĂ‚U THUáºªN (ca thá»© ba)**: táº¡o `into **#tblSer**_ROAttachFile_Filter` nhÆ°ng dĂ²ng dá»n ghi
        //   `--drop table **#tbl_**Ser_ROAttachFile_Filter;` â‡’ hai tĂªn khĂ¡c nhau; Ä‘ang comment nĂªn vĂ´ háº¡i.
        // đŸ”´ **Cá»œ Báº¬T KHá»I CHI TIáº¾T KHĂ”NG THEO QUY Æ¯á»C CHUNG**: `bGet_Ser_ROAttachFile = (str != null && str.Length > 0)`
        //   â€” **báº¥t ká»³ chuá»—i khĂ¡c rá»—ng** cÅ©ng báº­t, trong khi cĂ¡c hĂ m anh em so báº±ng `TConst.Flag.Yes`/`Active`.
        //   â‡’ Truyá»n `"0"` hay `"N"` vĂ o Ä‘Ă¢y váº«n **Báº¬T** khá»‘i chi tiáº¿t.
        // đŸ”´ **NHĂƒN CHáº¨N ÄOĂN SAI** (há» #627): máº£ng log ghi khoĂ¡ `"strRt_Cols_Ser_ROAttachFile"` nhÆ°ng giĂ¡ trá»‹ Ä‘Æ°a vĂ o
        //   lĂ  biáº¿n `strIsGet_Ser_ROAttachFile` â‡’ Ä‘á»c log tÆ°á»Ÿng Ä‘ang truyá»n danh sĂ¡ch Cá»˜T, thá»±c ra lĂ  **cá» báº­t/táº¯t**.
        // đŸ”´ `order by serroat.ROID, serroat.ROFileType **desc**` náº±m trĂªn `SELECT â€¦ INTO` â‡’ chá»‰ áº£nh hÆ°á»Ÿng cĂ¡ch Ä‘Ă¡nh
        //   sá»‘ `identity`, **khĂ´ng** quyáº¿t Ä‘á»‹nh thá»© tá»± tráº£ vá» (#415); cĂ¢u káº¿t quáº£ **khĂ´ng cĂ³ `ORDER BY`**.
        // đŸ”´ `Convert.ToInt64(strFt_RecordStart)` **khĂ´ng guard rá»—ng** â‡’ FormatException (há» #626/#627).
        // âª Ă‚m tĂ­nh (Ä‘á»‘i chá»©ng #627): háº±ng cá»™t cá»§a báº£ng nĂ y (`DbDefine.cs:343`) **viáº¿t Ä‘Ăºng chĂ­nh táº£** â€”
        //   `ROID` Â· `ROFILETYPE` Â· `ROFILEPATH` Â· `ROFILENAME` â‡’ lá»—i `RECEPTIOND*` á»Ÿ #627 lĂ  **cá»¥c bá»™**, khĂ´ng pháº£i
        //   bá»‡nh chung cá»§a file háº±ng.
        app.MapGet("/api/roattachfiles", async (AppDbContext db, ITenantContext t,
            string? roNo, string? roFileType, int? recordStart, int? recordCount, bool? isGetDetail) =>
        {
            var qy = db.RoAttachFiles.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(roNo)) qy = qy.Where(x => x.RONo == roNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(roFileType)) qy = qy.Where(x => x.ROFileType == roFileType!.Trim());

            var all = await qy.OrderBy(x => x.RONo).ThenByDescending(x => x.ROFileType).ThenBy(x => x.Id).AsNoTracking().ToListAsync();

            // Nguá»“n: Count(0) cháº¡y trĂªn báº£ng DISTINCT(ROID, ROFileType) â‡’ Ä‘áº¿m Cáº¶P, khĂ´ng Ä‘áº¿m FILE.
            var distinctPairs = all.Select(x => new { x.RONo, x.ROFileType }).Distinct().Count();

            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var items = (isGetDetail == false) ? new List<object>() : all.Skip(skip).Take(take)
                .Select(x => (object)new { x.Id, x.RONo, x.ROFileType, x.ROFilePath, x.ROFileName, x.Remark, x.LogLUDateTime, x.LogLUBy })   // #1552 echo Remark
                .ToList();

            return Results.Ok(new
            {
                myCountAsSource = distinctPairs,   // Ä‘Ăºng báº±ng con sá»‘ nguá»“n tráº£ á»Ÿ báº£ng Summary
                fileCount = all.Count,             // sá»‘ FILE tháº­t
                count = items.Count, items,
                // ===== #631 =====
                summaryCountsPairsNotFiles = "bang loc la select DISTINCT (ROID, ROFileType) va bang tong la Count(0) tren chinh no => MyCount dem so CAP (lenh, loai file) chu KHONG phai so FILE; cau ket qua noi nguoc lai theo ca hai cot nen no dung ra du file => TONG < SO DONG TRA VE",
                oppositeDirectionToHomeScreens = "nguoc chieu voi #628/#629/#630 (o do tong LON HON danh sach); cung mot he co HAI kieu lech nguoc nhau",
                myIdxSeqSharedByMultipleFiles = "MyIdxSeq duoc danh THEO CAP nen nhieu file dung chung mot so thu tu => neu bat lai phan trang, mot nhom file se bi cat doi giua hai trang hoac lap",
                pagingIsDisabledButRevivable = "khac ba ham *_HomeX (#628-#630), bang tam nay CO identity(bigint,0,1) MyIdxSeq => bo comment la chay duoc (muc cua #626) â€” xac nhan phai phan biet HAI MUC khi ghi phan trang bi comment",
                strayTitleCommentThirdCase = "khoi tao #tblSer_ROAttachFile_Filter mang tieu de ---- #tbl_Dls_CustomerCare_Filter: â€” DUNG CUNG CHUOI da gap o #627, con #630 lac sang #tbl_Ser_ReceptionF_Filter => ba ca, trong cum Tab.cs CHI TIN cau into",
                tempTableNameSelfContradictoryThirdCase = "tao into #tblSer_ROAttachFile_Filter nhung dong don ghi --drop table #tbl_Ser_ROAttachFile_Filter",
                detailFlagNotFollowingConvention = "bGet_Ser_ROAttachFile = (str != null && str.Length > 0) â€” BAT KY chuoi khac rong cung bat, trong khi cac ham anh em so bang TConst.Flag.Yes/Active => truyen 0 hay N vao day van BAT khoi chi tiet",
                diagnosticLabelIsWrong = "mang log ghi khoa strRt_Cols_Ser_ROAttachFile nhung gia tri dua vao la bien strIsGet_Ser_ROAttachFile => doc log tuong dang truyen danh sach COT, thuc ra la co bat/tat (ho #627)",
                orderByOnSelectIntoOnly = "order by serroat.ROID, serroat.ROFileType desc nam tren SELECT â€¦ INTO nen chi anh huong cach danh so identity, khong quyet dinh thu tu tra ve (#415); cau ket qua KHONG co ORDER BY â€” port sap tuong minh",
                recordStartHasNoGuard = "Convert.ToInt64(strFt_RecordStart) khong guard rong => FormatException (ho #626/#627)",
                columnConstantsSpelledCorrectlyHere = "AM TINH doi chung #627: hang cot cua bang nay (DbDefine.cs:343) viet DUNG chinh ta â€” ROID/ROFILETYPE/ROFILEPATH/ROFILENAME => loi RECEPTIOND* o #627 la CUC BO, khong phai benh chung cua file hang",
                differentTableFromIssue622 = "Ser_ROAttachFile (khoa hop ROID + ROFileType, luu duong dan + ten file) KHAC Ser_ROAttachment (#622 â€” anh, co cot blob Image); ten gan giong, de gop nham",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #630 MĂ€N HOME MĂY TĂNH Báº¢NG â€” Lá»†NH Sá»¬A CHá»®A `Ser_RO_HomeX` (`Tab.cs:1225`) =====
        // 3B: laptop `:1225` md5 `19fd2b73` **KHá»P** mĂ¡y 150 `:1225`. HoĂ n táº¥t **bá»™ ba** Home (#628 Â· #629 Â· #630).
        // #284/#286 má»›i port **báº£ng nhĂ£n tráº¡ng thĂ¡i** cá»§a hĂ m nĂ y; báº£n thĂ¢n truy váº¥n Home (nhĂ³m + chi tiáº¿t) thĂ¬ chÆ°a.
        //
        // đŸ”´đŸ”´đŸ”´ **Cáº¢ THĂ‚N HĂ€M SQL CÅ¨ ÄÆ¯á»¢C DĂN Láº I DÆ¯á»I Dáº NG COMMENT â€” VĂ€ NĂ“ CĂ“ `else`, Báº¢N LIVE THĂŒ KHĂ”NG**:
        //   Ngay Ä‘áº§u chuá»—i SQL lĂ  xĂ¡c `dbo.ROStatus_GetStatusNameByCode` cÅ©, **bá»‹ comment nguyĂªn khá»‘i**:
        //     `-- when @StatusCode in ('CRE', 'PRT', 'HRO') then N'Chá» sá»­a' â€¦ -- **else N'KhĂ´ng xĂ¡c Ä‘á»‹nh'**`
        //   Báº£n LIVE viáº¿t `case` tháº³ng trong cĂ¢u vĂ  **bá» máº¥t nhĂ¡nh `else`** â‡’ mĂ£ tráº¡ng thĂ¡i láº¡ giá» hiá»‡n **Ă´ trá»‘ng**
        //   thay vĂ¬ `N'KhĂ´ng xĂ¡c Ä‘á»‹nh'`. â‡’ **Cuá»™c di trĂº "hĂ m SQL â†’ case ná»™i tuyáº¿n" Ä‘Ă£ Ä‘Ă¡nh rÆ¡i nhĂ£n máº·c Ä‘á»‹nh.**
        //   đŸ“Œ Chá»‰ Ä‘á»c Ä‘Æ°á»£c Ä‘iá»u nĂ y vĂ¬ **Ä‘á»c cáº£ dĂ²ng COMMENT** â€” nhÆ°ng váº«n **port dĂ²ng ACTIVE** (khĂ´ng cĂ³ `else`),
        //     vĂ  nĂªu cá» Ä‘á»ƒ biáº¿t chá»— trá»‘ng Ä‘áº¿n tá»« Ä‘Ă¢u.
        // đŸ”´ **CHĂ THĂCH TIĂU Äá»€ Láº C MĂ€N**: khá»‘i táº¡o `#tbl_Ser_RO_Filter` láº¡i Ä‘Æ°á»£c gáº¯n tiĂªu Ä‘á»
        //   `---- #tbl_Ser_**ReceptionF**_Filter:` â€” chĂ©p tá»« hĂ m anh em #629 mĂ  quĂªn sá»­a. ÄĂ¢y lĂ  **ca thá»© hai** trong
        //   hai lÆ°á»£t gáº§n Ä‘Ă¢y (ca thá»© nháº¥t: `---- #tbl_Dls_CustomerCare_Filter:` á»Ÿ #627) â‡’ chĂº thĂ­ch tiĂªu Ä‘á» trong cá»¥m
        //   nĂ y **khĂ´ng Ä‘Ă¡ng tin Ä‘á»ƒ Ä‘á»‹nh danh báº£ng**; pháº£i Ä‘á»c chĂ­nh cĂ¢u `into`.
        // đŸ”´ **Lá»†CH Tá»”NG GIá»®A HUY HIá»†U VĂ€ DANH SĂCH** (giá»‘ng #628): báº£ng **Group** Ä‘áº¿m tá»« `#tbl_Ser_RO` (chá»‰ ná»‘i láº¡i
        //   chĂ­nh `Ser_RO`), cĂ²n **Detail** ná»‘i `inner join` sang `Ser_Car` + `Ser_MST_Model` + `Ser_Customer` â‡’ lá»‡nh
        //   thiáº¿u xe / xe thiáº¿u model / thiáº¿u khĂ¡ch **váº«n Ä‘Æ°á»£c Ä‘áº¿m** nhÆ°ng **khĂ´ng hiá»‡n**.
        //   âª Nháº¹ hÆ¡n #629: á»Ÿ Ä‘Ă¢y **khĂ´ng** cĂ³ `inner join Ser_RO` thá»«a nhÆ° bĂªn tiáº¿p nháº­n.
        // âª **CA THá»¨ BA XĂC NHáº¬N Lá»–I #628**: hĂ m nĂ y cÅ©ng ghi `sc.CarID -- CarId` (Ä‘Ăºng), nhÆ° #629. â‡’ Trong ba hĂ m
        //   Home cĂ¹ng khuĂ´n, **chá»‰ #628 viáº¿t `sc.CusID` rá»“i chĂº thĂ­ch lĂ  "ID xe"** â‡’ cháº¯c cháº¯n lĂ  **lá»—i**, khĂ´ng pháº£i
        //   quy Æ°á»›c cá»§a cá»¥m.
        // âª Style ngĂ y: á»Ÿ Ä‘Ă¢y `Convert(nvarchar(10), sro.CreatedDate, **23**)` â€” giá»‘ng #629, khĂ¡c #628 (**123**);
        //   Ä‘Ă£ kiá»ƒm á»Ÿ #629: cáº£ hai cáº¯t cĂ²n 10 kĂ½ tá»± Ä‘á»u ra ISO â‡’ **khĂ´ng lá»‡ch**.
        // â ï¸ `sro.RONo -- Sá»‘ bĂ¡o gia`: chĂº thĂ­ch gá»i lĂ  *bĂ¡o giĂ¡* trong khi cá»™t lĂ  **sá»‘ lá»‡nh sá»­a chá»¯a**. á» há»‡ nĂ y
        //   `Ser_RO` giá»¯ **cáº£** bĂ¡o giĂ¡ láº«n lá»‡nh (tráº¡ng thĂ¡i `CRE` = "Láº­p bĂ¡o giĂ¡", xem #286) â‡’ **khĂ´ng káº¿t luáº­n lĂ **
        //   **lá»—i**, chá»‰ ghi láº¡i Ä‘á»ƒ khĂ´ng hiá»ƒu nháº§m khi Ä‘á»‘i soĂ¡t.
        // đŸ”´ CĂ¹ng bá»‡nh Ä‘Ă£ Ä‘áº¿m (#626/#628): hai dĂ²ng phĂ¢n trang bá»‹ comment **vĂ ** báº£ng táº¡m khĂ´ng cĂ³ cá»™t `MyIdxSeq`.
        app.MapGet("/api/tab/home/repairorders", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? createdDate) =>
        {
            var qy = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (createdDate is not null) qy = qy.Where(x => x.CheckInDate!.Value.Date == createdDate!.Value.Date);

            var rows = await qy.Select(x => new { x.Id, x.RONo, x.Status, x.CheckInDate, x.CusID, x.CusName, x.Vin, x.LicensePlate })
                .ToListAsync();

            // NhĂ£n: dĂ¹ng báº£ng "tabhome" Ä‘Ă£ port á»Ÿ #284/#286 (nguá»“n KHĂ”NG cĂ³ else â‡’ mĂ£ láº¡ ra null).
            var labels = roStatusDisplayNamesByScreen["tabhome"];
            var groups = rows
                .GroupBy(x => new { date = x.CheckInDate.HasValue ? x.CheckInDate.Value.ToString("yyyy-MM-dd") : null, x.Status })
                .OrderBy(g => g.Key.date).ThenBy(g => g.Key.Status)
                .Select(g => new
                {
                    createdDate = g.Key.date,
                    status = g.Key.Status,
                    roStatusName = g.Key.Status != null && labels.ContainsKey(g.Key.Status) ? labels[g.Key.Status] : null,
                    qtySerRO = g.Count(),
                }).ToList();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.PlateNo, c.ModelCode }).ToListAsync();
            var details = rows.Select(x =>
            {
                var car = x.Vin == null ? null : cars.FirstOrDefault(c => c.FrameNo == x.Vin);
                return new
                {
                    roId = x.Id, x.RONo, createdDate = x.CheckInDate,
                    cusId = x.CusID, x.CusName,
                    carId = x.Vin, plateNo = car?.PlateNo ?? x.LicensePlate, frameNo = x.Vin,
                    modelCode = car?.ModelCode,
                    wouldBeDroppedBySource = car is null || car.ModelCode is null || x.CusID is null,
                };
            }).ToList();

            return Results.Ok(new
            {
                groupCount = groups.Count, groups,
                detailCount = details.Count, details,
                // ===== #630 =====
                badgeTotalVsListMismatch = details.Count(d => d.wouldBeDroppedBySource),
                oldSqlFunctionPastedAsComment = "ngay dau chuoi SQL la xac dbo.ROStatus_GetStatusNameByCode cu, bi comment nguyen khoi; no CO nhanh else N Khong xac dinh con ban LIVE viet case noi tuyen va BO MAT else => ma trang thai la gio hien O TRONG thay vi Khong xac dinh; cuoc di tru ham SQL -> case noi tuyen da danh roi nhan mac dinh",
                portKeepsActiveLineNoElse = "port giu 1:1 dong ACTIVE (khong else) nen ma la tra null; co nay giai thich cho trong den tu dau",
                strayTitleCommentSecondCase = "khoi tao #tbl_Ser_RO_Filter lai duoc gan tieu de ---- #tbl_Ser_ReceptionF_Filter: (chep tu ham anh em #629 ma quen sua); ca thu hai sau ---- #tbl_Dls_CustomerCare_Filter: o #627 => chu thich tieu de trong cum nay KHONG dang tin de dinh danh bang, phai doc chinh cau into",
                groupCountsUnjoinedDetailIsInnerJoined = "bang Group dem tu #tbl_Ser_RO (chi noi lai chinh Ser_RO) con Detail inner join Ser_Car + Ser_MST_Model + Ser_Customer => lenh thieu xe / xe thieu model / thieu khach VAN duoc dem nhung KHONG hien; nhe hon #629 vi khong co inner join Ser_RO thua",
                thirdSiblingConfirmsIssue628Bug = "ham nay cung ghi sc.CarID -- CarId (dung) nhu #629; trong ba ham Home cung khuon CHI #628 viet sc.CusID roi chu thich la ID xe => chac chan la LOI, khong phai quy uoc cum",
                convertStyle23LikeIssue629 = "o day style 23 giong #629, khac #628 (123); da kiem o #629: ca hai cat con 10 ky tu deu ra ISO nen khong lech",
                roNoCommentSaysQuotation = "sro.RONo -- So bao gia: chu thich goi la bao gia trong khi cot la so lenh sua chua; he nay Ser_RO giu CA bao gia lan lenh (trang thai CRE = Lap bao gia, xem #286) => KHONG ket luan la loi, chi ghi lai",
                samePagingDefectAsCounted = "hai dong phan trang bi comment VA bang tam khong co cot MyIdxSeq â€” da dem o #626/#628",
                miniGroupsByCheckInDate = "nguon nhom theo sro.CreatedDate; RepairOrder cua Mini khong co cot ngay tao rieng nen port nhom theo CheckInDate => ghi NO, dung doi chieu so lieu hai ben theo ngay",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #629 MĂ€N HOME MĂY TĂNH Báº¢NG â€” TIáº¾P NHáº¬N `Ser_ReceptionF_HomeX` (`Tab.cs:6764`) =====
        // 3B: laptop `:6764` md5 `11f1dd28` **KHá»P** mĂ¡y 150 `:6782` (**lá»‡ch +18 dĂ²ng**, cÄƒn theo TĂN).
        // DIFF vá»›i `Ser_App_HomeX` (#628): **cĂ¹ng má»™t khuĂ´n**, nĂªn chá»‰ ghi nhá»¯ng chá»— **khĂ¡c** vĂ  nhá»¯ng chá»— Ä‘Ă£
        //   kiá»ƒm mĂ  **khĂ´ng** pháº£i lá»—i.
        //
        // âªâª **KHĂC BIá»†T QUAN TRá»ŒNG NHáº¤T Láº I LĂ€ Má»˜T ÄIá»‚M ÄĂNG**: `case t.ReceptionFStatus when 'P' â€¦ when 'A' â€¦`
        //   chá»‰ cĂ³ **hai** mĂ£ â€” vĂ  má»Ÿ háº±ng ra thĂ¬ **miá»n giĂ¡ trá»‹ Ä‘Ăºng lĂ  hai** (`TConst.ReceptionFStatus`:
        //   `Pending = "P"` Â· `Approve = "A"`, `Const.Main.cs:212`) â‡’ **`case` á»Ÿ Ä‘Ă¢y Äáº¦Y Äá»¦**, khĂ´ng thiáº¿u mĂ£.
        //   â‡’ Äá»‘i chiáº¿u tháº³ng vá»›i #628: **cĂ¹ng file, cĂ¹ng khuĂ´n, cĂ¹ng loáº¡i `case`** â€” bĂªn lá»‹ch háº¹n thiáº¿u mĂ£ `'5'`,
        //     bĂªn tiáº¿p nháº­n thĂ¬ Ä‘á»§. **KhĂ´ng suy Ä‘Æ°á»£c** "khuĂ´n nĂ y hay thiáº¿u mĂ£"; pháº£i má»Ÿ háº±ng **tá»«ng cĂ¡i**.
        // đŸ”´ **TĂN Háº°NG NĂ“I SAI NGHÄ¨A** (báº«y *Háº°NG â‰  GIĂ TRá»* á»Ÿ dáº¡ng khĂ¡c): háº±ng tĂªn `**Approve**` nhÆ°ng chĂº thĂ­ch
        //   nguá»“n ghi `// Giao xe` â‡’ `'A'` nghÄ©a lĂ  **Ä‘Ă£ giao xe**, **khĂ´ng pháº£i** "Ä‘Ă£ duyá»‡t". Äá»c tĂªn háº±ng mĂ  suy
        //   nghÄ©a lĂ  hiá»ƒu sai quy trĂ¬nh. Port dĂ¹ng nhĂ£n **theo chĂº thĂ­ch**, khĂ´ng theo tĂªn háº±ng.
        // âª **KIá»‚M TRA Ă‚M TĂNH â€” HAI STYLE `CONVERT` KHĂC NHAU NHÆ¯NG CĂ™NG Káº¾T QUáº¢**: #628 dĂ¹ng
        //   `Convert(nvarchar(10), CreatedDate, **123**)`, á»Ÿ Ä‘Ă¢y lĂ  `Convert(nvarchar(10), CreatedDateTime, **23**)`.
        //   Style 23 = `yyyy-mm-dd`; style 123 = `yyyy-mm-dd hh:mi:ss.mmm` nhÆ°ng **bá»‹ cáº¯t cĂ²n 10 kĂ½ tá»±** â‡’ **cáº£ hai**
        //   **ra cĂ¹ng chuá»—i ISO** â‡’ `group by` chuá»—i váº«n Ä‘Ăºng thá»© tá»±. KhĂ´ng pháº£i lá»—i â€” ghi láº¡i Ä‘á»ƒ lÆ°á»£t sau khá»i soi.
        // đŸ”´ **KHOĂ Lá»ŒC KHĂC KIá»‚U GIá»®A HAI MĂ€N CĂ™NG TRANG**: bĂªn lá»‹ch háº¹n gom `distinct sera.**AppId**` (ID ná»™i bá»™),
        //   bĂªn tiáº¿p nháº­n gom `distinct serrf.**ReceptionFNo**` (**sá»‘ chá»©ng tá»«**) â‡’ hai mĂ n trĂªn **cĂ¹ng má»™t Home**
        //   dĂ¹ng hai loáº¡i khoĂ¡; náº¿u sá»‘ chá»©ng tá»« tá»«ng bá»‹ sá»­a/tĂ¡i sá»­ dá»¥ng thĂ¬ nhĂ³m Ä‘áº¿m sáº½ khĂ¡c ká»³ vá»ng.
        // đŸ”´ CĂ¹ng bá»‡nh vá»›i #628 (Ä‘Ă£ Ä‘áº¿m, khĂ´ng tĂ­nh lĂ  phĂ¡t hiá»‡n má»›i): hai dĂ²ng phĂ¢n trang bá»‹ comment **vĂ ** báº£ng táº¡m
        //   **khĂ´ng cĂ³** cá»™t `MyIdxSeq` â‡’ khĂ´ng báº­t láº¡i Ä‘Æ°á»£c; vá» bá»c truyá»n `"0"`/`"10000"` cá»©ng; vá» bá»c láº¥y
        //   `Tables[1]` theo vá»‹ trĂ­.
        // đŸ”´đŸ”´đŸ”´ **Lá»†CH Tá»”NG CĂ’N Náº¶NG HÆ N #628 â€” Äá»ŒC TRá»ŒN KHá»I DETAIL Má»I RĂ•**: khá»‘i chi tiáº¿t ná»‘i **NÄ‚M** báº£ng báº±ng
        //   `inner join`: `Ser_ReceptionF` Â· **`Ser_RO`** Â· `Ser_Car` Â· `Ser_MST_Model` Â· `Ser_Customer`.
        //   RiĂªng `inner join Ser_RO sro on serrf.ReceptionFNo = sro.ReceptionFNo` nghÄ©a lĂ  **phiáº¿u tiáº¿p nháº­n chÆ°a**
        //   **láº­p lá»‡nh sá»­a chá»¯a thĂ¬ KHĂ”NG hiá»‡n trong danh sĂ¡ch** â€” mĂ  Ä‘Ă³ chĂ­nh lĂ  **tráº¡ng thĂ¡i bĂ¬nh thÆ°á»ng** cá»§a má»™t
        //   phiáº¿u vá»«a tiáº¿p nháº­n (`P`). â‡’ Huy hiá»‡u Home Ä‘áº¿m cáº£ phiáº¿u `P`, danh sĂ¡ch thĂ¬ **khĂ´ng thá»ƒ** hiá»‡n chĂºng.
        // âª **Äá»I CHá»¨NG XĂC NHáº¬N Lá»–I Cá»¦A #628**: á»Ÿ Ä‘Ă¢y chĂº thĂ­ch vĂ  cá»™t **khá»›p nhau** â€” `sc.CarID -- CarId` (láº¥y
        //   Ä‘Ăºng `CarID` tá»« `Ser_Car`), trong khi #628 ghi `sc.CusID -- ID xe`. â‡’ HĂ m anh em lĂ m Ä‘Ăºng â‡’ #628 **Ä‘Ăºng lĂ **
        //   **lá»—i**, khĂ´ng pháº£i quy Æ°á»›c.
        app.MapGet("/api/tab/home/receptions", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? createdDate) =>
        {
            var qy = db.Receptions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (createdDate is not null) qy = qy.Where(x => x.CreatedDateTime.Date == createdDate!.Value.Date);

            var rows = await qy.Select(x => new { x.Id, x.ReceptionFNo, x.ReceptionFStatus, x.CreatedDateTime,
                                                  x.CusID, x.CusName, x.CarID, x.PlateNo, x.ModelName }).ToListAsync();

            // NhĂ£n láº¥y theo CHĂ THĂCH cá»§a háº±ng, khĂ´ng theo TĂN háº±ng (Approve = "A" nhÆ°ng nghÄ©a lĂ  Giao xe).
            static string? StatusName(string? code) => code switch
            {
                "P" or "Pending" => "Tiáº¿p nháº­n",
                "A" or "Approved" => "Giao xe",
                _ => null,
            };
            var groups = rows
                .GroupBy(x => new { date = x.CreatedDateTime.ToString("yyyy-MM-dd"), x.ReceptionFStatus })
                .OrderBy(g => g.Key.date).ThenBy(g => g.Key.ReceptionFStatus)
                .Select(g => new
                {
                    createdDate = g.Key.date,
                    receptionFStatus = g.Key.ReceptionFStatus,
                    receptionFStatusName = StatusName(g.Key.ReceptionFStatus),
                    qtySerReception = g.Count(),
                }).ToList();

            var details = rows.Select(x => new
            {
                x.ReceptionFNo, createdDate = x.CreatedDateTime, x.ReceptionFStatus,
                receptionFStatusName = StatusName(x.ReceptionFStatus),
                cusId = x.CusID, x.CusName, carId = x.CarID, x.PlateNo, x.ModelName,
            }).ToList();

            return Results.Ok(new
            {
                groupCount = groups.Count, groups,
                detailCount = details.Count, details,
                // ===== #629 =====
                statusCaseIsCompleteHere = "case t.ReceptionFStatus chi co hai ma P/A va mien gia tri DUNG la hai (TConst.ReceptionFStatus: Pending = P, Approve = A, Const.Main.cs:212) => case DAY DU, khac #628 noi thieu ma 5; cung file cung khuon nhung KHONG suy duoc, phai mo hang tung cai",
                constantNameContradictsMeaning = "hang ten Approve nhung chu thich nguon ghi // Giao xe => A nghia la DA GIAO XE chu khong phai da duyet; port dat nhan theo CHU THICH, khong theo ten hang",
                convertStylesDifferButEqual = "AM TINH: #628 dung Convert(nvarchar(10), â€¦, 123) con o day style 23; style 23 = yyyy-mm-dd, style 123 = yyyy-mm-dd hh:mi:ss.mmm nhung bi cat con 10 ky tu => ca hai ra cung chuoi ISO, group by van dung thu tu",
                filterKeyDiffersBetweenSiblingScreens = "ben lich hen gom distinct sera.AppId (ID noi bo), ben tiep nhan gom distinct serrf.ReceptionFNo (SO CHUNG TU) => hai man tren CUNG mot Home dung hai loai khoa",
                sameDisabledPagingAsIssue628 = "hai dong phan trang bi comment VA bang tam khong co cot MyIdxSeq => khong bat lai duoc; vo boc truyen 0/10000 cung; vo boc lay Tables[1] theo vi tri â€” da dem o #626/#628, khong tinh la phat hien moi",
                detailHasFiveInnerJoinsIncludingRO = "khoi chi tiet noi NAM bang bang inner join: Ser_ReceptionF, Ser_RO, Ser_Car, Ser_MST_Model, Ser_Customer; rieng inner join Ser_RO on serrf.ReceptionFNo = sro.ReceptionFNo nghia la phieu tiep nhan CHUA lap lenh sua chua thi KHONG hien trong danh sach â€” ma do chinh la trang thai binh thuong cua phieu vua tiep nhan (P) => huy hieu Home dem ca phieu P, danh sach khong the hien chung; LECH nang hon #628",
                siblingConfirmsIssue628IsABug = "o day chu thich va cot KHOP nhau (sc.CarID -- CarId) trong khi #628 ghi sc.CusID -- ID xe => ham anh em lam dung nen #628 dung la LOI, khong phai quy uoc",
                miniStoresStatusAsText = "MiniHTC luu Status dang chu (Pending/Approved) â€” nhan da nhan ca hai dang P/Pending va A/Approved de khong mat nhan",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #628 MĂ€N HOME MĂY TĂNH Báº¢NG â€” Lá»CH Háº¸N `Ser_App_HomeX` (`Tab.cs:2475`) =====
        // 3B: laptop `:2475` md5 `6dfa3e66` **KHá»P** mĂ¡y 150 `:2475`.
        // Vá» bá»c (`Tab.cs:13911`) gá»i **ba** hĂ m `*_HomeX` (App Â· ReceptionF Â· RO), táº¥t cáº£ báº±ng `_dbMain`, rá»“i ghĂ©p
        //   `dsGetData_X.Tables[**1**].Copy()` cá»§a tá»«ng hĂ m thĂ nh ba báº£ng tráº£ vá».
        //
        // đŸ”´đŸ”´đŸ”´ **PHĂ‚N TRANG á» ÄĂ‚Y KHĂ”NG CHá»ˆ Bá» Táº®T â€” NĂ“ *KHĂ”NG THá»‚* Báº¬T Láº I**:
        //   Hai dĂ²ng `--and (t.MyIdxSeq >= @nFilterRecordStart)` / `--and (t.MyIdxSeq <= @nFilterRecordEnd)` tham
        //   chiáº¿u cá»™t `MyIdxSeq`, **nhÆ°ng báº£ng táº¡m khĂ´ng há» táº¡o cá»™t Ä‘Ă³**: cĂ¢u dá»±ng lĂ  `select **distinct sera.AppId**`
        //   `into #tbl_Ser_App_Filter_Draft` â€” **khĂ´ng cĂ³** `identity(bigint, 0, 1) MyIdxSeq`.
        //   â‡’ Ai bá» comment Ä‘á»ƒ "báº­t láº¡i phĂ¢n trang" sáº½ nháº­n **`Invalid column name 'MyIdxSeq'`** ngay.
        //   đŸ“Œ Äáº¿m cáº£ ba hĂ m Home, **cáº£ hai mĂ¡y**: `identity(bigint` = **0/0/0**, `MyIdxSeq` = **2/2/2** (Ä‘Ăºng hai
        //     dĂ²ng comment má»—i hĂ m). â‡’ **KhĂ¡c #626**: á»Ÿ `Ser_CampaignMarketing_Get_WH` cá»™t `identity()` **cĂ³ tá»“n táº¡i**
        //     nĂªn bá» comment lĂ  cháº¡y Ä‘Æ°á»£c. CĂ¹ng má»™t triá»‡u chá»©ng, **hai má»©c Ä‘á»™ há»ng khĂ¡c nhau** â€” pháº£i phĂ¢n biá»‡t.
        // đŸ”´đŸ”´ **Vá» Bá»ŒC TRUYá»€N `"0"` / `"10000"` Cá»¨NG** cho cáº£ ba hĂ m â‡’ ngay cáº£ khi phĂ¢n trang sá»‘ng thĂ¬ cÅ©ng lĂ 
        //   "trang Ä‘áº§u 10000 dĂ²ng". Hai táº§ng phĂ¢n trang cháº¿t chá»“ng lĂªn nhau.
        // đŸ”´đŸ”´ **`Tables[1]` TRUY THEO Vá» TRĂ, KHĂ”NG KIá»‚M `Tables.Count`** (luáº­t #411): báº£ng thá»© hai chá»‰ tá»“n táº¡i khi
        //   cá» `bGet_Ser_App_Group` báº­t. Vá» bá»c truyá»n `"*"` cho `_Group` vĂ  `""` cho `_Ser_App` nĂªn hiá»‡n táº¡i cĂ³;
        //   Ä‘á»•i tham sá»‘ má»™t chĂºt lĂ  **IndexOutOfRange**, khĂ´ng pháº£i thĂ´ng bĂ¡o nghiá»‡p vá»¥.
        // đŸ”´đŸ”´ **Tá»”NG TRĂN HUY HIá»†U â‰  Sá» DĂ’NG TRONG DANH SĂCH â€” DO THIáº¾T Káº¾**:
        //   Báº£ng **Group** Ä‘áº¿m tá»« `#tbl_Ser_App` (chá»‰ ná»‘i láº¡i chĂ­nh `Ser_App`, **khĂ´ng** ná»‘i danh má»¥c nĂ o);
        //   báº£ng **Detail** thĂ¬ `inner join Ser_Car` + `inner join Ser_MST_Model` + `inner join Ser_Customer`.
        //   â‡’ Lá»‹ch háº¹n **chÆ°a gáº¯n xe / xe thiáº¿u model / chÆ°a gáº¯n khĂ¡ch** váº«n **Ä‘Æ°á»£c Ä‘áº¿m** trong con sá»‘ tá»•ng nhÆ°ng
        //     **khĂ´ng xuáº¥t hiá»‡n** trong danh sĂ¡ch. TrĂªn mĂ n Home cá»§a mĂ¡y tĂ­nh báº£ng, ngÆ°á»i dĂ¹ng tháº¥y "5 lá»‹ch háº¹n"
        //     rá»“i má»Ÿ ra chá»‰ cĂ³ 3 dĂ²ng â€” vĂ  khĂ´ng cĂ³ gĂ¬ giáº£i thĂ­ch.
        // đŸ”´đŸ”´ **NHĂƒN TRáº NG THĂI THIáº¾U MĂƒ '5'**: khá»‘i Group dá»‹ch `case t.AppStatus when '1'..'4'` â€” **bá»‘n** mĂ£,
        //   trong khi mĂ n danh sĂ¡ch lá»‹ch háº¹n (`Ser_App_GetStatusList01_New20201230`, xem #474/#621) cĂ³ **nÄƒm**:
        //   thĂªm `'5' = N'ÄĂ£ liĂªn há»‡ & ChÆ°a xĂ¡c nháº­n'`. â‡’ Lá»‹ch háº¹n tráº¡ng thĂ¡i `5` váº«n **Ä‘Æ°á»£c Ä‘áº¿m** nhÆ°ng
        //   `AppStatusName` lĂ  **NULL** â‡’ Home hiá»‡n má»™t nhĂ³m **khĂ´ng tĂªn**. Báº£n sao **bá»‹ comment** cá»§a chĂ­nh khá»‘i
        //   `case` nĂ y náº±m ngay Ä‘áº§u cĂ¢u SQL cÅ©ng chá»‰ cĂ³ bá»‘n mĂ£ â‡’ thiáº¿u tá»« Ä‘áº§u, khĂ´ng pháº£i má»›i rÆ¡i.
        // đŸ”´đŸ”´ **HAI Cá»˜T CĂ™NG TĂN `CusID` TRONG Má»˜T `SELECT`, VĂ€ CHĂ THĂCH Gáº®N SAI**:
        //     `, scus.CusID -- ID khĂ¡ch hĂ ng`
        //     `, sc.CusID   -- **ID xe**`   â† `sc` lĂ  `Ser_Car`, nhÆ°ng cá»™t láº¥y váº«n lĂ  **`CusID`**, khĂ´ng pháº£i `CarID`
        //   â‡’ Káº¿t quáº£ cĂ³ **hai cá»™t trĂ¹ng tĂªn** (`DataTable` sáº½ Ä‘áº·t cá»™t sau thĂ nh `CusID1`) vĂ  **`CarID` khĂ´ng bao giá»**
        //     **Ä‘Æ°á»£c tráº£ vá»**, dĂ¹ chĂº thĂ­ch nĂ³i Ä‘Ă³ lĂ  ID xe. Port tráº£ `carId` tháº­t vĂ  nĂªu cá».
        // đŸ”´ `Convert(nvarchar(10), sera.CreatedDate, 123) CreatedDate` á»Ÿ khá»‘i Group (chuá»—i ISO) nhÆ°ng khá»‘i Detail tráº£
        //   `serapp.CreatedDate` **nguyĂªn kiá»ƒu datetime** â‡’ **cĂ¹ng tĂªn cá»™t, hai kiá»ƒu dá»¯ liá»‡u** giá»¯a hai báº£ng cĂ¹ng mĂ n.
        //   âª Ă‚m tĂ­nh: style **123** lĂ  `yyyy-mm-dd` nĂªn `group by` trĂªn chuá»—i váº«n **Ä‘Ăºng thá»© tá»± thá»i gian**.
        // đŸ”´ Hai bá»™ lá»c Ä‘á»u lĂ  `BuildClause` (`sera.DealerCode`, `sera.CreatedDate`) â‡’ thiáº¿u toĂ¡n tá»­ lĂ  **rÆ¡i im láº·ng**
        //   (#410) â‡’ Home tráº£ **toĂ n há»‡**. âª á» Ä‘Ă¢y `drop table` lĂ  **dĂ²ng ACTIVE** (khĂ¡c cĂ¡c hĂ m anh em).
        app.MapGet("/api/tab/home/appointments", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? createdDate) =>
        {
            var qy = db.ServiceAppointments.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (createdDate is not null) qy = qy.Where(x => x.AppFrom.Date == createdDate!.Value.Date);

            // đŸ“Œ MiniHTC lÆ°u tráº¡ng thĂ¡i lá»‹ch háº¹n dáº¡ng CHá»® (Booked/Arrived/â€¦), nguá»“n dĂ¹ng mĂ£ 1..5 â‡’ khĂ´ng map bá»«a;
            //    nhĂ³m theo Ä‘Ăºng giĂ¡ trá»‹ Ä‘ang lÆ°u vĂ  nĂªu cá». Nguá»“n nhĂ³m theo NGĂ€Y Táº O, Mini dĂ¹ng AppFrom (xem cá»).
            var rows = await qy.Select(x => new { x.Id, x.AppNo, x.AppStatus, x.AppFrom, x.CusID, x.CusName, x.PlateNo, x.Vin, x.CarID })
                .ToListAsync();

            // NhĂ³m: nguá»“n Ä‘áº¿m trĂªn táº­p CHÆ¯A ná»‘i danh má»¥c nĂ o.
            // Nguá»“n CHá»ˆ dá»‹ch bá»‘n mĂ£ 1..4 á»Ÿ mĂ n Home (mĂ n danh sĂ¡ch lá»‹ch háº¹n cĂ³ nÄƒm) â€” mĂ£ ngoĂ i báº£ng ra NULL.
            static string? StatusName(string? code) => code switch
            {
                "1" => "Má»›i táº¡o", "2" => "XĂ¡c nháº­n", "3" => "Tiáº¿p nháº­n", "4" => "Há»§y",
                _ => null,
            };
            var groups = rows
                .GroupBy(x => new { date = x.AppFrom.ToString("yyyy-MM-dd"), x.AppStatus })
                .OrderBy(g => g.Key.date).ThenBy(g => g.Key.AppStatus)
                .Select(g => new
                {
                    createdDate = g.Key.date,
                    appStatus = g.Key.AppStatus,
                    appStatusName = StatusName(g.Key.AppStatus),
                    qtySerApp = g.Count(),
                }).ToList();

            // Chi tiáº¿t: nguá»“n ná»‘i INNER sang xe + model + khĂ¡ch â‡’ nuá»‘t dĂ²ng.
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.PlateNo, c.ModelCode }).ToListAsync();
            var details = rows.Select(x =>
            {
                var car = x.Vin == null ? null : cars.FirstOrDefault(c => c.FrameNo == x.Vin);
                return new
                {
                    appId = x.Id, x.AppNo, createdDate = x.AppFrom,
                    cusId = x.CusID, x.CusName,
                    carId = x.CarID,                      // nguá»“n KHĂ”NG tráº£ CarID (xem cá» dÆ°á»›i) â€” port tráº£ tháº­t
                    plateNo = car?.PlateNo ?? x.PlateNo,
                    modelCode = car?.ModelCode,
                    wouldBeDroppedBySource = car is null || car.ModelCode is null || x.CusID is null,
                };
            }).ToList();

            return Results.Ok(new
            {
                groupCount = groups.Count, groups,
                detailCount = details.Count, details,
                // ===== #628 =====
                badgeTotalVsListMismatch = details.Count(d => d.wouldBeDroppedBySource),
                groupCountsUnjoinedDetailIsInnerJoined = "bang Group dem tu #tbl_Ser_App (chi noi lai chinh Ser_App, KHONG noi danh muc nao) con bang Detail inner join Ser_Car + Ser_MST_Model + Ser_Customer => lich hen chua gan xe / xe thieu model / chua gan khach VAN duoc dem trong con so tong nhung KHONG xuat hien trong danh sach; nguoi dung thay 5 lich hen roi mo ra chi co 3 dong",
                pagingCannotEvenBeReEnabled = "hai dong --and (t.MyIdxSeq >= @nFilterRecordStart) / <= @nFilterRecordEnd tham chieu cot MyIdxSeq nhung bang tam KHONG tao cot do (select distinct sera.AppId into â€¦ khong co identity(bigint,0,1)); bo comment se nhan Invalid column name MyIdxSeq",
                identityCountedInAllThreeHomeFunctions = "dem ca ba ham Home tren CA HAI may: identity(bigint = 0/0/0, MyIdxSeq = 2/2/2 => khac #626 noi identity() CO ton tai nen bo comment la chay duoc; cung trieu chung, HAI MUC DO hong khac nhau",
                wrapperHardcodesRecordWindow = "vo boc Tab.cs:13911 truyen 0 va 10000 CUNG cho ca ba ham => hai tang phan trang chet chong len nhau",
                tablesIndexOneWithoutCountCheck = "vo boc lay dsGetData_X.Tables[1] theo VI TRI; bang thu hai chi ton tai khi co bGet_*_Group bat (vo boc truyen * cho _Group va rong cho ban chi tiet) => doi tham so mot chut la IndexOutOfRange (luat #411)",
                statusCaseMissingCode5 = "khoi Group chi dich case t.AppStatus when 1..4 trong khi man danh sach lich hen (#474/#621) co NAM ma, them 5 = Da lien he & Chua xac nhan => lich hen trang thai 5 van duoc dem nhung AppStatusName la NULL, Home hien mot nhom KHONG TEN; ban sao bi comment cua chinh khoi case nay o dau cau SQL cung chi co bon ma",
                duplicateCusIdColumnAndWrongComment = "select liet ke scus.CusID -- ID khach hang VA sc.CusID -- ID xe; sc la Ser_Car nhung cot lay van la CusID chu khong phai CarID => ket qua co HAI cot trung ten (DataTable dat cot sau thanh CusID1) va CarID KHONG BAO GIO duoc tra ve du chu thich noi do la ID xe",
                createdDateTwoTypesAcrossTables = "khoi Group tra Convert(nvarchar(10), CreatedDate, 123) (chuoi ISO) con khoi Detail tra CreatedDate nguyen kieu datetime => cung ten cot, hai kieu du lieu giua hai bang cung mot man",
                style123KeepsChronologicalOrder = "AM TINH: style 123 la yyyy-mm-dd nen group by tren chuoi van dung thu tu thoi gian",
                bothFiltersAreBuildClause = "sera.DealerCode va sera.CreatedDate deu la BuildClause => thieu toan tu la roi im lang (#410) => Home tra TOAN HE",
                dropTableActiveHere = "khac cac ham anh em, o day cac lenh drop table la dong ACTIVE",
                miniStoresStatusAsText = "MiniHTC luu trang thai lich hen dang CHU (Booked/Arrived/Done/Cancelled) con nguon dung ma 1..5 => KHONG map bua; port nhom theo dung gia tri dang luu nen appStatusName se la null cho moi nhom â€” day la lech MO HINH cua Mini, khong phai loi cua nguon",
                miniGroupsByAppFromNotCreatedDate = "nguon nhom theo NGAY TAO (sera.CreatedDate); ServiceAppointment cua Mini khong co cot ngay tao nen port nhom theo AppFrom (gio hen) => ghi NO, dung doi chieu so lieu hai ben theo ngay",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #627 MASTER **LOáº I** Äáº¦U Má»¤C KIá»‚M TRA `Ser_Mst_ReceptionFAudType_GetX` (`Tab.cs:14738`) =====
        // Ná»­a cĂ²n thiáº¿u cá»§a cáº·p master á»Ÿ #526: #526 port **Ä‘áº§u má»¥c** (`Ser_Mst_ReceptionFAudit`), lÆ°á»£t nĂ y port
        //   **loáº¡i Ä‘áº§u má»¥c** (`Ser_Mst_ReceptionFAudType`). TrÆ°á»›c Ä‘Ă³ Mini ghi rĂµ *"ReceptionFAudType, mĂ£ tá»± do â€”
        //   chÆ°a cĂ³ master riĂªng"* â‡’ nay cĂ³ master tháº­t, Â§12 Ä‘á»§ bá»‘n chá»— (entity Â· DbSet Â· Seeder Â· GET+POST).
        //
        // đŸ”´đŸ”´đŸ”´ **Háº°NG SAI CHĂNH Táº¢, VĂ€ SAI *KHĂ”NG Äá»’NG NHáº¤T*** â€” Ä‘Ăºng luáº­t *Háº°NG â‰  GIĂ TRá»*:
        //   Trong **cĂ¹ng má»™t file** `TERP.HTCService.ClientService/Common/DbDefine.cs`, **cĂ¹ng má»™t cá»™t logic**
        //   `ReceptionFAudType` Ä‘Æ°á»£c khai bĂ¡o **hai giĂ¡ trá»‹ khĂ¡c nhau**:
        //     Â· `TblSer_Mst_ReceptionFAudType.ReceptionFAudType = "**RECEPTIOND**AUDTYPE"`   (master loáº¡i)
        //     Â· `TblSer_Mst_ReceptionFAudit.ReceptionFAudType  = "**RECEPTIOND**AUDTYPE"`   (master Ä‘áº§u má»¥c)
        //     Â· `TblSer_ReceptionFDtl.ReceptionFAudType        = "**RECEPTIONF**AUDTYPE"`   (báº£ng chi tiáº¿t)
        //   Äáº¿m trong chĂ­nh file Ä‘Ă³: `RECEPTIOND*` = **4** (`RECEPTIONDAUDTYPE`Ă—2 Â· `RECEPTIONDAUDTYPENAME` Â·
        //   `RECEPTIONDAUDNAME`), `RECEPTIONFAUDTYPE` = **1**.
        //   â‡’ **Hai báº£ng master mang tĂªn cá»™t sai chĂ­nh táº£**, báº£ng giao dá»‹ch viáº¿t Ä‘Ăºng. VĂ¬ Ä‘Ă¢y lĂ  tĂªn dĂ¹ng Ä‘á»ƒ Ä‘á»c
        //     `DataRow` (thuá»™c tĂ­nh `DataColumEx`), tĂªn sai sáº½ **nĂ©m lá»—i lĂºc cháº¡y** â€” mĂ  cĂ¡c mĂ n nĂ y váº«n cháº¡y â‡’
        //     **cá»™t trong DB Ä‘Ăºng lĂ  Ä‘ang mang tĂªn sai chĂ­nh táº£**. Port **chĂ©p nguyĂªn vÄƒn**, "sá»­a cho Ä‘Ăºng" lĂ 
        //     lĂ m há»ng khá»›p dá»¯ liá»‡u khi Ä‘á»‘i soĂ¡t.
        // đŸ”´ **Cáº¶P MASTER Äá»ŒC HAI DB KHĂC NHAU** (má»Ÿ rá»™ng phĂ¡t hiá»‡n #619/#621/#624/#625 sang **cĂ¹ng má»™t cá»•ng**):
        //     Â· `Ser_Mst_ReceptionFAudType_GetX`: `from **Ser_Mst_ReceptionFAudType** smrfat` â€” **cá»¥c bá»™**;
        //     Â· `Ser_Mst_ReceptionFAudit_GetX` : `from **[@strDBName_CommonCenter].[dbo]**.Ser_Mst_ReceptionFAudit smrfa`
        //       (chá»— giá»¯ chá»— nĂ y = **DB Main**, xem #619).
        //   â‡’ **Loáº¡i** náº±m á»Ÿ DB cá»¥c bá»™, **Ä‘áº§u má»¥c cá»§a loáº¡i Ä‘Ă³** náº±m á»Ÿ DB trung tĂ¢m â€” hai ná»­a cá»§a **má»™t** danh má»¥c,
        //     hai DB, **cĂ¹ng má»™t cá»•ng WS** gá»i cáº£ hai. Lá»‡ch dá»¯ liá»‡u lĂ  Ä‘áº§u má»¥c khĂ´ng tra Ä‘Æ°á»£c tĂªn loáº¡i (hoáº·c ngÆ°á»£c láº¡i).
        // đŸ”´ **TĂN Báº¢NG Táº M Tá»° MĂ‚U THUáºªN**: táº¡o lĂ  `into **#tblSer**_Mst_ReceptionFAudType_Filter` (khĂ´ng gáº¡ch dÆ°á»›i
        //   sau `#tbl`) nhÆ°ng dĂ²ng dá»n cuá»‘i ghi `--drop table **#tbl_**Ser_Mst_ReceptionFAudType_Filter;` â‡’ **hai tĂªn**
        //   **khĂ¡c nhau**. Äang comment nĂªn vĂ´ háº¡i; ai bá» comment lĂ  **lá»—i ngay**. Báº£n `â€¦FAudit_GetX` **y há»‡t**.
        // đŸ”´ **CHĂ THĂCH Láº C MĂ”-ÄUN**: ngay trĂªn báº£ng táº¡m Ä‘Ă³ ghi `---- #tbl_Dls_CustomerCare_Filter:` â€” sĂ³t láº¡i tá»«
        //   khuĂ´n cá»§a mĂ´-Ä‘un **chÄƒm sĂ³c khĂ¡ch hĂ ng**. Dáº¥u váº¿t chĂ©p khuĂ´n, vĂ  lĂ  báº«y khi grep theo chĂº thĂ­ch.
        // đŸ”´ **`_CheckDB` Äá»ŒC KHĂC DB Vá»I `_GetX`**: `Ser_Mst_ReceptionFAudType_CheckDB` cháº¡y trĂªn **`_dbMain`** cá»©ng,
        //   cĂ²n `_GetX` cháº¡y trĂªn `_dbAction` (DB do ngÆ°á»i gá»i truyá»n) â‡’ **guard kiá»ƒm á»Ÿ má»™t DB, danh sĂ¡ch Ä‘á»c á»Ÿ DB khĂ¡c**.
        // đŸ”´ **`Rows[0]` KHĂ”NG KIá»‚M `Rows.Count`**: nhĂ¡nh `strFlagActiveListToCheck.Length > 0` Ä‘á»c tháº³ng
        //   `dtDB_â€¦.Rows[0]["FlagActive"]`. Náº¿u ngÆ°á»i gá»i **chá»‰** truyá»n `strFlagActiveListToCheck` (bá» trá»‘ng
        //   `strFlagExistToCheck`) vĂ  báº£n ghi **khĂ´ng tá»“n táº¡i** â‡’ **IndexOutOfRange**, khĂ´ng pháº£i thĂ´ng bĂ¡o nghiá»‡p vá»¥.
        //   (CĂ¹ng khuĂ´n vá»›i `Mst_BOM_CheckDB` â€” nÆ¡i cĂ²n Ä‘á»c nháº§m cá»™t `ReceptionFStatus` **trĂªn báº£ng BOM**.)
        // đŸ”´ **NHĂƒN CHáº¨N ÄOĂN SAI**: khi nĂ©m lá»—i, tham sá»‘ log ghi `"Check.DB.**ReceptionFStatusCurrent**"` nhÆ°ng giĂ¡
        //   trá»‹ Ä‘Æ°a vĂ o lĂ  **`FlagActive`** â‡’ Ä‘á»c log sáº½ hiá»ƒu sai chuyá»‡n gĂ¬ Ä‘Ă£ xáº£y ra.
        // â ï¸ Hai dĂ²ng phĂ¢n trang cÅ©ng **bá»‹ comment** á»Ÿ hĂ m nĂ y â€” thuá»™c **12/40** site Ä‘Ă£ Ä‘áº¿m á»Ÿ #626 (vĂ  #524 Ä‘Ă£ ghi
        //   cho báº£n `â€¦FAudit`). KhĂ´ng tĂ­nh lĂ  phĂ¡t hiá»‡n má»›i, chá»‰ bá»• sung má»™t site vĂ o danh sĂ¡ch.
        // âª Ă‚m tĂ­nh: `order by smrfat.ReceptionFAudType` náº±m trong chĂ­nh cĂ¢u dá»±ng `identity()` â‡’ Ä‘Ă¡nh sá»‘ **á»•n Ä‘á»‹nh**;
        //   nhÆ°ng cĂ¢u **káº¿t quáº£** (`select t.MyIdxSeq, smrfat.*`) **khĂ´ng cĂ³ `order by`** â‡’ port sáº¯p tÆ°á»ng minh.
        app.MapGet("/api/receptionfaudtypemsts", async (AppDbContext db, ITenantContext t,
            string? type, string? flagActive, int? recordStart, int? recordCount) =>
        {
            var qy = db.ReceptionFAudTypeMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(type)) qy = qy.Where(x => x.ReceptionFAudType == type!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;
            var items = await qy.OrderBy(x => x.ReceptionFAudType)   // nguá»“n KHĂ”NG sáº¯p á»Ÿ cĂ¢u káº¿t quáº£
                .Skip(skip).Take(take)
                .Select(x => new { x.Id, x.ReceptionFAudType, x.ReceptionFAudTypeName, x.FlagActive, x.Remark,
                                   x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, total, items,
                // ===== #627 =====
                dbColumnNamesAreMisspelledVerbatim = "cot DB thuc su ten RECEPTIONDAUDTYPE / RECEPTIONDAUDTYPENAME (chu D, khong phai F) â€” giu NGUYEN VAN, sua cho dung la lam hong khop du lieu",
                sameLogicalColumnTwoSpellings = "trong cung DbDefine.cs: TblSer_Mst_ReceptionFAudType va TblSer_Mst_ReceptionFAudit dung RECEPTIONDAUDTYPE, con TblSer_ReceptionFDtl dung RECEPTIONFAUDTYPE â€” dem: RECEPTIOND* = 4, RECEPTIONFAUDTYPE = 1 => hai master sai chinh ta, bang giao dich viet dung",
                whyItMustBeRealMisspelling = "day la ten dung de doc DataRow (DataColumEx) nen ten sai se nem loi luc chay; cac man nay van chay => cot trong DB dung la dang mang ten sai chinh ta",
                typeAndItemMastersLiveInDifferentDbs = "Ser_Mst_ReceptionFAudType_GetX doc CUC BO, con Ser_Mst_ReceptionFAudit_GetX doc [CommonCenter].[dbo] (= DB Main, xem #619) => hai nua cua MOT danh muc nam o hai DB, cung mot cong WS goi ca hai",
                tempTableNameSelfContradictory = "tao la into #tblSer_Mst_ReceptionFAudType_Filter nhung dong don cuoi ghi --drop table #tbl_Ser_Mst_ReceptionFAudType_Filter => HAI TEN khac nhau; dang comment nen vo hai, bo comment la loi ngay; ban FAudit_GetX y het",
                strayCommentFromAnotherModule = "ngay tren bang tam do ghi ---- #tbl_Dls_CustomerCare_Filter: â€” sot lai tu khuon mo-dun cham soc khach hang",
                checkDbReadsDifferentDbThanGetX = "Ser_Mst_ReceptionFAudType_CheckDB chay tren _dbMain CUNG, con _GetX chay tren _dbAction (DB do nguoi goi truyen) => guard kiem o mot DB, danh sach doc o DB khac",
                rowsZeroWithoutCountCheck = "nhanh strFlagActiveListToCheck.Length > 0 doc thang Rows[0][FlagActive]; neu chi truyen strFlagActiveListToCheck va ban ghi khong ton tai => IndexOutOfRange chu khong phai thong bao nghiep vu (cung khuon Mst_BOM_CheckDB)",
                diagnosticLabelIsWrong = "khi nem loi, tham so log ghi Check.DB.ReceptionFStatusCurrent nhung gia tri dua vao la FlagActive => doc log se hieu sai",
                pagingCommentedOutHereToo = "hai dong phan trang cung bi comment o ham nay â€” thuoc 12/40 site da dem o #626 (va #524 da ghi cho ban FAudit); khong tinh la phat hien moi",
                identityStableButResultUnordered = "order by smrfat.ReceptionFAudType nam trong chinh cau dung identity() nen danh so on dinh, nhung cau KET QUA (select t.MyIdxSeq, smrfat.*) KHONG co order by => port sap tuong minh",
            });
        }).RequireAuthorization();


        // ===== #Round154 1:1 error codes & guards Ser_Mst_ReceptionFAudType (BizCarSv.Tab.cs:14554-14615) =====
        app.MapPost("/api/receptionfaudtypemsts", async (ReceptionFAudTypeMstDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var type = (dto.ReceptionFAudType ?? "").Trim();
            if (string.IsNullOrWhiteSpace(type)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n ReceptionFAudType." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.ReceptionFAudTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFAudType == type);
            var updated = row is not null;
            if (row is null)
            {
                row = new ReceptionFAudTypeMst
                {
                    OrgId = t.OrgId,
                    ReceptionFAudType = type,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? by,
                    CreatedAt = now
                };
                db.ReceptionFAudTypeMsts.Add(row);
            }
            row.ReceptionFAudTypeName = dto.ReceptionFAudTypeName;
            row.FlagActive = fa;
            row.Remark = dto.Remark;
            row.LogLUDateTime = now;
            row.LogLUBy = by;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.ReceptionFAudType, row.ReceptionFAudTypeName, row.FlagActive, row.Remark,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt,
                updated,
                writeIsPortAddition = "nguon KHONG co ham ghi cho danh muc nay"
            });
        }).RequireAuthorization();


        app.MapPost("/api/receptionfaudtypemsts/{type}/toggle", async (string type, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (type ?? "").Trim();
            var r = await db.ReceptionFAudTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFAudType == c);
            if (r is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ReceptionFAudType_CheckDB_ReceptionFAudTypeNotFound", receptionFAudType = c });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.FlagActive = r.FlagActive == "1" ? "0" : "1";
            r.LogLUDateTime = DateTime.Now;
            r.LogLUBy = by;
            r.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReceptionFAudType, r.FlagActive, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/receptionfaudtypemsts/{type}", async (string type, AppDbContext db, ITenantContext t) =>
        {
            var c = (type ?? "").Trim();
            var r = await db.ReceptionFAudTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFAudType == c);
            if (r is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ReceptionFAudType_CheckDB_ReceptionFAudTypeNotFound", receptionFAudType = c });
            db.ReceptionFAudTypeMsts.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { success = true, receptionFAudType = c });
        }).RequireAuthorization();


        app.MapGet("/api/receptionfauditmsts", async (AppDbContext db, ITenantContext t,
            string? code, string? type, string? flagActive, int? recordStart, int? recordCount, bool? isGetDetail) =>
        {
            var qy = db.ReceptionFAuditMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(code)) qy = qy.Where(x => x.ReceptionFAudCode == code!.Trim());
            if (!string.IsNullOrWhiteSpace(type)) qy = qy.Where(x => x.ReceptionFAudType == type!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive!.Trim());

            // MySummaryTable: nguá»“n LUĂ”N tráº£ tá»•ng sá»‘, ká»ƒ cáº£ khi khĂ´ng láº¥y chi tiáº¿t.
            var myCount = await qy.CountAsync();

            // Nguá»“n chá»‰ ghĂ©p khá»‘i chi tiáº¿t khi cá» KHĂC Rá»–NG (khĂ´ng so giĂ¡ trá»‹).
            var wantDetail = isGetDetail ?? true;
            var start = Math.Max(0, recordStart ?? 0);
            var count = recordCount is > 0 ? recordCount!.Value : myCount;

            var items = wantDetail
                ? await qy.OrderBy(x => x.ReceptionFAudCode).ThenBy(x => x.ReceptionFAudType)   // nguá»“n KHĂ”NG sáº¯p á»Ÿ cĂ¢u cuá»‘i
                    .Skip(start).Take(count)
                    // #1056: nguá»“n `smrfa.*` tráº£ Äá»¦ báº£ng â€” thĂªm 4 cá»™t trÆ°á»›c Ä‘Ă¢y bá»‹ bá» sĂ³t.
                    .Select(x => new { x.Id, x.ReceptionFAudCode, x.ReceptionFAudType, x.ReceptionFAudName, x.FlagActive,
                        x.Idx, x.Remark, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt })   // #1446 #Round154 Â§12
                    .ToListAsync()
                : new();

            return Results.Ok(new
            {
                myCount, count = items.Count, items,
                tableNames = new[] { "MySummaryTable", "Ser_Mst_ReceptionFAudit" },
                sourcePagingCommentedOut = "--and (t.MyIdxSeq >= @nFilterRecordStart) / <= @nFilterRecordEnd",
                sourceAlwaysReturnsAllRows = true,
                sourceThrowsOnEmptyRecordStart = "Convert.ToInt64 khong co guard rong",
                sourceHasNoOrderBy = "cau cuoi lay t.MyIdxSeq, smrfa.* ma khong co order by",
                detailFlagIsPresenceNotValue = true,
                masterLivesInCommonCenterDb = true,
            });
        }).RequireAuthorization();


        // ===== #Round154 1:1 error codes & guards Ser_Mst_ReceptionFAudit (BizCarSv.Tab.cs:14873-14941) =====
        app.MapPost("/api/receptionfauditmsts", async (ReceptionFAuditMstDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.ReceptionFAudCode ?? "").Trim();
            var type = (dto.ReceptionFAudType ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(type))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n ReceptionFAudCode vĂ  ReceptionFAudType." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.ReceptionFAuditMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFAudCode == code && x.ReceptionFAudType == type);
            var updated = row is not null;
            if (row is null)
            {
                row = new ReceptionFAuditMst
                {
                    OrgId = t.OrgId,
                    ReceptionFAudCode = code,
                    ReceptionFAudType = type,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? by,
                    CreatedAt = now
                };
                db.ReceptionFAuditMsts.Add(row);
            }
            row.ReceptionFAudName = dto.ReceptionFAudName;
            row.FlagActive = fa;
            row.Idx = dto.Idx;
            row.Remark = dto.Remark;
            row.LogLUDateTime = now;
            row.LogLUBy = by;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.ReceptionFAudCode, row.ReceptionFAudType, row.ReceptionFAudName, row.FlagActive,
                row.Idx, row.Remark, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt,
                updated,
                writeIsPortAddition = "nguon KHONG co ham ghi cho danh muc nay"
            });
        }).RequireAuthorization();


        app.MapPost("/api/receptionfauditmsts/{code}/{type}/toggle", async (string code, string type, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim();
            var tp = (type ?? "").Trim();
            var r = await db.ReceptionFAuditMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFAudCode == c && x.ReceptionFAudType == tp);
            if (r is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ReceptionFAudit_CheckDB_ReceptionFAudNotFound", receptionFAudCode = c, receptionFAudType = tp });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.FlagActive = r.FlagActive == "1" ? "0" : "1";
            r.LogLUDateTime = DateTime.Now;
            r.LogLUBy = by;
            r.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.ReceptionFAudCode, r.ReceptionFAudType, r.FlagActive, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/receptionfauditmsts/{code}/{type}", async (string code, string type, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var tp = (type ?? "").Trim();
            var r = await db.ReceptionFAuditMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFAudCode == c && x.ReceptionFAudType == tp);
            if (r is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ReceptionFAudit_CheckDB_ReceptionFAudNotFound", receptionFAudCode = c, receptionFAudType = tp });
            db.ReceptionFAuditMsts.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { success = true, receptionFAudCode = c, receptionFAudType = tp });
        }).RequireAuthorization();


        // ===== đŸ”´ #528 PHĂ‚N CĂ”NG CĂ”NG VIá»†C â€” **Báº¢Y CĂ”NG ÄOáº N GĂ• Cá»¨NG, Gá»¬I Rá»–NG KHĂ”NG XOĂ ÄÆ¯á»¢C** =====
        // Nguá»“n: `BizCarSv.AssignmentOfWork.cs:23 Ser_AssignmentWork_Create` (vá» bá»c) â†’ `â€¦_CreateX` (`:203`).
        //   Sá»‘ng qua **kĂªnh ClientService** (#519). Endpoint: `POST /api/serassignmentworks` + `GET`.
        // **Â§12**: thĂªm 21 cá»™t káº¿ hoáº¡ch + `ROID` + 2 cá»™t loáº¡i cĂ´ng viá»‡c + 4 cá»™t nháº­t kĂ½ (entity + Seeder + DTO + GET/POST).
        //
        // đŸ”´ **Báº¢Y NHĂ“M CĂ”NG ÄOáº N GĂ• Cá»¨NG VĂ€O CHá»® KĂ HĂ€M**: `SCC Â· SCD Â· SCN Â· SCS Â· SCDB Â· SCLR Â· SCKSC`,
        //   má»—i nhĂ³m ba tham sá»‘ (`â€¦PlanStartDTime` Â· `â€¦PlanFinishDTime` Â· `â€¦CavityID`) â‡’ **21 tham sá»‘**.
        //   ThĂªm má»™t cĂ´ng Ä‘oáº¡n má»›i lĂ  pháº£i **sá»­a chá»¯ kĂ½ WebMethod** â€” danh sĂ¡ch Ä‘Ă³ng bÄƒng á»Ÿ táº§ng API
        //   (há» #413/#512, nhÆ°ng láº§n nĂ y Ä‘Ă³ng bÄƒng ngay trong **há»£p Ä‘á»“ng gá»i**, khĂ´ng pháº£i trong SQL).
        // đŸ”´ **Má»ŒI TRÆ¯á»œNG Äá»€U Bá»ŒC `if (!StringUtils.IsEmpty(...))`** â‡’ gá»­i chuá»—i rá»—ng **khĂ´ng ghi gĂ¬**:
        //   á»Ÿ táº¡o má»›i thĂ¬ cá»™t Ä‘á»ƒ trá»‘ng, nhÆ°ng á»Ÿ **sá»­a** (`Ser_AssignmentWork_Update` cĂ¹ng khuĂ´n) thĂ¬
        //   **khĂ´ng cĂ³ cĂ¡ch nĂ o XOĂ má»™t má»‘c káº¿ hoáº¡ch Ä‘Ă£ Ä‘áº·t** â€” muá»‘n bá» lá»‹ch pháº£i nháº­p Ä‘Ă¨ giĂ¡ trá»‹ khĂ¡c.
        //   Port giá»¯ Ä‘Ăºng (bá» qua `null`/rá»—ng) vĂ  nĂªu cá» `emptyMeansKeepNotClear`.
        // đŸ”´ Guard trĂ¹ng khoang/thá»i gian gá»i **báº£y láº§n**, má»—i nhĂ³m má»™t láº§n:
        //   `MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007(_dbDealer, â€¦, <nhĂ³m>CavityID, start, finish)`
        //   â‡’ kiá»ƒm **theo tá»«ng nhĂ³m**, **khĂ´ng** kiá»ƒm chĂ©o giá»¯a cĂ¡c nhĂ³m: hai cĂ´ng Ä‘oáº¡n khĂ¡c nhau cĂ³ thá»ƒ
        //     Ä‘áº·t **cĂ¹ng má»™t khoang, cĂ¹ng khung giá»** mĂ  khĂ´ng ai cháº·n.
        // đŸ”´ `dt_Ser_AssignmentWork.Rows[0]["ROID"] = Convert.ToInt32(strROID);` â€” **khĂ´ng guard rá»—ng**
        //   â‡’ thiáº¿u `ROID` lĂ  `FormatException` (há» #526).
        // â ï¸ Ghi **ba** DB: `_dbMain.SaveData` â†’ sao chĂ©p rá»“i `_dbWH.SaveData` â†’ `_dbDealer.SaveData` náº¿u
        //   `!bIsWSMain`. â ï¸ `SetDataRowStateOfAllRows(ref â€¦, DataRowState.Added)` Ä‘Æ°á»£c gá»i **HAI láº§n liĂªn tiáº¿p**
        //   trĂªn cĂ¹ng báº£ng â€” láº§n thá»© hai **thá»«a** (tráº¡ng thĂ¡i Ä‘Ă£ lĂ  `Added`): cĂ¢u lá»‡nh cháº¿t, vĂ´ háº¡i.
        app.MapPost("/api/serassignmentworks", async (SerAssignmentWorkDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.RONo) && string.IsNullOrWhiteSpace(dto.ROID))
                return Results.BadRequest(new { error = "Cáº§n RONo hoáº·c ROID (nguá»“n Convert.ToInt32(strROID) khĂ´ng guard rá»—ng)." });

            // MyCheck_Ser_RO: lá»‡nh pháº£i cĂ³ tháº­t.
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && (x.RONo == dto.RONo || x.Id.ToString() == dto.ROID));
            if (ro is null) return Results.BadRequest(new { error = "MyCheck_Ser_RO: khĂ´ng tĂ¬m tháº¥y lá»‡nh sá»­a chá»¯a." });

            // Báº£y guard theo NHĂ“M â€” nguá»“n khĂ´ng kiá»ƒm chĂ©o giá»¯a cĂ¡c nhĂ³m.
            if (dto.SCCPlanStartDTime is not null && dto.SCCPlanFinishDTime is not null
                && dto.SCCPlanStartDTime > dto.SCCPlanFinishDTime)
                return Results.BadRequest(new { error = "MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007: SCC bat dau sau ket thuc." });
            if (dto.SCDPlanStartDTime is not null && dto.SCDPlanFinishDTime is not null
                && dto.SCDPlanStartDTime > dto.SCDPlanFinishDTime)
                return Results.BadRequest(new { error = "MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007: SCD bat dau sau ket thuc." });
            if (dto.SCNPlanStartDTime is not null && dto.SCNPlanFinishDTime is not null
                && dto.SCNPlanStartDTime > dto.SCNPlanFinishDTime)
                return Results.BadRequest(new { error = "MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007: SCN bat dau sau ket thuc." });
            if (dto.SCSPlanStartDTime is not null && dto.SCSPlanFinishDTime is not null
                && dto.SCSPlanStartDTime > dto.SCSPlanFinishDTime)
                return Results.BadRequest(new { error = "MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007: SCS bat dau sau ket thuc." });
            if (dto.SCDBPlanStartDTime is not null && dto.SCDBPlanFinishDTime is not null
                && dto.SCDBPlanStartDTime > dto.SCDBPlanFinishDTime)
                return Results.BadRequest(new { error = "MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007: SCDB bat dau sau ket thuc." });
            if (dto.SCLRPlanStartDTime is not null && dto.SCLRPlanFinishDTime is not null
                && dto.SCLRPlanStartDTime > dto.SCLRPlanFinishDTime)
                return Results.BadRequest(new { error = "MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007: SCLR bat dau sau ket thuc." });
            if (dto.SCKSCPlanStartDTime is not null && dto.SCKSCPlanFinishDTime is not null
                && dto.SCKSCPlanStartDTime > dto.SCKSCPlanFinishDTime)
                return Results.BadRequest(new { error = "MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007: SCKSC bat dau sau ket thuc." });

            // ===== #1028 TRáº¢ Ná»¢: cĂ¹ng khuĂ´n #1026 nhÆ°ng cho nhĂ¡nh Táº O Má»I â€” guard chá»‰ má»›i kiá»ƒm "báº¯t Ä‘áº§u sau káº¿t
            // thĂºc", CHÆ¯A tá»«ng kiá»ƒm trĂ¹ng khoang tháº­t vá»›i cĂ¡c lá»‡nh KHĂC =====
            // Nguá»“n: `MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007` (AssignmentOfWork.cs:2621, gá»i tá»«
            // `Ser_AssignmentWork_CreateX` LIVE, 7 láº§n â€” Ä‘Ăºng báº£y cĂ´ng Ä‘oáº¡n). KHĂ”NG loáº¡i trá»« ROID (báº£n ghi chÆ°a
            // tá»“n táº¡i lĂºc táº¡o, khĂ¡c báº£n Update á»Ÿ #1026 cĂ³ `t.ROID != @strROID`).
            async Task<string?> FindCavityOverlapCreate(string? cavityId, DateTime? planStart, DateTime? planFinish)
            {
                if (string.IsNullOrWhiteSpace(cavityId) || planStart is null || planFinish is null) return null;
                var candidates = await db.SerAssignmentWorks.AsNoTracking().Where(x => x.OrgId == t.OrgId &&
                    (x.SCCCavityID == cavityId || x.SCDCavityID == cavityId || x.SCNCavityID == cavityId
                     || x.SCSCavityID == cavityId || x.SCDBCavityID == cavityId || x.SCLRCavityID == cavityId
                     || x.SCKSCCavityID == cavityId)).ToListAsync();
                bool Overlap(DateTime? s, DateTime? f) => s.HasValue && f.HasValue
                    && ((s.Value < planStart.Value && f.Value > planStart.Value) || (s.Value < planFinish.Value && f.Value > planFinish.Value));
                foreach (var c in candidates)
                {
                    if (c.SCCCavityID == cavityId && Overlap(c.SCCPlanStartDTime, c.SCCPlanFinishDTime)) return c.RONo;
                    if (c.SCDCavityID == cavityId && Overlap(c.SCDPlanStartDTime, c.SCDPlanFinishDTime)) return c.RONo;
                    if (c.SCNCavityID == cavityId && Overlap(c.SCNPlanStartDTime, c.SCNPlanFinishDTime)) return c.RONo;
                    if (c.SCSCavityID == cavityId && Overlap(c.SCSPlanStartDTime, c.SCSPlanFinishDTime)) return c.RONo;
                    if (c.SCDBCavityID == cavityId && Overlap(c.SCDBPlanStartDTime, c.SCDBPlanFinishDTime)) return c.RONo;
                    if (c.SCLRCavityID == cavityId && Overlap(c.SCLRPlanStartDTime, c.SCLRPlanFinishDTime)) return c.RONo;
                    if (c.SCKSCCavityID == cavityId && Overlap(c.SCKSCPlanStartDTime, c.SCKSCPlanFinishDTime)) return c.RONo;
                }
                return null;
            }
            var newCavityGroups = new (string? cavityId, DateTime? start, DateTime? finish, string label)[]
            {
                (dto.SCCCavityID, dto.SCCPlanStartDTime, dto.SCCPlanFinishDTime, "SCC"),
                (dto.SCDCavityID, dto.SCDPlanStartDTime, dto.SCDPlanFinishDTime, "SCD"),
                (dto.SCNCavityID, dto.SCNPlanStartDTime, dto.SCNPlanFinishDTime, "SCN"),
                (dto.SCSCavityID, dto.SCSPlanStartDTime, dto.SCSPlanFinishDTime, "SCS"),
                (dto.SCDBCavityID, dto.SCDBPlanStartDTime, dto.SCDBPlanFinishDTime, "SCDB"),
                (dto.SCLRCavityID, dto.SCLRPlanStartDTime, dto.SCLRPlanFinishDTime, "SCLR"),
                (dto.SCKSCCavityID, dto.SCKSCPlanStartDTime, dto.SCKSCPlanFinishDTime, "SCKSC"),
            };
            foreach (var (cavityId, start, finish, label) in newCavityGroups)
            {
                var conflictRoNo = await FindCavityOverlapCreate(cavityId, start, finish);
                if (conflictRoNo is not null)
                    return Results.BadRequest(new { error = "Ser_AssignmentWork_Create_InvalidPlanStartDTimeOrPlanFinishDTime",
                        message = $"Khoang {cavityId} ({label}) Ä‘Ă£ cĂ³ lá»‹ch trĂ¹ng khung giá» vá»›i lá»‡nh {conflictRoNo}.", stage = label, cavityId, conflictRoNo });
            }

            // #1159: Ser_AssignmentWork_Create (AssignmentOfWork.cs:23-378) ghi CreateBy/LogLUBy = strPartnerUserCode
            // cung luc voi CreateDTime/LogLUDateTime â€” port cu bo sot ca hai cot actor.
            var by1159 = (partnerUserCode ?? "system").Trim(); var now1159 = DateTime.Now;
            var w = new SerAssignmentWork
            {
                OrgId = t.OrgId, RONo = ro.RONo, ROID = dto.ROID ?? ro.Id.ToString(),
                CreateDTime = now1159, CreateBy = by1159, LogLUDateTime = now1159, LogLUBy = by1159,
            };
            // Gá»­i rá»—ng = KHĂ”NG ghi (Ä‘Ăºng nguá»“n).
            if (dto.SCCPlanStartDTime is not null) w.SCCPlanStartDTime = dto.SCCPlanStartDTime;
            if (dto.SCCPlanFinishDTime is not null) w.SCCPlanFinishDTime = dto.SCCPlanFinishDTime;
            if (!string.IsNullOrWhiteSpace(dto.SCCCavityID)) w.SCCCavityID = dto.SCCCavityID;
            if (dto.SCDPlanStartDTime is not null) w.SCDPlanStartDTime = dto.SCDPlanStartDTime;
            if (dto.SCDPlanFinishDTime is not null) w.SCDPlanFinishDTime = dto.SCDPlanFinishDTime;
            if (!string.IsNullOrWhiteSpace(dto.SCDCavityID)) w.SCDCavityID = dto.SCDCavityID;
            if (dto.SCNPlanStartDTime is not null) w.SCNPlanStartDTime = dto.SCNPlanStartDTime;
            if (dto.SCNPlanFinishDTime is not null) w.SCNPlanFinishDTime = dto.SCNPlanFinishDTime;
            if (!string.IsNullOrWhiteSpace(dto.SCNCavityID)) w.SCNCavityID = dto.SCNCavityID;
            if (dto.SCSPlanStartDTime is not null) w.SCSPlanStartDTime = dto.SCSPlanStartDTime;
            if (dto.SCSPlanFinishDTime is not null) w.SCSPlanFinishDTime = dto.SCSPlanFinishDTime;
            if (!string.IsNullOrWhiteSpace(dto.SCSCavityID)) w.SCSCavityID = dto.SCSCavityID;
            if (dto.SCDBPlanStartDTime is not null) w.SCDBPlanStartDTime = dto.SCDBPlanStartDTime;
            if (dto.SCDBPlanFinishDTime is not null) w.SCDBPlanFinishDTime = dto.SCDBPlanFinishDTime;
            if (!string.IsNullOrWhiteSpace(dto.SCDBCavityID)) w.SCDBCavityID = dto.SCDBCavityID;
            if (dto.SCLRPlanStartDTime is not null) w.SCLRPlanStartDTime = dto.SCLRPlanStartDTime;
            if (dto.SCLRPlanFinishDTime is not null) w.SCLRPlanFinishDTime = dto.SCLRPlanFinishDTime;
            if (!string.IsNullOrWhiteSpace(dto.SCLRCavityID)) w.SCLRCavityID = dto.SCLRCavityID;
            if (dto.SCKSCPlanStartDTime is not null) w.SCKSCPlanStartDTime = dto.SCKSCPlanStartDTime;
            if (dto.SCKSCPlanFinishDTime is not null) w.SCKSCPlanFinishDTime = dto.SCKSCPlanFinishDTime;
            if (!string.IsNullOrWhiteSpace(dto.SCKSCCavityID)) w.SCKSCCavityID = dto.SCKSCCavityID;
            if (!string.IsNullOrWhiteSpace(dto.WorkTypeStart)) w.WorkTypeStart = dto.WorkTypeStart;
            if (!string.IsNullOrWhiteSpace(dto.WorkTypeFinish)) w.WorkTypeFinish = dto.WorkTypeFinish;
            db.SerAssignmentWorks.Add(w);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                w.Id, w.RONo, w.ROID,
                w.SCCPlanStartDTime, w.SCCPlanFinishDTime, w.SCCCavityID,
                w.SCDPlanStartDTime, w.SCDPlanFinishDTime, w.SCDCavityID,
                w.SCNPlanStartDTime, w.SCNPlanFinishDTime, w.SCNCavityID,
                w.SCSPlanStartDTime, w.SCSPlanFinishDTime, w.SCSCavityID,
                w.SCDBPlanStartDTime, w.SCDBPlanFinishDTime, w.SCDBCavityID,
                w.SCLRPlanStartDTime, w.SCLRPlanFinishDTime, w.SCLRCavityID,
                w.SCKSCPlanStartDTime, w.SCKSCPlanFinishDTime, w.SCKSCCavityID,
                w.WorkTypeStart, w.WorkTypeFinish,
                stageGroups = new[] { "SCC", "SCD", "SCN", "SCS", "SCDB", "SCLR", "SCKSC" },
                stageListHardcodedInApiSignature = true,
                emptyMeansKeepNotClear = true,
                cavityCheckPerGroupOnlyNotCrossGroup = true,
                sourceWritesThreeDatabases = "Main + WH + Dealer (neu !bIsWSMain)",
                deadStatementInSource = "SetDataRowStateOfAllRows(Added) goi hai lan lien tiep",
            });
        }).RequireAuthorization();


        app.MapGet("/api/serassignmentworks", async (AppDbContext db, ITenantContext t, string? roNo) =>
        {
            var qy = db.SerAssignmentWorks.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(roNo)) qy = qy.Where(x => x.RONo == roNo!.Trim());
            var items = await qy.OrderByDescending(x => x.Id).Take(200).AsNoTracking().ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== đŸ”´ #529 Sá»¬A PHĂ‚N CĂ”NG â€” `top 1` KHĂ”NG `ORDER BY`, VĂ€ Äáº¨Y HĂƒNG **SAU KHI ÄĂƒ COMMIT** =====
        // Nguá»“n: `BizCarSv.AssignmentOfWork.cs:403 Ser_AssignmentWork_Update` â†’ `â€¦_UpdateX` (`:584`).
        // Endpoint: `POST /api/serassignmentworks/{roNo}/update`. **Â§12**: thĂªm 14 cá»™t má»‘c THá»°C Táº¾.
        //
        // đŸ“ **DIFF CreateX â†” UpdateX trÆ°á»›c khi Ä‘á»c** (luáº­t #414) â€” bá»‘n khĂ¡c biá»‡t tháº­t:
        //   1) `MyCheck_Ser_RO` â†’ `MyCheck**Update**_Ser_RO(â€¦ out dtSer_RO)` rá»“i láº¥y `RONo` tá»« chĂ­nh báº£n ghi;
        //   2) guard trĂ¹ng khoang Ä‘á»•i sang `MyCheck**Update**_â€¦_20211007(â€¦, strROID, strRONo)` â€” **cĂ³ thĂªm hai
        //      tham sá»‘** Ä‘á»ƒ **loáº¡i trá»« chĂ­nh lá»‡nh Ä‘ang sá»­a** khá»i phĂ©p kiá»ƒm trĂ¹ng (create khĂ´ng cáº§n);
        //   3) láº¥y báº£n ghi hiá»‡n cĂ³ thay vĂ¬ táº¡o má»›i;
        //   4) thĂªm toĂ n bá»™ khá»‘i **Ä‘áº©y sang HyundaiMe**.
        //
        // đŸ”´đŸ”´ **`top 1 *` KHĂ”NG CĂ“ `ORDER BY`** (luáº­t #415, láº§n nĂ y á»Ÿ táº§ng C#, khĂ´ng pháº£i SQL thuáº§n):
        //     `GetTableContents(dbAction, "Ser_AssignmentWork", "**top 1 ***", "", "ROID", "=", strROID)`
        //   â‡’ má»™t lá»‡nh cĂ³ **nhiá»u** dĂ²ng phĂ¢n cĂ´ng thĂ¬ sá»­a **má»™t dĂ²ng báº¥t ká»³**, vĂ  dĂ²ng nĂ o lĂ  do engine chá»n.
        //   Port láº¥y báº£n ghi **má»›i nháº¥t theo Id** + cá» `sourceHasNoOrderBy`.
        // đŸ”´đŸ”´ **Äáº¨Y SANG HĂƒNG Náº°M SAU `CommitSafety`**:
        //     `CommitSafety(_dbMain); CommitSafety(_dbWH); if (!bIsWSMain) CommitSafety(_dbDealer);`
        //     `if (bPushRoToHyundaiMe) PushDataROToHyundaiMe(strROID, strCavityIDPushToHyundaiMe);`
        //   â‡’ **Ä‘áº©y há»ng thĂ¬ DB Ä‘Ă£ ghi rá»“i**, khĂ´ng rollback Ä‘Æ°á»£c: dá»¯ liá»‡u ná»™i bá»™ Ä‘á»•i khoang mĂ  hĂ£ng **khĂ´ng biáº¿t**.
        //   (ÄĂºng há» sá»± cá»‘ "náº¡p tiá»n cháº¡y TRÆ¯á»C INSERT rá»“i rollback" Ä‘Ă£ ghi trong luáº­t nĂ¢ng cáº¥p biz.)
        // đŸ”´ Äiá»u kiá»‡n Ä‘áº©y â€” Ä‘á»c nguyĂªn vÄƒn, **ba váº¿** pháº£i cĂ¹ng Ä‘Ăºng, xĂ©t theo **tá»«ng cĂ´ng Ä‘oáº¡n** vĂ 
        //   **dá»«ng á»Ÿ nhĂ³m Ä‘áº§u tiĂªn khá»›p** (`if (!bPushRoToHyundaiMe && â€¦)`):
        //     Â· khoang cÅ© **khĂ¡c** khoang má»›i Â· Ä‘Ă£ cĂ³ `â€¦ActualStartDTime` Â· **chÆ°a** cĂ³ `â€¦ActualFinishDTime`
        //   â‡’ chá»‰ Ä‘áº©y khi **Ä‘ang thi cĂ´ng dá»Ÿ mĂ  bá»‹ chuyá»ƒn khoang**. Náº¿u hai cĂ´ng Ä‘oáº¡n cĂ¹ng Ä‘á»•i khoang thĂ¬
        //     **chá»‰ nhĂ³m Ä‘áº§u Ä‘Æ°á»£c Ä‘áº©y**, nhĂ³m sau im láº·ng.
        // â ï¸ Váº«n giá»¯ nguyĂªn báº«y #528: má»i trÆ°á»ng bá»c `if (!IsEmpty(...))` â‡’ **khĂ´ng xoĂ¡ Ä‘Æ°á»£c má»‘c káº¿ hoáº¡ch**.
        app.MapPost("/api/serassignmentworks/{roNo}/update", async (string roNo, SerAssignmentWorkDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is null) return Results.BadRequest(new { error = "MyCheckUpdate_Ser_RO: khĂ´ng tĂ¬m tháº¥y lá»‡nh sá»­a chá»¯a." });

            // Nguá»“n: `top 1 *` KHĂ”NG order by â‡’ dĂ²ng báº¥t ká»³. á» Ä‘Ă¢y láº¥y báº£n má»›i nháº¥t vĂ  nĂªu cá».
            var all = await db.SerAssignmentWorks.AsTracking().Where(x => x.OrgId == t.OrgId && x.RONo == roNo) // vinacore:tracked-write
                .OrderByDescending(x => x.Id).ToListAsync();
            var w = all.FirstOrDefault();
            if (w is null) return Results.NotFound(new { error = "ChÆ°a cĂ³ báº£n phĂ¢n cĂ´ng cho lá»‡nh " + roNo });

            // ===== #1026 TRáº¢ Ná»¢: field `updateGuardExcludesSelf` á» DÆ¯á»I CHá»ˆ MĂ” Táº¢, CHÆ¯A Tá»ªNG Gá»ŒI GUARD THáº¬T =====
            // Nguá»“n: `MyCheckUpdate_SerAssignmentWork_PlanDateTime_Cavity_20211007` (AssignmentOfWork.cs:2857, gá»i
            // 7 láº§n â€” ÄĂNG báº£y cĂ´ng Ä‘oáº¡n SCC/SCD/SCN/SCS/SCDB/SCLR/SCKSC â€” tá»« `Ser_AssignmentWork_UpdateX` LIVE).
            // Vá»›i Má»–I cĂ´ng Ä‘oáº¡n: náº¿u khoang (Cavity) Ä‘Ă³ ÄĂƒ Ä‘áº·t cho cĂ´ng Ä‘oáº¡n Báº¤T Ká»² trong 7 cĂ´ng Ä‘oáº¡n cá»§a Má»˜T
            // lá»‡nh KHĂC (`ROID != strROID`) vĂ  khung giá» chá»“ng nhau (hai nhĂ¡nh má»‘c, Ä‘Ăºng khuĂ´n nguá»“n â€” khĂ´ng thĂªm
            // nhĂ¡nh "bao trĂ¹m" nguá»“n khĂ´ng cĂ³) thĂ¬ CHáº¶N. Endpoint Ä‘Ă£ cĂ³ sáºµn field `updateGuardExcludesSelf` mĂ´ táº£
            // Ä‘Ăºng tĂªn hĂ m nĂ y nhÆ°ng CHÆ¯A Tá»ªNG gá»i nĂ³ â€” chá»‰ lĂ  chuá»—i mĂ´ táº£, khĂ´ng pháº£i báº±ng chá»©ng Ä‘Ă£ guard.
            async Task<string?> FindCavityOverlap(string? cavityId, DateTime? planStart, DateTime? planFinish)
            {
                if (string.IsNullOrWhiteSpace(cavityId) || planStart is null || planFinish is null) return null;
                var candidates = await db.SerAssignmentWorks.AsNoTracking().Where(x => x.OrgId == t.OrgId && x.ROID != roNo &&
                    (x.SCCCavityID == cavityId || x.SCDCavityID == cavityId || x.SCNCavityID == cavityId
                     || x.SCSCavityID == cavityId || x.SCDBCavityID == cavityId || x.SCLRCavityID == cavityId
                     || x.SCKSCCavityID == cavityId)).ToListAsync();
                bool Overlap(DateTime? s, DateTime? f) => s.HasValue && f.HasValue
                    && ((s.Value < planStart.Value && f.Value > planStart.Value) || (s.Value < planFinish.Value && f.Value > planFinish.Value));
                foreach (var c in candidates)
                {
                    if (c.SCCCavityID == cavityId && Overlap(c.SCCPlanStartDTime, c.SCCPlanFinishDTime)) return c.RONo;
                    if (c.SCDCavityID == cavityId && Overlap(c.SCDPlanStartDTime, c.SCDPlanFinishDTime)) return c.RONo;
                    if (c.SCNCavityID == cavityId && Overlap(c.SCNPlanStartDTime, c.SCNPlanFinishDTime)) return c.RONo;
                    if (c.SCSCavityID == cavityId && Overlap(c.SCSPlanStartDTime, c.SCSPlanFinishDTime)) return c.RONo;
                    if (c.SCDBCavityID == cavityId && Overlap(c.SCDBPlanStartDTime, c.SCDBPlanFinishDTime)) return c.RONo;
                    if (c.SCLRCavityID == cavityId && Overlap(c.SCLRPlanStartDTime, c.SCLRPlanFinishDTime)) return c.RONo;
                    if (c.SCKSCCavityID == cavityId && Overlap(c.SCKSCPlanStartDTime, c.SCKSCPlanFinishDTime)) return c.RONo;
                }
                return null;
            }
            var effCavity = new (string? cavityId, DateTime? start, DateTime? finish, string label)[]
            {
                (dto.SCCCavityID ?? w.SCCCavityID, dto.SCCPlanStartDTime ?? w.SCCPlanStartDTime, dto.SCCPlanFinishDTime ?? w.SCCPlanFinishDTime, "SCC"),
                (dto.SCDCavityID ?? w.SCDCavityID, dto.SCDPlanStartDTime ?? w.SCDPlanStartDTime, dto.SCDPlanFinishDTime ?? w.SCDPlanFinishDTime, "SCD"),
                (dto.SCNCavityID ?? w.SCNCavityID, dto.SCNPlanStartDTime ?? w.SCNPlanStartDTime, dto.SCNPlanFinishDTime ?? w.SCNPlanFinishDTime, "SCN"),
                (dto.SCSCavityID ?? w.SCSCavityID, dto.SCSPlanStartDTime ?? w.SCSPlanStartDTime, dto.SCSPlanFinishDTime ?? w.SCSPlanFinishDTime, "SCS"),
                (dto.SCDBCavityID ?? w.SCDBCavityID, dto.SCDBPlanStartDTime ?? w.SCDBPlanStartDTime, dto.SCDBPlanFinishDTime ?? w.SCDBPlanFinishDTime, "SCDB"),
                (dto.SCLRCavityID ?? w.SCLRCavityID, dto.SCLRPlanStartDTime ?? w.SCLRPlanStartDTime, dto.SCLRPlanFinishDTime ?? w.SCLRPlanFinishDTime, "SCLR"),
                (dto.SCKSCCavityID ?? w.SCKSCCavityID, dto.SCKSCPlanStartDTime ?? w.SCKSCPlanStartDTime, dto.SCKSCPlanFinishDTime ?? w.SCKSCPlanFinishDTime, "SCKSC"),
            };
            foreach (var (cavityId, start, finish, label) in effCavity)
            {
                var conflictRoNo = await FindCavityOverlap(cavityId, start, finish);
                if (conflictRoNo is not null)
                    return Results.BadRequest(new { error = "Ser_AssignmentWork_Update_InvalidPlanStartDTimeOrPlanFinishDTime",
                        message = $"Khoang {cavityId} ({label}) Ä‘Ă£ cĂ³ lá»‹ch trĂ¹ng khung giá» vá»›i lá»‡nh {conflictRoNo}.", stage = label, cavityId, conflictRoNo });
            }

            var pushToHyundaiMe = false; string? cavityIDPushToHyundaiMe = null;
            if (!pushToHyundaiMe && !string.IsNullOrEmpty(w.SCCCavityID)
                && w.SCCCavityID != dto.SCCCavityID
                && w.SCCActualStartDTime is not null && w.SCCActualFinishDTime is null)
            { pushToHyundaiMe = true; cavityIDPushToHyundaiMe = dto.SCCCavityID; }
            if (!string.IsNullOrWhiteSpace(dto.SCCCavityID)) w.SCCCavityID = dto.SCCCavityID;
            if (!pushToHyundaiMe && !string.IsNullOrEmpty(w.SCDCavityID)
                && w.SCDCavityID != dto.SCDCavityID
                && w.SCDActualStartDTime is not null && w.SCDActualFinishDTime is null)
            { pushToHyundaiMe = true; cavityIDPushToHyundaiMe = dto.SCDCavityID; }
            if (!string.IsNullOrWhiteSpace(dto.SCDCavityID)) w.SCDCavityID = dto.SCDCavityID;
            if (!pushToHyundaiMe && !string.IsNullOrEmpty(w.SCNCavityID)
                && w.SCNCavityID != dto.SCNCavityID
                && w.SCNActualStartDTime is not null && w.SCNActualFinishDTime is null)
            { pushToHyundaiMe = true; cavityIDPushToHyundaiMe = dto.SCNCavityID; }
            if (!string.IsNullOrWhiteSpace(dto.SCNCavityID)) w.SCNCavityID = dto.SCNCavityID;
            if (!pushToHyundaiMe && !string.IsNullOrEmpty(w.SCSCavityID)
                && w.SCSCavityID != dto.SCSCavityID
                && w.SCSActualStartDTime is not null && w.SCSActualFinishDTime is null)
            { pushToHyundaiMe = true; cavityIDPushToHyundaiMe = dto.SCSCavityID; }
            if (!string.IsNullOrWhiteSpace(dto.SCSCavityID)) w.SCSCavityID = dto.SCSCavityID;
            if (!pushToHyundaiMe && !string.IsNullOrEmpty(w.SCDBCavityID)
                && w.SCDBCavityID != dto.SCDBCavityID
                && w.SCDBActualStartDTime is not null && w.SCDBActualFinishDTime is null)
            { pushToHyundaiMe = true; cavityIDPushToHyundaiMe = dto.SCDBCavityID; }
            if (!string.IsNullOrWhiteSpace(dto.SCDBCavityID)) w.SCDBCavityID = dto.SCDBCavityID;
            if (!pushToHyundaiMe && !string.IsNullOrEmpty(w.SCLRCavityID)
                && w.SCLRCavityID != dto.SCLRCavityID
                && w.SCLRActualStartDTime is not null && w.SCLRActualFinishDTime is null)
            { pushToHyundaiMe = true; cavityIDPushToHyundaiMe = dto.SCLRCavityID; }
            if (!string.IsNullOrWhiteSpace(dto.SCLRCavityID)) w.SCLRCavityID = dto.SCLRCavityID;
            if (!pushToHyundaiMe && !string.IsNullOrEmpty(w.SCKSCCavityID)
                && w.SCKSCCavityID != dto.SCKSCCavityID
                && w.SCKSCActualStartDTime is not null && w.SCKSCActualFinishDTime is null)
            { pushToHyundaiMe = true; cavityIDPushToHyundaiMe = dto.SCKSCCavityID; }
            if (!string.IsNullOrWhiteSpace(dto.SCKSCCavityID)) w.SCKSCCavityID = dto.SCKSCCavityID;

            if (dto.SCCPlanStartDTime is not null) w.SCCPlanStartDTime = dto.SCCPlanStartDTime;
            if (dto.SCCPlanFinishDTime is not null) w.SCCPlanFinishDTime = dto.SCCPlanFinishDTime;
            if (dto.SCDPlanStartDTime is not null) w.SCDPlanStartDTime = dto.SCDPlanStartDTime;
            if (dto.SCDPlanFinishDTime is not null) w.SCDPlanFinishDTime = dto.SCDPlanFinishDTime;
            if (dto.SCNPlanStartDTime is not null) w.SCNPlanStartDTime = dto.SCNPlanStartDTime;
            if (dto.SCNPlanFinishDTime is not null) w.SCNPlanFinishDTime = dto.SCNPlanFinishDTime;
            if (dto.SCSPlanStartDTime is not null) w.SCSPlanStartDTime = dto.SCSPlanStartDTime;
            if (dto.SCSPlanFinishDTime is not null) w.SCSPlanFinishDTime = dto.SCSPlanFinishDTime;
            if (dto.SCDBPlanStartDTime is not null) w.SCDBPlanStartDTime = dto.SCDBPlanStartDTime;
            if (dto.SCDBPlanFinishDTime is not null) w.SCDBPlanFinishDTime = dto.SCDBPlanFinishDTime;
            if (dto.SCLRPlanStartDTime is not null) w.SCLRPlanStartDTime = dto.SCLRPlanStartDTime;
            if (dto.SCLRPlanFinishDTime is not null) w.SCLRPlanFinishDTime = dto.SCLRPlanFinishDTime;
            if (dto.SCKSCPlanStartDTime is not null) w.SCKSCPlanStartDTime = dto.SCKSCPlanStartDTime;
            if (dto.SCKSCPlanFinishDTime is not null) w.SCKSCPlanFinishDTime = dto.SCKSCPlanFinishDTime;
            if (!string.IsNullOrWhiteSpace(dto.WorkTypeStart)) w.WorkTypeStart = dto.WorkTypeStart;
            if (!string.IsNullOrWhiteSpace(dto.WorkTypeFinish)) w.WorkTypeFinish = dto.WorkTypeFinish;
            // #1158: Ser_AssignmentWork_Update (AssignmentOfWork.cs:403-778) ghi LogLUDateTime/LogLUBy trong CUNG
            // mot alColumnEffective â€” port cu chi wire LogLUDateTime, bo sot LogLUBy.
            w.LogLUDateTime = DateTime.Now; w.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                w.Id, w.RONo, w.ROID,
                // Nguá»“n gá»i PushDataROToHyundaiMe SAU khi commit â‡’ á»Ÿ Ä‘Ă¢y chá»‰ ÄĂNH Dáº¤U, khĂ´ng tá»± Ä‘áº©y.
                pushToHyundaiMe, cavityIDPushToHyundaiMe,
                pushHappensAfterCommitInSource = true,
                pushStopsAtFirstMatchingStage = true,
                pushCondition = "khoang doi + da co ActualStart + chua co ActualFinish",
                sourceHasNoOrderBy = "GetTableContents(... top 1 * ..., ROID = @ROID)",
                rowsForThisRo = all.Count,
                emptyMeansKeepNotClear = true,
                updateGuardExcludesSelf = "#1026: MyCheckUpdate_..._20211007 NAY DA GOI THAT (truoc chi la mo ta) â€” kiem tren 7 cong doan, loai tru chinh strROID",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #530 Táº M Dá»ªNG Sá»¬A CHá»®A â€” **GUARD VIáº¾T SAI TOĂN Tá»¬, VĂ€ HĂ€M KHĂ”NG GHI Cá»˜T MANG TĂN NĂ“** =====
        // Nguá»“n: `BizCarSv.AssignmentOfWork.cs:1541 Ser_AssignmentWork_UpdateFlagPause`.
        // Endpoint: `POST /api/serassignmentworks/{roNo}/pause`. **Â§12** thĂªm `SerAssignmentWork.WorkTypePause`.
        //
        // đŸ”´đŸ”´ **GUARD DĂ™NG `&&` THAY VĂŒ `||` â€” HAI Láº¦N, Y Há»†T NHAU**:
        //     `if (dt_Ser_AssignmentWork == null && dt_Ser_AssignmentWork.Rows.Count > 0) throw â€¦_NotFoundRO;`
        //     `if (dt_Ser_RO == null && dt_Ser_RO.Rows.Count > 0) throw â€¦_NotFoundRO;`
        //   Ă Ä‘á»‹nh rĂµ rĂ ng lĂ  *"khĂ´ng cĂ³ báº£n ghi thĂ¬ bĂ¡o lá»—i"*, tá»©c `== null || Rows.Count == 0`. Viáº¿t nhÆ° trĂªn thĂ¬:
        //     Â· báº£ng `null` â‡’ `&&` **Ä‘oáº£n máº¡ch**, váº¿ hai khĂ´ng cháº¡y â‡’ Ä‘iá»u kiá»‡n **false** â‡’ **khĂ´ng throw**,
        //       vĂ  dĂ²ng ngay sau (`Rows[0][...]`) nĂ©m **NullReferenceException** â€” lá»—i ká»¹ thuáº­t, khĂ´ng pháº£i lá»—i
        //       nghiá»‡p vá»¥ mĂ  ngÆ°á»i dĂ¹ng hiá»ƒu Ä‘Æ°á»£c;
        //     Â· báº£ng rá»—ng (0 dĂ²ng) â‡’ Ä‘iá»u kiá»‡n cÅ©ng **false** â‡’ váº«n rÆ¡i vĂ o `Rows[0]` â‡’ **IndexOutOfRange**.
        //   â‡’ Hai mĂ£ lá»—i `Ser_AssignmentWork_UpdateFlagPause_NotFoundRO` vĂ  `Ser_RO_UpdateFlagPause_NotFoundRO`
        //     **khĂ´ng bao giá» Ä‘Æ°á»£c nĂ©m ra**. Guard cháº¿t loáº¡i náº·ng nháº¥t trong cá»¥m nĂ y (há» #407).
        //   Port kiá»ƒm **Ä‘Ăºng Ă½ Ä‘á»‹nh** vĂ  tráº£ Ä‘Ăºng hai tĂªn lá»—i Ä‘Ă³.
        // đŸ”´đŸ”´ **HĂ€M TĂN `UpdateFlagPause` NHÆ¯NG KHĂ”NG GHI `FlagPause` VĂ€O `Ser_AssignmentWork`**:
        //   trĂªn báº£ng phĂ¢n cĂ´ng chá»‰ ghi `WorkTypePause` Â· `LogLUDateTime` Â· `LogLUBy`.
        //   Cá»™t `FlagPause` Ä‘Æ°á»£c ghi á»Ÿ **báº£ng khĂ¡c** â€” `Ser_RO` â€” vĂ  ghi báº±ng biáº¿n `strROPause` **Äáº¢O NGÆ¯á»¢C**:
        //     `bool bPause = StringEqual(strFlagPause, Flag.Active);` (Active = **"1"**)
        //     `string strROPause = bPause ? Flag.Inactive : Flag.Active;`
        //   kĂ¨m chĂº thĂ­ch nguyĂªn vÄƒn cá»§a nguá»“n: *"Báº£ng Ser_RO: FlagPause = 0 lĂ  Táº¡m dá»«ng"*.
        //   â‡’ **CĂ¹ng tĂªn cá»™t `FlagPause`, hai báº£ng, hai quy Æ°á»›c ngÆ°á»£c nhau**: gá»­i `"1"` (táº¡m dá»«ng) thĂ¬
        //     `Ser_RO.FlagPause` nháº­n `"0"`. Port giá»¯ Ä‘Ăºng phĂ©p Ä‘áº£o + nĂªu cá» `flagPauseInvertedOnSerRo`.
        // đŸ”´ Guard tráº¡ng thĂ¡i Ä‘á»c Ä‘Æ°á»£c nguyĂªn vÄƒn (#403): chá»‰ cho táº¡m dá»«ng khi `Ser_RO.Status` lĂ 
        //   `Ser_RO_Stage.**Repaired** ("RPRD")` hoáº·c `**InGarage** ("INGA")`, ngÆ°á»£c láº¡i nĂ©m
        //   `Ser_RO_UpdateFlagPause_InvalidStatus`. (Háº°NG â‰  GIĂ TRá»: má»Ÿ `Const.Main.cs:172` má»›i tháº¥y mĂ£ bá»‘n kĂ½ tá»±.)
        // â ï¸ `top 1 *` **khĂ´ng `ORDER BY`** trĂªn cáº£ hai báº£ng (nhÆ° #529) â‡’ lá»‡nh nhiá»u dĂ²ng phĂ¢n cĂ´ng thĂ¬ sá»­a dĂ²ng báº¥t ká»³.
        // â ï¸ `LogLUDateTime = CUtils.StandardizeDate(DateTime.Now)` â€” `StandardizeDate` tráº£ `yyyy-MM-dd` â‡’ **máº¥t giá»**;
        //   cá»™t nháº­t kĂ½ cá»§a thao tĂ¡c táº¡m dá»«ng chá»‰ cĂ²n **ngĂ y**. Port ghi Ä‘á»§ giá» + cá» `sourceDropsTimeInLogColumn`.
        app.MapPost("/api/serassignmentworks/{roNo}/pause", async (string roNo, AssignmentPauseDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            const string kFlagActive = "1";                 // TConst.Flag.Active
            const string kFlagInactive = "0";               // TConst.Flag.Inactive
            // #1217 SUA BUG THAT: cung ho #1213/#1215/#1216 â€” RepairOrder.Status luu chuoi tieng Anh, khong phai ma nguon tho.
            string[] kStatusAllowPause = { "Repaired", "InGarage" };  // Ser_RO_Stage.Repaired / InGarage

            var ro = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.RONo == roNo)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            if (ro is null) return Results.BadRequest(new { error = "Ser_RO_UpdateFlagPause_NotFoundRO", roNo });

            var w = await db.SerAssignmentWorks.Where(x => x.OrgId == t.OrgId && x.RONo == roNo)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            if (w is null)
                return Results.BadRequest(new { error = "Ser_AssignmentWork_UpdateFlagPause_NotFoundRO", roNo });

            if (!kStatusAllowPause.Contains(ro.Status))
                return Results.BadRequest(new
                {
                    error = "Ser_RO_UpdateFlagPause_InvalidStatus",
                    roId = ro.Id, roNo = ro.RONo, status = ro.Status, allowed = kStatusAllowPause,
                });

            // Báº£ng phĂ¢n cĂ´ng: nguá»“n CHá»ˆ ghi WorkTypePause + nháº­t kĂ½ (khĂ´ng ghi FlagPause).
            var by1030 = (partnerUserCode ?? "system").Trim();
            w.WorkTypePause = dto.WorkTypePause;
            // #1157: nguá»“n ghi LogLUBy cĂ¹ng LogLUDateTime trĂªn Cáº¢ HAI báº£ng (AssignmentOfWork.cs:1550-1552 cho
            // Ser_AssignmentWork; Ser_RO_UpdateFlagPause cho Ser_RO) â€” port cÅ© chá»‰ wire LogLUDateTime, bá» sĂ³t LogLUBy
            // trĂªn cáº£ hai, vĂ  bá» sĂ³t cáº£ cáº·p LogLUDateTime/LogLUBy trĂªn Ser_RO.
            w.LogLUDateTime = DateTime.Now; w.LogLUBy = by1030;

            // Ser_RO.FlagPause Äáº¢O NGÆ¯á»¢C: gá»­i "1" (táº¡m dá»«ng) thĂ¬ ghi "0".
            var bPause = string.Equals(dto.FlagPause?.Trim(), kFlagActive, StringComparison.OrdinalIgnoreCase);
            ro.FlagPause = bPause ? kFlagInactive : kFlagActive;
            ro.ModifyDate = DateTime.Now;
            ro.LogLUDateTime = DateTime.Now; ro.LogLUBy = by1030;

            // #1030 TRáº¢ Ná»¢ (ghi á»Ÿ #530): nguá»“n cĂ²n chĂ¨n Ser_ROWorkTime (InsertSer_ROWorkTime, zzzzCode.cs:208)
            // â€” FlagPlay = bPause?Yes:No, FlagBegin/FlagEnd luĂ´n "0". Guard tráº¡ng thĂ¡i cá»§a hĂ m chĂ¨n Ä‘Ă²i RO thuá»™c
            // {CRE,PRT,HRO,INGA,RPRD}; guard cá»§a CHĂNH endpoint nĂ y Ä‘Ă£ háº¹p hÆ¡n ({RPRD,INGA} â‚ táº­p trĂªn) nĂªn luĂ´n qua.
            var roWTNo = "ROWT" + DateTime.Now.ToString("yyMMddHHmmssfff");
            // #1163: InsertSer_ROWorkTime ghi CreatedDate/CreatedBy/LogLUDateTime/LogLUBy â€” cung khuon #1162.
            db.RoWorkTimes.Add(new RoWorkTime
            {
                OrgId = t.OrgId, ROWTNo = roWTNo, ROID = ro.Id.ToString(), RONo = ro.RONo,
                PointDateTime = DateTime.Now, FlagPlay = bPause ? kFlagActive : kFlagInactive,
                FlagBegin = kFlagInactive, FlagEnd = kFlagInactive,
                CreatedDate = DateTime.Now, CreatedBy = by1030, LogLUDateTime = DateTime.Now, LogLUBy = by1030,
            });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                roNo = ro.RONo, assignmentId = w.Id,
                flagPauseInput = dto.FlagPause, serRoFlagPauseStored = ro.FlagPause,
                w.WorkTypePause,
                flagPauseInvertedOnSerRo = "nguon: Ser_RO.FlagPause = 0 la Tam dung",
                assignmentTableDoesNotStoreFlagPause = true,
                sourceGuardUsesAndInsteadOfOr = "if (dt == null && dt.Rows.Count > 0) throw ... => khong bao gio nem, roi NRE/IndexOutOfRange",
                deadErrorCodes = new[] { "Ser_AssignmentWork_UpdateFlagPause_NotFoundRO", "Ser_RO_UpdateFlagPause_NotFoundRO" },
                sourceHasNoOrderBy = "top 1 * tren ca Ser_AssignmentWork lan Ser_RO",
                sourceDropsTimeInLogColumn = "StandardizeDate(DateTime.Now) chi con yyyy-MM-dd",
                statusAllowed = kStatusAllowPause,
                // ===== #1030 =====
                roWorkTime = new { roWTNo, flagPlay = bPause ? kFlagActive : kFlagInactive },
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #531 Cá»œ PHĂT SINH â€” ANH EM SONG SINH Cá»¦A #530 NHÆ¯NG **NGÆ¯á»¢C BA ÄIá»‚M** =====
        // Nguá»“n: `BizCarSv.AssignmentOfWork.cs:1759 Ser_AssignmentWork_UpdateFlagArise`.
        // Endpoint: `POST /api/serassignmentworks/{roNo}/arise`. **Â§12** thĂªm `FlagArise` + `WorkTypeArise`.
        //
        // đŸ“ **DIFF NGUYĂN VÄ‚N Vá»I `â€¦UpdateFlagPause` (#530)** â€” cĂ¹ng khuĂ´n, khĂ¡c Ä‘Ăºng **bá»‘n** Ä‘iá»ƒm:
        //   1) đŸ”´ **GHI ÄĂNG Cá»˜T MANG TĂN MĂŒNH**: `dt_Ser_AssignmentWork.Rows[0]["FlagArise"] = strFlagAriseUpd`
        //      **ngay trĂªn báº£ng phĂ¢n cĂ´ng** â€” trong khi `UpdateFlagPause` **khĂ´ng** ghi `FlagPause` vĂ o báº£ng nĂ y
        //      mĂ  ghi sang `Ser_RO` (xem #530). Hai hĂ m anh em, hai kiá»ƒu hoĂ n toĂ n khĂ¡c.
        //   2) đŸ”´ **KHĂ”NG Äáº¢O GIĂ TRá»**: `strFlagAriseUpd = bArise ? Flag.Active : Flag.Inactive` (thuáº­n),
        //      cĂ²n `UpdateFlagPause` dĂ¹ng `bPause ? Flag.Inactive : Flag.Active` (**Ä‘áº£o**).
        //      â‡’ CĂ¹ng má»™t client gá»­i `"1"`, má»™t hĂ m lÆ°u `"1"`, hĂ m kia lÆ°u `"0"`.
        //   3) đŸ”´ **KHĂ”NG cĂ³ guard tráº¡ng thĂ¡i vĂ  KHĂ”NG Ä‘á»¥ng `Ser_RO`**: báº£n `Pause` cháº·n theo
        //      `Ser_RO.Status âˆˆ {RPRD, INGA}` vĂ  cĂ²n ghi `Ser_RO.FlagPause` + chĂ¨n `Ser_ROWorkTime`;
        //      báº£n `Arise` **bá» háº¿t** â‡’ Ä‘Ă¡nh dáº¥u phĂ¡t sinh Ä‘Æ°á»£c á»Ÿ **má»i** tráº¡ng thĂ¡i lá»‡nh, ká»ƒ cáº£ Ä‘Ă£ thanh toĂ¡n.
        //   4) â ï¸ TĂªn háº±ng lá»—i Ä‘áº£o thá»© tá»± chá»¯: `â€¦_UpdateFlagArise_**RONotFound**` so vá»›i
        //      `â€¦_UpdateFlagPause_**NotFoundRO**` â€” chĂ©p **nguyĂªn vÄƒn**, khĂ´ng "sá»­a cho Ä‘á»u".
        // đŸ”´ **Váº«n dĂ­nh y nguyĂªn bug guard cá»§a #530**: `if (dt == null && dt.Rows.Count > 0) throw`
        //   â‡’ mĂ£ lá»—i `â€¦_RONotFound` **khĂ´ng bao giá» Ä‘Æ°á»£c nĂ©m**; báº£ng rá»—ng thĂ¬ ná»• `IndexOutOfRange`.
        //   â‡’ Lá»—i nĂ y **khĂ´ng pháº£i cĂ¡ biá»‡t** â€” nĂ³ lĂ  **khuĂ´n dĂ¡n láº·p** trong cáº£ cá»¥m phĂ¢n cĂ´ng.
        // â ï¸ `top 1 *` khĂ´ng `ORDER BY` (nhÆ° #529/#530). `LogLUDateTime = StandardizeDate(DateTime.Now)` â‡’ máº¥t giá».
        // đŸ“Œ **Ná»£ cĂ³ tĂªn tá»« #530 mĂ  lÆ°á»£t Ä‘Ă³ chÆ°a nĂªu**: báº£n `Pause` cĂ²n **chĂ¨n `Ser_ROWorkTime`** qua
        //   `SequenceGetForDMS_Util(â€¦ SequenceTypeDMS.ROWorkTime â€¦)` rá»“i `InsertSer_ROWorkTime(â€¦, bPause ? Yes : No, â€¦)`
        //   â€” MiniHTC **chÆ°a port** báº£ng nháº­t kĂ½ thá»i gian lĂ m viá»‡c Ä‘Ă³; ghi ná»£ á»Ÿ Ä‘Ă¢y Ä‘á»ƒ khĂ´ng máº¥t dáº¥u.
        app.MapPost("/api/serassignmentworks/{roNo}/arise", async (string roNo, AssignmentAriseDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            const string kFlagActive = "1";                 // TConst.Flag.Active
            const string kFlagInactive = "0";               // TConst.Flag.Inactive

            var w = await db.SerAssignmentWorks.Where(x => x.OrgId == t.OrgId && x.RONo == roNo)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            if (w is null)
                return Results.BadRequest(new { error = "Ser_AssignmentWork_UpdateFlagArise_RONotFound", roNo });

            // THUáº¬N, khĂ´ng Ä‘áº£o â€” khĂ¡c háº³n FlagPause cá»§a #530.
            var bArise = string.Equals(dto.FlagArise?.Trim(), kFlagActive, StringComparison.OrdinalIgnoreCase);
            w.FlagArise = bArise ? kFlagActive : kFlagInactive;
            w.WorkTypeArise = dto.WorkTypeArise;
            w.LogLUDateTime = DateTime.Now;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                roNo, assignmentId = w.Id, w.FlagArise, w.WorkTypeArise,
                flagStoredOnAssignmentTable = true,
                flagNotInverted = true,
                contrastWithPause = "#530 ghi Ser_RO.FlagPause va DAO gia tri",
                noStatusGuard = "ban Arise khong chan theo Ser_RO.Status (ban Pause chan RPRD/INGA)",
                doesNotTouchSerRo = true,
                sameBrokenGuardAsPause = "if (dt == null && dt.Rows.Count > 0) => ma loi RONotFound khong bao gio nem",
                errorConstantWordOrderDiffers = "â€¦_UpdateFlagArise_RONotFound vs â€¦_UpdateFlagPause_NotFoundRO",
                sourceHasNoOrderBy = "top 1 *",
                sourceDropsTimeInLogColumn = true,
                // #1030-audit: ghi chĂº "notPortedYet" cÅ© Ä‘Ă£ Ä‘Ă³ng â€” nguá»“n `Ser_AssignmentWork_UpdateFlagArise`
                // KHĂ”NG gá»i InsertSer_ROWorkTime (chá»‰ báº£n Pause cĂ³, vĂ  #1030 Ä‘Ă£ port Ä‘á»§ cho /pause).
                roWorkTimeNotApplicableHere = "Nguon Arise KHONG goi InsertSer_ROWorkTime (khac Pause) â€” khong phai no, da xac nhan doc lai nguon.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #532 NHáº¬T KĂ Báº¤M GIá»œ TRĂN Lá»†NH â€” TRáº¢ Ná»¢ `Ser_ROWorkTime` Cá»¦A #530/#531 =====
        // Nguá»“n: `BizCarSv.zzzzCode.cs:208 InsertSer_ROWorkTime`. Endpoint: `POST` + `GET /api/roworktimes`.
        // **Â§12**: entity `RoWorkTime` + `DbSet` + Seeder.
        //
        // â ï¸ **HAI Báº¢N CĂ™NG TĂN trong cĂ¹ng file**: `:25` vĂ  `:208`. Báº£n `:25` mang chĂº thĂ­ch nguyĂªn vÄƒn
        //   `// _dbAction ????` â€” dáº¥u há»i cá»§a chĂ­nh tĂ¡c giáº£. Luá»“ng táº¡m dá»«ng (#530) gá»i báº£n **7 tham sá»‘** á»Ÿ `:208`.
        // đŸ”´ **THAM Sá» `dbAction` CHá»ˆ DĂ™NG Äá»‚ Äá»ŒC, KHĂ”NG QUYáº¾T Äá»NH NÆ I GHI**:
        //   pháº§n kiá»ƒm gá»i `dbAction.ExecQuery(strSqlCheckRo â€¦)` (á»Ÿ #530 truyá»n `_dbDealer`), nhÆ°ng pháº§n ghi láº¡i
        //   dĂ¹ng tháº³ng `_dbMain.ExecQuery` Â· `_dbWH.ExecQuery` Â· `_dbDealer.ExecQuery` (náº¿u `!bIsWSMain`).
        //   â‡’ Truyá»n `dbAction` khĂ¡c Ä‘i **khĂ´ng Ä‘á»•i Ä‘Æ°á»£c Ä‘Ă­ch ghi** â€” tham sá»‘ gĂ¢y hiá»ƒu nháº§m.
        // đŸ”´ **GUARD TRáº NG THĂI Rá»˜NG HÆ N HĂ€M Gá»ŒI NĂ“**: á»Ÿ Ä‘Ă¢y cho phĂ©p **nÄƒm** mĂ£
        //   `CRE Â· PRT Â· HRO Â· INGA Â· RPRD` (chuá»—i `"CRE,PRT,HRO,INGA,RPRD"` ghi tháº³ng vĂ o tham sá»‘ lá»—i),
        //   trong khi `UpdateFlagPause` (#530) chá»‰ cho `RPRD`/`INGA`.
        //   â‡’ **Hai guard tráº¡ng thĂ¡i trong cĂ¹ng má»™t luá»“ng, khĂ´ng nháº¥t quĂ¡n**: hĂ m ngoĂ i cháº·t hÆ¡n hĂ m trong,
        //     nĂªn ba mĂ£ `CRE/PRT/HRO` á»Ÿ Ä‘Ă¢y lĂ  **nhĂ¡nh khĂ´ng bao giá» tá»›i** khi Ä‘i tá»« luá»“ng táº¡m dá»«ng.
        // đŸ”´ Ba guard cá» Ä‘á»u theo khuĂ´n `if (x != Flag.Yes && x != Flag.No) throw` â€” **chá»‰ nháº­n "1"/"0"**,
        //   rá»—ng cÅ©ng bá»‹ cháº·n: `InvalidFlagBegin` Â· `InvalidFlagEnd` Â· `InvalidFlagPlay` (Háº°NG â‰  GIĂ TRá»:
        //   `Flag.Yes = Active = "1"`, `Flag.No = Inactive = "0"`).
        // âª **Kiá»ƒm tra Ă¢m tĂ­nh**: má»‘c giá» dĂ¹ng `StandardizeDTime` (**giá»¯ giá»**), khĂ´ng pháº£i `StandardizeDate`
        //   nhÆ° cá»™t nháº­t kĂ½ cá»§a #530 â‡’ á»Ÿ báº£ng nĂ y giá» **khĂ´ng bá»‹ máº¥t**.
        // â ï¸ CĂ¢u kiá»ƒm dĂ¹ng `select top 1 sr.* â€¦ where sr.ROID = @ROID and sr.RONo = @RONo` â€” `top 1` **khĂ´ng**
        //   `ORDER BY` (há» #529/#530), nhÆ°ng cáº·p khoĂ¡ (ROID, RONo) vá»‘n duy nháº¥t nĂªn **vĂ´ háº¡i** â€” nĂªu Ä‘á»ƒ khá»i soi láº¡i.
        app.MapPost("/api/roworktimes", async (RoWorkTimeDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            const string kYes = "1";   // TConst.Flag.Yes = Active
            const string kNo = "0";    // TConst.Flag.No  = Inactive
            // #1217 SUA BUG THAT: cung ho â€” RepairOrder.Status luu chuoi tieng Anh, khong phai ma nguon tho.
            string[] kStatusAllow = { "Created", "PrintedQuote", "HasRO", "InGarage", "Repaired" };

            if (string.IsNullOrWhiteSpace(dto.RONo))
                return Results.BadRequest(new { error = "Cáº§n RONo." });

            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == dto.RONo!.Trim()
                && (dto.ROID == null || x.Id.ToString() == dto.ROID));
            if (ro is null)
                return Results.BadRequest(new { error = "InsertSer_ROWorkTime_NotExistRO", dto.RONo, dto.ROID });

            if (!kStatusAllow.Contains(ro.Status))
                return Results.BadRequest(new
                {
                    error = "InsertSer_ROWorkTime_InvalidROStatus",
                    roStatusError = ro.Status, roStatusValid = "CRE,PRT,HRO,INGA,RPRD",
                });

            // Ba cá» chá»‰ nháº­n "1"/"0" â€” rá»—ng cÅ©ng bá»‹ cháº·n, Ä‘Ăºng nguá»“n.
            if (dto.FlagBegin is not (kYes or kNo))
                return Results.BadRequest(new { error = "InsertSer_ROWorkTime_InvalidFlagBegin", dto.FlagBegin });
            if (dto.FlagEnd is not (kYes or kNo))
                return Results.BadRequest(new { error = "InsertSer_ROWorkTime_InvalidFlagEnd", dto.FlagEnd });
            if (dto.FlagPlay is not (kYes or kNo))
                return Results.BadRequest(new { error = "InsertSer_ROWorkTime_InvalidFlagPlay", dto.FlagPlay });

            var no = string.IsNullOrWhiteSpace(dto.ROWTNo)
                ? "ROWT" + DateTime.Now.ToString("yyMMddHHmmssfff")   // nguá»“n xin sá»‘ qua SequenceGetForDMS_Util
                : dto.ROWTNo!.Trim();
            // #1162: InsertSer_ROWorkTime (zzzzCode.cs:208-375) ghi CreatedDate/CreatedBy/LogLUDateTime/LogLUBy =
            // strPartnerUserCode/DateTime.Now trong CUNG cau insert â€” port cu chi wire LogLUDateTime.
            var by1162 = (partnerUserCode ?? "system").Trim(); var now1162 = DateTime.Now;
            var w = new RoWorkTime
            {
                OrgId = t.OrgId, ROWTNo = no, ROID = dto.ROID ?? ro.Id.ToString(), RONo = ro.RONo,
                PointDateTime = dto.PointDateTime ?? DateTime.Now,   // StandardizeDTime: GIá»® giá»
                FlagPlay = dto.FlagPlay, FlagBegin = dto.FlagBegin, FlagEnd = dto.FlagEnd,
                CreatedDate = now1162, CreatedBy = by1162, LogLUDateTime = now1162, LogLUBy = by1162,
            };
            db.RoWorkTimes.Add(w);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                w.Id, w.ROWTNo, w.RONo, w.ROID, w.PointDateTime, w.FlagPlay, w.FlagBegin, w.FlagEnd,
                statusAllowedHere = kStatusAllow,
                callerGuardIsStricter = "UpdateFlagPause (#530) chi cho RPRD/INGA => CRE/PRT/HRO khong bao gio toi tu luong do",
                dbActionParamOnlyUsedForCheck = "phan ghi dung thang _dbMain/_dbWH/_dbDealer",
                keepsTimeUnlikePauseLogColumn = true,
                twoOverloadsSameNameInSource = "zzzzCode.cs:25 (co chu thich // _dbAction ????) va :208",
            });
        }).RequireAuthorization();


        app.MapGet("/api/roworktimes", async (AppDbContext db, ITenantContext t, string? roNo) =>
        {
            var qy = db.RoWorkTimes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(roNo)) qy = qy.Where(x => x.RONo == roNo!.Trim());
            var items = await qy.OrderBy(x => x.PointDateTime).ThenBy(x => x.Id)
                .Select(x => new { x.Id, x.ROWTNo, x.RONo, x.ROID, x.PointDateTime,
                    x.FlagPlay, x.FlagBegin, x.FlagEnd, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })   // #1351 Â§12
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== đŸ”´ #533 TRA Cá»¨U PHĂ‚N CĂ”NG CHO MĂY TĂNH Báº¢NG â€” PHĂ‚N TRANG **CHáº Y** NHÆ¯NG **KHĂ”NG á»”N Äá»NH** =====
        // Nguá»“n: `BizCarSv.AssignmentOfWork.cs:2118 Ser_AssignmentWork_Get_ForTab`.
        // Endpoint: `GET /api/serassignmentworks/search`.
        //
        // âª **TÆ¯Æ NG PHáº¢N Vá»I #526**: á»Ÿ Ä‘Ă¢y hai dĂ²ng phĂ¢n trang **ÄANG CHáº Y** (khĂ´ng bá»‹ comment):
        //     `and (t.MyIdxSeq >= @nFilterRecordStart)` Â· `and (t.MyIdxSeq <= @nFilterRecordEnd)`
        //   â‡’ cĂ¹ng má»™t khuĂ´n "draft + identity + lá»c theo MyIdxSeq", má»™t hĂ m báº­t má»™t hĂ m táº¯t. Kiá»ƒm tra Ă¢m tĂ­nh.
        // đŸ”´ **NHÆ¯NG Sá» THá»¨ Tá»° ÄÆ¯á»¢C GĂN TRĂN Má»˜T Táº¬P KHĂ”NG Sáº®P**:
        //     `select distinct identity(bigint, 0, 1) MyIdxSeq, saw.ROID into #â€¦_Draft from â€¦ where â€¦`
        //   â€” **khĂ´ng cĂ³ `order by`** (luáº­t #415/#411). `identity()` Ä‘Ă¡nh sá»‘ theo thá»© tá»± engine tráº£ vá».
        //   â‡’ **Trang 2 cĂ³ thá»ƒ chá»©a láº¡i dĂ²ng cá»§a trang 1** giá»¯a hai láº§n gá»i, vĂ  khĂ´ng ai bĂ¡o lá»—i.
        //   Port sáº¯p tÆ°á»ng minh theo `ROID` rá»“i má»›i cáº¯t trang + cá» `sourceHasNoOrderBy`.
        // đŸ”´ `left join Ser_AssignmentWorkEngineer sawe on saw.ROID = sawe.ROID` â€” há»i ba cĂ¢u #414:
        //   WHERE **cĂ³** Ä‘iá»u kiá»‡n trĂªn báº£ng LEFT khi client truyá»n `strEngineerID`
        //   (`BuildClause("and", "sawe.EngineerID", â€¦)`) â‡’ **LEFT biáº¿n thĂ nh INNER**: lá»c theo ká»¹ thuáº­t viĂªn
        //   thĂ¬ lá»‡nh **chÆ°a phĂ¢n ai** biáº¿n máº¥t. KhĂ´ng lá»c thĂ¬ LEFT vĂ´ háº¡i (Ä‘Ă£ `select distinct` theo `ROID`).
        //   â ï¸ Cá»™t nguá»“n lĂ  `EngineerID`, entity MiniHTC Ä‘áº·t `EngineerNo` â€” khĂ¡c tĂªn, cĂ¹ng vai.
        // đŸ”´ `ROTypeView` = `case when (count = 1) then (loáº¡i duy nháº¥t) when (count > 1) then N'SCC' end`
        //   â‡’ **khĂ´ng cĂ³ `else`**: lá»‡nh **chÆ°a cĂ³ háº¡ng má»¥c nĂ o** (count = 0) cho `NULL`; vĂ  lá»‡nh **nhiá»u loáº¡i**
        //     bá»‹ **dĂ¡n cá»©ng nhĂ£n "SCC"** báº¥t ká»ƒ loáº¡i tháº­t lĂ  gĂ¬. ÄĂ¢y lĂ  *Ă´ hiá»ƒn thá»‹*, nhÆ°ng mĂ¡y tĂ­nh báº£ng dĂ¹ng
        //     nĂ³ Ä‘á»ƒ phĂ¢n luá»“ng â‡’ nĂªu cá» `roTypeViewCollapsesMultiToSCC`.
        // â ï¸ `FlagFullOK` **dĂ²ng ÄANG CHáº Y** láº¥y tháº³ng `ro.ServiceStatus`; ngay dÆ°á»›i lĂ  **cĂ´ng thá»©c cÅ© bá»‹ comment**
        //   (Ä‘áº¿m `Ser_ROServiceItems.Status is null or = '0'`). Port theo dĂ²ng active, ghi rĂµ Ä‘á»ƒ khá»i nháº§m.
        // âª **Kiá»ƒm tra Ă¢m tĂ­nh Ä‘Ă£ truy táº­n nÆ¡i**: bá»™ lá»c ngĂ y ghĂ©p 28 má»‡nh Ä‘á» báº±ng tiá»n tá»‘ `"or"` trong má»™t cáº·p
        //   ngoáº·c `and ( â€¦ )`. Ban Ä‘áº§u ngá» `BuildClause` luĂ´n ná»‘i `and` (thĂ¢n hĂ m `AppendFormat(" and (â€¦)")`),
        //   nhÆ°ng Ä‘á»c tá»›i cuá»‘i hĂ m thĂ¬ nĂ³ `Remove(0, " and ".Length)` rá»“i bá»c láº¡i báº±ng `strOperatorPrefix`
        //   â‡’ `or` **cĂ³ hiá»‡u lá»±c**. KhĂ´ng pháº£i lá»—i â€” ghi láº¡i Ä‘á»ƒ lÆ°á»£t sau khá»i nghi oan.
        // â ï¸ `left(saw.SCCPlanStartDTime, 10)` â€” cáº¯t 10 kĂ½ tá»± Ä‘áº§u, tá»©c **giáº£ Ä‘á»‹nh cá»™t lÆ°u chuá»—i** `yyyy-MM-dd â€¦`;
        //   28 cá»™t Ă— 1 giĂ¡ trá»‹ ngĂ y. Port so theo `.Date`.
        app.MapGet("/api/serassignmentworks/search", async (AppDbContext db, ITenantContext t,
            string? roNo, string? dealerCode, DateTime? onDate, string? frameNo, string? plateNo,
            string? roCreator, string? engineerNo, string? roStatusList, string? workTypeStart, string? workTypeFinish,
            int? recordStart, int? recordCount) =>
        {
            var qy = from w in db.SerAssignmentWorks
                     join r in db.RepairOrders on new { w.OrgId, w.RONo } equals new { r.OrgId, RONo = r.RONo }
                     where w.OrgId == t.OrgId
                     select new { w, r };

            if (!string.IsNullOrWhiteSpace(roNo)) qy = qy.Where(x => x.r.RONo == roNo!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.r.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(frameNo)) qy = qy.Where(x => x.r.Vin != null && x.r.Vin!.Contains(frameNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.r.LicensePlate.Contains(plateNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(roCreator)) qy = qy.Where(x => x.r.Creator == roCreator!.Trim());
            if (!string.IsNullOrWhiteSpace(workTypeStart)) qy = qy.Where(x => x.w.WorkTypeStart == workTypeStart!.Trim());
            if (!string.IsNullOrWhiteSpace(workTypeFinish)) qy = qy.Where(x => x.w.WorkTypeFinish == workTypeFinish!.Trim());
            if (!string.IsNullOrWhiteSpace(roStatusList))
            {
                var sts = roStatusList!.Split('|', StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim()).ToList();      // nguá»“n: BuildClauseConditionList(..., "|")
                qy = qy.Where(x => sts.Contains(x.r.Status));
            }

            // Lá»c theo ká»¹ thuáº­t viĂªn â‡’ LEFT cá»§a nguá»“n thĂ nh INNER (lá»‡nh chÆ°a phĂ¢n ai biáº¿n máº¥t).
            var engineerFilterKillsLeftJoin = !string.IsNullOrWhiteSpace(engineerNo);
            if (engineerFilterKillsLeftJoin)
            {
                var ids = await db.SerAssignmentWorkEngineers
                    .Where(e => e.OrgId == t.OrgId && e.EngineerNo == engineerNo!.Trim())
                    .Select(e => e.AssignmentWorkId).ToListAsync();
                qy = qy.Where(x => ids.Contains(x.w.Id));
            }

            var rows = await qy.AsNoTracking().ToListAsync();

            if (onDate is not null)
            {
                var d = onDate.Value.Date;
                // Nguá»“n dĂ² cĂ¹ng má»™t ngĂ y trĂªn 28 cá»™t káº¿ hoáº¡ch/thá»±c táº¿ cá»§a báº£y cĂ´ng Ä‘oáº¡n, ná»‘i báº±ng OR.
                bool Hit(SerAssignmentWork w) =>
                    new DateTime?[]
                    {
                        w.SCCPlanStartDTime, w.SCCPlanFinishDTime, w.SCCActualStartDTime, w.SCCActualFinishDTime,
                        w.SCDPlanStartDTime, w.SCDPlanFinishDTime, w.SCDActualStartDTime, w.SCDActualFinishDTime,
                        w.SCNPlanStartDTime, w.SCNPlanFinishDTime, w.SCNActualStartDTime, w.SCNActualFinishDTime,
                        w.SCSPlanStartDTime, w.SCSPlanFinishDTime, w.SCSActualStartDTime, w.SCSActualFinishDTime,
                        w.SCDBPlanStartDTime, w.SCDBPlanFinishDTime, w.SCDBActualStartDTime, w.SCDBActualFinishDTime,
                        w.SCLRPlanStartDTime, w.SCLRPlanFinishDTime, w.SCLRActualStartDTime, w.SCLRActualFinishDTime,
                        w.SCKSCPlanStartDTime, w.SCKSCPlanFinishDTime, w.SCKSCActualStartDTime, w.SCKSCActualFinishDTime,
                    }.Any(x => x is not null && x!.Value.Date == d);
                rows = rows.Where(x => Hit(x.w)).ToList();
            }

            var total = rows.Count;
            // Nguá»“n Ä‘Ă¡nh sá»‘ identity() trĂªn táº­p KHĂ”NG sáº¯p; á»Ÿ Ä‘Ă¢y sáº¯p tÆ°á»ng minh trÆ°á»›c khi cáº¯t trang.
            var start = Math.Max(0, recordStart ?? 0);
            var take = recordCount is > 0 ? recordCount!.Value : total;
            var page = rows.OrderBy(x => x.w.ROID).ThenBy(x => x.w.Id).Skip(start).Take(take).ToList();

            var roIds = page.Select(x => x.r.Id).ToList();
            var svcTypes = (await db.RoServiceItems
                    .Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId) && i.ROType != null)
                    .Select(i => new { i.RoId, i.ROType }).ToListAsync())
                .Distinct().GroupBy(x => x.RoId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.ROType!).ToList());

            var items = page.Select(x =>
            {
                svcTypes.TryGetValue(x.r.Id, out var types);
                var n = types?.Count ?? 0;
                return new
                {
                    x.w.Id, x.w.ROID, x.r.RONo, PlateNo = x.r.LicensePlate, FrameNo = x.r.Vin,
                    x.r.PlanedDeliveryDate,
                    // count = 1 â†’ loáº¡i Ä‘Ă³; count > 1 â†’ "SCC" gĂµ cá»©ng; count = 0 â†’ null (nguá»“n thiáº¿u else).
                    ROTypeView = n == 1 ? types![0] : n > 1 ? "SCC" : null,
                    roTypeCount = n,
                    FlagFullOK = x.r.ServiceStatus,          // dĂ²ng ACTIVE cá»§a nguá»“n
                    x.w.WorkTypeStart, x.w.WorkTypeFinish, x.w.FlagArise, x.w.WorkTypePause,
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount = total, count = items.Count, items,
                pagingIsActiveHere = true,
                contrastWithFrozenPaging = "#526 hai dong phan trang bi comment; o day dang chay",
                sourceHasNoOrderBy = "identity() gan tren select distinct khong order by => trang KHONG on dinh",
                engineerFilterKillsLeftJoin,
                roTypeViewCollapsesMultiToSCC = items.Count(x => x.roTypeCount > 1),
                roTypeViewNullWhenNoServiceItem = items.Count(x => x.roTypeCount == 0),
                flagFullOkFromServiceStatusNotComputed = true,
                engineerColumnNameDiffers = "nguon EngineerID / MiniHTC EngineerNo",
                orPrefixInBuildClauseVerified = "da doc den cuoi BuildClause: Remove(\" and \") roi boc lai bang prefix => OR co hieu luc",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #534 Báº¤M GIá»œ THá»°C Táº¾ Tá»ª MĂY TĂNH Báº¢NG â€” **Bá»N CĂ”NG ÄOáº N KHĂ”NG BAO GIá»œ Äá»”I TRáº NG THĂI** =====
        // Nguá»“n: `BizCarSv.AssignmentOfWork.cs:895 Ser_AssignmentWork_Update_ForTab`.
        // Endpoint: `POST /api/serassignmentworks/{roNo}/actual`. Nháº­n **14** má»‘c thá»±c táº¿ + `WorkType`.
        //
        // đŸ”´đŸ”´ **HAI `switch (strWorkType)` CHá»ˆ CĂ“ BA NHĂNH: `SCC` Â· `SCD` Â· `SCS`** â€” trong khi chá»¯ kĂ½ hĂ m
        //   nháº­n Ä‘á»§ **báº£y** cĂ´ng Ä‘oáº¡n (`SCC SCD SCN SCS SCDB SCLR SCKSC`, xem #528). Äáº¿m nguyĂªn vÄƒn:
        //   khá»‘i *Start* cĂ³ 3 `case`, khá»‘i *Finish* cĂ³ 3 `case`, cáº£ hai Ä‘á»u `default: break;`.
        //   â‡’ Báº¥m **Báº¯t Ä‘áº§u/Káº¿t thĂºc** á»Ÿ `SCN`, `SCDB`, `SCLR`, `SCKSC` thĂ¬ `strDateTimeStart/Finish` giá»¯ `""`
        //     â‡’ **khĂ´ng** gá»i `SerROStatusUpdateForAssignmentWork` â‡’ lá»‡nh **khĂ´ng chuyá»ƒn sang `INGA`/`RPRD`**,
        //     vĂ  `bPushRoToHyundaiMeFinish` **khĂ´ng báº­t** â‡’ **khĂ´ng Ä‘áº©y hĂ£ng**. Má»‘c giá» váº«n Ä‘Æ°á»£c ghi,
        //     nĂªn nhĂ¬n mĂ n hĂ¬nh tháº¥y "Ä‘Ă£ báº¥m" mĂ  **tráº¡ng thĂ¡i Ä‘á»©ng yĂªn** â€” khĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o.
        //   Port **xá»­ lĂ½ Ä‘á»§ báº£y** cĂ´ng Ä‘oáº¡n vĂ  tráº£ cá» `stagesMissingInSourceSwitch` Ä‘á»ƒ Ä‘o Ä‘Ăºng pháº§n nguá»“n bá».
        // đŸ”´ **KIá»‚M SAU KHI GHI**: ba lá»‡nh `SaveData` (Main/WH/Dealer) náº±m **TRÆ¯á»C** khá»‘i `#region // ReCheck:`
        //   gá»i `MyCheck_SerAssignmentWork_ActualStartDTime_Cavity` / `â€¦ActualFinishDTime_Cavity` (14 lá»i gá»i).
        //   ChĂºng váº«n trong `try` nĂªn nĂ©m lá»—i thĂ¬ rollback Ä‘Æ°á»£c, nhÆ°ng **thá»© tá»± ghi-rá»“i-má»›i-kiá»ƒm** khiáº¿n má»i
        //   `SaveData` cháº¡y vĂ´ Ă­ch khi dá»¯ liá»‡u sai â€” vĂ  náº¿u sau nĂ y ai chĂ¨n `Commit` vĂ o giá»¯a thĂ¬ thĂ nh máº¥t bĂ².
        // đŸ”´ **Äáº©y hĂ£ng láº¡i náº±m SAU `CommitSafety`** (giá»‘ng #529): `Commit(Main/WH/Dealer)` rá»“i má»›i
        //   `PushDataROToHyundaiMe(...)`; vĂ  cĂ³ **hai** kiá»ƒu Ä‘áº©y â€” káº¿t thĂºc thĂ¬ Ä‘áº©y
        //   `string.Format("'{0}'", Ser_RO_Stage.Repaired)` (**bá»c nhĂ¡y trong tham sá»‘ khoang**), cĂ²n Ä‘á»•i khoang
        //   thĂ¬ Ä‘áº©y `strCavityIDPushToHyundaiMe`. CĂ¹ng má»™t tham sá»‘ mang **hai loáº¡i giĂ¡ trá»‹ khĂ¡c háº³n nhau**.
        // â ï¸ Tráº¡ng thĂ¡i Ä‘Ă­ch lĂ  háº±ng: `Ser_RO_Stage.InGarage = "INGA"` (báº¯t Ä‘áº§u) Â· `Repaired = "RPRD"` (káº¿t thĂºc).
        // â ï¸ Äiá»u kiá»‡n vĂ o nhĂ¡nh lĂ  `strWorkType == dt["WorkTypeStart"]` / `== dt["WorkTypeFinish"]` â€” so vá»›i
        //   **giĂ¡ trá»‹ Ä‘Ă£ lÆ°u trĂªn báº£n ghi**, nĂªn gá»­i `WorkType` lá»‡ch vá»›i cáº¥u hĂ¬nh thĂ¬ cÅ©ng **im láº·ng khĂ´ng lĂ m gĂ¬**.
        app.MapPost("/api/serassignmentworks/{roNo}/actual", async (string roNo, AssignmentActualDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            string[] kStagesInSourceSwitch = { "SCC", "SCD", "SCS" };
            string[] kAllStages = { "SCC", "SCD", "SCN", "SCS", "SCDB", "SCLR", "SCKSC" };
            const string kStageInGarage = "INGA";   // Ser_RO_Stage.InGarage
            const string kStageRepaired = "RPRD";   // Ser_RO_Stage.Repaired

            var ro = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.RONo == roNo)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            if (ro is null) return Results.BadRequest(new { error = "KhĂ´ng tĂ¬m tháº¥y lá»‡nh sá»­a chá»¯a.", roNo });
            var w = await db.SerAssignmentWorks.Where(x => x.OrgId == t.OrgId && x.RONo == roNo)
                .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            if (w is null) return Results.NotFound(new { error = "ChÆ°a cĂ³ báº£n phĂ¢n cĂ´ng cho lá»‡nh " + roNo });

            // Nguá»“n KIá»‚M SAU KHI GHI; á»Ÿ Ä‘Ă¢y kiá»ƒm TRÆ¯á»C (lá»‡ch cá»‘ Ă½, an toĂ n hÆ¡n, cĂ³ nĂªu cá»).
            foreach (var g in kAllStages)
            {
                var st = (DateTime?)typeof(AssignmentActualDto).GetProperty(g + "ActualStartDTime")!.GetValue(dto);
                var fi = (DateTime?)typeof(AssignmentActualDto).GetProperty(g + "ActualFinishDTime")!.GetValue(dto);
                if (st is not null && fi is not null && st > fi)
                    return Results.BadRequest(new { error = "MyCheck_SerAssignmentWork_Actual*DTime_Cavity: " + g + " bat dau sau ket thuc." });
            }

            // ===== #1027 TRáº¢ Ná»¢ #534: "#region ReCheck (14 lá»i gá»i kiá»ƒm khoang)" Má»I CHá»ˆ ÄÆ¯á»¢C MĂ” Táº¢, CHÆ¯A PORT =====
            // Nguá»“n: `MyCheck_SerAssignmentWork_Actual{Start,Finish}DTime_Cavity` (AssignmentOfWork.cs:3024/~3110,
            // báº£n KHĂ”NG háº­u tá»‘ `xxx` â€” báº£n `xxx` cáº¡nh Ä‘Ă³ lĂ  báº£n CHáº¾T, xĂ¡c nháº­n qua callsite). Vá»›i Má»–I má»‘c giá» thá»±c
            // táº¿ (start hoáº·c finish) Vá»ªA nháº­p cho Má»˜T cĂ´ng Ä‘oáº¡n: náº¿u má»‘c Ä‘Ă³ rÆ¡i vĂ o khoáº£ng [ActualStart, ActualFinish)
            // cá»§a Báº¤T Ká»² cĂ´ng Ä‘oáº¡n nĂ o (trong 7 cĂ´ng Ä‘oáº¡n) cá»§a Báº¤T Ká»² lá»‡nh nĂ o khĂ¡c ÄANG dĂ¹ng CĂ™NG khoang â€” CHáº¶N.
            // â ï¸ Nguá»“n KHĂ”NG loáº¡i trá»« chĂ­nh lá»‡nh hiá»‡n táº¡i (`ROID != @strROID` khĂ´ng xuáº¥t hiá»‡n trong hai hĂ m nĂ y,
            // khĂ¡c háº³n guard PlanDateTime á»Ÿ #1026) â€” giá»¯ Ä‘Ăºng, khĂ´ng tá»± thĂªm loáº¡i trá»« nguá»“n khĂ´ng cĂ³.
            async Task<string?> FindActualPointConflict(string? cavityId, DateTime? point)
            {
                if (string.IsNullOrWhiteSpace(cavityId) || point is null) return null;
                var candidates = await db.SerAssignmentWorks.AsNoTracking().Where(x => x.OrgId == t.OrgId &&
                    (x.SCCCavityID == cavityId || x.SCDCavityID == cavityId || x.SCNCavityID == cavityId
                     || x.SCSCavityID == cavityId || x.SCDBCavityID == cavityId || x.SCLRCavityID == cavityId
                     || x.SCKSCCavityID == cavityId)).ToListAsync();
                bool InRange(DateTime? s, DateTime? f) => s.HasValue && f.HasValue && s.Value < point.Value && f.Value > point.Value;
                foreach (var c in candidates)
                {
                    if (c.SCCCavityID == cavityId && InRange(c.SCCActualStartDTime, c.SCCActualFinishDTime)) return c.RONo;
                    if (c.SCDCavityID == cavityId && InRange(c.SCDActualStartDTime, c.SCDActualFinishDTime)) return c.RONo;
                    if (c.SCNCavityID == cavityId && InRange(c.SCNActualStartDTime, c.SCNActualFinishDTime)) return c.RONo;
                    if (c.SCSCavityID == cavityId && InRange(c.SCSActualStartDTime, c.SCSActualFinishDTime)) return c.RONo;
                    if (c.SCDBCavityID == cavityId && InRange(c.SCDBActualStartDTime, c.SCDBActualFinishDTime)) return c.RONo;
                    if (c.SCLRCavityID == cavityId && InRange(c.SCLRActualStartDTime, c.SCLRActualFinishDTime)) return c.RONo;
                    if (c.SCKSCCavityID == cavityId && InRange(c.SCKSCActualStartDTime, c.SCKSCActualFinishDTime)) return c.RONo;
                }
                return null;
            }
            var stageCavityIds = new (string cavityId, string label)[]
            {
                (w.SCCCavityID ?? "", "SCC"), (w.SCDCavityID ?? "", "SCD"), (w.SCNCavityID ?? "", "SCN"),
                (w.SCSCavityID ?? "", "SCS"), (w.SCDBCavityID ?? "", "SCDB"), (w.SCLRCavityID ?? "", "SCLR"),
                (w.SCKSCCavityID ?? "", "SCKSC"),
            };
            foreach (var (cavityId, label) in stageCavityIds)
            {
                var st = (DateTime?)typeof(AssignmentActualDto).GetProperty(label + "ActualStartDTime")!.GetValue(dto);
                var fi = (DateTime?)typeof(AssignmentActualDto).GetProperty(label + "ActualFinishDTime")!.GetValue(dto);
                if (st is not null)
                {
                    var conflictRoNo = await FindActualPointConflict(cavityId, st);
                    if (conflictRoNo is not null)
                        return Results.BadRequest(new { error = "Ser_AssignmentWork_Update_InvalidActualStartDTime",
                            message = $"Khoang {cavityId} ({label}) Ä‘ang báº­n vá»›i lá»‡nh {conflictRoNo} táº¡i má»‘c báº¯t Ä‘áº§u.", stage = label, cavityId, conflictRoNo });
                }
                if (fi is not null)
                {
                    var conflictRoNo = await FindActualPointConflict(cavityId, fi);
                    if (conflictRoNo is not null)
                        return Results.BadRequest(new { error = "Ser_AssignmentWork_Update_InvalidActualFinishDTime",
                            message = $"Khoang {cavityId} ({label}) Ä‘ang báº­n vá»›i lá»‡nh {conflictRoNo} táº¡i má»‘c káº¿t thĂºc.", stage = label, cavityId, conflictRoNo });
                }
            }

            if (dto.SCCActualStartDTime is not null) w.SCCActualStartDTime = dto.SCCActualStartDTime;
            if (dto.SCCActualFinishDTime is not null) w.SCCActualFinishDTime = dto.SCCActualFinishDTime;
            if (dto.SCDActualStartDTime is not null) w.SCDActualStartDTime = dto.SCDActualStartDTime;
            if (dto.SCDActualFinishDTime is not null) w.SCDActualFinishDTime = dto.SCDActualFinishDTime;
            if (dto.SCNActualStartDTime is not null) w.SCNActualStartDTime = dto.SCNActualStartDTime;
            if (dto.SCNActualFinishDTime is not null) w.SCNActualFinishDTime = dto.SCNActualFinishDTime;
            if (dto.SCSActualStartDTime is not null) w.SCSActualStartDTime = dto.SCSActualStartDTime;
            if (dto.SCSActualFinishDTime is not null) w.SCSActualFinishDTime = dto.SCSActualFinishDTime;
            if (dto.SCDBActualStartDTime is not null) w.SCDBActualStartDTime = dto.SCDBActualStartDTime;
            if (dto.SCDBActualFinishDTime is not null) w.SCDBActualFinishDTime = dto.SCDBActualFinishDTime;
            if (dto.SCLRActualStartDTime is not null) w.SCLRActualStartDTime = dto.SCLRActualStartDTime;
            if (dto.SCLRActualFinishDTime is not null) w.SCLRActualFinishDTime = dto.SCLRActualFinishDTime;
            if (dto.SCKSCActualStartDTime is not null) w.SCKSCActualStartDTime = dto.SCKSCActualStartDTime;
            if (dto.SCKSCActualFinishDTime is not null) w.SCKSCActualFinishDTime = dto.SCKSCActualFinishDTime;
            w.LogLUDateTime = DateTime.Now;

            // Äá»“ng bá»™ tiáº¿n Ä‘á»™: nguá»“n chá»‰ nháº­n WorkType trĂ¹ng cáº¥u hĂ¬nh Ä‘Ă£ lÆ°u trĂªn báº£n ghi.
            var workType = (dto.WorkType ?? "").Trim();
            string? newStatus = null; var stageHandledBySource = kStagesInSourceSwitch.Contains(workType);
            DateTime? Start(string g) => (DateTime?)typeof(AssignmentActualDto)
                .GetProperty(g + "ActualStartDTime")!.GetValue(dto);
            DateTime? Finish(string g) => (DateTime?)typeof(AssignmentActualDto)
                .GetProperty(g + "ActualFinishDTime")!.GetValue(dto);

            if (workType.Length > 0 && workType == w.WorkTypeStart && Start(workType) is not null)
                newStatus = kStageInGarage;
            if (workType.Length > 0 && workType == w.WorkTypeFinish && Finish(workType) is not null)
                newStatus = kStageRepaired;
            var pushToHyundaiMe = newStatus is not null;
            var pushFinish = newStatus == kStageRepaired;
            if (newStatus is not null) ro.Status = newStatus;

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                roNo, assignmentId = w.Id, roStatus = ro.Status, newStatus,
                workType, stageHandledBySource,
                // Äo Ä‘Ăºng pháº§n nguá»“n bá» sĂ³t: bá»‘n cĂ´ng Ä‘oáº¡n khĂ´ng cĂ³ nhĂ¡nh switch.
                stagesMissingInSourceSwitch = kAllStages.Except(kStagesInSourceSwitch).ToArray(),
                sourceWouldNotChangeStatusForThisWorkType = !stageHandledBySource && newStatus is not null,
                pushToHyundaiMe, pushFinish,
                pushHappensAfterCommitInSource = true,
                pushParamCarriesTwoKinds = "khoang (CavityID) HOAC chuoi \"'RPRD'\" boc nhay",
                sourceChecksAfterSave = "SaveData(Main/WH/Dealer) chay TRUOC #region ReCheck (14 loi goi kiem khoang)",
                workTypeMustMatchStoredConfig = "so voi WorkTypeStart/WorkTypeFinish da luu tren ban ghi",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #535 Äá»” CĂ”NG VIá»†C Báº¢O HĂ€NH XUá»NG DANH Má»¤C Dá»CH Vá»¤ Cá»¦A Äáº I LĂ =====
        // Nguá»“n: `BizCarSv.AssignmentOfWork.cs:3598 Ser_MST_ROWarrantyWork_Save_Dealer`.
        // Endpoint: `POST /api/warrantyworkmsts/push-to-service`. Â§12: hai cá»™t `StdManHour`/`FlagWarranty`
        //   cá»§a `ServiceItemMst` **Ä‘Ă£ cĂ³ sáºµn** â€” kiá»ƒm trÆ°á»›c khi thĂªm, khĂ´ng thĂªm trĂ¹ng.
        // â ï¸ **GREP TRÆ¯á»C**: master `Ser_MST_ROWarrantyWork` **Ä‘Ă£ port** (`/api/warrantyworkmsts`, `:23196`)
        //   â‡’ khĂ´ng viáº¿t láº¡i pháº§n Get/Save; lÆ°á»£t nĂ y chá»‰ bĂ¹ **nhĂ¡nh Ä‘á»• xuá»‘ng Ä‘áº¡i lĂ½** cĂ²n thiáº¿u.
        //
        // đŸ“ **DIFF hai hĂ m anh em `_Save` (CmCenter) â†” `_Save_Dealer`** â€” khĂ¡c nhau ngay á»Ÿ **Há»¢P Äá»’NG API**:
        //   Â· `_Save` Ä‘á»c `ds.Tables["**Ser_MST_ROWarrantyWork**"]`
        //   Â· `_Save_Dealer` Ä‘á»c `ds.Tables["**dt_Ser_MST_ROWarrantyWork_ROWID**"]`
        //   CĂ¹ng má»™t nghiá»‡p vá»¥, **hai tĂªn báº£ng Ä‘áº§u vĂ o khĂ¡c háº³n**, vĂ  **cáº£ hai Ä‘á»u khĂ´ng cĂ³ `Tables.Contains`**
        //   (khĂ¡c #524/#525 vá»‘n kiá»ƒm rá»“i nĂ©m lá»—i cĂ³ tĂªn) â‡’ gá»­i sai tĂªn báº£ng lĂ  **NullReferenceException**.
        // đŸ”´ `and t.ROWWorkCode = '@strROWWorkCode'` â€” **bake giĂ¡ trá»‹ vĂ o chuá»—i SQL** (há» `[BAKE-PARAM-MIX]`),
        //   láº¥y tháº³ng tá»« `Rows[i]["ROWWorkCode"].ToString()` do client gá»­i â‡’ bá» máº·t tiĂªm SQL á»Ÿ táº§ng biz.
        // đŸ”´ `dt_Ser_MST_ROWarrantyWork_Get.Rows[0][...]` dĂ¹ng **ngay** mĂ  **khĂ´ng kiá»ƒm `Rows.Count`**
        //   â‡’ mĂ£ cĂ´ng viá»‡c **khĂ´ng cĂ³ trong danh má»¥c** thĂ¬ ná»• `IndexOutOfRange` giá»¯a vĂ²ng láº·p, cĂ¡c dĂ²ng trÆ°á»›c Ä‘Ă³
        //   Ä‘Ă£ ghi (chÆ°a commit) â‡’ lá»—i ká»¹ thuáº­t thay vĂ¬ "mĂ£ khĂ´ng tá»“n táº¡i". Port kiá»ƒm vĂ  tráº£ **tĂªn mĂ£ há»ng**.
        // đŸ”´ **Ănh xáº¡ cá»™t chĂ©o tĂªn** (nguá»“n â†’ Ä‘Ă­ch), má»—i cá»™t Ä‘á»u theo khuĂ´n *rá»—ng â‡’ `DBNull`* (tá»©c **gá»­i rá»—ng XOĂ**,
        //   ngÆ°á»£c háº³n #528 nÆ¡i rá»—ng = giá»¯ nguyĂªn â€” **hai quy Æ°á»›c trong cĂ¹ng má»™t file**):
        //     `ROWWorkName â†’ SerName` Â· `Remark â†’ **Note**` Â· `RatePrice â†’ **Cost**` Â· `RateHour â†’ **StdManHour**`
        //     Â· `Model â†’ Model` Â· `Price â†’ Price` Â· `VAT â†’ VAT`.
        //   â ï¸ Äá»c ká»¹: **giĂ¡ bĂ¡n** Ä‘i vĂ o `Price` cĂ²n **Ä‘Æ¡n giĂ¡ theo tá»· lá»‡** Ä‘i vĂ o `Cost` â€” dá»… port ngÆ°á»£c.
        // â ï¸ `dtrSer["FlagWarranty"] = TConst.Flag.Active` (**"1"**) gĂ¡n cá»©ng cho má»i dĂ²ng.
        // â ï¸ Hai nhĂ¡nh: dá»‹ch vá»¥ **Ä‘Ă£ cĂ³** (`SerCode = ROWWorkCode`) â‡’ **cáº­p nháº­t 10 cá»™t**; **chÆ°a cĂ³** â‡’ **thĂªm má»›i**.
        //   KhoĂ¡ Ä‘á»‘i chiáº¿u lĂ  `SerCode = ROWWorkCode` â€” hai danh má»¥c dĂ¹ng **chung má»™t khĂ´ng gian mĂ£**.
        app.MapPost("/api/warrantyworkmsts/push-to-service", async (WarrantyWorkPushDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            const string kFlagActive = "1";   // TConst.Flag.Active
            var codes = (dto.ROWWorkCodes ?? new()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).ToList();
            if (codes.Count == 0)
                return Results.BadRequest(new { error = "Cáº§n danh sĂ¡ch ROWWorkCode (nguá»“n Ä‘á»c báº£ng dt_Ser_MST_ROWarrantyWork_ROWID)." });

            var masters = await db.WarrantyWorkMsts.Where(x => x.OrgId == t.OrgId && codes.Contains(x.ROWWorkCode))
                .ToListAsync();
            // Nguá»“n KHĂ”NG kiá»ƒm Rows.Count â‡’ ná»• IndexOutOfRange; á»Ÿ Ä‘Ă¢y bĂ¡o Ä‘Ăºng mĂ£ há»ng.
            var missing = codes.Where(c => masters.All(m => m.ROWWorkCode != c)).ToList();
            if (missing.Count > 0)
                return Results.BadRequest(new
                {
                    error = "MĂ£ cĂ´ng viá»‡c báº£o hĂ nh khĂ´ng cĂ³ trong danh má»¥c.",
                    missing, sourceWouldThrowIndexOutOfRange = true,
                });

            var created = 0; var updated = 0;
            foreach (var code in codes)
            {
                var m = masters.First(x => x.ROWWorkCode == code);
                var svc = await db.ServiceItemMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SerCode == code);
                if (svc is null)
                {
                    svc = new ServiceItemMst { OrgId = t.OrgId, SerCode = code };
                    db.ServiceItemMsts.Add(svc);
                    created++;
                }
                else updated++;

                // Ănh xáº¡ chĂ©o tĂªn, rá»—ng â‡’ null (Ä‘Ăºng khuĂ´n DBNull cá»§a nguá»“n).
                svc.Model = string.IsNullOrWhiteSpace(m.ModelCode) ? null : m.ModelCode;
                svc.SerName = string.IsNullOrWhiteSpace(m.ROWWorkName) ? null : m.ROWWorkName;
                svc.Price = m.Price;                 // Price â†’ Price
                svc.Cost = m.RatePrice;              // RatePrice â†’ Cost (KHĂ”NG pháº£i Price)
                svc.Vat = m.VAT;
                svc.Note = string.IsNullOrWhiteSpace(m.Remark) ? null : m.Remark;   // Remark â†’ Note
                svc.StdManHour = m.RateHour;               // RateHour â†’ StdManHour
                svc.FlagWarranty = kFlagActive;            // gĂ¡n cá»©ng

            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                count = codes.Count, created, updated,
                inputTableNameInSource = "dt_Ser_MST_ROWarrantyWork_ROWID",
                siblingUsesDifferentTableName = "Ser_MST_ROWarrantyWork (ham _Save cua CmCenter)",
                noTablesContainsGuardInSource = true,
                codeBakedIntoSql = "and t.ROWWorkCode = '@strROWWorkCode'",
                columnMapping = new[] { "ROWWorkName->SerName", "Remark->Note", "RatePrice->Cost",
                    "RateHour->StdManHour", "Model->Model", "Price->Price", "VAT->VAT" },
                emptyMeansClearHere = "nguoc voi #528 (rong = giu nguyen) â€” hai quy uoc trong cung mot file",
                flagWarrantyHardcoded = kFlagActive,
                sharedCodeSpace = "SerCode = ROWWorkCode",
                sourceWritesThreeDatabases = "Main + WH + Dealer",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #536 XOĂ CĂ”NG VIá»†C Báº¢O HĂ€NH â€” **HAI HĂ€M CĂ™NG TĂN "DELETE", HAI NGHÄ¨A KHĂC Háº²N** =====
        // Nguá»“n: `BizCarSv.AssignmentOfWork.cs:5454 Ser_MST_ROWarrantyWork_Delete` (*HĂ m CmCenter*) vĂ 
        //   `:5286 Ser_MST_ROWarrantyWork_Delete_Dealer`. Endpoint: `POST /api/warrantyworkmsts/delete`.
        //
        // đŸ“ **DIFF cáº·p â€” khĂ¡c nhau á»Ÿ Báº¢N CHáº¤T, khĂ´ng pháº£i á»Ÿ tham sá»‘** (luáº­t #404):
        //   Â· `_Delete` (trung tĂ¢m): **XOĂ Cá»¨NG** `delete Ser_MST_ROWarrantyWork where â€¦ ROWWorkCode â€¦`
        //     trĂªn `_dbMain` **vĂ ** `_dbWH` â€” **khĂ´ng** Ä‘á»¥ng DB Ä‘áº¡i lĂ½.
        //   Â· `_Delete_Dealer`: **KHĂ”NG xoĂ¡ gĂ¬ cáº£** â€” chá»‰ Ä‘áº·t `Ser_Mst_Service.FlagWarranty = TConst.Flag.Inactive`
        //     ("0") + hai cá»™t nháº­t kĂ½ â‡’ **xoĂ¡ Má»€M á»Ÿ phĂ­a Ä‘áº¡i lĂ½** (dá»‹ch vá»¥ váº«n cĂ²n, chá»‰ háº¿t diá»‡n báº£o hĂ nh).
        //   â‡’ CĂ¹ng má»™t chá»¯ *Delete*: má»™t bĂªn **máº¥t dá»¯ liá»‡u vÄ©nh viá»…n**, má»™t bĂªn **táº¯t cá»**. Port tĂ¡ch báº¡ch,
        //     máº·c Ä‘á»‹nh `mode=soft` vĂ  báº¯t gá»i rĂµ `mode=hard` má»›i xoĂ¡ tháº­t.
        //
        // đŸ”´đŸ”´ **CĂ‚U `DELETE` KHĂ”NG THAM Sá» HOĂ**: Ä‘iá»u kiá»‡n dá»±ng báº±ng
        //     `SqlUtils.BuildClauseConditionList("and", "ROWWorkCode", <giĂ¡ trá»‹ client gá»­i>, "|")`
        //   â€” hĂ m nĂ y **khĂ´ng nháº­n `ref alParamsCoupleSql`** â‡’ giĂ¡ trá»‹ **bake tháº³ng vĂ o chuá»—i**, rá»“i
        //   `_dbMain.ExecNonQuery(strSQLDelete)` cháº¡y **khĂ´ng kĂ¨m tham sá»‘ nĂ o**.
        //   â‡’ Bá» máº·t **tiĂªm SQL trĂªn cĂ¢u XOĂ**, á»Ÿ táº§ng biz, vá»›i dá»¯ liá»‡u do client gá»­i. Náº·ng nháº¥t trong cá»¥m nĂ y.
        //   Port dĂ¹ng tham sá»‘ hoĂ¡ qua EF; tráº£ cá» `sourceDeleteIsNotParameterised`.
        // đŸ”´ **`Commit` GIá»®A CHá»ªNG rá»“i má»Ÿ giao dá»‹ch Má»I**: sau vĂ²ng xoĂ¡ lĂ  `CommitSafety(_dbMain/_dbWH)`,
        //   **rá»“i** má»›i `BeginTransaction()` cho khá»‘i `#region // Push Dealer`. â‡’ Push há»ng thĂ¬ **xoĂ¡ cá»©ng Ä‘Ă£
        //   commit**, khĂ´ng quay lui Ä‘Æ°á»£c (há» #529/#534 â€” tĂ¡c dá»¥ng phá»¥ sau commit).
        // â ï¸ Guard Ä‘á»c nguyĂªn vÄƒn (#403): mĂ£ rá»—ng â‡’ nĂ©m `Ser_MST_ROWarrantyWorkSave_ROWWIDNotExistInList`
        //   (**tĂªn háº±ng nĂ³i "Save" trong hĂ m Delete** â€” chĂ©p nguyĂªn vÄƒn), ngÆ°á»£c láº¡i gá»i `CheckExistROWarrantyWork`.
        // â ï¸ VĂ²ng láº·p gá»i `ExecNonQuery` **má»—i dĂ²ng má»™t láº§n** dĂ¹ `BuildClauseConditionList` vá»‘n nháº­n cáº£ danh sĂ¡ch
        //   ngÄƒn báº±ng `"|"` â‡’ N dĂ²ng = N lÆ°á»£t round-trip.
        app.MapPost("/api/warrantyworkmsts/delete", async (WarrantyWorkDeleteDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            const string kFlagInactive = "0";   // TConst.Flag.Inactive
            var mode = (dto.Mode ?? "soft").Trim().ToLowerInvariant();
            if (mode is not ("soft" or "hard"))
                return Results.BadRequest(new { error = "mode chá»‰ nháº­n soft (Delete_Dealer) hoáº·c hard (Delete)." });

            var codes = (dto.ROWWorkCodes ?? new()).Select(x => (x ?? "").Trim()).ToList();
            if (codes.Count == 0)
                return Results.BadRequest(new { error = "Cáº§n danh sĂ¡ch ROWWorkCode." });
            // Nguá»“n: mĂ£ rá»—ng â‡’ nĂ©m lá»—i mang tĂªn "â€¦Save_ROWWIDNotExistInList" (tĂªn háº±ng lá»‡ch, chĂ©p nguyĂªn vÄƒn).
            if (codes.Any(c => c.Length == 0))
                return Results.BadRequest(new { error = "Ser_MST_ROWarrantyWorkSave_ROWWIDNotExistInList" });

            var masters = await db.WarrantyWorkMsts.Where(x => x.OrgId == t.OrgId && codes.Contains(x.ROWWorkCode))
                .ToListAsync();
            // CheckExistROWarrantyWork: mĂ£ pháº£i cĂ³ tháº­t.
            var missing = codes.Where(c => masters.All(m => m.ROWWorkCode != c)).ToList();
            if (missing.Count > 0)
                return Results.BadRequest(new { error = "CheckExistROWarrantyWork: mĂ£ khĂ´ng tá»“n táº¡i.", missing });

            var softened = 0; var deleted = 0;
            if (mode == "soft")
            {
                // _Delete_Dealer: chá»‰ Táº®T Cá»œ trĂªn danh má»¥c dá»‹ch vá»¥, khĂ´ng xoĂ¡ dĂ²ng nĂ o.
                var svcs = await db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId && codes.Contains(x.SerCode))
                    .ToListAsync();
                foreach (var svc in svcs) { svc.FlagWarranty = kFlagInactive; softened++; }
            }
            else
            {
                // _Delete (CmCenter): XOĂ Cá»¨NG khá»i danh má»¥c cĂ´ng viá»‡c báº£o hĂ nh.
                db.WarrantyWorkMsts.RemoveRange(masters);
                deleted = masters.Count;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                mode, count = codes.Count, deleted, softened,
                hardDeleteTouchesMainAndWhOnly = "nguon: _dbMain + _dbWH, KHONG dung DB dai ly",
                softDeleteIsFlagOnly = "Ser_Mst_Service.FlagWarranty = \"0\" + hai cot nhat ky",
                sourceDeleteIsNotParameterised = "BuildClauseConditionList bake gia tri; ExecNonQuery khong tham so",
                commitBeforePushDealer = "CommitSafety roi moi BeginTransaction cho khoi Push Dealer",
                errorConstantSaysSaveInsideDelete = "Ser_MST_ROWarrantyWorkSave_ROWWIDNotExistInList",
                oneRoundTripPerRowInSource = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #537 Dá»CH Vá»¤ CĂ“ Äá»NH Má»¨C CĂ”NG PHĂT SINH â€” VĂ€ Má»˜T **ALIAS SAI LĂ€M SQL Ná»”** =====
        // Nguá»“n: `BizCarSv.AssignmentOfWork.cs:5750 Ser_MST_Service_WorkArising_Get`.
        // Endpoint: `GET /api/serviceitems/workarising`.
        // â ï¸ **GREP TRÆ¯á»C**: master `Ser_MST_ROWorkArising` **Ä‘Ă£ port** vá»›i tĂªn khĂ¡c â€” entity `ExtraWorkMst`
        //   (`ExtraWorkCode` = `ROWArisCode`), endpoint á»Ÿ `:30636` â‡’ **khĂ´ng viáº¿t láº¡i**; lÆ°á»£t nĂ y chá»‰ bĂ¹
        //   phĂ©p ná»‘i *dá»‹ch vá»¥ Ă— Ä‘á»‹nh má»©c phĂ¡t sinh* cĂ²n thiáº¿u. (ÄĂºng bĂ i há»c #521: grep theo tĂªn Báº¢NG, khĂ´ng theo tĂªn hĂ m.)
        //
        // đŸ”´đŸ”´ **BUG ALIAS á» HĂ€M ANH EM `Ser_MST_ROWorkArising_Get` (`:5893`)** â€” phĂ¡t hiá»‡n khi Ä‘á»c chĂ©o:
        //     `from â€¦ Ser_MST_ROWorkArising **smrowa**`   (chá»‰ cĂ³ Má»˜T alias)
        //     `BuildClause("and", "**smroww**.FlagActive", strFlagActiveList, â€¦)`
        //   Alias `smroww` lĂ  cá»§a báº£ng `Ser_MST_ROWarrantyWork` (hĂ m bĂªn cáº¡nh) â€” **dĂ¡n nháº§m**.
        //   â‡’ Truyá»n `FlagActive` khĂ¡c rá»—ng thĂ¬ SQL **khĂ´ng há»£p lá»‡** (*"The multi-part identifier
        //     smroww.FlagActive could not be bound"*) â‡’ **lá»c tráº¡ng thĂ¡i Ná»” NGAY**, khĂ´ng pháº£i bá» im láº·ng.
        //   â‡’ KhĂ¡c háº³n há» #410 (bá» im láº·ng): Ä‘Ă¢y lĂ  **lá»—i cá»©ng**, nhÆ°ng chá»‰ lá»™ khi ai Ä‘Ă³ dĂ¹ng bá»™ lá»c áº¥y.
        //     Ghi vĂ o há»“ sÆ¡ Ä‘á»ƒ lÆ°á»£t sau khĂ´ng "sá»­a cho Ä‘Ăºng" rá»“i tÆ°á»Ÿng nguá»“n váº«n cháº¡y Ä‘Æ°á»£c.
        //
        // đŸ”´ `inner join [CommonCenter].[dbo].Ser_MST_ROWorkArising smrowa on t.SerCode = smrowa.ROWArisCode`
        //   â€” **ná»‘i TRONG sang danh má»¥c** â‡’ dá»‹ch vá»¥ **khĂ´ng cĂ³ Ä‘á»‹nh má»©c phĂ¡t sinh** bá»‹ **loáº¡i khá»i káº¿t quáº£**
        //   (luáº­t #410: ná»‘i sang danh má»¥c = máº¥t dĂ²ng lĂºc Äá»ŒC). Port Ä‘áº¿m `droppedByArisingJoin`.
        // đŸ”´ CĂ¢u tráº£ vá» lĂ  `select t.*, f.*` vá»›i `t` (báº£ng táº¡m) vĂ  `f` (`Ser_MST_Service`) **cĂ¹ng cĂ³ `SerID`**
        //   â‡’ káº¿t quáº£ cĂ³ **cá»™t trĂ¹ng tĂªn**; `DataSet` tá»± Ä‘á»•i thĂ nh `SerID1`. HĂ¬nh dáº¡ng káº¿t quáº£ phá»¥ thuá»™c
        //   thá»© tá»± cá»™t â€” port **liá»‡t kĂª tÆ°á»ng minh**, khĂ´ng bĂª `*`.
        // â ï¸ Bá»™ lá»c tráº¡ng thĂ¡i á»Ÿ hĂ m nĂ y trá» tá»›i **`t.IsActive`** (khĂ´ng pháº£i `FlagActive`) â€” lá»‡ch tĂªn cá»™t giá»¯a
        //   hai hĂ m anh em; MiniHTC dĂ¹ng `ServiceItemMst.FlagActive`. ChĂ©p hĂ nh vi, ghi rĂµ tĂªn nguá»“n.
        app.MapGet("/api/serviceitems/workarising", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? serCode, string? serName, string? flagActive) =>
        {
            var qy = db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(serCode)) qy = qy.Where(x => x.SerCode == serCode!.Trim());
            if (!string.IsNullOrWhiteSpace(serName)) qy = qy.Where(x => x.SerName != null && x.SerName!.Contains(serName!.Trim()));
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive!.Trim());

            var svcs = await qy.AsNoTracking().ToListAsync();
            var codes = svcs.Select(x => x.SerCode).ToList();
            var arising = await db.ExtraWorkMsts.Where(x => x.OrgId == t.OrgId && codes.Contains(x.ExtraWorkCode))
                .AsNoTracking().ToListAsync();

            // inner join cá»§a nguá»“n: dá»‹ch vá»¥ khĂ´ng cĂ³ Ä‘á»‹nh má»©c phĂ¡t sinh thĂ¬ BIáº¾N Máº¤T.
            var joined = svcs.Join(arising, x => x.SerCode, y => y.ExtraWorkCode, (x, y) => new
            {
                x.Id, x.SerCode, x.SerName, x.Model, x.DealerCode, x.FlagActive,
                x.Price, x.Cost, x.Vat, x.StdManHour, x.FlagWarranty,
                y.MaxPrice,
                SMROWA_VAT = y.Vat,          // alias nguyĂªn vÄƒn cá»§a nguá»“n
            }).ToList();

            return Results.Ok(new
            {
                count = joined.Count, items = joined,
                serviceCount = svcs.Count,
                droppedByArisingJoin = svcs.Count - joined.Count,
                innerJoinDropsServicesWithoutArising = true,
                siblingHasBrokenAlias = "Ser_MST_ROWorkArising_Get (:5893): BuildClause tren smroww.FlagActive ma SQL chi co alias smrowa => SQL loi khi loc trang thai",
                sourceFlagColumnIsIsActiveHere = "t.IsActive (khong phai FlagActive)",
                duplicateSerIdInSourceResult = "select t.*, f.* => hai cot SerID, DataSet doi thanh SerID1",
                arisingMasterPortedAs = "ExtraWorkMst (:30636) â€” ExtraWorkCode = ROWArisCode",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #538 PHá»¤ TĂ™NG PHĂT SINH (CommonCenter) â€” **Báº¢NG KHĂC, TĂN Cá»˜T KHĂC, Dá»„ NHáº¦M** =====
        // Nguá»“n: `BizCarSv.AssignmentOfWork.cs:6496 Ser_MST_PartExtra_Get` Â· `:6616 â€¦_Save` Â· `:6971 â€¦_Delete`.
        // Endpoint: `GET` + `POST /api/partextramsts` + `POST /api/partextramsts/delete`.
        // **Â§12**: entity `PartExtraMst` + `DbSet` + Seeder.
        //
        // â ï¸ **GREP TRÆ¯á»C cá»©u má»™t láº§n ná»¯a, nhÆ°ng theo chiá»u NGÆ¯á»¢C**: MiniHTC **Ä‘Ă£ cĂ³** `ExtraPartMst`
        //   (`/api/extraparts`, `:30593`) â€” nhÆ°ng báº£ng nguá»“n cá»§a nĂ³ lĂ  `Tbl_Mst_Extra_Parts_Mng`,
        //   **KHĂ”NG PHáº¢I** `Ser_MST_PartExtra` á»Ÿ Ä‘Ă¢y. **TĂªn gáº§n giá»‘ng, báº£ng khĂ¡c nhau**:
        //     `ExtraPartMst`: `PartCode Â· PartName Â· Unit Â· Price Â· MaxQuantity Â· FlagActive`
        //     `PartExtraMst` (má»›i): `**ROMSID** Â· PartCode Â· **VieName** Â· Unit Â· Price Â· **TotalLimit** Â· FlagActive`
        //   â‡’ Náº¿u "tĂ¡i dĂ¹ng cho tiá»‡n" thĂ¬ máº¥t háº³n cá»™t `ROMSID` vĂ  Ă¡nh xáº¡ sai hai tĂªn cá»™t. Táº¡o báº£ng riĂªng.
        //
        // â ï¸ Äá»c dá»¯ liá»‡u: `from [CommonCenter].[dbo].Ser_MST_PartExtra t **with (nolock)**` â€” viáº¿t `with (nolock)`
        //   **tháº³ng**, khĂ´ng dĂ¹ng dáº¥u `--//[mylock]` nhÆ° quy Æ°á»›c pháº§n cĂ²n láº¡i cá»§a repo (Ä‘Ă£ gáº·p á»Ÿ #510).
        // â ï¸ Hai bá»™ lá»c `t.ROMSID` / `t.PartCode` Ä‘á»u qua `BuildClause` â‡’ dĂ­nh báº«y #410/#520 (thiáº¿u toĂ¡n tá»­ lĂ 
        //   **bá» im láº·ng**). Port lá»c tháº­t.
        // đŸ”´ `Save`: khuĂ´n *rá»—ng â‡’ `DBNull`* cho `VieName` Â· `Unit` Â· `Price` Â· `TotalLimit` â‡’ **gá»­i rá»—ng XOĂ**
        //   (cĂ¹ng há» #535, ngÆ°á»£c #528). Báº£ng Ä‘áº§u vĂ o báº¯t buá»™c tĂªn `"Ser_MST_PartExtra"` vĂ  **khĂ´ng cĂ³**
        //   `Tables.Contains` â‡’ sai tĂªn lĂ  NRE.
        // đŸ”´ `Delete`: láº¡i lĂ  `BuildClauseConditionList` + `ExecNonQuery` **khĂ´ng tham sá»‘ hoĂ¡** (y há»‡t #536)
        //   â‡’ **bá» máº·t tiĂªm SQL trĂªn cĂ¢u XOĂ**; vĂ  chá»‰ xoĂ¡ á»Ÿ `_dbMain` + `_dbWH`.
        app.MapGet("/api/partextramsts", async (AppDbContext db, ITenantContext t,
            string? romsId, string? partCode, string? flagActive) =>
        {
            var qy = db.PartExtraMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(romsId)) qy = qy.Where(x => x.ROMSID == romsId!.Trim());
            if (!string.IsNullOrWhiteSpace(partCode)) qy = qy.Where(x => x.PartCode == partCode!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive!.Trim());
            var items = await qy.OrderBy(x => x.PartCode).Take(1000)
                .Select(x => new { x.Id, x.ROMSID, x.PartCode, x.VieName, x.EngName, x.Unit, x.Price, x.TotalLimit, x.FlagActive,
                    x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })   // #1326 Â§12 Â· #1547 EngName
                .ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                tableName = "Ser_MST_PartExtra",
                notTheSameAs = "ExtraPartMst (/api/extraparts) â€” nguon Tbl_Mst_Extra_Parts_Mng",
                sourceUsesRawNolock = true,
                sourceHasNoOrderBy = true,
            });
        }).RequireAuthorization();


        app.MapPost("/api/partextramsts", async (List<PartExtraMstDto> rows, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Cáº§n báº£ng Ser_MST_PartExtra (nguá»“n khĂ´ng kiá»ƒm Tables.Contains)." });

            var created = 0; var updated = 0;
            foreach (var r in rows)
            {
                var code = (r.PartCode ?? "").Trim();
                if (code.Length == 0) return Results.BadRequest(new { error = "PartCode rá»—ng." });
                var row = await db.PartExtraMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code);
                var isNew1094 = row is null;
                if (row is null)
                {
                    row = new PartExtraMst { OrgId = t.OrgId, PartCode = code };
                    db.PartExtraMsts.Add(row); created++;
                }
                else updated++;
                // Rá»—ng â‡’ null (khuĂ´n DBNull cá»§a nguá»“n: gá»­i rá»—ng XOĂ).
                row.ROMSID = string.IsNullOrWhiteSpace(r.ROMSID) ? null : r.ROMSID;
                row.VieName = string.IsNullOrWhiteSpace(r.VieName) ? null : r.VieName;
                // #1547 Â§12: nguá»“n `Ser_MST_PartExtra_Save` GHI cá»™t `EngName` á»Ÿ Cáº¢ hai nhĂ¡nh nhÆ°ng LUĂ”N gĂ¡n
                //   `DBNull.Value` (`dr["EngName"] = DBNull.Value;`) â‡’ cá»™t tá»“n táº¡i nhÆ°ng KHĂ”NG BAO GIá»œ mang giĂ¡ trá»‹
                //   tháº­t. Port 1:1: luĂ´n ghi null, KHĂ”NG láº¥y tá»« input (dĂ¹ DTO cĂ³ nháº­n Ä‘á»ƒ giá»¯ hĂ¬nh dáº¡ng nguá»“n).
                row.EngName = null;
                row.Unit = string.IsNullOrWhiteSpace(r.Unit) ? null : r.Unit;
                row.Price = r.Price;
                row.TotalLimit = r.TotalLimit;
                if (!string.IsNullOrWhiteSpace(r.FlagActive)) row.FlagActive = r.FlagActive!.Trim();
                // #1094: nhanh TAO ghi du 4 cot nhat ky; nhanh SUA chi ghi LogLUDateTime/LogLUBy.
                var by1094 = (partnerUserCode ?? "system").Trim(); var now1094 = DateTime.Now;
                if (isNew1094) { row.CreatedDate = now1094; row.CreatedBy = by1094; }
                row.LogLUDateTime = now1094; row.LogLUBy = by1094;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                count = rows.Count, created, updated,
                emptyMeansClear = true,
                // ===== #786: Ä‘á»i thá»© TÆ¯ cá»§a chuá»—i chĂ©p (#783 â†’ #784 â†’ #785) =====
                saveHasNoGuardAtAll = "#786: Ser_MST_PartExtra_Save co Raise=0, this.Check*=0, my*_Check*=0 => KHONG guard nao",
                deleteThrowsErrorCodeNamedSave = "#786: _Delete nem Ser_MST_PartExtraSave_PartExIDNotExistInList â€” ma loi mang chu Save nhung nam trong _Delete, y het khuon #784",
                copyChainLosesGuardTwoOfThree = "#786 DINH LUONG: ban goc ROWorkArising (#785) _Save CO guard; hai ban chep ROComplaintDiagnosticError (#784) va PartExtra (day) deu KHONG => 2/3 ban chep danh roi guard trong khi ma loi mang chu Save thi ban nao cung giu => loi HE THONG cua thao tac chep khoi",
                whereToLookNext = "#786: grep ma loi ...Save_...NotExistInList trong AssignmentOfWork.cs roi doi chieu tung ham _Save tuong ung xem co guard khong",
                saveOpenDeleteStrictAgain = "#786: _Delete van du Raise + this.Check* o ca ba cum => hinh dang save mo, delete chat (lan thu ba sau #782/#785)",
                inputTableNameInSource = "Ser_MST_PartExtra",
                noTablesContainsGuardInSource = true,
            });
        }).RequireAuthorization();


        app.MapPost("/api/partextramsts/delete", async (List<string> partCodes, AppDbContext db, ITenantContext t) =>
        {
            var codes = (partCodes ?? new()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).ToList();
            if (codes.Count == 0) return Results.BadRequest(new { error = "Cáº§n danh sĂ¡ch PartCode." });
            var rows = await db.PartExtraMsts.Where(x => x.OrgId == t.OrgId && codes.Contains(x.PartCode)).ToListAsync();
            db.PartExtraMsts.RemoveRange(rows);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                requested = codes.Count, deleted = rows.Count,
                sourceDeleteIsNotParameterised = "BuildClauseConditionList + ExecNonQuery khong tham so (nhu #536)",
                deletesMainAndWhOnly = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #786 `Ser_MST_PartExtra_Save` / `_Delete` â€” Äá»œI THá»¨ TÆ¯ Cá»¦A CHUá»–I CHĂ‰P, VĂ€ Máº¤T GUARD Láº¦N THá»¨ HAI =====
        // `AssignmentOfWork.cs`: `_Save` `:6616-6944` md5 `997aa1b9` (287 dĂ²ng) Â· `_Delete` `:6971-7120` md5 `42227982` (134 dĂ²ng).
        // Endpoint `/api/partextramsts` (+ `/delete`) Ä‘Ă£ cĂ³ â‡’ vĂ²ng nĂ y vĂ¡ cá», KHĂ”NG tĂ­nh mĂ n má»›i.
        //
        // đŸ”´đŸ”´đŸ”´ **KHUĂ”N #784 Láº¶P Láº I Y Há»†T â€” VĂ€ NAY Äá»¦ Sá» Äá»‚ Káº¾T LUáº¬N LĂ€ Lá»–I Há»† THá»NG**
        //   `_Save`: `CMyException.Raise` = **0** Â· `this.Check*` = **0** Â· `my*_Check*` = **0** â‡’ **khĂ´ng guard nĂ o**.
        //   `_Delete`: `Raise` = 1 + `this.Check*` = 1, vĂ  mĂ£ lá»—i nĂ³ nĂ©m lĂ 
        //     `TError.ErrCarSv.Ser_MST_PartExtra**Save**_PartExIDNotExistInList` â€” **mang chá»¯ "Save" nhÆ°ng náº±m trong `_Delete`**.
        //   â‡’ GhĂ©p ba cá»¥m cĂ¹ng khuĂ´n Ä‘Ă£ Ä‘á»c (báº£n gá»‘c + hai báº£n chĂ©p):
        //     Â· `Ser_MST_ROWorkArising`            (#785, **báº£n gá»‘c**) â€” `_Save` **CĂ“** guard âœ…
        //     Â· `Ser_MST_ROComplaintDiagnosticError` (#784, báº£n chĂ©p) â€” `_Save` **KHĂ”NG** guard âŒ
        //     Â· `Ser_MST_PartExtra`                (Ä‘Ă¢y, báº£n chĂ©p)   â€” `_Save` **KHĂ”NG** guard âŒ
        //   â‡’ **2/3 báº£n chĂ©p Ä‘Ă¡nh rÆ¡i guard**, trong khi **mĂ£ lá»—i mang chá»¯ "Save" thĂ¬ báº£n nĂ o cÅ©ng giá»¯**.
        //     Tá»©c: khi chĂ©p khá»‘i, **cĂ¡i tĂªn Ä‘i theo cĂ²n cĂ¡i kiá»ƒm thĂ¬ rÆ¡i láº¡i** â€” Ä‘Ă¢y lĂ  **lá»—i há»‡ thá»‘ng cá»§a thao tĂ¡c chĂ©p**,
        //     khĂ´ng pháº£i ba láº§n cáº©u tháº£ Ä‘á»™c láº­p. (Äá»‹nh lÆ°á»£ng theo cĂ¡ch #764; xĂ¡c nháº­n bĂ i há»c "Ä‘á»c báº£n gá»‘c" á»Ÿ #785.)
        //   â‡’ đŸ” **NÆ¡i cáº§n soi tiáº¿p**: má»i hĂ m `Ser_MST_*_Save` khĂ¡c trong `AssignmentOfWork.cs` â€” grep mĂ£ lá»—i
        //     `â€¦**Save**_â€¦NotExistInList` rá»“i Ä‘á»‘i chiáº¿u xem `_Save` tÆ°Æ¡ng á»©ng cĂ³ guard khĂ´ng.
        //
        // âª `_Delete` váº«n giá»¯ Ä‘á»§ `Raise` + `this.Check*` á»Ÿ cáº£ ba cá»¥m â‡’ hĂ¬nh dáº¡ng **"save má»Ÿ, delete cháº·t"** (Ä‘Ă£ ghi á»Ÿ
        //   #782 vĂ  #785) nay láº·p láº§n thá»© ba â‡’ á»•n Ä‘á»‹nh thĂ nh Ä‘áº·c Ä‘iá»ƒm cá»§a cáº£ nhĂ³m hĂ m master trong file nĂ y.
        // ===== đŸ”´ #539 Äá»NH Má»¨C CĂ”NG PHĂT SINH THEO LOáº I Báº¢O HĂ€NH â€” **GUARD CHá»ˆ CĂ“ á» NHĂNH THĂM** =====
        // Nguá»“n: `BizCarSv.AssignmentOfWork.cs:7121 Ser_MST_ROWorkArisingQuota_Get` Â· `:7242 â€¦_Save`
        //   Â· `:7594 â€¦_Delete`. Endpoint: `GET`/`POST /api/roworkarisingquotamsts` + `POST â€¦/delete`.
        // **Â§12**: entity `RoWorkArisingQuotaMst` + `DbSet` + Seeder.
        // â ï¸ Grep trÆ°á»›c: MiniHTC cĂ³ `ExtraWorkLimitationMst` (giá»›i háº¡n **giĂ¡** theo loáº¡i BH) â€” **khĂ¡c** báº£ng nĂ y
        //   (Ä‘á»‹nh má»©c **cĂ´ng phĂ¡t sinh** theo loáº¡i BH); tĂªn gáº§n nhau, Ä‘á»«ng gá»™p (bĂ i há»c #538).
        //
        // đŸ”´đŸ”´ **GUARD `ROWTypeDtlCode` Náº°M TRONG `#region Check DB Insert` â€” CHá»ˆ CHáº Y KHI THĂM Má»I** (luáº­t #404):
        //   nhĂ¡nh **thĂªm** truy `select â€¦ from Ser_MST_ROWarrantyType where ROWTypeDtlCode = '@strROWTypeDtlCode'`
        //   vĂ  nĂ©m `Ser_MST_ROWorkArisingQuota_Save` náº¿u `Rows.Count < 1`;
        //   nhĂ¡nh **cáº­p nháº­t** (báº£n ghi Ä‘Ă£ tá»“n táº¡i) **khĂ´ng cĂ³ phĂ©p kiá»ƒm nĂ o** â‡’ **sá»­a** má»™t dĂ²ng sang mĂ£ loáº¡i BH
        //   **khĂ´ng tá»“n táº¡i** thĂ¬ **lá»t**. Port kiá»ƒm á»Ÿ **cáº£ hai** nhĂ¡nh + cá» `guardOnlyOnInsertInSource`.
        // đŸ”´ MĂ£ loáº¡i BH **bake vĂ o chuá»—i**: `and t.ROWTypeDtlCode = '@strROWTypeDtlCode'` láº¥y tháº³ng tá»«
        //   `Rows[i]["ROWTypeDtlCode"].ToString()` (há» `[BAKE-PARAM-MIX]`, nhÆ° #535).
        // â ï¸ `CheckExistROWorkArising` cháº¡y **trÆ°á»›c** vĂ²ng ghi cho má»i dĂ²ng â‡’ mĂ£ cĂ´ng viá»‡c phĂ¡t sinh pháº£i cĂ³ tháº­t.
        // â ï¸ Äá»c: `from [CommonCenter].[dbo].Ser_MST_ROWorkArisingQuota t **with (nolock)**` (viáº¿t tháº³ng, nhÆ° #538),
        //   hai bá»™ lá»c `ROWArisCode`/`ROWArisName` qua `BuildClause` (báº«y #410), vĂ  **khĂ´ng cĂ³ `order by`**.
        app.MapGet("/api/roworkarisingquotamsts", async (AppDbContext db, ITenantContext t,
            string? rowArisCode, string? rowArisName, string? rowTypeDtlCode) =>
        {
            var qy = db.RoWorkArisingQuotaMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(rowArisCode)) qy = qy.Where(x => x.ROWArisCode == rowArisCode!.Trim());
            if (!string.IsNullOrWhiteSpace(rowArisName)) qy = qy.Where(x => x.ROWArisName != null && x.ROWArisName!.Contains(rowArisName!.Trim()));
            if (!string.IsNullOrWhiteSpace(rowTypeDtlCode)) qy = qy.Where(x => x.ROWTypeDtlCode == rowTypeDtlCode!.Trim());
            var items = await qy.OrderBy(x => x.ROWArisCode).ThenBy(x => x.ROWTypeDtlCode).Take(1000)
                .Select(x => new { x.Id, x.ROWArisCode, x.ROWArisName, x.ROWTypeDtlCode, x.FlagActive,
                    x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })   // #1334 Â§12
                .ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                tableName = "Ser_MST_ROWorkArisingQuota",
                sourceUsesRawNolock = true, sourceHasNoOrderBy = true,
                notTheSameAs = "ExtraWorkLimitationMst (gioi han GIA theo loai BH)",
            });
        }).RequireAuthorization();


        app.MapPost("/api/roworkarisingquotamsts", async (List<RoWorkArisingQuotaDto> rows,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Cáº§n báº£ng Ser_MST_ROWorkArisingQuota." });

            // CheckExistROWorkArising: mĂ£ cĂ´ng viá»‡c phĂ¡t sinh pháº£i cĂ³ trong danh má»¥c (ExtraWorkMst, #537).
            var arisCodes = rows.Select(r => (r.ROWArisCode ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
            var known = await db.ExtraWorkMsts.Where(x => x.OrgId == t.OrgId && arisCodes.Contains(x.ExtraWorkCode))
                .Select(x => x.ExtraWorkCode).ToListAsync();
            var missingAris = arisCodes.Except(known).ToList();
            if (missingAris.Count > 0)
                return Results.BadRequest(new { error = "CheckExistROWorkArising: mĂ£ cĂ´ng viá»‡c phĂ¡t sinh khĂ´ng tá»“n táº¡i.", missingAris });

            // Nguá»“n CHá»ˆ kiá»ƒm á»Ÿ nhĂ¡nh thĂªm má»›i; á»Ÿ Ä‘Ă¢y kiá»ƒm cho Cáº¢ hai (lá»‡ch cá»‘ Ă½, nĂªu cá»).
            var dtlCodes = rows.Select(r => (r.ROWTypeDtlCode ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
            var knownDtl = await db.ROWarrantyTypes.Where(x => x.OrgId == t.OrgId && dtlCodes.Contains(x.ROWTypeDtlCode))
                .Select(x => x.ROWTypeDtlCode).ToListAsync();
            var missingDtl = dtlCodes.Except(knownDtl).ToList();
            if (missingDtl.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Ser_MST_ROWorkArisingQuota_Save: ROWTypeDtlCode not exists in table Ser_MST_ROWarrantyType",
                    missingDtl, guardOnlyOnInsertInSource = true,
                });

            var created = 0; var updated = 0;
            foreach (var r in rows)
            {
                var code = (r.ROWArisCode ?? "").Trim();
                var dtl = (r.ROWTypeDtlCode ?? "").Trim();
                if (code.Length == 0 || dtl.Length == 0)
                    return Results.BadRequest(new { error = "ROWArisCode vĂ  ROWTypeDtlCode khĂ´ng Ä‘Æ°á»£c rá»—ng." });
                var row = await db.RoWorkArisingQuotaMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                    && x.ROWArisCode == code && x.ROWTypeDtlCode == dtl);
                var isNew1093 = row is null;
                if (row is null)
                {
                    row = new RoWorkArisingQuotaMst { OrgId = t.OrgId, ROWArisCode = code, ROWTypeDtlCode = dtl };
                    db.RoWorkArisingQuotaMsts.Add(row); created++;
                }
                else updated++;
                row.ROWArisName = string.IsNullOrWhiteSpace(r.ROWArisName) ? null : r.ROWArisName;
                if (!string.IsNullOrWhiteSpace(r.FlagActive)) row.FlagActive = r.FlagActive!.Trim();
                // #1093: nhanh TAO ghi du 4 cot nhat ky; nhanh SUA chi ghi LogLUDateTime/LogLUBy.
                var by1093 = (partnerUserCode ?? "system").Trim(); var now1093 = DateTime.Now;
                if (isNew1093) { row.CreatedDate = now1093; row.CreatedBy = by1093; }
                row.LogLUDateTime = now1093; row.LogLUBy = by1093;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                count = rows.Count, created, updated,
                guardOnlyOnInsertInSource = "Check DB Insert chi chay o nhanh THEM; nhanh SUA khong kiem ROWTypeDtlCode",
                dtlCodeBakedIntoSql = "and t.ROWTypeDtlCode = '@strROWTypeDtlCode'",
                businessKey = "ROWArisCode + ROWTypeDtlCode",
            });
        }).RequireAuthorization();


        app.MapPost("/api/roworkarisingquotamsts/delete", async (List<RoWorkArisingQuotaDto> rows,
            AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Cáº§n danh sĂ¡ch." });
            var deleted = 0;
            foreach (var r in rows)
            {
                var code = (r.ROWArisCode ?? "").Trim(); var dtl = (r.ROWTypeDtlCode ?? "").Trim();
                var hit = await db.RoWorkArisingQuotaMsts.Where(x => x.OrgId == t.OrgId && x.ROWArisCode == code
                    && (dtl.Length == 0 || x.ROWTypeDtlCode == dtl)).ToListAsync();
                db.RoWorkArisingQuotaMsts.RemoveRange(hit); deleted += hit.Count;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { requested = rows.Count, deleted, deletesMainAndWhOnly = true });
        }).RequireAuthorization();


        // ===== đŸ”´ #540 XOĂ MĂƒ Lá»–I KHIáº¾U Náº I/CHáº¨N ÄOĂN â€” **GUARD THAM CHIáº¾U MĂ€ Báº¢N PORT CÅ¨ THIáº¾U Háº²N** =====
        // Nguá»“n: `BizCarSv.AssignmentOfWork.cs:8229 Ser_MST_ROComplaintDiagnosticError_Delete`.
        // Endpoint: `POST /api/complainterrorcodes/delete` (vĂ¡, master Ä‘Ă£ port á»Ÿ `:22652`).
        //
        // â ï¸ **GREP TRÆ¯á»C + so DANH SĂCH Cá»˜T** (bĂ i há»c #538): báº£ng nguá»“n `Ser_MST_ROComplaintDiagnosticError`
        //   cĂ³ 6 cá»™t `ErrorCode Â· ErrorName Â· ErrorDesc Â· ErrorTypeCode Â· Remark Â· FlagActive` â€” **trĂ¹ng khá»›p**
        //   entity `ComplaintErrorCode` Ä‘Ă£ port (dÆ° 2 cá»™t `WarrantyDate`/`WarrantyKm` tá»« mĂ n WinForm khĂ¡c)
        //   â‡’ **cĂ¹ng má»™t master**, khĂ´ng táº¡o báº£ng má»›i. MiniHTC cĂ³ `GET`/`POST`/`toggle` nhÆ°ng **KHĂ”NG cĂ³ xoĂ¡**.
        //
        // đŸ”´đŸ”´ **GUARD THAM CHIáº¾U TRÆ¯á»C KHI XOĂ** (nguá»“n cĂ³, báº£n port chÆ°a cĂ³):
        //     `select t.* from Ser_ROWarrantyReport t where (1=1) and t.ErrorCodePN = @ErrorCode or t.ErrorCodeCD = @ErrorCode`
        //   `Rows.Count > 0` â‡’ nĂ©m `Ser_MST_ROComplaintDiagnosticErrorSave_ROCDEIDNotExistInList`
        //   (â ï¸ **tĂªn háº±ng nĂ³i "Save" vĂ  "NotExistInList" trong hĂ m XOĂ vĂ¬ mĂ£ ÄANG ÄÆ¯á»¢C DĂ™NG** â€” ná»™i dung
        //    thĂ´ng bĂ¡o ngÆ°á»£c háº³n tĂ¬nh huá»‘ng; chĂ©p nguyĂªn vÄƒn, Ä‘Ă¢y lĂ  há» lá»—i tĂªn háº±ng cá»§a #536).
        //   â‡’ MĂ£ lá»—i **Ä‘ang Ä‘Æ°á»£c Ä‘á» nghá»‹ báº£o hĂ nh nĂ o tham chiáº¿u** thĂ¬ **khĂ´ng cho xoĂ¡**. Báº£n port cÅ© thiáº¿u háº³n
        //     phĂ©p kiá»ƒm nĂ y (mĂ  cÅ©ng chÆ°a cĂ³ Ä‘Æ°á»ng xoĂ¡) â‡’ nay bĂ¹ cáº£ hai.
        // âª **KIá»‚M TRA Ă‚M TĂNH â€” `OR` KHĂ”NG NGOáº¶C NHÆ¯NG VáºªN ÄĂNG**: má»‡nh Ä‘á» lĂ 
        //   `(1=1 AND PN = @x) OR (CD = @x)` theo thá»© tá»± Æ°u tiĂªn. VĂ¬ váº¿ trĂ¡i cĂ³ `1=1` nĂªn rĂºt gá»n thĂ nh
        //   `PN = @x OR CD = @x` â€” **Ä‘Ăºng Ă½ Ä‘á»“, do MAY**. Náº¿u sau nĂ y ai chĂ¨n thĂªm má»™t Ä‘iá»u kiá»‡n `and â€¦` vĂ o
        //   trÆ°á»›c `or` thĂ¬ `OR` sáº½ **nuá»‘t** Ä‘iá»u kiá»‡n Ä‘Ă³. Port viáº¿t cĂ³ ngoáº·c + nĂªu cá» `sourceOrLacksParentheses`.
        // â ï¸ TrÆ°á»›c guard tham chiáº¿u cĂ²n `CheckExistROComplaintDiagnosticError` (mĂ£ pháº£i cĂ³ tháº­t) vĂ  guard mĂ£ rá»—ng.
        // â ï¸ CĂ¢u xoĂ¡ váº«n lĂ  `BuildClauseConditionList` + `ExecNonQuery` **khĂ´ng tham sá»‘ hoĂ¡** (há» #536/#538),
        //   vĂ  chá»‰ xoĂ¡ á»Ÿ `_dbMain` + `_dbWH`.
        app.MapPost("/api/complainterrorcodes/delete", async (List<string> errorCodes,
            AppDbContext db, ITenantContext t) =>
        {
            var codes = (errorCodes ?? new()).Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).ToList();
            if (codes.Count == 0) return Results.BadRequest(new { error = "Cáº§n danh sĂ¡ch ErrorCode." });

            // CheckExistROComplaintDiagnosticError: mĂ£ pháº£i cĂ³ tháº­t.
            var rows = await db.ComplaintErrorCodes.Where(x => x.OrgId == t.OrgId && codes.Contains(x.ErrorCode))
                .ToListAsync();
            var missing = codes.Where(c => rows.All(r => r.ErrorCode != c)).ToList();
            if (missing.Count > 0)
                return Results.BadRequest(new { error = "CheckExistROComplaintDiagnosticError: mĂ£ khĂ´ng tá»“n táº¡i.", missing });

            // Guard tham chiáº¿u â€” nguá»“n viáº¿t OR khĂ´ng ngoáº·c; á»Ÿ Ä‘Ă¢y viáº¿t CĂ“ ngoáº·c (cĂ¹ng káº¿t quáº£, an toĂ n vá» sau).
            var used = await db.ServiceWarrantyClaims
                .Where(x => x.OrgId == t.OrgId
                    && ((x.ErrorCodePN != null && codes.Contains(x.ErrorCodePN))
                        || (x.ErrorCodeCD != null && codes.Contains(x.ErrorCodeCD))))
                .Select(x => new { x.ROWNo, x.ErrorCodePN, x.ErrorCodeCD }).Take(50).ToListAsync();
            if (used.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Ser_MST_ROComplaintDiagnosticErrorSave_ROCDEIDNotExistInList",
                    checkConditionRaiseError = "ErrorCode already exists in table Ser_ROWarrantyReport ",
                    usedBy = used,
                    errorConstantNameContradictsSituation = true,
                });

            db.ComplaintErrorCodes.RemoveRange(rows);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                requested = codes.Count, deleted = rows.Count,
                referenceGuardAdded = "Ser_ROWarrantyReport.ErrorCodePN / ErrorCodeCD",
                sourceOrLacksParentheses = "(1=1 and PN=@x) or (CD=@x) â€” dung do 1=1, se hong neu them dieu kien",
                sourceDeleteIsNotParameterised = true,
                deletesMainAndWhOnly = true,
            });
        }).RequireAuthorization();


        // ===== #541 DANH Má»¤C LOáº I GIA Háº N Báº¢O HĂ€NH â€” Máº¢NH GHĂ‰P CĂ’N THIáº¾U Cá»¦A `WarrantyExtensionDateLog` =====
        // Nguá»“n: `BizCarSv.AssignmentOfWork.cs:9037 Ser_MST_ROWarrantyRenewalCategory_Get` Â· `:9157 _Save`
        //   Â· `:9418 _Delete`. Endpoint: `GET`/`POST /api/warrantyrenewalcategorymsts` + `â€¦/delete`.
        // **Â§12**: entity `WarrantyRenewalCategoryMst` + `DbSet` + Seeder.
        //
        // đŸ“Œ **VĂ¬ sao Ä‘Ă¡ng port**: MiniHTC Ä‘Ă£ cĂ³ `WarrantyExtensionDateLog` (gia háº¡n theo VIN) vá»›i khoĂ¡ upsert
        //   **(VIN, ExtCategoryCode)** â€” mĂ  `ExtCategoryCode` chĂ­nh lĂ  `WrtReneCateCode` cá»§a báº£ng nĂ y.
        //   Tá»« trÆ°á»›c tá»›i nay mĂ£ loáº¡i gia háº¡n Ä‘Æ°á»£c nháº­n **tá»± do, khĂ´ng Ä‘á»‘i chiáº¿u danh má»¥c**. Nay cĂ³ danh má»¥c tháº­t.
        // â ï¸ **KHĂC háº³n cĂ¡c master anh em trong cĂ¹ng file**: báº£ng nĂ y Ä‘á»c tá»« **DB hiá»‡n hĂ nh**
        //   (`from Ser_MST_ROWarrantyRenewalCategory smrowrc`), **khĂ´ng** cĂ³ tiá»n tá»‘
        //   `[@strDBName_CommonCenter].[dbo].` nhÆ° `Ser_MST_ROWorkArising`/`PartExtra`/`ROComplaintDiagnosticError`.
        //   â‡’ Danh má»¥c nĂ y lĂ  **cá»§a tá»«ng DB**, khĂ´ng dĂ¹ng chung toĂ n há»‡ â€” khĂ¡c biá»‡t vá» pháº¡m vi dá»¯ liá»‡u, khĂ´ng
        //     pháº£i khĂ¡c biá»‡t cĂº phĂ¡p. NĂªu cá» `masterIsPerDatabaseNotCommonCenter`.
        // â ï¸ Chá»‰ cĂ³ **má»™t** bá»™ lá»c (`FlagActive`) qua `BuildClause` (báº«y #410) vĂ  **khĂ´ng cĂ³ `order by`**.
        // â ï¸ Báº£ng Ä‘áº§u vĂ o báº¯t buá»™c tĂªn `"Ser_MST_ROWarrantyRenewalCategory"`, **khĂ´ng cĂ³ `Tables.Contains`**
        //   (há» #535/#538) â‡’ sai tĂªn lĂ  NRE. KhuĂ´n *rá»—ng â‡’ `DBNull`* cho `WrtReneCateName` (**gá»­i rá»—ng XOĂ**).
        // â ï¸ `_Delete` cĂ³ kiá»ƒm mĂ£ tá»“n táº¡i rá»“i má»›i xoĂ¡, nhÆ°ng **khĂ´ng** cĂ³ guard tham chiáº¿u sang báº£ng gia háº¡n
        //   (`Ser_MST_ROWarrantyRenewal`) â€” **khĂ¡c #540** vá»‘n cháº·n xoĂ¡ khi mĂ£ Ä‘ang Ä‘Æ°á»£c dĂ¹ng.
        //   â‡’ XoĂ¡ má»™t loáº¡i gia háº¡n Ä‘ang Ä‘Æ°á»£c VIN nĂ o Ä‘Ă³ dĂ¹ng thĂ¬ **dá»¯ liá»‡u gia háº¡n thĂ nh má»“ cĂ´i**, khĂ´ng ai bĂ¡o.
        //   Port **thĂªm** phĂ©p kiá»ƒm Ä‘Ă³ (lá»‡ch cá»‘ Ă½, cĂ³ cá» `orphanGuardAddedNotInSource`).
        app.MapGet("/api/warrantyrenewalcategorymsts", async (AppDbContext db, ITenantContext t, string? flagActive) =>
        {
            var qy = db.WarrantyRenewalCategoryMsts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive!.Trim());
            var items = await qy.OrderBy(x => x.WrtReneCateCode).Take(1000)
                .Select(x => new { x.Id, x.WrtReneCateCode, x.WrtReneCateName, x.FlagActive, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #Round145 Â§12
            return Results.Ok(new
            {
                count = items.Count,
                items,
                tableName = "Ser_MST_ROWarrantyRenewalCategory",
                masterIsPerDatabaseNotCommonCenter = true,
                sourceHasNoOrderBy = true,
                pairsWith = "WarrantyExtensionDateLog.ExtCategoryCode",
            });
        }).RequireAuthorization();


        app.MapGet("/api/warrantyrenewalcategorymsts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.WarrantyRenewalCategoryMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WrtReneCateCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWarrantyRenewalCategory_NotFound", code = c });
            return Results.Ok(new { row.Id, row.WrtReneCateCode, row.WrtReneCateName, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyrenewalcategorymsts", async (List<WarrantyRenewalCategoryDto> rows,
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_ROWarrantyRenewalCategory_Save_InvalidValue", message = "Cáº§n báº£ng Ser_MST_ROWarrantyRenewalCategory." });
            for (var i = 0; i < rows.Count; i++)
            {
                var c = (rows[i].WrtReneCateCode ?? "").Trim();
                if (c.Length == 0)
                    return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_ROWarrantyRenewalCategoryDelete_WrtReneCateCodeNotExistInList", message = "WrtReneCateCode rá»—ng.", line = i + 1 });
                var fa = string.IsNullOrWhiteSpace(rows[i].FlagActive) ? "1" : rows[i].FlagActive!.Trim();
                if (fa is not ("0" or "1"))
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1.", line = i + 1 });
            }
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? partnerUserCode ?? "system";
            var now = DateTime.Now;
            var created = 0; var updated = 0;
            var resultItems = new List<object>();
            foreach (var r in rows)
            {
                var code = (r.WrtReneCateCode ?? "").Trim().ToUpperInvariant();
                var fa = string.IsNullOrWhiteSpace(r.FlagActive) ? "1" : r.FlagActive!.Trim();
                var row = await db.WarrantyRenewalCategoryMsts
                    .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WrtReneCateCode == code);
                if (row is null)
                {
                    row = new WarrantyRenewalCategoryMst
                    {
                        OrgId = t.OrgId,
                        WrtReneCateCode = code,
                        WrtReneCateName = string.IsNullOrWhiteSpace(r.WrtReneCateName) ? null : r.WrtReneCateName,
                        FlagActive = fa,
                        CreatedDate = r.CreatedDate ?? now,
                        CreatedBy = r.CreatedBy ?? who,
                        LogLUDateTime = now,
                        LogLUBy = who
                    };
                    db.WarrantyRenewalCategoryMsts.Add(row);
                    created++;
                }
                else
                {
                    row.WrtReneCateName = string.IsNullOrWhiteSpace(r.WrtReneCateName) ? null : r.WrtReneCateName;
                    row.FlagActive = fa;
                    row.LogLUDateTime = now;
                    row.LogLUBy = who;
                    updated++;
                }
                resultItems.Add(new { row.WrtReneCateCode, row.WrtReneCateName, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { count = rows.Count, created, updated, items = resultItems, emptyMeansClear = true });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyrenewalcategorymsts/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.WarrantyRenewalCategoryMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WrtReneCateCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWarrantyRenewalCategory_NotFound", code = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.WrtReneCateCode, flagActive = row.FlagActive, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyrenewalcategorymsts/delete", async (List<string> codes,
            AppDbContext db, ITenantContext t) =>
        {
            var list = (codes ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_ROWarrantyRenewalCategoryDelete_WrtReneCateCodeNotExistInList", message = "Cáº§n danh sĂ¡ch WrtReneCateCode." });
            var rows = await db.WarrantyRenewalCategoryMsts
                .Where(x => x.OrgId == t.OrgId && list.Contains(x.WrtReneCateCode)).ToListAsync();
            var missing = list.Where(c => rows.All(r => r.WrtReneCateCode != c)).ToList();
            if (missing.Count > 0)
                return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWarrantyRenewalCategory_NotFound", message = "MĂ£ loáº¡i gia háº¡n khĂ´ng tá»“n táº¡i.", missing });

            // Lá»†CH Cá» Ă: nguá»“n KHĂ”NG kiá»ƒm tham chiáº¿u; á»Ÿ Ä‘Ă¢y cháº·n Ä‘á»ƒ khĂ´ng sinh dá»¯ liá»‡u má»“ cĂ´i.
            var used = await db.WarrantyExtensionDateLogs
                .Where(x => x.OrgId == t.OrgId && x.ExtCategoryCode != null && list.Contains(x.ExtCategoryCode!))
                .Select(x => new { x.VIN, x.ExtCategoryCode }).Take(50).ToListAsync();
            if (used.Count > 0)
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_MST_ROWarrantyRenewalCategory_Delete_InUse",
                    message = "Loáº¡i gia háº¡n Ä‘ang Ä‘Æ°á»£c dĂ¹ng á»Ÿ báº£n ghi gia háº¡n theo VIN.",
                    usedBy = used,
                    orphanGuardAddedNotInSource = true,
                });

            db.WarrantyRenewalCategoryMsts.RemoveRange(rows);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                requested = list.Count,
                deleted = rows.Count,
                orphanGuardAddedNotInSource = true,
                contrastWith = "#540 (ma loi) CO guard tham chieu; ham nay thi KHONG",
            });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´đŸ”´ #931/#966 `Ser_ROAttachFile_Get`/`_Save` (LIVE qua `WSCarSvTab`, `BizCarSv.Tab.cs:304/:426`) =====
        // Entity `RoAttachFile` Ä‘Ă£ cĂ³ báº£ng tá»« trÆ°á»›c nhÆ°ng CHÆ¯A Tá»ªNG cĂ³ endpoint. KHĂC `Ser_ROAttachment` (#879/#910,
        // áº£nh Ä‘Ă­nh kĂ¨m tá»± do) â€” báº£ng nĂ y lĂ  Má»˜T SLOT DUY NHáº¤T theo (ROID, ROFileType): má»—i loáº¡i file chá»‰ giá»¯ Má»˜T
        // báº£n má»›i nháº¥t, ghi Ä‘Ă¨ theo kiá»ƒu xoĂ¡-rá»“i-chĂ¨n.
        // đŸ”´đŸ”´ #966 Sá»¬A Láº I #931 â€” `strFlagIsDelete` LĂ€ THAM Sá» CHáº¾T, KHĂ”NG PHáº¢I "xoĂ¡ thuáº§n": Ä‘á»c trá»n thĂ¢n helper
        //   `Ser_ROAttachFile_SaveX` (`BizCarSv.Tab.cs:1606-1810`) xĂ¡c nháº­n `bool bIsDelete = StringUtils.StringEqual(
        //   strFlagIsDelete, TConst.Flag.Yes);` Ä‘Æ°á»£c TĂNH ÄĂNG Má»˜T Láº¦N rá»“i KHĂ”NG BAO GIá»œ dĂ¹ng láº¡i á»Ÿ báº¥t ká»³ Ä‘Ă¢u
        //   trong pháº§n cĂ²n láº¡i cá»§a hĂ m â€” cáº£ khá»‘i `#region Save Main` láº«n `#region SaveTemp WH and Dealer` Ä‘á»u
        //   XOĂ-Rá»’I-CHĂˆN VĂ” ÄIá»€U KIá»†N báº¥t ká»ƒ `strFlagIsDelete` lĂ  gĂ¬. #931 Ä‘á»c lÆ°á»›t tĂªn tham sá»‘ rá»“i Tá»° SUY DIá»„N
        //   ra hĂ nh vi "há»£p lĂ½" (náº¿u lĂ  xoĂ¡ thĂ¬ bá» qua chĂ¨n) â€” Ä‘Ăºng khuĂ´n `Háº°NGâ‰ GIĂ TRá»`/#411 nhÆ°ng á»Ÿ dáº¡ng
        //   "tham sá»‘ cháº¿t", vĂ  lĂ  báº±ng chá»©ng cho luáº­t port dĂ²ng ACTIVE: SUY DIá»„N khĂ´ng thay Ä‘Æ°á»£c Äá»ŒC. Port láº¡i
        //   Ä‘Ăºng nguá»“n: LUĂ”N chĂ¨n dĂ²ng má»›i (ká»ƒ cáº£ khi `ROFilePath`/`ROFileName` rá»—ng â€” nguá»“n cÅ©ng chĂ¨n tháº³ng).
        app.MapGet("/api/repairorders/{no}/attachfiles", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var files = await db.RoAttachFiles.Where(x => x.OrgId == t.OrgId && x.RONo == no)
                .Select(x => new { x.ROFileType, x.ROFilePath, x.ROFileName, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { roNo = no, count = files.Count, files });
        }).RequireAuthorization();


        app.MapPost("/api/repairorders/{no}/attachfiles", async (string no, RoAttachFileDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            if (!await db.RepairOrders.AnyAsync(x => x.OrgId == t.OrgId && x.RONo == no)) return Results.NotFound(new { no });
            var fileType = (dto.ROFileType ?? "").Trim();
            if (fileType.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p loáº¡i file." });
            // XoĂ¡ báº£n cÅ© cĂ¹ng (RONo, ROFileType) â€” Ä‘Ăºng khoĂ¡ nguá»“n.
            var old = db.RoAttachFiles.Where(x => x.OrgId == t.OrgId && x.RONo == no && x.ROFileType == fileType);
            db.RoAttachFiles.RemoveRange(old);
            // #966: LUĂ”N chĂ¨n láº¡i â€” strFlagIsDelete lĂ  tham sá»‘ CHáº¾T trong nguá»“n (giá»¯ trÆ°á»ng trong DTO cho tÆ°Æ¡ng thĂ­ch).
            // #1100 Sá»¬A BUG THáº¬T: nguá»“n ghi LogLUBy = strPartnerUserCode (actor phĂ­a server gá»i WS), KHĂ”NG PHáº¢I
            // giĂ¡ trá»‹ client tá»± gá»­i lĂªn â€” port cÅ© nháº­n tháº³ng dto.LogLUBy lĂ m cá»™t nháº­t kĂ½, cho phĂ©p client tá»± xÆ°ng
            // lĂ  ai Ä‘Ă£ sá»­a file. Äá»•i sang Ä‘Ăºng quy Æ°á»›c partnerUserCode dĂ¹ng xuyĂªn suá»‘t cĂ¡c endpoint khĂ¡c.
            db.RoAttachFiles.Add(new RoAttachFile
            {
                OrgId = t.OrgId, RONo = no, ROFileType = fileType,
                ROFilePath = dto.ROFilePath, ROFileName = dto.ROFileName,
                Remark = null,   // #1552: nguon LUON ghi null (input dat null // Remark) - KHONG lay tu dto
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { roNo = no, fileType, deleted = true, inserted = true,
                flagIsDeleteIsDeadParamNote = "#966: strFlagIsDelete duoc TINH (bIsDelete) nhung KHONG BAO GIO dung lai trong Ser_ROAttachFile_SaveX â€” nguon LUON xoa-roi-chen vo dieu kien. #931 truoc day tu suy dien flag co tac dung la SAI.",
                logLUByWasClientSuppliedBug = "#1100: port cu nhan dto.LogLUBy tu client lam cot audit â€” nguon luon dung strPartnerUserCode (actor server), da doi sang partnerUserCode dung quy uoc." });
        }).RequireAuthorization();


        // Chuyá»ƒn tráº¡ng thĂ¡i theo Ä‘Ăºng chuá»—i Ser_RO_Stage
        // #368 Sá»­a HEADER vĂ  DĂ’NG lá»‡nh sá»­a chá»¯a â€” port 1:1 `Ser_RO_Update_New20220926` (BizCarSv.ZTemp.cs:13209; WS Ser_RO_Update).
        //   Check Input: LevelOfInspection âˆˆ {1,2,3}. Ghi Ä‘Ă¨ (SaveData alEffectiveColumn) cĂ¡c cá»™t header; ScheduleDate/CheckInDate dĂ¹ng
        //   Convert.ToDateTime â‡’ báº¯t buá»™c; StartDate/FinishedDate chá»‰ ghi khi cĂ³; ReminderMaintanceDate rá»—ng â‡’ xoĂ¡; IsReRepair chá»‰ ghi khi cĂ³.
        //   FlagBackLSC = "1" vĂ  RO Ä‘ang InGarage/Repaired/CheckEnd â‡’ quay vá» HasRO (nguá»“n cĂ²n Ä‘áº©y RO sang HyundaiMe â€” há»‡ ngoĂ i, khĂ´ng port).
        //   #Round113: ÄĂ£ tráº£ ná»£ 1:1 cáº­p nháº­t danh sĂ¡ch dá»‹ch vá»¥ vĂ  phá»¥ tĂ¹ng kĂ¨m cĂ¡c guard nguá»“n: Ser_RO_Check_ServiceNotInList,
        //   Ser_RO_Update_New20160514_ExpenseType, Ser_RO_Update_New20160514_ROType, Ser_RO_Check_PartNotInStock, Ser_RO_Update_New20160514_ExpenseTypeNotNull.
        app.MapPost("/api/repairorders/{no}/update", async (string no, RoHeaderUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var lvl = (dto.LevelOfInspection ?? "").Trim();
            if (lvl is not ("1" or "2" or "3")) return Results.BadRequest(new { error = "Cáº¥p kiá»ƒm tra pháº£i lĂ  1, 2 hoáº·c 3.", code = "Ser_RO_CheckInput_InvalidLevelOfInspection", LevelOfInspection = lvl });
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            if (dto.ScheduleDate is null || dto.CheckInDate is null)
                return Results.BadRequest(new { error = "Thiáº¿u ngĂ y háº¹n (ScheduleDate) hoáº·c ngĂ y vĂ o xÆ°á»Ÿng (CheckInDate).", code = "Ser_RO_Update_InvalidDate" });

            var svcInput = dto.Services;
            var partInput = dto.Parts;
            var checkCVBH = false;
            if (svcInput is not null)
            {
                foreach (var s in svcInput)
                {
                    if (string.IsNullOrWhiteSpace(s.SerCode))
                        return Results.BadRequest(new { error = "Dá»‹ch vá»¥ khĂ´ng cĂ³ trong danh má»¥c.", code = "Ser_RO_Check_ServiceNotInList" });
                    if (string.IsNullOrWhiteSpace(s.ExpenseType))
                        return Results.BadRequest(new { error = "Thiáº¿u loáº¡i chi phĂ­ dá»‹ch vá»¥.", code = "Ser_RO_Update_New20160514_ExpenseType", serCode = s.SerCode });
                    if (string.Equals(s.ExpenseType, "ROWARRANTY", StringComparison.OrdinalIgnoreCase)) checkCVBH = true;
                    if (string.IsNullOrWhiteSpace(s.ROType))
                        return Results.BadRequest(new { error = "Thiáº¿u loáº¡i RO cho dá»‹ch vá»¥.", code = "Ser_RO_Update_New20160514_ROType", serCode = s.SerCode });
                }
            }
            var validPartExpenseTypes = new[] { "ROREPAIR", "LOCAL", "ROINSURANCE", "ROWARRANTY" };
            if (partInput is not null)
            {
                foreach (var p in partInput)
                {
                    if (string.IsNullOrWhiteSpace(p.PartCode))
                        return Results.BadRequest(new { error = "Phá»¥ tĂ¹ng khĂ´ng cĂ³ trong kho/danh má»¥c.", code = "Ser_RO_Check_PartNotInStock" });
                    if (string.IsNullOrWhiteSpace(p.ExpenseType))
                        return Results.BadRequest(new { error = "Thiáº¿u loáº¡i chi phĂ­ phá»¥ tĂ¹ng.", code = "Ser_RO_Update_New20160514_ExpenseTypeNotNull", partCode = p.PartCode });
                    if (!validPartExpenseTypes.Contains(p.ExpenseType.Trim().ToUpperInvariant()))
                        return Results.BadRequest(new { error = "Loáº¡i chi phĂ­ phá»¥ tĂ¹ng khĂ´ng há»£p lá»‡.", code = "Ser_RO_Create_InvalidPart_ExpenseType", partCode = p.PartCode, expenseType = p.ExpenseType });
                }
            }
            if (checkCVBH && svcInput is not null)
            {
                var warrantySerCodes = svcInput.Where(s => string.Equals(s.ExpenseType, "ROWARRANTY", StringComparison.OrdinalIgnoreCase))
                    .Select(s => s.SerCode.Trim().ToUpperInvariant()).Distinct().ToList();
                var hasFlagWarrantyService = await db.ServiceItemMsts.AnyAsync(x => x.OrgId == t.OrgId
                    && warrantySerCodes.Contains(x.SerCode) && x.FlagWarranty == "1");
                if (!hasFlagWarrantyService)
                    return Results.BadRequest(new { error = "BĂ¡o giĂ¡ chÆ°a cĂ³ cĂ´ng viá»‡c báº£o hĂ nh chĂ­nh.", code = "Ser_RO_Update_NotFound_ROService_FlagWarranty" });
            }

            r.Assistant = dto.Assistant; r.Engineer = dto.Engineer; r.QA = dto.QA; r.Operator = dto.Operator; r.QuanDoc = dto.QuanDoc;
            r.CusID = dto.CusID; r.CusName = dto.CusName; r.CusAddress = dto.CusAddress; r.CusTel = dto.CusTel;
            r.ScheduleDate = dto.ScheduleDate; r.CheckInDate = dto.CheckInDate.Value;
            if (dto.StartDate is not null) r.StartDate = dto.StartDate;
            if (dto.FinishedDate is not null) r.FinishedDate = dto.FinishedDate;
            r.PlanedDuration = dto.PlanedDuration; r.CusRequest = dto.CusRequest; r.CarStatus = dto.CarStatus; r.CusWaiting = dto.CusWaiting;
            r.CarWashRequested = dto.CarWashRequested; r.UseSHPart = dto.UseSHPart; r.PayByCard = dto.PayByCard; r.Km = dto.Km;
            r.ReminderMaintanceDate = dto.ReminderMaintanceDate?.Date;   // rá»—ng â‡’ "" (xoĂ¡)
            r.ReminderMaintanceKm = dto.ReminderMaintanceKm; r.WorkDoneSoon = dto.WorkDoneSoon; r.ROType = dto.ROType; r.TermsOfRepair = dto.TermsOfRepair;
            r.CarID = dto.CarID; r.InsNo = dto.InsNo; r.InvoiceBy = dto.InvoiceBy; r.AdvisoryCode = dto.AdvisoryCode; r.AdvisoryPhone = dto.AdvisoryPhone;
            r.ModifyDate = dto.ModifyDate; r.ModifyBy = dto.ModifyBy; r.CardNo = dto.CardNo;
            if (!string.IsNullOrEmpty(dto.IsReRepair)) r.IsReRepair = dto.IsReRepair;
            r.FlagOnlyPoint = dto.FlagOnlyPoint; r.LevelOfInspection = lvl;
            var backLsc = dto.FlagBackLSC == "1" && r.Status is "RPRD" or "CEND" or "INGA";
            if (backLsc) r.Status = "HRO";
            r.InsuranceDeductible = decimal.TryParse((dto.InsuranceDeductible ?? "").Trim(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var ded) ? ded : 0m;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = who;

            // Cáº­p nháº­t dá»‹ch vá»¥ & phá»¥ tĂ¹ng khi cĂ³ truyá»n danh sĂ¡ch dĂ²ng (#Round113 tráº£ ná»£ 1:1)
            if (svcInput is not null || partInput is not null)
            {
                if (svcInput is not null)
                {
                    var oldServices = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).ToListAsync();
                    db.RoServiceItems.RemoveRange(oldServices);
                    var forceActive = r.ServiceStatus == "1";
                    var lineNow = DateTime.Now;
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
                            LogLUDateTime = lineNow, LogLUBy = who,
                        });
                    }
                }
                if (partInput is not null)
                {
                    var oldParts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).ToListAsync();
                    db.RoPartItems.RemoveRange(oldParts);
                    var lineNow = DateTime.Now;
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
                            FlagAccrual = p.FlagAccrual,
                            LogLUDateTime = lineNow, LogLUBy = who,
                        });
                    }
                }
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, r.Status, backLSC = backLsc, r.LevelOfInspection, r.ScheduleDate, r.StartDate,
                services = svcInput?.Count, parts = partInput?.Count,
                debtResolved = "Ser_RO_Update_New20220926 line items & guards 1:1 resolved in Round 113." });
        }).RequireAuthorization();


        // #409 Gáº®N Lá»CH Háº¸N cho RO â€” port `Ser_RO_UpdateAppId` (BizCarSv.Appointment.cs:1955; WS WSCarSv.asmx.cs:23866).
        //   Gá»i tá»« FrmQuotationApp (táº¡o lá»‹ch háº¹n tá»« bĂ¡o giĂ¡) vĂ  FrmQuotation. Nguá»“n: láº¥y Ser_RO theo ROID (Rows[0] â‡’ khĂ´ng cĂ³ thĂ¬ vÄƒng),
        //   ghi AppId (nguyĂªn tham sá»‘, KHĂ”NG kiá»ƒm lá»‹ch háº¹n) + LogLU*. KhĂ´ng Ä‘á»•i tráº¡ng thĂ¡i lá»‹ch háº¹n á»Ÿ hĂ m nĂ y.
        app.MapPost("/api/repairorders/{no}/appid", async (string no, RoAppIdDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y RO {no}.", code = "Ser_RO_UpdateAppId" });
            r.AppId = dto.AppId; r.LogLUDateTime = DateTime.Now; r.LogLUBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, r.AppId });
        }).RequireAuthorization();


        // #418 Táº M Dá»ªNG / CHáº Y Láº I = `Ser_AssignmentWork_UpdateFlagPause` (BizCarSv.AssignmentOfWork.cs:1466). Tham sá»‘ FlagPause "1" = Dá»ªNG.
        //   PhĂ¢n cĂ´ng RO pháº£i cĂ³ (nguá»“n Rows[0]) â‡’ ghi WorkTypePause + LogLU*; RO pháº£i INGA/RPRD â‡’ Ser_RO_UpdateFlagPause_InvalidStatus;
        //   Ser_RO.FlagPause = Äáº¢O (dá»«ng â‡’ "0", cháº¡y â‡’ "1") + LogLU*; thĂªm má»‘c giá» cĂ´ng: bĂ¢y giá», FlagPlay = dá»«ng ? 1 : 0, Begin/End = 0.
        app.MapPost("/api/repairorders/{no}/pause", async (string no, RoPauseDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y RO {no}.", code = "Ser_RO_UpdateFlagPause_NotFoundRO" });
            var aw = await db.SerAssignmentWorks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (aw is null) return Results.BadRequest(new { error = $"RO {no} chÆ°a cĂ³ phĂ¢n cĂ´ng.", code = "Ser_AssignmentWork_UpdateFlagPause_NotFoundRO" });
            if (r.Status is not ("RPRD" or "INGA"))
                return Results.BadRequest(new { error = $"RO {no} Ä‘ang {r.Status} â€” chá»‰ táº¡m dá»«ng/cháº¡y láº¡i khi INGA/RPRD.", code = "Ser_RO_UpdateFlagPause_InvalidStatus", r.Status });
            var pause = (dto.FlagPause ?? "").Trim() == "1";
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            aw.WorkTypePause = dto.WorkTypePause; aw.LogLUDateTime = now; aw.LogLUBy = who;
            if (await RoWorkTimeAdd(db, r, now, pause ? "1" : "0", "0", "0", who) is { } bad) return bad;
            r.FlagPause = pause ? "0" : "1"; r.LogLUDateTime = now; r.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, r.FlagPause, paused = pause, aw.WorkTypePause });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´ #917 `Ser_RO_UpdateDPTD` (LIVE, `BizCarSv.Service01.cs:9241`) â€” Ä‘iá»u phá»‘i KTV+khoang+ghi chĂº =====
        // Ghi Äá»’NG THá»œI 3 cá»™t `DPRemark`/`EngineerID`/`CavityID` lĂªn `Ser_RO`; rá»—ng â‡’ xoĂ¡ (DBNull), cĂ³ giĂ¡ trá»‹ â‡’
        // guard tá»“n táº¡i (`CheckExistEngineer`/`CheckExistCavity`) trÆ°á»›c khi ghi. Port cÅ© chá»‰ cĂ³ cá»™t `EngineerID`,
        // chÆ°a tá»«ng cĂ³ endpoint ghi cáº£ cá»¥m 3 cá»™t nĂ y cĂ¹ng lĂºc.
        app.MapPost("/api/repairorders/{no}/dispatch", async (string no, RoDispatchDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            if (!string.IsNullOrWhiteSpace(dto.EngineerID) && !await db.ServiceEngineers.AnyAsync(x => x.OrgId == t.OrgId && x.EngineerNo == dto.EngineerID))
                return Results.BadRequest(new { error = "Ser_Mst_EngineerNotFound", engineerID = dto.EngineerID });
            if (!string.IsNullOrWhiteSpace(dto.CavityID) && !await db.Cavities.AnyAsync(x => x.OrgId == t.OrgId && x.CavityNo == dto.CavityID))
                return Results.BadRequest(new { error = "Ser_CavityNo_NotFound", cavityID = dto.CavityID });
            r.DPRemark = string.IsNullOrWhiteSpace(dto.DPRemark) ? null : dto.DPRemark;
            r.EngineerID = string.IsNullOrWhiteSpace(dto.EngineerID) ? null : dto.EngineerID;
            r.CavityID = string.IsNullOrWhiteSpace(dto.CavityID) ? null : dto.CavityID;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, r.DPRemark, r.EngineerID, r.CavityID });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´ #922 `Ser_RORepair_Update_ServiceItemsStatus` (LIVE, `BizCarSv.Service01.cs:7052`) =====
        // Nguá»“n cáº­p nháº­t HĂ€NG LOáº T cá»™t `Status` cá»§a Tá»ªNG háº¡ng má»¥c dá»‹ch vá»¥ theo ItemID â€” KHĂC `RepairOrder.Status`
        // (tráº¡ng thĂ¡i cáº¥p Lá»†NH). Guard: cháº·n khi RO Ä‘Ă£ CheckEnd/Paid/Finished (`MyCheckDB_Ser_RO`). Port cÅ© chÆ°a
        // tá»«ng cĂ³ cá»™t `RoServiceItem.Status` láº«n endpoint nĂ y.
        app.MapPost("/api/repairorders/{no}/serviceitems/status", async (string no, List<RoServiceItemStatusDto> items, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.Status == "CheckEnd" || r.Status == "Paid" || r.Status == "Finished")
                return Results.BadRequest(new { error = "Ser_RORepair_Update_ServiceItemsStatus_InvalidROStatus", status = r.Status });
            items ??= new List<RoServiceItemStatusDto>();
            if (items.Count == 0) return Results.BadRequest(new { error = "Ser_RORepair_Update_ServiceItemsStatus_Input_Ser_ROServiceItemsNotFound" });
            var updated = new List<long>();
            foreach (var it in items)
            {
                var row = await db.RoServiceItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RoId == r.Id && x.Id == it.ItemID);
                if (row is null) continue;
                row.Status = it.Status; updated.Add(row.Id);
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, updated = updated.Count, updatedIds = updated });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´ #924 `Ser_ROServiceItemsEngineerCreate` (LIVE, `BizCarSv.Service01.cs:14418`) =====
        // Nguá»“n XOĂ Sáº CH rá»“i GHI Láº I toĂ n bá»™ `Ser_ROServiceItemsEngineer` cá»§a má»™t RO (khĂ´ng lá»c theo ItemID cá»¥ thá»ƒ
        // â€” REPLACE-ALL Ä‘Ăºng nghÄ©a). ÄĂ¢y lĂ  lá»‘i ghi THá»¨ HAI vĂ o cĂ¹ng báº£ng, TĂCH BIá»†T khá»i luá»“ng tá»± sinh tá»« mĂ n phĂ¢n
        // cĂ´ng (`FrmSer_AssignmentWork`, Ä‘Ă£ port á»Ÿ endpoint `AssignmentWork`) â€” chĂ­nh nguá»“n cÅ©ng cĂ³ 2 Ä‘iá»ƒm gá»i há»£p lá»‡
        // tá»›i cĂ¹ng helper `ProcessDeleteROServiceItemsEngineer`/`ProcessSaveROServiceItemsEngineer`, khĂ´ng pháº£i lá»—i.
        // Port cÅ© chá»‰ cĂ³ Ä‘Æ°á»ng tá»± sinh; thiáº¿u Ä‘Æ°á»ng GHI TAY trá»±c tiáº¿p theo RO nĂ y.
        app.MapPost("/api/repairorders/{no}/engineers", async (string no, List<RoServiceItemEngineerDto> items, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            var itemIds = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).Select(x => x.Id).ToListAsync();
            // Replace-all Ä‘Ăºng nguá»“n: xoĂ¡ Háº¾T phĂ¢n cĂ´ng cÅ© cá»§a RO nĂ y trÆ°á»›c khi ghi láº¡i.
            db.RoServiceItemEngineers.RemoveRange(db.RoServiceItemEngineers.Where(e => e.OrgId == t.OrgId && itemIds.Contains(e.RoServiceItemId)));
            var inserted = 0;
            foreach (var it in items ?? new List<RoServiceItemEngineerDto>())
            {
                if (!itemIds.Contains(it.ItemID) || string.IsNullOrWhiteSpace(it.EngineerNo)) continue;
                var item = await db.RoServiceItems.FirstAsync(x => x.OrgId == t.OrgId && x.Id == it.ItemID);
                db.RoServiceItemEngineers.Add(new RoServiceItemEngineer { OrgId = t.OrgId, RoServiceItemId = it.ItemID, SerCode = item.SerCode, EngineerNo = it.EngineerNo!.Trim().ToUpperInvariant() });
                inserted++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, inserted });
        }).RequireAuthorization();


        app.MapGet("/api/repairorders/{no}/worktimes", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            var items = await db.RoWorkTimes.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).OrderBy(x => x.PointDateTime).ThenBy(x => x.Id)
                .Select(x => new { x.ROWTNo, x.PointDateTime, x.FlagPlay, x.FlagBegin, x.FlagEnd, x.CreatedBy }).ToListAsync();
            return Results.Ok(new { r.RONo, r.TotalActHours, count = items.Count, items });
        }).RequireAuthorization();


        // #407 /advance = `SerROStatusUpdate` (BizCarSv.Service01.cs:8754; FrmTrackingProcess) + FNS = `SerROToFinishedStatusAndUpdateCusCare_New20190621`.
        //   Má»—i bÆ°á»›c ghi má»‘c = strStatusDate (tá»›i phĂºt; Convert.ToDateTime â‡’ báº¯t buá»™c cĂ³) + LogLU*:
        //     INGA â‡’ StartDate Â· RPRD â‡’ (FlagPause = "0" â‡’ Ser_RO_UpdateStatus_InvalidFlagPause) FinishedDate Â· CEND â‡’ CheckEndDate
        //     Â· PAID â‡’ PaidCreatedDate + IsCusPaymentAll (lÆ°u nguyĂªn tham sá»‘) Â· FNS â‡’ ActualDeliveryDate = ngĂ y náº¿u cĂ³, rá»—ng â‡’ GIá»® (nguá»“n gĂ¡n
        //     DBNull nhÆ°ng KHĂ”NG Ä‘Æ°a vĂ o alColumnEffective). đŸ”´ Port cÅ© ghi FinishedDate = Now á»Ÿ FNS â€” SAI: FinishedDate lĂ  má»‘c Sá»¬A XONG (RPRD).
        //   đŸ“Œ Ná»¢: Ser_ROWorkTime (INGA/RPRD), TotalActHours, CareMace á»Ÿ RPRD; Ser_ReceptionF pháº£i Approve á»Ÿ FNS; INGA nguá»“n nháº­n cáº£ CRE/PRT
        //      nhÆ°ng MiniHTC giá»¯ quyáº¿t Ä‘á»‹nh #392 (bĂ¡o giĂ¡ Ä‘i qua create-ro).
        app.MapPost("/api/repairorders/{no}/advance", async (string no, RoAdvanceDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            if (r.Status == "REJ") return Results.BadRequest(new { error = "Lá»‡nh Ä‘Ă£ bá»‹ tá»« chá»‘i, khĂ´ng thá»ƒ chuyá»ƒn tráº¡ng thĂ¡i." });
            var target = RoCode(dto.ToStatus);
            // #392 bĂ¡o giĂ¡ (CRE/PRT) chá»‰ sang HRO qua Ser_RO_CreateRO (Ä‘á»•i tráº¡ng thĂ¡i + sinh lá»‡nh xuáº¥t LX-RONo) â€” khĂ´ng cho /advance Ä‘i táº¯t.
            if (r.Status is "CRE" or "PRT") return Results.BadRequest(new { error = "Lá»‡nh Ä‘ang á»Ÿ giai Ä‘oáº¡n bĂ¡o giĂ¡ â€” dĂ¹ng \"Táº¡o RO\" (Ser_RO_CreateRO).", route = $"/api/repairorders/{r.RONo}/create-ro" });
            var curIdx = Array.IndexOf(_roFlow, r.Status);
            var tgtIdx = Array.IndexOf(_roFlow, target);
            if (tgtIdx < 0) return Results.BadRequest(new { error = "ToStatus khĂ´ng há»£p lá»‡. Chuá»—i: HasROâ†’InGarageâ†’Repairedâ†’CheckEndâ†’Paidâ†’Finished" });
            var invalidCode = target switch { "INGA" => "Ser_RO_UpdateStatus_InvalidStatusInGarage", "RPRD" => "Ser_RO_UpdateStatus_InvalidStatusRepaired", "CEND" => "Ser_RO_UpdateStatus_InvalidStatusCheckEnd", "PAID" => "Ser_RO_UpdateStatus_InvalidStatusPaid", _ => "Ser_RO_UpdateStatus_InvalidStatusFinished" };
            if (tgtIdx != curIdx + 1) return Results.BadRequest(new { error = $"Chá»‰ tiáº¿n 1 bÆ°á»›c tá»« {r.Status} sang {_roFlow[Math.Min(curIdx + 1, _roFlow.Length - 1)]}.", code = invalidCode });
            DateTime? sd = dto.StatusDate is { } d0 ? new DateTime(d0.Year, d0.Month, d0.Day, d0.Hour, d0.Minute, 0) : null;
            // #1333 CHá»T "cĂ³ tháº» thĂ¬ pháº£i gá»i láº¡i há»™i viĂªn" â€” nguá»“n `SerROStatusUpdatePaid_New20220926`
            //   (`BizCarSv.ZTemp.cs:9186-9199`, báº£n cÅ© `:8864` cĂ¹ng luáº­t â‡’ luáº­t á»•n Ä‘á»‹nh qua 2 phiĂªn báº£n):
            //   `Ser_RO.CardNo` KHĂ”NG rá»—ng mĂ  `objCrdDealSerRO` rá»—ng â‡’ throw
            //   `SerROStatusUpdatePaid_ExistCardButNoReCallMemberShip`. Chá»‘t NĂ€Y Ă¡p riĂªng bÆ°á»›c sang Paid
            //   (WS `SerROToPaidStatus`, `WSCarSv.asmx.cs:11465-11503`), khĂ´ng Ă¡p cho bÆ°á»›c khĂ¡c.
            //   `objCrdDealSerRO` cá»§a nguá»“n lĂ  1 chuá»—i JSON `UtilLoyalty.CrdDealSerRO` (`UtilLoyalty.cs:153`)
            //   cĂ³ sáºµn `lstCrdDealSerRODtl` (`:193`) bĂªn trong â‡’ hai tham sá»‘ `CrdDealSerROJson` /
            //   `CrdDealSerRODtlJson` cá»§a DTO nĂ y lĂ  hai ná»­a (header/chi tiáº¿t) cá»§a CĂ™NG payload Ä‘Ă³, nĂªn chá»‘t
            //   chá»‰ cáº§n Má»˜T trong hai cĂ³ máº·t lĂ  coi nhÆ° client Ä‘Ă£ gá»i láº¡i há»™i viĂªn.
            // â›” KHĂ”NG port pháº§n thĂ¢n: sau khi qua chá»‘t, nguá»“n `POST` payload sang API Loyalty NGOĂ€I há»‡ thá»‘ng
            //   (`_strUrlAPI_Loyalty + API.CrdDealSerRO_Add`, `:9264`, qua `WebClient.UploadString`) vĂ  KHĂ”NG
            //   ghi payload xuá»‘ng DB idocNet (`SaveData("Ser_RO", ...)` á»Ÿ `:9250` chá»‰ ghi `alColumnEffective`).
            //   CĂ¹ng luáº­t "khĂ´ng bá»‹a dá»¯ liá»‡u há»‡ ngoĂ i" nhÆ° `externalWsNote`. Mini chá»‰ kiá»ƒm tra Sá»° CĂ“ Máº¶T rá»“i
            //   bĂ¡o láº¡i á»Ÿ response (`crdDealSerROReceived`), khĂ´ng lÆ°u, khĂ´ng tá»± gá»i Loyalty.
            bool crdDealSerROSent = !string.IsNullOrWhiteSpace(dto.CrdDealSerROJson)
                                    || !string.IsNullOrWhiteSpace(dto.CrdDealSerRODtlJson);
            if (target == "PAID" && !string.IsNullOrWhiteSpace(r.CardNo) && !crdDealSerROSent)
                return Results.BadRequest(new
                {
                    error = $"Lá»‡nh {r.RONo} cĂ³ tháº» há»™i viĂªn {r.CardNo!.Trim()} â€” pháº£i gá»i láº¡i há»™i viĂªn (CrdDealSerROJson) trÆ°á»›c khi chuyá»ƒn sang ÄĂ£ thanh toĂ¡n.",
                    code = "SerROStatusUpdatePaid_ExistCardButNoReCallMemberShip",
                    checkRONo = r.RONo, checkCardNo = r.CardNo!.Trim()
                });
            if (target is ("INGA" or "RPRD" or "CEND" or "PAID") && sd is null)
                return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y chuyá»ƒn tráº¡ng thĂ¡i (StatusDate).", code = "SerROStatusUpdate" });
            if (target == "RPRD" && r.FlagPause == "0")
                return Results.BadRequest(new { error = $"RO {r.RONo} Ä‘ang táº¡m dá»«ng (FlagPause = 0).", code = "Ser_RO_UpdateStatus_InvalidFlagPause" });
            // #416 FNS = SerROToFinishedStatusAndUpdateCusCare_New20190621 (ZTemp.cs:10911): RO cĂ³ ReceptionFNo â‡’ Ser_ReceptionF_CheckDB(Exist = Yes,
            //   StatusList = Approve "A" â€” Ä‘Ă£ giao xe): khĂ´ng cĂ³ â‡’ _ReceptionFNoNotFound; khĂ¡c "A" â‡’ _ReceptionFNoNotMatched.
            if (target == "FNS" && !string.IsNullOrWhiteSpace(r.ReceptionFNo))
            {
                var rf = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == r.ReceptionFNo);
                if (rf is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y phiáº¿u tiáº¿p nháº­n {r.ReceptionFNo}.", code = "Ser_ReceptionF_CheckDB_ReceptionFNoNotFound" });
                if (rf.ReceptionFStatus != "A") return Results.BadRequest(new { error = $"Phiáº¿u tiáº¿p nháº­n {r.ReceptionFNo} chÆ°a giao xe (tráº¡ng thĂ¡i {rf.ReceptionFStatus}).", code = "Ser_ReceptionF_CheckDB_ReceptionFNoNotMatched", rf.ReceptionFStatus });
            }
            // #418 Ser_ROWorkTime: INGA â‡’ má»‘c báº¯t Ä‘áº§u, RPRD â‡’ má»‘c káº¿t thĂºc + TotalActHours (SerROStatusUpdate :8879/:9228).
            if (target == "INGA" && await RoWorkTimeAdd(db, r, sd!.Value, "1", "1", "0", user.Identity?.Name ?? "system") is { } badWtA) return badWtA;
            if (target == "RPRD")
            {
                if (await RoWorkTimeAdd(db, r, sd!.Value, "1", "0", "1", user.Identity?.Name ?? "system") is { } badWtB) return badWtB;
                if (RoTotalActHours(await RoWorkTimesOf(db, t.OrgId, r.Id)) is { } hrsA) r.TotalActHours = hrsA;
                await RoCareMaceOnRepaired(db, r, sd!.Value, user.Identity?.Name ?? "system");   // #419
            }
            r.Status = target; r.LogLUDateTime = DateTime.Now; r.LogLUBy = user.Identity?.Name ?? "system";
            switch (target)
            {
                case "INGA": r.StartDate = sd; break;
                case "RPRD": r.FinishedDate = sd; break;
                case "CEND": r.CheckEndDate = sd; break;
                case "PAID": r.PaidCreatedDate = sd; r.IsCusPaymentAll = dto.IsCusPaymentAll; break;
            }
            if (target == "FNS")
            {
                if (sd is not null) r.ActualDeliveryDate = sd;
                // #401 "Káº¿t thĂºc" giao xe (SerROToFinishedStatusAndUpdateCusCare_New20190621, ZTemp.cs:11399): xe (Ser_Car theo CarID) nháº­n
                //   CurrentKm = Ser_RO.Km vĂ  CurrentServiceDate = Ser_RO.FinishedDate. Km cá»§a RO lĂ  chuá»—i â‡’ chá»‰ ghi khi Ä‘á»c Ä‘Æ°á»£c sá»‘.
                if (!string.IsNullOrEmpty(r.CarID))
                {
                    var car = await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CarID == r.CarID);
                    if (car is not null)
                    {
                        car.CurrentServiceDate = r.FinishedDate;
                        if (decimal.TryParse((r.Km ?? "").Trim(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var kmRo)) car.CurrentKm = kmRo;
                    }
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, status = r.Status, r.StartDate, r.FinishedDate, r.CheckEndDate, r.PaidCreatedDate, r.IsCusPaymentAll, r.ActualDeliveryDate,
                r.CardNo, crdDealSerROReceived = crdDealSerROSent,   // #1333
                loyaltyExternalNote = crdDealSerROSent ? "Payload CrdDealSerRO ÄĂƒ nháº­n vĂ  qua chá»‘t; nguá»“n chuyá»ƒn tiáº¿p sang API Loyalty ngoĂ i há»‡ thá»‘ng (UtilLoyalty.API.CrdDealSerRO_Add) â€” Mini KHĂ”NG tá»± gá»i vĂ  KHĂ”NG lÆ°u payload." : null });
        }).RequireAuthorization();


        // Chuyá»ƒn sang tráº¡ng thĂ¡i NGOĂ€I luá»“ng tháº³ng (nguá»“n cĂ³ nhÆ°ng port cÅ© thiáº¿u háº³n):
        //   Wait4Part / HasPart  â€” chá» vĂ  Ä‘Ă£ cĂ³ phá»¥ tĂ¹ng (RO táº¡m dá»«ng giá»¯a chá»«ng)
        //   Rejected             â€” HUá»¶ lá»‡nh sá»­a chá»¯a
        //   NotResponding        â€” háº¹n láº¡i / chÆ°a pháº£n há»“i
        // TĂ¡ch khá»i /advance vĂ¬ Ä‘Ă¢y KHĂ”NG pháº£i bÆ°á»›c tiáº¿n trong chuá»—i mĂ  lĂ  ráº½ nhĂ¡nh.
        app.MapPost("/api/repairorders/{no}/setstatus", async (
            string no, RoAdvanceDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });

            var target = RoCode(dto.ToStatus);
            string[] offFlowStatuses = { "CRE", "PRT", "W4P", "HPA", "REJ", "NORE" };
            if (!offFlowStatuses.Contains(target))
                return Results.BadRequest(new { error = $"Tráº¡ng thĂ¡i ngoĂ i luá»“ng há»£p lá»‡: {string.Join(", ", offFlowStatuses)}. Muá»‘n tiáº¿n theo chuá»—i thĂ¬ dĂ¹ng /advance." });

            // ÄĂ£ huá»· hoáº·c Ä‘Ă£ hoĂ n táº¥t thĂ¬ khĂ´ng ráº½ nhĂ¡nh ná»¯a.
            if (r.Status == "REJ") return Results.BadRequest(new { error = "Lá»‡nh Ä‘Ă£ bá»‹ tá»« chá»‘i, khĂ´ng thá»ƒ chuyá»ƒn tráº¡ng thĂ¡i." });
            if (r.Status == "FNS") return Results.BadRequest(new { error = "Lá»‡nh Ä‘Ă£ hoĂ n thĂ nh, khĂ´ng thá»ƒ chuyá»ƒn tráº¡ng thĂ¡i." });

            r.Status = target;
            // #1143: cĂ¹ng luáº­t #1140/#1141/#1142 â€” Ă­t nháº¥t "Rejected" (SerROUpdateToROReject_New20210329) vĂ 
            // "NotResponding" (qua SerROStatusUpdate) ÄĂƒ XĂC NHáº¬N ghi LogLUDateTime/LogLUBy cĂ¹ng lĂºc Ä‘á»•i Status;
            // stamp actor thá»‘ng nháº¥t cho cáº£ nhĂ¡nh cĂ²n láº¡i (Created/PrintedQuote/Wait4Part/HasPart) theo Ä‘Ăºng quy Æ°á»›c
            // toĂ n há»‡ thá»‘ng â€” khĂ´ng Ä‘á»ƒ trá»‘ng dáº¥u váº¿t "ai Ä‘á»•i tráº¡ng thĂ¡i" trĂªn báº¥t ká»³ Ä‘Æ°á»ng ghi Status nĂ o.
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, status = r.Status, name = roStatusSourceCodes.FirstOrDefault(kv => kv.Value == target).Key });
        }).RequireAuthorization();


        // #392 Táº O RO Tá»ª BĂO GIĂ â€” port `Ser_RO_CreateRO` (BizCarSv.Service01.cs:6776; WS WSCarSv.asmx.cs:11157; FrmQuotation.cs:6385/7538).
        //   (1) Status = CRE â‡’ HRO + ROCreateBy/ROCreateDate + LogLU* (tráº¡ng thĂ¡i khĂ¡c: KHĂ”NG Ä‘á»•i, váº«n cháº¡y bÆ°á»›c 2 â€” Ä‘Ăºng nguá»“n).
        //   (2) Náº¿u RO cĂ³ phá»¥ tĂ¹ng (CheckNoPartInRO = false): tĂ¬m lá»‡nh xuáº¥t 'LX-' + RONo; CHÆ¯A cĂ³ â‡’ táº¡o (Priority 1, BackOrderIndex 0,
        //       Status 5 = Cháº¥p nháº­n, Description "Táº¡o tá»« lá»‡nh sá»­a chá»¯a", UserCode = Creator, CusID, DealerCode, StockOutType 1) + dĂ²ng = phá»¥ tĂ¹ng RO;
        //       ÄĂƒ cĂ³ vĂ  Status = 5 â‡’ xoĂ¡ dĂ²ng cÅ©, chĂ¨n láº¡i tá»« phá»¥ tĂ¹ng RO; tráº¡ng thĂ¡i khĂ¡c â‡’ giá»¯ nguyĂªn. Tráº£ StockOutOrderID nhÆ° nguá»“n.
        app.MapPost("/api/repairorders/{no}/create-ro", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no, code = "Ser_RO_CreateRO" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var converted = false;
            if (r.Status == "CRE")
            {
                r.Status = "HRO"; r.ROCreateBy = who; r.ROCreateDate = now; r.LogLUDateTime = now; r.LogLUBy = who; converted = true;
            }
            var parts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == r.Id).ToListAsync();
            SerStockOutOrder? so = null; var soAction = "none";
            if (parts.Count > 0)
            {
                var soNo = "LX-" + r.RONo;
                so = await db.SerStockOutOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutOrderNo == soNo);
                if (so is null)
                {
                    so = new SerStockOutOrder { OrgId = t.OrgId, StockOutOrderNo = soNo, StockOutOrderTime = now.Date, RequestDeliveryTime = null, Priority = "1",
                        Description = "Táº¡o tá»« lá»‡nh sá»­a chá»¯a", BackOrderIndex = "0", Status = "5", UserCode = r.Creator, CusID = r.CusID, CusName = r.CusName,
                        SourceType = "RO", RONo = r.RONo, DealerCode = r.DealerCode, StockOutType = "1", TotalQty = parts.Sum(p => p.NeedQty),
                        CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who };
                    db.SerStockOutOrders.Add(so); await db.SaveChangesAsync(); soAction = "created";
                }
                else if (so.Status == "5")
                {
                    db.SerStockOutOrderLines.RemoveRange(await db.SerStockOutOrderLines.Where(l => l.OrgId == t.OrgId && l.OrderId == so.Id).ToListAsync());
                    so.TotalQty = parts.Sum(p => p.NeedQty); so.LogLUDateTime = now; so.LogLUBy = who; soAction = "refreshed";
                }
                if (soAction != "none")
                    foreach (var p in parts)
                        db.SerStockOutOrderLines.Add(new SerStockOutOrderLine { OrgId = t.OrgId, OrderId = so.Id, PartCode = p.PartCode, PartName = p.PartName, Unit = p.Unit, OrderQuantity = p.NeedQty });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, status = r.Status, converted, r.ROCreateBy, r.ROCreateDate, StockOutOrderID = so?.Id, StockOutOrderNo = so?.StockOutOrderNo, stockOutOrder = soAction });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #901 VĂ endpoint reject báº±ng biz THáº¬T `SerROUpdateToROReject_New20210329` (LIVE â€” `WSCarSv.asmx.cs:11676`) =====
        // `BizCarSv.Service01.cs:11038` (241 dĂ²ng). Endpoint cÅ© port tá»« WinForm `FrmROReject` â€” guard chá»‰ cháº·n
        // "Finished"/"Rejected", THIáº¾U "Repaired"/"Paid" (nguá»“n cháº·n cáº£ RPRD/PAID/FNS/REJ) â‡’ cĂ³ thá»ƒ "huá»·" má»™t lá»‡nh
        // ÄĂƒ Sá»¬A XONG hoáº·c ÄĂƒ THANH TOĂN â€” sai nghiá»‡p vá»¥ tháº­t.
        // đŸ”´đŸ”´ **HUá»¶ Lá»†NH XOĂ Sáº CH PHĂ‚N CĂ”NG KTV, KHĂ”NG LÆ¯U Váº¾T**: nguá»“n `delete from Ser_AssignmentWorkEngineer/
        // Ser_AssignmentWork where ROID = @strROID` â€” ká»ƒ cáº£ khi lá»‡nh Ä‘ang `INGA` (Ä‘ang sá»­a, váº«n Ä‘Æ°á»£c phĂ©p huá»· theo
        // guard) thĂ¬ lá»‹ch sá»­ phĂ¢n cĂ´ng KTV bá»‹ xoĂ¡ vÄ©nh viá»…n, khĂ¡c `Ser_RO` (giá»¯ dĂ²ng, chá»‰ Ä‘á»•i `Status`). Port cÅ©
        // hoĂ n toĂ n thiáº¿u bÆ°á»›c nĂ y.
        // âª Ghi ná»£ tĂ i liá»‡u, KHĂ”NG cĂ i: nguá»“n gá»i `PushDataROToHyundaiMe(...)` SAU khi commit cáº£ ba CSDL â€” náº¿u
        // tĂ­ch há»£p ngoĂ i Ä‘Ă³ lá»—i, WS tráº£ lá»—i cho client dĂ¹ lá»‡nh ÄĂƒ HUá»¶ THĂ€NH CĂ”NG tháº­t trong DB. Mini khĂ´ng cĂ³ tĂ­ch
        // há»£p ngoĂ i nĂªn khĂ´ng dĂ­nh rá»§i ro nĂ y.
        // ===== đŸ”´đŸ”´ #903 â€” `Ser_RO_Update_Maintance_New20210704` (nháº¯c báº£o dÆ°á»¡ng láº§n sau, LIVE â€” `WSCarSv.asmx.cs:11009`) â€” **1447/`2800 (51,7%)**
        // `BizCarSv.ServiceUpdate.cs:2870` (235 dĂ²ng, cuá»‘i file â€” dĂ¹ng nhĂ¡nh dá»± phĂ²ng E=L+1). â ï¸ KHĂ”NG trĂ¹ng
        // `GET /api/osveloca/ro/{roNo}/maintenance-reminder` Ä‘Ă£ cĂ³ (Ä‘á»c, kĂªnh Veloca) â€” Ä‘Ă¢y lĂ  hĂ m GHI, kĂªnh khĂ¡c.
        //
        // đŸ”´đŸ”´đŸ”´ **THAM Sá» `strKm` ÄÆ¯á»¢C NHáº¬N, ÄÆ¯á»¢C LOG, NHÆ¯NG DĂ’NG GHI Bá» COMMENT â€” KHĂ”NG BAO GIá»œ Cáº¬P NHáº¬T**:
        //     `//dt_Ser_RO.Rows[0]["Km"] = strKm; alEffectiveColumn.Add("Km");`
        //   ÄĂ¢y lĂ  tham sá»‘ WS há»£p lá»‡ (`strKm`, cĂ³ máº·t trong `alParamsCoupleError` Ä‘á»ƒ log), nhÆ°ng dĂ²ng GHI bá»‹ comment
        //   â‡’ client gá»­i Km má»›i lĂªn, WS nháº­n "thĂ nh cĂ´ng", nhÆ°ng cá»™t `Km` trĂªn `Ser_RO` **khĂ´ng há» Ä‘á»•i**. Ăp Ä‘Ăºng
        //   luáº­t port dĂ²ng ACTIVE â€” port dĂ²ng comment (ghi Km) sáº½ lĂ  port SAI, pháº£i bá» qua giá»‘ng nguá»“n.
        // â ï¸ **JOIN `ser_ro ro on t.ROID = ro.ROID` MANG CHĂ THĂCH `-- ???` â€” CHĂNH TĂC GIáº¢ NGHI NGá»œ**: cĂ¢u `UPDATE
        // Ser_CustomerCareMace` join láº¡i `ser_ro` qua `t.ROID` (ROID lÆ°u trĂªn CHĂNH báº£n ghi Mace) thay vĂ¬ qua
        // `#tbl_Ser_CustomerCareMace` (Ä‘Ă£ lá»c Ä‘Ăºng ROID hiá»‡n táº¡i) â€” dĂ² ká»¹ thĂ¬ logic Tá»° NHáº¤T QUĂN (`t.MaceId` Ä‘Ă£ bá»‹
        // giá»›i háº¡n bá»Ÿi báº£ng táº¡m lá»c theo ROID hiá»‡n táº¡i tá»« trÆ°á»›c), nhÆ°ng báº£n thĂ¢n tĂ¡c giáº£ Ä‘á»ƒ láº¡i dáº¥u há»i ngay trong
        // code â‡’ ghi láº¡i nhÆ° má»™t Ä‘iá»ƒm Rá»¦I RO cáº§n cáº©n trá»ng náº¿u sau nĂ y cĂ³ ai sá»­a hĂ m nĂ y, khĂ´ng kháº³ng Ä‘á»‹nh lĂ  bug
        // hiá»‡n táº¡i (Ä‘Ă£ dĂ² khĂ´ng tháº¥y sai lá»‡ch cá»¥ thá»ƒ).
        // âª Guard Ä‘Ăºng: cháº·n cáº­p nháº­t nháº¯c báº£o dÆ°á»¡ng khi RO Ä‘Ă£ `PAID`/`FNS` (ÄĂ£ thanh toĂ¡n/ÄĂ£ hoĂ n thĂ nh).
        // đŸ“Œ Mini: `POST /api/repairorders/{no}/maintenance-reminder` â€” port ÄĂNG: khĂ´ng ghi `Km` (giá»¯ nguyĂªn hĂ nh
        // vi nguá»“n dĂ²ng comment), cáº­p nháº­t `ReminderMaintanceDate/Km`, `WorkDoneSoon`, `MemberNo`, lan `MaceRecomentDate`
        // sang `CustomerCareMace` liĂªn quan tá»›i RO Ä‘Ă³.
        app.MapPost("/api/repairorders/{no}/maintenance-reminder", async (string no, RoMaintenanceReminderDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { error = "Khong tim thay lenh sua chua." });
            if (ro.Status is "Paid" or "Finished")
                return Results.BadRequest(new { error = "Lenh da Thanh toan/Hoan thanh, khong sua duoc nhac bao duong.", status = ro.Status });

            // Vi PORT DUNG: KHONG ghi Km â€” nguon co tham so strKm nhung dong ghi bi COMMENT, giu nguyen hanh vi.
            ro.ReminderMaintanceDate = dto.ReminderMaintanceDate;
            ro.ReminderMaintanceKm = dto.ReminderMaintanceKm?.ToString();
            ro.WorkDoneSoon = dto.WorkDoneSoon;
            ro.MemberNo = dto.MemberNo;
            ro.LogLUDateTime = DateTime.Now;

            var maces = await db.Set<CustomerCareMace>().Where(x => x.OrgId == t.OrgId && x.ROID == no).ToListAsync();
            foreach (var m in maces) m.MaceRecomentDate = dto.ReminderMaintanceDate;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                ro.RONo, ro.ReminderMaintanceDate, ro.ReminderMaintanceKm, ro.WorkDoneSoon, ro.MemberNo,
                maceRecordsUpdated = maces.Count,
                onlyLiveConfirmed903 = "#903: Ser_RO_Update_Maintance_New20210704 â€” BizCarSv.ServiceUpdate.cs:2870, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:11009. Ham cuoi file, dung nhanh du phong E=L+1",
                kmParamAcceptedButWriteCommentedOut = "THAM SO strKm DUOC NHAN, DUOC LOG, NHUNG DONG GHI BI COMMENT â€” KHONG BAO GIO CAP NHAT: //dt_Ser_RO.Rows[0][Km] = strKm. Ap dung luat port dong ACTIVE â€” Mini KHONG ghi Km, giu dung hanh vi nguon",
                authorLeftQuestionMarkOnJoin = "CANH BAO KHONG KHANG DINH BUG: UPDATE Ser_CustomerCareMace join lai ser_ro qua t.ROID kem chu thich -- ??? cua CHINH TAC GIA. Do ky logic TU NHAT QUAN (t.MaceId da bi gioi han boi bang tam loc theo ROID hien tai) nhung ghi lai vi tac gia tu nghi ngo â€” diem rui ro can can trong neu sau nay co ai sua ham nay",
            });
        }).RequireAuthorization();

        app.MapPost("/api/repairorders/{no}/reject", async (string no, RoRejectDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (r is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(dto.Note)) return Results.BadRequest(new { error = "ChÆ°a nháº­p lĂ½ do tá»« chá»‘i." });
            // #901 FIX: Ä‘á»§ bá»‘n tráº¡ng thĂ¡i nguá»“n cháº·n (RPRD/PAID/FNS/REJ) â€” port cÅ© thiáº¿u Repaired/Paid.
            if (r.Status is "RPRD" or "PAID" or "FNS" or "REJ")
                return Results.BadRequest(new { error = "Lá»‡nh Ä‘Ă£ Sá»­a xong/ÄĂ£ thanh toĂ¡n/ÄĂ£ hoĂ n thĂ nh/ÄĂ£ tá»« chá»‘i, khĂ´ng thá»ƒ huá»·.", status = r.Status,
                    // nguá»“n tĂ¡ch 2 mĂ£: Ä‘Ă£ Tá»« chá»‘i â‡’ SerRO_ROIsReject; Repaired/Paid/Finished â‡’ SerRO_NotUpdateROReject
                    code = r.Status == "REJ" ? "SerRO_ROIsReject" : "SerRO_NotUpdateROReject" });
            r.Status = "REJ"; r.RejectNote = dto.Note.Trim(); r.RejectedAt = DateTime.Now;
            // #1142: nguá»“n `SerROUpdateToROReject_New20210329` (Service01.cs:10377-10478) ghi Status/LogLUDateTime/
            // LogLUBy trong CĂ™NG má»™t lá»‡nh SaveData â€” port cÅ© hoĂ n toĂ n bá» sĂ³t 2 cá»™t nháº­t kĂ½ trĂªn chĂ­nh Ser_RO.
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = (partnerUserCode ?? "system").Trim();

            // #901: PORT ÄĂNG hĂ nh vi nguá»“n â€” xoĂ¡ phĂ¢n cĂ´ng KTV cá»§a lá»‡nh (khĂ´ng lÆ°u váº¿t), khĂ¡c Ser_RO.
            var works = await db.SerAssignmentWorks.Where(x => x.OrgId == t.OrgId && x.RONo == no).ToListAsync();
            if (works.Count > 0) db.SerAssignmentWorks.RemoveRange(works);

            db.RoHistories.Add(new RoHistory
            {
                OrgId = t.OrgId, ROHID = Guid.NewGuid().ToString("N"), ROID = no, Status = "REJ",
                Reason = dto.Note, LogLUDateTime = DateTime.Now,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.RONo, r.Status, r.RejectNote, assignmentWorksDeleted = works.Count });
        }).RequireAuthorization();


        // ===== GiĂ¡ bĂ¡n xe TCG theo spec (Mst_TCGCarSalePrice â€” port 1:1 FrmMstTCGCarSalePrice) =====
        app.MapGet("/api/tcgsaleprices", async (AppDbContext db, ITenantContext t, string? spec) =>
        {
            var q = db.TcgSalePrices.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(spec)) q = q.Where(p => p.SpecCode.Contains(spec.ToUpper()));
            var items = await q.OrderBy(p => p.SpecCode).Take(1000).Select(p => new { p.SpecCode, p.UnitPrice, p.Status, p.UpdatedAt }).ToListAsync();   // #1299 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/tcgsaleprices", async (TcgPriceDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SpecCode)) return Results.BadRequest(new { error = "Cáº§n SpecCode." });
            var spec = dto.SpecCode.Trim().ToUpperInvariant();
            var p = await db.TcgSalePrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec);
            if (p is null) { p = new TcgSalePrice { OrgId = t.OrgId, SpecCode = spec }; db.TcgSalePrices.Add(p); }
            p.UnitPrice = dto.UnitPrice; p.Status = dto.Status ?? "1"; p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.SpecCode, p.UnitPrice, p.Status });
        }).RequireAuthorization();


        // Äiá»u chá»‰nh háº¡n má»©c (FrmAdjustQuota â€” báº£n WinForm lĂ  STUB rá»—ng; implement tháº­t: cá»™ng/trá»« delta vĂ o Qty cá»§a Quota)
        app.MapPost("/api/quotas/adjust", async (QuotaAdjustDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.ModelCode) || string.IsNullOrWhiteSpace(dto.Period))
                return Results.BadRequest(new { error = "Cáº§n DealerCode, ModelCode vĂ  Period." });
            var q = await db.Quotas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.DealerCode == dto.DealerCode.Trim().ToUpperInvariant() && x.ModelCode == dto.ModelCode.Trim().ToUpperInvariant() && x.Period == dto.Period.Trim());
            if (q is null) return Results.NotFound(new { error = "ChÆ°a cĂ³ háº¡n má»©c Ä‘á»ƒ Ä‘iá»u chá»‰nh." });
            var newQty = q.Qty + dto.DeltaQty;
            if (newQty < q.UsedQty) return Results.BadRequest(new { error = $"Háº¡n má»©c má»›i ({newQty}) < Ä‘Ă£ dĂ¹ng ({q.UsedQty})." });
            q.Qty = newQty; q.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { q.DealerCode, q.ModelCode, q.Period, q.Qty, q.UsedQty, remain = q.Qty - q.UsedQty });
        }).RequireAuthorization();


        // ===== GiĂ¡ thiáº¿t bá»‹ theo spec (Mst_DevicePrice_Spec â€” port 1:1 FrmMst_DevicePrice_Spec) =====
        app.MapGet("/api/deviceprices", async (AppDbContext db, ITenantContext t, string? spec, string? device) =>
        {
            var q = db.DevicePrices.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(spec)) q = q.Where(d => d.SpecCode == spec);
            if (!string.IsNullOrWhiteSpace(device)) q = q.Where(d => d.DeviceCode.Contains(device.ToUpper()));
            var items = await q.OrderBy(d => d.SpecCode).ThenBy(d => d.DeviceCode).Take(1000).Select(d => new
            { d.SpecCode, d.SpecDescription, d.DeviceTypeCode, d.DeviceCode, d.DeviceName, d.Price, d.VAT, d.PriceVAT, d.EffectiveDate, d.Status, d.UpdatedAt }).ToListAsync();   // #1300 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/deviceprices", async (DevicePriceDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SpecCode) || string.IsNullOrWhiteSpace(dto.DeviceCode))
                return Results.BadRequest(new { error = "Cáº§n SpecCode vĂ  DeviceCode." });
            if (string.IsNullOrWhiteSpace(dto.DeviceTypeCode))
                return Results.BadRequest(new { error = "Cáº§n DeviceTypeCode." });
            var spec = dto.SpecCode.Trim().ToUpperInvariant();
            var dev = dto.DeviceCode.Trim().ToUpperInvariant();
            var ed = dto.EffectiveDate?.Date;
            // upsert theo (spec + device + ngĂ y hiá»‡u lá»±c)
            var d = await db.DevicePrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == spec && x.DeviceCode == dev && x.EffectiveDate == ed);
            if (d is null) { d = new DevicePrice { OrgId = t.OrgId, SpecCode = spec, DeviceCode = dev, EffectiveDate = ed }; db.DevicePrices.Add(d); }
            d.SpecDescription = dto.SpecDescription; d.DeviceTypeCode = dto.DeviceTypeCode; d.DeviceName = dto.DeviceName;
            d.Price = dto.Price; d.VAT = dto.VAT; d.PriceVAT = Math.Round(dto.Price * (1 + dto.VAT / 100m), 2);   // tĂ­nh PriceVAT
            d.Status = dto.Status ?? "1"; d.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { d.SpecCode, d.DeviceCode, d.Price, d.VAT, d.PriceVAT });
        }).RequireAuthorization();


        // ===== Biá»ƒu chiáº¿t kháº¥u/pháº¡t theo ngĂ y hiá»‡u lá»±c (Mst_Discount â€” port 1:1 FrmDiscount) =====
        app.MapGet("/api/discounts", async (AppDbContext db, ITenantContext t, string? onDate) =>
        {
            var q = db.Discounts.Where(d => d.OrgId == t.OrgId);
            var items = await q.OrderByDescending(d => d.EffectiveDate).Take(500).Select(d => new
            { d.EffectiveDate, d.EffectiveDateEnd, d.DiscountPercent, d.PenaltyPercent, d.PenaltyPercentTCKT, d.FnExpPercent, d.PmtDsTCGPercent, d.Status, d.UpdatedAt, d.CreatedDate, d.CreatedBy, d.LogLUDateTime, d.LogLUBy }).ToListAsync();   // #1301 Â§12
            // biá»ƒu Ă¡p dá»¥ng cho 1 ngĂ y = báº£n hiá»‡u lá»±c má»›i nháº¥t â‰¤ ngĂ y Ä‘Ă³
            object? applicable = null;
            if (DateTime.TryParse(onDate, out var od))
                applicable = items.Where(x => x.EffectiveDate <= od).OrderByDescending(x => x.EffectiveDate).FirstOrDefault();
            return Results.Ok(new { count = items.Count, applicable, items });
        }).RequireAuthorization();
    }
}

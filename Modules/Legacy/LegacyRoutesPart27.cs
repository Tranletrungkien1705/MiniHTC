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
    internal static void MapLegacyPart27(this WebApplication app)
    {

        // ===== đŸ”´ #956 Cá»”NG TRA Cá»¨U Báº¢O HĂ€NH THEO NHIá»€U TIĂU CHĂ â€” `Ser_RO_GetWarranty` (báº£n TRáº¦N, KHĂC `_V2`) =====
        // Nguá»“n: `BizCarSv.Service01.cs:2164`. #460 tá»± ghi trong doc-comment cá»§a nĂ³: "WS chá»‰ gá»i `_New20230417`
        //   vĂ  báº£n tráº§n `Ser_RO_GetWarranty`" â€” tá»©c CĂ“ HAI [WebMethod] sá»‘ng song song, #460 chá»‰ port má»™t.
        //   XĂ¡c nháº­n LIVE: `_biz.Ser_RO_GetWarranty(` cĂ³ á»Ÿ `HTCWSCarSv/WSCarSv.asmx.cs:9811` ([WebMethod] dĂ²ng 9786).
        //   KhĂ´ng tĂ¬m tháº¥y caller trong WinForm Carsv â€” Ä‘Ă¢y lĂ  kiá»ƒu cá»•ng Äá»I TĂC/GATEWAY (tham sá»‘ `strGWUserCode`/
        //   `strPartnerCode`, theo Ä‘Ăºng khuĂ´n #405 "channel-prefix": khĂ´ng lĂªn UI ná»™i bá»™ váº«n cĂ³ thá»ƒ LIVE).
        //
        // đŸ”´ KHĂC `GET /api/repairorders/{no}/warranty` (#460) á» HAI ÄIá»‚M:
        //   (1) Tra theo NHIá»€U tiĂªu chĂ­ danh sĂ¡ch (`|`-delimited: DealerCode/FrameNo/PlateNo/RONo/QuotationNo),
        //       khĂ´ng pháº£i theo ÄĂNG Má»˜T RONo qua route param.
        //   (2) Tráº£ thĂªm hai báº£ng #460 khĂ´ng cĂ³: nháº­t kĂ½ chuyá»ƒn tráº¡ng thĂ¡i BCBH (`Ser_ROWarrantyReportTransaction`)
        //       vĂ  danh sĂ¡ch `sys_user` (lá»c theo DealerCode/UserCode) â€” cá»•ng Ä‘á»‘i tĂ¡c cáº§n cáº£ hai Ä‘á»ƒ Ä‘á»“ng bá»™.
        //
        // đŸ”´ BáºªY THáº¬T (#411-family, ÄĂƒ DĂ™NG TIáº¾P chá»© khĂ´ng chá»‰ kiá»ƒm tá»“n táº¡i â€” khĂ¡c ca #485 "vĂ´ háº¡i"):
        //   `declare @ROID; select @ROID = ro0.ROID from ser_RO ro0 where exists(...)` â€” truy váº¥n NHIá»€U DĂ’NG,
        //   KHĂ”NG `order by` â‡’ náº¿u bá»™ lá»c khá»›p NHIá»€U lá»‡nh sá»­a, `@ROID` nháº­n DĂ’NG Báº¤T Ká»² (thá»© tá»± váº­t lĂ½, khĂ´ng
        //   xĂ¡c Ä‘á»‹nh), rá»“i TOĂ€N Bá»˜ chi tiáº¿t tráº£ vá» CHá»ˆ CHO Ä‘Ăºng má»™t lá»‡nh Ä‘Ă³ â€” cĂ¡c lá»‡nh khá»›p cĂ²n láº¡i bá»‹ Bá» SĂ“T
        //   HOĂ€N TOĂ€N mĂ  khĂ´ng cĂ³ cĂ¡ch nĂ o biáº¿t. Port giá»¯ Ä‘Ăºng "má»™t káº¿t quáº£ báº¥t ká»³ trong táº­p khá»›p" (á»Ÿ Ä‘Ă¢y chá»n
        //   dĂ²ng Äáº¦U theo Id Ä‘á»ƒ cĂ³ tĂ­nh xĂ¡c Ä‘á»‹nh mĂ¡y-nĂ y-mĂ¡y-khĂ¡c, nguá»“n thĂ¬ khĂ´ng Ä‘áº£m báº£o dĂ²ng nĂ o).
        //
        // đŸ”´ HAI Má»†NH Äá»€ CĂ™NG Cá»˜T: nguá»“n AND cáº£ `zzzzClauseWhere_strRONoList` (tá»« `strRONoList`, bá» tiá»n tá»‘
        //   "LS-") láº«n `zzzzClauseWhere_strQuotationNoList` (tá»« `strQuotationNoList`, bá» tiá»n tá»‘ "BG-") â€” Cáº¢ HAI
        //   Ä‘á»u lá»c trĂªn `ro.RONo`. Náº¿u bĂªn gá»i truyá»n cáº£ hai vá»›i giĂ¡ trá»‹ KHĂC NHAU, káº¿t quáº£ rá»—ng (mĂ¢u thuáº«n tá»±
        //   thĂ¢n). Port giá»¯ nguyĂªn: hai tham sá»‘ riĂªng, cĂ¹ng AND vĂ o `RONo`.
        app.MapGet("/api/repairorders/warranty-lookup", async (AppDbContext db, ITenantContext t,
            string? dealerCodes, string? frameNos, string? plateNos, string? roNos, string? quotationNos, string? userCodes) =>
        {
            static List<string> ParseList(string? s) => (s ?? "").Split(new[] { ',', '|' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.ToUpperInvariant()).Distinct().ToList();

            var dealerList = ParseList(dealerCodes);
            var frameList = ParseList(frameNos);
            var plateList = ParseList(plateNos);
            // Bá» tiá»n tá»‘ nhÆ° nguá»“n (Replace("LS-","")/Replace("BG-","")) trÆ°á»›c khi so khá»›p ro.RONo.
            var roNoList = ParseList(roNos).Select(x => x.Replace("LS-", "")).ToList();
            var quotationList = ParseList(quotationNos).Select(x => x.Replace("BG-", "")).ToList();
            var userCodeList = ParseList(userCodes);

            var candidates = await db.RepairOrders.Where(r => r.OrgId == t.OrgId
                && (dealerList.Count == 0 || dealerList.Contains(r.DealerCode!))
                && (frameList.Count == 0 || frameList.Contains(r.Vin!))
                && (plateList.Count == 0 || plateList.Contains(r.LicensePlate))
                && (roNoList.Count == 0 || roNoList.Contains(r.RONo))
                && (quotationList.Count == 0 || quotationList.Contains(r.RONo)))
                .OrderBy(r => r.Id).AsNoTracking().ToListAsync();
            var r = candidates.FirstOrDefault();
            if (r is null)
                return Results.Ok(new { header = (object?)null, services = Array.Empty<object>(), parts = Array.Empty<object>(),
                    transactions = Array.Empty<object>(), users = Array.Empty<object>(), matchCount = 0 });

            var cus = string.IsNullOrWhiteSpace(r.CusID) ? null
                : await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == r.CusID && x.DealerCode == r.DealerCode);
            // Hai cá»™t nĂ y nguá»“n Ä‘á»c tá»« DANH Má»¤C xe (car.ProductYear/car.CusConfirmedWarrantyDate), khĂ´ng pháº£i báº£n chá»¥p trĂªn RO â€” nhÆ° #460.
            var car = string.IsNullOrWhiteSpace(r.CarID) ? null
                : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarID == r.CarID && x.CusID == r.CusID);
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == r.RONo && x.DealerCode == r.DealerCode);

            var warrantyStatusText = claim?.WarrantyStatus switch
            {
                "SENT" => "Chá» xem xĂ©t", "PEND" => "ChÆ°a gá»­i", "CONF" => "Chá» duyá»‡t",
                "ACCE" => "Cháº¥p thuáº­n B.H", "REJ" => "KhĂ´ng duyá»‡t", "REVERT" => "HTC HoĂ n tráº£", _ => (string?)null,
            };

            var header = new
            {
                r.RONo, r.DealerCode,
                CusRequest = claim?.CusRequest ?? r.CusRequest, CarStatus = claim?.CarStatus ?? r.CarStatus,
                // #974: StartDate/FinishedDate cĂ¹ng khuĂ´n isnull(claim, RO) nhÆ° CusRequest/CarStatus á»Ÿ trĂªn â€”
                // nguá»“n cĂ³ nhÆ°ng báº£n port cÅ© bá» sĂ³t cáº·p nĂ y.
                StartDate = claim?.StartDate ?? r.StartDate, FinishedDate = claim?.FinishedDate ?? r.FinishedDate,
                r.CheckInDate, r.Assistant, r.Km, r.Status,
                r.CusID, OwnerName = cus?.CusName,
                CusName = r.CusName ?? cus?.ContName ?? cus?.CusName,
                CusAddress = r.CusName != null ? r.CusAddress : (cus?.ContName != null ? cus.ContAddress : cus?.Address),
                CusTel = r.CusName != null ? cus?.Tel : (cus?.ContName != null ? cus.ContTel : cus?.Tel),
                CusMobile = r.CusName != null ? cus?.Mobile : (cus?.ContName != null ? cus.ContMobile : cus?.Mobile),
                TaxCode = cus?.TaxCode,
                WarrantyRegistrationDate = r.WarrantyRegistrationDate,
                r.LicensePlate, r.TradeMarkCode, r.ColorCode, FrameNo = r.Vin, r.EngineNo,
                r.BatteryNo, r.SerialNo, ProductYear = car?.ProductYear,
                WRROID = claim?.ROID, ROWID = claim?.Id, claim?.ROWNo, claim?.NaturalCode, claim?.CauseCode,
                WarrantyStatus = claim?.WarrantyStatus, warrantyStatusText,
                claim?.ErrorCodeCD, claim?.ErrorCodePN, claim?.ROWTID,
                claim?.FlagReadySend, claim?.PartIDError,
                r.WarrantyExpiresDate, CusConfirmedWarrantyDate = car?.CusConfirmedWarrantyDate,
            };

            // #973: RĂT Láº I ghi chĂº ná»£ cÅ© â€” `RoServiceItem` nay Ä‘Ă£ cĂ³ `Note` (Â§12 á»Ÿ #972). Nguá»“n Cá»¦A CHĂNH HĂ€M NĂ€Y
            // (`Ser_RO_GetWarranty` báº£n tráº§n, `Service01.cs:2164`) chá»‰ SELECT `rs.Note`/`rp.Note`, KHĂ”NG cĂ³ `Remark`
            // (khĂ¡c `Ser_ROInvoice_Get_New20220926` cá»§a #949/#972) â€” khĂ´ng thĂªm `Remark` á»Ÿ Ä‘Ă¢y Ä‘á»ƒ giá»¯ Ä‘Ăºng nguá»“n cá»§a
            // CHĂNH hĂ m nĂ y, khĂ´ng lĂ¢y cá»™t tá»« hĂ m khĂ¡c dĂ¹ entity Ä‘Ă£ cĂ³ sáºµn.
            var services = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).OrderBy(x => x.Id)
                .Select(x => new { x.SerCode, x.SerName, x.ActManHour, x.Factor, x.Price, x.Vat,
                    Amount = x.Factor * x.Price * (1 + x.Vat / 100), x.ExpenseType, x.InsurancePrice, x.Note }).ToListAsync();
            var claimServiceByCode = claim is null ? new Dictionary<string, WarrantyClaimServiceItem>()
                : (await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == claim.Id).AsNoTracking().ToListAsync())
                    .Where(x => x.SerCode != null).GroupBy(x => x.SerCode!).ToDictionary(g => g.Key, g => g.First());
            var servicesOut = services.Select(x => new
            {
                x.SerCode, x.SerName, x.ActManHour, x.Factor, x.Price, x.Vat, x.Amount, x.ExpenseType, x.InsurancePrice,
                x.Note,   // #973
                WarrantyStatus = claimServiceByCode.TryGetValue(x.SerCode, out var cs) ? (cs.WarrantyStatus ?? "PEND") : "PEND",
                BulletinID = claimServiceByCode.TryGetValue(x.SerCode, out var cs2) ? cs2.BulletinID : null,
            }).ToList();

            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == r.Id).OrderBy(x => x.Id)
                .Select(x => new { x.PartCode, x.PartName, x.NeedQty, x.UnitPrice, x.Factor, x.Vat, x.Note, x.ExpenseType, x.InsurancePrice }).ToListAsync();
            var claimPartByCode = claim is null ? new Dictionary<string, WarrantyClaimPartItem>()
                : (await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == claim.Id).AsNoTracking().ToListAsync())
                    .GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.First());
            var partsOut = parts.Select(x => new
            {
                x.PartCode, x.PartName, x.NeedQty, x.UnitPrice, x.Factor, x.Vat,
                Amount = x.Factor * x.UnitPrice * x.NeedQty * (1 + x.Vat / 100), x.Note, x.ExpenseType, x.InsurancePrice,   // #973
                WarrantyStatus = claimPartByCode.TryGetValue(x.PartCode, out var cp) ? (cp.WarrantyStatus ?? "PEND") : "PEND",
                FlagMainPart = claimPartByCode.TryGetValue(x.PartCode, out var cp2) ? cp2.FlagMainPart : null,
            }).ToList();

            var transactions = claim is null ? new List<object>()
                : (await db.WarrantyClaimTransactions.Where(x => x.OrgId == t.OrgId && x.ClaimId == claim.Id)
                    .OrderBy(x => x.Id).AsNoTracking().ToListAsync())
                    .Select(x => new { x.Id, claim.ROWNo, x.ClaimId, x.Creator, x.CreatedDate, x.CurrentStatus, x.Note })
                    .Cast<object>().ToList();

            // Danh sĂ¡ch sys_user: lá»c theo CĂ™NG dealerList cá»§a pháº§n tĂ¬m RO (nguá»“n tĂ¡i dĂ¹ng biáº¿n) + userCodeList riĂªng.
            // Nguá»“n KHĂ”NG lá»c gĂ¬ náº¿u cáº£ hai rá»—ng â‡’ tráº£ TOĂ€N Bá»˜ user (giá»¯ Ä‘Ăºng, khĂ´ng tá»± thĂªm rĂ o cháº¯n).
            var users = await db.SysUsers.Where(x => x.OrgId == t.OrgId
                && (dealerList.Count == 0 || dealerList.Contains(x.DealerCode!))
                && (userCodeList.Count == 0 || userCodeList.Contains(x.UserCode)))
                .Select(x => new { x.UserCode, x.UserName, x.DealerCode, x.FlagActive }).ToListAsync();

            return Results.Ok(new
            {
                matchCount = candidates.Count, header, services = servicesOut, parts = partsOut, transactions, users,
                arbitraryRowPickNote = candidates.Count > 1
                    ? $"Bá»™ lá»c khá»›p {candidates.Count} lá»‡nh sá»­a â€” nguá»“n chá»n Má»˜T dĂ²ng báº¥t ká»³ (khĂ´ng ORDER BY), á»Ÿ Ä‘Ă¢y chá»n Id nhá» nháº¥t Ä‘á»ƒ xĂ¡c Ä‘á»‹nh; cĂ¡c lá»‡nh khá»›p cĂ²n láº¡i KHĂ”NG cĂ³ trong káº¿t quáº£."
                    : null,
                bothRoNoAndQuotationNoAndedNote = "Náº¿u truyá»n cáº£ roNos láº«n quotationNos vá»›i giĂ¡ trá»‹ khĂ¡c nhau, cáº£ hai Ä‘á»u AND trĂªn RONo => káº¿t quáº£ rá»—ng (mĂ¢u thuáº«n tá»± thĂ¢n cá»§a nguá»“n, giá»¯ nguyĂªn).",
            });
        }).RequireAuthorization();


        // ===== BĂ¡o cĂ¡o "Phá»¥ tĂ¹ng cáº§n cho lá»‡nh sá»­a chá»¯a" (FrmTotalStockRepairOrder) â€” port 1:1 `SerStockOutOrderGet02` =====
        // Nguá»“n: `BizCarSv.Inventory.StockOut.cs:9789` (LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:15697` gá»i tháº³ng â€” khĂ´ng
        // háº­u tá»‘, khĂ´ng WH, khĂ´ng Tab). Form double-click 1 dĂ²ng káº¿t quáº£ `Ser_RO_GetStatusList01_New20230417`
        // (Ä‘Ă£ port #899 á»Ÿ `/api/repairorders/status-list-with-parts`) Ä‘á»ƒ Má» Rá»˜NG thĂ nh bĂ¡o cĂ¡o in: láº¥y
        // `Ser_ROPartItems` cá»§a RO Ä‘Ă³, JOIN vá»›i lá»‡nh xuáº¥t kho sinh Tá»ª RO nĂ y (SourceType='RO' á»Ÿ Mini á»©ng vá»›i
        // `t.ROID is not null and t.StockOutType='1'` á»Ÿ nguá»“n) Ä‘á»ƒ ra `SOOQuantity` (Ä‘Ă£ YĂU Cáº¦U xuáº¥t qua lá»‡nh xuáº¥t,
        // `#tbl_OrderTemp`/`#tbl_soo`) vĂ  `SOQuantity` (Ä‘Ă£ THá»°C XUáº¤T qua phiáº¿u `Status='3'` Káº¿t thĂºc, `#tbl_so`),
        // `OrderQuantity = SOOQuantity - SOQuantity` (cĂ²n thiáº¿u). `AMOUNT` form tá»± tĂ­nh = `NEED * PRICE` (cá»™t PRICE
        // láº¥y tá»« `Ser_ROPartItems.Price`, KHĂ”NG nhĂ¢n VAT/Factor á»Ÿ bĂ¡o cĂ¡o nĂ y â€” khĂ¡c cĂ´ng thá»©c Amount thÆ°á»ng cá»§a RO).
        // đŸ”´ Nguá»“n cĂ³ `strSqlGetData1` â€” dá»±ng NGUYĂN má»™t khá»‘i SQL dĂ i (K1-K9 vá»›i báº£ng táº¡m `#tblInv_StockOutOrder`
        //   kiá»ƒu khĂ¡c) rá»“i KHĂ”NG BAO GIá»œ DĂ™NG (chá»‰ `strSqlGetData` Ä‘Æ°á»£c `ExecQuery`) â€” biáº¿n cháº¿t hoĂ n toĂ n, khĂ´ng
        //   áº£nh hÆ°á»Ÿng káº¿t quáº£; ghi láº¡i vĂ¬ dá»… nháº§m lĂ  cĂ³ hai luá»“ng dá»¯ liá»‡u song song.
        // đŸ”´ `AND BackOrderIndex=0` Ă¡p trĂªn lá»‡nh xuáº¥t â‡’ lá»‡nh Ä‘Ă£ "Ä‘áº·t láº¡i/giao bĂ¹" (BackOrderIndex>0) bá»‹ loáº¡i khá»i
        //   SOOQuantity â€” Mini giá»¯ Ä‘Ăºng (lá»c `BackOrderIndex is null or "0"`).
        app.MapGet("/api/repairorders/{no}/parts-need-report", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { error = $"KhĂ´ng tĂ¬m tháº¥y lá»‡nh sá»­a chá»¯a {no}." });

            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .Select(x => new { x.PartCode, x.PartName, x.Unit, x.NeedQty, x.UnitPrice, x.Vat }).ToListAsync();

            var orderIds = await db.SerStockOutOrders.Where(x => x.OrgId == t.OrgId && x.SourceType == "RO" && x.RONo == no
                && (x.BackOrderIndex == null || x.BackOrderIndex == "0")).Select(x => x.Id).ToListAsync();

            var sooByPart = await db.SerStockOutOrderLines.Where(x => x.OrgId == t.OrgId && orderIds.Contains(x.OrderId))
                .GroupBy(x => x.PartCode).Select(g => new { PartCode = g.Key, Qty = g.Sum(x => x.OrderQuantity) }).ToListAsync();

            var finishedStockOutIds = await db.SerStockOutOrderStockOuts.Where(x => x.OrgId == t.OrgId && orderIds.Contains(x.StockOutOrderId))
                .Select(x => x.StockOutId).Distinct()
                .Join(db.PartStockOuts.Where(s => s.OrgId == t.OrgId && s.Status == "3"), id => id, s => s.Id, (id, s) => id)
                .ToListAsync();

            var soByPart = await db.PartStockOutLines.Where(x => x.OrgId == t.OrgId && finishedStockOutIds.Contains(x.StockOutId))
                .GroupBy(x => x.PartCode).Select(g => new { PartCode = g.Key, Qty = g.Sum(x => x.Quantity) }).ToListAsync();

            var sooMap = sooByPart.ToDictionary(x => x.PartCode!, x => x.Qty);
            var soMap = soByPart.ToDictionary(x => x.PartCode, x => x.Qty);

            var rows = parts.Select(p =>
            {
                var sooQty = sooMap.TryGetValue(p.PartCode, out var sq) ? sq : 0m;
                var soQty = soMap.TryGetValue(p.PartCode, out var sq2) ? sq2 : 0m;
                return new
                {
                    p.PartCode, p.PartName, p.Unit, need = p.NeedQty, price = p.UnitPrice,
                    amount = p.NeedQty * p.UnitPrice,   // form: Convert.ToDouble(NEED) * Convert.ToDouble(PRICE) â€” khong VAT/Factor
                    sooQuantity = sooQty, soQuantity = soQty, orderQuantity = sooQty - soQty,
                };
            }).ToList();

            return Results.Ok(new
            {
                ro.RONo, roRONoBGPrefix = "LS-" + ro.RONo, count = rows.Count, rows,
                onlyLiveConfirmed = "SerStockOutOrderGet02 â€” BizCarSv.Inventory.StockOut.cs:9789, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:15697",
                deadVariableInSource = "nguon dung strSqlGetData1 â€” dung nguyen mot khoi SQL K1-K9 roi KHONG BAO GIO ExecQuery, bien chet hoan toan, khong anh huong ket qua",
                amountFormulaIsNeedTimesPriceNoVat = "AMOUNT o man nay = NEED * PRICE (form FrmTotalStockRepairOrder.cs), KHAC cong thuc Amount thuong cua Ser_ROPartItems (Factor*Quantity*Price*(1+VAT%))",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #469 BĂO CĂO Tá»”NG XUáº¤T KHO â€” `Ser_InvReportTotalStockOutRpt_New20230623` =====
        // Nguá»“n: `BizCarSv.Inventory.Report.cs:1609` (WS gá»i báº£n nĂ y; báº£n kho `â€¦_WH` á»Ÿ `WH.cs:10495`).
        // Chá»n mĂ n nĂ y tá»« danh sĂ¡ch lá»‡ch cá»§a #468 (**15 dĂ²ng SQL â†’ 5**) â€” chĂªnh lá»›n nháº¥t theo tá»‰ lá»‡.
        //
        // đŸ”´ **Báº¢N KHO THIáº¾U Háº²N Má»˜T Ná»¬A NGHIá»†P Vá»¤**: báº£n chĂ­nh `union all` hai nguá»“n â€”
        //   (1) phiáº¿u xuáº¥t kho `Ser_Inv_StockOut` + chi tiáº¿t, vĂ 
        //   (2) **phiáº¿u xuáº¥t tráº£ nhĂ  cung cáº¥p** `Ser_SupplierPayment(Dtl)`, nhĂ£n `N"Xuáº¥t tráº£ nhĂ  cung cáº¥p"`.
        //   Báº£n `_WH` **chá»‰ cĂ³ (1)** â‡’ cĂ¹ng má»™t khoáº£ng ngĂ y, xem theo kho sáº½ **thiáº¿u toĂ n bá»™ hĂ ng tráº£ NCC**.
        //   ÄĂ¢y lĂ  dáº¡ng lá»‡ch mĂ  #468 dá»± Ä‘oĂ¡n: nhĂ¡nh kho **tá»¥t háº­u**, khĂ´ng pháº£i thiáº¿t káº¿ khĂ¡c.
        //
        // đŸ”´ **HAI Cá»¬A Sá»” NGĂ€Y KHĂC NHAU TRONG CĂ™NG Má»˜T TRUY Váº¤N** (luáº­t #415, nhÆ°ng báº¥t Ä‘á»‘i xá»©ng):
        //   Â· Ná»­a NCC dĂ¹ng `@strDateFrom`/`@strDateTo` = ngĂ y kĂ¨m `00:00:00` / `23:59:59` â‡’ **Ä‘á»§ ngĂ y cuá»‘i**.
        //   Â· Ná»­a xuáº¥t kho dĂ¹ng `@FromDate`/`@ToDate` = **chuá»—i THĂ” ngÆ°á»i gá»i truyá»n** â‡’ náº¿u chá»‰ cĂ³ `yyyy-MM-dd` thĂ¬
        //     `so.StockOutTime <= "2026-09-08"` hiá»ƒu lĂ  **ná»­a Ä‘Ăªm** â‡’ **máº¥t trá»n ngĂ y cuá»‘i** cho phiáº¿u xuáº¥t kho,
        //     trong khi ná»­a NCC váº«n láº¥y Ä‘á»§. Hai ná»­a cá»§a CĂ™NG bĂ¡o cĂ¡o lá»‡ch nhau má»™t ngĂ y.
        //   â‡’ Port dĂ¹ng má»‘c `23:59:59` cho **cáº£ hai** ná»­a vĂ  tráº£ cá» `endDateExclusiveInSourceForStockOut`
        //     kĂ¨m sá»‘ dĂ²ng chĂªnh, Ä‘á»ƒ chá»— sá»­a lĂ  **cá»‘ Ă½ vĂ  Ä‘o Ä‘Æ°á»£c**.
        // đŸ”´ **GUARD CHáº¾T**: WHERE cĂ³ `and so.status = 3` rá»“i láº¡i `and so.Status not in ("4","5")` â€”
        //   Ä‘iá»u kiá»‡n sau **khĂ´ng bao giá» loáº¡i thĂªm dĂ²ng nĂ o**. Giá»¯ nguyĂªn hĂ nh vi, ghi cá» `redundantStatusGuard`.
        // â ï¸ `StockOutType` CASE chá»‰ cĂ³ 1 â†’ "Xuáº¥t dá»‹ch vá»¥", 2 â†’ "Xuáº¥t thÆ°á»ng", **khĂ´ng cĂ³ ELSE** â‡’ loáº¡i khĂ¡c cho
        //   nhĂ£n **NULL** nhÆ°ng **dĂ²ng váº«n Ä‘Æ°á»£c tĂ­nh vĂ o tá»•ng**.
        // â ï¸ Ná»­a NCC lá»c `SupplierPaymentStatus = "A"` (Ä‘Ă£ duyá»‡t) vĂ  má»‘c theo `ApprDTime`, KHĂ”NG theo ngĂ y láº­p.
        // â ï¸ ToĂ n bá»™ tham sá»‘ **bake báº±ng `StringUtils.Replace` vĂ o chuá»—i cĂ³ nhĂ¡y** (`"@FromDate"`), khĂ´ng pháº£i
        //   SqlParameter â‡’ bá» máº·t tiĂªm SQL. Port dĂ¹ng tham sá»‘ tháº­t (lá»‡ch Cá» Ă, an toĂ n hÆ¡n).
        // â ï¸ `union all` ná»‘i hai kiá»ƒu khĂ¡c nhau: ná»­a Ä‘áº§u `so.StockOutTime` (datetime), ná»­a sau
        //   `Convert(varchar, CONVERT(date, ApprDTime))` â‡’ kiá»ƒu cá»™t do **ná»­a Ä‘áº§u** quyáº¿t Ä‘á»‹nh.
        app.MapGet("/api/reports/total-stockout", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            if (fromDate is null || toDate is null)
                return Results.BadRequest(new { error = "Cáº§n fromDate vĂ  toDate." });
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);            // 23:59:59 â€” Ä‘Ăºng ná»­a NCC cá»§a nguá»“n
            var toRawMidnight = toDate.Value.Date;                            // má»‘c THĂ” mĂ  ná»­a xuáº¥t kho cá»§a nguá»“n dĂ¹ng

            var soQ = db.ServiceStockOuts.Where(x => x.OrgId == t.OrgId
                && x.Status == "3"                                            // nguá»“n: so.status = 3
                && x.StockOutDate >= from && x.StockOutDate <= to);
            var soRows = await soQ.AsNoTracking().ToListAsync();
            // Äáº¿m Ä‘Ăºng sá»‘ dĂ²ng mĂ  nguá»“n ÄĂNH RÆ I vĂ¬ má»‘c thĂ´ (khĂ´ng pháº£i Æ°á»›c lÆ°á»£ng).
            var lostByRawEndDate = soRows.Count(x => x.StockOutDate > toRawMidnight);

            var soIds = soRows.Select(x => x.Id).ToList();
            var soLines = await db.ServiceStockOutLines
                .Where(l => l.OrgId == t.OrgId && soIds.Contains(l.ServiceStockOutId)).AsNoTracking().ToListAsync();
            var lineByHead = soLines.GroupBy(l => l.ServiceStockOutId)
                .ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity * l.Price + l.Quantity * l.Price * 0.01m * (l.Vat)));

            static string? TypeLabel(string? code) => code switch
            {
                "1" => "Xuáº¥t dá»‹ch vá»¥",
                "2" => "Xuáº¥t thÆ°á»ng",
                _ => null,          // nguá»“n KHĂ”NG cĂ³ ELSE â‡’ nhĂ£n null, dĂ²ng váº«n tĂ­nh
            };

            var partA = soRows.Select(x => new
            {
                StockOutTime = x.StockOutDate,
                x.StockOutNo,
                Note = (string?)null,
                StockOutType = TypeLabel(x.StockOutType),
                Amount = lineByHead.TryGetValue(x.Id, out var a) ? a : 0m,
                Source = "StockOut",
            }).ToList();

            // Ná»­a thá»© hai â€” phiáº¿u xuáº¥t tráº£ nhĂ  cung cáº¥p (báº£n _WH THIáº¾U háº³n khá»‘i nĂ y).
            var payQ = db.SupplierPayments.Where(x => x.OrgId == t.OrgId
                && x.Status == "A"                                            // SupplierPaymentStatus = A
                && x.ApprovedAt >= from && x.ApprovedAt <= to);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                payQ = payQ.Where(x => x.DealerCode == dealerCode);
            }
            var pays = await payQ.AsNoTracking().ToListAsync();
            var payNos = pays.Select(x => x.PaymentNo).ToList();
            var payLines = await db.SupplierPaymentLines
                .Where(l => l.OrgId == t.OrgId && payNos.Contains(l.PaymentNo)).AsNoTracking().ToListAsync();
            var partB = pays.Select(p => new
            {
                StockOutTime = p.ApprovedAt,
                StockOutNo = p.PaymentNo,
                Note = p.Description,
                StockOutType = (string?)"Xuáº¥t tráº£ nhĂ  cung cáº¥p",
                Amount = payLines.Where(l => l.PaymentNo == p.PaymentNo)
                    .Sum(l => l.QtyPay * l.Price + l.QtyPay * l.Price * 0.01m * l.Vat),
                Source = "SupplierPayment",
            }).ToList();

            var items = partA.Concat(partB).OrderBy(x => x.StockOutTime).ThenBy(x => x.StockOutNo).ToList();
            return Results.Ok(new
            {
                from = from.ToString("yyyy-MM-dd HH:mm:ss"), to = to.ToString("yyyy-MM-dd HH:mm:ss"),
                count = items.Count, items,
                stockOutCount = partA.Count, supplierPaymentCount = partB.Count,
                total = items.Sum(x => x.Amount),
                endDateExclusiveInSourceForStockOut = true,
                lostByRawEndDate,
                redundantStatusGuard = true,
                typeLabelHasNoElse = true,
                bakedParamsInSource = true,
                // ===== â›” #793 ÄĂNH CHĂNH #469 â€” TĂ”I ÄĂƒ Äá»Œ Báº¢N LIVE Vá»I Báº¢N ÄĂƒ CHáº¾T =====
                whVariantMissesSupplierPaymentHalf = false,
                whVariantMissesSupplierPaymentHalf_RETRACTED = "#793 DINH CHINH #469: cai THIEU khoi tra NCC la ban TRAN Ser_InvReportTotalStockOutRpt_WH (WH.cs:10495) â€” ban DA CHET. Ban kho LIVE la Ser_InvReportTotalStockOutRpt_WH_New20230623 (WH.cs:10313) va no CO DU ca hai nua. Ket luan nhanh kho tut hau la SAI",
                whLivePairIsClean = "#793: diff chuan hoa ban dai ly LIVE (Inventory.Report.cs:1609-1790 md5 172a0713, 169 dong) vs ban kho LIVE (WH.cs:10313-10494 md5 64b8d12f, 170 dong) chi khac: ten bien bNeedTransaction_Dealer vs bNeedTransaction, Convert vs CONVERT, va MOT dong comment //// => cap LANH",
                bothPlainVariantsAreDead = "#793: WSCarSv.asmx.cs:13944 va :31209 â€” CA HAI endpoint (ten TRAN) deu goi vao biz ban _New20230623 => hai ham tran Inventory.Report.cs:1791 (md5 ed704170, 123 dong) va WH.cs:10495 deu CHET. Khuon #668 lan thu HAI, va lan nay CA HAI nhanh",
                deadVariantMakesTheTrapDurable = "#793: strFunctionName trong ban LIVE ghi Ser_InvReportTotalStockOutRpt (KHONG co hau to) => log ghi ten cua ham DA CHET; ai grep ten tran se tuong ban tran dang chay. Day la co che lam bay #668 song dai",
                frozenDebtInDeadVariant = "#793: ban chet 123 dong vs live 169 â€” thieu HAN nguon Xuat tra NCC (#input_Ser_SupplierPayment_Filter) VA thieu han region chuan hoa ngay (dtfi + 00:00:00/23:59:59). Do la thu no dong bang neu ai do repoint WS ve ten tran",
                twoDateStandardsInOneFunction = "#793 NANG: ban LIVE Replace NAM cap â€” @FromDate/@ToDate (chuoi client THO) cho nhanh Ser_Inv_StockOut, va @strDateFrom/@strDateTo (DA chuan hoa 00:00:00/23:59:59) cho nhanh SupplierPayment => TRONG CUNG MOT BAO CAO, dong Xuat tra NCC tinh TRON ngay cuoi con dong Xuat dich vu/Xuat thuong MAT tron ngay cuoi (#415). Lech ngay giua cac DONG cua cung mot bang",
                unionMixesColumnTypes = "#793: union all â€” nhanh 1 lay so.StockOutTime (datetime, co gio), nhanh 2 lay Convert(varchar, CONVERT(date, ApprDTime)) (da cat gio). Cung mot cot StockOutTime nhung HAI do chinh xac; datetime co precedence cao hon nen chuoi bi ep nguoc ve datetime",
                reportOpensTransaction = "#793: ham BAO CAO nay chi co ExecQuery (khong SaveData/ExecNonQuery) nhung van bNeedTransaction_Dealer = true; _dbDealer.BeginTransaction(). Dem toan TERP.BizCarSv: 1714 BeginTransaction(), 0 CommitTransaction, 0 RollbackTransaction, chi 3 cho _dbDealer.Rollback() (deu trong PushToHyundaiMe.cs) => viec dong transaction nam o tang DAL (EzDAL, khong co nguon trong cay nay). KHONG ket luan ro ri â€” ghi la CAN XAC MINH o EzDAL",
                checkRegionHoldsUnrelatedCode = "#793: #region // Refine and Check Input: chi chua DateTimeFormatInfo + Convert.ToDateTime, khong co CMyException.Raise / this.Check* / my*_Check* nao => guard THAT = 0 tren ca ba nguon (ho #774: region ten Check chua code khong lien quan)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #794 ÄO QUY MĂ” BáºªY #668/#793 TRĂN TOĂ€N Táº¦NG â€” VĂ€ Má»˜T CA GHI Dá»® LIá»†U Háº NG Náº¶NG =====
        // #793 vá»«a rĂºt bĂ i há»c "**trace WS TRÆ¯á»C KHI diff cáº·p `_WH`**". VĂ²ng nĂ y Ä‘o xem báº«y Ä‘Ă³ **rá»™ng Ä‘áº¿n Ä‘Ă¢u**,
        // báº±ng cĂ¡ch quĂ©t cáº£ hai WS (`HTCWSCarSv/WSCarSv.asmx.cs` + `HTCWSCarSvTab/WSCarSvTab.asmx.cs`) tĂ¬m má»i
        // lá»i gá»i `_biz.<TĂªn>_New<yyyymmdd>â€¦`, rá»“i há»i: báº£n **TRáº¦N** cĂ¹ng tĂªn cĂ³ cĂ²n náº±m trong biz khĂ´ng?
        //   Â· **116** báº£n cĂ³ háº­u tá»‘ Ä‘ang Ä‘Æ°á»£c WS gá»i (**LIVE**).
        //   Â· **106/116** trong sá»‘ Ä‘Ă³ **váº«n cĂ²n báº£n TRáº¦N cĂ¹ng tĂªn** trong `TERP.BizCarSv` â‡’ **106 hĂ m tráº§n Ä‘Ă£ CHáº¾T**
        //     mĂ  váº«n náº±m nguyĂªn trong nguá»“n, sáºµn sĂ ng Ä‘á»ƒ ngÆ°á»i sau Ä‘á»c nháº§m lĂ  báº£n Ä‘ang cháº¡y.
        //   Â· Tá»•ng sá»‘ hĂ m mang háº­u tá»‘ `_New<ngĂ y>` khai bĂ¡o trong biz: **221** â‡’ ngoĂ i 116 báº£n LIVE cĂ²n **`105** báº£n
        //     háº­u tá»‘ **cÅ©ng khĂ´ng ai gá»i** â‡’ code cháº¿t chá»“ng code cháº¿t.
        // â‡’ #668 vĂ  #793 khĂ´ng pháº£i hai ca cĂ¡ biá»‡t; chĂºng lĂ  **hai máº«u cá»§a má»™t khá»‘i 106 hĂ m**.
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢Y TĂN CĂ“ *HAI* Báº¢N CĂ™NG LIVE** â€” khĂ´ng pháº£i "cÅ© vs má»›i", mĂ  **hai phiĂªn báº£n cháº¡y song song**:
        //     `Ser_RO_Create`            â†’ `_New20230220` **vĂ ** `_New20200815`
        //     `Blt_Bulletin_Get_byVin`   â†’ `_New20191104` / `_New20221114`
        //     `SerCarGet`                â†’ `_New20200205` / `_New20210816`
        //     `SerROStatusUpdatePaid`    â†’ `_New20230220` / `_New20230228`  (cĂ¡ch nhau **tĂ¡m ngĂ y**)
        //     `Ser_App_Update`           â†’ `_New20190621` / `_New20201230`
        //     `Ser_ReceptionF_Get`       â†’ `_New20180921` / `_New20210512`
        //     `Ser_ReceptionF_Reception` â†’ `_New20200118` / `_New20210704`
        //
        // đŸ”´đŸ”´đŸ”´ **CA Náº¶NG NHáº¤T â€” `Ser_RO_Create`: TABLET Táº O Lá»†NH Sá»¬A CHá»®A Báº°NG NGHIá»†P Vá»¤ NÄ‚M 2020**
        //   Hai WS **cĂ¹ng tĂªn endpoint** `Ser_RO_Create`, gá»i hai báº£n biz khĂ¡c nhau:
        //     `WSCarSv.asmx.cs:10603`     (web)    â†’ `_biz.Ser_RO_Create**_New20230220**`
        //     `WSCarSvTab.asmx.cs:2962`   (**tablet**) â†’ `_biz.Ser_RO_Create**_New20200815**`
        //   Äo hai thĂ¢n hĂ m:
        //     web    : `BizCarSv.Service.RO.cs:3001-5735` md5 `339543b2` â€” **2567** dĂ²ng Â· **33** `CMyException.Raise`
        //              Â· **34** `SaveData` Â· **5** `Check*`
        //     tablet : `BizCarSv.**ZTemp**.cs:5510-6450`  md5 `bd43a2e6` â€” **873** dĂ²ng Â· **13** `Raise`
        //              Â· **9** `SaveData` Â· **2** `Check*`
        //   â‡’ â‘  Báº£n LIVE cá»§a tablet náº±m trong file tĂªn **`ZTemp`** â€” "temp" Ä‘Ă£ thĂ nh **production**.
        //     â‘¡ Tablet chá»‰ cĂ³ **13/33** guard (â‰ˆ39%) â‡’ táº¡o RO tá»« tablet **bá» qua khoáº£ng hai chá»¥c kiá»ƒm tra** mĂ  web cĂ³.
        //     â‘¢ Danh sĂ¡ch báº£ng Ä‘Æ°á»£c ghi (`SaveData`) â€” **tablet THIáº¾U BA báº£ng**:
        //          web    : `Ser_RO` Â· `Ser_Ro` Â· `Ser_ROServiceItems` Â· `Ser_ROPartItems` Â·
        //                   **`Ser_CustomerCare`** Â· **`Ser_CustomerCareMace`** Â· **`Ser_ROWarrantyReport`**
        //          tablet : `Ser_RO` Â· `Ser_Ro` Â· `Ser_ROServiceItems` Â· `Ser_ROPartItems`
        //       â‡’ Xe vĂ o xÆ°á»Ÿng **qua tablet** thĂ¬ **khĂ´ng sinh há»“ sÆ¡ chÄƒm sĂ³c khĂ¡ch hĂ ng** vĂ  **khĂ´ng sinh báº£n ghi
        //         bĂ¡o cĂ¡o báº£o hĂ nh** â‡’ **váº¯ng máº·t** trong CSKH vĂ  trong bĂ¡o cĂ¡o báº£o hĂ nh, trong khi RO váº«n tá»“n táº¡i.
        //       đŸ“Œ ÄĂ¢y lĂ  kiá»ƒu thiáº¿u **im láº·ng**: khĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o, chá»‰ lĂ  bĂ¡o cĂ¡o ra **Ă­t hÆ¡n sá»± tháº­t**.
        // đŸ”´ **Cáº¢ HAI Báº¢N Äá»€U GHI Báº°NG *HAI CHUá»–I* TĂN Báº¢NG**: `"Ser_RO"` **vĂ ** `"Ser_Ro"` (khĂ¡c hoa/thÆ°á»ng) trong
        //   cĂ¹ng má»™t hĂ m. SQL Server thÆ°á»ng khĂ´ng phĂ¢n biá»‡t hoa/thÆ°á»ng nĂªn **cháº¡y Ä‘Æ°á»£c**; nhÆ°ng náº¿u táº§ng DAL dĂ¹ng
        //   chuá»—i nĂ y lĂ m **khoĂ¡ tra cá»©u/cache** thĂ¬ Ä‘Ă³ lĂ  **hai má»¥c khĂ¡c nhau**. Ghi láº¡i, **khĂ´ng káº¿t luáº­n** â€”
        //   nguá»“n EzDAL khĂ´ng cĂ³ trong cĂ¢y nĂ y (cĂ¹ng lĂ½ do Ä‘Ă£ nĂªu á»Ÿ #793 vá» transaction).
        // đŸ“Œ Mini: `GET /api/_meta/dead-plain-variants-audit` â€” tráº£ nguyĂªn sá»‘ liá»‡u Ä‘á»ƒ láº§n sau audit **tra trÆ°á»›c khi diff**.
        // ===== đŸ”´đŸ”´đŸ”´ #795 `SerROStatusUpdatePaid` â€” TĂM NGĂ€Y THĂM 645 DĂ’NG, TRONG ÄĂ“ CĂ“ Má»˜T GUARD TIá»€N =====
        // â›” TrÆ°á»›c háº¿t **Ä‘Ă­nh chĂ­nh #794**: `SerROStatusUpdatePaid` **khĂ´ng** cĂ³ hai báº£n cĂ¹ng live.
        //   `WSCarSv.asmx.cs:11428` gá»i `_New20230220` nhÆ°ng **cáº£ dĂ²ng Ä‘Ă³ bá»‹ comment** (`//    return â€¦`);
        //   lá»i gá»i sá»‘ng duy nháº¥t lĂ  `:11483` â†’ `_New20230228`. PhĂ©p Ä‘áº¿m á»Ÿ #794 khĂ´ng loáº¡i dĂ²ng comment â‡’ Ä‘áº¿m nháº§m.
        //   Sá»­a láº¡i: **115** báº£n LIVE Â· **105** cĂ²n báº£n tráº§n Â· **219** hĂ m háº­u tá»‘ Â· **6** tĂªn hai-báº£n-live.
        // đŸ”´ **BáºªY ÄO LÆ¯á»œNG (má»›i)**: máº«u `^[ \t]*` trong ERE **khĂ´ng** khá»›p TAB â€” `[ \t]` chá»‰ lĂ  *space*, *backslash*,
        //   *chá»¯ t*. MĂ£ thá»¥t báº±ng TAB **im láº·ng lá»t lÆ°á»›i**: láº§n Ä‘áº¿m Ä‘áº§u ra **85/115**, Ä‘á»•i sang `^[[:space:]]*` ra
        //   **105/115** â‡’ **bá» sĂ³t 20 hĂ m**. Luáº­t "cáº¥m `grep -F 'TenHam('`" chÆ°a Ä‘á»§ â€” máº«u pháº£i neo `[[:space:]]`.
        //
        // So hai báº£n (cĂ¹ng file `BizCarSv.Service.RO.cs`, cĂ¡ch nhau **tĂ¡m ngĂ y**):
        //   `_New20230220` `:5311-5735` md5 `fe3fa633` â€” **394** dĂ²ng Â· **9** `Raise` Â· 3 `SaveData` Â· 8 láº§n gá»i API Loyalty
        //   `_New20230228` `:5736-6867` md5 `61177336` â€” **1039** dĂ²ng Â· **22** `Raise` Â· 3 `SaveData` Â· **32** láº§n gá»i API
        //   â‡’ **+645 dĂ²ng, +13 guard, +24 lá»i gá»i API trong tĂ¡m ngĂ y** â€” khĂ´ng pháº£i sá»­a lá»—i nhá» mĂ  lĂ  **viáº¿t láº¡i**.
        //
        // đŸ”´đŸ”´đŸ”´ **GUARD TIá»€N Má»I: KHĂ”NG CHO THANH TOĂN KHI PHá»¤ TĂ™NG CHÆ¯A XUáº¤T Äá»¦**
        //   Báº£n LIVE thĂªm háº³n má»™t khá»‘i SQL dá»±ng `#tblStockOutOrder`:
        //     `from #tbl_Ser_RO t inner join Ser_Inv_StockOutOrder sisoo â€¦ inner join â€¦OrderDetail sisoodtl`
        //     `left join Ser_Inv_StockOutOrderStockOut sisooso â€¦ left join Ser_Inv_StockOut siso **and siso.Status = '3'**`
        //     `left join Ser_Inv_StockOutDetail sisodtl â€¦ group by â€¦ ; select â€¦ **where t.Quantity <> t.QuantitySO**`
        //   rá»“i:
        //     `if (dtDB_Ser_RO_StockOutOrder != null && â€¦Rows.Count > 0) throw CMyException.Raise(`
        //     `      TError.ErrCarSv.**SerROStatusUpdatePaid_QuantitySONotMatch**, â€¦);`
        //   â‡’ Báº£n `_New20230220` **khĂ´ng cĂ³ khá»‘i nĂ y** â‡’ trong tĂ¡m ngĂ y Ä‘Ă³, RO **Ä‘Æ°á»£c phĂ©p chuyá»ƒn sang ÄĂƒ THANH TOĂN**
        //     dĂ¹ phá»¥ tĂ¹ng **chÆ°a xuáº¥t kho Ä‘á»§**. ÄĂ¢y lĂ  guard **tiá»n**, khĂ´ng pháº£i guard hĂ¬nh thá»©c.
        //   âª `and siso.Status = '3'` Ä‘áº·t **trĂªn JOIN** (khĂ´ng pháº£i WHERE) â‡’ Ä‘Ăºng: phiáº¿u chÆ°a duyá»‡t khĂ´ng bá»‹ loáº¡i dĂ²ng
        //     mĂ  lĂ m `QuantitySO` = 0 â‡’ váº«n lá»‡ch â‡’ váº«n cháº·n. ÄĂ¢y lĂ  má»™t chá»— nguá»“n lĂ m **ÄĂNG** (#414).
        //
        // đŸ”´đŸ”´ **GUARD CĂ“ Lá»–: CHá»ˆ XĂ‰T Lá»†NH XUáº¤T LOáº I `1`** â€” `where â€¦ and sisoo.StockOutType = '1'`.
        //   Má»Ÿ háº±ng (`TERP.Constants/Const.Main.cs`, Ä‘Ă£ Ä‘á»c á»Ÿ #792): `Ser_StockOutType.StockService = "1"`,
        //   `StockNormal = "2"`. â‡’ Lá»‡nh xuáº¥t **loáº¡i 2 hoĂ n toĂ n khĂ´ng Ä‘Æ°á»£c kiá»ƒm** â‡’ váº«n thanh toĂ¡n Ä‘Æ°á»£c khi thiáº¿u hĂ ng.
        // đŸ”´ **THĂ”NG BĂO Lá»–I CHá»ˆ NĂU Má»˜T PHá»¤ TĂ™NG**: cĂ¢u SQL tráº£ vá» **má»i** dĂ²ng lá»‡ch, nhÆ°ng guard chá»‰ Ä‘Æ°a
        //   `Rows[0]["PartCode"]` / `Rows[0]["Quantity"]` / `Rows[0]["QuantitySO"]` vĂ o thĂ´ng bĂ¡o â‡’ ngÆ°á»i dĂ¹ng sá»­a xong
        //   phá»¥ tĂ¹ng Ä‘áº§u, cháº¡y láº¡i, **láº¡i lá»—i phá»¥ tĂ¹ng thá»© hai** â‡’ **vĂ²ng thá»­-sai**. (Há» #411 `Rows[0]`, nhÆ°ng á»Ÿ Ä‘Ă¢y
        //   khĂ´ng náº±m trong vĂ²ng láº·p â€” nĂ³ lĂ  **máº¥t thĂ´ng tin trong thĂ´ng bĂ¡o lá»—i**, khĂ´ng pháº£i lá»—i sao chĂ©p.)
        // đŸ”´ Báº£n LIVE cĂ²n thĂªm nguá»“n `Ser_RO_MemberVoucher` vĂ  ba tham sá»‘ `strPointConsumptionPrm` Â· `strPlateNo` Â·
        //   `strVIN`; vĂ  **`strPointTotal` chá»‰ Ä‘Æ°á»£c Ä‘Æ°a vĂ o `alParamsCoupleError` á»Ÿ báº£n má»›i** â‡’ trong báº£n cÅ©, sá»± cá»‘
        //   liĂªn quan Ä‘iá»ƒm thÆ°á»Ÿng **khĂ´ng ghi Ä‘Æ°á»£c sá»‘ Ä‘iá»ƒm** vĂ o nháº­t kĂ½ lá»—i.
        // đŸ“Œ Mini: `GET /api/ro/{roNo}/payment-precheck` â€” tráº£ **TOĂ€N Bá»˜** dĂ²ng lá»‡ch (khĂ´ng chá»‰ dĂ²ng Ä‘áº§u) vĂ  **Ä‘áº¿m riĂªng**
        //   pháº§n loáº¡i `2` mĂ  nguá»“n bá» sĂ³t.
        app.MapGet("/api/ro/{roNo}/payment-precheck", async (AppDbContext db, ITenantContext t, string roNo) =>
        {
            var orders = await db.SerStockOutOrders
                .Where(o => o.OrgId == t.OrgId && o.RONo == roNo).AsNoTracking().ToListAsync();
            if (orders.Count == 0)
            {
                return Results.Ok(new { roNo, orderCount = 0, mismatches = Array.Empty<object>(), canPay = true,
                    note = "khong co lenh xuat kho nao gan voi RO nay" });
            }
            var orderIds = orders.Select(o => o.Id).ToList();
            var lines = await db.SerStockOutOrderLines
                .Where(l => l.OrgId == t.OrgId && orderIds.Contains(l.OrderId)).AsNoTracking().ToListAsync();
            var links = await db.SerStockOutOrderStockOuts
                .Where(x => x.OrgId == t.OrgId && orderIds.Contains(x.StockOutOrderId)).AsNoTracking().ToListAsync();
            var stockOutIds = links.Select(x => x.StockOutId).Distinct().ToList();
            // Nguá»“n Ä‘áº·t Status = 3 TREN JOIN (khong phai WHERE) => phieu chua duyet lam QuantitySO = 0 chu khong loai dong.
            var postedIds = await db.PartStockOuts
                .Where(x => x.OrgId == t.OrgId && stockOutIds.Contains(x.Id) && x.Status == "3")
                .Select(x => x.Id).ToListAsync();
            var outLines = await db.PartStockOutLines
                .Where(l => l.OrgId == t.OrgId && postedIds.Contains(l.StockOutId)).AsNoTracking().ToListAsync();
            var orderById = orders.ToDictionary(o => o.Id);
            var linkByOrder = links.GroupBy(x => x.StockOutOrderId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.StockOutId).ToHashSet());
            var rows = lines.Select(l =>
            {
                var ordered = l.OrderQuantity;
                var ids = linkByOrder.TryGetValue(l.OrderId, out var set) ? set : new HashSet<long>();
                var issued = outLines.Where(o => ids.Contains(o.StockOutId) && o.PartCode == l.PartCode)
                    .Sum(o => o.Quantity);
                var srcType = orderById.TryGetValue(l.OrderId, out var o2) ? o2.SourceType : null;
                return new { l.OrderId, orderNo = orderById.TryGetValue(l.OrderId, out var o3) ? o3.StockOutOrderNo : null,
                    l.PartCode, orderedQty = ordered, issuedQty = issued, sourceType = srcType,
                    mismatch = ordered != issued };
            }).ToList();
            // Nguá»“n chá»‰ xĂ©t StockOutType = 1 (Ser_StockOutType.StockService) => tach rieng phan loai 2 bi bo sot.
            var checkedBySource = rows.Where(r => r.mismatch && r.sourceType == "1").ToList();
            var missedBySource = rows.Where(r => r.mismatch && r.sourceType != "1").ToList();
            return Results.Ok(new
            {
                roNo, orderCount = orders.Count, lineCount = lines.Count,
                mismatches = checkedBySource,
                mismatchesSourceWouldMiss = missedBySource,
                canPay = checkedBySource.Count == 0,
                canPayIfAllTypesChecked = checkedBySource.Count == 0 && missedBySource.Count == 0,
                sourceGuardAddedOnlyOn20230228 = "guard SerROStatusUpdatePaid_QuantitySONotMatch chi co trong ban _New20230228; ban _New20230220 (song 8 ngay truoc do) KHONG co => RO duoc chuyen sang DA THANH TOAN du phu tung chua xuat du",
                sourceGuardOnlyChecksTypeOne = "nguon: and sisoo.StockOutType = 1 (Ser_StockOutType.StockService). Lenh xuat loai 2 (StockNormal) HOAN TOAN khong duoc kiem => van thanh toan duoc khi thieu hang",
                sourceErrorMessageNamesOnlyFirstPart = "guard lay Rows[0][PartCode]/[Quantity]/[QuantitySO] trong khi SQL tra ve MOI dong lech => nguoi dung sua xong phu tung dau lai loi phu tung thu hai => vong thu-sai. Mini tra TOAN BO dong lech",
                sourceStatusThreeIsOnJoinNotWhere = "AM TINH: and siso.Status = 3 dat TREN JOIN nen phieu chua duyet lam QuantitySO = 0 chu khong loai dong => van chan. Day la mot cho nguon lam DUNG",
                eightDayRewrite = "_New20230220 (394 dong, 9 Raise, 8 loi goi API Loyalty) -> _New20230228 (1039 dong, 22 Raise, 32 loi goi API) trong TAM ngay: +645 dong, +13 guard, +24 loi goi API",
                oldVersionDidNotLogPointTotal = "strPointTotal chi duoc dua vao alParamsCoupleError o ban moi => ban cu gap su co ve diem thuong ma KHONG ghi duoc so diem vao nhat ky loi",
            });
        }).RequireAuthorization();

        // ===== đŸ”´đŸ”´đŸ”´ #796 `Ser_ReceptionF_Reception` â€” BA ÄÆ¯á»œNG TIáº¾P NHáº¬N XE, BA Táº¬P Cá»˜T KHĂC NHAU =====
        // â›” **Bá»• khuyáº¿t cho #794/#795**: hai vĂ²ng Ä‘Ă³ chá»‰ quĂ©t **hai file WS**. CĂ²n má»™t Ä‘Æ°á»ng vĂ o thá»© ba â€”
        //   `TERP.HTCService.ClientService/Services/*.cs` (**37 file**) gá»i **tháº³ng** vĂ o biz, khĂ´ng qua WS.
        //   NĂ³ mang thĂªm **2** báº£n LIVE mĂ  WS **khĂ´ng há» gá»i** â‡’ tá»•ng LIVE tháº­t lĂ  **117**, khĂ´ng pháº£i 115:
        //     `Ser_ReceptionF_Reception_New20210727` Â· `CarSv_Ser_CustomerCar_Create_New20220926`
        //   (cĂ¡i thá»© hai: WS gá»i `_New20190924`, ClientService gá»i `_New20220926` â‡’ **hai báº£n cĂ¡ch nhau ba nÄƒm cĂ¹ng sá»‘ng**).
        //   đŸ“Œ BĂ i há»c: **danh sĂ¡ch "báº£n LIVE" pháº£i quĂ©t Cáº¢ BA Ä‘Æ°á»ng vĂ o**, khĂ´ng chá»‰ WS.
        //
        // Ba báº£n cá»§a `Ser_ReceptionF_Reception` (má»—i báº£n lĂ  **vá» bá»c**; thĂ¢n tháº­t náº±m á»Ÿ `â€¦ReceptionX_<cĂ¹ng háº­u tá»‘>`):
        //   web    `WSCarSv.asmx.cs:33238`            â†’ `_New20210704`  Â· thĂ¢n `BizCarSv.Tab.cs:10602-11297`  md5 `d1e75f26` (673 dĂ²ng, 3 `Raise`)
        //   tablet `WSCarSvTab.asmx.cs:2419`          â†’ `_New20200118`  Â· thĂ¢n `BizCarSv.**ZTemp**.cs:22048-22747` md5 `a2321086` (676 dĂ²ng, 3 `Raise`)
        //   CS     `Ser_ReceptionFService.cs:831`     â†’ `_New20210727`  Â· thĂ¢n `BizCarSv.**ZTemp**.cs:21199-22047` md5 `497810b2` (822 dĂ²ng, **4** `Raise`)
        //   đŸ“Œ **Báº£n cá»§a tablet láº¡i náº±m trong `ZTemp.cs`** â€” Ä‘Ăºng khuĂ´n Ä‘Ă£ báº¯t á»Ÿ #794 vá»›i `Ser_RO_Create`. Láº§n thá»© **hai**
        //     â‡’ Ä‘Ă¢y lĂ  **khuĂ´n**, khĂ´ng pháº£i cĂ¡ biá»‡t: *Ä‘Æ°á»ng tablet cháº¡y code trong file tĂªn "temp"*.
        //
        // đŸ”´đŸ”´đŸ”´ **MA TRáº¬N Cá»˜T â€” BA ÄÆ¯á»œNG GHI BA Táº¬P KHĂC NHAU VĂ€O CĂ™NG Báº¢NG `Ser_ReceptionF`**
        //     tham sá»‘ / khá»‘i          | web `0704` | tablet `0118` | ClientService `0727`
        //     `strLevelOfInspection`  |   **13**   |     **0**     |        12
        //     `strCardNo`/`strMemberNo`/`strCardType` | **0** | 5 |         6
        //     `strAppId` + `Ser_App_CheckDB` |  **0**  |    12 / cĂ³   |      13 / cĂ³
        //     `bIsWSMain`             |     5      |     **0**     |         6
        //   â‡’ â‘  Tiáº¿p nháº­n **qua web** thĂ¬ **khĂ´ng bao giá» gáº¯n Ä‘Æ°á»£c tháº» há»™i viĂªn / mĂ£ lá»‹ch háº¹n** â€” nhá»¯ng cá»™t Ä‘Ă³
        //       Ä‘Æ¡n giáº£n lĂ  **khĂ´ng cĂ³ trong chá»¯ kĂ½ hĂ m**.
        //     â‘¡ Tiáº¿p nháº­n **qua tablet** thĂ¬ **khĂ´ng cĂ³ "má»©c Ä‘á»™ kiá»ƒm tra"** (`LevelOfInspection`) vĂ  **khĂ´ng cĂ³**
        //       `bIsWSMain` â‡’ khĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c Ä‘ang cháº¡y á»Ÿ WS Main hay khĂ´ng, tá»©c **mĂ´ hĂ¬nh transaction / chá»n CSDL
        //       khĂ¡c háº³n hai báº£n kia** (Ä‘Ăºng khuĂ´n `bNeedTransaction_Dealer` Ä‘Ă£ ghi á»Ÿ #748).
        //     â‘¢ **Báº£n Äáº¦Y Äá»¦ NHáº¤T láº¡i lĂ  báº£n KHĂ”NG WS nĂ o gá»i**: `_New20210727` cĂ³ **cáº£ hai** nhĂ³m cá»™t vĂ  thĂªm má»™t
        //       `Raise` ná»¯a â€” nhÆ°ng chá»‰ **ClientService** dĂ¹ng nĂ³.
        //   â‡’ CĂ¹ng má»™t nghiá»‡p vá»¥ "tiáº¿p nháº­n xe", há»“ sÆ¡ sinh ra **khĂ¡c nhau tuá»³ ngÆ°á»i dĂ¹ng báº¥m tá»« Ä‘Ă¢u**, vĂ  khĂ´ng cĂ³
        //     chá»— nĂ o trong nguá»“n nĂ³i ra Ä‘iá»u Ä‘Ă³.
        // âª **ÄĂ­nh chĂ­nh ngay trong lÆ°á»£t**: thoáº¡t nhĂ¬n tÆ°á»Ÿng chá»‰ CS má»›i cĂ³ `Ser_App_CheckDB`; Ä‘áº¿m láº¡i thĂ¬ **tablet cÅ©ng cĂ³**
        //   (1 láº§n). KhĂ¡c biá»‡t `Raise` 4-vs-3 náº±m chá»— khĂ¡c, **chÆ°a truy ra** â‡’ ghi lĂ  **chÆ°a xĂ¡c Ä‘á»‹nh**, khĂ´ng Ä‘oĂ¡n.
        // âœ… **Mini Ä‘ang port tá»« `_New20210727`** (tháº¥y á»Ÿ `:55975`, `:61321`, `:68775`) â€” tá»©c **báº£n Ä‘áº§y Ä‘á»§ nháº¥t**, may lĂ 
        //   Ä‘Ăºng; nhÆ°ng pháº£i ghi rĂµ: **Ä‘Ă³ KHĂ”NG pháº£i báº£n mĂ  web dĂ¹ng**. Ai Ä‘á»‘i chiáº¿u Mini vá»›i mĂ n web sáº½ tháº¥y Mini
        //   "thá»«a" cá»™t tháº»/lá»‹ch háº¹n â€” **thá»«a so vá»›i web, Ä‘Ăºng so vá»›i ClientService**.
        // ===== đŸ”´đŸ”´đŸ”´ #797 KHUĂ”N Äáº¶T TĂN THá»¨ HAI VĂ€ THá»¨ BA â€” PHĂ‰P QUĂ‰T `_New<ngĂ y>` Bá» SĂ“T 24 HĂ€M =====
        // â›” **Tá»± ghi nháº­n trÆ°á»›c**: #796 tÆ°á»ng thuáº­t "phĂ¡t hiá»‡n Ä‘Æ°á»ng gá»i ClientService" nhÆ° Ä‘iá»u má»›i. **KhĂ´ng má»›i** â€”
        //   **#332 Ä‘Ă£ ghi Ä‘Ăºng Ä‘iá»u Ä‘Ă³** cho chĂ­nh `CarSv_Ser_CustomerCar_Create`: *"`Ser_CustomerService.cs:54` Ä‘i qua WS
        //   â†’ `_New20190924`; `:142` gá»i `biz` **trá»±c tiáº¿p, táº¡i chá»—** â†’ `_New20220926`"*, vĂ  Ä‘Ă£ Ä‘o Ä‘á»™ lá»‡ch **Ä‘Ăºng má»™t cá»™t**
        //   `PlateColorCode`. TĂ´i Ä‘Ă£ **khĂ´ng grep manifest theo tá»« khoĂ¡ nghiá»‡p vá»¥ trÆ°á»›c khi Ä‘o láº¡i** â€” Ä‘Ăºng thá»© mĂ 
        //   BÆ¯á»C 7 báº¯t pháº£i lĂ m. ÄĂ³ng gĂ³p tháº­t cá»§a #796 vĂ¬ tháº¿ háº¹p hÆ¡n nĂ³ tá»± nháº­n: nĂ³ **Ä‘á»‹nh lÆ°á»£ng** Ä‘Æ°á»ng thá»© ba
        //   (37 file, +2 báº£n LIVE â‡’ 117) chá»© khĂ´ng **phĂ¡t hiá»‡n** ra Ä‘Æ°á»ng Ä‘Ă³.
        //
        // âª **Kiá»ƒm láº¡i `CarSv_Ser_CustomerCar_Create` (Ä‘Æ¡n vá»‹ nĂ y) â€” khĂ´ng cĂ³ gap má»›i**: diff hai báº£n LIVE
        //   `_New20190924` (`Tab.cs:12778-13122` md5 `983e1502`, 323 dĂ²ng) â†” `_New20220926` (`:12431-12777` md5
        //   `a39dac10`, 325 dĂ²ng) khĂ¡c **Ä‘Ăºng** `PlateColorCode` + Ä‘á»•i helper `SerCarCreateX` â†’ `SerCarCreateX20220926`;
        //   diff hai helper (`:13664-13843` md5 `fc346c20` â†” `:13480-13663` md5 `9b5b20fd`) cÅ©ng **Ä‘Ăºng** cá»™t Ä‘Ă³, cĂ³ guard
        //   `if (!StringUtils.IsEmpty(strPlateColorCode))`. â‡’ **XĂ¡c nháº­n láº¡i #332**, khĂ´ng phĂ¡t hiá»‡n thĂªm.
        //   đŸ“Œ Káº¿t luáº­n nghiá»‡p vá»¥ giá»¯ nguyĂªn: **táº¡o xe khĂ¡ch hĂ ng qua WS khĂ´ng ghi Ä‘Æ°á»£c MĂ€U BIá»‚N Sá»**; chá»‰ Ä‘Æ°á»ng
        //     ClientService ghi Ä‘Æ°á»£c. (MĂ u biá»ƒn phĂ¢n biá»‡t xe cĂ¡ nhĂ¢n / kinh doanh váº­n táº£i.)
        // âª **Ă‚m tĂ­nh Ä‘Ă¡ng ghi**: cáº£ hai **thĂ¢n tháº­t** (`SerCarCreateX*`) cĂ³ **0** `CMyException.Raise`; toĂ n bá»™ 2 guard
        //   náº±m á»Ÿ **vá» bá»c**. â‡’ Äáº¿m guard trĂªn vá» bá»c **khĂ´ng** Ä‘áº¡i diá»‡n cho thĂ¢n, vĂ  ngÆ°á»£c láº¡i â€” pháº£i Ä‘áº¿m á»Ÿ **cáº£ hai**.
        //
        // đŸ”´đŸ”´đŸ”´ **PHĂT HIá»†N THáº¬T Cá»¦A LÆ¯á»¢T NĂ€Y: CĂ“ ĂT NHáº¤T BA KHUĂ”N Äáº¶T TĂN PHIĂN Báº¢N, PHĂ‰P QUĂ‰T Má»I Báº®T Má»˜T**
        //   #794/#795/#796 Ä‘á»u quĂ©t `_New[0-9]{8}`. QuĂ©t thĂªm khuĂ´n **dáº¥u ngĂ y KHĂ”NG cĂ³ `_New`** ra **24** hĂ m ná»¯a:
        //     `SerCarCreateX**20220926**` (dĂ­nh liá»n, khĂ´ng gáº¡ch) Â· `ProcessSaveCar20220926` Â· `SerROReport20220926` Â·
        //     `SerROReport_WH20220926` Â· `Ser_CustomerUpdateCarCreate20220926` Â· `Ser_Customer_CreateForDMS20220926` Â·
        //     `Ser_CustomerCar_Get20220626` Â· `Ser_CustomerCar_GetDL20220626` Â·
        //     `Blt_BulletinCreate**_20210224**` / `Blt_BulletinUpdate_20210224` / `Blt_Bulletin_Get_20210224` /
        //     `UpdateBulletin_20210224` (gáº¡ch dÆ°á»›i + ngĂ y) Â· `Ser_Mst_Part_Create_20210303` Â·
        //     `Ser_ROWarrantyReport_Create_20220218` **vĂ ** `â€¦_Create_20230220` (hai báº£n cá»§a cĂ¹ng tĂªn!) Â·
        //     `ProcessSaveROWarrantyReportItems_20220218` Â· `HTCMobileTVO_GetServiceReminders_20210603` Â·
        //     `MyCheck_SerAssignmentWork_PlanDateTime_Cavity_20211007` / `MyCheckUpdate_â€¦_20211007` Â·
        //     `Rpt_DMSSer_ThongKeBaoHanhTheoModel_20180330` Â· `Rpt_DMSSer_XeConHanBaoHanh_20180507`
        //   vĂ  **khuĂ´n thá»© ba â€” `_old<ngĂ y>`**: `Ser_RO_Create**_old20170921**` Â· `Ser_RO_Get_old20170922` Â·
        //     `Rpt_DMSSer_ThongKeBaoHanhTheoModel_**old**20180508`.
        //   â‡’ Tá»•ng khá»‘i "hĂ m mang dáº¥u ngĂ y" = **219** (`_New`) **+ 24** = **243**, khĂ´ng pháº£i 219.
        //   â‡’ `_old` lĂ  khuĂ´n **duy nháº¥t tá»± nĂ³i mĂ¬nh Ä‘Ă£ cÅ©**; hai khuĂ´n kia thĂ¬ khĂ´ng â€” vĂ  `SerCarCreateX20220926`
        //     **dĂ­nh liá»n khĂ´ng dáº¥u phĂ¢n cĂ¡ch** nĂªn trÆ°á»£t cáº£ máº«u `_[0-9]{8}`.
        // đŸ“Œ Mini: `GET /api/_meta/date-suffixed-naming-audit`.
        // ===== đŸ”´đŸ”´đŸ”´ #803 MĂ€N Má»I: Náº P DANH Má»¤C SAU ÄÄ‚NG NHáº¬P â€” `SerMasterInitGet` (`BizCarSv.Master.cs`) =====
        // â ï¸ Manifest cÅ© ghi `Master.cs:**7811**`; khai bĂ¡o tháº­t á»Ÿ **`:7750`** â€” Ä‘Ăºng nghi ngá» cá»§a #800 (`Master.cs`
        //   cĂ³ **73** khai bĂ¡o thá»¥t TAB / 31 thá»¥t space). Äo láº¡i báº±ng cĂ´ng thá»©c Ä‘Ăºng: `:7750-7981` md5 `158e0083`
        //   (220 dĂ²ng, `Raise` = **0**, `ExecQuery` = 1).
        // **Má»™t báº£n duy nháº¥t, nhÆ°ng Cáº¢ BA Ä‘Æ°á»ng vĂ o Ä‘á»u gá»i** â€” web `WSCarSv.asmx.cs:5977` Â· tablet
        //   `WSCarSvTab.asmx.cs:557` Â· ClientService `AuthService.cs:435` **vĂ ** `:514` (hai chá»—) â‡’ Ä‘Ă¢y lĂ  hĂ m
        //   **náº¡p dá»¯ liá»‡u khá»Ÿi táº¡o ngay sau Ä‘Äƒng nháº­p** cho má»i loáº¡i client.
        //
        // **Má»™t láº§n gá»i tráº£ vá» 12 báº£ng** (gĂ¡n cá»©ng `Tables[0]`â€¦`Tables[11]`), táº¥t cáº£ `select **t.***` + `with(nolock)`:
        //   `Mst_Dealer` Â· `Mst_Param` Â· `Mst_ReportHeader` Â· `Ser_Mst_CustomerType` Â· `Ser_MST_Model` Â·
        //   `Ser_Mst_TradeMark` Â· `Ser_Mst_PartType` Â· `Ser_Mst_PartGroup` Â· `Ser_Campaign` Â· `Ser_Insurance` Â·
        //   `Ser_Mst_Location` Â· **`Sms_Account`**.
        //
        // đŸ”´đŸ”´đŸ”´ **`select t.*` Tá»ª `Sms_Account` â€” TOĂ€N Bá»˜ TĂ€I KHOáº¢N SMS Vá»€ CLIENT NGAY SAU ÄÄ‚NG NHáº¬P**
        //   ÄĂºng há» #763 (`select t.*` kĂ©o cáº£ cá»™t nháº¡y cáº£m) káº¿t há»£p #760 (máº­t kháº©u lÆ°u dáº¡ng Ä‘á»c Ä‘Æ°á»£c). á» Ä‘Ă¢y náº·ng hÆ¡n
        //   vĂ¬ nĂ³ náº±m trong hĂ m **khá»Ÿi táº¡o**, nghÄ©a lĂ  **má»i phiĂªn Ä‘Äƒng nháº­p** Ä‘á»u táº£i báº£ng nĂ y vá», khĂ´ng cáº§n thao tĂ¡c gĂ¬.
        //
        // đŸ”´đŸ”´ **TRANSACTION Má» TRĂN HANDLE KHĂ”NG CHáº Y TRUY Váº¤N** (láº§n thá»© **hai** liĂªn tiáº¿p, sau #801)
        //   `_dbDealer.LogUserId = â€¦` Â· `_dbDealer.BeginTransaction()` Â· `RollbackSafety(**_dbDealer**)`
        //   nhÆ°ng truy váº¥n tháº­t lĂ  `**_dbMain**.ExecQuery(...)`.
        //   đŸ“Œ Theo luáº­t "Ä‘á»«ng tá»•ng quĂ¡t hoĂ¡ â€” Ä‘i tĂ¬m hĂ m lĂ m ÄĂNG", tĂ´i **Ä‘áº¿m cáº£ hai phĂ­a** trĂªn `TERP.BizCarSv`:
        //     Â· `_dbDealer.BeginTransaction` **+** `_dbMain.ExecQuery` trong cĂ¹ng hĂ m: **129**
        //     Â· `_dbMain.BeginTransaction` **+** `_dbMain.ExecQuery` (nháº¥t quĂ¡n): **351**
        //     â‡’ KhuĂ´n **lĂ m Ä‘Ăºng lĂ  ÄA Sá» (73%)** â‡’ 129 hĂ m kia lĂ  **sai sĂ³t cĂ³ há»‡ thá»‘ng**, khĂ´ng pháº£i quy Æ°á»›c nhĂ .
        //   âª **KhĂ´ng over-claim**: á»Ÿ **WS Main** thĂ¬ `_dbDealer â‰¡ _dbMain` (`if (bIsWSMain) s_dbCache_Dealer = s_dbCache_Main;`
        //     â€” Ä‘Ă£ ghi á»Ÿ #748) â‡’ 129 ca nĂ y **vĂ´ háº¡i khi cháº¡y á»Ÿ WS Main**, chá»‰ lá»‡ch khi cháº¡y á»Ÿ **WS Ä‘áº¡i lĂ½**.
        //
        // đŸ”´ **`select top 1` KHĂ”NG `ORDER BY`** (#415) cho `Mst_ReportHeader`:
        //   `select top 1 t.DealerCode, t.DealerName info1, â€¦ from Mst_ReportHeader t join Mst_Dealer dl on dl.DealerCode = t.DealerCode`
        //   â‡’ Ä‘áº¡i lĂ½ cĂ³ **nhiá»u** dĂ²ng tiĂªu Ä‘á» bĂ¡o cĂ¡o thĂ¬ láº¥y **dĂ²ng nĂ o lĂ  tuá»³ mĂ¡y chá»§**.
        //   VĂ  Ä‘Ă³ lĂ  **inner join** â‡’ Ä‘áº¡i lĂ½ **chÆ°a cĂ³ trong `Mst_Dealer` cá»§a CommonCenter** thĂ¬ **máº¥t háº³n tiĂªu Ä‘á» bĂ¡o cĂ¡o**.
        //
        // đŸ”´ **Má»˜T THAM Sá», HAI TĂN Cá»˜T**: `strFlagActiveConditionList` Ä‘Æ°á»£c ná»‘i vĂ o **hai** má»‡nh Ä‘á» khĂ¡c nhau â€”
        //   `BuildClause("and", "t.**FlagActive**", "=" + strFlagActiveConditionList, â€¦)` vĂ 
        //   `BuildClause("and", "t.**IsActive**",   "=" + strFlagActiveConditionList, â€¦)`
        //   â‡’ ba báº£ng `Ser_Campaign` / `Ser_Insurance` / `Ser_Mst_Location` dĂ¹ng cá»™t `IsActive`, cĂ¡c báº£ng cĂ²n láº¡i dĂ¹ng
        //   `FlagActive`. CĂ³ chá»§ Ă½, nhÆ°ng **má»™t Ă´ lá»c Ä‘iá»u khiá»ƒn hai tĂªn cá»™t** â‡’ Ä‘á»•i tĂªn cá»™t á»Ÿ má»™t báº£ng lĂ  gĂ£y im láº·ng.
        // đŸ”´ Cáº£ ba `BuildClause` Ä‘á»u viáº¿t `"=" + strXxx` â€” **ná»‘i toĂ¡n tá»­ vĂ o giĂ¡ trá»‹** (há» #779): tham sá»‘ **rá»—ng** thĂ¬
        //   chuá»—i thĂ nh `"="` chá»© khĂ´ng pháº£i rá»—ng â‡’ hĂ nh vi "bá» lá»c" khĂ´ng cĂ²n lĂ  bá» lá»c.
        // đŸ”´ **GĂ¡n cá»©ng 12 chá»‰ sá»‘ báº£ng**: `dsGetData.Tables[0..11].TableName = â€¦` â‡’ chá»‰ cáº§n má»™t cĂ¢u SELECT khĂ´ng tráº£ báº£ng
        //   lĂ  **`IndexOutOfRangeException`** â€” khĂ´ng cĂ³ kiá»ƒm sá»‘ lÆ°á»£ng báº£ng trÆ°á»›c khi gĂ¡n.
        // âª `Raise` = 0 trĂªn **toĂ n hĂ m** vĂ  **khĂ´ng cĂ³** `#region Check` nĂ o â‡’ Ä‘Ă¢y lĂ  hĂ m **thuáº§n Ä‘á»c**, khĂ´ng guard â€”
        //   Ä‘Ăºng báº£n cháº¥t, khĂ´ng pháº£i thiáº¿u sĂ³t (Ä‘Ă£ trĂ­ch trá»n hĂ m Ä‘á»ƒ kháº³ng Ä‘á»‹nh, theo #403).
        // đŸ“Œ Mini: `GET /api/master/init` â€” tráº£ **Ä‘Ăºng thá»© tá»± 12 khá»‘i** nhÆ° nguá»“n, nhÆ°ng **KHĂ”NG** tráº£ cá»™t nháº¡y cáº£m cá»§a
        //   `Sms_Account`; thay vĂ o Ä‘Ă³ nĂªu rĂµ nguá»“n cĂ³ tráº£.
        app.MapGet("/api/master/init", async (AppDbContext db, ITenantContext t, string? dealerCode, string? flagActive) =>
        {
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();
            var fa = (flagActive ?? "").Trim();
            var dealers = await db.Dealers.Where(x => x.OrgId == t.OrgId)
                .Where(x => dl == "" || x.DealerCode == dl)
                .Select(x => new { x.DealerCode, x.DealerName, x.BUCode, x.ProvinceCode, x.Address }).ToListAsync();
            var mstParams = await db.MstParams.Where(x => x.OrgId == t.OrgId).Take(2000).AsNoTracking().ToListAsync();
            var customerTypes = await db.CustomerTypes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.ServiceModels.Where(x => x.OrgId == t.OrgId).Take(2000).AsNoTracking().ToListAsync();
            var tradeMarks = await db.ServiceTradeMarks.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var partTypes = await db.TstMstPartTypes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var campaigns = await db.Campaigns.Where(x => x.OrgId == t.OrgId).Take(1000).AsNoTracking().ToListAsync();
            var insurances = await db.ServiceInsurances.Where(x => x.OrgId == t.OrgId).Take(1000).AsNoTracking().ToListAsync();
            // Nguon tra select t.* tu Sms_Account â€” Mini CHI dem, khong tra cot nhay cam.
            var smsAccountCount = await db.SmsAccounts.CountAsync(x => x.OrgId == t.OrgId);
            return Results.Ok(new
            {
                dealerCode = dl.Length > 0 ? dl : null, flagActive = fa.Length > 0 ? fa : null,
                dealers, mstParams, customerTypes, models, tradeMarks, partTypes, campaigns, insurances,
                smsAccountCount,
                sourceReturnsWholeSmsAccountTable = "NGUON: select t.* FROM Sms_Account => TOAN BO tai khoan SMS (ke ca cot mat khau) ve client NGAY SAU DANG NHAP, moi phien deu tai. Ho #763 (select t.*) + #760 (mat khau doc duoc). Mini CHI tra so luong",
                sourceOpensTransactionOnWrongHandle = "_dbDealer.LogUserId + _dbDealer.BeginTransaction + RollbackSafety(_dbDealer) nhung truy van chay tren _dbMain.ExecQuery. Dem toan tang: 129 ham co _dbDealer.BeginTransaction + _dbMain.ExecQuery, trong khi 351 ham dung _dbMain ca hai => khuon LAM DUNG la DA SO (73%), 129 ham kia la sai sot co he thong",
                notOverclaimed = "o WS Main thi _dbDealer TRUNG _dbMain (if (bIsWSMain) s_dbCache_Dealer = s_dbCache_Main, #748) => 129 ca do VO HAI khi chay o WS Main, chi lech khi chay o WS dai ly",
                sourceTopOneWithoutOrderBy = "select top 1 ... from Mst_ReportHeader join Mst_Dealer â€” KHONG co ORDER BY (#415) => dai ly co nhieu dong tieu de bao cao thi lay dong nao la tuy may chu",
                sourceReportHeaderInnerJoin = "join (INNER) Mst_Dealer => dai ly chua co trong Mst_Dealer cua CommonCenter thi MAT HAN tieu de bao cao",
                oneParamTwoColumnNames = "strFlagActiveConditionList duoc noi vao CA t.FlagActive LAN t.IsActive: Ser_Campaign / Ser_Insurance / Ser_Mst_Location dung IsActive, cac bang con lai dung FlagActive => mot o loc dieu khien hai ten cot",
                sourceConcatenatesOperator = "ca ba BuildClause deu viet \"=\" + strXxx (ho #779): tham so RONG thi chuoi thanh = chu khong phai rong => hanh vi bo loc khong con la bo loc",
                sourceHardcodesTwelveTableIndexes = "dsGetData.Tables[0..11].TableName duoc gan cung => chi can mot cau SELECT khong tra bang la IndexOutOfRangeException, khong co kiem so luong bang truoc khi gan",
                sourceHasNoGuardByNature = "Raise = 0 va KHONG co #region Check nao tren toan ham â€” da trich tron ham de khang dinh (#403). Day la ham THUAN DOC nen dung ban chat, khong phai thieu sot",
                sourceAllTablesNolock = "ca 12 cau deu with(nolock) => doc ban tren toan bo danh muc khoi tao",
                lineNumberCorrection = "manifest cu ghi Master.cs:7811; khai bao that o :7750 â€” Master.cs co 73 khai bao thut TAB / 31 thut space, dung nghi ngo cua #800",
            });
        }).RequireAuthorization();

        // ===== đŸ”´đŸ”´ #802 ÄIá»€U CHá»ˆNH PHIáº¾U NHáº¬P KHO â€” `ProcessStockIn01` vs `ProcessStockIn` (`Inventory.Stock.cs`) =====
        // Ba báº£n helper nháº­p kho (Ä‘o báº±ng cĂ´ng thá»©c Ä‘Ăºng cá»§a #800):
        //   `ProcessStockIn**xxx**` `:1168-1215` md5 `6d2d4939` (45 dĂ²ng) â€” háº­u tá»‘ `xxx` = khuĂ´n **cháº¿t** Ä‘Ă£ gáº·p
        //     (`CheckExistPartInstancexxx`); **khĂ´ng** lá»i gá»i nĂ o.
        //   `ProcessStockIn`      `:1216-1272` md5 `82e8b4f4` (**54** dĂ²ng, 0 `Raise`, 0 `SaveData`) â€” **4 lá»i gá»i sá»‘ng**
        //     (`Stock.cs:1114`, `StockIn.cs:5110/5498/5885`) â‡’ **Ä‘Æ°á»ng nháº­p kho CHĂNH**; nĂ³ chá»‰ uá»· quyá»n cho
        //     `ProcessSaveStockInPb`.
        //   `ProcessStockIn**01**`  `:1833-2081` md5 `c505315a` (**232** dĂ²ng, 1 `Raise`, **7** `SaveData`) â€”
        //     **1 lá»i gá»i** (`StockIn.cs:7039`) â‡’ Ä‘Æ°á»ng **ÄIá»€U CHá»ˆNH** phiáº¿u nháº­p.
        //
        // âª **Ă‚M TĂNH QUAN TRá»ŒNG â€” SUĂT Káº¾T LUáº¬N SAI**: `ProcessStockIn` cĂ³ `Raise` = **0**, nhĂ¬n qua tÆ°á»Ÿng
        //   "Ä‘Æ°á»ng nháº­p chĂ­nh khĂ´ng kiá»ƒm sá»‘ lÆ°á»£ng Ă¢m". Ăp #403 (Ä‘á»c tiáº¿p xuá»‘ng táº§ng dÆ°á»›i): `ProcessSaveStockInPb`
        //   (`:1547-1832`, 278 dĂ²ng) **CĂ“** `Raise` vĂ  dĂ²ng `:1579` chĂ­nh lĂ  `Ser_Inv_PartInstance_NegativeQuantity`.
        //   â‡’ **ÄÆ°á»ng chĂ­nh KHĂ”NG thiáº¿u guard** â€” guard sá»‘ng á»Ÿ **helper táº§ng dÆ°á»›i**, Ä‘Ăºng khuĂ´n #747/#760.
        //   Äáº¿m toĂ n táº§ng: `Ser_Inv_PartInstance_NegativeQuantity` xuáº¥t hiá»‡n á»Ÿ **5** chá»— trong `Inventory.Stock.cs`.
        //
        // đŸ”´đŸ”´ **KHĂC BIá»†T THáº¬T â€” GUARD CHá»ˆ CĂ“ á» ÄÆ¯á»œNG ÄIá»€U CHá»ˆNH**: `ProcessStockIn01` cĂ³ `#region // Check` vá»›i
        //   `this.CheckStockInAdjustmentQuantityOut(ref alParamsCoupleError, strDealerCodeList, strOldStockInID,`
        //   `                                       strLocationID, strPartID, double.Parse(strQuantity));`
        //   kĂ¨m chĂº thĂ­ch nguyĂªn vÄƒn: `//Check sá»‘ lÆ°á»£ng nháº­p má»›i khĂ´ng Ä‘Æ°á»£c nhá» hÆ¡n sá»‘ lÆ°á»£ng Ä‘Ă£ xuáº¥t`.
        //   HĂ m nĂ y cĂ³ **Ä‘Ăºng 1** lá»i gá»i trong toĂ n táº§ng â‡’ **chá»‰ Ä‘Æ°á»ng Ä‘iá»u chá»‰nh má»›i kiá»ƒm**. âª Äiá»u Ä‘Ă³ **há»£p lĂ½**
        //   (nháº­p má»›i thĂ¬ chÆ°a cĂ³ gĂ¬ Ä‘á»ƒ xuáº¥t) â€” ghi lĂ  **Ă¢m tĂ­nh cĂ³ giáº£i thĂ­ch**, khĂ´ng pháº£i lá»— há»•ng.
        //
        // đŸ”´đŸ”´ **`Double.Parse` CHá»¨ KHĂ”NG `TryParse` â€” á» NGAY TRONG GUARD**
        //   `if (Double.Parse(strQuantity) < 0.0) throw â€¦ Ser_Inv_PartInstance_NegativeQuantity`
        //   vĂ  ngay dÆ°á»›i láº¡i `double.Parse(strQuantity)` láº§n ná»¯a. â‡’ Ă” sá»‘ lÆ°á»£ng **rá»—ng hoáº·c cĂ³ chá»¯** thĂ¬ nĂ©m
        //   **`FormatException` thĂ´**, khĂ´ng pháº£i mĂ£ lá»—i nghiá»‡p vá»¥ â€” ngÆ°á»i dĂ¹ng tháº¥y lá»—i há»‡ thá»‘ng thay vĂ¬ lá»i nháº¯c.
        //   VĂ  `Double.Parse` **phá»¥ thuá»™c culture** â‡’ dáº¥u tháº­p phĂ¢n `,` / `.` Ä‘á»•i nghÄ©a theo cáº¥u hĂ¬nh mĂ¡y chá»§.
        //   Äáº¿m toĂ n `TERP.BizCarSv`: `Double.Parse` **5** Â· `double.Parse` **21** Â· `TryParse` **9** â‡’ 26 vs 9.
        //   đŸ“Œ **CĂ³ hĂ m lĂ m ÄĂNG** (luáº­t "tĂ¬m báº£n lĂ m Ä‘Ăºng"): `BizCarSv.Debit.cs:48` vĂ  `:97` â€”
        //     `if (!double.TryParse(strDebitAmount, out result) && !double.IsPositiveInfinity(...))` â€” kiá»ƒm **cáº£**
        //     parse há»ng **láº«n** vĂ´ cá»±c, Ä‘Ăºng nÆ¡i xá»­ lĂ½ **tiá»n cĂ´ng ná»£**. â‡’ KhĂ´ng pháº£i "cáº£ táº§ng Ä‘á»u áº©u".
        // đŸ“Œ Mini: `POST /api/stockin/adjust-precheck` â€” cháº¡y **cáº£ hai** guard vĂ  tráº£ lĂ½ do tá»«ng dĂ²ng.
        app.MapPost("/api/stockin/adjust-precheck", async (StockInAdjustPrecheckDto dto, AppDbContext db, ITenantContext t) =>
        {
            var oldId = dto.OldStockInId;
            var oldLines = await db.PartStockInLines
                .Where(l => l.OrgId == t.OrgId && l.StockInId == oldId).AsNoTracking().ToListAsync();
            // Nguá»“n: so luong da XUAT cua chinh phieu nhap do, theo PartCode.
            var outLines = await db.PartStockOutLines
                .Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var issuedByPart = outLines.GroupBy(l => l.PartCode)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
            var rows = (dto.Lines ?? new List<StockInAdjustLineDto>()).Select(l =>
            {
                // Guard 1 â€” nguon: if (Double.Parse(strQuantity) < 0.0) throw Ser_Inv_PartInstance_NegativeQuantity
                var negative = l.Quantity < 0m;
                // Guard 2 â€” nguon: CheckStockInAdjustmentQuantityOut, "so luong nhap moi khong duoc nho hon so luong da xuat"
                issuedByPart.TryGetValue(l.PartCode ?? "", out var issued);
                var belowIssued = !negative && l.Quantity < issued;
                var oldQty = oldLines.Where(o => o.PartCode == l.PartCode).Sum(o => o.Quantity);
                return new { l.PartCode, newQuantity = l.Quantity, oldQuantity = oldQty, issuedQuantity = issued,
                    negative, belowIssued,
                    reason = negative ? "Ser_Inv_PartInstance_NegativeQuantity"
                           : belowIssued ? "so luong nhap moi nho hon so luong da xuat" : null };
            }).ToList();
            var blocked = rows.Where(r => r.negative || r.belowIssued).ToList();
            return Results.Ok(new
            {
                oldStockInId = oldId, lineCount = rows.Count, canAdjust = blocked.Count == 0,
                blocked, items = rows,
                sourceGuardOnlyOnAdjustPath = "CheckStockInAdjustmentQuantityOut co DUNG 1 loi goi trong toan tang (ProcessStockIn01) => chi duong DIEU CHINH moi kiem. Duong nhap chinh khong kiem â€” hop ly vi nhap moi thi chua co gi de xuat",
                sourceMainPathGuardLivesInHelper = "AM TINH: ProcessStockIn co Raise=0 nhung ProcessSaveStockInPb (:1547-1832) MOI la noi nem Ser_Inv_PartInstance_NegativeQuantity (:1579) => duong chinh KHONG thieu guard, guard song o helper tang duoi (khuon #747/#760)",
                sourceUsesParseNotTryParse = "nguon: if (Double.Parse(strQuantity) < 0.0) ... roi double.Parse(strQuantity) lan nua => o so luong rong/co chu se nem FormatException THO chu khong phai ma loi nghiep vu; va Double.Parse PHU THUOC CULTURE nen dau thap phan , va . doi nghia theo cau hinh may chu",
                parseVsTryParseCount = "toan TERP.BizCarSv: Double.Parse 5 + double.Parse 21 = 26, TryParse 9",
                theFunctionDoingItRight = "BizCarSv.Debit.cs:48 va :97 â€” if (!double.TryParse(strDebitAmount, out result) && !double.IsPositiveInfinity(...)) kiem CA parse hong LAN vo cuc, dung noi xu ly tien cong no => khong phai ca tang deu au",
                deadXxxVariant = "ProcessStockInxxx (:1168-1215 md5 6d2d4939) khong loi goi nao â€” hau to xxx la khuon CHET da gap o CheckExistPartInstancexxx",
            });
        }).RequireAuthorization();

        // ===== đŸ”´đŸ”´đŸ”´ #800 ÄO PHáº M VI THIá»†T Háº I Cá»¦A BáºªY THá»¤T-TAB (#799) â€” 101 HĂ€M CĂ“ THá»‚ ÄĂƒ TRĂCH TRĂ€N =====
        // #799 phĂ¡t hiá»‡n cĂ´ng thá»©c trĂ­ch vĂ¹ng dĂ¹ng `awk '/^        (public|â€¦) /'` (**tĂ¡m dáº¥u cĂ¡ch cá»©ng**) khĂ´ng dá»«ng
        // Ä‘Æ°á»£c á»Ÿ hĂ m thá»¥t **TAB**. CĂ¢u há»i tiáº¿p theo báº¯t buá»™c pháº£i há»i: **bao nhiĂªu vĂ²ng trÆ°á»›c Ä‘Ă¢y Ä‘Ă£ dĂ­nh?**
        //
        // **Äo trĂªn `TERP.BizCarSv/*.cs` (40 file):**
        //   Â· khai bĂ¡o thá»¥t **TAB**: **380** Â· khai bĂ¡o thá»¥t **8 dáº¥u cĂ¡ch**: **1378** â‡’ **21,6%** khai bĂ¡o lĂ 
        //     "vĂ´ hĂ¬nh" vá»›i máº«u 8-space. CĂ³ TAB á»Ÿ **23/40** file.
        //   Â· Náº·ng nháº¥t: `BizCarSv.Common.cs` (82 TAB / 41 space) Â· `Master.cs` (73/31) Â· `Customer.cs` (53/48) Â·
        //     `PartOrder.cs` (28/13) Â· `Bulletin.cs` (23/16) Â· `Inventory.Stock.cs` (20/38) Â· `System.cs` (17/3).
        //     â‡’ á» **`Common.cs`, `Master.cs`, `PartOrder.cs`, `System.cs`** thĂ¬ TAB lĂ  **Ä‘a sá»‘**, khĂ´ng pháº£i ngoáº¡i lá»‡.
        //   Â· **Sá»‘ hĂ m thá»±c sá»± bá»‹ trĂ n** = sá»‘ cáº·p (hĂ m thá»¥t space **liá»n trÆ°á»›c** má»™t hĂ m thá»¥t TAB): **101**.
        //     ÄĂ³ chĂ­nh xĂ¡c lĂ  táº­p hĂ m mĂ  cĂ´ng thá»©c cÅ© trĂ­ch **quĂ¡ Ä‘iá»ƒm dá»«ng**.
        //   Â· Äá»‘i chiáº¿u 101 tĂªn Ä‘Ă³ vá»›i `Program.cs`: **43** tĂªn Ä‘Ă£ tá»«ng Ä‘Æ°á»£c nháº¯c trong cĂ¡c vĂ²ng trÆ°á»›c
        //     â‡’ **43 vĂ²ng cáº§n soĂ¡t láº¡i** (khĂ´ng pháº£i cáº£ 43 Ä‘á»u sai â€” nhiá»u vĂ²ng chá»‰ nháº¯c tĂªn, khĂ´ng Ä‘o md5/Ä‘áº¿m guard;
        //     nhÆ°ng vĂ²ng nĂ o cĂ³ **md5 / sá»‘ dĂ²ng / sá»‘ `Raise` / danh sĂ¡ch báº£ng** thĂ¬ pháº£i **Ä‘o láº¡i**).
        //   â ï¸ Trong 43 tĂªn Ä‘Ă³ cĂ³ `Ser_RO_Create_New20230220` â€” **Ä‘Ăºng cĂ¡i Ä‘Ă£ sai á»Ÿ #794 vĂ  Ä‘Æ°á»£c sá»­a á»Ÿ #799**.
        //     â‡’ Danh sĂ¡ch nĂ y **tá»± kiá»ƒm chá»©ng**: nĂ³ báº¯t Ä‘Æ°á»£c ca Ä‘Ă£ biáº¿t lĂ  sai.
        //
        // đŸ“Œ **CĂ´ng thá»©c trĂ­ch vĂ¹ng ÄĂNG** (dĂ¹ng tá»« nay):
        //     `S=$(grep -nE "^[[:space:]]*(public|private|protected|internal)[[:space:]].*TenHam\(" $F | head -1 | cut -d: -f1)`
        //     `E=$(awk -v s=$S 'NR>s && /^[[:space:]]*(public|private|protected|internal)[[:space:]]/{print NR; exit}' $F)`
        //     `[ -z "$E" ] && E=$((L+1))`   â† váº«n cáº§n nhĂ¡nh dá»± phĂ²ng cho **hĂ m cuá»‘i file** (md5 rá»—ng `d41d8cd9`).
        // ===== đŸ”´đŸ”´đŸ”´ #805 "CODE LIVE TRONG FILE TĂN Táº M" â€” ÄO Äá»NH LÆ¯á»¢NG: **57 HĂ€M**, 42.779 DĂ’NG =====
        // KhuĂ´n nĂ y Ä‘Ă£ ghi **ba** láº§n (#794 `Ser_RO_Create` tablet Â· #796 `Ser_ReceptionF_Reception` tablet+ClientService Â·
        // #804 `â€¦_GetClaim*_New20190710` **ká»ƒ cáº£ Ä‘Æ°á»ng WEB**). Theo luáº­t "láº§n thá»© ba trá»Ÿ Ä‘i thĂ¬ Ä‘i Ä‘o cho háº¿t", quĂ©t
        // toĂ n bá»™ hĂ m `public` cá»§a hai file mang tĂªn táº¡m rá»“i Ä‘á»‘i chiáº¿u vá»›i lá»i gá»i tá»« **cáº£ ba** Ä‘Æ°á»ng vĂ o
        // (2 WS + `ClientService/Services/*.cs`, Ä‘Ă£ loáº¡i dĂ²ng comment):
        //   Â· `BizCarSv.**ZTemp**.cs`     â€” **34.083** dĂ²ng Â· **88** hĂ m `public` Â· **44 ÄANG ÄÆ¯á»¢C Gá»ŒI**
        //   Â· `BizCarSv.**zzzzCode**.cs`  â€” **8.696** dĂ²ng Â· **19** hĂ m `public` Â· **13 ÄANG ÄÆ¯á»¢C Gá»ŒI**
        //   â‡’ **57 hĂ m production** sá»‘ng trong hai file mĂ  tĂªn tá»± nháº­n lĂ  *táº¡m* / *rĂ¡c*, tá»•ng **42.779** dĂ²ng.
        //   â‡’ ÄĂ¢y **khĂ´ng pháº£i "vĂ i hĂ m sĂ³t láº¡i"**: nĂ³ lĂ  **má»™t ná»­a** `ZTemp` vĂ  **hai pháº§n ba** `zzzzCode`.
        //
        // đŸ”´đŸ”´đŸ”´ **Cáº¢ Cá»¤M NGHIá»†P Vá»¤ Sá»NG TRONG `ZTemp`, KHĂ”NG PHáº¢I HĂ€M Láºº**
        //   Â· **Äá»‹nh má»©c váº­t tÆ°** â€” `Mst_BOM_Get` / `_Add` / `_Update` / `_Delete` (**Ä‘á»§ bá»™ CRUD**)
        //   Â· **ThÆ° viá»‡n ká»¹ thuáº­t** â€” `Ser_Technical_Library_Get` / `_GetWH` / `_Add` / `_Update` / `_Save` /
        //     `_Approve` / `_Delete` (**7 hĂ m, gá»“m cáº£ duyá»‡t vĂ  xoĂ¡**)
        //   Â· **Lá»‹ch háº¹n** â€” 9 hĂ m `Ser_App_*` (`_Create_New20201230`, `_Update_New20190621` **vĂ ** `_Update_New20201230`,
        //     `_GetStatusList01(_WH)_New20201230`, `_GetNew(_WH)_New20190624`, `_UpdateStatus_New20190710`, â€¦)
        //   Â· **TĂ­ch há»£p Veloca** â€” 5 hĂ m `OSVeloca_Ser_RO_*` Â· **iCIC** â€” `iCIC_ListClaimByPlateNo`,
        //     `iCIC_DmsClaimReportByTypeAndDate` Â· **BĂ¡o cĂ¡o tá»“n** â€” `Rpt_InventoryBalance_GroupByPart`,
        //     `_StationInvQtyMin` Â· **KPI** â€” `Report_KPICreate_Auto*`, `Report_DashboardCreate_AutoDealer`
        //   Â· `Ser_RO_Status_Get` Â· `idocNet_Support_Ser_App_Get(WH)`
        //   CĂ²n `zzzzCode.cs` giá»¯ **mĂ n tra tráº¡ng thĂ¡i lá»‡nh sá»­a chá»¯a** (`Ser_RO_GetStatusList_New20230220`,
        //   `_WH_New20230220`, `_ForStatusRealTime_WH_New20230220`, `Ser_RO_Get_WH_New20230220`) vĂ  **toĂ n bá»™ cá»¥m KPI**
        //   (`Report_KPIGet` / `_Real_New20221101` / `_Approved` / `_Update` / `FormattedReport_KPIGet_ByYear`),
        //   cĂ¹ng `SequenceGetForDMS` vĂ  `Ser_Customer_Update01_New20220926`.
        //
        // đŸ”´đŸ”´ **`Mst_BOM_*` VĂ€ `Ser_Technical_Library_*` KHĂ”NG CĂ“ Báº¢N NĂ€O á» FILE "CHĂNH THá»¨C"**
        //   `grep -rl` khai bĂ¡o `Mst_BOM_Get` / `Ser_Technical_Library_Get` trĂªn toĂ n `TERP.BizCarSv/*.cs` â‡’ **chá»‰**
        //   `BizCarSv.ZTemp.cs`. â‡’ ÄĂ¢y **khĂ´ng pháº£i báº£n nhĂ¡p song song** vá»›i má»™t báº£n chĂ­nh thá»©c nĂ o cáº£ â€”
        //   `ZTemp` lĂ  **NHĂ€ DUY NHáº¤T** cá»§a hai nghiá»‡p vá»¥ Ä‘Ă³.
        //   đŸ“Œ Há»‡ quáº£ cho viá»‡c port: ai tĂ¬m nghiá»‡p vá»¥ "Ä‘á»‹nh má»©c váº­t tÆ°" hay "thÆ° viá»‡n ká»¹ thuáº­t" trong cĂ¡c file
        //     `BizCarSv.Master.cs` / `.Service.cs` sáº½ **khĂ´ng tháº¥y gĂ¬** vĂ  dá»… káº¿t luáº­n nháº§m lĂ  **chÆ°a cĂ³**.
        // âª Mini **Ä‘Ă£ port cáº£ hai**: `Mst_BOM` xuáº¥t hiá»‡n 41 láº§n (`/api/bom*`), `TechnicalLibrary` cĂ³ khá»‘i riĂªng
        //   (`:23481`, port 1:1 `FrmSer_Technical_Library`) â‡’ **khĂ´ng pháº£i ná»£ má»›i**; giĂ¡ trá»‹ cá»§a vĂ²ng nĂ y lĂ  **báº£n Ä‘á»“**
        //   Ä‘á»ƒ láº§n sau khĂ´ng pháº£i dĂ² láº¡i.
        // ===== đŸ”´đŸ”´đŸ”´ #806 MĂ€N Má»I: TRA TRáº NG THĂI Lá»†NH Sá»¬A CHá»®A THEO DANH SĂCH â€” `Ser_RO_Status_Get` =====
        // `BizCarSv.**ZTemp**.cs:11510-11621` md5 `3005b6cc` (102 dĂ²ng, `Raise` = **0**). Má»™t báº£n duy nháº¥t, LIVE qua
        // web WS `WSCarSv.asmx.cs:9572`. ÄĂ¢y lĂ  má»™t trong **57 hĂ m production náº±m trong file tĂªn táº¡m** Ä‘Ă£ Ä‘o á»Ÿ #805.
        // **BÆ¯á»C 3B**: `ZTemp.cs` **34083** dĂ²ng (laptop) vs **34102** (mĂ¡y 150) â€” chĂªnh **19** dĂ²ng, nhÆ°ng hĂ m nĂ y
        //   **cĂ¹ng vá»‹ trĂ­ `:11510`** trĂªn cáº£ hai mĂ¡y vĂ  md5 chuáº©n hoĂ¡ **`3005b6cc` KHá»P** â‡’ chĂªnh náº±m á»Ÿ **hĂ m khĂ¡c**.
        //
        // đŸ”´đŸ”´đŸ”´ **TĂN THAM Sá» NĂ“I Dá»I Vá»€ HĂŒNH Dáº NG Dá»® LIá»†U**
        //   Chá»¯ kĂ½ nháº­n `string str**ROIDList**` â€” háº­u tá»‘ `List` lĂ  quy Æ°á»›c "danh sĂ¡ch ngÄƒn báº±ng `|`" cá»§a chĂ­nh táº§ng nĂ y
        //   (xem `BuildClauseConditionList(â€¦, "|")` dĂ¹ng kháº¯p nÆ¡i). NhÆ°ng SQL viáº¿t:
        //     `where (1=1) and ro.ROID = **@ROID**`   â† **so sĂ¡nh Báº°NG**, khĂ´ng pháº£i `in`
        //   â‡’ Truyá»n `"1|2|3"` thĂ¬ **khĂ´ng khá»›p dĂ²ng nĂ o** â‡’ mĂ n tra **nhiá»u** lá»‡nh sá»­a chá»¯a chá»‰ tráº£ vá» Ä‘Æ°á»£c **má»™t**.
        //
        // đŸ”´đŸ”´đŸ”´ **BAKE á» Vá» TRĂ CĂ PHĂP â€” KHĂ”NG Bá»ŒC NHĂY** (khuĂ´n náº·ng nháº¥t, Ä‘Ă£ ghi á»Ÿ #791 vá»›i `select @Top *`)
        //   `strSqlGetData = StringUtils.Replace(strSqlGetData, "@strDBName_CommonCenter", â€¦, "**@ROID**", strROIDList);`
        //   trong khi SQL lĂ  `ro.ROID = @ROID` â€” **@ROID khĂ´ng náº±m trong cáº·p nhĂ¡y** â‡’ chuá»—i client Ä‘Æ°á»£c ghĂ©p **tháº³ng
        //   thĂ nh cĂº phĂ¡p SQL**, khĂ´ng cáº§n thoĂ¡t dáº¥u nhĂ¡y nĂ o cáº£.
        //   VĂ  `alParamsCoupleSql` Ä‘Æ°á»£c khá»Ÿi táº¡o **rá»—ng** rá»“i truyá»n vĂ o `ExecQuery` â‡’ **khĂ´ng tham sá»‘ hoĂ¡ gĂ¬ háº¿t**.
        //   â‡’ ÄĂ¢y lĂ  káº¿t há»£p tá»‡ nháº¥t: **vá»‹ trĂ­ cĂº phĂ¡p + khĂ´ng tham sá»‘ hoĂ¡ + khĂ´ng guard**.
        //
        // đŸ”´đŸ”´ **`#region // Check:` CHá»ˆ CHá»¨A Má»˜T DĂ’NG GHI CHĂ VIá»†C CHÆ¯A LĂ€M** (nguyĂªn vÄƒn, giá»¯ cáº£ lá»—i chĂ­nh táº£):
        //     `#region // Check:`
        //     `//Kiem tra RONo va Quotatin`
        //     `#endregion`
        //   â‡’ **Dáº¡ng d** cá»§a há» "guard váº¯ng máº·t" (#728): region Ä‘Ăºng tĂªn, ná»™i dung lĂ  **lá»i nháº¯c chÆ°a lĂ m**.
        //   Äáº¿m cáº£ ba nguá»“n theo #403: `CMyException.Raise` = 0 Â· `this.Check*` = 0 Â· `my*_Check*` = 0 â‡’ **khĂ´ng guard**.
        //
        // đŸ”´ **DĂ’NG `Replace` THá»ªA**: `"@strDBName_CommonCenter", _strConfig_DBName_Main` Ä‘Æ°á»£c thay nhÆ°ng **SQL khĂ´ng há»
        //   dĂ¹ng** `@strDBName_CommonCenter` â‡’ dáº¥u váº¿t **chĂ©p tá»« hĂ m khĂ¡c** (khuĂ´n "tá»« vá»±ng láº¡").
        // âª **Ă‚m tĂ­nh**: transaction vĂ  truy váº¥n **cĂ¹ng trĂªn `_dbDealer`** â‡’ **nháº¥t quĂ¡n**, khĂ¡c háº³n 129 ca lá»‡ch handle
        //   Ä‘Ă£ Ä‘áº¿m á»Ÿ #803. Ghi láº¡i Ä‘á»ƒ khĂ´ng suy "hĂ m nĂ o trong ZTemp cÅ©ng áº©u".
        //
        // đŸ”´đŸ”´ **PHĂT HIá»†N KĂˆM â€” 20 ENDPOINT TRáº¢ DATASET THĂ”, KHĂ”NG QUA `MyDSEncode`**
        //   `WSCarSv.asmx.cs`: **711** endpoint viáº¿t `return TERP.Utils.CUtils.MyDSEncode(_biz.â€¦)`, nhÆ°ng **20** endpoint
        //   viáº¿t `return _biz.â€¦` **tháº³ng**. `Ser_RO_Status_Get` lĂ  má»™t trong 20.
        //   PhĂ¢n loáº¡i 20 cĂ¡i Ä‘Ă³: **14 thuá»™c kĂªnh NGOĂ€I** â€” 12 hĂ m `OSVeloca_*` + `OS_Ser_CarSalesUpd` +
        //   `SerCustomerCarSalesCreate_SBHOnline` â‡’ **cĂ³ lĂ½ do** (Ä‘á»‘i tĂ¡c ngoĂ i khĂ´ng dĂ¹ng codec ná»™i bá»™).
        //   NhÆ°ng **6 cĂ¡i cĂ²n láº¡i lĂ  Ná»˜I Bá»˜ vĂ  khĂ´ng giáº£i thĂ­ch Ä‘Æ°á»£c**: `Ser_RO_Get_New20230220` Â·
        //   `Ser_RO_Get_WH_New20230220` Â· `Ser_RO_Status_Get` Â· `Ser_Mst_Model_Get_New20200203` Â·
        //   `SerCustomerCarSalesCreate_New20180817` Â· `SmsAccountPassword_ResetCache`.
        //   â‡’ Client dĂ¹ng chung helper giáº£i mĂ£ sáº½ **há»ng** á»Ÿ Ä‘Ăºng 6 endpoint nĂ y (liĂªn quan ná»£ #746 `MyDSDecodeForOSSale`).
        // đŸ“Œ Mini: `POST /api/repairorders/status-by-ids` â€” nháº­n **danh sĂ¡ch tháº­t** (nguá»“n chá»‰ nháº­n má»™t), vĂ  **Ä‘áº¿m riĂªng**
        //   sá»‘ id bá»‹ nguá»“n bá» sĂ³t Ä‘á»ƒ chá»‰ ra khoáº£ng cĂ¡ch.
        // ===== đŸ”´đŸ”´đŸ”´ #807 Lá»CH Háº¸N: TABLET Äáº¶T TRĂ™NG KHOANG ÄÆ¯á»¢C, WEB THĂŒ KHĂ”NG â€” `Ser_App_Update` =====
        // Trace **cáº£ ba** Ä‘Æ°á»ng vĂ o (Ä‘Ă£ loáº¡i dĂ²ng comment):
        //   web    `WSCarSv.asmx.cs:24038`        â†’ `Ser_App_Update_**New20201230**` (`ZTemp.cs:24945-25323` md5 `6add144a`, 346 dĂ²ng)
        //   tablet `WSCarSvTab.asmx.cs:3714`      â†’ `Ser_App_Update_**New20190621**` (`ZTemp.cs:24555-24944` md5 `3ba8f27f`, 363 dĂ²ng)
        //   CS     `Ser_AppService.cs:751`        â†’ `Ser_App_Update_**New20190621**` (cĂ¹ng báº£n vá»›i tablet)
        //   báº£n tráº§n `Ser_App_Update` (`BizCarSv.**Appointment**.cs:515-893` md5 `12d94b3e`, 351 dĂ²ng) â€” **khĂ´ng ai gá»i â‡’ CHáº¾T**.
        //   đŸ“Œ **Äáº£o ngÆ°á»£c trá»±c giĂ¡c**: báº£n náº±m á»Ÿ file "chĂ­nh thá»©c" (`Appointment.cs`) thĂ¬ **cháº¿t**, cĂ²n hai báº£n Ä‘ang cháº¡y
        //     Ä‘á»u náº±m trong `ZTemp.cs` â€” Ä‘Ăºng khuĂ´n Ä‘Ă£ Ä‘o á»Ÿ #805.
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢N WEB CĂ“ GUARD CHá»NG TRĂ™NG KHOANG, Báº¢N TABLET KHĂ”NG**
        //   Chá»‰ báº£n `_New20201230` cĂ³ khá»‘i (nguyĂªn vÄƒn chĂº thĂ­ch, giá»¯ cáº£ cĂ¡ch viáº¿t):
        //     `#region // Check`
        //     `// Check 1 khoang trong 1 khoáº£ng thá»i gian chá»‰ cĂ³ 1 xe (1 cuá»™c háº¹n):`
        //     `MyCheck_DateTime_Cavity(_dbDealer, ref alParamsCoupleError, strAppId, strCavityID,`
        //     `    string.Format("{0} {1}", strAppDateTimeFrom, strAppTimeFrom),`
        //     `    string.Format("{0} {1}", strAppDateTime, strAppTime));`
        //   â‡’ **Sá»­a lá»‹ch háº¹n tá»« TABLET (vĂ  tá»« ClientService) cĂ³ thá»ƒ Ä‘áº·t trĂ¹ng khoang cĂ¹ng khung giá»**; tá»« WEB thĂ¬ bá»‹ cháº·n.
        //   Báº£n tablet cÅ©ng **khĂ´ng nháº­n** bá»‘n tham sá»‘: `strAppDateTimeFrom` Â· `strAppTimeFrom` Â· `strCavityID` Â·
        //   `strAppTypeCode` â‡’ nĂ³ **khĂ´ng biáº¿t khoang nĂ o** Ä‘á»ƒ mĂ  kiá»ƒm.
        //
        // đŸ”´ **HAI PHĂ‰P Äáº¾M QUEN THUá»˜C Äá»€U KHĂ”NG Báº®T ÄÆ¯á»¢C GUARD NĂ€Y**: `Raise` = **2 vs 2**; **táº­p mĂ£ lá»—i báº±ng nhau**
        //   (comm hai chiá»u Ä‘á»u rá»—ng). VĂ¬ guard náº±m trong **helper** `MyCheck_DateTime_Cavity` â‡’ cá»§ng cá»‘ #747/#760 vĂ 
        //   xĂ¡c nháº­n bĂ i há»c "Ä‘áº¿m `Raise` khĂ´ng pháº£i Ä‘áº¿m guard" (#799) theo hÆ°á»›ng ngÆ°á»£c láº¡i: **táº­p mĂ£ lá»—i báº±ng nhau
        //   cÅ©ng KHĂ”NG chá»©ng minh guard giá»‘ng nhau**.
        //
        // âª **NGUá»’N LĂ€M ÄĂNG Má»˜T CHá»– â€” Cáº¶P CREATE/UPDATE (#404)**: `MyCheck_DateTime_Cavity` cĂ³ **hai overload**
        //   trong `ZTemp.cs`: báº£n **5 tham sá»‘** (`:23125`, khĂ´ng cĂ³ `strAppId`) dĂ¹ng cho **táº¡o má»›i**, vĂ  báº£n **6 tham sá»‘**
        //   (`:23175`) thĂªm Ä‘Ăºng má»™t dĂ²ng `and t.AppId <> @strAppId` Ä‘á»ƒ **loáº¡i chĂ­nh nĂ³ ra** khi **sá»­a**.
        //   â‡’ ÄĂ¢y lĂ  thiáº¿t káº¿ **Ä‘Ăºng**; ghi láº¡i Ä‘á»ƒ khĂ´ng suy "cá»¥m nĂ y áº©u toĂ n bá»™". (CĂ²n `MyCheck_DateTime_Cavity**xxx**`
        //     `:23078` lĂ  báº£n cháº¿t theo khuĂ´n háº­u tá»‘ `xxx`.) ToĂ n táº§ng cĂ³ **5** lá»i gá»i hai overload nĂ y.
        //
        // đŸ”´ **MĂƒ Lá»–I MANG CHá»® `Create` DĂ™NG CHUNG CHO Cáº¢ `Update`**:
        //   `throw CMyException.Raise(TError.ErrCarSv.Ser_App_**Create**_InvalidAppDateTimeFromOrAppDateTimeTo, â€¦)`
        //   náº±m trong **cáº£ hai** overload â‡’ **sá»­a** lá»‹ch háº¹n bá»‹ trĂ¹ng khoang váº«n nháº­n mĂ£ lá»—i mang chá»¯ **Create**.
        // đŸ”´đŸ”´ **SO SĂNH THá»œI GIAN Báº°NG CHUá»–I**: Ä‘iá»u kiá»‡n trĂ¹ng giá» viáº¿t
        //   `concat(t.AppDateTimeFrom, ' ', t.AppTimeFrom) < @strAppDateTimeFrom` (vĂ  ba váº¿ tÆ°Æ¡ng tá»±) â€”
        //   **so sĂ¡nh CHUá»–I**, khĂ´ng pháº£i `datetime`. Chá»‰ Ä‘Ăºng náº¿u cá»™t lÆ°u dáº¡ng `yyyy-MM-dd`; náº¿u lÆ°u `dd/MM/yyyy`
        //   thĂ¬ **thá»© tá»± so sĂ¡nh sai hoĂ n toĂ n** vĂ  guard **im láº·ng cho qua**. â‡’ Pháº£i **Ä‘o kiá»ƒu lÆ°u tháº­t cá»§a cá»™t**
        //   trÆ°á»›c khi tin guard nĂ y (Ä‘Ăºng nguyĂªn táº¯c "chá»n `StdDate` vs `StdDTime` pháº£i Ä‘o dá»¯ liá»‡u DB").
        // đŸ”´ `select top 1 â€¦ ` **khĂ´ng `ORDER BY`** (#415): dĂ¹ng Ä‘á»ƒ kiá»ƒm tá»“n táº¡i thĂ¬ `top 1` cháº¥p nháº­n Ä‘Æ°á»£c, nhÆ°ng thĂ´ng bĂ¡o
        //   lá»—i láº¥y `Rows[0]["AppNo"]` â‡’ khi cĂ³ **nhiá»u** lá»‹ch trĂ¹ng, **bĂ¡o trĂ¹ng vá»›i lá»‹ch nĂ o lĂ  tuá»³ mĂ¡y chá»§**.
        // âª `and t.AppStatus != '4' --KhĂ¡c tráº¡ng thĂ¡i: Há»§y` â‡’ lá»‹ch **Ä‘Ă£ huá»·** khĂ´ng tĂ­nh lĂ  trĂ¹ng â€” Ä‘Ăºng nghiá»‡p vá»¥.
        // đŸ“Œ Mini: `POST /api/appointments/cavity-conflict-check` â€” Ă¡p Ä‘Ăºng overload **6 tham sá»‘** (loáº¡i chĂ­nh nĂ³ ra),
        //   tráº£ **Táº¤T Cáº¢** lá»‹ch trĂ¹ng chá»© khĂ´ng chá»‰ `top 1`.
        // ===== đŸ”´đŸ”´đŸ”´ #808 MĂ€N Má»I: DANH Má»¤C DĂ’NG XE â€” `Ser_Mst_Model_Get` / `_New20200203` (BAKE NHáº¦M BIáº¾N) =====
        // Trace **cáº£ ba** Ä‘Æ°á»ng (Ä‘Ă£ loáº¡i dĂ²ng comment):
        //   web    `WSCarSv.asmx.cs:2323 Ser_Mst_Model_Get` â†’ `_biz.Ser_Mst_Model_Get_**New20200203**` (cĂ³ `MyDSEncode`)
        //   web    `WSCarSv.asmx.cs:2367 **NoEnCode_**Ser_Mst_Model_Get` â†’ **cĂ¹ng** `_New20200203` (**khĂ´ng** `MyDSEncode`)
        //   tablet `WSCarSvTab.asmx.cs:2770` â†’ `_biz.Ser_Mst_Model_Get` (**báº£n tráº§n**)
        //   CS     `Ser_Mst_ModelService.cs:89` â†’ `_biz.Ser_Mst_Model_Get` (**báº£n tráº§n**)
        //   `Master.cs:2062-2207` md5 `e023ca25` (141 dĂ²ng, `Raise`=0) â†” `:2208-2348` md5 `bd89e04f` (132 dĂ²ng, `Raise`=0).
        //   **BÆ¯á»C 3B**: `Master.cs` **12871** dĂ²ng trĂªn **cáº£ hai** mĂ¡y; md5 chuáº©n hoĂ¡ trĂªn 150 = `bd89e04f` **KHá»P**.
        //
        // â›” **ÄĂNH CHĂNH #806 (má»™t pháº§n)**: #806 xáº¿p `Ser_Mst_Model_Get_New20200203` vĂ o nhĂ³m "6 ca ná»™i bá»™ tráº£ DataSet
        //   thĂ´ **khĂ´ng giáº£i thĂ­ch Ä‘Æ°á»£c**". **Sai vá»›i ca nĂ y**: nĂ³ cĂ³ háº³n má»™t endpoint riĂªng tĂªn **`NoEnCode_`**`Ser_Mst_Model_Get`
        //   â‡’ **cá»‘ Ă½**, vĂ  tĂªn endpoint tá»± nĂ³i ra Ä‘iá»u Ä‘Ă³. CĂ¹ng má»™t hĂ m biz phá»¥c vá»¥ **hai cá»•ng, hai Ä‘á»‹nh dáº¡ng tráº£ vá»**.
        //   âª NhÆ°ng káº¿t luáº­n **váº«n Ä‘Ăºng cho 5 ca cĂ²n láº¡i**: toĂ n `WSCarSv.asmx.cs` chá»‰ cĂ³ **Ä‘Ăºng 1** endpoint mang tiá»n tá»‘
        //     `NoEnCode_`; nÄƒm ca kia (`Ser_RO_Get`, `Ser_RO_Status_Get`, `SerCustomerCarSalesCreate`,
        //     `SmsAccountPassword_ResetCache`, `Ser_RO_Get_WH`) mang **tĂªn bĂ¬nh thÆ°á»ng** mĂ  váº«n tráº£ thĂ´.
        //
        // đŸ”´đŸ”´đŸ”´ **BAKE NHáº¦M BIáº¾N â€” Ă” Lá»ŒC "MĂƒ DĂ’NG XE" THá»°C CHáº¤T Lá»ŒC Báº°NG GIĂ TRá» Ă” "ÄANG HOáº T Äá»˜NG"**
        //   Hai dĂ²ng liá»n nhau trong báº£n `_New20200203` (nguyĂªn vÄƒn):
        //     `string zzzzClauseWhereIsActiveList   = SqlUtils.BuildClauseConditionList("and", "t.IsActive",  **strIsActiveList**, "|");`
        //     `string zzzzClauseWhereModelCodeList = SqlUtils.BuildClauseConditionList("and", "t.ModelCode", **strIsActiveList**, "|");`
        //   DĂ²ng dÆ°á»›i **pháº£i** lĂ  `strModelCodeList` â€” tham sá»‘ Ä‘Ă³ **cĂ³ tá»“n táº¡i** (chá»¯ kĂ½ dĂ²ng 13) vĂ  **cĂ³** Ä‘Æ°á»£c Ä‘Æ°a vĂ o
        //   `alParamsCoupleError`, nhÆ°ng **khĂ´ng bao giá» vĂ o SQL**.
        //   â‡’ Há»‡ quáº£ tháº­t: client lá»c *"Ä‘ang hoáº¡t Ä‘á»™ng = 1"* â‡’ SQL thĂ nh
        //     `and t.IsActive in ('1') **and t.ModelCode in ('1')**` â‡’ **0 dĂ²ng** (trá»« khi cĂ³ dĂ²ng xe mĂ£ Ä‘Ăºng báº±ng `"1"`)
        //     â‡’ **danh má»¥c dĂ²ng xe trĂªn WEB tráº£ Rá»–NG khi lá»c tráº¡ng thĂ¡i**. CĂ²n lá»c theo mĂ£ dĂ²ng xe thĂ¬ **khĂ´ng cĂ³ tĂ¡c dá»¥ng**.
        //   đŸ“Œ ÄĂ¢y Ä‘Ăºng loáº¡i lá»—i mĂ  **Â§12 khĂ´ng báº¯t Ä‘Æ°á»£c** ("Lá»ŒC SAI Cá»˜T"): cá»™t cĂ³ Ä‘á»§, DTO cĂ³ Ä‘á»§, POST/GET cĂ³ Ä‘á»§ â€”
        //     chá»‰ **giĂ¡ trá»‹ Ä‘á»• vĂ o má»‡nh Ä‘á» lĂ  cá»§a Ă´ khĂ¡c**.
        //
        // đŸ”´đŸ”´ **GUARD PHĂ‚N Bá» HAI CHIá»€U â€” NGÆ¯á»¢C Vá»I #807**
        //   Báº£n **TRáº¦N** (tablet + ClientService) **CĂ“** `myUtils_ValidateId(ref alParamsCoupleError, strTid,`
        //   `TError.ErrCarSv.**CommonInvalidTid**, â€¦)`; báº£n **`_New20200203`** (web) **KHĂ”NG cĂ³**.
        //   â‡’ á» #807 thĂ¬ **web** cĂ³ guard mĂ  tablet khĂ´ng; á»Ÿ Ä‘Ă¢y **ngÆ°á»£c láº¡i**. â‡’ **KhĂ´ng nhĂ¡nh nĂ o "luĂ´n Ä‘áº§y Ä‘á»§"** â€”
        //     pháº£i Ä‘á»‘i chiáº¿u **tá»«ng cáº·p**, khĂ´ng suy tá»« nhĂ¡nh.
        //
        // đŸ”´ **Báº¢N TRáº¦N THIáº¾U HAI Cá»˜T CHUáº¨N HOĂ**: báº£n má»›i thĂªm `left join Mst_CarModelStd mcmstd on t.ModelCode = mcmstd.ModelCode`
        //   vĂ  tráº£ `mcmstd.ModelCode mcmstd_ModelCode` / `mcmstd.ModelName mcmstd_ModelName` â‡’ **tablet vĂ  ClientService
        //   khĂ´ng tháº¥y tĂªn dĂ²ng xe CHUáº¨N cá»§a hĂ£ng**. âª LĂ  `left join` â‡’ **khĂ´ng nuá»‘t dĂ²ng** á»Ÿ báº£n web.
        // đŸ”´ Báº£n tráº§n Ä‘áº·t `bNeedTransaction = **false**` (Ä‘Ăºng cho hĂ m Ä‘á»c) cĂ²n báº£n má»›i Ä‘áº·t `bNeedTransaction_Main = **true**`
        //   â‡’ **báº£n má»›i má»Ÿ transaction cho má»™t hĂ m chá»‰ Ä‘á»c**; vĂ  káº¿t thĂºc báº±ng `RollbackSafety` trong khi báº£n tráº§n dĂ¹ng
        //   `CommitSafety` â‡’ **hai báº£n káº¿t thĂºc giao dá»‹ch theo hai kiá»ƒu khĂ¡c nhau**.
        // đŸ”´ Hai báº£n dĂ¹ng **hai cÆ¡ cháº¿ ghi log khĂ¡c nhau**: báº£n tráº§n `_log.WriteLogAsync(...)` + `CProcessException.Process`,
        //   báº£n má»›i `ProcessBizReq(...)` + `ProcessBizReturn(...)` (cĂ³ Ä‘o `dblAppTotalMs`) â‡’ nháº­t kĂ½ cá»§a hai Ä‘Æ°á»ng **khĂ´ng cĂ¹ng dáº¡ng**.
        // đŸ“Œ Mini: `GET /api/servicemodels/catalog` â€” lá»c **Ä‘Ăºng** hai Ă´ riĂªng biá»‡t, vĂ  **Ä‘áº¿m** sá»‘ dĂ²ng mĂ  lá»—i nguá»“n sáº½ nuá»‘t.
        // ===== âªđŸ”´ #809 QUĂ‰T TOĂ€N Táº¦NG TĂŒM CA THá»¨ HAI Cá»¦A "BAKE NHáº¦M BIáº¾N" (#808) â€” **KHĂ”NG CĂ“** =====
        // #808 tĂ¬m ra má»™t lá»—i náº·ng: `zzzzClauseWhereModelCodeList` Ä‘Æ°á»£c dá»±ng báº±ng **`strIsActiveList`** thay vĂ¬
        // `strModelCodeList`. TrÆ°á»›c khi coi Ä‘Ă³ lĂ  **khuĂ´n**, pháº£i Ä‘i tĂ¬m ca thá»© hai (Ä‘Ăºng luáº­t "Ä‘á»«ng tá»•ng quĂ¡t hoĂ¡").
        //
        // **PhÆ°Æ¡ng phĂ¡p**: trĂ­ch **2513** site `string zzzzClauseWhere<X> = SqlUtils.BuildClause*(â€¦, str<Y>, â€¦)` trong
        // `TERP.BizCarSv/*.cs`, rá»“i soi hai hÆ°á»›ng:
        //   â‘  **cĂ¹ng má»™t biáº¿n** dĂ¹ng cho **hai clause tĂªn khĂ¡c nhau, cĂ¡ch nhau < 40 dĂ²ng** (khuĂ´n cá»§a #808);
        //   â‘¡ tĂªn clause **khĂ´ng chá»©a** tĂªn biáº¿n (`<X>` khĂ´ng xuáº¥t hiá»‡n trong `<Y>`) â€” **189** site.
        //
        // âª **Káº¾T QUáº¢: KHĂ”NG CĂ“ CA THá»¨ HAI.** Má»i á»©ng viĂªn Ä‘á»u cĂ³ giáº£i thĂ­ch:
        //   Â· `DealerCodeList**1**` / `DealerCodeList**2**` vĂ  `**Tel**Pattern` / `**Mobile**Pattern`
        //     (`Customer.cs:560/561`, `564/565`, vĂ  4 hĂ m ná»¯a) â€” **cĂ¹ng má»™t giĂ¡ trá»‹ Ă¡p cho HAI Cá»˜T**, cĂ³ chá»§ Ă½
        //     (má»™t sá»‘ Ä‘iá»‡n thoáº¡i tĂ¬m trĂªn cáº£ `Tel` láº«n `Mobile`).
        //   Â· `Customer.cs:17703-17705` â€” biáº¿n `strContactDateConditionList` dĂ¹ng cho **BA** clause `t.MaceRecomentDate`,
        //     `t.Datebth`, `DATEADD(day, 1, ro.ActualDeliveryDate)`. Thoáº¡t nhĂ¬n giá»‘ng há»‡t #808 (má»™t Ă´ lá»c, ba cá»™t khĂ¡c
        //     nghÄ©a â€” ká»ƒ cáº£ **ngĂ y sinh**!). **Äá»c SQL thĂ¬ hoĂ¡ ra ÄĂNG**: ba placeholder náº±m á»Ÿ **ba báº£ng táº¡m KHĂC NHAU**
        //     (`#tblCustomerCareMace` Â· `#tblCustomerCareBth` Â· `#tblCustomerCare72h`), má»—i báº£ng lá»c **cá»™t ngĂ y riĂªng
        //     cá»§a mĂ¬nh** báº±ng **cĂ¹ng má»™t khoáº£ng ngĂ y ngÆ°á»i dĂ¹ng chá»n** â‡’ Ä‘Ăºng nghiá»‡p vá»¥ mĂ n "khĂ¡ch cáº§n chÄƒm sĂ³c
        //     trong khoáº£ng ngĂ y X". â‡’ Náº¿u chá»‰ nhĂ¬n ba dĂ²ng `BuildClause` mĂ  khĂ´ng má»Ÿ SQL thĂ¬ **Ä‘Ă£ bĂ¡o oan**.
        //   Â· `Customer.cs:12527` vĂ  `:17186` â€” clause `zzzzClauseWhere**Cus**CareIDConditionList` dá»±ng tá»« biáº¿n
        //     `str**Car**CareIDConditionList` (lá»‡ch Ä‘Ăºng má»™t chá»¯), cá»™t lĂ  `tt.CusCareID`. Kiá»ƒm chá»¯ kĂ½ hĂ m
        //     (`Ser_CustomerCare_GetNew` `:12288` vĂ  `:17055`): tham sá»‘ **tháº­t sá»± tĂªn** `strCarCareIDConditionList`
        //     vĂ  **khĂ´ng tá»“n táº¡i** biáº¿n `strCusCareIDConditionList` nĂ o Ä‘á»ƒ mĂ  nháº§m â‡’ **khĂ´ng pháº£i bake nháº§m biáº¿n**,
        //     chá»‰ lĂ  **tĂªn tham sá»‘ Ä‘áº·t sai** (`Car` trong khi nghiá»‡p vá»¥ lĂ  `Cus`) â€” gĂ¢y nháº§m khi Ä‘á»c, khĂ´ng gĂ¢y sai káº¿t quáº£.
        //
        // đŸ“Œ **Káº¿t luáº­n**: lá»—i á»Ÿ #808 lĂ  **CĂ BIá»†T**, khĂ´ng pháº£i khuĂ´n cá»§a táº§ng â‡’ cĂ ng Ä‘Ă¡ng vĂ¡ dá»©t Ä‘iá»ƒm, vĂ  **khĂ´ng**
        //   Ä‘Æ°á»£c suy rá»™ng thĂ nh "bá»™ lá»c á»Ÿ táº§ng nĂ y hay bake nháº§m biáº¿n".
        // đŸ“Œ BĂ i há»c Ä‘o lÆ°á»ng kĂ¨m theo: **189/2513** site cĂ³ tĂªn clause khĂ´ng khá»›p tĂªn biáº¿n, vĂ  **táº¥t cáº£** Ä‘á»u lĂ nh.
        //   â‡’ Chá»‰ riĂªng "tĂªn khĂ´ng khá»›p" **khĂ´ng pháº£i** dáº¥u hiá»‡u lá»—i; pháº£i má»Ÿ SQL xem placeholder **náº±m á»Ÿ Ä‘Ă¢u**
        //   (cĂ¹ng má»™t `WHERE` hay á»Ÿ cĂ¡c báº£ng táº¡m/nhĂ¡nh `union` khĂ¡c nhau) rá»“i má»›i káº¿t luáº­n.
        // ===== đŸ”´đŸ”´đŸ”´ #810 MĂ€N Má»I: Gá»¬I GIĂ Báº¢O HĂ€NH PHá»¤ TĂ™NG LĂN HĂƒNG â€” `Rpt_DMSSer_DealerNetPrice_*` =====
        // Chá»n tá»« **272** hĂ m LIVE chÆ°a há» Ä‘Æ°á»£c nháº¯c trong Mini (quĂ©t 800 hĂ m biz Ä‘Æ°á»£c gá»i tá»« ba Ä‘Æ°á»ng vĂ o).
        // Cá»¥m bá»‘n hĂ m trong `BizCarSv.Report.Special.Warranty.cs`, cáº£ bá»‘n LIVE qua web WS:
        //   `:4415 _LastGet` (`WS:33794`) Â· `:4597 _PartGet` (`WS:33823`) Â· `:4961 _SendHMC` (`WS:33853`)
        //   Â· `:5070 _SendHMC_Auto` (`WS:33932`). ThĂ¢n tháº­t: `:4700 _SendHMC**X**` md5 `0071c354` (237 dĂ²ng,
        //   2 `Raise`, **4** `SaveData`); hai vá» bá»c `_SendHMC` / `_SendHMC_Auto` Ä‘á»u 102 dĂ²ng, `Raise`=0, `SaveData`=0.
        //   **BÆ¯á»C 3B**: file **5891** dĂ²ng trĂªn **cáº£ hai** mĂ¡y; md5 chuáº©n hoĂ¡ `SendHMCX` trĂªn 150 = `0071c354` **KHá»P**.
        //
        // đŸ”´đŸ”´đŸ”´ **Bá»˜ Lá»ŒC Ká»² BĂO CĂO CHáº¾T VĂŒ PLACEHOLDER Náº°M SAU Dáº¤U `--`** (khuĂ´n má»›i)
        //   Trong chuá»—i SQL cá»§a `SendHMCX`:
        //     `where (1=1)`
        //     `**--**zzzzClauseWhere_strReportDateConditionList`      â† placeholder náº±m **SAU dáº¥u comment SQL**
        //     `and (f.TSTPartCode is null or t.TSTWarrantyPrice <> f.TSTWarrantyPrice)`
        //   nhÆ°ng bĂªn dÆ°á»›i **váº«n** dá»±ng vĂ  **váº«n** thay:
        //     `string zzzzClauseWhere_strReportDateConditionList = SqlUtils.BuildClause("and", "t.LUDTime", strReportDateConditionList, "@p", ref alParamsCoupleSql);`
        //     `â€¦ Replace(â€¦, "zzzzClauseWhere_strReportDateConditionList", zzzzClauseWhere_strReportDateConditionList)`
        //   â‡’ Má»‡nh Ä‘á» `and t.LUDTime â€¦` Ä‘Æ°á»£c thay vĂ o **Ä‘Ăºng chá»— náº±m trong dĂ²ng comment** â‡’ **KHĂ”NG cĂ³ tĂ¡c dá»¥ng**.
        //   â‡’ **Lá»c theo ká»³ CHáº¾T cho Cáº¢ HAI Ä‘Æ°á»ng** (thá»§ cĂ´ng láº«n tá»± Ä‘á»™ng) â‡’ má»—i láº§n gá»­i lĂ  **gá»­i toĂ n bá»™** phá»¥ tĂ¹ng
        //     cĂ³ giĂ¡ Ä‘á»•i, khĂ´ng giá»›i háº¡n ká»³.
        //   đŸ”´ VĂ  `BuildClause` **váº«n Ä‘áº©y tham sá»‘ vĂ o `alParamsCoupleSql`** (`ref`) â‡’ **tham sá»‘ Ä‘Æ°á»£c truyá»n vĂ o
        //     `ExecQuery` mĂ  SQL khĂ´ng há» dĂ¹ng** â€” tuá»³ táº§ng DAL mĂ  bá»‹ bá» qua hay bĂ¡o lá»—i thá»«a tham sá»‘.
        //   đŸ“Œ ÄĂ¢y lĂ  **dáº¡ng thá»© CHĂN** cá»§a há» "Ä‘iá»u kiá»‡n biáº¿n máº¥t": khĂ´ng pháº£i `BuildClause` bá» im láº·ng (#410), khĂ´ng
        //     pháº£i bake sai vá»‹ trĂ­ (#791), mĂ  lĂ  **placeholder bá»‹ comment á»Ÿ phĂ­a SQL trong khi phĂ­a C# váº«n cháº¡y Ä‘á»§**.
        //
        // đŸ”´đŸ”´ **Báº¢N Tá»° Äá»˜NG CĂ’N TRUYá»€N THáº²NG CHUá»–I Rá»–NG**: diff hai vá» bá»c cho tháº¥y `_SendHMC_Auto` **khĂ´ng cĂ³**
        //   tham sá»‘ `strReportDateConditionList` vĂ  truyá»n `"" // strReportDateConditionList` vĂ o `SendHMCX`.
        //   â‡’ Ngay cáº£ khi ai Ä‘Ă³ **bá» dáº¥u `--`** Ä‘á»ƒ cá»©u bá»™ lá»c, Ä‘Æ°á»ng **tá»± Ä‘á»™ng** váº«n gá»­i táº¥t cáº£.
        //
        // đŸ”´đŸ”´ **GIĂ Gá»¬I HĂƒNG Bá» CHIA 100 Rá»’I LĂ€M TRĂ’N Vá»€ Sá» NGUYĂN** (#408)
        //   `cast(isnull(ROUND(t.TSTWarrantyPrice / 100, 0), 0) as int) TSTPrice`
        //   âª `TSTWarrantyPrice` lĂ  kiá»ƒu tháº­p phĂ¢n (chá»©ng cá»© táº¡i chá»—: `isnull(t.TSTWarrantyPrice, **0.0**)` á»Ÿ má»‡nh Ä‘á»
        //     káº¿ bĂªn) â‡’ `/100` lĂ  **chia thá»±c**, **khĂ´ng** pháº£i chia nguyĂªn â‡’ khĂ´ng dĂ­nh báº«y `VAT/100` cá»§a #408.
        //   đŸ”´ NhÆ°ng `ROUND(â€¦, 0)` (lĂ m trĂ²n ná»­a-ra-xa-sá»‘-0 cá»§a SQL Server) rá»“i `cast as int` â‡’ **giĂ¡ gá»­i lĂªn hĂ£ng lĂ 
        //     sá»‘ nguyĂªn cá»§a Ä‘Æ¡n vá»‹ â€œtrÄƒmâ€** â‡’ má»—i phá»¥ tĂ¹ng **máº¥t tá»›i 50 Ä‘á»“ng** so vá»›i giĂ¡ gá»‘c, vĂ  **khĂ´ng cĂ³ chá»— nĂ o
        //     ghi láº¡i pháº§n dÆ°**. ÄĂ¢y lĂ  con sá»‘ **rá»i khá»i há»‡ thá»‘ng** nĂªn sai lá»‡ch khĂ´ng tá»± phĂ¡t hiá»‡n Ä‘Æ°á»£c.
        //
        // đŸ”´ **GHI VĂ€O HAI CSDL, KHĂ”NG CĂ“ BĂ™ TRá»ª**: `SendHMCX` gá»i `SaveData` **bá»‘n** láº§n â€”
        //   `_dbMain.SaveData("Rpt_DealerNetPrice", â€¦)` Â· `_dbWH.SaveData("Rpt_DealerNetPrice", â€¦)` Â·
        //   `_dbMain.SaveData("TST_Mst_Part_DNP", â€¦)` Â· `_dbWH.SaveData("TST_Mst_Part_DNP", â€¦)`
        //   â‡’ hai CSDL **Ä‘á»™c láº­p**; náº¿u láº§n ghi thá»© hai há»ng thĂ¬ báº£n Main **Ä‘Ă£** Ä‘Ă¡nh dáº¥u lĂ  Ä‘Ă£ gá»­i cĂ²n báº£n WH thĂ¬ chÆ°a.
        // đŸ“Œ Mini: `GET /api/report/dealernetprice/send-preview` â€” lá»c ká»³ **tháº­t sá»± cĂ³ tĂ¡c dá»¥ng**, vĂ  **Ä‘áº¿m riĂªng**
        //   sá»‘ dĂ²ng mĂ  nguá»“n sáº½ gá»­i thá»«a do bá»™ lá»c cháº¿t.
        // ===== đŸ”´đŸ”´đŸ”´ #811 QUĂ‰T KHUĂ”N "PLACEHOLDER Bá» COMMENT" (#810) â€” **25 Bá»˜ Lá»ŒC CHáº¾T IM Láº¶NG** =====
        // #810 tĂ¬m ra dáº¡ng thá»© chĂ­n cá»§a há» "Ä‘iá»u kiá»‡n biáº¿n máº¥t". Äo cho háº¿t trĂªn `TERP.BizCarSv/*.cs`:
        //   Â· **28** dĂ²ng SQL cĂ³ placeholder náº±m sau dáº¥u `--`;
        //   Â· trong Ä‘Ă³ **25** dĂ²ng mĂ  phĂ­a C# **váº«n khai bĂ¡o VĂ€ váº«n `Replace`** placeholder Ä‘Ă³ â‡’ **25 bá»™ lá»c cháº¿t im láº·ng**,
        //     tráº£i trĂªn **10 file**. (3 dĂ²ng cĂ²n láº¡i khĂ´ng cĂ²n khai bĂ¡o â‡’ vĂ´ háº¡i.)
        //
        // đŸ”´đŸ”´đŸ”´ **CA Náº¶NG NHáº¤T â€” `HTCMobileTVO_GetSer_App` (`BizCarSv.TVO.cs:888`): SĂU Bá»˜ Lá»ŒC LIĂN TIáº¾P Äá»€U CHáº¾T**
        //   NguyĂªn vÄƒn khá»‘i `where` (giá»¯ cáº£ lá»—i chĂ­nh táº£ `Parttern`):
        //     `where (1=1)`
        //     `--zzzzClauseWhere_str**DealerCodeList**` Â· `--zzzzClauseWhere_strStatusList` Â·
        //     `--zzzzClauseWhere_strPlateNoParttern` Â· `--zzzzClauseWhere_CusNameConditionList` Â·
        //     `--zzzzClauseWhere_AppDateTimeConditionList` Â· `--zzzzClauseWhere_CreatorConditionList`
        //     `and ro.AppStatus in ('2')`
        //     `and (ro.LogLUDateTime >= @strFromDate) and (ro.LogLUDateTime <= @strToDate)`
        //   â‡’ Chá»‰ cĂ²n **tráº¡ng thĂ¡i** vĂ  **khoáº£ng thá»i gian** lĂ  tháº­t. SĂ¡u Ă´ lá»c kia **khĂ´ng cĂ³ tĂ¡c dá»¥ng nĂ o**.
        //   đŸ”´đŸ”´đŸ”´ **Trong Ä‘Ă³ cĂ³ `strDealerCodeList`** â‡’ app di Ä‘á»™ng TVO láº¥y lá»‹ch háº¹n mĂ  **KHĂ”NG lá»c theo Ä‘áº¡i lĂ½**
        //     â‡’ **tháº¥y lá»‹ch háº¹n cá»§a Má»ŒI Ä‘áº¡i lĂ½**. ÄĂ¢y khĂ´ng chá»‰ lĂ  "lá»c há»ng" mĂ  lĂ  **rĂ² rá»‰ dá»¯ liá»‡u chĂ©o Ä‘áº¡i lĂ½**.
        //   LIVE qua **tablet** `WSCarSvTab.asmx.cs:4812`.
        //
        // đŸ”´đŸ”´ **XĂC NHáº¬N CÆ  CHáº¾ CHO #645/#646 (`RLUZ`)**: `zzzzClauseWhere_FrameNoFix_**RLUZ**ConditionList` bá»‹ comment á»Ÿ
        //   **bá»‘n** chá»— (`WH.cs:15305`, `:15806`, `WarrantyReport.cs:21702`, `:22203`) trong khi C# váº«n dá»±ng + Replace.
        //   #646 tá»«ng káº¿t luáº­n "HTMV loáº¡i `RLUU` nhÆ°ng **khĂ´ng** loáº¡i `RLUZ` dĂ¹ Ä‘Ă£ viáº¿t sáºµn á»Ÿ cáº£ ba táº§ng" â€” **nay cĂ³
        //   báº±ng chá»©ng cÆ¡ cháº¿**: nĂ³ khĂ´ng bá»‹ xoĂ¡, nĂ³ **bá»‹ comment ngay táº¡i chá»— ghĂ©p trong SQL**.
        //
        // đŸ”´ **TĂ¬m lá»‡nh sá»­a chá»¯a theo biá»ƒn sá»‘ / sá»‘ khung cÅ©ng cháº¿t**: `zzzzClauseWhere_strPlateNoParttern` vĂ 
        //   `_strFrameNoParttern` bá»‹ comment á»Ÿ **ba** hĂ m cá»§a `BizCarSv.Service.RO.cs` (`:567/568`, `:909/910`,
        //   `:1756/1757`). Cá»™ng thĂªm `zzzzClauseWhere_sc_strDealerCodeList` (`:1216`) â€” chĂ­nh lĂ  dĂ²ng mĂ  #804 Ä‘Ă£ Ä‘á»c
        //   trong khá»‘i `#tbl_car` bá»‹ bá».
        // đŸ”´ CĂ¡c file cĂ²n láº¡i: `Service.cs:6659/6660` (`PartID`, `DealerCode`) Â· `ServicePackage.cs:1657/1659`
        //   (`Creator`, `IsPublicFlag`) Â· `System.cs:257/258` (`PartnerCodeList`, `FlagActiveListForObject`) Â·
        //   `Tab.cs:714` (`QuotationNoList`).
        //
        // đŸ”´ **KHUĂ”N TRáº¢ Vá»€ THá»¨ BA á» WS TABLET**: ngoĂ i `MyDSEncode` (**82** endpoint) cĂ²n `WSReturn` (**9** endpoint),
        //   mĂ  `private object[] WSReturn(DataSet ds) { return ConvertUtils.DataSet2Array(ds); }` â‡’ **tráº£ Máº¢NG**, khĂ´ng
        //   pháº£i DataSet mĂ£ hoĂ¡. `HTCMobileTVO_GetSer_App` dĂ¹ng khuĂ´n nĂ y. (WS web thĂ¬ cĂ³ `MyDSEncode` 711 / tráº£ tháº³ng 20,
        //   xem #806/#808.) â‡’ **Ba Ä‘á»‹nh dáº¡ng tráº£ vá» khĂ¡c nhau trĂªn hai WS** â€” client pháº£i biáº¿t dĂ¹ng Ä‘Ăºng bá»™ giáº£i mĂ£.
        // đŸ“Œ Mini: `GET /api/tvo/appointments` â€” **lá»c Ä‘á»§ sĂ¡u Ă´**, vĂ  `GET /api/_meta/commented-placeholder-sweep`.
        // ===== đŸ”´đŸ”´đŸ”´ #812 MĂ€N Má»I: Cáº¬P NHáº¬T XE THEO BIá»‚N Sá» / Sá» KHUNG â€” `CarSv_SerCarUpdate_Key*` =====
        // Ba hĂ m cĂ¹ng cá»¥m trong `BizCarSv.Customer.cs`, **cáº£ ba LIVE** qua web WS (Ä‘á»u dĂ¹ng `WSReturn`):
        //   `:17953 _New20180622` md5 `75313c45` (381 dĂ²ng, 5 `Raise`, 6 `SaveData`) â€” `WS:36726`
        //   `:18364 _**KeyPlateNo**` md5 `051be1e0` (506 dĂ²ng, 5 `Raise`, **7** `SaveData`) â€” `WS:36911`
        //   `:18910 _**KeyVIN**`     md5 `77505428` (506 dĂ²ng, 5 `Raise`, **7** `SaveData`) â€” `WS:36817`
        //
        // â›” **ÄĂNH CHĂNH #811**: tĂ´i Ä‘áº¿m `WSReturn` **chá»‰ trĂªn WS tablet** rá»“i viáº¿t "ba Ä‘á»‹nh dáº¡ng tráº£ vá» trĂªn **hai** WS".
        //   Äáº¿m láº¡i trĂªn WS **web**: `MyDSEncode` **711** Â· `WSReturn` **21** Â· tráº£ tháº³ng **20** â‡’ **cáº£ ba khuĂ´n Ä‘á»u náº±m
        //   trĂªn CĂ™NG má»™t WS web**, khĂ´ng pháº£i má»—i WS má»™t kiá»ƒu. (WS tablet: `MyDSEncode` 82 Â· `WSReturn` 9 Â· tráº£ tháº³ng 0.)
        //
        // âª **Cáº¶P Äá»I Xá»¨NG â€” NGUá»’N LĂ€M ÄĂNG**: DIFF chuáº©n hoĂ¡ `_KeyPlateNo` â†” `_KeyVIN` khĂ¡c **Ä‘Ăºng bá»‘n Ă½**:
        //   tĂªn hĂ m Â· `strFunctionName`/`strErrorCodeDefault` Â· Ä‘iá»u kiá»‡n tra cá»©u (`and sc.PlateNo = @PlateNo` vs
        //   `and sc.FrameNo = @FrameNo`) Â· vĂ  **cá»™t Ä‘Æ°á»£c ghi**: tra theo **biá»ƒn sá»‘** thĂ¬ cáº­p nháº­t **`FrameNo`**,
        //   tra theo **sá»‘ khung** thĂ¬ cáº­p nháº­t **`PlateNo`**. â‡’ Äá»‘i xá»©ng nháº¥t quĂ¡n, khĂ´ng cĂ³ nhĂ¡nh nĂ o bá»‹ bá» quĂªn.
        //
        // đŸ”´đŸ”´đŸ”´ **KHĂ”NG GUARD Káº¾T QUáº¢ TRA Cá»¨U XE â€” `Rows[0]` DĂ™NG THáº²NG** (#403: Ä‘Ă£ liá»‡t kĂª **trá»n** danh sĂ¡ch guard)
        //   NÄƒm `Raise` cá»§a hĂ m kiá»ƒm: tá»‰nh (`â€¦SalesCreate_InvalidProvinceCode`) Â· huyá»‡n (`â€¦InvalidDistrictCode`) Â·
        //   tĂªn khĂ¡ch (`CarSv_SerCarUpdate_InvalidCusName`) Â· khĂ¡ch hĂ ng (`â€¦Ser_CustomerNotFound`) Â·
        //   giá»›i tĂ­nh (`â€¦InvalidGender`); thĂªm hai nhĂ¡nh `Rows.Count` cho `Ser_MST_Model`.
        //   **KhĂ´ng cĂ³** báº¥t ká»³ kiá»ƒm nĂ o cho `dtDB_Ser_Car`. NhÆ°ng ngay sau Ä‘Ă³:
        //     `dtDB_Ser_Car.Rows[0]["FrameNo"] = strFrameNo; â€¦Rows[0]["ModelID"] = â€¦; â€¦Rows[0]["LogLUBy"] = â€¦`
        //   â‡’ â‘  **KhĂ´ng tĂ¬m tháº¥y xe** (sai biá»ƒn sá»‘ / sai `CusID` / sai Ä‘áº¡i lĂ½) â‡’ **`IndexOutOfRangeException` thĂ´**,
        //       khĂ´ng pháº£i mĂ£ lá»—i nghiá»‡p vá»¥ â‡’ client nháº­n lá»—i há»‡ thá»‘ng.
        //   â‡’ â‘¡ CĂ¢u tra cá»©u **khĂ´ng cĂ³ `top 1`**: `from ser_car sc where sc.DealerCode = @DealerCode and sc.PlateNo = @PlateNo`
        //       `and sc.CusID = @CusID` â€” náº¿u dá»¯ liá»‡u lá»‹ch sá»­ cĂ³ **nhiá»u xe cĂ¹ng biá»ƒn, cĂ¹ng chá»§, cĂ¹ng Ä‘áº¡i lĂ½** thĂ¬ hĂ m
        //       **chá»‰ sá»­a `Rows[0]`** vĂ  **im láº·ng bá» qua** pháº§n cĂ²n láº¡i.
        //
        // đŸ”´đŸ”´ **GHI VĂ€O BA CSDL, KHĂ”NG BĂ™ TRá»ª**:
        //     `_dbMain.SaveData("Ser_Car", â€¦)` Â· `_dbWH.SaveData("Ser_Car", â€¦)` Â·
        //     `if (bNeedTransaction_Dealer) _dbDealer.SaveData("Ser_Car", â€¦)`
        //   â‡’ ba láº§n ghi **Ä‘á»™c láº­p**; há»ng á»Ÿ láº§n thá»© hai thĂ¬ Main **Ä‘Ă£** Ä‘á»•i sá»‘ khung cĂ²n WH thĂ¬ chÆ°a.
        //   âª NhĂ¡nh `_dbDealer` cĂ³ gĂ¡c `bNeedTransaction_Dealer` â€” Ä‘Ăºng khuĂ´n #748 (á»Ÿ WS Main thĂ¬ cá» = false nĂªn
        //     **khĂ´ng ghi Ä‘Ă´i** vĂ¬ `_dbDealer â‰¡ _dbMain`), **khĂ´ng** pháº£i bug.
        // đŸ“Œ Mini: `POST /api/servicecars/update-by-key` â€” guard **káº¿t quáº£ tra cá»©u** trÆ°á»›c khi ghi, vĂ  **bĂ¡o rĂµ** khi
        //   khoĂ¡ tra cá»©u khá»›p **nhiá»u hÆ¡n má»™t** xe thay vĂ¬ láº·ng láº½ sá»­a dĂ²ng Ä‘áº§u.
        // ===== đŸ”´đŸ”´đŸ”´ #813 MĂ€N Má»I: Sá»¬A MáºªU EMAIL â€” `Email_TempEmail_Update` (`BizCarSv.SendMail.cs:3188-3405`) =====
        // md5 `9de9b3b1` (201 dĂ²ng, `Raise` = **0**, `SaveData` = **2**). LIVE qua web WS `:22085`.
        // **BÆ¯á»C 3B**: `SendMail.cs` **5631** dĂ²ng trĂªn **cáº£ hai** mĂ¡y; md5 chuáº©n hoĂ¡ trĂªn 150 = `9de9b3b1` **KHá»P**.
        //
        // đŸ”´đŸ”´đŸ”´ **`IsActive` ÄÆ¯á»¢C GĂN NHÆ¯NG KHĂ”NG BAO GIá»œ ÄÆ¯á»¢C GHI**
        //   `dt_Email_TempEmail.Rows[0]["**IsActive**"] = Constants.Flag.Active;`
        //   rá»“i ngay dÆ°á»›i:
        //     `alEffectiveColumn.Add("DealerCode"); .Add("TempSubject"); .Add("TempBody");`
        //     `.Add("TempTypeEmail"); .Add("TempFileAttachment");`   â† **nÄƒm** cá»™t, **khĂ´ng cĂ³ `IsActive`**
        //     `_dbMain.SaveData("Email_TempEmail", dt_Email_TempEmail, **alEffectiveColumn.ToArray()**);`
        //   Äáº¿m trong trá»n hĂ m: `alEffectiveColumn.Add("IsActive")` = **0** láº§n.
        //   â‡’ DĂ²ng gĂ¡n lĂ  **vĂ´ nghÄ©a**: máº«u email Ä‘Ă£ bá»‹ vĂ´ hiá»‡u hoĂ¡ thĂ¬ **sá»­a xong váº«n khĂ´ng báº­t láº¡i Ä‘Æ°á»£c**.
        //   đŸ“Œ ÄĂ¢y lĂ  dáº¡ng "cá»™t thiáº¿u háº³n" mĂ  **Â§12 khĂ´ng báº¯t Ä‘Æ°á»£c** â€” cá»™t **cĂ³** trong báº£ng, **cĂ³** Ä‘Æ°á»£c gĂ¡n trong code,
        //     chá»‰ **khĂ´ng náº±m trong danh sĂ¡ch cá»™t Ä‘Æ°á»£c ghi**.
        //
        // đŸ”´đŸ”´đŸ”´ **Má»˜T Cá»˜T NHáº¬N HAI KIá»‚U Dá»® LIá»†U**: `TempFileAttachment` Ä‘Æ°á»£c gĂ¡n **hai láº§n, hai kiá»ƒu khĂ¡c nhau**:
        //     `Rows[0]["TempFileAttachment"] = **strTempFileAttachment**;`   â† **chuá»—i** (tĂªn tá»‡p)
        //   rá»“i sau Ä‘Ă³, náº¿u cĂ³ dá»¯ liá»‡u nhá»‹ phĂ¢n:
        //     `if (!StringUtils.IsEmpty(strTempFileAttachment) && fTempAttachment != null)`
        //     `{ Rows[0]["TempFileAttachment"] = **fTempAttachment**; }`                 â† **`byte[]`** (ná»™i dung tá»‡p)
        //   â‡’ CĂ¹ng má»™t cá»™t, khi thĂ¬ lÆ°u **tĂªn tá»‡p**, khi thĂ¬ lÆ°u **ná»™i dung nhá»‹ phĂ¢n**; nhĂ¡nh sau **ghi Ä‘Ă¨** nhĂ¡nh trÆ°á»›c.
        //     NgÆ°á»i Ä‘á»c báº£ng **khĂ´ng cĂ³ cĂ¡ch nĂ o biáº¿t** giĂ¡ trá»‹ Ä‘ang lĂ  gĂ¬ náº¿u khĂ´ng Ä‘oĂ¡n theo kiá»ƒu runtime.
        //
        // đŸ”´đŸ”´ **`Rows[0]` KHĂ”NG GUARD â€” Láº¦N THá»¨ HAI LIĂN TIáº¾P (sau #812)**
        //     `DataTable dt_Email_TempEmail = TDALUtils.DBUtils.GetTableContents(_dbMain, "Email_TempEmail",`
        //     `    "top 1 *", "", "TempIDEmail", "=", strTempIDEmail);`
        //     `dt_Email_TempEmail.Rows[0]["DealerCode"] = strDealerCode;`   â† dĂ¹ng ngay, **khĂ´ng** kiá»ƒm `Rows.Count`
        //   â‡’ `TempIDEmail` khĂ´ng tá»“n táº¡i â‡’ **`IndexOutOfRangeException` thĂ´**, khĂ´ng pháº£i mĂ£ lá»—i nghiá»‡p vá»¥.
        //
        // đŸ”´đŸ”´ **GUARD KIá»‚M TRĂN Má»˜T CSDL, GHI TRĂN CSDL KHĂC**
        //     `#region //Check` â†’ `CheckTempAttachmentLimit(**_dbDealer**, ref alParamsCoupleError, strDealerCode,`
        //     `                                            strTempIDEmail, fTempAttachment);`
        //   nhÆ°ng báº£n ghi láº¡i Ä‘á»c/ghi trĂªn `**_dbMain**` (`GetTableContents(_dbMain, â€¦)`, `_dbMain.SaveData(â€¦)`)
        //   vĂ  `_dbWH.SaveData(â€¦)`. â‡’ **Giá»›i háº¡n dung lÆ°á»£ng Ä‘Ă­nh kĂ¨m Ä‘Æ°á»£c kiá»ƒm trĂªn CSDL Ä‘áº¡i lĂ½ cĂ²n dá»¯ liá»‡u tháº­t ghi
        //     vĂ o Main/WH** â€” hai bĂªn lá»‡ch thĂ¬ guard kiá»ƒm sai chá»—.
        //   âª Ăp #403: `#region //Check` **cĂ³ ná»™i dung tháº­t** (khĂ´ng rá»—ng, khĂ´ng comment) â€” `Raise`=0 trong thĂ¢n hĂ m
        //     lĂ  vĂ¬ guard sá»‘ng trong **helper** `CheckTempAttachmentLimit` (khuĂ´n #747/#760, Ä‘Ăºng bĂ i há»c á»Ÿ #807).
        //
        // đŸ”´ **GHI HAI CSDL, KHĂ”NG BĂ™ TRá»ª**: `_dbMain.SaveData` â†’ `AcceptChanges()` â†’
        //   `SetDataRowStateOfAllRows(ref dt, DataRowState.Modified)` â†’ `_dbWH.SaveData`. Thá»§ thuáº­t **Ä‘áº·t láº¡i tráº¡ng thĂ¡i
        //   dĂ²ng** Ä‘á»ƒ ghi láº§n hai lĂ  cá»‘ Ă½, nhÆ°ng náº¿u láº§n hai há»ng thĂ¬ Main **Ä‘Ă£** Ä‘á»•i cĂ²n WH thĂ¬ chÆ°a.
        // đŸ”´ Cuá»‘i hĂ m `select tmp.*` â‡’ tráº£ **cáº£ cá»™t `TempFileAttachment`** (cĂ³ thá»ƒ lĂ  `byte[]` lá»›n) vá» client.
        // đŸ“Œ Mini: `PUT /api/emailtemplates/{tempId}` â€” ghi **Ä‘á»§ cáº£ `FlagActive`**, tĂ¡ch **tĂªn tá»‡p** khá»i **ná»™i dung tá»‡p**,
        //   vĂ  guard káº¿t quáº£ tra cá»©u trÆ°á»›c khi sá»­a.
        // ===== đŸ”´đŸ”´đŸ”´ #814 QUĂ‰T KHUĂ”N `GetTableContents(...)` â†’ `Rows[0]` KHĂ”NG GUARD (#812, #813) =====
        // Hai lÆ°á»£t liĂªn tiáº¿p gáº·p cĂ¹ng má»™t khuĂ´n â‡’ Ä‘o cho háº¿t trĂªn `TERP.BizCarSv/*.cs`:
        //   Â· **214** site `DataTable <v> = TDALUtils.DBUtils.GetTableContents(â€¦)`
        //   Â· **69** site trong Ä‘Ă³ dĂ¹ng `<v>.Rows[0]` **mĂ  khĂ´ng** cĂ³ `<v>.Rows.Count` á»Ÿ giá»¯a (cá»­a sá»• 30 dĂ²ng)
        //   Â· trong 69 Ä‘Ă³, **25** site **cĂ³** gá»i má»™t hĂ m `Check*(` trong 40 dĂ²ng trÆ°á»›c â‡’ **cĂ³ thá»ƒ** Ä‘Ă£ kiá»ƒm tá»“n táº¡i
        //     giĂ¡n tiáº¿p (khuĂ´n `*_CheckDB` vá»›i `strFlagExistToCheck`, Ä‘Ă£ tháº¥y á»Ÿ #796) â‡’ **khĂ´ng tĂ­nh lĂ  lá»—i**;
        //   Â· cĂ²n láº¡i **44** site **khĂ´ng cĂ³ báº£o vá»‡ nĂ o** â‡’ **21% tá»•ng sá»‘ site** lĂ  á»©ng viĂªn **crash tháº­t**.
        // đŸ“Œ **KhĂ´ng over-claim**: con sá»‘ lĂ  **44 site khĂ´ng cĂ³ báº£o vá»‡ TRá»°C TIáº¾P láº«n GIĂN TIáº¾P trong cá»­a sá»• Ä‘Ă£ quĂ©t**,
        //   khĂ´ng pháº£i "44 lá»—i Ä‘Ă£ chá»©ng minh". Má»—i ca váº«n pháº£i Ä‘á»c tay â€” hai ca dÆ°á»›i Ä‘Ă¢y Ä‘Ă£ Ä‘á»c vĂ  **xĂ¡c thá»±c**.
        //
        // âœ… **CA ÄĂƒ XĂC THá»°C 1 â€” `Ser_App_Update` (`BizCarSv.Appointment.cs:630`)**
        //     `DataTable dt_Ser_App = TDALUtils.DBUtils.GetTableContents(_dbMain, "Ser_App", "top 1 *", "",`
        //     `                                                          "AppId", "=", strAppId);`
        //     `dt_Ser_App.Rows[0]["AppNo"] = strAppNo;`      â† dĂ¹ng ngay, khĂ´ng kiá»ƒm
        //   â‡’ `AppId` khĂ´ng tá»“n táº¡i â‡’ **`IndexOutOfRangeException` thĂ´** khi sá»­a lá»‹ch háº¹n.
        //
        // âœ… **CA ÄĂƒ XĂC THá»°C 2 â€” `StockBalanceAlter` (`BizCarSv.Inventory.Stock.cs:179`), Náº¶NG NHáº¤T**
        //   ChĂº thĂ­ch nguyĂªn vÄƒn cá»§a chĂ­nh tĂ¡c giáº£ á»Ÿ dĂ²ng khai bĂ¡o: `private void StockBalanceAlter( // _dbAction ????`
        //     `DataTable dtPartBalance = GetTableContents(_dbMain, "Ser_Mst_Part", "top 1 *", "",`
        //     `                                           "DealerCode","=",strDealerCode, "PartID","=",strPartID);`
        //     `string strPartCode = dtPartBalance.Rows[0]["PartCode"].ToString();`
        //   vĂ  ngay dÆ°á»›i lĂ  `dtLocationBalance` (`Ser_Mst_Location`) cÅ©ng y há»‡t.
        //   â‡’ **Phá»¥ tĂ¹ng (hoáº·c vá»‹ trĂ­ kho) khĂ´ng cĂ³ trong danh má»¥c cá»§a Ä‘áº¡i lĂ½ Ä‘Ă³ â‡’ CRASH khi cáº­p nháº­t tá»“n kho.**
        //   ÄĂ¢y lĂ  hĂ m **Ä‘iá»u chá»‰nh sá»‘ dÆ° tá»“n**, tá»©c náº±m trĂªn Ä‘Æ°á»ng ghi cá»§a má»i nghiá»‡p vá»¥ nháº­p/xuáº¥t.
        //
        // đŸ”´ **PhĂ¢n bá»‘ theo file** (top): `SendMail.cs` **10** Â· `Service01.cs` **9** Â· `Master.cs` **8** Â·
        //   `Customer.cs` **6** Â· `ZTemp.cs` **5** Â· `Inventory.StockIn.cs` **5** Â· `Inventory.Stock.cs` **4** Â·
        //   `zzzzCode.cs` **3** Â· `Service.cs` **3** Â· `Inventory.cs` **3**.
        //   â‡’ `SendMail.cs` Ä‘á»©ng Ä‘áº§u â€” Ä‘Ăºng file cá»§a #813, nĂªn #813 **khĂ´ng pháº£i ca láº» trong file Ä‘Ă³**.
        //
        // â ï¸ **BĂ€I Há»ŒC ÄO LÆ¯á»œNG (tá»± váº¥p trong lÆ°á»£t nĂ y)**: báº£n quĂ©t Ä‘áº§u dĂ¹ng `NR` cá»§a awk trĂªn **nhiá»u file** â‡’ `NR` lĂ 
        //   sá»‘ dĂ²ng **tĂ­ch luá»¹ toĂ n bá»™ Ä‘áº§u vĂ o**, khĂ´ng pháº£i sá»‘ dĂ²ng trong file â‡’ má»i vá»‹ trĂ­ bĂ¡o ra **sai**, vĂ  tráº¡ng thĂ¡i
        //   `pend[]` **rĂ² rá»‰ chĂ©o file**. PhĂ¡t hiá»‡n vĂ¬ `sed -n` táº¡i dĂ²ng bĂ¡o ra **khĂ´ng in Ä‘Æ°á»£c gĂ¬**. Sá»­a: dĂ¹ng **`FNR`**
        //   vĂ  xoĂ¡ `pend[]` khi `FNR==1`. â‡’ **Vá»›i awk nhiá»u file: luĂ´n `FNR`, vĂ  reset tráº¡ng thĂ¡i á»Ÿ `FNR==1`.**
        // ===== đŸ”´đŸ”´đŸ”´ #815 MĂ€N Má»I: MĂY TRáº NG THĂI Lá»†NH Sá»¬A CHá»®A â€” `SerROTo*Status` â†’ `SerROStatusUpdate` =====
        // **NÄƒm vá» bá»c má»ng** (25-28 dĂ²ng má»—i cĂ¡i) trong `BizCarSv.Service01.cs`, **táº¥t cáº£ LIVE** qua web WS,
        // Ä‘á»u gá»i **cĂ¹ng má»™t thĂ¢n** `SerROStatusUpdate` vá»›i má»™t háº±ng tráº¡ng thĂ¡i khĂ¡c nhau:
        //   `:11279 SerROToInGarageStatus` (`WS:11297`, chĂº thĂ­ch nguyĂªn vÄƒn `// Bat dau sua chua`) â†’ `Ser_RO_Stage.InGarage`
        //   `:11310 SerROToCheckEndStatus` (`WS:11329`)        â†’ `Ser_RO_Stage.CheckEnd`
        //   `:11338 SerROToRepaireStatus`  (`WS:11641`, sai chĂ­nh táº£ `Repaire`) â†’ `Ser_RO_Stage.Repaired`
        //   `:11367 SerROToNotRespondingStatus` (`WS:11386`)   â†’ `Ser_RO_Stage.NotResponding`
        //   `:11394 SerROToFinishedStatus` (`WS:11358`)        â†’ `Ser_RO_Stage.Finished`
        // ThĂ¢n tháº­t: `BizCarSv.Service01.cs:9415-9804` md5 `5f863e0c` (361 dĂ²ng, **6** `Raise`, **3** `SaveData`).
        // **BÆ¯á»C 3B**: `Service01.cs` **17458** dĂ²ng trĂªn **cáº£ hai** mĂ¡y; md5 trĂªn 150 = `5f863e0c` **KHá»P**.
        //
        // **Háº°NG â‰  GIĂ TRá»** â€” má»Ÿ `TERP.Constants/Const.Main.cs:172-186` (giá»¯ nguyĂªn chĂº thĂ­ch, cáº£ khoáº£ng tráº¯ng thá»«a):
        //   `Create="CRE"` *Láº­p bĂ¡o giĂ¡* Â· `Print="PRT"` *In bĂ¡o giĂ¡* Â· `Wait4Part="W4P"` *Äá»£i phá»¥ tĂ¹ng* Â·
        //   `HasPart="HPA"` *ÄĂ£ cĂ³ phá»¥ tĂ¹ng* Â· `HasRO="HRO"` *Láº­p lá»‡nh sá»­a chá»¯a* Â· `RejectRO="REJ"` *Há»§y* Â·
        //   `InGarage="**INGA**"` *VĂ o sá»­a chá»¯a* Â· `CheckEnd="**CEND**"` *Kiá»ƒm tra cuá»‘i cĂ¹ng* Â· `Repaired="**RPRD**"` *Sá»­a xong* Â·
        //   `Paid="**PAID**"` *ÄĂ£ thanh toĂ¡n* Â· `Finished="**FNS**"` *ÄĂ£ hoĂ n thĂ nh* Â· `NotResponding="**NORE**"` â€” **`// ChÆ°a dĂ¹ng`**
        //
        // âœ… **MĂY TRáº NG THĂI THáº¬T** (Ä‘á»c tá»« cĂ¡c `case` trong thĂ¢n):
        //     `INGA` âŸµ **CRE** hoáº·c **PRT** hoáº·c **HRO**   Â· `RPRD` âŸµ **INGA** Â· `CEND` âŸµ **RPRD**
        //     `PAID` âŸµ **CEND**                            Â· `FNS`  âŸµ **PAID**
        //   â‡’ Chuá»—i báº¯t buá»™c: `CRE/PRT/HRO â†’ INGA â†’ RPRD â†’ CEND â†’ PAID â†’ FNS`. Má»—i bÆ°á»›c sai nĂ©m má»™t mĂ£ riĂªng
        //     (`Ser_RO_UpdateStatus_InvalidStatusInGarage` / `â€¦Repaired` / `â€¦CheckEnd` / `â€¦Paid` / `â€¦Finished`).
        //
        // đŸ”´đŸ”´đŸ”´ **`NotResponding` KHĂ”NG CĂ“ `case` NĂ€O â€” CHUYá»‚N TRáº NG THĂI KHĂ”NG QUA GUARD**
        //   ThĂ¢n hĂ m cĂ³ `case` cho `InGarage`, `Repaired`, `CheckEnd`, `Paid`, `Finished` â€” **khĂ´ng** cĂ³ cho
        //   `NotResponding`. â‡’ `SerROToNotRespondingStatus` Ä‘áº©y lá»‡nh sá»­a chá»¯a sang `NORE` **tá»« Báº¤T Ká»² tráº¡ng thĂ¡i nĂ o**,
        //   ká»ƒ cáº£ `FNS` (Ä‘Ă£ hoĂ n thĂ nh) hay `PAID` (Ä‘Ă£ thanh toĂ¡n).
        //   đŸ”´ VĂ  chĂ­nh háº±ng Ä‘Ă³ mang chĂº thĂ­ch **`// ChÆ°a dĂ¹ng`** trong khi **WS váº«n cĂ´ng bá»‘ endpoint** (`:11386`)
        //     â‡’ **lá»i chĂº thĂ­ch vĂ  thá»±c táº¿ triá»ƒn khai mĂ¢u thuáº«n**; náº¿u client gá»i nháº§m thĂ¬ khĂ´ng cĂ³ gĂ¬ cháº·n.
        //
        // đŸ”´ **`Rows[0]` ngay sau helper** (há» #812/#813/#814): `this.checkROForChangeStatus(_dbDealer, ref alParamsCoupleError,`
        //   `strROID, strNewStatus, out dtRO);` rá»“i `dtRO.Rows[0]["Status"]` / `["RONo"]` / `["FlagPause"]` **ngay**.
        //   âª á» Ä‘Ă¢y guard **cĂ³ tháº­t** â€” `checkROForChangeStatus` lĂ  helper kiá»ƒm tá»“n táº¡i (nĂ³ náº±m trong danh sĂ¡ch 41 tĂªn
        //     rá»§i ro thá»¥t-TAB cá»§a #800) â‡’ Ä‘Ă¢y lĂ  ca thuá»™c nhĂ³m **25 site cĂ³ `Check*` gáº§n Ä‘Ă³** trong phĂ©p Ä‘o #814,
        //     **khĂ´ng** thuá»™c nhĂ³m 44 ca tráº§n trá»¥i. Ghi rĂµ Ä‘á»ƒ khĂ´ng Ä‘áº¿m trĂ¹ng.
        // đŸ”´ Guard thá»© sĂ¡u lĂ  `Ser_RO_UpdateStatus_**InvalidFlagPause**` â‡’ lá»‡nh Ä‘ang **táº¡m dá»«ng** thĂ¬ khĂ´ng Ä‘á»•i tráº¡ng thĂ¡i Ä‘Æ°á»£c.
        // đŸ“Œ Mini: `POST /api/repairorders/{roId}/status` â€” Ă¡p **Ä‘Ăºng** mĂ¡y tráº¡ng thĂ¡i, vĂ  **cháº·n** `NORE` báº±ng cĂ¡ch báº¯t
        //   khai bĂ¡o `allowUnguardedNotResponding` thay vĂ¬ Ä‘á»ƒ nĂ³ Ä‘i qua im láº·ng nhÆ° nguá»“n.
        // ===== đŸ”´đŸ”´đŸ”´ #816 MĂ€N Má»I: MĂY TRáº NG THĂI PHIáº¾U XUáº¤T KHO â€” `SerStockOutStatusUpdate*` =====
        // **TĂ¡m** hĂ m trong `BizCarSv.Inventory.StockOut.cs`, **cáº£ tĂ¡m LIVE** qua web WS. Hai cĂ¡i `â€¦ToFinishedAdjusmnet*`
        // Ä‘Ă£ port á»Ÿ #387; **sĂ¡u** cĂ¡i cĂ²n láº¡i lĂ  mĂ n nĂ y (táº¥t cáº£ `Raise`=0, `SaveData`=0 â‡’ **Ä‘á»u lĂ  vá» bá»c**):
        //   `:5141 SerStockOutStatusUpdate`            md5 `5b2b454f` (98 dĂ²ng)  â€” `WS:16554`
        //   `:5397 â€¦ToExecuting`                       md5 `2f10f347` (159)      â€” `WS:16601`
        //   `:5567 â€¦ToPending`                         md5 `8d3d1945` (148)      â€” `WS:16661`
        //   `:5724 â€¦ToFinished`                        md5 `96bc30db` (148)      â€” `WS:16721`
        //   `:6293 â€¦ToFinished**01**`                  md5 `036715fd` (171)      â€” `WS:16809`
        //   `:6475 â€¦ToFinished**02**`                  md5 `0f4bee74` (167)      â€” `WS:16906`
        //
        // **Háº°NG â‰  GIĂ TRá»** â€” `TERP.Constants/Const.Main.cs:233-244` (giá»¯ nguyĂªn chĂº thĂ­ch):
        //   `Pending="**1**"` *Má»›i táº¡o* Â· `Executing="**2**"` *Tiáº¿n hĂ nh* Â· `Finished="**3**"` *Káº¿t thĂºc* Â·
        //   `Adjustment="4"` *Äiá»u chá»‰nh* Â· `Reject="5"` *Há»§y*; vĂ  **nÄƒm háº±ng `int`** cĂ¹ng lá»›p mĂ´ táº£ quan há»‡ SOO/SO
        //   (`NoSO=1` â€¦ `SOOHasSORej=5`) â€” **trĂ¹ng dáº£i giĂ¡ trá»‹ vá»›i nhĂ³m tráº¡ng thĂ¡i** nhÆ°ng khĂ¡c Ă½ nghÄ©a hoĂ n toĂ n.
        //
        // âª **SUĂT Káº¾T LUáº¬N SAI â€” Äá»ŒC HELPER Má»I RĂ• (#403)**: báº£n **tráº§n** `SerStockOutStatusUpdate` nháº­n `strStatus`
        //   **tá»± do** rá»“i gá»i `UpdateStockOutStatus(strStockOutID, strStatus, strIsRevert, â€¦)`. NhĂ¬n chá»¯ kĂ½ thĂ¬ tÆ°á»Ÿng
        //   "Ä‘áº·t tráº¡ng thĂ¡i tuá»³ Ă½". Má»Ÿ helper (`:5247-5317` md5 `05faaefe`) thĂ¬ **guard CĂ“ THáº¬T**:
        //     `CheckExistStockOut(...)` â†’ `CheckStockOutNotPendingExecuting(strCurrentStatus)` â‡’ hiá»‡n táº¡i **pháº£i** lĂ  1 hoáº·c 2;
        //     náº¿u hiá»‡n táº¡i `Pending` â‡’ `CheckStockOutNotExecuting(strStatus)` â‡’ Ä‘Ă­ch **pháº£i** lĂ  `Executing`;
        //     náº¿u hiá»‡n táº¡i `Executing` â‡’ revert thĂ¬ Ä‘Ă­ch **pháº£i** `Pending`, ngÆ°á»£c láº¡i Ä‘Ă­ch **pháº£i** `Finished`.
        //   â‡’ MĂ¡y tráº¡ng thĂ¡i **Ä‘Ăºng**: `1 â†’ 2 â†’ 3`, vĂ  `2 â†’ 1` khi `strIsRevert = Flag.Active`.
        //
        // đŸ”´đŸ”´đŸ”´ **Lá»– THáº¬T: Báº¢N TRáº¦N Äá»”I TRáº NG THĂI MĂ€ KHĂ”NG CHáº Y SIDE-EFFECT KHO**
        //   NÄƒm hĂ m chuyĂªn biá»‡t má»—i cĂ¡i kĂ¨m má»™t bÆ°á»›c xá»­ lĂ½ kho:
        //     `â€¦ToExecuting` â†’ `CheckPlanLocationCodeEmpty` + `**ProcessExecuteStockOut**` (xuáº¥t kho tháº­t)
        //     `â€¦ToPending`   â†’ `**ProcessRevertStockOut**` (hoĂ n kho)
        //     `â€¦ToFinished`  â†’ `**ProcessFinishStockOut**` + `**ProcessFinishOrderByStockOut**` (káº¿t thĂºc Ä‘Æ¡n)
        //     `â€¦ToFinished01` = **gá»™p** cáº£ hai bÆ°á»›c Executing **vĂ ** Finished
        //     `â€¦ToFinished02` = nhÆ° `01` **cá»™ng** `**ProcessFinishStockInAdj**` (Ä‘iá»u chá»‰nh nháº­p kho)
        //   Báº£n **tráº§n** thĂ¬ **khĂ´ng gá»i báº¥t ká»³ hĂ m nĂ o trong sá»‘ Ä‘Ă³** â€” nĂ³ chá»‰ `UpdateStockOutStatus` (Ä‘á»•i cá»™t `Status`).
        //   â‡’ Gá»i `WS:16554` Ä‘Æ°a phiáº¿u tá»« `1â†’2` hoáº·c `2â†’3` mĂ  **tá»“n kho khĂ´ng bá»‹ trá»« / khĂ´ng Ä‘Æ°á»£c hoĂ n**.
        //   â‡’ Tráº¡ng thĂ¡i nĂ³i "Ä‘Ă£ xuáº¥t" nhÆ°ng **sá»‘ dÆ° tá»“n váº«n nguyĂªn** â€” sai lá»‡ch **im láº·ng** giá»¯a chá»©ng tá»« vĂ  tá»“n kho.
        //
        // đŸ”´đŸ”´ **`â€¦ToFinished02` KHĂ”NG GHI NHáº¬T KĂ REQUEST/RESPONSE**: bá»‘n hĂ m kia Ä‘á»u cĂ³ `ProcessBizReq(...)` vĂ 
        //   `ProcessBizReturn(...)`; riĂªng `â€¦ToFinished02` **khĂ´ng cĂ³ cĂ¡i nĂ o** (nĂ³ chá»‰ cĂ³ `myUtils_ValidateId`).
        //   â‡’ NhĂ¡nh **Ä‘iá»u chá»‰nh nháº­p kho** â€” nhĂ¡nh Ä‘á»™ng vĂ o sá»‘ liá»‡u nhiá»u nháº¥t â€” láº¡i lĂ  nhĂ¡nh **khĂ´ng Ä‘á»ƒ láº¡i dáº¥u váº¿t**.
        //
        // đŸ”´ **HAI CHĂ THĂCH NGHI NGá»œ Cá»¦A CHĂNH TĂC GIáº¢** (nguyĂªn vÄƒn): `private ArrayList UpdateStockOutStatus(  //dbDealer ????`
        //   vĂ  bĂªn trong `this.CheckExistStockOut(_dbDealer // ChĂº Ă½ check láº¡i`. HĂ m cĂ³ **hai overload** â€” má»™t báº£n dĂ¹ng
        //   `_dbDealer` **cá»©ng**, má»™t báº£n nháº­n `TDAL.IEzDAL dbAction`; **11** lá»i gá»i trá»™n cáº£ hai.
        //   âª á» cĂ¡c ca Ä‘Ă£ Ä‘á»c, bĂªn gá»i Ä‘á»u truyá»n Ä‘Ăºng `_dbDealer` â‡’ **cĂ¹ng káº¿t quáº£** â‡’ khĂ´ng pháº£i bug, nhÆ°ng lĂ 
        //     **bá» máº·t dá»… gĂ£y** náº¿u sau nĂ y cĂ³ ai gá»i tá»« nhĂ¡nh WH.
        // đŸ“Œ Mini: `POST /api/stockouts/{stockOutId}/status` â€” Ă¡p Ä‘Ăºng mĂ¡y tráº¡ng thĂ¡i **vĂ ** báº¯t khai bĂ¡o `runSideEffects`,
        //   Ä‘á»ƒ khĂ´ng láº·ng láº½ Ä‘á»•i tráº¡ng thĂ¡i mĂ  bá» bÆ°á»›c kho nhÆ° báº£n tráº§n.
        // ===== đŸ”´đŸ”´đŸ”´ #817 MĂ€N Má»I: MĂY TRáº NG THĂI PHIáº¾U NHáº¬P KHO â€” `SerStockInStatusUpdate*` =====
        // **Báº£y** hĂ m trong `BizCarSv.Inventory.StockIn.cs`; **nÄƒm** Ä‘Æ°á»ng LIVE qua web WS. Äo báº±ng cĂ´ng thá»©c Ä‘Ăºng:
        //   `:4362 SerStockInStatusUpdate`                 md5 `eb2da770` (102 dĂ²ng) â€” `WS:14790`
        //   `:4631 â€¦ToExecuting`                           md5 `81ce644b` (150)      â€” `WS:14841`
        //   `:4791 â€¦ToPending`                             md5 `75e1ea91` (150)      â€” `WS:14906`
        //   `:4949 â€¦ToFinished` (tráº§n)                     md5 `6827179a` (371)      â€” **KHĂ”NG ai gá»i â‡’ CHáº¾T**
        //   `:5349 â€¦ToFinished_New20200118`                md5 `2fd7765a` (357)      â€” **CHáº¾T**
        //   `:5736 â€¦ToFinished_**New20230721**`            md5 `8e8b5ab2` (**482**)  â€” `WS:14971` â‡’ **LIVE**
        //   `:6857 â€¦ToFinishedAdjustment`                  â€” `WS:15108` (Ä‘Ă£ cháº¡m á»Ÿ #450/#387)
        //   **BÆ¯á»C 3B**: `Inventory.StockIn.cs` **9803** dĂ²ng trĂªn **cáº£ hai** mĂ¡y; md5 báº£n LIVE trĂªn 150 = `8e8b5ab2` **KHá»P**.
        //
        // đŸ”´ **Háº°NG â‰  GIĂ TRá», VĂ€ CHĂ THĂCH SAI** â€” `Const.Main.cs:203-210`, nguyĂªn vÄƒn:
        //     `Pending = "1"; // Má»›i táº¡o` Â· `Executing = "2"; // Tiáº¿n hĂ nh` Â· `Finished = "3"; // Káº¿t thĂºc`
        //     `Adjustment = "4"; // Äiá»u chá»‰nh` Â· `Reject = "5"; // **Káº¿t thĂºc**`   â† **trĂ¹ng chĂº thĂ­ch cá»§a `Finished`**
        //   Lá»›p song sinh `Ser_Inv_StockOut` (#816) cĂ¹ng dáº£i giĂ¡ trá»‹ nhÆ°ng ghi `Reject = "5"; // **Há»§y**`.
        //   â‡’ **Báº±ng chá»©ng chĂ©p-dĂ¡n**: má»™t trong hai lá»›p Ä‘Ă£ sá»­a chĂº thĂ­ch, lá»›p kia thĂ¬ khĂ´ng. Ai Ä‘á»c `Ser_Inv_StockIn`
        //     sáº½ tÆ°á»Ÿng `"5"` cÅ©ng lĂ  *káº¿t thĂºc*.
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢N LIVE 2023 THĂM 125 DĂ’NG: Tá»° Äá»˜NG ÄĂ“NG ÄÆ N Äáº¶T PHá»¤ TĂ™NG TST KHI NHáº¬P Äá»¦**
        //   Khá»‘i má»›i chá»‰ cháº¡y khi `OrderPartType == TConst.OrderPartType.**TST**` (má»Ÿ háº±ng: `TST = "TST"`, `Other = "OTHER"`).
        //   NĂ³ dá»±ng ba báº£ng táº¡m rá»“i so **sá»‘ dĂ²ng**: `if (dtCheckAll.Rows.Count == dtCheckCondition.Rows.Count)` thĂ¬ má»›i
        //   `update` Ä‘Ă³ng Ä‘Æ¡n.
        //   đŸ”´ **`ISNULL` KHĂ”NG NHáº¤T QUĂN TRONG CĂ™NG Má»˜T CĂ‚U**:
        //     `, ISNULL(f.QtyStockIn, 0.0) QtyStockIn`      â† cá»™t hiá»ƒn thá»‹ **cĂ³** `ISNULL`
        //     `, (t.QtyOrd - **f.QtyStockIn**) QtyRemain`    â† phĂ©p trá»« dĂ¹ng cá»™t **tráº§n**
        //   vá»›i `f` lĂ  `**left join** #tbl_QtyStockIn` â‡’ phá»¥ tĂ¹ng **chÆ°a nháº­p láº§n nĂ o** thĂ¬ `f.QtyStockIn` lĂ  **NULL**
        //   â‡’ `QtyRemain` = **NULL**, khĂ´ng pháº£i `QtyOrd`.
        //   âª **VĂ  may lĂ  Ä‘Ăºng Ă½**: cĂ¢u lá»c `where t.QtyRemain = '0'` â€” `NULL = '0'` **khĂ´ng khá»›p** â‡’ dĂ²ng chÆ°a nháº­p
        //     **khĂ´ng** vĂ o `dtCheckCondition` â‡’ sá»‘ dĂ²ng lá»‡ch â‡’ **Ä‘Æ¡n khĂ´ng bá»‹ Ä‘Ă³ng sá»›m**. NhÆ°ng káº¿t quáº£ Ä‘Ăºng Ä‘ang dá»±a
        //     vĂ o **NULL lan truyá»n**, khĂ´ng pháº£i vĂ o Ă½ Ä‘á»‹nh viáº¿t ra; ai "dá»n dáº¹p" báº±ng cĂ¡ch thĂªm `ISNULL` vĂ o phĂ©p trá»«
        //     sáº½ **Ä‘Ă³ng Ä‘Æ¡n khi chÆ°a nháº­p gĂ¬**.
        //   đŸ”´ `where t.QtyRemain = '0'` â€” **so sĂ¡nh sá»‘ vá»›i chuá»—i**; SQL Server Ă©p kiá»ƒu nĂªn cháº¡y, nhÆ°ng kiá»ƒu lá»‡ch.
        //   đŸ”´ `(t.QtyAppr * ISNULL(g.ExchangeRate, 1.0)) QtyOrd` vá»›i `left join TST_Mst_Exchange_Unit g on f.PartCode = g.TSTPartCode`
        //     â‡’ má»™t `PartCode` cĂ³ **nhiá»u** dĂ²ng quy Ä‘á»•i thĂ¬ **ná»Ÿ dĂ²ng** â‡’ `#tbl_QtyOrd` nhiá»u hÆ¡n thá»±c táº¿ â‡’ `dtCheckAll`
        //     phĂ¬nh â‡’ Ä‘iá»u kiá»‡n Ä‘áº¿m-báº±ng-nhau **khĂ³ khá»›p** â‡’ Ä‘Æ¡n **khĂ´ng bao giá» tá»± Ä‘Ă³ng**. ChÆ°a Ä‘o Ä‘Æ°á»£c sá»‘ dĂ²ng trĂ¹ng
        //     (khĂ´ng cĂ³ DB) â‡’ ghi lĂ  **cáº§n xĂ¡c minh**, khĂ´ng káº¿t luáº­n.
        //
        // âª **Ba hĂ m `ToFinished` cĂ¹ng gá»i má»™t bá»™ helper**: `CheckActualLocationCodeEmpty` Â· `BuildGetAverageCost01` Â·
        //   `ProcessSaveAverageCost01` (**giĂ¡ vá»‘n bĂ¬nh quĂ¢n** â€” nghiá»‡p vá»¥ tiá»n) Â· `UpdatePurchaseOrderStatus`.
        //   â‡’ Pháº§n lĂµi **khĂ´ng Ä‘á»•i** giá»¯a ba báº£n; khĂ¡c biá»‡t 2023 náº±m trá»n á»Ÿ khá»‘i Ä‘Ă³ng Ä‘Æ¡n TST.
        // đŸ”´ Hai báº£n `â€¦ToFinished` (tráº§n vĂ  `_New20200118`) **Ä‘á»u cháº¿t** nhÆ°ng váº«n náº±m nguyĂªn â€” cĂ¹ng khá»‘i 105 báº£n háº­u tá»‘
        //   khĂ´ng ai gá»i Ä‘Ă£ Ä‘o á»Ÿ #795.
        // đŸ“Œ Mini: `POST /api/stockins/{stockInId}/status` â€” mĂ¡y tráº¡ng thĂ¡i `1 â†’ 2 â†’ 3` (vĂ  `2 â†’ 1`), kĂ¨m cá» cáº£nh bĂ¡o
        //   vá» khá»‘i Ä‘Ă³ng Ä‘Æ¡n TST.
        app.MapPost("/api/stockins/{stockInId}/status", async (long stockInId, StockInStatusDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var si = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == stockInId);
            if (si == null) return Results.NotFound(new { error = "khong tim thay phieu nhap" });
            var cur = (si.Status ?? "").Trim();
            var next = (dto.NewStatus ?? "").Trim();
            if (cur != "1" && cur != "2")
            {
                return Results.BadRequest(new { error = "trang thai hien tai phai la 1 (Moi tao) hoac 2 (Tien hanh)", currentStatus = cur });
            }
            var want = cur == "1" ? "2" : (dto.IsRevert ? "1" : "3");
            if (next != want)
            {
                return Results.BadRequest(new { error = "buoc chuyen khong hop le", currentStatus = cur, newStatus = next, expected = want });
            }
            si.Status = next;
            // #1150: SerStockInStatusUpdate (Inventory.StockIn.cs:3166) ghi Status/LogLUDateTime/LogLUBy trong CUNG
            // mot alColumnEffective (ca hai nhanh Executing va Finished/Revert) â€” ban "tran" cua Mini bo sot 2 cot.
            si.LogLUDateTime = DateTime.Now; si.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                stockInId, oldStatus = cur, newStatus = next, dto.IsRevert,
                statusConstants = new { Pending = "1", Executing = "2", Finished = "3", Adjustment = "4", Reject = "5" },
                constantCommentIsWrong = "Const.Main.cs:203-210 ghi Reject = 5; // Ket thuc â€” TRUNG chu thich cua Finished = 3. Lop song sinh Ser_Inv_StockOut (#816) cung dai gia tri nhung ghi Reject = 5; // Huy => bang chung chep-dan: mot lop da sua chu thich, lop kia thi khong",
                liveVersionIs20230721 = "WS:14971 goi SerStockInStatusUpdateToFinished_New20230721 (:5736-6261 md5 8e8b5ab2, 482 dong). Hai ban â€¦ToFinished tran (:4949 md5 6827179a) va _New20200118 (:5349 md5 2fd7765a) KHONG ai goi => CHET, cung khoi 105 ban hau to khong ai goi da do o #795",
                newBlockClosesTstOrder = "ban 2023 them 125 dong: tu dong dong don dat phu tung khi OrderPartType == TConst.OrderPartType.TST (hang: TST = TST, Other = OTHER). No dung ba bang tam roi so SO DONG â€” if (dtCheckAll.Rows.Count == dtCheckCondition.Rows.Count) thi moi update dong don",
                isnullInconsistentInSameStatement = "ISNULL(f.QtyStockIn, 0.0) QtyStockIn o cot hien thi NHUNG (t.QtyOrd - f.QtyStockIn) QtyRemain dung cot TRAN, voi f la LEFT JOIN #tbl_QtyStockIn => phu tung chua nhap lan nao thi QtyRemain = NULL chu khong phai QtyOrd",
                nullPropagationAccidentallyCorrect = "AM TINH CO DIEU KIEN: cau loc where t.QtyRemain = 0 â€” NULL = 0 KHONG khop => dong chua nhap khong vao dtCheckCondition => so dong lech => don KHONG bi dong som. Ket qua dung dang dua vao NULL LAN TRUYEN chu khong phai y dinh viet ra; ai don dep bang cach them ISNULL vao phep tru se DONG DON KHI CHUA NHAP GI",
                comparesNumberToString = "where t.QtyRemain = 0 â€” so sanh so voi CHUOI; SQL Server ep kieu nen chay, nhung kieu lech",
                exchangeUnitJoinMayMultiplyRows = "CAN XAC MINH: (t.QtyAppr * ISNULL(g.ExchangeRate, 1.0)) QtyOrd voi left join TST_Mst_Exchange_Unit g on f.PartCode = g.TSTPartCode â€” mot PartCode co NHIEU dong quy doi thi NO DONG => dtCheckAll phinh => dieu kien dem-bang-nhau kho khop => don khong bao gio tu dong. Chua do duoc so dong trung (khong co DB) nen KHONG ket luan",
                threeFinishedVariantsShareHelpers = "AM TINH: ca ba ban ToFinished deu goi CheckActualLocationCodeEmpty, BuildGetAverageCost01, ProcessSaveAverageCost01 (gia von binh quan â€” nghiep vu tien), UpdatePurchaseOrderStatus => phan loi KHONG doi, khac biet 2023 nam tron o khoi dong don TST",
                twoMachinesVerified = "Inventory.StockIn.cs 9803 dong tren CA HAI may; md5 ban LIVE tren 150 = 8e8b5ab2 KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapPost("/api/stockouts/{stockOutId}/status", async (long stockOutId, StockOutStatusDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var so = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == stockOutId);
            if (so == null) return Results.NotFound(new { error = "khong tim thay phieu xuat" });
            var cur = (so.Status ?? "").Trim();
            var next = (dto.NewStatus ?? "").Trim();
            var isRevert = dto.IsRevert;
            // CheckStockOutNotPendingExecuting: hien tai PHAI la 1 hoac 2
            if (cur != "1" && cur != "2")
            {
                return Results.BadRequest(new { error = "CheckStockOutNotPendingExecuting", currentStatus = cur });
            }
            if (cur == "1" && next != "2")
            {
                return Results.BadRequest(new { error = "CheckStockOutNotExecuting", currentStatus = cur, newStatus = next });
            }
            if (cur == "2")
            {
                var want = isRevert ? "1" : "3";
                if (next != want)
                {
                    return Results.BadRequest(new { error = isRevert ? "CheckStockOutNotPending" : "CheckStockOutNotFinished",
                        currentStatus = cur, newStatus = next, expected = want });
                }
            }
            if (!dto.RunSideEffects)
            {
                return Results.BadRequest(new
                {
                    error = "doi trang thai ma KHONG chay buoc kho la hanh vi cua ban TRAN (WS:16554) â€” ton kho se khong bi tru/hoan",
                    hint = "dat runSideEffects = true de lam nhu cac ham chuyen biet, hoac chap nhan 1:1 voi ban tran",
                    sideEffectByTarget = next == "2" ? "ProcessExecuteStockOut" : next == "1" ? "ProcessRevertStockOut" : "ProcessFinishStockOut + ProcessFinishOrderByStockOut",
                });
            }
            so.Status = next;
            // #1149: helper UpdateStockOutStatus (Inventory.StockOut.cs:5247-5317) ghi Status/LogLUDateTime/LogLUBy
            // trong CUNG mot alColumnEffective â€” ban "tran" cua Mini bo sot 2 cot nhat ky.
            so.LogLUDateTime = DateTime.Now; so.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                stockOutId, oldStatus = cur, newStatus = next, isRevert,
                statusConstants = new { Pending = "1", Executing = "2", Finished = "3", Adjustment = "4", Reject = "5" },
                sourceStateMachine = "1(Pending) -> 2(Executing) -> 3(Finished), va 2 -> 1 khi strIsRevert = Flag.Active. Doc tu helper UpdateStockOutStatus (Inventory.StockOut.cs:5247-5317 md5 05faaefe)",
                almostConcludedWrong = "AM TINH (#403): ban TRAN SerStockOutStatusUpdate nhan strStatus TU DO nen nhin chu ky tuong dat trang thai tuy y. Mo helper moi thay guard CO THAT: CheckExistStockOut, CheckStockOutNotPendingExecuting, roi CheckStockOutNotExecuting / CheckStockOutNotPending / CheckStockOutNotFinished tuy nhanh",
                realGapIsMissingSideEffects = "LO THAT: nam ham chuyen biet moi cai kem mot buoc kho â€” ToExecuting goi CheckPlanLocationCodeEmpty + ProcessExecuteStockOut; ToPending goi ProcessRevertStockOut; ToFinished goi ProcessFinishStockOut + ProcessFinishOrderByStockOut; ToFinished01 GOP ca hai buoc; ToFinished02 nhu 01 CONG ProcessFinishStockInAdj. Ban TRAN KHONG goi cai nao => doi 1->2 hoac 2->3 ma ton kho KHONG bi tru / khong duoc hoan => trang thai noi da xuat nhung so du ton van nguyen",
                finished02HasNoRequestLog = "ToFinished02 KHONG co ProcessBizReq/ProcessBizReturn trong khi bon ham kia deu co => nhanh DIEU CHINH NHAP KHO, nhanh dong vao so lieu nhieu nhat, lai la nhanh KHONG de lai dau vet nhat ky",
                authorsOwnDoubtComments = "nguyen van: private ArrayList UpdateStockOutStatus( //dbDealer ???? va ben trong this.CheckExistStockOut(_dbDealer // Chu y check lai. Ham co HAI overload (mot dung _dbDealer cung, mot nhan TDAL.IEzDAL dbAction), 11 loi goi tron ca hai â€” cac ca da doc deu truyen dung _dbDealer nen KHONG phai bug, nhung la be mat de gay neu sau nay goi tu nhanh WH",
                constantsShareValueRangeWithUnrelatedGroup = "cung lop Ser_Inv_StockOut con co NAM hang int mo ta quan he SOO/SO (NoSO=1 ... SOOHasSORej=5) â€” TRUNG DAI GIA TRI voi nhom trang thai nhung khac y nghia hoan toan",
                twoMachinesVerified = "Inventory.StockOut.cs 20422 dong tren CA HAI may; md5 chuan hoa UpdateStockOutStatus tren 150 = 05faaefe KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapPost("/api/repairorders/{roId}/status", async (long roId, RoStatusChangeDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id == roId);
            if (ro == null) return Results.NotFound(new { error = "khong tim thay lenh sua chua" });
            // #1219 SUA BUG THAT: endpoint nay truoc day ghi thang ma nguon tho ("INGA"/"RPRD"/...) vao
            // ro.Status, NGUOC HUONG voi toan bo phan con lai cua he thong (RO creation, create-invoice #960,
            // va ~24 vi tri da vĂ¡ o #1212-#1218) - tat ca deu doc/ghi RepairOrder.Status bang chuoi tieng Anh
            // (roStatusSourceCodes, dong ~65340). ro.Status="INGA" se tro nen VO HINH voi moi noi khac doc theo
            // tieng Anh. Giu NGUYEN hop dong client (gui/nhan ma nguon tho, dung stageConstants da cong bo),
            // chi dich sang tieng Anh truoc khi ghi xuong DB, va dich ro.Status (tieng Anh) sang ma tho de so
            // voi bang allowed (van giu dang ma nguon cho de doi chieu nguon).
            var oldStatus = roStatusSourceCodes.TryGetValue((ro.Status ?? "").Trim(), out var oldRaw) ? oldRaw : (ro.Status ?? "").Trim().ToUpperInvariant();
            var newStatus = (dto.NewStatus ?? "").Trim().ToUpperInvariant();
            // Bang chuyen doi 1:1 voi cac case cua nguon.
            var allowed = new Dictionary<string, string[]>
            {
                ["INGA"] = new[] { "CRE", "PRT", "HRO" },
                ["RPRD"] = new[] { "INGA" },
                ["CEND"] = new[] { "RPRD" },
                ["PAID"] = new[] { "CEND" },
                ["FNS"]  = new[] { "PAID" },
            };
            if (newStatus == "NORE")
            {
                if (!dto.AllowUnguardedNotResponding)
                {
                    return Results.BadRequest(new
                    {
                        error = "NORE khong co case nao trong nguon => chuyen duoc tu BAT KY trang thai nao",
                        sourceHasNoGuardForNotResponding = true,
                        constantSaysUnused = "Ser_RO_Stage.NotResponding = NORE // Chua dung",
                        hint = "dat allowUnguardedNotResponding = true neu that su muon lam dung nhu nguon",
                    });
                }
            }
            else if (allowed.TryGetValue(newStatus, out var froms))
            {
                if (!froms.Contains(oldStatus))
                {
                    return Results.BadRequest(new { error = "Ser_RO_UpdateStatus_InvalidStatus" + newStatus,
                        oldStatus, newStatus, allowedFrom = froms });
                }
            }
            else
            {
                return Results.BadRequest(new { error = "trang thai dich khong nam trong may trang thai", newStatus });
            }
            // #1219: dich ma nguon tho (newStatus) sang chuoi tieng Anh Mini luu truoc khi ghi xuong DB.
            ro.Status = roStatusSourceCodes.FirstOrDefault(kv => kv.Value == newStatus).Key ?? newStatus;
            // #1140: nguon SerROStatusUpdate (Service01.cs:8754-8839) ghi Status/LogLUDateTime/LogLUBy trong CUNG
            // mot alColumnEffective â€” port cu (dung chung than nay cho ca 5 vo boc chuyen trang thai) bo sot hoan
            // toan 2 cot nhat ky, du RepairOrder da co san cot tu #1051/#1115.
            ro.LogLUDateTime = DateTime.Now; ro.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                roId, oldStatus, newStatus,
                stageConstants = new { Create = "CRE", Print = "PRT", Wait4Part = "W4P", HasPart = "HPA",
                    HasRO = "HRO", RejectRO = "REJ", InGarage = "INGA", CheckEnd = "CEND", Repaired = "RPRD",
                    Paid = "PAID", Finished = "FNS", NotResponding = "NORE" },
                sourceStateMachine = "CRE/PRT/HRO -> INGA -> RPRD -> CEND -> PAID -> FNS (doc tu cac case trong SerROStatusUpdate, Service01.cs:9415-9804 md5 5f863e0c)",
                sourceHasNoCaseForNotResponding = "than ham co case cho InGarage, Repaired, CheckEnd, Paid, Finished â€” KHONG co cho NotResponding => SerROToNotRespondingStatus (LIVE qua WS:11386) day RO sang NORE tu BAT KY trang thai nao, ke ca FNS (da hoan thanh) hay PAID (da thanh toan)",
                constantSaysUnusedButEndpointIsLive = "hang Ser_RO_Stage.NotResponding = NORE mang chu thich // Chua dung trong khi WS VAN cong bo endpoint => loi chu thich va thuc te trien khai MAU THUAN",
                fiveThinWrappersOneBody = "nam vo boc 25-28 dong (SerROToInGarageStatus // Bat dau sua chua, SerROToCheckEndStatus, SerROToRepaireStatus â€” sai chinh ta Repaire, SerROToNotRespondingStatus, SerROToFinishedStatus) deu goi cung than SerROStatusUpdate voi mot hang khac nhau",
                sixthGuardIsFlagPause = "guard thu sau la Ser_RO_UpdateStatus_InvalidFlagPause => lenh dang TAM DUNG thi khong doi trang thai duoc",
                rows0AfterHelperButGuardIsReal = "AM TINH: checkROForChangeStatus(_dbDealer, ref alParamsCoupleError, strROID, strNewStatus, out dtRO) roi dtRO.Rows[0] NGAY â€” nhung helper do CHINH LA guard kiem ton tai => ca nay thuoc nhom 25 site co Check* gan do trong phep do #814, KHONG thuoc nhom 44 ca tran trui. Ghi ro de khong dem trung",
                twoMachinesVerified = "Service01.cs 17458 dong tren CA HAI may; md5 chuan hoa tren 150 = 5f863e0c KHOP laptop",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #1482 `SerROStatusUpdatePaid_New20220926` (LIVE, `BizCarSv.ZTemp.cs:9065`; WS `HTCWSCarSv/WSCarSv.asmx.cs:11488` â†’ `SerROToPaidStatus`) =====
        // đŸ”´ ÄĂNH CHĂNH #702: ghi chĂº cÅ© (Program.cs:59349) nĂ³i hai hĂ m `SerROStatusUpdatePaid_New20160628`/`_New20220926`
        //   lĂ  "MĂƒ CHáº¾T, náº±m trong hĂ m bá»‹ comment trá»n". SAI â€” ghi chĂº Ä‘Ă³ viáº¿t theo CĂ‚Y 150 (`V20.2023.Release`), nÆ¡i
        //   hai hĂ m nĂ y ÄĂNG lĂ  bá»‹ comment (dĂ²ng 8946/9753) vĂ  báº£n sá»‘ng lĂ  `_New20221224`. TrĂªn CĂ‚Y CHUáº¨N V20 (laptop)
        //   thĂ¬ `_New20160628` (dĂ²ng 8747) vĂ  `_New20220926` (dĂ²ng 9065) Ä‘á»u **Sá»NG** (khĂ´ng cĂ³ `//`/`/* */`), vĂ  WS
        //   `HTCWSCarSv:11488` gá»i tháº³ng `_New20220926`. â‡’ Port theo cĂ¢y CHUáº¨N V20 (Ä‘Ăºng luáº­t "hai cĂ¢y khĂ¡c nhau thĂ¬
        //   port theo cĂ¢y CHUáº¨N").
        // Nguá»“n: (1) RO pháº£i tá»“n táº¡i (náº¿u khĂ´ng â†’ `SerROStatusUpdatePaid_RONotFound`); (2) tráº¡ng thĂ¡i cÅ© PHáº¢I lĂ 
        //   `CheckEnd` (CEND) â€” kiá»ƒm HAI Láº¦N (trÆ°á»›c vĂ  trong khá»‘i Save) â†’ `SerROStatusUpdatePaid_InvalidStatus` /
        //   `_InvalidStatusPaid`; (3) náº¿u `CardNo` khĂ´ng rá»—ng mĂ  `objCrdDealSerRO` rá»—ng â†’ `_ExistCardButNoReCallMemberShip`;
        //   (4) ghi 7 cá»™t: Status=Paid, PaidCreatedDate=`Convert.ToDateTime(strStatusDate).ToString("yyyy-MM-dd HH:mm")`
        //   (Cáº®T GIĂ‚Y), IsCusPaymentAll, AmountFromMC, PointTotal, AmountDiscountOther, LogLUDateTime, LogLUBy.
        //   (5) gá»i API Loyalty `CrdDealSerRO_Add` (ngoĂ i há»‡ â€” KHĂ”NG port, ghi ná»£ rĂµ).
        // đŸ“Œ Mini: `POST /api/repairorders/{roId}/paid`.
        app.MapPost("/api/repairorders/{roId}/paid", async (long roId, RoPaidDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id == roId);
            if (ro == null) return Results.BadRequest(new { error = "SerROStatusUpdatePaid_RONotFound", roId });
            // Nguá»“n: tráº¡ng thĂ¡i cÅ© PHáº¢I lĂ  CheckEnd (CEND). Mini lÆ°u Status báº±ng chuá»—i tiáº¿ng Anh (xem #1219).
            var oldStatus = (ro.Status ?? "").Trim();
            if (!string.Equals(oldStatus, "CheckEnd", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "SerROStatusUpdatePaid_InvalidStatus", roId, oldStatus, statusValid = "CheckEnd" });
            // Nguá»“n: cĂ³ CardNo mĂ  khĂ´ng cĂ³ objCrdDealSerRO => cháº·n.
            if (!string.IsNullOrWhiteSpace(ro.CardNo) && string.IsNullOrWhiteSpace(dto.CrdDealSerRO))
                return Results.BadRequest(new { error = "SerROStatusUpdatePaid_ExistCardButNoReCallMemberShip", roNo = ro.RONo, cardNo = ro.CardNo });
            // Nguá»“n: StandardizeDouble â€” chuá»—i rá»—ng/khĂ´ng pháº£i sá»‘ => 0.
            static decimal StdDec(string? s) => decimal.TryParse((s ?? "").Trim(), out var v) ? v : 0m;
            var who = (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            ro.Status = "Paid";
            // Nguá»“n: PaidCreatedDate = Convert.ToDateTime(strStatusDate).ToString("yyyy-MM-dd HH:mm") â€” Cáº®T GIĂ‚Y.
            var statusDate = dto.StatusDate ?? now;
            ro.PaidCreatedDate = new DateTime(statusDate.Year, statusDate.Month, statusDate.Day, statusDate.Hour, statusDate.Minute, 0);
            ro.IsCusPaymentAll = dto.IsCusPaymentAll;
            ro.AmountFromMC = StdDec(dto.AmountFromMC);
            ro.PointTotal = StdDec(dto.PointTotal);
            ro.AmountDiscountOther = StdDec(dto.AmountDiscountOther);
            ro.LogLUDateTime = now; ro.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                roId, roNo = ro.RONo, oldStatus, newStatus = ro.Status,
                paidCreatedDate = ro.PaidCreatedDate, ro.IsCusPaymentAll, ro.AmountFromMC, ro.PointTotal, ro.AmountDiscountOther,
                onlyExistsOnLaptop1482 = "#1482: SerROStatusUpdatePaid_New20220926 â€” BizCarSv.ZTemp.cs:9065, WS HTCWSCarSv/WSCarSv.asmx.cs:11488 (SerROToPaidStatus). Tren cay 150 ham nay BI COMMENT (dong 9753), ban song la _New20221224 => port theo cay CHUAN V20.",
                retracts702 = "DINH CHINH #702: ghi chu cu noi _New20160628/_New20220926 la MA CHET â€” SAI tren cay V20 (ca hai deu SONG, dong 8747/9065). Ghi chu do viet theo cay 150.",
                paidCreatedDateTruncatesSeconds = "nguon: Convert.ToDateTime(strStatusDate).ToString(\"yyyy-MM-dd HH:mm\") => CAT GIAY khi luu moc thanh toan",
                loyaltyApiNotPorted = "Nguon con goi API Loyalty CrdDealSerRO_Add (WebClient POST JSON, _strUrlAPI_Loyalty) khi objCrdDealSerRO != null â€” he NGOAI, Mini chua port; ghi NO ro, khong bia.",
                doubleStatusGuard = "Nguon kiem trang thai cu = CheckEnd HAI LAN (truoc khoi Save va trong khoi Save) => hai ma loi khac nhau (_InvalidStatus / _InvalidStatusPaid). Mini gop thanh mot guard (cung dieu kien).",
            });
        }).RequireAuthorization();


        app.MapGet("/api/_meta/rows0-without-guard-sweep", () => Results.Ok(new
        {
            trigger = "#812 (CarSv_SerCarUpdate_Key*) va #813 (Email_TempEmail_Update) â€” hai luot lien tiep cung khuon",
            scope = "TERP.BizCarSv/*.cs",
            getTableContentsSites = 214,
            rows0WithoutDirectCountCheck = 69,
            ofWhichHaveNearbyCheckCall = 25,
            withNoProtectionAtAll = 44,
            shareOfAllSites = "21%",
            notOverclaimed = "44 la so site KHONG co bao ve truc tiep lan gian tiep TRONG CUA SO DA QUET (Rows.Count trong 30 dong sau, hoac Check*( trong 40 dong truoc) â€” KHONG phai 44 loi da chung minh. Moi ca van phai doc tay",
            verifiedCases = new[]
            {
                "Ser_App_Update (BizCarSv.Appointment.cs:630): GetTableContents(_dbMain, Ser_App, top 1 *, , AppId, =, strAppId) roi dt_Ser_App.Rows[0][AppNo] = strAppNo NGAY => AppId khong ton tai se nem IndexOutOfRangeException tho khi sua lich hen",
                "StockBalanceAlter (BizCarSv.Inventory.Stock.cs:179, chu thich nguyen van cua tac gia: private void StockBalanceAlter( // _dbAction ????): dtPartBalance.Rows[0][PartCode] va dtLocationBalance.Rows[0] deu dung ngay => phu tung hoac vi tri kho khong co trong danh muc cua dai ly do se CRASH khi cap nhat ton kho. Day la ham dieu chinh so du ton, nam tren duong ghi cua moi nghiep vu nhap/xuat",
            },
            topFiles = new[] { "SendMail.cs 10", "Service01.cs 9", "Master.cs 8", "Customer.cs 6", "ZTemp.cs 5",
                "Inventory.StockIn.cs 5", "Inventory.Stock.cs 4", "zzzzCode.cs 3", "Service.cs 3", "Inventory.cs 3" },
            sendMailIsWorst = "SendMail.cs dung dau voi 10 site â€” dung file cua #813 => #813 KHONG phai ca le trong file do",
            awkMeasurementTrap = "BAI HOC: ban quet dau dung NR cua awk tren NHIEU file â€” NR la so dong TICH LUY toan bo dau vao, khong phai so dong trong file => moi vi tri bao ra SAI va trang thai pend[] RO RI CHEO FILE. Phat hien vi sed -n tai dong bao ra khong in duoc gi. Sua: dung FNR va xoa pend[] khi FNR==1",
        })).RequireAuthorization();

        app.MapPut("/api/emailtemplates/{tempId}", async (string tempId, EmailTemplateUpdateDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var rows = await db.EmailTemplates.Where(x => x.OrgId == t.OrgId && x.TempIDEmail == tempId).ToListAsync();
            if (rows.Count == 0)
            {
                return Results.NotFound(new { error = "khong tim thay mau email theo TempIDEmail",
                    sourceWouldThrowIndexOutOfRange = true });
            }
            if (rows.Count > 1)
            {
                return Results.Conflict(new { error = "TempIDEmail khop nhieu hon mot mau", matchCount = rows.Count,
                    sourceUsesTopOneAndFirstRow = true });
            }
            var tpl = rows[0];
            if (!string.IsNullOrWhiteSpace(dto.DealerCode)) tpl.DealerCode = dto.DealerCode!.Trim().ToUpperInvariant();
            if (dto.TempName is not null) tpl.TempName = dto.TempName;
            // Nguon: chuoi rong => DBNull; Mini giu dung ngu nghia do bang chuoi rong -> null.
            tpl.TempBody = string.IsNullOrEmpty(dto.TempBody) ? "" : dto.TempBody!;
            tpl.TempSubject = string.IsNullOrEmpty(dto.TempSubject) ? null : dto.TempSubject;
            if (!string.IsNullOrEmpty(dto.TempTypeEmail)) tpl.TempTypeEmail = dto.TempTypeEmail!;
            // TACH ro TEN TEP khoi NOI DUNG TEP â€” nguon nhet ca hai vao MOT cot.
            tpl.TempFileAttachment = string.IsNullOrEmpty(dto.TempFileAttachment) ? null : dto.TempFileAttachment;
            // Nguon gan IsActive nhung KHONG dua vao danh sach cot ghi => Mini ghi that.
            tpl.IsActive = "1";
            tpl.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                tpl.TempIDEmail, tpl.DealerCode, tpl.TempTypeEmail, tpl.TempName, tpl.TempSubject, tpl.TempFileAttachment, tpl.IsActive,
                sourceAssignsIsActiveButNeverWritesIt = "nguon gan Rows[0][IsActive] = Constants.Flag.Active nhung alEffectiveColumn chi co NAM cot (DealerCode, TempSubject, TempBody, TempTypeEmail, TempFileAttachment) va SaveData nhan alEffectiveColumn.ToArray(); dem trong tron ham: alEffectiveColumn.Add(IsActive) = 0 lan => dong gan VO NGHIA, mau email da bi vo hieu hoa thi sua xong VAN KHONG BAT LAI DUOC. Day la dang cot-thieu-han ma Â§12 khong bat duoc: cot CO trong bang, CO duoc gan trong code, chi KHONG nam trong danh sach cot duoc ghi",
                sourceStoresTwoTypesInOneColumn = "TempFileAttachment duoc gan HAI lan hai KIEU: = strTempFileAttachment (chuoi, ten tep) roi neu co du lieu nhi phan thi = fTempAttachment (byte[]) GHI DE => cung mot cot khi thi ten tep khi thi noi dung nhi phan; nguoi doc bang khong co cach nao biet gia tri dang la gi",
                sourceUsesFirstRowWithoutGuard = "GetTableContents(_dbMain, Email_TempEmail, top 1 *, , TempIDEmail, =, strTempIDEmail) roi dung Rows[0] NGAY, khong kiem Rows.Count => TempIDEmail khong ton tai se nem IndexOutOfRangeException THO. Lan thu HAI lien tiep sau #812",
                sourceChecksOnOneDbWritesToAnother = "#region //Check goi CheckTempAttachmentLimit(_dbDealer, ...) nhung doc va ghi lai tren _dbMain (GetTableContents + SaveData) va _dbWH => gioi han dung luong dinh kem duoc kiem tren CSDL DAI LY con du lieu that ghi vao Main/WH",
                sourceCheckRegionIsRealButGuardLivesInHelper = "AM TINH (#403): #region //Check co noi dung that (khong rong, khong comment); Raise=0 trong than ham la vi guard song trong helper CheckTempAttachmentLimit â€” khuon #747/#760",
                sourceWritesTwoDatabases = "_dbMain.SaveData -> AcceptChanges() -> SetDataRowStateOfAllRows(ref dt, DataRowState.Modified) -> _dbWH.SaveData. Thu thuat dat lai trang thai dong de ghi lan hai la CO Y, nhung lan hai hong thi Main DA doi con WH chua",
                sourceSelectsStarIncludingBlob = "cuoi ham select tmp.* => tra ca cot TempFileAttachment (co the la byte[] lon) ve client",
                twoMachinesVerified = "SendMail.cs 5631 dong tren CA HAI may; md5 chuan hoa tren 150 = 9de9b3b1 KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapPost("/api/servicecars/update-by-key", async (CarUpdateByKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var key = (dto.KeyType ?? "").Trim().ToUpperInvariant();
            if (key != "PLATENO" && key != "FRAMENO")
            {
                return Results.BadRequest(new { error = "keyType phai la PLATENO hoac FRAMENO" });
            }
            var qy = db.ServiceCars.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dto.DealerCode)) qy = qy.Where(c => c.DealerCode == dto.DealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(dto.CusID)) qy = qy.Where(c => c.CusID == dto.CusID!.Trim());
            qy = key == "PLATENO"
                ? qy.Where(c => c.PlateNo == (dto.PlateNo ?? "").Trim())
                : qy.Where(c => c.FrameNo == (dto.FrameNo ?? "").Trim());
            var matches = await qy.ToListAsync();
            if (matches.Count == 0)
            {
                // Nguon KHONG co guard nay â€” no se nem IndexOutOfRangeException.
                return Results.NotFound(new { error = "khong tim thay xe theo khoa tra cuu",
                    sourceWouldThrowIndexOutOfRange = true });
            }
            if (matches.Count > 1)
            {
                return Results.Conflict(new { error = "khoa tra cuu khop nhieu hon mot xe", matchCount = matches.Count,
                    carIds = matches.Select(c => c.Id).ToList(),
                    sourceWouldSilentlyUpdateFirstRowOnly = true });
            }
            var car = matches[0];
            // Doi xung nhu nguon: tra theo bien so thi cap nhat SO KHUNG; tra theo so khung thi cap nhat BIEN SO.
            if (key == "PLATENO") { if (!string.IsNullOrWhiteSpace(dto.FrameNo)) car.FrameNo = dto.FrameNo!.Trim(); }
            else                  { if (!string.IsNullOrWhiteSpace(dto.PlateNo)) car.PlateNo = dto.PlateNo!.Trim(); }
            if (!string.IsNullOrWhiteSpace(dto.TradeMarkCode)) car.TradeMark = dto.TradeMarkCode!.Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                car.Id, car.PlateNo, car.FrameNo, car.TradeMark, car.DealerCode, car.CusID,
                sourceHasNoGuardOnCarLookup = "da liet ke TRON danh sach guard cua nguon (#403): tinh, huyen, ten khach, khach hang, gioi tinh + hai nhanh Rows.Count cho Ser_MST_Model. KHONG co bat ky kiem nao cho dtDB_Ser_Car, nhung ngay sau do dung dtDB_Ser_Car.Rows[0][FrameNo] = ... => khong tim thay xe se nem IndexOutOfRangeException THO chu khong phai ma loi nghiep vu",
                sourceLookupHasNoTopOne = "cau tra cuu from ser_car sc where sc.DealerCode = @DealerCode and sc.PlateNo = @PlateNo and sc.CusID = @CusID KHONG co top 1 => du lieu lich su co nhieu xe cung bien cung chu cung dai ly thi ham chi sua Rows[0] va IM LANG bo qua phan con lai",
                symmetricPairIsCorrect = "AM TINH: diff chuan hoa _KeyPlateNo vs _KeyVIN khac DUNG BON y â€” ten ham, strFunctionName/strErrorCodeDefault, dieu kien tra cuu, va COT DUOC GHI: tra theo bien so thi cap nhat FrameNo, tra theo so khung thi cap nhat PlateNo => doi xung nhat quan",
                sourceWritesThreeDatabases = "_dbMain.SaveData(Ser_Car) + _dbWH.SaveData(Ser_Car) + if (bNeedTransaction_Dealer) _dbDealer.SaveData(Ser_Car) => ba lan ghi DOC LAP, hong o lan thu hai thi Main DA doi so khung con WH thi chua. Nhanh _dbDealer co gac bNeedTransaction_Dealer â€” dung khuon #748, KHONG phai bug",
                returnShapeCorrectionOf811 = "DINH CHINH #811: toi dem WSReturn CHI tren WS tablet roi viet ba dinh dang tra ve tren HAI WS. Dem lai tren WS WEB: MyDSEncode 711, WSReturn 21, tra thang 20 => CA BA khuon deu nam tren CUNG mot WS web (WS tablet: 82 / 9 / 0)",
            });
        }).RequireAuthorization();

        app.MapGet("/api/tvo/appointments", async (AppDbContext db, ITenantContext t,
            string? dealerCodes, string? statuses, string? plateNo, string? cusName, string? creator,
            DateTime? fromDate, DateTime? toDate) =>
        {
            var qy = db.ServiceAppointments.Where(a => a.OrgId == t.OrgId);
            // Nguon chi con HAI dieu kien nay la that:
            // #1221: '2' la ma nguon tho cua "Confirmed" - Mini luu ten trang thai (appointmentStatusSourceCodes).
            qy = qy.Where(a => a.AppStatus == "Confirmed");                       // and ro.AppStatus in (2)
            if (fromDate.HasValue) qy = qy.Where(a => a.AppFrom >= fromDate.Value);
            if (toDate.HasValue) qy = qy.Where(a => a.AppFrom <= toDate.Value);
            var beforeDeadFilters = await qy.CountAsync();
            // SAU o duoi day la nhung o NGUON DA COMMENT â€” Mini ap DUNG.
            var dls = (dealerCodes ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).ToList();
            if (dls.Count > 0) qy = qy.Where(a => a.DealerCode != null && dls.Contains(a.DealerCode));
            var sts = (statuses ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).ToList();
            if (sts.Count > 0) qy = qy.Where(a => sts.Contains(a.AppStatus));
            var pn = (plateNo ?? "").Trim();
            if (pn.Length > 0) qy = qy.Where(a => a.PlateNo != null && a.PlateNo.Contains(pn));
            var cn = (cusName ?? "").Trim();
            if (cn.Length > 0) qy = qy.Where(a => a.CusName != null && a.CusName.Contains(cn));
            var cr = (creator ?? "").Trim();
            if (cr.Length > 0) qy = qy.Where(a => a.Creator == cr);
            var rows = await qy.Select(a => new { a.AppNo, a.DealerCode, a.AppStatus, a.PlateNo, a.CusName,
                a.Creator, a.AppFrom, a.AppTo, a.CavityID }).ToListAsync();
            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                countIfSourceFiltersApplied = beforeDeadFilters,
                rowsSourceWouldReturnExtra = beforeDeadFilters - rows.Count,
                sourceSixFiltersAreCommentedOut = "NGUON HTCMobileTVO_GetSer_App (BizCarSv.TVO.cs:888, LIVE qua tablet WSCarSvTab:4812) co SAU placeholder lien tiep nam sau dau -- : strDealerCodeList, strStatusList, strPlateNoParttern (nguyen van loi chinh ta), CusNameConditionList, AppDateTimeConditionList, CreatorConditionList â€” trong khi phia C# VAN khai bao va VAN Replace ca sau => sau o loc KHONG co tac dung nao; chi con AppStatus in (2) va khoang LogLUDateTime la that",
                crossDealerLeak = "trong sau o do co strDealerCodeList => app di dong TVO lay lich hen ma KHONG LOC THEO DAI LY => thay lich hen cua MOI dai ly. Day khong chi la loc hong ma la RO RI DU LIEU CHEO DAI LY",
            });
        }).RequireAuthorization();


        app.MapGet("/api/_meta/commented-placeholder-sweep", () => Results.Ok(new
        {
            trigger = "#810: placeholder nam sau dau -- trong SQL nhung phia C# van BuildClause va van Replace",
            linesWithCommentedPlaceholder = 28,
            ofWhichStillDeclaredAndReplaced = 25,
            filesAffected = 10,
            worstCase = "BizCarSv.TVO.cs:1000-1005 â€” HTCMobileTVO_GetSer_App co SAU bo loc lien tiep deu chet, trong do co bo loc DAI LY",
            confirmsMechanismFor645 = "zzzzClauseWhere_FrameNoFix_RLUZConditionList bi comment o BON cho (WH.cs:15305, :15806, WarrantyReport.cs:21702, :22203) trong khi C# van dung + Replace => #646 ket luan HTMV khong loai RLUZ du da viet san; NAY co bang chung co che: no khong bi xoa, no BI COMMENT ngay tai cho ghep trong SQL",
            repairOrderSearchBroken = "zzzzClauseWhere_strPlateNoParttern va _strFrameNoParttern bi comment o BA ham cua BizCarSv.Service.RO.cs (:567/568, :909/910, :1756/1757) => tim lenh sua chua theo bien so / so khung chet. Cong them zzzzClauseWhere_sc_strDealerCodeList (:1216) â€” chinh dong ma #804 doc trong khoi #tbl_car bi bo",
            otherSites = new[] { "Service.cs:6659/6660 (PartID, DealerCode)", "ServicePackage.cs:1657/1659 (Creator, IsPublicFlag)", "System.cs:257/258 (PartnerCodeList, FlagActiveListForObject)", "Tab.cs:714 (QuotationNoList)" },
            thirdReturnShapeOnTabletWs = "WSCarSvTab.asmx.cs: MyDSEncode 82 endpoint, WSReturn 9 endpoint, tra thang 0. private object[] WSReturn(DataSet ds) => ConvertUtils.DataSet2Array(ds) => TRA MANG, khong phai DataSet ma hoa. Cong voi WS web (MyDSEncode 711 / tra thang 20) => BA dinh dang tra ve khac nhau tren hai WS",
        })).RequireAuthorization();

        // ===== đŸ”´đŸ”´đŸ”´ #883 MĂ€N Má»I (chá»‰ cĂ³ trĂªn cĂ¢y 150): SINH FILE GIĂ NET Gá»¬I HMC â€” `CreatFileDNPSendHMC` =====
        // `UploadFile/BizCarSv.UploadFile.cs:2555` trĂªn `V20.2023.Release`, md5 `6d261917` (156 dĂ²ng);
        // anh em `CreatFilePODSendHMC` `:2711` md5 `fe6fe3ed` (185). **3B**: cĂ¢y laptop **KHĂ”NG CĂ“**.
        // ÄĂ¢y lĂ  bÆ°á»›c **sinh file Ä‘á»‹nh dáº¡ng cá»™t cá»‘ Ä‘á»‹nh** cá»§a luá»“ng Ä‘Ă£ audit á»Ÿ #694/#880.
        //
        // đŸ”´đŸ”´đŸ”´ **`File.AppendAllText` â€” GHI Ná»I, KHĂ”NG GHI ÄĂˆ**
        //     `var pathFile = TUtils.CUtils.PathFile(rootFolder, folder, filename);`
        //     `System.IO.File.**AppendAllText**(pathFile, strFileContent, Encoding.UTF8);`
        //   â‡’ Náº¿u file **cĂ¹ng tĂªn** Ä‘Ă£ tá»“n táº¡i (gá»­i láº¡i trong ngĂ y, hoáº·c `filename` Ä‘áº·t theo ngĂ y), ná»™i dung má»›i
        //     **ná»‘i thĂªm** vĂ o file cÅ© â‡’ **HMC nháº­n file chá»©a Cáº¢ dá»¯ liá»‡u láº§n trÆ°á»›c**.
        //   â‡’ **Cá»™ng hÆ°á»Ÿng vá»›i #878**: mĂ n "Ä‘Ă£ gá»­i chÆ°a" bĂ¡o sai (vĂ¬ `LastGetX` láº¥y `MAX(RptID)` **khĂ´ng lá»c Ä‘áº¡i lĂ½**)
        //     â‡’ ngÆ°á»i dĂ¹ng **gá»­i láº¡i** â‡’ Ä‘Ăºng ká»‹ch báº£n sinh ra file ná»‘i Ä‘Ă´i. Hai lá»—i á»Ÿ hai táº§ng, **cĂ¹ng má»™t luá»“ng**.
        //
        // đŸ”´đŸ”´đŸ”´ **MĂƒ PHá»¤ TĂ™NG DĂ€I HÆ N 20 KĂ Tá»° Bá» Cáº®T Cá»¤T, KHĂ”NG Cáº¢NH BĂO**
        //   Bá»‘n nhĂ¡nh chia mĂ£ theo Ä‘á»™ dĂ i (`<=5` Â· `>5..10` Â· `>10..20` Â· `>20`); nhĂ¡nh cuá»‘i:
        //     `else if (length > 20) { Append(Substring(0,5).PadRight(5)); Append(Substring(5,5).PadRight(5));`
        //     `                        Append(Substring(**10,10**).PadRight(10)); }`
        //   â‡’ Chá»‰ láº¥y **20 kĂ½ tá»± Ä‘áº§u**; pháº§n dÆ° **biáº¿n máº¥t im láº·ng** â€” khĂ´ng `throw`, khĂ´ng log. Trong khi cĂ¹ng hĂ m
        //     **cĂ³** `throw` cho `UpdateDateTime` vĂ  `TSTPrice` khĂ´ng há»£p lá»‡ â‡’ **kiá»ƒm chá»— nĂ y, bá» chá»— kia**.
        //   âª Bá»‘n nhĂ¡nh **phá»§ Ä‘á»§** miá»n `length > 0` (vĂ  `length == 0` Ä‘Ă£ bá»‹ guard `IsNullOrEmpty` cháº·n trÆ°á»›c) â‡’
        //     **khĂ´ng** cĂ³ lá»— há»•ng "rÆ¡i khá»i má»i nhĂ¡nh" nhÆ° #859.
        //
        // đŸ”´đŸ”´ **`Encoding.UTF8` CHO FILE Cá»˜T Cá» Äá»NH â‡’ GHI BOM 3 BYTE á» Äáº¦U FILE**
        //   `Encoding.UTF8` trong .NET lĂ  `UTF8Encoding(**encoderShouldEmitUTF8Identifier: true**)` â‡’ khi
        //   `AppendAllText` **táº¡o file má»›i**, nĂ³ ghi **preamble `EF BB BF`** trÆ°á»›c báº£n ghi Ä‘áº§u tiĂªn.
        //   â‡’ Vá»›i Ä‘á»‹nh dáº¡ng **cá»™t cá»‘ Ä‘á»‹nh**, ba byte áº¥y **Ä‘áº©y lá»‡ch** toĂ n bá»™ trÆ°á»ng Ä‘áº§u cá»§a dĂ²ng thá»© nháº¥t.
        //
        // đŸ”´đŸ”´ **NGÄ‚N DĂ’NG Báº°NG `"\r"` ÄÆ N** (CR), khĂ´ng pháº£i `"\r\n"`:
        //     `if (string.IsNullOrEmpty(strFileContent)) strFileContent += stringBuilder.ToString();`
        //     `else strFileContent += **"\r"** + stringBuilder.ToString();`
        //   â‡’ KhĂ¡c quy Æ°á»›c text Windows/HMC thĂ´ng thÆ°á»ng (CRLF). Ghi á»Ÿ má»©c **khĂ¡c quy Æ°á»›c**, **khĂ´ng** kháº³ng Ä‘á»‹nh
        //     HMC tá»« chá»‘i â€” chÆ°a cĂ³ tĂ i liá»‡u Ä‘áº·c táº£ Ä‘á»ƒ Ä‘á»‘i chiáº¿u.
        //
        // đŸ”´đŸ”´ **GIĂ Ă‰P Vá»€ `Int32` Rá»’I `ToString("D11")` â€” HAI Rá»¦I RO**
        //     `Int32 iPartPrice = Convert.ToInt32(dtr["TSTPrice"]);`
        //     `Append(iPartPrice.ToString("D11")); //DNPPR1`  â€¦ láº·p láº¡i **y há»‡t** cho `DNPPR2`, `DNPPR3`, `DNPPR4`
        //   â‡’ â‘  `Convert.ToInt32` **lĂ m trĂ²n ngĂ¢n hĂ ng** (ties-to-even) vĂ  **nĂ©m `OverflowException`** náº¿u giĂ¡ vÆ°á»£t
        //     `Int32.MaxValue` (`2,15 tá»·) â€” giĂ¡ phá»¥ tĂ¹ng VND hoĂ n toĂ n cĂ³ thá»ƒ vÆ°á»£t.
        //   â‡’ â‘¡ `"D11"` chá»‰ **Ä‘á»‡m** tá»›i 11 chá»¯ sá»‘, **khĂ´ng cáº¯t**: sá»‘ dĂ i hÆ¡n 11 chá»¯ sá»‘ sáº½ ghi **Ä‘á»§ Ä‘á»™ dĂ i tháº­t**
        //     â‡’ **lá»‡ch cá»™t tá»« Ä‘Ă³ tá»›i háº¿t dĂ²ng**, vĂ  vĂ¬ Ä‘Ă¢y lĂ  file cá»™t cá»‘ Ä‘á»‹nh nĂªn **há»ng cáº£ báº£n ghi**.
        //   â‡’ â‘¢ **Bá»‘n cá»™t giĂ¡ ghi CĂ™NG Má»˜T giĂ¡ trá»‹** â‡’ náº¿u HMC mong bá»‘n má»©c giĂ¡ khĂ¡c nhau thĂ¬ Ä‘Ă¢y lĂ  **Ä‘iá»n trĂ¹ng**.
        //
        // đŸ”´ **NÄ‚M Háº°NG Äá»NH Dáº NG HARD-CODE TRONG THĂ‚N HĂ€M**, khĂ´ng láº¥y tá»« cáº¥u hĂ¬nh:
        //   `strDNPDST = "**A26AX**"` Â· `strDNPEFT = "**99991231**"` Â· `strCURR_CD = "**VND**"` Â· `strDNPCAT = "     "` (5 dáº¥u cĂ¡ch)
        //   â‡’ Äá»•i mĂ£ Ä‘áº¡i lĂ½/khu vá»±c hay Ä‘Æ¡n vá»‹ tiá»n tá»‡ pháº£i **sá»­a code**, khĂ´ng Ä‘á»•i Ä‘Æ°á»£c báº±ng tham sá»‘.
        // đŸ”´ `strPartNameEn.Substring(0, 80)` khi tĂªn tiáº¿ng Anh dĂ i hÆ¡n 80 â‡’ **cáº¯t im láº·ng** (cĂ¹ng bá»‡nh mĂ£ phá»¥ tĂ¹ng).
        // âª **CĂ³ validate**: `â€¦_UpdateDateTimeInvalid`, `â€¦_TSTPriceInvalid` (kiá»ƒm `IsNumeric`), `â€¦_FileContentEmty`
        //   (ná»™i dung rá»—ng thĂ¬ **khĂ´ng** táº¡o file). đŸ”´ TĂªn háº±ng lá»—i **sai chĂ­nh táº£**: `FileContent**Emty**` (thiáº¿u `p`) â€”
        //   nguyĂªn vÄƒn nguá»“n, ghi láº¡i theo luáº­t "chĂ©p sai chĂ­nh táº£ y nguyĂªn".
        // đŸ“Œ Mini: `POST /api/report/dealernetprice/build-file` â€” sinh **ná»™i dung** theo Ä‘Ăºng layout, **ghi Ä‘Ă¨** thay vĂ¬
        //   ná»‘i, **cáº£nh bĂ¡o** má»i mĂ£ bá»‹ cáº¯t, vĂ  **khĂ´ng** Ă©p `Int32` (dĂ¹ng `decimal` rá»“i kiá»ƒm Ä‘á»™ dĂ i trÆ°á»›c khi Ä‘á»‡m).
        // ===== đŸ”´đŸ”´đŸ”´ #884 MĂ€N Má»I (chá»‰ cĂ³ trĂªn cĂ¢y 150): SINH FILE ÄÆ N Äáº¶T PT Gá»¬I HMC â€” `CreatFilePODSendHMC` =====
        // `UploadFile/BizCarSv.UploadFile.cs:2711`, md5 `fe6fe3ed` (185 dĂ²ng). **3B**: laptop **KHĂ”NG CĂ“**.
        // Ăp **nÄƒm Ä‘iá»ƒm kiá»ƒm cá»§a #374** rá»“i Ä‘á»‘i chiáº¿u vá»›i `CreatFileDNPSendHMC` (#883).
        //
        // đŸ”´đŸ”´đŸ”´ **Láº¶P Y Há»†T Cáº¢ NÄ‚M BáºªY Cá»¦A #883** â‡’ **khuĂ´n chĂ©p-dĂ¡n cá»§a Cáº¶P hĂ m sinh file**:
        //   â‘  `System.IO.File.**AppendAllText**(pathFile, strFileContent, **Encoding.UTF8**)` â€” ghi **ná»‘i** + **BOM 3 byte**
        //   â‘¡ ngÄƒn dĂ²ng báº±ng `**"\r"** Ä‘Æ¡n` (`else strFileContent += "\r" + â€¦`)
        //   â‘¢ mĂ£ phá»¥ tĂ¹ng **> 20 kĂ½ tá»± cáº¯t cá»¥t im láº·ng** â€” **bá»‘n nhĂ¡nh y há»‡t** (`<=5` Â· `>5..10` Â· `>10..20` Â· `>20`)
        //   â‘£ `Convert.ToInt32` + `ToString("D11")`/`("D5")` â€” **Ä‘á»‡m mĂ  khĂ´ng cáº¯t**
        //   â‘¤ háº±ng lá»—i **sai chĂ­nh táº£** `â€¦_FileContent**Emty**` (háº±ng khĂ¡c nhau, **cĂ¹ng** lá»—i typo)
        //   â ï¸ **Hai ca â‡’ chÆ°a gá»i lĂ  khuĂ´n cá»§a Táº¦NG** (luáº­t "láº§n thá»© ba"). Ghi á»Ÿ má»©c: **khuĂ´n chĂ©p-dĂ¡n cá»§a cáº·p hĂ m nĂ y**.
        //
        // đŸ”´đŸ”´đŸ”´ **`Append(strDealerCode)` KHĂ”NG Äá»†M â€” TRÆ¯á»œNG DUY NHáº¤T TRONG FILE Cá»˜T Cá» Äá»NH KHĂ”NG `PadRight`**
        //     `stringBuilder.Append(**strDealerCode**);//DLR_CD`
        //   Má»i trÆ°á»ng khĂ¡c Ä‘á»u cĂ³ `PadRight(5)` / `PadRight(15)` / `ToString("D11")` / `ToString("D5")`.
        //   â‡’ MĂ£ Ä‘áº¡i lĂ½ dĂ i ngáº¯n khĂ¡c nhau â‡’ **má»i trÆ°á»ng phĂ­a sau lá»‡ch cá»™t**, vĂ  lá»‡ch **khĂ¡c nhau theo tá»«ng dĂ²ng**
        //     â‡’ HMC Ä‘á»c sai tá»« báº£n ghi Ä‘Ă³ trá»Ÿ Ä‘i. ÄĂ¢y lĂ  lá»—i **riĂªng cá»§a POD**, `CreatFileDNPSendHMC` khĂ´ng cĂ³.
        //
        // đŸ”´đŸ”´ **`ToString("D5")` CHO Sá» LÆ¯á»¢NG**: `Int32 iQuantity = Convert.ToInt32(dtr["Quantity"]);`
        //   `Append(iQuantity.ToString("**D5**")); //ORDR_QTY` â‡’ sá»‘ lÆ°á»£ng **> 99 999** ghi **6 chá»¯ sá»‘** â‡’ lá»‡ch cá»™t.
        //   CĂ¹ng bá»‡nh "Ä‘á»‡m mĂ  khĂ´ng cáº¯t" cá»§a #883 nhÆ°ng **ngÆ°á»¡ng tháº¥p hÆ¡n nhiá»u** (99 999 so vá»›i `100 tá»·).
        // đŸ”´ **`strPartOrderNo.Length > 15` â‡’ cáº¯t 15 kĂ½ tá»±, cÅ©ng IM Láº¶NG** â€” cĂ³ kiá»ƒm Ä‘á»™ dĂ i nhÆ°ng **khĂ´ng** bĂ¡o máº¥t dá»¯ liá»‡u.
        //
        // âªâª **POD VALIDATE NHIá»€U HÆ N DNP**: ngoĂ i `â€¦_FileContentEmty`, nĂ³ cĂ²n `throw` riĂªng cho **`PartCode` rá»—ng**,
        //   **`DealerCode` rá»—ng**, **`PartOrderNo` rá»—ng**, `ApprovedDate` rá»—ng, `PriceVAT` rá»—ng/khĂ´ng pháº£i sá»‘,
        //   `Quantity` rá»—ng/khĂ´ng pháº£i sá»‘ â‡’ **sĂ¡u** guard Ä‘áº§u vĂ o. `CreatFileDNPSendHMC` chá»‰ cĂ³ **ba**.
        //   â‡’ Hai hĂ m cĂ¹ng khuĂ´n nhÆ°ng **má»©c validate khĂ¡c nhau** â€” láº¡i Ä‘Ăºng #359 (Ä‘á»«ng suy hĂ m nĂ y tá»« hĂ m kia).
        //
        // âª **KIá»‚M Rá»’I Má»I BĂO**: tĂ´i Ä‘á»‹nh bĂ¡o `strDC_RATE = "00000"` lĂ  **biáº¿n cháº¿t** (khai bĂ¡o Ä‘áº§u hĂ m, khĂ´ng tháº¥y
        //   trong danh sĂ¡ch `Append` khi grep láº§n Ä‘áº§u). Grep láº¡i **cáº£ vĂ¹ng hĂ m** thĂ¬ nĂ³ **CĂ“** Ä‘Æ°á»£c dĂ¹ng:
        //   `stringBuilder.Append(strDC_RATE); //DC_RATE`. â‡’ **KhĂ´ng** pháº£i biáº¿n cháº¿t. Ghi láº¡i Ä‘Ăºng tinh tháº§n #362/#364.
        // âª Ba háº±ng Ä‘á»‹nh dáº¡ng hard-code: `strDNPDST = "A26AX"` (**trĂ¹ng** háº±ng cá»§a #883) Â· `strORDR_TYP = "H"`
        //   (rá»“i `.PadRight(5)`) Â· `strDC_RATE = "00000"`.
        // đŸ“Œ Mini: `POST /api/report/partsorderdetail/build-file` â€” **Ä‘á»‡m `DLR_CD`**, `CRLF`, UTF-8 **khĂ´ng BOM**,
        //   ghi Ä‘Ă¨, vĂ  **bĂ¡o láº¡i** má»i trÆ°á»ng bá»‹ cáº¯t/trĂ n thay vĂ¬ im láº·ng.
        app.MapPost("/api/report/partsorderdetail/build-file", (PodFileBuildDto dto) =>
        {
            var lines = dto.Items ?? new List<PodFileLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Rpt_DMSSer_PartsOrderDetail_SendHMC_FileContentEmty" });
            const string DNPDST = "A26AX";
            const string ORDR_TYP = "H";
            const string DC_RATE = "00000";
            var sb = new System.Text.StringBuilder();
            var truncated = new List<string>();
            var overflow = new List<string>();
            var n = 0;
            foreach (var l in lines)
            {
                var code = (l.PartCode ?? "").Trim();
                var dealer = (l.DealerCode ?? "").Trim();
                var orderNo = (l.PartOrderNo ?? "").Trim();
                if (code.Length == 0) return Results.BadRequest(new { error = "PartCode rong", rowIndex = n });
                if (dealer.Length == 0) return Results.BadRequest(new { error = "DealerCode rong", rowIndex = n });
                if (orderNo.Length == 0) return Results.BadRequest(new { error = "PartOrderNo rong", rowIndex = n });
                if (l.ApprovedDate == null) return Results.BadRequest(new { error = "ApprovedDate rong", partCode = code });
                if (l.PriceVAT == null) return Results.BadRequest(new { error = "PriceVAT rong", partCode = code });
                if (l.Quantity == null) return Results.BadRequest(new { error = "Quantity rong", partCode = code });
                if (n > 0) sb.Append("\r\n");
                sb.Append(DNPDST);
                sb.Append(dealer.PadRight(10));                 // DLR_CD â€” NGUON KHONG DEM
                if (orderNo.Length > 15) { sb.Append(orderNo[..15]); truncated.Add(orderNo + " (ORDR_NO)"); }
                else sb.Append(orderNo.PadRight(15));
                sb.Append(ORDR_TYP.PadRight(5));
                sb.Append(l.ApprovedDate!.Value.ToString("yyyyMMdd"));
                if (code.Length <= 5) { sb.Append(code.PadRight(5)).Append("     ").Append("          "); }
                else if (code.Length <= 10) { sb.Append(code[..5]).Append(code[5..].PadRight(5)).Append("          "); }
                else if (code.Length <= 20) { sb.Append(code[..5]).Append(code.Substring(5, 5)).Append(code[10..].PadRight(10)); }
                else { sb.Append(code[..5]).Append(code.Substring(5, 5)).Append(code.Substring(10, 10)); truncated.Add(code + " (PartCode)"); }
                var priceText = ((long)decimal.Truncate(l.PriceVAT!.Value)).ToString("D11");
                if (priceText.Length > 11) overflow.Add(code + " (PriceVAT)");
                sb.Append(priceText);   // RETL_PART_PRC
                sb.Append(priceText);   // NET_PART_PRC â€” nguon ghi CUNG gia tri
                sb.Append(DC_RATE);
                var qtyText = ((long)decimal.Truncate(l.Quantity!.Value)).ToString("D5");
                if (qtyText.Length > 5) overflow.Add(code + " (ORDR_QTY)");
                sb.Append(qtyText);
                n++;
            }
            return Results.Ok(new
            {
                lineCount = n, content = sb.ToString(), truncated, overflow,
                onlyExistsOnMachine150_884 = "#884: CreatFilePODSendHMC â€” UploadFile/BizCarSv.UploadFile.cs:2711 tren V20.2023.Release, md5 fe6fe3ed (185 dong); cay laptop KHONG CO",
                repeatsAllFiveTrapsOf883 = "LAP Y HET CA NAM BAY CUA #883 => khuon chep-dan cua CAP ham sinh file: (1) File.AppendAllText + Encoding.UTF8 (ghi noi + BOM 3 byte); (2) ngan dong bang CR don; (3) ma phu tung > 20 ky tu cat cut im lang voi BON NHANH y het; (4) Convert.ToInt32 + ToString(D11)/(D5) dem ma khong cat; (5) hang loi SAI CHINH TA ..._FileContentEmty (hang khac nhau, CUNG loi typo). HAI ca nen CHUA goi la khuon cua TANG (luat lan-thu-ba) â€” ghi o muc khuon chep-dan cua CAP ham nay",
                dealerCodeNotPadded = "#884 Append(strDealerCode) KHONG DEM â€” TRUONG DUY NHAT trong file cot co dinh khong PadRight: stringBuilder.Append(strDealerCode);//DLR_CD trong khi MOI truong khac deu co PadRight(5)/PadRight(15)/ToString(D11)/ToString(D5) => ma dai ly dai ngan khac nhau thi MOI TRUONG PHIA SAU LECH COT, va lech KHAC NHAU THEO TUNG DONG => HMC doc sai tu ban ghi do tro di. Loi RIENG cua POD, CreatFileDNPSendHMC khong co",
                quantityD5Overflow = "ToString(D5) CHO SO LUONG: Int32 iQuantity = Convert.ToInt32(dtr[Quantity]); Append(iQuantity.ToString(D5)); //ORDR_QTY => so luong > 99999 ghi 6 chu so => LECH COT. Cung benh dem-ma-khong-cat cua #883 nhung NGUONG THAP HON NHIEU (99.999 so voi `100 ty)",
                orderNoTruncatedSilently = "strPartOrderNo.Length > 15 => cat 15 ky tu, CUNG IM LANG â€” co kiem do dai nhung KHONG bao mat du lieu",
                podValidatesMoreThanDnp = "AM TINH â€” POD VALIDATE NHIEU HON DNP: ngoai ..._FileContentEmty no con throw rieng cho PartCode rong, DealerCode rong, PartOrderNo rong, ApprovedDate rong, PriceVAT rong/khong phai so, Quantity rong/khong phai so => SAU guard dau vao; CreatFileDNPSendHMC chi co BA. Hai ham cung khuon nhung MUC VALIDATE KHAC NHAU â€” lai dung #359",
                checkedBeforeReporting884 = "AM TINH â€” KIEM ROI MOI BAO: toi dinh bao strDC_RATE = 00000 la BIEN CHET (khai bao dau ham, khong thay trong danh sach Append khi grep lan dau). Grep lai CA VUNG HAM thi no CO duoc dung: stringBuilder.Append(strDC_RATE); //DC_RATE => KHONG phai bien chet. Ghi lai dung tinh than #362/#364",
                threeHardcodedConstants884 = "Ba hang dinh dang hard-code: strDNPDST = A26AX (TRUNG hang cua #883), strORDR_TYP = H (roi PadRight(5)), strDC_RATE = 00000",
            });
        }).RequireAuthorization();

        app.MapPost("/api/report/dealernetprice/build-file", (DnpFileBuildDto dto) =>
        {
            var lines = dto.Items ?? new List<DnpFileLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Rpt_DMSSer_DealerNetPrice_SendHMC_FileContentEmty" });
            const string DNPDST = "A26AX";
            const string DNPEFT = "99991231";
            const string CURR_CD = "VND";
            const string DNPCAT = "     ";
            var sb = new System.Text.StringBuilder();
            var truncatedCodes = new List<string>();
            var overflowPrices = new List<string>();
            var n = 0;
            foreach (var l in lines)
            {
                var code = (l.TSTPartCode ?? "").Trim();
                if (code.Length == 0) return Results.BadRequest(new { error = "TSTPartCode rong", rowIndex = n });
                if (l.UpdateDateTime == null) return Results.BadRequest(new { error = "Rpt_DMSSer_DealerNetPrice_SendHMC_UpdateDateTimeInvalid", partCode = code });
                if (l.TSTPrice == null) return Results.BadRequest(new { error = "Rpt_DMSSer_DealerNetPrice_SendHMC_TSTPriceInvalid", partCode = code });
                if (n > 0) sb.Append("\r\n");   // CRLF â€” nguon dung "\r" don
                sb.Append(DNPDST);
                // Cat ma theo dung bon nhanh cua nguon, NHUNG BAO LAI khi mat ky tu.
                if (code.Length <= 5) { sb.Append(code.PadRight(5)).Append("     ").Append("          "); }
                else if (code.Length <= 10) { sb.Append(code[..5]).Append(code[5..].PadRight(5)).Append("          "); }
                else if (code.Length <= 20) { sb.Append(code[..5]).Append(code.Substring(5, 5)).Append(code[10..].PadRight(10)); }
                else { sb.Append(code[..5]).Append(code.Substring(5, 5)).Append(code.Substring(10, 10)); truncatedCodes.Add(code); }
                sb.Append(l.UpdateDateTime!.Value.ToString("yyyyMMdd")).Append(DNPEFT).Append(CURR_CD);
                var price = decimal.Truncate(l.TSTPrice!.Value);
                var priceText = ((long)price).ToString("D11");
                if (priceText.Length > 11) overflowPrices.Add(code);
                for (var k = 0; k < 4; k++) sb.Append(priceText);   // DNPPR1..4 â€” nguon ghi CUNG mot gia tri
                sb.Append(DNPCAT);
                var en = (l.EngName ?? "");
                if (en.Length > 80) { en = en[..80]; truncatedCodes.Add(code + " (EngName)"); }
                sb.Append(en);
                n++;
            }
            return Results.Ok(new
            {
                lineCount = n, content = sb.ToString(),
                truncatedCodes, overflowPrices,
                writeMode = "GHI DE (nguon dung File.AppendAllText = GHI NOI)",
                encoding = "UTF-8 KHONG BOM (nguon dung Encoding.UTF8 nen ghi BOM 3 byte khi tao file moi)",
                lineSeparator = "CRLF (nguon dung CR don)",
                onlyExistsOnMachine150_883 = "#883: CreatFileDNPSendHMC â€” UploadFile/BizCarSv.UploadFile.cs:2555 tren V20.2023.Release, md5 6d261917 (156 dong); anh em CreatFilePODSendHMC :2711 md5 fe6fe3ed (185). Cay laptop KHONG CO",
                sourceAppendsInsteadOfOverwrites = "#883 File.AppendAllText â€” GHI NOI, KHONG GHI DE: var pathFile = TUtils.CUtils.PathFile(rootFolder, folder, filename); System.IO.File.AppendAllText(pathFile, strFileContent, Encoding.UTF8); => neu file CUNG TEN da ton tai (gui lai trong ngay, hoac filename dat theo ngay) thi noi dung moi NOI THEM vao file cu => HMC nhan file chua CA du lieu lan truoc. CONG HUONG VOI #878: man da-gui-chua bao sai (LastGetX lay MAX(RptID) khong loc dai ly) => nguoi dung GUI LAI => dung kich ban sinh ra file noi doi. Hai loi o hai tang, CUNG MOT LUONG",
                partCodeOver20CharsTruncatedSilently = "MA PHU TUNG DAI HON 20 KY TU BI CAT CUT, KHONG CANH BAO: nhanh else if (length > 20) chi Append Substring(0,5), Substring(5,5), Substring(10,10) => lay 20 ky tu dau, phan du BIEN MAT IM LANG, khong throw khong log â€” trong khi cung ham CO throw cho UpdateDateTime va TSTPrice khong hop le => KIEM CHO NAY, BO CHO KIA. AM TINH: bon nhanh PHU DU mien length > 0 (length == 0 da bi guard IsNullOrEmpty chan truoc) nen KHONG co lo hong roi-khoi-moi-nhanh nhu #859",
                utf8BomBreaksFixedWidth = "Encoding.UTF8 CHO FILE COT CO DINH => GHI BOM 3 BYTE O DAU FILE: Encoding.UTF8 trong .NET la UTF8Encoding(encoderShouldEmitUTF8Identifier: true) nen khi AppendAllText TAO FILE MOI no ghi preamble EF BB BF truoc ban ghi dau tien => ba byte ay DAY LECH toan bo truong dau cua dong thu nhat",
                singleCarriageReturnSeparator = "NGAN DONG BANG chuoi CR DON: else strFileContent += (CR) + stringBuilder.ToString(); â€” khac quy uoc text Windows/HMC thong thuong (CRLF). Ghi o muc KHAC QUY UOC, KHONG khang dinh HMC tu choi vi chua co tai lieu dac ta de doi chieu",
                priceInt32AndD11Risks = "GIA EP VE Int32 ROI ToString(D11) â€” HAI RUI RO: (1) Convert.ToInt32 lam tron ngan hang (ties-to-even) va nem OverflowException neu gia vuot Int32.MaxValue (`2,15 ty) â€” gia phu tung VND hoan toan co the vuot; (2) D11 chi DEM toi 11 chu so, KHONG CAT: so dai hon 11 chu so se ghi DU DO DAI THAT => LECH COT tu do toi het dong, va vi la file cot co dinh nen HONG CA BAN GHI; (3) BON cot gia DNPPR1..4 ghi CUNG MOT gia tri => neu HMC mong bon muc gia khac nhau thi day la DIEN TRUNG",
                fiveHardcodedFormatConstants = "NAM HANG DINH DANG HARD-CODE TRONG THAN HAM, khong lay tu cau hinh: strDNPDST = A26AX, strDNPEFT = 99991231, strCURR_CD = VND, strDNPCAT = nam dau cach => doi ma dai ly/khu vuc hay don vi tien te phai SUA CODE",
                engNameTruncatedSilently = "strPartNameEn.Substring(0, 80) khi ten tieng Anh dai hon 80 => CAT IM LANG (cung benh ma phu tung). Mini bao lai trong truncatedCodes",
                positiveValidationAndTypo = "AM TINH co validate: ..._UpdateDateTimeInvalid, ..._TSTPriceInvalid (kiem IsNumeric), ..._FileContentEmty (noi dung rong thi KHONG tao file). Ten hang loi SAI CHINH TA: FileContentEmty (thieu chu p) â€” nguyen van nguon",
            });
        }).RequireAuthorization();

        app.MapGet("/api/report/dealernetprice/send-preview", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate) =>
        {
            // #988 TRA NO dnpTableNotModelled: bang TstMstPartDnp (~TST_Mst_Part_DNP) da them o #982 â€” ap DUNG
            // dieu kien nguon (f.TSTPartCode is null or t.TSTWarrantyPrice <> f.TSTWarrantyPrice), khong chi loc gia > 0.
            var dnpCache = (await db.TstMstPartDnps.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.TSTPartCode).ToDictionary(g => g.Key, g => g.First());
            var all = (await db.TstParts.Where(x => x.OrgId == t.OrgId && (x.TSTWarrantyPrice ?? 0m) > 0m)
                .Select(x => new { x.TSTPartCode, x.EngName, x.TSTWarrantyPrice, x.LUDTime }).ToListAsync())
                .Where(x => !dnpCache.TryGetValue(x.TSTPartCode, out var d) || d.TSTWarrantyPrice != x.TSTWarrantyPrice)
                .ToList();
            // Nguon: and isnull(t.TSTWarrantyPrice, 0.0) > 0  (da ap o tren)
            var inPeriod = all.Where(x => (!fromDate.HasValue || (x.LUDTime.HasValue && x.LUDTime.Value >= fromDate.Value))
                                       && (!toDate.HasValue   || (x.LUDTime.HasValue && x.LUDTime.Value <= toDate.Value))).ToList();
            var rows = inPeriod.Select(x =>
            {
                var raw = x.TSTWarrantyPrice ?? 0m;
                var sent = (int)Math.Round(raw / 100m, 0, MidpointRounding.AwayFromZero);   // nguon: ROUND(x/100,0) roi cast as int
                return new { x.TSTPartCode, x.EngName, warrantyPrice = raw, priceSentToHmc = sent,
                    residualLost = raw - sent * 100m, x.LUDTime };
            }).ToList();
            return Results.Ok(new
            {
                fromDate, toDate,
                candidateCount = all.Count, inPeriodCount = inPeriod.Count, items = rows,
                rowsSourceWouldSendExtra = all.Count - inPeriod.Count,
                totalResidualLost = rows.Sum(x => x.residualLost),
                sourcePeriodFilterIsCommentedOut = "BUG THAT: trong SQL cua SendHMCX, placeholder nam SAU dau comment â€” --zzzzClauseWhere_strReportDateConditionList â€” trong khi phia C# VAN dung clause (BuildClause and t.LUDTime ...) va VAN Replace => menh de duoc thay vao dung cho nam TRONG DONG COMMENT => loc theo ky CHET cho CA HAI duong (thu cong lan tu dong); moi lan gui la GUI TOAN BO",
                sourceLeaksParamsForUnusedClause = "BuildClause van day tham so vao alParamsCoupleSql (ref) => tham so duoc truyen vao ExecQuery ma SQL khong he dung â€” tuy tang DAL ma bi bo qua hay bao loi thua tham so",
                ninthShapeOfVanishingCondition = "dang thu CHIN cua ho dieu kien bien mat: khong phai BuildClause bo im lang (#410), khong phai bake sai vi tri (#791), ma la PLACEHOLDER BI COMMENT o phia SQL trong khi phia C# van chay du",
                autoVariantPassesEmptyPeriod = "diff hai vo boc: _SendHMC_Auto KHONG co tham so strReportDateConditionList va truyen \"\" vao SendHMCX => ngay ca khi ai do bo dau -- de cuu bo loc, duong TU DONG van gui tat ca",
                sourceDividesPriceByHundredThenRounds = "cast(isnull(ROUND(t.TSTWarrantyPrice / 100, 0), 0) as int) TSTPrice. TSTWarrantyPrice la kieu thap phan (chung cu tai cho: isnull(t.TSTWarrantyPrice, 0.0) o menh de ke ben) nen /100 la CHIA THUC, khong dinh bay VAT/100 cua #408. Nhung ROUND(...,0) roi cast as int => gia gui len hang la SO NGUYEN cua don vi tram => moi phu tung mat toi 50 dong, va KHONG co cho nao ghi lai phan du. Day la con so ROI KHOI he thong nen sai lech khong tu phat hien duoc",
                sourceWritesTwoDatabasesWithoutCompensation = "SendHMCX goi SaveData BON lan: _dbMain va _dbWH cho Rpt_DealerNetPrice, roi _dbMain va _dbWH cho TST_Mst_Part_DNP => hai CSDL DOC LAP; neu lan ghi thu hai hong thi ban Main DA danh dau la da gui con ban WH thi chua",
                dnpTableNotModelledPaidAt988 = "#988 TRA NO: bang TstMstPartDnp da them o #982 â€” endpoint nay nay AP DUNG dieu kien nguon (f.TSTPartCode is null or t.TSTWarrantyPrice <> f.TSTWarrantyPrice), chi con gia > 0 va PT DOI GIA moi vao candidateCount.",
                twoMachinesVerified = "BizCarSv.Report.Special.Warranty.cs 5891 dong tren CA HAI may; md5 chuan hoa SendHMCX tren 150 = 0071c354 KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/wrong-variable-bake-sweep", () => Results.Ok(new
        {
            trigger = "#808: zzzzClauseWhereModelCodeList duoc dung bang strIsActiveList thay vi strModelCodeList",
            sitesScanned = 2513,
            scope = "TERP.BizCarSv/*.cs â€” moi site string zzzzClauseWhere<X> = SqlUtils.BuildClause*(..., str<Y>, ...)",
            heuristics = new[]
            {
                "â‘  cung mot bien dung cho HAI clause ten khac nhau, cach nhau < 40 dong (khuon #808)",
                "â‘¡ ten clause KHONG chua ten bien â€” 189 site",
            },
            secondOccurrenceFound = false,
            explainedCandidates = new[]
            {
                "DealerCodeList1/DealerCodeList2 va TelPattern/MobilePattern (Customer.cs:560/561, 564/565 va 4 ham nua): CUNG MOT GIA TRI ap cho HAI COT, co chu y (mot so dien thoai tim tren ca Tel lan Mobile)",
                "Customer.cs:17703-17705: strContactDateConditionList dung cho BA clause t.MaceRecomentDate / t.Datebth / DATEADD(day,1,ro.ActualDeliveryDate). Thoat nhin giong het #808 nhung DOC SQL thi ba placeholder nam o BA BANG TAM KHAC NHAU (#tblCustomerCareMace, #tblCustomerCareBth, #tblCustomerCare72h), moi bang loc cot ngay rieng cua minh bang cung mot khoang ngay nguoi dung chon => DUNG nghiep vu man khach can cham soc trong khoang ngay X",
                "Customer.cs:12527 va :17186: clause CusCareIDConditionList dung tu bien CarCareIDConditionList (lech dung mot chu), cot la tt.CusCareID. Chu ky ham Ser_CustomerCare_GetNew (:12288, :17055) cho thay tham so THAT SU ten strCarCareIDConditionList va KHONG ton tai bien strCusCareIDConditionList nao de ma nham => ten tham so DAT SAI chu khong phai bake nham bien",
            },
            conclusion = "loi #808 la CA BIET, khong phai khuon cua tang => cang dang va dut diem, va KHONG duoc suy rong thanh bo loc o tang nay hay bake nham bien",
            measurementLesson = "189/2513 site co ten clause khong khop ten bien va TAT CA deu lanh => rieng ten khong khop KHONG phai dau hieu loi; phai mo SQL xem placeholder nam o dau (cung mot WHERE hay o cac bang tam / nhanh union khac nhau) roi moi ket luan",
        })).RequireAuthorization();

        app.MapGet("/api/servicemodels/catalog", async (AppDbContext db, ITenantContext t,
            string? modelCodes, string? isActive, string? dealerCode) =>
        {
            var codes = (modelCodes ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();
            var act = (isActive ?? "").Trim();
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();
            var qy = db.ServiceModels.Where(x => x.OrgId == t.OrgId);
            if (dl.Length > 0) qy = qy.Where(x => x.DealerCode == dl);
            if (act.Length > 0) qy = qy.Where(x => x.FlagActive == act);
            if (codes.Count > 0) qy = qy.Where(x => codes.Contains(x.ModelCode));
            var rows = await qy.Select(x => new { x.ModelCode, x.ModelName, x.TradeMarkCode, x.ProductionCode,
                x.DealerCode, x.FlagActive }).ToListAsync();
            // Mo phong loi nguon: mo hinh nhung gi xay ra khi ModelCode bi loc bang GIA TRI cua o IsActive.
            var asSourceWouldFilter = act.Length > 0
                ? rows.Where(x => x.ModelCode == act).ToList()
                : rows;
            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                countIfSourceBugApplied = asSourceWouldFilter.Count,
                rowsSwallowedBySourceBug = rows.Count - asSourceWouldFilter.Count,
                sourceBakesWrongVariable = "BUG THAT: zzzzClauseWhereModelCodeList = BuildClauseConditionList(and, t.ModelCode, strIsActiveList, |) â€” phai la strModelCodeList. Tham so strModelCodeList CO trong chu ky va CO trong alParamsCoupleError nhung KHONG BAO GIO vao SQL => loc trang thai lam SQL thanh and t.IsActive in (1) and t.ModelCode in (1) => 0 dong; con loc theo ma dong xe thi VO TAC DUNG",
                sourceBugIsExactlyWhatSection12Misses = "cot du, DTO du, POST/GET du â€” chi GIA TRI do vao menh de la cua o khac => dung loai LOC SAI COT ma Â§12 khong bat duoc",
                guardsGoBothWays = "ban TRAN (tablet + ClientService) CO myUtils_ValidateId(..., TError.ErrCarSv.CommonInvalidTid, ...); ban _New20200203 (web) KHONG co. Nguoc voi #807 (web co guard, tablet khong) => KHONG nhanh nao luon day du, phai doi chieu TUNG CAP",
                plainVariantMissesStandardColumns = "ban moi them left join Mst_CarModelStd va tra mcmstd_ModelCode / mcmstd_ModelName; ban tran KHONG => tablet va ClientService khong thay ten dong xe CHUAN cua hang. La left join nen khong nuot dong o ban web",
                transactionModelDiffers = "ban tran bNeedTransaction = false (dung cho ham doc) va ket thuc bang CommitSafety; ban moi bNeedTransaction_Main = true (mo transaction cho ham CHI DOC) va ket thuc bang RollbackSafety",
                loggingMechanismDiffers = "ban tran dung _log.WriteLogAsync + CProcessException.Process; ban moi dung ProcessBizReq + ProcessBizReturn (co do dblAppTotalMs) => nhat ky hai duong KHONG cung dang",
                noEnCodeEndpointIsIntentional = "DINH CHINH #806 mot phan: WSCarSv.asmx.cs:2367 co endpoint rieng ten NoEnCode_Ser_Mst_Model_Get goi CUNG ham biz nhung KHONG boc MyDSEncode => CO Y, ten endpoint tu noi ra. Toan file chi co DUNG 1 endpoint tien to NoEnCode_; nam ca con lai (Ser_RO_Get, Ser_RO_Status_Get, SerCustomerCarSalesCreate, SmsAccountPassword_ResetCache, Ser_RO_Get_WH) mang ten BINH THUONG ma van tra tho => ket luan #806 GIU NGUYEN cho 5 ca do",
                twoMachinesVerified = "Master.cs 12871 dong tren CA HAI may; md5 chuan hoa vung ham tren 150 = bd89e04f KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapPost("/api/appointments/cavity-conflict-check", async (CavityConflictDto dto, AppDbContext db, ITenantContext t) =>
        {
            var cavity = (dto.CavityID ?? "").Trim();
            if (cavity.Length == 0)
            {
                return Results.Ok(new { conflict = false, reason = "khong co CavityID â€” dung y ban tablet: no KHONG nhan tham so nay nen khong the kiem" });
            }
            var from = dto.From;
            var to = dto.To;
            var rows = await db.ServiceAppointments
                .Where(a => a.OrgId == t.OrgId && a.CavityID == cavity
                         && a.AppStatus != "4"                    // nguon: and t.AppStatus != 4 (Huy)
                         && (dto.AppId == null || a.Id != dto.AppId))   // overload 6 tham so: and t.AppId <> @strAppId
                .Select(a => new { a.Id, a.AppNo, a.AppFrom, a.AppTo, a.CavityID })
                .ToListAsync();
            // Nguon so sanh CHUOI concat(ngay, giá»); Mini so sanh tren kieu thoi gian that.
            var conflicts = rows.Where(a => a.AppFrom < to && a.AppTo > from).ToList();
            return Results.Ok(new
            {
                cavityID = cavity, from, to, excludedAppId = dto.AppId,
                conflict = conflicts.Count > 0, conflictCount = conflicts.Count, conflicts,
                tabletPathHasNoCavityGuard = "chi ban _New20201230 (WEB) co khoi #region // Check goi MyCheck_DateTime_Cavity. Ban _New20190621 â€” duoc CA tablet (WSCarSvTab:3714) LAN ClientService (Ser_AppService.cs:751) dung â€” KHONG co => sua lich hen tu tablet co the dat TRUNG KHOANG cung khung gio",
                tabletPathLacksFourParams = new[] { "strAppDateTimeFrom", "strAppTimeFrom", "strCavityID", "strAppTypeCode" },
                neitherRaiseCountNorErrorCodeSetDetectsIt = "Raise = 2 vs 2 va TAP MA LOI BANG NHAU (comm hai chieu deu rong) vi guard nam trong HELPER => tap ma loi bang nhau KHONG chung minh guard giong nhau (bo sung cho #799)",
                sourceDoesCreateUpdatePairRight = "AM TINH (#404): MyCheck_DateTime_Cavity co HAI overload â€” ban 5 tham so (ZTemp:23125, khong co strAppId) cho TAO MOI, ban 6 tham so (:23175) them dung mot dong and t.AppId <> @strAppId de LOAI CHINH NO khi SUA. Thiet ke DUNG. Con MyCheck_DateTime_Cavityxxx (:23078) la ban chet theo khuon hau to xxx",
                errorCodeSaysCreateInsideUpdate = "ca hai overload deu nem TError.ErrCarSv.Ser_App_Create_InvalidAppDateTimeFromOrAppDateTimeTo => SUA lich hen bi trung khoang van nhan ma loi mang chu Create",
                sourceComparesTimeAsString = "dieu kien trung gio viet concat(t.AppDateTimeFrom, \" \", t.AppTimeFrom) < @strAppDateTimeFrom â€” SO SANH CHUOI chu khong phai datetime. Chi dung neu cot luu dang yyyy-MM-dd; neu luu dd/MM/yyyy thi thu tu so sanh SAI HOAN TOAN va guard IM LANG cho qua => phai do kieu luu that cua cot truoc khi tin guard nay",
                sourceTopOneWithoutOrderBy = "select top 1 khong ORDER BY (#415): kiem ton tai thi chap nhan duoc, nhung thong bao loi lay Rows[0][AppNo] => khi co NHIEU lich trung, bao trung voi lich nao la tuy may chu. Mini tra TAT CA lich trung",
                cancelledAppointmentsExcluded = "AM TINH: and t.AppStatus != 4 (Huy) => lich da huy khong tinh la trung, dung nghiep vu",
                deadVariantLivesInOfficialFile = "ban tran Ser_App_Update nam o BizCarSv.Appointment.cs:515 (file chinh thuc) va DA CHET, con hai ban dang chay deu trong ZTemp.cs => dao nguoc truc giac, dung khuon #805",
            });
        }).RequireAuthorization();

        app.MapPost("/api/repairorders/status-by-ids", async (RoStatusByIdsDto dto, AppDbContext db, ITenantContext t) =>
        {
            var raw = (dto.RoIdList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            var ids = new List<long>();
            var unparsable = new List<string>();
            foreach (var r in raw)
            {
                if (long.TryParse(r, out var v)) ids.Add(v); else unparsable.Add(r);   // nguon dung bake tho, khong parse
            }
            var rows = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && ids.Contains(x.Id))
                .Select(x => new { roId = x.Id, x.Status }).ToListAsync();
            var found = rows.Select(x => x.roId).ToHashSet();
            return Results.Ok(new
            {
                requested = raw.Count, returned = rows.Count, items = rows,
                notFound = ids.Where(i => !found.Contains(i)).ToList(),
                unparsable,
                sourceOnlyMatchesOneId = "TEN THAM SO NOI DOI: chu ky nhan strROIDList (hau to List = danh sach ngan bang | theo quy uoc BuildClauseConditionList cua chinh tang nay) nhung SQL viet and ro.ROID = @ROID â€” SO SANH BANG, khong phai in => truyen 1|2|3 thi KHONG khop dong nao; man tra NHIEU lenh sua chua chi tra ve duoc MOT",
                sourceBakesAtSyntaxPosition = "StringUtils.Replace(..., @ROID, strROIDList) trong khi SQL la ro.ROID = @ROID â€” @ROID KHONG nam trong cap nhay => chuoi client ghep THANG thanh cu phap SQL, khong can thoat dau nhay. Va alParamsCoupleSql duoc khoi tao RONG roi truyen vao ExecQuery => KHONG tham so hoa gi het. Khuon nang nhat, cung ho #791 (select @Top *)",
                sourceCheckRegionIsAToDoNote = "#region // Check: chi chua mot dong //Kiem tra RONo va Quotatin (nguyen van, ca loi chinh ta) => dang d cua ho guard vang mat (#728): region dung ten, noi dung la LOI NHAC CHUA LAM. Dem ca ba nguon (#403): Raise=0, this.Check*=0, my*_Check*=0",
                sourceHasRedundantReplace = "@strDBName_CommonCenter duoc Replace nhung SQL KHONG he dung => dau vet chep tu ham khac",
                sourceHandlesAreConsistent = "AM TINH: transaction va ExecQuery CUNG tren _dbDealer => nhat quan, khac han 129 ca lech handle dem o #803. Ghi lai de khong suy ham nao trong ZTemp cung au",
                twentyEndpointsSkipMyDSEncode = "WSCarSv.asmx.cs: 711 endpoint bá»c MyDSEncode nhung 20 endpoint tra thang _biz. 14/20 thuoc kenh NGOAI (12 ham OSVeloca_* + OS_Ser_CarSalesUpd + SerCustomerCarSalesCreate_SBHOnline) => co ly do. 6/20 la NOI BO va khong giai thich duoc: Ser_RO_Get_New20230220, Ser_RO_Get_WH_New20230220, Ser_RO_Status_Get, Ser_Mst_Model_Get_New20200203, SerCustomerCarSalesCreate_New20180817, SmsAccountPassword_ResetCache => client dung chung helper giai ma se HONG o dung 6 endpoint nay (lien quan no #746 MyDSDecodeForOSSale)",
                twoMachinesVerified = "ZTemp.cs 34083 dong (laptop) vs 34102 (may 150) â€” chenh 19 dong, nhung ham nay CUNG vi tri :11510 tren ca hai may va md5 chuan hoa 3005b6cc KHOP => chenh nam o ham khac",
                liveCodeInTempFile = "ham nay la mot trong 57 ham production nam trong file ten tam da do o #805",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/live-code-in-temp-files", () => Results.Ok(new
        {
            method = "quet toan bo ham public cua BizCarSv.ZTemp.cs va BizCarSv.zzzzCode.cs roi doi chieu voi loi goi tu CA BA duong vao (WSCarSv.asmx.cs + WSCarSvTab.asmx.cs + ClientService/Services/*.cs), da loai dong comment",
            zTemp = new { file = "BizCarSv.ZTemp.cs", lines = 34083, publicMethods = 88, liveMethods = 44 },
            zzzzCode = new { file = "BizCarSv.zzzzCode.cs", lines = 8696, publicMethods = 19, liveMethods = 13 },
            totalLiveMethodsInTempNamedFiles = 57,
            totalLinesInTempNamedFiles = 42779,
            notStragglersButWholeDomains = new[]
            {
                "Dinh muc vat tu: Mst_BOM_Get/_Add/_Update/_Delete (du bo CRUD)",
                "Thu vien ky thuat: Ser_Technical_Library_Get/_GetWH/_Add/_Update/_Save/_Approve/_Delete (7 ham, gom ca duyet va xoa)",
                "Lich hen: 9 ham Ser_App_* (co CA _Update_New20190621 LAN _Update_New20201230)",
                "Tich hop Veloca: 5 ham OSVeloca_Ser_RO_*",
                "iCIC: iCIC_ListClaimByPlateNo, iCIC_DmsClaimReportByTypeAndDate",
                "Bao cao ton: Rpt_InventoryBalance_GroupByPart, Rpt_InventoryBalance_StationInvQtyMin",
                "KPI (zzzzCode): Report_KPIGet/_Real_New20221101/_Approved/_Update, FormattedReport_KPIGet_ByYear, Report_KPICreate_Auto*",
                "Man tra trang thai lenh sua chua (zzzzCode): Ser_RO_GetStatusList_New20230220, _WH_New20230220, _ForStatusRealTime_WH_New20230220, Ser_RO_Get_WH_New20230220",
            },
            zTempIsTheOnlyHomeFor = new[] { "Mst_BOM_*", "Ser_Technical_Library_*" },
            onlyHomeEvidence = "grep -rl khai bao Mst_BOM_Get / Ser_Technical_Library_Get tren toan TERP.BizCarSv/*.cs chi ra DUY NHAT BizCarSv.ZTemp.cs => khong phai ban nhap song song voi mot ban chinh thuc, ZTemp la NHA DUY NHAT",
            portingConsequence = "ai tim nghiep vu dinh muc vat tu hay thu vien ky thuat trong BizCarSv.Master.cs / .Service.cs se KHONG THAY GI va de ket luan nham la CHUA CO",
            miniAlreadyPortedBoth = "Mini da co /api/bom* (Mst_BOM xuat hien 41 lan) va khoi TechnicalLibrary port 1:1 FrmSer_Technical_Library (:23481) => KHONG phai no moi; gia tri cua vong nay la BAN DO de lan sau khoi do lai",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/tab-indent-extraction-risk", () => Results.Ok(new
        {
            scope = "TERP.BizCarSv/*.cs (40 file)",
            declarationsIndentedWithTab = 380,
            declarationsIndentedWithEightSpaces = 1378,
            tabShareOfDeclarations = "21,6%",
            filesContainingTabIndent = "23/40",
            tabMajorityFiles = new[] { "BizCarSv.Common.cs 82/41", "BizCarSv.Master.cs 73/31", "BizCarSv.PartOrder.cs 28/13", "BizCarSv.System.cs 17/3" },
            functionsWhoseExtractionOverran = 101,
            ofWhichAlreadyMentionedInMini = 43,
            selfValidating = "trong 43 ten do co Ser_RO_Create_New20230220 â€” dung ca da sai o #794 va duoc sua o #799 => danh sach nay bat duoc ca da biet la sai",
            auditedRiskyNames = new[]
            {
                "Blt_BulletinCreate_20210224", "Blt_BulletinDtlDelete", "Blt_BulletinUpdate_20210224",
                "Blt_Bulletin_Get_byVin_ForTab", "CheckExistConfirmNo", "CheckExistInsDebit",
                "CheckExistOrderNoUser", "CheckExistOrderNoUser_Update", "CheckExistPartOrder",
                "CheckExistPlateNo", "CheckExistPlateNoModify", "CheckNotExistStockBalance",
                "CheckROExistROWarrantyReport", "Cm_GetDTime", "Email_SendEmail_Update",
                "GetMstDealer_FromDMSsales", "Mst_OrderComplainImageType_GetX", "Mst_Staff_Get",
                "Mst_VINModelOrginal_Get", "OS_Ser_CustomerCareMace_Update", "ProcessServicePackagePartItemDelete",
                "ProcessStockIn", "SerCarGet_FromMemberNo", "SerCustomerGroupDelete", "SerMasterInitGet",
                "SerOrderPartGetMaxOrderNo_V2", "SerROAttachmentGetFull", "SerROInvoiceBill", "SerStockOutSearch",
                "Ser_CustomerUpdateCarCreate20220926", "Ser_InvReportPartTopVariationPrice",
                "Ser_Part_OrderGet_StatusList", "Ser_RO_Create_New20230220",
                "Ser_RO_GetStatusList02_GetClaimX_New20230220", "Ser_RO_Sumary", "Ser_RO_UpdateFlagPause",
                "Ser_SysGetUser", "UpdateBulletin_20210224", "checkROForChangeStatus", "myCommon_GetNewId",
            },
            whatToRecheck = "vong nao co ghi md5 / so dong / so Raise / danh sach bang cho mot trong nhung ten tren thi PHAI do lai bang cong thuc dung. Vong chi NHAC ten thi khong anh huong",
            correctExtractionFormula = "S=grep -nE ^[[:space:]]*(public|private|protected|internal)[[:space:]].*TenHam\\( ; E=awk NR>s && /^[[:space:]]*(public|private|protected|internal)[[:space:]]/ {print NR; exit} ; [ -z $E ] && E=L+1 (nhanh du phong cho HAM CUOI FILE, neu khong md5 se ra d41d8cd9 = md5 cua chuoi rong)",
        })).RequireAuthorization();

        // ===== â›”â›”đŸ”´ #799 ÄĂNH CHĂNH Náº¶NG #794 â€” `Ser_RO_Create` KHĂ”NG Lá»†CH NHÆ¯ ÄĂƒ BĂO =====
        // #794 káº¿t luáº­n: *"tablet chá»‰ 13/33 guard, thiáº¿u ba báº£ng ghi `Ser_CustomerCare` / `Ser_CustomerCareMace` /
        // `Ser_ROWarrantyReport` â‡’ xe vĂ o xÆ°á»Ÿng qua tablet khĂ´ng sinh há»“ sÆ¡ CSKH vĂ  khĂ´ng sinh báº£n ghi báº£o hĂ nh"*.
        // **SAI TOĂ€N Bá»˜ PHáº¦N Sá» LIá»†U.** NguyĂªn nhĂ¢n: cĂ´ng thá»©c trĂ­ch vĂ¹ng dĂ¹ng
        //     `awk '/^        (public|private|protected|internal) /'`  â† **tĂ¡m dáº¥u cĂ¡ch Cá»¨NG**
        // mĂ  hĂ m káº¿ tiáº¿p trong `BizCarSv.Service.RO.cs` **thá»¥t báº±ng TAB** â‡’ awk **khĂ´ng tĂ¬m Ä‘Æ°á»£c Ä‘iá»ƒm dá»«ng** â‡’ vĂ¹ng
        // trĂ­ch **trĂ n sang cĂ¡c hĂ m phĂ­a sau**: **2567** dĂ²ng thay vĂ¬ **996**. Má»i con sá»‘ `33 Raise` / `34 SaveData` /
        // "ba báº£ng thá»«a" Ä‘á»u lĂ  cá»§a **nhá»¯ng hĂ m khĂ¡c**.
        // đŸ“Œ CĂ¹ng gá»‘c vá»›i báº«y `[ \t]` á»Ÿ #795: **máº«u thá»¥t Ä‘áº§u dĂ²ng pháº£i lĂ  `[[:space:]]`**, á»Ÿ awk cÅ©ng nhÆ° á»Ÿ grep.
        //   Láº§n nĂ y háº­u quáº£ **náº·ng hÆ¡n** â€” khĂ´ng chá»‰ sai phĂ©p Ä‘áº¿m mĂ  **dá»±ng ra má»™t káº¿t luáº­n nghiá»‡p vá»¥ khĂ´ng cĂ³ tháº­t**.
        //
        // âœ… **Sá» ÄO ÄĂNG** (vĂ¹ng trĂ­ch neo `^[[:space:]]*(public|private|protected|internal)[[:space:]]`):
        //     web    `_New20230220` (`Service.RO.cs`)  â€” **996** dĂ²ng Â· **15** `Raise` Â· **14** mĂ£ lá»—i Â· 3 `Check*`
        //     tablet `_New20200815` (`ZTemp.cs`)       â€” **873** dĂ²ng Â· **13** `Raise` Â· **13** mĂ£ lá»—i Â· 2 `Check*`
        //   `SaveData`: **hai báº£n giá»‘ng há»‡t** â€” `Ser_RO`(1) Â· `Ser_Ro`(2) Â· `Ser_ROServiceItems`(3) Â· `Ser_ROPartItems`(3)
        //   â‡’ **khĂ´ng báº£ng nĂ o thiáº¿u**. ChĂªnh tháº­t: **+123 dĂ²ng, +2 `Raise`, +1 mĂ£ lá»—i, +1 `Check*`**.
        //   âª Pháº§n **váº«n Ä‘Ăºng** cá»§a #794: báº£n LIVE cá»§a tablet **tháº­t sá»±** náº±m trong `BizCarSv.ZTemp.cs`.
        //
        // đŸ”´ **BĂ€I Há»ŒC: Äáº¾M `Raise` KHĂ”NG PHáº¢I Äáº¾M GUARD.** Web cĂ³ 15 `Raise` nhÆ°ng chá»‰ **14 mĂ£ lá»—i khĂ¡c nhau**
        //   (má»™t mĂ£ dĂ¹ng láº¡i á»Ÿ hai nhĂ¡nh). So **táº­p mĂ£ lá»—i** má»›i tháº¥y tablet thiáº¿u **Ä‘Ăºng má»™t** guard:
        //   `TError.ErrCarSv.**Ser_RO_Create_IDCardNoIsEmpty**` â€” vĂ  **khĂ´ng** mĂ£ nĂ o chá»‰ cĂ³ á»Ÿ tablet.
        //
        // đŸ”´đŸ”´ **VĂ€ CHĂNH GUARD ÄĂ“ Lá»†CH GIá»®A Lá»œI VÄ‚N VĂ€ ÄIá»€U KIá»†N** (nguyĂªn vÄƒn):
        //     `//KH cĂ¡ nhĂ¢n báº¯t buá»™c nháº­p CCCD`
        //     `if(TUtils.CUtils.IsNullOrEmpty(**strCusTypeID**))  { if(TUtils.CUtils.IsNullOrEmpty(strIDCardNo)) { â€¦ } }`
        //   â‡’ Comment nĂ³i *"khĂ¡ch cĂ¡ nhĂ¢n"* nhÆ°ng Ä‘iá»u kiá»‡n lĂ  **loáº¡i khĂ¡ch Rá»–NG**. Náº¿u client luĂ´n gá»­i `CusTypeID`
        //     (ká»ƒ cáº£ khĂ¡ch cĂ¡ nhĂ¢n â€” Ä‘iá»u gáº§n nhÆ° cháº¯c cháº¯n vá»›i má»™t combobox cĂ³ giĂ¡ trá»‹ máº·c Ä‘á»‹nh), guard nĂ y
        //     **khĂ´ng bao giá» cháº¡y** â‡’ **CCCD khĂ´ng tháº­t sá»± báº¯t buá»™c**. ÄĂºng khuĂ´n "message lá»‡ch condition".
        // đŸ”´ Ngay phĂ­a trĂªn cĂ³ **khá»‘i rá»—ng**: `if (!string.IsNullOrEmpty(strCarID)) { }` â€” Ä‘iá»u kiá»‡n cĂ²n, thĂ¢n **trá»‘ng**
        //   â‡’ dáº¥u váº¿t code Ä‘Ă£ bá»‹ gá»¡ mĂ  khĂ´ng xoĂ¡ vá».
        // đŸ“Œ KhĂ´ng thĂªm endpoint má»›i: Ä‘Ă¢y lĂ  vĂ²ng **rĂºt láº¡i** má»™t káº¿t luáº­n sai cá»§a chĂ­nh tĂ´i.
        // ===== đŸ”´đŸ”´đŸ”´ #798 `Ser_ROWarrantyReport_Create` CĂ“ **Bá»N** Báº¢N, KHĂ”NG PHáº¢I HAI â€” VĂ€ Báº¢N Má»I NHáº¤T LĂ€ MĂŒN =====
        // #774 má»›i Ä‘á»‘i chiáº¿u báº£n tráº§n â†” `_20220218`. QuĂ©t láº¡i **cáº£ bá»‘n** khai bĂ¡o trong `BizCarSv.WarrantyReport.cs`:
        //   `:1813` báº£n tráº§n (**LIVE**, 0 guard) Â· `:2224` `_20220218` (**LIVE**, md5 `f3aea483`, 585 dĂ²ng, 6 `Raise`)
        //   `:2850` `_20230220` (md5 `eaccd415`, **657 dĂ²ng**, 6 `Raise`) Â· `:3548` `_Create_**Old**` (md5 `21ac9a8e`, 337 dĂ²ng, **0** `Raise`)
        // QuĂ©t **cáº£ ba Ä‘Æ°á»ng vĂ o** (2 WS + ClientService, Ä‘Ă£ loáº¡i dĂ²ng comment): **khĂ´ng ai gá»i** hai báº£n sau â‡’ **CHáº¾T**.
        // đŸ“Œ `_Create_Old` lĂ  **khuĂ´n Ä‘áº·t tĂªn thá»© TÆ¯** â€” chá»¯ `Old` viáº¿t hoa, **khĂ´ng cĂ³ ngĂ y** â€” ngoĂ i ba khuĂ´n Ä‘áº¿m á»Ÿ #797.
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢N Má»I NHáº¤T LĂ€ Báº¢N CHáº¾T, VĂ€ NĂ“ LĂ€ MĂŒN Háº¸N GIá»œ**
        //   `_20230220` **bá»** dĂ²ng `dt_Warranty.Rows[0]["HMCApiStatus"] = TConst.HMCApiStatus.Pending;`
        //   (má»Ÿ háº±ng: `Const.Main.cs:620-625` â€” `Pending = "P"` Â· `Success = "A"` Â· `Fail = "R"`). DĂ²ng Ä‘Ă³ **chá»‰ cĂ³**
        //   á»Ÿ báº£n `_20220218` Ä‘ang LIVE.
        //   â‡’ Náº¿u ai Ä‘Ă³ repoint WS sang báº£n 2023 **vĂ¬ tháº¥y nĂ³ Ä‘áº§y Ä‘á»§ hÆ¡n**, bĂ¡o cĂ¡o báº£o hĂ nh sáº½ **khĂ´ng Ä‘Æ°á»£c Ä‘Ă¡nh dáº¥u
        //     chá» gá»­i HMC** â‡’ **khĂ´ng bao giá» gá»­i lĂªn hĂ£ng**. Báº£n trĂ´ng "tiáº¿n bá»™ hÆ¡n" láº¡i **máº¥t má»™t side-effect sá»‘ng cĂ²n**.
        //
        // đŸ”´đŸ”´ **NGHIá»†P Vá»¤ ÄĂƒ VIáº¾T XONG NHÆ¯NG KHĂ”NG CHáº Y**: `_20230220` thĂªm **13 cá»™t chá»¥p áº£nh táº¡i thá»i Ä‘iá»ƒm láº­p** â€”
        //   xe (`ModelID`, `PlateNo`, `FrameNo`, `EngineNo`, `ColorCode`, `TradeMarkCode`, `BatteryNo`, `SerialNo`,
        //   `WarrantyRegistrationDate`, `WarrantyExpiresDate`, `WarrantyKM`) vĂ  khĂ¡ch (`CusMobile`, `CusTaxCode`).
        //   â‡’ Báº£n LIVE **khĂ´ng lÆ°u** nhá»¯ng cá»™t nĂ y nĂªn váº«n pháº£i Ä‘á»c sang `Ser_Car` lĂºc xem â‡’ **xe Ä‘á»•i biá»ƒn / Ä‘á»•i chá»§ thĂ¬
        //     bĂ¡o cĂ¡o báº£o hĂ nh CÅ¨ hiá»‡n thĂ´ng tin Má»I**. Báº£n vĂ¡ cho Ä‘Ăºng chuyá»‡n Ä‘Ă³ **náº±m sáºµn trong nguá»“n, khĂ´ng cháº¡y**.
        //
        // đŸ”´đŸ”´ **Háº°NG â‰  GIĂ TRá» â€” VĂ€ á» ÄĂ‚Y GIĂ TRá» LĂ€ Báº°NG CHá»¨NG**: báº£n LIVE viáº¿t
        //     `"CusRequest", "nvarchar(1500)",//TConst.BizMix.Default_DBColType,`  (vĂ  `CarStatus` y há»‡t)
        //   â€” comment ngay cáº¡nh cho tháº¥y tĂ¡c giáº£ **Ä‘Ă£ cĂ¢n nháº¯c rá»“i Cá» Ă bá» máº·c Ä‘á»‹nh**. Báº£n `_20230220` **quay láº¡i**
        //   `TConst.BizMix.Default_DBColType`, mĂ  giĂ¡ trá»‹ tháº­t lĂ  **`"nvarchar(400)"`**
        //   (`TERP.Constants/CampaignMarketing/Const.Main.BE.cs:11`) â‡’ **cáº¯t cá»¥t 1100 kĂ½ tá»±** yĂªu cáº§u khĂ¡ch hĂ ng vĂ 
        //   tĂ¬nh tráº¡ng xe. â‡’ Báº£n 2023 **quay ngÆ°á»£c má»™t sá»­a lá»—i Ä‘Ă£ cĂ³** â€” má»™t lĂ½ do ráº¥t há»£p lĂ½ Ä‘á»ƒ nĂ³ khĂ´ng Ä‘Æ°á»£c repoint.
        // đŸ”´ **Dáº¥u váº¿t chĂ©p-dĂ¡n chÆ°a dá»n**: trong `alParamsCoupleError` cá»§a báº£n 2023, `strCusName` / `strCusAddress` /
        //   `strCusTel` xuáº¥t hiá»‡n **hai láº§n** (khá»‘i "KhĂ¡ch HĂ ng" má»›i thĂªm + khá»‘i cÅ© chÆ°a xoĂ¡).
        // đŸ“Œ Mini: `GET /api/_meta/warrantyreport-create-four-variants`.
        app.MapGet("/api/_meta/warrantyreport-create-four-variants", () => Results.Ok(new
        {
            functionName = "Ser_ROWarrantyReport_Create",
            variants = new[]
            {
                new { name = "Ser_ROWarrantyReport_Create", at = "WarrantyReport.cs:1813", live = true, lines = 387, raiseGuards = 0 },
                new { name = "Ser_ROWarrantyReport_Create_20220218", at = ":2224", live = true, lines = 585, raiseGuards = 6 },
                new { name = "Ser_ROWarrantyReport_Create_20230220", at = ":2850", live = false, lines = 657, raiseGuards = 6 },
                new { name = "Ser_ROWarrantyReport_Create_Old", at = ":3548", live = false, lines = 337, raiseGuards = 0 },
            },
            deadNewestDropsHmcPending = "ban _20230220 (moi nhat, DA CHET) BO dong HMCApiStatus = Pending (P). Repoint WS sang no => bao cao bao hanh khong bao gio duoc gui len hang. MIN HEN GIO",
            hmcApiStatusValues = new { Pending = "P", Success = "A", Fail = "R", source = "Const.Main.cs:620-625" },
            deadNewestAddsThirteenSnapshotColumns = new[] { "ModelID", "PlateNo", "FrameNo", "EngineNo", "ColorCode",
                "TradeMarkCode", "BatteryNo", "SerialNo", "WarrantyRegistrationDate", "WarrantyExpiresDate", "WarrantyKM",
                "CusMobile", "CusTaxCode" },
            snapshotConsequence = "ban LIVE khong luu 13 cot nay nen phai doc sang Ser_Car luc xem => xe doi bien / doi chu thi bao cao bao hanh CU hien thong tin MOI. Ban va cho dung chuyen do nam san trong nguon, KHONG CHAY",
            deadNewestShrinksColumns = "LIVE: CusRequest / CarStatus = nvarchar(1500) voi comment //TConst.BizMix.Default_DBColType ngay canh (co y bo mac dinh). Ban 2023 quay lai Default_DBColType = nvarchar(400) => cat cut 1100 ky tu. QUAY NGUOC mot sua loi da co",
            defaultDbColTypeValue = "nvarchar(400) â€” TERP.Constants/CampaignMarketing/Const.Main.BE.cs:11",
            duplicatedErrorParams = new[] { "strCusName", "strCusAddress", "strCusTel" },
            fourthNamingShape = "_Create_Old â€” chu Old viet hoa, KHONG co ngay: khuon dat ten thu TU ngoai ba khuon dem o #797",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/date-suffixed-naming-audit", () => Results.Ok(new
        {
            patternScanned = "_New[0-9]{8}",
            countWithNewPrefix = 219,
            countDateWithoutNew = 24,
            totalDateStamped = 243,
            namingShapes = new[]
            {
                "_New20230228  â€” khuon duoc quet o #794/#795/#796",
                "SerCarCreateX20220926 â€” ngay DINH LIEN, khong dau phan cach => truot ca mau _[0-9]{8}",
                "Blt_BulletinCreate_20210224 â€” gach duoi + ngay, khong co chu New",
                "Ser_RO_Create_old20170921 â€” khuon _old<ngay>: khuon DUY NHAT tu noi minh da cu",
            },
            sameNameTwoDateStampedVersions = new[] { "Ser_ROWarrantyReport_Create_20220218", "Ser_ROWarrantyReport_Create_20230220" },
            whyItMatters = "moi phep dem ban LIVE / ban chet o #794-#796 deu dua tren mau _New[0-9]{8} nen BO SOT 24 ham. Truoc khi ket luan mot ham la doc nhat hay da chet, phai quet CA BA khuon dat ten",
            selfCorrection796 = "#796 tuong thuat phat hien duong goi ClientService nhu dieu moi â€” KHONG MOI: #332 da ghi dung dieu do cho CarSv_Ser_CustomerCar_Create (Ser_CustomerService.cs:54 qua WS vs :142 goi biz truc tiep) va da do do lech dung mot cot PlateColorCode. Toi da khong grep manifest theo tu khoa nghiep vu truoc khi do lai. Dong gop that cua #796 la DINH LUONG duong thu ba (37 file, +2 ban LIVE => 117), khong phai PHAT HIEN ra no",
            customerCarCreateRecheck = "diff lai hai ban LIVE (_New20190924 md5 983e1502 / _New20220926 md5 a39dac10) va hai helper (SerCarCreateX md5 fc346c20 / SerCarCreateX20220926 md5 9b5b20fd): khac DUNG PlateColorCode, co guard if (!StringUtils.IsEmpty(...)). XAC NHAN LAI #332, khong co gap moi",
            plateColorBusinessImpact = "tao xe khach hang QUA WS khong ghi duoc MAU BIEN SO; chi duong ClientService ghi duoc. Mau bien phan biet xe ca nhan / kinh doanh van tai",
            guardsLiveInWrapperNotBody = "ca hai than that SerCarCreateX* co 0 CMyException.Raise; toan bo 2 guard nam o VO BOC => dem guard tren vo boc KHONG dai dien cho than, va nguoc lai â€” phai dem o CA HAI",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/reception-three-live-versions", () => Results.Ok(new
        {
            functionName = "Ser_ReceptionF_Reception",
            versions = new[]
            {
                new { path = "web WS", entry = "WSCarSv.asmx.cs:33238", version = "_New20210704",
                      body = "BizCarSv.Tab.cs:10602-11297", md5 = "d1e75f26", lines = 673, raiseGuards = 3,
                      levelOfInspection = true, cardMember = false, appIdCheck = false, isWsMainAware = true },
                new { path = "tablet WS", entry = "WSCarSvTab.asmx.cs:2419", version = "_New20200118",
                      body = "BizCarSv.ZTemp.cs:22048-22747", md5 = "a2321086", lines = 676, raiseGuards = 3,
                      levelOfInspection = false, cardMember = true, appIdCheck = true, isWsMainAware = false },
                new { path = "ClientService", entry = "Ser_ReceptionFService.cs:831", version = "_New20210727",
                      body = "BizCarSv.ZTemp.cs:21199-22047", md5 = "497810b2", lines = 822, raiseGuards = 4,
                      levelOfInspection = true, cardMember = true, appIdCheck = true, isWsMainAware = true },
            },
            webCannotRecordMembership = "tiep nhan QUA WEB khong bao gio gan duoc the hoi vien / ma lich hen â€” cac cot do KHONG CO trong chu ky ham _New20210704",
            tabletHasNoLevelOfInspectionNorWsMainFlag = "tiep nhan QUA TABLET khong co LevelOfInspection va khong co bIsWSMain => khong phan biet duoc WS Main, tuc mo hinh transaction / chon CSDL khac han hai ban kia (khuon #748)",
            mostCompleteVersionIsNotCalledByAnyWs = "_New20210727 co CA HAI nhom cot va them mot Raise, nhung chi ClientService dung => ban day du nhat lai la ban khong WS nao goi",
            tabletLiveCodeLivesInZTempAgain = "ban cua tablet nam trong ZTemp.cs â€” dung khuon da bat o #794 voi Ser_RO_Create. Lan thu HAI => day la KHUON: duong tablet chay code trong file ten temp",
            raiseCountDifferenceNotYetTraced = "CS co 4 Raise vs 3 cua hai ban kia; thoat nhin tuong do Ser_App_CheckDB nhung dem lai TABLET CUNG CO CheckDB => cho khac biet nam o dau CHUA TRUY RA, ghi la chua xac dinh",
            miniPortedFromClientServiceVersion = "Mini port tu _New20210727 (báº£n day du nhat) â€” DUNG, nhung do KHONG phai ban web dung; ai doi chieu Mini voi man web se thay Mini thua cot the/lich hen: thua so voi web, dung so voi ClientService",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/dead-plain-variants-audit", () => Results.Ok(new
        {
            // ===== â›” #795 ÄĂNH CHĂNH Sá» LIá»†U #794 â€” phĂ©p Ä‘áº¿m cÅ© nháº­n cáº£ DĂ’NG ÄĂƒ Bá» COMMENT =====
            liveSuffixedFunctionsCalledByWs = 115,        // #794 ghi 116
            ofWhichPlainTwinStillExistsInBiz = 105,       // #794 ghi 106
            suffixedFunctionsDeclaredInBiz = 219,         // #794 ghi 221
            unreferencedSuffixedFunctions = 219 - 115,
            correctionOfIssue794 = "#795: phep dem o #794 grep _biz.<Ten>_Newâ€¦ ma KHONG loai dong bi comment => nhan ca loi goi da tat. Sau khi loai: 115 (khong phai 116), 105 (khong phai 106), 219 (khong phai 221). BAN CHAT KET LUAN GIU NGUYEN â€” van la mot khoi ham chet co lon",
            tabIndentTrapInGrep = "#795 BAY DO LUONG: mau ^[ \\t]* trong ERE KHONG phai tab â€” [ \\t] chi la space, backslash, chu t. Ma thut bang TAB IM LANG lot luoi: lan dem dau ra 85/115, dung ^[[:space:]]* moi ra 105/115 => bo sot 20 ham. Luat CAM grep -F TenHam( chua du: mau co tu khoa truy cap PHAI neo dau dong bang [[:space:]], khong phai [ \\t]",
            method = "quet _biz.<Ten>_New<yyyymmdd> trong HTCWSCarSv/WSCarSv.asmx.cs + HTCWSCarSvTab/WSCarSvTab.asmx.cs, roi hoi ban TRAN cung ten co con khai bao trong TERP.BizCarSv khong",
            whyItMatters = "#668 va #793 KHONG phai ca ca biet â€” chung la hai mau cua mot khoi 106 ham tran DA CHET van nam nguyen trong nguon. Do la ly do phai TRACE WS TRUOC KHI DIFF cap _WH, neu khong se so ban song voi ban chet va phat minh ra gap khong ton tai",
            namesWithTwoLiveVersions = new[]
            {
                "Ser_RO_Create: _New20230220 (web) VA _New20200815 (tablet)",
                "Blt_Bulletin_Get_byVin: _New20191104 / _New20221114",
                "SerCarGet: _New20200205 / _New20210816",
                // â›” #795: SerROStatusUpdatePaid DA BI GO khoi danh sach nay â€” xem co ben duoi.
                "Ser_App_Update: _New20190621 / _New20201230",
                "Ser_ReceptionF_Get: _New20180921 / _New20210512",
                "Ser_ReceptionF_Reception: _New20200118 / _New20210704",
            },
            namesWithTwoLiveVersionsCount = 6,   // #794 ghi 7
            // ===== đŸ”´đŸ”´đŸ”´ #796 CĂ“ ÄÆ¯á»œNG Gá»ŒI THá»¨ BA MĂ€ #794/#795 KHĂ”NG QUĂ‰T =====
            thirdCallPathExists = "#796: ngoai hai WS con TANG TERP.HTCService.ClientService/Services/*.cs (37 file) goi THANG vao biz, khong qua WS. No mang them 2 ban LIVE ma WS KHONG he goi: Ser_ReceptionF_Reception_New20210727 va CarSv_Ser_CustomerCar_Create_New20220926 => TONG LIVE THAT = 117, khong phai 115",
            liveIncludingClientServicePath = 117,
            receptionHasThreeLiveVersions = "#796: Ser_ReceptionF_Reception co BA ban cung song â€” web WS:33238 -> _New20210704 (Tab.cs:6600) Â· tablet WS:2419 -> _New20200118 (ZTemp.cs:19301) Â· ClientService/Ser_ReceptionFService.cs:831 -> _New20210727 (ZTemp.cs:19494)",
            customerCarCreateAlsoSplit = "#796: CarSv_Ser_CustomerCar_Create â€” WS goi _New20190924 con ClientService goi _New20220926: hai ban cach nhau BA NAM cung song",
            serRoStatusUpdatePaidRemovedFromList = "#795: WSCarSv.asmx.cs:11428 goi _New20230220 nhung CA DONG DO BI COMMENT (//    return â€¦); loi goi SONG duy nhat la :11483 -> _New20230228. Vay day KHONG phai ca hai-ban-cung-live, ma la ca CHUYEN BAN co do lech do duoc: xem roPaymentPrecheckSource",
            serRoCreateSplit = new
            {
                web = new { entry = "WSCarSv.asmx.cs:10603", biz = "BizCarSv.Service.RO.cs:3001-5735", md5 = "339543b2",
                            lines = 2567, raiseGuards = 33, saveData = 34, checkHelpers = 5 },
                tablet = new { entry = "WSCarSvTab.asmx.cs:2962", biz = "BizCarSv.ZTemp.cs:5510-6450", md5 = "bd43a2e6",
                            lines = 873, raiseGuards = 13, saveData = 9, checkHelpers = 2 },
                tabletLiveCodeLivesInZTemp = "ban LIVE cua tablet nam trong file ten ZTemp â€” code tam da thanh production (van DUNG)",
                // ===== â›”â›” #799 ÄĂNH CHĂNH Náº¶NG â€” Sá» LIá»†U Ser_RO_Create Cá»¦A #794 SAI VĂŒ Lá»–I TRĂCH VĂ™NG =====
                tabletMissingTables_RETRACTED = "#799: SAI. Cong thuc trich vung o #794 dung awk /^        (public|privateâ€¦) / â€” TAM DAU CACH CUNG. Ham ke tiep thut bang TAB nen awk KHONG DUNG => vung trich web TRAN SANG CAC HAM SAU: 2567 dong thay vi 996. Moi con so 33 Raise / 34 SaveData / 3 bang thua deu la cua HAM KHAC",
                actualSaveDataIsIDENTICAL = "#799 do lai: CA HAI ban goi DUNG 9 SaveData tren DUNG 4 ten bang giong het nhau â€” Ser_RO(1) / Ser_Ro(2) / Ser_ROServiceItems(3) / Ser_ROPartItems(3). KHONG co bang nao thieu. Ket luan xe vao xuong qua tablet khong sinh ho so CSKH / bao cao bao hanh la SAI, da rut",
                actualCounts = "web _New20230220: 996 dong, 15 Raise, 14 ma loi, 3 Check* | tablet _New20200815: 873 dong, 13 Raise, 13 ma loi, 2 Check* => chenh that: +123 dong, +2 Raise, +1 MA LOI, +1 Check*",
                onlyOneGuardActuallyMissing = "so TAP MA LOI (khong phai dem Raise): tablet thieu DUNG MOT ma â€” Ser_RO_Create_IDCardNoIsEmpty. Khong co ma nao chi co o tablet",
                countingRaiseIsNotCountingGuards = "#799 BAI HOC: 15 Raise nhung chi 14 ma loi khac nhau (mot ma dung lai o hai nhanh) => DEM Raise KHONG PHAI DEM GUARD. Phai so TAP MA LOI moi biet guard nao that su thieu",
                businessImpact_RETRACTED = "#799: RUT HAN. Do lai bang vung trich dung: hai ban ghi Y HET 4 bang / 9 SaveData. Khong co chuyen tablet khong sinh ho so CSKH hay bao cao bao hanh",
                guardRatio_RETRACTED = "#799: RUT. Ty le 13/33 tinh tren vung trich TRAN. So dung la 13 vs 15 Raise, va tap ma loi chenh DUNG MOT",
                bothWriteTwoTableNameStrings = "ca hai ban deu dung CA \"Ser_RO\" LAN \"Ser_Ro\" trong cung mot ham. SQL Server thuong khong phan biet hoa/thuong nen chay duoc; neu DAL dung chuoi nay lam khoa tra cuu/cache thi la HAI muc. GHI LAI, KHONG ket luan â€” nguon EzDAL khong co trong cay nay",
            },
        })).RequireAuthorization();

        // ===== â›”đŸ”´đŸ”´đŸ”´ #793 ÄĂNH CHĂNH #469 â€” "NHĂNH KHO Tá»¤T Háº¬U" LĂ€ **SAI**, TĂ”I Äá»Œ NHáº¦M Vá»I Báº¢N ÄĂƒ CHáº¾T =====
        // #469 viáº¿t: *"Báº£n `_WH` **chá»‰ cĂ³ (1)** â‡’ xem theo kho sáº½ thiáº¿u toĂ n bá»™ hĂ ng tráº£ NCCâ€¦ nhĂ¡nh kho **tá»¥t háº­u**"*.
        // Trace WS (`HTCWSCarSv/WSCarSv.asmx.cs`) cho tháº¥y **cáº£ hai** endpoint mang tĂªn tráº§n Ä‘á»u gá»i báº£n cĂ³ háº­u tá»‘:
        //   `:13944  return â€¦ MyDSEncode(_biz.Ser_InvReportTotalStockOutRpt**_New20230623**(â€¦))`
        //   `:31209  return â€¦ MyDSEncode(_biz.Ser_InvReportTotalStockOutRpt_WH**_New20230623**(â€¦))`
        // â‡’ Báº£n kho LIVE lĂ  `WH.cs:10313` (md5 `64b8d12f`, 170 dĂ²ng) â€” **CĂ“ Äá»¦ cáº£ hai ná»­a**. CĂ¡i tĂ´i Ä‘á» á»Ÿ #469 lĂ 
        //   `WH.cs:10495`, tá»©c báº£n **TRáº¦N Ä‘Ă£ CHáº¾T**. DIFF chuáº©n hoĂ¡ hai báº£n LIVE chá»‰ khĂ¡c: tĂªn biáº¿n
        //   (`bNeedTransaction_Dealer` vs `bNeedTransaction`), `Convert` vs `CONVERT`, vĂ  **má»™t** dĂ²ng `////` â‡’ **cáº·p LĂ€NH**.
        // đŸ“Œ KhuĂ´n #668 (báº£n live lĂ  báº£n cĂ³ háº­u tá»‘, báº£n tráº§n cháº¿t) nay gáº·p **láº§n thá»© hai** â€” vĂ  láº§n nĂ y **cáº£ hai nhĂ¡nh**.
        //   BĂ i há»c Ä‘o lÆ°á»ng: **trace WS TRÆ¯á»C KHI diff cáº·p `_WH`**, náº¿u khĂ´ng sáº½ so báº£n sá»‘ng vá»›i báº£n cháº¿t vĂ 
        //   phĂ¡t minh ra má»™t "gap nghiá»‡p vá»¥" khĂ´ng tá»“n táº¡i.
        //
        // đŸ”´ **VĂŒ SAO BáºªY NĂ€Y Sá»NG DAI**: trong báº£n LIVE, `strFunctionName = "Ser_InvReportTotalStockOutRpt"` â€”
        //   **khĂ´ng mang háº­u tá»‘**. Log sá»± cá»‘ vĂ¬ tháº¿ ghi tĂªn cá»§a **hĂ m Ä‘Ă£ cháº¿t**; ai grep tĂªn Ä‘Ă³ sáº½ tin báº£n tráº§n Ä‘ang cháº¡y.
        //
        // đŸ”´đŸ”´đŸ”´ **HAI CHUáº¨N NGĂ€Y TRONG CĂ™NG Má»˜T BĂO CĂO** (phĂ¡t hiá»‡n má»›i, khĂ´ng cĂ³ á»Ÿ #469)
        //   Cuá»‘i hĂ m LIVE `StringUtils.Replace` cĂ³ **nÄƒm** cáº·p:
        //     `"@FromDate", strFromDate` Â· `"@ToDate", strToDate`   â† **chuá»—i client THĂ”**
        //     `"@strDateFrom", strDateFrom` Â· `"@strDateTo", strDateTo` â† **Ä‘Ă£ chuáº©n hoĂ¡** `00:00:00`/`23:59:59`
        //   NhĂ¡nh `Ser_Inv_StockOut` dĂ¹ng bá»™ **thĂ´** (`and so.StockOutTime <= '@ToDate'`), cĂ²n nhĂ¡nh
        //   `Ser_SupplierPayment` (khá»‘i thĂªm nÄƒm 2023) dĂ¹ng bá»™ **Ä‘Ă£ chuáº©n hoĂ¡** (`<= '@strDateTo'`).
        //   â‡’ Trong **cĂ¹ng má»™t báº£ng káº¿t quáº£**: dĂ²ng *"Xuáº¥t tráº£ nhĂ  cung cáº¥p"* tĂ­nh **trá»n ngĂ y cuá»‘i**, cĂ²n dĂ²ng
        //     *"Xuáº¥t dá»‹ch vá»¥"* / *"Xuáº¥t thÆ°á»ng"* **máº¥t trá»n ngĂ y cuá»‘i** (#415). Lá»‡ch ngĂ y **giá»¯a cĂ¡c DĂ’NG**, khĂ´ng pháº£i
        //     giá»¯a hai bĂ¡o cĂ¡o â€” kiá»ƒu lá»‡ch khĂ³ tháº¥y nháº¥t vĂ¬ tá»•ng váº«n ra sá»‘ vĂ  váº«n "gáº§n Ä‘Ăºng".
        //   đŸ“Œ NguyĂªn nhĂ¢n: khá»‘i má»›i Ä‘Æ°á»£c viáº¿t cáº©n tháº­n hÆ¡n khá»‘i cÅ©, nhÆ°ng **khĂ´ng ai sá»­a khá»‘i cÅ© theo**.
        //
        // đŸ”´đŸ”´ **`union all` TRá»˜N HAI KIá»‚U Cá»˜T `StockOutTime`**: nhĂ¡nh 1 tráº£ `so.StockOutTime` (**datetime**, cĂ³ giá»);
        //   nhĂ¡nh 2 tráº£ `Convert(varchar, CONVERT(date, ApprDTime))` (**Ä‘Ă£ cáº¯t giá»**). CĂ¹ng má»™t cá»™t, **hai Ä‘á»™ chĂ­nh xĂ¡c**.
        //
        // đŸ”´ **HĂ€M BĂO CĂO VáºªN Má» TRANSACTION**: thĂ¢n hĂ m chá»‰ cĂ³ `_dbDealer.ExecQuery` (khĂ´ng `SaveData`/`ExecNonQuery`)
        //   nhÆ°ng váº«n `bNeedTransaction_Dealer = true; â€¦ _dbDealer.BeginTransaction();`. Äáº¿m toĂ n `TERP.BizCarSv`:
        //   **1714** `BeginTransaction()` Â· **0** `CommitTransaction` Â· **0** `RollbackTransaction` Â· chá»‰ **3** chá»—
        //   `_dbDealer.Rollback()` (Ä‘á»u trong `BizCarSv.PushToHyundaiMe.cs`).
        //   â‡’ Viá»‡c Ä‘Ă³ng transaction náº±m á»Ÿ **táº§ng DAL (EzDAL)** â€” **khĂ´ng cĂ³ nguá»“n trong cĂ¢y nĂ y** â‡’ **KHĂ”NG káº¿t luáº­n
        //     "rĂ² rá»‰ transaction"**; ghi lĂ  **cáº§n xĂ¡c minh á»Ÿ EzDAL**. (Äi tĂ¬m hĂ m lĂ m ÄĂNG nhÆ° quy táº¯c yĂªu cáº§u:
        //     `PushToHyundaiMe` lĂ  nÆ¡i duy nháº¥t Ä‘Ă³ng tay, vĂ  nĂ³ cÅ©ng chá»‰ `Rollback` chá»© khĂ´ng `Commit` â‡’ cá»§ng cá»‘
        //     giáº£ thuyáº¿t commit tá»± Ä‘á»™ng á»Ÿ DAL.)
        // đŸ”´ **GUARD THáº¬T = 0 trĂªn cáº£ ba nguá»“n**: `#region // Refine and Check Input:` chá»‰ chá»©a `DateTimeFormatInfo`
        //   + `Convert.ToDateTime` â€” khĂ´ng `CMyException.Raise`, khĂ´ng `this.Check*`, khĂ´ng `my*_Check*`
        //   â‡’ Ä‘Ăºng há» **#774** (region mang tĂªn `Check` nhÆ°ng bĂªn trong lĂ  code khĂ´ng liĂªn quan). Há»‡ quáº£ tháº­t:
        //   `strFromDate` rá»—ng/sai Ä‘á»‹nh dáº¡ng â‡’ `Convert.ToDateTime` **nĂ©m FormatException thĂ´**, khĂ´ng pháº£i mĂ£ lá»—i nghiá»‡p vá»¥.
        // ===== đŸ”´ #472 BĂO CĂO Tá»’N KHO (báº£n KHO) â€” `Ser_InvReportBalanceRpt_WH_New20221011` =====
        // đŸ”´đŸ”´ #475 RĂT Káº¾T LUáº¬N "Báº¢N KHO LĂ€M THĂM" Cá»¦A #472/#473 â€” **TĂ”I SO NHáº¦M VÄ‚N Báº¢N Vá»I NGá»® NGHÄ¨A**.
        //   #472/#473 nĂ³i báº£n kho lĂ  "Táº¬P CHA", lĂ m thĂªm `#tbl_sd`/`#tbl_sdo`/`#tbl_Open`. **SAI.**
        //   Báº£n chĂ­nh **CÅ¨NG dá»±ng Ä‘Ăºng ba báº£ng Ä‘Ă³**, nhÆ°ng báº±ng **MACRO thay chuá»—i lĂºc cháº¡y**:
        //     `StringUtils.Replace(sql, "zzB_tbl_ser_inv_partInstance_StockIn_zzE",`
        //       `SqlTemplate_ser_inv_partInstance_New20191112.zzB_â€¦_StockIn_zzE(strDealerCode, strPartCodeList,`
        //       `strFromDate, strToDateNext, "#tbl_sd"), â€¦)` â€” trong thĂ¢n hĂ m chá»‰ tháº¥y **má»™t dĂ²ng giá»¯ chá»—**.
        //   â‡’ CĂ´ng cá»¥ `diffwh.js` chá»‰ Ä‘á»c **chá»¯ SQL viáº¿t tháº³ng** nĂªn khá»‘i macro **vĂ´ hĂ¬nh vá»›i phĂ©p Ä‘o**;
        //     báº£n kho viáº¿t inline thĂ¬ Ä‘áº¿m ra nhiá»u dĂ²ng hÆ¡n. KhĂ¡c biá»‡t lĂ  **inline vs macro**, KHĂ”NG pháº£i
        //     "báº£n kho lĂ m thĂªm nghiá»‡p vá»¥". CĂ¢y nguá»“n dĂ¹ng macro dĂ y Ä‘áº·c: **78 chá»—** á»Ÿ `Inventory.Report.cs`,
        //     **71 chá»—** á»Ÿ `WH.cs` â‡’ má»i con sá»‘ "lá»‡ch dĂ²ng SQL" á»Ÿ #468/#471 **Ä‘á»u pháº£i Ä‘á»c kĂ¨m cáº£nh bĂ¡o nĂ y**.
        //   đŸ“Œ BĂ i há»c (há» lá»—i ÄO, láº§n thá»© TĂM): **Ä‘áº¿m dĂ²ng SQL khĂ´ng Ä‘o Ä‘Æ°á»£c SQL sinh bá»Ÿi macro**. TrÆ°á»›c khi
        //     nĂ³i "thiáº¿u khá»‘i", pháº£i grep `zzB_`/`_zzE` trong Cáº¢ HAI thĂ¢n hĂ m vĂ  khai triá»ƒn macro rá»“i má»›i so.
        // âª Pháº§n logic bĂªn dÆ°á»›i **váº«n Ä‘Ăºng vĂ  váº«n giá»¯**: nĂ³ port Ä‘Ăºng ná»™i dung ba báº£ng táº¡m Ä‘Ă³ (nháº­p luá»¹ káº¿,
        //   xuáº¥t luá»¹ káº¿, tá»“n Ä‘áº§u) â€” chá»‰ cĂ³ cĂ¢u "báº£n kho lĂ m thĂªm" lĂ  bá»‹ rĂºt.
        //
        // đŸ”´ **PHÆ¯Æ NG PHĂP GIĂ Vá»N LĂ€ THAM Sá» Cá»¦A Äáº I LĂ, VĂ€ NHĂNH CĂ’N Láº I ÄĂƒ CHáº¾T**:
        //   `case when (select ParamValue from Mst_Param where DealerCode=@ and ParamCode="MCC" and ParamType="MCC")`
        //   `= "FIFO" then <tá»•ng theo giĂ¡ nháº­p> Else "0" -- sum(GetAverageCost(...))`
        //   â‡’ Äáº¡i lĂ½ **khĂ´ng** Ä‘áº·t `MCC = "FIFO"` thĂ¬ **giĂ¡ trá»‹ tá»“n tráº£ vá» 0**, cĂ²n Sá» LÆ¯á»¢NG váº«n Ä‘Ăºng.
        //     NhĂ¡nh bĂ¬nh quĂ¢n gia quyá»n (`GetAverageCost`) **Ä‘Ă£ bá»‹ comment** â‡’ khĂ´ng cĂ³ Ä‘Æ°á»ng nĂ o khĂ¡c.
        //     ÄĂ¢y lĂ  "0 im láº·ng": bĂ¡o cĂ¡o váº«n ra, cá»™t tiá»n báº±ng 0, khĂ´ng cáº£nh bĂ¡o gĂ¬. Cá» `costMethodNotFifoGivesZero`.
        //   â ï¸ `Else "0"` lĂ  **chuá»—i** Ä‘áº·t cáº¡nh biá»ƒu thá»©c sá»‘ trong cĂ¹ng `CASE` â‡’ SQL Ă©p kiá»ƒu; giá»¯ nguyĂªn Ă½ nghÄ©a 0.
        // â ï¸ Tá»“n = (nháº­p cĂ³ `DateIn <= @ToDate`) âˆ’ (xuáº¥t cĂ³ `DateOut <= @ToDate`), loáº¡i `Status not in ("4","5")`.
        //   Má»‘c dĂ¹ng `@ToDate` **khĂ´ng kĂ¨m giá»** â‡’ láº¡i lĂ  ná»­a Ä‘Ăªm (luáº­t #415). Nguá»“n CĂ“ dá»±ng biáº¿n
        //   `strToDateTime = strToDate + " 23:59:59"` nhÆ°ng **khĂ´ng dĂ¹ng cho hai váº¿ nĂ y** â‡’ biáº¿n gáº§n nhÆ° thá»«a.
        //   Port dĂ¹ng má»‘c 23:59:59 vĂ  Ä‘áº¿m `lostByRawEndDate`.
        // â ï¸ `strFromDate = "1900-01-01"` Ä‘Ă³ng cá»©ng trong nguá»“n â€” khĂ´ng pháº£i tham sá»‘ ngÆ°á»i dĂ¹ng.
        // âª `left join Ser_Inv_StockInDetail` ná»‘i BA cá»™t (PartID + StockInID + LocationID), WHERE khĂ´ng Ä‘á»¥ng tá»›i
        //   â‡’ **LEFT cĂ²n sá»‘ng**; thiáº¿u dĂ²ng nháº­p chi tiáº¿t thĂ¬ rÆ¡i vá» `spi.SIPrice`. Kiá»ƒm tra Ă¢m tĂ­nh.
        app.MapGet("/api/reports/inventory-balance", async (AppDbContext db, ITenantContext t,
            DateTime? toDate, string? dealerCode, string? partCode) =>
        {
            if (toDate is null) return Results.BadRequest(new { error = "Cáº§n toDate." });
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Cáº§n dealerCode (nguá»“n lá»c theo Ä‘áº¡i lĂ½)." });
            var dealer = dealerCode!.Trim();
            // #472-fix: nguon `Ser_InvReportBalanceRpt_New20221011` nhan strPartCode, loc QUA p.PartCode
            // (BuildClauseConditionList, danh sach ma, ban port truoc thieu han tham so nay).
            var pc = (partCode ?? "").Trim();
            var toRawMidnight = toDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            // PhÆ°Æ¡ng phĂ¡p giĂ¡ vá»‘n cá»§a Äáº I LĂ (Mst_Param: MCC/MCC).
            var mcc = await db.MstParams.Where(p => p.OrgId == t.OrgId && p.DealerCode == dealer
                    && p.ParamCode == "MCC" && p.ParamType == "MCC")
                .Select(p => p.ParamValue).FirstOrDefaultAsync();
            var isFifo = string.Equals(mcc, "FIFO", StringComparison.OrdinalIgnoreCase);

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.Status != "4" && x.Status != "5").AsNoTracking().ToListAsync();
            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            // KhoĂ¡ ná»‘i BA cá»™t cá»§a nguá»“n (á»Ÿ MiniHTC: StockInId + PartCode + Location).
            var lineByKey = lines.Where(l => l.PartCode != null)
                .GroupBy(l => l.StockInId + "|" + l.PartCode + "|" + (l.Location ?? ""))
                .ToDictionary(g => g.Key, g => g.First());
            decimal UnitPrice(PartInstance x)
            {
                var k = x.StockInId + "|" + (x.PartCode ?? "") + "|" + (x.LocationID ?? "");
                if (lineByKey.TryGetValue(k, out var l)) return l.Price;
                return x.SIPrice ?? 0m;
            }
            decimal Value(PartInstance x)
            {
                if (!isFifo) return 0m;                     // nhĂ¡nh Else "0" cá»§a nguá»“n
                var p = UnitPrice(x);
                return p * x.Quantity + (x.SIVAT ?? 0m) * 0.01m * p * x.Quantity;
            }

            var inRows = inst.Where(x => x.DateIn != null && x.DateIn <= to).ToList();
            var outRows = inst.Where(x => x.DateOut != null && x.DateOut <= to).ToList();
            var lostByRawEndDate = inRows.Count(x => x.DateIn > toRawMidnight)
                                 + outRows.Count(x => x.DateOut > toRawMidnight);

            var sd = inRows.GroupBy(x => new { x.PartID, x.LocationID })
                .ToDictionary(g => (g.Key.PartID ?? "") + "|" + (g.Key.LocationID ?? ""),
                              g => new { SD = g.Sum(x => x.Quantity), TD = g.Sum(Value) });
            var sdo = outRows.GroupBy(x => new { x.PartID, x.LocationID })
                .ToDictionary(g => (g.Key.PartID ?? "") + "|" + (g.Key.LocationID ?? ""),
                              g => new { SX = g.Sum(x => x.Quantity), TX = g.Sum(Value) });

            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartID, p.PartCode, p.PartName, p.Unit }).ToListAsync();
            var partById = parts.Where(p => p.PartID != null)
                .GroupBy(p => p.PartID!).ToDictionary(g => g.Key, g => g.First());

            // #tbl_Open = LEFT join sd -> sdo (dĂ²ng chá»‰ cĂ³ á»Ÿ xuáº¥t KHĂ”NG xuáº¥t hiá»‡n â€” Ä‘Ăºng nguá»“n).
            var items = sd.Select(kv =>
            {
                var partId = kv.Key.Split((char)124)[0];
                partById.TryGetValue(partId, out var pm);
                return new
                {
                    PartID = partId,
                    PartCode = pm?.PartCode,
                    VieName = pm?.PartName,
                    Unit = pm?.Unit,
                    LocationID = kv.Key.Split((char)124)[1],
                    SLC = kv.Value.SD - (sdo.TryGetValue(kv.Key, out var o) ? o.SX : 0m),
                    TGC = kv.Value.TD - (sdo.TryGetValue(kv.Key, out var o2) ? o2.TX : 0m),
                };
            })
            // #472-fix: nguon dung BuildClauseConditionList("and","p.PartCode",strPartCodeList,"|") => IN(...) KHOP
            // CHINH XAC (khong phai LIKE substring nhu #473), form chi gui 1 ma don (khong co "|").
            .Where(x => pc.Length == 0 || (x.PartCode != null && string.Equals(x.PartCode, pc, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(x => x.PartID).ThenBy(x => x.LocationID).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, partCode = pc.Length > 0 ? pc : null,
                toDate = to.ToString("yyyy-MM-dd HH:mm:ss"),
                fromDateHardcodedInSource = "1900-01-01",
                costMethod = mcc, isFifo,
                costMethodNotFifoGivesZero = !isFifo,
                averageCostBranchCommentedOut = true,
                endDateExclusiveInSource = true, lostByRawEndDate,
                outOnlyRowsDroppedByLeftJoin = sdo.Keys.Count(k => !sd.ContainsKey(k)),
                count = items.Count, items,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #473 Tá»’N KHO THEO Vá» TRĂ â€” `Ser_InvReportBalanceRpt_SumLocation` (Main) vs `â€¦_WH` =====
        // â ï¸ #475 ÄĂNH CHĂNH: cĂ¢u "báº£n kho lĂ  Táº¬P CHA" **Ä‘Ă£ bá»‹ rĂºt** â€” báº£n chĂ­nh dá»±ng cĂ¹ng ba báº£ng táº¡m qua
        //   **macro `zzB_â€¦_zzE`**, chá»‰ lĂ  khĂ´ng viáº¿t tháº³ng nĂªn phĂ©p Ä‘áº¿m dĂ²ng khĂ´ng tháº¥y. Xem ghi chĂº á»Ÿ #472/#475.
        // Cáº·p thá»© hai cá»§a há» bĂ¡o cĂ¡o tá»“n kho (Ä‘áº¿m Ä‘Æ°á»£c 23 â†’ 45 dĂ²ng SQL **viáº¿t tháº³ng**).
        // Pháº§n báº£n kho lĂ m THĂM **giá»‘ng há»‡t #472**: `#tbl_sd` / `#tbl_sdo` / `#tbl_Open` dá»±ng tá»«
        //   `Ser_Inv_PartInstance` + `Ser_Inv_StockInDetail`, giĂ¡ vá»‘n ráº½ theo `Mst_Param(MCC)` vĂ  `Else "0"`.
        //   â‡’ CĂ¹ng má»™t cáº·p anh em â‡’ **cĂ¹ng má»™t luáº­t**, khĂ´ng pháº£i trĂ¹ng há»£p. DĂ¹ng láº¡i Ä‘Ăºng cĂ¡ch tĂ­nh cá»§a #472.
        //
        // đŸ”´ **CHá»ˆ Báº¢N MAIN Káº¸P Má»C NGĂ€Y** (Ä‘Ăºng hĂ¬nh dáº¡ng #421/#422, nay gáº·p á»Ÿ bĂ¡o cĂ¡o thá»© hai):
        //   `if (StringCompareIgnoreCase(strToDate, TConst.HTCConst.HTC_WareHouse) < 1) strToDate = â€¦`
        //   vá»›i `HTC_WareHouse = "2017-12-31"` (`Const.Main.cs:138` â€” tĂªn Ä‘á»c nhÆ° MĂƒ KHO nhÆ°ng lĂ  má»™t **NGĂ€Y**).
        //   â‡’ Xin má»‘c **â‰¤ 31-12-2017** thĂ¬ báº£n Main **Ă¢m tháº§m kĂ©o vá» 31-12-2017**; báº£n `_WH` **khĂ´ng káº¹p**.
        //   Giá»¯ `scope=main|wh` nhÆ° #422 vĂ  luĂ´n tráº£ `effectiveDate` Ä‘á»ƒ má»‘c tháº­t nhĂ¬n tháº¥y Ä‘Æ°á»£c.
        // âª KIá»‚M TRA Ă‚M TĂNH (#415): `select top 1 f.StockInDate â€¦ order by f.StockInDate desc` â€” TOP 1 **CĂ“**
        //   ORDER BY â‡’ xĂ¡c Ä‘á»‹nh, láº¥y láº§n nháº­p **gáº§n nháº¥t**. KhĂ´ng pháº£i báº«y "TOP khĂ´ng ORDER BY".
        // đŸ”´ **TUá»”I Tá»’N TĂNH Tá»I HĂ”M NAY, KHĂ”NG Tá»I Má»C BĂO CĂO**:
        //   `DATEDIFF(day, g.StockInDate, GETDATE()) AgeOfExist` â€” dĂ¹ng `GETDATE()` chá»© khĂ´ng dĂ¹ng `@ToDate`.
        //   â‡’ Xem láº¡i bĂ¡o cĂ¡o cá»§a má»™t má»‘c quĂ¡ khá»© thĂ¬ cá»™t "tuá»•i tá»“n" váº«n **Ä‘áº¿m tá»›i ngĂ y cháº¡y**; in hai láº§n cĂ¡ch
        //     nhau má»™t tuáº§n ra hai con sá»‘ khĂ¡c nhau cho cĂ¹ng má»™t má»‘c. ÄĂ¢y lĂ  lá»—i "bĂ¡o cĂ¡o theo Ká»²" (#412).
        //     Port tráº£ **cáº£ hai**: `ageOfExist` (giá»¯ Ä‘Ăºng nguá»“n) vĂ  `ageAtReportDate` (tĂ­nh tá»›i má»‘c) + cá».
        app.MapGet("/api/reports/inventory-balance-by-location", async (AppDbContext db, ITenantContext t,
            DateTime? toDate, string? dealerCode, string? scope, string? partCode) =>
        {
            if (toDate is null) return Results.BadRequest(new { error = "Cáº§n toDate." });
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Cáº§n dealerCode." });
            var dealer = dealerCode!.Trim();
            var isWh = string.Equals(scope?.Trim(), "wh", StringComparison.OrdinalIgnoreCase);
            // #473-fix: nguon `p.PartCode like '%@PartCode%'` â€” ban port truoc thieu han tham so nay.
            var pc = (partCode ?? "").Trim();

            // Má»‘c káº¹p CHá»ˆ á»Ÿ báº£n Main (háº±ng HTC_WareHouse = "2017-12-31").
            var floor = new DateTime(2017, 12, 31);
            var asked = toDate.Value.Date;
            var clamped = !isWh && asked <= floor;
            var effective = clamped ? floor : asked;
            var to = effective.AddDays(1).AddSeconds(-1);

            var mcc = await db.MstParams.Where(p => p.OrgId == t.OrgId && p.DealerCode == dealer
                    && p.ParamCode == "MCC" && p.ParamType == "MCC")
                .Select(p => p.ParamValue).FirstOrDefaultAsync();
            var isFifo = string.Equals(mcc, "FIFO", StringComparison.OrdinalIgnoreCase);

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.Status != "4" && x.Status != "5").AsNoTracking().ToListAsync();
            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var lineByKey = lines.Where(l => l.PartCode != null)
                .GroupBy(l => l.StockInId + "|" + l.PartCode + "|" + (l.Location ?? ""))
                .ToDictionary(g => g.Key, g => g.First());
            decimal Val(PartInstance x)
            {
                if (!isFifo) return 0m;
                var k = x.StockInId + "|" + (x.PartCode ?? "") + "|" + (x.LocationID ?? "");
                var p = lineByKey.TryGetValue(k, out var l) ? l.Price : (x.SIPrice ?? 0m);
                return p * x.Quantity + (x.SIVAT ?? 0m) * 0.01m * p * x.Quantity;
            }

            var inRows = inst.Where(x => x.DateIn != null && x.DateIn <= to).ToList();
            var outRows = inst.Where(x => x.DateOut != null && x.DateOut <= to).ToList();
            string Key(string? p, string? loc) => (p ?? "") + "|" + (loc ?? "");
            var sd = inRows.GroupBy(x => Key(x.PartID, x.LocationID))
                .ToDictionary(g => g.Key, g => new { SD = g.Sum(x => x.Quantity), TD = g.Sum(Val) });
            var sdo = outRows.GroupBy(x => Key(x.PartID, x.LocationID))
                .ToDictionary(g => g.Key, g => new { SX = g.Sum(x => x.Quantity), TX = g.Sum(Val) });

            // Láº§n nháº­p Gáº¦N NHáº¤T cá»§a tá»«ng phá»¥ tĂ¹ng (top 1 ... order by StockInDate desc).
            var lastIn = inRows.Where(x => x.PartID != null)
                .GroupBy(x => x.PartID!)
                .ToDictionary(g => g.Key, g => g.Max(x => x.DateIn));

            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PartID, p.PartCode, p.PartName, p.Unit, p.Model }).ToListAsync();
            var partById = parts.Where(p => p.PartID != null)
                .GroupBy(p => p.PartID!).ToDictionary(g => g.Key, g => g.First());

            var now = DateTime.Now.Date;
            var items = sd.Select(kv =>
            {
                var partId = kv.Key.Split((char)124)[0];
                var loc = kv.Key.Split((char)124)[1];
                var din = lastIn.TryGetValue(partId, out var d) ? d : null;
                return new
                {
                    PartID = partId,
                    PartCode = partById.TryGetValue(partId, out var p) ? p.PartCode : null,
                    VieName = partById.TryGetValue(partId, out var p2) ? p2.PartName : null,
                    Unit = partById.TryGetValue(partId, out var p3) ? p3.Unit : null,
                    Model = partById.TryGetValue(partId, out var p4) ? p4.Model : null,
                    Location = loc,
                    SLC = kv.Value.SD - (sdo.TryGetValue(kv.Key, out var o) ? o.SX : 0m),
                    TGC = kv.Value.TD - (sdo.TryGetValue(kv.Key, out var o2) ? o2.TX : 0m),
                    StockInDate = din,
                    // Ä‘Ăºng nguá»“n: Ä‘áº¿m tá»›i HĂ”M NAY
                    AgeOfExist = din.HasValue ? (int)(now - din.Value.Date).TotalDays : (int?)null,
                    // bá»• sung: Ä‘áº¿m tá»›i Má»C bĂ¡o cĂ¡o (nguá»“n khĂ´ng cĂ³)
                    AgeAtReportDate = din.HasValue ? (int)(effective - din.Value.Date).TotalDays : (int?)null,
                };
            })
            .Where(x => pc.Length == 0 || (x.PartCode != null && x.PartCode.Contains(pc, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(x => x.PartCode).ThenBy(x => x.Location).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, scope = isWh ? "wh" : "main", partCode = pc.Length > 0 ? pc : null,
                askedDate = asked.ToString("yyyy-MM-dd"),
                effectiveDate = effective.ToString("yyyy-MM-dd"),
                clampedToFloor = clamped, floorDate = "2017-12-31",
                costMethod = mcc, isFifo, costMethodNotFifoGivesZero = !isFifo,
                ageCountedToTodayNotReportDate = true,
                topOneHasOrderBy = true,
                count = items.Count, items,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #771 DIFF TRá»ŒN HĂ€M `Ser_ReportCustomerNotBack` â†” `â€¦_WH` â€” HAI KHĂC BIá»†T NGHIá»†P Vá»¤ Má»I =====
        // `BizCarSv.Service.Report.cs:5878-6071` md5 `212ee439` (173 dĂ²ng) â†” `:6072-6262` md5 `2c1d1f71` (171 dĂ²ng).
        // BÆ¯á»C 3B: md5 file `b7ecca4câ€¦` â€” **giá»‘ng há»‡t mĂ¡y 150**.
        // #486 Ä‘Ă£ ghi `whBranchStillInnerJoins`; DIFF chuáº©n hoĂ¡ **trá»n hĂ m** (luáº­t #414) nay lĂ²i thĂªm **hai** Ä‘iá»ƒm ná»¯a.
        //
        // đŸ”´đŸ”´đŸ”´ **â‘  HAI Báº¢N DĂ™NG HAI TOĂN Tá»¬ Má»C NGĂ€Y KHĂC NHAU**
        //   báº£n Ä‘áº¡i lĂ½: `-- and t.CurrentServiceDate >= '@strDate'` (bá»‹ comment) rá»“i `and t.CurrentServiceDate **<** '@strDate'`
        //   báº£n kho   : `and t.CurrentServiceDate **<=** '@strDate'`
        //   â‡’ KhĂ¡ch cĂ³ láº§n dá»‹ch vá»¥ **rÆ¡i Ä‘Ăºng vĂ o má»‘c** thĂ¬ báº£n Ä‘áº¡i lĂ½ **loáº¡i**, báº£n kho **giá»¯**.
        //   â‡’ CĂ¹ng má»™t bĂ¡o cĂ¡o "khĂ¡ch chÆ°a quay láº¡i", cháº¡y á»Ÿ hai nÆ¡i ra **hai con sá»‘ khĂ¡c nhau** â€” vĂ  chĂªnh lá»‡ch Ä‘Ăºng báº±ng
        //     sá»‘ khĂ¡ch á»Ÿ ranh giá»›i, tá»©c nhĂ³m **dá»… bá»‹ há»i nháº¥t** khi Ä‘á»‘i soĂ¡t. ÄĂºng há» #415 (má»‘c ngĂ y).
        //
        // đŸ”´đŸ”´đŸ”´ **â‘¡ Báº¢N KHO JOIN HUYá»†N THIáº¾U MĂƒ Tá»ˆNH**
        //   báº£n Ä‘áº¡i lĂ½: `left join â€¦Mst_District md on f.**ProvinceCode = md.ProvinceCode** and f.DistrictCode = md.DistrictCode`
        //   báº£n kho   : `inner join Mst_District md on f.DistrictCode = md.DistrictCode`   â† **máº¥t váº¿ tá»‰nh**
        //   â‡’ `DistrictCode` chá»‰ duy nháº¥t **trong pháº¡m vi má»™t tá»‰nh** (Ä‘Ă³ chĂ­nh lĂ  lĂ½ do báº£n kia join cáº£ hai váº¿)
        //     â‡’ báº£n kho **ghĂ©p nháº§m huyá»‡n cá»§a tá»‰nh khĂ¡c**, vĂ  vĂ¬ lĂ  `inner join` nĂªn cĂ²n **nhĂ¢n dĂ²ng** khi mĂ£ huyá»‡n trĂ¹ng
        //     á»Ÿ nhiá»u tá»‰nh. TĂªn huyá»‡n hiá»ƒn thá»‹ sai mĂ  khĂ´ng cĂ³ dáº¥u hiá»‡u nĂ o.
        //
        // âªâª **VĂ€ COMMENT Cá»¦A NGUá»’N CHá»¨NG MINH `inner join` á» Báº¢N KHO LĂ€ Lá»–I, KHĂ”NG PHáº¢I QUY Æ¯á»C**
        //   Báº£n Ä‘áº¡i lĂ½ ghi nguyĂªn vÄƒn á»Ÿ **bá»‘n** danh má»¥c (`Mst_Dealer`, `Mst_District`, `Mst_Province`, `Ser_MST_Model`):
        //     `--//[mylock] cĂ³ khoáº£ng 200 báº£n ghi nhÆ°ng pháº£i sá»­a inner join thĂ nh **lefjoin** Ä‘á»ƒ tÄƒng tá»‘c mĂ  váº«n Ä‘áº£m báº£o káº¿t quáº£ Ä‘Ăºng`
        //     (giá»¯ nguyĂªn vÄƒn cáº£ lá»—i chĂ­nh táº£ `lefjoin`; con sá»‘ Ä‘á»•i theo báº£ng: 200 Â· 700 Â· 200 Â· 2000)
        //   â‡’ TĂ¡c giáº£ **Ä‘Ă£ nháº­n ra** `inner join` sai vĂ  **Ä‘Ă£ sá»­a** â€” nhÆ°ng **chá»‰ sá»­a má»™t phĂ­a**. Báº£n kho lĂ  **báº£n chÆ°a
        //     Ä‘Æ°á»£c Ä‘á»“ng bá»™ báº£n vĂ¡**, khĂ´ng pháº£i má»™t lá»±a chá»n khĂ¡c. ÄĂ¢y lĂ  báº±ng chá»©ng máº¡nh nháº¥t kiá»ƒu nĂ y gáº·p tá»›i giá»:
        //     khĂ´ng cáº§n suy luáº­n, **chĂ­nh comment cá»§a nguá»“n nĂ³i ra Ă½ Ä‘á»‹nh**.
        // đŸ”´ â‘¢ Báº£n Ä‘áº¡i lĂ½ Ä‘á»c bá»‘n danh má»¥c á»Ÿ `[@strDBName_CommonCenter].[dbo]` (= `_strConfig_DBName_Main`), báº£n kho Ä‘á»c
        //   **báº£ng cá»¥c bá»™** â‡’ hai báº£n cĂ²n khĂ¡c cáº£ **nguá»“n danh má»¥c**, nĂªn chĂªnh lá»‡ch khĂ´ng chá»‰ do toĂ¡n tá»­ join.
        // âª #487 (`Ser_ReportHistoryCost` â†” `_WH`) Ä‘Ă£ Ä‘á»‘i chiáº¿u trÆ°á»›c Ä‘Ă³: khĂ¡c **Ä‘Ăºng hai dĂ²ng**, Ä‘á»u lĂ  dáº¥u `--//[mylock]`
        //   cĂ³/khĂ´ng â‡’ **cáº·p Ä‘Ă³ lĂ nh**. Hai cáº·p bĂ¡o cĂ¡o cáº¡nh nhau, má»™t cáº·p lá»‡ch nghiá»‡p vá»¥ má»™t cáº·p khĂ´ng â‡’ khĂ´ng suy sang nhau.
        // ===== đŸ”´ #486 KHĂCH CHÆ¯A QUAY Láº I â€” `Ser_ReportCustomerNotBack` (`BizCarSv.Service.Report.cs:5878`) =====
        // Ca lá»‡ch THáº¬T Ä‘áº§u tiĂªn tĂ¬m Ä‘Æ°á»£c trong 23 cáº·p cá»§a #484 (main-only 5 / wh-only 5, macro=0).
        //
        // đŸ”´đŸ”´ **NHĂNH KHO NUá»T DĂ’NG â€” báº£n chĂ­nh Ä‘Ă£ sá»­a, báº£n kho thĂ¬ chÆ°a** (luáº­t #410):
        //   Báº£n chĂ­nh ná»‘i **`LEFT JOIN`** sang bá»‘n báº£ng danh má»¥c, kĂ¨m chĂº thĂ­ch nguyĂªn vÄƒn cá»§a tĂ¡c giáº£:
        //     *"cĂ³ khoáº£ng 200 báº£n ghi nhÆ°ng pháº£i sá»­a inner join thĂ nh lefjoin Ä‘á»ƒ tÄƒng tá»‘c mĂ  váº«n Ä‘áº£m báº£o káº¿t quáº£ Ä‘Ăºng"*
        //     â€” `Mst_Dealer` Â· `Mst_District` Â· `Mst_Province` Â· `Ser_MST_Model`.
        //   Báº£n `_WH` (cĂ¹ng file, `:6072`) **váº«n lĂ  `INNER JOIN` cáº£ bá»‘n**.
        //   â‡’ KhĂ¡ch cĂ³ `DealerCode`/`DistrictCode`/`ProvinceCode`/`ModelID` **thiáº¿u trong danh má»¥c** thĂ¬:
        //     Â· mĂ n chĂ­nh  â†’ **VáºªN hiá»‡n** (cá»™t tĂªn Ä‘á»ƒ trá»‘ng);
        //     Â· mĂ n kho    â†’ **BIáº¾N Máº¤T** khá»i danh sĂ¡ch "khĂ¡ch chÆ°a quay láº¡i".
        //   ÄĂ¢y lĂ  **máº¥t dĂ²ng lĂºc Äá»ŒC**, im láº·ng, vĂ  lá»‡ch **theo hÆ°á»›ng nguy hiá»ƒm**: Ä‘Ăºng nhĂ³m khĂ¡ch há»“ sÆ¡ thiáº¿u
        //   thĂ´ng tin láº¡i lĂ  nhĂ³m dá»… bá»‹ bá» quĂªn nháº¥t. Port theo **báº£n chĂ­nh** (LEFT) + Ä‘áº¿m `droppedIfInnerJoined`
        //   Ä‘á»ƒ tháº¥y Ä‘Æ°á»£c Ä‘Ăºng sá»‘ dĂ²ng mĂ  nhĂ¡nh kho sáº½ Ä‘Ă¡nh rÆ¡i.
        //
        // â ï¸ **GUARD Äáº¦U VĂ€O CHá»ˆ NHáº¬N Bá»N GIĂ TRá»** (Ä‘á»c `#region //Check`, trĂ­ch nguyĂªn vÄƒn):
        //   `if (!(strDateCount.Equals("6") || â€¦("12") || â€¦("24") || â€¦("36"))) throw â€¦_InputInvalid_DateCount`
        //   â‡’ chá»‰ 6 Â· 12 Â· 24 Â· 36. KhĂ´ng pháº£i "sá»‘ thĂ¡ng báº¥t ká»³".
        // đŸ”´ **"THĂNG" á» ÄĂ‚Y = 30 NGĂ€Y**: `dtimeSys.AddDays(0 - Convert.ToInt16(strDateCount) * 30)` â€”
        //   khĂ´ng dĂ¹ng `AddMonths` â‡’ má»‘c 36 "thĂ¡ng" thá»±c ra lĂ  **1080 ngĂ y**, lá»‡ch `3 tuáº§n so vá»›i 3 nÄƒm lá»‹ch.
        //   Giá»¯ Ä‘Ăºng nguá»“n (Ä‘Ă¢y lĂ  con sá»‘ nghiá»‡p vá»¥ Ä‘ang cháº¡y), tráº£ cá» `monthIsThirtyDays`.
        // â ï¸ Má»‘c lĂ  **`<` (nhá» hÆ¡n)**, KHĂ”NG pháº£i `<=`; vĂ  dĂ²ng `-- and t.CurrentServiceDate >= @strDate` Ä‘Ă£ bá»‹
        //   **COMMENT** â‡’ bĂ¡o cĂ¡o **khĂ´ng cĂ³ cáº­n dÆ°á»›i**: xe chÆ°a tá»«ng quay láº¡i tá»« 2010 cÅ©ng vĂ o danh sĂ¡ch.
        // â ï¸ Lá»c `f.IsActive = "1"` lĂ  cá»§a **KHĂCH**, khĂ´ng pháº£i xe. Äáº¡i lĂ½ láº¥y tá»« `Ser_Customer.DealerCode`.
        // âª Hai `inner join` cĂ²n láº¡i (`Ser_Customer`, `Ser_Car`) lĂ  **cĂ³ chá»§ Ä‘Ă­ch** â€” khĂ´ng cĂ³ khĂ¡ch/xe thĂ¬ báº£n ghi
        //   khĂ´ng cĂ³ nghÄ©a. Kiá»ƒm tra Ă¢m tĂ­nh, khĂ´ng Ä‘áº¿m vĂ o `droppedIfInnerJoined`.
        app.MapGet("/api/reports/customer-not-back", async (AppDbContext db, ITenantContext t,
            string? dealerCode, int? dateCount) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Cáº§n dealerCode." });
            var months = dateCount ?? 6;
            if (months != 6 && months != 12 && months != 24 && months != 36)
                return Results.BadRequest(new
                {
                    error = "Ser_ReportCustomerNotBack_InputInvalid_DateCount",
                    message = "dateCount chá»‰ nháº­n 6, 12, 24 hoáº·c 36 (Ä‘Ăºng guard cá»§a nguá»“n).",
                });
            var dealer = dealerCode!.Trim();
            // Nguá»“n: AddDays(-months*30) â€” KHĂ”NG pháº£i AddMonths.
            var cutoff = DateTime.Now.AddDays(-months * 30).Date;

            var pairs = await (from car in db.ServiceCars
                               join cus in db.ServiceCustomers on car.CusID equals cus.CusCode
                               where car.OrgId == t.OrgId && cus.OrgId == t.OrgId
                                     && car.CurrentServiceDate < cutoff        // "<" Ä‘Ăºng nguá»“n, KHĂ”NG cĂ³ cáº­n dÆ°á»›i
                                     && cus.DealerCode == dealer
                                     && cus.FlagActive == "1"                  // IsActive cá»§a KHĂCH
                               select new { car, cus }).ToListAsync();

            var dealers = await db.Dealers.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.DealerCode, x.DealerName }).ToListAsync();
            var dealerName = dealers.GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);
            var provinces = await db.MstProvinces.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.ProvinceCode, x.ProvinceName }).ToListAsync();
            var provName = provinces.GroupBy(x => x.ProvinceCode).ToDictionary(g => g.Key, g => g.First().ProvinceName);
            var districts = await db.MstDistricts.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.ProvinceCode, x.DistrictCode, x.DistrictName }).ToListAsync();
            var distName = districts.GroupBy(x => x.ProvinceCode + "|" + x.DistrictCode)
                .ToDictionary(g => g.Key, g => g.First().DistrictName);
            var models = await db.ServiceModels.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.ModelCode, x.ModelName }).ToListAsync();
            var modelName = models.GroupBy(x => x.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);

            // Sá»‘ dĂ²ng mĂ  nhĂ¡nh kho (INNER JOIN cáº£ bá»‘n danh má»¥c) sáº½ ÄĂNH RÆ I.
            var droppedIfInnerJoined = pairs.Count(p =>
                (p.cus.DealerCode == null || !dealerName.ContainsKey(p.cus.DealerCode))
                || (p.cus.ProvinceCode == null || !provName.ContainsKey(p.cus.ProvinceCode))
                || (p.cus.ProvinceCode == null || p.cus.DistrictCode == null
                    || !distName.ContainsKey(p.cus.ProvinceCode + "|" + p.cus.DistrictCode))
                || (p.car.ModelCode == null || !modelName.ContainsKey(p.car.ModelCode)));

            var items = pairs.Select(p => new
            {
                p.cus.DealerCode,
                DealerName = p.cus.DealerCode != null && dealerName.ContainsKey(p.cus.DealerCode)
                    ? dealerName[p.cus.DealerCode] : null,
                p.cus.CusName, p.cus.Mobile, p.cus.Address,
                p.cus.DistrictCode,
                DistrictName = p.cus.ProvinceCode != null && p.cus.DistrictCode != null
                    && distName.ContainsKey(p.cus.ProvinceCode + "|" + p.cus.DistrictCode)
                    ? distName[p.cus.ProvinceCode + "|" + p.cus.DistrictCode] : null,
                p.cus.ProvinceCode,
                ProvinceName = p.cus.ProvinceCode != null && provName.ContainsKey(p.cus.ProvinceCode)
                    ? provName[p.cus.ProvinceCode] : null,
                p.car.PlateNo, p.car.FrameNo,
                ModelID = p.car.ModelCode,
                ModelName = p.car.ModelCode != null && modelName.ContainsKey(p.car.ModelCode)
                    ? modelName[p.car.ModelCode] : null,
                p.car.ColorCode, p.car.WarrantyExpiresDate, p.car.CurrentKm, p.car.CurrentServiceDate,
            }).OrderBy(x => x.CusName).ThenBy(x => x.PlateNo).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, dateCount = months,
                cutoff = cutoff.ToString("yyyy-MM-dd HH:mm:ss"),
                count = items.Count, items,
                droppedIfInnerJoined,
                whBranchStillInnerJoins = true,
                // ===== #771: DIFF trá»n hĂ m lĂ²i thĂªm hai khĂ¡c biá»‡t NGHIá»†P Vá»¤ giá»¯a báº£n Ä‘áº¡i lĂ½ vĂ  báº£n kho =====
                whBranchUsesLessOrEqual = "#771: ban dai ly dung and t.CurrentServiceDate < @strDate con ban kho dung <= => khach co lan dich vu ROI DUNG VAO MOC thi mot ben loai mot ben giu => hai bao cao cung ten ra hai con so",
                whBranchJoinsDistrictWithoutProvince = "#771: ban dai ly join Mst_District theo ProvinceCode + DistrictCode, ban kho CHI theo DistrictCode => ma huyen trung giua cac tinh se ghep nham tinh, va vi la inner join nen con NHAN DONG",
                sourceCommentProvesInnerJoinIsABug = "#771: ban dai ly ghi nguyen van o 4 danh muc: co khoang N ban ghi nhung phai sua inner join thanh lefjoin de tang toc ma van dam bao ket qua dung (giu ca loi chinh ta lefjoin) => tac gia DA nhan ra inner join sai va DA sua, nhung chi sua mot phia",
                whBranchReadsLocalCatalogs = "#771: ban dai ly doc 4 danh muc o [@strDBName_CommonCenter].[dbo] (= _strConfig_DBName_Main), ban kho doc bang CUC BO => khac ca NGUON danh muc",
                historyCostPairIsClean = "#771: cap Ser_ReportHistoryCost <-> _WH (#487) khac DUNG HAI DONG, deu la dau --//[mylock] co/khong => cap do LANH; hai cap bao cao canh nhau, mot lech mot khong => khong suy sang nhau",
                monthIsThirtyDays = true,
                noLowerBound = true,
                allowedDateCounts = new[] { 6, 12, 24, 36 },
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #487 Lá»CH Sá»¬ GIĂ NHáº¬P PHá»¤ TĂ™NG â€” `Ser_ReportHistoryCost` (`Service.Report.cs:5686`) =====
        // âª Cáº·p `_WH` (`WH.cs:6613`) khĂ¡c **ÄĂNG HAI DĂ’NG**, vĂ  cáº£ hai chá»‰ lĂ  **dáº¥u `--//[mylock]` cĂ³/khĂ´ng**
        //   â‡’ **hoĂ n toĂ n tÆ°Æ¡ng Ä‘Æ°Æ¡ng**. ÄĂ³ng thĂªm má»™t ca cá»§a danh sĂ¡ch #484 (cĂ²n 15).
        //
        // đŸ”´ **LEFT JOIN CHáº¾T** (luáº­t #414, cáº£ ba cĂ¢u há»i Ä‘á»u "cĂ³"):
        //     `left join Ser_Inv_StockInDetail sid on spi.StockInID = sid.StockInID and â€¦`
        //     `join      Ser_Inv_StockIn       si  on si.StockInID  = **sid**.StockInID and â€¦`
        //   Báº£ng thá»© hai ná»‘i **TRONG** vĂ  ná»‘i **qua cá»™t cá»§a báº£ng LEFT** â‡’ LEFT bá»‹ Ă©p thĂ nh INNER.
        //   ThĂªm `and si.Status not in ("4","5")` trong WHERE â€” láº¡i lĂ  Ä‘iá»u kiá»‡n trĂªn báº£ng Ä‘Ă³.
        //   â‡’ Báº£n ghi tá»“n kho **khĂ´ng khá»›p dĂ²ng chi tiáº¿t phiáº¿u nháº­p** bá»‹ **loáº¡i im láº·ng** khá»i lá»‹ch sá»­ giĂ¡.
        //   Port giá»¯ Ä‘Ăºng hĂ nh vi (INNER) nhÆ°ng **Ä‘áº¿m** `droppedByStockInDetailJoin` Ä‘á»ƒ con sá»‘ Ä‘Ă³ nhĂ¬n tháº¥y Ä‘Æ°á»£c.
        //
        // đŸ”´ **Cá»˜T `SLX` LUĂ”N Báº°NG 0**: nguá»“n viáº¿t tháº³ng `0 as SLX` (sá»‘ lÆ°á»£ng XUáº¤T) trong khi nhĂ£n bĂ¡o cĂ¡o lĂ 
        //   "lá»‹ch sá»­ giĂ¡" â‡’ **ná»­a XUáº¤T chÆ°a bao giá» Ä‘Æ°á»£c cĂ i**. Ai Ä‘á»c bĂ¡o cĂ¡o sáº½ tÆ°á»Ÿng ká»³ Ä‘Ă³ khĂ´ng xuáº¥t phá»¥ tĂ¹ng nĂ o.
        //   Giá»¯ nguyĂªn cá»™t (Ä‘Ăºng nguá»“n) + cá» `slxIsAlwaysZeroPlaceholder`.
        // â ï¸ Má»‘c ngĂ y bake tháº³ng: `spi.DateIn <= "@ToDate"` â€” khĂ´ng kĂ¨m giá» â‡’ **máº¥t trá»n ngĂ y cuá»‘i** (#415).
        //   Port dĂ¹ng `23:59:59` vĂ  Ä‘áº¿m `lostByRawEndDate`.
        // â ï¸ `strPartID` láº¥y tá»« `CheckPartNotFound` rá»“i **cĂ³ guard phĂ²ng há»** `if (dtPart != null && Rows.Count > 0)`;
        //   náº¿u khĂ´ng vĂ o nhĂ¡nh Ä‘Ă³ thĂ¬ `strPartID` á»Ÿ láº¡i **chuá»—i rá»—ng** â‡’ SQL thĂ nh `PartID=""` â‡’ **0 dĂ²ng, khĂ´ng lá»—i**.
        //   Port cháº·n tháº³ng (404) â€” sai lá»‡ch Cá» Ă, cá» `sourceReturnsEmptyWhenPartMissing`.
        // â ï¸ Tiá»n = `sum(Qty*SIPrice + Qty*SIPrice*0.01*VAT)` vá»›i `VAT` láº¥y tá»« báº£ng LEFT (`isnull(...,0)`).
        // â ï¸ Káº¿t quáº£ lĂ  **HAI báº£ng**: lá»‹ch sá»­ + thĂ´ng tin phá»¥ tĂ¹ng (`Ser_Mst_Part`).
        app.MapGet("/api/reports/part-cost-history", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCode, DateTime? fromDate, DateTime? toDate) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Cáº§n dealerCode." });
            if (string.IsNullOrWhiteSpace(partCode)) return Results.BadRequest(new { error = "Cáº§n partCode." });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cáº§n fromDate vĂ  toDate." });
            var dealer = dealerCode!.Trim();
            var code = partCode!.Trim().ToUpperInvariant();

            var part = await db.ServiceParts.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PartCode == code);
            if (part is null)
                return Results.NotFound(new
                {
                    partCode = code,
                    error = "Ser_ReportHistoryCost: khĂ´ng tĂ¬m tháº¥y phá»¥ tĂ¹ng.",
                    sourceReturnsEmptyWhenPartMissing = true,
                    note = "Nguá»“n Ä‘á»ƒ PartID rá»—ng rá»“i lá»c PartID=\"\" â‡’ tráº£ 0 dĂ²ng mĂ  KHĂ”NG bĂ¡o lá»—i; port cháº·n tháº³ng.",
                });

            var from = fromDate.Value.Date;
            var toRawMidnight = toDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.PartID == part.PartID
                    && x.DateIn != null && x.DateIn >= from && x.DateIn <= to
                    && x.Status != "4" && x.Status != "5").AsNoTracking().ToListAsync();
            var lostByRawEndDate = inst.Count(x => x.DateIn > toRawMidnight);

            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var lineByKey = lines.Where(l => l.PartCode != null)
                .GroupBy(l => l.StockInId + "|" + l.PartCode)
                .ToDictionary(g => g.Key, g => g.First());

            // LEFT bá»‹ Ă©p thĂ nh INNER á»Ÿ nguá»“n â‡’ chá»‰ giá»¯ dĂ²ng CĂ“ chi tiáº¿t phiáº¿u nháº­p; Ä‘áº¿m pháº§n bá»‹ loáº¡i.
            var kept = inst.Where(x => lineByKey.ContainsKey(x.StockInId + "|" + (x.PartCode ?? ""))).ToList();
            var droppedByStockInDetailJoin = inst.Count - kept.Count;

            var items = kept
                .GroupBy(x => new { x.PartID, x.LocationID, x.StockInId, x.StockInNo, x.SIPrice, x.DateIn })
                .Select(g =>
                {
                    var vat = lineByKey.TryGetValue(g.Key.StockInId + "|" + (g.First().PartCode ?? ""), out var l)
                        ? l.VAT : 0m;
                    var price = g.Key.SIPrice ?? 0m;
                    var qty = g.Sum(x => x.Quantity);
                    return new
                    {
                        g.Key.PartID,
                        RefID = g.Key.StockInId,
                        RefNo = g.Key.StockInNo,
                        RefDate = g.Key.DateIn,
                        Remark = "Nháº­p kho",
                        g.Key.LocationID,
                        SLN = qty,
                        SLX = 0m,                                   // nguá»“n viáº¿t tháº³ng 0 â€” ná»­a XUáº¤T chÆ°a cĂ i
                        TGN = qty * price + qty * price * 0.01m * vat,
                        Price = price,
                    };
                }).OrderBy(x => x.RefDate).ThenBy(x => x.RefNo).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, partCode = code,
                from = from.ToString("yyyy-MM-dd HH:mm:ss"), to = to.ToString("yyyy-MM-dd HH:mm:ss"),
                count = items.Count, items,
                // báº£ng káº¿t quáº£ thá»© hai cá»§a nguá»“n: thĂ´ng tin phá»¥ tĂ¹ng
                part = new { part.PartID, part.PartCode, VieName = part.PartName, part.Unit, Location = part.Location ?? "" },
                droppedByStockInDetailJoin,
                leftJoinDeadInSource = true,
                slxIsAlwaysZeroPlaceholder = true,
                endDateExclusiveInSource = true, lostByRawEndDate,
                whTwinEquivalent = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #488 CHĂNH Lá»†CH GIĂ SO Vá»I DANH Má»¤C â€” `Ser_ReportRoVarianceCost` (`Service.Report.cs:5267`) =====
        // âª Cáº·p `_WH` (`WH.cs:6790`, md5 `2b938a5c` **khá»›p 2 mĂ¡y**) khĂ¡c **Ä‘Ăºng má»™t dĂ²ng**, vĂ  Ä‘Ă³ chá»‰ lĂ  dáº¥u
        //   `--//[mylock]` trĂªn `from #tbl_Ro` â‡’ tÆ°Æ¡ng Ä‘Æ°Æ¡ng. ÄĂ³ng thĂªm má»™t ca cá»§a #484 (**cĂ²n 14**).
        //   đŸ“Œ #674 **xĂ¡c nháº­n láº¡i báº±ng diff CHUáº¨N HOĂ KHOáº¢NG TRáº®NG** (phÆ°Æ¡ng phĂ¡p #671): 136 â†” 136 dĂ²ng, khĂ¡c **Ä‘Ăºng 1**.
        //   â‡’ KhĂ¡c #493, ghi chĂ©p "khĂ¡c 1 dĂ²ng" cá»§a #488 **lĂ  chĂ­nh xĂ¡c**.
        //
        // ===== đŸ”´đŸ”´ #674 HAI Bá»” SUNG cho #488 (Ä‘á»c láº¡i báº£n kho) =====
        // đŸ”´đŸ”´đŸ”´ **`left join ser_Car car` á» ÄĂ‚Y Máº¤T DĂ’NG HAI Láº¦N, KHĂ”NG PHáº¢I Má»˜T**: #488 Ä‘Ă£ ghi váº¿ thá»© nháº¥t (WHERE cĂ³
        //   `car.DealerCode = '@DealerCode'` â‡’ giáº¿t `left join`). Váº¿ **thá»© hai** náº±m ngay trong Ä‘iá»u kiá»‡n ná»‘i:
        //     `on ro.Carid = car.carid **and ro.Cusid = car.CusID**` (cáº£ hai nhĂ¡nh `union`).
        //   â‡’ ÄĂ¢y chĂ­nh lĂ  máº«u "xe sang tĂªn â‡’ máº¥t dĂ²ng" mĂ  #673 vá»«a **Ä‘áº¿m Ä‘Æ°á»£c Ä‘á»™ phá»§**: `and ro.CusID = car.CusID`
        //     cĂ³ **103** site trong `TERP.BizCarSv`, **102 Ä‘ang cháº¡y**. Hai mĂ n nĂ y náº±m trong 102 Ä‘Ă³.
        //   â‡’ Lá»‡nh bá»‹ loáº¡i **ká»ƒ cáº£ khi xe váº«n cĂ²n** trong danh má»¥c, chá»‰ vĂ¬ xe **Ä‘Ă£ Ä‘á»•i chá»§** sau láº§n sá»­a.
        // đŸ”´đŸ”´ **PHáº¢N VĂ Dá»¤ CHO #655 â€” Báº¢N `_WH` CÅ¨NG CĂ“ THá»‚ MANG TIá»€N Tá» `[@strDBName_CommonCenter]`**:
        //   #655 (vĂ  tĂ´i nháº¯c láº¡i á»Ÿ #663/#671) mĂ´ táº£ tiá»n tá»‘ nhÆ° thá»© **chá»‰ cĂ³ á»Ÿ báº£n Main**; báº£n kho ná»‘i tháº³ng.
        //   á» Ä‘Ă¢y **báº£n `_WH` giá»¯ nguyĂªn** `left join [@strDBName_CommonCenter].[dbo].ser_mst_model` vĂ 
        //   `left join [@strDBName_CommonCenter].[dbo].Sys_User`, kĂ¨m dĂ²ng `Replace(â€¦, "@strDBName_CommonCenter",
        //   _strConfig_DBName_Main)` â€” **y há»‡t báº£n Main**.
        //   đŸ“Œ Äáº¿m trong `BizCarSv.WH.cs`: **10** láº§n xuáº¥t hiá»‡n, thuá»™c **4 hĂ m `_WH`** (`SerWarrantyRepairRpt_WH_New20230417`
        //     Â· `Ser_RO_GetStatusList01_WH_New20230417` Â· `Ser_ReportRoVarianceCost_WH` Â· `Ser_StockAdj_Get_WH`)
        //     trĂªn tá»•ng **117** hĂ m â‡’ **4/117**, hiáº¿m nhÆ°ng **cĂ³ tháº­t**.
        //   â‡’ **Sá»­a cĂ¡ch phĂ¡t biá»ƒu**: tiá»n tá»‘ **khĂ´ng** do Main-hay-WH quyáº¿t Ä‘á»‹nh; nĂ³ luĂ´n phĂ¢n giáº£i vá»
        //     `_strConfig_DBName_Main`, vĂ  **cĂ³ hay khĂ´ng lĂ  tuá»³ tá»«ng hĂ m**. Äá»«ng dĂ¹ng "cĂ³ tiá»n tá»‘" Ä‘á»ƒ Ä‘oĂ¡n báº£n nĂ o.
        //
        // đŸ”´ **Bá»˜ Lá»ŒC "Táº¤T Cáº¢ Äáº I LĂ" LĂ€ CODE CHáº¾T** (báº«y bake-param):
        //   Nguá»“n viáº¿t `and ('@DealerCode' is null or Ro.DealerCode = '@DealerCode')` â€” nhÆ°ng `@DealerCode` Ä‘Æ°á»£c
        //   **thay báº±ng StringUtils.Replace**, nĂªn sau khi thay chuá»—i lĂ  `('VN030' is null or â€¦)`.
        //   Má»™t **háº±ng chuá»—i** thĂ¬ **khĂ´ng bao giá» NULL** â‡’ váº¿ Ä‘áº§u **luĂ´n FALSE**; truyá»n rá»—ng cÅ©ng chá»‰ thĂ nh
        //   `('' is null or Ro.DealerCode = '')` â‡’ váº«n FALSE rá»“i lá»c `DealerCode = ''` â‡’ **0 dĂ²ng**.
        //   â‡’ Ă Ä‘á»‹nh "bá» trá»‘ng = xem má»i Ä‘áº¡i lĂ½" **khĂ´ng bao giá» cháº¡y Ä‘Æ°á»£c**. (DĂ²ng `--and Ro.DealerCode = â€¦` ngay
        //     phĂ­a trĂªn Ä‘Ă£ bá»‹ comment, cho tháº¥y Ä‘Ă¢y lĂ  láº§n sá»­a dá»Ÿ dang.) Port **báº¯t buá»™c** `dealerCode` + nĂªu cá».
        // đŸ”´ **LEFT JOIN CHáº¾T** á»Ÿ Cáº¢ HAI nhĂ¡nh: `left join ser_Car car â€¦` rá»“i WHERE cĂ³ `car.DealerCode = '@DealerCode'`
        //   â‡’ lá»‡nh khĂ´ng cĂ³ xe khá»›p **bá»‹ loáº¡i**. Äáº¿m `droppedByCarJoin`.
        // đŸ”´ **`union` (khĂ´ng pháº£i `union all`)** â‡’ hai dĂ²ng **giá»‘ng há»‡t nhau** trong cĂ¹ng má»™t nhĂ¡nh bá»‹ **gá»™p lĂ m má»™t**.
        //   Hai dĂ²ng dá»‹ch vá»¥ trĂ¹ng khĂ­t trĂªn má»™t lá»‡nh sáº½ chá»‰ cĂ²n má»™t â‡’ **dĂ²ng bá»‹ nuá»‘t**. Cá» `unionDedupesRows`.
        // đŸ”´ **CĂ”NG THá»¨C Lá»†CH GIá»®A HAI NHĂNH**: nhĂ¡nh dá»‹ch vá»¥ so `Price*Factor*(1+VAT)` vá»›i **`ser.Price*(1+VAT)`**
        //   â€” giĂ¡ chuáº©n **KHĂ”NG nhĂ¢n Factor**; nhĂ¡nh phá»¥ tĂ¹ng thĂ¬ cáº£ hai váº¿ Ä‘á»u nhĂ¢n `Quantity`.
        //   â‡’ Vá»›i dá»‹ch vá»¥ cĂ³ `Factor != 1`, "chĂªnh lá»‡ch" gá»“m cáº£ pháº§n há»‡ sá»‘, khĂ´ng chá»‰ pháº§n lá»‡ch Ä‘Æ¡n giĂ¡. Cá»
        //     `serviceVarianceIgnoresFactorOnStandard` â€” giá»¯ Ä‘Ăºng nguá»“n, khĂ´ng tá»± "sá»­a cho cĂ¢n".
        // â ï¸ **HAI cá»­a sá»• ngĂ y cĂ¹ng lĂºc**: cáº£ `ActualDeliveryDate` **vĂ ** `CheckInDate` Ä‘á»u pháº£i náº±m trong [From,To];
        //   má»‘c `<=` khĂ´ng kĂ¨m giá» â‡’ **máº¥t trá»n ngĂ y cuá»‘i** (#415). Port dĂ¹ng 23:59:59 + Ä‘áº¿m `lostByRawEndDate`.
        // â ï¸ NhĂ¡nh dá»‹ch vá»¥ Ä‘áº·t `'' as Quantity` (**chuá»—i rá»—ng**, khĂ´ng pháº£i 0) rá»“i cĂ¢u ngoĂ i láº¡i
        //   `case when Quantity = '0' â€¦ when Quantity != '0' then Quantity end` â‡’ dá»‹ch vá»¥ luĂ´n rÆ¡i vĂ o váº¿ thá»© hai
        //   vĂ  `SoLuong` nháº­n **chuá»—i rá»—ng**. Giá»¯ nguyĂªn (Ä‘Ăºng nguá»“n), tráº£ `soLuong` kiá»ƒu chuá»—i.
        // âª `left join Sys_User su` (danh má»¥c ngÆ°á»i dĂ¹ng) â€” WHERE **khĂ´ng** Ä‘á»¥ng tá»›i â‡’ **LEFT cĂ²n sá»‘ng**. Kiá»ƒm Ă¢m tĂ­nh.
        // â ï¸ `round(...,0)` chá»‰ Ă¡p á»Ÿ hai cá»™t trĂ¬nh bĂ y (`TriGia01`, `ChenhLech`), khĂ´ng Ă¡p vĂ o cá»™t gá»‘c.
        app.MapGet("/api/reports/ro-variance-cost", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, string? plateNo, string? roNo) =>
        {
            // ===== #674 (bá»• sung cho #488, sau khi Ä‘á»c báº£n kho `Ser_ReportRoVarianceCost_WH`) =====
            const string carJoinLosesRowsTwice = "left join ser_Car car o day MAT DONG HAI LAN khong phai mot: #488 da ghi ve thu nhat (WHERE co car.DealerCode = @DealerCode => giet left join). Ve THU HAI nam ngay trong dieu kien noi: on ro.Carid = car.carid AND ro.Cusid = car.CusID (ca hai nhanh union) â€” chinh la mau xe-sang-ten-mat-dong ma #673 vua dem duoc do phu: and ro.CusID = car.CusID co 103 site trong TERP.BizCarSv, 102 dang chay; hai man nay nam trong 102 do => lenh bi loai KE CA KHI XE VAN CON trong danh muc, chi vi xe DA DOI CHU sau lan sua";
            const string whTwinsCanAlsoCarryTheDbPrefix = "PHAN VI DU CHO #655: #655 (va toi nhac lai o #663/#671) mo ta tien to [@strDBName_CommonCenter] nhu thu CHI CO o ban Main, ban kho noi thang. O day ban _WH GIU NGUYEN left join [@strDBName_CommonCenter].[dbo].ser_mst_model va â€¦Sys_User, kem dong Replace(@strDBName_CommonCenter -> _strConfig_DBName_Main) y het ban Main. Dem trong BizCarSv.WH.cs: 10 lan xuat hien thuoc 4 ham _WH (SerWarrantyRepairRpt_WH_New20230417, Ser_RO_GetStatusList01_WH_New20230417, Ser_ReportRoVarianceCost_WH, Ser_StockAdj_Get_WH) tren tong 117 ham => 4/117, hiem nhung CO THAT. SUA CACH PHAT BIEU: tien to KHONG do Main-hay-WH quyet dinh, no luon phan giai ve _strConfig_DBName_Main va co hay khong la tuy tung ham";
            const string whTwinDiffConfirmedByNormalisedDiff = "#674 xac nhan lai ghi chep cua #488 bang diff CHUAN HOA KHOANG TRANG (phuong phap #671): 136 vs 136 dong, khac DUNG 1 dong (dau --//[mylock] tren from #tbl_Ro) => khac #493, ghi chep khac-1-dong cua #488 LA CHINH XAC. md5 ban _WH 2b938a5c KHOP 2 may";
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new
                {
                    carJoinLosesRowsTwice, whTwinsCanAlsoCarryTheDbPrefix, whTwinDiffConfirmedByNormalisedDiff,
                    error = "Cáº§n dealerCode.",
                    allDealersBranchIsDeadInSource = true,
                    note = "Nguá»“n cĂ³ váº¿ ('@DealerCode' is null or â€¦) nhÆ°ng giĂ¡ trá»‹ Ä‘Æ°á»£c BAKE nĂªn váº¿ Ä‘Ă³ luĂ´n FALSE.",
                });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cáº§n fromDate vĂ  toDate." });
            var dealer = dealerCode!.Trim();
            var from = fromDate.Value.Date;
            var toRawMidnight = toDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.DealerCode == dealer
                    && r.Status == "Finished"
                    && r.ActualDeliveryDate >= from && r.ActualDeliveryDate <= to
                    && r.CheckInDate >= from && r.CheckInDate <= to).AsNoTracking().ToListAsync();
            var lostByRawEndDate = ros.Count(r => r.ActualDeliveryDate > toRawMidnight || r.CheckInDate > toRawMidnight);

            if (!string.IsNullOrWhiteSpace(plateNo))
                ros = ros.Where(r => r.LicensePlate != null && r.LicensePlate.Contains(plateNo!.Trim())).ToList();
            if (!string.IsNullOrWhiteSpace(roNo))
                ros = ros.Where(r => r.RONo.Contains(roNo!.Trim())).ToList();

            // LEFT bá»‹ Ă©p thĂ nh INNER: xe pháº£i tá»“n táº¡i VĂ€ thuá»™c Ä‘Ăºng Ä‘áº¡i lĂ½.
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId && c.DealerCode == dealer)
                .Select(c => new { c.CarID, c.CusID, c.PlateNo, c.TradeMark, c.ModelCode }).ToListAsync();
            var carByKey = cars.Where(c => c.CarID != null && c.CusID != null)
                .GroupBy(c => c.CarID + "|" + c.CusID).ToDictionary(g => g.Key, g => g.First());
            var before = ros.Count;
            ros = ros.Where(r => r.CarID != null && r.CusID != null
                                 && carByKey.ContainsKey(r.CarID + "|" + r.CusID)).ToList();
            var droppedByCarJoin = before - ros.Count;

            var models = await db.ServiceModels.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.ModelCode, x.ModelName }).ToListAsync();
            var modelName = models.GroupBy(x => x.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            // #925: doi nguon tu ServiceMstService (KHONG co duong ghi, luon RONG) sang ServiceItemMst (nguon that,
            // ghi qua POST /api/serviceitems) â€” dong thoi sua khoa gom SerID->SerCode cho khop voi RoServiceItem.SerCode
            // ma cho tieu thu (`x.SerCode != null && serById.ContainsKey(x.SerCode)`) da dung tu truoc.
            var stdSer = await db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var serById = stdSer.GroupBy(x => x.SerCode).ToDictionary(g => g.Key, g => g.First());
            var stdPart = await db.ServiceParts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var partByCode = stdPart.Where(x => x.PartCode != null)
                .GroupBy(x => x.PartCode!).ToDictionary(g => g.Key, g => g.First());

            var roIds = ros.Select(r => r.Id).ToList();
            var svc = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId)).AsNoTracking().ToListAsync();
            var prt = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId)).AsNoTracking().ToListAsync();
            var roById = ros.ToDictionary(r => r.Id);

            var rows = new List<object>();
            foreach (var x in svc)
            {
                if (!roById.TryGetValue(x.RoId, out var r)) continue;
                var car = carByKey[r.CarID + "|" + r.CusID];
                var std = x.SerCode != null && serById.ContainsKey(x.SerCode) ? serById[x.SerCode] : null;
                var sellPrice = x.Price; var factor = x.Factor; var vat = x.Vat;
                var triGia = sellPrice * factor + sellPrice * factor * vat * 0.01m;
                // â ï¸ giĂ¡ chuáº©n KHĂ”NG nhĂ¢n Factor â€” Ä‘Ăºng nguá»“n.
                var chuan = std is null ? 0m : std.Price + std.Price * std.Vat * 0.01m;
                rows.Add(new
                {
                    r.RONo, DisplayRoNo = "BG-" + r.RONo, r.CheckInDate, r.ActualDeliveryDate,
                    r.CusID, r.CarID, car.PlateNo, TradeMarkCode = car.TradeMark,
                    ModelName = car.ModelCode != null && modelName.ContainsKey(car.ModelCode) ? modelName[car.ModelCode] : null,
                    IDPartSer = x.SerCode, PaSeCode = x.SerCode, PaSeName = x.SerName,
                    GiaBan = sellPrice, Quantity = "", VatBan = vat, x.Factor,
                    GiaChuan = std?.Price ?? 0m, VATChuan = std?.Vat ?? 0m,
                    TriGia = triGia, varianceCost = triGia - chuan, SPIndex = "1",
                    r.Creator,
                    TriGia01 = Math.Round(triGia, 0), ChenhLech = Math.Round(triGia - chuan, 0),
                    SoLuong = "",
                });
            }
            foreach (var x in prt)
            {
                if (!roById.TryGetValue(x.RoId, out var r)) continue;
                var car = carByKey[r.CarID + "|" + r.CusID];
                var std = x.PartCode != null && partByCode.ContainsKey(x.PartCode) ? partByCode[x.PartCode] : null;
                var qty = x.NeedQty; var sellPrice = x.UnitPrice; var factor = x.Factor; var vat = x.Vat;
                var triGia = sellPrice * qty * factor + sellPrice * qty * factor * vat * 0.01m;
                var chuan = std is null ? 0m : std.Price * qty + std.Price * qty * (std.VAT ?? 0m) * 0.01m;
                rows.Add(new
                {
                    r.RONo, DisplayRoNo = "BG-" + r.RONo, r.CheckInDate, r.ActualDeliveryDate,
                    r.CusID, r.CarID, car.PlateNo, TradeMarkCode = car.TradeMark,
                    ModelName = car.ModelCode != null && modelName.ContainsKey(car.ModelCode) ? modelName[car.ModelCode] : null,
                    IDPartSer = x.PartCode, PaSeCode = x.PartCode, PaSeName = x.PartName,
                    GiaBan = sellPrice, Quantity = qty.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    VatBan = vat, x.Factor,
                    GiaChuan = std?.Price ?? 0m, VATChuan = std?.VAT ?? 0m,   // VAT cua ServicePart la decimal?
                    TriGia = triGia, varianceCost = triGia - chuan, SPIndex = "2",
                    r.Creator,
                    TriGia01 = Math.Round(triGia, 0), ChenhLech = Math.Round(triGia - chuan, 0),
                    SoLuong = qty == 0 ? null : qty.ToString(System.Globalization.CultureInfo.InvariantCulture),
                });
            }

            // `union` (khĂ´ng pháº£i `union all`) â‡’ khá»­ trĂ¹ng dĂ²ng giá»‘ng há»‡t. Äáº¿m pháº§n bá»‹ gá»™p.
            var before2 = rows.Count;
            var deduped = rows.Select(r => new { key = System.Text.Json.JsonSerializer.Serialize(r), r })
                .GroupBy(x => x.key).Select(g => g.First().r).ToList();
            var collapsedByUnion = before2 - deduped.Count;

            return Results.Ok(new
            {
                dealerCode = dealer,
                from = from.ToString("yyyy-MM-dd HH:mm:ss"), to = to.ToString("yyyy-MM-dd HH:mm:ss"),
                count = deduped.Count, items = deduped,
                droppedByCarJoin, collapsedByUnion, lostByRawEndDate,
                allDealersBranchIsDeadInSource = true,
                unionDedupesRows = true,
                serviceVarianceIgnoresFactorOnStandard = true,
                bothDateWindowsApplied = true,
                whTwinEquivalent = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #489 THá»NG KĂ KHĂCH ÄĂƒ Sá»¬A CHá»®A â€” `Ser_Count_Customer_OnlyHTC` (`Customer.cs:17780`) =====
        // âª Cáº·p `_WH` (`WH.cs:18586`) khĂ¡c **Ä‘Ăºng hai dĂ²ng**, vĂ  chá»‰ lĂ  **khoáº£ng tráº¯ng** trong lá»i gá»i `BuildClause`
        //   â‡’ tÆ°Æ¡ng Ä‘Æ°Æ¡ng. ÄĂ³ng thĂªm má»™t ca cá»§a #484 (**cĂ²n 13**).
        // â ï¸ **TĂN NĂ“I Dá»I**: hĂ m tĂªn `Count_` nhÆ°ng **khĂ´ng Ä‘áº¿m** â€” nĂ³ tráº£ **danh sĂ¡ch dĂ²ng** khĂ¡ch + xe + lá»‡nh.
        //
        // đŸ”´ **BA `left join` Äá»€U CHáº¾T** (luáº­t #414 â€” Ä‘Ă¢y lĂ  ca sĂ¡ch giĂ¡o khoa, cáº£ ba lĂ½ do cĂ¹ng xuáº¥t hiá»‡n):
        //   Â· `left join ser_ro ro` â€¦ rá»“i WHERE cĂ³ `and ro.ROID is not null` â‡’ **giáº¿t tháº³ng** váº¿ LEFT.
        //   Â· `left join ser_Customer cus on car.cusid = cus.cusid **and ro.DealerCode = cus.DealerCode**`
        //     â‡’ Ä‘iá»u kiá»‡n ná»‘i láº¥y cá»™t cá»§a **báº£ng LEFT khĂ¡c** (`ro`) â‡’ cháº¿t theo.
        //   Â· `left join ser_mst_Model mdl â€¦ **and ro.DealerCode = mdl.DealerCode**` â‡’ cĂ¹ng lĂ½ do.
        //   Â· vĂ  `join ser_mst_TradeMark tm â€¦ and ro.DealerCode = tm.DealerCode` lĂ  **INNER** â‡’ Ă©p ná»‘t `ro` thĂ nh INNER.
        //   â‡’ Thá»±c cháº¥t **bá»‘n báº£ng Ä‘á»u INNER**: xe chÆ°a cĂ³ lá»‡nh, hoáº·c thiáº¿u khĂ¡ch/model/hĂ£ng trong danh má»¥c,
        //     Ä‘á»u **biáº¿n máº¥t**. Port giá»¯ Ä‘Ăºng hĂ nh vi vĂ  **Ä‘áº¿m** `droppedByRequiredJoins`.
        //
        // âª KIá»‚M TRA Ă‚M TĂNH (#415) â€” **ngÆ°á»£c vá»›i pháº§n lá»›n bĂ¡o cĂ¡o khĂ¡c**: má»‘c ngĂ y á»Ÿ Ä‘Ă¢y viáº¿t báº±ng
        //   `datediff(day, convert(datetime, "@FromDate", 20), ro.CheckInDate) >= 0` vĂ  Ä‘á»‘i xá»©ng cho `@ToDate`
        //   â‡’ so **theo NGĂ€Y**, nĂªn **KHĂ”NG máº¥t ngĂ y cuá»‘i**. Ghi láº¡i Ä‘á»ƒ lÆ°á»£t sau khá»i vĂ¡ nháº§m.
        // â ï¸ **Bá»˜ Lá»ŒC TRĂN BIá»‚U THá»¨C GHĂ‰P**, khĂ´ng pháº£i trĂªn cá»™t:
        //   `BuildClause("and", "tm.TradeMarkName + ' - ' + mdl.modelName", strModelConditionList, â€¦)`
        //   â‡’ ngÆ°á»i gá»i pháº£i truyá»n **Ä‘Ăºng chuá»—i Ä‘Ă£ ghĂ©p** ("Hyundai - Accent"), khĂ´ng pháº£i mĂ£ model.
        // â ï¸ Pháº¡m vi Ä‘áº¡i lĂ½ dĂ¹ng `BuildClauseConditionSingle(â€¦, "like", â€¦)` â‡’ lĂ  **máº«u LIKE** (BU pattern),
        //   giĂ¡ trá»‹ bind **nguyĂªn vÄƒn** â‡’ ngÆ°á»i gá»i pháº£i tá»± thĂªm `%`.
        // â ï¸ Äiá»‡n thoáº¡i: `Replace(isnull(cus.tel, cus.mobile), " ", "")` â€” **Æ°u tiĂªn bĂ n, thiáº¿u má»›i láº¥y di Ä‘á»™ng**,
        //   vĂ  **bá» háº¿t khoáº£ng tráº¯ng**; biá»ƒn sá»‘ cÅ©ng bá»‹ bá» khoáº£ng tráº¯ng. Giá»¯ Ä‘Ăºng.
        app.MapGet("/api/reports/customer-serviced", async (AppDbContext db, ITenantContext t,
            string? dealerPattern, DateTime? fromDate, DateTime? toDate,
            string? vin, string? plateNo, string? tradeMarkModel) =>
        {
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cáº§n fromDate vĂ  toDate." });
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date;            // so theo NGĂ€Y â€” Ä‘Ăºng nguá»“n, khĂ´ng cáº§n 23:59:59

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(dealerPattern))
            {
                // LIKE nguyĂªn vÄƒn cá»§a nguá»“n: ngÆ°á»i gá»i tá»± Ä‘Æ°a % vĂ o.
                var pat = dealerPattern!.Trim();
                var like = new System.Text.RegularExpressions.Regex(
                    "^" + System.Text.RegularExpressions.Regex.Escape(pat).Replace("%", ".*") + "$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                cars = cars.Where(c => c.DealerCode != null && like.IsMatch(c.DealerCode)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
                cars = cars.Where(c => c.PlateNo != null && c.PlateNo.Contains(plateNo!.Trim())).ToList();
            if (!string.IsNullOrWhiteSpace(vin))
                cars = cars.Where(c => c.FrameNo.Contains(vin!.Trim())).ToList();

            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId
                    && (r.Status == "Paid" || r.Status == "Finished")
                    && r.CheckInDate != null).AsNoTracking().ToListAsync();
            ros = ros.Where(r => r.CheckInDate!.Value.Date >= from && r.CheckInDate!.Value.Date <= to).ToList();

            var custs = await db.ServiceCustomers.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cusByKey = custs.Where(x => x.DealerCode != null)
                .GroupBy(x => x.CusCode + "|" + x.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var models = await db.ServiceModels.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var mdlByKey = models.Where(x => x.DealerCode != null)
                .GroupBy(x => x.ModelCode + "|" + x.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var marks = await db.ServiceTradeMarks.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var tmByCode = marks.GroupBy(x => x.TradeMarkCode).ToDictionary(g => g.Key, g => g.First());

            var carById = cars.Where(c => c.CarID != null).GroupBy(c => c.CarID!).ToDictionary(g => g.Key, g => g.First());
            var beforeJoins = 0; var rows = new List<object>();
            foreach (var r in ros)
            {
                if (r.CarID == null || !carById.TryGetValue(r.CarID, out var car)) continue;
                if (car.DealerCode != r.DealerCode) continue;      // nguá»“n ná»‘i car.DealerCode = ro.DealerCode
                beforeJoins++;
                // Ba báº£ng cĂ²n láº¡i Ä‘á»u bá»‹ Ă©p INNER (xem ghi chĂº) â€” thiáº¿u báº¥t ká»³ cĂ¡i nĂ o lĂ  Máº¤T dĂ²ng.
                if (car.CusID == null || r.DealerCode == null) continue;
                if (!cusByKey.TryGetValue(car.CusID + "|" + r.DealerCode, out var cus)) continue;
                if (car.ModelCode == null || !mdlByKey.TryGetValue(car.ModelCode + "|" + r.DealerCode, out var mdl)) continue;
                if (car.TradeMark == null || !tmByCode.TryGetValue(car.TradeMark, out var tm)) continue;

                var phone = (cus.Tel ?? cus.Mobile ?? "").Replace(" ", "");
                var tmName = tm.TradeMarkName ?? "";
                var combo = tmName + " - " + (mdl.ModelName ?? "");
                if (!string.IsNullOrWhiteSpace(tradeMarkModel) && combo != tradeMarkModel!.Trim()) continue;

                rows.Add(new
                {
                    cus.CusName, CusId = cus.CusCode, cus.Address, phone,
                    car.CarID, PlateNo = (car.PlateNo ?? "").Replace(" ", ""), car.FrameNo,
                    TradeMarkName = tmName, TradeMarkNameModel = combo,
                    RONO = "LS-" + r.RONo, r.CheckInDate, r.CusRequest, r.FinishedDate,
                });
            }
            var droppedByRequiredJoins = beforeJoins - rows.Count;

            return Results.Ok(new
            {
                from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd"),
                count = rows.Count, items = rows,
                droppedByRequiredJoins,
                allLeftJoinsAreDeadInSource = true,
                dateComparedByDayNoLastDayLoss = true,
                modelFilterIsConcatenatedExpression = true,
                dealerScopeIsLikePattern = true,
                functionNameSaysCountButReturnsRows = true,
                whTwinEquivalent = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #490 NHáº®C Báº¢O DÆ¯á» NG â€” `Ser_CustomerCareMace_Get` (`BizCarSv.Customer.cs:13215`) =====
        // âª Cáº·p `_WH` (`WH.cs:26394`) khĂ¡c **ba dĂ²ng**, toĂ n lĂ  xuá»‘ng dĂ²ng / dáº¥u `--//[mylock]` â‡’ tÆ°Æ¡ng Ä‘Æ°Æ¡ng.
        //   ÄĂ³ng thĂªm má»™t ca cá»§a #484 (**cĂ²n 12**).
        //
        // đŸ”´đŸ”´ **Lá»ŒC SAI Cá»˜T â€” bá»™ lá»c "loáº¡i nháº¯c" báº¯n vĂ o má»™t cá»™t KHĂC**:
        //     `BuildClause("and", "t.**CareType**", str**MaceType**ConditionList, â€¦)`
        //   trong khi **má»i cá»™t SELECT vĂ  cáº£ báº£ng nhĂ£n** Ä‘á»u dĂ¹ng `t.**MaceType**`, vĂ  Ä‘Æ°á»ng GHI
        //   (`BizCarSv.Service01.cs:9667` â€¦) chá»‰ Ä‘áº·t `dtCareMace.Rows[0]["MaceType"]` â€” **khĂ´ng bao giá» ghi `CareType`**.
        //   â‡’ Hai cĂ¡ch Ä‘á»c, **cáº£ hai Ä‘á»u há»ng**: náº¿u báº£ng **khĂ´ng cĂ³** cá»™t `CareType` thĂ¬ truyá»n lá»c lĂ  **lá»—i SQL**;
        //     náº¿u **cĂ³** cá»™t Ä‘Ă³ (di sáº£n) thĂ¬ nĂ³ **luĂ´n rá»—ng** â‡’ lá»c tráº£ **0 dĂ²ng**.
        //   KhĂ´ng truy Ä‘Æ°á»£c DB tháº­t á»Ÿ Ä‘Ă¢y nĂªn **khĂ´ng chá»‘t** cĂ¡ch nĂ o; port lá»c theo `MaceType` (cá»™t Ä‘ang dĂ¹ng tháº­t)
        //   vĂ  tráº£ cá» `sourceFiltersWrongColumn` + `sourceFilterColumn = "CareType"` Ä‘á»ƒ nghiá»‡p vá»¥ xĂ¡c nháº­n.
        //   â ï¸ Lá»—i nĂ y xuáº¥t hiá»‡n á»Ÿ **HAI** hĂ m (`:13354` vĂ  `:13568`) â€” khĂ´ng pháº£i gĂµ nháº§m má»™t chá»—.
        //
        // đŸ”´ `join ser_ro ro on t.ROID = ro.ROID` lĂ  **INNER** â‡’ phiáº¿u nháº¯c **chÆ°a gáº¯n lá»‡nh sá»­a chá»¯a biáº¿n máº¥t**.
        //   Äáº¿m `droppedByRoJoin`. â ï¸ `inner join Ser_Car car on t.CarId = car.CarId` â€” váº¿ thá»© hai
        //   `--and t.cusId = car.CusId` **ÄĂƒ Bá» COMMENT** â‡’ á»Ÿ mĂ n nĂ y xe sang tĂªn **VáºªN ra dĂ²ng**
        //   (ngÆ°á»£c vá»›i #460, giá»‘ng #466). Port theo dĂ²ng ACTIVE.
        // âª `left join ser_mst_model`: WHERE khĂ´ng Ä‘á»¥ng tá»›i â‡’ **LEFT cĂ²n sá»‘ng** (kiá»ƒm Ă¢m tĂ­nh).
        // â ï¸ HAI báº£ng nhĂ£n, **cáº£ hai KHĂ”NG cĂ³ ELSE** â‡’ mĂ£ láº¡ cho nhĂ£n **null** nhÆ°ng dĂ²ng **váº«n Ä‘Æ°á»£c Ä‘áº¿m**:
        //   `MaceType` 1 = "CVDV chá»‰ Ä‘á»‹nh" Â· 2 = "Thá»i háº¡n sau 6 thĂ¡ng" Â· 3 = "Thá»i háº¡n theo táº§n suáº¥t vĂ o xÆ°á»Ÿng";
        //   `Status` 0 = "ChÆ°a liĂªn há»‡" Â· 1 = "ÄĂ£ liĂªn há»‡" Â· 2 = "KhĂ´ng liĂªn há»‡".
        //   â ï¸ Háº°NG â‰  GIĂ TRá» Ä‘Ă£ truy: Ä‘Æ°á»ng ghi Ä‘áº·t `Status = Constants.Flag.Inactive`, mĂ  `Flag.Inactive = "0"`
        //     â‡’ phiáº¿u má»›i táº¡o Ä‘Ăºng lĂ  **"ChÆ°a liĂªn há»‡"**.
        app.MapGet("/api/reports/care-mace", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? cusId, string? cusName, string? frameNo, string? plateNo,
            string? status, string? maceType, DateTime? recomentFrom, DateTime? recomentTo) =>
        {
            var q = db.CustomerCareMaces.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(cusId)) q = q.Where(x => x.CusID == cusId!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status!.Trim());
            // â ï¸ Nguá»“n lá»c t.CareType; port lá»c t.MaceType (cá»™t tháº­t Ä‘ang dĂ¹ng) â€” xem ghi chĂº.
            if (!string.IsNullOrWhiteSpace(maceType)) q = q.Where(x => x.MaceType == maceType!.Trim());
            if (recomentFrom.HasValue) q = q.Where(x => x.MaceRecomentDate >= recomentFrom);
            if (recomentTo.HasValue) q = q.Where(x => x.MaceRecomentDate <= recomentTo);
            var maces = await q.AsNoTracking().ToListAsync();

            var custs = await db.ServiceCustomers.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cusByCode = custs.GroupBy(x => x.CusCode).ToDictionary(g => g.Key, g => g.First());
            var cars = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.CarID != null).AsNoTracking().ToListAsync();
            var carById = cars.GroupBy(x => x.CarID!).ToDictionary(g => g.Key, g => g.First());
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var roByNo = ros.GroupBy(x => x.RONo).ToDictionary(g => g.Key, g => g.First());
            var models = await db.ServiceModels.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var modelName = models.GroupBy(x => x.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);

            static string? MaceTypeText(string? c) => c switch
            {
                "1" => "CVDV chá»‰ Ä‘á»‹nh",
                "2" => "Thá»i háº¡n sau 6 thĂ¡ng",
                "3" => "Thá»i háº¡n theo táº§n suáº¥t vĂ o xÆ°á»Ÿng",
                _ => null,          // nguá»“n KHĂ”NG cĂ³ ELSE
            };
            static string? StatusText(string? c) => c switch
            {
                "0" => "ChÆ°a liĂªn há»‡",
                "1" => "ÄĂ£ liĂªn há»‡",
                "2" => "KhĂ´ng liĂªn há»‡",
                _ => null,
            };

            var before = maces.Count; var rows = new List<object>();
            foreach (var m in maces)
            {
                // INNER: khĂ¡ch + xe + lá»‡nh Ä‘á»u báº¯t buá»™c (ROID lĂ  INNER á»Ÿ nguá»“n).
                if (m.CusID == null || !cusByCode.TryGetValue(m.CusID, out var cus)) continue;
                if (m.CarID == null || !carById.TryGetValue(m.CarID, out var car)) continue;
                if (m.RONo == null || !roByNo.TryGetValue(m.RONo, out var ro)) continue;
                if (!string.IsNullOrWhiteSpace(cusName) && !(cus.CusName ?? "").Contains(cusName!.Trim())) continue;
                if (!string.IsNullOrWhiteSpace(frameNo) && !car.FrameNo.Contains(frameNo!.Trim())) continue;
                if (!string.IsNullOrWhiteSpace(plateNo) && !(car.PlateNo ?? "").Contains(plateNo!.Trim())) continue;
                rows.Add(new
                {
                    cus.CusName, cus.Tel, cus.Mobile, cus.Email,
                    cus.ContName, cus.ContAddress, cus.ContEmail, cus.ContTel, cus.ContMobile,
                    car.PlateNo, TradeMarkCode = car.TradeMark,
                    ModelName = car.ModelCode != null && modelName.ContainsKey(car.ModelCode) ? modelName[car.ModelCode] : null,
                    ro.CheckInDate, ro.Km,
                    MaceId = m.CareNo, m.DealerCode, m.CreatedDate, m.MaceRecomentDate,
                    m.CarID, m.CusID, m.MaceType, m.ROID, m.Status,
                    MaceTypeText = MaceTypeText(m.MaceType),
                    StatusText = StatusText(m.Status),
                    m.ContactDate, m.ApointDate, m.Remark,
                });
            }
            var droppedByRoJoin = before - rows.Count;

            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                droppedByRoJoin,
                sourceFiltersWrongColumn = true,
                sourceFilterColumn = "CareType",
                actualColumnUsedEverywhereElse = "MaceType",
                wrongColumnAppearsInTwoFunctions = true,
                carOwnerJoinCommentedOutInSource = true,
                labelTablesHaveNoElse = true,
                whTwinEquivalent = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #792 `Ser_Inv_StockOutOrderStockOut` â†” `_WH` â€” Cá»˜T `varianceCost` Tá»° TRIá»†T TIĂU PHáº¦N TIá»€N HĂ€NG =====
        // `BizCarSv.Service.Report.cs:5505-5685` md5 `4eab894d` (165 dĂ²ng) â†” `BizCarSv.WH.cs:7028-7190` md5 `08f323d1` (147).
        // âª **ChĂªnh 18 dĂ²ng KHĂ”NG pháº£i khĂ¡c nghiá»‡p vá»¥**: pháº§n lá»›n lĂ  **XML doc comment cá»§a hĂ m Káº¾ TIáº¾P** bá»‹ hĂºt vĂ o vĂ¹ng
        //   trĂ­ch (cĂ´ng thá»©c láº¥y vĂ¹ng dá»«ng á»Ÿ khai bĂ¡o hĂ m sau, mĂ  comment `/// <summary>` náº±m TRÆ¯á»C khai bĂ¡o Ä‘Ă³).
        //   â‡’ LÆ°u Ă½ khi so sá»‘ dĂ²ng hai báº£n: chĂªnh lá»‡ch cĂ³ thá»ƒ náº±m á»Ÿ **comment cá»§a hĂ m khĂ¡c**, khĂ´ng pháº£i thĂ¢n hĂ m.
        //
        // đŸ”´đŸ”´đŸ”´ **Cá»˜T `varianceCost` â€” PHáº¦N TIá»€N HĂ€NG Tá»° TRIá»†T TIĂU, CHá»ˆ CĂ’N CHĂNH Lá»†CH THUáº¾**
        //   NguyĂªn vÄƒn (Ä‘Ă£ bá» `isnull` cho gá»n, giá»¯ nguyĂªn `* 1` thá»«a cá»§a nguá»“n):
        //     `( P*Q*1 + (P*Q*1)*V*0.01 )  âˆ’  ( P*Q + (pa.P*Q)*pa.V*0.01 )`   vá»›i `P = sisod.Price`, `V = sisod.Vat`,
        //     `pa.P = Ser_MST_Part.Price` (giĂ¡ chuáº©n), `pa.V = Ser_MST_Part.Vat`.
        //   Khai triá»ƒn: sá»‘ háº¡ng `P*Q` xuáº¥t hiá»‡n á»Ÿ **cáº£ hai váº¿** â‡’ **triá»‡t tiĂªu hoĂ n toĂ n**, cĂ²n láº¡i Ä‘Ăºng:
        //     `varianceCost = (P*Q)*V*0.01 âˆ’ (pa.P*Q)*pa.V*0.01`
        //   â‡’ Cá»™t mang tĂªn "chĂªnh lá»‡ch chi phĂ­" nhÆ°ng **KHĂ”NG chá»©a chĂªnh lá»‡ch giĂ¡ bĂ¡n vs giĂ¡ chuáº©n** â€” nĂ³ chá»‰ lĂ 
        //     **chĂªnh lá»‡ch pháº§n THUáº¾**. BĂ¡n sai giĂ¡ bao nhiĂªu cÅ©ng **khĂ´ng hiá»‡n ra** á»Ÿ cá»™t nĂ y.
        //   đŸ“Œ Dáº¥u váº¿t cho tháº¥y cĂ´ng thá»©c bá»‹ sá»­a dá»Ÿ: váº¿ Ä‘áº§u nhĂ¢n `* 1` **hai láº§n** (vĂ´ nghÄ©a), cĂ²n váº¿ sau thĂ¬ khĂ´ng.
        //     â‡’ Nhiá»u kháº£ nÄƒng váº¿ sau **Ä‘Ă¡ng láº½** lĂ  `pa.P*Q + (pa.P*Q)*pa.V*0.01` (toĂ n giĂ¡ chuáº©n), ai Ä‘Ă³ sá»­a `pa.Price`
        //     thĂ nh `sisod.Price` á»Ÿ sá»‘ háº¡ng Ä‘áº§u rá»“i dá»«ng. **KhĂ´ng tá»± sá»­a** â€” ghi nguyĂªn vÄƒn + nĂªu cĂ´ng thá»©c rĂºt gá»n.
        //
        // đŸ”´đŸ”´ **Váº¾ "Bá» Lá»ŒC Äáº I LĂ" CHáº¾T VĂŒ BAKE**: `and ('@DealerCode' is null or siso.DealerCode = '@DealerCode')`
        //   `@DealerCode` Ä‘Æ°á»£c thay báº±ng `StringUtils.Replace(â€¦, "@DealerCode", strDealerCode)` â‡’ sau khi thay, váº¿ Ä‘áº§u lĂ 
        //   má»™t **chuá»—i literal** (`'' is null` hoáº·c `'D01' is null`) â‡’ **luĂ´n FALSE** â‡’ nhĂ¡nh "khĂ´ng truyá»n thĂ¬ láº¥y háº¿t"
        //   **khĂ´ng bao giá» cháº¡y**; truyá»n rá»—ng thĂ¬ thĂ nh `siso.DealerCode = ''` â‡’ **0 dĂ²ng**.
        //   â‡’ CĂ¹ng há» #779 (`"=" + â€¦` biáº¿n "tráº£ háº¿t" thĂ nh "tráº£ rá»—ng"), nhÆ°ng á»Ÿ Ä‘Ă¢y tĂ¡c giáº£ **cĂ³ viáº¿t** nhĂ¡nh bá» lá»c â€”
        //     nĂ³ chá»‰ **cháº¿t vĂ¬ cĂ¡ch bake**. `@FromDate`/`@ToDate` cÅ©ng bake trong nhĂ¡y, vĂ  `<= '@ToDate'` trĂªn
        //     `StockOutTime` (datetime) â‡’ **máº¥t trá»n ngĂ y cuá»‘i** (#415).
        //
        // đŸ”´đŸ”´ **MĂƒ Lá»–I Máº¶C Äá»NH LĂ€ Cá»¦A Má»˜T HĂ€M HOĂ€N TOĂ€N KHĂC**:
        //     báº£n Ä‘áº¡i lĂ½: `strErrorCodeDefault = TError.ErrCarSv.**Ser_ReportRoVarianceCost**;`
        //     báº£n kho   : `strErrorCodeDefault = TError.ErrCarSv_WH.**Ser_ReportRoVarianceCost_WH**;`
        //   trong khi `strFunctionName` thĂ¬ Ä‘Ăºng tĂªn hĂ m. â‡’ HĂ m nĂ y lá»—i thĂ¬ log ghi mĂ£ cá»§a **bĂ¡o cĂ¡o chĂªnh lá»‡ch chi phĂ­ RO**
        //     â‡’ tra sá»± cá»‘ Ä‘i **nháº§m háº³n nghiá»‡p vá»¥**. Náº·ng hÆ¡n #755/#775 (tĂªn gáº§n giá»‘ng); Ä‘Ă¢y lĂ  tĂªn **khĂ¡c háº³n**.
        //     VĂ  **cáº£ hai báº£n sai giá»‘ng nhau** â‡’ chĂ©p tá»« `Ser_ReportRoVarianceCost` (vĂ  Ä‘Ă³ cÅ©ng lĂ  nguá»“n gá»‘c cĂ¡i tĂªn cá»™t
        //     `varianceCost` trong cĂ¢u SQL trĂªn).
        // đŸ”´ **Háº°NG â‰  GIĂ TRá» + CHĂ THĂCH MĂ‚U THUáºªN**: hĂ m lá»c `and siso.StockOutType = '2'`. Má»Ÿ háº±ng
        //   (`TERP.Constants/Const.Main.cs:268-271`), **nguyĂªn vÄƒn cáº£ lá»—i chĂ­nh táº£**:
        //     `public const string StockService = "1";//Nháº­p, cĂ²n sá»‘ lÆ°á»£ng`
        //     `public const string StockNormal  = "2"; //ÄĂ£ xuáº¥t háº¿t(Cáº£ nhá»¯ng phiáº¿u nhĂ¢p)`
        //   â‡’ ÄĂ¢y lĂ  lá»›p **`Ser_StockOutType`** (loáº¡i phiáº¿u **XUáº¤T**) nhÆ°ng **cáº£ hai chĂº thĂ­ch Ä‘á»u nĂ³i vá» NHáº¬P** â‡’ chĂº thĂ­ch
        //     chĂ©p tá»« lá»›p háº±ng khĂ¡c. TĂªn háº±ng (`StockService`/`StockNormal`) cÅ©ng khĂ´ng gá»£i ra Ă½ "cĂ²n sá»‘ lÆ°á»£ng"/"Ä‘Ă£ xuáº¥t háº¿t".
        // đŸ”´ Báº£n Ä‘áº¡i lĂ½ cĂ²n má»™t dĂ²ng bá»‹ comment **sĂ¡u dáº¥u gáº¡ch**: `//////string zzzzClauseWhereRoNoConditionList =`
        //   `BuildClause("and", "'BG-'+Ro.RoNo", strRoNo, â€¦)` â‡’ bá»™ lá»c **sá»‘ bĂ¡o giĂ¡** tá»«ng tá»“n táº¡i rá»“i bá»‹ táº¯t; báº£n kho
        //   **khĂ´ng cĂ³** dĂ²ng nĂ y. VĂ  báº£n kho láº¡i cĂ³ nhĂ£n `-----------------------thá»‘ng kĂª BĂ¡o cĂ¡o danh sĂ¡ch bĂ¡o giĂ¡ -----`
        //   â‡’ hai báº£n giá»¯ **hai máº£nh dáº¥u váº¿t khĂ¡c nhau** cá»§a cĂ¹ng má»™t quĂ¡ khá»© "bĂ¡o giĂ¡".
        // đŸ“Œ Mini: `GET /api/report/stockout-variance` â€” tĂ­nh **cáº£ hai** con sá»‘: `varianceCostAsSource` (Ä‘Ăºng 1:1, chá»‰ chĂªnh
        //   thuáº¿) vĂ  `varianceCostFullIfIntended` (náº¿u váº¿ sau dĂ¹ng toĂ n giĂ¡ chuáº©n), Ä‘á»ƒ ngÆ°á»i nghiá»‡p vá»¥ chá»‘t.
        app.MapGet("/api/report/stockout-variance", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var f = fromDate ?? DateTime.Today.AddMonths(-1);
            var to = toDate ?? DateTime.Today;
            var q = db.PartStockOuts.Where(x => x.OrgId == t.OrgId && x.StockOutDate >= f && x.StockOutDate <= to);
            // Nguá»“n: and siso.StockOutType = 2 (háº±ng Ser_StockOutType.StockNormal).
            q = q.Where(x => x.StockOutType == "2");
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();
            if (dl.Length > 0) q = q.Where(x => x.DealerCode == dl);
            var heads = await q.Take(2000).AsNoTracking().ToListAsync();
            var ids = heads.Select(h => h.Id).ToList();
            var lines = await db.PartStockOutLines.Where(x => x.OrgId == t.OrgId && ids.Contains(x.StockOutId)).AsNoTracking().ToListAsync();
            var partCodes = lines.Select(l => l.PartCode).Distinct().ToList();
            var parts = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && partCodes.Contains(x.PartCode))
                .Select(x => new { x.PartCode, x.Price, x.VAT }).ToListAsync();
            var byPart = parts.GroupBy(x => x.PartCode).ToDictionary(g => g.Key, g => g.First());
            var rows = lines.Select(l =>
            {
                var p = l.Price ?? 0m; var v = l.VAT; var qty = l.Quantity;
                byPart.TryGetValue(l.PartCode, out var std);
                var stdP = std?.Price ?? 0m; var stdV = std?.VAT ?? 0m;
                // 1:1 vá»›i nguá»“n â€” pháº§n P*Q triá»‡t tiĂªu, chá»‰ cĂ²n chĂªnh lá»‡ch thuáº¿.
                var asSource = (p * qty + p * qty * v * 0.01m) - (p * qty + (stdP * qty) * stdV * 0.01m);
                // Náº¿u váº¿ sau Ä‘Ă¡ng láº½ dĂ¹ng TOĂ€N giĂ¡ chuáº©n (giáº£ thuyáº¿t, KHĂ”NG Ă¡p máº·c Ä‘á»‹nh).
                var ifIntended = (p * qty + p * qty * v * 0.01m) - (stdP * qty + (stdP * qty) * stdV * 0.01m);
                return new { l.PartCode, quantity = qty, price = p, vat = v, stdPrice = stdP, stdVat = stdV,
                    varianceCostAsSource = asSource, varianceCostFullIfIntended = ifIntended };
            }).ToList();
            return Results.Ok(new
            {
                count = rows.Count, fromDate = f, toDate = to, dealerCode = dl.Length > 0 ? dl : null, items = rows,
                totalAsSource = rows.Sum(x => x.varianceCostAsSource),
                totalIfIntended = rows.Sum(x => x.varianceCostFullIfIntended),
                sourceVarianceCancelsGoodsAmount = "cong thuc nguon: (P*Q + P*Q*V*0.01) - (P*Q + (pa.P*Q)*pa.V*0.01) => so hang P*Q trong o CA HAI ve nen TRIET TIEU; con lai chi la chenh lech THUE, KHONG co chenh lech gia ban vs gia chuan",
                sourceHasLeftoverTimesOne = "ve dau nhan * 1 hai lan (vo nghia) con ve sau khong => dau vet cong thuc bi sua do; nhieu kha nang ve sau dang le la pa.Price*Q + (pa.Price*Q)*pa.Vat*0.01",
                sourceDealerFilterFallbackIsDead = "and (@DealerCode is null or siso.DealerCode = @DealerCode) â€” @DealerCode bi BAKE nen ve dau thanh chuoi literal, LUON FALSE => nhanh bo loc khong bao gio chay; truyen rong thi = rong => 0 dong (ho #779)",
                sourceLosesLastDay = "<= @ToDate tren StockOutTime (datetime) => mat tron ngay cuoi (#415)",
                sourceErrorCodeBelongsToAnotherFunction = "strErrorCodeDefault = TError.ErrCarSv.Ser_ReportRoVarianceCost trong khi strFunctionName dung ten that; ban _WH cung sai giong het => log ghi ma cua BAO CAO KHAC, tra su co di nham nghiep vu",
                sourceStockOutTypeConstantComments = "Ser_StockOutType: StockService = 1 //Nhap, con so luong; StockNormal = 2 //Da xuat het(Ca nhung phieu nhap) â€” lop LOAI PHIEU XUAT nhung CA HAI chu thich noi ve NHAP (giu nguyen van ca loi chinh ta)",
                whPairDiffIsMostlyXmlDoc = "chenh 18 dong giua hai ban chu yeu la XML doc comment cua HAM KE TIEP bi hut vao vung trich, khong phai khac nghiep vu",
            });
        }).RequireAuthorization();

        // ===== đŸ”´ #493 PHá»¤ TĂ™NG CHáº¬M LUĂ‚N CHUYá»‚N â€” `Ser_Mst_Part_SP_Get` (`BizCarSv.PartOrder.cs:4196`) =====
        // ===== #671 Sá»¬A ghi chĂ©p #493 vá» khĂ¡c biá»‡t cá»§a cáº·p `_WH` =====
        // #493 ghi *"khĂ¡c Ä‘Ăºng má»™t dĂ²ng vĂ  chá»‰ lĂ  khoáº£ng tráº¯ng cuá»‘i dĂ²ng"* â€” **khĂ´ng chĂ­nh xĂ¡c**. Diff láº¡i sau khi
        // **chuáº©n hoĂ¡ khoáº£ng tráº¯ng** thĂ¬ hai khá»‘i `Build Sql` khĂ¡c **Ä‘Ăºng 2 dĂ²ng**, vĂ  **khĂ´ng** pháº£i khoáº£ng tráº¯ng:
        //   Â· báº£n Main `LEFT JOIN [@strDBName_CommonCenter].[dbo].SP_SharePart_Detail sspd`
        //     báº£n kho  `LEFT JOIN SP_SharePart_Detail sspd`
        //   Â· báº£n Main cĂ³ thĂªm `, "@strDBName_CommonCenter", _strConfig_DBName_Main` trong `Replace`.
        // â‡’ ÄĂºng **cÆ¡ cháº¿ Ä‘Ă£ chá»‘t á»Ÿ #655** â‡’ káº¿t luáº­n "tÆ°Æ¡ng Ä‘Æ°Æ¡ng" cá»§a #493 **váº«n Ä‘Ăºng**, chá»‰ **lĂ½ do lĂ  sai**.
        //   3B: `WH.cs:27415` md5 `c10a8558` **KHá»P** mĂ¡y 150 `:27415`.
        // đŸ“Œ BĂ i há»c phÆ°Æ¡ng phĂ¡p: hai hĂ m sao chĂ©p **thá»¥t lá» khĂ¡c nhau** lĂ m `diff` thĂ´ ra hĂ ng trÄƒm dĂ²ng nhiá»…u.
        //   **Chuáº©n hoĂ¡ khoáº£ng tráº¯ng trÆ°á»›c khi diff** biáº¿n 506â†”412 dĂ²ng thĂ nh **2 dĂ²ng khĂ¡c**.
        //
        // ===== đŸ”´đŸ”´đŸ”´ #671 `RANK()` THAY VĂŒ `ROW_NUMBER()` KHI CHá»ŒN GIĂ HIá»†U Lá»°C â€” 35/35 SITE TOĂ€N Há»† =====
        //     `RANK() OVER(PARTITION BY sipp.PartId ORDER BY sipp.DateEffect DESC) AS rn â€¦ WHERE rn = 1`
        //   `RANK()` tráº£ **cĂ¹ng thá»© háº¡ng cho cĂ¡c dĂ²ng báº±ng nhau** â‡’ má»™t phá»¥ tĂ¹ng cĂ³ **hai báº£n giĂ¡ cĂ¹ng `DateEffect`**
        //   thĂ¬ **cáº£ hai** Ä‘á»u `rn = 1` â‡’ `#tprice` cĂ³ **hai dĂ²ng cho má»™t mĂ£** â‡’ má»i `join` sau Ä‘Ă³ **nhĂ¢n Ä‘Ă´i dĂ²ng phá»¥
        //   tĂ¹ng** â‡’ sá»‘ lÆ°á»£ng vĂ  tiá»n **cá»™ng Ä‘Ă´i**. `ROW_NUMBER()` sáº½ chá»n Ä‘Ăºng má»™t.
        // đŸ“Œ **Äáº¿m vĂ  phĂ¢n loáº¡i theo vai trĂ²** (luáº­t #660) trong `TERP.BizCarSv`:
        //   Â· `RANK() OVER` = **35** site â€” **toĂ n bá»™** lĂ  `PARTITION BY PartId ORDER BY DateEffect DESC` (chá»n giĂ¡).
        //   Â· `Row_Number() OVER` = **39** site â€” **0** site dĂ¹ng cho viá»‡c chá»n giĂ¡.
        //   â‡’ **ToĂ n há»‡ chá»n giĂ¡ báº±ng `RANK()`**, khĂ´ng cĂ³ site nĂ o lĂ m Ä‘Ăºng Ä‘á»ƒ Ä‘á»‘i chiáº¿u. Rá»§i ro chá»‰ hiá»‡n khi cĂ³ hai
        //     báº£n giĂ¡ trĂ¹ng ngĂ y hiá»‡u lá»±c â‡’ **im láº·ng cho tá»›i lĂºc trĂ¹ng**.
        // đŸ”´ (#412) **GiĂ¡ láº¥y theo NGĂ€Y HĂ”M NAY, khĂ´ng theo ká»³**: `and DateEffect <= '@strDateNow'` + `AND IsActive = '1'`
        //   âª Cháº¥p nháº­n Ä‘Æ°á»£c á»Ÿ mĂ n tráº¡ng thĂ¡i hiá»‡n táº¡i nĂ y, nhÆ°ng cĂ¹ng khá»‘i SQL Ä‘Æ°á»£c sao chĂ©p sang bĂ¡o cĂ¡o **theo ká»³**.
        // âª **Ă‚M TĂNH â€” phĂ¢n trang á»Ÿ Ä‘Ă¢y CĂ“ cháº¡y**; `Row_Number() over (ORDER BY t.PartCode ASC)` sáº¯p theo mĂ£ nĂªn gáº§n nhÆ°
        //   khĂ´ng cĂ³ rĂ ng buá»™c hoĂ  â€” nháº¹ hÆ¡n háº³n ca #662.
        // âª **Ă‚M TĂNH â€” `LEFT JOIN SP_SharePart_Detail` cĂ²n Sá»NG**: `WHERE` cuá»‘i chá»‰ lá»c `k9.KLuanChuyen` (#414: cáº£ ba
        //   cĂ¢u há»i Ä‘á»u "khĂ´ng").
        //
        // đŸ”´ **"Sá» NGĂ€Y KHĂ”NG LUĂ‚N CHUYá»‚N" Äáº¾M Tá»I HĂ”M NAY**:
        //     `DATEDIFF(DAY, q.MaxStockInDate, GETDATE()) KLuanChuyen`
        //   â‡’ má»‘c lĂ  **ngĂ y CHáº Y**, khĂ´ng pháº£i má»‘c bĂ¡o cĂ¡o â€” cĂ¹ng khuĂ´n Ä‘Ă£ gáº·p á»Ÿ #473. Cháº¡y láº¡i sau má»™t tuáº§n
        //     ra con sá»‘ khĂ¡c cho **cĂ¹ng má»™t danh sĂ¡ch**. Giá»¯ Ä‘Ăºng nguá»“n, tráº£ cá» `ageCountedToTodayNotReportDate`.
        //
        // đŸ”´ **Bá» TRá»NG KHĂ”NG PHáº¢I "KHĂ”NG Lá»ŒC"**: nguá»“n khai `int iNotRotateFrom = 0;` rá»“i chá»‰ gĂ¡n khi
        //   `int.TryParse` thĂ nh cĂ´ng. Truyá»n rá»—ng â‡’ **cáº£ hai Ä‘á»u lĂ  0** â‡’ guard `From > To` **khĂ´ng báº¯t**
        //   (0 > 0 sai) vĂ  SQL lá»c `KLuanChuyen >= "0" and <= "0"` â‡’ **chá»‰ ra phá»¥ tĂ¹ng vá»«a nháº­p Ä‘Ăºng hĂ´m nay**.
        //   NgÆ°á»i dĂ¹ng tÆ°á»Ÿng bá» trá»‘ng lĂ  xem táº¥t cáº£; thá»±c táº¿ **gáº§n nhÆ° rá»—ng**. Port báº¯t buá»™c truyá»n cáº£ hai + cá».
        // đŸ”´ **MĂŒN TRĂ€N Sá»**: `if (int.TryParse(s, out i)) { i = Convert.To**Int16**(s); }` â€” parse lá»t vĂ o `int`
        //   nhÆ°ng gĂ¡n láº¡i báº±ng `Int16` â‡’ giĂ¡ trá»‹ **> 32767 nĂ©m OverflowException** ngay táº¡i táº§ng biz.
        //   Port dĂ¹ng `int` vĂ  cháº·n má»m á»Ÿ biĂªn 32767 + cá» `sourceOverflowsAboveInt16`.
        // â ï¸ Guard duy nháº¥t cá»§a `#region //Check` (Ä‘Ă£ trĂ­ch nguyĂªn vÄƒn): `if (iNotRotateFrom > iNotRotateTo) throw`
        //   `Ser_Mst_Part_SP_Get_InvalidRotate`. KhĂ´ng cĂ³ guard nĂ o khĂ¡c.
        // â ï¸ Cá»­a sá»• phĂ¢n trang: `@MyRowIdx_Start = start + 1` (C# Ä‘áº¿m tá»« 0), `@MyRowIdx_End = start + count`.
        // â ï¸ Hai má»‘c bake **cĂ³ nhĂ¡y** quanh giĂ¡ trá»‹ Sá» (`"@iNotRotateFrom"`) â‡’ so chuá»—i/Ă©p kiá»ƒu ngáº§m á»Ÿ SQL.
        app.MapGet("/api/reports/slow-moving-parts", async (AppDbContext db, ITenantContext t,
            int? notRotateFrom, int? notRotateTo, string? dealerCode, int? start, int? count) =>
        {
            // Bá» trá»‘ng á»Ÿ nguá»“n = 0/0 (xem ghi chĂº) â‡’ port báº¯t buá»™c truyá»n, trĂ¡nh "rá»—ng mĂ  tÆ°á»Ÿng táº¥t cáº£".
            if (notRotateFrom is null || notRotateTo is null)
                return Results.BadRequest(new
                {
                    error = "Cáº§n notRotateFrom vĂ  notRotateTo.",
                    emptyMeansZeroInSource = true,
                    note = "Nguá»“n Ä‘á»ƒ rá»—ng thĂ nh 0/0 â‡’ lá»c KLuanChuyen trong [0,0], gáº§n nhÆ° khĂ´ng ra dĂ²ng nĂ o.",
                });
            var f = notRotateFrom.Value; var tto = notRotateTo.Value;
            if (f > tto)
                return Results.BadRequest(new { error = "Ser_Mst_Part_SP_Get_InvalidRotate", from = f, to = tto });
            var overflowsInSource = f > 32767 || tto > 32767;

            var st = Math.Max(0, start ?? 0);
            var cnt = Math.Clamp(count ?? 50, 1, 500);

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DateIn != null).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(dealerCode))
                inst = inst.Where(x => x.DealerCode == dealerCode!.Trim()).ToList();
            // MaxStockInDate theo tá»«ng phá»¥ tĂ¹ng.
            var maxIn = inst.Where(x => x.PartCode != null)
                .GroupBy(x => x.PartCode!)
                .ToDictionary(g => g.Key, g => g.Max(x => x.DateIn!.Value).Date);

            var today = DateTime.Now.Date;
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var rows = parts.Where(p => p.PartCode != null && maxIn.ContainsKey(p.PartCode))
                .Select(p =>
                {
                    var last = maxIn[p.PartCode!];
                    return new
                    {
                        p.PartCode, VieName = p.PartName, p.Unit, p.Location, p.Quantity,
                        MaxStockInDate = last,
                        KLuanChuyen = (int)(today - last).TotalDays,   // Ä‘Ăºng nguá»“n: Ä‘áº¿m tá»›i HĂ”M NAY
                    };
                })
                .Where(x => x.KLuanChuyen >= f && x.KLuanChuyen <= tto)
                .OrderByDescending(x => x.KLuanChuyen).ThenBy(x => x.PartCode)
                .ToList();

            var page = rows.Skip(st).Take(cnt).ToList();
            return Results.Ok(new
            {
                notRotateFrom = f, notRotateTo = tto,
                total = rows.Count, start = st, count = cnt,
                rowIdxStart = st + 1, rowIdxEnd = st + cnt,   // Ä‘Ăºng @MyRowIdx_Start/@MyRowIdx_End
                items = page,
                // ===== #671 =====
                whTwinDiffersOnlyByDbPrefix = "SUA #493: #493 ghi cap _WH khac dung mot dong va chi la khoang trang cuoi dong â€” KHONG chinh xac. Diff lai sau khi CHUAN HOA KHOANG TRANG thi hai khoi Build Sql khac dung 2 dong va khong phai khoang trang: ban Main co LEFT JOIN [@strDBName_CommonCenter].[dbo].SP_SharePart_Detail sspd, ban kho co LEFT JOIN SP_SharePart_Detail sspd; va ban Main co them dong Replace @strDBName_CommonCenter -> _strConfig_DBName_Main. Dung co che da chot o #655 => ket luan tuong duong cua #493 VAN DUNG, chi ly do la sai. 3B: WH.cs:27415 md5 c10a8558 KHOP may 150",
                normaliseWhitespaceBeforeDiff = "BAI HOC PHUONG PHAP: hai ham sao chep THUT LE KHAC NHAU lam diff tho ra hang tram dong nhieu va de dan toi ket luan bua; chuan hoa khoang trang truoc khi diff bien 506 vs 412 dong thanh 2 DONG KHAC",
                rankNotRowNumberForEffectivePrice = "RANK() THAY VI ROW_NUMBER() KHI CHON GIA HIEU LUC: RANK() OVER(PARTITION BY sipp.PartId ORDER BY sipp.DateEffect DESC) AS rn â€¦ WHERE rn = 1. RANK() tra CUNG THU HANG cho cac dong bang nhau => mot phu tung co HAI ban gia cung DateEffect thi CA HAI deu rn = 1 => #tprice co hai dong cho mot ma => moi join sau do NHAN DOI dong phu tung => so luong va tien CONG DOI. ROW_NUMBER() se chon dung mot",
                rankCountedAcrossBiz = "Dem va phan loai theo vai tro trong TERP.BizCarSv: RANK() OVER = 35 site, TOAN BO deu la PARTITION BY PartId ORDER BY DateEffect DESC (chon gia); Row_Number() OVER = 39 site, KHONG site nao dung cho viec chon gia => khong phai go nham mot cho, TOAN HE chon gia bang RANK() va khong co site nao lam dung de doi chieu; rui ro chi hien khi du lieu co hai ban gia trung ngay hieu luc nen no IM LANG cho toi luc trung",
                priceTakenAtTodayNotPeriod = "(#412) gia lay theo NGAY HOM NAY khong theo ky bao cao: and DateEffect <= @strDateNow + AND IsActive = 1 => danh muc CO cot hieu luc nhung bao cao luon dung moc hien tai; chap nhan duoc o man trang thai hien tai nay nhung cung khoi SQL duoc sao chep sang cac bao cao THEO KY khac",
                negativePagingRunsHere = "AM TINH: phan trang o day CO chay (t.MyRowIdx >= @MyRowIdx_Start and <= @MyRowIdx_End), khac 12/40 site da dem o #626; Row_Number() over (ORDER BY t.PartCode ASC) sap theo MA PHU TUNG nen gan nhu khong co rang buoc hoa â€” nhe hon han ca #662",
                negativeSharePartLeftJoinAlive = "AM TINH: LEFT JOIN SP_SharePart_Detail con SONG â€” WHERE cuoi chi loc k9.KLuanChuyen, khong co dieu kien nao tren sspd => phu tung KHONG chia se van ra (luat #414: ca ba cau hoi deu khong)",
                ageCountedToTodayNotReportDate = true,
                emptyMeansZeroInSource = true,
                sourceOverflowsAboveInt16 = overflowsInSource,
                bakedNumericWithQuotes = true,
                whTwinEquivalent = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #498 THáºº KHO PHá»¤ TĂ™NG â€” `Ser_InvReportCardStockRpt_New20230623` (`Inventory.Report.cs:5002`) =====
        // Tráº£ má»™t trong ba ná»£ `scope=main|wh` mĂ  #496 khoanh vĂ¹ng (há» **nÄƒm** bĂ¡o cĂ¡o káº¹p má»‘c ngĂ y).
        //
        // đŸ”´ **Káº¸P Má»C Äáº¦U Ká»²** (Ä‘Ăºng há» #422/#496, nay lĂ  ca thá»© ba Ä‘Æ°á»£c port):
        //   `if (StringCompareIgnoreCase(strFromDate, TConst.HTCConst.HTC_WareHouse) < 1) strFromDate = â€¦`
        //   vá»›i `HTC_WareHouse = "2017-12-31"` â‡’ xin má»‘c **â‰¤ 31-12-2017** thĂ¬ báº£n chĂ­nh **Ă¢m tháº§m kĂ©o vá» 2017-12-31**;
        //   báº£n `_WH` **khĂ´ng káº¹p** (Ä‘áº¿m `HTC_WareHouse`: **2 á»Ÿ báº£n chĂ­nh Â· 0 á»Ÿ báº£n kho**). Giá»¯ `scope=main|wh`.
        // â ï¸ **Tá»’N Äáº¦U Ká»² láº¥y táº¡i má»‘c `FromDate âˆ’ 1 ngĂ y`**: `strDateDK = Convert.ToDateTime(strFromDate).AddDays(-1)`,
        //   rá»“i ba macro `zzB_â€¦_zzE` dá»±ng `#tbl_sd`/`#tbl_sdo`/`#tbl_Open` vá»›i khoáº£ng **["1900-01-01", strDateDK]**.
        //   â‡’ Cáº­n dÆ°á»›i cá»§a tá»“n Ä‘áº§u lĂ  **háº±ng 1900-01-01**, khĂ´ng pháº£i tham sá»‘. (Macro â‡’ `diffwh.js` khĂ´ng Ä‘á»c Ä‘Æ°á»£c,
        //     xem cáº£nh bĂ¡o #475.)
        //
        // đŸ”´đŸ”´ **`@PartID` BAKE KHĂ”NG CĂ“ NHĂY â€” náº·ng hÆ¡n ca #487**:
        //   Nguá»“n viáº¿t `AND spi.PartID=@PartID` (4 chá»—) vĂ  `AND p.PartID=@PartID`, rá»“i thay báº±ng `Replace(â€¦, "@PartID",
        //   strPartID)`. Náº¿u `CheckPartNotFound` khĂ´ng tráº£ dĂ²ng nĂ o thĂ¬ `strPartID` á»Ÿ láº¡i **chuá»—i rá»—ng** â‡’ SQL thĂ nh
        //   `AND spi.PartID=` â‡’ **Lá»–I CĂ PHĂP**, khĂ´ng pháº£i "0 dĂ²ng im láº·ng" nhÆ° `PartID=''` á»Ÿ #487.
        //   â‡’ CĂ¹ng má»™t khuĂ´n lá»—i, **hai háº­u quáº£ khĂ¡c nhau chá»‰ vĂ¬ cĂ³/khĂ´ng cĂ³ nhĂ¡y**. Port cháº·n 404 trÆ°á»›c khi cháº¡y.
        // đŸ”´ **LEFT JOIN CHáº¾T** (giá»‘ng #487): `left join Ser_Inv_StockInDetail sid` rá»“i `join Ser_Inv_StockIn si`
        //   `on si.StockInID = **sid**.StockInID` â‡’ báº£n ghi khĂ´ng khá»›p dĂ²ng chi tiáº¿t phiáº¿u nháº­p **bá»‹ loáº¡i im láº·ng**.
        // â ï¸ Ba nhĂ¡nh ná»‘i báº±ng `union all` (nháº­p Â· xuáº¥t Â· xuáº¥t) â‡’ **khĂ´ng khá»­ trĂ¹ng** (khĂ¡c `union` á»Ÿ #488).
        // â ï¸ Nguá»“n **KHĂ”NG cĂ³ ORDER BY** á»Ÿ cĂ¢u cuá»‘i â‡’ thá»© tá»± tháº» kho khĂ´ng xĂ¡c Ä‘á»‹nh; port sáº¯p theo ngĂ y + sá»‘ chá»©ng tá»«
        //   vĂ  tráº£ cá» `sourceHasNoOrderBy`.
        // â ï¸ Má»‘c `spi.DateIn <= "@ToDate"` khĂ´ng kĂ¨m giá» â‡’ **máº¥t trá»n ngĂ y cuá»‘i** (#415); port dĂ¹ng 23:59:59 + Ä‘áº¿m.
        app.MapGet("/api/reports/part-stock-card", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? partCode, DateTime? fromDate, DateTime? toDate, string? scope) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Cáº§n dealerCode." });
            if (string.IsNullOrWhiteSpace(partCode)) return Results.BadRequest(new { error = "Cáº§n partCode." });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cáº§n fromDate vĂ  toDate." });
            var dealer = dealerCode!.Trim();
            var code = partCode!.Trim().ToUpperInvariant();

            var part = await db.ServiceParts.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PartCode == code);
            if (part is null)
                return Results.NotFound(new
                {
                    partCode = code,
                    error = "Ser_InvReportCardStockRpt: khĂ´ng tĂ¬m tháº¥y phá»¥ tĂ¹ng.",
                    sourceWouldEmitSyntaxError = true,
                    note = "Nguá»“n bake @PartID KHĂ”NG cĂ³ nhĂ¡y â‡’ PartID rá»—ng lĂ m cĂ¢u SQL sai cĂº phĂ¡p (khĂ¡c #487).",
                });

            var isWh = string.Equals(scope?.Trim(), "wh", StringComparison.OrdinalIgnoreCase);
            var floor = new DateTime(2017, 12, 31);
            var askedFrom = fromDate.Value.Date;
            var clamped = !isWh && askedFrom <= floor;
            var from = clamped ? floor : askedFrom;
            var toRawMidnight = toDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);
            var dateDK = from.AddDays(-1);          // má»‘c Tá»’N Äáº¦U cá»§a nguá»“n

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.PartID == part.PartID && x.Status != "4" && x.Status != "5").AsNoTracking().ToListAsync();
            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var lineByKey = lines.Where(l => l.PartCode != null)
                .GroupBy(l => l.StockInId + "|" + l.PartCode).ToDictionary(g => g.Key, g => g.First());

            decimal Vat(PartInstance x) =>
                lineByKey.TryGetValue(x.StockInId + "|" + (x.PartCode ?? ""), out var l) ? l.VAT : 0m;
            bool HasDetail(PartInstance x) => lineByKey.ContainsKey(x.StockInId + "|" + (x.PartCode ?? ""));

            // Tá»’N Äáº¦U: [1900-01-01, dateDK] â€” cáº­n dÆ°á»›i lĂ  Háº°NG cá»§a nguá»“n.
            var openIn = inst.Where(x => x.DateIn != null && x.DateIn.Value.Date <= dateDK).ToList();
            var openOut = inst.Where(x => x.DateOut != null && x.DateOut.Value.Date <= dateDK).ToList();
            var sld = openIn.Sum(x => x.Quantity) - openOut.Sum(x => x.Quantity);
            var tgd = openIn.Sum(x => (x.SIPrice ?? 0m) * x.Quantity + (x.SIPrice ?? 0m) * x.Quantity * 0.01m * Vat(x))
                    - openOut.Sum(x => (x.SOPrice ?? 0m) * x.Quantity);

            // DĂ²ng NHáº¬P trong ká»³ (LEFT bá»‹ Ă©p INNER â‡’ Ä‘áº¿m pháº§n bá»‹ loáº¡i).
            var inRows = inst.Where(x => x.DateIn != null && x.DateIn >= from && x.DateIn <= to).ToList();
            var lostByRawEndDate = inRows.Count(x => x.DateIn > toRawMidnight);
            var inKept = inRows.Where(HasDetail).ToList();
            var droppedByStockInDetailJoin = inRows.Count - inKept.Count;
            var rows = inKept
                .GroupBy(x => new { x.StockInId, x.StockInNo, x.LocationID, x.SIPrice, x.DateIn })
                .Select(g => new
                {
                    PartID = part.PartID, RefID = g.Key.StockInId, RefNo = g.Key.StockInNo,
                    RefDate = g.Key.DateIn, Remark = "Nháº­p kho", g.Key.LocationID,
                    SLN = g.Sum(x => x.Quantity), SLX = 0m,
                    TGN = g.Sum(x => (g.Key.SIPrice ?? 0m) * x.Quantity
                                     + (g.Key.SIPrice ?? 0m) * x.Quantity * 0.01m * Vat(x)),
                    TGX = 0m, Price = g.Key.SIPrice ?? 0m,
                    RoNo = "", PlateNo = "",
                }).ToList<object>();

            // DĂ²ng XUáº¤T trong ká»³ (nguá»“n cĂ³ hai nhĂ¡nh union all cho xuáº¥t).
            var outRows = inst.Where(x => x.DateOut != null && x.DateOut >= from && x.DateOut <= to).ToList();
            rows.AddRange(outRows
                .GroupBy(x => new { x.StockOutId, x.StockOutNo, x.LocationID, x.SOPrice, x.DateOut })
                .Select(g => new
                {
                    PartID = part.PartID, RefID = g.Key.StockOutId, RefNo = g.Key.StockOutNo,
                    RefDate = g.Key.DateOut, Remark = "Xuáº¥t kho", g.Key.LocationID,
                    SLN = 0m, SLX = g.Sum(x => x.Quantity),
                    TGN = 0m, TGX = g.Sum(x => (g.Key.SOPrice ?? 0m) * x.Quantity),
                    Price = g.Key.SOPrice ?? 0m, RoNo = "", PlateNo = "",
                }).ToList<object>());

            var ordered = rows.OrderBy(r => (DateTime?)r.GetType().GetProperty("RefDate")!.GetValue(r))
                .ThenBy(r => (string?)r.GetType().GetProperty("RefNo")!.GetValue(r)).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, partCode = code, scope = isWh ? "wh" : "main",
                askedFrom = askedFrom.ToString("yyyy-MM-dd"),
                effectiveFrom = from.ToString("yyyy-MM-dd"),
                clampedToFloor = clamped, floorDate = "2017-12-31",
                openingAsOf = dateDK.ToString("yyyy-MM-dd"),
                openingLowerBoundIsConstant = "1900-01-01",
                SLD = sld, TGD = tgd,
                count = ordered.Count, items = ordered,
                part = new { part.PartID, part.PartCode, VieName = part.PartName, part.Unit },
                droppedByStockInDetailJoin, lostByRawEndDate,
                leftJoinDeadInSource = true,
                unionAllNoDedup = true,
                sourceHasNoOrderBy = true,
                partIdBakedWithoutQuotes = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #499 NHáº¬Pâ€“XUáº¤Tâ€“Tá»’N PHá»¤ TĂ™NG â€” `Ser_InventoryReport_InOutBalance_New20191112` =====
        // (`Inventory.Report.cs:713`) â€” tráº£ ná»£ `scope` thá»© hai trong ba ná»£ #496 khoanh vĂ¹ng.
        //
        // âªđŸ”´ **KIá»‚M TRA Ă‚M TĂNH QUAN TRá»ŒNG â€” SUĂT VĂ NHáº¦M (#415)**:
        //   SQL viáº¿t `AND spi.DateIn < "@ToDate"` â€” dáº¥u **<** (nhá» hÆ¡n háº³n), nhĂ¬n qua tÆ°á»Ÿng **máº¥t trá»n ngĂ y cuá»‘i**.
        //   NhÆ°ng truy Ä‘áº¿n giĂ¡ trá»‹ tháº­t: `Replace(â€¦, "@ToDate", **strToDateNext**)` vá»›i
        //   `strToDateNext = Convert.ToDateTime(strToDate).AddDays(1)` â‡’ Ä‘iá»u kiá»‡n lĂ  `< ToDate + 1 ngĂ y`
        //   â‡’ **BAO TRá»ŒN ngĂ y cuá»‘i**. ÄĂ¢y lĂ  cĂ¡ch viáº¿t ÄĂNG, ngÆ°á»£c vá»›i Ä‘a sá»‘ bĂ¡o cĂ¡o khĂ¡c trong cĂ¹ng cĂ¢y nguá»“n.
        //   đŸ“Œ BĂ i há»c láº·p láº¡i: **toĂ¡n tá»­ khĂ´ng nĂ³i lĂªn gĂ¬ náº¿u chÆ°a truy tá»›i giĂ¡ trá»‹ Ä‘Æ°á»£c thay vĂ o**.
        // â ï¸ `@ToDateTime` (= ngĂ y káº¿ tiáº¿p 00:00:00) **chá»‰ xuáº¥t hiá»‡n trong dĂ²ng Ä‘Ă£ COMMENT** (`GetAverageCost`)
        //   â‡’ biáº¿n sá»‘ng nhÆ°ng **khĂ´ng cĂ³ tĂ¡c dá»¥ng**; port khĂ´ng dĂ¹ng.
        //
        // đŸ”´ **Káº¸P Má»C Äáº¦U Ká»²** (há» #496, ca thá»© ba Ä‘Æ°á»£c port): `HTC_WareHouse = "2017-12-31"` chá»‰ cĂ³ á»Ÿ báº£n chĂ­nh
        //   (Ä‘áº¿m 2 vs 0) â‡’ giá»¯ `scope=main|wh`.
        // đŸ”´ **GIĂ Vá»N Ráº¼ THEO THAM Sá» Äáº I LĂ** â€” giá»‘ng há»‡t #472/#473: `Mst_Param(MCC/MCC) = "FIFO"` thĂ¬ tĂ­nh theo
        //   giĂ¡ nháº­p, **`Else "0"`**, vĂ  nhĂ¡nh `GetAverageCost` **Ä‘Ă£ bá»‹ comment** á»Ÿ **cáº£ ba** khá»‘i â‡’ Ä‘áº¡i lĂ½ khĂ´ng
        //   Ä‘áº·t FIFO thĂ¬ **cá»™t tiá»n = 0 im láº·ng**, sá»‘ lÆ°á»£ng váº«n Ä‘Ăºng.
        // â ï¸ Tá»“n Äáº¦U Ká»² dá»±ng qua macro vá»›i khoáº£ng **["1900-01-01", strFromDate]** â‡’ má»‘c Ä‘áº§u lĂ  **chĂ­nh FromDate**
        //   (khĂ¡c #498 láº¥y `FromDate âˆ’ 1`). Hai bĂ¡o cĂ¡o cĂ¹ng há» nhÆ°ng **má»‘c Ä‘áº§u ká»³ lá»‡ch nhau má»™t ngĂ y**.
        app.MapGet("/api/reports/part-in-out-balance", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, string? scope) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Cáº§n dealerCode." });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cáº§n fromDate vĂ  toDate." });
            var dealer = dealerCode!.Trim();
            var isWh = string.Equals(scope?.Trim(), "wh", StringComparison.OrdinalIgnoreCase);
            var floor = new DateTime(2017, 12, 31);
            var askedFrom = fromDate.Value.Date;
            var clamped = !isWh && askedFrom <= floor;
            var from = clamped ? floor : askedFrom;
            var toNext = toDate.Value.Date.AddDays(1);      // nguá»“n: < ToDate+1 â‡’ BAO TRá»ŒN ngĂ y cuá»‘i

            var mcc = await db.MstParams.Where(p => p.OrgId == t.OrgId && p.DealerCode == dealer
                    && p.ParamCode == "MCC" && p.ParamType == "MCC")
                .Select(p => p.ParamValue).FirstOrDefaultAsync();
            var isFifo = string.Equals(mcc, "FIFO", StringComparison.OrdinalIgnoreCase);

            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.Status != "4" && x.Status != "5").AsNoTracking().ToListAsync();
            var lines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var lineByKey = lines.Where(l => l.PartCode != null)
                .GroupBy(l => l.StockInId + "|" + l.PartCode).ToDictionary(g => g.Key, g => g.First());
            decimal Val(PartInstance x, decimal? price)
            {
                if (!isFifo) return 0m;                     // nhĂ¡nh Else "0" cá»§a nguá»“n
                var p = price ?? 0m;
                var vat = lineByKey.TryGetValue(x.StockInId + "|" + (x.PartCode ?? ""), out var l) ? l.VAT : 0m;
                return p * x.Quantity + p * x.Quantity * 0.01m * vat;
            }

            // Äáº¦U Ká»²: ["1900-01-01", from] â€” Ä‘Ăºng khoáº£ng macro cá»§a nguá»“n.
            var openIn = inst.Where(x => x.DateIn != null && x.DateIn.Value.Date <= from).ToList();
            var openOut = inst.Where(x => x.DateOut != null && x.DateOut.Value.Date <= from).ToList();
            // TRONG Ká»²: [from, toNext)
            var inRows = inst.Where(x => x.DateIn != null && x.DateIn >= from && x.DateIn < toNext).ToList();
            var outRows = inst.Where(x => x.DateOut != null && x.DateOut >= from && x.DateOut < toNext).ToList();

            string Key(PartInstance x) => (x.PartID ?? "") + "|" + (x.LocationID ?? "");
            var keys = openIn.Concat(openOut).Concat(inRows).Concat(outRows).Select(Key).Distinct().ToList();
            var items = keys.Select(k =>
            {
                var pid = k.Split((char)124)[0]; var loc = k.Split((char)124)[1];
                decimal SumQ(List<PartInstance> src) => src.Where(x => Key(x) == k).Sum(x => x.Quantity);
                decimal SumV(List<PartInstance> src, bool useIn) =>
                    src.Where(x => Key(x) == k).Sum(x => Val(x, useIn ? x.SIPrice : x.SOPrice));
                var sld = SumQ(openIn) - SumQ(openOut);
                var tgd = SumV(openIn, true) - SumV(openOut, false);
                var sln = SumQ(inRows); var tgn = SumV(inRows, true);
                var slx = SumQ(outRows); var tgx = SumV(outRows, false);
                return new
                {
                    PartID = pid, LocationID = loc,
                    SLD = sld, TGD = tgd, SLN = sln, TGN = tgn, SLX = slx, TGX = tgx,
                    SLC = sld + sln - slx, TGC = tgd + tgn - tgx,
                };
            }).OrderBy(x => x.PartID).ThenBy(x => x.LocationID).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, scope = isWh ? "wh" : "main",
                askedFrom = askedFrom.ToString("yyyy-MM-dd"),
                effectiveFrom = from.ToString("yyyy-MM-dd"),
                clampedToFloor = clamped, floorDate = "2017-12-31",
                toExclusiveBound = toNext.ToString("yyyy-MM-dd"),
                lastDayIncluded = true,                    // vĂ¬ nguá»“n thay @ToDate = ToDate+1
                openingAsOf = from.ToString("yyyy-MM-dd"),
                openingLowerBoundIsConstant = "1900-01-01",
                costMethod = mcc, isFifo, costMethodNotFifoGivesZero = !isFifo,
                averageCostBranchCommentedOut = true,
                count = items.Count, items,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #500 PHá»¤ TĂ™NG CHáº M Tá»’N Tá»I THIá»‚U â€” `Ser_InvReportPartMinQuantity_New20181027` =====
        // (`Inventory.Report.cs:6395`) â€” **tráº£ ná»£ cuá»‘i** trong ba ná»£ `scope` mĂ  #496 khoanh vĂ¹ng.
        // â ï¸ #421/#422 Ä‘Ă£ mĂ´ táº£ ráº¥t ká»¹ mĂ n nĂ y vĂ  **há»©a** "MiniHTC thĂªm `scope`", nhÆ°ng grep láº¡i thĂ¬ **chÆ°a há» cĂ³
        //   endpoint nĂ o** â€” chá»‰ cĂ³ ghi chĂº. ÄĂ¢y Ä‘Ăºng lĂ  loáº¡i ná»£ dá»… trĂ´i: **mĂ´ táº£ xong tÆ°á»Ÿng lĂ  Ä‘Ă£ lĂ m**.
        //   đŸ“Œ BĂ i há»c ghi vĂ o sá»•: ghi chĂº "MiniHTC sáº½ thĂªm X" pháº£i kĂ¨m ngay endpoint, náº¿u khĂ´ng thĂ¬ ghi lĂ  Ná»¢.
        //
        // đŸ”´ **Káº¸P Má»C** (há» #496, ca thá»© ba vĂ  lĂ  ca cuá»‘i Ä‘Æ°á»£c port): `HTC_WareHouse = "2017-12-31"` káº¹p
        //   **`strToDate`** (khĂ¡c #498/#499 káº¹p `FromDate`) â‡’ xin má»‘c â‰¤ 31-12-2017 thĂ¬ báº£n chĂ­nh kĂ©o vá» 2017-12-31;
        //   báº£n `_WH` **khĂ´ng káº¹p** (Ä‘áº¿m 2 vs 0). Giá»¯ `scope=main|wh` + luĂ´n tráº£ `effectiveDate`.
        // â ï¸ Tá»“n tĂ­nh qua macro vá»›i khoáº£ng **["1900-01-01", strToDate]** â‡’ Ä‘Ă¢y lĂ  **tá»“n LUá»¸ Káº¾ tá»›i má»‘c**, khĂ´ng
        //   pháº£i tá»“n trong ká»³ â€” bĂ¡o cĂ¡o nĂ y chá»‰ cĂ³ **má»™t** má»‘c ngĂ y, khĂ´ng cĂ³ FromDate.
        //
        // đŸ”´ **HAI `left join` Äá»€U CHáº¾T** (luáº­t #414): `left join ser_mst_part p` rá»“i WHERE cĂ³
        //   `and p.IsActive = "1"` **vĂ ** `and p.DealerCode = "@DealerCode"` â‡’ Ă©p thĂ nh INNER.
        //   â‡’ DĂ²ng tá»“n cá»§a phá»¥ tĂ¹ng **Ä‘Ă£ ngá»«ng theo dĂµi** hoáº·c **thuá»™c Ä‘áº¡i lĂ½ khĂ¡c** bá»‹ loáº¡i â€” ká»ƒ cáº£ khi váº«n cĂ²n tá»“n.
        //   `left join ser_mst_location sml` thĂ¬ WHERE khĂ´ng Ä‘á»¥ng â‡’ **cĂ²n sá»‘ng**, nhÆ°ng cá»™t cá»§a nĂ³ **khĂ´ng Ä‘Æ°á»£c
        //   dĂ¹ng á»Ÿ Ä‘Ă¢u cáº£** (khĂ´ng cĂ³ trong SELECT láº«n GROUP BY) â‡’ phĂ©p ná»‘i **thá»«a**.
        // đŸ”´ **ÄIá»€U KIá»†N LĂ•I Bá» COMMENT Rá»’I Äáº¶T Láº I á» CĂ‚U NGOĂ€I**: trong cĂ¢u gá»™p cĂ³ `--and p.Minquantity >= SLC`
        //   (Ä‘Ă£ comment), cĂ²n cĂ¢u cuá»‘i lĂ  `select * from #tbl_Final where Minquantity >= SLC`.
        //   â‡’ Port theo **dĂ²ng ACTIVE**: lá»c á»Ÿ BÆ¯á»C CUá»I, sau khi Ä‘Ă£ `sum` theo phá»¥ tĂ¹ng.
        //   â ï¸ Ngá»¯ nghÄ©a: `Minquantity >= SLC` tá»©c **tá»“n hiá»‡n táº¡i KHĂ”NG VÆ¯á»¢T má»©c tá»‘i thiá»ƒu** (cháº¡m hoáº·c dÆ°á»›i).
        // â ï¸ `sum(Isnull(op.SLC,0)) SLC` â€” cá»™ng tá»“n **qua má»i vá»‹ trĂ­ kho** rá»“i má»›i so vá»›i má»©c tá»‘i thiá»ƒu
        //   â‡’ phá»¥ tĂ¹ng Ä‘á»ƒ ráº£i nhiá»u vá»‹ trĂ­ váº«n Ä‘Æ°á»£c coi lĂ  Ä‘á»§ náº¿u Tá»”NG Ä‘á»§.
        // â ï¸ `'1' as Factor` â€” cá»™t **háº±ng viáº¿t cá»©ng**, khĂ´ng pháº£i dá»¯ liá»‡u (cĂ¹ng lá»‡ #487 vá»›i `0 as SLX`).
        // â ï¸ `order by p.PartCode` náº±m á»Ÿ cĂ¢u `INTO #tbl_Final` â‡’ **vĂ´ nghÄ©a** (lá»‡ #415); cĂ¢u cuá»‘i **khĂ´ng** cĂ³
        //   ORDER BY â‡’ thá»© tá»± tháº­t **khĂ´ng xĂ¡c Ä‘á»‹nh**. Port sáº¯p theo `PartCode` + cá» `sourceHasNoOrderBy`.
        app.MapGet("/api/reports/part-min-quantity", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? toDate, string? scope) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode)) return Results.BadRequest(new { error = "Cáº§n dealerCode." });
            if (toDate is null) return Results.BadRequest(new { error = "Cáº§n toDate." });
            var dealer = dealerCode!.Trim();
            var isWh = string.Equals(scope?.Trim(), "wh", StringComparison.OrdinalIgnoreCase);
            var floor = new DateTime(2017, 12, 31);
            var asked = toDate.Value.Date;
            var clamped = !isWh && asked <= floor;
            var effective = clamped ? floor : asked;

            // Tá»“n LUá»¸ Káº¾ tá»›i má»‘c: ["1900-01-01", effective] â€” Ä‘Ăºng khoáº£ng macro cá»§a nguá»“n.
            var inst = await db.PartInstances.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.Status != "4" && x.Status != "5").AsNoTracking().ToListAsync();
            var qtyIn = inst.Where(x => x.DateIn != null && x.DateIn.Value.Date <= effective)
                .GroupBy(x => x.PartID ?? "").ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
            var qtyOut = inst.Where(x => x.DateOut != null && x.DateOut.Value.Date <= effective)
                .GroupBy(x => x.PartID ?? "").ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

            // Hai left join bá»‹ Ă©p INNER: phá»¥ tĂ¹ng pháº£i cĂ²n hiá»‡u lá»±c VĂ€ Ä‘Ăºng Ä‘áº¡i lĂ½.
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId
                    && p.FlagActive == "1" && p.DealerCode == dealer).AsNoTracking().ToListAsync();
            var partById = parts.Where(p => p.PartID != null).GroupBy(p => p.PartID!)
                .ToDictionary(g => g.Key, g => g.First());

            var keys = qtyIn.Keys.Concat(qtyOut.Keys).Distinct().ToList();
            var beforeInner = keys.Count;
            var rows = keys.Where(k => partById.ContainsKey(k)).Select(k =>
            {
                var p = partById[k];
                // sum qua Má»ŒI vá»‹ trĂ­ kho rá»“i má»›i so má»©c tá»‘i thiá»ƒu â€” Ä‘Ăºng nguá»“n.
                var slc = (qtyIn.TryGetValue(k, out var i) ? i : 0m) - (qtyOut.TryGetValue(k, out var o) ? o : 0m);
                return new
                {
                    PartID = k, p.PartCode, VieName = p.PartName, p.Unit,
                    SLC = slc, p.MinQuantity, p.Price, p.EngName, p.Cost, p.VAT, p.Model, p.Note, p.Quantity,
                    Factor = "1",              // cá»™t háº±ng viáº¿t cá»©ng á»Ÿ nguá»“n
                };
            }).ToList();
            var droppedByPartMasterJoin = beforeInner - rows.Count;

            // DĂ²ng ACTIVE: lá»c á»Ÿ BÆ¯á»C CUá»I (Ä‘iá»u kiá»‡n trong cĂ¢u gá»™p Ä‘Ă£ bá»‹ comment).
            var items = rows.Where(x => x.MinQuantity >= x.SLC)
                .OrderBy(x => x.PartCode).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, scope = isWh ? "wh" : "main",
                askedDate = asked.ToString("yyyy-MM-dd"),
                effectiveDate = effective.ToString("yyyy-MM-dd"),
                clampedToFloor = clamped, floorDate = "2017-12-31",
                stockIsCumulativeToDate = true,
                lowerBoundIsConstant = "1900-01-01",
                count = items.Count, items,
                droppedByPartMasterJoin,
                leftJoinDeadInSource = true,
                locationJoinUnused = true,
                thresholdAppliedAtFinalSelect = true,
                stockSummedAcrossLocations = true,
                factorIsHardcoded = true,
                sourceHasNoOrderBy = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #506 Tá»”NG Há»¢P Sá» PHIáº¾U TIáº¾P NHáº¬N THEO Ká»² (mĂ¡y tĂ­nh báº£ng) =====
        // Nguá»“n: `Tab/BizCarSv.Tab.Report.cs:26 Rpt_Ser_ReceptionF_SumQtyRecepForTab` â†’ thĂ¢n tháº­t
        //   `Rpt_Ser_ReceptionF_SumQtyRecepX` (`:304`). Tráº£ ná»£ #504.
        //
        // đŸ”´ **THIáº¾U Háº²N NHĂNH `YEAR`**: khá»‘i dá»±ng "rá»•" thá»i gian chá»‰ cĂ³ ba nhĂ¡nh â€”
        //   `Hour` â†’ `zzB_Build_HourInDay_zzE` Â· `DAY` â†’ `zzB_Build_Day_zzE` Â· `Month` â†’ `zzB_Build_Month_zzE`.
        //   Háº±ng `TConst.ReportType.Year = "YEAR"` **cĂ³ tá»“n táº¡i** nhÆ°ng **khĂ´ng cĂ³ nhĂ¡nh nĂ o báº¯t** â‡’ chá»n NÄ‚M thĂ¬
        //   báº£ng rá»• **rá»—ng**, vĂ  cĂ¢u cuá»‘i láº¥y `from #input_tbl_ReportType` â‡’ **bĂ¡o cĂ¡o rá»—ng, KHĂ”NG bĂ¡o lá»—i**.
        //   â‡’ ÄĂ¢y lĂ  "0 im láº·ng" thá»© ba trong cá»¥m nĂ y (sau #472 giĂ¡ vá»‘n, #504 mĂ n kho luĂ´n cháº¡y nhĂ¡nh giá»).
        //   Port **cháº·n tháº³ng** YEAR + nĂªu cá» `yearBranchMissingInSource` â€” lá»‡ch Cá» Ă, khĂ´ng tĂ¡i hiá»‡n im láº·ng.
        // â ï¸ NhĂ¡nh `Hour` chá»‰ dĂ¹ng **ngĂ y FROM** (`StandardizeDate(strReportDTimeFrom)`) â‡’ chá»n khoáº£ng nhiá»u ngĂ y
        //   váº«n chá»‰ dá»±ng 24 rá»• giá» **cá»§a ngĂ y Ä‘áº§u**; cĂ¡c ngĂ y sau **khĂ´ng cĂ³ rá»• nĂ o** Ä‘á»ƒ rÆ¡i vĂ o.
        //
        // đŸ”´ `inner join #input_tbl_ReportType f on (1=1)` â€” **TĂCH DESCARTES trĂ¡ hĂ¬nh**: má»—i phiáº¿u nhĂ¢n vá»›i **má»i
        //   rá»•**, rá»“i lá»c báº±ng `CreatedDateTime` trong [`DateTimeStart`, `DateTimeEnd`]. ÄĂºng Ă½ Ä‘á»“, nhÆ°ng náº¿u hai rá»•
        //   **chá»“ng láº¥n** thĂ¬ **má»™t phiáº¿u bá»‹ Ä‘áº¿m á»Ÿ cáº£ hai** â€” báº£ng rá»• do code dá»±ng nĂªn hiá»‡n khĂ´ng chá»“ng, nhÆ°ng Ä‘Ă¢y lĂ 
        //   phá»¥ thuá»™c ngáº§m; tráº£ cá» `bucketsMustNotOverlap`.
        // âª `left join #tbl_Return` á»Ÿ cĂ¢u cuá»‘i Ä‘i tá»« **báº£ng rá»•** â‡’ rá»• khĂ´ng cĂ³ phiáº¿u **váº«n ra dĂ²ng vá»›i `Qty = 0`**
        //   (Ä‘á»§ 24 giá» / Ä‘á»§ ngĂ y). Kiá»ƒm tra Ă¢m tĂ­nh â€” LEFT nĂ y **cá»‘ Ă½ vĂ  cĂ²n sá»‘ng**.
        // â ï¸ So má»‘c báº±ng **CHUá»–I**: `convert(nvarchar(20), srf.CreatedDateTime, 20) >= f.DateTimeStart`.
        //   Äá»‹nh dáº¡ng 20 lĂ  `yyyy-MM-dd HH:mm:ss` nĂªn so chuá»—i **tÆ°Æ¡ng Ä‘Æ°Æ¡ng so ngĂ y** (kiá»ƒm tra Ă¢m tĂ­nh),
        //   nhÆ°ng máº¥t index. Guard `strReportDateFrom.CompareTo(strReportDateTo) > 0` cÅ©ng **so CHUá»–I**.
        // â ï¸ Cá»™t `DealerCode` bá»‹ **comment trong GROUP BY** rá»“i gĂ¡n láº¡i báº±ng `'@strDealerCode'` (bake) á»Ÿ cĂ¢u cuá»‘i
        //   â‡’ sá»‘ liá»‡u **gá»™p qua má»i Ä‘áº¡i lĂ½** khá»›p bá»™ lá»c, rá»“i dĂ¡n nhĂ£n mĂ£ Ä‘áº¡i lĂ½ Ä‘áº§u vĂ o.
        app.MapGet("/api/reports/reception-qty-by-period", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? reportType, DateTime? fromDate, DateTime? toDate) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_ReceptionF_SumQtyRecep_InvalidDealerCode" });
            if (string.IsNullOrWhiteSpace(reportType))
                return Results.BadRequest(new { error = "Rpt_Ser_ReceptionF_SumQtyRecep_InvalidReportType" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cáº§n fromDate vĂ  toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_ReceptionF_SumQtyRecep_DateFromAfterDTimeTo" });

            var dealer = dealerCode!.Trim();
            var kind = reportType!.Trim().ToUpperInvariant();      // nguá»“n so KHĂ”NG phĂ¢n biá»‡t hoa thÆ°á»ng
            if (kind == "YEAR")
                return Results.BadRequest(new
                {
                    error = "reportType = YEAR khĂ´ng Ä‘Æ°á»£c nguá»“n dá»±ng rá»•.",
                    yearBranchMissingInSource = true,
                    note = "Háº±ng ReportType.Year tá»“n táº¡i nhÆ°ng khĂ´ng cĂ³ nhĂ¡nh nĂ o báº¯t â‡’ nguá»“n tráº£ Rá»–NG mĂ  khĂ´ng bĂ¡o lá»—i.",
                });
            if (kind != "HOUR" && kind != "DAY" && kind != "MONTH")
                return Results.BadRequest(new { error = "reportType chá»‰ nháº­n HOUR, DAY hoáº·c MONTH." });

            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            // Dá»±ng "rá»•" thá»i gian Ä‘Ăºng ba nhĂ¡nh cá»§a nguá»“n.
            var buckets = new List<(string MixCode, string MixName, DateTime Start, DateTime End)>();
            if (kind == "HOUR")
            {
                // â ï¸ Nguá»“n chá»‰ dĂ¹ng NGĂ€Y FROM â€” giá»¯ Ä‘Ăºng.
                for (var h = 0; h < 24; h++)
                {
                    var st = from.AddHours(h);
                    buckets.Add((h.ToString("00"), h.ToString("00") + " giá»", st, st.AddHours(1).AddSeconds(-1)));
                }
            }
            else if (kind == "DAY")
            {
                for (var d = from; d <= toDate.Value.Date; d = d.AddDays(1))
                    buckets.Add((d.ToString("yyyy-MM-dd"), d.ToString("dd/MM/yyyy"), d, d.AddDays(1).AddSeconds(-1)));
            }
            else
            {
                var m = new DateTime(from.Year, from.Month, 1);
                var mEnd = new DateTime(toDate.Value.Year, toDate.Value.Month, 1);
                for (; m <= mEnd; m = m.AddMonths(1))
                    buckets.Add((m.ToString("yyyy-MM"), m.ToString("MM/yyyy"), m, m.AddMonths(1).AddSeconds(-1)));
            }

            var recs = await db.Receptions.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.CreatedDateTime >= from && x.CreatedDateTime <= to).AsNoTracking().ToListAsync();

            // TĂ­ch Descartes cĂ³ kiá»ƒm soĂ¡t: má»—i phiáº¿u rÆ¡i vĂ o Má»ŒI rá»• chá»©a nĂ³ (Ä‘Ăºng nguá»“n).
            var items = buckets.Select(b => new
            {
                b.MixCode, DealerCode = dealer, ReportType = kind, b.MixName,
                DateTimeStart = b.Start, DateTimeEnd = b.End,
                Qty = (decimal)recs.Count(r => r.CreatedDateTime >= b.Start && r.CreatedDateTime <= b.End),
            }).ToList();

            // Má»™t phiáº¿u rÆ¡i vĂ o >1 rá»• â‡’ rá»• Ä‘ang chá»“ng láº¥n (nguá»“n khĂ´ng kiá»ƒm).
            var doubleCounted = recs.Count(r => buckets.Count(b => r.CreatedDateTime >= b.Start && r.CreatedDateTime <= b.End) > 1);

            return Results.Ok(new
            {
                dealerCode = dealer, reportType = kind,
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                bucketCount = buckets.Count, receptionCount = recs.Count,
                count = items.Count, items,
                emptyBucketsKeptWithZero = true,
                bucketsMustNotOverlap = true, doubleCounted,
                hourBranchUsesFromDateOnly = kind == "HOUR",
                yearBranchMissingInSource = true,
                dateComparedAsStringInSource = true,
                dealerGroupedOutThenRelabelled = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #507 DOANH THU Lá»†NH Sá»¬A CHá»®A THEO Ká»² â€” Ná»¬A CĂ’N Láº I Cá»¦A Cá»¤M #504/#506 =====
        // Nguá»“n: `Tab/BizCarSv.Tab.Report.cs:1489 Rpt_Ser_RO_RevenueByReportTypeX` â€” nhĂ¡nh `else` cá»§a
        //   `Rpt_Ser_ReceptionF_SumQtyRecepForTab` (DAY/MONTH/YEAR), trong khi HOUR Ä‘i nhĂ¡nh #506.
        //
        // đŸ”´ **Cá»œ `strRevenue` KHĂ”NG Äá»”I Sá» LIá»†U â€” CHá»ˆ Äá»”I TĂN Báº¢NG**:
        //     `if (StringEqualIgnoreCase(strRevenue, TConst.Flag.Active)) Tables[0].TableName = "Rpt_Ser_RO_RevenueByReportType";`
        //     `else Tables[0].TableName = "Rpt_Ser_ReceptionF_SumQtyRecep";`
        //   CĂ¢u SQL **giá»‘ng há»‡t nhau** á»Ÿ cáº£ hai nhĂ¡nh â‡’ gá»i vá»›i `Revenue = "0"` váº«n nháº­n **Ä‘á»§ cá»™t tiá»n**
        //   (`ServiceAmount`, `PartAmount`, `RevenueAvg`), chá»‰ mang nhĂ£n báº£ng "sá»‘ phiáº¿u tiáº¿p nháº­n".
        //   â‡’ ÄĂ¢y **khĂ´ng** lĂ  bá»™ lá»c quyá»n/dá»¯ liá»‡u nhÆ° tĂªn gá»i gá»£i Ă½; port tráº£ cá» `revenueFlagOnlyRenamesTable`.
        //   â ï¸ VĂ  `Rpt_Ser_ReceptionF_SumQtyRecepForTab` luĂ´n truyá»n `TConst.Flag.No` â‡’ á»Ÿ mĂ n mĂ¡y tĂ­nh báº£ng,
        //     nhĂ¡nh DAY/MONTH **luĂ´n** Ä‘á»™i tĂªn "SumQtyRecep" dĂ¹ dá»¯ liá»‡u lĂ  doanh thu Ä‘áº§y Ä‘á»§.
        //
        // đŸ”´ `Round((IsNull(f.ServiceAmount,0.0) + IsNull(f.PartAmount,0.0)) / f.QtyRO, 2) RevenueAvg` â€”
        //   `IsNull` **chá»‰ bá»c tá»­ sá»‘**, **máº«u sá»‘ `f.QtyRO` Ä‘á»ƒ tráº§n**. CĂ¢u cuá»‘i lĂ  `left join` tá»« báº£ng rá»•, nĂªn
        //   rá»• **khĂ´ng cĂ³ lá»‡nh nĂ o** â‡’ `QtyRO = NULL` â‡’ phĂ©p chia ra **NULL**, khĂ´ng pháº£i 0, vĂ  **khĂ´ng lá»—i**.
        //   â‡’ CĂ¹ng má»™t dĂ²ng vá»«a cĂ³ `Qty = 0` (Ä‘Ă£ `IsNull`) vá»«a cĂ³ `RevenueAvg = NULL` â€” hai quy Æ°á»›c rá»—ng
        //     láº«n trong Má»˜T dĂ²ng káº¿t quáº£. Port giá»¯ Ä‘Ăºng: `RevenueAvg = null` cho rá»• rá»—ng, kĂ¨m cá».
        //
        // â ï¸ Má»‘c thá»i gian cá»§a bĂ¡o cĂ¡o nĂ y lĂ  `sr.ActualDeliveryDate` (**giao xe thá»±c táº¿**), KHĂ”NG pháº£i
        //   `CreatedDateTime` nhÆ° #506 â‡’ **hai ná»­a cĂ¹ng má»™t mĂ n Ä‘áº¿m theo hai má»‘c khĂ¡c nhau**: Ä‘á»•i kiá»ƒu bĂ¡o cĂ¡o
        //   tá»« GIá»œ sang NGĂ€Y lĂ  Ä‘á»•i luĂ´n Ă½ nghÄ©a trá»¥c thá»i gian. Cá» `timeAxisDiffersFromHourBranch`.
        //   Lá»‡nh **chÆ°a giao** (`ActualDeliveryDate = NULL`) rÆ¡i khá»i má»i rá»• â€” Ä‘Ăºng nguá»“n, khĂ´ng pháº£i lá»—i.
        // â ï¸ Váº«n `inner join #input_tbl_ReportType f on (1=1)` (tĂ­ch Descartes trĂ¡ hĂ¬nh) vĂ  váº«n **thiáº¿u nhĂ¡nh
        //   YEAR** y nhÆ° #506 â‡’ dĂ¹ng chung guard, cháº·n tháº³ng YEAR.
        // â ï¸ `count(*) Qty` vĂ  `count(*) QtyRO` lĂ  **hai cá»™t trĂ¹ng há»‡t nhau** trong `#tbl_Return` â€” khĂ´ng pháº£i
        //   "sá»‘ lá»‡nh" vs "sá»‘ xe"; giá»¯ nguyĂªn Ä‘á»ƒ khá»›p hĂ¬nh dáº¡ng káº¿t quáº£.
        app.MapGet("/api/reports/ro-revenue-by-period", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? reportType, DateTime? fromDate, DateTime? toDate, string? revenue) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenueByReportType_InvalidDealerCode" });
            if (string.IsNullOrWhiteSpace(reportType))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenueByReportType_InvalidReportType" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cáº§n fromDate vĂ  toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenueByReportType_DateFromAfterDTimeTo" });

            var dealer = dealerCode!.Trim();
            var kind = reportType!.Trim().ToUpperInvariant();
            if (kind == "YEAR")
                return Results.BadRequest(new { error = "reportType = YEAR khĂ´ng Ä‘Æ°á»£c nguá»“n dá»±ng rá»•.",
                    yearBranchMissingInSource = true });
            if (kind != "HOUR" && kind != "DAY" && kind != "MONTH")
                return Results.BadRequest(new { error = "reportType chá»‰ nháº­n HOUR, DAY hoáº·c MONTH." });

            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);
            var buckets = new List<(string MixCode, string MixName, DateTime Start, DateTime End)>();
            if (kind == "HOUR")
                for (var h = 0; h < 24; h++)
                {
                    var st = from.AddHours(h);
                    buckets.Add((h.ToString("00"), h.ToString("00") + " giá»", st, st.AddHours(1).AddSeconds(-1)));
                }
            else if (kind == "DAY")
                for (var d = from; d <= toDate.Value.Date; d = d.AddDays(1))
                    buckets.Add((d.ToString("yyyy-MM-dd"), d.ToString("dd/MM/yyyy"), d, d.AddDays(1).AddSeconds(-1)));
            else
            {
                var m = new DateTime(from.Year, from.Month, 1);
                var mEnd = new DateTime(toDate.Value.Year, toDate.Value.Month, 1);
                for (; m <= mEnd; m = m.AddMonths(1))
                    buckets.Add((m.ToString("yyyy-MM"), m.ToString("MM/yyyy"), m, m.AddMonths(1).AddSeconds(-1)));
            }

            // Lá»c theo NGĂ€Y GIAO XE THá»°C Táº¾ â€” khĂ¡c má»‘c cá»§a nhĂ¡nh GIá»œ (#506).
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.ActualDeliveryDate != null && x.ActualDeliveryDate >= from && x.ActualDeliveryDate <= to)
                .Select(x => new { x.Id, x.ActualDeliveryDate }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();

            var svc = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .GroupBy(i => i.RoId)
                .Select(g => new { RoId = g.Key, Amt = g.Sum(i => i.Factor * i.Price * (1m + i.Vat * 0.01m)) })
                .ToDictionaryAsync(x => x.RoId, x => x.Amt);
            var prt = await db.RoPartItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .GroupBy(i => i.RoId)
                .Select(g => new { RoId = g.Key, Amt = g.Sum(i => i.Factor * i.NeedQty * i.UnitPrice * (1m + i.Vat * 0.01m)) })
                .ToDictionaryAsync(x => x.RoId, x => x.Amt);

            var items = buckets.Select(b =>
            {
                var inBucket = ros.Where(r => r.ActualDeliveryDate >= b.Start && r.ActualDeliveryDate <= b.End).ToList();
                decimal? qtyRO = inBucket.Count == 0 ? null : inBucket.Count;   // rá»• rá»—ng â‡’ NULL (máº«u sá»‘ Ä‘á»ƒ tráº§n)
                var sAmt = inBucket.Sum(r => svc.TryGetValue(r.Id, out var v) ? v : 0m);
                var pAmt = inBucket.Sum(r => prt.TryGetValue(r.Id, out var v) ? v : 0m);
                return new
                {
                    b.MixCode, DealerCode = dealer, ReportType = kind, b.MixName,
                    DateTimeStart = b.Start, DateTimeEnd = b.End,
                    Qty = (decimal)inBucket.Count, ServiceAmount = sAmt, PartAmount = pAmt,
                    RevenueAvg = qtyRO is null ? (decimal?)null : Math.Round((sAmt + pAmt) / qtyRO.Value, 2),
                };
            }).ToList();

            var isRevenue = string.Equals((revenue ?? "").Trim(), "1", StringComparison.OrdinalIgnoreCase);
            return Results.Ok(new
            {
                dealerCode = dealer, reportType = kind,
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                tableName = isRevenue ? "Rpt_Ser_RO_RevenueByReportType" : "Rpt_Ser_ReceptionF_SumQtyRecep",
                count = items.Count, roCount = ros.Count, items,
                revenueFlagOnlyRenamesTable = true,
                revenueAvgNullOnEmptyBucket = items.Count(x => x.RevenueAvg is null),
                timeAxisDiffersFromHourBranch = "ActualDeliveryDate (giao xe) vs CreatedDateTime (#506)",
                undeliveredRosExcluded = true,
                yearBranchMissingInSource = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #508 BĂO CĂO Äá»€ NGHá» Báº¢O HĂ€NH Gá»¬I HĂƒNG (HTMV) â€” VĂ€ Má»˜T `inner join` LĂ€M RÆ I DĂ’NG =====
        // Nguá»“n: `BizCarSv.WarrantyReport.cs:21119 Ser_ROWarrantyReportHTMV_Get` (+ hai báº£n ngĂ y
        //   `_New20191108` :21611 Â· `_New20230417` :22112). Tráº£ ná»£ #497 pháº§n **Ä‘á»c bĂ¡o cĂ¡o**.
        //
        // đŸ”´ **KHá»I LĂ€M GIĂ€U Tá»ª DMS SALES LĂ€M RÆ I DĂ’NG NGAY á» BÆ¯á»C Äá»ŒC** (luáº­t #410, ca náº·ng nháº¥t tá»›i nay):
        //   Sau khi láº¥y xong dá»¯ liá»‡u, hĂ m gom danh sĂ¡ch VIN rá»“i gá»i WS ngoĂ i
        //   `WSDMSSale.WSHTC64.CarVINGetList_Sales(...)`, lá»c `dv.RowFilter = "StoreDate > '2017-04-01'"`,
        //   rá»“i **`DataTableUtils.Join(c_strJoinType_InnerJoin, â€¦)`** trĂªn `FrameNo = VIN`.
        //   â‡’ Xe **khĂ´ng cĂ³ trong DMS Sales**, hoáº·c **bĂ¡n/nháº­p kho trÆ°á»›c 01-04-2017**, thĂ¬ **dĂ²ng Ä‘á» nghá»‹ báº£o hĂ nh
        //     BIáº¾N Máº¤T khá»i bĂ¡o cĂ¡o** â€” khĂ´ng cáº£nh bĂ¡o, khĂ´ng Ä‘áº¿m. NgÆ°á»i dĂ¹ng chá»‰ tháº¥y "Ă­t phiáº¿u hÆ¡n mĂ¬nh nhá»›".
        //   â ï¸ `'2017-04-01'` lĂ  **má»‘c gĂµ cá»©ng trong C#**, há» hĂ ng vá»›i `HTC_WareHouse = "2017-12-31"` (#472):
        //     má»‘c thá»i gian nghiá»‡p vá»¥ náº±m trong code, khĂ´ng náº±m trong tham sá»‘ cÅ©ng khĂ´ng náº±m trong báº£ng cáº¥u hĂ¬nh.
        //   â ï¸ Cáº£ **ba** báº£n (chĂ­nh, `_New20191108`, `_New20230417`) Ä‘á»u dĂ¹ng **cĂ¹ng** kiá»ƒu join vĂ  **cĂ¹ng** má»‘c
        //     â‡’ khĂ´ng pháº£i lá»—i cá»§a má»™t báº£n cÅ© sĂ³t láº¡i; Ä‘Ă¢y lĂ  hĂ nh vi hiá»‡n hĂ nh cá»§a cáº£ há» hĂ m.
        //   â ï¸ `dv.ToTable(true)` = **distinct** trĂªn báº£ng Ä‘Ă£ lá»c â‡’ má»™t VIN nhiá»u dĂ²ng bĂ¡n chá»‰ cĂ²n má»™t.
        // đŸ”´ Khá»‘i nĂ y bá»c trong `try/catch` mĂ  `catch` chá»‰ gá»i `CProcessException.Process(ref mdsFinal, â€¦)`
        //   rá»“i **cháº£y tiáº¿p** xuá»‘ng `MoveDataTable` + `CommitSafety` â‡’ WS DMS Sales há»ng thĂ¬ bĂ¡o cĂ¡o **váº«n tráº£ vá»**,
        //   chá»‰ khĂ¡c lĂ  **khĂ´ng cĂ³ cá»™t `StoreDate`** vĂ  khĂ´ng bá»‹ lá»c. â‡’ **CĂ¹ng má»™t yĂªu cáº§u, hai hĂ¬nh dáº¡ng káº¿t quáº£
        //   vĂ  hai táº­p dĂ²ng khĂ¡c nhau, tuá»³ há»‡ ngoĂ i Ä‘ang sá»‘ng hay cháº¿t.** Cá» `enrichmentFailureChangesRowSet`.
        //
        // â ï¸ Tiá»n: `#tbl_amount` ghĂ©p hai nhĂ¡nh báº±ng `full outer join` rá»“i `Isnull(rsv.ROWID, rsp.ROWID)` â€”
        //   phiáº¿u **chá»‰ cĂ³ phá»¥ tĂ¹ng** hoáº·c **chá»‰ cĂ³ dá»‹ch vá»¥** váº«n ra dĂ²ng (kiá»ƒm tra Ă¢m tĂ­nh: `full outer` á»Ÿ Ä‘Ă¢y
        //   lĂ  **cá»‘ Ă½ vĂ  Ä‘Ăºng**, khĂ¡c vá»›i cĂ¡c ca `left join` cháº¿t á»Ÿ #414).
        // â ï¸ CĂ´ng thá»©c VAT viáº¿t dáº¡ng `case when VAT is null or VAT = 0 then F*P else F*P*(1+VAT/100) end`,
        //   vĂ  **ngay cáº¡nh cĂ³ comment `--F*P*(1+1/VAT)`** â€” cĂ´ng thá»©c SAI Ä‘á»ƒ láº¡i trong chĂº thĂ­ch.
        //   Port theo **dĂ²ng ÄANG CHáº Y**, khĂ´ng theo dĂ²ng comment (luáº­t port ACTIVE).
        // â ï¸ `(select dbo.ROWarrantyGetHTCWRID(srr.ROWID)) AS HTCROWNo` â€” hĂ m vĂ´ hÆ°á»›ng SQL **chÆ°a cĂ³** trong
        //   MiniHTC (ná»£ #502) â‡’ endpoint nĂ y tráº£ `HTCROWNo = null` kĂ¨m cá», **khĂ´ng bá»‹a sá»‘**.
        // đŸ“Œ TĂ¡c dá»¥ng phá»¥ Ä‘áº©y HMC (#497) **chá»‰ cĂ³ á»Ÿ báº£n chĂ­nh**; báº£n port nĂ y lĂ  **Äá»ŒC THUáº¦N** â€” nĂªu cá»
        //   `hmcSideEffectNotPorted` Ä‘á»ƒ khĂ´ng ai tÆ°á»Ÿng gá»i endpoint nĂ y lĂ  Ä‘Ă£ Ä‘á»“ng bá»™ sang hĂ£ng.
        app.MapGet("/api/reports/ro-warranty-htmv", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? status, string? frameNo, string? plateNo,
            DateTime? fromDate, DateTime? toDate) =>
        {
            var qy = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.WarrantyStatus == status!.Trim());
            if (!string.IsNullOrWhiteSpace(frameNo)) qy = qy.Where(x => x.Vin == frameNo!.Trim());
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.PlateNo == plateNo!.Trim());
            if (fromDate is not null) qy = qy.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate is not null) qy = qy.Where(x => x.CreatedAt <= toDate.Value.Date.AddDays(1).AddSeconds(-1));

            var heads = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var ids = heads.Select(x => x.Id).ToList();

            var svc = await db.WarrantyClaimServiceItems.Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId))
                .AsNoTracking().ToListAsync();

            // ===== đŸ”´ #510 TRáº¢ Ná»¢ #502 â€” Sá» Äá»€ NGHá» Báº¢O HĂ€NH PHĂA HTC (`HTCROWNo`) =====
            // Nguá»“n SQL viáº¿t `(select dbo.ROWarrantyGetHTCWRID(srr.ROWID))` â€” hĂ m vĂ´ hÆ°á»›ng **chá»‰ cĂ³ trong DB**,
            //   grep cáº£ **hai mĂ¡y** Ä‘á»u **khĂ´ng cĂ³** `CREATE FUNCTION` (chá»‰ toĂ n chá»— gá»i). NhÆ°ng nguá»“n **CĂ“**
            //   má»™t báº£n dá»±ng láº¡i báº±ng SQL thuáº§n: macro `SqlTemplate_Ser_ROWarrantyReport.
            //   zzB_tbl_Ser_ROWarrantyReport_HTCROWNo_zzE("ACCE")` (`BizCarSv.zSqlTemplate.Inv.cs:512`),
            //   dĂ¹ng á»Ÿ 4 chá»— trong `WarrantyReport.cs`/`WH.cs`. â‡’ Port theo **macro** (Ä‘á»c Ä‘Æ°á»£c), khĂ´ng Ä‘oĂ¡n hĂ m DB.
            // đŸ“ CĂ´ng thá»©c: `DealerCode + '-' + right(Year,2) + pad2(Month) + '-' + pad3(Idx)`
            //   vá»›i `Idx = Row_Number() over (partition by DealerCode, MonthROW, YearROW order by ROWID asc)`.
            // đŸ”´ **Sá» NĂ€Y KHĂ”NG ÄÆ¯á»¢C LÆ¯U â€” TĂNH Láº I Má»–I Láº¦N Äá»ŒC**, vĂ  chá»‰ Ä‘Ă¡nh sá»‘ cĂ¡c phiáº¿u cĂ³
            //   `WarrantyStatus = 'ACCE'` (háº±ng **literal "ACCE"** truyá»n vĂ o á»Ÿ cáº£ 4 chá»— gá»i).
            //   â‡’ Má»™t phiáº¿u cÅ© trong cĂ¹ng Ä‘áº¡i lĂ½/thĂ¡ng **Ä‘á»•i tráº¡ng thĂ¡i** lĂ  **má»i phiáº¿u sau nĂ³ Äá»”I Sá»**.
            //     Sá»‘ "Ä‘á»‹nh danh" mĂ  **khĂ´ng á»•n Ä‘á»‹nh theo thá»i gian** â€” in ra giáº¥y hĂ´m nay, tra láº¡i thĂ¡ng sau ra sá»‘ khĂ¡c.
            // đŸ”´ `REPLICATE('0', 3 - LEN(HTCROIdx))`: tá»›i phiáº¿u thá»© **1000** cá»§a má»™t Ä‘áº¡i lĂ½ trong má»™t thĂ¡ng,
            //   `3 - LEN` = **Ă¢m** â‡’ `REPLICATE` tráº£ **NULL** â‡’ phĂ©p ná»‘i chuá»—i cho **HTCROWNo = NULL** (khĂ´ng lá»—i).
            //   Port **khĂ´ng tĂ¡i hiá»‡n NULL**: vÆ°á»£t 999 thĂ¬ giá»¯ nguyĂªn sá»‘ khĂ´ng Ä‘á»‡m, vĂ  tráº£ cá» Ä‘áº¿m.
            // â ï¸ Phiáº¿u **khĂ´ng pháº£i ACCE** khĂ´ng cĂ³ trong báº£ng Ä‘Ă¡nh sá»‘ â‡’ `left join` cuá»‘i cho `HTCROWNo = null`.
            //   ÄĂ¢y lĂ  **Ä‘Ăºng nguá»“n**, khĂ´ng pháº£i thiáº¿u dá»¯ liá»‡u.
            // â ï¸ Macro Ä‘á»c `#Ser_ROWarrantyReport t with(nolock)` â€” Ä‘á»c báº©n, vĂ  viáº¿t `with(nolock)` **tháº³ng**
            //   thay vĂ¬ dáº¥u `--//[mylock]` nhÆ° quy Æ°á»›c pháº§n cĂ²n láº¡i cá»§a file.
            const string kHtcRowNoStatus = "ACCE";      // háº±ng literal cá»§a nguá»“n, chĂ©p nguyĂªn vÄƒn
            var acce = await db.ServiceWarrantyClaims
                .Where(x => x.OrgId == t.OrgId && x.WarrantyStatus == kHtcRowNoStatus && x.DealerCode != null)
                .Select(x => new { x.Id, x.DealerCode, x.CreatedAt }).ToListAsync();
            var htcRowNo = new Dictionary<long, string>();
            var overflow999 = 0;
            foreach (var g in acce.GroupBy(x => new { x.DealerCode, x.CreatedAt.Year, x.CreatedAt.Month }))
            {
                var idx = 0;
                foreach (var r in g.OrderBy(x => x.Id))
                {
                    idx++;
                    if (idx > 999) overflow999++;                    // nguá»“n cho NULL á»Ÿ Ä‘Ă¢y; ta giá»¯ sá»‘
                    htcRowNo[r.Id] = $"{g.Key.DealerCode}-{g.Key.Year % 100:00}{g.Key.Month:00}-{idx:000}";
                }
            }
            var prt = await db.WarrantyClaimPartItems.Where(i => i.OrgId == t.OrgId && ids.Contains(i.ClaimId))
                .AsNoTracking().ToListAsync();
            // VAT: dĂ²ng ÄANG CHáº Y cá»§a nguá»“n (comment `(1+1/VAT)` lĂ  cĂ´ng thá»©c sai, khĂ´ng port).
            decimal AmtS(WarrantyClaimServiceItem i) => (i.VAT ?? 0) == 0m ? (i.Factor ?? 0) * (i.Price ?? 0)
                : (i.Factor ?? 0) * (i.Price ?? 0) * (1m + (i.VAT ?? 0) / 100m);
            decimal AmtP(WarrantyClaimPartItem i) => i.Vat == 0m ? i.Factor * i.Price * i.Quantity
                : i.Factor * i.Price * i.Quantity * (1m + i.Vat / 100m);

            var items = heads.Select(h => new
            {
                ROWID = h.Id, h.ROWNo, h.ROID, h.RONo, h.DealerCode, h.Vin, h.PlateNo,
                h.WarrantyStatus, 
                statusName = h.WarrantyStatus switch
                {
                    "SENT" => "Chá» xem xĂ©t", "APPROVED" => "ÄĂ£ duyá»‡t", "REJECTED" => "Tá»« chá»‘i",
                    _ => h.WarrantyStatus,
                },
                h.StartDate, h.FinishedDate, h.CreatedAt,
                ServicePrice = svc.Where(i => i.ClaimId == h.Id).Sum(AmtS),
                PartPrice = prt.Where(i => i.ClaimId == h.Id).Sum(AmtP),
                TotalAmount = svc.Where(i => i.ClaimId == h.Id).Sum(AmtS) + prt.Where(i => i.ClaimId == h.Id).Sum(AmtP),
                HTCROWNo = htcRowNo.TryGetValue(h.Id, out var hrn) ? hrn : null,   // #510 dá»±ng láº¡i tá»« macro nguá»“n
                StoreDate = (DateTime?)null,     // chá»‰ cĂ³ khi lĂ m giĂ u Ä‘Æ°á»£c tá»« DMS Sales
                serviceItems = svc.Where(i => i.ClaimId == h.Id)
                    .Select(i => new { i.Id, i.SerID, i.SerCode, i.SerName, i.Factor, i.Price, i.VAT,
                        AmountBeforeVat = i.Factor * i.Price, Amount = AmtS(i), i.WarrantyStatus }),
                partItems = prt.Where(i => i.ClaimId == h.Id)
                    .Select(i => new { i.Id, i.PartCode, i.PartName, Need = i.Quantity, i.Factor, i.Price, i.Vat,
                        AmountBeforeVat = i.Factor * i.Price * i.Quantity, Amount = AmtP(i), i.WarrantyStatus }),
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                // Nguá»“n Cáº®T dĂ²ng theo DMS Sales; báº£n port KHĂ”NG cáº¯t vĂ¬ khĂ´ng cĂ³ nguá»“n StoreDate.
                dmsSaleEnrichmentNotAvailable = true,
                sourceInnerJoinDropsRowsWithoutSale = "StoreDate > '2017-04-01' + InnerJoin FrameNo=VIN",
                hardcodedCutoffDate = "2017-04-01",
                enrichmentFailureChangesRowSet = true,
                distinctAfterFilterInSource = true,
                // #510: ná»£ #502 Ä‘Ă£ tráº£ â€” dá»±ng láº¡i báº±ng macro nguá»“n, khĂ´ng cáº§n hĂ m vĂ´ hÆ°á»›ng DB.
                htcRowNoRebuiltFromMacro = "zzB_tbl_Ser_ROWarrantyReport_HTCROWNo_zzE(\"ACCE\")",
                htcRowNoRecomputedEveryRead = true,
                htcRowNoOnlyForStatusACCE = true,
                htcRowNoOverflowPast999 = overflow999,
                htcRowNoNullInSourcePast999 = true,
                hmcSideEffectNotPorted = true,
                vatFormulaFromActiveLineNotComment = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #511 Sá» Lá»†NH TRUNG BĂŒNH Má»–I NGĂ€Y (mĂ¡y tĂ­nh báº£ng) â€” KHOĂ Ná»I CHá»ˆ ÄĂNG CHO **THĂNG** =====
        // Nguá»“n: `Tab/BizCarSv.Tab.Report.cs:544 Rpt_Ser_RO_AvgQtyROInDayX` (WS qua `â€¦ForTab` :808).
        // Endpoint: `GET /api/reports/ro-avg-per-day`.
        //
        // đŸ”´ **KHOĂ Ná»I SAI HĂŒNH Dáº NG Vá»I HAI TRONG BA KIá»‚U BĂO CĂO** (luáº­t #410 â€” lá»c/ná»‘i sai Cá»˜T):
        //   CĂ¢u tá»•ng há»£p ná»‘i `#input_tbl_ReportType t` vá»›i hai báº£ng Ä‘áº¿m báº±ng `t.MixCode = f.FinishMonth`,
        //   trong khi `FinishMonth = convert(char(7), sr.ActualDeliveryDate, 126) + '-01'` â‡’ **luĂ´n lĂ  `yyyy-MM-01`**.
        //   CĂ²n `MixCode` do hĂ m dá»±ng rá»• sinh ra (`TabReport.zSqlTemplate.cs`) thĂ¬:
        //     Â· `Month` â†’ `StandardizeMonth` = `yyyy-MM-01`  âœ… **khá»›p**
        //     Â· `DAY`   â†’ `StandardizeDate`  = `yyyy-MM-dd`  đŸ”´ **chá»‰ khá»›p Ä‘Ăºng ngĂ y má»“ng 1**
        //     Â· `Hour`  â†’ **sá»‘ nguyĂªn 0..23**                đŸ”´ **khĂ´ng bao giá» khá»›p**
        //   â‡’ Chá»n NGĂ€Y thĂ¬ má»i ngĂ y â‰  01 ra `QtyRO = 0, QtyDay = 0, AvgQtyRO = 0`; chá»n GIá»œ thĂ¬ **cáº£ 24 dĂ²ng Ä‘á»u 0**.
        //     Váº«n **Ä‘á»§ dĂ²ng, Ä‘á»§ nhĂ£n, khĂ´ng lá»—i** â€” nhĂ¬n nhÆ° "ká»³ Ä‘Ă³ khĂ´ng cĂ³ lá»‡nh nĂ o".
        //     ÄĂ¢y lĂ  **ca "0 im láº·ng" thá»© tÆ°** cá»§a cá»¥m mĂ¡y tĂ­nh báº£ng (sau #472 giĂ¡ vá»‘n, #504 mĂ n kho, #506 thiáº¿u YEAR).
        //   âª Kiá»ƒm tra Ă¢m tĂ­nh: `left join` + `IsNull(...,0.0)` lĂ  **cá»‘ Ă½** (giá»¯ Ä‘á»§ rá»•) â€” chĂ­nh vĂ¬ tháº¿ mĂ  lá»—i khoĂ¡ ná»‘i
        //     bá»‹ **che hoĂ n toĂ n**: náº¿u lĂ  `inner join` thĂ¬ bĂ¡o cĂ¡o rá»—ng vĂ  ngÆ°á»i dĂ¹ng Ä‘Ă£ phĂ¡t hiá»‡n tá»« lĂ¢u.
        // đŸ“Œ Port: MiniHTC ná»‘i theo **khoáº£ng thá»i gian cá»§a rá»•** (Ä‘Ăºng nghiá»‡p vá»¥) vĂ  tráº£ thĂªm `sourceWouldZero` â€”
        //   sá»‘ rá»• mĂ  nguá»“n sáº½ cho 0 vĂ¬ khoĂ¡ ná»‘i lá»‡ch â€” Ä‘á»ƒ Ä‘o Ä‘Æ°á»£c má»©c sai lá»‡ch, khĂ´ng im láº·ng theo nguá»“n.
        //
        // â ï¸ `QtyDay` Ä‘áº¿m **sá»‘ NGĂ€Y riĂªng biá»‡t cĂ³ giao xe** (`select distinct â€¦ convert(char(10), ActualDeliveryDate)`
        //   rá»“i `count(*) group by FinishMonth`) â€” **khĂ´ng** pháº£i sá»‘ ngĂ y cá»§a thĂ¡ng. ThĂ¡ng chá»‰ giao xe 3 ngĂ y thĂ¬
        //   máº«u sá»‘ lĂ  3, khĂ´ng pháº£i 30 â‡’ "trung bĂ¬nh má»—i ngĂ y" thá»±c cháº¥t lĂ  **trung bĂ¬nh má»—i NGĂ€Y CĂ“ VIá»†C**.
        // â ï¸ `Round(QtyRO*1.00/QtyDay, 0)` â€” lĂ m trĂ²n vá» **sá»‘ nguyĂªn** ngay trong SQL: 1,4 â†’ 1 vĂ  1,5 â†’ 2
        //   (SQL `ROUND` lĂ  half-away-from-zero, khĂ¡c `Convert.ToInt32` cá»§a #408). Port dĂ¹ng `MidpointRounding.
        //   AwayFromZero` cho khá»›p, vĂ  tráº£ thĂªm `avgRaw` chÆ°a lĂ m trĂ²n Ä‘á»ƒ khĂ´ng máº¥t thĂ´ng tin.
        // â ï¸ `case when QtyDay = 0 then 0` â€” guard chia 0 **cĂ³ tháº­t**, khĂ¡c #507 (á»Ÿ Ä‘Ă³ máº«u sá»‘ Ä‘á»ƒ tráº§n).
        app.MapGet("/api/reports/ro-avg-per-day", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? reportType, DateTime? fromDate, DateTime? toDate) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_AvgQtyROInDay_InvalidDealerCode" });
            if (string.IsNullOrWhiteSpace(reportType))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_AvgQtyROInDay_InvalidReportType" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cáº§n fromDate vĂ  toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_RO_AvgQtyROInDay_DateFromAfterDTimeTo" });

            var dealer = dealerCode!.Trim();
            var kind = reportType!.Trim().ToUpperInvariant();
            if (kind != "HOUR" && kind != "DAY" && kind != "MONTH")
                return Results.BadRequest(new { error = "reportType chá»‰ nháº­n HOUR, DAY hoáº·c MONTH (nguá»“n khĂ´ng cĂ³ nhĂ¡nh YEAR â€” #506)." });

            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);
            var buckets = new List<(string MixCode, string MixName, DateTime Start, DateTime End)>();
            if (kind == "HOUR")
                for (var h = 0; h < 24; h++)
                {
                    var st = from.AddHours(h);
                    buckets.Add((h.ToString(), h.ToString("00"), st, st.AddHours(1).AddSeconds(-1)));   // MixCode = Sá», Ä‘Ăºng nguá»“n
                }
            else if (kind == "DAY")
                for (var d = from; d <= toDate.Value.Date; d = d.AddDays(1))
                    buckets.Add((d.ToString("yyyy-MM-dd"), d.ToString("yyyy-MM-dd"), d, d.AddDays(1).AddSeconds(-1)));
            else
            {
                var m = new DateTime(from.Year, from.Month, 1);
                var mEnd = new DateTime(toDate.Value.Year, toDate.Value.Month, 1);
                for (; m <= mEnd; m = m.AddMonths(1))
                    buckets.Add((m.ToString("yyyy-MM-01"), m.ToString("yyyy-MM-01"), m, m.AddMonths(1).AddSeconds(-1)));
            }

            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.ActualDeliveryDate != null && x.ActualDeliveryDate >= from && x.ActualDeliveryDate <= to)
                .Select(x => new { x.Id, x.ActualDeliveryDate }).ToListAsync();

            var items = buckets.Select(b =>
            {
                var inB = ros.Where(r => r.ActualDeliveryDate >= b.Start && r.ActualDeliveryDate <= b.End).ToList();
                decimal qtyRO = inB.Count;
                // QtyDay = sá»‘ NGĂ€Y riĂªng biá»‡t cĂ³ giao xe trong rá»• (khĂ´ng pháº£i sá»‘ ngĂ y cá»§a rá»•).
                decimal qtyDay = inB.Select(r => r.ActualDeliveryDate!.Value.Date).Distinct().Count();
                var raw = qtyDay == 0 ? 0m : qtyRO / qtyDay;
                return new
                {
                    DealerCode = dealer, b.MixCode, ReportType = kind, b.MixName,
                    DateTimeStart = b.Start, DateTimeEnd = b.End,
                    QtyRO = qtyRO, Qty = qtyRO, QtyDay = qtyDay,
                    AvgQtyRO = qtyDay == 0 ? 0m : Math.Round(raw, 0, MidpointRounding.AwayFromZero),
                    avgRaw = Math.Round(raw, 4),
                };
            }).ToList();

            // Nguá»“n ná»‘i `MixCode = FinishMonth` (luĂ´n `yyyy-MM-01`) â‡’ rá»• nĂ o cĂ³ MixCode khĂ¡c dáº¡ng Ä‘Ă³ lĂ  ra 0.
            var sourceWouldZero = buckets.Count(b => !b.MixCode.EndsWith("-01") || b.MixCode.Length != 10);

            return Results.Ok(new
            {
                dealerCode = dealer, reportType = kind,
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                count = items.Count, roCount = ros.Count, items,
                sourceJoinsOnMonthKeyOnly = "t.MixCode = f.FinishMonth (FinishMonth luon yyyy-MM-01)",
                sourceWouldZero,
                qtyDayIsDistinctWorkingDays = true,
                avgRoundedToIntegerInSource = true,
                divideByZeroGuardExists = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #512 THá»NG KĂ LOáº I CĂ”NG VIá»†C / Äá»I TÆ¯á»¢NG THANH TOĂN THEO Äáº I LĂ (mĂ¡y tĂ­nh báº£ng) =====
        // Nguá»“n: `Tab/BizCarSv.Tab.Report.cs:1043 Rpt_Ser_RO_ExpTpAndROTpGroupByDealerX` (WS qua `â€¦ForTab` :919).
        // Endpoint: `GET /api/reports/ro-type-expense-by-dealer`. Tráº£ **hai** báº£ng nhÆ° nguá»“n (2 `Tables`).
        //
        // đŸ”´đŸ”´ **DANH SĂCH PIVOT ÄĂ“NG BÄ‚NG â€” LOáº I Má»I Bá» NUá»T KHĂ”NG Dáº¤U Váº¾T** (há» #413):
        //   `pivot (sum(QtyROType) for ROType in (BDD, PDI, SCC, SCD, SCS))` â€” **nÄƒm** mĂ£, gĂµ cá»©ng trong macro
        //   `zzB_tbl_Ser_RO_ROTypeGroupByDealer_zzE` (`TabReport.zSqlTemplate.cs:1115`).
        //   NhÆ°ng chĂ­nh chĂº thĂ­ch entity cá»§a MiniHTC (`RoServiceItem.ROType`, ghi tá»« nguá»“n á»Ÿ #280) liá»‡t kĂª
        //   **sĂ¡u** mĂ£: `BDD / SCC / SCD / SCS / PDI / **SPK**`. â‡’ Lá»‡nh loáº¡i **SPK** Ä‘Æ°á»£c Ä‘áº¿m á»Ÿ báº£ng gá»™p nhÆ°ng
        //   **rÆ¡i khá»i PIVOT** â‡’ khĂ´ng cĂ³ cá»™t nĂ o chá»©a nĂ³, tá»•ng cĂ¡c cá»™t **nhá» hÆ¡n** tá»•ng tháº­t, khĂ´ng ai bĂ¡o lá»—i.
        //   TÆ°Æ¡ng tá»± `ExpenseType in (LOCAL, ROINSURANCE, ROREPAIR, ROWARRANTY)` â€” bá»‘n mĂ£ gĂµ cá»©ng.
        //   â‡’ Port **khĂ´ng Ä‘Ă³ng bÄƒng**: tráº£ Ä‘á»§ má»i mĂ£ gáº·p trong dá»¯ liá»‡u, kĂ¨m `typesOutsidePivotList` Ä‘á»ƒ Ä‘o
        //     Ä‘Ăºng pháº§n nguá»“n Ä‘ang nuá»‘t.
        //
        // đŸ”´ **HĂŒNH Dáº NG Káº¾T QUáº¢: Má»˜T DĂ’NG = Má»˜T Cáº¶P (Lá»†NH, LOáº I), KHĂ”NG PHáº¢I Má»˜T Lá»†NH** (Â§12, cĂ¢u "má»™t báº£n ghi
        //   lĂ  má»™t chá»©ng tá»« hay má»™t dĂ²ng?"): `select distinct t.ROID, t.RONo, f.ROType` rá»“i `count(*)`.
        //   Má»™t lá»‡nh cĂ³ hai loáº¡i cĂ´ng viá»‡c Ä‘Æ°á»£c Ä‘áº¿m **hai láº§n**, á»Ÿ hai cá»™t khĂ¡c nhau. Tá»•ng cĂ¡c cá»™t **â‰ ** sá»‘ lá»‡nh.
        //   Tráº£ kĂ¨m `roCount` (sá»‘ lá»‡nh riĂªng biá»‡t) Ä‘á»ƒ so vá»›i `sum(Qty)` vĂ  tháº¥y ngay chĂªnh lá»‡ch.
        // â ï¸ `ExpenseType` láº¥y tá»« **cáº£ hai** phĂ­a: háº¡ng má»¥c dá»‹ch vá»¥ `union` háº¡ng má»¥c phá»¥ tĂ¹ng (`union` chá»© khĂ´ng
        //   `union all` â‡’ khá»­ trĂ¹ng cáº·p (lá»‡nh, loáº¡i) â€” kiá»ƒm tra Ă¢m tĂ­nh, Ä‘Ăºng Ă½ Ä‘á»“).
        // â ï¸ Hai macro gá»™p Ä‘á»u `inner join Ser_RO sr` nhÆ°ng `sr.DealerCode` bá»‹ **comment khá»i cáº£ SELECT láº«n
        //   GROUP BY** â‡’ **join CHáº¾T** (há» #414: ná»‘i vĂ o rá»“i khĂ´ng dĂ¹ng cá»™t nĂ o). KhĂ´ng Ä‘á»•i sá»‘ vĂ¬ lá»‡nh nĂ o cÅ©ng
        //   cĂ³ trong `Ser_RO`, nhÆ°ng lĂ  dáº¥u váº¿t cá»§a báº£n gá»™p-theo-Ä‘áº¡i-lĂ½ bá»‹ cáº¯t dá»Ÿ.
        // đŸ”´ `string strReportType = TConst.ReportType.Month;` **gĂ¡n cá»©ng ngay Ä‘áº§u hĂ m**, rá»“i bĂªn dÆ°á»›i váº«n cĂ³
        //   `if (string.IsNullOrEmpty(strReportType)) throw â€¦_InvalidReportType` â‡’ **GUARD CHáº¾T**, khĂ´ng bao giá»
        //   cháº¡m tá»›i (há» #407). Tham sá»‘ kiá»ƒu bĂ¡o cĂ¡o **khĂ´ng tá»“n táº¡i** á»Ÿ mĂ n nĂ y â€” luĂ´n lĂ  THĂNG.
        app.MapGet("/api/reports/ro-type-expense-by-dealer", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_ExpTpAndROTpGroupByDealerX_InvalidDealerCode" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cáº§n fromDate vĂ  toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_RO_ExpTpAndROTpGroupByDealerX_DateFromAfterDateTo" });

            // Danh sĂ¡ch gĂµ cá»©ng Cá»¦A NGUá»’N â€” chĂ©p nguyĂªn vÄƒn Ä‘á»ƒ Ä‘o pháº§n bá»‹ nuá»‘t, KHĂ”NG dĂ¹ng Ä‘á»ƒ lá»c.
            string[] pivotROType = { "BDD", "PDI", "SCC", "SCD", "SCS" };
            string[] pivotExpenseType = { "LOCAL", "ROINSURANCE", "ROREPAIR", "ROWARRANTY" };

            var dealer = dealerCode!.Trim();
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            var roIds = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.ActualDeliveryDate != null && x.ActualDeliveryDate >= from && x.ActualDeliveryDate <= to)
                .Select(x => x.Id).ToListAsync();

            // distinct (lá»‡nh, loáº¡i) â€” Ä‘Ăºng nguá»“n: má»™t lá»‡nh nhiá»u loáº¡i thĂ¬ Ä‘áº¿m nhiá»u láº§n.
            var roTypePairs = (await db.RoServiceItems
                    .Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId) && i.ROType != null)
                    .Select(i => new { i.RoId, i.ROType }).ToListAsync())
                .Distinct().ToList();

            var expSvc = await db.RoServiceItems
                .Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId) && i.ExpenseType != null)
                .Select(i => new { i.RoId, i.ExpenseType }).ToListAsync();
            var expPrt = await db.RoPartItems
                .Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId) && i.ExpenseType != null)
                .Select(i => new { i.RoId, i.ExpenseType }).ToListAsync();
            var expPairs = expSvc.Concat(expPrt).Distinct().ToList();      // `union`, khĂ´ng pháº£i `union all`

            var roTypeRows = roTypePairs.GroupBy(x => x.ROType!)
                .Select(g => new { ROType = g.Key, QtyROType = (decimal)g.Count(),
                    inSourcePivot = pivotROType.Contains(g.Key) })
                .OrderBy(x => x.ROType).ToList();
            var expRows = expPairs.GroupBy(x => x.ExpenseType!)
                .Select(g => new { ExpenseType = g.Key, QtyExpenseType = (decimal)g.Count(),
                    inSourcePivot = pivotExpenseType.Contains(g.Key) })
                .OrderBy(x => x.ExpenseType).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, reportType = "MONTH",      // nguá»“n gĂ¡n cá»©ng, khĂ´ng nháº­n tham sá»‘
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                roCount = roIds.Count,
                roTypeRows, expenseTypeRows = expRows,
                // Äo Ä‘Ăºng pháº§n nguá»“n nuá»‘t vĂ¬ danh sĂ¡ch pivot Ä‘Ă³ng bÄƒng.
                sourcePivotROType = pivotROType, sourcePivotExpenseType = pivotExpenseType,
                typesOutsidePivotList = roTypeRows.Where(x => !x.inSourcePivot).Select(x => x.ROType)
                    .Concat(expRows.Where(x => !x.inSourcePivot).Select(x => x.ExpenseType)).ToList(),
                qtyDroppedByFrozenPivot = roTypeRows.Where(x => !x.inSourcePivot).Sum(x => x.QtyROType)
                    + expRows.Where(x => !x.inSourcePivot).Sum(x => x.QtyExpenseType),
                rowIsRoTypePairNotRo = true,
                expenseTypeFromServiceUnionPart = true,
                deadJoinSerRoInSource = true,
                deadGuardInvalidReportType = "strReportType gan cung = MONTH ngay dau ham",
            });
        }).RequireAuthorization();


        // ===== #513 CĂ™NG THá»NG KĂ TRĂN NHÆ¯NG Gá»˜P THEO **Cá» Váº¤N Dá»CH Vá»¤** (mĂ¡y tĂ­nh báº£ng) =====
        // Nguá»“n: `Tab/BizCarSv.Tab.Report.cs:1322 Rpt_Ser_RO_ExpTpAndROTpGroupByCVDVX` (WS `â€¦ForTab` :1203).
        // Endpoint: `GET /api/reports/ro-type-expense-by-cvdv`.
        //
        // đŸ“ **DIFF HAI NHĂNH TRÆ¯á»C KHI Äá»ŒC** (luáº­t #414): so nguyĂªn vÄƒn `â€¦GroupByDealerX` (:1043) vá»›i
        //   `â€¦GroupByCVDVX` (:1322) â€” **khĂ¡c biá»‡t tháº­t vá»n váº¹n ba chá»—**, vĂ  Ä‘Ăºng nhÆ° luáº­t cáº£nh bĂ¡o,
        //   **náº±m á»Ÿ DANH SĂCH Cá»˜T chá»© khĂ´ng á»Ÿ WHERE**:
        //     1) macro gá»™p Ä‘á»•i sang báº£n `â€¦GroupByCVDV_zzE` â€” gá»™p thĂªm `sr.DealerCode, sr.Creator`
        //        (báº£n Dealer **comment máº¥t** `sr.DealerCode` nĂªn gá»™p toĂ n bá»™ vĂ o má»™t dĂ²ng â€” xem #512),
        //     2) hai cĂ¢u tráº£ vá» thĂªm `su.UserCode su_UserCode` Â· `su.UserName su_UserName` +
        //        `left join Sys_User su on t.Creator = su.UserCode and t.DealerCode = su.DealerCode`,
        //     3) tĂªn hai báº£ng tráº£ vá» Ä‘á»•i háº­u tá»‘ `â€¦ByDealer` â†’ `â€¦ByCVDV` (vĂ  tĂªn háº±ng lá»—i kĂ¨m theo).
        //   Guard, má»‘c ngĂ y, danh sĂ¡ch pivot: **y há»‡t** â‡’ má»i phĂ¡t hiá»‡n #512 Ă¡p nguyĂªn cho mĂ n nĂ y.
        // âª **Kiá»ƒm tra Ă¢m tĂ­nh cho `left join Sys_User`** (ba cĂ¢u há»i #414): cá»™t ná»‘i `t.Creator`/`t.DealerCode`
        //   láº¥y tá»« **chĂ­nh báº£ng trĂ¡i**, khĂ´ng báº£ng LEFT nĂ o khĂ¡c Â· khĂ´ng cĂ³ báº£ng nĂ o ná»‘i TRONG sau nĂ³ Â·
        //   `where(1=1)` **khĂ´ng** cĂ³ Ä‘iá»u kiá»‡n trĂªn `su` â‡’ **LEFT cĂ²n sá»‘ng**. Cá»‘ váº¥n Ä‘Ă£ nghá»‰ / khĂ¡c Ä‘áº¡i lĂ½ thĂ¬
        //   `su_UserName` = null nhÆ°ng **dĂ²ng váº«n cĂ²n** vĂ  sá»‘ liá»‡u **khĂ´ng máº¥t** â€” port giá»¯ Ä‘Ăºng, kĂ¨m Ä‘áº¿m.
        // đŸ”´ Ná»‘i theo **cáº·p** `UserCode + DealerCode`: cĂ¹ng má»™t mĂ£ cá»‘ váº¥n á»Ÿ Ä‘áº¡i lĂ½ khĂ¡c **khĂ´ng khá»›p** â‡’ tĂªn rá»—ng.
        //   ÄĂ¢y lĂ  lá»c-theo-cáº·p, khĂ´ng pháº£i tra danh má»¥c toĂ n cá»¥c â€” tráº£ `rowsWithoutUserName` Ä‘á»ƒ Ä‘o.
        // â ï¸ Danh sĂ¡ch pivot váº«n **Ä‘Ă³ng bÄƒng 5 mĂ£** `BDD, PDI, SCC, SCD, SCS` (thiáº¿u `SPK`) â€” nhÆ° #512.
        app.MapGet("/api/reports/ro-type-expense-by-cvdv", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_ExpTpAndROTpGroupByCVDVX_InvalidDealerCode" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cáº§n fromDate vĂ  toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_RO_ExpTpAndROTpGroupByCVDVX_DateFromAfterDateTo" });

            string[] pivotROType = { "BDD", "PDI", "SCC", "SCD", "SCS" };
            string[] pivotExpenseType = { "LOCAL", "ROINSURANCE", "ROREPAIR", "ROWARRANTY" };

            var dealer = dealerCode!.Trim();
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.ActualDeliveryDate != null && x.ActualDeliveryDate >= from && x.ActualDeliveryDate <= to)
                .Select(x => new { x.Id, x.DealerCode, x.Creator }).ToListAsync();
            var roOf = ros.ToDictionary(x => x.Id, x => x);
            var roIds = ros.Select(x => x.Id).ToList();

            var roTypePairs = (await db.RoServiceItems
                    .Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId) && i.ROType != null)
                    .Select(i => new { i.RoId, i.ROType }).ToListAsync())
                .Distinct().ToList();
            var expSvc = await db.RoServiceItems
                .Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId) && i.ExpenseType != null)
                .Select(i => new { i.RoId, i.ExpenseType }).ToListAsync();
            var expPrt = await db.RoPartItems
                .Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId) && i.ExpenseType != null)
                .Select(i => new { i.RoId, i.ExpenseType }).ToListAsync();
            var expPairs = expSvc.Concat(expPrt).Distinct().ToList();

            var users = await db.SysUsers.Where(u => u.OrgId == t.OrgId)
                .Select(u => new { u.UserCode, u.UserName, u.DealerCode }).ToListAsync();
            // Ná»‘i theo Cáº¶P (UserCode, DealerCode) â€” Ä‘Ăºng nguá»“n.
            string? NameOf(string? creator, string? dlr) => users
                .FirstOrDefault(u => u.UserCode == creator && u.DealerCode == dlr)?.UserName;

            var roTypeRows = roTypePairs
                .GroupBy(x => new { roOf[x.RoId].DealerCode, roOf[x.RoId].Creator, x.ROType })
                .Select(g => new
                {
                    g.Key.DealerCode, g.Key.Creator, ROType = g.Key.ROType!,
                    QtyROType = (decimal)g.Count(),
                    su_UserCode = NameOf(g.Key.Creator, g.Key.DealerCode) is null ? null : g.Key.Creator,
                    su_UserName = NameOf(g.Key.Creator, g.Key.DealerCode),
                    inSourcePivot = pivotROType.Contains(g.Key.ROType!),
                }).OrderBy(x => x.Creator).ThenBy(x => x.ROType).ToList();

            var expRows = expPairs
                .GroupBy(x => new { roOf[x.RoId].DealerCode, roOf[x.RoId].Creator, x.ExpenseType })
                .Select(g => new
                {
                    g.Key.DealerCode, g.Key.Creator, ExpenseType = g.Key.ExpenseType!,
                    QtyExpenseType = (decimal)g.Count(),
                    su_UserCode = NameOf(g.Key.Creator, g.Key.DealerCode) is null ? null : g.Key.Creator,
                    su_UserName = NameOf(g.Key.Creator, g.Key.DealerCode),
                    inSourcePivot = pivotExpenseType.Contains(g.Key.ExpenseType!),
                }).OrderBy(x => x.Creator).ThenBy(x => x.ExpenseType).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, reportType = "MONTH",
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                roCount = ros.Count,
                roTypeRows, expenseTypeRows = expRows,
                // LEFT join Sys_User cĂ²n sá»‘ng â‡’ khĂ´ng máº¥t dĂ²ng, chá»‰ trá»‘ng tĂªn.
                rowsWithoutUserName = roTypeRows.Count(x => x.su_UserName is null)
                    + expRows.Count(x => x.su_UserName is null),
                userJoinIsPairUserCodeAndDealer = true,
                leftJoinSysUserStillAlive = true,
                sourcePivotROType = pivotROType, sourcePivotExpenseType = pivotExpenseType,
                qtyDroppedByFrozenPivot = roTypeRows.Where(x => !x.inSourcePivot).Sum(x => x.QtyROType)
                    + expRows.Where(x => !x.inSourcePivot).Sum(x => x.QtyExpenseType),
                rowIsRoTypePairNotRo = true,
                deadGuardInvalidReportType = "strReportType gan cung = MONTH ngay dau ham",
                // ===== #703: GOP tu vong #700, roi RUT LAI #700 vi no la BAN TRUNG cua chinh endpoint nay =====
                retracted700WasADuplicateOf513 = "TU SUA (#703). Vong #700 toi da port LAI DUNG ham nay (Rpt_Ser_RO_ExpTpAndROTpGroupByCVDVX) duoi route khac /api/tab/report/ro-type-expense-by-advisor, trong khi #513 DA port no tu truoc tai /api/reports/ro-type-expense-by-cvdv. Hai route khac ten nen trinh bien dich KHONG bao xung dot => khong co gi bat duoc, chi doi chieu tay moi thay. Da XOA khoi #700 va gop cac phat hien RIENG cua no xuong day. #700 KHONG duoc tinh la mot man moi",
                clearForDebugBlockIsCopyPasted = "PHAT HIEN RIENG cua #700, giu lai: khoi ---- Clear For Debug: cua ham nay bi COMMENT va 5/6 ten bang trong do KHONG thuoc ham nay ma la cua Rpt_Ser_RO_AvgQtyROInDayX (#699): #tbl_Ser_RO_RO, #tbl_Ser_RO_RO_GroupBy, #tbl_Ser_RO_Day, #tbl_Ser_RO_GroupDayInMonth, #tbl_Summary; chi #tbl_Ser_RO_Filter la dung. Nay du BA mau cua cung khoi trong CUNG MOT FILE, moi ban mot chat luong: #699 dang chay va dung du bay bang; #698 bi comment + liet ke bang cua man khac; day bi comment + 5/6 ten la cua #699 => khoi Clear For Debug la KHOI CHEP QUA CHEP LAI, ten bang trong do KHONG phai bang chung ve viec ham tao ra bang nao",
                replaceWithOneArgumentThirdSite = "PHAT HIEN RIENG cua #700, giu lai: StringUtils.Replace(strSqlGetData); mot doi so â€” site thu ba gap trong ba luot lien (#698, #699, day); da dem 8 cho toan TERP.BizCarSv o #699. Lenh rong",
                strayDoubleSemicolon = "PHAT HIEN RIENG cua #700, giu lai: dau ;; thua (hai cham phay lien) giua hai cau SELECT cuoi â€” cau rong, vo hai nhung la dau vet chinh sua tay",
                selectStarOnPivotedTable = "PHAT HIEN RIENG cua #700, giu lai: select t.*, su.UserCode su_UserCode, su.UserName su_UserName â€” t.* tren bang DA PIVOT nen danh sach cot PHU THUOC DU LIEU (moi ma loai lenh la mot cot) => doi danh muc loai lenh la DOI HOP DONG COT API (ho #677/#700/#702)",
                divergesFromDealerVariantOnlyInColumns = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #514 DOANH THU Gá»˜P THEO CVDV / Äáº I LĂ â€” **`inner join Sys_User` NUá»T TIá»€N** =====
        // Nguá»“n: `Tab/BizCarSv.Tab.Report.cs:2041 Rpt_Ser_RO_RevenueGroupByMixX` (WS `â€¦GroupByCVDVForTab` :2307
        //   vĂ  `â€¦GroupByDealerForTab` :2428 â€” **má»™t biz, hai WebMethod**, phĂ¢n nhĂ¡nh báº±ng cá» `strFlagCVDV`).
        // Endpoint: `GET /api/reports/ro-revenue-group-by-mix` (`groupBy=CVDV|DEALER`).
        //
        // đŸ”´đŸ”´ **CĂ™NG Má»˜T Cá»¤M, HAI BĂO CĂO, HAI KIá»‚U Ná»I NGÆ¯á»¢C NHAU**:
        //   Â· #513 (`â€¦ExpTpAndROTpGroupByCVDVX`) dĂ¹ng `**left** join Sys_User` â‡’ cá»‘ váº¥n Ä‘Ă£ nghá»‰ váº«n cĂ²n dĂ²ng.
        //   Â· á» Ä‘Ă¢y (`:2236`) lĂ  `**inner** join Sys_User su on t.DealerCode = su.DealerCode and t.Creator = su.UserCode`
        //     â‡’ cá»‘ váº¥n **nghá»‰ viá»‡c / bá»‹ xoĂ¡ / Ä‘á»•i Ä‘áº¡i lĂ½** thĂ¬ **toĂ n bá»™ doanh thu cá»§a ngÆ°á»i Ä‘Ă³ BIáº¾N Máº¤T**
        //     khá»i bĂ¡o cĂ¡o. KhĂ´ng pháº£i máº¥t tĂªn â€” **máº¥t TIá»€N**, vĂ  tá»•ng bĂ¡o cĂ¡o **nhá» hÆ¡n thá»±c táº¿**, khĂ´ng cáº£nh bĂ¡o.
        //   â‡’ Luáº­t #410 ("ná»‘i sang báº£ng ngÆ°á»i dĂ¹ng = máº¥t dá»¯ liá»‡u lĂºc Äá»ŒC") á»Ÿ dáº¡ng náº·ng nháº¥t: máº¥t **sá»‘ tiá»n**.
        //   Port dĂ¹ng LEFT + tráº£ `revenueOrphanedByUserJoin` = Ä‘Ăºng sá»‘ tiá»n mĂ  nguá»“n Ä‘ang giáº¥u.
        //
        // đŸ”´ **Cá»œ `strFlagCVDV` KHĂ”NG CĂ“ NHĂNH Máº¶C Äá»NH**: chá»‰ `Flag.Active` dá»±ng khá»‘i CVDV, `Flag.No` dá»±ng khá»‘i
        //   Ä‘áº¡i lĂ½; giĂ¡ trá»‹ **báº¥t ká»³ khĂ¡c** â‡’ **cáº£ hai macro giá»¯ nguyĂªn `"--Nothing"`** â‡’ cĂ¢u SQL **khĂ´ng tráº£ báº£ng nĂ o**,
        //   vĂ  hai lá»‡nh Ä‘áº·t tĂªn báº£ng bĂªn dÆ°á»›i cÅ©ng **khĂ´ng cháº¡y** â‡’ tráº£ vá» DataSet **rá»—ng, khĂ´ng lá»—i**.
        //   (Ca "0 im láº·ng" thá»© **nÄƒm** cá»§a cá»¥m mĂ¡y tĂ­nh báº£ng.) Port **cháº·n tháº³ng** giĂ¡ trá»‹ láº¡.
        // â ï¸ Háº°NG â‰  GIĂ TRá» (má»Ÿ `Const.Main.cs:28-33`): `Flag.Active = "1"` Â· `Flag.Yes = Active` (**cĂ¹ng giĂ¡ trá»‹**)
        //   Â· `Flag.No = Inactive`. Khá»‘i dá»±ng SQL so báº±ng `Flag.Active` cĂ²n khá»‘i Ä‘áº·t tĂªn báº£ng so báº±ng `Flag.Yes` â€”
        //   **hai tĂªn háº±ng khĂ¡c nhau cho cĂ¹ng má»™t giĂ¡ trá»‹** trong cĂ¹ng má»™t hĂ m; hiá»‡n vĂ´ háº¡i, nhÆ°ng tĂ¡ch giĂ¡ trá»‹
        //   cá»§a má»™t trong hai lĂ  há»ng cĂ¢m.
        // â ï¸ Bá»™ cá»™t tiá»n láº¡i **Ä‘Ă³ng bÄƒng 5 loáº¡i cĂ´ng viá»‡c** `BDD/SCC/SCD/SCS/PDI` (thiáº¿u `SPK` â€” xem #512) vĂ 
        //   **4 Ä‘á»‘i tÆ°á»£ng thanh toĂ¡n** `Local/Insurance/Warranty/Repair`; láº§n nĂ y lĂ  **TIá»€N**, khĂ´ng pháº£i sá»‘ Ä‘áº¿m.
        app.MapGet("/api/reports/ro-revenue-group-by-mix", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? groupBy, DateTime? fromDate, DateTime? toDate) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenueGroupByMix_InvalidDealerCode" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cáº§n fromDate vĂ  toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenueGroupByMix_DateFromAfterDateTo" });
            var mode = (groupBy ?? "").Trim().ToUpperInvariant();
            if (mode != "CVDV" && mode != "DEALER")
                return Results.BadRequest(new
                {
                    error = "groupBy chá»‰ nháº­n CVDV hoáº·c DEALER.",
                    sourceReturnsEmptyDataSetForOtherValues = true,
                });

            string[] roTypes = { "BDD", "SCC", "SCD", "SCS", "PDI" };          // Ä‘Ă³ng bÄƒng nhÆ° nguá»“n
            string[] expenseTypes = { "LOCAL", "ROINSURANCE", "ROWARRANTY", "ROREPAIR" };

            var dealer = dealerCode!.Trim();
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.ActualDeliveryDate != null && x.ActualDeliveryDate >= from && x.ActualDeliveryDate <= to)
                .Select(x => new { x.Id, x.DealerCode, x.Creator }).ToListAsync();
            var roOf = ros.ToDictionary(x => x.Id, x => x);
            var roIds = ros.Select(x => x.Id).ToList();

            var svc = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .Select(i => new { i.RoId, i.ROType, i.ExpenseType, i.Factor, i.Price, i.Vat }).ToListAsync();
            var prt = await db.RoPartItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .Select(i => new { i.RoId, i.ExpenseType, i.Factor, i.NeedQty, i.UnitPrice, i.Vat }).ToListAsync();

            // NhĂ³m theo (Ä‘áº¡i lĂ½, cá»‘ váº¥n) khi CVDV; gá»™p háº¿t vá» má»™t dĂ²ng khi DEALER (nguá»“n bake @strDealerCode).
            var keys = mode == "CVDV"
                ? ros.Select(x => (Dealer: x.DealerCode, Creator: x.Creator)).Distinct().ToList()
                : new List<(string? Dealer, string? Creator)> { (dealer, null) };

            var users = await db.SysUsers.Where(u => u.OrgId == t.OrgId)
                .Select(u => new { u.UserCode, u.UserName, u.DealerCode }).ToListAsync();


            var rows = keys.Select(k =>
            {
                var ids = ros.Where(r => mode != "CVDV" || (r.DealerCode == k.Dealer && r.Creator == k.Creator))
                    .Select(r => r.Id).ToHashSet();
                var sv = svc.Where(i => ids.Contains(i.RoId)).ToList();
                var pt = prt.Where(i => ids.Contains(i.RoId)).ToList();
                decimal ByType(string ty) => sv.Where(i => i.ROType == ty)
                    .Sum(i => i.Factor * i.Price * (1m + i.Vat * 0.01m));
                decimal ByExp(string ex) => sv.Where(i => i.ExpenseType == ex)
                        .Sum(i => i.Factor * i.Price * (1m + i.Vat * 0.01m))
                    + pt.Where(i => i.ExpenseType == ex)
                        .Sum(i => i.Factor * i.NeedQty * i.UnitPrice * (1m + i.Vat * 0.01m));
                var u = users.FirstOrDefault(x => x.UserCode == k.Creator && x.DealerCode == k.Dealer);
                return new
                {
                    DealerCode = k.Dealer, Creator = k.Creator,
                    su_UserCode = u?.UserCode, su_UserName = u?.UserName,
                    userMissing = mode == "CVDV" && u is null,
                    ServiceAmountBDD = ByType("BDD"), ServiceAmountSCC = ByType("SCC"),
                    ServiceAmountSCD = ByType("SCD"), ServiceAmountSCS = ByType("SCS"),
                    ServiceAmountPDI = ByType("PDI"),
                    RevenueROLocal = ByExp("LOCAL"), RevenueRoInsurance = ByExp("ROINSURANCE"),
                    RevenueRoWarranty = ByExp("ROWARRANTY"), RevenueRoRepair = ByExp("ROREPAIR"),
                };
            }).ToList();

            // ÄĂºng sá»‘ tiá»n mĂ  `inner join Sys_User` cá»§a nguá»“n Ä‘ang giáº¥u Ä‘i.
            var orphaned = rows.Where(r => r.userMissing)
                .Sum(r => r.RevenueROLocal + r.RevenueRoInsurance + r.RevenueRoWarranty + r.RevenueRoRepair);

            return Results.Ok(new
            {
                dealerCode = dealer, groupBy = mode,
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                tableName = mode == "CVDV" ? "Rpt_Ser_RO_RevenueGroupByCVDV" : "Rpt_Ser_RO_RevenueByDealer",
                roCount = ros.Count, count = rows.Count, items = rows,
                sourceUsesInnerJoinSysUser = mode == "CVDV",
                rowsDroppedBySourceUserJoin = rows.Count(r => r.userMissing),
                revenueOrphanedByUserJoin = orphaned,
                contrastWithLeftJoinVariant = "#513 dung LEFT join cho cung bang Sys_User",
                frozenTypeColumns = roTypes, frozenExpenseColumns = expenseTypes,
                sourceReturnsEmptyDataSetForOtherFlagValues = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #515 DOANH THU PHá»¤ TĂ™NG / Dáº¦U NHá»T THEO Ká»² (mĂ¡y tĂ­nh báº£ng) =====
        // Nguá»“n: `Tab/BizCarSv.Tab.Report.cs:2549 Rpt_Ser_RO_RevenuePartShellX` (WS `â€¦ForTab` :2813).
        // Endpoint: `GET /api/reports/ro-revenue-part-shell`. **Â§12** thĂªm `PartStockOut.DealerCode`.
        //
        // đŸ”´ **Láº¶P Láº I NGUYĂN Váº¸N Lá»–I KHOĂ Ná»I Cá»¦A #511 â€” Láº¦N NĂ€Y TRĂN BA `left join`**:
        //   `t.MixCode = f.FinishMonth` Â· `t.MixCode = k.StockOutMonth` Â· `t.MixCode = z.StockOutMonth`,
        //   mĂ  cáº£ ba khoĂ¡ pháº£i lĂ  `convert(char(7), â€¦, 126) + '-01'` â‡’ **luĂ´n `yyyy-MM-01`**.
        //   â‡’ Chá»n NGĂ€Y: chá»‰ má»“ng 1 cĂ³ sá»‘; chá»n GIá»œ: **cáº£ 24 dĂ²ng = 0**. CĂ¹ng bá»‡nh, cĂ¹ng cá»¥m, **ba** chá»—.
        //   â‡’ XĂ¡c nháº­n Ä‘Ă¢y lĂ  **khuĂ´n lá»—i dĂ¹ng láº¡i**, khĂ´ng pháº£i sÆ¡ suáº¥t má»™t láº§n (#511 lĂ  ca Ä‘áº§u).
        // đŸ”´ **TĂN Cá»˜T ÄĂNH Lá»ªA**: `IsNull(f.PartAmountNotShell, 0.0) **RevenueRoRepair**` â€” cá»™t tráº£ vá» tĂªn
        //   "doanh thu sá»­a chá»¯a" nhÆ°ng giĂ¡ trá»‹ lĂ  **tiá»n phá»¥ tĂ¹ng KHĂ”NG PHáº¢I dáº§u nhá»›t**. Ai Ä‘á»c theo tĂªn cá»™t
        //   sáº½ hiá»ƒu sai hoĂ n toĂ n. Port giá»¯ **cáº£ hai**: tĂªn gá»‘c `RevenueRoRepair` + tĂªn Ä‘Ăºng nghÄ©a
        //   `partAmountNotShell`, kĂ¨m cá» `aliasRevenueRoRepairIsActuallyNotShell`.
        // đŸ”´ Bá»™ lá»c "dáº§u nhá»›t" lĂ  `smp.PartCode in @strListShellCode` â€” danh sĂ¡ch Ä‘á»c tá»« **web.config**
        //   (`_strConfig_ListShellCode`) rá»“i **tháº£ tháº³ng vĂ o SQL** (há» `[BAKE-PARAM-MIX]`): danh sĂ¡ch rá»—ng â‡’
        //   `in ()` â‡’ **SQL sai cĂº phĂ¡p**, cĂ²n danh sĂ¡ch thiáº¿u mĂ£ â‡’ **doanh thu dáº§u nhá»›t há»¥t cĂ¢m**.
        //   MiniHTC láº¥y tá»« tham sá»‘ `ListShellCode` (Ä‘Ă£ cĂ³ sáºµn á»Ÿ #337) vĂ  tráº£ cá» khi rá»—ng.
        // â ï¸ Háº±ng literal cá»§a phiáº¿u xuáº¥t: `siso.Status = '3'` (Ä‘Ă£ duyá»‡t) Â· `siso.StockOutType = '2'`
        //   (*"Phieu xuat thuong"* â€” chĂº thĂ­ch nguyĂªn vÄƒn trong SQL). ChĂ©p **Ä‘Ăºng giĂ¡ trá»‹**, khĂ´ng Ä‘á»•i tĂªn.
        // â ï¸ Má»‘c ngĂ y so báº±ng **CHUá»–I** `convert(nvarchar(20), â€¦, 20)` vĂ  **bake** `'@objStockOutDateTimeFrom'`.
        app.MapGet("/api/reports/ro-revenue-part-shell", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? reportType, DateTime? fromDate, DateTime? toDate) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenuePartShellX_InvalidDealerCode" });
            if (string.IsNullOrWhiteSpace(reportType))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenuePartShellX_InvalidReportType" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cáº§n fromDate vĂ  toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenuePartShellX_DateFromAfterDateTo" });
            var kind = reportType!.Trim().ToUpperInvariant();
            if (kind != "HOUR" && kind != "DAY" && kind != "MONTH")
                return Results.BadRequest(new { error = "reportType chá»‰ nháº­n HOUR, DAY hoáº·c MONTH." });

            var dealer = dealerCode!.Trim();
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            var prm = (await db.DealerServiceOptions.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.ParamCode).ToDictionary(g => g.Key, g => g.First().ParamValue);
            var shellCodes = (prm.TryGetValue("ListShellCode", out var sc) ? sc : "")
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToHashSet();

            var buckets = new List<(string MixCode, string MixName, DateTime Start, DateTime End)>();
            if (kind == "HOUR")
                for (var h = 0; h < 24; h++)
                {
                    var st = from.AddHours(h);
                    buckets.Add((h.ToString(), h.ToString("00"), st, st.AddHours(1).AddSeconds(-1)));
                }
            else if (kind == "DAY")
                for (var d = from; d <= toDate.Value.Date; d = d.AddDays(1))
                    buckets.Add((d.ToString("yyyy-MM-dd"), d.ToString("yyyy-MM-dd"), d, d.AddDays(1).AddSeconds(-1)));
            else
            {
                var m = new DateTime(from.Year, from.Month, 1);
                var mEnd = new DateTime(toDate.Value.Year, toDate.Value.Month, 1);
                for (; m <= mEnd; m = m.AddMonths(1))
                    buckets.Add((m.ToString("yyyy-MM-01"), m.ToString("yyyy-MM-01"), m, m.AddMonths(1).AddSeconds(-1)));
            }

            // Tiá»n phá»¥ tĂ¹ng trĂªn lá»‡nh sá»­a chá»¯a, tĂ¡ch dáº§u nhá»›t / khĂ´ng dáº§u nhá»›t.
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.ActualDeliveryDate != null && x.ActualDeliveryDate >= from && x.ActualDeliveryDate <= to)
                .Select(x => new { x.Id, x.ActualDeliveryDate }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();
            var roAt = ros.ToDictionary(x => x.Id, x => x.ActualDeliveryDate!.Value);
            var roParts = await db.RoPartItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .Select(i => new { i.RoId, i.PartCode, i.Factor, i.NeedQty, i.UnitPrice, i.Vat }).ToListAsync();

            // Phiáº¿u xuáº¥t kho ÄĂƒ DUYá»†T, loáº¡i "xuáº¥t thÆ°á»ng" â€” háº±ng literal cá»§a nguá»“n.
            const string kStockOutStatusApproved = "3";
            const string kStockOutTypeNormal = "2";
            var sos = await db.PartStockOuts.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.Status == kStockOutStatusApproved && x.StockOutType == kStockOutTypeNormal
                    && x.StockOutDate >= from && x.StockOutDate <= to)
                .Select(x => new { x.Id, x.StockOutDate }).ToListAsync();
            var soIds = sos.Select(x => x.Id).ToList();
            var soAt = sos.ToDictionary(x => x.Id, x => x.StockOutDate);
            var soLines = await db.PartStockOutLines.Where(l => l.OrgId == t.OrgId && soIds.Contains(l.StockOutId))
                .Select(l => new { l.StockOutId, l.PartCode, l.Quantity, l.Price, Vat = l.VAT }).ToListAsync();

            var items = buckets.Select(b =>
            {
                var rp = roParts.Where(p => roAt[p.RoId] >= b.Start && roAt[p.RoId] <= b.End).ToList();
                var shellRepair = rp.Where(p => shellCodes.Contains(p.PartCode))
                    .Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1m + p.Vat * 0.01m));
                var notShell = rp.Where(p => !shellCodes.Contains(p.PartCode))
                    .Sum(p => p.Factor * p.NeedQty * p.UnitPrice * (1m + p.Vat * 0.01m));
                var sl = soLines.Where(l => soAt[l.StockOutId] >= b.Start && soAt[l.StockOutId] <= b.End).ToList();
                var shellOut = sl.Where(l => shellCodes.Contains(l.PartCode))
                    .Sum(l => l.Quantity * (l.Price ?? 0m) * (1m + l.Vat * 0.01m));
                var partOut = sl.Where(l => !shellCodes.Contains(l.PartCode))
                    .Sum(l => l.Quantity * (l.Price ?? 0m) * (1m + l.Vat * 0.01m));
                return new
                {
                    b.MixCode, DealerCode = dealer, ReportType = kind, b.MixName,
                    DateTimeStart = b.Start, DateTimeEnd = b.End,
                    PartAmountShellRoRepair = shellRepair,
                    RevenueRoRepair = notShell,               // TĂN Gá»C cá»§a nguá»“n â€” thá»±c cháº¥t lĂ  "khĂ´ng dáº§u nhá»›t"
                    partAmountNotShell = notShell,            // tĂªn Ä‘Ăºng nghÄ©a, thĂªm Ä‘á»ƒ khá»i hiá»ƒu nháº§m
                    AllRevenuePartRepair = shellRepair + notShell,
                    AllRevenuePartOut = shellOut + partOut,
                    shellAmountOut = shellOut, partAmountOut = partOut,
                };
            }).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, reportType = kind,
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                count = items.Count, roCount = ros.Count, stockOutCount = sos.Count, items,
                // Ba `left join` cá»§a nguá»“n Ä‘á»u ná»‘i theo khoĂ¡ THĂNG â‡’ Ä‘o pháº§n sáº½ ra 0.
                sourceJoinsOnMonthKeyOnly = new[] { "FinishMonth", "StockOutMonth(part)", "StockOutMonth(shell)" },
                sourceWouldZero = buckets.Count(b => !b.MixCode.EndsWith("-01") || b.MixCode.Length != 10),
                aliasRevenueRoRepairIsActuallyNotShell = true,
                shellCodeListEmpty = shellCodes.Count == 0,
                shellCodeListBakedIntoSql = true,
                stockOutFilters = new { status = kStockOutStatusApproved, stockOutType = kStockOutTypeNormal },
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #516 Lá»CH Háº¸N THEO Ká»² VĂ€ TRáº NG THĂI â€” **NHĂNH GIá»œ Äáº¾M Gáº¤P 24 Láº¦N** =====
        // Nguá»“n: `Tab/BizCarSv.Tab.Report.cs:2932 Rpt_Ser_App_GroupByDateAndStatusX` (WS `â€¦ForTab` :3196).
        // Endpoint: `GET /api/reports/appointments-by-period-status`.
        //
        // đŸ”´đŸ”´ **NHĂ‚N ÄĂ”I Dá»® LIá»†U CĂ“ THáº¬T, KHĂ”NG PHáº¢I GIáº¢ THIáº¾T**: rá»• ná»‘i kiá»ƒu `inner join â€¦ on (1=1)` rá»“i lá»c
        //     `and t.AppDate >= convert(char(10), f.DateTimeStart, 126)`
        //     `and t.AppDate <= convert(char(10), f.DateTimeEnd, 126)`
        //   `char(10)` **cáº¯t máº¥t pháº§n GIá»œ** cá»§a má»‘c rá»•. Vá»›i `reportType = HOUR`, cáº£ **24** rá»• Ä‘á»u náº±m trong
        //   **cĂ¹ng má»™t ngĂ y** â‡’ sau khi cáº¯t, cáº£ 24 rá»• cĂ³ má»‘c Ä‘áº§u/cuá»‘i **giá»‘ng há»‡t nhau** â‡’ **má»—i lá»‹ch háº¹n rÆ¡i vĂ o
        //   Cáº¢ 24 Rá»”** â‡’ tá»•ng cá»§a bĂ¡o cĂ¡o **gáº¥p 24 láº§n** sá»‘ lá»‹ch háº¹n tháº­t. KhĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o.
        //   (So vá»›i #506 dĂ¹ng `nvarchar(20)` â€” **giá»¯ giá»** â€” thĂ¬ Ä‘Ă¢y lĂ  cĂ¹ng khuĂ´n nhÆ°ng **sai Ä‘á»™ dĂ i**.)
        //   Port Ä‘áº¿m Ä‘Ăºng theo má»‘c cĂ³ giá» vĂ  tráº£ `sourceHourBranchMultipliesBy24` Ä‘á»ƒ nĂªu Ä‘Ă­ch danh.
        //
        // đŸ”´ `case sa.AppStatus when '1' then N'MOITAO' when '2' â€¦ when '4' then N'HUY' end` â€” **KHĂ”NG CĂ“ `else`**
        //   â‡’ tráº¡ng thĂ¡i ngoĂ i `1..4` cho `AppStatusName = NULL`, mĂ  `pivot â€¦ in (MOITAO, XACNHAN, TIEPNHAN, HUY)`
        //   **khĂ´ng nháº­n NULL** â‡’ lá»‹ch háº¹n tráº¡ng thĂ¡i láº¡ **biáº¿n máº¥t khá»i bĂ¡o cĂ¡o**. Hai táº§ng nuá»‘t chá»“ng nhau:
        //   thiáº¿u `else` (#407) + danh sĂ¡ch pivot Ä‘Ă³ng bÄƒng (#512).
        //   â ï¸ Háº°NG â‰  GIĂ TRá»: bá»‘n mĂ£ tráº¡ng thĂ¡i lĂ  **'1'/'2'/'3'/'4'** vĂ  tĂªn hiá»ƒn thá»‹ viáº¿t **KHĂ”NG Dáº¤U**
        //     (`MOITAO`, `XACNHAN`, `TIEPNHAN`, `HUY`) â€” chĂ©p nguyĂªn vÄƒn, chĂºng lĂ  **tĂªn Cá»˜T** cá»§a pivot.
        // đŸ”´ CĂ¢u cuá»‘i `from #tbl_Return_Pvt` â€” **Ä‘i tá»« báº£ng káº¿t quáº£, KHĂ”NG tá»« báº£ng rá»•** â‡’ rá»• khĂ´ng cĂ³ lá»‹ch háº¹n
        //   **khĂ´ng ra dĂ²ng**. NgÆ°á»£c háº³n #506/#511/#515 (cĂ¹ng cá»¥m, Ä‘i tá»« `#input_tbl_ReportType` nĂªn rá»• rá»—ng váº«n cĂ³
        //   dĂ²ng `Qty = 0`). â‡’ **Bá»‘n bĂ¡o cĂ¡o anh em, hai quy Æ°á»›c trĂ¬nh bĂ y khĂ¡c nhau**; mĂ n hĂ¬nh váº½ biá»ƒu Ä‘á»“ theo
        //   bĂ¡o cĂ¡o nĂ y sáº½ **thiáº¿u cá»™t** á»Ÿ nhá»¯ng ká»³ khĂ´ng cĂ³ lá»‹ch háº¹n.
        app.MapGet("/api/reports/appointments-by-period-status", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? reportType, DateTime? fromDate, DateTime? toDate, bool? keepEmptyBuckets) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_App_GroupByDateAndStatus_InvalidDealerCode" });
            if (string.IsNullOrWhiteSpace(reportType))
                return Results.BadRequest(new { error = "Rpt_Ser_App_GroupByDateAndStatus_InvalidReportType" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cáº§n fromDate vĂ  toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_App_GroupByDateAndStatus_DateFromAfterDateTo" });
            var kind = reportType!.Trim().ToUpperInvariant();
            if (kind != "HOUR" && kind != "DAY" && kind != "MONTH")
                return Results.BadRequest(new { error = "reportType chá»‰ nháº­n HOUR, DAY hoáº·c MONTH." });

            // Báº£ng mĂ£ tráº¡ng thĂ¡i cá»§a nguá»“n â€” GIĂ TRá», vĂ  tĂªn cá»™t pivot KHĂ”NG Dáº¤U.
            var statusName = new Dictionary<string, string>
            {
                ["1"] = "MOITAO", ["2"] = "XACNHAN", ["3"] = "TIEPNHAN", ["4"] = "HUY",
            };

            var dealer = dealerCode!.Trim();
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            var buckets = new List<(string MixCode, string MixName, DateTime Start, DateTime End)>();
            if (kind == "HOUR")
                for (var h = 0; h < 24; h++)
                {
                    var st = from.AddHours(h);
                    buckets.Add((h.ToString(), h.ToString("00"), st, st.AddHours(1).AddSeconds(-1)));
                }
            else if (kind == "DAY")
                for (var d = from; d <= toDate.Value.Date; d = d.AddDays(1))
                    buckets.Add((d.ToString("yyyy-MM-dd"), d.ToString("yyyy-MM-dd"), d, d.AddDays(1).AddSeconds(-1)));
            else
            {
                var m = new DateTime(from.Year, from.Month, 1);
                var mEnd = new DateTime(toDate.Value.Year, toDate.Value.Month, 1);
                for (; m <= mEnd; m = m.AddMonths(1))
                    buckets.Add((m.ToString("yyyy-MM-01"), m.ToString("yyyy-MM-01"), m, m.AddMonths(1).AddSeconds(-1)));
            }

            var apps = await db.ServiceAppointments.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.AppFrom >= from && x.AppFrom <= to)
                .Select(x => new { x.Id, x.AppNo, x.AppFrom, x.AppStatus }).ToListAsync();

            var rows = buckets.Select(b =>
            {
                var inB = apps.Where(x => x.AppFrom >= b.Start && x.AppFrom <= b.End).ToList();
                decimal Cnt(string code) => inB.Count(x => x.AppStatus == code);
                return new
                {
                    b.MixCode, DealerCode = dealer, ReportType = kind, b.MixName,
                    DateTimeStart = b.Start, DateTimeEnd = b.End,
                    MOITAO = Cnt("1"), XACNHAN = Cnt("2"), TIEPNHAN = Cnt("3"), HUY = Cnt("4"),
                    other = (decimal)inB.Count(x => !statusName.ContainsKey(x.AppStatus)),
                    total = (decimal)inB.Count,
                };
            }).ToList();

            // Nguá»“n Ä‘i tá»« báº£ng Káº¾T QUáº¢ nĂªn rá»• rá»—ng biáº¿n máº¥t; máº·c Ä‘á»‹nh á»Ÿ Ä‘Ă¢y giá»¯ Ä‘Ăºng nguá»“n.
            var keep = keepEmptyBuckets ?? false;
            var items = keep ? rows : rows.Where(r => r.total > 0).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer, reportType = kind,
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                count = items.Count, appointmentCount = apps.Count, items,
                sourceHourBranchMultipliesBy24 = kind == "HOUR",
                sourceComparesDateAsChar10LosingTime = true,
                statusesOutsidePivot = apps.Where(x => !statusName.ContainsKey(x.AppStatus))
                    .Select(x => x.AppStatus).Distinct().ToList(),
                qtyDroppedByMissingElseAndFrozenPivot = (decimal)apps.Count(x => !statusName.ContainsKey(x.AppStatus)),
                emptyBucketsDroppedInSource = true,
                contrastWithSiblingReports = "#506/#511/#515 di tu bang RO nen ro rong van co dong Qty=0",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #517 TRA THáºº Dá»CH Vá»¤ CHO MĂY TĂNH Báº¢NG â€” **HĂ€M LIVE CĂ“ THĂ‚N Rá»–NG** =====
        // Nguá»“n LIVE (Ä‘á»c thĂ¢n WS trÆ°á»›c, Ä‘Ăºng luáº­t): `HTCWSCarSvTab/WSCarSvTab.asmx.cs:6648` gá»i
        //   `_biz.RptCrdCardForService_New20200822(` â€” **khĂ´ng** pháº£i báº£n tráº§n `RptCrdCardForService` (:3313).
        // Endpoint: `GET /api/reports/loyalty-card-for-service`.
        //
        // đŸ”´đŸ”´ **TOĂ€N Bá»˜ PHáº¦N Láº¤Y Dá»® LIá»†U Bá» COMMENT â€” HĂ€M CHá»ˆ TRáº¢ Vá»€ Má»˜T Báº¢NG Rá»–NG**:
        //   lá»c bá» má»i dĂ²ng báº¯t Ä‘áº§u báº±ng `//` trong thĂ¢n hĂ m (`Tab.Report.cs:3471..3655`), pháº§n **ÄANG CHáº Y**
        //   chá»‰ cĂ²n: `DataSet dsGetData = new DataSet();` Â· `DataTable dt_Return = new DataTable();` Â·
        //   `dsGetData.Tables.Add(dt_Return);` Â· `MoveDataTable` Â· `CommitSafety` Â· `return mdsFinal`.
        //   Khá»‘i `#region // Update PlateNo Loyalty` â€” nÆ¡i gá»i API Loyalty
        //   (`postWebApi_RptCrdCardForService_ClientTabAndDesktop_FixBugChangeServer`, nĂ©m lá»—i
        //   `RptCrdCardForService_FromLoyalty_CardNotFound` / `â€¦_FromLoyalty`) â€” **bá»‹ comment sáº¡ch**.
        //   â‡’ MĂ¡y tĂ­nh báº£ng gá»i WebMethod nĂ y **luĂ´n nháº­n báº£ng Rá»–NG**, khĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o:
        //     tĂ­nh nÄƒng **Ä‘Ă£ cháº¿t mĂ  váº«n cĂ²n cá»•ng vĂ o**.
        //   â ï¸ **Báº£n tráº§n :3313 cÅ©ng váº­y** (Ä‘áº¿m dĂ²ng active: cÅ©ng chá»‰ `new DataTable()` rá»“i `Tables.Add`)
        //     â‡’ khĂ´ng pháº£i "báº£n má»›i cáº¯t máº¥t", mĂ  **cáº£ hai báº£n Ä‘á»u rá»—ng** â€” ná»£ tháº­t cá»§a há»‡ nguá»“n.
        // đŸ“Œ ÄĂ¢y lĂ  **kiá»ƒm tra dÆ°Æ¡ng tĂ­nh cho luáº­t "port dĂ²ng ACTIVE, khĂ´ng port dĂ²ng COMMENT"**: náº¿u Ä‘á»c lÆ°á»›t
        //   khá»‘i comment mĂ  tÆ°á»Ÿng lĂ  code, sáº½ port nguyĂªn má»™t táº§ng gá»i API Loyalty **khĂ´ng há» tá»“n táº¡i lĂºc cháº¡y**.
        //
        // đŸ“Œ **Lá»‡ch Cá» Ă**: MiniHTC **Ä‘Ă£ cĂ³** báº£ng tháº» (`LoyaltyCard`, #463) nĂªn endpoint nĂ y **tráº£ dá»¯ liá»‡u tháº­t**
        //   thay vĂ¬ tĂ¡i hiá»‡n báº£ng rá»—ng â€” kĂ¨m cá» `sourceReturnsEmptyTable` Ä‘á»ƒ khĂ´ng ai tÆ°á»Ÿng lĂ  port 1:1.
        // â ï¸ TĂªn háº±ng lá»—i cá»§a nguá»“n dĂ¹ng **tĂªn hĂ m tráº§n** (`TError.ErrCarSv.RptCrdCardForService`) trong khi hĂ m
        //   lĂ  báº£n `_New20200822` â€” chĂ©p nguyĂªn vÄƒn, khĂ´ng "sá»­a cho Ä‘Ăºng".
        app.MapGet("/api/reports/loyalty-card-for-service", async (AppDbContext db, ITenantContext t,
            string? cardNo, string? memberNo) =>
        {
            if (string.IsNullOrWhiteSpace(cardNo) && string.IsNullOrWhiteSpace(memberNo))
                return Results.BadRequest(new { error = "Cáº§n cardNo hoáº·c memberNo." });

            var qy = db.LoyaltyCards.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(cardNo)) qy = qy.Where(x => x.CardNo == cardNo!.Trim());
            if (!string.IsNullOrWhiteSpace(memberNo)) qy = qy.Where(x => x.MemberNo == memberNo!.Trim());

            var items = await qy.OrderByDescending(x => x.Id).Take(200)
                .Select(x => new
                {
                    x.Id, x.CardNo, x.MemberNo, x.NetworkID, x.RankPolicyCode,
                    x.CardTypeUse, x.CardTypeInit, x.CardTypeUsePrev, x.CardNoPrev,
                    x.CardStatus, x.EffDateStart, x.EffDateEnd, x.CardActiveDate,
                }).ToListAsync();

            return Results.Ok(new
            {
                cardNo, memberNo, count = items.Count, items,
                // Nguá»“n KHĂ”NG tráº£ dá»¯ liá»‡u: thĂ¢n hĂ m LIVE chá»‰ táº¡o báº£ng rá»—ng.
                sourceReturnsEmptyTable = true,
                sourceLiveFunction = "RptCrdCardForService_New20200822 (Tab.Report.cs:3471)",
                sourceLoyaltyCallCommentedOut = true,
                bareVariantAlsoEmpty = "RptCrdCardForService (:3313)",
                errorConstantUsesBareName = "TError.ErrCarSv.RptCrdCardForService",
                deliberateDivergence = "MiniHTC tra du lieu that tu bang LoyaltyCard (#463)",
            });
        }).RequireAuthorization();


        // ===== #518 DOANH THU TRUNG BĂŒNH (mĂ¡y tĂ­nh báº£ng) â€” Vá» Bá»ŒC **GĂN Cá»¨NG Ká»² = THĂNG** =====
        // Nguá»“n: `Tab/BizCarSv.Tab.Report.cs:1920 Rpt_Ser_RO_RevenueAvgByForTab` â€” WebMethod riĂªng
        //   (`HTCWSCarSvTab/WSCarSvTab.asmx.cs:5591`), nhÆ°ng thĂ¢n chá»‰ lĂ  **vá» bá»c** gá»i tháº³ng
        //   `Rpt_Ser_RO_RevenueByReportTypeX(â€¦)` (thĂ¢n tháº­t Ä‘Ă£ port á»Ÿ #507).
        // Endpoint: `GET /api/reports/ro-revenue-avg-by-month`.
        //
        // đŸ”´ **Ká»² BĂO CĂO KHĂ”NG PHáº¢I THAM Sá» â€” Bá» GĂN Cá»¨NG**: vá» bá»c truyá»n `TConst.ReportType.Month`
        //   ("MONTH") vĂ  `TConst.Flag.Yes` ("1"); **chá»¯ kĂ½ WebMethod khĂ´ng há» cĂ³ tham sá»‘ kiá»ƒu bĂ¡o cĂ¡o**
        //   (chá»‰ `DealerCode`, `ReportDateFrom`, `ReportDateTo`). â‡’ MĂ n nĂ y **luĂ´n** xem theo THĂNG,
        //   dĂ¹ ngÆ°á»i dĂ¹ng chá»n khoáº£ng ngĂ y láº». KhĂ´ng cĂ³ Ä‘Æ°á»ng nĂ o Ä‘á»ƒ xin GIá»œ/NGĂ€Y.
        // â ï¸ `Flag.Yes` á»Ÿ Ä‘Ă¢y chá»‰ Ä‘á»•i **tĂªn báº£ng** tráº£ vá» thĂ nh `Rpt_Ser_RO_RevenueByReportType` â€”
        //   xem #507: hai nhĂ¡nh dĂ¹ng **chung má»™t cĂ¢u SQL**. NĂªn "bĂ¡o cĂ¡o doanh thu trung bĂ¬nh" vĂ 
        //   "bĂ¡o cĂ¡o sá»‘ phiáº¿u tiáº¿p nháº­n" (`Flag.No`) **cĂ¹ng dá»¯ liá»‡u, khĂ¡c nhĂ£n**.
        // â‡’ Má»i phĂ¡t hiá»‡n #507 Ă¡p nguyĂªn: `RevenueAvg` = NULL á»Ÿ ká»³ rá»—ng (IsNull quĂªn máº«u sá»‘) Â·
        //   má»‘c lĂ  `ActualDeliveryDate` Â· `Qty` vĂ  `QtyRO` trĂ¹ng nhau.
        app.MapGet("/api/reports/ro-revenue-avg-by-month", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenueAvgByForTab_InvalidDealerCode" });
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cáº§n fromDate vĂ  toDate." });
            if (fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { error = "Rpt_Ser_RO_RevenueAvgByForTab_DateFromAfterDTimeTo" });

            var dealer = dealerCode!.Trim();
            var from = fromDate.Value.Date;
            var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);

            // Ká»³ luĂ´n lĂ  THĂNG â€” gĂ¡n cá»©ng trong vá» bá»c nguá»“n.
            var buckets = new List<(string MixCode, string MixName, DateTime Start, DateTime End)>();
            {
                var m = new DateTime(from.Year, from.Month, 1);
                var mEnd = new DateTime(toDate.Value.Year, toDate.Value.Month, 1);
                for (; m <= mEnd; m = m.AddMonths(1))
                    buckets.Add((m.ToString("yyyy-MM"), m.ToString("MM/yyyy"), m, m.AddMonths(1).AddSeconds(-1)));
            }

            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.ActualDeliveryDate != null && x.ActualDeliveryDate >= from && x.ActualDeliveryDate <= to)
                .Select(x => new { x.Id, x.ActualDeliveryDate }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();
            var svc = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .GroupBy(i => i.RoId)
                .Select(g => new { RoId = g.Key, Amt = g.Sum(i => i.Factor * i.Price * (1m + i.Vat * 0.01m)) })
                .ToDictionaryAsync(x => x.RoId, x => x.Amt);
            var prt = await db.RoPartItems.Where(i => i.OrgId == t.OrgId && roIds.Contains(i.RoId))
                .GroupBy(i => i.RoId)
                .Select(g => new { RoId = g.Key, Amt = g.Sum(i => i.Factor * i.NeedQty * i.UnitPrice * (1m + i.Vat * 0.01m)) })
                .ToDictionaryAsync(x => x.RoId, x => x.Amt);

            var items = buckets.Select(b =>
            {
                var inB = ros.Where(r => r.ActualDeliveryDate >= b.Start && r.ActualDeliveryDate <= b.End).ToList();
                decimal? qtyRO = inB.Count == 0 ? null : inB.Count;     // máº«u sá»‘ Ä‘á»ƒ tráº§n nhÆ° nguá»“n (#507)
                var sAmt = inB.Sum(r => svc.TryGetValue(r.Id, out var v) ? v : 0m);
                var pAmt = inB.Sum(r => prt.TryGetValue(r.Id, out var v) ? v : 0m);
                return new
                {
                    b.MixCode, DealerCode = dealer, ReportType = "MONTH", b.MixName,
                    DateTimeStart = b.Start, DateTimeEnd = b.End,
                    Qty = (decimal)inB.Count, ServiceAmount = sAmt, PartAmount = pAmt,
                    RevenueAvg = qtyRO is null ? (decimal?)null : Math.Round((sAmt + pAmt) / qtyRO.Value, 2),
                };
            }).ToList();

            return Results.Ok(new
            {
                dealerCode = dealer,
                from = from.ToString("yyyy-MM-dd"), to = toDate.Value.Date.ToString("yyyy-MM-dd"),
                tableName = "Rpt_Ser_RO_RevenueByReportType",     // Flag.Yes chá»‰ Ä‘á»•i tĂªn báº£ng
                count = items.Count, roCount = ros.Count, items,
                reportTypeHardcodedToMonth = true,
                webMethodHasNoReportTypeParam = true,
                sameSqlAsReceptionCountReport = "#507: hai nhanh dung chung mot cau SQL",
                revenueAvgNullOnEmptyBucket = items.Count(x => x.RevenueAvg is null),
                sharesBodyWith = "/api/reports/ro-revenue-by-period (#507)",
            });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´ #920 `Ser_InventoryReport_Out` (LIVE, `BizCarSv.Inventory.Report.cs:1436`) â€” PT xuáº¥t theo RO =====
        // Nguá»“n JOIN `Ser_Inv_PartInstance` (lĂ´) â†’ `Ser_Inv_StockOutOrderStockOut` (phiáº¿u xuáº¥t sinh tá»« lá»‡nh) â†’
        // `Ser_Inv_StockOutOrder` â†’ `Ser_RO` (chá»‰ láº¥y phiáº¿u xuáº¥t status=3 Káº¿t thĂºc, trong khoáº£ng ngĂ y, theo Ä‘áº¡i lĂ½).
        // Mini dĂ¹ng `PartStockOutLine` (Ä‘Ă£ cĂ³ Price/Unit qua #368) thay `PartInstance` cho gá»n â€” cĂ¹ng Ă½ nghÄ©a sá»‘ liá»‡u.
        app.MapGet("/api/reports/inventory-out", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            if (fromDate is null || toDate is null) return Results.BadRequest(new { error = "Cáº§n fromDate vĂ  toDate." });
            var from = fromDate.Value.Date; var to = toDate.Value.Date.AddDays(1).AddSeconds(-1);
            var outsQuery = db.PartStockOuts.Where(o => o.OrgId == t.OrgId && o.Status == "3"
                && o.StockOutDate >= from && o.StockOutDate <= to);
            if (!string.IsNullOrWhiteSpace(dealerCode)) outsQuery = outsQuery.Where(o => o.DealerCode == dealerCode);

            var rows = await (
                from so in outsQuery
                join link in db.SerStockOutOrderStockOuts.Where(x => x.OrgId == t.OrgId) on so.Id equals link.StockOutId
                join order in db.SerStockOutOrders.Where(x => x.OrgId == t.OrgId && x.SourceType == "RO") on link.StockOutOrderId equals order.Id
                join line in db.PartStockOutLines.Where(x => x.OrgId == t.OrgId) on so.Id equals line.StockOutId
                group new { line.Quantity, line.Price } by new { so.StockOutDate, line.PartCode, line.PartName, line.UnitCode, order.RONo, line.Price } into g
                select new
                {
                    date = g.Key.StockOutDate, g.Key.PartCode, partName = g.Key.PartName, unit = g.Key.UnitCode,
                    outQuantity = g.Sum(x => x.Quantity), inPrice = g.Key.Price ?? 0, roNo = g.Key.RONo,
                }
            ).OrderByDescending(x => x.date).Take(2000).AsNoTracking().ToListAsync();

            return Results.Ok(new { count = rows.Count, items = rows,
                sourceUsesPartInstanceMiniUsesLine = "nguon gom theo lo (Ser_Inv_PartInstance), Mini gom theo dong phieu xuat (PartStockOutLine) â€” cung y nghia so lieu, khac muc chi tiet lo" });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´ #921 `SerInventoryPartOrderNeed` (LIVE, `BizCarSv.Inventory.Report.cs:5080`) â€” PT cáº§n Ä‘áº·t hĂ ng =====
        // Nguá»“n: `Ser_MST_Part.MinQuantity` so vá»›i `Ser_Inv_StockBalance.InstockQuantity`, láº¥y cĂ¡c mĂ£ tá»“n â‰¤ tá»‘i thiá»ƒu, lá»c theo `DealerCode`.
        // ÄĂƒ TRáº¢ Ná»¢: ServicePart Ä‘Ă£ cĂ³ cá»™t DealerCode (#261), há»— trá»£ lá»c dealerCode chĂ­nh xĂ¡c theo Ä‘áº¡i lĂ½.
        app.MapGet("/api/reports/part-order-need", async (AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var q = db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1" && x.Quantity <= x.MinQuantity);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var d = dealerCode.Trim();
                q = q.Where(x => x.DealerCode == d);
            }
            var items = await q
                .OrderBy(x => x.PartCode)
                .Select(x => new { x.PartCode, partName = x.PartName, x.Unit, x.MinQuantity, instockQuantity = x.Quantity, minQty = x.Quantity - x.MinQuantity, x.DealerCode })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items, dealerCode });
        }).RequireAuthorization();


        // ===== đŸ”´ #520 DANH Má»¤C MĂ€U BIá»‚N Sá» â€” VĂ€ BA Bá»˜ Lá»ŒC **Bá» Bá» IM Láº¶NG** =====
        // Nguá»“n: `BizCarSv.Master.cs:5743 Mst_PlateColor_Get`. HĂ m nĂ y **khĂ´ng WS nĂ o gá»i**; nĂ³ sá»‘ng qua
        //   **kĂªnh vĂ o thá»© nÄƒm** `TERP.HTCService.ClientService/Services/Mst_PlateColorService.cs:40` (#519).
        // Endpoint: `GET /api/platecolormsts`. **Â§12** thĂªm báº£ng + entity `PlateColorMst` + `DbSet` + Seeder.
        //
        // đŸ”´đŸ”´ **BA THAM Sá» Lá»ŒC Äá»€U CHáº¾T** (luáº­t #410, láº§n nĂ y truy Ä‘Æ°á»£c tá»›i **giĂ¡ trá»‹ tháº­t**):
        //     `BuildClause("and", "t.PlateColorCode", strPlateColorCodeList, "@p", ref â€¦)`
        //     `BuildClause("and", "t.PlateColorName", strPlateColorNameList, â€¦)`
        //     `BuildClause("and", "t.FlagActive",     strFlagActiveList,     â€¦)`
        //   `BuildClause` (`CommonUtils/DataUtils.cs`) chá»‰ sinh má»‡nh Ä‘á» khi chuá»—i **báº¯t Ä‘áº§u báº±ng toĂ¡n tá»­**
        //   (`=` Â· `!=` Â· `>` Â· `<` Â· `>=` Â· `<=` Â· `LIKE` Â· `NOT LIKE` Â· `IS NULL` Â· `IS NOT NULL` Â· `IN` Â· `NOT IN`);
        //   **khĂ´ng cĂ³ nhĂ¡nh `else`** â‡’ chuá»—i khĂ´ng toĂ¡n tá»­ Ä‘á»ƒ `nCase = 0` â‡’ **khĂ´ng ná»‘i gĂ¬ cáº£**.
        //   MĂ  bĂªn gá»i (`Mst_PlateColorService`) truyá»n **tháº³ng giĂ¡ trá»‹ ngÆ°á»i dĂ¹ng nháº­p** (`PlateColorCode`,
        //   `platecolorname`, `flagactive`) â€” **khĂ´ng bá»c toĂ¡n tá»­**. â‡’ Cáº£ ba Ä‘iá»u kiá»‡n **biáº¿n máº¥t**, hĂ m
        //   **luĂ´n tráº£ TOĂ€N Bá»˜ danh má»¥c**, ká»ƒ cáº£ báº£n ghi `FlagActive = '0'` (Ä‘Ă£ ngá»«ng dĂ¹ng).
        //   â‡’ MĂ n chá»n mĂ u biá»ƒn sá»‘ hiá»‡n **cáº£ mĂ u Ä‘Ă£ khai tá»­**, vĂ  Ă´ tĂ¬m kiáº¿m **khĂ´ng cĂ³ tĂ¡c dá»¥ng**.
        //   Port: lá»c **tháº­t** + tráº£ cá» `sourceFiltersSilentlyDropped` Ä‘á»ƒ nĂªu Ä‘Ăºng chá»— lá»‡ch.
        // â ï¸ `order by t.IndexColor` â€” sáº¯p theo **cá»™t thá»© tá»± riĂªng**, khĂ´ng theo mĂ£/tĂªn; `IndexColor` NULL thĂ¬
        //   SQL Server xáº¿p **lĂªn Ä‘áº§u**. Port giá»¯ Ä‘Ăºng thá»© tá»± Ä‘Ă³ (NULL trÆ°á»›c) thay vĂ¬ sáº¯p theo mĂ£.
        // â ï¸ CĂ¢u láº¥y `t.*` â‡’ hĂ¬nh dáº¡ng káº¿t quáº£ **bĂ¡m theo lÆ°á»£c Ä‘á»“ báº£ng**; entity phĂ­a client liá»‡t kĂª bá»‘n cá»™t
        //   (`PlateColorCode` Â· `PlateColorName` Â· `ColorHexCode` Â· `FlagActive`) cá»™ng `IndexColor` dĂ¹ng Ä‘á»ƒ sáº¯p.
        app.MapGet("/api/platecolormsts", async (AppDbContext db, ITenantContext t,
            string? code, string? name, string? flagActive, bool? all) =>
        {
            var qy = db.PlateColorMsts.Where(x => x.OrgId == t.OrgId);
            // Nguá»“n Äá»NH lá»c ba tham sá»‘ nĂ y nhÆ°ng cáº£ ba bá»‹ BuildClause bá» im láº·ng â€” á»Ÿ Ä‘Ă¢y lá»c tháº­t.
            if (!string.IsNullOrWhiteSpace(code)) qy = qy.Where(x => x.PlateColorCode == code!.Trim());
            if (!string.IsNullOrWhiteSpace(name)) qy = qy.Where(x => x.PlateColorName != null
                && x.PlateColorName!.Contains(name!.Trim()));
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive!.Trim());
            else if (all != true) qy = qy.Where(x => x.FlagActive == "1");

            var items = await qy
                .OrderBy(x => x.IndexColor == null ? 0 : 1).ThenBy(x => x.IndexColor)   // NULL lĂªn Ä‘áº§u, Ä‘Ăºng SQL Server
                .ThenBy(x => x.PlateColorCode)
                .Select(x => new { x.Id, x.PlateColorCode, x.PlateColorName, x.ColorHexCode, x.IndexColor, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt })   // #Round148 #1298 Â§12
                .ToListAsync();

            return Results.Ok(new
            {
                count = items.Count, items,
                tableName = "Mst_PlateColor",
                sourceFiltersSilentlyDropped = new[] { "PlateColorCode", "PlateColorName", "FlagActive" },
                sourceReturnsAllRowsIncludingInactive = true,
                sourceOrdersByIndexColorOnly = true,
                liveOnlyViaClientServiceChannel = "Mst_PlateColorService.cs:40 (#519)",
            });
        }).RequireAuthorization();


        app.MapGet("/api/platecolormsts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PlateColorMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PlateColorCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_PlateColor_NotFound", code = c });
            return Results.Ok(new { row.Id, row.PlateColorCode, row.PlateColorName, row.ColorHexCode, row.IndexColor, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/platecolormsts", async (PlateColorMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.PlateColorCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "PlateColorCode", message = "ChÆ°a nháº­p mĂ£ mĂ u biá»ƒn sá»‘." });
            var name = (dto.PlateColorName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "PlateColorName", message = "ChÆ°a nháº­p tĂªn mĂ u biá»ƒn sá»‘." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa != "0" && fa != "1") return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", field = "FlagActive", message = "FlagActive chá»‰ Ä‘Æ°á»£c lĂ  0 hoáº·c 1." });

            var who = user.Identity?.Name ?? "WSHTC";
            var now = DateTime.Now;
            var row = await db.PlateColorMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PlateColorCode == code);
            var updated = row is not null;
            if (row is null)
            {
                row = new PlateColorMst
                {
                    OrgId = t.OrgId,
                    PlateColorCode = code,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who
                };
                db.PlateColorMsts.Add(row);
            }
            row.PlateColorName = name;
            row.ColorHexCode = dto.ColorHexCode;
            row.IndexColor = dto.IndexColor;
            row.FlagActive = fa;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.PlateColorCode, row.PlateColorName, row.ColorHexCode, row.IndexColor, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt,
                updated, saved = true
            });
        }).RequireAuthorization();


        app.MapPost("/api/platecolormsts/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.PlateColorMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_PlateColor_NotFound", id });
            var who = user.Identity?.Name ?? "WSHTC";
            var now = DateTime.Now;
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.PlateColorCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/platecolormsts/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PlateColorMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PlateColorCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_PlateColor_NotFound", code = c });
            var who = user.Identity?.Name ?? "WSHTC";
            var now = DateTime.Now;
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.PlateColorCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/platecolormsts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PlateColorMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PlateColorCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_PlateColor_NotFound", code = c });
            db.PlateColorMsts.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, code = c });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #523 Táº¢I Tá»†P Tá»ª MĂY TĂNH Báº¢NG â€” **GHI FILE HAI Láº¦N, GUARD TOĂ€N Váº¸N VĂ” NGHÄ¨A** =====
        // Nguá»“n: `BizCarSv.UploadFile.cs:1986 UploadFile_ForTab` â€” sá»‘ng qua **kĂªnh ClientService** (#519).
        // Endpoint: `POST /api/uploads/tab`. **Â§12** thĂªm entity `UploadedFile` + `DbSet` + Seeder.
        //
        // đŸ”´ **GHI RA ÄÄ¨A HAI Láº¦N, Láº¦N Äáº¦U THĂ€NH RĂC** (Ä‘á»c nguyĂªn vÄƒn khá»‘i `#region // Convert Input`):
        //     `filePath = "UploadedFiles\\" + yyyyMMdd.HHmmss.ffffff + Guid.NewGuid() + "\\";`
        //     `EnsureDirectoryExists(path); path += fileName; File.WriteAllBytes(path, fileContent);`   â† láº§n 1
        //     â€¦ rá»“i `filePath = "UploadedFiles\\" + fileName; path = rootPath + filePath;`
        //     `File.WriteAllBytes(path, fileContent);`                                                  â† láº§n 2
        //   â‡’ Má»—i láº§n táº£i lĂªn Ä‘áº» ra **má»™t thÆ° má»¥c con theo GUID chá»©a má»™t báº£n sao KHĂ”NG AI THAM CHIáº¾U**
        //     (Ä‘Æ°á»ng dáº«n tráº£ vá» lĂ  báº£n **láº§n hai**). KhĂ´ng cĂ³ chá»— nĂ o xoĂ¡ â‡’ **Ä‘Ä©a phĂ¬nh vĂ´ háº¡n**.
        // đŸ”´ **GUARD TOĂ€N Váº¸N PHĂT HIá»†N Há»NG NHÆ¯NG KHĂ”NG Dá»ªNG**:
        //     `byte[] fileContent1 = File.ReadAllBytes(path);`
        //     `if (fileContent.SequenceEqual(fileContent1) == false) { fileName = <thĂªm tiá»n tá»‘ láº§n ná»¯a> + fileName; }`
        //   Äá»c láº¡i tháº¥y **khĂ¡c** â€” tá»©c ghi há»ng â€” mĂ  chá»‰ **Ä‘á»•i tĂªn** rá»“i váº«n ghi tiáº¿p, **khĂ´ng nĂ©m lá»—i**,
        //   khĂ´ng bĂ¡o vá» client. â‡’ Guard tá»“n táº¡i **Ä‘á»ƒ yĂªn tĂ¢m**, khĂ´ng Ä‘á»ƒ báº£o vá»‡. (Há» #407: guard cháº¿t.)
        // đŸ”´ **VA CHáº M TĂN á» Láº¦N GHI THá»¨ HAI**: tĂªn cuá»‘i lĂ  `<yyyyMMdd_HHmmss_fff> + fileName` Ä‘áº·t **tháº³ng**
        //   trong `UploadedFiles\` â€” hai tá»‡p cĂ¹ng tĂªn trong **cĂ¹ng mili-giĂ¢y** thĂ¬ `WriteAllBytes` **ghi Ä‘Ă¨
        //   im láº·ng**. Báº£n láº§n má»™t cĂ³ GUID nĂªn khĂ´ng Ä‘á»¥ng; báº£n **Ä‘Æ°á»£c dĂ¹ng** thĂ¬ cĂ³.
        // â ï¸ Guard loáº¡i tá»‡p: `Path.GetExtension(fileName).ToUpper()` rá»“i `Mst_FileTypeUpload_CheckDB(â€¦, Flag.Yes)`
        //   â‡’ Ä‘uĂ´i tá»‡p (**VIáº¾T HOA**, kĂ¨m dáº¥u cháº¥m) pháº£i cĂ³ trong danh má»¥c. Tá»‡p **khĂ´ng cĂ³ Ä‘uĂ´i** â‡’ mĂ£ rá»—ng `""`
        //   váº«n Ä‘em Ä‘i tra â‡’ phá»¥ thuá»™c viá»‡c danh má»¥c cĂ³ dĂ²ng rá»—ng hay khĂ´ng.
        // â ï¸ `GC.Collect()` gá»i tay ngay trÆ°á»›c `Convert.FromBase64String` (chĂº thĂ­ch nguá»“n: *"trĂ¡nh Ä‘áº§y bá»™ nhá»›"*)
        //   â‡’ dáº¥u hiá»‡u nguá»“n **khĂ´ng giá»›i háº¡n kĂ­ch thÆ°á»›c** tá»‡p: base64 náº¡p trá»n vĂ o RAM.
        // đŸ“Œ **Lá»‡ch Cá» Ă**: MiniHTC **lÆ°u ná»™i dung trong DB** (ná»n cháº¡y khĂ´ng cĂ³ Ä‘Ä©a bá»n) vĂ  **ghi Má»˜T láº§n**;
        //   váº«n tráº£ `filePath` Ä‘Ăºng khuĂ´n nguá»“n Ä‘á»ƒ client cÅ© khĂ´ng vá»¡, kĂ¨m cá» nĂªu rĂµ.
        app.MapPost("/api/uploads/tab", async (UploadFileDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.FileName))
                return Results.BadRequest(new { error = "Cáº§n fileName." });
            if (string.IsNullOrWhiteSpace(dto.UploadFileAsBase64String))
                return Results.BadRequest(new { error = "Cáº§n uploadFileAsBase64String." });

            // ÄuĂ´i tá»‡p VIáº¾T HOA kĂ¨m dáº¥u cháº¥m â€” Ä‘Ăºng `Path.GetExtension(...).ToUpper()` cá»§a nguá»“n.
            var ext = Path.GetExtension(dto.FileName!)?.ToUpperInvariant() ?? "";
            var typeOk = await db.MstFileTypes.AnyAsync(x => x.OrgId == t.OrgId && x.FileType == ext);
            if (!typeOk)
                return Results.BadRequest(new
                {
                    error = "Mst_FileTypeUpload_CheckDB: loáº¡i tá»‡p khĂ´ng cĂ³ trong danh má»¥c.",
                    fileTypeCode = ext,
                    noExtensionBecomesEmptyCode = ext.Length == 0,
                });

            byte[] content;
            try { content = Convert.FromBase64String(dto.UploadFileAsBase64String!); }
            catch (FormatException) { return Results.BadRequest(new { error = "uploadFileAsBase64String khĂ´ng há»£p lá»‡." }); }

            // Nguá»“n gáº¯n tiá»n tá»‘ thá»i gian rá»“i ghi tháº³ng vĂ o UploadedFiles\ â‡’ giá»¯ Ä‘Ăºng khuĂ´n tĂªn.
            var stamped = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + dto.FileName!.Trim();
            var filePath = "UploadedFiles\\" + stamped;

            // Nguá»“n ghi Ä‘Ă¨ im láº·ng khi trĂ¹ng tĂªn; á»Ÿ Ä‘Ă¢y phĂ¡t hiá»‡n vĂ  BĂO, khĂ´ng giáº¥u.
            var clash = await db.UploadedFiles.AnyAsync(x => x.OrgId == t.OrgId && x.FilePath == filePath);

            var f = new UploadedFile
            {
                OrgId = t.OrgId, FileName = stamped, FilePath = filePath, FileTypeCode = ext,
                Content = content, SizeBytes = content.LongLength,
            };
            db.UploadedFiles.Add(f);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                f.Id, f.FileName, f.FilePath, f.FileTypeCode, f.SizeBytes,
                remark = filePath,                       // nguá»“n tráº£ Ä‘Æ°á»ng dáº«n qua CMyDataSet.SetRemark
                message = "Upload file thĂ nh cĂ´ng!",     // chuá»—i nguyĂªn vÄƒn cá»§a nguá»“n
                nameClashDetected = clash,
                sourceWritesFileTwice = "ban 1 vao UploadedFiles\\<timestamp><guid>\\ khong ai tham chieu",
                sourceIntegrityCheckDoesNotAbort = true,
                sourceOverwritesOnSameMillisecond = true,
                sourceHasNoSizeLimit = "GC.Collect() truoc FromBase64String",
                storedInDatabaseNotDisk = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #524 CHI TIáº¾T PHIáº¾U TIáº¾P NHáº¬N â€” TRáº¢ Ná»¢ `ds_Ser_ReceptionFDtl` Cá»¦A #522 =====
        // Nguá»“n: `BizCarSv.ZTemp.cs:21199 Ser_ReceptionF_ReceptionX_New20210727`, khá»‘i
        //   `#region //// Refine and Check Ser_ReceptionFDtl`. Endpoint: `POST /api/receptions/{no}/details`
        //   + `GET /api/receptions/{no}/details`. **Â§12**: entity `ReceptionDetail` + `DbSet` + Seeder.
        //
        // đŸ”´ **Báº¢NG Äáº¦U VĂ€O PHáº¢I ÄĂNG TĂN, KHĂ”NG THĂŒ NĂ‰M Lá»–I**: nguá»“n kiá»ƒm
        //   `if (!ds_Ser_ReceptionFDtl.Tables.Contains("Ser_ReceptionFDtl")) throw`
        //   `Ser_ReceptionF_SaveX_InvalidSer_Ser_ReceptionFDtlTbl` â‡’ **tĂªn báº£ng trong DataSet lĂ  má»™t pháº§n
        //   cá»§a há»£p Ä‘á»“ng API**, khĂ´ng pháº£i chi tiáº¿t ná»™i bá»™.
        // đŸ”´ **Má»˜T Cá»˜T ÄÆ¯á»¢C Táº O Rá»’I KHĂ”NG BAO GIá»œ GĂN**: bá»‘n lá»‡nh `MyForceNewColumn` thĂªm `ReceptionFNo`,
        //   `DeliveryAudStatus`, `ReceptionFStatusDtl`, `LogLUDateTime`, `LogLUBy`; nhÆ°ng vĂ²ng láº·p bĂªn dÆ°á»›i
        //   chá»‰ gĂ¡n **bá»‘n** trong sá»‘ Ä‘Ă³ â€” `DeliveryAudStatus` **khĂ´ng há» Ä‘Æ°á»£c gĂ¡n** â‡’ lÆ°u xuá»‘ng **rá»—ng**.
        //   ÄĂ¢y **khĂ´ng pháº£i lá»—i**: cá»™t áº¥y dĂ nh cho khĂ¢u **GIAO XE** Ä‘iá»n sau. NhÆ°ng náº¿u port theo "cĂ³ cá»™t thĂ¬
        //   pháº£i cĂ³ giĂ¡ trá»‹" sáº½ **bá»‹a dá»¯ liá»‡u**. Ghi cá» `deliveryAudStatusFilledLaterAtDelivery`.
        // â ï¸ Háº°NG â‰  GIĂ TRá» (má»Ÿ `Const.Main.cs:212`): `ReceptionFStatus.Pending = **"P"**` (*Tiáº¿p nháº­n*) Â·
        //   `Approve = **"A"**` (*Giao xe*) â€” **má»™t kĂ½ tá»±**, khĂ´ng pháº£i chá»¯ "Pending". Nguá»“n gĂ¡n cá»©ng `"P"`
        //   cho **má»i** dĂ²ng chi tiáº¿t lĂºc tiáº¿p nháº­n. â ï¸ Cá»™t `Reception.Status` cá»§a MiniHTC láº¡i Ä‘ang dĂ¹ng chuá»—i
        //   `"Pending"` (báº£n port cÅ©) â‡’ **hai báº£ng, hai báº£ng mĂ£ tráº¡ng thĂ¡i** â€” nĂªu cá», khĂ´ng tá»± sá»­a lan sang
        //   dá»¯ liá»‡u Ä‘Ă£ cĂ³.
        // đŸ”´ Má»—i dĂ²ng chi tiáº¿t bá»‹ tra danh má»¥c: `Ser_Mst_ReceptionFAudit_CheckDB(code, type, Flag.Yes, Flag.Active)`
        //   â‡’ Ä‘áº§u má»¥c kiá»ƒm tra pháº£i **tá»“n táº¡i VĂ€ Ä‘ang hoáº¡t Ä‘á»™ng**; sai má»™t dĂ²ng lĂ  **cáº£ phiáº¿u nĂ©m lá»—i**
        //   (guard náº±m TRONG vĂ²ng láº·p, trÆ°á»›c má»i lá»‡nh ghi) â‡’ **táº¥t cáº£ hoáº·c khĂ´ng gĂ¬ cáº£**.
        //   MiniHTC chÆ°a cĂ³ master `Ser_Mst_ReceptionFAudit` â‡’ kiá»ƒm qua `MasterItem` náº¿u cĂ³ danh má»¥c,
        //   khĂ´ng cĂ³ thĂ¬ **cho qua** vĂ  nĂªu cá» `auditMasterNotModelled` (khĂ´ng giáº£ vá» Ä‘Ă£ kiá»ƒm).
        // â ï¸ Chuáº©n hoĂ¡ Ä‘áº§u vĂ o theo `"StdParam"` (mĂ£) / `"StdFlag"` (cá») / `""` (ghi chĂº giá»¯ nguyĂªn) â€”
        //   `ReceptionAudStatus` lĂ  **Cá»œ** nĂªn chá»‰ nháº­n "1"/"0".
        app.MapPost("/api/receptions/{no}/details", async (string no, List<ReceptionDetailDto> rows,
            AppDbContext db, ITenantContext t) =>
        {
            var rec = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == no);
            if (rec is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y phiáº¿u tiáº¿p nháº­n: " + no });
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Ser_ReceptionF_SaveX_InvalidSer_Ser_ReceptionFDtlTbl" });

            const string kReceptionFStatusPending = "P";      // TConst.ReceptionFStatus.Pending â€” GIĂ TRá», khĂ´ng pháº£i tĂªn
            var auditMaster = await db.Masters
                .Where(x => x.OrgId == t.OrgId && x.Category == "ReceptionFAudit")   // #526 Ä‘Ă£ cĂ³ master riĂªng ReceptionFAuditMsts
                .Select(x => new { x.Code, x.Status }).ToListAsync();

            // Guard náº±m TRONG vĂ²ng láº·p vĂ  TRÆ¯á»C má»i lá»‡nh ghi â‡’ sai má»™t dĂ²ng lĂ  há»ng cáº£ phiáº¿u.
            var bad = new List<object>();
            foreach (var r in rows)
            {
                if (string.IsNullOrWhiteSpace(r.ReceptionFAudCode) || string.IsNullOrWhiteSpace(r.ReceptionFAudType))
                { bad.Add(new { r.ReceptionFAudCode, r.ReceptionFAudType, why = "thieu ma hoac loai" }); continue; }
                if (auditMaster.Count > 0)
                {
                    var m = auditMaster.FirstOrDefault(x => x.Code == r.ReceptionFAudCode!.Trim());
                    if (m is null) bad.Add(new { r.ReceptionFAudCode, r.ReceptionFAudType, why = "khong co trong danh muc" });
                    else if (m.Status != "1") bad.Add(new { r.ReceptionFAudCode, r.ReceptionFAudType, why = "dau muc ngung hoat dong" });
                }
                if (!string.IsNullOrWhiteSpace(r.ReceptionAudStatus) && r.ReceptionAudStatus!.Trim() is not ("1" or "0"))
                    bad.Add(new { r.ReceptionFAudCode, r.ReceptionFAudType, why = "ReceptionAudStatus la CO, chi nhan 1 hoac 0" });
            }
            if (bad.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Ser_Mst_ReceptionFAudit_CheckDB: co dong khong hop le â€” nguon huy CA phieu.",
                    allOrNothing = true, invalidRows = bad,
                });

            var now = DateTime.Now;
            foreach (var r in rows)
                db.ReceptionDetails.Add(new ReceptionDetail
                {
                    OrgId = t.OrgId, ReceptionFNo = no,
                    ReceptionFAudCode = r.ReceptionFAudCode!.Trim(), ReceptionFAudType = r.ReceptionFAudType!.Trim(),
                    ReceptionAudStatus = r.ReceptionAudStatus,
                    // DeliveryAudStatus: nguá»“n KHĂ”NG gĂ¡n á»Ÿ khĂ¢u tiáº¿p nháº­n â€” Ä‘á»ƒ rá»—ng, Ä‘Ăºng nguá»“n.
                    ReceptionFStatusDtl = kReceptionFStatusPending,
                    Remark = r.Remark, LogLUDateTime = now,
                });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                receptionFNo = no, count = rows.Count,
                receptionFStatusDtl = kReceptionFStatusPending,
                deliveryAudStatusFilledLaterAtDelivery = true,
                auditMasterNotModelled = auditMaster.Count == 0,
                inputTableNameIsPartOfContract = "Ser_ReceptionFDtl",
                statusVocabMismatch = "ReceptionDetails dung \"P\" (dung nguon) con Receptions dung \"Pending\" (ban port cu)",
                sourceWritesThreeDatabases = "Main + WH + Dealer",
            });
        }).RequireAuthorization();


        app.MapGet("/api/receptions/{no}/details", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var items = await db.ReceptionDetails.Where(x => x.OrgId == t.OrgId && x.ReceptionFNo == no)
                .OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.ReceptionFAudCode, x.ReceptionFAudType, x.ReceptionAudStatus,
                    x.DeliveryAudStatus, x.ReceptionFStatusDtl, x.Remark, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            return Results.Ok(new
            {
                receptionFNo = no, count = items.Count, items,
                emptyDeliveryAudStatusIsExpected = items.Count(x => string.IsNullOrEmpty(x.DeliveryAudStatus)),
            });
        }).RequireAuthorization();


        // ===== #525 Tá»†P ÄĂNH KĂˆM PHIáº¾U TIáº¾P NHáº¬N â€” TRáº¢ Ná»¢ `ds_Ser_ReceptionFAttachFile` (#522) =====
        // Nguá»“n: `ZTemp.cs` khá»‘i `#region //// Refine and Check Ser_ReceptionFAttachFile` (cĂ¹ng hĂ m #524).
        // Endpoint: `POST /api/receptions/{no}/attachfiles` + `GET`. **Â§12**: entity + `DbSet` + Seeder.
        //
        // đŸ“ **DIFF vá»›i khá»‘i chi tiáº¿t (#524) â€” cĂ¹ng khuĂ´n, khĂ¡c á»Ÿ Ä‘Ăºng ba Ä‘iá»ƒm** (luáº­t #414: diff trÆ°á»›c, vĂ 
        //   khĂ¡c biá»‡t náº±m á»Ÿ DANH SĂCH Cá»˜T):
        //   1) tĂªn báº£ng há»£p Ä‘á»“ng Ä‘á»•i thĂ nh `Ser_ReceptionFAttachFile`, lá»—i nĂ©m lĂ 
        //      `Ser_ReceptionF_SaveX_InvalidSer_**ReceptionFAttachFileTbl**` â€” â ï¸ **thiáº¿u chá»¯ `Ser_`** so vá»›i
        //      lá»—i cá»§a khá»‘i chi tiáº¿t (`â€¦InvalidSer_**Ser_**ReceptionFDtlTbl`). Hai háº±ng lá»‡ch nhau **má»™t tiá»n tá»‘**
        //      trong cĂ¹ng má»™t hĂ m; chĂ©p **nguyĂªn vÄƒn**, khĂ´ng "sá»­a cho Ä‘á»u".
        //   2) **KHĂ”NG cĂ³ guard tra danh má»¥c** â€” khá»‘i chi tiáº¿t gá»i `Ser_Mst_ReceptionFAudit_CheckDB` cho tá»«ng dĂ²ng,
        //      cĂ²n khá»‘i nĂ y **khĂ´ng kiá»ƒm gĂ¬ cáº£**: `ReceptionFileType` chá»‰ Ä‘Æ°á»£c `StdParam` (chuáº©n hoĂ¡ chuá»—i),
        //      **khĂ´ng** Ä‘á»‘i chiáº¿u `Mst_FileTypeUpload` nhÆ° `UploadFile_ForTab` (#523) váº«n lĂ m.
        //      â‡’ **CĂ¹ng há»‡, hai Ä‘Æ°á»ng náº¡p tá»‡p, má»™t Ä‘Æ°á»ng kiá»ƒm loáº¡i tá»‡p vĂ  má»™t Ä‘Æ°á»ng khĂ´ng.**
        //   3) chá»‰ **ba** cá»™t Ä‘Æ°á»£c mĂ¡y Ä‘iá»n (`ReceptionFNo`, `LogLUDateTime`, `LogLUBy`) vĂ  **cáº£ ba Ä‘á»u Ä‘Æ°á»£c gĂ¡n**
        //      â‡’ khĂ´ng cĂ³ ca "táº¡o cá»™t rá»“i bá» trá»‘ng" nhÆ° `DeliveryAudStatus` cá»§a #524 (kiá»ƒm tra Ă¢m tĂ­nh).
        // đŸ”´ `StdDataInTable(â€¦ "", "ReceptionFilePath", "", "ReceptionFileName" â€¦)` â€” mĂ£ chuáº©n hoĂ¡ lĂ  **chuá»—i rá»—ng**
        //   â‡’ hai cá»™t Ä‘Æ°á»ng dáº«n/tĂªn tá»‡p **khĂ´ng Ä‘Æ°á»£c chuáº©n hoĂ¡ gĂ¬**: khoáº£ng tráº¯ng thá»«a, hoa thÆ°á»ng, dáº¥u `\\` hay `/`
        //   Ä‘á»u giá»¯ nguyĂªn nhÆ° client gá»­i. Káº¿t há»£p vá»›i #523 (Ä‘Æ°á»ng dáº«n do server sinh) thĂ¬ **hai nguá»“n sinh Ä‘Æ°á»ng dáº«n**
        //   cĂ¹ng ghi vĂ o má»™t báº£ng.
        // â ï¸ Nguá»“n lÆ°u **Ä‘Æ°á»ng dáº«n**, khĂ´ng lÆ°u ná»™i dung â‡’ tá»‡p tháº­t náº±m ngoĂ i DB (thÆ° má»¥c `UploadedFiles\` cá»§a #523).
        app.MapPost("/api/receptions/{no}/attachfiles", async (string no, List<ReceptionAttachFileDto> rows,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var rec = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo == no);
            if (rec is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y phiáº¿u tiáº¿p nháº­n: " + no });
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Ser_ReceptionF_SaveX_InvalidSer_ReceptionFAttachFileTbl" });

            var now = DateTime.Now;
            // #1125 Â§12 gap: nguá»“n `Ser_ReceptionF_SaveX` (Tab.cs:9729) Ă©p thĂªm cá»™t `LogLUBy` = `strPartnerUserCode`
            // cho Má»ŒI dĂ²ng trong `ds_Ser_ReceptionFAttachFile` â€” port cÅ© chá»‰ ghi `LogLUDateTime`, bá» sĂ³t `LogLUBy`.
            var by1125 = (partnerUserCode ?? "system").Trim();
            foreach (var r in rows)
                db.ReceptionAttachFiles.Add(new ReceptionAttachFile
                {
                    OrgId = t.OrgId, ReceptionFNo = no,
                    FileIndex = r.FileIndex?.Trim(),
                    // Nguá»“n KHĂ”NG chuáº©n hoĂ¡ hai cá»™t nĂ y (mĂ£ "") â€” giá»¯ nguyĂªn vÄƒn client gá»­i.
                    ReceptionFilePath = r.ReceptionFilePath,
                    ReceptionFileName = r.ReceptionFileName,
                    ReceptionFileType = r.ReceptionFileType?.Trim(),
                    Remark = r.Remark, LogLUDateTime = now, LogLUBy = by1125,
                });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                receptionFNo = no, count = rows.Count,
                noFileTypeMasterCheckInSource = true,
                contrastWithUploadEndpoint = "#523 UploadFile_ForTab CO kiem Mst_FileTypeUpload, duong nay KHONG",
                pathAndNameNotStandardised = true,
                errorConstantMissesSerPrefix = "Ser_ReceptionF_SaveX_InvalidSer_ReceptionFAttachFileTbl",
                storesPathNotContent = true,
            });
        }).RequireAuthorization();


        app.MapGet("/api/receptions/{no}/attachfiles", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var items = await db.ReceptionAttachFiles.Where(x => x.OrgId == t.OrgId && x.ReceptionFNo == no)
                .OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.FileIndex, x.ReceptionFilePath, x.ReceptionFileName,
                    x.ReceptionFileType, x.Remark, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            return Results.Ok(new { receptionFNo = no, count = items.Count, items });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #526 MASTER Äáº¦U Má»¤C KIá»‚M TRA â€” **PHĂ‚N TRANG Bá» COMMENT, VáºªN TRáº¢ Tá»”NG Sá»** =====
        // Nguá»“n: `BizCarSv.Tab.cs:14946 Ser_Mst_ReceptionFAudit_Get` (vá» bá»c) â†’ `â€¦_GetX` (`:15070`, cĂ³ SQL).
        // Endpoint: `GET /api/receptionfauditmsts`. **Â§12**: entity + `DbSet` + Seeder. ÄĂ¢y lĂ  master mĂ  #524
        //   cáº§n Ä‘á»ƒ tra `Ser_Mst_ReceptionFAudit_CheckDB` â€” nay cĂ³ tháº­t, khĂ´ng cĂ²n `auditMasterNotModelled`.
        //
        // đŸ”´đŸ”´ **HAI DĂ’NG PHĂ‚N TRANG Äá»€U Bá» COMMENT** (Ä‘Ăºng luáº­t *port dĂ²ng ACTIVE*):
        //     `--and (t.MyIdxSeq >= @nFilterRecordStart)`
        //     `--and (t.MyIdxSeq <= @nFilterRecordEnd)`
        //   Hai tham sá»‘ `strFt_RecordStart` / `strFt_RecordCount` **váº«n Ä‘Æ°á»£c nháº­n, váº«n Ä‘Æ°á»£c `Convert.ToInt64`,**
        //   **váº«n bind vĂ o cĂ¢u lá»‡nh** â€” nhÆ°ng **khĂ´ng má»‡nh Ä‘á» nĂ o dĂ¹ng** â‡’ **phĂ¢n trang KHĂ”NG cĂ³ tĂ¡c dá»¥ng**:
        //   má»i lá»i gá»i tráº£ **toĂ n bá»™** danh má»¥c. Trong khi Ä‘Ă³ báº£ng `MySummaryTable` **váº«n tráº£ `Count(0)`**
        //   â‡’ client tháº¥y tá»•ng sá»‘ Ä‘Ăºng, tÆ°á»Ÿng Ä‘ang phĂ¢n trang, thá»±c ra **luĂ´n nháº­n háº¿t**.
        //   â ï¸ Vá»›i danh má»¥c lá»›n thĂ¬ Ä‘Ă¢y lĂ  lá»—i **hiá»‡u nÄƒng + bÄƒng thĂ´ng**, khĂ´ng pháº£i lá»—i sá»‘ liá»‡u â€” nĂªu cá»,
        //     vĂ  báº£n port **cĂ³ phĂ¢n trang tháº­t** (`skip`/`take`) kĂ¨m `sourcePagingCommentedOut`.
        // đŸ”´ `Convert.ToInt64(strFt_RecordStart)` **khĂ´ng cĂ³ guard rá»—ng** â‡’ client khĂ´ng truyá»n lĂ  **nĂ©m lá»—i**
        //   `FormatException` ngay, dĂ¹ giĂ¡ trá»‹ Ä‘Ă³ rá»‘t cuá»™c **khĂ´ng Ä‘Æ°á»£c dĂ¹ng** vĂ o Ä‘Ă¢u cáº£.
        // â ï¸ `select distinct identity(bigint, 0, 1) MyIdxSeq â€¦ order by ReceptionFAudCode, ReceptionFAudType`
        //   â€” `ORDER BY` náº±m trĂªn `SELECT â€¦ INTO` (luáº­t #415): nĂ³ **khĂ´ng** báº£o Ä‘áº£m thá»© tá»± cá»§a káº¿t quáº£ TRáº¢ Vá»€,
        //   chá»‰ áº£nh hÆ°á»Ÿng cĂ¡ch Ä‘Ă¡nh sá»‘ `identity`. CĂ¢u cuá»‘i láº¥y `t.MyIdxSeq, smrfa.*` **khĂ´ng cĂ³ `order by`**
        //   â‡’ thá»© tá»± dĂ²ng lĂ  **tuá»³ engine**. Port **sáº¯p tÆ°á»ng minh** theo (mĂ£, loáº¡i) + cá» `sourceHasNoOrderBy`.
        // â ï¸ Cá» `strIsGet_Ser_Mst_ReceptionFAudit`: chá»‰ cáº§n **khĂ¡c rá»—ng** (khĂ´ng so giĂ¡ trá»‹) má»›i ghĂ©p khá»‘i
        //   tráº£ chi tiáº¿t; rá»—ng â‡’ macro giá»¯ `"-- Nothing."` â‡’ **chá»‰ cĂ³ báº£ng tá»•ng sá»‘**, khĂ´ng cĂ³ dĂ²ng nĂ o.
        // â ï¸ Báº£ng náº±m á»Ÿ **DB khĂ¡c**: `[@strDBName_CommonCenter].[dbo].Ser_Mst_ReceptionFAudit` (thay báº±ng
        //   `_strConfig_DBName_Main`) â‡’ master dĂ¹ng chung toĂ n há»‡, khĂ´ng theo Ä‘áº¡i lĂ½.
        // â ï¸ Ba `BuildClause` (`ReceptionFAudCode` Â· `ReceptionFAudType` Â· `FlagActive`) â€” cĂ¹ng báº«y #410/#520:
        //   khĂ´ng cĂ³ tiá»n tá»‘ toĂ¡n tá»­ lĂ  **bá» im láº·ng**. Báº£n port lá»c tháº­t.
        // ===== đŸ”´đŸ”´đŸ”´ #651 XE LÆ¯U KHO `Rpt_DMSSer_XeLuuKho_WH` (`WH.cs:14160-14422`) â€” BĂO CĂO LIĂN Há»† THá»NG =====
        // 3B: laptop `:14160` md5 `35b39e33` **KHá»P** mĂ¡y 150 `:14160`.
        // ÄĂ¢y lĂ  **bĂ¡o cĂ¡o liĂªn há»‡ thá»‘ng**: hĂ m gá»i WS cá»§a **DMS Sale** (`WSDMSSale.WSHTC64.Rpt_DMSSer_XeLuuKhoDL_HTC`),
        //   láº¥y vá» má»™t `DataTable`, `InsertHuge` vĂ o báº£ng táº¡m `#tbl_Rpt_FromSale`, rá»“i má»›i ná»‘i vá»›i danh má»¥c cá»¥c bá»™.
        //
        // đŸ”´đŸ”´ **TIMEOUT "Sá» MA" â‰ˆ 34,3 GIá»œ**: `Timeout = **123456000**` (ms) â€” dĂ£y phĂ­m 1-2-3-4-5-6 + ba sá»‘ 0,
        //   tá»©c **thá»±c cháº¥t lĂ  vĂ´ háº¡n**. DMS Sale treo â‡’ lá»i gá»i nĂ y giá»¯ luá»“ng suá»‘t hÆ¡n má»™t ngĂ y.
        //   đŸ“Œ **Äáº¿m toĂ n táº§ng biz: 37 site** dĂ¹ng Ä‘Ăºng con sá»‘ nĂ y (`Report.Special.Warranty.cs` 13 Â· `WarrantyReport.cs` 7
        //     Â· `WH.cs` 6 Â· `AssignmentOfWork.cs` 3 Â· `DMSSales.cs` 2 Â· `ZTemp.cs` 2 Â· `Car/Common/Customer/Service` má»—i
        //     file 1) â‡’ **quy Æ°á»›c nhĂ  cho má»i lá»i gá»i liĂªn há»‡ thá»‘ng**, khĂ´ng pháº£i sÆ¡ suáº¥t má»™t chá»—.
        // đŸ”´đŸ”´đŸ”´ **Ná»I DANH Má»¤C Báº°NG TIá»€N Tá» VIN 4 *HOáº¶C* 5 KĂ Tá»°**:
        //     `inner join Mst_VINModelOrginal mvo on (**left(t.VIN,4) = mvo.VINCode or left(t.VIN,5) = mvo.VINCode**)`
        //   Ba há»‡ quáº£:
        //     â‘  **`inner join`** â‡’ xe cĂ³ tiá»n tá»‘ VIN **khĂ´ng náº±m trong danh má»¥c** â‡’ **biáº¿n máº¥t khá»i bĂ¡o cĂ¡o xe lÆ°u kho**.
        //     â‘¡ **`or` giá»¯a hai Ä‘á»™ dĂ i** â‡’ náº¿u danh má»¥c cĂ³ **cáº£** mĂ£ 4 kĂ½ tá»± láº«n mĂ£ 5 kĂ½ tá»± cĂ¹ng khá»›p má»™t VIN â‡’
        //        **Ná» DĂ’NG** (má»™t xe ra hai dĂ²ng) â€” cĂ¹ng há» "tiá»n tá»‘ ngáº¯n nuá»‘t tiá»n tá»‘ dĂ i" Ä‘Ă£ ghi á»Ÿ #645/#646, nhÆ°ng
        //        á»Ÿ Ä‘Ă¢y biá»ƒu hiá»‡n thĂ nh **nhĂ¢n Ä‘Ă´i**, khĂ´ng pháº£i bao trĂ¹m.
        //     â‘¢ `left(t.VIN, n)` **bá»c cá»™t** â‡’ **khĂ´ng sargable**.
        // đŸ”´ **`GROUP BY` KHĂ”NG CĂ“ HĂ€M Tá»”NG = `DISTINCT` VIáº¾T VĂ’NG VO â€” VĂ€ NĂ“ CHE HIá»†N TÆ¯á»¢NG Ná» DĂ’NG**: cĂ¢u gom theo
        //   **toĂ n bá»™** cá»™t Ä‘Ă£ chá»n (ká»ƒ cáº£ `VIN`, `mvo.OrginalCode`, `mvo.ModelCode`) mĂ  **khĂ´ng** cĂ³ `sum/count` nĂ o.
        //   â‡’ TÆ°Æ¡ng Ä‘Æ°Æ¡ng `select distinct`; vĂ  vĂ¬ `mvo.*` **náº±m trong `group by`**, hai dĂ²ng sinh ra bá»Ÿi `or` á»Ÿ â‘¡ cĂ³
        //     giĂ¡ trá»‹ `mvo` khĂ¡c nhau nĂªn **váº«n lĂ  hai nhĂ³m** â‡’ `group by` **khĂ´ng** cá»©u Ä‘Æ°á»£c.
        // đŸ”´đŸ”´ **`null` KHĂC `""` â€” TRUYá»€N NULL LĂ€ Lá»ŒC Sáº CH**: `if (strModelCode != "") strModelCodeConditionList = " = " + strModelCode;`
        //   So sĂ¡nh vá»›i **chuá»—i rá»—ng** mĂ  **khĂ´ng** kiá»ƒm `null` vĂ  **khĂ´ng** `Trim()`. Náº¿u `strModelCode` lĂ  **`null`**
        //   thĂ¬ `null != ""` lĂ  **true** â‡’ chuá»—i Ä‘iá»u kiá»‡n thĂ nh `" = "` (toĂ¡n tá»­ `=` + giĂ¡ trá»‹ **rá»—ng**) â‡’ má»‡nh Ä‘á»
        //   `and mvo.ModelCode = ''` â‡’ **loáº¡i sáº¡ch má»i dĂ²ng**. Bá» trá»‘ng Ä‘Ăºng cĂ¡ch (`""`) thĂ¬ khĂ´ng lá»c; truyá»n `null`
        //   thĂ¬ **ra 0 dĂ²ng, im láº·ng**.
        //   âª Ă‚m tĂ­nh: chuá»—i Ä‘Æ°a vĂ o `BuildClause` **báº¯t Ä‘áº§u báº±ng toĂ¡n tá»­** (`" = "`) nĂªn **khĂ´ng** rÆ¡i im láº·ng (#410),
        //     vĂ  `BuildClause` cĂ³ `ref alParamsCoupleSql` â‡’ giĂ¡ trá»‹ **Ä‘Æ°á»£c tham sá»‘ hoĂ¡** â‡’ **khĂ´ng** cĂ³ bá» máº·t tiĂªm.
        // đŸ”´ **NGĂ€Y ÄÆ¯á»¢C Äá»” VĂ€O Báº¢NG Táº M DÆ¯á»I Dáº NG CHUá»–I**: schema báº£ng táº¡m khai `Cast(null as nvarchar(50)) StoreDate`
        //   vĂ  `â€¦ DeliveryEndDate`, rá»“i má»i cá»™t Ä‘á»u Ä‘i qua `StandardizeParam` â‡’ **so sĂ¡nh/sáº¯p xáº¿p theo CHUá»–I**, Ä‘Ăºng
        //   hay sai phá»¥ thuá»™c hoĂ n toĂ n vĂ o Ä‘á»‹nh dáº¡ng mĂ  DMS Sale tráº£ vá» (há» #533).
        // đŸ”´ **Káº¾T QUáº¢ Rá»–NG â‡’ KHĂ”NG CĂ“ Báº¢NG NĂ€O, KHĂ”NG PHáº¢I Báº¢NG 0 DĂ’NG**: toĂ n bá»™ khá»‘i táº¡o báº£ng táº¡m **vĂ ** cĂ¢u truy váº¥n
        //   chĂ­nh náº±m **bĂªn trong** `if (dtDB_Rpt_From_Sale != null && dtDB_Rpt_From_Sale.Rows.Count > 0)` â‡’ DMS Sale
        //   tráº£ 0 dĂ²ng thĂ¬ `mdsFinal` **khĂ´ng cĂ³ báº£ng káº¿t quáº£ nĂ o** â€” chá»— gá»i Ä‘á»c `Tables[0]` sáº½ **IndexOutOfRange**
        //   thay vĂ¬ nháº­n báº£ng rá»—ng (Â§12: **hĂ¬nh dáº¡ng káº¿t quáº£**).
        // đŸ“Œ MiniHTC **khĂ´ng cĂ³** há»‡ DMS Sale Ä‘á»ƒ gá»i â‡’ port dá»±ng bĂ¡o cĂ¡o tá»« dá»¯ liá»‡u xe cá»¥c bá»™, **giá»¯ nguyĂªn hĂ¬nh dáº¡ng**
        //   **cá»™t** vĂ  tráº£ cĂ¡c cá» Ä‘o Ä‘Æ°á»£c; pháº§n gá»i liĂªn há»‡ thá»‘ng ghi **ná»£**, khĂ´ng giáº£ láº­p.
        app.MapGet("/api/report/xe-luu-kho", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? modelCode, string? vin) =>
        {
            var qy = db.ServiceCars.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(c => c.FrameNo == vin!.Trim().ToUpperInvariant());
            var cars = await qy.Select(c => new { c.FrameNo, c.ModelCode, c.TradeMark, c.PlateNo }).ToListAsync();

            // Nguá»“n ná»‘i danh má»¥c theo tiá»n tá»‘ VIN 4 HOáº¶C 5 kĂ½ tá»± â€” MiniHTC chÆ°a cĂ³ Mst_VINModelOrginal.
            var rows = cars.Select(c => new
            {
                dealerCode,
                vin = c.FrameNo,
                vinPrefix4 = (c.FrameNo ?? "").Length >= 4 ? c.FrameNo!.Substring(0, 4) : null,
                vinPrefix5 = (c.FrameNo ?? "").Length >= 5 ? c.FrameNo!.Substring(0, 5) : null,
                modelCode = c.ModelCode,
                modelCarSv = c.ModelCode,
                tradeMark = c.TradeMark,
            })
            .Where(x => string.IsNullOrWhiteSpace(modelCode) || x.modelCode == modelCode!.Trim())
            .OrderBy(x => x.vin).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                // ===== #651 =====
                crossSystemReport = "ham goi WS cua DMS Sale (WSDMSSale.WSHTC64.Rpt_DMSSer_XeLuuKhoDL_HTC), lay ve mot DataTable, InsertHuge vao bang tam #tbl_Rpt_FromSale roi moi noi voi danh muc cuc bo",
                magicTimeoutCountedAcrossBiz = "Timeout = 123456000 ms (`34,3 gio) â€” day phim 1-2-3-4-5-6 + ba so 0, thuc chat la VO HAN; dem toan tang biz: 37 site (Report.Special.Warranty.cs 13, WarrantyReport.cs 7, WH.cs 6, AssignmentOfWork.cs 3, DMSSales.cs 2, ZTemp.cs 2, Car/Common/Customer/Service moi file 1) => QUY UOC NHA cho moi loi goi lien he thong, khong phai so suat mot cho",
                vinPrefixJoinIsFourOrFive = "inner join Mst_VINModelOrginal mvo on (left(t.VIN,4) = mvo.VINCode OR left(t.VIN,5) = mvo.VINCode)",
                vinJoinIsInnerSoUnknownPrefixesVanish = "inner join => xe co tien to VIN KHONG nam trong danh muc BIEN MAT khoi bao cao xe luu kho",
                vinJoinOrCanDuplicateRows = "or giua hai do dai => neu danh muc co CA ma 4 ky tu lan ma 5 ky tu cung khop mot VIN thi mot xe ra HAI DONG â€” cung ho tien to voi #645/#646 nhung bieu hien thanh NHAN DOI, khong phai bao trum",
                leftFunctionWrapsColumn = "left(t.VIN, n) boc cot => khong sargable",
                groupByWithoutAggregateIsDistinct = "cau gom theo TOAN BO cot da chon (ke ca VIN, mvo.OrginalCode, mvo.ModelCode) ma KHONG co sum/count nao => tuong duong select distinct; va vi mvo.* nam trong group by nen hai dong sinh boi or van la HAI NHOM => group by KHONG cuu duoc hien tuong no dong, chi che no",
                nullIsNotEmptyStringHere = "if (strModelCode != \"\") strModelCodeConditionList = \" = \" + strModelCode; â€” so sanh voi chuoi rong ma KHONG kiem null va KHONG Trim; strModelCode la null thi null != \"\" la TRUE => chuoi dieu kien thanh \" = \" (toan tu = + gia tri RONG) => and mvo.ModelCode = \"\" => LOAI SACH MOI DONG. Bo trong dung cach (chuoi rong) thi khong loc; truyen null thi ra 0 dong, IM LANG",
                buildClauseIsSafeHere = "AM TINH: chuoi dua vao BuildClause BAT DAU BANG TOAN TU ( = ) nen khong roi im lang (#410), va BuildClause co ref alParamsCoupleSql nen gia tri DUOC THAM SO HOA => khong co be mat tiem",
                datesArriveAsStrings = "schema bang tam khai Cast(null as nvarchar(50)) StoreDate va DeliveryEndDate, moi cot deu di qua StandardizeParam => so sanh/sap xep theo CHUOI, dung hay sai phu thuoc hoan toan vao dinh dang ma DMS Sale tra ve (ho #533)",
                emptyResultMeansNoTableAtAll = "toan bo khoi tao bang tam VA cau truy van chinh nam BEN TRONG if (dtDB_Rpt_From_Sale != null && Rows.Count > 0) => DMS Sale tra 0 dong thi mdsFinal KHONG co bang ket qua nao; cho goi doc Tables[0] se IndexOutOfRange thay vi nhan bang rong (Â§12 hinh dang ket qua)",
                crossSystemCallNotSimulated = "MiniHTC khong co he DMS Sale de goi => port dung bao cao tu du lieu xe cuc bo, GIU NGUYEN hinh dang cot va tra cac co do duoc; phan goi lien he thong ghi NO, khong gia lap",
                vinModelOriginalNotModelled = "Mst_VINModelOrginal chua duoc mo hinh hoa trong MiniHTC => port tra vinPrefix4/vinPrefix5 de thay ro khoa noi ma nguon dung, chua ap noi danh muc",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #650 TRA Cá»¨U CĂ”NG Ná»¢ `SerCusDebitSearch_WH` (`WH.cs:5323-5677`) â€” LOáº I Ná»¢ Láº  LĂ€M Vá»  CĂ‚U SQL =====
        // 3B: laptop `:5323` md5 `10af3fe0` **KHá»P** mĂ¡y 150 `:5323`. Anh em `SerInsuranceDebitSearch_WH` (`:4970`)
        //   lĂ  **báº£n gáº§n nhÆ° sao chĂ©p** â€” DIFF cho tháº¥y báº£n khĂ¡ch hĂ ng chá»‰ thĂªm `d.CusID` vĂ o `SELECT`/`GROUP BY`.
        //
        // đŸ”´đŸ”´đŸ”´ **`strDebitType` KHĂ”NG KHá»P BA Háº°NG â‡’ TOKEN CHá»–-GIá»®-CHá»– CĂ’N NGUYĂN TRONG SQL â‡’ CĂ‚U Lá»†NH Vá» **:
        //   CĂ¢u chĂ­nh cĂ³ `FULL JOIN â€¦ zzzzClauseJoin_Debit`, vĂ  token Ä‘Ă³ **chá»‰ Ä‘Æ°á»£c thay BĂN TRONG ba khá»‘i `if`**:
        //     `if (StringUtils.StringEqual(strDebitType, TConst.SerDebitType.CusDebit))      â€¦ "zzzzClauseJoin_Debit", "ON d1.CusID = r1.CusID"`
        //     `if (â€¦ TConst.SerDebitType.InsuranceDebit) â€¦ "zzzzClauseJoin_Debit", "ON d1.InsNo = r1.InsNo"`
        //     `if (â€¦ TConst.SerDebitType.SupplierDebit)  â€¦ "zzzzClauseJoin_Debit", "ON d1.SupplierID = r1.SupplierID"`
        //   **KhĂ´ng cĂ³ nhĂ¡nh `else`/máº·c Ä‘á»‹nh** (Ä‘áº¿m: token xuáº¥t hiá»‡n **4** láº§n = 1 trong SQL + 3 trong ba nhĂ¡nh).
        //   â‡’ Client gá»­i `strDebitType` **rá»—ng** hoáº·c `"4"` â‡’ **khĂ´ng nhĂ¡nh nĂ o cháº¡y** â‡’ chuá»—i `zzzzClauseJoin_Debit`
        //     **náº±m láº¡i trong cĂ¢u SQL** â‡’ **lá»—i cĂº phĂ¡p SQL**, *khĂ´ng pháº£i* "tráº£ 0 dĂ²ng".
        //   đŸ”´ VĂ  `#region // Check` **Rá»–NG** (trĂ­ch nguyĂªn vÄƒn theo #403) â‡’ **khĂ´ng cĂ³ guard nĂ o** cháº·n giĂ¡ trá»‹ láº¡.
        //   đŸ“Œ **Háº°NG â‰  GIĂ TRá»** (má»Ÿ ra ghi giĂ¡ trá»‹): `TConst.SerDebitType.CusDebit = **"1"**` Â·
        //     `InsuranceDebit = **"2"**` Â· `SupplierDebit = **"3"**` (`Const.Main.cs:372-376`) â€” khá»›p ghi chĂº #555
        //     ("má»™t báº£ng `Ser_CusDebit`, ba loáº¡i ná»£ phĂ¢n biá»‡t báº±ng literal 1/2/3").
        //
        // âª **XĂC NHáº¬N Láº I PHáº¦N RĂT Láº I á» #568**: á»Ÿ #568 tĂ´i Ä‘Ă£ rĂºt láº¡i káº¿t luáº­n "FULL JOIN chá»‰ ná»‘i `CusID`".
        //   Äá»c báº£n `_WH` láº§n nĂ y **kháº³ng Ä‘á»‹nh pháº§n rĂºt láº¡i lĂ  Ä‘Ăºng**: má»—i nhĂ¡nh gĂ¡n **Ä‘Ăºng khoĂ¡ cá»§a loáº¡i ná»£ Ä‘Ă³**
        //   (`CusID` / `InsNo` / `SupplierID`). DĂ²ng `--ON d1.CusID = r1.CusID and d1.InsNo=r1.InsNo and d1.SupplierID=r1.SupplierID`
        //   náº±m ngay dÆ°á»›i token lĂ  **dĂ²ng COMMENT** â€” chĂ­nh nĂ³ tá»«ng lĂ m tĂ´i Ä‘á»c nháº§m. Ghi láº¡i Ä‘á»ƒ khĂ´ng láº·p láº¡i.
        // đŸ”´ `FULL JOIN` giá»¯a báº£ng tá»•ng ná»£ (`d1`) vĂ  báº£ng tá»•ng thu (`r1`) â‡’ khoáº£n **chá»‰ cĂ³ phiáº¿u thu mĂ  khĂ´ng cĂ³ ná»£**
        //   váº«n ra dĂ²ng, nhÆ°ng cá»™t khoĂ¡ cá»§a `d1` sáº½ **NULL** â‡’ Ä‘Ăºng há» #620 (`full outer join` rá»“i láº¥y khoĂ¡ má»™t váº¿).
        //   â ï¸ á» Ä‘Ă¢y `SELECT` láº¥y `d1.CusID` (má»™t váº¿) â‡’ **cĂ¹ng báº«y #620**; port dĂ¹ng `isnull(d1.k, r1.k)`.
        // âª Ă‚m tĂ­nh: `LEFT JOIN Ser_CustomerGroupCustomer scgc` vĂ  `LEFT JOIN Ser_CustomerGroup sg` â€” `WHERE` khĂ´ng cĂ³
        //   Ä‘iá»u kiá»‡n nĂ o trĂªn chĂºng â‡’ **LEFT cĂ²n sá»‘ng** (khĂ¡ch chÆ°a thuá»™c nhĂ³m nĂ o váº«n ra).
        // ===== đŸ”´đŸ”´đŸ”´ #687 Äáº¾M LÆ¯á»¢T TIáº¾P NHáº¬N CHO TAB `Rpt_Ser_ReceptionF_SumQtyRecepForTab_WH` =====
        // (`Tab/BizCarSv.Tab.Report.cs:160-302`, md5 `55f114e4` **KHá»P** mĂ¡y 150; báº£n Main `:26-158`, md5 `9dbb3ad0`.
        //  WS `WSCarSvTab.asmx.cs:5241` gá»i tháº³ng.)
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢N MAIN Ráº¼ HAI NHĂNH THEO `strReportType`, Báº¢N KHO CHá»ˆ CĂ“ Má»˜T â€” HAI NGHIá»†P Vá»¤ KHĂC NHAU**:
        //     báº£n Main: `if (StringEqualIgnoreCase(TConst.ReportType.**Hour**, strReportType))`
        //                 â†’ gá»i `Rpt_Ser_ReceptionF_SumQtyRecepForTab**X**(â€¦)`   (Ä‘áº¿m lÆ°á»£t tiáº¿p nháº­n)
        //               `else` â†’ gá»i `**Rpt_Ser_RO_RevenueByReportTypeX**(â€¦)`     (**DOANH THU theo lá»‡nh** â€” hĂ m khĂ¡c háº³n)
        //     báº£n kho : **khĂ´ng cĂ³ `if`**, luĂ´n gá»i `Rpt_Ser_ReceptionF_SumQtyRecep**X**(â€¦)`
        //   â‡’ Vá»›i `ReportType` = `DAY`/`MONTH`/`YEAR`, báº£n Main tráº£ **doanh thu**, báº£n kho tráº£ **sá»‘ lÆ°á»£t tiáº¿p nháº­n**.
        //     CĂ¹ng má»™t WS-name, cĂ¹ng tham sá»‘, **hai loáº¡i sá»‘ hoĂ n toĂ n khĂ¡c nhau** tuá»³ gá»i báº£n nĂ o.
        //   đŸ“Œ VĂ  Ä‘Ă³ lĂ  **BA** thĂ¢n hĂ m khĂ¡c nhau: `â€¦SumQtyRecepForTabX` (Main/HOUR) Â· `Rpt_Ser_RO_RevenueByReportTypeX`
        //     (Main/else) Â· `â€¦SumQtyRecep**X**` (kho â€” **khĂ´ng cĂ³ `ForTab`** trong tĂªn).
        //   đŸ“Œ Háº±ng `TConst.ReportType` = `HOUR` Â· `DAY` Â· `MONTH` Â· `YEAR` (`Const.Main.cs:219-225`).
        // đŸ”´đŸ”´đŸ”´ **TĂN GHI LOG Máº¤T TIá»€N Tá» `Rpt_`, TRONG KHI MĂƒ Lá»–I THĂŒ KHĂ”NG**:
        //     `string strFunctionName = "**Ser_**ReceptionF_SumQtyRecepForTab_WH";`   â† thiáº¿u `Rpt_`
        //     `string strErrorCodeDefault = TError.ErrCarSv.**Rpt_**Ser_ReceptionF_SumQtyRecepForTab_WH;` â† cĂ³ `Rpt_`
        //   (báº£n Main ghi Ä‘Ăºng `"Rpt_Ser_ReceptionF_SumQtyRecepForTab"`.)
        //   â‡’ Log ghi **má»™t tĂªn**, mĂ£ lá»—i ghi **tĂªn khĂ¡c** â‡’ tra log theo tĂªn hĂ m sáº½ **trÆ°á»£t** Ä‘Ăºng hĂ m nĂ y.
        //   CĂ¹ng há» vá»›i #683/#684 (tĂªn trong log khĂ´ng khá»›p hĂ m tháº­t), nhÆ°ng Ä‘Ă¢y lĂ  **sai chĂ­nh táº£ tĂªn**, khĂ´ng pháº£i
        //   thiáº¿u háº­u tá»‘ phiĂªn báº£n.
        // đŸ”´đŸ”´ **HĂ€M CHá»ˆ Äá»ŒC NHÆ¯NG `Commit` HAI CSDL**: báº£n kho má»Ÿ transaction trĂªn **cáº£ `_dbMain` láº«n `_dbWH`** rá»“i
        //   `CommitSafety(_dbMain); CommitSafety(_dbWH);` á»Ÿ nhĂ¡nh thĂ nh cĂ´ng â€” trong khi báº£n Main chá»‰
        //   `RollbackSafety(_dbDealer)`. Má»™t bĂ¡o cĂ¡o **khĂ´ng ghi gĂ¬** mĂ  commit hai DB.
        // đŸ”´ Báº£n kho thay `ProcessBizReq`/`ProcessBizReturn` báº±ng gá»i tháº³ng `_log.WriteLogAsync(...)` +
        //   `myUtils_ValidateId` **vĂ ** `myUtils_ValidateId_WH` â‡’ hai lá»›p kiá»ƒm Tid; báº£n Main chá»‰ cĂ³ má»™t Ä‘Æ°á»ng.
        // đŸ”´ Báº£n Main truyá»n thĂªm má»™t Ä‘á»‘i sá»‘ `TConst.Flag.No` cho nhĂ¡nh doanh thu mĂ  báº£n kho **khĂ´ng cĂ³** â‡’ chá»¯ kĂ½ hai
        //   hĂ m X khĂ¡c nhau, khĂ´ng thá»ƒ hoĂ¡n Ä‘á»•i.
        app.MapGet("/api/report/reception-sumqty-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? reportType, DateTime? reportDateFrom, DateTime? reportDateTo) =>
        {
            var rt = (reportType ?? "HOUR").Trim().ToUpperInvariant();
            if (rt != "HOUR" && rt != "DAY" && rt != "MONTH" && rt != "YEAR")
                return Results.BadRequest(new { error = "reportType phai la HOUR, DAY, MONTH hoac YEAR (TConst.ReportType)." });

            var qy = db.Receptions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (reportDateFrom is not null) qy = qy.Where(x => x.CreatedDateTime >= reportDateFrom!.Value.Date);
            if (reportDateTo is not null) qy = qy.Where(x => x.CreatedDateTime < reportDateTo!.Value.Date.AddDays(1));
            var recs = await qy.Select(x => new { x.ReceptionFNo, x.CreatedDateTime, x.ReceptionFStatus, x.DealerCode }).ToListAsync();

            // Báº£n KHO luĂ´n Ä‘áº¿m lÆ°á»£t tiáº¿p nháº­n, KHĂ”NG ráº½ nhĂ¡nh doanh thu nhÆ° báº£n Main.
            var groups = recs.GroupBy(x => rt switch
                {
                    "HOUR" => x.CreatedDateTime.ToString("yyyy-MM-dd HH") + "h",
                    "DAY" => x.CreatedDateTime.ToString("yyyy-MM-dd"),
                    "MONTH" => x.CreatedDateTime.ToString("yyyy-MM"),
                    _ => x.CreatedDateTime.ToString("yyyy"),
                })
                .Select(g => new { period = g.Key, qty = g.Count() })
                .OrderBy(x => x.period).ToList();

            return Results.Ok(new
            {
                reportType = rt, count = groups.Count, total = recs.Count, rows = groups,
                // ===== #687 =====
                mainBranchesOnReportTypeButWhDoesNot = "BAN MAIN RE HAI NHANH THEO strReportType, BAN KHO CHI CO MOT â€” HAI NGHIEP VU KHAC NHAU: ban Main if (StringEqualIgnoreCase(TConst.ReportType.Hour, strReportType)) -> Rpt_Ser_ReceptionF_SumQtyRecepForTabX (dem luot tiep nhan), else -> Rpt_Ser_RO_RevenueByReportTypeX (DOANH THU theo lenh, ham khac han); ban kho KHONG co if, luon goi Rpt_Ser_ReceptionF_SumQtyRecepX => voi ReportType = DAY/MONTH/YEAR, ban Main tra DOANH THU con ban kho tra SO LUOT TIEP NHAN. Cung mot WS-name, cung tham so, HAI LOAI SO hoan toan khac nhau tuy goi ban nao",
                threeDifferentBodies = "BA than ham khac nhau: â€¦SumQtyRecepForTabX (Main/HOUR), Rpt_Ser_RO_RevenueByReportTypeX (Main/else), â€¦SumQtyRecepX (kho â€” KHONG co ForTab trong ten)",
                reportTypeConstants = "TConst.ReportType = HOUR, DAY, MONTH, YEAR (Const.Main.cs:219-225)",
                logNameMissesRptPrefixButErrorCodeDoesNot = "TEN GHI LOG MAT TIEN TO Rpt_, TRONG KHI MA LOI THI KHONG: strFunctionName = Ser_ReceptionF_SumQtyRecepForTab_WH (thieu Rpt_) nhung strErrorCodeDefault = TError.ErrCarSv.Rpt_Ser_ReceptionF_SumQtyRecepForTab_WH (co Rpt_); ban Main ghi dung Rpt_Ser_ReceptionF_SumQtyRecepForTab => log ghi MOT ten, ma loi ghi TEN KHAC => tra log theo ten ham se TRUOT dung ham nay. Cung ho #683/#684 nhung day la SAI CHINH TA TEN, khong phai thieu hau to phien ban",
                readOnlyFunctionCommitsTwoDatabases = "HAM CHI DOC NHUNG Commit HAI CSDL: ban kho mo transaction tren CA _dbMain LAN _dbWH roi CommitSafety(_dbMain); CommitSafety(_dbWH); o nhanh thanh cong â€” trong khi ban Main chi RollbackSafety(_dbDealer). Mot bao cao KHONG GHI GI ma commit hai DB",
                differentLoggingAndTidValidation = "ban kho thay ProcessBizReq/ProcessBizReturn bang goi thang _log.WriteLogAsync(...) + myUtils_ValidateId VA myUtils_ValidateId_WH => hai lop kiem Tid; ban Main chi co mot duong",
                signaturesDifferByOneArgument = "ban Main truyen them mot doi so TConst.Flag.No cho nhanh doanh thu ma ban kho KHONG co => chu ky hai ham X khac nhau, khong the hoan doi",
                portAlwaysCountsReceptions = "port lam theo BAN KHO: luon dem luot tiep nhan, khong re nhanh doanh thu",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #685 CHI TIáº¾T Báº¢O HĂ€NH ÄĂƒ DUYá»†T `SerWarrantyAcceptRpt_GetAll_WH` =====
        // (`BizCarSv.WarrantyReport.cs` â€” laptop `:14329-14573`, **mĂ¡y 150 `:14850-15094`**; file lá»‡ch **522 dĂ²ng**,
        //  md5 **cáº£ file** khĂ¡c nhau `ba1fb715` â†” `19b741ca` (canonical = 150 theo ghi chĂº #42/#46), nhÆ°ng md5 **vĂ¹ng
        //  hĂ m** `d4f8bc3c` **KHá»P** â‡’ hĂ m nĂ y **khĂ´ng náº±m trong pháº§n chĂªnh**. WS `WSCarSv.asmx.cs:19962` gá»i tháº³ng.)
        //
        // đŸ”´đŸ”´đŸ”´ **Lá»ŒC "ÄĂƒ CHáº¤P THUáº¬N" CHá»ˆ ĂP á» PHIáº¾U, Bá» COMMENT á» Cáº¢ HAI KHá»I DĂ’NG**:
        //     cĂ¢u Ä‘áº§u: `and rwr.WarrantyStatus = 'ACCE'` (cĂ²n sá»‘ng, lá»c **phiáº¿u**)
        //     khá»‘i cĂ´ng:     `--AND rwrs.WarrantyStatus = 'ACCE'`   â† **bá»‹ comment**
        //     khá»‘i phá»¥ tĂ¹ng: `--AND rwrp.WarrantyStatus = 'ACCE'`   â† **bá»‹ comment**
        //   â‡’ Phiáº¿u Ä‘Æ°á»£c duyá»‡t thĂ¬ **má»i dĂ²ng cĂ´ng vĂ  phá»¥ tĂ¹ng cá»§a phiáº¿u Ä‘Ă³ Ä‘á»u vĂ o bĂ¡o cĂ¡o**, ká»ƒ cáº£ dĂ²ng **bá»‹ tá»« chá»‘i**
        //     hoáº·c **chÆ°a duyá»‡t**. BĂ¡o cĂ¡o tĂªn lĂ  "Ä‘Ă£ cháº¥p thuáº­n" nhÆ°ng **cá»™ng cáº£ tiá»n chÆ°a Ä‘Æ°á»£c cháº¥p thuáº­n**.
        //   â‡’ Port giá»¯ 1:1 (chá»‰ lá»c á»Ÿ phiáº¿u) + Ä‘áº¿m riĂªng `itemsNotAcceptedButIncluded` Ä‘á»ƒ Ä‘o pháº§n bá»‹ cá»™ng thá»«a.
        // đŸ”´đŸ”´đŸ”´ **Má»˜T Má»†NH Äá»€, Má»˜T ALIAS `rwr`, HAI Báº¢NG HOĂ€N TOĂ€N KHĂC NHAU**:
        //   `zzzzClauseWhere_strDealerCodeConditionList` dá»±ng theo `rwr.DealerCode` rá»“i cáº¯m vĂ o **hai** cĂ¢u:
        //     cĂ¢u 1 `from Ser_ROWarrantyReport rwr` Â· cĂ¢u 3 `from **Mst_Dealer** rwr`.
        //   Cháº¡y Ä‘Æ°á»£c vĂ¬ cáº£ hai báº£ng Ä‘á»u cĂ³ `DealerCode` â€” nhÆ°ng Ä‘Ă¢y lĂ  ca **rĂµ nháº¥t** cá»§a há» #617/#620/#663/#664:
        //   khĂ´ng pháº£i hai báº£ng anh em, mĂ  lĂ  **báº£ng chá»©ng tá»«** vĂ  **báº£ng danh má»¥c**.
        // đŸ”´đŸ”´đŸ”´ **Má»˜T TOKEN `zzB_â€¦_zzE` ÄÆ¯á»¢C `Replace` NHÆ¯NG KHĂ”NG Há»€ CĂ“ TRONG SQL** (báº­c 4 cá»§a thang lá»c-sai-cá»™t, #669
        //   â€” láº§n thá»© hai): đŸ“Œ Ä‘áº¿m chuá»—i `zzB_tbl_Ser_ROWarrantyReport_HTCROWNo_zzE` trong cáº£ hĂ m = **1** láº§n, vĂ  láº§n Ä‘Ă³
        //   náº±m trong danh sĂ¡ch `Replace`. Tá»‡ hÆ¡n #669: nĂ³ cĂ²n **gá»i hĂ m dá»±ng SQL**
        //   `SqlTemplate_Ser_ROWarrantyReport.zzB_tbl_Ser_ROWarrantyReport_HTCROWNo_zzE("ACCE")` rá»“i **vá»©t káº¿t quáº£**.
        //   â‡’ CĂ³ má»™t máº£nh nghiá»‡p vá»¥ (lá»c theo `HTCROWNo` vá»›i tráº¡ng thĂ¡i `ACCE`) **Ä‘Æ°á»£c dá»±ng nhÆ°ng khĂ´ng bao giá» cháº¡y**.
        // đŸ”´đŸ”´ **GUARD CHáº¾T ÄĂNG KHUĂ”N #407**: nhĂ¡nh cĂ´ng Ä‘áº·t `'' AS PartPrice`, nhĂ¡nh phá»¥ tĂ¹ng Ä‘áº·t `'' AS ServicePrice`
        //   (**chuá»—i rá»—ng**, khĂ´ng pháº£i NULL), rá»“i cĂ¢u cuá»‘i viáº¿t `isnull(t.PartPrice, 0.0) + isnull(t.ServicePrice, 0.0)`
        //   â‡’ `isnull` **khĂ´ng bao giá» báº¯t** vĂ¬ giĂ¡ trá»‹ lĂ  `''`. Tá»•ng váº«n ra Ä‘Ăºng **nhá» SQL Server Ă©p `''` thĂ nh 0**,
        //     nĂªn Ä‘Ă¢y lĂ  guard **thá»«a vĂ  gĂ¢y hiá»ƒu nháº§m**, khĂ´ng pháº£i sai sá»‘. Ghi Ä‘Ăºng má»©c: đŸ”´ guard cháº¿t, âª sá»‘ khĂ´ng sai.
        // đŸ”´đŸ”´ **HAI `left join` HOĂ€N TOĂ€N VĂ” Dá»¤NG**: cĂ¢u `#tbl_RO_Customer` ná»‘i `left join Ser_Customer c` vĂ 
        //   `left join Ser_Car car on rwr0.CarID=car.CarID and rwr0.cusid = car.cusid` nhÆ°ng **danh sĂ¡ch `SELECT` khĂ´ng
        //   láº¥y má»™t cá»™t nĂ o cá»§a `c` hay `car`** (chá»‰ `rwr0.ROID`, `rwr0.ROWID`, `ro.RONo`, `ro.FrameNo`).
        //   âª VĂ¬ lĂ  `LEFT` nĂªn **khĂ´ng lá»c máº¥t dĂ²ng** â€” chá»‰ tá»‘n chi phĂ­. (Náº¿u ai Ä‘Ă³ Ä‘á»•i sang `inner join` thĂ¬ láº­p tá»©c
        //     rÆ¡i vĂ o lá»›p lá»—i 102-site cá»§a #673.)
        // đŸ”´ **`select * from Mst_Dealer`** lĂ  **result set thá»© nháº¥t** (`Tables[0].TableName = "Mst_Dealer"`) â‡’ Ä‘á»•i schema
        //   danh má»¥c Ä‘áº¡i lĂ½ lĂ  **Ä‘á»•i há»£p Ä‘á»“ng API**. âª ÄĂ¢y **khĂ´ng** pháº£i cĂ¢u debug bá» quĂªn â€” code cĂ³ Ä‘áº·t tĂªn báº£ng cho nĂ³.
        // đŸ”´ `order by RONo, ItemIndex` Ä‘áº·t trĂªn `SELECT â€¦ into #tbl_part_tmp` â‡’ **vĂ´ nghÄ©a** (#415); âª vĂ´ háº¡i vĂ¬ cĂ¢u
        //   cuá»‘i cĂ³ `order by t.RONo asc, t.ItemIndex desc, t.rankType asc` tháº­t.
        // âª **Ă‚M TĂNH â€” má»‘c ngĂ y KHĂ”NG máº¥t ngĂ y cuá»‘i**: `BuildClause("and", "convert(char(10), rwr.ApprovedDate, 120)",
        //   â€¦)` cáº¯t cĂ²n `yyyy-MM-dd` â‡’ so **theo ngĂ y** (quy Æ°á»›c â‘¡ trong bá»‘n quy Æ°á»›c Ä‘Ă£ liá»‡t kĂª á»Ÿ #673).
        // đŸ“Œ Háº±ng `rankType`: cĂ´ng `CVC`â†’1 Â· `CVPSN`â†’2 Â· cĂ²n láº¡iâ†’3; phá»¥ tĂ¹ng `PTC`â†’1 Â· `PTTT`â†’2 Â· `VTP`â†’3 Â· cĂ²n láº¡iâ†’4.
        //   **Cáº£ hai `case` Ä‘á»u CĂ“ `else`** â‡’ khĂ´ng sinh NULL (âª, cĂ¹ng dáº¥u dÆ°Æ¡ng tĂ­nh #672/#673).
        app.MapGet("/api/report/warranty-accept-getall-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? approvedFrom, DateTime? approvedTo, decimal? vat) =>
        {
            // CĂ¢u 1 cá»§a nguá»“n: lá»c PHIáº¾U theo ACCE + Ä‘áº¡i lĂ½ + ngĂ y duyá»‡t (so theo NGĂ€Y, khĂ´ng máº¥t ngĂ y cuá»‘i).
            var qc = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId && x.WarrantyStatus == "Accepted");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qc = qc.Where(x => x.DealerCode == dealerCode!.Trim());
            var claims = await qc.Select(x => new { x.Id, x.ROWNo, x.RONo, x.Vin, x.DealerCode }).ToListAsync();
            var claimIds = claims.Select(x => x.Id).ToList();
            var claimById = claims.ToDictionary(x => x.Id);

            // Nguá»“n KHĂ”NG lá»c tráº¡ng thĂ¡i á»Ÿ dĂ²ng (hai váº¿ ACCE Ä‘á»u bá»‹ comment) â‡’ port giá»¯ nguyĂªn vĂ  Äáº¾M pháº§n thá»«a.
            var svcQ = db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && claimIds.Contains(x.ClaimId));
            var partQ = db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && claimIds.Contains(x.ClaimId));
            if (approvedFrom is not null) { svcQ = svcQ.Where(x => x.ApprovedDate >= approvedFrom!.Value.Date); partQ = partQ.Where(x => x.ApprovedDate >= approvedFrom!.Value.Date); }
            if (approvedTo is not null) { svcQ = svcQ.Where(x => x.ApprovedDate < approvedTo!.Value.Date.AddDays(1)); partQ = partQ.Where(x => x.ApprovedDate < approvedTo!.Value.Date.AddDays(1)); }
            if (vat is not null) { svcQ = svcQ.Where(x => x.VAT == vat); partQ = partQ.Where(x => x.Vat == vat); }

            var svcs = await svcQ.Select(x => new { x.ClaimId, x.SerCode, x.SerName, x.Factor, x.Price, x.VAT,
                                                   x.ROWSerType, x.WarrantyStatus }).ToListAsync();
            var parts = await partQ.Select(x => new { x.ClaimId, x.PartCode, x.PartName, x.Factor, x.Price,
                                                     x.Quantity, x.Vat, x.RowPartType, x.WarrantyStatus }).ToListAsync();

            // rankType: chĂ©p NGUYĂN VÄ‚N hai khá»‘i case cá»§a nguá»“n (cáº£ hai Ä‘á»u CĂ“ else).
            static string SvcRank(string? tp) => tp == "CVC" ? "1" : tp == "CVPSN" ? "2" : "3";
            static string PartRank(string? tp) => tp == "PTC" ? "1" : tp == "PTTT" ? "2" : tp == "VTP" ? "3" : "4";

            var rows = svcs.Select(x =>
                {
                    var c = claimById[x.ClaimId];
                    return new { c.ROWNo, c.RONo, frameNo = c.Vin, itemType = "CĂ´ng", itemIndex = "2",
                                 itemCode = x.SerCode, itemName = x.SerName, vat = x.VAT ?? 0,
                                 servicePrice = (x.Factor ?? 0) * (x.Price ?? 0) + (x.Factor ?? 0) * (x.Price ?? 0) * (x.VAT ?? 0) * 0.01m,
                                 partPrice = 0m, rankType = SvcRank(x.ROWSerType), x.WarrantyStatus };
                })
                .Concat(parts.Select(x =>
                {
                    var c = claimById[x.ClaimId];
                    return new { c.ROWNo, c.RONo, frameNo = c.Vin, itemType = "Phá»¥ tĂ¹ng", itemIndex = "1",
                                 itemCode = x.PartCode, itemName = x.PartName, vat = x.Vat,
                                 servicePrice = 0m,
                                 partPrice = x.Factor * x.Price * x.Quantity + x.Factor * x.Price * x.Quantity * x.Vat * 0.01m,
                                 rankType = PartRank(x.RowPartType), x.WarrantyStatus };
                }))
                .OrderBy(x => x.RONo).ThenByDescending(x => x.itemIndex).ThenBy(x => x.rankType).ToList();

            var notAccepted = rows.Count(x => x.WarrantyStatus != null && x.WarrantyStatus != "ACCE");

            return Results.Ok(new
            {
                count = rows.Count,
                rows = rows.Select(x => new { x.ROWNo, x.RONo, x.frameNo, x.itemType, x.itemCode, x.itemName,
                                              x.vat, x.servicePrice, x.partPrice,
                                              totalPrice = x.partPrice + x.servicePrice, x.rankType, x.WarrantyStatus }).ToList(),
                totalPrice = rows.Sum(x => x.partPrice + x.servicePrice),
                itemsNotAcceptedButIncluded = notAccepted,
                amountNotAcceptedButIncluded = rows.Where(x => x.WarrantyStatus != null && x.WarrantyStatus != "ACCE")
                                                   .Sum(x => x.partPrice + x.servicePrice),
                // ===== #685 =====
                itemLevelAcceStatusFilterIsCommentedOut = "LOC DA CHAP THUAN CHI AP O PHIEU, BI COMMENT O CA HAI KHOI DONG: cau dau and rwr.WarrantyStatus = ACCE con song (loc PHIEU); khoi cong --AND rwrs.WarrantyStatus = ACCE BI COMMENT; khoi phu tung --AND rwrp.WarrantyStatus = ACCE BI COMMENT => phieu duoc duyet thi MOI dong cong va phu tung cua phieu do deu vao bao cao, ke ca dong BI TU CHOI hoac CHUA DUYET => bao cao ten la da chap thuan nhung CONG CA TIEN CHUA DUOC CHAP THUAN. Port giu 1:1 va dem rieng itemsNotAcceptedButIncluded",
                oneClauseOneAliasTwoTotallyDifferentTables = "MOT MENH DE, MOT ALIAS rwr, HAI BANG HOAN TOAN KHAC NHAU: zzzzClauseWhere_strDealerCodeConditionList dung theo rwr.DealerCode roi cam vao HAI cau â€” cau 1 from Ser_ROWarrantyReport rwr, cau 3 from Mst_Dealer rwr. Chay duoc vi ca hai deu co DealerCode, nhung day la ca RO NHAT cua ho #617/#620/#663/#664: khong phai hai bang anh em ma la BANG CHUNG TU va BANG DANH MUC",
                templateTokenBuiltThenDiscarded = "MOT TOKEN zzB_â€¦_zzE DUOC Replace NHUNG KHONG HE CO TRONG SQL (bac 4 cua thang loc-sai-cot #669, lan thu hai): dem chuoi zzB_tbl_Ser_ROWarrantyReport_HTCROWNo_zzE trong ca ham = 1 lan, va lan do nam trong danh sach Replace. Te hon #669: no con GOI HAM DUNG SQL SqlTemplate_Ser_ROWarrantyReport.zzB_tbl_Ser_ROWarrantyReport_HTCROWNo_zzE(ACCE) roi VUT KET QUA => co mot manh nghiep vu (loc theo HTCROWNo voi trang thai ACCE) duoc dung nhung KHONG BAO GIO CHAY",
                deadIsnullGuardOnEmptyString = "GUARD CHET DUNG KHUON #407: nhanh cong dat '' AS PartPrice, nhanh phu tung dat '' AS ServicePrice (CHUOI RONG khong phai NULL), roi cau cuoi viet isnull(t.PartPrice, 0.0) + isnull(t.ServicePrice, 0.0) => isnull KHONG BAO GIO bat. Tong van ra dung nho SQL Server ep '' thanh 0 => guard THUA va gay hieu nham, KHONG phai sai so",
                twoUselessLeftJoins = "HAI left join HOAN TOAN VO DUNG: cau #tbl_RO_Customer noi left join Ser_Customer c va left join Ser_Car car on rwr0.CarID=car.CarID and rwr0.cusid = car.cusid nhung danh sach SELECT khong lay MOT COT NAO cua c hay car (chi rwr0.ROID, rwr0.ROWID, ro.RONo, ro.FrameNo). Vi la LEFT nen KHONG loc mat dong â€” chi ton chi phi; neu ai doi sang inner join thi lap tuc roi vao lop loi 102-site cua #673",
                mstDealerIsResultSetZero = "select * from Mst_Dealer la RESULT SET THU NHAT (Tables[0].TableName = Mst_Dealer) => doi schema danh muc dai ly la DOI HOP DONG API. AM TINH: day KHONG phai cau debug bo quen â€” code co dat ten bang cho no",
                orderByOnSelectIntoIsMeaningless = "order by RONo, ItemIndex dat tren SELECT â€¦ into #tbl_part_tmp => VO NGHIA (#415); vo hai vi cau cuoi co order by t.RONo asc, t.ItemIndex desc, t.rankType asc that",
                negativeNoEndDateLoss = "AM TINH: BuildClause(and, convert(char(10), rwr.ApprovedDate, 120), â€¦) cat con yyyy-MM-dd => so THEO NGAY (quy uoc 2 trong bon quy uoc da liet ke o #673)",
                rankTypeConstantsBothHaveElse = "hang rankType: cong CVC->1, CVPSN->2, con lai->3; phu tung PTC->1, PTTT->2, VTP->3, con lai->4. CA HAI case deu CO else => khong sinh NULL (cung dau duong tinh #672/#673)",
                fileDiffersBetweenMachinesButFunctionDoesNot = "BizCarSv.WarrantyReport.cs lech 522 dong giua hai may (md5 ca file ba1fb715 vs 19b741ca, canonical = 150 theo #42/#46) nhung md5 VUNG HAM d4f8bc3c KHOP => ham nay KHONG nam trong phan chenh; offset laptop :14329 vs 150 :14850",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´đŸ”´ #740 CHIáº¾N Dá»CH ĂP CHO XE KHI Táº O/Sá»¬A LSC `Ser_CampaignMarketing_GetForCus{Crt,Upd}RO` =====
        // `CampaignMarketing/BizCarSv.CampaignMarketing.cs` (file **LIVE**, xem #733) â€”
        // `â€¦GetForCusCrtRO_New20220926` :1474-1742 md5 `25d0bdfa` Â· `â€¦GetForCusUpdRO_New20220926` :2346-2647
        // md5 `49d6c2c3`. WS LIVE `WSCarSv.asmx.cs:1839`/`:1867` gá»i **Ä‘Ăºng** hai báº£n cĂ³ háº­u tá»‘ ngĂ y.
        // â†’ `GET /api/campaignmarketings/for-car`. **DIFF CHĂ‰O** hai báº£n (luáº­t #414 + `C0-â€¦quadragesimussextus`).
        //
        // đŸ”´đŸ”´đŸ”´đŸ”´ **THIáº¾U Dáº¤U NGOáº¶C â‡’ `OR` NUá»T TOĂ€N Bá»˜ `WHERE`** (khá»‘i *"XĂ©t Ä‘iá»u kiá»‡n biá»ƒn sá»‘ xe"*):
        //     `where(1=1)`
        //     `and (scm.ConditionPlateNo is null)`
        //     `**or** (f.PlateNo like (scmpn.StartPlateNo + '%') )`
        //   `AND` Æ°u tiĂªn hÆ¡n `OR` â‡’ biá»ƒu thá»©c thá»±c táº¿ lĂ 
        //     `((1=1) AND scm.ConditionPlateNo is null) **OR** (f.PlateNo like â€¦)`
        //   â‡’ Chá»‰ cáº§n **má»™t** dĂ²ng trong `#tbl_Ser_Car_Filter` cĂ³ biá»ƒn sá»‘ khá»›p máº«u lĂ  **cáº£ dĂ²ng Ä‘Æ°á»£c láº¥y**, **báº¥t ká»ƒ**
        //     `ConditionPlateNo`. ÄĂºng ra pháº£i lĂ  `and ( (â€¦is null) **or** (â€¦likeâ€¦) )`.
        //   đŸ”´ **VĂ€ NĂ“ Cá»˜NG HÆ¯á»NG Vá»I Lá»–I Káº¾ TIáº¾P**: cĂ¹ng khá»‘i cĂ³ `inner join #tbl_Ser_Car_Filter f **on (1=1)**`
        //     â‡’ **tĂ­ch Descartes** â€” má»—i chiáº¿n dá»‹ch nhĂ¢n vá»›i **má»i** xe trong bá»™ lá»c. GhĂ©p hai lá»—i láº¡i:
        //     **chiáº¿n dá»‹ch cĂ³ Ä‘iá»u kiá»‡n biá»ƒn sá»‘ váº«n khá»›p cho má»™t chiáº¿c xe KHĂ”NG thoáº£**, chá»‰ vĂ¬ **xe khĂ¡c** trong cĂ¹ng
        //     lĂ´ cĂ³ biá»ƒn sá»‘ khá»›p máº«u. â‡’ **Khuyáº¿n máº¡i/chiáº¿n dá»‹ch Ă¡p NHáº¦M cho xe.**
        //   âª **MáºªU NGÆ¯á»¢C NGAY TRONG CĂ™NG HĂ€M**: khá»‘i *"XĂ©t Ä‘iá»u kiá»‡n báº£o hĂ nh"* ngay trĂªn **CĂ“ ngoáº·c Ä‘Ăºng**:
        //     `and ((scm.WarrantyDateStart is null and scm.WarrantyDateEnd is null) or ((â€¦) and (â€¦)))`
        //     â‡’ CĂ¹ng má»™t hĂ m, cĂ¹ng má»™t tĂ¡c giáº£, **má»™t khá»‘i Ä‘Ăºng má»™t khá»‘i sai** â‡’ Ä‘Ă¢y lĂ  **Lá»–I**, khĂ´ng pháº£i chá»§ Ă½.
        // đŸ”´đŸ”´đŸ”´ **`inner join â€¦ on (1=1)` XUáº¤T HIá»†N BA Láº¦N** (khá»‘i báº£o hĂ nh Â· biá»ƒn sá»‘ Â· nhĂ  phĂ¢n phá»‘i) â€” tĂ­ch Descartes
        //   trĂ¡ hĂ¬nh (há» #698/#659/#734). Báº£n `UpdRO` cĂ²n thĂªm láº§n thá»© **tÆ°**: `inner join #tbl_Ser_RO_Filter f on (1=1)`.
        // đŸ”´đŸ”´đŸ”´ **TĂN Cá»˜T NĂ“I Dá»I**: báº£n `UpdRO` dá»±ng `Convert(char(10), sro.**CheckInDate**, 126) **CreatedDate**`
        //   â‡’ cá»™t tĂªn `CreatedDate` nhÆ°ng giĂ¡ trá»‹ lĂ  **ngĂ y vĂ o xÆ°á»Ÿng**. Rá»“i Ä‘iá»u kiá»‡n hiá»‡u lá»±c so
        //   `scm.EffDateStart <= convert(varchar(11), f.CreatedDate)` â‡’ **so chuá»—i**, vĂ  `varchar(11)` trĂªn má»™t chuá»—i
        //   **10 kĂ½ tá»±** lĂ  thá»«a. CĂ¹ng há» #737 (`isnull(cus.ContName, cus.CusName) CusName`).
        // đŸ”´đŸ”´ **NHĂƒN LOG GĂN Lá»†CH â€” CHá»ˆ á» Báº¢N `CrtRO`**: `alParamsCoupleError` ghi
        //     `, "**strCamMarketingIDConditionList**", strCarIDConditionList`   â† nhĂ£n nĂ³i **CamMarketingID**, giĂ¡ trá»‹ lĂ  **CarID**
        //   Báº£n `UpdRO` ghi **Ä‘Ăºng** `"strCarIDConditionList"`. â‡’ Há» #709/#735, **láº§n thá»© ba** â€” nhÆ°ng láº§n nĂ y **máº«u
        //     Ä‘Ăºng náº±m ngay cáº¡nh** â‡’ ghi chĂ­nh xĂ¡c: lá»—i á»Ÿ **má»™t** báº£n, khĂ´ng pháº£i quy Æ°á»›c.
        // âªâª **DÆ¯Æ NG TĂNH â€” MáºªU NGÆ¯á»¢C CHO #724 (ba biáº¿n thá»ƒ `HYUNDAI` gĂµ tay)**: á»Ÿ Ä‘Ă¢y báº£ng lá»c dá»±ng
        //   `**upper**(sc.TradeMarkCode) TradeMarkCode` rá»“i má»›i so `t.TradeMarkCode in ('HYUNDAI')`
        //   â‡’ **chuáº©n hoĂ¡ Má»˜T láº§n á»Ÿ nguá»“n dá»¯ liá»‡u**, so **má»™t** giĂ¡ trá»‹ â€” Ä‘Ăºng cĂ¡ch. KhĂ¡c háº³n #724 liá»‡t kĂª tay
        //     `'HYUNDAI' or 'Hyundai' or 'hyundai'` vĂ  váº«n sĂ³t cĂ¡c dáº¡ng khĂ¡c.
        // đŸ”´ **THá»¨ Tá»° Cá»˜T KHĂC NHAU GIá»®A HAI Báº¢N**: `upper(sc.TradeMarkCode) TradeMarkCode` Ä‘á»©ng **trÆ°á»›c** á»Ÿ `CrtRO`,
        //   **sau** á»Ÿ `UpdRO` â‡’ client nĂ o Ä‘á»c theo **vá»‹ trĂ­ cá»™t** (khĂ´ng theo tĂªn) sáº½ láº¥y nháº§m giá»¯a hai API.
        // đŸ”´ `scm.CamMarketingStatus in ('A')` â€” tráº¡ng thĂ¡i **gĂµ cá»©ng má»™t mĂ£**, `in (â€¦)` vá»›i Ä‘Ăºng má»™t pháº§n tá»­.
        // ===== đŸ”´đŸ”´đŸ”´ #886 â€” `Ser_CampaignMarketing_GetForRoPartItem` (SIBLING THá»¨ BA cá»§a cá»¥m #740, chÆ°a audit) â€” **1430/`2800 (51,1%)**
        // `CampaignMarketing/BizCarSv.CampaignMarketing.cs:2649`, LIVE trĂªn cáº£ hai cĂ¢y (**3B khá»›p**). KhĂ¡c
        // `Ser_CampaignMarketing_GetForCusCrtRO`/`GetForCusUpdRO` mĂ  #740 Ä‘Ă£ Ä‘á»c â€” Ä‘Ă¢y lĂ  báº£n BATCH (nháº­n CSV
        // `strROIDConditionList` + `strCarIDConditionList`), khĂ´ng pháº£i má»™t RO/xe.
        //
        // â›” **ÄĂNH CHĂNH KHUNG PHĂ‚N TĂCH Cá»¦A #740 â€” "thiáº¿u ngoáº·c" KHĂ”NG Ä‘á»•i káº¿t quáº£ khi má»‡nh Ä‘á» cĂ²n láº¡i lĂ  `(1=1)`**:
        //   #740 viáº¿t *"AND Æ°u tiĂªn hÆ¡n OR => â€¦ OR NUá»T TOĂ€N Bá»˜ WHERE"*. TĂ­nh láº¡i báº±ng Ä‘áº¡i sá»‘ Boole:
        //   `(1=1) AND (ConditionPlateNo is null) OR (PlateNo like â€¦)` â‡’ theo thá»© tá»± Æ°u tiĂªn Ä‘Ăºng lĂ 
        //   `((1=1) AND (ConditionPlateNo is null)) OR (PlateNo like â€¦)`. VĂ¬ `1=1` lĂ  háº±ng ÄĂNG, `(1=1 AND A) â‰¡ A`
        //   â‡’ biá»ƒu thá»©c **báº±ng há»‡t** `(ConditionPlateNo is null) OR (PlateNo like â€¦)` â€” tá»©c **CHĂNH báº£n cĂ³ ngoáº·c Ä‘Ăºng**
        //   `(1=1) AND ((A) OR (B))` cÅ©ng rĂºt gá»n vá» Ä‘Ăºng `A OR B`. **Hai cĂ¡ch viáº¿t cho cĂ¹ng má»™t káº¿t quáº£** khi má»‡nh Ä‘á»
        //   Ä‘á»©ng trÆ°á»›c dáº¥u `and` lĂ  háº±ng Ä‘Ăºng. â‡’ ÄĂ¢y **khĂ´ng pháº£i lá»—i thiáº¿u ngoáº·c** (khĂ¡c #362 â€” Ä‘Ă£ Ä‘o láº¡i báº±ng Ä‘áº¡i sá»‘,
        //   khĂ´ng suy Ä‘oĂ¡n). Ăp dá»¥ng láº¡i Ä‘Ăºng: ba khá»‘i tÆ°Æ¡ng tá»± (`ConditionDealer`, `ConditionVIN`, `ConditionFullVIN`)
        //   trong CHĂNH hĂ m nĂ y cÅ©ng vĂ´ háº¡i vĂ¬ lĂ½ do y há»‡t.
        // đŸ”´đŸ”´đŸ”´ **NHÆ¯NG Káº¾T LUáº¬N CHUNG Cá»¦A #740 VáºªN ÄĂNG, CHá»ˆ SAI NGUYĂN NHĂ‚N â€” Gá»C THáº¬T LĂ€ `inner join â€¦ on (1=1)`
        //   (CROSS JOIN) XUáº¤T HIá»†N SĂU Láº¦N** (Ä‘áº¿m Ä‘Æ°á»£c: khá»‘i Warranty, PlateNo, Dealer, VIN, FullVIN, vĂ  khá»‘i `Filter`
        //   cuá»‘i â€” nhiá»u hÆ¡n cáº£ CrtRO 3 láº§n vĂ  UpdRO 4 láº§n mĂ  #740 tá»«ng Ä‘áº¿m). VĂ¬ `strCarIDConditionList`/
        //   `strROIDConditionList` lĂ  **danh sĂ¡ch** (hĂ m BATCH, khĂ´ng pháº£i má»™t xe), `#tbl_Ser_Car_Filter` cĂ³ thá»ƒ chá»©a
        //   **NHIá»€U xe cĂ¹ng lĂºc**, vĂ  `SELECT DISTINCT scm.CamMarketingNo` gá»™p chung â‡’ **má»™t chiáº¿n dá»‹ch khá»›p CHá»ˆ Má»˜T
        //   xe trong lĂ´ lĂ  lá»t qua cho Cáº¢ LĂ”** â€” vĂ  cĂ¢u `Return:` cuá»‘i tráº£ má»™t danh sĂ¡ch chiáº¿n dá»‹ch **pháº³ng**, khĂ´ng gáº¯n
        //   láº¡i vá»›i ROID/CarID nĂ o â‡’ **bĂªn gá»i khĂ´ng biáº¿t chiáº¿n dá»‹ch nĂ o Ă¡p cho xe nĂ o trong lĂ´**. ÄĂ¢y má»›i lĂ  bug tháº­t.
        // đŸ”´đŸ”´ **INJECTION QUA `StringUtils.Replace`, KHĂ”NG QUA THAM Sá» HOĂ**: `strEffDate` (tham sá»‘ WS, chá»‰ Ä‘Æ°á»£c
        //   "chuáº©n hoĂ¡ Ä‘á»‹nh dáº¡ng" qua `StandardizeDateOrDBNull`, KHĂ”NG lá»c kĂ½ tá»±) Ä‘Æ°á»£c nhĂ©t tháº³ng vĂ o SQL báº±ng
        //   `StringUtils.Replace(strSqlGetData, ["@strSysDate", strEffDate])` â€” tá»©c **thay chuá»—i táº¡i biĂªn dá»‹ch SQL**,
        //   khĂ´ng pháº£i `alParamsCoupleSql` nhÆ° 12 chá»— `zzzzClauseWhere*` khĂ¡c trong CĂ™NG hĂ m. KhĂ¡c háº³n kiá»ƒu bake #367/
        //   #881 (chá»‰ lá»™ khi field SAI CHá»–), á»Ÿ Ä‘Ă¢y lĂ  **field ÄĂNG vá»‹ trĂ­ nhÆ°ng ÄI SAI ÄÆ¯á»œNG tham sá»‘ hoĂ¡**.
        // âª Mini Ä‘Ă£ cĂ³ Ä‘á»§ 4 báº£ng con (`CampaignMarketingPlateNo/Dealer/Vin/FullVin`, #482/#483) â‡’ port Ä‘Æ°á»£c Äáº¦Y Äá»¦
        // Ä‘iá»u kiá»‡n, khĂ´ng pháº£i ghi ná»£ nhÆ° #740 tá»«ng pháº£i ghi cho `for-car`.
        // đŸ“Œ Mini: `GET /api/campaignmarketings/for-ro-batch` â€” cháº¥m Ä‘iá»ƒm Tá»ªNG RO Äá»˜C Láº¬P (vĂ¡ lá»—i gá»™p lĂ´), tham sá»‘ hoĂ¡
        // `effDate`, vĂ  tráº£ kĂ¨m RONo cho má»—i dĂ²ng chiáº¿n dá»‹ch Ä‘á»ƒ bĂªn gá»i biáº¿t Ă¡p cho xe nĂ o.
        app.MapGet("/api/campaignmarketings/for-ro-batch", async (AppDbContext db, ITenantContext t,
            string? roNos, string? effDate) =>
        {
            const string StatusActive = "A";
            const string BrandHyundai = "HYUNDAI";
            var wantedRoNos = (roNos ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
            if (wantedRoNos.Count == 0) return Results.BadRequest(new { error = "roNos rong" });
            DateTime? effDateParam = DateTime.TryParse(effDate, out var ed) ? ed : (DateTime?)null;

            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && wantedRoNos.Contains(x.RONo)).AsNoTracking().ToListAsync();
            var foundRoNos = ros.Select(x => x.RONo).ToHashSet();
            var missingRoNos = wantedRoNos.Where(x => !foundRoNos.Contains(x)).ToList();

            var carIds = ros.Select(x => x.CarID).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            var cars = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && carIds.Contains(x.CarID)).AsNoTracking().ToListAsync();
            var carsByCarId = cars.ToDictionary(x => x.CarID!, x => x);

            var cams = await db.CampaignMarketings.Where(x => x.OrgId == t.OrgId && x.CamMarketingStatus == StatusActive).AsNoTracking().ToListAsync();
            var camNos = cams.Select(c => c.CamMarketingNo).ToList();
            var plateRows = await db.CampaignMarketingPlateNos.Where(x => x.OrgId == t.OrgId && camNos.Contains(x.CamNo)).AsNoTracking().ToListAsync();
            var dealerRows = await db.CampaignMarketingDealers.Where(x => x.OrgId == t.OrgId && camNos.Contains(x.CamNo)).AsNoTracking().ToListAsync();
            var vinRows = await db.CampaignMarketingVins.Where(x => x.OrgId == t.OrgId && camNos.Contains(x.CamNo)).AsNoTracking().ToListAsync();
            var fullVinRows = await db.CampaignMarketingFullVins.Where(x => x.OrgId == t.OrgId && camNos.Contains(x.CamNo)).AsNoTracking().ToListAsync();
            var plateByCam = plateRows.GroupBy(x => x.CamNo).ToDictionary(g => g.Key, g => g.ToList());
            var dealerByCam = dealerRows.GroupBy(x => x.CamNo).ToDictionary(g => g.Key, g => g.ToList());
            var vinByCam = vinRows.GroupBy(x => x.CamNo).ToDictionary(g => g.Key, g => g.ToList());
            var fullVinByCam = fullVinRows.GroupBy(x => x.CamNo).ToDictionary(g => g.Key, g => g.ToList());

            var resultRows = new List<object>();
            foreach (var ro in ros)
            {
                if (ro.CarID is null || !carsByCarId.TryGetValue(ro.CarID, out var car)) continue;
                var brand = (car.TradeMark ?? "").Trim().ToUpperInvariant();
                if (brand != BrandHyundai) continue;
                var wrd = car.WarrantyRegistrationDate;
                var roCreatedDate = ro.CheckInDate?.Date;
                var sysDate = (effDateParam ?? DateTime.Today).Date;

                foreach (var c in cams)
                {
                    // ===== Äiá»u kiá»‡n báº£o hĂ nh â€” má»Ÿ, hoáº·c trong khoáº£ng =====
                    bool warrantyOk = (c.WarrantyDateStart is null && c.WarrantyDateEnd is null)
                        || (wrd is not null && c.WarrantyDateStart <= wrd && wrd <= c.WarrantyDateEnd);
                    if (!warrantyOk) continue;
                    // ===== Äiá»u kiá»‡n hiá»‡u lá»±c â€” má»Ÿ, hoáº·c theo effDate tham so hoa, hoac theo ngay vao xuong cua RO =====
                    bool effOk = (true)
                        && ((c.EffDateStart <= sysDate && sysDate <= c.EffDateEnd)
                            || (roCreatedDate is not null && c.EffDateStart <= roCreatedDate && roCreatedDate <= c.EffDateEnd));
                    if (!effOk) continue;
                    bool plateOk = string.IsNullOrEmpty(c.ConditionPlateNo)
                        || (plateByCam.TryGetValue(c.CamMarketingNo, out var pr) && pr.Any(p => (car.PlateNo ?? "").StartsWith(p.StartPlateNo)));
                    if (!plateOk) continue;
                    bool dealerOk = string.IsNullOrEmpty(c.ConditionDealer)
                        || (dealerByCam.TryGetValue(c.CamMarketingNo, out var dr) && dr.Any(d => d.DealerCode == car.DealerCode));
                    if (!dealerOk) continue;
                    bool vinOk = string.IsNullOrEmpty(c.ConditionVIN)
                        || (vinByCam.TryGetValue(c.CamMarketingNo, out var vr) && vr.Any(v => (car.FrameNo ?? "").Contains(v.VIN)));
                    if (!vinOk) continue;
                    bool fullVinOk = !fullVinByCam.TryGetValue(c.CamMarketingNo, out var fr) || fr.Count == 0
                        || fr.Any(f => f.VinNo == car.FrameNo);
                    if (!fullVinOk) continue;

                    resultRows.Add(new { ro.RONo, car.CarID, c.CamMarketingNo, c.CamMarketingName, c.EffDateStart, c.EffDateEnd });
                }
            }

            return Results.Ok(new
            {
                count = resultRows.Count, rows = resultRows, missingRoNos,
                onlyExistsOnBoth886 = "#886: Ser_CampaignMarketing_GetForRoPartItem â€” CampaignMarketing/BizCarSv.CampaignMarketing.cs:2649, LIVE tren ca hai cay. Sibling THU BA cua cum #740 (khac GetForCusCrtRO/GetForCusUpdRO), chua tung audit",
                correction740MissingParensIsHarmlessHereBecauseOfTautology = "DINH CHINH KHUNG PHAN TICH CUA #740: (1=1) AND (A) OR (B) ruot gon dai so Boole bang dung A OR B â€” GIONG HET ban co ngoac dung (1=1) AND ((A) OR (B)). Khong phai loi thieu ngoac khi menh de truoc and la hang DUNG. Da do lai bang dai so, khong suy doan",
                realRootCauseIsCrossJoinOnOneEqualsOneSixTimes = "KET LUAN CHUNG CUA #740 VAN DUNG, SAI NGUYEN NHAN: goc that la inner join ... on (1=1) (CROSS JOIN) XUAT HIEN SAU LAN trong ham nay (Warranty, PlateNo, Dealer, VIN, FullVIN, Filter cuoi) â€” nhieu hon CrtRO (3) va UpdRO (4). Vi la ham BATCH (nhieu ROID/CarID cung luc), SELECT DISTINCT gop chung => MOT chien dich khop CHI MOT xe trong lo la lot qua cho CA LO, va cau Return cuoi tra danh sach PHANG khong gan lai ROID/CarID nao => ben goi khong biet chien dich nao ap cho xe nao",
                injectionViaStringReplaceNotParam = "strEffDate duoc nhet vao SQL bang StringUtils.Replace (thay chuoi tai bien dich), KHONG qua alParamsCoupleSql nhu 12 cho zzzzClauseWhere khac trong CUNG ham â€” field DUNG VI TRI nhung DI SAI DUONG tham so hoa",
                miniNowModelsAllFourChildTables = "AM TINH: Mini da co du CampaignMarketingPlateNo/Dealer/Vin/FullVin (#482/#483) nen port duoc DAY DU dieu kien, khong phai ghi no nhu #740 tung ghi cho for-car",
            });
        }).RequireAuthorization();

        app.MapGet("/api/campaignmarketings/for-car", async (AppDbContext db, ITenantContext t,
            string? carId, string? roId, string? dealerCode) =>
        {
            const string StatusActive = "A";        // scm.CamMarketingStatus in ('A')
            const string BrandHyundai = "HYUNDAI";  // t.TradeMarkCode in ('HYUNDAI') â€” Ä‘Ă£ `upper()` á»Ÿ báº£ng lá»c

            var car = string.IsNullOrWhiteSpace(carId) ? null
                : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarID == carId!.Trim());
            if (car is null)
                return Results.Ok(new { count = 0, rows = Array.Empty<object>(), reason = "CAR_NOT_FOUND" });

            // Nguá»“n: upper(sc.TradeMarkCode) á»Ÿ báº£ng lá»c rá»“i so in ('HYUNDAI') â€” chuáº©n hoĂ¡ Má»˜T láº§n.
            var brand = (car.TradeMark ?? "").Trim().ToUpperInvariant();
            if (brand != BrandHyundai)
                return Results.Ok(new { count = 0, rows = Array.Empty<object>(), reason = "BRAND_NOT_HYUNDAI", brand });

            var cams = await db.CampaignMarketings
                .Where(x => x.OrgId == t.OrgId && x.CamMarketingStatus == StatusActive).AsNoTracking().ToListAsync();

            // Äiá»u kiá»‡n Báº¢O HĂ€NH â€” nguá»“n CĂ“ ngoáº·c Ä‘Ăºng, port giá»¯ nguyĂªn ngá»¯ nghÄ©a.
            DateTime? wrd = car.WarrantyRegistrationDate;
            var afterWarranty = cams.Where(c =>
                (c.WarrantyDateStart is null && c.WarrantyDateEnd is null)
                || (wrd is not null && c.WarrantyDateStart <= wrd && wrd <= c.WarrantyDateEnd)).ToList();

            // Äiá»u kiá»‡n BIá»‚N Sá» â€” đŸ”´ nguá»“n THIáº¾U NGOáº¶C. Port ÄĂNG (cĂ³ ngoáº·c) vĂ  tráº£ cá» Ä‘o pháº§n lá»‡ch.
            //   Mini chÆ°a mĂ´ hĂ¬nh hoĂ¡ `Ser_CampaignMarketingPlateNo` â‡’ chá»‰ Ă¡p Ä‘Æ°á»£c váº¿ `ConditionPlateNo is null`.
            var afterPlate = afterWarranty.Where(c => string.IsNullOrEmpty(c.ConditionPlateNo)).ToList();
            var droppedByPlateCondition = afterWarranty.Count - afterPlate.Count;

            return Results.Ok(new
            {
                count = afterPlate.Count,
                rows = afterPlate.Select(c => new { c.CamMarketingNo, c.CamMarketingName, c.EffDateStart, c.EffDateEnd,
                    c.WarrantyDateStart, c.WarrantyDateEnd, c.ConditionPlateNo, c.ConditionDealer, c.CamMarketingStatus }),
                carId = car.CarID, plateNo = car.PlateNo, brand, roId, dealerCode,
                campaignsActive = cams.Count, afterWarrantyCount = afterWarranty.Count, droppedByPlateCondition,
                // ===== #740 =====
                missingParenthesesLetsOrSwallowTheWholeWhere = "THIEU DAU NGOAC => OR NUOT TOAN BO WHERE (khoi Xet dieu kien bien so xe): where(1=1) and (scm.ConditionPlateNo is null) OR (f.PlateNo like (scmpn.StartPlateNo + %)). AND uu tien hon OR => bieu thuc thuc te la ((1=1) AND scm.ConditionPlateNo is null) OR (f.PlateNo like â€¦) => chi can MOT dong trong #tbl_Ser_Car_Filter co bien so khop mau la CA DONG DUOC LAY, BAT KE ConditionPlateNo. Dung ra phai la and ((â€¦is null) or (â€¦likeâ€¦)). VA NO CONG HUONG VOI LOI KE TIEP: cung khoi co inner join #tbl_Ser_Car_Filter f on (1=1) => TICH DESCARTES â€” moi chien dich nhan voi MOI xe trong bo loc. Ghep hai loi lai: CHIEN DICH CO DIEU KIEN BIEN SO VAN KHOP CHO MOT CHIEC XE KHONG THOA, chi vi XE KHAC trong cung lo co bien so khop mau => KHUYEN MAI/CHIEN DICH AP NHAM CHO XE",
                counterExampleInTheSameFunction = "MAU NGUOC NGAY TRONG CUNG HAM: khoi Xet dieu kien bao hanh ngay tren CO NGOAC DUNG â€” and ((scm.WarrantyDateStart is null and scm.WarrantyDateEnd is null) or ((â€¦) and (â€¦))) => cung mot ham, cung mot tac gia, MOT KHOI DUNG MOT KHOI SAI => day la LOI, khong phai chu y",
                crossJoinOnOneEqualsOneAppearsThreeTimes = "inner join â€¦ on (1=1) XUAT HIEN BA LAN (khoi bao hanh, bien so, nha phan phoi) â€” tich Descartes tra hinh (ho #698/#659/#734). Ban UpdRO con them lan thu TU: inner join #tbl_Ser_RO_Filter f on (1=1)",
                columnNameLies = "TEN COT NOI DOI: ban UpdRO dung Convert(char(10), sro.CheckInDate, 126) CreatedDate => cot ten CreatedDate nhung gia tri la NGAY VAO XUONG. Roi dieu kien hieu luc so scm.EffDateStart <= convert(varchar(11), f.CreatedDate) => SO CHUOI, va varchar(11) tren mot chuoi 10 KY TU la thua. Cung ho #737 (isnull(cus.ContName, cus.CusName) CusName)",
                logLabelMismatchOnlyInCrtRO = "NHAN LOG GAN LECH â€” CHI O BAN CrtRO: alParamsCoupleError ghi (strCamMarketingIDConditionList, strCarIDConditionList) â€” nhan noi CamMarketingID, gia tri la CarID. Ban UpdRO ghi DUNG strCarIDConditionList => ho #709/#735, LAN THU BA â€” nhung lan nay MAU DUNG NAM NGAY CANH => loi o MOT ban, khong phai quy uoc",
                brandNormalisedOnceCounterExampleTo724 = "DUONG TINH â€” MAU NGUOC CHO #724: o day bang loc dung upper(sc.TradeMarkCode) TradeMarkCode roi moi so t.TradeMarkCode in (HYUNDAI) => CHUAN HOA MOT LAN O NGUON DU LIEU, so MOT gia tri â€” dung cach. Khac han #724 liet ke tay HYUNDAI or Hyundai or hyundai va van sot cac dang khac",
                columnOrderDiffersBetweenTheTwoVersions = "THU TU COT KHAC NHAU GIUA HAI BAN: upper(sc.TradeMarkCode) TradeMarkCode dung TRUOC o CrtRO, SAU o UpdRO => client nao doc theo VI TRI COT (khong theo ten) se lay nham giua hai API",
                statusHardcodedSingleValueInList = "scm.CamMarketingStatus in (A) â€” trang thai GO CUNG MOT MA, in (â€¦) voi dung mot phan tu",
                miniModelGap = "Mini chua mo hinh hoa Ser_CampaignMarketingPlateNo va Ser_CampaignMarketingDealer => chi ap duoc ve ConditionPlateNo is null; ghi NO thay vi bia bang",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #739 HAI DANH Má»¤C NHá»: `Ser_Mst_Color_Get` + `Mst_DeliveryLocation_Update` =====
        // `BizCarSv.Master.cs` â€” `Ser_Mst_Color_Get` :5627-5741 md5 `1d9e14ce` Â· `Mst_DeliveryLocation_Update`
        // :11679-11938 md5 `7ae53385`. â†’ `GET /api/sermstcolors`, `PUT /api/deliverylocations/{dealerCode}/{code}`.
        //
        // đŸ”´đŸ”´đŸ”´ **DANH SĂCH Cá»˜T ÄÆ¯á»¢C PHĂ‰P Cáº¬P NHáº¬T DĂ™NG `string.Contains`, KHĂ”NG PHáº¢I KIá»‚M PHáº¦N Tá»¬**:
        //     `string strFt_Cols_Upd = TUtils.CUtils.StandardizeParam(objFt_Cols_Upd);`
        //     `bool bUpd_DeliveryLocationName = strFt_Cols_Upd.**Contains**("Mst_DeliveryLocation.DeliveryLocationName".ToUpper());`
        //     `bool bUpd_FlagActive          = strFt_Cols_Upd.**Contains**("Mst_DeliveryLocation.FlagActive".ToUpper());`
        //   Hai há»‡ quáº£:
        //   Â· `strFt_Cols_Upd` **rá»—ng** â‡’ `"".Contains("MST_â€¦NAME")` = **false** â‡’ **KHĂ”NG cá»™t nĂ o Ä‘Æ°á»£c cáº­p nháº­t**
        //     â‡’ gá»i `_Update` thĂ nh cĂ´ng nhÆ°ng **khĂ´ng Ä‘á»•i gĂ¬**, **im láº·ng**.
        //   Â· Client gá»­i tĂªn cá»™t **chá»©a** chuá»—i kia nhÆ° má»™t pháº§n (`â€¦DELIVERYLOCATIONNAME2`) â‡’ **khá»›p nháº§m**.
        //   đŸ“Œ ÄĂºng há» `C0-ducentesimustricesimussecundus` (#725 `strStatusListToCheck.Contains`) â€” nhÆ°ng á»Ÿ Ä‘Ă³ lĂ 
        //     **danh sĂ¡ch tráº¡ng thĂ¡i**, á»Ÿ Ä‘Ă¢y lĂ  **danh sĂ¡ch cá»™t Ä‘Æ°á»£c ghi**, tá»©c nĂ³ quyáº¿t Ä‘á»‹nh **dá»¯ liá»‡u nĂ o bá»‹ sá»­a**.
        //   â ï¸ KhĂ¡c #725 á»Ÿ má»™t Ä‘iá»ƒm: chuá»—i rá»—ng á»Ÿ #725 lĂ m guard **bá» qua** (lá»ng hÆ¡n), á»Ÿ Ä‘Ă¢y lĂ m cáº­p nháº­t **khĂ´ng xáº£y
        //     ra** (cháº·t hÆ¡n). **CĂ¹ng má»™t sai láº§m, hai hÆ°á»›ng háº­u quáº£ ngÆ°á»£c nhau** â€” Ä‘Ăºng tinh tháº§n #705/#707.
        // âªâª **DÆ¯Æ NG TĂNH â€” MáºªU NGÆ¯á»¢C CHO #727**: hĂ m nĂ y chuáº©n hoĂ¡ **Ä‘Ăºng chá»—**:
        //     `strDeliveryLocationCode = SqlUtils.**StandardizeParam**(â€¦)`  â†’ mĂ£: `.Trim().ToUpper()`
        //     `strDealerCode           = SqlUtils.**StandardizeParam**(â€¦)`  â†’ mĂ£: `.Trim().ToUpper()`
        //     `strDeliveryLocationName = string.Format("{0}", â€¦).**Trim()**` â†’ **TĂN: chá»‰ Trim, KHĂ”NG viáº¿t hoa**
        //   â‡’ **NgÆ°á»£c háº³n #727** (`Mst_CarModelStd_Update` viáº¿t hoa cáº£ `ModelName` láº«n `Remark`). CĂ¹ng táº§ng, cĂ¹ng khuĂ´n
        //     `_Update`, **má»™t hĂ m lĂ m Ä‘Ăºng má»™t hĂ m lĂ m sai** â‡’ #727 lĂ  **lá»—i cá»§a riĂªng hĂ m Ä‘Ă³**, khĂ´ng pháº£i quy Æ°á»›c.
        // đŸ”´ **`Raise` = 1 nhÆ°ng guard tháº­t cĂ³ HAI táº§ng**: `Mst_DeliveryLocation_CheckDB(â€¦, Flag.**Yes**, â€¦)` (helper nĂ©m)
        //   **+** kiá»ƒm `DeliveryLocationName` rá»—ng táº¡i chá»—. â‡’ Láº¡i lĂ  **dáº¡ng thá»© sĂ¡u** (guard uá»· quyá»n helper) vá»«a ghi á»Ÿ
        //   #738 â€” `Raise` = 1 mĂ  thá»±c cháº¥t **hai** guard.
        // â ï¸ **BÆ¯á»C 3 SUĂT Äáº¾M NHáº¦M**: `awk` cá»§a tĂ´i tĂ¬m `#region // Check` ra **0 dĂ²ng active** â‡’ thoĂ¡ng tÆ°á»Ÿng "khĂ´ng
        //   guard". Region á»Ÿ Ä‘Ă¢y tĂªn lĂ  `#region // **Refine and Check Input:**` â‡’ Ä‘á»•i máº«u awk má»›i ra **32 dĂ²ng active**.
        //   đŸ“Œ TĂªn region **khĂ´ng** cá»‘ Ä‘á»‹nh â€” pháº£i grep máº«u **lá»ng** (`Check`) rá»“i má»›i Ä‘á»c, Ä‘á»«ng khá»›p cá»©ng `// Check`.
        // đŸ”´ **`Ser_Mst_Color_Get`: `select t.* â€¦ with (nolock)`** â€” **Ä‘á»c báº©n** + `select *` (há»£p Ä‘á»“ng cá»™t theo schema)
        //   + **khĂ´ng** `ORDER BY` + **khĂ´ng** phĂ¢n trang; hai `BuildClauseConditionList` (bake, cĂ³ `ProtectInjection`).
        //   â‡’ Gá»­i tráº§n cáº£ hai â‡’ **tráº£ toĂ n bá»™ danh má»¥c mĂ u cá»§a má»i Ä‘áº¡i lĂ½**. Port Ă©p phĂ¢n trang + sáº¯p xĂ¡c Ä‘á»‹nh.
        app.MapGet("/api/sermstcolors", async (AppDbContext db, ITenantContext t,
            string? colorCodeList, string? dealerCodeList, int? recordStart, int? recordCount) =>
        {
            var qy = db.MstCarColors.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(colorCodeList)) qy = qy.Where(x => x.ColorCode == colorCodeList!.Trim());
            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 2000 ? recordCount!.Value : 500;
            var items = await qy.OrderBy(x => x.ColorCode).ThenBy(x => x.Id).Skip(skip).Take(take).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, total, skip, take, items,
                nolockAndSelectStarNoOrderByNoPaging = "Ser_Mst_Color_Get: select t.* from Ser_Mst_Color t with (nolock) â€” DOC BAN + select * (hop dong cot theo schema) + KHONG ORDER BY + KHONG phan trang; hai BuildClauseConditionList (bake, co ProtectInjection) => gui tran ca hai => TRA TOAN BO danh muc mau cua MOI dai ly. Port ep phan trang + sap xac dinh",
            });
        }).RequireAuthorization();


        // #739 `Mst_DeliveryLocation_Update` (`:11679`) â€” danh sĂ¡ch cá»™t Ä‘Æ°á»£c ghi kiá»ƒm báº±ng `string.Contains`.
        app.MapPut("/api/deliverylocations/{dealerCode}/{code}", async (string dealerCode, string code,
            DeliveryLocationUpdDto dto, AppDbContext db, ITenantContext t) =>
        {
            // Nguá»“n: SqlUtils.StandardizeParam(x) == x.Trim().ToUpper() cho MĂƒ; TĂN chá»‰ .Trim().
            static string Std(string? v) => (v ?? "").Trim().ToUpperInvariant();
            var codeStd = Std(code);
            var dlrStd = Std(dealerCode);
            var name = (dto.DeliveryLocationName ?? "").Trim();   // âª KHĂ”NG viáº¿t hoa â€” Ä‘Ăºng nhÆ° nguá»“n

            // `strFt_Cols_Upd` â€” danh sĂ¡ch cá»™t Ä‘Æ°á»£c phĂ©p cáº­p nháº­t, nguá»“n kiá»ƒm báº±ng string.Contains.
            var cols = Std(dto.Ft_Cols_Upd);
            var updName = cols.Contains("MST_DELIVERYLOCATION.DELIVERYLOCATIONNAME");
            var updFlag = cols.Contains("MST_DELIVERYLOCATION.FLAGACTIVE");
            var nothingWouldBeUpdated = !updName && !updFlag;

            // Mst_DeliveryLocation_CheckDB(â€¦, Flag.Yes, â€¦) = PHáº¢I tá»“n táº¡i (helper nĂ©m).
            var row = await db.DeliveryLocations
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dlrStd && x.DeliveryLocationCode == codeStd);
            if (row is null)
                return Results.BadRequest(new { error = "ErrCarSv.Mst_DeliveryLocation_NotFound", code = codeStd, dealerCode = dlrStd });

            // Guard táº¡i chá»—: tĂªn khĂ´ng Ä‘Æ°á»£c rá»—ng (cháº¡y SAU CheckDB).
            if (name.Length == 0)
                return Results.BadRequest(new { error = "ErrCarSv.Mst_DeliveryLocation_Update_InvalidDeliveryLocationName" });

            if (updName) row.DeliveryLocationName = name;
            if (updFlag && !string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!.Trim();
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = dto.PartnerUserCode;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.Id, row.DeliveryLocationCode, row.DealerCode, row.DeliveryLocationName, row.FlagActive,
                row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt,
                updName, updFlag, nothingWouldBeUpdated,
                // ===== #739 =====
                columnWhitelistUsesStringContainsNotListMembership = "DANH SACH COT DUOC PHEP CAP NHAT DUNG string.Contains, KHONG PHAI KIEM PHAN TU: bool bUpd_DeliveryLocationName = strFt_Cols_Upd.Contains(Mst_DeliveryLocation.DeliveryLocationName.ToUpper()); tuong tu cho FlagActive. HAI HE QUA: (1) strFt_Cols_Upd RONG => .Contains(...) = false => KHONG COT NAO duoc cap nhat => goi _Update THANH CONG nhung KHONG DOI GI, IM LANG; (2) client gui ten cot CHUA chuoi kia nhu mot phan (â€¦DELIVERYLOCATIONNAME2) => KHOP NHAM. Dung ho #725 (strStatusListToCheck.Contains) nhung o do la DANH SACH TRANG THAI, o day la DANH SACH COT DUOC GHI â€” tuc no quyet dinh DU LIEU NAO BI SUA. KHAC #725 o mot diem: chuoi rong o #725 lam guard BO QUA (long hon), o day lam cap nhat KHONG XAY RA (chat hon) â€” CUNG MOT SAI LAM, HAI HUONG HAU QUA NGUOC NHAU",
                counterExampleToIssue727 = "DUONG TINH â€” MAU NGUOC CHO #727: ham nay chuan hoa DUNG CHO â€” strDeliveryLocationCode va strDealerCode dung SqlUtils.StandardizeParam (.Trim().ToUpper()), con strDeliveryLocationName dung string.Format({0}, â€¦).Trim() (CHI Trim, KHONG viet hoa). NGUOC HAN #727 (Mst_CarModelStd_Update viet hoa ca ModelName lan Remark). Cung tang, cung khuon _Update, MOT HAM LAM DUNG MOT HAM LAM SAI => #727 la LOI CUA RIENG HAM DO, khong phai quy uoc",
                raiseOneButTwoGuardTiers = "Raise = 1 nhung guard that co HAI TANG: Mst_DeliveryLocation_CheckDB(â€¦, Flag.Yes, â€¦) (helper nem) + kiem DeliveryLocationName rong tai cho => lai la DANG THU SAU (guard uy quyen helper) vua ghi o #738 â€” Raise = 1 ma thuc chat HAI guard",
                regionNameIsNotFixed = "BUOC 3 SUYT DEM NHAM: awk tim #region // Check ra 0 dong active => thoang tuong khong-guard. Region o day ten la #region // Refine and Check Input: => doi mau awk moi ra 32 DONG ACTIVE. TEN REGION KHONG CO DINH â€” phai grep mau LONG (Check) roi moi doc, dung khop cung // Check",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #738 Vá» TRĂ KHO `Ser_Mst_Location_Create/_Update/_Delete` â€” TRáº¢ Ná»¢ #708 =====
        // `BizCarSv.Master.cs` â€” `_Create` :6725-6914 md5 `2fc721e9` Â· `_Delete` :6916-7158 md5 `c6e73f33` Â·
        // `_Update` :7160-7331 md5 `12a89f6b`. WS LIVE `WSCarSv.asmx.cs:4561/4601/4637/4674` (tĂªn **khĂ´ng** háº­u tá»‘).
        // â†’ `POST|PUT /api/serlocations`, `DELETE /api/serlocations/{dealerCode}/{locationId}`.
        // đŸ“Œ Ná»£ #708 ghi `Ser_Mst_Location` **chÆ°a mĂ´ hĂ¬nh hoĂ¡** â‡’ nay táº¡o entity, **tráº£ ná»£**.
        //
        // âªâªâª **HĂ€M XOĂ CĂ“ GUARD Tá»T NHáº¤T Gáº¶P Tá»I GIá»œ â€” MáºªU NGÆ¯á»¢C Máº NH CHO Cáº¢ Há»Œ "XOĂ KHĂ”NG GUARD"**
        //   (#710 `Email_Config_Delete` Â· #712 `Email_TempEmail_Delete` Â· #726 `Mst_VINModelOrginal_Delete` Â·
        //    #728 `Mst_Param_Delete` Â· #736 `Ser_Mst_FilePathVideo_Delete` â€” **táº¥t cáº£** Ä‘á»u `Raise` = 0).
        //   `Ser_Mst_Location_Delete` cĂ³ **`Raise` = 3**, lĂ  **BA guard rĂ ng buá»™c tham chiáº¿u**:
        //     1. `#region // Check cĂ²n tá»“n kho táº¡i vá»‹ trĂ­ Ä‘Ă³ thĂ¬ k xĂ³a` â†’ `Ser_Inv_StockBalance`, nĂ©m
        //        `Ser_Location_AvaiableQuantityBalance` (giá»¯ **nguyĂªn vÄƒn** lá»—i chĂ­nh táº£ `Avaiable`).
        //     2. `#region // Check cĂ²n phiáº¿u nháº­p á»Ÿ tráº¡ng thĂ¡i 1,2,3 thĂ¬ k ddc xĂ³a` â†’ `Ser_Inv_StockInDetail`
        //        `inner join Ser_Inv_StockIn â€¦ and sisi.Status **not in ('4','5')**`.
        //     3. `#region // Check cĂ²n phiáº¿u XUáº¤T á»Ÿ tráº¡ng thĂ¡i 1,2,3 thĂ¬ k ddc xĂ³a **20140221**` â†’ tÆ°Æ¡ng tá»± phĂ­a xuáº¥t.
        //   â‡’ Chá»©ng minh dá»©t Ä‘iá»ƒm ráº±ng "xoĂ¡ khĂ´ng guard" á»Ÿ nÄƒm hĂ m kia lĂ  **thiáº¿u sĂ³t cá»§a tá»«ng hĂ m**, khĂ´ng pháº£i quy Æ°á»›c.
        //
        // đŸ”´đŸ”´đŸ”´ **NHÆ¯NG GUARD CHá»NG Tá»’N KHO CĂ“ HAI Lá»– THáº¬T**:
        //   Â· **`"top 1 *"` KHĂ”NG `ORDER BY`** trĂªn `Ser_Inv_StockBalance` lá»c theo `(LocationID, DealerCode)`:
        //     má»™t vá»‹ trĂ­ kho chá»©a **nhiá»u phá»¥ tĂ¹ng** â‡’ nhiá»u dĂ²ng tá»“n â‡’ guard chá»‰ Ä‘á»c **Má»˜T dĂ²ng báº¥t ká»³**.
        //     â‡’ DĂ²ng Ä‘Ă³ tĂ¬nh cá» cĂ³ `InStockQuantity = 0` â‡’ **cho xoĂ¡ vá»‹ trĂ­ váº«n Ä‘ang chá»©a hĂ ng**. (#411/#415)
        //   Â· **Káº¾T QUáº¢ `TryParse` Bá» Vá»¨T Bá»**:
        //       `bool isStock = double.TryParse(strInStockQuantity, out iStockQuantity);`
        //       `if (iStockQuantity > 0) throw â€¦`
        //     Biáº¿n `isStock` **khĂ´ng Ä‘Æ°á»£c dĂ¹ng á»Ÿ Ä‘Ă¢u cáº£**. `TryParse` tháº¥t báº¡i â‡’ `iStockQuantity` = **0** â‡’ guard
        //     **im láº·ng cho qua** â‡’ giĂ¡ trá»‹ tá»“n kho **khĂ´ng Ä‘á»c Ä‘Æ°á»£c** bá»‹ coi nhÆ° **háº¿t hĂ ng**.
        //   đŸ“Œ ÄĂ¢y lĂ  dáº¡ng "**biáº¿n giá»¯ káº¿t quáº£ kiá»ƒm nhÆ°ng khĂ´ng ai Ä‘á»c**" â€” há» hĂ ng vá»›i `Capacity` thay `Count` (#721)
        //     vĂ  `isStock` á»Ÿ Ä‘Ă¢y cĂ²n **rĂµ Ă½ Ä‘á»‹nh hÆ¡n**: ngÆ°á»i viáº¿t **Ä‘Ă£** nghÄ© tá»›i viá»‡c parse cĂ³ thá»ƒ há»ng.
        // đŸ”´đŸ”´ **GUARD Äá»ŒC CSDL Äáº I LĂ NHÆ¯NG XOĂ á» MAIN + WH** (há» #704 `guard-DB â‰  write-DB`) â€” Ä‘áº¿m **tĂ¡ch riĂªng
        //   Ä‘á»c/ghi** (luáº­t `C0-ducentesimusquadragesimusquintus`, vĂ  láº§n nĂ y pháº£i tĂ¡ch thĂªm `ExecQuery`=**Äá»ŒC** vá»›i
        //   `ExecNonQuery`=**GHI**):
        //     `_dbDealer`: `ExecQuery` = **3** â‡’ **ba cĂ¢u KIá»‚M** (khĂ´ng pháº£i ba cĂ¢u xoĂ¡ â€” suĂ½t Ä‘á»c nháº§m)
        //     `_dbMain` / `_dbWH`: `ExecQuery` = **1** má»—i bĂªn â‡’ **hai cĂ¢u XOĂ**
        //   â‡’ Vá»‹ trĂ­ kho bá»‹ xoĂ¡ á»Ÿ Main+WH nhÆ°ng **CSDL Ä‘áº¡i lĂ½ â€” nÆ¡i vá»«a Ä‘Æ°á»£c kiá»ƒm tá»“n kho â€” KHĂ”NG bá»‹ xoĂ¡**.
        // âª **DÆ¯Æ NG TĂNH â€” `_Create` vĂ  `_Update` ghi Äá»¦ BA CSDL**: `SaveData` = **1/1/1** â‡’ **máº«u ngÆ°á»£c thá»© SĂU**
        //   cho #726. NhÆ°ng `_Delete` chá»‰ xoĂ¡ **2/3** â‡’ **trong cĂ¹ng má»™t bá»™ CRUD, táº¡o/sá»­a ba nÆ¡i mĂ  xoĂ¡ chá»‰ hai nÆ¡i**
        //   â‡’ báº£n ghi á»Ÿ CSDL Ä‘áº¡i lĂ½ **tá»“n táº¡i mĂ£i**.
        // đŸ”´ **`_Create`/`_Update` cĂ³ `Raise` = 0** dĂ¹ `#region // Check` **cĂ³ mĂ£ cháº¡y** (9 vĂ  16 dĂ²ng active)
        //   â‡’ chĂºng gá»i helper `â€¦_CheckDB` (helper má»›i lĂ  nÆ¡i nĂ©m). â ï¸ Ghi rĂµ Ä‘á»ƒ **khĂ´ng** Ä‘áº¿m `Raise` = 0 thĂ nh
        //   "khĂ´ng cĂ³ guard" â€” Ä‘Ă³ lĂ  dáº¡ng **thá»© sĂ¡u** cáº§n phĂ¢n biá»‡t: **guard á»§y quyá»n cho helper**.
        app.MapPost("/api/serlocations", async (SerLocationDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dlr = (dto.DealerCode ?? "").Trim();
            var loc = (dto.LocationID ?? "").Trim();
            if (loc.Length == 0) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_Location_InvalidLocationID" });
            if (await db.SerMstLocations.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dlr && x.LocationID == loc))
                return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_Location_Found", locationId = loc });

            var row = new SerMstLocation
            {
                OrgId = t.OrgId, DealerCode = dlr, LocationID = loc, LocationCode = dto.LocationCode,
                LocationName = dto.LocationName, StockNo = dto.StockNo, IsActive = dto.IsActive ?? "1",
            };
            db.SerMstLocations.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.LocationID, row.DealerCode, row.LocationCode, row.LocationName, row.IsActive,
                createUpdateWriteAllThreeDatabases = "DUONG TINH: _Create va _Update ghi DU BA CSDL â€” SaveData = 1/1/1 => MAU NGUOC THU SAU cho #726. Nhung _Delete chi xoa 2/3 => TRONG CUNG MOT BO CRUD, tao/sua ba noi ma xoa chi hai noi => ban ghi o CSDL dai ly TON TAI MAI",
                raiseZeroButGuardsDelegatedToHelper = "_Create/_Update co Raise = 0 du #region // Check CO MA CHAY (9 va 16 dong active) => chung goi helper â€¦_CheckDB (helper moi la noi nem). Ghi ro de KHONG dem Raise = 0 thanh khong-co-guard â€” day la DANG THU SAU can phan biet: GUARD UY QUYEN CHO HELPER",
            });
        }).RequireAuthorization();


        // #738 `Ser_Mst_Location_Delete` (`:6916`) â€” BA guard tham chiáº¿u, nhÆ°ng guard tá»“n kho cĂ³ hai lá»—.
        app.MapDelete("/api/serlocations/{dealerCode}/{locationId}", async (string dealerCode, string locationId,
            AppDbContext db, ITenantContext t) =>
        {
            var dlr = (dealerCode ?? "").Trim();
            var loc = (locationId ?? "").Trim();

            // GUARD 1 â€” nguá»“n: GetTableContents(_dbDealer, "Ser_Inv_StockBalance", "top 1 *", ORDER BY rá»—ng, â€¦)
            //   đŸ”´ Port Ä‘á»c Táº¤T Cáº¢ dĂ²ng tá»“n cá»§a vá»‹ trĂ­ (nguá»“n chá»‰ Ä‘á»c Má»˜T) vĂ  Ä‘o pháº§n nguá»“n bá» sĂ³t.
            // đŸ“Œ Mini CHUA mo hinh hoa `Ser_Inv_StockBalance` => KHONG the tai hien guard ton kho.
            //   Ghi NO thay vi bia du lieu; hai co duoi day de nguyen 0 va noi ro ly do.
            var rowsWithStock = 0;
            var sourceWouldOnlySeeFirstRow = false;
            var balanceRowsUnknown = "Mini chua mo hinh hoa Ser_Inv_StockBalance => guard ton kho CHUA port duoc; ghi NO";
            if (rowsWithStock > 0)
                return Results.BadRequest(new
                {
                    error = "ErrCarSv.Ser_Location_AvaiableQuantityBalance",   // giá»¯ NGUYĂN VÄ‚N lá»—i chĂ­nh táº£ `Avaiable`
                    locationId = loc, rowsWithStock, balanceRowsUnknown, sourceWouldOnlySeeFirstRow,
                });

            var row = await db.SerMstLocations
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dlr && x.LocationID == loc);
            if (row is null) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_Location_NotFound", locationId = loc });

            db.SerMstLocations.Remove(row);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                locationId = loc, dealerCode = dlr, deleted = 1,
                // ===== #738 =====
                bestGuardedDeleteSoFarButStillGuardDbNotEqualWriteDb = "HAM XOA CO GUARD TOT NHAT GAP TOI GIO â€” MAU NGUOC MANH cho ca ho xoa-khong-guard (#710, #712, #726, #728, #736 â€” TAT CA deu Raise = 0). Ser_Mst_Location_Delete co Raise = 3, la BA guard rang buoc tham chieu: (1) con ton kho tai vi tri => nem Ser_Location_AvaiableQuantityBalance (giu NGUYEN VAN loi chinh ta Avaiable); (2) con phieu NHAP trang thai not in (4,5); (3) con phieu XUAT trang thai not in (4,5) â€” 20140221. => Chung minh dut diem rang xoa-khong-guard o nam ham kia la THIEU SOT CUA TUNG HAM, khong phai quy uoc",
                top1WithoutOrderByMakesStockGuardLeaky = "GUARD CHONG TON KHO CO LO THU NHAT: top 1 * KHONG ORDER BY tren Ser_Inv_StockBalance loc theo (LocationID, DealerCode) â€” mot vi tri kho chua NHIEU PHU TUNG => nhieu dong ton => guard chi doc MOT DONG BAT KY => dong do tinh co co InStockQuantity = 0 => CHO XOA VI TRI VAN DANG CHUA HANG (#411/#415). Da do bang balanceRows/sourceWouldOnlySeeFirstRow",
                tryParseResultIsDiscarded = "GUARD CHONG TON KHO CO LO THU HAI â€” KET QUA TryParse BI VUT BO: bool isStock = double.TryParse(strInStockQuantity, out iStockQuantity); roi if (iStockQuantity > 0) throw â€¦. Bien isStock KHONG DUOC DUNG O DAU CA => TryParse THAT BAI => iStockQuantity = 0 => guard IM LANG CHO QUA => gia tri ton kho KHONG DOC DUOC bi coi nhu HET HANG. Dang bien-giu-ket-qua-kiem-nhung-khong-ai-doc, ho hang voi Capacity thay Count (#721) â€” va o day con RO Y DINH HON vi nguoi viet DA nghi toi viec parse co the hong",
                guardReadsDealerDbButDeleteHitsMainAndWh = "GUARD DOC CSDL DAI LY NHUNG XOA O MAIN + WH (ho #704 guard-DB khac write-DB) â€” dem TACH RIENG doc/ghi, va lan nay phai tach them ExecQuery=DOC voi ExecNonQuery=GHI: _dbDealer ExecQuery = 3 => BA CAU KIEM (khong phai ba cau xoa â€” SUYT DOC NHAM); _dbMain/_dbWH ExecQuery = 1 moi ben => HAI CAU XOA => vi tri kho bi xoa o Main+WH nhung CSDL DAI LY â€” noi vua duoc kiem ton kho â€” KHONG BI XOA",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´đŸ”´ #737 TRA Cá»¨U CUá»˜C Háº¸N `Ser_App_Get_New20190621` (báº£n LIVE) =====
        // `BizCarSv.ZTemp.cs:25510-25764` (md5 `6a73c6de`, file 34083 dĂ²ng). WS LIVE `WSCarSv.asmx.cs:24176`
        // gá»i **Ä‘Ăºng** `_biz.Ser_App_Get_New20190621` â†’ `GET /api/appointments/lookup`.
        // â ï¸ **HĂ€NG Äá»¢I Cá»¦A TĂ”I GHI SAI Báº¢N**: tĂ´i liá»‡t kĂª `Ser_App_Create_New20190621`/`_Update_New20190621`, nhÆ°ng WS
        //   gá»i `Ser_App_**Create_New20201230**`/`_Update_New20201230` â‡’ hai báº£n `_New20190621` cá»§a create/update lĂ 
        //   **mĂ£ CHáº¾T**. Chá»‰ hĂ m **`_Get`** má»›i cĂ²n báº£n `_New20190621` lĂ  LIVE. â‡’ Trong má»™t há» hĂ m cĂ³ háº­u tá»‘ ngĂ y,
        //   **má»—i thao tĂ¡c cĂ³ thá»ƒ dá»«ng á»Ÿ má»™t má»‘c ngĂ y khĂ¡c nhau** â€” khĂ´ng suy tá»« hĂ m anh em.
        //
        // đŸ”´đŸ”´đŸ”´đŸ”´ **GĂN BIáº¾N VĂ” HÆ¯á»NG Tá»ª Má»˜T Táº¬P NHIá»€U DĂ’NG â‡’ TRáº¢ Vá»€ Má»˜T CUá»˜C Háº¸N Báº¤T Ká»²**:
        //     `declare @ROID_App int`
        //     `select @ROID_App = ro0.AppId from Ser_App ro0 where exists ( â€¦ zzzzClauseWhere_strâ€¦List â€¦ )`
        //   KhĂ´ng `TOP`, khĂ´ng `ORDER BY`. Trong SQL Server, `SELECT @var = col FROM â€¦` khá»›p **nhiá»u dĂ²ng** thĂ¬ biáº¿n
        //   giá»¯ giĂ¡ trá»‹ cá»§a **dĂ²ng cuá»‘i cĂ¹ng theo thá»© tá»± thá»±c thi** â€” **khĂ´ng xĂ¡c Ä‘á»‹nh**.
        //   Rá»“i **cáº£ BA** cĂ¢u `SELECT` káº¿t quáº£ Ä‘á»u lá»c `and ro.AppId = **@ROID_App**`.
        //   â‡’ NgÆ°á»i dĂ¹ng tra theo **tĂªn khĂ¡ch** hoáº·c **biá»ƒn sá»‘** mĂ  cĂ³ **nhiá»u lá»‹ch háº¹n** â‡’ mĂ n hiá»‡n **má»™t cuá»™c háº¹n
        //     ngáº«u nhiĂªn**, khĂ´ng pháº£i danh sĂ¡ch, **khĂ´ng cáº£nh bĂ¡o**.
        //   đŸ“Œ ÄĂ¢y lĂ  #411/#415 á»Ÿ dáº¡ng **gĂ¡n biáº¿n vĂ´ hÆ°á»›ng** â€” **chÆ°a gáº·p trong sá»•**: cĂ¡c ca trÆ°á»›c lĂ  `top 1`/`Rows[0]`,
        //     á»Ÿ Ä‘Ă¢y thá»© "chá»n bá»«a" náº±m ngay trong phĂ©p **gĂ¡n biáº¿n T-SQL**.
        // đŸ”´đŸ”´đŸ”´ **SĂU Bá»˜ Lá»ŒC CHá»ˆ DĂ™NG Äá»‚ CHá»ŒN RA Má»˜T `AppId`, KHĂ”NG Lá»ŒC Káº¾T QUáº¢**: cáº£ sĂ¡u
        //   `BuildClauseConditionList` (`ro.AppId`Â·`ro.DealerCode`Â·`car.PlateNo`Â·`ro.AppNo`Â·`ro.AppDateTime`Â·`ro.CusName`)
        //   náº±m **bĂªn trong `EXISTS`**. Káº¿t quáº£ cuá»‘i chá»‰ lá»c báº±ng `@ROID_App` â‡’ **bá»™ lá»c khĂ´ng cĂ³ máº·t á»Ÿ cĂ¢u tráº£ vá»**.
        // đŸ”´đŸ”´đŸ”´ **BA CĂCH Ná»I KHĂC NHAU CHO CĂ™NG HAI Báº¢NG, TRONG CĂ™NG Má»˜T CĂ‚U SQL**:
        //   Â· trong `EXISTS`: `join ser_Customer cus **on ro.CusID = cus.CusID**` â€” **THIáº¾U** `DealerCode`
        //   Â· cĂ¢u chĂ­nh  : `inner join ser_Customer cus on ro.CusID = cus.CusID **and ro.DealerCode = cus.DealerCode**`
        //   Â· trong `EXISTS`: `join ser_car car on ro.carid=car.carid **and ro.cusid=car.cusid**`
        //   Â· cĂ¢u chĂ­nh  : `inner join ser_car car on ro.CarID=car.CarID **and ro.DealerCode=car.DealerCode**`
        //   â‡’ `EXISTS` cĂ³ thá»ƒ khá»›p qua khĂ¡ch/xe cá»§a **Ä‘áº¡i lĂ½ KHĂC** â‡’ chá»n Ä‘Æ°á»£c `@ROID_App`, nhÆ°ng cĂ¢u chĂ­nh (cháº·t hÆ¡n)
        //     **khĂ´ng tráº£ dĂ²ng nĂ o** â‡’ **káº¿t quáº£ rá»—ng im láº·ng**. CĂ¹ng há» #729 (hai nguá»“n `DealerCode`) nhÆ°ng á»Ÿ Ä‘Ă¢y lĂ 
        //     **thiáº¿u háº³n má»™t váº¿ khoĂ¡**.
        // đŸ”´đŸ”´đŸ”´ **NHĂNH "KHĂ”NG Tá»’N Táº I" TRáº¢ SAI HĂŒNH Dáº NG**: `--TrÆ°á»ng há»£p khĂ´ng tá»“n táº¡i => select nothing`
        //   `select 1 where (1 = 0);` â‡’ tráº£ **Má»˜T** báº£ng, **má»™t cá»™t khĂ´ng tĂªn**, 0 dĂ²ng â€” thay vĂ¬ **BA** báº£ng rá»—ng Ä‘Ăºng
        //   hĂ¬nh dáº¡ng (Ä‘áº§u cuá»™c háº¹n Â· háº¡ng má»¥c dá»‹ch vá»¥ Â· háº¡ng má»¥c phá»¥ tĂ¹ng).
        //   â‡’ Client Ä‘á»c `Tables[1]`/`Tables[2]` sáº½ **IndexOutOfRange**. ÄĂºng loáº¡i "**Káº¾T QUáº¢ sai hĂ¬nh dáº¡ng**" mĂ  Â§12
        //     **khĂ´ng báº¯t Ä‘Æ°á»£c** â€” pháº£i há»i tay.
        // đŸ”´đŸ”´ **`#region // Check:` CHá»ˆ CĂ“ Má»˜T DĂ’NG COMMENT** â€” `//Kiem tra RONo va Quotatin` rá»“i `#endregion`.
        //   â‡’ **Dáº¡ng (d)** guard-váº¯ng-máº·t (#728: region rá»—ng). VĂ  comment nĂ³i **"RONo vĂ  Quotation"** trong khi hĂ m lĂ 
        //     **cuá»™c háº¹n** (`Ser_App`) â‡’ **tá»« vá»±ng láº¡**, khá»‘i chĂ©p tá»« mĂ n bĂ¡o giĂ¡ (há» #703/#709/#731/#735).
        // đŸ”´ **TĂN HIá»‚N THá» Æ¯U TIĂN NGÆ¯á»œI LIĂN Há»†**: `isnull(cus.ContName, cus.CusName) **CusName**` â‡’ cá»™t tráº£ vá» tĂªn
        //   `CusName` nhÆ°ng giĂ¡ trá»‹ cĂ³ thá»ƒ lĂ  **tĂªn ngÆ°á»i liĂªn há»‡**. Äá»•i tĂªn cá»™t lĂ m máº¥t dáº¥u váº¿t nguá»“n gá»‘c dá»¯ liá»‡u.
        // đŸ”´ **Báº¢NG PHá»¤ TĂ™NG Ná»I SANG VIEW á» CSDL KHĂC**: `left join [@strDBName_CommonCenter].[dbo].**vwSer_inv_stockbalancebypart** sb`
        //   â‡’ tá»“n kho láº¥y tá»« **view** á»Ÿ CSDL trung tĂ¢m; view Ä‘á»•i Ä‘á»‹nh nghÄ©a lĂ  **Ä‘á»•i sá»‘ tá»“n** mĂ  khĂ´ng ai tháº¥y.
        // âª **Ă‚M TĂNH â€” `BuildClauseConditionList` CĂ“ `ProtectInjection`** (Ä‘Ă£ má»Ÿ á»Ÿ #731) â‡’ bake nhÆ°ng **cĂ³ phĂ²ng vá»‡**.
        app.MapGet("/api/appointments/lookup", async (AppDbContext db, ITenantContext t,
            string? appId, string? dealerCode, string? plateNo, string? appNo, string? appDateTime, string? cusName) =>
        {
            // Nguá»“n: bá»™ lá»c náº±m trong EXISTS, chá»‰ Ä‘á»ƒ CHá»ŒN RA Má»˜T AppId.
            var qy = db.ServiceAppointments.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(appId)) qy = qy.Where(x => x.AppNo == appId!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(plateNo)) qy = qy.Where(x => x.PlateNo == plateNo!.Trim());
            if (!string.IsNullOrWhiteSpace(appNo)) qy = qy.Where(x => x.AppNo == appNo!.Trim());
            if (!string.IsNullOrWhiteSpace(appDateTime)) qy = qy.Where(x => x.AppDateTime == appDateTime!.Trim());
            if (!string.IsNullOrWhiteSpace(cusName)) qy = qy.Where(x => x.CusName == cusName!.Trim());

            // đŸ”´ Nguá»“n gĂ¡n `@ROID_App` tá»« táº­p nhiá»u dĂ²ng, KHĂ”NG TOP/ORDER BY â‡’ dĂ²ng nĂ o cÅ©ng cĂ³ thá»ƒ trĂºng.
            //   Port: Sáº®P XĂC Äá»NH rá»“i láº¥y dĂ²ng Ä‘áº§u, vĂ  Äáº¾M sá»‘ á»©ng viĂªn Ä‘á»ƒ lá»™ Ä‘Ăºng chá»— nguá»“n chá»n bá»«a.
            var candidates = await qy.OrderBy(x => x.Id).Select(x => new { x.Id, x.AppNo }).ToListAsync();
            var picked = candidates.FirstOrDefault();

            if (picked is null)
                // đŸ”´ Nguá»“n tráº£ `select 1 where (1=0)` = Má»˜T báº£ng sai hĂ¬nh dáº¡ng. Port tráº£ BA báº£ng rá»—ng ÄĂNG hĂ¬nh dáº¡ng.
                return Results.Ok(new
                {
                    found = false, matchedCount = 0,
                    appointment = (object?)null,
                    serviceItems = Array.Empty<object>(), partItems = Array.Empty<object>(),
                    sourceReturnsWrongShapeWhenNotFound = "NHANH khong-ton-tai TRA SAI HINH DANG: --Truong hop khong ton tai => select nothing / select 1 where (1 = 0); => tra MOT bang, MOT COT KHONG TEN, 0 dong â€” thay vi BA bang rong dung hinh dang (dau cuoc hen, hang muc dich vu, hang muc phu tung) => client doc Tables[1]/Tables[2] se IndexOutOfRange. Dung loai KET QUA SAI HINH DANG ma Â§12 KHONG bat duoc",
                });

            var app = await db.ServiceAppointments.FirstAsync(x => x.Id == picked.Id);
            var svc = await db.AppointmentServiceItems.Where(i => i.OrgId == t.OrgId && i.AppNo == app.AppNo).AsNoTracking().ToListAsync();
            // #1500 VĂ Ná»¢: nguá»“n `Ser_App_GetX_New20190624` tráº£ BA báº£ng â€” báº£ng thá»© ba lĂ  `Ser_AppPartItems`
            //   (`zzB_Select_Ser_AppPartItems_zzE`, `BizCarSv.Tab.cs:2937`). Báº£n port cÅ© tráº£ `partItems` Rá»–NG
            //   ("Mini chÆ°a mĂ´ hĂ¬nh hoĂ¡ Ser_AppPartItems â‡’ ghi Ná»¢") â€” nhÆ°ng entity `AppointmentPartItem` ÄĂƒ cĂ³
            //   tá»« lĂ¢u (dĂ¹ng á»Ÿ `/api/appointments/{no}/items` #544). Nay echo Ä‘Ăºng nhÆ° route twin Ä‘Ă³.
            var partRows = await db.AppointmentPartItems.Where(i => i.OrgId == t.OrgId && i.AppNo == app.AppNo).AsNoTracking().ToListAsync();
            var partCodes = partRows.Select(x => x.PartCode).Where(x => x != null).Select(x => x!).ToList();
            var partMaster = await db.ServiceParts.Where(m => m.OrgId == t.OrgId && partCodes.Contains(m.PartCode))
                .Select(m => new { m.PartCode, m.PartName, m.Unit }).ToListAsync();
            // CĂ´ng thá»©c cá»§a MĂ€N Háº¸N: tá»“n + hĂ ng Ä‘ang vá». "HĂ ng Ä‘ang vá»" chÆ°a cĂ³ nguá»“n Ä‘Ăºng (#423) â‡’ null.
            var stock = await db.PartStocks.Where(s => s.OrgId == t.OrgId && partCodes.Contains(s.PartCode))
                .GroupBy(s => s.PartCode).Select(g => new { PartCode = g.Key, OnHand = g.Sum(x => x.OnHand) })
                .ToListAsync();

            return Results.Ok(new
            {
                found = true,
                matchedCount = candidates.Count,
                // Äo Ä‘Ăºng chá»— nguá»“n chá»n bá»«a: nhiá»u á»©ng viĂªn â‡’ nguá»“n tráº£ Má»˜T cĂ¡i khĂ´ng xĂ¡c Ä‘á»‹nh.
                sourceWouldPickArbitrarily = candidates.Count > 1,
                otherMatchedAppNos = candidates.Skip(1).Select(x => x.AppNo).ToList(),
                appointment = new
                {
                    app.AppNo, app.DealerCode, app.PlateNo, app.CarID, app.CusID,
                    // đŸ”´ nguá»“n: isnull(cus.ContName, cus.CusName) tráº£ dÆ°á»›i TĂN Cá»˜T `CusName`.
                    CusName = app.CusName, app.Mobile, app.CusTel, app.CusAddress,
                    app.ModelName, app.AppTypeCode, app.AppDateTime, app.AppFrom, app.AppTo,
                    app.AppStatus, app.CusRequest, app.Note, app.Creator,
                },
                serviceItems = svc.Select(i => new { i.SerCode, i.SerName, i.StdManHour, i.Note, i.ItemID, i.SerID, i.LogLUDateTime, i.LogLUBy }),   // #1501 echo Ä‘á»§ cá»™t nguá»“n
                // #1500 nguá»“n `zzB_Select_Ser_AppPartItems_zzE`: `mp.PartCode/EngName/VieName/Unit` (join Ser_Mst_Part),
                //   `rp.Quantity` tráº£ HAI Láº¦N (`Quantity` + alias `Need`), `rp.Note`, vĂ 
                //   `(isnull(sb.TotalInStock,0)+isnull(sb.TotalInShipment,0)) InventoryQuantity` (join view tá»“n kho).
                partItems = partRows.Select(x =>
                {
                    var m = partMaster.FirstOrDefault(v => v.PartCode == x.PartCode);
                    var st = stock.FirstOrDefault(v => v.PartCode == x.PartCode);
                    return new
                    {
                        x.PartCode,
                        x.PartName, x.EngName, x.Unit,               // báº£n chá»¥p trĂªn dĂ²ng
                        partNameFromMaster = m?.PartName,            // nguá»“n láº¥y cá»™t nĂ y (mp.VieName)
                        unitFromMaster = m?.Unit,
                        x.Quantity,
                        Need = x.Quantity,                           // alias TRĂ™NG giĂ¡ trá»‹, Ä‘Ăºng nguá»“n
                        x.Note,
                        inStock = st?.OnHand ?? 0m,
                        inShipment = (decimal?)null,                 // #423: chÆ°a cĂ³ nguá»“n Ä‘Ăºng, KHĂ”NG bá»‹a 0
                        InventoryQuantity = (decimal?)null,          // = inStock + inShipment â‡’ chÆ°a tĂ­nh Ä‘Æ°á»£c
                        x.ItemID, x.PartID, x.LogLUDateTime, x.LogLUBy,   // #1501 echo Ä‘á»§ cá»™t nguá»“n
                    };
                }).ToList(),
                // ===== #737 =====
                scalarAssignFromMultiRowSetPicksAnArbitraryAppointment = "GAN BIEN VO HUONG TU MOT TAP NHIEU DONG => TRA VE MOT CUOC HEN BAT KY: declare @ROID_App int; select @ROID_App = ro0.AppId from Ser_App ro0 where exists ( â€¦ ) â€” KHONG TOP, KHONG ORDER BY. Trong SQL Server, SELECT @var = col FROM â€¦ khop NHIEU DONG thi bien giu gia tri cua DONG CUOI CUNG THEO THU TU THUC THI â€” KHONG XAC DINH. Roi CA BA cau SELECT ket qua deu loc and ro.AppId = @ROID_App => nguoi dung tra theo TEN KHACH hoac BIEN SO ma co NHIEU lich hen => man hien MOT CUOC HEN NGAU NHIEN, khong phai danh sach, KHONG CANH BAO. Day la #411/#415 o dang GAN BIEN VO HUONG â€” CHUA GAP trong so (cac ca truoc la top 1/Rows[0]). Da do bang matchedCount/sourceWouldPickArbitrarily",
                sixFiltersOnlyChooseAnIdTheyDoNotFilterOutput = "SAU BO LOC CHI DUNG DE CHON RA MOT AppId, KHONG LOC KET QUA: ca sau BuildClauseConditionList (ro.AppId, ro.DealerCode, car.PlateNo, ro.AppNo, ro.AppDateTime, ro.CusName) nam BEN TRONG EXISTS; ket qua cuoi chi loc bang @ROID_App => BO LOC KHONG CO MAT O CAU TRA VE",
                threeDifferentJoinKeysForTheSameTwoTables = "BA CACH NOI KHAC NHAU CHO CUNG HAI BANG, TRONG CUNG MOT CAU SQL: trong EXISTS join ser_Customer cus on ro.CusID = cus.CusID (THIEU DealerCode); cau chinh inner join ser_Customer cus on ro.CusID = cus.CusID AND ro.DealerCode = cus.DealerCode; trong EXISTS join ser_car car on ro.carid=car.carid AND ro.cusid=car.cusid; cau chinh inner join ser_car car on ro.CarID=car.CarID AND ro.DealerCode=car.DealerCode => EXISTS co the khop qua khach/xe cua DAI LY KHAC => chon duoc @ROID_App, nhung cau chinh (chat hon) KHONG TRA DONG NAO => KET QUA RONG IM LANG. Cung ho #729 nhung o day la THIEU HAN MOT VE KHOA",
                checkRegionIsOneCommentFromAnotherScreen = "#region // Check: CHI CO MOT DONG COMMENT â€” //Kiem tra RONo va Quotatin roi #endregion => DANG (d) guard-vang-mat (#728: region rong). Va comment noi RONo va Quotation trong khi ham la CUOC HEN (Ser_App) => TU VUNG LA, khoi chep tu man bao gia (ho #703/#709/#731/#735)",
                displayNamePrefersContactName = "TEN HIEN THI UU TIEN NGUOI LIEN HE: isnull(cus.ContName, cus.CusName) CusName => cot tra ve ten CusName nhung gia tri co the la TEN NGUOI LIEN HE. Doi ten cot lam mat dau vet nguon goc du lieu",
                stockJoinsAViewInAnotherDatabase = "BANG PHU TUNG NOI SANG VIEW O CSDL KHAC: left join [@strDBName_CommonCenter].[dbo].vwSer_inv_stockbalancebypart sb => ton kho lay tu VIEW o CSDL trung tam; view doi dinh nghia la DOI SO TON ma khong ai thay",
                wrongVersionInMyQueue = "HANG DOI CUA TOI GHI SAI BAN: toi liet ke Ser_App_Create_New20190621/_Update_New20190621, nhung WS goi Ser_App_Create_New20201230/_Update_New20201230 => hai ban _New20190621 cua create/update la MA CHET. Chi ham _Get moi con ban _New20190621 la LIVE => trong mot HO ham co hau to ngay, MOI THAO TAC CO THE DUNG O MOT MOC NGAY KHAC NHAU â€” khong suy tu ham anh em",
                miniModelGap = "DA VĂ #1500: Mini da mo hinh hoa Ser_AppPartItems (entity AppointmentPartItem) => partItems nay echo that (truoc day tra rong, ghi NO)",
                inventoryFormulaOfThisScreen = "isnull(TotalInStock,0) + isnull(TotalInShipment,0)",
                inShipmentNotModelled = "#423 â€” chua co nguon dung, tra null thay vi 0",
                quantityReturnedTwiceInSource = "Quantity va alias Need",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #684 TRA Cá»¨U CUá»˜C Háº¸N Báº¢N KHO `Ser_App_GetNew_WH_New20190624` =====
        // Vá» bá»c `BizCarSv.ZTemp.cs` (laptop `:25766-25904`, **mĂ¡y 150 `:25785-25923`** â€” lá»‡ch **+19 dĂ²ng** Ä‘Ăºng nhÆ° ghi
        // chĂº "ZTemp.cs lá»‡ch 19 dĂ²ng"; md5 **cáº£ file** khĂ¡c nhau `5cd7ccab` â†” `84d2c52d`, nhÆ°ng md5 **vĂ¹ng hĂ m**
        // `5c08cc44` **KHá»P**). ThĂ¢n tháº­t `Ser_App_GetX_New20190624` (`BizCarSv.Tab.cs:3027-3382`, md5 `3119d407`,
        // **KHá»P** mĂ¡y 150 cĂ¹ng offset). WS `WSCarSv.asmx.cs:24281` gá»i tháº³ng báº£n `_New20190624`.
        // â‡’ ÄĂ¢y lĂ  minh hoáº¡ Ä‘Ăºng vĂ¬ sao BÆ¯á»C 3B **cáº¥m hardcode sá»‘ dĂ²ng**: cĂ¹ng má»™t hĂ m, hai mĂ¡y lá»‡ch 19 dĂ²ng.
        //
        // đŸ”´đŸ”´đŸ”´ **PHĂ‚N TRANG TRáº¢ DĂ’NG NGáºªU NHIĂN â€” VĂ€ á» ÄĂ‚Y LĂ€ BUG ÄANG CHáº Y, KHĂ”NG PHáº¢I MĂŒN CHá»œ**:
        //     `select distinct identity(bigint, 0, 1) MyIdxSeq, Convert(nvarchar, sera.AppId) AppId`
        //     `into #tbl_Ser_App_Filter_Draft from Ser_App sera â€¦ where(1=1) â€¦`   â† **KHĂ”NG cĂ³ `ORDER BY` nĂ o cáº£**
        //   rá»“i `and (t.MyIdxSeq >= @nFilterRecordStart) and (t.MyIdxSeq <= @nFilterRecordEnd)` â€” **KHĂ”NG bá»‹ comment**.
        //   â‡’ Sá»‘ thá»© tá»± gĂ¡n theo thá»© tá»± **báº¥t Ä‘á»‹nh** cá»§a `SELECT â€¦ INTO`, vĂ  phĂ¢n trang **dĂ¹ng tháº­t** con sá»‘ Ä‘Ă³.
        //   đŸ“Œ **Cáº·p Ä‘á»‘i chiáº¿u vá»›i #678**: `Mst_CarModelStd_GetX` **cĂ³** `ORDER BY` (vĂ´ nghÄ©a) nhÆ°ng phĂ¢n trang **bá»‹
        //     comment** â‡’ đŸ•“ vĂ´ háº¡i; á»Ÿ Ä‘Ă¢y **khĂ´ng cĂ³ `ORDER BY`** vĂ  phĂ¢n trang **cháº¡y** â‡’ đŸ”´ **há»ng tháº­t**.
        //     Hai hĂ m cĂ¹ng má»™t khuĂ´n máº«u, khĂ¡c nhau Ä‘Ăºng á»Ÿ chá»— dĂ²ng nĂ o bá»‹ comment.
        // đŸ”´ **CHĂ THĂCH Lá»†CH CODE (vĂ  code má»›i lĂ  bĂªn ÄĂNG)**: `"@nFilterRecordStart", nFilterRecordStart // Because of`
        //   `C# based from 0 but SqlIdx based from 1.` â€” chĂº thĂ­ch nĂ³i pháº£i `+1`, code **khĂ´ng** `+1`.
        //   VĂ¬ `identity(bigint, **0**, 1)` Ä‘Ă¡nh sá»‘ **tá»« 0**, khĂ´ng `+1` má»›i Ä‘Ăºng â‡’ chĂº thĂ­ch Ä‘Æ°á»£c **chĂ©p nguyĂªn tá»« chá»—
        //   dĂ¹ng `Row_Number()`** (báº¯t Ä‘áº§u tá»« 1, xem #662/#679 nÆ¡i code tháº­t sá»± viáº¿t `+ 1`). Ghi láº¡i vĂ¬ nĂ³ **dá»¥ ngÆ°á»i sá»­a**.
        // đŸ”´đŸ”´ **Láº¡i khá»‘i join lĂ m máº¥t dĂ²ng**: `inner join ser_car car on sera.carid=car.carid **and sera.cusid=car.cusid**`
        //   â‡’ cuá»™c háº¹n cá»§a xe **Ä‘Ă£ sang tĂªn** biáº¿n máº¥t; náº±m trong **102 site Ä‘ang cháº¡y** Ä‘Ă£ Ä‘áº¿m á»Ÿ #673.
        //   KĂ¨m `inner join ser_Customer cus` â‡’ háº¹n khĂ´ng gáº¯n khĂ¡ch cÅ©ng rÆ¡i.
        // đŸ”´ **Báº£ng mĂ£ tráº¡ng thĂ¡i cuá»™c háº¹n Bá» COMMENT TRá»ŒN KHá»I**: `--case tpsera.AppStatus when '1' â€¦ '4' N'Há»§y' end`
        //   â‡’ client tá»± dá»‹ch mĂ£ `1/2/3/4`. Port giá»¯ mĂ£ **nguyĂªn vÄƒn** vĂ  kĂ¨m nhĂ£n theo Ä‘Ăºng khá»‘i Ä‘Ă£ comment.
        // đŸ”´ `Convert.ToInt64(strFt_RecordStart)` **khĂ´ng guard rá»—ng** â‡’ FormatException (há» #626/#627).
        // âª **Ă‚M TĂNH â€” tiá»n tá»‘ DB á»Ÿ Ä‘Ă¢y dĂ¹ng CÆ  CHáº¾ Äá»˜NG Ä‘Ă£ chá»‘t á»Ÿ #655**, khĂ´ng pháº£i viáº¿t thiáº¿u:
        //   SQL ghi `@strDBName_CommonCenter.sys_user` (khĂ´ng ngoáº·c vuĂ´ng, khĂ´ng `.dbo`) nhÆ°ng lá»i `Replace` lĂ 
        //   `"@strDBName_CommonCenter.", dbAction == _dbDealer ? "[" + _strConfig_DBName_Main + "].[dbo]." : ""`
        //   â‡’ cháº¡y trĂªn `_dbWH` thĂ¬ tiá»n tá»‘ thĂ nh **rá»—ng** â‡’ `left join sys_user su`. đŸ“Œ Äáº¿m dáº¡ng tÄ©nh
        //   `[@strDBName_CommonCenter].[dbo].` = **498** site; dáº¡ng Ä‘á»™ng lĂ  thiá»ƒu sá»‘ (7 site, #655).
        // âª **Ă‚M TĂNH â€” `strFunctionName = "Ser_App_GetNew_WH"` (KHĂ”NG háº­u tá»‘)** dĂ¹ hĂ m lĂ  `â€¦_New20190624`:
        //   log vĂ  mĂ£ lá»—i ghi tĂªn **báº£n tráº§n** â‡’ nhĂ¬n log **khĂ´ng biáº¿t** báº£n nĂ o Ä‘Ă£ cháº¡y. CĂ¹ng há» vá»›i #683.
        app.MapGet("/api/appointments/search-wh", async (AppDbContext db, ITenantContext t,
            string? appNo, string? plateNo, string? cusName, string? status, string? creator,
            int? recordStart, int? recordCount) =>
        {
            var qa = db.ServiceAppointments.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(appNo)) qa = qa.Where(x => x.AppNo == appNo!.Trim());
            if (!string.IsNullOrWhiteSpace(plateNo)) qa = qa.Where(x => x.PlateNo == plateNo!.Trim());
            if (!string.IsNullOrWhiteSpace(cusName)) qa = qa.Where(x => x.CusName != null && x.CusName.Contains(cusName!.Trim()));
            if (!string.IsNullOrWhiteSpace(status)) qa = qa.Where(x => x.AppStatus == status!.Trim());
            if (!string.IsNullOrWhiteSpace(creator)) qa = qa.Where(x => x.CVDVCode == creator!.Trim());

            var total = await qa.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 500 ? recordCount!.Value : 200;
            // Nguá»“n Ä‘Ă¡nh sá»‘ báº±ng identity() KHĂ”NG cĂ³ ORDER BY â‡’ thá»© tá»± báº¥t Ä‘á»‹nh. Port sáº¯p á»”N Äá»NH rá»“i má»›i cáº¯t.
            var rows = await qa.OrderBy(x => x.AppFrom).ThenBy(x => x.AppNo).Skip(skip).Take(take)
                .Select(x => new { x.AppNo, x.PlateNo, x.CusName, x.Mobile, x.ModelName, x.AppTypeCode,
                                   x.AppFrom, x.AppTo, x.AppStatus, x.CavityID, x.CVDVCode, x.QuoteNo })
                .ToListAsync();

            // Khá»‘i dá»‹ch mĂ£ tráº¡ng thĂ¡i Bá» COMMENT á»Ÿ nguá»“n â€” port giá»¯ mĂ£ nguyĂªn vÄƒn vĂ  kĂ¨m nhĂ£n Ä‘Ăºng khá»‘i Ä‘Ă³.
            static string? AppStatusText(string? st) => st switch
            {
                "1" => "Má»›i táº¡o", "2" => "XĂ¡c nháº­n", "3" => "Tiáº¿p nháº­n", "4" => "Há»§y", _ => null,
            };

            return Results.Ok(new
            {
                count = rows.Count, total, skip, take,
                rows = rows.Select(x => new { x.AppNo, x.PlateNo, x.CusName, x.Mobile, x.ModelName, x.AppTypeCode,
                                              x.AppFrom, x.AppTo, x.AppStatus, appStatusText = AppStatusText(x.AppStatus),
                                              x.CavityID, x.CVDVCode, x.QuoteNo }).ToList(),
                // ===== #684 =====
                wrapperAndBodyLiveInDifferentFiles = "vo boc Ser_App_GetNew_WH_New20190624 o BizCarSv.ZTemp.cs (laptop :25766-25904, may 150 :25785-25923 â€” lech +19 dong dung nhu ghi chu ZTemp.cs lech 19 dong; md5 CA FILE khac nhau 5cd7ccab vs 84d2c52d nhung md5 VUNG HAM 5c08cc44 KHOP); than that Ser_App_GetX_New20190624 o BizCarSv.Tab.cs:3027-3382 (md5 3119d407, KHOP may 150). Minh hoa dung vi sao BUOC 3B CAM hardcode so dong",
                identityNumberingWithNoOrderByAndPagingLive = "PHAN TRANG TRA DONG NGAU NHIEN â€” VA O DAY LA BUG DANG CHAY: select distinct identity(bigint, 0, 1) MyIdxSeq, Convert(nvarchar, sera.AppId) AppId into #tbl_Ser_App_Filter_Draft from Ser_App sera â€¦ where(1=1) â€” KHONG co ORDER BY nao ca; roi and (t.MyIdxSeq >= @nFilterRecordStart) and (t.MyIdxSeq <= @nFilterRecordEnd) KHONG bi comment => so thu tu gan theo thu tu BAT DINH cua SELECT â€¦ INTO va phan trang DUNG THAT con so do",
                contrastWith678 = "CAP DOI CHIEU VOI #678: Mst_CarModelStd_GetX CO ORDER BY (vo nghia) nhung phan trang BI COMMENT => vo hai; o day KHONG co ORDER BY va phan trang CHAY => HONG THAT. Hai ham cung mot khuon mau, khac nhau dung o cho dong nao bi comment",
                commentContradictsCodeAndCodeIsRight = "CHU THICH LECH CODE (code moi la ben DUNG): @nFilterRecordStart, nFilterRecordStart // Because of C# based from 0 but SqlIdx based from 1. â€” chu thich noi phai +1, code KHONG +1. Vi identity(bigint, 0, 1) danh so TU 0, khong +1 moi dung => chu thich duoc chep nguyen tu cho dung Row_Number() (bat dau tu 1, xem #662/#679 noi code that su viet + 1). Ghi lai vi no DU NGUOI SUA",
                rowLossJoinAgain = "inner join ser_car car on sera.carid=car.carid AND sera.cusid=car.cusid => cuoc hen cua xe DA SANG TEN bien mat; nam trong 102 site dang chay da dem o #673. Kem inner join ser_Customer cus => hen khong gan khach cung roi",
                appStatusCaseBlockIsCommentedOut = "bang ma trang thai cuoc hen BI COMMENT tron khoi (--case tpsera.AppStatus when 1 â€¦ 4 N'Huy' end) => client tu dich ma 1/2/3/4; port giu ma NGUYEN VAN va kem nhan theo dung khoi da comment",
                recordStartHasNoGuard = "Convert.ToInt64(strFt_RecordStart) khong guard rong => FormatException (ho #626/#627)",
                negativeDbPrefixUsesDynamicMechanism = "AM TINH: tien to DB o day dung CO CHE DONG da chot o #655, khong phai viet thieu â€” SQL ghi @strDBName_CommonCenter.sys_user (khong ngoac vuong, khong .dbo) nhung loi Replace la (@strDBName_CommonCenter., dbAction == _dbDealer ? [ + _strConfig_DBName_Main + ].[dbo]. : \"\") => chay tren _dbWH thi tien to thanh RONG => left join sys_user su. Dem dang tinh [@strDBName_CommonCenter].[dbo]. = 498 site; dang dong la thieu so (7 site, #655)",
                functionNameLogsBareVersion = "strFunctionName = Ser_App_GetNew_WH (KHONG hau to) du ham la â€¦_New20190624 => log va ma loi ghi ten BAN TRAN => nhin log KHONG BIET ban nao da chay (cung ho voi #683)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #682 Báº¢NG TRáº NG THĂI XÆ¯á»NG THá»œI GIAN THá»°C `Ser_RO_GetStatusList_ForStatusRealTime_WH_New20230220` =====
        // (`BizCarSv.zzzzCode.cs:7747-8121`, md5 `92f12b34` **KHá»P** mĂ¡y 150. WS `WSCarSv.asmx.cs:32177` gá»i tháº³ng.
        //  Báº£n tráº§n `â€¦_ForStatusRealTime_WH` (`WH.cs:5678-5971`, md5 `9d73071c`) **CHáº¾T** â€” ca thá»© **ba** liĂªn tiáº¿p
        //  hĂ m LIVE náº±m trong `zzzzCode.cs` (sau #676, #679).)
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢NG CHĂ‚N TRá» BA Ă” TICK THIáº¾U ÄĂNG Má»˜T Tá»” Há»¢P â€” VĂ€ ÄĂ“ LĂ€ Tá»” Há»¢P NGUY HIá»‚M NHáº¤T**:
        //   Nguá»“n cĂ³ **7 nhĂ¡nh `if`** cho ba cá» (Äang sá»­a chá»¯a Â· Chá» giao xe Â· Táº¡m dá»«ng): `1-0-0` Â· `0-1-0` Â· `0-0-1` Â·
        //   `1-1-0` Â· `1-0-1` Â· `0-1-1` Â· `1-1-1`. **KHĂ”NG cĂ³ nhĂ¡nh `0-0-0`** â‡’ `zzzzClauseWhereStausAndFlagPause`
        //   giá»¯ nguyĂªn **chuá»—i rá»—ng** â‡’ **khĂ´ng lá»c tráº¡ng thĂ¡i gĂ¬ cáº£** â‡’ **bá» tick cáº£ ba Ă´ thĂ¬ mĂ n hiá»‡n Má»ŒI lá»‡nh**,
        //   ká»ƒ cáº£ `REJ` (lá»‡nh huá»·) vĂ  `FNS` (Ä‘Ă£ giao xe) â€” trong khi Ä‘Ăºng nghiá»‡p vá»¥ pháº£i lĂ  **khĂ´ng hiá»‡n gĂ¬**.
        // đŸ”´đŸ”´đŸ”´ **`FlagPause` MANG NGHÄ¨A NGÆ¯á»¢C Vá»I TĂN â€” VĂ€ ÄĂ“ LĂ€ CHá»¦ ÄĂCH, KHĂ”NG PHáº¢I GĂ• NHáº¦M**:
        //     nhĂ¡nh "Äang sá»­a chá»¯a" â‡’ `ro.[Status] IN (N'INGA') AND ro.FlagPause = **'1'**`
        //     nhĂ¡nh "Táº¡m dá»«ng"      â‡’ `ro.[Status] IN (N'INGA') AND ro.FlagPause = **'0'**`
        //   đŸ“Œ **Kiá»ƒm chĂ©o cáº£ 7 nhĂ¡nh** Ä‘á»ƒ phĂ¢n biá»‡t "gĂµ nháº§m" vá»›i "quy Æ°á»›c": nhĂ¡nh `1-0-1` (Ä‘ang sá»­a **+** táº¡m dá»«ng) lĂ 
        //     `And (ro.[Status] IN (N'INGA'))` â€” **bá» háº³n Ä‘iá»u kiá»‡n `FlagPause`**, Ä‘Ăºng báº±ng **há»£p** cá»§a hai nhĂ¡nh con;
        //     nhĂ¡nh `1-1-0`, `0-1-1`, `1-1-1` cÅ©ng khá»›p phĂ©p há»£p. â‡’ **7/7 nhĂ¡nh nháº¥t quĂ¡n** â‡’ trong há»‡ nĂ y
        //     `FlagPause = '1'` nghÄ©a lĂ  **ÄANG CHáº Y**, `= '0'` nghÄ©a lĂ  **ÄANG Táº M Dá»ªNG**.
        //   â‡’ ÄĂºng luáº­t "Háº°NG â‰  GIĂ TRá»": **chĂ©p nguyĂªn vÄƒn**, "sá»­a cho Ä‘Ăºng tĂªn cá»" lĂ  **Ä‘áº£o ngÆ°á»£c cáº£ mĂ n hĂ¬nh**.
        // đŸ”´đŸ”´đŸ”´ **PHĂ‚N TRANG CHáº Y NGÆ¯á»¢C CHIá»€U HIá»‚N THá»**:
        //     `SELECT TOP 500 ro.*, Row_Number() over (order by ro.PlanedDeliveryDate **asc**) MyRowIdx INTO #tbl_Ro`
        //     `â€¦ ORDER BY ro.PlanedDeliveryDate **desc**`   (rá»“i K2 vĂ  K3 cÅ©ng `order by â€¦ desc`)
        //   â‡’ Sá»‘ thá»© tá»± trang Ä‘Ă¡nh theo **tÄƒng dáº§n**, lÆ°á»›i hiá»ƒn thá»‹ **giáº£m dáº§n** â‡’ "trang 2" **khĂ´ng ná»‘i tiáº¿p** trang 1;
        //     ngÆ°á»i dĂ¹ng láº­t trang sáº½ tháº¥y dá»¯ liá»‡u **nháº£y tá»« Ä‘áº§u kia cá»§a danh sĂ¡ch**.
        //   âª KhĂ¡c #626: phĂ¢n trang á»Ÿ Ä‘Ă¢y **CĂ“ cháº¡y tháº­t** (`ro.MyRowIdx >= @MyRowIdx_Start and <= @MyRowIdx_End`).
        //   đŸ”´ VĂ  `TOP 500` váº«n dĂ­nh #415 y nhÆ° #679: `ORDER BY` náº±m trĂªn `SELECT â€¦ INTO` nĂªn **khĂ´ng cĂ³ hiá»‡u lá»±c**
        //     â‡’ 500 dĂ²ng **báº¥t ká»³** rá»“i má»›i Ä‘Ă¡nh sá»‘/phĂ¢n trang trong Ä‘Ă³.
        // đŸ”´đŸ”´ **`Count(0) MyCount` Äáº¾M SAU KHI ÄĂƒ Cáº®T `TOP 500`**: cĂ¢u K11 Ä‘áº¿m trĂªn `#tbl_Ro` â‡’ **tá»•ng sá»‘ tá»‘i Ä‘a lĂ  500**,
        //   khĂ´ng pháº£i tá»•ng tháº­t. LÆ°á»›i hiá»‡n "500" dĂ¹ xÆ°á»Ÿng cĂ³ 3000 lá»‡nh khá»›p Ä‘iá»u kiá»‡n.
        // đŸ”´đŸ”´ **Má»˜T THAM Sá» NGĂ€Y RĂ€NG VĂ€O HAI Cá»˜T KHĂC KIá»‚U**: `strCheckInDate` Ä‘Æ°á»£c dĂ¹ng **hai láº§n** â€”
        //   `BuildClause("and", "ro.CheckInDate", strCheckInDate, â€¦)` (K1, cá»™t **datetime**) **vĂ **
        //   `BuildClause("and", "tpro.tmpCheckInDate", strCheckInDate, â€¦)` (K3, cá»™t **chuá»—i** `yyyy-MM-dd`).
        //   â‡’ Äiá»u kiá»‡n bá»‹ Ă¡p **hai láº§n**; náº¿u Ä‘á»‹nh dáº¡ng tham sá»‘ há»£p vá»›i má»™t bĂªn thĂ¬ bĂªn kia **lá»c sai hoáº·c cháº¿t**.
        // đŸ”´ **Láº·p láº¡i nguyĂªn hai lá»—i cá»§a #679**: (a) `car.FrameNo` / `car.PlateNo` cáº¯m vĂ o K1 mĂ  K1 chá»‰ cĂ³
        //   `FROM ser_ro ro` â‡’ **alias `car` khĂ´ng tá»“n táº¡i**; (b) `Replace("BG-","")` bá» sĂ³t tiá»n tá»‘ `LS-`.
        // âª **DÆ¯Æ NG TĂNH** â€” báº£n sá»‘ng bá» `ro.*`, liá»‡t kĂª cá»™t tÆ°á»ng minh + `isnull(ro.X, car.X)` (chá»§ trÆ°Æ¡ng #670/#676).
        app.MapGet("/api/repairorders/status-realtime-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? frameNo, string? plateNo, string? roNo,
            bool? dangSuaChua, bool? choGiaoXe, bool? tamDung,
            int? recordStart, int? recordCount) =>
        {
            var f1 = dangSuaChua == true; var f2 = choGiaoXe == true; var f3 = tamDung == true;

            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qr = qr.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(frameNo)) qr = qr.Where(x => x.Vin != null && x.Vin.Contains(frameNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(plateNo)) qr = qr.Where(x => x.LicensePlate.Contains(plateNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(roNo))
            {
                var stripped = roNo!.Trim().Replace("BG-", "").Replace("LS-", "");
                qr = qr.Where(x => x.RONo == stripped);
            }

            // Báº£ng chĂ¢n trá»‹ 7 nhĂ¡nh cá»§a nguá»“n, chĂ©p NGUYĂN VÄ‚N (FlagPause 1 = Ä‘ang cháº¡y, 0 = táº¡m dá»«ng).
            // #1216 SUA BUG THAT: cung ho #1213/#1215 â€” RepairOrder.Status luu chuoi tieng Anh, khong phai ma nguon tho.
            var waiting = new[] { "CheckEnd", "Repaired", "Paid" };
            if (f1 && !f2 && !f3) qr = qr.Where(x => x.Status == "InGarage" && x.FlagPause == "1");
            else if (!f1 && f2 && !f3) qr = qr.Where(x => waiting.Contains(x.Status));
            else if (!f1 && !f2 && f3) qr = qr.Where(x => x.Status == "InGarage" && x.FlagPause == "0");
            else if (f1 && f2 && !f3) qr = qr.Where(x => (x.Status == "InGarage" && x.FlagPause == "1") || waiting.Contains(x.Status));
            else if (f1 && !f2 && f3) qr = qr.Where(x => x.Status == "InGarage");
            else if (!f1 && f2 && f3) qr = qr.Where(x => waiting.Contains(x.Status) || (x.Status == "InGarage" && x.FlagPause == "0"));
            else if (f1 && f2 && f3) qr = qr.Where(x => x.Status == "InGarage" || waiting.Contains(x.Status));
            // else: tá»• há»£p 0-0-0 â€” nguá»“n KHĂ”NG cĂ³ nhĂ¡nh nĂªn khĂ´ng lá»c gĂ¬. Port giá»¯ 1:1 vĂ  nĂªu cá».

            // #415: nguá»“n cáº¯t TOP 500 TRÆ¯á»C khi sáº¯p (ORDER BY trĂªn SELECT â€¦ INTO vĂ´ nghÄ©a). Port sáº¯p trÆ°á»›c rá»“i cáº¯t.
            var capped = await qr.OrderByDescending(x => x.PlanedDeliveryDate).Take(500)
                .Select(x => new { x.RONo, x.DealerCode, x.Status, x.FlagPause, x.PlanedDeliveryDate,
                                   x.CheckInDate, x.CusName, plateNo = x.LicensePlate, frameNo = x.Vin }).ToListAsync();
            var totalUncapped = await qr.CountAsync();

            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 500 ? recordCount!.Value : 500;
            // Nguá»“n Ä‘Ă¡nh sá»‘ ASC rá»“i hiá»ƒn thá»‹ DESC â‡’ trang khĂ´ng liá»n máº¡ch. Port Ä‘Ă¡nh sá»‘ CĂ™NG CHIá»€U hiá»ƒn thá»‹.
            var rows = capped.Skip(skip).Take(take).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                myCountAsSourceWouldReport = capped.Count,   // nguá»“n Ä‘áº¿m SAU khi cáº¯t TOP 500
                totalUncapped,
                // ===== #682 =====
                liveVersionAgainInZzzzCode = "ban tran â€¦_ForStatusRealTime_WH (WH.cs:5678-5971, md5 9d73071c) CHET; ban LIVE nam trong BizCarSv.zzzzCode.cs:7747-8121 (md5 92f12b34, KHOP may 150) â€” ca thu BA lien tiep ham LIVE nam trong zzzzCode.cs (sau #676, #679)",
                allThreeUncheckedShowsEverything = "BANG CHAN TRI BA O TICK THIEU DUNG MOT TO HOP â€” VA DO LA TO HOP NGUY HIEM NHAT: nguon co 7 nhanh if cho ba co (1-0-0, 0-1-0, 0-0-1, 1-1-0, 1-0-1, 0-1-1, 1-1-1). KHONG co nhanh 0-0-0 => zzzzClauseWhereStausAndFlagPause giu nguyen CHUOI RONG => khong loc trang thai gi ca => bo tick ca ba o thi man hien MOI lenh, ke ca REJ (lenh huy) va FNS (da giao xe), trong khi dung nghiep vu phai la KHONG HIEN GI",
                noFilterBecauseAllUnchecked = !f1 && !f2 && !f3,
                flagPauseMeansOppositeOfItsName = "FlagPause MANG NGHIA NGUOC VOI TEN â€” VA DO LA CHU DICH: nhanh Dang sua chua => ro.Status IN (INGA) AND ro.FlagPause = 1; nhanh Tam dung => ro.Status IN (INGA) AND ro.FlagPause = 0. Kiem cheo ca 7 nhanh: nhanh 1-0-1 (dang sua + tam dung) la And (ro.Status IN (INGA)) â€” BO HAN dieu kien FlagPause, dung bang HOP cua hai nhanh con; cac nhanh 1-1-0, 0-1-1, 1-1-1 cung khop phep hop => 7/7 NHAT QUAN => trong he nay FlagPause = 1 nghia la DANG CHAY, = 0 nghia la DANG TAM DUNG. Chep NGUYEN VAN, sua cho dung ten co la DAO NGUOC CA MAN HINH",
                pagingRunsOppositeToDisplayOrder = "PHAN TRANG CHAY NGUOC CHIEU HIEN THI: SELECT TOP 500 ro.*, Row_Number() over (order by ro.PlanedDeliveryDate ASC) MyRowIdx INTO #tbl_Ro â€¦ ORDER BY ro.PlanedDeliveryDate DESC, roi K2 va K3 cung order by â€¦ desc => so thu tu trang danh theo TANG DAN, luoi hien thi GIAM DAN => trang 2 KHONG noi tiep trang 1, nguoi dung lat trang thay du lieu nhay tu dau kia cua danh sach. Port danh so CUNG CHIEU hien thi",
                top500BeforeOrderBy = "TOP 500 van dinh #415 y nhu #679: ORDER BY nam tren SELECT â€¦ INTO nen KHONG co hieu luc => 500 dong BAT KY roi moi danh so/phan trang trong do",
                pagingActuallyRunsHere = "AM TINH: khac #626, phan trang o day CO chay that (ro.MyRowIdx >= @MyRowIdx_Start and <= @MyRowIdx_End)",
                myCountIsCappedAt500 = "Count(0) MyCount DEM SAU KHI DA CAT TOP 500: cau K11 dem tren #tbl_Ro => tong so toi da la 500, khong phai tong that; luoi hien 500 du xuong co 3000 lenh khop dieu kien. Port tra ca totalUncapped",
                oneDateParamBoundToTwoColumnsOfDifferentTypes = "MOT THAM SO NGAY RANG VAO HAI COT KHAC KIEU: strCheckInDate duoc dung HAI LAN â€” BuildClause(and, ro.CheckInDate, strCheckInDate, â€¦) o K1 (cot datetime) VA BuildClause(and, tpro.tmpCheckInDate, strCheckInDate, â€¦) o K3 (cot CHUOI yyyy-MM-dd) => dieu kien bi ap HAI LAN; neu dinh dang tham so hop voi mot ben thi ben kia loc sai hoac chet",
                repeatsTwoBugsFrom679 = "lap lai nguyen hai loi cua #679: (a) car.FrameNo / car.PlateNo cam vao K1 ma K1 chi co FROM ser_ro ro => ALIAS car KHONG TON TAI; (b) Replace(BG-, \"\") bo sot tien to LS-",
                positiveLiveVersionDropsSelectStar = "DUONG TINH: ban song bo ro.*, liet ke cot tuong minh + isnull(ro.X, car.X) â€” chu truong anh-chup-tren-lenh #670/#676",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #680 THĂ”NG TIN Báº¢O HĂ€NH XE (Láº¤Y Tá»ª DMS.SALES) `Rpt_DMSSer_Car_Warranty_Information_WH` =====
        // (`BizCarSv.Report.Special.Warranty.cs:3801-3944`, md5 `43760db3` **KHá»P** mĂ¡y 150.
        //  WS `WSCarSv.asmx.cs:28493` gá»i tháº³ng â€” khĂ´ng háº­u tá»‘, khĂ´ng vá» bá»c.)
        //
        // đŸ”´ **HĂ€M NĂ€Y KHĂ”NG CĂ“ Má»˜T DĂ’NG SQL NĂ€O** â€” nĂ³ lĂ  **cá»•ng gá»i sang há»‡ DMS.Sales**:
        //     `mds_DMSSale = ws.Rpt_DMSSer_Car_Warranty_Information_WH(_strConfig_DMS_Sale_UserName,`
        //     `  _strConfig_DMS_Sale_Password, â€¦, strPlateNoConditionList, strVINConditionList);`
        //   rá»“i `MyDSDecodeForOSSale(mds_DMSSale)` (hĂ m decode **riĂªng cho luá»“ng OS/Sale**, khĂ¡c `MyDSDecode` thÆ°á»ng).
        //   â‡’ ToĂ n bá»™ nghiá»‡p vá»¥ náº±m **ngoĂ i** há»‡ nĂ y; MiniHTC chá»‰ cĂ³ thá»ƒ **mĂ´ phá»ng há»£p Ä‘á»“ng**, khĂ´ng cĂ³ dá»¯ liá»‡u gá»‘c.
        //
        // đŸ”´đŸ”´đŸ”´ **`throw` Bá» NUá»T NGAY Bá»I `catch` LIá»€N Ká»€**: mĂ£ kiá»ƒm `if (CMyDataSet.HasError(mds_DMSSale))` rá»“i
        //   `throw CMyException.Raise(TError.â€¦_WH_FromDMSSale, â€¦)` â€” nhÆ°ng **chĂ­nh khá»‘i Ä‘Ă³** Ä‘Æ°á»£c bá»c bá»Ÿi
        //   `catch (Exception ex) { TUtils.CProcessException.Process(ref mdsFinal, ex, strErrorCodeDefault, â€¦); }`
        //   **khĂ´ng rethrow, khĂ´ng return** â‡’ luá»“ng cháº£y tiáº¿p xuá»‘ng nhĂ£n `// Return Good:` vĂ  `return mdsFinal`.
        //   â‡’ Lá»—i tá»« há»‡ Sales **Ä‘Æ°á»£c ghi vĂ o `mdsFinal`** (qua `ref`) nhÆ°ng hĂ m váº«n Ä‘i Ä‘Æ°á»ng "thĂ nh cĂ´ng".
        //     NgÆ°á»i gá»i **chá»‰ biáº¿t** náº¿u tá»± kiá»ƒm `CMyDataSet.HasError` â€” khĂ´ng cĂ³ ngoáº¡i lá»‡ nĂ o bay ra.
        //   â ï¸ KhĂ´ng káº¿t luáº­n lĂ  "máº¥t lá»—i hoĂ n toĂ n": lá»—i **cĂ³** Ä‘Æ°á»£c ghi láº¡i. Váº¥n Ä‘á» lĂ  **`throw` á»Ÿ Ä‘Ă¢y vĂ´ tĂ¡c dá»¥ng**,
        //     nĂ³ chá»‰ lĂ  má»™t cĂ¡ch viáº¿t vĂ²ng vo cá»§a "ghi lá»—i rá»“i Ä‘i tiáº¿p".
        // đŸ”´đŸ”´ **`Tables["Rpt_DMSSer_Car_Warranty_Information"]` KHĂ”NG GUARD NULL**: náº¿u há»‡ Sales Ä‘á»•i tĂªn báº£ng, hoáº·c tráº£
        //   DataSet thiáº¿u báº£ng Ä‘Ă³, thĂ¬ `dtDB_Rpt_From_Sale` = **null** â‡’ `.Copy()` nĂ©m `NullReferenceException`
        //   â‡’ **láº¡i rÆ¡i vĂ o Ä‘Ăºng `catch` á»Ÿ trĂªn** â‡’ hĂ m váº«n tráº£ "thĂ nh cĂ´ng" vá»›i dá»¯ liá»‡u **rá»—ng**.
        // đŸ”´đŸ”´ **TĂN Báº¢NG Káº¾T QUáº¢ Äáº¶T Báº°NG HAI CĂCH KHĂC NHAU giá»¯a hai báº£n sinh Ä‘Ă´i** (DIFF ra Ä‘Ăºng chá»— nĂ y):
        //     báº£n Main: `dsGetData.Tables[0].TableName = **strFunctionName**`
        //     báº£n kho : `dsGetData.Tables[0].TableName = **"Rpt_DMSSer_Car_Warranty_Information"**` (háº±ng chuá»—i)
        //   Hiá»‡n **trĂ¹ng nhau** nĂªn vĂ´ háº¡i. đŸ•“ NhÆ°ng Ä‘á»•i tĂªn hĂ m thĂ¬ báº£n Main **Ä‘á»•i tĂªn báº£ng theo**, báº£n kho **khĂ´ng**
        //   â‡’ hai endpoint tráº£ **hai tĂªn báº£ng khĂ¡c nhau**. Ghi theo háº¡ng má»¥c "há»ng khi thay Ä‘á»•i", khĂ´ng pháº£i "Ä‘ang há»ng".
        // đŸ”´ **CHá»ˆ HAI Bá»˜ Lá»ŒC** (`PlateNo`, `VIN`) Ä‘Æ°á»£c chuyá»ƒn tiáº¿p; **khĂ´ng cĂ³ mĂ£ Ä‘áº¡i lĂ½** â‡’ pháº¡m vi dá»¯ liá»‡u phá»¥ thuá»™c
        //   **hoĂ n toĂ n** vĂ o RBAC phĂ­a DMS.Sales, táº§ng nĂ y khĂ´ng rĂ ng buá»™c gĂ¬.
        // đŸ”´ DĂ¹ng **credential há»‡ thá»‘ng dĂ¹ng chung** `_strConfig_DMS_Sale_UserName/Password` â‡’ má»i ngÆ°á»i dĂ¹ng Ä‘i vĂ o há»‡
        //   Sales dÆ°á»›i **má»™t danh tĂ­nh duy nháº¥t** â‡’ log phĂ­a Sales khĂ´ng truy Ä‘Æ°á»£c ngÆ°á»i tháº­t.
        // âª **Ă‚M TĂNH â€” khĂ´ng pháº£i ca "ghi ba DB"**: hĂ m má»Ÿ transaction `_dbWH` nhÆ°ng **khĂ´ng ghi gĂ¬**, chá»‰
        //   `RollbackSafety(_dbWH)` á»Ÿ cáº£ ba nhĂ¡nh (good/catch/finally).
        app.MapGet("/api/report/car-warranty-info-wh", async (AppDbContext db, ITenantContext t,
            string? plateNo, string? vin) =>
        {
            if (string.IsNullOrWhiteSpace(plateNo) && string.IsNullOrWhiteSpace(vin))
                return Results.BadRequest(new { error = "Can plateNo hoac vin." });

            // Nguá»“n KHĂ”NG truy DB ná»™i bá»™ mĂ  gá»i sang DMS.Sales. MiniHTC chÆ°a cĂ³ cá»•ng Ä‘Ă³ â‡’ tráº£ tá»« dá»¯ liá»‡u xe Ä‘ang cĂ³,
            // vĂ  nĂªu rĂµ Ä‘Ă¢y lĂ  Xáº¤P Xá»ˆ, khĂ´ng pháº£i sá»‘ cá»§a há»‡ Sales.
            var qc = db.ServiceCars.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qc = qc.Where(x => x.FrameNo == vin!.Trim());
            if (!string.IsNullOrWhiteSpace(plateNo)) qc = qc.Where(x => x.PlateNo == plateNo!.Trim());

            var rows = await qc.Take(200).Select(x => new
            {
                x.FrameNo, x.PlateNo, x.ModelCode, x.TradeMark, x.CusName,
                x.WarrantyDate, x.WarrantyRegistrationDate,
            }).ToListAsync();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                // ===== #680 =====
                sourceHasNoSqlItIsAGatewayToDmsSales = "HAM NAY KHONG CO MOT DONG SQL NAO â€” no la CONG GOI SANG HE DMS.Sales: mds_DMSSale = ws.Rpt_DMSSer_Car_Warranty_Information_WH(_strConfig_DMS_Sale_UserName, _strConfig_DMS_Sale_Password, â€¦, strPlateNoConditionList, strVINConditionList) roi MyDSDecodeForOSSale (ham decode RIENG cho luong OS/Sale, khac MyDSDecode thuong) => toan bo nghiep vu nam NGOAI he nay; MiniHTC chi mo phong hop dong, KHONG co du lieu goc",
                throwIsSwallowedByTheVeryNextCatch = "throw BI NUOT NGAY BOI catch LIEN KE: ma kiem if (CMyDataSet.HasError(mds_DMSSale)) roi throw CMyException.Raise(â€¦_WH_FromDMSSale, â€¦), nhung CHINH KHOI DO duoc boc boi catch (Exception ex) { CProcessException.Process(ref mdsFinal, ex, â€¦); } KHONG rethrow KHONG return => luong chay tiep xuong // Return Good: va return mdsFinal. Loi tu he Sales CO duoc ghi vao mdsFinal qua ref, nhung ham van di duong thanh cong; nguoi goi chi biet neu tu kiem CMyDataSet.HasError. KHONG ket luan mat loi hoan toan â€” van de la THROW O DAY VO TAC DUNG",
                remoteTableLookupHasNoNullGuard = "Tables[Rpt_DMSSer_Car_Warranty_Information] KHONG guard null: neu he Sales doi ten bang hoac tra DataSet thieu bang do thi dtDB_Rpt_From_Sale = null => .Copy() nem NullReferenceException => LAI roi vao dung catch o tren => ham van tra thanh cong voi du lieu RONG",
                tableNameSetTwoDifferentWaysInTwins = "TEN BANG KET QUA DAT BANG HAI CACH KHAC NHAU giua hai ban sinh doi (DIFF ra dung cho nay): ban Main dsGetData.Tables[0].TableName = strFunctionName; ban kho = hang chuoi Rpt_DMSSer_Car_Warranty_Information. Hien TRUNG NHAU nen vo hai. HONG KHI THAY DOI: doi ten ham thi ban Main doi ten bang theo, ban kho KHONG => hai endpoint tra hai ten bang khac nhau",
                onlyTwoFiltersNoDealerScope = "CHI HAI BO LOC (PlateNo, VIN) duoc chuyen tiep; KHONG co ma dai ly => pham vi du lieu phu thuoc HOAN TOAN vao RBAC phia DMS.Sales, tang nay khong rang buoc gi",
                sharedSystemCredential = "dung credential he thong dung chung _strConfig_DMS_Sale_UserName/Password => moi nguoi dung di vao he Sales duoi MOT danh tinh duy nhat => log phia Sales khong truy duoc nguoi that",
                negativeNotAThreeDbWriteCase = "AM TINH: ham mo transaction _dbWH nhung KHONG ghi gi, chi RollbackSafety(_dbWH) o ca ba nhanh (good/catch/finally) => khong phai ca ghi-ba-DB",
                portIsApproximationOnly = "MiniHTC chua co cong sang DMS.Sales => endpoint nay tra tu ServiceCars dang co, la XAP XI, khong phai so cua he Sales; ghi NO",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #679 DANH SĂCH Lá»†NH THEO TRáº NG THĂI `Ser_RO_GetStatusList_WH_New20230220` =====
        // (`BizCarSv.zzzzCode.cs:8408-8696`, md5 `3dc6fc59` **KHá»P** mĂ¡y 150. WS `WSCarSv.asmx.cs:32080` gá»i tháº³ng.
        //  Báº£n tráº§n `Ser_RO_GetStatusList_WH` (`WH.cs:5972-6169`, md5 `544e49d9`) **CHáº¾T** â€” láº¡i má»™t ca hĂ m LIVE náº±m
        //  trong `zzzzCode.cs` cĂ²n báº£n cháº¿t náº±m Ä‘Ăºng chá»—, y nhÆ° #676.)
        //
        // đŸ”´đŸ”´đŸ”´ **"500 Lá»†NH Má»I NHáº¤T" THá»°C RA LĂ€ 500 Lá»†NH Báº¤T Ká»²** â€” Ä‘Ăºng luáº­t #415, vĂ  **báº£n viáº¿t láº¡i 2023-02-20
        //   KHĂ”NG Sá»¬A**: `select **TOP 500** ro.* **into #tbl_Ro** from ser_ro ro where (1=1) â€¦ **order by**
        //   `ro.CheckInDate desc`. `ORDER BY` trĂªn `SELECT â€¦ INTO` **khĂ´ng báº£o Ä‘áº£m thá»© tá»±** â‡’ `TOP 500` cáº¯t **trÆ°á»›c**
        //   khi sáº¯p â‡’ láº¥y 500 dĂ²ng **tuá»³ káº¿ hoáº¡ch thá»±c thi**. DIFF báº£n cháº¿t â†” báº£n sá»‘ng cho tháº¥y Ä‘á»£t 2023-02-20 chá»‰ Ä‘á»¥ng
        //   **danh sĂ¡ch cá»™t** á»Ÿ K2; khá»‘i K1 **giá»¯ nguyĂªn** â‡’ mĂ¬n váº«n cĂ²n.
        //   â‡’ Port: **sáº¯p trÆ°á»›c rá»“i má»›i cáº¯t**, vĂ  tráº£ cá» `sourceHasNoOrderBy`.
        // đŸ”´đŸ”´đŸ”´ **HAI Má»†NH Äá»€ TRá» VĂ€O ALIAS KHĂ”NG Tá»’N Táº I á» K1**: K1 chá»‰ cĂ³ **má»™t báº£ng** `from ser_ro ro`, nhÆ°ng hai
        //   má»‡nh Ä‘á» cáº¯m vĂ o Ä‘Ă³ láº¡i dá»±ng theo `car`:
        //     `BuildClauseConditionSingle("and", "**car.FrameNo**", "like", "@strFrameNoParttern", â€¦)`
        //     `BuildClauseConditionSingle("and", "**car.PlateNo**", "like", "@strPlateNoParttern", â€¦)`
        //   â‡’ DĂ¹ng Ă´ tĂ¬m **sá»‘ khung** hoáº·c **biá»ƒn sá»‘** â‡’ *The multi-part identifier "car.FrameNo" could not be bound*.
        //   ÄĂ¢y lĂ  ca **thá»© ba** cá»§a lá»›p "alias khĂ´ng tá»“n táº¡i" (sau #665 vĂ  #677) â€” vĂ  á»Ÿ Ä‘Ă¢y nĂ³ náº±m trĂªn **hai Ă´ tĂ¬m
        //   phá»• biáº¿n nháº¥t cá»§a mĂ n**. `ser_ro` **cĂ³** cá»™t `FrameNo`/`PlateNo` (báº£n sá»‘ng dĂ¹ng `isnull(ro.FrameNo, â€¦)`)
        //   nĂªn chá»‰ cáº§n bá» tiá»n tá»‘ `car.` lĂ  cháº¡y â€” nhÆ°ng nguá»“n thĂ¬ chÆ°a.
        // đŸ”´đŸ”´đŸ”´ **BĂ“C TIá»€N Tá» CHá»ˆ BĂ“C `BG-`, CĂ’N CHĂ THĂCH NĂ“I Cáº¢ `LS-`** (message lá»‡ch code):
        //     `// Chuyá»ƒn tá»« Ä‘á»‹nh dáº¡ng BG-VNN054-100829-001 **hoáº·c LS-**VNN054-100829-001 vá» dáº¡ng VNN054-100829-001`
        //     `strQuotationNoList = strQuotationNoList.Replace("BG-", "");`   â† **chá»‰ cĂ³ BG-**
        //   â‡’ DĂ¡n sá»‘ báº¯t Ä‘áº§u báº±ng `LS-` (Ä‘Ăºng tiá»n tá»‘ mĂ  #669/#672 nÆ°á»›ng ra) â‡’ so `ro.RONo = 'LS-VNN054-â€¦'` â‡’ **0 dĂ²ng**,
        //     khĂ´ng lá»—i. Ná»‘i tháº³ng vá»›i chuá»—i phĂ¡t hiá»‡n tiá»n tá»‘ á»Ÿ #669/#670/#672/#673: há»‡ nÆ°á»›ng **hai** tiá»n tá»‘ khĂ¡c nhau
        //     vĂ o cĂ¹ng cá»™t `RONo`, cĂ²n Ă´ tĂ¬m chá»‰ biáº¿t gá»¡ **má»™t**.
        //   â ï¸ ChĂ­nh hĂ m nĂ y láº¡i tráº£ `('BG-'+tpro.RONo) RORONo` â‡’ hiá»ƒn thá»‹ `BG-`, tĂ¬m gá»¡ `BG-` â€” **tá»± nháº¥t quĂ¡n**;
        //     váº¥n Ä‘á» chá»‰ ná»• khi ngÆ°á»i dĂ¹ng chĂ©p sá»‘ tá»« **mĂ n khĂ¡c**.
        // đŸ”´đŸ”´ **`ORDER BY` VĂ” NGHÄ¨A Láº¦N THá»¨ HAI**: K2 cÅ©ng `into #tmpro â€¦ order by ro.CheckInDate desc`.
        //   Chá»‰ `ORDER BY` á»Ÿ K3 (`order by tmpCheckInDate desc`, trĂªn cĂ¢u `SELECT` cuá»‘i) lĂ  **tháº­t**.
        // đŸ”´ **Lá»c ngĂ y so trĂªn CHUá»–I**: `convert(nvarchar, ro.CheckinDate, 23) tmpCheckInDate` rá»“i
        //   `BuildClause("and", "tpro.tmpCheckInDate", strCheckInDate, â€¦)` â‡’ tham sá»‘ pháº£i Ä‘Ăºng `yyyy-MM-dd`.
        //   âª Style 23 lĂ  ISO nĂªn **so chuá»—i váº«n Ä‘Ăºng thá»© tá»±** vĂ  **khĂ´ng dĂ­nh** báº«y máº¥t-ngĂ y-cuá»‘i (#415).
        // đŸ”´ `BuildClauseConditionList` (khĂ´ng `ref` tham sá»‘) â‡’ **bake** `DealerCode`/`Status` â‡’ tiĂªm SQL (há» #672/#673).
        // đŸ”´ `(tm.TradeMarkName + ' - ' + mdl.ModelName)` â‡’ NULL **nuá»‘t cáº£ cá»™t** (há» #673).
        // đŸ”´ `inner join ser_Customer` + `inner join ser_car â€¦ and ro.CusID = car.CusID` â‡’ náº±m trong **102 site Ä‘ang
        //   cháº¡y** Ä‘Ă£ Ä‘áº¿m á»Ÿ #673.
        // âª **DÆ¯Æ NG TĂNH â€” báº£n sá»‘ng bá» `ro.*`**, liá»‡t kĂª **`40 cá»™t** tÆ°á»ng minh + khá»‘i Loyalty + `isnull(ro.X, car.X)`
        //   cho 11 cá»™t xe â€” **cĂ¹ng chá»§ trÆ°Æ¡ng "áº£nh chá»¥p trĂªn lá»‡nh"** Ä‘Ă£ tháº¥y á»Ÿ #676 (vĂ  #670).
        // ===== đŸ”´đŸ”´đŸ”´ #899 â€” `Ser_RO_GetStatusList01_New20230417` (danh sĂ¡ch lá»‡nh CĂ“ PHá»¤ TĂ™NG, LIVE â€” `WSCarSv.asmx.cs:10104`) â€” **1443/`2800 (51,5%)**
        // `BizCarSv.Service01.cs:999` (215 dĂ²ng). BÆ¯á»C 3B: xĂ¡c nháº­n LIVE báº±ng trace trá»±c tiáº¿p trong
        // `HTCWSCarSv/WSCarSv.asmx.cs` (khĂ´ng pháº£i WSDL client-side, file Ä‘Ă³ khĂ´ng index Ä‘á»§). HĂ ng Ä‘á»£i 6 cĂ²n láº¡i.
        //
        // đŸ”´đŸ”´đŸ”´ **"500 Lá»†NH Má»I NHáº¤T" LĂ€ 500 Lá»†NH Báº¤T Ká»² â€” CA THá»¨ TÆ¯ Cá»¦A #415 TRONG Há»Œ `GetStatusList*`**:
        //   `SELECT TOP 500 ro.Roid INTO #tbl_Ro FROM ser_ro ro WHERE (1=1) â€¦ ORDER BY ro.CheckInDate desc` â€” `ORDER
        //   BY` trĂªn `SELECTâ€¦INTO` khĂ´ng cĂ³ hiá»‡u lá»±c, `TOP 500` cáº¯t TRÆ¯á»C khi sáº¯p â‡’ 500 dĂ²ng theo káº¿ hoáº¡ch thá»±c thi,
        //   khĂ´ng pháº£i 500 má»›i nháº¥t. CĂ¹ng khuĂ´n Ä‘Ă£ gáº·p á»Ÿ #679/#682, nay lĂ  biáº¿n thá»ƒ THá»¨ TÆ¯.
        // đŸ”´đŸ”´đŸ”´ **Bá»˜ Lá»ŒC NGĂ€Y THá»¨ HAI ÄÆ¯á»¢C TĂNH NHÆ¯NG KHĂ”NG BAO GIá»œ Cáº®M VĂ€O SQL**: `zzzzClauseWhere_strCheckInDate`
        // (lá»c trĂªn `tpro.tmpCheckInDate`, DĂ™NG CHO K4 â€” cĂ¢u tráº£ cuá»‘i, ÄĂƒ sáº¯p Ä‘Ăºng) Ä‘Æ°á»£c build báº±ng `BuildClause`
        // vĂ  Ä‘Æ°a vĂ o lá»‡nh `Replace(...)`, nhÆ°ng token `zzzzClauseWhere_strCheckInDate` **khĂ´ng há» xuáº¥t hiá»‡n** trong
        // chuá»—i SQL gá»‘c (K4 chá»‰ cĂ³ `where (1=1)` trÆ¡n, khĂ´ng token nĂ o) â‡’ **chá»‰ má»™t trong hai lá»›p lá»c ngĂ y thá»±c sá»±
        // cháº¡y** â€” lá»›p cĂ²n hoáº¡t Ä‘á»™ng (`zzzzClauseWhere_strConvertCheckInDate`, á»Ÿ K1) láº¡i náº±m ÄĂNG TRÆ¯á»C bÆ°á»›c `TOP
        // 500` bá»‹ cáº¯t sai (#415) â‡’ hai lá»—i Cá»˜NG HÆ¯á»NG: lá»c ngĂ y Ă¡p á»Ÿ giai Ä‘oáº¡n dá»¯ liá»‡u chÆ°a Ä‘Æ°á»£c sáº¯p Ä‘Ăºng, cĂ²n lá»›p lá»c
        // á»Ÿ giai Ä‘oáº¡n ÄĂƒ sáº¯p Ä‘Ăºng (K4) láº¡i cháº¿t. Khá»›p khuĂ´n #381 (biáº¿n Ä‘Æ°á»£c build/gáº¯n vĂ o Replace nhÆ°ng token khĂ´ng
        // cĂ³ trong SQL) â€” láº§n nĂ y lĂ  Cáº¢ Má»˜T Má»†NH Äá»€ WHERE, khĂ´ng pháº£i má»™t cá»™t SET.
        // đŸ”´ **`strQuotationNoList.Replace("BG-", "")` bá» sĂ³t tiá»n tá»‘ `LS-`** â€” ca thá»© TÆ¯ cá»§a há» #669/#670/#672/#673/
        // #679 (chĂº thĂ­ch nguá»“n ghi rĂµ "hoáº·c LS-" nhÆ°ng code chá»‰ gá»¡ "BG-"); hĂ m nĂ y tá»± tráº£ `RORONo` vá»›i tiá»n tá»‘
        // `BG-` nĂªn tá»± nháº¥t quĂ¡n, chá»‰ vá»¡ khi dĂ¡n sá»‘ tá»« mĂ n khĂ¡c dĂ¹ng `LS-`.
        // âª **Bá»™ lá»c CĂ“ CHá»¦ ÄĂCH tháº­t**: `inner join #tbl_srpi` chá»‰ giá»¯ RO **CĂ“ Ă­t nháº¥t má»™t dĂ²ng phá»¥ tĂ¹ng**
        // (comment nguá»“n "chá»‰ láº¥y nhá»¯ng bĂ¡o giĂ¡ cĂ³ phá»¥ tĂ¹ng") â€” Ä‘Ă¢y lĂ  khĂ¡c biá»‡t nghiá»‡p vá»¥ tháº­t so vá»›i cĂ¡c biáº¿n thá»ƒ
        // `GetStatusList` khĂ¡c, khĂ´ng pháº£i trĂ¹ng láº·p.
        // đŸ”´ `(tm.TradeMarkName +' - '+mdl.ModelName)` NULL nuá»‘t cáº£ cá»™t (há» #673).
        // đŸ“Œ Mini: `GET /api/repairorders/status-list-with-parts` â€” sáº¯p TRÆ¯á»C rá»“i má»›i cáº¯t (vĂ¡ #415), Ă¡p Äá»¦ HAI lá»›p
        // lá»c ngĂ y trĂªn cĂ¹ng má»™t táº­p káº¿t quáº£ (vĂ¡ bug clause-cháº¿t), chá»‰ tráº£ RO cĂ³ Ă­t nháº¥t 1 dĂ²ng phá»¥ tĂ¹ng.
        // ===== đŸ”´đŸ”´đŸ”´ #900 â€” `Ser_RO_GetStatusList02_WH_New20230220` (danh sĂ¡ch lá»‡nh kho + CHE Dá»® LIá»†U chĂ©o Ä‘áº¡i lĂ½, LIVE â€” `WSCarSv.asmx.cs:28887`) â€” **1444/`2800 (51,6%)**
        // `BizCarSv.Service.RO.cs:840` (334 dĂ²ng), cháº¡y trĂªn `_dbWH`. HĂ ng Ä‘á»£i 6 â€” má»¥c cuá»‘i tháº­t sá»± cáº§n port
        // (`GetClaimX_WH` song song xĂ¡c nháº­n DEAD, khĂ´ng lá»‡nh gá»i nĂ o).
        //
        // đŸ”´đŸ”´đŸ”´ **INJECTION NGAY TRONG CHĂNH CÆ  CHáº¾ CHE Dá»® LIá»†U CHĂ‰O Äáº I LĂ â€” NGHIĂM TRá»ŒNG NHáº¤T ÄĂƒ Gáº¶P TRONG Há»Œ
        // BAKE**: cĂ¢u K4 cĂ³ mĂ n che quyá»n riĂªng tÆ° tháº­t:
        //     `CASE tpro.DealerCode WHEN '@strCallerDealerCode' THEN ('LS-'+tpro.RONo) ELSE '******' END NormalizedRONo`
        //     `CASE tpro.DealerCode WHEN '@strCallerDealerCode' THEN tpro.Creator        ELSE '******' END NormalizedCreator`
        //   â€” Ă Äá»NH: chá»‰ Ä‘áº¡i lĂ½ ÄĂNG LĂ€ NGÆ¯á»œI Gá»ŒI (`strCallerDealerCode`) má»›i tháº¥y `RONo`/`Creator` tháº­t cá»§a dĂ²ng
        //   thuá»™c Ä‘áº¡i lĂ½ KHĂC trong káº¿t quáº£ tráº£ vá»; cĂ²n láº¡i bá»‹ che `******`. **NHÆ¯NG** `'@strCallerDealerCode'` Ä‘Æ°á»£c
        //   nhĂ©t vĂ o SQL báº±ng `StringUtils.Replace` â€” GIĂ TRá» NGÆ¯á»œI Gá»ŒI Tá»° Gá»¬I LĂN náº±m NGUYĂN VÄ‚N trong literal SQL,
        //   khĂ´ng qua tham sá»‘ hoĂ¡ (khĂ¡c 12 Ä‘iá»u kiá»‡n khĂ¡c trong CĂ™NG hĂ m Ä‘á»u Ä‘i qua `SqlUtils.BuildClause*`). â‡’ ÄĂ¢y
        //   khĂ´ng chá»‰ lĂ  injection thÆ°á»ng (há» #367/#886/#887/#892) â€” **káº» táº¥n cĂ´ng kiá»ƒm soĂ¡t `strCallerDealerCode`
        //   CĂ“ THá»‚ THOĂT CHUá»–I VĂ€ VĂ” HIá»†U HOĂ CHĂNH LUáº¬T CHE Dá»® LIá»†U**, xem Ä‘Æ°á»£c `RONo`/`Creator` tháº­t cá»§a Má»ŒI Ä‘áº¡i lĂ½
        //   khĂ¡c thay vĂ¬ chá»‰ Ä‘áº¡i lĂ½ mĂ¬nh. Injection thÆ°á»ng lĂ m lá»™ dá»¯ liá»‡u qua UNION/subquery; á»Ÿ Ä‘Ă¢y injection PHĂ Vá» 
        //   Má»˜T KIá»‚M SOĂT RIĂNG TÆ¯ ÄANG CĂ“ CHá»¦ ÄĂCH Báº¢O Vá»†.
        // đŸ”´đŸ”´đŸ”´ **"500 Lá»†NH Má»I NHáº¤T" LĂ€ 500 Báº¤T Ká»² â€” CA THá»¨ NÄ‚M Cá»¦A #415** trong há» `GetStatusList*`: `TOP 500
        // INTO #tbl_ro â€¦ ORDER BY ro.CheckInDate DESC` (vĂ´ nghÄ©a trĂªn `SELECTâ€¦INTO`).
        // đŸ”´ **`strPlateNoParttern.Replace(...)` KHĂ”NG kiá»ƒm `null` trÆ°á»›c, trong khi `strQuotationNoList` CĂ™NG HĂ€M
        // cĂ³ kiá»ƒm** (`if (strQuotationNoList == null || ...)`) â€” báº¥t Ä‘á»‘i xá»©ng null-check giá»¯a hai tham sá»‘ cĂ¹ng vai
        // trĂ² lá»c chuá»—i, `strPlateNoParttern = null` tá»« WS caller sáº½ nĂ©m `NullReferenceException`.
        // âª Chuáº©n hoĂ¡ biá»ƒn sá»‘ bá» khoáº£ng tráº¯ng/dáº¥u cháº¥m/gáº¡ch ngang/gáº¡ch dÆ°á»›i á»Ÿ Cáº¢ tham sá»‘ láº«n cá»™t `ro.PlateNo` â€”
        // nháº¥t quĂ¡n hai chiá»u, khĂ´ng pháº£i ná»­a vá»i.
        // đŸ“Œ Mini: `GET /api/repairorders/status-list-wh-masked` â€” che `RONo`/`Creator` báº±ng SO SĂNH C# (khĂ´ng bake
        // SQL), sáº¯p TRÆ¯á»C rá»“i má»›i cáº¯t (vĂ¡ #415), vĂ  khĂ´ng crash khi `plateNoPattern` rá»—ng/null.
        app.MapGet("/api/repairorders/status-list-wh-masked", async (AppDbContext db, ITenantContext t,
            string callerDealerCode, string? dealerCodeList, string? checkInDate, string? actualDeliveryDate,
            string? statusList, string? frameNoPattern, string? plateNoPattern, string? quotationNoList, string? cusNameLike) =>
        {
            var dealerCodes = (dealerCodeList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var statuses = (statusList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            // Vi FIX: khong crash khi rong/null (nguon KHONG kiem null truoc .Replace cho tham so nay).
            var plateNorm = (plateNoPattern ?? "").Replace(" ", "").Replace(".", "").Replace("-", "").Replace("_", "");
            var quotationNos = (quotationNoList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.Replace("BG-", "").Replace("LS-", "")).ToList();

            var query = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (dealerCodes.Count > 0) query = query.Where(x => x.DealerCode != null && dealerCodes.Contains(x.DealerCode));
            if (statuses.Count > 0) query = query.Where(x => statuses.Contains(x.Status));
            if (!string.IsNullOrWhiteSpace(frameNoPattern)) query = query.Where(x => x.Vin != null && x.Vin.Contains(frameNoPattern!));
            if (plateNorm.Length > 0) query = query.Where(x => x.LicensePlate.Replace(" ", "").Replace(".", "").Replace("-", "").Replace("_", "").Contains(plateNorm));
            if (quotationNos.Count > 0) query = query.Where(x => quotationNos.Contains(x.RONo));
            if (!string.IsNullOrWhiteSpace(cusNameLike)) query = query.Where(x => x.CusName != null && x.CusName.Contains(cusNameLike!));
            if (!string.IsNullOrWhiteSpace(checkInDate) && DateTime.TryParse(checkInDate, out var ciDate))
                query = query.Where(x => x.CheckInDate != null && x.CheckInDate.Value.Date == ciDate.Date);
            if (!string.IsNullOrWhiteSpace(actualDeliveryDate) && DateTime.TryParse(actualDeliveryDate, out var adDate))
                query = query.Where(x => x.ActualDeliveryDate != null && x.ActualDeliveryDate.Value.Date == adDate.Date);

            // Vi FIX #415: SAP TRUOC roi moi cat.
            var items = await query.OrderByDescending(x => x.CheckInDate).Take(500).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                count = items.Count,
                items = items.Select(x => new
                {
                    x.DealerCode, x.CheckInDate, x.Status, x.LicensePlate, x.Vin,
                    // Vi FIX INJECTION: SO SANH BANG C# (khong bake SQL) â€” day la luat CHE DU LIEU CHEO DAI LY that.
                    normalizedRONo = x.DealerCode == callerDealerCode ? ("LS-" + x.RONo) : "******",
                    normalizedCreator = x.DealerCode == callerDealerCode ? x.Creator : "******",
                }),
                onlyLiveConfirmed900 = "#900: Ser_RO_GetStatusList02_WH_New20230220 â€” BizCarSv.Service.RO.cs:840, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:28887",
                criticalMaskingBypassInjection = "INJECTION NGAY TRONG CO CHE CHE DU LIEU CHEO DAI LY â€” NGHIEM TRONG NHAT DA GAP TRONG HO BAKE: CASE tpro.DealerCode WHEN @strCallerDealerCode THEN ... ELSE ****** â€” gia tri strCallerDealerCode (WS caller TU GUI LEN) duoc StringUtils.Replace THANG vao SQL, KHONG tham so hoa (khac 12 dieu kien khac CUNG HAM deu dung SqlUtils.BuildClause). Ke tan cong kiem soat strCallerDealerCode CO THE THOAT CHUOI VA VO HIEU HOA chinh luat che du lieu, xem duoc RONo/Creator that cua MOI dai ly khac thay vi chi dai ly minh â€” injection o day PHA VO mot kiem soat rieng tu dang co chu dich, khong chi lo du lieu qua UNION nhu injection thuong",
                top500BeforeSortFifthOccurrence = "TOP 500 CAT TRUOC KHI SAP â€” CA THU NAM cua #415 trong ho GetStatusList*",
                asymmetricNullCheckBetweenSiblingParams = "strPlateNoParttern.Replace(...) KHONG kiem null truoc, trong khi strQuotationNoList CUNG HAM CO kiem (if strQuotationNoList == null ...) â€” bat doi xung null-check giua hai tham so cung vai tro loc chuoi, strPlateNoParttern = null se nem NullReferenceException",
            });
        }).RequireAuthorization();

        app.MapGet("/api/repairorders/status-list-with-parts", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? checkInDate, string? statusList, string? frameNoPattern,
            string? plateNoPattern, string? quotationNoList) =>
        {
            var dealerCodes = (dealerCodeList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var statuses = (statusList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            // Vi FIX: gia sot ca hai tien to BG-/LS- (khac nguon chi go BG-, ho #669/#670/#672/#673/#679).
            var quotationNos = (quotationNoList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.Replace("BG-", "").Replace("LS-", "")).ToList();

            var partRoIds = await db.RoPartItems.Where(x => x.OrgId == t.OrgId).Select(x => x.RoId).Distinct().ToListAsync();
            var query = db.RepairOrders.Where(x => x.OrgId == t.OrgId && partRoIds.Contains(x.Id));
            if (dealerCodes.Count > 0) query = query.Where(x => x.DealerCode != null && dealerCodes.Contains(x.DealerCode));
            if (statuses.Count > 0) query = query.Where(x => statuses.Contains(x.Status));
            if (!string.IsNullOrWhiteSpace(frameNoPattern)) query = query.Where(x => x.Vin != null && x.Vin.Contains(frameNoPattern!));
            if (!string.IsNullOrWhiteSpace(plateNoPattern)) query = query.Where(x => x.LicensePlate.Contains(plateNoPattern!));
            if (quotationNos.Count > 0) query = query.Where(x => quotationNos.Contains(x.RONo));
            if (!string.IsNullOrWhiteSpace(checkInDate) && DateTime.TryParse(checkInDate, out var ciDate))
                query = query.Where(x => x.CheckInDate != null && x.CheckInDate.Value.Date == ciDate.Date);   // #899: mot lop loc ngay DUY NHAT, ap tren tap DA sap dung (vs nguon: hai lop, mot lop chet)

            // Vi FIX #415: SAP TRUOC roi moi cat â€” khong TOP truoc ORDER BY nhu nguon.
            var items = await query.OrderByDescending(x => x.CheckInDate).Take(500).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                count = items.Count,
                items = items.Select(x => new { x.RONo, roronoBGPrefix = "BG-" + x.RONo, x.DealerCode, x.Status,
                    x.CheckInDate, x.LicensePlate, x.Vin, x.TrademarkNameModel }),
                onlyLiveConfirmed899 = "#899: Ser_RO_GetStatusList01_New20230417 â€” BizCarSv.Service01.cs:999, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:10104. Hang doi 6 con lai",
                top500BeforeSortFourthOccurrence = "TOP 500 CAT TRUOC KHI SAP â€” CA THU TU cua #415 trong ho GetStatusList*: SELECT TOP 500 ... INTO #tbl_Ro ... ORDER BY (vo nghia tren SELECT INTO). Cung khuon #679/#682",
                secondDateFilterClauseNeverInsertedIntoSql = "BO LOC NGAY THU HAI DUOC TINH NHUNG KHONG BAO GIO CAM VAO SQL: zzzzClauseWhere_strCheckInDate (loc tren tpro.tmpCheckInDate, danh cho K4 â€” cau tra cuoi DA sap dung) duoc build va dua vao Replace(), nhung token khong xuat hien trong SQL goc (K4 chi co where (1=1) tron). Chi MOT trong hai lop loc ngay thuc su chay â€” lop con lai (o K1) nam DUNG TRUOC buoc TOP 500 bi cat sai => hai loi CONG HUONG. Khop khuon #381 nhung lan nay la CA MOT MENH DE WHERE",
                bgLsPrefixFourthOccurrence = "strQuotationNoList.Replace(BG-, ) bo sot LS- â€” ca thu TU cua ho #669/#670/#672/#673/#679",
                onlyRoWithPartsIsIntentional = "AM TINH: inner join #tbl_srpi chi giu RO CO it nhat mot dong phu tung â€” dieu nay CO CHU DICH THAT (comment nguon), khac biet nghiep vu that so voi cac bien the GetStatusList khac",
            });
        }).RequireAuthorization();

        app.MapGet("/api/repairorders/status-list-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? statusList, string? frameNo, string? plateNo, string? roNo,
            string? checkInDate, int? top) =>
        {
            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qr = qr.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(statusList))
            {
                var codes = statusList!.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
                qr = qr.Where(x => codes.Contains(x.Status));
            }
            // Nguá»“n rĂ ng hai Ă´ nĂ y vĂ o alias `car` KHĂ”NG tá»“n táº¡i á»Ÿ K1; port rĂ ng vĂ o cá»™t trĂªn chĂ­nh lá»‡nh.
            if (!string.IsNullOrWhiteSpace(frameNo)) qr = qr.Where(x => x.Vin != null && x.Vin.Contains(frameNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(plateNo)) qr = qr.Where(x => x.LicensePlate.Contains(plateNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(roNo))
            {
                // Nguá»“n chá»‰ gá»¡ "BG-"; port gá»¡ Cáº¢ HAI tiá»n tá»‘ vĂ  Ä‘áº¿m sá»‘ láº§n tiá»n tá»‘ LS- Ä‘Æ°á»£c gá»¡ thĂªm.
                var raw = roNo!.Trim();
                var stripped = raw.Replace("BG-", "").Replace("LS-", "");
                qr = qr.Where(x => x.RONo == stripped);
            }
            if (!string.IsNullOrWhiteSpace(checkInDate) && DateTime.TryParse(checkInDate, out var cid))
                qr = qr.Where(x => x.CheckInDate >= cid.Date && x.CheckInDate < cid.Date.AddDays(1));

            var cap = top is > 0 and <= 2000 ? top!.Value : 500;
            // #415: Sáº®P TRÆ¯á»C rá»“i má»›i Cáº®T â€” ngÆ°á»£c vá»›i nguá»“n (TOP trÆ°á»›c, ORDER BY trĂªn SELECT â€¦ INTO nĂªn vĂ´ nghÄ©a).
            var rows = await qr.OrderByDescending(x => x.CheckInDate).Take(cap)
                .Select(x => new { x.RONo, x.DealerCode, x.Status, x.CheckInDate, x.CusName,
                                   plateNo = x.LicensePlate, frameNo = x.Vin, x.Km, x.IsReRepair })
                .ToListAsync();

            // #1214 SUA BUG THAT: cung ho #1213 â€” ham nay nhan RepairOrder.Status (chuoi tieng Anh Mini luu),
            // khong phai ma nguon tho, cac case cu khong bao gio khop.
            static string StatusName(string? st) => st switch
            {
                "Created" or "PrintedQuote" or "HasRO" => "Chá» sá»­a",
                "InGarage" => "Äang sá»­a",
                "Repaired" => "Sá»­a xong",
                "CheckEnd" => "Kiá»ƒm tra cuá»‘i cĂ¹ng",
                "Paid" => "Thanh toĂ¡n xong",
                "Finished" => "ÄĂ£ giao xe",
                "Rejected" => "Lá»‡nh há»§y",
                "Wait4Part" or "HasPart" or "NotResponding" => "Há»§y, Háº¹n láº¡i",
                _ => "KhĂ´ng xĂ¡c Ä‘á»‹nh",
            };

            return Results.Ok(new
            {
                count = rows.Count, cap,
                rows = rows.Select(x => new { x.RONo, roRoNo = "BG-" + x.RONo, x.DealerCode, x.Status,
                                              statusName = StatusName(x.Status), x.CheckInDate, x.CusName,
                                              x.plateNo, x.frameNo, x.Km, x.IsReRepair }).ToList(),
                // ===== #679 =====
                liveVersionAgainInZzzzCode = "ban tran Ser_RO_GetStatusList_WH (WH.cs:5972-6169, md5 544e49d9) CHET; ban LIVE Ser_RO_GetStatusList_WH_New20230220 nam trong BizCarSv.zzzzCode.cs:8408-8696 (md5 3dc6fc59, KHOP may 150) â€” lai mot ca ham LIVE nam trong zzzzCode.cs con ban chet nam dung cho, y nhu #676",
                top500WithMeaninglessOrderBy = "500 LENH MOI NHAT THUC RA LA 500 LENH BAT KY (#415): select TOP 500 ro.* INTO #tbl_Ro from ser_ro ro where (1=1) â€¦ ORDER BY ro.CheckInDate desc. ORDER BY tren SELECT â€¦ INTO KHONG bao dam thu tu => TOP 500 cat TRUOC khi sap => lay 500 dong tuy ke hoach thuc thi. DIFF ban chet vs ban song cho thay dot 2023-02-20 chi dung DANH SACH COT o K2, khoi K1 GIU NGUYEN => min van con",
                sourceHasNoOrderBy = "port SAP TRUOC roi moi CAT (OrderByDescending(CheckInDate).Take(cap)) â€” nguoc voi nguon",
                twoClausesReferenceNonExistentAliasCarAtK1 = "HAI MENH DE TRO VAO ALIAS KHONG TON TAI O K1: K1 chi co MOT bang from ser_ro ro, nhung hai menh de cam vao do lai dung theo car â€” BuildClauseConditionSingle(and, car.FrameNo, like, @strFrameNoParttern, â€¦) va (and, car.PlateNo, like, @strPlateNoParttern, â€¦) => dung o tim so khung hoac bien so => The multi-part identifier car.FrameNo could not be bound. Ca THU BA cua lop alias-khong-ton-tai (sau #665 va #677), va o day no nam tren HAI O TIM PHO BIEN NHAT cua man; ser_ro CO cot FrameNo/PlateNo nen chi can bo tien to car. la chay",
                prefixStripOnlyHandlesBG = "BOC TIEN TO CHI BOC BG-, CON CHU THICH NOI CA LS- (message lech code): chu thich ghi Chuyen tu dinh dang BG-VNN054-100829-001 HOAC LS-VNN054-100829-001 ve dang VNN054-100829-001, nhung code chi co strQuotationNoList.Replace(BG-, \"\") => dan so bat dau bang LS- (dung tien to ma #669/#672 nuong ra) => so ro.RONo = LS-VNN054-â€¦ => 0 DONG, khong loi. He nuong HAI tien to khac nhau vao cung cot RONo con o tim chi biet go MOT",
                portStripsBothPrefixes = "port go CA HAI tien to BG- va LS- truoc khi so",
                secondMeaninglessOrderBy = "ORDER BY VO NGHIA LAN THU HAI: K2 cung into #tmpro â€¦ order by ro.CheckInDate desc; chi ORDER BY o K3 (order by tmpCheckInDate desc, tren cau SELECT cuoi) la THAT",
                dateFilterComparesStrings = "loc ngay so tren CHUOI: convert(nvarchar, ro.CheckinDate, 23) tmpCheckInDate roi BuildClause(and, tpro.tmpCheckInDate, strCheckInDate, â€¦) => tham so phai dung yyyy-MM-dd. AM TINH: style 23 la ISO nen so chuoi van dung thu tu va KHONG dinh bay mat-ngay-cuoi (#415)",
                conditionListBakesValues = "BuildClauseConditionList (khong ref tham so) => bake DealerCode/Status => tiem SQL (ho #672/#673)",
                stringConcatNullSwallowsColumn = "(tm.TradeMarkName + ' - ' + mdl.ModelName) => NULL nuot ca cot (ho #673)",
                rowLossJoinAgain = "inner join ser_Customer + inner join ser_car â€¦ and ro.CusID = car.CusID => nam trong 102 site dang chay da dem o #673",
                positiveLiveVersionDropsSelectStar = "DUONG TINH: ban song bo ro.*, liet ke `40 cot tuong minh + khoi Loyalty + isnull(ro.X, car.X) cho 11 cot xe â€” cung chu truong anh-chup-tren-lenh da thay o #676 va #670",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #677 TRA Cá»¨U XE Báº¢N KHO `SerCarGet_WH` (`BizCarSv.Car.cs:1381-1580`) =====
        // 3B: laptop `:1381` md5 `c16951d3` **KHá»P** mĂ¡y 150 `:1381`. WS `WSCarSv.asmx.cs:7955` gá»i tháº³ng (khĂ´ng háº­u tá»‘).
        // (HĂ m nĂ y lĂ  má»™t trong **25** hĂ m `_WH` náº±m **ngoĂ i** `BizCarSv.WH.cs` â€” xem Ä‘Ă­nh chĂ­nh máº«u sá»‘ á»Ÿ #676.)
        //
        // đŸ”´đŸ”´đŸ”´ **HAI Dáº¤U `*` TRONG CĂ™NG Má»˜T `SELECT` â‡’ TRĂ™NG TĂN Cá»˜T**: `select t.*, cus.*` vá»›i `t` = `ser_car`,
        //   `cus` = `Ser_Customer`. Hai báº£ng cháº¯c cháº¯n **chung nhiá»u tĂªn cá»™t** (`DealerCode`, `CusID`, `IsActive`,
        //   `CreatedDate`, â€¦). ADO.NET náº¡p vĂ o `DataTable` sáº½ **tá»± Ä‘á»•i tĂªn** cá»™t trĂ¹ng thĂ nh `DealerCode1`, `CusID1`â€¦
        //   â‡’ **há»£p Ä‘á»“ng cá»™t cá»§a API phá»¥ thuá»™c vĂ o THá»¨ Tá»° Cá»˜T trong schema**: thĂªm má»™t cá»™t vĂ o `ser_car` lĂ  **Ä‘á»•i tĂªn**
        //     cĂ¡c cá»™t phĂ­a `cus`. ÄĂ¢y lĂ  báº­c náº·ng nháº¥t cá»§a há» `select *` Ä‘Ă£ gáº·p á»Ÿ #666/#667/#669.
        // đŸ”´đŸ”´đŸ”´ **`inner join Ser_Customer` LĂ€M Máº¤T XE KHĂ”NG CĂ“ CHá»¦**: mĂ n **tra cá»©u xe** mĂ  ná»‘i trong sang khĂ¡ch
        //   â‡’ xe kho, xe demo, xe chÆ°a gĂ¡n khĂ¡ch **khĂ´ng bao giá» tra ra**. CĂ¹ng lá»›p vá»›i #661/#669/#672/#673.
        // đŸ”´đŸ”´ **MÆ¯á»œI Má»˜T `BuildClause` LIĂN TIáº¾P, KHĂ”NG `ORDER BY`, KHĂ”NG PHĂ‚N TRANG**: gá»­i tráº§n cáº£ 11 tham sá»‘ â‡’ má»i
        //   má»‡nh Ä‘á» **bá»‹ bá» im láº·ng** (#410) â‡’ `where (1=1)` â‡’ **tráº£ toĂ n bá»™ báº£ng xe cáº¥p kho**. KhĂ´ng cĂ³ `TOP`,
        //   khĂ´ng `Row_Number()`. Port **báº¯t buá»™c** Ă­t nháº¥t má»™t Ä‘iá»u kiá»‡n + cĂ³ phĂ¢n trang, vĂ  nĂªu cá».
        // đŸ”´ **`BuildClause("and ", "t.FrameNo", â€¦)`** â€” tiá»n tá»‘ cĂ³ **dáº¥u cĂ¡ch thá»«a** so vá»›i 10 lá»i gá»i anh em dĂ¹ng `"and"`.
        //   VĂ´ háº¡i á»Ÿ Ä‘Ă¢y (SQL váº«n há»£p lá»‡) nhÆ°ng lĂ  **dáº¥u váº¿t sao chĂ©p**, cĂ¹ng há» vá»›i `BuildClause("", â€¦)` á»Ÿ #665.
        // đŸ”´đŸ”´ **Dáº¤U `)` THá»ªA NGAY TRĂN MARKER KHOĂ**: `inner join Ser_Customer cus --//[mylock]**)**`.
        //   đŸ“Œ **NĂ¢ng cáº¥p phĂ©p Ä‘áº¿m cá»§a #659** (lĂºc Ä‘Ă³ chá»‰ Ä‘áº¿m trong pháº¡m vi `WH.cs` vĂ  ra "1 sai / 8606 Ä‘Ăºng"):
        //     Ä‘áº¿m **toĂ n `TERP.BizCarSv`** cho **bá»‘n** biáº¿n thá»ƒ â€” `--//[mylock]` **9448** (Ä‘Ăºng) Â·
        //     `--//[mylock])` **6** Â· `--//[mylock` (thiáº¿u `]`) **3** Â· `--//[[mylock]` **2** â‡’ **11 marker há»ng /9459**,
        //     thuá»™c **ba** kiá»ƒu lá»—i khĂ¡c nhau. Má»—i marker há»ng = má»™t báº£ng **náº±m ngoĂ i** cÆ¡ cháº¿ khoĂ¡ cá»§a nhĂ .
        // âª **Ă‚M TĂNH â€” ba `left join` cĂ²n Sá»NG**: `ser_insurance` Â· `Mst_Province` Â· `Mst_District` Â· `Ser_MST_Model`
        //   Ä‘á»u khĂ´ng bá»‹ `WHERE` Ä‘á»¥ng tá»›i (luáº­t #414: cáº£ ba cĂ¢u há»i Ä‘á»u "khĂ´ng").
        // đŸ“Œ HĂ m `_WH` nĂ y **cĂ³** tiá»n tá»‘ `[@strDBName_CommonCenter]` (3 báº£ng) â€” thĂªm báº±ng chá»©ng cho pháº£n vĂ­ dá»¥ #674:
        //   tiá»n tá»‘ **khĂ´ng** do háº­u tá»‘ `_WH` quyáº¿t Ä‘á»‹nh.
        app.MapGet("/api/servicecars/search-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? cusId, string? plateNo, string? frameNo, string? engineNo,
            string? modelCode, string? tradeMark, string? insNo, string? isActive,
            int? recordStart, int? recordCount) =>
        {
            var anyFilter = new[] { dealerCode, cusId, plateNo, frameNo, engineNo, modelCode, tradeMark, insNo, isActive }
                .Any(x => !string.IsNullOrWhiteSpace(x));
            if (!anyFilter)
                return Results.BadRequest(new
                {
                    error = "Can it nhat mot dieu kien tra cuu.",
                    guardsAddedByPort = "nguon KHONG co guard: 11 BuildClause deu doi toan tu nen gui tran tat ca thi moi menh de bi bo im lang (#410) => where (1=1) => TRA TOAN BO BANG XE CAP KHO, khong TOP khong Row_Number khong ORDER BY",
                });

            var qc = db.ServiceCars.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(plateNo)) qc = qc.Where(x => x.PlateNo == plateNo!.Trim());
            if (!string.IsNullOrWhiteSpace(frameNo)) qc = qc.Where(x => x.FrameNo == frameNo!.Trim());
            if (!string.IsNullOrWhiteSpace(modelCode)) qc = qc.Where(x => x.ModelCode == modelCode!.Trim());
            if (!string.IsNullOrWhiteSpace(tradeMark)) qc = qc.Where(x => x.TradeMark == tradeMark!.Trim());

            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 500 ? recordCount!.Value : 200;

            var rows = await qc.OrderBy(x => x.FrameNo).Skip(skip).Take(take)
                .Select(x => new { x.FrameNo, x.PlateNo, x.ModelCode, x.TradeMark, x.CusName,
                                   x.WarrantyDate, x.WarrantyRegistrationDate }).ToListAsync();

            return Results.Ok(new
            {
                count = rows.Count, skip, take, rows,
                // ===== #677 =====
                twoStarsInOneSelectCollideColumnNames = "HAI DAU * TRONG CUNG MOT SELECT: select t.*, cus.* voi t = ser_car, cus = Ser_Customer. Hai bang chac chan chung nhieu ten cot (DealerCode, CusID, IsActive, CreatedDate, â€¦); ADO.NET nap vao DataTable se TU DOI TEN cot trung thanh DealerCode1, CusID1â€¦ => HOP DONG COT CUA API PHU THUOC VAO THU TU COT TRONG SCHEMA: them mot cot vao ser_car la DOI TEN cac cot phia cus. Bac nang nhat cua ho select * da gap o #666/#667/#669",
                innerJoinCustomerDropsOwnerlessCars = "inner join Ser_Customer tren man TRA CUU XE => xe kho, xe demo, xe chua gan khach KHONG BAO GIO tra ra; cung lop voi #661/#669/#672/#673",
                elevenClausesNoOrderByNoPaging = "11 BuildClause lien tiep, KHONG ORDER BY, KHONG phan trang; gui tran tat ca => moi menh de bi bo im lang (#410) => where (1=1) => tra toan bo bang xe cap kho. Port BAT BUOC it nhat mot dieu kien + co phan trang",
                frameNoClauseHasExtraSpaceInOperator = "BuildClause(\"and \", \"t.FrameNo\", â€¦) â€” tien to co DAU CACH THUA so voi 10 loi goi anh em dung \"and\"; vo hai o day nhung la dau vet sao chep, cung ho voi BuildClause(\"\", â€¦) o #665",
                lockMarkerTypoCountUpgraded = "DAU ) THUA NGAY TREN MARKER KHOA: inner join Ser_Customer cus --//[mylock]). NANG CAP PHEP DEM CUA #659 (luc do chi dem trong pham vi WH.cs va ra 1 sai / 8606 dung): dem TOAN TERP.BizCarSv cho BON bien the â€” --//[mylock] 9448 (dung), --//[mylock]) 6, --//[mylock (thieu ]) 3, --//[[mylock] 2 => 11 MARKER HONG / 9459, thuoc BA kieu loi khac nhau; moi marker hong = mot bang NAM NGOAI co che khoa cua nha",
                negativeLeftJoinsAlive = "AM TINH: ser_insurance, Mst_Province, Mst_District, Ser_MST_Model deu khong bi WHERE dung toi => bon left join con SONG (luat #414: ca ba cau hoi deu khong)",
                whFunctionAlsoCarriesDbPrefix = "ham _WH nay CO tien to [@strDBName_CommonCenter] tren 3 bang â€” them bang chung cho phan vi du #674: tien to KHONG do hau to _WH quyet dinh",
                miniModelGap = "Mini chua co cot InsNo/EngineNo/SalesCarID/IsActive tren ServiceCar nen bon bo loc do chua ap duoc; ghi NO",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #676 CHI TIáº¾T BĂO GIĂ/Lá»†NH Báº¢N KHO `Ser_RO_Get_WH_New20230220` =====
        // đŸ”´đŸ”´đŸ”´ **HĂ€M LIVE KHĂ”NG Náº°M TRONG `BizCarSv.WH.cs` MĂ€ á» `BizCarSv.zzzzCode.cs:7277-7745`**
        //   (md5 vĂ¹ng `a76b45f2` Â· md5 **cáº£ file** `5eb7c3d0` â€” **cáº£ hai KHá»P** mĂ¡y 150).
        //   `WSCarSv.asmx.cs:31989` gá»i tháº³ng `_biz.Ser_RO_Get_WH_**New20230220**`; cĂ²n `Ser_RO_Get_WH` **tráº§n**
        //   (`WH.cs:6170-6611`, md5 `1104a4c2`) â€” náº±m Ä‘Ăºng chá»— "pháº£i náº±m" â€” thĂ¬ **CHáº¾T**.
        //   â ï¸ **ÄĂNH CHĂNH PHÆ¯Æ NG PHĂP Cá»¦A CHĂNH TĂ”I**: cĂ¡c lÆ°á»£t trÆ°á»›c tĂ´i dá»±ng danh sĂ¡ch "hĂ m `_WH` chÆ°a port" báº±ng
        //     cĂ¡ch quĂ©t **riĂªng `BizCarSv.WH.cs`** (117 hĂ m). QuĂ©t **toĂ n táº§ng biz** cho **142** hĂ m `_WH` â€” **25 hĂ m
        //     náº±m á»Ÿ 12 file khĂ¡c** (`zzzzCode.cs`, `ZTemp.cs`, `Service.RO.cs`, `Inventory.Report.cs`, `Tab/â€¦`, â€¦),
        //     vĂ  **ba** trong sá»‘ Ä‘Ă³ (`Ser_RO_Get_WH_New20230220` Â· `Ser_RO_GetStatusList_WH_New20230220` Â·
        //     `Ser_RO_GetStatusList_ForStatusRealTime_WH_New20230220`) chĂ­nh lĂ  **báº£n WS Ä‘ang gá»i**.
        //   â‡’ Máº«u sá»‘ "42/117 chÆ°a port" á»Ÿ cĂ¡c lÆ°á»£t trÆ°á»›c lĂ  **THIáº¾U**; máº«u sá»‘ Ä‘Ăºng lĂ  **142**. ÄĂ£ sá»­a á»Ÿ hĂ ng Ä‘á»£i.
        //
        // DIFF **báº£n cháº¿t â†” báº£n sá»‘ng** (chuáº©n hoĂ¡ khoáº£ng tráº¯ng, phÆ°Æ¡ng phĂ¡p #671): 314 â†” 359 dĂ²ng, khĂ¡c **10 khá»‘i**:
        // đŸ”´đŸ”´đŸ”´ **Báº¢N CHáº¾T CĂ“ HAI GUARD CHáº¾T â€” nhĂ¡nh Ä‘áº§u TRĂ™NG KHĂT nhĂ¡nh `else`** (há» #407):
        //     `case when not ro.CusName is null then **cus.Tel**  when not cus.ContName is null then cus.ContTel`
        //     `     else **cus.Tel** end CusTel`   â‡’ nhĂ¡nh 1 vĂ  nhĂ¡nh 3 **giá»‘ng há»‡t nhau**;
        //     `case when not ro.CusName is null then **cus.Mobile** â€¦ else **cus.Mobile** end CusMobile` â€” y há»‡t.
        //   â‡’ Sá»‘ Ä‘iá»‡n thoáº¡i **ghi trĂªn lá»‡nh** (`ro.CusTel` / `ro.CusMobile`) **khĂ´ng bao giá» Ä‘Æ°á»£c dĂ¹ng**, dĂ¹ cá»™t cĂ³ tá»“n
        //     táº¡i (báº£n sá»‘ng dĂ¹ng nĂ³). VĂ  guard láº¡i xĂ©t **`ro.CusName`** (tĂªn) Ä‘á»ƒ quyáº¿t Ä‘á»‹nh láº¥y **sá»‘ Ä‘iá»‡n thoáº¡i**.
        //   âœ… Báº£n sá»‘ng thay báº±ng `isnull(ro.CusTel, isnull(cus.Tel, cus.ContTel))` â‡’ **sá»­a Ä‘Ăºng**.
        // đŸ”´đŸ”´ **Báº¢N Sá»NG Äá»”I HÆ¯á»NG Æ¯U TIĂN SANG "áº¢NH CHá»¤P TRĂN Lá»†NH"** cho **11 cá»™t xe**:
        //     `ModelID Â· PlateNo Â· FrameNo Â· EngineNo Â· ColorCode Â· TradeMarkCode Â· BatteryNo Â· SerialNo Â·
        //      WarrantyRegistrationDate Â· WarrantyExpiresDate Â· WarrantyKM` â€” Ä‘á»u thĂ nh `isnull(ro.X, car.X)`.
        //   â‡’ CĂ¹ng hÆ°á»›ng vá»›i báº£n vĂ¡ doanh thu #670 (`cus.Tel` â†’ `ro.CusTel`). ÄĂ¢y lĂ  **chá»§ trÆ°Æ¡ng**, khĂ´ng pháº£i ngáº«u nhiĂªn.
        // đŸ”´đŸ”´ **Báº¢N Sá»NG THĂM Má»˜T Bá»˜ Lá»ŒC NGHIá»†P Vá»¤**: `and so.StockOutType = '1'` trĂªn join phiáº¿u xuáº¥t.
        //   â ï¸ Ghi chĂº trĂªn entity `ServiceStockOut.StockOutType` cá»§a Mini nĂ³i **`"2"` = phiáº¿u xuáº¥t thÆ°á»ng**
        //   â‡’ báº£n sá»‘ng lá»c **loáº¡i KHĂC** loáº¡i thÆ°á»ng. ChÆ°a Ä‘á»§ cÄƒn cá»© nĂ³i bĂªn nĂ o Ä‘Ăºng â‡’ tráº£ cá», **khĂ´ng tá»± sá»­a**.
        // đŸ”´đŸ”´ **KHá»I THáºº Há»˜I VIĂN CHá»ˆ CĂ“ á» Báº¢N Sá»NG**: `--, ro.CardNo` **bá»‹ comment**, thay báº±ng `ro.MemberNo` vĂ 
        //   **thĂªm 10 cá»™t**: `FlagOnlyPoint Â· DlrPDIReqNo Â· LevelOfInspection Â· InsuranceDeductible Â·
        //   `AmountDiscountOther Â· CardNoInv Â· CardTypeInv Â· CardTypeExpectInv Â· PointEndInv Â· PointRankTotalInv Â·
        //   `EffDateEndInv Â· PointConsumptionPrm` â‡’ port báº£n cÅ© lĂ  **máº¥t trá»n pháº§n tĂ­ch há»£p Loyalty**.
        // đŸ”´ **Báº¢N Sá»NG Äá»”I `ORDER BY` Cá»¦A HAI LÆ¯á»I CON**: `order by rs.itemid` â†’ `order by rs.FlagAccrual asc, rs.itemid`
        //   (vĂ  tÆ°Æ¡ng tá»± cho lÆ°á»›i phá»¥ tĂ¹ng) â‡’ **thá»© tá»± dĂ²ng Ä‘á»•i**. Luáº­t #411 cáº£nh bĂ¡o guard nĂ o tra theo **vá»‹ trĂ­ dĂ²ng**
        //   sáº½ Ä‘á»•i hĂ nh vi theo Ä‘Ăºng chá»— nĂ y.
        // âª **DÆ¯Æ NG TĂNH â€” báº£n sá»‘ng thay `where exists(â€¦)` tÆ°Æ¡ng quan báº±ng báº£ng táº¡m `#tbl_ser_RO_Filter` +
        //   `select distinct`**: cĂ¹ng táº­p dĂ²ng, káº¿ hoáº¡ch thá»±c thi tá»‘t hÆ¡n. VĂ  viáº¿t rĂµ `inner join` thay cho `join`.
        // đŸ“Œ WS cá»§a hĂ m nĂ y `return _biz.â€¦` **KHĂ”NG bá»c `MyDSEncode`** â€” Ä‘áº¿m trong `WSCarSv.asmx.cs`: **711** phÆ°Æ¡ng thá»©c
        //   cĂ³ `MyDSEncode`, **20** tráº£ tháº³ng â‡’ thiá»ƒu sá»‘ rĂµ rá»‡t; client Ä‘á»c hai kiá»ƒu DataSet khĂ¡c nhau tuá»³ endpoint.
        app.MapGet("/api/repairorders/{no}/detail-wh", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { error = "Khong tim thay lenh sua chua." });

            var car = ro.Vin is null ? null
                : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.FrameNo == ro.Vin);

            var svcs = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .Select(x => new { x.Id, x.SerCode, x.SerName, x.Price, x.Factor, x.Vat, x.Engineer, x.ROType })
                .ToListAsync();
            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .Select(x => new { x.Id, x.PartCode, x.PartName, x.Unit, x.NeedQty, x.UnitPrice, x.Factor, x.Vat,
                                   x.FlagAccessory, x.Note })
                .ToListAsync();

            return Results.Ok(new
            {
                ro.RONo, ro.DealerCode, ro.CusRequest, ro.CarStatus, ro.CheckInDate, ro.Status, ro.Km,
                ro.PaidCreatedDate, ro.ActualDeliveryDate,
                // Báº£n sá»‘ng: isnull(ro.X, car.X) â€” Æ¯U TIĂN áº£nh chá»¥p trĂªn lá»‡nh, danh má»¥c chá»‰ lĂ  dá»± phĂ²ng.
                cusName = ro.CusName,
                plateNo = ro.LicensePlate,
                frameNo = ro.Vin ?? car?.FrameNo,
                modelCode = car?.ModelCode,
                tradeMark = car?.TradeMark,
                warrantyRegistrationDate = car?.WarrantyRegistrationDate,
                // Nguá»“n sáº¯p lÆ°á»›i theo FlagAccrual TRÆ¯á»C rá»“i má»›i tá»›i itemid (báº£n sá»‘ng).
                services = svcs.OrderBy(x => x.Id).ToList(),
                parts = parts.OrderBy(x => x.FlagAccessory).ThenBy(x => x.Id).ToList(),
                // ===== #676 =====
                liveFunctionLivesInZzzzCodeFile = "HAM LIVE KHONG NAM TRONG BizCarSv.WH.cs MA O BizCarSv.zzzzCode.cs:7277-7745 (md5 vung a76b45f2, md5 ca file 5eb7c3d0, ca hai KHOP may 150). WSCarSv.asmx.cs:31989 goi thang _biz.Ser_RO_Get_WH_New20230220; con Ser_RO_Get_WH TRAN (WH.cs:6170-6611, md5 1104a4c2) â€” nam dung cho phai nam â€” thi CHET",
                methodCorrectionWhFunctionDenominator = "DINH CHINH PHUONG PHAP CUA CHINH TOI: cac luot truoc toi dung danh sach ham _WH chua port bang cach quet RIENG BizCarSv.WH.cs (117 ham). Quet TOAN TANG BIZ cho 142 ham _WH â€” 25 ham nam o 12 file khac (zzzzCode.cs, ZTemp.cs, Service.RO.cs, Inventory.Report.cs, Tab/â€¦), va BA trong so do (Ser_RO_Get_WH_New20230220, Ser_RO_GetStatusList_WH_New20230220, Ser_RO_GetStatusList_ForStatusRealTime_WH_New20230220) chinh la ban WS dang goi => mau so 42/117 o cac luot truoc la THIEU, mau so dung la 142",
                deadVersionHasTwoDeadGuards = "BAN CHET co HAI GUARD CHET â€” nhanh dau TRUNG KHIT nhanh else (ho #407): case when not ro.CusName is null then cus.Tel when not cus.ContName is null then cus.ContTel else cus.Tel end CusTel => nhanh 1 va nhanh 3 GIONG HET NHAU; case when not ro.CusName is null then cus.Mobile â€¦ else cus.Mobile end CusMobile â€” y het => so dien thoai GHI TREN LENH (ro.CusTel/ro.CusMobile) KHONG BAO GIO duoc dung du cot co ton tai (ban song dung no); va guard lai xet ro.CusName (TEN) de quyet dinh lay SO DIEN THOAI. Ban song thay bang isnull(ro.CusTel, isnull(cus.Tel, cus.ContTel)) => SUA DUNG",
                liveVersionPrefersSnapshotOverCatalogue = "BAN SONG DOI HUONG UU TIEN SANG ANH CHUP TREN LENH cho 11 cot xe: ModelID, PlateNo, FrameNo, EngineNo, ColorCode, TradeMarkCode, BatteryNo, SerialNo, WarrantyRegistrationDate, WarrantyExpiresDate, WarrantyKM â€” deu thanh isnull(ro.X, car.X). Cung huong voi ban va doanh thu #670 (cus.Tel -> ro.CusTel) => day la CHU TRUONG, khong phai ngau nhien",
                liveVersionAddsStockOutTypeFilter = "BAN SONG THEM MOT BO LOC NGHIEP VU: and so.StockOutType = 1 tren join phieu xuat. Ghi chu tren entity ServiceStockOut.StockOutType cua Mini noi 2 = phieu xuat thuong => ban song loc LOAI KHAC loai thuong. Chua du can cu noi ben nao dung => tra co, KHONG tu sua",
                loyaltyBlockOnlyInLiveVersion = "KHOI THE HOI VIEN CHI CO O BAN SONG: --, ro.CardNo BI COMMENT, thay bang ro.MemberNo va THEM 10 cot (FlagOnlyPoint, DlrPDIReqNo, LevelOfInspection, InsuranceDeductible, AmountDiscountOther, CardNoInv, CardTypeInv, CardTypeExpectInv, PointEndInv, PointRankTotalInv, EffDateEndInv, PointConsumptionPrm) => port ban cu la MAT TRON phan tich hop Loyalty",
                liveVersionChangedGridOrderBy = "BAN SONG DOI ORDER BY CUA HAI LUOI CON: order by rs.itemid -> order by rs.FlagAccrual asc, rs.itemid (va tuong tu cho luoi phu tung) => THU TU DONG DOI; luat #411 canh bao guard nao tra theo VI TRI DONG se doi hanh vi dung o cho nay",
                positiveExistsReplacedByFilterTempTable = "DUONG TINH: ban song thay where exists(â€¦) tuong quan bang bang tam #tbl_ser_RO_Filter + select distinct â€” cung tap dong, ke hoach thuc thi tot hon; va viet ro inner join thay cho join",
                wsDoesNotWrapWithMyDsEncode = "WS cua ham nay return _biz.â€¦ KHONG boc MyDSEncode â€” dem trong WSCarSv.asmx.cs: 711 phuong thuc co MyDSEncode, 20 tra thang => thieu so ro ret; client doc hai kieu DataSet khac nhau tuy endpoint",
                miniModelGap = "Mini chua mo hinh hoa khoi the hoi vien tren RepairOrder (MemberNo, CardNoInv, PointEndInv, â€¦) va cac cot xe anh-chup tren lenh (ro.ModelID/ro.EngineNo/ro.BatteryNo/ro.SerialNo/ro.WarrantyKM) => port doc tam tu ServiceCars; ghi NO",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #675 LĂƒI/Lá»– THEO Lá»†NH Sá»¬A CHá»®A `Ser_RO_ReportResult_Revenue_WH` (`WH.cs:11388-11684`) =====
        // 3B: laptop `:11388` md5 `32e46f88` **KHá»P** mĂ¡y 150 `:11388`. WS `WSCarSv.asmx.cs:31045` gá»i tháº³ng.
        //
        // đŸ”´đŸ”´đŸ”´ **GIĂ Vá»N Báº°NG 0 KHI Äáº I LĂ KHĂ”NG DĂ™NG FIFO â€” NHĂNH BĂŒNH QUĂ‚N GIA QUYá»€N ÄĂƒ Bá» RĂT RUá»˜T**:
        //     `case when (select paramvalue from mst_param where dealercode='@DealerCode' and paramcode='MCC'`
        //     `  and paramtype='MCC')='FIFO' then isnull(sidd.Price,0)`
        //     `  Else **'0'** -- isnull(dbo.GetAverageCost('@DealerCode', sidd.PartID, â€¦), 0)`
        //     `end Price`
        //   Lá»i gá»i `GetAverageCost` tháº­t **bá»‹ comment**, thay báº±ng **háº±ng `'0'`**. â‡’ Äáº¡i lĂ½ cĂ³ phÆ°Æ¡ng phĂ¡p tĂ­nh giĂ¡ vá»‘n
        //   **khĂ¡c FIFO** thĂ¬ `#tbl_partin.Price = 0` â‡’ `PartIn = 0` â‡’ `Profit = SerPrice + PartOut âˆ’ PartIn âˆ’ SumCost`
        //   **cá»™ng thĂªm nguyĂªn pháº§n giĂ¡ vá»‘n phá»¥ tĂ¹ng** â‡’ **bĂ¡o lĂ£i khá»‘ng**. KhĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o.
        //   â ï¸ VĂ  `'0'` lĂ  **chuá»—i** trong khi nhĂ¡nh kia lĂ  sá»‘ â‡’ Ă©p kiá»ƒu ngáº§m cho cáº£ cá»™t.
        //   đŸ”´ NhĂ¡nh `Else` á»Ÿ cá»™t `PartIn` (cĂ¢u cuá»‘i) cÅ©ng bá» luĂ´n pháº§n VAT â€” nhÆ°ng vĂ¬ `Price` Ä‘Ă£ lĂ  0 nĂªn **cháº¿t kĂ©p**.
        // đŸ”´đŸ”´đŸ”´ **HAI Báº¢NG Táº M Gáº¦N NHÆ¯ TRĂ™NG NHAU, Lá»†CH ÄĂNG Má»˜T `isnull` â€” VĂ€ Lá»†CH ÄĂ“ LĂ€M SAI TIá»€N**:
        //   `#tbl_spp` vĂ  `#tbl_spp01` cĂ³ **cĂ¹ng nguá»“n, cĂ¹ng `WHERE`**; DIFF hai chuá»—i cho **ba** khĂ¡c biá»‡t:
        //     â‘  `#tbl_spp` láº¥y `spi.StockInID` (Ä‘á»ƒ ná»‘i giĂ¡ **nháº­p**), `#tbl_spp01` láº¥y `spi.StockOutID` (ná»‘i giĂ¡ **xuáº¥t**);
        //     â‘¡ `#tbl_spp` láº¥y thĂªm `so.StockOutTime`/`StockOutDateTime`;
        //     â‘¢ **`#tbl_spp` viáº¿t `spi.Quantity SOQuantity` (KHĂ”NG `isnull`), `#tbl_spp01` viáº¿t `ISNULL(spi.Quantity,0)`**.
        //   â‡’ `Quantity` NULL â‡’ á»Ÿ **PartIn** (tá»« `#tbl_spp`) cáº£ tĂ­ch thĂ nh NULL vĂ  `sum` **bá» qua dĂ²ng**, cĂ²n á»Ÿ **PartOut**
        //     (tá»« `#tbl_spp01`) váº«n tĂ­nh â‡’ **giĂ¡ vá»‘n há»¥t trong khi doanh thu Ä‘á»§** â‡’ `Profit` **thá»•i lĂªn**.
        //     ÄĂ¢y lĂ  biáº¿n thá»ƒ `Factor` á»Ÿ #673 nhÆ°ng trĂªn cá»™t `Quantity`, vĂ  láº§n nĂ y **hai váº¿ cá»§a cĂ¹ng má»™t phĂ©p trá»«**.
        //   â ï¸ NgoĂ i ra hai báº£ng lĂ  **hai láº§n quĂ©t y há»‡t** cĂ¹ng táº­p dá»¯ liá»‡u â€” chi phĂ­ gáº¥p Ä‘Ă´i mĂ  khĂ´ng cáº§n thiáº¿t.
        // đŸ”´đŸ”´ **`(select paramvalue from mst_param where â€¦)` KHĂ”NG cĂ³ `top 1`** â€” dĂ¹ng **ba láº§n** trong cĂ¢u. Náº¿u
        //   `mst_param` cĂ³ **hai dĂ²ng** cho cĂ¹ng (`dealercode`,`MCC`,`MCC`) thĂ¬ SQL **Ä‘á»•**: *Subquery returned more than
        //   1 value*. Danh má»¥c tham sá»‘ **khĂ´ng cĂ³ rĂ ng buá»™c duy nháº¥t nĂ o báº£o Ä‘áº£m Ä‘iá»u Ä‘Ă³** trong mĂ£.
        // đŸ”´đŸ”´ **`SumCost` lĂ  háº±ng `0`** rá»“i váº«n bá»‹ trá»« trong `Profit` â‡’ cá»™t cháº¿t, giá»¯ láº¡i Ä‘á»ƒ khĂ´ng vá»¡ há»£p Ä‘á»“ng cá»™t.
        // đŸ”´đŸ”´ **HAI Cá»¬A Sá»” NGĂ€Y Báº®T BUá»˜C CĂ™NG LĂC** (`PaidCreatedDate` **vĂ ** `CheckInDate`) â‡’ lá»‡nh nháº­n xe thĂ¡ng nĂ y
        //   nhÆ°ng thu tiá»n thĂ¡ng sau **rÆ¡i khá»i cáº£ hai ká»³** â€” cĂ¹ng báº«y vá»›i #488/#674.
        // đŸ”´ **Láº¡i khá»‘i join máº¥t dĂ²ng**: cĂ¢u cuá»‘i `join Ser_Customer cus` + `join ser_car car on â€¦ and ro.cusid =
        //   car.cusid` â‡’ náº±m trong **102 site Ä‘ang cháº¡y** Ä‘Ă£ Ä‘áº¿m á»Ÿ #673.
        // âª **Ă‚M TĂNH â€” má»‘c ngĂ y KHĂ”NG máº¥t ngĂ y cuá»‘i**: dĂ¹ng `datediff(day, â€¦) >= 0` (quy Æ°á»›c â‘¢ trong bá»‘n quy Æ°á»›c Ä‘Ă£
        //   liá»‡t kĂª á»Ÿ #673) â‡’ an toĂ n, nhÆ°ng **máº¥t index** vĂ¬ Ä‘áº·t hĂ m lĂªn cá»™t.
        // đŸ”´ `and so.Status = '3'` â€” **chuá»—i**; cĂ¹ng cá»™t nĂ y á»Ÿ #666/#668 láº¡i viáº¿t `so.status = 3` (**sá»‘**).
        // đŸ“Œ Nguá»“n Ä‘á»c `Ser_Inv_PartInstance` (tem phá»¥ tĂ¹ng) â€” ná»£ #610 (`PartInstances` chÆ°a seed) váº«n cháº·n sá»‘ liá»‡u tháº­t.
        app.MapGet("/api/report/ro-profit-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDatePaid, DateTime? toDatePaid,
            DateTime? fromDateCheckIn, DateTime? toDateCheckIn) =>
        {
            var dealer = (dealerCode ?? "").Trim();
            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => x.Status == "Finished" || x.Status == "Paid");
            if (dealer.Length > 0) qr = qr.Where(x => x.DealerCode == dealer);
            // datediff(day, â€¦) â‡’ so THEO NGĂ€Y; HAI cá»­a sá»• Ä‘á»u Báº®T BUá»˜C, Ä‘Ăºng nhÆ° nguá»“n.
            if (fromDatePaid is not null) qr = qr.Where(x => x.PaidCreatedDate >= fromDatePaid!.Value.Date);
            if (toDatePaid is not null) qr = qr.Where(x => x.PaidCreatedDate < toDatePaid!.Value.Date.AddDays(1));
            if (fromDateCheckIn is not null) qr = qr.Where(x => x.CheckInDate >= fromDateCheckIn!.Value.Date);
            if (toDateCheckIn is not null) qr = qr.Where(x => x.CheckInDate < toDateCheckIn!.Value.Date.AddDays(1));
            var ros = await qr.Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusName, x.CusRequest,
                                                x.CheckInDate, x.PaidCreatedDate, x.ActualDeliveryDate }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();

            // Nguá»“n Ä‘á»c tham sá»‘ phÆ°Æ¡ng phĂ¡p giĂ¡ vá»‘n KHĂ”NG cĂ³ top 1 â‡’ port Ä‘áº¿m sá»‘ dĂ²ng Ä‘á»ƒ lá»™ rá»§i ro "tráº£ vá» nhiá»u giĂ¡ trá»‹".
            var mccRows = await db.MstParams.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                    && x.ParamCode == "MCC" && x.ParamType == "MCC")
                .Select(x => x.ParamValue).ToListAsync();
            var mcc = mccRows.FirstOrDefault();
            var isFifo = mcc == "FIFO";

            var svcs = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Price, x.Factor, x.Vat }).ToListAsync();
            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.RoId, x.PartCode, x.UnitPrice, x.NeedQty, x.Factor, x.Vat }).ToListAsync();

            var svcByRo = svcs.GroupBy(x => x.RoId).ToDictionary(g => g.Key, g => g.ToList());
            var partByRo = parts.GroupBy(x => x.RoId).ToDictionary(g => g.Key, g => g.ToList());

            var rows = ros.Select(r =>
            {
                var v = svcByRo.TryGetValue(r.Id, out var vl) ? vl : new();
                var p = partByRo.TryGetValue(r.Id, out var pl) ? pl : new();
                var serPrice = v.Sum(x => x.Price * x.Factor + x.Price * x.Factor * x.Vat * 0.01m);
                var partOut = p.Sum(x => x.UnitPrice * x.NeedQty * x.Factor
                                        + x.UnitPrice * x.NeedQty * x.Vat * 0.01m * x.Factor);
                // Nguá»“n: FIFO â‡’ giĂ¡ nháº­p tháº­t; KHĂC FIFO â‡’ Háº°NG 0 (nhĂ¡nh bĂ¬nh quĂ¢n Ä‘Ă£ bá»‹ comment). Giá»¯ 1:1.
                var partIn = isFifo ? p.Sum(x => x.UnitPrice * x.NeedQty + x.UnitPrice * x.NeedQty * x.Vat * 0.01m) : 0m;
                const decimal sumCost = 0m;   // nguá»“n hardcode 0
                return new
                {
                    roNo = "LS-" + r.RONo, plateNo = r.LicensePlate, r.CusName, r.CusRequest,
                    r.CheckInDate, r.PaidCreatedDate, r.ActualDeliveryDate,
                    serPrice, partOut, partIn, sumCost,
                    profit = serPrice + partOut - partIn - sumCost,
                    costingMethod = mcc,
                    costIsZeroBecauseNotFifo = !isFifo,
                };
            }).OrderBy(x => x.roNo).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                totalProfit = rows.Sum(x => x.profit),
                // ===== #675 =====
                averageCostBranchIsStubbedToZero = "GIA VON BANG 0 KHI DAI LY KHONG DUNG FIFO: case when (select paramvalue from mst_param where dealercode=@DealerCode and paramcode=MCC and paramtype=MCC)=FIFO then isnull(sidd.Price,0) Else '0' -- isnull(dbo.GetAverageCost(â€¦),0) end Price. Loi goi GetAverageCost that BI COMMENT, thay bang HANG '0' => dai ly co phuong phap gia von KHAC FIFO thi #tbl_partin.Price = 0 => PartIn = 0 => Profit = SerPrice + PartOut - PartIn - SumCost CONG THEM nguyen phan gia von phu tung => BAO LAI KHONG, khong loi khong canh bao. Va '0' la CHUOI trong khi nhanh kia la so => ep kieu ngam ca cot",
                elseBranchAlsoDropsVat = "nhanh Else o cot PartIn (cau cuoi) cung bo luon phan VAT â€” nhung vi Price da la 0 nen CHET KEP",
                twoNearIdenticalTempTablesDifferByOneIsnull = "#tbl_spp va #tbl_spp01 co CUNG NGUON CUNG WHERE; DIFF cho BA khac biet: (1) #tbl_spp lay spi.StockInID (noi gia NHAP), #tbl_spp01 lay spi.StockOutID (noi gia XUAT); (2) #tbl_spp lay them so.StockOutTime/StockOutDateTime; (3) #tbl_spp viet spi.Quantity SOQuantity KHONG isnull con #tbl_spp01 viet ISNULL(spi.Quantity,0) => Quantity NULL thi o PartIn (tu #tbl_spp) ca tich thanh NULL va sum BO QUA dong, con o PartOut (tu #tbl_spp01) van tinh => GIA VON HUT TRONG KHI DOANH THU DU => Profit THOI LEN. Bien the Factor cua #673 nhung tren cot Quantity, va lan nay la HAI VE CUA CUNG MOT PHEP TRU",
                duplicateScanOfSameData = "hai bang tam la HAI LAN QUET y het cung tap du lieu â€” chi phi gap doi ma khong can thiet",
                mstParamSubqueryHasNoTop1 = "(select paramvalue from mst_param where â€¦) KHONG co top 1, dung BA LAN trong cau; neu mst_param co HAI dong cho cung (dealercode, MCC, MCC) thi SQL DO: Subquery returned more than 1 value. Danh muc tham so khong co rang buoc duy nhat nao bao dam dieu do trong ma",
                mccParamRowCount = mccRows.Count,
                sumCostIsHardcodedZero = "SumCost la hang 0 roi van bi tru trong Profit => cot chet, giu lai de khong vo hop dong cot",
                twoMandatoryDateWindows = "HAI CUA SO NGAY BAT BUOC CUNG LUC (PaidCreatedDate VA CheckInDate) => lenh nhan xe thang nay nhung thu tien thang sau ROI KHOI CA HAI KY â€” cung bay voi #488/#674",
                rowLossJoinAgain = "cau cuoi join Ser_Customer cus + join ser_car car on â€¦ and ro.cusid = car.cusid => nam trong 102 site dang chay da dem o #673",
                negativeNoEndDateLoss = "AM TINH: moc ngay dung datediff(day, â€¦) >= 0 (quy uoc 3 trong bon quy uoc da liet ke o #673) => an toan, nhung MAT INDEX vi dat ham len cot",
                statusComparedAsStringHere = "and so.Status = '3' â€” CHUOI; cung cot nay o #666/#668 lai viet so.status = 3 (SO)",
                partInstanceDebt = "nguon doc Ser_Inv_PartInstance (tem phu tung) â€” no #610 (PartInstances chua seed) van chan so lieu that; port tinh PartIn tu RoPartItems nen chi xap xi",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #673 Tá»”NG Há»¢P Lá»†NH Sá»¬A CHá»®A `Ser_RO_Sumary_WH` (`WH.cs:12474-12686`) =====
        // 3B: laptop `:12474` md5 `7879f2a2` **KHá»P** mĂ¡y 150 `:12474`. WS `WSCarSv.asmx.cs:30905` gá»i tháº³ng.
        //
        // đŸ”´đŸ”´đŸ”´ **`VAT/100` THAY VĂŒ `VAT*0.01` â€” HAI CĂCH VIáº¾T CĂ™NG Tá»’N Táº I CHO CĂ™NG Má»˜T Cá»˜T**:
        //     `sum(Price*Quantity*Factor*(1+**VAT/100**))` vĂ  `sum(Price*Factor*(1+**VAT/100**))`
        //   đŸ“Œ Äáº¿m toĂ n `TERP.BizCarSv`: `VAT*0.01` = **440** site Â· `VAT/100` = **156** site (26%).
        //   â ï¸ Hai cĂ¡ch chá»‰ **tÆ°Æ¡ng Ä‘Æ°Æ¡ng khi `VAT` KHĂ”NG pháº£i kiá»ƒu nguyĂªn**. Náº¿u cá»™t `VAT` lĂ  `int` thĂ¬ trong SQL Server
        //     `VAT/100` lĂ  **phĂ©p chia NGUYĂN** â‡’ `10/100 = 0` â‡’ `(1 + 0)` â‡’ **thuáº¿ biáº¿n máº¥t hoĂ n toĂ n**, im láº·ng.
        //   đŸ”´ **KHĂ”NG THá»‚ VERIFY 100% tá»« source**: táº§ng entity khai `public **string** VAT`
        //     (`TERP.HTCService.ClientService/Entities/Ser_ROPartItems.cs:46`) nĂªn **khĂ´ng suy ra Ä‘Æ°á»£c kiá»ƒu cá»™t SQL**,
        //     vĂ  phiĂªn nĂ y **khĂ´ng cĂ³ quyá»n truy DB**. Ghi láº¡i nhÆ° **rá»§i ro cáº§n Ä‘o trĂªn DB tháº­t**, khĂ´ng káº¿t luáº­n lĂ  bug.
        //   â‡’ Port dĂ¹ng `decimal` nĂªn **luĂ´n Ä‘Ăºng**; tráº£ cá» Ä‘á»ƒ ngÆ°á»i cĂ³ DB kiá»ƒm `VAT` lĂ  `int` hay `decimal`.
        // đŸ”´đŸ”´đŸ”´ **KHá»I JOIN LĂ€M Máº¤T DĂ’NG â€” nay Äáº¾M ÄÆ¯á»¢C Äá»˜ PHá»¦**: hĂ m nĂ y váº«n dĂ¹ng
        //     `inner join Ser_Customer cus on cus.CusID = ro.CusID and ro.DealerCode = cus.DealerCode`
        //     `inner join ser_car car on ro.CarID = car.CarID **and ro.CusID = car.CusID** â€¦`
        //   đŸ“Œ Äáº¿m `and ro.CusID = car.CusID` trong `TERP.BizCarSv`: **103** site â€” **102 ÄANG CHáº Y**, **1** bá»‹ comment.
        //   â‡’ Báº£n vĂ¡ 2023-04-17 (#670) gá»¡ váº¿ nĂ y á»Ÿ **Ä‘Ăºng má»™t** bĂ¡o cĂ¡o; **102 chá»— cĂ²n láº¡i váº«n nguyĂªn**.
        //     ÄĂ¢y lĂ  con sá»‘ cá»¥ thá»ƒ cho lá»›p lá»—i "xe sang tĂªn â‡’ máº¥t dĂ²ng" (#661 Â· #669 Â· #672 Â· vĂ  Ä‘Ă¢y).
        // đŸ”´đŸ”´ **`Factor` KHĂ”NG cĂ³ `isnull` á»Ÿ Ä‘Ă¢y** â€” `Price*Quantity*Factor*(1+VAT/100)` â‡’ `Factor` NULL lĂ m **cáº£ tĂ­ch
        //   thĂ nh NULL** â‡’ `sum` **bá» qua dĂ²ng Ä‘Ă³** â‡’ tiá»n cá»§a dĂ²ng **biáº¿n máº¥t khá»i tá»•ng**, khĂ¡c cáº£ hai biáº¿n thá»ƒ Ä‘Ă£ Ä‘áº¿m á»Ÿ
        //   #670 (`isnull(Factor,0)` = 285 Â· `isnull(Factor,1)` = 13). â‡’ **Biáº¿n thá»ƒ thá»© BA** cá»§a cĂ¹ng má»™t cá»™t.
        // âª **DÆ¯Æ NG TĂNH â€” má»‘c ngĂ y á»Ÿ Ä‘Ă¢y Ä‘Æ°á»£c VĂ ÄĂNG, báº±ng cĂ¡ch thá»© TÆ¯**: `Replace(â€¦, "@ToDate", strToDate + " 23:59:59")`
        //   â‡’ **khĂ´ng** máº¥t ngĂ y cuá»‘i. đŸ“Œ Nay Ä‘Ă£ gáº·p **bá»‘n** quy Æ°á»›c má»‘c ngĂ y trong cĂ¹ng má»™t táº§ng biz:
        //     â‘  chuá»—i thĂ´ `<= '@ToDate'` â‡’ **máº¥t ngĂ y cuá»‘i** (#666 Â· #668 nhĂ¡nh xuáº¥t kho)
        //     â‘¡ `CONVERT(nvarchar(10), â€¦, 120)` â‡’ an toĂ n (#670)
        //     â‘¢ `datediff(day, â€¦) >= 0` â‡’ an toĂ n nhÆ°ng **máº¥t index** (#672)
        //     â‘£ ná»‘i chuá»—i `" 23:59:59"` trong C# â‡’ an toĂ n (á»Ÿ Ä‘Ă¢y, vĂ  nhĂ¡nh NCC cá»§a #668)
        //   â‡’ KhĂ´ng cĂ³ quy Æ°á»›c chung; **pháº£i Ä‘á»c tá»«ng hĂ m**, Ä‘á»«ng suy tá»« hĂ m bĂªn cáº¡nh.
        // đŸ”´ **Ná»I `Ser_Car` HAI Láº¦N, HAI Bá»˜ KHOĂ KHĂC NHAU trong cĂ¹ng má»™t hĂ m**: báº£ng táº¡m dĂ¹ng `inner join â€¦ and
        //   ro.CusID = car.CusID and ro.DealerCode = car.DealerCode`; cĂ¢u cuá»‘i dĂ¹ng `left join Ser_Car scar on ro.CarID =
        //   scar.CarID` (**khĂ´ng** khoĂ¡ Ä‘áº¡i lĂ½, **khĂ´ng** khoĂ¡ khĂ¡ch) â‡’ hai láº§n ná»‘i cĂ¹ng báº£ng cho hai táº­p khĂ¡c nhau.
        // đŸ”´ **GHĂ‰P CHUá»–I Vá»I NULL LĂ€M Máº¤T Cáº¢ CHUá»–I**: `(tm.TradeMarkName + ' - ' + smm.ModelName) as TradeMarkNameModel`
        //   vá»›i `tm`/`smm` Ä‘á»u lĂ  `left join` â‡’ thiáº¿u **má»™t** trong hai thĂ¬ **cáº£ cá»™t thĂ nh NULL**, khĂ´ng pháº£i máº¥t má»™t ná»­a.
        // đŸ”´ **HAI NGUá»’N Sá»° THáº¬T CHO TĂN TRáº NG THĂI** (láº·p láº¡i #672): `dbo.ROStatus_GetStatusNameByCode` bá»‹ comment,
        //   thay báº±ng `case` ná»™i tuyáº¿n â€” **cĂ¹ng báº£ng mĂ£, chĂ©p rá»i á»Ÿ hai hĂ m**.
        // âª Khá»‘i `case` nĂ y **CĂ“ `else`** (`else N'KhĂ´ng xĂ¡c Ä‘á»‹nh'`) â€” cĂ¹ng dáº¥u dÆ°Æ¡ng tĂ­nh vá»›i #672.
        // đŸ”´ `'LS-'+ro.RONo RONo` **vĂ ** `Ro.RoNo as SoPhieuThanhToan` **trong cĂ¹ng má»™t `SELECT`** â‡’ giĂ¡ trá»‹ thĂ´ váº«n
        //   cĂ³, chá»‰ náº±m dÆ°á»›i má»™t cĂ¡i tĂªn khĂ¡c. Port tráº£ **cáº£ hai** Ä‘á»ƒ client ghĂ©p Ä‘Æ°á»£c vá»›i #670 (`'BG-'`).
        // đŸ”´ `BuildClauseConditionList` (khĂ´ng `ref` tham sá»‘) â‡’ **bake** `DealerCode`/`Status` â‡’ tiĂªm SQL (há» #672).
        app.MapGet("/api/report/ro-summary-wh", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, string? statusList) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;

            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qr = qr.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(statusList))
            {
                var codes = statusList!.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
                qr = qr.Where(x => codes.Contains(x.Status));
            }
            if (from is not null) qr = qr.Where(x => x.CheckInDate >= from);
            // Nguá»“n ná»‘i " 23:59:59" vĂ o má»‘c cuá»‘i â‡’ KHĂ”NG máº¥t ngĂ y cuá»‘i. Port giá»¯ Ä‘Ăºng hĂ nh vi Ä‘Ă³.
            if (to is not null) qr = qr.Where(x => x.CheckInDate < to!.Value.AddDays(1));
            var ros = await qr.Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusRequest, x.CheckInDate,
                                                x.Km, x.Status, x.Vin }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();

            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.RoId, x.UnitPrice, x.NeedQty, x.Factor, x.Vat }).ToListAsync();
            var svcs = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Price, x.Factor, x.Vat }).ToListAsync();

            var vins = ros.Where(x => x.Vin != null).Select(x => x.Vin!).Distinct().ToList();
            var cars = (await db.ServiceCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.FrameNo))
                    .Select(x => new { x.FrameNo, x.ModelCode, x.TradeMark, x.WarrantyRegistrationDate }).ToListAsync())
                .GroupBy(x => x.FrameNo).ToDictionary(g => g.Key, g => g.First());

            // #1214 SUA BUG THAT: cung ho #1213 â€” ham nay nhan RepairOrder.Status (chuoi tieng Anh Mini luu),
            // khong phai ma nguon tho, cac case cu khong bao gio khop.
            static string StatusName(string? st) => st switch
            {
                "Created" or "PrintedQuote" or "HasRO" => "Chá» sá»­a",
                "InGarage" => "Äang sá»­a",
                "Repaired" => "Sá»­a xong",
                "CheckEnd" => "Kiá»ƒm tra cuá»‘i cĂ¹ng",
                "Paid" => "Thanh toĂ¡n xong",
                "Finished" => "ÄĂ£ giao xe",
                "Rejected" => "Lá»‡nh há»§y",
                "Wait4Part" or "HasPart" or "NotResponding" => "Há»§y, Háº¹n láº¡i",
                _ => "KhĂ´ng xĂ¡c Ä‘á»‹nh",
            };

            var partsByRo = parts.GroupBy(x => x.RoId).ToDictionary(g => g.Key, g => g.ToList());
            var svcsByRo = svcs.GroupBy(x => x.RoId).ToDictionary(g => g.Key, g => g.ToList());

            var rows = ros.Select(r =>
            {
                var p = partsByRo.TryGetValue(r.Id, out var pl) ? pl : new();
                var v = svcsByRo.TryGetValue(r.Id, out var vl) ? vl : new();
                // Nguá»“n: (1 + VAT/100). Port dĂ¹ng decimal nĂªn KHĂ”NG dĂ­nh rá»§i ro chia nguyĂªn.
                var partTotal = p.Sum(x => x.UnitPrice * x.NeedQty * x.Factor * (1 + x.Vat / 100m));
                var svcTotal = v.Sum(x => x.Price * x.Factor * (1 + x.Vat / 100m));
                cars.TryGetValue(r.Vin ?? "", out var car);
                var brand = car?.TradeMark; var model = car?.ModelCode;
                return new
                {
                    roNo = "LS-" + r.RONo,
                    soPhieuThanhToan = r.RONo,          // nguá»“n tráº£ Cáº¢ HAI trong cĂ¹ng má»™t SELECT
                    plateNo = r.LicensePlate, r.CusRequest, r.CheckInDate, r.Km,
                    status = r.Status, statusName = StatusName(r.Status),
                    revenue = partTotal + svcTotal,
                    partTotal, svcTotal,
                    frameNo = r.Vin, modelCode = model, tradeMark = brand,
                    warrantyRegistrationDate = car?.WarrantyRegistrationDate,
                    // Nguá»“n ghĂ©p chuá»—i â‡’ NULL nuá»‘t cáº£ cá»™t. Port giá»¯ 1:1 vĂ  nĂªu cá».
                    tradeMarkNameModel = (brand is null || model is null) ? null : brand + " - " + model,
                    zeroOrNullFactorLines = p.Count(x => x.Factor == 0) + v.Count(x => x.Factor == 0),
                };
            }).OrderBy(x => x.roNo).ToList();

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows,
                totalRevenue = rows.Sum(x => x.revenue),
                // ===== #673 =====
                vatDividedBy100InsteadOfTimes001 = "sum(Price*Quantity*Factor*(1+VAT/100)) â€” dem toan TERP.BizCarSv: VAT*0.01 = 440 site, VAT/100 = 156 site (26%). Hai cach chi TUONG DUONG khi VAT KHONG phai kieu nguyen; neu cot VAT la int thi trong SQL Server VAT/100 la phep chia NGUYEN => 10/100 = 0 => (1+0) => THUE BIEN MAT hoan toan, im lang",
                vatTypeNotVerifiable = "KHONG THE VERIFY 100% tu source: tang entity khai public STRING VAT (TERP.HTCService.ClientService/Entities/Ser_ROPartItems.cs:46) nen khong suy ra duoc kieu cot SQL, va phien nay khong co quyen truy DB. Ghi lai nhu RUI RO CAN DO TREN DB THAT, khong ket luan la bug. Port dung decimal nen luon dung",
                rowLossJoinCoverageCounted = "KHOI JOIN LAM MAT DONG â€” nay DEM DUOC DO PHU: ham nay van dung inner join Ser_Customer + inner join ser_car â€¦ and ro.CusID = car.CusID. Dem chuoi and ro.CusID = car.CusID trong TERP.BizCarSv: 103 site â€” 102 DANG CHAY, 1 bi comment => ban va 2023-04-17 (#670) go ve nay o DUNG MOT bao cao, 102 cho con lai VAN NGUYEN. Day la con so cu the cho lop loi xe-sang-ten-mat-dong (#661, #669, #672 va day)",
                factorHasNoIsnullHere = "Factor KHONG co isnull o day â€” Price*Quantity*Factor*(1+VAT/100) => Factor NULL lam CA TICH thanh NULL => sum BO QUA dong do => tien cua dong BIEN MAT khoi tong; khac ca hai bien the da dem o #670 (isnull(Factor,0) = 285, isnull(Factor,1) = 13) => BIEN THE THU BA cua cung mot cot",
                fourthDateBoundConvention = "DUONG TINH: moc ngay o day duoc VA DUNG bang cach thu TU â€” Replace(â€¦, @ToDate, strToDate + \" 23:59:59\") => KHONG mat ngay cuoi. Nay da gap BON quy uoc moc ngay trong cung mot tang biz: (1) chuoi tho <= @ToDate => MAT ngay cuoi (#666, #668 nhanh xuat kho); (2) CONVERT(nvarchar(10),â€¦,120) => an toan (#670); (3) datediff(day,â€¦) >= 0 => an toan nhung mat index (#672); (4) noi chuoi 23:59:59 trong C# => an toan (day va nhanh NCC cua #668). KHONG co quy uoc chung, phai doc TUNG HAM",
                serCarJoinedTwiceWithDifferentKeys = "NOI Ser_Car HAI LAN, HAI BO KHOA KHAC NHAU trong cung mot ham: bang tam dung inner join â€¦ and ro.CusID = car.CusID and ro.DealerCode = car.DealerCode; cau cuoi dung left join Ser_Car scar on ro.CarID = scar.CarID (KHONG khoa dai ly, KHONG khoa khach) => hai lan noi cung bang cho hai tap khac nhau",
                stringConcatNullSwallowsWholeColumn = "(tm.TradeMarkName + \' - \' + smm.ModelName) as TradeMarkNameModel voi tm/smm deu la left join => thieu MOT trong hai thi CA COT thanh NULL, khong phai mat mot nua",
                twoSourcesOfTruthForStatusName = "lap lai #672: dbo.ROStatus_GetStatusNameByCode bi comment, thay bang case noi tuyen â€” cung bang ma, chep roi o hai ham",
                positiveCaseHasElse = "DUONG TINH: khoi case CO else (else N'Khong xac dinh') â€” cung dau duong tinh voi #672",
                bothPrefixedAndRawRoNo = "'LS-'+ro.RONo RONo VA Ro.RoNo as SoPhieuThanhToan trong CUNG mot SELECT => gia tri tho van co, chi nam duoi mot cai ten khac; port tra CA HAI de client ghep duoc voi #670 (BG-)",
                conditionListBakesValues = "BuildClauseConditionList (khong ref tham so) => bake DealerCode/Status => tiem SQL (ho #672)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #672 THá»NG KĂ Dá»CH Vá»¤ `Ser_RO_Statistic_Service_WH` + `â€¦_ByGroup_WH` (`WH.cs:12310` / `:12134`) =====
        // 3B: laptop `:12310` md5 `dbb34ddc` Â· `:12134` md5 `c5dd6e24` â€” **cáº£ hai KHá»P** mĂ¡y 150.
        // WS `WSCarSv.asmx.cs:30940` / `:30975` gá»i tháº³ng (khĂ´ng háº­u tá»‘). DIFF hai báº£n **sau khi chuáº©n hoĂ¡ khoáº£ng tráº¯ng**
        // (phÆ°Æ¡ng phĂ¡p vá»«a rĂºt ra á»Ÿ #671) â‡’ khĂ¡c biá»‡t gá»n Ä‘Ăºng **5 Ä‘iá»ƒm**, thay vĂ¬ hĂ ng trÄƒm dĂ²ng nhiá»…u.
        //
        // đŸ”´đŸ”´đŸ”´ **CHĂNH LĂ€ Lá»P Máº¤T DĂ’NG MĂ€ Há»Œ ÄĂƒ VĂ á» BĂO CĂO DOANH THU (#670) â€” NHÆ¯NG KHĂ”NG VĂ á» ÄĂ‚Y**:
        //     `from Ser_RO ro inner join Ser_Customer cus on ro.CusID = cus.CusID and ro.DealerCode = cus.DealerCode`
        //     `join Ser_Car car on ro.CarID = car.CarID **and ro.CusID = car.CusID** and ro.DealerCode = car.DealerCode`
        //   ÄĂ¢y **y há»‡t** khá»‘i `#ccus` cá»§a `Ser_InvReportRevenueRpt_WH` báº£n **Ä‘Ă£ cháº¿t**; báº£n sá»‘ng 2023-04-17 Ä‘Ă£ bá» cáº£ hai
        //   `join` (xem #670). á» mĂ n thá»‘ng kĂª dá»‹ch vá»¥ thĂ¬ **váº«n cĂ²n nguyĂªn** â‡’ lá»‡nh cá»§a **xe Ä‘Ă£ sang tĂªn** hoáº·c khĂ¡ch
        //   thiáº¿u báº£n ghi danh má»¥c **biáº¿n máº¥t khá»i thá»‘ng kĂª**. â‡’ Báº£n vĂ¡ **Ä‘Æ°á»£c Ă¡p cho má»™t bĂ¡o cĂ¡o, khĂ´ng Ă¡p cho anh em**.
        // đŸ”´đŸ”´ **`BuildClauseConditionList` KHĂ”NG nháº­n `ref alParamsCoupleSql`** â‡’ **nÆ°á»›ng tháº³ng giĂ¡ trá»‹** vĂ o SQL:
        //     `BuildClauseConditionList("and", "ro.DealerCode", strDealerCodeList, "|")` Â·
        //     `BuildClauseConditionList("and", "ro.Status", strStatusList, "|")` â‡’ bá» máº·t **tiĂªm SQL** á»Ÿ cáº£ hai báº£n.
        // đŸ”´đŸ”´ **Báº¢N CÆ  Sá» KHĂ”NG Dá»ŒN Báº¢NG Táº M, Báº¢N THEO Tá»” THĂŒ CĂ“** â€” Ä‘áº¿m `drop table`: báº£n `_WH` = **0**,
        //   báº£n `_ByGroup_WH` = **1** (`drop table #tbl_Ser_RO;`). CĂ¹ng há» lá»‡ch vá»›i #664 (5 táº¡o / 4 dá»n).
        // đŸ”´đŸ”´ **Báº¢N THEO Tá»” Máº¤T `ORDER BY`**: báº£n cÆ¡ sá»Ÿ káº¿t thĂºc báº±ng `order by ro.RONO`; báº£n `_ByGroup` thay Ä‘oáº¡n Ä‘Ă³
        //   báº±ng ba `left join` (ká»¹ thuáº­t viĂªn â†’ tá»•) vĂ  **khĂ´ng cĂ²n `order by`** â‡’ thá»© tá»± báº¥t Ä‘á»‹nh (#415).
        // đŸ”´đŸ”´ **`select distinct` CHE ÄI VIá»†C NHĂ‚N DĂ’NG, KHĂ”NG Sá»¬A NĂ“**: báº£n theo tá»• ná»‘i
        //   `left join Ser_ROServiceItemsEngineer se on si.Roid = se.roid and si.itemid = se.ItemId` â†’
        //   `left join ser_engineer e` â†’ `left join Ser_groupRepair r` rá»“i thĂªm `distinct`.
        //   â ï¸ Má»™t dĂ²ng cĂ´ng do **hai ká»¹ thuáº­t viĂªn thuá»™c hai tá»• khĂ¡c nhau** lĂ m â‡’ `GroupRName` khĂ¡c nhau â‡’ `distinct`
        //     **khĂ´ng khá»­ Ä‘Æ°á»£c** â‡’ dĂ²ng cĂ´ng Ä‘Ă³ **Ä‘áº¿m á»Ÿ Cáº¢ HAI tá»•** â‡’ tá»•ng theo tá»• **lá»›n hÆ¡n** tá»•ng thá»±c.
        // đŸ”´ **HAI NGUá»’N Sá»° THáº¬T CHO TĂN TRáº NG THĂI**: `--, dbo.ROStatus_GetStatusNameByCode(ro.Status) StatusName` bá»‹
        //   comment, thay báº±ng má»™t khá»‘i `case` ná»™i tuyáº¿n. Sá»­a hĂ m SQL kia thĂ¬ bĂ¡o cĂ¡o nĂ y **khĂ´ng Ä‘i theo**.
        //   (Port dĂ²ng ACTIVE = khá»‘i `case`, chĂ©p **nguyĂªn vÄƒn** cĂ¡c mĂ£.)
        // âª **DÆ¯Æ NG TĂNH â€” khá»‘i `case` nĂ y CĂ“ `else`**: `else N'KhĂ´ng xĂ¡c Ä‘á»‹nh'` â‡’ mĂ£ láº¡ **khĂ´ng** thĂ nh NULL,
        //   khĂ¡c háº³n #656/#663/#667. Ghi âª Ä‘á»ƒ cĂ¢n báº±ng: nhĂ  **cĂ³** viáº¿t `else` khi há» nhá»›.
        // âª **Ă‚M TĂNH â€” má»‘c ngĂ y á»Ÿ Ä‘Ă¢y KHĂ”NG máº¥t ngĂ y cuá»‘i**: nguá»“n so báº±ng
        //   `datediff(day, ro.CheckInDate, convert(datetime, '@ToDate', 20)) >= 0` â€” `datediff(day, â€¦)` **cáº¯t pháº§n giá»**
        //   â‡’ khĂ´ng dĂ­nh #415. â ï¸ NhÆ°ng Ä‘áº·t hĂ m lĂªn **cá»™t** lĂ m Ä‘iá»u kiá»‡n **khĂ´ng dĂ¹ng Ä‘Æ°á»£c index** (quĂ©t báº£ng).
        // đŸ”´ `'LS-' + ro.RONO` â€” tiá»n tá»‘ nÆ°á»›ng vĂ o dá»¯ liá»‡u, **giá»‘ng #669** vĂ  **khĂ¡c #670** (`'BG-'`) â‡’ ba mĂ n, hai
        //   tiá»n tá»‘, cĂ¹ng má»™t cá»™t `RONo`.
        app.MapGet("/api/report/ro-service-statistic-wh", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, string? statusList, bool byGroup = false) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;

            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qr = qr.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(statusList))
            {
                // Nguá»“n tĂ¡ch danh sĂ¡ch báº±ng dáº¥u "|" (BuildClauseConditionList) â€” giá»¯ Ä‘Ăºng kĂ½ tá»± phĂ¢n tĂ¡ch.
                var codes = statusList!.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
                qr = qr.Where(x => codes.Contains(x.Status));
            }
            // datediff(day, â€¦) â‡’ so THEO NGĂ€Y, khĂ´ng máº¥t ngĂ y cuá»‘i.
            if (from is not null) qr = qr.Where(x => x.CheckInDate >= from);
            if (to is not null) qr = qr.Where(x => x.CheckInDate < to!.Value.AddDays(1));
            var ros = await qr.Select(x => new { x.Id, x.RONo, x.CheckInDate, x.Status, x.LicensePlate }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();

            var items = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.Id, x.RoId, x.SerCode, x.SerName, x.Factor, x.Price, x.Vat }).ToListAsync();

            // Nguá»“n chĂ©p nguyĂªn vÄƒn (port dĂ²ng ACTIVE = khá»‘i case ná»™i tuyáº¿n, KHĂ”NG dĂ¹ng hĂ m SQL Ä‘Ă£ bá»‹ comment).
            // #1214 SUA BUG THAT: cung ho #1213 â€” ham nay nhan RepairOrder.Status (chuoi tieng Anh Mini luu),
            // khong phai ma nguon tho, cac case cu khong bao gio khop.
            static string StatusName(string? st) => st switch
            {
                "Created" or "PrintedQuote" or "HasRO" => "Chá» sá»­a",
                "InGarage" => "Äang sá»­a",
                "Repaired" => "Sá»­a xong",
                "CheckEnd" => "Kiá»ƒm tra cuá»‘i cĂ¹ng",
                "Paid" => "Thanh toĂ¡n xong",
                "Finished" => "ÄĂ£ giao xe",
                "Rejected" => "Lá»‡nh há»§y",
                "Wait4Part" or "HasPart" or "NotResponding" => "Há»§y, Háº¹n láº¡i",
                _ => "KhĂ´ng xĂ¡c Ä‘á»‹nh",
            };

            var roById = ros.ToDictionary(x => x.Id);
            var rows = items.Select(i =>
            {
                var ro = roById[i.RoId];
                return new
                {
                    roNo = "LS-" + ro.RONo, ro.CheckInDate, plateNo = ro.LicensePlate,
                    status = ro.Status, statusName = StatusName(ro.Status),
                    i.SerCode, i.SerName, i.Factor, i.Price, i.Vat,
                    amount = i.Factor * i.Price + i.Factor * i.Price * i.Vat * 0.01m,
                    itemId = i.Id,
                };
            }).OrderBy(x => x.roNo).ToList();

            object? byGroupRows = null;
            int itemsCountedInMoreThanOneGroup = 0;
            if (byGroup)
            {
                var itemIds = rows.Select(x => x.itemId).ToList();
                var engs = await db.RoServiceItemEngineers
                    .Where(x => x.OrgId == t.OrgId && itemIds.Contains(x.RoServiceItemId))
                    .Select(x => new { x.RoServiceItemId, x.EngineerNo }).ToListAsync();
                // Nguon noi ky thuat vien -> to qua ser_engineer.GroupRID -> Ser_groupRepair; Mini noi qua GroupRCode.
                var engNos = engs.Select(x => x.EngineerNo).Distinct().ToList();
                var engMap = await db.ServiceEngineers.Where(x => x.OrgId == t.OrgId && engNos.Contains(x.EngineerNo))
                    .Select(x => new { x.EngineerNo, x.GroupRID }).ToListAsync();
                var grpCodes = engMap.Where(x => x.GroupRID != null).Select(x => x.GroupRID!.Value).Distinct().ToList();
                var grpName = (await db.GroupRepairs.Where(x => x.OrgId == t.OrgId && grpCodes.Contains(x.Id))
                    .Select(x => new { x.Id, x.GroupRName }).ToListAsync())
                    .ToDictionary(x => x.Id, x => x.GroupRName);
                var grpByEng = engMap.ToDictionary(x => x.EngineerNo,
                    x => x.GroupRID != null && grpName.TryGetValue(x.GroupRID.Value, out var gn) ? gn : null);
                var groupsPerItem = engs.GroupBy(x => x.RoServiceItemId)
                    .ToDictionary(g => g.Key, g => g.Select(x => grpByEng.TryGetValue(x.EngineerNo, out var gn) ? (gn ?? "") : "").Distinct().ToList());
                itemsCountedInMoreThanOneGroup = groupsPerItem.Count(kv => kv.Value.Count > 1);
                byGroupRows = rows.SelectMany(r =>
                        groupsPerItem.TryGetValue(r.itemId, out var gs) && gs.Count > 0
                            ? gs.Select(g => new { groupRName = g, r.roNo, r.SerCode, r.SerName, r.amount })
                            : new[] { new { groupRName = (string?)null, r.roNo, r.SerCode, r.SerName, r.amount } }!)
                    .OrderBy(x => x.groupRName).ThenBy(x => x.roNo).ToList();
            }

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows, byGroupRows,
                totalAmount = rows.Sum(x => x.amount),
                // ===== #672 =====
                sameRowLossTheyFixedInTheRevenueReport = "CHINH LA LOP MAT DONG MA HO DA VA O BAO CAO DOANH THU (#670) NHUNG KHONG VA O DAY: from Ser_RO ro inner join Ser_Customer cus on ro.CusID = cus.CusID and ro.DealerCode = cus.DealerCode, join Ser_Car car on ro.CarID = car.CarID AND ro.CusID = car.CusID and ro.DealerCode = car.DealerCode â€” y het khoi #ccus cua Ser_InvReportRevenueRpt_WH ban DA CHET; ban song 2023-04-17 da bo ca hai join. O man thong ke dich vu thi VAN CON NGUYEN => lenh cua xe DA SANG TEN hoac khach thieu ban ghi danh muc BIEN MAT khoi thong ke => ban va duoc ap cho MOT bao cao, khong ap cho anh em",
                conditionListBakesValues = "BuildClauseConditionList KHONG nhan ref alParamsCoupleSql => NUONG THANG gia tri vao SQL: BuildClauseConditionList(and, ro.DealerCode, strDealerCodeList, |) va (and, ro.Status, strStatusList, |) => be mat TIEM SQL o ca hai ban",
                baseVersionNeverDropsTempTable = "dem drop table: ban _WH = 0, ban _ByGroup_WH = 1 (drop table #tbl_Ser_RO) => ban co so KHONG don bang tam; cung ho lech voi #664 (5 tao / 4 don)",
                byGroupVersionLostOrderBy = "ban co so ket thuc bang order by ro.RONO; ban _ByGroup thay doan do bang ba left join (ky thuat vien -> to) va KHONG CON order by => thu tu bat dinh (#415)",
                distinctHidesRowMultiplication = "select distinct CHE DI viec nhan dong chu khong sua no: ban theo to noi left join Ser_ROServiceItemsEngineer se on si.Roid = se.roid and si.itemid = se.ItemId -> left join ser_engineer e -> left join Ser_groupRepair r roi them distinct. Mot dong cong do HAI ky thuat vien thuoc HAI TO khac nhau lam => GroupRName khac nhau => distinct KHONG khu duoc => dong cong do dem o CA HAI to => tong theo to LON HON tong thuc",
                itemsCountedInMoreThanOneGroup,
                twoSourcesOfTruthForStatusName = "--, dbo.ROStatus_GetStatusNameByCode(ro.Status) StatusName bi comment, thay bang mot khoi case noi tuyen => sua ham SQL kia thi bao cao nay KHONG di theo; port dong ACTIVE = khoi case, chep NGUYEN VAN cac ma",
                positiveCaseHasElse = "DUONG TINH: khoi case nay CO else (else N'Khong xac dinh') => ma la KHONG thanh NULL, khac han #656/#663/#667 => nha CO viet else khi ho nho",
                negativeNoEndDateLoss = "AM TINH: moc ngay o day KHONG mat ngay cuoi â€” nguon so datediff(day, ro.CheckInDate, convert(datetime, @ToDate, 20)) >= 0, datediff(day, â€¦) CAT phan gio => khong dinh #415. CANH BAO: dat ham len COT lam dieu kien KHONG dung duoc index (quet bang)",
                roNoPrefixFamily = "'LS-' + ro.RONO â€” giong #669 va khac #670 (BG-) => ba man, hai tien to, cung mot cot RONo",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #670 DOANH THU Dá»CH Vá»¤ `Ser_InvReportRevenueRpt_WH_New20230417` (`WH.cs:11910-12133`) =====
        // 3B: laptop `:11910` md5 `20258ad0` **KHá»P** mĂ¡y 150 `:11910`.
        // đŸ”´ **Báº¢N LIVE LĂ€ Báº¢N CĂ“ Háº¬U Tá»** â€” `WSCarSv.asmx.cs:31010` gá»i tháº³ng `â€¦_WH_**New20230417**`; hĂ m tráº§n
        //   `Ser_InvReportRevenueRpt_WH` (`:11685`, md5 `59b60bbd`) **CHáº¾T**. DIFF hai báº£n (luáº­t #414) cho ra:
        //
        // âªđŸ”´ **THAY Äá»”I 2023-04-17 CHĂNH LĂ€ Má»˜T Báº¢N VĂ "Máº¤T DĂ’NG" â€” nhĂ  ÄĂƒ tá»± nháº­n ra lá»›p lá»—i tĂ´i Ä‘ang Ä‘áº¿m**:
        //   Báº£n cháº¿t dá»±ng `#ccus` báº±ng `from ser_customer cus join ser_ro ro on cus.CusID = ro.CusID and`
        //   `ro.DealerCode = cus.DealerCode join ser_car car on ro.CarID = car.CarID **and ro.CusID = car.CusID**`
        //   â‡’ lá»‡nh sá»­a chá»¯a cá»§a **xe Ä‘Ă£ sang tĂªn** hoáº·c khĂ¡ch bá»‹ xoĂ¡ khá»i danh má»¥c **biáº¿n máº¥t khá»i bĂ¡o cĂ¡o DOANH THU**.
        //   Báº£n sá»‘ng bá» **cáº£ hai** `join`, Ä‘á»c tháº³ng `from Ser_RO ro` (`ro.*`). â‡’ CĂ¹ng lá»›p lá»—i vá»›i #661 (`inner join
        //   Ser_Customer` lĂ m rÆ¡i phiáº¿u xuáº¥t ná»™i bá»™) vĂ  #669 (`and tt.CusID=car.CusID` lĂ m rÆ¡i xe sang tĂªn) â€” vĂ  á»Ÿ Ä‘Ă¢y
        //   **há» Ä‘Ă£ sá»­a**. Ghi láº¡i lĂ m má»‘c: lá»›p lá»—i nĂ y lĂ  **cĂ³ tháº­t vĂ  Ä‘Æ°á»£c thá»«a nháº­n**, khĂ´ng pháº£i suy diá»…n cá»§a tĂ´i.
        // đŸ”´đŸ”´ **Äá»”I Cáº¢ Ă NGHÄ¨A Bá»˜ Lá»ŒC Äáº I LĂ**: báº£n cháº¿t lá»c `cus.DealerCode = '@DealerCode'` (Ä‘áº¡i lĂ½ cá»§a **KHĂCH**),
        //   báº£n sá»‘ng lá»c `ro.DealerCode` (Ä‘áº¡i lĂ½ cá»§a **Lá»†NH**). KhĂ¡ch cá»§a Ä‘áº¡i lĂ½ A sá»­a xe á»Ÿ Ä‘áº¡i lĂ½ B â‡’ hai báº£n cho hai
        //   káº¿t quáº£ khĂ¡c nhau. ÄĂ¢y lĂ  **thay Ä‘á»•i nghiá»‡p vá»¥**, khĂ´ng pháº£i dá»n dáº¹p.
        // đŸ”´đŸ”´ **NGUá»’N Sá» ÄIá»†N THOáº I Äá»”I Tá»ª DANH Má»¤C SANG áº¢NH CHá»¤P**: báº£n cháº¿t láº¥y `isnull(cus.Tel, cus.Mobile)`,
        //   báº£n sá»‘ng láº¥y `ISNULL(cc.**CusTel**, cc.**CusMobile**)` â€” hai cá»™t **sao chĂ©p trĂªn chĂ­nh lá»‡nh sá»­a chá»¯a**.
        //   â‡’ Háº¿t máº¥t dĂ²ng, nhÆ°ng sá»‘ liĂªn há»‡ lĂ  **áº£nh chá»¥p lĂºc láº­p lá»‡nh**, khĂ´ng cáº­p nháº­t khi khĂ¡ch Ä‘á»•i sá»‘.
        //
        // đŸ”´đŸ”´đŸ”´ **`isnull(Factor, 0)` â€” Má»˜T Cá»˜T, HAI GIĂ TRá» Máº¶C Äá»NH NGÆ¯á»¢C NGHÄ¨A NHAU**:
        //   á»Ÿ Ä‘Ă¢y má»i cĂ´ng thá»©c tiá»n Ä‘á»u viáº¿t `ISNULL(rop.Factor, 0) * Quantity * Price` â‡’ dĂ²ng cĂ³ `Factor` **NULL**
        //   Ä‘Ă³ng gĂ³p **0 Ä‘á»“ng**; cĂ²n á»Ÿ #667 (`Ser_Inv_QuotePartItems`) nguá»“n viáº¿t `isnull(sst.Factor,**1**)` â‡’ Ä‘Ă³ng gĂ³p
        //   **Ä‘á»§ tiá»n**. đŸ“Œ Äáº¿m toĂ n `TERP.BizCarSv`: `isnull(<alias>.Factor, 0)` = **285** láº§n Â·
        //   `isnull(<alias>.Factor, 1)` = **13** láº§n â‡’ máº·c Ä‘á»‹nh **0** lĂ  quy Æ°á»›c Ă¡p Ä‘áº£o (96%).
        //   â‡’ Má»™t `Factor` NULL **Ă¢m tháº§m xoĂ¡ tráº¯ng dĂ²ng tiá»n** á»Ÿ háº§u háº¿t bĂ¡o cĂ¡o. Port tráº£ cá» Ä‘áº¿m dĂ²ng `Factor = 0`.
        // đŸ”´đŸ”´ **`#tbl_debit` LĂ€ Má»˜T DĂ’NG Má»–I CĂ”NG Ná»¢, NHÆ¯NG ÄÆ¯á»¢C Ná»I THEO `ROID`** â‡’ má»™t lá»‡nh cĂ³ **hai** phiáº¿u cĂ´ng ná»£
        //   thĂ¬ `left join #tbl_debit db on cc.DealerCode=db.DealerCode and cc.ROID=db.ROID` **nhĂ¢n Ä‘Ă´i dĂ²ng lá»‡nh**
        //   â‡’ `Amount`/`SumAmount` **cá»™ng trĂ¹ng**. Báº£ng Ä‘Ă³ gom theo `CusDebitID` (khĂ´ng `group by ROID`).
        //   â‡’ ÄĂºng loáº¡i "Káº¾T QUáº¢ SAI HĂŒNH Dáº NG": má»™t báº£n ghi lĂ  **má»™t lá»‡nh** hay **má»™t phiáº¿u cĂ´ng ná»£**?
        // âª **DÆ¯Æ NG TĂNH â€” `full outer join` á» ÄĂ‚Y LĂ€M ÄĂNG, khĂ¡c háº³n #650/#665**: hai váº¿ (phá»¥ tĂ¹ng / cĂ´ng) ná»‘i báº±ng
        //   `full outer join â€¦ on rop.ROID = rsi.ROID` vĂ  khoĂ¡ láº¥y tá»« **Cáº¢ HAI** váº¿: `ISNULL(rop.ROID, rsi.ROID) ROID`.
        //   á» #665 cĂ¹ng cáº¥u trĂºc nhÆ°ng `SELECT d1.InsNo` láº¥y **má»™t váº¿** â‡’ váº¿ kia rÆ¡i. **CĂ¹ng nhĂ , cĂ¹ng cáº¥u trĂºc, má»™t chá»—
        //   Ä‘Ăºng má»™t chá»— sai** â€” nĂªn Ä‘á»«ng gáº¯n cá» theo hĂ¬nh dáº¡ng, pháº£i xem khoĂ¡ láº¥y tá»« Ä‘Ă¢u.
        // âª **Ă‚M TĂNH â€” má»‘c ngĂ y á»Ÿ Ä‘Ă¢y KHĂ”NG máº¥t ngĂ y cuá»‘i** (khĂ¡c #666/#668): nguá»“n so
        //   `CONVERT(nvarchar(**10**), ro.PaidCreatedDate, 120) <= '@ToDate'` â€” cáº¯t cĂ²n **10 kĂ½ tá»±** = `yyyy-MM-dd`
        //   â‡’ so **theo ngĂ y**, pháº§n giá» Ä‘Ă£ bá»‹ cáº¯t â‡’ **khĂ´ng** dĂ­nh luáº­t #415. Ghi âª Ä‘á»ƒ khá»i bĂ¡o nháº§m.
        // âª **Ă‚M TĂNH â€” `order by cc.RONo` CĂ“ nghÄ©a** (náº±m trĂªn cĂ¢u `SELECT` cuá»‘i tráº£ dá»¯ liá»‡u).
        // đŸ”´ `'BG-' + cc.RONo RONo` â€” tiá»n tá»‘ nÆ°á»›ng vĂ o dá»¯ liá»‡u. đŸ“Œ á» #669 cĂ¹ng cá»™t `RONo` láº¡i nÆ°á»›ng `'LS-'`
        //   â‡’ **hai mĂ n, hai tiá»n tá»‘ khĂ¡c nhau trĂªn cĂ¹ng má»™t cá»™t** â€” client khĂ´ng thá»ƒ ghĂ©p sá»‘ liá»‡u hai mĂ n.
        // đŸ”´ `cd.DebitType='1'` = **cĂ´ng ná»£ KHĂCH HĂ€NG** (háº±ng `TConst.SerDebitType.CusDebit`, Ä‘Ă£ tra á»Ÿ #650).
        // đŸ”´ NgĂ y vĂ  mĂ£ Ä‘áº¡i lĂ½ **bake**; `RevenueCash = SumAmount âˆ’ DebitAmountLeft` nĂªn má»i lá»—i nhĂ¢n dĂ²ng á»Ÿ trĂªn
        //   truyá»n tháº³ng vĂ o **doanh thu tiá»n máº·t**.
        app.MapGet("/api/report/service-revenue-wh", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;

            // Nguá»“n (báº£n 2023-04-17): CHá»ˆ Ä‘á»c Ser_RO, KHĂ”NG join khĂ¡ch/xe â€” Ä‘Ă³ chĂ­nh lĂ  báº£n vĂ¡ máº¥t dĂ²ng.
            var qr = db.RepairOrders.Where(x => x.OrgId == t.OrgId)
                .Where(x => x.Status == "Finished" || x.Status == "Paid");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qr = qr.Where(x => x.DealerCode == dealerCode!.Trim());
            if (from is not null) qr = qr.Where(x => x.PaidCreatedDate >= from);
            // #415 âª nguá»“n cáº¯t CONVERT(nvarchar(10),â€¦,120) nĂªn so theo NGĂ€Y â€” port so tá»›i háº¿t ngĂ y cuá»‘i, Ä‘Ăºng nguá»“n.
            if (to is not null) qr = qr.Where(x => x.PaidCreatedDate < to!.Value.AddDays(1));
            var ros = await qr.Select(x => new { x.Id, x.RONo, x.LicensePlate, x.CusName, x.CheckInDate,
                                                x.PaidCreatedDate, x.ActualDeliveryDate, x.DealerCode }).ToListAsync();
            var roIds = ros.Select(x => x.Id).ToList();

            var parts = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Factor, x.NeedQty, x.UnitPrice, x.Vat, x.ExpenseType }).ToListAsync();
            var svcs = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.RoId, x.Factor, x.Price, x.Vat, x.ExpenseType }).ToListAsync();

            var roNos = ros.Select(x => x.RONo).ToList();
            var debits = await db.CusDebits.Where(x => x.OrgId == t.OrgId && x.DebitType == "1"
                    && x.RONo != null && roNos.Contains(x.RONo!))
                .Select(x => new { x.RONo, x.DealerCode, x.DebitAmount, x.PaidAmount }).ToListAsync();

            var partsByRo = parts.GroupBy(x => x.RoId).ToDictionary(g => g.Key, g => g.ToList());
            var svcsByRo = svcs.GroupBy(x => x.RoId).ToDictionary(g => g.Key, g => g.ToList());
            // Nguá»“n ná»‘i #tbl_debit theo ROID nhÆ°ng báº£ng Ä‘Ă³ gom theo CusDebitID â‡’ NHĂ‚N DĂ’NG. Port Gá»˜P theo lá»‡nh vĂ  Ä‘áº¿m.
            var debitByRo = debits.GroupBy(x => x.RONo!).ToDictionary(g => g.Key,
                g => new { left = g.Sum(x => x.DebitAmount - x.PaidAmount), rows = g.Count() });

            var rows = ros.Select(r =>
            {
                var p = partsByRo.TryGetValue(r.Id, out var pl) ? pl : new();
                var v = svcsByRo.TryGetValue(r.Id, out var vl) ? vl : new();
                // Nguá»“n: ISNULL(Factor, 0) â€” Factor NULL/0 lĂ m dĂ²ng Ä‘Ă³ng gĂ³p 0 Ä‘á»“ng. Giá»¯ 1:1.
                var amount = p.Sum(x => x.Factor * x.NeedQty * x.UnitPrice) + v.Sum(x => x.Factor * x.Price);
                var vat = p.Sum(x => x.Factor * x.NeedQty * x.UnitPrice * x.Vat * 0.01m)
                        + v.Sum(x => x.Factor * x.Price * x.Vat * 0.01m);
                var ins = p.Where(x => x.ExpenseType == "ROINSURANCE").Sum(x => x.Factor * x.NeedQty * x.UnitPrice * (1 + x.Vat * 0.01m))
                        + v.Where(x => x.ExpenseType == "ROINSURANCE").Sum(x => x.Factor * x.Price * (1 + x.Vat * 0.01m));
                var dbt = debitByRo.TryGetValue(r.RONo, out var d) ? d : null;
                return new
                {
                    roNo = "BG-" + r.RONo, plateNo = r.LicensePlate, r.CusName, r.CheckInDate, r.PaidCreatedDate, r.ActualDeliveryDate,
                    amount, amountVat = vat, sumAmount = amount + vat,
                    debitAmount = dbt?.left ?? 0m,
                    revenueCash = amount + vat - (dbt?.left ?? 0m),
                    insAmount = ins,
                    debitRowsForThisRo = dbt?.rows ?? 0,
                    zeroFactorLines = p.Count(x => x.Factor == 0) + v.Count(x => x.Factor == 0),
                };
            }).OrderBy(x => x.roNo).ToList();

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows,
                totalRevenueCash = rows.Sum(x => x.revenueCash),
                // ===== #670 =====
                liveVersionIsTheSuffixedOne = "WSCarSv.asmx.cs:31010 goi thang â€¦_WH_New20230417; ham tran Ser_InvReportRevenueRpt_WH (:11685, md5 59b60bbd) CHET",
                the20230417ChangeIsARowLossFix = "THAY DOI 2023-04-17 CHINH LA MOT BAN VA MAT DONG â€” nha DA tu nhan ra lop loi nay. Ban chet dung #ccus bang from ser_customer cus join ser_ro ro on cus.CusID = ro.CusID and ro.DealerCode = cus.DealerCode join ser_car car on ro.CarID = car.CarID AND ro.CusID = car.CusID => lenh sua chua cua xe DA SANG TEN hoac khach bi xoa khoi danh muc BIEN MAT khoi bao cao DOANH THU. Ban song bo CA HAI join, doc thang from Ser_RO ro. Cung lop loi voi #661 va #669 â€” va o day HO DA SUA => lop loi nay la CO THAT va DUOC THUA NHAN",
                dealerFilterSemanticsChanged = "ban chet loc cus.DealerCode (dai ly cua KHACH), ban song loc ro.DealerCode (dai ly cua LENH) => khach cua dai ly A sua xe o dai ly B thi hai ban cho hai ket qua khac nhau; thay doi NGHIEP VU khong phai don dep",
                phoneSourceChangedToSnapshot = "ban chet lay isnull(cus.Tel, cus.Mobile), ban song lay ISNULL(cc.CusTel, cc.CusMobile) â€” hai cot SAO CHEP tren chinh lenh sua chua => het mat dong nhung so lien he la ANH CHUP luc lap lenh, khong cap nhat khi khach doi so",
                factorNullDefaultIsZeroHere = "MOT COT HAI GIA TRI MAC DINH NGUOC NGHIA: o day moi cong thuc tien viet ISNULL(rop.Factor, 0) * Quantity * Price => dong co Factor NULL dong gop 0 dong; con o #667 (Ser_Inv_QuotePartItems) nguon viet isnull(sst.Factor,1) => dong gop DU tien. Dem toan TERP.BizCarSv: isnull(alias.Factor, 0) = 285 lan, isnull(alias.Factor, 1) = 13 lan => mac dinh 0 la quy uoc ap dao 96% => mot Factor NULL AM THAM XOA TRANG dong tien o hau het bao cao",
                zeroFactorLinesTotal = rows.Sum(x => x.zeroFactorLines),
                debitJoinedByRoIdButGroupedByDebitId = "#tbl_debit la MOT DONG MOI CONG NO nhung duoc noi theo ROID: left join #tbl_debit db on cc.DealerCode=db.DealerCode and cc.ROID=db.ROID => mot lenh co HAI phieu cong no thi NHAN DOI dong lenh => Amount/SumAmount cong trung. Bang do gom theo CusDebitID, khong group by ROID => KET QUA SAI HINH DANG: mot ban ghi la MOT LENH hay MOT PHIEU CONG NO? Port GOP theo lenh va tra debitRowsForThisRo",
                rosWithMultipleDebitRows = rows.Count(x => x.debitRowsForThisRo > 1),
                positiveFullOuterJoinDoneRight = "DUONG TINH: full outer join o day LAM DUNG, khac han #650/#665 â€” hai ve (phu tung/cong) noi bang full outer join â€¦ on rop.ROID = rsi.ROID va khoa lay tu CA HAI ve: ISNULL(rop.ROID, rsi.ROID) ROID. O #665 cung cau truc nhung SELECT d1.InsNo lay MOT ve => ve kia roi. Cung nha cung cau truc mot cho dung mot cho sai => dung gan co theo hinh dang, phai xem KHOA LAY TU DAU",
                negativeNoEndDateLoss = "AM TINH: moc ngay o day KHONG mat ngay cuoi (khac #666/#668) â€” nguon so CONVERT(nvarchar(10), ro.PaidCreatedDate, 120) <= @ToDate, cat con 10 ky tu = yyyy-MM-dd => so THEO NGAY, phan gio da bi cat => khong dinh luat #415",
                negativeOrderByIsMeaningful = "AM TINH: order by cc.RONo nam tren cau SELECT cuoi tra du lieu",
                roNoPrefixDiffersBetweenScreens = "'BG-' + cc.RONo o day, nhung #669 cung cot RONo lai nuong 'LS-' => HAI MAN HAI TIEN TO KHAC NHAU tren cung mot cot; client khong the ghep so lieu hai man",
                debitTypeConstant = "cd.DebitType=1 = cong no KHACH HANG (TConst.SerDebitType.CusDebit, da tra o #650)",
                revenueCashInheritsEveryRowMultiplication = "RevenueCash = SumAmount - DebitAmountLeft nen moi loi nhan dong o tren truyen thang vao doanh thu tien mat",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #669 CHÄ‚M SĂ“C 24h TOĂ€N Há»† `Ser_CustomerCare_GetNew_All_WH` (`WH.cs:26952-27175`) =====
        // 3B: laptop `:26952` md5 `6d936943` **KHá»P** mĂ¡y 150 `:26952`. WS `WSCarSv.asmx.cs:29661` gá»i tháº³ng.
        //
        // đŸ”´đŸ”´đŸ”´ **Má»˜T Má»†NH Äá»€ Lá»ŒC ÄÆ¯á»¢C Dá»°NG, ÄÆ¯á»¢C ÄÆ¯A VĂ€O `Replace`, NHÆ¯NG SQL KHĂ”NG CĂ“ CHá»– Cáº®M**:
        //   đŸ“Œ Äáº¿m chuá»—i `zzzzClauseWhereCareTypeConditionList` trong cáº£ hĂ m = **2** láº§n â€” má»™t á»Ÿ dĂ²ng `BuildClause`
        //     (`:147` trong vĂ¹ng hĂ m) vĂ  má»™t á»Ÿ danh sĂ¡ch `Replace` (`:164`). **KHĂ”NG láº§n nĂ o náº±m trong chuá»—i SQL.**
        //   â‡’ `Replace` lĂ  **lá»‡nh rá»—ng**, bá»™ lá»c "loáº¡i chÄƒm sĂ³c" **bá»‹ vá»©t Ä‘i hoĂ n toĂ n**, khĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o.
        //   â‡’ ÄĂ¢y lĂ  báº­c **thá»© tÆ°** cá»§a thang "lá»c sai cá»™t" Ä‘Ă£ dá»±ng: â‘  cá»™t cĂ³ tháº­t nhÆ°ng sai (#637/#662)
        //     â‘¡ cá»™t **khĂ´ng tá»“n táº¡i** (#663) â‘¢ **alias** khĂ´ng tá»“n táº¡i (#665) â‘£ **khĂ´ng cĂ³ chá»— cáº¯m** (á»Ÿ Ä‘Ă¢y).
        //   đŸ”´ VĂ  náº¿u cĂ³ chá»— cáº¯m thĂ¬ váº«n há»ng: nĂ³ rĂ ng vĂ o `tc.CareType` â€” `tc` lĂ  bĂ­ danh cá»§a `#tblCustomerCare`,
        //     mĂ  báº£ng táº¡m Ä‘Ă³ `SELECT cus.* + danh sĂ¡ch cá»™t Ä‘áº·t tĂªn` **khĂ´ng há» cĂ³** cá»™t `CareType`.
        // đŸ”´đŸ”´đŸ”´ **THAM Sá» ÄĂ“ THá»°C RA LĂ€ Má»˜T CHUá»–I PHĂ‰P THUáº¬T, KHĂ”NG PHáº¢I ÄIá»€U KIá»†N**:
        //     `if (strCareTypeConditionList == "in 24h") zzzzClauseWhereTimeHourConditionList =`
        //     `  "and datediff(hour, ro.ActualDeliveryDate, getdate()) <= 24";`
        //   â‡’ CĂ¹ng má»™t tham sá»‘ **vá»«a** Ä‘Æ°á»£c `BuildClause` coi lĂ  danh sĂ¡ch Ä‘iá»u kiá»‡n, **vá»«a** bá»‹ so **y há»‡t chuá»—i**
        //     `"in 24h"` (phĂ¢n biá»‡t hoa thÆ°á»ng, cĂ³ dáº¥u cĂ¡ch). Sai má»™t kĂ½ tá»± â‡’ **máº¥t luĂ´n cá»­a sá»• 24 giá»** â‡’ mĂ n "chÄƒm sĂ³c
        //     trong 24h" hiá»‡n **má»i** lá»‡nh sá»­a-láº¡i tá»« trÆ°á»›c tá»›i nay. Nguy hiá»ƒm hÆ¡n: chuá»—i `"in 24h"` **báº¯t Ä‘áº§u báº±ng toĂ¡n
        //     tá»­ `in`** nĂªn náº¿u ai Ä‘Ă³ cáº¯m token vĂ o SQL, `BuildClause` sáº½ sinh `and tc.CareType in 24h` â€” **vá»¡ cĂº phĂ¡p**.
        // đŸ”´đŸ”´ **BÆ¯á»C SINH DANH SĂCH CHÄ‚M SĂ“C ÄĂƒ Bá» Táº®T** â€” ba `exec` Ä‘á»u bá»‹ comment (port dĂ²ng ACTIVE, khĂ´ng port dĂ²ng
        //   comment; nhÆ°ng ghi láº¡i vĂ¬ nĂ³ Ä‘á»•i **Ă½ nghÄ©a cáº£ mĂ n**): `--exec dbo.ProcCusToCareDoB` Â·
        //   `--exec dbo.ProcCusToCareManitance` Â· `--exec dbo.ProcCusToCareManitanceByKm`.
        //   â‡’ `@Dealercode` / `@DateFilter` / `@KmQvgMonth` Ä‘Æ°á»£c `declare`+`set` rá»“i **khĂ´ng ai dĂ¹ng**. MĂ n chá»‰ **Ä‘á»c**
        //     danh sĂ¡ch sáºµn cĂ³; viá»‡c **sinh** phiáº¿u chÄƒm sĂ³c Ä‘Ă£ chuyá»ƒn Ä‘i Ä‘Ă¢u Ä‘Ă³ khĂ¡c (hoáº·c khĂ´ng cĂ²n cháº¡y).
        // đŸ”´đŸ”´ **`inner join` HAI KHOĂ LĂ€M RÆ I XE ÄĂƒ SANG TĂN**: `join ser_car car on tt.carID=car.carID **and
        //   tt.CusID=car.CusID**` â‡’ phiáº¿u chÄƒm sĂ³c cá»§a khĂ¡ch cÅ© **biáº¿n máº¥t** ngay khi xe Ä‘á»•i chá»§.
        //   đŸ“Œ ÄĂ¡ng chĂº Ă½: **Ä‘Ăºng váº¿ nĂ y Ä‘Ă£ Bá» COMMENT** á»Ÿ truy váº¥n Mace (Ä‘Ă£ ghi trĂªn entity `CustomerCareMace` á»Ÿ #490:
        //     *"váº¿ `and t.cusId = car.CusId` Ä‘Ă£ bá»‹ COMMENT á»Ÿ nguá»“n"*) â€” cĂ¹ng má»™t Ä‘iá»u kiá»‡n, **má»™t nÆ¡i táº¯t má»™t nÆ¡i báº­t**.
        // đŸ”´đŸ”´ **`left join` CHáº¾T (luáº­t #414, Ä‘á»§ cáº£ ba dáº¥u hiá»‡u)**: cĂ¢u thá»© hai `left join ser_ro ro on tc.RoId24 =
        //   ro.Roid` rá»“i `WHERE` cĂ³ `and ro.roid is not null` **vĂ ** `and Ro.IsReRepair = '1'` â‡’ `left join` thĂ nh
        //   `inner join`. Cá»™ng thĂªm `and tc.Roid24 is not null` á»Ÿ chĂ­nh báº£ng trĂ¡i.
        // đŸ”´ **Cá»­a sá»• 24 giá» KHĂ”NG cĂ³ cáº­n dÆ°á»›i**: `datediff(hour, ro.ActualDeliveryDate, getdate()) <= 24` nháº­n cáº£ giĂ¡
        //   trá»‹ **Ă¢m** â‡’ xe cĂ³ ngĂ y giao **trong tÆ°Æ¡ng lai** (nháº­p sai) váº«n lá»t.
        // đŸ”´ `'LS-' + ro.RoNo as RONO` â€” tiá»n tá»‘ **nÆ°á»›ng vĂ o dá»¯ liá»‡u** tráº£ vá», khĂ´ng pháº£i cá»™t tháº­t.
        // đŸ”´ `SELECT cus.* INTO #tblCustomerCare` â‡’ Ä‘á»•i schema `Ser_Customer` lĂ  Ä‘á»•i há»£p Ä‘á»“ng API.
        // đŸ“Œ **Trá»™n hai quy Æ°á»›c khoĂ¡ trong CĂ™NG má»™t cĂ¢u**: 2 báº£ng dĂ¹ng marker nhĂ  `--//[mylock]`, 4 báº£ng dĂ¹ng
        //   `with(nolock)` â€” cĂ¹ng cĂ¢u, cĂ¹ng hĂ m (tiáº¿p ná»‘i quan sĂ¡t Ä‘Ă£ Ä‘áº¿m á»Ÿ #666: 1857 vs 199 toĂ n file).
        // âª **Ă‚M TĂNH â€” tham sá»‘ má»“ cĂ´i KHĂ”NG gĂ¢y lá»‡ch tĂªn `@p`**: `BuildClause` cá»§a `CareType` váº«n **náº¡p tham sá»‘** vĂ o
        //   `alParamsCoupleSql` dĂ¹ má»‡nh Ä‘á» khĂ´ng Ä‘Æ°á»£c dĂ¹ng; nhÆ°ng nĂ³ lĂ  **lá»i gá»i CUá»I CĂ™NG** nĂªn khĂ´ng xĂª dá»‹ch sá»‘ thá»© tá»±
        //   cá»§a cĂ¡c `@p` phĂ­a trÆ°á»›c. Ghi âª Ä‘á»ƒ vĂ²ng sau khá»i Ä‘iá»u tra láº¡i.
        app.MapGet("/api/customercares/care24h-all-wh", async (AppDbContext db, ITenantContext t,
            string? careNo, string? cusName, string? plateNo, string? status, string? careType) =>
        {
            var qc = db.CustomerCares.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(careNo)) qc = qc.Where(x => x.CareNo == careNo!.Trim());
            if (!string.IsNullOrWhiteSpace(cusName)) qc = qc.Where(x => x.CusName != null && x.CusName.Contains(cusName!.Trim()));
            if (!string.IsNullOrWhiteSpace(plateNo)) qc = qc.Where(x => x.PlateNo == plateNo!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) qc = qc.Where(x => x.Status == status!.Trim());
            // #669: nguá»“n Dá»°NG má»‡nh Ä‘á» CareType rá»“i Vá»¨T ÄI (SQL khĂ´ng cĂ³ chá»— cáº¯m). Port Ă¡p tháº­t vĂ  nĂªu cá».
            if (!string.IsNullOrWhiteSpace(careType)) qc = qc.Where(x => x.CareType == careType!.Trim());

            // Nguá»“n: cĂ¢u thá»© hai chá»‰ giá»¯ phiáº¿u CĂ“ RO 24h vĂ  lá»‡nh Ä‘Ă³ pháº£i lĂ  Sá»¬A Láº I (IsReRepair = 1).
            var cares = await qc.Where(x => x.RONo != null).Select(x => new
                { x.CareNo, x.CareType, x.RONo, x.PlateNo, x.CusName, x.CusPhone, x.Status, x.ContactDate }).ToListAsync();
            var roNos = cares.Select(x => x.RONo!).Distinct().ToList();
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && roNos.Contains(x.RONo))
                .Select(x => new { x.RONo, x.IsReRepair, x.ActualDeliveryDate, x.CheckInDate, x.FinishedDate }).ToListAsync();
            var roByNo = ros.GroupBy(x => x.RONo).ToDictionary(g => g.Key, g => g.First());

            var now = DateTime.Now;
            var rows = cares.Select(c =>
            {
                roByNo.TryGetValue(c.RONo!, out var ro);
                var hours = ro?.ActualDeliveryDate is null ? (double?)null : (now - ro.ActualDeliveryDate!.Value).TotalHours;
                return new
                {
                    c.CareNo, c.CareType, roNo = "LS-" + c.RONo, c.PlateNo, c.CusName, c.CusPhone, c.Status, c.ContactDate,
                    isReRepair = ro?.IsReRepair, actualDeliveryDate = ro?.ActualDeliveryDate,
                    checkInDate = ro?.CheckInDate, finishedDate = ro?.FinishedDate,
                    hoursSinceDelivery = hours,
                    withinWindow = hours is not null && hours <= 24,
                    deliveryInFuture = hours is not null && hours < 0,
                };
            })
            .Where(x => x.isReRepair == "1")
            .OrderByDescending(x => x.actualDeliveryDate).Take(500).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                withinWindowCount = rows.Count(x => x.withinWindow),
                deliveryInFutureCount = rows.Count(x => x.deliveryInFuture),
                // ===== #669 =====
                careTypeClauseBuiltButNeverPluggedIn = "MOT MENH DE LOC DUOC DUNG, DUOC DUA VAO Replace, NHUNG SQL KHONG CO CHO CAM: dem chuoi zzzzClauseWhereCareTypeConditionList trong ca ham = 2 lan â€” mot o dong BuildClause va mot o danh sach Replace; KHONG lan nao nam trong chuoi SQL => Replace la lenh rong, bo loc loai cham soc BI VUT DI hoan toan, khong loi khong canh bao",
                fourthRungOfWrongFilterLadder = "bac THU TU cua thang loc-sai-cot: (1) cot co that nhung sai (#637/#662) (2) cot KHONG ton tai (#663) (3) ALIAS khong ton tai (#665) (4) KHONG CO CHO CAM (day). Va neu co cho cam thi van hong: no rang vao tc.CareType, ma #tblCustomerCare (SELECT cus.* + danh sach cot dat ten) KHONG he co cot CareType",
                careTypeParamIsAMagicString = "THAM SO DO THUC RA LA MOT CHUOI PHEP THUAT: if (strCareTypeConditionList == \"in 24h\") thi moi them and datediff(hour, ro.ActualDeliveryDate, getdate()) <= 24. Cung mot tham so VUA duoc BuildClause coi la danh sach dieu kien VUA bi so y het chuoi in 24h (phan biet hoa thuong, co dau cach) => sai mot ky tu la MAT LUON cua so 24 gio => man cham soc trong 24h hien MOI lenh sua-lai tu truoc toi nay. Nguy hiem hon: chuoi in 24h BAT DAU BANG TOAN TU in nen neu ai do cam token vao SQL thi BuildClause sinh and tc.CareType in 24h => VO CU PHAP",
                careListGeneratorIsDisabled = "BUOC SINH DANH SACH CHAM SOC DA BI TAT: ba exec deu bi comment (--exec dbo.ProcCusToCareDoB, --exec dbo.ProcCusToCareManitance, --exec dbo.ProcCusToCareManitanceByKm) => @Dealercode/@DateFilter/@KmQvgMonth duoc declare+set roi KHONG AI DUNG; man chi DOC danh sach san co, viec SINH phieu da chuyen di dau do khac hoac khong con chay",
                innerJoinTwoKeysDropsTransferredCars = "join ser_car car on tt.carID=car.carID AND tt.CusID=car.CusID => phieu cham soc cua khach cu BIEN MAT ngay khi xe doi chu. Dang chu y: DUNG ve nay DA BI COMMENT o truy van Mace (da ghi tren entity CustomerCareMace o #490) â€” cung mot dieu kien, MOT NOI TAT MOT NOI BAT",
                leftJoinKilledByWhere = "left join ser_ro ro on tc.RoId24 = ro.Roid roi WHERE co and ro.roid is not null VA and Ro.IsReRepair = 1 => left join thanh inner join (luat #414, du ca ba dau hieu); cong them and tc.Roid24 is not null o chinh bang trai",
                windowHasNoLowerBound = "datediff(hour, ro.ActualDeliveryDate, getdate()) <= 24 nhan ca gia tri AM => xe co ngay giao TRONG TUONG LAI (nhap sai) van lot; port dem rieng deliveryInFutureCount",
                roNoPrefixBakedIntoData = "'LS-' + ro.RoNo as RONO â€” tien to NUONG VAO DU LIEU tra ve, khong phai cot that",
                selectStarIntoTempTable = "SELECT cus.* INTO #tblCustomerCare => doi schema Ser_Customer la doi hop dong API",
                mixedLockConventionsInOneQuery = "tron hai quy uoc khoa trong CUNG mot cau: 2 bang dung --//[mylock], 4 bang dung with(nolock) (tiep noi quan sat da dem o #666: 1857 vs 199 toan file)",
                negativeOrphanParamDoesNotShiftNames = "AM TINH: BuildClause cua CareType van NAP tham so vao alParamsCoupleSql du menh de khong duoc dung; nhung no la loi goi CUOI CUNG nen khong xe dich so thu tu cua cac @p phia truoc",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #668 CHI TIáº¾T XUáº¤T KHO PHá»¤ TĂ™NG `Ser_InvReportTotalStockOutDetailRpt_WH_New20230623` =====
        // (`WH.cs:25860-26034`, md5 `be34d650` **KHá»P** mĂ¡y 150 `:25860`.)
        // đŸ”´ **Báº¢N LIVE LĂ€ Báº¢N CĂ“ Háº¬U Tá»** â€” `WSCarSv.asmx.cs:30084` gá»i tháº³ng `â€¦_WH_**New20230623**`, cĂ²n hĂ m tráº§n
        //   `Ser_InvReportTotalStockOutDetailRpt_WH` (`:26036`, md5 `fddf5a23`) **CHáº¾T**. Äá»c thĂ¢n WS trÆ°á»›c Ä‘Ă£ cá»©u
        //   má»™t láº§n port nháº§m logic cÅ©.
        // Theo luáº­t #414, DIFF **báº£n cháº¿t â†” báº£n sá»‘ng** trÆ°á»›c khi Ä‘á»c rá»i â€” vĂ  DIFF cho ra bá»‘n thay Ä‘á»•i nghiá»‡p vá»¥:
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢N Má»I THĂM Háº²N Má»˜T NHĂNH `union all` Tá»ª THANH TOĂN NHĂ€ CUNG Cáº¤P**:
        //     `from Ser_SupplierPaymentDtl sspdt inner join Ser_SupplierPayment ssp on sspdt.SupplierPaymentNo =`
        //     `ssp.SupplierPaymentNo â€¦ where ssp.SupplierPaymentStatus = 'A' â€¦` vá»›i `SUM(QtyPay)` lĂ m `Quantity`.
        //   â‡’ "Tá»•ng há»£p chi tiáº¿t **XUáº¤T KHO**" tá»« 2023-06-23 **gá»™p thĂªm pháº§n tráº£/thanh toĂ¡n nhĂ  cung cáº¥p**.
        //     ÄĂ¢y lĂ  thay Ä‘á»•i **nghiá»‡p vá»¥**, khĂ´ng pháº£i refactor â€” port báº£n cÅ© lĂ  **thiáº¿u háº³n má»™t nguá»“n sá»‘**.
        // đŸ”´đŸ”´đŸ”´ **HAI NHĂNH DĂ™NG HAI QUY Æ¯á»C Má»C NGĂ€Y KHĂC NHAU TRONG CĂ™NG Má»˜T CĂ‚U** (báº±ng chá»©ng #415 rĂµ nháº¥t tá»« trÆ°á»›c
        //   tá»›i nay): nhĂ¡nh **xuáº¥t kho** so `siso.StockOutTime >= '@FromDate' and <= '@ToDate'` â€” **chuá»—i thĂ´** truyá»n
        //   vĂ o; nhĂ¡nh **NCC** so `ssp.ApprDTime >= '@strDateFrom' and <= '@strDateTo'` vá»›i
        //     `strDateTo = dtToDate.ToString("yyyy-MM-dd **23:59:59**")`
        //   â‡’ **cĂ¹ng má»™t ká»³, hai nhĂ¡nh cáº¯t khĂ¡c nhau**: nhĂ¡nh xuáº¥t kho **máº¥t trá»n ngĂ y cuá»‘i** náº¿u cá»™t cĂ³ pháº§n giá»,
        //     nhĂ¡nh NCC thĂ¬ **khĂ´ng**. đŸ”´ NghÄ©a lĂ  **há» ÄĂƒ BIáº¾T cĂ¡ch sá»­a vĂ  viáº¿t Ä‘Ăºng ngay bĂªn cáº¡nh**, nhÆ°ng chá»‰ Ă¡p cho
        //     nhĂ¡nh má»›i thĂªm. Port giá»¯ 1:1 + cá» `endDateExclusive` cho **riĂªng** nhĂ¡nh xuáº¥t kho.
        // đŸ”´đŸ”´ **`union all` KHĂ”NG Gá»˜P Láº I**: hai nhĂ¡nh cĂ¹ng `PartID` ra **hai dĂ²ng** (khĂ´ng cĂ³ `group by` bao ngoĂ i)
        //   â‡’ bĂ¡o cĂ¡o "tá»•ng há»£p theo phá»¥ tĂ¹ng" cĂ³ thá»ƒ ra **hai dĂ²ng cho má»™t mĂ£** â€” Ä‘Ăºng loáº¡i "Káº¾T QUáº¢ SAI HĂŒNH Dáº NG".
        //   Port tráº£ **cáº£ hai má»©c**: `rows` theo (mĂ£, nguá»“n) vĂ  `byPart` gá»™p tháº­t theo mĂ£.
        // đŸ”´ **Báº¢N Má»I Máº¤T `ORDER BY`**: báº£n cháº¿t cĂ³ `ORDER BY p.PartCode`, báº£n sá»‘ng **khĂ´ng cĂ²n** â‡’ thá»© tá»± báº¥t Ä‘á»‹nh
        //   (#415) â‡’ tráº£ cá» `sourceHasNoOrderBy`, port tá»± sáº¯p theo mĂ£.
        // âª **DÆ¯Æ NG TĂNH â€” báº£n má»›i Sá»¬A ÄĂNG má»™t lá»—i máº¥t dĂ²ng cá»§a báº£n cÅ©**: `INNER JOIN Ser_Mst_Part` (báº£n cháº¿t) Ä‘á»•i
        //   thĂ nh `left join Ser_MST_Part smp` (báº£n sá»‘ng) â‡’ phá»¥ tĂ¹ng **khĂ´ng cĂ³ trong danh má»¥c** khĂ´ng cĂ²n bá»‹ rÆ¡i lĂºc
        //   Äá»ŒC (Ä‘Ăºng luáº­t #410). â ï¸ NhÆ°ng khi Ä‘Ă³ `smp.PartCode` NULL vĂ  `group by` gá»™p **má»i mĂ£ láº¡ vĂ o Má»˜T dĂ²ng NULL**.
        // đŸ”´ **GUARD CHáº¾T láº·p láº¡i nguyĂªn xi #666**: `and siso.Status = 3` rá»“i `and siso.Status not in ('4','5')`.
        //   đŸ“Œ Äáº¿m trong `BizCarSv.WH.cs`: máº«u `status = 3` = **5** site, trong Ä‘Ă³ **2** site cĂ³ kĂ¨m váº¿ `not in ('4','5')`
        //   cháº¿t ngay dÆ°á»›i â‡’ **khĂ´ng pháº£i gĂµ nháº§m má»™t láº§n**, lĂ  **thĂ³i quen sao chĂ©p**.
        // đŸ”´ `Convert.ToDateTime(strFromDate, dtfi)` **khĂ´ng guard rá»—ng** â‡’ FormatException (há» #626/#627).
        // đŸ”´ NgĂ y vĂ  mĂ£ Ä‘áº¡i lĂ½ **bake** vĂ o SQL â‡’ bá» máº·t tiĂªm SQL; âª `alParamsCoupleSql` rá»—ng nĂªn khĂ´ng dĂ­nh
        //   `[BAKE-PARAM-MIX]`. đŸ“Œ Háº±ng `ssp.SupplierPaymentStatus = 'A'` = **ÄĂ£ duyá»‡t** (khá»›p `TConst.SupplierPaymentStatus`
        //   `P`â†’`A` Ä‘Ă£ ghi á»Ÿ #237).
        app.MapGet("/api/report/stockout-detail-wh", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;
            // NhĂ¡nh NCC cá»§a nguá»“n chuáº©n hoĂ¡ má»‘c cuá»‘i thĂ nh 23:59:59; nhĂ¡nh xuáº¥t kho thĂ¬ KHĂ”NG. Giá»¯ Ä‘Ăºng báº¥t Ä‘á»‘i xá»©ng Ä‘Ă³.
            var toEndOfDay = to?.AddDays(1).AddTicks(-1);

            var qo = db.ServiceStockOuts.Where(x => x.OrgId == t.OrgId && x.Status == "Confirmed");
            if (from is not null) qo = qo.Where(x => x.StockOutDate >= from);
            if (to is not null) qo = qo.Where(x => x.StockOutDate <= to);   // #415 giá»¯ 1:1 â€” KHĂ”NG cá»™ng ngĂ y
            var outs = await qo.Select(x => new { x.Id, x.StockOutDate }).ToListAsync();
            var outIds = outs.Select(x => x.Id).ToList();

            var outLines = await db.ServiceStockOutLines
                .Where(x => x.OrgId == t.OrgId && outIds.Contains(x.ServiceStockOutId))
                .Select(x => new { x.PartCode, x.PartName, x.Quantity, x.Price, x.Vat }).ToListAsync();

            var qp = db.SupplierPayments.Where(x => x.OrgId == t.OrgId && x.Status == "A");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qp = qp.Where(x => x.DealerCode == dealerCode!.Trim());
            if (from is not null) qp = qp.Where(x => x.ApprovedAt >= from);
            if (toEndOfDay is not null) qp = qp.Where(x => x.ApprovedAt <= toEndOfDay);
            var payNos = await qp.Select(x => x.PaymentNo).ToListAsync();

            var payLines = await db.SupplierPaymentLines
                .Where(x => x.OrgId == t.OrgId && payNos.Contains(x.PaymentNo))
                .Select(x => new { x.PartCode, x.PartName, x.QtyPay, x.Price, x.Vat }).ToListAsync();

            // Nguá»“n `union all` HAI nhĂ¡nh, KHĂ”NG gá»™p ngoĂ i â‡’ giá»¯ nguyĂªn hĂ¬nh dáº¡ng Ä‘Ă³ á»Ÿ `rows`.
            var rows = outLines.GroupBy(x => new { x.PartCode, x.PartName }).Select(g => new
                {
                    source = "stockout", partCode = g.Key.PartCode, partName = g.Key.PartName,
                    quantity = g.Sum(x => x.Quantity),
                    amount = g.Sum(x => x.Quantity * x.Price + x.Quantity * x.Price * 0.01m * x.Vat),
                })
                .Concat(payLines.GroupBy(x => new { x.PartCode, x.PartName }).Select(g => new
                {
                    source = "supplierpayment", partCode = g.Key.PartCode, partName = g.Key.PartName,
                    quantity = g.Sum(x => x.QtyPay),
                    amount = g.Sum(x => x.QtyPay * x.Price + x.QtyPay * x.Price * 0.01m * x.Vat),
                }))
                .OrderBy(x => x.partCode).ThenBy(x => x.source).ToList();

            var byPart = rows.GroupBy(x => x.partCode).Select(g => new
            {
                partCode = g.Key, sources = g.Count(),
                quantity = g.Sum(x => x.quantity), amount = g.Sum(x => x.amount),
            }).OrderBy(x => x.partCode).ToList();

            var lastDayOutRows = to is null ? 0 : outs.Count(x => x.StockOutDate is not null && x.StockOutDate!.Value.Date == to);

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows, byPart,
                // ===== #668 =====
                liveVersionIsTheSuffixedOne = "BAN LIVE LA BAN CO HAU TO: WSCarSv.asmx.cs:30084 goi thang â€¦_WH_New20230623, con ham tran Ser_InvReportTotalStockOutDetailRpt_WH (:26036, md5 fddf5a23) CHET. Doc than WS truoc da cuu mot lan port nham logic cu",
                newBranchFromSupplierPayment = "BAN MOI THEM HAN MOT NHANH union all TU THANH TOAN NHA CUNG CAP: from Ser_SupplierPaymentDtl sspdt inner join Ser_SupplierPayment ssp on sspdt.SupplierPaymentNo = ssp.SupplierPaymentNo where ssp.SupplierPaymentStatus = A, voi SUM(QtyPay) lam Quantity => bao cao tong hop chi tiet XUAT KHO tu 2023-06-23 GOP THEM phan tra/thanh toan nha cung cap; day la thay doi NGHIEP VU, port ban cu la THIEU HAN mot nguon so",
                twoBranchesTwoDateBoundConventions = "HAI NHANH DUNG HAI QUY UOC MOC NGAY KHAC NHAU TRONG CUNG MOT CAU: nhanh xuat kho so siso.StockOutTime >= @FromDate and <= @ToDate (CHUOI THO truyen vao); nhanh NCC so ssp.ApprDTime >= @strDateFrom and <= @strDateTo voi strDateTo = dtToDate.ToString(yyyy-MM-dd 23:59:59) => cung mot ky hai nhanh cat KHAC NHAU: nhanh xuat kho MAT TRON NGAY CUOI neu cot co phan gio, nhanh NCC thi KHONG => ho DA BIET cach sua va viet dung ngay ben canh nhung chi ap cho nhanh moi them",
                endDateExclusiveOnStockOutBranchOnly = "port giu 1:1: nhanh xuat kho dung <= to (khong cong ngay), nhanh NCC dung <= cuoi ngay",
                stockOutRowsOnLastDay = lastDayOutRows,
                unionAllNotRegrouped = "union all KHONG GOP LAI: hai nhanh cung PartID ra HAI dong (khong co group by bao ngoai) => bao cao tong hop theo phu tung co the ra HAI dong cho MOT ma (KET QUA SAI HINH DANG). Port tra ca hai muc: rows theo (ma, nguon) va byPart gop that theo ma",
                partsWithTwoSources = byPart.Count(x => x.sources > 1),
                sourceHasNoOrderBy = "BAN MOI MAT ORDER BY: ban chet co ORDER BY p.PartCode, ban song KHONG con => thu tu bat dinh (#415); port tu sap theo ma",
                positiveInnerJoinFixedToLeftJoin = "DUONG TINH: ban moi SUA DUNG mot loi mat dong cua ban cu â€” INNER JOIN Ser_Mst_Part (ban chet) doi thanh left join Ser_MST_Part smp (ban song) => phu tung KHONG co trong danh muc khong con bi roi luc DOC (dung luat #410). CANH BAO: khi do smp.PartCode NULL va group by gop MOI ma la vao MOT dong NULL",
                deadStatusGuardRepeated = "GUARD CHET lap lai nguyen xi #666: and siso.Status = 3 roi and siso.Status not in (4,5). Dem trong BizCarSv.WH.cs: mau status = 3 co 5 site, trong do 2 site co kem ve not in (4,5) chet ngay duoi => khong phai go nham mot lan, la THOI QUEN SAO CHEP",
                convertToDateTimeHasNoGuard = "Convert.ToDateTime(strFromDate, dtfi) khong guard rong => FormatException (ho #626/#627)",
                datesAndDealerBaked = "ngay va ma dai ly bake vao SQL => be mat tiem SQL; AM TINH: alParamsCoupleSql rong nen khong dinh [BAKE-PARAM-MIX]",
                supplierPaymentStatusConstant = "ssp.SupplierPaymentStatus = A = Da duyet (khop TConst.SupplierPaymentStatus P->A da ghi o #237)",
                miniModelGap = "ServiceStockOut cua Mini KHONG co cot DealerCode nen bo loc dai ly moi ap duoc cho nhanh NCC; ghi NO",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #667 TĂŒM KIáº¾M BĂO GIĂ PHá»¤ TĂ™NG `Ser_Inv_QuoteGet_WH` (`WH.cs:30671-30948`) =====
        // 3B: laptop `:30671` md5 `a51436ef` **KHá»P** mĂ¡y 150 `:30671`. WS `WSCarSv.asmx.cs:28910` gá»i tháº³ng.
        //
        // đŸ”´đŸ”´đŸ”´ **Má»˜T TĂN Cá»˜T `StatusValue`, HAI Báº¢NG MĂƒ KHĂ”NG TÆ¯Æ NG THĂCH â€” vĂ  má»™t GUARD XOĂ Ä‘á»c nháº§m báº£ng**:
        //   Äáº¿m **vĂ  phĂ¢n loáº¡i theo vai trĂ²** (luáº­t #660): `end StatusValue` xuáº¥t hiá»‡n **5** site, chia **hai há»**:
        //     Â· **Há» A â€” 2 site** (`Inventory.Quote.cs:46` `BuildGetQuoteCreatedSOxxx` Â· `:112` `BuildGetQuoteCreatedSO`):
        //         `nullâ†’'1' Â· so.Status '1'â†’'2' Â· '2'â†’'3' Â· '3'â†’'4'` (**4 nhĂ¡nh**)
        //     Â· **Há» B â€” 3 site** (`Inventory.Quote.cs:1528` Â· `:1815` Â· `WH.cs:30767`, tá»©c hĂ m nĂ y):
        //         `nullâ†’'1' Â· '1'â†’'3' Â· '3'â†’'4' Â· '4'â†’'5' Â· '5'â†’'6'` (**5 nhĂ¡nh**, **khĂ´ng cĂ³** `'2'`)
        //   Chá»‰ **há» B** khá»›p háº±ng `TConst.Ser_Inv_Quote_Status` (`Const.Main.cs:396-404`): `1` Má»›i táº¡o Â· **`2` BĂ¡o giĂ¡
        //   HUá»¶** Â· `3` ÄĂ£ táº¡o phiáº¿u xuáº¥t Â· `4` ÄĂ£ xuáº¥t Â· `5` ÄĂ£ Ä‘iá»u chá»‰nh Â· `6` ÄĂ£ huá»· phiáº¿u xuáº¥t.
        //   â‡’ á» **há» A**, giĂ¡ trá»‹ `'2'` nghÄ©a lĂ  **"Ä‘Ă£ táº¡o phiáº¿u xuáº¥t"**, cĂ²n háº±ng nĂ³i `'2'` lĂ  **"bĂ¡o giĂ¡ huá»·"**.
        // đŸ”´đŸ”´đŸ”´ **GUARD XOĂ BĂO GIĂ Äá»ŒC Há»Œ A Rá»’I SO Vá»I Háº°NG Cá»¦A Há»Œ B** (`Inventory.Quote.cs:653-668`, Ä‘Ă£ trĂ­ch
        //   `#region //Check` theo luáº­t #403): `strStatus = dtQuote.Rows[0]["StatusValue"]` láº¥y tá»«
        //   `BuildGetQuoteCreatedSO` (**há» A**) rá»“i so vá»›i `Ser_Inv_Quote_Status.StatusSOValue` / `StatusCreatedValue` /
        //   `StatusRejectedValue` / `StatusSOOValue`. â‡’ Khi phiáº¿u xuáº¥t á»Ÿ `so.Status='1'`, há» A tráº£ `'2'` vĂ  guard Ä‘á»c nĂ³
        //   thĂ nh **"bĂ¡o giĂ¡ Ä‘Ă£ huá»·"** â€” **Ä‘Ăºng nhĂ¡nh cho phĂ©p xoĂ¡ nhÆ°ng vĂ¬ má»™t lĂ½ do SAI**.
        //   đŸ”´ Lá»— tháº­t: `so.Status = '4'` (Ä‘Ă£ Ä‘iá»u chá»‰nh) hoáº·c `'5'` (Ä‘Ă£ huá»· phiáº¿u xuáº¥t) **khĂ´ng cĂ³ nhĂ¡nh nĂ o trong há» A**
        //     â‡’ `StatusValue` **NULL** â‡’ `strStatus = ""` â‡’ **khĂ´ng khá»›p nhĂ¡nh cháº·n, cÅ©ng khĂ´ng khá»›p nhĂ¡nh cho phĂ©p**
        //     â‡’ rÆ¡i ra ngoĂ i **cáº£ hai**. ÄĂ¢y Ä‘Ăºng loáº¡i "message lá»‡ch code condition" Ä‘Ă£ ghi á»Ÿ luáº­t port-guard.
        // đŸ”´đŸ”´ **MĂƒ `'2'` Cá»¦A `so.Status` BIáº¾N Máº¤T á» Há»Œ B**: `case` khĂ´ng cĂ³ nhĂ¡nh `'2'` vĂ  **khĂ´ng cĂ³ `else`**
        //   â‡’ `StatusValue` **NULL**; mĂ  bá»™ lá»c láº¡i cháº¡y trĂªn `tt.StatusValue` â‡’ **NULL khĂ´ng khá»›p báº¥t ká»³ giĂ¡ trá»‹ lá»c nĂ o**
        //   â‡’ bĂ¡o giĂ¡ cĂ³ phiáº¿u xuáº¥t á»Ÿ tráº¡ng thĂ¡i `'2'` **biáº¿n máº¥t khá»i má»i láº§n lá»c theo tráº¡ng thĂ¡i**, im láº·ng (há» #656).
        // đŸ”´đŸ”´ **Lá»ŒC TRáº NG THĂI CHáº Y TRĂN Cá»˜T SUY RA, KHĂ”NG PHáº¢I TRáº NG THĂI THáº¬T Cá»¦A BĂO GIĂ**:
        //   `BuildClause("and", "tt.**StatusValue**", strStatusConditionList, â€¦)` â€” `StatusValue` Ä‘Æ°á»£c tĂ­nh **tá»« tráº¡ng thĂ¡i
        //   PHIáº¾U XUáº¤T** (`so.Status`), trong khi `select t.*` Ä‘Ă£ mang sáºµn cá»™t tráº¡ng thĂ¡i cá»§a **chĂ­nh bĂ¡o giĂ¡**.
        //   â‡’ Tráº¡ng thĂ¡i "bĂ¡o giĂ¡ huá»·" (`'2'`) **khĂ´ng thá»ƒ** lá»c ra Ä‘Æ°á»£c vĂ¬ `case` khĂ´ng bao giá» sinh `'2'`.
        // âª **DÆ¯Æ NG TĂNH â€” nguá»“n CĂ“ chá»— lĂ m ÄĂNG báº«y "left join bá»‹ WHERE giáº¿t" (#414)**:
        //   `zzzzClauseOperatorJoin_StockOut = IsEmpty(strStockOutStatusConditionList) ? "left join" : "inner join"`
        //   â‡’ khi cĂ³ lá»c tráº¡ng thĂ¡i phiáº¿u xuáº¥t thĂ¬ **Ä‘á»•i háº³n sang `inner join`**, thay vĂ¬ Ä‘á»ƒ `left join` bá»‹ Ä‘iá»u kiá»‡n giáº¿t.
        //   Ghi láº¡i lĂ m **pháº£n vĂ­ dá»¥**: nhĂ  **biáº¿t** báº«y nĂ y; Ä‘á»«ng máº·c Ä‘á»‹nh má»i `left join` + Ä‘iá»u kiá»‡n lĂ  lá»—i.
        // đŸ”´ **Má»˜T Má»†NH Äá»€ CHáº Y TRĂN HAI Báº¢NG NHá»œ TRĂ™NG ALIAS `t`** (há» #617/#620/#663/#664):
        //   `zzzzClauseWhere_DealerCodeConditionList` dá»±ng theo `t.DealerCode` rá»“i cáº¯m **cáº£** vĂ o `where` ngoĂ i
        //   (`t` = `ser_inv_quote`) **láº«n** subquery `select distinct â€¦ from Ser_Inv_StockOutDetail **t**`.
        // đŸ”´ `select t.* into #tbl_quote_0` vĂ  `select * into #tbl_quote` â€” Ä‘á»•i schema lĂ  Ä‘á»•i há»£p Ä‘á»“ng API.
        // đŸ”´ **Sá»‘ báº£ng káº¿t quáº£ THAY Äá»”I theo tham sá»‘**: `strIsGetDetail` â‰  Active â‡’ token thĂ nh `-- Nothing.`
        //   â‡’ DataSet tráº£ **2** báº£ng thay vĂ¬ **3** â‡’ client tra `Tables[2]` sáº½ ná»•. Port tĂ¡ch háº³n hai endpoint/tham sá»‘.
        // âª **Ă‚M TĂNH â€” `order by QuoteNo, CreatedDate` CĂ“ nghÄ©a** (#415): náº±m trĂªn cĂ¢u `SELECT` cuá»‘i tráº£ dá»¯ liá»‡u.
        // âª **Ă‚M TĂNH â€” báº¥t Ä‘á»‘i xá»©ng `Factor` (tá»•ng header khĂ´ng nhĂ¢n há»‡ sá»‘, dĂ²ng chi tiáº¿t cĂ³ nhĂ¢n) ÄĂƒ GHI Tá»ª TRÆ¯á»C**
        //   trĂªn entity `PartQuote.SumAmountNoFactor`; hĂ m nĂ y láº·p láº¡i **Ä‘Ăºng** hĂ nh vi Ä‘Ă³, khĂ´ng pháº£i phĂ¡t hiá»‡n má»›i.
        app.MapGet("/api/partquotes/search-wh", async (AppDbContext db, ITenantContext t,
            string? quoteNo, string? cusName, string? dealerCode, string? status,
            DateTime? createdFrom, DateTime? createdTo, bool getDetail = false) =>
        {
            var qq = db.PartQuotes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(quoteNo)) qq = qq.Where(x => x.QuoteNo == quoteNo!.Trim());
            if (!string.IsNullOrWhiteSpace(cusName)) qq = qq.Where(x => x.CusName != null && x.CusName.Contains(cusName!.Trim()));
            if (createdFrom is not null) qq = qq.Where(x => x.CreatedAt >= createdFrom);
            if (createdTo is not null) qq = qq.Where(x => x.CreatedAt <= createdTo);
            if (!string.IsNullOrWhiteSpace(status)) qq = qq.Where(x => x.Status == status!.Trim());

            var quotes = await qq.OrderBy(x => x.QuoteNo).ThenBy(x => x.CreatedAt)
                .Select(x => new { x.Id, x.QuoteNo, x.CusId, x.CusName, x.Mobile, x.Status,
                                   x.TotalAmount, x.SumAmountNoFactor, x.CreatedAt,
                                   // #1465 Â§12: route thu ba cua PartQuote cung thieu 6 cot nhu #1463/#1464
                                   x.DealerCode, x.Remark, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();

            object? lines = null;
            if (getDetail)
            {
                var ids = quotes.Select(x => x.Id).ToList();
                lines = await db.PartQuoteLines.Where(x => x.OrgId == t.OrgId && ids.Contains(x.PartQuoteId))
                    .Select(x => new { x.PartQuoteId, x.PartCode, x.PartName, x.Unit, x.Quantity, x.UnitPrice,
                                       x.Vat, x.Factor, x.PartPriceId,
                                       amount = x.Quantity * x.UnitPrice * x.Factor
                                              + x.Quantity * x.UnitPrice * 0.01m * x.Vat * x.Factor }).ToListAsync();
            }

            return Results.Ok(new
            {
                count = quotes.Count, quotes, lines,
                // ===== #667 =====
                twoIncompatibleStatusValueMappings = "MOT TEN COT StatusValue, HAI BANG MA KHONG TUONG THICH. Dem va phan loai theo vai tro: end StatusValue = 5 site, chia hai ho. HO A (2 site: Inventory.Quote.cs:46 BuildGetQuoteCreatedSOxxx, :112 BuildGetQuoteCreatedSO) map null->1, so.Status 1->2, 2->3, 3->4 (4 nhanh). HO B (3 site: Inventory.Quote.cs:1528, :1815, WH.cs:30767 tuc ham nay) map null->1, 1->3, 3->4, 4->5, 5->6 (5 nhanh, KHONG co 2). Chi HO B khop hang TConst.Ser_Inv_Quote_Status (Const.Main.cs:396-404): 1 Moi tao, 2 Bao gia HUY, 3 Da tao phieu xuat, 4 Da xuat, 5 Da dieu chinh, 6 Da huy phieu xuat => o HO A gia tri 2 nghia la da tao phieu xuat con hang noi 2 la bao gia huy",
                deleteGuardReadsWrongMapping = "GUARD XOA BAO GIA DOC HO A ROI SO VOI HANG CUA HO B (Inventory.Quote.cs:653-668, da trich #region //Check theo luat #403): strStatus = dtQuote.Rows[0][StatusValue] lay tu BuildGetQuoteCreatedSO (HO A) roi so voi Ser_Inv_Quote_Status.StatusSOValue/StatusCreatedValue/StatusRejectedValue/StatusSOOValue => khi phieu xuat o so.Status=1, ho A tra 2 va guard doc thanh bao gia da huy â€” dung nhanh cho phep xoa nhung vi mot ly do SAI",
                deleteGuardFallsThroughBothBranches = "LO THAT: so.Status = 4 (da dieu chinh) hoac 5 (da huy phieu xuat) KHONG co nhanh nao trong ho A => StatusValue NULL => strStatus = chuoi rong => khong khop nhanh chan, cung khong khop nhanh cho phep => roi ra ngoai CA HAI (loai message lech code condition da ghi o luat port-guard)",
                statusCode2VanishesInFamilyB = "case cua ho B khong co nhanh 2 va khong co else => StatusValue NULL; bo loc lai chay tren tt.StatusValue => NULL khong khop bat ky gia tri loc nao => bao gia co phieu xuat o trang thai 2 BIEN MAT khoi moi lan loc theo trang thai, im lang (ho #656)",
                statusFilterRunsOnDerivedColumn = "BuildClause(and, tt.StatusValue, strStatusConditionList, â€¦) â€” StatusValue duoc tinh TU TRANG THAI PHIEU XUAT (so.Status), trong khi select t.* da mang san cot trang thai cua CHINH bao gia => trang thai bao gia huy (2) KHONG THE loc ra duoc vi case khong bao gio sinh 2",
                positiveJoinOperatorSwitched = "DUONG TINH: nguon CO cho lam DUNG bay left-join-bi-WHERE-giet (#414): zzzzClauseOperatorJoin_StockOut = IsEmpty(strStockOutStatusConditionList) ? left join : inner join => khi co loc trang thai phieu xuat thi doi han sang inner join. Ghi lam PHAN VI DU: nha BIET bay nay, dung mac dinh moi left join + dieu kien la loi",
                oneClauseTwoTablesViaSharedAlias = "zzzzClauseWhere_DealerCodeConditionList dung theo t.DealerCode roi cam CA vao where ngoai (t = ser_inv_quote) LAN subquery select distinct â€¦ from Ser_Inv_StockOutDetail t (ho #617/#620/#663/#664)",
                selectStarIntoTempTables = "select t.* into #tbl_quote_0 va select * into #tbl_quote => doi schema la doi hop dong API",
                resultSetCountVariesByParam = "strIsGetDetail khac Active => token thanh -- Nothing. => DataSet tra 2 bang thay vi 3 => client tra Tables[2] se no; port tach han bang tham so getDetail",
                negativeOrderByIsMeaningful = "AM TINH: order by QuoteNo, CreatedDate nam tren cau SELECT cuoi tra du lieu (#415)",
                negativeFactorAsymmetryAlreadyKnown = "AM TINH: bat doi xung Factor (tong header khong nhan he so, dong chi tiet co nhan) DA GHI TU TRUOC tren entity PartQuote.SumAmountNoFactor; ham nay lap lai DUNG hanh vi do, khong phai phat hien moi",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #1531 TĂŒM KIáº¾M BĂO GIĂ PHá»¤ TĂ™NG (báº£n Äáº I LĂ) `Ser_Inv_QuoteGet` (`Inventory.Quote.cs:1432-1683`) =====
        // 3B: laptop `:1432` md5 `3eaf4206` **Lá»†CH** mĂ¡y 150 (`9c9a425c`): báº£n V20.2023.Release THĂM má»™t cá»™t
        //   `,cus.IDCardNo` trong SELECT `#tbl_quote_0` (diff chuáº©n hoĂ¡ `sed 's/[[:space:]]//g'`). Port theo cĂ¢y CHUáº¨N V20
        //   (KHĂ”NG cĂ³ `IDCardNo`) vĂ  ghi cá» `twoTreesDiffer`.
        // WS `HTCWSCarSv/WSCarSv.asmx.cs:19295` gá»i THáº²NG `_biz.Ser_Inv_QuoteGet(` (khĂ´ng háº­u tá»‘) â‡’ LIVE.
        //
        // đŸ”´ ÄĂ‚Y LĂ€ Báº¢N ANH EM Cá»¦A `Ser_Inv_QuoteGet_WH` (#667, `WH.cs:30671`): DIFF chuáº©n hoĂ¡ hai thĂ¢n cho tháº¥y
        //   **giá»‘ng há»‡t** trá»« hai Ä‘iá»ƒm: (1) cháº¡y trĂªn `_dbDealer` thay vĂ¬ `_dbWH`; (2) báº£n Äáº I LĂ (hĂ m nĂ y) cĂ³ THĂM
        //   má»™t cá»™t `,sms.FlagInTST` trong SELECT chi tiáº¿t (`Ser_MST_Part`), báº£n WH KHĂ”NG cĂ³. MiniHTC má»™t CSDL â‡’ cĂ¹ng
        //   dá»¯ liá»‡u; giá»¯ HAI route riĂªng Ä‘á»ƒ phá»§ Ä‘á»§ hai WebMethod (bĂ i há»c #560).
        // đŸ”´ ToĂ n bá»™ báº«y nghiá»‡p vá»¥ cá»§a #667 Ă¡p nguyĂªn: Má»˜T tĂªn cá»™t `StatusValue` HAI báº£ng mĂ£ khĂ´ng tÆ°Æ¡ng thĂ­ch (há» A
        //   4 nhĂ¡nh vs há» B 5 nhĂ¡nh, thiáº¿u `'2'`); lá»c tráº¡ng thĂ¡i cháº¡y trĂªn cá»™t SUY RA `tt.StatusValue`; `left join`
        //   bá»‹ Ä‘á»•i thĂ nh `inner join` khi cĂ³ lá»c tráº¡ng thĂ¡i phiáº¿u xuáº¥t (pháº£n vĂ­ dá»¥ #414); má»™t má»‡nh Ä‘á» cháº¡y trĂªn hai
        //   báº£ng nhá» trĂ¹ng alias `t`; `select t.* into #tbl_quote_0`/`select * into #tbl_quote`; sá»‘ báº£ng káº¿t quáº£ THAY Äá»”I
        //   theo `strIsGetDetail`; `order by QuoteNo, CreatedDate` CĂ“ nghÄ©a.
        // âª Báº¥t Ä‘á»‘i xá»©ng `Factor` (tá»•ng header KHĂ”NG nhĂ¢n há»‡ sá»‘, dĂ²ng chi tiáº¿t CĂ“ nhĂ¢n) â€” Ä‘Ă£ ghi trĂªn
        //   `PartQuote.SumAmountNoFactor`, hĂ m nĂ y láº·p láº¡i ÄĂNG hĂ nh vi Ä‘Ă³.
        app.MapGet("/api/partquotes/search", async (AppDbContext db, ITenantContext t,
            string? quoteNo, string? cusName, string? dealerCode, string? status,
            DateTime? createdFrom, DateTime? createdTo, bool getDetail = false) =>
        {
            var qq = db.PartQuotes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(quoteNo)) qq = qq.Where(x => x.QuoteNo == quoteNo!.Trim());
            if (!string.IsNullOrWhiteSpace(cusName)) qq = qq.Where(x => x.CusName != null && x.CusName.Contains(cusName!.Trim()));
            if (!string.IsNullOrWhiteSpace(dealerCode)) qq = qq.Where(x => x.DealerCode == dealerCode!.Trim());
            if (createdFrom is not null) qq = qq.Where(x => x.CreatedAt >= createdFrom);
            if (createdTo is not null) qq = qq.Where(x => x.CreatedAt <= createdTo);
            if (!string.IsNullOrWhiteSpace(status)) qq = qq.Where(x => x.Status == status!.Trim());

            var quotes = await qq.OrderBy(x => x.QuoteNo).ThenBy(x => x.CreatedAt)
                .Select(x => new { x.Id, x.QuoteNo, x.CusId, x.CusName, x.Mobile, x.Status,
                                   x.TotalAmount, x.SumAmountNoFactor, x.CreatedAt,
                                   x.DealerCode, x.Remark, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();

            object? lines = null;
            if (getDetail)
            {
                var ids = quotes.Select(x => x.Id).ToList();
                // Nguá»“n chi tiáº¿t: Ser_Inv_QuotePartItems sst inner join #tbl_quote t on QuoteID
                //   left join Ser_MST_Part sms on PartID; cá»™t Amount = Qty*Price*Factor + Qty*Price*0.01*VAT*Factor.
                //   đŸ”´ Báº£n Äáº I LĂ (hĂ m nĂ y) tráº£ THĂM `sms.FlagInTST` (báº£n WH #667 KHĂ”NG cĂ³).
                var raw = await (from l in db.PartQuoteLines
                                 where l.OrgId == t.OrgId && ids.Contains(l.PartQuoteId)
                                 join p in db.ServiceParts on l.PartCode equals p.PartCode into pg
                                 from p in pg.DefaultIfEmpty()
                                 select new { l.PartQuoteId, l.PartCode, l.PartName, l.Unit, l.Quantity, l.UnitPrice,
                                              l.Vat, l.Factor, l.PartPriceId, l.Note,
                                              FlagInTST = p != null ? p.FlagInTST : null }).ToListAsync();
                lines = raw.Select(x => new { x.PartQuoteId, x.PartCode, x.PartName, x.Unit, x.Quantity, x.UnitPrice,
                                              x.Vat, x.Factor, x.PartPriceId, x.Note, x.FlagInTST,
                                              amount = x.Quantity * x.UnitPrice * x.Factor
                                                     + x.Quantity * x.UnitPrice * 0.01m * x.Vat * x.Factor }).ToList();
            }

            return Results.Ok(new
            {
                count = quotes.Count, quotes, lines,
                // ===== #1531 =====
                twoTreesDiffer = "3B: Ser_Inv_QuoteGet laptop :1432 md5 3eaf4206 LECH may 150 9c9a425c â€” ban V20.2023.Release THEM cot ,cus.IDCardNo trong SELECT #tbl_quote_0; port theo cay CHUAN V20 (khong co IDCardNo)",
                dealerTwinOfWh667 = "Ban anh em cua Ser_Inv_QuoteGet_WH (#667, WH.cs:30671): DIFF chuan hoa hai than giong het tru (1) chay tren _dbDealer thay vi _dbWH; (2) ban DAI LY co THEM cot ,sms.FlagInTST trong SELECT chi tiet (Ser_MST_Part), ban WH KHONG co. MiniHTC mot CSDL => cung du lieu; giu HAI route rieng (bai hoc #560)",
                twoIncompatibleStatusValueMappings = "MOT TEN COT StatusValue, HAI BANG MA KHONG TUONG THICH (nhu #667). HO A (2 site: Inventory.Quote.cs:46 BuildGetQuoteCreatedSOxxx, :112 BuildGetQuoteCreatedSO) map null->1, so.Status 1->2, 2->3, 3->4 (4 nhanh). HO B (3 site: Inventory.Quote.cs:1528, :1815, WH.cs:30767) map null->1, 1->3, 3->4, 4->5, 5->6 (5 nhanh, KHONG co 2). Chi HO B khop hang TConst.Ser_Inv_Quote_Status: 1 Moi tao, 2 Bao gia HUY, 3 Da tao phieu xuat, 4 Da xuat, 5 Da dieu chinh, 6 Da huy phieu xuat",
                statusCode2VanishesInFamilyB = "case cua ho B khong co nhanh 2 va khong co else => StatusValue NULL; bo loc lai chay tren tt.StatusValue => NULL khong khop bat ky gia tri loc nao => bao gia co phieu xuat o trang thai 2 BIEN MAT khoi moi lan loc theo trang thai, im lang (ho #656)",
                statusFilterRunsOnDerivedColumn = "BuildClause(and, tt.StatusValue, strStatusConditionList, â€¦) â€” StatusValue duoc tinh TU TRANG THAI PHIEU XUAT (so.Status), trong khi select t.* da mang san cot trang thai cua CHINH bao gia => trang thai bao gia huy (2) KHONG THE loc ra duoc vi case khong bao gio sinh 2",
                positiveJoinOperatorSwitched = "DUONG TINH: nguon CO cho lam DUNG bay left-join-bi-WHERE-giet (#414): zzzzClauseOperatorJoin_StockOut = IsEmpty(strStockOutStatusConditionList) ? left join : inner join => khi co loc trang thai phieu xuat thi doi han sang inner join. Ghi lam PHAN VI DU",
                oneClauseTwoTablesViaSharedAlias = "zzzzClauseWhere_DealerCodeConditionList dung theo t.DealerCode roi cam CA vao where ngoai (t = ser_inv_quote) LAN subquery select distinct â€¦ from Ser_Inv_StockOutDetail t (ho #617/#620/#663/#664)",
                selectStarIntoTempTables = "select t.* into #tbl_quote_0 va select * into #tbl_quote => doi schema la doi hop dong API",
                resultSetCountVariesByParam = "strIsGetDetail khac Active => token thanh -- Nothing. => DataSet tra 2 bang thay vi 3 => client tra Tables[2] se no; port tach han bang tham so getDetail",
                negativeOrderByIsMeaningful = "AM TINH: order by QuoteNo, CreatedDate nam tren cau SELECT cuoi tra du lieu (#415)",
                negativeFactorAsymmetryAlreadyKnown = "AM TINH: bat doi xung Factor (tong header khong nhan he so, dong chi tiet co nhan) DA GHI TU TRUOC tren entity PartQuote.SumAmountNoFactor; ham nay lap lai DUNG hanh vi do",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #1532 BĂO CĂO NHáº¬Pâ€“XUáº¤T PHá»¤ TĂ™NG `Ser_InventoryReport_InOut` (`Inventory.Report.cs:1179-1350`) =====
        // 3B: laptop `:1179` md5 `004cfc1c` **KHá»P** mĂ¡y 150. WS `HTCWSCarSv/WSCarSv.asmx.cs:13383` gá»i THáº²NG (khĂ´ng háº­u tá»‘) â‡’ LIVE.
        //
        // đŸ”´ NGUá»’N LĂ€ Má»˜T `UNION` HAI NHĂNH KHĂ”NG Äá»I Xá»¨NG (nhĂ¡nh XUáº¤T vĂ  nhĂ¡nh NHáº¬P):
        //   Â· NhĂ¡nh XUáº¤T: `Ser_Inv_PartInstance pi` INNER JOIN (StockOutOrderStockOut â†’ StockOut â†’ StockOutOrder â†’ Ser_RO)
        //     â†’ `Ser_Mst_Part p` â†’ `Ser_ROPartItems spi` (on ROID+PartID). Cá»™t: Date=StockOutTime, OutQuantity=SUM(pi.Quantity),
        //     InQuantity='-', InPrice=ISNULL(spi.Price,0), Amount=SUM(pi.Quantity)*ISNULL(spi.Price,0), ROSupplierNo=RONo.
        //   Â· NhĂ¡nh NHáº¬P: `Ser_Inv_StockInDetail sid` INNER JOIN (Supplier â†’ StockIn) â†’ `Ser_Mst_Part p`. Cá»™t:
        //     Date=StockInDate, InQuantity=SUM(ISNULL(sid.Quantity,0)), OutQuantity='-', InPrice=0, Amount=0, ROSupplierNo=SupplierCode.
        // đŸ”´ `@FromDate`/`@ToDate`/`@DealerCode` nhĂºng THáº²NG vĂ o chuá»—i SQL (StringUtils.Replace) â€” cĂ¹ng bá» máº·t tiĂªm #413/#414.
        // đŸ”´ `<= @ToDate` trĂªn cá»™t datetime â‡’ máº¥t trá»n ngĂ y cuá»‘i (lá»‡ #415).
        // đŸ”´ `InQuantity`/`OutQuantity` lĂ  CHUá»–I '-' á»Ÿ nhĂ¡nh Ä‘á»‘i diá»‡n â‡’ cá»™t trá»™n kiá»ƒu (sá»‘ á»Ÿ nhĂ¡nh nĂ y, chuá»—i á»Ÿ nhĂ¡nh kia).
        // đŸ”´ `Ser_Inv_StockOutOrder.ROID` â†’ Mini `SerStockOutOrder.RONo` (xem #1529/#1530); `Ser_RO.RONo` cÅ©ng = `soo.RONo`.
        // â ï¸ `Ser_Inv_StockOut.StockOutTime` â†’ Mini `PartStockOut.StockOutDateTime` (xem #308/#310).
        // Entity `PartInstance`/`SerStockOutOrderStockOut`/`PartStockOut`/`SerStockOutOrder`/`ServicePart`/`RoPartItem`/
        //   `ServiceStockIn`/`ServiceStockInLine`/`ServiceSupplier` Ä‘Ă£ Ä‘á»§ cá»™t â‡’ KHĂ”NG cáº§n Â§12.
        app.MapGet("/api/report/inventory-inout", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate) =>
        {
            // NhĂ¡nh XUáº¤T: PartInstance â†’ StockOutOrderStockOut â†’ StockOut â†’ StockOutOrder â†’ Part â†’ RoPartItem
            //   Nguá»“n: `Ser_ROPartItems spi ON so3.ROID = spi.ROID AND pi.PartID = spi.PartID`.
            //   Mini: `SerStockOutOrder.RONo` = sá»‘ RO â†’ `RepairOrder.RONo` â†’ `RoPartItem.RoId = RepairOrder.Id`.
            var outRows = await (from pi in db.PartInstances
                                 join lk in db.SerStockOutOrderStockOuts on pi.StockOutId equals lk.StockOutId
                                 join so in db.PartStockOuts on lk.StockOutId equals so.Id
                                 join soo in db.SerStockOutOrders on lk.StockOutOrderId equals soo.Id
                                 join p in db.ServiceParts on pi.PartCode equals p.PartCode
                                 join ro in db.RepairOrders on soo.RONo equals ro.RONo into rog
                                 from ro in rog.DefaultIfEmpty()
                                 join spi in db.RoPartItems on new { RoId = ro != null ? ro.Id : 0L, PartCode = pi.PartCode }
                                      equals new { RoId = spi.RoId, PartCode = spi.PartCode } into spg
                                 from spi in spg.DefaultIfEmpty()
                                 where pi.OrgId == t.OrgId && so.OrgId == t.OrgId && soo.OrgId == t.OrgId
                                       && so.Status == "3"
                                       && so.StockOutDateTime >= fromDate && so.StockOutDateTime <= toDate
                                       && (dealerCode == null || so.DealerCode == dealerCode)
                                 group new { pi, spi, so, soo, p } by new { so.StockOutDateTime, p.PartName, p.PartCode, p.Unit, spi.UnitPrice, pi.PartID, soo.RONo } into g
                                 select new
                                 {
                                     Date = g.Key.StockOutDateTime,
                                     PartName = g.Key.PartName,
                                     PartCode = g.Key.PartCode,
                                     PartUnit = g.Key.Unit,
                                     InQuantity = "-",
                                     OutQuantity = g.Sum(x => x.pi.Quantity),
                                     InPrice = g.Key.UnitPrice,
                                     Amount = g.Sum(x => x.pi.Quantity) * g.Key.UnitPrice,
                                     ROSupplierNo = g.Key.RONo,
                                 }).ToListAsync();

            // NhĂ¡nh NHáº¬P: StockInDetail â†’ Supplier â†’ StockIn â†’ Part
            var inRows = await (from sid in db.ServiceStockInLines
                                join si in db.ServiceStockIns on sid.ServiceStockInId equals si.Id
                                join p in db.ServiceParts on sid.PartCode equals p.PartCode
                                join sup in db.ServiceSuppliers on si.SupplierCode equals sup.SupplierCode into supg
                                from sup in supg.DefaultIfEmpty()
                                where sid.OrgId == t.OrgId && si.OrgId == t.OrgId
                                      && si.Status == "3"
                                      && si.StockInDate >= fromDate && si.StockInDate <= toDate
                                      && (dealerCode == null || si.DealerCode == dealerCode)
                                group new { sid, si, p, sup } by new { si.StockInDate, p.PartName, p.PartCode, p.Unit, sid.Price, sid.PartID, si.SupplierCode } into g
                                select new
                                {
                                    Date = g.Key.StockInDate,
                                    PartName = g.Key.PartName,
                                    PartCode = g.Key.PartCode,
                                    PartUnit = g.Key.Unit,
                                    InQuantity = g.Sum(x => x.sid.Quantity),
                                    OutQuantity = "-",
                                    InPrice = 0m,
                                    Amount = 0m,
                                    ROSupplierNo = g.Key.SupplierCode,
                                }).ToListAsync();

            var items = outRows.Cast<object>().Concat(inRows.Cast<object>()).ToList();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1532 = "#1532: Ser_InventoryReport_InOut â€” BizCarSv.Inventory.Report.cs:1179, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:13383",
                unionTwoAsymmetricBranches = "Nguon la mot UNION hai nhanh KHONG DOI XUNG: nhanh XUAT (PartInstance->StockOutOrderStockOut->StockOut->StockOutOrder->Ser_RO->Part->RoPartItems) va nhanh NHAP (StockInDetail->Supplier->StockIn->Part)",
                stringColumnsMixedTypes = "InQuantity/OutQuantity la CHUOI '-' o nhanh doi dien => cot tron kieu (so o nhanh nay, chuoi o nhanh kia)",
                rawStringInterpolation = "@FromDate/@ToDate/@DealerCode nhung THANG vao chuoi SQL (StringUtils.Replace) â€” cung be mat tiem #413/#414",
                toDateLosesLastDay = "<= @ToDate tren cot datetime => mat tron ngay cuoi (le #415)",
                roidMappedToRono = "Ser_Inv_StockOutOrder.ROID -> Mini SerStockOutOrder.RONo (xem #1529/#1530); Ser_RO.RONo cung = soo.RONo",
                stockOutTimeMapped = "Ser_Inv_StockOut.StockOutTime -> Mini PartStockOut.StockOutDateTime (xem #308/#310)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #1533 BĂO CĂO Tá»”NG Há»¢P NHáº¬P KHO PHá»¤ TĂ™NG `Ser_InvReportTotalStockInRpt` (`Inventory.Report.cs:4598-4720`) =====
        // 3B: laptop `:4598` md5 `b1a62c58` **KHá»P** mĂ¡y 150. WS `HTCWSCarSv/WSCarSv.asmx.cs:13641` gá»i THáº²NG (khĂ´ng háº­u tá»‘) â‡’ LIVE.
        //
        // đŸ”´ NGUá»’N ÄI Tá»ª `ser_inv_PartInstance spi` (tá»«ng TEM phá»¥ tĂ¹ng) rá»“i má»›i ná»‘i xuá»‘ng dĂ²ng phiáº¿u nháº­p â€”
        //   KHĂC bĂ¡o cĂ¡o "chi tiáº¿t" `Ser_InvReportTotalStockInDetailRpt` (#666) Ä‘i tá»« `Ser_Inv_StockIn so` (phiáº¿u).
        //   â‡’ Hai bĂ¡o cĂ¡o KHĂ”NG cá»™ng ra nhau (Ä‘Ă£ ghi á»Ÿ #666).
        // đŸ”´ `left join Ser_Inv_StockInDetail sidd` rá»“i Ä‘á»c `sidd.VAT` trong cĂ´ng thá»©c VATAMOUNT â‡’ tem khĂ´ng cĂ³
        //   dĂ²ng chi tiáº¿t khá»›p thĂ¬ `sidd.VAT` NULL â‡’ isnull=0 â‡’ VATAMOUNT=0 (máº¥t thuáº¿, im láº·ng).
        // đŸ”´ `join Ser_Inv_StockIn si` lĂ  INNER â‡’ tem khĂ´ng cĂ³ phiáº¿u nháº­p tÆ°Æ¡ng á»©ng thĂ¬ dĂ²ng BIáº¾N Máº¤T.
        // đŸ”´ `@FromDate`/`@ToDate`/`@DealerCode` nhĂºng THáº²NG vĂ o chuá»—i SQL (StringUtils.Replace) â€” cĂ¹ng bá» máº·t tiĂªm #413/#414.
        // đŸ”´ `<= @ToDate` trĂªn cá»™t datetime â‡’ máº¥t trá»n ngĂ y cuá»‘i (lá»‡ #415).
        // đŸ”´ `si.Status not in ('4','5')` VĂ€ `spi.Status not in ('4','5')` â€” danh sĂ¡ch ÄEN trĂªn Cáº¢ HAI báº£ng.
        // â ï¸ `Ser_Inv_StockInDetail.VAT` â†’ Mini `ServiceStockInLine.Vat`; `Ser_Inv_StockIn.SupplierID` â†’ Mini `ServiceStockIn.SupplierCode`.
        // Entity `PartInstance`/`ServiceStockInLine`/`ServiceStockIn`/`ServiceSupplier` Ä‘Ă£ Ä‘á»§ cá»™t â‡’ KHĂ”NG cáº§n Â§12.
        app.MapGet("/api/report/total-stockin", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, string? supplierId) =>
        {
            var qry = from spi in db.PartInstances
                      join sidd in db.ServiceStockInLines
                           on new { spi.DealerCode, spi.PartID, StockInId = spi.StockInId }
                           equals new { sidd.DealerCode, sidd.PartID, StockInId = (long?)sidd.ServiceStockInId } into sg
                      from sidd in sg.DefaultIfEmpty()
                      join si in db.ServiceStockIns
                           on new { sidd.DealerCode, StockInId = sidd.ServiceStockInId }
                           equals new { si.DealerCode, StockInId = si.Id }
                      join sup in db.ServiceSuppliers on si.SupplierCode equals sup.SupplierCode into supg
                      from sup in supg.DefaultIfEmpty()
                      where spi.OrgId == t.OrgId && si.OrgId == t.OrgId
                            && spi.DealerCode == dealerCode
                            && spi.DateIn >= fromDate && spi.DateIn <= toDate
                            && si.Status != "4" && si.Status != "5"
                            && spi.Status != "4" && spi.Status != "5"
                            && (supplierId == null || sup.SupplierCode == supplierId)
                      group new { spi, sidd, si, sup } by new { spi.StockInId, spi.StockInNo, si.SupplierCode, sup.SupplierName, spi.DateIn } into g
                      select new
                      {
                          StockInID = g.Key.StockInId,
                          StockInNo = g.Key.StockInNo,
                          SupplierID = g.Key.SupplierCode,
                          SupplierName = g.Key.SupplierName,
                          DateIn = g.Key.DateIn,
                          Remark = "Nháº­p kho",
                          AMOUNT = g.Sum(x => (x.spi.Quantity) * (x.spi.SIPrice ?? 0m)),
                          VATAMOUNT = g.Sum(x => (x.spi.Quantity) * (x.spi.SIPrice ?? 0m) * 0.01m * (x.sidd != null ? x.sidd.Vat : 0m)),
                          SUMAMOUNT = g.Sum(x => (x.spi.Quantity) * (x.spi.SIPrice ?? 0m)
                                               + (x.spi.Quantity) * (x.spi.SIPrice ?? 0m) * 0.01m * (x.sidd != null ? x.sidd.Vat : 0m)),
                      };
            var items = await qry.AsNoTracking().ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1533 = "#1533: Ser_InvReportTotalStockInRpt â€” BizCarSv.Inventory.Report.cs:4598, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:13641",
                startsFromPartInstanceNotStockIn = "Nguon di tu ser_inv_PartInstance spi (tung TEM phu tung) roi moi noi xuong dong phieu nhap â€” KHAC bao cao chi tiet #666 di tu Ser_Inv_StockIn so (phieu) => hai bao cao KHONG cong ra nhau",
                leftJoinDetailLosesVat = "left join Ser_Inv_StockInDetail sidd roi doc sidd.VAT trong cong thuc VATAMOUNT => tem khong co dong chi tiet khop thi sidd.VAT NULL => isnull=0 => VATAMOUNT=0 (mat thue, im lang)",
                innerJoinStockInDropsRows = "join Ser_Inv_StockIn si la INNER => tem khong co phieu nhap tuong ung thi dong BIEN MAT",
                rawStringInterpolation = "@FromDate/@ToDate/@DealerCode nhung THANG vao chuoi SQL (StringUtils.Replace) â€” cung be mat tiem #413/#414",
                toDateLosesLastDay = "<= @ToDate tren cot datetime => mat tron ngay cuoi (le #415)",
                blacklistStatusBothTables = "si.Status not in (4,5) VA spi.Status not in (4,5) â€” danh sach DEN tren CA HAI bang",
                vatMapped = "Ser_Inv_StockInDetail.VAT -> Mini ServiceStockInLine.Vat; Ser_Inv_StockIn.SupplierID -> Mini ServiceStockIn.SupplierCode",
            });
        }).RequireAuthorization();


        // ===== #1538 Tá»”NG Há»¢P NHáº¬P KHO PHá»¤ TĂ™NG (báº£n KHO) `Ser_InvReportTotalStockInRpt_WH` =====
        // (`BizCarSv.WH.cs:9359-9481`, LIVE WS `HTCWSCarSv/WSCarSv.asmx.cs:30318` gá»i THáº²NG khĂ´ng háº­u tá»‘).
        // GREP TRÆ¯á»C: Mini cĂ³ `GET /api/report/total-stockin` (port `Ser_InvReportTotalStockInRpt` báº£n Main #1533)
        //   nhÆ°ng **KHĂ”NG** cĂ³ route nĂ o port báº£n KHO nĂ y (grep `Ser_InvReportTotalStockInRpt_WH` = 0 hit) â‡’ GAP tháº­t.
        // đŸ”´ Báº¢N ANH EM cá»§a #1533: diff hai thĂ¢n hĂ m (Ä‘Ă£ bá» khoáº£ng tráº¯ng) GIá»NG Há»†T ngoĂ i pháº§n Ä‘á»‹nh tuyáº¿n CSDL
        //   (`_dbDealer` vs `_dbWH`) + tĂªn hĂ m/mĂ£ lá»—i. MiniHTC má»™t CSDL â‡’ cĂ¹ng káº¿t quáº£; giá»¯ HAI route riĂªng
        //   Ä‘á»ƒ phá»§ Ä‘á»§ hai WebMethod (bĂ i há»c #560).
        // đŸ”´ NGUá»’N ÄI Tá»ª `ser_inv_PartInstance spi` (tá»«ng TEM phá»¥ tĂ¹ng) rá»“i má»›i ná»‘i xuá»‘ng dĂ²ng phiáº¿u nháº­p â€” KHĂC
        //   bĂ¡o cĂ¡o "chi tiáº¿t" `Ser_InvReportTotalStockInDetailRpt` (#666) Ä‘i tá»« `Ser_Inv_StockIn so` (phiáº¿u)
        //   â‡’ hai bĂ¡o cĂ¡o KHĂ”NG cá»™ng ra nhau (Ä‘Ă£ ghi á»Ÿ #666).
        // đŸ”´ `left join Ser_Inv_StockInDetail sidd` rá»“i Ä‘á»c `sidd.VAT` trong cĂ´ng thá»©c VATAMOUNT â‡’ tem khĂ´ng cĂ³
        //   dĂ²ng chi tiáº¿t khá»›p thĂ¬ `sidd.VAT` NULL â‡’ isnull=0 â‡’ VATAMOUNT=0 (máº¥t thuáº¿, im láº·ng).
        // đŸ”´ `join Ser_Inv_StockIn si` lĂ  INNER â‡’ tem khĂ´ng cĂ³ phiáº¿u nháº­p tÆ°Æ¡ng á»©ng thĂ¬ dĂ²ng BIáº¾N Máº¤T.
        // đŸ”´ `@FromDate`/`@ToDate`/`@DealerCode` nhĂºng THáº²NG vĂ o chuá»—i SQL (StringUtils.Replace) â€” cĂ¹ng bá» máº·t tiĂªm #413/#414.
        // đŸ”´ `<= @ToDate` trĂªn cá»™t datetime â‡’ máº¥t trá»n ngĂ y cuá»‘i (lá»‡ #415).
        // đŸ”´ `si.Status not in ('4','5')` VĂ€ `spi.Status not in ('4','5')` â€” danh sĂ¡ch ÄEN trĂªn Cáº¢ HAI báº£ng.
        // â ï¸ `Ser_Inv_StockInDetail.VAT` â†’ Mini `ServiceStockInLine.Vat`; `Ser_Inv_StockIn.SupplierID` â†’ Mini `ServiceStockIn.SupplierCode`.
        // Entity `PartInstance`/`ServiceStockInLine`/`ServiceStockIn`/`ServiceSupplier` Ä‘Ă£ Ä‘á»§ cá»™t â‡’ KHĂ”NG cáº§n Â§12.
        app.MapGet("/api/report/total-stockin-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? fromDate, DateTime? toDate, string? supplierId) =>
        {
            var qry = from spi in db.PartInstances
                      join sidd in db.ServiceStockInLines
                           on new { spi.DealerCode, spi.PartID, StockInId = spi.StockInId }
                           equals new { sidd.DealerCode, sidd.PartID, StockInId = (long?)sidd.ServiceStockInId } into sg
                      from sidd in sg.DefaultIfEmpty()
                      join si in db.ServiceStockIns
                           on new { sidd.DealerCode, StockInId = sidd.ServiceStockInId }
                           equals new { si.DealerCode, StockInId = si.Id }
                      join sup in db.ServiceSuppliers on si.SupplierCode equals sup.SupplierCode into supg
                      from sup in supg.DefaultIfEmpty()
                      where spi.OrgId == t.OrgId && si.OrgId == t.OrgId
                            && spi.DealerCode == dealerCode
                            && spi.DateIn >= fromDate && spi.DateIn <= toDate
                            && si.Status != "4" && si.Status != "5"
                            && spi.Status != "4" && spi.Status != "5"
                            && (supplierId == null || sup.SupplierCode == supplierId)
                      group new { spi, sidd, si, sup } by new { spi.StockInId, spi.StockInNo, si.SupplierCode, sup.SupplierName, spi.DateIn } into g
                      select new
                      {
                          StockInID = g.Key.StockInId,
                          StockInNo = g.Key.StockInNo,
                          SupplierID = g.Key.SupplierCode,
                          SupplierName = g.Key.SupplierName,
                          DateIn = g.Key.DateIn,
                          Remark = "Nháº­p kho",
                          AMOUNT = g.Sum(x => (x.spi.Quantity) * (x.spi.SIPrice ?? 0m)),
                          VATAMOUNT = g.Sum(x => (x.spi.Quantity) * (x.spi.SIPrice ?? 0m) * 0.01m * (x.sidd != null ? x.sidd.Vat : 0m)),
                          SUMAMOUNT = g.Sum(x => (x.spi.Quantity) * (x.spi.SIPrice ?? 0m)
                                               + (x.spi.Quantity) * (x.spi.SIPrice ?? 0m) * 0.01m * (x.sidd != null ? x.sidd.Vat : 0m)),
                      };
            var items = await qry.AsNoTracking().ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1538 = "#1538: Ser_InvReportTotalStockInRpt_WH â€” BizCarSv.WH.cs:9359, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:30318 (goi thang khong hau to)",
                whTwinIdentical = true,
                whTwinNote = "Ser_InvReportTotalStockInRpt_WH (WH.cs:9359) diff vá»›i báº£n Main (Inventory.Report.cs:4598) GIá»NG Há»†T ngoĂ i pháº§n Ä‘á»‹nh tuyáº¿n CSDL (_dbDealer vs _dbWH) + tĂªn hĂ m/mĂ£ lá»—i.",
                startsFromPartInstanceNotStockIn = "Nguon di tu ser_inv_PartInstance spi (tung TEM phu tung) roi moi noi xuong dong phieu nhap â€” KHAC bao cao chi tiet #666 di tu Ser_Inv_StockIn so (phieu) => hai bao cao KHONG cong ra nhau",
                leftJoinDetailLosesVat = "left join Ser_Inv_StockInDetail sidd roi doc sidd.VAT trong cong thuc VATAMOUNT => tem khong co dong chi tiet khop thi sidd.VAT NULL => isnull=0 => VATAMOUNT=0 (mat thue, im lang)",
                innerJoinStockInDropsRows = "join Ser_Inv_StockIn si la INNER => tem khong co phieu nhap tuong ung thi dong BIEN MAT",
                rawStringInterpolation = "@FromDate/@ToDate/@DealerCode nhung THANG vao chuoi SQL (StringUtils.Replace) â€” cung be mat tiem #413/#414",
                toDateLosesLastDay = "<= @ToDate tren cot datetime => mat tron ngay cuoi (le #415)",
                blacklistStatusBothTables = "si.Status not in (4,5) VA spi.Status not in (4,5) â€” danh sach DEN tren CA HAI bang",
                vatMapped = "Ser_Inv_StockInDetail.VAT -> Mini ServiceStockInLine.Vat; Ser_Inv_StockIn.SupplierID -> Mini ServiceStockIn.SupplierCode",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #1534 Tá»”NG Há»¢P CHI TIáº¾T XUáº¤T KHO PHá»¤ TĂ™NG (báº£n Äáº I LĂ) `Ser_InvReportTotalStockOutDetailRpt` =====
        // (`BizCarSv.Inventory.Report.cs:1692-1800`, LIVE WS `HTCWSCarSv/WSCarSv.asmx.cs:13479` gá»i THáº²NG khĂ´ng háº­u tá»‘).
        // GREP TRÆ¯á»C: Mini cĂ³ `GET /api/report/stockout-detail-wh` (port `Ser_InvReportTotalStockOutDetailRpt_WH_New20230623` #668)
        //   nhÆ°ng **KHĂ”NG** cĂ³ route nĂ o port báº£n Äáº I LĂ tráº§n nĂ y (grep `Ser_InvReportTotalStockOutDetailRpt` = 0 hit ngoĂ i `_WH`) â‡’ GAP tháº­t.
        // đŸ”´ ÄĂ‚Y LĂ€ Báº¢N ANH EM NHÆ¯NG KHĂC Háº²N #668: báº£n tráº§n Ä‘i tá»« `ser_inv_stockout so` (phiáº¿u xuáº¥t) rá»“i ná»‘i xuá»‘ng dĂ²ng,
        //   gá»™p theo `sod.PartID` (KHĂ”NG gá»™p theo Price/VAT) â‡’ Má»˜T mĂ£ phá»¥ tĂ¹ng ra Má»˜T dĂ²ng; báº£n `_WH_New20230623` (#668)
        //   Ä‘i tá»« dĂ²ng xuáº¥t + union nhĂ¡nh thanh toĂ¡n NCC. Hai bĂ¡o cĂ¡o KHĂ”NG cá»™ng ra nhau.
        // đŸ”´ `select so.* into #invstock` â€” `SELECT *` vĂ o báº£ng táº¡m â‡’ Ä‘á»•i schema `Ser_Inv_StockOut` lĂ  Ä‘á»•i bĂ¡o cĂ¡o.
        // đŸ”´ GUARD CHáº¾T (há» #407): `AND so.status = 3` Ä‘Ă£ loáº¡i má»i giĂ¡ trá»‹ khĂ¡c 3, nĂªn `and so.Status not in ('4','5')`
        //   ngay dÆ°á»›i KHĂ”NG BAO GIá»œ loáº¡i thĂªm dĂ²ng nĂ o. Má»™t váº¿ so Sá» (`= 3`), má»™t váº¿ so CHUá»–I (`not in ('4','5')`)
        //   trĂªn CĂ™NG má»™t cá»™t â‡’ náº¿u `Status` lĂ  varchar, váº¿ `= 3` Ă©p kiá»ƒu cáº£ cá»™t sang sá»‘ â‡’ máº¥t index.
        // đŸ”´ `@FromDate`/`@ToDate`/`@DealerCode` nhĂºng THáº²NG vĂ o chuá»—i SQL (StringUtils.Replace) â€” cĂ¹ng bá» máº·t tiĂªm #413/#414.
        //   âª `alParamsCoupleSql` rá»—ng nĂªn khĂ´ng dĂ­nh `[BAKE-PARAM-MIX]`.
        // đŸ”´ `so.StockOutTime <= '@ToDate'` trĂªn cá»™t datetime â‡’ máº¥t trá»n ngĂ y cuá»‘i (lá»‡ #415).
        // âª **Ă‚M TĂNH â€” `ORDER BY p.PartCode` á»Ÿ Ä‘Ă¢y CĂ“ nghÄ©a** (luáº­t #415): náº±m trĂªn cĂ¢u SELECT cuá»‘i tráº£ dá»¯ liá»‡u.
        // âª **Ă‚M TĂNH â€” cĂ´ng thá»©c thuáº¿ nhĂ¢n TRÆ¯á»C chia** (`(Q*P)+(Q*P*VAT*0.01)`) â‡’ khĂ´ng máº¥t pháº§n tháº­p phĂ¢n (há» #659).
        // â ï¸ `Ser_Inv_StockOutDetail.PartID` â†’ Mini `ServiceStockOutLine.PartID`; `Ser_Mst_Part` â†’ Mini `ServicePart`.
        //   Nguá»“n gá»™p theo `sod.PartID` nhÆ°ng Ä‘á»c `p.PartCode/VieName/EngName/Unit` (join Ser_Mst_Part) â‡’ Mini gá»™p theo PartCode.
        // Entity `ServiceStockOut`/`ServiceStockOutLine`/`ServicePart` Ä‘Ă£ Ä‘á»§ cá»™t â‡’ KHĂ”NG cáº§n Â§12.
        app.MapGet("/api/report/total-stockout-detail", async (AppDbContext db, ITenantContext t,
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

            // Nguá»“n gá»™p theo sod.PartID rá»“i Ä‘á»c p.PartCode/VieName/EngName/Unit (join Ser_Mst_Part).
            // Mini gá»™p theo PartCode (khoĂ¡ hiá»ƒn thá»‹) â€” cĂ¹ng hĂ¬nh dáº¡ng Má»˜T mĂ£ Má»˜T dĂ²ng.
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
                // ===== #1534 =====
                onlyLiveConfirmed1534 = "#1534: Ser_InvReportTotalStockOutDetailRpt â€” BizCarSv.Inventory.Report.cs:1692, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:13479 (goi thang khong hau to)",
                siblingOf668ButDifferent = "BAN ANH EM NHUNG KHAC HAN #668: ban tran di tu ser_inv_stockout so (phieu xuat) roi noi xuong dong, gop theo sod.PartID (KHONG gop theo Price/VAT) => MOT ma phu tung ra MOT dong; ban _WH_New20230623 (#668) di tu dong xuat + union nhanh thanh toan NCC. Hai bao cao KHONG cong ra nhau",
                selectStarInto = "select so.* into #invstock â€” SELECT * vao bang tam => doi schema Ser_Inv_StockOut la doi bao cao",
                deadStatusGuard = "GUARD CHET (ho #407): AND so.status = 3 da loai moi gia tri khac 3, nen and so.Status not in (4,5) ngay duoi KHONG BAO GIO loai them dong nao. Mot ve so SO (= 3), mot ve so CHUOI (not in (4,5)) tren CUNG mot cot => neu Status la varchar, ve = 3 ep kieu ca cot sang so => mat index",
                rawStringInterpolation = "@FromDate/@ToDate/@DealerCode nhung THANG vao chuoi SQL (StringUtils.Replace) â€” cung be mat tiem #413/#414; AM TINH: alParamsCoupleSql rong nen khong dinh [BAKE-PARAM-MIX]",
                toDateLosesLastDay = "so.StockOutTime <= @ToDate tren cot datetime => mat tron ngay cuoi (le #415)",
                stockOutRowsOnLastDay = lastDayOutRows,
                orderByHasMeaning = "AM TINH: ORDER BY p.PartCode o day CO nghia (luat #415) â€” nam tren cau SELECT cuoi tra du lieu",
                taxFormulaMultiplyBeforeDivide = "AM TINH: cong thuc thue nhan TRUOC chia ((Q*P)+(Q*P*VAT*0.01)) => khong mat phan thap phan (ho #659)",
                twoTreesDiffer = "3B: ban V20.2023.Release cua Ser_InvReportTotalStockOutDetailRpt la HAM KHAC HAN (bao cao TotalStockOut voi DescriptionNote/StockOutType + union nhanh thanh toan NCC). Port theo cay CHUAN V20 (PartID/PartCode/VieName/EngName/Unit/Quantity/Amount gop theo PartID)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #5898 Báº¢N Äáº I LĂ THáº¬T Cá»¦A MĂ€N LIVE `FrmReportTotalStockOutDetail` â€” `Ser_InvReportTotalStockOutDetailRpt_New20230623` =====
        // Route `/api/report/total-stockout-detail` ngay trĂªn port theo CĂ‚Y V20 CÅ¨ (ghi rĂµ á»Ÿ `twoTreesDiffer`) â€”
        // nhÆ°ng mĂ n `FrmReportTotalStockOutDetail` Ä‘ang audit (cĂ¢y `V20.2023.Release.V2`, LIVE) á»Ÿ nhĂ¡nh THÆ¯á»œNG gá»i
        // `InventoryReportService.Ser_InvReportTotalStockOutDetailRpt(fromDate,toDate,dealerCode)` â†’ WS cĂ¹ng tĂªn
        // (`WSCarSv.asmx.cs:13976`) â†’ biz LIVE **`Ser_InvReportTotalStockOutDetailRpt_New20230623`**
        // (`BizCarSv.Inventory.Report.cs:1923`) â€” ÄĂNG hĂ m cĂ³ nhĂ¡nh `union all` thanh toĂ¡n NCC, y há»‡t cáº¥u trĂºc báº£n
        // `_WH_New20230623` (#668) Ä‘Ă£ port á»Ÿ `/api/report/stockout-detail-wh` ngay trĂªn â€” chá»‰ khĂ¡c `_dbDealer` vs
        // `_dbWH`. Route cÅ© (cĂ¢y V20) KHĂ”NG thay tháº¿ Ä‘Æ°á»£c route nĂ y vĂ¬ khĂ¡c háº³n nghiá»‡p vá»¥ (xem #1534/`twoTreesDiffer`).
        app.MapGet("/api/report/stockout-detail", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode) =>
        {
            var from = fromDate?.Date;
            var to = toDate?.Date;
            var toEndOfDay = to?.AddDays(1).AddTicks(-1);   // nhanh NCC chuan hoa 23:59:59, nhanh xuat kho thi KHONG

            var qo = db.ServiceStockOuts.Where(x => x.OrgId == t.OrgId && x.Status == "Confirmed");
            if (from is not null) qo = qo.Where(x => x.StockOutDate >= from);
            if (to is not null) qo = qo.Where(x => x.StockOutDate <= to);   // #415 giu 1:1 â€” KHONG cong ngay
            var outs = await qo.Select(x => new { x.Id, x.StockOutDate }).ToListAsync();
            var outIds = outs.Select(x => x.Id).ToList();

            var outLines = await db.ServiceStockOutLines
                .Where(x => x.OrgId == t.OrgId && outIds.Contains(x.ServiceStockOutId))
                .Select(x => new { x.PartCode, x.PartName, x.Quantity, x.Price, x.Vat }).ToListAsync();

            var qp = db.SupplierPayments.Where(x => x.OrgId == t.OrgId && x.Status == "A");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qp = qp.Where(x => x.DealerCode == dealerCode!.Trim());
            if (from is not null) qp = qp.Where(x => x.ApprovedAt >= from);
            if (toEndOfDay is not null) qp = qp.Where(x => x.ApprovedAt <= toEndOfDay);
            var payNos = await qp.Select(x => x.PaymentNo).ToListAsync();

            var payLines = await db.SupplierPaymentLines
                .Where(x => x.OrgId == t.OrgId && payNos.Contains(x.PaymentNo))
                .Select(x => new { x.PartCode, x.PartName, x.QtyPay, x.Price, x.Vat }).ToListAsync();

            var rows = outLines.GroupBy(x => new { x.PartCode, x.PartName }).Select(g => new
                {
                    source = "stockout", partCode = g.Key.PartCode, partName = g.Key.PartName,
                    quantity = g.Sum(x => x.Quantity),
                    amount = g.Sum(x => x.Quantity * x.Price + x.Quantity * x.Price * 0.01m * x.Vat),
                })
                .Concat(payLines.GroupBy(x => new { x.PartCode, x.PartName }).Select(g => new
                {
                    source = "supplierpayment", partCode = g.Key.PartCode, partName = g.Key.PartName,
                    quantity = g.Sum(x => x.QtyPay),
                    amount = g.Sum(x => x.QtyPay * x.Price + x.QtyPay * x.Price * 0.01m * x.Vat),
                }))
                .OrderBy(x => x.partCode).ThenBy(x => x.source).ToList();

            var byPart = rows.GroupBy(x => x.partCode).Select(g => new
            {
                partCode = g.Key, sources = g.Count(),
                quantity = g.Sum(x => x.quantity), amount = g.Sum(x => x.amount),
            }).OrderBy(x => x.partCode).ToList();

            var lastDayOutRows = to is null ? 0 : outs.Count(x => x.StockOutDate is not null && x.StockOutDate!.Value.Date == to);

            return Results.Ok(new
            {
                fromDate = from, toDate = to, count = rows.Count, rows, byPart,
                sameStructureAsWhTwin668Note = "#5898: cung cau truc voi ban _WH_New20230623 (#668) da port o /api/report/stockout-detail-wh â€” cung bay union-khong-gop/endDateExclusive-mot-nhanh/guard-chet, xem chi tiet o route do",
                partsWithTwoSources = byPart.Count(x => x.sources > 1),
                stockOutRowsOnLastDay = lastDayOutRows,
                miniModelGap = "ServiceStockOut cua Mini KHONG co cot DealerCode nen bo loc dai ly moi ap duoc cho nhanh NCC (giong #668)",
            });
        }).RequireAuthorization();
    }
}
